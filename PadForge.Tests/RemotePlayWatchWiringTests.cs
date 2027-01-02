using System;
using System.IO;
using System.Linq;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>The other direction: what PadForge.xml remembers of the PCs that
    /// were watched from here, and the end of their windows with
    /// PadForge's.</summary>
    public partial class RemotePlayWiringTests
    {
        /// <summary>What the user picked for each PC, how loud it was, and where
        /// its window stood come back from PadForge.xml. A file without one does
        /// not name the list, and loading it forgets what was there.</summary>
        [Fact]
        public void ThePcsWatchedFromHere_ComeBackFromTheFile()
        {
            var store = WatchStore.Shared;
            var before = store.Save();
            try
            {
                store.Load(null);
                var (_, settings) = Arrange();
                string bare = Saved(settings);
                Assert.DoesNotContain("RemotePlayPcs", File.ReadAllText(bare));

                var place = new WatchPlace(-1800, 40, 1310, 826, Maximized: true);
                store.Keep(new WatchData
                {
                    Peer = "AB12", Volume = 35, Place = place,
                    View = new RemotePlayView { Quality = RemotePlayQuality.Best, Fit = RemotePlayFit.Fill, Sound = false, Display = @"\\.\DISPLAY2", Pointer = 2.5 },
                });
                store.Keep(new WatchData { Peer = "CD34" });
                string path = Saved(settings);

                store.Load(null);
                var (_, settings2) = Arrange();
                settings2.LoadFromFile(path);
                var pc = store.Find("AB12");
                Assert.Equal((35, place), (pc.Volume, pc.Place));
                Assert.Equal((RemotePlayQuality.Best, RemotePlayFit.Fill, false, @"\\.\DISPLAY2", 2.5),
                    (pc.View.Quality, pc.View.Fit, pc.View.Sound, pc.View.Display, pc.View.Pointer));
                var plain = store.Find("CD34");
                Assert.Equal((100, (WatchPlace?)null, true), (plain.Volume, plain.Place, plain.View.Sound));

                settings2.LoadFromFile(bare);
                Assert.Null(store.Save());
            }
            finally { store.Load(before); }
        }

        /// <summary>How the user wants to hear each output of this PC comes back
        /// from PadForge.xml, in the order of the changes. A file without one does
        /// not name the list, and loading it forgets what was there.</summary>
        [Fact]
        public void HowEachOutputIsHeard_ComesBackFromTheFile()
        {
            var outputs = WatchOutputs.Shared;
            var before = outputs.Save();
            try
            {
                outputs.Load(null);
                var (_, settings) = Arrange();
                string bare = Saved(settings);
                Assert.DoesNotContain("RemotePlayOutputs", File.ReadAllText(bare));

                string bands = EqBandCodec.Encode([new EqBand { Type = EqBandType.HighShelf, FrequencyHz = 8000, GainDb = -2.5f, Q = 0.7f }, new EqBand { Enabled = false }]);
                outputs.Keep("{0.0.0.00000000}.{aa}", "Headphones (Åsa’s <WH-1000XM5>)", new()
                {
                    EqEnabled = true, EqBands = bands, EqPreampDb = -6.5, CrossfeedLevel = 9, CrossfeedCutHz = 650, CrossfeedFeedDb = 9.5, LimiterEnabled = false, LimiterCeiling = 80,
                });
                outputs.Keep("{0.0.0.00000000}.{bb}", "Speakers", new());
                string path = Saved(settings);

                outputs.Load(null);
                var (_, settings2) = Arrange();
                settings2.LoadFromFile(path);
                Assert.Equal([("{0.0.0.00000000}.{aa}", "Headphones (Åsa’s <WH-1000XM5>)"), ("{0.0.0.00000000}.{bb}", "Speakers")], outputs.Save().Select(o => (o.Id, o.Name)));
                var shape = outputs.ShapeOf("{0.0.0.00000000}.{AA}");
                Assert.Equal((true, bands, -6.5, 9, 650, 9.5), (shape.EqEnabled, shape.EqBands, shape.EqPreampDb, shape.CrossfeedLevel, shape.CrossfeedCutHz, shape.CrossfeedFeedDb));
                Assert.Equal((false, 80, true, 98), (shape.LimiterEnabled, shape.LimiterCeiling, outputs.ShapeOf("{0.0.0.00000000}.{bb}").LimiterEnabled, outputs.ShapeOf("{0.0.0.00000000}.{bb}").LimiterCeiling));

                settings2.LoadFromFile(bare);
                Assert.Null(outputs.Save());
            }
            finally { outputs.Load(before); }
        }

        /// <summary>PadForge's own end closes the windows before it saves, so
        /// where they stood is kept too, and before the link to the other PCs
        /// ends, so those hear of it. Reset to Defaults closes them too.</summary>
        [Fact]
        public void TheWindows_CloseBeforeTheSaveAndTheLinksEnd()
        {
            string closing = FenceSource.Body(OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs"), "private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)");
            int At(string text) => closing.IndexOf(text, StringComparison.Ordinal);
            Assert.InRange(At("_watchWindows?.CloseAll();"), 1, At("_settingsService.Save();") - 1);
            Assert.InRange(At("_settingsService.Save();"), 1, At("_inputService?.Dispose();") - 1);
            string hooks = OffLimitsSource.Read("PadForge.App/MainWindow.RemotePlay.cs");
            Assert.Contains("WatchStore.Shared.Changed += () => _settingsService?.MarkDirty();", hooks);
            Assert.Contains("_settingsService.CloseWatchWindows = _watchWindows.CloseAll;", hooks);
            // A file that was loaded is not to be saved again.
            Assert.Contains("WatchOutputs.Shared.Changed += id => { if (id != null) _settingsService?.MarkDirty(); };", hooks);
        }
    }
}
