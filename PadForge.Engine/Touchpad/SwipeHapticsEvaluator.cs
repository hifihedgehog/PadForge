using System;

namespace PadForge.Engine.Touchpad
{
    /// <summary>
    /// Per-(slot, device, pad) travel accumulator for swipe-haptic ticks
    /// (discussion #219). One instance per key, owned by the polling
    /// thread; no cross-thread access.
    /// </summary>
    public sealed class SwipeHapticsState
    {
        /// <summary>Contact ID the accumulator is tracking per finger
        /// slot. -1 = slot idle. A changed ID means a new finger landed
        /// in the slot, which reseeds instead of ticking on the jump.</summary>
        public int[] ContactIds = Array.Empty<int>();

        /// <summary>The point travel is counted from, per finger slot
        /// (normalized 0..1): where the finger landed or was last
        /// counted. It moves only when the finger has gone more than
        /// <see cref="SwipeHapticsEvaluator.MoveThreshold"/> from it.</summary>
        public float[] AnchorX = Array.Empty<float>();
        public float[] AnchorY = Array.Empty<float>();

        /// <summary>Accumulated travel (normalized pad units) per finger
        /// slot since the last tick / seed.</summary>
        public float[] Travel = Array.Empty<float>();

        /// <summary>The pad's click as the click debounce confirms it
        /// (#622): a press or a release restarts every finger's travel only
        /// once the click has held its new state, so a click bit that dips
        /// or blips for a few milliseconds changes nothing.</summary>
        public ClickHapticsState Click = new ClickHapticsState();

        /// <summary>No tick before this time: set at a release, while the
        /// thumb peels off (#622).</summary>
        public long QuietUntilMs;

        public void EnsureCapacity(int fingers)
        {
            if (ContactIds.Length >= fingers) return;
            var ids = new int[fingers];
            var ax = new float[fingers];
            var ay = new float[fingers];
            var tr = new float[fingers];
            Array.Copy(ContactIds, ids, ContactIds.Length);
            Array.Copy(AnchorX, ax, AnchorX.Length);
            Array.Copy(AnchorY, ay, AnchorY.Length);
            Array.Copy(Travel, tr, Travel.Length);
            for (int i = ContactIds.Length; i < fingers; i++) ids[i] = -1;
            ContactIds = ids; AnchorX = ax; AnchorY = ay; Travel = tr;
        }

        public void Reset()
        {
            for (int i = 0; i < ContactIds.Length; i++)
            {
                ContactIds[i] = -1;
                Travel[i] = 0f;
            }
            Click = new ClickHapticsState();
            QuietUntilMs = 0;
        }
    }

    /// <summary>
    /// Distance-detent evaluator for swipe-haptic ticks. Semantics mirror
    /// SteamlessController's trackpad-haptics block (ddb9117,
    /// ControllerManager.cpp:316-395), the working Steam-Input-feel
    /// implementation for the Steam Controller 2026:
    /// <list type="bullet">
    /// <item>Euclidean finger travel accumulates; one tick per
    /// <see cref="DefaultTickDistance"/> of travel, several per frame
    /// possible (their while-loop, :371-374).</item>
    /// <item>The first frame of a touch seeds the baseline and never
    /// ticks (:356-365, gated on wasTouching :367).</item>
    /// <item>A lifted finger drops its accumulator; the next touch
    /// starts fresh.</item>
    /// </list>
    /// Travel is counted the way the Steam Controller 2026's own lizard
    /// mode counts it (#622): a move counts once the finger is more than
    /// <see cref="MoveThreshold"/> from the last counted point, and that
    /// point then moves to the finger (sc26re app/src/haptics.c:776-781).
    /// A thumb resting on a pad or pressing it down wobbles by less, so
    /// its wobble never adds up to a tick. SteamlessController gates the
    /// same wobble with a per-frame deadzone, which "caused spurious ticks
    /// to fire alongside the click haptic on the downstroke" without it
    /// (0feaf61, ControllerManager.cpp:1688-1692).
    /// A held pad keeps ticking as the finger travels (#622), as the Steam
    /// Controller 2026's own lizard mode does: its tick path reads touch and
    /// travel and never the click (sc26re app/src/haptics.c:772-802). An
    /// earlier version followed SteamlessController's older !clicked gate
    /// and went silent for as long as a pad was held. What remains of that
    /// gate is its reason, a press must not bleed a tick into the click: a
    /// press and a release each restart every finger's travel once
    /// <see cref="ClickHapticsEvaluator"/> confirms them, nothing counts
    /// while a change waits to be confirmed, and no tick comes for
    /// <see cref="ReleaseQuietMs"/> after a confirmed release while the
    /// thumb peels off. SteamlessController keys the same restart and its
    /// post-release grace on its confirmed latch, never the raw bit
    /// (0feaf61, ControllerManager.cpp:282-285, :1728-1742, :1830-1831).
    /// Divergence from the reference, deliberate: their single-finger pads
    /// generalize here to one accumulator per finger slot (DS4/DualSense
    /// track two fingers), and a same-slot contact-ID change reseeds like
    /// a fresh touch (PadForge's TouchpadInputState tracks contact
    /// identity; the reference has no equivalent).
    /// </summary>
    public static class SwipeHapticsEvaluator
    {
        /// <summary>Travel per tick in normalized pad units.
        /// SteamlessController fired one tick per 5000 raw units
        /// (TRACKPAD_HAPTIC_TICK_DISTANCE, ddb9117
        /// ControllerManager.cpp:318) on the pad's int16 axis span of
        /// 65536, i.e. ~0.076 of the span. It has since moved to 6500
        /// (0feaf61, :1686), and the 2026 pad's lizard mode ticks after
        /// four counted moves of 1500 (sc26re app/src/haptics.c:783).
        /// PadForge keeps 5000, the spacing its ticks have had since
        /// #219. No reference exposes this as a user knob, so it stays a
        /// constant.</summary>
        public const float DefaultTickDistance = 5000f / 65536f;

        /// <summary>How far a finger must go from the last counted point
        /// before the move counts, in normalized pad units: the Steam
        /// Controller 2026 lizard mode's HAPTICS_LIZARD_MOVE_THRESHOLD,
        /// 1500 raw units on the same 65536 span (sc26re
        /// app/src/haptics.c:29).</summary>
        public const float MoveThreshold = 1500f / 65536f;

        /// <summary>No tick for this long after a release:
        /// SteamlessController's kPostReleaseGraceFrames, 45 frames at
        /// 250 Hz (0feaf61, ControllerManager.cpp:285), in time, since
        /// PadForge's poll runs at its own rate.</summary>
        public const long ReleaseQuietMs = 180;

        /// <summary>Advances the accumulator with one pad snapshot taken at
        /// <paramref name="nowMs"/>. Returns the number of ticks earned
        /// this frame (0 almost always, 1+ while a finger is
        /// moving).</summary>
        public static int Update(SwipeHapticsState st, TouchpadInputState pad, long nowMs,
            float tickDistance = DefaultTickDistance)
        {
            if (st == null || pad == null || pad.MaxFingers <= 0) return 0;
            if (tickDistance <= 0f) tickDistance = DefaultTickDistance;
            st.EnsureCapacity(pad.MaxFingers);

            // A confirmed press or release restarts the travel, so the click
            // itself never ticks, and a confirmed release holds ticks back
            // while the thumb peels off. While a change of the click waits
            // to be confirmed nothing counts, and a dip or a blip shorter
            // than the wait leaves the travel as it was.
            var edge = ClickHapticsEvaluator.Update(st.Click, pad.Clicked, nowMs);
            if (edge == ClickHapticsEdge.Release) st.QuietUntilMs = nowMs + ReleaseQuietMs;
            bool restart = edge != ClickHapticsEdge.None;
            bool quiet = restart || st.Click.PendingSinceMs >= 0 || nowMs < st.QuietUntilMs;

            int ticks = 0;
            for (int f = 0; f < pad.MaxFingers; f++)
            {
                if (!pad.FingerDown[f])
                {
                    // Lift: drop the accumulator; the next touch reseeds.
                    st.ContactIds[f] = -1;
                    st.Travel[f] = 0f;
                    continue;
                }

                float x = pad.FingerX[f];
                float y = pad.FingerY[f];
                int cid = pad.FingerContactId[f];

                if (st.ContactIds[f] != cid)
                {
                    // First frame of a (possibly slot-reused) contact:
                    // seed only. A new touch never ticks by itself.
                    st.ContactIds[f] = cid;
                    st.AnchorX[f] = x;
                    st.AnchorY[f] = y;
                    st.Travel[f] = 0f;
                    continue;
                }

                if (restart) st.Travel[f] = 0f;

                float dx = x - st.AnchorX[f];
                float dy = y - st.AnchorY[f];
                float step = MathF.Sqrt(dx * dx + dy * dy);
                // Wobble: the counted point stays, so a slow creep still
                // counts in full once it passes the threshold, and a thumb
                // pressing down never moves it to one edge of its wobble.
                if (step <= MoveThreshold) continue;
                st.AnchorX[f] = x;
                st.AnchorY[f] = y;
                // A real move while quiet carries the counted point along,
                // so a pressing or peeling thumb's drift is dropped.
                if (quiet) continue;
                st.Travel[f] += step;
                while (st.Travel[f] >= tickDistance)
                {
                    st.Travel[f] -= tickDistance;
                    ticks++;
                }
            }
            return ticks;
        }
    }
}
