using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Services.RemotePlay.Picture;
using Card = PadForge.Tests.RemotePlayPictureTests.Card;

namespace PadForge.Tests
{
    /// <summary>
    /// The picture for a viewer with HDR: its numbers against ITU-R BT.2100 and
    /// SMPTE ST 2084, and what the stream says of itself. The drawing runs on
    /// Windows' own software renderer.
    /// </summary>
    public class RemotePlayHdrTests
    {
        // ─────────────────────────────────────────────
        //  The standards, in double precision
        // ─────────────────────────────────────────────

        private static readonly double[][] s_srgb = [[0.64, 0.33], [0.30, 0.60], [0.15, 0.06]], s_wide = [[0.708, 0.292], [0.170, 0.797], [0.131, 0.046]];

        /// <summary>scRGB's light in BT.2020's colors, and back, from where their
        /// primaries lie.</summary>
        private static readonly double[][] s_toWide = Times(Turned(ToXyz(s_wide)), ToXyz(s_srgb)), s_toSrgb = Turned(s_toWide);

        private static double[][] Times(double[][] a, double[][] b) => [.. a.Select(row => Enumerable.Range(0, 3).Select(j => Enumerable.Range(0, 3).Sum(k => row[k] * b[k][j])).ToArray())];
        private static double[] Times(double[][] a, double[] v) => [.. a.Select(row => row[0] * v[0] + row[1] * v[1] + row[2] * v[2])];

        private static double[][] Turned(double[][] m)
        {
            double Part(int r, int c) => m[(r + 1) % 3][(c + 1) % 3] * m[(r + 2) % 3][(c + 2) % 3] - m[(r + 1) % 3][(c + 2) % 3] * m[(r + 2) % 3][(c + 1) % 3];
            double all = Enumerable.Range(0, 3).Sum(c => m[0][c] * Part(0, c));
            return [.. Enumerable.Range(0, 3).Select(r => Enumerable.Range(0, 3).Select(c => Part(c, r) / all).ToArray())];
        }

        private static double[][] ToXyz(double[][] primaries)
        {
            static double[] Lifted(double x, double y) => [x / y, 1, (1 - x - y) / y];
            double[][] each = [.. primaries.Select(p => Lifted(p[0], p[1]))], columns = [.. Enumerable.Range(0, 3).Select(r => each.Select(e => e[r]).ToArray())];
            double[] share = Times(Turned(columns), Lifted(0.3127, 0.3290));
            return [.. columns.Select(row => row.Select((v, i) => v * share[i]).ToArray())];
        }

        /// <summary>The share of its range at which the curve of SMPTE ST 2084
        /// puts so many nits.</summary>
        private static double Curve(double nits)
        {
            const double m1 = 2610 / 16384.0, m2 = 2523 / 4096.0 * 128, c1 = 3424 / 4096.0, c2 = 2413 / 4096.0 * 32, c3 = 2392 / 4096.0 * 32;
            double y = Math.Pow(Math.Clamp(nits / 10000, 0, 1), m1);
            return Math.Pow((c1 + c2 * y) / (1 + c3 * y), m2);
        }

        /// <summary>The curve over scRGB in BT.2020's colors.</summary>
        private static double[] Encoded(double[] scRgb) => [.. Times(s_toWide, scRgb).Select(v => Curve(v * 80))];

        private static double Bright(double[] v) => 0.2627 * v[0] + 0.6780 * v[1] + 0.0593 * v[2];

        // The numbers of BT.2100's table 9 for 10 bits in limited range.
        private static double Luma(double[] v) => 876 * Bright(v) + 64;
        private static (double Blue, double Red) Color(double[] v) => (896 * (v[2] - Bright(v)) / 1.8814 + 512, 896 * (v[0] - Bright(v)) / 1.4746 + 512);

        // ─────────────────────────────────────────────
        //  The card
        // ─────────────────────────────────────────────

        private static uint[] Floats(IEnumerable<double[]> scRgb) => MemoryMarshal.Cast<Half, uint>(scRgb.SelectMany(c => new[] { (Half)c[0], (Half)c[1], (Half)c[2], (Half)1 }).ToArray()).ToArray();

        /// <summary>A target in scRGB.</summary>
        private static nint Light(Card card, int width, int height) => card.Texture(width, height, null, ScreenDxgi.FORMAT_R16G16B16A16_FLOAT);

        /// <summary>The numbers of both planes, the colors in pairs. The six bits
        /// below the ten are empty in each.</summary>
        private static (int[] Luma, int[] Color) Numbers(Card card, nint light, int width, int height)
        {
            const uint Staging = 3, ProcessorReads = 0x20000;
            nint made = card.Gpu.Texture(width, height, StreamGpu.FormatP010, StreamGpu.ShaderDraws), staging = card.Gpu.Texture(width, height, StreamGpu.FormatP010, 0, usage: Staging, access: ProcessorReads);
            card.Work.ToP010(light, made, width, height);
            card.Gpu.Copy(made, staging);
            Assert.Equal(0, card.Gpu.Map(staging, StreamGpu.MapRead, 0, out var mapped));
            var numbers = new List<int>();
            for (int y = 0; y < height * 3 / 2; y++)
                foreach (ushort number in MemoryMarshal.Cast<byte, ushort>(mapped.Row(y, 2 * width)))
                {
                    Assert.Equal(0, number & 63);
                    numbers.Add(number >> 6);
                }
            card.Gpu.Unmap(staging);
            card.Work.Forget();
            Marshal.Release(staging);
            Marshal.Release(made);
            return ([.. numbers[..(width * height)]], [.. numbers[(width * height)..]]);
        }

        private static void Near(double right, int got) => Assert.InRange(got, right - 1, right + 1);

        /// <summary>White, red, green and blue of sRGB and of BT.2020 at 80, 203,
        /// 1000, 4000 and 10000 nits. In P010 each has the numbers that the
        /// standards give it, to one. Those of white are well known: 203 nits are
        /// 573, 1000 are 723 and 10000 are 940.</summary>
        [Fact]
        public void EveryLight_HasTheNumbersOfTheStandards()
        {
            const int Patch = 8, Inside = 4; // pixels across, and one whose color has neighbors of the same patch alone
            double[] levels = [80, 203, 1000, 4000, 10000];
            var patches = new List<double[]>();
            foreach (bool wide in new[] { false, true })
                foreach (double[] share in new double[][] { [1, 1, 1], [1, 0, 0], [0, 1, 0], [0, 0, 1] })
                    foreach (double nits in levels)
                    {
                        double[] light = [.. share.Select(c => c * nits / 80)];
                        patches.Add([.. (wide ? Times(s_toSrgb, light) : light).Select(c => (double)(Half)c)]); // as Windows hands it over
                    }
            int width = patches.Count * Patch;
            using var card = new Card();
            nint picture = card.Texture(width, 1, Floats(patches.SelectMany(p => Enumerable.Repeat(p, Patch))), ScreenDxgi.FORMAT_R16G16B16A16_FLOAT), drawn = Light(card, width, 2);
            card.Work.HdrScene(picture, drawn, width, 2, false, 1, 0);
            var (luma, color) = Numbers(card, drawn, width, 2);
            for (int i = 0; i < patches.Count; i++)
            {
                double[] encoded = Encoded(patches[i]);
                var (blue, red) = Color(encoded);
                int at = i * Patch + Inside;
                Near(Luma(encoded), luma[at]);
                Near(Luma(encoded), luma[width + at]);
                Near(blue, color[at]);
                Near(red, color[at + 1]);
            }
            Assert.Equal([490, 573, 723, 855, 940], Enumerable.Range(0, levels.Length).Select(i => luma[i * Patch + Inside]));
            for (int i = 0; i < levels.Length; i++) Assert.Equal((512, 512), (color[i * Patch + Inside], color[i * Patch + Inside + 1]));
        }

        /// <summary>A color sits at the left pixel of each pair and between two
        /// rows, where HEVC has it when a stream does not say. It is a quarter, a
        /// half and a quarter of the pixels around it, taken with the curve over
        /// them. An ordinary picture, as a display has just after it left HDR, goes
        /// into the stream with its white at the display's.</summary>
        [Fact]
        public void EveryColor_SitsWhereItBelongs()
        {
            const int w = 16, h = 6;
            const float white = 1000;
            var random = new Random(5);
            uint[] pixels = [.. Enumerable.Range(0, w * h).Select(_ => 0xFF000000 | (uint)random.Next(1 << 24))];
            using var card = new Card();
            nint light = Light(card, w, h);
            card.Work.HdrScene(card.Texture(w, h, pixels), light, w, h, false, 1, white);
            var (luma, color) = Numbers(card, light, w, h);
            double[] At(int x, int y)
            {
                uint p = pixels[y * w + Math.Max(x, 0)];
                return Encoded([.. new[] { 16, 8, 0 }.Select(k => (p >> k & 0xFF) / 255.0).Select(v => (v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)) * white / 80)]);
            }
            for (int i = 0; i < w * h; i++) Near(Luma(At(i % w, i / w)), luma[i]);
            for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x += 2)
                {
                    double[] around = [.. Enumerable.Range(0, 3).Select(c => new[] { y, y + 1 }.Sum(row => At(x - 1, row)[c] + 2 * At(x, row)[c] + At(x + 1, row)[c]) / 8)];
                    var (blue, red) = Color(around);
                    Near(blue, color[y / 2 * w + x]);
                    Near(red, color[y / 2 * w + x + 1]);
                }
        }

        /// <summary>A smaller picture has the light of the pixels it was made of:
        /// stripes of 1000 nits and of none become 500, at half the size and at a
        /// quarter.</summary>
        [Theory]
        [InlineData(2)]
        [InlineData(4)]
        public void ASmallerPicture_HasTheSameLight(int times)
        {
            const int w = 64;
            using var card = new Card();
            nint picture = card.Texture(w, 1, Floats(Enumerable.Range(0, w).Select(x => Enumerable.Repeat(x % 2 * 12.5, 3).ToArray())), ScreenDxgi.FORMAT_R16G16B16A16_FLOAT), light = Light(card, w / times, 2);
            card.Work.HdrScene(picture, light, w / times, 2, true, 1, 0);
            Assert.All(Numbers(card, light, w / times, 2).Luma, number => Near(876 * Curve(500) + 64, number));
        }

        /// <summary>The pointer's white is as bright as the display's ordinary
        /// white. What shows through it, and its soft edges, mix in light, as
        /// Windows mixes them in HDR. What inverts is white over black, and black
        /// over white and over anything brighter.</summary>
        [Fact]
        public void ThePointer_IsAsBrightAsTheDesktop()
        {
            const int w = 8, h = 8;
            const float white = 240;
            var all = (0f, 0f, (float)w, (float)h);
            using var card = new Card();
            nint Shape(uint color) => card.Texture(w, h, Enumerable.Repeat(color, w * h).ToArray());
            nint opaque = Shape(0xFFFFFFFF), half = Shape(0x80808080), shadow = Shape(0x80000000), gray = Shape(0xFF808080), inverts = Shape(0xFFFFFFFF);
            double middle = Math.Pow((128 / 255.0 + 0.055) / 1.055, 2.4), part = 128 / 255.0;
            foreach (var (colors, invert, under, nits) in new (nint, nint, double, double)[]
            {
                (opaque, 0, 0, white), (opaque, 0, 1000, white), (gray, 0, 1000, white * middle),
                (half, 0, 0, white * part), (half, 0, 1000, white * part + 1000 * (1 - part)), (shadow, 0, white, white * (1 - part)),
                (0, inverts, 0, white), (0, inverts, white, 0), (0, inverts, 1000, 0),
            })
            {
                nint ground = card.Texture(w, 1, Floats(Enumerable.Repeat(Enumerable.Repeat(under / 80, 3).ToArray(), w)), ScreenDxgi.FORMAT_R16G16B16A16_FLOAT), light = Light(card, w, h);
                card.Work.HdrScene(ground, light, w, h, false, 1, 0);
                card.Work.HdrPointer(colors, invert, light, w, h, all, white);
                Assert.All(Numbers(card, light, w, h).Luma, number => Near(876 * Curve(nits) + 64, number));
            }
        }

        // ─────────────────────────────────────────────
        //  What the stream says
        // ─────────────────────────────────────────────

        private static readonly DisplayLight s_display = new((0.68f, 0.32f), (0.265f, 0.69f), (0.15f, 0.06f), (0.3127f, 0.329f), 0.005f, 1000);

        /// <summary>The display and the content, each in a unit of its own (ITU-T
        /// H.265 D.2.28 and D.2.35): green, blue, red and white in steps of 0.00002,
        /// then the brightest and the darkest in steps of 0.0001 nits, then two
        /// zeros for what nobody knows.</summary>
        private const string Said = "000001" + "4E018918" + "33C286C4" + "1D4C0BB8" + "84D03E80" + "3D134042" + "00989680" + "0000030032" + "80" + "000001" + "4E019004" + "000003000080";

        /// <summary>The display's own numbers go into the stream. One that Windows
        /// knows nothing of says nothing, in zeros.</summary>
        [Fact]
        public void TheDisplaysLight_GoesIntoTheStream()
        {
            Assert.Equal(Said, Convert.ToHexString(s_display.Said()));
            string zeros = "0000" + string.Concat(Enumerable.Repeat("030000", 11)); // 24 of them, with what keeps a start code from coming up by chance
            Assert.Equal("000001" + "4E018918" + zeros + "80" + Said[^26..], Convert.ToHexString(default(DisplayLight).Said()));
        }

        /// <summary>A black of 1 nit or more is a mistake in what a panel says of
        /// itself, and the stream leaves it open.</summary>
        [Theory]
        [InlineData(5f, "0000030000")] // the panel ATNA60HS05
        [InlineData(1f, "0000030000")]
        [InlineData(float.NaN, "0000030000")]
        [InlineData(0.5f, "00001388")]
        public void ABlackThatNoHdrDisplayHas_StaysOut(float darkest, string said)
            => Assert.Equal(Said.Replace("0000030032", said), Convert.ToHexString((s_display with { Darkest = darkest }).Said()));

        private delegate int Query(nint self, in Guid iid, out nint other);
        private delegate int Describe(nint self, nint desc);

        /// <summary>What DXGI says of an output in HDR, each field where
        /// DXGI_OUTPUT_DESC1 has it. An output that is not in HDR has no such
        /// light, and neither has one of an older Windows.</summary>
        [Fact]
        public void AnHdrDisplay_SaysItsLight()
        {
            const int Hdr = 12, Ordinary = 0;
            int space = Hdr;
            bool newer = true;
            using var output = new RemotePlayViewerTests.MadeUpCom();
            output.Has(0, (Query)((nint self, in Guid iid, out nint other) =>
            {
                other = newer && iid == ScreenDxgi.IID_IDXGIOutput6 ? self : 0;
                if (other != 0) output.Held++;
                return other != 0 ? 0 : unchecked((int)0x80004002);
            }));
            output.Has(27, (Describe)((_, desc) =>
            {
                Marshal.WriteInt32(desc, 100, space);
                Marshal.Copy(new[] { 0.68f, 0.32f, 0.265f, 0.69f, 0.15f, 0.06f, 0.3127f, 0.329f, 0.005f, 1000f, 400f }, 0, desc + 104, 11);
                return 0;
            }));
            Assert.Equal(s_display, DisplayLight.Of(output.At));
            space = Ordinary;
            Assert.Null(DisplayLight.Of(output.At));
            newer = false;
            Assert.Null(DisplayLight.Of(output.At));
            Assert.Equal(1, output.Held);
        }

        /// <summary>The first picture of an encoder in 10 bits, NVIDIA's. Its
        /// sequence says Main 10 by itself, and nothing of the colors. Afterwards it
        /// says BT.2020 with the curve of ST 2084 in limited range, and the
        /// display's light stands right in front of the slice. An ordinary picture
        /// stays as it was.</summary>
        [Theory]
        [InlineData("00000001")]
        [InlineData("000001")]
        public void AnHdrKeyPicture_SaysWhatItIs(string start)
        {
            const string Ahead = "00000001460110" + "0000000140010C01FFFF02200000030090000003000003005DAC09" + "00000001",
                Sequence = "42010102200000030090000003000003005DA005020181F12D96B4A421192C301010000003001000000303C080", Pictures = "000000014401C1F3C0CC90", Slice = "2601AF1B80F76BED73903752";
            byte[] picture = Convert.FromHexString(Ahead + Sequence + Pictures + start + Slice);
            Assert.DoesNotContain(Said, Convert.ToHexString(HevcHeaders.Complete(picture)));

            string said = Convert.ToHexString(HevcHeaders.Complete(picture, s_display.Said()));
            Assert.EndsWith(Pictures + Said + start + Slice, said);
            int at = said.IndexOf("0000000142", StringComparison.Ordinal) + 8;
            var bits = new SetBits(Convert.FromHexString(said[at..said.IndexOf(Pictures, StringComparison.Ordinal)]));
            var sequence = new HevcSequence(bits);
            Assert.Equal(1 | 2 << 3 | 2 << 6, sequence.Parameters.Format & 0x1FF); // a color for four pixels, 8 and 2 bits for both
            Assert.Equal((1u, 0u, 1u, 5u, 0u, 1u, 0x091009u), (bits.Take(1), bits.Take(2), bits.Take(1), bits.Take(3), bits.Take(1), bits.Take(1), bits.Take(24)));
        }
    }
}
