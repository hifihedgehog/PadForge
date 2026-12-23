using System.Buffers.Binary;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>What the receiver says about one packet. The time is the receiver's own clock in units of 250 microseconds, and it wraps.</summary>
internal readonly record struct PacketArrival(ushort Sequence, bool Received, uint Time);

/// <summary>
/// The feedback packet with which a receiver tells when each packet arrived
/// (draft-holmer-rmcat-transport-wide-cc-extensions-01 3.1). Every packet of
/// the session carries one running number, whatever its stream. A browser
/// sends this packet every 50 to 250 ms (libwebrtc modules/remote_bitrate_estimator/
/// transport_sequence_number_feedback_generator.cc). In a Remote Link
/// session the watching PC writes it.
/// </summary>
internal static class TransportFeedback
{
    public const int Format = 15;                                        // of the RTCP type RTPFB, 205

    /// <summary>Reads one feedback packet, its RTCP header included. A malformed one gives what was read before the fault.</summary>
    public static void Read(ReadOnlySpan<byte> p, List<PacketArrival> into)
    {
        if (p.Length < 20) return;
        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(p[12..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(p[14..]);
        uint time = BinaryPrimitives.ReadUInt32BigEndian(p[16..]) & 0xFFFFFF00;       // 24 bits of 64 ms are 32 bits of 250 microseconds

        // The deltas start behind the last chunk, so the chunks are walked once to find that place.
        int at = 20, deltas = 20;
        for (int left = count; left > 0; deltas += 2)
        {
            if (deltas + 2 > p.Length) return;
            left -= Symbols(BinaryPrimitives.ReadUInt16BigEndian(p[deltas..]));
        }
        while (count > 0)
        {
            int chunk = BinaryPrimitives.ReadUInt16BigEndian(p[at..]);
            at += 2;
            int symbols = Math.Min(count, Symbols(chunk));
            for (int i = 0; i < symbols; i++, count--, sequence++)
            {
                int symbol = (chunk & 0x8000) == 0 ? chunk >> 13 & 3                  // a run (3.1.3)
                    : (chunk & 0x4000) == 0 ? chunk >> 13 - i & 1                     // 14 of one bit (3.1.4)
                    : chunk >> 2 * (6 - i) & 3;                                       // 7 of two bits
                if (symbol is 1 or 2)
                {
                    if (deltas + symbol > p.Length) return;
                    time += symbol == 1 ? p[deltas] : (uint)BinaryPrimitives.ReadInt16BigEndian(p[deltas..]);       // 3.1.5
                    deltas += symbol;
                }
                into.Add(new(sequence, symbol is 1 or 2, time));
            }
        }
    }

    private static int Symbols(int chunk) => (chunk & 0x8000) == 0 ? Math.Max(1, chunk & 0x1FFF) : (chunk & 0x4000) == 0 ? 14 : 7;

    /// <summary>
    /// Writes one feedback packet about a run of packets in the order of
    /// their numbers, and returns its length. It uses the two-bit chunks
    /// alone, which cost 2 bytes for 7 packets.
    /// </summary>
    public static int Write(Span<byte> p, uint ssrc, uint mediaSsrc, byte number, ReadOnlySpan<PacketArrival> packets)
    {
        uint time = 0;
        foreach (var a in packets) if (a.Received) { time = a.Time & 0xFFFFFF00; break; }
        p[0] = 0x80 | Format;
        p[1] = 205;
        BinaryPrimitives.WriteUInt32BigEndian(p[4..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(p[8..], mediaSsrc);
        BinaryPrimitives.WriteUInt16BigEndian(p[12..], packets[0].Sequence);
        BinaryPrimitives.WriteUInt16BigEndian(p[14..], (ushort)packets.Length);
        BinaryPrimitives.WriteUInt32BigEndian(p[16..], time | number);
        int at = 20, deltas = 20 + 2 * ((packets.Length + 6) / 7);
        for (int i = 0; i < packets.Length; i += 7, at += 2)
        {
            int chunk = 0xC000;
            for (int k = i; k < Math.Min(i + 7, packets.Length); k++)
            {
                if (!packets[k].Received) continue;
                int delta = (int)(packets[k].Time - time);
                time = packets[k].Time;
                bool small = delta is >= 0 and <= 255;
                chunk |= (small ? 1 : 2) << 2 * (6 - (k - i));
                if (small) p[deltas++] = (byte)delta;
                else { BinaryPrimitives.WriteInt16BigEndian(p[deltas..], (short)Math.Clamp(delta, short.MinValue, short.MaxValue)); deltas += 2; }
            }
            BinaryPrimitives.WriteUInt16BigEndian(p[at..], (ushort)chunk);
        }
        while ((deltas & 3) != 0) p[deltas++] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(p[2..], (ushort)(deltas / 4 - 1));
        return deltas;
    }
}
