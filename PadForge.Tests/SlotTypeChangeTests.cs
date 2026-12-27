using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// The type bar that a sidebar or Home card's type chip opens runs one
/// type-change path, MainWindow.ChangeSlotType (discussion #543). The two
/// cards' seven tiles had their own copies, and the Dashboard's never passed
/// the slot's Extended layout to the automap. A switch to an unlettered
/// Extended profile, such as the default Custom, then authored the standard
/// gamepad fields its raw surface never reads, and the slot came up with no
/// automap (CreateDefaultPadSetting's extended parameter).
/// </summary>
// Builds an InputService, which reaches the statics the AudioProfileLifecycle
// collection keeps apart from every other class (see its definition).
[Collection("AudioProfileLifecycle")]
public sealed class SlotTypeChangeTests
{
    static readonly string[] SlotOrderProperties =
    {
        "XboxSlotOrder", "PlayStationSlotOrder", "ExtendedSlotOrder",
        "KeyboardMouseSlotOrder", "MidiSlotOrder", "NintendoSlotOrder", "VrSlotOrder"
    };

    [Fact]
    public void ASwitchToCustomExtendedAutomapsTheRawSurface()
        => SwitchAnXboxSlot(VirtualControllerType.Extended, [new PadSetting()], (vm, _, devices) =>
        {
            Assert.Equal(HMaestroProfileCatalog.CustomProfileId, vm.Pads[0].ProfileId);
            var authored = devices[0].GetPadSetting();
            Assert.False(string.IsNullOrEmpty(authored.GetRawMapping("RawBtn0")),
                "The switch authored no raw automap for an unlettered Extended profile.");
        });

    /// <summary>The rows follow the layout of the preset the controller gets,
    /// not of the one it had. A Nintendo controller has no trigger axis, so
    /// its layout put the right stick where Custom has the left trigger, and
    /// an Xbox controller's stands at eleven buttons.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Nintendo)]
    [InlineData(VirtualControllerType.Xbox)]
    [InlineData(VirtualControllerType.KeyboardMouse)]
    public void ASwitchToExtendedMapsAsANewExtendedControllerDoes(VirtualControllerType from)
        => SwitchAnXboxSlot(VirtualControllerType.Extended, [new PadSetting()], (vm, _, devices) =>
        {
            static string Rows(PadSetting ps) => string.Join(", ", (ps.RawMappingEntries ?? [])
                .Where(e => !string.IsNullOrEmpty(e.Value)).Select(e => e.Key + "=" + e.Value).Order(StringComparer.Ordinal));
            var made = new PadViewModel(1) { OutputType = VirtualControllerType.Extended };
            Assert.Equal(Rows(SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(devices[0].InstanceGuid),
                VirtualControllerType.Extended, made.ProfileId, made.ExtendedConfig)), Rows(devices[0].GetPadSetting()));
            Assert.Equal((2, 2, 1, 16), (vm.Pads[0].ExtendedConfig.ThumbstickCount, vm.Pads[0].ExtendedConfig.TriggerCount,
                vm.Pads[0].ExtendedConfig.PovCount, vm.Pads[0].ExtendedConfig.ButtonCount));
        }, from, buttons: 17);

    /// <summary>A new type writes the rows anew and starts the dead zones
    /// over (PadViewModel.ResetDeadZoneSettings). Everything else set on a
    /// device stays, on the device the page shows and on every other one.
    /// The automap gave each device a new setting with the defaults, and the
    /// rumble, the gyro with its calibration, the touchpad and the steering
    /// went without a word.</summary>
    [Fact]
    public void ANewTypeKeepsWhatIsSetOnEveryDevice()
    {
        // One setting of each card, for the first device and for the second.
        // The last three are kept with the raw mappings.
        (string Name, string[] Set)[] cards =
        [
            (nameof(PadSetting.ForceOverall), ["60", "40"]),
            (nameof(PadSetting.LeftMotorStrength), ["70", "30"]),
            (nameof(PadSetting.ImpulseLeftStrength), ["80", "20"]),
            (nameof(PadSetting.AudioRumbleSensitivity), ["6.0", "8.0"]),
            (nameof(PadSetting.RotationRange), ["540", "360"]),
            (nameof(PadSetting.LeftThumbSensitivityCurveX), ["0,0;0.5,0.2;1,1", "0,0;0.5,0.8;1,1"]),
            (nameof(PadSetting.GyroSensitivityH), ["2.5", "3.5"]),
            (nameof(PadSetting.GyroBiasPitch), ["0.5", "0.25"]),
            ("Stick0SteerKind", ["WindingStick", "AngleToAxisX"]),
            ("GyroTiltRange", ["45", "35"]),
            ("FlickStickTime", ["0.2", "0.3"]),
        ];
        static string Read(PadSetting ps, string name)
            => typeof(PadSetting).GetProperty(name) is { } property
                ? (string)property.GetValue(ps) : ps.GetRawMapping(name);
        PadSetting Tuned(int device)
        {
            var ps = new PadSetting
            {
                ButtonA = "Button 7", TouchpadClick = "Button 9",
                LeftThumbDeadZoneX = "20", RightTriggerDeadZone = "15",
                TouchpadSettings = [new() { DeviceGuid = "pad", Settings = new() { CooldownMs = 200 + device } }],
                MouseGestureSettings = [new() { DeviceGuid = "mouse", Settings = new() { CooldownMs = 300 + device } }],
            };
            foreach (var (name, set) in cards)
            {
                if (typeof(PadSetting).GetProperty(name) is { } property) property.SetValue(ps, set[device]);
                else ps.SetRawMapping(name, set[device]);
            }
            return ps;
        }

        SwitchAnXboxSlot(VirtualControllerType.PlayStation, [Tuned(0), Tuned(1)], (_, settings, devices) =>
        {
            // The next save writes the page's values into the device it shows.
            settings.UpdatePadSettingsFromViewModels();
            var lost = new List<string>();
            for (int device = 0; device < 2; device++)
            {
                var ps = devices[device].GetPadSetting();
                foreach (var (name, set) in cards)
                    if (Read(ps, name) != set[device])
                        lost.Add($"{device}: {name} {set[device]} is '{Read(ps, name)}'");
                if (ps.TouchpadSettings?.SingleOrDefault()?.Settings.CooldownMs != 200 + device) lost.Add($"{device}: touchpad");
                if (ps.MouseGestureSettings?.SingleOrDefault()?.Settings.CooldownMs != 300 + device) lost.Add($"{device}: mouse gestures");
            }
            Assert.True(lost.Count == 0, string.Join(Environment.NewLine, lost));
            foreach (var ps in devices.Select(device => device.GetPadSetting()))
                Assert.Equal(("0", "0"), (ps.LeftThumbDeadZoneX, ps.RightTriggerDeadZone));
            // The rows are the new type's, none of the old ones among them.
            var rows = SettingsManager.SlotMappingSets[0].Rows;
            Assert.Equal(devices.Select(device => (device.InstanceGuid.ToString(), "Button 0")),
                rows.Single(row => row.Target == "ButtonA").Sources.Select(source => (source.DeviceGuid, source.Descriptor)));
            Assert.DoesNotContain(rows, row => row.Target == "TouchpadClick" && row.Sources.Count > 0);
        });
    }

    static void SwitchAnXboxSlot(VirtualControllerType type, PadSetting[] onTheSlot,
        Action<MainViewModel, SettingsService, UserSetting[]> check, VirtualControllerType from = VirtualControllerType.Xbox, int buttons = 12)
    {
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { SwitchAnXboxSlotHere(type, onTheSlot, check, from, buttons); } catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)), "The type change did not finish.");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    static void SwitchAnXboxSlotHere(VirtualControllerType type, PadSetting[] onTheSlot,
        Action<MainViewModel, SettingsService, UserSetting[]> check, VirtualControllerType from, int buttons)
    {
        var oldSettings = SettingsManager.UserSettings;
        var oldDevices = SettingsManager.UserDevices;
        var oldSets = SettingsManager.SlotMappingSets;
        var oldCreated = SettingsManager.SlotCreated;
        var oldEnabled = SettingsManager.SlotEnabled;
        var oldAfter = SettingsService.AfterMappingSetsRefreshed;
        var orders = SlotOrderProperties
            .Select(name => typeof(SettingsManager).GetProperty(name)!)
            .Select(property => (Property: property, Value: property.GetValue(null)))
            .ToList();
        InputService input = null;
        try
        {
            foreach (var (property, _) in orders) property.SetValue(null, new List<int>());
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = Enumerable.Range(0, 16).Select(_ => new MappingSet()).ToArray();
            SettingsManager.SlotCreated = new bool[16];
            SettingsManager.SlotEnabled = new bool[16];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;

            // Gamepad-shaped devices, so the automap has something to bind.
            var objects = new List<DeviceObjectItem>();
            for (int i = 0; i < 6; i++)
                objects.Add(new DeviceObjectItem { InputIndex = i, ObjectType = DeviceObjectTypeFlags.AbsoluteAxis });
            for (int i = 0; i < buttons; i++)
                objects.Add(new DeviceObjectItem { InputIndex = i, ObjectType = DeviceObjectTypeFlags.PushButton });
            objects.Add(new DeviceObjectItem { InputIndex = 0, ObjectType = DeviceObjectTypeFlags.PointOfViewController });
            foreach (var ps in onTheSlot)
            {
                var id = Guid.NewGuid();
                SettingsManager.UserDevices.Items.Add(new UserDevice
                {
                    InstanceGuid = id, ProductGuid = id, ProductName = "Test pad", InstanceName = "Test pad",
                    CapType = (int)InputDeviceType.Gamepad, IsOnline = true, IsEnabled = true,
                    DeviceObjects = objects.ToArray(),
                });
                var setting = new UserSetting { InstanceGuid = id, ProductGuid = id, MapTo = 0, IsEnabled = true };
                ps.UpdateChecksum();
                setting.SetPadSetting(ps);
                SettingsManager.UserSettings.Items.Add(setting);
            }

            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            input = new InputService(vm) { SettingsService = settings };
            vm.Pads[0].OutputType = from;
            // The controller's page shows the first device, as it does before
            // a user changes the type.
            input.RefreshDeviceList();
            Assert.Equal(onTheSlot.Length, vm.Pads[0].MappedDevices.Count);

            var window = (PadForge.MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(PadForge.MainWindow));
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PadForge.MainWindow).GetField("_viewModel", fields)!.SetValue(window, vm);
            typeof(PadForge.MainWindow).GetField("_settingsService", fields)!.SetValue(window, settings);
            typeof(PadForge.MainWindow).GetField("_inputService", fields)!.SetValue(window, input);
            typeof(PadForge.MainWindow).GetMethod("ChangeSlotType", fields)!.Invoke(window,
                [0, type]);

            Assert.Equal(type, vm.Pads[0].OutputType);
            check(vm, settings, SettingsManager.UserSettings.Items.ToArray());
        }
        finally
        {
            if (input != null)
            {
                PadForge.Resources.Strings.Strings.CultureChanged -=
                    (Action)Delegate.CreateDelegate(typeof(Action), input,
                        typeof(InputService).GetMethod("OnCultureChanged", BindingFlags.Instance | BindingFlags.NonPublic)!);
                input.Dispose();
            }
            foreach (var (property, value) in orders) property.SetValue(null, value);
            SettingsManager.UserSettings = oldSettings;
            SettingsManager.UserDevices = oldDevices;
            SettingsManager.SlotMappingSets = oldSets;
            SettingsManager.SlotCreated = oldCreated;
            SettingsManager.SlotEnabled = oldEnabled;
            SettingsService.AfterMappingSetsRefreshed = oldAfter;
        }
    }
}
