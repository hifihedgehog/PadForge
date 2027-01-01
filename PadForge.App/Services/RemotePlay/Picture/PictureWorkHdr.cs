namespace PadForge.Services.RemotePlay.Picture
{
    // The picture for a viewer with HDR. Up to the last step it holds light, as the display's own picture does: scRGB in
    // 16-bit floats, where 1.0 is 80 nits and a color outside of sRGB has a part below 0. So several pixels in one become the
    // light they give together, and the pointer goes over it as Windows lays one picture over another in HDR. The last step
    // writes BT.2020's colors with the curve of SMPTE ST 2084, in 10 bits, as ITU-R BT.2100 has them.
    internal sealed unsafe partial class PictureWork
    {
        /// <summary>They go with <see cref="Shaders"/>, and only a viewer with
        /// HDR has them compiled. White is the display's SDR white over 80 nits
        /// here, or 0 for what is in scRGB already.</summary>
        private const string ToHdrShaders = Shaders + """

            float3 Light(float3 v) { return (v <= 0.04045 ? v / 12.92 : pow(abs(v + 0.055) / 1.055, 2.4)) * White; }
            float3 Lit(float2 uv) { float3 v = Take(uv).rgb; return White > 0 ? Light(v) : v; }

            float4 HdrScene(Corner c) : SV_Target
            {
                float2 d = fwidth(c.uv) * 0.25 * Shrinks;
                return float4((Lit(c.uv - d) + Lit(c.uv + d) + Lit(c.uv + float2(d.x, -d.y)) + Lit(c.uv + float2(-d.x, d.y))) / 4, 1);
            }

            // Its colors come multiplied by their alpha, which has to happen in light.
            float4 HdrShape(Corner c) : SV_Target
            {
                float4 v = Shape(c);
                return float4(Light(v.rgb / max(v.a, 0.001)) * v.a, v.a);
            }

            // White becomes W - d * (2W - 1) over d. That is white over black, black over white, and like what is under it near the middle gray.
            float4 HdrInvert(Corner c) : SV_Target { return float4(Light(Shape(c).rgb), 1); }

            // One pixel's share of 10000 nits in each of BT.2020's colors (ITU-R BT.2087), with the curve over it.
            float3 Pq(int2 at)
            {
                static const float3x3 Wide =
                {
                    0.627403896, 0.329283038, 0.043313066,
                    0.069097289, 0.919540395, 0.011362316,
                    0.016391439, 0.088013308, 0.895595253,
                };
                float3 v = pow(saturate(mul(Wide, Picture.Load(int3(at, 0)).rgb) / 125), 0.1593017578125);
                return pow((0.8359375 + 18.8515625 * v) / (1 + 18.6875 * v), 78.84375);
            }
            static const float3 Bright = { 0.2627, 0.6780, 0.0593 };

            // One plane of P010 each, in limited range. The 10 bits stand in the upper ones of 16, and the six below them are 0:
            // an encoder leaves those out, and would make every number half a step too small.
            float HdrLuma(Corner c) : SV_Target { return round(dot(Pq(c.at.xy), Bright) * 876 + 64) * 64 / 65535; }

            // The six pixels around a color's place, weighted as in Chroma. They are averaged with the curve over them, as a screen puts them together again.
            float2 HdrChroma(Corner c) : SV_Target
            {
                int2 at = int2(c.at.xy) * 2, left = int2(max(at.x - 1, 0), at.y), right = int2(1, 0), down = int2(0, 1);
                float3 v = (Pq(left) + Pq(left + down) + 2 * (Pq(at) + Pq(at + down)) + Pq(at + right) + Pq(at + right + down)) / 8;
                float y = dot(v, Bright);
                return round(float2((v.b - y) / 1.8814, (v.r - y) / 1.4746) * 896 + 512) * 64 / 65535;
            }
            """;

        /// <summary>The formats of P010's two planes: R16 for the brightness,
        /// R16G16 at half the size for the color.</summary>
        private const uint FormatOne16 = 56, FormatTwo16 = 35;

        private const int SceneForHdr = 0, ShapeForHdr = 1, InvertForHdr = 2, LumaForHdr = 3, ChromaForHdr = 4;

        private static readonly Lazy<byte[][]> s_compiledToHdr = new(() =>
        [
            Compile("HdrScene", "ps_4_0", ToHdrShaders), Compile("HdrShape", "ps_4_0", ToHdrShaders), Compile("HdrInvert", "ps_4_0", ToHdrShaders),
            Compile("HdrLuma", "ps_4_0", ToHdrShaders), Compile("HdrChroma", "ps_4_0", ToHdrShaders),
        ]);

        /// <summary>Compiles them on another thread while the encoder opens, so
        /// that no viewer of the display waits for it. It takes 50 ms, once for as
        /// long as the program runs.</summary>
        public static void PrepareToSendHdr()
        {
            if (!s_compiledToHdr.IsValueCreated) Task.Run(() => s_compiledToHdr.Value);
        }

        private nint[] _hdr;

        private nint Hdr(int shader)
        {
            const int CreatePixelShader = 15;
            _hdr ??= Array.ConvertAll(s_compiledToHdr.Value, code => Shader(CreatePixelShader, code));
            return _hdr[shader];
        }

        /// <summary>As <see cref="Scene"/>, into a target in scRGB.</summary>
        /// <param name="sdrWhite">The display's SDR white in nits for an ordinary
        /// picture, and 0 for one in HDR.</param>
        public void HdrScene(nint picture, nint target, int width, int height, bool shrinks, int turn, float sdrWhite)
            => Draw(Hdr(SceneForHdr), 0, View(picture), Target(target, 0), width, height, new Settings
            {
                X0 = -1, Y0 = 1, X1 = 1, Y1 = -1, White = sdrWhite / 80, Turn = turn, Shrinks = shrinks ? 1 : 0,
            });

        /// <summary>As <see cref="Pointer"/>, over a picture in scRGB. Its white
        /// is the display's SDR white.</summary>
        public void HdrPointer(nint colors, nint invert, nint target, int width, int height, (float X, float Y, float Width, float Height) at, float sdrWhite)
        {
            var place = At(at, width, height) with { White = sdrWhite / 80 };
            if (colors != 0) Draw(Hdr(ShapeForHdr), _over, View(colors), Target(target, 0), width, height, place);
            if (invert != 0) Draw(Hdr(InvertForHdr), _invert, View(invert), Target(target, 0), width, height, place);
        }

        /// <summary>scRGB to P010 of the same size.</summary>
        public void ToP010(nint light, nint p010, int width, int height)
        {
            var all = new Settings { X0 = -1, Y0 = 1, X1 = 1, Y1 = -1, Turn = 1 };
            Draw(Hdr(LumaForHdr), 0, View(light), Target(p010, FormatOne16), width, height, all);
            Draw(Hdr(ChromaForHdr), 0, View(light), Target(p010, FormatTwo16), width / 2, height / 2, all);
        }
    }
}
