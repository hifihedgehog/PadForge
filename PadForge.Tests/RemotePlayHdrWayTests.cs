using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>A test that draws into a window. Windows gives a window no swap
    /// chain in a test host without a desktop, as one started by a service or over
    /// SSH is.</summary>
    public sealed class DesktopTheoryAttribute : TheoryAttribute
    {
        public DesktopTheoryAttribute()
        {
            if (!Environment.UserInteractive) Skip = "This test host has no desktop, so Windows gives its windows no swap chain.";
        }
    }

    // The whole way of a picture in HDR, from a display to the window of a PC that
    // watches. No graphics card encodes or decodes in the test host, so the numbers
    // that the encoder is given are also the ones that the decoder has. What the
    // stream says of them goes through the packets.
    public partial class RemotePlayViewerTests
    {
        private const int Across = 640, Down = 360;
        private const float SdrWhite = 203;
        private static readonly DisplayLight s_shown = new((0.708f, 0.292f), (0.17f, 0.797f), (0.131f, 0.046f), (0.3127f, 0.329f), 0.0005f, 1499);

        /// <summary>The light of stripes beside one another, in nits of BT.709's red,
        /// green and blue. The last three are BT.2020's own.</summary>
        private static readonly double[][] s_stripes =
        [
            [0, 0, 0], [5, 5, 5], [80, 80, 80], [203, 203, 203], [1000, 1000, 1000], [203, 0, 0], [0, 203, 0], [0, 0, 203], [150, 90, 60],
            Turned(s_toOrdinary, 400, 0, 0), Turned(s_toOrdinary, 0, 400, 0), Turned(s_toOrdinary, 0, 0, 400),
        ];

        // ITU-R BT.2087, in both directions.
        private static double[][] s_toWide => [[0.627404, 0.329283, 0.043313], [0.069097, 0.919540, 0.011362], [0.016391, 0.088013, 0.895595]];
        private static double[][] s_toOrdinary => [[1.660491, -0.587641, -0.072850], [-0.124550, 1.132900, -0.008349], [-0.018151, -0.100579, 1.118730]];
        private static double[] Turned(double[][] matrix, params double[] color) => [.. matrix.Select(row => row.Zip(color, (m, c) => m * c).Sum())];

        /// <summary>The light in nits that a number from 0 to 1 stands for (SMPTE ST
        /// 2084).</summary>
        private static double Nits(double number)
        {
            double p = Math.Pow(number, 32 / 2523.0);
            return 10000 * Math.Pow(Math.Max(p - 3424 / 4096.0, 0) / (2413 / 128.0 - 2392 / 128.0 * p), 16384 / 2610.0);
        }

        /// <summary>A light as an ordinary color whose white is the display's, of 255.
        /// One that is too bright keeps its hue.</summary>
        private static double[] Ordinary(double[] nits)
        {
            double[] light = [.. nits.Select(v => Math.Max(v, 0) / SdrWhite)];
            double most = Math.Max(1, light.Max());
            return [.. light.Select(v => v / most).Select(v => 255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055))];
        }

        /// <summary>A display that shows the stripes and stands still.</summary>
        private sealed class Striped(StreamGpu reader, bool hdr) : IDisplayCapture
        {
            private bool _shown;

            public ScreenGrabResult Look(int millis, DisplayPictures pictures)
            {
                if (_shown) return ScreenGrabResult.NoChange;
                _shown = true;
                var row = Enumerable.Range(0, Across).Select(x => s_stripes[x * s_stripes.Length / Across]).ToArray();
                uint[] pixels = hdr
                    ? MemoryMarshal.Cast<Half, uint>(row.SelectMany(c => new[] { (Half)(c[0] / 80), (Half)(c[1] / 80), (Half)(c[2] / 80), (Half)1 }).ToArray()).ToArray()
                    : [.. row.Select(c => Ordinary(c).Aggregate(0xFFu, (all, v) => all << 8 | (uint)Math.Round(v)))];
                nint picture = reader.Texture(Across, 1, hdr ? ScreenDxgi.FORMAT_R16G16B16A16_FLOAT : ScreenDxgi.FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderReads, pixels: pixels);
                try { pictures.Keep(picture, 1, SdrWhite); }
                finally { Marshal.Release(picture); }
                Set(pictures, "_height", (uint)Down); // every line is the same one
                pictures.Time = MediaClock.Now;
                return ScreenGrabResult.Frame;
            }

            public void Dispose() { }
        }

        /// <summary>An encoder that keeps the numbers of each picture. Its stream says
        /// what a real one says, and every picture is a key picture.</summary>
        private sealed class Keeper(List<byte[]> kept, StreamGpu gpu, EncoderPlan plan, EncodedPicture output) : IPictureEncoder
        {
            /// <summary>NVIDIA's first one in 10 bits.</summary>
            private static readonly byte[] s_ten = Convert.FromHexString("0000000140010C01FFFF02200000030090000003000003005DAC09" + "00000001" +
                "42010102200000030090000003000003005DA005020181F12D96B4A421192C301010000003001000000303C080" + "000000014401C1F3C0CC90" + "000000012601AF1B80F76BED73903752");
            private nint _texture = gpu.Texture(plan.Width, plan.Height, plan.Hdr ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, StreamGpu.ShaderDraws);

            public EncoderPlan Plan => plan;
            public string Fault => null;
            public nint Next(long now) => _texture;
            public void SetRate(int rate) { }

            public void Submit(long number, bool key, bool fresh, long now)
            {
                kept.Add(Planes(gpu, _texture, plan.Hdr));
                output(plan.Hdr ? s_ten : RemotePlayHevcTests.First, number);
            }

            public void Dispose()
            {
                ScreenDxgi.Release(ref _texture);
                gpu.Dispose();
            }
        }

        /// <summary>The way to the other PC, which loses nothing.</summary>
        private sealed class Straight : IRtpPath
        {
            public StreamReceiver To;
            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length) => To.OnPacket(packet.AsSpan(0, length), MediaClock.Now);
            public void SendRtcp(byte[] packet, int length) { }
        }

        private static byte[] Planes(StreamGpu gpu, nint texture, bool ten)
        {
            const uint Staging = 3, ProcessorReads = 0x20000;
            int row = ten ? 2 * Across : Across;
            nint copy = gpu.Texture(Across, Down, ten ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorReads);
            gpu.Copy(texture, copy);
            Assert.Equal(0, gpu.Map(copy, StreamGpu.MapRead, 0, out var mapped));
            var numbers = new byte[row * Down * 3 / 2];
            for (int y = 0; y < Down * 3 / 2; y++) mapped.Row(y, row).CopyTo(numbers.AsSpan(y * row));
            gpu.Unmap(copy);
            Marshal.Release(copy);
            return numbers;
        }

        /// <summary>The picture comes out of the decoder, and the window shows
        /// it.</summary>
        /// <returns>The window's own numbers in the middle of each stripe, from 0 to
        /// 1.</returns>
        private static double[][] Shown(StreamGpu gpu, WatchCard watch, byte[] planes, HevcStream stream)
        {
            const uint Staging = 3, ProcessorReads = 0x20000, ProcessorWrites = 0x10000, TenBits = 24; // DXGI_FORMAT_R10G10B10A2_UNORM
            bool ten = stream.Ten;
            int row = ten ? 2 * Across : Across;
            Assert.Equal(row * Down * 3 / 2, planes.Length);
            nint copy = gpu.Texture(Across, Down, ten ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorWrites);
            Assert.Equal(0, gpu.Map(copy, StreamGpu.MapWrite, 0, out var mapped));
            for (int y = 0; y < Down * 3 / 2; y++) planes.AsSpan(y * row, row).CopyTo(mapped.Row(y, row));
            gpu.Unmap(copy);
            watch.Coming.Fit(watch.Gpu, Across, Down, stream.Sequence.Colors, ten, stream.Light);
            gpu.Copy(copy, watch.Coming.Texture);
            Marshal.Release(copy);
            watch.Keep();
            watch.Show(Across, Down, false);
            watch.Draw(Across, Down, false); // once more, since the display has the picture itself

            copy = gpu.Texture(Across, Down, watch.TakesHdr ? TenBits : ScreenDxgi.FORMAT_B8G8R8A8_UNORM, 0, usage: Staging, access: ProcessorReads);
            gpu.Copy(watch.Back, copy);
            Assert.Equal(0, gpu.Map(copy, StreamGpu.MapRead, 0, out mapped));
            uint[] line = MemoryMarshal.Cast<byte, uint>(mapped.Row(Down / 2, 4 * Across)).ToArray();
            gpu.Unmap(copy);
            Marshal.Release(copy);
            return [.. s_stripes.Select((_, n) => line[(2 * n + 1) * Across / (2 * s_stripes.Length)])
                .Select(v => watch.TakesHdr ? new[] { (v & 1023) / 1023.0, (v >> 10 & 1023) / 1023.0, (v >> 20 & 1023) / 1023.0 }
                    : [(v >> 16 & 255) / 255.0, (v >> 8 & 255) / 255.0, (v & 255) / 255.0])];
        }

        /// <summary>The PC's display goes into HDR, leaves it and goes there again. In
        /// a window on a display in HDR each stripe has the light that it has on the
        /// PC's own, and the stream names that display's colors. A window on any other
        /// display shows the ordinary colors of it. What an ordinary display shows
        /// looks the same in either window.</summary>
        [DesktopTheory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnHdrDisplay_IsInAnotherPcsWindowAsItIs(bool windowInHdr)
        {
            using var rig = new Rig();
            Put(rig.Pictures, "Light", s_shown.Said());
            List<byte[]> kept = new(), came = new();
            var plan = LinkTerms.New(0).Plan();
            var path = new Straight { To = new StreamReceiver(plan, (_, _) => { }, MediaClock.Now) { PictureReady = picture => { using (picture) came.Add(picture.Data.ToArray()); } } };
            using var sender = new MediaSender(path, plan, new RateControl(8_000_000, 8_000_000));
            var wish = new StreamWish(RemotePlayQuality.Balanced, Across, Down, 60, 1) { Hevc = new LinkCodec(PictureCodec.Hevc, 4096, 2176) { Hdr = windowInHdr } };
            var viewer = new StreamViewer(sender, "640c", wish, (gpu, wanted, _, _, output) => new Keeper(kept, gpu, wanted, output));
            viewer.Connected();
            rig.Viewers.Add(viewer);

            using var card = new RemotePlayPictureTests.Card();
            nint window = CreateWindowExW(0, "STATIC", null, 0x80000000, 0, 0, 64, 64, 0, 0, 0, 0); // WS_POPUP, without WS_VISIBLE
            try
            {
                using var watch = new WatchCard(card.Gpu.Share(), window) { Hdr = windowInHdr };
                var stream = new HevcStream();
                foreach (bool hdr in new[] { true, false, true })
                {
                    Set(rig.Pictures, "_inHdr", hdr);
                    if (!hdr) Put(rig.Pictures, "Hdr", false);
                    Set(rig.Pictures, "_capture", new Striped((StreamGpu)Get(rig.Pictures, "_reader"), hdr));
                    bool ten = hdr && windowInHdr;
                    int before = kept.Count;
                    rig.Until(() =>
                    {
                        sender.Pump(MediaClock.Now);
                        return kept.Count > before && came.Count == kept.Count && rig.Rests(viewer) && ((EncoderPlan)Get(Get(viewer, "_encoding"), "Wanted")).Hdr == ten;
                    });
                    Assert.True(stream.Read(came[^1]));
                    Assert.Equal(ten, stream.Ten);
                    var shown = Shown(card.Gpu, watch, kept[^1], stream);
                    Assert.Equal(ten, watch.TakesHdr);
                    if (ten) Assert.Equal((1499u, 5u, 35400, 39850), (stream.Light.Brightest, stream.Light.Darkest, stream.Light.RedX, stream.Light.GreenY));
                    for (int n = 0; n < shown.Length; n++)
                        for (int part = 0; part < 3; part++)
                        {
                            double got = ten ? Nits(shown[n][part]) : 255 * shown[n][part];
                            double right = ten ? Math.Max(Turned(s_toWide, s_stripes[n])[part], 0) : Ordinary(s_stripes[n])[part];
                            double room = ten ? 0.03 * right + 0.1 : 3;
                            Assert.True(Math.Abs(got - right) <= room, $"stripe {n}, part {part}, display {(hdr ? "in HDR" : "ordinary")}: {got:F2} for {right:F2}");
                        }
                }
            }
            finally { DestroyWindow(window); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint parameter);

        [DllImport("user32.dll")]
        private static extern int DestroyWindow(nint window);
    }
}
