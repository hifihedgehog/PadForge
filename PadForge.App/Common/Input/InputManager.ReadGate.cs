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
        // a device with nothing held. A program's read of a paused device
        // waits for the pass that resumes it (PausedReadDone), since a
        // session reads every device. A device's first read after the pause
        // is the first read of a device that just came online: a mouse's counts
        // gathered meanwhile are dropped (DiscardPendingMotion), and the
        // other kinds' reads copy state kept elsewhere, which a pause leaves
        // as it is. While devices are paused and no precision touchpad is
        // read, the touchpad reader stops listening in the background, and
        // while devices are paused and no Raw Input mouse is read, the Raw
        // Input listener stops taking the mice's input.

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
        /// read. It reports every 2 s, changed or not, and a report of the
        /// devices it last reported, in any order, changes nothing. Any
        /// thread.</summary>
        public void ReportRemoteLinkShared(IReadOnlyCollection<Guid> devices)
        {
            var copy = new Guid[devices?.Count ?? 0];
            if (devices != null)
            {
                int at = 0;
                foreach (var guid in devices) copy[at++] = guid;
            }
            var last = _remoteLinkShared;
            if ((Volatile.Read(ref _readersUnreported) & RemoteLinkReader) == 0 && last != null && SameDevices(copy, last))
                return;
            _remoteLinkShared = copy;
            Interlocked.And(ref _readersUnreported, ~RemoteLinkReader);
            Interlocked.Increment(ref _readGateStamp);
        }

        /// <summary>Whether two lists hold the same devices.</summary>
        private static bool SameDevices(Guid[] a, Guid[] b)
        {
            if (a.Length != b.Length) return false;
            foreach (var guid in a) if (Array.IndexOf(b, guid) < 0) return false;
            foreach (var guid in b) if (Array.IndexOf(a, guid) < 0) return false;
            return true;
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

        // ── Configuration written in place with the window hidden ──

        // Moves when a writer that rewrites the configuration in place may
        // have named a device the plan in force pauses: a writer from the
        // window's view models (NamesWritten) and a re-key that renames a
        // device (NoteNamesMoved). Read into the key and the late check,
        // which hold no other count of in-place edits.
        private static int s_namesWritten;

        // What such a write is held against, published by the poll loop of
        // the engine's current run (PublishPlanNames): null while every
        // device is read or the plan in force pauses nothing, s_scanOwed from
        // the moment a scan is owed until its plan is taken, and otherwise
        // the devices that plan was decided from.
        private static readonly HashSet<Guid> s_scanOwed = new();
        private static volatile HashSet<Guid> s_planNames;

        /// <summary>Publishes what a write in place is held against, from the
        /// loop of this engine's current run only. The names are static and
        /// the plan is the engine's, and InputService builds an engine on each
        /// start: a loop that outlived its engine's stop and finishes a pass
        /// beside the next engine would put its own plan's names over the
        /// running engine's. A test's pass on an engine never started runs on
        /// a thread with no stamp, as the engine's own is 0.</summary>
        private void PublishPlanNames(HashSet<Guid> names)
        {
            if (t_runStamp == Volatile.Read(ref _runGeneration)) s_planNames = names;
        }

        /// <summary>For a writer on the window's thread that rewrites rows'
        /// sources or pad settings' fields in place, which the key does not
        /// hold, called after the write: the pushes from the view models and
        /// the merge of the pad settings' legacy fields into the rows. Such
        /// writes land after a hide (the 250 ms push of the last edits, a
        /// device's settings pushed again). While every device is read, or the plan in
        /// force pauses nothing, it does nothing. While a scan is owed it
        /// moves the key, so the plan that scan gives is not taken. Otherwise
        /// it reads the devices the configuration names once, and moves the
        /// key when one of them is not among those the plan was decided from.
        /// Read after the write, so a plan taken from a scan that read the
        /// configuration before it is held against the write.</summary>
        internal static void NamesWritten()
        {
            NamesChecksForTest++;
            var plan = s_planNames;
            if (plan == null) return;
            if (ReferenceEquals(plan, s_scanOwed) || !plan.IsSupersetOf(ConfiguredNames()))
                Interlocked.Increment(ref s_namesWritten);
        }

        /// <summary>For a re-key that renames a device in place, called after
        /// the write: Step 1's adoption, which renames the row and its
        /// settings, and the remap of the sources, macros and pad settings
        /// that follows it or a profile's load. It moves the key with no walk,
        /// so the next pass, and the late check of this one, decide again.
        /// Any thread.</summary>
        internal static void NoteNamesMoved() => Interlocked.Increment(ref s_namesWritten);

        /// <summary>Test seams: how often a writer asked, how often the
        /// configuration was read for it, and how often the key moved.</summary>
        internal static int NamesChecksForTest, NamesWalksForTest;
        internal static int NamesWrittenForTest => Volatile.Read(ref s_namesWritten);

        /// <summary>No plan holds the writers, as at the start: the engine's
        /// stop, and a test's end.</summary>
        internal static void ForgetPlanNames() => s_planNames = null;

        /// <summary>Every device the slots' mapping sets and the pad settings
        /// name, as the scan finds them.</summary>
        private static HashSet<Guid> ConfiguredNames()
        {
            NamesWalksForTest++;
            var names = new HashSet<Guid>();
            var sets = SettingsManager.SlotMappingSets;
            if (sets != null) foreach (var set in sets) ConfigDeviceReferences.Collect(set, names);
            var settings = SettingsManager.UserSettings;
            if (settings != null)
                lock (settings.SyncRoot)
                    foreach (var us in settings.Items) ConfigDeviceReferences.Collect(us?.GetPadSetting(), names);
            return names;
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

        /// <summary>The Raw Input mouse family, whose listening in the Raw
        /// Input listener follows the pause.</summary>
        private const int RawMouseFamily = 5;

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
            return seam != null ? seam(ud) : IsMergedRowOf(ud);
        }

        /// <summary><see cref="IsMergedRow"/> without the seam.</summary>
        internal static bool IsMergedRowOf(UserDevice ud) => ud.Device switch
        {
            SdlKeyboardWrapper k => k.RawInputHandle == RawInputListener.AggregateKeyboardHandle,
            ConsumerControlWrapper c => c.RawInputHandle == RawInputListener.AggregateConsumerHandle,
            SdlMouseWrapper m => m.RawInputHandle == RawInputListener.AggregateMouseHandle,
            null => ud.InstanceGuid == PtpMergedGuid,
            _ => false,
        };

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
            /// <summary>Every device the configuration named when the plan
            /// was decided.</summary>
            public HashSet<Guid> Names;
            /// <summary>No precision touchpad is read: the reader may stop
            /// listening in the background.</summary>
            public bool TouchpadsQuiet;
            /// <summary>No Raw Input mouse is read: the Raw Input listener may
            /// stop taking the mice's input.</summary>
            public bool MiceQuiet;
        }

        /// <summary>A device the scan decides on, as the poll thread saw it.</summary>
        private readonly record struct GateDevice(UserDevice Device, Guid Guid, int Family, bool Merged, bool Pausable, object Group);

        /// <summary>Whether every device is read on this pass regardless of
        /// the configuration: a reader has not reported, the window is shown,
        /// a program session is live, a problem recording runs, a plugin's
        /// input setting is being picked, a recorder of the window listens
        /// (<see cref="WindowRecorderListens"/>) or a touchpad gesture is
        /// recorded, a program follows or holds devices, the On-Screen
        /// Keyboard holds one, a global macro exists (its triggers match
        /// devices by kind), or the bench switch is off. A pick and a
        /// recorder go on with the window in the tray.</summary>
        private bool EveryDeviceRead()
            => s_readGateOff
               || Volatile.Read(ref _readersUnreported) != 0
               || _windowShown
               || Volatile.Read(ref _programReaders) > 0
               || Recording.RecordingCapture.Active != null
               || PadForge.Services.Plugins.PluginInputPick.Listening
               || WindowRecorderListens?.Invoke() == true
               || RecordingTargetPadIdx >= 0
               || AutomationPass != null
               || ControlHolds.Current is { Count: > 0 }
               || _oskMasks.Count > 0
               || SettingsManager.GlobalMacros is { Length: > 0 };

        /// <summary>Whether a recorder the window started listens to every
        /// device now: a macro's trigger, a macro variable or a macro axis
        /// source being recorded, or a mapping row. Set by the input service.
        /// Poll thread.</summary>
        public Func<bool> WindowRecorderListens { get; set; }

        /// <summary>Step 2, before the devices are gathered: keeps the pause
        /// in step with the configuration. Every device is read while the
        /// answer is being worked out, and the answer is taken only while the
        /// key it was worked out for still holds.</summary>
        private void UpdateReadGate(DeviceList devices)
        {
            if (EveryDeviceRead())
            {
                PublishPlanNames(null);
                ResumeAllReads();
                // A later pause starts from a fresh scan.
                _gateKey.Clear();
                return;
            }

            // While the gate is on and pauses nothing, a late change has
            // nothing to resume, so the late check's base is taken only when
            // the key moves, which is when a plan can be taken.
            bool lateIdle = _readGateOn && LateCheckIdle;
            FillGateKey(_gateKeyNext, devices);
            if (!lateIdle) KeepLate();
            if (!_gateKeyNext.SameAs(_gateKey))
            {
                (_gateKey, _gateKeyNext) = (_gateKeyNext, _gateKey);
                _gateEpoch++;
                ResumeAllReads();
                if (lateIdle) KeepLate();
            }
            // No plan is in force: a write from here on is held until the
            // next plan is taken, before any scan reads the configuration.
            if (!_readGateOn) PublishPlanNames(s_scanOwed);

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
                ListenForMice(!plan.MiceQuiet);
                PublishPlanNames(plan.Paused.Count > 0 ? plan.Names : null);
                // Published before the states go, so a reader off the poll
                // thread that finds no state finds the pause.
                PublishPausedReads(plan.Paused);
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
            ListenForMice(true);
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
        // the check's own reading. The pairs swap, so a pass allocates
        // nothing.
        private List<object> _lateRefs = new(64), _lateRefsNow = new(64);
        private List<int> _lateNumbers = new(64), _lateNumbersNow = new(64);
        private List<string> _lateTexts = new(8), _lateTextsNow = new(8);
        // Whether the reading taken with the key was whole.
        private bool _lateTaken;

        /// <summary>Test seam: how many readings the late check has taken.</summary>
        internal int LateReadingsForTest;

        /// <summary>Whether the late check has nothing to do: the gate is off,
        /// or it pauses nothing, when the touchpad reader listens too
        /// (Decide), so a change it saw would resume nothing.</summary>
        private bool LateCheckIdle => !_readGateOn || _readsPaused.Count == 0;

        /// <summary>Takes what the late check compares, which is what the key
        /// holds of the configuration: every slot's mapping set with its rows,
        /// activators and menus and their counts, every macro, every haptic
        /// mirror engage device, every setting with its slot and pad setting,
        /// and the count of in-place writes that may name a paused device
        /// (s_namesWritten). Read without the settings lock:
        /// a list changed under it reads as a change.</summary>
        private bool FillLate(List<object> refs, List<int> numbers, List<string> texts)
        {
            LateReadingsForTest++;
            refs.Clear();
            numbers.Clear();
            texts.Clear();
            try
            {
                var sets = SettingsManager.SlotMappingSets;
                refs.Add(sets);
                if (sets != null)
                {
                    foreach (var set in sets)
                    {
                        refs.Add(set);
                        if (set == null) continue;
                        refs.Add(set.Rows);
                        numbers.Add(set.Rows?.Count ?? -1);
                        refs.Add(set.ShiftActivators);
                        numbers.Add(set.ShiftActivators?.Count ?? -1);
                        refs.Add(set.Menus);
                        numbers.Add(set.Menus?.Count ?? -1);
                    }
                }
                for (int slot = 0; slot < MaxPads; slot++)
                {
                    var entries = _mirrorEngageCfg[slot];
                    numbers.Add(entries?.Length ?? -1);
                    if (entries == null) continue;
                    foreach (var entry in entries) texts.Add(entry.EngageDeviceGuid);
                }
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
                numbers.Add(Volatile.Read(ref s_namesWritten));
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
            _lateTaken = FillLate(_lateRefsNow, _lateNumbersNow, _lateTextsNow);
            (_lateRefs, _lateRefsNow) = (_lateRefsNow, _lateRefs);
            (_lateNumbers, _lateNumbersNow) = (_lateNumbersNow, _lateNumbers);
            (_lateTexts, _lateTextsNow) = (_lateTextsNow, _lateTexts);
        }

        /// <summary>Before each step that reads devices after Step 2 (Remote
        /// Link's tick and the engage states, Step 3, the macros): when the
        /// configuration or a reader's report moved since Step 2 took its
        /// key, every paused device is read now, so a device the change
        /// names reaches that step on this pass, as it did
        /// when every device was read in Step 2. A device read here takes its
        /// Step 2 work from the next pass, which is when the change reached
        /// that work before too. One count test while the gate pauses nothing
        /// (<see cref="LateCheckIdle"/>).</summary>
        private void CheckReadGateLate()
        {
            if (LateCheckIdle) return;
            bool same = _lateTaken && FillLate(_lateRefsNow, _lateNumbersNow, _lateTextsNow)
                && _lateRefsNow.Count == _lateRefs.Count && _lateNumbersNow.Count == _lateNumbers.Count
                && _lateTextsNow.Count == _lateTexts.Count;
            if (same)
            {
                for (int i = 0; i < _lateRefs.Count && same; i++) same = ReferenceEquals(_lateRefs[i], _lateRefsNow[i]);
                for (int i = 0; i < _lateNumbers.Count && same; i++) same = _lateNumbers[i] == _lateNumbersNow[i];
                for (int i = 0; i < _lateTexts.Count && same; i++) same = string.Equals(_lateTexts[i], _lateTextsNow[i], StringComparison.Ordinal);
            }
            if (same) return;
            var paused = _readsPaused;
            ResumeAllReads();
            // The next pass decides again from a fresh scan.
            _gateKey.Clear();
            PublishPlanNames(s_scanOwed);
            foreach (var ud in paused)
                if (ud.IsOnline) ReadLate(ud);
            ReleasePausedReads();
        }

        /// <summary>A device's read outside Step 2: a paused device's on the
        /// pass a change named it, and every online device's in the focus
        /// suspension's reads for the programs. The state is the device's own
        /// as Step 2 publishes it, a Bliss-Box port's merge included. The
        /// On-Screen Keyboard filter and a program's holds, which only the
        /// state the mappings read carries, are left out: the kinds that pause
        /// take neither (either reads every device), and the suspension runs
        /// no mapping, which reads them again from the next pass's Step 2.</summary>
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
                    // A Bliss-Box port's pressure and native arrows ride its
                    // own state, as Step 2 merges them (#469).
                    if (state != null && PadForge.Engine.Common.BlissBox.BlissBoxProtocol.IsPort(ud.VendorId, ud.ProdId))
                        BlissBoxRuntime.Merge(ud, state);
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

        // What the Raw Input listener was last asked for. It starts listening.
        private bool _miceListen = true;

        /// <summary>Test seam: whether the Raw Input listener is asked to take
        /// the mice's input.</summary>
        internal bool MiceListenForTest => _miceListen;

        /// <summary>Asks the Raw Input listener to take the mice's input or
        /// not. A mouse row reads its counts and buttons from the listener
        /// alone, and every reader outside the mappings (the window, a program
        /// or plugin session, a recording, a recorder, the On-Screen Keyboard,
        /// a global macro) reads every device (<see cref="EveryDeviceRead"/>),
        /// which listens.</summary>
        private void ListenForMice(bool listen)
        {
            _miceListen = listen;
            RawInputListener.SetMouseListening(listen);
        }

        // ── Readers off the poll thread ──

        /// <summary>The devices paused, for a reader off the poll thread, and
        /// the task that completes once the pass that resumed them has read
        /// them. Published before the paused states are cleared.</summary>
        private sealed class PausedReads
        {
            public static readonly PausedReads None = new(new HashSet<UserDevice>(ReferenceEqualityComparer.Instance));
            public readonly HashSet<UserDevice> Devices;
            public readonly TaskCompletionSource Read = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public PausedReads(HashSet<UserDevice> devices) => Devices = devices;
        }

        private volatile PausedReads _pausedReads = PausedReads.None;
        // Poll thread: whether a publication waits to be let go.
        private bool _pausedReadsOwed;

        private void PublishPausedReads(HashSet<UserDevice> paused)
        {
            var old = _pausedReads;
            _pausedReads = paused.Count == 0 ? PausedReads.None : new PausedReads(paused);
            _pausedReadsOwed = paused.Count != 0;
            Interlocked.MemoryBarrier();
            if (!ReferenceEquals(old, PausedReads.None)) old.Read.TrySetResult();
        }

        /// <summary>The paused devices were read again: a reader waiting on
        /// one copies its state now. Also at the engine's stop.</summary>
        private void ReleasePausedReads()
        {
            _pausedReadsOwed = false;
            var old = _pausedReads;
            if (ReferenceEquals(old, PausedReads.None)) return;
            _pausedReads = PausedReads.None;
            old.Read.TrySetResult();
        }

        /// <summary>For a session that reads <paramref name="ud"/>: a task that
        /// completes once the engine has read it again, when its read is
        /// paused or the focus suspension reads the devices only on a
        /// session's ask (<see cref="AskSuspendedRead"/>), which this call
        /// makes, or null otherwise. A reader of every device (a program
        /// session) resumes every read on the next pass, which in a focus
        /// suspension reads them itself (<see cref="ResumeReadsWhileSuspended"/>).
        /// Any thread.</summary>
        public Task PausedReadDone(UserDevice ud)
        {
            if (ud == null) return null;
            var asked = SuspendedReadsOnAsk() ? AskSuspendedRead() : null;
            // Ordered after the reader's look at the state, as the
            // publication is ordered before the state is cleared.
            Interlocked.MemoryBarrier();
            var paused = _pausedReads;
            return paused.Devices.Contains(ud) ? paused.Read.Task : asked;
        }

        /// <summary>The focus suspension runs no Step 2. When a reader of
        /// every device (a program session, the window shown) has come while
        /// devices are paused, they are read here, once, so the reader gets
        /// each one's state now: a mouse's counts gathered meanwhile are
        /// dropped first, as Step 2 drops them while it pauses. After that
        /// the suspension reads every online device again only for the
        /// programs (<see cref="ReadForProgramsWhileSuspended"/>): once for
        /// each read a session asks for, and at the polling rate while a
        /// program follows the devices or a problem recording runs. Otherwise
        /// each device keeps the state read here, as a device read before the
        /// suspension keeps its own. Poll thread, one bool while nothing is
        /// paused.</summary>
        internal void ResumeReadsWhileSuspended()
        {
            if (!_readGateOn || !EveryDeviceRead()) return;
            using var publication = EnterMenuPublication();
            var paused = _readsPaused;
            ResumeAllReads();
            // The pass after the suspension decides again from a fresh scan.
            _gateKey.Clear();
            PublishPlanNames(null);
            foreach (var ud in paused)
            {
                if (!ud.IsOnline) continue;
                DrainPausedMouse(ud);
                ReadLate(ud);
            }
            ReleasePausedReads();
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
            // A write in place that may name a paused device (a re-key of a
            // device, the window's push of its edits) changes what is named
            // with no list changed. The configuration generation is left out:
            // it moves on every push, changed or not.
            key.Add(Volatile.Read(ref s_namesWritten));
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
        /// touchpad reader stops listening in the background when the plan
        /// pauses a device, no touchpad row is read and the configuration
        /// names no touchpad that is offline (one that comes back is listed by
        /// its arrival notice, and its reports reach its slot in the background
        /// only while the reader listens). A plan that pauses nothing has no
        /// touchpad row online, since an online one is either read or paused,
        /// so the reader listens as it does with every device read, which
        /// costs nothing with no touchpad to report, and the late check then
        /// has nothing to do. The Raw Input listener stops taking the mice's
        /// input when the plan pauses a device and no mouse row is read. A
        /// mouse that comes back is listed from Raw Input's device list, which
        /// needs no registration, and the new list moves the key, which reads
        /// every device until the next plan.</summary>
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
            bool touchpadRead = false, mouseRead = false;
            foreach (var d in devices)
            {
                if (Reads(d) || (d.Group != null && keptGroups.Contains(d.Group)))
                {
                    touchpadRead |= d.Family == TouchpadFamily;
                    mouseRead |= d.Family == RawMouseFamily;
                    continue;
                }
                paused.Add(d.Device);
            }
            foreach (var guid in offlineTouchpads)
                touchpadRead |= referenced.Contains(guid);
            return new ReadGatePlan
            {
                Epoch = epoch, Paused = paused, Names = referenced,
                TouchpadsQuiet = !touchpadRead && paused.Count > 0,
                MiceQuiet = !mouseRead && paused.Count > 0,
            };
        }
    }
}
