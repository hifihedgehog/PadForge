using System;
using System.Collections.Generic;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The dispatcher's lane for the pads that play a DualSense's trigger
    /// effects and are none (<see cref="ITriggerEffectPad"/>), the Flydigi
    /// Apex pads (#586) and the 2026 Steam Controller. Each pass it
    /// resolves the DualSense effect block each trigger should show, in
    /// the DualSense lane's own order, and hands it to the pad, which
    /// plays it as it can.
    ///
    /// <para>The order, first one present wins: a game's effect on the
    /// slot's virtual DualSense, a game mod's hold (#529), a macro's
    /// effect (#531), the Impulse Triggers levels as a vibration, the
    /// steering lock's pulse and resistance (#94) on a trigger the
    /// Adaptive Triggers group leaves off, and the Adaptive Triggers
    /// group. A pad that does not move its triggers takes neither the
    /// levels nor the steering lock's cues: Fold Trigger Rumble into Main
    /// Motors and the lock's own rumble bring both to its motors. The
    /// first three come
    /// latched from <see cref="TryGetInboundTriggerEffects(int, Span{byte}, Span{byte}, out bool, out bool)"/>:
    /// a trigger effect is set once and holds until it is replaced, on
    /// a DualSense and on these pads alike.</para>
    ///
    /// <para>A game's off stands for 100 ms before PadForge's own layers
    /// show through. Games set and clear an effect many times a second,
    /// and a release on each clear makes the trigger flutter
    /// (ApexSenseBridge AdaptiveTriggerBridge.cpp apply, and the same hold
    /// in Apex6HapticBridge.cpp, kTriggerClearHold).</para>
    /// </summary>
    internal sealed partial class UserEffectsDispatcher
    {
        internal const long TriggerOffHoldMs = 100;

        private sealed class TriggerSides
        {
            public readonly bool[] External = new bool[2];
            public readonly long[] OffSince = new long[2];
        }

        private readonly Dictionary<Guid, TriggerSides> _triggerSides = new();

        /// <summary>Such a pad on this slot shows a game's, a mod's or
        /// a macro's effect, so the writer keeps running: the effect ends
        /// at a time no event announces, the fifteen seconds after which a
        /// silent game is taken for gone.</summary>
        private volatile bool _triggerPadHoldsExternal;

        /// <summary>One bit per slot whose last pass saw such a pad, so a
        /// game's trigger write wakes that slot's dispatcher and no
        /// other's.</summary>
        private static int s_triggerPadSlots;

        /// <summary>The device's trigger effects, while its session or its
        /// stream runs, or null.</summary>
        internal static ITriggerEffectPad TriggerEffectPadOf(Guid device)
            => (ITriggerEffectPad)Flydigi.FlydigiApexService.SessionOf(device) ?? HapticToneService.TriggerPadOf(device);

        internal static bool SlotHasTriggerEffectPad(int padIndex)
            => (uint)padIndex < 32 && (System.Threading.Volatile.Read(ref s_triggerPadSlots) & (1 << padIndex)) != 0;

        private void NoteTriggerEffectPads(bool any, bool held)
        {
            _triggerPadHoldsExternal = held;
            if ((uint)_padIndex >= 32) return;
            int bit = 1 << _padIndex;
            int seen, next;
            do
            {
                seen = System.Threading.Volatile.Read(ref s_triggerPadSlots);
                next = any ? seen | bit : seen & ~bit;
            }
            while (seen != next && System.Threading.Interlocked.CompareExchange(ref s_triggerPadSlots, next, seen) != seen);
        }

        /// <summary>Hands the pad both triggers' blocks for this pass. True
        /// when either shows an effect that is not PadForge's own.</summary>
        /// <param name="impulseShown">Set when a trigger is in the time of a
        /// game's trigger rumble.</param>
        private bool DriveTriggerEffectPad(UserDevice ud, ITriggerEffectPad pad, DeviceSlotConfig devCfg,
            Guid testTarget, long nowMs, ref bool impulseShown)
        {
            Span<byte> left = stackalloc byte[11];
            Span<byte> right = stackalloc byte[11];
            TryGetInboundTriggerEffects(_padIndex, left, right, out bool haveLeft, out bool haveRight);

            // The Impulse Triggers levels, with the DualSense lane's linger:
            // a game drives the motor high and low between two passes, and
            // the vibration holds its mode for 100 ms after the last level
            // above zero.
            byte impulseRight = 0, impulseLeft = 0;
            bool targeted = pad.MovesTriggers && (testTarget == Guid.Empty || ud.InstanceGuid == testTarget);
            if (targeted)
                (impulseRight, impulseLeft) = SlotImpulseTriggerForDeviceProvider?.Invoke(_padIndex, ud.InstanceGuid)
                    ?? ((byte)0, (byte)0);
            if (impulseRight > 0) _impulseLastNonZeroTickRight[ud.InstanceGuid] = nowMs;
            if (impulseLeft > 0) _impulseLastNonZeroTickLeft[ud.InstanceGuid] = nowMs;
            bool rightLinger = targeted && _impulseLastNonZeroTickRight.TryGetValue(ud.InstanceGuid, out long lastRight)
                && nowMs - lastRight < ImpulseAtLingerMs;
            bool leftLinger = targeted && _impulseLastNonZeroTickLeft.TryGetValue(ud.InstanceGuid, out long lastLeft)
                && nowMs - lastLeft < ImpulseAtLingerMs;
            if (rightLinger || leftLinger) impulseShown = true;
            float steerVib = targeted ? SteeringTriggerVibProvider?.Invoke(_padIndex) ?? 0f : 0f;
            float steerRes = targeted ? SteeringAtResistanceProvider?.Invoke(_padIndex) ?? 0f : 0f;

            if (!_triggerSides.TryGetValue(ud.InstanceGuid, out var sides))
                _triggerSides[ud.InstanceGuid] = sides = new TriggerSides();

            bool held = DriveTriggerSide(pad, sides, right: true, right, haveRight,
                impulseRight, rightLinger, steerVib, steerRes, devCfg, nowMs);
            held |= DriveTriggerSide(pad, sides, right: false, left, haveLeft,
                impulseLeft, leftLinger, steerVib, steerRes, devCfg, nowMs);
            return held;
        }

        private static bool DriveTriggerSide(ITriggerEffectPad pad, TriggerSides sides, bool right,
            ReadOnlySpan<byte> inbound, bool have, byte impulse, bool linger,
            float steerVib, float steerRes, DeviceSlotConfig devCfg, long nowMs)
        {
            if (TakesInboundTrigger(sides.External, sides.OffSince, right ? 1 : 0, inbound, have, nowMs, out bool held))
            {
                pad.SetTriggerBlock(right, inbound, ours: false);
                return true;
            }
            if (held) return true;

            Span<byte> own = stackalloc byte[11];
            var mode = right ? devCfg.RightTriggerMode : devCfg.LeftTriggerMode;
            if (linger)
                Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock(impulse).CopyTo(own);
            else if (mode == AdaptiveTriggerMode.Off && steerVib > 0f)
                Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock((byte)Math.Clamp((int)(steerVib * 255f), 0, 255)).CopyTo(own);
            else if (mode == AdaptiveTriggerMode.Off && steerRes > 0f)
                Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock((byte)Math.Clamp((int)(steerRes * 255f), 0, 255)).CopyTo(own);
            else
                Ds5EffectSynthesizer.EncodeUserTrigger(devCfg, right, own);
            pad.SetTriggerBlock(right, own, ours: true);
            return false;
        }

        /// <summary>Whether a trigger shows the inbound block this pass.
        /// True for a block that names an effect. For an inbound off, or
        /// none, false, with <paramref name="held"/> true while the off
        /// has stood for less than <see cref="TriggerOffHoldMs"/> after an
        /// effect: the trigger then keeps what it has. Pure over its
        /// arguments.</summary>
        internal static bool TakesInboundTrigger(bool[] external, long[] offSince, int index,
            ReadOnlySpan<byte> inbound, bool have, long nowMs, out bool held)
        {
            held = false;
            if (have && inbound.Length >= 11 && inbound[0] != 0x00 && inbound[0] != 0x05)
            {
                external[index] = true;
                offSince[index] = 0;
                return true;
            }
            if (!external[index]) return false;
            if (offSince[index] == 0) offSince[index] = nowMs;
            if (nowMs - offSince[index] < TriggerOffHoldMs)
            {
                held = true;
                return false;
            }
            external[index] = false;
            offSince[index] = 0;
            return false;
        }
    }
}
