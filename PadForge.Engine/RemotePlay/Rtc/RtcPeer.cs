using System.Net;
using Org.BouncyCastle.Tls;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>Why a browser's media ended.</summary>
public enum RtcEnd
{
    /// <summary>The PC ended it.</summary>
    Stopped,
    /// <summary>Nothing of the browser's arrived. A firewall holds the port, or the browser is on another network.</summary>
    Unreachable,
    /// <summary>The browser was reached, and no keys were agreed on.</summary>
    NotSecured,
    /// <summary>The browser went silent.</summary>
    Silent,
    /// <summary>The browser said goodbye.</summary>
    Left,
}

/// <summary>
/// One browser that watches: its offer answered, its ICE checks answered,
/// the DTLS handshake, and SRTP around the media's plain packets. It is an
/// <see cref="IRtpPath"/>, and hands the browser's RTCP on as plain bytes.
/// </summary>
public sealed class RtcPeer : IRtpPath, IDisposable
{
    private readonly RtcSocket _socket;
    private readonly IceLiteAgent _ice;
    private readonly DtlsIdentity _identity;
    private readonly string _browserFingerprint;
    private readonly DtlsPipe _pipe;
    private readonly object _sending = new(), _receiving = new();
    private SrtpContext _out, _in;                                     // each under its lock
    private readonly Timer _start;
    private volatile SocketAddress _remote;
    private volatile DtlsTransport _dtls;
    private volatile bool _checked;
    private bool _handshakeRuns;
    private long _heard = MediaClock.Now;
    private int _ended;

    public SdpAnswer Answer { get; }
    internal string Fragment => _ice.Fragment;

    /// <summary>How long the way to the browser takes there and back, as far as the handshake showed it.</summary>
    public long Way => _pipe.Way;

    /// <summary>Media can go. Called once, on the handshake's thread.</summary>
    public Action Connected;
    /// <summary>The session is over and why. Called once.</summary>
    public Action<RtcEnd> Closed;
    /// <summary>A plain compound RTCP packet from the browser, on the network thread.</summary>
    public Action<byte[]> RtcpArrived;

    /// <summary>
    /// A browser that has not connected by then never will. It gives up by itself after 15 s (libwebrtc
    /// p2p/base/p2p_constants.h, kConnectionWriteTimeout), and the PC knows why, so the PC says it first.
    /// </summary>
    private const int StartMillis = 8000;

    /// <summary>
    /// A browser that sends nothing for so long is gone. It checks the pair it uses every 2.5 s (libwebrtc
    /// p2p/base/p2p_constants.h, kStrongAndStableWritableConnectionPingInterval), Firefox every 4 to 6 s without
    /// USE-CANDIDATE and without a repeat (nICEr src/ice/ice_component.cpp, NR_ICE_CONSENT_TIMER_DEFAULT), and while
    /// media runs its RTCP comes several times a second. Each of them that is authentic counts.
    /// </summary>
    private const long Patience = 10 * MediaClock.Second;

    /// <summary>
    /// Bytes of a plain RTP packet. With SRTP's 16, UDP's 8 and IPv6's 40 the
    /// datagram stays under 1280, the least every IPv6 path carries. libwebrtc
    /// uses 1200 (media/base/media_constants.h, kVideoMtu).
    /// </summary>
    public int MaxPacket => 1200;
    public bool ReportsAreShort => true;
    /// <summary>Of libwebrtc, which all browsers use (video/rtp_video_stream_receiver2.cc, kPacketBufferMaxSize).</summary>
    public int Keeps => 2048;

    /// <summary>Reads the offer and makes the answer. Null when the offer is malformed or takes no H.264.</summary>
    public static RtcPeer Make(RtcSocket socket, DtlsIdentity identity, string offerText, int startMillis = StartMillis)
    {
        var offer = SdpOffer.Parse(offerText);
        if (offer == null) return null;
        var ice = new IceLiteAgent(offer.Fragment);
        var answer = SdpAnswer.Make(offer, socket.Local, ice, identity.Fingerprint);
        return answer == null ? null : new RtcPeer(socket, identity, ice, offer.Fingerprint, answer, startMillis);
    }

    private RtcPeer(RtcSocket socket, DtlsIdentity identity, IceLiteAgent ice, string browserFingerprint, SdpAnswer answer, int startMillis)
    {
        (_socket, _identity, _ice, _browserFingerprint, Answer) = (socket, identity, ice, browserFingerprint, answer);
        _pipe = new DtlsPipe(d => { if (_remote is { } to) _socket.Send(d, d.Length, to); });
        _start = new Timer(_ => End(_checked ? RtcEnd.NotSecured : RtcEnd.Unreachable), null, startMillis, Timeout.Infinite);
        socket.Add(this);
    }

    /// <summary>One ICE check. False when it is not this session's.</summary>
    internal bool OnCheck(ReadOnlySpan<byte> datagram, IPEndPoint from)
    {
        var response = _ice.Answer(datagram, from);
        if (response == null) return false;
        _socket.Send(response, response.Length, from.Serialize());
        _checked = true;
        Volatile.Write(ref _heard, MediaClock.Now);
        if (_ice.Remote is { } remote) _remote = remote.Serialize();
        return true;
    }

    /// <summary>A datagram from this browser's address that is not STUN (RFC 7983 7: 20 to 63 is DTLS, 128 to 191 RTP and RTCP).</summary>
    internal void OnDatagram(ReadOnlySpan<byte> d, IPEndPoint from)
    {
        if (d[0] is >= 20 and <= 63)
        {
            // A browser may write on any pair that answered its check (RFC 8445 12.1), and libwebrtc starts DTLS
            // about 50 ms before it names the pair. Until then the answer goes where the ClientHello came from.
            if (_ice.Remote == null) _remote = from.Serialize();
            if (!_handshakeRuns)
            {
                _handshakeRuns = true;
                new Thread(Handshake) { IsBackground = true, Name = "Remote Play handshake" }.Start();
            }
            _pipe.Arrived(d);
        }
        else if (d[0] is >= 128 and <= 191 && d.Length > 12 && d[1] is >= 192 and <= 223)          // RTCP by its type (RFC 5761 4)
        {
            byte[] plain;
            lock (_receiving) plain = _in?.UnprotectRtcp(d);
            if (plain == null) return;
            Volatile.Write(ref _heard, MediaClock.Now);
            RtcpArrived?.Invoke(plain);
        }
    }

    /// <summary>The thread that owns the DTLS connection and the keys, from the first datagram to the session's end.</summary>
    private void Handshake()
    {
        var why = RtcEnd.NotSecured;
        try
        {
            var server = new DtlsSrtpServer(_identity, _browserFingerprint);
            var transport = _dtls = new DtlsServerProtocol().Accept(server, _pipe);
            var keys = server.Keys;
            lock (_receiving) _in = new SrtpContext(keys.Profile, keys.ClientKey, keys.ClientSalt);
            lock (_sending) _out = new SrtpContext(keys.Profile, keys.ServerKey, keys.ServerSalt);
            _start.Dispose();
            why = RtcEnd.Left;                                         // what an exception below means
            Connected?.Invoke();

            // The thread stays to answer a repeated last flight and to see the browser say goodbye.
            var buffer = new byte[2048];
            while (Volatile.Read(ref _ended) == 0)
            {
                transport.Receive(buffer, 0, buffer.Length, 1000);
                if (MediaClock.Now - Volatile.Read(ref _heard) > Patience) { why = RtcEnd.Silent; break; }
            }
        }
        // BouncyCastle ends a handshake that fails and a connection that is closed with one of these two.
        // Anything else is a fault in this code or in what it called, and it ends this session alone.
        catch (Exception e) when (e is TlsException or IOException) { }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY handshake: " + e); }
        End(why);
        lock (_receiving) { _in?.Dispose(); _in = null; }
        lock (_sending) { _out?.Dispose(); _out = null; }
    }

    public void SendRtp(byte[] packet, int length) => Protect(packet, length, false);
    public void SendRtcp(byte[] packet, int length) => Protect(packet, length, true);

    private void Protect(byte[] packet, int length, bool rtcp)
    {
        lock (_sending)
        {
            if (_out is not { } srtp || _remote is not { } to || Volatile.Read(ref _ended) != 0) return;
            length = rtcp ? srtp.ProtectRtcp(packet, length) : srtp.ProtectRtp(packet, length);
            _socket.Send(packet, length, to);
        }
    }

    private void End(RtcEnd why)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _start.Dispose();
        _dtls?.Close();                                                // close_notify: the page learns at once
        _pipe.Close();
        _socket.Remove(this);
        try { Closed?.Invoke(why); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY closed: " + e); }
    }

    public void Dispose() => End(RtcEnd.Stopped);
}
