using System;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>What beacons on the network do to the Remote Link page. They
    /// carry no proof of who sent them.</summary>
    [Collection("SettingsManagerStatics")]
    public class NearbyPcsTests
    {
        private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly IPAddress Den = new([192, 168, 1, 10]);

        /// <summary>Runs a test on an interface thread of its own, with the
        /// discovery wired as the start of Remote Link wires it. A test that has
        /// PadForge call other PCs says who this PC is, and whether a call may
        /// bring a link.</summary>
        private static void Run(Action<MainViewModel, SettingsService, LinkDiscovery, Func<Func<bool>, bool>> body, PeerIdentity self = null, Action<LinkServer, InputService> running = null)
        {
            Exception failure = null;
            string file = Path.Combine(Path.GetTempPath(), $"PadForge-{Guid.NewGuid():N}.xml");
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                try
                {
                    var vm = new MainViewModel();
                    var settings = new SettingsService(vm);
                    typeof(SettingsService).GetField("_settingsFilePath", Inside).SetValue(settings, file);
                    using var service = new InputService(vm) { SettingsService = settings };
                    using var discovery = new LinkDiscovery(() => 1_000_000);
                    using var link = self == null ? null : new LinkServer(self, settings.RemoteLink.Trust, _ => false);
                    running?.Invoke(link, service);
                    typeof(InputService).GetField("_linkDiscovery", Inside).SetValue(service, discovery);
                    typeof(InputService).GetField("_linkServer", Inside).SetValue(service, link);
                    typeof(InputService).GetField("_remoteLinkIdentity", Inside).SetValue(service, self);
                    discovery.PeersChanged += typeof(InputService).GetMethod("OnNearbyPcsChanged", Inside).CreateDelegate<Action>(service);
                    body(vm, settings, discovery, met => Until(dispatcher, met));
                }
                catch (Exception error) { failure = error; }
                finally { dispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The dispatcher test did not finish.");
            File.Delete(file);
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>Lets the interface work until the condition holds, ten
        /// seconds at most.</summary>
        private static bool Until(Dispatcher dispatcher, Func<bool> met)
        {
            long end = Environment.TickCount64 + 10_000;
            while (!met() && Environment.TickCount64 < end)
            {
                var frame = new DispatcherFrame();
                using var wake = new Timer(_ => frame.Continue = false, null, 20, Timeout.Infinite);
                Dispatcher.PushFrame(frame);
            }
            return met();
        }

        [Fact]
        public void AThousandBeaconsInARow_AreAFewPassesOverTheList()
        {
            Run((vm, _, discovery, until) =>
            {
                int passes = 0;
                vm.Settings.NearbyUnpaired.CollectionChanged += (_, e) =>
                {
                    if (e.Action == NotifyCollectionChangedAction.Reset) passes++;
                };
                for (int i = 0; i < 1000; i++) discovery.Hear(LinkDiscovery.BuildBeacon(27500, "Den " + i, "AB12"), Den);
                Assert.True(until(() => vm.Settings.NearbyUnpaired.Any(p => p.Name == "Den 999")), "the last name never came");
                Assert.InRange(passes, 1, 20);
            });
        }

        /// <summary>Anybody could rename a paired PC with a beacon that held its
        /// fingerprint, and each new name was written to the settings file. A PC
        /// that runs a PadForge whose links carry no name still gets one.</summary>
        [Fact]
        public void ABeacon_NamesAPairedPcThatHasNoName_AndRenamesNone()
        {
            Run((vm, settings, discovery, until) =>
            {
                PeerIdentity den = PeerIdentity.Generate(), attic = PeerIdentity.Generate();
                var trust = settings.RemoteLink.Trust;
                trust.Grant(den.PublicKey, "", "t", reconnect: false, gamepadOnly: false);
                trust.Grant(attic.PublicKey, "", "t", reconnect: false, gamepadOnly: false);
                trust.SetHostName(den.PublicKey, "DEN");
                discovery.Hear(LinkDiscovery.BuildBeacon(27500, "SOMEBODY", den.FingerprintHex), Den);
                discovery.Hear(LinkDiscovery.BuildBeacon(27500, "ATTIC", attic.FingerprintHex), new IPAddress([192, 168, 1, 11]));
                Assert.True(until(() => vm.Settings.TrustedPeers.Any(p => p.HostName == "ATTIC")), "the PC without a name got none");
                Assert.Equal("DEN", trust.Find(den.PublicKey).HostName);
            });
        }

        /// <summary>The beacon that names a paired PC also says where the PC is, so
        /// its row has the name and Connect.</summary>
        [Fact]
        public void TheBeaconThatNamesAPairedPc_BringsItsConnect()
        {
            Run((vm, settings, discovery, until) =>
            {
                var den = PeerIdentity.Generate();
                var trust = settings.RemoteLink.Trust;
                trust.Grant(den.PublicKey, "", "t", reconnect: false, gamepadOnly: false);
                vm.Settings.RefreshTrustedPeers(trust.Peers, Array.Empty<string>());
                discovery.Hear(LinkDiscovery.BuildBeacon(27500, "DEN", den.FingerprintHex), Den);
                Assert.True(until(() => vm.Settings.TrustedPeers.Any(p => p.HostName == "DEN")), "the PC got no name");
                Assert.True(Assert.Single(vm.Settings.TrustedPeers).CanConnect, "the PC has no Connect");
            });
        }

        /// <summary>A beacon from elsewhere can hold a paired PC's fingerprint and
        /// come before the PC's own. The PC is called at each address it is heard
        /// at, so that leads no call away from it.</summary>
        [Fact]
        public void APairedPc_IsCalledWhereItWasHeard()
        {
            PeerIdentity self = PeerIdentity.Generate(), den = PeerIdentity.Generate();
            if (string.CompareOrdinal(self.FingerprintHex, den.FingerprintHex) > 0) (self, den) = (den, self);     // the lower one calls
            Run((vm, settings, discovery, until) =>
            {
                settings.RemoteLink.Trust.Grant(den.PublicKey, "Den", "t", reconnect: true, gamepadOnly: false);
                string said = "";
                vm.Dashboard.PropertyChanged += (_, _) => said += vm.Dashboard.RemoteLinkStatus;
                byte[] beacon = LinkDiscovery.BuildBeacon(27500, "DEN", den.FingerprintHex);
                IPAddress elsewhere = new([192, 168, 1, 66]);
                foreach (var address in new[] { elsewhere, Den, elsewhere }) discovery.Hear(beacon, address);
                Assert.True(until(() => said.Contains(Den.ToString())), "the paired PC was not called: " + said);
            }, self);
        }

        /// <summary>A PC that is in two of this PC's networks is heard in both,
        /// every two seconds. Its row and the address on it changed with each
        /// beacon, and a row that is made anew under the mouse loses the
        /// click.</summary>
        [Fact]
        public void APcInTwoNetworks_IsOneRowThatStays()
        {
            Run((vm, _, discovery, until) =>
            {
                byte[] beacon = LinkDiscovery.BuildBeacon(27500, "DEN", "AB12");
                IPAddress tunnel = new([10, 147, 17, 10]);
                void Hear() { foreach (var address in new[] { Den, tunnel }) discovery.Hear(beacon, address); }
                int passes = 0;
                vm.Settings.NearbyUnpaired.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) passes++; };

                Hear();
                Assert.True(until(() => vm.Settings.NearbyUnpaired.Count > 0), "the PC never came");
                // A pass over the list comes a quarter second after a change.
                void Hold(int ms, Action meanwhile) { long end = Environment.TickCount64 + ms; until(() => { meanwhile(); return Environment.TickCount64 > end; }); }
                Hold(500, () => { });
                var row = Assert.Single(vm.Settings.NearbyUnpaired);
                Assert.Equal(Den + ":27500", row.HostPort);
                passes = 0;
                Hold(1000, Hear);
                Assert.Same(row, Assert.Single(vm.Settings.NearbyUnpaired));
                Assert.Equal(0, passes);
            });
        }

        /// <summary>A paired PC in two networks is called in one of them. When that
        /// call has brought the link, the other network brings none.</summary>
        [Fact]
        public void APairedPcInTwoNetworks_GetsOneCall()
        {
            PeerIdentity self = PeerIdentity.Generate(), den = PeerIdentity.Generate();
            if (string.CompareOrdinal(self.FingerprintHex, den.FingerprintHex) > 0) (self, den) = (den, self);     // the lower one calls
            var knows = new PeerTrustStore();
            knows.Grant(self.PublicKey, "Here", "t", reconnect: true, gamepadOnly: false);
            using var there = new LinkServer(den, knows, _ => false);
            int port = LinkServerTests.StartOnFreePort(there);
            Run((vm, settings, discovery, until) =>
            {
                settings.RemoteLink.Trust.Grant(den.PublicKey, "Den", "t", reconnect: true, gamepadOnly: false);
                vm.Settings.RefreshTrustedPeers(settings.RemoteLink.Trust.Peers, []);
                var said = new List<string>();
                vm.Dashboard.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Dashboard.RemoteLinkStatus)) said.Add(vm.Dashboard.RemoteLinkStatus); };
                byte[] beacon = LinkDiscovery.BuildBeacon(port, "DEN", den.FingerprintHex);
                IPAddress tunnel = new([10, 147, 17, 10]);

                discovery.Hear(beacon, IPAddress.Loopback);
                discovery.Hear(beacon, IPAddress.Loopback);
                Assert.True(until(() => there.ConnectedFingerprints().Count == 1), "no link came: " + string.Join(" | ", said));
                for (int i = 0; i < 3; i++) foreach (var address in new[] { tunnel, IPAddress.Loopback }) discovery.Hear(beacon, address);
                // A further address is called a second after it is heard.
                long end = Environment.TickCount64 + 1500;
                until(() => Environment.TickCount64 > end);
                Assert.Contains(IPAddress.Loopback.ToString(), Assert.Single(said));
                Assert.Single(there.ConnectedFingerprints());
                Assert.Equal(IPAddress.Loopback + ":" + port, Assert.Single(vm.Settings.TrustedPeers).ReachableHostPort);
            }, self, running: (link, _) => LinkServerTests.StartOnFreePort(link));
        }

        /// <summary>A paired PC that restarts within seconds sends the beacon that
        /// discovery knows, which is no change. The end of its old link brings the
        /// next call. Only a leaving device brought it, so a PC that shares none was
        /// not called again.</summary>
        [Fact]
        public void APairedPcThatSharesNoDevice_IsCalledAgainWhenItsLinkEnds()
        {
            Assert.Contains("_linkServer.PeerDropped += _ => OnLinkPeersChanged();",
                FenceSource.Body(OffLimitsSource.Read("PadForge.App/Services/InputService.cs"), "private void StartRemoteLinkIfEnabled()"), StringComparison.Ordinal);
            PeerIdentity self = PeerIdentity.Generate(), den = PeerIdentity.Generate();
            if (string.CompareOrdinal(self.FingerprintHex, den.FingerprintHex) > 0) (self, den) = (den, self);     // the lower one calls
            var knows = new PeerTrustStore();
            knows.Grant(self.PublicKey, "Here", "t", reconnect: true, gamepadOnly: false);
            LinkServer here = null, there = new(den, knows, _ => false);
            try
            {
                int port = LinkServerTests.StartOnFreePort(there);
                Run((vm, settings, discovery, until) =>
                {
                    settings.RemoteLink.Trust.Grant(den.PublicKey, "Den", "t", reconnect: true, gamepadOnly: false);
                    byte[] beacon = LinkDiscovery.BuildBeacon(port, "DEN", den.FingerprintHex);
                    long called = Environment.TickCount64;
                    discovery.Hear(beacon, IPAddress.Loopback);
                    Assert.True(until(() => there.ConnectedFingerprints().Count == 1 && here.ConnectedFingerprints().Count == 1), "no link came");

                    there.Dispose();
                    there = new LinkServer(den, knows, _ => false);
                    Assert.True(until(() => there.Start(port, IPAddress.Loopback)), "the port stayed taken");
                    // An address gets one call in five seconds.
                    Assert.True(until(() => Environment.TickCount64 - called > ReconnectPause.PauseMs + 200));
                    discovery.Hear(beacon, IPAddress.Loopback);
                    Assert.Empty(there.ConnectedFingerprints());

                    // Its silence has lasted long enough for the old link to end.
                    lock (typeof(LinkServer).GetField("_lock", Inside).GetValue(here))
                        foreach (object connection in (System.Collections.IEnumerable)typeof(LinkServer).GetField("_connections", Inside).GetValue(here))
                            connection.GetType().GetField("LastActivityTicks").SetValue(connection, 1L);
                    Assert.True(until(() => there.ConnectedFingerprints().Count == 1), "it was not called again");
                }, self, running: (link, service) =>
                {
                    LinkServerTests.StartOnFreePort(here = link);
                    var changed = typeof(InputService).GetMethod("OnLinkPeersChanged", Inside).CreateDelegate<Action>(service);
                    link.PeerDropped += _ => changed();
                });
            }
            finally { there.Dispose(); }
        }

        /// <summary>The line about the link called a PC by the start of its
        /// fingerprint while the list under it showed the PC's name. It has that
        /// name now: the user's own for the PC, or what the PC calls itself. Only
        /// one without a name keeps the start of its fingerprint. A name from the
        /// other PC stands as it is, on one line.</summary>
        [Fact]
        public void TheLineAboutTheLink_NamesAPcAsTheListDoes()
        {
            PeerIdentity self = PeerIdentity.Generate(), den = PeerIdentity.Generate();
            var knows = new PeerTrustStore();
            knows.Grant(self.PublicKey, "Here", "t", reconnect: true, gamepadOnly: false);
            using var there = new LinkServer(den, knows, _ => false);
            int port = LinkServerTests.StartOnFreePort(there);
            LinkServer here = null;
            Func<LinkServer.LinkStatus, string> words = null;
            var told = new ConcurrentQueue<LinkServer.LinkStatus>();
            Run((vm, settings, _, until) =>
            {
                var trust = settings.RemoteLink.Trust;
                trust.Grant(den.PublicKey, "", "t", reconnect: true, gamepadOnly: false);
                var call = here.ConnectAsync("127.0.0.1", port, []);
                Assert.True(until(() => call.IsCompleted) && call.Result, "no link came");
                Assert.True(told.TryDequeue(out var linked));
                vm.Settings.RefreshTrustedPeers(trust.Peers, here.ConnectedFingerprints());
                var row = Assert.Single(vm.Settings.TrustedPeers);
                Assert.Equal(Environment.MachineName, row.Name);
                Assert.Equal(string.Format(Strings.Instance.RemoteLink_StatusPeerConnected, row.Name, 0), words(linked));

                row.Name = "Living Room";
                there.Dispose();
                // Its silence has lasted long enough for the link to end.
                lock (typeof(LinkServer).GetField("_lock", Inside).GetValue(here))
                    foreach (object connection in (System.Collections.IEnumerable)typeof(LinkServer).GetField("_connections", Inside).GetValue(here))
                        connection.GetType().GetField("LastActivityTicks").SetValue(connection, 1L);
                Assert.True(until(() => !told.IsEmpty), "the link did not end");
                Assert.True(told.TryDequeue(out var gone));
                Assert.Equal(string.Format(Strings.Instance.RemoteLink_StatusPeerTimedOut, "Living Room"), words(gone));

                void Named(string by, string shown)
                {
                    (trust.Peers[0].Name, trust.Peers[0].HostName) = ("", by);
                    Assert.Equal(string.Format(Strings.Instance.RemoteLink_StatusPeerTimedOut, shown), words(gone));
                }
                Named("DEN {0} {9}", "DEN {0} {9}");
                Named("DEN\r\n timed out\u202E", "DEN timed out");
                foreach (string none in new[] { "", null, "\u200B\r\n" }) Named(none, den.FingerprintHex[..8]);
            }, self, running: (link, service) =>
            {
                LinkServerTests.StartOnFreePort(here = link);
                link.StatusChanged += told.Enqueue;
                words = status => (string)typeof(InputService).GetMethod("FormatLinkStatus", Inside | BindingFlags.Static).Invoke(service, [status]);
            });
        }
    }
}
