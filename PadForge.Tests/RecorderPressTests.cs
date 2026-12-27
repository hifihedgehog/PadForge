using System;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Recording a keyboard control or Opens With (#566): one input pressed
    /// and let go, or one held and a second pressed. A gamepad records by
    /// position under the device-free "Gamepad ..." names, any other device
    /// keeps its device, and an axis records the half it was pushed toward.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RecorderPressTests
    {
        private sealed class Session : IDisposable
        {
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly MethodInfo _tick = typeof(RecorderService).GetMethod("PollTick", BindingFlags.Instance | BindingFlags.NonPublic);
            public MainViewModel ViewModel { get; } = new();
            public RecorderService Recorder { get; }
            public UserDevice Device { get; }
            public RecorderService.RecordedPress? Result { get; private set; }

            public Session(int capType = InputDeviceType.Gamepad)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                var state = new CustomInputState();
                Array.Fill(state.Axis, 32768);
                state.Axis[2] = state.Axis[5] = 0;
                Device = new UserDevice
                {
                    InstanceGuid = Guid.NewGuid(), ProductName = "Pad", IsOnline = true,
                    CapType = capType, InputState = state,
                };
                lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(Device);
                ViewModel.Pads[0].MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = Device.InstanceGuid, Name = "Pad", IsOnline = true });
                Recorder = new RecorderService(ViewModel);
                Recorder.StartRecordingPress(0, p => Result = p);
                Assert.True(Recorder.IsRecording);
            }

            public CustomInputState State => Device.InputState;

            public void Tick(int times = 1)
            {
                for (int i = 0; i < times; i++) _tick.Invoke(Recorder, new object[] { null, EventArgs.Empty });
            }

            public void Dispose()
            {
                if (Recorder.IsRecording) Recorder.CancelRecording();
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
            }
        }

        [Fact]
        public void AGamepadButton_RecordsByPosition_OnceLetGo()
        {
            using var s = new Session();
            s.State.Buttons[2] = true;
            s.Tick();
            // It waits: a second input would make a combination.
            Assert.Null(s.Result);
            Assert.True(s.Recorder.IsRecording);
            s.State.Buttons[2] = false;
            s.Tick();
            Assert.Equal(new RecorderService.RecordedPress("Gamepad ButtonX", "", "", ""), s.Result);
            Assert.False(s.Recorder.IsRecording);
        }

        [Fact]
        public void ASecondInputPressedWhileTheFirstIsHeld_MakesACombination()
        {
            using var s = new Session();
            s.State.Buttons[4] = true;
            s.Tick();
            Assert.Null(s.Result);
            s.State.Buttons[0] = true;
            s.Tick();
            Assert.Equal(new RecorderService.RecordedPress("Gamepad LeftShoulder", "", "Gamepad ButtonA", ""), s.Result);
        }

        [Fact]
        public void AnotherDevicesInput_KeepsItsDevice()
        {
            using var s = new Session(InputDeviceType.Joystick);
            s.State.Buttons[3] = true;
            s.Tick();
            s.State.Buttons[3] = false;
            s.Tick();
            Assert.Equal(new RecorderService.RecordedPress("Button 3", s.Device.InstanceGuid.ToString().ToLowerInvariant(), "", ""), s.Result);
        }

        [Fact]
        public void AStickPushed_RecordsTheHalfItWasPushedToward()
        {
            using var s = new Session();
            s.State.Axis[0] = 0;
            s.Tick(6);
            Assert.Null(s.Result);
            s.State.Axis[0] = 32768;
            s.Tick();
            Assert.Equal(new RecorderService.RecordedPress("IHGamepad LeftStickX", "", "", ""), s.Result);
        }

        [Fact]
        public void ATriggerPulled_RecordsTheWholeTrigger()
        {
            using var s = new Session();
            s.State.Axis[5] = 65535;
            s.Tick(6);
            s.State.Axis[5] = 0;
            s.Tick();
            Assert.Equal(new RecorderService.RecordedPress("Gamepad RightTrigger", "", "", ""), s.Result);
        }

        /// <summary>Another recording that starts drops this one's callback
        /// unanswered, so the recorder says so: a keyboard row (and every
        /// other record button that waits on a callback) leaves its
        /// Recording state on the event.</summary>
        [Fact]
        public void AnotherRecordingStarting_RaisesCanceledForTheDroppedOne()
        {
            using var s = new Session();
            var ev = typeof(RecorderService).GetEvent("RecordingCanceled");
            Assert.NotNull(ev);
            int canceled = 0;
            ev.AddEventHandler(s.Recorder, new EventHandler((_, _) => canceled++));
            s.Recorder.StartRecordingFreeform(0, (_, _) => { });
            Assert.Equal(1, canceled);
            Assert.Null(s.Result);
            // Nothing to drop, nothing raised.
            s.Recorder.CancelRecording();
            Assert.Equal(2, canceled);
            s.Recorder.CancelRecording();
            Assert.Equal(2, canceled);
        }

        /// <summary>The menu editor's opener Record button, wired as MainWindow
        /// wires it: another recording that starts leaves its Recording state,
        /// and starting it while another button records leaves it armed.</summary>
        [Fact]
        public void TheOpenersRecordButton_LeavesRecording_WhenAnotherRecordingStarts_AndStartingItStaysArmed()
        {
            using var s = new Session();
            s.Recorder.RecordingCanceled += (_, _) => s.ViewModel.ClearRecordButtons();
            var menu = new MenuEditorItem(new PadForge.Engine.Menus.MenuDefinitionEntry { MenuId = 1 });
            s.ViewModel.Pads[0].Menus.Add(menu);

            // Started while a keyboard row's press recording runs: the start
            // cancels that one, and the opener stays armed.
            Assert.True(menu.BeginRecordAfterStart(MenuEditorItem.MenuRecordTarget.Host, () =>
            {
                s.Recorder.StartRecordingFreeform(0, (_, _) => { });
                return s.Recorder.IsRecording;
            }));
            Assert.True(menu.HostRecording);

            // Another record button starts: the opener's callback is dropped,
            // and its button leaves Recording.
            s.Recorder.StartRecordingPress(0, _ => { });
            Assert.False(menu.HostRecording);
        }
    }

    /// <summary>
    /// A click on a cell of the mappings list records from the cell's
    /// device alone, so the input lands under the column that was clicked
    /// (RecorderService.ListenOnly). An input on another device of the
    /// controller is not taken. The recording that starts takes the
    /// device, and the next one listens to every device again.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RecorderListenOnlyTests
    {
        private static readonly MethodInfo PollTick = typeof(RecorderService)
            .GetMethod("PollTick", BindingFlags.Instance | BindingFlags.NonPublic);

        private static UserDevice Device(string name)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            return new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = name, IsOnline = true,
                CapType = InputDeviceType.Joystick, InputState = state,
            };
        }

        [Fact]
        public void ARecordingFromACellListensToItsDeviceAlone()
        {
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            RecorderService recorder = null;
            try
            {
                UserDevice first = Device("First"), second = Device("Second");
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    SettingsManager.UserDevices.Items.Add(first);
                    SettingsManager.UserDevices.Items.Add(second);
                }
                var vm = new MainViewModel();
                var pad = vm.Pads[0];
                pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = first.InstanceGuid, Name = "First", IsOnline = true });
                pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = second.InstanceGuid, Name = "Second", IsOnline = true });
                recorder = new RecorderService(vm);
                var row = System.Linq.Enumerable.Single(pad.Mappings, m => m.TargetSettingName == "ButtonA");
                void Tick() => PollTick.Invoke(recorder, new object[] { null, EventArgs.Empty });
                static Guid On(MappingSourceItem source) => Guid.TryParse(source.DeviceGuid, out Guid id) ? id : Guid.Empty;

                // From the second device's cell.
                var source = new MappingSourceItem { Kind = "Direct" };
                recorder.ListenOnly = second.InstanceGuid;
                recorder.StartRecordingExtraSource(row, source, 0);
                Assert.True(recorder.IsRecording);
                // The recording took the device, and the next one is told none.
                Assert.Equal(Guid.Empty, recorder.ListenOnly);
                // An input on the first device is not taken.
                first.InputState.Buttons[3] = true;
                Tick();
                Assert.True(recorder.IsRecording);
                Assert.Equal(string.Empty, source.Descriptor ?? string.Empty);
                // One on the second lands, with its device.
                second.InputState.Buttons[5] = true;
                Tick();
                Assert.False(recorder.IsRecording);
                Assert.Equal(("Button 5", second.InstanceGuid), (source.Descriptor, On(source)));

                // The next recording listens to every device again.
                first.InputState.Buttons[3] = false;
                second.InputState.Buttons[5] = false;
                var next = new MappingSourceItem { Kind = "Direct" };
                recorder.StartRecordingExtraSource(row, next, 0);
                Assert.True(recorder.IsRecording);
                first.InputState.Buttons[3] = true;
                Tick();
                Assert.False(recorder.IsRecording);
                Assert.Equal(("Button 3", first.InstanceGuid), (next.Descriptor, On(next)));

                // A device the controller does not have: there is nothing
                // to listen to, the recording does not start, and the next
                // one is told none.
                recorder.ListenOnly = Guid.NewGuid();
                recorder.StartRecordingExtraSource(row, new MappingSourceItem { Kind = "Direct" }, 0);
                Assert.False(recorder.IsRecording);
                Assert.Equal(Guid.Empty, recorder.ListenOnly);
            }
            finally
            {
                if (recorder != null && recorder.IsRecording) recorder.CancelRecording();
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
            }
        }

        /// <summary>
        /// The recording a completed one starts at once, the other half of
        /// an axis or the Down key after the Up key, listens to the device
        /// the first one listened to. A cell click names one device, and the
        /// second input of the pair lands under the same column.
        /// </summary>
        [Fact]
        public void TheSecondHalfOfAPairListensToTheDeviceOfTheFirst()
        {
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            RecorderService recorder = null;
            try
            {
                UserDevice first = Device("First"), second = Device("Second");
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    SettingsManager.UserDevices.Items.Add(first);
                    SettingsManager.UserDevices.Items.Add(second);
                }
                var vm = new MainViewModel();
                var pad = vm.Pads[0];
                pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = first.InstanceGuid, Name = "First", IsOnline = true });
                pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = second.InstanceGuid, Name = "Second", IsOnline = true });
                recorder = new RecorderService(vm);
                void Tick() => PollTick.Invoke(recorder, new object[] { null, EventArgs.Empty });
                void Release()
                {
                    Array.Clear(first.InputState.Buttons);
                    Array.Clear(second.InputState.Buttons);
                }

                // The positive half of a stick axis from the second device's
                // cell, then its negative half started from the completion,
                // as the window starts it.
                var axisRow = System.Linq.Enumerable.First(pad.Mappings, m => m.HasNegDirection);
                int completions = 0;
                void StartNegativeHalf(object s, RecordingResult r)
                {
                    if (++completions == 1)
                        recorder.StartFollowUpRecording(axisRow, 0, negRecording: true);
                }
                recorder.RecordingCompleted += StartNegativeHalf;
                recorder.ListenOnly = second.InstanceGuid;
                recorder.StartRecording(axisRow, 0);
                second.InputState.Buttons[5] = true;
                Tick();
                Assert.Equal(1, completions);
                Assert.True(recorder.IsRecording);
                Release();
                Tick();
                // An input on the first device is not taken.
                first.InputState.Buttons[3] = true;
                Tick();
                Assert.True(recorder.IsRecording);
                Assert.Equal(1, completions);
                // One on the second lands.
                second.InputState.Buttons[6] = true;
                Tick();
                Assert.False(recorder.IsRecording);
                Assert.Equal(2, completions);
                recorder.RecordingCompleted -= StartNegativeHalf;
                Release();

                // The Up key of a key source from the second device's cell,
                // then its Down key started from the completion.
                var keyRow = System.Linq.Enumerable.Single(pad.Mappings, m => m.TargetSettingName == "ButtonA");
                var keys = new MappingSourceItem { Kind = "Incremental" };
                completions = 0;
                void StartDownKey(object s, RecordingResult r)
                {
                    if (++completions == 1)
                        recorder.StartRecordingExtraSourceParam(keyRow, keys, 0, RecorderService.ParamTarget.Down, followUp: true);
                }
                recorder.RecordingCompleted += StartDownKey;
                recorder.ListenOnly = second.InstanceGuid;
                recorder.StartRecordingExtraSourceParam(keyRow, keys, 0, RecorderService.ParamTarget.Up);
                second.InputState.Buttons[5] = true;
                Tick();
                Assert.Equal("Button 5", keys.ParamUp);
                Assert.True(recorder.IsRecording);
                first.InputState.Buttons[3] = true;
                Tick();
                Assert.True(recorder.IsRecording);
                Assert.Equal(string.Empty, keys.ParamDown ?? string.Empty);
                second.InputState.Buttons[6] = true;
                Tick();
                Assert.False(recorder.IsRecording);
                Assert.Equal("Button 6", keys.ParamDown);
                recorder.RecordingCompleted -= StartDownKey;
            }
            finally
            {
                if (recorder != null && recorder.IsRecording) recorder.CancelRecording();
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
            }
        }
    }

    /// <summary>
    /// An added line that holds a button on a row with two directions keeps
    /// its own direction when another button is recorded on it. + Opposite
    /// Direction adds the line that pushes the other way, and Record on that
    /// line made both buttons push the same way (2026-12-25).
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecorderLineDirectionTests : IDisposable
    {
        private static readonly MethodInfo PollTick = typeof(RecorderService)
            .GetMethod("PollTick", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly UserDevice _pad, _keys;
        private readonly PadViewModel _slot;
        private readonly RecorderService _recorder;

        public RecorderLineDirectionTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            _pad = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Pad", IsOnline = true,
                CapType = InputDeviceType.Gamepad, HasTouchpad = true, InputState = AtRest(),
            };
            _keys = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Keys", IsOnline = true,
                CapType = InputDeviceType.Keyboard, InputState = AtRest(),
            };
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                SettingsManager.UserDevices.Items.Add(_pad);
                SettingsManager.UserDevices.Items.Add(_keys);
            }
            var vm = new MainViewModel();
            _slot = vm.Pads[0];
            _slot.OutputType = VirtualControllerType.PlayStation;
            _slot.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _pad.InstanceGuid, Name = "Pad", IsOnline = true });
            _slot.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _keys.InstanceGuid, Name = "Keys", IsOnline = true });
            _recorder = new RecorderService(vm);
        }

        public void Dispose()
        {
            if (_recorder.IsRecording) _recorder.CancelRecording();
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        private static CustomInputState AtRest()
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            return state;
        }

        private MappingItem Row(string target)
            => System.Linq.Enumerable.Single(_slot.Mappings, m => m.TargetSettingName == target);

        /// <summary>Record on a line, as the window starts it: a stick's Y
        /// records up first.</summary>
        private void Record(MappingItem row, MappingSourceItem line, string input)
        {
            var state = _pad.InputState = AtRest();
            _recorder.StartRecordingExtraSource(row, line, 0, negRecording: row.TargetSettingName.Contains("AxisY"));
            if (input == "POV 0 Left") state.Povs[0] = 27000;
            else if (input == "Touchpad 0 Click") state.Buttons[16] = true;
            else if (input == "Axis 0") state.Axis[0] = 65535;
            else state.Buttons[int.Parse(input.Substring("Button ".Length))] = true;
            for (int i = 0; i < 5 && _recorder.IsRecording; i++) PollTick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
            Assert.False(_recorder.IsRecording);
            Assert.Equal(input, line.Descriptor);
        }

        [Theory]
        [InlineData("LeftThumbAxisX", "Button 3")]
        [InlineData("LeftThumbAxisX", "POV 0 Left")]
        [InlineData("LeftThumbAxisX", "Touchpad 0 Click")]
        [InlineData("RightThumbAxisX", "Button 3")]
        [InlineData("MotionYaw", "Button 3")]
        public void TheOppositeLine_PushesTheOtherWay_WithTheButtonRecordedOnIt(string target, string input)
        {
            var row = Row(target);
            row.LoadDescriptor("Button 0");
            row.PrimarySourceDeviceGuid = _pad.InstanceGuidString;
            Assert.True(row.ShouldShowEmptyDirectionHint);
            row.AddOppositeDirectionCommand.Execute(null);
            var line = Assert.Single(row.ExtraSources);

            Record(row, line, input);
            Assert.Equal((MappingSourceItem.DirectionPositive, MappingSourceItem.DirectionNegative), (row.LineDirection, line.LineDirection));
            // Recorded once more, it is still the opposite line.
            Record(row, line, "Button 5");
            Assert.Equal(MappingSourceItem.DirectionNegative, line.LineDirection);
        }

        [Fact]
        public void ALineSetToPushDown_GoesOnPushingDown()
        {
            var row = Row("LeftThumbAxisY");
            var down = new MappingSourceItem { Kind = "Direct", Descriptor = "Button 1" };
            row.ExtraSources.Add(down);
            Record(row, down, "Button 3");
            Assert.False(down.Invert);
        }

        /// <summary>A new line has no direction yet: a button on it pushes
        /// right, or up. A stick has both, so the way it was moved decides on
        /// every line.</summary>
        [Fact]
        public void ANewLine_AndAStick_RecordAsTheyDid()
        {
            MappingItem x = Row("LeftThumbAxisX"), y = Row("LeftThumbAxisY");
            MappingSourceItem right = new(), up = new(), stick = new() { Descriptor = "Button 1", Invert = true };
            x.ExtraSources.Add(right);
            y.ExtraSources.Add(up);
            x.ExtraSources.Add(stick);
            Record(x, right, "Button 3");
            Record(y, up, "Button 3");
            Record(x, stick, "Axis 0");
            Assert.Equal((false, true, false), (right.Invert, up.Invert, stick.Invert));
        }

        // ── A pair recorded over a pair ──

        /// <summary>Records the row's own source, and the other way after
        /// it, as the window's Record does: a row that points down records
        /// up first, any other its positive way. The press for the other way
        /// becomes an added source. An axis ends the recording, and so does
        /// a second press that never comes (null). An axis moves the way that
        /// is asked for, left and up for the other one.</summary>
        private void RecordRow(MappingItem row, string first, string second, UserDevice secondDevice = null)
        {
            bool upFirst = row.TargetSettingName.Contains("AxisY");
            RecordingResult done = null;
            void Done(object s, RecordingResult r) => done = r;
            void Take(UserDevice device, string input, bool otherWay)
            {
                foreach (var d in new[] { _pad, _keys }) d.InputState = AtRest();
                Poll();
                done = null;
                if (input.StartsWith("Axis ", StringComparison.Ordinal)) device.InputState.Axis[int.Parse(input.Substring(5))] = otherWay ? 0 : 65535;
                else device.InputState.Buttons[int.Parse(input.Substring("Button ".Length))] = true;
                for (int i = 0; i < 5 && done == null; i++) Poll();
                Assert.NotNull(done);
            }
            void Poll() => PollTick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
            void Promote(string saved)
            {
                row.NegSourceDescriptor = done.Descriptor;
                row.SourceDescriptor = saved;
                row.SyncSelectedInputFromDescriptor();
                row.PromoteNegDescriptorToExtraSource();
            }

            _recorder.RecordingCompleted += Done;
            try
            {
                _recorder.StartRecording(row, 0, negRecording: upFirst);
                Take(_pad, first, upFirst);
                if (done.Type == MapType.Axis) return;
                if (upFirst) Promote(string.Empty);
                string saved = row.SourceDescriptor, guid = row.PrimarySourceDeviceGuid, label = row.PrimarySourceDeviceLabel;
                _recorder.StartFollowUpRecording(row, 0, negRecording: !upFirst);
                if (second == null)
                {
                    _recorder.CancelRecording();
                    return;
                }
                Take(secondDevice ?? _pad, second, !upFirst);
                if (upFirst || done.Type == MapType.Axis) return;
                Promote(saved);
                row.PrimarySourceDeviceGuid = guid;
                row.PrimarySourceDeviceLabel = label;
            }
            finally { _recorder.RecordingCompleted -= Done; }
        }

        /// <summary>A row with a pair on it: the first source, and the added
        /// one that pushes the other way.</summary>
        private MappingItem Paired(string target, string first, string other, bool firstInverted = false, UserDevice otherDevice = null)
        {
            var row = Row(target);
            row.LoadDescriptor((firstInverted ? "I" : "") + first);
            row.PrimarySourceDeviceGuid = _pad.InstanceGuidString;
            Add(row, other, !firstInverted, device: otherDevice);
            return row;
        }

        private MappingSourceItem Add(MappingItem row, string input, bool invert, string kind = "Direct", UserDevice device = null)
        {
            var line = new MappingSourceItem { Kind = kind, DeviceGuid = (device ?? _pad).InstanceGuidString, Descriptor = input, Invert = invert };
            row.ExtraSources.Add(line);
            return line;
        }

        private static (string First, bool Inverted, string Added) Sources(MappingItem row)
            => (row.SourceDescriptor, row.IsInverted,
                string.Join(", ", System.Linq.Enumerable.Select(row.ExtraSources, e => (e.Invert ? "-" : "+") + e.Descriptor)));

        /// <summary>A pair recorded over a pair takes its place. The old key
        /// for the other way stayed in the row and went on pushing.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 68", false, "-Button 65")]
        [InlineData("LeftThumbAxisY", "Button 65", false, "-Button 68")]
        [InlineData("MotionYaw", "Button 68", false, "-Button 65")]
        public void APairRecordedOverAPair_TakesItsPlace(string target, string first, bool inverted, string added)
        {
            var row = Paired(target, "Button 39", "Button 37");
            RecordRow(row, "Button 68", "Button 65");
            Assert.Equal((first, inverted, added), Sources(row));
            // Once more, and it is still one pair.
            RecordRow(row, "Button 70", "Button 71");
            Assert.Single(row.ExtraSources);
        }

        /// <summary>The same two keys the other way round are one pair
        /// too.</summary>
        [Fact]
        public void APairRecordedTheOtherWayRound_IsTheSameTwoKeys()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            RecordRow(row, "Button 37", "Button 39");
            Assert.Equal(("Button 37", false, "-Button 39"), Sources(row));
            RecordRow(row, "Button 37", "Button 39");
            Assert.Equal(("Button 37", false, "-Button 39"), Sources(row));
        }

        /// <summary>A whole axis covers both ways, so the old pair's other
        /// key goes with the first one.</summary>
        [Fact]
        public void AnAxisRecordedOverAPair_TakesBothItsPlaces()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            RecordRow(row, "Axis 0", null);
            Assert.Equal(("Axis 0", false, ""), Sources(row));
        }

        /// <summary>A MIDI control or a pitch bend covers both ways too and
        /// takes both places of a pair. A note or a step of an encoder is a
        /// press and leaves the other key to the second press.</summary>
        [Theory]
        [InlineData("Midi CC 7", "")]
        [InlineData("Midi Pitch Bend", "")]
        [InlineData("Midi Note 60", "-Button 37")]
        [InlineData("Midi CC 7 Up", "-Button 37")]
        public void AMidiInputRecordedOverAPair_TakesBothPlacesOnlyAsAnAxis(string input, string added)
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            _recorder.StartRecording(row, 0);
            typeof(RecorderService).GetMethod("CompleteRecordingWithDescriptor", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_recorder, new object[] { input, _keys.InstanceGuid });
            Assert.Equal((input, false, added), Sources(row));
        }

        /// <summary>A key and then a whole axis end as the axis alone, on a
        /// row that records up first as on any other: the axis covers the way
        /// the key was for.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Axis 0")]
        [InlineData("LeftThumbAxisY", "Axis 1")]
        public void AnAxisRecordedForTheOtherWay_IsTheWholeRow(string target, string axis)
        {
            var empty = Row(target);
            RecordRow(empty, "Button 68", axis);
            Assert.Equal((axis, false, ""), Sources(empty));

            var pair = Paired(target, "Button 39", "Button 37");
            RecordRow(pair, "Button 68", axis);
            Assert.Equal((axis, false, ""), Sources(pair));
        }

        /// <summary>A Y row whose down key never came holds its up key alone.
        /// Recorded again, it holds the new pair and nothing else.</summary>
        [Fact]
        public void AnUpKeyThatGotNoDownKey_GivesWayToo()
        {
            var row = Row("LeftThumbAxisY");
            RecordRow(row, "Button 65", null);
            Assert.Equal(("", false, "-Button 65"), Sources(row));
            RecordRow(row, "Button 70", "Button 71");
            Assert.Equal(("Button 71", false, "-Button 70"), Sources(row));
        }

        /// <summary>A source the user added beside the pair stays, whichever
        /// way it pushes.</summary>
        [Fact]
        public void ASourceBesideThePair_Stays()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            Add(row, "Button 100", invert: true);
            Add(row, "Axis 0", invert: false);
            RecordRow(row, "Button 68", "Button 65");
            Assert.Equal(("Button 68", false, "-Button 65, -Button 100, +Axis 0"), Sources(row));
        }

        /// <summary>Only the row's pair gives way: a second key for the same
        /// way, an axis and a key of another device beside other sources are
        /// what the user put there.</summary>
        [Fact]
        public void WhatIsNoPair_Stays()
        {
            var same = Paired("LeftThumbAxisX", "Button 39", "Button 40");
            same.ExtraSources[0].Invert = false;
            RecordRow(same, "Button 68", "Button 65");
            Assert.Equal(("Button 68", false, "-Button 65, +Button 40"), Sources(same));

            var axis = Paired("RightThumbAxisX", "Button 39", "Axis 0");
            RecordRow(axis, "Button 68", "Button 65");
            Assert.Equal(("Button 68", false, "-Button 65, -Axis 0"), Sources(axis));

            // The first source an axis, the added one a key: no pair.
            var mixed = Row("MotionYaw");
            mixed.LoadDescriptor("Axis 0");
            mixed.PrimarySourceDeviceGuid = _pad.InstanceGuidString;
            Add(mixed, "Button 37", invert: true);
            RecordRow(mixed, "Button 68", "Button 65");
            Assert.Equal(("Button 68", false, "-Button 65, -Button 37"), Sources(mixed));

            var two = Paired("RightThumbAxisY", "Button 39", "Button 37", otherDevice: _keys);
            Add(two, "Button 100", invert: true);
            RecordRow(two, "Button 68", "Button 65");
            Assert.Equal(("Button 65", false, "-Button 68, -Button 37, -Button 100"), Sources(two));
        }

        /// <summary>A pair with one key on each of two devices is a pair when
        /// the row holds nothing else.</summary>
        [Fact]
        public void APairOverTwoDevices_GivesWayToo()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37", otherDevice: _keys);
            RecordRow(row, "Button 68", "Button 65", _keys);
            Assert.Equal(("Button 68", false, "-Button 65"), Sources(row));
            Assert.Equal((_pad.InstanceGuidString, _keys.InstanceGuidString), (row.PrimarySourceDeviceGuid, row.ExtraSources[0].DeviceGuid));
        }

        /// <summary>A second press that never comes leaves the row its other
        /// way.</summary>
        [Fact]
        public void ASecondPressThatNeverComes_LeavesTheOldKey()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            RecordRow(row, "Button 68", null);
            Assert.Equal(("Button 68", false, "-Button 37"), Sources(row));
        }

        /// <summary>The other way keeps the mode it was in, as the first
        /// source does when it is recorded again.</summary>
        [Fact]
        public void TheOtherWay_KeepsItsMode()
        {
            var row = Paired("LeftThumbAxisX", "Button 39", "Button 37");
            var left = row.ExtraSources[0];
            left.Kind = "Toggle";
            RecordRow(row, "Button 68", "Button 65");
            Assert.Equal(("Button 68", false, "-Button 65"), Sources(row));
            Assert.Equal("Toggle", row.ExtraSources[0].Kind);
        }

        // ── A stick on a VR stick and on a MIDI CC ──

        /// <summary>Record on a VR controller's stick Y asks for up first. A
        /// stick falls on its way up, and that is the way the row wants it,
        /// so neither way recorded turns it over. The row takes the whole
        /// stick, as a MIDI CC does, and not the half that was pushed. Only a
        /// push against the way asked for turns it over.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Vr, "VrLStickY", 1, 0, true, "Axis 1")]
        [InlineData(VirtualControllerType.Vr, "VrLStickY", 1, 65535, false, "Axis 1")]
        [InlineData(VirtualControllerType.Vr, "VrRStickY", 4, 0, true, "Axis 4")]
        [InlineData(VirtualControllerType.Vr, "VrLStickX", 0, 65535, false, "Axis 0")]
        [InlineData(VirtualControllerType.Vr, "VrRStickX", 3, 0, true, "Axis 3")]
        [InlineData(VirtualControllerType.Vr, "VrRStickX", 3, 0, false, "IAxis 3")]
        [InlineData(VirtualControllerType.Midi, "MidiCC0", 0, 65535, false, "Axis 0")]
        [InlineData(VirtualControllerType.Midi, "MidiCC0", 1, 0, false, "IAxis 1")]
        [InlineData(VirtualControllerType.Midi, "MidiCC0", 0, 0, true, "Axis 0")]
        public void AStickRecordedOnARowWithTwoWays_IsTakenWhole(VirtualControllerType type, string target, int axis, int value, bool negative, string stored)
        {
            _slot.OutputType = type;
            var row = Row(target);
            _pad.InputState = AtRest();
            _recorder.StartRecording(row, 0, negRecording: negative);
            _pad.InputState.Axis[axis] = value;
            for (int i = 0; i < 5 && _recorder.IsRecording; i++) PollTick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
            Assert.False(_recorder.IsRecording);
            Assert.Equal((stored, stored[0] == 'I'), (row.SourceDescriptor, row.IsInverted));
        }
    }
}
