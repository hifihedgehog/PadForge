using System.Threading;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  The Touch Controller's Press Rumble (#599)
        // ─────────────────────────────────────────────

        /// <summary>The pulse's strength on both motors, in percent.</summary>
        internal const byte TouchControllerPulsePercent = 60;

        /// <summary>The pulse at full strength, then its fade, in ms: a tick a
        /// thumb feels, shorter than a held press.</summary>
        internal const int TouchControllerPulseHoldMs = 30, TouchControllerPulseFadeMs = 20;

        // One bit per slot whose Touch Controller press asks for a pulse,
        // until the poll thread takes them.
        private int _touchControllerPulses;

        /// <summary>A press on the Touch Controller asks for a short pulse on
        /// the rumble devices of a slot. Any thread: the touch windows' own
        /// raises it, and the poll thread fires it
        /// (<see cref="FireTouchControllerPulses"/>), since the slot's rumble
        /// override is read and written there only.</summary>
        public void RequestTouchControllerPulse(int slot)
        {
            if ((uint)slot >= MaxPads) return;
            Interlocked.Or(ref _touchControllerPulses, 1 << slot);
        }

        /// <summary>The pulses asked for while the engine idles: no slot is
        /// active, so no motor would take one, and a pulse kept for later
        /// would play long after its press.</summary>
        private void DropTouchControllerPulses()
        {
            if (Volatile.Read(ref _touchControllerPulses) != 0) Interlocked.Exchange(ref _touchControllerPulses, 0);
        }

        /// <summary>The pulses asked for since the last pass, on the poll
        /// thread after the macro pass, through each slot's rumble override,
        /// the one a Rumble macro and the steering lock's pulse fire, so the
        /// next pass's force feedback merges it into every rumble device of
        /// the slot. A slot whose override already plays, a macro's Sticky
        /// hold among them, keeps it: a pulse would cut the hold short.</summary>
        private void FireTouchControllerPulses()
        {
            if (Volatile.Read(ref _touchControllerPulses) == 0) return;
            int slots = Interlocked.Exchange(ref _touchControllerPulses, 0);
            for (int slot = 0; slot < MaxPads && slots != 0; slot++, slots >>= 1)
            {
                if ((slots & 1) == 0) continue;
                var ovr = MacroRumbleOverrides[slot];
                if (ovr == null || ovr.IsActive) continue;
                ovr.FireReactive(TouchControllerPulsePercent, TouchControllerPulsePercent,
                    TouchControllerPulseHoldMs, TouchControllerPulseFadeMs);
            }
        }
    }
}
