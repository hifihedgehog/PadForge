using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// What a controller owns under its number and not on a device: its MIDI,
/// Keyboard + Mouse and layout settings, its macro sound volume, and the
/// devices its input pickers leave out. All of it goes along when the numbers
/// close up, and none of it stays for the next controller at a number.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class SlotOwnedSettingsTests
{
    private const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A program without controllers. Its slots are put back at the
    /// end.</summary>
    private sealed class Rig : IDisposable
    {
        private static readonly PropertyInfo[] Orders = new[]
        {
            nameof(SettingsManager.XboxSlotOrder), nameof(SettingsManager.PlayStationSlotOrder), nameof(SettingsManager.NintendoSlotOrder),
            nameof(SettingsManager.ExtendedSlotOrder), nameof(SettingsManager.KeyboardMouseSlotOrder), nameof(SettingsManager.MidiSlotOrder),
            nameof(SettingsManager.VrSlotOrder),
        }.Select(name => typeof(SettingsManager).GetProperty(name)).ToArray();

        private readonly object[] _orders = Orders.Select(p => p.GetValue(null)).ToArray();
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool[] _created = SettingsManager.SlotCreated, _enabled = SettingsManager.SlotEnabled;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly string[] _wires = Enumerable.Range(0, InputManager.MaxPads).Select(SettingsManager.GetWireStamp).ToArray();
        private readonly int[] _volumes = Enumerable.Range(0, InputManager.MaxPads).Select(SoundMacroService.GetSlotVolume).ToArray();

        public MainViewModel Vm { get; }
        public InputService Input { get; }
        public SettingsService Settings { get; }
        public DeviceService Devices { get; }

        public Rig(params VirtualControllerType[] types)
        {
            foreach (var order in Orders) order.SetValue(null, new List<int>());
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = Enumerable.Range(0, InputManager.MaxPads).Select(_ => new MappingSet()).ToArray();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            for (int i = 0; i < InputManager.MaxPads; i++) SettingsManager.StampNintendoWire(i, null);
            Vm = new MainViewModel();
            Settings = new SettingsService(Vm);
            Input = new InputService(Vm) { SettingsService = Settings };
            Devices = new DeviceService(Vm, Settings);
            for (int i = 0; i < types.Length; i++) Assert.Equal(i, Devices.CreateSlot(types[i]));
        }

        public void Delete(int slot)
        {
            var info = Devices.DeleteSlot(slot);
            Input.OnSlotDeleted(slot, info.Type, info.OldGroupPosition);
        }

        /// <summary>The layout the engine reads for a number, as a pass of
        /// the interface hands it over.</summary>
        public CustomControllerLayout Handed(int slot)
        {
            using var engine = new InputManager();
            var field = typeof(InputService).GetField("_inputManager", Own);
            field.SetValue(Input, engine);
            try
            {
                typeof(InputService).GetMethod("SyncExtendedConfigToSlot", Own).Invoke(Input, new object[] { slot, Vm.Pads[slot] });
                return engine.SlotCustomLayouts[slot];
            }
            finally { field.SetValue(Input, null); }
        }

        /// <summary>Its numbers of sticks, triggers, hats and buttons.</summary>
        public string EngineLayout(int slot)
        {
            var layout = Handed(slot);
            return $"{layout.Sticks}, {layout.Triggers}, {layout.Povs}, {layout.Buttons}";
        }

        public void Dispose()
        {
            for (int i = 0; i < Orders.Length; i++) Orders[i].SetValue(null, _orders[i]);
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            for (int i = 0; i < _wires.Length; i++) SettingsManager.StampNintendoWire(i, _wires[i]);
            // A page hands its volume to the sound service, which outlives the page.
            for (int i = 0; i < _volumes.Length; i++) SoundMacroService.SetSlotVolume(i, _volumes[i]);
        }
    }

    private static string Layout(PadViewModel page)
        => $"{page.ExtendedConfig.ThumbstickCount}, {page.ExtendedConfig.TriggerCount}, {page.ExtendedConfig.PovCount}, {page.ExtendedConfig.ButtonCount}";

    /// <summary>What a page holds under its number, in words.</summary>
    private static string Owned(PadViewModel page)
    {
        var (e, m, k) = (page.ExtendedConfig, page.MidiConfig, page.KbmConfig);
        return string.Join(Environment.NewLine,
            $"layout {Layout(page)}, customize {e.Customize}, name '{e.ProductString}' {e.OemNameOverride}, ids {e.VendorId} {e.ProductId}, force feedback {e.ForceFeedbackEnabled}, preset's report {e.KeepsPresetReport}, axes that count down '{e.AxesThatCountDown}'",
            $"midi channel {m.Channel}, controls {m.CcCount} from {m.StartCc}, notes {m.NoteCount} from {m.StartNote}, velocity {m.Velocity}, port '{m.OutputPort}' {m.OutputPortChosen}",
            $"keyboard and mouse {k.Surfaces}, {k.KeyboardDevice}, {k.MouseDevice}, {k.SocdMode}, {k.SocdPairs}",
            $"volume {page.SoundMasterVolume}, hidden '{page.GetHiddenPickerDeviceKeysJoined()}'",
            "rows " + string.Join(" ", page.Mappings.Select(row => row.TargetSettingName)));
    }

    /// <summary>Gives a page settings of its own, others for each
    /// <paramref name="salt"/>.</summary>
    private static void Tune(PadViewModel page, int salt)
    {
        page.SoundMasterVolume = 40 + salt;
        page.SetHiddenPickerDeviceKeys(new[] { "Pad " + salt });
        if (page.OutputType == VirtualControllerType.Midi)
        {
            page.MidiConfig.Channel = 4 + salt;
            page.MidiConfig.CcCount = 9 + salt;
            page.MidiConfig.NoteCount = 3 + salt;
            page.MidiConfig.Velocity = (byte)(90 + salt);
            page.MidiConfig.ChooseOutputPort("Port " + salt);
            page.RebuildMappings();
        }
        else if (page.OutputType == VirtualControllerType.KeyboardMouse)
        {
            page.KbmConfig.Surfaces = "MouseOnly";
            page.KbmConfig.SocdMode = "LastWins";
            page.KbmConfig.SocdPairs = salt == 0 ? "65:68" : "87:83";
        }
        else if (page.OutputType == VirtualControllerType.Extended)
        {
            page.ExtendedConfig.ButtonCount = 20 + salt;
            page.ExtendedConfig.TriggerCount = 1;
            page.ExtendedConfig.PovCount = 2 + salt;
            page.ExtendedConfig.ProductString = "My pad " + salt;
            page.ExtendedConfig.VendorId = 0x1200 + salt;
            page.ExtendedConfig.ProductId = 0x3400 + salt;
            page.ExtendedConfig.OemNameOverride = true;
            page.ExtendedConfig.ForceFeedbackEnabled = !page.ExtendedConfig.ForceFeedbackEnabled;
            page.ExtendedConfig.Customize = true;
            page.ExtendedConfig.KeepsPresetReport = salt == 0;
            page.ExtendedConfig.AxesThatCountDown = salt == 0 ? "Z" : "Z Rz";
        }
    }

    public static IEnumerable<object[]> TypesAndEnds =>
        from type in new[] { VirtualControllerType.Xbox, VirtualControllerType.Nintendo, VirtualControllerType.Extended, VirtualControllerType.KeyboardMouse, VirtualControllerType.Midi }
        from gone in new[] { 0, 1 }
        select new object[] { type, gone };

    /// <summary>One of two controllers goes. The one that is left has its
    /// own settings, and the next one at the number left over has those of a
    /// new controller, whichever of the two went.</summary>
    [Theory]
    [MemberData(nameof(TypesAndEnds))]
    public void AControllersOwnSettingsGoWithIt_AndNoneStayForTheNextOne(VirtualControllerType type, int gone)
    {
        string made;
        using (var fresh = new Rig(type, type)) made = Owned(fresh.Vm.Pads[1]);

        using var rig = new Rig(type, type);
        Tune(rig.Vm.Pads[0], 0);
        Tune(rig.Vm.Pads[1], 1);
        string left = Owned(rig.Vm.Pads[1 - gone]);
        Assert.NotEqual(made, left);

        rig.Delete(gone);
        Assert.Equal(left, Owned(rig.Vm.Pads[0]));

        Assert.Equal(1, rig.Devices.CreateSlot(type));
        Assert.Equal(made, Owned(rig.Vm.Pads[1]));
    }

    /// <summary>The first of two Nintendo controllers goes. The one behind
    /// it keeps its layout, on its page and in the engine.</summary>
    [Fact]
    public void ANintendoControllerThatMovesUpKeepsItsLayout()
    {
        using var rig = new Rig(VirtualControllerType.Nintendo, VirtualControllerType.Nintendo);
        Assert.Equal("2, 0, 1, 14", Layout(rig.Vm.Pads[1]));

        rig.Delete(0);

        Assert.Equal("2, 0, 1, 14", Layout(rig.Vm.Pads[0]));
        Assert.Equal("2, 0, 1, 14", rig.EngineLayout(0));
        Assert.Equal(1, rig.Devices.CreateSlot(VirtualControllerType.Nintendo));
        Assert.Equal("2, 0, 1, 14", Layout(rig.Vm.Pads[1]));
        Assert.Equal("2, 0, 1, 14", rig.EngineLayout(1));
    }

    /// <summary>The engine gets the axes that count down which a controller
    /// names, and none for a controller saved without them.</summary>
    [Theory]
    [InlineData("Z Rz Y")]
    [InlineData("")]
    public void TheEngineGetsTheAxesAControllerNames(string named)
    {
        using var rig = new Rig(VirtualControllerType.Extended);
        rig.Vm.Pads[0].ProfileId = "logitech-g29";
        rig.Vm.Pads[0].ExtendedConfig.AxesThatCountDown = named;

        Assert.Equal(named, rig.Handed(0).AxesThatCountDown);
    }

    /// <summary>A Nintendo controller names the same axes after a profile
    /// brought it back and after the program read its settings file. The first
    /// one here was saved through 7.0.0 and names none, the second was picked
    /// since, and the preset of the third has none.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANintendoControllerKeepsTheAxesItNames(bool byFile)
    {
        using var rig = new Rig(VirtualControllerType.Nintendo, VirtualControllerType.Nintendo, VirtualControllerType.Nintendo);
        var (first, second) = (rig.Vm.Pads[0], rig.Vm.Pads[1]);
        first.ProfileId = second.ProfileId = "switch2-pro-controller";
        first.ExtendedConfig.AxesThatCountDown = "";
        string[] named = { "", "Y Rz", "" };
        string[] Names(MainViewModel vm) => vm.Pads.Take(3).Select(page => page.ExtendedConfig.AxesThatCountDown).ToArray();
        Assert.Equal(named, Names(rig.Vm));
        var layouts = rig.Vm.Pads.Take(3).Select(Layout).ToArray();
        var profile = rig.Input.SnapshotCurrentProfile();
        Assert.Equal(1, Assert.Single(profile.ExtendedConfigs).SlotIndex);

        var after = rig.Vm;
        if (byFile)
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeNintendoAxes_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                Assert.True(rig.Settings.SaveToFile(path));
                after = new MainViewModel();
                new SettingsService(after).LoadFromFile(path);
            }
            finally { File.Delete(path); }
        }
        else
        {
            first.ExtendedConfig.AxesThatCountDown = "Y Rz";
            second.ExtendedConfig.AxesThatCountDown = "";
            rig.Input.ApplyProfile(profile);
        }

        Assert.Equal(named, Names(after));
        Assert.Equal(layouts, after.Pads.Take(3).Select(Layout));
    }

    /// <summary>A profile that 7.0.0 saved holds nothing of a Nintendo
    /// controller's layout. Its controllers name no axis, whatever the ones
    /// before them named.</summary>
    [Fact]
    public void ANintendoControllerOfAnOlderProfileNamesNoAxis()
    {
        using var rig = new Rig(VirtualControllerType.Nintendo);
        rig.Vm.Pads[0].ProfileId = "switch2-pro-controller";
        Assert.Equal("Y Rz", rig.Vm.Pads[0].ExtendedConfig.AxesThatCountDown);
        var profile = rig.Input.SnapshotCurrentProfile();
        profile.ExtendedConfigs = null;

        rig.Input.ApplyProfile(profile);

        Assert.Equal("", rig.Vm.Pads[0].ExtendedConfig.AxesThatCountDown);
    }

    /// <summary>Two profiles, one with two Nintendo or Extended controllers
    /// and one with fewer. Back and forth, each controller has the layout of
    /// its preset, one that comes back to a number it was deleted from
    /// among them.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Nintendo, "2, 0, 1, 14")]
    [InlineData(VirtualControllerType.Extended, "2, 2, 1, 16")]
    public void AProfileBringsItsControllersWithTheirLayouts(VirtualControllerType type, string layout)
    {
        using var rig = new Rig(type, type);
        var two = rig.Input.SnapshotCurrentProfile();
        rig.Delete(1);
        var one = rig.Input.SnapshotCurrentProfile();
        rig.Delete(0);
        var none = rig.Input.SnapshotCurrentProfile();

        foreach (var (profile, controllers) in new[] { (two, 2), (one, 1), (two, 2), (none, 0), (one, 1), (two, 2) })
        {
            rig.Input.ApplyProfile(profile);
            Assert.Equal(controllers, SettingsManager.SlotCreated.Count(made => made));
            for (int slot = 0; slot < controllers; slot++)
            {
                Assert.Equal(layout, Layout(rig.Vm.Pads[slot]));
                Assert.Equal(layout, rig.EngineLayout(slot));
            }
        }
    }

    /// <summary>A profile without a controller at a number takes that
    /// controller's settings off its page. The next one made there has the
    /// settings of a new one.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Extended)]
    [InlineData(VirtualControllerType.KeyboardMouse)]
    [InlineData(VirtualControllerType.Midi)]
    public void AProfileWithFewerControllersLeavesNoneOfTheirSettings(VirtualControllerType type)
    {
        string made;
        using (var fresh = new Rig(type, type)) made = Owned(fresh.Vm.Pads[1]);

        using var rig = new Rig(type);
        var one = rig.Input.SnapshotCurrentProfile();
        Assert.Equal(1, rig.Devices.CreateSlot(type));
        Tune(rig.Vm.Pads[1], 1);
        var both = rig.Input.SnapshotCurrentProfile();
        string tuned = Owned(rig.Vm.Pads[1]);

        rig.Input.ApplyProfile(one);
        // The volume and the pickers stay on the page, which no profile names.
        rig.Vm.Pads[1].SoundMasterVolume = 100;
        rig.Vm.Pads[1].SetHiddenPickerDeviceKeys(null);
        Assert.Equal(1, rig.Devices.CreateSlot(type));
        Assert.Equal(made, Owned(rig.Vm.Pads[1]));

        // What the profile holds comes back with it.
        rig.Input.ApplyProfile(both);
        rig.Vm.Pads[1].SoundMasterVolume = 41;
        rig.Vm.Pads[1].SetHiddenPickerDeviceKeys(new[] { "Pad 1" });
        Assert.Equal(tuned, Owned(rig.Vm.Pads[1]));
    }

    /// <summary>A controller keeps its Keyboard + Mouse settings while it has
    /// another type, and they go along to its new number.</summary>
    [Fact]
    public void ParkedKeyboardAndMouseSettingsGoAlong()
    {
        using var rig = new Rig(VirtualControllerType.Xbox, VirtualControllerType.KeyboardMouse);
        var page = rig.Vm.Pads[1];
        Tune(page, 1);
        page.OutputType = VirtualControllerType.Xbox;
        var parked = (page.KbmConfig.Surfaces, page.KbmConfig.SocdMode, page.KbmConfig.SocdPairs);
        Assert.Equal(("MouseOnly", "LastWins", "87:83"), parked);

        rig.Delete(0);

        page = rig.Vm.Pads[0];
        Assert.Equal(parked, (page.KbmConfig.Surfaces, page.KbmConfig.SocdMode, page.KbmConfig.SocdPairs));
    }

    /// <summary>A settings file can hold the preset's own name and IDs as
    /// if the user had typed them. They are read as none of the user's, so
    /// the next preset goes out under its own. A name and IDs of the user's
    /// stay.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void APresetsOwnNameAndIdsAreNotTheUsers(bool byProfile, bool typed)
    {
        using var rig = new Rig(VirtualControllerType.Extended);
        var page = rig.Vm.Pads[0];
        page.ProfileId = "logitech-g29";
        var preset = HMaestroProfileCatalog.GetProfileById(page.ProfileId);
        string name = string.IsNullOrEmpty(preset.ProductString) ? preset.Name : preset.ProductString;
        Assert.False(string.IsNullOrEmpty(name));
        var profile = rig.Input.SnapshotCurrentProfile();
        var stored = Assert.Single(profile.ExtendedConfigs);
        (stored.ProductString, stored.VendorId, stored.ProductId) = typed ? ("My wheel", 0x1234, 0x5678) : (name, preset.VendorId, preset.ProductId);

        if (byProfile) rig.Input.ApplyProfile(profile);
        else SettingsService.ApplyExtendedConfigs(rig.Vm.Pads, profile.ExtendedConfigs);
        page.ProfileId = "logitech-g27";

        Assert.Equal(typed ? ("My wheel", 0x1234, 0x5678) : ("", 0, 0),
            (page.ExtendedConfig.ProductString, page.ExtendedConfig.VendorId, page.ExtendedConfig.ProductId));
    }

    /// <summary>Which report a controller sends and whether it has force
    /// feedback are its own with Customize off as well, for when Customize
    /// comes on again. One that was cloned one to one from a device has the
    /// plain report of its counts, on a preset with force feedback and on one
    /// without. That is so after another controller is deleted, after a profile
    /// or the settings file brought it back, and where its settings are
    /// pasted.</summary>
    [Theory]
    [InlineData("delete", "sidewinder-force-feedback-2")]
    [InlineData("delete", "logitech-g29")]
    [InlineData("profile", "sidewinder-force-feedback-2")]
    [InlineData("profile", "logitech-g29")]
    [InlineData("settings file", "sidewinder-force-feedback-2")]
    [InlineData("settings file", "logitech-g29")]
    [InlineData("paste", "sidewinder-force-feedback-2")]
    [InlineData("paste", "logitech-g29")]
    public void AControllerKeepsItsReportWithCustomizeOnAndOff(string way, string preset)
    {
        static string Report(PadViewModel page)
            => $"customize {page.ExtendedConfig.Customize}, preset's report {page.ExtendedConfig.KeepsPresetReport}, force feedback {page.ExtendedConfig.ForceFeedbackEnabled}";
        using var rig = new Rig(Enumerable.Repeat(VirtualControllerType.Extended, 9).ToArray());
        var pages = rig.Vm.Pads.Take(9).ToArray();
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].ProfileId = preset;
            if (i == 0) continue;
            var config = pages[i].ExtendedConfig;
            config.Customize = ((i - 1) & 4) != 0;
            config.KeepsPresetReport = ((i - 1) & 2) != 0;
            config.ForceFeedbackEnabled = ((i - 1) & 1) != 0;
        }
        var had = pages.Skip(1).Select(Report).ToArray();
        Assert.Equal(8, had.Distinct().Count());

        IEnumerable<PadViewModel> after = pages.Skip(1);
        if (way == "delete")
        {
            rig.Delete(0);
            after = pages.Take(8);
        }
        else if (way == "profile")
        {
            var profile = rig.Input.SnapshotCurrentProfile();
            foreach (var config in pages.Select(page => page.ExtendedConfig))
                (config.Customize, config.KeepsPresetReport, config.ForceFeedbackEnabled) = (!config.Customize, !config.KeepsPresetReport, !config.ForceFeedbackEnabled);
            rig.Input.ApplyProfile(profile);
        }
        else if (way == "settings file")
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeKeptReport_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                Assert.True(rig.Settings.SaveToFile(path));
                var again = new MainViewModel();
                new SettingsService(again).LoadFromFile(path);
                after = again.Pads.Skip(1).Take(8);
            }
            finally { File.Delete(path); }
        }

        string[] has = way != "paste" ? after.Select(Report).ToArray() : Enumerable.Range(1, 8).Select(slot =>
        {
            // The clipboard holds JSON.
            string copied = System.Text.Json.JsonSerializer.Serialize(rig.Settings.BuildExtendedConfigSnapshotForSlot(slot));
            rig.Settings.ApplyExtendedConfigToSlot(0, System.Text.Json.JsonSerializer.Deserialize<ExtendedSlotConfigData>(copied),
                VirtualControllerType.Extended, preset);
            return Report(pages[0]);
        }).ToArray();
        Assert.Equal(had, has);
    }

    /// <summary>A page whose controller is gone holds the settings already.
    /// A profile that leaves it alone tells nobody of a change.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Nintendo)]
    [InlineData(VirtualControllerType.Extended)]
    [InlineData(VirtualControllerType.KeyboardMouse)]
    [InlineData(VirtualControllerType.Midi)]
    public void ANumberWithoutAControllerHearsNothingOfTheNextProfile(VirtualControllerType type)
    {
        using var rig = new Rig(VirtualControllerType.Xbox, type);
        Tune(rig.Vm.Pads[1], 1);
        rig.Delete(1);
        var profile = rig.Input.SnapshotCurrentProfile();
        var page = rig.Vm.Pads[1];
        var said = new List<string>();
        page.ExtendedConfig.PropertyChanged += (_, e) => said.Add("layout " + e.PropertyName);
        page.MidiConfig.PropertyChanged += (_, e) => said.Add("midi " + e.PropertyName);
        page.KbmConfig.PropertyChanged += (_, e) => said.Add("keyboard and mouse " + e.PropertyName);
        page.MappingsRebuilt += (_, _) => said.Add("rows");

        rig.Input.ApplyProfile(profile);

        Assert.Equal(Array.Empty<string>(), said);
    }
}
