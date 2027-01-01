namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// The parameter sets in front of a key frame, as
    /// <see cref="H264Headers"/> is for H.264. HEVC has one more, for the whole
    /// video, and it comes first.
    /// </summary>
    internal static class HevcHeaders
    {
        public const int LastSlice = 31, VideoSet = 32, SequenceSet = 33, PictureSet = 34;

        private static ReadOnlySpan<byte> StartCode => [0, 0, 1];

        /// <summary>What a NAL unit is that begins with this byte (ITU-T H.265,
        /// 7.3.1.2).</summary>
        public static int TypeOf(byte first) => first >> 1 & 0x3F;

        /// <summary>Whether the video parameter set comes before the first
        /// slice.</summary>
        public static bool StartWith(ReadOnlySpan<byte> picture) => FirstSet(picture, VideoSet) >= 0;

        /// <summary>The key frame whose parameter sets say that no picture
        /// overtakes another, and name the colors. A decoder would hold pictures
        /// back and guess the colors without that, as in
        /// <see cref="H264Headers.Complete"/>. Most of them go by the sequence's
        /// set, and Safari by the video's (RTCVideoDecoderH265.mm in
        /// WebKit).</summary>
        /// <param name="light">For a picture in HDR the messages that go in front
        /// of its first slice (<see cref="DisplayLight.Said"/>), and null for an
        /// ordinary one.</param>
        public static ReadOnlySpan<byte> Complete(ReadOnlySpan<byte> picture, byte[] light = null)
        {
            picture = With(With(picture, VideoSet, CompleteVideo), SequenceSet, light == null ? CompleteSequence : CompleteHdrSequence);
            if (light == null) return picture;
            int at = FirstSlice(picture);
            return (byte[])[.. picture[..at], .. light, .. picture[at..]];
        }

        private static ReadOnlySpan<byte> With(ReadOnlySpan<byte> picture, int kind, Action<SetBits> complete)
        {
            int at = FirstSet(picture, kind);
            if (at < 0) return picture;
            int next = picture[at..].IndexOf(StartCode), end = next < 0 ? picture.Length : at + next;
            while (picture[end - 1] == 0) end--;
            var bits = new SetBits(picture[at..end]);
            complete(bits);
            return (byte[])[.. picture[..at], .. bits.ToSet(), .. picture[end..]];
        }

        /// <summary>Its first part (7.3.2.1).</summary>
        private static void CompleteVideo(SetBits bits)
        {
            bits.Take(16 + 4 + 2 + 6);
            int layers = (int)bits.Take(3);
            bits.Take(1 + 16);
            HevcSequence.PassProfile(bits, layers);
            var overtaking = new List<(int At, int Count)>();
            HevcSequence.ReadNeeds(bits, layers, overtaking);
            bits.Reopen();
            Clear(bits, overtaking);
        }

        private static void CompleteSequence(SetBits bits) => CompleteSequence(bits, false);

        private static void CompleteHdrSequence(SetBits bits) => CompleteSequence(bits, true);

        private static void CompleteSequence(SetBits bits, bool hdr)
        {
            var set = new HevcSequence(bits);
            bits.Cut();
            Clear(bits, set.Overtaking);
            bits.PutColors(hdr);
            bits.Put(0, 7); // no place of the colors, not gray, two times nothing about fields, no smaller part to show, no clock, no limits
            bits.Put(0, 1); // no extension of the set
        }

        private static void Clear(SetBits bits, List<(int At, int Count)> numbers)
        {
            for (int i = numbers.Count - 1; i >= 0; i--) bits.Clear(numbers[i].At, numbers[i].Count);
        }

        /// <summary>Where the set of a kind has its first byte, or -1.</summary>
        private static int FirstSet(ReadOnlySpan<byte> picture, int kind)
        {
            for (int at = 0; picture[at..].IndexOf(StartCode) is >= 0 and var next && at + next + 3 < picture.Length;)
            {
                at += next + 3;
                int type = TypeOf(picture[at]);
                if (type == kind) return at;
                if (type <= LastSlice) break;
            }
            return -1;
        }

        /// <summary>Where the start code of the first slice begins, or the
        /// picture's end when it has none.</summary>
        private static int FirstSlice(ReadOnlySpan<byte> picture)
        {
            for (int at = 0; picture[at..].IndexOf(StartCode) is >= 0 and var next && at + next + 3 < picture.Length;)
            {
                at += next + 3;
                if (TypeOf(picture[at]) <= LastSlice) return at - (at > 3 && picture[at - 4] == 0 ? 4 : 3);
            }
            return picture.Length;
        }
    }
}
