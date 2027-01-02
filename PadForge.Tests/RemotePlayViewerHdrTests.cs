using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    // Who gets HDR, and what happens when the card or the display does not go along.
    public partial class RemotePlayViewerTests
    {
        /// <summary>A display in HDR, or one that left it, which shows one picture
        /// and stands still from then on.</summary>
        private sealed class Lit(StreamGpu reader, bool hdr) : IDisplayCapture
        {
            private bool _shown;

            public ScreenGrabResult Look(int millis, DisplayPictures pictures)
            {
                if (_shown) return ScreenGrabResult.NoChange;
                _shown = true;
                nint picture = reader.Texture(640, 1, hdr ? ScreenDxgi.FORMAT_R16G16B16A16_FLOAT : ScreenDxgi.FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderReads, pixels: new uint[640 * 2]);
                try { pictures.Keep(picture, 1, 203); }
                finally { Marshal.Release(picture); }
                Set(pictures, "_height", 360u); // as tall as the other stand-in's
                pictures.Time = MediaClock.Now;
                return ScreenGrabResult.Frame;
            }

            public void Dispose() { }
        }

        /// <summary>The rig's display goes into HDR or leaves it, as an opened
        /// capture finds it.</summary>
        private static void Show(Rig rig, bool hdr)
        {
            Set(rig.Pictures, "_inHdr", hdr);
            if (!hdr) Put(rig.Pictures, "Hdr", false);
            Set(rig.Pictures, "_capture", new Lit((StreamGpu)Get(rig.Pictures, "_reader"), hdr));
        }

        private static StreamWish WithHdr(StreamWish wish, bool hdr = true) => wish with { Hevc = wish.Hevc.Value with { Hdr = hdr } };

        private static IEnumerable<string> Formats(Maker maker) => maker.Plans.Select(plan => plan.Format);

        /// <summary>One display in HDR and two viewers of it. The one whose display
        /// shows HDR gets it in 10 bits. The other one has the plan it had before.
        /// The first one goes to 8 bits when its own display leaves HDR and when the
        /// PC's does, and back, each time with a key picture of a new encoder.
        /// Nothing else changes its encoder.</summary>
        [Fact]
        public void AnHdrDisplay_IsShownAsItIs_ToWhoeverCan()
        {
            using var rig = new Rig();
            Maker maker = new(), other = new();
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = WithHdr(viewer.Wish);
            rig.Watch(other, hevc: true);
            rig.Until(() => maker.Shows != null && other.Shows != null);
            Assert.Equal(["HEVC"], Formats(maker));

            Show(rig, true);
            rig.Until(() => maker.Shows is { Plan.Hdr: true });
            Assert.Equal(new EncoderPlan(640, 360, 60, 2_764_800, "640c", PictureCodec.Hevc) { Hdr = true }, maker.Shows.Plan);
            viewer.Wish = WithHdr(viewer.Wish, false);
            rig.Until(() => maker.Shows is { Plan.Hdr: false });
            viewer.Wish = WithHdr(viewer.Wish);
            rig.Until(() => maker.Shows is { Plan.Hdr: true });
            viewer.Wish = viewer.Wish with { Pointer = 2 };
            rig.Until(() => rig.Rests(viewer));
            Show(rig, false);
            rig.Until(() => maker.Shows is { Plan.Hdr: false });
            Assert.Equal(["HEVC", "HEVC HDR", "HEVC", "HEVC HDR", "HEVC"], Formats(maker));
            Assert.Equal(new EncoderPlan(640, 360, 60, 2_764_800, "640c", PictureCodec.Hevc), Assert.Single(other.Plans));
        }

        /// <summary>An ordinary picture on a display that stays in HDR, as some games
        /// show it, keeps the stream in HDR. A viewer's display would go dark for a
        /// moment at each change.</summary>
        [Fact]
        public void AnOrdinaryPicture_OnAnHdrDisplay_ChangesNothing()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = WithHdr(viewer.Wish);
            Show(rig, true);
            rig.Until(() => maker.Shows is { Plan.Hdr: true });
            int took = maker.Shows.Took;
            Set(rig.Pictures, "_capture", new Lit((StreamGpu)Get(rig.Pictures, "_reader"), false));
            rig.Until(() => maker.Shows.Took > took && rig.Rests(viewer));
            Assert.Equal("HEVC HDR", maker.Shows.Plan.Format);
        }

        /// <summary>The key picture of an HDR stream leaves with the display's light
        /// in front of its slice. An ordinary one has none.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheDisplaysLight_LeavesWithTheKeyPicture(bool hdr)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var packets = new Packets();
            var viewer = rig.Watch(maker, hevc: true, packets);
            viewer.Wish = WithHdr(viewer.Wish, hdr);
            byte[] light = new DisplayLight((0.68f, 0.32f), (0.265f, 0.69f), (0.15f, 0.06f), (0.3127f, 0.329f), 0.005f, 1000).Said();
            Put(rig.Pictures, "Light", light);
            Show(rig, true);
            rig.Until(() => maker.Shows is { } shows && shows.Plan.Hdr == hdr);
            byte[] said = HevcHeaders.Complete(RemotePlayHevcTests.First, hdr ? light : null).ToArray();
            var payloads = new List<byte[]>();
            RtpH265.Split(said, 1000, (payload, _) => payloads.Add(payload.ToArray()));
            ((MediaSender)Get(viewer, "_sender")).Pump(MediaClock.Now);
            Assert.True(packets.Rtp.TryDequeue(out var packet));
            Assert.Equal(Assert.Single(payloads), packet[(12 + new RtpExtensions(1, 0, 0, null).Length)..]);
            Assert.Equal(hdr, Convert.ToHexString(packet).Contains(Convert.ToHexString(light[3..24])));
        }

        /// <summary>The light goes out ahead of a key picture alone. Another display
        /// of the same size and rate can take the place of the one that is watched, and
        /// the encoder stays. So its first picture is a key picture. The light that was
        /// there before, read anew, costs none.</summary>
        [Fact]
        public void AnotherLight_ComesWithAKeyPicture()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var packets = new Packets();
            var viewer = rig.Watch(maker, hevc: true, packets);
            viewer.Wish = WithHdr(viewer.Wish);
            var sender = (MediaSender)Get(viewer, "_sender");
            // Whether the light of a display that is so bright went out with what it shows.
            bool Brings(float nits)
            {
                byte[] light = new DisplayLight((0.68f, 0.32f), (0.265f, 0.69f), (0.15f, 0.06f), (0.3127f, 0.329f), 0.005f, nits).Said();
                Put(rig.Pictures, "Light", light);
                Show(rig, true);
                int took = maker.Shows?.Took ?? 0;
                packets.Rtp.Clear();
                rig.Until(() =>
                {
                    sender.Pump(MediaClock.Now);
                    return maker.Shows is { Plan.Hdr: true } shows && shows.Took > took && !packets.Rtp.IsEmpty && rig.Rests(viewer);
                });
                return packets.Rtp.Any(packet => Convert.ToHexString(packet).Contains(Convert.ToHexString(light[3..24])));
            }
            Assert.True(Brings(1000));
            Assert.False(Brings(1000));
            Assert.True(Brings(400));
            Assert.Single(maker.Made);
        }

        /// <summary>An older card's encoder for HEVC has 8 bits alone. They get
        /// their try at once, and the viewer's encoder stays when the card is asked
        /// for 10 again after a minute, and after two. When the card refuses 8 bits
        /// as well, it was not the bits.</summary>
        [Fact]
        public void ACardWithout10Bits_GoesOnIn8()
        {
            using var rig = new Rig();
            var maker = new Maker { Minds = plan => plan.Hdr ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null };
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = WithHdr(viewer.Wish);
            Show(rig, true);
            rig.Until(() => maker.Shows != null);
            var shows = maker.Shows;
            Assert.Equal(["HEVC HDR", "HEVC"], Formats(maker).SkipWhile(format => format == "HEVC"));
            object left = Get(viewer, "_hdrLeft");
            long Away() => (long)Get(left, "Until") - MediaClock.Now;
            Assert.InRange(Away(), StreamViewer.FirstAway - 20 * Second, StreamViewer.FirstAway);
            Set(left, "Until", 0L);
            rig.Until(() => Away() > 0);
            Assert.InRange(Away(), 2 * StreamViewer.FirstAway - 20 * Second, 2 * StreamViewer.FirstAway);
            rig.Turn();
            Assert.Equal(0, shows.Closed);
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));

            int refusals = 2;
            maker.Minds = _ => refusals-- > 0 ? new InvalidOperationException("SetOutputType 0xC00D6D76") : null;
            Set(left, "Until", 0L);
            viewer.Wish = viewer.Wish with { Long = 600, Short = 300 };
            rig.Until(() => maker.Shows is { Plan.Height: 300 });
            Assert.True(maker.Shows.Plan.Hdr);
        }

        /// <summary>A card takes neither a large picture nor a quick rate nor 10
        /// bits. It is asked for less of each until it takes one.</summary>
        [Fact]
        public void ACardThatRefusesEverythingNew_IsAskedForLess()
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            Show(rig, true);
            rig.Until(() => maker.Shows != null);
            maker.Minds = plan => plan.Hdr || plan.Width > 4096 || plan.Fps > 172 ? new InvalidOperationException("SetOutputType 0xC00D36B4") : null;
            rig.Widen(viewer);
            viewer.Wish = WithHdr(viewer.Wish with { Fps = 240 });
            rig.Until(() => maker.Made.Count == 2 && maker.Shows != null);
            Assert.Equal((4096, 120, false), (maker.Shows.Plan.Width, maker.Shows.Plan.Fps, maker.Shows.Plan.Hdr));
            Assert.Empty((Queue<long>)Get(viewer, "_troubles"));
        }

        /// <summary>A card has an encoder for HEVC that opens for nothing, and the
        /// viewer sees nothing until H.264 has its turn. So the card is asked for
        /// less of each once. Then it is asked for everything again, because it may
        /// have been full, and then for the least. H.264 begins with the whole
        /// rate.</summary>
        [Theory]
        [InlineData(false, false, 4)]
        [InlineData(true, false, 6)]
        [InlineData(true, true, 10)]
        public void HevcThatOpensForNothing_IsLeftSoon(bool hdr, bool wide, int tries)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            Show(rig, true);
            rig.Until(() => maker.Shows != null);
            maker.NoHevc = _ => new InvalidOperationException("SetOutputType 0xC00D36B4");
            if (wide) rig.Widen(viewer);
            viewer.Wish = WithHdr(viewer.Wish with { Quality = RemotePlayQuality.Best, Fps = 240 }, hdr);
            rig.Until(() => maker.Shows is { Plan.Codec: PictureCodec.H264 });
            var asked = maker.Plans.Skip(1).ToArray();
            Assert.Equal(tries + 1, asked.Length);
            Assert.Equal((240, hdr), (asked[^3].Fps, asked[^3].Hdr));
            Assert.Equal((120, false), (asked[^2].Fps, asked[^2].Hdr));
            Assert.Equal((PictureCodec.H264, 240), (asked[^1].Codec, asked[^1].Fps));
            Assert.Empty(maker.Told);
        }

        /// <summary>An encoder for HDR opens and fails at its work. The viewer goes
        /// on in HEVC with 8 bits, and without HEVC when that fails too. An encoder
        /// that hangs the card costs both at once, since a game may not live through
        /// a second time.</summary>
        [Theory]
        [InlineData(false, new[] { "HEVC HDR", "HEVC", "H.264 640c" })]
        [InlineData(true, new[] { "HEVC HDR", "H.264 640c" })]
        public void AnHdrEncoderThatFails_IsLeftForAnOrdinaryOne(bool hangs, string[] formats)
        {
            using var rig = new Rig();
            var maker = new Maker();
            var viewer = rig.Watch(maker, hevc: true);
            viewer.Wish = WithHdr(viewer.Wish);
            Show(rig, true);
            rig.Until(() => maker.Shows is { Plan.Hdr: true });
            int before = Formats(maker).TakeWhile(format => format == "HEVC").Count();
            for (int i = 1; i < formats.Length; i++)
            {
                if (hangs)
                {
                    rig.Hang();
                    Show(rig, true);
                }
                else maker.Shows.Fault = "ProcessInput 0x80004005";
                int all = before + i + 1;
                rig.Until(() => maker.Made.Count == all && maker.Shows != null);
            }
            Assert.Equal(formats, Formats(maker).Skip(before));
            Assert.Empty(maker.Told);
        }

        /// <summary>For HDR an encoder is asked for HEVC's Main 10 profile
        /// (eAVEncH265VProfile_Main_420_10) and for P010 as what goes in. An ordinary
        /// picture is refined as far as before, and one in HDR further.</summary>
        [Fact]
        public void AnEncoderForHdr_IsAskedFor10Bits()
        {
            const uint Main10 = 2;
            Assert.True(MediaFoundation.IsHere);
            using var encoder = new MadeUpCom();
            var asked = new List<(Guid Format, uint Profile)>();
            int Take(nint self, uint stream, nint type, uint flags)
            {
                asked.Add((MediaFoundation.Id(type, MediaFoundation.SubType), MediaFoundation.Number(type, MediaFoundation.Profile)));
                return 0;
            }
            encoder.Has(16, (MadeUpCom.SetType)Take);
            encoder.Has(15, (MadeUpCom.SetType)Take);
            var plan = new EncoderPlan(640, 360, 60, 2_000_000, "640c", PictureCodec.Hevc);
            HardwareEncoder.TakeTypes(encoder.At, 0, 0, plan with { Hdr = true }, 2_000_000);
            Assert.Equal([(MediaFoundation.Hevc, Main10), (new Guid("30313050-0000-0010-8000-00AA00389B71"), 0u)], asked);
            Assert.Equal((20u, 12u), (HardwareEncoder.FinestQp(plan), HardwareEncoder.FinestQp(plan with { Hdr = true })));
        }

        /// <summary>AMD's driver could crash on 10 bits until 21.12.1, which Windows
        /// calls 30.0.14011.3017.</summary>
        [Theory]
        [InlineData(StreamGpu.Amd, 30, 14002, 23, false)]
        [InlineData(StreamGpu.Amd, 30, 14011, 3017, true)]
        [InlineData(StreamGpu.Amd, 32, 0, 1, true)]
        [InlineData(StreamGpu.Amd, 0, 0, 0, false)]                                  // it does not say
        [InlineData(StreamGpu.Nvidia, 27, 15, 1, true)]
        [InlineData(StreamGpu.Intel, 27, 20, 1, true)]
        public void AnOldDriverOfAmds_GetsNo10Bits(uint maker, int first, int third, int last, bool takes)
            => Assert.Equal(takes, HardwareEncoder.Takes10Bits((maker, 0, new Version(first, 0, third, last))));
    }
}
