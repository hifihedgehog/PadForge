using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What Record takes from a device whose inputs are not a pad's: the
    /// Record button of a mapping row, of a macro's trigger and of an
    /// expression's variable, each on the real recorder.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordedInputTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;

        public RecordedInputTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        /// <summary>A device at rest, connected and assigned to the first
        /// virtual controller.</summary>
        private static UserDevice Device(int type)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true, CapType = type, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 });
            return device;
        }

        /// <summary>Records a mapping row: a tick at rest, then one after each
        /// step until Record has its input.</summary>
        private static string RecordRow(string target, UserDevice device, params Action[] steps)
            => RecordedRow(target, device, steps).SourceDescriptor;

        private static MappingItem RecordedRow(string target, UserDevice device, params Action[] steps)
        {
            var vm = new MainViewModel();
            var pad = vm.Pads[0];
            pad.OutputType = VirtualControllerType.PlayStation;
            pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid, Name = "Device", IsOnline = true });
            var recorder = new RecorderService(vm);
            var tick = typeof(RecorderService).GetMethod("PollTick", Any);
            var row = pad.Mappings.Single(m => m.TargetSettingName == target);
            recorder.StartRecording(row, 0);
            tick.Invoke(recorder, new object[] { null, EventArgs.Empty });
            foreach (var step in steps)
            {
                step();
                if (recorder.IsRecording) tick.Invoke(recorder, new object[] { null, EventArgs.Empty });
            }
            if (recorder.IsRecording) recorder.CancelRecording();
            return row;
        }

        /// <summary>A mouse's wheel turned one notch is recorded. A notch moves
        /// its axis less than Record asks of a stick, so only a fast turn was
        /// heard (2026-12-25). The button it lands on is pressed by a notch
        /// that way, and neither at rest nor by a notch the other
        /// way.</summary>
        [Theory]
        [InlineData(1, "Axis 2")]
        [InlineData(-1, "IHAxis 2")]
        public void OneNotchOfTheWheel_IsRecorded_AndPressesTheButton(int way, string expected)
        {
            const int Rest = SdlMouseWrapper.AxisCenter, Notch = 120 * 128;
            var mouse = Device(InputDeviceType.Mouse);
            Array.Fill(mouse.InputState.Axis, Rest);
            var row = RecordedRow("ButtonA", mouse, () => mouse.InputState.Axis[2] = Rest + way * Notch);
            Assert.Equal(expected, row.SourceDescriptor);

            var source = new MappingSource
            {
                Kind = "Direct", Descriptor = "Axis 2", Invert = row.IsInverted, HalfAxis = row.IsHalfAxis, DeadZone = row.MappingDeadZone,
            };
            bool Pressed(int notches)
            {
                mouse.InputState.Axis[2] = Rest + notches * Notch;
                return SourceCoercion.EvaluateForButtonTarget(mouse.InputState, source, 50);
            }
            Assert.Equal((true, false, false), (Pressed(way), Pressed(0), Pressed(-way)));
        }

        /// <summary>A few counts of a fine-scrolling wheel, as a press on the
        /// wheel makes them, are no turn.</summary>
        [Fact]
        public void ATouchOfTheWheel_IsNotRecorded()
        {
            var mouse = Device(InputDeviceType.Mouse);
            Array.Fill(mouse.InputState.Axis, SdlMouseWrapper.AxisCenter);
            Assert.Equal("Button 1", RecordRow("ButtonA", mouse,
                () => mouse.InputState.Axis[2] += 30 * 128, () => mouse.InputState.Buttons[1] = true));
        }

        private const int WheelRest = SdlMouseWrapper.AxisCenter, WheelNotch = 120 * 128;

        private static UserDevice Mouse()
        {
            var mouse = Device(InputDeviceType.Mouse);
            Array.Fill(mouse.InputState.Axis, WheelRest);
            Array.Fill(mouse.InputState.Povs, -1);
            return mouse;
        }

        /// <summary>A notch, which stands at the recorder's next look or, as
        /// one in four does, comes and goes between two looks.</summary>
        private static Action Notch(UserDevice mouse, int way, bool between) => () =>
        {
            mouse.InputState.Axis[2] = WheelRest + way * WheelNotch;
            if (!between) return;
            RecordedWheel.LookAll();
            mouse.InputState.Axis[2] = WheelRest;
        };

        /// <summary>A notch lasts 25 ms and Record looks every 33, so one in
        /// four goes by between two looks, and is recorded too. A wheel that
        /// lies still is not.</summary>
        [Theory]
        [InlineData(1, "Axis 2")]
        [InlineData(-1, "IHAxis 2")]
        public void ANotchBetweenTwoLooks_IsRecorded(int way, string expected)
        {
            var mouse = Mouse();
            Assert.Equal(expected, RecordRow("ButtonA", mouse, Notch(mouse, way, between: true)));
            Assert.Equal("", RecordRow("ButtonA", mouse, RecordedWheel.LookAll, RecordedWheel.LookAll) ?? "");
        }

        /// <summary>The watch of the wheels runs on its own while a recording
        /// runs, and keeps a notch that is over.</summary>
        [Fact]
        public void TheWheelsAreWatched_BetweenTheLooksOfARecording()
        {
            var mouse = Mouse();
            var rest = mouse.InputState.Clone();
            using var wheel = new RecordedWheel(new[] { mouse });
            Assert.Equal(0, wheel.Take(mouse.InstanceGuid, rest));
            mouse.InputState.Axis[2] = WheelRest - WheelNotch;
            int seen = 0;
            Assert.True(System.Threading.SpinWait.SpinUntil(
                () => (seen = wheel.Take(mouse.InstanceGuid, rest)) != 0, TimeSpan.FromSeconds(30)));
            Assert.Equal(-WheelNotch, seen);
        }

        /// <summary>One notch is enough for a formula's input and for the axis
        /// a macro's action reads.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(-1, false)]
        [InlineData(1, true)]
        [InlineData(-1, true)]
        public void ANotch_IsTakenByAFormula_AndByAnActionsAxis(int way, bool between)
        {
            var mouse = Mouse();
            var service = Service();
            void Look(string recorder) => typeof(InputService).GetMethod(recorder, Any).Invoke(service, null);
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice };
            service.StartExpressionVariableRecording(variable, 0);
            Look("UpdateExpressionVariableRecording");
            Notch(mouse, way, between)();
            Look("UpdateExpressionVariableRecording");
            Assert.Equal((mouse.InstanceGuid, MacroAxisTarget.LeftTrigger), (variable.DeviceGuid, variable.AxisTarget));

            mouse.InputState.Axis[2] = WheelRest;
            var action = new MacroAction();
            service.StartMacroActionAxisRecording(action, 0);
            Look("UpdateMacroActionAxisRecording");
            Notch(mouse, way, between)();
            Look("UpdateMacroActionAxisRecording");
            Assert.Equal((mouse.InstanceGuid, 2), (action.SourceDeviceGuid, action.SourceDeviceAxisIndex));
        }

        /// <summary>Record under When takes a notch, the way it was turned, and
        /// calls the wheel by its own name. The way of the pointer to Stop is
        /// no input.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(-1, false)]
        [InlineData(1, true)]
        [InlineData(-1, true)]
        public void ANotch_IsTakenByAMacrosTrigger(int way, bool between)
        {
            var mouse = Mouse();
            mouse.DeviceObjects = SdlMouseWrapper.MouseObjects();
            var entry = Assert.Single(RecordedTrigger(out string shown,
                () => mouse.InputState.Axis[0] = 65535, () => { }, () => { }, () => { }, () => mouse.InputState.Axis[0] = WheelRest,
                Notch(mouse, way, between), () => mouse.InputState.Axis[2] = WheelRest));
            Assert.StartsWith("Device [" + PadForge.Resources.Strings.Strings.Instance.Mapping_MouseScroll + " > ", shown);
            Assert.Equal((mouse.InstanceGuid, MacroAxisTarget.LeftTrigger), (entry.DeviceGuid, entry.AxisTarget));
            var active = typeof(InputManager).GetMethod("TriggerAxisEntryActive", BindingFlags.Static | BindingFlags.NonPublic);
            bool Acts(int notches)
            {
                mouse.InputState.Axis[2] = WheelRest + notches * WheelNotch;
                return (bool)active.Invoke(null, new object[] { mouse, entry });
            }
            Assert.Equal((true, false, false), (Acts(way), Acts(0), Acts(-way)));
        }

        /// <summary>A trigger's row reads the depth of an axis. The wheel rests
        /// in its middle, where the whole axis would hold the trigger half
        /// pulled, so the row takes the half the wheel was turned to.</summary>
        [Theory]
        [InlineData(1, "HAxis 2")]
        [InlineData(-1, "IHAxis 2")]
        public void ANotch_OnATriggersRow_LeavesTheTriggerAtRest(int way, string expected)
        {
            var mouse = Mouse();
            var row = RecordedRow("LeftTrigger", mouse, Notch(mouse, way, between: false));
            Assert.Equal((expected, 50), (row.SourceDescriptor, row.MappingDeadZone));
            var source = new MappingSource { Kind = "Direct", Descriptor = "Axis 2", Invert = row.IsInverted, HalfAxis = row.IsHalfAxis, DeadZone = row.MappingDeadZone };
            float Pull(int notches)
            {
                mouse.InputState.Axis[2] = WheelRest + notches * WheelNotch;
                return SourceCoercion.EvaluateForTriggerTarget(mouse.InputState, source);
            }
            Assert.InRange(Pull(way), 0.4f, 0.6f);
            Assert.Equal((0f, 0f), (Pull(0), Pull(-way)));
        }

        /// <summary>One notch on a control of the on-screen keyboard ends its
        /// recording, presses its key and lets it go.</summary>
        [Theory]
        [InlineData(1, "HAxis 2")]
        [InlineData(-1, "IHAxis 2")]
        public void ANotch_OnAKeyboardsRow_PressesAndLetsGo(int way, string expected)
        {
            var mouse = Mouse();
            var vm = new MainViewModel();
            vm.Pads[0].MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = mouse.InstanceGuid, Name = "Mouse", IsOnline = true });
            var recorder = new RecorderService(vm);
            var tick = typeof(RecorderService).GetMethod("PollTick", Any);
            var menu = new MenuEditorItem(PadForge.Engine.Menus.KeyboardMenuDefaults.Create(2, "Keyboard"));
            var control = menu.KeyboardControlRows.First(k => !k.RecordsAnAxis);
            recorder.StartRecordingPress(0, press => Assert.True(menu.TryApplyKeyboardPress(control, press)));
            foreach (var step in new Action[] { () => { }, Notch(mouse, way, between: false), () => mouse.InputState.Axis[2] = WheelRest })
            {
                step();
                tick.Invoke(recorder, new object[] { null, EventArgs.Empty });
            }
            bool records = recorder.IsRecording;
            if (records) recorder.CancelRecording();
            Assert.False(records);
            Assert.Equal(expected, control.Input.Descriptor);

            var sources = typeof(InputManager).GetNestedType("OskSources", BindingFlags.NonPublic);
            object Of(string name, params object[] args)
                => sources.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
            int point = control.Input.ThresholdPercent;
            bool Down(int notches, int percent)
            {
                mouse.InputState.Axis[2] = WheelRest + notches * WheelNotch;
                return SourceCoercion.EvaluateForButtonTarget(mouse.InputState, (MappingSource)Of("SourceOf", control.Input.Descriptor, percent), 50);
            }
            int release = (int)Of("ReleasePercent", point);
            Assert.Equal((true, false, false), (Down(way, point), Down(0, release), Down(-way, release)));
        }

        /// <summary>A thumb between two directions at the look that records is
        /// one of the two, which the row's list has and which is on
        /// there.</summary>
        [Theory]
        [InlineData(4500, "POV 0 Right")]
        [InlineData(13500, "POV 0 Down")]
        [InlineData(22500, "POV 0 Left")]
        [InlineData(31500, "POV 0 Up")]
        [InlineData(4400, "POV 0 Up")]
        [InlineData(35000, "POV 0 Up")]
        public void ADiagonalOfAHat_IsRecordedAsADirectionThatActs(int at, string expected)
        {
            var pad = Device(InputDeviceType.Joystick);
            string input = RecordRow("ButtonA", pad, () => pad.InputState.Povs[0] = at);
            Assert.Equal(expected, input);
            Assert.True(SourceCoercion.EvaluateForButtonTarget(pad.InputState, new MappingSource { Kind = "Direct", Descriptor = input, DeadZone = 50 }, 50));
        }

        /// <summary>A row recorded by an older version can hold a diagonal's
        /// own word. It is on within 22.5 degrees of its diagonal, as a row
        /// and as a key, and reading it allocates nothing.</summary>
        [Theory]
        [InlineData("UpRight", 4500)]
        [InlineData("DownRight", 13500)]
        [InlineData("DownLeft", 22500)]
        [InlineData("UpLeft", 31500)]
        public void ADiagonalsWord_IsOnAtItsDiagonal(string word, int at)
        {
            var state = new CustomInputState();
            string input = "POV 0 " + word;
            var row = new MappingSource { Kind = "Direct", Descriptor = input, DeadZone = 50 };
            (bool, bool) On(int angle)
            {
                state.Povs[0] = angle;
                return (SourceCoercion.EvaluateForButtonTarget(state, row, 50), SourceKindRuntime.ReadKey(state, input, "", row, "", -1));
            }
            foreach (int angle in new[] { at, at - 2250, at + 2250 }) Assert.Equal((angle, (true, true)), (angle, On(angle)));
            foreach (int angle in new[] { -1, at - 2251, at + 2251, (at + 18000) % 36000 }) Assert.Equal((angle, (false, false)), (angle, On(angle)));
            state.Povs[0] = at;
            long Allocated()
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 100; i++)
                {
                    SourceCoercion.PovMatches(at, word);
                    SourceKindRuntime.ReadKey(state, input, "", row, "", -1);
                }
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Allocated();
            Assert.Equal(0, Allocated());
        }

        private static InputService Service()
        {
            var vm = new MainViewModel();
            return new InputService(vm) { SettingsService = new SettingsService(vm) };
        }

        /// <summary>Records a macro's trigger: a tick at rest and one after
        /// each step.</summary>
        private static string RecordTrigger(params Action[] steps)
            => string.Join(" + ", RecordedTrigger(steps).Select(e =>
                e.SourceDescriptor ?? (e.RawButton >= 0 ? "Button " + e.RawButton : e.Pov ?? e.AxisTarget.ToString())));

        private static System.Collections.Generic.IReadOnlyList<MacroItem.TriggerInputEntry> RecordedTrigger(params Action[] steps)
            => RecordedTrigger(out _, steps);

        /// <summary>The trigger with the text the editor shows before
        /// Stop.</summary>
        private static System.Collections.Generic.IReadOnlyList<MacroItem.TriggerInputEntry> RecordedTrigger(out string shown, params Action[] steps)
        {
            var service = Service();
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, RuntimeHelpers.GetUninitializedObject(typeof(InputManager)));
            var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
            service.StartMacroTriggerRecording(macro, 0);
            var tick = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any);
            tick.Invoke(service, null);
            foreach (var step in steps)
            {
                step();
                tick.Invoke(service, null);
            }
            shown = macro.RecordingLiveText;
            service.StopMacroTriggerRecording();
            return macro.GetTriggerInputEntries().ToArray();
        }

        /// <summary>The buttons of a macro's trigger are let go one after
        /// another. The one let go first dropped out of the trigger, and a
        /// button held with an axis did too.</summary>
        [Fact]
        public void ATriggersButtons_LetGoUnevenly_AllStay()
        {
            var pad = Device(InputDeviceType.Gamepad);
            Array.Fill(pad.InputState.Povs, -1);
            pad.InputState.Axis[2] = 0;
            var state = pad.InputState;
            Assert.Equal("Button 6 + 0:9000", RecordTrigger(
                () => state.Buttons[6] = true, () => state.Povs[0] = 9000, () => state.Buttons[6] = false, () => state.Povs[0] = -1, () => { }));
            Assert.Equal("Button 6 + LeftTrigger", RecordTrigger(
                () => { state.Axis[2] = 65535; state.Buttons[6] = true; }, () => { }, () => { }, () => { },
                () => state.Buttons[6] = false, () => state.Axis[2] = 0));
        }

        /// <summary>The D-pad reads as the pad's input list names it while a
        /// trigger is recorded.</summary>
        [Fact]
        public void ATriggersDPad_ReadsAsTheInputListNamesIt()
        {
            var pad = Device(InputDeviceType.Gamepad);
            Array.Fill(pad.InputState.Povs, -1);
            pad.InputState.Axis[2] = 0;
            pad.CapPovCount = 1;
            string listed = PadForge.Common.MappingDisplayResolver.BuildInputChoices(pad).Single(c => c.Descriptor == "POV 0 Right").DisplayName;
            Assert.StartsWith(PadForge.Resources.Strings.Strings.Instance.DevObj_DPad + " ", listed);
            RecordedTrigger(out string shown, () => pad.InputState.Povs[0] = 9000);
            Assert.Equal("Device [" + listed + "]", shown);
        }

        /// <summary>A button past the device's raw count is recorded: a key of
        /// the Rock Band 3 keyboard at 113, a Wii Remote's own A beside an
        /// extension at 32. One the device does not list is not.</summary>
        [Theory]
        [InlineData(39, 113, 113)]
        [InlineData(26, 32, 32)]
        [InlineData(26, 32, 33)]
        public void AButtonPastTheRawCount_IsRecorded(int rawCount, int listed, int pressed)
        {
            var pad = Device(InputDeviceType.Gamepad);
            Array.Fill(pad.InputState.Povs, -1);
            pad.InputState.Axis[2] = 0;
            pad.RawButtonCount = rawCount;
            pad.CapButtonIndices = new[] { 0, 1, listed };
            Assert.Equal(listed == pressed ? "Button " + pressed : "",
                RecordTrigger(() => pad.InputState.Buttons[pressed] = true, () => pad.InputState.Buttons[pressed] = false));
        }

        /// <summary>A mouse assigned to the controller is recorded, and the
        /// click on Stop is not.</summary>
        [Fact]
        public void TheClickThatStopsATriggersRecording_IsNotRecorded()
        {
            var pad = Device(InputDeviceType.Gamepad);
            Array.Fill(pad.InputState.Povs, -1);
            pad.InputState.Axis[2] = 0;
            var mouse = Device(InputDeviceType.Mouse);
            Array.Fill(mouse.InputState.Povs, -1);
            var before = RecordedClick.IsOnAButtonOf;
            bool onStop = false;
            RecordedClick.IsOnAButtonOf = row => onStop && row is MacroItem { IsRecordingTrigger: true };
            try
            {
                Assert.Equal("Button 6", RecordTrigger(() => pad.InputState.Buttons[6] = true, () => pad.InputState.Buttons[6] = false,
                    () => { onStop = true; mouse.InputState.Buttons[0] = true; }));
                onStop = false;
                Assert.Equal("Button 0", RecordTrigger(() => mouse.InputState.Buttons[0] = true, () => mouse.InputState.Buttons[0] = false));
            }
            finally { RecordedClick.IsOnAButtonOf = before; }
        }

        /// <summary>The same for a trigger of the virtual controller's own
        /// buttons, named or numbered.</summary>
        [Fact]
        public void AVirtualControllersButtons_LetGoUnevenly_AllStay()
        {
            var im = new InputManager();
            (ushort Named, uint[] Numbered) Record(MacroButtonStyle style, params uint[] ticks)
            {
                var service = Service();
                typeof(InputService).GetField("_inputManager", Any).SetValue(service, im);
                var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.OutputController, ButtonStyle = style };
                service.StartMacroTriggerRecording(macro, 0);
                foreach (uint held in ticks)
                {
                    im.CombinedOutputStates[0].Buttons = (ushort)held;
                    im.CombinedRawHidStates[0].Buttons = new uint[] { held, 0, 0, held };
                    typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any).Invoke(service, null);
                }
                service.StopMacroTriggerRecording();
                return (macro.TriggerButtons, macro.TriggerCustomButtonWords);
            }
            Assert.Equal(0x0030, Record(MacroButtonStyle.Xbox360, 0x0010, 0x0030, 0x0020, 0).Named);
            Assert.Equal(new uint[] { 5, 0, 0, 5 }, Record(MacroButtonStyle.Numbered, 1, 5, 4, 0).Numbered);
            // The next press after the last button is up starts again.
            Assert.Equal(0x1000, Record(MacroButtonStyle.Xbox360, 0x0030, 0, 0x1000, 0).Named);
        }

        /// <summary>A MIDI device with one controller where it stands, and the
        /// steps that set it. A value near 64 that is not 64 pulses, as
        /// MidiInputDevice.SetCc makes it.</summary>
        private static (UserDevice Device, Func<int, Action> Turn) Knob(int cc, int at)
        {
            var device = Device(InputDeviceType.Midi);
            var midi = device.InputState.Midi = new MidiInputState();
            midi.Cc[cc] = (byte)at;
            return (device, value => () =>
            {
                midi.Cc[cc] = (byte)value;
                midi.CcUp[cc] = value > 64 && value <= 80;
                midi.CcDown[cc] = value < 64 && value >= 48;
            });
        }

        /// <summary>The knob's last pulse ends, and it stands for the ticks
        /// that tell a stop from a turn.</summary>
        private static Action[] Stop(UserDevice device, int cc)
            => Enumerable.Repeat<Action>(() =>
            {
                device.InputState.Midi.CcUp[cc] = false;
                device.InputState.Midi.CcDown[cc] = false;
            }, 10).ToArray();

        /// <summary>A knob with ends that stands near its middle was recorded
        /// as an endless one, by the first value it sent. It is itself now,
        /// also where it stops before it has left the middle.</summary>
        [Theory]
        [InlineData(64)]
        [InlineData(66)]
        [InlineData(0)]
        public void AMidiKnobNearItsMiddle_IsRecordedAsItself(int before)
        {
            var (device, turn) = Knob(7, before);
            Assert.Equal("Midi CC 7", RecordRow("LeftTrigger", device, turn(67), turn(70), turn(73), turn(77), turn(80), turn(84)));
            (device, turn) = Knob(7, before);
            Assert.Equal("Midi CC 7", RecordRow("LeftTrigger", device,
                new[] { turn(67), turn(70), turn(73), turn(78) }.Concat(Stop(device, 7)).ToArray()));
        }

        /// <summary>An endless knob is recorded by its step: at once where it
        /// repeats the value it stood at, and as it stops where the value
        /// changed.</summary>
        [Theory]
        [InlineData(0, 65, "Midi CC 7 Up")]
        [InlineData(0, 62, "Midi CC 7 Down")]
        [InlineData(65, 63, "Midi CC 7 Down")]
        public void AnEndlessMidiKnob_IsRecordedByItsStep(int before, int step, string expected)
        {
            var (device, turn) = Knob(7, before);
            Assert.Equal(expected, RecordRow("LeftTrigger", device, new[] { turn(step) }.Concat(Stop(device, 7)).ToArray()));
            (device, turn) = Knob(7, step);
            Assert.Equal(expected, RecordRow("LeftTrigger", device, turn(step)));
        }

        /// <summary>Record under When heard nothing from a MIDI device. It
        /// takes keys held together, a pedal and an endless knob's
        /// step.</summary>
        [Fact]
        public void AMacrosTrigger_IsRecordedFromAMidiDevice()
        {
            var (device, turn) = Knob(7, 0);
            var midi = device.InputState.Midi;
            Assert.Equal("Midi Note 60 + Midi Note 64", RecordTrigger(
                () => midi.Notes[60] = true, () => midi.Notes[64] = true, () => midi.Notes[60] = false, () => midi.Notes[64] = false, () => { }));
            Assert.Equal("Midi Note 60 + Midi CC 64", RecordTrigger(
                () => { midi.Notes[60] = true; midi.Cc[64] = 127; }, () => midi.Notes[60] = false, () => midi.Cc[64] = 0));
            Assert.Equal("Midi CC 7 Up", RecordTrigger(new[] { turn(65) }.Concat(Stop(device, 7)).Append(turn(63)).ToArray()));
        }

        /// <summary>A registered tag, phrase or chat command holds its own
        /// button and the row's "any" button together. Record takes the one
        /// that was meant.</summary>
        [Theory]
        [InlineData(InputDeviceType.Nfc)]
        [InlineData(InputDeviceType.Microphone)]
        [InlineData(InputDeviceType.TwitchChat)]
        public void ANamedButton_IsRecorded_AndNotTheAnyButtonBesideIt(int type)
        {
            var device = Device(type);
            void Tap() => device.InputState.Buttons[0] = device.InputState.Buttons[3] = true;
            void Lift() => device.InputState.Buttons[0] = device.InputState.Buttons[3] = false;
            Assert.Equal("Button 3", RecordRow("ButtonA", device, Tap));
            Lift();
            Assert.Equal("Button 3", RecordTrigger(Tap));

            Lift();
            var service = Service();
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice };
            service.StartExpressionVariableRecording(variable, 0);
            Tap();
            typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any).Invoke(service, null);
            Assert.Equal(3, variable.RawButton);

            // A tag nobody registered holds the "any" button alone.
            Lift();
            Assert.Equal("Button 0", RecordRow("ButtonA", device, () => device.InputState.Buttons[0] = true));

            Lift();
            Assert.Equal("Button 3", RecordedClickTests.Pick(null, Tap));
            Lift();
            Assert.Equal("Button 0", RecordedClickTests.Pick(null, () => device.InputState.Buttons[0] = true));
        }

        /// <summary>A phrase said into a pad's own microphone holds "any" at
        /// the start of the phrases' range. The pad's other buttons stand each
        /// for itself.</summary>
        [Fact]
        public void APhraseOnAPad_IsPickedForAPlugin_AndNotTheAnyButtonBesideIt()
        {
            var pad = Device(InputDeviceType.Gamepad);
            (pad.VendorId, pad.ProdId) = (0x054C, 0x0CE6);
            Assert.True(pad.HasVoicePhrases);
            var buttons = pad.InputState.Buttons;
            int any = SourceCoercion.VoicePhraseButtonBase;
            Assert.Equal("Button " + (any + 3), RecordedClickTests.Pick(null, () => buttons[any] = buttons[any + 3] = true));
            Array.Clear(buttons);
            Assert.Equal("Button 0", RecordedClickTests.Pick(null, () => buttons[0] = buttons[2] = true));
        }

        /// <summary>One notch of the wheel is enough for a plugin's
        /// input.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(-1, false)]
        [InlineData(1, true)]
        [InlineData(-1, true)]
        public void ANotch_IsPickedForAPlugin(int way, bool between)
        {
            var mouse = Mouse();
            Assert.Equal("Axis 2", RecordedClickTests.Pick(null, Notch(mouse, way, between)));
        }

        /// <summary>The modifier of Invert on Hold is read as a button's row
        /// is, and its list offers a trigger and a stick. Record beside it
        /// takes both, and the wheel, as the half that was pushed, which is off
        /// at rest and on the other side.</summary>
        [Theory]
        [InlineData(InputDeviceType.Gamepad, 2, 0, 65535, "Axis 2")]
        [InlineData(InputDeviceType.Gamepad, 3, 32768, 65535, "HAxis 3")]
        [InlineData(InputDeviceType.Gamepad, 3, 32768, 0, "IHAxis 3")]
        [InlineData(InputDeviceType.Mouse, 2, WheelRest, WheelRest + WheelNotch, "HAxis 2")]
        [InlineData(InputDeviceType.Mouse, 2, WheelRest, WheelRest - WheelNotch, "IHAxis 2")]
        public void AnAxis_IsRecordedAsTheModifier_AndHoldsIt(int type, int axis, int rest, int pushed, string expected)
        {
            var device = Device(type);
            var state = device.InputState;
            Array.Fill(state.Povs, -1);
            if (type == InputDeviceType.Mouse) Array.Fill(state.Axis, WheelRest);
            else state.Axis[2] = state.Axis[5] = 0;
            var vm = new MainViewModel();
            vm.Pads[0].MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid, Name = "Device", IsOnline = true });
            var recorder = new RecorderService(vm);
            var keys = new MappingSourceItem { Kind = "InvertOnHold" };
            recorder.StartRecordingExtraSourceParam(vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "ButtonA"), keys, 0, RecorderService.ParamTarget.Modifier);
            for (int look = 0; look < 6 && recorder.IsRecording; look++)
            {
                typeof(RecorderService).GetMethod("PollTick", Any).Invoke(recorder, new object[] { null, EventArgs.Empty });
                state.Axis[axis] = pushed;
            }
            if (recorder.IsRecording) recorder.CancelRecording();
            Assert.Equal(expected, keys.ParamModifier);

            var read = typeof(InputManager).GetMethod("SourceKindRuntimeReadButtonLikeBool", BindingFlags.Static | BindingFlags.NonPublic);
            bool Held(int at, string input = null)
            {
                state.Axis[axis] = at;
                return (bool)read.Invoke(null, new object[] { state, input ?? keys.ParamModifier, device.InstanceGuidString, 0 });
            }
            Assert.Equal((true, false, false), (Held(pushed), Held(rest), Held(Math.Clamp(2 * rest - pushed, 0, 65535))));
            // One picked from the list has no half, and reads as it did.
            Assert.Equal((true, false), (Held(65535, "Axis " + axis), Held(0, "Axis " + axis)));
        }

        /// <summary>What is held already as Record is clicked, such as a
        /// throttle's switch that is on, is no input of a formula. It takes what
        /// is pressed after, and a held one once it was let go.</summary>
        [Fact]
        public void AFormula_TakesWhatIsPressed_AndNotWhatIsHeld()
        {
            var stick = Device(InputDeviceType.Joystick);
            var state = stick.InputState;
            Array.Fill(state.Povs, -1);
            (int, string) Record(params Action[] steps)
            {
                var service = Service();
                var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice };
                void Look() => typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any).Invoke(service, null);
                service.StartExpressionVariableRecording(variable, 0);
                Look();
                foreach (var step in steps) { step(); Look(); }
                return (variable.RawButton, variable.Pov);
            }
            state.Buttons[20] = true;
            state.Povs[0] = 9000;
            Assert.Equal((5, null), Record(() => { }, () => state.Buttons[5] = true));
            state.Buttons[5] = false;
            Assert.Equal((20, null), Record(() => state.Buttons[20] = false, () => state.Buttons[20] = true));
            Assert.Equal((-1, "0:9000"), Record(() => state.Povs[0] = -1, () => state.Povs[0] = 9000));
        }

        /// <summary>A thumb crosses a diagonal on its way to a direction. What
        /// it holds longest is the trigger's.</summary>
        [Fact]
        public void ADirectionReachedOverADiagonal_IsTheDirection()
        {
            var pad = Device(InputDeviceType.Gamepad);
            var state = pad.InputState;
            Array.Fill(state.Povs, -1);
            void At(int angle) => state.Povs[0] = angle;
            Assert.Equal("0:0", RecordTrigger(() => At(4500), () => At(0), () => { }, () => { }, () => { }, () => { }, () => At(-1), () => { }));
            Assert.Equal("Button 6 + 0:0", RecordTrigger(() => { At(4500); state.Buttons[6] = true; }, () => At(0),
                () => { }, () => { }, () => { }, () => { }, () => At(-1), () => state.Buttons[6] = false, () => { }));
            // Entered and left through its halves, a diagonal is meant.
            Assert.Equal("0:4500", RecordTrigger(() => At(0), () => At(4500), () => { }, () => { }, () => { }, () => At(9000), () => At(-1), () => { }));
        }
    }
}
