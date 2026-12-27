using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>A reliable, ordered, message-framed duplex channel (the TCP control
    /// path). The in-memory implementation in tests and the TCP socket adapter both
    /// satisfy it, so the connection orchestration is transport-agnostic and
    /// deterministically testable.</summary>
    public interface ILinkControlChannel
    {
        Task SendAsync(byte[] message, CancellationToken ct);
        Task<byte[]> ReceiveAsync(CancellationToken ct);

        /// <summary>Whether each message is one datagram. The network cuts up
        /// a long one, and some routers pass no part of it on.</summary>
        bool SendsDatagrams => false;

        /// <summary>Whether the other side has left. What it sent before that is
        /// still there to read.</summary>
        bool OtherSideLeft => false;
    }

    /// <summary>What a first-contact peer presents for the human grant.</summary>
    public sealed class PendingPairing
    {
        public string Sas { get; init; }
        public string PeerFingerprintHex { get; init; }
        /// <summary>Canceled when the call ends while its question is still open:
        /// the other PC said no, hung up or is gone, or this PC took another call of
        /// it. No answer has an effect then, so the question can close.</summary>
        public CancellationToken Over { get; init; }
    }

    /// <summary>The human's pairing decision: approve, and whether to restrict the
    /// peer to gamepad-only output. Implicitly converts from bool so a simple
    /// auto-approve callback (<c>_ => true</c>) still works.</summary>
    public sealed class PairingApproval
    {
        public bool Approved { get; init; }
        public bool GamepadOnly { get; init; }
        public bool AllowRemoteAssignments { get; init; }
        public static implicit operator PairingApproval(bool approved) => new() { Approved = approved };
    }

    /// <summary>Result of a completed control handshake: the data key for the UDP
    /// LinkSession, plus the RemotePeerDevices the peer exposed.</summary>
    public sealed class LinkConnectionResult
    {
        public byte[] DataKey { get; init; }
        internal byte[] PeerPublicKey { get; init; }
        internal LinkAdmission Admission { get; init; }
        public bool IsInitiator { get; init; }
        public byte[] PeerFingerprint { get; init; }
        public string PeerFingerprintHex { get; init; }
        public IReadOnlyList<RemotePeerDevice> RemoteDevices { get; init; }

        /// <summary>The peer's own list carried the metadata extension, so
        /// it runs 3.6.0 or later and reads a device list datagram up to the
        /// UDP limit (LinkConnection.MaxListPayload). An older peer reads
        /// into 4 KB and parses the basic records only.</summary>
        internal bool PeerReadsFullLists { get; init; }

        /// <summary>What the peer's PadForge can do beyond the first version,
        /// one byte for each thing (LinkServer.StreamCapability,
        /// DeviceListPieces.Capability), and its clock behind them.</summary>
        internal byte[] PeerCapabilities { get; init; }
    }

    /// <summary>Raised to abort a connection that failed authentication, approval, or framing.</summary>
    public sealed class LinkConnectionException : Exception
    {
        public LinkConnectionException(string message) : base(message) { }
    }

    /// <summary>
    /// Orchestrates one Remote Link connection over a control channel (issue #138):
    /// run the pairing handshake, gate first-contact on an explicit approval, derive
    /// separate control/data keys, exchange exposed-device lists under the control
    /// key, and hand back the data key + the peer's devices. Raw sockets are a thin
    /// adapter over <see cref="ILinkControlChannel"/>; this logic is transport-free.
    /// </summary>
    public static class LinkConnection
    {
        private static readonly byte[] ControlInfo = Encoding.ASCII.GetBytes("padforge-link v1 control");
        private static readonly byte[] DataInfo = Encoding.ASCII.GetBytes("padforge-link v1 data");
        private const byte CtrlDeviceList = 1;
        private const byte CtrlDeviceListPiece = 2; // one of the messages of a long list (DeviceListPieces)

        /// <summary>Where a PC's clock stands in its capabilities, in milliseconds
        /// of Unix time. A version that does not know it reads the bytes before it
        /// alone.</summary>
        private const int ClockAt = 4;

        internal static byte[] WithClock(byte[] capabilities, DateTimeOffset now)
        {
            var told = new byte[ClockAt + sizeof(long)];
            capabilities.AsSpan(0, Math.Min(capabilities.Length, ClockAt)).CopyTo(told);
            BinaryPrimitives.WriteInt64LittleEndian(told.AsSpan(ClockAt), now.ToUnixTimeMilliseconds());
            return told;
        }

        /// <summary>By how much the other PC's clock is ahead of this one's, zero
        /// when it tells none. What passes between the two looks at a clock comes
        /// off, so the result is that much too small and never too large.</summary>
        internal static TimeSpan AheadOf(byte[] capabilities, DateTimeOffset now)
        {
            if (capabilities is not { Length: >= ClockAt + sizeof(long) }) return TimeSpan.Zero;
            long ahead = BinaryPrimitives.ReadInt64LittleEndian(capabilities.AsSpan(ClockAt)) - now.ToUnixTimeMilliseconds();
            const long hour = 3_600_000;
            return TimeSpan.FromMilliseconds(Math.Clamp(ahead, -hour, hour));
        }

        public static Task<LinkConnectionResult> RunInitiatorAsync(
            ILinkControlChannel channel, PeerIdentity identity, PeerTrustStore trust,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, byte[] capabilities,
            Func<PendingPairing, PairingApproval> approve, string nowUtc, CancellationToken ct = default)
            => RunAsync(true, channel, identity, trust, exposeLocal, capabilities, approve, nowUtc, ct);

        /// <param name="exchangeTime">How long the other PC may take to exchange
        /// keys. Null is what the exposed list was prepared with, or as long as
        /// <paramref name="ct"/> gives.</param>
        public static Task<LinkConnectionResult> RunResponderAsync(
            ILinkControlChannel channel, PeerIdentity identity, PeerTrustStore trust,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, byte[] capabilities,
            Func<PendingPairing, PairingApproval> approve, string nowUtc, CancellationToken ct = default,
            TimeSpan? exchangeTime = null)
            => RunAsync(false, channel, identity, trust, exposeLocal, capabilities, approve, nowUtc, ct, exchangeTime);

        private static async Task<LinkConnectionResult> RunAsync(
            bool isInitiator, ILinkControlChannel channel, PeerIdentity identity, PeerTrustStore trust,
            IReadOnlyList<RemotePeerDeviceInfo> exposeLocal, byte[] capabilities,
            Func<PendingPairing, PairingApproval> approve, string nowUtc, CancellationToken ct, TimeSpan? exchangeTime = null)
        {
            var snapshot = exposeLocal as LinkExposureSnapshot;
            var admission = snapshot?.AdmissionFactory?.Invoke(ct);
            bool transferred = false;
            if (admission != null) ct = admission.Token;
            // UDP does not tell the other side that this one has gone, so the
            // channel does. A TCP connection closes.
            var datagrams = channel as UdpControlChannel;
            if (admission != null && datagrams != null) admission.Answers = datagrams.AnswersAsync;
            try
            {
            // Remote Link going off closes the socket right after it has canceled.
            using var leaving = ct.Register(() => datagrams?.Leave());
            capabilities ??= Array.Empty<byte>();
            var clock = snapshot?.Clock;
            var hs = new LinkHandshake(identity, clock != null ? WithClock(capabilities, clock()) : capabilities, isInitiator);

            // ── Authenticated key exchange over the reliable channel ──
            using (var exchange = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if ((exchangeTime ?? snapshot?.ExchangeTime) is { } time) exchange.CancelAfter(time);
                try
                {
                    if (isInitiator)
                    {
                        await channel.SendAsync(hs.StartCommit(), exchange.Token);
                        byte[] revealR = await channel.ReceiveAsync(exchange.Token);
                        await channel.SendAsync(hs.OnResponderReveal(revealR), exchange.Token);
                        byte[] confirm = await channel.ReceiveAsync(exchange.Token);
                        hs.OnResponderConfirm(confirm);
                    }
                    else
                    {
                        byte[] commit = await channel.ReceiveAsync(exchange.Token);
                        await channel.SendAsync(hs.OnInitiatorCommit(commit), exchange.Token);
                        byte[] revealI = await channel.ReceiveAsync(exchange.Token);
                        await channel.SendAsync(hs.OnInitiatorReveal(revealI), exchange.Token);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new LinkConnectionException("The other PC did not exchange keys in time.");
                }
            }

            HandshakeResult result = hs.Result
                ?? throw new LinkConnectionException("Handshake did not complete.");

            if (snapshot != null) snapshot.Peer = new(result.PeerFingerprint, System.Diagnostics.Stopwatch.GetTimestamp(),
                clock != null ? AheadOf(result.PeerCapabilities, clock()) : TimeSpan.Zero);

            // A session reset continues an existing pairing and cannot select another peer.
            if (snapshot?.Reconnect != null && !snapshot.Reconnect.Allows(result.PeerStaticPublicKey))
                throw new LinkConnectionException("The reconnect is no longer authorized for this peer.");

            string fingerprint = Convert.ToHexString(result.PeerFingerprint);
            if (admission != null)
            {
                bool behind = await admission.BindAsync(fingerprint, isInitiator,
                    isInitiator == (identity.Fingerprint.AsSpan().SequenceCompareTo(result.PeerFingerprint) < 0)).ConfigureAwait(false);
                // The other side can have turned this call away while it stood
                // behind another one with the same PC. Over UDP its word of that
                // can be late or lost, so it is asked.
                if (behind)
                {
                    if (datagrams != null) await datagrams.AnswersAsync().WaitAsync(ct).ConfigureAwait(false);
                    if (channel.OtherSideLeft) throw new LinkConnectionException(OtherSideEnded);
                }
            }

            void UpdateTrust(Action update)
            {
                if (admission == null) update();
                else if (!admission.TryRun(update)) throw new LinkConnectionException("Connection admission was canceled.");
            }

            // ── Separate control + data keys from the one session secret ──
            byte[] controlKey = PeerCrypto.DeriveKey(result.SessionKey, salt: null, ControlInfo);
            byte[] dataKey = PeerCrypto.DeriveKey(result.SessionKey, salt: null, DataInfo);
            // One session per side: its send salt pairs with the peer's recv salt and
            // vice versa, so the same object seals outbound and opens inbound.
            var control = new LinkSession(controlKey, isInitiator);

            // ── Admission: an unknown key always needs an explicit grant ──
            PairingApproval approval = null;
            Task<byte[]> peerList = null;
            if (trust.Decide(result.PeerStaticPublicKey) == TrustDecision.FirstContact)
            {
                // Read from here on, since a TCP connection shows that the other
                // side has left only once everything it sent has been read.
                peerList = ReceiveDeviceListAsync(channel, control, ct);
                _ = peerList.ContinueWith(ended => ended.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                approval = await AskAsync(channel, peerList, approve, result, ct);
                // The peer can have been revoked while the question was open, or
                // another call of it has taken this one's place.
                UpdateTrust(() => { });
                if (peerList.IsFaulted) await peerList;
                if (peerList.IsCompleted && channel.OtherSideLeft) throw new LinkConnectionException(OtherSideEnded);
                if (!approval.Approved)
                {
                    if (datagrams != null) await RefuseAsync(datagrams, snapshot, ct);
                    throw new LinkConnectionException("Pairing rejected by the user.");
                }
            }
            // KnownAutoSelect / KnownManual: already pinned, the signature proved possession.

            // ── Exchange exposed-device lists (sealed). Send then receive: both
            //    sides write first, so a buffered channel never deadlocks. ──
            byte[] listPayload = EncodeDeviceList(exposeLocal ?? Array.Empty<RemotePeerDeviceInfo>());
            byte[][] pieces = channel.SendsDatagrams && DeviceListPieces.ReadBy(result.PeerCapabilities)
                ? DeviceListPieces.Cut(listPayload, 1) : null;
            foreach (byte[] message in pieces ?? new[] { listPayload })
            {
                byte[] localSealed = control.Seal(LinkMessageType.Input,
                    pieces != null ? CtrlDeviceListPiece : CtrlDeviceList, 0, message);
                // A failed write can still reach the peer and let it publish this session.
                snapshot?.HandshakeProgress?.MarkInventorySendStarted();
                await channel.SendAsync(localSealed, ct);
            }

            byte[] peerListPayload = await (peerList ?? ReceiveDeviceListAsync(channel, control, ct));

            string peerFpHex = Convert.ToHexString(result.PeerFingerprint);
            List<RemotePeerDeviceInfo> peerInfos;
            string peerMachineName = null;
            bool peerReadsFullLists;
            try { peerInfos = DecodeDeviceList(peerListPayload, out peerMachineName, out peerReadsFullLists); }
            catch { throw new LinkConnectionException("Malformed device-list payload."); }

            // Both sides said yes. The peer sends its list only after its own
            // yes, so a pairing is pinned here and no sooner: when the other
            // side says no, closes the question or goes away, this side keeps
            // nothing, and the next try asks both again.
            if (approval != null)
            {
                // The peer can have said yes and left while the question was still
                // open here. Its list is there then, and it has pinned nothing.
                if (channel.OtherSideLeft) throw new LinkConnectionException(OtherSideEnded);
                UpdateTrust(() => trust.Grant(result.PeerStaticPublicKey, name: "", pairedUtc: nowUtc, reconnect: true,
                    gamepadOnly: approval.GamepadOnly, allowRemoteAssignments: approval.AllowRemoteAssignments));
            }

            // Derive and persist the pairwise DHT rendezvous capability (#294)
            // on the FIRST handshake that lacks one. Both peers run this in the
            // SAME session, so both derive the identical value from the shared
            // session secret and the symmetric (sorted-fingerprint) transcript,
            // then store it. Later sessions find it already set and skip
            // (SetRendezvousCapability is set-if-absent), so the value is stable
            // for the life of the pairing even though each session's ephemeral
            // secret differs. Legacy peers paired before the lane existed get one
            // on their next reconnect. Never overwrites, never weakens trust.
            if (trust.GetRendezvousCapability(result.PeerStaticPublicKey) == null)
            {
                var transcript = Dht.PresenceRecord.PairingTranscript(identity.Fingerprint, result.PeerFingerprint);
                var capability = Dht.PresenceRecord.DeriveCapability(result.SessionKey, transcript);
                UpdateTrust(() => trust.SetRendezvousCapability(result.PeerStaticPublicKey, capability));
            }

            // Persist the peer's machine name so every later surface (device
            // rows, the peer manager, the hot-plug reconcile) labels it too.
            if (!string.IsNullOrWhiteSpace(peerMachineName))
                UpdateTrust(() => trust?.SetHostName(result.PeerStaticPublicKey, peerMachineName));

            var remoteDevices = new List<RemotePeerDevice>();
            foreach (var info in peerInfos)
            {
                info.PeerFingerprintHex = peerFpHex; // identity is salted by the authenticated peer key
                // Name each device under the peer it came from, e.g. "DualSense (John's PC)",
                // the same labeling the hot-plug reconcile path applies. Without this, devices
                // already shared when the link comes up (the common case) carried no peer label,
                // because only ReconcileRemoteDevices did the suffixing.
                string peerLabel = trust?.ResolvePeerLabel(peerFpHex);
                // Handshake-carried name is the authoritative fallback: the
                // punch / code path never runs LAN discovery, so without it the
                // peer's devices would show unlabeled.
                if (string.IsNullOrWhiteSpace(peerLabel)) peerLabel = peerMachineName;
                if (!string.IsNullOrWhiteSpace(peerLabel))
                    info.Name = $"{info.Name} ({peerLabel})";
                remoteDevices.Add(new RemotePeerDevice(info));
            }

            ct.ThrowIfCancellationRequested();
            transferred = true;
            // The confirmation of the other side's last message can be lost. It
            // sends the message again until it has one.
            if (snapshot != null) snapshot.StaysFor = TimeSpan.FromSeconds(3);
            return new LinkConnectionResult
            {
                DataKey = dataKey,
                PeerPublicKey = result.PeerStaticPublicKey,
                Admission = admission,
                IsInitiator = isInitiator,
                PeerFingerprint = result.PeerFingerprint,
                PeerFingerprintHex = peerFpHex,
                RemoteDevices = remoteDevices,
                PeerReadsFullLists = peerReadsFullLists,
                PeerCapabilities = result.PeerCapabilities,
            };
            }
            catch
            {
                if (snapshot != null) snapshot.WentSilent = datagrams is { WentSilent: true };
                datagrams?.Leave();
                throw;
            }
            finally { if (!transferred) admission?.Dispose(); }
        }

        private const string OtherSideEnded = "The other PC ended the call.";

        /// <summary>Puts the question to the user. It is over when the other side
        /// leaves or this side drops the call, whichever comes first.</summary>
        /// <param name="peerList">The other side's list, on its way. While it is
        /// read, the read finds the end of the connection. A look at the socket
        /// beside it could take a message that was just read for the end.</param>
        private static async Task<PairingApproval> AskAsync(ILinkControlChannel channel, Task peerList,
            Func<PendingPairing, PairingApproval> approve, HandshakeResult result, CancellationToken ct)
        {
            using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var answered = new CancellationTokenSource();
            var watch = Task.Run(async () =>
            {
                try
                {
                    await peerList.WaitAsync(answered.Token).ConfigureAwait(false);
                    while (!channel.OtherSideLeft) await Task.Delay(250, answered.Token).ConfigureAwait(false);
                }
                catch { if (answered.IsCancellationRequested) return; }   // else the read has found the end
                over.Cancel();
            });
            try
            {
                return approve?.Invoke(new PendingPairing
                {
                    Sas = result.Sas,
                    PeerFingerprintHex = Convert.ToHexString(result.PeerFingerprint),
                    Over = over.Token,
                }) ?? false;
            }
            finally
            {
                answered.Cancel();
                await watch;
            }
        }

        /// <summary>Tells the other side about the no. One whose PadForge does not
        /// know the message learns of it after its own yes, when it has sent its list
        /// and reads on. Its question is open for two minutes, so the channel
        /// confirms the list for that long.</summary>
        private static async Task RefuseAsync(UdpControlChannel channel, LinkExposureSnapshot snapshot, CancellationToken ct)
        {
            using var told = CancellationTokenSource.CreateLinkedTokenSource(ct);
            told.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await channel.SendAsync(Array.Empty<byte>(), told.Token);
                if (snapshot != null) snapshot.StaysFor = TimeSpan.FromSeconds(130);
            }
            catch (Exception ended) when (ended is LinkConnectionException or OperationCanceledException) { }
        }

        /// <summary>The peer's list, whole or in pieces, which the channel
        /// keeps in order.</summary>
        private static async Task<byte[]> ReceiveDeviceListAsync(ILinkControlChannel channel, LinkSession control,
            CancellationToken ct)
        {
            var pieces = new List<byte[]>();
            while (true)
            {
                byte[] peerSealed = await channel.ReceiveAsync(ct);
                if (!control.Open(peerSealed, out _, out byte ctrlType, out _, out byte[] message)
                    || ctrlType != CtrlDeviceListPiece && (ctrlType != CtrlDeviceList || pieces.Count > 0))
                    throw new LinkConnectionException("Bad or unauthenticated device-list message.");
                if (ctrlType == CtrlDeviceList) return message;
                if (!DeviceListPieces.Follows(pieces, message))
                    throw new LinkConnectionException("Malformed device-list payload.");
                pieces.Add(message);
                if (pieces.Count == message[5])
                    return DeviceListPieces.Join(pieces) ?? throw new LinkConnectionException("Malformed device-list payload.");
            }
        }

        // ── Device-list framing ─────────────────────────────────────────────

        // Marks the metadata extension appended after the v1 records: serial,
        // touchpad shape, and the forwarded DeviceObjects (named inputs). An
        // old decoder reads its `count` records and never looks at the tail,
        // so mixed versions interoperate; a new decoder facing an old sender
        // simply finds no tail. Same compat mechanism as the input codec's
        // appended blocks.
        private const byte DeviceListExtMagic = 0xE2;

        // Second extension tail, appended after the v1 metadata section. One
        // clamped byte per device: RawButtonCount. Guarded by its own magic
        // and its own try/catch on decode, so an old peer (which stops after
        // the v1 tail) ignores it, and a malformed v2 tail costs only the raw
        // button counts, never the already-decoded v1 metadata.
        private const byte DeviceListExtV2Magic = 0xE3;

        // Third extension tail, same shape and same guarantees: one packed
        // capability byte per device for the flags that arrived after the v1
        // caps byte was exhausted at bit 128 (issue #199's HasAccelAux). The
        // wire-format extension that byte's own comment demanded, rather
        // than a second overloaded bit. Bit 1 = HasNfcReader (#241): without
        // it a remote Switch controller's NFC sources were undiscoverable,
        // and the consumer had to infer the reader from VID/PID, which is a
        // guess the owner already knows the answer to.
        private const byte DeviceListExtV3Magic = 0xE4;

        // Fourth extension tail, same shape and same guarantees: one clamped
        // byte per device for RawAxisCount, the axis twin of the v2 tail's
        // RawButtonCount. The local side has tracked both since #193; only the
        // button half ever crossed the wire, so a remote fight stick's or
        // DS3's extra analog axes stayed undiscoverable on the consumer.
        private const byte DeviceListExtV4Magic = 0xE5;

        // Fifth extension tail: the SENDER'S machine name, once (not per
        // device). Device rows are suffixed with the owning peer's name so a
        // consumer can tell "DualSense (Living Room PC)" from its own pad. That
        // name used to arrive ONLY via LAN discovery, so the punch / code path
        // (no discovery) left every remote device unlabeled and the list read
        // as one undifferentiated pile (owner report 2026-08-11). Carrying it
        // in the handshake makes labeling independent of how the peer was
        // found. Same append-only guarantees: an old peer stops before it.
        private const byte DeviceListExtV5Magic = 0xE6;

        // Sixth extension tail: the owner's REAL supported-button set, per
        // device. NumButtons is the standardized 22-slot space for every SDL
        // gamepad, not a count of what the pad physically has: the owner gates
        // slots 11-21 on SDL_GamepadHasButton, so a 2026 Steam Controller
        // supports 18 of the 22. Only the owner can know that, and it never
        // crossed the wire, so the consumer synthesized a dense range and
        // listed four buttons that do not exist (owner report 2026-08-12).
        //
        // Encoding, per device: [maskLen][maskLen bytes], LSB-first bitmask
        // over button indices. maskLen 0 means "dense" (every index below the
        // raw count is supported), which is the truth for keyboards, mice and
        // raw joysticks and keeps them at one byte instead of 32.
        private const byte DeviceListExtV6Magic = 0xE7;

        // Seventh extension tail: the axis twin of v6, plus the SDL GUID.
        //  - SupportedAxisIndices, same bitmask shape as v6. NumAxes is pinned
        //    to 6 for every SDL gamepad, so a stickless or triggerless pad
        //    advertised phantom Left/Right Stick axes on the consumer, and the
        //    default profile auto-bound both virtual sticks to axes that do
        //    not exist (SettingsManager's HasAxis() trusts this list).
        //  - SdlGuid, so a peer's controller can be reported upstream with a
        //    complete dossier. The Devices page hides the row and drops the
        //    sdl_guid query parameter when it is empty, so a mapping report
        //    filed for a peer's pad was silently incomplete.
        private const byte DeviceListExtV7Magic = 0xE8;

        // Eighth extension tail: one flag byte per device, bit 0 for the
        // button set and bit 1 for the axis set, each set when that set is
        // explicitly EMPTY. The v6 and v7 masks spell "dense" as a single 0
        // byte, and an empty set had no other spelling, so a pad whose owner
        // knows it has no sticks arrived on the consumer advertising all six,
        // and the consumer's default profile auto-bound both of them. The flag
        // rides its own tail rather than a reserved mask length so an older
        // peer, which stops before it, is unaffected.
        private const byte DeviceListExtV8Magic = 0xE9;

        // Ninth extension tail (#468 over the wire): the owner's analog key
        // order, for the rows that carry one. The peer's copy of an analog
        // keyboard otherwise listed the catalog's keys for the VID and PID,
        // the whole keyboard for most families, and never the keys the row
        // learned: a position-coded key, a handshake's own list. Written only
        // when some row carries one, so a list without an analog keyboard is
        // byte for byte what it was before the tail, and only while the list
        // with it fits the old peers' budget (EncodeDeviceList). Encoding:
        // [magic][records], then per record [record index][u16 count][u16
        // code]*, codes 1 to 0x6FF, each once.
        private const byte DeviceListExtV9Magic = 0xEA;

        // Tenth extension tail (#469 over the wire): which native axes of a
        // Bliss-Box port read raw rest at 0, the triggers of the controller in
        // the owner's port. The peer finds no port on its own PC to ask, so its
        // copy counted them as centered. Written only when some row carries a
        // mask and the list with it fits the old peers' budget. Encoding:
        // [magic][records], then per record [record index][mask], bit N for
        // native axis N.
        private const byte DeviceListExtV10Magic = 0xEB;

        // Eleventh extension tail (#474 over the wire): a DualShock 3's
        // identity as the owner names it ("address/source"). A calibration on
        // the peer keys on it, and the peer has no address of its own to read
        // for a shared pad. Written only when some row carries one and the
        // list with it fits the old peers' budget. Encoding: [magic][records],
        // then per record [record index][string].
        private const byte DeviceListExtV11Magic = 0xEC;

        // Twelfth extension tail: which capacitive sensors a pad has, the
        // owner's UserDevice.CapSenseChannelMask (bit N for
        // SDL_GAMEPAD_CAPSENSE N: the stick tops of the Steam Deck and the
        // 2026 Steam Controller, and the 2026 pad's grips). Their state
        // already crosses in the input codec's CapSense block, but without
        // the mask the peer's copy of the pad listed no sensor under the pad
        // and its Valve automap bound none. Written only when some row
        // carries a mask and the list with it fits the old peers' budget.
        // Encoding: [magic][records], then per record [record index][mask].
        private const byte DeviceListExtV12Magic = 0xED;

        // Thirteenth extension tail (#528 over the wire): the rows whose pad
        // carries voice phrases on the owner, the owner's
        // UserDevice.HasVoicePhrases. A Bluetooth DualShock 4 carries them by
        // its path, which the peer's peer:// copy never has, so the copy
        // offered none while its voice buttons already crossed in the input
        // codec. Written only when some row carries phrases and the list with
        // it fits the old peers' budget. Encoding: [magic][records], then per
        // record [record index].
        private const byte DeviceListExtV13Magic = 0xEE;

        // Fourteenth extension tail: the Device Dossier's FIRMWARE and REV as
        // the owner shows them, and a DualShock 4's link. Both texts come from
        // the open SDL device or a Bluetooth read on the owner, and a peer's
        // peer:// path says nothing of the link, on which a first model's audio
        // rests. The periodic push carries a version learned after open and a
        // pad that moved to the other link. Written only when some row carries
        // one and the list with it fits the old peers' budget. Encoding:
        // [magic][records], then per record [record index][link byte: 0 not
        // said, 1 wired, 2 Bluetooth][firmware string][revision string].
        private const byte DeviceListExtV14Magic = 0xEF;

        // Fifteenth extension tail (#146 over the wire): a Wii Balance Board's
        // calibration, the 24 bytes the owner's driver read from the board,
        // which say what each corner counts at 0, 17 and 34 kg. The corners
        // cross as raw counts, so without it a peer's copy made its weight and
        // its leans of those. The periodic push carries one the driver has only
        // after the first list. Written only when some row carries one and the
        // list with it fits the old peers' budget. Encoding: [magic][records],
        // then per record [record index][24 bytes].
        private const byte DeviceListExtV15Magic = 0xF0;

        // Sixteenth extension tail: what only the owner's own reader of a
        // device knows and no field above says (RemotePeerDeviceInfo from
        // ReadsSidewaysWheel on). One byte a device. Bit 0: its reader hands
        // one wheel. Bits 1 to 3: the letters on its face buttons
        // (RemotePeerDeviceInfo.LabelFamily). Bit 4: button 16 is a button of
        // its own beside a touchpad. Bit 5: its state carries the running
        // totals of its relative axes. Written only when some row carries one
        // and the list with all its names leaves room for it. Encoding:
        // [magic][records], then per record [record index][the byte].
        private const byte DeviceListExtV16Magic = 0xF1;

        /// <summary>The last label family the v16 tail knows. A later one
        /// reads as not said.</summary>
        private const byte MaxLabelFamily = 4;

        /// <summary>The bytes of a Wii Balance Board's calibration: three rows,
        /// at 0, 17 and 34 kg, of a 16-bit count for each corner.</summary>
        private const int BalanceCalibrationLength = 24;

        /// <summary>The longest FIRMWARE or REV the v14 tail accepts, far past
        /// a four-part version.</summary>
        private const int MaxDossierTextLength = 64;

        /// <summary>The longest identity the v11 tail accepts: twelve hex
        /// digits, "/node:", a driver release and "/cal" fit with room to
        /// spare.</summary>
        private const int MaxDs3IdentityLength = 64;

        /// <summary>The most a device list datagram's payload holds for a peer
        /// older than 3.6.0, whose UDP loop reads into 4 KB with a 14-byte
        /// header and a 16-byte tag, less a margin. A full list budgets its
        /// optional parts to it too.</summary>
        internal const int OldPeerPayloadBudget = 3800;

        /// <summary>The most a device list datagram's payload holds for a
        /// 3.6.0 or later peer: the IPv4 UDP payload limit, 65,507 bytes, less
        /// the seal's header and tag.</summary>
        internal const int MaxListPayload = 65507 - LinkSession.HeaderSize - PeerCrypto.TagSize;

        // Shared by the handshake exchange AND the post-connect DeviceList sync (#138).
        // Each entry leads with the owner's STABLE slot, and caps now carry HasHaptic +
        // Online so a remote wheel's FFB pipeline runs and active/inactive propagates.
        /// <param name="tailBudget">The budget the tails from v9 on
        /// fit in: <see cref="OldPeerPayloadBudget"/> for the connect-time
        /// list, the one list a peer older than 3.6.0 can receive, and
        /// <see cref="MaxListPayload"/> for a publication to a peer that reads
        /// full lists. The named objects keep the older budget either
        /// way.</param>
        internal static byte[] EncodeDeviceList(IReadOnlyList<RemotePeerDeviceInfo> devices,
            string localMachineName = null, int tailBudget = OldPeerPayloadBudget)
        {
            var buf = new List<byte>();
            int count = WriteBasicRecords(buf, devices);

            const int PayloadBudget = OldPeerPayloadBudget;

            // Every tail after the metadata extension, encoded first so the
            // named objects below can leave room for it.
            var tail = EncodeTails(devices, count, localMachineName);

            // What each device's metadata section needs whatever its objects
            // get: the serial, the touchpad shape and the object count.
            // after[i] is that sum over the devices written after device i.
            var after = new int[count];
            for (int i = count - 2; i >= 0; i--)
                after[i] = after[i + 1] + MandatoryMetadataBytes(devices[i + 1]);

            // The v9 to v15 tails are metadata, as the names are, and ride
            // only while the list with them fits the budget without a single
            // name: they must never push a list an older peer could read past
            // what it can. Only the connect-time list can reach one, so a
            // publication to a peer that reads full lists passes that peer's
            // budget, and a large inventory keeps them. The rest masks go
            // first, since they change how a trigger reads, then the Balance
            // Board calibrations, which say what its corners weigh, then the
            // DualShock 3 identities, which decide what a calibration takes,
            // then the capacitive sensor masks, which decide what the automap
            // binds, where the voice phrase rows and a key list change only
            // what the picker offers, and the dossier's text changes only what
            // the Devices page shows.
            var keyOrders = EncodeKeyOrderTail(devices, count);
            var restMasks = EncodeRestMaskTail(devices, count);
            var boards = EncodeBalanceCalibrationTail(devices, count);
            var identities = EncodeDs3IdentityTail(devices, count);
            var capSense = EncodeCapSenseTail(devices, count);
            var voice = EncodeVoicePhraseTail(devices, count);
            var dossier = EncodeDossierTail(devices, count);
            int required = buf.Count + 1 + tail.Count + (count > 0 ? after[0] + MandatoryMetadataBytes(devices[0]) : 0);
            var fit = FitOptionalTails(required, tailBudget, restMasks.Count, boards.Count, identities.Count, capSense.Count,
                voice.Count, keyOrders.Count, dossier.Count);
            // The names get the room the older budget leaves them whichever
            // budget the tails ride in, so a tail only a full-list peer takes
            // never costs a device its names.
            int namesTail = tail.Count + FitOptionalTails(required, OldPeerPayloadBudget,
                restMasks.Count, boards.Count, identities.Count, capSense.Count, voice.Count, keyOrders.Count, dossier.Count).Bytes;
            if (fit.KeyOrders) tail.AddRange(keyOrders);
            if (fit.Masks) tail.AddRange(restMasks);
            if (fit.Identities) tail.AddRange(identities);
            if (fit.CapSense) tail.AddRange(capSense);
            if (fit.Voice) tail.AddRange(voice);
            if (fit.Dossier) tail.AddRange(dossier);
            if (fit.Boards) tail.AddRange(boards);

            // Metadata extension (one section per v1 record, same order), so
            // a remote device's mapping picker and Devices-page preview show
            // the SAME named inputs the owner sees locally. Budgeted: the
            // periodic push travels as ONE UDP datagram and old peers receive
            // into a 4 KB buffer, so once the payload nears that floor the
            // remaining devices get empty object sections (the consumer falls
            // back to synthesized names for them) rather than the whole list
            // becoming undeliverable. The budget covers the whole payload: the
            // room for a device's objects leaves out what the devices after it
            // and every tail still need. It counted only what was already
            // written, so a list whose objects filled the budget went past it
            // by every later section and tail.
            buf.Add(DeviceListExtMagic);
            for (int i = 0; i < count; i++)
            {
                var d = devices[i];
                WriteString(buf, d.SerialNumber);
                int pads = Math.Clamp(d.NumTouchpads, 0, 255);
                buf.Add((byte)pads);
                for (int p = 0; p < pads; p++)
                {
                    int fingers = (d.TouchpadFingerCounts != null && p < d.TouchpadFingerCounts.Length)
                        ? d.TouchpadFingerCounts[p] : 0;
                    buf.Add((byte)Math.Clamp(fingers, 0, 255));
                }
                var objs = d.DeviceObjects ?? Array.Empty<DeviceObjectItem>();
                int objCount = Math.Min(objs.Length, 1024);
                // Per object, 26 fixed bytes plus the UTF-8 name. Two limits
                // apply. The first is what is left in the payload. The second
                // is a per-device share, because all-or-nothing let ONE large
                // row eat the budget and leave every device encoded after it
                // with no names at all: a Logitech G-Keys row publishes 102
                // named buttons, which is most of the payload on its own, and
                // a head tracker sharing the same link came out reading
                // "Axis 0" through "Axis 5".
                if (objCount > 0)
                {
                    int room = Math.Min(PayloadBudget - buf.Count - 2 - after[i] - namesTail, PayloadBudget / 2);
                    int used = 0;
                    int fits = 0;
                    for (int j = 0; j < objCount; j++)
                    {
                        int cost = 26 + Encoding.UTF8.GetByteCount(objs[j].Name ?? "");
                        if (used + cost > room) break;
                        used += cost;
                        fits++;
                    }
                    objCount = fits;
                }
                WriteU16(buf, (ushort)objCount);
                for (int j = 0; j < objCount; j++)
                {
                    var obj = objs[j];
                    WriteString(buf, obj.Name);
                    WriteU16(buf, (ushort)Math.Clamp(obj.InputIndex, 0, ushort.MaxValue));
                    WriteU16(buf, (ushort)Math.Clamp(obj.Offset, 0, ushort.MaxValue));
                    WriteU32(buf, (uint)obj.ObjectType);
                    buf.AddRange(obj.ObjectTypeGuid.ToByteArray());
                }
            }

            buf.AddRange(tail);
            // The traits decide a few offers and letters of a few devices, so they
            // take only the room everything above leaves in the tails' budget.
            var traits = EncodeTraitsTail(devices, count);
            if (buf.Count + traits.Count <= tailBudget) buf.AddRange(traits);
            return buf.ToArray();
        }

        /// <summary>The v1 record for each device, after the count byte.</summary>
        private static int WriteBasicRecords(List<byte> buf, IReadOnlyList<RemotePeerDeviceInfo> devices)
        {
            int count = Math.Min(devices.Count, 255);
            buf.Add((byte)count);
            for (int i = 0; i < count; i++)
            {
                var d = devices[i];
                buf.Add(d.Slot);
                WriteString(buf, d.PeerLocalDeviceId);
                WriteString(buf, d.Name);
                WriteU16(buf, d.VendorId);
                WriteU16(buf, d.ProductId);
                buf.Add((byte)Math.Clamp(d.NumAxes, 0, 255));
                buf.Add((byte)Math.Clamp(d.NumButtons, 0, 255));
                buf.Add((byte)Math.Clamp(d.NumHats, 0, 255));
                byte caps = 0;
                if (d.HasRumble) caps |= 1;
                if (d.HasRumbleTriggers) caps |= 2;
                if (d.HasGyro) caps |= 4;
                if (d.HasAccel) caps |= 8;
                if (d.HasTouchpad) caps |= 16;
                if (d.HasHaptic) caps |= 32;
                if (d.Online) caps |= 64;
                // Bit 128 (issue #199) EXHAUSTS this byte: the next capability
                // needs a wire-format extension, not another bit.
                if (d.HasAccelAux) caps |= 128;
                buf.Add(caps);
                WriteU16(buf, (ushort)d.InputDeviceType);
            }
            return count;
        }

        /// <summary>The v1 records alone, for a peer older than 3.6.0: the
        /// metadata extension and every tail came with or after the 64 KB
        /// receive buffer, and such a peer parses none of them, so the list it
        /// can read is the records.</summary>
        internal static byte[] EncodeBasicDeviceList(IReadOnlyList<RemotePeerDeviceInfo> devices)
        {
            var buf = new List<byte>();
            WriteBasicRecords(buf, devices);
            return buf.ToArray();
        }

        /// <summary>The device-list tails v2 to v8, in order. Every one of
        /// them follows the metadata extension, whose named objects are
        /// budgeted around their size.</summary>
        private static List<byte> EncodeTails(IReadOnlyList<RemotePeerDeviceInfo> devices, int count,
            string localMachineName)
        {
            var tail = new List<byte>();
            // v2 tail: raw HID button count per device (one byte, always fits
            // the datagram budget). Lets the consumer offer the extra native
            // buttons past the 22 standardized gamepad slots in its picker.
            tail.Add(DeviceListExtV2Magic);
            for (int i = 0; i < count; i++)
                tail.Add((byte)Math.Clamp(devices[i].RawButtonCount, 0, 255));

            // v3 tail: the post-exhaustion capability byte (one per device).
            tail.Add(DeviceListExtV3Magic);
            for (int i = 0; i < count; i++)
            {
                byte caps2 = 0;
                if (devices[i].HasNfcReader) caps2 |= 1;
                // Bit 1 (issue #252): the aux gyro. Without it a remote
                // Joy-Con pair's left-half gyro sources stay hidden, the
                // same discoverability hole bit 0 closed for the reader.
                if (devices[i].HasGyroAux) caps2 |= 2;
                // Bit 2 (#193 over the wire): the generic-extra-axes flag. Its
                // count rides the v4 tail; this is the half a consumer cannot
                // compute, since the flag excludes sensor-surfaced extras.
                if (devices[i].HasExtraGenericAxes) caps2 |= 4;
                if (devices[i].TouchpadPressureSupported.HasValue) caps2 |= 8;
                if (devices[i].TouchpadPressureSupported == true) caps2 |= 16;
                if (devices[i].TouchpadClickSupported.HasValue) caps2 |= 32;
                if (devices[i].TouchpadClickSupported == true) caps2 |= 64;
                // Bit 7: the owner reads the device in SDL's gamepad layout
                // and its type is not a gamepad's, or the reverse. Clear, the
                // type says it, so a build from before the bit, which never
                // reads it, answers as it always has. It exhausts this byte
                // too: the next capability needs a tail of its own.
                if (devices[i].GamepadLayout is bool layout
                    && layout != (devices[i].InputDeviceType == InputDeviceType.Gamepad))
                    caps2 |= 128;
                tail.Add(caps2);
            }

            // v4 tail: raw HID axis count per device. Twin of the v2 tail.
            tail.Add(DeviceListExtV4Magic);
            for (int i = 0; i < count; i++)
                tail.Add((byte)Math.Clamp(devices[i].RawAxisCount, 0, 255));

            // v5 tail: this machine's name, so the peer can label our devices
            // no matter how it found us.
            tail.Add(DeviceListExtV5Magic);
            WriteString(tail, localMachineName ?? SafeMachineName());

            // v6 tail: the real supported-button set per device.
            tail.Add(DeviceListExtV6Magic);
            for (int i = 0; i < count; i++)
                WriteButtonMask(tail, devices[i]);

            // v7 tail: supported axes + SDL GUID.
            tail.Add(DeviceListExtV7Magic);
            for (int i = 0; i < count; i++)
            {
                WriteIndexMask(tail, devices[i].SupportedAxisIndices,
                    Math.Max(devices[i].RawAxisCount, devices[i].NumAxes));
                WriteString(tail, devices[i].SdlGuid ?? "");
            }

            // v8 tail: which of those sets were empty on purpose.
            tail.Add(DeviceListExtV8Magic);
            for (int i = 0; i < count; i++)
            {
                byte empties = 0;
                if (IsExplicitlyEmpty(devices[i].SupportedButtonIndices,
                        Math.Max(devices[i].RawButtonCount, devices[i].NumButtons)))
                    empties |= 1;
                if (IsExplicitlyEmpty(devices[i].SupportedAxisIndices,
                        Math.Max(devices[i].RawAxisCount, devices[i].NumAxes)))
                    empties |= 2;
                tail.Add(empties);
            }

            return tail;
        }

        /// <summary>The v9 tail, the owner's analog key order for the rows
        /// that carry one, or nothing when none does.</summary>
        private static List<byte> EncodeKeyOrderTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int orders = 0;
            for (int i = 0; i < count; i++)
                if (devices[i].AnalogKeyOrder != null) orders++;
            if (orders == 0) return tail;
            tail.Add(DeviceListExtV9Magic);
            tail.Add((byte)orders);
            for (int i = 0; i < count; i++)
            {
                if (devices[i].AnalogKeyOrder == null) continue;
                var codes = WireKeyOrder(devices[i].AnalogKeyOrder);
                tail.Add((byte)i);
                WriteU16(tail, (ushort)codes.Count);
                foreach (int code in codes) WriteU16(tail, (ushort)code);
            }
            return tail;
        }

        /// <summary>The v10 tail, the rest mask of each Bliss-Box port read
        /// raw, or nothing when no row carries one.</summary>
        private static List<byte> EncodeRestMaskTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int masks = 0;
            for (int i = 0; i < count; i++)
                if (devices[i].BlissBoxRestMask.HasValue) masks++;
            if (masks == 0) return tail;
            tail.Add(DeviceListExtV10Magic);
            tail.Add((byte)masks);
            for (int i = 0; i < count; i++)
            {
                if (devices[i].BlissBoxRestMask is not byte mask) continue;
                tail.Add((byte)i);
                tail.Add(mask);
            }
            return tail;
        }

        /// <summary>Which of the v10, v15, v11, v12, v13, v9 and v14 tails fit
        /// in <paramref name="budget"/> after <paramref name="required"/> bytes,
        /// taken in that order, and the bytes they add.</summary>
        private static (bool Masks, bool Boards, bool Identities, bool CapSense, bool Voice, bool KeyOrders, bool Dossier, int Bytes) FitOptionalTails(
            int required, int budget, int masks, int boards, int identities, int capSense, int voice, int keyOrders, int dossier)
        {
            bool m = masks > 0 && required + masks <= budget;
            if (m) required += masks;
            bool b = boards > 0 && required + boards <= budget;
            if (b) required += boards;
            bool id = identities > 0 && required + identities <= budget;
            if (id) required += identities;
            bool c = capSense > 0 && required + capSense <= budget;
            if (c) required += capSense;
            bool v = voice > 0 && required + voice <= budget;
            if (v) required += voice;
            bool k = keyOrders > 0 && required + keyOrders <= budget;
            if (k) required += keyOrders;
            bool f = dossier > 0 && required + dossier <= budget;
            return (m, b, id, c, v, k, f, (m ? masks : 0) + (b ? boards : 0) + (id ? identities : 0) + (c ? capSense : 0)
                + (v ? voice : 0) + (k ? keyOrders : 0) + (f ? dossier : 0));
        }

        /// <summary>The v16 tail, the traits of each row that has one, or
        /// nothing when none does.</summary>
        private static List<byte> EncodeTraitsTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            static byte Wire(RemotePeerDeviceInfo d)
                => (byte)((d.ReadsSidewaysWheel ? 0 : 1)
                    | (d.LabelFamily <= MaxLabelFamily ? d.LabelFamily << 1 : 0)
                    | (d.OwnsButtonSixteen ? 1 << 4 : 0)
                    | (d.SendsRelativeTotals ? 1 << 5 : 0));
            int rows = 0;
            for (int i = 0; i < count; i++)
                if (Wire(devices[i]) != 0) rows++;
            if (rows == 0) return tail;
            tail.Add(DeviceListExtV16Magic);
            tail.Add((byte)rows);
            for (int i = 0; i < count; i++)
            {
                byte traits = Wire(devices[i]);
                if (traits == 0) continue;
                tail.Add((byte)i);
                tail.Add(traits);
            }
            return tail;
        }

        /// <summary>The v15 tail, the calibration of each Wii Balance Board that
        /// has one, or nothing when none does.</summary>
        private static List<byte> EncodeBalanceCalibrationTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int boards = 0;
            for (int i = 0; i < count; i++)
                if (WireBalanceCalibration(devices[i].BalanceCalibration) != null) boards++;
            if (boards == 0) return tail;
            tail.Add(DeviceListExtV15Magic);
            tail.Add((byte)boards);
            for (int i = 0; i < count; i++)
            {
                if (WireBalanceCalibration(devices[i].BalanceCalibration) is not byte[] calibration) continue;
                tail.Add((byte)i);
                tail.AddRange(calibration);
            }
            return tail;
        }

        /// <summary>The bytes of a calibration's hex digits, or null for a text
        /// that is none.</summary>
        private static byte[] WireBalanceCalibration(string hex)
        {
            if (hex?.Length != 2 * BalanceCalibrationLength) return null;
            try { return Convert.FromHexString(hex); }
            catch (FormatException) { return null; }
        }

        /// <summary>The v14 tail, the link, FIRMWARE and REV of each row that has
        /// any, or nothing when none does. A longer text than the decoder takes
        /// goes as none.</summary>
        private static List<byte> EncodeDossierTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            static string Wire(string text) => IsWireDossierText(text) ? text : "";
            int rows = 0;
            for (int i = 0; i < count; i++)
                if (devices[i].OnBluetooth != null
                    || Wire(devices[i].FirmwareText).Length > 0 || Wire(devices[i].ProductRevision).Length > 0) rows++;
            if (rows == 0) return tail;
            tail.Add(DeviceListExtV14Magic);
            tail.Add((byte)rows);
            for (int i = 0; i < count; i++)
            {
                string firmware = Wire(devices[i].FirmwareText), revision = Wire(devices[i].ProductRevision);
                if (devices[i].OnBluetooth == null && firmware.Length == 0 && revision.Length == 0) continue;
                tail.Add((byte)i);
                tail.Add(devices[i].OnBluetooth switch { true => (byte)2, false => (byte)1, null => (byte)0 });
                WriteString(tail, firmware);
                WriteString(tail, revision);
            }
            return tail;
        }

        private static bool IsWireDossierText(string text)
            => !string.IsNullOrEmpty(text) && text.Length <= MaxDossierTextLength;

        /// <summary>The v13 tail, the rows whose pad carries voice phrases on
        /// the owner, or nothing when none does.</summary>
        private static List<byte> EncodeVoicePhraseTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int rows = 0;
            for (int i = 0; i < count; i++)
                if (devices[i].HasVoicePhrases == true) rows++;
            if (rows == 0) return tail;
            tail.Add(DeviceListExtV13Magic);
            tail.Add((byte)rows);
            for (int i = 0; i < count; i++)
                if (devices[i].HasVoicePhrases == true) tail.Add((byte)i);
            return tail;
        }

        /// <summary>The v12 tail, the capacitive sensors of each pad that has
        /// any, or nothing when no row carries a mask. The mask's low byte
        /// holds every SDL_GAMEPAD_CAPSENSE channel there is, four.</summary>
        private static List<byte> EncodeCapSenseTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int masks = 0;
            for (int i = 0; i < count; i++)
                if ((devices[i].CapSenseChannelMask & 0xFF) != 0) masks++;
            if (masks == 0) return tail;
            tail.Add(DeviceListExtV12Magic);
            tail.Add((byte)masks);
            for (int i = 0; i < count; i++)
            {
                byte mask = (byte)devices[i].CapSenseChannelMask;
                if (mask == 0) continue;
                tail.Add((byte)i);
                tail.Add(mask);
            }
            return tail;
        }

        /// <summary>The v11 tail, the owner's DualShock 3 identities, or
        /// nothing when no row carries one.</summary>
        private static List<byte> EncodeDs3IdentityTail(IReadOnlyList<RemotePeerDeviceInfo> devices, int count)
        {
            var tail = new List<byte>();
            int ids = 0;
            for (int i = 0; i < count; i++)
                if (IsWireIdentity(devices[i].Ds3Identity)) ids++;
            if (ids == 0) return tail;
            tail.Add(DeviceListExtV11Magic);
            tail.Add((byte)ids);
            for (int i = 0; i < count; i++)
            {
                if (!IsWireIdentity(devices[i].Ds3Identity)) continue;
                tail.Add((byte)i);
                WriteString(tail, devices[i].Ds3Identity);
            }
            return tail;
        }

        private static bool IsWireIdentity(string identity)
            => !string.IsNullOrEmpty(identity) && identity.Length <= MaxDs3IdentityLength;

        /// <summary>A device's metadata section without its objects: the
        /// serial string, the touchpad count, one finger count per touchpad,
        /// and the object count.</summary>
        private static int MandatoryMetadataBytes(RemotePeerDeviceInfo d)
            => 2 + Math.Min(Encoding.UTF8.GetByteCount(d.SerialNumber ?? ""), ushort.MaxValue)
               + 1 + Math.Clamp(d.NumTouchpads, 0, 255) + 2;

        /// <summary>An analog key order as the v9 tail carries it: the codes
        /// an AnalogKeyInputState can hold, each once, in the owner's order.
        /// The decoder refuses the whole tail over one code outside that range
        /// or one repeated.</summary>
        private static List<int> WireKeyOrder(int[] order)
        {
            var codes = new List<int>(order.Length);
            var seen = new HashSet<int>();
            foreach (int code in order)
                if (code > 0 && code < AnalogKeyInputState.CodeCount && seen.Add(code))
                    codes.Add(code);
            return codes;
        }

        internal static List<RemotePeerDeviceInfo> DecodeDeviceList(byte[] data)
            => DecodeDeviceList(data, out _);

        /// <summary>This PC's name for the v5 tail. Never throws.</summary>
        internal static string SafeMachineName()
        {
            try { return Environment.MachineName ?? ""; } catch { return ""; }
        }

        internal static List<RemotePeerDeviceInfo> DecodeDeviceList(byte[] data, out string peerMachineName)
            => DecodeDeviceList(data, out peerMachineName, out _);

        /// <summary>Also reports whether the metadata extension followed the
        /// v1 records. It and the 64 KB receive buffer both first shipped in
        /// 3.6.0 (e6ed7b0e, 872a92a7), so a sender that writes it reads a full
        /// list, and one that does not reads 4 KB and the records alone.</summary>
        internal static List<RemotePeerDeviceInfo> DecodeDeviceList(byte[] data, out string peerMachineName,
            out bool readsFullLists)
        {
            peerMachineName = null;
            readsFullLists = false;
            var list = new List<RemotePeerDeviceInfo>();
            int o = 0;
            int count = data[o++];
            for (int i = 0; i < count; i++)
            {
                byte slot = data[o++];
                var info = new RemotePeerDeviceInfo
                {
                    Slot = slot,
                    PeerLocalDeviceId = ReadString(data, ref o),
                    Name = ReadString(data, ref o),
                    VendorId = ReadU16(data, ref o),
                    ProductId = ReadU16(data, ref o),
                    NumAxes = data[o++],
                    NumButtons = data[o++],
                    NumHats = data[o++],
                };
                byte caps = data[o++];
                info.HasRumble = (caps & 1) != 0;
                info.HasRumbleTriggers = (caps & 2) != 0;
                info.HasGyro = (caps & 4) != 0;
                info.HasAccel = (caps & 8) != 0;
                info.HasTouchpad = (caps & 16) != 0;
                info.HasHaptic = (caps & 32) != 0;
                info.Online = (caps & 64) != 0;
                info.HasAccelAux = (caps & 128) != 0;
                info.InputDeviceType = ReadU16(data, ref o);
                list.Add(info);
            }

            // Metadata extension: absent from an old sender's payload, and a
            // malformed tail must not cost the already-decoded v1 records, so
            // any parse failure falls back to the v1 result (the consumer then
            // synthesizes generic objects exactly as it did before).
            bool v1ExtOk = false;
            readsFullLists = o < data.Length && data[o] == DeviceListExtMagic;
            try
            {
                if (readsFullLists)
                {
                    o++;
                    for (int i = 0; i < count; i++)
                    {
                        var info = list[i];
                        info.SerialNumber = ReadString(data, ref o);
                        int pads = data[o++];
                        var fingers = pads > 0 ? new int[pads] : Array.Empty<int>();
                        for (int p = 0; p < pads; p++) fingers[p] = data[o++];
                        info.NumTouchpads = pads;
                        info.TouchpadFingerCounts = fingers;
                        int objCount = ReadU16(data, ref o);
                        // Sanity-bound the allocation against what the payload
                        // can actually hold (>= 26 bytes per object): a count
                        // the bytes cannot back is malformed, fail to the
                        // v1 fallback below rather than allocating for it.
                        if (objCount > (data.Length - o) / 26 + 1)
                            throw new InvalidOperationException("object count exceeds payload");
                        if (objCount > 0)
                        {
                            var objs = new DeviceObjectItem[objCount];
                            for (int j = 0; j < objCount; j++)
                            {
                                var obj = new DeviceObjectItem
                                {
                                    Name = ReadString(data, ref o),
                                    InputIndex = ReadU16(data, ref o),
                                    Offset = ReadU16(data, ref o),
                                    ObjectType = (DeviceObjectTypeFlags)ReadU32(data, ref o),
                                };
                                obj.ObjectTypeGuid = new Guid(data.AsSpan(o, 16)); o += 16;
                                objs[j] = obj;
                            }
                            info.DeviceObjects = objs;
                        }
                    }
                    v1ExtOk = true;
                }
            }
            catch
            {
                // The documented contract: a malformed extension tail costs
                // nothing but the metadata. Reset EVERY extension-carried
                // field on EVERY record, or a mid-record throw leaves garbage
                // (a string byte read as a touchpad count) half-applied.
                foreach (var info in list)
                {
                    info.SerialNumber = "";
                    info.NumTouchpads = 0;
                    info.TouchpadFingerCounts = null;
                    info.DeviceObjects = null;
                }
            }

            // v2 tail (raw button counts). Only reachable once the v1 tail
            // parsed cleanly, since a v1 throw leaves the cursor unreliable.
            // Its own try/catch so a malformed v2 tail costs only the counts.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV2Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                            list[i].RawButtonCount = data[o++];
                    }
                }
                catch
                {
                    foreach (var info in list)
                        info.RawButtonCount = 0;
                    v1ExtOk = false;   // cursor unreliable: do not read v3
                }
            }

            // v3 tail (post-exhaustion capability byte). Same gating as v2:
            // only after a clean v1 (and v2) parse, own try/catch, and an old
            // peer that stops earlier simply leaves these flags false.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV3Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                        {
                            byte caps2 = data[o++];
                            list[i].HasNfcReader = (caps2 & 1) != 0;
                            list[i].HasGyroAux = (caps2 & 2) != 0;
                            list[i].HasExtraGenericAxes = (caps2 & 4) != 0;
                            list[i].TouchpadPressureSupported = (caps2 & 8) != 0 ? (caps2 & 16) != 0 : null;
                            list[i].TouchpadClickSupported = (caps2 & 32) != 0 ? (caps2 & 64) != 0 : null;
                            list[i].GamepadLayout = (caps2 & 128) != 0
                                ? list[i].InputDeviceType != InputDeviceType.Gamepad
                                : null;
                        }
                    }
                }
                catch
                {
                    foreach (var info in list)
                    {
                        info.HasNfcReader = false;
                        info.HasGyroAux = false;
                        info.HasExtraGenericAxes = false;
                        info.TouchpadPressureSupported = null;
                        info.TouchpadClickSupported = null;
                        info.GamepadLayout = null;
                    }
                    // Cursor unreliable: do not read v4. The v2 catch has
                    // always done this; v3's did not need to until a tail was
                    // appended after it.
                    v1ExtOk = false;
                }
            }

            // v4 tail (raw axis counts). Same gating and same guarantees as
            // v2: only after a clean parse of everything before it, its own
            // try/catch, and an old peer that stops earlier simply leaves the
            // counts at 0, which the field documents as "same as NumAxes".
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV4Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                            list[i].RawAxisCount = data[o++];
                    }
                }
                catch
                {
                    foreach (var info in list)
                        info.RawAxisCount = 0;
                    v1ExtOk = false; // cursor unreliable: do not read v5
                }
            }

            // v5 tail: the sender's machine name. Its own guard; absence just
            // means an older peer and the label falls back to whatever LAN
            // discovery may have recorded.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV5Magic)
                    {
                        o++;
                        var nm = ReadString(data, ref o);
                        if (!string.IsNullOrWhiteSpace(nm)) peerMachineName = nm.Trim();
                    }
                }
                catch { peerMachineName = null; v1ExtOk = false; }
            }

            // v6 tail: the owner's real supported-button set. Its own guard.
            // Absence (an older peer) leaves the field null and the consumer
            // falls back to the dense range it always used.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV6Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                            list[i].SupportedButtonIndices = ReadButtonMask(data, ref o);
                    }
                }
                catch
                {
                    foreach (var info in list) info.SupportedButtonIndices = null;
                    v1ExtOk = false; // cursor unreliable: do not read v7
                }
            }

            // v7 tail: supported axes + SDL GUID. Its own guard, same as every
            // tail before it; an older peer leaves both at their defaults.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV7Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                        {
                            list[i].SupportedAxisIndices = ReadIndexMask(data, ref o);
                            list[i].SdlGuid = ReadString(data, ref o);
                        }
                    }
                }
                catch
                {
                    foreach (var info in list)
                    {
                        info.SupportedAxisIndices = null;
                        info.SdlGuid = null;
                    }
                    v1ExtOk = false; // cursor unreliable: do not read v8
                }
            }

            // v8 tail: the explicit-empty flags for the two sets above. Its own
            // guard. An older peer stops before it, which leaves both sets
            // reading dense exactly as they did before the tail existed.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV8Magic)
                    {
                        o++;
                        for (int i = 0; i < count; i++)
                        {
                            byte empties = data[o++];
                            if ((empties & 1) != 0) list[i].SupportedButtonIndices = Array.Empty<int>();
                            if ((empties & 2) != 0) list[i].SupportedAxisIndices = Array.Empty<int>();
                        }
                    }
                }
                catch
                {
                    // Undo a half-applied tail rather than leave a device
                    // claiming it has no controls on the strength of a
                    // truncated byte. Back to dense, which is what every peer
                    // without this tail already gets.
                    foreach (var info in list)
                    {
                        if (info.SupportedButtonIndices is { Length: 0 })
                            info.SupportedButtonIndices = null;
                        if (info.SupportedAxisIndices is { Length: 0 })
                            info.SupportedAxisIndices = null;
                    }
                    v1ExtOk = false; // cursor unreliable: do not read v9
                }
            }

            // v9 tail: analog key orders. Parsed whole before any row takes
            // one, so a malformed record costs every order and nothing else,
            // and a peer that stops earlier leaves them null (the catalog).
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV9Magic)
                    {
                        o++;
                        int records = data[o++];
                        var orders = new int[count][];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || orders[index] != null)
                                throw new InvalidOperationException("analog key order record");
                            int keys = ReadU16(data, ref o);
                            if (keys >= AnalogKeyInputState.CodeCount || keys * 2 > data.Length - o)
                                throw new InvalidOperationException("analog key order length");
                            var order = new int[keys];
                            var seen = new HashSet<int>();
                            for (int k = 0; k < keys; k++)
                            {
                                int code = ReadU16(data, ref o);
                                if (code <= 0 || code >= AnalogKeyInputState.CodeCount || !seen.Add(code))
                                    throw new InvalidOperationException("analog key code");
                                order[k] = code;
                            }
                            orders[index] = order;
                        }
                        for (int i = 0; i < count; i++)
                            if (orders[i] != null) list[i].AnalogKeyOrder = orders[i];
                    }
                }
                catch
                {
                    foreach (var info in list) info.AnalogKeyOrder = null;
                    v1ExtOk = false; // cursor unreliable: do not read v10
                }
            }

            // v10 tail: Bliss-Box rest masks. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV10Magic)
                    {
                        o++;
                        int records = data[o++];
                        var masks = new byte?[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || masks[index] != null)
                                throw new InvalidOperationException("rest mask record");
                            masks[index] = data[o++];
                        }
                        for (int i = 0; i < count; i++)
                            if (masks[i] != null) list[i].BlissBoxRestMask = masks[i];
                    }
                }
                catch
                {
                    foreach (var info in list) info.BlissBoxRestMask = null;
                    v1ExtOk = false; // cursor unreliable: do not read v11
                }
            }

            // v11 tail: DualShock 3 identities. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV11Magic)
                    {
                        o++;
                        int records = data[o++];
                        var ids = new string[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || ids[index] != null)
                                throw new InvalidOperationException("ds3 identity record");
                            string id = ReadString(data, ref o);
                            if (!IsWireIdentity(id))
                                throw new InvalidOperationException("ds3 identity");
                            ids[index] = id;
                        }
                        for (int i = 0; i < count; i++)
                            if (ids[i] != null) list[i].Ds3Identity = ids[i];
                    }
                }
                catch
                {
                    foreach (var info in list) info.Ds3Identity = null;
                    v1ExtOk = false; // cursor unreliable: do not read v12
                }
            }

            // v12 tail: capacitive sensor masks. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV12Magic)
                    {
                        o++;
                        int records = data[o++];
                        var masks = new int?[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || masks[index] != null)
                                throw new InvalidOperationException("capsense mask record");
                            masks[index] = data[o++];
                        }
                        for (int i = 0; i < count; i++)
                            if (masks[i] is int mask) list[i].CapSenseChannelMask = mask;
                    }
                }
                catch
                {
                    foreach (var info in list) info.CapSenseChannelMask = 0;
                    v1ExtOk = false; // cursor unreliable: do not read v13
                }
            }

            // v13 tail: the rows with voice phrases. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV13Magic)
                    {
                        o++;
                        int records = data[o++];
                        var voice = new bool[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || voice[index])
                                throw new InvalidOperationException("voice phrase record");
                            voice[index] = true;
                        }
                        for (int i = 0; i < count; i++)
                            if (voice[i]) list[i].HasVoicePhrases = true;
                    }
                }
                catch
                {
                    foreach (var info in list) info.HasVoicePhrases = null;
                    v1ExtOk = false; // cursor unreliable: do not read v14
                }
            }

            // v14 tail: the link, FIRMWARE and REV. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV14Magic)
                    {
                        o++;
                        int records = data[o++];
                        var texts = new (byte Link, string Firmware, string Revision)?[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || texts[index] != null)
                                throw new InvalidOperationException("dossier record");
                            byte link = data[o++];
                            if (link > 2) throw new InvalidOperationException("dossier link");
                            string firmware = ReadString(data, ref o);
                            string revision = ReadString(data, ref o);
                            if (firmware.Length > MaxDossierTextLength || revision.Length > MaxDossierTextLength)
                                throw new InvalidOperationException("dossier text");
                            texts[index] = (link, firmware, revision);
                        }
                        for (int i = 0; i < count; i++)
                            if (texts[i] is { } text)
                            {
                                list[i].OnBluetooth = text.Link == 0 ? null : text.Link == 2;
                                list[i].FirmwareText = text.Firmware;
                                list[i].ProductRevision = text.Revision;
                            }
                    }
                }
                catch
                {
                    foreach (var info in list)
                    {
                        info.OnBluetooth = null;
                        info.FirmwareText = null;
                        info.ProductRevision = null;
                    }
                    v1ExtOk = false; // cursor unreliable: do not read v15
                }
            }

            // v15 tail: Wii Balance Board calibrations. Same guarantees as v9.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV15Magic)
                    {
                        o++;
                        int records = data[o++];
                        var calibrations = new string[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || calibrations[index] != null)
                                throw new InvalidOperationException("balance calibration record");
                            calibrations[index] = Convert.ToHexString(data, o, BalanceCalibrationLength);
                            o += BalanceCalibrationLength;
                        }
                        for (int i = 0; i < count; i++)
                            if (calibrations[i] != null) list[i].BalanceCalibration = calibrations[i];
                    }
                }
                catch
                {
                    foreach (var info in list) info.BalanceCalibration = null;
                    v1ExtOk = false; // cursor unreliable: do not read v16
                }
            }

            // v16 tail: the traits. Same guarantees as v9. A record is taken
            // only once all of them are read, so a cut tail leaves every
            // device as an older owner's.
            if (v1ExtOk)
            {
                try
                {
                    if (o < data.Length && data[o] == DeviceListExtV16Magic)
                    {
                        o++;
                        int records = data[o++];
                        var traits = new byte?[count];
                        for (int r = 0; r < records; r++)
                        {
                            int index = data[o++];
                            if (index >= count || traits[index] != null)
                                throw new InvalidOperationException("traits record");
                            traits[index] = data[o++];
                        }
                        for (int i = 0; i < count; i++)
                            if (traits[i] is byte bits)
                            {
                                byte family = (byte)((bits >> 1) & 7);
                                list[i].ReadsSidewaysWheel = (bits & 1) == 0;
                                list[i].LabelFamily = family <= MaxLabelFamily ? family : (byte)0;
                                list[i].OwnsButtonSixteen = (bits & (1 << 4)) != 0;
                                list[i].SendsRelativeTotals = (bits & (1 << 5)) != 0;
                            }
                    }
                }
                catch { }
            }
            return list;
        }

        /// <summary>Writes a device's supported-button set as a compact
        /// bitmask, or a single 0 byte when the set is dense (which is the
        /// common case for everything that is not an SDL gamepad).</summary>
        private static void WriteButtonMask(List<byte> buf, RemotePeerDeviceInfo d)
            => WriteIndexMask(buf, d.SupportedButtonIndices, Math.Max(d.RawButtonCount, d.NumButtons));

        /// <summary>Writes a sparse index set as a compact bitmask, or a single
        /// 0 byte when the set is dense (the common case for anything that is
        /// not an SDL gamepad, which keeps a 256-key keyboard at one byte
        /// instead of thirty-two). A set as long as the count is dense only
        /// when it stays below the count: the six raw axes of
        /// <see cref="UnmappedRawInputs"/> read at 18 to 23.</summary>
        private static void WriteIndexMask(List<byte> buf, int[] idx, int dense)
        {
            int highest = -1;
            if (idx != null) foreach (int i in idx) if (i > highest) highest = i;
            if (highest < 0 || (idx.Length == dense && highest < dense))
            {
                buf.Add(0); // dense
                return;
            }
            int maskLen = Math.Min((highest / 8) + 1, 255);
            var mask = new byte[maskLen];
            foreach (int i in idx)
            {
                int by = i / 8;
                if (by < maskLen) mask[by] |= (byte)(1 << (i % 8));
            }
            buf.Add((byte)maskLen);
            buf.AddRange(mask);
        }

        /// <summary>True when a supported-index set says the device has NONE
        /// of that control, rather than saying nothing (null) or saying it has
        /// them all. WriteIndexMask spells all three as one 0 byte, so the v8
        /// tail carries this bit to tell the first case from the other two.
        /// A device whose dense count is zero is not "explicitly empty": empty
        /// and dense agree there, and the flag would cost a byte to say
        /// nothing.</summary>
        private static bool IsExplicitlyEmpty(int[] idx, int dense)
            => idx != null && idx.Length == 0 && dense > 0;

        private static int[] ReadIndexMask(byte[] data, ref int o) => ReadButtonMask(data, ref o);

        private static int[] ReadButtonMask(byte[] data, ref int o)
        {
            int maskLen = data[o++];
            if (maskLen == 0) return null; // dense: consumer keeps its fallback
            var list = new List<int>();
            for (int by = 0; by < maskLen; by++)
            {
                byte m = data[o++];
                for (int bit = 0; bit < 8; bit++)
                    if ((m & (1 << bit)) != 0) list.Add(by * 8 + bit);
            }
            return list.ToArray();
        }

        private static void WriteString(List<byte> buf, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            // The payload must match the u16 prefix exactly: writing the full
            // array past a clamped prefix desyncs every field after this string.
            int len = Math.Min(b.Length, ushort.MaxValue);
            WriteU16(buf, (ushort)len);
            buf.AddRange(new ArraySegment<byte>(b, 0, len));
        }

        private static string ReadString(byte[] data, ref int o)
        {
            int len = ReadU16(data, ref o);
            string s = Encoding.UTF8.GetString(data, o, len);
            o += len;
            return s;
        }

        private static void WriteU16(List<byte> buf, ushort v)
        {
            buf.Add((byte)(v & 0xFF));
            buf.Add((byte)(v >> 8));
        }

        private static ushort ReadU16(byte[] data, ref int o)
        {
            ushort v = (ushort)(data[o] | (data[o + 1] << 8));
            o += 2;
            return v;
        }

        private static void WriteU32(List<byte> buf, uint v)
        {
            buf.Add((byte)(v & 0xFF));
            buf.Add((byte)((v >> 8) & 0xFF));
            buf.Add((byte)((v >> 16) & 0xFF));
            buf.Add((byte)(v >> 24));
        }

        private static uint ReadU32(byte[] data, ref int o)
        {
            uint v = (uint)(data[o] | (data[o + 1] << 8) | (data[o + 2] << 16) | (data[o + 3] << 24));
            o += 4;
            return v;
        }
    }
}
