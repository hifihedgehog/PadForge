using System;
using System.Collections.Concurrent;
using PadForge.Engine;
using PadForge.Engine.RemoteLink;

namespace PadForge.Common.Input
{
    /// <summary>Routes each shared device's output through the connection that advertised it.</summary>
    internal static class RemoteLinkOutputRouter
    {
        public sealed class Target
        {
            public readonly string Fingerprint;
            public readonly byte LinkSlot;
            public readonly LinkConnectionLifetime Connection;
            public readonly RemotePeerDevice Owner;
            public readonly string DeviceId;
            internal readonly object Gate = new();
            internal byte[] Sony;
            internal (ushort, ushort, ushort, ushort, int, bool)? Vibration;
            /// <summary>The Falcon settings the last Vibration frame carried
            /// (#521), null for any other device.</summary>
            internal OutputEffectCodec.FalconTail? Falcon;
            internal byte[] Wheel;
            internal (float Hz, float Amp)? Tone;
            internal int? Player;
            internal int? Guide;
            internal (byte, byte, byte)? Light;
            internal long NfcDemandMs;
            internal long RingConDemandMs;
            internal long IrDemandMs;
            internal long MidiInputDemandMs;
            internal Target(string fingerprint, byte slot, LinkConnectionLifetime connection, RemotePeerDevice owner)
            {
                Fingerprint = fingerprint;
                LinkSlot = slot;
                Connection = connection;
                Owner = owner;
                DeviceId = owner?.Info.PeerLocalDeviceId;
            }
        }

        private static readonly ConcurrentDictionary<string, Target> _byPath = new(StringComparer.Ordinal);
        public static Action<string, byte, byte[]> SendOutput { get; set; }
        public static Action<string, byte, byte[]> SendAudio { get; set; }
        public static Action<string, byte, byte[]> SendSourceDemand { get; set; }
        public static Func<LinkConnectionLifetime, byte, string, byte[], bool> SendScopedOutput { get; set; }
        public static Func<LinkConnectionLifetime, byte, string, byte[], bool> SendScopedAudio { get; set; }
        public static Func<LinkConnectionLifetime, byte, string, byte[], bool> SendScopedDemand { get; set; }
        public const byte DemandKindNfc = 1;
        /// <summary>A live "Ring-Con Squeeze" or "Ring-Con Pull" mapping on the
        /// consumer (hifihedgehog/SDL#33 Part 13). An owner that predates it
        /// ignores the kind.</summary>
        public const byte DemandKindRingCon = 2;
        /// <summary>A live "IR Brightness" mapping on the consumer, the right
        /// Joy-Con camera's demand. An owner that predates it ignores the
        /// kind.</summary>
        public const byte DemandKindIr = 3;
        /// <summary>A created slot on the consumer has this MIDI input
        /// assigned. Under the legacy MIDI API the owner opens a port only
        /// while something uses it, and a peer's slot is such a use. An owner
        /// that predates it ignores the kind.</summary>
        public const byte DemandKindMidiInput = 4;
        public static int DeviceCount => _byPath.Count;
        public static bool IsPeerPath(string path) => !string.IsNullOrEmpty(path) && path.StartsWith("peer://", StringComparison.Ordinal);

        public static void ShipNfcDemand(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            lock (target.Gate)
            {
                long now = Environment.TickCount64;
                if (now - target.NfcDemandMs < 1000) return;
                if (Dispatch(target, LinkMessageType.SourceDemand, new[] { DemandKindNfc })) target.NfcDemandMs = now;
            }
        }

        public static void ShipIrDemand(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            lock (target.Gate)
            {
                long now = Environment.TickCount64;
                if (now - target.IrDemandMs < 1000) return;
                if (Dispatch(target, LinkMessageType.SourceDemand, new[] { DemandKindIr })) target.IrDemandMs = now;
            }
        }

        public static void ShipMidiInputDemand(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            lock (target.Gate)
            {
                long now = Environment.TickCount64;
                if (now - target.MidiInputDemandMs < 1000) return;
                if (Dispatch(target, LinkMessageType.SourceDemand, new[] { DemandKindMidiInput })) target.MidiInputDemandMs = now;
            }
        }

        public static void ShipRingConDemand(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            lock (target.Gate)
            {
                long now = Environment.TickCount64;
                if (now - target.RingConDemandMs < 1000) return;
                if (Dispatch(target, LinkMessageType.SourceDemand, new[] { DemandKindRingCon })) target.RingConDemandMs = now;
            }
        }

        public static void Register(string path, string fingerprint, byte slot)
            => Register(path, fingerprint, slot, null, null);

        public static void Register(string path, string fingerprint, byte slot,
            LinkConnectionLifetime connection, RemotePeerDevice owner)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(fingerprint)) return;
            _byPath[path] = new Target(fingerprint, slot, connection, owner);
        }

        public static void Unregister(string path)
        {
            if (!string.IsNullOrEmpty(path)) _byPath.TryRemove(path, out _);
        }

        public static void Unregister(string path, RemotePeerDevice owner)
        {
            if (string.IsNullOrEmpty(path) || !_byPath.TryGetValue(path, out var target)
                || !ReferenceEquals(target.Owner, owner)) return;
            ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<string, Target>>)_byPath)
                .Remove(new System.Collections.Generic.KeyValuePair<string, Target>(path, target));
        }

        public static void Clear()
        {
            _byPath.Clear();
            lock (_ownerLock)
            {
                _outputLease.Clear();
                _peerWroteLast.Clear();
            }
        }

        public static bool ShipSonyEffect(string path, ReadOnlySpan<byte> body)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                if (body.Length == 0) return true;
                if (target.Sony != null && body.SequenceEqual(target.Sony)) return true;
                if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeSonyEffect(body))) return false;
                target.Sony = body.ToArray();
                return true;
            }
        }

        /// <summary>Ships a peer row's combined force. A Novint Falcon's frame
        /// carries its slot's settings in <paramref name="falcon"/> (#521), and
        /// a change to them ships the frame as a change to the force
        /// does.</summary>
        public static bool ShipVibration(string path, Vibration vibration, OutputEffectCodec.FalconTail? falcon = null)
        {
            if (vibration == null || !_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate) return ShipVibration(target, vibration, falcon);
        }

        private static bool ShipVibration(Target target, Vibration vibration, OutputEffectCodec.FalconTail? falcon)
        {
            int signature = vibration.HasDirectionalData || vibration.HasConditionData
                ? unchecked((int)(vibration.EffectType * 31 + (uint)vibration.SignedMagnitude * 7
                    + vibration.Direction * 13 + vibration.Period)) : 0;
            bool active = vibration.LeftMotorSpeed != 0 || vibration.RightMotorSpeed != 0
                || vibration.LeftTriggerMotorSpeed != 0 || vibration.RightTriggerMotorSpeed != 0
                || vibration.HasDirectionalData || vibration.HasConditionData;
            var key = (vibration.LeftMotorSpeed, vibration.RightMotorSpeed, vibration.LeftTriggerMotorSpeed,
                vibration.RightTriggerMotorSpeed, signature, active);
            if (!vibration.HasDirectionalData && !vibration.HasConditionData && target.Vibration == key
                && Nullable.Equals(target.Falcon, falcon)) return true;
            if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeVibration(vibration, falcon))) return false;
            target.Vibration = key;
            target.Falcon = falcon;
            return true;
        }

        public static bool StopVibration(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                // A stop is never deduped away. Every other sticky family folds
                // a repeat, which is right for a held state and wrong for this
                // one: the output lane has no acknowledgement and no retry, so a
                // dropped datagram carrying a stop left the peer's pad running
                // until something else changed the value. A pad left rumbling is
                // the one case here with a hardware consequence. The latch gate
                // is unchanged, so a target with nothing running still answers
                // false and ships nothing. A Novint Falcon the slots held runs
                // its feel with no force playing (#521), so its stop is owed
                // too, and it tells the owner the slots let the Falcon go.
                bool falconHeld = target.Falcon is { Assigned: true };
                if (target.Vibration is not { Item6: true } && !falconHeld) return false;
                target.Vibration = default;
                return ShipVibration(target, new Vibration(),
                    falconHeld ? OutputEffectCodec.FalconTail.Unassigned : target.Falcon);
            }
        }

        /// <summary>One pulse of Identify's train to a peer row with no slot
        /// (#293), sent past the record of what this lane last sent. The poll
        /// sends such a row a stop whenever that record shows a level
        /// (InputManager.Step2), so a recorded pulse ended about a
        /// millisecond after it went out. A zero drops the record, so a slot
        /// the row gained during the train sends its level again instead of
        /// taking it as already sent.</summary>
        public static bool ShipIdentify(string path, ushort left, ushort right)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                if (left == 0 && right == 0) target.Vibration = default;
                return Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeVibration(
                    new Vibration { LeftMotorSpeed = left, RightMotorSpeed = right }));
            }
        }

        public static bool ShipWheel(string path, bool hasCond, bool dir, short force, short peak,
            int ac, uint effect, int period, short pc, short nc, short off, int db, int ps, int ns,
            int condGain, ushort rangeDeg, ushort ledMask, bool ledValid, bool rangeLeftToWheel = false,
            OutputEffectCodec.CenteringTail centering = default, bool forceBeside = false, WavePlacement placement = default)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            // The poll ships the frame on every pass. It is written into a
            // buffer on the stack and compared there, and an array is made
            // only for a frame that goes out.
            Span<byte> frame = stackalloc byte[OutputEffectCodec.WheelFrameMax];
            int length = OutputEffectCodec.EncodeWheel(frame, hasCond, dir, force, peak, ac, effect,
                period, pc, nc, off, db, ps, ns, condGain, rangeDeg, ledMask, ledValid, rangeLeftToWheel, centering, forceBeside, placement);
            ReadOnlySpan<byte> payload = frame[..length];
            lock (target.Gate)
            {
                if (target.Wheel != null && payload.SequenceEqual(target.Wheel)) return true;
                byte[] sent = payload.ToArray();
                if (!Dispatch(target, LinkMessageType.Output, sent)) return false;
                target.Wheel = sent;
                return true;
            }
        }

        public static bool ShipHapticTone(string path, float hz, float amplitude)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                if (amplitude <= 0 && target.Tone is { Amp: <= 0 }) return true;
                if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeHapticTone(hz, amplitude))) return false;
                target.Tone = (hz, amplitude);
                return true;
            }
        }

        public static bool ShipPlayerIndex(string path, int number)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                if (target.Player == number) return true;
                if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodePlayerIndex(number))) return false;
                target.Player = number;
                // The number paints a PS Move's sphere, so its color goes out
                // again behind it.
                target.Light = null;
                return true;
            }
        }

        public static bool ShipGuideLed(string path, int percent)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            percent = Math.Clamp(percent, 0, 100);
            lock (target.Gate)
            {
                if (target.Guide == percent) return true;
                if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeGuideLed(percent))) return false;
                target.Guide = percent;
                return true;
            }
        }

        /// <summary>The color of a PS Move's sphere on another PC.</summary>
        public static bool ShipLight(string path, byte red, byte green, byte blue)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                if (target.Light == (red, green, blue)) return true;
                if (!Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeLight(red, green, blue))) return false;
                target.Light = (red, green, blue);
                return true;
            }
        }

        public static bool ShipAudio(string path, byte[] pcm)
            => pcm != null && _byPath.TryGetValue(path, out var target)
                && Dispatch(target, LinkMessageType.Audio, pcm);

        private static bool Dispatch(Target target, LinkMessageType type, byte[] payload)
        {
            if (target.Connection != null)
            {
                var send = type switch
                {
                    LinkMessageType.Audio => SendScopedAudio,
                    LinkMessageType.SourceDemand => SendScopedDemand,
                    _ => SendScopedOutput
                };
                return send?.Invoke(target.Connection, target.LinkSlot, target.DeviceId, payload) == true;
            }
            var legacy = type switch
            {
                LinkMessageType.Audio => SendAudio,
                LinkMessageType.SourceDemand => SendSourceDemand,
                _ => SendOutput
            };
            if (legacy == null) return false;
            legacy(target.Fingerprint, target.LinkSlot, payload);
            return true;
        }

        // ── Owner-side output lease (#138 sole-writer guard) ─────────────────────────
        // A device physically on THIS machine can be both shared out to a peer AND mapped
        // to a local slot. Output can't merge (no sane blend of two lightbar colors or two
        // rumble commands), so exactly one source may feed the hardware. The lease
        // arbitrates with zero new protocol: a relayed output frame IS the claim.
        // OnRemoteOutputReceived stamps the LOCAL device path here per frame; while the
        // stamp is fresh the owner's local output chokepoints (PlayStationEffectWriter / Step2)
        // skip their writes, so the inbound relay is the sole writer. A fight needs both
        // sides active at once, but an active remote keeps the stamp fresh — so the remote
        // wins while active and the local pipeline resumes only after the remote falls
        // quiet (~OutputLeaseMs), when it isn't writing anyway. The realistic lend case
        // (device not also mapped locally) has no local writer, so there's no fight at all.
        // Known edge: a remote that sets a sticky state once (held lightbar) then goes
        // silent lets the lease lapse — the deduped ship sends it once — and the local
        // pipeline can repaint it. Closing that needs a map-time explicit lease (new
        // protocol); demand-expiry is the first cut. Keyed case-insensitively since the
        // stamp and the check resolve the device path from different sites.
        private static readonly ConcurrentDictionary<string, long> _outputLease = new(StringComparer.OrdinalIgnoreCase);
        private const long OutputLeaseMs = 3000;

        /// <summary>Called with a local path when a peer's lease on it starts,
        /// after the lease is recorded. Any thread.</summary>
        internal static Action<string> Claimed;

        /// <summary>Owner: a relayed output frame arrived for this LOCAL shared device,
        /// so a remote game is driving it. Refreshes the sole-writer lease.</summary>
        public static bool ClaimOutput(string localDevicePath, string peerFingerprint = null)
        {
            if (string.IsNullOrEmpty(localDevicePath)) return false;
            bool starts;
            lock (_ownerLock)
            {
                // A frame decoded before its peer's last session dropped, and
                // claiming after the release, would re-own the device for a peer
                // that is gone, with nothing left to release it. Membership is
                // asked here, under the same lock the release takes, so a claim
                // either precedes the removal (and the release that follows it
                // cleans up) or sees no session and is refused.
                if (!string.IsNullOrEmpty(peerFingerprint) && !PeerHasSession(peerFingerprint)) return false;
                long now = Environment.TickCount64;
                starts = !_outputLease.TryGetValue(localDevicePath, out long was) || now - was > OutputLeaseMs;
                _outputLease[localDevicePath] = now;
                _peerWroteLast[localDevicePath] = peerFingerprint ?? string.Empty;
            }
            if (starts) Claimed?.Invoke(localDevicePath);
            return true;
        }

        // Claim, release and takeover are one critical section (#402): a release
        // that compared a peer's record and then removed by key alone could
        // delete another peer's newer claim, and its fresh lease with it.
        private static readonly object _ownerLock = new object();

        /// <summary>Owner: whether a peer has a live session right now, answered
        /// by the link server from its connection list. Connect and drop
        /// EVENTS are not used for this: their order across threads is not the
        /// order of membership, and a late drop notice after a reconnect, or a
        /// late connect notice after a revoke, mis-marked the peer for the
        /// life of a session. Unset (no link server) means every peer counts
        /// as connected, which is the pre-#402 behavior.</summary>
        public static Func<string, bool> IsPeerConnected { get; set; }

        private static bool PeerHasSession(string peerFingerprint)
        {
            var q = IsPeerConnected;
            if (q == null) return true;
            try { return q(peerFingerprint); } catch { return false; }
        }

        // Who wrote the device's output last, and which peer (#402). A peer
        // holding an unchanged rumble ships it once (the dedup above), so its
        // lease lapses while its rumble is still meant. The owner's zero-slot
        // stop asks this, not the lease, before ending a rumble on a device
        // with no local assignments: peer-written output is the peer's to end.
        // Released when the local pipeline takes over (the lease policy: a
        // mapped local output may take the device back once the lease lapses),
        // when the peer's last session drops, when the device stops being
        // shared, and on Clear. A peer that leaves mid-rumble sent no zero,
        // and without those releases its rumble would stand forever.
        private static readonly ConcurrentDictionary<string, string> _peerWroteLast = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Owner: the local output pipeline is taking this device
        /// back (its lease lapsed and a local slot writes). The peer is no
        /// longer the last writer.</summary>
        public static void NoteLocalWrite(string localDevicePath)
        {
            if (string.IsNullOrEmpty(localDevicePath)) return;
            lock (_ownerLock) _peerWroteLast.TryRemove(localDevicePath, out _);
        }

        /// <summary>Owner: true when a peer's relayed frame was the last thing
        /// written to this LOCAL device, whether or not its lease is still fresh.</summary>
        public static bool PeerWroteLast(string localDevicePath)
        {
            if (string.IsNullOrEmpty(localDevicePath)) return false;
            lock (_ownerLock) return _peerWroteLast.ContainsKey(localDevicePath);
        }

        /// <summary>Owner: the peer's last session dropped. Every device it wrote
        /// last is released, lease and ownership, so the local pipeline's
        /// zero-slot stop may end what the peer left running. Another peer's
        /// newer claim on the same device is left alone. A release that arrives
        /// after the peer has a NEW session (the old drop's notice delivered
        /// late) does nothing: membership, not the notice, decides.</summary>
        public static void ReleasePeer(string peerFingerprint)
        {
            if (string.IsNullOrEmpty(peerFingerprint)) return;
            lock (_ownerLock)
            {
                if (PeerHasSession(peerFingerprint)) return;
                foreach (var kv in _peerWroteLast.ToArray())
                {
                    if (!string.Equals(kv.Value, peerFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                    _peerWroteLast.TryRemove(kv.Key, out _);
                    _outputLease.TryRemove(kv.Key, out _);
                }
            }
        }

        /// <summary>Owner: whether a connected peer still holds this LOCAL device:
        /// the one that asserted what it plays on, or the one that wrote it
        /// last. Unset membership counts every peer as connected.</summary>
        public static bool PeerKeepsDevice(string localDevicePath, string assertedBy)
        {
            lock (_ownerLock)
            {
                if (!string.IsNullOrEmpty(assertedBy) && PeerHasSession(assertedBy)) return true;
                return !string.IsNullOrEmpty(localDevicePath)
                    && _peerWroteLast.TryGetValue(localDevicePath, out var last)
                    && !string.IsNullOrEmpty(last) && PeerHasSession(last);
            }
        }

        /// <summary>Owner: this local device is no longer shared out. Whatever a
        /// peer wrote to it is no longer the peer's to hold.</summary>
        public static void ReleaseDevice(string localDevicePath)
        {
            if (string.IsNullOrEmpty(localDevicePath)) return;
            lock (_ownerLock)
            {
                _peerWroteLast.TryRemove(localDevicePath, out _);
                _outputLease.TryRemove(localDevicePath, out _);
            }
        }

        /// <summary>How many times this PC's pass has written a wheel's
        /// range, auto-center or LEDs, by path. The owner's record of what a
        /// peer last set on the wheel holds the count it saw, so a peer's
        /// settings go back on a wheel the local pass wrote in between.</summary>
        private static readonly ConcurrentDictionary<string, int> _localWheelSettings = new(StringComparer.OrdinalIgnoreCase);

        public static void NoteLocalWheelSettings(string localDevicePath)
        {
            if (!string.IsNullOrEmpty(localDevicePath))
                _localWheelSettings.AddOrUpdate(localDevicePath, 1, static (_, count) => count + 1);
        }

        public static int LocalWheelSettings(string localDevicePath)
            => !string.IsNullOrEmpty(localDevicePath) && _localWheelSettings.TryGetValue(localDevicePath, out int count) ? count : 0;

        /// <summary>Owner: true while a peer's relay holds the output lease on this LOCAL
        /// device, so the local output pipeline must skip its write (the relay is the sole
        /// writer). Always false for an unshared device.</summary>
        public static bool IsClaimedByPeer(string localDevicePath) =>
            !string.IsNullOrEmpty(localDevicePath)
            && _outputLease.TryGetValue(localDevicePath, out var t)
            && Environment.TickCount64 - t <= OutputLeaseMs;

    }
}
