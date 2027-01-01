using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// What an HDR stream says of its light: the display it was made on, and how
    /// bright its pictures get. It travels in two messages ahead of a key
    /// picture (ITU-T H.265, annex D, payloads 137 and 144). The fields lie as
    /// in Windows' DXGI_HDR_METADATA_HDR10 (dxgi1_5.h), which a swap chain
    /// takes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal record struct PictureLight
    {
        /// <summary>Where the display's primaries and its white lie (CIE 1931),
        /// in steps of 0.00002.</summary>
        public ushort RedX, RedY, GreenX, GreenY, BlueX, BlueY, WhiteX, WhiteY;

        /// <summary>The display's brightest light in nits, and its darkest in
        /// steps of 0.0001 nits.</summary>
        public uint Brightest, Darkest;

        /// <summary>The brightest pixel, and the average of the brightest picture,
        /// in nits. 0 when the stream does not know.</summary>
        public ushort MostInPixel, MostInPicture;

        /// <summary>The stream names the display it was made on.</summary>
        public readonly bool HasDisplay => Brightest > 0 && RedX > 0 && GreenY > 0 && BlueX > 0 && WhiteY > 0;

        /// <summary>The brightest light that the pictures are made for, in
        /// nits. A stream that says nothing counts as made for 1000, as in
        /// Chromium (ui/gfx/hdr_metadata.cc).</summary>
        public readonly float Peak => MostInPixel > 0 ? MostInPixel : Brightest > 0 ? Brightest : 1000;

        /// <summary>Takes what a unit of messages says of the light (7.3.5), and
        /// leaves everything else alone. A unit that ends too soon says
        /// nothing.</summary>
        /// <param name="unit">It with its two bytes in front.</param>
        public void Read(ReadOnlySpan<byte> unit)
        {
            const int Longest = 256; // the two are short, and what lies behind a long message is not looked for
            const int Display = 137, DisplayBytes = 24, Content = 144, ContentBytes = 4, More = 0xFF;
            Span<byte> room = stackalloc byte[Longest];
            int count = 0, zeros = 0;
            foreach (byte b in unit[2..])
            {
                if (count == Longest) break;
                if (zeros >= 2 && b == 3) { zeros = 0; continue; } // it only keeps a start code from coming up by chance
                zeros = b == 0 ? zeros + 1 : 0;
                room[count++] = b;
            }
            ReadOnlySpan<byte> left = room[..count];
            while (Number(ref left, out int type) && Number(ref left, out int size) && size <= left.Length)
            {
                var body = left[..size];
                left = left[size..];
                if (type == Display && size >= DisplayBytes)
                {
                    static ushort At(ReadOnlySpan<byte> bytes, int place) => BinaryPrimitives.ReadUInt16BigEndian(bytes[(2 * place)..]);
                    (GreenX, GreenY, BlueX, BlueY) = (At(body, 0), At(body, 1), At(body, 2), At(body, 3));
                    (RedX, RedY, WhiteX, WhiteY) = (At(body, 4), At(body, 5), At(body, 6), At(body, 7));
                    Brightest = (uint)Math.Round(BinaryPrimitives.ReadUInt32BigEndian(body[16..]) / 10000.0); // it travels in the steps of the darkest
                    Darkest = BinaryPrimitives.ReadUInt32BigEndian(body[20..]);
                }
                else if (type == Content && size >= ContentBytes) (MostInPixel, MostInPicture) = (BinaryPrimitives.ReadUInt16BigEndian(body), BinaryPrimitives.ReadUInt16BigEndian(body[2..]));
            }

            // Each byte of 255 says that another one follows, which is added.
            static bool Number(ref ReadOnlySpan<byte> bytes, out int value)
            {
                value = 0;
                while (bytes.Length > 0)
                {
                    int next = bytes[0];
                    bytes = bytes[1..];
                    value += next;
                    if (next != More) return true;
                }
                return false;
            }
        }
    }
}
