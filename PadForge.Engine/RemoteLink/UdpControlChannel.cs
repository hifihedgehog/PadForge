using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>The unreliable datagram path the ARQ runs over. A real
    /// implementation sends on the punched UDP socket to the peer endpoint and
    /// feeds inbound control datagrams to the channel's handler; the tests use
    /// an in-process pair with loss and reorder. Keeping this abstract is what
    /// makes the reliable channel deterministically testable without sockets.</summary>
    public interface IDatagramTransport
    {
        Task SendAsync(byte[] datagram, CancellationToken ct);
        /// <summary>Set by the channel so the owner's receive loop can hand it
        /// inbound control datagrams.</summary>
        Action<byte[]> OnDatagram { get; set; }
    }

    /// <summary>
    /// <see cref="ILinkControlChannel"/> over an unreliable datagram transport
    /// (#294 step 2): a small stop-and-wait-per-message ARQ that gives the
    /// handshake the reliable, ordered, framed duplex channel it already has
    /// over TCP. The existing in-memory channel contract (LinkConnectionTests'
    /// MemChannel) defines the semantics this must satisfy, so the same
    /// LinkConnection handshake runs unmodified over the punched path.
    ///
    /// Wire (all datagrams carry a one-byte tag so they demux from LinkSession
    /// data datagrams on the shared socket; LinkSession's first byte is
    /// (type &lt;&lt; 4)|epoch with type 1..7, never 0xC0/0xC1):
    ///   DATA: 0xC0 | u32 channelId (BE) | u32 seq (BE) | payload
    ///   ACK:  0xC1 | u32 channelId (BE) | u32 seq (BE)
    ///
    /// The channel id (derived from the punch nonce, unique per connection
    /// attempt) scopes sequences to THIS channel instance, so a delayed
    /// datagram from a previous connection on the same endpoint pair can never
    /// ACK or occupy a fresh channel's sequence space.
    ///
    /// Each direction has an independent monotonic sequence. The sender holds a
    /// message until its ACK arrives, retransmitting on a timer; the receiver
    /// ACKs every DATA and delivers each seq exactly once, in order. The whole
    /// inbound path runs under one lock so the channel is correct even when the
    /// transport delivers callbacks concurrently. Small and rare traffic (a
    /// handshake plus device lists), so stop-and-wait's one in-flight message
    /// per direction is ample and keeps the logic auditable.
    ///
    /// LEAVING: UDP says nothing when the other side goes, and a person can take
    /// two minutes for an answer, so the channel finds it out in two ways. A side
    /// that leaves sends an empty DATA (<see cref="Leave"/>). A version that does
    /// not know it reads it as a bad message, and ends the call as well. And each
    /// side sends its last confirmed DATA again every two seconds, which every
    /// version confirms again while its channel stands, even one whose queue is
    /// full. After fifteen seconds without a datagram the other side counts as gone.
    /// Another call that waits for this one does not wait that long: it has the
    /// other side asked at once (<see cref="AnswersAsync"/>), and its own when its
    /// turn has come.
    ///
    /// A channel that is done delivers nothing more and still ACKs, for as long as
    /// its owner feeds it, so a side whose last ACK was lost gets it again.
    ///
    /// FAILURE CONTRACT: a send that is canceled or faults mid-flight leaves
    /// the peer's expected sequence unknowable, so the channel POISONS itself
    /// (all later operations throw). That matches how the handshake uses it: a
    /// canceled handshake abandons the connection attempt outright, exactly as
    /// a TCP connection is abandoned after a canceled write.
    /// </summary>
    public sealed class UdpControlChannel : ILinkControlChannel, IDisposable
    {
        public const byte TagData = 0xC0;
        public const byte TagAck = 0xC1;
        internal const int HeaderLen = 9; // tag + channelId + seq
        /// <summary>Inbound messages queued but not yet read. Beyond this the
        /// receiver stops ACKing (the peer retransmits), bounding memory
        /// against a flooding peer.</summary>
        private const int MaxQueuedMessages = 64;
        /// <summary>All that one channel takes. A handshake has four messages, and
        /// a list at most 255 pieces.</summary>
        private const int MaxMessages = 1024;
        /// <summary>How often <see cref="AnswersAsync"/> asks, once for each
        /// retransmit time. That makes two seconds.</summary>
        private const int AsksForAnAnswer = 7;

        private readonly IDatagramTransport _transport;
        private readonly TimeSpan _retransmit;
        private readonly int _maxMessage;
        private readonly uint _channelId;

        // Send side (one in-flight message at a time, per direction).
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private uint _sendSeq;
        private TaskCompletionSource<bool> _ackTcs;
        private uint _awaitingAck;

        // Receive side: in-order delivery queue + dedup of the next expected
        // seq. Bounded so a peer cannot grow memory without us reading.
        private readonly Channel<byte[]> _delivered = Channel.CreateBounded<byte[]>(MaxQueuedMessages);
        /// <summary>A hash of each message the other side has sent, by its seq. The
        /// next one's seq is their count. The next call of the same two PCs has the
        /// same channel id, and its first message must not be confirmed for the
        /// one this channel had.</summary>
        private readonly List<int> _had = new();
        private readonly object _recvLock = new();
        private volatile bool _dead;

        // Whether the other side is still there.
        private volatile bool _left;
        private bool _leftByWord, _saidSo;
        private byte[] _confirmed;      // the last DATA the other side has confirmed
        private long _unansweredSince;  // Environment.TickCount64, 0 while nothing waits for an answer
        private Timer _watch;           // from the first send to the end of the channel

        /// <summary>How often a side asks for an answer. A test sets its own, and
        /// the next one.</summary>
        internal TimeSpan AskAgainAfter { get; init; } = TimeSpan.FromSeconds(2);
        /// <summary>How long the other side may say nothing.</summary>
        internal TimeSpan SilenceLimit { get; init; } = TimeSpan.FromSeconds(15);

        /// <param name="channelId">Per-connection id scoping the sequence space
        /// (derive from the punch nonce so both sides agree and stale traffic
        /// from an earlier attempt is rejected).</param>
        public UdpControlChannel(IDatagramTransport transport, TimeSpan? retransmit = null,
            int maxMessage = 60_000, uint channelId = 0)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _retransmit = retransmit ?? TimeSpan.FromMilliseconds(300);
            // Cap under the IPv4 UDP payload limit (65,507) with header room,
            // so an accepted message can always actually be sent.
            _maxMessage = Math.Min(maxMessage, 65_000);
            _channelId = channelId;
            _transport.OnDatagram = OnDatagram;
        }

        public bool SendsDatagrams => true;

        public bool OtherSideLeft => _left;

        /// <summary>Whether it stopped answering, without a word that it
        /// leaves.</summary>
        internal bool WentSilent => _left && !_leftByWord;

        /// <summary>A stable channel id from a shared punch nonce (first four
        /// bytes, big-endian), so both peers compute the same value.</summary>
        public static uint ChannelIdFromNonce(byte[] nonce)
            => nonce != null && nonce.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(nonce) : 0u;

        /// <param name="message">An empty one says that this side leaves, and
        /// waits for the other side to confirm it.</param>
        public async Task SendAsync(byte[] message, CancellationToken ct)
        {
            if (_dead || _left) throw Ended();
            if (message.Length > _maxMessage) throw new LinkConnectionException("Control message too large.");
            // One outstanding message per direction: the next SendAsync waits
            // for the current one's ACK, which is what makes the receiver's
            // single-expected-seq dedup correct.
            await _sendGate.WaitAsync(ct).ConfigureAwait(false);
            bool acked = false;
            try
            {
                if (_dead || _left) throw Ended();
                uint seq = _sendSeq;
                byte[] dg = Data(seq, message);

                var ackTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_recvLock)
                {
                    _ackTcs = ackTcs;
                    _awaitingAck = seq;
                    if (message.Length == 0) _saidSo = true;
                    if (!_dead) _watch ??= new Timer(_ => Watch(), null, AskAgainAfter, AskAgainAfter);
                }

                while (!ct.IsCancellationRequested && !_dead)
                {
                    await AskAsync(dg, ct).ConfigureAwait(false);
                    using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timer.CancelAfter(_retransmit);
                    try
                    {
                        acked = await ackTcs.Task.WaitAsync(timer.Token).ConfigureAwait(false);
                        if (acked)
                        {
                            lock (_recvLock) { _sendSeq = seq + 1; _confirmed = dg; }
                            return;
                        }
                        // The TCS only ever completes true or canceled; a
                        // false result cannot occur, but fall through safely.
                        break;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_dead)
                    {
                        // retransmit timeout: loop and resend the same seq
                    }
                    catch (OperationCanceledException)
                    {
                        break; // caller cancel or dispose: poisoned below
                    }
                }
                if (_dead) throw Ended();
                ct.ThrowIfCancellationRequested();
                throw new LinkConnectionException("Control channel send failed.");
            }
            finally
            {
                lock (_recvLock) { _ackTcs = null; }
                if (!acked)
                {
                    // A message may or may not have reached the peer; the
                    // shared sequence state is unknowable. Poison the channel
                    // rather than silently desynchronize (adversarial review
                    // finding 12: a burned sequence turned every later send
                    // into an ACKed-but-dropped silent loss).
                    Poison();
                }
                _sendGate.Release();
            }
        }

        public async Task<byte[]> ReceiveAsync(CancellationToken ct)
        {
            try { return await _delivered.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (ChannelClosedException) { throw Ended(); }
        }

        private LinkConnectionException Ended() => new(_leftByWord ? "The other PC ended the call."
            : _left ? "The other PC no longer answers." : "Control channel is closed.");

        private byte[] Data(uint seq, byte[] message)
        {
            var dg = new byte[HeaderLen + message.Length];
            dg[0] = TagData;
            BinaryPrimitives.WriteUInt32BigEndian(dg.AsSpan(1), _channelId);
            BinaryPrimitives.WriteUInt32BigEndian(dg.AsSpan(5), seq);
            message.CopyTo(dg, HeaderLen);
            return dg;
        }

        /// <summary>Sends a DATA, which the other side has to answer.</summary>
        private Task AskAsync(byte[] dg, CancellationToken ct)
        {
            Interlocked.CompareExchange(ref _unansweredSince, Environment.TickCount64, 0);
            return _transport.SendAsync(dg, ct);
        }

        private void Watch()
        {
            long since = Interlocked.Read(ref _unansweredSince);
            if (since != 0 && Environment.TickCount64 - since >= SilenceLimit.TotalMilliseconds)
            {
                _left = true;
                Poison();
                return;
            }
            byte[] again;
            lock (_recvLock) again = _confirmed;
            if (again != null) _ = AskAsync(again, CancellationToken.None);
        }

        /// <summary>Asks the other side now whether it is still there. One that
        /// says nothing to seven asks in two seconds counts as gone, and the
        /// channel ends as it does after <see cref="SilenceLimit"/>. One that
        /// answers with the word that it leaves was there, and
        /// <see cref="OtherSideLeft"/> tells. A channel that is done, or that the
        /// other side has confirmed nothing on yet, asks nothing.</summary>
        internal async Task<bool> AnswersAsync()
        {
            for (int asked = 0; asked < AsksForAnAnswer; asked++)
            {
                byte[] again;
                lock (_recvLock) again = _confirmed;
                if (_dead || again == null) return !_left;
                await AskAsync(again, CancellationToken.None).ConfigureAwait(false);
                await Task.Delay(_retransmit).ConfigureAwait(false);
                if (Interlocked.Read(ref _unansweredSince) == 0) return true;
            }
            if (_dead) return !_left;
            _left = true;
            Poison();
            return false;
        }

        /// <summary>Tells the other side that this one leaves, and waits for no
        /// answer. It works on a channel that is done, as long as its socket is
        /// open.</summary>
        internal void Leave()
        {
            uint seq;
            bool onItsWay;
            lock (_recvLock)
            {
                if (_left || _saidSo) return;
                _saidSo = true;
                onItsWay = _ackTcs != null;
                seq = onItsWay ? _awaitingAck : _sendSeq;
            }
            for (int copy = 0; copy < 3; copy++)
            {
                _ = _transport.SendAsync(Data(seq, []), CancellationToken.None);
                // The message on its way can have arrived, and then the next number counts.
                if (onItsWay) _ = _transport.SendAsync(Data(seq + 1, []), CancellationToken.None);
            }
        }

        /// <summary>Feeds one inbound control datagram from the owner's receive
        /// loop. Ignores anything without a control tag or with another
        /// channel's id. The whole path is serialized under one lock so
        /// concurrent transport callbacks cannot lose or reorder messages
        /// (adversarial review findings 10/11).</summary>
        public void OnDatagram(byte[] dg)
        {
            if (dg == null || dg.Length < HeaderLen) return;
            byte tag = dg[0];
            if (tag != TagData && tag != TagAck) return;
            uint chan = BinaryPrimitives.ReadUInt32BigEndian(dg.AsSpan(1));
            if (chan != _channelId) return; // stale traffic from an earlier attempt
            uint seq = BinaryPrimitives.ReadUInt32BigEndian(dg.AsSpan(5));
            Interlocked.Exchange(ref _unansweredSince, 0);

            if (tag == TagAck)
            {
                TaskCompletionSource<bool> tcs = null;
                lock (_recvLock)
                    if (_ackTcs != null && seq == _awaitingAck) tcs = _ackTcs;
                tcs?.TrySetResult(true);
                return;
            }

            // Oversized DATA is a protocol violation; drop without ACK.
            if (dg.Length - HeaderLen > _maxMessage) return;

            bool ack = false, leaves = false;
            lock (_recvLock)
            {
                if (seq == _had.Count && seq < MaxMessages)
                {
                    leaves = dg.Length == HeaderLen && !_dead;
                    // Queue first, advance only on success: a full queue means
                    // no ACK, so the peer retransmits later instead of the
                    // message vanishing (finding 17's bound). A channel that is
                    // done has nobody to queue for.
                    if (leaves || _dead || _delivered.Writer.TryWrite(dg.AsSpan(HeaderLen).ToArray()))
                    {
                        _had.Add(HashOf(dg));
                        ack = true;
                    }
                }
                else if (seq < _had.Count)
                {
                    // Already delivered: re-ACK so the retransmitting sender
                    // stops. Never re-deliver.
                    ack = _had[(int)seq] == HashOf(dg);
                }
                // seq beyond expected cannot happen under stop-and-wait (the
                // peer holds its next message until this one's ACK arrives);
                // drop without ACK.
                if (leaves) _leftByWord = _left = true;
            }
            if (ack)
            {
                var ackDg = new byte[HeaderLen];
                ackDg[0] = TagAck;
                BinaryPrimitives.WriteUInt32BigEndian(ackDg.AsSpan(1), _channelId);
                BinaryPrimitives.WriteUInt32BigEndian(ackDg.AsSpan(5), seq);
                _ = _transport.SendAsync(ackDg, CancellationToken.None);
            }
            // What came before it stays there to read.
            if (leaves) Poison();
        }

        private static int HashOf(byte[] dg)
        {
            var hash = new HashCode();
            hash.AddBytes(dg.AsSpan(HeaderLen));
            return hash.ToHashCode();
        }

        /// <summary>True when a datagram's first byte is a control tag (so a
        /// shared receive loop can split control from LinkSession data).</summary>
        public static bool IsControlDatagram(ReadOnlySpan<byte> dg)
            => dg.Length >= 1 && (dg[0] == TagData || dg[0] == TagAck);

        private void Poison()
        {
            _dead = true;
            _delivered.Writer.TryComplete();
            TaskCompletionSource<bool> tcs;
            Timer watch;
            lock (_recvLock) { tcs = _ackTcs; watch = _watch; _watch = null; }
            watch?.Dispose();
            tcs?.TrySetCanceled();
        }

        public void Dispose() => Poison();
    }
}
