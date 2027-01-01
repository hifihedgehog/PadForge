using System.Buffers.Binary;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// HEVC in RTP without decoding order numbers (RFC 7798): small NAL units
/// together in an aggregation packet (4.4.2), one alone as itself (4.4.1), a
/// large one in fragmentation units (4.4.3). A NAL unit's header has two
/// bytes, and a packet's own header is one too: a zero bit, the type in six
/// bits, the layer in six and the temporal layer in three. The same shapes as
/// libwebrtc modules/rtp_rtcp/source/rtp_packetizer_h265.cc and FFmpeg
/// libavformat/rtpenc_h264_hevc.c.
/// </summary>
internal static class RtpH265
{
    private const int Aggregation = 48, Fragmentation = 49;

    /// <summary>The type of the NAL unit that begins with this byte.</summary>
    public static int TypeOf(byte first) => first >> 1 & 63;

    /// <summary>A message in front of a picture that tells the display it was made on, or how bright it gets (ITU-T H.265 D.2.28 and
    /// D.2.35).</summary>
    private static bool IsLight(ReadOnlySpan<byte> unit)
    {
        const int MessageAhead = 39, Display = 137, Content = 144;
        return TypeOf(unit[0]) == MessageAhead && unit[2] is Display or Content;
    }

    public static void Split(ReadOnlySpan<byte> picture, int maxPayload, RtpPayload send)
    {
        // Slices, 0 to 31, and the three parameter sets, 32 to 34, travel, and what an HDR picture says of its light. No receiver needs the
        // rest to decode: delimiters, end markers, filler, any other SEI.
        var units = AnnexB.Units(picture);
        for (int i = units.Count - 1; i >= 0; i--)
        {
            var unit = picture.Slice(units[i].Start, units[i].Length);
            if (unit.Length < 3 || TypeOf(unit[0]) > 34 && !IsLight(unit)) units.RemoveAt(i);
        }

        Span<byte> b = stackalloc byte[maxPayload];
        for (int i = 0; i < units.Count;)
        {
            int together = i, size = 2;
            while (together < units.Count && size + 2 + units[together].Length <= maxPayload) size += 2 + units[together++].Length;
            if (together - i > 1)
            {
                // The lowest layer and the lowest temporal layer of the units in it (4.4.2).
                int layer = 63, temporal = 7, o = 2;
                for (; i < together; i++)
                {
                    var unit = picture.Slice(units[i].Start, units[i].Length);
                    layer = Math.Min(layer, (unit[0] & 1) << 5 | unit[1] >> 3);
                    temporal = Math.Min(temporal, unit[1] & 7);
                    BinaryPrimitives.WriteUInt16BigEndian(b[o..], (ushort)unit.Length);
                    unit.CopyTo(b[(o + 2)..]);
                    o += 2 + unit.Length;
                }
                b[0] = (byte)(Aggregation << 1 | layer >> 5);
                b[1] = (byte)(layer << 3 | temporal);
                send(b[..o], i == units.Count);
                continue;
            }

            var nal = picture.Slice(units[i].Start, units[i].Length);
            bool lastUnit = ++i == units.Count;
            if (nal.Length <= maxPayload) { send(nal, lastUnit); continue; }

            int type = TypeOf(nal[0]);
            b[0] = (byte)(nal[0] & 0x81 | Fragmentation << 1);
            b[1] = nal[1];
            nal = nal[2..];
            for (bool first = true; nal.Length > 0; first = false)
            {
                int n = Math.Min(nal.Length, maxPayload - 3);
                bool end = n == nal.Length;
                b[2] = (byte)((first ? 0x80 : 0) | (end ? 0x40 : 0) | type);
                nal[..n].CopyTo(b[3..]);
                send(b[..(n + 3)], end && lastUnit);
                nal = nal[n..];
            }
        }
    }
}
