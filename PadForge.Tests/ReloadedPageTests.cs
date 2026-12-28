using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Reload on the Settings page and the return to a default
    /// profile nobody saved both replace every controller's mapping set, as a
    /// profile switch does, and the controller's page follows. The mapping
    /// list of a controller with no device assigned stayed as it was after a
    /// Reload, and the next save wrote it over the file's rows. The Menus,
    /// Bass Shakers and SOCD cards stayed on the set that was gone, so an edit
    /// there was lost or wrote that set's entries into the new one, and the
    /// Keep Awake card showed the settings from before. The services are wired
    /// as the window wires them.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class ReloadedPageTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private readonly bool _stale = InputService.VmMappingsStale;
        private readonly bool _reloading = InputService.SuppressMappingEditPush;
        private readonly Func<IReadOnlyList<string>> _userPresets = HMaestroProfileCatalog.UserProfilesProvider;
        private readonly SlotOrdersScope _orders = new(xbox: new[] { 0 });
        private readonly string _file = Path.Combine(Path.GetTempPath(), "PadForge-reloaded-page-" + Guid.NewGuid().ToString("N") + ".xml");

        private readonly PadViewModel _pad;
        private readonly SettingsService _store;
        private readonly InputService _service;
        private readonly List<string> _raised = new();

        public ReloadedPageTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            InputService.VmMappingsStale = false;
            InputService.SuppressMappingEditPush = false;

            var vm = new MainViewModel();
            _pad = vm.Pads[0];
            _pad.ProfileId = InputManager.GetDefaultProfileId(_pad.OutputType);
            _store = new SettingsService(vm);
            _service = new InputService(vm) { SettingsService = _store };
            // The file Reload reads.
            typeof(SettingsService).GetField("_settingsFilePath", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_store, _file);
        }

        public void Dispose()
        {
            _orders.Dispose();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            InputService.VmMappingsStale = _stale;
            InputService.SuppressMappingEditPush = _reloading;
            HMaestroProfileCatalog.UserProfilesProvider = _userPresets;
            File.Delete(_file);
            File.Delete(_file + ".bak");
        }

        /// <summary>Gives the controller a set and shows it on its page, as a
        /// change of its type or preset does.</summary>
        private void Show(MappingSet set)
        {
            SettingsManager.SlotMappingSets[0] = set;
            _pad.RebuildMappings();
            Assert.True(_pad.MappingsViewLoaded);
        }

        /// <summary>A set with one menu, one SOCD pair and a gain on the first
        /// Bass Shakers voice. The shakers stay off, so no output is
        /// opened.</summary>
        private static MappingSet Cards(string menu, string pair, int gain) => new()
        {
            Menus = { new MenuDefinitionEntry { Name = menu } },
            SocdPairs = pair,
            RumbleAudio = new RumbleAudioConfig
            {
                Voices = { new RumbleAudioVoice { Source = RumbleAudioConfig.SourceOrder[0], GainPercent = gain } },
            },
        };

        private string[] PairsShown() => _pad.SocdPairItems.Select(p => p.TargetA + ":" + p.TargetB).ToArray();

        private MappingItem ButtonA() => _pad.Mappings.Single(m => m.TargetSettingName == "ButtonA");

        /// <summary>A controller made by an import has mappings and no device.
        /// Its list goes back to the file's rows on a Reload, and so does the
        /// next save.</summary>
        [Fact]
        public void AReload_ReadsTheMappingsOfAControllerWithNoDevice()
        {
            Show(new MappingSet
            {
                Rows = { new MappingRow { Target = "ButtonA", Sources = { new MappingSource { Kind = "Direct", Descriptor = "Button 0" } } } },
            });
            Assert.True(_store.SaveToFile(_file));
            Assert.Equal("Button 0", ButtonA().SourceDescriptor);
            ButtonA().SourceDescriptor = "Button 5";
            ButtonA().MappingDeadZone = 70;

            _store.Reload();

            Assert.Equal(("Button 0", 50), (ButtonA().SourceDescriptor, ButtonA().MappingDeadZone));
            _store.UpdatePadSettingsFromViewModels();
            var row = Assert.Single(SettingsManager.SlotMappingSets[0].Rows, r => r.Target == "ButtonA");
            var source = Assert.Single(row.Sources);
            Assert.Equal(("Button 0", 50), (source.Descriptor, source.DeadZone));
        }

        /// <summary>The cards show the file's set after a Reload, and an edit
        /// in one of them lands there.</summary>
        [Fact]
        public void AReload_ShowsTheCardsOfTheFilesSet()
        {
            Show(Cards("Saved", "DPadLeft:DPadRight", 40));
            Assert.True(_store.SaveToFile(_file));
            Show(Cards("Later", "DPadUp:DPadDown", 90));
            Assert.Equal(90, _pad.RumbleAudioVoices[0].GainPercent);
            _pad.PropertyChanged += (_, e) => _raised.Add(e.PropertyName);

            _store.Reload();

            var set = SettingsManager.SlotMappingSets[0];
            Assert.Equal("Saved", Assert.Single(set.Menus).Name);
            Assert.Same(set.Menus[0], Assert.Single(_pad.Menus).Entry);
            Assert.Equal(new[] { "DPadLeft:DPadRight" }, PairsShown());
            Assert.Equal(40, _pad.RumbleAudioVoices[0].GainPercent);
            Assert.Contains(nameof(PadViewModel.KeepAwakeEnabled), _raised);

            _pad.SocdPairItems[0].TargetB = "DPadDown";
            Assert.Equal("DPadLeft:DPadDown", set.SocdPairs);
        }

        /// <summary>The default profile's own set has none of what the profile
        /// before it had on the cards.</summary>
        [Fact]
        public void ADefaultProfileNobodySaved_ShowsTheCardsOfItsOwnSet()
        {
            Show(Cards("Profile", "DPadLeft:DPadRight", 40));
            _pad.PropertyChanged += (_, e) => _raised.Add(e.PropertyName);
            Assert.Null(SettingsManager.PendingDefaultSnapshot);

            _service.ApplyDefaultProfile();

            Assert.Empty(_pad.Menus);
            Assert.Empty(PairsShown());
            Assert.Equal(100, _pad.RumbleAudioVoices[0].GainPercent);
            Assert.Contains(nameof(PadViewModel.KeepAwakeEnabled), _raised);
        }
    }
}
