using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>
    /// Socket transport for Remote Link (issue #138): a TCP control listener for
    /// the pairing handshake and a UDP socket for the input/feedback stream, the
    /// DsuMotionServer shape but bound to all interfaces with its own magic.
    /// Mirrors WebControllerServer's lifecycle (Start/Stop, DeviceConnected/
    /// DeviceDisconnected events) so InputService wires it the same way.
    ///
    /// Off by default — nothing listens until Start is called. The crypto peer
    /// identity gate (LinkConnection) runs before any RemotePeerDevice is created,
    /// so an unknown peer's input never reaches the pipeline.
    /// </summary>
    public sealed partial class LinkServer : IDisposable
    {
        private const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);

        private readonly PeerIdentity _identity;
        private readonly PeerTrustStore _trust;
        private readonly Func<PendingPairing, PairingApproval> _approve;
        private readonly Func<string> _nowUtc;
        /// <summary>This PC's clock. A test gives two PCs clocks that
        /// differ.</summary>
        internal Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;
        private readonly byte[] _caps;

        private readonly object _lock = new();
        private readonly object _registrationGate = new();
        private readonly LinkAdmissionCoordinator _admissions = new();
        private long _lifecycleVersion;
        private sealed class RekeyWork
        {
            internal CancellationTokenSource Lifetime;
            internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal long Generation;
            internal LinkPeerConnection Retired;
            internal TaskCompletionSource ConnectionChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RekeyWork> _rekeying = new(StringComparer.OrdinalIgnoreCase);

        public bool IsPeerConnecting(string fingerprint) => !string.IsNullOrEmpty(fingerprint)
            && (_rekeying.ContainsKey(fingerprint) || _admissions.HasPending(fingerprint));
        internal Task[] RekeyTasks => _rekeying.Values.Select(work => work.Done.Task).ToArray();

        private LinkExposureSnapshot PrepareExposure(IReadOnlyList<RemotePeerDeviceInfo> source)
        {
            var exposure = source is LinkExposureSnapshot prepared ? new LinkExposureSnapshot(prepared)
                : new LinkExposureSnapshot(source) { ServerGeneration = Volatile.Read(ref _lifecycleVersion) };
            exposure.AdmissionFactory ??= _admissions.Capture();
            exposure.ExchangeTime ??= KeyExchangeTime;
            exposure.Clock ??= Clock;
            return exposure;
        }
        private readonly List<LinkPeerConnection> _connections = new();
        private readonly HashSet<LinkPeerConnection> _routeReaders = new();
        private TcpListener _tcp;
        private Socket _udp;
        private CancellationTokenSource _cts;
        private int _port;
        private Timer _reaper;
        private readonly Dictionary<IPAddress, int> _pendingHandshakes = new(); // by the caller's address, guarded by itself

        // Internet lane (#294): active punch/control sinks routed off the shared
        // UDP socket. Additive to the LAN/TCP path: when empty (the default and
        // whenever the internet lane is off), RouteDatagram behaves exactly as
        // before. Punch datagrams (0xC2/0xC3) fan to every registered puncher
        // (each rejects a wrong nonce itself); control datagrams (0xC0/0xC1)
        // route to the channel whose id matches.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Action<IPEndPoint, byte[]>> _punchSinks = new();
        private readonly OwnedLinkCallbacks<uint, Action<byte[]>> _controlSinks = new();

        // Relay lane (#294): iroh relay fallback when no punch can land. Both
        // peers behind CGNAT/symmetric NAT have NO direct path; the only route
        // is a third box both can reach outbound. FlexInput gets this from
        // iroh's hosted relays; PadForge speaks the same open protocol to the
        // same free relays (IrohRelayClient). Control datagrams demux by
        // channel id, HELLOs by nonce, sealed session datagrams by AEAD trial
        // open, mirroring the UDP loop.
        // TWO relay clients, never one. Every running instance is BOTH a host
        // (listening on the identity its own code derives) and potentially a
        // caller (dialling someone else's code, on whatever relay THAT code
        // names). A single shared client made those two roles destroy each
        // other: the dial disposed the listener's connection, and the
        // listener's restart loop disposed the dial's a few seconds later, so
        // a real two-machine connect could never survive. They are separate
        // connections with separate identities, and each live connection
        // remembers which one carries it.
        // Host identities, from the codes, by public key. A code that was renewed
        // is still good for a while, and each code has an identity of its own.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IrohRelayClient> _relayListen = new();
        private IrohRelayClient _relayIdentity; // STABLE identity, for reconnect
        private IrohRelayClient _relayDial;     // ephemeral, for outgoing calls
        private readonly SemaphoreSlim _relayListenGate = new(1, 1);
        private readonly SemaphoreSlim _relayIdentityGate = new(1, 1);
        private readonly SemaphoreSlim _relayDialGate = new(1, 1);
        private readonly OwnedLinkCallbacks<uint, Action<byte[], byte[]>> _relayControlSinks = new();
        private readonly OwnedLinkCallbacks<string, Action<byte[], uint>> _relayHelloWaiters = new();
        /// <summary>First byte of a relay HELLO (peer key announcement). The
        /// 0xC0-0xC3 space belongs to control/punch; sealed frames start
        /// (type&lt;&lt;4)|epoch with type 1..7, so 0xC4 is unclaimed.</summary>
        public const byte TagRelayHello = 0xC4;
        /// <summary>The host's answer to a HELLO, so the caller knows someone
        /// is listening on the code before it starts the handshake.</summary>
        public const byte TagRelayHelloAck = 0xC5;
        private readonly OwnedLinkCallbacks<uint, Action> _relayAckWaiters = new();
        /// <summary>Listen-side control sinks keyed by the CALLER's relay key.
        /// The code-derived channel is fixed, so keying the listen side by
        /// channel would make two simultaneous callers overwrite each other.
        /// Source keys are unique per caller, so this is collision-free.</summary>
        private readonly OwnedLinkCallbacks<string, Action<byte[]>> _relayListenSinks = new();
        /// <summary>Callers whose handshake is already running, so the repeated
        /// HELLOs a caller sends while waiting never start a second one.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _relayInFlight = new();
        private int _punchSinkCounter;

        // Covers the human approval too; a slowloris (stalled handshake) still times
        // out, and the concurrency cap bounds how many can pend (and pop dialogs) at once.
        private const int HandshakeTimeoutSeconds = 180;
        private const int MaxPendingHandshakes = 8;
        /// <summary>How many of those places one address may hold, so that one
        /// alone cannot keep the others out.</summary>
        private const int MaxPendingFromOneAddress = 4;
        /// <summary>How long two PCs may take to exchange keys, whichever of them
        /// called. No person is asked before that, so a connection that says
        /// nothing gives its place back soon. A test sets its own.</summary>
        internal TimeSpan KeyExchangeTime { get; init; } = TimeSpan.FromSeconds(10);
        private static readonly long IdleDropTicks = System.Diagnostics.Stopwatch.Frequency * 15; // 15s of no datagrams

        public event Action<RemotePeerDevice> DeviceConnected;
        public event Action<RemotePeerDevice> DeviceDisconnected;
        /// <summary>A registered peer device's analog key list changed (the
        /// device list's v9 tail): the owner's keyboard reported a key its list
        /// lacked. Registration does not run again for that, so the pickers
        /// built from the list rebuild on this.</summary>
        public event Action<RemotePeerDevice> DeviceKeyOrderChanged;
        /// <summary>A peer's LAST session dropped (timeout, revocation, stop), by
        /// fingerprint. The owner releases any output ownership that peer held
        /// on local shared devices (#402): a peer that leaves mid-rumble sent
        /// no zero, and without this the rumble it wrote last would stand.</summary>
        public event Action<string> PeerDropped;

        /// <summary>True while at least one session with this peer is in the
        /// list. The owner's output router asks this at claim and release time
        /// (#402), under its own lock, instead of tracking connect and drop
        /// events, whose order across threads is not the order of membership.</summary>
        public bool IsPeerConnected(string fingerprintHex)
        {
            if (string.IsNullOrEmpty(fingerprintHex)) return false;
            lock (_lock)
                return _connections.Any(c => string.Equals(c.PeerFingerprintHex, fingerprintHex, StringComparison.OrdinalIgnoreCase));
        }
        // A status CODE, not English text: the App maps it to a localized string. Engine
        // can't reach the App's resources, so it must not emit user-facing prose (#138 F35).
        public event Action<LinkStatus> StatusChanged;

        public enum LinkStatusKind { Listening, Stopped, StartFailed, PeerTimedOut, ConnectFailed, LinkRejected, PeerConnected }

        /// <summary>How a call to another PC ended.</summary>
        public enum CallEnd
        {
            /// <summary>The two PCs did not get to each other this way. Another way
            /// can.</summary>
            NotReached,
            /// <summary>They did, and no link came of it: somebody said no or
            /// nothing, or one of them left. Or another call of the two PCs is
            /// open. Another way leads to the same people.</summary>
            Answered,
            /// <summary>They did, and then the other PC stopped answering. A call
            /// that waited for this one goes out by itself.</summary>
            WentSilent,
            Linked,
        }

        public readonly struct LinkStatus
        {
            public LinkStatusKind Kind { get; }
            public int Port { get; }
            public string Peer { get; }       // fingerprint, for PeerTimedOut / PeerConnected
            public int DeviceCount { get; }   // for PeerConnected
            public string Message { get; }    // exception text (already runtime English) for *Failed / Rejected
            public LinkStatus(LinkStatusKind kind, int port = 0, string peer = null, int deviceCount = 0, string message = null)
            { Kind = kind; Port = port; Peer = peer; DeviceCount = deviceCount; Message = message; }
        }

        /// <summary>Authenticated reverse traffic. The receiver takes its device gate before TryCommit.</summary>
        public event Action<LinkIncomingFrame> FrameReceived;

        /// <summary>Supplies the local devices to expose to a peer. Used by inbound
        /// (responder) connections so both sides share their controllers, not just the
        /// one that initiated. The outbound path passes its list to ConnectAsync.</summary>
        public Func<IReadOnlyList<RemotePeerDeviceInfo>> ExposeProvider { get; set; }

        public LinkServer(PeerIdentity identity, PeerTrustStore trust, Func<PendingPairing, PairingApproval> approve,
            byte[] capabilities = null, Func<string> nowUtcProvider = null)
        {
            _identity = identity ?? throw new ArgumentNullException(nameof(identity));
            _trust = trust ?? throw new ArgumentNullException(nameof(trust));
            _approve = approve ?? (_ => (PairingApproval)false);
            _caps = capabilities ?? new byte[] { 1, 0 };
            _nowUtc = nowUtcProvider ?? (() => DateTime.UtcNow.ToString("o"));
        }

        public bool IsRunning { get; private set; }
        public int Port => _port;

        /// <summary>True when at least one peer has a live session (someone may be
        /// consuming our shared devices). Used to keep the poll loop at full rate so
        /// shared-device input is sampled smoothly, not at the idle ~20 Hz.</summary>
        public bool HasConnections { get { lock (_lock) return _connections.Count > 0; } }

        // Diagnostics (test/telemetry): datagrams the UDP loop saw vs successfully opened.
        public int DiagDatagramsReceived;
        public int DiagDatagramsOpened;
        public int DiagDatagramsSent;
        public int DiagOutputSent;      // reverse-feedback frames we sealed+sent (#138 M2)
        public int DiagOutputReceived;  // reverse-feedback frames we opened+surfaced
        public int DiagDemandSent;      // source-demand frames we sealed+sent (#241)
        public int DiagDemandReceived;  // source-demand frames we opened+surfaced (#241)
        public int DiagAudioReceived;   // speaker PCM blocks we opened+surfaced (#138)
        public string DiagLastError;

        // STUN probe state (#294 step 1). The probe reuses the ONE bound UDP
        // socket, because a NAT mapping is per socket: the mapped endpoint is
        // only valid for the socket that asked. Responses arrive on the shared
        // receive loop, which routes any STUN Binding success (matched by the
        // RFC 5389 magic cookie plus a live transaction id) to the pending
        // probe instead of trying to open it as a session.
        private volatile TaskCompletionSource<IPEndPoint> _stunPending;
        private volatile byte[] _stunTxId;
        private volatile IPEndPoint _stunServer;
        // One probe at a time: two concurrent probes interleaving their
        // pending/txId writes could cross-wire responses between servers and
        // misclassify the NAT (adversarial review finding 2).
        private readonly SemaphoreSlim _stunGate = new(1, 1);

        /// <summary>This socket's public endpoint from the last successful STUN
        /// probe, or null if never probed / no server answered.</summary>
        public IPEndPoint PublicEndpoint { get; private set; }

        /// <summary>True when the last probe saw two servers report different
        /// mapped ports for this socket: endpoint-dependent (symmetric) NAT,
        /// where plain UDP hole punching won't work. The UI pre-warns.</summary>
        public bool IsHardNat { get; private set; }

        /// <summary>This socket's classified NAT behavior from the last probe
        /// (#294), used to decide punch strategy. Null until probed.</summary>
        public NatProfile Nat { get; private set; }

        private Timer _natKeepalive;
        private IPEndPoint _stunKeepaliveServer;
        private int _keepaliveTicks;

        /// <summary>Raised when the STUN keepalive observes a DIFFERENT public
        /// endpoint, so the host can re-mint and re-show this PC's connection
        /// code (a stale code points at a dead port and can never be punched).
        /// The first answer after none counts too, as on a PC that started
        /// before its network.</summary>
        public event Action<IPEndPoint> PublicEndpointChanged;

        /// <summary>
        /// Keeps this socket's NAT mapping alive and its external port STABLE
        /// while Remote Link runs (#294).
        ///
        /// MEASURED on a real Verizon CGNAT (2026-08-10): an idle UDP mapping
        /// survives 20 s but is GONE by 40 s. Without this, the public endpoint
        /// baked into a shared code dies within a minute of minting: the peer
        /// sprays a closed port, and our probes reach them from a new port their
        /// port-restricted filter drops, so both directions fail with zero
        /// inbound probes. That was the observed field failure.
        ///
        /// A refresh also PINS the port: re-probing the same socket returns the
        /// same mapping, so a code shared minutes ago still works.
        /// </summary>
        public void StartNatKeepalive(TimeSpan? interval = null)
        {
            // 15 s sits comfortably under the measured 20 s floor, with room
            // for a lost datagram before the mapping could lapse.
            var period = interval ?? TimeSpan.FromSeconds(15);
            _natKeepalive?.Dispose();
            _keepaliveTicks = 0;
            SdlDiagLog.WriteLine($"STUN keepalive: armed every {period.TotalSeconds:0}s (measured CGNAT expiry: alive@20s, gone@40s)");
            _natKeepalive = new Timer(_ => { PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.LinkNat); _ = NatKeepaliveTickAsync(); }, null, period, period);
        }

        private async Task NatKeepaliveTickAsync()
        {
            try
            {
                var sock = _udp;
                if (sock == null) return;
                // Never fight a full classification probe; skip this tick.
                if (!await _stunGate.WaitAsync(0).ConfigureAwait(false)) return;
                try
                {
                    var server = _stunKeepaliveServer;
                    if (server == null)
                    {
                        foreach (var (host, port) in StunClient.DefaultServers)
                        {
                            if (PadForge.Engine.Common.OutboundNetworkGate.RefusesHost(host)) continue;
                            try
                            {
                                var addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork).ConfigureAwait(false);
                                if (addrs.Length > 0) { server = new IPEndPoint(addrs[0], port); break; }
                            }
                            catch { }
                        }
                        _stunKeepaliveServer = server;
                    }
                    if (server == null) return;

                    var ep = await OneStunProbeAsync(sock, server, CancellationToken.None).ConfigureAwait(false);
                    int tick = Interlocked.Increment(ref _keepaliveTicks);
                    if (ep == null)
                    {
                        // Drop the cached address so the next tick re-resolves.
                        // It was resolved once and kept forever, so a server
                        // that went away (or a DNS answer that rotated) meant
                        // the keepalive silently stopped holding the mapping
                        // for the rest of the session.
                        _stunKeepaliveServer = null;
                        SdlDiagLog.WriteLine($"STUN keepalive tick {tick}: no response (re-resolving next tick)");
                        return;
                    }
                    // The mapping belongs to the socket that probed. A tick
                    // already inside the await when the stop ran would otherwise
                    // publish it back over the null the stop just wrote, and the
                    // moved guard below hides that: the previous value is null
                    // after a stop, so the stale address lands with no log line
                    // at all. Disposing a timer does not wait for a callback in
                    // flight, so this check is the only thing ordering the two.
                    if (!IsRunning || !ReferenceEquals(_udp, sock)) return;
                    var prev = PublicEndpoint;
                    PublicEndpoint = ep;
                    if (!ep.Equals(prev))
                    {
                        SdlDiagLog.WriteLine($"STUN keepalive: public endpoint MOVED {prev?.ToString() ?? "(none)"} -> {ep} (re-minting code)");
                        PublicEndpointChanged?.Invoke(ep);
                    }
                    // Liveness heartbeat once a minute: proves the mapping is
                    // being held (and at which port) without flooding the ring.
                    else if (tick % 4 == 1)
                        SdlDiagLog.WriteLine($"STUN keepalive tick {tick}: mapping held at {ep}");
                }
                finally { _stunGate.Release(); }
            }
            catch { /* keepalive must never take the link down */ }
        }

        /// <summary>
        /// Learns this socket's public endpoint via STUN (#294 step 1), reusing
        /// the bound UDP socket so the mapping matches the one a punch would use.
        /// Probes two independent servers to classify hard NAT. Sends are done
        /// through the socket directly; responses come back through the shared
        /// receive loop (<see cref="RouteStunResponse"/>). Safe to call while the
        /// server is running and connections are live: STUN datagrams demux from
        /// sealed session datagrams by the magic cookie.
        /// </summary>
        public async Task<StunResult> ProbePublicEndpointAsync(CancellationToken ct = default)
        {
            var sock = _udp;
            if (sock == null) return null;

            await _stunGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Probe ALL servers (not just two) IN ORDER so the mapping's
                // per-destination behavior is classifiable: equal ports = cone,
                // stepped ports = sequential-symmetric (predictable, punchable),
                // erratic = random-symmetric (needs a relay).
                IPEndPoint first = null;
                var observedPorts = new List<int>();
                IPAddress addr = null;

                foreach (var (host, port) in StunClient.DefaultServers)
                {
                    if (ct.IsCancellationRequested) break;
                    if (PadForge.Engine.Common.OutboundNetworkGate.RefusesHost(host)) continue;
                    IPAddress[] addrs;
                    try { addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false); }
                    catch { continue; }
                    if (addrs.Length == 0) continue;

                    // Try each resolved address until one answers. Taking only
                    // addrs[0] let a single blackholed address disqualify the
                    // whole server, and the NAT classification needs at least
                    // two servers' observations to say anything at all.
                    IPEndPoint ep = null;
                    foreach (var a in addrs)
                    {
                        if (ct.IsCancellationRequested) break;
                        ep = await OneStunProbeAsync(sock, new IPEndPoint(a, port), ct).ConfigureAwait(false);
                        if (ep != null) break;
                    }
                    if (ep == null) continue;
                    first ??= ep;
                    addr ??= ep.Address;
                    observedPorts.Add(ep.Port);
                }

                if (first == null) return null;

                var profile = NatProfile.Classify(addr, observedPorts);
                bool hardNat = profile.Kind == NatKind.SymmetricRandom; // only random symmetric is truly un-punchable

                // Only meaningful for the socket that asked: the stop clears
                // these so a restarted socket never advertises the old mapping.
                // That holds only while this probe still owns the socket. The
                // probe awaits every server in turn, so a stop partway through
                // used to be undone here, one line after the comment claiming
                // it could not be.
                if (!IsRunning || !ReferenceEquals(_udp, sock)) return null;
                PublicEndpoint = first;
                IsHardNat = hardNat;
                Nat = profile;
                SdlDiagLog.WriteLine($"STUN profile: kind={profile.Kind} public={first} delta={profile.Delta} ports=[{string.Join(",", observedPorts)}]");
                return new StunResult { PublicEndpoint = first, IsHardNat = hardNat };
            }
            finally { _stunGate.Release(); }
        }

        private async Task<IPEndPoint> OneStunProbeAsync(Socket sock, IPEndPoint server, CancellationToken ct)
        {
            if (PadForge.Engine.Common.OutboundNetworkGate.Refuses(server?.Address)) return null;
            // ONE transaction id across the retransmits (RFC 5389 §7.2.1): a
            // fresh id per attempt rejected any response slower than one
            // attempt window (finding 4).
            var req = StunClient.BuildBindingRequest(out var txId);
            var tcs = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stunTxId = txId;
            _stunServer = server;
            _stunPending = tcs;
            try
            {
                for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
                {
                    try { await sock.SendToAsync(req, SocketFlags.None, server, ct).ConfigureAwait(false); }
                    catch { return null; }

                    using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timer.CancelAfter(TimeSpan.FromMilliseconds(600));
                    try { return await tcs.Task.WaitAsync(timer.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* retransmit */ }
                    catch { return null; }
                }
                return null;
            }
            finally { _stunPending = null; _stunTxId = null; _stunServer = null; }
        }

        /// <summary>Routes an inbound datagram that is a STUN Binding response to
        /// the pending probe. Returns true if consumed (the receive loop then
        /// skips its session-open attempt). Matched by the SOURCE ADDRESS of the
        /// queried server plus the magic cookie plus the live transaction id, so
        /// neither a data datagram nor an off-path injection from another
        /// address can complete the probe (finding 5).</summary>
        private bool RouteStunResponse(ReadOnlySpan<byte> datagram, IPEndPoint from)
        {
            var pending = _stunPending;
            var txId = _stunTxId;
            var server = _stunServer;
            if (pending == null || txId == null || server == null) return false;
            if (datagram.Length < 20) return false;
            if (!from.Address.Equals(server.Address)) return false;
            // Cheap cookie precheck before the full parse.
            if (datagram[4] != 0x21 || datagram[5] != 0x12 || datagram[6] != 0xA4 || datagram[7] != 0x42)
                return false;
            var ep = StunClient.ParseBindingResponse(datagram, txId);
            if (ep == null) return false;
            pending.TrySetResult(ep);
            return true;
        }

        public bool Start(int port) => Start(port, IPAddress.Any);

        /// <summary>Starts on one local address. The app listens on every
        /// address, through the overload above. The tests pass loopback, so
        /// the test host opens nothing the network can reach.</summary>
        internal bool Start(int port, IPAddress bindAddress)
        {
            if (IsRunning) return true;
            Interlocked.Increment(ref _lifecycleVersion);
            _port = port;
            _cts = new CancellationTokenSource();

            try
            {
                // The test host binds loopback alone (NetworkListenerGate).
                PadForge.Engine.Common.NetworkListenerGate.Enter(bindAddress);
                _tcp = new TcpListener(bindAddress, port);
                _tcp.Start();

                _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try { _udp.IOControl(SIO_UDP_CONNRESET, new byte[4], null); } catch { /* non-Windows */ }
                _udp.Bind(new IPEndPoint(bindAddress, port));
                // Report the port actually bound. With port 0 (ephemeral) the
                // requested value is meaningless, and every candidate we
                // advertise is built from Port, so a peer would be told to
                // punch ":0".
                if (_udp.LocalEndPoint is IPEndPoint bound) _port = bound.Port;
            }
            catch (Exception ex)
            {
                // Port already held (stale socket / another process): tear the partial start
                // down so we don't leak a live listener that re-collides on the next enable,
                // and report failure so the caller can null us out (#138 F05).
                try { _tcp?.Stop(); } catch { }
                try { _udp?.Close(); } catch { }
                try { _cts?.Dispose(); } catch { }
                _tcp = null; _udp = null; _cts = null;
                DiagLastError = "start: " + ex.Message;
                StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.StartFailed, message: ex.Message));
                return false;
            }

            IsRunning = true;
            // Start the loops inline so the accept/receive registrations happen
            // synchronously here (deferring to Task.Run made them late under load).
            // ConfigureAwait(false) on their awaits keeps the continuations — and the
            // approval callback — off the UI thread, so there is no deadlock.
            _ = AcceptLoopAsync(_cts.Token);
            _ = UdpLoopAsync(_cts.Token);
            // 3s tick: keepalive (so a quiet-but-live connection isn't reaped, and the
            // responder learns the initiator's endpoint even with no input flowing),
            // then reap genuinely dead ones.
            _reaper = new Timer(_ => { PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.LinkReaper); try { SendKeepalives(); ReapDeadConnections(); MaintainPaths(); } catch { } }, null, 3000, 3000);
            StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.Listening, port: port));
            return true;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            Interlocked.Increment(ref _lifecycleVersion);
            IsRunning = false;
            _admissions.Stop();
            // The STUN-learned mapping belongs to the socket being closed; a
            // restarted socket gets a different mapping, so never let the old
            // one be advertised (finding 8).
            PublicEndpoint = null;
            IsHardNat = false;
            Nat = null;
            try { _natKeepalive?.Dispose(); } catch { }
            _natKeepalive = null;
            _stunKeepaliveServer = null;
            try { _cts.Cancel(); } catch { }
            _reaper?.Dispose(); _reaper = null;
            LinkPeerConnection[] conns;
            lock (_lock)
            {
                conns = _connections.Concat(_routeReaders).Distinct().ToArray();
                _connections.Clear();
                _routeReaders.Clear();
                _rekeying.Clear();
            }
            foreach (var c in conns) DropConnection(c);
            try { _tcp?.Stop(); } catch { }
            try { _udp?.Close(); } catch { }
            // Null both, like the failed-Start path does. Every send path reads
            // the field and checks it for null, so a closed-but-non-null socket
            // turned each of those into a caught ObjectDisposedException
            // instead of the clean "not running" answer they test for.
            _tcp = null;
            _udp = null;
            foreach (var pair in _relayListen) EndListenRelay(pair.Value);
            try { _relayIdentity?.Dispose(); } catch { }
            try { _relayDial?.Dispose(); } catch { }
            _relayIdentity = null;
            _relayDial = null;
            _cts?.Dispose();
            // Null like the failed-Start path: ConnectAsync reads _cts?.Token, and
            // a disposed-but-non-null CTS throws ObjectDisposedException there.
            _cts = null;
            StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.Stopped));
        }

        // ── Relay-to-direct upgrade (#294) ──────────────────────────────────
        // A session that established over the relay keeps working, but pays an
        // extra hop for every frame. Once a direct path becomes possible (the
        // peers move onto one LAN, or a NAT relaxes) the session should take
        // it. iroh does exactly this; without it a relayed link stays relayed
        // even with the two machines side by side. The relay carries the
        // signaling, so the simultaneity a punch needs is free.

        /// <summary>Our current candidate endpoints for a peer to punch.</summary>
        private List<IPEndPoint> PathCandidates()
        {
            var list = new List<IPEndPoint>();
            var pub = PublicEndpoint;
            if (pub != null) list.Add(pub);
            foreach (var lan in LocalAddresses())
            {
                var ep = new IPEndPoint(lan, _port);
                if (!list.Contains(ep)) list.Add(ep);
            }
            return list;
        }

        /// <summary>The most addresses one offer names. Whoever takes the offer
        /// sends probes to each of them for eight seconds.</summary>
        private const int MaxPathCandidates = 16;

        internal static byte[] EncodeCandidates(IReadOnlyList<IPEndPoint> eps)
        {
            var buf = new List<byte>();
            byte n = (byte)Math.Min(eps.Count, MaxPathCandidates);
            buf.Add(n);
            for (int i = 0; i < n; i++)
            {
                var ip = eps[i].Address.GetAddressBytes();
                buf.Add((byte)ip.Length);
                buf.AddRange(ip);
                var port = new byte[2];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(port, (ushort)eps[i].Port);
                buf.AddRange(port);
            }
            return buf.ToArray();
        }

        internal static List<IPEndPoint> DecodeCandidates(byte[] payload)
        {
            var eps = new List<IPEndPoint>();
            if (payload == null || payload.Length < 1) return eps;
            int o = 0, n = Math.Min((int)payload[o++], MaxPathCandidates);
            for (int i = 0; i < n; i++)
            {
                if (o >= payload.Length) break;
                int len = payload[o++];
                if (len != 4 && len != 16) break;
                if (o + len + 2 > payload.Length) break;
                var ip = new IPAddress(payload.AsSpan(o, len).ToArray()); o += len;
                ushort port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(o)); o += 2;
                if (IsOnePc(ip)) eps.Add(new IPEndPoint(ip, port));
            }
            return eps;
        }

        /// <summary>Whether another PC can be at the address. Loopback is this
        /// one, and an IPv4 address from 224 on is a multicast, a reserved or a
        /// broadcast one.</summary>
        private static bool IsOnePc(IPAddress ip)
            => !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6Multicast
                && (ip.AddressFamily != AddressFamily.InterNetwork || ip.GetAddressBytes()[0] < 224);

        private void SendPathOffer(LinkPeerConnection c)
        {
            try
            {
                var cands = PathCandidates();
                if (cands.Count == 0) return;
                ulong ts = (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
                System.Threading.Interlocked.Exchange(ref c.LastOfferTicks, System.Diagnostics.Stopwatch.GetTimestamp());
                SendSealed(c, c.DataSession.Seal(LinkMessageType.PathOffer, 0, ts, EncodeCandidates(cands)));
            }
            catch (Exception ex) { DiagLastError = "pathoffer-send: " + ex.Message; }
        }

        private void OnPathOffer(LinkPeerConnection c, byte[] payload)
        {
            var peerCands = DecodeCandidates(payload);
            if (peerCands.Count == 0) return;

            // Answer with our own candidates unless we just offered, so the
            // peer punches at the same time without an offer ping-pong.
            long since = System.Diagnostics.Stopwatch.GetTimestamp() - System.Threading.Interlocked.Read(ref c.LastOfferTicks);
            if (since > System.Diagnostics.Stopwatch.Frequency * 3) SendPathOffer(c);

            if (System.Threading.Interlocked.Exchange(ref c.UpgradeRunning, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try { await TryUpgradeAsync(c, peerCands).ConfigureAwait(false); }
                catch (Exception ex) { DiagLastError = "pathupgrade: " + ex.Message; }
                finally { System.Threading.Interlocked.Exchange(ref c.UpgradeRunning, 0); }
            });
        }

        private async Task TryUpgradeAsync(LinkPeerConnection c, IReadOnlyList<IPEndPoint> peerCandidates)
        {
            var sock = _udp;
            if (sock == null || c.PathNonce == null || c.PeerUdpEndpoint != null) return;

            var adapter = new UdpPunchAdapter(sock);
            int key = Interlocked.Increment(ref _punchSinkCounter);
            _punchSinks[key] = (from, dg) => adapter.OnDatagram?.Invoke(from, dg);
            try
            {
                var self = new List<IPEndPoint>();
                if (PublicEndpoint != null) self.Add(PublicEndpoint);
                foreach (var lan in LocalAddresses()) self.Add(new IPEndPoint(lan, _port));

                var puncher = new HolePuncher(adapter, c.PathNonce, sprayInterval: null,
                    selfEndpoints: self, selfFingerprint: _identity?.Fingerprint);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                IPEndPoint won;
                try { won = await puncher.PunchAsync(peerCandidates, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { won = null; }
                if (won == null) return;

                // Take the direct path PROVISIONALLY. A punch probe carries the
                // shared nonce in the clear, so anyone who saw one can replay it
                // from a spoofed source and win this punch; they cannot forge a
                // sealed frame. Stamping direct-liveness from the probe (as this
                // did) treated the punch itself as proof and handed a replayer
                // the session's outbound path for a full six seconds. Liveness
                // is now stamped only by TryDispatchSession, on a datagram that
                // actually opened, and an upgrade that produces none is reverted
                // in two seconds by MaintainPaths.
                System.Threading.Interlocked.Exchange(ref c.LastDirectTicks, 0);
                System.Threading.Interlocked.Exchange(ref c.UpgradeProvisionalTicks,
                    System.Diagnostics.Stopwatch.GetTimestamp());
                c.PeerUdpEndpoint = won;
                SdlDiagLog.WriteLine($"PATH upgraded (provisional): relay -> direct {won} for peer {Short(c.PeerFingerprintHex)}");
            }
            finally { _punchSinks.TryRemove(key, out _); }
        }

        /// <summary>Runs on the reaper tick: offer a path on relayed sessions,
        /// and drop back to the relay when an upgraded direct path goes quiet.</summary>
        private void MaintainPaths()
        {
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long freq = System.Diagnostics.Stopwatch.Frequency;
            foreach (var c in conns)
            {
                if (c.RelayClient == null || c.RelayPeerKey == null) continue; // not a relayed session
                if (c.PeerUdpEndpoint == null)
                {
                    // Still on the relay: offer a path every ~15 s.
                    if (now - System.Threading.Interlocked.Read(ref c.LastOfferTicks) > freq * 15)
                        SendPathOffer(c);
                }
                else
                {
                    // Upgraded but not yet CONFIRMED: no sealed datagram has
                    // arrived over the new path. Two seconds is generous for a
                    // peer that just answered a punch on it, and a replayed
                    // probe never produces one at all.
                    long last = System.Threading.Interlocked.Read(ref c.LastDirectTicks);
                    long prov = System.Threading.Interlocked.Read(ref c.UpgradeProvisionalTicks);
                    if (last == 0 && prov != 0 && now - prov > freq * 2)
                    {
                        c.PeerUdpEndpoint = null;
                        System.Threading.Interlocked.Exchange(ref c.UpgradeProvisionalTicks, 0);
                        System.Threading.Interlocked.Exchange(ref c.LastOfferTicks, 0);
                        SdlDiagLog.WriteLine($"PATH upgrade unconfirmed (no sealed traffic), back to relay for peer {Short(c.PeerFingerprintHex)}");
                        continue;
                    }
                    // Confirmed but since gone quiet: fall back.
                    if (last != 0 && now - last > freq * 6)
                    {
                        c.PeerUdpEndpoint = null;
                        System.Threading.Interlocked.Exchange(ref c.LastOfferTicks, 0);
                        SdlDiagLog.WriteLine($"PATH downgraded: direct went quiet, back to relay for peer {Short(c.PeerFingerprintHex)}");
                    }
                }
            }
        }

        private void SendKeepalives()
        {
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            foreach (var c in conns)
            {
                try { SendSealed(c, c.DataSession.Seal(LinkMessageType.Keepalive, 0, 0, Array.Empty<byte>())); }
                catch { }
            }
        }

        private void ReapDeadConnections()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            LinkPeerConnection[] dead;
            lock (_lock)
            {
                dead = _connections.Where(c => now - System.Threading.Interlocked.Read(ref c.LastActivityTicks) > IdleDropTicks).ToArray();
                foreach (var c in dead) _connections.Remove(c);
            }
            foreach (var c in dead) { DropConnection(c); StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.PeerTimedOut, peer: c.PeerFingerprintHex)); }
        }

        /// <summary>Initiate an outbound pairing/reconnect to a peer, optionally exposing local devices.</summary>
        public async Task<bool> ConnectAsync(string host, int port, IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, CancellationToken ct = default)
        {
            if (PadForge.Engine.Common.OutboundNetworkGate.RefusesHost(host)) return false;
            // IPv4 to match the IPv4 UDP data socket (the DsuMotionServer model);
            // a default dual-stack TcpClient yields IPv4-mapped-IPv6 endpoints the
            // IPv4 UDP socket can't SendTo.
            var client = new TcpClient(AddressFamily.InterNetwork);
            var exposure = PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
            bool registered = false;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(HandshakeTimeoutSeconds));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts?.Token ?? CancellationToken.None, timeout.Token);
                await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
                var channel = new TcpControlChannel(client.GetStream());
                var result = await LinkConnection.RunInitiatorAsync(channel, _identity, _trust, exposure, _caps, _approve, _nowUtc(), linked.Token).ConfigureAwait(false);

                var peerIp = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                if (peerIp.IsIPv4MappedToIPv6) peerIp = peerIp.MapToIPv4();
                registered = Register(result, client, new IPEndPoint(peerIp, port), exposure,
                    knownTcpTarget: new IPEndPoint(peerIp, port));
                return registered;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.ConnectFailed, message: ex.Message));
                return false;
            }
            finally
            {
                if (!registered) { try { client.Dispose(); } catch { } }
            }
        }

        /// <summary>Calls a paired peer at the address its beacon came from. Any
        /// PC can send that beacon, so the paired peer's key has to answer there.
        /// Another PC gets no link and brings no pairing question.</summary>
        public Task<bool> ReconnectAsync(string host, int port, byte[] peerPublicKey,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, CancellationToken ct = default)
        {
            var exposure = PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
            exposure.Reconnect = new LinkReconnectAuthorization(peerPublicKey, () => _trust.IsTrusted(peerPublicKey));
            return ConnectAsync(host, port, exposure, ct);
        }

        // ── Internet lane: punch + handshake over the shared UDP socket (#294) ──
        //
        // Additive to ConnectAsync (TCP/LAN). The socket adapters send on _udp
        // and receive via the RouteDatagram demux above; a session registers its
        // sinks for the duration of the punch+handshake, then deregisters. On
        // success the peer is Register()ed with the punched UDP endpoint, so the
        // sealed data plane flows exactly as on the LAN.

        private sealed class UdpPunchAdapter : IPunchTransport
        {
            private readonly Socket _sock;
            public Action<IPEndPoint, byte[]> OnDatagram { get; set; }
            public UdpPunchAdapter(Socket s) { _sock = s; }
            public async Task SendToAsync(byte[] dg, IPEndPoint dest, CancellationToken ct)
            {
                if (PadForge.Engine.Common.OutboundNetworkGate.Refuses(dest?.Address)) return;
                try { await _sock.SendToAsync(dg, SocketFlags.None, dest, ct).ConfigureAwait(false); }
                catch (ObjectDisposedException) { } catch (SocketException) { }
            }
        }

        private sealed class UdpControlAdapter : IDatagramTransport
        {
            private readonly Socket _sock;
            private readonly Func<IPEndPoint> _peer;
            public Action<byte[]> OnDatagram { get; set; }
            public UdpControlAdapter(Socket s, Func<IPEndPoint> peer) { _sock = s; _peer = peer; }
            public async Task SendAsync(byte[] dg, CancellationToken ct)
            {
                var ep = _peer();
                if (ep == null) return;
                if (PadForge.Engine.Common.OutboundNetworkGate.Refuses(ep.Address)) return;
                try { await _sock.SendToAsync(dg, SocketFlags.None, ep, ct).ConfigureAwait(false); }
                catch (ObjectDisposedException) { } catch (SocketException) { }
            }
        }

        /// <summary>Two-way internet-lane connect (#294): BOTH peers call this
        /// with the OTHER's candidate endpoints, a shared nonce, and complementary
        /// handshake roles (the lower fingerprint passes handshakeAsInitiator
        /// true). Both spray and both listen, so both NATs open even when neither
        /// is full-cone. Returns true on success (the peer is Registered).
        /// <see cref="CallByPunchAsync"/> tells the two ways to fail
        /// apart.</summary>
        public async Task<bool> ConnectByPunchAsync(
            IReadOnlyList<IPEndPoint> candidates, byte[] sharedNonce, bool handshakeAsInitiator,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, TimeSpan? punchTimeout = null,
            CancellationToken ct = default)
            => await CallByPunchAsync(candidates, sharedNonce, handshakeAsInitiator, exposeLocal, punchTimeout, null, ct)
                .ConfigureAwait(false) == CallEnd.Linked;

        /// <summary><see cref="ConnectByPunchAsync"/> with how the call ended, so
        /// the caller goes on to the relay only when the other PC was not
        /// reached. Held open up to <paramref name="punchTimeout"/> so a human
        /// delay between the two people clicking Connect still lands. One session
        /// runs on a nonce at a time: while another dial of this PC runs on it, or
        /// the always-on responder answers the peer on it, the call waits for that
        /// one and ends as it does, and dials once that one has reached nobody or
        /// its PC is gone. Two PCs have one call at a time: one that is open on
        /// another way, whoever made it, answers this one too.</summary>
        /// <param name="issuedAt">When the peer's call was issued that this one
        /// goes back to, from the DHT. The poll reads it late, and a call with the
        /// peer that has ended since then was that one.</param>
        public Task<CallEnd> CallByPunchAsync(
            IReadOnlyList<IPEndPoint> candidates, byte[] sharedNonce, bool handshakeAsInitiator,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, TimeSpan? punchTimeout = null,
            DateTimeOffset? issuedAt = null, CancellationToken ct = default)
        {
            if (sharedNonce is not { Length: HolePuncher.NonceLen }) return Task.FromResult(CallEnd.NotReached);
            string key = Convert.ToHexString(sharedNonce);
            // A session reset asks nobody, so no other call answers it.
            string pair = exposeLocal is LinkExposureSnapshot { Reconnect: not null } ? null : key;
            return OneCallAsync(key, pair, issuedAt,
                () => PunchConnectAsync(handshakeAsInitiator, candidates, sharedNonce, exposeLocal,
                    punchTimeout ?? TimeSpan.FromSeconds(30), ct), ct);
        }

        // Nonces we are already auto-responding to, so a spray (many probes per
        // second) starts exactly one responder session.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _autoResponding = new();

        // The punch sessions that run on this PC, dialed and answered, by their
        // nonce, and the relay calls it makes by the relay key they call, each with
        // its end. Two PCs have one nonce for every call between them, and the
        // channel id comes from it, so a second session would take the first one's
        // control datagrams. The always-on responder answers no nonce in here:
        // every session's punch sink already sees each probe that reaches the
        // socket. Both PCs list each other as paired, so the PC whose pass dials
        // hears the answering PC's probes, which carry the pass's own nonce.
        private readonly Dictionary<string, Task<CallEnd>> _calls = new(StringComparer.Ordinal);
        // The call with each PC that last ended after both had exchanged keys, by the nonce of their codes. A call stays in the
        // DHT for three minutes, and one issued up to At was that one and is not answered again. At is its end, or the exchange
        // of the keys when the other PC went silent: that one can have started again and called since. Ahead is by how much the
        // other PC's clock, which gives the issue, is ahead of this one's. A version that does not tell its clock counts as
        // having this PC's.
        private readonly Dictionary<string, (DateTimeOffset At, TimeSpan Ahead, bool WentSilent)> _callsEnded = new(StringComparer.Ordinal);
        // A record from a clock that is two minutes ahead, the most it may be, counts as fresh for five.
        private static readonly TimeSpan CallsEndedKept = TimeSpan.FromMinutes(5);
        private readonly object _punchNoncesLock = new();

        /// <summary>What names the calls between this PC and another one: the nonce
        /// that both derive from each other's codes.</summary>
        private string PairOf(byte[] fingerprint) => Convert.ToHexString(LinkCode.TwoWayPunchNonce(_identity.Fingerprint, fingerprint));

        private Task<bool> HasOpenCallAsync(string pair)
            => pair == null ? Task.FromResult(false) : _admissions.HasOpenAsync(peer => PairOf(Convert.FromHexString(peer)) == pair);

        /// <summary>Whether a call of these two PCs is open, or has had its answer
        /// since then. A further one would ask the same two people
        /// again.</summary>
        private async Task<bool> HasAnswerAsync(string pair, DateTimeOffset since)
        {
            if (pair == null) return false;
            if (await HasOpenCallAsync(pair).ConfigureAwait(false)) return true;
            lock (_punchNoncesLock) return _callsEnded.TryGetValue(pair, out var ended) && !ended.WentSilent && since <= ended.At;
        }

        /// <param name="key">What only one call at a time can use: the nonce of a
        /// punch, or the relay key that a code names.</param>
        /// <param name="pair">What names the calls of the two PCs
        /// (<see cref="PairOf"/>). Null when the caller does not know it.</param>
        /// <param name="dial">Null when the other PC called anew and this session
        /// made way. The answer to that call is the one to wait for then.</param>
        private async Task<CallEnd> OneCallAsync(string key, string pair, DateTimeOffset? issuedAt, Func<Task<CallEnd?>> dial, CancellationToken ct)
        {
            var began = Clock();
            while (true)
            {
                var own = new TaskCompletionSource<CallEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<CallEnd> running;
                lock (_punchNoncesLock)
                {
                    if (issuedAt is { } issued && _callsEnded.TryGetValue(key, out var ended) && issued - ended.Ahead <= ended.At) return CallEnd.Answered;
                    // Entered in the same lock the responder checks, so no answer
                    // can start between this look and the entry.
                    if (!_calls.TryGetValue(key, out running)) _calls[key] = own.Task;
                }
                CallEnd? end = null;
                if (running != null)
                {
                    // Asked whether its other PC is still there, it ends soon when
                    // nobody is.
                    await HasOpenCallAsync(pair).ConfigureAwait(false);
                    try { end = await running.WaitAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return CallEnd.NotReached; }
                    if (end is CallEnd.NotReached or CallEnd.WentSilent) continue;
                }
                else
                {
                    try
                    {
                        if (await HasAnswerAsync(pair, began).ConfigureAwait(false)) end = CallEnd.Answered;
                        // While this one reached nobody, another call of the two PCs
                        // can have come.
                        else if ((end = await dial().ConfigureAwait(false)) == CallEnd.NotReached
                            && await HasAnswerAsync(pair, began).ConfigureAwait(false)) end = CallEnd.Answered;
                    }
                    finally { EndCall(key, own, end); }
                }
                if (end is { } known) return known;
            }
        }

        /// <summary>After the session's own cleanup, so a dial that waited registers
        /// its channel only once this one let go.</summary>
        private void EndCall(string key, TaskCompletionSource<CallEnd> call, CallEnd? end)
        {
            lock (_punchNoncesLock) _calls.Remove(key);
            call.TrySetResult(end ?? CallEnd.NotReached);
        }

        private void NoteCallEnded(LinkExposureSnapshot exposure)
        {
            if (exposure?.Peer is not { } peer) return;
            var now = Clock();
            lock (_punchNoncesLock)
            {
                foreach (string old in _callsEnded.Where(call => now - call.Value.At > CallsEndedKept).Select(call => call.Key).ToArray())
                    _callsEnded.Remove(old);
                var at = exposure.WentSilent ? now - System.Diagnostics.Stopwatch.GetElapsedTime(peer.At) : now;
                string pair = PairOf(peer.Fingerprint);
                // A silent call ends long before it is noticed, and another one of
                // the two can have had its answer since.
                if (exposure.WentSilent && _callsEnded.TryGetValue(pair, out var later) && at < later.At) return;
                _callsEnded[pair] = (at, peer.Ahead, exposure.WentSilent);
            }
        }

        /// <summary>How a call ended that brought no link.</summary>
        private static CallEnd EndOf(LinkExposureSnapshot exposure)
            => exposure?.Peer == null ? CallEnd.NotReached : exposure.WentSilent ? CallEnd.WentSilent : CallEnd.Answered;

        /// <summary>Says why a call brought no link. One that gave way to another
        /// call with the same PC says nothing: the question of that one is open, or
        /// its link is up.</summary>
        private void SayWhyItFailed(LinkExposureSnapshot exposure, string why)
        {
            if (exposure?.Peer is { } peer)
            {
                string fingerprint = Convert.ToHexString(peer.Fingerprint);
                if (_admissions.HasPending(fingerprint)) return;
                lock (_lock)
                    if (_connections.Any(link => link.EstablishedTicks >= peer.At
                        && string.Equals(link.PeerFingerprintHex, fingerprint, StringComparison.OrdinalIgnoreCase))) return;
            }
            StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.ConnectFailed, message: why));
        }

        /// <summary>Takes a call's channel off the socket, at once or when it has
        /// confirmed long enough what the other PC sends again.</summary>
        private static void LetGo(IDisposable registration, LinkExposureSnapshot exposure)
        {
            if (exposure is not { StaysFor.Ticks: > 0 }) registration?.Dispose();
            else _ = Task.Delay(exposure.StaysFor).ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        }

        /// <summary>The paired peers whose internet reconnect dial this host
        /// answers unprompted: each one's capability punch nonce
        /// (<see cref="Dht.PresenceRecord.PunchNonce"/>), the nonce a paired
        /// peer's maintenance pass punches with, mapped to that peer's
        /// fingerprint. <see cref="Dht.RemoteLinkInternetService"/> hands its
        /// whole peer list over at the start of every maintenance pass, so a
        /// peer unpaired since the last pass is dropped. A peer with no stored
        /// capability or a malformed key is skipped. The code lane needs no
        /// entry here.</summary>
        public void SetKnownPunchPeers(IEnumerable<(byte[] PeerPublicKey, byte[] Capability)> peers)
        {
            var known = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (peers != null)
                foreach (var (key, cap) in peers)
                {
                    if (key is not { Length: PeerCrypto.KeySize } || cap is not { Length: > 0 }) continue;
                    known[Convert.ToHexString(Dht.PresenceRecord.PunchNonce(cap))] = PeerCrypto.Fingerprint(key);
                }
            _knownPunchPeers = known;
        }
        // Replaced whole, never edited in place, so a probe read on the socket
        // thread sees either the last pass's set or this one's.
        private volatile IReadOnlyDictionary<string, byte[]> _knownPunchPeers = new Dictionary<string, byte[]>();

        /// <summary>The handshake role to answer an unsolicited punch probe in,
        /// or null when the probe is none of ours. A probe carrying the nonce two
        /// peers derive from each other's codes takes the code lane's role. A
        /// probe carrying a paired peer's capability nonce must also carry that
        /// peer's fingerprint prefix, which turns away this host's own probe
        /// coming back through a hairpinning router, and takes the role the
        /// peer's maintenance pass expects: the lower full fingerprint leads
        /// (<see cref="Dht.RemoteLinkInternetService.LeadsHandshake"/>).</summary>
        internal bool? AutoRespondRole(byte[] senderPrefix, byte[] nonce)
        {
            var self = _identity?.Fingerprint;
            if (self == null || senderPrefix == null || nonce == null) return null;
            var expected = LinkCode.TwoWayPunchNonce(self, senderPrefix);
            if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, nonce))
                return LinkCode.IsHandshakeInitiator(self, senderPrefix);
            if (_knownPunchPeers.TryGetValue(Convert.ToHexString(nonce), out var peerFp)
                && senderPrefix.Length == HolePuncher.PrefixLen
                && senderPrefix.AsSpan().SequenceEqual(peerFp.AsSpan(0, HolePuncher.PrefixLen)))
                return Dht.RemoteLinkInternetService.LeadsHandshake(self, peerFp);
            return null;
        }

        /// <summary>
        /// Answers an unsolicited punch probe (#294). The probe carries the
        /// DIALER's fingerprint prefix, so we can derive the very nonce the two
        /// of us would share and verify it. A paired peer's internet reconnect
        /// carries its capability nonce instead, which a maintenance pass has
        /// listed (<see cref="AutoRespondRole"/>). On a match we start a responder
        /// punch/handshake aimed at the probe's SOURCE endpoint, which is
        /// authoritative (better than any advertised candidate). This is what
        /// makes the flow one-sided: the host just leaves Remote Link running.
        /// A probe whose nonce one of this PC's own sessions runs with is left
        /// to that session, so one PC never runs two sessions on one channel
        /// because of its own dial.
        /// </summary>
        private void TryAutoRespondToPunch(IPEndPoint from, byte[] dg)
        {
            try
            {
                if (!HolePuncher.TryParseProbe(dg, out _, out var senderPrefix, out var nonce)) return;

                // Either the nonce two peers derive from each other's codes, or
                // a paired peer's capability nonce (the DHT lane).
                if (AutoRespondRole(senderPrefix, nonce) is not bool asInitiator) return;

                // A probe proves nothing about its sender, so one of an unknown PC
                // begins a session only while fewer run than callers over TCP
                // have places. One with a paired PC's prefix always gets its own.
                if (_autoResponding.Count >= MaxPendingHandshakes)
                {
                    string sender = Convert.ToHexString(senderPrefix);
                    if (!_trust.Peers.Any(p => p.FingerprintHex.StartsWith(sender, StringComparison.OrdinalIgnoreCase))) return;
                }

                string key = Convert.ToHexString(nonce);
                TaskCompletionSource<CallEnd> answered;
                lock (_punchNoncesLock)
                {
                    // A session already runs with the nonce and hears this probe
                    // through its punch sink.
                    if (_calls.ContainsKey(key)) return;
                    if (!_autoResponding.TryAdd(key, 0)) return; // one session per nonce
                    answered = new TaskCompletionSource<CallEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _calls[key] = answered.Task;
                }

                SdlDiagLog.WriteLine($"PUNCH auto-respond: dial from {from}, role={(asInitiator ? "init" : "resp")}");
                _ = Task.Run(async () =>
                {
                    CallEnd? end = null;
                    try
                    {
                        var expose = PrepareExposure(ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                        end = await PunchConnectAsync(asInitiator, new[] { from }, nonce, expose,
                            TimeSpan.FromSeconds(20), _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { }
                    finally
                    {
                        _autoResponding.TryRemove(key, out _);
                        EndCall(key, answered, end);
                    }
                });
            }
            catch { }
        }

        /// <summary>Every local IPv4 this machine holds, so the punch can
        /// recognize its own endpoints (self-connect guard).</summary>
        private static IEnumerable<IPAddress> LocalAddresses()
        {
            List<IPAddress> list = new();
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            list.Add(ua.Address);
                }
            }
            catch { }
            return list;
        }

        /// <summary>One punch session. The caller has entered it in
        /// <see cref="_calls"/>. Null when the peer called anew meanwhile.</summary>
        private async Task<CallEnd?> PunchConnectAsync(
            bool isInitiator, IReadOnlyList<IPEndPoint> candidates, byte[] sharedNonce,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, TimeSpan punchTimeout, CancellationToken ct)
        {
            var sock = _udp;
            if (sock == null || sharedNonce == null || sharedNonce.Length != 16) return CallEnd.NotReached;

            var punchAdapter = new UdpPunchAdapter(sock);
            IPEndPoint peerEp = null;
            var controlAdapter = new UdpControlAdapter(sock, () => peerEp);
            uint channelId = UdpControlChannel.ChannelIdFromNonce(sharedNonce);
            LinkExposureSnapshot expose = null;
            var calledAnew = new CancellationTokenSource();
            int probesOfANewCall = 0;

            int probesIn = 0;
            int punchKey = Interlocked.Increment(ref _punchSinkCounter);
            _punchSinks[punchKey] = (from, dg) =>
            {
                // A PC stops probing before it exchanges keys. One that probes a
                // second later calls anew: its PadForge closed or crashed with the
                // question open, and this session waits for nobody. An answer here
                // would settle its punch on a session that cannot take its keys, so
                // it gets none before this one has made way.
                if (Volatile.Read(ref expose)?.Peer is { } reached)
                {
                    if (dg[0] == HolePuncher.TagPing && HolePuncher.TryParseProbe(dg, out _, out _, out var called)
                        && called.AsSpan().SequenceEqual(sharedNonce) && from.Address.Equals(peerEp?.Address)
                        && System.Diagnostics.Stopwatch.GetElapsedTime(reached.At) >= TimeSpan.FromSeconds(1)
                        && Interlocked.Increment(ref probesOfANewCall) == 2)
                        _ = calledAnew.CancelAsync();
                    return;
                }
                // Learn the peer endpoint from the first punch datagram so the
                // control adapter knows where to send once the handshake starts.
                if (peerEp == null) { peerEp = from; SdlDiagLog.WriteLine($"PUNCH {(isInitiator ? "init" : "resp")}: first probe from {from}"); }
                System.Threading.Interlocked.Increment(ref probesIn);
                punchAdapter.OnDatagram?.Invoke(from, dg);
            };
            var controlRegistration = _controlSinks.Register(channelId, dg => controlAdapter.OnDatagram?.Invoke(dg));
            string candStr = candidates == null ? "(none)" : string.Join(",", candidates.Select(c => c.ToString()));
            SdlDiagLog.WriteLine($"PUNCH {(isInitiator ? "init" : "resp")}: start chan={channelId:X8} candidates=[{candStr}]");
            try
            {
                using var timeout = new CancellationTokenSource(punchTimeout + TimeSpan.FromSeconds(HandshakeTimeoutSeconds + 5));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts?.Token ?? CancellationToken.None, timeout.Token, calledAnew.Token);
                Volatile.Write(ref expose, PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>()));

                // Our own endpoints, so the punch can never target or accept
                // itself. Two machines behind ONE router share a public IP, so
                // the peer's "public" candidate can be our own mapping; a
                // hairpinning router would then deliver our probe back to us
                // carrying the shared nonce and the punch would settle on self.
                var self = new List<IPEndPoint>();
                if (PublicEndpoint != null) self.Add(PublicEndpoint);
                foreach (var lan in LocalAddresses()) self.Add(new IPEndPoint(lan, _port));

                // Both sides spray the peer's candidates AND listen; the role
                // only chooses who leads the handshake once the path is open.
                var punched = await PunchedConnection.ConnectTwoWayAsync(
                    punchAdapter, controlAdapter, sharedNonce, candidates, isInitiator,
                    _identity, _trust, expose, _caps, _approve, _nowUtc(), punchTimeout, linked.Token,
                    selfEndpoints: self).ConfigureAwait(false);

                if (punched?.Connection == null)
                {
                    SdlDiagLog.WriteLine($"PUNCH {(isInitiator ? "init" : "resp")}: FAILED, {probesIn} inbound probes seen (0 = peer's NAT dropped our probes or peer not armed)");
                    return CallEnd.NotReached;
                }
                SdlDiagLog.WriteLine($"PUNCH {(isInitiator ? "init" : "resp")}: connected via {punched.PeerEndpoint}");
                return Register(punched.Connection, client: null, peerUdpEndpoint: punched.PeerEndpoint, exposeLocal: expose)
                    ? CallEnd.Linked : CallEnd.Answered;
            }
            catch (Exception ex)
            {
                SdlDiagLog.WriteLine($"PUNCH {(isInitiator ? "init" : "resp")}: exception {ex.GetType().Name} {ex.Message}");
                if (calledAnew.IsCancellationRequested) return null;
                SayWhyItFailed(expose, ex.Message);
                return EndOf(expose);
            }
            finally
            {
                _punchSinks.TryRemove(punchKey, out _);
                LetGo(controlRegistration, expose);
                if (!calledAnew.IsCancellationRequested) NoteCallEnded(expose);
            }
        }

        /// <summary>Our OUTGOING relay identity, published in the rendezvous
        /// record so a host can reach us when no punch lands. Null until
        /// <see cref="EnsureDialRelayAsync"/> succeeds.</summary>
        public byte[] RelayPublicKey => _relayDial?.PublicKey;
        /// <summary>The relay host our outgoing client is connected to.</summary>
        public string RelayHostName => _relayDial?.RelayHost;

        /// <summary>Ensures the LISTENING relay connection: authenticated as
        /// the identity derived from this host's own connection code, so
        /// callers who know the code can address us with no lookup. Independent
        /// of the outgoing client, so dialling a peer never tears this down.</summary>
        public async Task<string> EnsureListenRelayAsync(string relayHost, byte[] identitySeed, CancellationToken ct)
        {
            if (identitySeed is not { Length: 32 }) return null;
            await _relayListenGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string key = Convert.ToHexString(PeerCrypto.DeriveEd25519PublicKey(identitySeed));
                if (_relayListen.TryGetValue(key, out var live))
                {
                    if (live.IsConnected && (relayHost == null || string.Equals(live.RelayHost, relayHost, StringComparison.OrdinalIgnoreCase)))
                        return live.RelayHost;
                    EndListenRelay(live);
                }
                var client = new IrohRelayClient(identitySeed);
                client.DatagramReceived += OnRelayDatagram;
                var host = await client.ConnectAsync(relayHost, ct).ConfigureAwait(false);
                if (host == null) { client.Dispose(); return null; }
                _relayListen[key] = client;
                SdlDiagLog.WriteLine($"RELAY listen-connected: {host} as {key.Substring(0, 16)}");
                return host;
            }
            catch { return null; }
            finally { _relayListenGate.Release(); }
        }

        /// <summary>Ends the listening client of one code, with the sessions on it.</summary>
        private void EndListenRelay(IrohRelayClient client)
        {
            if (!_relayListen.TryRemove(KeyValuePair.Create(Convert.ToHexString(client.PublicKey), client))) return;
            DropConnectionsOnRelay(client);
            try { client.Dispose(); } catch { }
        }

        /// <summary>Whether the session of a linked PC runs over the listening
        /// client of the code with this relay key.</summary>
        public bool ListenRelayInUse(byte[] relayKey)
        {
            if (relayKey == null || !_relayListen.TryGetValue(Convert.ToHexString(relayKey), out var client)) return false;
            lock (_lock) return _connections.Any(c => ReferenceEquals(c.RelayClient, client));
        }

        /// <summary>Ensures the OUTGOING relay connection (ephemeral identity),
        /// used to dial a peer. Independent of the listening client, so an
        /// incoming call is never disturbed by an outgoing one.</summary>
        public async Task<string> EnsureDialRelayAsync(string relayHost, CancellationToken ct)
        {
            await _relayDialGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var live = _relayDial;
                if (live is { IsConnected: true }
                    && (relayHost == null || string.Equals(live.RelayHost, relayHost, StringComparison.OrdinalIgnoreCase)))
                    return live.RelayHost;
                DropConnectionsOnRelay(live);
                try { live?.Dispose(); } catch { }
                _relayDial = null;
                var client = new IrohRelayClient();
                client.DatagramReceived += OnRelayDatagram;
                var host = await client.ConnectAsync(relayHost, ct).ConfigureAwait(false);
                if (host == null) { client.Dispose(); return null; }
                _relayDial = client;
                SdlDiagLog.WriteLine($"RELAY dial-connected: {host} as {Convert.ToHexString(client.PublicKey).Substring(0, 16)}");
                return host;
            }
            catch { return null; }
            finally { _relayDialGate.Release(); }
        }

        /// <summary>
        /// HOST half of the code-derived relay lane (#294). Connects to the
        /// relay AS the identity the host's own connection code addresses and
        /// waits there for a caller. No lookup is involved: the caller derives
        /// the same key from the code it dialed, so it can reach this host
        /// directly. This replaces carrying the caller's relay key over the
        /// DHT, which required the two machines' DHT views to converge and so
        /// failed across different ISPs.
        ///
        /// Runs until canceled, handling one caller at a time. Each accepted
        /// call runs the UNMODIFIED handshake, exactly like every other lane.
        /// The cancel ends the code's relay connection. Two codes can be
        /// listened on at a time.
        /// </summary>
        public async Task ListenOnCodeRelayAsync(Dht.CodeRendezvous.RelayRendezvous rdv, CancellationToken ct)
        {
            if (rdv == null) return;
            var host = await EnsureListenRelayAsync(rdv.Host, rdv.PrivateKey, ct).ConfigureAwait(false);
            if (host == null || !_relayListen.TryGetValue(Convert.ToHexString(rdv.PublicKey), out var relay)) return;
            SdlDiagLog.WriteLine($"RELAY listen: on {host} as {Convert.ToHexString(rdv.PublicKey)} chan={rdv.Channel:X8}");

            // Return when the relay socket drops. The wait below is on a HELLO
            // that only the relay can deliver, so a dropped connection left
            // this loop parked forever and the host unreachable for the rest of
            // the session: the caller's own reconnect wrapper only re-arms when
            // this method RETURNS, and nothing else could make it.
            var dropped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action onDropped = () => dropped.TrySetResult(true);
            relay.Disconnected += onDropped;
            try
            {
            while (!ct.IsCancellationRequested)
            {
                if (!relay.IsConnected) break;
                // Wait for a caller's HELLO addressed to our code identity.
                var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                string waitKey = "code:" + rdv.Channel.ToString("X8");
                var helloRegistration = _relayHelloWaiters.Register(waitKey, (k, _) => tcs.TrySetResult(k));
                byte[] callerKey;
                try
                {
                    var winner = await Task.WhenAny(tcs.Task, dropped.Task).WaitAsync(ct).ConfigureAwait(false);
                    if (winner != tcs.Task) break;
                    callerKey = tcs.Task.Result;
                }
                catch (OperationCanceledException) { break; }
                finally { helloRegistration.Dispose(); }

                // Handle the call on its own task and go straight back to
                // waiting. Awaiting it here meant one pending call held the
                // whole listener: a first-contact pairing prompt waits on a
                // human, and until they answered the host could accept nobody
                // else (observed live, 2026-08-11).
                string callerHex = Convert.ToHexString(callerKey);
                if (!_relayInFlight.TryAdd(callerHex, 0)) continue; // retransmitted HELLO
                SdlDiagLog.WriteLine($"RELAY listen: caller {callerHex.Substring(0, 16)}");
                // No token on Task.Run: a canceled token makes it never run
                // the body, so the finally never removes the in-flight key and
                // that caller could never be accepted again. The body honors
                // the token itself.
                _ = Task.Run(async () =>
                {
                    try { await AcceptCodeRelayCallAsync(rdv, relay, callerKey, ct).ConfigureAwait(false); }
                    catch (Exception ex) { SdlDiagLog.WriteLine($"RELAY listen: call failed {ex.GetType().Name} {ex.Message}"); }
                    finally { _relayInFlight.TryRemove(callerHex, out _); }
                });
            }
            }
            finally
            {
                relay.Disconnected -= onDropped;
                if (ct.IsCancellationRequested) EndListenRelay(relay);
            }
        }

        private async Task AcceptCodeRelayCallAsync(
            Dht.CodeRendezvous.RelayRendezvous rdv, IrohRelayClient relay, byte[] callerKey, CancellationToken ct)
        {
            // The host answers the HELLO so the caller knows it is present,
            // then both run the handshake on the code-derived channel. Roles
            // come from the two relay keys, which both sides know by now.
            var ack = new byte[1 + 4];
            ack[0] = TagRelayHelloAck;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ack.AsSpan(1), rdv.Channel);
            for (int i = 0; i < 3; i++)
                await relay.SendAsync(callerKey, ack, ct).ConfigureAwait(false);

            bool asInitiator = CompareKeys(rdv.PublicKey, callerKey) < 0;
            var adapter = new RelayControlAdapter(relay, callerKey);
            string callerHex = Convert.ToHexString(callerKey);
            var listenRegistration = _relayListenSinks.Register(callerHex, dg => adapter.OnDatagram?.Invoke(dg));
            LinkExposureSnapshot expose = null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // Generous: first contact shows a pairing prompt and waits on a
                // person. The accept loop is no longer blocked meanwhile, so a
                // long wait here costs nothing.
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                expose = PrepareExposure(ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                var result = await PunchedConnection.ConnectRelayOnChannelAsync(
                    adapter, rdv.Channel, asInitiator,
                    _identity, _trust, expose, _caps, _approve, _nowUtc(), timeout.Token).ConfigureAwait(false);
                if (result == null) throw new LinkConnectionException("Nobody answered in time.");
                SdlDiagLog.WriteLine("RELAY listen: handshake complete");
                Register(result, client: null, peerUdpEndpoint: null, exposeLocal: expose,
                    relayPeerKey: callerKey, relayClient: relay);
            }
            catch (Exception ex) when (expose?.Peer != null)
            {
                SdlDiagLog.WriteLine($"RELAY listen: call failed {ex.GetType().Name} {ex.Message}");
                // This PC can have called the other one at the same time and taken
                // this call for its answer. The line waits for the end then.
                if (IsRunning && !ct.IsCancellationRequested) SayWhyItFailed(expose, ex.Message);
            }
            finally
            {
                LetGo(listenRegistration, expose);
                NoteCallEnded(expose);
            }
        }

        /// <summary>
        /// CALLER half of the code-derived relay lane (#294): connect to the
        /// relay the code names, HELLO the host's code-derived key until it
        /// acknowledges, then run the UNMODIFIED handshake on the code's
        /// channel. No lookup, so this works wherever the relay is reachable.
        /// The timeout is for reaching the host.
        /// </summary>
        public async Task<bool> ConnectByCodeRelayAsync(
            Dht.CodeRendezvous.RelayRendezvous rdv, IReadOnlyList<RemotePeerDeviceInfo> exposeLocal,
            TimeSpan? timeout = null, CancellationToken ct = default)
            => await CallByCodeRelayAsync(rdv, exposeLocal, timeout, ct).ConfigureAwait(false) == CallEnd.Linked;

        /// <summary><see cref="ConnectByCodeRelayAsync"/> with how the call ended.
        /// One that the host answered and that brought no link says why through
        /// <see cref="StatusChanged"/>. A code's channel is the same for every call,
        /// so a second one waits as in <see cref="CallByPunchAsync"/>.</summary>
        /// <param name="sharedNonce">The nonce of the two PCs, as in
        /// <see cref="CallByPunchAsync"/>. With it a call of the two that is open on
        /// another way answers this one too.</param>
        public Task<CallEnd> CallByCodeRelayAsync(
            Dht.CodeRendezvous.RelayRendezvous rdv, IReadOnlyList<RemotePeerDeviceInfo> exposeLocal,
            TimeSpan? timeout = null, CancellationToken ct = default, byte[] sharedNonce = null)
        {
            if (rdv == null) return Task.FromResult(CallEnd.NotReached);
            string pair = sharedNonce == null ? null : Convert.ToHexString(sharedNonce);
            return OneCallAsync(Convert.ToHexString(rdv.PublicKey), pair, null, () => CodeRelayConnectAsync(rdv, exposeLocal, pair, timeout, ct), ct);
        }

        private async Task<CallEnd?> CodeRelayConnectAsync(
            Dht.CodeRendezvous.RelayRendezvous rdv, IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, string pair,
            TimeSpan? timeout, CancellationToken ct)
        {
            var began = Clock();
            // The caller keeps its own ephemeral identity (only the host needs
            // the derived one), so two callers never collide on the relay.
            var host = await EnsureDialRelayAsync(rdv.Host, ct).ConfigureAwait(false);
            var relay = _relayDial;
            if (host == null || relay == null) return CallEnd.NotReached;

            var life = _cts?.Token ?? CancellationToken.None;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, life);
            linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(45));
            SdlDiagLog.WriteLine($"RELAY dial: {host} host-key={Convert.ToHexString(rdv.PublicKey).Substring(0, 16)} chan={rdv.Channel:X8}");

            // HELLO until the host acknowledges, so a host that armed a moment
            // later still gets the call.
            var hello = new byte[1 + 4];
            hello[0] = TagRelayHello;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hello.AsSpan(1), rdv.Channel);
            var ackTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ackRegistration = _relayAckWaiters.Register(rdv.Channel, () => ackTcs.TrySetResult(true));
            LinkExposureSnapshot expose = null;
            try
            {
                using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                var hct = helloCts.Token;
                _ = Task.Run(async () =>
                {
                    while (!hct.IsCancellationRequested)
                    {
                        await relay.SendAsync(rdv.PublicKey, hello, hct).ConfigureAwait(false);
                        try { await Task.Delay(700, hct).ConfigureAwait(false); } catch { break; }
                    }
                });
                try { await ackTcs.Task.WaitAsync(linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { SdlDiagLog.WriteLine("RELAY dial: host never answered"); return CallEnd.NotReached; }
                finally { helloCts.Cancel(); }
                // The host can have called this PC in the meantime.
                if (await HasAnswerAsync(pair, began).ConfigureAwait(false)) return CallEnd.Answered;
                SdlDiagLog.WriteLine("RELAY dial: host answered, handshaking");
                // First contact waits for a person on each side from here on, and
                // the host gives them as long.
                linked.CancelAfter(TimeSpan.FromSeconds(HandshakeTimeoutSeconds));

                bool asInitiator = CompareKeys(relay.PublicKey, rdv.PublicKey) < 0;
                var adapter = new RelayControlAdapter(relay, rdv.PublicKey);
                string hostHex = Convert.ToHexString(rdv.PublicKey);
                var controlRegistration = _relayControlSinks.Register(rdv.Channel, (src, dg) =>
                {
                    if (Convert.ToHexString(src) == hostHex) adapter.OnDatagram?.Invoke(dg);
                });
                try
                {
                    expose = PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                    var result = await PunchedConnection.ConnectRelayOnChannelAsync(
                        adapter, rdv.Channel, asInitiator,
                        _identity, _trust, expose, _caps, _approve, _nowUtc(), linked.Token).ConfigureAwait(false);
                    if (result == null) throw new LinkConnectionException("Nobody answered in time.");
                    SdlDiagLog.WriteLine("RELAY dial: handshake complete");
                    return Register(result, client: null, peerUdpEndpoint: null, exposeLocal: expose,
                        relayPeerKey: rdv.PublicKey, relayClient: relay) ? CallEnd.Linked : CallEnd.Answered;
                }
                finally
                {
                    LetGo(controlRegistration, expose);
                    NoteCallEnded(expose);
                }
            }
            catch (Exception ex)
            {
                SdlDiagLog.WriteLine($"RELAY dial: exception {ex.GetType().Name} {ex.Message}");
                // Whoever canceled the call or turned Remote Link off knows why it ended.
                if (expose?.Peer != null && !ct.IsCancellationRequested && !life.IsCancellationRequested) SayWhyItFailed(expose, ex.Message);
                return EndOf(expose);
            }
            finally { ackRegistration.Dispose(); }
        }

        /// <summary>Deterministic ordering of two relay keys, so the two sides
        /// pick complementary handshake roles with no negotiation.</summary>
        private static int CompareKeys(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return a.Length.CompareTo(b.Length);
        }

        /// <summary>Ensures the STABLE identity relay connection: authenticated
        /// as the identity derived from this machine's own long-term public
        /// key. Separate from the code listener, which moves whenever the code
        /// is re-minted, and from the dial client.</summary>
        public async Task<string> EnsureIdentityRelayAsync(string relayHost, byte[] identitySeed, CancellationToken ct)
        {
            if (identitySeed is not { Length: 32 }) return null;
            await _relayIdentityGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var wantKey = PeerCrypto.DeriveEd25519PublicKey(identitySeed);
                var live = _relayIdentity;
                if (live is { IsConnected: true } && live.PublicKey.AsSpan().SequenceEqual(wantKey))
                    return live.RelayHost;
                DropConnectionsOnRelay(live);
                try { live?.Dispose(); } catch { }
                _relayIdentity = null;
                var client = new IrohRelayClient(identitySeed);
                client.DatagramReceived += OnRelayDatagram;
                var host = await client.ConnectAsync(relayHost, ct).ConfigureAwait(false);
                if (host == null) { client.Dispose(); return null; }
                _relayIdentity = client;
                SdlDiagLog.WriteLine($"RELAY identity-connected: {host} as {Convert.ToHexString(client.PublicKey).Substring(0, 16)}");
                return host;
            }
            catch { return null; }
            finally { _relayIdentityGate.Release(); }
        }

        /// <summary>
        /// Listens on this machine's STABLE identity relay so a PAIRED peer can
        /// reconnect after either side restarts. Unlike the code listener this
        /// address never changes, and unlike the DHT presence lane it needs no
        /// lookup and no punch, so it works across ISPs and behind CGNAT.
        /// Serves every paired peer at once: each pair talks on the channel
        /// their shared capability derives.
        /// </summary>
        public async Task ListenOnIdentityRelayAsync(Dht.CodeRendezvous.RelayRendezvous rdv, CancellationToken ct)
        {
            if (rdv == null) return;
            var host = await EnsureIdentityRelayAsync(rdv.Host, rdv.PrivateKey, ct).ConfigureAwait(false);
            var relay = _relayIdentity;
            if (host == null || relay == null) return;
            SdlDiagLog.WriteLine($"RELAY identity listen: on {host} as {Convert.ToHexString(rdv.PublicKey)}");

            // Same drop contract as the code listener: return so the caller's
            // wrapper re-arms, instead of waiting forever on a HELLO that a
            // dead relay can never deliver. This lane is the RECONNECT address,
            // so wedging it costs a paired peer its way back in.
            var dropped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action onDropped = () => dropped.TrySetResult(true);
            relay.Disconnected += onDropped;
            try
            {
            while (!ct.IsCancellationRequested)
            {
                if (!relay.IsConnected) break;
                var tcs = new TaskCompletionSource<(byte[] key, uint chan)>(TaskCreationOptions.RunContinuationsAsynchronously);
                var helloRegistration = _relayHelloWaiters.Register("identity", (k, c) => tcs.TrySetResult((k, c)));
                (byte[] key, uint chan) call;
                try
                {
                    var winner = await Task.WhenAny(tcs.Task, dropped.Task).WaitAsync(ct).ConfigureAwait(false);
                    if (winner != tcs.Task) break;
                    call = tcs.Task.Result;
                }
                catch (OperationCanceledException) { break; }
                finally { helloRegistration.Dispose(); }

                string callerHex = Convert.ToHexString(call.key);
                if (!TakesIdentityCall(call.chan) || !_relayInFlight.TryAdd(callerHex, 0)) continue;
                SdlDiagLog.WriteLine($"RELAY identity listen: caller {callerHex.Substring(0, 16)} chan={call.chan:X8}");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await AcceptRelayCallAsync(relay, rdv.PublicKey, call.key, call.chan, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) { SdlDiagLog.WriteLine($"RELAY identity listen: call failed {ex.GetType().Name} {ex.Message}"); }
                    finally { _relayInFlight.TryRemove(callerHex, out _); }
                });
            }
            }
            finally { relay.Disconnected -= onDropped; }
        }

        /// <summary>Dials a PAIRED peer at its stable identity relay, on the
        /// channel their shared capability derives. This is the reconnect path
        /// that needs neither a DHT lookup nor a successful punch. The address
        /// follows from the peer's public key, which is no secret, so the peer
        /// has to prove that key there, as in <see cref="ReconnectAsync"/>.</summary>
        public async Task<bool> ConnectByIdentityRelayAsync(
            byte[] peerIdentityPublicKey, byte[] capability,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            var rdv = Dht.CodeRendezvous.DeriveIdentityRelay(peerIdentityPublicKey);
            if (rdv == null || capability == null) return false;
            uint chan = Dht.CodeRendezvous.ChannelForCapability(capability);

            var host = await EnsureDialRelayAsync(rdv.Host, ct).ConfigureAwait(false);
            var relay = _relayDial;
            if (host == null || relay == null) return false;

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts?.Token ?? CancellationToken.None);
            linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
            SdlDiagLog.WriteLine($"RELAY identity dial: {host} peer={Convert.ToHexString(rdv.PublicKey).Substring(0, 16)} chan={chan:X8}");

            var hello = new byte[1 + 4];
            hello[0] = TagRelayHello;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hello.AsSpan(1), chan);
            var ackTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ackRegistration = _relayAckWaiters.Register(chan, () => ackTcs.TrySetResult(true));
            try
            {
                using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                var hct = helloCts.Token;
                _ = Task.Run(async () =>
                {
                    while (!hct.IsCancellationRequested)
                    {
                        await relay.SendAsync(rdv.PublicKey, hello, hct).ConfigureAwait(false);
                        try { await Task.Delay(700, hct).ConfigureAwait(false); } catch { break; }
                    }
                });
                try { await ackTcs.Task.WaitAsync(linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { SdlDiagLog.WriteLine("RELAY identity dial: peer not listening"); return false; }
                finally { helloCts.Cancel(); }

                bool asInitiator = CompareKeys(relay.PublicKey, rdv.PublicKey) < 0;
                var adapter = new RelayControlAdapter(relay, rdv.PublicKey);
                string peerHex = Convert.ToHexString(rdv.PublicKey);
                var controlRegistration = _relayControlSinks.Register(chan, (src, dg) =>
                {
                    if (Convert.ToHexString(src) == peerHex) adapter.OnDatagram?.Invoke(dg);
                });
                LinkExposureSnapshot expose = null;
                try
                {
                    expose = PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                    // A re-key brings a condition of its own.
                    expose.Reconnect ??= new LinkReconnectAuthorization(peerIdentityPublicKey, () => _trust.IsTrusted(peerIdentityPublicKey));
                    var result = await PunchedConnection.ConnectRelayOnChannelAsync(
                        adapter, chan, asInitiator,
                        _identity, _trust, expose, _caps, _approve, _nowUtc(), linked.Token).ConfigureAwait(false);
                    if (result == null) { SdlDiagLog.WriteLine("RELAY identity dial: handshake did not complete"); return false; }
                    SdlDiagLog.WriteLine("RELAY identity dial: reconnected");
                    return Register(result, client: null, peerUdpEndpoint: null, exposeLocal: expose,
                        relayPeerKey: rdv.PublicKey, relayClient: relay);
                }
                finally { LetGo(controlRegistration, expose); }
            }
            catch (Exception ex)
            {
                SdlDiagLog.WriteLine($"RELAY identity dial: exception {ex.GetType().Name} {ex.Message}");
                return false;
            }
            finally { ackRegistration.Dispose(); }
        }

        /// <summary>Whether a call at the identity relay is answered. Its
        /// address follows from this PC's public key, so a PC that is not paired
        /// can call it as well, and as many calls run at once as callers over
        /// TCP have places. A call on the channel of a capability that a paired
        /// PC shares with this one is answered beside them.</summary>
        internal bool TakesIdentityCall(uint channel)
            => _relayInFlight.Count < MaxPendingHandshakes || _trust.Peers.Any(p => p.RendezvousCapability is { } capability
                && Dht.CodeRendezvous.ChannelForCapability(capability) == channel);

        /// <summary>Accept half of the identity relay. Paired PCs come back
        /// there and nobody pairs there, so a PC that is not paired is refused
        /// without a question.</summary>
        private async Task AcceptRelayCallAsync(
            IrohRelayClient relay, byte[] myKey, byte[] callerKey, uint chan, CancellationToken ct)
        {
            if (relay == null) return;
            var ack = new byte[1 + 4];
            ack[0] = TagRelayHelloAck;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ack.AsSpan(1), chan);
            for (int i = 0; i < 3; i++)
                await relay.SendAsync(callerKey, ack, ct).ConfigureAwait(false);

            bool asInitiator = CompareKeys(myKey, callerKey) < 0;
            var adapter = new RelayControlAdapter(relay, callerKey);
            string callerHex = Convert.ToHexString(callerKey);
            var listenRegistration = _relayListenSinks.Register(callerHex, dg => adapter.OnDatagram?.Invoke(dg));
            LinkExposureSnapshot expose = null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // Nobody is asked here, and no caller waits longer. The same
                // PC's next call is answered once this one has ended.
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                expose = PrepareExposure(ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                var result = await PunchedConnection.ConnectRelayOnChannelAsync(
                    adapter, chan, asInitiator,
                    _identity, _trust, expose, _caps, _ => false, _nowUtc(), timeout.Token).ConfigureAwait(false);
                if (result == null) { SdlDiagLog.WriteLine("RELAY accept: handshake did not complete"); return; }
                SdlDiagLog.WriteLine("RELAY accept: handshake complete");
                Register(result, client: null, peerUdpEndpoint: null, exposeLocal: expose,
                    relayPeerKey: callerKey, relayClient: relay);
            }
            finally
            {
                // A caller that is refused here has no question open, so its list is
                // on its way already.
                if (expose?.StaysFor > TimeSpan.FromSeconds(3)) expose.StaysFor = TimeSpan.FromSeconds(3);
                LetGo(listenRegistration, expose);
            }
        }

        /// <summary>Relay-lane connect (#294): the UNMODIFIED authenticated
        /// handshake over an iroh relay, for when no direct path can be
        /// punched. The side that read the caller's relay key from the
        /// rendezvous record passes it and announces itself with HELLOs; the
        /// other side passes null and learns the key from the first HELLO's
        /// source. Everything downstream (device lists, sealed data plane,
        /// trust) is identical to the punched path.</summary>
        public async Task<bool> ConnectByRelayAsync(
            string relayHost, byte[] peerRelayKey, byte[] sharedNonce, bool handshakeAsInitiator,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            if (sharedNonce is not { Length: 16 }) return false;
            var host = await EnsureDialRelayAsync(relayHost, ct).ConfigureAwait(false);
            var relay = _relayDial;
            if (host == null || relay == null) return false;

            uint channelId = UdpControlChannel.ChannelIdFromNonce(sharedNonce);
            string nonceHex = Convert.ToHexString(sharedNonce);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts?.Token ?? CancellationToken.None);
            linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(45));
            SdlDiagLog.WriteLine($"RELAY connect: start via {host} role={(handshakeAsInitiator ? "init" : "resp")} peerKey={(peerRelayKey == null ? "(await hello)" : Convert.ToHexString(peerRelayKey).Substring(0, 16))}");

            byte[] peerKey = peerRelayKey;
            System.Threading.CancellationTokenSource helloCts = null;
            IDisposable controlRegistration = null;
            LinkExposureSnapshot expose = null;
            try
            {
                if (peerKey == null)
                {
                    // Wait for the peer's HELLO to learn its relay key.
                    var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var helloRegistration = _relayHelloWaiters.Register(nonceHex, (k, _) => tcs.TrySetResult(k));
                    try { peerKey = await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { SdlDiagLog.WriteLine("RELAY connect: no HELLO within the window"); return false; }
                    finally { helloRegistration.Dispose(); }
                    SdlDiagLog.WriteLine($"RELAY connect: HELLO from {Convert.ToHexString(peerKey).Substring(0, 16)}");
                }
                else
                {
                    // Announce ourselves until the handshake completes: the
                    // waiter side may still be inside its own punch window.
                    helloCts = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                    var hello = new byte[1 + sharedNonce.Length];
                    hello[0] = TagRelayHello;
                    sharedNonce.CopyTo(hello, 1);
                    var hct = helloCts.Token;
                    var helloKey = peerKey;
                    _ = Task.Run(async () =>
                    {
                        while (!hct.IsCancellationRequested)
                        {
                            await relay.SendAsync(helloKey, hello, hct).ConfigureAwait(false);
                            try { await Task.Delay(1000, hct).ConfigureAwait(false); } catch { break; }
                        }
                    });
                }

                var adapter = new RelayControlAdapter(relay, peerKey);
                string peerKeyHex = Convert.ToHexString(peerKey);
                controlRegistration = _relayControlSinks.Register(channelId, (src, dg) =>
                {
                    if (Convert.ToHexString(src) == peerKeyHex) adapter.OnDatagram?.Invoke(dg);
                });

                expose = PrepareExposure(exposeLocal ?? ExposeProvider?.Invoke() ?? Array.Empty<RemotePeerDeviceInfo>());
                var result = await PunchedConnection.ConnectRelayAsync(
                    adapter, sharedNonce, handshakeAsInitiator,
                    _identity, _trust, expose, _caps, _approve, _nowUtc(), linked.Token).ConfigureAwait(false);
                if (result == null)
                {
                    SdlDiagLog.WriteLine("RELAY connect: handshake did not complete");
                    return false;
                }
                SdlDiagLog.WriteLine($"RELAY connect: handshake complete via {host}");
                return Register(result, client: null, peerUdpEndpoint: null, exposeLocal: expose,
                    relayPeerKey: peerKey, relayClient: relay);
            }
            catch (Exception ex)
            {
                SdlDiagLog.WriteLine($"RELAY connect: exception {ex.GetType().Name} {ex.Message}");
                StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.ConnectFailed, message: ex.Message));
                return false;
            }
            finally
            {
                try { helloCts?.Cancel(); } catch { }
                helloCts?.Dispose();
                LetGo(controlRegistration, expose);
            }
        }

        /// <summary>Everything the relay forwards to us: HELLOs (peer key
        /// announcements), control datagrams for an in-flight handshake, and
        /// sealed session datagrams for a registered connection. Mirrors
        /// RouteDatagram's demux for the relay lane.</summary>
        private void OnRelayDatagram(byte[] src, byte[] dg)
        {
            try
            {
                if (dg == null || dg.Length == 0 || src is not { Length: 32 }) return;
                byte tag = dg[0];
                if ((tag & 0xF0) == 0xD0) return; // a stream never comes over a relay
                if (tag == TagRelayHello && dg.Length >= 17)
                {
                    // Nonce-addressed HELLO (the DHT-assisted lane).
                    string key = Convert.ToHexString(dg, 1, 16);
                    if (_relayHelloWaiters.TryGetValue(key, out var waiter)) waiter(src, 0);
                    return;
                }
                if (tag == TagRelayHello && dg.Length >= 5)
                {
                    // Channel-addressed HELLO. Delivered to the waiter for the
                    // channel when one exists (the code lane, one fixed
                    // channel), else to the identity listener's wildcard
                    // waiter, which serves every paired peer on its own
                    // capability-derived channel.
                    uint chan = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dg.AsSpan(1));
                    if (_relayHelloWaiters.TryGetValue("code:" + chan.ToString("X8"), out var w)) { w(src, chan); return; }
                    if (_relayHelloWaiters.TryGetValue("identity", out var iw)) iw(src, chan);
                    return;
                }
                if (tag == TagRelayHelloAck && dg.Length >= 5)
                {
                    uint chan = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dg.AsSpan(1));
                    if (_relayAckWaiters.TryGetValue(chan, out var ack)) ack();
                    return;
                }
                if ((tag == UdpControlChannel.TagData || tag == UdpControlChannel.TagAck) && dg.Length >= 9)
                {
                    // Listen side first: keyed by the caller's own key, so it is
                    // unambiguous even with several callers on the one channel.
                    if (_relayListenSinks.TryGetValue(Convert.ToHexString(src), out var lsink)) { lsink(dg); return; }
                    uint chan = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dg.AsSpan(1));
                    if (_relayControlSinks.TryGetValue(chan, out var sink)) sink(src, dg);
                    return;
                }
                // Sealed session datagram over the relay lane. No endpoint to
                // learn: relayed arrivals never teach a UDP address.
                LinkPeerConnection[] conns;
                lock (_lock) conns = _connections.Concat(_routeReaders).Distinct().ToArray();
                foreach (var c in conns)
                    if (TryDispatchSession(c, dg, from: null)) return;
            }
            catch (Exception ex) { DiagLastError = "relay-recv: " + ex.Message; }
        }

        /// <summary>IDatagramTransport over the relay lane: control datagrams
        /// to one peer key. Inbound is fed by OnRelayDatagram via the
        /// channel-id sink, filtered to the expected source key.</summary>
        private sealed class RelayControlAdapter : IDatagramTransport
        {
            private readonly IrohRelayClient _relay;
            private readonly byte[] _peerKey;
            public RelayControlAdapter(IrohRelayClient relay, byte[] peerKey) { _relay = relay; _peerKey = peerKey; }
            public Action<byte[]> OnDatagram { get; set; }
            public async Task SendAsync(byte[] datagram, CancellationToken ct)
                => await _relay.SendAsync(_peerKey, datagram, ct).ConfigureAwait(false);
        }

        /// <summary>Sends one sealed datagram over whichever transport the
        /// connection rides: the punched/LAN UDP path when the peer's endpoint
        /// is known, else the relay lane. False when neither is usable yet.</summary>
        private bool SendSealed(LinkPeerConnection c, byte[] dg)
        {
            var ep = c.PeerUdpEndpoint;
            var sock = _udp;
            if (ep != null && PadForge.Engine.Common.OutboundNetworkGate.Refuses(ep.Address)) return false;
            if (ep != null && sock != null)
            {
                try { sock.SendTo(dg, ep); return true; }
                catch (ObjectDisposedException) { return false; }
                catch (SocketException) { /* fall through to the relay lane */ }
            }
            var key = c.RelayPeerKey;
            if (key == null) return false;
            // Prefer the client this session was established on, but only while
            // it is actually up. A relay that dropped and was replaced left the
            // session pinned to the dead client, quietly sending every frame
            // into a closed socket, so the pad looked connected and did
            // nothing. Any live client can carry the frame: the peer is
            // addressed by key, not by connection.
            var relay = c.RelayClient;
            if (relay is not { IsConnected: true })
                relay = FirstLiveRelay();
            if (relay == null) return false;
            _ = relay.SendAsync(key, dg, CancellationToken.None);
            return true;
        }

        private IrohRelayClient FirstLiveRelay()
        {
            if (_relayIdentity is { IsConnected: true } own) return own;
            foreach (var pair in _relayListen)
                if (pair.Value.IsConnected) return pair.Value;
            return _relayDial is { IsConnected: true } dial ? dial : null;
        }

        /// <summary>Drops every session riding a relay client that is about to
        /// be disposed. The session's frames would otherwise keep going to a
        /// closed socket with the device still showing online: the peer needs to
        /// see the drop so its own reconnect can run.</summary>
        private void DropConnectionsOnRelay(IrohRelayClient client)
        {
            if (client == null) return;
            LinkPeerConnection[] doomed;
            lock (_lock)
            {
                doomed = _connections.Where(c => ReferenceEquals(c.RelayClient, client)).ToArray();
                foreach (var c in doomed) _connections.Remove(c);
            }
            foreach (var c in doomed)
            {
                SdlDiagLog.WriteLine($"RELAY dropping session on a replaced relay client: {c.PeerFingerprintHex}");
                DropConnection(c);
            }
        }

        /// <summary>Fingerprints of peers with a live session right now (for UI state).</summary>
        public Func<LinkAssignmentContext, Task<LinkAssignmentReply>> AssignmentHandler { get; set; }

        public LinkAssignmentChannel GetAssignmentChannel(string fingerprint)
        {
            lock (_lock)
                return _connections.FirstOrDefault(c => string.Equals(c.PeerFingerprintHex, fingerprint,
                    StringComparison.OrdinalIgnoreCase))?.Assignments;
        }

        public IReadOnlyList<string> ConnectedFingerprints()
        {
            lock (_lock)
                return _connections.Select(c => c.PeerFingerprintHex)
                    .Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The address at which a linked PC is reached now, or null while it is not connected or only a relay carries it.</summary>
        public IPAddress PeerAddress(string fingerprint)
        {
            lock (_lock)
                return _connections.FirstOrDefault(c => string.Equals(c.PeerFingerprintHex, fingerprint, StringComparison.OrdinalIgnoreCase))?.PeerUdpEndpoint?.Address;
        }

        /// <summary>Sever any live session with a peer (called on revocation). Its
        /// devices go offline and its UDP datagrams stop routing (no session opens them).</summary>
        public void RevokePeer(string fingerprintHex)
        {
            LinkPeerConnection[] conns = Array.Empty<LinkPeerConnection>();
            RekeyWork work = null;
            _admissions.Revoke(fingerprintHex, () =>
            {
                lock (_lock)
                {
                    _rekeying.TryRemove(fingerprintHex, out work);
                    conns = _connections.Concat(_routeReaders).Where(c => string.Equals(c.PeerFingerprintHex,
                        fingerprintHex, StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
                    foreach (var c in conns) { _connections.Remove(c); _routeReaders.Remove(c); }
                }
            });
            try { work?.Lifetime.Cancel(); } catch (ObjectDisposedException) { }
            foreach (var c in conns) DropConnection(c);
        }

        public sealed class InputTargets
        {
            internal readonly (LinkConnectionLifetime Connection, IReadOnlyDictionary<byte, LinkSourceBinding> Bindings)[] Items;
            internal InputTargets((LinkConnectionLifetime, IReadOnlyDictionary<byte, LinkSourceBinding>)[] items) => Items = items;
        }

        public InputTargets CaptureInputTargets()
        {
            lock (_lock)
                return new InputTargets(_connections.Select(connection =>
                    (connection.Lifetime, connection.Lifetime.CaptureInputBindings())).ToArray());
        }

        public void PushLocalFrame(InputTargets targets, string deviceId, CustomInputState state,
            CustomInputStateCodec.Caps caps, ulong timestampUs)
        {
            if (targets == null || targets.Items.Length == 0) return;
            byte[] payload = CustomInputStateCodec.Encode(state, caps);
            foreach (var target in targets.Items)
            {
                try
                {
                    if (target.Connection.SendInput(target.Bindings, deviceId, payload, timestampUs))
                        Interlocked.Increment(ref DiagDatagramsSent);
                }
                catch (Exception ex) { DiagLastError = "push: " + ex.Message; }
            }
        }

        private bool SendConnectionFrame(LinkPeerConnection connection, LinkMessageType type, byte slot,
            ulong stamp, byte[] payload)
        {
            if (payload == null) return false;
            if (type == LinkMessageType.DeviceList && connection.ListPieces.Cut(payload) is { } pieces)
            {
                // The list has left once each of its pieces has.
                foreach (byte[] piece in pieces)
                    if (!SendConnectionFrame(connection, LinkMessageType.DeviceListPiece, slot, stamp, piece)) return false;
                return true;
            }
            try
            {
                if (!SendSealed(connection, connection.DataSession.Seal(type, slot, stamp, payload)))
                {
                    DiagLastError = "send: peer transport not learned yet";
                    return false;
                }
                if (type != LinkMessageType.Input) Interlocked.Increment(ref DiagDatagramsSent);
                if (type == LinkMessageType.Output) Interlocked.Increment(ref DiagOutputSent);
                if (type == LinkMessageType.SourceDemand) Interlocked.Increment(ref DiagDemandSent);
                return true;
            }
            catch (Exception ex) { DiagLastError = "send: " + ex.Message; return false; }
        }

        public bool PushOutputEffect(LinkConnectionLifetime connection, byte slot, string deviceId, byte[] payload)
            => connection?.Send(LinkMessageType.Output, slot, payload, deviceId: deviceId) == true;
        public bool PushAudio(LinkConnectionLifetime connection, byte slot, string deviceId, byte[] payload)
            => connection?.Send(LinkMessageType.Audio, slot, payload, deviceId: deviceId) == true;
        public bool PushSourceDemand(LinkConnectionLifetime connection, byte slot, string deviceId, byte[] payload)
            => connection?.Send(LinkMessageType.SourceDemand, slot, payload, deviceId: deviceId) == true;

        /// <summary>Seal and send one exposed local device's state to every peer consuming it.</summary>
        public void PushLocalFrame(byte slot, CustomInputState state, CustomInputStateCodec.Caps caps, ulong timestampUs)
        {
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            // Snapshot BEFORE encoding: with zero peers the encode (two
            // allocations per call at 125 Hz per shared device) was pure
            // waste.
            if (conns.Length == 0) return;
            byte[] payload = CustomInputStateCodec.Encode(state, caps);
            foreach (var c in conns)
            {
                try
                {
                    byte[] dg = c.DataSession.Seal(LinkMessageType.Input, slot, timestampUs, payload);
                    if (!SendSealed(c, dg)) { DiagLastError = "push: peer transport not learned yet"; continue; }
                    System.Threading.Interlocked.Increment(ref DiagDatagramsSent);
                }
                catch (Exception ex) { DiagLastError = "push: " + ex.Message; }
            }
        }

        /// <summary>Send one reverse output frame (issue #138 M2) to the peer that OWNS
        /// the device this output is for. The slot is the device's link slot
        /// (<see cref="RemotePeerDevice.LinkSlot"/>), and payload is an OutputEffectCodec
        /// blob. Addressed by the owning peer's fingerprint so multi-peer setups route
        /// each device's feedback back to the correct owner.</summary>
        public void PushOutputEffect(string peerFingerprint, byte slot, byte[] payload)
        {
            if (string.IsNullOrEmpty(peerFingerprint) || payload == null) return;
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            ulong ts = (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
            // Prefer a matching connection whose endpoint is already learned; a duplicate
            // (e.g. a half-open responder side) with a null endpoint must not shadow the
            // live one. Bailing on the first match the way the input push does would drop
            // every output frame whenever a stale connection sorts first.
            bool matched = false;
            foreach (var c in conns)
            {
                if (!string.Equals(c.PeerFingerprintHex, peerFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                matched = true;
                try
                {
                    if (!SendSealed(c, c.DataSession.Seal(LinkMessageType.Output, slot, ts, payload))) continue;
                    System.Threading.Interlocked.Increment(ref DiagDatagramsSent);
                    System.Threading.Interlocked.Increment(ref DiagOutputSent);
                }
                catch (Exception ex) { DiagLastError = "output: " + ex.Message; }
                return;
            }
            if (matched) DiagLastError = "output: peer endpoint not learned yet";
        }

        /// <summary>Tell the device's OWNER that a live mapping on this side is
        /// polling a demand-gated source (#241 NFC reader). Same addressing as
        /// <see cref="PushOutputEffect"/> on its own datagram type. Fire it on
        /// the consumer's demand cadence: the owner treats each arrival as a
        /// fresh stamp and lets it lapse, so a deleted or disabled binding
        /// stops arming the hardware without needing an explicit "off".</summary>
        public void PushSourceDemand(string peerFingerprint, byte slot, byte[] payload)
        {
            if (string.IsNullOrEmpty(peerFingerprint) || payload == null) return;
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            ulong ts = (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
            foreach (var c in conns)
            {
                if (!string.Equals(c.PeerFingerprintHex, peerFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    // Same diag trailer as the PushOutputEffect twin (audit
                    // 2026-07-25, C32): a demand dropped for an unlearned
                    // transport was invisible in diagnostics.
                    if (!SendSealed(c, c.DataSession.Seal(LinkMessageType.SourceDemand, slot, ts, payload)))
                    { DiagLastError = "demand: peer transport not learned yet"; continue; }
                    System.Threading.Interlocked.Increment(ref DiagDatagramsSent);
                    System.Threading.Interlocked.Increment(ref DiagDemandSent);
                }
                catch (Exception ex) { DiagLastError = "demand: " + ex.Message; }
                return;
            }
        }

        /// <summary>Send one speaker PCM block (issue #138) to the peer that owns the
        /// device. Same addressing as <see cref="PushOutputEffect"/> but on the Audio
        /// datagram type so the owner renders it to the pad speaker.</summary>
        public void PushAudio(string peerFingerprint, byte slot, byte[] payload)
        {
            if (string.IsNullOrEmpty(peerFingerprint) || payload == null) return;
            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.ToArray();
            ulong ts = (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
            foreach (var c in conns)
            {
                if (!string.Equals(c.PeerFingerprintHex, peerFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (!SendSealed(c, c.DataSession.Seal(LinkMessageType.Audio, slot, ts, payload))) continue;
                    System.Threading.Interlocked.Increment(ref DiagDatagramsSent);
                }
                catch (Exception ex) { DiagLastError = "audio: " + ex.Message; }
                return;
            }
        }

        // ── Accept / handshake (responder) ──────────────────────────────────

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _tcp.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { continue; } // transient — keep listening, don't kill the loop

                // Bound concurrent in-flight handshakes (slowloris + dialog-spam DoS).
                IPAddress from;
                try { from = ((IPEndPoint)client.Client.RemoteEndPoint).Address; } catch { from = IPAddress.None; }
                if (!TakeHandshakePlace(from))
                {
                    try { client.Dispose(); } catch { }
                    continue;
                }
                _ = HandleResponderAsync(client, from, ct);
            }
        }

        private bool TakeHandshakePlace(IPAddress from)
        {
            lock (_pendingHandshakes)
            {
                _pendingHandshakes.TryGetValue(from, out int held);
                if (held >= MaxPendingFromOneAddress || _pendingHandshakes.Values.Sum() >= MaxPendingHandshakes) return false;
                _pendingHandshakes[from] = held + 1;
                return true;
            }
        }

        private void LeaveHandshakePlace(IPAddress from)
        {
            lock (_pendingHandshakes)
                if (--_pendingHandshakes[from] == 0) _pendingHandshakes.Remove(from);
        }

        private async Task HandleResponderAsync(TcpClient client, IPAddress from, CancellationToken ct)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(HandshakeTimeoutSeconds));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                var channel = new TcpControlChannel(client.GetStream());
                // Expose our own devices to the peer too, so sharing is bidirectional.
                var expose = PrepareExposure(ExposeProvider?.Invoke() ?? (IReadOnlyList<RemotePeerDeviceInfo>)Array.Empty<RemotePeerDeviceInfo>());
                var result = await LinkConnection.RunResponderAsync(channel, _identity, _trust, expose, _caps, _approve, _nowUtc(), linked.Token,
                    KeyExchangeTime).ConfigureAwait(false);
                // The peer's UDP endpoint is learned from the first inbound datagram.
                Register(result, client, peerUdpEndpoint: null, exposeLocal: expose);
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.LinkRejected, message: ex.Message));
                try { client.Dispose(); } catch { }
            }
            finally { LeaveHandshakePlace(from); }
        }

        private bool Register(LinkConnectionResult result, TcpClient client, IPEndPoint peerUdpEndpoint,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, byte[] relayPeerKey = null, IrohRelayClient relayClient = null,
            IPEndPoint knownTcpTarget = null)
        {
            lock (_registrationGate)
            {
                var exposure = exposeLocal as LinkExposureSnapshot ?? PrepareExposure(exposeLocal);
                if (result.Admission == null || !IsRunning
                    || exposure.ServerGeneration != Volatile.Read(ref _lifecycleVersion)
                    || !(exposure.Reconnect?.CanPublish ?? true))
                {
                    RejectRegistration(result, client);
                    return false;
                }
                var conn = new LinkPeerConnection
                {
                    Admission = result.Admission,
                    DataSession = new LinkSession(result.DataKey, result.IsInitiator),
                    RemoteDevices = new System.Collections.Concurrent.ConcurrentDictionary<byte, RemotePeerDevice>(),
                    PeerUdpEndpoint = peerUdpEndpoint,
                    KnownTcpTarget = knownTcpTarget,
                    RelayPeerKey = relayPeerKey,
                    RelayClient = relayClient,
                    PathNonce = PeerCrypto.DeriveKey(result.DataKey, salt: null,
                        System.Text.Encoding.ASCII.GetBytes("PadForge/path-upgrade/v1"), HolePuncher.NonceLen),
                    Tcp = client,
                    PeerFingerprintHex = result.PeerFingerprintHex,
                    LastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp(),
                    EstablishedTicks = System.Diagnostics.Stopwatch.GetTimestamp(),
                    Exposure = exposure,
                    LatestInventory = exposure.Source,
                };
                conn.ListPieces = new DeviceListPieces(result.PeerCapabilities, (list, sequence) => ApplyDeviceList(conn, list, sequence));
                conn.Lifetime = new LinkConnectionLifetime(conn.PeerFingerprintHex, exposure,
                    () => { lock (_lock) return _connections.Contains(conn); },
                    (type, slot, stamp, payload) => SendConnectionFrame(conn, type, slot, stamp, payload),
                    result.PeerReadsFullLists, peerReadsWavePlacement: KnowsStreams(result.PeerCapabilities));
                if (!conn.Lifetime.AcceptPeerInventory(result.RemoteDevices.Select(device => device.Info).ToArray(),
                    0, true, out _))
                {
                    RejectRegistration(result, client);
                    return false;
                }
                foreach (var device in result.RemoteDevices)
                {
                    device.Connection = conn.Lifetime;
                    device.LinkSlot = device.Info.Slot;
                    device.SetConnected(device.Info.Online);
                    conn.RemoteDevices[device.LinkSlot] = device;
                }
                conn.Assignments = new LinkAssignmentChannel(conn.PeerFingerprintHex,
                    () => { lock (_lock) return _connections.Contains(conn); },
                    () => _trust.AllowsRemoteAssignments(conn.PeerFingerprintHex),
                    id => conn.RemoteDevices.Values.FirstOrDefault(device => device.Info.PeerLocalDeviceId == id),
                    payload => conn.Lifetime.Send(LinkMessageType.Assignments, 0, payload),
                    context => AssignmentHandler?.Invoke(context) ?? Task.FromResult(
                        LinkAssignmentReply.For(context.Request, LinkAssignmentStatus.Unavailable)));
                conn.Talks = MakeTalks(conn, result);

                LinkPeerConnection[] dupes = Array.Empty<LinkPeerConnection>();
                bool published = result.Admission.TryPublish(() =>
                {
                    lock (_lock)
                    {
                        if (!IsRunning || exposure.ServerGeneration != Volatile.Read(ref _lifecycleVersion)
                            || !_trust.IsTrusted(result.PeerPublicKey) || !(exposure.Reconnect?.CanPublish ?? true)) return false;
                        dupes = _connections.Where(existing => string.Equals(existing.PeerFingerprintHex,
                            result.PeerFingerprintHex, StringComparison.OrdinalIgnoreCase)).ToArray();
                        // Keep the existing canonical-initiator collision policy. Admissions
                        // order same-peer handshakes before inventory exchange and publication.
                        const long CollisionWindowSeconds = 10;
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        bool anyFresh = dupes.Any(existing => now - existing.EstablishedTicks
                            < System.Diagnostics.Stopwatch.Frequency * CollisionWindowSeconds);
                        bool weAreLower = CompareKeys(_identity.Fingerprint, result.PeerFingerprint) < 0;
                        if (anyFresh && result.IsInitiator != weAreLower) return false;
                        foreach (var existing in dupes) _connections.Remove(existing);
                        _connections.Add(conn);
                        if (_rekeying.TryGetValue(conn.PeerFingerprintHex, out var recovery)) recovery.ConnectionChanged.TrySetResult();
                        return true;
                    }
                });
                if (!published)
                {
                    conn.Lifetime.Retire();
                    conn.Assignments.Close();
                    conn.Talks?.Close();
                    RejectRegistration(result, client);
                    return false;
                }
                // Neither the admission gate nor the membership lock is held during retirement.
                foreach (var d in dupes) DropConnection(d, replaced: true);
                foreach (var device in conn.RemoteDevices.Values) DeviceConnected?.Invoke(device);
                StatusChanged?.Invoke(new LinkStatus(LinkStatusKind.PeerConnected, peer: conn.PeerFingerprintHex, deviceCount: conn.RemoteDevices.Count));
                try
                {
                    var currentInventory = ExposeProvider?.Invoke();
                    if (currentInventory != null)
                    {
                        var publication = conn.Lifetime.PublishLocalInventory(currentInventory);
                        if (publication != LinkConnectionLifetime.InventoryResult.Stale) conn.LatestInventory = currentInventory;
                        if (publication == LinkConnectionLifetime.InventoryResult.Exhausted) QueueRekey(conn);
                        NoteListSize(conn, publication);
                    }
                    conn.Lifetime.Send(LinkMessageType.Keepalive, 0, Array.Empty<byte>());
                }
                catch (Exception ex) { DiagLastError = "devlist: " + ex.Message; }
                return true;
            }
        }

        private static void RejectRegistration(LinkConnectionResult result, TcpClient client)
        {
            result.Admission?.Dispose();
            foreach (var device in result.RemoteDevices) device.Dispose();
            try { client?.Dispose(); } catch { }
        }

        // ── UDP receive (data + learn-endpoint) ─────────────────────────────

        private async Task UdpLoopAsync(CancellationToken ct)
        {
            // 64 KB (the UDP maximum): an oversized datagram makes ReceiveFrom
            // throw and the frame vanishes into DiagLastError, which is how a
            // too-large device-list push silently killed device sync (audit
            // F1). The send side budgets the device list under the OLD peers'
            // 4 KB buffer; receiving at the protocol maximum costs one buffer
            // and removes this failure mode for anything a peer sends.
            var buf = new byte[65536];
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (!ct.IsCancellationRequested)
            {
                SocketReceiveFromResult r;
                // ConfigureAwait(false), like every other await in this
                // file and as its own banner at the top requires. Without it
                // the loop captures whatever context started it (the UI
                // thread, via the Remote Link switch), so RouteDatagram and
                // the whole decode path below ran ON THE WPF DISPATCHER,
                // one post per datagram (round 34).
                try { r = await _udp.ReceiveFromAsync(buf, SocketFlags.None, any, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex) { DiagLastError = "recv: " + ex.GetType().Name + " " + ex.Message; continue; }

                System.Threading.Interlocked.Increment(ref DiagDatagramsReceived);
                var datagram = buf.AsSpan(0, r.ReceivedBytes);
                var from = (IPEndPoint)r.RemoteEndPoint;
                // Remote Play's picture goes past everything else. While this PC
                // watches another one, the rest waits its turn on a task of its
                // own, because a rumble write to a Bluetooth pad can take 16 ms,
                // and the picture would wait behind it.
                if (datagram.Length > 0 && (datagram[0] & 0xF0) == 0xD0) OnStreamDatagram(datagram, from);
                else if (Volatile.Read(ref _aside) is { } aside) aside.TryWrite((datagram.ToArray(), from));
                else
                {
                    // A fault in what one datagram sets off loses that datagram.
                    // It used to end this loop, and with it every link of this PC.
                    try { RouteDatagram(datagram, from); }
                    catch (Exception ex) { DiagLastError = "route: " + ex.GetType().Name + " " + ex.Message; }
                }
            }
        }

        private void RouteDatagram(ReadOnlySpan<byte> datagram, IPEndPoint from)
        {
            // A STUN Binding response for our in-flight probe (#294 step 1) is
            // consumed here, before any session-open attempt, so the probe on
            // the shared socket doesn't fight the data plane.
            if (RouteStunResponse(datagram, from)) return;

            // Internet lane (#294): punch and reliable-control datagrams demux
            // by their leading tag ahead of session routing. No-op unless an
            // internet connect is active (the sink maps are empty otherwise), so
            // the LAN/TCP data path is unchanged. A sealed LinkSession frame's
            // first byte is (type<<4)|epoch with type 1..11, never 0xC0-0xC5.
            {
                byte tag0 = datagram.Length > 0 ? datagram[0] : (byte)0;
                if (tag0 == 0xC2 || tag0 == 0xC3) // punch ping/pong
                {
                    var dg = datagram.ToArray();
                    foreach (var sink in _punchSinks.Values) sink(from, dg);
                    // ALWAYS-ON RESPONDER: a ping addressed to us with a nonce
                    // we can derive is a peer dialing our code, or a paired
                    // peer's internet reconnect (AutoRespondRole). Answer it even
                    // with no punch in flight, so only the joiner has to click
                    // Connect. Without this the host had to click at the same
                    // moment or every probe was silently dropped (field failure
                    // 2026-08-11: probes reached a reachable peer that never
                    // replied because it was not punching).
                    if (tag0 == 0xC2) TryAutoRespondToPunch(from, dg);
                    return;
                }
            }
            if (!_punchSinks.IsEmpty || !_controlSinks.IsEmpty)
            {
                byte tag0 = datagram.Length > 0 ? datagram[0] : (byte)0;
                if ((tag0 == 0xC0 || tag0 == 0xC1) && datagram.Length >= 9) // control data/ack
                {
                    uint chan = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(1));
                    if (_controlSinks.TryGetValue(chan, out var csink)) { csink(datagram.ToArray()); return; }
                }
            }

            LinkPeerConnection[] conns;
            lock (_lock) conns = _connections.Concat(_routeReaders).Distinct().ToArray();

            // The AEAD tag identifies the owning session. Only the right
            // session opens it, and a failed open never advances a replay window.
            foreach (var c in conns)
                if (TryDispatchSession(c, datagram, from)) return;
        }

        /// <summary>Trial-opens one sealed datagram against a connection's
        /// session and dispatches it. Shared by the UDP loop and the relay
        /// lane (#294); <paramref name="from"/> is null for relayed arrivals,
        /// which never teach a UDP endpoint.</summary>
        private bool TryDispatchSession(LinkPeerConnection c, ReadOnlySpan<byte> datagram, IPEndPoint from)
        {
            {
                if (!c.DataSession.Open(datagram, out var type, out byte slot, out ulong ts, out uint sequence, out byte[] payload))
                    return false;

                System.Threading.Interlocked.Increment(ref DiagDatagramsOpened);
                c.Confirmed.TrySetResult();
                c.Admission?.PeerObserved();
                System.Threading.Interlocked.Exchange(ref c.LastActivityTicks, System.Diagnostics.Stopwatch.GetTimestamp());
                // Learn the peer's UDP endpoint on first verified datagram (responder side).
                if (from != null)
                {
                    if (c.PeerUdpEndpoint == null) c.PeerUdpEndpoint = from;
                    c.EndpointLearned.TrySetResult(c.PeerUdpEndpoint);
                }
                // Direct-path liveness, so an upgraded session that loses its
                // direct route can fall back to the relay. This is also what
                // CONFIRMS a provisional upgrade: the datagram opened, so the
                // endpoint on the far side holds the session key.
                if (from != null)
                {
                    System.Threading.Interlocked.Exchange(ref c.LastDirectTicks, System.Diagnostics.Stopwatch.GetTimestamp());
                    System.Threading.Interlocked.Exchange(ref c.UpgradeProvisionalTicks, 0);
                }

                // A retired TCP responder can learn its route, but cannot deliver application data.
                if (!c.Lifetime.IsCurrent) return true;
                if (type == LinkMessageType.Assignments)
                    c.Assignments?.Receive(payload);
                else if (type == LinkMessageType.RemotePlay)
                    c.Talks?.Receive(payload);
                else if (type == LinkMessageType.Input)
                {
                    // Route by slot id to the matching device (the peer streams each of
                    // its devices on its own slot). Pass the send timestamp for
                    // newest-wins (the replay window accepts in-window reorders).
                    c.Lifetime.TryApplyInput(slot, sequence, () =>
                    {
                        if (c.RemoteDevices.TryGetValue(slot, out var rd)) rd.ApplyFramePayload(payload, ts);
                    });
                }
                else if (type is LinkMessageType.Output or LinkMessageType.Audio or LinkMessageType.SourceDemand)
                {
                    var frame = new LinkIncomingFrame(c.Lifetime, type, slot, sequence, payload);
                    if (type == LinkMessageType.Output) Interlocked.Increment(ref DiagOutputReceived);
                    else if (type == LinkMessageType.Audio) Interlocked.Increment(ref DiagAudioReceived);
                    else Interlocked.Increment(ref DiagDemandReceived);
                    // The callback takes OutputSync before entering the connection commit gate.
                    FrameReceived?.Invoke(frame);
                }
                else if (type == LinkMessageType.PathOffer)
                {
                    // The peer published its candidate endpoints over the relay.
                    // Punch them, and answer with our own so the peer punches
                    // too: both sides must fire for a NAT to open.
                    try { OnPathOffer(c, payload); }
                    catch (Exception ex) { DiagLastError = "pathoffer: " + ex.Message; }
                }
                else if (type == LinkMessageType.DeviceList)
                    ApplyDeviceList(c, payload, sequence);
                else if (type == LinkMessageType.DeviceListPiece)
                    c.ListPieces.Receive(payload, sequence);
                return true;
            }
        }

        /// <summary>The owner's current exposed-device set: add new, remove gone,
        /// update active/inactive, so devices hot-plugged after connect appear
        /// live (#138). A whole list is applied on the thread that received it,
        /// and one that came in pieces on the pool.</summary>
        private void ApplyDeviceList(LinkPeerConnection c, byte[] payload, uint sequence)
        {
            try
            {
                var infos = LinkConnection.DecodeDeviceList(payload);
                var notifications = new List<Action>();
                bool applied = c.Lifetime.AcceptPeerInventory(infos, sequence, false, out bool conflict,
                    () => ReconcileRemoteDevices(c, infos, notifications));
                if (conflict) QueueRekey(c);
                if (applied) foreach (var notify in notifications) notify();
            }
            catch (Exception ex) { DiagLastError = "devlist-recv: " + ex.Message; }
        }

        /// <summary>Two analog key lists alike, nulls included: the same codes
        /// in the same order.</summary>
        private static bool SameKeys(int[] a, int[] b)
            => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

        /// <summary>Two object lists naming the same axes and sliders, names
        /// aside (<see cref="Data.UserDevice.AxisObjectMasks"/>).</summary>
        private static bool SameAxisObjects(DeviceObjectItem[] a, DeviceObjectItem[] b)
        {
            Data.UserDevice.AxisObjectMasks(a, out uint axesA, out uint slidersA);
            Data.UserDevice.AxisObjectMasks(b, out uint axesB, out uint slidersB);
            return axesA == axesB && slidersA == slidersB;
        }

        /// <summary>Apply the owner's latest device list to a connection: add devices that
        /// appeared, drop ones that vanished, and update active/inactive on the rest. Fires
        /// DeviceConnected / DeviceDisconnected so InputService registers/unregisters them
        /// exactly as it does for the handshake set. Runs under the connection's commit gate.</summary>
        private void ReconcileRemoteDevices(LinkPeerConnection c, List<RemotePeerDeviceInfo> infos, List<Action> notifications)
        {
            // Reconcile by the device's STABLE id (PeerLocalDeviceId), not its link slot. Keying
            // by slot fired DeviceConnected for the new slot then DeviceDisconnected for the old
            // one (same InstanceGuid), netting to "unregistered" and leaving a still-shared
            // device offline with no output route when a device merely changed slot (#138 F37).
            var byId = new Dictionary<string, RemotePeerDevice>(StringComparer.Ordinal);
            foreach (var d in c.RemoteDevices.Values)
                byId[d.Info.PeerLocalDeviceId ?? ""] = d;

            var next = new System.Collections.Concurrent.ConcurrentDictionary<byte, RemotePeerDevice>();
            var keptIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var info in infos)
            {
                info.PeerFingerprintHex = c.PeerFingerprintHex; // identity salted by the authenticated key
                string id = info.PeerLocalDeviceId ?? "";
                keptIds.Add(id);
                if (byId.TryGetValue(id, out var existing))
                {
                    bool slotChanged = existing.LinkSlot != info.Slot;
                    // The row's type is registration state on this PC (the
                    // device row's CapType), which the rest rule and the
                    // gamepad naming read, so a type the owner changed (a
                    // Bliss-Box port its switch reopens, #469) registers
                    // again rather than refreshing in place alone. So does a
                    // layout the owner changed (Force Raw Joystick Mode set on
                    // a wheel SDL opened as its gamepad): the row's object
                    // list names its inputs by it.
                    bool typeChanged = existing.Info.InputDeviceType != info.InputDeviceType
                        || existing.Info.GamepadLayout != info.GamepadLayout;
                    bool touchCapabilitiesChanged = info.NumTouchpads > 0 &&
                        (existing.Info.TouchpadPressureSupported != info.TouchpadPressureSupported
                        || existing.Info.TouchpadClickSupported != info.TouchpadClickSupported);
                    // The axis inventory is registration state too: the row
                    // records it, and an "(Any Device)" read skips an axis
                    // the row lacks, so an axis the owner's device gained
                    // stayed at rest until the device registered again. The
                    // object list counts only when it is replaced below.
                    bool axesChanged = existing.Info.NumAxes != info.NumAxes
                        || existing.Info.RawAxisCount != info.RawAxisCount
                        || existing.Info.HasExtraGenericAxes != info.HasExtraGenericAxes
                        || !SameKeys(existing.Info.SupportedAxisIndices, info.SupportedAxisIndices)
                        || (info.DeviceObjects != null && info.DeviceObjects.Length > 0
                            && !SameAxisObjects(existing.Info.DeviceObjects, info.DeviceObjects));
                    // Rumble is registration state as well: the row's
                    // force-feedback cache is made when the device registers
                    // with rumble, so a device that gained it afterward (a
                    // haptic mouse found after connect, #494) took no level
                    // until it registered again.
                    bool rumbleChanged = existing.Info.HasRumble != info.HasRumble
                        || existing.Info.HasHaptic != info.HasHaptic;
                    // So is everything else the row takes from the device when it
                    // registers: the buttons, the hats, the trigger motors, the
                    // sensors, the touchpads and the two identifiers. A phone whose
                    // Motion is pressed after the link is up gains its gyro then.
                    bool partsChanged = existing.Info.RawButtonCount != info.RawButtonCount
                        || existing.Info.NumButtons != info.NumButtons
                        || existing.Info.NumHats != info.NumHats
                        || !SameKeys(existing.Info.SupportedButtonIndices, info.SupportedButtonIndices)
                        || existing.Info.HasRumbleTriggers != info.HasRumbleTriggers
                        || existing.Info.HasGyro != info.HasGyro
                        || existing.Info.HasAccel != info.HasAccel
                        || existing.Info.HasGyroAux != info.HasGyroAux
                        || existing.Info.HasAccelAux != info.HasAccelAux
                        || existing.Info.HasTouchpad != info.HasTouchpad
                        || info.NumTouchpads > 0 && (existing.Info.NumTouchpads != info.NumTouchpads
                            || !SameKeys(existing.Info.TouchpadFingerCounts, info.TouchpadFingerCounts))
                        || existing.Info.CapSenseChannelMask != info.CapSenseChannelMask
                        || !string.IsNullOrEmpty(info.SerialNumber) && existing.Info.SerialNumber != info.SerialNumber
                        || !string.IsNullOrEmpty(info.SdlGuid) && existing.Info.SdlGuid != info.SdlGuid;
                    existing.LinkSlot = info.Slot;
                    existing.SetConnected(info.Online); // same device, just active/inactive (+ maybe a new slot)
                    // Refresh relayed metadata in place: the owner's named
                    // inputs grow as session-dynamic usages appear, and the
                    // periodic push is how they reach an already-registered
                    // device. Identity fields (ids, the peer-labeled Name)
                    // stay untouched. Reference swap, atomic for readers.
                    if (info.DeviceObjects != null && info.DeviceObjects.Length > 0)
                        existing.Info.DeviceObjects = info.DeviceObjects;
                    if (info.NumTouchpads > 0)
                    {
                        // Counts before the count-of-counts, so a concurrent
                        // reader that sees the new NumTouchpads also sees the
                        // matching array (readers bounds-check regardless).
                        existing.Info.TouchpadFingerCounts = info.TouchpadFingerCounts;
                        existing.Info.TouchpadPressureSupported = info.TouchpadPressureSupported;
                        existing.Info.TouchpadClickSupported = info.TouchpadClickSupported;
                        existing.Info.NumTouchpads = info.NumTouchpads;
                    }
                    if (!string.IsNullOrEmpty(info.SerialNumber))
                        existing.Info.SerialNumber = info.SerialNumber;
                    if (!string.IsNullOrEmpty(info.SdlGuid))
                        existing.Info.SdlGuid = info.SdlGuid;
                    // Capability bits refresh with the metadata (audit
                    // 2026-07-25, C41): a capability appearing after
                    // connect (a Joy-Con pair joining, a reader arming
                    // rule flipping) never reached the consumer, since
                    // the fresh-registration branch below runs only for
                    // unknown device ids. Counts and flags are relayed
                    // state, not identity.
                    existing.Info.HasRumble = info.HasRumble;
                    existing.Info.HasRumbleTriggers = info.HasRumbleTriggers;
                    existing.Info.HasGyro = info.HasGyro;
                    existing.Info.HasAccel = info.HasAccel;
                    existing.Info.HasAccelAux = info.HasAccelAux;
                    existing.Info.HasGyroAux = info.HasGyroAux;
                    existing.Info.HasTouchpad = info.HasTouchpad;
                    existing.Info.HasHaptic = info.HasHaptic;
                    existing.Info.HasNfcReader = info.HasNfcReader;
                    existing.Info.NumAxes = info.NumAxes;
                    existing.Info.NumButtons = info.NumButtons;
                    existing.Info.NumHats = info.NumHats;
                    // The raw counts travel with the standardized ones or the
                    // pair splits: the raw axis count is the larger of the two,
                    // so refreshing only the standardized one moved half of one
                    // answer and left the rest at registration values.
                    existing.Info.RawButtonCount = info.RawButtonCount;
                    existing.Info.RawAxisCount = info.RawAxisCount;
                    existing.Info.HasExtraGenericAxes = info.HasExtraGenericAxes;
                    existing.Info.SupportedButtonIndices = info.SupportedButtonIndices;
                    existing.Info.SupportedAxisIndices = info.SupportedAxisIndices;
                    existing.RefreshSupportedSets();
                    existing.Info.InputDeviceType = info.InputDeviceType;
                    // Read live by the "(Any Device)" Gamepad names.
                    existing.Info.GamepadLayout = info.GamepadLayout;
                    // Read live by the picker and the rest rule: an analog
                    // keyboard's list grows as it reports new keys, and a port's
                    // mask moves with the controller in it.
                    bool keysChanged = !SameKeys(existing.Info.AnalogKeyOrder, info.AnalogKeyOrder);
                    existing.Info.AnalogKeyOrder = info.AnalogKeyOrder;
                    existing.Info.BlissBoxRestMask = info.BlissBoxRestMask;
                    existing.Info.CapSenseChannelMask = info.CapSenseChannelMask;
                    existing.Info.HasVoicePhrases = info.HasVoicePhrases;
                    existing.Info.FirmwareText = info.FirmwareText;
                    existing.Info.ProductRevision = info.ProductRevision;
                    existing.Info.OnBluetooth = info.OnBluetooth;
                    // Every DualShock 3 on the owner's own path shares one row,
                    // so another pad connecting there changes the identity.
                    existing.Info.Ds3Identity = info.Ds3Identity;
                    // The owner's driver can have it only after the first list.
                    existing.Info.BalanceCalibration = info.BalanceCalibration;
                    existing.Info.ReadsSidewaysWheel = info.ReadsSidewaysWheel;
                    existing.Info.LabelFamily = info.LabelFamily;
                    existing.Info.OwnsButtonSixteen = info.OwnsButtonSixteen;
                    existing.Info.SendsRelativeTotals = info.SendsRelativeTotals;
                    if (keysChanged) notifications.Add(() => DeviceKeyOrderChanged?.Invoke(existing));
                    next[info.Slot] = existing;
                    // Re-register only when the slot moved, so the slot-stamped output route refreshes,
                    // or when what registration recorded changed.
                    if (slotChanged || typeChanged || touchCapabilitiesChanged || axesChanged || rumbleChanged || partsChanged)
                        notifications.Add(() => DeviceConnected?.Invoke(existing));
                }
                else
                {
                    // Name the device under the peer it came from, e.g. "DualSense (John's PC)":
                    // the custom name we set, else the announced host name. Done once at first
                    // sight of this device id, so reconnects and slot moves keep the existing
                    // name (no double suffix). The handshake set is labeled the same way in
                    // LinkConnection, so devices present at connect carry the label too.
                    string peerLabel = _trust.ResolvePeerLabel(info.PeerFingerprintHex);
                    if (!string.IsNullOrWhiteSpace(peerLabel))
                        info.Name = $"{info.Name} ({peerLabel})";

                    var dev = new RemotePeerDevice(info) { LinkSlot = info.Slot, Connection = c.Lifetime };
                    dev.SetConnected(info.Online);
                    next[info.Slot] = dev;
                    notifications.Add(() => DeviceConnected?.Invoke(dev));
                }
            }

            var old = c.RemoteDevices;
            c.RemoteDevices = next;
            // Retire only the devices whose identity truly vanished from the owner's set.
            foreach (var d in old.Values)
            {
                if (keptIds.Contains(d.Info.PeerLocalDeviceId ?? "")) continue;
                d.SetConnected(false);
                notifications.Add(() => DeviceDisconnected?.Invoke(d));
                d.Dispose();
            }
        }

        private const string ListTooLarge = "devlist: the list is larger than this peer's version can read";

        /// <summary>Records a list publish's size state for the connection.
        /// A peer older than 3.6.0 cannot receive a list past its 4 KB
        /// buffer, and every two-second push to it fails the same way, so the
        /// last error alone changed nothing anyone would notice and the
        /// peer's list stayed frozen. The log gets one line when the peer
        /// stops receiving the list and one when it receives it again.</summary>
        private void NoteListSize(LinkPeerConnection connection, LinkConnectionLifetime.InventoryResult result)
        {
            if (result == LinkConnectionLifetime.InventoryResult.TooLarge) DiagLastError = ListTooLarge;
            string line = ListSizeNote(ref connection.ListTooLarge, result, Short(connection.PeerFingerprintHex));
            if (line != null) SdlDiagLog.WriteLine(line);
        }

        /// <summary>The diagnostics line a publish result adds, or null: one
        /// when the list first fails to fit the peer, one when it is sent
        /// again. <paramref name="tooLarge"/> is the connection's state, 1
        /// while the list does not fit.</summary>
        internal static string ListSizeNote(ref int tooLarge, LinkConnectionLifetime.InventoryResult result, string peer)
        {
            if (result == LinkConnectionLifetime.InventoryResult.TooLarge)
                return Interlocked.Exchange(ref tooLarge, 1) == 0
                    ? $"DEVLIST too large for peer {peer}, whose version reads lists only to 4 KB: its device list stays as it was until the list shrinks or it updates"
                    : null;
            if (result == LinkConnectionLifetime.InventoryResult.Sent)
                return Interlocked.Exchange(ref tooLarge, 0) == 1 ? $"DEVLIST fits again for peer {peer}" : null;
            return null;
        }

        /// <summary>Owner: push the current exposed-device set to every connected peer
        /// (issue #138 live device sync). Sent on change and periodically; the consumer
        /// reconciles. Each info carries its stable Slot + Online.</summary>
        public void PushDeviceList(IReadOnlyList<RemotePeerDeviceInfo> devices)
        {
            if (devices == null) return;
            LinkPeerConnection[] connections;
            lock (_lock) connections = _connections.ToArray();
            foreach (var connection in connections)
            {
                try
                {
                    var result = connection.Lifetime.PublishLocalInventory(devices);
                    if (result != LinkConnectionLifetime.InventoryResult.Stale) connection.LatestInventory = devices;
                    if (result == LinkConnectionLifetime.InventoryResult.Exhausted) QueueRekey(connection);
                    NoteListSize(connection, result);
                }
                catch (Exception ex) { DiagLastError = "devlist: " + ex.Message; }
            }
        }

        private void QueueRekey(LinkPeerConnection connection)
        {
            string fingerprint = connection.PeerFingerprintHex;
            RekeyWork work;
            bool start = false;
            bool learnRoute;
            lock (_lock)
            {
                if (!IsRunning || !_connections.Remove(connection)) return;
                if (!_rekeying.TryGetValue(fingerprint, out work))
                {
                    work = new RekeyWork
                    {
                        Lifetime = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token),
                        Generation = _lifecycleVersion
                    };
                    _rekeying[fingerprint] = work;
                    start = true;
                }
                Volatile.Write(ref work.Retired, connection);
                learnRoute = connection.Tcp != null && connection.KnownTcpTarget == null
                    && connection.PeerUdpEndpoint == null && connection.RelayClient == null;
                if (learnRoute)
                {
                    connection.RouteWork = work;
                    _routeReaders.Add(connection);
                }
                work.ConnectionChanged.TrySetResult();
            }
            try { DropConnection(connection, keepRouteReader: learnRoute); }
            finally { if (start) _ = RekeyAsync(fingerprint, work); }
        }

        private bool OwnsRekey(string fingerprint, RekeyWork work)
        {
            lock (_lock)
                return IsRunning && work.Generation == _lifecycleVersion && !work.Lifetime.IsCancellationRequested
                    && _rekeying.TryGetValue(fingerprint, out var current) && ReferenceEquals(current, work);
        }

        private async Task<bool> RunRekeyAttemptAsync(string fingerprint, RekeyWork work,
            LinkExposureSnapshot exposure, Func<LinkExposureSnapshot, Task<bool>> connect)
        {
            var progress = new LinkHandshakeProgress();
            var attempt = new LinkExposureSnapshot(exposure) { HandshakeProgress = progress };
            bool registered = false;
            try { return registered = await connect(attempt).ConfigureAwait(false); }
            finally
            {
                if (!registered && progress.InventorySendStarted)
                {
                    LinkPeerConnection[] uncertain = Array.Empty<LinkPeerConnection>();
                    _admissions.TryInvalidatePeer(fingerprint, () =>
                    {
                        lock (_lock)
                        {
                            if (!OwnsRekey(fingerprint, work)) return false;
                            uncertain = _connections.Where(item => string.Equals(item.PeerFingerprintHex,
                                fingerprint, StringComparison.OrdinalIgnoreCase)).ToArray();
                            foreach (var item in uncertain) _connections.Remove(item);
                            return true;
                        }
                    });
                    // The peer could have replaced these sessions with the failed
                    // attempt. Earlier traffic and pending admissions cannot settle
                    // recovery. Keep the known recovery route and the trust grant.
                    foreach (var item in uncertain) DropConnection(item);
                }
            }
        }

        private async Task RekeyAsync(string fingerprint, RekeyWork work)
        {
            var token = work.Lifetime.Token;
            try
            {
                while (OwnsRekey(fingerprint, work))
                {
                    var peer = _trust.Peers.FirstOrDefault(item => string.Equals(item.FingerprintHex,
                        fingerprint, StringComparison.OrdinalIgnoreCase));
                    if (peer == null) return;
                    try
                    {
                        LinkPeerConnection current;
                        Task changed;
                        lock (_lock)
                        {
                            if (work.ConnectionChanged.Task.IsCompleted)
                                work.ConnectionChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            changed = work.ConnectionChanged.Task;
                            current = _connections.FirstOrDefault(item => item.PeerFingerprintHex == fingerprint);
                        }
                        if (current != null)
                        {
                            current.Lifetime.Send(LinkMessageType.Keepalive, 0, Array.Empty<byte>());
                            await Task.WhenAny(current.Confirmed.Task, Task.Delay(3500, token)).ConfigureAwait(false);
                            if (!OwnsRekey(fingerprint, work)) return;
                            if (current.Confirmed.Task.IsCompleted && current.Lifetime.IsCurrent)
                            {
                                var inventory = ExposeProvider?.Invoke() ?? current.LatestInventory;
                                var result = current.Lifetime.PublishLocalInventory(inventory);
                                // A list too large for this peer leaves the session sound,
                                // and the old peer keeps the list it has.
                                bool ready = result is LinkConnectionLifetime.InventoryResult.Sent
                                    or LinkConnectionLifetime.InventoryResult.Stale
                                    or LinkConnectionLifetime.InventoryResult.TooLarge;
                                lock (_lock)
                                {
                                    if (ready && _connections.Contains(current) && OwnsRekey(fingerprint, work))
                                    {
                                        _rekeying.TryRemove(fingerprint, out _);
                                        return;
                                    }
                                }
                            }
                            bool removed;
                            lock (_lock) removed = _connections.Remove(current);
                            if (removed)
                            {
                                Volatile.Write(ref work.Retired, current);
                                DropConnection(current);
                            }
                            continue;
                        }
                        var retired = Volatile.Read(ref work.Retired);
                        if (retired.KnownTcpTarget == null && retired.PeerUdpEndpoint == null && retired.RelayClient == null)
                        {
                            await Task.WhenAny(retired.EndpointLearned.Task, changed).WaitAsync(token).ConfigureAwait(false);
                            if (retired.EndpointLearned.Task.IsCompletedSuccessfully) CloseRetiredRoute(retired);
                            continue;
                        }
                        CloseRetiredRoute(retired);
                        var source = ExposeProvider?.Invoke() ?? retired.LatestInventory;
                        var exposure = new LinkExposureSnapshot(source)
                        {
                            ServerGeneration = work.Generation,
                            Reconnect = new LinkReconnectAuthorization(peer.PublicKey,
                                () => OwnsRekey(fingerprint, work) && _trust.IsTrusted(peer.PublicKey))
                        };
                        var endpoint = retired.PeerUdpEndpoint;
                        if (retired.KnownTcpTarget is { } tcpTarget)
                        {
                            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                            attempt.CancelAfter(TimeSpan.FromSeconds(3));
                            await RunRekeyAttemptAsync(fingerprint, work, exposure,
                                prepared => ConnectAsync(tcpTarget.Address.ToString(), tcpTarget.Port, prepared, attempt.Token)).ConfigureAwait(false);
                        }
                        if (!OwnsRekey(fingerprint, work)) return;
                        if (!IsPeerConnected(fingerprint) && endpoint != null)
                        {
                            // A pinned recovery attempt needs no manual pairing wait.
                            using var punchAttempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                            punchAttempt.CancelAfter(TimeSpan.FromSeconds(3));
                            byte[] nonce = LinkCode.TwoWayPunchNonce(_identity.Fingerprint, PeerCrypto.Fingerprint(peer.PublicKey));
                            bool initiator = LinkCode.IsHandshakeInitiator(_identity.Fingerprint, PeerCrypto.Fingerprint(peer.PublicKey));
                            await RunRekeyAttemptAsync(fingerprint, work, exposure,
                                prepared => ConnectByPunchAsync(new[] { endpoint }, nonce, initiator, prepared,
                                    punchTimeout: TimeSpan.FromSeconds(3), ct: punchAttempt.Token)).ConfigureAwait(false);
                        }
                        if (!OwnsRekey(fingerprint, work)) return;
                        if (!IsPeerConnected(fingerprint) && peer.RendezvousCapability is { } capability)
                            await RunRekeyAttemptAsync(fingerprint, work, exposure,
                                prepared => ConnectByIdentityRelayAsync(peer.PublicKey, capability, prepared,
                                    timeout: TimeSpan.FromSeconds(10), ct: token)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception ex) { DiagLastError = "rekey: " + ex.Message; }
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                lock (_lock)
                    if (_rekeying.TryGetValue(fingerprint, out var current) && ReferenceEquals(current, work))
                        _rekeying.TryRemove(fingerprint, out _);
                LinkPeerConnection[] readers;
                lock (_lock) readers = _routeReaders.Where(reader => ReferenceEquals(reader.RouteWork, work)).ToArray();
                foreach (var reader in readers) CloseRetiredRoute(reader);
                work.Lifetime.Dispose();
                work.Done.TrySetResult();
            }
        }

        private void CloseRetiredRoute(LinkPeerConnection connection)
        {
            lock (_lock) _routeReaders.Remove(connection);
            try { Interlocked.Exchange(ref connection.Tcp, null)?.Dispose(); } catch { }
        }

        private void DropConnection(LinkPeerConnection c, bool replaced = false, bool keepRouteReader = false)
        {
            c.Lifetime?.Retire();
            if (Interlocked.Exchange(ref c.RetirementStarted, 1) != 0)
            {
                if (!keepRouteReader) CloseRetiredRoute(c);
                return;
            }
            c.Admission?.Dispose();
            c.Assignments?.Close();
            c.Talks?.Close();
            foreach (var device in c.RemoteDevices.Values)
            {
                device.SetConnected(false);
                try { DeviceDisconnected?.Invoke(device); } catch { }
                device.Dispose();
            }
            if (!keepRouteReader) CloseRetiredRoute(c);
            if (replaced) return;
            string fp = c.PeerFingerprintHex;
            if (string.IsNullOrEmpty(fp)) return;
            bool last;
            lock (_lock)
                last = !_connections.Any(other => !ReferenceEquals(other, c)
                    && string.Equals(other.PeerFingerprintHex, fp, StringComparison.OrdinalIgnoreCase));
            if (last)
            {
                try { PeerDropped?.Invoke(fp); } catch { }
            }
        }

        public void Dispose() => Stop();

        private static string Short(string fp) => string.IsNullOrEmpty(fp) ? "?" : fp.Substring(0, Math.Min(8, fp.Length));

        private sealed class LinkPeerConnection
        {
            public LinkAdmission Admission;
            public int RetirementStarted;
            public RekeyWork RouteWork;
            public readonly TaskCompletionSource<IPEndPoint> EndpointLearned = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public IPEndPoint KnownTcpTarget;
            public LinkConnectionLifetime Lifetime;
            public readonly TaskCompletionSource Confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public LinkExposureSnapshot Exposure;
            public IReadOnlyList<RemotePeerDeviceInfo> LatestInventory;
            public LinkAssignmentChannel Assignments;
            /// <summary>Remote Play's talks with this peer, or null when one of the two PCs does not know it.</summary>
            public LinkTalks Talks;
            /// <summary>The device lists that one packet does not hold, both ways.</summary>
            public DeviceListPieces ListPieces;
            public LinkSession DataSession;
            /// <summary>Devices the peer exposes, keyed by their stable link slot (#138 live
            /// device sync). Concurrent: the UDP loop routes + reconciles it, the reaper
            /// iterates it on drop.</summary>
            public System.Collections.Concurrent.ConcurrentDictionary<byte, RemotePeerDevice> RemoteDevices;
            public volatile IPEndPoint PeerUdpEndpoint;
            /// <summary>Set when this connection rides the relay lane: the
            /// peer's 32-byte relay public key. Sends address it, receives
            /// demux by AEAD exactly like UDP.</summary>
            public byte[] RelayPeerKey;
            /// <summary>WHICH relay connection carries this session. A session
            /// established on the listening client must keep using it even
            /// while an outgoing dial runs on the other one.</summary>
            public IrohRelayClient RelayClient;
            /// <summary>Shared punch nonce for the relay-to-direct upgrade,
            /// derived from the session data key so BOTH peers compute it with
            /// no extra exchange.</summary>
            public byte[] PathNonce;
            /// <summary>QPC at establishment. A duplicate session for the same
            /// peer arriving within seconds of this is a simultaneous connect,
            /// resolved by the fingerprint rule rather than by arrival order.</summary>
            public long EstablishedTicks;
            /// <summary>QPC when a punch won and the direct path was taken, but
            /// no sealed datagram has confirmed it yet. Cleared once one
            /// arrives; a path that never confirms is given back to the relay.</summary>
            public long UpgradeProvisionalTicks;
            /// <summary>QPC of the last datagram that arrived over the DIRECT
            /// path. An upgraded session whose direct path goes quiet falls
            /// back to the relay instead of going dark.</summary>
            public long LastDirectTicks;
            /// <summary>QPC of our last PathOffer, so an offer exchange cannot
            /// ping-pong.</summary>
            public long LastOfferTicks;
            /// <summary>Set while an upgrade punch is in flight.</summary>
            public int UpgradeRunning;
            public TcpClient Tcp;
            public string PeerFingerprintHex;
            /// <summary>1 while this peer's version cannot receive the device
            /// list (LinkServer.ListSizeNote).</summary>
            public int ListTooLarge;
            public long LastActivityTicks; // QPC; updated on each verified datagram, read by the reaper
        }
    }
}
