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
    /// <summary>Two seconds of picture at 20 Mbit/s, or half a second at 80. A power of two. When they run out before a receiver has had the time
    /// to ask, as at 400 Mbit/s, they double, up to half of what a sequence number tells apart.</summary>
    private const int Size = 4096, MostSize = 32768;
    /// <summary>A receiver asks within two round trips, and on a near way within this time.</summary>
    private const long Life = 300 * MediaClock.Millisecond;
    /// <summary>In place of the time when a packet went again: it stands in the line and has yet to go.</summary>
    private const long InLine = long.MaxValue;

    private struct Slot { public byte[] Packet; public int Length; public ushort Sequence, First; public long Kept, Resent; }

    private Slot[] _slots = new Slot[Size];

    /// <param name="first">The number of the first packet of its picture.</param>
    public void Keep(ReadOnlySpan<byte> packet, long now, long roundTrip = 0, ushort first = 0)
    {
        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        while (SlotOf(sequence) is { Length: > 0 } old && now - old.Kept < Math.Max(Life, 2 * roundTrip) && Grow()) { }
        ref var s = ref SlotOf(sequence);
        if (s.Packet == null || s.Packet.Length < packet.Length) s.Packet = new byte[Math.Max(packet.Length, 1500)];
        packet.CopyTo(s.Packet);
        s.Length = packet.Length;
        (s.Sequence, s.First) = (sequence, first);
        s.Kept = now;
        s.Resent = 0;
    }

    private ref Slot SlotOf(ushort sequence) => ref _slots[sequence & _slots.Length - 1];

    private bool Grow()
    {
        if (_slots.Length == MostSize) return false;
        var slots = _slots;
        _slots = new Slot[2 * slots.Length];
        foreach (ref var slot in slots.AsSpan())
            if (slot.Length > 0) SlotOf(slot.Sequence) = slot;
        return true;
    }

    /// <summary>The packet, or false when it is too old, waits in the line already, or went again less than a round trip ago.</summary>
    /// <param name="soonest">Nobody can have missed a packet that left less than this ago. On a thin line a receiver that asks for the end of a
    /// picture, because nothing comes any more, asks for what is on its way.</param>
    public bool TryTake(ushort sequence, long now, long roundTrip, out ReadOnlySpan<byte> packet, long soonest = 0)
    {
        ref var s = ref SlotOf(sequence);
        if (!TryFind(sequence, out packet) || now - s.Kept < soonest || s.Resent == InLine || s.Resent != 0 && now - s.Resent < roundTrip) return false;
        s.Resent = now;
        return true;
    }

    /// <summary>The packet, or false when it is too old.</summary>
    public bool TryFind(ushort sequence, out ReadOnlySpan<byte> packet)
    {
        ref var s = ref SlotOf(sequence);
        bool found = s.Length > 0 && s.Sequence == sequence;
        packet = found ? s.Packet.AsSpan(0, s.Length) : default;
        return found;
    }

    /// <summary>
    /// Whether the repair would come too late, because the receiver has places for so many packets and gives those of the torn picture to newer
    /// ones meanwhile.
    /// </summary>
    /// <param name="newest">The packet that left last.</param>
    /// <param name="twice">Whether it was asked for before. One that left so long ago that it is no longer here was.</param>
    public bool IsPast(ushort sequence, ushort newest, int places, long now, out bool twice)
    {
        ref var s = ref SlotOf(sequence);
        bool here = TryFind(sequence, out _);
        twice = !here || s.Resent != 0;
        if ((ushort)(newest - (here ? s.First : sequence)) < places) return false;
        if (here) s.Resent = now;
        return true;
    }

    /// <summary>Whether a request for the packet has been answered, or soon will be.</summary>
    public bool IsAnswered(ushort sequence) => SlotOf(sequence).Resent != 0;

    /// <summary>The packet stands in the line to go again. <see cref="Went"/> says when it has left.</summary>
    public void Waits(ushort sequence) => SlotOf(sequence).Resent = InLine;

    /// <summary>A packet that waited has left for the second time.</summary>
    public void Went(ushort sequence, long now)
    {
        if (TryFind(sequence, out _) && SlotOf(sequence).Resent == InLine) SlotOf(sequence).Resent = now;
    }

    /// <summary>Forgets them all. A key picture comes that needs none of them.</summary>
    public void Clear()
    {
        foreach (ref var slot in _slots.AsSpan()) slot.Length = 0;
    }
}
