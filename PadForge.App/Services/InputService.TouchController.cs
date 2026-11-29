using System.Threading;
using PadForge.Services.TouchController;

namespace PadForge.Services
{
    public partial class InputService
    {
        // ─────────────────────────────────────────────
        //  The Touch Controller (#599)
        // ─────────────────────────────────────────────

        /// <summary>The Touch Controller's state and its two hosts, for the
        /// whole life of PadForge: its page reads the status from here, and
        /// the overlay and arrange lanes set their hosts on it.</summary>
        internal TouchControllerService TouchController { get; private set; }

        // Touch Controller While Held's hold as the last tick saw it.
        private bool _touchControllerHeld;

        /// <summary>Every UI tick while the engine runs, ungated by focus,
        /// since a game holds it: the Touch Controller's macros, as the
        /// crosshairs' are carried (TickCrosshairs). Toggle Touch Controller
        /// flips the profile's switch, Show Touch Controller Pad shows its
        /// pad, and While Held's hold shows the pad until it lapses.</summary>
        private void TickTouchController()
        {
            var engine = _inputManager;
            var touch = TouchController;
            if (engine == null || touch == null) return;
            if (Interlocked.Exchange(ref engine.ToggleTouchControllerRequested, 0) != 0)
                touch.Toggle();
            if (Interlocked.Exchange(ref engine.PendingTouchControllerPad, null) is { } request)
                touch.ShowPad(request.Step, request.Name);
            bool held = engine.TouchControllerHeld;
            if (held != _touchControllerHeld)
            {
                _touchControllerHeld = held;
                touch.SetWhileHeld(held);
            }
        }
    }
}
