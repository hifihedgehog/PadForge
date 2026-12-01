namespace PadForge.Engine.Touchpad
{
    /// <summary>The click edge <see cref="ClickHapticsEvaluator.Update"/>
    /// confirmed for one reading of a pad.</summary>
    public enum ClickHapticsEdge
    {
        None,
        Press,
        Release,
    }

    /// <summary>
    /// Per-(slot, device, pad) debounce state for click haptics (#622).
    /// One instance per key, owned by the polling thread; no cross-thread
    /// access.
    /// </summary>
    public sealed class ClickHapticsState
    {
        /// <summary>False until the first reading, which only records the
        /// click, so a pad held down at startup stays silent.</summary>
        public bool Seeded;

        /// <summary>The click as last confirmed.</summary>
        public bool Held;

        /// <summary>When the raw click first disagreed with
        /// <see cref="Held"/>, or -1 while it agrees.</summary>
        public long PendingSinceMs = -1;
    }

    /// <summary>
    /// Confirms a pad's click edges for click haptics (#622): one click
    /// when the pad goes down and one when it comes up, as the Steam
    /// Controller 2026's own lizard mode plays them, the same click on
    /// either edge (sc26re app/src/haptics.c:805-819). Each edge waits for
    /// the click to hold its new state: SteamlessController's measured
    /// wait, 2 frames for a press and 4 for a release at 250 Hz, "~8ms"
    /// and "~16ms" by its own comments, against a deliberate gap its probe
    /// measured at 18 frames (0feaf61, ControllerManager.cpp:256-269).
    /// PadForge's poll runs at its own rate, so the frames are held here
    /// as time. SteamlessController feeds that wait a press it reads from
    /// contact area, because the firmware's click bit missed over half of
    /// a thumb's presses (ControllerManager.cpp:1698-1703,
    /// TrackpadConfig.h:171-175). PadForge feeds it the click bit, the one
    /// Touchpad Click reads, so the click felt is always the press a
    /// mapping sees. <see cref="SwipeHapticsEvaluator"/> keys its restart
    /// and its release quiet on the same confirmed edges.
    /// </summary>
    public static class ClickHapticsEvaluator
    {
        /// <summary>How long a press must hold before it clicks.</summary>
        public const long PressConfirmMs = 8;

        /// <summary>How long a release must hold before it clicks.</summary>
        public const long ReleaseConfirmMs = 16;

        /// <summary>Advances the debounce with one reading of the pad's
        /// click taken at <paramref name="nowMs"/> and returns the edge it
        /// confirmed, if any.</summary>
        public static ClickHapticsEdge Update(ClickHapticsState st, bool clicked, long nowMs)
        {
            if (st == null) return ClickHapticsEdge.None;
            if (!st.Seeded)
            {
                st.Seeded = true;
                st.Held = clicked;
                st.PendingSinceMs = -1;
                return ClickHapticsEdge.None;
            }
            if (clicked == st.Held)
            {
                st.PendingSinceMs = -1;
                return ClickHapticsEdge.None;
            }
            if (st.PendingSinceMs < 0) st.PendingSinceMs = nowMs;
            long need = clicked ? PressConfirmMs : ReleaseConfirmMs;
            if (nowMs - st.PendingSinceMs < need) return ClickHapticsEdge.None;
            st.Held = clicked;
            st.PendingSinceMs = -1;
            return clicked ? ClickHapticsEdge.Press : ClickHapticsEdge.Release;
        }
    }
}
