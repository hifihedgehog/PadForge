using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PadForge.Engine.RemoteLink
{
    public sealed class LinkDeviceInventory : IReadOnlyList<RemotePeerDeviceInfo>
    {
        private readonly RemotePeerDeviceInfo[] _items;
        private readonly Dictionary<string, object> _sourceIdentities;
        public long Revision { get; }
        public LinkDeviceInventory(long revision, IEnumerable<RemotePeerDeviceInfo> items,
            IReadOnlyDictionary<string, object> sourceIdentities = null)
        {
            Revision = revision;
            _items = items.Select(item => item.CloneForSlot(item.Slot)).ToArray();
            _sourceIdentities = sourceIdentities?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
        internal object SourceIdentity(string deviceId)
            => _sourceIdentities != null && _sourceIdentities.TryGetValue(deviceId, out var source) ? source : null;
        public int Count => _items.Length;
        public RemotePeerDeviceInfo this[int index] => _items[index];
        public IEnumerator<RemotePeerDeviceInfo> GetEnumerator() => ((IEnumerable<RemotePeerDeviceInfo>)_items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class LinkHandshakeProgress
    {
        private int _inventorySendStarted;
        internal bool InventorySendStarted => Volatile.Read(ref _inventorySendStarted) != 0;
        internal void MarkInventorySendStarted() => Volatile.Write(ref _inventorySendStarted, 1);
    }

    internal sealed class LinkExposureSnapshot : IReadOnlyList<RemotePeerDeviceInfo>
    {
        internal long ServerGeneration { get; set; }
        internal LinkReconnectAuthorization Reconnect { get; set; }
        internal LinkHandshakeProgress HandshakeProgress { get; set; }
        internal Func<CancellationToken, LinkAdmission> AdmissionFactory { get; set; }
        /// <summary>How long the two PCs may take to exchange keys. Null is as long
        /// as the call may take.</summary>
        internal TimeSpan? ExchangeTime { get; set; }
        /// <summary>This PC's clock, which the handshake tells the other PC. Null
        /// tells none.</summary>
        internal Func<DateTimeOffset> Clock { get; set; }

        // What became of the one call that this list was prepared for.
        /// <summary>The other PC, once the keys are exchanged, the Stopwatch's
        /// time stamp of that, and by how much the other PC's clock is ahead of
        /// this one's. The call has reached a PC then, and a call on another path
        /// would reach the same one.</summary>
        internal sealed record Reached(byte[] Fingerprint, long At, TimeSpan Ahead);
        private Reached _peer;
        internal Reached Peer { get => Volatile.Read(ref _peer); set => Volatile.Write(ref _peer, value); }
        /// <summary>How long the call's channel goes on confirming after the call
        /// has ended.</summary>
        internal TimeSpan StaysFor { get; set; }
        /// <summary>Whether the call ended because the other PC stopped
        /// answering.</summary>
        internal bool WentSilent { get; set; }

        internal readonly LinkSlotReservations Reservations;
        internal readonly LinkDeviceInventory Source;
        internal readonly RemotePeerDeviceInfo[] Wire;
        internal LinkExposureSnapshot(IReadOnlyList<RemotePeerDeviceInfo> source)
        {
            if (source is LinkExposureSnapshot original)
            {
                ServerGeneration = original.ServerGeneration;
                Reconnect = original.Reconnect;
                HandshakeProgress = original.HandshakeProgress;
                AdmissionFactory = original.AdmissionFactory;
                ExchangeTime = original.ExchangeTime;
                Clock = original.Clock;
            }
            Source = source is LinkExposureSnapshot prepared ? prepared.Source
                : source as LinkDeviceInventory ?? new LinkDeviceInventory(0, source ?? Array.Empty<RemotePeerDeviceInfo>());
            Reservations = new LinkSlotReservations();
            if (!Reservations.TryPrepare(Source, out Wire, out var active))
                throw new LinkConnectionException("The local device inventory exceeds the link address space.");
            Reservations.Publish(active);
        }
        public int Count => Wire.Length;
        public RemotePeerDeviceInfo this[int index] => Wire[index];
        public IEnumerator<RemotePeerDeviceInfo> GetEnumerator() => ((IEnumerable<RemotePeerDeviceInfo>)Wire).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class LinkReconnectAuthorization
    {
        private readonly byte[] _peerKey;
        private readonly Func<bool> _authorized;
        internal LinkReconnectAuthorization(byte[] peerKey, Func<bool> authorized)
        {
            _peerKey = (byte[])peerKey.Clone();
            _authorized = authorized;
        }
        internal bool CanPublish => _authorized();
        internal bool Allows(byte[] peerKey) => CanPublish && peerKey.AsSpan().SequenceEqual(_peerKey);
    }

    internal sealed class LinkSourceBinding
    {
        internal string DeviceId { get; }
        internal byte Slot { get; }
        internal object SourceIdentity { get; }
        internal LinkSourceBinding(string deviceId, byte slot, object sourceIdentity)
        { DeviceId = deviceId; Slot = slot; SourceIdentity = sourceIdentity; }
    }

    internal sealed class LinkSlotReservations
    {
        private readonly Dictionary<string, byte> _reserved = new(StringComparer.Ordinal);
        private Dictionary<byte, LinkSourceBinding> _active = new();
        internal int ReservedCount => _reserved.Count;
        internal Dictionary<byte, LinkSourceBinding> Active => Volatile.Read(ref _active);

        internal bool TryPrepare(IReadOnlyList<RemotePeerDeviceInfo> source,
            out RemotePeerDeviceInfo[] wire, out Dictionary<byte, LinkSourceBinding> active)
            => TryPrepare(source, out wire, out active, out _);

        /// <param name="added">The ids this call reserved slots for, so a list
        /// that is never sent can give them back (<see cref="Release"/>).</param>
        internal bool TryPrepare(IReadOnlyList<RemotePeerDeviceInfo> source,
            out RemotePeerDeviceInfo[] wire, out Dictionary<byte, LinkSourceBinding> active,
            out List<string> added)
        {
            wire = null;
            active = null;
            added = null;
            if (source.Count > 255) return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in source)
                if (item == null || string.IsNullOrEmpty(item.PeerLocalDeviceId) || !ids.Add(item.PeerLocalDeviceId))
                    throw new LinkConnectionException("Invalid local device identity.");
            int needed = ids.Count(id => !_reserved.ContainsKey(id));
            if (256 - _reserved.Count < needed) return false;
            var used = new HashSet<byte>(_reserved.Values);
            wire = new RemotePeerDeviceInfo[source.Count];
            active = new Dictionary<byte, LinkSourceBinding>();
            for (int i = 0; i < source.Count; i++)
            {
                var item = source[i];
                if (!_reserved.TryGetValue(item.PeerLocalDeviceId, out byte slot))
                {
                    int free = item.Slot;
                    if (used.Contains((byte)free))
                    {
                        free = 0;
                        while (used.Contains((byte)free)) free++;
                    }
                    slot = (byte)free;
                    _reserved.Add(item.PeerLocalDeviceId, slot);
                    (added ??= new List<string>()).Add(item.PeerLocalDeviceId);
                    used.Add(slot);
                }
                wire[i] = item.CloneForSlot(slot);
                var inventory = source as LinkDeviceInventory ?? (source as LinkExposureSnapshot)?.Source;
                object sourceIdentity = inventory?.SourceIdentity(item.PeerLocalDeviceId);
                // Unrelated inventory changes retain this source's activation identity.
                active.Add(slot, Active.TryGetValue(slot, out var current) && current.DeviceId == item.PeerLocalDeviceId
                    && ReferenceEquals(current.SourceIdentity, sourceIdentity)
                    ? current : new LinkSourceBinding(item.PeerLocalDeviceId, slot, sourceIdentity));
            }
            return true;
        }

        /// <summary>Gives back the slots <see cref="TryPrepare"/> reserved for
        /// a list that was never sent. The peer never saw those ids, and they
        /// count against the 256 slots, so an oversized list resubmitted with
        /// new ids exhausted them and forced a rekey.</summary>
        internal void Release(List<string> added)
        {
            if (added == null) return;
            foreach (string id in added) _reserved.Remove(id);
        }

        internal void Publish(Dictionary<byte, LinkSourceBinding> active)
        {
            var current = Active;
            if (current.Count == active.Count
                && active.All(pair => current.TryGetValue(pair.Key, out var binding) && ReferenceEquals(binding, pair.Value))) return;
            Volatile.Write(ref _active, active);
        }
        internal bool TrySlot(string id, out byte slot)
        {
            if (_reserved.TryGetValue(id, out slot) && Active.TryGetValue(slot, out var current))
                return string.Equals(id, current.DeviceId, StringComparison.Ordinal);
            return false;
        }
    }

    public sealed class LinkConnectionLifetime
    {
        /// <summary>Held for one effect from its checks to the end of its
        /// write to the device. <see cref="_commitGate"/> is let go before the
        /// write, which can take 16 ms on a Bluetooth pad: this PC's own
        /// controller frames to the same peer used to wait for it. It is taken
        /// before <see cref="_commitGate"/> and never while that one is
        /// held.</summary>
        private readonly object _effectGate = new();
        private readonly object _commitGate = new();
        private readonly object _sendGate = new();
        private readonly Func<bool> _isCurrent;
        private readonly Func<LinkMessageType, byte, ulong, byte[], bool> _send;
        private readonly LinkSlotReservations _local;
        private readonly ConcurrentDictionary<(byte Slot, int Family), uint> _effects = new();
        private readonly Dictionary<byte, string> _peerReservations = new();
        private Dictionary<byte, string> _peerActive = new();
        private readonly Dictionary<byte, uint> _peerInputFloor = new();
        private volatile bool _retired;
        private readonly bool _peerReadsFullLists;
        private long _localRevision;
        private bool _hasPeerInventory;
        private uint _peerInventorySequence;
        public string PeerFingerprint { get; }
        public bool IsCurrent => !_retired && _isCurrent();

        /// <summary>Whether the peer reads the steady force that a wave of a
        /// force frame swings around (<see cref="OutputEffectCodec"/>).</summary>
        public bool PeerReadsWavePlacement { get; }

        /// <param name="peerReadsFullLists">The peer runs 3.6.0 or later
        /// (<see cref="LinkConnectionResult.PeerReadsFullLists"/>). An older one
        /// gets the basic records within the 4 KB its UDP loop reads.</param>
        /// <param name="peerReadsWavePlacement">The peer runs 7.0.0 or later.
        /// An older one gets the wave or the steady force, whichever is
        /// stronger.</param>
        internal LinkConnectionLifetime(string fingerprint, LinkExposureSnapshot exposure, Func<bool> isCurrent,
            Func<LinkMessageType, byte, ulong, byte[], bool> send, bool peerReadsFullLists = true, bool peerReadsWavePlacement = true)
        {
            PeerFingerprint = fingerprint;
            _local = exposure.Reservations;
            _localRevision = exposure.Source.Revision;
            _isCurrent = isCurrent;
            _send = send;
            _peerReadsFullLists = peerReadsFullLists;
            PeerReadsWavePlacement = peerReadsWavePlacement;
        }

        /// <summary>TooLarge: the list is past what this peer reads, so
        /// nothing was sent and the peer keeps the list it has. Its bindings
        /// stay the ones it was told.</summary>
        internal enum InventoryResult { Sent, Unavailable, Stale, Exhausted, TooLarge }

        internal InventoryResult PublishLocalInventory(IReadOnlyList<RemotePeerDeviceInfo> source)
        {
            lock (_sendGate)
            {
                RemotePeerDeviceInfo[] wire;
                Dictionary<byte, LinkSourceBinding> active;
                List<string> added;
                long revision = (source as LinkDeviceInventory)?.Revision ?? 0;
                lock (_commitGate)
                {
                    if (!IsCurrent) return InventoryResult.Unavailable;
                    if (revision != 0 && revision <= _localRevision) return InventoryResult.Stale;
                    if (!_local.TryPrepare(source, out wire, out active, out added)) return InventoryResult.Exhausted;
                }
                // A list goes as one UDP datagram, or in pieces to a peer that
                // reads them (DeviceListPieces). A peer older than 3.6.0
                // reads 4 KB of it and parses the records alone. A list past
                // what the peer reads went out anyway, and the peer dropped
                // every update after connect.
                var payload = _peerReadsFullLists
                    ? LinkConnection.EncodeDeviceList(wire, tailBudget: LinkConnection.MaxListPayload)
                    : LinkConnection.EncodeBasicDeviceList(wire);
                if (payload.Length > (_peerReadsFullLists
                        ? LinkConnection.MaxListPayload : LinkConnection.OldPeerPayloadBudget))
                {
                    lock (_commitGate) _local.Release(added);
                    return InventoryResult.TooLarge;
                }
                Dictionary<byte, LinkSourceBinding> previous;
                lock (_commitGate)
                {
                    if (!IsCurrent) return InventoryResult.Unavailable;
                    previous = _local.Active;
                    _local.Publish(active);
                }
                bool sent = false;
                try { sent = _send(LinkMessageType.DeviceList, 0, NowUs(), payload); }
                finally
                {
                    if (!sent) lock (_commitGate) _local.Publish(previous);
                }
                if (!sent) return InventoryResult.Unavailable;
                lock (_commitGate)
                {
                    if (!IsCurrent) return InventoryResult.Unavailable;
                    _local.Publish(active);
                    _localRevision = revision;
                }
                return InventoryResult.Sent;
            }
        }

        internal IReadOnlyDictionary<byte, LinkSourceBinding> CaptureInputBindings() => _local.Active;

        internal LinkSourceBinding CaptureLocalBinding(byte slot)
            => _local.Active.TryGetValue(slot, out var binding) ? binding : null;

        private bool IsCurrentBinding(LinkSourceBinding binding)
            => binding != null && ReferenceEquals(binding, CaptureLocalBinding(binding.Slot));

        /// <summary>What went out last for one slot, and how often it went out
        /// again.</summary>
        private struct LastInput
        {
            internal LinkSourceBinding Binding;
            internal byte[] Payload;
            internal int Again;
            internal ulong At;
        }

        /// <summary>A state that stays the same goes out three more times, in case
        /// it got lost, and then about 20 times a second in place of 125. At that
        /// pace the headers alone take 60 kbit/s for each device. The other PC goes
        /// on with the last state it has, a moving mouse's too, so it misses
        /// nothing.</summary>
        private const int MostAgain = 3;
        private const ulong StillUs = 45_000;
        private readonly LastInput[] _lastInputs = new LastInput[256];

        /// <summary>False when nothing went out, also when the other PC has this
        /// state already.</summary>
        /// <param name="payload">Kept, so nobody writes to it any more.</param>
        internal bool SendInput(IReadOnlyDictionary<byte, LinkSourceBinding> bindings, string sourceId, byte[] payload, ulong timestamp)
        {
            lock (_sendGate)
            {
                byte slot;
                LinkSourceBinding captured;
                lock (_commitGate)
                    if (!IsCurrent || !_local.TrySlot(sourceId, out slot)
                        || !bindings.TryGetValue(slot, out captured) || !IsCurrentBinding(captured)) return false;
                ref var last = ref _lastInputs[slot];
                bool same = ReferenceEquals(last.Binding, captured) && payload.AsSpan().SequenceEqual(last.Payload);
                if (same && last.Again >= MostAgain && timestamp - last.At < StillUs) return false;
                if (!_send(LinkMessageType.Input, slot, timestamp, payload)) return false;
                last = new LastInput { Binding = captured, Payload = payload, Again = same ? last.Again + 1 : 0, At = timestamp };
                return true;
            }
        }

        internal bool Send(LinkMessageType type, byte slot, byte[] payload, ulong timestamp = 0, string deviceId = null)
        {
            lock (_sendGate)
            {
                lock (_commitGate)
                {
                    if (!IsCurrent) return false;
                    if (deviceId != null && (!_peerActive.TryGetValue(slot, out var current) || current != deviceId)) return false;
                }
                return _send(type, slot, timestamp == 0 ? NowUs() : timestamp, payload);
            }
        }

        internal string LocalDeviceId(byte slot) => CaptureLocalBinding(slot)?.DeviceId;

        internal bool TryApplyInput(byte slot, uint sequence, Action action)
        {
            lock (_commitGate)
            {
                if (!IsCurrent || !_peerActive.ContainsKey(slot)) return false;
                if (_peerInputFloor.TryGetValue(slot, out uint floor) && !AntiReplayWindow.IsAfter(sequence, floor))
                    return false;
                action();
                return true;
            }
        }

        internal bool TryCommit(LinkSourceBinding binding, uint sequence, int family, Action action)
        {
            lock (_effectGate)
            {
                lock (_commitGate)
                {
                    if (!IsCurrent || !IsCurrentBinding(binding)) return false;
                    if (family is >= 1 and <= (int)OutputEffectCodec.Kind.Light)
                    {
                        var key = (binding.Slot, family);
                        if (_effects.TryGetValue(key, out uint previous) && !AntiReplayWindow.IsAfter(sequence, previous)) return false;
                        _effects[key] = sequence;
                    }
                }
                action();
                return true;
            }
        }

        internal bool IsLatest(LinkSourceBinding binding, uint sequence, int family)
            => IsCurrent && IsCurrentBinding(binding)
                && _effects.TryGetValue((binding.Slot, family), out uint current) && current == sequence;

        internal bool TryCommitLatest(LinkSourceBinding binding, uint sequence, int family, Action action)
        {
            // A newer effect takes the same gate, so this one stays the latest until its write is over.
            lock (_effectGate)
            {
                if (!IsLatest(binding, sequence, family)) return false;
                action();
                return true;
            }
        }

        internal bool AcceptPeerInventory(IReadOnlyList<RemotePeerDeviceInfo> devices, uint sequence,
            bool initial, out bool conflict, Action apply = null)
        {
            lock (_commitGate)
            {
                conflict = false;
                if (_retired || (!initial && !IsCurrent)) return false;
                if (!initial && _hasPeerInventory && !AntiReplayWindow.IsAfter(sequence, _peerInventorySequence)) return false;
                var slots = new HashSet<byte>();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var device in devices)
                {
                    if (device == null || string.IsNullOrEmpty(device.PeerLocalDeviceId)
                        || !slots.Add(device.Slot) || !ids.Add(device.PeerLocalDeviceId)) return false;
                    if (_peerReservations.TryGetValue(device.Slot, out var id)
                        && !string.Equals(id, device.PeerLocalDeviceId, StringComparison.Ordinal)) conflict = true;
                }
                if (conflict) return false;
                foreach (var device in devices)
                {
                    _peerReservations[device.Slot] = device.PeerLocalDeviceId;
                    if (!initial && !_peerActive.ContainsKey(device.Slot)) _peerInputFloor[device.Slot] = sequence;
                }
                _peerActive = devices.ToDictionary(device => device.Slot, device => device.PeerLocalDeviceId);
                if (!initial) { _hasPeerInventory = true; _peerInventorySequence = sequence; }
                apply?.Invoke();
                return true;
            }
        }

        /// <summary>Ends the connection. From here on every frame is refused,
        /// and when this returns, no effect is being written any more.</summary>
        public void Retire()
        {
            lock (_commitGate) _retired = true;
            lock (_effectGate) { }      // waits for the write that passed its checks before
        }

        private static ulong NowUs() => (ulong)(System.Diagnostics.Stopwatch.GetTimestamp()
            * (1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
    }

    public sealed class LinkIncomingFrame
    {
        internal LinkSourceBinding Binding { get; }
        public LinkConnectionLifetime Connection { get; }
        public LinkMessageType Type { get; }
        public byte Slot { get; }
        public string DeviceId { get; }
        public uint Sequence { get; }
        public byte[] Payload { get; }
        public string PeerFingerprint => Connection.PeerFingerprint;
        internal LinkIncomingFrame(LinkConnectionLifetime connection, LinkMessageType type, byte slot,
            uint sequence, byte[] payload)
        {
            Connection = connection;
            Type = type;
            Slot = slot;
            Sequence = sequence;
            Binding = connection.CaptureLocalBinding(slot);
            DeviceId = Binding?.DeviceId;
            Payload = payload;
        }
        public bool TryCommit(int family, Action action)
            => Connection.TryCommit(Binding, Sequence, family, action);
        public LinkEffectTicket Ticket(int family) => new(this, family);
    }

    public sealed class LinkEffectTicket
    {
        private readonly LinkIncomingFrame _frame;
        private readonly int _family;
        internal LinkEffectTicket(LinkIncomingFrame frame, int family) { _frame = frame; _family = family; }
        public bool IsCurrent => _frame.Connection.IsLatest(_frame.Binding, _frame.Sequence, _family);
        public bool TryCommit(Action action) => _frame.Connection.TryCommitLatest(
            _frame.Binding, _frame.Sequence, _family, action);
    }
}
