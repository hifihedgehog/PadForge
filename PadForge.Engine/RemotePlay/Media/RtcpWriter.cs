using System.Buffers.Binary;
using System.Text;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>The RTCP a sender writes (RFC 3550 6, RFC 3611 4.5).</summary>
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
