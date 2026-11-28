using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Reads that pause while nothing reads the device
        // ─────────────────────────────────────────────
        //
        // A keyboard, a consumer control, a precision touchpad, a
        // microphone, a mouse or a touchpad read as a mouse that no slot,
        // row, activator, macro, menu, setting or haptic mirror engage button
        // names, and that no reader outside the mappings asks for, is not
        // read: its read and its Step 2 work cost a pass and reach nothing.
        // The decision is made again whenever the configuration, the device
        // list or a reader's report changes (ReadGateKey), never from input,
        // and every device is read while it is being made. A paused device
        // publishes no state (InputState, ReadInputState and OldInputState
        // null, as before its first read), so a reader nobody modeled sees
        // a device with nothing held. Its first read after the pause is the
        // first read of a device that just came online: a mouse's counts
        // gathered meanwhile are dropped (DiscardPendingMotion), and the
        // other kinds' reads copy state kept elsewhere, which a pause leaves
        // as it is. While no precision touchpad is read, the touchpad reader
        // stops listening in the background.

        private const int WindowReader = 1, RemoteLinkReader = 2, ProgramReader = 4;

        /// <summary>The PADFORGE_READ_GATE bench switch: every device read on
        /// every pass (0), the pause as this file says (unset or any other
        /// value), or the pause with the window, Remote Link and the
        /// automation host taken as reported: the window hidden, nothing
        /// shared, no session live (bench). Bench is for a run with PadForge
        /// in the tray before those readers report themselves.</summary>
        internal enum ReadGateMode { On, Off, Bench }

        internal static ReadGateMode ParseReadGate(string value)
        {
            if (value == "0") return ReadGateMode.Off;
            if (string.Equals(value, "bench", StringComparison.OrdinalIgnoreCase)) return ReadGateMode.Bench;
            return ReadGateMode.On;
        }

        private static readonly ReadGateMode s_readGate = ParseReadGate(Environment.GetEnvironmentVariable("PADFORGE_READ_GATE"));
        private static readonly bool s_readGateOff = s_readGate == ReadGateMode.Off;

        // The readers outside the engine that have not reported yet. Until
        // each has, every device is read.
        private int _readersUnreported = s_readGate == ReadGateMode.Bench ? 0 : WindowReader | RemoteLinkReader | ProgramReader;
        private volatile bool _windowShown = s_readGate != ReadGateMode.Bench;
        private volatile Guid[] _remoteLinkShared = Array.Empty<Guid>();
        private int _programReaders;
        private int _readGateStamp;

        /// <summary>The window reports whether it is shown, visible and not
        /// minimized. Its pages read every device, so while it is shown every
        /// device is read. Until the first report it counts as shown. Any
        /// thread.</summary>
        public void ReportWindowShown(bool shown)
        {
            _windowShown = shown;
            Interlocked.And(ref _readersUnreported, ~WindowReader);
            Interlocked.Increment(ref _readGateStamp);
        }

        /// <summary>Remote Link reports the devices it shares with other PCs,
        /// whose states it streams. Until the first report every device is
        /// read. Any thread.</summary>
        public void ReportRemoteLinkShared(IReadOnlyCollection<Guid> devices)
        {
            var copy = new Guid[devices?.Count ?? 0];
            if (devices != null)
            {
                int at = 0;
                foreach (var guid in devices) copy[at++] = guid;
            }
            _remoteLinkShared = copy;
            Interlocked.And(ref _readersUnreported, ~RemoteLinkReader);
            Interlocked.Increment(ref _readGateStamp);
        }

        /// <summary>The automation host reports how many program and plugin
        /// sessions are live. A session can ask for any device's state at any
        /// time, so while one is live every device is read. Until the first
        /// report every device is read. Any thread.</summary>
        public void ReportProgramReaders(int live)
        {
            Volatile.Write(ref _programReaders, live);
            Interlocked.And(ref _readersUnreported, ~ProgramReader);
            Interlocked.Increment(ref _readGateStamp);
        }

        /// <summary>The kinds whose reads may pause, by the device's family:
        /// 0 for none. A keyboard, a consumer control, a precision touchpad,
        /// a microphone, a mouse, a touchpad read as a mouse. Test seam:
        /// <see cref="ReadPauseFamilyForTest"/> decides instead when set.</summary>
        internal static int ReadPauseFamily(UserDevice ud)
        {
            var seam = ReadPauseFamilyForTest;
            return seam != null ? seam(ud) : ReadPauseFamilyOf(ud);
        }

        /// <summary><see cref="ReadPauseFamily"/> without the seam.</summary>
        internal static int ReadPauseFamilyOf(UserDevice ud) => ud.Device switch
        {
            SdlKeyboardWrapper => 1,
            ConsumerControlWrapper => 2,
            null when ud.IsTouchpad => 3,
            MicrophoneInputDevice => 4,
            SdlMouseWrapper => 5,
            PadForge.Common.Input.Touchpads.TouchpadMouseDevice => 6,
            _ => 0,
        };

        /// <summary>The precision touchpad family, whose reader's background
        /// listening follows the pause.</summary>
        private const int TouchpadFamily = 3;

        /// <summary>The devices that share a read, which pause and resume
        /// together: the mice on one Raw Input handle drain one count between
        /// them (Step 1 moves the touchpad's mice to handle 0 when the
        /// precision touchpad reader takes the touchpad), so pausing one would
        /// hand its counts to another. Null for a device that shares nothing.
        /// Test seam: <see cref="ReadGroupForTest"/>.</summary>
        internal static object ReadGroup(UserDevice ud)
        {
            var seam = ReadGroupForTest;
            if (seam != null) return seam(ud);
            return ud.Device is SdlMouseWrapper m ? (object)m.RawInputHandle : null;
        }

        /// <summary>Test seam for <see cref="ReadGroup"/>.</summary>
        internal static Func<UserDevice, object> ReadGroupForTest;

        /// <summary>Test seam for <see cref="ReadPauseFamily"/>.</summary>
        internal static Func<UserDevice, int> ReadPauseFamilyForTest;

        /// <summary>Test seam: whether the device stands for every device of
        /// its family, as the merged keyboard does. Null: the merged rows.</summary>
        internal static Func<UserDevice, bool> MergedRowForTest;

        private static bool IsMergedRow(UserDevice ud)
        {
            var seam = MergedRowForTest;
            if (seam != null) return seam(ud);
            return ud.Device switch
            {
                SdlKeyboardWrapper k => k.RawInputHandle == RawInputListener.AggregateKeyboardHandle,
                ConsumerControlWrapper c => c.RawInputHandle == RawInputListener.AggregateConsumerHandle,
                SdlMouseWrapper m => m.RawInputHandle == RawInputListener.AggregateMouseHandle,
                null => ud.InstanceGuid == PtpMergedGuid,
                _ => false,
            };
        }

        /// <summary>Test seam: the scan runs on the poll thread, in the pass
        /// that needs it, instead of on the thread pool.</summary>
        internal bool ReadGateScanInline;

        // Poll thread only from here down, except the plan the scan writes.
        private HashSet<UserDevice> _readsPaused = new(ReferenceEqualityComparer.Instance);
        private bool _readGateOn;
        private ReadGateKey _gateKey = new(), _gateKeyNext = new();
        private int _gateEpoch;
        private volatile ReadGatePlan _gatePlan;
        private Task _gateScan;
        // The key a scan threw on, or -1.
        private int _gateScanFailedEpoch = -1;
        private int _readGateOnline;

        /// <summary>What the pause was decided from: every reference and
        /// number of the configuration and the readers a change of which can
        /// change who reads a device. Compared whole each pass, allocation
        /// free.</summary>
        private sealed class ReadGateKey
        {
            private readonly List<object> _refs = new(64);
            private readonly List<long> _numbers = new(64);
            private readonly List<string> _texts = new(8);

            public void Clear() { _refs.Clear(); _numbers.Clear(); _texts.Clear(); }
            public void Add(object item) => _refs.Add(item);
            public void Add(long number) => _numbers.Add(number);
            /// <summary>A text compared by its characters.</summary>
            public void AddText(string text) => _texts.Add(text);

            public bool SameAs(ReadGateKey other)
            {
                if (_refs.Count != other._refs.Count || _numbers.Count != other._numbers.Count
                    || _texts.Count != other._texts.Count) return false;
                for (int i = 0; i < _refs.Count; i++)
                    if (!ReferenceEquals(_refs[i], other._refs[i])) return false;
                for (int i = 0; i < _numbers.Count; i++)
                    if (_numbers[i] != other._numbers[i]) return false;
                for (int i = 0; i < _texts.Count; i++)
                    if (!string.Equals(_texts[i], other._texts[i], StringComparison.Ordinal)) return false;
                return true;
            }
        }

        /// <summary>A scan's answer for one key: the devices whose reads
        /// pause.</summary>
        private sealed class ReadGatePlan
        {
            public int Epoch;
            public HashSet<UserDevice> Paused;
            /// <summary>No precision touchpad is read: the reader may stop
            /// listening in the background.</summary>
            public bool TouchpadsQuiet;
        }

        /// <summary>A device the scan decides on, as the poll thread saw it.</summary>
        private readonly record struct GateDevice(UserDevice Device, Guid Guid, int Family, bool Merged, bool Pausable, object Group);

        /// <summary>Whether every device is read on this pass regardless of
        /// the configuration: a reader has not reported, the window is shown,
        /// a program session is live, a problem recording runs, a program
        /// follows or holds devices, the On-Screen Keyboard holds one, a
        /// global macro exists (its triggers match devices by kind), or the
        /// bench switch is off.</summary>
        private bool EveryDeviceRead()
            => s_readGateOff
               || Volatile.Read(ref _readersUnreported) != 0
               || _windowShown
               || Volatile.Read(ref _programReaders) > 0
               || Recording.RecordingCapture.Active != null
               || AutomationPass != null
               || ControlHolds.Current is { Count: > 0 }
               || _oskMasks.Count > 0
               || SettingsManager.GlobalMacros is { Length: > 0 };

        /// <summary>Step 2, before the devices are gathered: keeps the pause
        /// in step with the configuration. Every device is read while the
        /// answer is being worked out, and the answer is taken only while the
        /// key it was worked out for still holds.</summary>
        private void UpdateReadGate(DeviceList devices)
        {
            if (EveryDeviceRead())
            {
                ResumeAllReads();
                // A later pause starts from a fresh scan.
                _gateKey.Clear();
                return;
            }

            FillGateKey(_gateKeyNext, devices);
            KeepLate();
            if (!_gateKeyNext.SameAs(_gateKey))
            {
                (_gateKey, _gateKeyNext) = (_gateKeyNext, _gateKey);
                _gateEpoch++;
                ResumeAllReads();
            }

            // The answer is taken from the pass after the one that asked for
            // it, unless the scan ran inline.
            var plan = _gatePlan;
            if (plan != null && plan.Epoch != _gateEpoch)
            {
                // A scan the key has since overtaken.
                _gatePlan = plan = null;
            }
            if (!_readGateOn && plan == null && Volatile.Read(ref _gateScanFailedEpoch) != _gateEpoch
                && _gateScan is not { IsCompleted: false })
            {
                StartGateScan(devices);
                if (ReadGateScanInline) plan = _gatePlan;
            }

            if (!_readGateOn && plan != null && plan.Epoch == _gateEpoch)
            {
                _gatePlan = null;
                _readsPaused = plan.Paused;
                _readGateOn = true;
                ListenForTouchpads(!plan.TouchpadsQuiet);
                // A paused device publishes no state from now on.
                foreach (var ud in _readsPaused)
                {
                    ud.OldInputState = null;
                    ud.ReadInputState = null;
                    ud.InputState = null;
                }
            }
        }

        /// <summary>Every device is read again from this pass on. A device
        /// that was paused starts as a device that just came online: no state
        /// until its first read.</summary>
        private void ResumeAllReads()
        {
            if (!_readGateOn) return;
            _readGateOn = false;
            // A paused mouse was drained on each pass (DrainPausedMouse), so
            // its first read hands out only what came since the last pass.
            _readsPaused = new HashSet<UserDevice>(ReferenceEqualityComparer.Instance);
            ListenForTouchpads(true);
        }

        // The paused mice of this pass, gathered under the device list's lock.
        private readonly List<UserDevice> _pausedMice = new();

        /// <summary>Drops a paused mouse's counts of this pass. False when the
        /// device must be read instead: a touchpad mouse whose capture stopped.</summary>
        private static bool DrainPausedMouse(UserDevice ud)
        {
            switch (ud.Device)
            {
                case SdlMouseWrapper mouse:
                    mouse.DiscardPendingMotion();
                    return true;
                case PadForge.Common.Input.Touchpads.TouchpadMouseDevice pad:
                    return pad.DiscardPendingMotion();
                default:
                    return false;
            }
        }

        // ── A change seen after Step 2 ──

        // What the late check compares, taken when Step 2 took its key, and
        // the check's own reading. The two pairs swap, so a pass allocates
        // nothing.
        private List<object> _lateRefs = new(64), _lateRefsNow = new(64);
        private List<int> _lateNumbers = new(64), _lateNumbersNow = new(64);
        // Whether the reading taken with the key was whole.
        private bool _lateTaken;

        /// <summary>Takes what the late check compares: every slot's mapping
        /// set, every macro and every setting with its slot and pad setting.
        /// Read without the settings lock: a list changed under it reads as a
        /// change.</summary>
        private bool FillLate(List<object> refs, List<int> numbers)
        {
            refs.Clear();
            numbers.Clear();
            try
            {
                var sets = SettingsManager.SlotMappingSets;
                refs.Add(sets);
                if (sets != null) foreach (var set in sets) refs.Add(set);
                var macros = MacroSnapshots;
                for (int slot = 0; slot < macros.Length; slot++)
                {
                    var items = macros[slot];
                    numbers.Add(items?.Length ?? -1);
                    if (items != null) foreach (var item in items) refs.Add(item);
                }
                var settings = SettingsManager.UserSettings?.Items;
                if (settings != null)
                {
                    int count = settings.Count;
                    numbers.Add(count);
                    for (int i = 0; i < count; i++)
                    {
                        var us = settings[i];
                        refs.Add(us);
                        refs.Add(us?.GetPadSetting());
                        numbers.Add(us?.MapTo ?? int.MinValue);
                    }
                }
                numbers.Add(Volatile.Read(ref _readGateStamp));
                return true;
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or IndexOutOfRangeException)
            {
                return false;
            }
        }

        /// <summary>The late check's base, taken when the key is taken. A
        /// reading cut short by a list changed under it makes every later
        /// check of the pass read the paused devices.</summary>
        private void KeepLate()
        {
            _lateTaken = FillLate(_lateRefsNow, _lateNumbersNow);
            (_lateRefs, _lateRefsNow) = (_lateRefsNow, _lateRefs);
            (_lateNumbers, _lateNumbersNow) = (_lateNumbersNow, _lateNumbers);
        }

        /// <summary>Before each step that reads devices after Step 2 (the
        /// engage states, Step 3, the macros): when the configuration moved
        /// since Step 2 took its key, every paused device is read now, so a
        /// device the change names reaches that step on this pass, as it did
        /// when every device was read in Step 2. A device read here takes its
        /// Step 2 work from the next pass, which is when the change reached
        /// that work before too. One bool while nothing is paused.</summary>
        private void CheckReadGateLate()
        {
            if (!_readGateOn) return;
            bool same = _lateTaken && FillLate(_lateRefsNow, _lateNumbersNow)
                && _lateRefsNow.Count == _lateRefs.Count && _lateNumbersNow.Count == _lateNumbers.Count;
            if (same)
            {
                for (int i = 0; i < _lateRefs.Count && same; i++) same = ReferenceEquals(_lateRefs[i], _lateRefsNow[i]);
                for (int i = 0; i < _lateNumbers.Count && same; i++) same = _lateNumbers[i] == _lateNumbersNow[i];
            }
            if (same) return;
            var paused = _readsPaused;
            ResumeAllReads();
            // The next pass decides again from a fresh scan.
            _gateKey.Clear();
            foreach (var ud in paused)
                if (ud.IsOnline) ReadLate(ud);
        }

        /// <summary>A paused device's read, on the pass a change named it: its
        /// state as Step 2 publishes it (the kinds that pause take no
        /// On-Screen Keyboard filter and no program hold: either reads every
        /// device).</summary>
        private void ReadLate(UserDevice ud)
        {
            CustomInputState state = null;
            try
            {
                if (ud.IsTouchpad && ud.Device == null)
                {
                    if (_ptpReader == null || !_ptpReader.IsAvailable) return;
                    state = ud.PtpStatePool.Next();
                    if (ud.InstanceGuid == PtpMergedGuid) _ptpReader.ReadInto(state);
                    else
                    {
                        IntPtr handle = FindPtpHandle(ud.InstanceGuid);
                        if (handle != IntPtr.Zero) _ptpReader.ReadInto(handle, state);
                    }
                }
                else if (ud.Device != null)
                {
                    state = ud.Device.GetCurrentState(ud.ForceRawJoystickMode);
                }
            }
            catch (Exception ex)
            {
                RaiseDeviceError($"Error reading state for device {ud.ResolvedName}", ex);
                return;
            }
            if (state == null) return;
            ud.OldInputState = ud.InputState;
            ud.ReadInputState = state;
            ud.InputState = state;
            ud.InputStateSeq++;
        }

        // What the touchpad reader was last asked for. It starts listening.
        private bool _touchpadsListen = true;

        /// <summary>Test seam: whether the reader is asked to listen in the
        /// background.</summary>
        internal bool TouchpadsListenForTest => _touchpadsListen;

        private void ListenForTouchpads(bool listen)
        {
            _touchpadsListen = listen;
            _ptpReader?.SetListening(listen);
        }

        /// <summary>Whether <paramref name="ud"/> is skipped on this pass. A
        /// device that came to take haptics or rumble since the scan is read.</summary>
        private bool ReadPaused(UserDevice ud)
            => _readGateOn && _readsPaused.Contains(ud)
               && ud.ForceFeedbackState == null
               && !PadForge.Common.Input.Peripherals.PeripheralOutputs.TakesHaptics(ud);

        /// <summary>The devices the pause counts: those it skipped on the
        /// last pass.</summary>
        internal int ReadsPausedCount => _readGateOn ? _readsPaused.Count : 0;

        /// <summary>The QUIET line's tail: how many devices' reads are paused,
        /// and their names. Poll thread, once a heartbeat.</summary>
        private string PausedReadsWord()
        {
            var text = new System.Text.StringBuilder(" | paused=");
            text.Append(ReadsPausedCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (_readGateOn)
                foreach (var ud in _readsPaused) text.Append(" \"").Append(ud.ResolvedName).Append('"');
            return text.ToString();
        }

        private void FillGateKey(ReadGateKey key, DeviceList devices)
        {
            key.Clear();
            key.Add(Volatile.Read(ref _readGateStamp));
            key.Add(devices.Version);
            key.Add(_readGateOnline);
            // A mouse's handle moves without the list changing (Step 1 moves
            // the touchpad's mice to handle 0), and the read groups follow it.
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devices)
                    if (ud.IsOnline && ud.Device is SdlMouseWrapper mouse) key.Add((long)mouse.RawInputHandle);
            }
            key.Add(_remoteLinkShared);
            var sets = SettingsManager.SlotMappingSets;
            key.Add(sets);
            if (sets != null)
            {
                foreach (var set in sets)
                {
                    key.Add(set);
                    if (set == null) continue;
                    key.Add(set.Rows);
                    key.Add(set.Rows?.Count ?? -1);
                    key.Add(set.ShiftActivators);
                    key.Add(set.ShiftActivators?.Count ?? -1);
                    key.Add(set.Menus);
                    key.Add(set.Menus?.Count ?? -1);
                }
            }
            var macros = MacroSnapshots;
            for (int slot = 0; slot < macros.Length; slot++)
            {
                var items = macros[slot];
                key.Add(items?.Length ?? -1);
                if (items == null) continue;
                foreach (var item in items) key.Add(item);
            }
            // A haptic mirror's engage device (#185) is named only in the
            // window's per-device settings, which reach the engine as this
            // cache, rebuilt every 250 ms with the same texts.
            for (int slot = 0; slot < MaxPads; slot++)
            {
                var entries = _mirrorEngageCfg[slot];
                key.Add(entries?.Length ?? -1);
                if (entries == null) continue;
                foreach (var entry in entries) key.AddText(entry.EngageDeviceGuid);
            }
            var settings = SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    key.Add(settings.Items.Count);
                    foreach (var us in settings.Items)
                    {
                        key.Add(us);
                        key.Add(us.MapTo);
                        key.Add(us.GetPadSetting());
                    }
                }
            }
        }

        private void StartGateScan(DeviceList devices)
        {
            _gatePlan = null;
            int epoch = _gateEpoch;

            var gathered = new List<GateDevice>();
            var offlineTouchpads = new HashSet<Guid>();
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devices)
                {
                    if (!ud.IsOnline)
                    {
                        if (ud.IsTouchpad) offlineTouchpads.Add(ud.InstanceGuid);
                        continue;
                    }
                    int family = ReadPauseFamily(ud);
                    bool pausable = family != 0
                        && ud.IdleDisconnectSeconds <= 0 && !ud.QuickChargeEnabled
                        && ud.ForceFeedbackState == null
                        && !PadForge.Common.Input.Peripherals.PeripheralOutputs.TakesHaptics(ud);
                    gathered.Add(new GateDevice(ud, ud.InstanceGuid, family, family != 0 && IsMergedRow(ud), pausable, ReadGroup(ud)));
                }
            }
            var named = new List<Guid>();
            var padSettings = new List<PadSetting>();
            var settings = SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    foreach (var us in settings.Items)
                    {
                        if (us.MapTo >= 0) named.Add(us.InstanceGuid);
                        if (us.GetPadSetting() is { } ps) padSettings.Add(ps);
                    }
                }
            }
            for (int slot = 0; slot < MaxPads; slot++)
            {
                var entries = _mirrorEngageCfg[slot];
                if (entries == null) continue;
                foreach (var entry in entries)
                    if (Guid.TryParse(entry.EngageDeviceGuid, out var engage)) named.Add(engage);
            }
            var sets = (MappingSet[])SettingsManager.SlotMappingSets?.Clone();
            var macros = (PadForge.ViewModels.MacroItem[][])MacroSnapshots.Clone();
            var shared = _remoteLinkShared;

            ReadGatePlan Scan()
            {
                var referenced = new HashSet<Guid>(named);
                foreach (var guid in shared) referenced.Add(guid);
                foreach (var ps in padSettings) ConfigDeviceReferences.Collect(ps, referenced);
                if (sets != null) foreach (var set in sets) ConfigDeviceReferences.Collect(set, referenced);
                foreach (var items in macros) ConfigDeviceReferences.Collect(items, referenced);
                return Decide(gathered, referenced, offlineTouchpads, epoch);
            }

            // A scan that throws (a collection changed under it) leaves every
            // device read until the key changes again.
            if (ReadGateScanInline)
            {
                try { _gatePlan = Scan(); }
                catch (Exception) { _gateScanFailedEpoch = epoch; }
                return;
            }
            _gateScan = Task.Run(() =>
            {
                try { _gatePlan = Scan(); }
                catch (Exception) { Volatile.Write(ref _gateScanFailedEpoch, epoch); }
            });
        }

        /// <summary>The scan's decision: a device pauses when its kind may
        /// pause and nothing the configuration holds names it. A merged row
        /// named anywhere keeps every device of its family read, and a device
        /// read keeps every device of its read group read. The precision
        /// touchpad reader stops listening in the background when no touchpad
        /// row is read and the configuration names no touchpad that is
        /// offline (one that comes back is listed by its first report, which
        /// the reader takes only while it listens).</summary>
        private static ReadGatePlan Decide(List<GateDevice> devices, HashSet<Guid> referenced,
            HashSet<Guid> offlineTouchpads, int epoch)
        {
            var keptFamilies = 0;
            foreach (var d in devices)
                if (d.Merged && referenced.Contains(d.Guid)) keptFamilies |= 1 << d.Family;
            bool Reads(GateDevice d) => !d.Pausable || referenced.Contains(d.Guid) || (keptFamilies & (1 << d.Family)) != 0;
            var keptGroups = new HashSet<object>();
            foreach (var d in devices)
                if (d.Group != null && Reads(d)) keptGroups.Add(d.Group);
            var paused = new HashSet<UserDevice>(ReferenceEqualityComparer.Instance);
            bool touchpadRead = false;
            foreach (var d in devices)
            {
                if (Reads(d) || (d.Group != null && keptGroups.Contains(d.Group)))
                {
                    touchpadRead |= d.Family == TouchpadFamily;
                    continue;
                }
                paused.Add(d.Device);
            }
            foreach (var guid in offlineTouchpads)
                touchpadRead |= referenced.Contains(guid);
            return new ReadGatePlan { Epoch = epoch, Paused = paused, TouchpadsQuiet = !touchpadRead };
        }
    }
}
