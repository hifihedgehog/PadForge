using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using SourceType = PadForge.Engine.Common.Mapping.SourceCoercion.SourceType;

namespace PadForge.Tests
{
    /// <summary>
    /// The 1k identifier-grammar guard (issue #146 hardware bring-up,
    /// 2026-07-01): descriptor families whose names legitimately begin with
    /// 'I' ("IR Pointer X/Y", "IR Brightness") or with 'H' (the "Hold" read
    /// of an imported Cross Gate D-pad) must survive every legacy
    /// I/H prefix normalizer byte-identical. The legacy-to-set migrator once
    /// read "IR Pointer X" as Invert + "R Pointer X" and persisted the
    /// mangled descriptor, killing the pointer while the camera tracked
    /// perfectly. These tests pin the exemption predicate, the migrator
    /// round-trip, the page's round-trip, and the evaluator's intact
    /// handling, plus the legacy prefix grammar's continued correct
    /// operation for real prefixes.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class DescriptorGrammarTests
    {
        /// <summary>The upper direction of a Cross Gate D-pad on the left
        /// stick, as a Steam Workshop import writes it.</summary>
        private const string CrossGate = "Hold 20 0 31.77 29.27 Y- - Gamepad LeftStickRing";

        // ─── The exemption predicate itself ───

        [Theory]
        [InlineData("IR Pointer X", true)]
        [InlineData("IR Pointer Y", true)]
        [InlineData("IR Brightness", true)]
        [InlineData(CrossGate, true)]
        [InlineData("IAxis 2", false)]      // real Invert prefix
        [InlineData("HAxis 2", false)]      // real Half prefix
        [InlineData("IHAxis 2", false)]     // real Invert+Half prefix
        [InlineData("Axis 2", false)]
        [InlineData("Balance Lean X", false)] // no I/H collision, needs no exemption
        [InlineData("", false)]
        public void IsPrefixExemptDescriptor_MatchesExactlyTheFamiliesOnAnIOrAnH(string descriptor, bool expected)
        {
            Assert.Equal(expected, SourceCoercion.IsPrefixExemptDescriptor(descriptor));
        }

        // ─── Every name PadForge writes ───

        /// <summary>One name or more of every family.</summary>
        private static readonly Dictionary<SourceType, string[]> Names = new()
        {
            [SourceType.Button] = new[] { "Button 3", "Gamepad ButtonA" },
            [SourceType.Axis] = new[] { "Axis 2", "Gamepad LeftStickX" },
            [SourceType.Slider] = new[] { "Slider 0" },
            [SourceType.PovDirection] = new[] { "POV 0 Up", "Gamepad DPadUp" },
            [SourceType.TouchpadButton] = new[] { "Touchpad 0 Click", "Touchpad 0 Finger 0 Down" },
            [SourceType.Gyro] = new[] { "Gyro Pitch", "Gyro R Pitch" },
            [SourceType.TouchpadGesture] = new[] { "Touchpad 0 SwipeUp" },
            [SourceType.Motion] = new[] { "Motion Gyro", SourceCoercion.MotionLeanDescriptor },
            [SourceType.Midi] = new[] { "Midi Note 60", "Midi CC 7", "Midi Pitch Bend" },
            [SourceType.MouseCursor] = new[] { "Mouse Position X" },
            [SourceType.IrPointer] = new[] { "IR Pointer X", "IR Pointer Y" },
            [SourceType.BalanceBoard] = new[] { "Balance Total Weight" },
            [SourceType.JoyConIr] = new[] { "IR Brightness" },
            [SourceType.JoyCon2Mouse] = new[] { "Mouse Motion X" },
            [SourceType.MouseGesture] = new[] { "Mouse Gesture Left" },
            [SourceType.IrOffscreen] = new[] { "IR Offscreen" },
            [SourceType.FlickStick] = new[] { SourceCoercion.FlickStickRightDescriptor },
            [SourceType.TouchpadPointer] = new[] { "Touchpad 0 Pointer X" },
            [SourceType.MenuItem] = new[] { "Menu 2 Item 5" },
            [SourceType.StickRing] = new[] { SourceCoercion.RightStickRingDescriptor },
            [SourceType.GyroLean] = new[] { SourceCoercion.GyroLeanXDescriptor, SourceCoercion.GyroTiltXDescriptor },
            [SourceType.CapSense] = new[] { "Gamepad LeftStickTouch" },
            [SourceType.Rumble] = new[] { "Rumble Low" },
            [SourceType.NfcTag] = new[] { "Any NFC Tag", "NFC Tag 1" },
            [SourceType.VoicePhrase] = new[] { "Any Voice Phrase", "Voice Phrase 1" },
            [SourceType.RingCon] = new[] { SourceCoercion.RingConSqueezeDescriptor, SourceCoercion.RingConPullDescriptor },
            [SourceType.AnalogKey] = new[] { "Analog Key 30" },
            [SourceType.MouseTravel] = new[] { "Mouse Travel X", SourceCoercion.WheelTravelDescriptor },
        };

        public static TheoryData<string> Letters => new() { "", "I", "H", "IH" };

        /// <summary>The letters for Invert and Half stand before a name, and no
        /// name PadForge writes itself loses its own first letter to them. A
        /// family without a name in the list fails, and so does a bounded read
        /// made later.</summary>
        [Theory]
        [MemberData(nameof(Letters))]
        public void NoNameLosesItsFirstLetter(string letters)
        {
            foreach (var type in Enum.GetValues<SourceType>().Where(type => type != SourceType.Unmapped))
                foreach (string name in Names[type])
                    Assert.Equal((type, name), (SourceCoercion.ClassifyDescriptor(name), name));
            var bounded = typeof(BoundedReads).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(write => write.ReturnType == typeof(string) && write.Name != nameof(BoundedReads.InnerOf))
                .Select(write => (string)write.Invoke(null, write.GetParameters().Select(p => p.ParameterType == typeof(string)
                    ? "Gamepad LeftStickRing" : Activator.CreateInstance(p.ParameterType)).ToArray()))
                .ToList();
            Assert.Contains(bounded, name => name.StartsWith("Hold ", StringComparison.Ordinal));
            Assert.All(Names.Values.SelectMany(names => names).Concat(bounded), name =>
            {
                string clean = SourceCoercion.StripLegacyPrefix(letters + name, out bool invert, out bool half);
                Assert.Equal((name, letters.Contains('I'), letters.Contains('H')), (clean, invert, half));
            });
        }

        // ─── The page: shown and saved ───

        /// <summary>A row of an imported Cross Gate D-pad is shown on the
        /// Mappings page and saved, which every visit to the page does. Its
        /// input stays the one that was imported, and Invert is the only thing
        /// a click on Invert changes.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ThePageKeepsACrossGateWhole(bool inverted)
        {
            var (settings, devices, sets) = (SettingsManager.UserSettings, SettingsManager.UserDevices, SettingsManager.SlotMappingSets);
            var (created, hook) = (SettingsManager.SlotCreated[0], SettingsService.AfterMappingSetsRefreshed);
            var (stale, suppressed) = (InputService.VmMappingsStale, InputService.SuppressMappingEditPush);
            try
            {
                var pad = Guid.NewGuid();
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserDevices.Items.Add(new UserDevice
                {
                    InstanceGuid = pad, ProductName = "Device", IsOnline = true,
                    CapType = InputDeviceType.Gamepad, CapAxeCount = 6, CapButtonCount = 11, CapPovCount = 1,
                });
                var assigned = new UserSetting { InstanceGuid = pad, MapTo = 0 };
                assigned.SetPadSetting(new PadSetting());
                SettingsManager.UserSettings.Items.Add(assigned);
                SettingsManager.SlotCreated[0] = true;
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.SlotMappingSets[0] = new MappingSet
                {
                    Rows = new()
                    {
                        new MappingRow
                        {
                            Target = "ButtonA", LayerMask = "Base",
                            Sources = new() { new MappingSource { DeviceGuid = pad.ToString(), Descriptor = CrossGate, Invert = inverted } },
                        },
                    },
                };
                InputService.VmMappingsStale = InputService.SuppressMappingEditPush = false;
                var vm = new MainViewModel();
                var service = new SettingsService(vm);
                (string, bool, bool) Stored()
                {
                    service.FlushPendingDeviceEdits();
                    var source = SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == "ButtonA").Sources.Single();
                    return (source.Descriptor, source.Invert, source.HalfAxis);
                }

                InputService.RefreshMappingsToViewModel(vm.Pads[0]);
                var row = vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "ButtonA");
                Assert.Equal((inverted, false), (row.IsInverted, row.IsHalfAxis));
                Assert.Equal((CrossGate, inverted, false), Stored());
                row.IsInverted = !inverted;
                Assert.Equal((CrossGate, !inverted, false), Stored());

                // The row read again, as the next visit to the page does.
                InputService.RefreshMappingsToViewModel(vm.Pads[0]);
                Assert.Equal((CrossGate, !inverted, false), Stored());
            }
            finally
            {
                (SettingsManager.UserSettings, SettingsManager.UserDevices, SettingsManager.SlotMappingSets) = (settings, devices, sets);
                (SettingsManager.SlotCreated[0], SettingsService.AfterMappingSetsRefreshed) = (created, hook);
                (InputService.VmMappingsStale, InputService.SuppressMappingEditPush) = (stale, suppressed);
            }
        }

        /// <summary>A row the page of 7.0.0 saved from an imported Cross Gate
        /// D-pad gets its input back, when the settings load and when its
        /// profile is applied. Every other input stays as it was
        /// saved.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ASavedCrossGateGetsItsLetterBack(bool profile)
        {
            var saved = new MappingSet
            {
                Rows = new()
                {
                    new MappingRow
                    {
                        Target = "ButtonA", LayerMask = "Base",
                        Sources = new()
                        {
                            new MappingSource { Descriptor = CrossGate.Substring(1), HalfAxis = true },
                            new MappingSource { Descriptor = CrossGate.Substring(1), HalfAxis = true, Invert = true },
                            new MappingSource { Descriptor = "old name", HalfAxis = true },
                            new MappingSource { Descriptor = "Axis 2", HalfAxis = true, Invert = true },
                        },
                    },
                },
            };
            var sets = SettingsManager.SlotMappingSets;
            try
            {
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                if (profile) SettingsManager.SlotMappingSets[0] = InputService.CloneMappingSetDeep(saved);
                else SettingsService.LoadOrMigrateSlotMappingSetsForTest(new[] { saved });
                Assert.Equal(new[] { (CrossGate, false, false), (CrossGate, true, false), ("old name", false, true), ("Axis 2", true, true) },
                    SettingsManager.SlotMappingSets[0].Rows.Single().Sources.Select(s => (s.Descriptor, s.Invert, s.HalfAxis)));
            }
            finally { SettingsManager.SlotMappingSets = sets; }
        }

        /// <summary>An input that works only while a direction of a Cross Gate
        /// D-pad is held, as an import writes it.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ACrossGateHoldsAGateOpen(bool second)
        {
            string device = Guid.NewGuid().ToString();
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            state.Buttons[3] = true;
            var gated = new MappingSource { Descriptor = "Button 3" };
            if (second) gated.Gate2Descriptor = CrossGate; else gated.GateDescriptor = CrossGate;
            bool Reads(int up, long now)
            {
                state.Axis[1] = up;
                BoundedReads.StepPulls(Guid.Parse(device), device, state, now);
                return SourceEvaluator.EvaluateForButtonTarget(state, gated, 50, 0, "ButtonA", 0, new SourceKindRuntime(), 0.001, device);
            }
            Assert.False(Reads(32768, 0));
            Assert.True(Reads(0, 1000));
            Assert.False(Reads(32768, 2000));
        }

        // ─── Migrator round-trip: the layer that corrupted the descriptor ───

        [Theory]
        [InlineData("IR Pointer X")]
        [InlineData("IR Pointer Y")]
        [InlineData("IR Brightness")]
        [InlineData("Balance Total Weight")]
        [InlineData("Balance Lean X")]
        [InlineData("Balance Lean Y")]
        [InlineData("Mouse Position X")]
        [InlineData("Mouse Position Y")]
        [InlineData("Mouse Motion X")]
        [InlineData("Mouse Motion Y")]
        [InlineData("Ring-Con Squeeze")]
        [InlineData("Ring-Con Pull")]
        [InlineData(CrossGate)]
        public void BuildFromLegacy_KeepsExemptDescriptorsIntact_NoPhantomInvert(string descriptor)
        {
            var ps = new PadSetting { LeftThumbAxisX = descriptor };
            var ms = MappingSetMigrator.BuildFromLegacy(
                0, new[] { ("11111111-1111-1111-1111-111111111111", ps) });

            var row = ms.Rows.FirstOrDefault(r => r.Target == "LeftThumbAxisX");
            Assert.NotNull(row);
            var src = Assert.Single(row.Sources);
            Assert.Equal(descriptor, src.Descriptor); // byte-identical, first letter intact
            Assert.False(src.Invert);                 // no phantom Invert from the eaten prefix
            Assert.False(src.HalfAxis);               // nor a phantom Half
        }

        [Fact]
        public void BuildFromLegacy_StillStripsRealPrefixes()
        {
            // Regression guard for the guard: the legacy grammar must keep
            // working for descriptors that genuinely carry I/H prefixes.
            var ps = new PadSetting { LeftThumbAxisX = "IAxis 2", LeftThumbAxisY = "IHAxis 3" };
            var ms = MappingSetMigrator.BuildFromLegacy(
                0, new[] { ("11111111-1111-1111-1111-111111111111", ps) });

            var x = ms.Rows.First(r => r.Target == "LeftThumbAxisX").Sources.Single();
            Assert.Equal("Axis 2", x.Descriptor);
            Assert.True(x.Invert);
            Assert.False(x.HalfAxis);

            var y = ms.Rows.First(r => r.Target == "LeftThumbAxisY").Sources.Single();
            Assert.Equal("Axis 3", y.Descriptor);
            Assert.True(y.Invert);
            Assert.True(y.HalfAxis);
        }

        // ─── Evaluator: the intact descriptor reaches the right family ───

        [Fact]
        public void IrPointerX_EvaluatesFromWiiIrState()
        {
            // Raw aim is scaled by the lineage margin stretch (all three
            // Touchmote variants default pointer_marginsLeftRight = 0.4 and
            // pointer_marginsTopBottom = 0.5, a centered stretch of
            // 1 + 2*margin): x1.8 on X, x2.0 on Y, then clamped.
            var state = new CustomInputState();
            state.Ir.X = 0.3f;
            state.Ir.Y = -0.4f;
            state.Ir.Detected = true;

            var src = new MappingSource { Descriptor = "IR Pointer X" };
            Assert.Equal(0.3f * SourceCoercion.IrMarginStretchX,
                SourceCoercion.EvaluateForBipolarAxisTarget(state, src), precision: 5);

            var srcY = new MappingSource { Descriptor = "IR Pointer Y" };
            Assert.Equal(-0.4f * SourceCoercion.IrMarginStretchY,
                SourceCoercion.EvaluateForBipolarAxisTarget(state, srcY), precision: 5);
        }

        [Fact]
        public void IrPointer_MarginStretch_MatchesTheLineageDefaults()
        {
            // 1 + 2*0.4 on X, 1 + 2*0.5 on Y (Touchmote/Suegrini/Ryochan7
            // WiiTUIO/Properties/Settings.cs defaults, Trihy agrees). The
            // pair-trackable aim cannot reach +/-1 (both LEDs must stay in
            // the camera view), so without this stretch the cursor walls
            // off inside the screen in EVERY pointer mode: the border
            // transform is identity inside its region, so 4:3 stopped at
            // the same wall (owner bench, 2026-07-11: a border in
            // "boundaryless" vanilla Mouse, with the stop rectangle INSIDE
            // the 4:3 pillar geometry).
            Assert.Equal(1.8f, SourceCoercion.IrMarginStretchX, 3);
            Assert.Equal(2.0f, SourceCoercion.IrMarginStretchY, 3);

            // Reachability: aim ~0.556 hits the screen edge on X, well
            // inside the pair-trackable range.
            var state = new CustomInputState();
            state.Ir.X = 0.56f;
            state.Ir.Detected = true;
            var src = new MappingSource { Descriptor = "IR Pointer X" };
            Assert.Equal(1f, SourceCoercion.EvaluateForBipolarAxisTarget(state, src), precision: 2);
        }

        [Fact]
        public void IrPointer_HoldsItsLastAimWhenNoDotDetected()
        {
            // Sight lost: the source holds the last aim it read for the
            // device (#485), and reads center for a device it never saw.
            var prev = SourceCoercion.IrTuningProvider;
            try
            {
                SourceCoercion.IrTuningProvider = null;
                var lost = new CustomInputState();
                lost.Ir.X = 0.9f;
                lost.Ir.Detected = false;

                var unseen = new MappingSource { Descriptor = "IR Pointer X", DeviceGuid = "grammar-unseen" };
                Assert.Equal(0f, SourceCoercion.EvaluateForBipolarAxisTarget(lost, unseen), precision: 5);

                var seen = new MappingSource { Descriptor = "IR Pointer X", DeviceGuid = "grammar-seen" };
                var aim = new CustomInputState();
                aim.Ir.X = 0.25f;
                aim.Ir.Detected = true;
                SourceCoercion.BeginPollFrame();
                Assert.Equal(0.45f, SourceCoercion.EvaluateForBipolarAxisTarget(aim, seen), precision: 5);
                SourceCoercion.BeginPollFrame();
                Assert.Equal(0.45f, SourceCoercion.EvaluateForBipolarAxisTarget(lost, seen), precision: 5);
            }
            finally
            {
                SourceCoercion.IrTuningProvider = prev;
            }
        }

        [Fact]
        public void MangledDescriptor_EvaluatesDead_ProvingTheFailureMode()
        {
            // The corrupted form the migrator used to emit must evaluate to
            // nothing (this is exactly why the hardware run showed a dead
            // pointer). If this ever starts returning a value, someone added
            // an "R Pointer" family and this suite needs updating.
            var state = new CustomInputState();
            state.Ir.X = 0.63f;
            state.Ir.Detected = true;

            var src = new MappingSource { Descriptor = "R Pointer X" };
            Assert.Equal(0f, SourceCoercion.EvaluateForBipolarAxisTarget(state, src), precision: 5);
        }
    }
}
