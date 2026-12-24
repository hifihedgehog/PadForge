using System;
using System.IO;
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

        /// <summary>PadForge's own end closes the windows before it saves, so
        /// where they stood is kept too, and before the link to the other PCs
        /// ends, so those hear of it.</summary>
        [Fact]
        public void TheWindows_CloseBeforeTheSaveAndTheLinksEnd()
        {
            string closing = FenceSource.Body(OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs"), "private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)");
            int At(string text) => closing.IndexOf(text, StringComparison.Ordinal);
            Assert.InRange(At("_watchWindows?.CloseAll();"), 1, At("_settingsService.Save();") - 1);
            Assert.InRange(At("_settingsService.Save();"), 1, At("_inputService?.Dispose();") - 1);
            Assert.Contains("WatchStore.Shared.Changed += () => _settingsService?.MarkDirty();", OffLimitsSource.Read("PadForge.App/MainWindow.RemotePlay.cs"));
        }
    }
}
