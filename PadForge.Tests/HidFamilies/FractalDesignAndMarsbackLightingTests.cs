using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Common.Input.Peripherals.HidFamilies;
using Xunit;
using static PadForge.Tests.KeyboardFamilyTestKit;
using M = PadForge.Common.Input.Peripherals.MarsbackM1Lighting;
using S = PadForge.Common.Input.Peripherals.FractalDesignLighting;

namespace PadForge.Tests
{
    /// <summary>The Fractal Design Scape and the Marsback M1 against OpenRGB's
    /// FractalDesignController and MarsbackM1Controller at a4d6ce27 (#557).
    /// Expected bytes are written out here from the lines named.</summary>
    public class FractalDesignAndMarsbackLightingTests
    {
        private static List<byte[]> Outs(FakeReportChannel io) => io.Calls.Where(c => c.Kind == "out").Select(c => c.Bytes).ToList();
        private static readonly Action<int> NoWait = _ => { };

        private static byte[] R(int length, params byte[] head)
        {
            var frame = new byte[length];
            head.CopyTo(frame, 0);
            return frame;
        }

        // ── Fractal Design Scape ──

        /// <summary>A headset that answers a slot command once, after
        /// it.</summary>
        private static FakeReportChannel Headset(byte status = 0, bool on = true)
        {
            var io = new FakeReportChannel { OutputReportLength = 64, InputReportLength = 64 };
            int answered = 0, step = 0;
            io.Input = () =>
            {
                var outs = Outs(io);
                if (!on || outs.Count == 0 || outs[^1][1] != 0xA4) return null;
                if (answered != outs.Count) (answered, step) = (outs.Count, 0);
                // Another report first, then the echo of the command.
                return step++ switch { 0 => R(64, 0x02, 0xF1, 0x21, 0x05), 1 => R(64, 0x02, 0xA4, 0x04, status), _ => null };
            };
            return io;
        }

        [Fact]
        public void TheScape_IsAStream_SentAgainEveryTwoSeconds()
        {
            // FractalDesignScapeControllerDetect.cpp:44-45.
            var registrations = OpenRgbRegistrations.Of(S.OpenRgbFamily).ToList();
            Assert.Equal(new[] { 0x0001, 0x2001 }, registrations.Select(r => r.ProductId));
            foreach (var r in registrations)
            {
                var collection = CollectionFor(r, output: 64, input: 64);
                var model = HidLightingFamilies.Match(collection);
                Assert.Same(S.Instance, model.Family);
                Assert.Equal(r.Name, model.Name);
                Assert.Equal(new[] { 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2 }, model.Map.Lights.Select(l => l.Zone));
                Assert.Equal((0, 50, 2000, 2000), (model.HoldMs, model.RepaintMs, model.KeepAliveMs, model.KeepAliveIdleMs));
                Assert.Null(S.Instance.Match(CollectionFor(r, output: 63)));
            }

            var scape = S.Instance.Match(CollectionFor(registrations[0], output: 64, input: 64));
            var io = Headset();
            var session = scape.Begin(io, NoWait);
            // StartStream (FractalDesignScapeController.cpp:349-382): slot 1, then the start.
            Assert.Equal(new[] { R(64, 0x02, 0xA4, 0x04, 0x01), R(64, 0x02, 0xA5, 0xF0, 0x00, 0xFF) }.Select(f => Hex(f)), Outs(io).Select(f => Hex(f)));
            Assert.Equal(Hex(R(64, 0x02, 0xA5, 0xF1, 0x00, 0xFF)), Hex(Assert.Single(session.CrashFrames)));

            io.Calls.Clear();
            var colors = Enumerable.Range(1, 12).Select(i => i * 0x010101).ToArray();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(io, NoWait, scape.Map.Lights, colors));
            // SendStream (lines 195-215): 02 A5 01 00 FF and twelve colors.
            var picture = Assert.Single(Outs(io));
            Assert.Equal(64, picture.Length);
            Assert.Equal("02 A5 01 00 FF 01 01 01 02 02 02", Hex(picture, 11));
            Assert.Equal("0C 0C 0C 00", Hex(picture.Skip(38).Take(4).ToArray()));
            Assert.True(session.KeepAlive(io, NoWait, scape.Map.Lights, colors));
            Assert.Equal(Hex(picture), Hex(Outs(io)[1]));

            io.Calls.Clear();
            Assert.True(session.HandBack(io, NoWait));
            Assert.Equal(Hex(R(64, 0x02, 0xA5, 0xF1, 0x00, 0xFF)), Hex(Assert.Single(Outs(io))));
            Assert.Empty(session.CrashFrames);
            // No effect is ever stored: A4 01, 02 and 03 write one (lines 99-175).
            Assert.DoesNotContain(Outs(io), f => f[1] == 0xA4);
        }

        [Fact]
        public void AScapeThatRefusesOrDoesNotAnswer_StartsNoStream()
        {
            var scape = S.Instance.Match(CollectionFor(OpenRgbRegistrations.Of(S.OpenRgbFamily).First(), output: 64, input: 64));
            foreach (var io in new[] { Headset(status: 1), Headset(on: false) })
            {
                Assert.Null(scape.Begin(io, NoWait));
                Assert.Equal(0xA4, Assert.Single(Outs(io))[1]);
            }
        }

        // ── Marsback M1 ──

        private static readonly byte[] Settings =
        {
            0x08, 0x02, 0x0F, 0x01, 0x40, 0x00, 0x02, 0x01, 0x11, 0x05, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0x00, 0x00,
        };

        /// <summary>A report's packet, the mask taken off.</summary>
        private static byte[] Packet(byte[] report) => report.Skip(1).Select((b, i) => (byte)(b ^ M.Mask[i])).ToArray();

        /// <summary>A keyboard that answers a settings read in two chunks, the
        /// second after the first is acknowledged, and takes settings
        /// (MarsbackM1Controller.cpp:40-53 and 309-413).</summary>
        private sealed class Keyboard
        {
            public byte[] Now = (byte[])Settings.Clone();
            public int Silent;
            public readonly FakeReportChannel Channel = new() { OutputReportLength = 21, InputReportLength = 21 };
            private int _seen;
            private byte _chunk;

            public Keyboard() => Channel.Input = Answer;

            private byte[] Answer()
            {
                var outs = Outs(Channel);
                if (outs.Count == _seen) return null;
                foreach (var report in outs.Skip(_seen))
                {
                    var packet = Packet(report);
                    if (packet[1] == 0x02 && packet[0] == 0x08) Now = packet;
                }
                _seen = outs.Count;
                var last = Packet(outs[^1]);
                if (last[0] == 0x08 && last[1] == 0x00)
                {
                    if (Silent-- > 0) return null;
                    _chunk = 1;
                }
                else if (last[0] == 0x04 && _chunk == 1) _chunk = 2;
                else return null;
                var reply = new byte[20];
                reply[0] = 0x08;
                reply[2] = 0x01;
                reply[3] = 0x02;
                reply[5] = _chunk;
                Array.Copy(Now, _chunk == 1 ? 2 : 14, reply, 8, _chunk == 1 ? 12 : 4);
                return new byte[] { 0x04 }.Concat(reply.Select((b, i) => (byte)(b ^ M.ReplyMask[i]))).ToArray();
            }

            /// <summary>The packets sent since the last look.</summary>
            public List<string> Sent()
            {
                Answer();
                var sent = Outs(Channel).Select(f => Hex(Packet(f))).ToList();
                Channel.Calls.Clear();
                _seen = 0;
                return sent;
            }
        }

        private static HidLightingModel M1() => HidLightingFamilies.Match(
            CollectionFor(OpenRgbRegistrations.Of(M.OpenRgbFamily).Single(), output: 21, input: 21));

        private static string P(params byte[] head) => Hex(R(20, head));

        [Fact]
        public void TheMarsbacks_KeysAreItsGridAndAddresses()
        {
            var registration = OpenRgbRegistrations.Of(M.OpenRgbFamily).Single();
            Assert.Equal((0x31D6, 0x006E, 2), (registration.VendorId, registration.ProductId, registration.Interface));
            var model = M1();
            Assert.Same(M.Instance, model.Family);
            Assert.Null(M.Instance.Match(CollectionFor(registration, output: 20, input: 21)));
            Assert.Null(M.Instance.Match(CollectionFor(registration, output: 21, input: 20)));
            // 86 keys and the underglow (RGBController_MarsbackM1.cpp:46-95 and 192-254).
            var lights = model.Map.Lights;
            Assert.Equal(87, lights.Count);
            Assert.Equal(LightKind.Edge, lights[86].Kind);
            Assert.All(lights.Take(86), l => Assert.True(l.HasPosition));
            Assert.Equal((ushort)0x29, lights[0].Usage);
            Assert.Equal(new ushort[] { 0x2C, 0x2C, 0x2C }, new[] { lights[84], lights[35], lights[85] }.Select(l => l.Usage));
            Assert.Equal(new[] { 4f, 6f, 8f }, new[] { lights[84], lights[35], lights[85] }.Select(l => l.X));
            // address_map (lines 61-69): the up arrow is row 4 column 13, the space bar row 5 column 5.
            Assert.Equal(P(0x08, 0x08, 13, 4, 1, 1, 1, 0x11, 0x22, 0x33), Hex(Packet(M.KeyFrame(76, 0x112233))));
            Assert.Equal(P(0x08, 0x08, 5, 5, 1, 1, 1, 0x11, 0x22, 0x33), Hex(Packet(M.KeyFrame(35, 0x112233))));
            Assert.Equal(86, MatrixKeyboardLayouts.MarsbackM1Addresses.Distinct().Count());
            // The mask of the first bytes (MarsbackM1Controller.cpp:69-73).
            Assert.Equal("04 86 96 CF 6A", Hex(M.Report(0x08, 0x00, 0x01), 5));
        }

        [Fact]
        public void AMarsbackSession_ChangesThreeSettings_PaintsWhatChanged_AndPutsThemBack()
        {
            var model = M1();
            var keyboard = new Keyboard();
            var session = model.Begin(keyboard.Channel, NoWait);
            Assert.NotNull(session);
            var lit = (byte[])Settings.Clone();
            lit[4] = 0xFF;
            lit[6] = 0x01;
            lit[8] = 0x1A; // 11 without the backlight's 01, with 02 and 08
            Assert.Equal(new[] { P(0x08, 0x00, 0x01), P(0x04), P(0x04), Hex(lit) }, keyboard.Sent());
            Assert.Equal(Hex(Settings), Hex(Packet(Assert.Single(session.CrashFrames))));

            var colors = new int[87];
            colors[0] = 0x010203;
            colors[86] = 0x0A0B0C;
            Assert.Equal(HidLightingPaint.Sent, session.Paint(keyboard.Channel, NoWait, model.Map.Lights, colors));
            var sent = keyboard.Sent();
            Assert.Equal(87, sent.Count);
            Assert.Equal(P(0x08, 0x08, 0, 0, 1, 1, 1, 0x01, 0x02, 0x03), sent[0]);
            Assert.Equal(P(0x08, 0x0B, 0x00, 0x07, 0, 0, 0, 0, 0, 0x0A, 0x0B, 0x0C), sent[86]);

            // One key changed: one packet. Nothing changed: none.
            colors[1] = 0x040506;
            session.Paint(keyboard.Channel, NoWait, model.Map.Lights, colors);
            Assert.Equal(P(0x08, 0x08, 0, 1, 1, 1, 1, 0x04, 0x05, 0x06), Assert.Single(keyboard.Sent()));
            session.Paint(keyboard.Channel, NoWait, model.Map.Lights, colors);
            Assert.Empty(keyboard.Sent());

            // A key delay the user set meanwhile stays, and the save, F2, never goes out.
            keyboard.Now[9] = 0x09;
            Assert.True(session.HandBack(keyboard.Channel, NoWait));
            var back = (byte[])Settings.Clone();
            back[9] = 0x09;
            Assert.Equal(new[] { P(0x08, 0x00, 0x01), P(0x04), P(0x04), Hex(back) }, keyboard.Sent());
            Assert.Empty(session.CrashFrames);
            Assert.True(session.HandBack(keyboard.Channel, NoWait));
            Assert.Empty(keyboard.Sent());
        }

        [Fact]
        public void AMarsbackWhoseSettingsDoNotArrive_IsWrittenNothing()
        {
            var model = M1();
            // The first read is lost: the second one serves (lines 214-221).
            Assert.NotNull(model.Begin(new Keyboard { Silent = 1 }.Channel, NoWait));
            var silent = new Keyboard { Silent = 2 };
            Assert.Null(model.Begin(silent.Channel, NoWait));
            Assert.Equal(new[] { P(0x08, 0x00, 0x01), P(0x08, 0x00, 0x01) }, silent.Sent());

            // Settings that already hold what a session sets are not written.
            var lit = new Keyboard();
            (lit.Now[4], lit.Now[6], lit.Now[8]) = (0xFF, 0x01, 0x0A);
            var session = model.Begin(lit.Channel, NoWait);
            Assert.Equal(3, lit.Sent().Count);

            // A picture whose packet fails sends that key again.
            lit.Channel.FailWrites = true;
            Assert.Equal(HidLightingPaint.Failed, session.Paint(lit.Channel, NoWait, model.Map.Lights, new int[87]));
            lit.Channel.FailWrites = false;
            Assert.Equal(HidLightingPaint.Sent, session.Paint(lit.Channel, NoWait, model.Map.Lights, new int[87]));
            Assert.Equal(87, lit.Sent().Count);
        }
    }
}
