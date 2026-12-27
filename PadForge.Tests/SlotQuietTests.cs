using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Quiet slots: a pure slot's rows are reused while every device they
    /// read is unchanged. The proof is side by side: the same configuration
    /// and the same inputs through the pipeline with the reuse off and on,
    /// compared on every pass, over random pure configurations and random
    /// inputs that rest most of the time. The purity rules, the shadow and
    /// a guard over every field of a source and a row stand beside it.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietTests
    {
        private static readonly string[] s_buttonTargets =
        {
            "ButtonA", "ButtonB", "ButtonX", "ButtonY", "LeftShoulder", "RightShoulder", "ButtonBack", "ButtonStart",
            "LeftThumbButton", "RightThumbButton", "ButtonGuide", "ButtonShare", "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
        };

        private static readonly string[] s_axisTargets =
        {
            "LeftThumbAxisX", "LeftThumbAxisY", "RightThumbAxisX", "RightThumbAxisY", "LeftTrigger", "RightTrigger",
        };

        private static readonly string[] s_descriptors = Enumerable.Range(0, 16).Select(i => "Button " + i)
            .Concat(Enumerable.Range(0, 6).Select(i => "Axis " + i))
            .Concat(new[] { "POV 0 Up", "POV 0 Down", "POV 0 Left", "POV 0 Right", "Slider 0", "" })
            .ToArray();

        /// <summary>An engine over web pads on slot 0, an Xbox slot, with the
        /// statics it touches saved and put back.</summary>
        public sealed class Rig : IDisposable
        {
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly bool[] _created = SettingsManager.SlotCreated;
            private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
            private readonly PadForge.Services.GlobalMacroData[] _globals = SettingsManager.GlobalMacros;
            private readonly Action _read, _map, _combine;
            public readonly InputManager Im;
            // The settle wait's clock, moved on by each pass.
            public long ClockMs = 1_000_000;
            public int MsPerPass = 300;
            public readonly List<(UserDevice Row, WebControllerDevice Pad, UserSetting Setting)> Pads = new();

            public Rig(Guid[] guids, MappingSet set, Func<PadSetting> pad)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.GlobalMacros = null;
                SettingsManager.SlotCreated[0] = true;
                SettingsManager.SlotMappingSets[0] = set;
                Im = new InputManager { QuietCountForTest = null };
                Im.SlotQuietClockForTest = () => ClockMs;
                // The rows' frame times and the activators' clock follow the
                // same fake clock, and the runtimes the rows keep across
                // passes start clean, so two runs of a seed see the same.
                InputManager.FrameSecondsForTest = () => ClockMs / 1000.0;
                InputManager.ActivatorClockForTest = () => ClockMs * TimeSpan.TicksPerMillisecond;
                InputManager.ClearSourceKindRuntime();
                InputManager.ClearAllShiftRuntime();
                Array.Clear((double[])typeof(InputManager).GetField("_lastEvalTime", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null));
                foreach (var guid in guids)
                {
                    var wrapper = new WebControllerDevice(guid.ToString(), "Quiet slot probe") { HasRumble = false };
                    wrapper.SetConnected(true);
                    var row = new UserDevice
                    {
                        InstanceGuid = guid, Device = wrapper, IsOnline = true, CapType = InputDeviceType.Gamepad,
                        VendorId = 0x045E, ProdId = 0x0B13,
                    };
                    SettingsManager.UserDevices.Items.Add(row);
                    var us = new UserSetting { InstanceGuid = guid, MapTo = 0 };
                    us.SetPadSetting(pad());
                    SettingsManager.UserSettings.Items.Add(us);
                    Pads.Add((row, wrapper, us));
                }
                Action Step(string name) => (Action)Delegate.CreateDelegate(typeof(Action), Im,
                    typeof(InputManager).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance));
                _read = Step("UpdateInputStates");
                _map = Step("UpdateOutputStates");
                _combine = Step("CombineOutputStates");
            }

            public void Pass()
            {
                ClockMs += MsPerPass;
                _read();
                _map();
                _combine();
            }

            public void Dispose()
            {
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
                SettingsManager.SlotCreated = _created;
                SettingsManager.SlotMappingSets = _sets;
                SettingsManager.GlobalMacros = _globals;
                InputManager.SameReadsForTest = null;
                InputManager.FrameSecondsForTest = null;
                InputManager.ActivatorClockForTest = null;
            }
        }

        private static MappingSource RandomSource(Random rng, Guid[] guids)
        {
            var src = new MappingSource
            {
                Descriptor = s_descriptors[rng.Next(s_descriptors.Length)],
                DeviceGuid = rng.Next(4) == 0 ? "" : guids[rng.Next(guids.Length)].ToString(),
                Invert = rng.Next(3) == 0,
                HalfAxis = rng.Next(4) == 0,
                InvertOutput = rng.Next(5) == 0,
                Bidirectional = rng.Next(4) == 0,
                DeadZone = rng.Next(0, 101),
                Sensitivity = 0.5 + rng.NextDouble() * 1.5,
                ParamCurveExponent = rng.Next(3) == 0 ? rng.NextDouble() * 3 : 0,
                ParamRangeOuter = rng.Next(3) == 0 ? rng.NextDouble() : 0,
                ParamAntiDeadzone = rng.Next(3) == 0 ? rng.NextDouble() * 0.5 : 0,
                ParamAccel = rng.Next(3) == 0 ? rng.NextDouble() : 0,
                ParamStickDeadzone = rng.NextDouble() * 0.3,
                ParamStickDeadZoneShape = rng.Next(0, 6),
                ParamStickDeadZoneInner = rng.NextDouble() * 0.2,
            };
            // Fields only another kind reads, set to show the Direct read
            // leaves them alone.
            src.ParamRate = rng.NextDouble();
            src.ParamMin = -rng.NextDouble();
            src.ParamMax = rng.NextDouble();
            src.ParamModifier = rng.Next(3) == 0 ? s_descriptors[rng.Next(s_descriptors.Length)] : "";
            src.ParamUp = rng.Next(3) == 0 ? s_descriptors[rng.Next(s_descriptors.Length)] : "";
            src.ParamDown = rng.Next(3) == 0 ? s_descriptors[rng.Next(s_descriptors.Length)] : "";
            src.ParamAttackTime = rng.NextDouble();
            src.ParamReleaseTime = rng.NextDouble();
            src.ParamReverseMultiplier = 1 + rng.NextDouble() * 4;
            src.ParamRapidTriggerDistance = rng.Next(1, 50);
            return src;
        }

        private static MappingSet RandomPureSet(Random rng, Guid[] guids)
        {
            var set = new MappingSet();
            foreach (var target in s_buttonTargets)
            {
                if (rng.Next(5) == 0) continue;
                var row = new MappingRow { Target = target, LayerMask = "Base", CombineMode = new[] { "", "OR", "AND", "XOR" }[rng.Next(4)] };
                int n = rng.Next(1, 4);
                for (int i = 0; i < n; i++) row.Sources.Add(RandomSource(rng, guids));
                set.Rows.Add(row);
            }
            foreach (var target in s_axisTargets)
            {
                var row = new MappingRow { Target = target, LayerMask = "Base", CombineMode = new[] { "", "Sum", "Average", "MaxAbs" }[rng.Next(4)] };
                int n = rng.Next(1, 4);
                for (int i = 0; i < n; i++) row.Sources.Add(RandomSource(rng, guids));
                set.Rows.Add(row);
            }
            // The rows the gamepad pass drops, reading the motion streams and
            // the touchpad as the owner's slot 0 does.
            foreach (var (target, descriptor) in s_droppedRows)
            {
                if (rng.Next(4) == 0) continue;
                var row = new MappingRow { Target = target, LayerMask = "Base", CombineMode = new[] { "OR", "MaxAbs" }[rng.Next(2)] };
                foreach (var guid in guids)
                    if (rng.Next(3) != 0)
                        row.Sources.Add(new MappingSource { Descriptor = descriptor, DeviceGuid = guid.ToString(), DeadZone = rng.Next(0, 101) });
                set.Rows.Add(row);
            }
            return set;
        }

        private static readonly (string Target, string Descriptor)[] s_droppedRows =
        {
            ("MotionGyro", "Motion Gyro"), ("MotionAccel", "Motion Accel"),
            ("TouchpadX1", "Touchpad 0 Finger 0 X"), ("TouchpadY1", "Touchpad 0 Finger 0 Y"),
            ("TouchpadContact1", "Touchpad 0 Finger 0 Down"), ("TouchpadClick", "Touchpad 0 Click"),
            ("RawBtn20", "Touchpad 0 Click"), ("RawBtn21", "Button 3"),
        };

        private static PadSetting RandomPad(Random rng) => new()
        {
            LeftThumbDeadZoneX = rng.Next(0, 30).ToString(), LeftThumbDeadZoneY = rng.Next(0, 30).ToString(),
            RightThumbDeadZoneX = rng.Next(0, 30).ToString(), RightThumbAntiDeadZoneY = rng.Next(0, 20).ToString(),
            LeftTriggerDeadZone = rng.Next(0, 20).ToString(), RightTriggerMaxRange = rng.Next(60, 101).ToString(),
            AxisToButtonThreshold = rng.Next(10, 90).ToString(),
        };

        private readonly record struct Frame(Gamepad[] Outputs, Gamepad[] Raws, Gamepad Combined, bool Click, bool Skipped, bool MotionOnly);

        /// <summary>Runs <paramref name="passes"/> passes of a random pure
        /// configuration under a random input script, the reuse set to
        /// <paramref name="mode"/>.</summary>
        private static List<Frame> Run(int seed, int passes, InputManager.SlotQuietMode mode, bool shadow = false)
            => Run(seed, passes, mode, shadow, out _);

        /// <summary>Each pass moves the fake clock 10 ms, so the settle wait
        /// holds the first 26 passes after the purity is decided.</summary>
        private static List<Frame> Run(int seed, int passes, InputManager.SlotQuietMode mode, bool shadow, out long mismatches)
        {
            var rng = new Random(seed);
            var guids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
            // The same guids on every run of the seed.
            var guidRng = new Random(seed * 7919);
            for (int i = 0; i < guids.Length; i++)
            {
                var bytes = new byte[16];
                guidRng.NextBytes(bytes);
                guids[i] = new Guid(bytes);
            }
            var set = RandomPureSet(rng, guids);
            var padSeed = rng.Next();
            var padRng = new Random(padSeed);
            using var rig = new Rig(guids, set, () => RandomPad(padRng));
            rig.Im.SlotQuietForTest = mode;
            rig.Im.SlotShadowForTest = shadow;
            rig.MsPerPass = 10;
            var frames = new List<Frame>();
            for (int pass = 0; pass < passes; pass++)
            {
                // The motion sensors move on most passes, as a resting
                // DualSense's do.
                bool motion = rng.Next(3) != 0;
                if (motion)
                    rig.Pads[rng.Next(rig.Pads.Count)].Pad.UpdateMotion(
                        (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(),
                        (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
                // Rest most of the time, as a held pad does.
                bool input = rng.Next(6) == 0;
                if (input)
                {
                    var (row, pad, _) = rig.Pads[rng.Next(rig.Pads.Count)];
                    switch (rng.Next(5))
                    {
                        case 0: pad.UpdateButton(rng.Next(16), rng.Next(2) == 0); break;
                        case 1: pad.UpdateAxis(rng.Next(6), rng.Next(65536)); break;
                        case 2: pad.UpdatePov(rng.Next(3) == 0 ? -1 : rng.Next(8) * 4500); break;
                        case 3: pad.UpdateTouchpadFinger(0, (float)rng.NextDouble(), (float)rng.NextDouble(), rng.Next(2) == 0); break;
                        case 4: if (rng.Next(4) == 0) row.IsOnline = !row.IsOnline; break;
                    }
                }
                rig.Pass();
                frames.Add(new Frame(
                    rig.Pads.Select(p => p.Setting.OutputState).ToArray(),
                    rig.Pads.Select(p => p.Setting.RawMappedState).ToArray(),
                    rig.Im.CombinedOutputStates[0],
                    rig.Im.SlotRawTouchpadClick[0],
                    rig.Im.SlotSkippedForTest(0),
                    motion && !input));
            }
            mismatches = rig.Im.SlotShadowMismatchesForTest;
            return frames;
        }

        // ── The mixed scenario: every kind of input, configuration and time ──
        //
        // One script per seed, the same in both runs. The slot starts on a pure
        // set (A), turns impure on a second set (B) with stateful kinds
        // (Toggle, Ramped, Incremental), activators (Hold with a delay and a
        // release linger, Toggle with an auto-cancel) and layer rows, goes back
        // to A, turns impure again on a macro that holds its trigger back, and
        // back to pure on a macro that does not. The inputs press and release
        // buttons and hold them, move sticks far and drift them a little inside
        // and outside the dead zones, pull the analog triggers in steps, turn
        // the hats, touch the touchpad, move the motion sensors, take a pad
        // offline and back, and rest for stretches in which only time moves.

        private enum Phase { PureA, ImpureB, PureAgain, MacroImpure, MacroPure }

        private static Phase PhaseAt(int pass) => pass < 100 ? Phase.PureA : pass < 180 ? Phase.ImpureB
            : pass < 260 ? Phase.PureAgain : pass < 300 ? Phase.MacroImpure : Phase.MacroPure;

        // Passes with no input at all, only time.
        private static bool Resting(int pass) => (pass >= 60 && pass < 90) || (pass >= 150 && pass < 175)
            || (pass >= 220 && pass < 255) || pass >= 340;

        private static MappingSet ImpureSet(Random rng, Guid[] guids)
        {
            var set = RandomPureSet(rng, guids);
            string[] kinds = { "Toggle", "Ramped", "Incremental" };
            foreach (var row in set.Rows)
            {
                if (rng.Next(3) != 0) continue;
                var guid = guids[rng.Next(guids.Length)].ToString();
                string kind = kinds[rng.Next(kinds.Length)];
                row.Sources.Add(new MappingSource
                {
                    Kind = kind, DeviceGuid = guid,
                    Descriptor = kind == "Incremental" ? "" : s_descriptors[rng.Next(s_descriptors.Length - 1)],
                    ParamUp = kind == "Incremental" ? "Button 6" : "", ParamDown = kind == "Incremental" ? "Button 7" : "",
                    ParamUpDeviceGuid = kind == "Incremental" ? guid : "", ParamDownDeviceGuid = kind == "Incremental" ? guid : "",
                    ParamRate = 0.2 + rng.NextDouble(), ParamAttackTime = 0.05 + rng.NextDouble() * 0.3,
                    ParamReleaseTime = 0.05 + rng.NextDouble() * 0.3, ParamMin = -1, ParamMax = 1,
                });
            }
            var pad = guids[0].ToString();
            // An Incremental count on the first pad's keys 6 and 7, which the
            // script holds across a resting stretch. Its own row, last, so no
            // other source of the target hides it.
            set.Rows.Add(new MappingRow
            {
                Target = "RightThumbAxisY", LayerMask = "Base",
                Sources =
                {
                    new MappingSource
                    {
                        Kind = "Incremental", DeviceGuid = pad, Descriptor = "", ParamUp = "Button 6", ParamDown = "Button 7",
                        ParamUpDeviceGuid = pad, ParamDownDeviceGuid = pad, ParamRate = 0.5, ParamMin = -1, ParamMax = 1,
                    },
                },
            });
            set.ShiftActivators.Add(new ShiftActivator
            {
                LayerMask = "Shift1", Mode = "Hold", DeviceGuid = pad, Descriptor = "Button 8",
                DelayMs = rng.Next(0, 120), ReleaseDelayMs = rng.Next(0, 120),
            });
            set.ShiftActivators.Add(new ShiftActivator
            {
                LayerMask = "Shift2", Mode = "Toggle", DeviceGuid = pad, Descriptor = "Button 9",
                AutoCancelMs = rng.Next(2) == 0 ? 0 : 200,
            });
            foreach (var layer in new[] { "Shift1", "Shift2" })
                foreach (var target in new[] { "ButtonA", "ButtonB", "LeftThumbAxisX", "RightTrigger" })
                    set.Rows.Add(new MappingRow
                    {
                        Target = target, LayerMask = layer, CombineMode = "OR",
                        Sources = { new MappingSource { Descriptor = s_descriptors[rng.Next(s_descriptors.Length - 1)], DeviceGuid = guids[rng.Next(guids.Length)].ToString() } },
                    });
            return set;
        }

        private static List<Frame> RunMixed(int seed, int passes, InputManager.SlotQuietMode mode)
        {
            var guidRng = new Random(seed * 7919);
            var guids = new Guid[3];
            for (int i = 0; i < guids.Length; i++)
            {
                var bytes = new byte[16];
                guidRng.NextBytes(bytes);
                guids[i] = new Guid(bytes);
            }
            var rng = new Random(seed);
            var pure = RandomPureSet(rng, guids);
            var impure = ImpureSet(rng, guids);
            var padSeed = rng.Next();
            var padRng = new Random(padSeed);
            using var rig = new Rig(guids, pure, () => RandomPad(padRng));
            rig.Im.SlotQuietForTest = mode;
            rig.MsPerPass = 10;
            var holding = new PadForge.ViewModels.MacroItem
            {
                IsEnabled = true, ConsumeTriggerButtons = true,
                TriggerDeviceGuid = guids[0], TriggerRawButtons = new[] { 4 },
            };
            var plain = new PadForge.ViewModels.MacroItem { IsEnabled = true };
            var frames = new List<Frame>();
            for (int pass = 0; pass < passes; pass++)
            {
                if (pass == 100) SettingsManager.SlotMappingSets[0] = impure;
                if (pass == 180) SettingsManager.SlotMappingSets[0] = pure;
                if (pass == 260) rig.Im.MacroSnapshots[0] = new[] { holding };
                if (pass == 300) rig.Im.MacroSnapshots[0] = new[] { plain };
                // Under the impure set, the Hold activator is pressed past its
                // delay and let go just before a resting stretch, and the
                // Incremental keys are held across it, so time alone moves the
                // delay, the release linger, the ramps and the count.
                if (pass == 140)
                {
                    // Every pad online for the held stretch, which no pad
                    // leaves until the slot is pure again.
                    foreach (var p in rig.Pads) p.Row.IsOnline = true;
                    rig.Pads[0].Pad.UpdateButton(8, true);
                    rig.Pads[0].Pad.UpdateButton(6, true);
                    rig.Pads[1].Pad.UpdateButton(6, true);
                    rig.Pads[0].Pad.UpdateAxis(2, 65535);
                }
                if (pass == 146) rig.Pads[0].Pad.UpdateButton(8, false);
                if (pass == 176) rig.Pads[0].Pad.UpdateButton(9, true);
                if (pass == 178) rig.Pads[0].Pad.UpdateButton(9, false);
                bool input = false, motion = false;
                if (!Resting(pass))
                {
                    motion = rng.Next(3) != 0;
                    if (motion)
                        rig.Pads[rng.Next(rig.Pads.Count)].Pad.UpdateMotion(
                            (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(),
                            (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
                    input = rng.Next(3) == 0;
                    if (input)
                    {
                        var (row, pad, _) = rig.Pads[rng.Next(rig.Pads.Count)];
                        int stick = new[] { 0, 1, 3, 4 }[rng.Next(4)];
                        switch (rng.Next(9))
                        {
                            // Buttons 6 to 9 are the script's: the activators
                            // and the Incremental keys.
                            case 0: case 1: { int b = rng.Next(12); pad.UpdateButton(b < 6 ? b : b + 4, rng.Next(2) == 0); break; }
                            case 2: pad.UpdateAxis(stick, rng.Next(65536)); break;
                            // Drift around the center, inside and outside the
                            // dead zones the random pad settings draw.
                            case 3: pad.UpdateAxis(stick, 32767 + rng.Next(-12000, 12001)); break;
                            case 4: pad.UpdateAxis(stick, 32767 + rng.Next(-600, 601)); break;
                            // An analog trigger pulled or let go in steps.
                            case 5: pad.UpdateAxis(rng.Next(2) == 0 ? 2 : 5, rng.Next(0, 17) * 4096 % 65536); break;
                            case 6: pad.UpdatePov(rng.Next(3) == 0 ? -1 : rng.Next(8) * 4500); break;
                            case 7: pad.UpdateTouchpadFinger(0, (float)rng.NextDouble(), (float)rng.NextDouble(), rng.Next(2) == 0); break;
                            case 8: if (rng.Next(3) == 0 && (pass < 130 || pass >= 180)) row.IsOnline = !row.IsOnline; break;
                        }
                    }
                }
                rig.Pass();
                frames.Add(new Frame(
                    rig.Pads.Select(p => p.Setting.OutputState).ToArray(),
                    rig.Pads.Select(p => p.Setting.RawMappedState).ToArray(),
                    rig.Im.CombinedOutputStates[0],
                    rig.Im.SlotRawTouchpadClick[0],
                    rig.Im.SlotSkippedForTest(0),
                    motion && !input));
            }
            return frames;
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void EveryKindOfInputConfigurationAndTime_GivesTheSameOutputsWithTheReuse(int seed)
        {
            const int passes = 400;
            var full = RunMixed(seed, passes, InputManager.SlotQuietMode.Off);
            var quiet = RunMixed(seed, passes, InputManager.SlotQuietMode.On);
            var reused = new Dictionary<Phase, int>();
            bool timeMovedAnOutput = false;
            for (int pass = 0; pass < passes; pass++)
            {
                for (int d = 0; d < full[pass].Outputs.Length; d++)
                {
                    Assert.True(InputManager.SameGamepad(full[pass].Outputs[d], quiet[pass].Outputs[d]),
                        $"seed {seed} pass {pass} ({PhaseAt(pass)}) device {d}: {InputManager.FirstGamepadDifference(full[pass].Outputs[d], quiet[pass].Outputs[d])}");
                    Assert.True(InputManager.SameGamepad(full[pass].Raws[d], quiet[pass].Raws[d]),
                        $"seed {seed} pass {pass} ({PhaseAt(pass)}) device {d} raw: {InputManager.FirstGamepadDifference(full[pass].Raws[d], quiet[pass].Raws[d])}");
                    if (pass > 0 && Resting(pass) && Resting(pass - 1)
                        && !InputManager.SameGamepad(full[pass].Outputs[d], full[pass - 1].Outputs[d]))
                        timeMovedAnOutput = true;
                }
                Assert.True(InputManager.SameGamepad(full[pass].Combined, quiet[pass].Combined), $"seed {seed} pass {pass} ({PhaseAt(pass)}) combined");
                Assert.Equal(full[pass].Click, quiet[pass].Click);
                Assert.False(full[pass].Skipped);
                var phase = PhaseAt(pass);
                if (quiet[pass].Skipped) reused[phase] = reused.GetValueOrDefault(phase) + 1;
            }
            // Reused only while pure, and reused again after each impure stretch.
            Assert.Equal(0, reused.GetValueOrDefault(Phase.ImpureB));
            Assert.Equal(0, reused.GetValueOrDefault(Phase.MacroImpure));
            Assert.True(reused.GetValueOrDefault(Phase.PureA) > 0, $"seed {seed}: no reuse on the first pure set");
            Assert.True(reused.GetValueOrDefault(Phase.PureAgain) > 0, $"seed {seed}: no reuse after the impure set");
            Assert.True(reused.GetValueOrDefault(Phase.MacroPure) > 0, $"seed {seed}: no reuse after the macro let go");
            // On the impure set some output moved with time alone.
            Assert.True(timeMovedAnOutput, $"seed {seed}: no output moved while only time did");
        }

        public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 24).Select(s => new object[] { s });

        [Theory]
        [MemberData(nameof(Seeds))]
        public void APureSlotsReusedRows_EqualItsRowsRunEveryPass(int seed)
        {
            const int passes = 300;
            var full = Run(seed, passes, InputManager.SlotQuietMode.Off);
            var quiet = Run(seed, passes, InputManager.SlotQuietMode.On);
            int skipped = 0, wakes = 0, motionSkipped = 0;
            for (int pass = 0; pass < passes; pass++)
            {
                for (int d = 0; d < full[pass].Outputs.Length; d++)
                {
                    Assert.True(full[pass].Outputs[d].Equals(quiet[pass].Outputs[d]),
                        $"seed {seed} pass {pass} device {d}: {InputManager.FirstGamepadDifference(full[pass].Outputs[d], quiet[pass].Outputs[d])}");
                    Assert.True(full[pass].Raws[d].Equals(quiet[pass].Raws[d]),
                        $"seed {seed} pass {pass} device {d} raw: {InputManager.FirstGamepadDifference(full[pass].Raws[d], quiet[pass].Raws[d])}");
                }
                Assert.True(full[pass].Combined.Equals(quiet[pass].Combined), $"seed {seed} pass {pass} combined");
                Assert.Equal(full[pass].Click, quiet[pass].Click);
                Assert.False(full[pass].Skipped);
                if (quiet[pass].Skipped) skipped++;
                if (quiet[pass].Skipped && quiet[pass].MotionOnly) motionSkipped++;
                // The first changed input after a reused stretch runs the rows
                // on its own pass: the equality above holds on that very pass.
                if (pass > 0 && quiet[pass - 1].Skipped && !quiet[pass].Skipped) wakes++;
            }
            Assert.True(skipped > passes / 2, $"seed {seed}: only {skipped} of {passes} passes reused the rows");
            Assert.True(wakes > 0, $"seed {seed}: no input changed after a reused stretch");
            Assert.True(motionSkipped > 0, $"seed {seed}: no pass on which only the sensors moved reused the rows");
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void TheShadowFindsNothing_OnAPureSlot(int seed)
        {
            var full = Run(seed, 200, InputManager.SlotQuietMode.Off);
            var shadowed = Run(seed, 200, InputManager.SlotQuietMode.On, shadow: true, out long mismatches);
            Assert.Equal(0, mismatches);
            // Under the shadow the rows run on every pass, so what they write
            // is what they write with no reuse at all.
            for (int pass = 0; pass < full.Count; pass++)
                Assert.True(full[pass].Combined.Equals(shadowed[pass].Combined), $"seed {seed} pass {pass}");
        }

        [Fact]
        public void TheShadowCountsARowThatChangedWhileTheSkipWouldHaveKeptIt()
        {
            var rng = new Random(5);
            var guids = new[] { Guid.NewGuid() };
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guids[0].ToString() } } });
            using var rig = new Rig(guids, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.Im.SlotShadowForTest = true;
            rig.Pass();
            rig.Pass();
            Assert.Equal(0, rig.Im.SlotShadowMismatchesForTest);
            // The comparison is told nothing moved, and the button goes down.
            InputManager.SameReadsForTest = () => true;
            rig.Pads[0].Pad.UpdateButton(0, true);
            rig.Pass();
            Assert.True(rig.Im.SlotShadowMismatchesForTest > 0);
        }

        /// <summary>The reuse is on unless PADFORGE_POLL_QUIET is 0.</summary>
        [Theory]
        [InlineData(null, "On")]
        [InlineData("", "On")]
        [InlineData("1", "On")]
        [InlineData("0", "Off")]
        [InlineData("flip", "Flip")]
        [InlineData("FLIP", "Flip")]
        public void TheQuietSwitchIsOnUnlessZero(string value, string expected)
            => Assert.Equal(expected, InputManager.ParseSlotQuiet(value).ToString());

        [Theory]
        [InlineData("Button 3", true)]
        [InlineData("Axis 5", true)]
        [InlineData("POV 0 Left", true)]
        [InlineData("Slider 1", true)]
        [InlineData("", true)]
        [InlineData("Gyro X", false)]
        [InlineData("Motion Gyro", false)]
        [InlineData("Touchpad 0 Finger 0 X", false)]
        [InlineData("Touchpad 0 Click", false)]
        [InlineData("Gamepad LeftStick", false)]
        [InlineData("Mouse Travel X", false)]
        [InlineData("Ring 0 1", false)]
        public void APlainSourceReadsAPlainInput(string descriptor, bool plain)
            => Assert.Equal(plain, InputManager.PlainSource(new MappingSource { Descriptor = descriptor }));

        [Theory]
        [InlineData("MotionGyro", "Motion Gyro", true)]
        [InlineData("MotionAccel", "Motion Accel", true)]
        [InlineData("TouchpadX1", "Touchpad 0 Finger 0 X", true)]
        [InlineData("TouchpadY2", "Touchpad 1 Finger 0 Y", true)]
        [InlineData("TouchpadContact2", "Touchpad 0 Finger 1 Down", true)]
        [InlineData("TouchpadClick", "Touchpad 0 Click", true)]
        [InlineData("RawBtn20", "Touchpad 1 Click", true)]
        [InlineData("RawBtn20", "Button 7", true)]
        [InlineData("MotionGyro", "Gyro X", false)]
        [InlineData("MotionGyro", "Motion Lean", false)]
        [InlineData("MotionGyro", "Motion Shake", false)]
        [InlineData("TouchpadX1", "Touchpad 0 Pointer X", false)]
        [InlineData("TouchpadX1", "Touchpad 0 Swipe Left", false)]
        [InlineData("TouchpadClick", "Touchpad 0 Click Left", false)]
        [InlineData("KbmMouseX", "Touchpad 0 Finger 0 X", true)]
        [InlineData("VrLeftStickX", "Motion Gyro", false)]
        public void ADroppedRowReadsTheSensorsAndTheTouchpad(string target, string descriptor, bool passes)
        {
            Assert.Equal(passes, InputManager.DroppedRowSource(
                new MappingSource { Descriptor = descriptor, DeviceGuid = Guid.NewGuid().ToString() }, target)
                && !InputManager.GamepadTargets.Contains(target));
            // A source of the slot's own devices or with a state of its own does not.
            Assert.False(InputManager.DroppedRowSource(new MappingSource { Descriptor = "Motion Gyro" }, "MotionGyro"));
            Assert.False(InputManager.DroppedRowSource(new MappingSource
            {
                Descriptor = "Motion Gyro", DeviceGuid = Guid.NewGuid().ToString(), Kind = "Toggle",
            }, "MotionGyro"));
            Assert.False(InputManager.DroppedRowSource(new MappingSource
            {
                Descriptor = "Touchpad 0 Click", DeviceGuid = Guid.NewGuid().ToString(), GateDescriptor = "Button 1",
            }, "TouchpadClick"));
        }

        /// <summary>The gamepad pass's targets are the cases of its three
        /// writers and the combined hat, so a target a writer gains is read
        /// as a gamepad target here too.</summary>
        [Fact]
        public void TheGamepadTargets_AreTheWritersCases()
        {
            string text = AuditDelta20261002Tests.RepoText("PadForge.App", "Common", "Input", "InputManager.Step3.MappingSetEval.cs");
            var cases = new HashSet<string>(StringComparer.Ordinal);
            foreach (var writer in new[] { "WriteBoolTarget", "WriteBipolarAxisTarget", "WriteTriggerTarget" })
            {
                int start = text.IndexOf("private static void " + writer + "(", StringComparison.Ordinal);
                Assert.True(start >= 0, writer);
                int end = text.IndexOf("\n        }", start, StringComparison.Ordinal);
                Assert.True(end > start, writer);
                foreach (Match m in Regex.Matches(text.Substring(start, end - start), "case \"(\\w+)\":"))
                    cases.Add(m.Groups[1].Value);
            }
            Assert.Contains("string.Equals(row.Target, \"DPad\", System.StringComparison.Ordinal)", text);
            cases.Add("DPad");
            Assert.True(cases.SetEquals(InputManager.GamepadTargets),
                "writers: " + string.Join(",", cases.OrderBy(c => c)) + " list: " + string.Join(",", InputManager.GamepadTargets.OrderBy(c => c)));
        }

        /// <summary>The owner's slot: a pad whose motion sensors move on every
        /// pass, read by the motion rows, reuses its rows while its buttons
        /// and sticks rest.</summary>
        [Fact]
        public void APadWhoseSensorsAloneMove_ReusesItsRows()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", CombineMode = "OR", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            set.Rows.Add(new MappingRow { Target = "MotionGyro", LayerMask = "Base", CombineMode = "MaxAbs", Sources = { new MappingSource { Descriptor = "Motion Gyro", DeviceGuid = guid.ToString() } } });
            set.Rows.Add(new MappingRow { Target = "TouchpadClick", LayerMask = "Base", CombineMode = "OR", Sources = { new MappingSource { Descriptor = "Touchpad 0 Click", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            for (int i = 0; i < 6; i++)
            {
                rig.Pads[0].Pad.UpdateMotion(i, -i, 0.5f * i, 0, 1, i);
                rig.Pass();
                Assert.Equal(i >= 2, rig.Im.SlotSkippedForTest(0));
            }
            // The first press runs the rows on its own pass.
            rig.Pads[0].Pad.UpdateButton(0, true);
            rig.Pass();
            Assert.False(rig.Im.SlotSkippedForTest(0));
            Assert.True(rig.Pads[0].Setting.OutputState.IsButtonPressed(Gamepad.A));
        }

        /// <summary>A row the gamepad pass drops leaves the slot pure with no
        /// sensor moving: the dropped-row class alone.</summary>
        [Fact]
        public void ADroppedTouchpadRow_LeavesTheSlotPure()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            set.Rows.Add(new MappingRow { Target = "TouchpadClick", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Touchpad 0 Click", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            for (int i = 0; i < 4; i++)
            {
                rig.Pass();
                Assert.Equal(i >= 2, rig.Im.SlotSkippedForTest(0));
            }
        }

        /// <summary>A slot with only gamepad rows reuses them while only a
        /// pad's sensors move: the sensor sameness alone.</summary>
        [Fact]
        public void APlainSlot_ReusesItsRowsWhileOnlyTheSensorsMove()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            for (int i = 0; i < 5; i++)
            {
                rig.Pads[0].Pad.UpdateMotion(0.1f * i, 0, 0, 0, 1, 0);
                rig.Pass();
                Assert.Equal(i >= 2, rig.Im.SlotSkippedForTest(0));
            }
        }

        /// <summary>A setting whose outputs another writer changed (a
        /// device's teardown neutralizes them) runs its rows on the next pass,
        /// as it would with no reuse.</summary>
        [Fact]
        public void AnOutputWrittenOutsideTheRows_RunsThemOnTheNextPass()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.Pads[0].Pad.UpdateButton(0, true);
            rig.Pass();
            rig.Pass();
            rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
            rig.Pads[0].Setting.OutputState = default;
            rig.Pads[0].Setting.RawMappedState = default;
            rig.Pass();
            Assert.False(rig.Im.SlotSkippedForTest(0));
            Assert.True(rig.Pads[0].Setting.OutputState.IsButtonPressed(Gamepad.A));
            rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
        }

        /// <summary>The gamepad compare reads every field of Gamepad.</summary>
        [Fact]
        public void TheGamepadCompare_ReadsEveryField()
        {
            foreach (var field in typeof(Gamepad).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object boxed = new Gamepad();
                object value = field.FieldType == typeof(bool) ? true
                    : field.FieldType == typeof(ushort) ? (object)(ushort)1
                    : field.FieldType == typeof(short) ? (object)(short)1
                    : throw new InvalidOperationException($"Gamepad.{field.Name} is a {field.FieldType.Name}, which the compare does not know");
                field.SetValue(boxed, value);
                Assert.False(InputManager.SameGamepad(new Gamepad(), (Gamepad)boxed), $"Gamepad.{field.Name}");
            }
            Assert.True(InputManager.SameGamepad(new Gamepad(), new Gamepad()));
        }

        /// <summary>A configuration decided on is reused only from a pass
        /// that ran more than 250 ms after it, when every provider's answer
        /// from before it has expired.</summary>
        [Fact]
        public void ANewConfiguration_IsReusedOnlyAfterTheProvidersSettle()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "DPadUp", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "POV 0 Up", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.MsPerPass = 50;
            // Decided on the first pass. The pass 300 ms on is the first whose
            // rows ran after the wait, and the pass after it reuses them.
            for (int pass = 1; pass <= 9; pass++)
            {
                rig.Pass();
                Assert.Equal(pass >= 8, rig.Im.SlotSkippedForTest(0));
            }
            // A new mapping set is decided on again and waits again.
            var next = new MappingSet();
            next.Rows.Add(new MappingRow { Target = "DPadUp", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "POV 0 Up", DeviceGuid = guid.ToString() } } });
            SettingsManager.SlotMappingSets[0] = next;
            for (int pass = 1; pass <= 8; pass++)
            {
                rig.Pass();
                Assert.Equal(pass >= 8, rig.Im.SlotSkippedForTest(0));
            }
        }

        public static IEnumerable<object[]> NotPlain() => new[]
        {
            new object[] { "kind", (Action<MappingSource>)(s => s.Kind = "Toggle") },
            new object[] { "invert on hold", (Action<MappingSource>)(s => s.Kind = "InvertOnHold") },
            new object[] { "gate", (Action<MappingSource>)(s => s.GateDescriptor = "Button 1") },
            new object[] { "second gate", (Action<MappingSource>)(s => s.Gate2Descriptor = "Button 1") },
            new object[] { "descriptor device", (Action<MappingSource>)(s => s.DescriptorDeviceGuid = Guid.NewGuid().ToString()) },
            new object[] { "relative axis", (Action<MappingSource>)(s => s.ParamAxisRelative = true) },
            new object[] { "steer device", (Action<MappingSource>)(s => s.ParamTravelSteerDeviceGuid = Guid.NewGuid().ToString()) },
            new object[] { "steer held", (Action<MappingSource>)(s => s.ParamTravelSteer = MappingSource.TravelSteerHeld) },
            new object[] { "smoothing", (Action<MappingSource>)(s => s.ParamTravelSmoothingMs = 30) },
            new object[] { "mouse speed", (Action<MappingSource>)(s => s.ParamMouseSpeedSensitivity = 2) },
            new object[] { "back to center", (Action<MappingSource>)(s => s.ParamMouseBackToCenter = 0.5) },
            new object[] { "position anchor", (Action<MappingSource>)(s => s.ParamMousePositionAnchor = true) },
        };

        [Theory]
        [MemberData(nameof(NotPlain))]
        public void ASourceWithStateOfItsOwn_IsNotPlain(string why, Action<MappingSource> set)
        {
            var src = new MappingSource { Descriptor = "Axis 0" };
            Assert.True(InputManager.PlainSource(src));
            set(src);
            Assert.False(InputManager.PlainSource(src), why);
        }

        /// <summary>A slot that is not pure runs its rows on every pass.</summary>
        public static IEnumerable<object[]> ImpureSlots() => new[]
        {
            new object[] { "activator", (Action<MappingSet, Rig>)((s, _) => s.ShiftActivators.Add(new ShiftActivator { LayerMask = "Shift1" })) },
            new object[] { "layer row", (Action<MappingSet, Rig>)((s, _) => s.Rows[0].LayerMask = "Shift1") },
            new object[] { "stick trim", (Action<MappingSet, Rig>)((s, _) => s.Rows[0].CombineMode = "StickTrim") },
            new object[] { "toggle on the slot's devices", (Action<MappingSet, Rig>)((s, _) => s.Rows[0].Sources.Add(new MappingSource { Descriptor = "Button 1", Kind = "Toggle" })) },
            new object[] { "toggle on an online device", (Action<MappingSet, Rig>)((s, r) => s.Rows[0].Sources.Add(new MappingSource { Descriptor = "Button 1", Kind = "Toggle", DeviceGuid = r.Pads[0].Row.InstanceGuid.ToString() })) },
            new object[] { "not an Xbox slot", (Action<MappingSet, Rig>)((_, r) => r.Im.SlotControllerTypes[0] = VirtualControllerType.PlayStation) },
            new object[] { "steering lock", (Action<MappingSet, Rig>)((_, r) => r.Pads[0].Setting.GetPadSetting().SteeringLockRumbleEnabled = "1") },
            new object[] { "steering lock trigger", (Action<MappingSet, Rig>)((_, r) => r.Pads[0].Setting.GetPadSetting().SteeringLockTriggerVibEnabled = "1") },
            new object[] { "steering lock lightbar", (Action<MappingSet, Rig>)((_, r) => r.Pads[0].Setting.GetPadSetting().SteeringLockLightbarEnabled = "1") },
            new object[] { "steering lock resistance", (Action<MappingSet, Rig>)((_, r) => r.Pads[0].Setting.GetPadSetting().SteeringLockATResistanceEnabled = "1") },
            new object[] { "raw surface", (Action<MappingSet, Rig>)((_, r) => r.Im.SlotRawHidSurface[0] = true) },
            new object[] { "motion rows", (Action<MappingSet, Rig>)((_, r) => ((bool[])typeof(InputManager)
                .GetField("_motionRowsActive", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(r.Im))[0] = true) },
            new object[] { "a combine the stateless list does not name", (Action<MappingSet, Rig>)((s, _) => s.Rows[0].CombineMode = "Priority") },
            new object[] { "motion stream on a gamepad target", (Action<MappingSet, Rig>)((s, r) => s.Rows[0].Sources.Add(new MappingSource { Descriptor = "Motion Gyro", DeviceGuid = r.Pads[0].Row.InstanceGuid.ToString() })) },
            new object[] { "gyro axis on a dropped row", (Action<MappingSet, Rig>)((s, r) => s.Rows.Add(new MappingRow { Target = "MotionGyro", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Gyro X", DeviceGuid = r.Pads[0].Row.InstanceGuid.ToString() } } })) },
            new object[] { "toggle on a dropped row", (Action<MappingSet, Rig>)((s, r) => s.Rows.Add(new MappingRow { Target = "TouchpadClick", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Touchpad 0 Click", Kind = "Toggle", DeviceGuid = r.Pads[0].Row.InstanceGuid.ToString() } } })) },
            new object[] { "toggle on an offline device", (Action<MappingSet, Rig>)((s, _) => s.Rows[0].Sources.Add(new MappingSource { Descriptor = "Button 1", Kind = "Toggle", DeviceGuid = Guid.NewGuid().ToString() })) },
            new object[] { "a macro that holds its trigger back", (Action<MappingSet, Rig>)((_, r) => r.Im.MacroSnapshots[0] = new[]
            {
                new PadForge.ViewModels.MacroItem
                {
                    IsEnabled = true, ConsumeTriggerButtons = true,
                    TriggerDeviceGuid = r.Pads[0].Row.InstanceGuid, TriggerRawButtons = new[] { 3 },
                },
            }) },
        };

        /// <summary>The owner's slot 0 holds an enabled macro with Consume on
        /// and no trigger: it holds nothing back, and the slot stays pure.</summary>
        [Fact]
        public void AConsumeMacroWithNoTrigger_LeavesTheSlotPure()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.Im.MacroSnapshots[0] = new[] { new PadForge.ViewModels.MacroItem { IsEnabled = true, ConsumeTriggerButtons = true } };
            rig.Pass();
            rig.Pass();
            rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
        }

        [Theory]
        [MemberData(nameof(ImpureSlots))]
        public void AnImpureSlot_RunsItsRowsEveryPass(string why, Action<MappingSet, Rig> spoil)
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() } } });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            spoil(set, rig);
            for (int i = 0; i < 5; i++)
            {
                rig.Pass();
                Assert.False(rig.Im.SlotSkippedForTest(0), why);
            }
        }

        [Fact]
        public void AnImpureSourceOfAnOfflineDevice_LeavesTheSlotPure()
        {
            var guid = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow
            {
                Target = "ButtonA", LayerMask = "Base",
                Sources =
                {
                    new MappingSource { Descriptor = "Button 0", DeviceGuid = guid.ToString() },
                    new MappingSource { Descriptor = "Motion Gyro", DeviceGuid = Guid.NewGuid().ToString() },
                },
            });
            using var rig = new Rig(new[] { guid }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.Pass();
            rig.Pass();
            rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
        }

        // Every field of a source and a row, and how the purity rules treat it.
        private static readonly Dictionary<string, string> s_sourceFields = new()
        {
            ["Kind"] = "checked: Direct only", ["DeviceGuid"] = "read: the device is one the slot reads",
            ["Descriptor"] = "checked: a plain axis, button, slider or hat, or on a dropped row a motion stream or a touchpad finger or click", ["DescriptorDeviceGuid"] = "checked: empty",
            ["GateDescriptor"] = "checked: empty", ["Gate2Descriptor"] = "checked: empty",
            ["ParamAxisRelative"] = "checked: off", ["ParamTravelSteer"] = "checked: Always",
            ["ParamTravelSteerDeviceGuid"] = "checked: none", ["ParamTravelSmoothingMs"] = "checked: none",
            ["ParamMouseSpeedSensitivity"] = "checked: default", ["ParamMouseBackToCenter"] = "checked: none",
            ["ParamMousePositionAnchor"] = "checked: off",
            ["Invert"] = "randomized", ["HalfAxis"] = "randomized", ["InvertOutput"] = "randomized",
            ["Bidirectional"] = "randomized", ["DeadZone"] = "randomized", ["Sensitivity"] = "randomized",
            ["ParamCurveExponent"] = "randomized", ["ParamRangeOuter"] = "randomized", ["ParamAntiDeadzone"] = "randomized",
            ["ParamAccel"] = "randomized", ["ParamStickDeadzone"] = "randomized", ["ParamStickDeadZoneShape"] = "randomized",
            ["ParamStickDeadZoneInner"] = "randomized", ["ParamRate"] = "randomized", ["ParamMin"] = "randomized",
            ["ParamMax"] = "randomized", ["ParamModifier"] = "randomized", ["ParamUp"] = "randomized",
            ["ParamDown"] = "randomized", ["ParamAttackTime"] = "randomized", ["ParamReleaseTime"] = "randomized",
            ["ParamReverseMultiplier"] = "randomized", ["ParamRapidTriggerDistance"] = "randomized",
            ["NoInherit"] = "a layer's fallthrough: only Base rows on a pure slot",
            ["ParamUpDeviceGuid"] = "Incremental and Ramped keys", ["ParamDownDeviceGuid"] = "Incremental and Ramped keys",
            ["ParamSticky"] = "Incremental", ["ParamModifierDeviceGuid"] = "Incremental and Ramped keys",
            ["ParamAutocenter"] = "Ramped", ["ParamYDescriptor"] = "the stick-pair kinds",
            ["ParamWindRangeDeg"] = "WindingStick", ["ParamWindPower"] = "WindingStick", ["ParamWindUnwindRate"] = "WindingStick",
            ["ParamAngleInnerDz"] = "AngleToAxis", ["ParamAngleOuterDz"] = "AngleToAxis",
            ["ParamTiltRangeDeg"] = "the motion lean kinds", ["ParamTiltInnerDz"] = "the motion lean kinds",
            ["ParamMotionInnerDz"] = "the motion lean kinds", ["ParamMotionOuterDz"] = "the motion lean kinds",
            ["ParamControllerOrientation"] = "the motion lean kinds",
            ["ParamFlickTime"] = "the flick stick", ["ParamFlickCountsPer360"] = "the flick stick",
            ["ParamFlickThreshold"] = "the flick stick", ["ParamFlickSnapMode"] = "the flick stick",
            ["ParamFlickSnapStrength"] = "the flick stick", ["ParamFlickDeadzoneAngle"] = "the flick stick",
            ["ParamFlickSmooth"] = "the flick stick", ["ParamFlickRotationOffsetDeg"] = "the flick stick",
            ["ParamFlickOnEngage"] = "the flick stick",
            ["ParamTravelCounts"] = "the travel family", ["ParamTravelCentering"] = "the travel family",
            ["ParamTravelReturnTime"] = "the travel family", ["ParamTravelLockAtSpeed"] = "the travel family",
            ["GyroSensitivity"] = "gyro descriptors", ["MouseCursorSensitivity"] = "mouse position descriptors",
            ["IrPointerSensitivity"] = "IR pointer descriptors", ["ParamPointerCenter"] = "IR pointer descriptors",
            ["ParamPointerExtent"] = "IR pointer descriptors",
        };

        private static readonly Dictionary<string, string> s_rowFields = new()
        {
            ["Target"] = "randomized over every gamepad target and dropped ones, held to the writers", ["LayerMask"] = "checked: Base",
            ["CombineMode"] = "checked: a stateless combine", ["CombineExpression"] = "Custom: a compiled expression of the sources",
            ["SuppressBipolarPair"] = "configuration", ["NoInherit"] = "a layer's fallthrough",
            ["TrimDeadzone"] = "StickTrim only", ["TrimRate"] = "StickTrim only", ["TrimResetOnRelease"] = "StickTrim only",
            ["MotionResponse"] = "motion rows only", ["MotionSpeed"] = "motion rows only", ["MotionMinSpeed"] = "motion rows only",
            ["MotionAngle"] = "motion rows only", ["MotionDeadzone"] = "motion rows only", ["MotionFilled"] = "motion rows only",
            ["CameFrom"] = "read by a change of preset, by no pass",
            ["Sources"] = "each source checked",
        };

        [Fact]
        public void EveryFieldOfASourceAndARow_IsClassed()
        {
            foreach (var (type, table) in new[] { (typeof(MappingSource), s_sourceFields), (typeof(MappingRow), s_rowFields) })
            {
                var names = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite).Select(p => p.Name).ToHashSet();
                foreach (var name in names)
                    Assert.True(table.ContainsKey(name), $"{type.Name}.{name} is not classed for the quiet slots.");
                foreach (var name in table.Keys)
                    Assert.True(names.Contains(name), $"{type.Name}.{name} is classed but no longer exists.");
            }
        }
    }
}
