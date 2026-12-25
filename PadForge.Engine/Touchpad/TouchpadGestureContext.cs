using System.Collections.Generic;
using System.Numerics;

namespace PadForge.Engine.Touchpad
{
    /// <summary>Lifecycle state of one touchpad's gesture detection.</summary>
    public enum GestureState
    {
        /// <summary>No fingers in contact. Waiting for a finger-down.</summary>
        Idle,
        /// <summary>At least one finger in contact. Path is accumulating;
        /// Tier 1 / Tier 2 detectors may fire mid-gesture (radial-zone,
        /// longpress, pinch threshold crossing).</summary>
        Accumulating,
        /// <summary>All fingers just lifted; ran the end-of-gesture
        /// recognition pass (Tier 1 swipe direction, Tier 3 shape match).
        /// Transitions immediately to Cooldown.</summary>
        Recognizing,
        /// <summary>Post-gesture quiet period to prevent bounce-fire.
        /// <see cref="TouchpadGestureSettings.CooldownMs"/>.</summary>
        Cooldown,
    }

    /// <summary>
    /// Per-(device, touchpad-index) runtime context for the gesture
    /// recognizer. Holds the in-progress path, the per-frame fire set,
    /// continuous-axis state, and tap-counter scratch. One context per
    /// physical touchpad surface; multi-pad devices have one context
    /// per pad, walked independently each polling tick.
    /// </summary>
    public sealed class TouchpadGestureContext
    {
        public GestureState State;

        /// <summary>One path per finger that was in contact at any point
        /// during this gesture. Indexed by the order fingers touched
        /// down, not by hardware slot index — a finger lifting and a
        /// new one landing in the same slot opens a new path. Cleared
        /// at the end of every gesture (when the cooldown expires).</summary>
        public List<List<Vector2>> FingerPaths = new List<List<Vector2>>();

        /// <summary>Timestamps (ms since some epoch) of each finger's
        /// initial contact. Paired with <see cref="FingerPaths"/>.</summary>
        public List<long> FingerStartTimestampsMs = new List<long>();

        /// <summary>Contact IDs at the moment each path opened. Used to
        /// detect "finger N is still down in the same slot vs a new
        /// contact landed there" across polling ticks.</summary>
        public List<int> FingerContactIds = new List<int>();

        /// <summary>Hardware slot index each path is attached to. Lets
        /// the per-tick update find each path's current position by
        /// reading <c>pad.FingerX[slot]</c>.</summary>
        public List<int> FingerSlotIndices = new List<int>();

        /// <summary>Number of fingers currently in contact across all
        /// paths. Equal to the count of paths whose contact ID is
        /// still active.</summary>
        public int ActiveFingerCount;

        /// <summary>Per-path liveness, paired with <see cref="FingerPaths"/>:
        /// true while the path's (slot, contact id) is still down this tick.
        /// Round-33 audit: every consumer that picked "the first non-empty
        /// path" kept reading a LIFTED finger's frozen endpoints while a
        /// live finger was ignored (radial zones, the two-finger pair, and
        /// the joystick output all had the bug). Selection now filters by
        /// this flag.</summary>
        public List<bool> FingerPathLive = new List<bool>();

        /// <summary>Timestamp of the last tick each path's contact was
        /// down, paired with <see cref="FingerPaths"/>. End-of-gesture
        /// classification selects the paths that were live LATEST: after
        /// a contact bounce, list order puts the dead fragment after the
        /// other finger's path, so positional selection picks the wrong
        /// pair. Recency selection is exact.</summary>
        public List<long> FingerPathLastLiveMs = new List<long>();

        /// <summary>Peak simultaneous contact count during the current
        /// gesture. End-of-gesture classification uses THIS, not the total
        /// accumulated path count: a finger that bounces (lift + re-land)
        /// opens a second path, and counting paths reclassified a
        /// two-finger swipe as a three-finger gesture.</summary>
        public int PeakActiveFingerCount;

        public long GestureStartTimestampMs;
        public long CooldownUntilTimestampMs;

        // ─── Tap-counter scratch ─────────────────────────────────────

        /// <summary>Number of consecutive Taps that have fired within
        /// <see cref="TouchpadGestureSettings.MultiTapGapMs"/> of each
        /// other; resets after the gap elapses. Drives DoubleTap /
        /// TripleTap classification.</summary>
        public int RecentTapCount;
        public long LastTapEndTimestampMs;

        // ─── Continuous gesture state (Tier 2 axes) ──────────────────

        /// <summary>Bipolar -1..+1 pinch progress when 2 fingers are
        /// active and the pinch-axis source descriptor is mapped.
        /// Negative = pinching closed, positive = spreading open. Held
        /// at last value when the 2-finger session ends until reset
        /// by the next 2-finger gesture.</summary>
        public float CurrentPinchAxis;

        /// <summary>Bipolar -1..+1 rotation angle delta in normalized
        /// units (full -π..+π folded into -1..+1). Held at last value
        /// across 2-finger sessions.</summary>
        public float CurrentRotateAxis;

        /// <summary>True from the first frame both fingers are in
        /// contact until either lifts. Drives Tier 2 baseline capture
        /// (<see cref="TwoFingerInitialDistance"/> +
        /// <see cref="TwoFingerInitialAngle"/>) on entry.</summary>
        public bool TwoFingerSessionActive;

        /// <summary>Initial distance between fingers when the 2-finger
        /// session opened. Pinch/spread compare against this.</summary>
        public float TwoFingerInitialDistance;

        /// <summary>Initial angle of the inter-finger line when the
        /// 2-finger session opened. Rotate compares against this.</summary>
        public float TwoFingerInitialAngle;

        /// <summary>Previous tick's raw inter-finger angle, for per-frame
        /// unwrapping. Folding the total delta into -PI..+PI (the old
        /// scheme) made a continuous rotation past 180 degrees wrap
        /// negative and fire the OPPOSITE direction; per-frame steps are
        /// tiny, so wrapping the step and accumulating is exact.</summary>
        public float TwoFingerLastAngle;

        /// <summary>Unwrapped accumulated rotation (radians, signed,
        /// unbounded) since the 2-finger session opened. Thresholds and
        /// the continuous axis read this.</summary>
        public float TwoFingerAccumRotateRad;

        /// <summary>Whether Pinch / Spread / RotateCW / RotateCCW have
        /// already fired in this 2-finger session. One-shot per
        /// session per direction; resets when the session ends.</summary>
        public bool FiredPinchThisSession;
        public bool FiredSpreadThisSession;
        public bool FiredRotateCWThisSession;
        public bool FiredRotateCCWThisSession;

        // ─── Radial zone state ────────────────────────────────────────

        /// <summary>Most recently fired radial zone index. -1 if none
        /// is currently fired. Subsequent re-entries to the same zone
        /// don't re-fire; crossing to a different zone fires that one.</summary>
        public int CurrentRadialZone = -1;

        // ─── Touch-spot state ─────────────────────────────────────────

        /// <summary>Fired-set key of the touch spot currently held
        /// (e.g. "Touchpad 0 TouchLeft"), or null when none. Unlike
        /// radial zones, the spot's key is removed at finger lift so
        /// the mapped button releases immediately instead of latching
        /// through the cooldown window.</summary>
        public string CurrentTouchSpot;

        // ─── Per-frame fire set ──────────────────────────────────────

        /// <summary>Gesture names currently asserted. Read by
        /// <see cref="PadForge.Engine.Common.Mapping.SourceCoercion"/>
        /// to drive the gesture-source descriptor reads, by the macro
        /// trigger evaluator, and by the mapping recorder. NOT cleared
        /// per tick: one-shot fires latch through the cooldown window
        /// (cleared at cooldown expiry or fresh-gesture start) so
        /// slower consumers catch the rising edge, and held sources
        /// (radial zones, touch spots) add and remove their keys
        /// explicitly. Re-introducing a per-tick clear breaks all of
        /// them; see the comment in GestureRecognizer.Update.</summary>
        public HashSet<string> FiredGesturesThisFrame = new HashSet<string>();

        /// <summary>Set while something is bound to a diagonal swipe of
        /// several fingers. No list offers one, but Record could store one
        /// with 8-Way Swipes on, and it goes on working.</summary>
        public bool ReadsMultiFingerDiagonals;

        /// <summary>Whether the gesture is asserted, for what is bound to
        /// it.</summary>
        public bool IsFired(string key)
        {
            if (key[^1] is 'E' or 'W' && key.Contains("FingerSwipe", System.StringComparison.Ordinal))
                ReadsMultiFingerDiagonals = true;
            return FiredGesturesThisFrame.Contains(key);
        }

        /// <summary>True while the context is known clean (set by the
        /// recognizer's disabled path after its one-shot Reset, cleared on
        /// any enabled-path tick) so the disabled branch skips per-tick
        /// re-clearing.</summary>
        public bool IsCleanReset;

        public void Reset()
        {
            State = GestureState.Idle;
            FingerPaths.Clear();
            FingerStartTimestampsMs.Clear();
            FingerContactIds.Clear();
            FingerSlotIndices.Clear();
            FingerPathLive.Clear();
            FingerPathLastLiveMs.Clear();
            ActiveFingerCount = 0;
            PeakActiveFingerCount = 0;
            GestureStartTimestampMs = 0;
            CooldownUntilTimestampMs = 0;
            RecentTapCount = 0;
            LastTapEndTimestampMs = 0;
            CurrentPinchAxis = 0f;
            CurrentRotateAxis = 0f;
            TwoFingerSessionActive = false;
            TwoFingerInitialDistance = 0f;
            TwoFingerInitialAngle = 0f;
            TwoFingerLastAngle = 0f;
            TwoFingerAccumRotateRad = 0f;
            FiredPinchThisSession = false;
            FiredSpreadThisSession = false;
            FiredRotateCWThisSession = false;
            FiredRotateCCWThisSession = false;
            CurrentRadialZone = -1;
            CurrentTouchSpot = null;
            ReadsMultiFingerDiagonals = false;
            FiredGesturesThisFrame.Clear();
        }
    }
}
