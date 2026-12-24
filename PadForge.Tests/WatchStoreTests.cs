using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.Privacy;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>What is remembered of each PC that was watched from
    /// here.</summary>
    public class WatchStoreTests
    {
        private static WatchData Pc(string peer, int volume = 100) => new() { Peer = peer, Volume = volume };

        private static IEnumerable<string> Peers(WatchStore store) => (store.Save() ?? []).Select(p => p.Peer);

        /// <summary>A PC has one entry, and what was said of it last counts.
        /// PadForge.xml hears of each change.</summary>
        [Fact]
        public void APc_HasOneEntry()
        {
            var store = new WatchStore();
            int changes = 0;
            store.Changed += () => changes++;
            Assert.Null(store.Save());
            Assert.Null(store.Find("AB12"));
            store.Keep(Pc("AB12", 40));
            store.Keep(Pc("CD34"));
            store.Keep(Pc("ab12", 60));
            Assert.Equal(60, store.Find("AB12").Volume);
            Assert.Equal(["CD34", "ab12"], Peers(store));
            Assert.Equal(3, changes);
        }

        /// <summary>The list does not grow forever. The PC that was watched the
        /// longest ago makes room for a new one.</summary>
        [Fact]
        public void TheOneWatchedTheLongestAgo_MakesRoom()
        {
            var store = new WatchStore();
            for (int i = 0; i < WatchStore.Most; i++) store.Keep(Pc("pc" + i));
            store.Keep(Pc("pc0"));
            store.Keep(Pc("new"));
            Assert.Equal(WatchStore.Most, Peers(store).Count());
            Assert.DoesNotContain("pc1", Peers(store));
            Assert.Equal(["pc2", "new"], [Peers(store).First(), Peers(store).Last()]);
            Assert.NotNull(store.Find("pc0"));
        }

        /// <summary>A file changed by hand loads what still names a PC, once for
        /// each, with every value inside its range.</summary>
        [Fact]
        public void ADamagedList_LoadsWhatIsWhole()
        {
            var store = new WatchStore();
            store.Load(
            [
                null, Pc(null), Pc(" "), Pc("AB12", 300), Pc("ab12", 5),
                new() { Peer = "CD34", Volume = -1, View = null, Width = 900 },
                new() { Peer = "EF56", View = new RemotePlayView { Pointer = 80, Quality = (RemotePlayQuality)9 }, Left = -5, Width = 900, Height = 600 },
            ]);
            Assert.Equal(["AB12", "CD34", "EF56"], Peers(store));
            Assert.Equal((100, (WatchPlace?)null), (store.Find("AB12").Volume, store.Find("AB12").Place));
            // A width alone is no place.
            Assert.Equal((0, true, (WatchPlace?)null), (store.Find("CD34").Volume, store.Find("CD34").View.Sound, store.Find("CD34").Place));
            var last = store.Find("EF56");
            Assert.Equal((RemotePlayView.MostPointer, RemotePlayQuality.Balanced, new WatchPlace(-5, 0, 900, 600)), (last.View.Pointer, last.View.Quality, last.Place));

            store.Load(Enumerable.Range(0, 100).Select(i => Pc("pc" + i)).ToArray());
            Assert.Equal(WatchStore.Most, Peers(store).Count());
            store.Load(null);
            Assert.Null(store.Save());
        }

        /// <summary>A recording and an assistant's read never carry a PC's
        /// fingerprint.</summary>
        [Fact]
        public void TheFingerprints_ArePrivate()
        {
            var store = new WatchStore();
            store.Keep(Pc("AB12"));
            store.Keep(Pc("CD34"));
            var secret = new List<(PrivateKind Kind, string Value)>();
            store.PrivateValues(secret);
            Assert.Equal([(PrivateKind.Peer, "AB12"), (PrivateKind.Peer, "CD34")], secret);
            Assert.Contains("RemotePlay.Watch.WatchStore.Shared.PrivateValues(into);", OffLimitsSource.Read("PadForge.App/Services/ProblemRecorderHost.cs"));
        }
    }
}
