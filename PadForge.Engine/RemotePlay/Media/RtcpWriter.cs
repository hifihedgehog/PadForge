using System.Buffers.Binary;
using System.Text;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>What a receiver says about one stream in its report (RFC 3550 6.4.1).</summary>
/// <param name="LostShare">Lost since the report before, in 256ths.</param>
/// <param name="Lost">Lost since the stream began. It falls when a late packet comes.</param>
/// <param name="Highest">The highest sequence number that came, with the count of its wraps in the upper 16 bits.</param>
/// <param name="LastReport">The middle 32 bits of the NTP time in the last sender report, or 0 before the first.</param>
/// <param name="Since">How long ago that report came, in 65536ths of a second.</param>
internal readonly record struct ReceptionReport(uint Ssrc, byte LostShare, int Lost, uint Highest, uint LastReport, uint Since);

/// <summary>The RTCP a sender writes (RFC 3550 6, RFC 3611 4.5), and the receiver report the watching side of a Remote Link session writes.</summary>
internal static class RtcpWriter
{
    /// <summary>A sender report without report blocks (6.4.1) and a source description with the CNAME (6.5.1).</summary>
    public static int SenderReport(Span<byte> b, uint ssrc, ulong ntp, uint timestamp, uint packets, uint octets, string name)
    {
        int length = Encoding.ASCII.GetByteCount(name);
        int sdes = 4 + (4 + 2 + length + 1 + 3 & ~3);             // the item list ends with at least one zero byte
        b[..(28 + sdes)].Clear();
        b[0] = 0x80;
        b[1] = 200;
        BinaryPrimitives.WriteUInt16BigEndian(b[2..], 28 / 4 - 1);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], ssrc);
        BinaryPrimitives.WriteUInt64BigEndian(b[8..], ntp);
        BinaryPrimitives.WriteUInt32BigEndian(b[16..], timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(b[20..], packets);
        BinaryPrimitives.WriteUInt32BigEndian(b[24..], octets);
        var s = b[28..];
        s[0] = 0x81;
        s[1] = 202;
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], (ushort)(sdes / 4 - 1));
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], ssrc);
        s[8] = 1;
        s[9] = (byte)length;
        Encoding.ASCII.GetBytes(name, s[10..]);
        return 28 + sdes;
    }

    /// <summary>A receiver report about no stream (RFC 3550 6.4.2). Every compound packet begins with a report (6.1), so it stands in front of requests and lists.</summary>
    public static int ReceiverReport(Span<byte> b, uint ssrc)
    {
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x80C90001);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], ssrc);
        return 8;
    }

    /// <summary>A receiver report about one stream (RFC 3550 6.4.2). The jitter stays 0, because the arrival lists say more.</summary>
    public static int ReceiverReport(Span<byte> b, uint ssrc, in ReceptionReport about)
    {
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x81C90007);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(b[8..], about.Ssrc);
        BinaryPrimitives.WriteInt32BigEndian(b[12..], Math.Clamp(about.Lost, -0x800000, 0x7FFFFF) & 0xFFFFFF | about.LostShare << 24);
        BinaryPrimitives.WriteUInt32BigEndian(b[16..], about.Highest);
        BinaryPrimitives.WriteUInt32BigEndian(b[20..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(b[24..], about.LastReport);
        BinaryPrimitives.WriteUInt32BigEndian(b[28..], about.Since);
        return 32;
    }

    /// <summary>Gives a receiver its clock back at once, so it knows the round trip (the DLRR block of RFC 3611 4.5).
    /// A browser that does not know it asks for a packet it still misses only every 100 ms
    /// (libwebrtc modules/video_coding/nack_requester.cc, kDefaultRtt).</summary>
    public static int ClockEcho(Span<byte> b, uint ssrc, uint receiver, uint clock)
    {
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x80CF0005);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(b[8..], 0x05000003);
        BinaryPrimitives.WriteUInt32BigEndian(b[12..], receiver);
        BinaryPrimitives.WriteUInt32BigEndian(b[16..], clock);
        BinaryPrimitives.WriteUInt32BigEndian(b[20..], 0);          // it did not wait here
        return 24;
    }
}
