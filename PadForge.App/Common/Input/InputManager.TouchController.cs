using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  The Touch Controller's device (#599)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Registers the Touch Controller's device, as a program's device is
        /// registered (RegisterProgramDevice): its row is found and loaded
        /// under the device list's lock, so a settings reload on the window
        /// thread sees it either before the find or loaded and online, and a
        /// surface change reloads the row through
        /// <see cref="TouchControllerDevice.CapabilitiesChanged"/>, as a
        /// program device's new shape does. A device already online is reloaded
        /// in place. The device outlives this manager: the Touch Controller's
        /// service registers it with each start's manager.
        /// </summary>
        public void RegisterTouchControllerDevice(TouchControllerDevice device)
        {
            if (device == null) return;
            lock (_touchControllerDevices)
            {
                // A manager that stopped takes no device: the next start's
                // manager registers it.
                if (_touchControllerDevicesReleased) return;
                _touchControllerDevices.Add(device);
                device.CapabilitiesChanged -= OnTouchControllerCapabilitiesChanged;
                device.CapabilitiesChanged += OnTouchControllerCapabilitiesChanged;
            }

            // Attached before its row goes online, so no reader sees an
            // online row whose device says it is gone.
            device.SetAttached(true);
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                UserDevice ud = FindOrCreateUserDevice(device.InstanceGuid, device.ProductGuid);
                RegistrationFoundForTest?.Invoke();
                ud.LoadFromExternalDevice(device);
                ud.IsOnline = true;
            }

            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        // The Touch Controller devices this manager took, so it takes its
        // handler off each at Dispose (ReleaseTouchControllerDevices). One in
        // practice: one screen shows one pad.
        private readonly HashSet<TouchControllerDevice> _touchControllerDevices = new();
        private bool _touchControllerDevicesReleased;

        /// <summary>Takes this manager's handler off every Touch Controller
        /// device it registered, at its Dispose, as ReleaseProgramDevices
        /// does, so a device the next start's manager takes raises no stopped
        /// manager's handler.</summary>
        internal void ReleaseTouchControllerDevices()
        {
            lock (_touchControllerDevices)
            {
                _touchControllerDevicesReleased = true;
                foreach (var device in _touchControllerDevices)
                    device.CapabilitiesChanged -= OnTouchControllerCapabilitiesChanged;
                _touchControllerDevices.Clear();
            }
        }

        /// <summary>Takes the Touch Controller's device offline with its
        /// mapped outputs at rest, through the path a program device takes
        /// (UnregisterExternalDevice). The row stays, as any disconnected
        /// device's does.</summary>
        public void UnregisterTouchControllerDevice(TouchControllerDevice device)
        {
            if (device == null) return;
            lock (_touchControllerDevices)
            {
                _touchControllerDevices.Remove(device);
                device.CapabilitiesChanged -= OnTouchControllerCapabilitiesChanged;
            }
            device.SetAttached(false);
            UnregisterExternalDevice(device.InstanceGuid);
        }

        // ── The Touch Controller's macros (#599): a flag the UI tick takes ──

        /// <summary>1 after a Toggle Touch Controller macro, until
        /// InputService takes it on the UI thread and flips the profile's
        /// switch, as Toggle Magnifier's flag is carried.</summary>
        public int ToggleTouchControllerRequested;

        /// <summary>The last Show Touch Controller Pad macro's request, until
        /// InputService takes it on the UI thread. A later request before the
        /// tick stands over an earlier one.</summary>
        public TouchControllerPadRequest PendingTouchControllerPad;

        /// <summary>How long the pad stays up after Touch Controller While
        /// Held's last beat: Magnifier While Held's 100 ms.</summary>
        internal const int TouchControllerHoldMs = MagnifierHoldMs;

        private long _touchControllerHeldUntil;

        /// <summary>A Toggle Touch Controller macro, for the UI thread to
        /// carry out.</summary>
        private void RequestTouchControllerToggle()
        {
            Interlocked.Exchange(ref ToggleTouchControllerRequested, 1);
            PadForge.Services.UiWake.Request();
        }

        /// <summary>A Show Touch Controller Pad macro, for the UI thread to
        /// carry out.</summary>
        private void RequestTouchControllerPad(PadForge.Services.TouchController.TouchControllerPadStep step, string name)
        {
            Interlocked.Exchange(ref PendingTouchControllerPad, new TouchControllerPadRequest(step, name ?? string.Empty));
            PadForge.Services.UiWake.Request();
        }

        /// <summary>Touch Controller While Held's beat, once a frame while its
        /// macro is held. Release needs no call: the hold lapses
        /// <see cref="TouchControllerHoldMs"/> after the last beat.</summary>
        private void NoteTouchControllerHeld()
        {
            Interlocked.Exchange(ref _touchControllerHeldUntil, Environment.TickCount64 + TouchControllerHoldMs);
            PadForge.Services.UiWake.Request();
        }

        /// <summary>A Touch Controller While Held macro is held.</summary>
        public bool TouchControllerHeld => Environment.TickCount64 < Interlocked.Read(ref _touchControllerHeldUntil);

        /// <summary>The showing pad changed the device's surface. Its row
        /// reads the surface again, so the Devices page and every picker list
        /// exactly the new pad's controls.</summary>
        private void OnTouchControllerCapabilitiesChanged()
        {
            try
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    foreach (var ud in SettingsManager.UserDevices.Items)
                        if (ud?.Device is TouchControllerDevice touch && ud.IsOnline)
                            ud.LoadFromExternalDevice(touch);
                }
            }
            catch (InvalidOperationException)
            {
                // A row list that changed under the walk. The next surface
                // change or registration reloads it.
            }
            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What a Show Touch Controller Pad macro asked for (#599): a
    /// pad by its name, or the next or the previous one.</summary>
    public sealed record TouchControllerPadRequest(PadForge.Services.TouchController.TouchControllerPadStep Step, string Name);
}
