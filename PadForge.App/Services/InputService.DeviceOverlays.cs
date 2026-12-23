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
    /// The device overlays: the flyout names a mapped device when it
    /// disconnects and when it connects (#600), and a device no virtual
    /// controller uses when it connects (#623), each behind its own switch
    /// under Extras, Overlays. This part reads the rows, hands them to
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

        // The rows the last walk read, so the next can tell a row that joined
        // the list since (#623).
        private readonly SeenRows _deviceOverlaySeen = new SeenRows();

        /// <summary>The rows one walk read, so the next can tell a row that
        /// joined the device list since (#623): a device plugged in for the
        /// first time has no row until it connects. Two sets that change
        /// places each walk, so nothing is allocated once they have
        /// grown.</summary>
        internal sealed class SeenRows
        {
            private HashSet<Guid> _last = new HashSet<Guid>();
            private HashSet<Guid> _now = new HashSet<Guid>();
            private bool _walked;

            /// <summary>Whether the row was not among the last walk's, once
            /// there was a last walk.</summary>
            internal bool Joined(Guid row) => _walked && !_last.Contains(row);

            internal void Saw(Guid row) => _now.Add(row);

            /// <summary>The walk has read every row.</summary>
            internal void EndWalk()
            {
                (_last, _now) = (_now, _last);
                _now.Clear();
                _walked = true;
            }

            /// <summary>No walk to compare with: the rows were not read, or
            /// the engine started or stopped.</summary>
            internal void Forget()
            {
                _last.Clear();
                _now.Clear();
                _walked = false;
            }
        }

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

        /// <summary>The bit of a device's group on the Devices page in the
        /// Unmapped Device Overlay's kinds (#623).</summary>
        internal static int UnmappedKindBitOf(UserDevice ud)
            => DashboardViewModel.UnmappedKindBit(DevicesViewModel.FilterOf(DeviceTypeGlyph.KeyFor(ud.CapType)));

        /// <summary>Reads every mapped device into <paramref name="into"/>:
        /// each device assigned to a virtual controller that exists and is
        /// on, with those controllers as bits. The Keyboard Screen's list of
        /// devices that are not connected reads the same (#600 item
        /// 43).</summary>
        internal static void ReadMappedDevices(List<DeviceOverlayReading> into, ref UserDevice[] rows)
            => ReadDevices(into, ref rows, unmappedKinds: 0);

        /// <summary>Reads every mapped device into <paramref name="into"/>:
        /// each device assigned to a virtual controller that exists and is
        /// on, with those controllers as bits, whether it is online and
        /// whether it raises overlays, with the stamp of PadForge's own work that
        /// covers it (<see cref="OwnDrops"/>), read after the row so a row
        /// read away has its stamp seen. With
        /// <paramref name="unmappedKinds"/> it reads in the same pass every
        /// device of those kinds that no such controller uses and that
        /// raises overlays, with no controllers, leaving out one hidden from
        /// the Devices list (#611, #623). With <paramref name="seen"/> each
        /// reading says whether its row joined the list since the last walk
        /// that read the rows. Each list is held only for its copy, and
        /// neither inside the other, as the dashboard's walk reads them
        /// (<see cref="CopyDeviceRows"/>).</summary>
        internal static void ReadDevices(List<DeviceOverlayReading> into, ref UserDevice[] rows, int unmappedKinds, SeenRows seen = null)
        {
            into.Clear();
            var settings = SettingsManager.UserSettings;
            var devices = SettingsManager.UserDevices;
            if (settings == null || devices == null)
            {
                seen?.Forget();
                return;
            }

            lock (settings.SyncRoot)
            {
                foreach (var setting in settings.Items)
                {
                    if (setting == null) continue;
                    int slot = setting.MapTo;
                    if (slot < 0 || slot >= InputManager.MaxPads) continue;
                    if (!SettingsManager.SlotCreated[slot] || !SettingsManager.SlotEnabled[slot]) continue;
                    int at = IndexOfReading(into, setting.InstanceGuid, into.Count);
                    if (at < 0) into.Add(new DeviceOverlayReading(setting.InstanceGuid, false, 1 << slot, false));
                    else into[at] = new DeviceOverlayReading(setting.InstanceGuid, false, into[at].Slots | (1 << slot), false);
                }
            }
            if (into.Count == 0 && unmappedKinds == 0)
            {
                // No row is read, so the next walk that reads them has none
                // to compare with.
                seen?.Forget();
                return;
            }

            // An assignment whose device has no row stays as it was made
            // above: not online, and raising nothing.
            int mapped = into.Count;
            foreach (var ud in CopyDeviceRows(devices, ref rows))
            {
                if (ud == null) continue;
                bool joined = seen != null && seen.Joined(ud.InstanceGuid);
                seen?.Saw(ud.InstanceGuid);
                int at = IndexOfReading(into, ud.InstanceGuid, mapped);
                if (at >= 0)
                {
                    bool online = ud.IsOnline;
                    into[at] = new DeviceOverlayReading(ud.InstanceGuid, online, into[at].Slots, RaisesDeviceOverlays(ud),
                        OwnDrops.EveryAt, OwnDrops.RowAt(ud.InstanceGuid), joined);
                    continue;
                }
                if (unmappedKinds == 0 || ud.HiddenFromList) continue;
                if ((unmappedKinds & UnmappedKindBitOf(ud)) == 0 || !RaisesDeviceOverlays(ud)) continue;
                into.Add(new DeviceOverlayReading(ud.InstanceGuid, ud.IsOnline, 0, true,
                    OwnDrops.EveryAt, OwnDrops.RowAt(ud.InstanceGuid), joined));
            }
            seen?.EndWalk();
        }

        /// <summary>The reading of a device among the first
        /// <paramref name="count"/>, or -1.</summary>
        private static int IndexOfReading(List<DeviceOverlayReading> readings, Guid device, int count)
        {
            for (int i = 0; i < count; i++)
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
        /// Gated inside, as the flyouts beside it are: with every switch off
        /// the director forgets what it knew, so an overlay turned on later
        /// starts from what is true then. <paramref name="unmappedKinds"/> is
        /// the Unmapped Device Overlay's kinds while it is on, else 0
        /// (#623).</summary>
        private void UpdateDeviceOverlays(bool drops, bool returns, int unmappedKinds)
        {
            long now = Environment.TickCount64;
            bool unmapped = unmappedKinds != 0;
            bool any = drops || returns || unmapped;
            // With every switch off a walk only forgets, at any time.
            var step = any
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

                // The rows of devices no controller uses are read only while
                // their overlay is on (#623).
                if (any) ReadDevices(_deviceOverlayReadings, ref _deviceOverlayRows, unmappedKinds, _deviceOverlaySeen);
                else
                {
                    _deviceOverlayReadings.Clear();
                    _deviceOverlaySeen.Forget();
                }

                // The flyout shows one thing at a time. A profile switch or
                // the controllers turned on or off holds every decision
                // until it has left, and an overlay that is up holds the next
                // line. An overlay that is up changes in place as the devices
                // it names change.
                bool up = _switchOverlay != null && _switchOverlay.IsUp;
                bool shown = up && _switchOverlay.IsShowingDeviceOverlay;
                var line = _deviceOverlays.Tick(now,
                    _inputManager?.DevicesEnumeratedSince ?? DeviceOverlayDirector.Never,
                    _deviceOverlayReadings, drops, returns,
                    waiting: up && !shown, free: !up, shown: shown, unmapped: unmapped);
                // Whether a walk with these readings would decide nothing
                // more: the parked UI timer's rule (UiDutyLive).
                _deviceOverlaysQuiet = line.Kind == DeviceOverlayKind.None
                    && _deviceOverlays.QuietAfter(_deviceOverlayReadings, now, drops, returns, unmapped);
                if (line.Kind == DeviceOverlayKind.None) return;

                string text = DeviceOverlayText(line);
                if (string.IsNullOrEmpty(text)) return;
                if (line.InPlace)
                {
                    // The same overlay, its words and glyph changed with no
                    // slide in (#600 item 42).
                    SwitchOverlay().UpdateDeviceOverlay(text, line.Kind == DeviceOverlayKind.IsBack, restartTime: !line.Grows);
                    return;
                }
                // On the monitor of the window in front, clicks passing
                // through, a drop for twice the Duration (#600 item 42). A
                // device no controller uses shows its kind's icon in gold
                // (#623).
                if (line.Kind == DeviceOverlayKind.Connected && KindOfUnusedLine(line, out string glyph, out var shape))
                    SwitchOverlay().ShowDeviceOverlay(text, connected: true, kindGlyph: glyph, kindShape: shape);
                else
                    SwitchOverlay().ShowDeviceOverlay(text, line.Kind == DeviceOverlayKind.Connected);
            }
            catch { /* an overlay must never break the tick */ }
        }

        /// <summary>The controllers a device drives now, as bits: each
        /// virtual controller that exists and is on and has the device
        /// assigned, the walk's own rule (<see cref="ReadDevices"/>). 0 for a
        /// device no controller uses. A line reads it when it shows
        /// (#623).</summary>
        internal static int SlotsOf(Guid device)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return 0;
            int slots = 0;
            lock (settings.SyncRoot)
            {
                foreach (var setting in settings.Items)
                {
                    if (setting == null || setting.InstanceGuid != device) continue;
                    int slot = setting.MapTo;
                    if (slot < 0 || slot >= InputManager.MaxPads) continue;
                    if (!SettingsManager.SlotCreated[slot] || !SettingsManager.SlotEnabled[slot]) continue;
                    slots |= 1 << slot;
                }
            }
            return slots;
        }

        /// <summary>The controllers of <paramref name="slots"/> by the names
        /// the interface gives them (Virtual Controller 2), joined by the
        /// language's own list separator, or null for none.</summary>
        private string DrivesText(int slots)
        {
            if (slots == 0) return null;
            var labels = new List<string>(2);
            for (int slot = 0; slot < _mainVm.Pads.Count && slot < 32; slot++)
                if ((slots & (1 << slot)) != 0) labels.Add(_mainVm.Pads[slot].SlotLabel);
            return labels.Count == 0 ? null : string.Join(PadForge.Resources.Strings.Strings.Instance.Search_WhereSeparator, labels);
        }

        /// <summary>Whether every device a connect names is one no
        /// controller uses, and the icon the line shows then: the kind's own,
        /// as the Devices list draws it, when they share a kind, else the
        /// controller glyph every unknown kind takes (#623).</summary>
        private bool KindOfUnusedLine(DeviceOverlayLine line, out string glyph, out System.Windows.Media.Geometry shape)
        {
            glyph = null;
            shape = null;
            string key = null;
            int capType = 0;
            foreach (var device in line.Devices)
            {
                if (SlotsOf(device) != 0) return false;
                var ud = FindUserDevice(device);
                if (ud == null) continue;
                string own = DeviceTypeGlyph.KeyFor(ud.CapType);
                if (key == null)
                {
                    key = own;
                    capType = ud.CapType;
                }
                else if (key != own)
                {
                    glyph = DeviceTypeGlyph.For(-1);
                    return true;
                }
            }
            glyph = DeviceTypeGlyph.For(key == null ? -1 : capType);
            shape = key == null ? null : DeviceTypeGlyph.ShapeFor(capType);
            return true;
        }

        /// <summary>The words of a line, or null when it names a device that
        /// has no row any more. A line for one device carries the name the
        /// Devices list shows. A drop that left a controller with no device
        /// names the controller as the interface does (Virtual Controller
        /// 2), and a connect names the controllers the device drives, or
        /// says no controller uses it (#623), with the battery level when
        /// PadForge knows it.</summary>
        internal string DeviceOverlayText(DeviceOverlayLine line)
        {
            string device = null, controller = null, drives = null;
            int battery = -1;
            if (line.Count > 1)
            {
                // A burst names each device it took (#600 item 42), a
                // connect each with its controllers. A device that has no
                // row any more is left out, and one left alone is said as
                // its own line.
                var names = new List<string>(line.Devices.Count);
                Guid only = Guid.Empty;
                foreach (var each in line.Devices)
                {
                    string name = LocalizedDeviceName(FindUserDevice(each));
                    if (string.IsNullOrEmpty(name)) continue;
                    names.Add(line.Kind == DeviceOverlayKind.Connected
                        ? DeviceOverlayDirector.ConnectedName(name, DrivesText(SlotsOf(each)))
                        : name);
                    only = each;
                }
                if (names.Count == 0) return null;
                if (names.Count == 1)
                    return DeviceOverlayText(new DeviceOverlayLine(line.Kind, 1, only, -1) { Times = line.Times });
                return DeviceOverlayDirector.Text(new DeviceOverlayLine(line.Kind, names.Count, Guid.Empty, -1, line.Devices),
                    null, null, -1, names);
            }
            if (line.Count == 1)
            {
                var ud = FindUserDevice(line.Device);
                device = LocalizedDeviceName(ud);
                if (string.IsNullOrEmpty(device)) return null;
                if (line.Kind == DeviceOverlayKind.Connected)
                {
                    battery = GetEffectiveBattery(ud).Pct;
                    drives = DrivesText(SlotsOf(line.Device));
                }
                if (line.EmptiedSlot >= 0 && line.EmptiedSlot < _mainVm.Pads.Count)
                    controller = _mainVm.Pads[line.EmptiedSlot].SlotLabel;
            }
            return DeviceOverlayDirector.Text(line, device, controller, battery, drives: drives);
        }

        /// <summary>Whether a device overlay is on screen, or who started to
        /// watch this PC. The shift-layer flyout stands in the same place and
        /// gives way to either (<see cref="UpdateShiftLayerFlyout"/>).</summary>
        private bool LayerFlyoutGivesWay => _switchOverlay != null && _switchOverlay.LayerGivesWay;

        /// <summary>An engine start: the rows of the new run say nothing
        /// until they have settled, so a device that was connected all along
        /// raises no overlay, and nothing of an earlier run is kept. Windows'
        /// sleep is listened for from here to the stop.</summary>
        private void StartDeviceOverlays()
        {
            _nextDeviceOverlayWalk = 0;
            _deviceOverlays.Reset();
            _deviceOverlaySeen.Forget();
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
            _deviceOverlaySeen.Forget();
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
                $"DEVOVERLAY {name} dropped {drops} times in a minute. Its overlays rest for five minutes.");
        }
    }
}
