namespace PadForge.Engine.Common.BlissBox
{
    /// <summary>
    /// Where the controller in a Bliss-Box port puts its inputs in SDL's
    /// gamepad layout (<see cref="BlissBoxControllers.GamepadMap"/>): the
    /// port's descriptor for each standardized gamepad position the
    /// controller fills, so the default mapping binds the port as it binds an
    /// SDL gamepad. The port's D-pad is its hat or nothing.
    /// </summary>
    public sealed class BlissBoxGamepadMap : GamepadPlacement
    {
        internal BlissBoxGamepadMap(string[] buttons, string[] axes, bool dpad, int[] pressureAxes, string key = null)
            : base(buttons, axes, dpad, pressureAxes)
        {
            Key = key;
        }

        /// <summary>The text that finds this map again
        /// (<see cref="BlissBoxControllers.GamepadMapFromKey"/>), such as
        /// "121 4 8": the controller's type code, the major version of its
        /// port's firmware and the port's first pressure axis.</summary>
        public string Key { get; }
    }
}
