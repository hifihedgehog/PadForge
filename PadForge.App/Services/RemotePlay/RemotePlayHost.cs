using System.Net;
using System.Net.Sockets;
using PadForge.Common.Crosshairs;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Sound;
using PadForge.Services.TouchController;

namespace PadForge.Services.RemotePlay
{
    /// <summary>One display of this PC, as a viewer can pick it.</summary>
    /// <param name="Id">Its Windows name (\\.\DISPLAY2).</param>
    /// <param name="Rate">Its refresh rate in hertz, or 0 when Windows does not
    /// say.</param>
    internal sealed record RemotePlayDisplay(string Id, int Width, int Height, bool Main, int Rate = 0)
    {
        /// <summary>How many pictures a second the display with that Windows name
        /// draws, or 0 when Windows does not say.</summary>
        public static int RateOf(string id) => Whole(TouchControllerOverlay.RefreshOf(id));

        /// <summary>Windows cuts a rate to a whole number, so 29.97 is 29 there and
        /// 59.94 is 59 (mpv, video/out/w32_common.c). Such a display goes by the
        /// next one. A viewer that got no more than 29 a second would have pictures
        /// late, and miss some.</summary>
        internal static int Whole(int hertz) => (hertz + 1) % 6 == 0 ? hertz + 1 : hertz;
    }

    /// <summary>
    /// Where the pictures and the sound of everyone who watches come from.
    /// There is one stream for each display somebody looks at, one for the
    /// sound, and one UDP port on each address of this PC that a browser came
    /// in on. Each is there while somebody needs it.
    ///
    /// <para>Locks are taken in one order: the sessions', a
    /// <see cref="RemotePlayStream"/>'s, this one's or the sound's. Nothing
    /// here calls the sessions with its own lock held.</para>
    /// </summary>
    internal sealed class RemotePlayHost
    {
        private readonly RemotePlaySessions _sessions;
        private readonly Func<IReadOnlyList<RemotePlayDisplay>> _displays;
        private readonly Action<string, StreamViewer> _watch;
        private readonly PcSound _sound;
        private readonly Lazy<DtlsIdentity> _identity = new(() => new DtlsIdentity());
        private readonly object _gate = new();
        private readonly Dictionary<IPEndPoint, (RtcSocket Socket, int Viewers)> _ports = new();
        private readonly Dictionary<string, DisplayStream> _streams = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="displays">Test seam: the PC's displays.</param>
        /// <param name="watch">Test seam: what takes a viewer to a
        /// display.</param>
        /// <param name="sound">Test seam: the PC's sound.</param>
        /// <param name="touches">Test seam: what touches the PC's
        /// screen.</param>
        /// <param name="desktop">Test seam: what Windows says of the
        /// desktop.</param>
        internal RemotePlayHost(RemotePlaySessions sessions, Func<IReadOnlyList<RemotePlayDisplay>> displays = null, Action<string, StreamViewer> watch = null,
            PcSound sound = null, TouchOutput touches = null, RemotePlayDesktop desktop = null)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _displays = displays ?? Attached;
            _watch = watch ?? Watch;
            _sound = sound ?? new PcSound();
            Touches = touches ?? TouchOutput.Shared;
            Desktop = desktop ?? new RemotePlayDesktop();
        }

        internal TouchOutput Touches { get; }
        internal RemotePlayDesktop Desktop { get; }

        /// <summary>Raised with the picture's port when another program or
        /// Windows holds it, and with 0 once a port opened. On the thread that
        /// answers the browser, with no lock held.</summary>
        internal event Action<int> PortHeld;

        /// <summary>What a viewer can pick from now, by number.</summary>
        internal IReadOnlyList<RemotePlayDisplay> Displays() => _displays();

        private static IReadOnlyList<RemotePlayDisplay> Attached()
            => DisplayBounds.All().Where(d => d.Name.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.Name.Length).ThenBy(d => d.Name, StringComparer.Ordinal)
                .Select(d => new RemotePlayDisplay(d.Name, d.Bounds.Width, d.Bounds.Height, d.Primary, RemotePlayDisplay.RateOf(d.Name))).ToArray();

        /// <summary>The display a pick stands for now: its own while that is
        /// attached, else the main one. Empty on a PC with none.</summary>
        internal string DisplayOf(string pick)
        {
            var displays = _displays();
            return (displays.FirstOrDefault(d => string.Equals(d.Id, pick, StringComparison.OrdinalIgnoreCase))
                    ?? displays.FirstOrDefault(d => d.Main))?.Id ?? string.Empty;
        }

        /// <summary>Gives a viewer to its display's stream, or to a new
        /// one.</summary>
        internal void Show(string display, StreamViewer viewer) => _watch(display, viewer);

        private void Watch(string display, StreamViewer viewer)
        {
            lock (_gate)
            {
                if (_streams.TryGetValue(display, out var stream) && stream.Add(viewer)) return;
                _streams[display] = stream = new DisplayStream(display);
                stream.Add(viewer);
            }
        }

        /// <summary>Starts or ends the PC's sound for one viewer.</summary>
        /// <param name="linked">Whether it is a linked PC's window.</param>
        internal void Listen(MediaSender viewer, bool on, bool linked) => _sound.Listen(viewer, on, linked);

        /// <summary>Takes everyone who listens past a mute of the PC's output.
        /// False when they would hear nothing after it. Throws when it may go a
        /// moment later (<see cref="PcSound.PassMute"/>).</summary>
        internal bool PassMute() => _sound.PassMute();

        /// <summary>The stream of a device over one way to it. The sessions
        /// hear when it can show nothing, and the device when Windows keeps the
        /// desktop to itself, a program hides the pointer, its silence let go of
        /// what it held, or this PC has other displays.</summary>
        /// <param name="linked">Whether it goes to a linked PC's window.</param>
        internal RemotePlayStream Make(RemotePlayLine line, IRtpPath path, Action hangUp, MediaPlan plan, string profile, LinkStreamWish room, bool linked = false)
        {
            var stream = new RemotePlayStream(this, path, hangUp, plan, profile, room, linked, line.Session?.Cause) { Held = line.Tell };
            stream.Failed = why => _sessions.End(stream, why);
            stream.Input.PointerSeen = line.Tell;
            stream.Input.Released = line.TellReleased;
            stream.DisplaysChanged = () => line.TellDisplays(Displays);
            return stream;
        }

        // ─────────────────────────────────────────────
        //  A browser
        // ─────────────────────────────────────────────

        /// <summary>
        /// Answers a browser that offers to receive. Its device's picture goes
        /// there once the connection is up, and no longer to the connection it
        /// had before. Null for a device that may not watch, and when there is
        /// no answer, which ends its session.
        /// </summary>
        /// <param name="local">The address the browser reaches this PC at, with
        /// the port for the picture. Null when there is none.</param>
        /// <param name="room">The browser's screen in its own pixels, the most
        /// pictures a second it can show, and what it decodes.</param>
        internal string Answer(RemotePlayLine line, IPEndPoint local, string offer, LinkStreamWish room)
        {
            if (!_sessions.MayWatch(line)) return null;
            if (local == null)
            {
                _sessions.Fail(line, RemotePlayEnd.Unreachable);
                return null;
            }
            local = new IPEndPoint(HostAddress.For(local.Address), local.Port);
            RtcSocket port = null;
            RtcPeer peer = null;
            int? held = null;
            try
            {
                port = Open(local, out bool made);
                if (made) held = 0;
                peer = RtcPeer.Make(port, _identity.Value, offer);
            }
            catch (Exception e)
            {
                // Another program has the port, or the offer is a strange one.
                if (port == null && e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied }) held = local.Port;
                SdlDiagLog.WriteLine($"REMOTE PLAY network: {local}: {e.Message}");
            }
            if (held != null) PortHeld?.Invoke(held.Value);
            if (peer == null)
            {
                if (port != null) Close(local);
                _sessions.Fail(line);
                return null;
            }
            var stream = Make(line, peer, peer.Dispose, peer.Answer.Plan, peer.Answer.H264Profile, room);
            peer.RtcpArrived = stream.Hear;
            peer.Connected = () => stream.Start(peer.Way);
            peer.Closed = why =>
            {
                Close(local);
                stream.End();
                // A browser that left or fell silent may come back with another offer.
                if (why == RtcEnd.Unreachable) _sessions.Unconnected(stream, RemotePlayEnd.Unreachable);
                else if (why == RtcEnd.NotSecured) _sessions.Unconnected(stream, RemotePlayEnd.Failed);
            };
            if (_sessions.Show(line, stream)) return peer.Answer.Text;
            stream.End();
            return null;
        }

        /// <summary>The port on that address, for one more viewer.</summary>
        private RtcSocket Open(IPEndPoint local, out bool made)
        {
            lock (_gate)
            {
                var (socket, viewers) = _ports.GetValueOrDefault(local);
                made = socket == null;
                socket ??= new RtcSocket(local);
                _ports[local] = (socket, viewers + 1);
                return socket;
            }
        }

        private void Close(IPEndPoint local)
        {
            lock (_gate)
            {
                var (socket, viewers) = _ports[local];
                if (viewers > 1) _ports[local] = (socket, viewers - 1);
                else
                {
                    _ports.Remove(local);
                    socket.Dispose();
                }
            }
        }
    }
}
