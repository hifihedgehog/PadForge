using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Services
{
    /// <summary>
    /// Service that handles input recording for mapping assignment.
    /// When the user clicks "Record" on a mapping row, this service:
    ///   1. Captures the current input state as a baseline.
    ///   2. Polls at 30Hz for significant changes (axis movement or button press).
    ///   3. When a change is detected, identifies the source (type + index)
    ///      and writes the descriptor string to the MappingItem.
    ///   4. Stops recording automatically after detection or timeout.
    /// 
    /// Thread model: all operations run on the UI thread via DispatcherTimer.
    /// Reads from UserDevice.InputState which is atomically swapped by the engine.
    /// </summary>
    public class RecorderService : IDisposable
    {
        // ─────────────────────────────────────────────
        //  Constants
        // ─────────────────────────────────────────────

        /// <summary>Recording poll interval in milliseconds (~30Hz).</summary>
        private const int PollIntervalMs = 33;

        /// <summary>Recording timeout in seconds.</summary>
        private const int TimeoutSeconds = 10;

        /// <summary>
        /// Axis movement threshold (unsigned). An axis must move at least this
        /// much from the baseline to be detected. ~25% of full range.
        /// </summary>
        private const int AxisThreshold = 16384;

        /// <summary>
        /// Minimum number of poll cycles an axis must be held past the threshold
        /// before being accepted. Prevents accidental detection from noise.
        /// </summary>
        private const int AxisHoldCycles = 3;

        /// <summary>MIDI pitch-bend movement threshold (0-65535) from the
        /// baseline for the recorder to accept a bend as the bound input.</summary>
        private const int MidiPitchThreshold = 6000;

        /// <summary>How deep an analog key must go before the recorder takes
        /// it (#468): half the travel, the half-pull every threshold read
        /// defaults to, so resting fingers and a light brush do not record.</summary>
        private const float AnalogKeyRecordDepth = 0.5f;

        // ─────────────────────────────────────────────
        //  State
        // ─────────────────────────────────────────────

        private readonly MainViewModel _mainVm;

        /// <summary>What each MIDI device's knobs, faders and pedals have
        /// done since its baseline.</summary>
        private readonly Dictionary<Guid, RecordedKnobs> _knobs = new();

        /// <summary>The wheels of the devices that record.</summary>
        private RecordedWheel _wheel;
        private DispatcherTimer _timer;
        private bool _disposed;

        /// <summary>The mapping item currently being recorded.</summary>
        private MappingItem _activeMapping;

        /// <summary>When non-null, recording is targeting an ExtraSource
        /// row inside <see cref="_activeMapping"/>'s ExtraSources list
        /// instead of the row's primary descriptor.</summary>
        private MappingSourceItem _activeExtraSource;

        /// <summary>The pad index (0–15) of the active recording.</summary>
        private int _activePadIndex = -1;

        /// <summary>True when recording for the negative direction of an axis.</summary>
        private bool _negRecording;

        /// <summary>Devices the recorder is listening to in the current
        /// session, keyed by InstanceGuid. Filled at StartRecording-time
        /// from the slot's MappedDevices so any input on any assigned
        /// device claims the row.</summary>
        private readonly Dictionary<Guid, UserDevice> _activeDevices = new();

        /// <summary>Per-device baseline state captured at the start of
        /// recording. Each tick clones the device's current state and
        /// diffs against the entry here.</summary>
        private readonly Dictionary<Guid, CustomInputState> _baselines = new();

        /// <summary>Per-device "is this a mouse-class device" flag —
        /// mouse axes are instantaneous deltas and skip the axis-hold
        /// confirmation cycles.</summary>
        private readonly Dictionary<Guid, bool> _isMouseByDevice = new();

        /// <summary>Per-device axis candidate hold tracker. The same
        /// device must clear the threshold for AxisHoldCycles in a row
        /// to avoid false positives from noise.</summary>
        private sealed class AxisCandidate
        {
            public MapType Type = MapType.None;
            public int Index = -1;
            public bool Positive;
            public int HoldCounter;
        }
        private readonly Dictionary<Guid, AxisCandidate> _axisCandidates = new();

        /// <summary>When recording started (for timeout).</summary>
        private DateTime _recordingStartTime;

        /// <summary>Gesture fire-set snapshot at recording start, as
        /// "slot|deviceGuid|firedKey" composites. PollTick treats any
        /// fired gesture NOT in this set as a rising edge and records
        /// its descriptor, so an enabled swipe / tap / touch spot is
        /// recordable straight from a mapping row's Record button. The
        /// baseline means a finger already resting on a touch spot when
        /// recording starts cannot hijack the session.</summary>
        private readonly HashSet<string> _gestureBaseline = new();

        /// <summary>Gesture candidates collected during the current touch
        /// session, keyed by device. Completion waits for THAT device's
        /// fingers to lift so a touch spot (which fires the instant a
        /// finger lands) cannot steal the recording from a swipe / tap /
        /// shape whose key only appears at the lift transition. Non-spot
        /// keys win; the LAST spot the finger held wins among spots.
        /// Per-device keying matters: with two touch devices in the
        /// session, device B's zero-finger state must not release a
        /// candidate collected from device A mid-hold (and mis-attribute
        /// the descriptor to B's GUID).</summary>
        private readonly Dictionary<Guid, string> _gestureNonSpotByDevice = new();
        private readonly Dictionary<Guid, string> _gestureSpotByDevice = new();

        private static bool IsTouchSpotKey(string firedKey) =>
            firedKey.EndsWith("TouchLeft", StringComparison.Ordinal)
            || firedKey.EndsWith("TouchRight", StringComparison.Ordinal)
            || firedKey.EndsWith("TouchTop", StringComparison.Ordinal)
            || firedKey.EndsWith("TouchMulti", StringComparison.Ordinal);

        /// <summary>When recording an Incremental or InvertOnHold source's
        /// Param button (ParamUp / ParamDown / ParamModifier), names the
        /// destination field so the recorder writes the captured descriptor
        /// there instead of overwriting the source's main
        /// <see cref="MappingSourceItem.Descriptor"/>.</summary>
        public enum ParamTarget { None, Up, Down, Modifier }
        private ParamTarget _paramTarget = ParamTarget.None;

        /// <summary>
        /// The looks left in which a follow-up recording waits for the press that
        /// ended the recording before it to be let go, 0 when it waits for nothing.
        /// What was held before that press is not waited for.
        /// </summary>
        private int _waitForRelease;

        /// <summary>The longest wait for a release, a second at one look every
        /// 33 ms. A switch that stays on is never let go.</summary>
        private const int ReleaseLooks = 30;

        /// <summary>How a mapping recording ended: its input, the input's
        /// device, and what each device held when it began.</summary>
        private sealed record Ending(string Input, Guid Device, Dictionary<Guid, CustomInputState> Held);

        /// <summary>How the last mapping recording ended, for the one it may
        /// go on to.</summary>
        private Ending _ended;

        /// <summary>In a follow-up recording, how the one before it ended,
        /// else null.</summary>
        private Ending _follows;

        /// <summary>True when an input that is held as the recording begins
        /// counts once it is let go and pressed again. In a follow-up and in
        /// Map All it is the press of the recording before.</summary>
        private bool _letsGo;

        /// <summary>Where the axes and MIDI controllers of each device rest, as
        /// the first recording of a Map All found them, and the controllers it
        /// has taken whole. What is held into a later one is away from its
        /// rest, and its way back is no press (<see cref="GoAlong"/>,
        /// <see cref="RecordedKnobs"/>). A mouse has none, whose axes are away
        /// only while it moves.</summary>
        private readonly Dictionary<Guid, (CustomInputState State, HashSet<int> Knobs)> _rests = new();

        /// <summary>Notes where the devices rest that this Map All has not
        /// heard before.</summary>
        private void NoteRests()
        {
            foreach (var (device, state) in _baselines)
                if (!_isMouseByDevice[device] && !_rests.ContainsKey(device))
                    _rests[device] = (state.Clone(), new HashSet<int>());
        }

        /// <summary>When non-null, recording is targeting a freeform
        /// consumer (e.g. the Shift activator dialog's input picker)
        /// instead of a MappingItem. The callback receives
        /// (deviceGuidLowerInvariant, descriptor) on success.</summary>
        private Action<string, string> _freeformCallback;

        // ── Press recording (On-Screen Keyboard controls, #566) ──
        // A freeform session whose input is read as a press, and which takes
        // a second input held with the first as a combination. It ends when
        // the first input is let go, or when a second one goes down.
        private bool _pressMode;
        private bool _freeformAsPress;
        /// <summary>A press recording that takes a touchpad gesture (Opens
        /// With, #566).</summary>
        private bool _pressTakesGestures;
        private Action<RecordedPress> _pressCallback;
        private string _pressFirstRaw, _pressFirst, _pressFirstGuid;
        private Guid _pressFirstDevice;
        private PadForge.Engine.Data.MappingSource _pressFirstSource;

        /// <summary>Whether recording is currently active.</summary>
        public bool IsRecording => _activeMapping != null || _freeformCallback != null;

        // ─────────────────────────────────────────────
        //  Events
        // ─────────────────────────────────────────────

        /// <summary>Raised when a mapping is successfully recorded.</summary>
        public event EventHandler<RecordingResult> RecordingCompleted;

        /// <summary>Raised when recording times out without detection, or
        /// cannot start, with the index of the slot it was for.</summary>
        public event EventHandler<int> RecordingTimedOut;

        /// <summary>Raised when a mapping row's recording cannot start, with
        /// the slot's index and the reason the status line shows too: none
        /// of the slot's devices is connected, or none of them has the
        /// motion sensor a motion row records. The line under the
        /// controller's picture says it where the click was (#574). Raised
        /// before <see cref="RecordingTimedOut"/>, which ends the attempt
        /// as a timeout does.</summary>
        public event Action<int, string> RecordingRefused;

        /// <summary>Raised when a cancel drops a freeform or press recording's
        /// callback unanswered: the user's own stop, a timeout, or another
        /// recording starting. A record button that waits on its callback to
        /// leave its Recording state (a keyboard row, #566) leaves it here,
        /// since the callback never runs.</summary>
        public event EventHandler RecordingCanceled;

        // ─────────────────────────────────────────────
        //  Constructor
        // ─────────────────────────────────────────────

        public RecorderService(MainViewModel mainVm)
        {
            _mainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
        }

        // ─────────────────────────────────────────────
        //  Start / Stop recording
        // ─────────────────────────────────────────────

        /// <summary>
        /// Starts recording input for the specified mapping item.
        /// If another recording is active, it is canceled first.
        /// </summary>
        /// <param name="mapping">The mapping item to record a source for.</param>
        /// <param name="padIndex">The pad index (0–15) to read input from.</param>
        /// <remarks>The recording listens to every device of the slot, or to
        /// <see cref="ListenOnly"/> when a cell click names one. A pair that
        /// stands on the row gives way to what is recorded.</remarks>
        public void StartRecording(MappingItem mapping, int padIndex, bool negRecording = false)
        {
            mapping?.RememberOpposite();
            StartRecordingInternal(mapping, extraSource: null, padIndex,
                neutralizeBaseline: false, negRecording, ParamTarget.None, followUp: false);
        }

        /// <summary>Starts the recording a completed one prompts for at once:
        /// the other half of an axis. It listens to the devices the recording
        /// before it listened to, so a pair begun from a cell's device ends on
        /// that device. It waits for the input that ended the first half to be
        /// let go, a second at most, and does not take it again. The prompt,
        /// which names the direction, is the caller's.</summary>
        public void StartFollowUpRecording(MappingItem mapping, int padIndex, bool negRecording = false)
        {
            StartRecordingInternal(mapping, extraSource: null, padIndex,
                neutralizeBaseline: true, negRecording, ParamTarget.None, followUp: true);
        }

        /// <summary>Starts cross-device recording for an ExtraSource row.
        /// The recorder listens to every device assigned to the slot and
        /// the first device to fire a button / POV / axis change wins,
        /// writing both <see cref="MappingSourceItem.DeviceGuid"/> and
        /// <see cref="MappingSourceItem.Descriptor"/> to the source.
        /// <para><paramref name="extraSource"/> may be a DETACHED
        /// <see cref="MappingSourceItem"/> not yet in
        /// <see cref="MappingItem.ExtraSources"/> — the
        /// <see cref="RecordingCompleted"/> handler appends it once the
        /// descriptor is in. Pass <paramref name="negRecording"/>=true when
        /// the source is being recorded for the negative quadrant of a
        /// bipolar axis: a button recorded that way is stored with
        /// Invert=true so a press drives the axis to -1.</para></summary>
        public void StartRecordingExtraSource(MappingItem parent,
            MappingSourceItem extraSource, int padIndex,
            bool neutralizeBaseline = false, bool negRecording = false)
        {
            StartRecordingInternal(parent, extraSource, padIndex,
                neutralizeBaseline, negRecording, ParamTarget.None, followUp: false);
        }

        /// <summary>Starts cross-device recording that captures a button
        /// descriptor for one of an ExtraSource row's Param fields
        /// (ParamUp / ParamDown / ParamModifier). Used by the Record
        /// buttons next to the Incremental / InvertOnHold pickers.
        /// Routes through the same poll loop as
        /// <see cref="StartRecordingExtraSource"/>; the only difference
        /// is the write target in <see cref="CompleteRecording"/>.
        /// Pass <paramref name="followUp"/>=true for the Down key a completed
        /// Up key prompts for: it listens to the devices the Up key's
        /// recording listened to, and does not take the Up key's input
        /// again.</summary>
        public void StartRecordingExtraSourceParam(MappingItem parent,
            MappingSourceItem extraSource, int padIndex, ParamTarget target, bool followUp = false)
        {
            StartRecordingInternal(parent, extraSource, padIndex,
                neutralizeBaseline: false, negRecording: false, target, followUp);
        }

        /// <summary>Starts a freeform recording session that doesn't write
        /// into a MappingItem. The first button / POV / axis change on
        /// any device assigned to <paramref name="padIndex"/> wins; the
        /// captured (deviceGuid, descriptor) is delivered to
        /// <paramref name="onComplete"/>. Used by the shift activator
        /// dialog so the user can Record an activator input from the
        /// same controller they're configuring. With
        /// <paramref name="asPress"/> the descriptor of an axis says which way
        /// it was pushed (<see cref="PressDescriptor"/>), for an input that is
        /// read as held or not. With <paramref name="goesOn"/> it is the next
        /// one of the On-Screen Keyboard's Map All, and what is still held
        /// from the one before counts once it is let go and pressed
        /// again.</summary>
        public void StartRecordingFreeform(int padIndex, Action<string, string> onComplete, bool asPress = false, bool goesOn = false)
        {
            if (onComplete == null) return;

            OneRecording.Begin(EndRunning);
            if (!goesOn) EndRunning();

            _freeformCallback = onComplete;
            _freeformAsPress = asPress;
            _activePadIndex = padIndex;
            _paramTarget = ParamTarget.None;
            _negRecording = false;
            _motionKind = 0;
            _analogOnly = false;

            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();

            if (padIndex >= 0 && padIndex < _mainVm.Pads.Count)
            {
                var padVm = _mainVm.Pads[padIndex];
                var seen = new HashSet<Guid>();
                foreach (var md in padVm.MappedDevices)
                {
                    if (md == null || md.InstanceGuid == Guid.Empty) continue;
                    if (!seen.Add(md.InstanceGuid)) continue;
                    var udLookup = SettingsManager.UserDevices?.Items;
                    if (udLookup == null) continue;
                    UserDevice ud;
                    lock (SettingsManager.UserDevices.SyncRoot)
                    {
                        ud = udLookup.FirstOrDefault(d =>
                            d.InstanceGuid == md.InstanceGuid && d.IsOnline);
                    }
                    if (ud == null || ud.InputState == null) continue;
                    _activeDevices[md.InstanceGuid] = ud;
                    _baselines[md.InstanceGuid] = ud.InputState.Clone();
                    _isMouseByDevice[md.InstanceGuid] = ud.IsMouse;
                    _axisCandidates[md.InstanceGuid] = new AxisCandidate();
                }
            }

            if (_baselines.Count == 0)
            {
                _freeformCallback = null;
                _activePadIndex = -1;
                _mainVm.SetStatus(Strings.Instance.Status_NoDeviceToRecord, persist: true);
                RecordingTimedOut?.Invoke(this, padIndex);
                return;
            }

            _recordingStartTime = DateTime.UtcNow;
            SnapshotGestureBaseline();
            _waitForRelease = 0;
            _follows = null;
            _letsGo = goesOn;
            NoteRests();
            _wheel = new RecordedWheel(_activeDevices.Values);

            _timer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(PollIntervalMs)
            };
            _timer.Tick += PollTick;
            _timer.Start();
        }

        /// <summary>Ends the recording that runs as its Stop does, and Map
        /// All with it, or its button and the picture would go on showing a
        /// recording it has lost. Every click that starts a recording comes
        /// through here first. What a recording still asks for after a press,
        /// an axis' other direction or a mode's next key, and Map All's next
        /// row go on from the one before and do not.</summary>
        internal void EndRunning()
        {
            for (int i = 0; i < _mainVm.Pads.Count; i++)
            {
                var pad = _mainVm.Pads[i];
                if ((_activeMapping != null && i == _activePadIndex) || pad.IsMapAllActive || !string.IsNullOrEmpty(pad.CurrentRecordingTarget))
                    pad.StopMapAll();
            }
            CancelRecording();
            _rests.Clear();
        }

        /// <summary>A reload made a row's added inputs anew. The recording of
        /// <paramref name="was"/> goes on for <paramref name="now"/>, which
        /// took its place. False when nothing did, or when the recording is
        /// not of that input.</summary>
        internal bool GoOnFor(MappingSourceItem was, MappingSourceItem now)
        {
            if (now == null || _activeExtraSource != was) return false;
            was.IsRecording = false;
            now.IsRecording = true;
            _activeExtraSource = now;
            return true;
        }

        /// <summary>One recorded press for a keyboard control or Opens With
        /// (#566): an input read as pressed or not, the device it is read on
        /// ("" for every controller on the slot), and an optional second input
        /// held with it.</summary>
        public readonly record struct RecordedPress(string Descriptor, string DeviceGuid,
            string AndDescriptor, string AndDeviceGuid);

        /// <summary>Records a press for a keyboard control (#566). Press one
        /// input and let go, or hold one and press a second for a
        /// combination. An axis records the half it was pushed toward, as a
        /// mapping row's button does (<see cref="RecordsAHalf"/>). A
        /// gamepad's buttons, D-pad, sticks and triggers record by position,
        /// the device-free "Gamepad ..." names the keyboard's defaults use,
        /// so a control works on any controller on the slot. Any other
        /// device's input keeps its device. A touchpad gesture records only
        /// when <paramref name="takesGestures"/> is set, for Opens With: the
        /// keyboard holds the touchpad at rest, so a gesture never fires
        /// while it is open. <paramref name="goesOn"/> is
        /// <see cref="StartRecordingFreeform"/>'s.</summary>
        public void StartRecordingPress(int padIndex, Action<RecordedPress> onComplete, bool takesGestures = false, bool goesOn = false)
        {
            if (onComplete == null) return;
            StartRecordingFreeform(padIndex, (_, _) => { }, goesOn: goesOn);
            if (_freeformCallback == null) return;
            _pressMode = true;
            _pressTakesGestures = takesGestures;
            _pressCallback = onComplete;
            _pressFirstRaw = _pressFirst = _pressFirstGuid = null;
            _pressFirstDevice = Guid.Empty;
            _pressFirstSource = null;
        }

        /// <summary>A recorded input in the form a press reads: an axis as the
        /// half pushed toward, with the same rule as a mapping row's button. A
        /// mouse's axis is a half both ways: the whole of it reads half at
        /// rest, which would hold the press.</summary>
        private string PressDescriptor(MapType type, int index, string povDirection, bool axisPositive, Guid device)
        {
            string d = BuildDescriptor(type, index, povDirection);
            if (type != MapType.Axis && type != MapType.Slider) return d;
            bool inverted = !axisPositive;
            bool isMouse = _isMouseByDevice.TryGetValue(device, out bool m) && m;
            bool half = type == MapType.Axis
                && (isMouse || !InputManager.AxisRestsAtZero(d, FindUserDevice(device)));
            return (inverted ? "I" : "") + (half ? "H" : "") + d;
        }

        /// <summary>A gamepad input as its device-free position name, with its
        /// device dropped. A device that places the family its own way (a
        /// Bliss-Box port) and any other device keep the input and the device.</summary>
        private static (string Descriptor, string DeviceGuid) PressInput(string descriptor, Guid device)
        {
            string guid = device == Guid.Empty ? "" : device.ToString().ToLowerInvariant();
            var ud = FindUserDevice(device);
            if (ud == null || ud.CapType != PadForge.Engine.InputDeviceType.Gamepad || ud.ForceRawJoystickMode
                || PadForge.Engine.Common.Mapping.SourceCoercion.GamepadPlacementProvider?.Invoke(guid) != null)
                return (descriptor, guid);
            string clean = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out bool inv, out bool half);
            foreach (var (member, canonical) in PadForge.Engine.Common.Mapping.SourceCoercion.GamepadAliasTable)
                if (string.Equals(canonical, clean, StringComparison.Ordinal))
                    return ((inv ? "I" : "") + (half ? "H" : "") + "Gamepad " + member, "");
            return (descriptor, guid);
        }

        /// <summary>One input of a press recording. The first waits for a
        /// second, against a baseline that holds the first, so only an input
        /// that goes down after it counts. The second ends the recording.</summary>
        private void PressLeg(string descriptor, Guid device)
        {
            if (string.IsNullOrEmpty(descriptor)) return;
            string clean = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out _, out _);
            if (_pressFirstRaw == null)
            {
                _pressFirstRaw = descriptor;
                _pressFirstDevice = device;
                (_pressFirst, _pressFirstGuid) = PressInput(descriptor, device);
                string firstClean = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out bool inv, out bool half);
                _pressFirstSource = new PadForge.Engine.Data.MappingSource { Descriptor = firstClean, Invert = inv, HalfAxis = half };
                foreach (var kv in _activeDevices)
                {
                    var state = kv.Value?.InputState;
                    if (state != null) _baselines[kv.Key] = state.Clone();
                    if (_axisCandidates.TryGetValue(kv.Key, out var ac))
                    {
                        ac.Type = MapType.None;
                        ac.Index = -1;
                        ac.HoldCounter = 0;
                    }
                }
                _recordingStartTime = DateTime.UtcNow;
                return;
            }
            // The first input moving further or coming back is not a second.
            string firstCleanAgain = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(_pressFirstRaw, out _, out _);
            if (device == _pressFirstDevice && string.Equals(clean, firstCleanAgain, StringComparison.Ordinal)) return;
            var (second, secondGuid) = PressInput(descriptor, device);
            FinishPress(second, secondGuid);
        }

        /// <summary>Ends a press recording with the first input and the
        /// second, or the first alone.</summary>
        private void FinishPress(string second, string secondGuid)
        {
            var cb = _pressCallback;
            var result = new RecordedPress(_pressFirst ?? "", _pressFirstGuid ?? "", second ?? "", second == null ? "" : secondGuid ?? "");
            CleanupTimer();
            _freeformCallback = null;
            _activePadIndex = -1;
            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();
            ClearPress();
            cb?.Invoke(result);
        }

        private void ClearPress()
        {
            _pressMode = false;
            _pressTakesGestures = false;
            _pressCallback = null;
            _pressFirstRaw = _pressFirst = _pressFirstGuid = null;
            _pressFirstDevice = Guid.Empty;
            _pressFirstSource = null;
        }

        /// <summary>A press recording's first input, still held: the trigger
        /// read of it on its device, under the keyboard's release level.</summary>
        private bool PressFirstHeld()
        {
            if (!_activeDevices.TryGetValue(_pressFirstDevice, out var ud) || ud?.InputState == null) return false;
            return PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForTriggerTarget(
                ud.InputState, _pressFirstSource, _activePadIndex, ud.InstanceGuidString) > 0.35f;
        }

        /// <summary>Which motion a Motion row records (#475): 0 for any other
        /// recording, 1 for the Motion Gyro row, 2 for the Motion
        /// Accelerometer row. Those rows read only a controller's own motion,
        /// so they record the controller that turns or shakes, never a
        /// button or an axis.</summary>
        private int _motionKind;

        /// <summary>A deliberate twist, about 86 degrees per second, well
        /// above a hand's tremor.</summary>
        internal const float MotionRecordGyroRadPerSec = 1.5f;

        /// <summary>Half a g of change from the reading at the start, a shake
        /// or a quick tilt.</summary>
        internal const float MotionRecordAccelMs2 = 0.5f * 9.80665f;

        /// <summary>True while a button pressure row (discussion #476)
        /// records. It takes an analog input only: a pressure axis, an analog
        /// key, a fader or an axis. A DualShock 3's press reaches the button
        /// sweep before its pressure axis crosses the axis threshold, and a
        /// digital source on a pressure row reads only released or full, the
        /// same as no row at all.</summary>
        private bool _analogOnly;

        private static int MotionKindFor(string target) => target switch
        {
            PadForge.Engine.Data.MappingSetMigrator.MotionGyroTarget => 1,
            PadForge.Engine.Data.MappingSetMigrator.MotionAccelTarget => 2,
            _ => 0,
        };

        private bool AnyActiveDeviceHasMotionSensor()
        {
            foreach (var ud in _activeDevices.Values)
            {
                if (ud == null) continue;
                if (_motionKind == 1 && (ud.HasGyro || ud.HasGyroAux)) return true;
                if (_motionKind == 2 && (ud.HasAccel || ud.HasAccelAux)) return true;
            }
            return false;
        }

        private static float Magnitude(float[] v)
            => v == null || v.Length < 3 ? 0f : MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

        private static float Distance(float[] a, float[] b)
        {
            if (a == null || a.Length < 3) return 0f;
            if (b == null || b.Length < 3) return Magnitude(a);
            float x = a[0] - b[0], y = a[1] - b[1], z = a[2] - b[2];
            return MathF.Sqrt(x * x + y * y + z * z);
        }

        /// <summary>An accelerometer at rest reads 1 g, so one under half a g
        /// has not reported yet: a device that just connected, or a Nunchuk
        /// plugged in after recording started.</summary>
        private static bool HasAccelReading(float[] v) => Magnitude(v) >= MotionRecordAccelMs2;

        /// <summary>True when an accelerometer that had no reading at the
        /// start has one now. Its first reading becomes the reference
        /// instead of counting as a shake.</summary>
        internal static bool AccelReferenceMissing(UserDevice ud, CustomInputState current, CustomInputState baseline)
            => ud != null && current != null
            && ((ud.HasAccel && !HasAccelReading(baseline?.Accel) && HasAccelReading(current.Accel))
                || (ud.HasAccelAux && !HasAccelReading(baseline?.AccelAux) && HasAccelReading(current.AccelAux)));

        /// <summary>The bundled motion source a device's movement records for
        /// the active Motion row, or null while it has not moved enough. The
        /// aux sensor (a pair's left Joy-Con, a Wii Remote's Nunchuk) wins
        /// when it moved more.</summary>
        internal static string DetectMotion(int kind, UserDevice ud, CustomInputState current, CustomInputState baseline)
        {
            if (ud == null || current == null) return null;
            if (kind == 1)
            {
                // The change from the reading at the start, as the
                // accelerometer below: a pad at rest reads its own offset,
                // and a DualShock 3's yaw rests near 2.7 rad/s on PadForge's
                // own path (Ds3DirectService.YawFromWord), past the
                // threshold with nothing turning. Calibration subtracts the
                // offset where the gyro is read, not in the state recorded
                // here.
                float body = ud.HasGyro ? Distance(current.Gyro, baseline?.Gyro) : 0f;
                float aux = ud.HasGyroAux ? Distance(current.GyroAux, baseline?.GyroAux) : 0f;
                if (MathF.Max(body, aux) < MotionRecordGyroRadPerSec) return null;
                return aux > body
                    ? PadForge.Engine.Data.MappingSetMigrator.MotionGyroAuxSourceDescriptor
                    : PadForge.Engine.Data.MappingSetMigrator.MotionGyroSourceDescriptor;
            }
            if (kind == 2)
            {
                float body = ud.HasAccel && HasAccelReading(baseline?.Accel) ? Distance(current.Accel, baseline.Accel) : 0f;
                float aux = ud.HasAccelAux && HasAccelReading(baseline?.AccelAux) ? Distance(current.AccelAux, baseline.AccelAux) : 0f;
                if (MathF.Max(body, aux) < MotionRecordAccelMs2) return null;
                return aux > body
                    ? PadForge.Engine.Data.MappingSetMigrator.MotionAccelAuxSourceDescriptor
                    : PadForge.Engine.Data.MappingSetMigrator.MotionAccelSourceDescriptor;
            }
            return null;
        }

        /// <summary>The one device the next mapping recording listens to,
        /// or empty for every device of the slot. A click on a cell of the
        /// mappings list sets it to the device of the cell's column, so the
        /// input lands under the column that was clicked. The recording
        /// that starts next takes it, and it is empty again after. A
        /// follow-up recording keeps the device of the one before it.</summary>
        internal Guid ListenOnly { get; set; }

        /// <summary>The one device the last mapping recording listened to,
        /// or empty for every device of the slot. A follow-up recording
        /// listens to it again.</summary>
        private Guid _listenedOnly;

        private void StartRecordingInternal(MappingItem mapping,
            MappingSourceItem extraSource, int padIndex,
            bool neutralizeBaseline, bool negRecording, ParamTarget paramTarget, bool followUp)
        {
            Guid only = followUp ? _listenedOnly : ListenOnly;
            ListenOnly = Guid.Empty;
            _listenedOnly = only;
            if (mapping == null)
                return;
            OneRecording.Begin(EndRunning);

            // Cancel any existing recording (MappingItem-based or freeform,
            // matching the freeform starter above: a live freeform session
            // would otherwise leak its started timer and stuck callback).
            if (_activeMapping != null || _freeformCallback != null)
                CancelRecording();

            // The new session's field is set after the cancel, which clears
            // it. Set before, a Ramp, Incremental or Invert On Hold key
            // recorded while another row was recording landed in the
            // source's own descriptor instead.
            _paramTarget = paramTarget;
            _activeMapping = mapping;
            _activeExtraSource = extraSource;
            _activePadIndex = padIndex;
            _negRecording = negRecording;

            // Collect every device assigned to the slot. The first one
            // to fire wins. This is what makes the mapping list a
            // genuinely per-VC view (the device picked in the header
            // doesn't gate which device the user can record from).
            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();

            if (padIndex >= 0 && padIndex < _mainVm.Pads.Count)
            {
                var padVm = _mainVm.Pads[padIndex];
                var seen = new HashSet<Guid>();
                foreach (var md in padVm.MappedDevices)
                {
                    if (md == null || md.InstanceGuid == Guid.Empty) continue;
                    if (only != Guid.Empty && md.InstanceGuid != only) continue;
                    if (!seen.Add(md.InstanceGuid)) continue;
                    var udLookup = SettingsManager.UserDevices?.Items;
                    if (udLookup == null) continue;
                    UserDevice ud;
                    lock (SettingsManager.UserDevices.SyncRoot)
                    {
                        ud = udLookup.FirstOrDefault(d =>
                            d.InstanceGuid == md.InstanceGuid && d.IsOnline);
                    }
                    if (ud == null || ud.InputState == null) continue;
                    _activeDevices[md.InstanceGuid] = ud;
                    _baselines[md.InstanceGuid] = ud.InputState.Clone();
                    _isMouseByDevice[md.InstanceGuid] = ud.IsMouse;
                    _axisCandidates[md.InstanceGuid] = new AxisCandidate();
                }
            }

            if (_baselines.Count == 0)
            {
                _activeMapping = null;
                _activeExtraSource = null;
                string noDevice = Strings.Instance.Status_NoDeviceToRecord;
                _mainVm.SetStatus(noDevice, persist: true);
                RecordingRefused?.Invoke(padIndex, noDevice);
                RecordingTimedOut?.Invoke(this, padIndex);
                return;
            }

            // A Motion row records a controller's own motion (#475). A
            // modifier recorded for one is still a button.
            _motionKind = _paramTarget == ParamTarget.None ? MotionKindFor(mapping.TargetSettingName) : 0;
            // A pressure row records an analog input. Its modifiers and
            // Up and Down params are still buttons.
            _analogOnly = _paramTarget == ParamTarget.None
                && PadForge.Engine.Data.MappingSetMigrator.IsPressureTarget(mapping.TargetSettingName);
            if (_motionKind != 0 && !AnyActiveDeviceHasMotionSensor())
            {
                _motionKind = 0;
                _activeMapping = null;
                _activeExtraSource = null;
                _activeDevices.Clear();
                _baselines.Clear();
                _isMouseByDevice.Clear();
                _axisCandidates.Clear();
                string noSensor = string.Format(Strings.Instance.Status_NoMotionSensorToRecord_Format, mapping.TargetLabel);
                _mainVm.SetStatus(noSensor, persist: true);
                RecordingRefused?.Invoke(padIndex, noSensor);
                RecordingTimedOut?.Invoke(this, padIndex);
                return;
            }

            _recordingStartTime = DateTime.UtcNow;
            SnapshotGestureBaseline();

            // The other half of an axis waits for the press that ended the
            // first to be let go. A press moves more than its button: the
            // button's pressure, or a second button farther down a trigger.
            _waitForRelease = neutralizeBaseline ? ReleaseLooks : 0;
            _follows = followUp ? _ended : null;
            bool mapAll = _mainVm.Pads[padIndex].IsMapAllActive;
            _letsGo = followUp || mapAll;
            if (mapAll) NoteRests();
            else _rests.Clear();
            // A motion row hears no key, and a pressure row those of an analog
            // keyboard alone.
            _wheel = new RecordedWheel(_activeDevices.Values, device => _motionKind == 0
                && (!_analogOnly || device.CapType == PadForge.Engine.InputDeviceType.AnalogKeyboard));

            _knobs.Clear();

            // Mark the recording target.
            if (extraSource != null)
                extraSource.IsRecording = true;
            else
                mapping.IsRecording = true;

            _timer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(PollIntervalMs)
            };
            _timer.Tick += PollTick;
            _timer.Start();

            // Prompt persists through the decay sweep: every session ends in
            // a recorded / canceled / timed-out write, so it cannot burn in.
            // The second press of an axis has its own, with the direction it
            // is for, which stands already.
            if (!followUp)
                _mainVm.SetStatus(string.Format(_motionKind != 0
                    ? Strings.Instance.Status_RecordingMotionPrompt_Format
                    : Strings.Instance.Status_RecordingPrompt_Format, mapping.TargetLabel), persist: true);
        }

        /// <summary>
        /// Cancels the active recording without assigning a source.
        /// </summary>
        public void CancelRecording()
        {
            // Cancel covers both MappingItem-bound and freeform sessions.
            // Bail when neither is active.
            if (_activeMapping == null && _freeformCallback == null)
                return;

            if (_activeExtraSource != null) _activeExtraSource.IsRecording = false;
            else if (_activeMapping != null) _activeMapping.IsRecording = false;
            bool droppedCallback = _freeformCallback != null;
            CleanupTimer();

            _activeMapping = null;
            _activeExtraSource = null;
            _freeformCallback = null;
            _activePadIndex = -1;
            _paramTarget = ParamTarget.None;
            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();
            ClearPress();

            _mainVm.StatusText = Strings.Instance.Status_RecordingCanceled;
            if (droppedCallback) RecordingCanceled?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Poll tick (30Hz, UI thread)
        // ─────────────────────────────────────────────

        /// <summary>Snapshots every active device's currently-fired
        /// gestures across all slots into <see cref="_gestureBaseline"/>.
        /// Called when a recording session (re)establishes its baselines.
        /// The gesture contexts live on the engine's InputManager, keyed
        /// (slot, deviceGuid, padIdx); the fired keys already carry the
        /// pad index ("Touchpad 0 TouchLeft") so slot + guid + key is a
        /// unique composite.</summary>
        private void SnapshotGestureBaseline()
        {
            _gestureBaseline.Clear();
            _gestureNonSpotByDevice.Clear();
            _gestureSpotByDevice.Clear();
            var mgr = Views.PadPage.InputService?.Engine;
            if (mgr == null) return;
            try
            {
                foreach (var kv in mgr.GestureContexts)
                {
                    if (!_activeDevices.ContainsKey(kv.Key.Item2)) continue;
                    foreach (var fired in kv.Value.FiredGesturesThisFrame)
                        _gestureBaseline.Add($"{kv.Key.Item1}|{kv.Key.Item2}|{fired}");
                }
            }
            catch
            {
                // The fired sets mutate on the polling thread. A torn
                // enumeration here only costs baseline entries, and a
                // missing baseline entry errs toward recording, which
                // the next tick's detection re-validates anyway.
            }
        }

        /// <summary>Collects rising-edge gesture fires for this device
        /// into the candidate pair, then returns the winning descriptor
        /// once the touch session ends (no active fingers left on any of
        /// the device's pads), or null while the session is still live.
        /// Scoped to the recording's slot: the recognizer gates per
        /// (slot, device, pad), so a gesture enabled only on ANOTHER
        /// slot must not record here (its descriptor would be dead on
        /// this slot's rows). Waiting for lift lets a swipe / tap /
        /// shape key (which only appears at the lift transition) beat
        /// the touch spot that fired the instant the finger landed.
        /// Cross-thread enumeration of the polling thread's fired sets
        /// is guarded: a torn read skips this tick and retries 33 ms
        /// later.</summary>
        private string DetectNewGestureFire(Guid deviceGuid)
        {
            var mgr = Views.PadPage.InputService?.Engine;
            if (mgr == null) return null;
            bool anyActiveFingers = false;
            try
            {
                foreach (var kv in mgr.GestureContexts)
                {
                    if (kv.Key.Item2 != deviceGuid) continue;
                    if (_activePadIndex >= 0 && kv.Key.Item1 != _activePadIndex) continue;
                    if (kv.Value.ActiveFingerCount > 0) anyActiveFingers = true;

                    // Self-healing baseline: a baseline entry whose key is
                    // no longer in the fired set has finished its latch
                    // window, so a LATER fire of the same gesture is a
                    // genuine rising edge. Without this, a one-shot key
                    // still latched when the session started (the
                    // automatic bipolar follow-up recording lands inside
                    // the cooldown window) would be unrecordable for the
                    // whole session. Scoped to THIS context's pad: the
                    // fired keys carry their pad index ("Touchpad 1 ..."),
                    // and pad 0's context must not clear pad 1's baseline
                    // (pad 1's keys are never in pad 0's fired set, so an
                    // unscoped sweep would strip the resting-finger
                    // protection on every other pad of the device).
                    string pfx = $"{kv.Key.Item1}|{kv.Key.Item2}|";
                    string padToken = $"Touchpad {kv.Key.Item3} ";
                    _gestureBaseline.RemoveWhere(c =>
                        c.StartsWith(pfx, StringComparison.Ordinal)
                        && c.AsSpan(pfx.Length).StartsWith(padToken)
                        && !kv.Value.FiredGesturesThisFrame.Contains(c.Substring(pfx.Length)));

                    foreach (var fired in kv.Value.FiredGesturesThisFrame)
                    {
                        if (_gestureBaseline.Contains($"{pfx}{fired}"))
                            continue;
                        if (IsTouchSpotKey(fired))
                            _gestureSpotByDevice[deviceGuid] = fired;   // last spot held wins
                        else if (!_gestureNonSpotByDevice.ContainsKey(deviceGuid))
                            _gestureNonSpotByDevice[deviceGuid] = fired;
                    }
                }
            }
            catch
            {
                // Torn enumeration: retry next tick.
                return null;
            }

            if (anyActiveFingers) return null;
            _gestureNonSpotByDevice.TryGetValue(deviceGuid, out var nonSpot);
            _gestureSpotByDevice.TryGetValue(deviceGuid, out var spot);
            string winner = nonSpot ?? spot;
            if (winner != null)
            {
                _gestureNonSpotByDevice.Remove(deviceGuid);
                _gestureSpotByDevice.Remove(deviceGuid);
            }
            return winner;
        }

        /// <summary>Whether a device holds a button, a hat, a note or an
        /// analog key that was up in <paramref name="before"/>.</summary>
        private static bool HoldsAPress(CustomInputState now, CustomInputState before)
        {
            for (int i = 0; i < CustomInputState.MaxButtons; i++)
                if (now.Buttons[i] && before?.Buttons[i] != true) return true;
            for (int i = 0; i < CustomInputState.MaxPovs; i++)
                if (now.Povs[i] >= 0 && (before == null || before.Povs[i] < 0)) return true;
            if (now.Midi?.Notes is { } notes)
                for (int i = 0; i < notes.Length; i++)
                    if (notes[i] && before?.Midi?.Notes[i] != true) return true;
            if (now.AnalogKeys is { } keys)
                for (int i = 0; i < keys.Count; i++)
                    if (keys.Depths[i] >= AnalogKeyRecordDepth
                        && !(before?.AnalogKeys?.Get(keys.Codes[i]) >= AnalogKeyRecordDepth)) return true;
            return false;
        }

        /// <summary>Takes what is up now out of a recording's baseline, so
        /// that its next press counts.</summary>
        internal static void LetGo(CustomInputState baseline, CustomInputState now)
        {
            for (int i = 0; i < CustomInputState.MaxButtons; i++) baseline.Buttons[i] &= now.Buttons[i];
            for (int i = 0; i < CustomInputState.MaxPovs; i++)
                if (now.Povs[i] < 0) baseline.Povs[i] = -1;
            if (baseline.Midi?.Notes is { } notes && now.Midi?.Notes is { } playing)
                for (int i = 0; i < notes.Length; i++) notes[i] &= playing[i];
            if (baseline.AnalogKeys is { } keys)
                for (int i = keys.Count - 1; i >= 0; i--)
                    if (!(now.AnalogKeys?.Get(keys.Codes[i]) >= AnalogKeyRecordDepth)) keys.Remove(keys.Codes[i]);
        }

        /// <summary>Takes the way back of what was held as a recording began
        /// out of its baseline. An axis, a slider or a pitch wheel that began
        /// away from <paramref name="rest"/> takes its baseline along until it
        /// is back there, so that its next press counts. Pushed on to the
        /// other side of its rest, it is pressed there.</summary>
        internal static void GoAlong(CustomInputState baseline, CustomInputState now, CustomInputState rest)
        {
            for (int i = 0; i < CustomInputState.MaxAxis; i++)
                baseline.Axis[i] = Along(baseline.Axis[i], now.Axis[i], rest.Axis[i], AxisThreshold);
            for (int i = 0; i < CustomInputState.MaxSliders; i++)
                baseline.Sliders[i] = Along(baseline.Sliders[i], now.Sliders[i], rest.Sliders[i], AxisThreshold);
            if (baseline.Midi != null && now.Midi != null)
                baseline.Midi.PitchBend = Along(baseline.Midi.PitchBend, now.Midi.PitchBend,
                    rest.Midi?.PitchBend ?? MidiInputState.PitchBendCenter, MidiPitchThreshold);
        }

        private static int Along(int baseline, int now, int rest, int threshold)
        {
            int began = baseline - rest, away = now - rest;
            if (Math.Abs(began) <= threshold) return baseline;
            return Math.Abs(away) > threshold && Math.Sign(away) == Math.Sign(began) ? now : rest;
        }

        /// <summary>The input whose MIDI controller a device's recording does
        /// not take again: what ended the recording before a follow-up, and
        /// the whole controller that a press recording has as its first
        /// input.</summary>
        private string TakenBefore(Guid device)
            => _pressFirstRaw != null
                ? device == _pressFirstDevice ? string.Join(' ', _pressFirstRaw.Split(' ').Take(3)) : null
                : device == _follows?.Device ? _follows.Input : null;

        /// <summary>What a click works this recording on: the row, the source
        /// added to it, the control of the on-screen keyboard and the menu it
        /// is in, the controller with its picture, its list and Map All, and
        /// the layer dialog, which shows the recorder itself.</summary>
        private object[] WorkedBy()
        {
            var pad = _activePadIndex >= 0 && _activePadIndex < _mainVm.Pads.Count ? _mainVm.Pads[_activePadIndex] : null;
            return new object[] { _activeMapping, _activeExtraSource, pad, pad?.SelectedMenu, pad?.SelectedMenu?.RecordingKeyboardRow, this };
        }

        /// <summary>
        /// Called ~30 times per second while recording. Compares current state
        /// against the baseline to detect which input changed.
        /// </summary>
        private void PollTick(object sender, EventArgs e)
        {
            // Allow either a MappingItem-bound session or a freeform one.
            // Bail when neither is active or no device baselines were
            // captured at start (defensive — the start path bails first).
            if ((_activeMapping == null && _freeformCallback == null) || _baselines.Count == 0)
            {
                CancelRecording();
                return;
            }

            // A press recording (#566) whose first input was let go ends with
            // that input alone, and one that waited out the timeout for a
            // second keeps the first rather than nothing.
            if (_pressMode && _pressFirstRaw != null
                && (!PressFirstHeld() || (DateTime.UtcNow - _recordingStartTime).TotalSeconds >= TimeoutSeconds))
            {
                FinishPress(null, null);
                return;
            }

            // Check timeout.
            if ((DateTime.UtcNow - _recordingStartTime).TotalSeconds >= TimeoutSeconds)
            {
                string label = _activeMapping?.TargetLabel ?? "";
                int slot = _activePadIndex;
                CancelRecording();
                RecordingTimedOut?.Invoke(this, slot);
                if (!string.IsNullOrEmpty(label))
                    _mainVm.StatusText = string.Format(Strings.Instance.Status_RecordingTimedOut_Format, label);
                return;
            }

            // Iterate every active device. The first to fire a button /
            // POV / axis change wins. Snapshot keys to avoid mutation
            // during enumeration when CancelRecording is called from
            // CompleteRecording.
            var deviceGuids = new List<Guid>(_baselines.Keys);
            // Does any device still hold something this tick? The exit below
            // used to fire after the first tick no matter what, so a device
            // held when recording started left wait-for-release mode with
            // its input still down and was captured immediately, which is
            // the one thing the mode exists to prevent.
            bool anyDeviceStillHeld = false;
            foreach (var dg in deviceGuids)
            {
                if (!_activeDevices.TryGetValue(dg, out var ud)) continue;
                if (ud?.InputState == null) continue;
                if (!_baselines.TryGetValue(dg, out var baseline)) continue;
                var current = ud.InputState.Clone();
                if (current == null) continue;

                // A Motion row (#475) records the controller that turns or
                // shakes, and nothing else.
                if (_motionKind != 0)
                {
                    string motion = DetectMotion(_motionKind, ud, current, baseline);
                    if (motion != null)
                    {
                        _motionKind = 0;
                        CompleteRecordingWithDescriptor(motion, dg);
                        return;
                    }
                    if (_motionKind == 2 && AccelReferenceMissing(ud, current, baseline))
                        _baselines[dg] = current;
                    continue;
                }

                CustomInputState begunWith = null;
                _follows?.Held.TryGetValue(dg, out begunWith);
                // What ended the recording before is not its second half too.
                bool Again(string input) => _follows != null && _follows.Device == dg && _follows.Input == input;
                // A press that outlasted the wait below, until the look that
                // finds it let go.
                bool outlasted = _follows != null && HoldsAPress(baseline, begunWith);

                // ── Wait-for-release phase: skip detection until the press is let go ──
                if (_waitForRelease > 0)
                {
                    if (_waitForRelease > 1 && HoldsAPress(current, begunWith)) { anyDeviceStillHeld = true; continue; }

                    // Everything released — capture fresh baseline and reset axis tracking.
                    _baselines[dg] = current;
                    if (_axisCandidates.TryGetValue(dg, out var ac0))
                    {
                        ac0.Type = MapType.None;
                        ac0.Index = -1;
                        ac0.HoldCounter = 0;
                    }
                    continue;
                }
                if (_letsGo) LetGo(baseline, current);
                if (_rests.TryGetValue(dg, out var resting)) GoAlong(baseline, current, resting.State);
                if (ud.IsMouse) RecordedClick.TakeOut(ud, baseline.Buttons, current.Buttons, WorkedBy());

                // ── Touchpad click rides Buttons[16] (FirstPadClicked: a
                //     program's device whose button 16 is its own keeps it on
                //     the pad alone). Record it with the
                //     canonical "Touchpad 0 Click" descriptor so the user
                //     sees the touchpad-friendly name instead of "Button 16".
                //     Checked before the generic Buttons[] sweep so the
                //     descriptor wins. Gated on the device actually having a
                //     touchpad: consumer button 16 is Eject and an NFC tag
                //     can land on slot 16, and neither should record as a
                //     touchpad click (audit M2). ──
                bool hasTouchpad = ud.HasTouchpad;
                // A pressure row skips every button-class capture below
                // (see _analogOnly), so its press records the analog read.
                bool digital = !_analogOnly;
                if (digital && hasTouchpad && current.FirstPadClicked && !baseline.FirstPadClicked && !Again("Touchpad 0 Click"))
                {
                    CompleteRecordingWithDescriptor("Touchpad 0 Click", dg);
                    return;
                }

                // ── Voice phrase pulses (#317) ride Buttons[base+] on a
                //     microphone-bearing pad. Record the canonical "Voice
                //     Phrase N" descriptor so the picker shows the phrase
                //     entry instead of raw "Button 200" (which no dropdown
                //     item matches). A recognition stamps the Any slot AND
                //     the phrase's own slot in the same tick, and the
                //     generic sweep below would land on the Any slot first
                //     (lowest index), so every phrase would record as "any".
                //     So scan the whole range and keep the most specific
                //     rising slot: the spoken phrase beats Any Voice Phrase. ──
                if (digital && ud.HasVoicePhrases)
                {
                    int vBase = PadForge.Engine.Common.Mapping.SourceCoercion.VoicePhraseButtonBase;
                    int bestVoice = -1;
                    for (int i = vBase; i < CustomInputState.MaxButtons; i++)
                        if (current.Buttons[i] && !baseline.Buttons[i])
                            bestVoice = i;
                    string phrase = bestVoice < 0 ? null : PadForge.Engine.Common.Mapping.SourceCoercion
                        .VoicePhraseDescriptorForButton(bestVoice - vBase);
                    if (phrase != null && !Again(phrase))
                    {
                        CompleteRecordingWithDescriptor(phrase, dg);
                        return;
                    }
                }

                // ── Standalone microphone rows (#317): phrases are raw
                //     named buttons here (0 = Any Phrase, N = the phrase),
                //     the canonical lane-A form, and a recognition stamps
                //     Any and the phrase together. The generic sweep would
                //     record Any (index 0) every time; prefer the specific
                //     phrase button. ──
                // The Twitch Chat row holds Any Command (0) with the word's
                // own button the same way (#555), and an NFC reader Any NFC
                // Tag with the tag's.
                if (digital && ud.CapType is PadForge.Engine.InputDeviceType.Microphone
                                or PadForge.Engine.InputDeviceType.TwitchChat
                                or PadForge.Engine.InputDeviceType.Nfc)
                {
                    int bestMic = -1;
                    for (int i = 0; i < CustomInputState.MaxButtons; i++)
                        if (current.Buttons[i] && !baseline.Buttons[i])
                            bestMic = i;
                    if (bestMic >= 0)
                    {
                        if (Again("Button " + bestMic)) continue;
                        CompleteRecording(MapType.Button, bestMic, null, axisPositive: false, winningDevice: dg);
                        return;
                    }
                }

                // ── Check buttons first (instant detection). Skip index 16
                //     on touchpad devices: handled above as "Touchpad 0
                //     Click" so the recorder never reports the touchpad as
                //     raw "Button 16". Skip the voice range on phrase-bearing
                //     pads: handled above as "Voice Phrase N". ──
                for (int i = 0; digital && i < CustomInputState.MaxButtons; i++)
                {
                    if (i == 16 && hasTouchpad) continue;
                    if (ud.HasVoicePhrases
                        && i >= PadForge.Engine.Common.Mapping.SourceCoercion.VoicePhraseButtonBase)
                        break;
                    if (current.Buttons[i] && !baseline.Buttons[i] && !Again("Button " + i))
                    {
                        CompleteRecording(MapType.Button, i, null, axisPositive: false, winningDevice: dg);
                        return;
                    }
                }

                // ── Check POV hats ──
                for (int i = 0; digital && i < CustomInputState.MaxPovs; i++)
                {
                    if (baseline.Povs[i] < 0 && current.Povs[i] >= 0)
                    {
                        // Grip (#392): record the direction in the held frame,
                        // the same frame the row will read it in, so a press
                        // that points up on a sideways remote records as Up.
                        string direction = CentidegreesToDirection(
                            PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                                dg.ToString(), _activePadIndex, current.Povs[i]));
                        if (Again($"POV {i} {direction}")) continue;
                        CompleteRecording(MapType.POV, i, direction, axisPositive: false, winningDevice: dg);
                        return;
                    }
                }

                // ── Analog keys (#468): the key that crossed the recording
                //     depth since the baseline, the deepest when several
                //     did. They live on their own sub-state, so the button
                //     sweep above never sees them. Above the param gate on
                //     purpose: a param reads an analog key at half press
                //     (SourceCoercion.ReadHardwareBoolDescriptor), so it can
                //     hold one. ──
                if (current.AnalogKeys != null)
                {
                    int bestCode = 0;
                    float bestDepth = AnalogKeyRecordDepth;
                    var keys = current.AnalogKeys;
                    for (int i = 0; i < keys.Count; i++)
                    {
                        float depth = keys.Depths[i];
                        if (depth < bestDepth) continue;
                        float before = baseline.AnalogKeys?.Get(keys.Codes[i]) ?? 0f;
                        if (before >= AnalogKeyRecordDepth
                            || Again(PadForge.Engine.Common.Mapping.SourceCoercion.AnalogKeyDescriptor(keys.Codes[i]))) continue;
                        bestDepth = depth;
                        bestCode = keys.Codes[i];
                    }
                    if (bestCode != 0)
                    {
                        CompleteRecordingWithDescriptor(
                            PadForge.Engine.Common.Mapping.SourceCoercion.AnalogKeyDescriptor(bestCode), dg);
                        return;
                    }
                }

                // ── Touchpad gestures: rising edge vs the recording
                //     baseline. Only gestures the user has ENABLED on the
                //     Touchpad group ever land in the fired set, so this
                //     detects exactly the descriptors the mapping picker
                //     offers. Checked after buttons / POVs so a deliberate
                //     press wins the tick over an incidental touch. ──
                if (digital && (!_pressMode || _pressTakesGestures) && (hasTouchpad || ud.IsTouchpad))
                {
                    string gestureDesc = DetectNewGestureFire(dg);
                    if (gestureDesc != null && !Again(gestureDesc))
                    {
                        CompleteRecordingWithDescriptor(gestureDesc, dg);
                        return;
                    }
                }

                // ── MIDI notes (button-class, instant rising edge) ──
                // Above the param gate below: a note, an encoder detent and a
                // CC are on/off inputs ReadButtonLikeBool reads
                // (SourceCoercion.ReadHardwareBoolDescriptor), so an Up, Down
                // or modifier recording takes them.
                // MIDI input lives in the Midi sub-state, not Buttons[]/Axis[],
                // so the sweeps above never see it. A MIDI device that hadn't
                // sent anything at record start has a null baseline.Midi; adopt
                // the current state as the reference and detect from the next
                // tick so a resting note/CC doesn't false-trigger.
                if (current.Midi != null)
                {
                    if (baseline.Midi == null)
                    {
                        baseline.Midi = current.Midi.Clone();
                    }
                    else
                    {
                        bool noteFired = false;
                        for (int i = 0; digital && i < current.Midi.Notes.Length; i++)
                        {
                            if (current.Midi.Notes[i] && !baseline.Midi.Notes[i] && !Again($"Midi Note {i}"))
                            {
                                CompleteRecordingWithDescriptor($"Midi Note {i}", dg);
                                noteFired = true;
                                break;
                            }
                        }
                        if (noteFired) return;
                    }
                }

                // ── MIDI CC / pitch bend (axis-class, threshold) ──
                // Before the param gate and the generic axis sweep. A CC is an
                // on/off input as well: pedals and control-surface buttons send
                // one, and a key reads it as held from 64. Pitch bend is a wheel
                // with no off position, so a param never records it.
                // baseline.Midi is non-null here (established in the notes
                // block above).
                if (current.Midi != null && baseline.Midi != null)
                {
                    // An endless knob's step (button-class) or a controller
                    // that moved, told apart over the ticks.
                    if (!_knobs.TryGetValue(dg, out var knobs) || knobs.Baseline != baseline.Midi)
                        _knobs[dg] = knobs = new RecordedKnobs(baseline.Midi, TakenBefore(dg), resting.State?.Midi, resting.Knobs);
                    string turned = knobs.Look(current.Midi, digital);
                    if (turned != null)
                    {
                        CompleteRecordingWithDescriptor(turned, dg);
                        return;
                    }
                    if (_paramTarget == ParamTarget.None
                        && Math.Abs(current.Midi.PitchBend - baseline.Midi.PitchBend) > MidiPitchThreshold)
                    {
                        CompleteRecordingWithDescriptor("Midi Pitch Bend", dg);
                        return;
                    }
                }

                // An Up or Down key captures what SourceKindRuntime.ReadKey can
                // actually read: the on/off inputs above, and nothing analog.
                // An axis capture would land in ParamUp / ParamDown as
                // "Axis N" and silently do nothing, which is the "I have to
                // record 3-4 times before it works" symptom (early tries get
                // captured by stick drift on whichever axis crosses the
                // detection threshold first, and later tries hit the real
                // button). A stick or touchpad ring is a key too, and it is
                // picked from the list on every row: a recording sees a push
                // to the rim as its axis. The modifier of Invert on Hold takes
                // the full read of a button's row, so it records an axis as
                // that row does.
                if (_paramTarget is ParamTarget.Up or ParamTarget.Down) continue;

                // A press moves axes of its own, a button's pressure or the
                // trigger the button sits on. A follow-up takes no axis of a
                // device while it holds one. The axes of a press that
                // outlasted the wait are at rest once it is let go, and until
                // then the baseline goes with them.
                if (outlasted || (_follows != null && HoldsAPress(current, begunWith)))
                {
                    if (outlasted)
                    {
                        current.Axis.CopyTo(baseline.Axis, 0);
                        current.Sliders.CopyTo(baseline.Sliders, 0);
                    }
                    _axisCandidates.Remove(dg);
                    continue;
                }

                // ── Check axes (requires hold confirmation) ──
                int bestAxisIndex = -1;
                MapType bestAxisType = MapType.None;
                int bestAxisDelta = 0;
                int bestAxisSignedDelta = 0;
                bool isMouse = _isMouseByDevice.TryGetValue(dg, out var m) && m;

                for (int i = 0; i < CustomInputState.MaxAxis; i++)
                {
                    // The hand on the mouse moves the pointer all the time, and
                    // that way holds no modifier.
                    if (isMouse && i < RecordedWheel.Axis && _paramTarget != ParamTarget.None) continue;
                    bool wheel = isMouse && i == RecordedWheel.Axis;
                    int signedDelta = wheel ? _wheel.Take(dg, current) : current.Axis[i] - baseline.Axis[i];
                    int delta = Math.Abs(signedDelta);
                    int threshold = wheel ? RecordedWheel.Threshold : AxisThreshold;
                    if (delta > threshold && delta > bestAxisDelta && !Again("Axis " + i))
                    {
                        bestAxisDelta = delta;
                        bestAxisIndex = i;
                        bestAxisType = MapType.Axis;
                        bestAxisSignedDelta = signedDelta;
                    }
                }

                for (int i = 0; i < CustomInputState.MaxSliders; i++)
                {
                    int signedDelta = current.Sliders[i] - baseline.Sliders[i];
                    int delta = Math.Abs(signedDelta);
                    if (delta > AxisThreshold && delta > bestAxisDelta && !Again("Slider " + i))
                    {
                        bestAxisDelta = delta;
                        bestAxisIndex = i;
                        bestAxisType = MapType.Slider;
                        bestAxisSignedDelta = signedDelta;
                    }
                }

                if (!_axisCandidates.TryGetValue(dg, out var ac))
                {
                    ac = new AxisCandidate();
                    _axisCandidates[dg] = ac;
                }

                if (bestAxisIndex >= 0)
                {
                    if (isMouse)
                    {
                        CompleteRecording(bestAxisType, bestAxisIndex, null,
                            bestAxisSignedDelta > 0, winningDevice: dg);
                        return;
                    }
                    if (bestAxisType == ac.Type && bestAxisIndex == ac.Index)
                    {
                        ac.HoldCounter++;
                        if (ac.HoldCounter >= AxisHoldCycles)
                        {
                            CompleteRecording(bestAxisType, bestAxisIndex, null, ac.Positive, winningDevice: dg);
                            return;
                        }
                    }
                    else
                    {
                        ac.Type = bestAxisType;
                        ac.Index = bestAxisIndex;
                        ac.Positive = bestAxisSignedDelta > 0;
                        ac.HoldCounter = 1;
                    }
                }
                else
                {
                    ac.Type = MapType.None;
                    ac.Index = -1;
                    ac.HoldCounter = 0;
                }
            }

            // After processing all devices, exit wait-for-release mode
            // once every device has cleared.
            if (_waitForRelease > 0)
                _waitForRelease = anyDeviceStillHeld ? _waitForRelease - 1 : 0;
        }

        // ─────────────────────────────────────────────
        //  Complete recording
        // ─────────────────────────────────────────────

        /// <summary>
        /// Completes the recording by building the descriptor string and
        /// assigning it to the active mapping item.
        /// </summary>
        /// <param name="type">The input type detected.</param>
        /// <param name="index">The zero-based index within the type.</param>
        /// <param name="povDirection">For POV: the direction string ("Up", "Down", etc.).</param>
        /// <param name="axisPositive">For axes: true if the raw value increased (positive delta).</param>
        private void CompleteRecording(MapType type, int index, string povDirection,
            bool axisPositive = false, Guid winningDevice = default)
        {
            // Freeform shortcut: deliver (deviceGuid, descriptor) to the
            // callback and tear down. Doesn't touch MappingItem state.
            if (_freeformCallback != null && _activeMapping == null)
            {
                if (_pressMode)
                {
                    PressLeg(PressDescriptor(type, index, povDirection, axisPositive, winningDevice), winningDevice);
                    return;
                }
                var fb = _freeformCallback;
                string fbDesc = _freeformAsPress
                    ? PressDescriptor(type, index, povDirection, axisPositive, winningDevice)
                    : BuildDescriptor(type, index, povDirection);
                string fbGuid = winningDevice == Guid.Empty
                    ? "" : winningDevice.ToString().ToLowerInvariant();
                CleanupTimer();
                _freeformCallback = null;
                _activePadIndex = -1;
                _activeDevices.Clear();
                _baselines.Clear();
                _isMouseByDevice.Clear();
                _axisCandidates.Clear();
                fb(fbGuid, fbDesc);
                return;
            }

            if (_activeMapping == null)
                return;

            // Build the descriptor string.
            string descriptor = BuildDescriptor(type, index, povDirection);
            _ended = new Ending(descriptor, winningDevice, new(_baselines));

            // Snapshot recording target before cleanup.
            var mapping = _activeMapping;
            var extraSource = _activeExtraSource;
            // Capture _negRecording before cleanup. It tells us the recording
            // was started for a NEGATIVE-direction quadrant of a bipolar axis
            // (left / up). For a button source that means "this press should
            // drive the axis to -1", which we encode as Invert=true below.
            // (For axis sources, ShouldAutoInvert already folds _negRecording
            // into shouldInvert.)
            bool negRec = _negRecording;
            var paramTarget = _paramTarget;
            int slot = _activePadIndex;
            // The modifier of Invert on Hold keeps the half of an axis that was
            // pushed before the axis' own name.
            string key = paramTarget == ParamTarget.Modifier
                ? PressDescriptor(type, index, povDirection, axisPositive, winningDevice) : descriptor;

            // Stop recording.
            if (extraSource != null) extraSource.IsRecording = false;
            else mapping.IsRecording = false;
            CleanupTimer();
            _activeMapping = null;
            _activeExtraSource = null;
            _activePadIndex = -1;
            _paramTarget = ParamTarget.None;
            // Capture before the clears below, alongside the other state
            // this method reads after teardown. The two #200 half-axis
            // decisions further down queried _isMouseByDevice AFTER it was
            // emptied, so TryGetValue always missed and the negative-half
            // (IH) form never fired: an inverted mouse relative axis on a
            // button-like target kept emitting the bare Invert form, which
            // reads pressed at rest.
            bool winningIsMouse = _isMouseByDevice.TryGetValue(winningDevice, out bool winMouse) && winMouse;
            UserDevice winningUserDevice = FindUserDevice(winningDevice);

            // A mouse moved sideways onto a virtual wheel's steering axis is
            // mouse steering (#600): the row takes the mouse's travel, held
            // as the wheel's position, where the mouse's speed would let the
            // wheel spring back the moment the hand stops. Every other row,
            // and every other axis of the mouse, records as it did. A key of
            // a mode (Up, Down, a modifier) is no axis of the row.
            if (winningIsMouse && type == MapType.Axis && index == 0 && paramTarget == ParamTarget.None
                && IsVirtualWheelSteeringRow(mapping))
                descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelXDescriptor;

            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();

            // Auto-detect inversion for axis/slider recordings.
            bool shouldInvert = false;
            if (type == MapType.Axis || type == MapType.Slider)
                shouldInvert = ShouldAutoInvert(mapping, axisPositive, negRec);

            // An axis drives a row with two directions both ways, and so does
            // a slider over its travel. Motion Pitch, Yaw and Roll read a
            // slider or a gamepad's trigger from rest, one way
            // (InputManager.SourceRestsAtZero), so it is one half of a pair
            // there.
            bool oneWay = mapping.IsMotionAxisRow && InputManager.AxisRestsAtZero(descriptor, winningUserDevice);
            bool whole = !oneWay && (type == MapType.Axis || (type == MapType.Slider && mapping.HasNegDirection));

            string finalDescriptor;
            // Device the input fired on. Empty only if no device was ever
            // collected (handled earlier — recording would have aborted), so
            // in practice this is always a real GUID. THIS, and not whatever device the
            // header has picked, is the device the mapping
            // gets attached to. Do not let any caller override it with the
            // device picked in the header (that was a regression, see the
            // comment in MainWindow.RecordingCompleted).
            string winningGuidStr = winningDevice == Guid.Empty
                ? "" : winningDevice.ToString().ToLowerInvariant();

            if (extraSource != null && paramTarget != ParamTarget.None)
            {
                // ── Recording targeted a Param button on an ExtraSource ──
                // The key lands with the device it fired on, which is the
                // controller it reads. The source's Descriptor and Invert
                // stay as they are. Stamping the winning device on the
                // source itself moved its other keys to that device, so a
                // Down key recorded on a second controller made the Up key
                // read there too. The source follows the keys its kind
                // reads, an Incremental or Ramp source its Up and Down keys
                // and an Invert on Hold source its modifier
                // (MappingSourceItem.FollowKeysDevice).
                extraSource.SetParamKey(ToRecordTarget(paramTarget), key, winningGuidStr);
                finalDescriptor = key;
                _mainVm.StatusText = string.Format(
                    Strings.Instance.Status_Recorded_Format, mapping.TargetLabel, finalDescriptor);
                RecordingCompleted?.Invoke(this, new RecordingResult
                {
                    PadIndex = slot,
                    Mapping = mapping,
                    ExtraSource = extraSource,
                    Descriptor = finalDescriptor,
                    Type = type,
                    IsParamRecording = true,
                });
                return;
            }

            if (extraSource != null)
            {
                // ── Recording targeted an EXTRA source (multi-source row) ──
                // Write Descriptor (un-prefixed) + Invert/HalfAxis as the
                // schema's separate per-source fields, plus the winning
                // DeviceGuid (cross-device extras are first-class — a keyboard
                // key extra-source on a stick axis legitimately stores the
                // keyboard's GUID here).
                bool pressNegative = PressPushesNegative(mapping, extraSource, negRec);
                extraSource.DeviceGuid = winningGuidStr;
                if (!string.IsNullOrEmpty(winningGuidStr))
                    extraSource.DeviceLabel = ResolveDeviceLabel(winningDevice);
                extraSource.Descriptor = descriptor;
                if (type == MapType.Axis || type == MapType.Slider)
                {
                    extraSource.Invert = shouldInvert;
                    // Same half rule as the primary path.
                    extraSource.HalfAxis = RecordsAHalf(mapping, descriptor, type,
                        winningUserDevice, winningIsMouse, shouldInvert, extraSource.Kind);
                    if (extraSource.HalfAxis && winningIsMouse && index == RecordedWheel.Axis && extraSource.DeadZone == 50
                        && ReadsAsAPress(mapping, extraSource.Kind))
                        extraSource.DeadZone = RecordedWheel.Percent;
                }
                else
                {
                    // A discrete button (or POV / touchpad) recorded for the
                    // negative quadrant of a bipolar axis should contribute -1
                    // when pressed — encode that as Invert=true so the engine
                    // reads it as the negative direction. Positive quadrant →
                    // Invert=false (contributes +1). A line that already
                    // pushes one way goes on that way.
                    extraSource.Invert = pressNegative;
                    extraSource.HalfAxis = false;
                }
                // Sync the per-source picker selection to the new state.
                extraSource.SyncSelectedInputFromState(mapping.AvailableInputs);
                // finalDescriptor is only used for the status string + the
                // RecordingResult payload (the handler short-circuits for
                // extra sources and reads extraSource directly). Mirror the
                // legacy "I" prefix form so the status reads e.g. "IButton 7"
                // for an inverted neg button.
                bool extraInverted = (type == MapType.Axis || type == MapType.Slider) ? shouldInvert : pressNegative;
                finalDescriptor = (extraInverted ? "I" : "") + descriptor;
            }
            else
            {
                // ── Recording targeted the row's PRIMARY source ──
                // Prefix-encode the descriptor (legacy I/H form the
                // MappingItem + Step 3 parser still consume) and tag the row
                // with the winning device GUID — this is the authoritative
                // device assignment for the row (NOT the device picked in the header).
                if (type == MapType.Axis || type == MapType.Slider)
                {
                    // The opposite half of a pair is stored turned round, which
                    // points a press its way
                    // (MappingItem.PromoteNegDescriptorToExtraSource). A slider
                    // or a trigger that is this half points there already.
                    if (negRec && !whole) shouldInvert = !shouldInvert;
                    bool replacesOpposite = whole || mapping.OppositeIsTheSame(descriptor, winningGuidStr);
                    // A centered axis on a button-like target records the half
                    // the user pushed (H prefix, IH for the negative half),
                    // which is off at rest. See RecordsAHalf.
                    bool half = RecordsAHalf(mapping, descriptor, type,
                        winningUserDevice, winningIsMouse, shouldInvert, mapping.PrimaryKindSource?.Kind);
                    descriptor = (shouldInvert ? "I" : "") + (half ? "H" : "") + descriptor;
                    // A wheel read as one half presses at 50 percent of it on
                    // a row as it starts, which one notch does not reach. A
                    // dead zone that was set stays, and a trigger's own row
                    // reads the depth.
                    if (half && winningIsMouse && index == RecordedWheel.Axis && mapping.MappingDeadZone == 50
                        && ReadsAsAPress(mapping, mapping.PrimaryKindSource?.Kind))
                        mapping.MappingDeadZone = RecordedWheel.Percent;
                    if (replacesOpposite) mapping.DropOpposite();
                }
                if (!string.IsNullOrEmpty(winningGuidStr))
                {
                    mapping.PrimarySourceDeviceGuid = winningGuidStr;
                    mapping.PrimarySourceDeviceLabel = ResolveDeviceLabel(winningDevice);
                }
                mapping.LoadDescriptor(descriptor);
                // E7 authoring default rides the recorder seam too, or
                // recording a button onto the scroll row scrolls DOWN
                // while picking the identical button scrolls UP.
                mapping.ApplyScrollUpAuthoringDefault(mapping.SourceDescriptor);
                finalDescriptor = mapping.SourceDescriptor;
            }

            _mainVm.StatusText = string.Format(Strings.Instance.Status_Recorded_Format, mapping.TargetLabel, finalDescriptor);

            RecordingCompleted?.Invoke(this, new RecordingResult
            {
                PadIndex = slot,
                Mapping = mapping,
                ExtraSource = extraSource,
                Descriptor = finalDescriptor,
                Type = whole ? MapType.Axis : oneWay ? MapType.Slider : type,
            });
        }

        /// <summary>True for the steering axis of a virtual wheel: the stick
        /// axis of an Extended slot that carries the wheel's own HID axis,
        /// on a slot whose HIDMaestro profile is a wheel
        /// (HMaestroProfileCatalog.WheelAxisOf). An Extended slot lays out its
        /// rows by stick, so the row is found through the sticks behind them
        /// (HMaestroProfileCatalog.RowsFor).</summary>
        internal static bool IsVirtualWheelSteeringRow(MappingItem mapping)
        {
            var pad = mapping?.Owner;
            if (pad == null || pad.OutputType != VirtualControllerType.Extended) return false;
            var profile = HMaestroProfileCatalog.GetProfileById(pad.ProfileId);
            if (profile == null) return false;
            var wheelAxis = HMaestroProfileCatalog.WheelAxisOf(profile);
            if (wheelAxis == HIDMaestro.HMAxis.None) return false;
            var slotSticks = pad.GetSteerableSticks();
            // With Customize on the report is made from the slot's counts, and
            // its first stick turns the wheel whatever their number.
            var config = pad.ExtendedConfig;
            var rows = HMaestroProfileCatalog.RowsOf(profile);
            if (!config.Customize)
                rows = HMaestroProfileCatalog.RowsFor(rows, HMaestroProfileCatalog.SavedRowsOf(profile), config.ThumbstickCount, config.TriggerCount);
            var profileSticks = rows.Sticks;
            for (int g = 0; g < profileSticks.Length && g < slotSticks.Count; g++)
            {
                string target = profileSticks[g].XAxis == wheelAxis ? slotSticks[g].XTarget
                    : profileSticks[g].YAxis == wheelAxis ? slotSticks[g].YTarget
                    : null;
                if (target != null)
                    return string.Equals(target, mapping.TargetSettingName, StringComparison.Ordinal);
            }
            return false;
        }

        /// <summary>Whether an axis recorded onto <paramref name="mapping"/> is
        /// stored as the half the user pushed. Only a press reads an axis as
        /// pressed or not, and only an axis that rests at the middle needs the
        /// half: its full-axis threshold sits on the center line, so a stick
        /// recorded that way read pressed at rest. A press is a button-like
        /// target, or a trigger whose source is a Toggle or Rapid Trigger
        /// (<paramref name="sourceKind"/>), which read the trigger lane's pull
        /// as pressed past a threshold. A gamepad trigger or a slider rests at
        /// 0 (InputManager.AxisRestsAtZero) and keeps the full axis. A mouse's
        /// relative axis rests at the middle too, but on a button its positive
        /// direction keeps the full axis, which fires on any movement and was
        /// never pressed at rest. Its negative direction takes the half, the
        /// #200 fix. On a trigger's row both take it, whatever the source: the
        /// full axis at rest is the trigger half pulled.</summary>
        private static bool RecordsAHalf(MappingItem mapping, string descriptor, MapType type,
            UserDevice device, bool isMouse, bool inverted, string sourceKind)
        {
            // A row with two directions, a VR stick and a MIDI CC among them,
            // takes the axis whole.
            if (type != MapType.Axis || mapping.HasNegDirection) return false;
            if (isMouse && IsTriggerRecordingTarget(mapping)) return true;
            if (!ReadsAsAPress(mapping, sourceKind)) return false;
            if (isMouse) return inverted;
            return !InputManager.AxisRestsAtZero(descriptor, device);
        }

        /// <summary>Whether a source of this kind on this row is read as
        /// pressed or not.</summary>
        private static bool ReadsAsAPress(MappingItem mapping, string sourceKind)
            => IsButtonLikeRecordingTarget(mapping.TargetSettingName)
               || (IsPressKind(sourceKind) && IsTriggerRecordingTarget(mapping));

        /// <summary>Whether a press recorded on an added line pushes the row its
        /// negative way. A line that holds a press on a row with two directions
        /// has its own way already, the one its mark shows, and keeps it:
        /// + Opposite Direction adds its line before the button for it is
        /// recorded. Any other line takes the way the recording was started
        /// for.</summary>
        private static bool PressPushesNegative(MappingItem mapping, MappingSourceItem line, bool negRecording)
            => mapping.HasNegDirection && line.IsButtonClassDescriptor ? line.Invert : negRecording;

        /// <summary>The source kinds that read their input as a press (#461,
        /// #482), on a trigger the same as on a button.</summary>
        private static bool IsPressKind(string kind)
            => kind is "Toggle" or "RapidTrigger";

        /// <summary>A target the trigger lane reads, a pull from rest to full:
        /// a gamepad trigger, a one-way Extended axis, or one of the ten
        /// button pressure rows (discussion #476).</summary>
        private static bool IsTriggerRecordingTarget(MappingItem mapping)
        {
            string target = mapping.TargetSettingName;
            if (target == "LeftTrigger" || target == "RightTrigger") return true;
            if (PadForge.Engine.Data.MappingSetMigrator.IsPressureTarget(target)) return true;
            return target != null && target.StartsWith("RawAxis", StringComparison.Ordinal)
                && !mapping.HasNegDirection;
        }

        private static UserDevice FindUserDevice(Guid g)
        {
            if (g == Guid.Empty) return null;
            var devs = SettingsManager.UserDevices?.Items;
            if (devs == null) return null;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devs)
                {
                    if (ud != null && ud.InstanceGuid == g)
                        return ud;
                }
            }
            return null;
        }

        /// <summary>The key field a param recording fills.</summary>
        private static MappingSourceItem.ParamRecordTarget ToRecordTarget(ParamTarget target) => target switch
        {
            ParamTarget.Down => MappingSourceItem.ParamRecordTarget.Down,
            ParamTarget.Modifier => MappingSourceItem.ParamRecordTarget.Modifier,
            _ => MappingSourceItem.ParamRecordTarget.Up,
        };

        private static string ResolveDeviceLabel(Guid g)
        {
            if (g == Guid.Empty) return "";
            var devs = SettingsManager.UserDevices?.Items;
            if (devs == null) return "";
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devs)
                {
                    if (ud != null && ud.InstanceGuid == g)
                        return InputService.LocalizedDeviceName(ud) ?? "";
                }
            }
            return "";
        }

        /// <summary>
        /// Finishes the active recording with a literal descriptor string,
        /// bypassing <see cref="BuildDescriptor"/>. Used for inputs whose
        /// canonical descriptor differs from the raw (MapType, index) — the
        /// touchpad click rides Buttons[16] (CustomInputState.FirstPadClicked) but records as "Touchpad 0 Click"
        /// so the user sees the touchpad-friendly name in the picker.
        /// </summary>
        private void CompleteRecordingWithDescriptor(string descriptor, Guid winningDevice = default)
        {
            // Freeform shortcut for literal-descriptor inputs (touchpad
            // click, etc.).
            if (_freeformCallback != null && _activeMapping == null)
            {
                if (_pressMode)
                {
                    PressLeg(descriptor, winningDevice);
                    return;
                }
                var fb = _freeformCallback;
                string fbGuid = winningDevice == Guid.Empty
                    ? "" : winningDevice.ToString().ToLowerInvariant();
                CleanupTimer();
                _freeformCallback = null;
                _activePadIndex = -1;
                _activeDevices.Clear();
                _baselines.Clear();
                _isMouseByDevice.Clear();
                _axisCandidates.Clear();
                fb(fbGuid, descriptor ?? "");
                return;
            }

            if (_activeMapping == null)
                return;
            _ended = new Ending(descriptor, winningDevice, new(_baselines));

            var mapping = _activeMapping;
            var extraSource = _activeExtraSource;
            // See CompleteRecording: a literal-descriptor input (touchpad
            // click) recorded for a bipolar axis's negative quadrant is
            // stored Invert=true so the press drives the axis to -1.
            bool negRec = _negRecording;
            var paramTarget = _paramTarget;
            int slot = _activePadIndex;

            if (extraSource != null) extraSource.IsRecording = false;
            else mapping.IsRecording = false;
            CleanupTimer();
            _activeMapping = null;
            _activeExtraSource = null;
            _activePadIndex = -1;
            _paramTarget = ParamTarget.None;
            _activeDevices.Clear();
            _baselines.Clear();
            _isMouseByDevice.Clear();
            _axisCandidates.Clear();

            string finalDescriptor;
            // Winning (firing) device — the authoritative device the mapping
            // attaches to, regardless of the device picked in the header.
            string winningGuidStr = winningDevice == Guid.Empty
                ? "" : winningDevice.ToString().ToLowerInvariant();

            if (extraSource != null && paramTarget != ParamTarget.None)
            {
                // Param recording (Incremental Up/Down or InvertOnHold
                // Modifier): the key and the device it fired on, as
                // CompleteRecording writes them.
                extraSource.SetParamKey(ToRecordTarget(paramTarget), descriptor, winningGuidStr);
                finalDescriptor = descriptor;
                _mainVm.StatusText = string.Format(
                    Strings.Instance.Status_Recorded_Format, mapping.TargetLabel, finalDescriptor);
                RecordingCompleted?.Invoke(this, new RecordingResult
                {
                    PadIndex = slot,
                    Mapping = mapping,
                    ExtraSource = extraSource,
                    Descriptor = finalDescriptor,
                    Type = MapType.Button,
                    IsParamRecording = true,
                });
                return;
            }

            if (extraSource != null)
            {
                // Extra-source target on a multi-source row (e.g. a touchpad
                // click added alongside an analog stick axis). A MIDI
                // control or pitch bend goes both ways by itself, so the
                // line it lands on gives it no direction.
                bool negative = MidiAxisClass(descriptor) ? negRec : PressPushesNegative(mapping, extraSource, negRec);
                extraSource.DeviceGuid = winningGuidStr;
                if (!string.IsNullOrEmpty(winningGuidStr))
                    extraSource.DeviceLabel = ResolveDeviceLabel(winningDevice);
                extraSource.Descriptor = descriptor;
                extraSource.Invert = negative;   // neg quadrant → contributes -1
                extraSource.HalfAxis = false;
                extraSource.SyncSelectedInputFromState(mapping.AvailableInputs);
                finalDescriptor = (negative ? "I" : "") + descriptor;
            }
            else
            {
                // Primary target — tag the row with the winning device.
                if (!string.IsNullOrEmpty(winningGuidStr))
                {
                    mapping.PrimarySourceDeviceGuid = winningGuidStr;
                    mapping.PrimarySourceDeviceLabel = ResolveDeviceLabel(winningDevice);
                }
                mapping.LoadDescriptor(descriptor);
                if (MidiAxisClass(descriptor)) mapping.DropOpposite();
                // E7 authoring default, the primary-path twin above.
                mapping.ApplyScrollUpAuthoringDefault(mapping.SourceDescriptor);
                finalDescriptor = mapping.SourceDescriptor;
            }

            _mainVm.StatusText = string.Format(
                Strings.Instance.Status_Recorded_Format, mapping.TargetLabel, finalDescriptor);

            RecordingCompleted?.Invoke(this, new RecordingResult
            {
                PadIndex = slot,
                Mapping = mapping,
                ExtraSource = extraSource,
                Descriptor = finalDescriptor,
                // A recorded MIDI absolute CC ("Midi CC N") or pitch bend is a
                // full bipolar axis (the engine reads it -1..+1), not a button.
                // Tagging it Axis stops the bidirectional-axis auto-prompt from
                // requesting a spurious second source (issue #142 a/b). Relative
                // encoder pulses ("Midi CC N Up"/"Down") and notes stay buttons.
                Type = MidiAxisClass(descriptor) ? MapType.Axis : MapType.Button,
            });
        }

        /// <summary>True for a recorded MIDI descriptor the engine reads as a
        /// full bipolar axis: an absolute CC ("Midi CC N") or pitch bend. The
        /// relative-encoder pulses ("Midi CC N Up"/"Down") and notes are
        /// button-class and excluded.</summary>
        private static bool MidiAxisClass(string descriptor)
            => descriptor == "Midi Pitch Bend"
               || (descriptor != null
                   && descriptor.StartsWith("Midi CC ", StringComparison.Ordinal)
                   && !descriptor.EndsWith(" Up", StringComparison.Ordinal)
                   && !descriptor.EndsWith(" Down", StringComparison.Ordinal));

        /// <summary>True when the recording target coerces the source as a
        /// button-style threshold (the fall-through set of
        /// <see cref="ShouldAutoInvert"/>): everything that is not a stick
        /// axis, trigger, Extended axis, or KBM mouse/scroll channel. Those
        /// targets read centered axes with the bare Invert grammar, which is
        /// on-at-rest for sub-50% thresholds on a mouse's relative axes, so
        /// negative-direction mouse recordings must carry the Half flag
        /// (issue #200 companion fix).</summary>
        private static bool IsButtonLikeRecordingTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return false;
            if (target is "LeftThumbAxisX" or "RightThumbAxisX"
                       or "LeftThumbAxisY" or "RightThumbAxisY") return false;
            if (target == "LeftTrigger" || target == "RightTrigger") return false;
            if (target.StartsWith("RawAxis", StringComparison.Ordinal)) return false;
            if (target.StartsWith("KbmMouse", StringComparison.Ordinal)
                || target.StartsWith("KbmScroll", StringComparison.Ordinal)) return false;
            // The Motion Pitch, Yaw and Roll rows (#475) read a stick whole.
            if (PadForge.Engine.Data.MappingSetMigrator.IsMotionAxisTarget(target)) return false;
            // Button pressure (discussion #476) reads like a trigger.
            if (PadForge.Engine.Data.MappingSetMigrator.IsPressureTarget(target)) return false;
            return true;
        }

        /// <summary>
        /// Determines whether an axis recording should auto-apply the Invert prefix
        /// based on the target mapping and the direction of initial movement.
        /// </summary>
        /// <param name="mapping">The target mapping item being recorded.</param>
        /// <param name="axisPositive">True if the raw axis value increased (positive delta).</param>
        private static bool ShouldAutoInvert(MappingItem mapping, bool axisPositive, bool negRecording)
        {
            string target = mapping.TargetSettingName;

            // Stick axis targets: pos target expects positive SDL delta (right/down),
            // neg target expects negative SDL delta (left/up).
            // Invert only if the user pushed in the wrong direction for the target.
            if (target is "LeftThumbAxisX" or "RightThumbAxisX"
                      or "LeftThumbAxisY" or "RightThumbAxisY")
                return negRecording ? axisPositive : !axisPositive;

            // The Motion Pitch, Yaw and Roll rows (#475) carry the stick
            // frame the same way: pitch reads as a Y axis, yaw and roll as X.
            if (PadForge.Engine.Data.MappingSetMigrator.IsMotionAxisTarget(target))
                return negRecording ? axisPositive : !axisPositive;

            // Every other row with two directions but the mouse and scroll rows
            // below: the sticks of an Extended, Nintendo or VR slot and a MIDI
            // CC. Same logic as gamepad sticks.
            if (mapping.HasNegDirection && !target.StartsWith("Kbm", StringComparison.Ordinal))
                return negRecording ? axisPositive : !axisPositive;

            // KBM bidirectional axes: never auto-invert. The full analog axis
            // maps directly to mouse/scroll movement — positive raw = right/down,
            // which is the correct screen convention. MainWindow already clears
            // the neg descriptor for full-axis recordings on bidirectional targets.
            if (target.StartsWith("KbmMouse", StringComparison.Ordinal)
                || target.StartsWith("KbmScroll", StringComparison.Ordinal))
                return false;

            // Trigger targets: increasing value is natural.
            // Negative delta = reverse polarity = needs inversion.
            if (target == "LeftTrigger" || target == "RightTrigger")
                return !axisPositive;

            // Extended trigger axes (unidirectional, no neg direction): same as gamepad triggers.
            if (target.StartsWith("RawAxis", StringComparison.Ordinal))
                return !axisPositive;

            // All other targets (buttons, d-pad, etc.): invert when the user pushed
            // the axis in the negative direction. This ensures the engine's threshold
            // check ("value < 25%") fires for the direction the user actually moved.
            return !axisPositive;
        }

        /// <summary>
        /// Builds a mapping descriptor string from the detected input.
        /// </summary>
        private static string BuildDescriptor(MapType type, int index, string povDirection)
        {
            return type switch
            {
                MapType.Button => $"Button {index}",
                MapType.Axis => $"Axis {index}",
                MapType.Slider => $"Slider {index}",
                MapType.POV when !string.IsNullOrEmpty(povDirection)
                    => $"POV {index} {povDirection}",
                MapType.POV => $"POV {index}",
                _ => string.Empty
            };
        }

        /// <summary>
        /// Converts a centidegrees POV value to the direction the pickers
        /// list. A thumb between two directions is on one of them, the next
        /// clockwise where it is in the middle, and that direction reads as
        /// held there (SourceCoercion.PovMatches).
        /// </summary>
        private static string CentidegreesToDirection(int centidegrees)
        {
            if (centidegrees < 0) return null;

            // Normalize to 0–35999.
            centidegrees = centidegrees % 36000;

            // Four sectors of 90 degrees. 0=N, 9000=E, 18000=S, 27000=W
            if (centidegrees >= 31500 || centidegrees < 4500) return "Up";
            if (centidegrees < 13500) return "Right";
            return centidegrees < 22500 ? "Down" : "Left";
        }

        // ─────────────────────────────────────────────
        //  Cleanup
        // ─────────────────────────────────────────────

        private void CleanupTimer()
        {
            _wheel?.Dispose();
            _wheel = null;
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Tick -= PollTick;
                _timer = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            CancelRecording();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Result of a successful recording operation.
    /// </summary>
    public class RecordingResult
    {
        /// <summary>The slot that was recorded for. The page shown may be
        /// another one by the time the input comes.</summary>
        public int PadIndex { get; set; }

        /// <summary>The mapping item that was recorded.</summary>
        public MappingItem Mapping { get; set; }

        /// <summary>When non-null, the recording targeted this extra source
        /// on <see cref="Mapping"/> rather than the row's primary — the
        /// completion handler should commit it without touching the primary
        /// or running the bipolar auto-prompt.</summary>
        public MappingSourceItem ExtraSource { get; set; }

        /// <summary>The descriptor string assigned (e.g., "Button 0", "Axis 1").</summary>
        public string Descriptor { get; set; }

        /// <summary>The detected input type. Axis stands for every input that
        /// drives a row with two directions both ways, a slider and a MIDI
        /// control too. A gamepad's trigger on a Motion row drives it one way,
        /// as a slider does there, and is given as Slider.</summary>
        public MapType Type { get; set; }

        /// <summary>True when the recording only updated a Param field
        /// (Up / Down / Modifier) on <see cref="ExtraSource"/>. The source
        /// already exists (it's an extra source, or the row's primary kind
        /// holder), so the completion handler must NOT add it to ExtraSources.</summary>
        public bool IsParamRecording { get; set; }
    }
}
