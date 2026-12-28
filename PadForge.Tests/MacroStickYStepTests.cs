using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The other macro parts with a stick's Y of the virtual controller: the
    /// volume steps that read it, the axis steps that push it and the axis
    /// trigger that waits for it. An Extended, Nintendo or Valve controller
    /// counts a stick's Y down, an Xbox or PlayStation one counts it up, and
    /// through 7.0.0 each of these counted with its controller. Now up is up in
    /// every step on every controller. A step saved through 7.0.0 does what it
    /// did, and an axis trigger copied to a controller that counts the other
    /// way still fires on the same push.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MacroStickYStepTests : IDisposable
    {
        // The slots, sets and devices of these tests are the ones of the mouse
        // steps' tests, put back the same way.
        private readonly MacroMouseStickYTests _statics = new();

        public void Dispose() => _statics.Dispose();

        private static readonly MacroActionType[] VolumeTypes = { MacroActionType.SystemVolume, MacroActionType.AppVolume };

        private static readonly MacroActionType[] AxisTypes =
        {
            MacroActionType.AxisSet, MacroActionType.AxisHold, MacroActionType.AxisAdd,
            MacroActionType.AxisSetLatched, MacroActionType.ToggleVcAxis, MacroActionType.RepeatVcAxisWhileHeld,
        };

        /// <summary>Each kind of controller with its preset, with every one of
        /// the steps and both sticks. The Steam Deck is one of the Valve
        /// presets, which are of the Extended type.</summary>
        private static IEnumerable<object[]> OnEveryController(MacroActionType[] steps) =>
            from pad in new (VirtualControllerType Type, string Preset)[]
            {
                (VirtualControllerType.Extended, HMaestroProfileCatalog.CustomProfileId),
                (VirtualControllerType.Extended, "steam-deck-composite"),
                (VirtualControllerType.Nintendo, "switch-pro"),
                (VirtualControllerType.Xbox, null),
                (VirtualControllerType.PlayStation, null),
            }
            from step in steps
            from stick in new[] { 0, 1 }
            select new object[] { pad.Type, pad.Preset, step, stick };

        public static IEnumerable<object[]> VolumeSteps => OnEveryController(VolumeTypes);
        public static IEnumerable<object[]> AxisSteps => OnEveryController(AxisTypes);
        public static IEnumerable<object[]> AllSteps => OnEveryController(VolumeTypes.Concat(AxisTypes).ToArray());

        private static MacroAxisTarget Y(int stick) => stick == 0 ? MacroAxisTarget.LeftStickY : MacroAxisTarget.RightStickY;

        /// <summary>A macro that always runs, with a step made by Add Action,
        /// as the page makes one.</summary>
        private static MacroItem NewMacro(MacroActionType type, int stick, double percent = 0)
        {
            var macro = new MacroItem { PadIndex = 0, IsEnabled = true, TriggerMode = MacroTriggerMode.Always };
            macro.AddActionCommand.Execute(null);
            var step = macro.SelectedAction;
            step.Type = type;
            step.AxisTarget = Y(stick);
            step.AxisValuePercent = percent;
            step.ProcessName = "game";
            return macro;
        }

        /// <summary>The same as a file of 7.0.0 holds it, loaded.</summary>
        private static MacroItem From700(ActionData step, VirtualControllerType type, string preset = null)
        {
            step.ProcessName = "game";
            return SettingsService.LoadMacroFromData(
                new MacroData { TriggerMode = MacroTriggerMode.Always, Actions = new[] { step } }, type, null, preset);
        }

        /// <summary>Runs a macro three passes with a stick held all the way up
        /// (1), all the way down (-1) or not at all (0), and gives where its Y
        /// is after each, counted up. A raw controller holds a stick's Y as HID
        /// does, so all the way up is the lowest value.</summary>
        private static int[] Run(InputManager engine, VirtualControllerType type, int stick, int push, MacroItem macro)
        {
            var macros = new[] { macro };
            var places = new int[3];
            for (int pass = 0; pass < places.Length; pass++)
            {
                if (StickEngine.IsRaw(type))
                {
                    var raw = RawHidState.Create(6, 32, 1);
                    raw.Povs[0] = -1;
                    // The triggers rest at the bottom of their range.
                    raw.Axes[2] = raw.Axes[5] = short.MinValue;
                    int y = stick == 0 ? 1 : 4;
                    raw.Axes[y] = push > 0 ? short.MinValue : push < 0 ? short.MaxValue : (short)0;
                    engine.EvaluateSlotMacrosExtended(ref raw, macros);
                    places[pass] = -raw.Axes[y];
                }
                else
                {
                    short held = push > 0 ? short.MaxValue : push < 0 ? short.MinValue : (short)0;
                    var gp = new Gamepad();
                    if (stick == 0) gp.ThumbLY = held;
                    else gp.ThumbRY = held;
                    engine.EvaluateSlotMacros(ref gp, macros);
                    places[pass] = stick == 0 ? gp.ThumbLY : gp.ThumbRY;
                }
            }
            return places;
        }

        // ── Volume ──

        /// <summary>The volumes a step sets for its stick all the way up, at
        /// rest and all the way down. The volume of this PC stays as it
        /// is.</summary>
        private static float[] Volumes(VirtualControllerType type, int stick, MacroItem macro)
            => new[] { 1, 0, -1 }.Select(push =>
            {
                var set = new ConcurrentQueue<float>();
                var engine = new InputManager { VolumeWorkerPeriodMs = 1, VolumeWorkerIdleMs = 1 };
                engine.SystemVolumeApply = (volume, osd) => set.Enqueue(volume);
                engine.AppVolumeApply = (volume, name) => set.Enqueue(volume);
                Run(engine, type, stick, push, macro);
                Assert.True(SpinWait.SpinUntil(() => !set.IsEmpty, 5_000), "the step set no volume");
                Assert.True(set.TryPeek(out float first));
                return MathF.Round(first, 3);
            }).ToArray();

        private static readonly float[] LouderUp = { 1f, 0.5f, 0f }, LouderDown = { 0f, 0.5f, 1f };

        /// <summary>A stick pushed up is louder, and with Invert Axis on it is
        /// quieter, on every controller.</summary>
        [Theory]
        [MemberData(nameof(VolumeSteps))]
        public void ANewVolumeStep_IsLouderWithItsStickUp(VirtualControllerType type, string preset, MacroActionType step, int stick)
        {
            var macro = NewMacro(step, stick);
            macro.RawProfileId = preset;
            Assert.False(macro.Actions[0].InvertAxis);
            Assert.Equal(LouderUp, Volumes(type, stick, macro));
            macro.Actions[0].InvertAxis = true;
            Assert.Equal(LouderDown, Volumes(type, stick, macro));
        }

        /// <summary>One saved through 7.0.0 sets what it set: on Extended,
        /// Nintendo and Valve it was louder with its stick down, and louder up
        /// with Invert Axis on. Invert Axis now shows the opposite
        /// there.</summary>
        [Theory]
        [MemberData(nameof(VolumeSteps))]
        public void AVolumeStepSavedThrough700_SetsWhatItSet(VirtualControllerType type, string preset, MacroActionType step, int stick)
        {
            foreach (bool inverted in new[] { false, true })
            {
                var macro = From700(new ActionData { Type = step, AxisTarget = Y(stick), InvertAxis = inverted }, type, preset);
                bool louderDown = StickEngine.IsRaw(type) != inverted;
                Assert.Equal(louderDown, macro.Actions[0].InvertAxis);
                Assert.Equal(louderDown ? LouderDown : LouderUp, Volumes(type, stick, macro));
            }
        }

        // ── Steps that push a stick ──

        /// <summary>Where a step puts a stick nobody touches, counted up. A
        /// step that repeats or toggles leaves it alone on some
        /// passes.</summary>
        private static int Pushed(VirtualControllerType type, int stick, MacroItem macro)
            => Run(new InputManager(), type, stick, 0, macro).FirstOrDefault(place => place != 0);

        /// <summary>A positive percent pushes the stick up and a negative one
        /// pushes it down, on every controller.</summary>
        [Theory]
        [MemberData(nameof(AxisSteps))]
        public void ANewAxisStep_PushesUpForAPositivePercent(VirtualControllerType type, string preset, MacroActionType step, int stick)
        {
            foreach (int percent in new[] { 100, 40, -40, -100 })
            {
                var macro = NewMacro(step, stick, percent);
                macro.RawProfileId = preset;
                int pushed = Pushed(type, stick, macro);
                Assert.Equal(macro.Actions[0].AxisValue, pushed);
                Assert.Equal(Math.Sign(percent), Math.Sign(pushed));
            }
        }

        /// <summary>One saved through 7.0.0 pushes where it pushed: on
        /// Extended, Nintendo and Valve a positive value went down, and it is
        /// shown as a negative percent there now.</summary>
        [Theory]
        [MemberData(nameof(AxisSteps))]
        public void AnAxisStepSavedThrough700_PushesWhereItDid(VirtualControllerType type, string preset, MacroActionType step, int stick)
        {
            foreach (short value in new short[] { short.MaxValue, 12000, -12000, short.MinValue })
            {
                var macro = From700(new ActionData { Type = step, AxisTarget = Y(stick), AxisValue = value }, type, preset);
                // The lowest value has no opposite, so its push ends one count
                // short of where it did.
                int before = StickEngine.IsRaw(type) ? Math.Min(-value, short.MaxValue) : value;
                Assert.Equal(before, macro.Actions[0].AxisValue);
                Assert.Equal(before, Pushed(type, stick, macro));
            }
        }

        /// <summary>An imported step that pushes up does so on every controller
        /// the import makes.</summary>
        [Theory]
        [InlineData("360", VirtualControllerType.Xbox)]
        [InlineData("ds4", VirtualControllerType.PlayStation)]
        [InlineData("nintendoswitchpro", VirtualControllerType.Nintendo)]
        public void AnImportedStep_PushesUpOnEveryController(string virtualType, VirtualControllerType type)
        {
            var profile = RewasdImportTests.Import(RewasdImportTests.File(virtualType: virtualType,
                masks: "[" + RewasdImportTests.Mask(1, 11, 30) + "]",
                mappings: "[" + RewasdImportTests.Map(1,
                    """[{"gamepad":{"id":1,"buttonId":40,"absolute":true,"value":32767}}]""", mode: "onetime") + "]")).Profile;
            Assert.Equal((int)type, profile.SlotControllerTypes[0]);
            var macro = SettingsService.LoadMacroFromData(Assert.Single(profile.Macros), type, null);
            Assert.Equal(MacroAxisTarget.LeftStickY, Assert.Single(macro.Actions).AxisTarget);
            macro.TriggerMode = MacroTriggerMode.Always;
            Assert.InRange(Pushed(type, 0, macro), 32000, short.MaxValue);
        }

        /// <summary>A profile sets a controller's new type while the engine still
        /// runs the macros of before, under the type of before. Their directions
        /// stay, since the profile brings the macros of the new type. A change by
        /// hand turns them.</summary>
        [Fact]
        public void AProfilesNewType_TurnsNoMacroOfBefore()
        {
            var pad = new MainViewModel().Pads[0];
            var macro = new MacroItem
            {
                TriggerAxisTargets = new[] { MacroAxisTarget.LeftStickY },
                TriggerAxisDirections = new[] { MacroAxisDirection.Positive },
            };
            pad.Macros.Add(macro);
            Assert.Equal(VirtualControllerType.Xbox, pad.OutputType);
            InputService.VmMappingsStale = true;
            try { pad.OutputType = VirtualControllerType.Extended; }
            finally { InputService.VmMappingsStale = false; }
            Assert.Equal(new[] { MacroAxisDirection.Positive }, macro.TriggerAxisDirections);
            pad.OutputType = VirtualControllerType.Xbox;
            Assert.Equal(new[] { MacroAxisDirection.Negative }, macro.TriggerAxisDirections);
        }

        // ── Files ──

        /// <summary>The settings file and a profile hold each of these steps as
        /// 7.0.0 reads it, counted from the controller's own Y. It does the same
        /// there, and one saved there, which drops what 7.0.0 does not know,
        /// still loads right.</summary>
        [Theory]
        [MemberData(nameof(AllSteps))]
        public void AFile_GoesTo700AndBack(VirtualControllerType type, string preset, MacroActionType step, int stick)
        {
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            var pad = vm.Pads[0];
            pad.OutputType = type;
            if (preset != null) pad.ProfileId = preset;
            pad.Macros.Add(NewMacro(step, stick, percent: 100));

            var xml = new XmlSerializer(typeof(MacroData[]));
            MacroData[] Read(string text) => (MacroData[])xml.Deserialize(new StringReader(text));
            var written = new StringWriter();
            xml.Serialize(written, settings.BuildMacroData());
            string file = written.ToString();
            string savedBy700 = Regex.Replace(file, "<StickYCountsDown>.*?</StickYCountsDown>", "");
            Assert.NotEqual(file, savedBy700);

            // A volume step is turned by its Invert Axis, one that pushes the
            // stick by its value, and neither by both.
            bool pushes = AxisTypes.Contains(step), raw = StickEngine.IsRaw(type);
            var held = Assert.Single(Assert.Single(Read(savedBy700)).Actions);
            Assert.Equal(raw && !pushes, held.InvertAxis);
            Assert.Equal(raw && pushes ? -short.MaxValue : short.MaxValue, held.AxisValue);
            foreach (string text in new[] { file, savedBy700 })
            {
                settings.LoadMacros(Read(text));
                var loaded = Assert.Single(Assert.Single(pad.Macros).Actions);
                Assert.False(loaded.InvertAxis);
                Assert.Equal(short.MaxValue, loaded.AxisValue);
            }
        }

        /// <summary>No other step is touched, on any controller, and none says
        /// what it counts from: not one that pushes a stick's X or a trigger,
        /// not Scale Axis, which multiplies a push, and not a volume step of
        /// another axis or of the device.</summary>
        [Fact]
        public void EveryOtherStep_StaysAsItIs()
        {
            var steps = new[]
            {
                new ActionData { Type = MacroActionType.AxisSet, AxisTarget = MacroAxisTarget.LeftStickX },
                new ActionData { Type = MacroActionType.AxisHold, AxisTarget = MacroAxisTarget.RightTrigger },
                new ActionData { Type = MacroActionType.AxisScale, AxisTarget = MacroAxisTarget.LeftStickY },
                new ActionData { Type = MacroActionType.SystemVolume, AxisTarget = MacroAxisTarget.RightStickX },
                new ActionData
                {
                    Type = MacroActionType.AppVolume, AxisSource = MacroAxisSource.InputDevice,
                    AxisTarget = MacroAxisTarget.RightStickY, SourceDeviceAxisIndex = 1,
                },
            };
            foreach (var type in Enum.GetValues<VirtualControllerType>())
                foreach (var step in steps)
                {
                    step.AxisValue = 12000;
                    step.InvertAxis = true;
                    var macro = From700(step, type);
                    Assert.Equal(((short)12000, true), (macro.Actions[0].AxisValue, macro.Actions[0].InvertAxis));
                    var data = SettingsService.BuildMacroDataForMacro(macro, 0, type);
                    Assert.Equal(((short)12000, true), (data.Actions[0].AxisValue, data.Actions[0].InvertAxis));
                    Assert.DoesNotContain("StickYCountsDown", SettingsService.SerializeMacrosToClipboard(new[] { data }));
                    Assert.Null(SettingsService.OfThisVersion(data).Actions[0].StickYCountsDown);
                }
        }

        // ── The axis trigger ──

        /// <summary>A macro that waits for one way of a stick's Y, given as its
        /// controller counts it.</summary>
        private static MacroItem Waits(VirtualControllerType type, int stick, bool up)
        {
            var macro = new MacroItem
            {
                PadIndex = 0, IsEnabled = true, TriggerMode = MacroTriggerMode.WhileHeld,
                TriggerAxisTargets = new[] { Y(stick) }, TriggerAxisThreshold = 50,
                TriggerAxisDirections = new[]
                {
                    up != StickEngine.IsRaw(type) ? MacroAxisDirection.Positive : MacroAxisDirection.Negative,
                },
            };
            macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 });
            return macro;
        }

        /// <summary>Whether a macro runs for its stick pushed up and for it
        /// pushed down. Each push runs a macro of its own, so none finds one
        /// running already.</summary>
        private static (bool Up, bool Down) Fires(VirtualControllerType type, int stick, MacroItem macro)
        {
            bool For(int push)
            {
                var own = SettingsService.LoadMacroFromData(SettingsService.BuildMacroDataForMacro(macro, 0), type, null);
                Run(new InputManager(), type, stick, push, own);
                return own.IsExecuting;
            }
            return (For(1), For(-1));
        }

        /// <summary>A macro copied to a controller that counts its Y the other
        /// way fires on the same push as its original, whichever way it was
        /// copied, and so does one whose controller takes another type.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, VirtualControllerType.Xbox)]
        [InlineData(VirtualControllerType.Xbox, VirtualControllerType.Extended)]
        [InlineData(VirtualControllerType.PlayStation, VirtualControllerType.Nintendo)]
        [InlineData(VirtualControllerType.Nintendo, VirtualControllerType.PlayStation)]
        [InlineData(VirtualControllerType.Nintendo, VirtualControllerType.Extended)]
        [InlineData(VirtualControllerType.Xbox, VirtualControllerType.PlayStation)]
        public void ACopiedAxisTrigger_FiresOnTheSamePush(VirtualControllerType from, VirtualControllerType to)
        {
            foreach (int stick in new[] { 0, 1 })
                foreach (bool up in new[] { true, false })
                {
                    var push = (up, !up);
                    var vm = new MainViewModel();
                    PadViewModel source = vm.Pads[0], target = vm.Pads[1];
                    source.OutputType = from;
                    target.OutputType = to;
                    var macro = Waits(from, stick, up);
                    source.Macros.Add(macro);
                    source.SelectedMacro = macro;
                    Assert.Equal(push, Fires(from, stick, macro));

                    source.DuplicateMacroCommand.Execute(null);
                    Assert.Equal(2, source.Macros.Count);
                    Assert.All(source.Macros, m => Assert.Equal(push, Fires(from, stick, m)));

                    Assert.True(MainWindow.PasteMacros(target, MainWindow.CopiedMacroText(source, macro)));
                    MainWindow.CopyMacros(source, target);
                    Assert.Equal(3, target.Macros.Count);
                    Assert.All(target.Macros, m => Assert.Equal(push, Fires(to, stick, m)));

                    // A whole controller's copy, and what a program reads and
                    // saves on another controller.
                    var copy = SettingsService.BuildMacroDataForMacro(macro, 0, from);
                    MainWindow.ApplySlotMacrosFromClipboard(target, SettingsService.SerializeMacrosToClipboard(new[] { copy }));
                    Assert.Equal(push, Fires(to, stick, Assert.Single(target.Macros)));
                    Assert.Equal(push, Fires(to, stick,
                        SettingsService.LoadMacroFromData(SettingsService.OfThisVersion(copy), to, null)));

                    source.OutputType = to;
                    Assert.All(source.Macros, m => Assert.Equal(push, Fires(to, stick, m)));
                    source.OutputType = from;
                    Assert.All(source.Macros, m => Assert.Equal(push, Fires(from, stick, m)));
                }

            Assert.Contains("macroData.Add(SettingsService.BuildMacroDataForMacro(m, padVm.PadIndex, padVm.OutputType));",
                ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs"));
            Assert.Contains("DataOf(SettingsService.BuildMacroDataForMacro(macro, pad.PadIndex, pad.OutputType))",
                ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Assistant.cs"));
        }

        /// <summary>Only a stick's Y with a direction is turned. The settings
        /// file, a profile and what 7.0.0 copied name no controller, and their
        /// directions stay as they are.</summary>
        [Fact]
        public void EveryOtherDirection_StaysAsItIs()
        {
            var macro = new MacroItem
            {
                TriggerAxisTargets = new[]
                {
                    MacroAxisTarget.LeftStickX, MacroAxisTarget.LeftStickY, MacroAxisTarget.RightTrigger, MacroAxisTarget.RightStickY,
                },
                TriggerAxisDirections = new[]
                {
                    MacroAxisDirection.Positive, MacroAxisDirection.Any, MacroAxisDirection.Negative, MacroAxisDirection.Negative,
                },
            };
            string before = macro.TriggerAxisDirectionList;
            string On(VirtualControllerType type, MacroData data)
                => SettingsService.LoadMacroFromData(data, type, null).TriggerAxisDirectionList;

            Assert.Equal("Positive,Any,Negative,Positive",
                On(VirtualControllerType.Extended, SettingsService.BuildMacroDataForMacro(macro, 0, VirtualControllerType.Xbox)));
            Assert.Equal(before,
                On(VirtualControllerType.PlayStation, SettingsService.BuildMacroDataForMacro(macro, 0, VirtualControllerType.Xbox)));
            foreach (var type in Enum.GetValues<VirtualControllerType>())
                Assert.Equal(before, On(type, SettingsService.BuildMacroDataForMacro(macro, 0)));

            var vm = new MainViewModel();
            vm.Pads[0].OutputType = VirtualControllerType.Extended;
            vm.Pads[0].Macros.Add(macro);
            var saved = Assert.Single(new SettingsService(vm).BuildMacroData());
            Assert.Equal((before, (bool?)null), (saved.TriggerAxisDirections, saved.StickYCountsDown));
            // A macro without a direction says nothing of one.
            Assert.Null(SettingsService.BuildMacroDataForMacro(new MacroItem(), 0, VirtualControllerType.Extended).StickYCountsDown);
        }
    }
}
