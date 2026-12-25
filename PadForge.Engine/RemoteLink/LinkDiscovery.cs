using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>A PadForge instance found on the local network (issue #138), at
    /// one of the addresses it is heard at.</summary>
    public sealed class DiscoveredPeer
    {
        public string Name { get; init; }
        public IPEndPoint Endpoint { get; init; }
        public string FingerprintHex { get; init; }
        public long LastSeenTicks { get; init; }
    }

    /// <summary>
    /// Zero-config LAN discovery so a layman never types an IP: each instance
    /// announces itself with a small UDP broadcast (its name, link port, and
    /// identity fingerprint) on each of its network cards, and listens for others.
    /// Discovered PCs surface in a "Nearby PCs" list to click. Same-subnet only;
    /// cross-network uses a code.
    ///
    /// A deliberately simple PadForge-to-PadForge beacon, not full mDNS — no
    /// dependency, and the connection itself is still gated by the crypto pairing,
    /// so a forged beacon only puts a name in a list, it can't admit anyone.
    /// </summary>
    public sealed class LinkDiscovery : IDisposable
    {
        public const int DiscoveryPort = 27501;
        private const int AnnounceIntervalMs = 2000;
        private const long StaleAfterMs = 10000;
        private static readonly byte[] Magic = { (byte)'P', (byte)'F', (byte)'L', (byte)'K' };
        private const byte Version = 1;

        private readonly object _lock = new();
        // Keyed by fingerprint hex. A PC is heard in each network it shares with this one, so there
        // is an entry for each of its addresses. The one it was heard at first is in front.
        private readonly Dictionary<string, List<DiscoveredPeer>> _peers = new();
        private readonly Func<long> _nowTicks;
        private readonly long _staleTicks;

        private Socket _socket;
        private Timer _announceTimer;
        private CancellationTokenSource _cts;
        private byte[] _beacon;
        private string _ownFingerprintHex;
        private volatile IPEndPoint[] _announceTo = [new(IPAddress.Broadcast, DiscoveryPort)];
        private int _networksRead;

        /// <summary>Raised (on a background thread) when a PC is found, changes or
        /// falls silent.</summary>
        public event Action PeersChanged;

        public LinkDiscovery(Func<long> nowTicksProvider = null)
        {
            _nowTicks = nowTicksProvider ?? System.Diagnostics.Stopwatch.GetTimestamp;
            _staleTicks = System.Diagnostics.Stopwatch.Frequency * StaleAfterMs / 1000;
        }

        public bool IsRunning { get; private set; }

        public void Start(int linkPort, string displayName, string fingerprintHex)
        {
            if (IsRunning) return;
            _ownFingerprintHex = fingerprintHex ?? "";
            _beacon = BuildBeacon(linkPort, displayName, fingerprintHex);
            _cts = new CancellationTokenSource();

            try
            {
                // Discovery answers on every address, which the test host
                // binds none of (NetworkListenerGate).
                PadForge.Engine.Common.NetworkListenerGate.Enter(IPAddress.Any);
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _socket.EnableBroadcast = true;
                try { _socket.IOControl(unchecked((int)0x9800000C) /* SIO_UDP_CONNRESET */, new byte[4], null); } catch { }
                _socket.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            }
            catch
            {
                // Bind can fail, most obviously when the discovery port is
                // already held. IsRunning is only set below, and both Stop and
                // Dispose gate on it, so a failure here used to strand the
                // socket and the CancellationTokenSource with no reachable
                // path to release them: every retry leaked another pair.
                // Clean up here, then rethrow so the caller still sees the
                // failure rather than a silently dead discovery service.
                try { _socket?.Dispose(); } catch { /* best effort */ }
                _socket = null;
                try { _cts?.Dispose(); } catch { /* best effort */ }
                _cts = null;
                throw;
            }

            IsRunning = true;
            try { NetworkChange.NetworkAddressChanged += OnAddressChanged; }
            catch (NetworkInformationException) { /* the networks stay as the first announcement reads them */ }
            OnAddressChanged(null, EventArgs.Empty);
            _ = ReceiveLoopAsync(_cts.Token);
            _announceTimer = new Timer(_ =>
            {
                PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.LinkAnnounce);
                Announce(to => _socket?.SendTo(_beacon, to));
                DropSilent();
            }, null, 0, AnnounceIntervalMs);
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            try { _cts.Cancel(); } catch { }
            _announceTimer?.Dispose(); _announceTimer = null;
            try { _socket?.Close(); } catch { }
            _cts?.Dispose();
            lock (_lock) _peers.Clear();
        }

        /// <summary>The PCs that can be heard now, each of them once. One that is
        /// heard at several addresses keeps the first for as long as it is heard
        /// there.</summary>
        public IReadOnlyList<DiscoveredPeer> Peers
        {
            get
            {
                long now = _nowTicks();
                lock (_lock)
                    return _peers.Values.Select(heard => heard.Find(p => !IsSilent(p, now))).Where(p => p != null)
                        .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>The PC with this fingerprint at every address it can be heard
        /// at now, the one that <see cref="Peers"/> has first. Empty while it
        /// cannot be heard.</summary>
        public IReadOnlyList<DiscoveredPeer> HeardAt(string fingerprintHex)
        {
            long now = _nowTicks();
            lock (_lock)
                return _peers.TryGetValue(fingerprintHex, out var heard) ? heard.Where(p => !IsSilent(p, now)).ToList() : [];
        }

        private bool IsSilent(DiscoveredPeer peer, long now) => now - peer.LastSeenTicks > _staleTicks;

        /// <summary>Lets go of the PCs, and of the addresses of a PC, that have
        /// been silent for too long and says so. A PC that is turned off sends
        /// nothing that would.</summary>
        internal void DropSilent()
        {
            bool dropped = false;
            long now = _nowTicks();
            lock (_lock)
                foreach (var (fingerprint, heard) in _peers)
                {
                    dropped |= heard.RemoveAll(p => IsSilent(p, now)) > 0;
                    if (heard.Count == 0) _peers.Remove(fingerprint);
                }
            if (!dropped) return;
            // On the timer's thread nothing else catches what a listener throws, and it would end PadForge.
            try { PeersChanged?.Invoke(); }
            catch (Exception e) { PadForge.Engine.SdlDiagLog.WriteLine("Remote Link discovery, a PC fell silent: " + e); }
        }

        // Cap the discovered-peer table, every address of every PC, so a LAN beacon flood (rotating
        // fingerprints) can't grow it without bound; known peers keep refreshing and are never
        // evicted by the cap (#138 F24).
        private const int MaxPeers = 256;
        /// <summary>How many of them one address may hold. A PC announces one
        /// fingerprint, and without this a single program could keep a new PC
        /// off the list.</summary>
        private const int MaxPeersFromOneAddress = 4;

        /// <summary>Sends the beacon into every network this PC is in. A broadcast
        /// to 255.255.255.255 leaves by one network card, the one Windows' routes
        /// prefer, and that can be a cable with no router or a virtual card while
        /// the other PC is on the Wi-Fi. So the beacon goes to the broadcast
        /// address of each card's network as well.</summary>
        internal void Announce(Action<IPEndPoint> send)
        {
            // Reading the cards takes tens of milliseconds, so it waits for a change of the addresses.
            if (Interlocked.Exchange(ref _networksRead, 1) == 0)
            {
                try { _announceTo = BroadcastAddresses(OwnAddresses()).Select(address => new IPEndPoint(address, DiscoveryPort)).ToArray(); }
                catch { Volatile.Write(ref _networksRead, 0); /* a card went away meanwhile: they are read again next time */ }
            }
            foreach (var to in _announceTo)
            {
                try { send(to); }
                catch { /* that card is down, and the others still announce */ }
            }
        }

        /// <summary>An address of this PC came, went or changed.</summary>
        internal void OnAddressChanged(object sender, EventArgs e) => Volatile.Write(ref _networksRead, 0);

        /// <summary>This PC's IPv4 addresses, each with its mask. A test gives its
        /// own.</summary>
        internal Func<IReadOnlyList<(IPAddress Address, IPAddress Mask)>> OwnAddresses { get; init; } = ReadOwnAddresses;

        /// <summary>The addresses of the network cards that are up. One whose state
        /// is unknown counts, since a beacon that gets nowhere does no harm.</summary>
        private static IReadOnlyList<(IPAddress Address, IPAddress Mask)> ReadOwnAddresses()
            => (from card in NetworkInterface.GetAllNetworkInterfaces()
                where card.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown
                    && card.NetworkInterfaceType != NetworkInterfaceType.Loopback
                from own in card.GetIPProperties().UnicastAddresses
                where own.Address.AddressFamily == AddressFamily.InterNetwork
                select (own.Address, own.IPv4Mask)).ToList();

        /// <summary>255.255.255.255 and the broadcast address of each network
        /// these addresses are in, every one once.</summary>
        internal static IPAddress[] BroadcastAddresses(IEnumerable<(IPAddress Address, IPAddress Mask)> own)
            => own.Select(o => BroadcastAddress(o.Address, o.Mask)).Where(address => address != null)
                .Prepend(IPAddress.Broadcast).Distinct().ToArray();

        /// <summary>The address at which every device of a card's network hears a
        /// packet, or null in a network of two addresses (RFC 3021) or one, which
        /// has none.</summary>
        internal static IPAddress BroadcastAddress(IPAddress address, IPAddress mask)
        {
            uint hosts = ~BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
            if (hosts <= 1) return null;
            byte[] bytes = address.GetAddressBytes();
            BinaryPrimitives.WriteUInt32BigEndian(bytes, BinaryPrimitives.ReadUInt32BigEndian(bytes) | hosts);
            return new IPAddress(bytes);
        }

        private async System.Threading.Tasks.Task ReceiveLoopAsync(CancellationToken ct)
        {
            var buf = new byte[512];
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (!ct.IsCancellationRequested)
            {
                SocketReceiveFromResult r;
                try { r = await _socket.ReceiveFromAsync(buf, SocketFlags.None, any, ct); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { continue; }

                Hear(buf.AsSpan(0, r.ReceivedBytes), ((IPEndPoint)r.RemoteEndPoint).Address);
            }
        }

        /// <summary>Takes in what a PC on the network has announced. It is told by
        /// its fingerprint, so one that is heard twice, by both broadcasts on one
        /// card or in two networks, stays one PC. Its beacons are news when they
        /// come from an address for the first time or say something
        /// else.</summary>
        internal void Hear(ReadOnlySpan<byte> beacon, IPAddress from)
        {
            if (!TryParseBeacon(beacon, out int linkPort, out string name, out string fpHex))
                return;
            if (fpHex == _ownFingerprintHex) return; // ignore our own announce

            var peer = new DiscoveredPeer { Name = name, Endpoint = new IPEndPoint(from, linkPort), FingerprintHex = fpHex, LastSeenTicks = _nowTicks() };
            bool changed = false;
            lock (_lock)
            {
                if (!_peers.TryGetValue(fpHex, out var heard)) heard = [];
                int at = heard.FindIndex(p => p.Endpoint.Address.Equals(from));
                if (at >= 0)
                {
                    changed = heard[at].Name != name || heard[at].Endpoint.Port != linkPort;
                    heard[at] = peer;
                }
                else if (_peers.Values.Sum(p => p.Count) < MaxPeers
                    && _peers.Values.Sum(p => p.Count(a => a.Endpoint.Address.Equals(from))) < MaxPeersFromOneAddress)
                {
                    heard.Add(peer);
                    _peers[fpHex] = heard;
                    changed = true;
                }
            }
            if (changed) PeersChanged?.Invoke();
        }

        public void Dispose() => Stop();

        // ── Beacon codec (testable) ─────────────────────────────────────────

        public static byte[] BuildBeacon(int linkPort, string displayName, string fingerprintHex)
        {
            byte[] name = Encoding.UTF8.GetBytes(displayName ?? "");
            if (name.Length > 64) name = name.AsSpan(0, 64).ToArray();
            byte[] fp = (fingerprintHex ?? "").Length > 0 ? Encoding.ASCII.GetBytes(fingerprintHex) : Array.Empty<byte>();
            if (fp.Length > 64) fp = fp.AsSpan(0, 64).ToArray();

            var buf = new byte[4 + 1 + 2 + 1 + fp.Length + 1 + name.Length];
            int o = 0;
            Magic.CopyTo(buf.AsSpan(o)); o += 4;
            buf[o++] = Version;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(o), (ushort)linkPort); o += 2;
            buf[o++] = (byte)fp.Length;
            fp.CopyTo(buf.AsSpan(o)); o += fp.Length;
            buf[o++] = (byte)name.Length;
            name.CopyTo(buf.AsSpan(o));
            return buf;
        }

        public static bool TryParseBeacon(ReadOnlySpan<byte> data, out int linkPort, out string displayName, out string fingerprintHex)
        {
            linkPort = 0; displayName = ""; fingerprintHex = "";
            try
            {
                if (data.Length < 8) return false;
                if (!data.Slice(0, 4).SequenceEqual(Magic)) return false;
                if (data[4] != Version) return false;
                int o = 5;
                linkPort = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(o, 2)); o += 2;
                // Accept only what the builder emits (64-byte caps): a hostile
                // beacon must not plant a 255-byte name in the peers UI list.
                int fpLen = data[o++];
                if (fpLen > 64 || o + fpLen > data.Length) return false;
                fingerprintHex = Encoding.ASCII.GetString(data.Slice(o, fpLen)); o += fpLen;
                int nameLen = data[o++];
                if (nameLen > 64 || o + nameLen > data.Length) return false;
                displayName = Encoding.UTF8.GetString(data.Slice(o, nameLen));
                return true;
            }
            catch { return false; }
        }
    }
}
