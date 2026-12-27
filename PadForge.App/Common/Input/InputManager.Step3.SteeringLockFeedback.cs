using System;
using System.Globalization;
using PadForge.Engine.Data;
using PadForge.Engine.Common.Mapping;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    // Steering at-lock feedback layer (#94). When a steering source (winding /
    // 2D angle-to-axis / motion-lean / mouse travel) saturates at full lock, fire opt-in haptic
    // feedback so the wheel "hits a wall." Every channel is per-slot and off by
    // default; physical writes honor the per-slot test target. Runs after the
    // MappingSet eval has updated this frame's lock state in SourceKindRuntime.
    public partial class InputManager
    {
        /// <summary>True for a row that a steering source steers on the slot's
        /// controller: a stick axis of a gamepad, of a Nintendo or Extended
        /// controller, whose rows are numbered and whose layout tells the
        /// triggers apart, or a mouse or scroll row of Keyboard + Mouse. The
        /// motion rows are signed too and are no sticks.</summary>
        private bool IsSteeringTarget(string target, int slotIndex)
        {
            if (string.IsNullOrEmpty(target)) return false;
            if (target.StartsWith("RawAxis", StringComparison.Ordinal))
                return int.TryParse(target.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int axis)
                    && !SlotCustomLayouts[slotIndex].IsTriggerSlot(axis);
            return SourceEvaluator.IsRelativeMotionTarget(target)
                || (TargetIsBipolarAxis(target) && !MappingSetMigrator.IsMotionAxisTarget(target));
        }

        // "MotionLeanAuxX" joined the family with the #199 aux lean (audit
        // 2026-07-25, C9): the aux row runs the SAME TickMotionLean and
        // stores lock state under the same (slot, target, sourceIndex)
        // key, but its absence here left all four steering-lock feedback
        // toggles silently dead for a Nunchuk / left Joy-Con steering
        // source while the UI offered them.
        private static bool IsSteeringKind(string k)
            => k == "WindingStick" || k == "AngleToAxisX" || k == "AngleToAxisY"
            || k == "MotionLeanX" || k == "MotionLeanAuxX";

        /// <summary>Per-slot continuous steering AT-resistance (0..1), the largest
        /// any device on the slot fed this pass, published once at the end of
        /// Step 3, and read by UserEffectsDispatcher to ramp DualSense trigger
        /// resistance as a steering source approaches lock. 0 = inactive, and
        /// 0 on a slot no device fed on a pass that ran its rows.</summary>
        public readonly float[] SteeringAtResistance = new float[MaxPads];

        // This pass's steering resistance per slot, the largest each device's
        // feedback gave, the slots a device fed, and the slots whose rows this
        // pass did not run, which keep the value they had when no device fed
        // them. Step 3's thread only.
        private readonly float[] _steeringAtResistancePass = new float[MaxPads];
        private int _steeringAtResistanceFed, _steeringAtResistanceKept;

        /// <summary>Starts a pass's steering resistance: no device has fed any
        /// slot yet.</summary>
        internal void BeginSteeringResistancePass()
        {
            Array.Clear(_steeringAtResistancePass);
            _steeringAtResistanceFed = 0;
            _steeringAtResistanceKept = 0;
        }

        /// <summary>A slot whose rows this pass did not run, a quiet slot, an
        /// online device with no input yet or one whose mapping threw, keeps its
        /// value unless another device on it fed one. An offline device feeds
        /// nothing and keeps nothing, as a removed one.</summary>
        internal void KeepSteeringResistance(int slotIndex)
        {
            if ((uint)slotIndex < MaxPads) _steeringAtResistanceKept |= 1 << slotIndex;
        }

        /// <summary>One device's resistance on the slot. The slot takes the
        /// largest.</summary>
        private void FeedSteeringResistance(int slotIndex, float value)
        {
            _steeringAtResistanceFed |= 1 << slotIndex;
            if (value > _steeringAtResistancePass[slotIndex]) _steeringAtResistancePass[slotIndex] = value;
        }

        /// <summary>Ends the pass: every slot a device fed takes the largest
        /// value fed, a kept slot no device fed keeps its value, and any other
        /// slot takes 0.</summary>
        internal void PublishSteeringResistance()
        {
            for (int slot = 0; slot < MaxPads; slot++)
            {
                int bit = 1 << slot;
                if ((_steeringAtResistanceFed & bit) != 0 || (_steeringAtResistanceKept & bit) == 0)
                    SteeringAtResistance[slot] = _steeringAtResistancePass[slot];
            }
        }

        /// <summary>Per-slot PaletteStep cursor for the steering-lock lightbar's dedicated
        /// palette, advancing one entry per lock entry. Not persisted — restarts at 0.</summary>
        private readonly int[] _steeringLightbarCycleIndex = new int[MaxPads];

        /// <summary>Current steering trigger-vibration pulse strength (0..1) for the slot,
        /// from the channel-2 lock-feedback override. Read by both the Xbox impulse-trigger
        /// combine in ApplyForceFeedback and the DualSense AT-vibration block in the
        /// dispatcher. 0 when no pulse is active.</summary>
        public float GetSteeringTrigVib(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= MaxPads) return 0f;
            var ovr = SteeringTrigVibOverrides[slotIndex];
            if (ovr == null || !ovr.IsActive) return 0f;
            ovr.ComputeMotors(out ushort l, out ushort r);
            ushort v = l >= r ? l : r;
            return v / 65535f;
        }

        /// <summary>Fires the steering at-lock feedback channels for one device's
        /// frame. Rumble + impulse pulse on lock entry; the lightbar pulses to the
        /// configured color and fades on exit; a continuous AT-resistance value
        /// tracks how close the source is to lock and is fed to the slot's pass
        /// (<see cref="FeedSteeringResistance"/>). Feeds nothing when every
        /// channel is off.</summary>
        private void ApplySteeringLockFeedback(MappingSet ms, int slotIndex, PadSetting ps, UserDevice ud)
        {
            if (ms?.Rows == null || ps == null || slotIndex < 0 || slotIndex >= MaxPads) return;

            bool rumble   = ps.SteeringLockRumbleEnabled == "1";
            bool trigVib  = ps.SteeringLockTriggerVibEnabled == "1";
            bool lightbar = ps.SteeringLockLightbarEnabled == "1";
            bool atRes    = ps.SteeringLockATResistanceEnabled == "1";
            if (!rumble && !trigVib && !lightbar && !atRes) return;

            var runtime = GetSlotSourceKindRuntime(slotIndex);
            if (runtime == null) return;

            // Test-target scoping: when a device is the slot's test target, only it acts.
            Guid testTarget = TestRumbleTargetGuid[slotIndex];
            bool deviceAllowed = testTarget == Guid.Empty || (ud != null && ud.InstanceGuid == testTarget);
            // Leave before the row loop, not inside it. This method runs once
            // per assigned device per tick, and TryGetLockEdgeTransition is
            // DESTRUCTIVE: it clears PendingEdge as it reads. Checking
            // deviceAllowed after that call meant a non-target device consumed
            // the edge the test target was about to act on, so whether the
            // pulse fired depended on device iteration order.
            //
            // A device that is not the test target feeds no resistance. The
            // target's own pass feeds the slot's value, and with the target
            // absent from the slot nothing feeds it, so the pass ends it at 0
            // (PublishSteeringResistance).
            if (!deviceAllowed) return;

            int pulseMs        = ParsePositiveInt(ps.SteeringLockPulseMs, 80);          // rumble / trigger pulse
            int lightbarHoldMs = ParsePositiveInt(ps.SteeringLockLightbarHoldMs, 80);   // lightbar hold (its own)
            int fadeMs         = ParsePositiveInt(ps.SteeringLockLightbarFadeMs, 250);  // lightbar decay

            float maxApproach = 0f;
            foreach (var row in ms.Rows)
            {
                if (row?.Sources == null) continue;
                bool stickRow = IsSteeringTarget(row.Target, slotIndex);
                for (int si = 0; si < row.Sources.Count; si++)
                {
                    var src = row.Sources[si];
                    // Steering Kinds (winding / angle) plus the descriptor-driven
                    // "Motion Lean" input, which steers with Kind=Direct. Its
                    // lock state lives in the same SourceKindRuntime machine.
                    // A row modifier keeps the descriptor its source had and
                    // steers nothing, so its stale lock state is no feedback.
                    // A "Mouse Travel" input (#600) keeps its lock state there
                    // too, and on any row: its wheel has locks of its own
                    // whatever it drives, a virtual wheel's steering axis
                    // first of all, which is no gamepad stick.
                    if (src == null || IsRowModifierSource(src)) continue;
                    if (!SourceEvaluator.IsMouseTravel(src)
                        && !(stickRow
                             && (IsSteeringKind(src.Kind)
                                 || SourceCoercion.IsMotionLeanDescriptor(src.Descriptor)
                                 || SourceCoercion.IsMotionLeanAuxDescriptor(src.Descriptor))))
                        continue;

                    // A travel source's wheel, and its lock, are kept by the
                    // row's layer. The steering kinds keep no layer.
                    string lockLayer = SourceEvaluator.IsMouseTravel(src) ? row.LayerMask : null;
                    if (atRes)
                    {
                        float a = (float)runtime.GetLockApproach(slotIndex, row.Target, si, lockLayer);
                        if (a > maxApproach) maxApproach = a;
                    }

                    var edge = runtime.TryGetLockEdgeTransition(slotIndex, row.Target, si, out _, lockLayer);
                    if (edge == SourceKindRuntime.LockEdge.Enter)
                    {
                        // Channel 1: grip-motor rumble pulse.
                        if (rumble)
                            MacroRumbleOverrides[slotIndex]?.FireReactive(80, 80, pulseMs, 30);
                        // Channel 2: trigger-actuator pulse. MacroRumbleOverride only drives
                        // the grip motors, so this needs its own override whose scalar is
                        // routed to the triggers: Xbox impulse triggers in ApplyForceFeedback
                        // and DualSense trigger haptics via the dispatcher. Firing the grip
                        // override here would just duplicate channel 1 and never reach the
                        // trigger actuators.
                        if (trigVib)
                            SteeringTrigVibOverrides[slotIndex]?.FireReactive(80, 80, pulseMs, 30);
                        // Channel 3: lightbar pulse to the lock color (its own hold + decay).
                        if (lightbar)
                            FireSteeringLightbar(slotIndex, ps, lightbarHoldMs, fadeMs);
                    }
                    // Exit edge: the reactive rumble / lightbar overrides expire on
                    // their own hold+fade windows, so nothing to do here.
                }
            }

            // Channel 4: continuous AT resistance, the max approach across this
            // device's steering rows, and across the slot's devices at the end of
            // the pass. UserEffectsDispatcher reads it when the toggle is on.
            if (atRes) FeedSteeringResistance(slotIndex, maxApproach);
        }

        // Pulses every per-device lightbar on the slot to the lock color through the
        // same reactive macro-override channel the macro system uses.
        private void FireSteeringLightbar(int slotIndex, PadSetting ps, int holdMs, int fadeMs)
        {
            // Base / Fixed color.
            if (!TryParseHexColor(ps.SteeringLockLightbarColor, out byte fr, out byte fg, out byte fb))
            { fr = 0xFF; fg = 0; fb = 0; }
            // Resolve by the steering lock's own color source. Its palette is dedicated to the
            // steering lock (slotPaletteFallback: false), so PaletteStep with an empty palette
            // resolves to off — it never borrows another section's colors.
            var source = ParseSteeringColorSource(ps.SteeringLockLightbarColorSource);
            int cycle = _steeringLightbarCycleIndex[slotIndex];
            var (r, g, b) = ResolveOverrideLightbarColor(slotIndex, source, fr, fg, fb,
                ps.SteeringLockLightbarPaletteCsv, ref cycle, slotPaletteFallback: false);
            _steeringLightbarCycleIndex[slotIndex] = cycle;

            DateTime now = DateTime.UtcNow;
            DateTime holdEnd = now.AddMilliseconds(holdMs);
            DateTime expires = holdEnd.AddMilliseconds(fadeMs);
            foreach (var psCfg in EnumerateSlotDeviceConfigs(slotIndex))
            {
                if (psCfg == null) continue;
                psCfg.MacroOverrideR = r;
                psCfg.MacroOverrideG = g;
                psCfg.MacroOverrideB = b;
                psCfg.MacroOverrideHoldMode = MacroLightbarHoldMode.Reactive;
                psCfg.MacroOverrideHolder = null;
                psCfg.MacroOverrideStartUtc = now;
                psCfg.MacroOverrideHoldEndUtc = holdEnd;
                psCfg.MacroOverrideExpiresAtUtc = expires;
            }
        }

        private static int ParsePositiveInt(string s, int dflt)
        {
            // Memoized via Step 3's capped invariant cache; these settings
            // strings are parsed per device per poll tick while any
            // steering-lock channel is enabled.
            int v = TryParseIntStatic(s, int.MinValue);
            return v >= 0 ? v : dflt;
        }

        private static MacroLightbarColorSource ParseSteeringColorSource(string s)
            => Enum.TryParse<MacroLightbarColorSource>(s, out var v) ? v : MacroLightbarColorSource.Fixed;

        private static bool TryParseHexColor(string hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim().TrimStart('#');
            if (s.Length != 6) return false;
            return byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }
    }
}
