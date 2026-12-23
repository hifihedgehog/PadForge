using System.Buffers.Binary;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The last plain RTP packets of the picture, by sequence number, to send
/// again when the receiver misses one (RFC 4585 6.2.1). A packet asked for
/// twice within one round trip goes once, because the second request left
/// before the first answer could arrive (libwebrtc
/// modules/rtp_rtcp/source/rtp_packet_history.cc, VerifyRtt).
/// </summary>
internal sealed class SendHistory
{
    /// <summary>A second of picture at 20 Mbit/s, or 400 ms at 50 Mbit/s. A power of two.</summary>
    private const int Size = 2048;

    private struct Slot { public byte[] Packet; public int Length; public ushort Sequence; public long Resent; }

    private readonly Slot[] _slots = new Slot[Size];

    public void Keep(ReadOnlySpan<byte> packet)
    {
        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        ref var s = ref _slots[sequence & Size - 1];
        if (s.Packet == null || s.Packet.Length < packet.Length) s.Packet = new byte[Math.Max(packet.Length, 1500)];
        packet.CopyTo(s.Packet);
        s.Length = packet.Length;
        s.Sequence = sequence;
        s.Resent = 0;
    }

    /// <summary>The packet, or false when it is too old or went again less than a round trip ago.</summary>
    public bool TryTake(ushort sequence, long now, long roundTrip, out ReadOnlySpan<byte> packet)
    {
        ref var s = ref _slots[sequence & Size - 1];
        packet = default;
        if (s.Length == 0 || s.Sequence != sequence || s.Resent != 0 && now - s.Resent < roundTrip) return false;
        s.Resent = now;
        packet = s.Packet.AsSpan(0, s.Length);
        return true;
    }
}
