using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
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
            return row.SourceDescriptor;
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
