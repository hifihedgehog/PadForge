using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A wheel PadForge's own writers drive gets its game's force, its
    /// range and its centering spring whether or not the maker's driver is
    /// installed. SDL drives a few Logitech wheels itself, the G29 in its PS3
    /// mode among them, and not a G923 for PlayStation or a G29 in its PS4 mode.
    /// Without the driver it reports neither rumble nor haptics for those, and
    /// the force pass gave them up before it asked whose wheel it was.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WheelWithoutItsDriverTests : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
        }

        /// <summary>An open device as SDL reports it: with haptics, or with
        /// neither haptics nor rumble.</summary>
        public class OpenDevice : DispatchProxy
        {
            internal bool Haptics;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == "get_HasHaptic") return Haptics;
                if (method.Name == nameof(ISdlInputDevice.GetInputDeviceType)) return InputDeviceType.Driving;
                var type = method.ReturnType;
                return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
            }
        }

        private static UserDevice Device(int vendor, int product, bool haptics)
        {
            var open = DispatchProxy.Create<ISdlInputDevice, OpenDevice>();
            ((OpenDevice)(object)open).Haptics = haptics;
            var id = Guid.NewGuid();
            return new UserDevice
            {
                InstanceGuid = id,
                DevicePath = "test://wheel/" + id,
                IsOnline = true,
                VendorId = (ushort)vendor,
                ProdId = (ushort)product,
                CapType = InputDeviceType.Driving,
                Device = open,
                // Loading the device makes this for rumble or haptics alone.
                ForceFeedbackState = haptics ? new ForceFeedbackState() : null,
                InputState = new CustomInputState(),
            };
        }

        /// <summary>The reports of one pass of the poll thread: a game's force
        /// to the side, 540 degrees and an auto-center.</summary>
        private static List<string> OnePass(UserDevice device)
        {
            var manager = new InputManager();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserDevices.Items.Add(device);
            var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 };
            setting.SetPadSetting(new PadSetting { RotationRange = "540", AutoCenterStrength = "40", WheelRpmLeds = "0" });
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            typeof(InputManager).GetField("_running", Private)!.SetValue(manager, true);
            manager.SlotControllerTypes[0] = VirtualControllerType.Extended;
            manager.VibrationStates[0] = new Vibration
            {
                HasDirectionalData = true,
                EffectType = FfbEffectTypes.Const,
                SignedMagnitude = 5000,
                Direction = 8192,
                DeviceGain = 255,
            };
            var sent = new List<string>();
            try
            {
                using (RawHidOutput.CaptureForTest((_, report) => { sent.Add(Convert.ToHexString(report)); return true; }))
                    typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(manager, new object[] { device });
            }
            finally
            {
                typeof(InputManager).GetField("_running", Private)!.SetValue(manager, false);
                WheelCenteringWriter.ResetDevice(device.DevicePath);
                LogitechRawHidWriter.ResetDevice(device.DevicePath);
                ThrustmasterRawHidWriter.ResetDevice(device.DevicePath);
            }
            return sent;
        }

        [Theory]
        [InlineData(0x046D, 0xC266)] // G923 for PlayStation, native mode
        [InlineData(0x046D, 0xC267)] // G923 for PlayStation, as it arrives
        [InlineData(0x046D, 0xC260)] // G29, PS4 mode
        [InlineData(0x046D, 0xCA03)] // MOMO Racing
        [InlineData(0x046D, 0xC295)] // MOMO Force
        [InlineData(0x046D, 0xC293)] // WingMan Formula Force GP
        [InlineData(0x0EB7, 0x0020)] // CSL DD
        [InlineData(0x044F, 0xB66E)] // T300RS
        public void AWheelSdlFindsNoMotorIn_GetsWhatItGetsWithTheDriver(int vendor, int product)
        {
            var withDriver = OnePass(Device(vendor, product, haptics: true));
            Assert.True(withDriver.Count > 1, "Control: the wheel got " + withDriver.Count + " reports.");
            Assert.Equal(withDriver, OnePass(Device(vendor, product, haptics: false)));
        }

        /// <summary>A wheel that takes neither PadForge's own commands nor SDL's
        /// rumble or haptics stays without a cache and gets nothing: the G920,
        /// whose commands are others, and a wheel of another maker.</summary>
        [Theory]
        [InlineData(0x046D, 0xC262)]
        [InlineData(0x1234, 0x0001)]
        public void AWheelNobodyDrives_IsLeftAlone(int vendor, int product)
        {
            var wheel = Device(vendor, product, haptics: false);
            Assert.Empty(OnePass(wheel));
            Assert.Null(wheel.ForceFeedbackState);
        }
    }
}
