using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Consume Mapped Inputs holds back what the live mappings read. A
    /// profile switch and a Reload replace the mappings and save nothing by
    /// themselves, so the keys, buttons and mouse of the mappings before
    /// stayed held, and the new ones reached Windows, until something else
    /// was saved.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class HeldInputsFollowTheMappingsTests : IDisposable
    {
        private static readonly Guid Mouse = new("44444444-4444-4444-4444-444444444444");
        private static readonly Guid Pad = new("55555555-5555-5555-5555-555555555555");
        private static readonly IntPtr Handle = 0x5A130;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pending = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
        private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly List<int>[] _orders =
        {
            SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder, SettingsManager.ExtendedSlotOrder,
            SettingsManager.KeyboardMouseSlotOrder, SettingsManager.MidiSlotOrder,
        };
        private readonly Action _after = SettingsService.AfterMappingSetsRefreshed;
        private readonly bool _paused = InputHookManager.ConsumePaused;
        private readonly MainViewModel _vm;
        private readonly SettingsService _store;
        private readonly InputService _service;
        private long _now = 100_000;

        public HeldInputsFollowTheMappingsTests()
        {
            Assert.True(InputHookManager.DesktopInputOffLimits);
            Assert.True(HidHideController.SeamsOnlyForTest);
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            Array.Clear(SettingsManager.SlotCreated);
            Array.Clear(SettingsManager.SlotEnabled);
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.XboxSlotOrder = new List<int> { 0 };
            SettingsManager.PlayStationSlotOrder = new List<int>();
            SettingsManager.ExtendedSlotOrder = new List<int>();
            SettingsManager.KeyboardMouseSlotOrder = new List<int>();
            SettingsManager.MidiSlotOrder = new List<int>();
            InputManager.ClearAllShiftRuntime();
            MouseMotionConsume.ResetForTests();
            OwnHidOutput.ResetForTests();
            MouseMotionConsume.OwnWindowInFront = () => false;
            MouseMotionConsume.CursorPos = (out int x, out int y) => { (x, y) = (500, 400); return true; };
            MouseMotionConsume.MoveCursor = (_, _) => true;
            MouseMotionConsume.Clock = () => _now;
            RawInputListener.SetOwnVirtualDeviceForTests(Handle, false);
            InputHookManager.ConsumePaused = false;          // as while the engine evaluates

            _vm = new MainViewModel();
            _vm.Settings.EnableInputHiding = true;
            _store = new SettingsService(_vm);
            _service = new InputService(_vm) { SettingsService = _store };

            var wrapper = new SdlMouseWrapper();
            wrapper.UpdateHandle(Handle);
            Add(Mouse, InputDeviceType.Mouse, wrapper).ConsumeInputEnabled = true;
            Add(Pad, InputDeviceType.Gamepad);
            MapRow("ButtonA", "Button 0", Pad);
        }

        public void Dispose()
        {
            _service.RemoveDeviceHiding(keepCloaks: true);
            InputService.VmMappingsStale = false;
            InputManager.PublishLayerGatedHookKeys(evaluating: false);
            MouseMotionConsume.ResetForTests();
            OwnHidOutput.ResetForTests();
            RawInputListener.ConsumeMouseDelta(Handle, out _, out _);
            RawInputListener.ConsumeMouseDelta(RawInputListener.AggregateMouseHandle, out _, out _);
            RawInputListener.SetOwnVirtualDeviceForTests(Handle, null);
            InputHookManager.ConsumePaused = _paused;
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pending;
            Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
            Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
            SettingsManager.SlotMappingSets = _sets;
            (SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder, SettingsManager.ExtendedSlotOrder,
                SettingsManager.KeyboardMouseSlotOrder, SettingsManager.MidiSlotOrder)
                = (_orders[0], _orders[1], _orders[2], _orders[3], _orders[4]);
            SettingsService.AfterMappingSetsRefreshed = _after;
        }

        private static UserDevice Add(Guid id, int capType, ISdlInputDevice device = null)
        {
            var ud = new UserDevice
            {
                InstanceGuid = id, ProductGuid = id, IsOnline = true, ProductName = "Device", InstanceName = "Device",
                CapType = capType, Device = device, InputState = new CustomInputState(),
                CapAxeCount = capType == InputDeviceType.Mouse ? 3 : 6,
            };
            SettingsManager.UserDevices.Items.Add(ud);
            var setting = new UserSetting { InstanceGuid = id, ProductGuid = id, MapTo = 0 };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
            return ud;
        }

        private static void MapRow(string target, string descriptor, Guid device)
        {
            var set = SettingsManager.SlotMappingSets[0] ??= new MappingSet();
            set.Rows.RemoveAll(r => r.Target == target);
            set.Rows.Add(new MappingRow
            {
                Target = target, LayerMask = "Base",
                Sources = { new MappingSource { Kind = "Direct", Descriptor = descriptor, DeviceGuid = device.ToString() } },
            });
        }

        private void MapTheMouse()
        {
            MapRow("RightThumbAxisX", "Axis 0", Mouse);
            MapRow("RightThumbAxisY", "Axis 1", Mouse);
        }

        private void ShowTheMappings()
        {
            _service.UpdatePadDeviceInfo();
            InputService.RefreshMappingsToViewModel(_vm.Pads[0]);
        }

        private static int MouseRows() => SettingsManager.SlotMappingSets.Where(s => s != null)
            .SelectMany(s => s.Rows).SelectMany(r => r.Sources)
            .Count(s => string.Equals(s.DeviceGuid, Mouse.ToString(), StringComparison.OrdinalIgnoreCase));

        /// <summary>One pass of the engine's publish, a record of the mouse
        /// and its next move in the hook.</summary>
        private bool AMoveIsHeld()
        {
            InputManager.PublishLayerGatedHookKeys(evaluating: true);
            _now += 1000;
            RawInputListener.ApplyMouseRecord(Handle, 0, 0, 0, 3, 2, 0);
            return InputHookManager.HandleMouseMotion(0x0200, 503, 402, 0, IntPtr.Zero, 0);
        }

        /// <summary>The profile picked for the program in front, or by
        /// hand.</summary>
        private void Switch(bool automatic, string id)
        {
            if (automatic)
                typeof(InputService).GetMethod("OnAutoProfileSwitchRequired", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(_service, new object[] { id });
            else if (id == null) _service.RevertToDefaultProfile();
            else _service.LoadProfile(id);
            Assert.Equal(id, SettingsManager.ActiveProfileId);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AProfileSwitch_HoldsWhatTheNewProfileMaps(bool automatic)
        {
            MapTheMouse();
            ShowTheMappings();
            _service.SaveActiveProfileState();
            string other = _service.CreateEmptyProfile("Other", "").Id;
            _service.ApplyDeviceHiding();
            Assert.True(AMoveIsHeld());

            Switch(automatic, other);
            Assert.Equal(0, MouseRows());
            Assert.False(AMoveIsHeld());

            Switch(automatic, null);
            Assert.Equal(2, MouseRows());
            Assert.True(AMoveIsHeld());
        }

        /// <summary>The way back to a default profile nobody saved rebuilds
        /// its rows, and holds what they read.</summary>
        [Fact]
        public void ADefaultProfileWithNoSnapshot_HoldsWhatItsRowsRead()
        {
            MapTheMouse();
            ShowTheMappings();
            _service.ApplyDeviceHiding();
            Assert.True(AMoveIsHeld());

            Assert.Null(SettingsManager.PendingDefaultSnapshot);
            _service.ApplyDefaultProfile();
            Assert.Equal(0, MouseRows());
            Assert.False(AMoveIsHeld());
        }

        [Fact]
        public void AReload_HoldsWhatTheFileMaps()
        {
            string file = Path.Combine(Path.GetTempPath(), "PadForge-reload-" + Guid.NewGuid().ToString("N") + ".xml");
            ShowTheMappings();
            Assert.True(_store.SaveToFile(file));            // the file maps no mouse
            try
            {
                typeof(SettingsService).GetField("_settingsFilePath", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(_store, file);
                MapTheMouse();
                ShowTheMappings();
                _service.ApplyDeviceHiding();
                Assert.True(AMoveIsHeld());

                // The button's own steps (MainWindow).
                _store.Reload();
                Assert.Equal(0, MouseRows());
                _service.ApplyDeviceHiding();
                Assert.False(AMoveIsHeld());
            }
            finally { File.Delete(file); }

            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs").Replace("\r\n", "\n");
            int at = window.IndexOf("_viewModel.Settings.ReloadRequested += (s, e) =>", StringComparison.Ordinal);
            string handler = window[at..window.IndexOf("\n            };", at, StringComparison.Ordinal)];
            Assert.True(handler.IndexOf("_inputService.ApplyDeviceHiding();", StringComparison.Ordinal)
                        > handler.IndexOf("_settingsService.Reload();", StringComparison.Ordinal));
        }
    }
}
