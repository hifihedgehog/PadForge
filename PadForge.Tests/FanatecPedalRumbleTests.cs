using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The motors of Fanatec pedals take a level and hold it until the
    /// next one (hid-fanatecff hid-ftec.c, ftec_set_rumble). Without Fanatec's
    /// driver SDL reports no rumble for them, and the pass gave them up. With it
    /// the level went out on every pass, and pedals that were taken off their
    /// controller while they buzzed went on, since nothing noted that they held
    /// one.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class FanatecPedalRumbleTests : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly InputManager _manager = new();
        private UserDevice _pedals;
        private bool _takes = true;

        public void Dispose()
        {
            typeof(InputManager).GetField("_running", Private)!.SetValue(_manager, false);
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
        }

        /// <summary>An open device as SDL reports it without Fanatec's driver:
        /// neither rumble nor haptics.</summary>
        public class OpenDevice : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                var type = method.ReturnType;
                return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
            }
        }

        private void Assign(int product)
        {
            var id = Guid.NewGuid();
            _pedals = new UserDevice
            {
                InstanceGuid = id,
                DevicePath = "test://pedals/" + id,
                IsOnline = true,
                VendorId = 0x0EB7,
                ProdId = (ushort)product,
                Device = DispatchProxy.Create<ISdlInputDevice, OpenDevice>(),
                InputState = new CustomInputState(),
            };
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserDevices.Items.Add(_pedals);
            var setting = new UserSetting { InstanceGuid = id, MapTo = 0 };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            typeof(InputManager).GetField("_running", Private)!.SetValue(_manager, true);
        }

        private List<string> Sent(Action act)
        {
            var sent = new List<string>();
            using (RawHidOutput.CaptureForTest((_, report) => { sent.Add(Convert.ToHexString(report)); return _takes; })) act();
            return sent;
        }

        private List<string> Pass(int left, int right)
        {
            _manager.VibrationStates[0] = new Vibration { LeftMotorSpeed = (ushort)(left << 8), RightMotorSpeed = (ushort)(right << 8) };
            return Sent(() => typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(_manager, new object[] { _pedals }));
        }

        private static string Level(int throttle, int brake) => "01F8090104" + throttle.ToString("X2") + brake.ToString("X2") + "00";

        /// <summary>The left motor is the brake's and the right one the
        /// throttle's. A level goes out once.</summary>
        [Theory]
        [InlineData(0x183B)] // ClubSport Pedals V3
        [InlineData(0x6204)] // CSL Elite Pedals
        [InlineData(0x6205)] // CSL Pedals Loadcell
        [InlineData(0x6206)] // CSL Pedals LC V2
        public void ALevelGoesToThePedalsWhenItChanges(int product)
        {
            Assign(product);
            Assert.Equal(new[] { Level(0, 0) }, Pass(0, 0));
            Assert.Empty(Pass(0, 0));
            Assert.Equal(new[] { Level(0x40, 0x80) }, Pass(0x80, 0x40));
            Assert.Empty(Pass(0x80, 0x40));
            Assert.Equal(new[] { Level(0, 0) }, Pass(0, 0));
        }

        [Fact]
        public void PedalsTakenOffTheirControllerStop()
        {
            Assign(0x183B);
            Pass(0x80, 0x40);
            SettingsManager.UserSettings = new SettingsCollection();
            Assert.Equal(new[] { Level(0, 0) }, Pass(0x80, 0x40));
            Assert.Empty(Pass(0x80, 0x40));
        }

        [Fact]
        public void PedalsStopWithTheEngine()
        {
            Assign(0x183B);
            Pass(0x80, 0x40);
            List<string> Stop() => Sent(() => typeof(InputManager).GetMethod("StopNativeWheels", Private)!.Invoke(_manager, null));
            Assert.Equal(new[] { Level(0, 0) }, Stop());
            Assert.Empty(Stop());
        }

        /// <summary>Pedals that refuse a report are left alone for a while and
        /// not asked again on every pass.</summary>
        [Fact]
        public void PedalsThatRefuseAReportGetAPause()
        {
            Assign(0x183B);
            _takes = false;
            Assert.Single(Pass(0x80, 0x40));
            Assert.Empty(Pass(0x80, 0x40));
        }
    }
}
