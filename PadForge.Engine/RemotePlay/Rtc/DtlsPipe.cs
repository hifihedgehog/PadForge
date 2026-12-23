using System.Collections.Concurrent;
using Org.BouncyCastle.Tls;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>The datagrams BouncyCastle's DTLS reads and writes. The socket's thread puts them in, the handshake's thread takes them out.</summary>
internal sealed class DtlsPipe : DatagramTransport
{
    /// <summary>The largest DTLS datagram: room for IPv6, UDP and a VPN's headers in a 1280-byte packet.</summary>
    private const int Most = 1200;

    private readonly BlockingCollection<byte[]> _arrived = new(64);
    private readonly Action<byte[]> _send;

    public DtlsPipe(Action<byte[]> send) => _send = send;

    /// <summary>Hands in one datagram. A full queue drops it, as a network would, and DTLS sends again.</summary>
    public void Arrived(ReadOnlySpan<byte> datagram)
    {
        try { _arrived.TryAdd(datagram.ToArray()); }
        catch (InvalidOperationException) { }                          // closed meanwhile
    }

    public int GetReceiveLimit() => 2048;
    public int GetSendLimit() => Most;

    public int Receive(byte[] buffer, int offset, int length, int waitMillis) => Receive(buffer.AsSpan(offset, length), waitMillis);

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        if (!_arrived.TryTake(out var datagram, Math.Max(1, waitMillis)))
        {
            // BouncyCastle asks again until its own time is up, so a closed queue has to end the wait with an exception.
            if (_arrived.IsAddingCompleted) throw new IOException("The session is over.");
            return -1;
        }
        int n = Math.Min(datagram.Length, buffer.Length);
        datagram.AsSpan(0, n).CopyTo(buffer);
        return n;
    }

    public void Send(byte[] buffer, int offset, int length) => _send(buffer.AsSpan(offset, length).ToArray());
    public void Send(ReadOnlySpan<byte> buffer) => _send(buffer.ToArray());

    public void Close() => _arrived.CompleteAdding();
}
