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

        private static InputService Service()
        {
            var vm = new MainViewModel();
            return new InputService(vm) { SettingsService = new SettingsService(vm) };
        }

        /// <summary>Records a macro's trigger: a tick at rest and one after
        /// each step.</summary>
        private static string RecordTrigger(params Action[] steps)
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
            service.StopMacroTriggerRecording();
            return string.Join(" + ", macro.GetTriggerInputEntries().Select(e =>
                e.SourceDescriptor ?? (e.RawButton >= 0 ? "Button " + e.RawButton : e.Pov ?? e.AxisTarget.ToString())));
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
        }
    }
}
