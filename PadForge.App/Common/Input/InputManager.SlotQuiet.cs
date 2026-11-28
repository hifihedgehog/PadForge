using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Quiet slots: Step 3 reused while nothing it reads moved
        // ─────────────────────────────────────────────
        //
        // A slot whose rows are pure, a function of the devices' states and
        // the configuration with no clock, no count of passes and no state
        // carried from one pass to the next, maps the same states to the same
        // outputs on every pass. When every device such a slot reads gives the
        // state it gave on the pass its rows last ran, Step 3 leaves the
        // slot's settings as that pass left them, which is what running the
        // rows again would write. Step 4 and everything after it run as
        // always. A slot is pure (DecideSlotPurity) when it is an Xbox slot
        // with no raw surface or motion rows, no activators and only Base
        // rows, and every source of a device that is online reads a plain
        // axis, button, slider or hat directly, with no gate, no steering and
        // no state of its own, through a stateless combine. A source of a
        // device that is offline reads nothing. A row on a target the gamepad
        // pass does not write (a motion stream, a touchpad, a raw button) is
        // evaluated and its value dropped, so its sources may also read the
        // motion streams or the touchpad's fingers and click, which keep and
        // touch nothing when read, and the states they read are not compared.
        // The rows read no motion sensor, so a pass on which only a device's
        // sensors moved reuses them.
        //
        // PADFORGE_POLL_QUIET: unset or 1, on while the window is hidden (the
        // same report the read pause takes) and no program session is live,
        // since an edit in the window or by a program changes a row in place.
        // 0, off. flip, on and off by turns, one heartbeat window each.
        // PADFORGE_POLL_SHADOW=1: every slot runs its rows, and on each pass
        // the skip would have reused a slot, the outputs it wrote are compared
        // with the reused ones. The heartbeat counts both.

        internal enum SlotQuietMode { Off, On, Flip }

        internal static SlotQuietMode ParseSlotQuiet(string value)
        {
            if (value == "0") return SlotQuietMode.Off;
            if (string.Equals(value, "flip", StringComparison.OrdinalIgnoreCase)) return SlotQuietMode.Flip;
            return SlotQuietMode.On;
        }

        private static readonly SlotQuietMode s_slotQuiet = ParseSlotQuiet(Environment.GetEnvironmentVariable("PADFORGE_POLL_QUIET"));
        private static readonly bool s_slotShadow = Environment.GetEnvironmentVariable("PADFORGE_POLL_SHADOW") == "1";

        /// <summary>Test seam: the mode and the shadow in place of the
        /// environment's, and the window taken as hidden.</summary>
        internal SlotQuietMode? SlotQuietForTest;
        internal bool SlotShadowForTest;

        private SlotQuietMode SlotQuiet => SlotQuietForTest ?? s_slotQuiet;
        private bool SlotShadow => SlotShadowForTest || s_slotShadow;

        // Flip's half for this heartbeat window.
        private bool _slotQuietFlipOn = true;

        // The providers that hand the rows their configuration keep each
        // answer for 250 ms (InputService's ProviderSnapshot: the grip a hat
        // read turns by is one), so for 250 ms after the configuration
        // changed a row can read the old answer and then the new one with no
        // input moving. A slot's rows are reused only from a pass that ran
        // more than that after the slot's configuration was decided on.
        private const long SlotSettleMs = 250;

        /// <summary>Test seam: the clock of the settle wait, in place of
        /// Environment.TickCount64, the providers' own clock.</summary>
        internal Func<long> SlotQuietClockForTest;

        private long SlotQuietNowMs() => SlotQuietClockForTest?.Invoke() ?? Environment.TickCount64;

        /// <summary>One slot's quiet state. Poll thread only.</summary>
        private sealed class SlotQuietState
        {
            // The configuration the purity was decided on.
            public readonly List<object> KeyRefs = new(16);
            public readonly List<long> KeyNumbers = new(8);
            public bool RowsPure;
            // The devices the rows read, by instance guid string: the slot's
            // own and every one a source on a gamepad target names. A device
            // in Impure has a source that is not plain, so the slot is pure
            // only while that device is offline.
            public readonly List<string> Reads = new(8);
            public readonly HashSet<string> Impure = new(StringComparer.OrdinalIgnoreCase);
            // Each device Reads and then Impure name, parsed once when the
            // purity is decided, and the row found for it (FindRows). The
            // rows are kept while the device list, its count of changes and
            // the configuration generation stand. A guid no row or one row
            // has gives that answer whatever the rows' online states. A guid
            // two rows share (the empty guid, whose records the load keeps
            // every one of) is asked of the list on each pass (Shared), since
            // the first online one is the one read.
            public string[] RowGuids = Array.Empty<string>();
            public Guid[] RowIds = Array.Empty<Guid>();
            public bool[] RowParsed = Array.Empty<bool>();
            public UserDevice[] Rows = Array.Empty<UserDevice>();
            public bool[] Shared = Array.Empty<bool>();
            public DeviceList RowsList;
            public int RowsVersion, RowsGeneration;
            public bool RowsFound;
            // What the rows last ran on, one per Reads entry: the device row,
            // whether it was online, and a copy of the state it published.
            public UserDevice[] Seen = Array.Empty<UserDevice>();
            public bool[] SeenOnline = Array.Empty<bool>();
            public CustomInputState[] SeenState = Array.Empty<CustomInputState>();
            public bool[] SeenStateNull = Array.Empty<bool>();
            // The device's inputs and kind, which the "(Any Device)" reads ask.
            public DeviceObjectItem[][] SeenObjects = Array.Empty<DeviceObjectItem[]>();
            public int[] SeenCap = Array.Empty<int>();
            public bool Valid;
            public bool Click;
            // When the purity was decided, and whether rows have run since
            // the settle wait ended (SlotSettleMs).
            public long DecidedMs;
            public bool Settled;
            // What the rows wrote to each of the slot's settings when they
            // last ran. Another writer (a device's teardown neutralizes its
            // settings' outputs) makes the next pass run the rows.
            public UserSetting[] KeptSettings = Array.Empty<UserSetting>();
            public Gamepad[] KeptOutput = Array.Empty<Gamepad>();
            public Gamepad[] KeptRaw = Array.Empty<Gamepad>();
            public int KeptCount;
            // The pad settings of the slot's settings the purity was decided on.
            public readonly HashSet<PadSetting> Pads = new(ReferenceEqualityComparer.Instance);
        }

        private readonly SlotQuietState[] _slotQuiet = new SlotQuietState[MaxPads];
        private readonly bool[] _slotSkip = new bool[MaxPads];
        private readonly bool[] _slotPureNow = new bool[MaxPads];

        // The bench counts for the heartbeat window.
        private long _slotPassesPure, _slotPassesSkipped, _slotShadowMismatches;
        private string _slotShadowFirst;

        // Shadow: the outputs a skipped slot's settings held before its rows
        // ran again, by setting.
        private readonly Dictionary<UserSetting, (Gamepad Output, Gamepad Raw)> _slotShadowKept = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the skip may act on this pass.</summary>
        private bool SlotQuietActs()
        {
            var mode = SlotQuiet;
            if (mode == SlotQuietMode.Off) return false;
            if (mode == SlotQuietMode.Flip && !_slotQuietFlipOn) return false;
            if (SlotQuietForTest != null) return true;
            return !_windowShown && (System.Threading.Volatile.Read(ref _readersUnreported) & WindowReader) == 0
                   && System.Threading.Volatile.Read(ref _programReaders) == 0;
        }

        /// <summary>Called after each heartbeat: flip's next half.</summary>
        private void NextSlotQuietWindow()
        {
            if (SlotQuiet == SlotQuietMode.Flip) _slotQuietFlipOn = !_slotQuietFlipOn;
        }

        /// <summary>The heartbeat's word, and the window's counts started again.</summary>
        private string SlotQuietWord()
        {
            var mode = SlotQuiet;
            if (mode == SlotQuietMode.Off && !SlotShadow) return string.Empty;
            var culture = CultureInfo.InvariantCulture;
            string state = mode == SlotQuietMode.Flip ? (_slotQuietFlipOn ? "flip-on" : "flip-off") : mode == SlotQuietMode.On ? "on" : "off";
            string word = string.Create(culture, $" quiet={state} skipped={_slotPassesSkipped}/{_slotPassesPure}");
            if (SlotShadow) word += string.Create(culture, $" shadow={_slotShadowMismatches}");
            if (_slotShadowFirst != null)
            {
                Engine.SdlDiagLog.WriteLine("QUIET-SHADOW " + _slotShadowFirst);
                _slotShadowFirst = null;
            }
            _slotPassesPure = _slotPassesSkipped = _slotShadowMismatches = 0;
            return word;
        }

        // ── Purity ──

        private static readonly Regex s_plainDescriptor = new(
            @"^(?:(?:Axis|Button|Slider) \d{1,3}|POV \d (?:Up|Down|Left|Right))$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Whether a source reads a plain input directly with
        /// nothing carried from pass to pass: Direct, a plain axis, button,
        /// slider or hat direction of its own device, no gate, no steer, no
        /// relative axis, no mouse steering of its own (SourceEvaluator's
        /// MouseSteerOf at its defaults).</summary>
        internal static bool PlainSource(MappingSource src)
        {
            if (src == null) return true;
            if (!DirectKind(src)) return false;
            if (string.IsNullOrEmpty(src.Descriptor)) return true; // unmapped: reads nothing
            return s_plainDescriptor.IsMatch(src.Descriptor) && ReadsNothingElse(src);
        }

        private static bool DirectKind(MappingSource src)
            => string.IsNullOrEmpty(src.Kind) || src.Kind == "Direct";

        /// <summary>A direct read's settings that read another input, steer
        /// or keep state, all off.</summary>
        private static bool ReadsNothingElse(MappingSource src)
        {
            if (!string.IsNullOrEmpty(src.DescriptorDeviceGuid)) return false;
            if (!string.IsNullOrEmpty(src.GateDescriptor) || !string.IsNullOrEmpty(src.Gate2Descriptor)) return false;
            if (src.ParamAxisRelative) return false;
            if (src.ParamTravelSteerDeviceGuid != null) return false;
            if (!string.IsNullOrEmpty(src.ParamTravelSteer) && src.ParamTravelSteer != MappingSource.TravelSteerAlways) return false;
            if (MappingSource.EffectiveTravelSmoothingMs(src.ParamTravelSmoothingMs) > 0) return false;
            if (MappingSource.EffectiveMouseSpeedSensitivity(src.ParamMouseSpeedSensitivity) != MappingSource.DefaultMouseSpeedSensitivity) return false;
            if (MappingSource.EffectiveMouseBackToCenter(src.ParamMouseBackToCenter) > 0) return false;
            if (src.ParamMousePositionAnchor) return false;
            return true;
        }

        private static readonly HashSet<string> s_pureCombines = new(StringComparer.Ordinal)
        {
            "", "OR", "AND", "XOR", "Sum", "Average", "MaxAbs", "Custom",
        };

        /// <summary>The targets the gamepad pass writes: the cases of
        /// WriteBoolTarget, WriteBipolarAxisTarget and WriteTriggerTarget, and
        /// the combined "DPad". A row on any other target writes nothing on a
        /// pure slot. SlotQuietTests holds this list to the writers' cases.</summary>
        internal static readonly HashSet<string> GamepadTargets = new(StringComparer.Ordinal)
        {
            "ButtonA", "ButtonB", "ButtonX", "ButtonY", "LeftShoulder", "RightShoulder", "ButtonBack", "ButtonStart",
            "LeftThumbButton", "RightThumbButton", "ButtonGuide", "ButtonShare", "ButtonMute", "LeftPaddle", "RightPaddle",
            "LeftFunction", "RightFunction", "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
            "LeftThumbAxisX", "LeftThumbAxisY", "RightThumbAxisX", "RightThumbAxisY", "LeftTrigger", "RightTrigger",
            "DPad",
        };

        private static readonly Regex s_droppedDescriptor = new(
            @"^(?:Motion (?:Gyro|Accel)|Touchpad \d (?:Finger \d (?:X|Y|Down)|Click))$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Whether a source on a row whose value the gamepad pass
        /// drops reads nothing the slot's outputs or anything else depend on:
        /// a plain source, or a direct read of a motion stream ("Motion Gyro",
        /// "Motion Accel") or of a touchpad finger's position or contact or the
        /// pad's click on a button target, which the gamepad pass reads through
        /// SourceCoercion.ReadAsBool and ReadTouchpadBool: functions of the
        /// state that keep nothing from pass to pass.</summary>
        internal static bool DroppedRowSource(MappingSource src, string target)
        {
            if (PlainSource(src)) return true;
            // A row of another kind reads through the axis paths, which keep
            // trackers for the touchpad, so only its plain sources pass.
            if (TargetKindResolver.Resolve(target) != TargetKind.Button) return false;
            // A source of the slot's own devices walks them ("(Any Device)").
            if (!DirectKind(src) || string.IsNullOrEmpty(src.DeviceGuid)) return false;
            return src.Descriptor != null && s_droppedDescriptor.IsMatch(src.Descriptor) && ReadsNothingElse(src);
        }

        /// <summary>Decides the slot's purity from its configuration, and the
        /// devices its rows read. A row's sources of a device in Impure make
        /// the slot impure while that device is online. The devices of a row
        /// the gamepad pass drops are not read for it.</summary>
        private void DecideSlotPurity(int slot, SlotQuietState q, MappingSet ms, int settingsFrom, int settingsCount)
        {
            q.RowsPure = false;
            q.Reads.Clear();
            q.Impure.Clear();
            q.Pads.Clear();
            q.Valid = false;
            q.RowsFound = false;
            if (ms?.Rows == null || ms.Rows.Count == 0) return;
            if (RuledOutByType(slot, ms)) return;
            // A macro that holds its trigger back changes what the rows read.
            // One with no raw or descriptor trigger holds nothing back
            // (RebuildConsumedTriggerSources passes it by).
            var macros = slot < MacroSnapshots.Length ? MacroSnapshots[slot] : null;
            if (macros != null)
                foreach (var m in macros)
                    if (m != null && m.IsEnabled && m.ConsumeTriggerButtons
                        && (m.UsesRawTrigger || m.UsesDescriptorTrigger)) return;

            var reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = settingsFrom; i < settingsFrom + settingsCount; i++)
            {
                var us = _settingSnapshotBuffer[i];
                if (us.MapTo != slot) continue;
                var ps = us.GetPadSetting();
                if (ps == null) return;
                if (ps.SteeringLockRumbleEnabled == "1" || ps.SteeringLockTriggerVibEnabled == "1"
                    || ps.SteeringLockLightbarEnabled == "1" || ps.SteeringLockATResistanceEnabled == "1") return;
                if (reads.Add(us.InstanceGuidString)) q.Reads.Add(us.InstanceGuidString);
                q.Pads.Add(ps);
            }
            var rows = ms.Rows;
            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row == null) continue;
                string layer = row.LayerMask;
                if (!(string.IsNullOrEmpty(layer) || layer == "Base")) return;
                if (row.CombineMode != null && !s_pureCombines.Contains(row.CombineMode)) return;
                var sources = row.Sources;
                if (sources == null) continue;
                // A row the gamepad pass evaluates and drops: what its
                // sources read is not compared.
                bool dropped = row.Target == null || !GamepadTargets.Contains(row.Target);
                for (int s = 0; s < sources.Count; s++)
                {
                    var src = sources[s];
                    if (src == null) continue;
                    string device = src.DeviceGuid ?? string.Empty;
                    if (dropped)
                    {
                        if (DroppedRowSource(src, row.Target)) continue;
                    }
                    else
                    {
                        if (device.Length > 0 && reads.Add(device)) q.Reads.Add(device);
                        if (PlainSource(src)) continue;
                    }
                    // A source of the slot's own devices (empty guid) that is
                    // not plain is read whenever the slot runs. A kind other
                    // than Direct keeps a runtime whose frame count moves on
                    // the passes its device is away, so it is impure even
                    // while its device is offline.
                    if (device.Length == 0 || !DirectKind(src)) return;
                    q.Impure.Add(device);
                }
            }
            q.RowsPure = true;
            int n = q.Reads.Count + q.Impure.Count;
            q.RowGuids = new string[n];
            q.RowIds = new Guid[n];
            q.RowParsed = new bool[n];
            q.Rows = new UserDevice[n];
            q.Shared = new bool[n];
            q.Reads.CopyTo(q.RowGuids);
            q.Impure.CopyTo(q.RowGuids, q.Reads.Count);
            for (int i = 0; i < n; i++) q.RowParsed[i] = Guid.TryParse(q.RowGuids[i], out q.RowIds[i]);
        }

        // How many times a slot's rows were looked up in the device list.
        private int _slotRowLookups;

        /// <summary>The rows the slot's devices name, looked up again only
        /// when the device list, its count of changes or the configuration
        /// generation moved since they were found. The count moves as a
        /// change to the list starts, so a count equal to the one kept means
        /// no change started since. Each row is the one LookupUserDevice
        /// gives for a guid no row or one row has.</summary>
        private void FindRows(SlotQuietState q)
        {
            var devices = SettingsManager.UserDevices;
            var list = devices?.Items;
            int generation = ConfigurationGeneration;
            if (q.RowsFound && ReferenceEquals(list, q.RowsList) && (list == null || list.Version == q.RowsVersion)
                && generation == q.RowsGeneration)
                return;
            _slotRowLookups++;
            Array.Clear(q.Rows);
            Array.Clear(q.Shared);
            q.RowsList = list;
            q.RowsGeneration = generation;
            q.RowsFound = list == null;
            if (list == null) return;
            lock (devices.SyncRoot)
            {
                int version = list.Version;
                for (int i = 0; i < q.RowGuids.Length; i++)
                {
                    if (!q.RowParsed[i]) continue;
                    UserDevice found = null;
                    int matches = 0;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var d = list[k];
                        if (d == null || d.InstanceGuid != q.RowIds[i]) continue;
                        if (matches++ == 0) found = d;
                    }
                    q.Rows[i] = found;
                    q.Shared[i] = matches > 1;
                }
                // A count read while a change is under way (odd) is not
                // kept, and the next pass looks the rows up again.
                q.RowsVersion = version;
                q.RowsFound = (version & 1) == 0 && list.Version == version;
            }
        }

        /// <summary>The row the slot's device <paramref name="i"/> reads: the
        /// one FindRows kept, or for a guid two rows share, the list's answer
        /// on this pass.</summary>
        private static UserDevice RowOf(SlotQuietState q, int i)
            => q.Shared[i] ? LookupUserDevice(q.RowGuids[i]) : q.Rows[i];

        /// <summary>Whether the slot is impure whatever its rows: not an
        /// Xbox slot, a raw surface or motion rows, or an activator in its
        /// set. An Xbox slot carries no touchpad (SlotCarriesTouchpad is true
        /// only for a PlayStation or an Extended slot).</summary>
        private bool RuledOutByType(int slot, MappingSet ms)
            => SlotControllerTypes[slot] != VirtualControllerType.Xbox || SlotRawHidSurface[slot]
               || _motionRowsActive[slot] || ms?.ShiftActivators is { Count: > 0 };

        private void FillSlotKey(int slot, List<object> refs, List<long> numbers, MappingSet ms, int count)
        {
            refs.Clear();
            numbers.Clear();
            refs.Add(ms);
            refs.Add(ms?.Rows);
            numbers.Add(ms?.Rows?.Count ?? -1);
            refs.Add(ms?.ShiftActivators);
            numbers.Add(ms?.ShiftActivators?.Count ?? -1);
            numbers.Add((long)SlotControllerTypes[slot]);
            numbers.Add((SlotRawHidSurface[slot] ? 1 : 0) | (_motionRowsActive[slot] ? 2 : 0));
            // Where a device's inputs sit in the gamepad layout: the user's
            // controller database rows and the Bliss-Box ports.
            refs.Add(ControllerDatabaseMine.Current);
            numbers.Add(BlissBoxRuntime.Generation);
            // The window's hide is where an edit made in it is seen: an edit
            // changes a row in place, and the window edits only while it is
            // shown, when no slot is reused.
            numbers.Add(System.Threading.Volatile.Read(ref _readGateStamp));
            // A change made in place while the window is hidden: a device
            // and its settings taken under a new instance guid, and the
            // sources that name it moved to that guid.
            numbers.Add(ConfigurationGeneration);
            var macros = slot < MacroSnapshots.Length ? MacroSnapshots[slot] : null;
            numbers.Add(macros?.Length ?? -1);
            if (macros != null) foreach (var m in macros) refs.Add(m);
            for (int i = 0; i < count; i++)
            {
                var us = _settingSnapshotBuffer[i];
                if (us.MapTo != slot) continue;
                refs.Add(us);
                refs.Add(us.GetPadSetting());
            }
        }

        private static int s_configurationGeneration;

        /// <summary>How many in-place changes to what the rows read were
        /// reported: a device and its settings re-keyed to a new instance
        /// guid, and the sources moved to it. Any thread.</summary>
        internal static int ConfigurationGeneration => System.Threading.Volatile.Read(ref s_configurationGeneration);

        /// <summary>Reports an in-place change to a device's identity, a
        /// setting, a pad setting or a mapping set, made after the change
        /// landed, so a slot decided on before it is decided again. Any
        /// thread.</summary>
        internal static void NoteConfigurationEdited() => System.Threading.Interlocked.Increment(ref s_configurationGeneration);

        private readonly List<object> _slotKeyRefs = new(16);
        private readonly List<long> _slotKeyNumbers = new(8);

        /// <summary>Step 3, before the settings: for each created slot,
        /// whether it is pure on this pass and whether its rows may be
        /// skipped: every device they read gives the state it gave on the pass
        /// they last ran.</summary>
        private void PrepareSlotSkips(int settingsCount)
        {
            // The shadow compares on the passes the skip would act on, so an
            // edit made in the shown window is not counted.
            bool acts = SlotQuietActs();
            for (int slot = 0; slot < MaxPads; slot++)
            {
                _slotSkip[slot] = false;
                _slotPureNow[slot] = false;
                if (!acts || !SettingsManager.SlotCreated[slot]) continue;
                var q = _slotQuiet[slot] ??= new SlotQuietState();
                var ms = SettingsManager.SlotMappingSets != null && slot < SettingsManager.SlotMappingSets.Length
                    ? SettingsManager.SlotMappingSets[slot] : null;
                // A slot its type, lanes or activators rule out builds no
                // key. The key it kept is dropped, so a slot that is ruled
                // in again is decided on again and waits out the settle
                // wait, as when its key changed.
                if (RuledOutByType(slot, ms))
                {
                    q.KeyRefs.Clear();
                    q.KeyNumbers.Clear();
                    q.RowsPure = false;
                    q.Valid = false;
                    continue;
                }
                FillSlotKey(slot, _slotKeyRefs, _slotKeyNumbers, ms, settingsCount);
                if (!SameKey(q, _slotKeyRefs, _slotKeyNumbers))
                {
                    q.KeyRefs.Clear(); q.KeyRefs.AddRange(_slotKeyRefs);
                    q.KeyNumbers.Clear(); q.KeyNumbers.AddRange(_slotKeyNumbers);
                    DecideSlotPurity(slot, q, ms, 0, settingsCount);
                    q.DecidedMs = SlotQuietNowMs();
                    q.Settled = false;
                }
                if (!q.RowsPure) continue;
                FindRows(q);
                bool pure = true;
                for (int i = q.Reads.Count; i < q.RowGuids.Length; i++)
                    if (RowOf(q, i) is { IsOnline: true }) { pure = false; break; }
                if (!pure) { q.Valid = false; continue; }
                _slotPureNow[slot] = true;
                _slotPassesPure++;
                if (q.Valid && q.Settled && SameReads(q) && SameOutputs(q)) _slotSkip[slot] = true;
            }
        }

        private static bool SameKey(SlotQuietState q, List<object> refs, List<long> numbers)
        {
            if (q.KeyRefs.Count != refs.Count || q.KeyNumbers.Count != numbers.Count) return false;
            for (int i = 0; i < refs.Count; i++) if (!ReferenceEquals(q.KeyRefs[i], refs[i])) return false;
            for (int i = 0; i < numbers.Count; i++) if (q.KeyNumbers[i] != numbers[i]) return false;
            return true;
        }

        /// <summary>Test seam: answers in place of the comparison, for the
        /// shadow's own test.</summary>
        internal static Func<bool> SameReadsForTest;

        /// <summary>Whether every device the slot reads is the row, online
        /// state and state it was on the pass its rows last ran. A state whose
        /// motion sensors alone moved is the same to rows that read no motion
        /// sensor, which a pure slot's rows are: a plain source reads the
        /// buttons, axes, sliders and hats.</summary>
        private static bool SameReads(SlotQuietState q)
        {
            var seam = SameReadsForTest;
            if (seam != null) return seam();
            if (q.Seen.Length != q.Reads.Count) return false;
            for (int i = 0; i < q.Reads.Count; i++)
            {
                var ud = RowOf(q, i);
                if (!ReferenceEquals(ud, q.Seen[i])) return false;
                if (ud == null) continue;
                if (ud.IsOnline != q.SeenOnline[i]) return false;
                if (!ReferenceEquals(ud.DeviceObjects, q.SeenObjects[i]) || ud.CapType != q.SeenCap[i]) return false;
                var state = ud.InputState;
                if ((state == null) != q.SeenStateNull[i]) return false;
                if (state != null && DeviceSnapshotCompare.Compare(state, q.SeenState[i]) == SnapshotDifference.Input) return false;
            }
            return true;
        }

        /// <summary>Step 3, after the settings: a pure slot whose rows ran
        /// keeps what they ran on. A skipped slot's touchpad click is put back.
        /// Under the shadow, a slot that would have been skipped compares what
        /// its rows wrote with what the skip would have kept.</summary>
        private void FinishSlotSkips(int settingsCount)
        {
            for (int slot = 0; slot < MaxPads; slot++)
            {
                var q = _slotQuiet[slot];
                if (q == null) continue;
                if (!_slotPureNow[slot]) { q.Valid = false; continue; }
                bool reused = _slotSkip[slot] && !SlotShadow;
                if (reused)
                {
                    _slotPassesSkipped++;
                    if (q.Click) SlotRawTouchpadClick[slot] = true;
                    continue;
                }
                if (_slotSkip[slot])
                {
                    _slotPassesSkipped++;
                    CompareShadow(slot, q, settingsCount);
                }
                Remember(q);
                RememberOutputs(q, slot, settingsCount);
                q.Click = SlotRawTouchpadClick[slot];
                // This pass's rows read the providers' answers to the
                // configuration decided on once the settle wait is over.
                if (!q.Settled && SlotQuietNowMs() - q.DecidedMs > SlotSettleMs) q.Settled = true;
            }
            _slotShadowKept.Clear();
        }

        private static void Remember(SlotQuietState q)
        {
            int n = q.Reads.Count;
            if (q.Seen.Length != n)
            {
                q.Seen = new UserDevice[n];
                q.SeenOnline = new bool[n];
                q.SeenStateNull = new bool[n];
                q.SeenObjects = new DeviceObjectItem[n][];
                q.SeenCap = new int[n];
                var states = new CustomInputState[n];
                for (int i = 0; i < n; i++) states[i] = new CustomInputState();
                q.SeenState = states;
            }
            for (int i = 0; i < n; i++)
            {
                var ud = RowOf(q, i);
                q.Seen[i] = ud;
                q.SeenOnline[i] = ud?.IsOnline ?? false;
                q.SeenObjects[i] = ud?.DeviceObjects;
                q.SeenCap[i] = ud?.CapType ?? 0;
                var state = ud?.InputState;
                q.SeenStateNull[i] = state == null;
                state?.CopyInto(q.SeenState[i]);
            }
            q.Valid = true;
        }

        /// <summary>Keeps what the slot's rows wrote to each of its settings
        /// on this pass. Allocates only when the slot gains settings.</summary>
        private void RememberOutputs(SlotQuietState q, int slot, int settingsCount)
        {
            int n = 0;
            for (int i = 0; i < settingsCount; i++)
                if (_settingSnapshotBuffer[i].MapTo == slot) n++;
            if (q.KeptSettings.Length < n)
            {
                q.KeptSettings = new UserSetting[n];
                q.KeptOutput = new Gamepad[n];
                q.KeptRaw = new Gamepad[n];
            }
            n = 0;
            for (int i = 0; i < settingsCount; i++)
            {
                var us = _settingSnapshotBuffer[i];
                if (us.MapTo != slot) continue;
                q.KeptSettings[n] = us;
                q.KeptOutput[n] = us.OutputState;
                q.KeptRaw[n] = us.RawMappedState;
                n++;
            }
            q.KeptCount = n;
        }

        /// <summary>Whether every setting of the slot still holds what its
        /// rows wrote when they last ran: nothing else wrote it since.</summary>
        private static bool SameOutputs(SlotQuietState q)
        {
            for (int i = 0; i < q.KeptCount; i++)
            {
                var us = q.KeptSettings[i];
                if (!SameGamepad(us.OutputState, q.KeptOutput[i]) || !SameGamepad(us.RawMappedState, q.KeptRaw[i]))
                    return false;
            }
            return true;
        }

        /// <summary>Field by field, with no boxing (Gamepad has no Equals of
        /// its own, and ValueType.Equals boxes its argument). SlotQuietTests
        /// holds it to every field of Gamepad.</summary>
        internal static bool SameGamepad(in Gamepad a, in Gamepad b)
            => a.Buttons == b.Buttons && a.LeftTrigger == b.LeftTrigger && a.RightTrigger == b.RightTrigger
               && a.ThumbLX == b.ThumbLX && a.ThumbLY == b.ThumbLY && a.ThumbRX == b.ThumbRX && a.ThumbRY == b.ThumbRY
               && a.Share == b.Share && a.MicMute == b.MicMute && a.LeftPaddle == b.LeftPaddle
               && a.RightPaddle == b.RightPaddle && a.LeftFunction == b.LeftFunction && a.RightFunction == b.RightFunction;

        /// <summary>Shadow, before a would-be skipped slot's rows run: what the
        /// skip would have kept.</summary>
        private void KeepForShadow(UserSetting us)
            => _slotShadowKept[us] = (us.OutputState, us.RawMappedState);

        private void CompareShadow(int slot, SlotQuietState q, int settingsCount)
        {
            for (int i = 0; i < settingsCount; i++)
            {
                var us = _settingSnapshotBuffer[i];
                if (us.MapTo != slot || !_slotShadowKept.TryGetValue(us, out var kept)) continue;
                string field = FirstGamepadDifference(kept.Output, us.OutputState)
                    ?? FirstGamepadDifference(kept.Raw, us.RawMappedState);
                if (field == null) continue;
                _slotShadowMismatches++;
                _slotShadowFirst ??= $"slot={slot} device={us.InstanceGuidString} field={field}";
            }
            if (q.Click != SlotRawTouchpadClick[slot])
            {
                _slotShadowMismatches++;
                _slotShadowFirst ??= $"slot={slot} field=SlotRawTouchpadClick kept={q.Click}";
            }
        }

        /// <summary>The first field two gamepad states differ in, or null.</summary>
        internal static string FirstGamepadDifference(Gamepad a, Gamepad b)
        {
            if (a.Buttons != b.Buttons) return $"Buttons {a.Buttons:X4}/{b.Buttons:X4}";
            if (a.LeftTrigger != b.LeftTrigger) return $"LeftTrigger {a.LeftTrigger}/{b.LeftTrigger}";
            if (a.RightTrigger != b.RightTrigger) return $"RightTrigger {a.RightTrigger}/{b.RightTrigger}";
            if (a.ThumbLX != b.ThumbLX) return $"ThumbLX {a.ThumbLX}/{b.ThumbLX}";
            if (a.ThumbLY != b.ThumbLY) return $"ThumbLY {a.ThumbLY}/{b.ThumbLY}";
            if (a.ThumbRX != b.ThumbRX) return $"ThumbRX {a.ThumbRX}/{b.ThumbRX}";
            if (a.ThumbRY != b.ThumbRY) return $"ThumbRY {a.ThumbRY}/{b.ThumbRY}";
            if (!SameGamepad(a, b)) return "another field";
            return null;
        }

        /// <summary>At a setting of a slot to reuse: the mapping set, its row
        /// list and the setting's pad setting are still the ones the reuse was
        /// decided on. A change that lands while Step 3 runs is taken by this
        /// setting as it would be without the reuse.</summary>
        private bool StillSkips(UserSetting us)
        {
            var q = _slotQuiet[us.MapTo];
            if (q == null || q.KeyRefs.Count < 2) return false;
            var sets = SettingsManager.SlotMappingSets;
            var ms = sets != null && us.MapTo < sets.Length ? sets[us.MapTo] : null;
            return ReferenceEquals(ms, q.KeyRefs[0]) && ReferenceEquals(ms?.Rows, q.KeyRefs[1])
                && q.Pads.Contains(us.GetPadSetting());
        }

        /// <summary>Test seam: whether the slot's rows were skipped on the
        /// last pass.</summary>
        internal bool SlotSkippedForTest(int slot) => _slotSkip[slot] && !SlotShadow;

        /// <summary>Test seam: the shadow's mismatches in the window.</summary>
        internal long SlotShadowMismatchesForTest => _slotShadowMismatches;
    }
}
