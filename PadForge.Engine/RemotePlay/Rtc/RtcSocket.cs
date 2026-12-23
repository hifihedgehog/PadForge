using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PadForge.Engine.Common;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// One UDP port for every viewer that came in on one address of this PC. The
/// first byte of a datagram says what it is (RFC 7983 7). A STUN check names
/// its session in USERNAME, and after a good check the address it came from
/// stands for the session. The same arrangement as libjuice src/conn_mux.c.
/// It is bound to that one address, so its answers leave from the address the
/// browser wrote to, on a PC with several networks as well. The port and its
/// thread exist while somebody watches.
/// </summary>
public sealed class RtcSocket : IDisposable
{
    private const int ConnectionReset = unchecked((int)0x9800000C), NetworkReset = unchecked((int)0x9800000F);      // SIO_UDP_CONNRESET, SIO_UDP_NETRESET

    private readonly Socket _socket;
    private readonly ConcurrentDictionary<string, RtcPeer> _byFragment = new();
    private readonly ConcurrentDictionary<IPEndPoint, RtcPeer> _byAddress = new();
    private volatile bool _closed;

    /// <summary>The address and port the browsers are told.</summary>
    public IPEndPoint Local { get; }

    /// <exception cref="SocketException">The port is taken, or the address is gone.</exception>
    public RtcSocket(IPEndPoint local)
    {
        // The test host binds loopback alone (NetworkListenerGate).
        NetworkListenerGate.Enter(local.Address);
        _socket = new Socket(local.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Without these two, a viewer that cannot be reached any more ends the next receive with an error.
            _socket.IOControl(ConnectionReset, new byte[4], null);
            _socket.IOControl(NetworkReset, new byte[4], null);
            _socket.SendBufferSize = 1 << 20;                                        // a key frame at once
            _socket.ReceiveBufferSize = 1 << 18;
            _socket.Bind(local);
            Local = (IPEndPoint)_socket.LocalEndPoint;
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        new Thread(Receive) { IsBackground = true, Name = "Remote Play network", Priority = ThreadPriority.AboveNormal }.Start();
    }

    internal void Add(RtcPeer peer) => _byFragment[peer.Fragment] = peer;

    internal void Remove(RtcPeer peer)
    {
        _byFragment.TryRemove(peer.Fragment, out _);
        foreach (var (address, owner) in _byAddress) if (owner == peer) _byAddress.TryRemove(address, out _);
    }

    internal void Send(byte[] datagram, int length, SocketAddress to)
    {
        try { _socket.SendTo(datagram.AsSpan(0, length), SocketFlags.None, to); }
        catch (SocketException) { }                                                 // a lost datagram, which every layer above expects
        catch (ObjectDisposedException) { }
    }

    private void Receive()
    {
        var buffer = new byte[2048];
        EndPoint from = new IPEndPoint(_socket.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        while (!_closed)
        {
            try
            {
                int length = _socket.ReceiveFrom(buffer, ref from);
                if (length > 0) Hand(buffer.AsSpan(0, length), (IPEndPoint)from);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize) { }          // longer than anything a browser sends here
            catch (ObjectDisposedException) { return; }
            catch (Exception e)
            {
                // A fault in one datagram ends nobody's session. A network that went away gives an error at once every time, so rest in between.
                if (_closed) return;
                SdlDiagLog.WriteLine("REMOTE PLAY network: " + e);
                Thread.Sleep(10);
            }
        }
    }

    private void Hand(ReadOnlySpan<byte> datagram, IPEndPoint sender)
    {
        if (StunMessage.Looks(datagram))
        {
            string name = StunMessage.NameOf(datagram);
            int colon = name?.IndexOf(':') ?? -1;
            if (colon > 0 && _byFragment.TryGetValue(name[..colon], out var asked) && asked.OnCheck(datagram, sender)) _byAddress[sender] = asked;
        }
        else if (_byAddress.TryGetValue(sender, out var peer)) peer.OnDatagram(datagram, sender);
    }

    public void Dispose()
    {
        _closed = true;
        _socket.Dispose();
    }
}
