using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>
    /// The link's part of Remote Play: the talks about watching a PC on the
    /// session of each connection, and the streams beside it. A stream has
    /// datagrams of its own kind and goes over the direct way alone, never
    /// over a relay.
    ///
    /// Everything here is made by the first stream and gone with the last
    /// one. Without a stream each datagram that arrives costs one comparison.
    /// </summary>
    public sealed partial class LinkServer
    {
        /// <summary>Which capability byte says that a PadForge knows Remote Play, and since which version of it.</summary>
        private const int StreamCapability = 2, StreamVersion = 1;

        /// <summary>A key frame arrives at once and has to fit: 400 KB, or 1.7 MB in 8K at 400 Mbit/s. The size Windows gives is 64 KB. Linux
        /// gives no more than its own limit (net.core.rmem_max).</summary>
        private const int WatchingBuffer = 8 << 20;
        private const int StreamingBuffer = 1 << 20;
        /// <summary>Datagrams that wait beside the picture. When a device blocks for longer, the newest are dropped, as the socket would.</summary>
        private const int MostAside = 256;

        private sealed record StreamEnd(LinkPeerConnection Connection, LinkCarrier Carrier, LinkPacket Received, bool Watching);

        /// <summary>Guards the numbers, the queue and the socket's buffers. Nothing else is locked under it.</summary>
        private readonly object _streamGate = new();
        private bool[] _streamNumbers;                 // the ones that are taken, or null
        private int _lastStreamNumber;
        private StreamEnd[] _streams;                  // by number, or null while no stream runs
        private ChannelWriter<(byte[] Datagram, IPEndPoint From)> _aside;      // null unless this PC watches another one
        private (Socket Socket, int Size)? _receiveBufferBefore, _sendBufferBefore;

        /// <summary>The timers of the talks and streams. A test turns them itself.</summary>
        internal TimeProvider RemotePlayTimers { get; init; } = TimeProvider.System;

        /// <summary>A linked PC asks for something of Remote Play. Called before the first message is given to the
        /// talk, so this sets <see cref="LinkTalk.MessageArrived"/> and <see cref="LinkTalk.Closed"/>. While it is
        /// null, no such request is heard.</summary>
        public Action<LinkTalk> TalkOpened { get; set; }

        /// <summary>Whether a PC is connected now and knows Remote Play.</summary>
        public bool KnowsRemotePlay(string fingerprint) => TryFindTalks(fingerprint, out var talks) && talks != null;

        /// <summary>Begins a talk with a linked PC. The first message is its "ask". Null when that PC is not connected,
        /// or does not know Remote Play. The handlers are set before the first <see cref="LinkTalk.Say"/>.</summary>
        public LinkTalk OpenTalk(string fingerprint) => TryFindTalks(fingerprint, out var talks) ? talks?.Open() : null;

        /// <summary>False when that PC is not connected. The talks are null when it does not know Remote Play.</summary>
        internal bool TryFindTalks(string fingerprint, out LinkTalks talks)
        {
            LinkPeerConnection connection;
            lock (_lock)
                connection = _connections.FirstOrDefault(c => string.Equals(c.PeerFingerprintHex, fingerprint, StringComparison.OrdinalIgnoreCase));
            talks = connection?.Talks;
            return connection != null;
        }

        private static bool KnowsStreams(byte[] capabilities)
            => capabilities != null && capabilities.Length > StreamCapability && capabilities[StreamCapability] >= StreamVersion;

        /// <summary>Null when one of the two PCs does not know Remote Play, so nothing of it is ever sent to an older one.</summary>
        private LinkTalks MakeTalks(LinkPeerConnection connection, LinkConnectionResult result)
            => KnowsStreams(_caps) && KnowsStreams(result.PeerCapabilities)
                ? new LinkTalks(new StreamHost(this, connection, result.DataKey), () => TalkOpened) : null;

        /// <summary>Hands one datagram of a stream to the stream it belongs to. No lock of a connection is taken here.</summary>
        private void OnStreamDatagram(ReadOnlySpan<byte> datagram, IPEndPoint from)
        {
            try
            {
                if (Volatile.Read(ref _streams) is not { } streams || datagram.Length < LinkSession.HeaderSize) return;
                if (Volatile.Read(ref streams[datagram[1]]) is not { } stream || !stream.Carrier.Open(datagram, out var packet)) return;
                Interlocked.Increment(ref DiagDatagramsOpened);
                // It is sealed under a key that only this peer has, so it proves as much as one of the session's.
                // On a full line several keepalives in a row can get lost.
                var c = stream.Connection;
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref c.LastActivityTicks, now);
                if (from.Equals(c.PeerUdpEndpoint)) Interlocked.Exchange(ref c.LastDirectTicks, now);
                stream.Received(packet);
            }
            catch (Exception ex) { DiagLastError = "stream: " + ex.GetType().Name + " " + ex.Message; }
        }

        /// <summary>Reads what the receive loop puts aside while this PC watches another one.</summary>
        private async Task RouteAsideAsync(ChannelReader<(byte[] Datagram, IPEndPoint From)> aside)
        {
            await foreach (var (datagram, from) in aside.ReadAllAsync().ConfigureAwait(false))
            {
                try { RouteDatagram(datagram, from); }
                catch (Exception ex) { DiagLastError = "aside: " + ex.GetType().Name + " " + ex.Message; }
            }
        }

        private int TakeStreamNumber()
        {
            lock (_streamGate)
            {
                _streamNumbers ??= new bool[256];
                // The next one after the last, so a late datagram of an old stream does not meet a new one.
                for (int i = 0; i < 256; i++)
                {
                    int number = _lastStreamNumber = (_lastStreamNumber + 1) % 256;
                    if (_streamNumbers[number]) continue;
                    _streamNumbers[number] = true;
                    return number;
                }
                return -1;
            }
        }

        private void AttachStream(int number, StreamEnd stream)
        {
            lock (_streamGate)
            {
                var streams = _streams ?? new StreamEnd[256];
                Volatile.Write(ref streams[number], stream);
                Volatile.Write(ref _streams, streams);
                FitTheSocket(streams);
            }
        }

        private void GiveBackStreamNumber(int number)
        {
            lock (_streamGate)
            {
                if (_streams is { } streams)
                {
                    Volatile.Write(ref streams[number], null);
                    if (Array.TrueForAll(streams, stream => stream == null)) Volatile.Write(ref _streams, null);
                    FitTheSocket(_streams ?? streams);
                }
                if (_streamNumbers == null) return;
                _streamNumbers[number] = false;
                if (Array.TrueForAll(_streamNumbers, taken => !taken)) _streamNumbers = null;
            }
        }

        /// <summary>Large buffers and the queue for the rest while a stream runs, and what was there before when the last one ends.</summary>
        private void FitTheSocket(StreamEnd[] streams)
        {
            bool watching = Array.Exists(streams, stream => stream is { Watching: true });
            bool streaming = Array.Exists(streams, stream => stream is { Watching: false });
            FitBuffer(ref _receiveBufferBefore, watching, WatchingBuffer, socket => socket.ReceiveBufferSize, (socket, size) => socket.ReceiveBufferSize = size);
            FitBuffer(ref _sendBufferBefore, streaming, StreamingBuffer, socket => socket.SendBufferSize, (socket, size) => socket.SendBufferSize = size);
            if (watching == (_aside != null)) return;
            if (watching)
            {
                var aside = Channel.CreateBounded<(byte[], IPEndPoint)>(new BoundedChannelOptions(MostAside) { SingleReader = true });
                _ = Task.Run(() => RouteAsideAsync(aside.Reader));
                Volatile.Write(ref _aside, aside.Writer);
            }
            else
            {
                // What still waits is read beside the receive loop for a moment, as a relay's datagrams are.
                var aside = _aside;
                Volatile.Write(ref _aside, null);
                aside.TryComplete();
            }
        }

        private void FitBuffer(ref (Socket Socket, int Size)? before, bool large, int size, Func<Socket, int> read, Action<Socket, int> write)
        {
            if (large == before.HasValue) return;
            try
            {
                if (before is { } was)
                {
                    before = null;
                    write(was.Socket, was.Size);
                }
                else if (_udp is { } socket && read(socket) is var now && now < size)
                {
                    before = (socket, now);
                    write(socket, size);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }       // the server stopped, and the socket with it
        }

        /// <summary>One connection as Remote Play sees it.</summary>
        private sealed class StreamHost(LinkServer server, LinkPeerConnection connection, byte[] dataKey) : ILinkHost
        {
            private sealed record DirectWay(IPEndPoint EndPoint, SocketAddress Address);
            private volatile DirectWay _way;

            public string PeerFingerprint => connection.PeerFingerprintHex;
            public byte[] DataKey => dataKey;
            public long Now => MediaClock.Now;
            public TimeProvider Timers => server.RemotePlayTimers;
            public void OnPool(Action call) => ThreadPool.UnsafeQueueUserWorkItem(static c => c(), call, false);

            /// <summary>A way that a punch found counts when a sealed datagram has come over it. Before that a replayed
            /// probe could have named it (MaintainPaths). Without a relay there is no other way.</summary>
            public bool IsDirect => connection.PeerUdpEndpoint != null
                && (connection.RelayPeerKey == null || Interlocked.Read(ref connection.LastDirectTicks) != 0);

            public void SendTalk(byte[] message)
            {
                try { connection.Lifetime.Send(LinkMessageType.RemotePlay, 0, message); }
                catch (Exception ex) { server.DiagLastError = "talk: " + ex.Message; }
            }

            /// <summary>Never through SendSealed, which falls back to the relay. A picture there would stand in front of
            /// the controllers, the rumble and the very offers that end the relayed state.</summary>
            public bool SendStream(ReadOnlySpan<byte> datagram)
            {
                var ep = connection.PeerUdpEndpoint;
                var socket = server._udp;
                if (ep == null || socket == null) return false;
                if (PadForge.Engine.Common.OutboundNetworkGate.Refuses(ep.Address)) return false;
                var way = _way;
                if (!ReferenceEquals(way?.EndPoint, ep)) _way = way = new DirectWay(ep, ep.Serialize());
                try { socket.SendTo(datagram, SocketFlags.None, way.Address); return true; }
                catch (SocketException) { return false; }
                catch (ObjectDisposedException) { return false; }
            }

            public void OfferPath() => server.SendPathOffer(connection);
            public int TakeNumber() => server.TakeStreamNumber();
            public void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching)
                => server.AttachStream(number, new StreamEnd(connection, carrier, received, watching));
            public void GiveBack(int number) => server.GiveBackStreamNumber(number);
        }
    }
}
