using System.Collections.Generic;
using PadForge.Common.Input;
using PadForge.Engine;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// What a press on the Touch Controller plays (#599), both off by
    /// default. Press Sound: a short click through the sound macros' route
    /// (SoundMacroService), on the speakers of the pads of the Touch
    /// Controller's virtual controller, or the PC's default output when it
    /// has none. Press Rumble: a short pulse on the rumble devices assigned
    /// to the same virtual controller, such as a handheld's built-in pad,
    /// through the slot's rumble override, which the engine fires on its own
    /// thread. The device has no motor of its own.
    /// </summary>
    internal static class TouchControllerPressFeedback
    {
        /// <summary>Plays a press's feedback, off the touch thread, only
        /// while the engine runs: a sound started after the engine stopped
        /// would open an output that the engine's stop has already let go
        /// (SoundMacroService.StopAll), and a pulse would reach no motor.</summary>
        internal static void Play(bool sound, bool rumble, InputManager engine)
        {
            if (engine == null || !engine.IsRunning) return;
            var slots = SlotsOf(TouchControllerDevice.TouchControllerInstanceGuid);
            if (slots.Count == 0) return;
            if (sound) SoundMacroService.PlayPressClick(slots[0]);
            if (rumble && engine != null)
                foreach (int slot in slots) engine.RequestTouchControllerPulse(slot);
        }

        /// <summary>The virtual controllers the device is assigned to, the
        /// lowest first.</summary>
        internal static List<int> SlotsOf(System.Guid device)
        {
            var slots = new List<int>();
            var settings = SettingsManager.UserSettings;
            if (settings == null) return slots;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us != null && us.InstanceGuid == device && us.MapTo >= 0 && !slots.Contains(us.MapTo)) slots.Add(us.MapTo);
            }
            slots.Sort();
            return slots;
        }
    }
}
