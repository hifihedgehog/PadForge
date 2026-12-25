using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    /// <summary>
    /// A Sony headset and a device of a linked PC read nothing once their
    /// reports stopped for seconds with the connection still up. What the
    /// device held in its controller is let go then, also where another device
    /// keeps that controller in use, and the device is back with its next
    /// report. A device whose read fails for a moment keeps what it held.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class SilentDeviceTests : IDisposable
    {
        private const int Slot = 0;

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly InputManager _manager = new();
        private readonly List<IDisposable> _wrappers = new();
        private readonly List<string> _errors = new();
        private long _now = Stopwatch.Frequency;
        private int _listChanges;

        public SilentDeviceTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
            SettingsManager.SlotMappingSets[Slot] = new MappingSet();
            _manager.SlotControllerTypes[Slot] = VirtualControllerType.Xbox;
            _manager.DevicesUpdated += (_, _) => _listChanges++;
            _manager.ErrorOccurred += (_, e) => _errors.Add(e.ToString());
        }

        public void Dispose()
        {
            try
            {
                _manager.Dispose();
                foreach (var wrapper in _wrappers) wrapper.Dispose();
            }
            finally
            {
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
                SettingsManager.SlotMappingSets = _sets;
                SettingsManager.SlotCreated = _created;
                SettingsManager.SlotEnabled = _enabled;
            }
        }

        [Fact]
        public void ASilentHeadset_LetsGoOfTheStick()
        {
            var headset = Headset();
            var row = Assign(headset, "RightThumbAxisX", "Gyro Yaw");
            var pad = Linked("other", 60_000);
            Assign(pad, "ButtonA", "Button 0");
            Send(pad, 1, 0);

            // The head turns, and the last report is one of the turn.
            Turn(headset);
            Pass();
            Assert.NotEqual(0, Slot0.ThumbRX);
            Pass(after: 4);
            Assert.True(row.IsOnline);
            Assert.NotEqual(0, Slot0.ThumbRX);

            Pass(after: 2);
            Assert.False(row.IsOnline);
            Assert.True(headset.IsAttached);
            Assert.Equal(0, Slot0.ThumbRX);
            Assert.NotEqual(0, Slot0.Buttons & Gamepad.A);
            Assert.Empty(_errors);
        }

        [Fact]
        public void ASilentHeadset_IsBackWithItsNextReport()
        {
            var headset = Headset();
            var row = Assign(headset, "RightThumbAxisX", "Gyro Yaw");
            Turn(headset);
            Pass();
            Pass(after: 6);
            Pass();
            Assert.False(row.IsOnline);
            Assert.Equal(0, _listChanges);

            Turn(headset);
            Pass();
            Assert.True(row.IsOnline);
            Assert.Same(headset, row.Device);
            Assert.NotEqual(0, Slot0.ThumbRX);
            Pass();
            Assert.Equal(1, _listChanges);
            Assert.Empty(_errors);
        }

        [Fact]
        public void ASilentLinkedPad_LetsGoOfItsButton_AndIsBackWithItsNextFrame()
        {
            var silent = Linked("silent", 3000);
            var row = Assign(silent, "ButtonB", "Button 1");
            var pad = Linked("other", 60_000);
            Assign(pad, "ButtonA", "Button 0");
            Send(pad, 1, 0);
            Send(silent, 1, 1);
            Pass();
            Assert.Equal(Gamepad.A | Gamepad.B, Slot0.Buttons & (Gamepad.A | Gamepad.B));

            Pass(after: 4);
            Assert.False(row.IsOnline);
            Assert.True(silent.IsAttached);
            Assert.Equal(Gamepad.A, Slot0.Buttons & (Gamepad.A | Gamepad.B));

            Send(silent, 2, 1);
            Pass();
            Assert.True(row.IsOnline);
            Assert.Equal(Gamepad.A | Gamepad.B, Slot0.Buttons & (Gamepad.A | Gamepad.B));
            Assert.Equal(1, _listChanges);
            Assert.Empty(_errors);
        }

        [Fact]
        public void AReadThatFailsForAMoment_KeepsWhatThePadHeld()
        {
            var row = Assign(DispatchProxy.Create<ISdlInputDevice, RecordingDepthTests.NothingBehind>(), "ButtonB", "Button 1");
            var pad = Linked("other", 60_000);
            Assign(pad, "ButtonA", "Button 0");
            Send(pad, 1, 0);
            var setting = SettingsManager.UserSettings.Items[0];
            setting.OutputState = new Gamepad { Buttons = Gamepad.B };

            Pass();
            Assert.False(row.IsOnline);
            Assert.Equal(Gamepad.A | Gamepad.B, Slot0.Buttons & (Gamepad.A | Gamepad.B));
        }

        private Gamepad Slot0 => _manager.CombinedOutputStates[Slot];

        private SonyHeadsetMotionDevice Headset()
        {
            var headset = new SonyHeadsetMotionDevice(new SonyHeadsetMotionRuntime.Candidate
            {
                Path = @"\\?\hid#vid_054c&pid_0df0#7&test#{4d1e55b2}", Name = "WH-1000XM5",
                VendorId = 0x054C, ProductId = 0x0DF0,
            }, () => _now);
            _wrappers.Add(headset);
            headset.AttachForTest();
            return headset;
        }

        /// <summary>A report of a head that turns to the left.</summary>
        private static void Turn(SonyHeadsetMotionDevice headset) => headset.InjectSample(new double[] { 0, 0, 1 }, null);

        private RemotePeerDevice Linked(string id, int staleAfterMs)
        {
            var peer = new RemotePeerDevice(new RemotePeerDeviceInfo
            {
                PeerFingerprintHex = "source", PeerLocalDeviceId = id, Name = id, NumAxes = 6, NumButtons = 17, NumHats = 1,
                InputDeviceType = InputDeviceType.Gamepad,
            }, staleAfterMs, () => _now);
            _wrappers.Add(peer);
            return peer;
        }

        /// <summary>An online row of the device on the controller, with one
        /// input mapped.</summary>
        private UserDevice Assign(ISdlInputDevice device, string target, string descriptor)
        {
            var row = new UserDevice();
            row.LoadFromExternalDevice(device);
            if (row.InstanceGuid == Guid.Empty) row.InstanceGuid = Guid.NewGuid();
            row.IsOnline = true;
            SettingsManager.UserDevices.Items.Add(row);
            var setting = new UserSetting { InstanceGuid = row.InstanceGuid, MapTo = Slot };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsManager.SlotMappingSets[Slot].Rows.Add(new MappingRow
            {
                Target = target, LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = row.InstanceGuidString, Descriptor = descriptor } },
            });
            return row;
        }

        private static void Send(RemotePeerDevice peer, ulong timestamp, int button)
        {
            var state = CustomInputStateCodec.CreateNeutral();
            state.Buttons[button] = true;
            Assert.True(peer.ApplyFramePayload(CustomInputStateCodec.Encode(state,
                new CustomInputStateCodec.Caps(false, false)), timestamp));
        }

        /// <summary>The devices are read, their rows are mapped, and the
        /// controller takes what they give.</summary>
        private void Pass(int after = 0)
        {
            _now += after * Stopwatch.Frequency;
            foreach (string step in new[] { "UpdateInputStates", "UpdateOutputStates", "CombineOutputStates" })
                typeof(InputManager).GetMethod(step, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_manager, null);
        }
    }
}
