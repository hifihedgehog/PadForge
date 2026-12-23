using System.Buffers.Binary;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>Takes the RTP payloads of one picture in order. The last one gets the marker bit.</summary>
internal delegate void RtpPayload(ReadOnlySpan<byte> payload, bool last);

/// <summary>
/// H.264 in RTP, packetization mode 1 (RFC 6184): small NAL units together
/// in a STAP-A (5.7.1), one alone as itself (5.6), a large one in FU-A
/// pieces (5.8). The same shapes as FFmpeg libavformat/rtpenc_h264_hevc.c
/// (nal_send, ff_rtp_send_h264_hevc).
/// </summary>
internal static class RtpH264
{
    private const int StapA = 24, FuA = 28;

    public static void Split(ReadOnlySpan<byte> picture, int maxPayload, RtpPayload send)
    {
        // Slices and parameter sets travel. No receiver needs the rest to decode: SEI, access unit delimiters, end markers, filler.
        var units = AnnexB.Units(picture);
        for (int i = units.Count - 1; i >= 0; i--) if ((picture[units[i].Start] & 31) is not (>= 1 and <= 5 or 7 or 8)) units.RemoveAt(i);

        Span<byte> b = stackalloc byte[maxPayload];
        for (int i = 0; i < units.Count;)
        {
            int together = i, size = 1;
            while (together < units.Count && size + 2 + units[together].Length <= maxPayload) size += 2 + units[together++].Length;
            if (together - i > 1)
            {
                int importance = 0, o = 1;
                for (; i < together; i++)
                {
                    var unit = picture.Slice(units[i].Start, units[i].Length);
                    importance = Math.Max(importance, unit[0] & 0x60);
                    BinaryPrimitives.WriteUInt16BigEndian(b[o..], (ushort)unit.Length);
                    unit.CopyTo(b[(o + 2)..]);
                    o += 2 + unit.Length;
                }
                b[0] = (byte)(importance | StapA);
                send(b[..o], i == units.Count);
                continue;
            }

            var nal = picture.Slice(units[i].Start, units[i].Length);
            bool lastUnit = ++i == units.Count;
            if (nal.Length <= maxPayload) { send(nal, lastUnit); continue; }

            byte header = nal[0];
            nal = nal[1..];
            for (bool first = true; nal.Length > 0; first = false)
            {
                int n = Math.Min(nal.Length, maxPayload - 2);
                bool end = n == nal.Length;
                b[0] = (byte)(header & 0x60 | FuA);
                b[1] = (byte)((first ? 0x80 : 0) | (end ? 0x40 : 0) | header & 31);
                nal[..n].CopyTo(b[2..]);
                send(b[..(n + 2)], end && lastUnit);
                nal = nal[n..];
            }
        }
    }
}
