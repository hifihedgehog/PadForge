using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A Novint Falcon on a virtual controller (#521). The slot took the
    /// grip's four buttons from the default mapping and left out the handle's
    /// two axes: the Falcon was not among the devices whose axes a slot is
    /// built from.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class FalconHandleOnASlotTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool _created = SettingsManager.SlotCreated[0], _enabled = SettingsManager.SlotEnabled[0];
        private readonly Action _hook = SettingsService.AfterMappingSetsRefreshed;

        public FalconHandleOnASlotTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            SettingsService.AfterMappingSetsRefreshed = null;
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
            SettingsManager.SlotCreated[0] = _created;
            SettingsManager.SlotEnabled[0] = _enabled;
            SettingsService.AfterMappingSetsRefreshed = _hook;
        }

        private static UserDevice Falcon()
        {
            var falcon = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Novint Falcon", IsOnline = true };
            falcon.LoadCapabilities(3, 4, 0, InputDeviceType.NovintFalcon);
            return falcon;
        }

        /// <summary>Puts the device on the first controller with the type's
        /// default mapping.</summary>
        private static UserDevice Assign(UserDevice device, VirtualControllerType type)
        {
            SettingsManager.UserDevices.Items.Add(device);
            var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 };
            setting.SetPadSetting(SettingsManager.CreateDefaultPadSetting(device, type));
            SettingsManager.UserSettings.Items.Add(setting);
            return device;
        }

        /// <summary>What the controller reads from the device, by
        /// target.</summary>
        private static Dictionary<string, string> RowsOf(UserDevice device)
        {
            string guid = device.InstanceGuid.ToString();
            string Read(MappingSource s) => (s.Invert ? "I" : "") + (s.HalfAxis ? "H" : "") + s.Descriptor;
            return SettingsManager.SlotMappingSets[0].Rows
                .Where(r => r.Sources.Any(s => s.DeviceGuid == guid))
                .ToDictionary(r => r.Target, r => string.Join("|", r.Sources.Where(s => s.DeviceGuid == guid).Select(Read)));
        }

        [Theory]
        [InlineData(VirtualControllerType.Xbox)]
        [InlineData(VirtualControllerType.PlayStation)]
        public void TheHandle_IsOnTheRightStick(VirtualControllerType type)
        {
            var falcon = Assign(Falcon(), type);
            SettingsService.RefreshMappingSetsFromLegacy();
            Assert.Equal(new Dictionary<string, string>
            {
                ["RightThumbAxisX"] = "Axis 0",
                ["RightThumbAxisY"] = "Axis 1",
                ["RightTrigger"] = "Button 0",
                ["LeftTrigger"] = "Button 1",
                ["RightShoulder"] = "Button 2",
                ["RightThumbButton"] = "Button 3",
            }, RowsOf(falcon));
        }

        /// <summary>A Falcon mapped by hand keeps its rows when another
        /// controller joins it. Its fields can hold the default's axes still,
        /// and they add nothing.</summary>
        [Fact]
        public void MappedByHand_ItKeepsItsRows()
        {
            var falcon = Assign(Falcon(), VirtualControllerType.Xbox);
            MappingRow Row(string target, string input) => new()
            {
                Target = target,
                Sources = new List<MappingSource> { new() { DeviceGuid = falcon.InstanceGuid.ToString(), Descriptor = input } },
            };
            var byHand = new MappingSet();
            byHand.Rows.Add(Row("LeftThumbAxisX", "Axis 0"));
            byHand.Rows.Add(Row("LeftThumbAxisY", "Axis 2"));
            byHand.Rows.Add(Row("RightTrigger", "Button 3"));
            SettingsManager.SlotMappingSets[0] = byHand;
            var before = RowsOf(falcon);
            Assert.Equal(3, before.Count);

            // The load fills the controller's list, and an assignment stores
            // the list before it adds the device.
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            vm.Pads[0].OutputType = VirtualControllerType.Xbox;
            InputService.RefreshMappingsToViewModel(vm.Pads[0]);
            Assert.True(vm.Pads[0].MappingsViewLoaded);
            settings.FlushPendingDeviceEdits();

            var pad = Assign(new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Wireless Controller", CapType = InputDeviceType.Gamepad,
                CapAxeCount = 6, CapButtonCount = 11, CapPovCount = 1, IsOnline = true,
            }, VirtualControllerType.Xbox);
            SettingsService.RefreshMappingSetsFromLegacy();

            Assert.Equal(before, RowsOf(falcon));
            Assert.Contains("RightThumbAxisX", RowsOf(pad).Keys);
        }
    }
}
