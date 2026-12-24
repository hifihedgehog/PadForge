using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.Services.Catalog;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What the window gives an assistant's tools: the system read's rows as
    /// the Drivers card reads them, a controller's menus by their numbers, a
    /// profile export with no file in the user's temp folder, a recording's
    /// summary read within the recording reader's limits, and the tray's
    /// passing items only while its menu shows them.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class WindowAssistantReadTests
    {
        private static AssistantDriverState Row(SettingsViewModel s, string name)
            => Assert.Single(MainWindow.DriverRows(s), r => r.Name == name);

        /// <summary>SDL that did not load reads as not installed, with no
        /// version.</summary>
        [Fact]
        public void SdlThatDidNotLoad_ReadsNotInstalled()
        {
            var s = new SettingsViewModel();
            s.SdlVersion = "3.4.0";
            Assert.True(Row(s, "SDL").Installed);
            Assert.Equal("3.4.0", Row(s, "SDL").Version);
            s.SdlVersionState = SettingsViewModel.SdlVersionKind.NotFound;
            Assert.False(Row(s, "SDL").Installed);
            Assert.Null(Row(s, "SDL").Version);
        }

        /// <summary>Windows MIDI Services reads as there when either of its
        /// APIs runs, the one built into Windows included.</summary>
        [Fact]
        public void WindowsMidiServices_BuiltIntoWindows_ReadsInstalled()
        {
            var s = new SettingsViewModel { IsMidiRuntimeInstalled = false, ActiveMidiApi = MidiApiKind.InBox };
            Assert.True(Row(s, "Windows MIDI Services").Installed);
            Assert.Null(Row(s, "Windows MIDI Services").Version);
            s.ActiveMidiApi = MidiApiKind.Legacy;
            Assert.False(Row(s, "Windows MIDI Services").Installed);
            s.IsMidiRuntimeInstalled = true;
            s.MidiRuntimeVersion = "1.0.16";
            s.ActiveMidiApi = MidiApiKind.AppSdk;
            Assert.True(Row(s, "Windows MIDI Services").Installed);
            Assert.Equal("1.0.16", Row(s, "Windows MIDI Services").Version);
        }

        /// <summary>The list holds BthPS3, as the Drivers card does, with its
        /// version only while it is installed.</summary>
        [Fact]
        public void TheList_HoldsBthPS3()
        {
            var s = new SettingsViewModel { IsBthPS3Installed = false };
            Assert.False(Row(s, "BthPS3").Installed);
            Assert.Null(Row(s, "BthPS3").Version);
            s.IsBthPS3Installed = true;
            Assert.True(Row(s, "BthPS3").Installed);
        }

        /// <summary>A menu's row carries its number, which a macro's trigger
        /// and an Open Menu step name it by, and which is no place in the
        /// list.</summary>
        [Fact]
        public void AMenusRow_CarriesTheNumberThatMacrosNameItBy()
        {
            var wheel = new MenuDefinitionEntry { MenuId = 7, Name = "Wheel" };
            wheel.Items.Add(new MenuItemDefinition { Index = 1 });
            var rows = MainWindow.MenuRows(new[]
            {
                new MenuEditorItem(wheel),
                new MenuEditorItem(new MenuDefinitionEntry { MenuId = 2, Name = "Spells" }),
            });
            Assert.Equal(new[] { (7, "Wheel", 1), (2, "Spells", 0) }, rows.Select(r => (r.Number, r.Name.Text, r.Items)));
        }

        /// <summary>An export writes nothing into the user's temp folder, and
        /// its bytes are the profile's file.</summary>
        [Fact]
        public void AnExport_PutsNoFileInTheTempFolder()
        {
            var profile = new ProfileData { Id = "p-export", Name = "Export Test" };
            var seen = new List<string>();
            using var watch = new FileSystemWatcher(Path.GetTempPath(), "PadForge-export-*") { IncludeSubdirectories = false };
            watch.Created += (s, e) => { lock (seen) seen.Add(e.Name); };
            watch.EnableRaisingEvents = true;
            byte[] bytes = MainWindow.ExportFile(profile);
            Thread.Sleep(500);
            lock (seen) Assert.Empty(seen);
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            Assert.NotNull(zip.GetEntry("profile.xml"));
        }

        /// <summary>A recording's file is read within the reader's limits: a
        /// line past the longest is refused.</summary>
        [Fact]
        public void ARecordingWithAnEndlessLine_IsRefused()
        {
            string zip = Path.Combine(Path.GetTempPath(), "PadForge-summary-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (var file = new ZipArchive(File.Create(zip), ZipArchiveMode.Create))
                {
                    var entry = file.CreateEntry("recording.log");
                    using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    w.Write(new string('x', PadForge.Engine.Recording.BoundedLineReader.LongestLine * 4));
                }
                var refusal = Assert.Throws<AssistantRefusal>(() => MainWindow.SummaryOf(zip));
                Assert.Equal("internal", refusal.Code);
            }
            finally
            {
                File.Delete(zip);
            }
        }

        /// <summary>
        /// The test that reads the catalog under the app's resources.
        /// AutomationAssistantCatalogTests.WithPages makes PadForge's App
        /// through PageRenderDumpPages.WithApp and puts the dark theme on. The
        /// class above runs beside the other collections, where that App
        /// restyled windows other tests had open on their own threads and the
        /// dark theme stayed for the tests after it. So this runs in the
        /// WpfApplicationSingleton collection, which runs alone, as WithApp
        /// asks.
        /// </summary>
        [Collection("WpfApplicationSingleton")]
        public class CatalogTests
        {
            /// <summary>Mark the Recording is in the catalog only while a
            /// recording is captured, and Stop Remote Play only while somebody
            /// watches. A press of either at another time is refused. A press
            /// of the mark goes to the recorder's own Mark, as the tray's item
            /// does.</summary>
            [Fact]
            public void TheTraysPassingItems_AreInTheCatalogOnlyWhileItsMenuShowsThem()
            {
                var (mark, stop) = (TrayMenu.MarkShows, TrayMenu.StopShows);
                try
                {
                    AutomationAssistantCatalogTests.WithPages(p =>
                    {
                        string[] Tray() => p.Catalog.Find(null, "menu_item", 400).Places.Select(m => m.Id)
                            .Where(id => id.StartsWith("window.menuitem/Tray/", StringComparison.Ordinal)).Select(id => id[(id.LastIndexOf('/') + 1)..]).ToArray();
                        foreach (var (item, show) in new (string, Action<bool>)[]
                        {
                            ("Tray_MarkRecording", on => TrayMenu.MarkShows = () => on),
                            ("Tray_StopRemotePlay", on => TrayMenu.StopShows = () => on),
                        })
                        {
                            TrayMenu.MarkShows = TrayMenu.StopShows = () => false;
                            Assert.Equal(new[] { "Main_ShowPadForge", "Tray_Exit" }, Tray());
                            Assert.Equal("not-available", Assert.Throws<AssistantRefusal>(() => p.Catalog.PlanPress("window.menuitem/Tray/" + item)).Code);
                            show(true);
                            Assert.Equal(new[] { "Main_ShowPadForge", item, "Tray_Exit" }, Tray());
                        }
                    });
                }
                finally
                {
                    (TrayMenu.MarkShows, TrayMenu.StopShows) = (mark, stop);
                }
                string assistant = File.ReadAllText(Path.Combine(ReachMarkup.AppRoot, "MainWindow.Assistant.cs"));
                int start = assistant.IndexOf("PressTray = key =>", StringComparison.Ordinal);
                int end = assistant.IndexOf("MainWindow = () => this,", start, StringComparison.Ordinal);
                Assert.Contains("else if (key == \"Mark\") Services.ProblemRecorder.Instance.Mark();", assistant.Substring(start, end - start));
            }
        }
    }
}
