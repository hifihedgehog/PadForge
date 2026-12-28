using System.Collections.Generic;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Per-slot runtime state for stateful source kinds
        //  (Incremental accumulator; InvertOnHold is stateless).
        //  Cleared on profile switch (InputService.ResetRuntimeStateForProfileSwitch).
        // ─────────────────────────────────────────────
        private static readonly SourceKindRuntime[] _slotSourceKindRuntime = InitRuntime();
        private static SourceKindRuntime[] InitRuntime()
        {
            var arr = new SourceKindRuntime[MaxPads];
            for (int i = 0; i < MaxPads; i++) arr[i] = new SourceKindRuntime();
            return arr;
        }

        /// <summary>Drops Incremental accumulator state on every slot.
        /// Called by InputService on every profile switch so cruise-control
        /// / ramp throttle always starts neutral.</summary>
        public static void ClearSourceKindRuntime()
        {
            for (int i = 0; i < _slotSourceKindRuntime.Length; i++)
                _slotSourceKindRuntime[i]?.Clear();
            _stickTrimStates.Clear();
            // The gravity-lean pair's captured resting grip lives beside
            // the per-slot motion neutrals and follows the same
            // profile-switch hygiene.
            SourceCoercion.ResetGyroLeanNeutral();
            // The touch-momentum balls had NO reset site anywhere (#291):
            // a coast could survive a profile switch and resume under the
            // new profile. Same hygiene tier as the lean neutrals.
            SourceCoercion.ResetTouchMomentum();
            // The IR pointer's held aim (#485) rides the same tier: it carries
            // the outgoing profile's bar offset and smoothing.
            SourceCoercion.ForgetIrPointer();
            // The Motion Pitch, Yaw and Roll rows' simulated pose (#475).
            RequestMotionRowsReset(-1);
        }

        /// <summary>Drops one slot's steering and flick state. Called when a
        /// slot's rows are replaced wholesale, so a winding accumulator or a
        /// steering lock does not survive a structural mapping change and
        /// hand the re-authored row a stale full lock. SourceKindRuntime has
        /// carried ResetForSlot and ResetForRow since the steering work, both
        /// documented as the row-reorder drop, and neither had a caller
        /// anywhere in the repo until now.</summary>
        public static void ResetSourceKindRuntimeForSlot(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _slotSourceKindRuntime.Length) return;
            _slotSourceKindRuntime[slotIndex]?.ResetForSlot(slotIndex);
            // Replaced rows start the simulated pose over too (#475).
            RequestMotionRowsReset(slotIndex);
            // A wholesale row replacement drops the slot's coast state too
            // (#291), the same reasoning as the steering accumulators: a
            // re-authored mapping must not inherit a mid-flight ball.
            SourceCoercion.ResetTouchMomentumForSlot(slotIndex);
            // Nor the old rows' held IR aim (#485).
            SourceCoercion.ForgetIrPointerForSlot(slotIndex);
            // And the Base-row index built from the rows being replaced. An
            // in-place edit that keeps the row count would otherwise keep
            // resolving the old rows, because the list reference is unchanged.
            var setsForReset = SettingsManager.SlotMappingSets;
            if (setsForReset != null && slotIndex < setsForReset.Length)
            {
                var setForReset = setsForReset[slotIndex];
                if (setForReset != null) s_baseRowCaches.Remove(setForReset);
            }
            // And its stick-trim levels. The all-slots twin
            // (ClearSourceKindRuntime) already cleared these, so a per-slot
            // reset that skipped them let replaced rows inherit a previous
            // trim level whenever TrimResetOnRelease was off. Keys carry the
            // slot, so prune this slot's entries and leave the others alone.
            foreach (var key in _stickTrimStates.Keys)
                if (key.Slot == slotIndex) _stickTrimStates.TryRemove(key, out _);
        }

        /// <summary>Takes what the rows of a controller keep from pass to pass
        /// along to its new number when the controllers behind a deleted one
        /// close up: the Toggles, ramps and wheels of its sources, the wheels
        /// its macros and menus read, the levels its sticks trimmed, the
        /// presses its bounded inputs hold and the poses its motion is read
        /// against. The number it leaves keeps nothing. The caller holds the
        /// pass off (<see cref="EnterMenuPublication"/>) and goes from the
        /// lowest number up, so nothing is kept at the number a controller
        /// takes: the one that had it is gone or has moved on.</summary>
        internal static void MoveRowStates(int was, int now)
        {
            foreach (var kept in new[] { _slotSourceKindRuntime, _travelReadRuntimes })
            {
                Swap(kept, was, now);
                kept[now]?.MoveSlot(was, now);
                kept[was]?.Clear();
            }
            foreach (var (key, trim) in _stickTrimStates)
                if (key.Slot == was && _stickTrimStates.TryRemove(key, out _))
                    _stickTrimStates[(now, key.Target, key.Layer)] = trim;
            BoundedReads.MoveSlot(was, now);
            SourceCoercion.MoveSlot(was, now);
        }

        /// <summary>Forgets the resting grips the motion of a controller was
        /// read against, as it is gone. The next controller at its number takes
        /// the pose its device rests in then. The caller holds the pass off
        /// (<see cref="EnterMenuPublication"/>).</summary>
        internal static void ForgetRestingGrips(int slot)
        {
            _slotSourceKindRuntime[slot].ResetMotionNeutral();
            SourceCoercion.ForgetRestingGrips(slot);
        }

        // ─────────────────────────────────────────────
        //  Stick-trim combine state (#155)
        //
        //  One stored level per (slot, target, layer): the same keying
        //  family as SourceKindRuntime's (slot, target, srcIdx)
        //  accumulators, with the layer added because a Base row and a
        //  Shift row on the same target are distinct rows with distinct
        //  levels. Rows are DTOs (the compiled-expression cache keeps
        //  state off them deliberately), so the level lives here.
        //  Cleared with the other accumulators above.
        // ─────────────────────────────────────────────
        private sealed class StickTrimState
        {
            public float Level = 1f;
            public bool WasHeld;
            // Frame idempotence: the Extended/KBM/MIDI evaluators run
            // once per assigned DEVICE per frame (per-UserSetting pass),
            // so without this gate a two-device slot would advance the
            // level twice per tick and double-process the release edge.
            // The gamepad path is already once-per-frame via multiDone;
            // this covers every path uniformly.
            public long LastSeq = -1;
            public float LastOutput;
        }

        // Incremented once per polling frame in
        // BeginFrameMultiSourceTracking, read by EvaluateStickTrim.
        private static long _stickTrimFrameSeq;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            (int Slot, string Target, string Layer), StickTrimState> _stickTrimStates = new();

        /// <summary>Stick-trim combine (#155): the row's LAST contributing
        /// source is the trim stick, every earlier contributing source
        /// gates. While the gate is held, the trim axis's signed
        /// deflection past <see cref="MappingRow.TrimDeadzone"/> slides a
        /// stored level (stick up raises, down lowers, at
        /// <see cref="MappingRow.TrimRate"/> percent per second at full
        /// deflection), and the row outputs gate × level. Released, the
        /// row outputs 0 and <see cref="MappingRow.TrimResetOnRelease"/>
        /// decides whether the level snaps back to 100%.
        ///
        /// <para>The trim source is side-evaluated as a bipolar axis
        /// (the SourceKindRuntimeReadAxisLikeFloat pattern) because a
        /// trigger contribution folds the sign away (rest reads 0.5).
        /// SDL's stick convention reaches this read unflipped (the Y
        /// negation seams live on the stick-target writes only), so a
        /// raw stick-up is NEGATIVE and negative-raises here. A user
        /// who wants the opposite feel inverts the trim source.</para></summary>
        private static float EvaluateStickTrim(MappingRow row, int slotIndex, double dt,
            CustomInputState currentState, string currentDeviceGuid)
        {
            var srcs = SnapshotSources(row, out int srcsCount);

            // Last contributing source = trim; the rest gate.
            int trimIdx = -1;
            for (int i = srcsCount - 1; i >= 0; i--)
            {
                var s = srcs[i];
                if (s == null || IsRowModifierSource(s)) continue;
                trimIdx = i;
                break;
            }

            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;

            // Lazily filled on the first empty-guid source, the shape the three
            // positional contribution builders already use.
            List<CustomInputState> trimSlotStates = null;
            List<string> trimSlotOwners = null;

            float gate = 0f;
            for (int i = 0; i < srcsCount; i++)
            {
                if (i == trimIdx) continue;
                var src = srcs[i];
                if (src == null || IsRowModifierSource(src)) continue;
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false)) continue;
                if (string.IsNullOrEmpty(src.DeviceGuid)
                    && ReadsKeysOnPassInHand(src, currentDeviceGuid, slotIndex, currentState))
                {
                    // Its keys read the controllers they name (KeyHeld), so the
                    // pass in hand reads it once. A gated one reads its gates
                    // on each device in the walk below (ReadsKeysOnPassInHand).
                    float kv = SourceEvaluator.EvaluateForTriggerTarget(
                        currentState, src, slotIndex, row.Target, i, slotRuntime, dt,
                        evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask);
                    if (kv > gate) gate = kv;
                    continue;
                }
                // Empty DeviceGuid = "the device currently being evaluated"
                // (the documented MappingSource.DeviceGuid contract, same
                // resolution the single-source per-target evaluators use).
                if (string.IsNullOrEmpty(src.DeviceGuid))
                {
                    // "any device": this row is evaluated ONCE per frame (the
                    // multi-source de-dup, and the replay guard hands the same
                    // answer to every later caller), so reading only the
                    // first-evaluated device's state dropped a gate held on any
                    // other device on the slot. Take the strongest pull across
                    // the slot, each device read under its own identity.
                    if (trimSlotStates == null)
                        trimSlotStates = GetSlotDeviceStates(slotIndex, currentState, currentDeviceGuid, out trimSlotOwners);
                    if (TryPhoneForEmptySpan(trimSlotStates, src, slotIndex, out var phoneState, out var phoneGuid))
                    {
                        float pv = SourceEvaluator.EvaluateForTriggerTarget(
                            phoneState, src, slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: phoneGuid, layer: row.LayerMask);
                        if (pv > gate) gate = pv;
                        continue;
                    }
                    for (int d = 0; d < trimSlotStates.Count; d++)
                    {
                        if (!HasAxesFor(trimSlotOwners[d], src, trimSlotStates[d])) continue;
                        float av = SourceEvaluator.EvaluateForTriggerTarget(
                            trimSlotStates[d], src, slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: trimSlotOwners[d], layer: row.LayerMask);
                        if (av > gate) gate = av;
                    }
                    continue;
                }
                var devState = LookupDeviceState(src.DeviceGuid);
                if (devState == null) continue;
                float v = SourceEvaluator.EvaluateForTriggerTarget(
                    devState, src, slotIndex, row.Target, i, slotRuntime, dt,
                    evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask);
                if (v > gate) gate = v;
            }

            var key = (slotIndex, row.Target ?? "", row.LayerMask ?? "Base");
            var st = _stickTrimStates.GetOrAdd(key, _ => new StickTrimState());

            // Second per-device pass in the same frame: replay the
            // frame's output instead of advancing the level again.
            long seq = _stickTrimFrameSeq;
            if (st.LastSeq == seq) return st.LastOutput;

            bool held = gate > 0.05f;
            if (held && trimIdx >= 0)
            {
                var trimSrc = srcs[trimIdx];
                if (!IsSourceSuppressedPostpone(slotIndex, trimSrc, stickRead: true))
                {
                    float v = 0f;
                    if (string.IsNullOrEmpty(trimSrc.DeviceGuid)
                        && ReadsKeysOnPassInHand(trimSrc, currentDeviceGuid, slotIndex, currentState, stickRead: true))
                    {
                        // Its keys read the controllers they name (KeyHeld). A
                        // gated one takes the walk below.
                        v = SourceEvaluator.EvaluateForBipolarAxisTarget(
                            currentState, trimSrc, slotIndex, row.Target, trimIdx, slotRuntime, dt,
                            evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask);
                    }
                    else if (string.IsNullOrEmpty(trimSrc.DeviceGuid))
                    {
                        // Signed read, so the strongest deflection wins by
                        // magnitude rather than by max, the same selection the
                        // bipolar builder applies to an any-device pair.
                        if (trimSlotStates == null)
                            trimSlotStates = GetSlotDeviceStates(slotIndex, currentState, currentDeviceGuid, out trimSlotOwners);
                        for (int d = 0; d < trimSlotStates.Count; d++)
                        {
                            if (!HasAxesFor(trimSlotOwners[d], trimSrc, trimSlotStates[d], stickRead: true)) continue;
                            float tv = SourceEvaluator.EvaluateForBipolarAxisTarget(
                                trimSlotStates[d], trimSrc, slotIndex, row.Target, trimIdx, slotRuntime, dt,
                                evaluatedDeviceGuid: trimSlotOwners[d], layer: row.LayerMask);
                            if (System.Math.Abs(tv) > System.Math.Abs(v)) v = tv;
                        }
                        if (TryPhoneForEmptySpan(trimSlotStates, trimSrc, slotIndex, out var phoneState, out var phoneGuid, stickRead: true))
                            v = SourceEvaluator.EvaluateForBipolarAxisTarget(
                                phoneState, trimSrc, slotIndex, row.Target, trimIdx, slotRuntime, dt,
                                evaluatedDeviceGuid: phoneGuid, layer: row.LayerMask);
                    }
                    else
                    {
                        var trimState = LookupDeviceState(trimSrc.DeviceGuid);
                        v = trimState == null ? 0f : SourceEvaluator.EvaluateForBipolarAxisTarget(
                            trimState, trimSrc, slotIndex, row.Target, trimIdx, slotRuntime, dt,
                            evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask);
                    }
                    st.Level = AdvanceStickTrimLevel(
                        st.Level, v, row.TrimDeadzone, row.TrimRate, dt);
                }
            }
            else if (!held && st.WasHeld && row.TrimResetOnRelease)
            {
                st.Level = 1f;
            }
            st.WasHeld = held;

            float output = held ? gate * st.Level : 0f;
            st.LastSeq = seq;
            st.LastOutput = output;
            return output;
        }

        /// <summary>Pure stick-trim level step (#155). Deflection at or
        /// below the deadzone leaves the level alone; past it, speed
        /// rescales from zero at the deadzone edge to the full
        /// <paramref name="ratePct"/> (percent of range per second) at
        /// full deflection. Negative trim (a raw SDL stick pushed up)
        /// raises the level. Clamped to [0, 1].</summary>
        internal static float AdvanceStickTrimLevel(
            float level, float trimValue, int deadzonePct, int ratePct, double dt)
        {
            float dz = System.Math.Clamp(deadzonePct, 0, 95) / 100f;
            float mag = System.Math.Abs(trimValue);
            if (mag <= dz) return level;
            float eff = (mag - dz) / (1f - dz) * System.Math.Sign(trimValue);
            float rate = System.Math.Max(1, ratePct) / 100f;
            return System.Math.Clamp(level + (-eff) * rate * (float)dt, 0f, 1f);
        }

        /// <summary>The per-slot source-kind runtime, for the steering lock-feedback
        /// pass (reads the at-lock edge / approach the steering ticks recorded).</summary>
        internal static SourceKindRuntime GetSlotSourceKindRuntime(int slot)
            => (slot >= 0 && slot < _slotSourceKindRuntime.Length) ? _slotSourceKindRuntime[slot] : null;

        // Frame delta tracked per slot. Set by ApplyMappingSetToGamepad
        // each frame from the engine's polling-loop timestamp.
        private static readonly double[] _lastEvalTime = new double[MaxPads];

        /// <summary>Test seam, on the thread that sets it: the frame clock in
        /// seconds, in place of the Stopwatch, so two runs of the rows see the
        /// same frame times.</summary>
        [System.ThreadStatic] internal static System.Func<double> FrameSecondsForTest;

        /// <summary>Test seam, on the thread that sets it: the activators'
        /// clock in DateTime ticks, in place of DateTime.UtcNow.</summary>
        [System.ThreadStatic] internal static System.Func<long> ActivatorClockForTest;

        // ─────────────────────────────────────────────
        //  Multi-source cross-device evaluation tracking
        //
        //  Every multi-source row (regardless of CombineMode) must
        //  evaluate row.Sources once per frame, cross-device, so the
        //  user's chosen combine actually operates on the full
        //  contributions list. The per-device-pass model used by
        //  single-source rows filters by current device, which makes
        //  Sum / Average / AND / XOR / Custom degrade to either OR or
        //  MaxAbs depending on Step 4's recombine when sources span
        //  multiple devices (each pass sees a one-element list).
        //
        //  _multiSourceEvaluatedTargetsBySlot tracks which row targets
        //  have already been evaluated this frame for each slot, so
        //  the second, third … device pass for the slot skips the row
        //  entirely instead of zero-overwriting it.
        //  BeginFrameMultiSourceTracking() at the top of
        //  UpdateOutputStates clears every slot's set.
        // ─────────────────────────────────────────────
        private static readonly HashSet<string>[] _multiSourceEvaluatedTargetsBySlot = InitMultiSourceTracking();
        private static HashSet<string>[] InitMultiSourceTracking()
        {
            var arr = new HashSet<string>[MaxPads];
            for (int i = 0; i < MaxPads; i++) arr[i] = new HashSet<string>(System.StringComparer.Ordinal);
            return arr;
        }

        /// <summary>Called once per polling frame at the top of
        /// <see cref="UpdateOutputStates"/>. Resets the per-slot
        /// multi-source tracking so the new frame's first device pass
        /// triggers fresh cross-device evaluation, and stamps the
        /// per-slot frame dt so every per-target evaluator the cycle
        /// runs (ApplyMappingSetToGamepad, TryEvaluateMappingSet* for
        /// Extended/MIDI/KBM/Touchpad targets) reads the SAME dt.
        /// Without this, the second caller in a cycle was seeing a
        /// near-zero microsecond dt and the Incremental accumulator
        /// crawled at ~1000x slower than configured rate.</summary>
        private static void BeginFrameMultiSourceTracking()
        {
            for (int i = 0; i < _multiSourceEvaluatedTargetsBySlot.Length; i++)
                _multiSourceEvaluatedTargetsBySlot[i].Clear();
            _stickTrimFrameSeq++;
            // Same stamp reaches the source-kind runtimes, so Incremental and
            // Ramped can tell a second device's pass from a new frame.
            for (int i = 0; i < _slotSourceKindRuntime.Length; i++)
            {
                var rt = _slotSourceKindRuntime[i];
                if (rt != null) rt.FrameSeq = _stickTrimFrameSeq;
            }
            StampFrameDelta();
        }

        // One frame dt captured at frame start, valid for every evaluator
        // call in the same UpdateOutputStates pass. Per-slot to preserve
        // the "first frame on this slot returns 0" guard.
        private static readonly double[] _currentFrameDelta = new double[MaxPads];

        private static void StampFrameDelta()
        {
            double now = FrameSecondsForTest?.Invoke() ?? (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
            for (int slot = 0; slot < _lastEvalTime.Length; slot++)
            {
                double last = _lastEvalTime[slot];
                _lastEvalTime[slot] = now;
                if (last <= 0)
                {
                    _currentFrameDelta[slot] = 0; // first frame on this slot
                    continue;
                }
                double dt = now - last;
                if (dt > 0.25) dt = 0.25; // resume-from-sleep guard
                _currentFrameDelta[slot] = dt;
            }
        }

        // Reads the frame dt captured by BeginFrameMultiSourceTracking. It
        // advances nothing, so every evaluator in the same cycle reads the
        // same value whatever the call order.
        private static double CurrentFrameDelta(int slot)
        {
            if (slot < 0 || slot >= _currentFrameDelta.Length) return 0;
            return _currentFrameDelta[slot];
        }

        // ─────────────────────────────────────────────
        //  Shift layer activator state (v1 — multi-activator)
        //
        //  Each slot carries a ShiftRuntime instance that tracks every
        //  activator's was-down latch and toggle-engaged flag, plus an
        //  ordered engagement stack for last-engaged-wins resolution.
        //  Per-slot, per-activator. Cleared on profile switch and on
        //  slot-index compaction.
        // ─────────────────────────────────────────────

        /// <summary>Per-slot runtime state for shift activators. One instance
        /// per slot; resized when the slot's <see cref="MappingSet.ShiftActivators"/>
        /// list grows or shrinks. The <see cref="Stack"/> records the order
        /// activators engaged in; the most recently engaged sits at the tail
        /// (last-engaged-wins).</summary>
        private sealed class StickyBaseline
        {
            public bool[] Buttons;
            /// <summary>The first pad's click, for a program's device whose
            /// button 16 is its own (CustomInputState.OwnButtonSixteen),
            /// where the Buttons copy does not hold it.</summary>
            public bool FirstPadClicked;
            public int[]  Axis;
            public int[]  Sliders;
            public int[]  Povs;
            /// <summary>Per-pad-per-slot finger-down snapshot, flattened
            /// across every touchpad surface on the device. Layout:
            /// <c>[pad0.f0, pad0.f1, ..., pad1.f0, pad1.f1, ...]</c>.
            /// Used only for cross-pad rising-edge detection in
            /// <see cref="ComputeStickyConsumerHeld"/>; order is stable
            /// across captures within a single device session because
            /// <see cref="CustomInputState.Touchpads"/> shape is fixed
            /// at device-open time.</summary>
            public bool[] TouchpadFingerDown;
        }

        /// <summary>Per-activator snapshot of every slot-assigned device's
        /// state at the moment Sticky engaged. Cross-device consumer
        /// detection walks this dictionary on every poll so a button
        /// pressed on Device B disengages a Sticky activator anchored to
        /// Device A.</summary>
        private sealed class StickyEngagementSnapshot
        {
            public readonly Dictionary<string, StickyBaseline> ByDevice =
                new Dictionary<string, StickyBaseline>(System.StringComparer.OrdinalIgnoreCase);
        }

        // Threshold for axis/slider deviation from baseline (raw 0..65535
        // unsigned). 8192 ≈ 12.5% of full range — pulled-trigger
        // territory or a clearly-deliberate stick push, not idle drift.
        private const int StickyAxisDeltaThreshold = 8192;

        /// <summary>Walks every UserSetting assigned to the given slot
        /// and snapshots that device's input state into the returned
        /// engagement snapshot. Used at Sticky-engage time so the
        /// subsequent per-frame scan can spot consumer activity on ANY
        /// of the slot's devices, not just the activator's own.
        ///
        /// <para>Lock ordering: take a snapshot of the slot's device
        /// GUIDs under <c>UserSettings.SyncRoot</c>, release that lock,
        /// then call <see cref="LookupDeviceState"/> (which itself
        /// acquires <c>UserDevices.SyncRoot</c>) for each guid. Never
        /// hold both locks at once — the rest of the codebase nests
        /// <c>UserDevices → UserSettings</c> and inverting that order
        /// here would deadlock against other code paths.</para></summary>
        private static StickyEngagementSnapshot CaptureStickyEngagementSnapshot(int slotIndex)
        {
            var snap = new StickyEngagementSnapshot();
            var settings = SettingsManager.UserSettings;
            if (settings == null) return snap;

            // Step 1: gather slot-assigned device GUIDs under the
            // UserSettings lock only.
            var guids = new List<string>();
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us == null || us.MapTo != slotIndex) continue;
                    var guidStr = us.InstanceGuid.ToString();
                    if (!snap.ByDevice.ContainsKey(guidStr))
                    {
                        // Reserve the slot now so duplicates are dropped
                        // without another contains check below.
                        snap.ByDevice[guidStr] = null;
                        guids.Add(guidStr);
                    }
                }
            }

            // Step 2: outside the UserSettings lock, look up each device
            // state (LookupDeviceState takes UserDevices.SyncRoot
            // internally). Drop entries whose device is offline.
            for (int i = 0; i < guids.Count; i++)
            {
                var guidStr = guids[i];
                var devState = LookupDeviceState(guidStr);
                if (devState == null)
                {
                    snap.ByDevice.Remove(guidStr);
                    continue;
                }
                snap.ByDevice[guidStr] = CaptureStickyBaseline(devState);
            }
            return snap;
        }

        /// <summary>True when any device in the engagement snapshot has
        /// consumer activity not present in its baseline. Iterates every
        /// snapshotted device and OR's the per-device check.</summary>
        private static bool ComputeStickyConsumerHeldAcrossSlot(StickyEngagementSnapshot snap)
        {
            if (snap == null) return false;
            foreach (var kv in snap.ByDevice)
            {
                var current = LookupDeviceState(kv.Key);
                if (current == null) continue;
                if (ComputeStickyConsumerHeld(kv.Value, current)) return true;
            }
            return false;
        }

        /// <summary>Snapshots every consumer-input channel on the device
        /// state passed in so a later <see cref="ComputeStickyConsumerHeld"/>
        /// call can spot any "new" activity. Returns null when state is
        /// null.</summary>
        private static StickyBaseline CaptureStickyBaseline(CustomInputState state)
        {
            if (state == null) return null;
            var b = new StickyBaseline();
            if (state.Buttons != null)
            {
                b.Buttons = new bool[state.Buttons.Length];
                System.Array.Copy(state.Buttons, b.Buttons, state.Buttons.Length);
            }
            if (state.Axis != null)
            {
                b.Axis = new int[state.Axis.Length];
                System.Array.Copy(state.Axis, b.Axis, state.Axis.Length);
            }
            if (state.Sliders != null)
            {
                b.Sliders = new int[state.Sliders.Length];
                System.Array.Copy(state.Sliders, b.Sliders, state.Sliders.Length);
            }
            if (state.Povs != null)
            {
                b.Povs = new int[state.Povs.Length];
                System.Array.Copy(state.Povs, b.Povs, state.Povs.Length);
            }
            if (state.Touchpads != null)
            {
                int total = 0;
                for (int p = 0; p < state.Touchpads.Length; p++)
                    total += state.Touchpads[p]?.MaxFingers ?? 0;
                if (total > 0)
                {
                    b.TouchpadFingerDown = new bool[total];
                    int o = 0;
                    for (int p = 0; p < state.Touchpads.Length; p++)
                    {
                        var pad = state.Touchpads[p];
                        if (pad == null) continue;
                        for (int f = 0; f < pad.MaxFingers; f++)
                            b.TouchpadFingerDown[o++] = pad.FingerDown[f];
                    }
                }
            }
            // TouchpadClick lives in Buttons[16] now and is already captured
            // by the Buttons[] copy above, apart from a program's device whose
            // button 16 is its own.
            b.FirstPadClicked = state.FirstPadClicked;
            return b;
        }

        /// <summary>True when any consumer-input channel has activity not
        /// present in the baseline: a newly-pressed button, an axis/slider
        /// that moved past the deviation threshold, a POV direction that
        /// transitioned away from centered (or to a different direction),
        /// a touchpad-finger contact rising edge, or a touchpad-click
        /// rising edge. Gyro/accel are deliberately ignored — idle hand
        /// movement would constantly release Sticky.</summary>
        private static bool ComputeStickyConsumerHeld(StickyBaseline baseline, CustomInputState current)
        {
            if (baseline == null || current == null) return false;

            if (baseline.Buttons != null && current.Buttons != null)
            {
                int n = System.Math.Min(baseline.Buttons.Length, current.Buttons.Length);
                for (int k = 0; k < n; k++)
                    if (current.Buttons[k] && !baseline.Buttons[k]) return true;
            }
            if (baseline.Axis != null && current.Axis != null)
            {
                int n = System.Math.Min(baseline.Axis.Length, current.Axis.Length);
                for (int k = 0; k < n; k++)
                    if (System.Math.Abs(current.Axis[k] - baseline.Axis[k]) > StickyAxisDeltaThreshold)
                        return true;
            }
            if (baseline.Sliders != null && current.Sliders != null)
            {
                int n = System.Math.Min(baseline.Sliders.Length, current.Sliders.Length);
                for (int k = 0; k < n; k++)
                    if (System.Math.Abs(current.Sliders[k] - baseline.Sliders[k]) > StickyAxisDeltaThreshold)
                        return true;
            }
            if (baseline.Povs != null && current.Povs != null)
            {
                int n = System.Math.Min(baseline.Povs.Length, current.Povs.Length);
                for (int k = 0; k < n; k++)
                    if (current.Povs[k] != -1 && current.Povs[k] != baseline.Povs[k])
                        return true;
            }
            if (baseline.TouchpadFingerDown != null && current.Touchpads != null)
            {
                // Walk the flattened per-pad-per-slot snapshot in the same
                // order CaptureBaseline laid it down. Rising edge on any
                // slot = consumer-input activity.
                int o = 0;
                for (int p = 0; p < current.Touchpads.Length; p++)
                {
                    var pad = current.Touchpads[p];
                    if (pad == null) continue;
                    for (int f = 0; f < pad.MaxFingers; f++)
                    {
                        if (o >= baseline.TouchpadFingerDown.Length) break;
                        if (pad.FingerDown[f] && !baseline.TouchpadFingerDown[o]) return true;
                        o++;
                    }
                }
            }
            // Touchpad-click rising edge is covered by the Buttons[] loop
            // above (Buttons[16] = SDL_GAMEPAD_BUTTON_TOUCHPAD), and here for a
            // program's device whose button 16 is its own.
            if (current.OwnButtonSixteen && current.FirstPadClicked && !baseline.FirstPadClicked) return true;
            return false;
        }

        private sealed class ShiftRuntime
        {
            public bool[] WasDown = System.Array.Empty<bool>();
            public bool[] ToggleOn = System.Array.Empty<bool>();
            public long[] EngageStartTicks = System.Array.Empty<long>(); // v2 Delay debounce
            // v3 Cycle (#119): per-activator cursor (0 = Base, 1..N index the
            // queued layers) and the Previous-button down latch. The Next button
            // uses the shared WasDown latch; Previous gets its own.
            public int[] CycleIndex = System.Array.Empty<int>();
            public bool[] CyclePrevWasDown = System.Array.Empty<bool>();
            // Cycle mode caches the split CycleLayers string per-activator
            // so the polling-thread tick doesn't reallocate every frame.
            // Recomputed when the source string changes.
            public string[][] CycleLayersSplit = System.Array.Empty<string[]>();
            public string[] CycleLayersSource = System.Array.Empty<string>();
            // v3 Sticky mode: per-activator engaged flag, falling-edge
            // tracking latch, and a per-slot engagement snapshot of every
            // assigned device's state at engage time. Cross-device aware:
            // consumer detection walks all snapshotted devices' current
            // states so a Sticky activator on a keyboard releases when
            // the user moves a stick on a gamepad on the same slot.
            public bool[] StickyEngaged = System.Array.Empty<bool>();
            // Tracks whether at least one non-baseline consumer input was
            // active last frame. Sticky releases on the falling edge —
            // i.e. when this was true and is now false — so the layer
            // stays engaged for the full duration the consumer is held.
            public bool[] StickyConsumerActive = System.Array.Empty<bool>();
            // Per-activator engagement snapshot covering EVERY device
            // assigned to the slot at the moment Sticky engaged. Consumer
            // detection walks each snapshotted device's current state
            // against its baseline so a Sticky activator on Device A
            // still releases when the user presses something on Device B.
            // Gyro/accel are intentionally excluded (idle hand movement
            // would constantly release the layer).
            public StickyEngagementSnapshot[] StickyBaselines = System.Array.Empty<StickyEngagementSnapshot>();
            // #206 long-press: per-activator once-per-hold latch. With
            // DelayMs > 0 the edge modes (Toggle / Latch / Sticky) fire
            // when the hold crosses the threshold, and this keeps the
            // continued hold from re-firing every frame. Cleared on
            // release.
            public bool[] LongPressFired = System.Array.Empty<bool>();
            // v7 double-press gate (translator v25): raw-input latch for
            // rising-edge detection (WasDown stores the GATED read for
            // DoublePressMs activators, so the raw edge needs its own
            // latch), the first press's anchor timestamp, and whether the
            // second press of a qualifying pair is currently held.
            public bool[] DoublePressRawWasDown = System.Array.Empty<bool>();
            public long[] DoublePressAnchorTicks = System.Array.Empty<long>();
            public bool[] DoublePressActive = System.Array.Empty<bool>();
            // v9 host-layer condition (#370 follow-up): per-activator
            // press-latched gate verdict plus the raw-input latch its
            // rising-edge detection needs (WasDown stores the GATED read,
            // the same reason the double-press gate keeps its own raw
            // latch). The Prev pair serves the Cycle Previous button,
            // which reads outside the shared input path.
            public bool[] HostGateOpen = System.Array.Empty<bool>();
            public bool[] HostGateRawWasDown = System.Array.Empty<bool>();
            public bool[] HostGatePrevOpen = System.Array.Empty<bool>();
            public bool[] HostGatePrevRawWasDown = System.Array.Empty<bool>();
            // #206 auto-cancel: last tick the engaged layer showed
            // activity (stamped at engage, refreshed from
            // LayerOutputTicks). Only meaningful while ToggleOn and
            // AutoCancelMs > 0.
            public long[] AutoCancelLastActivityTicks = System.Array.Empty<long>();
            // v6 release linger (translator v22): Hold mode's pending
            // disengage deadline (UTC ticks). While the input is engaged
            // the deadline is pushed forward; after release the layer
            // stays engaged until the deadline passes, and a re-press
            // pushes it forward again (cancel-on-re-press). Only
            // meaningful when ReleaseDelayMs > 0.
            public long[] HoldLingerUntilTicks = System.Array.Empty<long>();
            // #206 auto-cancel: per-layer last-output-activity ticks,
            // written by StampLayerActivity from the row write sites on
            // the polling thread and read by the Toggle auto-cancel
            // block on the same thread.
            // ConcurrentDictionary because Clear() runs on the UI thread
            // (ApplyProfile / the 30 Hz per-app auto-switch) while the
            // polling thread stamps, the same reason _stickTrimStates is
            // concurrent.
            public readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> LayerOutputTicks =
                new(System.StringComparer.Ordinal);
            public readonly List<int> Stack = new();
            public string CustomLayer = "";   // v2 Custom mode current layer (overrides stack when non-empty)
            // Bumped (under SyncRoot) on every Stack/CustomLayer mutation.
            // GetEngagedLayerMask's memo keys on it so the ~110 per-target
            // row lookups per KBM device pass skip the lock while the
            // engaged state is unchanged, with EXACT invalidation (no
            // one-tick staleness on activator edges).
            public int Version;

            /// <summary>Sync lock guarding <see cref="Stack"/> and
            /// <see cref="CustomLayer"/> against cross-thread reads (UI
            /// thread <see cref="GetEngagedLayerMask"/> + Clear) versus
            /// polling-thread writes (<see cref="UpdateActivatorState"/>
            /// → <see cref="UpdateStack"/>). Per-instance so different
            /// slots don't contend.</summary>
            public readonly object SyncRoot = new();

            public void EnsureSize(int count)
            {
                if (WasDown.Length >= count) return;
                int newSize = count;
                WasDown = ResizeBool(WasDown, newSize);
                ToggleOn = ResizeBool(ToggleOn, newSize);
                EngageStartTicks = ResizeLong(EngageStartTicks, newSize);
                CycleIndex = ResizeInt(CycleIndex, newSize);
                CyclePrevWasDown = ResizeBool(CyclePrevWasDown, newSize);
                CycleLayersSplit = ResizeStringArrays(CycleLayersSplit, newSize);
                CycleLayersSource = ResizeStringArr(CycleLayersSource, newSize);
                StickyEngaged = ResizeBool(StickyEngaged, newSize);
                StickyConsumerActive = ResizeBool(StickyConsumerActive, newSize);
                StickyBaselines = ResizeStickyBaselines(StickyBaselines, newSize);
                LongPressFired = ResizeBool(LongPressFired, newSize);
                AutoCancelLastActivityTicks = ResizeLong(AutoCancelLastActivityTicks, newSize);
                HoldLingerUntilTicks = ResizeLong(HoldLingerUntilTicks, newSize);
                DoublePressRawWasDown = ResizeBool(DoublePressRawWasDown, newSize);
                DoublePressAnchorTicks = ResizeLong(DoublePressAnchorTicks, newSize);
                DoublePressActive = ResizeBool(DoublePressActive, newSize);
                HostGateOpen = ResizeBool(HostGateOpen, newSize);
                HostGateRawWasDown = ResizeBool(HostGateRawWasDown, newSize);
                HostGatePrevOpen = ResizeBool(HostGatePrevOpen, newSize);
                HostGatePrevRawWasDown = ResizeBool(HostGatePrevRawWasDown, newSize);
            }

            public void Clear()
            {
                System.Array.Clear(WasDown, 0, WasDown.Length);
                System.Array.Clear(ToggleOn, 0, ToggleOn.Length);
                System.Array.Clear(EngageStartTicks, 0, EngageStartTicks.Length);
                System.Array.Clear(CyclePrevWasDown, 0, CyclePrevWasDown.Length);
                System.Array.Clear(CycleLayersSplit, 0, CycleLayersSplit.Length);
                System.Array.Clear(CycleLayersSource, 0, CycleLayersSource.Length);
                System.Array.Clear(StickyEngaged, 0, StickyEngaged.Length);
                System.Array.Clear(StickyConsumerActive, 0, StickyConsumerActive.Length);
                System.Array.Clear(StickyBaselines, 0, StickyBaselines.Length);
                System.Array.Clear(LongPressFired, 0, LongPressFired.Length);
                System.Array.Clear(AutoCancelLastActivityTicks, 0, AutoCancelLastActivityTicks.Length);
                System.Array.Clear(HoldLingerUntilTicks, 0, HoldLingerUntilTicks.Length);
                System.Array.Clear(DoublePressRawWasDown, 0, DoublePressRawWasDown.Length);
                System.Array.Clear(DoublePressAnchorTicks, 0, DoublePressAnchorTicks.Length);
                System.Array.Clear(DoublePressActive, 0, DoublePressActive.Length);
                System.Array.Clear(HostGateOpen, 0, HostGateOpen.Length);
                System.Array.Clear(HostGateRawWasDown, 0, HostGateRawWasDown.Length);
                System.Array.Clear(HostGatePrevOpen, 0, HostGatePrevOpen.Length);
                System.Array.Clear(HostGatePrevRawWasDown, 0, HostGatePrevRawWasDown.Length);
                LayerOutputTicks.Clear();
                lock (SyncRoot)
                {
                    Stack.Clear();
                    CustomLayer = "";
                    // CycleIndex is read/written under SyncRoot in the Cycle
                    // case (alongside CustomLayer), so clear it under the lock.
                    System.Array.Clear(CycleIndex, 0, CycleIndex.Length);
                    Version++;
                }
            }

            private static StickyEngagementSnapshot[] ResizeStickyBaselines(StickyEngagementSnapshot[] arr, int n)
            { var r = new StickyEngagementSnapshot[n]; System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }

            private static string[][] ResizeStringArrays(string[][] arr, int n)
            { var r = new string[n][]; System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }
            private static string[] ResizeStringArr(string[] arr, int n)
            { var r = new string[n]; System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }

            private static bool[] ResizeBool(bool[] arr, int n)
            { var r = new bool[n]; System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }
            private static int[]  ResizeInt(int[] arr, int n)
            { var r = new int[n];  System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }
            private static long[] ResizeLong(long[] arr, int n)
            { var r = new long[n]; System.Array.Copy(arr, r, System.Math.Min(arr.Length, n)); return r; }
        }

        private static readonly ShiftRuntime[] _shiftRuntime = new ShiftRuntime[MaxPads];

        /// <summary>Called on the polling thread when a slot's shift layer
        /// state changed since the last look (#557), so a keyboard whose
        /// key colors differ by layer is repainted at once rather than on
        /// the next animation tick, which a still color never asks for.
        /// Must not block.</summary>
        internal static Action<int> EngagedLayerChanged;
        private static readonly int[] _layerVersionSeen = new int[MaxPads];

        /// <summary>Raises <see cref="EngagedLayerChanged"/> once for each
        /// change of the slot's shift runtime. Several devices on one slot
        /// each resolve the layer, and the first to see a new version is
        /// the one that tells.</summary>
        private static void NoteLayerVersion(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _shiftRuntime.Length) return;
            var rt = _shiftRuntime[slotIndex];
            if (rt == null) return;
            int version = System.Threading.Volatile.Read(ref rt.Version);
            if (System.Threading.Interlocked.Exchange(ref _layerVersionSeen[slotIndex], version) == version) return;
            try { EngagedLayerChanged?.Invoke(slotIndex); } catch { }
        }

        // v2 Postpone-the-mapping suppression set. For each slot, a
        // HashSet of "deviceGuid|descriptor" keys identifying source
        // bindings that should be treated as zero/false during this
        // frame's row eval because their owning activator is currently
        // exerting itself and PostponeMapping=false on that activator.
        // Recomputed at the bottom of each ResolveActiveLayerMask call.
        // Read by IsSourceSuppressedPostpone from the row evaluator
        // loops in Step 3.
        private static readonly System.Collections.Generic.HashSet<(string Guid, string Desc)>[]
            _suppressedSourcesBySlot = new System.Collections.Generic.HashSet<(string Guid, string Desc)>[MaxPads];

        /// <summary>Returns true when the (slot, deviceGuid, descriptor)
        /// tuple matches a currently-engaging activator that has
        /// PostponeMapping=false. Row evaluators short-circuit such
        /// sources so the activator press doesn't ALSO fire that
        /// source's normal mapping — reWASD parity for the
        /// "Postpone the mapping" option (here surfaced as
        /// "Also fire activator's own mapping").</summary>
        // Poll-thread scratch. The published sets above are treated as
        // IMMUTABLE once assigned, because the Triggers group preview reads
        // them from the UI thread (EvaluatePerDeviceTriggerPreview). A
        // HashSet.Contains racing a Clear plus re-Add can return a wrong
        // answer, throw, or spin on a resize, and the preview's catch would
        // turn the first two into a silently blank readout. So each rebuild
        // fills the scratch and publishes only when the CONTENT changed,
        // which is a press or release edge, never every tick. That keeps the
        // poll path allocation-free on the common unchanged tick.
        private static System.Collections.Generic.HashSet<(string Guid, string Desc)>[] _suppressedScratchBySlot
            = new System.Collections.Generic.HashSet<(string Guid, string Desc)>[MaxPads];
        private static System.Collections.Generic.HashSet<(string Guid, string Desc)>[] _consumedScratchBySlot
            = new System.Collections.Generic.HashSet<(string Guid, string Desc)>[MaxPads];

        /// <summary>Publishes <paramref name="scratch"/> into
        /// <paramref name="published"/> at <paramref name="slot"/> only when
        /// its contents differ, as a fresh set nothing will mutate again.</summary>
        private static void PublishKeySetIfChanged(
            System.Collections.Generic.HashSet<(string Guid, string Desc)>[] published,
            System.Collections.Generic.HashSet<(string Guid, string Desc)> scratch, int slot)
        {
            var current = published[slot];
            if (scratch == null || scratch.Count == 0)
            {
                if (current != null && current.Count != 0) published[slot] = null;
                return;
            }
            if (current != null && current.Count == scratch.Count && current.SetEquals(scratch)) return;
            published[slot] = new System.Collections.Generic.HashSet<(string Guid, string Desc)>(scratch, PostponeKeyComparer.Instance);
        }

        internal static bool IsSourceSuppressedPostpone(int slotIndex, string deviceGuid, string descriptor)
        {
            if (slotIndex < 0 || slotIndex >= _suppressedSourcesBySlot.Length) return false;
            var held = _suppressedSourcesBySlot[slotIndex];
            // Consume-armed macro triggers (2026-07-25) ride the same
            // seam: a raw-button / descriptor trigger source that a
            // consume-on macro is currently eating reads as released in
            // every row evaluator, exactly like a postponed activator.
            var consumed = _consumedTriggerSourcesBySlot[slotIndex];
            bool layer = held != null && held.Count != 0, macro = consumed != null && consumed.Count != 0;
            if (!layer && !macro) return false;
            // Tuple keys: no per-call string concat on the poll path (this
            // runs per source per row per tick while an activator is held).
            // The member strings already exist. A controller's keys are by
            // its own numbers.
            string guid = deviceGuid ?? "";
            string own = InputReadOn(guid, descriptor);
            return (layer && HoldsBack(held, guid, own, descriptor)) || (macro && HoldsBack(consumed, guid, own, descriptor));
        }

        /// <summary>Whether the keys in <paramref name="set"/> hold back a
        /// source that reads <paramref name="descriptor"/>, which is
        /// <paramref name="own"/> on the device of <paramref name="guid"/>.
        ///
        /// <para>A row pinned to a device goes by that device's key, or by
        /// the one with the empty guid, which is an activator's that names a
        /// number and no device. The twins that reach an "(Any device)" row
        /// have guids of their own, so an activator pinned to pad A leaves pad
        /// B's button of the same number alone.</para>
        ///
        /// <para>An "(Any device)" row goes by a name or by a number, and the
        /// two are one input on a gamepad alone (<see cref="AddRowTwins"/>).
        /// The left mouse button and a gamepad's A are both Button
        /// 0.</para></summary>
        private static bool HoldsBack(System.Collections.Generic.HashSet<(string Guid, string Desc)> set,
            string guid, string own, string descriptor)
        {
            if (guid.Length != 0) return set.Contains((guid, own)) || set.Contains(("", own));
            if (set.Contains((AnyRowTwinGuid, own))) return true;
            return SourceCoercion.IsGamepadAliasDescriptor(BoundedReads.InnerOf(descriptor))
                ? set.Contains((NamedRowTwinGuid, own))
                : set.Contains((NumberedRowTwinGuid, own)) || set.Contains(("", own));
        }

        /// <summary>The hold-back test of one source on a lane:
        /// <see cref="IsSourceSuppressedPostpone(int, string, string)"/> on its
        /// Descriptor where its kind reads the Descriptor on that lane
        /// (<see cref="KindReadsDescriptor"/>, with <paramref name="stickRead"/>
        /// marking the stick lane), and false where it does not. An Incremental
        /// or Ramp source reads its Up and Down keys, and a motion kind on a
        /// stick reads gravity or the shake envelope, so the Descriptor either
        /// kept from an earlier kind is no input. Weighed, it dropped the
        /// source from its row while an activator held that old input or a
        /// consuming macro ate it. A key is held back where it is read
        /// (<see cref="KeyHeldBack"/>).
        ///
        /// <para>A steering kind reads two inputs as one stick on the stick
        /// lane (<see cref="ReadsStickPair"/>), its Descriptor and its
        /// ParamYDescriptor, and either one held back holds the source back
        /// there. The Descriptor alone was weighed, so an activator on the
        /// stick's second axis let the source steer on. On every other lane
        /// the kind reads its Descriptor alone.</para></summary>
        internal static bool IsSourceSuppressedPostpone(int slotIndex, MappingSource src, bool stickRead)
        {
            if (src == null || !KindReadsDescriptor(src.Kind, stickRead)) return false;
            if (IsSourceSuppressedPostpone(slotIndex, src.DeviceGuid, src.Descriptor)) return true;
            return stickRead && ReadsStickPair(src.Kind) && !string.IsNullOrEmpty(src.ParamYDescriptor)
                && IsSourceSuppressedPostpone(slotIndex, src.DeviceGuid, src.ParamYDescriptor);
        }

        /// <summary>Folds a "Gamepad ..." alias to the canonical per-device
        /// descriptor (the public shape of Engine's internal
        /// CanonicalDescriptor) so the suppression key and its lookup agree
        /// when the activator and a source row spell the same control
        /// differently ("Gamepad ButtonBack" vs "Button 6"). Non-alias
        /// descriptors pass through unchanged, with no allocation, because
        /// this runs per row per frame on the poll thread.</summary>
        private sealed class PostponeKeyComparer
            : System.Collections.Generic.IEqualityComparer<(string Guid, string Desc)>
        {
            public static readonly PostponeKeyComparer Instance = new();
            public bool Equals((string Guid, string Desc) x, (string Guid, string Desc) y) =>
                string.Equals(x.Guid, y.Guid, System.StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Desc, y.Desc, System.StringComparison.OrdinalIgnoreCase);
            public int GetHashCode((string Guid, string Desc) k) =>
                System.StringComparer.OrdinalIgnoreCase.GetHashCode(k.Guid ?? "")
                ^ (System.StringComparer.OrdinalIgnoreCase.GetHashCode(k.Desc ?? "") * 397);
        }

        private static string CanonicalPostponeDescriptor(string descriptor)
        {
            // A zone, a stick sector or a two-stage pull (#561) reads one
            // input, and an activator, a consumed trigger and a row reading
            // that input all key by it, so a row's bounded read is held back
            // with the input it reads.
            descriptor = BoundedReads.InnerOf(descriptor);
            if (SourceCoercion.IsGamepadAliasDescriptor(descriptor))
            {
                string resolved = SourceCoercion.ResolveGamepadAlias(descriptor);
                if (!string.IsNullOrEmpty(resolved)) return resolved;
            }
            return descriptor ?? "";
        }

        /// <summary>Sentinel guid for the twin an activator authors so it can
        /// also reach an "(Any device)" ROW. It must not be the empty string:
        /// the empty string is a real authored value meaning "this activator
        /// pins no device", and the lookup's fallback for THAT case matches
        /// any row on any device. Sharing one key for both made a pinned
        /// activator on pad A suppress pad B's identically-spelled button on
        /// the same slot, which is neither direction this method documents.
        /// Parentheses keep it outside the guid namespace, which is hex and
        /// dashes only.</summary>
        internal const string AnyRowTwinGuid = "(any-row-twin)";

        /// <summary>The twin of an input on a device outside the gamepad
        /// layout, such as a mouse button, or on a controller that numbers its
        /// inputs its own way: it reaches the "(Any device)" rows that name
        /// the input by number and none that names a gamepad
        /// control.</summary>
        internal const string NumberedRowTwinGuid = "(numbered-row-twin)";

        /// <summary>The twin of an input on a controller that numbers its
        /// inputs its own way, by the gamepad control it is: it reaches the
        /// "(Any device)" rows that name the control and none that names a
        /// number.</summary>
        internal const string NamedRowTwinGuid = "(named-row-twin)";

        /// <summary>The key of an "(Any device)" activator that names a
        /// gamepad control. No row is looked up by it.
        /// <see cref="AddAnyDeviceTwins"/> makes the keys of the slot's
        /// controllers from it, each by the number it has the control
        /// at.</summary>
        internal const string GamepadNameGuid = "(gamepad-name)";

        /// <summary>Adds an activator's suppression key. One that pins a
        /// device adds the key of its input there, by the device's own number,
        /// and the twins for the "(Any device)" rows that read that device
        /// (<see cref="AddRowTwins"/>). One that pins none adds the empty key,
        /// which the lookup also tries for a row pinned to a device, or for a
        /// gamepad name <see cref="GamepadNameGuid"/>. Its twins depend on the
        /// slot's controllers (<see cref="AddAnyDeviceTwins"/>).</summary>
        internal static void AddPostponeKey(
            System.Collections.Generic.HashSet<(string Guid, string Desc)> set,
            string deviceGuid, string descriptor)
        {
            // The letters before an axis' name say which half of it the
            // activator reads, and the rows on that axis key by its name.
            string input = SplitHalf(descriptor).Input;
            if (!string.IsNullOrEmpty(deviceGuid))
            {
                string own = InputReadOn(deviceGuid, input);
                set.Add((deviceGuid, own));
                AddRowTwins(set, LookupUserDevice(deviceGuid), own);
            }
            else
            {
                bool named = SourceCoercion.IsGamepadAliasDescriptor(BoundedReads.InnerOf(input));
                set.Add((named ? GamepadNameGuid : "", CanonicalPostponeDescriptor(input)));
            }
        }

        /// <summary>Adds the keys for the "(Any device)" rows that read
        /// <paramref name="own"/>, an input of <paramref name="ud"/> by the
        /// device's own number.
        ///
        /// <para>On a gamepad a name and a number are one input, so one key
        /// reaches the rows of both. A device outside the gamepad layout feeds
        /// the rows that name a number: X1 of a mouse as the layer button
        /// holds back Button 3 and not Y. A controller that numbers its inputs
        /// its own way (<see cref="PlacementOf"/>) feeds both, by the number
        /// and by the control it has there: when its A is Button 7, Button 7
        /// and A are held back, and Start, which is Button 7 on a gamepad, is
        /// not. A device of the kinds
        /// InputDeviceType.AnswersAnyDeviceSources leaves out feeds none, a
        /// phone's menus apart (<see cref="PhoneStandsIn"/>).</para></summary>
        private static void AddRowTwins(System.Collections.Generic.HashSet<(string Guid, string Desc)> set,
            UserDevice ud, string own)
        {
            if (ud == null || IsAnyGamepad(ud))
            {
                set.Add((AnyRowTwinGuid, own));
                return;
            }
            if (!InputDeviceType.AnswersAnyDeviceSources(ud.CapType) && ud.CapType != InputDeviceType.WebMenus) return;
            set.Add((NumberedRowTwinGuid, own));
            if (!SpeaksGamepadLayout(ud) || PlacementOf(ud) is not { } placement) return;
            // A stick's ring has its name alone.
            if (SourceCoercion.IsGamepadAliasDescriptor(own)) set.Add((NamedRowTwinGuid, own));
            foreach (var (_, position) in SourceCoercion.GamepadAliasTable)
                if (string.Equals(SourceCoercion.InputAt(placement, position), own, System.StringComparison.OrdinalIgnoreCase))
                    set.Add((NamedRowTwinGuid, position));
        }

        // A buffer for the keys that AddAnyDeviceTwins makes others from.
        [System.ThreadStatic] private static List<(string Guid, string Desc)> _anyDeviceKeysBuf;

        /// <summary>The keys of the activators that name no device.</summary>
        private static List<(string Guid, string Desc)> AnyDeviceKeys(
            System.Collections.Generic.HashSet<(string Guid, string Desc)> set)
        {
            var keys = _anyDeviceKeysBuf ??= new List<(string Guid, string Desc)>(4);
            keys.Clear();
            foreach (var key in set)
                if (key.Guid.Length == 0 || key.Guid == GamepadNameGuid) keys.Add(key);
            return keys;
        }

        /// <summary>Adds what the "(Any device)" activators behind
        /// <paramref name="keys"/> hold back on the slot's controllers,
        /// <paramref name="states"/> and <paramref name="owners"/>. A name is
        /// held back on each of them, by the number the control has there. The
        /// "(Any device)" rows are held back as by an activator pinned to the
        /// controller that is pressed (<see cref="AddRowTwins"/>), because a
        /// number is one control on a gamepad and another on a controller that
        /// numbers its inputs its own way. With none pressed far enough to
        /// tell, every one counts.</summary>
        private static void AddAnyDeviceTwins(System.Collections.Generic.HashSet<(string Guid, string Desc)> set,
            List<(string Guid, string Desc)> keys, List<CustomInputState> states, List<string> owners)
        {
            foreach (var (guid, input) in keys)
            {
                bool named = guid.Length != 0, pressed = false;
                for (int d = 0; d < states.Count && !pressed; d++)
                {
                    var ud = LookupUserDevice(owners[d]);
                    pressed = NumberOn(ud, named, input) is { } own && AwayFromRest(ud, states[d], own);
                }
                for (int d = 0; d < states.Count; d++)
                {
                    var ud = LookupUserDevice(owners[d]);
                    if (NumberOn(ud, named, input) is not { } own) continue;
                    if (named && !string.IsNullOrEmpty(owners[d])) set.Add((owners[d], own));
                    if (!pressed || AwayFromRest(ud, states[d], own)) AddRowTwins(set, ud, own);
                }
            }
        }

        /// <summary>The input of an "(Any device)" activator by the number it
        /// has on <paramref name="ud"/>: a number is the same everywhere, and
        /// a gamepad control is null on a device without one.</summary>
        private static string NumberOn(UserDevice ud, bool named, string input)
        {
            if (!named || ud == null) return input;
            if (!SpeaksGamepadLayout(ud)) return null;
            return PlacementOf(ud) is { } placement ? SourceCoercion.InputAt(placement, input) : input;
        }

        /// <summary>Whether a device's input is away from its rest, by the
        /// device's own number. One that is no button and no single axis
        /// counts as away.</summary>
        private static bool AwayFromRest(UserDevice ud, CustomInputState state, string own)
        {
            int button = OwnNumber(own, "Button ");
            if (button >= 0) return state.Buttons is { } buttons && button < buttons.Length && buttons[button];
            if (SourceCoercion.NumberedAxesRead(own, out int axis, out _) != 1) return true;
            int slider = axis - CustomInputState.MaxAxis;
            int[] values = slider < 0 ? state.Axis : state.Sliders;
            int index = slider < 0 ? axis : slider;
            return values != null && index < values.Length
                && AwayFromRest(values[index], AxisRestsAtZero(own, ud) ? 0 : 32768);
        }

        // ── Consume for raw-button / descriptor macro triggers ──
        //
        // "Consume Trigger Buttons" historically worked only for
        // virtual-button (Xbox bitmask) triggers: Step 4b strips those
        // from the combined Gamepad after the macro fires. Raw
        // device-button and descriptor triggers had nothing to strip
        // there (the press lives on the DEVICE; its effect on the output
        // goes through the mapping rows), so the checkbox was silently
        // inert for them from the day raw triggers shipped (ad77addb,
        // owner report 2026-07-25). The fix suppresses at the SOURCE
        // READ: while a consume-on macro's raw/descriptor trigger is
        // physically active (and its layer gate open), the matching
        // mapping sources on the macro's slot read as released. Step 3
        // runs before Step 4b in the same tick, so the first pressed
        // tick is already suppressed at any poll rate, and layers,
        // combine modes, and curves all see an ordinary released
        // control. The macro's own trigger read is unaffected:
        // CheckRawButtonTrigger / CheckDescriptorTrigger read the
        // device's raw InputState, not the mapping rows. The rows held
        // back are those that read the same press (AddConsumedInput): the
        // device's own, those of the merged row of its kind, and the
        // "(Any device)" rows that read the device. A row pinned to
        // another device goes on. The cost on a multi-device slot: the
        // same control's any-device row pauses for the OTHER pads while
        // the trigger is held. Consume-means-consume beats leaking the
        // mapped output. Axis-threshold, POV, and gesture triggers stay
        // unconsumed
        // (the option is named for buttons; the virtual path never
        // consumed axes either).
        private static readonly System.Collections.Generic.HashSet<(string Guid, string Desc)>[]
            _consumedTriggerSourcesBySlot =
                new System.Collections.Generic.HashSet<(string Guid, string Desc)>[MaxPads];

        // "Button N" descriptor strings, lazily interned so the per-tick
        // rebuild allocates nothing after first use. Poll thread only.
        private static string[] _consumeButtonDescCache = new string[64];

        private static string ConsumeButtonDesc(int n)
        {
            var arr = _consumeButtonDescCache;
            if (n >= arr.Length)
            {
                var na = new string[System.Math.Max(n + 1, arr.Length * 2)];
                System.Array.Copy(arr, na, arr.Length);
                _consumeButtonDescCache = na;
                arr = na;
            }
            return arr[n] ??= "Button " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Rebuilds the per-slot consumed-trigger-source keys for
        /// this tick. Runs at the top of Step 3, before any row
        /// evaluation, on the poll thread. Internal for the
        /// PadForge.Tests consume pins.</summary>
        internal void RebuildConsumedTriggerSources()
        {
            // Fresh slot-device resolution for THIS pass (audit 2026-07-25,
            // C21): the memo behind EnsureSlotTriggerDevices is reset only
            // at the Step 4b evaluators' entries, so without this reset the
            // rebuild could be served the PREVIOUS tick's scratch, whose
            // devices may have gone offline (or been replaced) in Step 1
            // since. Matches the two evaluator entries.
            _slotTriggerDeviceSlot = -1;

            for (int slot = 0; slot < MaxPads; slot++)
            {
                var macros = MacroSnapshots[slot];
                var consumedScratch = _consumedScratchBySlot[slot];
                if (consumedScratch == null)
                    _consumedScratchBySlot[slot] = consumedScratch =
                        new System.Collections.Generic.HashSet<(string Guid, string Desc)>(PostponeKeyComparer.Instance);
                consumedScratch.Clear();
                if (macros == null || macros.Length == 0)
                {
                    PublishKeySetIfChanged(_consumedTriggerSourcesBySlot, consumedScratch, slot);
                    continue;
                }
                for (int m = 0; m < macros.Length; m++)
                {
                    var macro = macros[m];
                    if (macro == null || !macro.IsEnabled || !macro.ConsumeTriggerButtons) continue;
                    if (!macro.UsesRawTrigger && !macro.UsesDescriptorTrigger) continue;
                    // Modes that never READ the entry list never consume it
                    // (audit 2026-07-25, C30): Always and CustomExpression
                    // evaluate their own condition and ignore TriggerInputs
                    // entirely, so a macro switched into them was consuming
                    // stale entries forever. One read, since the mode can
                    // change between two.
                    if (macro.TriggerMode is PadForge.ViewModels.MacroTriggerMode.Always
                        or PadForge.ViewModels.MacroTriggerMode.CustomExpression) continue;
                    // ACCEPTED SKEW (audit 2026-07-25, C22): this gate
                    // reads the PREVIOUS tick's engaged layer mask, because
                    // the rebuild runs before any ResolveActiveLayerMask
                    // call this tick. On a layer-engage edge the mapped
                    // output leaks for exactly one tick (~1 ms at the
                    // default rate); the raw-button edge, the load-bearing
                    // one, stays same-tick. Restructuring layer resolution
                    // out of row eval is not worth that millisecond.
                    if (!MacroLayerGateOpen(macro)) continue;

                    // Consume only when the macro's FULL trigger condition
                    // reads active (audit 2026-07-25, C30): the evaluator
                    // ANDs every button, POV, gesture, and descriptor term,
                    // so arming per-entry ate a chord member's mapping while
                    // the macro never fired. Axis-conditioned triggers
                    // (legacy slot-axis targets or per-device axis entries)
                    // stay unconsumed entirely: their gp-based legacy read
                    // does not exist yet at Step 3, and axis thresholds are
                    // already documented as non-consuming. An axis GATES the
                    // chord's other members too, since the macro cannot fire
                    // without it.
                    if (macro.UsesAxisTrigger) continue;
                    if (macro.UsesRawTrigger && !CheckRawButtonTrigger(macro)) continue;
                    if (macro.UsesPovTrigger && !CheckRawPovTrigger(macro)) continue;
                    if (macro.UsesGestureTrigger && !CheckGestureTrigger(macro)) continue;
                    if (macro.UsesDescriptorTrigger && !CheckDescriptorTrigger(macro)) continue;

                    var entries = macro.GetTriggerInputEntries();
                    if (entries.Count > 0)
                    {
                        for (int i = 0; i < entries.Count; i++)
                        {
                            var e = entries[i];
                            if (e.RawButton >= 0)
                                AddConsumedRawButton(slot, e.DeviceGuid, e.RawButton);
                            else if (e.DescriptorSource != null)
                                AddConsumedDescriptor(slot, e.DeviceGuid, e.DescriptorSource);
                        }
                    }
                    else if (macro.UsesRawTrigger && macro.TriggerDeviceGuid != System.Guid.Empty)
                    {
                        // Legacy single-device raw-button macros
                        // (pre-multi-device saves).
                        var raws = macro.TriggerRawButtons;
                        if (raws == null) continue;
                        for (int i = 0; i < raws.Length; i++)
                            if (raws[i] >= 0)
                                AddConsumedRawButton(slot, macro.TriggerDeviceGuid, raws[i]);
                    }
                }
                PublishKeySetIfChanged(_consumedTriggerSourcesBySlot, consumedScratch, slot);
            }
        }

        private void AddConsumedRawButton(int slot, System.Guid deviceGuid, int rawButton)
        {
            // Bound the intern cache's index (audit 2026-07-25, C28): the
            // raw button number arrives straight from persisted macro data,
            // and an out-of-range value would otherwise size the cache
            // array to it. 255 matches the engine's raw-button ceiling.
            if (rawButton > 255) return;
            if (deviceGuid == System.Guid.Empty)
            {
                // Device-free entry: any online slot device holding the button,
                // read as the trigger reads it (AnySlotDeviceButtonDown).
                int n = EnsureSlotTriggerDevices(slot);
                for (int d = 0; d < n; d++)
                {
                    var ud = _slotTriggerDeviceScratch[d];
                    if (TriggerButtonOn(ud, rawButton, out int own)) AddConsumedInput(slot, ud, ConsumeButtonDesc(own));
                }
                return;
            }
            var udc = FindSlotDeviceByInstanceGuid(deviceGuid, slot);
            var b = udc?.InputState?.Buttons;
            if (udc == null || !udc.IsOnline || b == null) return;
            if (rawButton < b.Length && b[rawButton]) AddConsumedInput(slot, udc, ConsumeButtonDesc(rawButton));
        }

        /// <summary>The input that a read of <paramref name="descriptor"/>
        /// takes on the controller of <paramref name="deviceGuid"/>, as the
        /// hold-back keys name it. A "Gamepad ..." name is the input the
        /// controller has there (<see cref="PlacementOf"/>), as in the
        /// trigger's own read.</summary>
        private static string InputReadOn(string deviceGuid, string descriptor)
        {
            using var placement = SourceCoercion.ReadingDevice(deviceGuid);
            return CanonicalPostponeDescriptor(descriptor);
        }

        private void AddConsumedDescriptor(int slot, System.Guid deviceGuid, PadForge.Engine.Data.MappingSource src)
        {
            // A zone, sector or stage trigger (#561) consumes the input it
            // reads: CanonicalPostponeDescriptor keys it by that input.
            string desc = CanonicalPostponeDescriptor(src.Descriptor);
            if (string.IsNullOrEmpty(desc)) return;
            if (deviceGuid == System.Guid.Empty)
            {
                int n = EnsureSlotTriggerDevices(slot);
                for (int d = 0; d < n; d++)
                {
                    var ud = _slotTriggerDeviceScratch[d];
                    if (ud?.InputState == null) continue;
                    // The trigger check's own gate: a device without an axis
                    // the trigger reads never fired it, so it consumes nothing.
                    if (!HasAxesFor(ud, src, ud.InputState)) continue;
                    if (!SourceCoercion.EvaluateForButtonTarget(
                            ud.InputState, src, DescriptorTriggerThresholdPercent,
                            slot, ud.InstanceGuidString))
                        continue;
                    AddConsumedInput(slot, ud, InputReadOn(ud.InstanceGuidString, src.Descriptor));
                }
                // (#471) A Web Menus phone alone on the slot reads a menu cell
                // trigger under its own identity, as the trigger check does.
                if (n == 0 && SourceCoercion.IsMenuItemDescriptor(src.Descriptor))
                {
                    for (int d = 0; d < _slotTriggerPhoneCount; d++)
                    {
                        var ud = _slotTriggerPhoneScratch[d];
                        if (ud?.InputState == null) continue;
                        if (!HasAxesFor(ud, src, ud.InputState)) continue;
                        if (!SourceCoercion.EvaluateForButtonTarget(
                                ud.InputState, src, DescriptorTriggerThresholdPercent,
                                slot, ud.InstanceGuidString))
                            continue;
                        AddConsumedInput(slot, ud, desc);
                    }
                }
                return;
            }
            var udc = FindSlotDeviceByInstanceGuid(deviceGuid, slot);
            if (udc == null || !udc.IsOnline || udc.InputState == null) return;
            if (SourceCoercion.EvaluateForButtonTarget(
                    udc.InputState, src, DescriptorTriggerThresholdPercent,
                    slot, udc.InstanceGuidString))
                AddConsumedInput(slot, udc, InputReadOn(udc.InstanceGuidString, src.Descriptor));
        }

        /// <summary>Holds back every row of the slot that reads one consumed
        /// input, <paramref name="own"/> by the device's own number: the
        /// device's own rows, those of the merged row of its kind and back, and
        /// the "(Any device)" rows that read it (<see cref="AddRowTwins"/>). The
        /// mouse's X is Axis 0 and its wheel Axis 2, so an imported profile
        /// that unmaps them leaves the controller's left stick and left
        /// trigger alone.</summary>
        private void AddConsumedInput(int slot, UserDevice ud, string own)
        {
            AddConsumedKey(slot, ud.InstanceGuidString, own);
            AddRowTwins(_consumedScratchBySlot[slot], ud, own);

            if (!ud.IsKeyboard && !ud.IsMouse && !ud.IsTouchpad && ud.CapType != InputDeviceType.ConsumerControl) return;
            bool merged = IsMergedRow(ud);
            EnsureSlotTriggerDevices(slot);
            for (int i = 0; i < _slotTriggerGuidCount; i++)
            {
                var other = FindFirstDeviceByInstanceGuid(_slotTriggerGuidScratch[i]);
                if (other != null && other != ud && other.CapType == ud.CapType && (merged || IsMergedRow(other)))
                    AddConsumedKey(slot, other.InstanceGuidString, own);
            }
        }

        private static void AddConsumedKey(int slot, string deviceGuid, string desc)
        {
            (_consumedScratchBySlot[slot]
                ??= new System.Collections.Generic.HashSet<(string Guid, string Desc)>(PostponeKeyComparer.Instance))
                .Add((deviceGuid ?? "", desc));
        }

        /// <summary>Clears every slot's shift runtime state. Called from
        /// InputService.ApplyProfile and from CompactSlotsForGaps so a
        /// profile / topology transition starts every activator un-engaged.</summary>
        public static void ClearAllShiftRuntime()
        {
            for (int i = 0; i < _shiftRuntime.Length; i++)
            {
                _shiftRuntime[i]?.Clear();
                // The postpone suppression set is activator-derived state
                // (audit 2026-07-25, C35): a profile/topology transition
                // that un-engages every activator must drop its keys too,
                // or a held activator's suppression outlives the activator.
                _suppressedSourcesBySlot[i] = null;
                _suppressedScratchBySlot[i]?.Clear();
            }
            // A commit recorded against a layer (DC20) belongs to the
            // engagement this transition just cleared.
            ClearLayerExitCommits();
        }

        /// <summary>Macro-driven layer switch (#377): engages
        /// <paramref name="mask"/> on the slot with the Latch ("Custom")
        /// activator's own discipline, writing the shift runtime's
        /// CustomLayer override under the runtime lock with a version bump.
        /// "Base" (or empty) returns to the base layer and clears the
        /// activator stack AND the per-activator engagement state that
        /// feeds it (ToggleOn, the Sticky trio, the Hold linger, the
        /// auto-cancel epoch), the subset of <see cref="ShiftRuntime.Clear"/>
        /// that is engagement rather than edge tracking. Clearing the
        /// stack alone held Base for one tick: the Toggle case runs
        /// UpdateStack from ToggleOn every tick and pushed the engaged
        /// activator straight back, and a Sticky left StickyEngaged
        /// orphaned. WasDown stays, so a Hold activator still physically
        /// held re-engages on the next tick, which is what Hold means. A
        /// mask the slot's set does not declare is a NO-OP: the guard
        /// lives inside the operation, so a stale action left behind by a
        /// layer rename or delete goes inert instead of engaging a
        /// rowless layer.</summary>
        public static void ApplyMacroLayerSwitch(int slotIndex, string mask)
        {
            if (slotIndex < 0 || slotIndex >= _shiftRuntime.Length) return;
            // Create-on-demand like ResolveActiveLayerMask: a macro can fire
            // before the resolver's first pass over a slot has built its
            // runtime (and the tests drive the helper directly).
            var rt = _shiftRuntime[slotIndex] ??= new ShiftRuntime();

            bool toBase = string.IsNullOrEmpty(mask)
                || string.Equals(mask, "Base", System.StringComparison.Ordinal);
            if (!toBase)
            {
                var set = slotIndex < (SettingsManager.SlotMappingSets?.Length ?? 0)
                    ? SettingsManager.SlotMappingSets[slotIndex]
                    : null;
                bool declared = false;
                var acts = set?.ShiftActivators;
                if (acts != null)
                {
                    foreach (var a in acts)
                    {
                        if (a != null && string.Equals(a.LayerMask, mask, System.StringComparison.Ordinal))
                        {
                            declared = true;
                            break;
                        }
                    }
                }
                if (!declared) return;
            }

            lock (rt.SyncRoot)
            {
                if (toBase)
                {
                    rt.CustomLayer = "";
                    rt.Stack.Clear();
                    // Engagement state only, never the edge trackers
                    // (WasDown, the double-press and host-gate arrays):
                    // those decide what the NEXT physical edge means, and
                    // a held Hold must read as still held.
                    //
                    // CycleIndex is engagement state, which ShiftRuntime.Clear
                    // says in its own comment and clears under this same lock.
                    // Leaving it behind left a Cycle activator's cursor on the
                    // layer just released, so the next Next press stepped from
                    // there instead of from Base and skipped the layers between.
                    System.Array.Clear(rt.CycleIndex, 0, rt.CycleIndex.Length);
                    System.Array.Clear(rt.ToggleOn, 0, rt.ToggleOn.Length);
                    System.Array.Clear(rt.StickyEngaged, 0, rt.StickyEngaged.Length);
                    System.Array.Clear(rt.StickyConsumerActive, 0, rt.StickyConsumerActive.Length);
                    System.Array.Clear(rt.StickyBaselines, 0, rt.StickyBaselines.Length);
                    System.Array.Clear(rt.HoldLingerUntilTicks, 0, rt.HoldLingerUntilTicks.Length);
                    System.Array.Clear(rt.AutoCancelLastActivityTicks, 0, rt.AutoCancelLastActivityTicks.Length);
                }
                else
                {
                    rt.CustomLayer = mask;
                }
                rt.Version++;
                PadForge.Services.UiWake.Request();
            }
        }

        /// <summary>Clears one slot's shift runtime state. Use when a single
        /// slot changes shift-activator topology (e.g. activator added/
        /// removed/edited) and we want the new shape to start clean.</summary>
        public static void ClearShiftRuntime(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _shiftRuntime.Length) return;
            _shiftRuntime[slotIndex]?.Clear();
            // Same rule as ClearAllShiftRuntime (audit 2026-07-25, C35).
            // Drop the published reference rather than clearing it: a UI
            // reader may be holding it.
            _suppressedSourcesBySlot[slotIndex] = null;
            _suppressedScratchBySlot[slotIndex]?.Clear();
        }

        /// <summary>Immutable memo of one resolved mask. The KBM/Extended
        /// path resolves the mask once per TARGET (~110 lock round-trips
        /// per device pass); the engaged state changes at human
        /// cadence. Validity = same MappingSet identity + same runtime
        /// <see cref="ShiftRuntime.Version"/>, and (for stack outcomes)
        /// the winning activator object and its LayerMask string are
        /// reference-unchanged, so an in-place activator edit in the UI
        /// invalidates without needing a Version bump.</summary>
        private sealed class EngagedMaskMemo
        {
            public MappingSet Set;
            public int Version;
            public int ActivatorIdx = -1;     // -1: CustomLayer/Base outcome
            public ShiftActivator Activator;
            public string MaskSource;         // Activator.LayerMask ref at compute
            public string Mask;
        }
        private static readonly EngagedMaskMemo[] _engagedMaskMemos = new EngagedMaskMemo[MaxPads];

        /// <summary>Inspect-only snapshot of the active engaged layer for a
        /// slot. Returns <c>"Base"</c> when nothing is engaged; otherwise
        /// the LayerMask of the activator at the top of the engagement
        /// stack (or the Custom-mode layer override when set). Used by
        /// the v3 visual overlay to display the live layer state without
        /// having to thread state across the polling-thread boundary.</summary>
        public static string GetEngagedLayerMask(int slotIndex, MappingSet mappingSet)
        {
            if (slotIndex < 0 || slotIndex >= _shiftRuntime.Length) return "Base";
            var rt = _shiftRuntime[slotIndex];
            if (rt == null) return "Base";

            // Lock-free fast path while nothing changed. Version is only
            // written under SyncRoot; a torn read is impossible for an int
            // and a stale read merely falls through to the locked path.
            var memo = System.Threading.Volatile.Read(ref _engagedMaskMemos[slotIndex]);
            if (memo != null
                && ReferenceEquals(memo.Set, mappingSet)
                && memo.Version == System.Threading.Volatile.Read(ref rt.Version))
            {
                if (memo.ActivatorIdx < 0) return memo.Mask;
                var acts = mappingSet?.ShiftActivators;
                if (acts != null && memo.ActivatorIdx < acts.Count
                    && ReferenceEquals(acts[memo.ActivatorIdx], memo.Activator)
                    && ReferenceEquals(memo.Activator?.LayerMask, memo.MaskSource))
                    return memo.Mask;
            }

            // Snapshot under the runtime's lock so the polling thread's
            // concurrent Stack / CustomLayer mutations can't trip the
            // indexer with a stale Count.
            string customLayer;
            int idx;
            int version;
            lock (rt.SyncRoot)
            {
                customLayer = rt.CustomLayer;
                idx = rt.Stack.Count > 0 ? rt.Stack[rt.Stack.Count - 1] : -1;
                version = rt.Version;
            }

            string mask;
            var fresh = new EngagedMaskMemo { Set = mappingSet, Version = version };
            if (!string.IsNullOrEmpty(customLayer))
            {
                mask = customLayer;
            }
            else
            {
                var activators = mappingSet?.ShiftActivators;
                if (activators == null || idx < 0 || idx >= activators.Count)
                {
                    mask = "Base";
                }
                else
                {
                    var act = activators[idx];
                    mask = act?.LayerMask ?? "Base";
                    fresh.ActivatorIdx = idx;
                    fresh.Activator = act;
                    fresh.MaskSource = act?.LayerMask;
                }
            }
            fresh.Mask = mask;
            System.Threading.Volatile.Write(ref _engagedMaskMemos[slotIndex], fresh);
            return mask;
        }

        /// <summary>Resolves the active shift-layer mask for a slot.
        /// Walks <see cref="MappingSet.ShiftActivators"/>, updates engaged
        /// state for activators owned by <paramref name="thisDeviceGuid"/>,
        /// and returns the last-engaged layer's <see cref="ShiftActivator.LayerMask"/>.
        /// Returns <c>"Base"</c> when nothing is engaged.</summary>
        internal static string ResolveActiveLayerMask(
            int slotIndex,
            MappingSet mappingSet,
            CustomInputState thisDeviceState,
            string thisDeviceGuid)
        {
            if (slotIndex < 0 || slotIndex >= MaxPads) return "Base";
            if (mappingSet == null || mappingSet.ShiftActivators == null
                || mappingSet.ShiftActivators.Count == 0)
            {
                // No activator machinery: the postpone suppression set must
                // empty WITH it (audit 2026-07-25, C35). The rebuild below
                // is the set's only clear path, so these early returns used
                // to preserve keys from the PREVIOUS profile's activators
                // forever, and a source held across a profile switch stayed
                // suppressed with nothing left to release it.
                _suppressedSourcesBySlot[slotIndex] = null;
                _suppressedScratchBySlot[slotIndex]?.Clear();
                return "Base";
            }
            var activators = mappingSet.ShiftActivators;

            var rt = _shiftRuntime[slotIndex] ??= new ShiftRuntime();
            rt.EnsureSize(activators.Count);

            // Filled on the first wildcard activator and reused for the rest, so
            // the settings walk happens at most once per resolve.
            List<CustomInputState> wildcardStates = null;
            List<string> wildcardOwners = null;

            for (int i = 0; i < activators.Count; i++)
            {
                var act = activators[i];
                if (act == null) continue;

                // State updates ONLY happen on the activator's owning-device
                // pass. Other devices' passes still read the resolved
                // active mask below — that's how cross-device activation
                // gates this slot's sources on every device pass.
                if (!string.Equals(act.DeviceGuid ?? "", thisDeviceGuid ?? "", System.StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(act.DeviceGuid))
                {
                    // A device that leaves mid-hold runs no pass of its own, so
                    // its Hold or Sticky layer stayed engaged for the life of the
                    // process with nothing left to release it. Settle it as
                    // released from another device's pass once its state is gone.
                    // The input is forced rather than read, because the all-rest
                    // state is bool-like only and an Axis activator would decode
                    // its zeroed axes as full deflection and engage on the very
                    // disconnect that should release it.
                    if (LookupDeviceState(act.DeviceGuid) != null) continue;
                    UpdateActivatorState(rt, i, act, activators, OfflinePinnedRestState, slotIndex,
                        inputOverrideReleased: true);
                    continue;
                }
                // (#431) An empty guid means whichever controller is on the
                // slot. A pass for a row that never answers that wildcard
                // leaves the activator state to the passes that do. With none
                // of those left on the slot that can read it, it settles
                // released, as a pinned one does once its device leaves: a
                // Hold engaged by a controller that then left stayed engaged
                // with a head tracker alone on the slot. A device that answers
                // but lacks an axis the activator reads advances it below,
                // where the pick passes it over and its own read is released.
                // A Web Menus phone alone on the slot reads a menu cell
                // activator itself (#471).
                if (string.IsNullOrEmpty(act.DeviceGuid)
                    && !AnswersAnyDevice(thisDeviceGuid) && !PhoneStandsIn(act.Descriptor, thisDeviceGuid, slotIndex))
                {
                    wildcardStates ??= GetSlotDeviceStates(slotIndex, thisDeviceState, thisDeviceGuid, out wildcardOwners);
                    if (!SlotReadsWildcardActivator(act, wildcardStates, wildcardOwners, slotIndex))
                        UpdateActivatorState(rt, i, act, activators, OfflinePinnedRestState, slotIndex,
                            inputOverrideReleased: true);
                    continue;
                }

                if (string.IsNullOrEmpty(act.DeviceGuid))
                {
                    // An "any device" activator owns ONE latch per slot but was
                    // advanced once per eligible pass against that pass's own
                    // device: the device holding the button raised the edge and
                    // the idle device cleared it in the same frame, which
                    // flipped a Toggle every frame and left a Hold to pass
                    // order. Advance it against whichever slot device is
                    // actually pressing, so every pass in the frame reads the
                    // same input and the later passes settle to no-ops.
                    wildcardStates ??= GetSlotDeviceStates(slotIndex, thisDeviceState, thisDeviceGuid, out wildcardOwners);
                    var picked = PickWildcardActivatorState(act, wildcardStates, wildcardOwners,
                        thisDeviceState, thisDeviceGuid, slotIndex, out string pickedOwner);
                    bool? previous = CyclePrevOnOwnDevice(act)
                        ? PickWildcardPrevious(act, wildcardStates, wildcardOwners, thisDeviceState, thisDeviceGuid, slotIndex)
                        : null;
                    UpdateActivatorState(rt, i, act, activators, picked, slotIndex,
                        wildcardReader: LookupUserDevice(pickedOwner), wildcardPrevious: previous);
                    continue;
                }

                UpdateActivatorState(rt, i, act, activators, thisDeviceState, slotIndex);
            }

            // v2 Postpone-the-mapping: rebuild the per-slot suppression
            // set from the just-updated activator exertion state. An
            // activator is "exerting" when its input read (after the
            // host-layer and double-press gates, not DelayMs) was true
            // this frame, captured into WasDown[i] at the tail of
            // UpdateActivatorState. PostponeMapping=true on an activator
            // opts OUT of suppression, and its own source row fires
            // alongside the layer change.
            var suppressed = _suppressedScratchBySlot[slotIndex];
            if (suppressed == null)
                _suppressedScratchBySlot[slotIndex] = suppressed =
                    new System.Collections.Generic.HashSet<(string Guid, string Desc)>(PostponeKeyComparer.Instance);
            suppressed.Clear();
            for (int i = 0; i < activators.Count; i++)
            {
                var a = activators[i];
                if (a == null) continue;
                if (a.PostponeMapping) continue;
                // Cycle suppresses each of its two buttons by its own latch
                // (Next via WasDown, Previous via CyclePrevWasDown), so a press
                // that steps the queue doesn't also fire the button's mapping.
                // Next is the activator's own input, suppressed below with the
                // legs it reads, as in every other mode. The Cycle branch once
                // suppressed the input alone, and an imported Axis Cycle let
                // its held gate and third leg fire the layer's mappings.
                if (string.Equals(a.Mode, "Cycle", System.StringComparison.Ordinal)
                    && rt.CyclePrevWasDown[i] && !string.IsNullOrEmpty(a.CyclePrevDescriptor))
                    AddPostponeKey(suppressed, CompanionDevice(a, a.CyclePrevDeviceGuid, a.CyclePrevDescriptor), a.CyclePrevDescriptor);
                if (!rt.WasDown[i]) continue;
                if (!string.IsNullOrEmpty(a.Descriptor))
                    AddPostponeKey(suppressed, a.DeviceGuid, a.Descriptor);
                if (string.Equals(a.Kind, "Chord", System.StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(a.ChordSecondDescriptor))
                {
                    AddPostponeKey(suppressed, CompanionDevice(a, a.ChordSecondDeviceGuid, a.ChordSecondDescriptor), a.ChordSecondDescriptor);
                }
                // The other legs read against the activator's own device.
                // Without them a wedge layer that is held down leaks its own
                // contact key to the foreground app. Only the Axis kind reads
                // the gate (ReadActivatorInput). One kept from an Axis
                // activator changed to another kind is no leg, and
                // suppressing it would swallow a key the layer's rows map.
                if (string.Equals(a.Kind, "Axis", System.StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(a.GateDescriptor))
                {
                    AddPostponeKey(suppressed, a.DeviceGuid, a.GateDescriptor);
                }
                if (!string.IsNullOrEmpty(a.Gate2Descriptor))
                    AddPostponeKey(suppressed, a.DeviceGuid, a.Gate2Descriptor);
                if (!string.IsNullOrEmpty(a.Gate3Descriptor))
                    AddPostponeKey(suppressed, a.DeviceGuid, a.Gate3Descriptor);
            }
            if (suppressed.Count != 0 && AnyDeviceKeys(suppressed) is { Count: > 0 } anyDevice)
            {
                wildcardStates ??= GetSlotDeviceStates(slotIndex, thisDeviceState, thisDeviceGuid, out wildcardOwners);
                AddAnyDeviceTwins(suppressed, anyDevice, wildcardStates, wildcardOwners);
            }
            PublishKeySetIfChanged(_suppressedSourcesBySlot, suppressed, slotIndex);

            // Snapshot the cross-thread fields under the runtime's lock,
            // then resolve outside the lock to keep contention short.
            string customLayer;
            int winnerIdx;
            lock (rt.SyncRoot)
            {
                customLayer = rt.CustomLayer;
                winnerIdx = rt.Stack.Count > 0 ? rt.Stack[rt.Stack.Count - 1] : -1;
            }

            // v2 Custom mode: explicit jump-to-layer overrides the stack.
            if (!string.IsNullOrEmpty(customLayer))
                return customLayer;

            // Last-engaged-wins: tail of stack.
            if (winnerIdx < 0 || winnerIdx >= activators.Count) return "Base";
            var winner = activators[winnerIdx];
            return string.IsNullOrEmpty(winner?.LayerMask) ? "Base" : winner.LayerMask;
        }

        /// <summary>The slot device an "any device" activator advances against:
        /// the first assigned device reading it down, else the pass's own device
        /// so a released activator still settles. The choice is the same for
        /// every device pass in a frame, which is what keeps the shared latch
        /// from flapping between them. A device without an axis the activator
        /// reads holds 0 there, a full deflection, and is passed over.
        /// <paramref name="owner"/> names the device picked.</summary>
        private static CustomInputState PickWildcardActivatorState(
            ShiftActivator act, List<CustomInputState> slotStates, List<string> owners,
            CustomInputState fallback, string fallbackOwner, int slotIndex, out string owner)
        {
            owner = fallbackOwner;
            if (slotStates == null) return fallback;
            for (int d = 0; d < slotStates.Count; d++)
            {
                var st = slotStates[d];
                string g = owners != null && d < owners.Count ? owners[d] : null;
                if (g != null && !ActivatorHasAxes(LookupUserDevice(g), act, st)) continue;
                if (st != null && ReadActivatorInputOn(g, act, st, slotIndex))
                {
                    owner = g;
                    return st;
                }
            }
            return fallback;
        }

        /// <summary>An "(Any Device)" Cycle's Previous button, picked the way
        /// <see cref="PickWildcardActivatorState"/> picks Next: down when a
        /// slot device with its axes holds it, else up, the same answer on
        /// every pass in a frame. Read from each pass's own device instead, a
        /// held Previous read down on one pass and up on the next, and the
        /// shared latch stepped the queue on every frame it was held. A Web
        /// Menus phone alone on the slot reads its own cells (#471).</summary>
        private static bool PickWildcardPrevious(ShiftActivator act, List<CustomInputState> slotStates,
            List<string> owners, CustomInputState fallback, string fallbackOwner, int slotIndex)
        {
            string desc = act.CyclePrevDescriptor;
            if (slotStates != null && slotStates.Count > 0)
            {
                for (int d = 0; d < slotStates.Count; d++)
                {
                    string g = owners != null && d < owners.Count ? owners[d] : null;
                    if (g != null && !HasAxesFor(LookupUserDevice(g), desc, slotStates[d])) continue;
                    if (slotStates[d] == null) continue;
                    using var placement = SourceCoercion.ReadingDevice(g);
                    if (SourceKindRuntimeReadButtonLikeBool(slotStates[d], desc, ActivatorLegGuid(act, g, desc), slotIndex))
                        return true;
                }
                return false;
            }
            return fallback != null && HasAxesFor(LookupUserDevice(fallbackOwner), desc, fallback)
                   && SourceKindRuntimeReadButtonLikeBool(fallback, desc, ActivatorLegGuid(act, fallbackOwner, desc), slotIndex);
        }

        /// <summary>True when some device on the slot reads an "(Any Device)"
        /// activator: one that answers the wildcard and has its axes, or a
        /// Web Menus phone standing in for a menu cell (#471).</summary>
        private static bool SlotReadsWildcardActivator(ShiftActivator act, List<CustomInputState> states,
            List<string> owners, int slotIndex)
        {
            if (owners != null)
                for (int d = 0; d < owners.Count; d++)
                {
                    var st = states != null && d < states.Count ? states[d] : null;
                    if (ActivatorReadable(LookupUserDevice(owners[d]), act, st)) return true;
                }
            return TryPhoneForMenuCell(act.Descriptor, slotIndex, out var phoneState, out string phone)
                   && ActivatorReadable(LookupUserDevice(phone), act, phoneState);
        }

        /// <summary>Reads the input for a single activator, updates its
        /// per-mode latch state on <paramref name="rt"/>, and maintains the
        /// engagement stack. Supports Hold / Toggle / Custom / Cycle /
        /// Sticky modes plus the v2 Delay debounce + Chord/Axis kinds.
        /// <paramref name="wildcardReader"/> is the device an "(Any Device)"
        /// activator advances against, whose axes gate its input.
        /// <paramref name="wildcardPrevious"/> is such a Cycle's Previous
        /// button, picked across the slot (<see cref="PickWildcardPrevious"/>).</summary>
        private static void UpdateActivatorState(
            ShiftRuntime rt,
            int actIdx,
            ShiftActivator act,
            System.Collections.Generic.List<ShiftActivator> activators,
            CustomInputState state,
            int slotIndex,
            bool inputOverrideReleased = false,
            UserDevice wildcardReader = null,
            bool? wildcardPrevious = null)
        {
            // ── Read the activator's current input ──
            // The override settles an activator whose pinned device is gone.
            // Forcing the read is the point: the all-rest state is safe for
            // bool-like reads only, so an Axis activator must not decode it.
            // An "(Any Device)" one reads released from a device without an
            // axis it takes, one that advances it for a Cycle's Previous
            // button alone.
            bool inputDown = !inputOverrideReleased
                && (wildcardReader == null || ActivatorHasAxes(wildcardReader, act, state))
                && ReadActivatorInputOn(wildcardReader?.InstanceGuidString, act, state, slotIndex);

            // ── v9 host-layer condition (#370 follow-up): when
            //    HostLayerMask is set, the press only counts if that layer
            //    was engaged at the moment the input went down, and the
            //    verdict latches for the whole press. The latch matters
            //    both ways: a press that opens the gate stays open even
            //    though its own firing changes the layer (Hold would
            //    oscillate at tick rate otherwise), and a press that finds
            //    it closed stays closed even if the layer becomes the host
            //    mid-hold, so entering a layer never conscripts an
            //    already-held button. A closed press also writes false
            //    into WasDown below, which keeps the postpone suppression
            //    from consuming it, so the button's mapping rows on the
            //    engaged layer fire instead: the same physical button
            //    carries a different job per layer, which is the point.
            //    A menu commit made by leaving the host layer (DC20) rises
            //    after that layer has ended, so it opens the gate through
            //    LayerExitCommitOpensActivator. ──
            if (!string.IsNullOrEmpty(act.HostLayerMask))
            {
                bool hostRawRising = inputDown && !rt.HostGateRawWasDown[actIdx];
                if (hostRawRising)
                    rt.HostGateOpen[actIdx] = HostGateSatisfied(rt, activators, act.HostLayerMask)
                        || LayerExitCommitOpensActivator(act, slotIndex);
                rt.HostGateRawWasDown[actIdx] = inputDown;
                if (!inputDown) rt.HostGateOpen[actIdx] = false;
                inputDown = rt.HostGateOpen[actIdx];
            }

            // ── v7 double-press gate (translator v25): when DoublePressMs
            //    is set, the input counts as engaged only during the
            //    SECOND press of a press-release-press pair inside the
            //    window (the macro engine's DoublePress contract:
            //    press, release, press; a slow second press re-arms as a
            //    fresh first; a completed pair is consumed). Every mode
            //    below then sees the gated read: Hold holds through the
            //    second press, the edge modes fire on its rising edge. ──
            if (act.DoublePressMs > 0)
            {
                long dpNow = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;
                bool rawRising = inputDown && !rt.DoublePressRawWasDown[actIdx];
                if (rawRising)
                {
                    long anchor = rt.DoublePressAnchorTicks[actIdx];
                    long windowTicks = act.DoublePressMs * System.TimeSpan.TicksPerMillisecond;
                    if (anchor != 0 && dpNow - anchor <= windowTicks)
                    {
                        rt.DoublePressActive[actIdx] = true;
                        rt.DoublePressAnchorTicks[actIdx] = 0; // consume the pair
                    }
                    else
                    {
                        rt.DoublePressAnchorTicks[actIdx] = dpNow; // fresh first press
                    }
                }
                rt.DoublePressRawWasDown[actIdx] = inputDown;
                if (!inputDown) rt.DoublePressActive[actIdx] = false;
                inputDown = rt.DoublePressActive[actIdx];
            }

            // ── v2 Delay before Jump: gate transitions until the input
            //    has been continuously down for DelayMs ──
            long nowTicks = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;
            if (inputDown && !rt.WasDown[actIdx])
                rt.EngageStartTicks[actIdx] = nowTicks;
            long heldMs = inputDown
                ? (nowTicks - rt.EngageStartTicks[actIdx]) / System.TimeSpan.TicksPerMillisecond
                : 0;
            bool delayMet = act.DelayMs <= 0 || !inputDown || heldMs >= act.DelayMs;

            // #206 long-press: the edge modes fire once when the hold
            // crosses DelayMs. The old rising-edge && delayMet gate was
            // dead code for DelayMs > 0 (the edge frame can never satisfy
            // the delay, and later frames are no longer edges), so Toggle
            // / Latch / Sticky with a delay simply never fired.
            // Release-frame hold length: EngageStartTicks still holds the
            // ended press's start (it is only rewritten on the next rising
            // edge), so Fire on Release can honor DelayMs as "the press that
            // arms the release". A zeroed tick (runtime clear mid-hold) reads
            // as 0 ms so a delay-gated release misses rather than misfires.
            long endedHeldMs = (!inputDown && rt.WasDown[actIdx] && rt.EngageStartTicks[actIdx] > 0)
                ? (nowTicks - rt.EngageStartTicks[actIdx]) / System.TimeSpan.TicksPerMillisecond
                : heldMs;
            bool fireEdge = ComputeActivatorFire(
                inputDown, rt.WasDown[actIdx], endedHeldMs, act.DelayMs,
                ref rt.LongPressFired[actIdx], act.FireOnRelease);

            string mode = act.Mode ?? "Hold";
            switch (mode)
            {
                case "Toggle":
                {
                    bool justEngaged = false;
                    if (fireEdge)
                    {
                        rt.ToggleOn[actIdx] = !rt.ToggleOn[actIdx];
                        justEngaged = rt.ToggleOn[actIdx];
                    }

                    // #206 auto-cancel: while engaged, disengage after
                    // AutoCancelMs with none of the layer's own rows
                    // producing output. Output stamps (StampLayerActivity
                    // at the row write sites) carry every source kind and
                    // flag already applied, where a descriptor-level
                    // re-probe misread resting triggers as active and
                    // missed any-device and Param-driven sources. The
                    // timer starts at engage.
                    if (rt.ToggleOn[actIdx] && act.AutoCancelMs > 0)
                    {
                        // Seed at engage, and also when unseeded (the
                        // layer was engaged before auto-cancel was turned
                        // on, or before a runtime clear): without the
                        // zero check, the stale epoch read as an ancient
                        // last-activity and disengaged instantly.
                        if (justEngaged || rt.AutoCancelLastActivityTicks[actIdx] == 0)
                            rt.AutoCancelLastActivityTicks[actIdx] = nowTicks;

                        long last = rt.AutoCancelLastActivityTicks[actIdx];
                        if (rt.LayerOutputTicks.TryGetValue(act.LayerMask ?? "", out long stamped)
                            && stamped > last)
                        {
                            last = stamped;
                            rt.AutoCancelLastActivityTicks[actIdx] = stamped;
                        }
                        if ((nowTicks - last) / System.TimeSpan.TicksPerMillisecond >= act.AutoCancelMs)
                            rt.ToggleOn[actIdx] = false;
                    }

                    UpdateStack(rt, actIdx, rt.ToggleOn[actIdx]);
                    break;
                }
                case "Custom":   // displayed as "Latch" (#119)
                {
                    // Latch: press engages THIS activator's own layer as the
                    // active override and holds it. Press again releases back to
                    // Base. Pressing a different Latch switches the active layer
                    // (single-valued override). The own layer's mappings fire
                    // while latched. (Legacy value "Custom"; the old jump-to-a-
                    // separate-target behavior is gone, its own layer was unused.)
                    // No auto-cancel here on purpose (#206): the requester
                    // flagged auto-unlatching as surprising.
                    bool risingEdge = fireEdge;
                    if (risingEdge)
                    {
                        string own = act.LayerMask ?? "";
                        if (!string.IsNullOrEmpty(own))
                        {
                            lock (rt.SyncRoot)
                            {
                                rt.CustomLayer = string.Equals(rt.CustomLayer, own, System.StringComparison.Ordinal)
                                    ? "" : own;
                                rt.Version++;
                                PadForge.Services.UiWake.Request();
                            }
                        }
                    }
                    break;
                }
                case "Cycle":
                {
                    // v3 (#119): one Cycle control holds the queue plus a Next
                    // button (the activator's own input -> inputDown) and a
                    // Previous button (CyclePrev*). Next steps the cursor forward
                    // through CycleLayers, Previous backward. Stepping past an end
                    // follows CycleWrap; whether Base is a stop follows
                    // CycleIncludeBase. The split list is cached per-activator
                    // (recomputed when it changes) so the tick doesn't allocate.
                    string src = act.CycleLayers ?? "";
                    if (!string.Equals(rt.CycleLayersSource[actIdx], src, System.StringComparison.Ordinal))
                    {
                        rt.CycleLayersSplit[actIdx] = src.Split('|', System.StringSplitOptions.RemoveEmptyEntries);
                        rt.CycleLayersSource[actIdx] = src;
                    }
                    var layers = rt.CycleLayersSplit[actIdx];

                    // Previous button. Read against its own device when it lives
                    // on a different controller than Next (mirrors cross-device
                    // chord via LookupDeviceState), and on every device of the
                    // slot when it is an "(Any Device)" input.
                    bool prevDown = false;
                    if (wildcardPrevious.HasValue)
                        prevDown = wildcardPrevious.Value;
                    else if (CompanionReadsAnyDevice(act.CyclePrevDeviceGuid, act.CyclePrevDescriptor))
                        prevDown = AnyDeviceHolds(act.CyclePrevDescriptor, slotIndex);
                    else if (!string.IsNullOrEmpty(act.CyclePrevDescriptor))
                    {
                        CustomInputState prevState = state;
                        string prevGuid = act.DeviceGuid;
                        if (!CyclePrevOnOwnDevice(act))
                        {
                            // Offline prev device reads rest (false), never
                            // the current pass's state (wrong device). The
                            // all-rest state is not read: its zeroed axes
                            // read as deflected.
                            prevState = LookupDeviceState(act.CyclePrevDeviceGuid);
                            prevGuid = act.CyclePrevDeviceGuid;
                        }
                        // On the activator's own device, the override's state
                        // is the all-rest one, which is not a read. Previous
                        // on another device, still online, is.
                        else if (inputOverrideReleased)
                            prevState = null;
                        // Device guid + slot ride along like the chord second
                        // read at ReadActivatorInput, so the slot-keyed source
                        // families (menu items, touchpad gestures) evaluate
                        // against THIS slot instead of slot 0.
                        prevDown = prevState != null
                            && SourceKindRuntimeReadButtonLikeBool(prevState, act.CyclePrevDescriptor, prevGuid, slotIndex);
                    }

                    // v9 host-layer condition: the Previous button reads
                    // outside the shared input path above, so it carries its
                    // own press-latched gate (same contract, own latches,
                    // and the same opening for a commit made by leaving the
                    // host layer).
                    if (!string.IsNullOrEmpty(act.HostLayerMask))
                    {
                        bool prevHostRawRising = prevDown && !rt.HostGatePrevRawWasDown[actIdx];
                        if (prevHostRawRising)
                            rt.HostGatePrevOpen[actIdx] = HostGateSatisfied(rt, activators, act.HostLayerMask)
                                || IsLayerExitCommitCell(act.CyclePrevDescriptor, act.HostLayerMask, slotIndex,
                                    MenuClock.NowMs);
                        rt.HostGatePrevRawWasDown[actIdx] = prevDown;
                        if (!prevDown) rt.HostGatePrevOpen[actIdx] = false;
                        prevDown = rt.HostGatePrevOpen[actIdx];
                    }

                    // The step edges. Cycle deliberately ignores DelayMs (a
                    // hold-to-engage debounce makes no sense on a
                    // press-to-step control), which is why it does not ride
                    // fireEdge / ComputeActivatorFire. Fire on Release still
                    // has to move BOTH legs to the falling edge though:
                    // round 40 found this case stepping on the press while
                    // the translator stamped release-hosted remove_layer
                    // imports onto Cycle activators and reported them exact.
                    bool nextRising = CycleStepEdge(inputDown, rt.WasDown[actIdx], act.FireOnRelease);
                    bool prevRising = CycleStepEdge(prevDown, rt.CyclePrevWasDown[actIdx], act.FireOnRelease);

                    if ((nextRising || prevRising) && layers != null && layers.Length > 0)
                    {
                        int n = layers.Length;
                        bool wrap = act.CycleWrap;
                        bool includeBase = act.CycleIncludeBase;
                        lock (rt.SyncRoot)
                        {
                            int pos = rt.CycleIndex[actIdx];
                            if (nextRising)
                                pos = PadForge.Engine.Common.ShiftCycleStepper.Step(pos, n, previous: false, wrap, includeBase);
                            if (prevRising)
                                pos = PadForge.Engine.Common.ShiftCycleStepper.Step(pos, n, previous: true, wrap, includeBase);
                            rt.CycleIndex[actIdx] = pos;
                            rt.CustomLayer = pos == 0 ? "" : layers[pos - 1];
                            rt.Version++;
                            PadForge.Services.UiWake.Request();
                        }
                    }

                    rt.CyclePrevWasDown[actIdx] = prevDown;
                    break;
                }
                case "Sticky":
                {
                    // v3 Sticky: typewriter-shift behavior. Press the
                    // activator (no need to hold) → layer engages. Any
                    // consumer input on ANY device assigned to this slot
                    // — button, stick, trigger, slider, POV direction,
                    // touchpad contact, touchpad click — fires the
                    // shifted mapping AND keeps firing while the consumer
                    // input is held. Releasing the consumer (everything
                    // back to baseline) disengages the layer.
                    //
                    // Cross-device aware: at engage time we snapshot every
                    // slot-assigned device's state, so a Sticky activator
                    // on a keyboard releases when the user moves a stick
                    // on a gamepad assigned to the same slot.
                    if (rt.StickyEngaged[actIdx] && rt.StickyBaselines[actIdx] != null)
                    {
                        bool consumerHeld = ComputeStickyConsumerHeldAcrossSlot(rt.StickyBaselines[actIdx]);

                        if (rt.StickyConsumerActive[actIdx] && !consumerHeld)
                        {
                            // Falling edge — consumer released. Disengage now.
                            UpdateStack(rt, actIdx, false);
                            rt.StickyEngaged[actIdx] = false;
                            rt.StickyConsumerActive[actIdx] = false;
                            rt.StickyBaselines[actIdx] = null;
                        }
                        else
                        {
                            rt.StickyConsumerActive[actIdx] = consumerHeld;
                        }
                    }
                    else
                    {
                        if (fireEdge)
                        {
                            UpdateStack(rt, actIdx, true);
                            rt.StickyEngaged[actIdx] = true;
                            rt.StickyConsumerActive[actIdx] = false;
                            rt.StickyBaselines[actIdx] = CaptureStickyEngagementSnapshot(slotIndex);
                        }
                    }
                    break;
                }
                case "Passive":
                    // #119: a No-Button layer never self-engages. It owns a tab
                    // and mappings, reached only via a Cycle queue or a macro's
                    // Switch Layer action.
                    break;
                case "Hold":
                default:
                {
                    bool engaged = inputDown && delayMet;
                    // v6 release linger (translator v22, Steam delay_end on
                    // a layer switch): an engaged hold keeps pushing its
                    // disengage deadline forward; after release the layer
                    // stays engaged until the deadline passes. A re-press
                    // inside the window re-engages the plain read first, so
                    // the pending disengage is canceled by the press (the
                    // M6 cancel-on-re-press shape on the layer machinery).
                    if (act.ReleaseDelayMs > 0)
                    {
                        if (engaged)
                        {
                            rt.HoldLingerUntilTicks[actIdx] = nowTicks
                                + act.ReleaseDelayMs * System.TimeSpan.TicksPerMillisecond;
                        }
                        else if (nowTicks < rt.HoldLingerUntilTicks[actIdx])
                        {
                            engaged = true;
                        }
                    }
                    UpdateStack(rt, actIdx, engaged);
                    break;
                }
            }

            rt.WasDown[actIdx] = inputDown;
        }

        /// <summary>v9 host-layer condition (#370 follow-up): is
        /// <paramref name="hostMask"/> the slot's engaged layer right now?
        /// Mirrors the resolver tail exactly: a non-empty CustomLayer (a
        /// Latch or Cycle engagement, or a #377 Switch Layer macro jump)
        /// wins, else the stack tail's own LayerMask, else Base. Reading
        /// mid-pass is deliberate: an earlier activator's transition this
        /// tick counts, and the alternative (a tick-start snapshot) costs
        /// a lock on every pass for a distinction no press can observe.
        /// Only called on press edges of host-gated activators. A press that
        /// is a menu commit made by leaving the host layer lands after that
        /// layer has ended, so this reads false for it, and
        /// <see cref="LayerExitCommitOpensActivator"/> opens the gate
        /// instead (DC20).</summary>
        private static bool HostGateSatisfied(
            ShiftRuntime rt,
            System.Collections.Generic.List<ShiftActivator> activators,
            string hostMask)
        {
            string customLayer;
            int winnerIdx;
            lock (rt.SyncRoot)
            {
                customLayer = rt.CustomLayer;
                winnerIdx = rt.Stack.Count > 0 ? rt.Stack[rt.Stack.Count - 1] : -1;
            }
            string engaged;
            if (!string.IsNullOrEmpty(customLayer))
            {
                engaged = customLayer;
            }
            else if (winnerIdx < 0 || activators == null || winnerIdx >= activators.Count)
            {
                engaged = "Base";
            }
            else
            {
                var w = activators[winnerIdx];
                engaged = string.IsNullOrEmpty(w?.LayerMask) ? "Base" : w.LayerMask;
            }
            return string.Equals(engaged, hostMask, System.StringComparison.Ordinal);
        }

        /// <summary>DC20 for an activator with a host layer
        /// (<see cref="ShiftActivator.HostLayerMask"/>): true when every leg
        /// it reads is a menu cell whose live commit leaving the host layer
        /// made. Such a commit rises in a frame where the host has already
        /// ended, so <see cref="HostGateSatisfied"/> reads the new layer and
        /// would close the gate on it. The rule
        /// <c>LayerExitCommitOpensMacro</c> applies to a macro's trigger: a
        /// leg that is anything else (a third or a fourth leg, an Axis
        /// activator's gate or its input) is another input of the departed
        /// layer, at rest after it, and keeps the gate closed.</summary>
        private static bool LayerExitCommitOpensActivator(ShiftActivator act, int slotIndex)
        {
            if (!string.IsNullOrEmpty(act.Gate2Descriptor) || !string.IsNullOrEmpty(act.Gate3Descriptor)) return false;
            long nowMs = MenuClock.NowMs;
            string kind = act.Kind ?? "Button";
            if (kind == "Axis") return false;
            if (!IsLayerExitCommitCell(act.Descriptor, act.HostLayerMask, slotIndex, nowMs)) return false;
            return kind != "Chord"
                   || IsLayerExitCommitCell(act.ChordSecondDescriptor, act.HostLayerMask, slotIndex, nowMs);
        }

        /// <summary><see cref="ReadActivatorInput"/> against the device behind
        /// <paramref name="deviceGuid"/>, so an "(Any Device)" activator's
        /// Gamepad names read a placed Bliss-Box port through its placement. An
        /// empty guid keeps the device the read already follows. An activator
        /// with no device of its own reads its legs as that device's, the
        /// rows' rule (SourceCoercion.EffectiveDeviceGuid): the touchpad and
        /// mouse gesture lookups are keyed by a concrete device, so read under
        /// the activator's empty guid an "(Any Device)" gesture never
        /// engaged its layer. A menu cell is the exception
        /// (<see cref="ActivatorLegGuid"/>).</summary>
        private static bool ReadActivatorInputOn(string deviceGuid, ShiftActivator act, CustomInputState state,
            int slotIndex)
        {
            using var placement = SourceCoercion.ReadingDevice(deviceGuid);
            string readGuid = string.IsNullOrEmpty(act.DeviceGuid) ? deviceGuid : act.DeviceGuid;
            return ReadActivatorInput(act, state, slotIndex, readGuid);
        }

        /// <summary>The device an activator leg that reads
        /// <paramref name="descriptor"/> is read as: <paramref name="readGuid"/>,
        /// the device the state belongs to, except a menu cell under an "(Any
        /// Device)" activator. A cell is the slot's, and the menu runtime
        /// answers an empty guid for whichever device drives its menu
        /// (IsMenuItemFired), one scoped to a device that does not answer the
        /// wildcard included. Read as the picked device, the cell of a menu
        /// scoped to a VR controller never engaged a layer on a slot shared
        /// with a gamepad.</summary>
        private static string ActivatorLegGuid(ShiftActivator act, string readGuid, string descriptor)
            => string.IsNullOrEmpty(act.DeviceGuid) && SourceCoercion.IsMenuItemDescriptor(descriptor)
                ? "" : readGuid;

        /// <summary>Reads the input for an activator according to its
        /// <see cref="ShiftActivator.Kind"/>. Returns <c>true</c> when the
        /// activator should be considered "down" for engagement purposes.
        /// <paramref name="slotIndex"/> keys the slot-scoped source
        /// families (menu-item fires, per-(device, slot) tuning) so an
        /// activator descriptor reads the same state a mapping row on the
        /// same slot would (#9 B-17). <paramref name="readGuid"/> is the
        /// device <paramref name="state"/> belongs to, which keys the
        /// per-device families the same way.</summary>
        private static bool ReadActivatorInput(ShiftActivator act, CustomInputState state,
            int slotIndex, string readGuid)
        {
            // Input-less layers (#119) are passive targets: no own button, so
            // they never self-engage and are reached only via a Cycle queue or a
            // macro's Switch Layer action.
            // A layer switched to Passive (No Button) keeps the input it had,
            // which reads nothing. Read, it fed the postpone suppression and
            // swallowed a key no activator used.
            if (string.IsNullOrEmpty(act.Descriptor)
                || string.Equals(act.Mode, "Passive", System.StringComparison.Ordinal)) return false;

            // The third and the fourth leg, ahead of the kind switch because
            // they belong to no kind. A gated wedge spends both of the kind's
            // own legs on the wedge and its contact window, and the chord
            // partner rides here. Same shape as the row side's second gate
            // companion.
            if (!string.IsNullOrEmpty(act.Gate2Descriptor)
                && !SourceKindRuntimeReadButtonLikeBool(state, act.Gate2Descriptor,
                    ActivatorLegGuid(act, readGuid, act.Gate2Descriptor), slotIndex))
                return false;
            if (!string.IsNullOrEmpty(act.Gate3Descriptor)
                && !SourceKindRuntimeReadButtonLikeBool(state, act.Gate3Descriptor,
                    ActivatorLegGuid(act, readGuid, act.Gate3Descriptor), slotIndex))
                return false;

            string kind = act.Kind ?? "Button";
            switch (kind)
            {
                case "Chord":
                {
                    // Both halves must be down. Cross-device chord supported:
                    // first half is read against the activator's own device
                    // state (the pass we're in); second half is looked up
                    // through LookupDeviceState when ChordSecondDeviceGuid is
                    // set and points to a different device, and on every
                    // device of the slot when it is an "(Any Device)" input.
                    // A numbered input with no device recorded is one of the
                    // activator's own.
                    bool a = SourceKindRuntimeReadButtonLikeBool(state, act.Descriptor,
                        ActivatorLegGuid(act, readGuid, act.Descriptor), slotIndex);
                    if (CompanionReadsAnyDevice(act.ChordSecondDeviceGuid, act.ChordSecondDescriptor))
                        return a && AnyDeviceHolds(act.ChordSecondDescriptor, slotIndex);
                    CustomInputState secondState = state;
                    string secondGuid = ActivatorLegGuid(act, readGuid, act.ChordSecondDescriptor);
                    if (!ChordSecondOnOwnDevice(act))
                    {
                        // Offline second device reads rest (false), never
                        // the current pass's state (wrong device). The
                        // all-rest state is not read: its zeroed axes read
                        // as deflected.
                        secondState = LookupDeviceState(act.ChordSecondDeviceGuid);
                        if (secondState == null) return false;
                        secondGuid = act.ChordSecondDeviceGuid;
                    }
                    bool b = SourceKindRuntimeReadButtonLikeBool(secondState, act.ChordSecondDescriptor, secondGuid, slotIndex);
                    return a && b;
                }
                case "Axis":
                {
                    // v8 gate companion (translator v26): a trackpad D-pad
                    // wedge is an axis half PLUS its contact / click gate;
                    // the gate must hold or the wedge never engages.
                    if (!string.IsNullOrEmpty(act.GateDescriptor)
                        && !SourceKindRuntimeReadButtonLikeBool(state, act.GateDescriptor,
                            ActivatorLegGuid(act, readGuid, act.GateDescriptor), slotIndex))
                        return false;
                    // A trigger rests at 0 on the shared axis array (the
                    // wrapper fills a gamepad's Axis 2 / Axis 5 as 0..65535,
                    // released = 0), and the bipolar read below maps that to
                    // -1.0, so |axis| was 1.0 at rest and past every threshold:
                    // the layer engaged the moment it was saved and let go
                    // around half pull (#443). Trigger-class sources (a
                    // gamepad trigger, a slider) read on the trigger scale
                    // instead, 0 at rest and 1 fully pulled, and engage past
                    // the threshold in that one direction. The half selector
                    // has no meaning on a unipolar source and is not applied.
                    // A pedal or a throttle saved with the end it rests at
                    // reads the same way, from that end.
                    int rest = act.AxisHalf ? 0 : act.AxisRest;
                    if (rest != 0 || IsUnipolarActivatorSource(act.Descriptor, readGuid))
                    {
                        float pull = SourceKindRuntimeReadTriggerLikeFloat(state, act.Descriptor, readGuid, slotIndex);
                        return (rest > 0 ? 1f - pull : pull) >= act.AxisThreshold;
                    }
                    // v2: axis past threshold. ReadAxisLike returns [-1..+1].
                    float axisVal = SourceKindRuntimeReadAxisLikeFloat(state, act.Descriptor,
                        ActivatorLegGuid(act, readGuid, act.Descriptor), slotIndex);
                    // v5 half stamp (translator v15): one signed direction
                    // engages instead of the direction-blind |axis| test, so
                    // a wedge- or gyro-hosted flick drives only its own layer.
                    if (act.AxisHalf)
                    {
                        return act.AxisInvert
                            ? axisVal <= -act.AxisThreshold
                            : axisVal >= act.AxisThreshold;
                    }
                    return System.Math.Abs(axisVal) >= act.AxisThreshold;
                }
                case "Button":
                default:
                    return SourceKindRuntimeReadButtonLikeBool(state, act.Descriptor,
                        ActivatorLegGuid(act, readGuid, act.Descriptor), slotIndex);
            }
        }

        /// <summary>Maintains <see cref="ShiftRuntime.Stack"/> so the tail is
        /// always the most recently engaged activator. Adds on rising edge
        /// (engaged transition from absent), removes when engagement clears.
        /// Locked against the UI thread's <see cref="GetEngagedLayerMask"/>
        /// reads and <see cref="ClearAllShiftRuntime"/> writes.</summary>
        private static void UpdateStack(ShiftRuntime rt, int actIdx, bool engaged)
        {
            lock (rt.SyncRoot)
            {
                int existing = rt.Stack.IndexOf(actIdx);
                if (engaged)
                {
                    // Move-to-tail semantics: re-engaging a held activator
                    // doesn't churn the stack, but a release+re-press moves
                    // it to the top so the most-recently-engaged wins.
                    if (existing < 0)
                    {
                        rt.Stack.Add(actIdx);
                        rt.Version++;
                        PadForge.Services.UiWake.Request();
                    }
                }
                else if (existing >= 0)
                {
                    rt.Stack.RemoveAt(existing);
                    rt.Version++;
                    PadForge.Services.UiWake.Request();
                }
            }
        }

        /// <summary>One Cycle step edge: the press edge normally, the release
        /// edge under Fire on Release. Cycle keeps its no-DelayMs contract in
        /// both modes (a hold-to-engage debounce makes no sense on a
        /// press-to-step control), which is why it has its own edge read
        /// instead of riding <see cref="ComputeActivatorFire"/>.</summary>
        internal static bool CycleStepEdge(bool down, bool wasDown, bool fireOnRelease)
            => fireOnRelease ? (!down && wasDown) : (down && !wasDown);

        /// <summary>#206 edge-mode fire decision, one place for Toggle /
        /// Latch / Sticky. DelayMs 0 keeps the classic rising edge.
        /// DelayMs &gt; 0 is a long press: fires exactly once when the hold
        /// crosses the threshold; <paramref name="longPressFired"/> is
        /// the once-per-hold latch, cleared on release. Pure so the
        /// state machine is testable frame by frame.</summary>
        internal static bool ComputeActivatorFire(
            bool inputDown, bool wasDown, long heldMs, int delayMs,
            ref bool longPressFired, bool fireOnRelease = false)
        {
            if (fireOnRelease)
            {
                // Fire on Release: nothing fires while the input is down; the
                // fire lands on the frame it goes up. DelayMs gates the press
                // that ARMS the release ("long-press, then let go"), read from
                // heldMs, which the caller carries across the release frame.
                if (inputDown)
                {
                    longPressFired = false;   // the latch belongs to the press path
                    return false;
                }
                if (!wasDown) return false;
                return delayMs <= 0 || heldMs >= delayMs;
            }
            if (!inputDown)
            {
                longPressFired = false;
                return false;
            }
            if (delayMs <= 0)
                return !wasDown;
            if (longPressFired || heldMs < delayMs)
                return false;
            longPressFired = true;
            return true;
        }

        /// <summary>#206 auto-cancel activity stamp, called when a non-Base
        /// row produces output (button pressed, |axis| past 10%, trigger
        /// past 5%, a touchpad finger down at any position): from the
        /// gamepad row write sites, and from the four
        /// TryEvaluateMappingSet* evaluators that write every other row
        /// (Extended, keyboard and mouse, MIDI, VR, touchpad, and the
        /// Motion Pitch, Yaw and Roll rows). Output carries every source
        /// kind and flag already applied, so this is the layer's "targets
        /// are pressed" signal with no re-derivation. Same-thread with the
        /// reader (both on the polling tick).</summary>
        private static void StampLayerActivity(int slotIndex, MappingRow row)
        {
            string layer = row?.LayerMask;
            if (string.IsNullOrEmpty(layer)
                || string.Equals(layer, "Base", System.StringComparison.Ordinal))
                return;
            if (slotIndex < 0 || slotIndex >= _shiftRuntime.Length) return;
            var rt = _shiftRuntime[slotIndex];
            if (rt == null) return;
            rt.LayerOutputTicks[layer] = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;
        }

        /// <summary>Axis read used by the Axis activator kind. Mirrors
        /// <see cref="SourceKindRuntimeReadButtonLikeBool"/> but returns the
        /// signed [-1..+1] bipolar axis value without thresholding.
        ///
        /// <para>Both keys are REQUIRED, deliberately. They used to be
        /// optional, and the slotIndex default was 0, which is a VALID slot
        /// rather than a sentinel, so a caller that forgot it read slot 0's
        /// state instead of failing. That is exactly how the round-thirteen
        /// InvertOnHold defect stayed silent. Every caller now passes both,
        /// so the defaults were dead as well as dangerous. Requiring them
        /// moves the check from a future audit round to the
        /// compiler.</para></summary>

        /// <summary>Per-thread synthetic source for the two readers below.
        /// They ran on the per-pass Step 3 path and allocated a MappingSource on
        /// every call, six call sites per slot per tick.
        ///
        /// <para>Reuse is safe, checked rather than assumed. The evaluator
        /// mutates exactly three things on the source it is handed: the two
        /// gate caches, both unreachable here because this source carries no
        /// GateDescriptor or Gate2Descriptor, and the menu-parse cache, which
        /// is guarded by a ReferenceEquals on the descriptor and therefore
        /// re-parses correctly when the descriptor changes between calls.
        /// Nothing anywhere retains the instance past the call. ThreadStatic
        /// rather than a plain field so a non-poll caller cannot share it.</para></summary>
        [ThreadStatic] private static MappingSource _syntheticDirectScratch;

        private static MappingSource SyntheticDirect(string descriptor, string deviceGuid)
        {
            var src = _syntheticDirectScratch ??= new MappingSource();
            src.Kind = "Direct";
            (src.Descriptor, src.Invert, src.HalfAxis) = SplitHalf(descriptor);
            // A half of a mouse's wheel is held from one notch on, as a row it
            // was recorded on is.
            src.DeadZone = src.HalfAxis && src.Descriptor == RecordedWheel.Descriptor && LookupUserDevice(deviceGuid)?.IsMouse == true
                ? RecordedWheel.Percent : 50;
            src.DeviceGuid = deviceGuid ?? "";
            return src;
        }

        /// <summary>The modifiers that name a half of an axis, split.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Input, bool Invert, bool Half)> s_halves = new();

        /// <summary>An input and the half of it that is read. A modifier
        /// recorded from an axis has the half before the axis' name
        /// (RecorderService.PressDescriptor): "HAxis 3", "IHAxis 3". A turn in
        /// an imported combo has it the same way: "HGyro Roll" and
        /// "IHGyro Roll" (ImportBuilder.ActivatorFor). Any other text is the
        /// input itself. Read on every pass, so a text with a half is split
        /// once.</summary>
        private static (string Input, bool Invert, bool Half) SplitHalf(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor) || descriptor[0] is not ('I' or 'H')) return (descriptor ?? "", false, false);
            return s_halves.GetOrAdd(descriptor, static text =>
            {
                string input = SourceCoercion.StripLegacyPrefix(text, out bool invert, out bool half);
                return input.StartsWith("Axis ", System.StringComparison.Ordinal) || input.StartsWith("Slider ", System.StringComparison.Ordinal)
                    || SourceCoercion.IsGyroDescriptor(input)
                    ? (input, invert, half) : (text, false, false);
            });
        }

        private static float SourceKindRuntimeReadAxisLikeFloat(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
            => SourceEvaluator.EvaluateForBipolarAxisTarget(
                state,
                // DeviceGuid rides along so per-device engine families
                // ("IR Offscreen"'s debounce store, the IR EMA keys) never
                // collapse onto a shared empty-string key (#203 review).
                SyntheticDirect(descriptor, deviceGuid),
                slotIndex, "", 0, null, 0);

        // The unipolar twin, for activator sources that rest at zero rather
        // than at center: the same reader a trigger TARGET row uses, so a
        // gamepad trigger reads 0 released and 1 fully pulled (#443).
        private static float SourceKindRuntimeReadTriggerLikeFloat(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
            => SourceEvaluator.EvaluateForTriggerTarget(
                state,
                SyntheticDirect(descriptor, deviceGuid),
                slotIndex, "", 0, null, 0);

        /// <summary>True when an axis activator's source rests at zero and
        /// only travels one way: a slider, or a trigger axis (Axis 2 /
        /// Axis 5) named through the gamepad alias or read from a
        /// gamepad-MAPPED device, whose SDL layout pins those two indices to
        /// the triggers. A joystick's Axis 2 is a centered axis and stays on
        /// the bipolar test. An "(Any Device)" activator asks the device it
        /// reads, as a Motion row does through SourceRestsAtZeroProvider, so
        /// a bare "Axis 2" read from a gamepad is its trigger (#443).
        ///
        /// <para>Force Raw Joystick Mode bypasses SDL's gamepad remapping and
        /// reads raw joystick indices, so a gamepad in that mode is not
        /// reporting the trigger layout and its Axis 2 can rest centered.
        /// Same pairing SettingsManager uses wherever the gamepad layout is
        /// assumed.</para>
        ///
        /// <para>A VR controller's trigger and grip are the same shape on a
        /// different device type: they rest at zero and travel one way, but
        /// they sit at Axis 8 and Axis 9 rather than 2 and 5, so the index
        /// pairing above does not reach them. Without this they took the
        /// bipolar branch, where a resting zero reads as full deflection and
        /// the activator is engaged before the user touches anything, which
        /// is exactly what #443 fixed for gamepad triggers.</para></summary>
        private static bool IsUnipolarActivatorSource(string descriptor, string deviceGuid)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string canonical = SourceCoercion.ResolveGamepadAlias(descriptor) ?? descriptor.Trim();
            if (canonical.StartsWith("Slider ", System.StringComparison.Ordinal)) return true;
            // An analog key (#468) rests at 0 and travels one way, a trigger's
            // shape on any device.
            if (SourceCoercion.IsAnalogKeyDescriptor(canonical)) return true;
            return CanonicalAxisRestsAtZero(canonical, descriptor, LookupUserDevice(deviceGuid));
        }

        /// <summary>True when the axis <paramref name="descriptor"/> names on
        /// <paramref name="dev"/> rests at 0 and moves one way: a slider, an
        /// analog key, a VR controller's trigger or grip, a Bliss-Box port's
        /// pressure axis or analog trigger, or axis 2 or 5 of an SDL gamepad
        /// (its triggers) that is not forced into raw joystick mode. Every
        /// other axis rests at the middle of its range. The #443 rule, shared
        /// with the recorders, which take the device they already hold.</summary>
        internal static bool AxisRestsAtZero(string descriptor, UserDevice dev)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string canonical = SourceCoercion.ResolveGamepadAlias(descriptor) ?? descriptor.Trim();
            if (canonical.StartsWith("Slider ", System.StringComparison.Ordinal)) return true;
            if (SourceCoercion.IsAnalogKeyDescriptor(canonical)) return true;
            return CanonicalAxisRestsAtZero(canonical, descriptor, dev);
        }

        /// <summary>The end that the axis or slider <paramref name="descriptor"/>
        /// names on the device rests at, for a layer that is saved now
        /// (ShiftActivator.AxisRest) or a macro's axis that is picked now: -1
        /// the low one, 1 the high one, 0 neither. Nothing says where a
        /// wheel's pedal or a flight stick's throttle rests, so it is the end
        /// the axis is at, within a tenth of its range. An axis with a rest
        /// PadForge can name goes by that one. Null while the device is
        /// away.</summary>
        internal static int? EndAxisRestsAt(string descriptor, string deviceGuid)
        {
            if (string.IsNullOrEmpty(descriptor) || string.IsNullOrEmpty(deviceGuid)) return 0;
            var dev = LookupUserDevice(deviceGuid);
            var state = dev != null && dev.IsOnline ? dev.InputState : null;
            if (state == null) return null;
            string canonical = SourceCoercion.ResolveGamepadAlias(descriptor) ?? descriptor.Trim();
            bool slider = canonical.StartsWith("Slider ", System.StringComparison.Ordinal);
            if (!slider && (!canonical.StartsWith("Axis ", System.StringComparison.Ordinal)
                || CanonicalAxisRestsAtZero(canonical, descriptor, dev))) return 0;
            if (!int.TryParse(canonical.AsSpan(slider ? 7 : 5), out int index) || index < 0
                || index >= (slider ? CustomInputState.MaxSliders : CustomInputState.MaxAxis)) return 0;
            return EndAxisRestsAt(dev, slider ? ProgramAxis.FirstSlider + index : index,
                slider ? state.Sliders[index] : state.Axis[index]);
        }

        /// <summary>The same for an axis by the index a macro step stores, from
        /// <paramref name="value"/>, what it read before it was moved.</summary>
        internal static int EndAxisRestsAt(UserDevice dev, int index, int value)
        {
            string name = AxisNameOf(index);
            if (name == null || (index < ProgramAxis.FirstSlider && CanonicalAxisRestsAtZero(name, name, dev))) return 0;
            value = PadForge.Services.Automation.AutomationDevices.RestOf(dev, index) ?? value;
            return value <= 6553 ? -1 : value >= 58982 ? 1 : 0;
        }

        /// <summary>The text an activation input or an Only While stores for
        /// an input picked from a list, so that it is held while the input is
        /// pressed and not while it rests. A stick is pressed on its upper
        /// half ("H"). A pedal that rests at the high end is pressed on its
        /// way down ("I"). A button, a trigger, a mouse's axis and everything
        /// that reads as on or off by itself keep their name.</summary>
        internal static string PressPick(string descriptor, string deviceGuid)
        {
            if (string.IsNullOrEmpty(descriptor)) return "";
            string canonical = SourceCoercion.ResolveGamepadAlias(descriptor) ?? descriptor.Trim();
            bool slider = canonical.StartsWith("Slider ", System.StringComparison.Ordinal);
            if (!slider && !canonical.StartsWith("Axis ", System.StringComparison.Ordinal)) return descriptor;
            var dev = LookupUserDevice(deviceGuid);
            if (dev?.IsMouse == true) return descriptor;
            int? end = EndAxisRestsAt(descriptor, deviceGuid);
            if (end == 1) return "I" + descriptor;
            return end == -1 || slider || AxisRestsAtZero(descriptor, dev) ? descriptor : "H" + descriptor;
        }

        private static bool CanonicalAxisRestsAtZero(string canonical, string descriptor, UserDevice dev)
        {
            if (dev != null && dev.CapType == InputDeviceType.VrController)
                return canonical == "Axis " + PadForge.Common.Input.OpenXrHandDevice.AxisTrigger
                    || canonical == "Axis " + PadForge.Common.Input.OpenXrHandDevice.AxisSqueeze;

            // A Bliss-Box port's DualShock 2 pressure axes and the analog
            // triggers of the controller in it (#469) rest at 0 and travel
            // one way. Read raw, the port is a joystick.
            if (dev != null && canonical.StartsWith("Axis ", System.StringComparison.Ordinal)
                && int.TryParse(canonical.AsSpan(5), out int axis)
                && PadForge.Common.Input.BlissBoxRuntime.RestsAtZero(dev, axis))
                return true;

            if (canonical != "Axis 2" && canonical != "Axis 5") return false;
            if (SourceCoercion.IsGamepadAliasDescriptor(descriptor)) return true;
            return dev != null && dev.CapType == InputDeviceType.Gamepad && !dev.ForceRawJoystickMode;
        }

        // Reuses the Engine's button-like reader without going through the
        // managed-cast SourceCoercion wrapper (we already know the activator
        // is button-class). slotIndex keys the slot-scoped families (menu
        // fires, per-(device, slot) tuning) and DeviceGuid keys the
        // per-device ones, so both are required. The previous note here
        // said "legacy utility callers keep the 0 default", and that was no
        // longer true: all seven call sites pass both keys, so the defaults
        // were dead. See the twin above for why a 0 default in particular
        // was worth removing rather than leaving.
        private static bool SourceKindRuntimeReadButtonLikeBool(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
            => SourceEvaluator.EvaluateForButtonTarget(
                state,
                SyntheticDirect(descriptor, deviceGuid),
                50, slotIndex, "", 0, null, 0);

        // ─────────────────────────────────────────────
        //  Issue #61 multi-source / shift Phase 1c-2
        //  MappingSet-based descriptor reader
        //
        //  Replaces the per-PadSetting-field descriptor reads in the
        //  legacy <see cref="MapInputToGamepad"/>. Operates per device:
        //  for a given device GUID, walks every Base-layer row in the
        //  slot's <see cref="MappingSet"/> and evaluates only the
        //  sources that point to this device. Step 4's per-slot OR /
        //  MaxAbs combine across devices is preserved, so single-device
        //  rows produce bit-identical output to the legacy path.
        //
        //  Cross-device sources within a single row land correctly only
        //  when this method runs on the device that contributes the
        //  source — e.g. a `Sum` row pulling from Wheel + Pedal will
        //  see the wheel's sum on the wheel's pass and the pedal's sum
        //  on the pedal's pass; Step 4 then MaxAbs combines, which is
        //  not equal to a true cross-device Sum. Phase 2's UI prevents
        //  cross-device multi-source rows until a per-VC evaluator
        //  lands; today's migration only emits same-device sources, so
        //  this Phase 1c-2 path is bit-identical to the legacy path on
        //  every existing config.
        // ─────────────────────────────────────────────

        /// <summary>
        /// Walks <see cref="MappingSet.Rows"/> and writes the per-row
        /// combined output into the appropriate field of <paramref name="gp"/>.
        /// Only sources matching <paramref name="thisDeviceGuid"/> (or whose
        /// <see cref="MappingSource.DeviceGuid"/> is empty, meaning "first
        /// available device") contribute on this pass.
        /// </summary>
        private static void ApplyMappingSetToGamepad(
            CustomInputState state,
            MappingSet mappingSet,
            string thisDeviceGuid,
            int globalAxisToButtonThreshold,
            int slotIndex,
            ref Gamepad gp)
        {
            if (state == null || mappingSet == null) return;
            // Snapshot Rows once. The save path appends to the live list on
            // the UI thread (Rows.Add inside
            // PushUiExtraSourcesIntoSlotMappingSets), which previously
            // produced spurious "Error mapping device {guid}" errors when
            // a save raced the polling-thread iteration here. Every writer
            // that removes rows from a live set or rewrites a live row's
            // sources builds a new list and swaps it in by reference, so a
            // reader that captured a list keeps a complete one. (The load's
            // SanitizeMappingSet edits in place a set it has not published
            // yet.) The snapshot is an array of MappingRow references, and
            // per-row Sources are read through SnapshotSources or a captured
            // local.
            var rowsSnapshot = SnapshotRows(mappingSet, out int rowsSnapshotCount);
            if (rowsSnapshotCount == 0) return;

            var runtime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex]
                : null;
            double dt = (slotIndex >= 0 && slotIndex < _lastEvalTime.Length)
                ? CurrentFrameDelta(slotIndex)
                : 0;

            // Reusable per-row buffers. Step 3 runs in a single thread
            // (the polling thread), so static reuse is safe and zero-alloc.
            var axisContribs = _msAxisBuf ??= new List<float>(8);
            var boolContribs = _msBoolBuf ??= new List<bool>(8);

            // Resolve the active shift layer for this slot/device.
            //
            // Default semantics: REPLACE. When a non-Base layer is active,
            // ONLY rows on that layer fire — Base rows are entirely
            // suppressed. Targets the layer doesn't map output zero/false.
            //
            // Opt-in fallthrough: the engaged activator's
            // <see cref="ShiftActivator.InheritUnmapped"/> = true switches
            // to overlay-with-fallthrough — Base rows fall through for any
            // target the active layer doesn't cover. The per-row
            // NoInherit flag then selectively blocks fallthrough for
            // individual targets on inheritance-enabled layers.
            string activeMask = ResolveActiveLayerMask(slotIndex, mappingSet, state, thisDeviceGuid);
            NoteLayerVersion(slotIndex);
            bool inheritUnmapped = false;
            if (activeMask != "Base" && mappingSet?.ShiftActivators != null)
            {
                foreach (var a in mappingSet.ShiftActivators)
                {
                    if (a == null) continue;
                    if (!string.Equals(a.LayerMask, activeMask, System.StringComparison.Ordinal)) continue;
                    inheritUnmapped = a.InheritUnmapped;
                    break;
                }
            }
            HashSet<string> shiftCoveredTargets = null;
            if (activeMask != "Base" && inheritUnmapped)
            {
                shiftCoveredTargets = _shiftCoveredTargetsBuf ??= new HashSet<string>(System.StringComparer.Ordinal);
                shiftCoveredTargets.Clear();
            }
            if (shiftCoveredTargets != null)
            {
                for (int i = 0; i < rowsSnapshotCount; i++)
                {
                    var r = rowsSnapshot[i];
                    if (r == null) continue;
                    if (!string.Equals(r.LayerMask, activeMask, System.StringComparison.Ordinal))
                        continue;
                    // A matching-layer row blocks Base fallthrough when it
                    // has at least one source (real override) OR when it's
                    // an explicit NoInherit declaration. Rows with zero
                    // sources and NoInherit=false are transparent so the
                    // user can author an "intentionally inherit" row
                    // without writing source data.
                    bool hasSources = r.Sources != null && r.Sources.Count > 0;
                    if (hasSources || r.NoInherit)
                        shiftCoveredTargets.Add(r.Target ?? "");
                }
            }

            for (int rowIdx = 0; rowIdx < rowsSnapshotCount; rowIdx++)
            {
                var row = rowsSnapshot[rowIdx];
                if (row == null) continue;
                if (string.IsNullOrEmpty(row.Target)) continue;
                // The Motion Pitch, Yaw and Roll rows (#475) drive the slot's
                // simulated motion, not a gamepad field. The motion pass in
                // UpdateOutputStates reads them.
                if (MappingSetMigrator.IsMotionAxisTarget(row.Target)) continue;
                // The button pressure rows (discussion #476) are not gamepad
                // fields either. They set how hard a button is pressed, and
                // the pressure pass in UpdateOutputStates reads them.
                if (MappingSetMigrator.IsPressureTarget(row.Target)) continue;

                // Layer-row picking. Default = replace: when active mask is
                // non-Base, only that layer's rows fire (Base entirely
                // suppressed). Opt-in = inheritUnmapped: Base rows fall
                // through for targets the active layer doesn't cover.
                string rowLayer = row.LayerMask ?? "Base";
                if (activeMask == "Base")
                {
                    // Base layer active: only Base rows fire.
                    if (rowLayer != "Base") continue;
                }
                else
                {
                    if (rowLayer == "Base")
                    {
                        // Non-Base active.  Default = replace, so Base is
                        // dropped entirely. With inheritUnmapped, Base falls
                        // through for any target the active layer doesn't
                        // cover (cover = matching-mask row with sources or
                        // explicit NoInherit).
                        if (!inheritUnmapped) continue;
                        if (shiftCoveredTargets.Contains(row.Target)) continue;
                    }
                    else if (rowLayer != activeMask)
                    {
                        // Some other shift layer (Shift1 vs Shift2 etc).
                        // Skip on this pass.
                        continue;
                    }
                    else
                    {
                        // Matching-mask row with zero sources is transparent
                        // — when inheritance is on, Base falls through;
                        // when off (replace), the target stays zero/false.
                        bool hasSources = row.Sources != null && row.Sources.Count > 0;
                        if (!hasSources) continue;
                    }
                }

                var kind = TargetKindResolver.Resolve(row.Target);

                // Combined-DPad legacy target: one POV descriptor that
                // expands to all four DPad directions. Evaluated specially
                // because the gamepad write touches four bits, not one.
                if (string.Equals(row.Target, "DPad", System.StringComparison.Ordinal))
                {
                    EvaluateCombinedDpad(state, row, thisDeviceGuid, slotIndex, ref gp);
                    continue;
                }

                axisContribs.Clear();
                boolContribs.Clear();

                // Multi-source rows take the cross-device single-eval
                // path regardless of CombineMode. Per-device-pass mode
                // would only see this device's filtered sources and
                // CombineHelper would apply the user's combine to that
                // one-element list — which makes Sum / Average / AND /
                // XOR degenerate to the single value, with Step 4's
                // OR / MaxAbs re-merge taking over and silently
                // overriding the user's choice. Single-source rows
                // are fine on the per-device-pass path because Step
                // 4's re-merge is a no-op for a value that only one
                // pass produced.
                // Count of contributing (non-row-modifier) sources. Row
                // modifiers (InvertOnHold) don't enter the combine and
                // don't count toward "multi-source" since they're
                // transparent to the user's chosen combine mode.
                int contribCount = 0;
                // Capture the list reference once. The save path publishes a
                // rebuilt Sources list by reference assignment, so a loop that
                // re-reads the property could pair one list's Count with the
                // other's indexer and throw on the poll thread.
                var rowSources = row.Sources;
                if (rowSources != null)
                {
                    for (int si = 0; si < rowSources.Count; si++)
                        if (!IsRowModifierSource(rowSources[si])) contribCount++;
                }
                bool isMultiSource = contribCount > 1;
                HashSet<string> multiDone = (isMultiSource && slotIndex >= 0
                    && slotIndex < _multiSourceEvaluatedTargetsBySlot.Length)
                    ? _multiSourceEvaluatedTargetsBySlot[slotIndex] : null;
                if (isMultiSource && multiDone != null && multiDone.Contains(row.Target))
                    continue;
                bool isCustom = row.CombineMode == "Custom";

                if (kind == TargetKind.Button || kind == TargetKind.PovDirection)
                {
                    if (isMultiSource)
                    {
                        var positional = BuildCustomContribsForButton(
                            row, slotIndex, globalAxisToButtonThreshold, dt, state, thisDeviceGuid);
                        if (positional.Count == 0) continue;
                        bool combined;
                        if (isCustom)
                        {
                            combined = EvaluateCustomBoolean(row, positional);
                        }
                        else
                        {
                            var bools = _contribBoolBuf ??= new List<bool>(8);
                            bools.Clear();
                            for (int bi = 0; bi < positional.Count; bi++) bools.Add(positional[bi] > 0.5f);
                            combined = CombineHelper.CombineButton(row.CombineMode, bools);
                        }
                        if (combined) StampLayerActivity(slotIndex, row);
                        WriteBoolTarget(row.Target, combined, ref gp);
                        multiDone?.Add(row.Target);
                        continue;
                    }
                    for (int i = 0; i < rowSources.Count; i++)
                    {
                        var src = rowSources[i];
                        if (IsRowModifierSource(src)) continue;
                        if (!SourceMatchesDevice(src, thisDeviceGuid, slotIndex, state)) continue;
                        if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false)) continue;
                        boolContribs.Add(SourceEvaluator.EvaluateForButtonTarget(
                            state, src, globalAxisToButtonThreshold,
                            slotIndex, row.Target, i, runtime, dt,
                            evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask));
                    }
                    if (boolContribs.Count == 0) continue;
                    bool singlePressed = CombineHelper.CombineButton(row.CombineMode, boolContribs);
                    if (singlePressed) StampLayerActivity(slotIndex, row);
                    WriteBoolTarget(row.Target, singlePressed, ref gp);
                }
                else if (kind == TargetKind.BipolarAxis)
                {
                    SourceCoercion.PassedEasyAim = false;
                    if (isMultiSource)
                    {
                        // Read before the sources: From the Game's Force on a
                        // travel source works in the sign the row's value
                        // reaches the axis with.
                        bool invertHeldMulti = IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, slotWide: true);
                        var positional = BuildCustomContribsForBipolarAxis(row, slotIndex, dt, state, thisDeviceGuid,
                            GamepadAxisRowSign(row.Target, invertHeldMulti));
                        if (positional.Count == 0) continue;
                        float combined = isCustom
                            ? ClampBipolar(EvaluateCustomFloat(row, positional))
                            : ClampBipolar(CombineHelper.CombineAxis(row.CombineMode, positional));
                        if (invertHeldMulti) combined = -combined;
                        if (System.Math.Abs(combined) > 0.10f) StampLayerActivity(slotIndex, row);
                        WriteBipolarAxisTarget(row.Target, combined, ref gp);
                        if (SourceCoercion.PassedEasyAim)
                            NoteStickWithoutGyro(state, row, thisDeviceGuid, slotIndex, dt, GamepadAxisRowSign(row.Target, invertHeldMulti), invertHeldMulti);
                        multiDone?.Add(row.Target);
                        continue;
                    }
                    bool invertHeld = IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, RowValueIgnoresThePass(row));
                    double rowSign = GamepadAxisRowSign(row.Target, invertHeld);
                    for (int i = 0; i < rowSources.Count; i++)
                    {
                        var src = rowSources[i];
                        if (IsRowModifierSource(src)) continue;
                        if (!SourceMatchesDevice(src, thisDeviceGuid, slotIndex, state, stickRead: true)) continue;
                        if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true)) continue;
                        axisContribs.Add(SourceEvaluator.EvaluateForBipolarAxisTarget(
                            state, src, slotIndex, row.Target, i, runtime, dt,
                            evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask, rowSign: rowSign));
                    }
                    if (axisContribs.Count == 0) continue;
                    float combinedSingle = ClampBipolar(CombineHelper.CombineAxis(row.CombineMode, axisContribs));
                    if (invertHeld) combinedSingle = -combinedSingle;
                    if (System.Math.Abs(combinedSingle) > 0.10f) StampLayerActivity(slotIndex, row);
                    WriteBipolarAxisTarget(row.Target, combinedSingle, ref gp);
                    if (SourceCoercion.PassedEasyAim) NoteStickWithoutGyro(state, row, thisDeviceGuid, slotIndex, dt, rowSign, invertHeld);
                }
                else if (kind == TargetKind.Trigger)
                {
                    if (isMultiSource)
                    {
                        float combined;
                        if (row.CombineMode == "StickTrim")
                        {
                            // Stateful combine (#155): walks row.Sources
                            // itself (the trim axis needs its signed value,
                            // which positional trigger contribs fold away).
                            combined = ClampUnipolar(EvaluateStickTrim(row, slotIndex, dt, state, thisDeviceGuid));
                        }
                        else
                        {
                            var positional = BuildCustomContribsForTrigger(row, slotIndex, dt, state, thisDeviceGuid);
                            if (positional.Count == 0) continue;
                            combined = isCustom
                                ? ClampUnipolar(EvaluateCustomFloat(row, positional))
                                : ClampUnipolar(CombineHelper.CombineAxis(row.CombineMode, positional));
                        }
                        if (IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, slotWide: true)) combined = 1f - combined;
                        if (combined > 0.05f) StampLayerActivity(slotIndex, row);
                        WriteTriggerTarget(row.Target, combined, ref gp);
                        multiDone?.Add(row.Target);
                        continue;
                    }
                    for (int i = 0; i < rowSources.Count; i++)
                    {
                        var src = rowSources[i];
                        if (IsRowModifierSource(src)) continue;
                        if (!SourceMatchesDevice(src, thisDeviceGuid, slotIndex, state)) continue;
                        if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false)) continue;
                        axisContribs.Add(SourceEvaluator.EvaluateForTriggerTarget(
                            state, src, slotIndex, row.Target, i, runtime, dt,
                            evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask));
                    }
                    if (axisContribs.Count == 0) continue;
                    float combinedTrig = ClampUnipolar(CombineHelper.CombineAxis(row.CombineMode, axisContribs));
                    if (IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, RowValueIgnoresThePass(row))) combinedTrig = 1f - combinedTrig;
                    if (combinedTrig > 0.05f) StampLayerActivity(slotIndex, row);
                    WriteTriggerTarget(row.Target, combinedTrig, ref gp);
                }
            }

            // DC20: a menu commit made by leaving a layer reads the rows that
            // layer reads, for the committed cell alone. After the loop, so it
            // merges into whatever the engaged layer's rows wrote.
            ApplyLayerExitCommitRows(state, mappingSet, rowsSnapshot, rowsSnapshotCount, activeMask,
                thisDeviceGuid, globalAxisToButtonThreshold, slotIndex, ref gp);
        }

        /// <summary>True when any source on this row has Kind=InvertOnHold
        /// and its ParamModifier button is currently pressed. The
        /// InvertOnHold source kind acts as a row-level modifier — the
        /// source itself contributes nothing to the combine (see
        /// <see cref="IsRowModifierSource"/>); only its ParamModifier
        /// affects the row by sign-flipping the post-combine output.
        ///
        /// <para>The modifier is read on the controller it names
        /// (SourceKindRuntime.KeyDevice: its own, or the source's for a key
        /// saved before keys carried one). An "(Any Device)" modifier reads
        /// the device currently processing the row, or the whole slot on a
        /// row whose value is the same on every pass. Multiple InvertOnHold
        /// sources on one row OR together: any held modifier triggers the
        /// flip.</para></summary>
        private static bool IsInvertOnHoldActive(MappingRow row, CustomInputState fallbackState, string fallbackDeviceGuid, int slotIndex,
            bool slotWide = false)
        {
            // Capture once: the save path publishes a rebuilt list by
            // reference assignment, so re-reading the property could pair
            // one list's Count with the other's indexer on the poll thread.
            var srcs = row?.Sources;
            if (srcs == null) return false;
            for (int i = 0; i < srcs.Count; i++)
            {
                var src = srcs[i];
                if (src == null) continue;
                if (!string.Equals(src.Kind ?? "Direct", "InvertOnHold", System.StringComparison.Ordinal))
                    continue;
                if (string.IsNullOrEmpty(src.ParamModifier)) continue;
                string modifier = SplitHalf(src.ParamModifier).Input;
                string modDev = SourceKindRuntime.KeyDevice(src.ParamModifierDeviceGuid, src);
                // A row whose value is the same on every pass (slotWide) reads
                // an "(Any Device)" modifier across the slot. Read on the pass
                // device alone, it saw only whichever device's pass computed
                // the row, so a press on another controller never inverted it.
                if (slotWide && modDev.Length == 0)
                {
                    if (AnyDeviceModifierHeld(src, fallbackState, fallbackDeviceGuid, slotIndex)) return true;
                    continue;
                }
                // (#431) The pass device stands in for an empty guid only
                // when it answers the wildcard at all. A menu cell modifier on
                // a slot no device answers for is read by the slot's Web Menus
                // phone (#471), whichever pass is running, since a row read
                // once per frame runs on one pass only.
                string modifierDeviceGuid = modDev.Length == 0 ? fallbackDeviceGuid : modDev;
                CustomInputState phoneModifierState = null;
                if (modDev.Length == 0 && !AnswersAnyDevice(fallbackDeviceGuid)
                    && !TryPhoneForMenuCell(modifier, slotIndex, out phoneModifierState, out modifierDeviceGuid))
                    continue;
                // The modifier takes the full Direct read, so a stick ring or
                // an axis reads a device's missing axes, held at 0, as pushed
                // all the way: an "(Any Device)" ring modifier read a keyboard
                // as held. The pass device answers only with the axes the
                // modifier reads (#431).
                if (phoneModifierState == null && modDev.Length == 0
                    && !HasAxesFor(LookupUserDevice(fallbackDeviceGuid), modifier, fallbackState))
                    continue;
                // One rule holds an activator's input back from every reader
                // in a row. With "Also Fire Activator's Own Mapping"
                // (PostponeMapping) off, the press only changes the layer: a
                // Direct source on the input reads released, an Invert on
                // Hold modifier on it inverts nothing (here), and an Up or
                // Down key on it reads released (SourceKindRuntime.ReadKeyOn,
                // through KeyHeldBack). With the option on, all three fire. A
                // trigger a consuming macro eats is held back from all three
                // the same way.
                if (IsSourceSuppressedPostpone(slotIndex, modifierDeviceGuid, modifier))
                    continue;
                // A pinned modifier whose device is offline reads RELEASED.
                // Falling back to the pass device's state let an absent
                // device borrow whatever button shared that descriptor on the
                // device being processed, and silently invert the row. It is
                // skipped rather than read against the all-rest state, which
                // is bool-like only: its zeroed axes read a ring or an
                // inverted axis as held, so unplugging the device engaged the
                // modifier.
                CustomInputState s;
                if (phoneModifierState != null) s = phoneModifierState;
                else if (modDev.Length == 0) s = fallbackState;
                else
                {
                    s = LookupDeviceState(modDev);
                    if (s == null) continue;
                }
                // Both keys ride along, same as all five sibling call sites.
                // Dropping them collapsed every stateful modifier family (IR
                // Offscreen's debounce store, the IR EMA keys, menu fires,
                // per-(device, slot) tuning) onto slot 0 and a shared
                // empty-string device key, so an InvertOnHold modifier on any
                // slot but 0 read another slot's state. Plain buttons are
                // stateless, which is why the common case never showed it.
                if (SourceKindRuntimeReadButtonLikeBool(s, src.ParamModifier, modifierDeviceGuid, slotIndex))
                    return true;
            }
            return false;
        }

        /// <summary>An "(Any Device)" InvertOnHold modifier read across the
        /// slot: held on any device that answers the wildcard and has the
        /// axes it reads, or on the slot's Web Menus phone (#471) when it is
        /// a menu cell. MotionRowInversionHeld's OR, for a row read once per
        /// frame.</summary>
        private static bool AnyDeviceModifierHeld(MappingSource src, CustomInputState passState, string passDeviceGuid, int slotIndex)
        {
            string modifier = SplitHalf(src.ParamModifier).Input;
            var states = GetSlotDeviceStates(slotIndex, passState, passDeviceGuid, out var owners);
            for (int d = 0; d < states.Count; d++)
            {
                string owner = owners[d];
                if (!HasAxesFor(LookupUserDevice(owner), modifier, states[d])) continue;
                if (IsSourceSuppressedPostpone(slotIndex, owner, modifier)) continue;
                if (SourceKindRuntimeReadButtonLikeBool(states[d], src.ParamModifier, owner, slotIndex)) return true;
            }
            return TryPhoneForMenuCell(src.ParamModifier, slotIndex, out var phoneState, out string phoneGuid)
                && !IsSourceSuppressedPostpone(slotIndex, phoneGuid, src.ParamModifier)
                && SourceKindRuntimeReadButtonLikeBool(phoneState, src.ParamModifier, phoneGuid, slotIndex);
        }

        // The slot's devices for an "(Any Device)" key. A buffer of its own:
        // KeyHeld runs inside the multi-source builders' walks over the one
        // GetSlotDeviceStates hands out.
        [System.ThreadStatic] private static List<string> _keySpanGuidsBuf;

        /// <summary>The app's <see cref="SourceCoercion.KeyHeldProvider"/>: an
        /// Up or Down key of an Incremental or Ramp source read on the
        /// controller it names. A device guid reads that device while it is
        /// online, through its placement. An empty guid reads every device on
        /// the slot that answers "(Any Device)" and has the inputs the key
        /// reads, the span <see cref="AnyDeviceModifierHeld"/> reads. A menu
        /// cell there reads as the slot's, the empty guid
        /// <see cref="ActivatorLegGuid"/> gives an "(Any Device)" activator's
        /// cell, so a menu scoped to any controller answers, a Web Menus
        /// phone's included.</summary>
        internal static bool KeyHeld(string keyDeviceGuid, string descriptor, int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(descriptor)) return false;
            if (!string.IsNullOrEmpty(keyDeviceGuid))
            {
                var dev = LookupUserDevice(keyDeviceGuid);
                // Online only, the rule LookupDeviceState keeps: a failed read
                // marks a device offline without clearing its state.
                var state = dev != null && dev.IsOnline ? dev.InputState : null;
                if (state == null) return false;
                using var placement = SourceCoercion.UsePlacement(PlacementOf(dev));
                return SourceKindRuntime.ReadKeyOn(state, descriptor, keyDeviceGuid, slotIndex);
            }
            if (SourceCoercion.IsMenuItemDescriptor(descriptor))
                return SourceKindRuntime.ReadKeyOn(OfflinePinnedRestState, descriptor, "", slotIndex);
            var settings = SettingsManager.UserSettings;
            if (slotIndex < 0 || settings?.Items == null) return false;
            var guids = _keySpanGuidsBuf ??= new List<string>(4);
            guids.Clear();
            // GetSlotDeviceStates's lock order: the guids under
            // UserSettings.SyncRoot, the devices after it is released.
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us != null && us.MapTo == slotIndex) guids.Add(us.InstanceGuidString);
                }
            }
            for (int i = 0; i < guids.Count; i++)
            {
                string g = guids[i];
                // (#431) A device that never answers the wildcard stays out.
                if (!AnswersAnyDevice(g)) continue;
                var dev = LookupUserDevice(g);
                var state = dev != null && dev.IsOnline ? dev.InputState : null;
                if (state == null || !HasAxesFor(dev, descriptor, state)) continue;
                using var placement = SourceCoercion.UsePlacement(PlacementOf(dev));
                if (SourceKindRuntime.ReadKeyOn(state, descriptor, g, slotIndex)) return true;
            }
            return false;
        }

        // The source an activation input reads as, changed for each read.
        // The button read never keeps it.
        [System.ThreadStatic] private static MappingSource _activationRead;

        // The slot's devices for an "(Any Device)" activation input. A buffer
        // of its own: a chord's second input is read inside the activators'
        // walk over the slot's devices.
        [System.ThreadStatic] private static List<string> _activationSpanGuidsBuf;

        /// <summary>The app's <see cref="SourceCoercion.ButtonHeldProvider"/>:
        /// an activation input (the gyro's Activation Button, Trigger
        /// Routing's Activator, the audio's Engage Input, the mouse gestures'
        /// Custom Input) read as pressed, on the half and in the direction its
        /// prefix names (<see cref="PressPick"/>). A device guid reads that
        /// device while it is online, and an empty one every device of the
        /// slot (<see cref="AnyDeviceHolds"/>). No input at all is no
        /// condition.</summary>
        internal static bool ActivationHeld(string deviceGuid, string descriptor, int slotIndex)
        {
            if (string.IsNullOrEmpty(descriptor)) return true;
            if (string.IsNullOrEmpty(deviceGuid)) return AnyDeviceHolds(descriptor, slotIndex);
            var dev = LookupUserDevice(deviceGuid);
            // Online only, the rule LookupDeviceState keeps: a failed read
            // marks a device offline without clearing its state.
            var state = dev != null && dev.IsOnline ? dev.InputState : null;
            return state != null && HoldsPress(dev, state, descriptor, deviceGuid, slotIndex);
        }

        /// <summary>The text that Trigger Routing, the audio and the mouse
        /// gestures read a stored activation input by, taken with their
        /// settings. 7.0.0 stored a stick of "(Any Device)" without its letter
        /// and never held it there. It gets the letter that a pick stores now
        /// (<see cref="PressPick"/>), since a stick at rest holds a whole
        /// axis. The gyro does not ask here: it read such a stick whole in
        /// 7.0.0, and goes on so until the stick is picked again. A number
        /// without a device can be a trigger's, so it stays as
        /// written.</summary>
        internal static string AnyDevicePress(string deviceGuid, string descriptor)
            => string.IsNullOrEmpty(deviceGuid) && SourceCoercion.IsGamepadAliasDescriptor(descriptor)
                ? PressPick(descriptor, "") : descriptor;

        /// <summary>An "(Any Device)" input read as pressed: held on any
        /// device of the slot that answers "(Any Device)" and has the inputs
        /// it reads, the span <see cref="KeyHeld"/> reads such a key across. A
        /// menu cell reads as the slot's.</summary>
        private static bool AnyDeviceHolds(string descriptor, int slotIndex)
        {
            if (SourceCoercion.IsMenuItemDescriptor(descriptor))
                return HoldsPress(null, OfflinePinnedRestState, descriptor, "", slotIndex);
            var settings = SettingsManager.UserSettings;
            if (slotIndex < 0 || settings?.Items == null) return false;
            var guids = _activationSpanGuidsBuf ??= new List<string>(4);
            guids.Clear();
            // GetSlotDeviceStates's lock order: the guids under
            // UserSettings.SyncRoot, the devices after it is released.
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us != null && us.MapTo == slotIndex) guids.Add(us.InstanceGuidString);
                }
            }
            string input = SourceCoercion.StripPrefixCached(descriptor, out _, out _);
            for (int i = 0; i < guids.Count; i++)
            {
                string g = guids[i];
                if (!AnswersAnyDevice(g)) continue;
                var dev = LookupUserDevice(g);
                var state = dev != null && dev.IsOnline ? dev.InputState : null;
                if (state != null && HasAxesFor(dev, input, state) && HoldsPress(dev, state, descriptor, g, slotIndex)) return true;
            }
            return false;
        }

        /// <summary>One device's read of an activation input. A mouse's wheel
        /// moves its axis by less than half its half in one notch, so a half
        /// of it answers at the recorder's percent.</summary>
        private static bool HoldsPress(UserDevice dev, CustomInputState state, string descriptor, string deviceGuid, int slotIndex)
        {
            var read = _activationRead ??= new MappingSource { Kind = "Direct" };
            read.Descriptor = SourceCoercion.StripPrefixCached(descriptor, out bool invert, out bool half);
            read.Invert = invert;
            read.HalfAxis = half;
            bool wheel = half && dev?.IsMouse == true && read.Descriptor == RecordedWheel.Descriptor;
            return SourceCoercion.EvaluateForButtonTarget(state, read,
                wheel ? RecordedWheel.Percent : 50, slotIndex, deviceGuid);
        }

        /// <summary>The app's <see cref="SourceCoercion.KeyHeldBackProvider"/>:
        /// true while <paramref name="descriptor"/>, read as an Up or Down key
        /// on <paramref name="deviceGuid"/>'s state, is held back from the
        /// mapping rows (<see cref="IsSourceSuppressedPostpone(int, string, string)"/>),
        /// which then read the key released. The test runs with no device's
        /// placement in force, as the row loops run it, so a "Gamepad ..." key
        /// meets an activator that names the same input under either
        /// name.</summary>
        internal static bool KeyHeldBack(int slotIndex, string deviceGuid, string descriptor)
        {
            using var placement = SourceCoercion.UsePlacement(null);
            return IsSourceSuppressedPostpone(slotIndex, deviceGuid, descriptor);
        }

        /// <summary>The app's <see cref="SourceCoercion.SlotStickDeflectionProvider"/>:
        /// the stick the Easy Aim gate of a slot looks at. Reads the slot's
        /// PRE-DEADZONE mapped stick (each device's, combined per axis by
        /// largest magnitude like Step 4), NOT the post-deadzone combined
        /// output: the requester's headline QoL is a gyro threshold BELOW
        /// the stick's own deadzone, so a micro-deflection activates gyro
        /// without moving the camera. Steam gates on physical deflection
        /// the same way. XInput frame: x&gt;0 right, x&lt;0 left, y&gt;0 up,
        /// y&lt;0 down (HMaestroVirtualController: ThumbLY +32767 = up). A
        /// raw stick and a VR stick are mapped with +Y down. A slot without
        /// that stick (Keyboard + Mouse, MIDI, a raw layout with fewer) looks
        /// at the one on its controllers. A gyro on the stick itself does not
        /// count (<see cref="NoteStickWithoutGyro"/>).</summary>
        internal (float x, float y)? SlotStickDeflection(int slotIndex, bool isLeft)
        {
            var settings = SettingsManager.UserSettings;
            if (slotIndex < 0 || slotIndex >= MaxPads || settings == null) return (0f, 0f);
            var type = SlotControllerTypes[slotIndex];
            bool raw = type is VirtualControllerType.Nintendo or VirtualControllerType.Extended;
            int xi = raw
                ? MacroAxisTargetToRawIndex(isLeft ? ViewModels.MacroAxisTarget.LeftStickX : ViewModels.MacroAxisTarget.RightStickX,
                    SlotCustomLayouts[slotIndex])
                : -1;
            if (type is VirtualControllerType.KeyboardMouse or VirtualControllerType.Midi || (raw && xi < 0))
                return ControllerStickDeflection(settings, slotIndex, isLeft);
            int x = 0, y = 0;
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us == null || us.MapTo != slotIndex) continue;
                    if (raw)
                    {
                        var axes = us.RawHidOutputState.HardwareAxes;
                        if (axes != null && xi + 1 < axes.Length) TakeLarger(ref x, ref y, axes[xi], -axes[xi + 1]);
                    }
                    else if (type == VirtualControllerType.Vr)
                    {
                        var vr = us.VrRawOutputState;
                        var hand = isLeft ? vr.Left : vr.Right;
                        TakeLarger(ref x, ref y, hand.StickX, -hand.StickY);
                    }
                    else
                    {
                        var rm = us.RawMappedState;
                        TakeLarger(ref x, ref y, isLeft ? rm.ThumbLX : rm.ThumbRX, isLeft ? rm.ThumbLY : rm.ThumbRY);
                    }
                }
            }
            int place = raw ? 4 + xi : isLeft ? 0 : 2;
            if (place + 1 < StickAxisPlaces)
            {
                ref var noteX = ref _stickWithoutGyro[slotIndex * StickAxisPlaces + place];
                ref var noteY = ref _stickWithoutGyro[slotIndex * StickAxisPlaces + place + 1];
                if (_stickTrimFrameSeq - noteX.Pass <= 1) x = noteX.Value;
                if (_stickTrimFrameSeq - noteY.Pass <= 1) y = -noteY.Value;
            }
            return (DeflectionOf(x), DeflectionOf(y));
        }

        /// <summary>What a stick's rows give without their gyro, by slot and
        /// place (<see cref="StickAxisPlace"/>), with a stick's +Y down, and
        /// the pass it was read on.</summary>
        private static readonly (long Pass, int Value)[] _stickWithoutGyro = NoPassYet();
        private const int StickAxisPlaces = 12;

        private static (long, int)[] NoPassYet()
        {
            var notes = new (long, int)[MaxPads * StickAxisPlaces];
            System.Array.Fill(notes, (-2L, 0));
            return notes;
        }

        /// <summary>The place of a stick's axis: left X and Y, right X and Y,
        /// then the axes of a raw layout. -1 for any other target.</summary>
        private static int StickAxisPlace(string target) => target switch
        {
            "LeftThumbAxisX" or VrLayout.LStickX => 0,
            "LeftThumbAxisY" or VrLayout.LStickY => 1,
            "RightThumbAxisX" or VrLayout.RStickX => 2,
            "RightThumbAxisY" or VrLayout.RStickY => 3,
            { Length: 8 } when target.StartsWith("RawAxis", System.StringComparison.Ordinal) && target[7] is >= '0' and <= '7'
                => 4 + target[7] - '0',
            _ => -1,
        };

        /// <summary>Easy Aim turns the gyro on while a stick is pushed, and the
        /// gyro often shares that stick. With the gyro's turn counted in, the
        /// gate stayed open after the stick was let go for as long as the turn
        /// went on. So a stick's row that an open gate let a gyro into is read
        /// again without it, and the gate looks at that. The second read hands
        /// over the pass's length, <paramref name="dt"/>, as the first did. A
        /// source that keeps time lets it pass once a frame and answers the
        /// same again, and one that steers by the mouse returns to the middle
        /// by the length of the last read.</summary>
        private static void NoteStickWithoutGyro(CustomInputState state, MappingRow row, string thisDeviceGuid,
            int slotIndex, double dt, double rowSign, bool inverted, bool stickX = false)
        {
            SourceCoercion.PassedEasyAim = false;
            int place = StickAxisPlace(row.Target);
            if (place < 0 || (uint)slotIndex >= MaxPads) return;
            float v = 0f;
            if (CountContributingSources(row) > 1)
            {
                using var noGyro = new SourceCoercion.GyroMouseLaneScope(true);
                var values = BuildCustomContribsForBipolarAxis(row, slotIndex, dt, state, thisDeviceGuid, rowSign, stickX);
                v = ClampBipolar(row.CombineMode == "Custom"
                    ? EvaluateCustomFloat(row, values)
                    : CombineHelper.CombineAxis(row.CombineMode, values));
                if (inverted) v = -v;
            }
            _stickWithoutGyro[slotIndex * StickAxisPlaces + place] = (_stickTrimFrameSeq, (int)(v * 32767f));
        }

        // The slot's devices for the Easy Aim gate. A buffer of its own: a
        // gyro row is read inside the walks over the other two.
        [System.ThreadStatic] private static List<string> _aimStickGuidsBuf;

        /// <summary>The stick on the slot's own controllers, the ones in SDL's
        /// gamepad layout that have it: a mouse's first two axes are its
        /// motion. Null when none has it.</summary>
        private static (float x, float y)? ControllerStickDeflection(SettingsCollection settings, int slotIndex, bool isLeft)
        {
            var guids = _aimStickGuidsBuf ??= new List<string>(4);
            guids.Clear();
            // GetSlotDeviceStates's lock order: the guids under
            // UserSettings.SyncRoot, the devices after it is released.
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us != null && us.MapTo == slotIndex) guids.Add(us.InstanceGuidString);
                }
            }
            int axis = isLeft ? 0 : 3, x = 0, y = 0;
            bool found = false;
            for (int i = 0; i < guids.Count; i++)
            {
                var dev = LookupUserDevice(guids[i]);
                var state = dev != null && dev.IsOnline ? dev.InputState : null;
                if (state == null || !SpeaksGamepadLayout(dev) || PlacementOf(dev) != null
                    || !(dev.HasAxis(axis) || PeerStickAxis(dev, axis))) continue;
                found = true;
                TakeLarger(ref x, ref y, state.Axis[axis] - 32768, 32767 - state.Axis[axis + 1]);
            }
            return found ? (DeflectionOf(x), DeflectionOf(y)) : null;
        }

        private static void TakeLarger(ref int x, ref int y, int sx, int sy)
        {
            if (System.Math.Abs(sx) > System.Math.Abs(x)) x = sx;
            if (System.Math.Abs(sy) > System.Math.Abs(y)) y = sy;
        }

        private static float DeflectionOf(int value) => (value - (float)short.MinValue) / 65535f * 2f - 1f;

        /// <summary>True when a row reads the same sources whichever device's
        /// pass evaluates it: every contributing source is pinned to a
        /// device, or reads only keys, which read the controllers they name
        /// (<see cref="SourceEvaluator.UsesUpDownKeys"/>). Its InvertOnHold
        /// modifier is then read across the slot
        /// (<see cref="IsInvertOnHoldActive"/>).</summary>
        private static bool RowValueIgnoresThePass(MappingRow row)
        {
            var srcs = row?.Sources;
            if (srcs == null) return false;
            bool any = false;
            for (int i = 0; i < srcs.Count; i++)
            {
                var s = srcs[i];
                if (s == null || IsRowModifierSource(s) || SourceEvaluator.IsUnmappedDirect(s)) continue;
                if (string.IsNullOrEmpty(s.DeviceGuid) && !SourceEvaluator.UsesUpDownKeys(s)) return false;
                any = true;
            }
            return any;
        }

        /// <summary>True for sources that act as row-level modifiers
        /// (currently only Kind=InvertOnHold). Skipped by the per-row
        /// contribution-building loops so they don't enter the combine,
        /// and they don't count toward the "is multi-source" check.</summary>
        private static bool IsRowModifierSource(MappingSource src)
            => src != null
            && string.Equals(src.Kind ?? "Direct", "InvertOnHold", System.StringComparison.Ordinal);

        /// <summary>Number of non-modifier (combine-contributing) sources
        /// on a row. Used by the per-target evaluators to drive the
        /// single-vs-multi-source dispatch.</summary>
        private static int CountContributingSources(MappingRow row)
        {
            // Capture once: the save path publishes a rebuilt list by
            // reference assignment, so re-reading the property could pair
            // one list's Count with the other's indexer on the poll thread.
            var srcs = row?.Sources;
            if (srcs == null) return 0;
            int n = 0;
            for (int i = 0; i < srcs.Count; i++)
                if (!IsRowModifierSource(srcs[i])) n++;
            return n;
        }

        /// <summary>First non-modifier source on a row, or <c>null</c>
        /// when every source is a row modifier (which makes the row
        /// effectively unmapped — the modifier has nothing to flip).</summary>
        private static MappingSource FirstContributingSource(MappingRow row)
        {
            // Capture once: the save path publishes a rebuilt list by
            // reference assignment, so re-reading the property could pair
            // one list's Count with the other's indexer on the poll thread.
            var srcs = row?.Sources;
            if (srcs == null) return null;
            for (int i = 0; i < srcs.Count; i++)
                if (!IsRowModifierSource(srcs[i])) return srcs[i];
            return null;
        }

        // ─── Per-row buffer reuse (single polling thread; static is safe) ──
        [System.ThreadStatic] private static List<float> _msAxisBuf;
        [System.ThreadStatic] private static List<bool> _msBoolBuf;

        // Per-row scratch for the Build*/multi-source paths. Reused across
        // the three Build helpers (each clears at entry); used sequentially
        // on the polling thread so one buffer per type is sufficient.
        [System.ThreadStatic] private static List<float> _contribFloatBuf;
        [System.ThreadStatic] private static List<bool> _contribBoolBuf;
        [System.ThreadStatic] private static List<CustomInputState> _slotDeviceStatesBuf;
        [System.ThreadStatic] private static List<string> _slotDeviceGuidsBuf;
        // The device each returned state belongs to, so a wildcard read can be
        // attributed to the device it actually came from. Passing the first
        // pass's guid for every device merged their per-(slot, device) tuning,
        // gesture and delta-tracker state onto one key.
        [System.ThreadStatic] private static List<string> _slotStateOwnerGuidsBuf;

        /// <summary>Online input states of every device assigned to a slot.
        /// A multi-source row is evaluated ONCE per slot (the
        /// <see cref="_multiSourceEvaluatedTargetsBySlot"/> de-dup), so an
        /// empty-guid ("any device") source inside it must be read across ALL
        /// of the slot's devices, not only the one device that happened to be
        /// evaluated first. Without this, a slot shared by two controllers
        /// dropped every multi-source row's input from whichever device was
        /// not first in the loop (owner report 2026-07-14: an imported profile
        /// OR-ing a paddle / touchpad-click with a face-button passthrough on a
        /// slot holding both a Steam Controller and an Xbox pad: the Xbox pad
        /// claimed the rows and read them from itself, so the Steam Controller's
        /// presses never fired). The single-source path never hit this because
        /// it evaluates per-device and Step 4 OR-merges across the slot.
        /// <para>Lock order: GUIDs are collected under UserSettings.SyncRoot,
        /// which is released before LookupDeviceState takes UserDevices.SyncRoot,
        /// so the documented UserDevices-before-UserSettings order is never
        /// inverted.</para>
        /// <para>Returns the shared ThreadStatic buffer; callers must consume it
        /// before the next call. Falls back to [currentState] when the slot has
        /// no enumerable devices (utility / preview callers pass slotIndex -1).</para></summary>
        private static List<CustomInputState> GetSlotDeviceStates(
            int slotIndex, CustomInputState currentState, string currentDeviceGuid,
            out List<string> ownerGuids)
        {
            var result = _slotDeviceStatesBuf ??= new List<CustomInputState>(4);
            result.Clear();
            var guids = _slotDeviceGuidsBuf ??= new List<string>(4);
            guids.Clear();
            // Parallel to the result, one entry per state actually returned.
            // The collection list above is pre-filter and its indexes do not
            // line up.
            var owners = _slotStateOwnerGuidsBuf ??= new List<string>(4);
            owners.Clear();
            ownerGuids = owners;
            var settings = SettingsManager.UserSettings;
            if (slotIndex >= 0 && settings?.Items != null)
            {
                lock (settings.SyncRoot)
                {
                    for (int i = 0; i < settings.Items.Count; i++)
                    {
                        var us = settings.Items[i];
                        if (us == null || us.MapTo != slotIndex) continue;
                        // Cached string (UserSetting memoizes it): the previous
                        // Guid.ToString() here allocated once per any-device row
                        // per assigned device per poll tick.
                        guids.Add(us.InstanceGuidString);
                    }
                }
            }
            for (int i = 0; i < guids.Count; i++)
            {
                var g = guids[i];
                // (#431) Rows that never answer the wildcard drop out of the
                // span. Named sources reach them through LookupDeviceState.
                if (!AnswersAnyDevice(g)) continue;
                var st = (currentDeviceGuid != null
                          && string.Equals(g, currentDeviceGuid, System.StringComparison.OrdinalIgnoreCase))
                    ? currentState : LookupDeviceState(g);
                if (st != null && !result.Contains(st)) { result.Add(st); owners.Add(g); }
            }
            if (result.Count == 0 && currentState != null && AnswersAnyDevice(currentDeviceGuid))
            {
                result.Add(currentState);
                owners.Add(currentDeviceGuid);
            }
            return result;
        }
        [System.ThreadStatic] private static List<float> _contribFlagsBuf;
        [System.ThreadStatic] private static List<float> _contribActiveBuf;
        [System.ThreadStatic] private static HashSet<string> _shiftCoveredTargetsBuf;
        // Pooled snapshot buffers + cached Base-row index. The KBM eval
        // calls FindBaseRowForTarget ~104×/slot/cycle; before caching, each
        // call allocated a MappingRow[] and linearly scanned. The dict
        // cache rebuilds when the set's row list, count or last row changes,
        // and every 250 ms. Same race tolerance as the prior SnapshotRows
        // and scan.
        [System.ThreadStatic] private static MappingRow[] _rowsSnapshotBuf;
        [System.ThreadStatic] private static MappingSource[] _sourcesSnapshotBuf;
        /// <summary>Per-MappingSet base-row index (weak-keyed so replaced
        /// sets collect). The prior single-entry thread-static cache
        /// thrashed a full rebuild per device pass whenever two or more
        /// non-gamepad slots interleaved in UserSettings order.</summary>
        private sealed class BaseRowCache
        {
            public int Count = -1;
            /// <summary>The row list this index was built from. A writer that
            /// removes rows from a set publishes a REBUILT list by reference
            /// assignment (device cleanup, a layer paste, clear or delete, a
            /// Nintendo slot's wire translation), so an equal-length
            /// republication changes this even when the count does not.
            /// Counting alone left the old rows cached forever.</summary>
            public List<MappingRow> BuiltFrom;
            /// <summary>The list's last row when the index was built. Rows are
            /// appended in place (the motion backfill, the grid push, a device
            /// paste), and a removal in place followed by an append keeps the
            /// count and the list while it changes the last row. Without this
            /// the index handed back the removed row. Device cleanup, the
            /// writer that removed rows in place, now swaps in a new list,
            /// which <see cref="BuiltFrom"/> catches, so this stays as the
            /// guard for an in-place writer added later.</summary>
            public MappingRow Last;
            /// <summary>When the index was last built, in TickCount64 ms. An
            /// in-place edit that changes none of the three keys, a retarget
            /// with no per-slot reset, is picked up within
            /// <see cref="BaseRowCacheRebuildMs"/>, the bound the pressure rows'
            /// rescan keeps.</summary>
            public long BuiltAtMs;
            public readonly Dictionary<string, MappingRow> Rows =
                new(64, System.StringComparer.Ordinal);
        }

        private const long BaseRowCacheRebuildMs = 250;

        /// <summary>The list's last row, or null when it is empty or shrinks
        /// under the read. Rows are appended to a published list in place
        /// and removed from it only by publishing a new one, so no writer
        /// shrinks the list in hand. Should one added later do so, a removal
        /// between the count and the indexer reads as a change.</summary>
        private static MappingRow LastRowOrNull(List<MappingRow> rows, int count)
        {
            if (count <= 0) return null;
            try { return count <= rows.Count ? rows[count - 1] : null; }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MappingSet, BaseRowCache>
            s_baseRowCaches = new();

        private static bool SourceMatchesDevice(MappingSource src, string thisDeviceGuid, int slotIndex,
            CustomInputState state, bool stickRead = false)
        {
            if (src == null) return false;
            // "any device" (#431), a phone's own menu cells (#471), and a key
            // source on a slot no device answers for (KeysStandIn).
            if (string.IsNullOrEmpty(src.DeviceGuid))
                return AnswersAnyDeviceRead(thisDeviceGuid, src, state, stickRead) || StandsInForAnyDevice(src, thisDeviceGuid, slotIndex, state, stickRead);
            return string.Equals(src.DeviceGuid, thisDeviceGuid, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Per-device trigger value (0-65535) for the Triggers group live preview.
        /// Evaluates only <paramref name="deviceGuid"/>'s own sources on the
        /// target row, so the preview reflects the selected device's own
        /// contribution even when that source is the secondary entry on a
        /// multi-source row.
        ///
        /// <para>Why this is separate from <c>RawMappedState</c>: a multi-source
        /// row is evaluated once per slot in <see cref="ApplyMappingSetToGamepad"/>
        /// (the <c>_multiSourceEvaluatedTargetsBySlot</c> de-dup), so its combined
        /// value lands on only the first-evaluated device's <c>RawMappedState</c>.
        /// Every other device's snapshot reads 0, which blanked the Triggers group
        /// preview whenever the selected device was a secondary source on a
        /// LeftTrigger/RightTrigger row. This re-evaluates per device instead.</para>
        ///
        /// <para>Runtime is passed null and dt 0 on purpose: Direct sources (the
        /// axis triggers this previews) evaluate statelessly, while Incremental /
        /// Ramped sources short-circuit to 0 (see
        /// <see cref="SourceEvaluator.EvaluateForTriggerTarget"/>) without ticking
        /// the live slot accumulators the polling thread owns, so calling this from
        /// the UI refresh can never double-advance them. The row walk is
        /// mutation-guarded, and the two suppression key sets this consults are
        /// published as immutable snapshots (see PublishKeySetIfChanged) rather
        /// than cleared and refilled in place, so reading them here cannot race
        /// the poll thread's rebuild. The held aim and the filters the polling
        /// thread owns are read and not stepped
        /// (SourceCoercion.PreviewReadScope). Safe to call off the polling
        /// thread.</para>
        /// </summary>
        internal static ushort EvaluatePerDeviceTriggerPreview(
            CustomInputState state, MappingSet mappingSet, string deviceGuid, string target, int slotIndex)
        {
            if (state == null || mappingSet == null) return 0;
            using var preview = new SourceCoercion.PreviewReadScope(true);
            try
            {
                var rows = mappingSet.Rows;
                if (rows == null) return 0;
                // The same effective row the runtime would pick. The walk was by
                // target alone, so the preview could show a Base row while a
                // shift layer was producing the output, or a shift row that is
                // not engaged when it precedes Base in the list. The engaged
                // read below is inspect-only (no activator state advances), so
                // this stays safe off the polling thread.
                string activeMask = GetEngagedLayerMask(slotIndex, mappingSet);
                for (int r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    // Capture once: the save path publishes a rebuilt Sources
                    // list by reference assignment, so re-reading the property
                    // could pair one list's Count with the other's indexer.
                    var rowSources = row?.Sources;
                    if (rowSources == null) continue;
                    if (!string.Equals(row.Target, target, System.StringComparison.Ordinal)) continue;
                    if (!PreviewRowIsEffective(mappingSet, row, activeMask, target)) continue;

                    if (string.Equals(row.CombineMode, "StickTrim", System.StringComparison.Ordinal))
                    {
                        // Stateful mode (#155): mirror the live output the
                        // polling thread computed this frame instead of
                        // re-deriving. A re-derive here would fold the trim
                        // stick's sign away and preview ~50% pull at rest.
                        // Read-only on the state entry, so still safe off
                        // the polling thread. Only while the row is truly
                        // multi-source: degraded to one source, the engine
                        // takes the single-source path and the state entry
                        // freezes, so the normal preview below is the
                        // accurate one.
                        int contributing = 0;
                        for (int ci = 0; ci < rowSources.Count; ci++)
                            if (rowSources[ci] != null && !IsRowModifierSource(rowSources[ci]))
                                contributing++;
                        if (contributing >= 2)
                        {
                            return _stickTrimStates.TryGetValue(
                                (slotIndex, row.Target ?? "", row.LayerMask ?? "Base"), out var trimSt)
                                ? (ushort)System.Math.Clamp((int)(trimSt.LastOutput * 65535f), 0, 65535)
                                : (ushort)0;
                        }
                    }

                    // A formula names its sources by the letter of their
                    // place, so on a formula row a source that is not this
                    // device's keeps its place, at rest, and the formula is
                    // read as the live row reads it. Combined as the
                    // strongest input, a formula row previewed a value the
                    // trigger never took. The live loop reads a formula only
                    // on a row with more than one source, and so does this.
                    bool isCustom = string.Equals(row.CombineMode, "Custom", System.StringComparison.Ordinal)
                        && CountContributingSources(row) > 1;
                    bool own = false;
                    List<float> contribs = null;
                    for (int i = 0; i < rowSources.Count; i++)
                    {
                        var src = rowSources[i];
                        if (IsRowModifierSource(src)) continue;
                        if (!SourceMatchesDevice(src, deviceGuid, slotIndex, state))
                        {
                            if (isCustom) (contribs ??= new List<float>(rowSources.Count)).Add(0f);
                            continue;
                        }
                        own = true;
                        // Preview truthfulness (audit 2026-07-25, C12): the
                        // live dispatch suppresses consumed/postponed
                        // sources, so the preview must too or the Pad page
                        // shows a trigger pulling while the press is eaten.
                        // Counted at rest in its place, as the live builder
                        // counts it (BuildCustomContribsForTrigger). Left out, it
                        // changed what an Average, a Min or a formula row
                        // previewed while an activator held one of its inputs.
                        if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false))
                        {
                            (contribs ??= new List<float>(rowSources.Count)).Add(0f);
                            continue;
                        }
                        (contribs ??= new List<float>(rowSources.Count)).Add(
                            SourceEvaluator.EvaluateForTriggerTarget(state, src, slotIndex, target, i, null, 0,
                                evaluatedDeviceGuid: deviceGuid));
                    }
                    if (!own || contribs == null || contribs.Count == 0) continue; // no source for this device on this row

                    float combined = ClampUnipolar(isCustom
                        ? EvaluateCustomFloat(row, contribs)
                        : CombineHelper.CombineAxis(row.CombineMode, contribs));
                    // The row's Invert on Hold modifier turns the pull over
                    // while it is held, here as on the trigger, read the way
                    // the live loop reads it for a row of one input and for
                    // a row of several. The preview showed the pull as it
                    // was.
                    if (IsInvertOnHoldActive(row, state, deviceGuid, slotIndex,
                            CountContributingSources(row) > 1 || RowValueIgnoresThePass(row)))
                        combined = 1f - combined;
                    return (ushort)System.Math.Clamp((int)(combined * 65535f), 0, 65535);
                }
            }
            catch
            {
                // Best-effort preview. A concurrent save-path mutation of Rows /
                // Sources resolves on the next frame; never throw into the UI update.
            }
            return 0;
        }

        /// <summary>
        /// One stick axis of one device, before tuning, for the live preview of
        /// the stick cards: the sticks' twin of
        /// <see cref="EvaluatePerDeviceTriggerPreview"/>, under the same rules.
        /// A row of one input has its value from the engine's own pass over this
        /// device (<paramref name="mapped"/>). A row of several is evaluated once
        /// for the slot and lands on one device's pass, so this device's share
        /// of it is evaluated here.
        /// </summary>
        /// <param name="mapped">The axis as the last pass left it on this
        /// device's <c>RawMappedState</c>.</param>
        internal static short EvaluatePerDeviceStickPreview(
            CustomInputState state, MappingSet mappingSet, string deviceGuid, string target, int slotIndex, short mapped)
        {
            if (state == null || mappingSet == null) return mapped;
            using var preview = new SourceCoercion.PreviewReadScope(true);
            try
            {
                var rows = mappingSet.Rows;
                if (rows == null) return mapped;
                string activeMask = GetEngagedLayerMask(slotIndex, mappingSet);
                for (int r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    var rowSources = row?.Sources; // captured once, as for the triggers
                    if (rowSources == null) continue;
                    if (!string.Equals(row.Target, target, System.StringComparison.Ordinal)) continue;
                    if (!PreviewRowIsEffective(mappingSet, row, activeMask, target)) continue;
                    if (CountContributingSources(row) <= 1) return mapped;

                    // The pairing, the places a formula reads by letter and a
                    // held-back source at rest are the live row's
                    // (BuildCustomContribsForBipolarAxis).
                    bool isCustom = string.Equals(row.CombineMode, "Custom", System.StringComparison.Ordinal);
                    bool paired = !(isCustom && row.SuppressBipolarPair) && rowSources.Count >= 2
                        && IsBipolarNegPair(rowSources[0], rowSources[1]);
                    bool invertHeld = IsInvertOnHoldActive(row, state, deviceGuid, slotIndex, slotWide: true);
                    double rowSign = GamepadAxisRowSign(target, invertHeld);
                    float Read(int place) => SourceEvaluator.EvaluateForBipolarAxisTarget(
                        state, rowSources[place], slotIndex, target, place, null, 0,
                        evaluatedDeviceGuid: deviceGuid, layer: row.LayerMask, rowSign: rowSign);

                    bool own = false;
                    var contribs = new List<float>(rowSources.Count);
                    for (int i = 0; i < rowSources.Count; i++)
                    {
                        if (paired && i == 1) continue;
                        var src = rowSources[i];
                        if (IsRowModifierSource(src)) continue;
                        if (!SourceMatchesDevice(src, deviceGuid, slotIndex, state, stickRead: true))
                        {
                            if (isCustom) contribs.Add(0f);
                            continue;
                        }
                        own = true;
                        if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                        {
                            contribs.Add(0f);
                            continue;
                        }
                        float value = Read(i);
                        if (paired && i == 0 && !IsSourceSuppressedPostpone(slotIndex, rowSources[1], stickRead: true))
                            value += Read(1);
                        contribs.Add(value);
                    }
                    if (!own) return 0; // the row takes nothing from this device

                    float combined = ClampBipolar(isCustom
                        ? EvaluateCustomFloat(row, contribs)
                        : CombineHelper.CombineAxis(row.CombineMode, contribs));
                    if (invertHeld) combined = -combined;
                    Gamepad axis = default;
                    WriteBipolarAxisTarget(target, combined, ref axis);
                    return target switch
                    {
                        "LeftThumbAxisX" => axis.ThumbLX,
                        "LeftThumbAxisY" => axis.ThumbLY,
                        "RightThumbAxisX" => axis.ThumbRX,
                        _ => axis.ThumbRY,
                    };
                }
            }
            catch
            {
                // Best-effort preview, as for the triggers.
            }
            return mapped;
        }

        /// <summary>Preview twin of the runtime's layer-row picking. Base
        /// active: Base rows only. A layer active: that layer's rows once they
        /// carry sources, and a Base row only when the engaged activator
        /// inherits unmapped targets and no matching-layer row covers this one.
        /// Kept beside the preview rather than shared with the row loop, which
        /// resolves coverage for every target at once.</summary>
        private static bool PreviewRowIsEffective(
            MappingSet mappingSet, MappingRow row, string activeMask, string target)
        {
            string rowLayer = row.LayerMask ?? "Base";
            if (string.Equals(activeMask, "Base", System.StringComparison.Ordinal))
                return string.Equals(rowLayer, "Base", System.StringComparison.Ordinal);
            if (string.Equals(rowLayer, activeMask, System.StringComparison.Ordinal))
                return row.Sources != null && row.Sources.Count > 0;
            if (!string.Equals(rowLayer, "Base", System.StringComparison.Ordinal)) return false;

            bool inherit = false;
            var acts = mappingSet.ShiftActivators;
            if (acts != null)
            {
                for (int i = 0; i < acts.Count; i++)
                {
                    var a = acts[i];
                    if (a == null || !string.Equals(a.LayerMask, activeMask, System.StringComparison.Ordinal)) continue;
                    inherit = a.InheritUnmapped;
                    break;
                }
            }
            if (!inherit) return false;

            var rows = mappingSet.Rows;
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r == null) continue;
                    if (!string.Equals(r.LayerMask, activeMask, System.StringComparison.Ordinal)) continue;
                    if (!string.Equals(r.Target, target, System.StringComparison.Ordinal)) continue;
                    if ((r.Sources != null && r.Sources.Count > 0) || r.NoInherit) return false;
                }
            }
            return true;
        }

        private static float ClampBipolar(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0f;
            if (v < -1f) return -1f;
            if (v > 1f) return 1f;
            return v;
        }
        private static float ClampUnipolar(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0f;
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        // ─── Custom expression dispatch (compiled lazily, cached on row) ──

        private static float EvaluateCustomFloat(MappingRow row, IList<float> contribs)
        {
            var compiled = GetOrCompileExpression(row);
            return compiled.Evaluate(contribs);
        }

        private static bool EvaluateCustomBoolean(MappingRow row, IList<float> contribs)
        {
            var compiled = GetOrCompileExpression(row);
            return compiled.Evaluate(contribs) > 0.5f;
        }

        // ─────────────────────────────────────────────
        //  Cross-device Custom-row evaluation
        //
        //  Builds the row's contributions in positional order:
        //    a = primary (Sources[0])  — with the bipolar Neg-pair
        //        merged in via sum if present (Neg pair = same
        //        DeviceGuid as primary AND Invert flipped)
        //    b = first ExtraSource (Sources[1] or [2] depending on
        //        whether Neg pair is at index 1)
        //    c = second ExtraSource
        //    …
        //  Each source is evaluated against ITS OWN device's live
        //  InputState (looked up via UserDevices), not the current
        //  pass's state. Missing-device sources contribute 0.
        // ─────────────────────────────────────────────

        // Step-3-pass-scoped memo for LookupDeviceState. Multi-source rows
        // resolve the same device GUIDs once per source per tick, and at the
        // default 1000 Hz poll rate that meant hundreds of UserDevices.SyncRoot
        // acquisitions per second CONTENDING with the 33 ms UI publisher's
        // long dashboard critical section (profiled: Monitor.Enter_Slowpath
        // inside this function on the poll thread).
        //
        // Scope rule: the memo participates ONLY between BeginDeviceStateMemo
        // and EndDeviceStateMemo, which UpdateOutputStates brackets around one
        // Step-3 pass. Every OTHER caller (tests, UI preview at 30 Hz,
        // utility evaluators) takes the always-live locked scan exactly as
        // before, so no semantic changes exist off the poll path. Wall-clock
        // and generation scopes were both tried first and failed a
        // multi-source test: they leaked one pass's states into the next
        // caller's evaluation.
        //
        // The memo stores the UserDevice REFERENCE, not its InputState:
        // IsOnline and InputState are re-read live on every hit. Web/Remote
        // disconnect callbacks run MarkDeviceOffline off the poll thread
        // (clears IsOnline + InputState, neutralizes OutputState), and a
        // memoized snapshot could resurrect a held button for the rest of
        // the pass on a shared slot (audit 2026-07-16). The per-hit
        // re-read restores the baseline scan's per-row freshness while
        // still taking UserDevices.SyncRoot only once per GUID per pass.
        // Negative results (no such device) are memoed too, which is the
        // offline-contributes-zero contract; a device REGISTERED mid-pass
        // publishes its first InputState at the next Step 2 anyway.
        [System.ThreadStatic] private static Dictionary<string, UserDevice> _devStateMemo;
        [System.ThreadStatic] private static bool _devStateMemoActive;

        /// <summary>Arms (and clears) the per-pass device-state memo on this
        /// thread. Only the poll thread calls this, once per Step-3 pass; the
        /// clear-on-arm makes a pass that aborted mid-way harmless, because
        /// the next pass never sees its entries, and no other thread ever
        /// arms its own flag.</summary>
        internal static void BeginDeviceStateMemo()
        {
            var memo = _devStateMemo ??= new Dictionary<string, UserDevice>(System.StringComparer.OrdinalIgnoreCase);
            memo.Clear();
            _devStateMemoActive = true;
            _anyDeviceCacheGuid = null;
            if (_slotScanMemo != null) System.Array.Clear(_slotScanMemo);
        }

        /// <summary>Disarms the memo at the end of a Step-3 pass so any code
        /// running later on the same thread (Step 4 macros, SOCD, tests
        /// calling eval helpers directly) takes the always-live locked scan
        /// instead of finished-pass entries.</summary>
        internal static void EndDeviceStateMemo()
        {
            _devStateMemoActive = false;
            _anyDeviceCacheGuid = null;
            if (_slotScanMemo != null) System.Array.Clear(_slotScanMemo);
        }

        // All-rest state for offline-pinned BOOL-LIKE reads (buttons read
        // false). Never hand this to an AXIS read: zeroed unsigned axes
        // decode as full-negative deflection, which is the exact poison
        // the offline-contributes-zero fixes remove. Read-only by contract.
        private static readonly CustomInputState OfflinePinnedRestState = new();

        private static CustomInputState LookupDeviceState(string deviceGuid)
        {
            var dev = LookupUserDevice(deviceGuid);
            return (dev != null && dev.IsOnline) ? dev.InputState : null;
        }

        /// <summary>The device behind <paramref name="deviceGuid"/>, online
        /// or not, through the per-pass memo when it is armed. The state
        /// read above and the "(Any Device)" eligibility read below share
        /// it, so a pass takes UserDevices.SyncRoot once per guid.</summary>
        private static UserDevice LookupUserDevice(string deviceGuid)
        {
            if (string.IsNullOrEmpty(deviceGuid)) return null;
            bool useMemo = _devStateMemoActive;
            if (useMemo && _devStateMemo.TryGetValue(deviceGuid, out var cachedDev))
                return cachedDev;

            UserDevice found = null;
            if (System.Guid.TryParse(deviceGuid, out var g))
            {
                var devs = SettingsManager.UserDevices?.Items;
                if (devs != null)
                {
                    lock (SettingsManager.UserDevices.SyncRoot)
                    {
                        for (int i = 0; i < devs.Count; i++)
                        {
                            var d = devs[i];
                            if (d == null || d.InstanceGuid != g) continue;
                            if (d.IsOnline) { found = d; break; }
                            // Remember the first offline match too: the
                            // per-hit IsOnline re-read picks it up if it
                            // comes back within the pass, matching what a
                            // fresh baseline scan would have seen.
                            found ??= d;
                        }
                    }
                }
            }
            if (useMemo) _devStateMemo[deviceGuid] = found;
            return found;
        }

        // Single-entry cache for AnswersAnyDevice: every single-source row
        // asks once per source per device pass, and a pass hands the same
        // string instance (UserSetting.InstanceGuidString) to every site, so
        // a reference check answers the hot path without a dictionary probe.
        // Armed and cleared with the memo, never consulted outside it.
        [System.ThreadStatic] private static string _anyDeviceCacheGuid;
        [System.ThreadStatic] private static bool _anyDeviceCacheAnswers;

        /// <summary>True when the device behind <paramref name="deviceGuid"/>
        /// may stand in for an empty-guid "(Any Device)" source (#431). An
        /// unknown guid answers, so utility and test callers that never
        /// registered a UserDevice keep the legacy resolution. The rows that
        /// do not answer are listed on
        /// <see cref="InputDeviceType.AnswersAnyDeviceSources"/>.</summary>
        private static bool AnswersAnyDevice(string deviceGuid)
        {
            if (string.IsNullOrEmpty(deviceGuid)) return true;
            bool useCache = _devStateMemoActive;
            if (useCache && ReferenceEquals(deviceGuid, _anyDeviceCacheGuid))
                return _anyDeviceCacheAnswers;
            var dev = LookupUserDevice(deviceGuid);
            bool answers = dev == null || InputDeviceType.AnswersAnyDeviceSources(dev.CapType);
            if (useCache)
            {
                _anyDeviceCacheGuid = deviceGuid;
                _anyDeviceCacheAnswers = answers;
            }
            return answers;
        }

        /// <summary><see cref="AnswersAnyDevice"/> for one source: the row
        /// answers the wildcard, and the device has every numbered axis the
        /// source reads (<see cref="HasAxesFor(string, MappingSource, CustomInputState, bool)"/>).</summary>
        private static bool AnswersAnyDeviceRead(string deviceGuid, MappingSource src, CustomInputState state,
            bool stickRead = false)
            => AnswersAnyDevice(deviceGuid) && HasAxesFor(deviceGuid, src, state, stickRead);

        /// <summary>True when the device behind <paramref name="deviceGuid"/>
        /// has every numbered axis <paramref name="src"/> reads, the #431 rule
        /// at the grain of one input. A device holds 0 where it has no axis,
        /// and 0 reads as full deflection on a stick read, so a touchpad, a
        /// keyboard or a motion sensor on the slot pinned an "(Any Device)"
        /// stick row, won Step 4's merge against a centered controller and
        /// engaged a device-free stick menu. <paramref name="state"/> is the
        /// device's state the read takes. An unknown guid has them all, as it
        /// answers the wildcard. <paramref name="stickRead"/> marks the
        /// bipolar lane, whose Steam Circle deadzone also reads the axis's
        /// partner. A source that names the "Gamepad ..." family also needs a
        /// device in SDL's gamepad layout (<see cref="SpeaksGamepadLayout"/>),
        /// buttons included, so that test runs before the axis-free
        /// shortcut.</summary>
        private static bool HasAxesFor(string deviceGuid, MappingSource src, CustomInputState state,
            bool stickRead = false)
            => (!ReadsNumberedAxis(src, stickRead) && !ReadsGamepadFamily(src, stickRead))
               || HasAxesFor(LookupUserDevice(deviceGuid), src, state, stickRead);

        /// <summary>The same test against a device in hand. The two gate legs
        /// read the same device (SourceEvaluator.GateHeld), so a button gated
        /// on a stick ring fired on a touchpad's zeroed axes. A stick read
        /// (<paramref name="stickRead"/>, the bipolar lane) with a Steam Circle
        /// deadzone reads the axis's partner too (SourceCoercion.ReadAsBipolar).
        /// The button and trigger reads never do, so they do not ask for it.
        /// On the stick lane the steering kinds read Descriptor and
        /// ParamYDescriptor as one stick (SourceKindRuntime.ReadStick2D), each
        /// an "Axis N" or nothing, with no partner. On a button or trigger
        /// target they fall to the Direct read of Descriptor. ParamUp and
        /// ParamDown are not tested here. A key that names a controller reads
        /// that controller, and an "(Any Device)" key reads the slot's
        /// devices through <see cref="KeyHeld"/>, which tests the key's own
        /// axes on each: a stick ring key takes its stick's two. The
        /// row-level InvertOnHold modifier takes the full Direct read and is
        /// gated where it is read (IsInvertOnHoldActive).</summary>
        private static bool HasAxesFor(UserDevice dev, MappingSource src, CustomInputState state, bool stickRead = false)
        {
            if (dev == null || src == null) return true;
            if (ReadsGamepadFamily(src, stickRead) && !SpeaksGamepadLayout(dev)) return false;
            // The axis tests below take the axes the family resolves to on
            // this device, a placed port's own included.
            using var placement = SourceCoercion.UsePlacement(PlacementOf(dev));
            if (!HasAxesFor(dev, GateOnPass(src), state) || !HasAxesFor(dev, Gate2OnPass(src), state)) return false;
            if (stickRead && ReadsStickPair(src.Kind))
                return HasSteeringAxis(dev, src.Descriptor, state) && HasSteeringAxis(dev, src.ParamYDescriptor, state);
            return !KindReadsDescriptor(src.Kind, stickRead) || HasAxesFor(dev, src.Descriptor, state, stickRead ? src : null,
                src.ParamAxisRelative && SourceEvaluator.IsMouseTravel(src));
        }

        /// <summary>The axis a steering read takes from one descriptor
        /// (SourceKindRuntime.SteeringAxisRead), which reads a ring, a slider
        /// or a flick stick as centered and so takes none.</summary>
        private static bool HasSteeringAxis(UserDevice dev, string descriptor, CustomInputState state)
        {
            int axis = SourceKindRuntime.SteeringAxisRead(descriptor);
            return axis < 0 || DeviceHasAxis(dev, axis, state);
        }

        /// <summary>The steering kinds that read Descriptor and
        /// ParamYDescriptor as one stick on the stick lane: a winding wheel
        /// and the two angle projections.</summary>
        internal static bool ReadsStickPair(string kind)
            => kind == "WindingStick" || kind == "AngleToAxisX" || kind == "AngleToAxisY";

        /// <summary>False where a kind's reader never takes Descriptor.
        /// Incremental and Ramped read ParamUp and ParamDown on every lane
        /// (SourceKindRuntime.TickIncremental and TickRamped). The motion
        /// kinds read gravity or the shake envelope on the stick lane alone:
        /// on a button or trigger target they fall to the Direct read, which
        /// takes Descriptor. A kind change keeps the old Descriptor in the
        /// row, and an unread axis there hid the whole source.</summary>
        internal static bool KindReadsDescriptor(string kind, bool stickRead)
            => kind switch
            {
                "Incremental" or "Ramped" => false,
                "MotionLeanX" or "MotionLeanAuxX" or "MotionShake" or "MotionShakeAux" => !stickRead,
                _ => true,
            };

        /// <summary>True when some descriptor of <paramref name="src"/> reads
        /// a numbered axis, so a row of buttons never looks its device up.</summary>
        private static bool ReadsNumberedAxis(MappingSource src, bool stickRead)
            => src != null
               && ((stickRead && ReadsStickPair(src.Kind)
                       ? SourceKindRuntime.SteeringAxisRead(src.Descriptor) >= 0
                         || SourceKindRuntime.SteeringAxisRead(src.ParamYDescriptor) >= 0
                       : KindReadsDescriptor(src.Kind, stickRead) && SourceCoercion.NumberedAxesRead(src.Descriptor, out _, out _) > 0)
                   || SourceCoercion.NumberedAxesRead(GateOnPass(src), out _, out _) > 0
                   || SourceCoercion.NumberedAxesRead(Gate2OnPass(src), out _, out _) > 0);

        /// <summary>The input of the first gate as the pass device reads it,
        /// without the prefix that says which way it is pressed: none for a
        /// mouse source whose Steer input names a device of its own
        /// (SourceEvaluator's SteerHeld reads it there).</summary>
        private static string GateOnPass(MappingSource src)
            => src.ParamTravelSteerDeviceGuid == null ? SourceCoercion.StripPrefixCached(src.GateDescriptor, out _, out _) : null;

        /// <summary>The input of the second gate, the same way.</summary>
        private static string Gate2OnPass(MappingSource src)
            => SourceCoercion.StripPrefixCached(src.Gate2Descriptor, out _, out _);

        /// <summary>True when a descriptor <paramref name="src"/> reads on the
        /// pass device names the "Gamepad ..." family: its gates, a steering
        /// kind's axis aliases on the stick lane (its reader takes a ring
        /// there as centered, reading nothing), or else its input where its
        /// kind reads one. The same reads <see cref="ReadsNumberedAxis"/>
        /// takes. The keys of an Incremental or Ramp source are not tested
        /// here. A key that names a controller reads that controller, and an
        /// "(Any Device)" key reads the slot's devices through
        /// <see cref="KeyHeld"/>, which tests the family on each.</summary>
        private static bool ReadsGamepadFamily(MappingSource src, bool stickRead)
        {
            if (src == null) return false;
            if (SourceCoercion.IsGamepadAliasDescriptor(GateOnPass(src))
                || SourceCoercion.IsGamepadAliasDescriptor(Gate2OnPass(src)))
                return true;
            if (SourceEvaluator.UsesUpDownKeys(src)) return false;
            if (stickRead && ReadsStickPair(src.Kind))
                return SourceCoercion.IsGamepadAxisAlias(src.Descriptor)
                       || SourceCoercion.IsGamepadAxisAlias(src.ParamYDescriptor);
            return KindReadsDescriptor(src.Kind, stickRead) && SourceCoercion.IsGamepadAliasDescriptor(src.Descriptor);
        }

        /// <summary>True when the "Gamepad ..." family can read the device in
        /// SDL's gamepad layout. SDL gives a role only to a joystick with a
        /// gamepad mapping, so an SDL device answers when it opened as SDL's
        /// gamepad, an XInput arcade stick or wheel included, and not when it
        /// is read raw (Force Raw Joystick Mode, a joystick SDL has no mapping
        /// for). A Bliss-Box port read raw answers through the placement of
        /// the controller identified in it (<see cref="PlacementOf"/>), which
        /// the reads resolve the family through, and not before one is placed.
        /// Any other device answers by its type: the web pad does, and a
        /// keyboard, a mouse and a touchpad do not, so Tab no longer presses
        /// R3 through the family and a left click no longer presses A. Force
        /// Raw Joystick Mode is tested first: SDL still opens such a pad as
        /// its gamepad (the flag changes the read, not the open), so the
        /// handle alone let "Gamepad A" read raw button 0, whatever that
        /// button is on the pad. A Remote Link copy has no handle and
        /// answers as its owner's device does, by the layout its list entry
        /// carries (RemotePeerDeviceInfo.GamepadLayout, the owner's
        /// <see cref="InSdlGamepadLayout"/>): a wheel SDL opened as its
        /// gamepad answers through its copy, and a pad its owner reads
        /// outside the layout answers none. An entry that says nothing
        /// leaves the copy to its type, as every copy answered before the
        /// list carried the layout: a gamepad's copy answers, and a pad its
        /// owner reads raw arrives typed a joystick
        /// (InputService.ExposedDeviceType) and answers none.</summary>
        private static bool SpeaksGamepadLayout(UserDevice dev)
        {
            if (dev.ForceRawJoystickMode) return false;
            if (dev.Device is PadForge.Engine.RemoteLink.RemotePeerDevice { Info.GamepadLayout: bool layout })
                return layout;
            return InSdlGamepadLayout(false, dev.Device, dev.CapType) || PlacementOf(dev) != null;
        }

        /// <summary>Where the triggers of an SDL pad stand in its state. SDL's
        /// gamepad layout has them at axes 2 and 5. Read raw, a pad keeps the
        /// order its SDL driver sends, and the drivers of the pads that ask
        /// for this send SDL's own, 4 and 5 (SDL_hidapi_flydigi.c:1255-1257,
        /// SDL_hidapi_steam_triton.c:237-239).</summary>
        internal static (int Left, int Right) TriggerAxes(UserDevice ud)
            => InSdlGamepadLayout(ud.ForceRawJoystickMode, ud.Device, ud.CapType) ? (2, 5) : (4, 5);

        /// <summary>True when the device's state is in SDL's gamepad layout,
        /// the layout the Gamepad names read with no placement: SDL opened it
        /// as its gamepad and it is not read raw, or it is no SDL joystick
        /// and its type is a gamepad's (a web pad). The owner's PC sends this
        /// answer with each device it shares (InputService.BuildExposedDevices),
        /// so one rule serves the device and its Remote Link copy.</summary>
        internal static bool InSdlGamepadLayout(bool forceRaw, ISdlInputDevice device, int type)
            => !forceRaw
               && ((device != null && device.GamepadHandle != IntPtr.Zero)
                   || (device is not SdlDeviceWrapper && type == InputDeviceType.Gamepad));

        /// <summary>The placement the family reads <paramref name="dev"/>
        /// through, or null for a device in SDL's layout already
        /// (<see cref="SourceCoercion.GamepadPlacementProvider"/>).</summary>
        private static Engine.Common.GamepadPlacement PlacementOf(UserDevice dev)
            => SourceCoercion.GamepadPlacementProvider?.Invoke(dev.InstanceGuidString);

        /// <summary>The app's <see cref="SourceCoercion.GamepadPlacementProvider"/>:
        /// a Bliss-Box port read raw with a placed controller in it, or a
        /// device SDL does not read that the user's controller database row
        /// lays out as a gamepad (#600), as its default rows read it
        /// (SettingsManager.CreateDefaultPadSetting). The Gamepad names ask
        /// it for every device they read, so a PC with no port open raw and
        /// no such row answers before the device lookup, and a row's
        /// placement is built once, with the row (ControllerDatabaseMine).</summary>
        internal static Engine.Common.GamepadPlacement GamepadPlacementFor(string deviceGuid)
        {
            bool ports = BlissBoxRuntime.Ports.Length > 0;
            bool rows = ControllerDatabaseMine.Current.HasPlacements;
            if (!ports && !rows) return null;
            var ud = LookupUserDevice(deviceGuid);
            if (ports && BlissBoxRuntime.GamepadMapFor(ud) is { } port) return port;
            return rows ? ControllerDatabaseMine.PlacementFor(ud) : null;
        }

        /// <summary>The test for one descriptor against a device in hand.
        /// <paramref name="shaping"/> is the source whose deadzone geometry
        /// may read the axis's partner too, and <paramref name="moves"/> is
        /// true for a source that reads how far the axis has gone.</summary>
        private static bool HasAxesFor(UserDevice dev, string descriptor, CustomInputState state,
            MappingSource shaping = null, bool moves = false)
        {
            if (dev == null) return true;
            descriptor = BoundedReads.InnerOf(descriptor);
            if (SourceCoercion.IsGamepadAliasDescriptor(descriptor) && !SpeaksGamepadLayout(dev)) return false;
            using var placement = SourceCoercion.UsePlacement(PlacementOf(dev));
            int n = SourceCoercion.NumberedAxesRead(descriptor, out int first, out int second);
            if (n == 0) return true;
            if (!DeviceHasAxis(dev, first, state, moves) || (n > 1 && !DeviceHasAxis(dev, second, state))) return false;
            int partner = n == 1 ? SourceCoercion.CompanionAxisRead(shaping, first) : -1;
            return partner < 0 || DeviceHasAxis(dev, partner, state);
        }

        /// <summary>True when a read of <paramref name="axis"/> takes live
        /// data or a rest from the device. Its recorded axes
        /// (<see cref="UserDevice.HasAxis"/>), a Bliss-Box port's pressure
        /// axes (<see cref="BlissBoxRuntime.PressureAxis"/>) and a Remote Link
        /// gamepad copy's stick axes (<see cref="PeerStickAxis"/>) always do,
        /// apart from a listed one without a reading
        /// (<see cref="HasNoReading"/>), which only a source that reads how
        /// far it has gone takes (<paramref name="moves"/>).
        /// Another axis it does not list does unless it holds 0 in
        /// <paramref name="state"/>, the filler of a device without the axis:
        /// a gamepad read writes a stick it lacks at center
        /// (SdlDeviceWrapper.GetGamepadState), a web pad starts every axis at
        /// rest, and a Remote Link copy starts at the codec's neutral. A
        /// wheel whose SDL mapping has leftx and no lefty steers through a
        /// stick ring with its Axis 1 at center. A mouse's Axis 2 is its
        /// wheel, resting at center (SdlMouseWrapper), and through the
        /// wildcard index 2 is the gamepad's Left Trigger, so a mouse on the
        /// slot held an "(Any Device)" Left Trigger at half pull. Its wheel
        /// still reads through its own "Mouse Scroll" source.</summary>
        private static bool DeviceHasAxis(UserDevice dev, int axis, CustomInputState state, bool moves = false)
            => !(axis == 2 && dev.CapType == InputDeviceType.Mouse)
               && (dev.HasAxis(axis)
                   ? moves || !HasNoReading(dev, axis)
                   : BlissBoxRuntime.PressureAxis(dev, axis) || PeerStickAxis(dev, axis) || HoldsValue(state, axis));

        /// <summary>True for a relative axis that DirectInput left out of a
        /// joystick and PadForge lists behind the joystick's own
        /// (SdlDeviceWrapper.GetDeviceObjects). How far it has gone is in the
        /// device's reports, and its place in the state holds a filler, which
        /// a stick would take for one end. The joystick's copy on another PC
        /// has it at the same number, past the axes SDL counts on the owner's
        /// (InputService.SharedAxes). Asked of an axis the device
        /// lists.</summary>
        private static bool HasNoReading(UserDevice dev, int axis)
            => dev.Device switch
            {
                SdlDeviceWrapper sdl => axis >= sdl.RawAxisCount && dev.ListsRelativeAxis(axis),
                PadForge.Engine.RemoteLink.RemotePeerDevice peer => axis >= peer.RawAxisCount
                    && peer.Info.SendsRelativeTotals && peer.SdlGuid.Length > 0,
                _ => false,
            };

        /// <summary>A stick axis (0, 1, 3 or 4) of a Remote Link copy of a
        /// gamepad, below the owner's axis count. Every gamepad read fills
        /// those with live input or a rest: SDL's gamepad read writes a missing
        /// stick at center (SdlDeviceWrapper.GetGamepadState), a raw read
        /// reads its whole span, and a web pad starts its sticks centered. So
        /// a 0 there is input, while the copy's list can lag the owner's: a
        /// built web pad that gains a stick is listed at the owner's next
        /// device-list push, and an owner from 4.3.0 through 4.5.3 that reads
        /// a pad raw lists the gamepad layout's axes.</summary>
        private static bool PeerStickAxis(UserDevice dev, int axis)
            => axis is 0 or 1 or 3 or 4
               && dev.Device is PadForge.Engine.RemoteLink.RemotePeerDevice peer
               && peer.GetInputDeviceType() == InputDeviceType.Gamepad
               && axis < peer.NumAxes;

        /// <summary>The device's state holds something other than 0 at
        /// numbered axis <paramref name="axis"/>, a Slider from
        /// <see cref="CustomInputState.MaxAxis"/> up.</summary>
        private static bool HoldsValue(CustomInputState state, int axis)
        {
            if (state == null || axis < 0) return false;
            if (axis < CustomInputState.MaxAxis) return state.Axis != null && state.Axis[axis] != 0;
            int slider = axis - CustomInputState.MaxAxis;
            return state.Sliders != null && slider < state.Sliders.Length && state.Sliders[slider] != 0;
        }

        /// <summary>True when the device has every numbered axis an
        /// activator's AND legs read from <paramref name="state"/>: its input,
        /// its gates, and a chord's second half on the same device, the legs
        /// <see cref="ReadActivatorInput"/> reads from one state. A Cycle's
        /// Previous button is read apart (<see cref="PickWildcardPrevious"/>).</summary>
        private static bool ActivatorHasAxes(UserDevice dev, ShiftActivator act, CustomInputState state)
        {
            if (dev == null || act == null) return true;
            if (!HasAxesFor(dev, act.Descriptor, state) || !HasAxesFor(dev, act.Gate2Descriptor, state)) return false;
            if (!string.IsNullOrEmpty(act.Gate3Descriptor) && !HasAxesFor(dev, act.Gate3Descriptor, state)) return false;
            string kind = act.Kind ?? "Button";
            if (kind == "Axis") return HasAxesFor(dev, act.GateDescriptor, state);
            if (kind == "Chord" && ChordSecondOnOwnDevice(act)) return HasAxesFor(dev, act.ChordSecondDescriptor, state);
            return true;
        }

        /// <summary>The device a companion input (a chord's second input, a
        /// Cycle's Previous button) is read from: its own when it names one,
        /// none when it is an "(Any Device)" input, else the activator's, as
        /// <see cref="ChordSecondOnOwnDevice"/> and
        /// <see cref="CyclePrevOnOwnDevice"/> read it. A numbered input of a
        /// pinned activator suppressed without a device suppressed the same
        /// key on every device.</summary>
        private static string CompanionDevice(ShiftActivator act, string companionGuid, string companion)
            => string.IsNullOrEmpty(companionGuid) && !CompanionReadsAnyDevice(companionGuid, companion)
                ? act.DeviceGuid : companionGuid;

        /// <summary>True for a companion input picked from the "(Any Device)"
        /// group: it names no device, and it is a name and no number. It reads
        /// every device of the slot (<see cref="AnyDeviceHolds"/>). A button,
        /// an axis or a hat direction with a number and no device is an input
        /// of the activator's own device.</summary>
        private static bool CompanionReadsAnyDevice(string companionGuid, string companion)
            => string.IsNullOrEmpty(companionGuid) && !string.IsNullOrEmpty(companion)
               && !companion.StartsWith("Button ", System.StringComparison.OrdinalIgnoreCase)
               && !companion.StartsWith("Axis ", System.StringComparison.OrdinalIgnoreCase)
               && !companion.StartsWith("Slider ", System.StringComparison.OrdinalIgnoreCase)
               && !companion.StartsWith("POV ", System.StringComparison.OrdinalIgnoreCase);

        /// <summary>A chord's second half reads the activator's own state
        /// when it names no other device and is no "(Any Device)"
        /// input.</summary>
        private static bool ChordSecondOnOwnDevice(ShiftActivator act)
            => string.IsNullOrEmpty(act.ChordSecondDeviceGuid)
                ? !CompanionReadsAnyDevice(act.ChordSecondDeviceGuid, act.ChordSecondDescriptor)
                : string.Equals(act.ChordSecondDeviceGuid, act.DeviceGuid, System.StringComparison.OrdinalIgnoreCase);

        /// <summary>A Cycle's Previous button, read from the activator's own
        /// state because it names no other device. That of an "(Any Device)"
        /// activator is picked across the slot
        /// (<see cref="PickWildcardPrevious"/>).</summary>
        private static bool CyclePrevOnOwnDevice(ShiftActivator act)
            => string.Equals(act.Mode, "Cycle", System.StringComparison.Ordinal)
               && !string.IsNullOrEmpty(act.CyclePrevDescriptor)
               && (string.IsNullOrEmpty(act.CyclePrevDeviceGuid)
                   || string.Equals(act.CyclePrevDeviceGuid, act.DeviceGuid, System.StringComparison.OrdinalIgnoreCase));

        /// <summary>True when the device reads an "(Any Device)" activator at
        /// all: its AND legs (<see cref="ActivatorHasAxes"/>), or a Cycle's
        /// Previous button on the same device, read apart from Next. A
        /// joystick without the stick a Cycle's Next reads still steps it
        /// back with its own button.</summary>
        private static bool ActivatorReadable(UserDevice dev, ShiftActivator act, CustomInputState state)
            => ActivatorHasAxes(dev, act, state)
               || (CyclePrevOnOwnDevice(act) && HasAxesFor(dev, act.CyclePrevDescriptor, state));

        /// <summary><see cref="PhoneStandsIn(string, string, int)"/> for a
        /// source: the phone has no axes, so a cell whose gate reads a stick
        /// is one it cannot press.</summary>
        private static bool PhoneStandsIn(MappingSource src, string deviceGuid, int slotIndex, CustomInputState state,
            bool stickRead = false)
            => PhoneStandsIn(src.Descriptor, deviceGuid, slotIndex) && HasAxesFor(deviceGuid, src, state, stickRead);

        /// <summary>True when a pass device that does not answer "(Any
        /// Device)" reads <paramref name="src"/> anyway: a Web Menus phone
        /// reading its menu cells (<see cref="PhoneStandsIn(MappingSource, string, int, CustomInputState, bool)"/>),
        /// or a key source on a slot no online device answers for
        /// (<see cref="KeysStandIn"/>).</summary>
        private static bool StandsInForAnyDevice(MappingSource src, string deviceGuid, int slotIndex,
            CustomInputState state, bool stickRead = false)
            => PhoneStandsIn(src, deviceGuid, slotIndex, state, stickRead)
               || KeysStandIn(src, deviceGuid, slotIndex, state, stickRead);

        /// <summary>True for an Incremental or Ramp source on a slot where no
        /// online device answers "(Any Device)". Its keys read the controllers
        /// they name (<see cref="KeyHeld"/>), nothing of the pass device, so
        /// every pass reads it there. A source whose keys are on two such
        /// controllers, like a pair of VR controllers, has no controller of
        /// its own, and no pass would read it otherwise. Its gates read the
        /// pass device, so a pass without every axis they read cannot stand
        /// in, the rule <see cref="PhoneStandsIn(MappingSource, string, int, CustomInputState, bool)"/>
        /// keeps for a phone's cell (#431).</summary>
        private static bool KeysStandIn(MappingSource src, string deviceGuid, int slotIndex,
            CustomInputState state, bool stickRead = false)
            => SourceEvaluator.UsesUpDownKeys(src) && slotIndex >= 0 && !SlotHasAnsweringDevice(slotIndex)
               && HasAxesFor(deviceGuid, src, state, stickRead);

        /// <summary>True when an "(Any Device)" key source on a row read once
        /// a frame (the multi-source builders, a stick trim) reads on the pass
        /// in hand. An Incremental or Ramp source with no gate leg does: its
        /// keys read the controllers they name (<see cref="KeyHeld"/>) and
        /// nothing of the pass device. A gated one reads its gates on the
        /// device it is evaluated on (SourceEvaluator.GateHeld), so it does
        /// only where it stands in (<see cref="KeysStandIn"/>). Otherwise it
        /// takes the span walk, which reads it on every answering device that
        /// has its gates' axes, as it reads a Direct source's gates (#431).</summary>
        private static bool ReadsKeysOnPassInHand(MappingSource src, string deviceGuid, int slotIndex,
            CustomInputState state, bool stickRead = false)
            => SourceEvaluator.UsesUpDownKeys(src)
               && ((string.IsNullOrEmpty(src.GateDescriptor) && string.IsNullOrEmpty(src.Gate2Descriptor))
                   || KeysStandIn(src, deviceGuid, slotIndex, state, stickRead));

        // ── Web Menus phones (#471) ──────────────────────────────────────
        // A phone never answers "(Any Device)", because its input arrays
        // hold no gamepad layout (#431). A menu cell source is the exception:
        // its read asks the menu runtime which cells fired and never looks at
        // the pass device's inputs. So on a slot where no online device
        // answers the wildcard, the slot's phone reads its "(Any Device)" menu
        // cell sources, and a slot with a controller on it evaluates exactly
        // as it did before phones existed. A row read on every pass reads the
        // cell on the phone's own pass. A row read once per frame (the
        // multi-source builders, a stick trim) runs on whichever pass comes
        // first, so it reads the cell as the phone, whichever pass that is.

        [System.ThreadStatic] private static List<string> _standInGuidsBuf;

        /// <summary>One slot's devices as the wildcard sees them: whether an
        /// online device answers it, and else the first online Web Menus
        /// phone.</summary>
        private struct SlotWildcardScan
        {
            public bool Known;
            public bool Answers;
            public string PhoneGuid;
        }

        // Per-pass scans, by slot. Armed and cleared with the device-state
        // memo, so a pass walks a slot's devices once per frame rather than
        // once per menu cell source.
        [System.ThreadStatic] private static SlotWildcardScan[] _slotScanMemo;

        private static SlotWildcardScan ScanSlot(int slotIndex)
        {
            bool useMemo = _devStateMemoActive && slotIndex >= 0 && slotIndex < MaxPads;
            if (useMemo)
            {
                var memo = _slotScanMemo ??= new SlotWildcardScan[MaxPads];
                if (memo[slotIndex].Known) return memo[slotIndex];
            }
            var scan = ScanSlotLive(slotIndex);
            if (useMemo) _slotScanMemo[slotIndex] = scan;
            return scan;
        }

        /// <summary>The live read behind <see cref="ScanSlot"/>. GUIDs are
        /// collected under UserSettings.SyncRoot and resolved after it is
        /// released, <see cref="GetSlotDeviceStates"/>'s lock order.</summary>
        private static SlotWildcardScan ScanSlotLive(int slotIndex)
        {
            var scan = new SlotWildcardScan { Known = true };
            var guids = _standInGuidsBuf ??= new List<string>(4);
            guids.Clear();
            var settings = SettingsManager.UserSettings;
            if (settings?.Items == null) return scan;
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us != null && us.MapTo == slotIndex) guids.Add(us.InstanceGuidString);
                }
            }
            for (int i = 0; i < guids.Count; i++)
            {
                string g = guids[i];
                if (AnswersAnyDevice(g))
                {
                    if (LookupDeviceState(g) != null) { scan.Answers = true; return scan; }
                    continue;
                }
                if (scan.PhoneGuid == null
                    && LookupUserDevice(g)?.CapType == InputDeviceType.WebMenus
                    && LookupDeviceState(g) != null)
                    scan.PhoneGuid = g;
            }
            return scan;
        }

        /// <summary>Whether an online device on the slot answers "(Any
        /// Device)", the set <see cref="GetSlotDeviceStates"/> spans.</summary>
        private static bool SlotHasAnsweringDevice(int slotIndex) => ScanSlot(slotIndex).Answers;

        private static bool IsPhoneMenuCellDescriptor(string descriptor, string deviceGuid)
            => SourceCoercion.IsMenuItemDescriptor(descriptor)
               && LookupUserDevice(deviceGuid)?.CapType == InputDeviceType.WebMenus;

        /// <summary>For a read on every pass: true on the phone's own pass
        /// when the descriptor is a menu cell and no online device on the slot
        /// answers "(Any Device)", so nothing else would read the cell.</summary>
        private static bool PhoneStandsIn(string descriptor, string deviceGuid, int slotIndex)
            => slotIndex >= 0 && IsPhoneMenuCellDescriptor(descriptor, deviceGuid)
               && !SlotHasAnsweringDevice(slotIndex);

        /// <summary>For a read made once whatever the pass: the slot's phone
        /// and its state when <paramref name="descriptor"/> is an "(Any
        /// Device)" menu cell and no online device on the slot answers.</summary>
        private static bool TryPhoneForMenuCell(string descriptor, int slotIndex,
            out CustomInputState phoneState, out string phoneGuid)
        {
            phoneState = null;
            phoneGuid = null;
            if (slotIndex < 0 || !SourceCoercion.IsMenuItemDescriptor(descriptor)) return false;
            var scan = ScanSlot(slotIndex);
            if (scan.Answers || scan.PhoneGuid == null) return false;
            phoneState = LookupDeviceState(scan.PhoneGuid);
            if (phoneState == null) return false;
            phoneGuid = scan.PhoneGuid;
            return true;
        }

        /// <summary>The same for a row read once per frame, whose span
        /// (<see cref="GetSlotDeviceStates"/>) came back empty.</summary>
        private static bool TryPhoneForEmptySpan(List<CustomInputState> span, MappingSource src, int slotIndex,
            out CustomInputState phoneState, out string phoneGuid, bool stickRead = false)
        {
            phoneState = null;
            phoneGuid = null;
            // The phone has no axes, so a cell whose gate reads a stick is
            // one it cannot press (#431).
            return span.Count == 0 && src != null && string.IsNullOrEmpty(src.DeviceGuid)
                   && TryPhoneForMenuCell(src.Descriptor, slotIndex, out phoneState, out phoneGuid)
                   && HasAxesFor(phoneGuid, src, phoneState, stickRead);
        }

        /// <summary>Memoized lookup for concrete-source sites. The captured
        /// current-state shortcut this once had was removed: it returned a
        /// state snapshot with no IsOnline re-read, so a device that went
        /// offline mid-pass kept contributing its held state (the resurrect
        /// race above). The memo hit is lock-free and re-checks liveness, so
        /// the shortcut bought nothing worth that hole.</summary>
        private static CustomInputState LookupDeviceStateFast(
            string deviceGuid, CustomInputState currentState, string currentDeviceGuid)
        {
            return LookupDeviceState(deviceGuid);
        }

        /// <summary>True when two numeric sources share a device and have
        /// opposite inversion. The migrator and save path store the negative
        /// leg at Sources[1] for bipolar axis targets.</summary>
        internal static bool IsBipolarNegPair(MappingSource primary, MappingSource candidate)
        {
            if (primary == null || candidate == null) return false;
            if (IsRowModifierSource(primary) || IsRowModifierSource(candidate)) return false;
            if (!string.Equals(primary.DeviceGuid ?? "", candidate.DeviceGuid ?? "",
                System.StringComparison.OrdinalIgnoreCase)) return false;
            return primary.Invert != candidate.Invert;
        }

        /// <summary>True when the row's target is a bipolar-axis kind
        /// where a Neg-pair encoding is meaningful.</summary>
        internal static bool TargetIsBipolarAxis(string target)
            => target == "LeftThumbAxisX" || target == "LeftThumbAxisY"
            || target == "RightThumbAxisX" || target == "RightThumbAxisY"
            || (target != null && target.StartsWith("RawAxis", System.StringComparison.Ordinal))
            || MappingSetMigrator.IsMotionAxisTarget(target);

        /// <summary>Snapshots row.Sources into the thread-local pooled
        /// buffer. The UI thread rewrites a row's sources without a lock,
        /// by building a new list and swapping it in, so the list captured
        /// here stays complete. The copy also contains a shrink mid-copy,
        /// should a writer ever edit the list in place. Returns the shared
        /// buffer and writes the populated count to
        /// <paramref name="count"/>. Iterate to <c>count</c>, not buf.Length.</summary>
        private static MappingSource[] SnapshotSources(MappingRow row, out int count)
        {
            var src = row?.Sources;
            if (src == null) { count = 0; return System.Array.Empty<MappingSource>(); }
            int n = src.Count;
            var buf = _sourcesSnapshotBuf;
            if (buf == null || buf.Length < n)
                _sourcesSnapshotBuf = buf = new MappingSource[System.Math.Max(n, 8)];
            // Count what was actually copied: a UI-thread shrink mid-copy
            // must yield a truncated one-tick snapshot, never stale pooled
            // references past the stop point (the buffer is not cleared
            // between calls) or an indexer throw on the poll thread.
            int copied = 0;
            try
            {
                for (int i = 0; i < n && i < src.Count; i++) { buf[i] = src[i]; copied = i + 1; }
            }
            catch (System.ArgumentOutOfRangeException) { }
            count = copied;
            return buf;
        }

        /// <summary>Race-safe snapshot of <c>mappingSet.Rows</c> for the
        /// polling-thread eval. Reuses <see cref="_rowsSnapshotBuf"/>
        /// across calls — Step 3 is single-threaded so the pool is
        /// zero-alloc in steady state. Iterate to <paramref name="count"/>,
        /// not buf.Length.</summary>
        internal static MappingRow[] SnapshotRows(MappingSet mappingSet, out int count)
        {
            var rows = mappingSet?.Rows;
            if (rows == null) { count = 0; return System.Array.Empty<MappingRow>(); }
            int n = rows.Count;
            var buf = _rowsSnapshotBuf;
            if (buf == null || buf.Length < n)
                _rowsSnapshotBuf = buf = new MappingRow[System.Math.Max(n, 16)];
            // Same copied-count containment as SnapshotSources: a shrink
            // mid-copy truncates this tick's snapshot instead of exposing
            // stale pooled rows or throwing on the poll thread.
            int copied = 0;
            try
            {
                for (int i = 0; i < n && i < rows.Count; i++) { buf[i] = rows[i]; copied = i + 1; }
            }
            catch (System.ArgumentOutOfRangeException) { }
            count = copied;
            return buf;
        }

        /// <summary>Builds the row's positional contributions list for
        /// the multi-source cross-device path. Variable order
        /// a..z mirrors the row's UI. Each entry is the source's
        /// coerced value against ITS OWN device's state. Returns an
        /// empty list if no source could be evaluated against any
        /// online device.</summary>
        // The three positional contribution builders below resolve each
        // source against ITS OWN device (LookupDeviceState). One seam:
        // an EMPTY MappingSource.DeviceGuid means "the device currently
        // being evaluated" (the documented contract, and the resolution
        // the single-source per-target paths already apply).
        // currentState / currentDeviceGuid carry that device's state and
        // guid from the caller. Explicitly-pinned sources whose device is
        // offline still contribute 0, exactly as before.
        /// <param name="rowSign">The sign the caller puts on the combined
        /// value before it reaches the target (SourceEvaluator's rowSign).</param>
        /// <param name="stickX">SourceEvaluator's stickX.</param>
        private static List<float> BuildCustomContribsForBipolarAxis(
            MappingRow row, int slotIndex, double dt,
            CustomInputState currentState, string currentDeviceGuid, double rowSign = 1.0, bool stickX = false)
        {
            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            var list = _contribFloatBuf ??= new List<float>(8);
            list.Clear();
            var srcs = SnapshotSources(row, out int srcsCount);
            if (srcsCount == 0) return list;

            int negPairIndex = -1;
            if (TargetIsBipolarAxis(row.Target) && srcsCount >= 2
                && !(row.CombineMode == "Custom" && row.SuppressBipolarPair)
                && IsBipolarNegPair(srcs[0], srcs[1]))
            {
                negPairIndex = 1;
            }

            List<CustomInputState> slotStates = null; // lazily filled on the first empty-guid side
            List<string> slotOwners = null;
            for (int i = 0; i < srcsCount; i++)
            {
                if (i == negPairIndex) continue;
                var src = srcs[i];
                if (IsRowModifierSource(src)) continue;
                if (src == null) { list.Add(0f); continue; }
                // PostponeMapping=false on an activator suppresses its own
                // descriptor; substitute 0 so Custom-formula positions stay
                // stable (sN references are positional).
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                { list.Add(0f); continue; }

                bool hasNegPair = (i == 0 && negPairIndex == 1);
                var negSrc = hasNegPair ? srcs[1] : null;
                bool useNeg = hasNegPair && negSrc != null
                    && !IsSourceSuppressedPostpone(slotIndex, negSrc, stickRead: true);
                bool posAny = string.IsNullOrEmpty(src.DeviceGuid);
                bool negAny = useNeg && string.IsNullOrEmpty(negSrc.DeviceGuid);

                if (posAny && !hasNegPair
                    && ReadsKeysOnPassInHand(src, currentDeviceGuid, slotIndex, currentState, stickRead: true))
                {
                    // Its keys read the controllers they name (KeyHeld), so the
                    // pass in hand reads it once, on a slot no device answers
                    // "(Any Device)" for too. A gated one reads its gates on
                    // each device in the walk below (ReadsKeysOnPassInHand).
                    list.Add(SourceEvaluator.EvaluateForBipolarAxisTarget(
                        currentState, src, slotIndex, row.Target, i, slotRuntime, dt,
                        evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse));
                    continue;
                }
                if (posAny || negAny)
                {
                    // Any "any device" side spans the slot's devices (the row is
                    // evaluated once). The empty-guid side reads per device; a
                    // concrete side reads its own fixed device. The neg pair's
                    // (pos + neg) is formed per device, then max-abs selects the
                    // device with the strongest deflection.
                    if (slotStates == null)
                        slotStates = GetSlotDeviceStates(slotIndex, currentState, currentDeviceGuid, out slotOwners);
                    if (slotStates.Count == 0)
                    {
                        // (#471) The slot's Web Menus phone reads the menu cell
                        // sides, whichever pass claimed the row. A pair's sides
                        // share one guid. A key side reads on the pass in hand
                        // (KeysStandIn), as a lone key source does, so a pair of
                        // them on two VR controllers moves the stick both ways.
                        // A side that is neither has no device to read, so it
                        // stays at rest.
                        bool posPhone = TryPhoneForEmptySpan(slotStates, src, slotIndex, out var posState, out var posGuid, stickRead: true);
                        CustomInputState negState = null;
                        string negGuid = null;
                        bool negPhone = useNeg && TryPhoneForEmptySpan(slotStates, negSrc, slotIndex, out negState, out negGuid, stickRead: true);
                        bool posKeys = !posPhone && posAny
                            && KeysStandIn(src, currentDeviceGuid, slotIndex, currentState, stickRead: true);
                        bool negKeys = useNeg && !negPhone && negAny
                            && KeysStandIn(negSrc, currentDeviceGuid, slotIndex, currentState, stickRead: true);
                        if (posKeys) { posState = currentState; posGuid = currentDeviceGuid; }
                        if (negKeys) { negState = currentState; negGuid = currentDeviceGuid; }
                        if (posPhone || negPhone || posKeys || negKeys)
                        {
                            float pv = posPhone || posKeys
                                ? SourceEvaluator.EvaluateForBipolarAxisTarget(
                                    posState, src, slotIndex, row.Target, i, slotRuntime, dt,
                                    evaluatedDeviceGuid: posGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse)
                                : 0f;
                            if (negPhone || negKeys)
                                pv += SourceEvaluator.EvaluateForBipolarAxisTarget(
                                    negState, negSrc, slotIndex, row.Target, 1, slotRuntime, dt,
                                    evaluatedDeviceGuid: negGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse);
                            list.Add(pv);
                            continue;
                        }
                    }
                    var posFixed = posAny ? null : LookupDeviceStateFast(src.DeviceGuid, currentState, currentDeviceGuid);
                    var negFixed = (useNeg && !negAny) ? LookupDeviceStateFast(negSrc.DeviceGuid, currentState, currentDeviceGuid) : null;
                    float best = 0f;
                    for (int d = 0; d < slotStates.Count; d++)
                    {
                        var pState = posAny ? slotStates[d] : posFixed;
                        if (pState == null) continue;
                        // Each device is read under ITS OWN identity. A pinned
                        // source ignores this argument, so it is correct for
                        // both sides. An any-device side reads only a device
                        // that has its axes.
                        float v = !posAny || HasAxesFor(slotOwners[d], src, slotStates[d], stickRead: true)
                            ? SourceEvaluator.EvaluateForBipolarAxisTarget(
                                pState, src, slotIndex, row.Target, i, slotRuntime, dt,
                                evaluatedDeviceGuid: slotOwners[d], layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse)
                            : 0f;
                        if (useNeg)
                        {
                            var nState = negAny ? slotStates[d] : negFixed;
                            if (nState != null && (!negAny || HasAxesFor(slotOwners[d], negSrc, slotStates[d], stickRead: true)))
                                v += SourceEvaluator.EvaluateForBipolarAxisTarget(
                                    nState, negSrc, slotIndex, row.Target, 1, slotRuntime, dt,
                                    evaluatedDeviceGuid: slotOwners[d], layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse);
                        }
                        if (System.Math.Abs(v) > System.Math.Abs(best)) best = v;
                    }
                    list.Add(best);
                    continue;
                }

                // Both sides concrete (original single-device behavior).
                var devState = LookupDeviceStateFast(src.DeviceGuid, currentState, currentDeviceGuid);
                if (devState == null) { list.Add(0f); continue; }
                float val = SourceEvaluator.EvaluateForBipolarAxisTarget(
                    devState, src, slotIndex, row.Target, i, slotRuntime, dt,
                    evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse);
                if (useNeg)
                {
                    var negState = LookupDeviceStateFast(negSrc.DeviceGuid, currentState, currentDeviceGuid);
                    if (negState != null)
                        val += SourceEvaluator.EvaluateForBipolarAxisTarget(
                            negState, negSrc, slotIndex, row.Target, 1, slotRuntime, dt,
                            evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse);
                }
                list.Add(val);
            }
            return list;
        }

        private static List<float> BuildCustomContribsForTrigger(
            MappingRow row, int slotIndex, double dt,
            CustomInputState currentState, string currentDeviceGuid)
        {
            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            var list = _contribFloatBuf ??= new List<float>(8);
            list.Clear();
            var srcs = SnapshotSources(row, out int srcsCount);
            List<CustomInputState> slotStates = null; // lazily filled on the first empty-guid source
            List<string> slotOwners = null;
            for (int i = 0; i < srcsCount; i++)
            {
                var src = srcs[i];
                if (IsRowModifierSource(src)) continue;
                if (src == null) { list.Add(0f); continue; }
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false))
                { list.Add(0f); continue; }
                if (string.IsNullOrEmpty(src.DeviceGuid))
                {
                    // Its keys read the controllers they name (KeyHeld), so the
                    // pass in hand reads it once, on a slot no device answers
                    // "(Any Device)" for too. A gated one reads its gates on
                    // each device in the walk below (ReadsKeysOnPassInHand).
                    if (ReadsKeysOnPassInHand(src, currentDeviceGuid, slotIndex, currentState))
                    {
                        list.Add(SourceEvaluator.EvaluateForTriggerTarget(
                            currentState, src, slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask));
                        continue;
                    }
                    // "any device": take the strongest pull across the slot's
                    // devices (this row is evaluated once, so it must span all
                    // devices, not just the first-evaluated one).
                    if (slotStates == null)
                        slotStates = GetSlotDeviceStates(slotIndex, currentState, currentDeviceGuid, out slotOwners);
                    if (TryPhoneForEmptySpan(slotStates, src, slotIndex, out var phoneState, out var phoneGuid))
                    {
                        // (#471) The slot's phone, whichever pass claimed the row.
                        list.Add(SourceEvaluator.EvaluateForTriggerTarget(
                            phoneState, src, slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: phoneGuid, layer: row.LayerMask));
                        continue;
                    }
                    float mx = 0f;
                    for (int d = 0; d < slotStates.Count; d++)
                    {
                        // Each device read under its own identity, so per-device
                        // tuning and delta trackers stay on their own key, and
                        // only a device that has the source's axes.
                        if (!HasAxesFor(slotOwners[d], src, slotStates[d])) continue;
                        float t = SourceEvaluator.EvaluateForTriggerTarget(
                            slotStates[d], src, slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: slotOwners[d], layer: row.LayerMask);
                        if (t > mx) mx = t;
                    }
                    list.Add(mx);
                    continue;
                }
                var devState = LookupDeviceStateFast(src.DeviceGuid, currentState, currentDeviceGuid);
                if (devState == null) { list.Add(0f); continue; }
                list.Add(SourceEvaluator.EvaluateForTriggerTarget(
                    devState, src, slotIndex, row.Target, i, slotRuntime, dt,
                    evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask));
            }
            return list;
        }

        private static List<float> BuildCustomContribsForButton(
            MappingRow row, int slotIndex, int globalAxisToButtonThreshold, double dt,
            CustomInputState currentState, string currentDeviceGuid)
        {
            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            var list = _contribFloatBuf ??= new List<float>(8);
            list.Clear();
            var srcs = SnapshotSources(row, out int srcsCount);
            List<CustomInputState> slotStates = null; // lazily filled on the first empty-guid source
            List<string> slotOwners = null;
            for (int i = 0; i < srcsCount; i++)
            {
                var src = srcs[i];
                if (IsRowModifierSource(src)) continue;
                if (src == null) { list.Add(0f); continue; }
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false))
                { list.Add(0f); continue; }
                if (string.IsNullOrEmpty(src.DeviceGuid))
                {
                    // Its keys read the controllers they name (KeyHeld), so the
                    // pass in hand reads it once, on a slot no device answers
                    // "(Any Device)" for too. A gated one reads its gates on
                    // each device in the walk below (ReadsKeysOnPassInHand).
                    if (ReadsKeysOnPassInHand(src, currentDeviceGuid, slotIndex, currentState))
                    {
                        list.Add(SourceEvaluator.EvaluateForButtonTarget(
                            currentState, src, globalAxisToButtonThreshold,
                            slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask) ? 1f : 0f);
                        continue;
                    }
                    // "any device": OR the button read across every device on
                    // the slot (this row is evaluated once, so it must span all
                    // devices, not just the first-evaluated one).
                    if (slotStates == null)
                        slotStates = GetSlotDeviceStates(slotIndex, currentState, currentDeviceGuid, out slotOwners);
                    if (TryPhoneForEmptySpan(slotStates, src, slotIndex, out var phoneState, out var phoneGuid))
                    {
                        // (#471) The slot's phone, whichever pass claimed the row.
                        list.Add(SourceEvaluator.EvaluateForButtonTarget(
                            phoneState, src, globalAxisToButtonThreshold,
                            slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: phoneGuid, layer: row.LayerMask) ? 1f : 0f);
                        continue;
                    }
                    bool any = false;
                    // A Toggle read advances its latch and a Rapid Trigger read
                    // its zone, so every device is read: while the latch is on,
                    // the first device answers true, and stopping there would
                    // hide a press on the others. Rapid Trigger steps on the
                    // deepest read of the frame, which may be the last device's.
                    bool readAll = SourceEvaluator.ReadsEveryDevice(src);
                    for (int d = 0; d < slotStates.Count; d++)
                    {
                        // Each device read under its own identity, so per-device
                        // tuning and debounce state stay on their own key, and
                        // only a device that has the source's axes.
                        if (!HasAxesFor(slotOwners[d], src, slotStates[d])) continue;
                        if (SourceEvaluator.EvaluateForButtonTarget(
                            slotStates[d], src, globalAxisToButtonThreshold,
                            slotIndex, row.Target, i, slotRuntime, dt,
                            evaluatedDeviceGuid: slotOwners[d], layer: row.LayerMask))
                        {
                            any = true;
                            if (!readAll) break;
                        }
                    }
                    list.Add(any ? 1f : 0f);
                    continue;
                }
                var devState = LookupDeviceStateFast(src.DeviceGuid, currentState, currentDeviceGuid);
                if (devState == null) { list.Add(0f); continue; }
                list.Add(SourceEvaluator.EvaluateForButtonTarget(
                    devState, src, globalAxisToButtonThreshold,
                    slotIndex, row.Target, i, slotRuntime, dt,
                    evaluatedDeviceGuid: currentDeviceGuid, layer: row.LayerMask) ? 1f : 0f);
            }
            return list;
        }

        // ─────────────────────────────────────────────
        //  Per-target MappingSet evaluators for non-gamepad VC outputs
        //  (MIDI / KBM / Extended / Touchpad). Each looks up the Base-layer
        //  row by target name, evaluates the row's sources (cross-device,
        //  multi-source, combine-mode, Custom-formula aware), and returns
        //  the final value. Returns false when no row exists for the
        //  target so the caller can fall back to legacy single-source
        //  reading (covers configs that haven't been resaved since the
        //  multi-source UI shipped).
        //
        //  These mirror the per-target dispatch inside ApplyMappingSetToGamepad
        //  but are exposed as small, return-by-value helpers because the
        //  non-gamepad output structs (MidiRawState, KbmRawState, etc.)
        //  don't fit the row-iteration-with-WriteXTarget pattern: each
        //  legacy method has its own per-VC-type indexing and post-
        //  processing (deadzones, scrolling, contact bools, ...) we'd
        //  have to duplicate verbatim.
        // ─────────────────────────────────────────────

        /// <summary>Looks up the Base-layer <see cref="MappingRow"/> for a
        /// target by name via a per-MappingSet dictionary cache. The table is
        /// weak-keyed and SHARED across threads, not thread-local: it replaced
        /// a thread-static single entry that thrashed. Mirrors the row filter
        /// used by <see cref="ApplyMappingSetToGamepad"/>. KBM mapping calls
        /// this ~104×/slot/cycle (one per keyboard key + mouse button + axis);
        /// without the cache each call was O(rows) with a per-call array
        /// allocation.
        ///
        /// <para>The index rebuilds when the MappingSet's row LIST is
        /// republished, its length changes, or its last row changes. Length
        /// alone was not enough: a writer that removes rows assigns a rebuilt
        /// list (device cleanup, a layer paste, clear or delete, a Nintendo
        /// slot's wire translation), which can be as long as the one it
        /// replaces. Rows are appended in place (the motion backfill, the
        /// grid push, a device paste), and no writer removes one in place
        /// from a published set. One that did, followed by an append, would
        /// keep the count and the list and hand back the removed row, so the
        /// last row stays as the guard for an in-place writer added later. A
        /// slot whose rows are replaced wholesale also drops its entry through
        /// <see cref="ResetSourceKindRuntimeForSlot"/>, and any other in-place
        /// edit, a retarget with no reset, is picked up by the rebuild every
        /// <see cref="BaseRowCacheRebuildMs"/>.</para></summary>
        private static MappingRow FindBaseRowForTarget(MappingSet mappingSet, string targetName)
        {
            if (mappingSet == null || string.IsNullOrEmpty(targetName)) return null;
            var rows = mappingSet.Rows;
            if (rows == null) return null;

            int currentCount = rows.Count;
            var cache = s_baseRowCaches.GetOrCreateValue(mappingSet);
            long nowMs = System.Environment.TickCount64;
            var last = LastRowOrNull(rows, currentCount);
            if (cache.Count != currentCount || !ReferenceEquals(cache.BuiltFrom, rows)
                || !ReferenceEquals(cache.Last, last) || nowMs - cache.BuiltAtMs >= BaseRowCacheRebuildMs)
            {
                var baseRows = cache.Rows;
                baseRows.Clear();

                // Defensive read, the pattern SnapshotRows uses: bound by the
                // captured count AND by rows.Count on each step. No writer
                // shrinks a published list in place, so the second bound
                // guards one added later. A row appended during the walk
                // changes the count, and the next call rebuilds.
                for (int i = 0; i < currentCount && i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r == null) continue;
                    if (!string.Equals(r.LayerMask ?? "Base", "Base", System.StringComparison.Ordinal)) continue;
                    string target = r.Target;
                    if (string.IsNullOrEmpty(target)) continue;
                    baseRows[target] = r;
                }

                cache.Count = currentCount;
                cache.BuiltFrom = rows;
                cache.Last = last;
                cache.BuiltAtMs = nowMs;
            }

            return cache.Rows.TryGetValue(targetName, out var row) ? row : null;
        }

        /// <summary>Resolves the mapping row that should drive
        /// <paramref name="targetName"/> for the slot's currently-engaged
        /// shift layer, so the non-gamepad per-VC evaluators (Extended /
        /// MIDI / KBM / Touchpad) pick the SAME row
        /// <see cref="ApplyMappingSetToGamepad"/> would. That gamepad path
        /// was the only output dispatch that consulted the active layer;
        /// these per-target evaluators hard-filtered to Base via
        /// <see cref="FindBaseRowForTarget"/>, so a layer that remapped a
        /// physical input to a different Extended/MIDI/KBM/Touchpad target
        /// never fired that target and the Base target it was meant to
        /// replace stayed live regardless of the active layer
        /// (issue #221).
        ///
        /// <para>Base active → the cached Base row (unchanged fast path).
        /// A layer engaged → the layer's own row wins when it has sources;
        /// otherwise the target inherits the Base row (InheritUnmapped with
        /// no NoInherit block) or is suppressed (replace mode / NoInherit).
        /// <paramref name="suppressed"/> is true when a shift layer
        /// deliberately forces the target off: the caller must NOT fall
        /// back to the legacy per-target descriptor, or replace-mode
        /// suppression would leak the Base mapping back in.</para>
        ///
        /// <para>The engaged mask is read via the pure
        /// <see cref="GetEngagedLayerMask"/>. The per-frame activator tick
        /// (<see cref="ResolveActiveLayerMask"/>) already ran on this
        /// slot's gamepad pass in <c>UpdateOutputStates</c> before any
        /// non-gamepad path, so reading here never re-ticks the activator
        /// state machine.</para></summary>
        private static MappingRow FindActiveRowForTarget(
            MappingSet mappingSet, string targetName, int slotIndex, out bool suppressed)
        {
            suppressed = false;
            if (mappingSet == null || string.IsNullOrEmpty(targetName)) return null;

            string activeMask = GetEngagedLayerMask(slotIndex, mappingSet);
            if (string.IsNullOrEmpty(activeMask)
                || string.Equals(activeMask, "Base", System.StringComparison.Ordinal))
                return FindBaseRowForTarget(mappingSet, targetName);
            return FindRowUnderLayer(mappingSet, targetName, activeMask, out suppressed);
        }

        /// <summary>The row <paramref name="targetName"/> reads with the
        /// non-Base <paramref name="layerMask"/> engaged, the lookup
        /// <see cref="FindActiveRowForTarget"/> makes for the layer engaged
        /// now. A layer-exit commit (DC20) makes the same lookup for the layer
        /// it was made in.</summary>
        private static MappingRow FindRowUnderLayer(
            MappingSet mappingSet, string targetName, string layerMask, out bool suppressed)
        {
            suppressed = false;
            if (mappingSet == null || string.IsNullOrEmpty(targetName)) return null;
            string activeMask = layerMask;
            // A non-Base layer is engaged. Weigh the same two candidates
            // ApplyMappingSetToGamepad does: the layer's own row for the
            // target and the Base row. One walk, race-guarded the same way
            // FindBaseRowForTarget's rebuild is (bound by the captured
            // count AND re-check rows.Count each step).
            MappingRow layerRow = null, baseRow = null;
            var rows = mappingSet.Rows;
            if (rows != null)
            {
                int count = rows.Count;
                for (int i = 0; i < count && i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r == null) continue;
                    if (!string.Equals(r.Target, targetName, System.StringComparison.Ordinal)) continue;
                    string rl = r.LayerMask ?? "Base";
                    if (string.Equals(rl, activeMask, System.StringComparison.Ordinal)) layerRow = r;
                    else if (string.Equals(rl, "Base", System.StringComparison.Ordinal)) baseRow = r;
                }
            }

            // Layer overrides the target when its own row carries sources.
            if (layerRow?.Sources != null && layerRow.Sources.Count > 0) return layerRow;

            // The layer doesn't map the target with sources. A zero-source
            // layer row still BLOCKS Base fallthrough when it's an explicit
            // NoInherit declaration; otherwise it's transparent.
            bool layerBlocks = layerRow != null && layerRow.NoInherit;
            if (LayerInheritsUnmapped(mappingSet, activeMask) && !layerBlocks)
                return baseRow; // overlay-with-fallthrough: Base drives the target

            // Replace mode, or a NoInherit block: force the target off and
            // tell the caller to skip the legacy descriptor fallback.
            suppressed = true;
            return null;
        }

        /// <summary>True when the activator engaging
        /// <paramref name="activeMask"/> has
        /// <see cref="ShiftActivator.InheritUnmapped"/> set. Mirrors the
        /// per-layer inherit lookup <see cref="ApplyMappingSetToGamepad"/>
        /// does inline (first activator whose LayerMask matches wins).</summary>
        private static bool LayerInheritsUnmapped(MappingSet mappingSet, string activeMask)
        {
            var activators = mappingSet?.ShiftActivators;
            if (activators == null) return false;
            for (int i = 0; i < activators.Count; i++)
            {
                var a = activators[i];
                if (a == null) continue;
                if (string.Equals(a.LayerMask, activeMask, System.StringComparison.Ordinal))
                    return a.InheritUnmapped;
            }
            return false;
        }

        /// <summary>True when the engine evaluates <paramref name="row"/>
        /// with <paramref name="engaged"/> engaged on its slot, by the row
        /// pick of <see cref="ApplyMappingSetToGamepad"/> and
        /// <see cref="FindActiveRowForTarget"/>. On Base it is a Base row. On
        /// a layer it is a row of that layer with sources, or a Base row when the
        /// layer inherits unmapped targets and has no row with sources or a
        /// NoInherit row for the target. The hooks eat a row's inputs only
        /// while this holds (InputService.CollectSuppressedInputs).</summary>
        internal static bool RowReadsUnder(MappingSet mappingSet, MappingRow row, string engaged)
        {
            if (row == null) return false;
            string rowLayer = row.LayerMask ?? "Base";
            if (string.IsNullOrEmpty(engaged) || string.Equals(engaged, "Base", System.StringComparison.Ordinal))
                return string.Equals(rowLayer, "Base", System.StringComparison.Ordinal);
            if (string.Equals(rowLayer, engaged, System.StringComparison.Ordinal))
                return row.Sources != null && row.Sources.Count > 0;
            return string.Equals(rowLayer, "Base", System.StringComparison.Ordinal)
                   && LayerLetsBaseRowThrough(mappingSet, engaged, row.Target);
        }

        /// <summary>True when the engine evaluates <paramref name="row"/>
        /// whatever layer its slot engages: a Base row on a set with no
        /// layer, or one every layer the set can engage (each activator's
        /// layer and the layers of its Cycle) lets through. The hooks eat
        /// such a row's inputs from the static set.</summary>
        internal static bool RowReadsOnEveryLayer(MappingSet mappingSet, MappingRow row)
        {
            if (row == null || !string.Equals(row.LayerMask ?? "Base", "Base", System.StringComparison.Ordinal))
                return false;
            var activators = mappingSet?.ShiftActivators;
            if (activators == null) return true;
            for (int i = 0; i < activators.Count; i++)
            {
                var a = activators[i];
                if (a == null) continue;
                if (!LayerLetsBaseRowThrough(mappingSet, a.LayerMask, row.Target)) return false;
                if (string.IsNullOrEmpty(a.CycleLayers)) continue;
                foreach (string layer in a.CycleLayers.Split('|', System.StringSplitOptions.RemoveEmptyEntries))
                    if (!LayerLetsBaseRowThrough(mappingSet, layer, row.Target)) return false;
            }
            return true;
        }

        /// <summary>True when a Base row for <paramref name="target"/> stays
        /// live with <paramref name="layerMask"/> engaged: Base itself, or a
        /// layer that inherits unmapped targets and does not cover this one
        /// (the cover rule of <see cref="ApplyMappingSetToGamepad"/>).</summary>
        private static bool LayerLetsBaseRowThrough(MappingSet mappingSet, string layerMask, string target)
        {
            if (string.IsNullOrEmpty(layerMask) || string.Equals(layerMask, "Base", System.StringComparison.Ordinal))
                return true;
            if (!LayerInheritsUnmapped(mappingSet, layerMask)) return false;
            var rows = mappingSet.Rows;
            if (rows == null) return true;
            int count = rows.Count;
            for (int i = 0; i < count && i < rows.Count; i++)
            {
                var r = rows[i];
                if (r == null) continue;
                if (!string.Equals(r.LayerMask, layerMask, System.StringComparison.Ordinal)) continue;
                if (!string.Equals(r.Target, target, System.StringComparison.Ordinal)) continue;
                if ((r.Sources != null && r.Sources.Count > 0) || r.NoInherit) return false;
            }
            return true;
        }

        // ── DC20: menu commits made by leaving a layer ──
        //
        // A layered menu sees its layer end one frame late, once
        // GetEngagedLayerMask names another layer, and Touch Release commits
        // on that disengage: Steam's mode-shift-end commit. Every row lookup
        // here reads the layer engaged NOW, so the rows the departed layer
        // reads, where an imported menu's cell bindings live, never saw the
        // commit. The passes below evaluate that one commit on the layer it
        // was made in: the row each target reads under that layer, through
        // the same row evaluators, with every source but the committed cell
        // at rest. The rest of the frame keeps the new layer.

        [ThreadStatic] private static MappingRow t_exitCommitRow;
        [ThreadStatic] private static List<MappingSource> t_exitCommitRest;
        [ThreadStatic] private static string[] t_exitCommitLayers;
        [ThreadStatic] private static MappingRow[] t_exitCommitTargetRows;
        [ThreadStatic] private static string[] t_exitCommitTargetLayers;

        /// <summary>True when <paramref name="src"/> reads a cell whose live
        /// commit leaving <paramref name="layer"/> made: as its input, as the
        /// Up or Down key of an Incremental or Ramp source, or, on an Invert
        /// on Hold modifier, as the button that inverts the row. A key source
        /// reads its keys alone, so the Descriptor a kind change left on it
        /// is no input.</summary>
        private static bool ReadsLayerExitCommit(MappingSource src, string layer, int slotIndex, long nowMs)
        {
            if (src == null) return false;
            if (SourceEvaluator.UsesUpDownKeys(src))
                return IsLayerExitCommitCell(src.ParamUp, layer, slotIndex, nowMs)
                       || IsLayerExitCommitCell(src.ParamDown, layer, slotIndex, nowMs);
            return IsLayerExitCommitCell(IsRowModifierSource(src) ? src.ParamModifier : src.Descriptor,
                layer, slotIndex, nowMs);
        }

        /// <summary>True when the commit of <paramref name="layer"/> reaches
        /// <paramref name="row"/>: the row reads the committed cell, it is the
        /// row its target reads under that layer (the lookup
        /// <see cref="FindRowUnderLayer"/> makes), and the engaged layer does
        /// not read it already. That is the departed layer's own row, or a
        /// Base row the layer let through and the engaged layer does not.
        /// <paramref name="activeMask"/> is never <paramref name="layer"/>.</summary>
        private static bool LayerExitCommitReaches(MappingSet mappingSet, MappingRow row, string layer,
            string activeMask, int slotIndex, long nowMs)
        {
            if (row == null || string.IsNullOrEmpty(row.Target)) return false;
            bool isBase = string.Equals(row.LayerMask ?? "Base", "Base", System.StringComparison.Ordinal);
            if (!isBase && !string.Equals(row.LayerMask, layer, System.StringComparison.Ordinal)) return false;
            bool baseEngaged = string.IsNullOrEmpty(activeMask)
                || string.Equals(activeMask, "Base", System.StringComparison.Ordinal);
            if (isBase && baseEngaged) return false;

            var sources = row.Sources;
            if (sources == null) return false;
            bool reads = false;
            for (int i = 0; i < sources.Count && !reads; i++)
                reads = ReadsLayerExitCommit(sources[i], layer, slotIndex, nowMs);
            if (!reads) return false;

            if (!ReferenceEquals(FindRowUnderLayer(mappingSet, row.Target, layer, out _), row)) return false;
            if (isBase)
            {
                var readNow = FindRowUnderLayer(mappingSet, row.Target, activeMask, out _);
                if (readNow != null
                    && string.Equals(readNow.LayerMask ?? "Base", "Base", System.StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        /// <summary>True when <paramref name="descriptor"/> is a menu cell
        /// whose live commit leaving <paramref name="layer"/> made (DC20).</summary>
        private static bool IsLayerExitCommitCell(string descriptor, string layer, int slotIndex, long nowMs)
            => SourceCoercion.TryParseMenuItem(descriptor, out int menuId, out int itemIndex)
               && string.Equals(LayerExitCommitLayer(slotIndex, menuId, itemIndex, nowMs), layer,
                   System.StringComparison.Ordinal);

        /// <summary>The row as its layer-exit commit reads it: each source
        /// that reads the committed cell as it is, every other source a
        /// stand-in at rest. An Incremental or Ramp source whose key is the
        /// cell is read from a copy that keeps that key alone, because its
        /// other key is another input of the departed layer. A stand-in keeps
        /// its source's place, its input or modifier class, its device and
        /// its Invert, so Custom positions, per-source runtime state and the
        /// bipolar pair line up with the real row. It reads nothing: a Direct
        /// source with no descriptor reads rest, and an Invert on Hold with no
        /// modifier never inverts. The row's settings come across through
        /// <see cref="MappingRow.CopySettingsTo"/>, the copy every row-to-row
        /// lane takes, so a setting added later reaches the commit too. One
        /// per thread, rebuilt on every use.</summary>
        private static MappingRow LayerExitCommitStandIn(MappingRow row, string layer, int slotIndex, long nowMs)
        {
            var standIn = t_exitCommitRow ??= new MappingRow();
            var pool = t_exitCommitRest ??= new List<MappingSource>(8);
            standIn.Target = row.Target;
            standIn.LayerMask = row.LayerMask;
            standIn.SuppressBipolarPair = row.SuppressBipolarPair;
            row.CopySettingsTo(standIn);
            var list = standIn.Sources;
            list.Clear();
            var srcs = SnapshotSources(row, out int count);
            for (int i = 0; i < count; i++)
            {
                var src = srcs[i];
                if (src == null || ReadsLayerExitCommit(src, layer, slotIndex, nowMs))
                {
                    list.Add(src == null || !SourceEvaluator.UsesUpDownKeys(src)
                        ? src : CommittedKeysOnly(src, layer, slotIndex, nowMs));
                    continue;
                }
                while (pool.Count <= i) pool.Add(new MappingSource());
                var rest = pool[i];
                rest.Kind = IsRowModifierSource(src) ? "InvertOnHold" : "Direct";
                rest.DeviceGuid = src.DeviceGuid;
                rest.Invert = src.Invert;
                list.Add(rest);
            }
            return standIn;
        }

        /// <summary>A copy of the key source <paramref name="src"/> with each
        /// key that is not the cell committed by leaving
        /// <paramref name="layer"/> emptied, so it reads released. A source
        /// whose two keys are both the cell keeps both. Its accumulator is
        /// keyed by the row's target and the source's place, so the copy
        /// steps the departed row's value. The row the engaged layer reads
        /// for the target shares that accumulator where it has a key source
        /// in the same place, and it ticks first in the frame, so each
        /// evaluation of a stand-in runs as a read of its layer's commit
        /// (SourceKindRuntime.UseCommitLayer): a reader of its own, whose
        /// key is read though the engaged row ticked first. The value is
        /// stepped once a frame with the keys of every reader, so the
        /// committed key steps it past the engaged row's rest, and a key
        /// both rows hold steps it once.</summary>
        private static MappingSource CommittedKeysOnly(MappingSource src, string layer, int slotIndex, long nowMs)
        {
            var keys = src.Clone();
            if (!IsLayerExitCommitCell(keys.ParamUp, layer, slotIndex, nowMs)) keys.ParamUp = "";
            if (!IsLayerExitCommitCell(keys.ParamDown, layer, slotIndex, nowMs)) keys.ParamDown = "";
            return keys;
        }

        /// <summary>The gamepad row loop's layer-exit pass. Each row a live
        /// commit reaches runs through the per-target row evaluator on its
        /// stand-in and merges into its target the way a second contributor
        /// does: a button ORs in, an axis or trigger keeps the larger value.
        /// A Base row that the commits of two departed layers both reach
        /// merges once per layer, as the per-target evaluators take it
        /// (<see cref="LayerExitCommitRowsForTarget"/>). The row evaluators
        /// read each source on its own device, so every device pass computes
        /// the same value, and Step 4's merge across the passes keeps it
        /// once.</summary>
        private static void ApplyLayerExitCommitRows(CustomInputState state, MappingSet mappingSet,
            MappingRow[] rows, int count, string activeMask, string thisDeviceGuid, int threshold,
            int slotIndex, ref Gamepad gp)
        {
            long nowMs = MenuClock.NowMs;
            if (!HasLayerExitCommit(slotIndex, nowMs)) return;
            int layerCount = LayerExitCommitLayers(slotIndex, activeMask, nowMs, ref t_exitCommitLayers);
            var layers = t_exitCommitLayers;
            for (int r = 0; r < count; r++)
            {
                var row = rows[r];
                if (row == null || string.IsNullOrEmpty(row.Target)) continue;
                if (MappingSetMigrator.IsMotionAxisTarget(row.Target)
                    || MappingSetMigrator.IsPressureTarget(row.Target)
                    || string.Equals(row.Target, "DPad", System.StringComparison.Ordinal))
                    continue;
                for (int l = 0; l < layerCount; l++)
                {
                    string layer = layers[l];
                    if (!LayerExitCommitReaches(mappingSet, row, layer, activeMask, slotIndex, nowMs)) continue;
                    var standIn = LayerExitCommitStandIn(row, layer, slotIndex, nowMs);
                    using var commit = SourceKindRuntime.UseCommitLayer(layer);
                    switch (TargetKindResolver.Resolve(row.Target))
                    {
                        case TargetKind.Button:
                        case TargetKind.PovDirection:
                            if (EvaluateButtonRow(state, standIn, thisDeviceGuid, slotIndex, row.Target,
                                    threshold, out bool pressed) && pressed)
                                WriteBoolTarget(row.Target, true, ref gp);
                            break;
                        case TargetKind.BipolarAxis:
                            if (EvaluateBipolarAxisRow(state, standIn, thisDeviceGuid, slotIndex, row.Target,
                                    out short axis))
                            {
                                float v = System.Math.Max(-1f, axis / 32767f);
                                if (System.Math.Abs(v) > System.Math.Abs(ReadBipolarAxisTarget(row.Target, gp)))
                                    WriteBipolarAxisTarget(row.Target, v, ref gp);
                            }
                            break;
                        case TargetKind.Trigger:
                            if (EvaluateRawTriggerRow(state, standIn, thisDeviceGuid, slotIndex, row.Target,
                                    out short pull))
                            {
                                float v = (pull - short.MinValue) / 65535f;
                                if (v > ReadTriggerTarget(row.Target, gp))
                                    WriteTriggerTarget(row.Target, v, ref gp);
                            }
                            break;
                    }
                }
            }
        }

        /// <summary>The rows live layer-exit commits reach for
        /// <paramref name="targetName"/>, at most one per commit layer, in
        /// <c>t_exitCommitTargetRows</c> with each layer beside it in
        /// <c>t_exitCommitTargetLayers</c>. Returns how many.</summary>
        private static int LayerExitCommitRowsForTarget(MappingSet mappingSet, string targetName,
            int slotIndex, long nowMs)
        {
            if (mappingSet == null || string.IsNullOrEmpty(targetName)
                || !HasLayerExitCommit(slotIndex, nowMs))
                return 0;
            string activeMask = GetEngagedLayerMask(slotIndex, mappingSet);
            int layerCount = LayerExitCommitLayers(slotIndex, activeMask, nowMs, ref t_exitCommitLayers);
            if (layerCount == 0) return 0;
            var layers = t_exitCommitLayers;
            var rows = t_exitCommitTargetRows;
            var rowLayers = t_exitCommitTargetLayers;
            if (rows == null || rows.Length < layerCount)
            {
                rows = t_exitCommitTargetRows = new MappingRow[System.Math.Max(2, layerCount)];
                rowLayers = t_exitCommitTargetLayers = new string[rows.Length];
            }
            int n = 0;
            for (int l = 0; l < layerCount; l++)
            {
                var row = FindRowUnderLayer(mappingSet, targetName, layers[l], out _);
                if (!LayerExitCommitReaches(mappingSet, row, layers[l], activeMask, slotIndex, nowMs)) continue;
                rows[n] = row;
                rowLayers[n] = layers[l];
                n++;
            }
            return n;
        }

        /// <summary>True when a live layer-exit commit presses the button
        /// target <paramref name="targetName"/>.</summary>
        private static bool LayerExitCommitPressesButton(CustomInputState state, MappingSet mappingSet,
            string thisDeviceGuid, int slotIndex, string targetName, int threshold)
        {
            long nowMs = MenuClock.NowMs;
            int n = LayerExitCommitRowsForTarget(mappingSet, targetName, slotIndex, nowMs);
            for (int i = 0; i < n; i++)
            {
                var standIn = LayerExitCommitStandIn(t_exitCommitTargetRows[i], t_exitCommitTargetLayers[i],
                    slotIndex, nowMs);
                using var commit = SourceKindRuntime.UseCommitLayer(t_exitCommitTargetLayers[i]);
                if (EvaluateButtonRow(state, standIn, thisDeviceGuid, slotIndex, targetName, threshold,
                        out bool pressed) && pressed)
                    return true;
            }
            return false;
        }

        /// <summary>The largest deflection live layer-exit commits give the
        /// bipolar-axis target <paramref name="targetName"/>, in the
        /// evaluator's signed-short form, and <paramref name="row"/>, the
        /// departed layer's own row that gave it (never the reused stand-in).
        /// False when no commit reaches the target.</summary>
        private static bool TryLayerExitCommitAxis(CustomInputState state, MappingSet mappingSet,
            string thisDeviceGuid, int slotIndex, string targetName, bool stickX, out short value, out MappingRow row)
        {
            value = 0;
            row = null;
            long nowMs = MenuClock.NowMs;
            int n = LayerExitCommitRowsForTarget(mappingSet, targetName, slotIndex, nowMs);
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var standIn = LayerExitCommitStandIn(t_exitCommitTargetRows[i], t_exitCommitTargetLayers[i],
                    slotIndex, nowMs);
                using var commit = SourceKindRuntime.UseCommitLayer(t_exitCommitTargetLayers[i]);
                if (!EvaluateBipolarAxisRow(state, standIn, thisDeviceGuid, slotIndex, targetName, out short v, stickX))
                    continue;
                if (!found || System.Math.Abs((int)v) > System.Math.Abs((int)value))
                {
                    value = v;
                    row = t_exitCommitTargetRows[i];
                }
                found = true;
            }
            return found;
        }

        /// <summary>The deepest pull live layer-exit commits give the trigger
        /// target <paramref name="targetName"/>, in the Extended signed-short
        /// form. False when no commit reaches it.</summary>
        private static bool TryLayerExitCommitTrigger(CustomInputState state, MappingSet mappingSet,
            string thisDeviceGuid, int slotIndex, string targetName, out short value)
        {
            value = short.MinValue;
            long nowMs = MenuClock.NowMs;
            int n = LayerExitCommitRowsForTarget(mappingSet, targetName, slotIndex, nowMs);
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var standIn = LayerExitCommitStandIn(t_exitCommitTargetRows[i], t_exitCommitTargetLayers[i],
                    slotIndex, nowMs);
                using var commit = SourceKindRuntime.UseCommitLayer(t_exitCommitTargetLayers[i]);
                if (!EvaluateRawTriggerRow(state, standIn, thisDeviceGuid, slotIndex, targetName, out short v))
                    continue;
                if (!found || v > value) value = v;
                found = true;
            }
            return found;
        }

        /// <summary>The value <see cref="WriteBipolarAxisTarget"/> last wrote,
        /// in the same [-1, +1] frame, Y included.</summary>
        private static float ReadBipolarAxisTarget(string target, in Gamepad gp) => target switch
        {
            "LeftThumbAxisX" => gp.ThumbLX / 32767f,
            "LeftThumbAxisY" => -gp.ThumbLY / 32767f,
            "RightThumbAxisX" => gp.ThumbRX / 32767f,
            "RightThumbAxisY" => -gp.ThumbRY / 32767f,
            _ => 0f,
        };

        /// <summary>The value <see cref="WriteTriggerTarget"/> last wrote, 0 to 1.</summary>
        private static float ReadTriggerTarget(string target, in Gamepad gp) => target switch
        {
            "LeftTrigger" => gp.LeftTrigger / 65535f,
            "RightTrigger" => gp.RightTrigger / 65535f,
            _ => 0f,
        };

        /// <summary>Evaluates a button-class target through the per-VC
        /// MappingSet. <paramref name="value"/> = final combined bool;
        /// returns <c>false</c> when no row exists for the target (caller
        /// should fall back to legacy per-device descriptor lookup).</summary>
        public static bool TryEvaluateMappingSetButton(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, int globalAxisToButtonThreshold,
            out bool value)
        {
            bool owned = TryEvaluateMappingSetButtonCore(state, mappingSet, thisDeviceGuid,
                slotIndex, targetName, globalAxisToButtonThreshold, out value);
            // DC20: a menu commit made by leaving a layer presses the target
            // its row has under that layer too. A press only: one that reads
            // nothing leaves the target to the row above, legacy fallback
            // included.
            if (LayerExitCommitPressesButton(state, mappingSet, thisDeviceGuid, slotIndex,
                    targetName, globalAxisToButtonThreshold))
            {
                value = true;
                return true;
            }
            return owned;
        }

        private static bool TryEvaluateMappingSetButtonCore(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, int globalAxisToButtonThreshold,
            out bool value)
        {
            value = false;
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out bool shiftSuppressed);
            if (shiftSuppressed) return true; // shift layer forces this target off; skip legacy fallback
            return EvaluateButtonRow(state, row, thisDeviceGuid, slotIndex, targetName,
                globalAxisToButtonThreshold, out value);
        }

        /// <summary>The button evaluation of the row the lookup picked. A
        /// layer-exit commit's stand-in row (DC20) runs through it too.</summary>
        private static bool EvaluateButtonRow(
            CustomInputState state, MappingRow row, string thisDeviceGuid,
            int slotIndex, string targetName, int globalAxisToButtonThreshold,
            out bool value)
        {
            value = false;
            if (row == null || row.Sources == null || row.Sources.Count == 0)
                return false;

            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            double dt = (slotIndex >= 0 && slotIndex < _lastEvalTime.Length)
                ? CurrentFrameDelta(slotIndex) : 0;

            int contribCount = CountContributingSources(row);
            if (contribCount == 0) return false;
            bool isMultiSource = contribCount > 1;
            bool isCustom = row.CombineMode == "Custom";

            if (isMultiSource)
            {
                var positional = BuildCustomContribsForButton(row, slotIndex, globalAxisToButtonThreshold, dt, state, thisDeviceGuid);
                if (positional.Count == 0) return false;
                if (isCustom)
                {
                    value = EvaluateCustomBoolean(row, positional);
                }
                else
                {
                    var bools = _contribBoolBuf ??= new List<bool>(8);
                    bools.Clear();
                    for (int bi = 0; bi < positional.Count; bi++) bools.Add(positional[bi] > 0.5f);
                    value = CombineHelper.CombineButton(row.CombineMode, bools);
                }
                if (value) StampLayerActivity(slotIndex, row);
                return true;
            }

            // Single source: evaluate cross-device (the source's own DeviceGuid
            // wins, not necessarily the device we're currently processing).
            var src = FirstContributingSource(row);
            if (src == null) return false;
            // Consume/postpone parity with the gamepad lane and the
            // multi-source builders (2026-07-25 audit): a suppressed
            // source reads RELEASED, and the row still OWNS the target.
            // Returning false instead would fall through to the legacy
            // per-target descriptor read, which has no suppression check
            // and would leak the very press being consumed.
            if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false))
                return true;
            CustomInputState devState;
            if (string.IsNullOrEmpty(src.DeviceGuid))
            {
                // (#431) A pass device that never answers "(Any Device)",
                // or lacks an axis the source reads, reads rest, the
                // offline-pinned shape below. A Web Menus phone alone on
                // the slot still reads its menu cells (#471), and any pass
                // reads a key source on a slot no device answers for.
                if (!AnswersAnyDeviceRead(thisDeviceGuid, src, state)
                    && !StandsInForAnyDevice(src, thisDeviceGuid, slotIndex, state)) return true;
                devState = state;
            }
            else
            {
                devState = LookupDeviceState(src.DeviceGuid);
                // Offline-contributes-zero contract: a source PINNED to a
                // device that is not online contributes REST. Falling back
                // to the CURRENT pass's state evaluated another device's
                // row against this device's input (a keyboard's zeroed
                // unsigned axes read as full-negative deflection, the
                // off-center-at-rest report). The row still owns the
                // target, so return true with the rest value.
                if (devState == null) return true;
            }
            value = SourceEvaluator.EvaluateForButtonTarget(
                devState, src, globalAxisToButtonThreshold,
                slotIndex, targetName, 0, slotRuntime, dt,
                evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask);
            if (value) StampLayerActivity(slotIndex, row);
            return true;
        }

        /// <summary>Evaluates a bipolar-axis target through the per-VC
        /// MappingSet. <paramref name="value"/> = combined float clamped to
        /// [-1, +1] converted to signed short (-32768..32767); returns
        /// <c>false</c> when no row exists. <paramref name="stickX"/> says that
        /// a raw axis is the X of a stick (SourceEvaluator's stickX).</summary>
        public static bool TryEvaluateMappingSetBipolarAxis(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value, bool stickX = false)
            => TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid, slotIndex, targetName,
                out value, out _, stickX);

        /// <summary><see cref="TryEvaluateMappingSetBipolarAxis(CustomInputState, MappingSet, string, int, string, out short, bool)"/>
        /// with <paramref name="commitRow"/>, the departed layer's row when a
        /// layer-exit commit gives the value (DC20), and null when the row the
        /// engaged layer reads gives it. The motion stage shapes the value
        /// with the settings of the row that gave it.</summary>
        internal static bool TryEvaluateMappingSetBipolarAxis(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value, out MappingRow commitRow, bool stickX = false)
        {
            commitRow = null;
            bool owned = TryEvaluateMappingSetBipolarAxisCore(state, mappingSet, thisDeviceGuid,
                slotIndex, targetName, stickX, out value);
            // DC20: a layer-exit commit's row merges in like a second
            // contributor, the larger deflection winning.
            if (TryLayerExitCommitAxis(state, mappingSet, thisDeviceGuid, slotIndex, targetName, stickX,
                    out short commit, out var departed)
                && System.Math.Abs((int)commit) > System.Math.Abs((int)value))
            {
                value = commit;
                commitRow = departed;
                return true;
            }
            return owned;
        }

        private static bool TryEvaluateMappingSetBipolarAxisCore(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, bool stickX,
            out short value)
        {
            value = 0;
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out bool shiftSuppressed);
            if (shiftSuppressed) return true; // shift layer forces this target off; skip legacy fallback
            return EvaluateBipolarAxisRow(state, row, thisDeviceGuid, slotIndex, targetName, out value, stickX);
        }

        /// <summary>The bipolar-axis evaluation of the row the lookup picked.
        /// A layer-exit commit's stand-in row (DC20) runs through it too.</summary>
        private static bool EvaluateBipolarAxisRow(
            CustomInputState state, MappingRow row, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value, bool stickX = false)
        {
            value = 0;
            if (row == null || row.Sources == null || row.Sources.Count == 0)
                return false;

            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            double dt = (slotIndex >= 0 && slotIndex < _lastEvalTime.Length)
                ? CurrentFrameDelta(slotIndex) : 0;

            int contribCount = CountContributingSources(row);
            if (contribCount == 0) return false;
            bool isMultiSource = contribCount > 1;
            bool isCustom = row.CombineMode == "Custom";
            float combined;
            SourceCoercion.PassedEasyAim = false;
            // Read before the sources, for From the Game's Force on a travel
            // source. The axis takes the value unnegated.
            bool invertHeld = IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, isMultiSource || RowValueIgnoresThePass(row));
            double rowSign = invertHeld ? -1.0 : 1.0;

            if (isMultiSource && MouseRowStick(row, slotIndex, out float stickShare))
            {
                combined = ClampBipolar(stickShare);
            }
            else if (isMultiSource)
            {
                var positional = BuildCustomContribsForBipolarAxis(row, slotIndex, dt, state, thisDeviceGuid, rowSign, stickX);
                if (positional.Count == 0) return false;
                combined = isCustom
                    ? ClampBipolar(EvaluateCustomFloat(row, positional))
                    : ClampBipolar(CombineHelper.CombineAxis(row.CombineMode, positional));
            }
            else
            {
                var src = FirstContributingSource(row);
                if (src == null) return false;
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                {
                    // Consume/postpone parity (2026-07-25 audit): the row
                    // owns the target and the suppressed source reads
                    // centered, matching the multi-source builder's
                    // contribute-zero. Never return false here. The legacy
                    // fallback has no suppression check and would leak.
                    combined = 0f;
                }
                else
                {
                    CustomInputState devState;
                    if (string.IsNullOrEmpty(src.DeviceGuid))
                    {
                        // (#431) A pass device that never answers "(Any Device)",
                        // or lacks an axis the source reads, reads rest, the
                        // offline-pinned shape below. A Web Menus phone alone on
                        // the slot still reads its menu cells (#471), and any pass
                        // reads a key source on a slot no device answers for.
                        if (!AnswersAnyDeviceRead(thisDeviceGuid, src, state, stickRead: true)
                            && !StandsInForAnyDevice(src, thisDeviceGuid, slotIndex, state, stickRead: true)) return true;
                        devState = state;
                    }
                    else
                    {
                        devState = LookupDeviceState(src.DeviceGuid);
                        // Offline-contributes-zero (see the button branch):
                        // rest for a bipolar axis is centered 0, which the
                        // caller's pre-initialized value already holds.
                        if (devState == null) return true;
                    }
                    combined = ClampBipolar(SourceEvaluator.EvaluateForBipolarAxisTarget(
                        devState, src, slotIndex, targetName, 0, slotRuntime, dt,
                        evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask, rowSign: rowSign, stickX: stickX, motionResponse: row.MotionResponse));
                }
            }

            if (invertHeld) combined = -combined;
            if (System.Math.Abs(combined) > 0.10f) StampLayerActivity(slotIndex, row);
            if (SourceCoercion.PassedEasyAim) NoteStickWithoutGyro(state, row, thisDeviceGuid, slotIndex, dt, rowSign, invertHeld, stickX);

            // Map [-1..+1] → signed short with the same convention legacy
            // MapToThumbAxisWithNeg uses: -1 → short.MinValue, +1 → short.MaxValue.
            if (combined <= -1f) value = short.MinValue;
            else if (combined >= 1f) value = short.MaxValue;
            else value = (short)(combined * 32767f);
            return true;
        }

        /// <summary>Evaluates a touchpad-passthrough X/Y target with
        /// per-source gating: a touchpad-class source (descriptor starts
        /// with "Touchpad ") contributes ONLY while its paired
        /// TouchpadDown is true on its device's state. An idle touchpad's
        /// stale finger position can't pollute the combine: Average,
        /// MaxAbs, Sum and the other modes see active sources only.
        /// Non-touchpad sources (sticks / buttons / POVs mapped to a
        /// touchpad target) are always considered active (sticks at rest
        /// read 0 and don't "win" the combine the way a stale touchpad
        /// position would).
        ///
        /// <para>Custom mode receives every source plus a parallel
        /// active-flag channel (<c>aD..zD</c> in the formula language)
        /// so the formula can implement its own gating
        /// (e.g. <c>aD ? a : (bD ? b : 0.5)</c>).</para>
        ///
        /// <para>Returns <c>false</c> when zero sources are active, so
        /// the touchpad output path can hold the last position, the
        /// natural sticky behavior of a single physical touchpad.</para>
        ///
        /// <para><paramref name="defaultFingerIdx"/> is the finger slot
        /// the OUTPUT target represents (0 for X1/Y1, 1 for X2/Y2). It's
        /// used as the fallback finger index when a source's descriptor
        /// is the bare "Touchpad" prefix form without an explicit Finger
        /// number. Current callers always pass parseable descriptors, so
        /// this is purely defensive.</para>
        ///
        /// <para>A menu commit made by leaving a layer (DC20) merges in the
        /// way it does on the sibling evaluators: the departed layer's row
        /// for the target gives the larger deflection, and the target holds
        /// no old position over the commit's pulse.</para></summary>
        public static bool TryEvaluateMappingSetTouchpadAxis(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, int defaultFingerIdx,
            out short value)
        {
            bool owned = TryEvaluateMappingSetTouchpadAxisCore(state, mappingSet, thisDeviceGuid,
                slotIndex, targetName, defaultFingerIdx, out value);
            if (TryLayerExitCommitTouchpadAxis(state, mappingSet, thisDeviceGuid, slotIndex, targetName,
                    defaultFingerIdx, out short commit)
                && (!owned || System.Math.Abs((int)commit) > System.Math.Abs((int)value)))
            {
                value = commit;
                return true;
            }
            return owned;
        }

        private static bool TryEvaluateMappingSetTouchpadAxisCore(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, int defaultFingerIdx,
            out short value)
        {
            value = 0;
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out bool shiftSuppressed);
            if (shiftSuppressed) return true; // shift layer forces this target off; skip legacy fallback
            return EvaluateTouchpadAxisRow(state, row, thisDeviceGuid, slotIndex, targetName,
                defaultFingerIdx, out value);
        }

        /// <summary>The deepest deflection live layer-exit commits give the
        /// touchpad-passthrough target <paramref name="targetName"/>. False
        /// when no commit reaches it, or none of its rows has an active
        /// source.</summary>
        private static bool TryLayerExitCommitTouchpadAxis(CustomInputState state, MappingSet mappingSet,
            string thisDeviceGuid, int slotIndex, string targetName, int defaultFingerIdx, out short value)
        {
            value = 0;
            long nowMs = MenuClock.NowMs;
            int n = LayerExitCommitRowsForTarget(mappingSet, targetName, slotIndex, nowMs);
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var standIn = LayerExitCommitStandIn(t_exitCommitTargetRows[i], t_exitCommitTargetLayers[i],
                    slotIndex, nowMs);
                using var commit = SourceKindRuntime.UseCommitLayer(t_exitCommitTargetLayers[i]);
                if (!EvaluateTouchpadAxisRow(state, standIn, thisDeviceGuid, slotIndex, targetName,
                        defaultFingerIdx, out short v))
                    continue;
                if (!found || System.Math.Abs((int)v) > System.Math.Abs((int)value)) value = v;
                found = true;
            }
            return found;
        }

        /// <summary>The touchpad-passthrough evaluation of the row the lookup
        /// picked, the gating <see cref="TryEvaluateMappingSetTouchpadAxis"/>
        /// describes. A layer-exit commit's stand-in row (DC20) runs through
        /// it too. False when the row has no active source.</summary>
        private static bool EvaluateTouchpadAxisRow(
            CustomInputState state, MappingRow row, string thisDeviceGuid,
            int slotIndex, string targetName, int defaultFingerIdx,
            out short value)
        {
            value = 0;
            if (row == null || row.Sources == null || row.Sources.Count == 0) return false;

            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            double dt = (slotIndex >= 0 && slotIndex < _lastEvalTime.Length)
                ? CurrentFrameDelta(slotIndex) : 0;

            var sources = SnapshotSources(row, out int sourcesCount);
            var values = _contribFloatBuf ??= new List<float>(8);
            values.Clear();
            var flags = _contribFlagsBuf ??= new List<float>(8);
            flags.Clear();
            int activeCount = 0;
            // A finger down is output whatever its position, the center
            // included (#206 auto-cancel).
            bool fingerDown = false;
            // Read before the sources, for From the Game's Force on a travel
            // source. The axis takes the value unnegated.
            bool touchpadInvertHeld = IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, RowValueIgnoresThePass(row));
            double touchpadRowSign = touchpadInvertHeld ? -1.0 : 1.0;

            for (int i = 0; i < sourcesCount; i++)
            {
                var src = sources[i];
                if (IsRowModifierSource(src)) continue;
                if (src == null || SourceEvaluator.IsUnmappedDirect(src))
                { values.Add(0f); flags.Add(0f); continue; }
                // Consume/postpone parity (2026-07-25 audit): a suppressed
                // source reads INACTIVE, exactly like a lifted finger or an
                // offline device. The other evaluators check this too; the
                // touchpad loop was the one family member with no check at
                // all. All-sources-suppressed then lands in the existing
                // activeCount==0 hold-last-position contract.
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                { values.Add(0f); flags.Add(0f); continue; }

                CustomInputState devState;
                if (string.IsNullOrEmpty(src.DeviceGuid))
                {
                    // (#431) A pass device that never answers "(Any Device)",
                    // or lacks an axis the source reads, reads rest, the
                    // offline-pinned shape below. A Web Menus phone alone on
                    // the slot still reads its menu cells (#471), and any pass
                    // reads a key source on a slot no device answers for.
                    if (!AnswersAnyDeviceRead(thisDeviceGuid, src, state, stickRead: true)
                        && !StandsInForAnyDevice(src, thisDeviceGuid, slotIndex, state, stickRead: true))
                    { values.Add(0f); flags.Add(0f); continue; }
                    devState = state;
                }
                else
                {
                    devState = LookupDeviceState(src.DeviceGuid);
                    // Offline-contributes-zero: a pinned source whose
                    // device is offline contributes centered/inactive,
                    // never an evaluation against the wrong device.
                    if (devState == null) { values.Add(0f); flags.Add(0f); continue; }
                }

                // "Active" = currently contributing useful data. A source is
                // gated on its finger only when it reads a touch position:
                // the Descriptor an Incremental or Ramp source kept is none.
                bool isActive;
                bool isTouchpadSrc = KindReadsDescriptor(src.Kind, stickRead: true)
                    && !string.IsNullOrEmpty(src.Descriptor)
                    && src.Descriptor.StartsWith("Touchpad ", System.StringComparison.Ordinal);
                if (isTouchpadSrc)
                {
                    // Parse pad + finger index from "Touchpad N Finger M X|Y".
                    var (padIdx, parsedFingerIdx) = ParseTouchpadPadFinger(src.Descriptor);
                    int fingerIdx = parsedFingerIdx >= 0 ? parsedFingerIdx : defaultFingerIdx;
                    var pad = devState?.Touchpads != null
                        && padIdx >= 0 && padIdx < devState.Touchpads.Length
                        ? devState.Touchpads[padIdx] : null;
                    isActive = pad != null
                        && fingerIdx >= 0
                        && fingerIdx < pad.MaxFingers
                        && pad.FingerDown[fingerIdx];
                    fingerDown |= isActive;
                }
                else
                {
                    // Non-touchpad sources (sticks, buttons, POVs) are
                    // always live — their natural rest value is 0 so they
                    // can't "win" a combine by being stale.
                    isActive = true;
                }

                float v = SourceEvaluator.EvaluateForBipolarAxisTarget(
                    devState ?? state, src, slotIndex, targetName, i, slotRuntime, dt,
                    evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask, rowSign: touchpadRowSign);

                values.Add(v);
                flags.Add(isActive ? 1f : 0f);
                if (isActive) activeCount++;
            }

            // No active source → caller holds the previous position.
            // Sticky-touchpad semantic, regardless of combine mode.
            if (activeCount == 0) return false;

            bool isCustom = row.CombineMode == "Custom";
            float combined;

            if (isCustom)
            {
                // Custom gets ALL sources + the aD..zD active-flag channel.
                // The formula author handles gating explicitly so positional
                // indices stay stable across frames (gating-by-skip would
                // shift a/b/c as fingers come and go, which is unusable).
                var compiled = GetOrCompileExpression(row);
                combined = ClampBipolar(compiled.Evaluate(values, flags));
            }
            else if (sourcesCount > 1)
            {
                // Built-in modes: filter to active sources only, then combine.
                var activeValues = _contribActiveBuf ??= new List<float>(8);
                activeValues.Clear();
                for (int i = 0; i < values.Count; i++)
                    if (flags[i] > 0.5f) activeValues.Add(values[i]);
                combined = ClampBipolar(CombineHelper.CombineAxis(row.CombineMode, activeValues));
            }
            else
            {
                // Single active source (guaranteed by activeCount>0 + Count==1).
                combined = ClampBipolar(values[0]);
            }

            if (touchpadInvertHeld) combined = -combined;
            if (fingerDown || System.Math.Abs(combined) > 0.10f) StampLayerActivity(slotIndex, row);

            if (combined <= -1f) value = short.MinValue;
            else if (combined >= 1f) value = short.MaxValue;
            else value = (short)(combined * 32767f);
            return true;
        }

        /// <summary>Evaluates a unipolar trigger-class target (Extended
        /// trigger slot) through the per-VC MappingSet. Returned value is
        /// in the same signed-short representation the Extended raw path
        /// uses: short.MinValue = released (0%), short.MaxValue = fully
        /// pressed (100%). Returns <c>false</c> when no row exists.</summary>
        public static bool TryEvaluateMappingSetRawTrigger(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value)
        {
            bool owned = TryEvaluateMappingSetRawTriggerCore(state, mappingSet, thisDeviceGuid,
                slotIndex, targetName, out value);
            // DC20: a layer-exit commit's row merges in, the deeper pull winning.
            if (TryLayerExitCommitTrigger(state, mappingSet, thisDeviceGuid, slotIndex, targetName,
                    out short commit)
                && commit > value)
            {
                value = commit;
                return true;
            }
            return owned;
        }

        private static bool TryEvaluateMappingSetRawTriggerCore(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value)
        {
            value = short.MinValue;
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out bool shiftSuppressed);
            if (shiftSuppressed) return true; // shift layer forces this target off; skip legacy fallback
            return EvaluateRawTriggerRow(state, row, thisDeviceGuid, slotIndex, targetName, out value);
        }

        /// <summary>The trigger evaluation of the row the lookup picked, in
        /// the Extended signed-short form. A layer-exit commit's stand-in row
        /// (DC20) runs through it too.</summary>
        private static bool EvaluateRawTriggerRow(
            CustomInputState state, MappingRow row, string thisDeviceGuid,
            int slotIndex, string targetName,
            out short value)
        {
            value = short.MinValue;
            if (row == null || row.Sources == null || row.Sources.Count == 0)
                return false;

            var slotRuntime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            double dt = (slotIndex >= 0 && slotIndex < _lastEvalTime.Length)
                ? CurrentFrameDelta(slotIndex) : 0;

            int contribCount = CountContributingSources(row);
            if (contribCount == 0) return false;
            bool isMultiSource = contribCount > 1;
            bool isCustom = row.CombineMode == "Custom";
            float combined;

            if (isMultiSource)
            {
                if (row.CombineMode == "StickTrim")
                {
                    // Stateful combine (#155), same intercept as the
                    // gamepad trigger site.
                    combined = ClampUnipolar(EvaluateStickTrim(row, slotIndex, dt, state, thisDeviceGuid));
                }
                else
                {
                    var positional = BuildCustomContribsForTrigger(row, slotIndex, dt, state, thisDeviceGuid);
                    if (positional.Count == 0) return false;
                    combined = isCustom
                        ? ClampUnipolar(EvaluateCustomFloat(row, positional))
                        : ClampUnipolar(CombineHelper.CombineAxis(row.CombineMode, positional));
                }
            }
            else
            {
                var src = FirstContributingSource(row);
                if (src == null) return false;
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false))
                {
                    // Consume/postpone parity (2026-07-25 audit): released,
                    // row still owns the target, and the value flows through
                    // InvertOnHold below exactly like the multi-source
                    // builder's contribute-zero. Never return false here.
                    // The legacy fallback has no suppression check.
                    combined = 0f;
                }
                else
                {
                    CustomInputState devState;
                    if (string.IsNullOrEmpty(src.DeviceGuid))
                    {
                        // (#431) A pass device that never answers "(Any Device)",
                        // or lacks an axis the source reads, reads rest, the
                        // offline-pinned shape below. A Web Menus phone alone on
                        // the slot still reads its menu cells (#471), and any pass
                        // reads a key source on a slot no device answers for.
                        if (!AnswersAnyDeviceRead(thisDeviceGuid, src, state)
                            && !StandsInForAnyDevice(src, thisDeviceGuid, slotIndex, state)) return true;
                        devState = state;
                    }
                    else
                    {
                        devState = LookupDeviceState(src.DeviceGuid);
                        // Offline-contributes-zero: trigger rest is released
                        // (the caller's pre-initialized value).
                        if (devState == null) return true;
                    }
                    combined = ClampUnipolar(SourceEvaluator.EvaluateForTriggerTarget(
                        devState, src, slotIndex, targetName, 0, slotRuntime, dt,
                        evaluatedDeviceGuid: thisDeviceGuid, layer: row.LayerMask));
                }
            }

            if (IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex, isMultiSource || RowValueIgnoresThePass(row))) combined = 1f - combined;
            if (combined > 0.05f) StampLayerActivity(slotIndex, row);

            // [0..+1] → signed short with short.MinValue = 0% (matches the
            // legacy MapToRawTriggerAxis convention).
            int ushortVal = (int)(combined * 65535f);
            if (ushortVal < 0) ushortVal = 0;
            if (ushortVal > 65535) ushortVal = 65535;
            // A pressure row keeps a positive result off released. Below one
            // step it truncated to 0, and HIDMaestro sends a pressed button
            // with no pressure behind it as a full press.
            if (ushortVal == 0 && combined > 0f
                && PadForge.Engine.Data.MappingSetMigrator.IsPressureTarget(targetName))
                ushortVal = 1;
            value = (short)(ushortVal + short.MinValue);
            return true;
        }

        /// <summary>Memoized pad/finger parse for "Touchpad N Finger M X|Y"
        /// descriptors, INCLUDING the region-windowed forms that carry a
        /// trailing window token ("... X Left", "... Y Upper", and the
        /// quadrant-in-half composes). Descriptors are immutable config
        /// vocabulary and this parse ran per touchpad source per row per
        /// poll, allocating a Split array each time (audit 1n). Finger is -1
        /// when the descriptor carries no explicit Finger clause, so the
        /// caller can substitute its own default. Capped like the Step 3
        /// descriptor cache so pathological configs stay bounded.
        ///
        /// <para>Matching an exact token count read the explicit finger only
        /// on the unwindowed five-token spelling. A windowed source then fell
        /// back to the caller's default finger and tested contact on the
        /// wrong finger. SourceCoercion.TryParseTouchpadAxis, the validated
        /// grammar, accepts five or six tokens, so the finger is read
        /// whenever the Finger clause is present and well formed.</para></summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            string, (int Pad, int Finger)> _touchpadPadFingerCache = new();

        private static (int Pad, int Finger) ParseTouchpadPadFinger(string descriptor)
        {
            if (_touchpadPadFingerCache.TryGetValue(descriptor, out var cached))
                return cached;

            int padIdx = 0;
            int fingerIdx = -1;
            var parts = descriptor.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && int.TryParse(parts[1], out int parsedPad))
                padIdx = parsedPad;
            if (parts.Length >= 5
                && string.Equals(parts[2], "Finger", System.StringComparison.Ordinal)
                && int.TryParse(parts[3], out int parsedFinger))
            {
                fingerIdx = parsedFinger;
            }
            var result = (padIdx, fingerIdx);
            if (_touchpadPadFingerCache.Count < 4096)
                _touchpadPadFingerCache[descriptor] = result;
            return result;
        }

        private static MappingExpression.Compiled GetOrCompileExpression(MappingRow row)
        {
            // The compiled AST is cached in a side dictionary keyed by
            // expression string so MappingRow stays a plain DTO. A typical
            // user has tens of rows with at most a handful of distinct
            // Custom expressions; the dictionary stays tiny.
            var key = row.CombineExpression ?? "";
            if (_compiledExpressions.TryGetValue(key, out var cached))
                return cached;

            var compiled = MappingExpression.Compile(key);
            _compiledExpressions[key] = compiled;
            return compiled;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, MappingExpression.Compiled>
            _compiledExpressions = new();

        // ─── Combined-DPad target ─────────────────────────────────────────

        private static void EvaluateCombinedDpad(
            CustomInputState state, MappingRow row, string thisDeviceGuid, int slotIndex, ref Gamepad gp)
        {
            // Per the migrator, combined-DPad target only emits when no
            // individual DPadUp/Down/Left/Right rows exist. Sources are
            // POV descriptors. Multi-source on combined DPad is not
            // exposed in the UI, but we tolerate it here by OR'ing each
            // direction across sources.
            bool up = false, down = false, left = false, right = false;
            // Capture once: a foreach over the live list throws
            // InvalidOperationException the moment the save path touches it.
            var dpadSources = row.Sources;
            if (dpadSources == null) return;
            foreach (var src in dpadSources)
            {
                // A row modifier (Invert on Hold) is no source, whatever
                // descriptor it kept, the row evaluators' rule. Nor is the
                // Descriptor an Incremental or Ramp source kept from an
                // earlier kind: it reads its keys, and this lane reads none.
                if (IsRowModifierSource(src) || !KindReadsDescriptor(src.Kind, stickRead: false)) continue;
                if (!SourceMatchesDevice(src, thisDeviceGuid, slotIndex, state)) continue;
                if (string.IsNullOrEmpty(src.Descriptor)) continue;
                // Suppression parity (audit 2026-07-25, C11): this was the
                // one row-source evaluator in the dispatch loop without the
                // consume/postpone gate, so a suppressed POV source still
                // wrote all four DPad bits.
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: false)) continue;
                // Construct synthetic POV-direction sources to reuse the coercion path.
                // The slot and device travel with the read so the hat follows
                // the grip (#392). Without them EvaluateForButtonTarget took
                // its defaults, GyroTuningProvider answered the default tuning
                // for a negative slot, and GripPov was the identity: the
                // combined-DPad row emitted the physical direction while every
                // individual DPadUp/Down/Left/Right row emitted the rotated
                // one, on the pad most likely to be held sideways.
                up    |= EvalPovBool(state, src, "Up",    slotIndex, thisDeviceGuid);
                down  |= EvalPovBool(state, src, "Down",  slotIndex, thisDeviceGuid);
                left  |= EvalPovBool(state, src, "Left",  slotIndex, thisDeviceGuid);
                right |= EvalPovBool(state, src, "Right", slotIndex, thisDeviceGuid);
            }
            if (up || down || left || right) StampLayerActivity(slotIndex, row);
            if (up)    gp.SetButton(Gamepad.DPAD_UP, true);
            if (down)  gp.SetButton(Gamepad.DPAD_DOWN, true);
            if (left)  gp.SetButton(Gamepad.DPAD_LEFT, true);
            if (right) gp.SetButton(Gamepad.DPAD_RIGHT, true);
        }

        /// <summary>Per-source memo of the four synthetic POV-direction
        /// sources. The Split + interpolated descriptor + MappingSource
        /// allocations otherwise run 4x per combined-DPad source per poll
        /// tick. Keyed on the source instance; revalidates the fields the
        /// synths were built from so an in-place edit rebuilds them.</summary>
        private sealed class PovSynthCache
        {
            public string Descriptor;
            public string DeviceGuid;
            public bool Invert;
            public bool HalfAxis;
            public int DeadZone;
            public MappingSource Up, Down, Left, Right;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MappingSource, PovSynthCache>
            s_povSynthCache = new();

        private static bool EvalPovBool(
            CustomInputState state, MappingSource src, string direction,
            int slotIndex, string evaluatedDeviceGuid)
        {
            // Build (once) a POV-direction descriptor: original descriptor
            // is "POV N" (no direction); we tack on the direction under test.
            var s = (src.Descriptor ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return false;

            var cache = s_povSynthCache.GetOrCreateValue(src);
            if (!string.Equals(cache.Descriptor, s, System.StringComparison.Ordinal)
                || !string.Equals(cache.DeviceGuid, src.DeviceGuid, System.StringComparison.Ordinal)
                || cache.Invert != src.Invert
                || cache.HalfAxis != src.HalfAxis
                || cache.DeadZone != src.DeadZone)
            {
                var parts = s.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                bool isPov = parts.Length >= 2
                    && parts[0].Equals("POV", System.StringComparison.OrdinalIgnoreCase);
                cache.Descriptor = s;
                cache.DeviceGuid = src.DeviceGuid;
                cache.Invert = src.Invert;
                cache.HalfAxis = src.HalfAxis;
                cache.DeadZone = src.DeadZone;
                if (!isPov)
                {
                    cache.Up = cache.Down = cache.Left = cache.Right = null;
                }
                else
                {
                    MappingSource Synth(string dir) => new()
                    {
                        Kind = "Direct",
                        DeviceGuid = src.DeviceGuid,
                        Descriptor = $"POV {parts[1]} {dir}",
                        Invert = src.Invert,
                        HalfAxis = src.HalfAxis,
                        DeadZone = src.DeadZone,
                    };
                    cache.Up = Synth("Up");
                    cache.Down = Synth("Down");
                    cache.Left = Synth("Left");
                    cache.Right = Synth("Right");
                }
            }

            var synth = direction switch
            {
                "Up" => cache.Up,
                "Down" => cache.Down,
                "Left" => cache.Left,
                _ => cache.Right,
            };
            if (synth == null) return false;
            // Held back one direction at a time. An activator sits on a
            // direction ("POV 0 Up"), which the row's own input, the whole
            // hat ("POV 0"), never equals, so the row's test alone let the
            // combined row press the direction a layer's activator held,
            // where the row of that direction alone was held back.
            if (IsSourceSuppressedPostpone(slotIndex, synth, stickRead: false)) return false;
            return SourceCoercion.EvaluateForButtonTarget(state, synth, 50, slotIndex, evaluatedDeviceGuid);
        }

        // ─── Target → Gamepad-field dispatch ─────────────────────────────

        private static void WriteBoolTarget(string target, bool value, ref Gamepad gp)
        {
            switch (target)
            {
                case "ButtonA":         if (value) gp.SetButton(Gamepad.A, true); break;
                case "ButtonB":         if (value) gp.SetButton(Gamepad.B, true); break;
                case "ButtonX":         if (value) gp.SetButton(Gamepad.X, true); break;
                case "ButtonY":         if (value) gp.SetButton(Gamepad.Y, true); break;
                case "LeftShoulder":    if (value) gp.SetButton(Gamepad.LEFT_SHOULDER,  true); break;
                case "RightShoulder":   if (value) gp.SetButton(Gamepad.RIGHT_SHOULDER, true); break;
                case "ButtonBack":      if (value) gp.SetButton(Gamepad.BACK,  true); break;
                case "ButtonStart":     if (value) gp.SetButton(Gamepad.START, true); break;
                case "LeftThumbButton": if (value) gp.SetButton(Gamepad.LEFT_THUMB,  true); break;
                case "RightThumbButton":if (value) gp.SetButton(Gamepad.RIGHT_THUMB, true); break;
                case "ButtonGuide":     if (value) gp.SetButton(Gamepad.GUIDE, true); break;
                case "ButtonShare":     if (value) gp.Share = true; break;
                case "ButtonMute":      if (value) gp.MicMute = true; break;
                case "LeftPaddle":      if (value) gp.LeftPaddle = true; break;
                case "RightPaddle":     if (value) gp.RightPaddle = true; break;
                case "LeftFunction":    if (value) gp.LeftFunction = true; break;
                case "RightFunction":   if (value) gp.RightFunction = true; break;
                case "DPadUp":          if (value) gp.SetButton(Gamepad.DPAD_UP,    true); break;
                case "DPadDown":        if (value) gp.SetButton(Gamepad.DPAD_DOWN,  true); break;
                case "DPadLeft":        if (value) gp.SetButton(Gamepad.DPAD_LEFT,  true); break;
                case "DPadRight":       if (value) gp.SetButton(Gamepad.DPAD_RIGHT, true); break;
            }
        }

        /// <summary>The sign a gamepad axis row puts on its sources' value on
        /// the way to the axis: -1 for a held Invert on Hold, times -1 for a
        /// stick's Y, which <see cref="WriteBipolarAxisTarget"/> negates.</summary>
        private static double GamepadAxisRowSign(string target, bool invertHeld)
        {
            double sign = invertHeld ? -1.0 : 1.0;
            return target is "LeftThumbAxisY" or "RightThumbAxisY" ? -sign : sign;
        }

        private static void WriteBipolarAxisTarget(string target, float value, ref Gamepad gp)
        {
            // Gamepad axes are SDL/XInput-style int16 in [-32768, 32767];
            // multiply the [-1, +1] float by 32767 (matching the engine's
            // existing scaling). Negate Y to match legacy "+Y down → -axis"
            // convention used in MapToThumbAxisWithNeg.
            short scaled = (short)System.Math.Clamp((int)(value * 32767f), -32768, 32767);
            switch (target)
            {
                case "LeftThumbAxisX":  gp.ThumbLX = scaled; break;
                case "LeftThumbAxisY":  gp.ThumbLY = (short)System.Math.Clamp((int)(-value * 32767f), -32768, 32767); break;
                case "RightThumbAxisX": gp.ThumbRX = scaled; break;
                case "RightThumbAxisY": gp.ThumbRY = (short)System.Math.Clamp((int)(-value * 32767f), -32768, 32767); break;
            }
        }

        private static void WriteTriggerTarget(string target, float value, ref Gamepad gp)
        {
            // Triggers are uint16 in [0, 65535]; legacy MapToTrigger uses
            // the same scaling.
            ushort scaled = (ushort)System.Math.Clamp((int)(value * 65535f), 0, 65535);
            switch (target)
            {
                case "LeftTrigger":  gp.LeftTrigger  = scaled; break;
                case "RightTrigger": gp.RightTrigger = scaled; break;
            }
        }
    }
}
