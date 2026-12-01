using System;
using System.Collections.Generic;
using System.Numerics;
using PadForge.Resources.Strings;

namespace PadForge.Services
{
    /// <summary>What a device overlay says (#600).</summary>
    internal enum DeviceOverlayKind
    {
        /// <summary>Nothing.</summary>
        None,
        /// <summary>The device dropped.</summary>
        Disconnected,
        /// <summary>The device connected.</summary>
        Connected,
        /// <summary>The device dropped three times in a minute. Said once,
        /// with the count, and the device says nothing more for five
        /// minutes.</summary>
        KeepsDisconnecting,
        /// <summary>The same three drops with the Device Disconnected Overlay
        /// off: the five minutes begin and no line shows.</summary>
        Silenced,
        /// <summary>A device the overlay on screen names as dropped came back:
        /// the overlay turns to its return in place (#600 item 42).</summary>
        IsBack,
    }

    /// <summary>What the overlay on screen says of one device, for
    /// <see cref="DeviceOverlayDirector.Decide"/>.</summary>
    internal enum DeviceOverlayScreen
    {
        /// <summary>No overlay on screen names it.</summary>
        None,
        /// <summary>The overlay names it alone: a drop, a return or "is
        /// back".</summary>
        Alone,
        /// <summary>The overlay names it among others.</summary>
        InBurst,
        /// <summary>The overlay is its count of drops.</summary>
        Keeps,
        /// <summary>No overlay on screen names it, and its count of drops waits
        /// for the flyout.</summary>
        Queued,
    }

    /// <summary>One device as one walk reads it: a device assigned to a
    /// virtual controller that exists and is on, or, while the Unmapped
    /// Device Overlay is on, a device of its kinds that no such controller
    /// uses, whose <see cref="Slots"/> are 0 (#623).</summary>
    internal readonly struct DeviceOverlayReading
    {
        public DeviceOverlayReading(Guid device, bool online, int slots, bool raisesOverlays,
            long ownEveryAt = DeviceOverlayDirector.Never, long ownRowAt = DeviceOverlayDirector.Never, bool joined = false)
        {
            Device = device;
            Online = online;
            Slots = slots;
            RaisesOverlays = raisesOverlays;
            OwnEveryAt = ownEveryAt;
            OwnRowAt = ownRowAt;
            Joined = joined;
        }

        public Guid Device { get; }

        public bool Online { get; }

        /// <summary>The controllers it is assigned to, a bit for each
        /// slot. None for a device no controller uses.</summary>
        public int Slots { get; }

        /// <summary>Whether the row is a connection. A row that PadForge or
        /// an extra feeds raises no overlay of its own, and still keeps a
        /// controller from reading as empty while it is online.</summary>
        public bool RaisesOverlays { get; }

        /// <summary>The latest stamp of PadForge's own work that can take
        /// any row offline (PadForge.Engine.OwnDrops.EveryAt), or
        /// Never.</summary>
        public long OwnEveryAt { get; }

        /// <summary>The latest stamp of PadForge's own work that took this
        /// row offline (PadForge.Engine.OwnDrops.RowAt), or Never.</summary>
        public long OwnRowAt { get; }

        /// <summary>The device's row joined the device list since the walk
        /// before: a device plugged in for the first time, or one a plugin,
        /// a script, an assistant, the Test Controller or a replay just
        /// added (#623). A row the walk before read never has it.</summary>
        public bool Joined { get; }
    }

    /// <summary>What the walk keeps of one device between two reads. Made by
    /// <see cref="Seed"/>, never by default.</summary>
    internal struct DeviceOverlayState
    {
        /// <summary>The state the user was last told, or the state the
        /// device was first read in: connected or not.</summary>
        public bool Told;

        /// <summary>When the device was first read away in the absence that
        /// runs now, or <see cref="DeviceOverlayDirector.Never"/> while it is
        /// connected.</summary>
        public long AwaySince;

        /// <summary>Whether that absence has been counted as a drop, or
        /// needs no count.</summary>
        public bool DropCounted;

        /// <summary>When the absence that runs now stops being PadForge's
        /// own work: <see cref="DeviceOverlayDirector.UntilBack"/> for a row
        /// PadForge took offline itself, or Never when it is none of
        /// it.</summary>
        public long OwnUntil;

        /// <summary>When an overlay last named the device, or Never.</summary>
        public long LastNote;

        /// <summary>When the last drop was counted, or Never.</summary>
        public long Drop1;

        /// <summary>When the drop before that one was counted, or
        /// Never.</summary>
        public long Drop2;

        /// <summary>The device dropped three times in a minute and its line
        /// is still to be said.</summary>
        public bool KeepsOwed;

        /// <summary>The drops its keeps-disconnecting line counts: three,
        /// and every drop after them while the line waits or shows.</summary>
        public int KeepsCount;

        /// <summary>When the five minutes of silence end, or Never.</summary>
        public long SilentUntil;

        /// <summary>A device read for the first time: what it is now is
        /// what is known of it, so nothing is said. One that is away when
        /// first read was never seen to drop, so that absence counts as no
        /// drop. One the user was told is connected before a sleep or
        /// PadForge's own work forgot it (<paramref name="toldConnected"/>)
        /// and that is not back yet is still connected as far as the user
        /// knows: its absence is that work's until it returns, and neither
        /// is said.</summary>
        public static DeviceOverlayState Seed(bool online, long nowMs, bool toldConnected = false) => new DeviceOverlayState
        {
            Told = online || toldConnected,
            AwaySince = online ? DeviceOverlayDirector.Never : nowMs,
            DropCounted = !online && !toldConnected,
            OwnUntil = !online && toldConnected ? DeviceOverlayDirector.UntilBack : DeviceOverlayDirector.Never,
            LastNote = DeviceOverlayDirector.Never,
            Drop1 = DeviceOverlayDirector.Never,
            Drop2 = DeviceOverlayDirector.Never,
            SilentUntil = DeviceOverlayDirector.Never,
        };
    }

    /// <summary>One line for the flyout.</summary>
    internal readonly struct DeviceOverlayLine
    {
        public DeviceOverlayLine(DeviceOverlayKind kind, int count, Guid device, int emptiedSlot)
            : this(kind, count, device, emptiedSlot, null)
        {
        }

        public DeviceOverlayLine(DeviceOverlayKind kind, int count, Guid device, int emptiedSlot, IReadOnlyList<Guid> devices)
        {
            Kind = kind;
            Count = count;
            Device = device;
            EmptiedSlot = emptiedSlot;
            Devices = devices ?? (device == Guid.Empty ? Array.Empty<Guid>() : new[] { device });
        }

        public DeviceOverlayKind Kind { get; }

        /// <summary>How many devices the line stands for. A line for one
        /// names it.</summary>
        public int Count { get; }

        /// <summary>The device, when the line names one.</summary>
        public Guid Device { get; }

        /// <summary>The controller a drop left with no device connected, or
        /// -1.</summary>
        public int EmptiedSlot { get; }

        /// <summary>Every device the line stands for, in the order they
        /// changed, so a burst names the devices it took (#600 item
        /// 42).</summary>
        public IReadOnlyList<Guid> Devices { get; }

        /// <summary>The drops a keeps-disconnecting line counts.</summary>
        public int Times { get; init; }

        /// <summary>The line changes the overlay on screen in place, which does
        /// not slide in again (#600 item 42).</summary>
        public bool InPlace { get; init; }

        /// <summary>In place, only the count of drops grew: the overlay keeps
        /// the time it has left.</summary>
        public bool Grows { get; init; }
    }

    /// <summary>
    /// Decides when the flyout names a mapped device that disconnects or
    /// connects (#600), and a device no virtual controller uses when it
    /// connects (#623). A device has no event for either, and Step 2 of the
    /// engine clears a row's online flag with no word to anyone, so InputService
    /// reads the rows four times a second on the UI timer and hands the
    /// readings here. This class holds no window and reads no device, so
    /// its rules run in a test with no screen, as
    /// <see cref="LayerFlyoutDirector"/>'s do. The rule for one device is
    /// <see cref="Decide"/>, a pure function in the form of the battery
    /// alerts' (InputService.BatteryEdgeDecision).
    ///
    /// <para>A drop is said at the first walk that reads it, with no wait
    /// (#600 item 42): every walk a row is away is input its controller did
    /// not get. What keeps it quiet:</para>
    /// <list type="bullet">
    /// <item>Nothing is said of a state the user never saw change. The first
    /// read of a device is what is known of it, at an engine start, after a
    /// profile switch and for a device assigned since. A device whose row
    /// joined the device list since a walk that read the rows is the one
    /// exception: it connected, and is decided as a return (#623).</item>
    /// <item>A drop PadForge's own work causes says nothing and counts
    /// toward nothing: an absence that begins within <see cref="OwnWorkMs"/>
    /// of a stamp of that work (PadForge.Engine.OwnDrops), until the row
    /// returns when the stamp names the row, and for as long as that
    /// window lasts when it covers every row.</item>
    /// <item>After an engine start, a sleep or a USB port PadForge cycled
    /// itself, the rows are not believed until an enumeration that began
    /// <see cref="SettleMs"/> later has finished. Then every device is read
    /// as for the first time. A device the user was told is connected
    /// before a sleep or a cycle that is not back by then says nothing when
    /// it returns: it was connected before and is connected after.</item>
    /// <item>A device is named by a new overlay once in <see cref="RateMs"/>.
    /// A change that falls inside that time is said when it ends, if it
    /// still stands then.</item>
    /// <item>The overlay on screen follows the devices it names: one that comes
    /// back turns it to its return, one that drops again turns it back, in
    /// place and with no new overlay.</item>
    /// <item>Every drop counts. The third in a minute is said once, with
    /// the count, and the device says nothing for five minutes.</item>
    /// <item>Devices that change within half a second share one line,
    /// which names them.</item>
    /// <item>A device no controller uses says only that it connected, and
    /// only while the Unmapped Device Overlay is on (#623). Its drops still
    /// count, so one that keeps dropping goes quiet as a mapped one
    /// does.</item>
    /// <item>Whether a device is mapped is read again when its line shows,
    /// so a pad assigned a moment after it connects is named with its
    /// controllers, and a drop is said only of a device a controller still
    /// uses.</item>
    /// <item>Nothing is decided while the flyout shows a profile switch or
    /// the controllers turned on or off, so a change that ends before the
    /// flyout is free is never said. A line that is decided waits its turn
    /// behind an overlay that is up.</item>
    /// </list>
    /// </summary>
    internal sealed class DeviceOverlayDirector
    {
        /// <summary>No time: a moment that has not come.</summary>
        internal const long Never = -1;

        /// <summary>How often InputService reads the rows.</summary>
        internal const int WalkMs = 250;

        /// <summary>The least time between two new overlays that name one
        /// device.</summary>
        internal const int RateMs = 10_000;

        /// <summary>Devices that change within this time share one
        /// line.</summary>
        internal const int BurstMs = 500;

        /// <summary>Three drops within this time are a device that keeps
        /// disconnecting.</summary>
        internal const int FlapWindowMs = 60_000;

        /// <summary>How long such a device says nothing.</summary>
        internal const int SilenceMs = 300_000;

        /// <summary>After a mark, the rows are believed once an enumeration
        /// that began this much later has finished. The engine enumerates
        /// every two seconds, and a device that was there all along can
        /// reach its row an enumeration late: SDL's driver for the Xbox 360
        /// wireless receiver announces a pad when it reads the receiver's
        /// answer, and no enumeration waits for that. A USB device takes a
        /// moment to return after sleep or after its port was cycled.</summary>
        internal const int SettleMs = 5000;

        /// <summary>An absence that begins this long after a stamp of
        /// PadForge's own work is that work's, and stays unsaid for as long
        /// again from the stamp. The settle's five seconds: a row an own
        /// cause took away comes back at Step 1's next enumeration, two
        /// seconds apart, after SDL has opened the device again. One still
        /// away when the window ends is read as a drop then.</summary>
        internal const int OwnWorkMs = SettleMs;

        /// <summary>An absence that is PadForge's own work until the row
        /// returns: the row's own stamp names it.</summary>
        internal const long UntilBack = long.MaxValue;

        /// <summary>A walk that comes this long after the one before it
        /// stood still: the PC slept without a word, or the process was
        /// held. What the rows said before is old.</summary>
        internal const int StallMs = 5000;

        private readonly Dictionary<Guid, DeviceOverlayState> _states = new Dictionary<Guid, DeviceOverlayState>();
        private readonly HashSet<Guid> _read = new HashSet<Guid>();
        private readonly List<Guid> _gone = new List<Guid>();

        // The devices the user was told are connected when the rows were
        // last believed, kept through the marks after it until the first
        // walk that believes the rows again seeds from them.
        private readonly HashSet<Guid> _keptConnected = new HashSet<Guid>();

        // The devices decided on and waiting out their half second, and
        // when the first of each kind was decided.
        private readonly List<Guid> _dropped = new List<Guid>();
        private readonly List<Guid> _returned = new List<Guid>();
        private long _droppedSince = Never;
        private long _returnedSince = Never;

        // The lines that wait for the flyout, the oldest first.
        private readonly List<DeviceOverlayLine> _lines = new List<DeviceOverlayLine>();

        // The overlay on screen: the devices it names, in order, the ones of
        // them it says are away, and whether it is a device's count of
        // drops. Empty while no device overlay shows.
        private readonly List<Guid> _screen = new List<Guid>();
        private readonly HashSet<Guid> _screenAway = new HashSet<Guid>();
        private bool _screenKeeps;
        private int _screenTimes;

        // The moment the rows were last known to be old, and whether an
        // enumeration from after it is still awaited.
        private long _mark = Never;
        private bool _settling;

        private long _lastTick = Never;

        // Whether a walk has read the rows since everything was last
        // forgotten. Until one has, a row that joined the list is part of
        // what is known, as every row is at an engine start.
        private bool _walked;

        /// <summary>Told of a device that went quiet for five minutes, with
        /// or without its line, and how many drops it counted. InputService
        /// writes the diagnostics line there.</summary>
        internal Action<Guid, int> Silenced { get; set; }

        /// <summary>Whether a device has been read since the last time
        /// everything was forgotten. For the tests.</summary>
        internal bool Knows(Guid device) => _states.ContainsKey(device);

        /// <summary>What the walk keeps of a device. For the tests.</summary>
        internal DeviceOverlayState StateOf(Guid device) => _states[device];

        /// <summary>Forgets every device and every line, so the next walk
        /// reads each device as for the first time: a profile switch, which
        /// changes what is mapped, an engine stop and an engine start.</summary>
        internal void Reset()
        {
            _keptConnected.Clear();
            Forget();
        }

        private void Forget()
        {
            _walked = false;
            _states.Clear();
            _dropped.Clear();
            _returned.Clear();
            _droppedSince = Never;
            _returnedSince = Never;
            _lines.Clear();
            ClearScreen();
        }

        private void ClearScreen()
        {
            _screen.Clear();
            _screenAway.Clear();
            _screenKeeps = false;
            _screenTimes = 0;
        }

        /// <summary>The rows are old from <paramref name="atMs"/> on: the
        /// engine started, Windows said it is going to sleep or has woken,
        /// or PadForge cycled a USB port or did other work that drops
        /// devices for a while (PadForge.Engine.OwnDrops.Settle). Everything
        /// is forgotten, and nothing is read until an enumeration that began
        /// <see cref="SettleMs"/> after the latest mark has finished. A
        /// sleep is marked at both ends, so the rows of the moments before
        /// it and of the moments after it are both left unread. The first
        /// mark after the rows were believed keeps the devices the user was
        /// told are connected, and the marks after it carry them, so one of
        /// them still away when the rows are believed again is seeded as
        /// connected (<see cref="DeviceOverlayState.Seed"/>).</summary>
        internal void Mark(long atMs)
        {
            if (!_settling)
            {
                _keptConnected.Clear();
                foreach (var pair in _states)
                    if (pair.Value.Told) _keptConnected.Add(pair.Key);
            }
            if (atMs > _mark) _mark = atMs;
            _settling = true;
            Forget();
        }

        /// <summary>One walk. <paramref name="rowsReadAt"/> is when the
        /// enumeration the rows come from began
        /// (InputManager.DevicesEnumeratedSince), or <see cref="Never"/>
        /// while the engine has listed nothing. <paramref name="waiting"/>
        /// holds every decision while the flyout shows something else.
        /// <paramref name="free"/> says the flyout can take a line now.
        /// <paramref name="shown"/> says a device overlay is on screen, the last
        /// one answered. <paramref name="drops"/> and
        /// <paramref name="returns"/> are the Device Disconnected and Device
        /// Connected Overlays' switches, <paramref name="unmapped"/> the
        /// Unmapped Device Overlay's (#623). The answer is a line, one that
        /// changes the overlay on screen in place, or one whose kind is
        /// None.</summary>
        internal DeviceOverlayLine Tick(long nowMs, long rowsReadAt, IReadOnlyList<DeviceOverlayReading> readings,
            bool drops, bool returns, bool waiting, bool free, bool shown = false, bool unmapped = false)
        {
            bool stood = _lastTick != Never && nowMs - _lastTick > StallMs;
            _lastTick = nowMs;
            if (stood) Mark(nowMs);
            if (!shown) ClearScreen();
            if (rowsReadAt == Never) return default;
            if (_settling)
            {
                if (rowsReadAt < _mark + SettleMs) return default;
                _settling = false;
            }

            // Every overlay off: nothing is kept, so an overlay turned on
            // later starts from what is true then.
            if (!drops && !returns && !unmapped)
            {
                Reset();
                return default;
            }

            bool changed = false, grows = true;
            bool believed = _walked;
            _walked = true;
            _read.Clear();
            for (int i = 0; i < readings.Count; i++)
            {
                var reading = readings[i];
                if (!reading.RaisesOverlays) continue;
                _read.Add(reading.Device);
                if (!_states.TryGetValue(reading.Device, out var state))
                {
                    // A row that joined the list since a walk that read the
                    // rows is a device that connected: one plugged in for the
                    // first time, or one a plugin, a script or the Test
                    // Controller added. It is read as away until now, so it is
                    // decided as a return (#623). Any other first read is
                    // what is known of the device and says nothing.
                    if (!believed || !reading.Joined || !reading.Online)
                    {
                        _states[reading.Device] = DeviceOverlayState.Seed(reading.Online, nowMs, _keptConnected.Contains(reading.Device));
                        continue;
                    }
                    state = DeviceOverlayState.Seed(false, nowMs);
                }
                // A device no controller uses says only that it connected
                // (#623).
                bool assigned = reading.Slots != 0;
                var (next, note, inPlace) = Decide(state, reading.Online, nowMs, assigned && drops, assigned ? returns : unmapped,
                    waiting, reading.OwnEveryAt, ScreenOf(reading.Device), reading.OwnRowAt);
                _states[reading.Device] = next;
                if (inPlace)
                {
                    changed = true;
                    switch (note)
                    {
                        case DeviceOverlayKind.KeepsDisconnecting:
                            if (!_screenKeeps) grows = false;
                            if (!_screenKeeps) Silenced?.Invoke(reading.Device, next.KeepsCount);
                            _screen.Clear();
                            _screen.Add(reading.Device);
                            _screenAway.Clear();
                            _screenKeeps = true;
                            _screenTimes = next.KeepsCount;
                            break;
                        case DeviceOverlayKind.Disconnected:
                            grows = false;
                            _screenAway.Add(reading.Device);
                            break;
                        case DeviceOverlayKind.IsBack:
                            grows = false;
                            _screenAway.Remove(reading.Device);
                            break;
                    }
                    continue;
                }
                switch (note)
                {
                    case DeviceOverlayKind.Disconnected:
                        if (_droppedSince == Never) _droppedSince = nowMs;
                        _dropped.Add(reading.Device);
                        break;
                    case DeviceOverlayKind.Connected:
                        if (_returnedSince == Never) _returnedSince = nowMs;
                        _returned.Add(reading.Device);
                        break;
                    case DeviceOverlayKind.KeepsDisconnecting:
                        _lines.Add(new DeviceOverlayLine(DeviceOverlayKind.KeepsDisconnecting, 1, reading.Device, -1) { Times = next.KeepsCount });
                        Silenced?.Invoke(reading.Device, next.KeepsCount);
                        break;
                    case DeviceOverlayKind.Silenced:
                        Silenced?.Invoke(reading.Device, next.KeepsCount);
                        break;
                }
            }

            // The walk that believed the rows again has seeded from what was
            // kept across the marks.
            _keptConnected.Clear();

            // A device that is no longer read is forgotten with what was
            // about to be said of it: its controller was deleted or turned
            // off, it was taken off it, or it is a device no controller uses
            // whose kind the Unmapped Device Overlay no longer names.
            _gone.Clear();
            foreach (var device in _states.Keys)
                if (!_read.Contains(device)) _gone.Add(device);
            foreach (var device in _gone)
            {
                _states.Remove(device);
                _dropped.Remove(device);
                _returned.Remove(device);
            }

            if (_droppedSince != Never && nowMs - _droppedSince >= BurstMs)
            {
                Line(DeviceOverlayKind.Disconnected, _dropped, readings);
                _droppedSince = Never;
            }
            if (_returnedSince != Never && nowMs - _returnedSince >= BurstMs)
            {
                Line(DeviceOverlayKind.Connected, _returned, readings);
                _returnedSince = Never;
            }

            // The overlay on screen changed: it is said again in place, ahead of
            // any line that waits.
            if (changed) return OnScreen(readings, grows);

            while (free && _lines.Count > 0)
            {
                var line = _lines[0];
                _lines.RemoveAt(0);
                // Each device a line names is said only while its overlay is
                // on, and its mapping is read now (#623): a connect names a
                // device assigned since with its controllers, and one taken
                // off them as a device no controller uses, and a drop is said
                // only of a device a controller still uses. A burst keeps the
                // devices that pass, and one left of it is said as its own
                // line.
                var kept = new List<Guid>(line.Devices.Count);
                foreach (var device in line.Devices)
                    if (_states.ContainsKey(device) && Says(line.Kind, readings, device, drops, returns, unmapped)) kept.Add(device);
                if (kept.Count == 0) continue;
                if (line.Count > 1)
                {
                    if (kept.Count == 1)
                        return Shows(new DeviceOverlayLine(line.Kind, 1, kept[0],
                            line.Kind == DeviceOverlayKind.Disconnected ? EmptiedSlot(readings, kept[0]) : -1));
                    if (kept.Count < line.Count) return Shows(new DeviceOverlayLine(line.Kind, kept.Count, Guid.Empty, -1, kept));
                }
                // A count reads the drops counted while it waited, and a drop
                // names the controller it leaves empty now.
                if (line.Kind == DeviceOverlayKind.KeepsDisconnecting)
                    line = new DeviceOverlayLine(line.Kind, 1, line.Device, -1) { Times = _states[line.Device].KeepsCount };
                else if (line.Kind == DeviceOverlayKind.Disconnected && line.Count == 1)
                    line = new DeviceOverlayLine(line.Kind, 1, line.Device, EmptiedSlot(readings, line.Device));
                return Shows(line);
            }
            return default;
        }

        /// <summary>Whether a line of this kind still names the device: a
        /// connect while the overlay of the device's mapping now is on, and
        /// a drop or a count while the Device Disconnected Overlay is on and
        /// a controller still uses the device.</summary>
        private static bool Says(DeviceOverlayKind kind, IReadOnlyList<DeviceOverlayReading> readings, Guid device,
            bool drops, bool returns, bool unmapped)
        {
            for (int i = 0; i < readings.Count; i++)
            {
                if (readings[i].Device != device) continue;
                bool assigned = readings[i].Slots != 0;
                return kind == DeviceOverlayKind.Connected ? (assigned ? returns : unmapped) : assigned && drops;
            }
            return false;
        }

        /// <summary>Whether another walk with the same readings, the same
        /// switches and the same flyout changes nothing and says nothing: no
        /// settle, burst or line waits, and every device's state already
        /// stands where Decide leaves it. A device that is online has been
        /// told so, and one that is away has had its drop counted and told,
        /// or waits for PadForge's own work to bring it back. A device that
        /// changes, a switch, or the flyout is news the walk takes when it
        /// comes.</summary>
        internal bool QuietAfter(IReadOnlyList<DeviceOverlayReading> readings, long nowMs, bool drops, bool returns, bool unmapped = false)
        {
            if (!drops && !returns && !unmapped) return true;
            if (_settling || _droppedSince != Never || _returnedSince != Never || _lines.Count > 0) return false;
            for (int i = 0; i < readings.Count; i++)
            {
                var reading = readings[i];
                if (!reading.RaisesOverlays) continue;
                if (!_states.TryGetValue(reading.Device, out var s)) return false;
                if (s.KeepsOwed) return false;
                if (reading.Online)
                {
                    if (!s.Told || s.AwaySince != Never) return false;
                    continue;
                }
                if (s.OwnUntil == UntilBack) continue;
                if (s.OwnUntil != Never && nowMs < s.OwnUntil) return false;
                if (!s.DropCounted || s.Told || s.AwaySince == Never) return false;
            }
            return true;
        }

        /// <summary>What the overlay on screen says of a device, or that its
        /// count of drops waits behind it.</summary>
        private DeviceOverlayScreen ScreenOf(Guid device)
        {
            if (_screen.Count == 0 || !_screen.Contains(device))
            {
                foreach (var line in _lines)
                    if (line.Kind == DeviceOverlayKind.KeepsDisconnecting && line.Device == device) return DeviceOverlayScreen.Queued;
                return DeviceOverlayScreen.None;
            }
            if (_screenKeeps) return DeviceOverlayScreen.Keeps;
            return _screen.Count == 1 ? DeviceOverlayScreen.Alone : DeviceOverlayScreen.InBurst;
        }

        /// <summary>A line handed to the flyout as a new overlay: it is the
        /// overlay on screen from now.</summary>
        private DeviceOverlayLine Shows(DeviceOverlayLine line)
        {
            ClearScreen();
            _screen.AddRange(line.Devices);
            switch (line.Kind)
            {
                case DeviceOverlayKind.Disconnected:
                    foreach (var device in line.Devices) _screenAway.Add(device);
                    break;
                case DeviceOverlayKind.KeepsDisconnecting:
                    _screenKeeps = true;
                    _screenTimes = line.Times;
                    break;
            }
            return line;
        }

        /// <summary>The overlay on screen as it reads now: the count of drops,
        /// the devices it names that are still away, or all of them back.</summary>
        private DeviceOverlayLine OnScreen(IReadOnlyList<DeviceOverlayReading> readings, bool grows)
        {
            if (_screenKeeps)
                return new DeviceOverlayLine(DeviceOverlayKind.KeepsDisconnecting, 1, _screen[0], -1) { Times = _screenTimes, InPlace = true, Grows = grows };
            if (_screenAway.Count == 0)
                return _screen.Count == 1
                    ? new DeviceOverlayLine(DeviceOverlayKind.IsBack, 1, _screen[0], -1) { InPlace = true }
                    : new DeviceOverlayLine(DeviceOverlayKind.IsBack, _screen.Count, Guid.Empty, -1, _screen.ToArray()) { InPlace = true };
            var away = new List<Guid>(_screenAway.Count);
            foreach (var device in _screen)
                if (_screenAway.Contains(device)) away.Add(device);
            return away.Count == 1
                ? new DeviceOverlayLine(DeviceOverlayKind.Disconnected, 1, away[0], EmptiedSlot(readings, away[0])) { InPlace = true }
                : new DeviceOverlayLine(DeviceOverlayKind.Disconnected, away.Count, Guid.Empty, -1, away) { InPlace = true };
        }

        /// <summary>Makes one line of the devices that changed together and
        /// puts it behind the lines that wait. A line of the same kind that
        /// still waits there takes them in, so the flyout never falls
        /// behind what happened.</summary>
        private void Line(DeviceOverlayKind kind, List<Guid> devices, IReadOnlyList<DeviceOverlayReading> readings)
        {
            if (devices.Count == 0) return;
            var line = devices.Count == 1
                ? new DeviceOverlayLine(kind, 1, devices[0], kind == DeviceOverlayKind.Disconnected ? EmptiedSlot(readings, devices[0]) : -1)
                : new DeviceOverlayLine(kind, devices.Count, Guid.Empty, -1, devices.ToArray());
            devices.Clear();
            int last = _lines.Count - 1;
            if (last >= 0 && _lines[last].Kind == kind)
            {
                var together = new List<Guid>(_lines[last].Devices);
                together.AddRange(line.Devices);
                _lines[last] = new DeviceOverlayLine(kind, _lines[last].Count + line.Count, Guid.Empty, -1, together);
            }
            else
                _lines.Add(line);
        }

        /// <summary>
        /// The rule for one device, pure so the tests pin it with no device:
        /// what the walk keeps of it, what it reads now, the clock, the
        /// stamp of PadForge's own work that covers it and what the overlay on
        /// screen says of it give what it keeps next, what, if anything, is
        /// said, and whether that changes the overlay on screen in place.
        ///
        /// <para>A drop and a return stand at once. An absence that begins
        /// within <see cref="OwnWorkMs"/> of a stamp of PadForge's own work is
        /// that work's, and nothing is said or counted of it: until the row
        /// returns for <paramref name="ownRowAt"/>, a stamp that names the
        /// row, which the row's return ends (OwnDrops.Back), and while the
        /// window lasts for <paramref name="ownEveryAt"/>,
        /// one that covers every row, after which a row still away is a drop.
        /// A later stamp of that kind read while the window lasts moves its
        /// end to five seconds after that stamp, so an absence that began
        /// inside a bring-up stays covered while the bring-up runs. A stamp
        /// read after the walk's clock is as recent as can be.</para>
        ///
        /// <para>Every other drop counts. The third within
        /// <see cref="FlapWindowMs"/> is the device that keeps disconnecting,
        /// with a count of three, and each drop while its line waits or
        /// shows adds one. After that line the device says nothing for
        /// <see cref="SilenceMs"/>, during which what the user was told
        /// follows what is true.</para>
        ///
        /// <para>While the Device Disconnected Overlay is on and the overlay on
        /// screen names the device, a change of the device changes that overlay
        /// in place, with no ten seconds to wait: a return turns it to "is
        /// back", a drop back to the drop, and the third drop to the count.
        /// Otherwise what stands is said when it differs from what the user
        /// was last told and the device has not been named for
        /// <see cref="RateMs"/>. Inside that time nothing is said, and the
        /// difference is said when the time ends if it still stands, so the
        /// last thing said of a device is never left wrong. An overlay that is
        /// off is taken as said.</para>
        ///
        /// <para><paramref name="waiting"/> keeps the start of an absence
        /// and decides nothing: the flyout shows a profile switch. A drop
        /// that outlasts the wait is said after it, and one that ends inside
        /// it never is.</para>
        /// </summary>
        internal static (DeviceOverlayState Next, DeviceOverlayKind Note, bool InPlace) Decide(
            DeviceOverlayState state, bool online, long nowMs, bool drops, bool returns, bool waiting,
            long ownEveryAt = Never, DeviceOverlayScreen screen = DeviceOverlayScreen.None, long ownRowAt = Never)
        {
            var s = state;
            if (online)
            {
                s.AwaySince = Never;
                s.DropCounted = false;
                s.OwnUntil = Never;
            }
            else if (s.AwaySince == Never)
            {
                s.AwaySince = nowMs;
                s.DropCounted = false;
                s.OwnUntil = Recent(ownRowAt, nowMs) ? UntilBack
                    : Recent(ownEveryAt, nowMs) ? ownEveryAt + OwnWorkMs
                    : Never;
            }
            else if (s.OwnUntil != Never && s.OwnUntil != UntilBack && nowMs < s.OwnUntil
                     && ownEveryAt != Never && ownEveryAt + OwnWorkMs > s.OwnUntil)
            {
                // Work that covers every row and still runs, a virtual
                // controller's bring-up, stamps every walk: the absence stays
                // its own until five seconds after the last stamp.
                s.OwnUntil = ownEveryAt + OwnWorkMs;
            }
            if (waiting) return (s, DeviceOverlayKind.None, false);

            // PadForge's own work: nothing is said or counted while it runs.
            if (!online && s.OwnUntil != Never && nowMs < s.OwnUntil) return (s, DeviceOverlayKind.None, false);

            bool silent = s.SilentUntil != Never && nowMs < s.SilentUntil;
            bool dropped = !online && !s.DropCounted;
            if (dropped)
            {
                s.DropCounted = true;
                // The count on screen grows with the drop, and so does a
                // count that waits for the flyout, which reads it when it
                // shows.
                if (screen == DeviceOverlayScreen.Keeps)
                {
                    s.KeepsCount++;
                    s.LastNote = nowMs;
                    return (s, DeviceOverlayKind.KeepsDisconnecting, true);
                }
                if (screen == DeviceOverlayScreen.Queued) s.KeepsCount++;
                if (!silent)
                {
                    if (s.KeepsOwed)
                    {
                        s.KeepsCount++;
                    }
                    else if (s.Drop2 != Never && nowMs - s.Drop2 <= FlapWindowMs)
                    {
                        s.KeepsOwed = true;
                        s.KeepsCount = 3;
                        s.Drop1 = Never;
                        s.Drop2 = Never;
                    }
                    else
                    {
                        s.Drop2 = s.Drop1;
                        s.Drop1 = nowMs;
                    }
                }
            }

            // The overlay on screen names the device: it follows the device in
            // place. A burst cannot become one device's count, so a third
            // drop there waits for its own line.
            if (drops && (screen == DeviceOverlayScreen.Alone || screen == DeviceOverlayScreen.InBurst))
            {
                if (s.KeepsOwed && screen == DeviceOverlayScreen.Alone)
                {
                    s.KeepsOwed = false;
                    s.SilentUntil = nowMs + SilenceMs;
                    s.Told = online;
                    s.LastNote = nowMs;
                    return (s, DeviceOverlayKind.KeepsDisconnecting, true);
                }
                if (dropped)
                {
                    s.Told = false;
                    s.LastNote = nowMs;
                    return (s, DeviceOverlayKind.Disconnected, true);
                }
                if (online && !s.Told)
                {
                    s.Told = true;
                    s.LastNote = nowMs;
                    return (s, DeviceOverlayKind.IsBack, true);
                }
            }

            if (silent)
            {
                s.Told = online;
                return (s, DeviceOverlayKind.None, false);
            }

            bool named = s.LastNote != Never && nowMs - s.LastNote < RateMs;
            if (s.KeepsOwed)
            {
                if (drops && named) return (s, DeviceOverlayKind.None, false);
                s.KeepsOwed = false;
                s.SilentUntil = nowMs + SilenceMs;
                s.Told = online;
                if (!drops) return (s, DeviceOverlayKind.Silenced, false);
                s.LastNote = nowMs;
                return (s, DeviceOverlayKind.KeepsDisconnecting, false);
            }

            if (s.Told == online) return (s, DeviceOverlayKind.None, false);
            if (!(online ? returns : drops))
            {
                s.Told = online;
                return (s, DeviceOverlayKind.None, false);
            }
            if (named) return (s, DeviceOverlayKind.None, false);
            s.Told = online;
            s.LastNote = nowMs;
            return (s, online ? DeviceOverlayKind.Connected : DeviceOverlayKind.Disconnected, false);
        }

        /// <summary>Whether a stamp is recent enough to own an absence that
        /// begins now.</summary>
        private static bool Recent(long stampMs, long nowMs) => stampMs != Never && nowMs - stampMs <= OwnWorkMs;

        /// <summary>The lowest controller a device's drop left with no
        /// device connected, or -1. Every row assigned to the controller
        /// counts, a row that raises no overlay of its own included: a
        /// controller a merged keyboard row still drives has a device
        /// left.</summary>
        internal static int EmptiedSlot(IReadOnlyList<DeviceOverlayReading> readings, Guid device)
        {
            int own = 0, driven = 0;
            for (int i = 0; i < readings.Count; i++)
            {
                var reading = readings[i];
                if (reading.Device == device)
                {
                    // Back already: its controllers have it again.
                    if (reading.Online) return -1;
                    own |= reading.Slots;
                }
                else if (reading.Online)
                {
                    driven |= reading.Slots;
                }
            }
            int emptied = own & ~driven;
            return emptied == 0 ? -1 : BitOperations.TrailingZeroCount(emptied);
        }

        /// <summary>The words of a line. A line for one device names it, by
        /// the name the Devices list shows. <paramref name="controllerName"/>
        /// is the controller the drop emptied, or null.
        /// <paramref name="batteryPercent"/> is the returned device's level,
        /// or negative when PadForge does not know it.
        /// <paramref name="drives"/> is the virtual controllers a device that
        /// connected drives, in the interface's names and the language's own
        /// list separator, or null for a device no controller uses (#623). A
        /// line for several names each of <paramref name="deviceNames"/>, in
        /// the order they changed (#600 item 42), joined by that separator,
        /// and a connect has each one's controllers in them
        /// (<see cref="ConnectedName"/>). A device that keeps disconnecting is
        /// said with its count of drops, and an overlay turned to a return
        /// says the device is back.</summary>
        internal static string Text(DeviceOverlayLine note, string deviceName, string controllerName, int batteryPercent,
            IReadOnlyList<string> deviceNames = null, string drives = null)
        {
            var s = Strings.Instance;
            string names = deviceNames == null ? string.Empty : string.Join(s.Search_WhereSeparator, deviceNames);
            switch (note.Kind)
            {
                case DeviceOverlayKind.Disconnected:
                    if (note.Count > 1) return string.Format(s.Main_DevicesDisconnectedNamed_Format, note.Count, names);
                    return string.IsNullOrEmpty(controllerName)
                        ? string.Format(s.Main_DeviceDisconnected_Format, deviceName)
                        : string.Format(s.Main_DeviceDisconnectedLast_Format, deviceName, controllerName);
                case DeviceOverlayKind.Connected:
                    if (note.Count > 1) return string.Format(s.Main_DevicesConnectedNamed_Format, note.Count, names);
                    if (string.IsNullOrEmpty(drives))
                        return batteryPercent >= 0
                            ? string.Format(s.Main_DeviceConnectedBatteryUnused_Format, deviceName, batteryPercent)
                            : string.Format(s.Main_DeviceConnectedUnused_Format, deviceName);
                    return batteryPercent >= 0
                        ? string.Format(s.Main_DeviceConnectedBatteryDrives_Format, deviceName, batteryPercent, drives)
                        : string.Format(s.Main_DeviceConnectedDrives_Format, deviceName, drives);
                case DeviceOverlayKind.KeepsDisconnecting:
                    return string.Format(s.Main_DeviceKeepsDisconnecting_Format, deviceName, note.Times);
                case DeviceOverlayKind.IsBack:
                    return note.Count > 1
                        ? string.Format(s.Main_DevicesAreBack_Format, note.Count, names)
                        : string.Format(s.Main_DeviceIsBack_Format, deviceName);
                default:
                    return string.Empty;
            }
        }

        /// <summary>One device in a line for several that connected (#623):
        /// its name and the controllers it drives, or its name and that no
        /// controller uses it.</summary>
        internal static string ConnectedName(string deviceName, string drives)
            => string.IsNullOrEmpty(drives)
                ? string.Format(Strings.Instance.Main_DeviceUnusedNamed_Format, deviceName)
                : string.Format(Strings.Instance.Main_DeviceDrivesNamed_Format, deviceName, drives);
    }
}
