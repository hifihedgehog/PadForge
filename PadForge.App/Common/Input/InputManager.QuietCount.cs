using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        /// <summary>
        /// The bench count of quiet passes, armed by PADFORGE_DIAG. On each
        /// pass of the Read step it asks whether every device read gave the
        /// same raw snapshot as on the pass before, two ways: whole, and
        /// beyond the motion sensors and the analog keys' read stamps
        /// (<see cref="SnapshotDifference"/>). A device
        /// that came or went makes the pass a changed one. Each device's
        /// changed passes are counted as well. The heartbeat carries the
        /// window's sums (<see cref="Word"/>), and a QUIET line after it
        /// carries each device's and what the count cost.
        ///
        /// <para>Poll thread only. Unarmed, the pass pays one null check.
        /// Armed, each device's snapshot is compared with a copy of the one
        /// it gave last, and copied only when it changed, and each raw read
        /// is timed. That cost lands in the Read step's figure on the
        /// heartbeat, and the QUIET line says how much of it is the count's
        /// and how much the raw reads take.</para>
        /// </summary>
        internal sealed class QuietPassCount
        {
            internal static readonly bool Armed =
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADFORGE_DIAG"));

            private sealed class Device
            {
                public readonly CustomInputState Last = new();
                // The device row's read count when it was last counted, and
                // the pass it was read on.
                public long Seq, Pass;
                public long Changed, ChangedBeyondSensors;
                public string Id, Name;
                public Guid Guid;
            }

            private readonly Dictionary<Guid, Device> _devices = new();
            private readonly List<Device> _order = new();
            private readonly StringBuilder _line = new(256);
            private long _pass, _windowStart = 1;
            private int _lastRead;
            private long _passes, _same, _sameBeyondSensors, _ticks, _readTicks;

            /// <summary>The parts of a pass the bench meter times beside the
            /// raw reads, in the order a pass runs them.</summary>
            internal enum Part
            {
                /// <summary>Step 2 before the devices: the travel frame, the bass detector, the rumble meter.</summary>
                Pre,
                /// <summary>Gathering the devices, the read pause and the gyro prunes included.</summary>
                Gather,
                /// <summary>The programs' holds and marks for the pass.</summary>
                Holds,
                /// <summary>Each read device's Step 2 work after its read.</summary>
                Derived,
                /// <summary>Step 2 after the devices: the automation watcher and the Sony keepalive.</summary>
                Post,
                /// <summary>Remote Link's pass.</summary>
                Remote,
                /// <summary>The gyro engage states.</summary>
                GyroEngage,
                /// <summary>The trigger route engage states.</summary>
                RouteEngage,
                /// <summary>The haptic mirror engage states.</summary>
                MirrorEngage,
                /// <summary>The motion snapshots.</summary>
                Motion,
                /// <summary>Step 3 before the devices: the memo, the consumed
                /// triggers, the frame stamp, the settings gathered.</summary>
                RowsSetup,
                /// <summary>Step 3: each device's gamepad rows.</summary>
                RowsGamepad,
                /// <summary>Step 3: each device's other lanes (steering lock,
                /// raw, MIDI, keyboard and mouse, VR, motion, pressure,
                /// touchpad).</summary>
                RowsLanes,
                /// <summary>Step 3's lookups: each setting's device, pad setting
                /// and slot found, the devices skipped, the memo's end.</summary>
                MapRows,
                /// <summary>Step 4: the slots' devices combined.</summary>
                Combine,
                /// <summary>The output causes.</summary>
                Causes,
                /// <summary>The macro pass.</summary>
                MacroPass,
                /// <summary>The On-Screen Keyboard's tick.</summary>
                Osk,
                /// <summary>The hooks' layer-gated keys.</summary>
                Hooks,
            }

            private static readonly string[] s_partNames =
            {
                "pre", "gather", "holds", "derived", "post", "remote", "gyro", "route", "mirror", "motion",
                "rowsetup", "gamepad", "lanes", "rows", "combine", "causes", "macros", "osk", "hooks",
            };
            private readonly long[] _partTicks = new long[s_partNames.Length];
            private long _partFrom;

            /// <summary>The pieces the meter times inside the parts whose own
            /// figure does not say where the time goes: pre, gather, derived,
            /// rowsetup and the tail of the pass. Timed on a clock of their own,
            /// so the parts' marks are left as they were.</summary>
            internal enum Sub
            {
                /// <summary>Pre: the travel frame.</summary>
                Travel,
                /// <summary>Pre: the audio bass detector.</summary>
                Bass,
                /// <summary>Pre: the slots' rumble meter.</summary>
                Vibration,
                /// <summary>Gather: the read pause's key and plan.</summary>
                GateKey,
                /// <summary>Gather: the device list taken under its lock.</summary>
                DeviceList,
                /// <summary>Gather: the paused mice drained.</summary>
                Drain,
                /// <summary>Derived: the filters, holds and marks, the state
                /// published and recorded.</summary>
                Publish,
                /// <summary>Derived: the gyro tilt and the simulated gyro.</summary>
                Tilt,
                /// <summary>Derived: the idle disconnect countdown.</summary>
                Idle,
                /// <summary>Derived: the touchpad and mouse gestures.</summary>
                Gestures,
                /// <summary>Derived: the menus' hover and commit.</summary>
                Menus,
                /// <summary>Derived: the two-stage pulls and the phone tiles.</summary>
                Pulls,
                /// <summary>Derived: the device's rumble written.</summary>
                Feedback,
                /// <summary>Rowsetup: the late configuration check.</summary>
                Late,
                /// <summary>Rowsetup: the device memo armed.</summary>
                Memo,
                /// <summary>Rowsetup: the consumed macro triggers rebuilt.</summary>
                Consumed,
                /// <summary>Rowsetup: the frame stamps and the settings gathered.</summary>
                Frame,
                /// <summary>Rowsetup: the quiet slots decided.</summary>
                SlotSkips,
                /// <summary>Output: the steering angles and the player numbers.</summary>
                Players,
                /// <summary>Output: the rumble audio lane.</summary>
                Audio,
                /// <summary>Output: the assignments compared.</summary>
                Assignments,
            }

            private static readonly string[] s_subNames =
            {
                "travel", "bass", "vib", "gatekey", "list", "drain", "publish", "tilt", "idle", "gestures",
                "menus", "pulls", "feedback", "late", "memo", "consumed", "frame", "skips", "players", "audio",
                "assign",
            };
            private readonly long[] _subTicks = new long[s_subNames.Length];
            private long _subFrom;

            /// <summary>A timed piece starts now.</summary>
            internal void SubFrom() => _subFrom = Stopwatch.GetTimestamp();

            /// <summary>The piece since <see cref="SubFrom"/> or the last piece
            /// ended now.</summary>
            internal void SubMark(Sub sub)
            {
                long now = Stopwatch.GetTimestamp();
                _subTicks[(int)sub] += now - _subFrom;
                _subFrom = now;
            }

            /// <summary>Test seam: the piece's ticks in the window.</summary>
            internal long SubTicks(Sub sub) => _subTicks[(int)sub];

            /// <summary>A timed part starts now.</summary>
            internal void From() => _partFrom = Stopwatch.GetTimestamp();

            /// <summary>The part since <see cref="From"/> or the last mark ended
            /// now.</summary>
            internal void Mark(Part part)
            {
                long now = Stopwatch.GetTimestamp();
                _partTicks[(int)part] += now - _partFrom;
                _partFrom = now;
            }

            /// <summary>Test seam: the part's ticks in the window.</summary>
            internal long PartTicks(Part part) => _partTicks[(int)part];

            /// <summary>One device's raw read took <paramref name="ticks"/>:
            /// its wrapper's state copy, or the touchpad reader's, and a
            /// Bliss-Box port's merge.</summary>
            internal void AddRead(long ticks) => _readTicks += ticks;

            /// <summary>Counts one pass, after the Read step has read the
            /// <paramref name="count"/> devices of <paramref name="devices"/>.
            /// A device was read on this pass when its read count moved
            /// (<see cref="UserDevice.InputStateSeq"/>). A device seen for the
            /// first time counts as one that came.</summary>
            internal void Pass(UserDevice[] devices, int count)
            {
                long start = Stopwatch.GetTimestamp();
                _pass++;
                bool same = true, beyondSensors = true;
                int read = 0, stayed = 0;
                for (int i = 0; i < count; i++)
                {
                    var ud = devices[i];
                    var state = ud.ReadInputState;
                    long seq = ud.InputStateSeq;
                    bool known = _devices.TryGetValue(ud.InstanceGuid, out var d);
                    if (!known)
                    {
                        if (!ud.IsOnline || state == null) continue;
                        d = new Device { Id = ShortId(ud), Name = ud.ResolvedName, Guid = ud.InstanceGuid };
                        _devices[ud.InstanceGuid] = d;
                    }
                    else if (seq == d.Seq || state == null)
                        continue;
                    read++;
                    bool stays = known && d.Pass == _pass - 1;
                    d.Seq = seq;
                    d.Pass = _pass;
                    var difference = stays
                        ? DeviceSnapshotCompare.Compare(state, d.Last)
                        : SnapshotDifference.Input;
                    if (stays) stayed++;
                    if (difference == SnapshotDifference.None) continue;
                    state.CopyInto(d.Last);
                    d.Changed++;
                    same = false;
                    if (difference == SnapshotDifference.Input)
                    {
                        d.ChangedBeyondSensors++;
                        beyondSensors = false;
                    }
                }
                // A device read on the last pass and not on this one went.
                if (stayed < _lastRead) same = beyondSensors = false;
                _lastRead = read;
                _passes++;
                if (same) _same++;
                if (beyondSensors) _sameBeyondSensors++;
                _ticks += Stopwatch.GetTimestamp() - start;
            }

            /// <summary>The slots the device is assigned to, joined by "+",
            /// or "-" for none.</summary>
            private void AppendSlots(Guid device)
            {
                int before = _line.Length;
                var settings = SettingsManager.UserSettings;
                if (settings != null)
                {
                    lock (settings.SyncRoot)
                    {
                        foreach (var us in settings.Items)
                        {
                            if (us.InstanceGuid != device || us.MapTo < 0) continue;
                            if (_line.Length > before) _line.Append('+');
                            _line.Append(us.MapTo.ToString(CultureInfo.InvariantCulture));
                        }
                    }
                }
                if (_line.Length == before) _line.Append('-');
            }

            /// <summary>The device's short id: its vendor and product id, or
            /// the head of its instance id when it has none. A second device
            /// with the same ids adds the head of its instance id.</summary>
            private string ShortId(UserDevice ud)
            {
                string head = ud.InstanceGuid.ToString("N").Substring(0, 8);
                if (ud.VendorId == 0) return head;
                string id = ud.VendorId.ToString("X4", CultureInfo.InvariantCulture) + ":"
                    + ud.ProdId.ToString("X4", CultureInfo.InvariantCulture);
                foreach (var other in _devices.Values)
                    if (other.Id == id) return id + "/" + head;
                return id;
            }

            /// <summary>The window's passes: all of them, those on which every
            /// device was the same whole, and beyond the sensors.</summary>
            internal (long Passes, long Same, long SameBeyondSensors) Window => (_passes, _same, _sameBeyondSensors);

            /// <summary>A device's changed passes in the window, whole and
            /// beyond the sensors, or zeros for one never counted.</summary>
            internal (long Changed, long ChangedBeyondSensors) DeviceCounts(Guid device)
                => _devices.TryGetValue(device, out var d) ? (d.Changed, d.ChangedBeyondSensors) : (0, 0);

            /// <summary>The heartbeat's field for the window: " same=" the
            /// passes all devices were the same whole, beyond the sensors,
            /// and the passes, then ",top=" the short id of the device that
            /// changed on most passes and its two counts. Empty for a window
            /// with no pass. <paramref name="detail"/> is the QUIET line:
            /// what the count cost a pass, what the raw reads took a pass and
            /// what each part took (timed only under PADFORGE_DIAG,
            /// <see cref="Armed"/>), and each
            /// device read in the window, most changed first, with the slots
            /// it is assigned to. Starts the next window.</summary>
            internal string Word(out string detail)
            {
                detail = null;
                if (_passes == 0) return string.Empty;
                var culture = CultureInfo.InvariantCulture;
                _order.Clear();
                foreach (var d in _devices.Values)
                    if (d.Pass >= _windowStart) _order.Add(d);
                _order.Sort((x, y) => x.Changed != y.Changed
                    ? y.Changed.CompareTo(x.Changed)
                    : y.ChangedBeyondSensors.CompareTo(x.ChangedBeyondSensors));
                string word = string.Create(culture, $" same={_same}/{_sameBeyondSensors}/{_passes}");
                if (_order.Count > 0)
                    word += string.Create(culture, $",top={_order[0].Id}={_order[0].Changed}/{_order[0].ChangedBeyondSensors}");

                _line.Clear();
                double microseconds = 1e6 / Stopwatch.Frequency / _passes;
                _line.Append(culture, $"QUIET passes={_passes} cost={_ticks * microseconds:F2}us reads={_readTicks * microseconds:F2}us");
                _line.Append(" parts");
                for (int i = 0; i < s_partNames.Length; i++)
                    _line.Append(culture, $" {s_partNames[i]}={_partTicks[i] * microseconds:F2}");
                _line.Append(" subs");
                for (int i = 0; i < s_subNames.Length; i++)
                    _line.Append(culture, $" {s_subNames[i]}={_subTicks[i] * microseconds:F2}");
                foreach (var d in _order)
                {
                    _line.Append(culture, $" | {d.Id} \"{d.Name}\" slots=");
                    AppendSlots(d.Guid);
                    _line.Append(culture, $" changed={d.Changed}/{d.ChangedBeyondSensors}");
                }
                detail = _line.ToString();

                // A device not read in the window is dropped, and the window's
                // sums start again.
                var gone = new List<Guid>();
                foreach (var kv in _devices)
                {
                    if (kv.Value.Pass < _windowStart) gone.Add(kv.Key);
                    kv.Value.Changed = kv.Value.ChangedBeyondSensors = 0;
                }
                foreach (var key in gone) _devices.Remove(key);
                _windowStart = _pass + 1;
                _passes = _same = _sameBeyondSensors = _ticks = _readTicks = 0;
                Array.Clear(_partTicks);
                Array.Clear(_subTicks);
                return word;
            }
        }

        // Null unless PADFORGE_DIAG armed the count.
        private QuietPassCount _quietCount = QuietPassCount.Armed ? new QuietPassCount() : null;

        /// <summary>Test seam: the quiet pass count, or null while unarmed.</summary>
        internal QuietPassCount QuietCountForTest
        {
            get => _quietCount;
            set => _quietCount = value;
        }

        /// <summary>The heartbeat's quiet pass field, and the QUIET line to
        /// write after it, or nothing while the count is unarmed.</summary>
        private string QuietCountWord(out string detail)
        {
            detail = null;
            return _quietCount?.Word(out detail) ?? string.Empty;
        }
    }
}
