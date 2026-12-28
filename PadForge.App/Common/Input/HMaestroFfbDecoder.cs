using System;
using System.Collections.Generic;
using HIDMaestro;
using PadForge.Engine;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Decodes raw HID PID effect packets (delivered via HIDMaestro's
    /// HMOutputPacket on HMOutputSource.HidOutput) into per-effect state and
    /// aggregates running effects into a single <see cref="Vibration"/> for
    /// the physical FFB device. One instance per Extended virtual controller.
    ///
    /// The forces that run at once are one force (<see cref="ForcesAtOnce"/>).
    /// It drives <see cref="Vibration.Direction"/> and
    /// <see cref="Vibration.SignedMagnitude"/>, or a condition effect that is
    /// stronger does. Running effects are polar-split into left/right motor
    /// scalars for rumble-only physical devices, and the strongest condition
    /// effect (spring/damper/etc.) passes through to
    /// <see cref="Vibration.ConditionAxes"/>.
    ///
    /// Report IDs match the layout in <see cref="HMaestroFfbDescriptor"/>:
    /// 0x11 Set Effect, 0x12 Set Envelope, 0x13 Set Condition, 0x14 Set Periodic,
    /// 0x15 Set Constant, 0x16 Set Ramp, 0x1A Effect Operation, 0x1B Block Free,
    /// 0x1C Device Control, 0x1D Device Gain.
    /// </summary>
    internal sealed class HMaestroFfbDecoder
    {
        private const byte MaxSimultaneousEffects = 16;
        private const ushort RamPoolSize = 0xFFFF;

        private readonly Dictionary<byte, EffectState> _effects = new();
        // (left << 16) | right, written atomically because Apply also
        // runs on the SDK receive thread while TickFfb reads on the
        // poll thread.
        private int _lastComputedPack;

        /// <summary>The last game-authored motor pair Apply computed
        /// from the PID effect set (#236 LFE parity). Never sourced
        /// from the shared Vibration object, so the bass-shaker path
        /// inherits the decoder's provenance.</summary>
        public (ushort Left, ushort Right) LastComputedMotors
        {
            get
            {
                int p = System.Threading.Volatile.Read(ref _lastComputedPack);
                return ((ushort)(p >> 16), (ushort)p);
            }
        }

        private byte _deviceGain = 255;
        private readonly object _lock = new();
        private readonly HMController _controller;
        private byte _lastEbi;
        private PidStateFlags _stateFlags = PidStateFlags.ActuatorsEnabled | PidStateFlags.ActuatorPower;
        // Wall-clock anchor of the current Device Pause; 0 when not paused.
        // Continue shifts every running effect's StartTicks past the paused
        // span so durations freeze instead of expiring mid-pause.
        private long _pauseStartTicks;

        // Per-report magnitude scaling, derived from the descriptor at construction.
        // Canonical PID FFB descriptors declare Magnitude as 16-bit signed with
        // LogicalMin/Max = ±10000 (matches PhysicalMin/Max). Hand-authored
        // descriptors (Microsoft SideWinder Force Feedback 2) shrink the field:
        //   Set Constant — 16-bit signed, Logical ±255   (PhysicalMax/LogicalMax = 39.2x)
        //   Set Periodic — 8-bit unsigned, Logical 0..255 (39.2x), Offset packed at d[2]
        // Apply expects EffectState.Magnitude in canonical units, so we scale
        // wire magnitudes into that range here. Without this, SideWinder's
        // small-range constants produce ~1.6 % force, and its 8-bit periodic
        // magnitudes overflow when read as 16-bit (concatenating magnitude +
        // offset bytes) and saturate Apply's clamp at +10000 regardless of the
        // game's intended amplitude.
        private readonly double _constantMagScale;
        // Per-RID magnitude format for Set Periodic (0x6E) and Set Ramp
        // Force (0x74). Different RIDs can have completely different field
        // shapes:
        //   SideWinder RID 0x14 (Set Periodic Magnitude):    8-bit, unsigned,
        //                                                    LogMax=255 → scale ≈ 39.2
        //   SideWinder RID 0x16 (Set Ramp Start and End):    8-bit, signed,
        //                                                    LogMax=127 → scale ≈ 78.7
        //   Canonical  RID 0x14 (Set Periodic Magnitude):    16-bit unsigned,
        //                                                    LogMax=10000 → scale 1.0
        // Storing one shared scale lost the unsigned-vs-signed distinction
        // and let last-write-wins clobber the right scale for the wrong RID,
        // which inverted the SideWinder intense-sine magnitude.
        private readonly struct PeriodicFmt
        {
            public PeriodicFmt(bool mag8Bit, bool magSigned, double scale, bool isRamp)
            { Mag8Bit = mag8Bit; MagSigned = magSigned; Scale = scale; IsRamp = isRamp; }
            public bool Mag8Bit { get; }
            public bool MagSigned { get; }
            public double Scale { get; }
            public bool IsRamp { get; }
        }
        private readonly Dictionary<byte, PeriodicFmt> _periodicFormats = new();

        public HMaestroFfbDecoder(HMController controller)
            : this(controller, descriptorHex: null) { }

        public HMaestroFfbDecoder(HMController controller, string descriptorHex)
        {
            _controller = controller;
            ParseFfbScales(descriptorHex, out _constantMagScale);
        }

        /// <summary>Publish initial PID state. Call from HMaestroVirtualController.Connect()
        /// AFTER the controller is constructed. Without these initial publishes the SDK
        /// returns STATUS_NO_SUCH_DEVICE for the Pool Report and DirectInput cleanly
        /// concludes "no FFB" — so this is the gate that turns the Custom-VID device
        /// into a real DirectInput PID FFB device on the wire.
        ///
        /// Pool + State only. Block Load is driver-owned: HM v1.1.37+ allocates
        /// the EBI and writes BL fields synchronously inside the SetFeature(0x11)
        /// IOCTL handler, and HM's own --keep-alive probe (commit 341d014) shows
        /// that publishing only Pool + State is sufficient for FfbTest to succeed.
        /// A pre-publish via the legacy PublishPidBlockLoad override appears to
        /// leave the device in a state that crashes pid!PID_DownloadEffect on
        /// FfbTest's first CreateEffect — the same "pre-FfbTest HID activity
        /// corrupts state" pattern the HM probe hit and worked around by running
        /// FfbTest before any HidP introspection.</summary>
        public void PublishInitialState()
        {
            if (_controller == null) return;
            try
            {
                _controller.PublishPidPool(
                    ramPoolSize: RamPoolSize,
                    simultaneousEffectsMax: MaxSimultaneousEffects,
                    deviceManagedPool: true,
                    sharedParameterBlocks: true);
                _controller.PublishPidState(0, _stateFlags);
            }
            catch
            {
                // Best-effort: HM SDK throws if the controller is mid-tear-down
                // or the shared section couldn't be mapped. Either way the
                // device just won't be picked up by DirectInput as an FFB
                // device, which is the same fall-through behavior as a
                // non-FFB device.
            }
        }

        /// <summary>Handle a HidD_SetFeature write from the host. Currently only
        /// the Create New Effect Feature report (ID 0x11) needs handling — game
        /// writes [effectType:1, byteCountRemaining:2] via SetFeature. As of
        /// HM v1.1.37 the driver atomically allocates the EBI and writes Block
        /// Load fields synchronously inside its SetFeature(0x11) IOCTL handler
        /// before completing the IRP, so by the time this notification arrives
        /// (8 ms-ish later via the SDK's poll loop) the BL is already canonical.
        /// We just read it back and wire the EBI into our effect-tracking
        /// dictionary.</summary>
        public void OnHidFeature(byte reportId, ReadOnlySpan<byte> data)
        {
            _applyDirty = true;
            if (_controller == null) return;
            if (reportId != HMaestroFfbDescriptor.OutputReportId.SetEffect) return;
            if (data.Length < 1) return;

            byte effectType = data[0];
            HMPidBlockLoad bl = _controller.GetCurrentPidBlockLoad();
            if (bl.LoadStatus != PidLoadStatus.Success) return;

            lock (_lock)
            {
                var es = new EffectState { Type = MapEffectType(effectType) };
                _effects[bl.EffectBlockIndex] = es;
                _lastEbi = bl.EffectBlockIndex;
                Number(es, isNew: true);
            }
        }

        // ── Parameters without an effect's number ───────────────────────────
        // HIDMaestro's description of the controller has no Block Load report,
        // so Windows numbers its effects itself, and it gives the number in Set
        // Effect and in Effect Operation alone. The reports with an effect's
        // parameters carry the number 0. One call to DirectInput writes its
        // reports in a row: the parameters, then Set Effect, then the start,
        // each of them where the game asked for it. A game that changes the
        // parameters of an effect that plays, and nothing else, sends no number
        // at all (SetParameters with DIEP_TYPESPECIFICPARAMS and no start). Wheel
        // programs steer that way (irFFB.cpp, line 249).
        //
        // So a report without a number changes the playing effect of its kind at
        // once. When a number follows it and is another effect's, the values
        // are that one's, and the playing effect gets its own back.

        /// <summary>The kinds of parameter reports. Effects of a kind share
        /// one.</summary>
        private enum Kind { Constant, Ramp, Periodic, Condition, Envelope, Any }

        /// <summary>How long after its values an effect's number still counts
        /// as the same call's. The reports of a call were 0.6 ms apart at the
        /// most when measured. Those that make a new effect came up to 24 ms
        /// apart with every processor of the PC busy, and a new effect takes its
        /// values however late its number comes.</summary>
        private const int OneCallMs = 5;

        /// <summary>What the last report of a kind said that came without a
        /// number.</summary>
        private sealed class Unnumbered(Kind kind)
        {
            public readonly Kind Kind = kind;
            public readonly EffectState Values = new();
            /// <summary>The playing effect that took it, and what that one had.</summary>
            public EffectState Taker;
            public readonly EffectState Before = new();
            /// <summary>An effect of the kind was playing.</summary>
            public bool OnePlayed;
            /// <summary>No effect has claimed it with its number.</summary>
            public bool Open;
            public long At, Order;
        }

        // By kind, the envelope last: it comes after the strength it goes with.
        private readonly Unnumbered[] _unnumbered =
            { new(Kind.Constant), new(Kind.Ramp), new(Kind.Periodic), new(Kind.Condition), new(Kind.Envelope) };
        private long _order;
        // What the report before this one and this one said, where they came
        // without a number.
        private Unnumbered _justBefore, _just;

        private static Kind KindOf(uint type) => type switch
        {
            FfbEffectTypes.None => Kind.Any,   // a type that never came
            FfbEffectTypes.Const => Kind.Constant,
            FfbEffectTypes.Ramp => Kind.Ramp,
            FfbEffectTypes.Spring or FfbEffectTypes.Damper or FfbEffectTypes.Inertia or FfbEffectTypes.Friction => Kind.Condition,
            _ => Kind.Periodic,
        };

        private static bool Fits(Kind report, uint type)
            => KindOf(type) is var kind && (kind == report || kind == Kind.Any || report == Kind.Envelope && kind != Kind.Condition);

        /// <summary>The playing effect that a report without a number changes:
        /// the only one of its kind. Of several steady forces or waves it is the
        /// one that the game has been changing that way, so a steering force
        /// goes on beside a push. Else there is no telling, and none is
        /// changed.</summary>
        private EffectState PlayingOne(Kind kind, out bool onePlayed)
        {
            EffectState one = null, steered = null;
            int playing = 0, changed = 0;
            foreach (var kv in _effects)
            {
                var es = kv.Value;
                if (!es.Running || !Fits(kind, es.Type)) continue;
                playing++;
                one = es;
                if (!es.ChangedAsItPlays) continue;
                changed++;
                steered = es;
            }
            onePlayed = playing > 0;
            if (playing == 1) return one;
            return changed == 1 && kind is Kind.Constant or Kind.Ramp or Kind.Periodic ? steered : null;
        }

        /// <summary>The values of a report without a number, which its decoder
        /// has put in <see cref="Unnumbered.Values"/>.</summary>
        private void WithoutANumber(Unnumbered said)
        {
            // Those before it were claimed by no number, so they changed the
            // effect that took them.
            if (said.Open && said.Taker != null) said.Taker.ChangedAsItPlays = true;
            // An envelope goes where the strength of the same call went.
            if (said.Kind == Kind.Envelope && _justBefore is { Kind: not Kind.Envelope and not Kind.Condition } strength
                && EffectClock.NowMs - strength.At <= OneCallMs)
                (said.Taker, said.OnePlayed) = (strength.Taker, strength.OnePlayed);
            else
                said.Taker = PlayingOne(said.Kind, out said.OnePlayed);
            said.Open = true;
            said.At = EffectClock.NowMs;
            said.Order = ++_order;
            _just = said;
            if (said.Taker == null) return;
            said.Before.CopyFrom(said.Taker);
            said.Taker.Take(said.Values, said.Kind);
        }

        /// <summary>An effect's number has come. What the reports before it said
        /// without one is this effect's.</summary>
        private void Number(EffectState es, bool isNew = false)
        {
            long now = EffectClock.NowMs, since = 0;
            foreach (var said in _unnumbered)
            {
                if (!said.Open || !Fits(said.Kind, es.Type) || said.Order < since) continue;
                // Later than one call, it was for an effect that played. A new
                // effect never comes without the values of its kind.
                if (said.OnePlayed && now - said.At > OneCallMs && !(isNew && KindOf(es.Type) == said.Kind)) continue;
                said.Open = false;
                since = said.Order;
                if (said.Taker == es) continue;
                said.Taker?.Take(said.Before, said.Kind);
                // Two conditions in a row are no two axes where this effect, or
                // the playing one beside a new effect, has one: the playing
                // effect was changed first, and then came this one's.
                if (said.Kind == Kind.Condition && said.Values.ConditionAxisCount == 2
                    && (es.ConditionAxisCount != 0 ? es : said.Taker)?.ConditionAxisCount == 1)
                {
                    if (said.Taker?.ConditionAxisCount == 1) said.Taker.SetAxis(0, said.Values.ConditionAxes[0]);
                    es.SetAxis(0, said.Values.ConditionAxes[1]);
                    continue;
                }
                es.Take(said.Values, said.Kind);
            }
        }

        /// <summary>The effect that a parameter report with a number is about.
        /// Its Set Effect may be still to come.</summary>
        private EffectState Numbered(byte ebi)
        {
            var es = GetOrCreate(ebi);
            es.HasItsOwn = true;
            return es;
        }

        private EffectState ValuesFor(byte ebi, Kind kind) => ebi == 0 ? _unnumbered[(int)kind].Values : Numbered(ebi);

        /// <summary>Decode an HM HID-output packet and update internal effect state.
        /// Caller passes the report ID and the packet payload (no leading ID byte —
        /// HMOutputPacket already separates ReportId from Data).</summary>
        public void OnHidOutput(byte reportId, ReadOnlySpan<byte> data)
        {
            _applyDirty = true;
            try
            {
                lock (_lock)
                {
                    (_justBefore, _just) = (_just, null);
                    // The RIDs whose format the descriptor gave (Set
                    // Periodic and Set Ramp Force) take priority over the
                    // canonical hardcoded IDs.
                    if (_periodicFormats.TryGetValue(reportId, out var fmt))
                    {
                        if (fmt.IsRamp)
                            DecodeSetRamp(reportId, data);
                        else
                            DecodeSetPeriodic(reportId, data);
                        return;
                    }

                    switch (reportId)
                    {
                        case HMaestroFfbDescriptor.OutputReportId.SetEffect:        DecodeSetEffect(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.SetEnvelope:      DecodeSetEnvelope(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.SetCondition:     DecodeSetCondition(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.SetPeriodic:      DecodeSetPeriodic(reportId, data); break;
                        case HMaestroFfbDescriptor.OutputReportId.SetConstantForce: DecodeSetConstant(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.SetRampForce:     DecodeSetRamp(reportId, data); break;
                        case HMaestroFfbDescriptor.OutputReportId.EffectOperation:  DecodeEffectOperation(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.BlockFree:        DecodeBlockFree(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.DeviceControl:    DecodeDeviceControl(data); break;
                        case HMaestroFfbDescriptor.OutputReportId.DeviceGain:       DecodeDeviceGain(data); break;
                    }
                }
            }
            catch
            {
                // Decoder errors are recoverable: a malformed packet just
                // doesn't update effect state. The next well-formed packet
                // re-syncs.
            }
        }

        /// <summary>Aggregate running effects into the supplied Vibration.
        /// Mirrors the v2 ApplyMotorOutput polar-split + dominant-effect-passthrough.</summary>
        // Recompute gate: game packets mark dirty (OnHidFeature/OnHidOutput
        // mutate effect state), and finite-duration effects need one apply
        // at their earliest expiry. A delayed effect needs one at its first
        // force, and a ramp or a fade one at each step of its way. Between
        // those points, re-running Apply
        // recomputed the identical projection under the lock at poll rate.
        // x64: aligned long reads/writes are atomic; Volatile pairs the
        // publish with the poll-thread read.
        private volatile bool _applyDirty = true;
        private long _nextDueTick;   // 0 = none pending

        /// <summary>Poll-tick entry: runs the full Apply only when effect
        /// state changed, or when a finite effect's expiry, the end of a
        /// start delay or the next step of a moving strength is due. Skipping is
        /// byte-identical: vib retains the last computed values and
        /// LastComputedMotors is unchanged.</summary>
        public void ApplyIfDue(Vibration vib)
        {
            if (!_applyDirty)
            {
                long due = System.Threading.Volatile.Read(ref _nextDueTick);
                if (due == 0 || EffectClock.NowMs < due) return;
            }
            Apply(vib);
        }

        /// <summary>The constant, ramp and periodic effects of one pass, made
        /// into the one force a device plays. A game adds a shake or a second
        /// push to the steering force and expects both, as DirectInput mixes
        /// them. Steady forces add up as pushes, each from its own side, and a
        /// wave on their line swings around the sum. Of two waves, and of a
        /// wave and a steady force from another side, the stronger plays: an
        /// effect a device runs has one direction and one shape. One force by
        /// itself is passed on as the game set it.</summary>
        private struct ForcesAtOnce
        {
            private int _steadies;
            private double _x, _y;
            private double _steadyMag, _waveMag;
            private ForceEffect _steady, _wave;

            /// <param name="most">What the effect pushes at the most, unsigned.</param>
            public void Add(in ForceEffect force, double most)
            {
                if (ForceFeedbackState.IsPeriodicEffect(force.EffectType))
                {
                    if (most > _waveMag) (_waveMag, _wave) = (most, force);
                    return;
                }
                _steadies++;
                double from = AngleOf(force.Direction);
                _x += force.SignedMagnitude * Math.Sin(from);
                _y += force.SignedMagnitude * Math.Cos(from);
                if (most > _steadyMag) (_steadyMag, _steady) = (most, force);
            }

            /// <summary>Whether the device's one force is made of several
            /// effects.</summary>
            public readonly bool Mixed => _steadies > 1 || _steadies == 1 && _waveMag > 0;

            public readonly ForceEffect One()
            {
                if (!Mixed) return _waveMag > 0 ? _wave : _steady;
                double sum = Math.Sqrt(_x * _x + _y * _y);
                if (_waveMag > 0)
                {
                    if (OnTheLineOf(_wave.Direction, sum, out double middle))
                        return _wave with { WavePlacement = _wave.WavePlacement with { Offset = Held(_wave.WavePlacement.Offset + middle) } };
                    if (_waveMag > Math.Min(sum, 10000)) return _wave;
                }
                // The strongest one's side is kept, so the sign turns and not
                // the direction as the sum goes through zero.
                if (OnTheLineOf(_steady.Direction, sum, out double level))
                    return new ForceEffect(FfbEffectTypes.Const, Held(level), _steady.Direction, 0);
                double side = Math.Atan2(_x, _y);
                if (side < 0) side += 2.0 * Math.PI;
                return new ForceEffect(FfbEffectTypes.Const, Held(sum), (ushort)Math.Round(side / (2.0 * Math.PI) * 32767.0), 0);
            }

            private static double AngleOf(ushort direction) => direction / 32767.0 * 2.0 * Math.PI;

            private static short Held(double level) => (short)Math.Clamp(Math.Round(level), -10000, 10000);

            /// <summary>The steady sum along a direction, signed, and whether
            /// it lies on that line: to a degree and a half, since games round
            /// their directions.</summary>
            private readonly bool OnTheLineOf(ushort direction, double sum, out double along)
            {
                double from = AngleOf(direction);
                along = _x * Math.Sin(from) + _y * Math.Cos(from);
                double across = _x * Math.Cos(from) - _y * Math.Sin(from);
                return Math.Abs(across) <= Math.Max(1.0, sum * 0.026);
            }
        }

        public void Apply(Vibration vib)
        {
            if (vib == null) return;
            _applyDirty = false;
            long nextDue = 0;

            double leftSum = 0, rightSum = 0;
            uint dominantType = 0;
            double dominantMag = 0;
            short dominantSignedMag = 0;
            ushort dominantDir = 0;
            uint dominantPeriod = 0;
            WavePlacement dominantWave = default;
            EffectState conditionEffect = null;
            double conditionMag = 0;
            short conditionLevel = 0;
            ForcesAtOnce forces = default;
            ForceEffect force = default;
            ConditionAxisData spring = default, damper = default, inertia = default, friction = default;

            lock (_lock)
            {
                // Device Pause (2026-07-25 audit): playback AND effect
                // clocks freeze. Skipping the whole loop keeps every sum
                // and dominant at zero (the projection below then writes
                // silence to the motors, the LFE pack, and the directional
                // and condition blocks), advances no expiry, and leaves
                // EffectPlaying untouched. Continue shifts StartTicks and
                // re-Applies, so nothing here needs a wake tick.
                bool paused = (_stateFlags & PidStateFlags.DeviceIsPaused) != 0;
                // Actuators disabled: a mute, not a stop. Effects keep
                // running and EXPIRING below (unlike pause), and only the
                // final projection is masked to zero. Scope: this mutes
                // the PID producer only; PadForge-local overlays (macro
                // rumble, constant force) are downstream merges and stay
                // governed by their own settings.
                bool actuatorsOff = (_stateFlags & PidStateFlags.ActuatorsEnabled) == 0;

                long now = EffectClock.NowMs;
                bool anyExpired = false;
                foreach (var kv in _effects)
                {
                    if (paused) break;
                    var es = kv.Value;
                    if (!es.Running) continue;

                    // A start delay is silence first, and the duration runs
                    // from its end (PID 1.0, Start Delay).
                    long playsFrom = es.StartTicks + es.StartsAfter;
                    if (now < playsFrom)
                    {
                        if (nextDue == 0 || playsFrom < nextDue)
                            nextDue = playsFrom;
                        continue;
                    }

                    // PID duration expiry. dinput does NOT send Effect
                    // Operation Stop for duration-bounded effects — the
                    // device ends them itself, and without this every finite
                    // effect latched into endless rumble (discussion #125,
                    // Jedi Outcast). Duration 0 / 0xFFFF is the PID null
                    // (infinite); LoopCount 0xFF repeats forever.
                    if (es.HasEnd && es.LoopCount != 0xFF)
                    {
                        long totalMs = (long)es.Duration * Math.Max((byte)1, es.LoopCount);
                        long expiresAt = playsFrom + totalMs;
                        if (now >= expiresAt)
                        {
                            es.Running = false;
                            anyExpired = true;
                            continue;
                        }
                        if (nextDue == 0 || expiresAt < nextDue)
                            nextDue = expiresAt;
                    }

                    bool isCondition =
                        es.Type == FfbEffectTypes.Spring  || es.Type == FfbEffectTypes.Damper ||
                        es.Type == FfbEffectTypes.Inertia || es.Type == FfbEffectTypes.Friction;

                    // A strength that moves asks for its next step here,
                    // also from a moment at which it is zero.
                    long changesIn = 0;
                    int strength = isCondition
                        ? es.Magnitude : StrengthAt(es, now - playsFrom, out changesIn);
                    if (changesIn > 0 && (nextDue == 0 || now + changesIn < nextDue))
                        nextDue = now + changesIn;

                    // The effect's own gain scales whatever it plays. The
                    // device's gain and the Overall Gain setting come on top,
                    // where the force goes out.
                    double mag = Math.Abs(strength) * (es.Gain / 255.0);
                    short level = (short)(Math.Clamp(strength, -10000, 10000) * es.Gain / 255);
                    uint type = (uint)es.Type;
                    // What an effect pushes at the most: a wave's strength and
                    // the offset it swings around.
                    double most = mag;
                    WavePlacement wave = default;
                    if (ForceFeedbackState.IsPeriodicEffect(type))
                    {
                        short offset = (short)(es.Offset * es.Gain / 255);
                        most += Math.Abs((int)offset);
                        // A wave of no strength is its offset alone, a steady
                        // force. Some games send one so (hid-ftec.c
                        // handle_pid_set_periodic).
                        if (level == 0 && offset != 0) (type, level) = ((uint)FfbEffectTypes.Const, offset);
                        else wave = new WavePlacement(es.Phase, playsFrom, offset);
                    }
                    if (most == 0) continue;

                    if (most > dominantMag)
                    {
                        dominantMag = most;
                        dominantType = type;
                        dominantSignedMag = level;
                        dominantDir = es.Direction;
                        dominantPeriod = es.Period;
                        dominantWave = wave;
                    }

                    if (isCondition && es.ConditionAxisCount > 0)
                    {
                        // A device with room for one gets the strongest.
                        if (most > conditionMag)
                        {
                            conditionMag = most;
                            conditionLevel = level;
                            conditionEffect = es;
                        }
                        // A wheel has one place for each kind, so the effects
                        // of one kind are one in it.
                        var axis = AxisData(es.ConditionAxes[0], es.Gain);
                        if (es.Type == FfbEffectTypes.Spring) spring = spring.And(axis);
                        else if (es.Type == FfbEffectTypes.Damper) damper = damper.And(axis);
                        else if (es.Type == FfbEffectTypes.Inertia) inertia = inertia.And(axis);
                        else friction = friction.And(axis);
                    }
                    else if (!isCondition)
                        forces.Add(new ForceEffect(type, level, es.Direction, es.Period, wave), most);

                    // HID polar direction: where force COMES FROM. Adding 180° converts
                    // "from" to "toward" so a force coming from East (90°) → push West
                    // → bias the LEFT motor. sin(angleRad): 0 = balanced, +1 = right
                    // bias, -1 = left bias.
                    double angleDeg = ((es.Direction / 32767.0) * 360.0 + 180.0) % 360.0;
                    double angleRad = angleDeg * Math.PI / 180.0;
                    double sinVal = Math.Sin(angleRad);
                    double leftScale  = Math.Clamp(0.5 - sinVal * 0.5, 0.0, 1.0);
                    double rightScale = Math.Clamp(0.5 + sinVal * 0.5, 0.0, 1.0);

                    leftSum  += mag * leftScale;
                    rightSum += mag * rightScale;
                }

                force = forces.One();
                if (forces.Mixed)
                {
                    // The strongest of all is the mixed force or a condition
                    // effect. Forces that cancel each other out are a force of
                    // none and not the absence of one, which a wheel would
                    // fill with a rumble's level.
                    if (conditionMag > Math.Abs((int)force.SignedMagnitude) + Math.Abs((int)force.WavePlacement.Offset))
                    {
                        dominantType = (uint)conditionEffect.Type;
                        dominantSignedMag = conditionLevel;
                        dominantDir = conditionEffect.Direction;
                        dominantPeriod = conditionEffect.Period;
                        dominantWave = default;
                    }
                    else
                    {
                        dominantType = force.EffectType;
                        dominantSignedMag = force.SignedMagnitude;
                        dominantDir = force.Direction;
                        dominantPeriod = force.Period;
                        dominantWave = force.WavePlacement;
                    }
                }

                if (actuatorsOff)
                {
                    // Mask the whole projection: motors, LFE pack (via the
                    // zeroed leftVal/rightVal below), directional block,
                    // and condition block. State above stays live so
                    // Enable Actuators resumes mid-effect.
                    leftSum = 0; rightSum = 0;
                    dominantMag = 0; dominantType = 0; dominantSignedMag = 0;
                    dominantDir = 0; dominantPeriod = 0; dominantWave = default;
                    conditionEffect = null;
                }

                double gainFactor = _deviceGain / 255.0;
                leftSum  *= gainFactor;
                rightSum *= gainFactor;

                ushort leftVal  = (ushort)Math.Min(65535, (int)(leftSum  * 65535.0 / 10000.0));
                ushort rightVal = (ushort)Math.Min(65535, (int)(rightSum * 65535.0 / 10000.0));

                vib.LeftMotorSpeed = leftVal;
                vib.RightMotorSpeed = rightVal;

                // #236 (owner directive: every feedback source we support
                // is an LFE source): expose the game-authored pair for
                // the inbound rumble pack. Computed purely from the PID
                // effect set the GAME uploaded (gains included), so
                // test-rumble writes to VibrationStates stay out.
                System.Threading.Volatile.Write(ref _lastComputedPack,
                    (leftVal << 16) | rightVal);

                vib.HasDirectionalData = dominantMag > 0;
                if (vib.HasDirectionalData)
                {
                    vib.EffectType = dominantType;
                    vib.SignedMagnitude = dominantSignedMag;
                    vib.Direction = dominantDir;
                    vib.Period = dominantPeriod;
                    vib.WavePlacement = dominantWave;
                    vib.DeviceGain = _deviceGain;
                }
                else
                {
                    vib.EffectType = 0;
                    vib.SignedMagnitude = 0;
                    vib.Direction = 0;
                    vib.Period = 0;
                    vib.WavePlacement = default;
                }

                if (conditionEffect != null)
                {
                    vib.HasConditionData = true;
                    vib.Beside = new WheelEffects((uint)conditionEffect.Type, default(ConditionSet)
                        .With(FfbEffectTypes.Spring, spring).With(FfbEffectTypes.Damper, damper)
                        .With(FfbEffectTypes.Inertia, inertia).With(FfbEffectTypes.Friction, friction), force);
                    if (vib.ConditionAxes == null || vib.ConditionAxes.Length < conditionEffect.ConditionAxisCount)
                        vib.ConditionAxes = new ConditionAxisData[conditionEffect.ConditionAxisCount];
                    vib.ConditionAxisCount = conditionEffect.ConditionAxisCount;
                    for (int i = 0; i < conditionEffect.ConditionAxisCount; i++)
                        vib.ConditionAxes[i] = AxisData(conditionEffect.ConditionAxes[i], conditionEffect.Gain);
                }
                else
                {
                    vib.HasConditionData = false;
                    vib.ConditionAxisCount = 0;
                    vib.Beside = default;
                }

                System.Threading.Volatile.Write(ref _nextDueTick, nextDue);
                if (anyExpired && !AnyEffectRunningLocked())
                {
                    _stateFlags &= ~PidStateFlags.EffectPlaying;
                    _controller?.PublishPidState(_lastEbi, _stateFlags);
                }
            }
        }

        /// <summary>How long a moving strength holds one value, in ms.</summary>
        private const int StrengthStepMs = 10;

        /// <summary>What an effect plays <paramref name="elapsed"/> ms after
        /// its start. A ramp goes in a straight line from its start to its
        /// end over the duration. An envelope takes the strength from the
        /// attack level up to full, and at the end from full to the fade
        /// level, with the sign kept (apply_envelope in ff-memless.c). Each
        /// repetition starts over (IDirectInputEffect::Start). An effect
        /// without an end has an attack and then holds (PID 1.0, Duration).</summary>
        /// <param name="changesIn">The ms until the strength moves again, 0
        /// when it holds until the game sends something.</param>
        private static int StrengthAt(EffectState es, long elapsed, out long changesIn)
        {
            changesIn = 0;
            long at = es.HasEnd ? elapsed % es.Duration : elapsed;

            double value = es.Magnitude;
            if (es.Type == FfbEffectTypes.Ramp && es.HasEnd && es.RampStart != es.RampEnd)
            {
                value = es.RampStart + (es.RampEnd - es.RampStart) * (double)at / es.Duration;
                changesIn = StrengthStepMs;
            }

            double level, part;
            if (at < es.AttackTime)
            {
                level = es.AttackLevel;
                part = (double)at / es.AttackTime;
            }
            else if (es.HasEnd && at >= es.Duration - (long)es.FadeTime)
            {
                level = es.FadeLevel;
                part = (double)(es.Duration - at) / es.FadeTime;
            }
            else
            {
                // Full strength until the fade, or until the attack of the
                // next repetition.
                if (es.HasEnd && changesIn == 0 && (es.AttackTime != 0 || es.FadeTime != 0))
                    changesIn = es.Duration - (long)es.FadeTime - at;
                return (int)Math.Round(value);
            }

            changesIn = StrengthStepMs;
            double size = level + (Math.Abs(value) - level) * part;
            return (int)Math.Round(value < 0 ? -size : size);
        }

        // ── Per-report decoders ─────────────────────────────────────────────
        // Field offsets follow the byte layout that the descriptor in
        // HMaestroFfbDescriptor produces. The first byte of each report's
        // data buffer is always Effect Block Index (1-based, 1..100), then
        // report-specific fields.

        // Set Effect: [EBI][EffectType][Duration:2][TriggerRpt:2][SamplePeriod:2][StartDelay:2][Gain][TriggerButton][AxesEnable+DirEnable bits][Direction[0]:2][Direction[1]:2][TypeSpecific[0]:2][TypeSpecific[1]:2]
        // Canonical layout is 21 bytes. The SideWinder Force Feedback 2's own
        // descriptor makes it 15: [EBI][EffectType][Duration:2][TriggerRpt:2][SamplePeriod:2][Gain][TriggerButton][AxesEnable+DirEnable bits][Direction[0]][Direction[1]][StartDelay:2].
        // Read EBI + Type + Duration unconditionally. Everything else is
        // optional.
        private void DecodeSetEffect(ReadOnlySpan<byte> d)
        {
            if (d.Length < 4) return;
            byte ebi = d[0];
            uint type = MapEffectType(d[1]);
            ushort duration = ReadU16(d, 2);

            // Windows gives a released effect's number to the next effect and
            // says nothing of it. Another type tells the new one, which has
            // no fade of the one before.
            bool isNew = !_effects.TryGetValue(ebi, out var es)
                || type != es.Type && type != FfbEffectTypes.None && es.Type != FfbEffectTypes.None && !es.HasItsOwn;
            if (isNew) _effects[ebi] = es = new EffectState();
            es.Type = type;
            es.HasItsOwn = false;
            Number(es, isNew);

            es.Duration = duration;
            // Gain at d[10] and Direction[0] at d[13..14] hold ONLY for
            // the canonical 21-byte layout. In the SideWinder's 15-byte
            // report d[10] is the AxesEnable+DirEnable bits
            // (0x04 = DirEnable) and d[13..14] the start delay.
            // Reading them at canonical offsets on a short report is
            // wrong AND silently attenuates force: byte 0x04 read as
            // Gain produces a 4/255 ≈ 1.6% scaling that crushes all
            // rumble to near-zero (observed postL=3..13 in capture).
            // Default to full gain, no delay and centered direction for
            // any other length. The per-effect magnitude rides
            // through Set Constant / Set Periodic separately, so
            // defaulting here doesn't suppress force, just routes it
            // centrally with no attenuation.
            es.Gain = 255;
            es.Direction = 0;
            int delay = 0;
            if (d.Length >= 21)
            {
                delay = ReadU16(d, 8);
                es.Gain = d[10];
                es.Direction = ReadU16(d, 13);
            }
            else if (d.Length == 15)
            {
                es.Gain = d[8];
                // One byte for the whole turn, as 0..32767 is above.
                es.Direction = (ushort)(d[11] * 32767 / 255);
                delay = ReadU16(d, 13);
            }
            // A value past the field's range (0..32767) is none.
            es.StartDelay = (ushort)(delay > 32767 ? 0 : delay);
        }

        // Set Envelope: [EBI][AttackLevel:2][FadeLevel:2][AttackTime:4][FadeTime:4],
        // levels 0..10000 and times in ms. The SideWinder's report is 7 bytes,
        // with 8-bit levels (0..255) and 16-bit times.
        private void DecodeSetEnvelope(ReadOnlySpan<byte> d)
        {
            if (d.Length < 7) return;
            var es = ValuesFor(d[0], Kind.Envelope);
            if (d.Length >= 13)
            {
                es.AttackLevel = Math.Min((int)ReadU16(d, 1), 10000);
                es.FadeLevel = Math.Min((int)ReadU16(d, 3), 10000);
                es.AttackTime = ReadU32(d, 5);
                es.FadeTime = ReadU32(d, 9);
            }
            else
            {
                es.AttackLevel = d[1] * 10000 / 255;
                es.FadeLevel = d[2] * 10000 / 255;
                es.AttackTime = ReadU16(d, 3);
                es.FadeTime = ReadU16(d, 5);
            }
            if (d[0] == 0) WithoutANumber(_unnumbered[(int)Kind.Envelope]);
        }

        // Set Periodic. Field shape and signedness are
        // per-RID and resolved from the descriptor at construction. For
        // canonical HM-built profiles the entry at 0x14 is 16-bit unsigned
        // LogMax=10000 (scale 1.0), so wire magnitudes pass through
        // unchanged. For SideWinder, RID 0x14 is 8-bit unsigned
        // (LogMax=255 → ~39.2x scale), where its Set Ramp at RID 0x16 is
        // 8-bit signed. Reading 0xCC=204 unsigned gives 8001; reading
        // it signed gave -52 / abs(52) → ~4063, smaller than
        // gentle 0x4C → 5938, which inverted intense vs. gentle force.
        private void DecodeSetPeriodic(byte rid, ReadOnlySpan<byte> d)
        {
            if (d.Length < 2) return;
            byte ebi = d[0];

            // Default to canonical 16-bit unsigned scale 1.0 if the RID
            // wasn't found in the parsed dictionary (defensive — the
            // canonical HM 0x14 RID always parses, but a stray non-FFB
            // report on an unknown RID shouldn't crash).
            bool mag8Bit = false;
            bool magSigned = false;
            double scale = 1.0;
            if (_periodicFormats.TryGetValue(rid, out var fmt))
            {
                mag8Bit = fmt.Mag8Bit;
                magSigned = fmt.MagSigned;
                scale = fmt.Scale;
            }

            int wireMag;
            if (mag8Bit)
            {
                wireMag = magSigned ? (int)(sbyte)d[1] : (int)d[1];
            }
            else
            {
                if (d.Length < 3) return;
                wireMag = magSigned ? (int)ReadI16(d, 1) : (int)ReadU16(d, 1);
            }

            int canonicalMag = (int)Math.Round(Math.Abs(wireMag) * scale);
            canonicalMag = Math.Clamp(canonicalMag, 0, 10000);

            // Period, phase and offset: canonical Set Periodic carries 32-bit
            // ms at d[7..10], hundredths of a degree at d[5..6] and the offset
            // at d[3..4], -10000..10000. SideWinder's 6-byte report carries
            // 16-bit ms at d[4..5], 0..255 for 0..360 degrees at d[3] and
            // -128..127 for the offset at d[2]. Read whichever is in range.
            uint period = 0;
            int phase = 0, offset = 0;
            if (d.Length >= 11) { period = ReadU32(d, 7); phase = ReadU16(d, 5); offset = ReadI16(d, 3); }
            else if (d.Length >= 6)
            {
                period = ReadU16(d, 4);
                phase = d[3] * 36000 / 255;
                if (mag8Bit) offset = OfOneByte((sbyte)d[2]);
            }

            var es = ValuesFor(ebi, Kind.Periodic);
            es.Magnitude = canonicalMag;
            es.Period = period;
            // A whole turn is no phase, and a value past it is none.
            es.Phase = (ushort)(phase < 36000 ? phase : 0);
            es.Offset = Math.Clamp(offset, -10000, 10000);
            if (ebi == 0) WithoutANumber(_unnumbered[(int)Kind.Periodic]);
        }

        /// <summary>A signed value of the SideWinder's one-byte reports,
        /// -128..127 for -10000..10000. Nothing lies between -1 and 0.</summary>
        private static short OfOneByte(int value) => (short)((value < 0 ? value + 1 : value) * 10000 / 127);

        // Set Constant Force: [EBI][Magnitude:2 signed]. Wire magnitude
        // logical range varies by descriptor (canonical ±10000, SideWinder
        // ±255). _constantMagScale normalizes both into canonical units.
        private void DecodeSetConstant(ReadOnlySpan<byte> d)
        {
            if (d.Length < 3) return;
            byte ebi = d[0];
            short wireMag = ReadI16(d, 1);

            int canonicalMag = (int)Math.Round(wireMag * _constantMagScale);
            canonicalMag = Math.Clamp(canonicalMag, -10000, 10000);

            ValuesFor(ebi, Kind.Constant).Magnitude = canonicalMag;
            if (ebi == 0) WithoutANumber(_unnumbered[(int)Kind.Constant]);
        }

        // Set Ramp Force: [EBI][Start:2 signed][End:2 signed], or one byte
        // for each end in the SideWinder's report. Same scaling posture as
        // Set Constant: pull both endpoints into canonical units. pid.dll
        // empirically writes the canonical 5-byte form to the SideWinder's
        // RID too, so the length says how wide the ends are.
        private void DecodeSetRamp(byte rid, ReadOnlySpan<byte> d)
        {
            if (d.Length < 3) return;
            bool known = _periodicFormats.TryGetValue(rid, out var fmt);
            bool narrow = d.Length < 5;
            if (narrow && !(known && fmt.Mag8Bit)) return;

            double scale = known && fmt.Mag8Bit == narrow ? fmt.Scale : 1.0;
            int start = narrow ? (sbyte)d[1] : ReadI16(d, 1);
            int end = narrow ? (sbyte)d[2] : ReadI16(d, 3);

            var es = ValuesFor(d[0], Kind.Ramp);
            es.RampStart = Math.Clamp((int)Math.Round(start * scale), -10000, 10000);
            es.RampEnd = Math.Clamp((int)Math.Round(end * scale), -10000, 10000);
            // Without a duration there is no slope, and the ramp holds its
            // stronger end.
            es.Magnitude = Math.Abs(es.RampEnd) > Math.Abs(es.RampStart) ? es.RampEnd : es.RampStart;
            if (d[0] == 0) WithoutANumber(_unnumbered[(int)Kind.Ramp]);
        }

        // Set Condition Report (0x13). Bit layout pinned to HIDMaestro
        // v1.1.x's PID FFB block (sdk/HIDMaestro.Core/HidDescriptorBuilder.cs,
        // BuildMinimumViablePidFfbBlock — "Set Condition (Output, ID 0x13)"):
        //
        //   bits   width  field
        //   ─────  ─────  ─────────────────────────────────────────────
        //      0      8   EBI (Effect Block Index, 1..40)
        //      8      4   PBO (Parameter Block Offset, 0..3)
        //     12      2   TS[0] (Type Specific Block Offset, axis 0)
        //     14      2   TS[1] (Type Specific Block Offset, axis 1)
        //     16     16   CP Offset (signed, -10000..10000)
        //     32     16   PosCoeff (signed)
        //     48     16   NegCoeff (signed)
        //     64     16   PosSatur (unsigned, 0..10000)
        //     80     16   NegSatur (unsigned)
        //     96     16   DeadBand (unsigned)
        //    112  total = 14 bytes.
        //
        // The SideWinder's report has the same fields in 8 bytes: one byte for
        // each value, -128..127 for the first three and 0..255 for the rest
        // (sidewinder-force-feedback-2.json).
        //
        // A condition effect on two axes comes in two reports. The parameter
        // block offset names the axis of each: 0 the first, 1 the second.
        // Wine's writer sets it so (dlls/dinput/joystick_hid.c,
        // PID_USAGE_PARAMETER_BLOCK_OFFSET) and the kernel's too
        // (hid-pidff.c, pidff_set_condition_report). TS[0] is read as the axis
        // where that field is 0.
        private void DecodeSetCondition(ReadOnlySpan<byte> d)
        {
            if (d.Length < 8) return;
            bool wide = d.Length >= 14;

            int bit = 0;
            byte   ebi      = (byte)ReadBitsU(d, ref bit, 8);
            int    pbo      = (int)ReadBitsU(d, ref bit, 4);
            int    ts0      = (int)ReadBitsU(d, ref bit, 2);
            _                = ReadBitsU(d, ref bit, 2); // TS[1]
            short  cpOffset = wide ? (short)ReadBitsS(d, ref bit, 16) : OfOneByte(ReadBitsS(d, ref bit, 8));
            short  posCoeff = wide ? (short)ReadBitsS(d, ref bit, 16) : OfOneByte(ReadBitsS(d, ref bit, 8));
            short  negCoeff = wide ? (short)ReadBitsS(d, ref bit, 16) : OfOneByte(ReadBitsS(d, ref bit, 8));
            ushort posSatur = wide ? (ushort)ReadBitsU(d, ref bit, 16) : (ushort)(ReadBitsU(d, ref bit, 8) * 10000 / 255);
            ushort negSatur = wide ? (ushort)ReadBitsU(d, ref bit, 16) : (ushort)(ReadBitsU(d, ref bit, 8) * 10000 / 255);
            ushort deadBand = wide ? (ushort)ReadBitsU(d, ref bit, 16) : (ushort)(ReadBitsU(d, ref bit, 8) * 10000 / 255);

            int axisIdx = pbo != 0 ? pbo : ts0;
            var axis = new ConditionAxis
            {
                CenterPointOffset = cpOffset,
                PosCoeff = posCoeff,
                NegCoeff = negCoeff,
                PosSatur = posSatur,
                NegSatur = negSatur,
                DeadBand = deadBand,
            };
            if (ebi != 0) Numbered(ebi).SetAxis(axisIdx > 1 ? 0 : axisIdx, axis);
            else ConditionWithoutANumber(axisIdx, axis);
        }

        /// <summary>Without the effect's number Windows leaves the axis out as
        /// well: the offset is 0xF. A call for two axes writes two reports in a
        /// row, the first axis first.</summary>
        private void ConditionWithoutANumber(int axisIdx, in ConditionAxis axis)
        {
            var said = _unnumbered[(int)Kind.Condition];
            bool goesOn = _justBefore == said && said.Open && said.Values.ConditionAxisCount == 1
                && EffectClock.NowMs - said.At <= OneCallMs;
            if (axisIdx > 1) axisIdx = goesOn ? 1 : 0;
            if (!goesOn || axisIdx == 0)
            {
                Array.Clear(said.Values.ConditionAxes);
                said.Values.ConditionAxisCount = 0;
                said.Values.SetAxis(axisIdx, axis);
                WithoutANumber(said);
                return;
            }
            said.Values.SetAxis(1, axis);
            said.At = EffectClock.NowMs;
            _just = said;
            // A playing effect on one axis was changed twice.
            said.Taker?.SetAxis(said.Taker.ConditionAxisCount == 1 ? 0 : 1, axis);
        }

        // Effect Operation: [EBI][Operation 1=Start, 2=StartSolo, 3=Stop][LoopCount]
        private void DecodeEffectOperation(ReadOnlySpan<byte> d)
        {
            if (d.Length < 2) return;
            byte ebi = d[0];
            byte op = d[1];

            if (op == 1 || op == 2) // EFF_START or EFF_SOLO
            {
                if (op == 2)
                    foreach (var kv in _effects)
                        if (kv.Key != ebi) kv.Value.Running = false;
                // An effect whose Set Effect was too short to read is made
                // here, so what its reports said has a place to go.
                var es = GetOrCreate(ebi);
                // A game that changes an effect and starts it in one call
                // (DIEP_START) has its parameters just before this report.
                Number(es);
                es.HasItsOwn = false;
                es.ChangedAsItPlays = false;
                es.Running = true;
                // Duration expiry clock: a re-Start restarts the effect from
                // zero per PID semantics. LoopCount rides byte 2 of Effect
                // Operation (0xFF = infinite repeat).
                es.StartTicks = EffectClock.NowMs;
                es.StartsAfter = es.StartDelay;
                es.LoopCount = d.Length >= 3 ? d[2] : (byte)1;
                _lastEbi = ebi;
                _stateFlags |= PidStateFlags.EffectPlaying;
                _controller?.PublishPidState(_lastEbi, _stateFlags);
            }
            else if (op == 3) // EFF_STOP
            {
                if (_effects.TryGetValue(ebi, out var es))
                {
                    es.Running = false;
                    es.HasItsOwn = false;
                    if (!AnyEffectRunningLocked()) _stateFlags &= ~PidStateFlags.EffectPlaying;
                    _controller?.PublishPidState(_lastEbi, _stateFlags);
                }
            }
        }

        // Block Free: [EBI]. Driver clears its allocator bitmap synchronously
        // inside the SetOutput(0x1F) IOCTL — we just drop our effect-state entry.
        private void DecodeBlockFree(ReadOnlySpan<byte> d)
        {
            if (d.Length < 1) return;
            byte ebi = d[0];
            _effects.Remove(ebi);
            if (!AnyEffectRunningLocked()) _stateFlags &= ~PidStateFlags.EffectPlaying;
            _controller?.PublishPidState(_lastEbi, _stateFlags);
        }

        // Device Control: [Op 1=Enable Actuators, 2=Disable, 3=StopAll, 4=DeviceReset, 5=DevicePause, 6=DeviceContinue]
        private void DecodeDeviceControl(ReadOnlySpan<byte> d)
        {
            if (d.Length < 1) return;
            byte op = d[0];
            switch (op)
            {
                case 1: // enable actuators
                    _stateFlags |= PidStateFlags.ActuatorsEnabled;
                    break;
                case 2: // disable actuators
                    // PID semantics (hid-pidff.c, HMPidState): actuators-off
                    // is a MUTE with effect state preserved, distinct from
                    // Stop All. The old Running=false loop destroyed the
                    // effect set, so Enable restored nothing and a
                    // SETACTUATORSOFF/ON round trip left permanent silence
                    // (2026-07-25 audit). Effects keep playing (and keep
                    // expiring) internally; Apply masks the projection.
                    _stateFlags &= ~PidStateFlags.ActuatorsEnabled;
                    break;
                case 3: // stop all
                    foreach (var kv in _effects) kv.Value.Running = false;
                    _stateFlags &= ~PidStateFlags.EffectPlaying;
                    break;
                case 4: // device reset
                    _effects.Clear();
                    foreach (var said in _unnumbered) (said.Open, said.Taker) = (false, null);
                    _deviceGain = 255;
                    _lastEbi = 0;
                    _stateFlags = PidStateFlags.ActuatorsEnabled | PidStateFlags.ActuatorPower;
                    _pauseStartTicks = 0;
                    break;
                case 5: // device pause (idempotent: a second Pause must not
                        // move the freeze anchor)
                    if ((_stateFlags & PidStateFlags.DeviceIsPaused) == 0)
                    {
                        _stateFlags |= PidStateFlags.DeviceIsPaused;
                        _pauseStartTicks = EffectClock.NowMs;
                    }
                    break;
                case 6: // device continue: un-freeze effect lifetimes by
                        // shifting each running effect's start forward by
                        // the span it sat paused. An effect (re)started
                        // DURING the pause anchors at its own start, so it
                        // resumes with zero elapsed rather than over-shifted
                        // (2026-07-25 audit; PID pause freezes playback AND
                        // effect clocks, it never truncates durations).
                    if ((_stateFlags & PidStateFlags.DeviceIsPaused) != 0)
                    {
                        _stateFlags &= ~PidStateFlags.DeviceIsPaused;
                        long now = EffectClock.NowMs;
                        foreach (var kv in _effects)
                        {
                            var es = kv.Value;
                            if (!es.Running) continue;
                            es.StartTicks += now - Math.Max(_pauseStartTicks, es.StartTicks);
                        }
                        _pauseStartTicks = 0;
                    }
                    break;
            }
            _controller?.PublishPidState(_lastEbi, _stateFlags);
        }

        // Device Gain: [Gain:1 byte 0-255]
        private void DecodeDeviceGain(ReadOnlySpan<byte> d)
        {
            if (d.Length < 1) return;
            _deviceGain = d[0];
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private EffectState GetOrCreate(byte ebi)
        {
            if (!_effects.TryGetValue(ebi, out var es))
            {
                es = new EffectState();
                _effects[ebi] = es;
            }
            return es;
        }

        private bool AnyEffectRunningLocked()
        {
            foreach (var kv in _effects) if (kv.Value.Running) return true;
            return false;
        }

        private static ushort ReadU16(ReadOnlySpan<byte> d, int offset)
            => (ushort)(d[offset] | (d[offset + 1] << 8));

        private static short ReadI16(ReadOnlySpan<byte> d, int offset)
            => (short)(d[offset] | (d[offset + 1] << 8));

        private static uint ReadU32(ReadOnlySpan<byte> d, int offset)
            => (uint)(d[offset] | (d[offset + 1] << 8) | (d[offset + 2] << 16) | (d[offset + 3] << 24));

        // HID packs fields LSB-first within a byte; multi-byte fields
        // continue into the next byte's LSB. A 16-bit field starting at
        // bit offset 16 occupies bytes 2 (low) and 3 (high), matching
        // ReadU16's little-endian behavior.
        private static uint ReadBitsU(ReadOnlySpan<byte> d, ref int bitOffset, int width)
        {
            uint v = 0;
            int outBit = 0;
            while (width > 0)
            {
                int byteIdx = bitOffset >> 3;
                if (byteIdx >= d.Length) break;
                int bitInByte = bitOffset & 7;
                int take = Math.Min(8 - bitInByte, width);
                uint chunk = (uint)((d[byteIdx] >> bitInByte) & ((1 << take) - 1));
                v |= chunk << outBit;
                outBit += take;
                bitOffset += take;
                width -= take;
            }
            return v;
        }

        private static int ReadBitsS(ReadOnlySpan<byte> d, ref int bitOffset, int width)
        {
            uint u = ReadBitsU(d, ref bitOffset, width);
            if (width > 0 && width < 32 && (u & (1u << (width - 1))) != 0)
                u |= ~((1u << width) - 1);
            return (int)u;
        }

        // ── HID descriptor walker: extract per-FFB-report magnitude scaling ─
        //
        // Walks the descriptor bytes once at construction. Tracks running
        // ReportID, LogicalMin/Max, ReportSize, pending Usages, and the
        // collection-defining Usage (the Usage that opened each Logical
        // Collection — that's how we know what each Report ID represents).
        //
        // For each Output we land on, we look up which kind of FFB report
        // we're inside via the collection-defining Usage:
        //   0x21 Set Effect              → wire reports use the canonical layout
        //   0x6E Set Periodic            → magnitude at d[1..(2|1)] (size varies)
        //   0x73 Set Constant Force      → magnitude at d[1..2]
        //   0x74 Set Ramp Force          → start and end (size varies)
        //
        // The SideWinder keeps the canonical RIDs for these with narrower
        // fields. Reading its RID 0x14 with the canonical 16-bit magnitude
        // combines its Magnitude and Offset bytes into one ushort and
        // saturates Apply.
        //
        // Fills _periodicFormats with every RID whose fields need their
        // own format (Set Periodic and Set Ramp Force), so
        // OnHidOutput can switch on it.
        private void ParseFfbScales(
            string descriptorHex,
            out double constantScale)
        {
            constantScale = 1.0;

            if (string.IsNullOrEmpty(descriptorHex)) return;

            byte[] desc;
            try { desc = HexToBytes(descriptorHex); }
            catch { return; }

            byte currentRid = 0;
            int logMin = 0, logMax = 0;
            int reportSize = 0;
            var pendingUsages = new List<byte>();
            // Stack of collection-defining usages — pushed on Collection,
            // popped on EndCollection. Top of stack is the Usage that owns
            // the current report's purpose (e.g., 0x73 for Set Constant Force).
            var collectionStack = new Stack<byte>();

            int i = 0;
            while (i < desc.Length)
            {
                byte prefix = desc[i++];
                int rawSize = prefix & 0x03;
                int size = rawSize == 3 ? 4 : rawSize;
                int type = (prefix >> 2) & 0x03;
                int tag  = (prefix >> 4) & 0x0F;

                if (i + size > desc.Length) break;

                long data = 0;
                for (int b = 0; b < size; b++)
                    data |= (long)desc[i + b] << (b * 8);
                i += size;

                if (type == 1) // Global
                {
                    switch (tag)
                    {
                        case 0x1: logMin = SignExtend(data, size); break;
                        case 0x2: logMax = SignExtend(data, size); break;
                        case 0x7: reportSize = (int)data; break;
                        case 0x9: /* ReportCount unused for scale */ break;
                        case 0x8: currentRid = (byte)data; break;
                    }
                }
                else if (type == 2) // Local
                {
                    if (tag == 0x0) pendingUsages.Add((byte)data);
                }
                else if (type == 0) // Main item
                {
                    if (tag == 0xA) // Collection
                    {
                        // Push the most recent Usage as the collection's
                        // defining purpose. Per HID, the Usage just before
                        // a Collection identifies what that collection is.
                        byte defining = pendingUsages.Count > 0
                            ? pendingUsages[pendingUsages.Count - 1]
                            : (byte)0;
                        collectionStack.Push(defining);
                    }
                    else if (tag == 0xC) // EndCollection
                    {
                        if (collectionStack.Count > 0) collectionStack.Pop();
                    }
                    else if (tag == 0x9) // Output
                    {
                        byte parent = collectionStack.Count > 0 ? collectionStack.Peek() : (byte)0;
                        bool sawMagUsage = pendingUsages.Contains(0x70) || pendingUsages.Contains(0x75);
                        // As a long: a 32-bit field's Logical Minimum,
                        // -2147483648, has no positive int, and Math.Abs
                        // throws on it. This walk runs in Connect once the
                        // controller exists, where a throw fails the slot.
                        long absMax = Math.Max(Math.Abs((long)logMin), Math.Abs((long)logMax));

                        if (parent == 0x73 && sawMagUsage && absMax > 0)
                        {
                            constantScale = 10000.0 / absMax;
                        }
                        else if ((parent == 0x74 || parent == 0x6E) && sawMagUsage && absMax > 0)
                        {
                            // Set Periodic and Set Ramp Force.
                            // Per-RID format because SideWinder's two
                            // RIDs (0x14 periodic unsigned, 0x16 ramp
                            // signed) need different scales and signedness.
                            // A shared scale produced inverted intense-sine
                            // magnitudes when the second walk overwrote the
                            // first.
                            _periodicFormats[currentRid] = new PeriodicFmt(
                                mag8Bit: reportSize == 8,
                                magSigned: logMin < 0,
                                scale: 10000.0 / absMax,
                                isRamp: parent == 0x74);
                        }
                    }
                    pendingUsages.Clear();
                }
            }
        }

        private static int SignExtend(long value, int bytes)
        {
            if (bytes <= 0) return (int)value;
            int bits = bytes * 8;
            if (bits >= 32) return (int)value;
            long signBit = 1L << (bits - 1);
            long mask = (1L << bits) - 1;
            value &= mask;
            if ((value & signBit) != 0) value |= ~mask;
            return (int)value;
        }

        private static byte[] HexToBytes(string hex)
        {
            int len = hex.Length / 2;
            var bytes = new byte[len];
            for (int i = 0; i < len; i++)
                bytes[i] = (byte)((HexDigit(hex[i * 2]) << 4) | HexDigit(hex[i * 2 + 1]));
            return bytes;
        }

        private static int HexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return 10 + (c - 'a');
            if (c >= 'A' && c <= 'F') return 10 + (c - 'A');
            throw new FormatException();
        }

        // HID PID Effect Type → FfbEffectTypes constants
        private static uint MapEffectType(byte hidType) => hidType switch
        {
            0x01 => FfbEffectTypes.Const,    // Constant Force
            0x02 => FfbEffectTypes.Ramp,     // Ramp
            0x03 => FfbEffectTypes.Square,
            0x04 => FfbEffectTypes.Sine,
            0x05 => FfbEffectTypes.Triangle,
            0x06 => FfbEffectTypes.SawUp,
            0x07 => FfbEffectTypes.SawDown,
            0x08 => FfbEffectTypes.Spring,
            0x09 => FfbEffectTypes.Damper,
            0x0A => FfbEffectTypes.Inertia,
            0x0B => FfbEffectTypes.Friction,
            _ => FfbEffectTypes.None,
        };

        // ── Internal effect-state types ─────────────────────────────────────

        private sealed class EffectState
        {
            public uint Type;
            public int Magnitude;        // signed for constant and ramp (-10000..+10000), abs for others
            public int RampStart, RampEnd;           // signed, -10000..+10000
            public int AttackLevel, FadeLevel;       // 0..10000, from the baseline
            public uint AttackTime, FadeTime;        // ms, 0 = no attack or no fade
            public byte Gain = 255;      // of 255, beside the device's gain
            public ushort StartDelay;    // ms from a start to the first force, as last sent
            public ushort StartsAfter;   // the start delay of the start that runs
            public ushort Duration;      // ms; 0 / 0xFFFF = infinite (PID null)
            public bool HasEnd => Duration != 0 && Duration != 0xFFFF;
            public bool Running;
            public long StartTicks;      // EffectClock.NowMs at Effect Operation Start
            public byte LoopCount = 1;   // from Effect Operation; 0xFF = infinite repeat
            public ushort Direction;     // HID logical 0..32767 → 0..360°
            public uint Period;
            public ushort Phase;         // where the wave begins, in hundredths of a degree
            public int Offset;           // the steady force a wave swings around, signed, -10000..+10000
            public ConditionAxis[] ConditionAxes = new ConditionAxis[2];
            public int ConditionAxisCount;
            /// <summary>The game changes it without another start.</summary>
            public bool ChangedAsItPlays;
            /// <summary>Parameters came with its number since it was last
            /// named, started or stopped.</summary>
            public bool HasItsOwn;

            public void SetAxis(int index, in ConditionAxis axis)
            {
                ConditionAxes[index] = axis;
                ConditionAxisCount = Math.Max(ConditionAxisCount, index + 1);
                // As strong as its stronger axis.
                int strongest = 0;
                for (int i = 0; i < ConditionAxisCount; i++)
                    strongest = Math.Max(strongest, Math.Max(Math.Abs((int)ConditionAxes[i].PosCoeff), Math.Abs((int)ConditionAxes[i].NegCoeff)));
                Magnitude = strongest;
            }

            /// <summary>Takes what the reports of one kind say.</summary>
            public void Take(EffectState from, Kind kind)
            {
                switch (kind)
                {
                    case Kind.Envelope:
                        (AttackLevel, AttackTime, FadeLevel, FadeTime) = (from.AttackLevel, from.AttackTime, from.FadeLevel, from.FadeTime);
                        return;
                    case Kind.Condition:
                        for (int i = 0; i < from.ConditionAxisCount; i++) SetAxis(i, from.ConditionAxes[i]);
                        return;
                    case Kind.Ramp:
                        (RampStart, RampEnd) = (from.RampStart, from.RampEnd);
                        break;
                    case Kind.Periodic:
                        Offset = from.Offset;
                        // A wave without a period goes on with the one it has.
                        if (from.Period != 0) (Period, Phase) = (from.Period, from.Phase);
                        break;
                }
                Magnitude = from.Magnitude;
            }

            /// <summary>Notes every parameter of another effect.</summary>
            public void CopyFrom(EffectState other)
            {
                (Magnitude, RampStart, RampEnd) = (other.Magnitude, other.RampStart, other.RampEnd);
                (Offset, Period, Phase) = (other.Offset, other.Period, other.Phase);
                (AttackLevel, AttackTime, FadeLevel, FadeTime) = (other.AttackLevel, other.AttackTime, other.FadeLevel, other.FadeTime);
                other.ConditionAxes.CopyTo(ConditionAxes, 0);
                ConditionAxisCount = other.ConditionAxisCount;
            }
        }

        /// <summary>A condition effect's axis with the effect's own gain on
        /// its strength and on its limit, as hid-lg4ff.c lg4ff_timer has it. A
        /// limit of 0 is no limit to the writers, so a scaled one is rounded
        /// up.</summary>
        private static ConditionAxisData AxisData(in ConditionAxis src, byte gain) => new()
        {
            PositiveCoefficient = (short)(src.PosCoeff * gain / 255),
            NegativeCoefficient = (short)(src.NegCoeff * gain / 255),
            Offset = src.CenterPointOffset,
            DeadBand = src.DeadBand,
            PositiveSaturation = (uint)((src.PosSatur * gain + 254) / 255),
            NegativeSaturation = (uint)((src.NegSatur * gain + 254) / 255),
        };

        private struct ConditionAxis
        {
            public short CenterPointOffset;
            public short PosCoeff;
            public short NegCoeff;
            public ushort PosSatur;
            public ushort NegSatur;
            public ushort DeadBand;
        }
    }
}
