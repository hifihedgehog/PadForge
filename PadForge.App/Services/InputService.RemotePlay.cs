using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Resources.Strings;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Services
{
    /// <summary>
    /// Remote Play's part of the service: when it is on, the pages the web
    /// controller's listener serves for it, the firewall's opening for its
    /// picture, the linked PCs that ask to watch, the virtual controller of a
    /// device that watches, and the PC's mute while one does.
    /// </summary>
    public partial class InputService
    {
        /// <summary>How long the pages that watch or wait have to hear that
        /// Remote Play went off, where the listener goes with it.</summary>
        private const int PlayFarewellMs = 500;

        /// <summary>How long a crash waits until those who watch have let
        /// go.</summary>
        private const int PlayCrashMs = 500;

        /// <summary>Where the paired PCs are connected, or null while Remote
        /// Link is off.</summary>
        internal LinkServer Link => _linkServer;

        /// <summary>Who may watch this PC. A test gives its own.</summary>
        internal RemotePlaySessions PlaySessions { get; set; } = RemotePlaySessions.Shared;

        /// <summary>Opens the firewall for the picture. A test gives its
        /// own.</summary>
        internal Action<int> PlayFirewall { get; set; } = port => WebControllerServer.EnsureInboundFirewallRule("PadForge Remote Play", "UDP", port);

        /// <summary>Opens the PC's outputs to mute one. A test gives its
        /// own.</summary>
        internal Func<Action, IPcOutputs> PlayOutputs { get; set; } = PcOutputs.Open;

        private RemotePlayWeb _play;
        private PcMute _mute;
        private Task _playFirewallRun = Task.CompletedTask;

        /// <summary>Remote Play's page, picture and sound. Making them opens
        /// nothing.</summary>
        private RemotePlayWeb Play
        {
            get
            {
                if (_play != null) return _play;
                _play = new RemotePlayWeb(PlaySessions);
                _play.Host.PortHeld += port => _dispatcher.BeginInvoke(() => _mainVm.Dashboard.RemotePlay.ShowHeldPort(port));
                return _play;
            }
        }

        /// <summary>Mute This PC While Streaming. Making it opens
        /// nothing.</summary>
        internal PcMute Mute => LazyInitializer.EnsureInitialized(ref _mute, () => new PcMute(
            () => _mainVm.Dashboard.RemotePlayMute && PlaySessions.Entries.Any(e => e.State != RemotePlayState.Waiting),
            _settingsService?.MutedOutputs ?? new MutedOutputs(() => { }),
            () => _dispatcher.Invoke(() => _settingsService?.SaveNow() == true),
            () => Play.Host.PassMute(),
            news => PlayOutputs(news)));

        /// <summary>Whether Remote Play runs: its switch is on and the engine
        /// runs, whose devices its pads are. An engine that is stopping counts as
        /// stopped, though it can be there for seconds more.</summary>
        private bool RemotePlayWanted => _mainVm.Dashboard.EnableRemotePlay && _inputManager != null && Volatile.Read(ref _stopped) == 0;

        /// <summary>Lets devices ask to watch, or ends every picture and every
        /// pad.</summary>
        private void LetWatch(bool on)
        {
            PlaySessions.Changed -= OnPlaySessionsChanged;
            if (on) PlaySessions.Changed += OnPlaySessionsChanged;
            PlaySessions.On = on;
            Mute.Follow();
        }

        /// <summary>Its switch was turned. Off ends every picture and every
        /// pad.</summary>
        private void ApplyRemotePlay()
        {
            bool heard = PlaySessions.Entries.Count > 0;
            LetWatch(RemotePlayWanted);
            // A page that hears nothing keeps trying for two minutes.
            if (heard && WebPagesWanted == ServedPages.None)
                Task.Delay(PlayFarewellMs).ContinueWith(_ => _dispatcher.BeginInvoke(new Action(ApplyWebPages)), TaskScheduler.Default);
            else ApplyWebPages();
        }

        /// <summary>PadForge crashes. Every picture ends, and what a device holds
        /// down goes up, since nobody lets it go after that. The thread that
        /// crashed only waits for it, and not for long: a lock that this needs may
        /// be held for good.</summary>
        internal void EndWatchersNow()
            => Task.Factory.StartNew(() =>
            {
                PlaySessions.On = false;
                InputManager.FlushPendingInput();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Wait(PlayCrashMs);

        /// <summary>Opens the firewall for the picture, which leaves from the
        /// web address's port number on UDP. netsh takes its time, so this runs
        /// off the interface's thread, and one after the other: the rule stays
        /// at the newest port. It is never taken away, as the web address's is
        /// not.</summary>
        private void OpenPlayPort()
        {
            int port = WebPort;
            _playFirewallRun = _playFirewallRun.ContinueWith(_ => PlayFirewall(port), TaskScheduler.Default);
        }

        /// <summary>Remote Play's page in the program shows where a device
        /// opens it, or why nothing is served.</summary>
        private void ShowPlayAddress(WebControllerServer server, string why)
        {
            bool served = server is { IsRunning: true } && server.Pages.HasFlag(ServedPages.Play);
            string Page(string url) => served && url != null ? url + RemotePlayWeb.RoutePath : null;
            _mainVm.Dashboard.RemotePlay.ShowAddress(Page(server?.Url), why, served && server.IsHttps, Page(server?.ZeroTierUrl));
        }

        /// <summary>Remote Play is wanted and nothing serves its page, so a
        /// start failed.</summary>
        private void ShowWhyNoPlayPage()
        {
            if (_webServer != null || !RemotePlayWanted) return;
            var s = Strings.Instance;
            ShowPlayAddress(null, _webPortInUse ? string.Format(s.Extras_RemotePlay_Status_PagePortHeld_Format, _webFailedPort) : s.Server_FailedToStart);
        }

        /// <summary>Lets linked PCs ask to watch this one. While Remote Play is
        /// off they are told so at once.</summary>
        private void HearLinkedPcs(LinkServer server, PeerTrustStore trust)
            => server.TalkOpened = new RemotePlayLink(Play.Sessions, Play.Host, trust.ResolvePeerLabel, server.PeerAddress, () => WebPort,
                peer => trust.Peers.Any(p => string.Equals(p.FingerprintHex, peer, StringComparison.OrdinalIgnoreCase))).Open;

        /// <summary>The user removed a linked PC, which is no longer trusted by
        /// now. Its connection ends first, and then what it watches. A request of
        /// it that is read after that is refused.</summary>
        private void EndRemovedPc(string fingerprint)
        {
            _linkServer?.RevokePeer(fingerprint);
            PlaySessions.StopPeer(fingerprint);
        }

        // ─────────────────────────────────────────────
        //  The controllers of those who watch
        // ─────────────────────────────────────────────

        /// <summary>The controllers that had their turn, each with the session
        /// it came with. One that the user takes off its virtual controller
        /// stays off until its device starts to watch again.</summary>
        private readonly HashSet<(int Session, Guid Device)> _playControllers = new();
        private int _playControllersQueued;

        /// <summary>Somebody may have started to watch. A kept phone has its
        /// pad before that and a linked PC its controllers, so no device walk
        /// follows.</summary>
        private void OnPlaySessionsChanged(object sender, EventArgs e)
        {
            Mute.Follow();
            if (Interlocked.Exchange(ref _playControllersQueued, 1) != 0) return;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                Volatile.Write(ref _playControllersQueued, 0);
                GiveWatchersControllers();
            }));
        }

        /// <summary>Whoever watches can play at once: each of its controllers
        /// that no virtual controller uses gets an Xbox Series X|S controller of its
        /// own. One that connected to the linked PC by itself can be a
        /// neighbor's, so it gets none until the user has assigned it in one
        /// profile. From then on it plays at once in every other.</summary>
        /// <param name="again">Everyone has a new turn, since the virtual
        /// controllers are another profile's now or the setting came
        /// on.</param>
        internal void GiveWatchersControllers(bool again = false)
        {
            if (again) _playControllers.Clear();
            // The end of a profile switch runs this again.
            if (Volatile.Read(ref _stopped) != 0 || _inputManager == null || VmMappingsStale) return;
            var watching = PlaySessions.Entries.Where(e => e.State != RemotePlayState.Waiting).ToArray();
            _playControllers.RemoveWhere(c => !watching.Any(w => w.Id == c.Session));
            if (watching.Length == 0 || !_mainVm.Dashboard.RemotePlayNewController || DeviceAssignments == null) return;

            bool gave = false;
            foreach (var ud in UserDeviceSnapshot())
            {
                // A device without a row on the Devices page yet comes with the walk that makes it.
                if (ud is not { IsOnline: true } || !IsHomeOfferEligible(ud) || _mainVm.Devices.FindByGuid(ud.InstanceGuid) == null) continue;
                if (ud.Device is RemotePeerDevice shared
                    && PadForge.Common.DeviceTransport.ConnectsByItself(shared.SdlGuid, shared.VendorId, shared.ProductId)
                    && !SettingsManager.IsAssignedInAnyProfile(ud.InstanceGuid)) continue;
                var device = ud.InstanceGuid;
                var turns = watching.Where(w => w.Controllers && IsPadOf(ud, w)).Select(w => (w.Id, device)).ToArray();
                if (turns.All(_playControllers.Contains)) continue;
                _playControllers.UnionWith(turns);
                if (SettingsManager.GetAssignedSlots(device).Count > 0) continue;

                int slot = DeviceAssignments.CreateSlot(VirtualControllerType.Xbox);
                if (slot < 0)
                {
                    // There is no room for another. It has its turn when there is.
                    _playControllers.ExceptWith(turns);
                    continue;
                }
                DeviceAssignments.AssignDeviceToSlot(device, slot);
                // It is in use now, so no open page offers it as a new one.
                _assignOfferBaselineKnown.Add(device);
                foreach (var pad in _mainVm.Pads)
                    if (pad.AssignOfferGuid == device) pad.ClearAssignOffer();
                gave = true;
            }
            if (gave) ReEvaluateHomeOffer();
        }

        /// <summary>Whether a device is the pad of somebody's page, or a
        /// controller of the linked PC that watches.</summary>
        private static bool IsPadOf(UserDevice ud, RemotePlayEntry watching)
            => string.IsNullOrEmpty(watching.Peer)
                ? ud.DevicePath == WebControllerServer.PlayPath(watching.Pad)
                : ud.Device is RemotePeerDevice peer && string.Equals(peer.Info.PeerFingerprintHex, watching.Peer, StringComparison.OrdinalIgnoreCase);
    }
}
