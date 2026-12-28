using System;

namespace PadForge.Engine.Menus
{
    /// <summary>Per-menu runtime state, owned by the poll thread. One
    /// instance per (slot, device, menu id).</summary>
    public sealed class MenuRuntimeState
    {
        /// <summary>Surface engaged last frame (touch / deflection past
        /// the deadzone, AND the hosting layer active).</summary>
        public bool Engaged;

        /// <summary>Host click held last frame (pad click / stick click).</summary>
        public bool Clicked;

        /// <summary>Stay-open menus only (#413): the surface was PHYSICALLY
        /// engaged last frame (touch down / stick past the deadzone) while
        /// the menu was open. <see cref="Engaged"/> means the menu is open,
        /// which in stay-open mode the layer decides, so the two split. This
        /// is what arms a Touch Release commit: lifting or re-centering
        /// commits, and the layer ending commits only an interaction that
        /// was still in progress, never one that already released.</summary>
        public bool PhysicalEngaged;

        /// <summary>Item index currently hovered, -1 = none. Radial: 0 =
        /// center, 1..N ring; grid: 0-based cell.</summary>
        public int HoveredIndex = -1;

        /// <summary>Item asserted by the hold-shaped fire types (Click /
        /// Always), -1 = none.</summary>
        public int AssertedIndex = -1;

        /// <summary>Item fired by the one-shot fire types (ClickRelease /
        /// TouchRelease), valid until <see cref="PulseUntilMs"/>.</summary>
        public int PulsedIndex = -1;

        public long PulseUntilMs;

        /// <summary>Counts every commit pulse, so a reader can tell a pulse
        /// armed this frame from one still running, even when two land in
        /// the same millisecond. Never reset.</summary>
        public int PulseSeq;

        /// <summary>Button-pair grid (hotbar) stepped selection, -1 =
        /// nothing selected yet. Persists across presses so each press
        /// moves one cell, the hotbar contract.</summary>
        public int StepIndex = -1;

        /// <summary>Previous frame's direction bools for the stepping
        /// edge detector (bit 0 = up, 1 = down, 2 = left, 3 = right). A
        /// hotbar keeps its four controls here in Steam's bit order
        /// (<see cref="MenuHotbar"/>).</summary>
        public int PrevStepMask;

        /// <summary>Hotbar: the bar is shown.</summary>
        public bool HotbarShown;

        /// <summary>Hotbar: the cell Fire is pressing, -1 = none.</summary>
        public int HotbarHeld = -1;

        /// <summary>Hotbar: the time, in ms, after which the pressed cell may
        /// let go, or under Always the next cell may press.</summary>
        public double HotbarReleaseAtMs;

        /// <summary>Hotbar: last frame's Fire under Release, or last frame's
        /// shown bar under Touch Release.</summary>
        public bool HotbarArmed;

        /// <summary>Hotbar: last frame's fire mode. A change of it drops
        /// <see cref="HotbarArmed"/>, which means something else in each
        /// mode.</summary>
        public MenuFireType HotbarFireType;

        public void Reset()
        {
            Engaged = false;
            Clicked = false;
            PhysicalEngaged = false;
            HoveredIndex = -1;
            AssertedIndex = -1;
            PulsedIndex = -1;
            PulseUntilMs = 0;
            StepIndex = -1;
            PrevStepMask = 0;
            HotbarShown = false;
            HotbarHeld = -1;
            HotbarReleaseAtMs = 0;
            HotbarArmed = false;
        }
    }

    /// <summary>
    /// The menu commit state machine. Fire-type semantics grounded on
    /// Valve's shipped configurator strings (Touch Menu Activation Style /
    /// Radial Menu Button Type): Click = "activates the menu item when the
    /// button is clicked" (hold-shaped), Release = "when the button is
    /// released" (one-shot), Touch Release = "when the trackpad is no
    /// longer touched or when the mode shift button is released" with "any
    /// position outside of the deadzone is considered touched" on sticks
    /// (one-shot on disengage), Always = "continuously while the trackpad
    /// or joystick is being touched" (hold-shaped). Commit-on-release with
    /// a center dismiss is also sc-controller's proven shape
    /// (scc/osd/menu.py fires the selection on confirm release and cancels
    /// when the stick returns to center).
    /// </summary>
    public static class MenuEvaluator
    {
        /// <summary>How long a one-shot commit stays visible to readers.
        /// Matches the gesture engine's fired-set latch (GestureRecognizer:
        /// fires latch across the 100 ms cooldown window "so downstream
        /// readers ... see a stable fire long enough to pick up the rising
        /// edge at any reasonable polling rate").</summary>
        public const int CommitPulseMs = 100;

        /// <summary>Whether the menu's layer holds it open (#413): Stay Open
        /// on a real layer. Empty and "Base" have no exit, so they cannot
        /// hold a menu open. A hotbar shows by its own input alone.</summary>
        public static bool LayerHolds(MenuDefinitionEntry def)
            => def != null && def.LayerHoldsOpen && def.Kind != MenuKind.Hotbar
               && !string.IsNullOrEmpty(def.LayerMask) && def.LayerMask != "Base";

        /// <summary>Whether a menu is open this frame (#413). Surface mode:
        /// physically engaged AND the layer gate passes, the shape every menu
        /// had before stay-open existed. Stay-open mode (LayerHoldsOpen with a
        /// real layer): the layer gate alone, so entering the layer opens the
        /// menu and leaving it closes the menu while the surface only steers.
        /// </summary>
        public static bool ComputeSurfaceActive(MenuDefinitionEntry def, bool physical, bool layerOk)
            => def != null && layerOk && (LayerHolds(def) || physical);

        /// <summary>Whether a menu is open this frame, with Opens With
        /// (#603). Set, it holds the menu open in the surface's place, so the
        /// surface only steers, and the layer gate still applies. A layer that
        /// holds the menu open holds it either way.</summary>
        public static bool ComputeSurfaceActive(MenuDefinitionEntry def, bool physical, bool layerOk,
            bool openerSet, bool openerOpen)
        {
            if (!openerSet) return ComputeSurfaceActive(def, physical, layerOk);
            return def != null && layerOk && (LayerHolds(def) || openerOpen);
        }

        /// <summary>Advances one SURFACE-mode menu's state for this poll frame.
        /// <paramref name="surfaceActive"/> = physically engaged AND the
        /// hosting layer active; a layer ending therefore lands here as a
        /// release edge, which is exactly Steam's mode-shift-end commit.
        /// Stay-open menus go through <see cref="UpdateLayerEngaged"/>, which
        /// keeps this path byte-for-byte as it was.
        /// (<paramref name="dx"/>, <paramref name="dy"/>) is the
        /// center-relative deflection (-1..1, +Y down) used by radial
        /// menus; (<paramref name="nx"/>, <paramref name="ny"/>) is the
        /// absolute normalized position (0..1, top-left) used by grids.</summary>
        public static void Update(MenuRuntimeState st, MenuDefinitionEntry def,
            bool surfaceActive, bool clicked, double dx, double dy, double nx, double ny,
            long nowMs)
        {
            if (st == null || def == null) return;

            int hover = -1;
            if (surfaceActive)
            {
                if (def.Kind == MenuKind.Radial)
                {
                    hover = MenuSelectionMath.RadialIndexFromVector(dx, dy, def.CellCount,
                        def.HasCenter, Math.Clamp(def.EngageDeadzonePercent, 1, 95) / 100.0);
                }
                else
                {
                    hover = MenuSelectionMath.GridIndexFromPosition(nx, ny, def.CellCount);
                }
            }

            switch (def.FireType)
            {
                case MenuFireType.Click:
                    st.AssertedIndex = surfaceActive && clicked && hover >= 0 ? hover : -1;
                    break;

                case MenuFireType.ClickRelease:
                    // Click released: one-shot on the cell under the pointer
                    // AT RELEASE (this frame's hover when the surface is
                    // still active), falling back to the last hover when the
                    // release and the lift land in the same poll frame.
                    // Firing the PREVIOUS frame's hover fired the wrong cell
                    // on a fast flick-and-click, and requiring the surface
                    // to still be active dropped the commit entirely when
                    // release and re-center arrived together (audit
                    // 2026-07-16).
                    if (st.Engaged && st.Clicked && !clicked)
                    {
                        int commit = surfaceActive && hover >= 0 ? hover : st.HoveredIndex;
                        if (commit >= 0)
                            Pulse(st, commit, nowMs);
                    }
                    st.AssertedIndex = -1;
                    break;

                case MenuFireType.TouchRelease:
                    // Disengage (lift / deadzone / layer end) commits the
                    // last hovered item; disengaging with nothing hovered
                    // (dead center, no center item) dismisses silently.
                    if (st.Engaged && !surfaceActive && st.HoveredIndex >= 0)
                        Pulse(st, st.HoveredIndex, nowMs);
                    st.AssertedIndex = -1;
                    break;

                case MenuFireType.Always:
                    st.AssertedIndex = hover >= 0 ? hover : -1;
                    break;
            }

            // Expire a finished pulse so IsItemFired readers and the
            // overlay stop seeing it.
            if (st.PulsedIndex >= 0 && nowMs >= st.PulseUntilMs)
                st.PulsedIndex = -1;

            st.HoveredIndex = hover;
            st.Engaged = surfaceActive;
            st.Clicked = surfaceActive && clicked;
        }

        /// <summary>Advances one STAY-OPEN menu's state for this poll frame
        /// (#413). <paramref name="menuActive"/> is the layer gate: the menu
        /// is open while it holds. <paramref name="physical"/> is the surface
        /// (touch down / stick past the deadzone) and only steers the hover,
        /// so at rest a stick radial shows its center when it has one and a
        /// grid or an untouched pad shows nothing. The four fire types keep
        /// their meaning with one refinement each: Touch Release commits on
        /// the PHYSICAL release (lift / re-center) while the menu stays open,
        /// and the layer ending commits only an interaction still in
        /// progress, so one gesture can never fire twice. Click Release on a
        /// simultaneous release and re-center commits the ring cell that was
        /// hovered, never the resting center that just appeared, and a click
        /// that outlives the touch commits the cell it started on.</summary>
        public static void UpdateLayerEngaged(MenuRuntimeState st, MenuDefinitionEntry def,
            bool menuActive, bool physical, bool clicked, bool centerAtRest,
            double dx, double dy, double nx, double ny, long nowMs)
        {
            if (st == null || def == null) return;

            int hover = -1;
            if (menuActive)
            {
                if (physical)
                {
                    hover = def.Kind == MenuKind.Radial
                        ? MenuSelectionMath.RadialIndexFromVector(dx, dy, def.CellCount,
                            def.HasCenter, Math.Clamp(def.EngageDeadzonePercent, 1, 95) / 100.0)
                        : MenuSelectionMath.GridIndexFromPosition(nx, ny, def.CellCount);
                }
                else if (centerAtRest && def.Kind == MenuKind.Radial && def.HasCenter)
                {
                    // A configured stick resting inside the deadzone hovers
                    // the center cell, the same answer RadialIndexFromVector
                    // gives a held stick at center. Grids never hover at
                    // rest: GridIndexFromPosition clamps every position into
                    // a cell, so a synthetic (0.5, 0.5) would light the
                    // middle cell with no finger on the pad.
                    hover = 0;
                }
                else if (def.FireType == MenuFireType.ClickRelease
                         && clicked && st.Clicked && st.HoveredIndex >= 0)
                {
                    // Pending click selection: the finger lifted (or a stick
                    // with no resting center re-centered) while the click is
                    // still held. The cell the click started on stays
                    // selected until the click releases, or a lift one poll
                    // ahead of the release would commit nothing.
                    hover = st.HoveredIndex;
                }
            }

            switch (def.FireType)
            {
                case MenuFireType.Click:
                    st.AssertedIndex = menuActive && clicked && hover >= 0 ? hover : -1;
                    break;

                case MenuFireType.ClickRelease:
                    if (st.Engaged && st.Clicked && !clicked)
                    {
                        // The surface releasing in the same frame as the click
                        // must not swap in the resting center that just
                        // appeared: the cell the user was pointing at is the
                        // previous frame's hover.
                        bool physicalEnded = st.PhysicalEngaged && !physical;
                        // No current hover on the release frame means the
                        // selection is the pending one carried above.
                        int commit = !menuActive || physicalEnded || hover < 0 ? st.HoveredIndex : hover;
                        if (commit >= 0)
                            Pulse(st, commit, nowMs);
                    }
                    st.AssertedIndex = -1;
                    break;

                case MenuFireType.TouchRelease:
                    // One physical interaction commits once: on lift or
                    // re-center while the menu stays open, or on the layer
                    // ending while the surface is still engaged. A release
                    // that already happened is not re-armed by the layer
                    // ending, and opening at rest arms nothing.
                    if (st.Engaged && st.PhysicalEngaged
                        && (!menuActive || !physical)
                        && st.HoveredIndex >= 0)
                    {
                        Pulse(st, st.HoveredIndex, nowMs);
                    }
                    st.AssertedIndex = -1;
                    break;

                case MenuFireType.Always:
                    st.AssertedIndex = menuActive && hover >= 0 ? hover : -1;
                    break;
            }

            if (st.PulsedIndex >= 0 && nowMs >= st.PulseUntilMs)
                st.PulsedIndex = -1;

            st.HoveredIndex = hover;
            st.Engaged = menuActive;
            st.PhysicalEngaged = menuActive && physical;
            st.Clicked = menuActive && clicked;
        }

        /// <summary>Advances a button-pair GRID, a Touch Grid opened on a
        /// D-pad or the four face buttons, for this poll frame (translator
        /// v26). Direction presses STEP a persistent selection instead of
        /// composing a hover vector, because a four-bool vector could only
        /// ever reach a grid's edge cells. Rising Right / Down moves +1,
        /// rising Left / Up moves -1, clamped to the cell range, and
        /// entering a cell commits it as a one-shot pulse, so each press
        /// fires the next cell's bindings. Selection persists while the
        /// menu stays live, so repeated presses walk the grid. The layer
        /// ending resets nothing: the grid remembers its position, and
        /// <paramref name="layerActive"/> false simply freezes it. The
        /// Hotbar style steps in MenuHotbar.Step, not here.</summary>
        public static void StepButtonPairGrid(MenuRuntimeState st, MenuDefinitionEntry def,
            bool layerActive, bool up, bool down, bool left, bool right, long nowMs)
        {
            if (st == null || def == null) return;

            int mask = (up ? 1 : 0) | (down ? 2 : 0) | (left ? 4 : 0) | (right ? 8 : 0);
            int rising = mask & ~st.PrevStepMask;
            st.PrevStepMask = mask;

            int cells = def.CellCount;
            if (layerActive && cells > 0 && rising != 0)
            {
                int step = 0;
                if ((rising & 8) != 0 || (rising & 2) != 0) step++;
                if ((rising & 4) != 0 || (rising & 1) != 0) step--;
                if (step != 0)
                {
                    int next = st.StepIndex < 0
                        ? (step > 0 ? 0 : cells - 1)
                        : Math.Clamp(st.StepIndex + step, 0, cells - 1);
                    if (next != st.StepIndex)
                    {
                        st.StepIndex = next;
                        Pulse(st, next, nowMs);
                    }
                }
            }

            if (st.PulsedIndex >= 0 && nowMs >= st.PulseUntilMs)
                st.PulsedIndex = -1;

            st.HoveredIndex = st.StepIndex;
            st.Engaged = layerActive && mask != 0;
            st.Clicked = false;
            st.AssertedIndex = -1;
        }

        /// <summary>Closes a menu from outside its own input: another one
        /// opens in its place (#630). Nothing commits, and a pulse that runs
        /// keeps running. <paramref name="fired"/> is the
        /// cell that closed it, or -1. A cell its click held goes with the
        /// menu, so it stays readable as one commit, and a row or a macro on
        /// the same cell still sees it. A hotbar's pressed cell needs none:
        /// it lets go by itself.</summary>
        public static void Close(MenuRuntimeState st, int fired, long nowMs)
        {
            if (st == null) return;
            if (fired >= 0 && fired == st.AssertedIndex && st.HotbarHeld < 0) Pulse(st, fired, nowMs);
            st.Engaged = false;
            st.PhysicalEngaged = false;
            st.Clicked = false;
            st.HoveredIndex = -1;
            st.AssertedIndex = st.HotbarHeld;
            st.HotbarShown = false;
            st.HotbarArmed = false;
        }

        /// <summary>True while item <paramref name="index"/> is fired:
        /// asserted by a hold-shaped fire type, or within a one-shot
        /// commit's pulse window.</summary>
        public static bool IsItemFired(MenuRuntimeState st, int index, long nowMs)
            => st != null && index >= 0
            && (st.AssertedIndex == index
                || (st.PulsedIndex == index && nowMs < st.PulseUntilMs));

        private static void Pulse(MenuRuntimeState st, int index, long nowMs)
        {
            st.PulsedIndex = index;
            st.PulseUntilMs = nowMs + CommitPulseMs;
            st.PulseSeq++;
        }
    }
}
