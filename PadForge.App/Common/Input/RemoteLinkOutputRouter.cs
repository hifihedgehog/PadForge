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
            internal readonly HeldFrame Vibration = new(), Wheel = new(), Sony = new(firstGapMs: 60);
            /// <summary>The player's number, the guide light and the color of a
            /// PS Move's sphere.</summary>
            internal readonly HeldFrame Number = new(), GuideLight = new(), Sphere = new(firstGapMs: 60);
            /// <summary>What the last frames set going: the slots' level or
            /// force, a pulse of Identify, and a wheel's force, condition or
            /// centering.</summary>
            internal bool Runs, Pulses, WheelRuns;
            /// <summary>The Falcon settings the last Vibration frame carried
            /// (#521), null for any other device.</summary>
            internal OutputEffectCodec.FalconTail? Falcon;
            /// <summary>The auto-center level of the last Wheel frame.</summary>
            internal int WheelAc;
            internal (float Hz, float Amp)? Tone;
            internal int? Player;
            internal int? Guide;
            internal (byte, byte, byte)? Light;
            internal long NfcDemandMs;
            internal long RingConDemandMs;
            internal long IrDemandMs;
            internal long MidiInputDemandMs;
            /// <summary>The other PC reads the steady force a wave swings
            /// around (<see cref="LinkConnectionLifetime.PeerReadsWavePlacement"/>).</summary>
            internal bool ReadsWavePlacement => Connection?.PeerReadsWavePlacement != false;
            internal Target(string fingerprint, byte slot, LinkConnectionLifetime connection, RemotePeerDevice owner)
            {
                Fingerprint = fingerprint;
                LinkSlot = slot;
                Connection = connection;
                Owner = owner;
                DeviceId = owner?.Info.PeerLocalDeviceId;
            }
        }

        /// <summary>
        /// The last frame of a kind sent to a device, and when it goes out
        /// again. The link has no acknowledgement and no retry, so a frame can
        /// be lost and nobody learns of it. While a force moves, its next frame
        /// makes up for that. The last one after a change has none behind it, a
        /// stop above all, so it goes out three times more: 20, 60 and 140 ms
        /// after the change.
        /// </summary>
        /// <param name="firstGapMs">How long the frame waits before the first
        /// of the three. The frames of a Sony pad or a PS Move whose light
        /// moves follow each other 31 to 47 ms apart (UserEffectsDispatcher), so
        /// the last one waits 60 ms and goes out after 60, 100 and 180
        /// ms.</param>
        internal sealed class HeldFrame(int firstGapMs = 20)
        {
            private const int Times = 3;
            private readonly int[] _gapsMs = [firstGapMs, 40, 80];
            internal byte[] Sent { get; private set; }
            private long _sentAt, _restsUntil;
            private int _repeats = Times;

            /// <summary>One of the three is still to go out.</summary>
            internal bool Repeats => _repeats < Times;

            /// <summary>The link refused a frame a moment ago
            /// (<see cref="Refused"/>).</summary>
            internal bool Rests(long now) => now < _restsUntil;

            /// <summary>Whether the frame goes out again now: one of the three,
            /// or its renewal each <paramref name="renewMs"/>, where 0 is
            /// none.</summary>
            internal bool IsDue(long now, int renewMs)
                => !Rests(now) && (Repeats && now - _sentAt >= _gapsMs[_repeats] || renewMs > 0 && now - _sentAt >= renewMs);

            internal void Changed(byte[] frame, long now)
            {
                Sent = frame;
                _sentAt = now;
                _restsUntil = 0;
                _repeats = 0;
            }

            internal void SentAgain(long now)
            {
                _sentAt = now;
                if (Repeats) _repeats++;
            }

            /// <summary>The link refuses a frame while the network adapter is
            /// away for a moment. A stop and a repeat are tried again after a
            /// pause and not on every pass.</summary>
            internal void Refused(long now) => _restsUntil = now + 100;

            internal void EndRepeats() => _repeats = Times;
        }

        private static readonly ConcurrentDictionary<string, Target> _byPath = new(StringComparer.Ordinal);
        /// <summary>The clock the repeats of a frame go by.</summary>
        internal static Func<long> Clock = static () => Environment.TickCount64;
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
                // The body stands behind the byte that names the frame.
                if (target.Sony.Sent is { } last && body.SequenceEqual(last.AsSpan(1))) return true;
                return ShipChange(target, target.Sony, OutputEffectCodec.EncodeSonyEffect(body));
            }
        }

        /// <summary>Sends the last frames of a device again when they are due
        /// (<see cref="HeldFrame"/>): a Sony pad's effect, the player's number,
        /// the guide light and the color of a PS Move's sphere. Each is made
        /// when it changes and not on every pass, so the force pass asks for
        /// their repeats. A force or a level is repeated by the call that ships
        /// it.</summary>
        public static void RepeatLastFrames(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            if (!(target.Sony.Repeats || target.Number.Repeats || target.GuideLight.Repeats || target.Sphere.Repeats)) return;
            lock (target.Gate)
            {
                SendAgain(target, target.Sony);
                // The number paints the sphere there, so the color goes out
                // again behind it and is repeated from there on.
                if (SendAgain(target, target.Number) && target.Light != null)
                {
                    Dispatch(target, LinkMessageType.Output, target.Sphere.Sent);
                    target.Sphere.Changed(target.Sphere.Sent, Clock());
                }
                SendAgain(target, target.GuideLight);
                SendAgain(target, target.Sphere);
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
            // Written on the stack and compared there, as a wheel's frame is.
            Span<byte> frame = stackalloc byte[OutputEffectCodec.VibrationFrameMax];
            int length = OutputEffectCodec.EncodeVibration(frame, vibration, falcon, target.ReadsWavePlacement);
            bool force = vibration.HasDirectionalData || vibration.HasConditionData;
            if (!ShipHeld(target, target.Vibration, frame[..length], force ? ForceRenewMs : 0)) return false;
            target.Runs = force || vibration.LeftMotorSpeed != 0 || vibration.RightMotorSpeed != 0
                || vibration.LeftTriggerMotorSpeed != 0 || vibration.RightTriggerMotorSpeed != 0;
            target.Falcon = falcon;
            return true;
        }

        /// <summary>How often a force or a condition effect that stands on a pad
        /// goes out again. It keeps the other PC's hold on the pad
        /// (<see cref="OutputLeaseMs"/>), so a slot there does not take the pad
        /// back under a force that still plays, and it reaches a pad that
        /// refused it before.</summary>
        private const int ForceRenewMs = 100;

        /// <summary>Sends a force frame that is another than the last one, and
        /// the last one again when it is due (<see cref="HeldFrame"/>), from the
        /// array it went out in. Answers false when the link refused a new
        /// frame, which the next pass then sends. The caller holds the target's
        /// gate.</summary>
        private static bool ShipHeld(Target target, HeldFrame held, ReadOnlySpan<byte> frame, int renewMs)
        {
            if (held.Sent != null && frame.SequenceEqual(held.Sent))
            {
                SendAgain(target, held, renewMs);
                return true;
            }
            return ShipChange(target, held, frame.ToArray());
        }

        /// <summary>Sends a frame that is another than the last one of its kind.
        /// Answers false when the link refused it, and then the last one stays.
        /// The caller holds the target's gate.</summary>
        private static bool ShipChange(Target target, HeldFrame held, byte[] frame)
        {
            if (!Dispatch(target, LinkMessageType.Output, frame)) return false;
            held.Changed(frame, Clock());
            return true;
        }

        /// <summary>Sends the last frame of a kind again when it is due. Answers
        /// whether it went out.</summary>
        private static bool SendAgain(Target target, HeldFrame held, int renewMs = 0)
        {
            if (!held.Repeats && renewMs == 0) return false;
            long now = Clock();
            if (!held.IsDue(now, renewMs)) return false;
            bool sent = Dispatch(target, LinkMessageType.Output, held.Sent);
            if (sent) held.SentAgain(now);
            else held.Refused(now);
            return sent;
        }

        /// <summary>Stops what the slots left running on a peer row that has no
        /// slot any more. Answers whether a stop went out. With nothing running
        /// it sends the last frames that are due again, a wheel's too, whose
        /// stop goes out once from StopNativeWheel.</summary>
        public static bool StopVibration(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                // A Novint Falcon the slots held runs its feel with no force
                // playing (#521), so its stop is owed too, and it tells the
                // owner the slots let the Falcon go.
                bool falconHeld = target.Falcon is { Assigned: true };
                if (!target.Runs && !falconHeld)
                {
                    SendAgain(target, target.Vibration);
                    SendAgain(target, target.Wheel);
                    return false;
                }
                // A stop the link refuses stays owed.
                long now = Clock();
                if (target.Vibration.Rests(now)) return false;
                if (ShipVibration(target, new Vibration(),
                    falconHeld ? OutputEffectCodec.FalconTail.Unassigned : target.Falcon)) return true;
                target.Vibration.Refused(now);
                return false;
            }
        }

        /// <summary>One pulse of Identify's train to a peer row with no slot
        /// (#293), sent past the record of what this lane last sent. The poll
        /// sends such a row a stop whenever that record shows a level
        /// (InputManager.Step2), so a recorded pulse ended about a
        /// millisecond after it went out. A stop that is still to be repeated
        /// would cut the pulse short, so its repeats end here. A zero is
        /// recorded and repeated as any stop, and a slot the row gained during
        /// the train sends its level again behind it.</summary>
        public static bool ShipIdentify(string path, ushort left, ushort right)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            lock (target.Gate)
            {
                bool pulse = left != 0 || right != 0;
                if (pulse) target.Vibration.EndRepeats();
                byte[] frame = OutputEffectCodec.EncodeVibration(new Vibration { LeftMotorSpeed = left, RightMotorSpeed = right });
                if (!Dispatch(target, LinkMessageType.Output, frame)) return false;
                target.Pulses = pulse;
                if (pulse) return true;
                target.Vibration.Changed(frame, Clock());
                target.Runs = false;
                return true;
            }
        }

        public static bool ShipWheel(string path, bool hasCond, bool dir, short force, short peak,
            int ac, uint effect, int period, short pc, short nc, short off, int db, int ps, int ns,
            int condGain, ushort rangeDeg, ushort ledMask, bool ledValid, bool rangeLeftToWheel = false,
            OutputEffectCodec.CenteringTail centering = default, bool forceBeside = false, WavePlacement placement = default, WheelWave wave = default)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            if (!target.ReadsWavePlacement)
            {
                // Such a PC gets the stronger of the wave and its steady
                // force (OutputEffectCodec.WithoutPlacement).
                if (Math.Abs((int)placement.Offset) > Math.Abs((int)peak))
                    (force, peak, effect, period) = (placement.Offset, 0, FfbEffectTypes.Const, 0);
                placement = default;
            }
            // The poll ships the frame on every pass. It is written into a
            // buffer on the stack and compared there, and an array is made
            // only for a frame that goes out.
            Span<byte> frame = stackalloc byte[OutputEffectCodec.WheelFrameMax];
            int length = OutputEffectCodec.EncodeWheel(frame, hasCond, dir, force, peak, ac, effect,
                period, pc, nc, off, db, ps, ns, condGain, rangeDeg, ledMask, ledValid, rangeLeftToWheel, centering, forceBeside, placement, wave);
            lock (target.Gate)
            {
                if (!ShipHeld(target, target.Wheel, frame[..length], renewMs: 0)) return false;
                target.WheelRuns = hasCond || force != 0 || peak != 0 || placement.Offset != 0 || wave.Peak != 0 || !centering.IsEmpty;
                target.WheelAc = ac;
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
                if (!ShipChange(target, target.Number, OutputEffectCodec.EncodePlayerIndex(number))) return false;
                target.Player = number;
                // The number paints a PS Move's sphere, so its color goes out
                // again behind it.
                target.Light = null;
                return true;
            }
        }

        /// <summary>Sends number 0 to a pad on another PC that was sent a
        /// number or a color, once. It rests with that number's light or color
        /// there, as a pad of that PC's own without a slot does.</summary>
        internal static void LetGoOfPlayer(string path)
        {
            if (!_byPath.TryGetValue(path, out var target)) return;
            lock (target.Gate)
                if (target.Player is > 0 || target.Light != null) ShipPlayerIndex(path, 0);
        }

        public static bool ShipGuideLed(string path, int percent)
        {
            if (!_byPath.TryGetValue(path, out var target)) return false;
            percent = Math.Clamp(percent, 0, 100);
            lock (target.Gate)
            {
                if (target.Guide == percent) return true;
                if (!ShipChange(target, target.GuideLight, OutputEffectCodec.EncodeGuideLed(percent))) return false;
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
                if (!ShipChange(target, target.Sphere, OutputEffectCodec.EncodeLight(red, green, blue))) return false;
                target.Light = (red, green, blue);
                return true;
            }
        }

        public static bool ShipAudio(string path, byte[] pcm)
            => pcm != null && _byPath.TryGetValue(path, out var target)
                && Dispatch(target, LinkMessageType.Audio, pcm);

        /// <summary>The thread that ends the link, while it does
        /// (<see cref="StopEverything"/>).</summary>
        private static System.Threading.Thread _ending;

        /// <summary>
        /// Tells everything this PC drives on another PC to stop, and then
        /// takes the senders away. The other PC gets no word that the link
        /// ends. It notices after 15 seconds, and until then a wheel would pull
        /// and a pad would shake there. Nothing can repeat a stop once the
        /// senders are gone, so each one goes out three times at once. No other
        /// thread's frame goes out from the first of them on, so no force of a
        /// game that plays on lands behind them. A device that holds nothing
        /// gets none, since the other PC may play on it itself.
        /// </summary>
        /// <param name="sonyPads">Stops the Sony pads that still shake, whose
        /// frames UserEffectsDispatcher makes. It comes last, so a pad's stop
        /// lands behind the frame of it that was still to be repeated.</param>
        internal static void StopEverything(Action sonyPads)
        {
            System.Threading.Volatile.Write(ref _ending, System.Threading.Thread.CurrentThread);
            try
            {
                foreach (var target in _byPath.Values)
                    lock (target.Gate) Stop(target);
                sonyPads();
            }
            catch { /* the link ends whatever a device does */ }
            finally
            {
                SendOutput = null;
                SendSourceDemand = null;
                SendAudio = null;
                SendScopedOutput = null;
                SendScopedAudio = null;
                SendScopedDemand = null;
                System.Threading.Volatile.Write(ref _ending, null);
            }
        }

        /// <summary>The stops of one device: a wheel's with its auto-center
        /// level, a pad's or a Falcon's, and a tone's. A stop that has repeats
        /// left may not have arrived, so it goes out too, and so does the last
        /// effect of a Sony pad.</summary>
        private static void Stop(Target target)
        {
            if (target.WheelRuns || target.Wheel.Repeats)
                Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeWheel(false, false, 0, 0, target.WheelAc,
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, rangeLeftToWheel: true));
            if (target.Runs || target.Pulses || target.Vibration.Repeats || target.Falcon is { Assigned: true })
                Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeVibration(new Vibration(),
                    target.Falcon == null ? null : OutputEffectCodec.FalconTail.Unassigned));
            if (target.Tone is { Amp: > 0 })
                Dispatch(target, LinkMessageType.Output, OutputEffectCodec.EncodeHapticTone(0, 0));
            if (target.Sony.Repeats) Dispatch(target, LinkMessageType.Output, target.Sony.Sent);
        }

        private static bool Dispatch(Target target, LinkMessageType type, byte[] payload)
        {
            var ending = System.Threading.Volatile.Read(ref _ending);
            if (ending == null) return Send(target, type, payload);
            if (ending != System.Threading.Thread.CurrentThread) return false;
            bool sent = false;
            for (int i = 0; i < 3; i++) sent |= Send(target, type, payload);
            return sent;
        }

        private static bool Send(Target target, LinkMessageType type, byte[] payload)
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
        // Known edge: a remote that sets a sticky state (held lightbar) and sends no more
        // than its repeats (HeldFrame) lets the lease lapse, and the local pipeline can
        // repaint it. Closing that needs a map-time explicit lease (new protocol).
        // Demand-expiry is the first cut. Keyed case-insensitively since the stamp and
        // the check resolve the device path from different sites.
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
        // holding an unchanged rumble sends no more than its repeats
        // (HeldFrame), so its lease lapses while its rumble is still meant. The
        // owner's zero-slot stop asks this, not the lease, before ending a rumble
        // on a device with no local assignments: peer-written output is the
        // peer's to end.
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
