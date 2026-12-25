using System;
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
        /// discovery wired as the start of Remote Link wires it.</summary>
        private static void Run(Action<MainViewModel, SettingsService, LinkDiscovery, Func<Func<bool>, bool>> body)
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
                    typeof(InputService).GetField("_linkDiscovery", Inside).SetValue(service, discovery);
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
    }
}
