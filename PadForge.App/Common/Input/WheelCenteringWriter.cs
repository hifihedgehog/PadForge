using System;
using System.Collections.Concurrent;
using PadForge.Engine;
using PadForge.Engine.Steering;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Sends Vehicle mode's centering (#588) to a Logitech, a Fanatec or a
    /// Thrustmaster wheel through its own writer: the spring, the damper and
    /// the friction the wheel runs itself, and the centering force where the
    /// wheel has an effect to spare for it. A game's own spring, damper and
    /// friction go where centering's do, beside the game's force.
    ///
    /// <para>Where each goes, from the Linux drivers PadForge's writers follow:</para>
    /// <list type="bullet">
    ///   <item>Logitech: four force slots. The first holds the constant
    ///   force, and a spring, a damper or a friction force takes any free
    ///   one of the other three (new-lg4ff hid-lg4ff.c, lg4ff_init_slots
    ///   and the slot search in lg4ff_play_effect). PadForge gives the
    ///   spring the second, the damper the third and friction the fourth.
    ///   A game's own has its kind's slot while it plays, and centering's
    ///   of that kind rests (<see cref="WriteGameForce"/>).
    ///   The game's force has the first slot, so the centering force is
    ///   added to it (<see cref="MergedForce"/>). Only the G27, G25, DFGT
    ///   and DFP have a friction force. The others take friction as a
    ///   damper with a full coefficient and a low limit, the cast
    ///   new-lg4ff makes for them.</item>
    ///   <item>Fanatec: five slots by kind, constant, spring, damper, inertia
    ///   and friction (hid-fanatecff hid-ftecff.c:1023-1036). The centering
    ///   force is added to the game's in the first. A game's own spring,
    ///   damper or friction takes that kind's slot while it plays, and
    ///   centering's comes back when it ends, or the slot is disabled where
    ///   centering has nothing for it. A game's inertia has a slot centering
    ///   never uses, disabled when the game's effect ends. Before this, a
    ///   game's condition effect stayed in its slot after the game stopped
    ///   it: the pass wrote the next constant force to the first slot and
    ///   nothing to the others. Spring mode's Auto Centering Strength is a
    ///   spring in the same slot as Vehicle mode's, since the base has no
    ///   centering of its own that PadForge can set. While it is on, the
    ///   slot is its own, and a write of it by the pass is told here
    ///   (<see cref="SpringSlotWritten"/>) so Vehicle mode's spring goes
    ///   back in when the slot is centering's again.</item>
    ///   <item>Thrustmaster: sixteen effects by id (hid-tmff2
    ///   hid-tmt300rs.c). The game's force has the first and the centering
    ///   force one of its own, so the wheel adds the two itself. The
    ///   spring, the damper and the friction have an id each, a game's own
    ///   while it plays and centering's otherwise, as on a Logitech.</item>
    /// </list>
    ///
    /// <para>Every effect is written only when it changes. The wheel holds
    /// what it was last sent, and each write is a blocking HID report, but for
    /// a wave's levels (<see cref="StartForce"/>). The first frame a Logitech
    /// or a Fanatec wheel gets writes every slot, a stop to each empty one, so
    /// nothing an earlier run left is in them.</para>
    /// </summary>
    internal static class WheelCenteringWriter
    {
        /// <summary>What a wheel was last sent of centering. -1 in a part
        /// stands for unknown: a game's effect had the slot, so the part is
        /// written again when the slot is free. GameInertia marks a Fanatec
        /// base whose inertia slot a game's effect holds.</summary>
        private readonly record struct Applied(int SpringCoefficient, int SpringSaturation, int DamperCoefficient,
            int DamperSaturation, int FrictionSaturation, int Force, bool GameInertia);

        private static readonly ConcurrentDictionary<string, Applied> _applied = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The game condition effect a Fanatec base holds, as last
        /// written by <see cref="WriteFanatecGameForce"/>.</summary>
        private readonly record struct GameCondition(uint Effect, int PositiveCoefficient, int NegativeCoefficient,
            int Offset, int DeadBand, int PositiveSaturation, int NegativeSaturation, int Gain);

        private static readonly ConcurrentDictionary<string, GameCondition> _fanatecCondition = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The game's condition effects a Logitech or a Thrustmaster
        /// wheel holds, as last written by <see cref="WriteGameForce"/>, and
        /// the gain they went out with.</summary>
        private static readonly ConcurrentDictionary<string, (ConditionSet Conditions, int Gain)> _gameConditions = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>When the wave of another PC's game that a wheel plays
        /// began here (<see cref="PeerWave"/>).</summary>
        private static readonly ConcurrentDictionary<string, long> _peerWaves = new(StringComparer.OrdinalIgnoreCase);

        private const int Unknown = -1;

        /// <summary>Unknown for the force, which runs below zero where the
        /// other parts never do.</summary>
        private const int UnknownForce = int.MinValue;
        private const int Logitech = 1, Fanatec = 2, Thrustmaster = 3;

        /// <summary>The steps a wheel's damper keeps its coefficient in:
        /// fifteen on a Logitech or a Fanatec wheel, whose firmware keeps it
        /// in four bits (new-lg4ff SCALE_COEFF(k, 4), hid-fanatecff the
        /// same), and hundredths on a Thrustmaster, which keeps sixteen
        /// bits.</summary>
        public static int DamperSteps(ushort vendorId, ushort productId)
            => LogitechRawHidWriter.IsLogitechWheel(vendorId, productId) || FanatecRawHidWriter.IsFanatecWheel(vendorId, productId)
                ? WheelCalibration.FourBitDamperSteps
                : WheelCalibration.FineDamperSteps;

        /// <summary>The effects centering has on a wheel while a game's own
        /// condition effects play, so the frame is composed for what the
        /// wheel will run. A game's effect has its kind's place on the wheel,
        /// and centering's effect of that kind rests.</summary>
        /// <param name="gameCondition">The kind of the one effect a Fanatec
        /// base is given (FfbEffectTypes), or 0 where no game's plays.</param>
        /// <param name="conditions">The effects a Logitech or a Thrustmaster
        /// wheel is given.</param>
        public static CenteringEffects EffectsBeside(ushort vendorId, ushort productId, uint gameCondition, ConditionSet conditions = default)
            => CenteringEffects.All & ~GameKinds(FanatecRawHidWriter.IsFanatecWheel(vendorId, productId), gameCondition, conditions);

        private static CenteringEffects GameKinds(bool fanatec, uint gameCondition, in ConditionSet conditions)
        {
            if (fanatec)
                return gameCondition switch
                {
                    FfbEffectTypes.Spring => CenteringEffects.Spring,
                    FfbEffectTypes.Damper => CenteringEffects.Damper,
                    FfbEffectTypes.Friction => CenteringEffects.Friction,
                    _ => CenteringEffects.None,
                };
            return (conditions.Spring.Plays ? CenteringEffects.Spring : CenteringEffects.None)
                | (conditions.Damper.Plays ? CenteringEffects.Damper : CenteringEffects.None)
                | (conditions.Friction.Plays ? CenteringEffects.Friction : CenteringEffects.None);
        }

        /// <summary>Forgets what a wheel was sent, when it disconnects or
        /// its slot assignment ends, so the next frame is written whole.</summary>
        public static void ResetDevice(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            _applied.TryRemove(devicePath, out _);
            _fanatecCondition.TryRemove(devicePath, out _);
            _gameConditions.TryRemove(devicePath, out _);
            _peerWaves.TryRemove(devicePath, out _);
        }

        /// <summary>The pass wrote a Fanatec base's spring slot itself, to
        /// set Spring mode's centering spring or to turn it off. What
        /// centering last put there is gone, so its spring is written
        /// again at the next frame in which the slot is centering's.</summary>
        public static void SpringSlotWritten(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            if (_applied.TryGetValue(devicePath, out var prev) && prev.SpringCoefficient != Unknown)
                _applied[devicePath] = prev with { SpringCoefficient = Unknown };
            // A game's spring the slot held is gone with it, and is written again.
            if (_fanatecCondition.TryGetValue(devicePath, out var game) && game.Effect == FfbEffectTypes.Spring)
                _fanatecCondition.TryRemove(devicePath, out _);
        }

        /// <summary>The constant force a wheel is sent: the game's with the
        /// centering force added, on a wheel whose constant force has one
        /// slot. A Thrustmaster keeps the two apart.</summary>
        public static short MergedForce(ushort vendorId, ushort productId, short gameForce, short centeringLevel)
        {
            if (centeringLevel == 0 || ThrustmasterRawHidWriter.IsThrustmasterWheel(vendorId, productId)) return gameForce;
            return (short)Math.Clamp(gameForce + centeringLevel, -32767, 32767);
        }

        /// <summary>A game's condition effects and its force on a Logitech or
        /// a Thrustmaster wheel, from this PC's pass or for a peer's wheel
        /// frame. The wheel plays them at once. A Logitech runs four slots
        /// side by side, the constant force in the first and a condition
        /// effect in each of the others (hid-lg4ff.c lg4ff_init_slots,
        /// lg4ff_timer). A Thrustmaster runs every effect it is told to play,
        /// by id (hid-tmt300rs.c t300rs_play_effect). The force keeps the
        /// first slot and the first id it has without a condition effect.
        /// A spring or a damper used to take the force's place, and a
        /// game's steering force was not sent while one played.
        /// <para>A condition effect is written when it is not the one the
        /// wheel holds, and the force when <paramref name="forceChanged"/>
        /// says so. One that has ended is not written here: its place is
        /// centering's again, and <see cref="Apply"/> stops it. Returns
        /// whether the wheel took every report, and sends none after one it
        /// refused.</para></summary>
        /// <param name="wave">The waveform a Thrustmaster runs itself
        /// (FfbEffectTypes) with <paramref name="peak"/>,
        /// <paramref name="period"/> and <paramref name="placement"/>, whose
        /// offset is the steering axis's as the peak is, or 0 for
        /// <paramref name="force"/>.</param>
        public static bool WriteGameForce(string devicePath, ushort vendorId, ushort productId, ConditionSet conditions,
            int conditionGain, short force, uint wave, int peak, int period, bool forceChanged, WavePlacement placement = default)
        {
            if (string.IsNullOrEmpty(devicePath)) return false;
            bool logitech = LogitechRawHidWriter.IsLogitechWheel(vendorId, productId);
            // The record goes first: a refused write leaves none, so the next frame writes them all.
            ConditionSet held = default;
            if (_gameConditions.TryRemove(devicePath, out var last) && last.Gain == conditionGain) held = last.Conditions;
            if (!Write(FfbEffectTypes.Spring, conditions.Spring, held.Spring)
                || !Write(FfbEffectTypes.Damper, conditions.Damper, held.Damper)
                || !Write(FfbEffectTypes.Friction, conditions.Friction, held.Friction)) return false;
            if (conditions != default) _gameConditions[devicePath] = (conditions, conditionGain);

            if (!forceChanged) return true;
            if (logitech)
                return force == 0 ? LogitechRawHidWriter.WriteStopEffect(devicePath, 0)
                    : LogitechRawHidWriter.WriteConstantForce(devicePath, 0, force);
            return wave != 0 ? ThrustmasterRawHidWriter.WritePeriodic(devicePath, wave, peak, period, placement.Phase, placement.Offset)
                : ThrustmasterRawHidWriter.WriteConstantForce(devicePath, force);

            bool Write(uint kind, ConditionAxisData wanted, ConditionAxisData holds)
            {
                if (!wanted.Plays || wanted == holds) return true;
                return logitech
                    ? LogitechRawHidWriter.WriteCondition(devicePath, LogitechSlotOf(kind), kind, wanted.PositiveCoefficient,
                        wanted.NegativeCoefficient, wanted.Offset, (int)wanted.DeadBand, (int)wanted.PositiveSaturation,
                        (int)wanted.NegativeSaturation, conditionGain, LogitechRawHidWriter.HasFrictionCap(productId))
                    : ThrustmasterRawHidWriter.WriteCondition(devicePath, kind, wanted.PositiveCoefficient,
                        wanted.NegativeCoefficient, wanted.Offset, (int)wanted.DeadBand, (int)wanted.PositiveSaturation,
                        (int)wanted.NegativeSaturation, conditionGain, ThrustmasterIdOf(kind));
            }
        }

        /// <summary>The next level of a wave on a Logitech or a Fanatec wheel
        /// that holds the one before it. Neither runs a wave itself, so it gets
        /// a level each 2 ms, and the pass does not wait for each to
        /// arrive (RawHidOutput.Start). A level of 0 stops the effect, and one
        /// in the midst of a wave is the neutral 1 (<see cref="WaveForce"/>),
        /// as lg4ff_update_slot sends it.</summary>
        public static RawHidOutput.Started StartForce(string devicePath, ushort vendorId, ushort productId, short force)
            => LogitechRawHidWriter.IsLogitechWheel(vendorId, productId)
                ? LogitechRawHidWriter.StartConstantForce(devicePath, 0, force)
                : FanatecRawHidWriter.StartWheelConstantForce(devicePath, force, productId);

        /// <summary>The force of a wave's moment as such a wheel is sent it,
        /// with the centering force added.</summary>
        public static short WaveForce(ushort vendorId, ushort productId, short level, short centeringLevel)
        {
            short force = MergedForce(vendorId, productId, level, centeringLevel);
            return force == 0 ? (short)1 : force;
        }

        /// <summary>The wave of a peer's frame with the moment it began here,
        /// which the frame does not tell. The frames that follow go on from
        /// that moment until one has no wave. A game that turns its wave up or
        /// down, or makes it faster, does not start it anew, and a wave that
        /// began again with each frame would never come to its other
        /// side.</summary>
        public static WheelWave PeerWave(string devicePath, WheelWave wave)
        {
            if (string.IsNullOrEmpty(devicePath)) return default;
            if (wave.Peak == 0)
            {
                _peerWaves.TryRemove(devicePath, out _);
                return default;
            }
            long began = _peerWaves.GetOrAdd(devicePath, static _ => EffectClock.NowMs);
            return wave with { Placement = wave.Placement with { At = began } };
        }

        /// <summary>The slot a Logitech wheel has a kind of condition effect
        /// in, a game's or centering's.</summary>
        private static int LogitechSlotOf(uint kind)
            => kind == FfbEffectTypes.Spring ? 1 : kind == FfbEffectTypes.Damper ? 2 : 3;

        /// <summary>The id a Thrustmaster has a kind of condition effect
        /// under, a game's or centering's.</summary>
        private static int ThrustmasterIdOf(uint kind)
            => kind == FfbEffectTypes.Spring ? ThrustmasterRawHidWriter.Spring
                : kind == FfbEffectTypes.Damper ? ThrustmasterRawHidWriter.Damper : ThrustmasterRawHidWriter.Friction;

        /// <summary>A Fanatec base's game effect and constant force, from this
        /// PC's pass or for a peer's wheel frame. The base plays every slot at
        /// once: hid-fanatecff sums each slot's effects on every tick,
        /// constants into the first and springs into the second
        /// (hid-ftecff.c ftecff_timer). So while a game's condition effect
        /// plays in its kind's slot, the first slot still takes the constant
        /// force, which carries Vehicle mode's centering force
        /// (<see cref="MergedForce"/>). The pass left the first slot at its
        /// last level then, and the centering force stood still. The game's
        /// condition is written when it is not the one the base holds, and
        /// the force when <paramref name="forceChanged"/> says so, so a
        /// centering force that moves does not send the game's effect
        /// again. Returns whether the base took every report, and sends none
        /// after one it refused.</summary>
        public static bool WriteFanatecGameForce(string devicePath, ushort productId, bool gameCondition, uint effect,
            int positiveCoefficient, int negativeCoefficient, int offset, int deadBand, int positiveSaturation,
            int negativeSaturation, int conditionGain, short force, int autoCenter, bool forceChanged)
        {
            if (string.IsNullOrEmpty(devicePath)) return false;
            if (gameCondition)
            {
                var game = new GameCondition(effect, positiveCoefficient, negativeCoefficient, offset, deadBand,
                    positiveSaturation, negativeSaturation, conditionGain);
                if (!_fanatecCondition.TryGetValue(devicePath, out var held) || held != game)
                {
                    // A refused write leaves no record, so the next frame tries again.
                    if (!FanatecRawHidWriter.WriteWheelCondition(devicePath, effect, positiveCoefficient, negativeCoefficient,
                            offset, deadBand, positiveSaturation, negativeSaturation, conditionGain))
                    {
                        _fanatecCondition.TryRemove(devicePath, out _);
                        return false;
                    }
                    _fanatecCondition[devicePath] = game;
                }
                return !forceChanged || FanatecRawHidWriter.WriteWheelConstantForce(devicePath, force, productId);
            }
            // The game's condition ended. Its slot is centering's again (Apply).
            _fanatecCondition.TryRemove(devicePath, out _);
            if (!FanatecRawHidWriter.WriteWheelConstantForce(devicePath, force, productId)) return false;
            // Re-assert the software centering spring each frame so it
            // survives a game-driven condition overwriting slot 1.
            if (autoCenter <= 0) return true;
            bool taken = FanatecRawHidWriter.WriteAutocenter(devicePath, autoCenter);
            SpringSlotWritten(devicePath);
            return taken;
        }

        /// <summary>The constant force as it goes on the wire, so two levels
        /// that give the wheel the same bytes are one force: eight bits on a
        /// Logitech and on a Fanatec base without the high resolution quirk,
        /// sixteen on one with it, and half the level on a Thrustmaster. A
        /// level of 0 is its own value, since it stops the effect.</summary>
        public static int WireForce(ushort vendorId, ushort productId, short level)
        {
            if (level == 0) return int.MinValue;
            if (ThrustmasterRawHidWriter.IsThrustmasterWheel(vendorId, productId))
                return ThrustmasterRawHidWriter.ConstantLevel(level);
            if (FanatecRawHidWriter.IsFanatecWheel(vendorId, productId) && FanatecRawHidWriter.IsFanatecHighRes(productId))
                return level;
            return (level + 0x8000) >> 8;
        }

        /// <summary>The level a peer's wheel is sent for <paramref name="level"/>:
        /// the lowest of the 256 that are one force to a wheel with eight bits
        /// (<see cref="WireForce"/>), or 1 where that is 0, which would stop the
        /// effect. Any other wheel is sent the level itself. The other PC's
        /// writer makes the same bytes of both.</summary>
        public static short StepOf(ushort vendorId, ushort productId, short level)
        {
            if (level == 0 || ThrustmasterRawHidWriter.IsThrustmasterWheel(vendorId, productId)
                || FanatecRawHidWriter.IsFanatecWheel(vendorId, productId) && FanatecRawHidWriter.IsFanatecHighRes(productId))
                return level;
            int lowest = (level + 0x8000 & 0xFF00) - 0x8000;
            return lowest == 0 ? (short)1 : (short)lowest;
        }

        /// <summary>Writes what changed of centering's effects.
        /// <paramref name="frame"/> is this poll's frame, empty in Spring
        /// mode, which lets go of whatever the wheel holds.
        /// <paramref name="gameCondition"/> and <paramref name="conditions"/>
        /// are the game's own condition effects this poll, as for
        /// <see cref="EffectsBeside"/>. They keep their places, and a place
        /// one has left gets centering's effect or a stop.
        /// <paramref name="autoCenterSpring"/> says Spring mode's centering
        /// spring is on, which on a Fanatec base has the spring slot. Returns
        /// whether the wheel took every report. The part of one it refused is
        /// written again at the next frame.</summary>
        public static bool Apply(string devicePath, ushort vendorId, ushort productId, in CenteringFrame frame, uint gameCondition,
            bool autoCenterSpring = false, ConditionSet conditions = default)
        {
            if (string.IsNullOrEmpty(devicePath)) return true;
            int vendor = LogitechRawHidWriter.IsLogitechWheel(vendorId, productId) ? Logitech
                : FanatecRawHidWriter.IsFanatecWheel(vendorId, productId) ? Fanatec
                : ThrustmasterRawHidWriter.IsThrustmasterWheel(vendorId, productId) ? Thrustmaster : 0;
            if (vendor == 0) return true;

            bool taken = true;
            bool had = _applied.TryGetValue(devicePath, out var prev);
            // A limit of 0 is the writers' word for no limit at all, so an effect with none is off, and an
            // effect that is off has no limit to compare.
            int springC = frame.SpringSaturation > 0 ? frame.SpringCoefficient : 0;
            int springS = springC > 0 ? frame.SpringSaturation : 0;
            int damperC = frame.DamperSaturation > 0 ? frame.DamperCoefficient : 0;
            int damperS = damperC > 0 ? frame.DamperSaturation : 0;
            int frictionS = frame.FrictionSaturation;
            // A game's condition effect holds its kind's place, and Spring mode's centering spring holds a
            // Fanatec base's spring slot.
            var game = GameKinds(vendor == Fanatec, gameCondition, conditions);
            bool springHeld = game.HasFlag(CenteringEffects.Spring) || (vendor == Fanatec && autoCenterSpring);
            // A wheel holds what it was last sent until it is told otherwise, by a run of PadForge that was
            // killed among others. So the first frame writes every slot or id centering uses, the empty ones
            // with a stop, as the Linux drivers do when they take a wheel (new-lg4ff lg4ff_init_slots,
            // hid-fanatecff ftecff_init_slots). A Thrustmaster's effects play until they are stopped (a play
            // count of 0, hid-tmt300rs.c t300rs_play_effect), so its four ids are stopped too. An empty first
            // frame is no exception: a run killed while Vehicle mode or a Release Test held the slots left
            // them playing, and the next run may start in Spring mode, whose frames are empty.
            if (!had)
                prev = new Applied(Unknown, 0, Unknown, 0, Unknown, vendor == Thrustmaster ? UnknownForce : 0,
                    GameInertia: vendor == Fanatec);

            var next = prev;
            bool capFriction = vendor == Logitech && LogitechRawHidWriter.HasFrictionCap(productId);

            // The spring.
            if (springHeld) next = next with { SpringCoefficient = Unknown };
            else if (prev.SpringCoefficient != springC || prev.SpringSaturation != springS)
            {
                bool ok = WriteCondition(vendor, devicePath, FfbEffectTypes.Spring, springC, springS, capFriction);
                taken &= ok;
                next = ok ? next with { SpringCoefficient = springC, SpringSaturation = springS }
                    : next with { SpringCoefficient = Unknown };
            }

            // The damper.
            if (game.HasFlag(CenteringEffects.Damper)) next = next with { DamperCoefficient = Unknown };
            else if (prev.DamperCoefficient != damperC || prev.DamperSaturation != damperS)
            {
                bool ok = WriteCondition(vendor, devicePath, FfbEffectTypes.Damper, damperC, damperS, capFriction);
                taken &= ok;
                next = ok ? next with { DamperCoefficient = damperC, DamperSaturation = damperS }
                    : next with { DamperCoefficient = Unknown };
            }

            // Friction, at a full coefficient under its limit.
            if (game.HasFlag(CenteringEffects.Friction)) next = next with { FrictionSaturation = Unknown };
            else if (prev.FrictionSaturation != frictionS)
            {
                bool ok = WriteCondition(vendor, devicePath, FfbEffectTypes.Friction, frictionS > 0 ? 10000 : 0, frictionS, capFriction);
                taken &= ok;
                next = next with { FrictionSaturation = ok ? frictionS : Unknown };
            }

            // A game's inertia on a Fanatec base, in the slot centering never uses.
            if (vendor == Fanatec)
            {
                if (gameCondition == FfbEffectTypes.Inertia) next = next with { GameInertia = true };
                else if (prev.GameInertia)
                {
                    bool ok = FanatecRawHidWriter.WriteWheelCondition(devicePath, FfbEffectTypes.Inertia, 0, 0, 0, 0, 0, 0, 100);
                    taken &= ok;
                    next = next with { GameInertia = !ok };
                }
            }

            // The centering force, where it has an effect of its own.
            if (vendor == Thrustmaster)
            {
                int wire = ThrustmasterRawHidWriter.ConstantLevel(frame.Level);
                if (prev.Force != wire)
                {
                    bool ok = ThrustmasterRawHidWriter.WriteConstantForce(devicePath, frame.Level, ThrustmasterRawHidWriter.CenteringForce);
                    taken &= ok;
                    next = next with { Force = ok ? wire : UnknownForce };
                }
            }

            if (!had || next != prev) _applied[devicePath] = next;
            return taken;
        }

        /// <summary>One condition effect in centering's own place on the
        /// wheel, symmetric about center. A coefficient of 0 stops it.</summary>
        private static bool WriteCondition(int vendor, string devicePath, uint kind, int coefficient, int saturation, bool capFriction)
        {
            switch (vendor)
            {
                case Logitech:
                    return coefficient <= 0
                        ? LogitechRawHidWriter.WriteStopEffect(devicePath, LogitechSlotOf(kind))
                        : LogitechRawHidWriter.WriteCondition(devicePath, LogitechSlotOf(kind), kind, coefficient, coefficient, 0, 0,
                            saturation, saturation, 100, capFriction);
                case Fanatec:
                    // The kind picks the slot, and a coefficient of 0 disables it (WriteWheelCondition).
                    return FanatecRawHidWriter.WriteWheelCondition(devicePath, kind, coefficient, coefficient, 0, 0,
                        saturation, saturation, 100);
                default:
                    // A coefficient of 0 stops the effect under the id (WriteCondition).
                    return ThrustmasterRawHidWriter.WriteCondition(devicePath, kind, coefficient, coefficient, 0, 0,
                        saturation, saturation, 100, ThrustmasterIdOf(kind));
            }
        }
    }
}
