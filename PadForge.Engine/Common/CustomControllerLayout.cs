namespace PadForge.Engine
{
    /// <summary>
    /// Per-slot HID descriptor shape for the Extended (custom DirectInput)
    /// virtual controller path. Replaces the v2 ExtendedDeviceConfig struct that
    /// lived inside ExtendedVirtualController. The Step 3 → Step 5 pipeline reads
    /// these counts to translate per-axis/button/POV mappings into the
    /// corresponding raw HID report indices.
    /// </summary>
    public struct CustomControllerLayout
    {
        /// <summary>Total number of axis report fields (sticks*2 + triggers).</summary>
        public int Axes;

        /// <summary>Total number of button report fields.</summary>
        public int Buttons;

        /// <summary>Total number of POV (hat) report fields.</summary>
        public int Povs;

        /// <summary>Number of thumbsticks (each consumes 2 of the Axes count).</summary>
        public int Sticks;

        /// <summary>Number of triggers (each consumes 1 of the Axes count).</summary>
        public int Triggers;

        /// <summary>Bit i set = raw button i is a digital trigger-click
        /// per the active HIDMaestro profile layout's button roles
        /// (LeftTriggerClick / RightTriggerClick, e.g. ZL/ZR on the
        /// Switch Pro). Trigger-click buttons fed by a physical trigger
        /// AXIS fire at press detection rather than the generic 50%
        /// axis-to-button midpoint, matching how PlayStation pads assert
        /// their digital trigger followers. Derived at slot sync from
        /// the profile; zero when the layout declares no such roles.</summary>
        public int TriggerClickButtonMask;

        /// <summary>The axes of the preset that count down, as the controller
        /// remembers them from when the preset was picked ("Y Z Rz"). One that
        /// counts down and is not named here, on a controller saved before
        /// PadForge knew of it, keeps the direction it had. Null and empty name
        /// none.</summary>
        public string AxesThatCountDown;

        /// <summary>Whether a customized controller sends its preset's own
        /// report until a count or the force feedback switch differs from the
        /// preset's. False on one saved with Customize on through 7.0.0, whose
        /// report was always made from the counts, and on every controller that
        /// is not customized.</summary>
        public bool KeepsPresetReport;

        /// <summary>
        /// Returns <c>true</c> when <paramref name="axisIndex"/> in this layout
        /// holds a trigger axis (Z / Rz on the wire), <c>false</c> when it holds
        /// a stick axis (X / Y / Rx / Ry).
        ///
        /// <para>The interleaved layout produced by
        /// <c>ExtendedSlotConfig.ComputeAxisLayout</c> packs groups of
        /// <c>(stickX, stickY, trigger)</c> while both are available, then the
        /// trailing sticks (when sticks &gt; triggers) sequentially in pairs,
        /// then trailing triggers (when triggers &gt; sticks) one at a time.
        /// A trigger therefore lands either at position <c>3*g + 2</c> within
        /// the first <c>min(Sticks, Triggers) * 3</c> indices, or at
        /// <c>min*3 + (sticks-min)*2 + k</c> for the trailing-trigger tail.</para>
        ///
        /// <para>Sticks and triggers need different rest-state and combine
        /// rules, so several call sites in the Extended pipeline (mapping,
        /// deadzone application, multi-device merge) need to distinguish
        /// trigger slots from stick slots. Centralising the formula here
        /// keeps those call sites in agreement; a layout edit only changes
        /// this one method.</para>
        /// </summary>
        public bool IsTriggerSlot(int axisIndex)
        {
            if (axisIndex < 0) return false;

            int interleave = System.Math.Min(Sticks, Triggers);

            // Interleaved zone: every third axis (offset 2 within the group)
            // is a trigger.
            if (axisIndex < interleave * 3)
                return (axisIndex % 3) == 2;

            // Trailing-stick zone: when sticks > triggers, sticks-triggers
            // pairs of (X, Y) follow the interleave block. None are triggers.
            int trailingStickEnd = interleave * 3 + System.Math.Max(0, Sticks - interleave) * 2;
            if (axisIndex < trailingStickEnd)
                return false;

            // Trailing-trigger zone: when triggers > sticks, the remaining
            // triggers pack one index at a time after every stick is placed.
            int trailingTriggerCount = System.Math.Max(0, Triggers - interleave);
            return axisIndex < trailingStickEnd + trailingTriggerCount;
        }

        /// <summary>
        /// Returns <c>true</c> when <paramref name="axisIndex"/> in this layout
        /// is the X axis of a stick: the first of each interleaved (X, Y,
        /// trigger) group and of each trailing (X, Y) pair.
        /// </summary>
        public bool IsStickX(int axisIndex)
        {
            if (axisIndex < 0) return false;

            int interleave = System.Math.Min(Sticks, Triggers);
            if (axisIndex < interleave * 3)
                return axisIndex % 3 == 0;

            int trailing = axisIndex - interleave * 3;
            return trailing < System.Math.Max(0, Sticks - interleave) * 2 && trailing % 2 == 0;
        }
    }
}
