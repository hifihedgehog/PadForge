using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's settings in PadForge.xml (#599): the switch and
    /// the pad that shows ride each profile through the three hand-listed
    /// mirrors, the rest are app-wide, every one is marked dirty when it
    /// changes, has its reset, and comes back with a program's Undo.
    /// </summary>
    /// <summary>A new language makes the Labels, New Sticks and New D-Pads
    /// lists again, and their boxes push -1 as they lose the old words. The
    /// settings stay.</summary>
    [Collection("CultureSwitching")]
    public sealed class TouchControllerLanguageTests
    {
        [Fact]
        public void ANewLanguage_LeavesLabelsNewSticksAndNewDpads()
        {
            TouchControllerRendererTests.OnSta(() =>
            {
                var before = System.Globalization.CultureInfo.CurrentUICulture;
                try
                {
                    PadForge.Resources.Strings.Strings.ChangeCulture(System.Globalization.CultureInfo.GetCultureInfo("en"));
                    var d = new DashboardViewModel();
                    d.TouchControllerLabels = TouchControllerLabels.FollowMapping;
                    d.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
                    d.TouchControllerNewDpadWays = 4;
                    var boxes = new[]
                    {
                        ("LabelNames", nameof(DashboardViewModel.TouchControllerLabelsIndex)),
                        ("StickNames", nameof(DashboardViewModel.TouchControllerNewSticksIndex)),
                        ("DpadNames", nameof(DashboardViewModel.TouchControllerNewDpadsIndex)),
                    }.Select(b =>
                    {
                        var box = new System.Windows.Controls.ComboBox { DataContext = d };
                        box.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("TouchControllerPage." + b.Item1));
                        box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty,
                            new System.Windows.Data.Binding(b.Item2) { Mode = System.Windows.Data.BindingMode.TwoWay });
                        return box;
                    }).ToList();
                    Assert.Equal(new[] { 2, 1, 1 }, boxes.Select(b => b.SelectedIndex));
                    string english = d.TouchControllerPage.LabelNames[2];
                    PadForge.Resources.Strings.Strings.ChangeCulture(System.Globalization.CultureInfo.GetCultureInfo("de"));
                    Assert.NotEqual(english, d.TouchControllerPage.LabelNames[2]);
                    Assert.Equal(TouchControllerLabels.FollowMapping, d.TouchControllerLabels);
                    Assert.Equal(TouchControllerNewStick.Fixed, d.TouchControllerNewSticks);
                    Assert.Equal(4, d.TouchControllerNewDpadWays);
                    GC.KeepAlive(boxes);
                }
                finally { PadForge.Resources.Strings.Strings.ChangeCulture(before); }
            });
        }
    }

    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerSettingsTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
        private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly List<int> _xbox = SettingsManager.XboxSlotOrder;
        private readonly List<int> _playStation = SettingsManager.PlayStationSlotOrder;
        private readonly List<int> _extended = SettingsManager.ExtendedSlotOrder;
        private readonly List<int> _kbm = SettingsManager.KeyboardMouseSlotOrder;
        private readonly List<int> _midi = SettingsManager.MidiSlotOrder;
        private readonly TouchControllerPadData[] _pads = TouchControllerPads.Saved();

        public TouchControllerSettingsTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
            Array.Clear(SettingsManager.SlotEnabled, 0, SettingsManager.SlotEnabled.Length);
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotEnabled[0] = true;
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.XboxSlotOrder = new List<int> { 0 };
            SettingsManager.PlayStationSlotOrder = new List<int>();
            SettingsManager.ExtendedSlotOrder = new List<int>();
            SettingsManager.KeyboardMouseSlotOrder = new List<int>();
            SettingsManager.MidiSlotOrder = new List<int>();
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
            Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
            SettingsManager.SlotMappingSets = _sets;
            SettingsManager.XboxSlotOrder = _xbox;
            SettingsManager.PlayStationSlotOrder = _playStation;
            SettingsManager.ExtendedSlotOrder = _extended;
            SettingsManager.KeyboardMouseSlotOrder = _kbm;
            SettingsManager.MidiSlotOrder = _midi;
            TouchControllerPads.Load(_pads);
        }

        private static AppSettingsData BuildApp(SettingsService settings)
            => (AppSettingsData)typeof(SettingsService).GetMethod("BuildAppSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(settings, null);

        private static void LoadApp(SettingsService settings, AppSettingsData data)
            => typeof(SettingsService).GetMethod("LoadAppSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(settings, new object[] { data });

        private static string WriteFile(AppSettingsData app)
        {
            var serializer = new XmlSerializer(typeof(SettingsFileData));
            using var writer = new StringWriter();
            serializer.Serialize(writer, new SettingsFileData { AppSettings = app });
            return writer.ToString();
        }

        private static SettingsFileData ReadFile(string xml)
        {
            var serializer = new XmlSerializer(typeof(SettingsFileData));
            using var reader = new StringReader(xml);
            var data = (SettingsFileData)serializer.Deserialize(reader);
            data.MigrateLegacySchema();
            return data;
        }

        // The values a test sets, none of them a default.
        private static void SetValues(DashboardViewModel d)
        {
            d.EnableTouchController = true;
            d.TouchControllerPadId = "a1b2c3";
            d.TouchControllerOpacity = 0.35;
            d.TouchControllerFadeIdleSeconds = 12;
            d.TouchControllerFadeWhileOtherPlays = true;
            d.TouchControllerSize = 1.4;
            d.TouchControllerLabels = TouchControllerLabels.FollowMapping;
            d.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
            d.TouchControllerNewDpadWays = 4;
            d.TouchControllerSlideBetweenButtons = false;
            d.TouchControllerPressSound = true;
            d.TouchControllerPressRumble = true;
            d.TouchControllerDisplay = @"\\.\DISPLAY2";
            d.TouchControllerHideFromRecordings = true;
        }

        private static void AssertAppValues(DashboardViewModel d)
        {
            Assert.Equal(0.35, d.TouchControllerOpacity);
            Assert.Equal(12, d.TouchControllerFadeIdleSeconds);
            Assert.True(d.TouchControllerFadeWhileOtherPlays);
            Assert.Equal(1.4, d.TouchControllerSize);
            Assert.Equal(TouchControllerLabels.FollowMapping, d.TouchControllerLabels);
            Assert.Equal(TouchControllerNewStick.Fixed, d.TouchControllerNewSticks);
            Assert.Equal(4, d.TouchControllerNewDpadWays);
            Assert.False(d.TouchControllerSlideBetweenButtons);
            Assert.True(d.TouchControllerPressSound);
            Assert.True(d.TouchControllerPressRumble);
            Assert.Equal(@"\\.\DISPLAY2", d.TouchControllerDisplay);
            Assert.True(d.TouchControllerHideFromRecordings);
        }

        private static void AssertDefaults(DashboardViewModel d)
        {
            Assert.False(d.EnableTouchController);
            Assert.Equal("", d.TouchControllerPadId);
            Assert.Equal(0.7, d.TouchControllerOpacity);
            Assert.Equal(0, d.TouchControllerFadeIdleSeconds);
            Assert.False(d.TouchControllerFadeWhileOtherPlays);
            Assert.Equal(1.0, d.TouchControllerSize);
            Assert.Equal(TouchControllerLabels.AsWritten, d.TouchControllerLabels);
            Assert.Equal(TouchControllerNewStick.Floating, d.TouchControllerNewSticks);
            Assert.Equal(8, d.TouchControllerNewDpadWays);
            Assert.True(d.TouchControllerSlideBetweenButtons);
            Assert.False(d.TouchControllerPressSound);
            Assert.False(d.TouchControllerPressRumble);
            Assert.Equal("", d.TouchControllerDisplay);
            Assert.False(d.TouchControllerHideFromRecordings);
        }

        /// <summary>Off, no pad, and every notice and fade off: the issue's
        /// defaults.</summary>
        [Fact]
        public void TheDefaults_AreOff_WithEveryNoticeAndFadeOff()
        {
            AssertDefaults(new MainViewModel().Dashboard);
            var data = new TouchControllerData();
            Assert.Equal(0.7, data.Opacity);
            Assert.Equal(0, data.FadeIdleSeconds);
            Assert.False(data.PressSound || data.PressRumble || data.FadeWhileOtherPlays || data.HideFromRecordings);
        }

        /// <summary>A file from before the Touch Controller has none of its
        /// elements and loads as the defaults. A file with them gets them
        /// back, through the actual save and load.</summary>
        [Fact]
        public void TheSettings_SurviveTheActualSaveAndLoad_AndAnOldFileReadsAsTheDefaults()
        {
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            SetValues(vm.Dashboard);
            var built = BuildApp(settings);
            Assert.True(built.EnableTouchController);
            Assert.Equal("a1b2c3", built.TouchControllerPadId);
            Assert.Equal(12, built.TouchController.FadeIdleSeconds);

            string xml = WriteFile(built);
            Assert.Contains("<EnableTouchController>true</EnableTouchController>", xml);
            Assert.Contains("<TouchControllerPadId>a1b2c3</TouchControllerPadId>", xml);
            Assert.Contains("<Labels>FollowMapping</Labels>", xml);
            Assert.Contains("<NewSticks>Fixed</NewSticks>", xml);
            var fresh = new MainViewModel();
            LoadApp(new SettingsService(fresh), ReadFile(xml).AppSettings);
            Assert.True(fresh.Dashboard.EnableTouchController);
            Assert.Equal("a1b2c3", fresh.Dashboard.TouchControllerPadId);
            AssertAppValues(fresh.Dashboard);

            // No pad chosen writes no pad element.
            vm.Dashboard.TouchControllerPadId = "";
            Assert.DoesNotContain("TouchControllerPadId", WriteFile(BuildApp(settings)));

            // A file from before.
            var old = ReadFile("<PadForgeSettings><AppSettings><EnableTouchpadOverlay>true</EnableTouchpadOverlay></AppSettings></PadForgeSettings>");
            Assert.Null(old.AppSettings.TouchController);
            Assert.False(old.AppSettings.EnableTouchController);
            Assert.Equal("", old.AppSettings.TouchControllerPadId);
            var loaded = new MainViewModel();
            SetValues(loaded.Dashboard);
            LoadApp(new SettingsService(loaded), old.AppSettings);
            AssertDefaults(loaded.Dashboard);
        }

        /// <summary>A hand-edited file's values come inside their ranges, and
        /// one that is no number reads as the default.</summary>
        [Fact]
        public void AnyValueOutsideItsRange_IsBroughtInside()
        {
            var data = new TouchControllerData
            {
                Opacity = 0, FadeIdleSeconds = -4, Size = double.NaN, Labels = (TouchControllerLabels)9,
                NewSticks = (TouchControllerNewStick)7, NewDpadWays = 6, Display = null,
            }.Normalize();
            Assert.Equal(0.1, data.Opacity);
            Assert.Equal(0, data.FadeIdleSeconds);
            Assert.Equal(1.0, data.Size);
            Assert.Equal(TouchControllerLabels.AsWritten, data.Labels);
            Assert.Equal(TouchControllerNewStick.Floating, data.NewSticks);
            Assert.Equal(8, data.NewDpadWays);
            Assert.Equal("", data.Display);
            Assert.Equal(600, new TouchControllerData { FadeIdleSeconds = 9000 }.Normalize().FadeIdleSeconds);
            Assert.Equal(2.0, new TouchControllerData { Size = 5 }.Normalize().Size);

            var d = new MainViewModel().Dashboard;
            d.TouchControllerOpacity = double.PositiveInfinity;
            Assert.Equal(0.7, d.TouchControllerOpacity);
            d.TouchControllerOpacityPercent = 3;
            Assert.Equal(0.1, d.TouchControllerOpacity);
            d.TouchControllerSizePercent = 150;
            Assert.Equal(1.5, d.TouchControllerSize);
            d.TouchControllerNewDpadsIndex = 1;
            Assert.Equal(4, d.TouchControllerNewDpadWays);
            d.TouchControllerNewDpadWays = 5;
            Assert.Equal(8, d.TouchControllerNewDpadWays);
            d.TouchControllerLabelsIndex = 2;
            Assert.Equal(TouchControllerLabels.FollowMapping, d.TouchControllerLabels);
            d.TouchControllerNewSticksIndex = 1;
            Assert.Equal(TouchControllerNewStick.Fixed, d.TouchControllerNewSticks);
            Assert.Equal(CommonPadStick.Fixed, TouchControllerData.StickModeOf(d.TouchControllerNewSticks));
            Assert.Equal(CommonPadStick.Floating, TouchControllerData.StickModeOf(TouchControllerNewStick.Floating));
        }

        private static class CommonPadStick
        {
            public const string Fixed = PadForge.Common.TouchController.TouchControllerControl.StickFixed;
            public const string Floating = PadForge.Common.TouchController.TouchControllerControl.StickFloating;
        }

        /// <summary>The switch and the pad ride each profile: the snapshot
        /// takes them, a profile applied puts them in, the active profile's
        /// snapshot and its saved state hold them, so a game's profile shows
        /// that game's pad. The app-wide settings are not the profile's.</summary>
        [Fact]
        public void TheSwitchAndThePad_RideEachProfile_ThroughTheThreeMirrors()
        {
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            var input = new InputService(vm) { SettingsService = settings };
            SetValues(vm.Dashboard);

            var snapshot = input.SnapshotCurrentProfile();
            Assert.True(snapshot.EnableTouchController);
            Assert.Equal("a1b2c3", snapshot.TouchControllerPadId);

            var fresh = new MainViewModel();
            var freshInput = new InputService(fresh) { SettingsService = new SettingsService(fresh) };
            freshInput.ApplyProfile(snapshot);
            Assert.True(fresh.Dashboard.EnableTouchController);
            Assert.Equal("a1b2c3", fresh.Dashboard.TouchControllerPadId);
            // The look is the app's, not the profile's.
            Assert.Equal(0.7, fresh.Dashboard.TouchControllerOpacity);

            // A profile from before it turns the Touch Controller off.
            freshInput.ApplyProfile(new ProfileData { Id = "old", Name = "Old" });
            Assert.False(fresh.Dashboard.EnableTouchController);
            Assert.Equal("", fresh.Dashboard.TouchControllerPadId);

            var active = new ProfileData { Id = "p1", Name = "Game" };
            SettingsManager.Profiles.Add(active);
            SettingsManager.ActiveProfileId = "p1";
            settings.UpdateActiveProfileSnapshot();
            Assert.True(active.EnableTouchController);
            Assert.Equal("a1b2c3", active.TouchControllerPadId);

            fresh.Dashboard.EnableTouchController = true;
            fresh.Dashboard.TouchControllerPadId = "ffee";
            SettingsManager.Profiles.Clear();
            var running = new ProfileData { Id = "p2", Name = "Other" };
            SettingsManager.Profiles.Add(running);
            SettingsManager.ActiveProfileId = "p2";
            freshInput.SaveActiveProfileState();
            Assert.True(running.EnableTouchController);
            Assert.Equal("ffee", running.TouchControllerPadId);

            // A profile's file keeps them, and a profile from before reads off.
            var serializer = new XmlSerializer(typeof(ProfileData));
            using var writer = new StringWriter();
            serializer.Serialize(writer, running);
            Assert.Contains("<TouchControllerPadId>ffee</TouchControllerPadId>", writer.ToString());
            using var reader = new StringReader("<ProfileData Id=\"x\"><Name>Old</Name></ProfileData>");
            var oldProfile = (ProfileData)serializer.Deserialize(reader);
            Assert.False(oldProfile.EnableTouchController);
            Assert.Equal("", oldProfile.TouchControllerPadId);
        }

        /// <summary>A program's Undo puts back the profile in force and the
        /// app settings as they were before its run of changes (#600): every
        /// Touch Controller setting comes back, and so do the pads.</summary>
        [Fact]
        public void AProgramsUndo_PutsEveryTouchControllerSettingBack()
        {
            TouchControllerPads.Load(null);
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            var input = new InputService(vm) { SettingsService = settings };
            string padId = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing));
            var kept = TouchControllerPads.Find(padId);
            var undo = new AssistantUndo(() => AssistantUndoStore.Take(input, settings),
                state => AssistantUndoStore.Restore(state, input, settings, vm, null));

            undo.BeginChange(7, "set_setting", "Touch Controller");
            SetValues(vm.Dashboard);
            Assert.True(TouchControllerPads.Delete(padId));
            string other = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.TouchArea));
            undo.UndoNewestOf(7);

            AssertDefaults(vm.Dashboard);
            Assert.True(kept.SameAs(TouchControllerPads.Find(padId)));
            Assert.Null(TouchControllerPads.Find(other));
            Assert.Single(TouchControllerPads.All());

            // And the other way: a run that put the defaults back is undone
            // to the values set before it.
            SetValues(vm.Dashboard);
            undo.BeginChange(8, "set_setting", "Touch Controller");
            vm.Dashboard.LoadTouchController(null);
            vm.Dashboard.EnableTouchController = false;
            vm.Dashboard.TouchControllerPadId = "";
            undo.UndoNewestOf(8);
            Assert.True(vm.Dashboard.EnableTouchController);
            Assert.Equal("a1b2c3", vm.Dashboard.TouchControllerPadId);
            AssertAppValues(vm.Dashboard);
        }

        /// <summary>Every setting the file keeps marks it dirty when it
        /// changes, or a normal close, which saves only when dirty, loses it.</summary>
        [Fact]
        public void EverySetting_IsInTheWindowsDirtyAllowlist()
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            foreach (string name in DashboardViewModel.TouchControllerAppSettings
                .Concat(new[] { nameof(DashboardViewModel.EnableTouchController), nameof(DashboardViewModel.TouchControllerPadId) }))
                Assert.Contains("or nameof(DashboardViewModel." + name + ")", window);
            // Every app-wide one the data class keeps is on the list, by the
            // view model's name for it.
            // The pads mark it dirty through the store's Changed instead.
            var kept = typeof(TouchControllerData).GetProperties().Where(p => p.Name != nameof(TouchControllerData.Pads))
                .Select(p => "TouchController" + p.Name).OrderBy(n => n);
            Assert.Equal(kept, DashboardViewModel.TouchControllerAppSettings.OrderBy(n => n));
            Assert.Contains("PadForge.Common.TouchController.TouchControllerPads.Changed += _settingsService.MarkDirty;", window);
        }

        /// <summary>Each setting has its reset, which puts its default back
        /// and leaves the others as they are.</summary>
        [Fact]
        public void EverySettingHasAReset_ThatPutsItsDefaultBack()
        {
            var resets = new[]
            {
                nameof(DashboardViewModel.EnableTouchController), nameof(DashboardViewModel.TouchControllerOpacity),
                nameof(DashboardViewModel.TouchControllerFadeIdleSeconds), nameof(DashboardViewModel.TouchControllerFadeWhileOtherPlays),
                nameof(DashboardViewModel.TouchControllerSize), nameof(DashboardViewModel.TouchControllerLabelsIndex),
                nameof(DashboardViewModel.TouchControllerNewSticksIndex), nameof(DashboardViewModel.TouchControllerNewDpadsIndex),
                nameof(DashboardViewModel.TouchControllerSlideBetweenButtons), nameof(DashboardViewModel.TouchControllerPressSound),
                nameof(DashboardViewModel.TouchControllerPressRumble), nameof(DashboardViewModel.TouchControllerDisplay),
                nameof(DashboardViewModel.TouchControllerHideFromRecordings),
            };
            var vm = new MainViewModel();
            var d = vm.Dashboard;
            SetValues(d);
            foreach (string name in resets)
            {
                Assert.True(d.ResetSettingCommand.CanExecute(name), name);
                d.ResetSettingCommand.Execute(name);
            }
            // The pad that shows is chosen by the Pads card's Pad Shown,
            // whose reset puts None back, no pad chosen (#599).
            Assert.Equal("a1b2c3", d.TouchControllerPadId);
            Assert.True(d.ResetSettingCommand.CanExecute(nameof(DashboardViewModel.TouchControllerPadId)));
            d.ResetSettingCommand.Execute(nameof(DashboardViewModel.TouchControllerPadId));
            Assert.Equal("", d.TouchControllerPadId);
            AssertDefaults(d);

            // One reset leaves the rest.
            SetValues(d);
            d.ResetSettingCommand.Execute(nameof(DashboardViewModel.TouchControllerSize));
            Assert.Equal(1.0, d.TouchControllerSize);
            Assert.Equal(0.35, d.TouchControllerOpacity);
            Assert.True(d.TouchControllerPressSound);

            // A percent box resets under the name it binds, and is told so.
            var told = new List<string>();
            d.PropertyChanged += (_, e) => told.Add(e.PropertyName);
            d.ResetSettingCommand.Execute(nameof(DashboardViewModel.TouchControllerOpacityPercent));
            Assert.Equal(0.7, d.TouchControllerOpacity);
            d.ResetSettingCommand.Execute(nameof(DashboardViewModel.TouchControllerSizePercent));
            Assert.Equal(1.0, d.TouchControllerSize);
            Assert.Contains(nameof(DashboardViewModel.TouchControllerSizePercent), told);
            Assert.Contains(nameof(DashboardViewModel.TouchControllerOpacityPercent), told);
        }



        /// <summary>A profile's details for a program list the Touch
        /// Controller among its extras that are on, as they list the
        /// Touchpad Overlay.</summary>
        [Fact]
        public void AProfilesDetails_NameTheTouchControllerWhenItIsOn()
        {
            string assistant = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Assistant.cs");
            Assert.Contains("if (data.EnableTouchController) detail.ExtrasOn.Add(s.Dashboard_TouchController);", assistant);
        }
    }
}
