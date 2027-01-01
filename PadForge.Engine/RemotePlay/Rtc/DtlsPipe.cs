using System.Collections.Concurrent;
using Org.BouncyCastle.Tls;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>The datagrams BouncyCastle's DTLS reads and writes. The socket's thread puts them in, the handshake's thread takes them out.</summary>
internal sealed class DtlsPipe : DatagramTransport
{
    /// <summary>The largest DTLS datagram: room for IPv6, UDP and a VPN's headers in a 1280-byte packet.</summary>
    private const int Most = 1200;
    /// <summary>The header of a DTLS record: type, version, epoch, number, length. A protected one goes on with 8 bytes of nonce and 16 of tag.</summary>
    private const int Header = 13, LeastProtected = 24;
    /// <summary>More than the number of any handshake message.</summary>
    private const int Keys = 0x10000;

    private readonly BlockingCollection<byte[]> _arrived = new(64);
    private readonly Action<byte[]> _send;
    // How far each side has come, and when the last thing left that the browser has yet to answer.
    private int _theirs = -1, _ours = -1;
    private long _asked;

    /// <summary>For tests, whose networks have a clock of their own.</summary>
    internal Func<long> Clock = () => MediaClock.Now;

    public DtlsPipe(Action<byte[]> send) => _send = send;

    /// <summary>How long the way to the browser takes there and back: from the end of a flight of the handshake to the browser's answer, or 0 before
    /// there was one. The browser's own work on its answer is in it, a few ms.</summary>
    public long Way { get; private set; }

    /// <summary>Hands in one datagram. A full queue drops it, as a network would, and DTLS sends again.</summary>
    public void Arrived(ReadOnlySpan<byte> datagram)
    {
        if (!IsWhole(datagram)) return;
        int step = StepOf(datagram);
        if (step > _theirs)
        {
            _theirs = step;
            long asked = Interlocked.Exchange(ref _asked, 0);
            if (asked != 0) Way = Clock() - asked;
        }
        try { _arrived.TryAdd(datagram.ToArray()); }
        catch (InvalidOperationException) { }                          // closed meanwhile
    }

    /// <summary>
    /// Whether every protected record in a datagram is long enough to be one.
    /// BouncyCastle ends the connection at a shorter one, which anybody who
    /// can write from the browser's address could send. DTLS drops it (RFC
    /// 6347 4.1.2.7, BoringSSL ssl/dtls_record.cc). The records behind the
    /// first count too, because BouncyCastle keeps them for later.
    /// </summary>
    private static bool IsWhole(ReadOnlySpan<byte> records)
    {
        while (records.Length >= Header)
        {
            int length = records[11] << 8 | records[12];
            if ((records[3] | records[4]) != 0 && length < LeastProtected) return false;
            records = records[Math.Min(Header + length, records.Length)..];
        }
        return true;
    }

    /// <summary>
    /// How far a datagram brings the handshake: the number of its message, or
    /// <see cref="Keys"/> for what the new keys protect and the record that
    /// announces them, and -1 for an alert. A message that is sent again keeps
    /// its number (RFC 6347 4.2.2), so only a higher one is new. A browser that
    /// hears nothing repeats its message. Firefox does so after 50 ms (NSS
    /// lib/ssl/sslimpl.h, DTLS_RETRANSMIT_INITIAL_MS), and taken for an answer
    /// that would make every far way a near one. A browser that offers DTLS 1.3
    /// writes the same records until it has heard of 1.2 (RFC 9147 4).
    /// </summary>
    private static int StepOf(ReadOnlySpan<byte> records)
    {
        int step = -1;
        while (records.Length >= Header)
        {
            int type = records[0], length = records[11] << 8 | records[12];
            bool isProtected = (records[3] | records[4]) != 0;
            if (type == ContentType.change_cipher_spec || isProtected && type != ContentType.alert) step = Keys;
            else if (type == ContentType.handshake && records.Length > Header + 5) step = Math.Max(step, records[Header + 4] << 8 | records[Header + 5]);
            records = records[Math.Min(Header + length, records.Length)..];
        }
        return step;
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

    public void Send(byte[] buffer, int offset, int length) => Send(buffer.AsSpan(offset, length));

    public void Send(ReadOnlySpan<byte> buffer)
    {
        // The browser answers when it has the whole flight, and the PC works on its key between the first datagram and the last. So the last one
        // counts, and not again when the flight is repeated. Where that was needed, the way is taken for longer than it is.
        int step = StepOf(buffer);
        if (step > _ours)
        {
            _ours = step;
            Volatile.Write(ref _asked, Clock());
        }
        _send(buffer.ToArray());
    }

    public void Close() => _arrived.CompleteAdding();
}
