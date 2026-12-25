using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine;
using static SDL3.SDL;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ── A controller back from the release's port cycle ──
        //
        // The release (HiddenControllerRelease) cycles the USB port of a
        // controller PadForge just hid. The controller leaves and is back on
        // the same device path within about a fifth of a second, and SDL can
        // lose it for good over that. The failed read ends the joystick and
        // leaves the device's entry with its dead handle. SDL's HIDAPI scan
        // drops such an entry only when it finds the path gone, so a scan that
        // looks for the first time after the controller is back keeps the
        // entry, opens nothing, and no later scan or device change opens it
        // either (the fork's SDL_hidapijoystick.c, HIDAPI_UpdateDeviceList).
        // A scan asks DirectInput before HIDAPI
        // (SDL_joystick.c, SDL_UpdatePendingJoystickDevices), and a listing
        // there that takes longer than the controller was away is enough.
        //
        // An entry whose model is on SDL's ignore list is closed, and it is
        // opened anew once the model is off the list again
        // (HIDAPI_IgnoredDevicesChanged, HIDAPI_SetupDeviceDriver). So the
        // device sweep looks after each controller the release cycled, and
        // where SDL has lost one it puts the model on the list for one SDL
        // update and takes it off for the next. The controller stays on its
        // port meanwhile. SDL's list knows only models, so another controller
        // of the same model closes and opens with it.

        /// <summary>The controllers the release cycled whose return no sweep
        /// has settled yet. The release adds one right before it cycles the
        /// port, from the thread pool. The device sweep looks at them on the
        /// poll thread, and each leaves the list at the first look that finds
        /// it open again, lost or gone.</summary>
        internal sealed class CycledControllers
        {
            /// <summary>How long SDL gets to open a controller by itself once
            /// Windows has it back. SDL's first two scans come 50 and 300 ms
            /// after a device change, and a scan can take some hundred
            /// milliseconds.</summary>
            internal const int OpenGraceMs = 1000;

            /// <summary>How long after its cycle a controller may still be
            /// away. One that is not back by then has left.</summary>
            internal const int ReturnMs = 3000;

            private sealed class Cycled
            {
                public DateTime At;
                public bool Looked;
                public ushort VendorId, ProductId;

                /// <summary>SDL's joysticks on this node from before the
                /// cycle. SDL numbers each connection anew, so one that is
                /// not among them is the controller's return.</summary>
                public readonly HashSet<uint> Before = new();
            }

            private readonly Dictionary<string, Cycled> _ids = new(StringComparer.OrdinalIgnoreCase);
            private int _count;

            /// <summary>Whether a cycled controller is still to be looked at.
            /// The sweep asks this first and does nothing more without
            /// one.</summary>
            internal bool Any => System.Threading.Volatile.Read(ref _count) > 0;

            /// <summary>A USB port is about to be cycled, and these are the
            /// HID ids of the controller on it.</summary>
            internal void Add(IEnumerable<string> hidIds, DateTime cycledUtc)
            {
                lock (_ids)
                {
                    foreach (string id in hidIds)
                        if (!string.IsNullOrEmpty(id)) _ids[id] = new Cycled { At = cycledUtc };
                    System.Threading.Volatile.Write(ref _count, _ids.Count);
                }
            }

            /// <summary>One sweep's look at each of them. Returns the ones SDL
            /// has lost, with the model SDL knows them by: Windows dates their
            /// arrival after the cycle, <see cref="OpenGraceMs"/> have passed
            /// since, and SDL lists no joystick on their node.
            /// <paramref name="open"/> is what PadForge has open, from the
            /// sweeps before this one, and <paramref name="listed"/> what SDL
            /// lists now, both by HID id. A node SDL read nothing from before
            /// the cycle, such as a controller's second collection, has
            /// nothing to lose.</summary>
            internal List<(string Id, ushort VendorId, ushort ProductId)> Look(
                IReadOnlyCollection<(uint Joystick, string Id, ushort VendorId, ushort ProductId)> open,
                IReadOnlyCollection<(uint Joystick, string Id)> listed,
                Func<string, DateTime?> arrivalUtc, DateTime nowUtc)
            {
                var lost = new List<(string, ushort, ushort)>();
                lock (_ids)
                {
                    foreach (string id in _ids.Keys.ToArray())
                    {
                        Cycled one = _ids[id];
                        if (!one.Looked)
                        {
                            one.Looked = true;
                            foreach (var joystick in open)
                            {
                                if (!string.Equals(joystick.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                                one.Before.Add(joystick.Joystick);
                                (one.VendorId, one.ProductId) = (joystick.VendorId, joystick.ProductId);
                            }
                        }
                        if (Settled(id, one, listed, arrivalUtc, nowUtc, out bool isLost)) _ids.Remove(id);
                        if (isLost) lost.Add((id, one.VendorId, one.ProductId));
                    }
                    System.Threading.Volatile.Write(ref _count, _ids.Count);
                }
                return lost;
            }

            private static bool Settled(string id, Cycled one, IReadOnlyCollection<(uint Joystick, string Id)> listed,
                Func<string, DateTime?> arrivalUtc, DateTime nowUtc, out bool lost)
            {
                lost = false;
                if (one.Before.Count == 0) return true;
                bool stillListed = false;
                foreach (var joystick in listed)
                {
                    if (!string.Equals(joystick.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!one.Before.Contains(joystick.Joystick)) return true;
                    stillListed = true;
                }
                if (arrivalUtc(id) is DateTime arrived && arrived > one.At)
                {
                    if ((nowUtc - arrived).TotalMilliseconds is >= 0 and < OpenGraceMs) return false;
                    // A joystick from before the cycle that SDL lists still is
                    // one whose end SDL has not read yet.
                    if (!stillListed) return lost = true;
                }
                return (nowUtc - one.At).TotalMilliseconds is < 0 or >= ReturnMs;
            }
        }

        private readonly CycledControllers _cycledControllers = new();

        /// <summary>The release is about to cycle the USB port of a controller
        /// with these HID ids. The device sweep then sees to it that SDL has
        /// the controller open again. Called from the thread pool.</summary>
        internal void WatchCycled(IEnumerable<string> hidIds, DateTime cycledUtc) => _cycledControllers.Add(hidIds, cycledUtc);

        /// <summary>The device sweep's look at the controllers the release
        /// cycled. <paramref name="joysticks"/> is what SDL lists. True when
        /// SDL was made to open one again, and the sweep then lists the
        /// joysticks anew.</summary>
        private bool OpenCycledAgain(uint[] joysticks)
        {
            if (!_cycledControllers.Any) return false;
            // SDL's own path on both sides. A controller read through XInput
            // has no node there, and SDL's XInput backend finds it again by
            // itself.
            var open = _openedSdlInstanceIds.Where(o => o.Value != null)
                .Select(o => (o.Key, HidHideController.DevicePathToInstanceId(o.Value.SdlDevicePath), o.Value.VendorId, o.Value.ProductId)).ToArray();
            var listed = joysticks.Select(id => (id, HidHideController.DevicePathToInstanceId(SDL_GetJoystickPathForID(id)))).ToArray();
            return OpenCycledAgain(_cycledControllers, open, listed, HidHideController.LastArrivalUtc, DateTime.UtcNow,
                value =>
                {
                    // The model's controllers close and open: PadForge's own
                    // drop, with no connection overlay (#600 item 42).
                    OwnDrops.Every();
                    return WriteHintUnderJoystickLock(SDL_HINT_JOYSTICK_BLACKLIST_DEVICES, value);
                },
                SDL_UpdateJoysticks);
        }

        /// <summary>The look and what follows from it, with SDL and Windows
        /// handed in. The models of all the lost controllers go on the ignore
        /// list together, behind what PadForge keeps on it
        /// (<see cref="JoystickBlacklistDevices"/>), and that alone is written
        /// back, whatever the update in between does. A list SDL does not
        /// take, since an environment variable outranks it, stays as it
        /// was.</summary>
        internal static bool OpenCycledAgain(CycledControllers cycled,
            IReadOnlyCollection<(uint Joystick, string Id, ushort VendorId, ushort ProductId)> open,
            IReadOnlyCollection<(uint Joystick, string Id)> listed,
            Func<string, DateTime?> arrivalUtc, DateTime nowUtc,
            Func<string, bool> writeIgnoreList, Action updateSdl)
        {
            var lost = cycled.Look(open, listed, arrivalUtc, nowUtc);
            if (lost.Count == 0) return false;
            string models = string.Join(",", lost.Select(c => $"0x{c.VendorId:x4}/0x{c.ProductId:x4}").Distinct());
            bool taken = false;
            try
            {
                taken = writeIgnoreList(JoystickBlacklistDevices + "," + models);
                if (taken) updateSdl();
            }
            finally { writeIgnoreList(JoystickBlacklistDevices); }
            if (taken) updateSdl();
            SdlDiagLog.WriteLine($"DEV back from its port cycle and not open in SDL [{string.Join(" | ", lost.Select(c => c.Id))}]: "
                + (taken ? $"{models} was on SDL's ignore list for one update" : $"SDL did not take {models} on its ignore list"));
            return taken;
        }
    }
}
