using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.Services.Plugins;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using InputManager = PadForge.Common.Input.InputManager;

namespace PadForge.Tests
{
    /// <summary>
    /// A recording ends when the user picks, clears or removes the input
    /// another way, and the next press replaces nothing. The recorder's own
    /// write does not end it, nor does a reload that reads the same rows.
    /// The rows are wired as the main window wires them.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordingEndsOnAPickTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MappingSet _set = SettingsManager.SlotMappingSets[0];
        private readonly bool _created = SettingsManager.SlotCreated[0];
        private readonly RecorderService _shown = PadPage.Recorder;
        private readonly MainViewModel _vm = new();
        private readonly PadViewModel _pad;
        private readonly RecorderService _recorder;
        private readonly MainWindow _window;
        private readonly UserDevice _device;
        private static readonly MethodInfo Tick = typeof(RecorderService).GetMethod("PollTick", Any);

        public RecordingEndsOnAPickTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets[0] = new MappingSet();
            SettingsManager.SlotCreated[0] = true;
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            _device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true,
                CapType = InputDeviceType.Joystick, InputState = state,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(_device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = _device.InstanceGuid, MapTo = 0 });

            _pad = _vm.Pads[0];
            _pad.OutputType = VirtualControllerType.PlayStation;
            _pad.MappingsViewLoaded = true;
            _pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _device.InstanceGuid, Name = "Device", IsOnline = true });
            _vm.SelectedNavTag = "Pad1";

            _recorder = new RecorderService(_vm);
            PadPage.Recorder = _recorder;
            _window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            Set("_viewModel", _vm);
            Set("_settingsService", new SettingsService(_vm));
            Set("_recorderService", _recorder);
            WireRows();
            // The window's own handler of a finished recording.
            var completed = typeof(MainWindow).GetMethods(Any)
                .Single(m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(RecordingResult));
            _recorder.RecordingCompleted += (EventHandler<RecordingResult>)completed.CreateDelegate(typeof(EventHandler<RecordingResult>), _window);
        }

        private void Set(string field, object value) => typeof(MainWindow).GetField(field, Any).SetValue(_window, value);

        private void WireRows()
        {
            var wire = typeof(MainWindow).GetMethod("WireMappingItemEvents", Any);
            foreach (var row in _pad.Mappings) wire.Invoke(_window, new object[] { row, _pad });
        }

        public void Dispose()
        {
            _recorder.CancelRecording();
            PadPage.Recorder = _shown;
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.SlotMappingSets[0] = _set;
            SettingsManager.SlotCreated[0] = _created;
        }

        /// <summary>Whether a method calls another of the program's.</summary>
        private static bool Calls(MethodInfo method, MethodInfo other)
        {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
            for (int i = 0; i + 4 < il.Length; i++)
                if (il[i] is 0x28 or 0x6F && BitConverter.ToInt32(il, i + 1) == other.MetadataToken) return true;
            return false;
        }

        /// <summary>The window's own handler of a click on the picture, of a
        /// click on a cell of the list and of a recording that ends with no
        /// press, each found by what it takes and calls.</summary>
        private void OnPicture(string target) => typeof(MainWindow).GetMethods(Any)
            .Single(m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(string)
                && Calls(m, typeof(MainWindow).GetMethod("DescriptorIsAnalogAxis", BindingFlags.Static | BindingFlags.NonPublic)))
            .Invoke(_window, new object[] { null, target });

        private void OnCell(MappingItem row) => typeof(MainWindow).GetMethods(Any)
            .Single(m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(PadPage.ListCellRecordArgs))
            .Invoke(_window, new object[] { null, new PadPage.ListCellRecordArgs(row, null, _device.InstanceGuid) });

        private void HearTheTimeLimit()
        {
            var ended = typeof(RecorderService).GetEvent("RecordingTimedOut");
            var handler = typeof(MainWindow).GetMethods(Any).Single(m => m.GetParameters() is { Length: 2 } p
                && p[1].ParameterType != typeof(RecordingResult) && Calls(m, typeof(PadViewModel).GetMethod("OnMapAllItemCompleted")));
            ended.AddEventHandler(_recorder, handler.CreateDelegate(ended.EventHandlerType, _window));
        }

        /// <summary>Map All as the window runs it, on a controller.</summary>
        private void WireMapAll(PadViewModel pad)
        {
            var next = typeof(MainWindow).GetNestedTypes(BindingFlags.NonPublic).SelectMany(t => t.GetMethods(Any))
                .Single(m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(MappingItem));
            var captured = RuntimeHelpers.GetUninitializedObject(next.DeclaringType);
            foreach (var field in next.DeclaringType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                field.SetValue(captured, field.FieldType == typeof(MainWindow) ? _window : field.FieldType == typeof(PadViewModel) ? pad : null);
            pad.MapAllRecordRequested += (EventHandler<MappingItem>)next.CreateDelegate(typeof(EventHandler<MappingItem>), captured);
            var stop = typeof(MainWindow).GetMethod("StopRowRecording", Any);
            pad.MapAllCancelRequested += (_, _) => stop.Invoke(_window, new object[] { pad });
        }

        /// <summary>Map All as it comes to a row.</summary>
        private static void MapAllAt(PadViewModel pad, MappingItem row)
        {
            pad.IsMapAllActive = true;
            pad.MapAllCurrentIndex = pad.Mappings.IndexOf(row);
            typeof(PadViewModel).GetMethod("AdvanceMapAll", Any).Invoke(pad, null);
        }

        /// <summary>The second controller, its rows wired as the first
        /// one's.</summary>
        private PadViewModel Second(bool withTheDevice)
        {
            var pad = _vm.Pads[1];
            pad.OutputType = VirtualControllerType.PlayStation;
            if (withTheDevice) pad.MappedDevices.Add(_pad.MappedDevices[0]);
            var wire = typeof(MainWindow).GetMethod("WireMappingItemEvents", Any);
            foreach (var row in pad.Mappings) wire.Invoke(_window, new object[] { row, pad });
            WireMapAll(pad);
            return pad;
        }

        private MappingItem Row(string target) => _pad.Mappings.Single(m => m.TargetSettingName == target);

        private string DeviceGuid => _device.InstanceGuid.ToString().ToLowerInvariant();

        private InputChoice Choice(int button) => new() { Descriptor = "Button " + button, DisplayName = "Button " + button, DeviceGuid = DeviceGuid };

        private static MappingSourceItem Added(string descriptor, string kind = "Direct") => new() { Kind = kind, Descriptor = descriptor };

        /// <summary>Lets the recorder look once, as its timer does.</summary>
        private void Look()
        {
            if (_recorder.IsRecording) Tick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
        }

        /// <summary>Presses a button of the device and lets it go.</summary>
        private void Press(int button)
        {
            Look();
            _device.InputState.Buttons[button] = true;
            Look();
            _device.InputState.Buttons[button] = false;
            Look();
        }

        /// <summary>Presses an input of the device by its name and lets it
        /// go: a button, a key of an analog keyboard, a MIDI note, or a MIDI
        /// knob's step.</summary>
        private void Press(string input)
        {
            var state = _device.InputState;
            state.AnalogKeys ??= new AnalogKeyInputState();
            state.Midi ??= new MidiInputState();
            string[] words = input.Split(' ');
            int number = int.Parse(words.First(w => char.IsAsciiDigit(w[0])));
            void Hold(bool held)
            {
                if (words[0] == "Button") state.Buttons[number] = held;
                else if (words[0] == "Analog") state.AnalogKeys.Set(number, held ? 1f : 0f);
                else if (words[1] == "Note") state.Midi.Notes[number] = held;
                else (words[3] == "Up" ? state.Midi.CcUp : state.Midi.CcDown)[number] = held;
            }
            Look();
            Hold(true);
            Look();
            Hold(false);
            Look();
        }

        [Fact]
        public void AnInputPickedFromTheList_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            Assert.True(row.IsRecording);
            row.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(row.IsRecording);
            Assert.False(_recorder.IsRecording);
            Assert.Null(_pad.CurrentRecordingTarget);
        }

        [Fact]
        public void ARowClearedWhileItRecords_StaysEmpty()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 3");
            row.ToggleRecordCommand.Execute(null);
            row.ClearCommand.Execute(null);
            Press(7);
            Assert.Equal("", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        [Fact]
        public void AnAddedSource_KeepsThePick_AndTheClear_AndStaysRemoved()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            var source = Added("Button 2");
            row.ExtraSources.Add(source);

            source.ToggleRecordCommand.Execute(null);
            Assert.True(source.IsRecording);
            source.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", source.Descriptor);

            source.ToggleRecordCommand.Execute(null);
            source.ClearCommand.Execute(null);
            Press(7);
            Assert.Equal("", source.Descriptor);

            source.ToggleRecordCommand.Execute(null);
            row.RemoveExtraSourceCommand.Execute(source);
            Press(7);
            Assert.Empty(row.ExtraSources);
            Assert.Equal("Button 1", row.SourceDescriptor);
        }

        /// <summary>The first source removed, the next one moves up, and the
        /// press the removed one waited for does not land there.</summary>
        [Fact]
        public void TheSourceThatMovesUp_IsNotReplaced()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            row.ExtraSources.Add(Added("Button 2"));
            row.ToggleRecordCommand.Execute(null);
            row.RemoveFirstSourceCommand.Execute(null);
            Press(7);
            Assert.Equal("Button 2", row.SourceDescriptor);
        }

        /// <summary>The keys of Ramp: the user's pick of Up ends the
        /// sequence, on an added source and on the row's first.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AKeyPickedFromTheList_StaysAtTheNextPress(bool first)
        {
            var row = Row("LeftThumbAxisX");
            MappingSourceItem source;
            if (first)
            {
                row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
                source = row.PrimaryKindSource;
                row.ToggleRecordCommand.Execute(null);
            }
            else
            {
                row.LoadDescriptor("Axis 0");
                source = Added("", "Ramped");
                row.ExtraSources.Add(source);
                source.LineRecordCommand.Execute(null);
            }
            Assert.True(source.IsRecording);
            source.ParamUpInputChoice = Choice(3);
            Press(7);
            Assert.Equal("Button 3", source.ParamUp);
            Assert.Equal("", source.ParamDown ?? "");
            Assert.False(row.IsRecording);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>The recorder's own write of the first key goes on to the
        /// second.</summary>
        [Fact]
        public void TheKeysOfRamp_AreStillRecordedInTurn()
        {
            var row = Row("LeftThumbAxisX");
            row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_recorder.IsRecording);
            Press(5);
            Assert.Equal(("Button 4", "Button 5"), (row.PrimaryKindSource.ParamUp, row.PrimaryKindSource.ParamDown));
            Assert.False(row.IsRecording);
        }

        /// <summary>A stick's axis takes two presses, one for each way, and
        /// the recorder's write of the first does not end the second.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 4", "Button 5")]
        [InlineData("LeftThumbAxisY", "Button 5", "Button 4")]
        public void BothWaysOfAnAxis_AreStillRecordedInTurn(string target, string first, string second)
        {
            var row = Row(target);
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_recorder.IsRecording);
            Press(5);
            Assert.Equal((first, second), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A recording goes on while another page is open, and ends
        /// there as on its own page: the row is stored and shows Record again,
        /// the keys of a mode and both ways of an axis are asked for in turn,
        /// and the time limit ends it. The other page's controller is left
        /// alone.</summary>
        [Theory]
        [InlineData("Devices", "one input")]
        [InlineData("Pad2", "one input")]
        [InlineData("Devices", "two keys")]
        [InlineData("Pad2", "two keys")]
        [InlineData("Devices", "both ways")]
        [InlineData("Pad2", "both ways")]
        [InlineData("Devices", "no press")]
        [InlineData("Pad2", "no press")]
        public void ARecordingEndsTheSame_WhileAnotherPageIsOpen(string page, string recorded)
        {
            HearTheTimeLimit();
            var other = Second(withTheDevice: false);
            other.SelectedConfigTab = 3;
            var row = Row(recorded switch { "two keys" => "LeftThumbAxisX", "both ways" => "LeftThumbAxisY", _ => "ButtonA" });
            if (recorded == "two keys") row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            row.ToggleRecordCommand.Execute(null);
            Assert.NotNull(_pad.CurrentRecordingTarget);
            _vm.SelectedNavTag = page;
            string[] Stored() => SettingsManager.SlotMappingSets[0].Rows.Where(r => r.Target == row.TargetSettingName)
                .SelectMany(r => r.Sources).Select(s => s.ParamUp + s.ParamDown + s.Descriptor).ToArray();
            switch (recorded)
            {
                case "one input":
                    Press(7);
                    Assert.Equal(new[] { "Button 7" }, Stored());
                    break;
                case "two keys":
                    Press(4);
                    Press(5);
                    Assert.Equal(("Button 4", "Button 5"), (row.PrimaryKindSource.ParamUp, row.PrimaryKindSource.ParamDown));
                    Assert.Equal(new[] { "Button 4Button 5" }, Stored());
                    break;
                case "both ways":
                    Press(4);
                    Press(5);
                    Assert.Equal(("Button 5", "Button 4"), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));
                    Assert.Equal(new[] { "Button 5", "Button 4" }, Stored());
                    break;
                default:
                    typeof(RecorderService).GetField("_recordingStartTime", Any).SetValue(_recorder, DateTime.UtcNow.AddMinutes(-1));
                    Look();
                    break;
            }
            Assert.False(_recorder.IsRecording);
            Assert.False(row.IsRowRecording);
            Assert.Null(_pad.CurrentRecordingTarget);
            Assert.Null(other.CurrentRecordingTarget);
            Assert.Null(other.PickedTarget);
            Assert.Equal(3, other.SelectedConfigTab);
        }

        /// <summary>A pair recorded over a pair is the row's only one. The
        /// old key for the other way stops pushing, as the old first key
        /// does.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 4", "Button 5")]
        [InlineData("LeftThumbAxisY", "Button 5", "Button 4")]
        public void APairRecordedOverAPair_IsTheRowsOnlyOne(string target, string first, string second)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            Assert.Single(row.ExtraSources);
            RecordPair(row, 4, 5);
            Assert.Equal((first, second), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));
            Assert.Equal(new[] { first, second }, Stored(target).Select(s => s.Descriptor));
        }

        /// <summary>So is a pair of keys on an analog keyboard. Each is
        /// pressed one way, as a button is, however deep it goes. A key and a
        /// button are a pair as well, and a whole axis takes both
        /// places.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", false)]
        [InlineData("LeftThumbAxisY", true)]
        public void APairOfAnalogKeysRecordedOverAgain_IsTheRowsOnlyOne(string target, bool upFirst)
        {
            var row = Row(target);
            RecordPair(row, "Analog Key 4", "Analog Key 7");
            foreach (var (first, second) in new[] { ("Analog Key 80", "Analog Key 79"), ("Button 4", "Analog Key 26"), ("Analog Key 22", "Button 5") })
            {
                RecordPair(row, first, second);
                var (own, opposite) = upFirst ? (second, first) : (first, second);
                Assert.Equal((own, opposite), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));
                Assert.Equal(new[] { own, opposite }, Stored(target).Select(s => s.Descriptor));
            }
            row.ToggleRecordCommand.Execute(null);
            Push(1);
            Assert.Equal(("Axis 1", 0), (row.SourceDescriptor.TrimStart('I'), row.ExtraSources.Count));
        }

        /// <summary>A reload of the same rows makes the added sources anew.
        /// The pair that stood is still the one that a recording replaces, by
        /// two presses and by a whole axis, whether the reload comes before
        /// the first press or between the two.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 4", "Button 5", false)]
        [InlineData("LeftThumbAxisX", "Button 4", "Button 5", true)]
        [InlineData("LeftThumbAxisY", "Button 5", "Button 4", false)]
        public void APairRecordedOverAPair_IsTheRowsOnlyOne_ThroughAReload(string target, string first, string second, bool between)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            row.ToggleRecordCommand.Execute(null);
            if (!between) Reload();
            Press(4);
            if (between) Reload();
            Press(5);
            Assert.False(_recorder.IsRecording);
            Assert.Equal((first, second), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));

            row.ToggleRecordCommand.Execute(null);
            Reload();
            Push(1);
            Assert.Equal(("Axis 1", 0), (row.SourceDescriptor.TrimStart('I'), row.ExtraSources.Count));
        }

        /// <summary>A source the user put beside the pair stays through a
        /// reload and the recording that follows it.</summary>
        [Fact]
        public void ASourceBesideThePair_StaysThroughAReload()
        {
            var row = Row("LeftThumbAxisX");
            RecordPair(row, 1, 2);
            row.ExtraSources.Add(new MappingSourceItem { Kind = "Direct", Descriptor = "Button 9", DeviceGuid = DeviceGuid, Invert = true });
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            row.ToggleRecordCommand.Execute(null);
            Reload();
            Press(4);
            Press(5);
            Assert.Equal(new[] { "Button 4", "Button 5", "Button 9" }, row.ExtraSources.Select(s => s.Descriptor).Prepend(row.SourceDescriptor));
        }

        /// <summary>A whole axis recorded over a pair is the row's only
        /// source.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", 0)]
        [InlineData("LeftThumbAxisY", 1)]
        public void AnAxisRecordedOverAPair_IsTheRowsOnlySource(string target, int axis)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            row.ToggleRecordCommand.Execute(null);
            Look();
            _device.InputState.Axis[axis] = target.EndsWith('Y') ? 0 : 65535;
            for (int i = 0; i < 5; i++) Look();
            Assert.False(_recorder.IsRecording);
            Assert.Equal(("Axis " + axis, 0), (row.SourceDescriptor, row.ExtraSources.Count));
        }

        /// <summary>Pushes an axis of the device until the recorder has
        /// it, and lets it go.</summary>
        private void Push(int axis)
        {
            Look();
            _device.InputState.Axis[axis] = 0;
            for (int i = 0; i < 5; i++) Look();
            _device.InputState.Axis[axis] = 32768;
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A pick, the entry shown picked again, Clear or Remove on
        /// an added line.</summary>
        private void Hand(MappingSourceItem line, string hand)
        {
            switch (hand)
            {
                case "a pick": line.SelectedInput = Choice(3); break;
                case "the entry shown": ((IRecordedInputs)line).EndRecording(nameof(MappingSourceItem.SelectedInput)); break;
                case "Clear": line.LineClearCommand.Execute(null); break;
                default: line.LineRemoveCommand.Execute(null); break;
            }
        }

        private static string Inputs(MappingItem row) => string.Join(", ", row.ExtraSources.Select(s => s.Descriptor).Prepend(row.SourceDescriptor));

        public static TheoryData<string, string, bool> HandsOnAPair()
        {
            var all = new TheoryData<string, string, bool>();
            foreach (string target in new[] { "LeftThumbAxisX", "LeftThumbAxisY" })
                foreach (string hand in new[] { "a pick", "the entry shown", "Clear", "Remove" })
                    foreach (bool between in new[] { false, true }) all.Add(target, hand, between);
            return all;
        }

        /// <summary>The recording of an axis' two ways writes the line for the
        /// other way too. A hand on that line ends it, before the first press
        /// and between the two, and what the hand left there stays.</summary>
        [Theory, MemberData(nameof(HandsOnAPair))]
        public void TheOtherWayOfAPair_StaysAsTheHandLeavesIt(string target, string hand, bool between)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            row.ToggleRecordCommand.Execute(null);
            if (between) Press(4);
            Assert.True(row.IsRecording);
            Hand(row.ExtraSources.Single(), hand);
            string left = Inputs(row);
            Press(5);
            Press(6);
            Assert.Equal(left, Inputs(row));
            Assert.False(_recorder.IsRecording);
            Assert.False(row.IsRowRecording);
            Assert.Null(_pad.CurrentRecordingTarget);
        }

        /// <summary>Another line of the row is none of that recording's. A
        /// hand on it leaves the recording running, and both presses
        /// land.</summary>
        [Theory]
        [InlineData("a pick", "Button 4, Button 5, Button 3")]
        [InlineData("Clear", "Button 4, Button 5, ")]
        [InlineData("Remove", "Button 4, Button 5")]
        public void AHandOnALineBesideAPair_LeavesItsRecordingRunning(string hand, string then)
        {
            var row = Row("LeftThumbAxisX");
            RecordPair(row, 1, 2);
            row.ExtraSources.Add(new MappingSourceItem { Kind = "Direct", Descriptor = "Button 8", DeviceGuid = DeviceGuid });
            row.ToggleRecordCommand.Execute(null);
            Hand(row.ExtraSources[1], hand);
            Press(4);
            Press(5);
            Assert.Equal(then, Inputs(row));
        }

        /// <summary>A mode that reads keys records those alone, also on a row
        /// that held a pair before. A hand on the line of the old pair leaves
        /// the recording running.</summary>
        [Fact]
        public void TheKeysOfAMode_AreRecordedOn_AfterAHandOnTheOldPairsLine()
        {
            var row = Row("LeftThumbAxisX");
            RecordPair(row, 1, 2);
            row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            row.ToggleRecordCommand.Execute(null);
            Hand(row.ExtraSources.Single(), "Clear");
            Press(4);
            Press(5);
            Assert.Equal(("Button 4", "Button 5"), (row.PrimaryKindSource.ParamUp, row.PrimaryKindSource.ParamDown));
        }

        /// <summary>A reload of the same rows makes the pair's lines anew, and
        /// a hand on the one for the other way still ends the
        /// recording.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 1")]
        [InlineData("LeftThumbAxisY", "Button 2")]
        public void TheOtherWayOfAPair_StaysOffTheRow_AfterAReload(string target, string left)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            row.ToggleRecordCommand.Execute(null);
            Reload();
            Assert.True(row.IsRecording);
            Hand(row.ExtraSources.Single(), "Remove");
            Press(6);
            Assert.Equal(left, Inputs(row));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A second input that an assistant gives a stick replaces
        /// the one for the other way that stood, with a new first input and
        /// without one.</summary>
        [Theory]
        [InlineData(null, "Button 1")]
        [InlineData("Button 4", "Button 4")]
        public void TheOtherWayFromAnAssistant_TakesTheOldOnesPlace(string source, string first)
        {
            RecordPair(Row("LeftThumbAxisX"), 1, 2);
            FromAnAssistant(new AssistantMappingEdit { Target = "LeftThumbAxisX", Source = source, NegativeSource = "Button 5" });
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { (first, false), ("Button 5", true) }, Stored("LeftThumbAxisX").Select(s => (s.Descriptor, s.Invert)));
        }

        /// <summary>After the first of a row's two presses the window says
        /// which way the second one goes, and that press pushes the row
        /// there. A press without Invert goes right, down on a stick's Y, the
        /// mouse's Y and the wheel, and up on a MIDI CC. The wheel asked for
        /// up and scrolled down.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation, "LeftThumbAxisX", "Left", true)]
        [InlineData(VirtualControllerType.PlayStation, "LeftThumbAxisY", "Down", false)]
        [InlineData(VirtualControllerType.PlayStation, "MotionYaw", "Left", true)]
        [InlineData(VirtualControllerType.PlayStation, "MotionPitch", "Down", false)]
        [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "Left", true)]
        [InlineData(VirtualControllerType.Nintendo, "RawAxis1", "Down", false)]
        [InlineData(VirtualControllerType.Vr, "VrRStickX", "Left", true)]
        [InlineData(VirtualControllerType.Vr, "VrRStickY", "Down", false)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmMouseX", "Left", true)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmMouseY", "Down", false)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScroll", "Down", false)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScrollH", "Left", true)]
        [InlineData(VirtualControllerType.Midi, "MidiCC0", "Down", true)]
        public void TheSecondPress_GoesTheWayTheWindowAsksFor(VirtualControllerType type, string target, string way, bool inverted)
        {
            var row = RowOf(type, target);
            var said = Said();
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.Contains(Prompt(row, way), said);
            Press(5);
            Assert.False(_recorder.IsRecording);
            Assert.Equal(inverted, row.SourceDescriptor.EndsWith("Button 5") ? row.IsInverted : row.ExtraSources.Single(e => e.Descriptor == "Button 5").Invert);
        }

        /// <summary>Whatever is pressed for it, the scroll wheel goes the way
        /// that Map All asks for: up first, then down. A step of a MIDI knob,
        /// a MIDI note and a key of an analog keyboard were asked for up and
        /// scrolled down.</summary>
        [Theory]
        [InlineData("Button 4", "Button 5")]
        [InlineData("Midi Note 60", "Midi Note 62")]
        [InlineData("Midi CC 7 Up", "Midi CC 7 Down")]
        [InlineData("Analog Key 26", "Analog Key 22")]
        public void TheWheelGoesTheWayMapAllAsksFor(string up, string down)
        {
            var row = RowOf(VirtualControllerType.KeyboardMouse, "KbmScroll");
            WireMapAll(_pad);
            MapAllAt(_pad, row);
            try
            {
                Assert.Contains("\u2191", _pad.MapAllPromptText);
                Press(up);
                Assert.Contains("\u2193", _pad.MapAllPromptText);
                Press(down);
            }
            finally { _pad.StopMapAll(); }
            Assert.Equal(new[] { (up, true), (down, false) }, Stored("KbmScroll").Select(s => (s.Descriptor, s.Invert)));
            Assert.Equal((1, -1), (Math.Sign(Scrolled(up)), Math.Sign(Scrolled(down))));
        }

        /// <summary>An input picked from the list scrolls up as a recorded
        /// one does, and a row saved before keeps the way it
        /// had.</summary>
        [Theory]
        [InlineData("Button 4")]
        [InlineData("Midi Note 60")]
        [InlineData("Midi CC 7 Down")]
        [InlineData("Analog Key 26")]
        [InlineData("Mouse Gesture Left")]
        [InlineData("Always On")]
        public void APressPickedForTheWheel_ScrollsUp_AndASavedOneKeepsItsWay(string input)
        {
            var row = RowOf(VirtualControllerType.KeyboardMouse, "KbmScroll");
            row.SelectedInput = new InputChoice { Descriptor = input, DisplayName = input, DeviceGuid = DeviceGuid };
            Assert.True(row.IsInverted);
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal((input, true), Stored("KbmScroll").Select(s => (s.Descriptor, s.Invert)).Single());

            SettingsManager.SlotMappingSets[0] = new MappingSet
            {
                Rows = { new MappingRow { Target = "KbmScroll", LayerMask = "Base", Sources = { new MappingSource { Kind = "Direct", Descriptor = input, DeviceGuid = DeviceGuid } } } },
            };
            Reload();
            Assert.Equal((input, false), (row.SourceDescriptor, row.IsInverted));
        }

        /// <summary>An axis moves the wheel both ways by itself and starts
        /// without Invert.</summary>
        [Theory]
        [InlineData("Axis 1")]
        [InlineData("Midi CC 7")]
        [InlineData("Midi Pitch Bend")]
        [InlineData("Mouse Position Y")]
        public void AnAxisPickedForTheWheel_StartsWithoutInvert(string input)
        {
            var row = RowOf(VirtualControllerType.KeyboardMouse, "KbmScroll");
            row.SelectedInput = new InputChoice { Descriptor = input, DisplayName = input, DeviceGuid = DeviceGuid };
            Assert.Equal((input, false), (row.SourceDescriptor, row.IsInverted));
        }

        /// <summary>What one input of the device sends the wheel through the
        /// stored rows, positive for up.</summary>
        private int Scrolled(string input)
        {
            var state = new CustomInputState { AnalogKeys = new AnalogKeyInputState(), Midi = new MidiInputState() };
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            string[] words = input.Split(' ');
            int number = int.Parse(words.First(w => char.IsAsciiDigit(w[0])));
            if (words[0] == "Button") state.Buttons[number] = true;
            else if (words[0] == "Analog") state.AnalogKeys.Set(number, 1f);
            else if (words[1] == "Note") state.Midi.Notes[number] = true;
            else (words[3] == "Up" ? state.Midi.CcUp : state.Midi.CcDown)[number] = true;
            var map = typeof(InputManager).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Single(m => m.Name == "MapInputToKbmRaw" && m.GetParameters().Length == 5);
            var rest = _device.InputState;
            _device.InputState = state;
            InputManager.EndDeviceStateMemo();
            try
            {
                return ((KbmRawState)map.Invoke(null, new object[] { state, new PadSetting(), SettingsManager.SlotMappingSets[0], DeviceGuid, 0 })).ScrollDelta;
            }
            finally
            {
                _device.InputState = rest;
                InputManager.EndDeviceStateMemo();
            }
        }

        /// <summary>A click on the picture's part for a row's opposite
        /// direction records that one and then asks for the row's own.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation, "LeftThumbAxisX", "Right", false)]
        [InlineData(VirtualControllerType.PlayStation, "LeftThumbAxisY", "Down", false)]
        [InlineData(VirtualControllerType.PlayStation, "MotionYaw", "Right", false)]
        [InlineData(VirtualControllerType.Vr, "VrLStickX", "Right", false)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScroll", "Up", true)]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScrollH", "Right", false)]
        [InlineData(VirtualControllerType.Midi, "MidiCC0", "Up", false)]
        public void TheOwnWayAfterTheOppositeOne_IsAskedForByItsName(VirtualControllerType type, string target, string way, bool inverted)
        {
            var row = RowOf(type, target);
            var said = Said();
            Set("_pendingNegMapping", row);
            _recorder.StartRecording(row, 0, negRecording: true);
            Press(4);
            Assert.Contains(Prompt(row, way), said);
            Press(5);
            Assert.Equal((true, inverted, !inverted), (row.SourceDescriptor.EndsWith("Button 5"), row.IsInverted, row.ExtraSources.Single().Invert));
        }

        private MappingItem RowOf(VirtualControllerType type, string target)
        {
            if (_pad.OutputType != type)
            {
                _pad.OutputType = type;
                WireRows();
            }
            return Row(target);
        }

        /// <summary>Every text the status line gets from here on. The
        /// recorder writes its own over the window's at once.</summary>
        private System.Collections.Generic.List<string> Said()
        {
            var said = new System.Collections.Generic.List<string>();
            _vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.StatusText)) said.Add(_vm.StatusText);
            };
            return said;
        }

        private static string Prompt(MappingItem row, string way)
            => string.Format(Strings.Instance.Status_NowMap_Format, row.TargetLabel,
                (string)typeof(Strings).GetProperty("Status_Direction" + way).GetValue(Strings.Instance));

        private void RecordPair(MappingItem row, int first, int second) => RecordPair(row, "Button " + first, "Button " + second);

        private void RecordPair(MappingItem row, string first, string second)
        {
            row.ToggleRecordCommand.Execute(null);
            Press(first);
            Press(second);
            Assert.False(_recorder.IsRecording);
        }

        private static System.Collections.Generic.List<MappingSource> Stored(string target)
            => SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == target).Sources;

        /// <summary>A reload that reads the same rows, as a device that
        /// connects brings one, ends no recording, between the two presses of
        /// an axis either.</summary>
        [Fact]
        public void AReloadOfTheSameRows_EndsNoRecording()
        {
            var row = Row("ButtonA");
            row.SelectedInput = Choice(3);
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            row.ToggleRecordCommand.Execute(null);
            Reload();
            Press(7);
            Assert.Equal("Button 7", row.SourceDescriptor);

            var axis = Row("LeftThumbAxisX");
            axis.ToggleRecordCommand.Execute(null);
            Press(4);
            Reload();
            Press(5);
            Assert.Equal(("Button 4", "Button 5"), (axis.SourceDescriptor, axis.ExtraSources.Single().Descriptor));
        }

        /// <summary>The press for one way of a vertical axis stands in the
        /// row whatever comes after it. A reload makes it the row's first
        /// source, where the press for the other way would replace it.</summary>
        [Fact]
        public void TheFirstPressOfAnAxis_StaysThroughAReload()
        {
            var axis = Row("LeftThumbAxisY");
            axis.ToggleRecordCommand.Execute(null);
            Press(4);
            Reload();
            Press(5);
            Assert.Equal("IButton 4", axis.SourceDescriptor);
        }

        private void Reload() => typeof(InputService)
            .GetMethod("RefreshMappingsCore", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { _pad });

        /// <summary>A reload that gives the row another input, as a paste, a
        /// profile or another layer does, ends its recording.</summary>
        [Fact]
        public void AnInputThatArrivesWithAReload_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            SettingsManager.SlotMappingSets[0] = new MappingSet
            {
                Rows = { new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Kind = "Direct", Descriptor = "Button 3", DeviceGuid = DeviceGuid } } } },
            };
            Reload();
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A reload makes the added inputs anew. One that records
        /// goes on in its line, which still shows Stop, and so do the keys of
        /// its mode.</summary>
        [Fact]
        public void AnAddedInput_RecordsOn_ThroughAReloadOfTheSameRows()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            foreach (string held in new[] { "Button 2", "Button 3" }) row.ExtraSources.Add(Added(held));
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            row.ExtraSources[1].LineRecordCommand.Execute(null);
            Reload();
            Assert.Equal(new[] { false, true }, row.ExtraSources.Select(s => s.IsRecording));
            Press(7);
            Assert.Equal(new[] { "Button 2", "Button 7" }, row.ExtraSources.Select(s => s.Descriptor));

            var axis = Row("LeftThumbAxisX");
            axis.LoadDescriptor("Axis 0");
            axis.ExtraSources.Add(Added("", "Ramped"));
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            axis.ExtraSources[0].LineRecordCommand.Execute(null);
            Reload();
            Press(4);
            Reload();
            Press(5);
            var keys = Assert.Single(axis.ExtraSources);
            Assert.Equal(("Button 4", "Button 5"), (keys.ParamUp, keys.ParamDown));
            Assert.False(_recorder.IsRecording);
            Assert.False(axis.IsRowRecording);
        }

        /// <summary>A reload that gives the row other inputs ends the
        /// recording of an added one, which is none of the row's any
        /// more.</summary>
        [Fact]
        public void AnAddedInput_StopsRecording_WhenAReloadBringsOtherInputs()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            row.ExtraSources.Add(Added("Button 2"));
            row.ExtraSources[0].LineRecordCommand.Execute(null);
            SettingsManager.SlotMappingSets[0] = new MappingSet
            {
                Rows = { new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Kind = "Direct", Descriptor = "Button 3", DeviceGuid = DeviceGuid } } } },
            };
            Reload();
            Press(7);
            Assert.Equal(("Button 3", 0, ""), (row.SourceDescriptor, row.ExtraSources.Count, row.CombineMode));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>Another controller type, or a controller added or
        /// deleted, builds the rows again. The one that recorded is gone, and
        /// its recording with it.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RowsBuiltAgain_EndTheRecording(bool added)
        {
            var row = Row("ButtonA");
            if (added)
            {
                row.ExtraSources.Add(Added(""));
                row.ExtraSources[0].LineRecordCommand.Execute(null);
            }
            else row.ToggleRecordCommand.Execute(null);
            Assert.True(_recorder.IsRecording);
            _pad.RebuildMappings();
            Assert.False(_recorder.IsRecording);
            Assert.Null(_pad.CurrentRecordingTarget);
        }

        /// <summary>An input that an assistant gives the row.</summary>
        [Fact]
        public void AnInputFromAnAssistant_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            FromAnAssistant(new AssistantMappingEdit { Target = "ButtonA", Source = "Button 3" });
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>The other way that an assistant gives takes the pair's
        /// second line off the row, and a recording into that line ends with
        /// it. The press does not bring the line back.</summary>
        [Fact]
        public void TheOtherWayFromAnAssistant_EndsTheRecordingOfTheLineItReplaces()
        {
            var row = Row("LeftThumbAxisX");
            RecordPair(row, 1, 2);
            row.ExtraSources.Single().LineRecordCommand.Execute(null);
            FromAnAssistant(new AssistantMappingEdit { Target = "LeftThumbAxisX", NegativeSource = "Button 5" });
            Press(7);
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { "Button 1", "Button 5" }, Stored("LeftThumbAxisX").Select(s => s.Descriptor));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>An assistant that gives the row its first input writes
        /// that one alone. An added source, or a key of its mode, that waits
        /// for a press meanwhile takes it as before.</summary>
        [Theory]
        [InlineData("Direct")]
        [InlineData("Ramped")]
        [InlineData("InvertOnHold")]
        public void AnAddedSource_RecordsOn_WhenAnAssistantGivesTheRowItsFirstInput(string kind)
        {
            var row = Row("LeftThumbAxisX");
            row.LoadDescriptor("Button 1");
            row.ExtraSources.Add(Added(kind == "Ramped" ? "" : "Button 2", kind));
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            var line = row.ExtraSources[0];
            (kind switch { "Direct" => line.LineRecordCommand, "Ramped" => line.RecordParamDownCommand, _ => line.RecordParamModifierCommand }).Execute(null);
            FromAnAssistant(new AssistantMappingEdit { Target = "LeftThumbAxisX", Source = "Button 3" });
            Press(7);
            line = row.ExtraSources.Single();
            Assert.Equal(("Button 3", "Button 7"), (row.SourceDescriptor,
                kind switch { "Direct" => line.Descriptor, "Ramped" => line.ParamDown, _ => line.ParamModifier }));
            Assert.False(_recorder.IsRecording);
        }

        private void FromAnAssistant(AssistantMappingEdit edit)
        {
            SettingsManager.SlotOrders.Add(0, VirtualControllerType.PlayStation);
            try
            {
                var app = RuntimeHelpers.GetUninitializedObject(typeof(MainWindow).GetNestedType("WindowAssistantApp", BindingFlags.NonPublic));
                app.GetType().GetField("_w", Any).SetValue(app, _window);
                ((IAssistantApp)app).SetMappings(SettingsManager.SlotOrders.GetGlobalSlotNumber(0), new[] { edit });
            }
            finally { SettingsManager.SlotOrders.Remove(0, VirtualControllerType.PlayStation); }
        }

        [Fact]
        public void RowsClearedTogether_StayEmpty()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 3");
            row.ToggleRecordCommand.Execute(null);
            _pad.ClearMappingsCommand.Execute(null);
            Press(7);
            Assert.Equal("", row.SourceDescriptor);

            row.LoadDescriptor("Button 3");
            var source = Added("Button 4");
            row.ExtraSources.Add(source);
            source.ToggleRecordCommand.Execute(null);
            _pad.ClearMappingsCommand.Execute(null);
            Press(7);
            Assert.Empty(row.ExtraSources);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>Map All goes on with its next row after a pick in the row
        /// it stands at, as it does when the row's time runs out.</summary>
        [Fact]
        public void MapAll_GoesOnAfterAPick()
        {
            var row = Row("LeftThumbAxisX");
            WireMapAll(_pad);
            MapAllAt(_pad, row);
            Press(4);
            Assert.True(_pad.MapAllRecordingNeg);
            row.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            // The delay before the next row runs, and that row is not this
            // one again for its other direction.
            Assert.NotNull(typeof(PadViewModel).GetField("_mapAllDelayTimer", Any).GetValue(_pad));
            Assert.False(_pad.MapAllRecordingNeg);
            _pad.StopMapAll();
        }

        /// <summary>Map All asks a row for each of its directions once, the
        /// one that asks for up first as well, and then goes to the next
        /// row.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX")]
        [InlineData("LeftThumbAxisY")]
        public void MapAll_AsksForEachDirectionOnce(string target)
        {
            var row = Row(target);
            WireMapAll(_pad);
            MapAllAt(_pad, row);
            try
            {
                Press(4);
                if (!_recorder.IsRecording) NextOfMapAll();
                Assert.Same(row, _pad.Mappings[_pad.MapAllCurrentIndex]);
                Press(5);
                Assert.False(_recorder.IsRecording);
                Assert.Equal(new[] { "Button 4", "Button 5" }, Stored(target).Select(s => s.Descriptor).Order());
                NextOfMapAll();
                Assert.NotSame(row, _pad.Mappings[_pad.MapAllCurrentIndex]);
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>A row whose time runs out in Map All is done, at its second
        /// direction as at its first. What was recorded for it stays, the
        /// prompt names the next row, and the next press goes there.</summary>
        [Theory]
        [InlineData("ButtonA", false)]
        [InlineData("LeftThumbAxisX", false)]
        [InlineData("LeftThumbAxisX", true)]
        [InlineData("LeftThumbAxisY", false)]
        [InlineData("LeftThumbAxisY", true)]
        public void MapAll_GoesOnWhenARowsTimeRunsOut(string target, bool second)
        {
            var row = Row(target);
            var next = _pad.Mappings[_pad.Mappings.IndexOf(row) + 1];
            static string Held(MappingItem of) => string.Join(", ", SettingsManager.SlotMappingSets[0].Rows
                .Where(r => r.Target == of.TargetSettingName).SelectMany(r => r.Sources).Select(s => s.Descriptor + (s.Invert ? " inverted" : "")));
            // A row that is asked for up first stores that press inverted.
            static string First(MappingItem of, string press) => of.RecordsOppositeFirst ? press + " inverted" : press;
            string way = next.HasNegDirection ? $" ({next.WayOf(next.RecordsOppositeFirst).Arrow})" : "";
            WireMapAll(_pad);
            HearTheTimeLimit();
            MapAllAt(_pad, row);
            try
            {
                if (second)
                {
                    Press(4);
                    if (!_recorder.IsRecording) NextOfMapAll();
                    Assert.Contains(row.WayOf(!row.RecordsOppositeFirst).Arrow, _pad.MapAllPromptText);
                }
                Assert.True(_recorder.IsRecording);
                typeof(RecorderService).GetField("_recordingStartTime", Any).SetValue(_recorder, DateTime.UtcNow.AddMinutes(-1));
                Look();
                Assert.False(_recorder.IsRecording);
                NextOfMapAll();
                string asked = _pad.MapAllPromptText.Split("  ")[0];
                Press(5);
                Assert.Equal((string.Format(Strings.Instance.Pad_MapPrompt_Format, next.TargetLabel + way), second ? First(row, "Button 4") : "", First(next, "Button 5")),
                    (asked, Held(row), Held(next)));
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>A slider drives a stick both ways over its travel, as an
        /// axis does, so one move of it records the row, by Record and in Map
        /// All. The stick goes the way that was asked for at the end the
        /// slider was moved to, and the other way at the other end.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", false)]
        [InlineData("LeftThumbAxisX", true)]
        [InlineData("LeftThumbAxisY", false)]
        [InlineData("LeftThumbAxisY", true)]
        public void ASlider_RecordsAStickBothWays(string target, bool mapAll)
        {
            var row = Row(target);
            WireMapAll(_pad);
            if (mapAll) MapAllAt(_pad, row);
            else row.ToggleRecordCommand.Execute(null);
            try
            {
                Move(_device.InputState.Sliders, 65535);
                if (mapAll && !_recorder.IsRecording) NextOfMapAll();
                bool again = mapAll ? ReferenceEquals(row, _pad.Mappings[_pad.MapAllCurrentIndex]) : _recorder.IsRecording;
                // Whoever is asked for the other way moves the slider there.
                if (again) Move(_device.InputState.Sliders, 0);
                Assert.Equal((false, 1, "-100, 0, 100"), (again, Stored(target).Count, string.Join(", ", AlongTheSlider(() => LeftStick(target)))));
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>Every row that a slider drives both ways takes it as it
        /// takes an axis: one move, and the same sign.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation, "RightThumbAxisX")]
        [InlineData(VirtualControllerType.PlayStation, "RightThumbAxisY")]
        [InlineData(VirtualControllerType.Nintendo, "RawAxis0")]
        [InlineData(VirtualControllerType.Nintendo, "RawAxis1")]
        [InlineData(VirtualControllerType.Vr, "VrRStickX")]
        [InlineData(VirtualControllerType.Vr, "VrRStickY")]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmMouseX")]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmMouseY")]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScroll")]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmScrollH")]
        [InlineData(VirtualControllerType.Midi, "MidiCC0")]
        public void ASlider_RecordsARowAsAnAxisDoes(VirtualControllerType type, string target)
        {
            var row = RowOf(type, target);
            string Recorded(int[] input)
            {
                row.ToggleRecordCommand.Execute(null);
                Move(input, 65535);
                return string.Join(" + ", Stored(target).Select(s => s.Descriptor + (s.Invert ? " inverted" : ""))) + (_recorder.IsRecording ? ", asked again" : "");
            }
            string axis = Recorded(_device.InputState.Axis);
            Assert.Equal(axis.Replace("Axis", "Slider"), Recorded(_device.InputState.Sliders));
            int[] along = AlongTheSlider(target);
            Assert.Equal(new[] { -along[2], 0, Math.Sign(along[2]) * 100 }, along);
        }

        /// <summary>Motion Pitch, Yaw and Roll read a slider one way, from
        /// rest, and so ask for the other way. The slider on its way back is
        /// no answer to that. Another input is, and either of the two can come
        /// first.</summary>
        [Theory]
        [InlineData("MotionPitch", true)]
        [InlineData("MotionPitch", false)]
        [InlineData("MotionYaw", true)]
        [InlineData("MotionYaw", false)]
        [InlineData("MotionRoll", true)]
        [InlineData("MotionRoll", false)]
        public void AMotionRow_TakesASliderForOneWay(string target, bool sliderFirst)
        {
            var row = Row(target);
            row.ToggleRecordCommand.Execute(null);
            if (!sliderFirst) Press(5);
            Move(_device.InputState.Sliders, 65535);
            Move(_device.InputState.Sliders, 0);
            Assert.Equal(sliderFirst, _recorder.IsRecording);
            if (sliderFirst) Press(5);
            Assert.False(_recorder.IsRecording);
            // The row that asks for up first asks for its negative way.
            int way = sliderFirst == row.RecordsOppositeFirst ? -100 : 100;
            Assert.Equal(new[] { 0, way / 2, way }, AlongTheSlider(target));
            _device.InputState.Sliders[0] = 0;
            _device.InputState.Buttons[5] = true;
            Assert.Equal(-way, Reads(target));
        }

        /// <summary>A slider recorded over a pair is the row's only input, as
        /// an axis is: over two presses, and over the slider itself where it
        /// stands both ways and gives nothing. So it is on a Motion row, which
        /// goes on to ask for the other way.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", false)]
        [InlineData("LeftThumbAxisX", true)]
        [InlineData("MotionPitch", true)]
        [InlineData("MotionYaw", true)]
        public void ASliderRecordedOverAPair_IsTheRowsOnlyInput(string target, bool sliderTwice)
        {
            var row = Row(target);
            RecordPair(row, 1, 2);
            if (sliderTwice)
            {
                row.LoadDescriptor("Slider 0");
                row.ExtraSources.Single().Descriptor = "Slider 0";
                new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
                Assert.Equal(new[] { 0, 0, 0 }, AlongTheSlider(target));
            }
            row.ToggleRecordCommand.Execute(null);
            Move(_device.InputState.Sliders, 65535);
            Assert.Equal("Slider 0", string.Join(" + ", Stored(target).Select(s => s.Descriptor)));
            Assert.Equal(100, Math.Abs(AlongTheSlider(target)[2]));
        }

        /// <summary>An axis or a slider that answers a stick's second
        /// direction in Map All takes the row over, both ways, and Map All
        /// goes on with the next one.</summary>
        [Theory]
        [InlineData("Axis 0")]
        [InlineData("Slider 0")]
        public void MapAll_GoesOnAfterAnAxisForTheSecondDirection(string input)
        {
            var row = Row("LeftThumbAxisX");
            WireMapAll(_pad);
            MapAllAt(_pad, row);
            try
            {
                Press(4);
                Move(input == "Axis 0" ? _device.InputState.Axis : _device.InputState.Sliders, 65535);
                Assert.Equal(input, Stored("LeftThumbAxisX").Single().Descriptor);
                NextOfMapAll();
                Assert.Same(_pad.Mappings[_pad.Mappings.IndexOf(row) + 1], _pad.Mappings[_pad.MapAllCurrentIndex]);
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>Map All goes on after half a second. A pedal, a pitch
        /// wheel, a trigger, a stick or a slider held longer than that is away
        /// from its rest as the next row records, and its way back is no press
        /// for that row. The next press of the same input is. So it is after a
        /// row that another input answered meanwhile, and after one whose time
        /// ran out.</summary>
        [Theory]
        [InlineData("Midi CC 64", 0, 127)]
        [InlineData("Midi CC 11", 0, 72)]
        [InlineData("Midi Pitch Bend", 32768, 65535)]
        [InlineData("Axis 5", 0, 65535)]
        [InlineData("Axis 3", 32768, 65535)]
        [InlineData("Slider 0", 0, 65535)]
        public void MapAll_TakesNoWayBackForAPress(string input, int rest, int pressed)
        {
            var state = _device.InputState;
            state.Midi = new MidiInputState();
            int number = int.TryParse(input.Split(' ')[^1], out int n) ? n : 0;
            void To(int value)
            {
                // A pedal passes the middle of its way on its way.
                foreach (int at in new[] { (state.Midi.Cc[number] + value) / 3, value })
                {
                    if (input.StartsWith("Midi CC", StringComparison.Ordinal)) state.Midi.Cc[number] = (byte)at;
                    else if (input == "Midi Pitch Bend") state.Midi.PitchBend = value;
                    else (input[0] == 'A' ? state.Axis : state.Sliders)[number] = value;
                    Look();
                }
                for (int i = 0; i < 12; i++) Look();
            }
            string Taken(int row) => SettingsManager.SlotMappingSets[0].Rows
                .SingleOrDefault(r => r.Target == _pad.Mappings[row].TargetSettingName)?.Sources.SingleOrDefault()?.Descriptor ?? "";
            int first = _pad.Mappings.IndexOf(Row("ButtonA"));
            To(rest);
            WireMapAll(_pad);
            HearTheTimeLimit();
            MapAllAt(_pad, _pad.Mappings[first]);
            try
            {
                To(pressed);
                Assert.Equal(input, Taken(first));

                NextOfMapAll();
                To(rest);
                Assert.Equal((true, ""), (_recorder.IsRecording, Taken(first + 1)));
                To(pressed);
                Assert.Equal((false, input), (_recorder.IsRecording, Taken(first + 1)));

                NextOfMapAll();
                Press(4);
                Assert.Equal((false, "Button 4"), (_recorder.IsRecording, Taken(first + 2)));

                NextOfMapAll();
                Look();
                typeof(RecorderService).GetField("_recordingStartTime", Any).SetValue(_recorder, DateTime.UtcNow.AddMinutes(-1));
                Look();
                Assert.Equal((false, ""), (_recorder.IsRecording, Taken(first + 3)));

                NextOfMapAll();
                To(rest);
                Assert.Equal((true, ""), (_recorder.IsRecording, Taken(first + 4)));
                To(pressed);
                Assert.Equal((false, input), (_recorder.IsRecording, Taken(first + 4)));
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>A stick held into the next row of Map All and pushed
        /// straight to its other side is a press for that row, of the side it
        /// is pushed to.</summary>
        [Fact]
        public void MapAll_TakesTheOtherSideOfAStickHeldIntoTheRow()
        {
            var (row, next) = (Row("ButtonA"), Row("ButtonB"));
            WireMapAll(_pad);
            MapAllAt(_pad, row);
            try
            {
                Move(_device.InputState.Axis, 65535, 3);
                NextOfMapAll();
                Move(_device.InputState.Axis, 0, 3);
                Assert.False(_recorder.IsRecording);
                Assert.Equal(("HAxis 3", "IHAxis 3"), (row.SourceDescriptor, next.SourceDescriptor));
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>A button's pressure is an axis of its own. It is let go
        /// with the button, which is no press for the next row
        /// either.</summary>
        [Fact]
        public void MapAll_TakesNoPressureOfAButtonHeldIntoTheRow()
        {
            var state = _device.InputState;
            state.Axis[7] = 0;
            WireMapAll(_pad);
            MapAllAt(_pad, Row("ButtonA"));
            try
            {
                Look();
                (state.Buttons[4], state.Axis[7]) = (true, 65535);
                Look();
                Assert.Equal("Button 4", Row("ButtonA").SourceDescriptor);
                NextOfMapAll();
                Look();
                (state.Buttons[4], state.Axis[7]) = (false, 0);
                for (int i = 0; i < 6; i++) Look();
                Assert.Equal((true, ""), (_recorder.IsRecording, Row("ButtonB").SourceDescriptor));
                Press(5);
                Assert.Equal((false, "Button 5"), (_recorder.IsRecording, Row("ButtonB").SourceDescriptor));
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>An endless knob stands at the last step it sent, which is
        /// no press that is held. Each row of Map All takes its next step, the
        /// same way or the other.</summary>
        [Fact]
        public void MapAll_TakesAStepOfAnEndlessKnobForEachRow()
        {
            var midi = _device.InputState.Midi = new MidiInputState();
            WireMapAll(_pad);
            int first = _pad.Mappings.IndexOf(Row("ButtonA"));
            MapAllAt(_pad, _pad.Mappings[first]);
            try
            {
                foreach (var (value, step) in new[] { (65, "Up"), (65, "Up"), (63, "Down"), (65, "Up"), (62, "Down") })
                {
                    Look();
                    (midi.Cc[7], midi.CcUp[7], midi.CcDown[7]) = ((byte)value, value > 64, value < 64);
                    Look();
                    midi.CcUp[7] = midi.CcDown[7] = false;
                    for (int i = 0; i < 12; i++) Look();
                    Assert.Equal((false, "Midi CC 7 " + step), (_recorder.IsRecording, _pad.Mappings[first++].SourceDescriptor));
                    NextOfMapAll();
                }
            }
            finally { _pad.StopMapAll(); }
        }

        /// <summary>The On-Screen Keyboard's Map All asks for its next control
        /// as a press ends, which is while a trigger or a pedal is still on its
        /// way back. The rest of that way is no press for the next control. The
        /// same input pressed again is, and so is a button of a combination
        /// that was held into the control.</summary>
        [Theory]
        [InlineData("Axis 5", "Gamepad RightTrigger", "")]
        [InlineData("Midi CC 64", "Midi CC 64", "")]
        [InlineData("Button 4", "Gamepad LeftShoulder", "Gamepad RightShoulder")]
        public void TheKeyboardsMapAll_TakesNoWayBackForAPress(string input, string first, string second)
        {
            _device.CapType = InputDeviceType.Gamepad;
            var state = _device.InputState;
            state.Midi = new MidiInputState();
            state.Axis[5] = 0;
            // A press ends at 35 percent of the way.
            void To(int percent)
            {
                if (input == "Axis 5") state.Axis[5] = 65535 * percent / 100;
                else if (input == "Midi CC 64") state.Midi.Cc[64] = (byte)(127 * percent / 100);
                else state.Buttons[4] = percent == 100;
                for (int i = 0; i < 6; i++) Look();
                state.Buttons[5] = second != "" && percent == 100;
                for (int i = 0; i < 6; i++) Look();
            }
            var keyboard = KeyboardMapAllAt(KeyboardControlAction.SteerUp);
            var rows = keyboard.KeyboardControlRows;
            (string, string) Taken(int row) => (rows[row].Input.Descriptor, rows[row].Input.AndDescriptor);
            To(100);
            To(34);
            To(0);
            Assert.Equal((first, second), Taken(0));
            Assert.Same(rows[1], keyboard.RecordingKeyboardRow);
            Press(second == "" ? 3 : 5);
            Assert.Equal((second == "" ? "Gamepad ButtonY" : second, ""), Taken(1));
            To(100);
            To(0);
            Assert.Equal((first, second), Taken(2));
            Assert.Same(rows[3], keyboard.RecordingKeyboardRow);
        }

        /// <summary>A pointer's X takes a stick as it is pushed, so its Y is
        /// asked for while the stick is out. The stick's way back is no answer
        /// for the Y.</summary>
        [Fact]
        public void TheKeyboardsMapAll_TakesNoWayBackForAPointersOtherAxis()
        {
            var axis = _device.InputState.Axis;
            var keyboard = KeyboardMapAllAt(KeyboardControlAction.Pointer1X);
            var rows = keyboard.KeyboardControlRows;
            int x = rows.IndexOf(keyboard.RecordingKeyboardRow);
            Move(axis, 65535, 0);
            Move(axis, 32768, 0);
            Assert.Same(rows[x + 1], keyboard.RecordingKeyboardRow);
            Move(axis, 0, 1);
            Assert.Equal(("Axis 0", "Axis 1"), (rows[x].Input.Descriptor, rows[x + 1].Input.Descriptor));
        }

        /// <summary>Map All of an On-Screen Keyboard as it comes to a control,
        /// run as the window runs it.</summary>
        private MenuEditorItem KeyboardMapAllAt(KeyboardControlAction control)
        {
            var keyboard = new MenuEditorItem(KeyboardMenuDefaults.Create(2, "Keyboard"));
            _pad.Menus.Add(keyboard);
            _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
            var row = keyboard.KeyboardControlRows.Single(r => r.Action == control);
            typeof(MainWindow).GetMethod("RecordKeyboardRow", Any).Invoke(_window, new object[] { _pad, keyboard, row, true });
            return keyboard;
        }

        /// <summary>A gamepad's trigger answers a Motion row as a slider does:
        /// the row reads it one way, from rest, and asks for the other way. The
        /// trigger let go is no answer to that. Another input is, and either of
        /// the two can come first and keeps its place.</summary>
        [Theory]
        [InlineData("MotionPitch", 5, true)]
        [InlineData("MotionPitch", 2, false)]
        [InlineData("MotionYaw", 5, true)]
        [InlineData("MotionYaw", 2, false)]
        [InlineData("MotionRoll", 5, true)]
        [InlineData("MotionRoll", 2, false)]
        public void AMotionRow_TakesATriggerForOneWay(string target, int trigger, bool triggerFirst)
        {
            _device.CapType = InputDeviceType.Gamepad;
            var state = _device.InputState;
            state.Axis[2] = state.Axis[5] = 0;
            int[] Along() => new[] { 0, 32768, 65535, 0 }.Select(at => { state.Axis[trigger] = at; return Reads(target); }).ToArray();
            var row = Row(target);
            row.ToggleRecordCommand.Execute(null);
            if (!triggerFirst) Press(6);
            Move(state.Axis, 65535, trigger);
            Move(state.Axis, 0, trigger);
            Assert.Equal(triggerFirst, _recorder.IsRecording);
            if (triggerFirst) Press(6);
            Assert.False(_recorder.IsRecording);
            Assert.Equal(new[] { "Axis " + trigger, "Button 6" }, Stored(target).Select(s => s.Descriptor).Order());
            // The row that asks for up first asks for its negative way.
            int way = triggerFirst == row.RecordsOppositeFirst ? -100 : 100;
            Assert.Equal(new[] { 0, way / 2, way, 0 }, Along());
            state.Buttons[6] = true;
            Assert.Equal(-way, Reads(target));
        }

        /// <summary>A stick answers a Motion row for both ways, on its own and
        /// over a pair.</summary>
        [Theory]
        [InlineData("MotionPitch", false)]
        [InlineData("MotionYaw", false)]
        [InlineData("MotionPitch", true)]
        [InlineData("MotionYaw", true)]
        public void AMotionRow_TakesAStickBothWays(string target, bool overAPair)
        {
            _device.CapType = InputDeviceType.Gamepad;
            var state = _device.InputState;
            state.Axis[2] = state.Axis[5] = 0;
            var row = Row(target);
            if (overAPair) RecordPair(row, 1, 6);
            row.ToggleRecordCommand.Execute(null);
            Move(state.Axis, 65535, 3);
            Assert.False(_recorder.IsRecording);
            Assert.Equal("Axis 3", Stored(target).Single().Descriptor);
        }

        /// <summary>A trigger recorded over a pair takes the place of one half
        /// and the next press that of the other. Where the row held the trigger
        /// both ways, which gives nothing, the trigger recorded is its only
        /// input until then.</summary>
        [Theory]
        [InlineData("MotionPitch", false)]
        [InlineData("MotionYaw", false)]
        [InlineData("MotionPitch", true)]
        [InlineData("MotionYaw", true)]
        public void ATriggerRecordedOverAPair_TakesThePlaceOfOneHalf(string target, bool triggerTwice)
        {
            _device.CapType = InputDeviceType.Gamepad;
            var state = _device.InputState;
            state.Axis[2] = state.Axis[5] = 0;
            var row = Row(target);
            RecordPair(row, 1, 6);
            if (triggerTwice)
            {
                row.LoadDescriptor("Axis 5");
                row.ExtraSources.Single().Descriptor = "Axis 5";
                new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            }
            row.ToggleRecordCommand.Execute(null);
            Move(state.Axis, 65535, 5);
            Assert.True(_recorder.IsRecording);
            if (triggerTwice) Assert.Equal("Axis 5", string.Join(" + ", Stored(target).Select(s => s.Descriptor)));
            if (triggerTwice) Assert.Equal(100, Math.Abs(Reads(target)));
            Move(state.Axis, 0, 5);
            Press(7);
            Assert.False(_recorder.IsRecording);
            Assert.Equal(new[] { "Axis 5", "Button 7" }, Stored(target).Select(s => s.Descriptor).Order());
        }

        /// <summary>A press and a trigger, or a press and a slider, are a pair
        /// on a Motion row, whichever of the two the row holds first. Two
        /// presses recorded over it are the row's only inputs, and so are two
        /// that an assistant gives.</summary>
        [Theory]
        [InlineData("MotionPitch", "Axis 5", false)]
        [InlineData("MotionPitch", "Axis 5", true)]
        [InlineData("MotionPitch", "Slider 0", false)]
        [InlineData("MotionPitch", "Slider 0", true)]
        [InlineData("MotionYaw", "Axis 5", false)]
        [InlineData("MotionYaw", "Axis 5", true)]
        [InlineData("MotionYaw", "Slider 0", false)]
        [InlineData("MotionYaw", "Slider 0", true)]
        public void APressAndATriggerOnAMotionRow_AreReplacedAsAPair(string target, string oneWay, bool pressFirst)
        {
            _device.CapType = InputDeviceType.Gamepad;
            var state = _device.InputState;
            state.Axis[2] = state.Axis[5] = 0;
            var row = Row(target);
            void Answer(string input)
            {
                if (input.StartsWith("Button ", StringComparison.Ordinal)) { Press(input); return; }
                int[] from = input[0] == 'A' ? state.Axis : state.Sliders;
                int index = input[^1] - '0';
                Move(from, 65535, index);
                Move(from, 0, index);
            }
            void Mixed()
            {
                row.ToggleRecordCommand.Execute(null);
                Answer(pressFirst ? "Button 6" : oneWay);
                Answer(pressFirst ? oneWay : "Button 6");
                Assert.False(_recorder.IsRecording);
                Assert.Equal(new[] { oneWay, "Button 6" }.Order(), Stored(target).Select(s => s.Descriptor).Order());
            }
            Mixed();
            RecordPair(row, 1, 2);
            Assert.Equal(new[] { "Button 1", "Button 2" }, Stored(target).Select(s => s.Descriptor).Order());

            Mixed();
            FromAnAssistant(new AssistantMappingEdit { Target = target, Source = "Button 3", NegativeSource = "Button 4" });
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { "Button 3", "Button 4" }, Stored(target).Select(s => s.Descriptor));
        }

        /// <summary>Moves one of the device's axes or sliders and holds it
        /// there until the recorder takes it.</summary>
        private void Move(int[] input, int to, int index = 0)
        {
            Look();
            input[index] = to;
            for (int i = 0; i < 5; i++) Look();
        }

        /// <summary>What a reading gives with the slider at its bottom, in its
        /// middle and at its top. The slider goes back to where it
        /// stood.</summary>
        private int[] AlongTheSlider(Func<int> read)
        {
            int[] sliders = _device.InputState.Sliders;
            int stood = sliders[0];
            var along = new[] { 0, 32768, 65535 }.Select(at => { sliders[0] = at; return read(); }).ToArray();
            sliders[0] = stood;
            return along;
        }

        private int[] AlongTheSlider(string target) => AlongTheSlider(() => Reads(target));

        /// <summary>What the stored row gives in percent, with the program's
        /// rule for what rests at zero, which a Motion row asks.</summary>
        private int Reads(string target)
        {
            var rests = SourceCoercion.SourceRestsAtZeroProvider;
            SourceCoercion.SourceRestsAtZeroProvider = InputManager.SourceRestsAtZero;
            InputManager.EndDeviceStateMemo();
            try
            {
                Assert.True(InputManager.TryEvaluateMappingSetBipolarAxis(_device.InputState, SettingsManager.SlotMappingSets[0], DeviceGuid, 0, target, out short value));
                return (int)Math.Round(value / 327.67);
            }
            finally
            {
                InputManager.EndDeviceStateMemo();
                SourceCoercion.SourceRestsAtZeroProvider = rests;
            }
        }

        /// <summary>Where the left stick of the virtual controller stands in
        /// percent, right and up positive.</summary>
        private int LeftStick(string target)
        {
            var map = typeof(InputManager).GetMethod("MapInputToGamepadFromMappingSet", BindingFlags.Static | BindingFlags.NonPublic);
            InputManager.EndDeviceStateMemo();
            var pad = (Gamepad)map.Invoke(null, new object[] { _device.InputState, SettingsManager.SlotMappingSets[0], DeviceGuid, new PadSetting(), 0, null });
            InputManager.EndDeviceStateMemo();
            return (int)Math.Round((target == "LeftThumbAxisX" ? pad.ThumbLX : pad.ThumbLY) / 327.67);
        }

        /// <summary>The short rest between two prompts of Map All is
        /// over.</summary>
        private void NextOfMapAll()
        {
            var field = typeof(PadViewModel).GetField("_mapAllDelayTimer", Any);
            var timer = (System.Windows.Threading.DispatcherTimer)field.GetValue(_pad);
            Assert.NotNull(timer);
            var tick = (EventHandler)typeof(System.Windows.Threading.DispatcherTimer).GetField("Tick", Any).GetValue(timer);
            tick(timer, EventArgs.Empty);
        }

        /// <summary>The line at the bottom names the direction the recorder
        /// waits for, for as long as it waits.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Left")]
        [InlineData("LeftThumbAxisY", "Down")]
        public void TheSecondPrompt_StaysWhileItWaits(string target, string way)
        {
            var row = Row(target);
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_recorder.IsRecording);
            Assert.Equal(Prompt(row, way), _vm.StatusText);
        }

        /// <summary>A stick's axis whose recording was stopped, or that gave
        /// way to another row's, takes no press of that other row.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AStoppedAxis_TakesNoPressOfAnotherRow(bool stopped)
        {
            var axis = Row("LeftThumbAxisY");
            axis.LoadDescriptor("Axis 1");
            axis.ToggleRecordCommand.Execute(null);
            if (stopped) axis.ToggleRecordCommand.Execute(null);
            var button = Row("ButtonA");
            button.ToggleRecordCommand.Execute(null);
            Press(7);
            Assert.Equal("Button 7", button.SourceDescriptor);
            Assert.Equal("Axis 1", axis.SourceDescriptor);
            Assert.Empty(axis.ExtraSources);
        }

        /// <summary>The pickers beside the rows, each with a Record button of
        /// its own that the window toggles: a pick and a reset end what it
        /// began.</summary>
        [Theory]
        [InlineData("GyroAimEngage", "ResetGyroAimEngageButtonCommand", "ResetGyroEngageCardCommand")]
        [InlineData("LeftTriggerRouteActivator", "ResetLeftTriggerRouteActivatorCommand", "ResetTriggerRouteCardCommand")]
        [InlineData("RightTriggerRouteActivator", "ResetRightTriggerRouteActivatorCommand", "ResetTriggerRouteCardCommand")]
        [InlineData("MouseGestureCustomEngage", "ResetMouseGestureCustomEngageCommand", "ResetMouseGesturesCardCommand")]
        [InlineData("MirrorEngage", "ResetMirrorEngageInputCommand", "ResetSoundOutputAllCommand")]
        public void APickerWithItsOwnRecord_KeepsThePick_AndTheReset(string name, string reset, string resetCard)
        {
            _pad.SelectedMappedDevice = _pad.MappedDevices[0];
            foreach (int button in new[] { 3, 7 }) _pad.SlotAvailableInputs.Add(Choice(button));
            var flag = typeof(PadViewModel).GetProperty(name + "Recording");
            var picked = typeof(PadViewModel).GetProperty(name + "SelectedInput");
            typeof(PadViewModel).GetEvent(name + "RecordRequested").AddEventHandler(_pad, new EventHandler((_, _) =>
            {
                bool on = (bool)flag.GetValue(_pad);
                flag.SetValue(_pad, !on);
                if (on) _recorder.CancelRecording();
                else _recorder.StartRecordingFreeform(0, (guid, descriptor) =>
                {
                    flag.SetValue(_pad, false);
                    picked.SetValue(_pad, new InputChoice { Descriptor = descriptor, DeviceGuid = guid });
                });
            }));
            void Record() => typeof(PadViewModel).GetMethod("Fire" + name + "Record").Invoke(_pad, null);
            string Read() => ((InputChoice)picked.GetValue(_pad))?.Descriptor;

            // The recorder's own result is taken.
            Record();
            Press(7);
            Assert.Equal("Button 7", Read());

            Record();
            Assert.True(_recorder.IsRecording);
            picked.SetValue(_pad, Choice(3));
            Press(7);
            Assert.Equal("Button 3", Read());
            Assert.False((bool)flag.GetValue(_pad));

            foreach (string command in new[] { reset, resetCard })
            {
                Record();
                ((System.Windows.Input.ICommand)typeof(PadViewModel).GetProperty(command).GetValue(_pad)).Execute(null);
                Press(7);
                Assert.Null(Read());
            }
        }

        /// <summary>Another recording takes the recorder from a Record button
        /// beside a picker, on another controller too. The button shows Record
        /// again, so a press there starts its own and ends no other.</summary>
        [Theory]
        [InlineData("GyroAimEngage")]
        [InlineData("LeftTriggerRouteActivator")]
        [InlineData("RightTriggerRouteActivator")]
        [InlineData("MouseGestureCustomEngage")]
        [InlineData("MirrorEngage")]
        public void ARecordButtonBesideAPicker_ShowsRecordAgain_WhenAnotherRecordingStarts(string name)
        {
            // As the window wires them.
            _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
            var other = _vm.Pads[1];
            other.MappedDevices.Add(_pad.MappedDevices[0]);
            var flag = typeof(PadViewModel).GetProperty(name + "Recording");
            bool Shows(PadViewModel pad) => (bool)flag.GetValue(pad);
            void Record(PadViewModel pad)
            {
                _recorder.StartRecordingFreeform(pad.PadIndex, (_, _) => flag.SetValue(pad, false));
                flag.SetValue(pad, _recorder.IsRecording);
            }

            Record(other);
            Assert.True(Shows(other));
            Record(_pad);
            Assert.Equal((false, true), (Shows(other), Shows(_pad)));

            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            Assert.False(Shows(_pad));
            Press(7);
            Assert.Equal("Button 7", row.SourceDescriptor);

            // The window's own handler has this order: the start cancels the
            // recording before it, which clears every state.
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            int at = window.IndexOf($"pad.{name}RecordRequested += (s, e) =>", StringComparison.Ordinal);
            string handler = window.Substring(at, window.IndexOf("                };", at, StringComparison.Ordinal) - at);
            Assert.True(handler.IndexOf($"pvm.{name}Recording = _recorderService.IsRecording;", StringComparison.Ordinal)
                > handler.IndexOf("_recorderService.StartRecordingFreeform(", StringComparison.Ordinal));
            Assert.DoesNotContain($"pvm.{name}Recording = true;", handler);
        }

        /// <summary>A row gives way to a Record button beside a picker: a
        /// mode's row leaves its Stop, its mark leaves the picture, and Map
        /// All ends.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARow_ShowsRecordAgain_WhenAButtonBesideAPickerStarts(bool mapAll)
        {
            WireMapAll(_pad);
            var row = Row("LeftThumbAxisX");
            row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            if (mapAll) MapAllAt(_pad, row);
            else row.ToggleRecordCommand.Execute(null);
            Assert.True(row.IsRecording);
            Assert.NotNull(_pad.CurrentRecordingTarget);

            string taken = null;
            _recorder.StartRecordingFreeform(0, (_, descriptor) => taken = descriptor);
            Assert.False(row.IsRecording);
            Assert.False(_pad.IsMapAllActive);
            Assert.Null(_pad.CurrentRecordingTarget);
            Press(7);
            Assert.Equal("Button 7", taken);
            Assert.Equal("", row.PrimaryKindSource.ParamUp ?? "");
        }

        /// <summary>Record, on whatever button, ends a recording that runs
        /// with all it shows: the mark of its row and its picture, the keys of
        /// its mode and Map All.</summary>
        [Theory]
        [InlineData("a row")]
        [InlineData("a mode")]
        [InlineData("the picture")]
        [InlineData("Map All")]
        public void ARecording_LeavesItsStop_WhenAnotherBegins(string first)
        {
            WireMapAll(_pad);
            var other = Second(withTheDevice: true);
            var mode = Row("LeftThumbAxisX");
            mode.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            MappingItem Others(string target) => other.Mappings.Single(m => m.TargetSettingName == target);
            Others("ButtonA").LoadDescriptor("Button 1");
            Others("ButtonA").ExtraSources.Add(Added("Button 2"));
            Others("LeftTrigger").LoadDescriptor("Axis 2");
            Others("LeftTrigger").ExtraSources.Add(Added("", "Ramped"));
            var begins = new (string Button, Action Click)[]
            {
                ("a row", () => Others("ButtonB").ToggleRecordCommand.Execute(null)),
                ("an added input", () => Others("ButtonA").ExtraSources[0].LineRecordCommand.Execute(null)),
                ("the keys of an added input", () => Others("LeftTrigger").ExtraSources[0].LineRecordCommand.Execute(null)),
                ("one key", () => Others("LeftTrigger").ExtraSources[0].RecordParamDownCommand.Execute(null)),
                ("the picture", () => OnPicture("ButtonB")),
                ("a cell", () => OnCell(Others("ButtonA"))),
                ("Map All", () => other.MapAllCommand.Execute(null)),
                ("an added input of the same controller", () =>
                {
                    Row("ButtonB").ExtraSources.Add(Added("Button 2"));
                    Row("ButtonB").ExtraSources[^1].LineRecordCommand.Execute(null);
                }),
            };
            var left = new List<string>();
            foreach (var (button, click) in begins)
            {
                _vm.SelectedNavTag = "Pad1";
                switch (first)
                {
                    case "a row": Row("ButtonX").ToggleRecordCommand.Execute(null); break;
                    case "a mode": mode.ToggleRecordCommand.Execute(null); break;
                    case "the picture": OnPicture("ButtonX"); break;
                    default: MapAllAt(_pad, Row("ButtonX")); break;
                }
                Assert.NotNull(_pad.CurrentRecordingTarget);
                _vm.SelectedNavTag = "Pad2";
                click();
                Assert.True(_recorder.IsRecording, button);
                if ((_pad.CurrentRecordingTarget, _pad.IsMapAllActive, mode.IsRecording) != (null, false, false))
                    left.Add($"{first} after {button}: {_pad.CurrentRecordingTarget}, {_pad.IsMapAllActive}, {mode.IsRecording}");
                other.StopMapAll();
                _pad.StopMapAll();
                Assert.False(_recorder.IsRecording);
            }
            Assert.True(left.Count == 0, string.Join(Environment.NewLine, left));
        }

        /// <summary>A click on the cell of an added input that records stops
        /// it, as its own Record does.</summary>
        [Fact]
        public void ACellOfTheInputThatRecords_StopsIt()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            OnCell(row);
            Assert.True(_recorder.IsRecording);
            Assert.True(row.IsRowRecording);
            OnCell(row);
            Assert.False(_recorder.IsRecording);
            Assert.False(row.IsRowRecording);
        }

        /// <summary>One recorder runs at a time: a row's, a button's beside a
        /// picker, a macro's trigger, a letter of its formula, the axis of its
        /// step, a profile's shortcut and a plugin's input. Two at once would
        /// write one press twice.</summary>
        [Fact]
        public void OneRecorderRunsAtATime() => DialogTestHost.Run(() =>
        {
            _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
            var service = Service();
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, new InputManager());
            Set("_inputService", service);
            var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
            var letter = new MacroExpressionVariable();
            var step = new MacroAction { Type = MacroActionType.SystemVolume };
            macro.TriggerExpressionVariables.Add(letter);
            macro.Actions.Add(step);
            typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
            var shortcut = new ProfileShortcutViewModel(new GlobalMacroData(), null, null);
            var page = RuntimeHelpers.GetUninitializedObject(typeof(ProfilesPage));
            var row = Row("ButtonA");
            var source = PluginInputPick.Source;
            PluginInputPick.Source = () => new[] { (_device.InstanceGuid, _device.InputState) };
            try
            {
                var recorders = new (string Name, Action Toggle, Func<bool> On)[]
                {
                    ("a row", () => row.ToggleRecordCommand.Execute(null), () => row.IsRecording),
                    ("a picker's button", () =>
                    {
                        if (_pad.GyroAimEngageRecording) { _recorder.CancelRecording(); return; }
                        _recorder.StartRecordingFreeform(0, (_, _) => _pad.GyroAimEngageRecording = false);
                        _pad.GyroAimEngageRecording = _recorder.IsRecording;
                    }, () => _pad.GyroAimEngageRecording),
                    ("a trigger", () => macro.RecordTriggerCommand.Execute(null), () => macro.IsRecordingTrigger),
                    ("a letter", () => letter.RecordCommand.Execute(null), () => letter.IsRecording),
                    ("a step's axis", () => step.RecordSourceCommand.Execute(null), () => step.IsRecordingSource),
                    ("a shortcut", () => typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any)
                        .Invoke(page, new object[] { new Border { DataContext = shortcut }, null }), () => shortcut.IsRecording),
                    ("a plugin's input", () =>
                    {
                        if (PluginInputPick.Listening) PluginInputPick.Cancel();
                        else PluginInputPick.Start(null, null);
                    }, () => PluginInputPick.Listening),
                };
                string On() => string.Join(" and ", recorders.Where(r => r.On()).Select(r => r.Name));
                var both = new List<string>();
                foreach (var before in recorders)
                    foreach (var after in recorders.Where(r => r.Name != before.Name))
                    {
                        before.Toggle();
                        Assert.Equal(before.Name, On());
                        after.Toggle();
                        if (On() != after.Name) both.Add($"{after.Name} after {before.Name}: {On()}");
                        foreach (var running in recorders.Where(r => r.On()).ToArray()) running.Toggle();
                        Assert.Equal("", On());
                        Assert.False(_recorder.IsRecording);
                    }
                Assert.True(both.Count == 0, string.Join(Environment.NewLine, both));
            }
            finally
            {
                PluginInputPick.Cancel();
                PluginInputPick.Source = source;
            }
        });

        /// <summary>Reset beside a menu's opener ends the recording of the
        /// opener and of the two axes of a custom one, which it writes
        /// too.</summary>
        [Theory]
        [InlineData(MenuEditorItem.MenuRecordTarget.Host)]
        [InlineData(MenuEditorItem.MenuRecordTarget.CustomX)]
        [InlineData(MenuEditorItem.MenuRecordTarget.CustomY)]
        public void TheResetOfAMenusOpener_StaysAtTheNextPress(MenuEditorItem.MenuRecordTarget target)
        {
            _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
            var menu = new MenuEditorItem(new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HostDescriptor = "Custom" });
            _pad.Menus.Add(menu);
            menu.BeginRecordAfterStart(target, () =>
            {
                _recorder.StartRecordingFreeform(0, (_, descriptor) => menu.TryApplyRecorded(target, descriptor));
                return _recorder.IsRecording;
            });
            Assert.True(menu.HostRecording);
            menu.ResetHostCommand.Execute(null);
            Assert.False(menu.HostRecording);
            Look();
            _device.InputState.Axis[0] = 65535;
            for (int look = 0; look < 10; look++) Look();
            Assert.Equal(("Gamepad RightStick", "", ""), (menu.Entry.HostDescriptor, menu.Entry.CustomXDescriptor, menu.Entry.CustomYDescriptor));
        }

        /// <summary>A menu's opener and its controls, and a row of Opens With
        /// or of a keyboard.</summary>
        [Fact]
        public void AMenusInputs_KeepThePick_AndTheReset()
        {
            var before = PadPage.Recorder;
            PadPage.Recorder = _recorder;
            try
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var menu = new MenuEditorItem(new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HostDescriptor = "Custom" });
                _pad.Menus.Add(menu);
                void Record(MenuEditorItem.MenuRecordTarget target) => menu.BeginRecordAfterStart(target, () =>
                {
                    _recorder.StartRecordingFreeform(0, (_, descriptor) =>
                    {
                        menu.HostRecording = false;
                        menu.TryApplyRecorded(target, descriptor);
                    });
                    return _recorder.IsRecording;
                });

                Record(MenuEditorItem.MenuRecordTarget.Click);
                Press(7);
                Assert.Equal("Button 7", menu.ClickSelected);

                Record(MenuEditorItem.MenuRecordTarget.Click);
                menu.ClickSelected = "Button 3";
                Press(7);
                Assert.Equal("Button 3", menu.ClickSelected);
                Record(MenuEditorItem.MenuRecordTarget.Click);
                menu.ResetClickCommand.Execute(null);
                Press(7);
                Assert.Equal("", menu.ClickSelected);

                Record(MenuEditorItem.MenuRecordTarget.Host);
                menu.SelectedHost = menu.HostOptions.First(h => h.Descriptor == "Gamepad LeftStick");
                Assert.False(menu.HostRecording);
                Assert.False(_recorder.IsRecording);

                menu.Entry.Kind = MenuKind.Hotbar;
                Record(MenuEditorItem.MenuRecordTarget.HotbarNext);
                menu.HotbarNextSelected = "Button 3";
                Press(7);
                Assert.Equal("Button 3", menu.HotbarNextSelected);

                var keyboard = new MenuEditorItem(KeyboardMenuDefaults.Create(2, "Keyboard")) { InputChoicesProvider = () => new[] { Choice(3) } };
                _pad.Menus.Add(keyboard);
                var row = keyboard.KeyboardControlRows.First(k => !k.RecordsAnAxis);
                void RecordRow()
                {
                    _recorder.StartRecordingPress(0, press =>
                    {
                        keyboard.RecordingKeyboardRow = null;
                        keyboard.TryApplyKeyboardPress(row, press);
                    });
                    keyboard.RecordingKeyboardRow = row;
                }
                RecordRow();
                Press(7);
                Assert.Equal("Button 7", row.Input.Descriptor);
                RecordRow();
                row.ResetInputCommand.Execute(null);
                Assert.False(row.IsRecording);
                Press(7);
                Assert.Equal(row.Default.Descriptor, row.Input.Descriptor);
                RecordRow();
                row.SelectedKey = MenuEditorItem.KeyOf(new KeyboardInput("Button 3", DeviceGuid));
                Press(7);
                Assert.Equal("Button 3", row.Input.Descriptor);
                RecordRow();
                keyboard.ResetKeyboardControlsCommand.Execute(null);
                Press(7);
                Assert.Equal(row.Default.Descriptor, row.Input.Descriptor);
            }
            finally { PadPage.Recorder = before; }
        }

        /// <summary>The inputs of a shift layer, in its dialog.</summary>
        [Fact]
        public void AShiftLayersInput_KeepsThePick() => DialogTestHost.Run(() =>
        {
            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            foreach (string part in new[] { "Input", "ChordSecond" })
            {
                var combo = (ComboBox)dialog.FindName(part + "Combo");
                var record = typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any);
                record.Invoke(dialog, new object[] { null, null });
                Press(7);
                Assert.Equal("Button 7", (combo.SelectedItem as InputChoice)?.Descriptor);
                record.Invoke(dialog, new object[] { null, null });
                Assert.True(_recorder.IsRecording);
                combo.SelectedItem = combo.Items.Cast<InputChoice>().Single(c => c.Descriptor == "Button 3");
                Press(7);
                Assert.Equal("Button 3", (combo.SelectedItem as InputChoice)?.Descriptor);
                Assert.False(_recorder.IsRecording);
            }
            dialog.Close();
        });

        /// <summary>The two Record buttons of a shift layer's dialog: the one
        /// that gave way to the other shows Record again, and a press there
        /// records for it.</summary>
        [Fact]
        public void AShiftLayersRecord_GivesWayToTheOther() => DialogTestHost.Run(() =>
        {
            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            string Shown(string part) => (string)((ContentControl)dialog.FindName(part + "RecordButton")).Content;
            void Record(string part) => typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any).Invoke(dialog, new object[] { null, null });
            string record = Shown("Input");
            Record("Input");
            string stop = Shown("Input");
            Assert.NotEqual(record, stop);
            Record("ChordSecond");
            Assert.Equal((record, stop), (Shown("Input"), Shown("ChordSecond")));
            Record("Input");
            Assert.Equal((stop, record), (Shown("Input"), Shown("ChordSecond")));
            Press(7);
            Assert.Equal("Button 7", (((ComboBox)dialog.FindName("InputCombo")).SelectedItem as InputChoice)?.Descriptor);
            Assert.Null(((ComboBox)dialog.FindName("ChordSecondCombo")).SelectedItem);
            // Its time runs out, and it shows Record again.
            Record("Input");
            typeof(RecorderService).GetField("_recordingStartTime", Any).SetValue(_recorder, DateTime.UtcNow.AddMinutes(-1));
            Look();
            Assert.Equal((record, record), (Shown("Input"), Shown("ChordSecond")));
            dialog.Close();
        });

        /// <summary>A list as a page binds it, with its entries in the tree
        /// and no window open.</summary>
        private static ComboBox List(IEnumerable entries, object source, string property, string valuePath = null)
        {
            InputListPick.Start();
            var list = new ComboBox { ItemsSource = entries, SelectedValuePath = valuePath ?? "" };
            list.SetBinding(valuePath == null ? Selector.SelectedItemProperty : Selector.SelectedValueProperty,
                new Binding(property) { Source = source, Mode = BindingMode.TwoWay });
            return Lay(list);
        }

        private static ComboBox Lay(ComboBox list)
        {
            list.Template = (ControlTemplate)XamlReader.Parse(
                "<ControlTemplate TargetType='ComboBox' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsPresenter/></ControlTemplate>");
            list.Measure(new Size(400, 4000));
            list.Arrange(new Rect(0, 0, 400, 4000));
            return list;
        }

        /// <summary>Picks an entry with the mouse, or with Enter.</summary>
        private static void Pick(ComboBox list, Func<object, bool> entry, bool byKey = false)
        {
            var item = (ComboBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.Items.Cast<object>().First(entry));
            if (!byKey)
            {
                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
                return;
            }
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("test") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
            item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        private static bool Is3(object entry) => (entry as InputChoice)?.Descriptor == "Button 3";

        /// <summary>The entry a list already shows, picked again while Record
        /// waits beside it: the user has chosen, and the next press replaces
        /// nothing. First the five lists beside the rows.</summary>
        [Theory]
        [InlineData("GyroAimEngage", false)]
        [InlineData("GyroAimEngage", true)]
        [InlineData("LeftTriggerRouteActivator", false)]
        [InlineData("RightTriggerRouteActivator", false)]
        [InlineData("MouseGestureCustomEngage", false)]
        [InlineData("MirrorEngage", false)]
        public void TheEntryShown_PickedAgain_StaysAtTheNextPress(string name, bool byKey)
        {
            _pad.SelectedMappedDevice = _pad.MappedDevices[0];
            foreach (int button in new[] { 3, 7 }) _pad.SlotAvailableInputs.Add(Choice(button));
            DialogTestHost.Run(() =>
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var flag = typeof(PadViewModel).GetProperty(name + "Recording");
                var picked = typeof(PadViewModel).GetProperty(name + "SelectedInput");
                typeof(PadViewModel).GetEvent(name + "RecordRequested").AddEventHandler(_pad, new EventHandler((_, _) =>
                {
                    if ((bool)flag.GetValue(_pad)) { _recorder.CancelRecording(); return; }
                    _recorder.StartRecordingFreeform(0, (guid, descriptor) =>
                    {
                        flag.SetValue(_pad, false);
                        picked.SetValue(_pad, new InputChoice { Descriptor = descriptor, DeviceGuid = guid });
                    });
                    flag.SetValue(_pad, _recorder.IsRecording);
                }));
                picked.SetValue(_pad, _pad.SlotAvailableInputs[0]);
                var list = List(_pad.SlotAvailableInputs, _pad, name + "SelectedInput");
                Assert.True(Is3(list.SelectedItem));

                typeof(PadViewModel).GetMethod("Fire" + name + "Record").Invoke(_pad, null);
                Assert.True(_recorder.IsRecording);
                Pick(list, Is3, byKey);
                Assert.False((bool)flag.GetValue(_pad));
                Press(7);
                Assert.Equal("Button 3", ((InputChoice)picked.GetValue(_pad)).Descriptor);
            });
        }

        /// <summary>A row's first source, an added one and a key of a
        /// mode.</summary>
        [Fact]
        public void TheEntryARowShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var choices = new[] { Choice(3), Choice(7) };
            var row = Row("ButtonA");
            row.SelectedInput = choices[0];
            row.ToggleRecordCommand.Execute(null);
            Pick(List(choices, row, "SelectedInput"), Is3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);

            var source = Added("Button 1");
            row.ExtraSources.Add(source);
            source.SelectedInput = choices[0];
            source.ToggleRecordCommand.Execute(null);
            Pick(List(choices, source, "SelectedInput"), Is3);
            Press(7);
            Assert.Equal("Button 3", source.Descriptor);

            var axis = Row("LeftThumbAxisX");
            axis.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            var keys = axis.PrimaryKindSource;
            keys.ParamUpInputChoice = choices[0];
            axis.ToggleRecordCommand.Execute(null);
            Assert.True(_recorder.IsRecording);
            Pick(List(choices, keys, "ParamUpInputChoice"), Is3);
            Press(7);
            Assert.Equal(("Button 3", ""), (keys.ParamUp, keys.ParamDown ?? ""));
            Assert.False(axis.IsRecording);
        });

        /// <summary>A menu's opener, its click and a keyboard's row, and a
        /// shift layer's two inputs.</summary>
        [Fact]
        public void TheEntryAMenuOrALayerShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var before = PadPage.Recorder;
            PadPage.Recorder = _recorder;
            try
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var menu = new MenuEditorItem(new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HostDescriptor = "Gamepad LeftStick", ClickDescriptor = "Button 3" });
                _pad.Menus.Add(menu);
                void Record(MenuEditorItem.MenuRecordTarget target) => menu.BeginRecordAfterStart(target, () =>
                {
                    _recorder.StartRecordingFreeform(0, (_, descriptor) => menu.TryApplyRecorded(target, descriptor));
                    return _recorder.IsRecording;
                });
                Record(MenuEditorItem.MenuRecordTarget.Click);
                Pick(List(new[] { Choice(3), Choice(7) }, menu, "ClickSelected", "Descriptor"), Is3);
                Press(7);
                Assert.Equal("Button 3", menu.ClickSelected);
                Record(MenuEditorItem.MenuRecordTarget.Host);
                Pick(List(menu.HostOptions, menu, "SelectedHost"), h => ((MenuHostOption)h).Descriptor == "Gamepad LeftStick");
                Assert.False(_recorder.IsRecording);
                Assert.Equal("Gamepad LeftStick", menu.Entry.HostDescriptor);
                // Another list of the menu ends nothing.
                Record(MenuEditorItem.MenuRecordTarget.Host);
                Pick(List(new[] { Choice(3), Choice(7) }, menu, "ClickSelected", "Descriptor"), Is3);
                Assert.True(menu.HostRecording);
                _recorder.CancelRecording();

                var keyboard = new MenuEditorItem(KeyboardMenuDefaults.Create(2, "Keyboard")) { InputChoicesProvider = () => new[] { Choice(3), Choice(7) } };
                _pad.Menus.Add(keyboard);
                var row = keyboard.KeyboardControlRows.First(k => !k.RecordsAnAxis);
                row.SelectedKey = MenuEditorItem.KeyOf(new KeyboardInput("Button 3", DeviceGuid));
                _recorder.StartRecordingPress(0, press => keyboard.TryApplyKeyboardPress(row, press));
                keyboard.RecordingKeyboardRow = row;
                Pick(List(row.ChoicesView, row, "SelectedKey", "Key"), c => ((KeyboardChoice)c).Key == row.SelectedKey);
                Press(7);
                Assert.Equal("Button 3", row.Input.Descriptor);
            }
            finally { PadPage.Recorder = before; }

            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            foreach (string part in new[] { "Input", "ChordSecond" })
            {
                var list = Lay((ComboBox)dialog.FindName(part + "Combo"));
                list.SelectedItem = list.Items.Cast<InputChoice>().Single(Is3);
                typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any).Invoke(dialog, new object[] { null, null });
                Assert.True(_recorder.IsRecording);
                Pick(list, Is3);
                Press(7);
                Assert.True(Is3(list.SelectedItem));
            }
            dialog.Close();
        });

        /// <summary>The axis a macro's action reads, and a letter of a
        /// macro's formula that reads the virtual controller. A pick there
        /// ended no recording of the letter at all.</summary>
        [Fact]
        public void TheEntryAMacroShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var service = Service();
            var action = new MacroAction { Type = MacroActionType.SystemVolume, SourceDeviceGuid = _device.InstanceGuid, SourceDeviceAxisIndex = 2 };
            action.RecordSourceRequested += (_, _) =>
            {
                if (action.IsRecordingSource) service.StartMacroActionAxisRecording(action, 0);
                else service.StopMacroActionAxisRecording();
            };
            var tick = typeof(InputService).GetMethod("UpdateMacroActionAxisRecording", Any);
            var axes = new[] { 0, 2 }.Select(a => new { InputIndex = a }).ToArray();
            action.RecordSourceCommand.Execute(null);
            tick.Invoke(service, null);
            Pick(List(axes, action, "SourceDeviceAxisIndex", "InputIndex"), a => ReferenceEquals(a, axes[1]));
            _device.InputState.Axis[0] = 65535;
            tick.Invoke(service, null);
            Assert.Equal(2, action.SourceDeviceAxisIndex);
            Assert.False(action.IsRecordingSource);

            var engine = typeof(InputService).GetField("_inputManager", Any).GetValue(service);
            var output = new Gamepad[InputManager.MaxPads];
            typeof(InputManager).GetField("<CombinedOutputStates>k__BackingField", Any).SetValue(engine, output);
            var letter = new MacroExpressionVariable { Source = MacroTriggerSource.OutputController };
            letter.RecordRequested += (_, _) =>
            {
                if (letter.IsRecording) service.StartExpressionVariableRecording(letter, 0);
                else service.StopExpressionVariableRecording();
            };
            var look = typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any);
            var channels = new[] { MacroOutputChannel.A, MacroOutputChannel.X }.Select(c => new { Value = c }).ToArray();
            var list = List(channels, letter, "OutputChannel", "Value");
            for (int turn = 0; turn < 2; turn++)
            {
                output[0] = default;
                letter.RecordCommand.Execute(null);
                look.Invoke(service, null);
                Assert.True(letter.IsRecording);
                Pick(list, entry => ReferenceEquals(entry, channels[1]));
                output[0].Buttons = Gamepad.B;
                look.Invoke(service, null);
                Assert.Equal(MacroOutputChannel.X, letter.OutputChannel);
                Assert.False(letter.IsRecording);
            }
        });

        private InputService Service()
        {
            var service = new InputService(_vm) { SettingsService = new SettingsService(_vm) };
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, RuntimeHelpers.GetUninitializedObject(typeof(InputManager)));
            return service;
        }

        /// <summary>A trigger stays as it was when its recording ends with
        /// nothing pressed: at Stop, as its time runs out, and when Record of
        /// another macro takes its place. Clear is what empties it.</summary>
        [Theory]
        [InlineData("Stop")]
        [InlineData("the time limit")]
        [InlineData("another macro")]
        public void ATrigger_StaysAsItWas_WhenNothingIsRecorded(string end)
        {
            var service = Service();
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, new InputManager());
            Set("_inputService", service);
            var tick = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any);
            MacroItem Wired(MacroItem macro)
            {
                typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
                return macro;
            }
            var pressed = new MacroItem { Name = "device", TriggerSource = MacroTriggerSource.InputDevice };
            pressed.SetTriggerInputEntries(new System.Collections.Generic.List<MacroItem.TriggerInputEntry>
            {
                new() { DeviceGuid = _device.InstanceGuid, RawButton = 1 },
                new() { DeviceGuid = _device.InstanceGuid, AxisTarget = MacroAxisTarget.LeftStickX, HalfAxis = true, DeadZone = 50 },
            });
            pressed.TriggerDeviceGuid = _device.InstanceGuid;
            pressed.TriggerRawButtons = new[] { 1 };
            var named = new MacroItem
            {
                Name = "named", TriggerSource = MacroTriggerSource.OutputController, ButtonStyle = MacroButtonStyle.Xbox360,
                TriggerButtons = 0x10, TriggerAxisTargets = new[] { MacroAxisTarget.LeftTrigger }, TriggerAxisDirections = new[] { MacroAxisDirection.Positive },
            };
            var numbered = new MacroItem
            {
                Name = "numbered", TriggerSource = MacroTriggerSource.OutputController, ButtonStyle = MacroButtonStyle.Numbered,
                TriggerCustomButtonWords = new uint[] { 5, 0, 0, 0 },
            };
            numbered.SetTriggerInputEntries(new System.Collections.Generic.List<MacroItem.TriggerInputEntry>
            {
                new() { DeviceGuid = MacroItem.TriggerInputEntry.VirtualController, Pov = "0:9000" },
            });
            var second = Wired(new MacroItem { Name = "second", TriggerSource = MacroTriggerSource.InputDevice });
            foreach (var macro in new[] { pressed, named, numbered })
            {
                Wired(macro);
                string Trigger()
                {
                    using var text = new System.IO.StringWriter();
                    var data = SettingsService.BuildMacroDataForMacro(macro, 0);
                    new System.Xml.Serialization.XmlSerializer(data.GetType()).Serialize(text, data);
                    return text.ToString();
                }
                string before = Trigger();
                macro.RecordTriggerCommand.Execute(null);
                Assert.True(macro.IsRecordingTrigger);
                tick.Invoke(service, null);
                switch (end)
                {
                    case "Stop": macro.RecordTriggerCommand.Execute(null); break;
                    case "another macro": second.RecordTriggerCommand.Execute(null); break;
                    default:
                        typeof(InputService).GetField("_macroRecordStartTime", Any).SetValue(service, DateTime.UtcNow.AddMinutes(-1));
                        tick.Invoke(service, null);
                        break;
                }
                Assert.False(macro.IsRecordingTrigger);
                Assert.Equal("", macro.RecordingLiveText);
                Assert.Equal(before, Trigger());
                service.StopMacroTriggerRecording();
            }
        }

        /// <summary>An input added from the list, or taken out with its X,
        /// while Record waits leaves the trigger's other inputs.</summary>
        [Fact]
        public void AnInputAddedOrTakenOutWhileRecordWaits_LeavesTheOthers() => DialogTestHost.Run(() =>
        {
            Set("_inputService", Service());
            var service = (InputService)typeof(MainWindow).GetField("_inputService", Any).GetValue(_window);
            var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
            typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
            macro.SetTriggerInputEntries(new System.Collections.Generic.List<MacroItem.TriggerInputEntry>
            {
                new() { DeviceGuid = _device.InstanceGuid, RawButton = 1 },
                new() { DeviceGuid = _device.InstanceGuid, RawButton = 2 },
            });
            int[] Buttons() => macro.GetTriggerInputEntries().Select(e => e.RawButton).ToArray();

            macro.RecordTriggerCommand.Execute(null);
            var list = new ComboBox { ItemsSource = new[] { Choice(3) }, DataContext = macro };
            list.SelectedIndex = 0;
            typeof(PadPage).GetMethod("MacroTriggerPick_SelectionChanged", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(PadPage)), new object[] { list, null });
            Assert.Equal(new[] { 1, 2, 3 }, Buttons());

            macro.RecordTriggerCommand.Execute(null);
            macro.TriggerInputItems.First().RemoveCommand.Execute(null);
            Assert.False(macro.IsRecordingTrigger);
            Assert.Equal(new[] { 2, 3 }, Buttons());
            service.StopMacroTriggerRecording();
        });

        /// <summary>A macro's trigger keeps the input added from the list
        /// while Record listened.</summary>
        [Fact]
        public void AMacrosTrigger_KeepsTheInputAddedFromTheList() => DialogTestHost.Run(() =>
        {
            Set("_inputService", Service());
            var service = (InputService)typeof(MainWindow).GetField("_inputService", Any).GetValue(_window);
            var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
            typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
            var tick = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any);
            macro.RecordTriggerCommand.Execute(null);
            Assert.True(macro.IsRecordingTrigger);
            tick.Invoke(service, null);

            var list = new ComboBox { ItemsSource = new[] { Choice(3) }, DataContext = macro };
            list.SelectedIndex = 0;
            typeof(PadPage).GetMethod("MacroTriggerPick_SelectionChanged", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(PadPage)), new object[] { list, null });

            foreach (bool down in new[] { true, false })
            {
                _device.InputState.Buttons[7] = down;
                tick.Invoke(service, null);
            }
            service.StopMacroTriggerRecording();
            Assert.Equal(new[] { 3 }, macro.GetTriggerInputEntries().Select(e => e.RawButton));
        });

        /// <summary>The direction of a trigger's stick, reset or picked while
        /// Record waits, stays at the stick's next move, and so does the one
        /// the list already shows when it is picked again. A stick that was
        /// moved before is recorded, and takes the direction that is
        /// picked.</summary>
        [Theory]
        [InlineData("Reset", MacroAxisTarget.LeftStickX, MacroAxisDirection.Any)]
        [InlineData("a pick", MacroAxisTarget.LeftStickX, MacroAxisDirection.Negative)]
        [InlineData("a pick after a stick", MacroAxisTarget.RightStickX, MacroAxisDirection.Negative)]
        [InlineData("the one shown", MacroAxisTarget.LeftStickX, MacroAxisDirection.Positive)]
        [InlineData("the one shown after a stick", MacroAxisTarget.RightStickX, MacroAxisDirection.Positive)]
        public void ATriggersDirection_StaysAsItIsSet_WhileRecordWaits(string hand, MacroAxisTarget stick, MacroAxisDirection direction) => DialogTestHost.Run(() =>
        {
            var (macro, list, service, engine, hold) = StickMacro(MacroAxisDirection.Positive);
            macro.RecordTriggerCommand.Execute(null);
            hold();
            // Each stick moves the way that is not picked.
            short way = direction == MacroAxisDirection.Positive ? (short)-short.MaxValue : short.MaxValue;
            if (hand.EndsWith("after a stick", StringComparison.Ordinal))
            {
                engine.CombinedOutputStates[0].ThumbRX = way;
                hold();
            }
            if (hand == "Reset") macro.ResetSettingCommand.Execute(nameof(MacroItem.TriggerAxisDirectionIndex));
            else if (direction == MacroAxisDirection.Negative) list.SelectedIndex = (int)direction;
            else
            {
                InputListPick.Start();
                Pick(Lay(list), entry => Equals(entry, "Positive"));
            }
            engine.CombinedOutputStates[0].ThumbLX = way;
            hold();
            bool waits = macro.IsRecordingTrigger;
            service.StopMacroTriggerRecording();
            Assert.Equal(new[] { (stick, direction) }, macro.TriggerAxisTargets.Zip(macro.TriggerAxisDirections));
            Assert.Equal((int)direction, list.SelectedIndex);
            Assert.False(waits);
        });

        /// <summary>The list of a trigger's direction shows the way the first
        /// stick was moved, and Any after a recording without a stick. It
        /// writes nothing back while the recorder writes: the second stick
        /// keeps its own way, and Record can run again.</summary>
        [Theory]
        [InlineData(MacroAxisDirection.Any, 1, "Stop", MacroAxisDirection.Positive)]
        [InlineData(MacroAxisDirection.Any, -1, "the time limit", MacroAxisDirection.Negative)]
        [InlineData(MacroAxisDirection.Negative, 1, "another macro", MacroAxisDirection.Positive)]
        [InlineData(MacroAxisDirection.Positive, 0, "Stop", MacroAxisDirection.Any)]
        [InlineData(MacroAxisDirection.Negative, 0, "the time limit", MacroAxisDirection.Any)]
        public void TheDirectionList_ShowsTheWayThatWasRecorded(MacroAxisDirection before, int way, string end, MacroAxisDirection after) => DialogTestHost.Run(() =>
        {
            var (macro, list, service, engine, hold) = StickMacro(before);
            Assert.Equal((int)before, list.SelectedIndex);
            macro.RecordTriggerCommand.Execute(null);
            engine.CombinedOutputStates[0].ThumbLX = (short)(way * short.MaxValue);
            hold();
            engine.CombinedOutputStates[0].ThumbRX = (short)(-way * short.MaxValue);
            engine.CombinedOutputStates[0].Buttons = 0x1000;
            hold();
            Assert.True(macro.IsRecordingTrigger);
            switch (end)
            {
                case "Stop": macro.RecordTriggerCommand.Execute(null); break;
                case "another macro": service.StartMacroTriggerRecording(new MacroItem(), 0); break;
                default:
                    typeof(InputService).GetField("_macroRecordStartTime", Any).SetValue(service, DateTime.UtcNow.AddMinutes(-1));
                    hold();
                    break;
            }
            Assert.False(macro.IsRecordingTrigger);
            var opposite = after == MacroAxisDirection.Positive ? MacroAxisDirection.Negative : MacroAxisDirection.Positive;
            Assert.Equal(way == 0 ? Array.Empty<(MacroAxisTarget, MacroAxisDirection)>()
                : new[] { (MacroAxisTarget.LeftStickX, after), (MacroAxisTarget.RightStickX, opposite) },
                macro.TriggerAxisTargets.Zip(macro.TriggerAxisDirections));
            Assert.Equal((ushort)0x1000, macro.TriggerButtons);
            Assert.Equal((int)after, list.SelectedIndex);

            macro.RecordTriggerCommand.Execute(null);
            hold();
            Assert.True(macro.IsRecordingTrigger);
            service.StopMacroTriggerRecording();
        });

        /// <summary>The X of a trigger's first stick leaves the second one,
        /// and the list shows the way of that one.</summary>
        [Fact]
        public void TheDirectionList_FollowsTheXOfTheFirstStick() => DialogTestHost.Run(() =>
        {
            var (macro, list, _, _, _) = StickMacro(MacroAxisDirection.Positive);
            macro.TriggerAxisTargets = new[] { MacroAxisTarget.LeftStickX, MacroAxisTarget.RightStickX };
            macro.TriggerAxisDirections = new[] { MacroAxisDirection.Positive, MacroAxisDirection.Negative };
            macro.TriggerInputItems.First().RemoveCommand.Execute(null);
            Assert.Equal(new[] { (MacroAxisTarget.RightStickX, MacroAxisDirection.Negative) }, macro.TriggerAxisTargets.Zip(macro.TriggerAxisDirections));
            Assert.Equal((int)MacroAxisDirection.Negative, list.SelectedIndex);
        });

        /// <summary>A macro that a stick of the virtual controller fires, its
        /// Record wired as the window wires it, the list of its direction
        /// bound as on the page, and looks enough for a stick to count as
        /// held.</summary>
        private (MacroItem Macro, ComboBox List, InputService Service, InputManager Engine, Action Hold) StickMacro(MacroAxisDirection direction)
        {
            var service = Service();
            var engine = new InputManager();
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, engine);
            Set("_inputService", service);
            var tick = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any);
            var macro = new MacroItem
            {
                Name = "m", TriggerSource = MacroTriggerSource.OutputController, ButtonStyle = MacroButtonStyle.Xbox360,
                TriggerAxisTargets = new[] { MacroAxisTarget.LeftStickX }, TriggerAxisDirections = new[] { direction },
            };
            typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
            var list = new ComboBox { ItemsSource = new[] { "Any", "Positive", "Negative" }, DataContext = macro };
            list.SetBinding(Selector.SelectedIndexProperty, new Binding(nameof(MacroItem.TriggerAxisDirectionIndex)) { Mode = BindingMode.TwoWay });
            return (macro, list, service, engine, () => { for (int i = 0; i < 5; i++) tick.Invoke(service, null); });
        }

        /// <summary>The device axis a macro's action reads.</summary>
        [Fact]
        public void AMacroActionsAxis_KeepsThePick()
        {
            var service = Service();
            var action = new MacroAction { Type = MacroActionType.SystemVolume };
            var tick = typeof(InputService).GetMethod("UpdateMacroActionAxisRecording", Any);
            service.StartMacroActionAxisRecording(action, 0);
            tick.Invoke(service, null);
            Assert.True(action.IsRecordingSource);
            action.SourceDeviceGuid = _device.InstanceGuid;
            action.SourceDeviceAxisIndex = 2;
            _device.InputState.Axis[0] = 65535;
            tick.Invoke(service, null);
            Assert.Equal(2, action.SourceDeviceAxisIndex);
            Assert.False(action.IsRecordingSource);
        }

        /// <summary>Clear on a profile's shortcut while it records. With
        /// nothing pressed the combination came back.</summary>
        [Fact]
        public void AProfilesShortcut_ClearedWhileItRecords_StaysEmpty() => DialogTestHost.Run(() =>
        {
            var held = new[] { new TriggerButtonEntry { ButtonIndex = 3, DeviceInstanceGuid = _device.InstanceGuid } };
            var shortcut = new ProfileShortcutViewModel(new GlobalMacroData { TriggerEntries = held }, null, null);
            var page = RuntimeHelpers.GetUninitializedObject(typeof(ProfilesPage));
            typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any).Invoke(page, new object[] { new Border { DataContext = shortcut }, null });
            Assert.True(shortcut.IsRecording);
            shortcut.ClearCommand.Execute(null);
            _device.InputState.Buttons[7] = true;
            typeof(ProfilesPage).GetMethod("RecordTimer_Tick", Any).Invoke(page, new object[] { null, EventArgs.Empty });
            typeof(ProfilesPage).GetMethod("CancelRecording", Any).Invoke(page, null);
            Assert.Null(shortcut.Data.TriggerEntries);
            Assert.False(shortcut.IsRecording);
        });

        /// <summary>An input that a plugin declared, reset while it waits for
        /// a press.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void APluginsInput_ResetWhileItListens_ListensNoMore(bool all)
        {
            var source = PluginInputPick.Source;
            PluginInputPick.Source = () => new[] { (_device.InstanceGuid, _device.InputState) };
            try
            {
                var set = new PluginSettingSet();
                PluginLines.Answer(set, AutomationLine.Parse("setting key=shift kind=input name=Shift"));
                var host = new PluginSettingsHost(set, null, "Test", System.Windows.Threading.Dispatcher.CurrentDispatcher);
                var item = host.Item("shift");
                item.PickCommand.Execute(null);
                Assert.True(PluginInputPick.Listening);
                (all ? host.ResetAllCommand : item.ResetCommand).Execute(null);
                Assert.False(PluginInputPick.Listening);
                Assert.Equal(PadForge.Resources.Strings.Strings.Instance.Plugins_Input_None, item.InputText);
            }
            finally
            {
                // A pick with no device to listen to ends the one before it.
                PluginInputPick.Source = () => Array.Empty<(Guid, CustomInputState)>();
                PluginInputPick.Start(null, null);
                PluginInputPick.Source = source;
            }
        }
    }
}
