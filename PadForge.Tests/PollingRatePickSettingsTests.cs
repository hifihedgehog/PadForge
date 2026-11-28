using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The level picked for this PC, saved beside the rate: a
    /// settings file with no saved rate owes a pick and keeps holding no
    /// rate until one lands, a pick goes into the file and comes back,
    /// and a file from before picks loads with its rate and no pick.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class PollingRatePickSettingsTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly List<string> _files = new();

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            foreach (string file in _files)
            {
                try { File.Delete(file); } catch { }
                try { Directory.Delete(Path.GetDirectoryName(file)); } catch { }
            }
        }

        private static (MainViewModel Vm, SettingsService Settings) Arrange()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var vm = new MainViewModel();
            return (vm, new SettingsService(vm));
        }

        private string TempFile()
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeRatePick_" + Guid.NewGuid().ToString("N"), "PadForge.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            _files.Add(path);
            return path;
        }

        private string OldFile(string appSettings)
        {
            string path = TempFile();
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<PadForgeSettings>\n  <Devices />\n  <UserSettings />\n"
                + "  <AppSettings>" + appSettings + "</AppSettings>\n</PadForgeSettings>");
            return path;
        }

        private static XElement App(string path)
            => XDocument.Load(path).Root.Elements().Single(e => e.Name.LocalName == "AppSettings");

        private static readonly PollingRatePick Example = new(500, 31.25, 4, new DateTime(2026, 11, 27), AtFirstLaunch: true);

        /// <summary>The bench switch PADFORGE_SETTINGS_FILE runs a copy of
        /// the settings file in place of the one beside the exe.</summary>
        [Fact]
        public void TheBenchSwitchNamesTheSettingsFile()
        {
            Assert.Equal("PADFORGE_SETTINGS_FILE", SettingsService.BenchSettingsFileVariable);
            string copy = Path.Combine(Path.GetTempPath(), "PadForgeRatePick_Copy", "PadForge.xml");
            Assert.Equal(copy, SettingsService.FindSettingsFile(copy));
            string beside = SettingsService.FindSettingsFile(null);
            Assert.Equal(AppDomain.CurrentDomain.BaseDirectory, Path.GetDirectoryName(beside) + Path.DirectorySeparatorChar);
            Assert.Equal(beside, SettingsService.FindSettingsFile("  "));
        }

        [Fact]
        public void AStartWithNoSettingsFile_OwesAPick()
        {
            var (vm, settings) = Arrange();
            settings.LoadOrStartFresh(Path.Combine(Path.GetTempPath(), "PadForgeRatePick_None_" + Guid.NewGuid().ToString("N"), "PadForge.xml"));
            Assert.True(vm.Settings.PollingRatePickOwed);
            Assert.Null(vm.Settings.PollingRatePick);
            Assert.Equal(InputManager.DefaultPollingRateHz, vm.Settings.PollingRateHz);
        }

        [Theory]
        [InlineData("", true, 1000)]
        [InlineData("<PollingRateHz>0</PollingRateHz>", true, 1000)]
        [InlineData("<PollingRateHz>4000</PollingRateHz>", false, 4000)]
        [InlineData("<PollingRateHz>1000</PollingRateHz>", false, 1000)]
        [InlineData("<PollingRateHz>1500</PollingRateHz>", false, 1500)]
        // A file from before PadForge 6 holds its interval, which is a rate.
        [InlineData("<PollingRateMs>2</PollingRateMs>", false, 500)]
        public void AFileOwesAPickOnlyWhenItHoldsNoRate(string element, bool owed, int hz)
        {
            var (vm, settings) = Arrange();
            settings.LoadFromFile(OldFile(element));
            Assert.Equal(owed, vm.Settings.PollingRatePickOwed);
            Assert.Equal(hz, vm.Settings.PollingRateHz);
            // A file from before picks holds none.
            Assert.Null(vm.Settings.PollingRatePick);
        }

        [Fact]
        public void AFileWithNoAppSettings_OwesAPick()
        {
            var (vm, settings) = Arrange();
            string path = TempFile();
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<PadForgeSettings>\n  <Devices />\n  <UserSettings />\n</PadForgeSettings>");
            settings.LoadFromFile(path);
            Assert.True(vm.Settings.PollingRatePickOwed);
        }

        [Fact]
        public void WhileAPickIsOwed_TheFileKeepsHoldingNoRate()
        {
            var (vm, settings) = Arrange();
            settings.LoadFromFile(OldFile(""));
            Assert.True(vm.Settings.PollingRatePickOwed);
            string path = TempFile();
            Assert.True(settings.SaveToFile(path));
            Assert.Equal("0", (string)App(path).Element("PollingRateHz"));
            Assert.Null(App(path).Element("PollingRatePickHz"));

            // Loaded again, it still owes the pick.
            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(path);
            Assert.True(vm2.Settings.PollingRatePickOwed);
        }

        [Fact]
        public void ARateChosenWhileAPickIsOwed_IsSavedAndEndsTheDebt()
        {
            var (vm, settings) = Arrange();
            settings.LoadFromFile(OldFile(""));
            vm.Settings.PollingRateHz = 250;
            Assert.False(vm.Settings.PollingRatePickOwed);
            string path = TempFile();
            Assert.True(settings.SaveToFile(path));
            Assert.Equal("250", (string)App(path).Element("PollingRateHz"));
        }

        [Fact]
        public void APick_GoesIntoTheFile_AndComesBack()
        {
            var (vm, settings) = Arrange();
            settings.LoadFromFile(OldFile(""));
            vm.Settings.TakePollingRatePick(Example, keepRate: false);
            Assert.False(vm.Settings.PollingRatePickOwed);
            Assert.Equal(500, vm.Settings.PollingRateHz);
            string path = TempFile();
            Assert.True(settings.SaveToFile(path));
            var app = App(path);
            Assert.Equal("500", (string)app.Element("PollingRateHz"));
            Assert.Equal("500", (string)app.Element("PollingRatePickHz"));
            Assert.Equal("31.25", (string)app.Element("PollingRatePickPassMicroseconds"));
            Assert.Equal("4", (string)app.Element("PollingRatePickProcessors"));
            Assert.Equal("2026-11-27", (string)app.Element("PollingRatePickDate"));
            Assert.Equal("true", (string)app.Element("PollingRatePickAtFirstLaunch"));

            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(path);
            Assert.Equal(Example, vm2.Settings.PollingRatePick);
            Assert.Equal(500, vm2.Settings.PollingRateHz);
            Assert.False(vm2.Settings.PollingRatePickOwed);
        }

        /// <summary>A pick that lands on the rate already set still reaches
        /// the file: the pick itself marks the settings changed.</summary>
        [Fact]
        public void APickOfTheRateAlreadySet_IsStillSaved()
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            int list = window.IndexOf("or nameof(SettingsViewModel.PollingRateHz)", StringComparison.Ordinal);
            Assert.True(list > 0);
            Assert.Contains("or nameof(SettingsViewModel.PollingRatePick)", window.Substring(list, 200));

            var vm = new SettingsViewModel();
            var changed = new List<string>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            Assert.Equal(1000, vm.PollingRateHz);
            vm.TakePollingRatePick(Example with { Hz = 1000 }, keepRate: false);
            Assert.DoesNotContain(nameof(SettingsViewModel.PollingRateHz), changed);
            Assert.Contains(nameof(SettingsViewModel.PollingRatePick), changed);
        }

        [Fact]
        public void AFirstLaunchPickKeepsARateChosenWhileItMeasured()
        {
            var vm = new SettingsViewModel { PollingRatePickOwed = true };
            vm.PollingRateHz = 2000;
            vm.TakePollingRatePick(Example, keepRate: true);
            Assert.Equal(2000, vm.PollingRateHz);
            Assert.Equal(Example, vm.PollingRatePick);
            Assert.False(vm.PollingRatePickOwed);
        }

        [Theory]
        [InlineData(500, 31.25, 4, "2026-11-27", true)]
        [InlineData(1500, 31.25, 4, "2026-11-27", false)]  // no level holds the rate
        [InlineData(0, 31.25, 4, "2026-11-27", false)]
        [InlineData(500, 0, 4, "2026-11-27", false)]
        [InlineData(500, double.NaN, 4, "2026-11-27", false)]
        [InlineData(500, double.PositiveInfinity, 4, "2026-11-27", false)]
        [InlineData(500, 31.25, 0, "2026-11-27", false)]
        [InlineData(500, 31.25, 4, null, false)]
        [InlineData(500, 31.25, 4, "27/11/2026", false)]
        public void APickIsReadOnlyWhenEveryFieldHoldsOne(int hz, double us, int cpus, string date, bool read)
        {
            var pick = PollingRateLevels.ReadPick(hz, us, cpus, date, atFirstLaunch: true);
            Assert.Equal(read, pick != null);
            if (read) Assert.Equal(Example, pick);
        }

        [Theory]
        [InlineData(true, 500)]
        [InlineData(false, 1000)]
        public void TheResetReturnsToTheLevelPickedForThisPc(bool picked, int expected)
        {
            var vm = new SettingsViewModel { PollingRateHz = 4000 };
            if (picked) vm.PollingRatePick = Example;
            vm.ResetSettingCommand.Execute(nameof(SettingsViewModel.PollingRateHz));
            Assert.Equal(expected, vm.PollingRateHz);
        }
    }
}
