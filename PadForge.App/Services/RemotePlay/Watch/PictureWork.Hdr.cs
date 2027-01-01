using PadForge.Services.RemotePlay.Watch;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// Another PC's picture with 10 bits or in HDR, on its way to a window. Its
    /// shader is made when the first one comes, or ahead of it by
    /// <see cref="PrepareHdr"/>.
    ///
    /// <para>On a display that shows HDR the picture's numbers go to the screen
    /// as they are, because the swap chain takes PQ with BT.2020 as well.
    /// Moonlight does the same (app/streaming/video/ffmpeg-renderers/d3d11va.cpp).
    /// On any other display Windows would cut off all that is brighter than its
    /// white, so the picture is brought to ordinary color here.</para>
    /// </summary>
    internal sealed unsafe partial class PictureWork
    {
        private const string HdrShaders = Shaders + """

            #define Steps Unused // so many steps of 10 bits a 1 stands for: 65535 / 64 in P010, and 1020 in NV12
            #define Peak White   // the brightest light of an HDR picture in PQ that becomes ordinary, or 0 when its numbers stay as they are

            // As Rgb, with 10 bits.
            float3 Deep(float2 uv)
            {
                float y = (Take(uv).r * Steps - 64 * (1 - Whole)) / (876 + 147 * Whole);
                float2 c = (Colors.SampleLevel(Smooth, uv + float2(Half, 0), 0).rg * Steps - 512) / (896 + 127 * Whole);
                float r = y + 2 * (1 - Red) * c.y, b = y + 2 * (1 - Blue) * c.x;
                return float3(r, (y - Red * r - Blue * b) / (1 - Red - Blue), b);
            }

            // PQ (SMPTE ST 2084), where 1 is 10,000 nits: from the numbers to light, and back.
            static const float M1 = 0.1593017578125, M2 = 78.84375, C1 = 0.8359375, C2 = 18.8515625, C3 = 18.6875;
            float3 Light(float3 v)
            {
                float3 p = pow(saturate(v), 1 / M2);
                return pow(max(p - C1, 0) / (C2 - C3 * p), 1 / M1);
            }
            float Pq(float light)
            {
                float p = pow(saturate(light), M1);
                return pow((C1 + C2 * p) / (1 + C3 * p), M2);
            }

            // PQ with BT.2020 to sRGB, whose white is 203 nits (ITU-R BT.2408). What is brighter gets less and less room up to there,
            // by the curve of ITU-R BT.2390 (5.4.1), and what is dark stays as it is. It goes by the brightest of the three colors,
            // and the other two follow, which keeps the hue.
            float3 Tamed(float3 v)
            {
                const float SdrWhite = 203.0 / 10000, WhitePq = 0.5806888;
                v = Light(v);
                // BT.2020's primaries to BT.709's (ITU-R BT.2407). A color that those cannot make has a part below 0.
                v = max(float3(dot(v, float3(1.6605, -0.5876, -0.0728)), dot(v, float3(-0.1246, 1.1329, -0.0083)), dot(v, float3(-0.0182, -0.1006, 1.1187))), 0);
                float most = max(v.r, max(v.g, v.b)), x = Pq(most) / Peak, white = WhitePq / Peak, knee = 1.5 * white - 0.5;
                float t = saturate((x - knee) / max(1 - knee, 1e-4));
                if (x > knee) x = ((2 * t - 3) * t * t + 1) * knee + ((t - 2) * t + 1) * t * (1 - knee) + (3 - 2 * t) * t * t * white;
                v = min(v * (Light(x * Peak).r / max(most, 1e-9) / SdrWhite), 1);
                return v <= 0.0031308 ? 12.92 * v : 1.055 * pow(abs(v), 1 / 2.4) - 0.055;
            }

            float4 WatchedDeep(Corner c) : SV_Target
            {
                float2 d = fwidth(c.uv) * 0.25;
                float3 v;
                [branch] if (Shrinks == 0) v = Deep(c.uv);
                else v = (Deep(c.uv - d) + Deep(c.uv + d) + Deep(c.uv + float2(d.x, -d.y)) + Deep(c.uv + float2(-d.x, d.y))) / 4;
                [branch] if (Peak > 0) v = Tamed(v);
                return float4(v, 1);
            }
            """;

        /// <summary>The formats of P010's two planes: R16 and R16G16.</summary>
        private const uint FormatR16 = 56, FormatR16G16 = 35;

        /// <summary>White in an ordinary picture, in nits (ITU-R
        /// BT.2408).</summary>
        private const float SdrWhite = 203;

        private static readonly Lazy<byte[]> s_compiledHdr = new(() => Compile("WatchedDeep", "ps_4_0", HdrShaders));

        private nint _watchedDeep;

        /// <summary>Compiles the shader on a thread of its own, so that the first
        /// HDR picture does not wait for it.</summary>
        public static void PrepareHdr()
        {
            if (!s_compiledHdr.IsValueCreated) ThreadPool.QueueUserWorkItem(_ => { try { _ = s_compiledHdr.Value; } catch (Exception) { } }); // the first picture says why
        }

        /// <summary>Another PC's picture at a place in the target, and black
        /// around it.</summary>
        /// <param name="asIs">The target takes the numbers of an HDR picture. Off
        /// makes an ordinary one of it.</param>
        public void Watched(WatchPicture picture, bool asIs, nint target, int width, int height, (int X, int Y, int Width, int Height) at)
        {
            var colors = picture.Colors;
            if (!picture.Ten && !colors.Pq)
            {
                Watched(picture.Texture, picture.Width, colors, target, width, height, at);
                return;
            }
            if (_watchedDeep == 0) _watchedDeep = Shader(15, s_compiledHdr.Value); // CreatePixelShader
            nint into = Target(target, 0);
            float* black = stackalloc float[4] { 0, 0, 0, 1 };
            ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Slot(_context, 50))(_context, into, black); // ClearRenderTargetView
            var settings = At(at, width, height);
            settings.Shrinks = at.Width < picture.Width ? 1 : 0;
            settings.Half = 0.5f / picture.Width;
            (settings.Red, settings.Blue, settings.Whole) = (colors.Red, colors.Blue, colors.Whole ? 1 : 0);
            settings.White = colors.Pq && !asIs ? (float)PqOf(Math.Clamp(picture.Light.Peak, SdrWhite, 10000)) : 0;
            settings.Unused = picture.Ten ? 65535f / 64 : 1020;
            var (light, color) = picture.Ten ? (FormatR16, FormatR16G16) : (FormatR8, FormatR8G8);
            Draw(_watchedDeep, 0, View(picture.Texture, light), into, width, height, settings, View(picture.Texture, color));
        }

        /// <summary>A light as a number of PQ from 0 to 1 (SMPTE ST
        /// 2084).</summary>
        internal static double PqOf(double nits)
        {
            double p = Math.Pow(nits / 10000, 0.1593017578125);
            return Math.Pow((0.8359375 + 18.8515625 * p) / (1 + 18.6875 * p), 78.84375);
        }
    }
}
