using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PadForge.Engine.Common.Mapping;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The inventory a quiet-pass skip of the poll loop rests on, for the
    /// mapping library (PadForge.Engine/Common/Mapping). A skip reuses the
    /// last pass's result when every device snapshot and the configuration
    /// are unchanged, which is safe only while nothing else in the library
    /// can change an output or a state. These tests hold the library to the
    /// list that was checked: every enum member that classifies a source, a
    /// kind, a target or a read carries a class, every kind string the
    /// evaluator switches on carries one, and every clock read, random
    /// source, app or OS callback read and write to a field in the seven
    /// files is listed by its member and its token with a count. The app's
    /// answers to the library's callbacks are scanned the same way: each
    /// provider InputService wires into the library, the snapshot that
    /// keeps their answers, and the user's controller database and the
    /// Bliss-Box runtime the placement provider reads. A new one fails here
    /// until it is classified, so the skip's wake rules can be checked
    /// against it.
    /// </summary>
    public class QuietPassInventoryI2bTests
    {
        private const string TimeFree = "time-free";
        private const string TimeDependent = "time-dependent";
        private const string External = "external input";

        private static readonly string[] Files =
        {
            "SourceCoercion.cs", "SourceKindRuntime.cs", "BoundedReads.cs", "SourceEvaluator.cs",
            "MappingExpression.cs", "CombineHelper.cs", "TargetKind.cs",
        };

        // ── Enums ──────────────────────────────────────────────────────────

        /// <summary>Every enum declared in the seven files: its declared
        /// name, its runtime type name, and each member's class.</summary>
        private static readonly (string Declared, string Type, Dictionary<string, string> Members)[] Enums =
        {
            ("TargetKind", "PadForge.Engine.Common.Mapping.TargetKind", Classes(TimeFree,
                "Button", "BipolarAxis", "Trigger", "PovDirection")),
            ("ParseError", "PadForge.Engine.Common.Mapping.MappingExpression+ParseError", Classes(TimeFree,
                "UnexpectedTokenAtEnd", "InvalidNumber", "SingleEqualsNotSupported", "UnexpectedCharacter",
                "ExpectedColonInTernary", "ExpectedRParen", "ExpectedRParenAfterArgs",
                "ExpectedRBracketAfterIndex", "ExpectedTokenSuffix", "UnknownIdentifier", "UnexpectedToken",
                "UnexpectedParseError")),
            ("TokenKind", "PadForge.Engine.Common.Mapping.MappingExpression+TokenKind", Classes(TimeFree,
                "Number", "Identifier", "LParen", "RParen", "LBracket", "RBracket", "Comma",
                "Plus", "Minus", "Star", "Slash", "Percent", "Lt", "Le", "Gt", "Ge", "Eq", "Ne",
                "AndAnd", "OrOr", "Not", "Question", "Colon", "End")),
            ("MouseSteerFamily", "PadForge.Engine.Common.Mapping.SourceEvaluator+MouseSteerFamily", new()
            {
                ["None"] = TimeFree,
                ["Speed"] = TimeDependent,
                ["Position"] = TimeDependent + ", " + External,
            }),
            ("LockEdge", "PadForge.Engine.Common.Mapping.SourceKindRuntime+LockEdge", Classes(TimeFree,
                "None", "Enter", "Exit")),
            ("LockSide", "PadForge.Engine.Common.Mapping.SourceKindRuntime+LockSide", Classes(TimeFree,
                "None", "Left", "Right")),
            ("BoundedReadKind", "PadForge.Engine.Common.Mapping.BoundedReadKind", new()
            {
                ["Between"] = TimeFree,
                ["Sector"] = TimeFree,
                ["Stage"] = TimeDependent,
                ["Wedge"] = TimeDependent,
                ["Disc"] = TimeFree,
                ["Hold"] = TimeDependent,
                ["Ring"] = TimeDependent,
                ["Level"] = TimeFree + ", " + External,
                ["Pull"] = TimeDependent,
                ["Press"] = TimeDependent,
            }),
            ("TwoStageMode", "PadForge.Engine.Common.Mapping.TwoStageMode", Classes(TimeDependent,
                "HairTrigger", "HipFire", "HipFireExclusive")),
            ("Engaged", "PadForge.Engine.Common.Mapping.TwoStagePull+Engaged", Classes(TimeFree,
                "Both", "SoftOnly", "FullOnly")),
            ("BoundedGate", "PadForge.Engine.Common.Mapping.BoundedGate", new()
            {
                ["None"] = TimeFree,
                ["Click"] = TimeFree,
                ["Engaged"] = External,
            }),
            ("SourceType", "PadForge.Engine.Common.Mapping.SourceCoercion+SourceType", new()
            {
                ["Unmapped"] = TimeFree,
                ["Button"] = TimeFree,
                ["Axis"] = TimeFree + ", " + TimeDependent,
                ["Slider"] = TimeFree + ", " + TimeDependent,
                ["PovDirection"] = TimeFree,
                ["TouchpadButton"] = TimeFree + ", " + TimeDependent,
                ["Gyro"] = TimeDependent + ", " + External,
                ["TouchpadGesture"] = External,
                ["Motion"] = External,
                ["Midi"] = TimeFree,
                ["MouseCursor"] = External + ", " + TimeDependent,
                ["IrPointer"] = TimeDependent,
                ["BalanceBoard"] = TimeFree + ", " + External,
                ["JoyConIr"] = TimeFree,
                ["JoyCon2Mouse"] = TimeDependent,
                ["MouseGesture"] = External,
                ["IrOffscreen"] = TimeDependent,
                ["FlickStick"] = TimeDependent,
                ["TouchpadPointer"] = TimeFree,
                ["MenuItem"] = External,
                ["StickRing"] = TimeFree,
                ["GyroLean"] = TimeDependent + ", " + External,
                ["CapSense"] = TimeFree,
                ["Rumble"] = External,
                ["NfcTag"] = TimeFree,
                ["VoicePhrase"] = TimeFree,
                ["RingCon"] = TimeFree,
                ["AnalogKey"] = TimeFree,
                ["MouseTravel"] = TimeDependent + ", " + External,
            }),
            ("GyroSide", "PadForge.Engine.Common.Mapping.SourceCoercion+GyroSide", Classes(TimeDependent + ", " + External,
                "Fused", "Left", "Right")),
        };

        /// <summary>The kind strings SourceEvaluator reads, with their class.
        /// Kinds are strings, so the scan below takes them from the
        /// evaluator's own literals.</summary>
        private static readonly Dictionary<string, string> Kinds = new()
        {
            ["Direct"] = TimeFree,
            ["Incremental"] = TimeDependent,
            ["Ramped"] = TimeDependent,
            ["Toggle"] = TimeFree,
            ["RapidTrigger"] = TimeFree,
            ["WindingStick"] = TimeDependent,
            ["AngleToAxisX"] = TimeFree,
            ["AngleToAxisY"] = TimeFree,
            ["MotionLeanX"] = External,
            ["MotionLeanAuxX"] = External,
            ["MotionShake"] = External,
            ["MotionShakeAux"] = External,
            ["MouseTravel"] = TimeDependent + ", " + External,
        };

        private static Dictionary<string, string> Classes(string cls, params string[] members)
            => members.ToDictionary(m => m, _ => cls);

        // ── Clock, random and callback reads ──────────────────────────────

        /// <summary>One listed read: the file, the scan's category, the
        /// member that holds it, the token as written, how many times it
        /// appears there, and the inventory row it answers to.</summary>
        private readonly record struct Listed(string File, string Category, string Member, string Token, int Count, string Row);

        private static readonly Listed[] Reads =
        {
            // SourceCoercion.cs
            new("SourceCoercion.cs", "clock", "NoteJoyConIrReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "NoteNfcReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "NoteRingConReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "ReadIrOffscreen", "Environment.TickCount64", 1, "C4 150 ms debounce"),
            new("SourceCoercion.cs", "clock", "ReadJoyCon2MouseMotion", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "C6 velocity window"),
            new("SourceCoercion.cs", "os", "ApplyDualThresholdSmoothing", "PollHzProvider", 1, "C2 ring size, configuration"),
            new("SourceCoercion.cs", "os", "ApplySimulatedGyro", "SimulatedGyroProvider", 1, "C12 readout path"),
            new("SourceCoercion.cs", "os", "ApplySyntheticPressure", "TouchpadSyntheticPressureProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "BeginPollFrame", "Environment.CurrentManagedThreadId", 1, "C1 poll thread identity"),
            new("SourceCoercion.cs", "os", "GetGyroTuning", "GyroTuningProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "GetPassthroughGyro", "AimEngageStateProvider", 1, "C13 engage bit"),
            new("SourceCoercion.cs", "os", "PostIrForget", "Environment.CurrentManagedThreadId", 1, "C27 apply or queue"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "GyroAuxBiasProvider", 1, "C12 calibration"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "GyroBiasProvider", 1, "C12 calibration"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "HasGyroAuxProvider", 1, "C12 device"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "SimulatedGyroProvider", 1, "C12 accelerometer estimator"),
            new("SourceCoercion.cs", "os", "ReadGravity", "GravityProvider", 1, "C8 gravity EMA"),
            new("SourceCoercion.cs", "os", "ReadGravity", "GravityProviderAux", 1, "C8 gravity EMA"),
            new("SourceCoercion.cs", "os", "ReadGyroLean", "GyroTiltGravityProvider", 1, "C9 tilt estimator"),
            new("SourceCoercion.cs", "os", "ReadRumbleUnipolar", "SlotRumbleProvider", 1, "C21 game feedback"),
            new("SourceCoercion.cs", "os", "ReadShakeEnvelope", "ShakeEnvelopeProvider", 1, "C7 shake envelope"),
            new("SourceCoercion.cs", "os", "ReadShakeEnvelope", "ShakeEnvelopeProviderAux", 1, "C7 shake envelope"),
            new("SourceCoercion.cs", "os", "ReadTouchpadMouseCounts", "TouchpadMouseSettingsProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadTunedBalanceBoard", "BalanceCalibrationProvider", 1, "C24 calibration"),
            new("SourceCoercion.cs", "os", "ReadTunedGyroRate", "AimEngageStateProvider", 1, "C11 engage bit"),
            new("SourceCoercion.cs", "os", "ReadTunedGyroRate", "CompassYawCorrectionProvider", 1, "C11 compass rate"),
            new("SourceCoercion.cs", "os", "ReadTunedIrPointer", "IrTuningProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadTunedMouseCursor", "MouseCursorProvider", 1, "C14 OS cursor"),
            new("SourceCoercion.cs", "os", "ReadTunedTouchpadPointer", "TouchpadMouseSettingsProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadingDevice", "GamepadPlacementProvider", 1, "C26 device placement"),
            new("SourceCoercion.cs", "os", "ResolveStickDeflection", "SlotStickDeflectionProvider", 1, "C11 mapped thumbs"),
            new("SourceCoercion.cs", "os", "TravelPosition", "TravelPositionProvider", 1, "C25 the app's wheel"),
            new("SourceCoercion.cs", "os", "TryReadTouchpadAxis", "TouchpadMouseSettingsProvider", 2, "C26 configuration"),
            // SourceKindRuntime.cs
            new("SourceKindRuntime.cs", "clock", "SteerStateFor", "System.Diagnostics.Stopwatch.Frequency", 1, "K10 constant, not a clock read"),
            new("SourceKindRuntime.cs", "clock", "TickMouseSpeed", "System.Diagnostics.Stopwatch.Frequency", 1, "K8 constant, not a clock read"),
            new("SourceKindRuntime.cs", "os", "FlickWindowSamples", "PollHzProvider", 1, "K15 configuration"),
            new("SourceKindRuntime.cs", "os", "ReadKey", "KeyHeldProvider", 1, "K13 another controller"),
            new("SourceKindRuntime.cs", "os", "ReadKeyOn", "KeyHeldBackProvider", 1, "K13 macro and activator state"),
            new("SourceKindRuntime.cs", "os", "ReadTravelRoad", "MouseTravelRoadProvider", 1, "K7d telemetry, keep-alive 3 s"),
            new("SourceKindRuntime.cs", "os", "RelativeAxisCounts", "RelativeAxisTotalProvider", 1, "K7b HID running total"),
            new("SourceKindRuntime.cs", "os", "TickMousePosition", "MouseCursorPointProvider", 1, "K9 OS pointer"),
            new("SourceKindRuntime.cs", "os", "TickMousePosition", "MouseCursorProvider", 1, "K9 OS pointer"),
            new("SourceKindRuntime.cs", "os", "TickMouseTravel", "MouseTravelForceProvider", 1, "K7e game force"),
            // BoundedReads.cs
            new("BoundedReads.cs", "clock", "Engaged", "System.Diagnostics.Stopwatch.Frequency", 1, "B5 constant, not a clock read"),
            new("BoundedReads.cs", "clock", "Engaged", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "B5 1/120 s hold, due at Until"),
            new("BoundedReads.cs", "clock", "ReadRing", "System.Diagnostics.Stopwatch.Frequency", 1, "B6 constant, not a clock read"),
            new("BoundedReads.cs", "clock", "ReadRing", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "B6 debounce, due at Until"),
            new("BoundedReads.cs", "os", "Position", "AimEngageStateProvider", 1, "B8 engage bit"),
            new("BoundedReads.cs", "os", "ReadLevel", "AimEngageStateProvider", 1, "B8 engage bit"),
            // SourceEvaluator.cs
            new("SourceEvaluator.cs", "os", "EvaluateForBipolarAxisTarget", "SourceRestsAtZeroProvider", 1, "E3 device"),
            new("SourceEvaluator.cs", "os", "MouseSteerOf", "IsMouseDeviceProvider", 1, "E2 device"),
            // SourceCoercion.cs
            new("SourceCoercion.cs", "state", "IrOffscreenDebounceMs", "_irLastDetectedMs =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadIrOffscreen", "_irLastDetectedMs[dev] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadIrOffscreen", "_irEmaPrev =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadIrOffscreen", "_irHeld =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "PreviewReadScope", "_prev =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "PreviewReadScope", "_previewRead =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "Dispose", "_previewRead =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollRun", "_pollRun =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollRun", "++_pollRunCount", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollRun", "Volatile.Write(ref _pollThreadId", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollFrame", "_pollFrameSeq++", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollFrame", "_passSeconds =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollFrame", "_shortPassSeconds =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollFrame", "Volatile.Write(ref _pollThreadId", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "BeginPollFrame", "_irForgetsPending.TryDequeue(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyDualThresholdSmoothing", "_gyroRings[key] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyDualThresholdSmoothing", "ring.FrameSeq =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroAimStateForSlot", "_gyroRings.Remove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroAimStateForSlot", "_gyroSmoothingState.Remove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyGyroSmoothing", "_gyroSmoothingState[key] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "PlacementScope", "_previous =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "StripLegacyPrefix", "s_prefixCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "StripPrefixCached", "s_prefixCache[descriptor] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ParseMouseGestureName", "s_mouseGestureNameCache[descriptor] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ParseMouseGestureName", "s_mouseGestureNameCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "JoinedGestureName", "s_gestureNameCache[descriptor] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "JoinedGestureName", "s_gestureNameCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadTunedIrPointer", "_irEmaPrev.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadTunedIrPointer", "_irEmaPrev[key] =", 2, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadTunedIrPointer", "_irHeld[(dev, slotIndex, axis)] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "PostIrForget", "_irForgetsPending.Enqueue(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyIrForget", "_irHeld.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyIrForget", "_irEmaPrev.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyIrForget", "_irHeld.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ApplyIrForget", "_irEmaPrev.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "CpsY", "_jc2MouseVelocity =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadJoyCon2MouseMotion", "_jc2MouseVelocity.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadJoyCon2MouseMotion", "vel.FrameSeq =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryGetFlickStickTouchpad", "s_flickTouchpadCache[descriptor] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryGetFlickStickTouchpad", "s_flickTouchpadCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "NumberedAxesRead", "s_axesReadCache[descriptor] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "NumberedAxesRead", "s_axesReadCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryReadPair", "s_tiltPairs.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "IsPairClicked", "s_pairClicks.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryCaptureGyroTiltNeutral", "_gyroTiltNeutral.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_gyroLeanNeutral.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_gyroTiltNeutral.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_motionLeanNeutralStatic.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_gyroLeanNeutral.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_gyroTiltNeutral.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetGyroLeanNeutral", "_motionLeanNeutralStatic.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadMotionLeanValue", "_motionLeanNeutralStatic[gid] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "LeanNeutralKey", "s_leanNeutralKeys.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadGyroLean", "_gyroLeanNeutral[gid] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetMcuDemandLatches", "Volatile.Write(ref s_lastNfcReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetMcuDemandLatches", "Volatile.Write(ref s_lastJoyConIrReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetMcuDemandLatches", "Volatile.Write(ref s_lastRingConReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "NoteNfcReadRequest", "Volatile.Write(ref s_lastNfcReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "NoteJoyConIrReadRequest", "Volatile.Write(ref s_lastJoyConIrReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "NoteRingConReadRequest", "Volatile.Write(ref s_lastRingConReadRequestTick", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MeanVelocity", "_touchVelocity =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentum", "_touchVelocity.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentum", "_stickCoast.Clear(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentumForSlot", "_touchVelocity.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentumForSlot", "_stickCoast.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentumForDevice", "_touchVelocity.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ResetTouchMomentumForDevice", "_stickCoast.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_irForgetsPending.TryDequeue(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_irHeld.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_irHeld[(key.Dev, to, key.Axis)] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_irEmaPrev.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_irEmaPrev[(key.Dev, to, key.Axis)] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_touchVelocity.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_touchVelocity[(to, key.Device, key.Pad, key.Finger)] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_stickCoast.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "MoveSlot", "_stickCoast[(to, key.Device)] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TickStickCoast", "_stickCoast.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TickStickCoast", "_stickCoast.GetOrAdd(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadTouchpadMouseCounts", "_touchVelocity[key] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "ReadTouchpadMouseCounts", "ball.FrameSeq =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TouchMouseLaneScope", "_prev =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TouchMouseLaneScope", "_suppressTouchForMouseLane =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "Dispose", "_suppressTouchForMouseLane =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "GyroMouseLaneScope", "_prev =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "GyroMouseLaneScope", "_suppressGyroForMouseLane =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "Dispose", "_suppressGyroForMouseLane =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "SplitTokensCached", "s_splitCache[s] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "SplitTokensCached", "s_typeIndexCache =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryParseTypeIndex", "s_typeIndexCache[s] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryReadTouchpadAxis", "_touchpadDeltas.TryRemove(", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryReadTouchpadAxis", "_touchpadDeltas[key] =", 1, "S carried state"),
            new("SourceCoercion.cs", "state", "TryReadTouchpadAxis", "prev.FrameSeq =", 1, "S carried state"),
            // SourceKindRuntime.cs
            new("SourceKindRuntime.cs", "state", "CommitScope", "_previous =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_incrementalAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_rampedAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_windingState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_lockState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_mouseTravelState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_mouseSteerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_motionNeutral =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_flickState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_incrementalReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_rampedReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_toggleState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "Clear", "_rapidTriggerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_windingState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_lockState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_mouseTravelState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_mouseSteerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_flickState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_incrementalAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_rampedAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_incrementalReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_rampedReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_toggleState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForSlot", "_rapidTriggerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_windingState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_lockState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_mouseTravelState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_mouseSteerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_flickState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_incrementalAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_rampedAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_incrementalReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_rampedReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_toggleState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "MoveSlot", "_rapidTriggerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_windingState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_lockState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_mouseTravelState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_mouseSteerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_incrementalAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_rampedAccum =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_incrementalReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_rampedReplay =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_toggleState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetForRow", "_rapidTriggerState =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ResetMotionNeutral", "_motionNeutral.Clear(", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickIncremental", "replay.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "FrameAccumulator", "acc.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickRamped", "replay.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickToggle", "_toggleState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickToggle", "st.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickRapidTrigger", "_rapidTriggerState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickRapidTrigger", "st.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickWindingStick", "_windingState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickWindingStick", "ws.Seq =", 2, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMouseTravel", "st.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMouseTravel", "_travelTires ??=", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMouseSpeed", "st.WindowSeq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "SteerStateFor", "st.Seq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ReadTravelRoad", "_travelRoadSeq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ReadTravelRoad", "_travelSpeed =", 2, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ReadTravelRoad", "_travelGrip =", 2, "S carried state"),
            new("SourceKindRuntime.cs", "state", "ReadTravelRoad", "_travelSpeedLock =", 2, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMotionLean", "s_auxLeanKeys.GetOrAdd(", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMotionLean", "_motionNeutral.Remove(", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickMotionLean", "_motionNeutral[gid] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickFlickStick", "_flickState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TickFlickStick", "st.LastSeq =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "TryGetLockEdgeTransition", "_lockState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "UpdateLock", "_lockState[key] =", 1, "S carried state"),
            new("SourceKindRuntime.cs", "state", "SteeringAxisRead", "s_steeringAxisCache[descriptor] =", 1, "S carried state"),
            // BoundedReads.cs
            new("BoundedReads.cs", "state", "Step", "_lastStepMs =", 2, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_fullSeen =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_active =", 4, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_timing =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_startMs =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_engaged =", 2, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_timing =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_active =", 2, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_fullSeen =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_engaged =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_style =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_threshold =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_holdBack =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_range =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_delta =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_inner =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_click =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_hairClick =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_press =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_sibling =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_exclusive =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "SteamThreshold", "_windowMs =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_t =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_pct =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_rangeNow =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_pendingMs =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_count =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_next =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_prevAvg =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_storedClick =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Reset", "_nextSampleMs =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_pendingMs =", 5, "S carried state"),
            new("BoundedReads.cs", "state", "Step", "_nextSampleMs =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_samples[_next] =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_next =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_count++", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_rangeNow =", 3, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_t =", 4, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_pct =", 2, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_storedClick =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Hair", "_prevAvg =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "LatchFor", "s_latches.Clear(", 1, "S carried state"),
            new("BoundedReads.cs", "state", "LatchFor", "s_latches.GetOrAdd(", 1, "S carried state"),
            new("BoundedReads.cs", "state", "MoveSlot", "s_latches.TryRemove(", 1, "S carried state"),
            new("BoundedReads.cs", "state", "MoveSlot", "s_latches[(key.Device, to, key.Key)] =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Parse", "s_cache.Clear(", 1, "S carried state"),
            new("BoundedReads.cs", "state", "Parse", "s_cache[descriptor] =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "StepPulls", "s_polls.AddOrUpdate(", 1, "S carried state"),
            new("BoundedReads.cs", "state", "MachineFor", "s_machines[device] =", 1, "S carried state"),
            new("BoundedReads.cs", "state", "PullFor", "s_pulls[device] =", 1, "S carried state"),
            // MappingExpression.cs
            new("MappingExpression.cs", "state", "Parser", "_tokens =", 1, "S carried state"),
            new("MappingExpression.cs", "state", "Parser", "_pos =", 1, "S carried state"),
            new("MappingExpression.cs", "state", "Advance", "_pos++", 1, "S carried state"),
            new("MappingExpression.cs", "state", "ParseExpression", "_nested++", 1, "S carried state"),
            new("MappingExpression.cs", "state", "ParseExpression", "_nested--", 1, "S carried state"),
            new("MappingExpression.cs", "state", "Deeper", "_deep++", 1, "S carried state"),
            new("MappingExpression.cs", "state", "Deeper", "_deep--", 1, "S carried state"),
            new("MappingExpression.cs", "state", "NumberNode", "_v =", 1, "S carried state"),
            // InputService.cs
            new("InputService.cs", "os", "wire_GyroBiasProvider", "GyroBiasProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GyroAuxBiasProvider", "GyroAuxBiasProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GyroTuningProvider", "GyroTuningProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_SlotStickDeflectionProvider", "SlotStickDeflectionProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GravityProvider", "GravityProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_ShakeEnvelopeProvider", "ShakeEnvelopeProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_ShakeEnvelopeProviderAux", "ShakeEnvelopeProviderAux", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GamepadPlacementProvider", "GamepadPlacementProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_KeyHeldProvider", "KeyHeldProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_KeyHeldBackProvider", "KeyHeldBackProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TravelPositionProvider", "TravelPositionProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GyroTiltGravityProvider", "GyroTiltGravityProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_SourceRestsAtZeroProvider", "SourceRestsAtZeroProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_IsMouseDeviceProvider", "IsMouseDeviceProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_RelativeAxisTotalProvider", "RelativeAxisTotalProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_SimulatedGyroProvider", "SimulatedGyroProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_GravityProviderAux", "GravityProviderAux", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_HasGyroAuxProvider", "HasGyroAuxProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_CompassYawCorrectionProvider", "CompassYawCorrectionProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_ButtonHeldProvider", "ButtonHeldProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_PollHzProvider", "PollHzProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_BalanceCalibrationProvider", "BalanceCalibrationProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "state", "wire_BalanceCalibrationProvider", "_balanceCalibration[g] =", 1, "S carried state"),
            new("InputService.cs", "os", "wire_IrTuningProvider", "IrTuningProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_IrPointerModeProvider", "IrPointerModeProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_AimEngageStateProvider", "AimEngageStateProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadGestureFiredProvider", "TouchpadGestureFiredProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadGestureFiredProvider", "TouchpadGestureSettingsProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "state", "wire_TouchpadGestureFiredProvider", "s_gestureFiredKeyCache.GetOrAdd(", 1, "S carried state"),
            new("InputService.cs", "os", "wire_MenuItemFiredProvider", "MenuItemFiredProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_MouseGestureFiredProvider", "MouseGestureFiredProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadGestureAxisProvider", "TouchpadGestureAxisProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadGestureAxisProvider", "TouchpadGestureSettingsProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadMouseSettingsProvider", "TouchpadMouseSettingsProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_SlotRumbleProvider", "SlotRumbleProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "clock", "wire_SlotRumbleProvider", "Environment.TickCount64", 1, "A2 a clock in a provider's answer"),
            new("InputService.cs", "os", "wire_MouseTravelRoadProvider", "MouseTravelRoadProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_MouseTravelForceProvider", "MouseTravelForceProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "os", "wire_TouchpadSyntheticPressureProvider", "TouchpadSyntheticPressureProvider", 1, "A1 the provider wired, or a provider it reads"),
            new("InputService.cs", "state", "ProviderSnapshot", "_resolve =", 1, "S carried state"),
            new("InputService.cs", "clock", "Get", "Environment.TickCount64", 1, "C26 the snapshot's 250 ms, the settle wait's clock"),
            new("InputService.cs", "state", "Get", "_map[key] =", 1, "S carried state"),
            // ControllerDatabaseMine.cs
            new("ControllerDatabaseMine.cs", "state", "_current", "Volatile.Write(ref _current", 1, "S carried state"),
            new("ControllerDatabaseMine.cs", "state", "Change", "Interlocked.CompareExchange(ref _current", 1, "S carried state"),
            new("ControllerDatabaseMine.cs", "state", "ControllerDatabaseMine", "_placements ??=", 1, "S carried state"),
            // BlissBoxRuntime.cs
            new("BlissBoxRuntime.cs", "state", "_retiring", "Interlocked.Increment(ref _generation", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "IsRetiring", "_retiring.RemoveAll(", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Sync", "Volatile.Write(ref _ports", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Sync", "_retiring.RemoveAll(", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Open", "_closed =", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Close", "_closed =", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Shutdown", "Volatile.Write(ref _ports", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "Shutdown", "_retiring.RemoveAll(", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "state", "StopMotorsNow", "_quiescedAll =", 1, "S carried state"),
            new("BlissBoxRuntime.cs", "clock", "StopMotorsNow", "Environment.TickCount64", 2, "A3 the app's answer to a provider"),
            new("BlissBoxRuntime.cs", "os", "StopMotorsNow", "Thread.Sleep", 1, "A3 the app's answer to a provider"),
        };

        // ── The scanner ───────────────────────────────────────────────────

        /// <summary>One occurrence the scan found.</summary>
        internal readonly record struct Hit(string File, string Category, string Member, string Token);

        private static readonly (string Category, Regex Pattern)[] Patterns =
        {
            ("clock", new Regex(
                @"System\.Diagnostics\.Stopwatch\.\w+|\bStopwatch\.\w+|\bStopwatch\b|\bGetTimestamp\b|\bElapsed\w*"
                + @"|\bDateTime\.(?:Now|UtcNow|Today)\b|\bEnvironment\.TickCount64\b|\bEnvironment\.TickCount\b"
                + @"|\bTickCount64\b|\bTickCount\b|\bQueryPerformance\w*|\bGetTickCount\w*|\btimeGetTime\b",
                RegexOptions.CultureInvariant)),
            ("random", new Regex(@"\bRandom\w*\b|\bGuid\.NewGuid\b|\bRandomNumberGenerator\b", RegexOptions.CultureInvariant)),
            ("os", new Regex(
                @"\bEnvironment\.\w+|\bDllImport\b|\bLibraryImport\b|\bextern\b|\bThread\.\w+|\bProcess\.\w+"
                + @"|\bRegistry\.\w+|\bGC\.\w+|\b[A-Z]\w*Provider\w*\b",
                RegexOptions.CultureInvariant)),
            // State one pass leaves for the next: a write to a field (named
            // _x or s_x) outside its declaration, a counter stepped on a
            // member (rt.FrameSeq++), and the atomic writes.
            ("state", new Regex(
                @"(?:\+\+|--)\s*\b(?:s_|_)[a-z]\w*"
                + @"|\b(?:s_|_)[a-z]\w*(?:\[[^\]\n]*\])*\s*(?:\+\+|--|(?:[-+*/|&^%]|<<|>>|\?\?)?=(?![=>]))"
                + @"|\b(?:s_|_)[a-z]\w*\.(?:Add|AddOrUpdate|GetOrAdd|TryAdd|TryRemove|TryUpdate|Remove\w*|Clear|Enqueue|TryDequeue|Dequeue|Push|Pop|Insert\w*|Set|Reset)\s*\("
                + @"|\b(?:Interlocked\.\w+|Volatile\.Write)\(\s*ref\s+[\w\.\[\]]+"
                + @"|\b\w+\.\w*Seq\w*\s*(?:\+\+|--|[-+]?=(?![=>]))",
                RegexOptions.CultureInvariant)),
        };

        private static readonly Regex StateField = new(@"(?:s_|_)[a-z]\w*", RegexOptions.CultureInvariant);

        private static readonly Regex TypeLine = new(
            @"^\s*(?:(?:public|private|internal|protected|static|readonly|sealed|abstract|partial)\s+)*(?:class|struct|enum|record|interface)\s+(\w+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex MemberLine = new(
            @"^\s*(?:(?:public|private|internal|protected|static|readonly|override|sealed|unsafe|extern|async|new|virtual|const|abstract)\s+)+"
            + @"(?:[\w<>\[\],\.\?\(\) ]+?\s+(\w+)\s*(?:<[^>]*>)?\s*(?:\(|\{|=>|=|;)|(\w+)\s*\()",
            RegexOptions.CultureInvariant);

        private static readonly Regex AutoProperty = new(@"\{\s*get;\s*set;\s*\}", RegexOptions.CultureInvariant);

        /// <summary>Every clock, random and callback token in the code of one
        /// file, with comments and string contents taken out first, each
        /// under the member whose declaration last came before it.</summary>
        internal static List<Hit> Scan(string fileName, string text)
        {
            var hits = new List<Hit>();
            string member = "(file)";
            foreach (string line in StripCode(text, keepStrings: false).Split('\n'))
            {
                var type = TypeLine.Match(line);
                var decl = MemberLine.Match(line);
                if (type.Success) member = type.Groups[1].Value;
                else if (decl.Success) member = decl.Groups[1].Success ? decl.Groups[1].Value : decl.Groups[2].Value;
                // A provider's own declaration is not a read of it.
                if (AutoProperty.IsMatch(line)) continue;
                var claimed = new List<(int Start, int End)>();
                foreach (var (category, pattern) in Patterns)
                {
                    foreach (Match m in pattern.Matches(line))
                    {
                        if (claimed.Any(c => m.Index < c.End && c.Start < m.Index + m.Length)) continue;
                        // A field's own declaration is not a write to it.
                        if (category == "state" && decl.Success && !type.Success
                            && StateField.Match(m.Value).Value == member)
                            continue;
                        claimed.Add((m.Index, m.Index + m.Length));
                        hits.Add(new Hit(fileName, category, member, m.Value));
                    }
                }
            }
            return hits;
        }

        /// <summary>What the scan found that the list does not hold at the
        /// listed count, and what the list holds that the scan no longer
        /// finds. Empty when the two agree.</summary>
        internal static List<string> Compare(IEnumerable<Hit> hits)
        {
            var found = hits.GroupBy(h => h).ToDictionary(g => g.Key, g => g.Count());
            var listed = Reads.ToDictionary(r => new Hit(r.File, r.Category, r.Member, r.Token), r => r.Count);
            var problems = new List<string>();
            foreach (var (hit, count) in found)
            {
                listed.TryGetValue(hit, out int want);
                if (count != want)
                    problems.Add($"unlisted or recounted: new(\"{hit.File}\", \"{hit.Category}\", \"{hit.Member}\", \"{hit.Token}\", {count}, \"?\") listed {want}");
            }
            foreach (var (hit, want) in listed)
            {
                if (!found.ContainsKey(hit))
                    problems.Add($"listed but gone: {hit.File} {hit.Category} {hit.Member} {hit.Token} x{want}");
            }
            return problems;
        }

        /// <summary>The text with comments blanked, and string and char
        /// literal contents blanked unless <paramref name="keepStrings"/>.
        /// Lengths and line breaks are kept. An interpolated string's holes
        /// stay code.</summary>
        internal static string StripCode(string text, bool keepStrings)
        {
            var o = text.ToCharArray();
            int n = text.Length, i = 0;
            void Blank(int a, int b)
            {
                for (int k = Math.Max(a, 0); k < b && k < n; k++)
                    if (o[k] != '\n' && o[k] != '\r') o[k] = ' ';
            }
            void BlankLiteral(int a, int b)
            {
                if (!keepStrings) Blank(a, b);
            }
            while (i < n)
            {
                char c = text[i];
                char nx = i + 1 < n ? text[i + 1] : '\0';
                if (c == '/' && nx == '/')
                {
                    int j = text.IndexOf('\n', i);
                    if (j < 0) j = n;
                    Blank(i, j);
                    i = j;
                    continue;
                }
                if (c == '/' && nx == '*')
                {
                    int j = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    j = j < 0 ? n : j + 2;
                    Blank(i, j);
                    i = j;
                    continue;
                }
                if (c == '\'')
                {
                    int j = i + 1;
                    if (j < n && text[j] == '\\') j += 2; else j++;
                    while (j < n && text[j] != '\'' && text[j] != '\n') j++;
                    if (j < n && text[j] == '\'')
                    {
                        BlankLiteral(i + 1, j);
                        i = j + 1;
                        continue;
                    }
                }
                bool opens = c == '"'
                    || ((c == '$' || c == '@') && (nx == '"'
                        || ((nx == '$' || nx == '@') && i + 2 < n && text[i + 2] == '"')));
                if (opens)
                {
                    int q = text.IndexOf('"', i);
                    string prefix = text.Substring(i, q - i);
                    bool interpolated = prefix.Contains('$');
                    bool verbatim = prefix.Contains('@');
                    int j = q + 1, start = j;
                    while (j < n)
                    {
                        char ch = text[j];
                        if (verbatim && ch == '"' && j + 1 < n && text[j + 1] == '"') { j += 2; continue; }
                        if (!verbatim && ch == '\\') { j += 2; continue; }
                        if (interpolated && ch == '{')
                        {
                            if (j + 1 < n && text[j + 1] == '{') { j += 2; continue; }
                            BlankLiteral(start, j);
                            int depth = 1, k = j + 1;
                            while (k < n && depth > 0)
                            {
                                if (text[k] == '"')
                                {
                                    int e = text.IndexOf('"', k + 1);
                                    if (e < 0) e = n;
                                    BlankLiteral(k + 1, e);
                                    k = e + 1;
                                    continue;
                                }
                                if (text[k] == '{') depth++;
                                else if (text[k] == '}') depth--;
                                k++;
                            }
                            j = k;
                            start = j;
                            continue;
                        }
                        if (ch == '"') break;
                        j++;
                    }
                    BlankLiteral(start, j);
                    i = j + 1;
                    continue;
                }
                i++;
            }
            return new string(o);
        }

        private static string MappingDir()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return Path.Combine(d.FullName, "PadForge.Engine", "Common", "Mapping");
        }

        private static string RepoDir() => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(MappingDir())));

        /// <summary>The app files whose code answers the library's callbacks,
        /// scanned whole.</summary>
        private static readonly string[] AppFiles = { "ControllerDatabaseMine.cs", "BlissBoxRuntime.cs" };

        private static Dictionary<string, string> ReadFiles()
        {
            var texts = Files.ToDictionary(f => f, f => File.ReadAllText(Path.Combine(MappingDir(), f)));
            foreach (var f in AppFiles)
                texts[f] = File.ReadAllText(Path.Combine(RepoDir(), "PadForge.App", "Common", "Input", f));
            texts["InputService.cs"] = ProviderBodies(File.ReadAllText(Path.Combine(RepoDir(), "PadForge.App", "Services", "InputService.cs")));
            return texts;
        }

        private static readonly Regex ProviderWiring = new(
            @"(?m)^[ \t]*(?:PadForge\.Engine\.Common\.Mapping\.)?(?:SourceCoercion|SourceEvaluator|SourceKindRuntime|BoundedReads)\.(\w+)\s*=(?!=)(?!\s*null\s*;)"
            + @"|(?m)^[ \t]*var\s+(\w+)\s*=\s*new\s+ProviderSnapshot<"
            + @"|(?m)^[ \t]*private\s+sealed\s+class\s+(ProviderSnapshot)<",
            RegexOptions.CultureInvariant);

        /// <summary>From InputService.cs, each statement that hands the
        /// mapping library a provider, each snapshot that keeps a provider's
        /// answers, and the snapshot's class, as members named after them.
        /// Comments and strings are blanked first. A pure function of the
        /// text.</summary>
        internal static string ProviderBodies(string text)
        {
            string code = StripCode(text, keepStrings: false);
            var o = new System.Text.StringBuilder();
            foreach (Match m in ProviderWiring.Matches(code))
            {
                string name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                bool type = m.Groups[3].Success;
                int depth = 0, i = m.Index, end = code.Length;
                bool opened = false;
                for (; i < code.Length; i++)
                {
                    char c = code[i];
                    if (c == '(' || c == '{' || c == '[') { depth++; opened = true; }
                    else if (c == ')' || c == '}' || c == ']')
                    {
                        depth--;
                        if (type && opened && depth == 0) { end = i + 1; break; }
                    }
                    else if (c == ';' && depth == 0 && !type) { end = i + 1; break; }
                }
                // The member is named wire_ and the provider, which the
                // provider pattern does not take for a read of it.
                o.Append("        private static void ").Append(type || m.Groups[2].Success ? name : "wire_" + name).Append("()\n        {\n");
                o.Append(type ? code.Substring(m.Index, end - m.Index).Replace("private sealed class", "            sealed_class") : code.Substring(m.Index, end - m.Index));
                o.Append("\n        }\n");
            }
            return o.ToString();
        }

        private static List<Hit> ScanAll(Dictionary<string, string> texts)
            => texts.SelectMany(kv => Scan(kv.Key, kv.Value)).ToList();

        // ── Tests ─────────────────────────────────────────────────────────

        [Fact]
        public void EveryClockRandomAndCallbackReadIsListed()
        {
            var problems = Compare(ScanAll(ReadFiles()));
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        [Fact]
        public void TheProviderWiringIsScanned()
        {
            string bodies = ReadFiles()["InputService.cs"];
            foreach (var name in new[] { "wire_GyroTuningProvider", "wire_GamepadPlacementProvider", "wire_SourceRestsAtZeroProvider",
                "wire_IsMouseDeviceProvider", "gyroTuningSnapshot", "ProviderSnapshot" })
                Assert.Contains("private static void " + name + "()", bodies);
            // The teardown that clears a provider is no answer.
            Assert.DoesNotMatch(@"Provider\s*=\s*null\s*;", bodies);
        }

        [Fact]
        public void AClockReadInAProviderTheWiringGainsFails()
        {
            const string text =
                "class InputService\n{\n    void Wire()\n    {\n"
                + "        PadForge.Engine.Common.Mapping.SourceCoercion.SomeNewProvider = slot =>\n"
                + "        {\n            return Environment.TickCount64 > 0;\n        };\n    }\n}\n";
            var problems = Compare(Scan("InputService.cs", ProviderBodies(text)));
            Assert.Contains(problems, p => p.Contains("\"wire_SomeNewProvider\"") && p.Contains("TickCount64"));
        }

        [Fact]
        public void ANewPassCounterFails()
        {
            var texts = ReadFiles();
            const string anchor = "long now = System.Diagnostics.Stopwatch.GetTimestamp();";
            int at = texts["BoundedReads.cs"].IndexOf(anchor, StringComparison.Ordinal) + anchor.Length;
            texts["BoundedReads.cs"] = texts["BoundedReads.cs"].Insert(at, "\n            _probePasses++;");
            var problems = Compare(ScanAll(texts));
            Assert.Contains(problems, p => p.Contains("\"Engaged\"") && p.Contains("_probePasses++"));
        }

        [Fact]
        public void ASecondClockReadInAListedMemberFails()
        {
            // Engaged already holds one listed GetTimestamp, so this checks
            // the count and not only the member.
            var texts = ReadFiles();
            const string anchor = "long now = System.Diagnostics.Stopwatch.GetTimestamp();";
            Assert.Contains(anchor, texts["BoundedReads.cs"]);
            int at = texts["BoundedReads.cs"].IndexOf(anchor, StringComparison.Ordinal) + anchor.Length;
            texts["BoundedReads.cs"] = texts["BoundedReads.cs"].Insert(at,
                "\n            long again = System.Diagnostics.Stopwatch.GetTimestamp();");
            var problems = Compare(ScanAll(texts));
            Assert.Contains(problems, p => p.Contains("\"Engaged\"") && p.Contains("GetTimestamp"));
        }

        [Fact]
        public void ANewCallbackReadInANewMemberFails()
        {
            var texts = ReadFiles();
            int at = texts["TargetKind.cs"].LastIndexOf('}');
            at = texts["TargetKind.cs"].LastIndexOf('}', at - 1);
            texts["TargetKind.cs"] = texts["TargetKind.cs"].Insert(at,
                "    public static class QuietProbe\n    {\n"
                + "        public static float Read() => SomeNewProvider?.Invoke() ?? 0f;\n    }\n");
            var problems = Compare(ScanAll(texts));
            Assert.Contains(problems, p => p.Contains("SomeNewProvider") && p.Contains("\"Read\""));
        }

        [Fact]
        public void AClockReadInACommentOrAStringIsNotCounted()
        {
            const string text =
                "class A\n{\n    // Stopwatch.GetTimestamp in a comment\n"
                + "    /* Environment.TickCount64 */\n"
                + "    private static string B() => \"DateTime.Now\" + $\"{Environment.TickCount64}\";\n}\n";
            var hits = Scan("A.cs", text);
            Assert.Single(hits);
            Assert.Equal(new Hit("A.cs", "clock", "B", "Environment.TickCount64"), hits[0]);
        }

        [Fact]
        public void EveryEnumInTheMappingFilesIsClassified()
        {
            var declared = new HashSet<string>();
            foreach (var text in ReadFiles().Values)
                foreach (Match m in Regex.Matches(StripCode(text, keepStrings: false), @"\benum\s+(\w+)"))
                    declared.Add(m.Groups[1].Value);
            var listed = Enums.Select(e => e.Declared).ToHashSet();
            Assert.True(declared.SetEquals(listed),
                "declared but not classified: " + string.Join(", ", declared.Except(listed))
                + ". classified but not declared: " + string.Join(", ", listed.Except(declared)));

            var assembly = typeof(SourceCoercion).Assembly;
            var problems = new List<string>();
            foreach (var (declaredName, typeName, members) in Enums)
            {
                var type = assembly.GetType(typeName, throwOnError: true);
                Assert.True(type.IsEnum, typeName);
                problems.AddRange(EnumMismatches(declaredName, Enum.GetNames(type), members));
            }
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        [Fact]
        public void ANewEnumMemberFails()
        {
            var (declaredName, typeName, members) = Enums.Single(e => e.Declared == "SourceType");
            var names = Enum.GetNames(typeof(SourceCoercion).Assembly.GetType(typeName, true)).Append("SomeNewFamily");
            Assert.Contains(EnumMismatches(declaredName, names, members), p => p.Contains("SomeNewFamily"));
        }

        private static IEnumerable<string> EnumMismatches(string enumName, IEnumerable<string> actual,
            Dictionary<string, string> classified)
        {
            var names = actual.ToHashSet();
            foreach (var name in names)
                if (!classified.TryGetValue(name, out var cls) || string.IsNullOrWhiteSpace(cls))
                    yield return $"{enumName}.{name} has no class";
            foreach (var name in classified.Keys)
                if (!names.Contains(name))
                    yield return $"{enumName}.{name} is classified but gone";
        }

        [Fact]
        public void EveryKindStringTheEvaluatorReadsIsClassified()
        {
            string code = StripCode(File.ReadAllText(Path.Combine(MappingDir(), "SourceEvaluator.cs")), keepStrings: true);
            var read = KindLiterals(code);
            Assert.NotEmpty(read);
            var unlisted = read.Where(k => !Kinds.ContainsKey(k)).ToList();
            var gone = Kinds.Keys.Where(k => !read.Contains(k)).ToList();
            Assert.True(unlisted.Count == 0 && gone.Count == 0,
                "read but not classified: " + string.Join(", ", unlisted) + ". classified but not read: " + string.Join(", ", gone));
        }

        [Fact]
        public void ANewKindStringFails()
        {
            var read = KindLiterals("switch (kind) { case \"Incremental\": break; case \"SomeNewKind\": break; }");
            Assert.Contains("SomeNewKind", read.Where(k => !Kinds.ContainsKey(k)));
        }

        /// <summary>The kind names the evaluator compares or switches on: the
        /// case labels and the literals beside a kind.</summary>
        private static HashSet<string> KindLiterals(string code)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(code,
                @"case\s+""(\w+)""\s*:|\bkind\s*[!=]=\s*""(\w+)""|\bkind\s*=\s*""(\w+)""|Kind\s+is\s+""(\w+)""(?:\s+or\s+""(\w+)"")*"
                + @"|Equals\(\s*(?:kind|source\.Kind|src\.Kind)\s*,\s*""(\w+)""|\?\?\s*""(\w+)""\s*\)"))
            {
                for (int g = 1; g < m.Groups.Count; g++)
                    foreach (Capture cap in m.Groups[g].Captures)
                        set.Add(cap.Value);
            }
            return set;
        }
    }
}
