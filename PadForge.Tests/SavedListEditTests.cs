using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Common.Input.Twitch;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The user's edit of a list the settings hold marks them as
    /// changed. The window saves at close only what is marked, and nothing
    /// marked a sound or icon package, so one added or taken off the list was
    /// forgotten at the next start when nothing else had changed. NFC tags,
    /// voice phrases, chat words and handheld buttons were saved only while
    /// the engine ran, and only then did a removed one take its mappings
    /// along. Loading the packages marks nothing, and listing a package again
    /// does only where its entry changes. The settings start here as PadForge
    /// starts them (SettingsService.Initialize), on a file in a temporary
    /// folder, and no engine runs.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class SavedListEditTests : IDisposable
    {
        private readonly SettingsCollection _userSettings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private readonly Func<IReadOnlyList<string>> _userPresets = HMaestroProfileCatalog.UserProfilesProvider;
        private readonly Action<string, byte[]> _calibration = Ds3PairingService.CalibrationStore;
        private readonly SlotOrdersScope _orders = new();

        private readonly List<(string Name, string Path)> _sounds = SoundPackageManager.SaveRegistry();
        private readonly List<(string Name, string Path)> _icons = IconPackageManager.SaveRegistry();
        private readonly List<(string Uid, string Name, int Button)> _tags = NfcTagRegistry.SaveRegistry();
        private readonly List<(string Phrase, string Name, int Button)> _phrases = VoicePhraseRegistry.SaveRegistry();
        private readonly List<(string Word, int Button)> _words = ChatCommandRegistry.SaveRegistry();
        private readonly List<HandheldButtonRegistry.Entry> _buttons = HandheldButtonRegistry.SaveRegistry();
        private readonly string _machine = HandheldButtonRegistry.MachineKey;

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "PadForge-saved-lists-" + Guid.NewGuid().ToString("N"));
        private readonly SettingsService _settings;

        public SavedListEditTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SoundPackageManager.LoadRegistry(null);
            IconPackageManager.LoadRegistry(null);
            NfcTagRegistry.LoadRegistry(null);
            VoicePhraseRegistry.LoadRegistry(null);
            ChatCommandRegistry.LoadRegistry(null);
            HandheldButtonRegistry.LoadRegistry(null, _machine);
            Directory.CreateDirectory(_folder);

            // A first start: the file is not there yet.
            _settings = new SettingsService(new MainViewModel());
            string bench = Environment.GetEnvironmentVariable(SettingsService.BenchSettingsFileVariable);
            Environment.SetEnvironmentVariable(SettingsService.BenchSettingsFileVariable, Path.Combine(_folder, "saved-lists.xml"));
            try { _settings.Initialize(); }
            finally { Environment.SetEnvironmentVariable(SettingsService.BenchSettingsFileVariable, bench); }
        }

        public void Dispose()
        {
            // The events are static and would keep these settings listening.
            _settings.ListenToLists(false);

            SoundPackageManager.LoadRegistry(_sounds);
            IconPackageManager.LoadRegistry(_icons);
            NfcTagRegistry.LoadRegistry(_tags);
            VoicePhraseRegistry.LoadRegistry(_phrases);
            ChatCommandRegistry.LoadRegistry(_words);
            HandheldButtonRegistry.LoadRegistry(_buttons, _machine);

            _orders.Dispose();
            SettingsManager.UserSettings = _userSettings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            HMaestroProfileCatalog.UserProfilesProvider = _userPresets;
            Ds3PairingService.CalibrationStore = _calibration;
            try { Directory.Delete(_folder, recursive: true); } catch { }
        }

        private static readonly string[] Lists = { "sounds", "icons", "tags", "phrases", "words", "buttons" };

        /// <summary>A package file with a name in its manifest and one empty
        /// entry. Of an entry, listing a package reads the extension
        /// alone.</summary>
        private string Package(string file, string name, string entry)
        {
            string path = Path.Combine(_folder, file);
            using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
            using (var manifest = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                manifest.Write("{\"name\":\"" + name + "\"}");
            zip.CreateEntry(entry);
            return path;
        }

        /// <summary>Adds one entry to a list or takes it off again, through
        /// the call PadForge's own pages and dialogs make for it.</summary>
        private void Edit(string list, bool add)
        {
            switch (list)
            {
                case "sounds":
                    if (add) Assert.Equal("Clicks", SoundPackageManager.Register(Package("clicks.pfsounds", "Clicks", "click.wav")));
                    else SoundPackageManager.Unregister("Clicks");
                    break;
                case "icons":
                    if (add) Assert.Equal("Glyphs", IconPackageManager.Register(Package("glyphs.pficons", "Glyphs", "glyph.png")));
                    else IconPackageManager.Unregister("Glyphs");
                    break;
                case "tags":
                    if (add) Assert.Equal("Door", NfcTagRegistry.Register("04A2B91C7F6180", "Door"));
                    else NfcTagRegistry.Remove("04A2B91C7F6180");
                    break;
                case "phrases":
                    if (add) Assert.Equal("Fire", VoicePhraseRegistry.Register("open fire", "Fire"));
                    else VoicePhraseRegistry.Remove("open fire");
                    break;
                case "words":
                    if (add) Assert.NotEqual(-1, ChatCommandRegistry.Add("jump"));
                    else ChatCommandRegistry.Remove("jump");
                    break;
                case "buttons":
                    if (add) Assert.Equal(0, HandheldButtonRegistry.Register(new HandheldButtonRegistry.Entry { Name = "Back", Keys = new[] { 0x41 } }).Button);
                    else HandheldButtonRegistry.Remove(0);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(list), list, null);
            }
        }

        [Theory]
        [InlineData("sounds")]
        [InlineData("icons")]
        [InlineData("tags")]
        [InlineData("phrases")]
        [InlineData("words")]
        [InlineData("buttons")]
        public void AnEditOfASavedList_MarksTheSettings(string list)
        {
            Assert.False(_settings.IsDirty);

            Edit(list, add: true);
            Assert.True(_settings.IsDirty);

            Assert.True(_settings.Save());
            Assert.False(_settings.IsDirty);
            Edit(list, add: false);
            Assert.True(_settings.IsDirty);
        }

        /// <summary>The next entry added takes the lowest free button, so
        /// what was mapped to a removed one goes with it. The same button of
        /// another device stays.</summary>
        [Theory]
        [InlineData("tags")]
        [InlineData("phrases")]
        [InlineData("words")]
        [InlineData("buttons")]
        public void ARemovedEntry_TakesItsMappingsAlong(string list)
        {
            Edit(list, add: true);
            (int type, int button) = list switch
            {
                "tags" => (InputDeviceType.Nfc, Assert.Single(NfcTagRegistry.Tags).Button),
                "phrases" => (InputDeviceType.Microphone, Assert.Single(VoicePhraseRegistry.Phrases).Button),
                "words" => (InputDeviceType.TwitchChat, ChatCommandRegistry.ButtonFor("jump")),
                _ => (InputDeviceType.HandheldButtons, Assert.Single(HandheldButtonRegistry.Entries).Button),
            };
            var row = new UserDevice { InstanceGuid = list == "words" ? TwitchChatDevice.Identity : Guid.NewGuid(), CapType = type };
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), CapType = InputDeviceType.Gamepad };
            SettingsManager.UserDevices.Items.Add(row);
            SettingsManager.UserDevices.Items.Add(pad);
            MappingRow On(string target, UserDevice device) => new()
            {
                Target = target,
                Sources = { new MappingSource { Kind = "Direct", Descriptor = "Button " + button, DeviceGuid = device.InstanceGuid.ToString() } },
            };
            var set = SettingsManager.SlotMappingSets[0] = new MappingSet { Rows = { On("ButtonA", row), On("ButtonB", pad) } };

            Edit(list, add: false);

            Assert.Equal("ButtonB", Assert.Single(set.Rows).Target);
        }

        /// <summary>A second start of the same settings does not hear an edit
        /// twice.</summary>
        [Fact]
        public void AnEditIsHeardOnce_HoweverOftenTheSettingsListen()
        {
            _settings.ListenToLists(true);
            long before = _settings.AssignmentRevision;

            Edit("tags", add: true);

            Assert.Equal(before + 1, _settings.AssignmentRevision);
        }

        /// <summary>Packages added and nothing else changed, then PadForge
        /// closed and started again.</summary>
        [Fact]
        public void AnAddedPackage_IsThereAtTheNextStart()
        {
            Edit("sounds", add: true);
            Edit("icons", add: true);
            // What the window does at close.
            if (_settings.IsDirty) Assert.True(_settings.Save());

            SoundPackageManager.LoadRegistry(null);
            IconPackageManager.LoadRegistry(null);
            new SettingsService(new MainViewModel()).LoadOrStartFresh(_settings.SettingsFilePath);

            Assert.Equal("Clicks", Assert.Single(SoundPackageManager.Packages).Name);
            Assert.Equal("Glyphs", Assert.Single(IconPackageManager.Packages).Name);
        }

        [Fact]
        public void LoadingTheSavedPackages_DoesNotMark()
        {
            SoundPackageManager.LoadRegistry(new[] { ("Clicks", "clicks.pfsounds") });
            IconPackageManager.LoadRegistry(new[] { ("Glyphs", "glyphs.pficons") });
            Assert.False(_settings.IsDirty);

            // Positive control: the same list, edited.
            SoundPackageManager.Unregister("Clicks");
            Assert.True(_settings.IsDirty);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ListingAPackageAgain_MarksOnlyWhereItsEntryChanges(bool sounds)
        {
            string Register(string name) => sounds
                ? SoundPackageManager.Register(Package("again.pfsounds", name, "click.wav"))
                : IconPackageManager.Register(Package("again.pficons", name, "glyph.png"));

            Assert.Equal("First", Register("First"));
            Assert.True(_settings.Save());

            Assert.Equal("First", Register("First"));
            Assert.False(_settings.IsDirty);

            Assert.Equal("Second", Register("Second"));
            Assert.True(_settings.IsDirty);
        }

        [Fact]
        public void TakingOffAPackageThatIsNotListed_DoesNotMark()
        {
            SoundPackageManager.Unregister("Clicks");
            IconPackageManager.Unregister("Glyphs");
            Assert.False(_settings.IsDirty);
        }

        /// <summary>Reload on the Settings page loads the lists again. They
        /// come back as saved, and the load leaves nothing to save, also for
        /// the four lists that report a load as they report an edit.</summary>
        [Fact]
        public void AReload_BringsTheListsBackAsSaved_AndMarksNothing()
        {
            foreach (string list in Lists) Edit(list, add: true);
            Assert.True(_settings.Save());
            foreach (string list in Lists) Edit(list, add: false);
            Assert.True(_settings.IsDirty);

            _settings.Reload();

            Assert.False(_settings.IsDirty);
            Assert.Equal("Clicks", Assert.Single(SoundPackageManager.Packages).Name);
            Assert.Equal("Glyphs", Assert.Single(IconPackageManager.Packages).Name);
            Assert.Equal("Door", Assert.Single(NfcTagRegistry.Tags).Name);
            Assert.Equal("Fire", Assert.Single(VoicePhraseRegistry.Phrases).Name);
            Assert.NotEqual(-1, ChatCommandRegistry.ButtonFor("jump"));
            Assert.Equal("Back", Assert.Single(HandheldButtonRegistry.Entries).Name);
        }
    }
}
