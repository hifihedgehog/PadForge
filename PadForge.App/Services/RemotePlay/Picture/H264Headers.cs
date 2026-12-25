namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// The parameter sets in front of a key frame. NVIDIA's and Windows' own
    /// encoder send them with each one. One that does not has them in its
    /// output type.
    /// </summary>
    internal static class H264Headers
    {
        private const int Slice = 1, KeySlice = 5, SequenceSet = 7;

        private static ReadOnlySpan<byte> StartCode => [0, 0, 1];

        /// <summary>Whether a sequence parameter set comes before the first
        /// slice.</summary>
        public static bool StartWith(ReadOnlySpan<byte> picture) => FirstSet(picture) >= 0;

        public static byte[] InFront(byte[] headers, ReadOnlySpan<byte> picture) => [.. headers, .. picture];

        /// <summary>
        /// The key frame with one and the same ending on its sequence parameter
        /// set, whichever encoder made it. It says that no picture overtakes
        /// another, since a decoder that is not told so may hold each one back
        /// until the next has come. And it names the colors
        /// <see cref="PictureWork"/> makes, which a browser would have to guess.
        /// Windows' own encoder leaves them out. libwebrtc completes the set the
        /// same way (common_video/h264/sps_vui_rewriter.cc).
        /// </summary>
        public static ReadOnlySpan<byte> Complete(ReadOnlySpan<byte> picture)
        {
            int at = FirstSet(picture);
            if (at < 0) return picture;
            int next = picture[at..].IndexOf(StartCode), end = next < 0 ? picture.Length : at + next;
            while (picture[end - 1] == 0) end--;
            return (byte[])[.. picture[..at], .. Ending(picture[at..end]), .. picture[end..]];
        }

        /// <summary>Where the set's first byte is, or -1.</summary>
        private static int FirstSet(ReadOnlySpan<byte> picture)
        {
            for (int at = 0; picture[at..].IndexOf(StartCode) is >= 0 and var next && at + next + 3 < picture.Length;)
            {
                at += next + 3;
                int kind = picture[at] & 0x1F;
                if (kind == SequenceSet) return at;
                if (kind is >= Slice and <= KeySlice) break;
            }
            return -1;
        }

        /// <summary>The set (ITU-T H.264, 7.3.2.1.1) up to its last part, which
        /// is the one a decoder does without (E.1.1), and then that part
        /// anew.</summary>
        private static byte[] Ending(ReadOnlySpan<byte> set)
        {
            const int Baseline = 66, Main = 77, Extended = 88;
            var bits = new SetBits(set);
            uint profile = bits.Take(16) & 0xFF;
            bits.Take(16); // the constraints and the level
            bits.Number();
            if (profile is not (Baseline or Main or Extended))
            {
                bits.Number(); // the color format, and the bits of a color
                bits.Number();
                bits.Number();
                bits.Take(1);
                if (bits.Take(1) != 0)
                    for (int list = 0; list < 8; list++)
                        if (bits.Take(1) != 0) PassList(bits, list < 6 ? 16 : 64);
            }
            bits.Number();
            uint order = bits.Number();
            if (order == 0) bits.Number();
            else if (order == 1)
            {
                bits.Take(1);
                bits.Number();
                bits.Number();
                for (uint n = bits.Number(); n > 0; n--) bits.Number();
            }
            uint references = bits.Number();
            bits.Take(1);
            bits.Number(); // the width and the height
            bits.Number();
            if (bits.Take(1) == 0) bits.Take(1);
            bits.Take(1);
            if (bits.Take(1) != 0) for (int side = 0; side < 4; side++) bits.Number();

            bits.Cut();
            bits.PutColors();
            bits.Put(0, 5); // no place of the colors, no clock, no buffer models, no fields
            bits.Put(1, 1);
            bits.Put(1, 1); // motion may point outside. The four numbers after it are what holds without them.
            bits.PutNumber(2);
            bits.PutNumber(1);
            bits.PutNumber(16);
            bits.PutNumber(16);
            bits.PutNumber(0); // no picture overtakes another
            bits.PutNumber(references); // and a decoder needs to keep no more than these
            return bits.ToSet();
        }

        /// <summary>Passes over one scaling list (7.3.2.1.1.1).</summary>
        private static void PassList(SetBits bits, int count)
        {
            for (int i = 0, next = 8, last = 8; i < count && next != 0; i++)
            {
                next = last + bits.Signed() & 0xFF;
                if (next != 0) last = next;
            }
        }
    }
}
