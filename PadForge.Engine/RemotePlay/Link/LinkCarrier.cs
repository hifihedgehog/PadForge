using System.Buffers.Binary;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Media;
// The one the rest of Remote Link uses. The one in .NET needs Windows 11.
using ChaCha20Poly1305 = Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>Sends one sealed datagram to the other PC, over the direct way or not at all. False when it did not leave.</summary>
internal delegate bool LinkDatagram(ReadOnlySpan<byte> datagram);

/// <summary>Takes one plain packet. The bytes are good until it returns.</summary>
internal delegate void LinkPacket(ReadOnlySpan<byte> packet);

/// <summary>
/// The sealed datagrams of one stream, both ways. Each one holds one plain
/// packet: RTP, compound RTCP, or keyboard and mouse.
///
/// The layout is the one of <see cref="LinkSession"/> with a key, a counter
/// and a replay window of its own. A stream of 5,000 datagrams a second in
/// the session's window of 64 would push late input and rumble out of it.
///   [0]      0xD1, message kind 13 and epoch 1
///   [1]      the stream's number at the PC that gets this. That PC chose it.
///   [2..5]   u32 counter (LE), also the nonce
///   [6..13]  u64 send time (LE, microseconds of the performance counter)
///   [14..]   ChaCha20-Poly1305(packet) and the 16-byte tag. The 14 bytes in front are the associated data.
/// </summary>
internal sealed class LinkCarrier
{
    public const byte FirstByte = (byte)LinkMessageType.Stream << 4 | 1;
    /// <summary>The largest plain packet. Sealed, over IPv6, it stays under the 1,280 bytes that every path carries.</summary>
    public const int MaxPacket = 1200;
    /// <summary>What the seal adds.</summary>
    public const int Overhead = LinkSession.HeaderSize + PeerCrypto.TagSize;
    /// <summary>The talk's number, which the watching PC chose, and as many random bytes from the streaming PC.</summary>
    public const int SaltSize = 32;

    private static readonly byte[] KeyInfo = Encoding.ASCII.GetBytes("padforge-link v1 media");

    private readonly KeyParameter _key;
    private readonly byte _number;
    private readonly LinkDatagram _send;

    private readonly object _gate = new();
    private readonly ChaCha20Poly1305 _seal = new();
    private readonly byte[] _sealNonce = new byte[PeerCrypto.NonceSize];
    private readonly byte[] _datagram = new byte[Overhead + MaxPacket];
    private long _counter;
    private bool _closed;

    private readonly ChaCha20Poly1305 _open = new();
    private readonly byte[] _openNonce = new byte[PeerCrypto.NonceSize];
    private readonly byte[] _packet = new byte[MaxPacket];
    private readonly ReplayWindow _came = new();

    /// <param name="dataKey">The key of the connection that carries the talk.</param>
    /// <param name="salt">New for each stream, so no key serves twice and the counter may begin at 0.</param>
    /// <param name="streams">This is the streaming PC. The two directions share the key and never a nonce.</param>
    /// <param name="number">The stream's number at the other PC.</param>
    /// <param name="first">The counter's start. A test begins near the end.</param>
    public LinkCarrier(byte[] dataKey, byte[] salt, bool streams, byte number, LinkDatagram send, long first = 0)
    {
        if (salt is not { Length: SaltSize }) throw new ArgumentException($"The salt has {SaltSize} bytes.", nameof(salt));
        _key = new KeyParameter(PeerCrypto.DeriveKey(dataKey, salt, KeyInfo));
        _number = number;
        _send = send;
        _counter = first;
        BinaryPrimitives.WriteUInt32LittleEndian(_sealNonce, streams ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(_openNonce, streams ? 0u : 1u);
    }

    /// <summary>The counter has been used up, after nine days at 50 Mbit/s. A new stream has a new key.</summary>
    public bool IsUsedUp => Interlocked.Read(ref _counter) > uint.MaxValue;

    /// <summary>
    /// Seals one plain packet and sends it. Several threads do this, and two
    /// of them must never take one counter, because that is the nonce. So
    /// one lock reaches from the counter to the end of the send. Senders hold
    /// locks of their own here, and nothing takes another one inside.
    /// </summary>
    public bool Send(ReadOnlySpan<byte> packet)
    {
        if (packet.Length is 0 or > MaxPacket) return false;
        lock (_gate)
        {
            if (_closed || _counter > uint.MaxValue) return false;
            uint counter = (uint)_counter++;
            var d = _datagram.AsSpan(0, Overhead + packet.Length);
            var header = d[..LinkSession.HeaderSize];
            header[0] = FirstByte;
            header[1] = _number;
            BinaryPrimitives.WriteUInt32LittleEndian(header[2..], counter);
            BinaryPrimitives.WriteUInt64LittleEndian(header[6..], (ulong)MediaClock.Now / 10);
            BinaryPrimitives.WriteUInt64LittleEndian(_sealNonce.AsSpan(4), counter);
            _seal.Init(true, new ParametersWithIV(_key, _sealNonce));
            _seal.ProcessAadBytes(header);
            int n = LinkSession.HeaderSize + _seal.ProcessBytes(packet, d[LinkSession.HeaderSize..]);
            _seal.DoFinal(d[n..]);
            return _send(d);
        }
    }

    /// <summary>
    /// Opens one datagram. False for one that is too short or too long, came
    /// before, is older than the window, or was not sealed by the other PC
    /// for this stream. The network thread alone calls this, and the packet
    /// is good until it calls again.
    /// </summary>
    public bool Open(ReadOnlySpan<byte> datagram, out ReadOnlySpan<byte> packet)
    {
        packet = default;
        int length = datagram.Length - Overhead;
        if (length is < 1 or > MaxPacket || datagram[0] != FirstByte) return false;
        uint counter = BinaryPrimitives.ReadUInt32LittleEndian(datagram[2..]);
        if (!_came.IsNew(counter)) return false;
        BinaryPrimitives.WriteUInt64LittleEndian(_openNonce.AsSpan(4), counter);
        try
        {
            _open.Init(false, new ParametersWithIV(_key, _openNonce));
            _open.ProcessAadBytes(datagram[..LinkSession.HeaderSize]);
            int n = _open.ProcessBytes(datagram[LinkSession.HeaderSize..], _packet);
            _open.DoFinal(_packet.AsSpan(n));
        }
        catch (InvalidCipherTextException) { return false; }
        // Only now, or invented counters would push the window past the real ones.
        _came.Mark(counter);
        packet = _packet.AsSpan(0, length);
        return true;
    }

    /// <summary>Nothing is sent once this has returned.</summary>
    public void Close() { lock (_gate) _closed = true; }

    /// <summary>
    /// Which of the last 1,024 datagrams have come, 190 ms at 50 Mbit/s. A
    /// browser's SRTP keeps as many (libwebrtc pc/srtp_session.cc), and RFC
    /// 3711 3.3.2 asks for 64 at least. The counter never wraps here, so a
    /// plain comparison does.
    /// </summary>
    internal sealed class ReplayWindow
    {
        public const int Size = 1024;

        private readonly ulong[] _seen = new ulong[Size / 64];
        private long _next;                                            // one above the highest that came

        public bool IsNew(uint counter)
            => counter >= _next || _next - counter <= Size && (_seen[counter % Size / 64] >> (int)(counter % 64) & 1) == 0;

        public void Mark(uint counter)
        {
            for (long skipped = Math.Max(_next, (long)counter - Size + 1); skipped < counter; skipped++)
                _seen[skipped % Size / 64] &= ~(1UL << (int)(skipped % 64));
            _seen[counter % Size / 64] |= 1UL << (int)(counter % 64);
            _next = Math.Max(_next, counter + 1L);
        }
    }
}
