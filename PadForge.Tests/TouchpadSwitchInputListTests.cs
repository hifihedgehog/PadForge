using System;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The switches of the Touchpad group decide which inputs of a touchpad the
    /// lists on Mappings offer. The lists could miss a switch until something
    /// else built them again: Stick / D-Pad Output as the first setting of a
    /// touchpad, and the gesture switches on a controller whose Steam Workshop
    /// config reads the touchpad. With the engine stopped they followed no
    /// switch: they offered every gesture, and never the stick and the D-pad.
    /// They follow each switch at once now, on and off, while the engine runs
    /// and while it is stopped.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class TouchpadSwitchInputListTests : IDisposable
    {
        private const int Slot = 0;
        private const string Stick = "StickX StickY DPadUp DPadRight DPadDown DPadLeft";
        private const string Taps = "Tap DoubleTap TripleTap TwoFingerTap";
        private const string Swipes = "SwipeUp SwipeDown SwipeLeft SwipeRight";
        private static readonly Guid DualSense = new("0ce60ce6-1111-2222-3333-444444444444");

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;

        public TouchpadSwitchInputListTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
        }

        /// <summary>A controller made from a DualSense, with nothing stored
        /// for its touchpad and the engine stopped.</summary>
        private static (InputService Service, PadViewModel Pad, PadSetting Stored) Controller()
        {
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = DualSense, ProductName = "DualSense Wireless Controller", VendorId = 0x054C, ProdId = 0x0CE6,
                IsOnline = true, CapType = InputDeviceType.Gamepad, CapAxeCount = 6, CapButtonCount = 11, CapPovCount = 1,
                HasTouchpad = true, CapTouchpadCount = 1, CapTouchpadFingerCounts = new[] { 2 },
            });
            var stored = new PadSetting();
            var assignment = new UserSetting { InstanceGuid = DualSense, MapTo = Slot };
            assignment.SetPadSetting(stored);
            SettingsManager.UserSettings.Items.Add(assignment);

            var vm = new MainViewModel();
            var service = new InputService(vm);
            var pad = vm.Pads[Slot];
            pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = DualSense, Name = "DualSense", IsOnline = true });
            return (service, pad, stored);
        }

        /// <summary>Of <paramref name="inputs"/>, the lists of a button and of
        /// a stick offer <paramref name="expected"/> as this controller's own.
        /// "(Any device)" has some of the same names whatever the switches
        /// say.</summary>
        private static void Offers(InputService service, PadViewModel pad, string inputs, string expected)
        {
            string key = DualSense.ToString();
            service.RefreshAvailableInputsForSlot(pad);
            foreach (string row in new[] { "ButtonA", "LeftThumbAxisX" })
            {
                var list = pad.Mappings.First(m => m.TargetSettingName == row).AvailableInputs;
                var offered = inputs.Split(' ').Where(i => list.Any(c => c.DeviceGuid == key && c.Descriptor == "Touchpad 0 " + i));
                Assert.Equal((row, expected), (row, string.Join(" ", offered)));
            }
        }

        /// <summary>The first row starts with nothing stored for the touchpad.
        /// The others have an imported config that reads the touchpad's stick,
        /// with gestures and taps on beside it. The engine turns on what such a
        /// config reads in a copy of the stored settings, so a switch on the
        /// page does not change the copy it holds.</summary>
        [Theory]
        [InlineData(false, nameof(PadViewModel.TouchpadEnableJoystickOutput), true, Stick)]
        [InlineData(true, nameof(PadViewModel.TouchpadGesturesEnabled), true, Taps)]
        [InlineData(true, nameof(PadViewModel.TouchpadEnableFourWaySwipes), true, Swipes)]
        [InlineData(true, nameof(PadViewModel.TouchpadGesturesEnabled), false, Taps)]
        public void TheListsFollowASwitchAtOnce(bool imported, string name, bool on, string inputs)
        {
            if (imported)
            {
                var set = new MappingSet { Authoritative = true };
                set.Rows.Add(new MappingRow
                {
                    Target = "LeftThumbAxisX",
                    Sources = { new MappingSource { Descriptor = "Touchpad 0 StickX" } },
                });
                SettingsManager.SlotMappingSets[Slot] = set;
            }
            var (service, pad, stored) = Controller();
            using var engine = new InputManager();
            typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, engine);

            // The page stores each switch as it is set.
            var page = typeof(PadViewModel).GetProperty(name);
            if (imported)
            {
                pad.TouchpadGesturesEnabled = pad.TouchpadEnableTaps = true;
                page.SetValue(pad, !on);
            }

            // The engine keeps its last read for up to a quarter of a second,
            // and at a switch that read is from before it.
            var kept = TouchpadGestureAutoArm.Apply(
                TouchpadGestureSettings.ResolveForPad(stored.TouchpadSettings, DualSense.ToString(), 0),
                SettingsManager.SlotMappingSets[Slot]);
            engine.TouchpadGestureSettingsProvider = (_, _, _) => kept;

            Offers(service, pad, inputs, on ? "" : inputs);
            page.SetValue(pad, on);
            Offers(service, pad, inputs, on ? inputs : "");
        }

        /// <summary>The lists read what the page stores, so a stopped engine
        /// changes nothing in them. The swipes stay off throughout.</summary>
        [Fact]
        public void WithTheEngineStopped_TheListsFollowTheSwitches()
        {
            const string all = Stick + " " + Taps + " " + Swipes;
            var (service, pad, _) = Controller();
            Offers(service, pad, all, "");

            pad.TouchpadEnableJoystickOutput = true;
            Offers(service, pad, all, Stick);

            pad.TouchpadGesturesEnabled = pad.TouchpadEnableTaps = true;
            Offers(service, pad, all, Stick + " " + Taps);

            pad.TouchpadEnableJoystickOutput = false;
            Offers(service, pad, all, Taps);
        }
    }
}
