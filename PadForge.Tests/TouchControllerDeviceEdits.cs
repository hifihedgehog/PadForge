using PadForge.Engine;

namespace PadForge.Tests
{
    /// <summary>
    /// One control of the Touch Controller's device set through
    /// <see cref="TouchControllerDevice.Edit{T}"/>, the one way the touch
    /// windows write it, for tests that set a single control.
    /// </summary>
    internal static class TouchControllerDeviceEdits
    {
        internal static void SetButton(this TouchControllerDevice device, int code, bool down)
            => device.Edit((code, down), static (e, a) => e.SetButton(a.code, a.down));

        internal static void SetAxis(this TouchControllerDevice device, int code, int value)
            => device.Edit((code, value), static (e, a) => e.SetAxis(a.code, a.value));

        /// <summary>A stick's two axes, <paramref name="firstAxis"/> and the
        /// next, in one change.</summary>
        internal static void SetStick(this TouchControllerDevice device, int firstAxis, int x, int y)
            => device.Edit((firstAxis, x, y), static (e, a) => { e.SetAxis(a.firstAxis, a.x); e.SetAxis(a.firstAxis + 1, a.y); });

        internal static void SetHat(this TouchControllerDevice device, int centidegrees)
            => device.Edit(centidegrees, static (e, v) => e.SetHat(v));

        internal static void SetFinger(this TouchControllerDevice device, int finger, float x, float y, bool down, float pressure = 1f)
            => device.Edit((finger, x, y, down, pressure), static (e, a) => e.SetFinger(a.finger, a.x, a.y, a.down, a.pressure));

        internal static void SetTouchpadClick(this TouchControllerDevice device, bool down)
            => device.Edit(down, static (e, v) => e.SetTouchpadClick(v));
    }
}
