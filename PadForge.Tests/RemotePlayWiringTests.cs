using System.IO;
using System.Net;
using System.Reflection;
using System.Windows.Threading;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;
using PadForge.ViewModels;
using static PadForge.Tests.AnswerFromAnotherDeviceTests;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play in the app: its switch and the engine decide whether anyone
    /// may watch, its page shares the web controller's listener and comes and
    /// goes without ending the other's connections, and its switch, its
    /// devices and a pause come back from PadForge.xml.
    ///
    /// <para>In the statics' collection: a settings load fills
    /// <see cref="RemotePlaySessions.Shared"/>, and the gate of PadForge's own
    /// output asks it.</para>
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public partial class RemotePlayWiringTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly List<int> _xbox = SettingsManager.XboxSlotOrder, _playStation = SettingsManager.PlayStationSlotOrder;
        private readonly ControllerDatabaseSection _section = SettingsManager.ControllerDatabase;
        private readonly RemotePlayDeviceData[] _watchers = RemotePlaySessions.Shared.Store.Save();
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
            (SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder) = (_xbox, _playStation);
            SettingsManager.ControllerDatabase = _section;
            RemotePlaySessions.Shared.On = false;
            ForgetWhoCouldAct();
            RemotePlaySessions.Shared.Resume();
            RemotePlaySessions.Shared.Store.Load(_watchers);
            foreach (string file in _files)
                try { File.Delete(file); } catch { }
        }

        // ─────────────────────────────────────────────
        //  The listener
        // ─────────────────────────────────────────────

        /// <summary>The switch starts the listener with Remote Play's page
        /// alone and opens the firewall at the web address's port, and the web
        /// controller's card stays off. Without the engine nobody may
        /// ask.</summary>
        [Fact]
        public void ItsSwitch_StartsTheListenerForItAlone_WhileTheEngineRuns()
        {
            Run(rig =>
            {
                rig.Turn(play: true, engine: false);
                Assert.Empty(rig.Made);
                Assert.False(rig.Sessions.On);
                Assert.Empty(rig.Opened);

                rig.Turn(play: false, engine: true);
                rig.Turn(play: true);
                Assert.True(rig.Sessions.On);
                rig.Until(() => rig.Server?.IsRunning == true && rig.Opened.Length == 1);
                Assert.Equal(ServedPages.Play, rig.Server.Pages);
                Assert.Same(rig.Sessions, rig.Server.Play.Sessions);
                Assert.Equal(new[] { Port }, rig.Opened);
                rig.Pump();
                Assert.Equal((false, 0, Strings.Instance.Common_Stopped, (string)null),
                    (rig.Vm.Dashboard.IsWebControllerRunning, rig.Vm.Dashboard.WebControllerClientCount, rig.Vm.Dashboard.WebControllerStatus, rig.Vm.Dashboard.WebControllerUrl));

                // A language change leaves the card as it is.
                Call(rig.Service, "RefreshServerStatusStrings");
                Assert.Equal((Strings.Instance.Common_Stopped, (string)null), (rig.Vm.Dashboard.WebControllerStatus, rig.Vm.Dashboard.WebControllerUrl));

                rig.Turn(play: false);
                Assert.False(rig.Sessions.On);
                Assert.Null(rig.Server);
            });
        }

        /// <summary>While somebody watches, the web controller's switch, which
        /// a profile carries, comes and goes without a new listener. So does
        /// Remote Play's beside a connected web controller.</summary>
        [Fact]
        public void EitherSwitch_LeavesTheOthersConnectionsAlone()
        {
            Run(rig =>
            {
                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                var server = rig.Server;
                rig.Watch();

                rig.Turn(controls: true);
                rig.Until(() => rig.Vm.Dashboard.IsWebControllerRunning);
                Assert.Equal(ServedPages.Controls | ServedPages.Play, server.Pages);
                Assert.Equal(server.Url, rig.Vm.Dashboard.WebControllerUrl);

                rig.Turn(controls: false);
                Assert.Equal(ServedPages.Play, server.Pages);
                rig.Pump();
                Assert.Equal((false, Strings.Instance.Common_Stopped, (string)null),
                    (rig.Vm.Dashboard.IsWebControllerRunning, rig.Vm.Dashboard.WebControllerStatus, rig.Vm.Dashboard.WebControllerUrl));
                Assert.Same(server, rig.Server);
                Assert.Equal(RemotePlayState.Allowed, Assert.Single(rig.Sessions.Entries).State);
                Assert.Single(rig.Opened);

                rig.Turn(controls: true);
                rig.Until(() => rig.Vm.Dashboard.IsWebControllerRunning);
                rig.Turn(play: false);
                Assert.Equal(ServedPages.Controls, server.Pages);
                rig.Pump();
                Assert.True(rig.Vm.Dashboard.IsWebControllerRunning);
                rig.Turn(play: true);
                Assert.Equal(ServedPages.Controls | ServedPages.Play, server.Pages);
                rig.Until(() => rig.Opened.Length == 2);
                Assert.Same(server, Assert.Single(rig.Made));
            });
        }

        /// <summary>A switch turned while the listener still starts counts
        /// once it runs.</summary>
        [Fact]
        public void ASwitchTurnedDuringTheStart_CountsOnceTheListenerRuns()
        {
            using var starts = new ManualResetEventSlim();
            Run(rig =>
            {
                rig.Lease = () => starts.Wait(TimeSpan.FromSeconds(10));
                rig.Turn(play: true);
                rig.Turn(controls: true);
                Assert.False(rig.Server.IsRunning);
                starts.Set();
                rig.Until(() => rig.Vm.Dashboard.IsWebControllerRunning);
                Assert.Equal(ServedPages.Controls | ServedPages.Play, rig.Server.Pages);
                Assert.Single(rig.Made);
            });
        }

        /// <summary>The web controller's plain address is served with a start
        /// alone, so a new one follows its switch then. Who came by it is
        /// stopped when it goes, and by this PC Only, since no page finds its
        /// picture again. Who came by the main address goes on.</summary>
        [Fact]
        public void ThePlainAddress_TakesItsViewersWithIt()
        {
            Run(rig =>
            {
                var dash = rig.Vm.Dashboard;
                dash.WebControllerAccessCode = WebControllerAccess.Generate();
                dash.EnableWebControllerPlainHttp = true;
                dash.WebControllerPlainHttpPort = Port + 1;
                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                Assert.False(rig.Server.IsPlainServing);
                rig.Watch();

                rig.Turn(controls: true);
                rig.Until(() => rig.Server?.IsPlainServing == true && dash.IsWebControllerRunning);
                Assert.Equal(2, rig.Made.Count);
                rig.Watch(plain: true);
                Assert.Equal(2, rig.Sessions.Entries.Count);

                // A new start for another reason ends nobody.
                Call(rig.Service, "StopWebServer");
                Call(rig.Service, "StartWebServerIfEnabled");
                Assert.Equal(2, rig.Sessions.Entries.Count);

                rig.Change(d => d.WebControllerPlainHttpLocalOnly = true, nameof(DashboardViewModel.WebControllerPlainHttpLocalOnly));
                Assert.Single(rig.Sessions.Entries);
                rig.Change(d => d.WebControllerPlainHttpLocalOnly = false, nameof(DashboardViewModel.WebControllerPlainHttpLocalOnly));
                rig.Watch(plain: true);
                rig.Turn(controls: false);
                Assert.Single(rig.Sessions.Entries);

                // A new code with no listener there.
                rig.Turn(controls: true);
                rig.Watch(plain: true);
                Call(rig.Service, "StopWebServer");
                Assert.Equal(2, rig.Sessions.Entries.Count);
                rig.Change(d => d.WebControllerAccessCode = WebControllerAccess.Generate(), nameof(DashboardViewModel.WebControllerAccessCode));
                Assert.Single(rig.Sessions.Entries);
            });
        }

        /// <summary>Turned off while somebody watches, the listener stays long
        /// enough for the pages to hear it. Turned on again meanwhile, it stays
        /// for good.</summary>
        [Fact]
        public void TurnedOff_ThePagesHearItBeforeTheListenerGoes()
        {
            Run(rig =>
            {
                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                var server = rig.Server;
                rig.Watch();
                rig.Turn(play: false);
                Assert.False(rig.Sessions.On);
                Assert.Empty(rig.Sessions.Entries);
                Assert.True(rig.Server?.IsRunning);
                rig.Turn(play: true);
                Thread.Sleep(700);
                rig.Pump();
                Assert.Same(server, rig.Server);

                rig.Watch();
                rig.Turn(play: false);
                Assert.Same(server, rig.Server);
                rig.Until(() => rig.Server == null);
                Assert.False(server.IsRunning);
            });
        }

        /// <summary>The answer page (#600) has the listener alone while Remote
        /// Play is off, gives it up for Remote Play's run, which serves it too,
        /// and gets it back.</summary>
        [Fact]
        public void TheAnswerPage_GivesTheListenerUp_AndGetsItBack()
        {
            Run(rig =>
            {
                rig.Answers.StartPairing();
                rig.Service.ApplyAnswerRoute();
                rig.Until(() => rig.Server?.IsRunning == true);
                Assert.Equal(ServedPages.None, rig.Server.Pages);

                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                Assert.Equal(ServedPages.Play, rig.Server.Pages);
                Assert.Same(rig.Answers, rig.Server.Answers);
                // Its state changes nothing while Remote Play runs.
                rig.Answers.CancelPairing();
                rig.Service.ApplyAnswerRoute();
                Assert.Equal(ServedPages.Play, rig.Server.Pages);

                rig.Answers.StartPairing();
                rig.Turn(play: false);
                rig.Until(() => rig.Server?.IsRunning == true && rig.Server.Pages == ServedPages.None);
                Assert.Equal(3, rig.Made.Count);
            });
        }

        /// <summary>The engine's stop ends every picture, which has ports of
        /// its own and would go on without the listener.</summary>
        [Fact]
        public void TheEnginesStop_EndsEveryPicture()
        {
            Run(rig =>
            {
                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                rig.Watch();
                rig.Service.Stop();
                Assert.False(rig.Sessions.On);
                Assert.Empty(rig.Sessions.Entries);
                Assert.Null(rig.Server);
            });
        }

        /// <summary>The user turns Remote Play on while the engine takes its time
        /// to stop. It stays off, and the next start brings it. Where the user had
        /// turned it off just before, with a phone that watched, the listener is
        /// looked at once more in that time. It then serves the answer page alone,
        /// which is asked for, and not Remote Play's.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TurnedOnWhileTheEngineStops_WaitsForTheNextStart(bool watched)
        {
            Run(rig =>
            {
                var dash = rig.Vm.Dashboard;
                rig.Turn(play: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                // As the engine's start has it.
                dash.PropertyChanged += typeof(InputService).GetMethod("OnDashboardPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)
                    .CreateDelegate<System.ComponentModel.PropertyChangedEventHandler>(rig.Service);
                if (watched)
                {
                    rig.Watch();
                    rig.Answers.StartPairing();
                }
                rig.Pump();
                if (watched) dash.EnableRemotePlay = false;
                dash.WebControllerStatus = "not stopped yet";

                bool turned = false;
                void Stopping(object sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    // The stop has ended the sessions and the listener by now, and the engine is still there.
                    if (e.PropertyName != nameof(DashboardViewModel.WebControllerStatus) || Get<int>(rig.Service, "_stopped") == 0) return;
                    dash.PropertyChanged -= Stopping;
                    Assert.NotNull(Get<InputManager>(rig.Service, "_inputManager"));
                    dash.EnableRemotePlay = false;
                    dash.EnableRemotePlay = turned = true;
                    if (watched) rig.Until(() => rig.Made.Count == 2);
                }
                dash.PropertyChanged += Stopping;
                rig.Service.Stop();
                Assert.Equal((true, false), (turned, rig.Sessions.On));
                if (watched)
                {
                    rig.Until(() => rig.Server?.IsRunning == true);
                    Assert.Equal(ServedPages.None, rig.Server.Pages);
                }
                else Assert.Null(rig.Server);

                Set(rig.Service, "_stopped", 0);
                rig.Turn(engine: true);
                Call(rig.Service, "LetWatch", typeof(InputService).GetProperty("RemotePlayWanted", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(rig.Service));
                Call(rig.Service, "StartWebServerIfEnabled");
                rig.Until(() => rig.Server?.IsRunning == true && rig.Server.Pages == ServedPages.Play);
                Assert.True(rig.Sessions.On);
            });
        }

        /// <summary>A phone's text still waits when the engine stops or PadForge
        /// closes, and its page was left a moment ago. The engine sends what waits
        /// as it ends. None of the text is in it.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheEnginesStop_TakesAWaitingTextBack(bool closes)
        {
            Run(rig =>
            {
                using var sent = new QueuedInput(new StandInDesktop());
                var input = Controls(rig, out var line);
                input.Apply(new PlayInputEvent(PlayInputKind.KeyDown, false, 0, 0x11));
                Assert.Equal("11+", sent.Next());
                input.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'x', 0));
                rig.Sessions.Rest(line, true);
                if (closes) rig.Service.Dispose();
                else rig.Service.Stop();
                Assert.Equal(("11-", false), (sent.Next(), rig.Sessions.On));
            });
        }

        /// <summary>PadForge crashes while somebody at a phone holds W. The key
        /// goes up before the process ends, since nobody lets it go after that.
        /// None of it waits for the interface, which may be what
        /// crashed.</summary>
        [Fact]
        public void ACrash_LetsGoOfWhatADeviceHolds()
        {
            Run(rig =>
            {
                using var sent = new QueuedInput(new StandInDesktop());
                var input = Controls(rig, out var line);
                input.Apply(new PlayInputEvent(PlayInputKind.KeyDown, false, 0, 0x11));
                Assert.Equal("11+", sent.Next());
                // A text that waits is not typed into what comes after the crash, also when the page was left before it.
                input.Apply(new PlayInputEvent(PlayInputKind.Character, false, 'x', 0));
                rig.Sessions.Rest(line, true);
                rig.Service.EndWatchersNow();
                string went = "";
                Assert.True(SpinWait.SpinUntil(() => (went = sent.Taken()) != "", 10_000));
                Assert.Equal(("11-", false), (went, rig.Sessions.On));
            });
            string crash = FenceSource.Body(OffLimitsSource.Read("PadForge.App/Services/InputService.cs"), "public void PanicQuiesceOutputs()");
            Assert.InRange(crash.IndexOf("try { EndWatchersNow(); } catch { }", StringComparison.Ordinal), 1,
                crash.IndexOf("try { _mute?.End(); } catch { }", StringComparison.Ordinal));
        }

        /// <summary>What crashed may hold a lock for good that this needs. The
        /// crash goes on after a moment then.</summary>
        [Fact]
        public void ACrash_WaitsNoLongerThanAMoment()
        {
            Run(rig =>
            {
                using var free = new ManualResetEventSlim();
                bool meanwhile = false;
                Controls(rig, out _, () => meanwhile = free.Wait(TimeSpan.FromSeconds(10)));
                rig.Service.EndWatchersNow();
                free.Set();
                rig.Until(() => !rig.Sessions.On && rig.Sessions.Entries.Count == 0);
                Assert.True(meanwhile);
            });
        }

        /// <summary>Another program has the port. The web controller's card,
        /// whose switch is off, says nothing of it, and the listener comes once
        /// the port is free.</summary>
        [Fact]
        public void AHeldPort_IsTriedAgain_AndLeavesTheOtherCardAlone()
        {
            Run(rig =>
            {
                bool held = true;
                rig.Refuses = () => held;
                rig.Service.WebPortProbe = _ => !held;
                rig.Turn(play: true);
                rig.Until(() => rig.Server == null && Get<bool>(rig.Service, "_webPortInUse"));
                Call(rig.Service, "RefreshServerStatusStrings");
                Assert.Equal(Strings.Instance.Common_Stopped, rig.Vm.Dashboard.WebControllerStatus);

                held = false;
                Set(rig.Service, "_webFailedMs", Environment.TickCount64 - InputService.PortInUseRetryMs);
                Call(rig.Service, "RetryWebServerOnPortInUse");
                rig.Until(() => rig.Server?.IsRunning == true);
                Assert.Equal(ServedPages.Play, rig.Server.Pages);
            });
        }

        /// <summary>Remote Play's page in the program shows the address while
        /// its page is served, and why while a start failed, in another
        /// language too. The web controller's run alone gives it
        /// none.</summary>
        [Fact]
        public void ItsPageInTheProgram_ShowsTheAddress_OrWhyThereIsNone()
        {
            Run(rig =>
            {
                var page = rig.Vm.Dashboard.RemotePlay;
                rig.Vm.Dashboard.EngineStateKey = "Running";
                rig.Turn(controls: true);
                rig.Until(() => rig.Vm.Dashboard.IsWebControllerRunning);
                Assert.Null(page.Address);

                rig.Turn(play: true);
                rig.Until(() => page.HasAddress);
                Assert.Equal(rig.Server.Url + "/play", page.Address);
                Assert.Equal(rig.Server.IsHttps, !page.IsWithoutHttps);
                // The PC joins a ZeroTier network meanwhile.
                Assert.False(page.HasZeroTier);
                rig.Addresses = ("192.168.1.20", "10.147.17.5");
                rig.Server.FollowAddresses();
                rig.Until(() => page.HasZeroTier);
                page.IsAway = true;
                Assert.Equal((rig.Server.ZeroTierUrl + "/play", "http://10.147.17.5:" + Port), (page.Address, rig.Server.ZeroTierUrl));
                page.IsAway = false;
                Assert.Equal((rig.Server.Url + "/play", "http://192.168.1.20:" + Port), (page.Address, rig.Server.Url));
                Assert.Equal(Strings.Instance.Extras_RemotePlay_Status_Ready, page.StatusLine);
                rig.Turn(play: false);
                rig.Until(() => !page.HasAddress);
                Assert.True(rig.Vm.Dashboard.IsWebControllerRunning);
                rig.Turn(controls: false);

                bool held = true;
                rig.Refuses = () => held;
                rig.Service.WebPortProbe = _ => !held;
                rig.Turn(play: true);
                string why = string.Format(Strings.Instance.Extras_RemotePlay_Status_PagePortHeld_Format, Port);
                rig.Until(() => page.StatusLine == why);
                Assert.False(page.IsReady);
                page.ShowAddress(null, null, https: false);
                Call(rig.Service, "RefreshServerStatusStrings");
                Assert.Equal(why, page.StatusLine);

                held = false;
                Set(rig.Service, "_webFailedMs", Environment.TickCount64 - InputService.PortInUseRetryMs);
                Call(rig.Service, "RetryWebServerOnPortInUse");
                rig.Until(() => page.IsReady);
                Assert.Equal(rig.Server.Url + "/play", page.Address);

                // The picture's own port, held by another program.
                var said = (Action<int>)typeof(RemotePlayHost).GetField(nameof(RemotePlayHost.PortHeld), BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(rig.Server.Play.Host);
                said(Port);
                rig.Until(() => !page.IsReady);
                Assert.Equal(string.Format(Strings.Instance.Extras_RemotePlay_Status_PortHeld_Format, Port), page.StatusLine);
                said(0);
                rig.Until(() => page.IsReady);

                rig.Service.Stop();
                rig.Until(() => !page.HasAddress);
            });
        }

        /// <summary>A phone that plays with its picture is no phone of the web
        /// controller: its card does not list it.</summary>
        [Fact]
        public void APadOfRemotePlay_IsNotOnTheWebControllersCard()
        {
            Run(rig =>
            {
                rig.Turn(play: true, controls: true);
                rig.Until(() => rig.Server?.IsRunning == true);
                var came = (Action<WebControllerDevice>)typeof(WebControllerServer)
                    .GetField(nameof(WebControllerServer.DeviceConnected), BindingFlags.Instance | BindingFlags.NonPublic).GetValue(rig.Server);
                came(new WebControllerDevice("play:p1", "Remote Play: Pixel 9", layoutKey: "play:p1"));
                came(new WebControllerDevice("c1", "Pixel 9", layoutKey: "xbox360"));
                rig.Pump();
                Assert.Equal("Pixel 9", Assert.Single(rig.Vm.Dashboard.WebControllerPhones).Name);
            });
        }

        /// <summary>Linked PCs are heard from the start of Remote Link on, so
        /// one that asks while Remote Play is off is told so.</summary>
        [Fact]
        public void LinkedPcs_AreHeardBeforeTheLinkStarts()
        {
            Run(rig =>
            {
                var trust = new PeerTrustStore();
                using var link = new LinkServer(PeerIdentity.Generate(), trust, _ => true);
                Call(rig.Service, "HearLinkedPcs", link, trust);
                Assert.NotNull(link.TalkOpened);
            });
            string start = FenceSource.Body(OffLimitsSource.Read("PadForge.App/Services/InputService.cs"), "private void StartRemoteLinkIfEnabled()");
            int heard = start.IndexOf("HearLinkedPcs(origin, trust);", StringComparison.Ordinal);
            Assert.InRange(heard, 0, start.IndexOf(".Start(", heard, StringComparison.Ordinal));
        }

        /// <summary>A service that trusts two linked PCs, with two places of the
        /// first one that watch, a card of it, the second PC and a phone.</summary>
        private void Paired(Rig rig, Action<PeerTrustStore, string, string> body)
        {
            Clear();
            var settings = new SettingsService(rig.Vm);
            typeof(SettingsService).GetField("_settingsFilePath", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(settings, NewFile());
            rig.Service.SettingsService = settings;
            var trust = settings.RemoteLink.Trust;
            string Pair(byte first) => trust.Grant(Enumerable.Repeat(first, 32).ToArray(), "PC " + first, "today", true, true).FingerprintHex;
            string one = Pair(1), two = Pair(2);
            rig.Turn(play: true);
            rig.Until(() => rig.Server?.IsRunning == true);
            void Asks(string peer, string viewer, bool allow = true)
            {
                rig.Sessions.Ask(new RemotePlayAsk(viewer, "PC", Peer: peer, Viewer: viewer));
                if (allow) Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Last().Id, allow: true, remember: false));
            }
            Asks(one, "tv");
            Asks(one, "phone");
            Asks(two, "desk");
            Asks(one, "window", allow: false);
            rig.Watch();
            Assert.Equal(new[] { one, one, two, one, null }, rig.Sessions.Entries.Select(e => e.Peer));
            body(trust, one, two);
        }

        /// <summary>The user removes a linked PC that watches. All its places are
        /// out of Watching Now at once, and its card goes. Another PC and a phone
        /// watch on. Removing all of them leaves the phone. By the time the
        /// pictures end the PC is no longer trusted.</summary>
        [Fact]
        public void ARemovedPc_WatchesNoLonger()
        {
            Run(rig => Paired(rig, (trust, one, two) =>
            {
                var trusted = new List<int>();
                rig.Sessions.Changed += (_, _) => trusted.Add(trust.Peers.Count);
                Call(rig.Service, "OnPeerRevokeRequested", one.ToLowerInvariant());
                Assert.Equal(new[] { two, null }, rig.Sessions.Entries.Select(e => e.Peer));
                Assert.Equal(new[] { 1 }, trusted);
                Call(rig.Service, "OnPeerRevokeRequested", "nobody");
                Assert.Equal(2, rig.Sessions.Entries.Count);
                Call(rig.Service, "OnPeerRevokeAllRequested");
                Assert.Null(Assert.Single(rig.Sessions.Entries).Peer);
                Assert.Equal(new[] { 1, 0 }, trusted);
            }));
        }

        /// <summary>A PC's request can still wait to be read when the user removes
        /// that PC, or be read at that very moment. It may watch without a card,
        /// and has no picture and no row all the same.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARemovedPcsLastRequest_IsNoLongerHeard(bool meanwhile)
        {
            Run(rig => Paired(rig, (trust, one, two) =>
            {
                rig.Sessions.StopAll();
                rig.Sessions.SetPermission(rig.Sessions.Store.Find(null, one).Id, RemotePlayPermission.Always);
                using var link = new LinkServer(PeerIdentity.Generate(), trust, _ => true);
                Call(rig.Service, "HearLinkedPcs", link, trust);
                using var wire = new RemotePlayWatchPlayerTests.Wire();
                RemotePlayWatchPlayerTests.Pc here = new(wire) { PeerFingerprint = one }, there = new(wire);
                (here.Other, there.Other) = (there, here);
                here.Opened = link.TalkOpened;
                LinkTalk Asks(out Func<bool> isOver)
                {
                    var talk = there.Talks.Open();
                    bool over = false;
                    talk.Closed = _ => Volatile.Write(ref over, true);
                    isOver = () => Volatile.Read(ref over);
                    Assert.True(talk.Say("""{"type":"ask","viewer":"tv"}"""));
                    return talk;
                }
                var first = Asks(out _);
                rig.Until(() => rig.Sessions.Entries.Count == 1);
                Assert.Equal((one, RemotePlayState.Allowed), (rig.Sessions.Entries[0].Peer, rig.Sessions.Entries[0].State));
                first.End("""{"type":"leave"}""");
                rig.Until(() => rig.Sessions.Entries.Count == 0);

                bool came = false;
                void Remove(object sender, EventArgs e)
                {
                    rig.Sessions.Changed -= Remove;
                    came = rig.Sessions.Entries.Count == 1;
                    // The user's click, as far as it has come: the row is there, and ends with it only if somebody looks again.
                    trust.RevokeAll();
                }
                if (!meanwhile) trust.RevokeAll();
                rig.Sessions.Changed += Remove;
                Asks(out var isOver);
                rig.Until(isOver);
                Assert.Equal((meanwhile, 0), (came, rig.Sessions.Entries.Count));
            }));
        }

        // ─────────────────────────────────────────────
        //  What stays
        // ─────────────────────────────────────────────

        /// <summary>The switches, the devices and a pause come back from
        /// PadForge.xml, and a file without them names none of them. A file from
        /// before Automatic Virtual Controller has it on.</summary>
        [Fact]
        public void TheSwitch_TheDevices_AndThePause_ComeBackFromTheFile()
        {
            var play = RemotePlaySessions.Shared;
            var added = new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);
            play.Store.Load(null);
            var (vm, settings) = Arrange();
            string bare = Saved(settings);
            Assert.DoesNotContain("RemotePlayDevices", File.ReadAllText(bare));
            Assert.DoesNotContain("RemotePlayPausedUntil", File.ReadAllText(bare));
            Assert.False(Read(bare).AppSettings.EnableRemotePlay);
            const string Automatic = "<RemotePlayNewController>true</RemotePlayNewController>";
            Assert.Contains(Automatic, File.ReadAllText(bare));
            File.WriteAllText(bare, File.ReadAllText(bare).Replace(Automatic, ""));

            play.Store.Load(new[]
            {
                new RemotePlayDeviceData
                {
                    Id = "d1", Name = "Pixel 9", KeyHash = new string('a', 64), Permission = RemotePlayPermission.Never, Added = added,
                    View = new RemotePlayView { Quality = RemotePlayQuality.Best, Sound = false },
                },
                new RemotePlayDeviceData { Id = "d2", Name = "Gaming PC", Peer = "AB12", Added = added, LastWatched = added.AddDays(1) },
            });
            play.Pause(TimeSpan.FromHours(4));
            var until = play.SavedPause;
            (vm.Dashboard.EnableRemotePlay, vm.Dashboard.RemotePlayNewController) = (true, false);
            string path = Saved(settings);

            play.Store.Load(null);
            play.Resume();
            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(path);
            Assert.Equal((true, false), (vm2.Dashboard.EnableRemotePlay, vm2.Dashboard.RemotePlayNewController));
            Assert.Equal((until, DateTimeKind.Utc), (play.SavedPause, play.SavedPause.Kind));
            Assert.Equal(new[] { ("d1", "Pixel 9", (string)null), ("d2", "Gaming PC", "AB12") }, play.Store.Devices.Select(d => (d.Id, d.Name, d.Peer)));
            var phone = play.Store.Devices[0];
            Assert.Equal((new string('a', 64), RemotePlayPermission.Never, (DateTimeOffset)added), (phone.KeyHash, phone.Permission, phone.Added));
            Assert.Equal((RemotePlayQuality.Best, false), (phone.View.Quality, phone.View.Sound));
            Assert.Equal((DateTimeOffset)added.AddDays(1), play.Store.Devices[1].LastWatched);

            settings2.LoadFromFile(bare);
            Assert.Equal((false, true), (vm2.Dashboard.EnableRemotePlay, vm2.Dashboard.RemotePlayNewController));
            Assert.Empty(play.Store.Devices);
            Assert.Equal(default, play.SavedPause);
        }

        /// <summary>The address the phones know stays while Remote Play is on:
        /// a profile that names another port does not move it, at a switch or
        /// at the start. The profile is saved with its own port all the same,
        /// or with one the user sets. With Remote Play off the profile's port
        /// counts, as it always did.</summary>
        [Theory]
        [InlineData(true, 18099)]
        [InlineData(false, 18098)]
        public void AProfilesPort_DoesNotMoveItsAddress(bool on, int port)
        {
            var (vm, settings) = Arrange();
            vm.Dashboard.EnableRemotePlay = on;
            vm.Dashboard.WebControllerPort = 18099;
            var game = new ProfileData { Id = "game", Name = "Game", EnableWebController = true, WebControllerPort = 18098 };

            using (var service = new InputService(vm) { SettingsService = settings })
            {
                service.ApplyProfile(game);
                Assert.Equal(18098, service.SnapshotCurrentProfile().WebControllerPort);
            }
            Assert.Equal((true, port), (vm.Dashboard.EnableWebController, vm.Dashboard.WebControllerPort));

            // The profile was in use when PadForge closed.
            vm.Dashboard.WebControllerPort = 18099;
            var file = Read(Saved(settings));
            file.AppSettings.WebControllerPort = 18099;
            file.AppSettings.ActiveProfileId = "game";
            file.Profiles = new[] { game };
            string path = NewFile();
            using (var writer = File.Create(path)) new XmlSerializer(typeof(SettingsFileData)).Serialize(writer, file);
            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(path);
            Assert.Equal("game", SettingsManager.ActiveProfileId);
            Assert.Equal((on, true, port), (vm2.Dashboard.EnableRemotePlay, vm2.Dashboard.EnableWebController, vm2.Dashboard.WebControllerPort));

            Assert.Equal(18098, Read(Saved(settings2)).Profiles.Single().WebControllerPort);
            vm2.Dashboard.WebControllerPort = 18096;
            Assert.Equal(18096, Read(Saved(settings2)).Profiles.Single().WebControllerPort);
        }

        /// <summary>Remote Play came on while a game's profile had its own port,
        /// and the Default profile is back since. A restart keeps the address the
        /// phones know, and the Default profile's own port with it. That one is the
        /// web address again when Remote Play is off at the start. A file from
        /// before has one port, and so has one that needs no other.</summary>
        [Theory]
        [InlineData(true, 18098)]
        [InlineData(false, 18099)]
        public void TheDefaultProfilesOwnPort_SurvivesARestart(bool on, int port)
        {
            const string Element = "<DefaultProfileWebControllerPort>18099</DefaultProfileWebControllerPort>";
            var (vm, settings) = Arrange();
            vm.Dashboard.WebControllerPort = 18099;
            Assert.DoesNotContain("DefaultProfileWebControllerPort", File.ReadAllText(Saved(settings)));
            using (var service = new InputService(vm) { SettingsService = settings })
            {
                service.ApplyProfile(new ProfileData { Id = "game", Name = "Game", WebControllerPort = 18098 });
                vm.Dashboard.EnableRemotePlay = true;
                service.ApplyProfile(new ProfileData { WebControllerPort = 18099 });
            }
            Assert.Equal((18098, 18099), (vm.Dashboard.WebControllerPort, vm.Dashboard.ProfileWebPort));
            vm.Dashboard.EnableRemotePlay = on;
            string path = Saved(settings), text = File.ReadAllText(path);
            Assert.Contains("<WebControllerPort>18098</WebControllerPort>", text);
            Assert.Contains(Element, text);

            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(path);
            Assert.Equal((on, port, 18099), (vm2.Dashboard.EnableRemotePlay, vm2.Dashboard.WebControllerPort, vm2.Dashboard.ProfileWebPort));

            // A version that does not know the element reads past it, as this one does past a name it does not know.
            foreach (string other in new[] { "", "<SomethingOfALaterVersion>18099</SomethingOfALaterVersion>" })
            {
                string older = NewFile();
                File.WriteAllText(older, text.Replace(Element, other));
                settings2.LoadFromFile(older);
                Assert.Equal((on, 18098, 18098), (vm2.Dashboard.EnableRemotePlay, vm2.Dashboard.WebControllerPort, vm2.Dashboard.ProfileWebPort));
            }
            Assert.DoesNotContain("DefaultProfileWebControllerPort", File.ReadAllText(Saved(settings2)));
        }

        /// <summary>An undo puts the profile's own port back beside the address
        /// that Remote Play keeps.</summary>
        [Fact]
        public void AnUndo_KeepsTheProfilesOwnPort()
        {
            var (vm, settings) = Arrange();
            using var input = new InputService(vm) { SettingsService = settings };
            vm.Dashboard.WebControllerPort = 18099;
            vm.Dashboard.EnableRemotePlay = true;
            input.ApplyProfile(new ProfileData { Id = "game", Name = "Game", WebControllerPort = 18098 });
            var state = AssistantUndoStore.Take(input, settings);
            vm.Dashboard.WebControllerPort = 18096;
            Assert.Equal(18096, vm.Dashboard.ProfileWebPort);
            AssistantUndoStore.Restore(state, input, settings, vm, null);
            Assert.Equal((18099, 18098), (vm.Dashboard.WebControllerPort, vm.Dashboard.ProfileWebPort));
        }

        /// <summary>Putting back a setup that had Remote Play on would let
        /// devices watch again, so a program's undo refuses and names it. While
        /// it is on, nothing would start.</summary>
        [Fact]
        public void AnUndoThatWouldTurnItOn_NamesIt()
        {
            var (vm, settings) = Arrange();
            using var input = new InputService(vm) { SettingsService = settings };
            var off = AssistantUndoStore.Take(input, settings);
            vm.Dashboard.EnableRemotePlay = true;
            var on = AssistantUndoStore.Take(input, settings);
            Assert.Empty(AssistantUndoStore.NetworkStarts(on, vm));
            vm.Dashboard.EnableRemotePlay = false;
            Assert.Equal(new[] { Strings.Instance.Extras_RemotePlay_Title }, AssistantUndoStore.NetworkStarts(on, vm));
            Assert.Empty(AssistantUndoStore.NetworkStarts(off, vm));
        }

        // ─────────────────────────────────────────────
        //  The card's buttons
        // ─────────────────────────────────────────────

        /// <summary>The app's own sessions count a device for three seconds more.
        /// The gate's tests ask it too.</summary>
        private static void ForgetWhoCouldAct()
            => typeof(RemotePlaySessions).GetField("_lastGone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(RemotePlaySessions.Shared, null);

        /// <summary>A phone's pad can move the pointer and press keys here, and so
        /// can the phone itself once it may control this PC. Meanwhile the buttons
        /// that answer a question refuse PadForge's own clicks and keys, and take
        /// the user's.</summary>
        [Fact]
        public void APhone_CannotAnswerForItself()
        {
            var play = RemotePlaySessions.Shared;
            string key = WebSecrets.New();
            ProgramInputGate.InForceSeam = () => false;
            ProgramInputGate.ExtraInfoSeam = () => PadForge.Engine.Common.InputHookManager.OutputTag;
            try
            {
                play.On = true;
                play.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30", key));
                Assert.True(play.Answer(play.Entries.Single().Id, allow: true, remember: false));
                string id = play.Store.Devices.Single().Id;
                Assert.False(ProgramInputGate.RefusesOwnOutputNow());
                RemotePlayPad pad = null;
                foreach (var (starts, ends) in new (Action, Action)[]
                         {
                             (() => pad = play.OpenPad(id, key), () => play.ClosePad(pad)),
                             (() => play.SetInput(id, true), () => play.SetInput(id, false)),
                         })
                {
                    starts();
                    Assert.Equal((true, true), (ProgramInputGate.RefusesOwnOutputNow(), ProgramInputGate.RefusesTextNow));
                    ProgramInputGate.ExtraInfoSeam = () => IntPtr.Zero;
                    Assert.False(ProgramInputGate.RefusesOwnOutputNow());
                    ProgramInputGate.ExtraInfoSeam = () => PadForge.Engine.Common.InputHookManager.OutputTag;
                    ends();
                    Assert.True(ProgramInputGate.RefusesOwnOutputNow());
                    ForgetWhoCouldAct();
                    Assert.Equal((false, false), (ProgramInputGate.RefusesOwnOutputNow(), ProgramInputGate.RefusesTextNow));
                }
            }
            finally
            {
                ProgramInputGate.InForceSeam = null;
                ProgramInputGate.ExtraInfoSeam = null;
            }
        }

        // ── Helpers ──

        private const int Port = 18097;

        /// <summary>A service with an engine that does nothing, listeners that
        /// take every address, and Remote Play's sessions of its own.</summary>
        private sealed class Rig(Dispatcher dispatcher)
        {
            public readonly MainViewModel Vm = new();
            public InputService Service;
            public readonly RemotePlaySessions Sessions = new(new RemotePlayStore());
            public readonly WebAnswer Answers = new() { RowShows = () => true };
            public readonly List<WebControllerServer> Made = new();
            /// <summary>Runs before a server binds.</summary>
            public Action Lease = () => { };
            /// <summary>Whether another program holds the port.</summary>
            public Func<bool> Refuses = () => false;
            /// <summary>This PC's addresses.</summary>
            public (string, string) Addresses = ("192.168.1.10", null);
            private readonly List<int> _opened = new();

            /// <summary>The ports the firewall was opened at.</summary>
            public int[] Opened { get { lock (_opened) return _opened.ToArray(); } }
            public void Open(int port) { lock (_opened) _opened.Add(port); }

            public WebControllerServer Server => Get<WebControllerServer>(Service, "_webServer");

            public void Change(Action<DashboardViewModel> change, string property)
            {
                change(Vm.Dashboard);
                Call(Service, "OnDashboardPropertyChanged", Vm.Dashboard, new System.ComponentModel.PropertyChangedEventArgs(property));
            }

            public void Turn(bool? play = null, bool? controls = null, bool? engine = null)
            {
                if (engine is { } runs) Set(Service, "_inputManager", runs ? new InputManager() : null);
                if (play is { } on) Change(d => d.EnableRemotePlay = on, nameof(DashboardViewModel.EnableRemotePlay));
                if (controls is { } serve) Change(d => d.EnableWebController = serve, nameof(DashboardViewModel.EnableWebController));
            }

            /// <summary>A phone the user allowed. Its line stays open.</summary>
            public void Watch(bool plain = false)
            {
                Sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30", plain ? null : WebSecrets.New(), Pad: plain ? "p1" : null, Plain: plain));
                Assert.True(Sessions.Answer(Sessions.Entries.Last().Id, allow: true, remember: false));
            }

            public void Pump() => AnswerFromAnotherDeviceTests.Pump(dispatcher);
            public void Until(Func<bool> done) => PumpUntil(dispatcher, done);
        }

        /// <summary>A phone that watches and may control this PC.</summary>
        /// <param name="ending">Runs while its picture ends.</param>
        private static RemotePlayInput Controls(Rig rig, out RemotePlayLine line, Action ending = null)
        {
            rig.Turn(play: true);
            rig.Until(() => rig.Server?.IsRunning == true);
            line = rig.Sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30", WebSecrets.New()));
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Single().Id, allow: true, remember: false, input: true));
            var picture = new Picture(ending);
            Assert.True(rig.Sessions.Show(line, picture));
            picture.Input.Show(StandInDesktop.Main);
            return picture.Input;
        }

        /// <summary>A picture that goes nowhere.</summary>
        private sealed class Picture(Action ending) : IRemotePlayStream
        {
            public RemotePlayInput Input { get; } = new(new TouchOutput(_ => 0), new StandInDesktop());
            public void See(RemotePlayView view) { }
            public void Rest(bool on) { }
            public void Fit(int width, int height, int fps) { }
            public void End()
            {
                ending?.Invoke();
                Input.Dispose();
            }
        }

        private static void Run(Action<Rig> body) => RunSta(dispatcher =>
        {
            var rig = new Rig(dispatcher);
            using var service = rig.Service = new InputService(rig.Vm)
            {
                Answers = rig.Answers, PlaySessions = rig.Sessions, PlayFirewall = rig.Open,
                WebServerFactory = () =>
                {
                    var server = new WebControllerServer(_ => { rig.Lease(); return null; }, () => new Listener(rig.Refuses), plainFirewall: _ => { }) { Addresses = () => rig.Addresses };
                    rig.Made.Add(server);
                    return server;
                },
            };
            rig.Vm.Dashboard.WebControllerPort = Port;
            rig.Turn(engine: true);
            try { body(rig); }
            finally
            {
                Call(service, "StopWebServer");
                Set(service, "_inputManager", null);
            }
        });

        /// <summary>Takes every address, or refuses the first one as a held
        /// port is refused.</summary>
        private sealed class Listener(Func<bool> refuses) : IWebControllerListener
        {
            private readonly IdleListener _idle = new();
            public bool IsListening => _idle.IsListening;
            public void Start(string prefix)
            {
                if (refuses()) throw new HttpListenerException(183);
                _idle.Start(prefix);
            }
            public void AddPrefix(string prefix) => _idle.AddPrefix(prefix);
            public HttpListenerContext GetContext() => _idle.GetContext();
            public void Stop() => _idle.Stop();
            public void Close() => _idle.Close();
        }

        /// <summary>No device, no virtual controller and no profile.</summary>
        private static void Clear()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            (SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder) = (new List<int>(), new List<int>());
        }

        private static (MainViewModel Vm, SettingsService Settings) Arrange()
        {
            Clear();
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            _ = new InputService(vm) { SettingsService = settings };
            return (vm, settings);
        }

        private string NewFile()
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeRemotePlay_" + Guid.NewGuid().ToString("N") + ".xml");
            _files.Add(path);
            return path;
        }

        private string Saved(SettingsService settings)
        {
            string path = NewFile();
            Assert.True(settings.SaveToFile(path));
            return path;
        }

        private static SettingsFileData Read(string path)
        {
            using var file = File.OpenRead(path);
            return (SettingsFileData)new XmlSerializer(typeof(SettingsFileData)).Deserialize(file);
        }
    }
}
