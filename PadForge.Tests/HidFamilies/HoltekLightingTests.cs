using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Common.Input.Peripherals.HidFamilies;
using Xunit;
using static PadForge.Tests.KeyboardFamilyTestKit;
using H = PadForge.Common.Input.Peripherals.HoltekLighting;

namespace PadForge.Tests
{
    /// <summary>The Holtek mouse and mat against OpenRGB's HoltekController
    /// at the pinned commit (#557). Every expected byte is written out here
    /// from OpenRGB.</summary>
    [Collection("PeripheralOutputStatics")]
    public class HoltekLightingTests
    {
        private static readonly IReadOnlyList<IHidLightingFamily> Families = new IHidLightingFamily[] { H.Instance };

        [Fact]
        public void EveryRegistration_IsMatched_ByItsReportLength()
        {
            var registrations = OpenRgbRegistrations.Of(H.OpenRgbFamily).ToList();
            // HoltekA070ControllerDetect.cpp:43, HoltekA1FAControllerDetect.cpp:43,
            // HoltekA1E8ControllerDetect.cpp:44 at a4d6ce27.
            Assert.Equal(3, registrations.Count);
            var mouseR = registrations.Single(r => r.ProductId == 0xA070);
            var matR = registrations.Single(r => r.ProductId == 0xA1FA);
            var mouse = H.Instance.Match(CollectionFor(mouseR, feature: 8));
            var mat = H.Instance.Match(CollectionFor(matR, feature: 9));
            Assert.Equal("Holtek USB Gaming Mouse", mouse.Name);
            Assert.Equal("Holtek Mousemat", mat.Name);
            Assert.Same(mouse, HidLightingFamilies.Match(CollectionFor(mouseR, feature: 8)));
            Assert.Same(mat, HidLightingFamilies.Match(CollectionFor(matR, feature: 9)));
            Assert.Null(H.Instance.Match(CollectionFor(mouseR, feature: 7)));
            Assert.Null(H.Instance.Match(CollectionFor(matR, feature: 8)));
            // The mouse's color is not stored, the mat's may be.
            Assert.Equal(0, mouse.HoldMs);
            Assert.Equal(50, mouse.RepaintMs);
            Assert.Equal(LenovoLegionLighting.HoldMs, mat.HoldMs);
            Assert.Equal(LenovoLegionLighting.RepaintMs, mat.RepaintMs);
            Assert.Single(mouse.Map.Lights);
            Assert.Single(mat.Map.Lights);
            Assert.Equal("holtek:04D9:A1FA", mat.Map.Product);
            Assert.Empty(mouse.Programs);
            // Holtek's vendor ID is Redragon's too, and each family takes its own.
            Assert.Null(RedragonMouseLighting.Instance.Match(CollectionFor(mouseR, feature: 16)));
            Assert.Null(H.Instance.Match(KeyboardFamilyRig.Collection(0x04D9, 0xFC30, 0xFFA0, 1, iface: 2, feature: 16)));
        }

        [Fact]
        public void TheReports_AreSetRgbAndTheMatsStaticMode()
        {
            // HoltekA070Controller.cpp:62-88.
            Assert.Equal("07 0A 00 11 22 33 00 00", Hex(H.MouseFrame(0x112233)));
            // HoltekA1FAController.cpp:55-75 with RGBController_HoltekA1FA.cpp:107-118.
            Assert.Equal("00 08 00 20 00 00 11 22 33", Hex(H.MatFrame(0x112233)));
        }

        [Fact]
        public void TheMouse_IsPaintedAtOnce_AndTheSaveCommandNeverGoesOut()
        {
            using var rig = new KeyboardFamilyRig { FeatureLength = 8 };
            var collection = KeyboardFamilyRig.Collection(0x04D9, 0xA070, 0xFF00, 0x02, iface: 1, feature: 8);
            using var backend = rig.Lit(Families, collection, 0x445566);
            Assert.Equal("07 0A 00 44 55 66 00 00", Hex(Assert.Single(rig.Log.Of('F'))));
            rig.Log.Clear();
            KeyboardFamilyRig.Light(0x010203);
            KeyboardFamilyRig.Passes(backend);
            rig.Advance(H.MouseRepaintMs);
            KeyboardFamilyRig.Passes(backend);
            Assert.Equal("07 0A 00 01 02 03 00 00", Hex(Assert.Single(rig.Log.Of('F'))));
            Assert.DoesNotContain(rig.Log.Of('F'), f => f[1] == 0x0B);
            Assert.Empty(backend.Recorded);
            rig.Log.Clear();
            rig.Release(backend);
            Assert.Empty(rig.Log.Sent());
        }

        [Fact]
        public void TheMat_IsHeld_ThenPainted()
        {
            using var rig = new KeyboardFamilyRig { FeatureLength = 9 };
            var collection = KeyboardFamilyRig.Collection(0x04D9, 0xA1FA, 0xFF00, 0xFF00, iface: 2, feature: 9);
            using var backend = rig.Started(Families, collection);
            KeyboardFamilyRig.Link(KeyboardFamilyRig.PathOf(collection));
            KeyboardFamilyRig.Light(0x0000FF);
            KeyboardFamilyRig.Passes(backend);
            Assert.Empty(rig.Log.Sent());
            rig.Advance(H.MatHoldMs);
            KeyboardFamilyRig.Passes(backend);
            Assert.Equal("00 08 00 20 00 00 00 00 FF", Hex(Assert.Single(rig.Log.Of('F'))));
            rig.Log.Clear();
            rig.Release(backend);
            Assert.Empty(rig.Log.Sent());
        }

        // ── Motospeed V70 ──

        /// <summary>A V70 with its memory: a command is a feature report the
        /// next one answers, 8C hands out a block as two input reports, and 0C
        /// takes one as two output reports (HoltekA1E8Controller.cpp:55-176 at
        /// a4d6ce27).</summary>
        private sealed class V70
        {
            public readonly Dictionary<byte, byte[]> Blocks = new();
            public readonly List<string> Commands = new();
            public byte Active;
            public bool Truncated;
            private readonly Queue<byte[]> _reports = new();
            private byte _last, _target;
            private int _written = 128;

            public V70()
            {
                for (byte p = 0; p < 4; p++) Blocks[p] = Enumerable.Range(0, 128).Select(i => (byte)(p * 16 + i)).ToArray();
                Channel = new FakeReportChannel { FeatureReportLength = 9, OutputReportLength = 65, InputReportLength = 65 };
                Channel.Feature = _ =>
                {
                    var answer = new byte[9];
                    answer[1] = _last;
                    if (_last == 0x82) answer[2] = Active;
                    return answer;
                };
                Channel.Input = () => _reports.Count > 0 ? _reports.Dequeue() : null;
            }

            public FakeReportChannel Channel { get; }

            /// <summary>Takes the calls made since the last look.</summary>
            public void Take()
            {
                while (Channel.Calls.TryDequeue(out var call))
                {
                    if (call.Kind == "set")
                    {
                        Assert.Equal(9, call.Bytes.Length);
                        Assert.Equal((byte)(0xFF - (byte)call.Bytes.Take(8).Sum(b => b)), call.Bytes[8]);
                        _last = call.Bytes[1];
                        Commands.Add(Hex(call.Bytes.Skip(1).Take(3).ToArray()));
                        if (_last == 0x0C) (_target, _written) = (call.Bytes[2], 0);
                        if (_last == 0x8C)
                            for (int at = 0; at < (Truncated ? 64 : 128); at += 64)
                                _reports.Enqueue(new byte[1].Concat(Blocks[call.Bytes[2]].Skip(at).Take(64)).ToArray());
                    }
                    if (call.Kind == "out")
                    {
                        Assert.Equal(65, call.Bytes.Length);
                        Array.Copy(call.Bytes, 1, Blocks[_target], _written, 64);
                        _written += 64;
                    }
                }
            }
        }

        /// <summary>The session's waits come after each command and each report
        /// it writes, so the device takes what went out there.</summary>
        private static Action<int> Waits(V70 mouse, List<int> waits) => ms =>
        {
            waits.Add(ms);
            mouse.Take();
        };

        [Fact]
        public void TheV70_ChangesItsLightingBytesAlone_AndGetsThemBack()
        {
            var registration = OpenRgbRegistrations.Of(H.OpenRgbFamily).Single(r => r.ProductId == 0xA1E8);
            Assert.Equal((2, 0xFF00, 0xFF00), (registration.Interface, registration.UsagePage, registration.Usage));
            var model = H.Instance.Match(CollectionFor(registration, feature: 9, output: 65, input: 65));
            Assert.Equal("Motospeed V70", model.Name);
            Assert.Equal((LenovoLegionLighting.HoldMs, LenovoLegionLighting.RepaintMs), (model.HoldMs, model.RepaintMs));
            Assert.Single(model.Map.Lights);
            Assert.Null(H.Instance.Match(CollectionFor(registration, feature: 9, output: 64)));

            var mouse = new V70 { Active = 2 };
            var before = mouse.Blocks.ToDictionary(b => b.Key, b => (byte[])b.Value.Clone());
            var waits = new List<int>();
            var session = model.Begin(mouse.Channel, Waits(mouse, waits));
            Assert.NotNull(session);
            Assert.Equal(new[] { "8C 00 00", "82 00 00", "8C 02 00" }, mouse.Commands);
            Assert.All(waits, w => Assert.Equal(20, w));
            Assert.Empty(session.CrashFrames);

            mouse.Commands.Clear();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(mouse.Channel, Waits(mouse, waits), model.Map.Lights, new[] { 0x112233 }));
            Assert.Equal(new[] { "82 00 00", "8C 00 00", "0C 00 80", "8C 02 00", "0C 02 80" }, mouse.Commands);
            // Block 0: the palette's eight colors at 18, nothing else.
            var expected = (byte[])before[0].Clone();
            for (int i = 0; i < 8; i++) new byte[] { 0x11, 0x22, 0x33 }.CopyTo(expected, 0x18 + i * 3);
            Assert.Equal(expected, mouse.Blocks[0]);
            // Block 2: static, full, speed 0 at 47.
            expected = (byte[])before[2].Clone();
            new byte[] { 0x01, 0xFF, 0x00 }.CopyTo(expected, 0x47);
            Assert.Equal(expected, mouse.Blocks[2]);
            Assert.Equal(before[1], mouse.Blocks[1]);

            // The same picture again is read and not written.
            mouse.Commands.Clear();
            session.Paint(mouse.Channel, Waits(mouse, waits), model.Map.Lights, new[] { 0x112233 });
            Assert.Equal(new[] { "82 00 00", "8C 00 00", "8C 02 00" }, mouse.Commands);

            // A DPI set meanwhile stays, and every lighting byte comes back.
            mouse.Blocks[2][0x05] = 0x77;
            before[2][0x05] = 0x77;
            Assert.True(session.HandBack(mouse.Channel, Waits(mouse, waits)));
            foreach (var (profile, block) in before) Assert.Equal(block, mouse.Blocks[profile]);
        }

        [Fact]
        public void AV70OnProfile0_IsWrittenOnce_AndAnUnreadBlockWritesNothing()
        {
            var model = H.Instance.Match(CollectionFor(OpenRgbRegistrations.Of(H.OpenRgbFamily).Single(r => r.ProductId == 0xA1E8),
                feature: 9, output: 65, input: 65));
            var mouse = new V70();
            var before = (byte[])mouse.Blocks[0].Clone();
            var session = model.Begin(mouse.Channel, Waits(mouse, new List<int>()));
            mouse.Commands.Clear();
            Assert.Equal(HidLightingPaint.Sent, session.Paint(mouse.Channel, Waits(mouse, new List<int>()), model.Map.Lights, new[] { 0x112233 }));
            Assert.Equal(new[] { "82 00 00", "8C 00 00", "0C 00 80" }, mouse.Commands);
            Assert.Equal(new byte[] { 0x01, 0xFF, 0x00 }, mouse.Blocks[0].Skip(0x47).Take(3));

            mouse.Truncated = true;
            mouse.Commands.Clear();
            Assert.Equal(HidLightingPaint.Failed, session.Paint(mouse.Channel, Waits(mouse, new List<int>()), model.Map.Lights, new[] { 0x445566 }));
            Assert.DoesNotContain(mouse.Commands, c => c.StartsWith("0C", StringComparison.Ordinal));
            Assert.Null(model.Begin(mouse.Channel, Waits(mouse, new List<int>())));
            mouse.Truncated = false;
            Assert.True(session.HandBack(mouse.Channel, Waits(mouse, new List<int>())));
            Assert.Equal(before, mouse.Blocks[0]);
        }
    }
}
