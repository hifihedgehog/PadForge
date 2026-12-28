using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Mouse Move and Mouse Scroll by a stick's Y of the virtual controller.
    /// An Extended, Nintendo or Valve controller counts a stick's Y down, an
    /// Xbox or PlayStation one counts it up, and through 7.0.0 a step on one of
    /// the first three ran against its stick. A new step goes with its stick on
    /// every controller. One saved through 7.0.0 moves the way it did, and its
    /// Invert Axis says which way that is.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MacroMouseStickYTests : IDisposable
    {
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly MethodInfo ToGamepad = typeof(InputManager).GetMethods(Statics)
            .Single(m => m.Name == "MapInputToGamepad" && m.GetParameters().Length == 5);

        // The raw pass leaves the layout of its controller behind, which other
        // tests read the axes by.
        private static readonly FieldInfo RawLayout = typeof(InputManager).GetField("_currentRawLayout", Statics);

        private readonly SettingsCollection _savedSettings = SettingsManager.UserSettings;
        private readonly DeviceCollection _savedDevices = SettingsManager.UserDevices;
        private readonly MappingSet[] _savedSets = SettingsManager.SlotMappingSets;
        private readonly bool[] _savedCreated = SettingsManager.SlotCreated;
        private readonly string[] _savedWires = { SettingsManager.GetWireStamp(0), SettingsManager.GetWireStamp(1) };
        private readonly object _savedLayout = RawLayout.GetValue(null);

        public MacroMouseStickYTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotCreated[1] = true;
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _savedSettings;
            SettingsManager.UserDevices = _savedDevices;
            SettingsManager.SlotMappingSets = _savedSets;
            SettingsManager.SlotCreated = _savedCreated;
            for (int slot = 0; slot < _savedWires.Length; slot++) SettingsManager.StampNintendoWire(slot, _savedWires[slot]);
            RawLayout.SetValue(null, _savedLayout);
        }

        /// <summary>Which way a step goes for a stick pushed up and for one
        /// pushed down, 1 for up.</summary>
        private static readonly (int, int) WithItsStick = (1, -1), AgainstItsStick = (-1, 1);

        /// <summary>Each kind of controller with its preset, with both actions
        /// and both sticks. The Steam Deck is one of the Valve presets, which
        /// are of the Extended type.</summary>
        public static IEnumerable<object[]> Steps =>
            from pad in new (VirtualControllerType Type, string Preset)[]
            {
                (VirtualControllerType.Extended, HMaestroProfileCatalog.CustomProfileId),
                (VirtualControllerType.Extended, "steam-deck-composite"),
                (VirtualControllerType.Nintendo, "switch-pro"),
                (VirtualControllerType.Xbox, null),
                (VirtualControllerType.PlayStation, null),
            }
            from action in new[] { MacroActionType.MouseMove, MacroActionType.MouseScroll }
            from stick in new[] { 0, 1 }
            select new object[] { pad.Type, pad.Preset, action, stick };

        private static MacroAxisTarget Y(int stick) => stick == 0 ? MacroAxisTarget.LeftStickY : MacroAxisTarget.RightStickY;

        /// <summary>A macro that always runs, with a step made by Add Action,
        /// as the page makes one.</summary>
        private static MacroItem NewMacro(MacroActionType action, int stick)
        {
            var macro = new MacroItem { PadIndex = 0, IsEnabled = true, TriggerMode = MacroTriggerMode.Always };
            macro.AddActionCommand.Execute(null);
            macro.SelectedAction.Type = action;
            macro.SelectedAction.AxisTarget = Y(stick);
            return macro;
        }

        /// <summary>The same with a step as a file holds it.</summary>
        private static MacroData Saved(ActionData step)
            => new() { TriggerMode = MacroTriggerMode.Always, Actions = new[] { step } };

        private static (int, int) Ways(VirtualControllerType type, int stick, MacroItem macro)
            => (Way(type, stick, up: true, macro), Way(type, stick, up: false, macro));

        /// <summary>Which way the macro moves the pointer or the wheel while a
        /// stick of the device is pushed all the way. The push goes through
        /// Step 3 from the value the device reports, so the way each controller
        /// holds its Y is the engine's own.</summary>
        private static int Way(VirtualControllerType type, int stick, bool up, MacroItem macro)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            // A device counts its Y down, so 0 is all the way up.
            state.Axis[2 * stick + 1] = up ? 0 : 65535;
            var sticks = new PadSetting
            {
                LeftThumbAxisX = "Axis 0", LeftThumbAxisY = "Axis 1", RightThumbAxisX = "Axis 2", RightThumbAxisY = "Axis 3",
            };

            // The Switch Pro Controller has no trigger axis. With two triggers,
            // the first one's axis lies between the two sticks.
            bool noTriggers = type == VirtualControllerType.Nintendo;
            var layout = noTriggers
                ? new CustomControllerLayout { Axes = 4, Sticks = 2, Triggers = 0, Buttons = 4, Povs = 1 }
                : new CustomControllerLayout { Axes = 6, Sticks = 2, Triggers = 2, Buttons = 4, Povs = 1 };
            var rows = noTriggers
                ? StickEngine.Rows("RawAxis0", "RawAxis1", "RawAxis2", "RawAxis3")
                : StickEngine.Rows("RawAxis0", "RawAxis1", "RawAxis3", "RawAxis4");

            var engine = new InputManager();
            engine.SlotCustomLayouts[macro.PadIndex] = layout;
            var macros = new[] { macro };
            var raw = default(RawHidState);
            InputManager.EnsureRawShapeForTest(ref raw, layout);
            InputManager.DrainPendingMouseMoveForTests();
            InputManager.DrainPendingScrollForTests();
            for (int pass = 0; pass < 3; pass++)
            {
                if (StickEngine.IsRaw(type))
                {
                    InputManager.MapInputToExtendedRaw(ref raw, state, sticks, layout, rows, "", 0);
                    engine.EvaluateSlotMacrosExtended(ref raw, macros);
                }
                else
                {
                    var gp = (Gamepad)ToGamepad.Invoke(null, new object[] { state, sticks, "", 0, null });
                    engine.EvaluateSlotMacros(ref gp, macros);
                }
            }
            var moved = InputManager.DrainPendingMouseMoveForTests();
            var scrolled = InputManager.DrainPendingScrollForTests();
            Assert.Equal((0, 0), (moved.Dx, scrolled.Horizontal));
            bool wheel = macro.Actions[0].Type == MacroActionType.MouseScroll;
            Assert.Equal(0, wheel ? moved.Dy : scrolled.Vertical);
            // The screen counts its Y down, and the wheel counts up.
            return Math.Sign(wheel ? scrolled.Vertical : -moved.Dy);
        }

        // ── New steps ──

        /// <summary>The pointer and the wheel go up with a stick pushed up, and
        /// with Invert Axis on they go down, on every controller.</summary>
        [Theory]
        [MemberData(nameof(Steps))]
        public void ANewStep_GoesWithItsStick(VirtualControllerType type, string preset, MacroActionType action, int stick)
        {
            var macro = NewMacro(action, stick);
            macro.RawProfileId = preset;
            Assert.False(macro.Actions[0].InvertAxis);
            Assert.Equal(WithItsStick, Ways(type, stick, macro));
            macro.Actions[0].InvertAxis = true;
            Assert.Equal(AgainstItsStick, Ways(type, stick, macro));
        }

        /// <summary>A step a program writes says nothing of the way it counts
        /// Invert Axis, and it is a new one, not one from 7.0.0. One the program
        /// read and gives back stays as it is.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended)]
        [InlineData(VirtualControllerType.Nintendo)]
        [InlineData(VirtualControllerType.Xbox)]
        public void AStepAProgramWrites_GoesWithItsStick(VirtualControllerType type)
        {
            MacroItem Save(MacroData data) => SettingsService.LoadMacroFromData(SettingsService.OfThisVersion(data), type, null);

            var macro = Save(Saved(new ActionData { Type = MacroActionType.MouseMove, AxisTarget = MacroAxisTarget.RightStickY }));
            Assert.False(macro.Actions[0].InvertAxis);
            Assert.Equal(WithItsStick, Ways(type, 1, macro));

            macro.Actions[0].InvertAxis = true;
            Assert.Equal(AgainstItsStick, Ways(type, 1, Save(SettingsService.BuildMacroDataForMacro(macro, 0))));

            Assert.Contains("SettingsService.LoadMacroFromData(SettingsService.OfThisVersion(data),",
                ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Assistant.cs"));
        }

        // ── Saved steps ──

        /// <summary>A step saved through 7.0.0 names no way to count from. On
        /// Extended, Nintendo and Valve it ran against its stick, and with
        /// Invert Axis on it went with it. It still does, and Invert Axis shows
        /// on for the first and off for the second. On Xbox and PlayStation it
        /// is as it was.</summary>
        [Theory]
        [MemberData(nameof(Steps))]
        public void AStepSavedThrough700_MovesTheWayItDid(VirtualControllerType type, string preset, MacroActionType action, int stick)
        {
            foreach (bool inverted in new[] { false, true })
            {
                var macro = SettingsService.LoadMacroFromData(
                    Saved(new ActionData { Type = action, AxisTarget = Y(stick), InvertAxis = inverted }), type, null, preset);
                bool against = StickEngine.IsRaw(type) != inverted;
                Assert.Equal(against ? AgainstItsStick : WithItsStick, Ways(type, stick, macro));
                Assert.Equal(against, macro.Actions[0].InvertAxis);
            }
        }

        /// <summary>The settings file and a profile hold a step as 7.0.0 reads
        /// it, by InvertAxis alone and from the controller's own Y. So a file
        /// opened there again moves the pointer the same way, and one saved
        /// there, which drops what 7.0.0 does not know, still loads
        /// right.</summary>
        [Theory]
        [MemberData(nameof(Steps))]
        public void AFile_GoesTo700AndBack(VirtualControllerType type, string preset, MacroActionType action, int stick)
        {
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            var pad = vm.Pads[0];
            pad.OutputType = type;
            if (preset != null) pad.ProfileId = preset;
            pad.Macros.Add(NewMacro(action, stick));

            var xml = new XmlSerializer(typeof(MacroData[]));
            MacroData[] Read(string text) => (MacroData[])xml.Deserialize(new StringReader(text));
            var written = new StringWriter();
            xml.Serialize(written, settings.BuildMacroData());
            string file = written.ToString();
            string savedBy700 = Regex.Replace(file, "<StickYCountsDown>.*?</StickYCountsDown>", "");
            Assert.NotEqual(file, savedBy700);

            // 7.0.0 needs the inversion there for a step that goes with its
            // stick, and none on Xbox and PlayStation.
            Assert.Equal(StickEngine.IsRaw(type), Assert.Single(Assert.Single(Read(savedBy700)).Actions).InvertAxis);
            foreach (string text in new[] { file, savedBy700 })
            {
                settings.LoadMacros(Read(text));
                var macro = Assert.Single(pad.Macros);
                Assert.False(macro.Actions[0].InvertAxis);
                Assert.Equal(WithItsStick, Ways(type, stick, macro));
            }
            // A file of this version says itself what it counts from, whatever
            // type the controller has by then.
            foreach (var other in new[] { VirtualControllerType.Extended, VirtualControllerType.Xbox })
                Assert.False(SettingsService.LoadMacroFromData(Assert.Single(Read(file)), other, null).Actions[0].InvertAxis);
        }

        /// <summary>A copy moves as its original does, also on a controller of
        /// another kind, and so does a step whose controller takes another
        /// type.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, VirtualControllerType.Xbox)]
        [InlineData(VirtualControllerType.PlayStation, VirtualControllerType.Nintendo)]
        [InlineData(VirtualControllerType.Nintendo, VirtualControllerType.Extended)]
        public void ACopy_MovesAsItsOriginal(VirtualControllerType from, VirtualControllerType to)
        {
            foreach (bool inverted in new[] { false, true })
            {
                var way = inverted ? AgainstItsStick : WithItsStick;
                var vm = new MainViewModel();
                PadViewModel source = vm.Pads[0], target = vm.Pads[1];
                source.OutputType = from;
                target.OutputType = to;
                var macro = NewMacro(MacroActionType.MouseMove, 1);
                macro.Actions[0].InvertAxis = inverted;
                source.Macros.Add(macro);
                source.SelectedMacro = macro;

                macro.DuplicateActionCommand.Execute(null);
                Assert.Equal(new[] { inverted, inverted }, macro.Actions.Select(a => a.InvertAxis));
                source.DuplicateMacroCommand.Execute(null);
                Assert.Equal(2, source.Macros.Count);
                Assert.All(source.Macros, m => Assert.Equal(way, Ways(from, 1, m)));

                Assert.True(MainWindow.PasteMacros(target, MainWindow.CopiedMacroText(source, macro)));
                MainWindow.CopyMacros(source, target);
                Assert.Equal(3, target.Macros.Count);
                Assert.All(target.Macros, m => Assert.Equal(way, Ways(to, 1, m)));

                source.OutputType = to;
                Assert.All(source.Macros, m => Assert.Equal(way, Ways(to, 1, m)));
            }
        }

        /// <summary>No other step's Invert Axis is touched, on any controller,
        /// and none says what it counts from: not one of a stick's X, a trigger
        /// or an axis of the device.</summary>
        [Fact]
        public void EveryOtherStep_KeepsItsInvertAxis()
        {
            var steps = new[]
            {
                new ActionData { Type = MacroActionType.MouseMove, AxisTarget = MacroAxisTarget.LeftStickX },
                new ActionData { Type = MacroActionType.MouseScroll, AxisTarget = MacroAxisTarget.RightTrigger },
                new ActionData
                {
                    Type = MacroActionType.MouseScroll, AxisSource = MacroAxisSource.InputDevice,
                    AxisTarget = MacroAxisTarget.LeftStickY, SourceDeviceAxisIndex = 1,
                },
            };
            var xml = new XmlSerializer(typeof(MacroData));
            foreach (var type in Enum.GetValues<VirtualControllerType>())
                foreach (var step in steps)
                    foreach (bool inverted in new[] { false, true })
                    {
                        step.InvertAxis = inverted;
                        var macro = SettingsService.LoadMacroFromData(Saved(step), type, null);
                        Assert.Equal(inverted, macro.Actions[0].InvertAxis);
                        var data = SettingsService.BuildMacroDataForMacro(macro, 0);
                        Assert.Equal(inverted, data.Actions[0].InvertAxis);
                        var written = new StringWriter();
                        xml.Serialize(written, data);
                        Assert.DoesNotContain("StickYCountsDown", written.ToString());
                        Assert.DoesNotContain("StickYCountsDown", SettingsService.SerializeMacrosToClipboard(new[] { data }));
                    }
        }
    }
}
