using PadForge.Engine.RemoteLink;
using PadForge.Services.RemotePlay;

namespace PadForge.Services
{
    /// <summary>
    /// Remote Play's part of the service: when it is on, the pages the web
    /// controller's listener serves for it, the firewall's opening for its
    /// picture, and the linked PCs that ask to watch.
    /// </summary>
    public partial class InputService
    {
        /// <summary>How long the pages that watch or wait have to hear that
        /// Remote Play went off, where the listener goes with it.</summary>
        private const int PlayFarewellMs = 500;

        /// <summary>Who may watch this PC. A test gives its own.</summary>
        internal RemotePlaySessions PlaySessions { get; set; } = RemotePlaySessions.Shared;

        /// <summary>Opens the firewall for the picture. A test gives its
        /// own.</summary>
        internal Action<int> PlayFirewall { get; set; } = port => WebControllerServer.EnsureInboundFirewallRule("PadForge Remote Play", "UDP", port);

        private RemotePlayWeb _play;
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

        /// <summary>Whether Remote Play runs: its switch is on and the engine
        /// runs, whose devices its pads are.</summary>
        private bool RemotePlayWanted => _mainVm.Dashboard.EnableRemotePlay && _inputManager != null;

        /// <summary>Its switch was turned. Off ends every picture and every
        /// pad.</summary>
        private void ApplyRemotePlay()
        {
            bool heard = PlaySessions.Entries.Count > 0;
            PlaySessions.On = RemotePlayWanted;
            // A page that hears nothing keeps trying for two minutes.
            if (heard && WebPagesWanted == ServedPages.None)
                Task.Delay(PlayFarewellMs).ContinueWith(_ => _dispatcher.BeginInvoke(new Action(ApplyWebPages)), TaskScheduler.Default);
            else ApplyWebPages();
        }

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
            _mainVm.Dashboard.RemotePlay.ShowAddress(served ? server.Url + RemotePlayWeb.RoutePath : null, why, served && server.IsHttps);
        }

        /// <summary>Lets linked PCs ask to watch this one. While Remote Play is
        /// off they are told so at once.</summary>
        private void HearLinkedPcs(LinkServer server, PeerTrustStore trust)
            => server.TalkOpened = new RemotePlayLink(Play.Sessions, Play.Host, trust.ResolvePeerLabel, server.PeerAddress, () => WebPort).Open;
    }
}
