using System;
using System.Collections.Generic;
using Microsoft.Win32;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Services
{
    /// <summary>
    /// The device overlays (#600): the flyout names a mapped device when it
    /// disconnects and when it connects, each behind its own switch under
    /// Extras, Overlays. This part reads the mapped rows, hands them to
    /// <see cref="DeviceOverlayDirector"/>, which holds every rule, and shows
    /// the line it answers with on the profile flyout's window.
    /// </summary>
    public partial class InputService
    {
        private readonly DeviceOverlayDirector _deviceOverlays = new DeviceOverlayDirector();

        /// <summary>The director, so tests can read what it knows.</summary>
        internal DeviceOverlayDirector DeviceOverlays => _deviceOverlays;

        // The readings of one walk and the copy of the device list they are
        // made from, both kept between walks so a walk allocates nothing.
        private readonly List<DeviceOverlayReading> _deviceOverlayReadings = new List<DeviceOverlayReading>();
        private UserDevice[] _deviceOverlayRows;

        // The last USB port cycle of PadForge's own that the overlays were
        // told of (HiddenControllerRelease.LastCycleAt), and the last other
        // work of its own that drops devices for a while (OwnDrops.Settle).
        private long _deviceOverlayCycleSeen = DeviceOverlayDirector.Never;
        private long _deviceOverlaySettleSeen = DeviceOverlayDirector.Never;

        /// <summary>Whether a device's row is a connection, one that can
        /// raise an overlay. The Devices page's own rule for a device a person
        /// plugs in, the one its count of connected devices and Home's use
        /// (<see cref="DeviceRowViewModel.IsCountedDevice"/>,
        /// <see cref="CountConnectedDevices"/>): no merged row, no
        /// consumer-control collection, and no row PadForge or an extra
        /// feeds, so Twitch Chat, a microphone's voice phrases, Game
        /// Telemetry, a keyboard screen, an overlay, a Web Controller's
        /// phone and a Remote Link peer raise none. A MIDI device, a Falcon
        /// and an analog keyboard stand for a device and do. So does a
        /// device a plugin, a script, an assistant, the Test Controller or a
        /// replay adds (program://), which the Devices page does not
        /// count.</summary>
        internal static bool RaisesDeviceOverlays(UserDevice ud)
            => ud != null && ud.InstanceGuid != Guid.Empty
               && !IsVirtualOrShadowDevice(ud)
               && (DeviceRowViewModel.IsCountedDevice(ud.DevicePath, DeviceTypeGlyph.KeyFor(ud.CapType))
                   || (ud.DevicePath != null && ud.DevicePath.StartsWith("program://", StringComparison.Ordinal)));

        /// <summary>Reads every mapped device into <paramref name="into"/>:
        /// each device assigned to a virtual controller that exists and is
        /// on, with those controllers as bits, whether it is online and
        /// whether it raises overlays, with the stamp of PadForge's own work that
        /// covers it (<see cref="OwnDrops"/>), read after the row so a row
        /// read away has its stamp seen. Each list is held only for its copy,
        /// and neither inside the other, as the dashboard's walk reads them
        /// (<see cref="CopyDeviceRows"/>).</summary>
        internal static void ReadMappedDevices(List<DeviceOverlayReading> into, ref UserDevice[] rows)
        {
            into.Clear();
            var settings = SettingsManager.UserSettings;
            var devices = SettingsManager.UserDevices;
            if (settings == null || devices == null) return;

            lock (settings.SyncRoot)
            {
                foreach (var setting in settings.Items)
                {
                    if (setting == null) continue;
                    int slot = setting.MapTo;
                    if (slot < 0 || slot >= InputManager.MaxPads) continue;
                    if (!SettingsManager.SlotCreated[slot] || !SettingsManager.SlotEnabled[slot]) continue;
                    int at = IndexOfReading(into, setting.InstanceGuid);
                    if (at < 0) into.Add(new DeviceOverlayReading(setting.InstanceGuid, false, 1 << slot, false));
                    else into[at] = new DeviceOverlayReading(setting.InstanceGuid, false, into[at].Slots | (1 << slot), false);
                }
            }
            if (into.Count == 0) return;

            // An assignment whose device has no row stays as it was made
            // above: not online, and raising nothing.
            foreach (var ud in CopyDeviceRows(devices, ref rows))
            {
                if (ud == null) continue;
                int at = IndexOfReading(into, ud.InstanceGuid);
                if (at >= 0)
                {
                    bool online = ud.IsOnline;
                    into[at] = new DeviceOverlayReading(ud.InstanceGuid, online, into[at].Slots, RaisesDeviceOverlays(ud),
                        OwnDrops.EveryAt, OwnDrops.RowAt(ud.InstanceGuid));
                }
            }
        }

        private static int IndexOfReading(List<DeviceOverlayReading> readings, Guid device)
        {
            for (int i = 0; i < readings.Count; i++)
                if (readings[i].Device == device) return i;
            return -1;
        }

        /// <summary>The last walk found the director with nothing counting
        /// down and nothing to say until a device changes.</summary>
        private bool _deviceOverlaysQuiet;

        /// <summary>The walk's due time on the clock's quarter-second grid.</summary>
        private long _nextDeviceOverlayWalk;

        internal enum OverlayWalk
        {
            /// <summary>Not yet: the next quarter second.</summary>
            Wait,
            /// <summary>Walk now.</summary>
            Walk,
            /// <summary>A parked timer's pass for a change: the walk waits for
            /// the next quarter second at the timer's full rate.</summary>
            WaitAtFullRate,
        }

        /// <summary>When the device overlays' walk runs, pure for the tests. The
        /// walks fall on the clock's quarter seconds, as they fall every
        /// quarter second while the timer runs at its rate. With the timer
        /// parked and the director quiet, its once a second tick walks, which
        /// changes nothing while the director is quiet, and a pass a change
        /// asked for waits for the next quarter second at the full rate, the
        /// walk a timer at its rate would have made.</summary>
        internal static OverlayWalk WhenToWalk(long nowMs, long nextWalkMs, bool parked, bool quiet, bool timerTick)
        {
            if (parked && quiet)
            {
                if (timerTick || nowMs % DeviceOverlayDirector.WalkMs == 0) return OverlayWalk.Walk;
                return OverlayWalk.WaitAtFullRate;
            }
            return nowMs >= nextWalkMs ? OverlayWalk.Walk : OverlayWalk.Wait;
        }

        /// <summary>The first quarter second of the clock after <paramref name="nowMs"/>.</summary>
        internal static long NextQuarter(long nowMs) => nowMs - nowMs % DeviceOverlayDirector.WalkMs + DeviceOverlayDirector.WalkMs;

        /// <summary>UI-timer leg for the device overlays, four times a second.
        /// Gated inside, as the flyouts beside it are: with both switches
        /// off the director forgets what it knew, so an overlay turned on later
        /// starts from what is true then.</summary>
        private void UpdateDeviceOverlays(bool noteDrops, bool noteReturns)
        {
            long now = Environment.TickCount64;
            // With both switches off a walk only forgets, at any time.
            var step = noteDrops || noteReturns
                ? WhenToWalk(now, _nextDeviceOverlayWalk, UiTimerParked, _deviceOverlaysQuiet, _uiPassIsTimerTick)
                : OverlayWalk.Walk;
            switch (step)
            {
                case OverlayWalk.Wait:
                    return;
                case OverlayWalk.WaitAtFullRate:
                    _nextDeviceOverlayWalk = NextQuarter(now);
                    _deviceOverlaysQuiet = false;
                    return;
            }
            _nextDeviceOverlayWalk = NextQuarter(now);
            try
            {
                // A hidden controller's USB port that PadForge cycled drops
                // the controller and brings it back. Nothing is said of
                // either, at an engine start or when a device is hidden.
                long cycled = _controllerRelease.LastCycleAt;
                if (cycled > _deviceOverlayCycleSeen)
                {
                    _deviceOverlayCycleSeen = cycled;
                    _deviceOverlays.Mark(cycled);
                }
                // A Bluetooth radio or a device's driver PadForge restarted:
                // the same, for every device.
                long settled = OwnDrops.SettleAt;
                if (settled > _deviceOverlaySettleSeen)
                {
                    _deviceOverlaySettleSeen = settled;
                    _deviceOverlays.Mark(settled);
                }

                if (noteDrops || noteReturns) ReadMappedDevices(_deviceOverlayReadings, ref _deviceOverlayRows);
                else _deviceOverlayReadings.Clear();

                // The flyout shows one thing at a time. A profile switch or
                // the controllers turned on or off holds every decision
                // until it has left, and an overlay that is up holds the next
                // line. An overlay that is up changes in place as the devices it
                // names change.
                bool up = _switchOverlay != null && _switchOverlay.IsUp;
                bool shown = up && _switchOverlay.IsShowingDeviceOverlay;
                var note = _deviceOverlays.Tick(now,
                    _inputManager?.DevicesEnumeratedSince ?? DeviceOverlayDirector.Never,
                    _deviceOverlayReadings, noteDrops, noteReturns,
                    waiting: up && !shown, free: !up, shown: shown);
                // Whether a walk with these readings would decide nothing
                // more: the parked UI timer's rule (UiDutyLive).
                _deviceOverlaysQuiet = note.Kind == DeviceOverlayKind.None
                    && _deviceOverlays.QuietAfter(_deviceOverlayReadings, now, noteDrops, noteReturns);
                if (note.Kind == DeviceOverlayKind.None) return;

                string text = DeviceOverlayText(note);
                if (string.IsNullOrEmpty(text)) return;
                if (note.InPlace)
                {
                    // The same overlay, its words and glyph changed with no
                    // slide in (#600 item 42).
                    SwitchOverlay().UpdateDeviceOverlay(text, note.Kind == DeviceOverlayKind.IsBack, restartTime: !note.Grows);
                    return;
                }
                // On the monitor of the window in front, clicks passing
                // through, a drop for four seconds (#600 item 42).
                SwitchOverlay().ShowDeviceOverlay(text, note.Kind == DeviceOverlayKind.Connected);
            }
            catch { /* a note must never break the tick */ }
        }

        /// <summary>The words of a line, or null when it names a device that
        /// has no row any more. A line for one device carries the name the
        /// Devices list shows. A drop that left a controller with no device
        /// names the controller as the interface does (Virtual Controller
        /// 2), and a return carries the battery level when PadForge knows
        /// it.</summary>
        internal string DeviceOverlayText(DeviceOverlayLine note)
        {
            string device = null, controller = null;
            int battery = -1;
            if (note.Count > 1)
            {
                // A burst names each device it took (#600 item 42). A
                // device that has no row any more is left out, and one left
                // alone is said as its own line.
                var names = new List<string>(note.Devices.Count);
                Guid only = Guid.Empty;
                foreach (var each in note.Devices)
                {
                    string name = LocalizedDeviceName(FindUserDevice(each));
                    if (string.IsNullOrEmpty(name)) continue;
                    names.Add(name);
                    only = each;
                }
                if (names.Count == 0) return null;
                if (names.Count == 1)
                    return DeviceOverlayText(new DeviceOverlayLine(note.Kind, 1, only, -1) { Times = note.Times });
                return DeviceOverlayDirector.Text(new DeviceOverlayLine(note.Kind, names.Count, Guid.Empty, -1, note.Devices),
                    null, null, -1, names);
            }
            if (note.Count == 1)
            {
                var ud = FindUserDevice(note.Device);
                device = LocalizedDeviceName(ud);
                if (string.IsNullOrEmpty(device)) return null;
                if (note.Kind == DeviceOverlayKind.Connected) battery = GetEffectiveBattery(ud).Pct;
                if (note.EmptiedSlot >= 0 && note.EmptiedSlot < _mainVm.Pads.Count)
                    controller = _mainVm.Pads[note.EmptiedSlot].SlotLabel;
            }
            return DeviceOverlayDirector.Text(note, device, controller, battery);
        }

        /// <summary>Whether a device overlay is on screen. The shift-layer
        /// flyout stands in the same place and gives way to it
        /// (<see cref="UpdateShiftLayerFlyout"/>).</summary>
        private bool DeviceOverlayIsUp => _switchOverlay != null && _switchOverlay.IsShowingDeviceOverlay;

        /// <summary>An engine start: the rows of the new run say nothing
        /// until they have settled, so a device that was connected all along
        /// raises no overlay, and nothing of an earlier run is kept. Windows'
        /// sleep is listened for from here to the stop.</summary>
        private void StartDeviceOverlays()
        {
            _nextDeviceOverlayWalk = 0;
            _deviceOverlays.Reset();
            _deviceOverlays.Mark(Environment.TickCount64);
            SystemEvents.PowerModeChanged -= OnDeviceOverlayPowerMode;
            SystemEvents.PowerModeChanged += OnDeviceOverlayPowerMode;
        }

        /// <summary>An engine stop: nothing is said of the rows it takes
        /// offline, and nothing is kept for the next run.</summary>
        private void StopDeviceOverlays()
        {
            SystemEvents.PowerModeChanged -= OnDeviceOverlayPowerMode;
            _deviceOverlays.Reset();
        }

        /// <summary>Windows is going to sleep, or has woken: the rows are
        /// old from that moment. Raised on a thread of Windows' own, so the
        /// mark is made on the interface's thread, where the walk
        /// runs.</summary>
        private void OnDeviceOverlayPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Suspend && e.Mode != PowerModes.Resume) return;
            _dispatcher.BeginInvoke(new Action(() => _deviceOverlays.Mark(Environment.TickCount64)));
        }

        /// <summary>The one diagnostics line for a device that dropped three
        /// times or more in a minute and now says nothing for five.</summary>
        private void LogDeviceOverlaySilence(Guid device, int drops)
        {
            string name = LocalizedDeviceName(FindUserDevice(device)) ?? device.ToString();
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"DEVOVERLAY {name} dropped {drops} times in a minute. Its notes rest for five minutes.");
        }
    }
}
