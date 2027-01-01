using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// The light a display in HDR gives, as it told Windows itself
    /// (DXGI_OUTPUT_DESC1): where its colors and its white lie (CIE 1931), and
    /// its darkest and its brightest in nits. An HDR stream tells it on, so that
    /// the viewer's display knows what the picture was made for.
    /// </summary>
    internal readonly record struct DisplayLight((float X, float Y) Red, (float X, float Y) Green, (float X, float Y) Blue, (float X, float Y) White,
        float Darkest, float Brightest)
    {
        /// <summary>That of an output in HDR, or null of one that is not in
        /// it.</summary>
        public static unsafe DisplayLight? Of(nint output)
        {
            nint newer = Com.Query(output, IID_IDXGIOutput6);
            if (newer == 0) return null;
            try
            {
                const int ColorSpace = 100, Primaries = 104, Luminance = 136;
                byte* desc = stackalloc byte[160]; // as in IsHdr
                if (((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(newer, 27))(newer, desc) != 0 || *(int*)(desc + ColorSpace) != COLOR_SPACE_HDR) return null;
                float* at = (float*)(desc + Primaries), nits = (float*)(desc + Luminance);
                return new((at[0], at[1]), (at[2], at[3]), (at[4], at[5]), (at[6], at[7]), nits[0], nits[1]);
            }
            finally { Release(ref newer); }
        }

        /// <summary>
        /// Two messages in front of a key picture's first slice, each in a unit
        /// of its own: the display the picture was made on (ITU-T H.265 D.2.28),
        /// with green, blue and red in that order, and how bright the picture
        /// gets (D.2.35). Nobody knows the second of a screen before it was
        /// shown, and 0 says so there. Sunshine says the same
        /// (src/platform/windows/display_base.cpp).
        /// </summary>
        public byte[] Said()
        {
            const byte MessageAhead = 39 << 1, LowestLayer = 1, Display = 137, Content = 144;
            var display = new SetBits([MessageAhead, LowestLayer, Display, 24]);
            foreach (var (x, y) in (ReadOnlySpan<(float, float)>)[Green, Blue, Red, White])
            {
                display.Put(Steps(x, 50_000, ushort.MaxValue), 16);
                display.Put(Steps(y, 50_000, ushort.MaxValue), 16);
            }
            display.Put(Steps(Brightest, 10_000, uint.MaxValue), 32);
            // The black of a display in HDR lies far below 1 nit. Samsung's OLED panel ATNA60HS05 names 5 where Windows reads it, in
            // its EDID's DisplayID part, and 0.0002 in the part for HDR. A player that is told 5 shows all that is darker as black
            // (libplacebo, src/tone_mapping.c).
            display.Put(Steps(Darkest < 1 ? Darkest : 0, 10_000, uint.MaxValue), 32);
            var content = new SetBits([MessageAhead, LowestLayer, Content, 4]);
            content.Put(0, 32);
            return [0, 0, 1, .. display.ToSet(), 0, 0, 1, .. content.ToSet()];
        }

        /// <summary>A number in so many steps to one. What makes no sense counts
        /// as 0, which stands for unknown.</summary>
        private static uint Steps(float value, int perOne, uint most) => value > 0 ? (uint)Math.Min(Math.Round(value * (double)perOne), most) : 0;
    }
}
