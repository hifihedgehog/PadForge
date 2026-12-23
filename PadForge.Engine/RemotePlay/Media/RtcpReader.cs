using System.Buffers.Binary;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>What one compound RTCP packet from a receiver says.</summary>
internal sealed class RtcpFeedback
{
    /// <summary>Packets the receiver misses, by stream and sequence number.</summary>
    public readonly List<(uint Ssrc, ushort Sequence)> Lost = new();
    /// <summary>What the receiver reports about each stream: lost share since the last report, and the round trip in clock ticks or -1.</summary>
    public readonly List<(uint Ssrc, double Loss, long RoundTrip)> Reports = new();
    /// <summary>The receiver cannot go on without a key frame.</summary>
    public bool KeyFrame;
    /// <summary>When packets arrived, by the running number all streams share.</summary>
    public readonly List<PacketArrival> Arrivals = new();
    /// <summary>The receiver's own clock, by its stream number. It wants it back to learn the round trip.</summary>
    public readonly List<(uint Ssrc, uint Clock)> Clocks = new();
}

/// <summary>Reads the RTCP a receiver sends: reports (RFC 3550 6.4), generic NACK and PLI (RFC 4585 6.2.1, 6.3.1),
/// FIR (RFC 5104 4.3.1), the receiver's reference time (RFC 3611 4.4) and transport feedback (<see cref="TransportFeedback"/>).
/// Other packets are skipped.</summary>
internal static class RtcpReader
{
    private const int SenderReport = 200, ReceiverReport = 201, RtpFeedback = 205, PayloadFeedback = 206, ExtendedReport = 207;

    public static RtcpFeedback Read(ReadOnlySpan<byte> compound, long now)
    {
        var f = new RtcpFeedback();
        while (compound.Length >= 8)
        {
            int length = 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(compound[2..]);
            if (compound[0] >> 6 != 2 || length > compound.Length) break;
            var p = compound[..length];
            int count = p[0] & 31;                                  // reports, or the feedback format
            switch (p[1])
            {
                case SenderReport: ReadReports(f, p, 28, count, now); break;
                case ReceiverReport: ReadReports(f, p, 8, count, now); break;
                case RtpFeedback when count == 1: ReadNack(f, p); break;
                case RtpFeedback when count == TransportFeedback.Format: TransportFeedback.Read(p, f.Arrivals); break;
                case PayloadFeedback when count is 1 or 4: f.KeyFrame = true; break;
                case ExtendedReport: ReadExtended(f, p); break;
            }
            compound = compound[length..];
        }
        return f;
    }

    private static void ReadReports(RtcpFeedback f, ReadOnlySpan<byte> p, int at, int count, long now)
    {
        for (; count > 0 && at + 24 <= p.Length; count--, at += 24)
        {
            var r = p.Slice(at, 24);
            uint lastReport = BinaryPrimitives.ReadUInt32BigEndian(r[16..]), since = BinaryPrimitives.ReadUInt32BigEndian(r[20..]);
            long trip = lastReport == 0 ? -1 : (int)(MediaClock.NtpMiddle(now) - lastReport - since) * MediaClock.Second / 65536;
            f.Reports.Add((BinaryPrimitives.ReadUInt32BigEndian(r), r[4] / 256.0, Math.Max(-1, trip)));
        }
    }

    private static void ReadExtended(RtcpFeedback f, ReadOnlySpan<byte> p)
    {
        for (int o = 8; o + 4 <= p.Length; o += 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]))
            if (p[o] == 4 && o + 12 <= p.Length)                    // the middle 32 bits of its NTP time
                f.Clocks.Add((BinaryPrimitives.ReadUInt32BigEndian(p[4..]), BinaryPrimitives.ReadUInt32BigEndian(p[(o + 6)..])));
    }

    private static void ReadNack(RtcpFeedback f, ReadOnlySpan<byte> p)
    {
        if (p.Length < 12) return;
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(p[8..]);
        for (int o = 12; o + 4 <= p.Length; o += 4)
        {
            ushort first = BinaryPrimitives.ReadUInt16BigEndian(p[o..]), more = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]);
            f.Lost.Add((ssrc, first));
            for (int i = 0; i < 16; i++) if ((more >> i & 1) != 0) f.Lost.Add((ssrc, (ushort)(first + 1 + i)));
        }
    }
}
