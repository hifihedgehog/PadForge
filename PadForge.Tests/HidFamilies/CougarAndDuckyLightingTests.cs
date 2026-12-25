using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Common.Input.Peripherals.HidFamilies;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The Cougar and Ducky families against OpenRGB's
    /// CougarController and DuckyKeyboardController at the pinned commit,
    /// and Aurora's Ducky device (#557). Expected frames are written out
    /// here from the references.</summary>
    public class CougarAndDuckyLightingTests
    {
        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace('-', ' ');
        private static void Same(byte[] expected, byte[] actual) => Assert.Equal(Hex(expected), Hex(actual));

        private static byte[] R(int length, params byte[] head)
        {
            var frame = new byte[length];
            head.CopyTo(frame, 0);
            return frame;
        }

        private static HidCollectionInfo Collection(OpenRgbRegistration r) => new()
        {
            Path = $@"\\?\hid#vid_{r.VendorId:x4}&pid_{r.ProductId:x4}&mi_{r.Interface:x2}#7&1&0&0000#{{4d1e55b2-f16f-11cf-88cb-001111000030}}",
            VendorId = (ushort)r.VendorId,
            ProductId = (ushort)r.ProductId,
            UsagePage = r.UsagePage == OpenRgbRegistration.Any ? (ushort)0xFF00 : (ushort)r.UsagePage,
            Usage = r.Usage == OpenRgbRegistration.Any ? (ushort)1 : (ushort)r.Usage,
            InterfaceNumber = r.Interface,
            OutputReportLength = 65,
        };

        private static HidLightingModel Model(string family, int pid)
            => HidLightingFamilies.Match(Collection(OpenRgbRegistrations.Of(family).First(r => r.ProductId == pid)));

        private static readonly Action<int> NoWait = _ => { };

        [Fact]
        public void EveryRegistration_IsMatched()
        {
            foreach (var family in new[] { CougarLighting.OpenRgbFamily, DuckyKeyboardLighting.OpenRgbFamily })
            {
                var registrations = OpenRgbRegistrations.Of(family).ToList();
                Assert.Equal(family == DuckyKeyboardLighting.OpenRgbFamily ? 3 : 2, registrations.Count);
                foreach (var r in registrations)
                {
                    var model = HidLightingFamilies.Match(Collection(r));
                    Assert.True(model != null, r.Name);
                    Assert.Equal(r.Name, model.Name);
                    Assert.Empty(model.Programs);
                }
            }
            Assert.Same(CougarLighting.Instance, Model(CougarLighting.OpenRgbFamily, 0x7010).Family);
            Assert.Same(DuckyKeyboardLighting.Instance, Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0348).Family);
            // The Revenger ST's mouse collection, page 1 usage 2
            // (CougarControllerDetect.cpp:65), opens with no access right only
            // and takes feature reports, so the worker keeps that handle. The
            // 700K EVO's vendor collection (line 64) is an ordinary one.
            Assert.True(Model(CougarLighting.OpenRgbFamily, 0x0412).HeldByWindows);
            Assert.False(Model(CougarLighting.OpenRgbFamily, 0x7010).HeldByWindows);
            // The Revenger ST answers on its mouse collection's interface 0 only.
            var mouse = OpenRgbRegistrations.Of(CougarLighting.OpenRgbFamily).First(r => r.ProductId == 0x0412);
            Assert.Null(CougarLighting.Instance.Match(Collection(mouse) with
            {
                InterfaceNumber = 1, Path = Collection(mouse).Path.Replace("mi_00", "mi_01"),
            }));
        }

        // ── Ducky ──

        [Fact]
        public void TheDuckys_HaveOpenRgbsKeys_TheTklTheFirst108()
        {
            var full = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0348).Map.Lights;
            var tkl = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0356).Map.Lights;
            Assert.Equal(132, full.Count);
            Assert.Equal(108, tkl.Count);
            Assert.Equal(full.Take(108), tkl);
            Assert.Equal(0x29, full[0].Usage); // KEY_EN_ESCAPE (RGBController_DuckyKeyboard.cpp:57)
        }

        [Fact]
        public void ADuckySession_TakesOver_PaintsTenFrames_AndReleases()
        {
            var channel = new FakeReportChannel { OutputReportLength = 65 };
            var waits = new List<int>();
            var model = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0348);
            var session = model.Begin(channel, ms => waits.Add(ms));
            // 41 01 (DuckyKeyboardController.cpp:81-102, Aurora DuckyRGBMappings.cs:16).
            Same(R(65, 0x00, 0x41, 0x01), channel.Calls.Single().Bytes);
            Same(R(65, 0x00, 0x41, 0x00), Assert.Single(session.CrashFrames));

            channel.Calls.Clear();
            var colors = new int[132];
            colors[0] = 0x010203;
            colors[13] = 0x0A0B0C; // bytes 39-41: the first data frame's last, the second's first two
            Assert.Equal(HidLightingPaint.Sent, session.Paint(channel, ms => waits.Add(ms), model.Map.Lights, colors));
            var outs = channel.Calls.Select(c => c.Bytes).ToList();
            Assert.Equal(10, outs.Count);
            // Aurora DuckyStartingPacket (DuckyRGBMappings.cs:13).
            Same(R(65, 0x00, 0x56, 0x81, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0xAA, 0xAA, 0xAA, 0xAA), outs[0]);
            var first = R(65, 0x00, 0x56, 0x83, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x80, 0x01, 0x00, 0xC1, 0x00, 0x00, 0x00, 0x00,
                0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x01, 0x02, 0x03);
            first[0x19 + 39] = 0x0A;
            Same(first, outs[1]);
            Same(R(65, 0x00, 0x56, 0x83, 0x01, 0x00, 0x0B, 0x0C), outs[2]);
            Same(R(65, 0x00, 0x51, 0x28, 0x00, 0x00, 0xFF), outs[9]);
            Assert.All(waits, w => Assert.Equal(2, w));
            Assert.Equal(11, waits.Count);

            channel.Calls.Clear();
            Assert.True(session.HandBack(channel, NoWait));
            Same(R(65, 0x00, 0x41, 0x00), channel.Calls.Single().Bytes);
            Assert.Empty(session.CrashFrames);
            Assert.True(session.HandBack(channel, NoWait));
            Assert.Single(channel.Calls);
        }

        [Fact]
        public void TheDuckysFrames_CarryOpenRgbs465BytesAndNoMore()
        {
            var colors = Enumerable.Repeat(0xFFFFFF, 160).ToArray();
            var frames = DuckyKeyboardLighting.PictureFrames(colors);
            // 40 + 7 x 60 = 460 of the 465 bytes go out.
            Assert.Equal(0xFF, frames[8][64]);
            Assert.Equal(0xFF, frames[1][64]);
            Assert.Equal(0x00, frames[1][0x18]);
        }

        // ── Ducky One Series ──

        /// <summary>led_names and the two grids (RGBController_DuckyOneSeries.cpp:54-207
        /// at a4d6ce27): the 107 keys both layouts have, the US backslash and the
        /// EU's two, each at its number on the wire, and none of the ten unused
        /// numbers.</summary>
        [Fact]
        public void TheOneSeries_HasTheKeysOfBothLayouts()
        {
            var map = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0245).Map;
            Assert.Equal("ducky:04D9:0245", map.Product);
            Assert.Equal(110, map.Lights.Count);
            Assert.All(map.Lights, l => Assert.True(l.HasPosition));
            Assert.Empty(map.Lights.Select(l => l.Address).Intersect(new[] { 53, 55, 65, 88, 89, 100, 101, 115, 116, 117 }));
            LightInfo At(int number) => map.Lights.Single(l => l.Address == number);
            Assert.Equal((0x29, 0f, 0f), (At(96).Usage, At(96).X, At(96).Y));
            Assert.Equal((0x31, 14f, 2f), (At(51).Usage, At(51).X, At(51).Y));
            Assert.Equal((0x64, 1f, 4f), (At(118).Usage, At(118).X, At(118).Y));
            Assert.Equal((12f, 3f), (At(119).X, At(119).Y));
            Assert.Equal((LightLabel.ProfileKey, 1), (At(110).Label, At(110).LabelNumber));
        }

        private static FakeReportChannel OneSeries(bool answers = true)
        {
            var io = new FakeReportChannel { OutputReportLength = 65, InputReportLength = 65 };
            io.Input = () => answers ? new byte[65] : null;
            return io;
        }

        private static List<byte[]> Outs(FakeReportChannel io) => io.Calls.Where(c => c.Kind == "out").Select(c => c.Bytes).ToList();

        [Fact]
        public void AOneSeriesSession_OpensEntersPaintMode_PaintsAndGoesBackToTheProfile()
        {
            var io = OneSeries();
            var waits = new List<int>();
            var model = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0245);
            var session = model.Begin(io, waits.Add);
            // RunInitSequence (DuckyOneSeriesController.cpp:1170-1261 at a4d6ce27).
            var expected = new[]
            {
                R(65, 0x00, 0x42, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x01, 0x01),
                R(65, 0x00, 0x40, 0x63),
                R(65, 0x00, 0x41, 0x01),
                R(65, 0x00, 0x52, 0x00),
                R(65, 0x00, 0x52, 0x01, 0x01),
                R(65, 0x00, 0x52, 0x29, 0x01),
                R(65, 0x00, 0x52, 0x28),
            };
            Assert.Equal(expected.Select(Hex), Outs(io).Select(Hex));
            Assert.Equal(Enumerable.Repeat(10, 7), waits);
            // One answer read for each frame.
            Assert.Equal(7, io.Calls.Count(c => c.Kind == "in"));
            Same(R(65, 0x00, 0x41, 0x00), Assert.Single(session.CrashFrames));

            // One color: paint mode (lines 365-398 and 770-808), then one fill (lines 810-823).
            io.Calls.Clear();
            waits.Clear();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(io, waits.Add, model.Map.Lights, Enumerable.Repeat(0x112233, 110).ToArray()));
            expected = new[]
            {
                R(65, 0x00, 0x41, 0x01),
                R(65, 0x00, 0x51, 0x28, 0x00, 0x00, 0xFE),
                R(65, 0x00, 0x41, 0x02),
                R(65, 0x00, 0xC0, 0xF0, 0x00, 0x00, 0x01),
                R(65, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x11, 0x22, 0x33),
            };
            Assert.Equal(expected.Select(Hex), Outs(io).Select(Hex));
            Assert.Equal(new[] { 10, 20, 20 }, waits);

            // More colors: 107 keys fifteen to a frame (lines 825-857), then
            // the three keys only one layout has, 5 ms after each.
            io.Calls.Clear();
            waits.Clear();
            var colors = model.Map.Lights.Select(l => l.Address).ToArray();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(io, waits.Add, model.Map.Lights, colors));
            var outs = Outs(io);
            Assert.Equal(9, outs.Count);
            Assert.Equal(Enumerable.Repeat(5, 9), waits);
            Assert.Equal("00 C0 01 0F 00 00 00 00 00 01 00 00 01 02 00 00 02", Hex(outs[0].Take(17).ToArray()));
            Assert.Equal(new byte[] { 15, 15, 15, 15, 15, 15, 15, 2, 3 }, outs.Select(f => f[3]));
            Same(R(65, 0x00, 0xC0, 0x01, 0x03, 0x00, 51, 0x00, 0x00, 51, 118, 0x00, 0x00, 118, 119, 0x00, 0x00, 119), outs[8]);
            var painted = outs.SelectMany(f => Enumerable.Range(0, f[3]).Select(i => (Key: f[5 + i * 4], Blue: f[8 + i * 4]))).ToList();
            Assert.Equal(110, painted.Select(p => p.Key).Distinct().Count());
            Assert.All(painted, p => Assert.Equal(p.Key, p.Blue));

            // LeaveAllModes (lines 319-331), once.
            io.Calls.Clear();
            Assert.True(session.HandBack(io, NoWait));
            Same(R(65, 0x00, 0x41, 0x00), Assert.Single(Outs(io)));
            Assert.Empty(session.CrashFrames);
            Assert.True(session.HandBack(io, NoWait));
            Assert.Single(Outs(io));
            Assert.DoesNotContain(Outs(io), f => f[1] == 0x50);
        }

        /// <summary>A keyboard that does not answer is lit all the same, as
        /// OpenRGB's calls drop the answers, and only the first read waits.</summary>
        [Fact]
        public void AOneSeriesThatDoesNotAnswer_CostsOneWait()
        {
            var io = OneSeries(answers: false);
            var model = Model(DuckyKeyboardLighting.OpenRgbFamily, 0x0245);
            var session = model.Begin(io, NoWait);
            Assert.NotNull(session);
            Assert.Equal(100, io.LongestReadMs);
            io.LongestReadMs = 0;
            Assert.Equal(HidLightingPaint.Sent, session.Paint(io, NoWait, model.Map.Lights, new int[110]));
            Assert.Equal(0, io.LongestReadMs);
            io.FailReads = true;
            Assert.Equal(HidLightingPaint.Failed, session.Paint(io, NoWait, model.Map.Lights, new int[110]));
            Assert.Null(model.Begin(io, NoWait));
        }

        // ── Cougar 700K EVO ──

        [Fact]
        public void The700k_SendsFourteenKeysAReport_FlaggedFirstMiddleLast()
        {
            var colors = Enumerable.Range(1, 113).ToArray();
            var frames = CougarLighting.KeyboardFrames(colors);
            Assert.Equal(9, frames.Count);
            // 14 2C 0B 00 FF 64 00, flag 1, then ESC (0) and its color
            // (CougarKeyboardController.cpp:18-55 and 158-202).
            Same(R(65, 0x00, 0x14, 0x2C, 0x0B, 0x00, 0xFF, 0x64, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x09, 0x00, 0x00, 0x02),
                frames[0].Take(17).Concat(new byte[48]).ToArray());
            Assert.Equal(2, frames[1][8]);
            Assert.Equal(2, frames[7][8]);
            Assert.Equal(3, frames[8][8]);
            // The last report: key 112 (G5, code 151), then report 7's entries left in the buffer.
            Assert.Equal(151, frames[8][9]);
            Assert.Equal(113, frames[8][12]);
            Assert.Equal(frames[7][13], frames[8][13]);
            // A picture of fewer than 14 is one report flagged 3.
            frames = CougarLighting.KeyboardFrames(new[] { 0x010203 });
            Assert.Equal(3, Assert.Single(frames)[8]);
        }

        [Fact]
        public void The700kSession_WaitsAMillisecondAfterEachReport_AndHandsBackNothing()
        {
            var channel = new FakeReportChannel { OutputReportLength = 65 };
            var waits = new List<int>();
            var model = Model(CougarLighting.OpenRgbFamily, 0x7010);
            Assert.Equal(113, model.Map.Lights.Count);
            var session = model.Begin(channel, NoWait);
            Assert.Empty(channel.Calls);
            Assert.False(session.Feature);
            Assert.Equal(HidLightingPaint.Sent, session.Paint(channel, ms => waits.Add(ms), model.Map.Lights, new int[113]));
            Assert.Equal(9, channel.Calls.Count);
            Assert.Equal(Enumerable.Repeat(1, 9), waits);
            Assert.True(session.HandBack(channel, NoWait));
            Assert.Empty(session.CrashFrames);
        }

        // ── Cougar Revenger ST ──

        [Fact]
        public void TheRevenger_SetsEachZoneDirect_ThenColorsAndBrightnessAtItsAddresses()
        {
            var channel = new FakeReportChannel { FeatureReportLength = 9 };
            var model = Model(CougarLighting.OpenRgbFamily, 0x0412);
            Assert.Equal(3, model.Map.Lights.Count);
            var session = model.Begin(channel, NoWait);
            // ActivateMode(zone, 1) for the three zones (CougarRevengerSTController.cpp:16-25, 186-200).
            var sets = channel.Calls.Where(c => c.Kind == "set").Select(c => c.Bytes).ToList();
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x77, 0x01, 0x01, 0x00, 0x00 }, sets[0]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x55, 0x00, 0x01, 0x00, 0x00 }, sets[1]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0xE6, 0x00, 0x01, 0x00, 0x00 }, sets[2]);
            Assert.True(session.Feature);

            channel.Calls.Clear();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(channel, NoWait, model.Map.Lights,
                new[] { 0x112233, 0x445566, 0x778899 }));
            sets = channel.Calls.Select(c => c.Bytes).ToList();
            Assert.Equal(12, sets.Count);
            // The bottom: 0x79-0x7B red, green, blue, 0x78 brightness, mode byte 01.
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x79, 0x01, 0x11, 0x00, 0x00 }, sets[0]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x7A, 0x01, 0x22, 0x00, 0x00 }, sets[1]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x7B, 0x01, 0x33, 0x00, 0x00 }, sets[2]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0x78, 0x01, 0xFF, 0x00, 0x00 }, sets[3]);
            // The logo: 0xE8 red, mode byte 00.
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0xE8, 0x00, 0x77, 0x00, 0x00 }, sets[8]);
            Same(new byte[] { 0x00, 0xC4, 0x0F, 0x00, 0xE7, 0x00, 0xFF, 0x00, 0x00 }, sets[11]);
            Assert.True(session.HandBack(channel, NoWait));
            Assert.Equal(12, channel.Calls.Count);
        }
    }
}
