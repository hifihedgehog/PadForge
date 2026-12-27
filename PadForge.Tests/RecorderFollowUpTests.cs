using System;
using System.Collections.Generic;
using System.Linq;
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
    /// The recording that a completed one goes on to: the Down key after the
    /// Up key of a Ramp or Incremental source, the other direction of a
    /// stick's row, and the next row of Map All. What ended the first is none
    /// of the second, and what is let go counts again.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecorderFollowUpTests : IDisposable
    {
        private static readonly MethodInfo PollTick = typeof(RecorderService)
            .GetMethod("PollTick", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly CustomInputState _state = new();
        private readonly PadViewModel _slot;
        private readonly RecorderService _recorder;

        public RecorderFollowUpTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            Array.Fill(_state.Axis, 32768);
            _state.Midi = new MidiInputState();
            var device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true,
                CapType = InputDeviceType.Joystick, InputState = _state,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            var vm = new MainViewModel();
            _slot = vm.Pads[0];
            _slot.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid, Name = "Device", IsOnline = true });
            _slot.SelectedMappedDevice = _slot.MappedDevices[0];
            _recorder = new RecorderService(vm);
        }

        public void Dispose()
        {
            if (_recorder.IsRecording) _recorder.CancelRecording();
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        private MappingItem Row(string target) => _slot.Mappings.Single(m => m.TargetSettingName == target);

        /// <summary>One look at rest, then one after each step.</summary>
        private void Walk(params Action[] steps)
        {
            foreach (var step in steps.Prepend(() => { }))
            {
                step();
                if (_recorder.IsRecording) PollTick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
            }
        }

        private static Action[] Looks(int count, Action first = null)
            => Enumerable.Repeat<Action>(() => { }, count).Prepend(first ?? (() => { })).ToArray();

        /// <summary>Records both keys of a source, the Down key from the
        /// completion of the Up key as the window starts it.</summary>
        private (string Up, string Down) RecordKeys(params Action[] steps)
        {
            var row = Row("ButtonA");
            var keys = new MappingSourceItem { Kind = "Incremental" };
            int done = 0;
            void Next(object sender, RecordingResult result)
            {
                if (++done == 1)
                    _recorder.StartRecordingExtraSourceParam(row, keys, 0, RecorderService.ParamTarget.Down, followUp: true);
            }
            _recorder.RecordingCompleted += Next;
            _recorder.StartRecordingExtraSourceParam(row, keys, 0, RecorderService.ParamTarget.Up);
            Walk(steps);
            _recorder.RecordingCompleted -= Next;
            return (keys.ParamUp ?? "", keys.ParamDown ?? "");
        }

        /// <summary>Records the two directions of a stick's row, the second
        /// from the completion of the first as the window starts it.</summary>
        private List<string> RecordBothWays(params Action[] steps)
        {
            var row = Row("LeftThumbAxisX");
            var ways = new List<string>();
            void Next(object sender, RecordingResult result)
            {
                ways.Add(result.Descriptor);
                if (ways.Count == 1) _recorder.StartFollowUpRecording(row, 0, negRecording: true);
            }
            _recorder.RecordingCompleted += Next;
            _recorder.StartRecording(row, 0);
            Walk(steps);
            _recorder.RecordingCompleted -= Next;
            return ways;
        }

        /// <summary>A controller set to a value, with the step that
        /// MidiInputDevice makes of one near 64.</summary>
        private Action Turn(int cc, int value) => () =>
        {
            _state.Midi.Cc[cc] = (byte)value;
            _state.Midi.CcUp[cc] = value > 64 && value <= 80;
            _state.Midi.CcDown[cc] = value < 64 && value >= 48;
        };

        private Action Still(int cc) => () => _state.Midi.CcUp[cc] = _state.Midi.CcDown[cc] = false;

        [Fact]
        public void APedalPressedOnce_FillsOneKey()
        {
            Assert.Equal(("Midi CC 64", ""), RecordKeys(Turn(64, 127), Turn(64, 127), Turn(64, 0), Turn(64, 0)));
            Assert.True(_recorder.IsRecording);
            _recorder.CancelRecording();
            Assert.Equal(("Midi CC 64", "Midi CC 67"), RecordKeys(Turn(64, 127), Turn(64, 0), Turn(67, 127)));
        }

        [Theory]
        [InlineData(3)]
        [InlineData(9)]
        public void AKnobTurnedOnce_FillsOneKey(int step)
        {
            Assert.Equal(("Midi CC 20", ""), RecordKeys(
                Enumerable.Range(1, 126 / step).Select(i => Turn(20, i * step)).Concat(Looks(12, Still(20))).ToArray()));
            Assert.True(_recorder.IsRecording);
        }

        /// <summary>An endless knob has a step each way, one for each key and
        /// one for each direction of a stick.</summary>
        [Fact]
        public void AnEndlessKnob_GivesItsTwoWays()
        {
            Action[] up = Looks(10, Turn(7, 65)).Select((look, i) => i < 2 ? look : Still(7)).ToArray();
            Action[] turns = up.Append(Turn(7, 65)).Append(Still(7)).Append(Turn(7, 66)).Append(Still(7)).Append(Turn(7, 63)).ToArray();
            Assert.Equal(("Midi CC 7 Up", "Midi CC 7 Down"), RecordKeys(turns));
            Turn(7, 0)();
            Assert.Equal(new[] { "Midi CC 7 Up", "Midi CC 7 Down" }, RecordBothWays(turns));
        }

        [Fact]
        public void ADPadsUpAndDown_FillBothKeys()
            => Assert.Equal(("POV 0 Up", "POV 0 Down"), RecordKeys(
                () => _state.Povs[0] = 0, () => { }, () => _state.Povs[0] = -1, () => _state.Povs[0] = 0,
                () => _state.Povs[0] = -1, () => _state.Povs[0] = 18000));

        /// <summary>A throttle's switch that is on, or a shifter in gear, is
        /// held through both recordings.</summary>
        [Fact]
        public void ASwitchThatStaysOn_LeavesBothDirectionsToRecord()
        {
            _state.Buttons[20] = true;
            Assert.Equal(new[] { "Button 4", "Button 5" }, RecordBothWays(
                () => _state.Buttons[4] = true, () => { }, () => _state.Buttons[4] = false, () => { }, () => _state.Buttons[5] = true));
        }

        /// <summary>The first direction can be such a switch itself. Its own
        /// axis, moved and let go with it, is not the other direction.</summary>
        [Fact]
        public void ASwitchThatIsADirectionItself_LeavesTheOtherToRecord()
        {
            Action both = () => { _state.Buttons[8] = true; _state.Axis[7] = 65535; };
            Action[] steps = Looks(40, both).Append(() => _state.Axis[7] = 32768).Concat(Looks(6)).ToArray();
            Assert.Equal(new[] { "Button 8" }, RecordBothWays(steps));
            Assert.True(_recorder.IsRecording);
            Walk(() => _state.Buttons[9] = true);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A button held for longer than the wait is let go
        /// together with its pressure, which is not the other direction
        /// either.</summary>
        [Fact]
        public void AButtonHeldLongWithItsPressure_IsOneDirection()
        {
            Assert.Equal(new[] { "Button 4" }, RecordBothWays(
                Looks(40, () => { _state.Buttons[4] = true; _state.Axis[7] = 65535; })
                    .Concat(Looks(6, () => { _state.Buttons[4] = false; _state.Axis[7] = 32768; })).ToArray()));
            Assert.True(_recorder.IsRecording);
            Walk(Looks(5, () => _state.Axis[2] = 65535));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>One press moves more than its button: a button's pressure
        /// is an axis, and a trigger pulled on clicks a second button. The
        /// other direction waits until all of it is let go.</summary>
        [Fact]
        public void WhatAPressMovesBesideItsButton_IsNotTheOtherDirection()
        {
            Assert.Equal(new[] { "Button 4" }, RecordBothWays(
                Looks(5, () => { _state.Buttons[4] = true; _state.Axis[7] = 65535; })
                    .Concat(Looks(5, () => _state.Buttons[6] = true))
                    .Concat(Looks(5, () => { _state.Buttons[4] = _state.Buttons[6] = false; _state.Axis[7] = 32768; })).ToArray()));
            // The same button once more is not both directions.
            Walk(Looks(5, () => { _state.Buttons[4] = true; _state.Axis[7] = 65535; }));
            Walk(Looks(5, () => { _state.Buttons[4] = false; _state.Axis[7] = 32768; }));
            Assert.True(_recorder.IsRecording);
            Walk(() => _state.Buttons[5] = true);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>Map All goes on after half a second, and a direction held
        /// longer than that is still held when the next row records.</summary>
        [Fact]
        public void MapAll_HearsTheDPadAgain_WhenItWasHeldIntoTheNextRow()
        {
            _slot.MapAllRecordRequested += (_, row) => _recorder.StartRecording(row, 0);
            _state.Povs[0] = 0;
            _slot.MapAllCommand.Execute(null);
            Assert.True(_slot.IsMapAllActive && _recorder.IsRecording);
            string first = null;
            _recorder.RecordingCompleted += (_, result) => first = result.Descriptor;
            Walk(() => { }, () => _state.Povs[0] = -1, () => _state.Povs[0] = 18000);
            Assert.Equal("POV 0 Down", first);
        }

        /// <summary>A knob turned past its middle on a keyboard menu's row or
        /// Opens With is one input, and not the knob held together with its own
        /// step.</summary>
        [Theory]
        [InlineData(47, 67)]
        [InlineData(81, 61)]
        public void AKnobOnAKeyboardsRow_IsOneInput(int from, int to)
        {
            Turn(20, from)();
            RecorderService.RecordedPress? press = null;
            _recorder.StartRecordingPress(0, p => press = p);
            int way = Math.Sign(to - from);
            Walk(Enumerable.Range(1, Math.Abs(to - from)).Select(i => Turn(20, from + way * i))
                .Concat(Looks(12, Still(20))).Append(Turn(20, 0)).ToArray());
            Assert.Equal("Midi CC 20", press?.Descriptor);
            Assert.Equal("", press?.AndDescriptor);
        }
    }
}
