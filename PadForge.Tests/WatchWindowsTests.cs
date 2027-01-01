using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Search;
using PadForge.Services.Catalog;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.ViewModels;
using PadForge.Views;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// The way to another PC's screen: which paired PCs have a Watch button, on
    /// Remote Link's page and on Remote Play's, and the window that opens for
    /// each.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WatchWindowsTests
    {
        /// <summary>Two paired PCs. What <see cref="Knows"/> holds has a
        /// PadForge with Remote Play.</summary>
        private sealed class Rig
        {
            public readonly SettingsViewModel Settings = new();
            public readonly DashboardViewModel Dash;
            public readonly HashSet<string> Knows = [];
            public readonly List<(string, string)> Asked = [];
            public readonly PeerTrust[] Pcs = [Pc("Living Room", 1), Pc("Office", 2)];
            public readonly string Living, Office;

            public Rig()
            {
                (Living, Office) = (Pcs[0].FingerprintHex, Pcs[1].FingerprintHex);
                Dash = new DashboardViewModel { RemoteLink = Settings };
                Settings.KnowsRemotePlay = Knows.Contains;
                Settings.PeerWatchRequested += (fingerprint, name) => Asked.Add((fingerprint, name));
                Settings.RefreshTrustedPeers(Pcs);
            }

            private static PeerTrust Pc(string name, byte key) => new() { Name = name, PublicKeyBase64 = Convert.ToBase64String(Enumerable.Repeat(key, 32).ToArray()) };

            /// <summary>These are connected now, the way the program notices it
            /// every other second.</summary>
            public void Online(params string[] fingerprints) => Settings.UpdatePeerOnlineStatus(fingerprints);
        }

        // ─────────────────────────────────────────────
        //  Which PCs can be watched
        // ─────────────────────────────────────────────

        /// <summary>A paired PC can be watched while it is connected and its
        /// PadForge has Remote Play. One that is offline or has an older PadForge
        /// cannot, and a list that is made anew says the same.</summary>
        [Fact]
        public void APc_CanBeWatched_WhileItIsConnectedAndKnowsRemotePlay()
        {
            var rig = new Rig();
            void Is(bool living, bool office) => Assert.Equal((living, office, living || office),
                (rig.Settings.TrustedPeers[0].CanWatch, rig.Settings.TrustedPeers[1].CanWatch, rig.Settings.CanWatchAny));
            Is(false, false);
            rig.Online(rig.Living, rig.Office);
            Is(false, false);
            rig.Knows.Add(rig.Living);
            Is(false, false);
            rig.Online(rig.Living, rig.Office);
            Is(true, false);
            rig.Settings.RefreshTrustedPeers(rig.Pcs, [rig.Living]);
            Is(true, false);
            rig.Knows.Add(rig.Office);
            rig.Online(rig.Office);
            Is(false, true);
            rig.Online();
            Is(false, false);
            rig.Online(rig.Living);
            Assert.True(rig.Settings.CanWatchAny);
            rig.Settings.RefreshTrustedPeers(null);
            Assert.False(rig.Settings.CanWatchAny);
        }

        /// <summary>Search and assistants find a Watch button for each PC that can
        /// be watched. An assistant's press asks the user first, since it shows a
        /// card on the other PC.</summary>
        [Fact]
        public void TheCatalog_HasTheWatchButtons_AndTheyAskFirst()
        {
            var rig = new Rig();
            rig.Knows.UnionWith([rig.Living, rig.Office]);
            Assert.Empty(rig.Dash.RemotePlay.CatalogItems());
            rig.Online(rig.Office);
            var item = Assert.Single(rig.Dash.RemotePlay.CatalogItems());
            Assert.Equal(("remoteplay/watch/" + rig.Office[..8], LiveKind.Action, "Office: " + Strings.Instance.Watch_Button, ReachClass.Asks), (item.Id, item.Kind, item.Words, item.Reach));
            item.Press();
            Assert.Equal([(rig.Office, "Office")], rig.Asked);
            // The buttons in the two pages' rows are no entries themselves, so this is the only way for a program.
            Assert.DoesNotContain(SearchIndexBuilder.Build(SearchSources.Load()), e => e.Label?.Key == nameof(Strings.Watch_Button));
        }

        // ─────────────────────────────────────────────
        //  The two pages
        // ─────────────────────────────────────────────

        /// <summary>Remote Play's card lists the PCs that can be watched, and
        /// Remote Link's page has the same button in the PC's row. While there is
        /// none, the card says what it takes, with a link to the page where a PC
        /// is paired.</summary>
        [Fact]
        public void BothPages_HaveTheButton_WhileThePcCanBeWatched() => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            var rig = new Rig();
            var page = new ExtrasPage { DataContext = rig.Dash };
            var ground = new Border { Child = page };
            // The IDs of the Watch buttons on the page that shows.
            string[] Buttons(string extra)
            {
                Assert.True(page.Show(extra));
                ground.Measure(new Size(1000, 3000));
                ground.Arrange(new Rect(0, 0, 1000, 3000));
                PageRenderDump.Settle(dispatcher);
                ground.UpdateLayout();
                return Below<Button>(page).Where(Shows).Select(AutomationProperties.GetAutomationId).Where(id => id.Contains("_Watch_")).ToArray();
            }
            var link = Below<TextBlock>(page.RemotePlayWatchCard).SelectMany(t => t.Inlines.OfType<Hyperlink>()).Single();
            bool Offers() => Shows((TextBlock)link.Parent);

            Assert.Empty(Buttons("RemotePlay"));
            Assert.True(Offers());
            Assert.Empty(Buttons("RemoteLink"));

            rig.Knows.Add(rig.Living);
            rig.Online(rig.Living, rig.Office);
            Assert.Equal(["RemoteLink_Watch_" + rig.Living[..8]], Buttons("RemoteLink"));
            Assert.Equal(["RemotePlay_Watch_" + rig.Living[..8]], Buttons("RemotePlay"));
            Assert.False(Offers());
            foreach (string extra in new[] { "RemotePlay", "RemoteLink" })
            {
                string id = Buttons(extra).Single();
                Below<Button>(page).Single(b => AutomationProperties.GetAutomationId(b) == id).Command.Execute(null);
            }
            Assert.Equal([(rig.Living, "Living Room"), (rig.Living, "Living Room")], rig.Asked);

            rig.Online();
            Assert.Empty(Buttons("RemotePlay"));
            Assert.True(Offers());
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Assert.Equal("RemoteLink", page.CurrentExtra);
        }, TimeSpan.FromMinutes(2), "the test of the pages' Watch buttons timed out");

        private static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) yield return found;
                foreach (var below in Below<T>(child)) yield return below;
            }
        }

        /// <summary>Nothing above it hides it. A page without a window has no
        /// IsVisible.</summary>
        private static bool Shows(DependencyObject at)
        {
            for (; at != null; at = VisualTreeHelper.GetParent(at))
                if (at is UIElement { Visibility: not Visibility.Visible }) return false;
            return true;
        }

        // ─────────────────────────────────────────────
        //  The windows
        // ─────────────────────────────────────────────

        /// <summary>Each PC has a window of its own. Watch for a PC that has one
        /// already opens no second one, and one that was closed opens again.
        /// PadForge's own end closes them all.</summary>
        [Fact]
        public void EachPc_HasOneWindow() => PageRenderDumpPages.WithApp((_, _) =>
        {
            var windows = new WatchWindows(() => null, new WatchStore());
            windows.Show("aa", "Living Room");
            var living = Assert.Single(windows.Open);
            windows.Show("bb", "Office");
            Assert.Equal(["Living Room - PadForge", "Office - PadForge"], windows.Open.Select(w => w.Title));
            windows.Show("AA", "Living Room");
            Assert.Equal(2, windows.Open.Count);
            Assert.Contains(living, windows.Open);

            living.Close();
            Assert.Equal("Office", Assert.Single(windows.Open).Session.Name);
            windows.Show("aa", "Living Room");
            Assert.Equal(2, windows.Open.Count);
            Assert.DoesNotContain(living, windows.Open);

            var open = windows.Open.ToArray();
            windows.CloseAll();
            Assert.Empty(windows.Open);
            Assert.All(open, w => Assert.Null(w.Session.Watch));
        }, TimeSpan.FromMinutes(2), "the test of the watching windows timed out");

        /// <summary>A PC that gets another name has it in its open window too:
        /// in the title, in the head and in each sentence. Watch for a PC whose
        /// window is open brings the name along as well.</summary>
        [Fact]
        public void ANewName_ReachesTheOpenWindow() => PageRenderDumpPages.WithApp((_, _) =>
        {
            var windows = new WatchWindows(() => null, new WatchStore());
            var rig = new Rig();
            rig.Settings.PeerRenameRequested += windows.Rename;
            windows.Show(rig.Living, "Living Room");
            windows.Show(rig.Office, "Office");
            var living = windows.Open.Single(w => w.Session.Name == "Living Room");
            living.Session.Follow(LinkWatchState.Waiting);
            Assert.Contains("Living Room", living.Session.Panel.Title);

            void Is(string name)
            {
                Assert.Equal((name + " - PadForge", name, name), (living.Title, living.HeadName.Text, living.Session.Name));
                Assert.Contains(name, living.Session.Panel.Title);
                Assert.Contains("Office - PadForge", windows.Open.Select(w => w.Title));
            }
            windows.Show(rig.Living, "Den");
            Is("Den");
            rig.Settings.TrustedPeers.Single(p => p.FingerprintHex == rig.Living).Name = "Study";
            Is("Study");
            // A PC that is not watched.
            windows.Rename("cc", "Garage");
            Assert.Equal(2, windows.Open.Count);
            windows.CloseAll();
            Assert.Contains("_viewModel.Settings.PeerRenameRequested += _watchWindows.Rename;", ExtrasPageTests.RepoText("PadForge.App", "MainWindow.RemotePlay.cs"));
        }, TimeSpan.FromMinutes(2), "the test of a watched PC's name timed out");

        /// <summary>What the user picks for one PC, and how loud it is, is there
        /// again the next time, for that PC alone. PadForge.xml hears of it at
        /// once, not only when the window closes.</summary>
        [Fact]
        public void WhatIsPicked_IsThereTheNextTime() => PageRenderDumpPages.WithApp((_, _) =>
        {
            var store = new WatchStore();
            var place = new WatchPlace(40, 50, 900, 600);
            store.Keep(new WatchData { Peer = "aa", Place = place });
            var windows = new WatchWindows(() => null, store);
            (RemotePlayQuality?, int, bool) Open(string fingerprint, string name)
            {
                windows.Show(fingerprint, name);
                var session = windows.Open.Single(w => w.Session.Name == name).Session;
                return (session.Quality, session.Volume, session.Sound);
            }
            Assert.Equal((RemotePlayQuality.Balanced, 100, true), Open("aa", "Living Room"));
            var living = windows.Open.Single().Session;
            living.Quality = RemotePlayQuality.Best;
            living.Sound = false;
            living.Volume = 40;
            var kept = store.Find("aa");
            Assert.Equal((RemotePlayQuality.Best, 40, false, (WatchPlace?)place), (kept.View.Quality, kept.Volume, kept.View.Sound, kept.Place));
            windows.CloseAll();
            Assert.Equal((RemotePlayQuality.Balanced, 100, true), Open("bb", "Office"));
            Assert.Equal((RemotePlayQuality.Best, 40, false), Open("AA", "Living Room"));
            var again = windows.Open.Single(w => w.Session.Name == "Living Room").Session;
            (again.Custom, again.Resolution, again.Codec) = (true, 1, 2);
            windows.CloseAll();
            Assert.Equal((null, 40, false), Open("aa", "Living Room"));
            again = windows.Open.Single(w => w.Session.Name == "Living Room").Session;
            Assert.Equal(("240p", "Automatic", "H.264"), (again.Resolutions[again.Resolution], again.FrameRates[again.FrameRate], again.Codecs[again.Codec]));
            windows.CloseAll();
            Assert.Equal(place, store.Find("aa").Place);
        }, TimeSpan.FromMinutes(2), "the test of what a window remembers timed out");

        /// <summary>Another language reaches the windows that are open.</summary>
        [Fact]
        public void TheLanguage_ReachesOpenWindows() => PageRenderDumpPages.WithApp((_, _) =>
        {
            var windows = new WatchWindows(() => null, new WatchStore());
            windows.Show("aa", "Living Room");
            var session = windows.Open.Single().Session;
            session.Follow(LinkWatchState.Watching);
            var read = new List<string>();
            session.PropertyChanged += (_, e) => read.Add(e.PropertyName);
            windows.RefreshText();
            Assert.Contains(nameof(session.Displays), read);
            windows.CloseAll();
        }, TimeSpan.FromMinutes(2), "the test of the windows' language timed out");
    }
}
