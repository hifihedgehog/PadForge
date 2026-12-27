using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using PadForge.Engine.Common.BlissBox;
using PadForge.Engine.Data;

namespace PadForge.Engine.Common.Mapping
{
    /// <summary>
    /// Reads one <see cref="MappingSource"/> against a
    /// <see cref="CustomInputState"/> and coerces the per-source value
    /// into the target's natural range. Centralizes the
    /// source-type × target-type table from the multi-source recipe.
    ///
    /// <para>
    /// v1 supports the <c>Direct</c> source kind only. <c>Incremental</c>
    /// and <c>InvertOnHold</c> land in Commit 4 with a state-aware
    /// extension that wraps this helper.
    /// </para>
    /// </summary>
    public static class SourceCoercion
    {
        /// <summary>Source-type discriminator parsed out of the
        /// <see cref="MappingSource.Descriptor"/>.</summary>
        public enum SourceType
        {
            Unmapped,
            Button,
            Axis,
            Slider,
            PovDirection,
            TouchpadButton,  // "Touchpad N Click" / "Touchpad N Finger M Down"
            Gyro,            // "Gyro Pitch" / "Gyro Yaw" / "Gyro Roll"
            TouchpadGesture, // "Touchpad N <GestureName>" — one of the in-box
                             // names (SwipeUp / DoubleTap / Pinch / RadialZone8_3
                             // / Circle / ...) or "Custom_<UserName>" for a
                             // user-recorded template. PinchAxis / RotateAxis
                             // are continuous-axis variants; everything else
                             // is a one-shot button-fire descriptor.
            Motion,          // "Motion Gyro" / "Motion Accel" — bundled 3-axis
                             // sensor source. Used by motion-passthrough rows
                             // (target = MotionGyro / MotionAccel). The row's
                             // existence binds the device's sensor stream to
                             // the slot's motion channel; per-axis values are
                             // not coerced through this enum's scalar path.
            Midi,            // "Midi Note N" / "Midi CC N" / "Midi Pitch Bend"
                             // — read from CustomInputState.Midi (the full
                             // MIDI namespace sub-state), never the gamepad
                             // axis/button arrays.
            MouseCursor,     // "Mouse Position X" / "Mouse Position Y" (issue #107).
                             // Absolute desktop cursor position normalized to
                             // [-1..+1] per screen axis, read from the global
                             // MouseCursorProvider, not any device's axis array.
            IrPointer,       // "IR Pointer X" / "IR Pointer Y" (issue #146).
                             // Wii Remote IR-camera pointer, normalized to
                             // [-1..+1] per screen axis from the two sensor-bar
                             // dots. Read PER DEVICE from CustomInputState.Ir, so
                             // two remotes keep separate pointers.
            BalanceBoard,    // "Balance Total Weight" / "Balance Lean X" /
                             // "Balance Lean Y" (issue #146). Derived from the Wii
                             // Balance Board's four corner load cells (carried on
                             // the gamepad stick axes) plus the per-board kg
                             // calibration. Weight is unipolar [0..1]; lean is
                             // bipolar [-1..+1] center-of-gravity offset.
            JoyConIr,        // "IR Brightness" (issue #151). Right Joy-Con NIR
                             // camera average intensity, unipolar [0..1], read
                             // PER DEVICE from CustomInputState.JoyConIrIntensity.
                             // Covered sensor = bright = 1; uncovered = dark = 0,
                             // so it works as a cover button or proximity trigger.
            JoyCon2Mouse,    // "Mouse Motion X" / "Mouse Motion Y" (issue #154).
                             // Joy-Con 2 optical mouse sensor motion, bipolar
                             // [-1..+1] per-poll velocity, read PER DEVICE from
                             // CustomInputState.JoyCon2MouseDX/DY. Scaled to
                             // match a real mouse's motion axes (SdlMouseWrapper
                             // MotionScale) so both feel identical in the grid.
            MouseGesture,    // "Mouse Gesture Left/Right/Up/Down/Click" (issue
                             // #200). One-shot pulses from the hold-button-and-
                             // flick recognizer, read through
                             // MouseGestureFiredProvider like the touchpad
                             // gesture family.
            IrOffscreen,     // "IR Offscreen" (issue #203). Debounced
                             // NOT-Ir.Detected per device (the lightgun-reload
                             // mechanic); bool-natured, keyed by device GUID.
            FlickStick,      // "Flick Stick Right" / "Flick Stick Left" (#225).
                             // Whole-stick flick-stick read on a KbmMouseX row:
                             // Step 3 routes it to the exact-counts mouse lane
                             // via SourceKindRuntime.TickFlickStick instead of
                             // this enum's scalar coercion path (any other
                             // target reads it as 0). Leading 'F' keeps it
                             // clear of the I/H prefix grammar.
            TouchpadPointer, // "Touchpad N Pointer X/Y[ Left|Right]" (#9 B-15).
                             // ABSOLUTE finger-0 position on the pad (or on a
                             // region-windowed half), bipolar [-1..+1] where
                             // -1 = pad left/top edge. On a KbmMouseX/Y row
                             // Step 3 routes it to the absolute cursor channel
                             // (KbmRawState.MouseAbs*) exactly like the Wii
                             // "IR Pointer" family; no finger in the window
                             // reads 0 and the validity gate freezes the
                             // cursor. Leading 'T' keeps it clear of the I/H
                             // prefix grammar.
            MenuItem,        // "Menu {menuId} Item {k}" (#9 B-17 radial /
                             // touch menus). Fires while the menu runtime
                             // asserts the item (hold-shaped fire types) or
                             // within a commit's pulse window (one-shot fire
                             // types), read through MenuItemFiredProvider
                             // exactly like the touchpad-gesture family.
                             // Leading 'M' keeps it clear of the I/H prefix
                             // grammar.
            StickRing,       // "Gamepad LeftStickRing" / "Gamepad
                             // RightStickRing" (translator v17, Steam's
                             // joystick Outer Ring Binding). Deflection
                             // MAGNITUDE of the stick pair,
                             // sqrt(x*x + y*y) clamped to [0..1], read from
                             // the same canonical axis pair flick stick
                             // resolves (Left = Axis 0/1, Right = Axis 3/4).
                             // Bool read: outer = magnitude at or past the
                             // radius (per-source DeadZone percent), inner
                             // (Invert) = deflected but inside the radius.
                             // Lives in the "Gamepad " abstract namespace so
                             // the picker's any-device group and the
                             // gamepad-capability gate cover it. Leading 'G'
                             // keeps it clear of the I/H prefix grammar.
            GyroLean,        // "Gyro Lean X" / "Gyro Lean Y" (translator
                             // v26, Steam's gyro-hosted dpad and
                             // gyro_to_joystick_deflection). Sustained
                             // controller TILT from the low-passed
                             // accelerometer gravity direction, bipolar
                             // [-1..+1] where 90 degrees of tilt from the
                             // captured resting grip = full scale. X
                             // positive = right edge tilted down; Y
                             // positive = nose up (top edge toward the
                             // player), the same signs a physical stick
                             // reports (SDL +X right / +Y down), so the
                             // stick-dpad wedge table lowers onto it 1:1.
                             // Leading 'G' keeps it clear of the I/H
                             // prefix grammar.
            CapSense,        // "Gamepad LeftStickTouch" / "RightStickTouch"
                             // / "LeftGripTouch" / "RightGripTouch"
                             // (translator v26). Capacitive touch bools
                             // from the SDL fork's SDL_GetGamepadCapSense
                             // (stick tops and grip handles), read PER
                             // DEVICE from CustomInputState.CapSense.
                             // Lives in the "Gamepad " abstract namespace
                             // like StickRing. Leading 'G' keeps it clear
                             // of the I/H prefix grammar.
            Rumble,          // "Rumble Low" / "Rumble High" / "Rumble
                             // Trigger Left" / "Rumble Trigger Right"
                             // (issue #236). The four inbound game-feedback
                             // channels the SLOT's virtual controller
                             // receives, read through SlotRumbleProvider.
                             // SLOT-GLOBAL: unlike every family above this
                             // one never resolves per-device (a device-less
                             // slot still receives game feedback), so it
                             // must NOT join the "(Any device)" picker
                             // group, whose contract is per-device
                             // resolution (MappingDisplayResolver). v1
                             // consumes it from the dedicated feedback
                             // lane's four fixed voice bindings, not from
                             // user-authored rows. Leading 'R' keeps it
                             // clear of the I/H prefix grammar.
            NfcTag,          // "Any NFC Tag" / "NFC Tag N" (issue #241).
                             // NFC tag-present bools from the SDL fork's
                             // SDL_GetGamepadNfcTagUid, read PER DEVICE from
                             // CustomInputState.NfcTag. Button 0 = any tag,
                             // N = the tag whose NfcTagRegistry button is N.
                             // Leading 'A'/'N' keeps it clear of the I/H
                             // prefix grammar.
            VoicePhrase,     // "Any Voice Phrase" / "Voice Phrase N"
                             // (issue #317). Recognition pulses stamped by
                             // the App's VoicePulse into the pad's raw
                             // buttons at VoicePhraseButtonBase + N (0 =
                             // any phrase, N = the phrase's stable
                             // VoicePhraseRegistry button). Leading 'A'/'V'
                             // keeps it clear of the I/H prefix grammar.
            RingCon,         // "Ring-Con Squeeze" / "Ring-Con Pull"
                             // (hifihedgehog/SDL#33 Part 13). The ring's flex,
                             // unipolar [0..1] per direction, read PER DEVICE
                             // from CustomInputState.RingConStrain. Leading
                             // 'R' keeps it clear of the I/H prefix grammar.
            AnalogKey,       // "Analog Key N" (issue #468). One key's press
                             // depth on an analog keyboard, unipolar [0..1],
                             // read PER DEVICE from CustomInputState.AnalogKeys.
                             // Leading 'A' keeps it clear of the I/H prefix
                             // grammar.
            MouseTravel,     // "Mouse Travel X" / "Mouse Travel Y" (issue #600).
                             // A mouse's raw counts added up and held as a
                             // position, bipolar [-1..+1]. The position is
                             // kept in the slot's SourceKindRuntime, so
                             // SourceEvaluator reads it, and this class's own
                             // readers ask the app for it
                             // (TravelPositionProvider), at rest unwired.
                             // Leading 'M' keeps it clear of the I/H prefix
                             // grammar.
        }

        /// <summary>Sensitivity constant for gyro bipolar coercion.
        /// 500°/s rotation maps to ±1.0 deflection — users tune fine
        /// sensitivity at the target's existing curve / sensitivity
        /// knobs (LeftThumb sens for mouse, stick deadzone for stick).
        /// </summary>
        private const float GyroScale = 1.0f / (500f * (float)Math.PI / 180f);

        /// <summary>Per-source button threshold for gyro → button
        /// coercion: rotation magnitude (rad/s) above which the
        /// activator counts as "pressed." 30°/s ≈ a deliberate
        /// twist, not idle hand tremor.</summary>
        private static readonly float GyroButtonThreshold = 30f * (float)Math.PI / 180f;

        /// <summary>Static lookup hook so SourceCoercion can subtract
        /// per-(device, slot) at-rest gyro bias without taking a
        /// PadSetting reference (the Engine library is self-contained).
        /// The App layer wires this provider at startup from the per-
        /// slot PadSetting. Returns the three-axis bias tuple for the
        /// given (deviceGuid, slotIndex), or zero for unknown /
        /// uncalibrated (device, slot) pairs. NOTE: the per-source
        /// <c>Invert</c> toggle handles user-perception direction
        /// inversion — do NOT apply any cemuhook-style (-gx, gy, -gz)
        /// flip here. Those flips live exclusively in the DSU /
        /// MotionSnapshot aggregation path and would silently break
        /// user expectations if synced.</summary>
        public static Func<string, int, (float pitch, float yaw, float roll)> GyroBiasProvider { get; set; }

        /// <summary>At-rest bias for the AUX gyro (#252). Same
        /// (deviceGuid, slotIndex) key as <see cref="GyroBiasProvider"/> but
        /// a separately stored triple, because the left Joy-Con's drift is
        /// its own. Null leaves aux rates uncorrected, the honest default
        /// before a calibration pass has run.</summary>
        public static Func<string, int, (float pitch, float yaw, float roll)> GyroAuxBiasProvider { get; set; }

        /// <summary>v3.3 per-(device, slot) gyro tuning bundle. App
        /// layer wires <see cref="GyroTuningProvider"/> at startup with
        /// a lookup against the slot's <c>PadSetting</c> for the named
        /// device. Returned struct's fields:
        /// <list type="bullet">
        /// <item><c>SensH</c> / <c>SensV</c> — multipliers, default 1.0</item>
        /// <item><c>DeadZoneRadPerSec</c> — gyro deadzone, rad/s</item>
        /// <item><c>SmoothingAlpha</c> — EMA alpha 0–1, 0 = off</item>
        /// <item><c>Acceleration</c> — rate-dependent gain 0–2, 0 = off</item>
        /// <item><c>OutputCurve</c> — preset name (Linear / Aggressive /
        ///   Relaxed / Wide / ExtraWide)</item>
        /// <item><c>EasyAimStickThreshold01</c> — right-stick deflection
        ///   (0..1) below which gyro output is zeroed. 0 = always on.</item>
        /// </list>
        /// </summary>
        public struct GyroTuning
        {
            public float SensH;
            public float SensV;
            public float DeadZoneRadPerSec;
            public float SmoothingAlpha;             // legacy EMA (unused when the dual-threshold pair is active)
            public float Acceleration;
            public string OutputCurve;
            public float EasyAimStickThreshold01;
            // Which stick the Easy-Aim threshold gates on (issue #120):
            // "Right" (default), "Left", or "Either" (the larger of the
            // two deflections). Empty / unrecognized reads as "Right" for
            // back-compat with profiles saved before the selector existed.
            public string EasyAimStickSide;
            // Which component of the selected stick(s) the threshold gates
            // on (issue #120): "Full" (default, radial max(|x|,|y|), the
            // legacy behavior), "X"/"Y" (full horizontal/vertical), or
            // "XNeg"/"XPos"/"YNeg"/"YPos" (single direction: left/right/
            // down/up). Empty / unrecognized reads as "Full".
            public string EasyAimStickDirection;

            // Player / World space
            public string Space;                     // "Local" / "Player" / "World"
            public float PlayerYawRelax;
            public float WorldSideReduction;

            // dual-threshold smoothing
            public float TighteningRadPerSec;
            public float SmoothingThresholdRadPerSec;
            public float SmoothingWindowSeconds;

            // real-world calibration (0 = disabled)
            public float RealWorldCalibration;

            // aim-engage button — kept on the tuning bundle for back-
            // compat with consumers that still snapshot the configured
            // descriptor (e.g. the UI mirror). The evaluator no longer
            // reads these to gate; it reads AimEngageStateProvider for
            // the resolved per-slot bit (Hold/Toggle + macro OR-combined,
            // settled once per tick by InputManager.UpdateGyroEngageStates).
            public string AimEngageDevice;
            public string AimEngageDescriptor;

            // per-axis invert toggles (#321: yaw and roll split; the
            // Horizontal blend follows whichever component is dominant)
            public bool InvertPitch;
            public bool InvertYaw;
            public bool InvertRoll;

            // When true, this whole tuning chain is applied to the
            // virtual controller's motion passthrough (Sony report
            // packer + DSU broadcast), not only to gyro-as-mapping-
            // source reads. Default false. Fresh profiles relay the
            // raw sensor reading. See GetPassthroughGyro.
            public bool ApplyToPassthrough;

            // Compass-anchored yaw (#271 item 5, Switch 2 magnetometer
            // only). When true and MagHeadingProvider has a live heading
            // for the device, the emitted yaw rate carries a small
            // corrective term pulling the integrated yaw toward the
            // magnetic heading, so downstream integration is drift-free.
            // Default false.
            public bool CompassYaw;

            // How the controller is held (#392): "Pointing" (default),
            // "Sideways", or "Upright". Null or empty reads as Pointing.
            // Applied by RotateForGrip / GripAxis to the BODY sensor only.
            public string Grip;

            // Simulated pitch and roll (#472): when true, a device whose
            // gyro lacks axes its accelerometer can supply (the DualShock 3)
            // reads those axes from the accelerometer. Default false. The
            // smoothing time is the estimator's time constant, in seconds.
            public bool SimulateGyro;
            public float SimulationSmoothingSeconds;
        }

        /// <summary>Looks up the per-(device, slot) gyro tuning bundle
        /// from the slot's PadSetting. <paramref name="slotIndex"/>
        /// distinguishes the same device's tuning across different
        /// game-binding configurations.</summary>
        public static Func<string, int, GyroTuning> GyroTuningProvider { get; set; }

        /// <summary>Reads the slot's stick as signed (x, y) in -1..+1 so
        /// Easy Aim can gate on radial magnitude OR one direction (issue
        /// #120). App wires this against the slot's PRE-DEADZONE mapped
        /// sticks (per device, combined per axis), so the
        /// engage threshold can sit BELOW the stick's own deadzone and a
        /// micro-deflection activates gyro without moving the camera (the
        /// requester's dual-deadzone QoL; Steam gates on physical deflection
        /// the same way). XInput frame: x&gt;0 = right, x&lt;0 = left,
        /// y&gt;0 = up, y&lt;0 = down. Returns (0, 0) when slot is empty /
        /// state unavailable, and null when there is no such stick to push.
        /// The bool argument selects the stick:
        /// true = left, false = right.</summary>
        public static Func<int, bool, (float x, float y)?> SlotStickDeflectionProvider { get; set; }

        /// <summary>Set when a source's gyro passes an open Easy Aim gate, for
        /// the row that reads it: on the stick the gate looks at, the gyro's
        /// own turn is no push. A stick's row takes it back before it reads
        /// its sources, since buttons, triggers and the mouse read the gyro
        /// too.</summary>
        [ThreadStatic] public static bool PassedEasyAim;

        /// <summary>Synthetic touchpad pressure hook (#239). Pads without
        /// true analog pressure (DualShock 4, DualSense, Steam Controller
        /// 2015: SDL reports touch as pressure 1.0) can synthesize the
        /// DS2/DS3 three-stop curve: no touch = 0, touch = the configured
        /// level, pad CLICK = full. Returns (enabled, touchLevel01) per
        /// (deviceGuid, slotIndex, padIdx); disabled pairs pass the raw
        /// SDL pressure through. Applied at the MAPPING reads only, so
        /// the touchpad passthrough output keeps raw fidelity.</summary>
        public static Func<string, int, int, (bool Enabled, float TouchLevel01)> TouchpadSyntheticPressureProvider { get; set; }

        /// <summary>Applies the #239 synthetic-pressure curve to a raw
        /// pressure sample when the provider enables it for this
        /// (device, slot, pad).</summary>
        private static float ApplySyntheticPressure(
            TouchpadInputState pad, int fingerIdx, float raw,
            string deviceGuid, int slotIndex, int padIdx)
        {
            var p = TouchpadSyntheticPressureProvider;
            if (p == null) return raw;
            var (enabled, touchLevel) = p(deviceGuid ?? "", slotIndex, padIdx);
            if (!enabled) return raw;
            if (pad.Clicked) return 1f;
            if (pad.FingerDown[fingerIdx]) return touchLevel < 0f ? 0f : (touchLevel > 1f ? 1f : touchLevel);
            return 0f;
        }

        /// <summary>Slot-global inbound game-feedback hook (issue #236).
        /// Returns the packed <c>LfeOutputState</c> long (bits 0-15 low
        /// motor, 16-31 high motor, 32-47 left trigger, 48-63 right
        /// trigger, each 0..65535) the slot's virtual controller most
        /// recently RECEIVED from the game, or 0 for an empty / device-
        /// less / non-feedback slot. PROVENANCE CONTRACT: the App wires
        /// this to the controller-local raw pack the VC callbacks fill,
        /// never to FinalVibrationStates or any per-physical-device
        /// projection (test rumble, macro rumble, AudioBassDetector, and
        /// per-device gain/swap all live downstream and must not leak
        /// into the audio-routing read, or the shaker loop feeds itself).
        /// Slot-global by design: rumble does not resolve per-device, so
        /// the readers ignore DeviceGuid entirely and the family never
        /// joins the "(Any device)" picker group.</summary>
        public static Func<int, long> SlotRumbleProvider { get; set; }

        /// <summary>Reduces a stick's signed (x, y) to the 0..1 deflection
        /// the Easy-Aim threshold compares against, per the direction gate
        /// (issue #120). "Full" (default / empty / unrecognized) = radial
        /// max(|x|,|y|), matching the legacy gate. "X"/"Y" = full-axis
        /// magnitude. "XNeg"/"XPos"/"YNeg"/"YPos" = one direction, clamped
        /// to 0 so the opposite push never gates (x&gt;0 right, y&gt;0 up).</summary>
        private static float ApplyDirectionGate(float x, float y, string direction)
        {
            switch (direction)
            {
                case "X":    return x < 0 ? -x : x;
                case "Y":    return y < 0 ? -y : y;
                case "XNeg": return x < 0 ? -x : 0f;
                case "XPos": return x > 0 ?  x : 0f;
                case "YNeg": return y < 0 ? -y : 0f;
                case "YPos": return y > 0 ?  y : 0f;
                default:
                    // "Full" (default) is the original radial magnitude.
                    float ax = x < 0 ? -x : x;
                    float ay = y < 0 ? -y : y;
                    return ax > ay ? ax : ay;
            }
        }

        /// <summary>Resolves the Easy-Aim gating deflection (0..1) for the
        /// configured stick side and direction. "Left" / "Either" read
        /// accordingly; anything else (including "Right", empty, or null)
        /// reads the right stick so profiles saved before the selector
        /// existed keep their original right-stick behavior. "Either"
        /// applies the direction gate to each stick independently, then
        /// takes the larger. Returns 1f (gate fully open) when the provider
        /// is unwired, matching the prior <c>?? 1f</c> fallback, and when
        /// there is no such stick: a gate nothing can open would keep the
        /// gyro off for good.</summary>
        private static float ResolveStickDeflection(int slotIndex, string side, string direction)
        {
            var p = SlotStickDeflectionProvider;
            if (p == null) return 1f;
            bool either = string.Equals(side, "Either", StringComparison.OrdinalIgnoreCase);
            bool isLeft = string.Equals(side, "Left", StringComparison.OrdinalIgnoreCase);
            var left = either || isLeft ? p(slotIndex, true) : null;
            var right = either || !isLeft ? p(slotIndex, false) : null;
            if (left == null && right == null) return 1f;
            float l = left is { } ls ? ApplyDirectionGate(ls.x, ls.y, direction) : 0f;
            float r = right is { } rs ? ApplyDirectionGate(rs.x, rs.y, direction) : 0f;
            return l > r ? l : r;
        }

        /// <summary>— per-device gravity vector estimator. The app
        /// layer low-pass-filters <c>state.Accel[]</c> per device and
        /// exposes the smoothed result here. Returns the gravity-aligned
        /// vector in the controller's local frame. Used by Player
        /// Space / World Space gyro projection (slot-specific framing
        /// is applied downstream by the per-slot GyroTuning that
        /// consumes this vector). App returns <c>(0, 0, -1)</c> (flat,
        /// face-up) for unknown devices.</summary>
        public static Func<string, (float gx, float gy, float gz)> GravityProvider { get; set; }

        /// <summary>Polling-thread estimate for Gyro Tilt only. Null selects the
        /// existing accelerometer-only path. A zero sample means the gyro-capable
        /// device has not supplied a usable pose yet.</summary>
        public static Func<string, int, GyroTiltGravitySample?> GyroTiltGravityProvider { get; set; }

        /// <summary>True when a source rests at zero and travels one way, for
        /// (descriptor, deviceGuid): a gamepad trigger, a slider, an analog
        /// key, a VR trigger or grip. The App's activator test (#443). The
        /// Motion Pitch, Yaw and Roll rows read such a source one way (#475).
        /// Null reads every source centered.</summary>
        public static Func<string, string, bool> SourceRestsAtZeroProvider { get; set; }

        /// <summary>Simulated gyro rates per (deviceGuid, slotIndex) (#472),
        /// from the polling thread's accelerometer estimator. Null when the
        /// option is off for the pair or the device lacks no axis it can
        /// fill. The sample names the axes it supplies, in the sensor's own
        /// frame, before the grip.</summary>
        public static Func<string, int, SimulatedGyroSample?> SimulatedGyroProvider { get; set; }

        /// <summary>Puts the simulated rates (#472) on the axes they supply,
        /// over a debiased body reading in the sensor's frame. The Gyro group's
        /// readout calls it before the grip so it shows what
        /// <c>ReadCalibratedGyroRate</c> gives the mappings and the virtual
        /// controller.</summary>
        public static void ApplySimulatedGyro(string deviceGuid, int slotIndex,
            ref float pitch, ref float yaw, ref float roll)
        {
            var provider = SimulatedGyroProvider;
            if (provider == null || string.IsNullOrEmpty(deviceGuid)) return;
            if (!GetGyroTuning(deviceGuid, slotIndex).SimulateGyro) return;
            if (provider(deviceGuid, slotIndex) is not { } sim) return;
            if (sim.Covers(0)) pitch = sim.Pitch;
            if (sim.Covers(1)) yaw = sim.Yaw;
            if (sim.Covers(2)) roll = sim.Roll;
        }

        /// <summary>Twin of <see cref="GravityProvider"/> for the auxiliary
        /// (left-side) accelerometer (issue #199): the Nunchuk's own sensor on
        /// a Nunchuk-attached Wii Remote, or the left half of a combined
        /// Joy-Con pair. Smoothed over <c>CustomInputState.AccelAux</c>. Read by
        /// the "Motion Lean L" family AND, since #252, by the AUX GYRO's
        /// Player and World space projections. The rationale first written
        /// here was the reverse of the truth (audit 2026-07-25, G2): on a
        /// combined pair the primary gyro and the primary accel are both the
        /// RIGHT body, so projecting the LEFT half's gyro against primary
        /// gravity would reference the wrong controller entirely.</summary>
        public static Func<string, (float gx, float gy, float gz)> GravityProviderAux { get; set; }

        /// <summary>Compass yaw-correction RATE for the device (by GUID),
        /// rad/s, or null while the magnetometer stream is inactive,
        /// uncalibrated, or rejected for interference (#271 item 5). The
        /// App layer owns the timing: it integrates the device's raw yaw
        /// rate on its own tick (where dt is real), compares against the
        /// tilt-compensated heading, and publishes the small corrective
        /// rate that pulls the integral to the compass. This evaluator
        /// just ADDS it to the yaw lane when the tuning enables
        /// CompassYaw, so every consumer stays dt-free.</summary>
        public static Func<string, float?> CompassYawCorrectionProvider { get; set; }

        /// <summary>Tilt-compensated magnetic heading (#271 item 5),
        /// ported concept-for-concept from the cloned x-io Fusion
        /// reference (FusionCompass.c:24-29, NWU convention): west =
        /// normalize(cross(accel, mag)), north = normalize(cross(west,
        /// accel)), heading = atan2(west.x, north.x). Radians rather than
        /// the reference's degrees. Returns null when either vector is
        /// too short to normalize (free-fall accel or a zero mag sample),
        /// the reference's degenerate case. Pure; internal-visible for
        /// the unit tests via the public surface.</summary>
        public static float? ComputeTiltCompensatedHeading(
            float ax, float ay, float az, float mx, float my, float mz)
        {
            // west = cross(accel, mag)
            float wx = ay * mz - az * my;
            float wy = az * mx - ax * mz;
            float wz = ax * my - ay * mx;
            float wLen = (float)Math.Sqrt(wx * wx + wy * wy + wz * wz);
            if (wLen < 1e-6f) return null;
            wx /= wLen; wy /= wLen; wz /= wLen;
            // north = cross(west, accel)
            float nx = wy * az - wz * ay;
            float ny = wz * ax - wx * az;
            float nz = wx * ay - wy * ax;
            float nLen = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nLen < 1e-6f) return null;
            nx /= nLen;
            return (float)Math.Atan2(wx, nx);
        }

        /// <summary>Wraps an angle to [-pi, pi]. Public for the compass
        /// correction's callers and tests.</summary>
        public static float WrapToPi(float a)
        {
            while (a > (float)Math.PI) a -= 2f * (float)Math.PI;
            while (a < -(float)Math.PI) a += 2f * (float)Math.PI;
            return a;
        }

        /// <summary>The compass correction rate (#271 item 5): a
        /// proportional pull of the integrated yaw toward the magnetic
        /// heading, rad/s. Gain 0.5 1/s follows the x-io Fusion default
        /// AHRS gain (FusionAhrs.c settings default 0.5): strong enough
        /// to hold drift at zero, weak enough that a transient heading
        /// glitch cannot yank the aim. Pure; tested directly.</summary>
        public static float ComputeCompassCorrection(float headingRad, float integratedYawRad, float gain = 0.5f)
            => gain * WrapToPi(headingRad - integratedYawRad);

        /// <summary>Whether the device (by GUID) carries the aux (left
        /// Joy-Con) gyro. Gates the fused bare-family read (#271 item 6):
        /// CustomInputState.GyroAux is ALWAYS allocated, so a zeroed aux
        /// array cannot signal capability, and averaging against zeros
        /// would silently halve a non-pair's rates. Wired by the App
        /// layer from UserDevice.HasGyroAux.</summary>
        public static Func<string, bool> HasGyroAuxProvider { get; set; }

        /// <summary>— reads whether the given (deviceGuid,
        /// descriptor) is currently pressed on the named slot, on the
        /// half and in the direction the descriptor's prefix names. An
        /// empty guid reads every device of the slot that has the input.
        /// Used by the gyro "Aim Engage button" gate and the other
        /// activation inputs. App wires this against the per-device
        /// InputState bool reader.</summary>
        public static Func<string, string, int, bool> ButtonHeldProvider { get; set; }

        /// <summary>Reads an Up or Down key of an Incremental or Ramp source
        /// on the controller the key names (SourceKindRuntime.ReadKey), given
        /// the key's device guid, its descriptor and the slot. An empty guid
        /// reads any controller on the slot. The app wires it. An engine-only
        /// caller without it reads every key on the state in hand.</summary>
        public static Func<string, string, int, bool> KeyHeldProvider { get; set; }

        /// <summary>True while the input an Up or Down key reads on a device
        /// is held back from the mapping rows, given the slot, the device
        /// whose state the key is read on and the key's descriptor. The app
        /// wires it to the test its row loops put to a Direct source and to
        /// an Invert on Hold modifier: an input an activator reads, held
        /// while "Also Fire Activator's Own Mapping" is off, and the trigger
        /// a consuming macro eats. A key held back reads released
        /// (SourceKindRuntime.ReadKeyOn). Unwired, no key is held back.</summary>
        public static Func<int, string, string, bool> KeyHeldBackProvider { get; set; }

        /// <summary>— resolved Aim-Engage state for the slot. App
        /// runs the per-tick Hold/Toggle logic in
        /// <c>InputManager.UpdateGyroEngageStates</c> against the
        /// slot's configured engage button and mode, then OR-combines
        /// with the <c>SetGyroEngaged</c> macro action's per-slot bit.
        /// Returns true (always-on) when unwired or when no engage
        /// source is configured on the slot. Both gyro evaluators
        /// (mapping-row and motion passthrough) read this single
        /// resolved bit so the engage decision is consistent within
        /// a tick regardless of how many rows reference gyro.</summary>
        public static Func<int, bool> AimEngageStateProvider { get; set; }

        /// <summary>The polling rate, in passes a second. The
        /// dual-threshold smoothing buffer turns
        /// <c>GyroSmoothingWindowMs</c> into a sample count with it. The
        /// app answers the rate its loop runs at
        /// (<c>InputManager.PollingRateHz</c>). Unwired, a reader takes
        /// 60 Hz.</summary>
        public static Func<float> PollHzProvider { get; set; }

        /// <summary>Absolute desktop cursor position normalized to the [-1..+1]
        /// stick range per screen axis (issue #107), as <c>(normX, normY)</c>.
        /// Unclamped: the magnitude can exceed 1 toward the screen edges (the
        /// per-source <see cref="ReadTunedMouseCursor"/> applies sensitivity then
        /// clamps). Screen center reads (0, 0). The App layer's CursorControlService
        /// samples <c>GetCursorPos</c> at 200 Hz, normalizes against the primary
        /// monitor, and publishes here. Returns (0, 0) when unwired.</summary>
        public static Func<(float normX, float normY)> MouseCursorProvider { get; set; }

        /// <summary>Per-Wii-Balance-Board kg calibration (issue #146), keyed by the
        /// device GUID string. Returns a 12-float array laid out as four corners
        /// (TopLeft, BottomLeft, TopRight, BottomRight) × three reference points
        /// (Kg0, Kg17, Kg34), each the raw load-cell reading at 0/17/34 kg, or null
        /// when the board has not reported its calibration yet. The App layer parses
        /// it once from what the device answers
        /// (<see cref="ISdlInputDevice.BalanceCalibration"/>). A board shared from
        /// another PC answers what its owner read.
        /// <see cref="ReadTunedBalanceBoard"/> interpolates each
        /// raw corner to kg through this. Without it, both leans and Total Weight
        /// are made of the raw counts, each corner's own zero among them.</summary>
        public static Func<string, float[]> BalanceCalibrationProvider { get; set; }

        /// <summary>Per-(device, slot) Wii IR pointer tuning (issue #146 Pointer
        /// group), keyed by device GUID + VC slot so two virtual controllers
        /// sharing one remote keep independent pointer feel (stored on
        /// PadSetting like every other pad-page tunable). Returns the normalized
        /// vertical offset that compensates for the sensor bar sitting above or
        /// below the screen, and the 0..1 smoothing factor that low-passes the
        /// jittery camera. Grounded in Touchmote ScreenPositionCalculator.cs
        /// (the sensor-bar offsetY at 162-171 and the position smoothingBuffer).
        /// Returns (0, 0) when unset, i.e. no offset and no smoothing.</summary>
        public static Func<string, int, (float barOffset, float smoothing)> IrTuningProvider { get; set; }

        /// <summary>Per-(device, slot) Wii pointer mode (issue #203), same
        /// lookup shape as <see cref="IrTuningProvider"/>. Mode ints: 0 =
        /// Mouse (absolute, default), 1 = FpsMouse (velocity), 2 = Mouse43,
        /// 3 = Mouse169 (aspect border modes). fpsSpeed is the FPS Mouse
        /// speed knob (pixels per 10 ms at full deflection, lineage default
        /// 35). Returns (0, 35) when unset. Consumed by Step 3's KBM
        /// pointer path, never by the mapping sources, which read the raw
        /// pointer regardless of mode.</summary>
        public static Func<string, int, (int mode, float fpsSpeed)> IrPointerModeProvider { get; set; }

        // ── "IR Offscreen" (issue #203) ─────────────────
        // Debounced NOT-Ir.Detected, per device, so pointing away from the
        // sensor bar can drive a mapping or a shift-layer activator (the
        // lightgun-reload mechanic). The on-delay keeps single dropped
        // frames and the wrapper's no-report-yet guard from flickering a
        // whole button layer; coming back on-screen clears instantly. The
        // lineage's only temporal handling is fpsmouse's 1000/125 ms hold,
        // so the 150 ms here is a detection-layer debounce by design, not a
        // lineage constant. Keyed by device GUID: offscreen is physical,
        // one answer per remote no matter how many slots consume it.
        internal const int IrOffscreenDebounceMs = 150;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long>
            _irLastDetectedMs = new();

        /// <summary>The debounce decision, shared with the unit tests (the
        /// HoldEngaged idiom): detected refreshes the timestamp and reads
        /// on-screen; lost reads offscreen only after
        /// <paramref name="debounceMs"/> of sustained loss. A device that
        /// has never seen the bar (lastDetectedMs 0) reads offscreen
        /// immediately, matching the lineage's OutOfReach-starts-true.</summary>
        internal static bool ComputeIrOffscreen(bool detected, ref long lastDetectedMs,
            long nowMs, int debounceMs)
        {
            if (detected)
            {
                lastDetectedMs = nowMs;
                return false;
            }
            if (lastDetectedMs == 0) return true;
            return (nowMs - lastDetectedMs) >= debounceMs;
        }

        private static bool ReadIrOffscreen(CustomInputState state, MappingSource src, string deviceGuid)
        {
            string dev = deviceGuid ?? "";
            long last = _irLastDetectedMs.TryGetValue(dev, out var v) ? v : 0;
            bool off = ComputeIrOffscreen(state.Ir.Detected, ref last,
                Environment.TickCount64, IrOffscreenDebounceMs);
            _irLastDetectedMs[dev] = last;
            return off;
        }

        // Per-(device, slot, axis) EMA state for the IR pointer smoothing. The
        // smoothing must live at the slot-scoped read (not the per-device
        // wrapper) so each virtual controller's Pointer group setting applies
        // independently. Entries are removed on sight loss so a re-acquire
        // snaps instead of sliding in from stale, and the population is
        // bounded by (devices x slots x 2 axes). Seq gates the EMA to one
        // step per poll: a second row reading the same pointer axis (e.g.
        // an axis target plus a button-threshold target) re-serves the
        // frame's smoothed value instead of advancing the filter again.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            (string Dev, int Slot, char Axis), (float Value, ulong Seq)> _irEmaPrev = new();

        // Per-(device, slot, axis) last aim the IR pointer read returned while
        // the remote saw the sensor bar, after smoothing and before a source's
        // own sensitivity, so two rows with different sensitivities each hold
        // their own reading (#485). Sight loss serves it instead of center.
        // Touchmote's CalculateCursorPos returns lastPos
        // (ScreenPositionCalculator.cs 153-159), and Ryochan7's light-gun
        // fork skips its IR stick update, so the stick keeps its value
        // (ViGEmHandler.cs 340). That fork's light-gun stick pins to the
        // border instead (376-470), and the cursor here freezes (#203), so
        // the stick holds. Dropped on the touch-momentum tiers: with the
        // device (ForgetIrPointerForDevice, also on a new connection), on a
        // profile switch (ForgetIrPointer) and with a slot's rows
        // (ForgetIrPointerForSlot), and moved along with a controller that
        // gets another number (MoveSlot).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            (string Dev, int Slot, char Axis), float> _irHeld = new();

        /// <summary>Set on a thread that reads sources for a display off the
        /// poll thread. A read then steps nothing the poll thread owns: the
        /// IR pointer's held aim and smoothing, the gyro's two filters and
        /// the Joy-Con 2 mouse's velocity stay as the last pass left them.
        /// The live previews of the Sticks and Triggers groups read their
        /// rows on the UI thread.</summary>
        [ThreadStatic] private static bool _previewRead;

        /// <summary>Scopes <see cref="_previewRead"/> around a preview read, the
        /// <see cref="GyroMouseLaneScope"/> pattern.</summary>
        public readonly struct PreviewReadScope : IDisposable
        {
            private readonly bool _prev;
            public PreviewReadScope(bool preview) { _prev = _previewRead; _previewRead = preview; }
            public void Dispose() => _previewRead = _prev;
        }

        /// <summary>Full-scale weight (kg) that maps Total Weight to 1.0. A normal
        /// adult stays well under this, so the normalized source keeps useful
        /// resolution.</summary>
        public const float BalanceMaxKg = 150f;

        private static GyroTuning GetGyroTuning(string deviceGuid, int slotIndex)
        {
            var provider = GyroTuningProvider;
            if (provider == null || string.IsNullOrEmpty(deviceGuid))
                return new GyroTuning
                {
                    SensH = 1f, SensV = 1f, OutputCurve = "Linear",
                    Space = "Local", PlayerYawRelax = 1.41f, WorldSideReduction = 0.125f,
                    TighteningRadPerSec = 0f, SmoothingThresholdRadPerSec = 0f, SmoothingWindowSeconds = 0.05f,
                    RealWorldCalibration = 0f,
                    ApplyToPassthrough = false,
                };
            return provider(deviceGuid, slotIndex);
        }

        // ── Poll-frame gate for the smoothing / delta caches ──
        // Every cache in this class that carries state ACROSS polls
        // (smoothing rings, EMAs, previous-position stores) must advance
        // exactly once per poll, no matter how many mapping rows read the
        // same source. The polling loop calls BeginPollFrame() once per
        // tick; each cache compares its stored sequence and re-serves the
        // frame's value on repeat reads. Without this, every extra row
        // advanced the shared state again: two gyro rows halved the
        // smoothing window the Gyro group promised (the passthrough path's
        // "pt" key suffix guarded exactly this collision against the
        // mapping path, but mapping rows collided with each other), and a
        // second relative-touchpad row consumed the first one's delta.
        // Polling thread only, like the caches it gates.
        private static ulong _pollFrameSeq = 1; // starts at 1 so "seq 0" means never-seen

        // The poll run that owns the frame bookkeeping below. Stop retires a
        // poll loop that outlives its join by generation, but the retired
        // loop runs on to its next check, and a check made before the
        // retirement can be stale by the time the bookkeeping runs: drained
        // by a retired loop, an IR forget landed between the current run's
        // X and Y reads. So InputManager.Start registers each run here before
        // it starts the run's thread (BeginPollRun), and BeginPollFrame checks
        // the run under the same lock. Static, as the caches are, so a newer
        // InputManager's run replaces an older one's too.
        private static readonly object _pollRunLock = new();
        private static int _pollRun;
        private static int _pollRunCount;

        /// <summary>Registers a new poll run as the owner of the frame
        /// bookkeeping and returns its token for
        /// <see cref="BeginPollFrame(int)"/>. InputManager.Start calls it
        /// before it starts the poll thread, so runs register in the order
        /// they start. From then on, an older run's frames change nothing
        /// here, and the old loop's thread no longer counts as the poll
        /// thread: no thread does until the new run begins its first
        /// frame.</summary>
        public static int BeginPollRun()
        {
            lock (_pollRunLock)
            {
                _pollRun = ++_pollRunCount;
                System.Threading.Volatile.Write(ref _pollThreadId, 0);
                return _pollRun;
            }
        }

        /// <summary>The rate the per-pass rules here were written at: 1000
        /// passes a second, the fastest the engine ran until its rate was
        /// set in passes a second (2026-11).</summary>
        public const int ReferencePassHz = 1000;

        /// <summary>One pass at <see cref="ReferencePassHz"/>. A rule that
        /// spends a reading once a pass does, over a shorter pass, what it
        /// did over this one.</summary>
        public const double ReferencePassSeconds = 1.0 / ReferencePassHz;

        // The length of the frame under way at any rate but ReferencePassHz,
        // and 0 at that rate. Poll thread only, as the caches it serves are.
        private static double _passSeconds;

        // The same for a frame shorter than ReferencePassSeconds, and 0 for a
        // longer one.
        private static double _shortPassSeconds;

        /// <summary>Begins a frame outside a poll run: the tests and tools,
        /// which own the bookkeeping outright.</summary>
        public static void BeginPollFrame() => BeginPollFrame(0);

        /// <summary>Begins a poll frame at <see cref="ReferencePassHz"/> for
        /// the run holding <paramref name="run"/>.</summary>
        public static void BeginPollFrame(int run) => BeginPollFrame(run, 0);

        /// <summary>Begins a poll frame for the run holding
        /// <paramref name="run"/>, or for any caller with 0. A run a newer one
        /// replaced advances no frame, claims no poll thread and applies no
        /// IR forgets. <paramref name="passSeconds"/> is the frame's length
        /// when the app polls at another rate than
        /// <see cref="ReferencePassHz"/>, and 0 at that rate. A finger's
        /// movement on a scroll row is spent as on the reference pass, and on
        /// a shorter frame the legacy gyro smoothing keeps its time.</summary>
        public static void BeginPollFrame(int run, double passSeconds)
        {
            lock (_pollRunLock)
            {
                if (run != 0 && run != _pollRun) return;
                _pollFrameSeq++;
                _passSeconds = passSeconds > 0 ? passSeconds : 0;
                _shortPassSeconds = _passSeconds < ReferencePassSeconds ? _passSeconds : 0;
                System.Threading.Volatile.Write(ref _pollThreadId, Environment.CurrentManagedThreadId);
                // The IR pointer forgets other threads asked for (PostIrForget),
                // at the boundary, after this thread's reads of the frame they
                // were asked in.
                while (_irForgetsPending.TryDequeue(out var forget))
                    ApplyIrForget(forget.Kind, forget.Dev, forget.Slot);
            }
        }

        // dual-threshold gyro smoothing buffer. Keyed by
        // (deviceGuid, slotIndex). Single-threaded (polling thread only).
        // Keyed (deviceGuid, slot, aux). The aux member replaced a "|aux"
        // string suffix (audit 2026-07-25, C5): the suffix allocated per
        // call on the poll path, which this file's own key comments forbid.
        // Fourth tuple element is the CHANNEL: 0 = gyro mapping, 1 = passthrough
        // aim, 2 = passthrough roll. It exists so callers stop composing a
        // string key to separate those lanes. The passthrough caller used to
        // build (deviceGuid + "pt") and then (that + "roll") on every call,
        // which is two string allocations per tick per device on the poll
        // path: exactly the shape the comment on _gyroSmoothingState says
        // earlier rounds banned, in the same file.
        private static readonly Dictionary<(string, int, bool, int), GyroRing> _gyroRings = new();

        /// <summary>One key's smoothing window: its samples, where the next
        /// goes, and the poll frame that last advanced it. One object a key,
        /// so a read looks its key up once. The three tables this replaces
        /// hashed the key's device string up to five times a read.</summary>
        private sealed class GyroRing
        {
            public (float x, float y)[] Samples;
            public int Head;
            public ulong FrameSeq;

            /// <summary>The samples' sums, kept as samples come and go, so
            /// a read costs the same at any window. Summed afresh on every
            /// read, the default 50 ms window was 50 samples a read at 1000
            /// passes a second and 500 at 10000.</summary>
            public double SumX, SumY;

            /// <summary>Takes the sums from the samples again. Once a turn
            /// of the ring, so the rounding of one add never stays in
            /// them.</summary>
            public void Resum()
            {
                double x = 0, y = 0;
                var samples = Samples;
                for (int i = 0; i < samples.Length; i++) { x += samples[i].x; y += samples[i].y; }
                SumX = x;
                SumY = y;
            }
        }

        // Internal for the poll-frame-gate test pins (PadForge.Tests).
        internal static (float, float) ApplyDualThresholdSmoothing(
            string deviceGuid, int slotIndex, float yaw, float pitch, GyroTuning tuning, bool aux = false,
            int channel = 0)
        {
            float bottom = tuning.TighteningRadPerSec;
            float top    = tuning.SmoothingThresholdRadPerSec;
            // Disabled (both zero) → pass through.
            if (bottom <= 0f && top <= 0f) return (yaw, pitch);

            float mag = (float)System.Math.Sqrt(yaw * yaw + pitch * pitch);
            float immediate = top <= bottom
                ? (mag < bottom ? 0f : 1f)
                : System.Math.Clamp((mag - bottom) / (top - bottom), 0f, 1f);
            float smooth = 1f - immediate;

            float hz = PollHzProvider?.Invoke() ?? 60f;
            int N = (int)System.Math.Max(1, tuning.SmoothingWindowSeconds * hz);

            // The aux gyro (#252) shares the device GUID with the primary,
            // so it takes its own ring: a shared key would let one sensor
            // consume the other's window and its once-per-poll advance.
            // aux rides the key tuple, zero-alloc (audit 2026-07-25, C5).
            var key = (deviceGuid ?? "", slotIndex, aux, channel);
            // A preview off the poll thread reads the window and adds no
            // sample (PreviewReadScope).
            if (_previewRead)
                return _gyroRings.TryGetValue(key, out var seen) && seen.Samples?.Length == N
                    ? ((float)(seen.SumX / N) + yaw * immediate, (float)(seen.SumY / N) + pitch * immediate)
                    : (yaw, pitch);
            if (!_gyroRings.TryGetValue(key, out var ring))
                _gyroRings[key] = ring = new GyroRing();
            if (ring.Samples == null || ring.Samples.Length != N)
            {
                ring.Samples = new (float x, float y)[N];
                ring.Head = 0;
                ring.SumX = ring.SumY = 0;
            }
            // Advance the ring once per poll, not once per mapping row: the
            // buffer is sized as window-seconds x polls, so a second row
            // pushing the same device sample again halved the wall-clock
            // span the window covered. Repeat reads in the same poll refresh
            // the head slot in place (their smooth weighting may differ,
            // e.g. a roll-source row) without advancing.
            if (ring.FrameSeq != _pollFrameSeq)
            {
                ring.FrameSeq = _pollFrameSeq;
                ring.Head = (ring.Head + 1) % N;
                if (ring.Head == 0) ring.Resum();
            }
            var left = ring.Samples[ring.Head];
            float sx = yaw * smooth, sy = pitch * smooth;
            ring.Samples[ring.Head] = (sx, sy);
            ring.SumX += (double)sx - left.x;
            ring.SumY += (double)sy - left.y;

            return ((float)(ring.SumX / N) + yaw * immediate, (float)(ring.SumY / N) + pitch * immediate);
        }

        /// <summary>Normalizes the gravity vector the space projections
        /// consume. GamepadMotion.hpp's CalculateWorldSpaceGyro /
        /// PlayerSpace math assumes UNIT gravity, and the no-data sentinel
        /// (0, 0, -1) is unit length, but the live provider stores the
        /// EMA-filtered accelerometer in m/s2 (InputService writes
        /// st.Accel straight through), so real gravity arrived about 9.8x
        /// too long. Player space then saturated its own
        /// Math.Min(|worldYaw|, yzMag) clamp and returned full local yaw
        /// magnitude instead of the projected fraction, defeating the point
        /// of the projection; world space scaled its yaw the same way.
        /// Zero-length input falls back to the sentinel (round 34).</summary>
        private static (float x, float y, float z) NormalizeGravity(float gx, float gy, float gz)
        {
            float len = (float)Math.Sqrt(gx * gx + gy * gy + gz * gz);
            if (len < 1e-6f) return (0f, 0f, -1f);
            return (gx / len, gy / len, gz / len);
        }

        /// <summary>GamepadMotionHelpers' projections take gravity pointing
        /// down, Grav = accelNorm * -gravityLength (GamepadMotion.hpp:635),
        /// and the provider holds the accelerometer's reading, which points
        /// up. Fed the reading as it was, a flat pad turning left read the
        /// opposite way in Player and World space to Local. Normalizing
        /// first keeps the no-data fallback in the reading's convention, an
        /// upright pad, as Motion Lean reads it (ReadMotionLeanValue).</summary>
        private static (float x, float y, float z) GravityDown(float gx, float gy, float gz)
        {
            var up = NormalizeGravity(gx, gy, gz);
            return (-up.x, -up.y, -up.z);
        }

        /// <summary>Player Space projection. Yaw is projected onto
        /// the controller's gravity-vertical axis, and pitch stays local.
        /// Mirrors GamepadMotion.hpp:CalculatePlayerSpaceGyro. The
        /// gravX argument is unused (the player-space formula only
        /// needs gravity's Y and Z components) but kept in the
        /// signature for symmetry with WorldSpaceProject.</summary>
        private static (float yaw, float pitch) PlayerSpaceProject(
            float gPitch, float gYaw, float gRoll,
            float _gravX, float gravY, float gravZ, float yawRelax)
        {
            var gn = GravityDown(_gravX, gravY, gravZ);
            gravY = gn.y; gravZ = gn.z;
            // worldYaw = -(gravY * gyroY + gravZ * gyroZ)
            float worldYaw = -(gravY * gYaw + gravZ * gRoll);
            float worldSign = worldYaw < 0f ? -1f : 1f;
            float yzMag = (float)Math.Sqrt(gYaw * gYaw + gRoll * gRoll);
            float yawOut = worldSign * Math.Min(Math.Abs(worldYaw) * yawRelax, yzMag);
            return (yawOut, gPitch);
        }

        /// <summary>World Space projection. Both yaw and pitch
        /// projected onto world axes. Mirrors
        /// GamepadMotion.hpp:CalculateWorldSpaceGyro.</summary>
        private static (float yaw, float pitch) WorldSpaceProject(
            float gPitch, float gYaw, float gRoll,
            float gravX, float gravY, float gravZ, float sideReduce)
        {
            var gnw = GravityDown(gravX, gravY, gravZ);
            gravX = gnw.x; gravY = gnw.y; gravZ = gnw.z;
            float worldYaw = -gravX * gPitch - gravY * gYaw - gravZ * gRoll;

            // pitchAxis = (1 - gravX*gravX, -gravY*gravX, -gravZ*gravX), normalized
            float pxX = 1f - gravX * gravX;
            float pxY = -gravY * gravX;
            float pxZ = -gravZ * gravX;
            float pxLenSq = pxX * pxX + pxY * pxY + pxZ * pxZ;
            float pitchOut = 0f;
            if (pxLenSq > 0f)
            {
                float inv = 1f / (float)System.Math.Sqrt(pxLenSq);
                pxX *= inv; pxY *= inv; pxZ *= inv;
                float flatness = System.Math.Abs(gravY);
                float upness   = System.Math.Abs(gravZ);
                float maxFU    = System.Math.Max(flatness, upness);
                float reduction = sideReduce <= 0f
                    ? 1f
                    : System.Math.Clamp((maxFU - sideReduce) / sideReduce, 0f, 1f);
                pitchOut = reduction * (pxX * gPitch + pxY * gYaw + pxZ * gRoll);
            }
            return (worldYaw, pitchOut);
        }

        // Per-(device, slot) EMA smoothing state for gyro rates.
        // Single-threaded (polling thread is the only reader/writer for
        // binding-layer gyro reads); a stale read post-recalibration
        // self-heals in 1/(1-α) frames so no explicit clear is required.
        // Keyed by device AND slot because SmoothingAlpha is a per-(device,
        // slot) PadSetting: one device mapped to two slots with different
        // alphas must not share (and double-advance) one EMA state.
        private sealed class GyroEmaState
        {
            // Nine lanes: 0/1/2 the fused bare family's pitch/yaw/roll,
            // 3/4/5 the aux gyro's (#252), 6/7/8 the explicit right
            // family's (#271 item 6). All three share the device GUID, so
            // without its own lanes a family would either share another's
            // filter state or, worse, index past the array and read back
            // UNSMOOTHED while looking wired. The right family was added to
            // the lane math and not to this array, so it took the second
            // half of that: the bounds guard returned the raw rate and the
            // smoothing the profile asked for never ran.
            public readonly float[] Values = new float[9];
            public readonly ulong[] Seq = new ulong[9];
        }
        // Tuple key, NOT a composed string: the lookup below runs per axis
        // per gyro row per poll (up to 10,000 a second), and building
        // "guid|slot" there allocated a string every single call. Same
        // per-tick-allocation pattern earlier rounds banned elsewhere
        // (round 34). The tuple also makes the slot prune below an equality
        // check instead of parsing the key's tail.
        // Channel rides the tuple for the same reason the ring buffers'
        // does: the passthrough lane used to pass a COMPOSED key string here
        // to separate itself from the gyro-mapping lane, allocating per tick.
        private static readonly Dictionary<(string Device, int Slot, int Channel), GyroEmaState> _gyroSmoothingState = new();

        /// <summary>Zeroes every accumulated gyro-rate reference held for a
        /// slot (the GyroRecenter macro action, issue #9 wave 1b): the
        /// dual-threshold smoothing rings and the per-axis EMA histories for
        /// every (device, slot) pair on the slot. Both caches are polling-
        /// thread-only, so callers MUST be on the polling thread (the macro
        /// evaluator is). Cleared entries rebuild lazily from the next
        /// sample, exactly like a fresh (device, slot) pair.</summary>
        public static void ResetGyroAimStateForSlot(int slotIndex)
        {
            List<(string, int, bool, int)> deadRings = null;
            foreach (var k in _gyroRings.Keys)
                if (k.Item2 == slotIndex) (deadRings ??= new()).Add(k);
            if (deadRings != null)
                foreach (var k in deadRings) _gyroRings.Remove(k);

            List<(string Device, int Slot, int Channel)> deadEma = null;
            foreach (var k in _gyroSmoothingState.Keys)
            {
                if (k.Slot == slotIndex)
                    (deadEma ??= new()).Add(k);
            }
            if (deadEma != null)
                foreach (var k in deadEma) _gyroSmoothingState.Remove(k);
        }

        // Internal for the poll-frame-gate test pins (PadForge.Tests).
        internal static float ApplyGyroSmoothing(string deviceGuid, int slotIndex, int axis, float rawRate, float alpha, int channel = 0)
        {
            if (alpha <= 0f) return rawRate;
            if (alpha > 0.99f) alpha = 0.99f; // pinning at 1 freezes the output
            var key = (deviceGuid ?? "", slotIndex, channel);
            // A preview off the poll thread reads the filter and takes no
            // step (PreviewReadScope).
            if (_previewRead)
                return _gyroSmoothingState.TryGetValue(key, out var seen) && (uint)axis < (uint)seen.Values.Length
                    ? seen.Values[axis] : rawRate;
            if (!_gyroSmoothingState.TryGetValue(key, out var st))
            {
                st = new GyroEmaState();
                _gyroSmoothingState[key] = st;
            }
            if (axis < 0 || axis >= st.Values.Length) return rawRate;
            // One EMA step per poll per axis: a second mapping row reading
            // the same axis in the same poll gets the already-smoothed value
            // instead of advancing the filter again (which effectively
            // squared alpha and weakened smoothing per extra row).
            if (st.Seq[axis] == _pollFrameSeq) return st.Values[axis];
            st.Seq[axis] = _pollFrameSeq;
            // The weight is what one reference pass keeps. A shorter pass
            // keeps its share of that, so the filter settles in the same
            // time: at 10000 passes a second the bare weight settled ten
            // times sooner and smoothed a tenth as much.
            if (_shortPassSeconds > 0)
                alpha = MathF.Pow(alpha, (float)(_shortPassSeconds / ReferencePassSeconds));
            st.Values[axis] = st.Values[axis] * alpha + rawRate * (1f - alpha);
            return st.Values[axis];
        }

        /// <summary>Stick-read deadzone geometry (translator v25, Steam's
        /// deadzone_shape on the stick-hosted mouse modes). The rescale is
        /// the scaled-radial remap over [inner, outer]: magnitudes at or
        /// below the inner radius read 0, the inner..outer band remaps to
        /// the full 0..1 output, and the tested magnitude is the PAIR
        /// magnitude for shape 2 (Steam Circle: the companion axis joins
        /// the test, Axis 0/1 and 3/4 pairs) or this axis's own magnitude
        /// for shape 1 (Steam Cross / Square, the per-axis check, the
        /// engine's Axial convention). Inner rides
        /// ParamStickDeadZoneInner (its own field: DeadZone's 50 default
        /// is the button coercion's threshold sentinel, not an analog
        /// radius), outer rides ParamRangeOuter (consumed here, see
        /// ApplyCurveRangeShaping). An axis without a known companion
        /// falls back to the axial test.</summary>
        private static float ApplyStickDeadZoneShape(CustomInputState state, MappingSource src,
            int idx, float axisValue)
        {
            double innerRaw = src.ParamStickDeadZoneInner;
            float inner = innerRaw > 0.0 && innerRaw < 1.0 ? (float)innerRaw : 0f;
            double outerRaw = src.ParamRangeOuter;
            float outer = outerRaw > 0.0 && outerRaw < 1.0 ? (float)outerRaw : 1f;
            if (inner <= 0f && outer >= 1f) return axisValue; // nothing to shape

            float mag = Math.Abs(axisValue);
            if (src.ParamStickDeadZoneShape == 2)
            {
                int companion = idx switch { 0 => 1, 1 => 0, 3 => 4, 4 => 3, _ => -1 };
                if (companion >= 0 && companion < CustomInputState.MaxAxis)
                {
                    float other = Math.Max(-1f, Math.Min(1f,
                        CountsFromRest(state.Axis[companion]) / 32767f));
                    mag = (float)Math.Sqrt(axisValue * axisValue + other * other);
                    if (mag > 1f) mag = 1f;
                }
            }
            if (mag <= inner) return 0f;
            float band = Math.Max(outer - inner, 0.0001f);
            float shaped = Math.Min(1f, (mag - inner) / band);
            // Rescale the axis by shaped/mag so the vector direction is
            // preserved (the scaled-radial remap); the axial case reduces
            // to the plain 1-D remap since mag IS |axisValue| there.
            return axisValue * (shaped / mag);
        }

        // Public (was private) for the App layer's pressure-scaled turbo
        // (#290), which shapes a 0..1 pressure with the same curve vocabulary
        // instead of duplicating these switch arms. (Engine has no
        // InternalsVisibleTo for the App assembly.)
        public static float ApplyOutputCurve(float normalized, string curveName)
        {
            // normalized is in [-1..+1] before the caller's clamp.
            // Curves preserve sign and map |x| → |y| in [0..1].
            if (string.IsNullOrEmpty(curveName) || curveName == "Linear") return normalized;
            float sign = normalized < 0 ? -1f : 1f;
            float abs = normalized < 0 ? -normalized : normalized;
            float shaped = curveName switch
            {
                "Aggressive" => abs * abs,                                          // x²: slow stays slow
                "Relaxed"    => (float)System.Math.Sqrt(abs),                       // √x: slow amplifies
                "Wide"       => (float)System.Math.Pow(abs, 1.5),                   // between linear and aggressive
                "ExtraWide"  => (float)System.Math.Pow(abs, 2.5),                   // more than aggressive
                _            => abs,
            };
            return sign * shaped;
        }

        /// <summary>Per-source response-curve / outer-range shaping
        /// (translator v11, the Workshop channel for Steam's curve cluster).
        /// Order is outer range FIRST, then exponent: Steam remaps the
        /// deflection so full output lands at the outer radius, then shapes
        /// the remapped 0..1 value. Sign is extracted once and re-applied to
        /// the shaped magnitude; a second sign operation here would recreate
        /// the multi-layer sign bug. Both params 0 (the serialized default)
        /// returns the input unchanged, as does exponent 1 with no outer.
        /// <paramref name="endless"/> is the gyro's mouse lane: a value over 1
        /// is a turn past the reference rate there, and the Anti-Deadzone's
        /// floor leaves it alone. The Outer Range is where the output is full,
        /// so it ends every lane.</summary>
        private static float ApplyCurveRangeShaping(float v, MappingSource src,
            CustomInputState state = null, int pairIdx = -1, bool endless = false)
        {
            double outer = src.ParamRangeOuter;
            double exponent = src.ParamCurveExponent;
            double anti = src.ParamAntiDeadzone;
            // v25: a stamped stick deadzone geometry consumes the outer
            // range inside ApplyStickDeadZoneShape (radially over the
            // pair, or per axis beside the inner radius), so the scalar
            // tail must not rescale it a second time.
            bool hasOuter = outer > 0.0 && outer < 1.0 && src.ParamStickDeadZoneShape == 0;
            bool hasCurve = exponent > 0.0 && exponent != 1.0;
            bool hasAnti = anti > 0.0 && anti < 1.0;
            if (!hasOuter && !hasCurve && !hasAnti) return v;
            float mag = v < 0f ? -v : v;
            if (mag <= 0f) return 0f;
            if (hasOuter) mag = Math.Min(1f, mag / (float)outer);
            if (hasCurve) mag = (float)Math.Pow(mag, exponent);
            // Anti-deadzone (v18): a floor added to the output response,
            // after the exponent so the floor is exact at every curve.
            if (hasAnti)
            {
                if (!endless) mag = Math.Min(1f, mag);
                // Radial floor for a declared pair (#330): when the row
                // stamps the Steam Circle geometry (shape 2) and the read
                // is a full stick axis, floor the PAIR magnitude and scale
                // this axis by the result, direction preserved. The
                // companion runs through the same shape and curve so the
                // magnitude matches what its own row emits. The scalar
                // floor forbade the per-axis band (0, anti), which cut
                // wedge gaps at the cardinals out of a slow circle.
                // Shapes 0 and 1 stay scalar: rows there carry single-axis
                // semantics (steering imports, starter profiles) where a
                // companion axis holds unrelated data.
                //
                // The pair path also requires symmetric feel: the primary
                // reached here through PerSourceSensitivity and
                // ApplyPerSourceAccel, which the companion read below does
                // not apply, and the translator stamps SensX/SensY per row.
                // With non-unit sensitivity or accel the two halves of the
                // magnitude would be scaled differently and the "direction
                // preserved" contract breaks, so those rows keep the scalar
                // floor (2026-08-18 audit).
                double pairMag = -1.0;
                bool symmetricFeel = PerSourceSensitivity(src) == 1f && src.ParamAccel <= 0.0;
                if (state != null && symmetricFeel && src.ParamStickDeadZoneShape == 2)
                {
                    int companion = pairIdx switch { 0 => 1, 1 => 0, 3 => 4, 4 => 3, _ => -1 };
                    if (companion >= 0 && companion < CustomInputState.MaxAxis)
                    {
                        float other = Math.Max(-1f, Math.Min(1f,
                            CountsFromRest(state.Axis[companion]) / 32767f));
                        other = Math.Abs(ApplyStickDeadZoneShape(state, src, companion, other));
                        if (hasCurve) other = (float)Math.Pow(other, exponent);
                        // Double precision so sqrt(mag^2 + 0) cannot round a
                        // hair above mag and flip the on-axis branch below
                        // off the bit-identical scalar formula.
                        pairMag = Math.Min(1.0, Math.Sqrt((double)mag * mag + (double)other * other));
                    }
                }
                if (pairMag > mag)
                    mag = (float)(mag * ((anti + pairMag * (1.0 - anti)) / pairMag));
                else
                    mag = (float)anti + (1f - (float)anti) * mag;
            }
            return v < 0f ? -mag : mag;
        }


        /// <summary>Per-source rate-dependent gain (v18, Steam's
        /// acceleration): v scales by 1 + accel * |v|, then re-clamps to
        /// the bipolar range. The touchpad-feel formula, shared by the
        /// touchpad relative lane and the gyro lanes (translator T4: gyro
        /// mouse groups stamp ParamAccel too), but for the gyro's mouse lane:
        /// it has no full scale to end at. 0 (default) = off. A
        /// unipolar caller's value stays in [0, 1] since the clamp is
        /// symmetric.</summary>
        internal static float ApplyPerSourceAccel(MappingSource src, float v)
        {
            double accel = src.ParamAccel;
            if (accel <= 0.0) return v;
            v *= 1f + (float)accel * Math.Abs(v);
            if (v < -1f) v = -1f; else if (v > 1f) v = 1f;
            return v;
        }

        /// <summary>Touchpad relative-lane feel chain: acceleration, then
        /// the shared curve/range shaping. Every knob defaults off, so an
        /// unstamped source reads through unchanged.
        ///
        /// <para>The motion threshold, EMA smoothing and trackball momentum
        /// that used to sit here are gone. None had a card, so an imported
        /// profile carried feel the user could neither see nor change, and an
        /// identical hand-built profile behaved differently with nothing to
        /// explain the gap. Touchpad glide is still supported through the
        /// Touchpad group's Momentum card, which the mouse lane reads
        /// (ReadTouchpadMouseCounts); the decay here was a second
        /// implementation of the same idea, on a different physical model,
        /// reachable only when a pad drove a non-mouse target.</para>
        ///
        /// <para>Per-pad cursor feel. <paramref name="settingsAccel"/> is
        /// the pad's own MouseAcceleration card; the per-source ParamAccel is
        /// the pre-handover driver for an import whose value has not yet been
        /// folded into that card, exactly as the pointer region resolves.
        /// Applied through the SAME curve either way, so which one supplies
        /// the number cannot change the feel.</para>
        ///
        /// <para>fingerDown and deviceGuid used to be parameters here and went
        /// unused when the EMA smoothing and trackball integrators were
        /// removed. Dead parameters on a hot path invite the next reader to
        /// wire something to them, so they are gone.</para></summary>
        private static float ApplyTouchpadFeel(MappingSource src, float delta, float settingsAccel)
        {
            if (settingsAccel > 0f)
            {
                delta *= 1f + settingsAccel * Math.Abs(delta);
                if (delta < -1f) delta = -1f; else if (delta > 1f) delta = 1f;
            }
            if (src == null) return delta;
            delta = ApplyPerSourceAccel(src, delta);
            return ApplyCurveRangeShaping(delta, src);
        }

        /// <summary><para>libinput's assumed touchpad width when the device
        /// reports no resolution, which is exactly our case: the Linux
        /// PlayStation driver defines the DS4 pad as 1920x942 units and never
        /// calls input_abs_set_res, so nothing downstream knows its physical
        /// size. libinput handles that in tp_init_default_resolution by
        /// assuming 69 x 50 mm and deriving units/mm from it
        /// (evdev-mt-touchpad.c: <c>touchpad_width_mm = 69</c>).</para>
        ///
        /// <para>Used here to turn pad-widths/sec into the mm/s the ported
        /// curve is defined over. Borrowed rather than invented: an earlier
        /// draft of this used a remembered "DS4 pad is 52 mm" figure, and
        /// checking it showed 52 mm is the CONTROLLER's height, not the
        /// touchpad's width. Since the real width is unpublished, the honest
        /// move is to reuse the reference's own stated assumption and expose
        /// the threshold for calibration.</para></summary>
        internal const float TrackpadAssumedPadWidthMm = 69f;

        /// <summary><para>Smallest non-zero finger speed a pad of the given
        /// physical width can report, in mm/s, at one coordinate unit per
        /// report. Below this the pad reads as stationary, so any part of the
        /// gain curve under it is unreachable.</para>
        ///
        /// <para>Exists because that is not hypothetical. At libinput's assumed
        /// 69 mm a DS4 pad (1920 units, ~250 Hz) has a quantum of 8.98 mm/s,
        /// which is ABOVE the 7 mm/s deceleration knee: the entire precision
        /// half of the curve would be dead, and the profile would only ever
        /// accelerate, which is the exact failure it was added to fix. The knee
        /// comes into range below about 54 mm. So the width is a real setting,
        /// not a constant, and this helper is what the test asserts
        /// against.</para></summary>
        internal static float TrackpadSpeedQuantumMmPerSec(
            float padWidthMm, int unitsAcrossPad, float reportIntervalSec)
        {
            if (unitsAcrossPad <= 0 || reportIntervalSec <= 0f) return 0f;
            float padWidthsPerSec = 1f / unitsAcrossPad / reportIntervalSec;
            return padWidthsPerSec * padWidthMm;
        }

        /// <summary><para>Cursor gain for a finger speed, ported from
        /// libinput's <c>touchpad_accel_profile_linear</c>
        /// (src/filter-touchpad.c). Its shape, in libinput's own words, is "a
        /// double incline with a plateau":</para>
        /// <code>
        ///   gain
        ///     ^         ______
        ///     |        )
        ///     |  _____)        &lt;- plateau (baseline)
        ///     | /
        ///     |/               &lt;- deceleration: fine control
        ///     +-------------&gt; finger speed
        /// </code>
        ///
        /// <para>Every constant is the reference's, not a taste choice.
        /// Deceleration below 7 mm/s runs <c>0.1x + 0.3</c>, so a nearly still
        /// finger moves the cursor at 0.3x. The plateau is
        /// <c>baseline = 0.9</c>. Above the threshold the incline is
        /// <c>0.0025 * (v/thr) * (v - thr) + baseline</c>, capped at
        /// <c>4 * thr</c> because past that "you're moving so fast that extra
        /// acceleration doesn't help". libinput calls the second incline's
        /// numbers "magic numbers obtained by trial-and-error", and copying
        /// them verbatim is the point: they are what a trackpad feels
        /// like.</para>
        ///
        /// <para>ONE deliberate divergence. libinput returns
        /// <c>factor * speed_factor * TP_MAGIC_SLOWDOWN</c> (0.2968), an
        /// ABSOLUTE scale entangled with its own delta normalization. PadForge
        /// already owns that job through MouseSensitivityX/Y and
        /// TouchCountsPerPadWidth, so applying libinput's scale would silently
        /// rescale every existing user's pointer speed. This returns the gain
        /// NORMALIZED to the 0.9 plateau instead, so a normal-speed drag comes
        /// out at exactly 1.0 and unchanged, while the shape either side of it
        /// (0.333x at rest, up to 5.333x at the cap) is libinput's
        /// exactly.</para></summary>
        internal static float TrackpadPointerGain(
            float padWidthsPerSec, float thresholdMmPerSec, float padWidthMm)
        {
            const float baseline = 0.9f;          // libinput: const double baseline = 0.9
            // libinput: if (speed_in < 7.0). Not independently observable: the
            // ramp below reaches the baseline at 6 mm/s and is clamped there, so
            // any knee in [6, threshold) gives identical output. Mutation
            // testing confirmed it (7 -> 20 survived the whole suite). Kept at
            // the reference's value anyway, since matching the source is the
            // point and a future edit to the ramp could make it matter.
            const float decelKnee = 7.0f;
            const float decelSlope = 0.1f;        // libinput: 0.1 * speed_in + 0.3
            const float decelFloor = 0.3f;        // libinput: "down to 30% of input speed"
            const float inclineCoeff = 0.0025f;   // libinput: 0.0025 * (speed/thr) * (speed - thr)
            const float upperMultiple = 4.0f;     // libinput: threshold * 4.0

            float thr = thresholdMmPerSec > 0f ? thresholdMmPerSec : 130f;
            float w = padWidthMm > 0f ? padWidthMm : TrackpadAssumedPadWidthMm;
            float mm = Math.Abs(padWidthsPerSec) * w;

            float factor;
            if (mm < decelKnee)
            {
                factor = Math.Min(baseline, decelSlope * mm + decelFloor);
            }
            else if (mm < thr)
            {
                factor = baseline;
            }
            else
            {
                float capped = Math.Min(mm, thr * upperMultiple);
                factor = inclineCoeff * (capped / thr) * (capped - thr) + baseline;
            }

            return factor / baseline;   // the divergence documented above
        }

        private static float ApplyGyroAcceleration(float normalized, float accel)
        {
            // Rate-dependent gain: slow movements pass through unchanged,
            // fast movements amplify. accel=0 → no-op. accel=2 → ~3× boost
            // at saturation (|x|=1). Clamping happens at the caller.
            if (accel <= 0f) return normalized;
            float absX = normalized < 0 ? -normalized : normalized;
            return normalized * (1f + accel * absX);
        }

        /// <summary>Inspects the descriptor of a MappingSource (without
        /// the legacy "I" / "H" / "IH" prefix — the new schema stores
        /// flags separately).</summary>
        public static SourceType ClassifyDescriptor(string descriptor)
        {
            if (string.IsNullOrWhiteSpace(descriptor) || descriptor == "0")
                return SourceType.Unmapped;

            // Fold an abstract "Gamepad ..." alias to its canonical form so
            // it classifies as the type it resolves to (Button / Axis / POV).
            string s = CanonicalDescriptor(descriptor);
            if (s.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                // "Touchpad N ..." can be a touchpad-button (Click /
                // Finger M Down), a touchpad-finger axis (Finger M X /
                // Y / Pressure), the absolute pointer (Pointer X/Y,
                // #9 B-15), or a touchpad-gesture. Disambiguate by
                // the third token: anything that isn't "Click",
                // "Finger", or "Pointer" is a gesture name.
                // Touchpad-finger axes fall
                // through TouchpadButton classification today since the
                // axis readers special-case them by descriptor pattern
                // rather than enum tag.
                var tpParts = SplitTokensCached(s);
                if (tpParts.Length >= 3
                    && tpParts[2].Equals("Pointer", StringComparison.Ordinal))
                    return SourceType.TouchpadPointer;
                if (tpParts.Length >= 3
                    && !tpParts[2].Equals("Click", StringComparison.Ordinal)
                    && !tpParts[2].Equals("Finger", StringComparison.Ordinal))
                    return SourceType.TouchpadGesture;
                return SourceType.TouchpadButton;
            }
            // Order matters: "Motion " before "Gyro " (a "Motion Gyro" must not
            // fall through to the per-axis Gyro classifier), and the lean
            // pair before the generic rate family (shared "Gyro " prefix,
            // different sensor).
            if (s.StartsWith("Motion ", StringComparison.Ordinal))
                return SourceType.Motion;
            if (IsGravityTiltFamilyDescriptor(s))
                return SourceType.GyroLean;
            // Aux rate family (#252) before the generic arm, same reason as
            // the lean pair: shared prefix, different sensor. It stays
            // SourceType.Gyro because every gyro behavior applies; only the
            // source array changes.
            if (IsGyroAuxDescriptor(s))
                return SourceType.Gyro;
            // Explicit right-half family (#271 item 6), same contract.
            if (IsGyroRDescriptor(s))
                return SourceType.Gyro;
            if (s.StartsWith("Gyro ", StringComparison.Ordinal))
                return SourceType.Gyro;
            if (s.StartsWith("Mouse Position ", StringComparison.Ordinal))
                return SourceType.MouseCursor;
            if (IsMouseTravelDescriptor(s))
                return SourceType.MouseTravel;
            if (s.StartsWith("Mouse Motion ", StringComparison.Ordinal))
                return SourceType.JoyCon2Mouse;
            if (s.StartsWith("Mouse Gesture ", StringComparison.Ordinal))
                return SourceType.MouseGesture;
            if (s.StartsWith("IR Pointer ", StringComparison.Ordinal))
                return SourceType.IrPointer;
            if (s.Equals("IR Offscreen", StringComparison.Ordinal))
                return SourceType.IrOffscreen;
            if (s.Equals("IR Brightness", StringComparison.Ordinal))
                return SourceType.JoyConIr;
            if (IsRingConDescriptor(s))
                return SourceType.RingCon;
            if (s.StartsWith("Balance ", StringComparison.Ordinal))
                return SourceType.BalanceBoard;
            if (s.StartsWith("Midi ", StringComparison.Ordinal))
                return SourceType.Midi;
            if (IsAnalogKeyDescriptor(s))
                return SourceType.AnalogKey;
            if (IsFlickStickDescriptor(s))
                return SourceType.FlickStick;
            if (IsStickRingDescriptor(s))
                return SourceType.StickRing;
            if (IsCapSenseDescriptor(s))
                return SourceType.CapSense;
            if (IsNfcTagDescriptor(s))
                return SourceType.NfcTag;
            if (IsVoicePhraseDescriptor(s))
                return SourceType.VoicePhrase;
            if (IsMenuItemDescriptor(s))
                return SourceType.MenuItem;
            if (IsRumbleDescriptor(s))
                return SourceType.Rumble;

            string[] parts = SplitTokensCached(s);
            if (parts.Length < 2) return SourceType.Unmapped;

            return parts[0].ToLowerInvariant() switch
            {
                "button" => SourceType.Button,
                "axis"   => SourceType.Axis,
                "slider" => SourceType.Slider,
                "pov"    => SourceType.PovDirection,
                _        => SourceType.Unmapped,
            };
        }

        // ─── Abstract "Gamepad ..." descriptor family (issue #9) ───────────
        //
        // A device-agnostic namespace that resolves through SDL's gamepad
        // API to whichever physical controller feeds the slot. The wrapper
        // (SdlDeviceWrapper.GetGamepadState) already normalizes any
        // recognized pad into the canonical CustomInputState layout. Face
        // buttons land at Buttons[0..10], paddles at 12..15, sticks/triggers
        // at Axis[0..5], the D-pad synthesized onto Povs[0]. So the whole
        // family is a THIN ALIAS layer: each "Gamepad <Name>" descriptor
        // maps 1:1 onto the existing per-device canonical descriptor and
        // rides the same coercion path with zero duplicated read logic
        // (the design the #9 plan calls for, where "gyro aliases route to
        // the existing coercion"). Gyro and touchpad members of the family use
        // the existing "Gyro ..." / "Touchpad ..." descriptors directly:
        // those already resolve per-device through the gamepad API and need
        // no rename. The Workshop config translator (Phase B) emits these
        // descriptors with an empty DeviceGuid ("first device on the slot").
        //
        // Ordered so the picker can iterate it to emit the family. The
        // paddle indices follow SDL's gamepad-button enum order exactly as
        // GetGamepadState writes them (RIGHT_PADDLE1=12, LEFT_PADDLE1=13,
        // RIGHT_PADDLE2=14, LEFT_PADDLE2=15); the display layer names each
        // one so the user sees which physical paddle a family index means.
        public static readonly (string Member, string Canonical)[] GamepadAliasTable =
        {
            ("ButtonA",       "Button 0"),
            ("ButtonB",       "Button 1"),
            ("ButtonX",       "Button 2"),
            ("ButtonY",       "Button 3"),
            ("LeftShoulder",  "Button 4"),
            ("RightShoulder", "Button 5"),
            ("ButtonBack",    "Button 6"),
            ("ButtonStart",   "Button 7"),
            ("LeftStick",     "Button 8"),   // click
            ("RightStick",    "Button 9"),   // click
            ("ButtonGuide",   "Button 10"),
            ("Paddle1",       "Button 12"),
            ("Paddle2",       "Button 13"),
            ("Paddle3",       "Button 14"),
            ("Paddle4",       "Button 15"),
            ("DPadUp",        "POV 0 Up"),
            ("DPadDown",      "POV 0 Down"),
            ("DPadLeft",      "POV 0 Left"),
            ("DPadRight",     "POV 0 Right"),
            ("LeftStickX",    "Axis 0"),
            ("LeftStickY",    "Axis 1"),
            ("RightStickX",   "Axis 3"),
            ("RightStickY",   "Axis 4"),
            ("LeftTrigger",   "Axis 2"),
            ("RightTrigger",  "Axis 5"),
        };

        private static readonly Dictionary<string, string> _gamepadAliasLookup = BuildGamepadAliasLookup();

        /// <summary>The table by full name ("Gamepad ButtonA"), so a read of a
        /// name written the usual way resolves without building a string.</summary>
        private static readonly Dictionary<string, string> _gamepadAliasByName = BuildGamepadAliasByName();

        /// <summary><see cref="_gamepadAliasLookup"/> searched by a span of a
        /// name, so the search builds no string. After the table it searches:
        /// static fields start in the order they are written.</summary>
        private static readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _gamepadAliasMembers =
            _gamepadAliasLookup.GetAlternateLookup<ReadOnlySpan<char>>();

        private static Dictionary<string, string> BuildGamepadAliasByName()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (member, canonical) in GamepadAliasTable)
                d["Gamepad " + member] = canonical;
            return d;
        }

        private static Dictionary<string, string> BuildGamepadAliasLookup()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (member, canonical) in GamepadAliasTable)
                d[member] = canonical;
            return d;
        }

        // ─── The family on a device that places it itself (#469) ──────────
        //
        // A Bliss-Box port read raw is a game controller whose report numbers
        // its inputs its own way: "Button 0" there is whatever the adapter
        // lists first, not SDL's south button. The controller identified in
        // the port has a placement (BlissBoxGamepadMap), and the default
        // mapping binds the port through it. While a read runs against such a
        // device, the family resolves through that placement instead of the
        // table above, so an "(Any Device)" "Gamepad A" reads the input the
        // port's own default A row reads. A position the placement leaves
        // empty reads nothing, as SDL's gamepad read does for a button its
        // mapping lacks.

        /// <summary>The placement of the device behind a device guid, or null
        /// for a device read in SDL's layout already: a Bliss-Box port's
        /// controller, or the user's controller database row for a device
        /// SDL does not read. Set by the app.</summary>
        public static Func<string, GamepadPlacement> GamepadPlacementProvider { get; set; }

        [ThreadStatic] private static GamepadPlacement t_placement;

        /// <summary>The placement the family resolves through on this thread,
        /// or null.</summary>
        internal static GamepadPlacement ActivePlacement => t_placement;

        /// <summary>Resolves the family through <paramref name="placement"/>
        /// until the scope is disposed, which restores the one before it.</summary>
        public static PlacementScope UsePlacement(GamepadPlacement placement)
        {
            var previous = t_placement;
            t_placement = placement;
            return new PlacementScope(previous);
        }

        /// <summary><see cref="UsePlacement"/> for the device behind
        /// <paramref name="deviceGuid"/>. An empty guid names no device and
        /// keeps the placement already in force, so a read that carries no
        /// device of its own follows the device pass around it.</summary>
        public static PlacementScope ReadingDevice(string deviceGuid)
        {
            if (string.IsNullOrEmpty(deviceGuid)) return new PlacementScope(t_placement);
            return UsePlacement(GamepadPlacementProvider?.Invoke(deviceGuid));
        }

        /// <summary><see cref="ReadingDevice(string)"/> for the device whose
        /// state a read of <paramref name="src"/> takes: the source's own
        /// device when it names one, else <paramref name="evaluatedDeviceGuid"/>.</summary>
        public static PlacementScope ReadingDevice(MappingSource src, string evaluatedDeviceGuid)
            => ReadingDevice(string.IsNullOrEmpty(src?.DeviceGuid) ? evaluatedDeviceGuid : src.DeviceGuid);

        /// <summary>Restores the placement that was in force when the scope
        /// began.</summary>
        public readonly struct PlacementScope : IDisposable
        {
            private readonly GamepadPlacement _previous;
            internal PlacementScope(GamepadPlacement previous) => _previous = previous;
            public void Dispose() => t_placement = _previous;
        }

        /// <summary>The input <paramref name="placement"/> puts at the
        /// position the canonical descriptor names ("Button 0" is SDL's south
        /// button), or null where it puts nothing.</summary>
        private static string Placed(GamepadPlacement placement, string canonical)
        {
            if (canonical.StartsWith("Button ", StringComparison.Ordinal))
                return int.TryParse(canonical.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int b)
                    ? placement.Button(b) : null;
            if (canonical.StartsWith("Axis ", StringComparison.Ordinal))
                return int.TryParse(canonical.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int a)
                    ? placement.Axis(a) : null;
            if (placement.DPad) return canonical;
            // A D-pad on four buttons: GamepadPlacement.DPadButton holds them
            // up, down, left, right (the user's row for a device SDL does not
            // read, ControllerDatabaseLayout.PlacementOf).
            int d = canonical.EndsWith(" Up", StringComparison.Ordinal) ? 0
                : canonical.EndsWith(" Down", StringComparison.Ordinal) ? 1
                : canonical.EndsWith(" Left", StringComparison.Ordinal) ? 2
                : canonical.EndsWith(" Right", StringComparison.Ordinal) ? 3 : -1;
            return d < 0 ? null : placement.DPadButton(d);
        }

        /// <summary>The input of a device that <paramref name="placement"/>
        /// lays out as a gamepad, at the position a "Gamepad ..." name folds to
        /// in SDL's layout ("Button 0" for A), or null where it puts nothing. A
        /// name that folds to no position, a stick's ring, stays as it
        /// is.</summary>
        public static string InputAt(GamepadPlacement placement, string position)
            => IsGamepadAliasDescriptor(position) ? position : Placed(placement, position);

        /// <summary>True for any descriptor in the abstract gamepad family
        /// (starts with <c>"Gamepad "</c>). The picker gates these on the
        /// device being a gamepad; here it is a cheap prefix test used by
        /// the canonicalizer and the display layer.</summary>
        public static bool IsGamepadAliasDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && descriptor.StartsWith("Gamepad ", StringComparison.Ordinal);

        /// <summary>Translates a <c>"Gamepad &lt;Name&gt;"</c> alias into the
        /// canonical per-device descriptor it resolves to
        /// (<c>"Gamepad LeftStickX"</c> → <c>"Axis 0"</c>), or through the
        /// active placement into the input the device puts there. Returns
        /// <c>null</c> for anything that is not a recognized gamepad alias,
        /// and for a position the active placement leaves empty.</summary>
        public static string ResolveGamepadAlias(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return null;
            string s = descriptor.Trim();
            if (!TryGetAliasCanonical(s, out string canonical)) return null;
            var placement = t_placement;
            return placement == null ? canonical : Placed(placement, canonical);
        }

        /// <summary>The SDL-layout descriptor of the alias <paramref name="trimmed"/>
        /// names, from the table alone. A name the table does not hold by its
        /// full spelling is searched by the member part, which stays a span of
        /// <paramref name="trimmed"/>: a stick ring or a touch sensor
        /// ("Gamepad LeftStickRing") is no member, and its Substring cost a
        /// string on every read.</summary>
        private static bool TryGetAliasCanonical(string trimmed, out string canonical)
        {
            if (_gamepadAliasByName.TryGetValue(trimmed, out canonical)) return true;
            canonical = null;
            return trimmed.StartsWith("Gamepad ", StringComparison.Ordinal)
                   && _gamepadAliasMembers.TryGetValue(trimmed.AsSpan("Gamepad ".Length).Trim(), out canonical);
        }

        /// <summary>True for a member of <see cref="GamepadAliasTable"/>.</summary>
        private static bool IsGamepadAliasMember(string trimmed) => TryGetAliasCanonical(trimmed, out _);

        /// <summary>True for a stick or trigger alias, one whose position in
        /// SDL's layout is an axis ("Gamepad LeftStickX" is Axis 0), whatever
        /// placement is in force.</summary>
        public static bool IsGamepadAxisAlias(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            return TryGetAliasCanonical(descriptor.Trim(), out string canonical)
                   && canonical.StartsWith("Axis ", StringComparison.Ordinal);
        }

        /// <summary>Returns the descriptor the coercion pipeline should read:
        /// a recognized <c>"Gamepad ..."</c> alias is folded to its canonical
        /// per-device form so every existing reader / evaluator branch (and
        /// the Invert-internalization checks that key off <c>"Axis "</c>)
        /// sees the resolved type; everything else is returned trimmed,
        /// unchanged. Runs at the top of each reader and every
        /// descriptor-type inspection so persisted and displayed descriptors
        /// keep the "Gamepad ..." form while evaluation stays on the proven
        /// path.</summary>
        internal static string CanonicalDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return "";
            string s = descriptor.Trim();
            if (s.StartsWith("Gamepad ", StringComparison.Ordinal))
            {
                string canonical = ResolveGamepadAlias(s);
                if (!string.IsNullOrEmpty(canonical)) return canonical;
                // An alias the active placement leaves empty reads nothing,
                // never the raw input that shares its number.
                if (t_placement != null && IsGamepadAliasMember(s)) return "";
            }
            return s;
        }

        /// <summary>True when a source carries the generic per-source
        /// <see cref="MappingSource.Sensitivity"/> knob: it resolves to a
        /// plain <c>"Axis N"</c> / <c>"Slider N"</c> read (including the
        /// abstract Gamepad sticks / triggers that canonicalize to one),
        /// or to a touchpad finger X/Y position read (#9 B-13, so a
        /// workshop config's per-group touch sensitivity can live on the
        /// row instead of punting to the Touchpad group). Drives the
        /// picker/VM slider visibility, mirroring
        /// <see cref="IsGyroDescriptor"/> and the other per-family
        /// sensitivity predicates. Gyro / mouse / IR carry their own
        /// specialized sensitivity and stay excluded. Touchpad Pressure,
        /// Click, and "Finger M Down" also stay excluded: Pressure is a
        /// physical magnitude, and the bool descriptors have no analog
        /// read to scale.</summary>
        public static bool IsGenericSensitivityDescriptor(string descriptor)
        {
            string c = CanonicalDescriptor(descriptor);
            if (c.StartsWith("Axis ", StringComparison.Ordinal)
                || c.StartsWith("Slider ", StringComparison.Ordinal))
                return true;
            return IsTouchpadFingerAxisDescriptor(c);
        }

        /// <summary>True for the touchpad finger-position axes
        /// <c>"Touchpad N Finger M X"</c> / <c>"... Y"</c> (#9 B-13),
        /// including the region-windowed half variants <c>"... X Left"</c> /
        /// <c>"X Right"</c> / <c>"Y Left"</c> / <c>"Y Right"</c> (#9 B-1),
        /// which are the same position reads gated to one half of the pad.
        /// Pressure (<c>"... Pressure"</c>) is excluded on purpose: the
        /// generic Sensitivity knob scales finger POSITION reads (delta,
        /// absolute, and unipolar), never the physical pressure level.
        /// No "Gamepad ..." alias maps to a touchpad member
        /// (GamepadAliasTable carries buttons/POV/axes only), so the bare
        /// spelling is the only one; callers pass the canonical form.</summary>
        public static bool IsTouchpadFingerAxisDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)
                || !descriptor.StartsWith("Touchpad ", StringComparison.Ordinal))
                return false;
            return TryParseTouchpadAxis(descriptor, out _, out _, out int axisOffset, out _)
                && (axisOffset == 0 || axisOffset == 1);
        }

        /// <summary>Per-source generic Sensitivity multiplier, guarded like
        /// the specialized ones (a persisted 0 from a legacy row reads as
        /// the 1.0 default rather than zeroing the source).
        ///
        /// <para>Do NOT neutralize this because the mapping GRID no longer
        /// shows a slider for plain analog sources (the knob moved to the
        /// Sticks group, 2026-07-27). This field is also written by the
        /// touchpad row surfaces and read by the half-axis / slider button
        /// thresholds, and GenericSensitivityTests plus
        /// TouchpadRowSensitivityTests cover exactly that. Stubbing it to
        /// 1.0 fails twelve tests.</para></summary>
        private static float PerSourceSensitivity(MappingSource src)
            => (float)(src.Sensitivity > 0 ? src.Sensitivity : 1.0);

        /// <summary>True when the descriptor belongs to an engine-evaluated
        /// family whose name legitimately begins with 'I' ("IR Pointer X/Y",
        /// "IR Brightness") or with 'H' (the "Hold ..." read of
        /// <see cref="BoundedReads"/>), so the legacy I/H invert/half prefix
        /// grammar must NOT strip its first letter. Found on first Wii IR
        /// hardware contact (2026-07-01): the legacy-to-set migration read
        /// "IR Pointer X" as Invert + "R Pointer X" and persisted the mangled
        /// descriptor, so the pointer row evaluated to 0 forever. The page's
        /// save did the same to the Cross Gate D-pad of a Steam import until
        /// 7.0.0: "Hold 20 ..." became Half + "old 20 ...".
        /// SIBLING: InputManager.Step3.TryGetEngineOwnedSource is a SEPARATE,
        /// remainder-gated grammar for the same I/H collision on the per-key
        /// output path. A new 'I'- or 'H'-leading family that path reads must
        /// be reflected in BOTH (this allow-list AND IsEngineOwnedDescriptor)
        /// or the two paths disagree. It reads no bounded read.</summary>
        public static bool IsPrefixExemptDescriptor(string s) =>
            !string.IsNullOrEmpty(s)
            && (s.StartsWith("IR Pointer ", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("IR Brightness", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("IR Offscreen", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("Hold ", StringComparison.Ordinal));

        /// <summary>Splits a legacy I / H / IH prefixed descriptor into its
        /// clean name plus the Invert and HalfAxis flags the current schema
        /// stores as separate fields. The prefix-exempt families (IR Pointer
        /// and friends, whose real names start with I, and the Hold read) are
        /// left whole, which is the whole reason this grammar needs one
        /// implementation rather than a copy per caller.</summary>
        public static string StripLegacyPrefix(string descriptor, out bool invert, out bool halfAxis)
        {
            invert = false; halfAxis = false;
            string clean = descriptor ?? "";
            if (clean.StartsWith("IH", StringComparison.OrdinalIgnoreCase))
            {
                invert = true;
                // "IHold ..." is Invert before the Hold read.
                if (IsPrefixExemptDescriptor(clean.Substring(1))) return clean.Substring(1);
                halfAxis = true;
                return clean.Substring(2);
            }
            if (IsPrefixExemptDescriptor(clean)) return clean;
            if (clean.StartsWith("I", StringComparison.OrdinalIgnoreCase) && clean.Length > 1
                && !char.IsDigit(clean[1]))
            { invert = true; return clean.Substring(1); }
            if (clean.StartsWith("H", StringComparison.OrdinalIgnoreCase) && clean.Length > 1
                && !char.IsDigit(clean[1]))
            { halfAxis = true; return clean.Substring(1); }
            return clean;
        }

        // What each prefixed text splits into, under the cap of the token
        // split below and for its reasons.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Clean, bool Invert, bool HalfAxis)>
            s_prefixCache = new(StringComparer.Ordinal);

        /// <summary><see cref="StripLegacyPrefix"/> for a read on the pass: a
        /// text without a prefix comes back at its first letter, and one with
        /// a prefix is split once.</summary>
        public static string StripPrefixCached(string descriptor, out bool invert, out bool halfAxis)
        {
            invert = halfAxis = false;
            if (string.IsNullOrEmpty(descriptor) || descriptor[0] is not ('I' or 'i' or 'H' or 'h')) return descriptor;
            if (!s_prefixCache.TryGetValue(descriptor, out var split))
            {
                split.Clean = StripLegacyPrefix(descriptor, out split.Invert, out split.HalfAxis);
                if (s_prefixCache.Count < TypeIndexCacheCap) s_prefixCache[descriptor] = split;
            }
            (invert, halfAxis) = (split.Invert, split.HalfAxis);
            return split.Clean;
        }

        /// <summary>Prefix of the analog keyboard family (issue #468):
        /// <c>"Analog Key N"</c>, N the decimal key code of
        /// <see cref="AnalogKeyInputState"/>.</summary>
        public const string AnalogKeyPrefix = "Analog Key ";

        /// <summary>The descriptor for one analog key code.</summary>
        public static string AnalogKeyDescriptor(int code)
            => AnalogKeyPrefix + code.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>True for any analog key descriptor.</summary>
        public static bool IsAnalogKeyDescriptor(string descriptor)
            => TryParseAnalogKey(descriptor, out _);

        /// <summary>Parses <c>"Analog Key N"</c> without allocating: it runs
        /// on every read of the family at the poll rate.</summary>
        public static bool TryParseAnalogKey(string descriptor, out int code)
        {
            code = 0;
            if (string.IsNullOrEmpty(descriptor)) return false;
            var s = descriptor.AsSpan().Trim();
            if (!s.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal)) return false;
            return int.TryParse(s.Slice(AnalogKeyPrefix.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out code)
                && code > 0 && code < AnalogKeyInputState.CodeCount;
        }

        /// <summary>Press depth of an analog key source on
        /// <paramref name="state"/>, 0..1. 0 when the device publishes no
        /// analog keys or the key is up. The read marks the key as mapped, so
        /// the routes that poll mapped keys first learn which keys those are.</summary>
        private static float ReadAnalogKey(CustomInputState state, string canonical)
            => state.AnalogKeys != null && TryParseAnalogKey(canonical, out int code)
                ? state.AnalogKeys.Read(code)
                : 0f;

        /// <summary>An analog key as a button (#468): down at or past the
        /// source's threshold percent, which is the actuation point. At or
        /// past, so a 100 percent threshold is the bottom of the press rather
        /// than a depth no key can exceed, and a key at rest never fires,
        /// even on a trigger-click target whose threshold is 0.</summary>
        internal static bool AnalogKeyPressed(float depth, int thresholdPercent)
            => depth > 0f && depth * 100f >= thresholdPercent;

        /// <summary>Parses a MIDI descriptor into a kind and index.
        /// kind: 'N' note, 'C' cc absolute, 'U' cc encoder-up pulse,
        /// 'D' cc encoder-down pulse, 'P' pitch bend (index unused).
        /// Returns false for anything that isn't a MIDI descriptor.</summary>
        private static bool TryParseMidi(string descriptor, out char kind, out int index)
        {
            kind = '\0';
            index = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            var parts = SplitTokensCached(descriptor);
            if (parts.Length < 2 || !parts[0].Equals("Midi", StringComparison.Ordinal))
                return false;
            if (parts[1].Equals("Note", StringComparison.Ordinal) && parts.Length >= 3
                && int.TryParse(parts[2], out index))
            { kind = 'N'; return index >= 0 && index < MidiInputState.NoteCount; }
            if (parts[1].Equals("CC", StringComparison.Ordinal) && parts.Length >= 3
                && int.TryParse(parts[2], out index))
            {
                // "Midi CC N" absolute, "Midi CC N Up"/"Down" encoder pulses.
                kind = 'C';
                if (parts.Length >= 4)
                {
                    if (parts[3].Equals("Up", StringComparison.Ordinal)) kind = 'U';
                    else if (parts[3].Equals("Down", StringComparison.Ordinal)) kind = 'D';
                }
                return index >= 0 && index < MidiInputState.CcCount;
            }
            if (parts[1].Equals("Pitch", StringComparison.Ordinal))
            { kind = 'P'; index = 0; return true; }
            return false;
        }

        /// <summary>True for the bundled motion-source descriptors
        /// <c>"Motion Gyro"</c> and <c>"Motion Accel"</c>. The mapping-row
        /// path uses these to bind a device's 3-axis sensor stream to the
        /// slot's <c>MotionGyro</c> / <c>MotionAccel</c> targets. Per-axis
        /// reads (gyro-as-stick) keep using <see cref="IsGyroDescriptor"/>
        /// against <c>"Gyro Pitch/Yaw/Roll"</c>.</summary>
        public static bool IsMotionDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && descriptor.StartsWith("Motion ", StringComparison.Ordinal);

        /// <summary>True for touchpad-gesture descriptors:
        /// <c>"Touchpad N <GestureName>"</c> where GestureName is
        /// neither <c>Click</c>, <c>Finger ...</c>, nor
        /// <c>Pointer ...</c> (#9 B-15). Distinguishes
        /// gesture sources from the legacy touchpad-button, per-
        /// finger axis, and absolute-pointer descriptors that share the
        /// same <c>Touchpad </c> prefix.</summary>
        public static bool IsTouchpadGestureDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            if (!descriptor.StartsWith("Touchpad ", StringComparison.Ordinal)) return false;
            var parts = SplitTokensCached(descriptor);
            return parts.Length >= 3
                && !parts[2].Equals("Click", StringComparison.Ordinal)
                && !parts[2].Equals("Finger", StringComparison.Ordinal)
                && !parts[2].Equals("Pointer", StringComparison.Ordinal);
        }

        /// <summary>True for the mouse-gesture family
        /// <c>"Mouse Gesture Left/Right/Up/Down/Click"</c> (issue #200).</summary>
        public static bool IsMouseGestureDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && descriptor.StartsWith("Mouse Gesture ", StringComparison.Ordinal);

        /// <summary>True for the menu-item family
        /// <c>"Menu {menuId} Item {k}"</c> (#9 B-17): exactly four tokens
        /// with integer id / index. Strict so nothing else beginning with
        /// "Menu" ever misclassifies.</summary>
        public static bool IsMenuItemDescriptor(string descriptor)
            => TryParseMenuItem(descriptor, out _, out _);

        /// <summary>Parses <c>"Menu {menuId} Item {k}"</c> into its menu id
        /// and item index. Returns false for anything else.</summary>
        public static bool TryParseMenuItem(string descriptor, out int menuId, out int itemIndex)
        {
            menuId = -1;
            itemIndex = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            if (!descriptor.StartsWith("Menu ", StringComparison.Ordinal)) return false;
            var parts = SplitTokensCached(descriptor);
            return parts.Length == 4
                && parts[2].Equals("Item", StringComparison.Ordinal)
                && int.TryParse(parts[1], out menuId)
                && int.TryParse(parts[3], out itemIndex)
                && menuId >= 0 && itemIndex >= 0;
        }

        /// <summary>Cached twin of <see cref="TryParseMenuItem"/> for the
        /// per-tick readers: keys the parse on the source's Descriptor
        /// REFERENCE so the hot path skips the Split. Poll thread only. A
        /// UI-thread descriptor swap misses the key and reparses next tick
        /// (one-tick staleness accepted). A cached menu id of -1 records a
        /// non-menu descriptor, so those also skip the Split.</summary>
        internal static bool TryParseMenuItemCached(MappingSource src, string canonical,
            out int menuId, out int itemIndex)
        {
            string key = src.Descriptor;
            if (ReferenceEquals(src.MenuParseKey, key))
            {
                menuId = src.MenuParseMenuId;
                itemIndex = src.MenuParseItemIndex;
                return menuId >= 0;
            }
            bool ok = TryParseMenuItem(canonical, out menuId, out itemIndex);
            src.MenuParseMenuId = ok ? menuId : -1;
            src.MenuParseItemIndex = ok ? itemIndex : -1;
            src.MenuParseKey = key;
            return ok;
        }

        /// <summary>Extracts the gesture name from a mouse-gesture
        /// descriptor ("Mouse Gesture Left" becomes "Left"). Empty when the
        /// descriptor is not of the family.</summary>
        public static string ParseMouseGestureName(string descriptor)
        {
            if (!IsMouseGestureDescriptor(descriptor)) return "";
            // Remembered by the descriptor string, as the type-index parse
            // is: a gesture read runs at the poll rate, and the Substring
            // cost a string on every read.
            if (!s_mouseGestureNameCache.TryGetValue(descriptor, out string name))
            {
                name = descriptor.Substring("Mouse Gesture ".Length).Trim();
                if (s_mouseGestureNameCache.Count < TypeIndexCacheCap)
                    s_mouseGestureNameCache[descriptor] = name;
            }
            return name;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string>
            s_mouseGestureNameCache = new(StringComparer.Ordinal);

        /// <summary>Parses a touchpad-gesture descriptor into its pad
        /// index + gesture name. Returns true on success;
        /// <paramref name="padIdx"/> is the integer N from
        /// <c>"Touchpad N ..."</c> and <paramref name="gestureName"/>
        /// is the remainder (joined with single spaces — gesture names
        /// are conventionally single tokens but the parser doesn't
        /// enforce that).</summary>
        public static bool TryParseTouchpadGesture(string descriptor,
            out int padIdx, out string gestureName)
        {
            padIdx = -1;
            gestureName = null;
            if (string.IsNullOrEmpty(descriptor)) return false;
            if (!descriptor.StartsWith("Touchpad ", StringComparison.Ordinal)) return false;
            var parts = SplitTokensCached(descriptor);
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[1], out padIdx)) return false;
            if (parts[2].Equals("Click", StringComparison.Ordinal)) return false;
            if (parts[2].Equals("Finger", StringComparison.Ordinal)) return false;
            if (parts[2].Equals("Pointer", StringComparison.Ordinal)) return false; // #9 B-15 absolute pointer
            gestureName = parts.Length == 3
                ? parts[2]
                : JoinedGestureName(descriptor, parts);
            return true;
        }

        /// <summary>The name of a touchpad gesture of more than one word
        /// ("SwipeUp Left"), its tokens from the third on joined by single
        /// spaces, remembered by the descriptor string as the token split
        /// is: a gesture read runs at the poll rate, and the join cost a
        /// string on every read.</summary>
        private static string JoinedGestureName(string descriptor, string[] parts)
        {
            if (!s_gestureNameCache.TryGetValue(descriptor, out string name))
            {
                name = string.Join(" ", parts, 2, parts.Length - 2);
                if (s_gestureNameCache.Count < TypeIndexCacheCap)
                    s_gestureNameCache[descriptor] = name;
            }
            return name;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string>
            s_gestureNameCache = new(StringComparer.Ordinal);

        /// <summary>Returns true if the named gesture fired on the
        /// given <c>(slotIndex, deviceGuid, padIdx)</c> on the current
        /// polling tick. Slot-keyed because the gesture engine runs
        /// per-slot now: two slots sharing one physical touchpad each
        /// keep their own GestureContext / FiredGesturesThisFrame, so
        /// the toggles on each slot's Touchpad group apply only to that
        /// slot's mapping rows. Returns false when unwired (engine not
        /// running, no touchpad device).</summary>
        public static Func<int, string, int, string, bool> TouchpadGestureFiredProvider { get; set; }

        /// <summary>Returns true if the named mouse gesture ("Left" /
        /// "Right" / "Up" / "Down" / "Click") fired on the given
        /// <c>(slotIndex, deviceGuid)</c> within the current cooldown
        /// pulse (issue #200). Slot-keyed like the touchpad twin so each
        /// slot's Mouse group settings govern only that slot's rows.
        /// Returns false when unwired.</summary>
        public static Func<int, string, string, bool> MouseGestureFiredProvider { get; set; }

        /// <summary>Returns true if menu <c>menuId</c>'s item <c>k</c> is
        /// fired on the given <c>(slotIndex, deviceGuid, menuId, itemIndex)</c>
        /// this polling tick (#9 B-17): asserted by a hold-shaped fire type
        /// (Click / Always) or inside a one-shot commit's pulse window
        /// (ClickRelease / TouchRelease). Slot-keyed like the gesture
        /// providers. Returns false when unwired.</summary>
        public static Func<int, string, int, int, bool> MenuItemFiredProvider { get; set; }

        /// <summary>Returns the current value of a continuous gesture
        /// axis (<c>PinchAxis</c> / <c>RotateAxis</c>, plus the per-slot
        /// Stick X/Y output) on the given <c>(slotIndex, deviceGuid,
        /// padIdx)</c>. Slot-keyed for the same reason as
        /// <see cref="TouchpadGestureFiredProvider"/>: each slot reads
        /// its own JoystickMaxRadius / InnerDeadzone tuning. Range
        /// -1..+1, 0 when no source is active. Returns 0 when
        /// unwired.</summary>
        public static Func<int, string, int, string, float> TouchpadGestureAxisProvider { get; set; }

        /// <summary>Returns the per-(slotIndex, deviceGuid, padIdx) touchpad
        /// settings snapshot used by <see cref="TryReadTouchpadAxis"/> to
        /// apply per-axis mouse sensitivity and inversion to the touchpad
        /// finger → KBM mouse delta. Slot-keyed so the same touchpad in
        /// two slots can carry different mouse tuning (each slot's
        /// PadSetting lives on its own UserSetting). Returns null when
        /// unwired, in which case the reader falls back to a neutral
        /// 1.0× / non-inverted multiplier so existing behavior is
        /// preserved.</summary>
        public static Func<int, string, int, PadForge.Engine.Touchpad.TouchpadGestureSettings> TouchpadMouseSettingsProvider { get; set; }


        /// <summary>True for the bipolar continuous-axis gesture
        /// descriptors. These return a float value via
        /// <see cref="TouchpadGestureAxisProvider"/> rather than a
        /// button-fire bool via
        /// <see cref="TouchpadGestureFiredProvider"/>. Includes the
        /// two-finger Pinch / Rotate axes and the single-finger
        /// Stick X / Y output channels.</summary>
        public static bool IsTouchpadGestureAxis(string gestureName)
            => string.Equals(gestureName, "PinchAxis", StringComparison.Ordinal)
            || string.Equals(gestureName, "RotateAxis", StringComparison.Ordinal)
            || string.Equals(gestureName, "StickX", StringComparison.Ordinal)
            || string.Equals(gestureName, "StickY", StringComparison.Ordinal);

        /// <summary>Parses a bundled motion descriptor into its sub-channel.
        /// <c>"Motion Gyro"</c> → 0, <c>"Motion Accel"</c> → 1, anything
        /// else → -1.</summary>
        public static int ParseMotionSubChannel(string descriptor)
        {
            string s = (descriptor ?? "").Trim();
            if (!s.StartsWith("Motion ", StringComparison.Ordinal)) return -1;
            string sub = s.Substring(7).Trim();
            if (sub.Equals("Gyro",  StringComparison.OrdinalIgnoreCase)) return 0;
            if (sub.Equals("Accel", StringComparison.OrdinalIgnoreCase)) return 1;
            return -1;
        }

        /// <summary>Parses a gyro descriptor "Gyro Pitch/Yaw/Roll" into
        /// the corresponding <see cref="CustomInputState.Gyro"/> index
        /// (0=pitch, 1=yaw, 2=roll). Returns -1 on unrecognized.
        /// "Gyro Horizontal" returns 1 (yaw is the horizontal anchor;
        /// callers must check <see cref="IsHorizontalBlendDescriptor"/>
        /// to apply the yaw+roll blend logic).</summary>
        private static int ParseGyroAxisIndex(string descriptor)
        {
            string s = (descriptor ?? "").Trim();
            if (!s.StartsWith("Gyro ", StringComparison.Ordinal)) return -1;
            // The axis name is a span of the descriptor, compared where it
            // stands: the Substrings cost one or two strings on every gyro
            // read.
            ReadOnlySpan<char> axis = s.AsSpan(5).Trim();
            // Aux family (#252): "Gyro L Pitch" carries the same axis
            // indices; only the sensor differs, and the reader picks that
            // from IsGyroAuxDescriptor. The strip is gated on the SAME
            // predicate (audit 2026-07-25, C45): a lenient bare "L " strip
            // accepted mangled spellings ("Gyro L  Yaw") that the
            // classifier rejects, so the row parsed an axis while aux
            // resolved false and silently read the PRIMARY sensor.
            if (IsGyroAuxDescriptor(s))
                axis = axis.Slice(2).Trim();
            else if (IsGyroRDescriptor(s))
                axis = axis.Slice(2).Trim();
            if (axis.Equals("Pitch",      StringComparison.OrdinalIgnoreCase)) return 0;
            if (axis.Equals("Yaw",        StringComparison.OrdinalIgnoreCase)) return 1;
            if (axis.Equals("Roll",       StringComparison.OrdinalIgnoreCase)) return 2;
            if (axis.Equals("Horizontal", StringComparison.OrdinalIgnoreCase)) return 1; // yaw anchor
            return -1;
        }

        /// <summary>True for the <c>Gyro Horizontal</c> auto-blend
        /// descriptor — caller reads BOTH yaw and roll and picks the
        /// dominant axis with sign. Steam's Handheld+Roll style: works
        /// whether the user grips the controller upright (yaw drives
        /// horizontal aim) or flat (roll drives it).</summary>
        private static bool IsHorizontalBlendDescriptor(string descriptor)
        {
            string s = (descriptor ?? "").Trim();
            if (!s.StartsWith("Gyro ", StringComparison.Ordinal)) return false;
            // A span of the descriptor, as in ParseGyroAxisIndex.
            ReadOnlySpan<char> axis = s.AsSpan(5).Trim();
            // Aux family (#268): "Gyro L Horizontal" blends the LEFT
            // sensor. The strip is gated on the SAME classifier predicate
            // as ParseGyroAxisIndex's (the C45 discipline): a lenient bare
            // "L " strip would accept spellings the classifier rejects,
            // and those must keep failing closed here too.
            if (IsGyroAuxDescriptor(s))
                axis = axis.Slice(2).Trim();
            else if (IsGyroRDescriptor(s))
                axis = axis.Slice(2).Trim();
            return axis.Equals("Horizontal", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when a gyro rate descriptor names the PITCH axis,
        /// primary ("Gyro Pitch") or aux ("Gyro L Pitch", #252). Pitch is
        /// the axis already in the stick sign frame, so the stick-X rate
        /// flip must exclude it by AXIS and not by exact spelling.</summary>
        public static bool IsGyroPitchAxisDescriptor(string descriptor) => NamesGyroAxis(descriptor, 0);

        /// <summary>The same for the ROLL axis, primary ("Gyro Roll") or aux
        /// ("Gyro L Roll"), which is already in Motion Roll's sign
        /// frame.</summary>
        public static bool IsGyroRollAxisDescriptor(string descriptor) => NamesGyroAxis(descriptor, 2);

        /// <summary>True for every read of the controller's own nose, positive
        /// with the nose up: the gyro's PITCH rate, primary or aux, and the Y
        /// of the lean and the tilt pair.</summary>
        public static bool IsNoseDescriptor(string descriptor)
        {
            if (IsGyroPitchAxisDescriptor(descriptor)) return true;
            string s = descriptor?.Trim();
            return string.Equals(s, GyroLeanYDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroTiltYDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        private static bool NamesGyroAxis(string descriptor, int axis)
            => IsGyroDescriptor(descriptor)
            && !IsGravityTiltFamilyDescriptor(descriptor)
            && ParseGyroAxisIndex(descriptor) == axis
            && !IsHorizontalBlendDescriptor(descriptor);

        /// <summary>True for any "Gyro ..." rate descriptor. Public so
        /// SourceEvaluator can special-case gyro: both stick and mouse
        /// targets are rate-direct, and the stick (absolute-axis) path
        /// flips the sign so the stick deflects toward the twist. Saves
        /// SourceEvaluator re-parsing the descriptor.</summary>
        public static bool IsGyroDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && descriptor.StartsWith("Gyro ", StringComparison.Ordinal);

        /// <summary>True for the absolute cursor-position descriptors
        /// ("Mouse Position X" / "Mouse Position Y", issue #107). Drives the
        /// per-source Mouse Cursor Sensitivity slider's visibility and the
        /// reader branches that pull from <see cref="MouseCursorProvider"/>.</summary>
        public static bool IsMouseCursorDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && descriptor.StartsWith("Mouse Position ", StringComparison.Ordinal);

        /// <summary>Reads the per-source absolute cursor axis (issue #107): pulls
        /// the normalized cursor position from <see cref="MouseCursorProvider"/>,
        /// selects the X or Y component from the descriptor, applies the per-source
        /// <see cref="MappingSource.MouseCursorSensitivity"/>, then clamps to
        /// [-1..+1]. With sensitivity 1.0 the stick reaches full deflection at 10%
        /// of screen width from center (the provider already divides by width/10).
        /// Returns 0 for non-cursor descriptors or an unwired provider. Invert is
        /// applied by the public Evaluate* wrappers, not here (matches the gyro and
        /// generic-axis paths).</summary>
        private static float ReadTunedMouseCursor(MappingSource src)
        {
            if (src == null) return 0f;
            var provider = MouseCursorProvider;
            if (provider == null) return 0f;
            var (normX, normY) = provider();

            string s = src.Descriptor ?? "";
            float baseVal;
            if (s.EndsWith(" X", StringComparison.Ordinal)) baseVal = normX;
            else if (s.EndsWith(" Y", StringComparison.Ordinal)) baseVal = normY;
            else return 0f;

            float v = baseVal * (float)src.MouseCursorSensitivity;
            if (v < -1f) v = -1f;
            else if (v > 1f) v = 1f;
            return v;
        }

        // ─── Mouse Travel (#600) ───────────────────────────────────────
        // "Mouse Travel X" / "Mouse Travel Y": a mouse's raw counts
        // (CustomInputState.MouseRawDX / MouseRawDY) added up and held as a
        // position from -1 to 1. The position is a mapping row's own, kept
        // in the slot's SourceKindRuntime with the row's settings, so only
        // a read through SourceEvaluator moves it or answers it. The
        // readers of this class have no row: there the family reads at
        // rest, as a flick stick does off its mouse row.

        /// <summary>The family's prefix, before the X or the Y.</summary>
        public const string MouseTravelPrefix = "Mouse Travel ";

        /// <summary>The two descriptors of the family.</summary>
        public const string MouseTravelXDescriptor = "Mouse Travel X", MouseTravelYDescriptor = "Mouse Travel Y";

        /// <summary>The scroll wheels held as a position (#600): Wheel
        /// Travel reads the wheel, Wheel Travel Sideways the sideways wheel,
        /// in Windows' wheel units (120 a notch, a fine-scrolling wheel's
        /// smaller steps kept whole).</summary>
        public const string WheelTravelDescriptor = "Wheel Travel", WheelTravelSidewaysDescriptor = "Wheel Travel Sideways";

        /// <summary>True for the travel family, whose counts are held as a
        /// wheel's position: "Mouse Travel X", "Mouse Travel Y", "Wheel
        /// Travel" and "Wheel Travel Sideways". An axis marked as moving
        /// relatively joins it by its source's flag
        /// (<see cref="MappingSource.ParamAxisRelative"/>).</summary>
        public static bool IsMouseTravelDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && (descriptor.StartsWith(MouseTravelPrefix, StringComparison.Ordinal)
                || descriptor == WheelTravelDescriptor || descriptor == WheelTravelSidewaysDescriptor);

        /// <summary>The counts one pass of a mouse adds to a travel source:
        /// sideways for X, toward the user for Y, the frame the mouse's
        /// speed axes have, and the wheels' own units, up and right
        /// positive. 0 for any other descriptor.</summary>
        public static int MouseTravelCounts(CustomInputState state, string descriptor)
        {
            if (state == null || descriptor == null) return 0;
            if (descriptor == WheelTravelDescriptor) return state.MouseRawWheel;
            if (descriptor == WheelTravelSidewaysDescriptor) return state.MouseRawWheelH;
            if (descriptor.EndsWith(" X", StringComparison.Ordinal)) return state.MouseRawDX;
            if (descriptor.EndsWith(" Y", StringComparison.Ordinal)) return state.MouseRawDY;
            return 0;
        }

        /// <summary>The place of a numbered axis or slider in its state
        /// array: "Axis 3" is axis 3, "Slider 1" is slider 1. False for any
        /// other descriptor, a relative axis's only readable forms.</summary>
        public static bool TryParseRelativeAxis(string descriptor, out bool slider, out int index)
        {
            slider = false;
            index = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            string rest;
            if (descriptor.StartsWith("Axis ", StringComparison.Ordinal)) rest = descriptor.Substring(5);
            else if (descriptor.StartsWith("Slider ", StringComparison.Ordinal)) { rest = descriptor.Substring(7); slider = true; }
            else return false;
            if (!int.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index))
                return false;
            return slider ? index < CustomInputState.MaxSliders : index < CustomInputState.MaxAxis;
        }

        /// <summary>A relative axis's reading, 0 to 65535, or -1 when the
        /// state has no such axis.</summary>
        public static int RelativeAxisReading(CustomInputState state, string descriptor)
        {
            if (state == null || !TryParseRelativeAxis(descriptor, out bool slider, out int index)) return -1;
            return slider ? state.Sliders[index] : state.Axis[index];
        }

        /// <summary>The change between two readings of a running total
        /// that SDL hands over as a 16-bit axis, taken the short way round:
        /// DirectInput keeps a relative axis as a running total in its
        /// absolute mode, and SDL casts it to 16 bits, so a total that
        /// passes an end comes in at the other.</summary>
        public static int RelativeAxisChange(int previous, int now)
        {
            int change = (now - previous) & 0xFFFF;
            return change >= 0x8000 ? change - 0x10000 : change;
        }

        /// <summary>The running total of a relative value of a device's own
        /// HID reports (#600), for an axis or slider marked as moving
        /// relatively: the device's GUID, whether the source names a slider,
        /// and its number. Null where the device's reports give none, and
        /// then the axis's own reading is taken as a running total. The app
        /// answers from RelativeHidAxes, which reads the reports through Raw
        /// Input, since DirectInput hands SDL only a report's last movement.
        /// Unwired, every device answers null.</summary>
        public static Func<string, bool, int, long?> RelativeAxisTotalProvider { get; set; }

        /// <summary>The app's wheel for a travel-family source (#600) that a
        /// reader with no wheel of its own reads: a menu's host and click, a
        /// macro's trigger, an activator, an engage input. The app steps it on
        /// the slot's runtime and answers its position from -1 to 1, so the
        /// source moves and presses as a row's does: the state, the source,
        /// the slot and the device. Null for a read it does not take (off the
        /// polling thread, no slot), and the source then reads at rest, as it
        /// does unwired.</summary>
        public static Func<CustomInputState, MappingSource, int, string, double?> TravelPositionProvider { get; set; }

        /// <summary>The device a mapping reads is a mouse (#600), by its
        /// GUID: a mouse's Axis 0 and 1 are Mouse Speed X and Y, which take
        /// their own settings. The app answers from its device list.
        /// Unwired, no device is a mouse, and Axis 0 and 1 read as plain
        /// axes.</summary>
        public static Func<string, bool> IsMouseDeviceProvider { get; set; }

        /// <summary>Where the pointer is and the monitor it is on (#600), in
        /// pixels: its place, its monitor's center, and the pixels that
        /// make the whole stick at Sensitivity 1 (a tenth of that monitor's
        /// width). Mouse Position reads it when it smooths, anchors or
        /// stays. Unwired, null, and those read from
        /// <see cref="MouseCursorProvider"/>.</summary>
        public static Func<(double x, double y, double centerX, double centerY, double unit)?> MouseCursorPointProvider { get; set; }

        /// <summary>The Mouse Speed axes' scale: an axis unit for each
        /// count a second (SdlMouseWrapper's MotionScale 2,048 over 1,000).
        /// 16,000 counts a second reach the whole stick.</summary>
        public const double MouseSpeedAxisScale = 2.048;

        /// <summary>The speed that reaches the whole stick at Sensitivity
        /// 1, in counts a second.</summary>
        public const double MouseSpeedFullCounts = 32767 / MouseSpeedAxisScale;

        /// <summary>The road a game reports, for a "Mouse Travel" source
        /// whose Centering is From Telemetry or whose Lock at Speed is set:
        /// the car's speed in meters a second, below 0 while no game sends
        /// one, the grip under its front wheels against dry asphalt's, 0
        /// while no game says, and whether Lock at Speed applies (the Game
        /// Telemetry extra is on). The app answers from its telemetry hub
        /// and asks the hub to keep reading, so only a source that uses the
        /// answer asks. Unwired, no game sends anything.</summary>
        public static Func<(double speed, double grip, bool lockAtSpeed)> MouseTravelRoadProvider { get; set; }

        /// <summary>The steering force a game sends the slot's virtual
        /// wheel, from -1 to 1, for a "Mouse Travel" source whose Centering
        /// is From the Game's Force. Its sign is the axis's, as
        /// ForceFeedbackState.ComputeWheelSteeringPeak reads a game's force:
        /// a positive force comes from the positive side and pushes toward
        /// lower values. 0 while no game sends one. Unwired, none does.</summary>
        public static Func<int, double> MouseTravelForceProvider { get; set; }

        /// <summary>The app's wheel position for a travel-family source
        /// (<see cref="TravelPositionProvider"/>), or null for any other
        /// source, or where the app takes no read.</summary>
        internal static double? TravelPosition(CustomInputState state, MappingSource src, int slotIndex, string evaluatedDeviceGuid)
            => TravelPositionProvider is { } travel && SourceEvaluator.IsMouseTravel(src)
                ? travel(state, src, slotIndex, evaluatedDeviceGuid) : null;

        /// <summary>A "Mouse Travel" position as a button: pressed once the
        /// wheel is past the source's deadzone, the gravity-lean pair's
        /// grammar for a position. Half picks one side and Invert which,
        /// and Either reads both sides again.</summary>
        public static bool MouseTravelAsButton(double position, MappingSource src, int globalThresholdPercent)
        {
            if (src == null) return false;
            float v = (float)position;
            float threshold = Math.Max(EffectiveThresholdPercent(src, globalThresholdPercent), 1) / 100f;
            if (src.HalfAxis && !src.Bidirectional)
                return src.Invert ? v < -threshold : v > threshold;
            return Math.Abs(v) > threshold;
        }

        /// <summary>A "Mouse Travel" position on a stick or another two-way
        /// axis. The whole axis takes the source's own shaping (inner
        /// deadzone, outer range, curve and anti-deadzone, with the deadzone
        /// read on this axis alone since the wheel has no partner axis) and
        /// Invert turns it around. Under Half the side Invert picks runs 0
        /// to 1 and the other reads 0, Either folds both sides to one, and
        /// Flip Output turns the result around.</summary>
        public static float MouseTravelAsBipolar(double position, MappingSource src)
        {
            if (src == null) return 0f;
            // One that comes back slowly nears center without reaching it,
            // so it is there once its axis would read rest.
            float v = CountsFromRest(MouseAxisReading(position)) == 0 ? 0f : (float)position;
            if (src.HalfAxis)
            {
                float half = src.Bidirectional ? Math.Min(1f, Math.Abs(v))
                    : src.Invert ? (v < 0 ? Math.Min(1f, -v) : 0f)
                    : (v > 0 ? Math.Min(1f, v) : 0f);
                return src.InvertOutput ? -half : half;
            }
            if (src.ParamStickDeadZoneShape != 0)
                v = ApplyStickDeadZoneShape(null, src, -1, v);
            v = ApplyCurveRangeShaping(v, src);
            return src.Invert ? -v : v;
        }

        /// <summary>The sign <see cref="MouseTravelAsBipolar"/> puts between
        /// a travel position and the axis it answers: Invert outside Half,
        /// and under Half the side Invert picks times Flip Output. Under
        /// Either (<paramref name="folds"/>) the axis reads how far the wheel
        /// is from center either way, and the sign is Flip Output's on the
        /// positive side and the other on the negative side.</summary>
        public static double MouseTravelBipolarSign(MappingSource src, out bool folds)
        {
            folds = false;
            if (src == null) return 1.0;
            if (!src.HalfAxis) return src.Invert ? -1.0 : 1.0;
            double flip = src.InvertOutput ? -1.0 : 1.0;
            if (src.Bidirectional)
            {
                folds = true;
                return flip;
            }
            return src.Invert ? -flip : flip;
        }

        /// <summary>A "Mouse Travel" position as a trigger's pull: how far
        /// the wheel is from center, either way, and Invert reads the pull
        /// the other way around. Under Half one side pulls and Invert picks
        /// which.</summary>
        public static float MouseTravelAsTrigger(double position, MappingSource src)
        {
            if (src == null) return 0f;
            float v = (float)position;
            if (src.HalfAxis)
                return src.Bidirectional ? Math.Min(1f, Math.Abs(v)) : Math.Max(0f, Math.Min(1f, src.Invert ? -v : v));
            float pull = Math.Min(1f, Math.Abs(v));
            return src.Invert ? 1f - pull : pull;
        }

        /// <summary>A mouse's Axis 0 or 1 that steers by its own Mouse Speed
        /// settings (#600), as a trigger's pull. Its answer, -1 to 1, is
        /// read as the centered axis it stands for, in the plain read's
        /// shape (<see cref="AxisPull"/>, <see cref="AxisPullTail"/>), so a
        /// setting moved off its default changes the speed and nothing else:
        /// without Half the pull rests at half, Half pulls on the side Invert
        /// picks, and the source's Sensitivity, Acceleration, curve and
        /// stamped dead zone act as they do there. Outside Half, Invert reads
        /// the pull the other way, as the plain read's evaluator does.</summary>
        public static float MouseSpeedAsTrigger(double speed, MappingSource src, CustomInputState state)
        {
            if (src == null) return 0f;
            int idx = src.Descriptor == "Axis 1" ? 1 : 0;
            float pull = AxisPullTail(src, AxisPull(state, src, idx, MouseAxisReading(speed)));
            if (InvertConsumedByHalfAxisRead(src)) return pull;
            return src.Invert ? 1f - pull : pull;
        }

        /// <summary>The stick read of <see cref="MouseSpeedAsTrigger"/>'s
        /// source, in the plain read's shape: Acceleration comes before the
        /// curve, and under Half the side that reads takes the curve, the
        /// outer range and the anti-deadzone, as the whole axis does. A
        /// wheel's position under Half has none of them
        /// (<see cref="MouseTravelAsBipolar"/>).</summary>
        public static float MouseSpeedAsBipolar(double speed, MappingSource src)
        {
            if (src == null) return 0f;
            float v = MouseTravelAsBipolar(ApplyPerSourceAccel(src, (float)speed), src);
            return src.HalfAxis ? ApplyCurveRangeShaping(v, src) : v;
        }

        /// <summary>The button read of <see cref="MouseSpeedAsTrigger"/>'s
        /// source: the plain read of the axis it stands for
        /// (<see cref="AxisPressed"/>), which spends Invert inside.</summary>
        public static bool MouseSpeedAsButton(double speed, MappingSource src, int globalThresholdPercent)
            => src != null && AxisPressed(src, MouseAxisReading(speed),
                Math.Max(EffectiveThresholdPercent(src, globalThresholdPercent), 0) / 100.0);

        /// <summary>A mouse source's answer, -1 to 1, as the axis reading it
        /// stands for, 0 to 65535 with rest at 32767, the mouse readers'
        /// center.</summary>
        private static int MouseAxisReading(double answer)
            => double.IsFinite(answer) ? (int)Math.Clamp(Math.Round(32767 + answer * 32767), 0, 65535) : 32767;

        /// <summary>Mouse Position steering by its own settings (#600) as a
        /// trigger's pull, in the plain read's shape: how far the pointer
        /// is from its origin either way, with Invert reading the pull the
        /// other way. The plain read reads no Half on this family.</summary>
        public static float MousePositionAsTrigger(double position, MappingSource src)
        {
            if (src == null) return 0f;
            float pull = Math.Min(1f, Math.Abs((float)position));
            return src.Invert ? 1f - pull : pull;
        }

        /// <summary>Mouse Position steering by its own settings as a button,
        /// in the plain read's shape: pressed once the pointer is past the
        /// source's deadzone either way, and Invert turns that around.</summary>
        public static bool MousePositionAsButton(double position, MappingSource src, int globalThresholdPercent)
        {
            if (src == null) return false;
            bool past = Math.Abs((float)position) > Math.Max(EffectiveThresholdPercent(src, globalThresholdPercent), 1) / 100f;
            return src.Invert ? !past : past;
        }

        /// <summary>The lineage's default aim-range normalization. All four
        /// Touchmote variants on disk ship pointer_marginsLeftRight = 0.4 and
        /// pointer_marginsTopBottom = 0.5 as DEFAULTS (each repo's
        /// WiiTUIO/Properties/Settings.cs), mapping camera position 0..1
        /// onto [-margin .. 1+margin] (ScreenPositionCalculator.cs:71-77,
        /// applied at :194-195), which in centered aim units is exactly a
        /// stretch of 1 + 2*margin. Both sensor-bar LEDs must stay inside
        /// the camera view for a pair midpoint, so tracked aim physically
        /// cannot reach +/-1; without this stretch the cursor walls off
        /// inside the screen in EVERY pointer mode (the border transform is
        /// identity inside its region, so the border modes hit the same
        /// wall; owner bench, 2026-07-11). The old single-dot fallback
        /// masked this by accident: the raw surviving dot extended the
        /// apparent range past the pair bound.</summary>
        internal const float IrMarginStretchX = 1.8f;
        internal const float IrMarginStretchY = 2.0f;

        /// <summary>Reads the per-source Wii IR pointer axis (issue #146): pulls the
        /// normalized pointer from the device's own <see cref="CustomInputState.Ir"/>
        /// (so two remotes never share a pointer), selects X or Y from the
        /// descriptor, applies the per-source
        /// <see cref="MappingSource.IrPointerSensitivity"/>, then clamps to
        /// [-1..+1]. While no dot pair is seen (Detected false) it serves the last
        /// aim it read for this device, slot and axis (#485): a light gun on a
        /// stick otherwise jumped to the middle of the screen whenever an LED
        /// left the camera's view near an edge. A remote that has not seen the
        /// bar since it connected, since a profile switch or since its slot's
        /// rows were replaced reads center. Invert is applied by the public
        /// Evaluate* wrappers, matching the cursor and gyro paths.</summary>
        private static float ReadTunedIrPointer(CustomInputState state, MappingSource src, int slotIndex, string deviceGuid)
        {
            if (src == null || state == null) return 0f;

            string s = src.Descriptor ?? "";
            char axis;
            if (s.EndsWith(" X", StringComparison.Ordinal)) axis = 'X';
            else if (s.EndsWith(" Y", StringComparison.Ordinal)) axis = 'Y';
            else return 0f;

            string dev = deviceGuid ?? "";
            // A preview off the poll thread reads without writing (PreviewReadScope).
            bool readOnly = _previewRead;
            if (!state.Ir.Detected)
            {
                // Sight lost: hold the last aim, and drop the smoothing state
                // so a re-acquire snaps instead of sliding in from stale.
                if (!readOnly) _irEmaPrev.TryRemove((dev, slotIndex, axis), out _);
                return _irHeld.TryGetValue((dev, slotIndex, axis), out float held)
                    ? ScaleIrAim(held, src)
                    : 0f;
            }

            // Lineage margin stretch first, then the bar offset in its
            // post-stretch (screen-space) meaning, matching Touchmote's
            // pixel-space offsetY applied after the margin scale
            // (ScreenPositionCalculator.cs:194-195).
            float baseVal = (axis == 'X' ? state.Ir.X : state.Ir.Y)
                * (axis == 'X' ? IrMarginStretchX : IrMarginStretchY);

            // Per-(device, slot) Pointer group tuning: sensor-bar vertical offset
            // (Y only, Touchmote offsetY) then EMA smoothing, applied HERE at
            // the slot-scoped read (not the per-device wrapper) so each virtual
            // controller keeps its own pointer feel. Same order the wrapper
            // used: offset -> smoothing -> sensitivity -> clamp.
            // A calibrated remote's window already measured where the bar
            // sits (#485), and a GunCon 2's beam window has no bar at all,
            // so the offset would shift either aim off its window.
            var tuning = IrTuningProvider?.Invoke(dev, slotIndex);
            if (tuning.HasValue)
            {
                if (axis == 'Y' && !state.Ir.Calibrated) baseVal += tuning.Value.barOffset;
                float sm = Math.Clamp(tuning.Value.smoothing, 0f, 0.95f);
                if (sm > 0f)
                {
                    var key = (dev, slotIndex, axis);
                    if (_irEmaPrev.TryGetValue(key, out var prev))
                    {
                        if (prev.Seq == _pollFrameSeq)
                        {
                            baseVal = prev.Value; // second row, same poll
                        }
                        else
                        {
                            baseVal = prev.Value + (baseVal - prev.Value) * (1f - sm);
                            if (!readOnly) _irEmaPrev[key] = (baseVal, _pollFrameSeq);
                        }
                    }
                    else if (!readOnly)
                    {
                        _irEmaPrev[key] = (baseVal, _pollFrameSeq); // seed unsmoothed
                    }
                }
            }

            if (!readOnly) _irHeld[(dev, slotIndex, axis)] = baseVal;
            return ScaleIrAim(baseVal, src);
        }

        /// <summary>The per-source sensitivity, then the clamp to [-1..+1].</summary>
        private static float ScaleIrAim(float baseVal, MappingSource src)
        {
            float v = baseVal * (float)src.IrPointerSensitivity;
            if (v < -1f) v = -1f;
            else if (v > 1f) v = 1f;
            return v;
        }

        /// <summary>Drops one device's IR pointer memory across every slot: the
        /// held aim (#485) and the smoothing state. Called from the device
        /// removal path beside <see cref="ResetTouchMomentumForDevice"/>, and
        /// when a new connection binds (UserDevice.LoadFromDevice), so a remote
        /// that reconnects starts from center rather than from the aim it held
        /// when it left.</summary>
        public static void ForgetIrPointerForDevice(string deviceGuid)
        {
            if (string.IsNullOrEmpty(deviceGuid)) return;
            PostIrForget(IrForgetDevice, deviceGuid, -1);
        }

        /// <summary>Drops every device's IR pointer memory on every slot, the
        /// <see cref="ResetTouchMomentum"/> twin that a profile switch runs
        /// beside it (ClearSourceKindRuntime). The held aim carries the
        /// outgoing profile's bar offset and smoothing, so the incoming
        /// profile's rows start from center.</summary>
        public static void ForgetIrPointer() => PostIrForget(IrForgetAll, null, -1);

        /// <summary>Drops one slot's IR pointer memory for every device, the
        /// <see cref="ResetTouchMomentumForSlot"/> twin wired beside
        /// ResetSourceKindRuntimeForSlot: rows replaced wholesale (a paste, a
        /// Copy From, a slot deleted and reused) do not serve the old rows'
        /// held aim.</summary>
        public static void ForgetIrPointerForSlot(int slotIndex) => PostIrForget(IrForgetSlot, null, slotIndex);

        private const int IrForgetAll = 0, IrForgetSlot = 1, IrForgetDevice = 2;

        /// <summary>IR pointer forgets asked for on a thread other than the
        /// poll thread, applied by the poll thread at its next frame boundary
        /// (<see cref="BeginPollFrame"/>), so the forget takes effect between
        /// two frames. A paste on the UI thread or a Remote Link registration
        /// on the link thread can land while the poll thread is between a
        /// remote's X and Y reads: cleared there and then, the read finishing
        /// after it wrote its axis of the old aim back, and the new rows or the
        /// new connection served X from center and Y from before.</summary>
        private static readonly ConcurrentQueue<(int Kind, string Dev, int Slot)> _irForgetsPending = new();

        /// <summary>The thread that last began a frame of the registered run,
        /// 0 from a registration until that run's first frame. A forget it
        /// asks for takes effect at once, since none of its own reads is in
        /// flight: Step 1 binds a new connection before the frame's reads.</summary>
        private static int _pollThreadId;

        private static void PostIrForget(int kind, string dev, int slot)
        {
            // The check and the clear under the lock a registration takes. An
            // old loop that passed the check just before a new run registered
            // cleared between the new run's X and Y reads. Under the lock, its
            // clear finishes before the registration, or it finds itself no
            // longer the poll thread and queues.
            lock (_pollRunLock)
            {
                if (Environment.CurrentManagedThreadId == System.Threading.Volatile.Read(ref _pollThreadId))
                    ApplyIrForget(kind, dev, slot);
                else
                    _irForgetsPending.Enqueue((kind, dev, slot));
            }
        }

        private static void ApplyIrForget(int kind, string dev, int slot)
        {
            if (kind == IrForgetAll)
            {
                _irHeld.Clear();
                _irEmaPrev.Clear();
                return;
            }
            foreach (var k in _irHeld.Keys)
                if (IrForgetMatches(kind, dev, slot, k.Dev, k.Slot)) _irHeld.TryRemove(k, out _);
            foreach (var k in _irEmaPrev.Keys)
                if (IrForgetMatches(kind, dev, slot, k.Dev, k.Slot)) _irEmaPrev.TryRemove(k, out _);
        }

        private static bool IrForgetMatches(int kind, string dev, int slot, string keyDev, int keySlot)
            => kind == IrForgetSlot
                ? keySlot == slot
                : string.Equals(keyDev, dev, StringComparison.OrdinalIgnoreCase);

        /// <summary>Sensor counts per SECOND that map to full deflection for
        /// the Joy-Con 2 mouse sources (issue #154). Chosen for parity with a
        /// real mouse in PadForge: SdlMouseWrapper maps 16,000 counts/s to
        /// full scale (MotionScale 2048 per count-per-poll at the 1 ms
        /// default, i.e. 16 counts in one poll = full scale). The sensor and
        /// a physical mouse therefore feel identical through the same
        /// mapping grid.</summary>
        private const float JoyCon2MouseCountsPerSecFullScale = 16000f;

        // Per-device sliding-window velocity for the Joy-Con 2 mouse (#331).
        // The old per-poll form was a center/spike comb whenever the pad's
        // report rate sat below the polling rate, and its scale depended on
        // the polling interval. Keyed by deviceGuid, stepped once per poll
        // frame (multiple mapping rows reading the same source in one poll
        // must not add the same counts twice), polling thread only.
        private sealed class Jc2MouseVelocityState
        {
            public readonly RelativeVelocityWindow Window = new RelativeVelocityWindow();
            public ulong FrameSeq; // 0 = never seen (_pollFrameSeq starts at 1)
            public float CpsX, CpsY;
        }
        private static readonly ConcurrentDictionary<string, Jc2MouseVelocityState>
            _jc2MouseVelocity = new();

        /// <summary>Reads a Joy-Con 2 optical mouse motion source
        /// ("Mouse Motion X" / "Mouse Motion Y", issue #154) as a bipolar
        /// [-1..+1] windowed velocity (#331). The per-source
        /// <see cref="MappingSource.IrPointerSensitivity"/> scales it like the
        /// IR pointer (default 1.0), so a row can be made faster or slower
        /// without touching the shared constant. Invert rides the public
        /// Evaluate* wrappers, matching the other engine families.</summary>
        private static float ReadJoyCon2MouseMotion(CustomInputState state, MappingSource src, string deviceGuid)
        {
            if (state == null || src?.Descriptor == null) return 0f;
            string s = src.Descriptor;
            bool wantX;
            if (s.EndsWith(" X", StringComparison.Ordinal)) wantX = true;
            else if (s.EndsWith(" Y", StringComparison.Ordinal)) wantX = false;
            else return 0f;

            var vel = _jc2MouseVelocity.GetOrAdd(deviceGuid ?? string.Empty,
                static _ => new Jc2MouseVelocityState());
            // A preview off the poll thread adds no sample (PreviewReadScope).
            if (!_previewRead && vel.FrameSeq != _pollFrameSeq)
            {
                vel.FrameSeq = _pollFrameSeq;
                vel.Window.Add(System.Diagnostics.Stopwatch.GetTimestamp(),
                    state.JoyCon2MouseDX, state.JoyCon2MouseDY, 0f);
                vel.Window.CountsPerSecond(out vel.CpsX, out vel.CpsY, out _);
            }

            float cps = wantX ? vel.CpsX : vel.CpsY;
            float v = cps / JoyCon2MouseCountsPerSecFullScale * (float)src.IrPointerSensitivity;
            if (v < -1f) v = -1f;
            else if (v > 1f) v = 1f;
            return v;
        }

        /// <summary>Reads a Wii Balance Board derived source (issue #146). The four
        /// corner load cells arrive on the gamepad stick axes
        /// (<see cref="CustomInputState.Axis"/> indices 0/1/3/4 = TopLeft /
        /// BottomLeft / TopRight / BottomRight, each raw int16 + 32768). Returns:
        ///   "Balance Lean X"  → center-of-gravity offset left↔right, bipolar [-1..+1]
        ///   "Balance Lean Y"  → CoG offset back↔front, bipolar [-1..+1]
        ///   "Balance Total Weight" → unipolar [0..1] of the kg sum over
        ///       <see cref="BalanceMaxKg"/>.
        /// All three are made of kilograms, each corner's count interpolated by
        /// <see cref="BalanceCalibrationProvider"/>. A corner's count at 0 kg is its
        /// own, 1,164 to 19,881 on the five boards WiiBrew lists, where 17 kg add
        /// about 1,700. A ratio of the counts leaned with nobody on the board, and
        /// moved a tenth to a fifth of its range when 68 kg went from one side to the
        /// other. The raw counts are the fallback while no calibration is
        /// known.</summary>
        private static float ReadTunedBalanceBoard(CustomInputState state, MappingSource src, string deviceGuid)
        {
            if (src == null || state == null || state.Axis == null) return 0f;

            // Raw int16 load cells (undo the +32768 unsigned shift). Clamp negatives
            // to 0: an unloaded cell can read slightly below zero, which would skew
            // the ratios and the sum.
            float tl = Math.Max(0, state.Axis[0] - 32768);
            float bl = Math.Max(0, state.Axis[1] - 32768);
            float tr = Math.Max(0, state.Axis[3] - 32768);
            float br = Math.Max(0, state.Axis[4] - 32768);

            // Caller-resolved guid (EffectiveDeviceGuid), not the bare
            // src.DeviceGuid: an empty source guid is the documented
            // "the device on this slot" form and the provider returns
            // null (uncalibrated) for it, same trap as the gesture
            // providers above.
            var cal = BalanceCalibrationProvider?.Invoke(deviceGuid ?? "");
            bool inKg = cal != null && cal.Length >= 12;
            if (inKg)
            {
                tl = RawCornerToKg(tl, cal, 0);
                bl = RawCornerToKg(bl, cal, 1);
                tr = RawCornerToKg(tr, cal, 2);
                br = RawCornerToKg(br, cal, 3);
            }

            string s = src.Descriptor ?? "";

            if (s.EndsWith("Lean X", StringComparison.Ordinal))
                return BalanceLean(tr, br, tl, bl, inKg);
            if (s.EndsWith("Lean Y", StringComparison.Ordinal))
                return BalanceLean(tl, tr, bl, br, inKg);
            if (s.EndsWith("Total Weight", StringComparison.Ordinal))
            {
                float kg = tl + bl + tr + br;
                // No calibration yet: a coarse kg from the raw sum, replaced the
                // moment the calibration arrives. It still grows with the weight,
                // with each corner's own zero on top.
                if (!inKg) kg /= 200f;
                if (kg < 0f) kg = 0f;
                return Math.Min(1f, kg / BalanceMaxKg);
            }
            return 0f;
        }

        /// <summary>The weight a board has to carry before it leans, in kg. The
        /// ratio of less is the ratio of what the sensors drift, so a board with
        /// nobody on it reads the middle (WiiBalanceWalker FormMain.cs:312,
        /// "minimal weight of 5kg").</summary>
        private const float BalanceLeanMinKg = 5f;

        /// <summary>How far the weight on a board has shifted to one side, from
        /// the two corners there and the two across from them: -1 to 1, 0 in the
        /// middle. A corner below its own zero carries nothing.</summary>
        private static float BalanceLean(float side1, float side2, float across1, float across2, bool inKg)
        {
            float side = Math.Max(0f, side1) + Math.Max(0f, side2);
            float across = Math.Max(0f, across1) + Math.Max(0f, across2);
            float total = side + across;
            return total <= (inKg ? BalanceLeanMinKg : 1f) ? 0f : (side - across) / total;
        }

        /// <summary>Interpolates one raw corner load-cell reading to kilograms using
        /// the board's three reference points (Kg0, Kg17, Kg34), the documented Wii
        /// Balance Board piecewise-linear curve (WiimoteLib GetBalanceBoardSensorValue):
        /// below the 17 kg point it scales 0→17 kg across Kg0→Kg17, at or above it
        /// scales 17→34 kg across Kg17→Kg34 and extrapolates past 34 kg.</summary>
        private static float RawCornerToKg(float raw, float[] cal, int corner)
        {
            float kg0 = cal[corner * 3 + 0];
            float kg17 = cal[corner * 3 + 1];
            float kg34 = cal[corner * 3 + 2];
            if (raw < kg17)
            {
                float span = kg17 - kg0;
                return span > 0f ? 17f * (raw - kg0) / span : 0f;
            }
            float span2 = kg34 - kg17;
            return span2 > 0f ? 17f * (raw - kg17) / span2 + 17f : 17f;
        }

        /// <summary>The gravity-lean input descriptor. A first-class picker
        /// entry (like "Gyro Roll"): mapping it to an axis target drives that
        /// axis from controller tilt via <c>SourceKindRuntime.TickMotionLean</c>.
        /// SourceEvaluator routes a Direct source carrying this descriptor into
        /// the same math as Kind="MotionLeanX"; per-source ParamMotionInnerDz /
        /// ParamMotionOuterDz / ParamControllerOrientation tune it (defaults
        /// 15 / 135 / Forward — the JSM motion-deadzone defaults).</summary>
        public const string MotionLeanDescriptor = "Motion Lean";

        /// <summary>True when the descriptor is <see cref="MotionLeanDescriptor"/>.</summary>
        public static bool IsMotionLeanDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && string.Equals(descriptor.Trim(), MotionLeanDescriptor, StringComparison.OrdinalIgnoreCase);

        /// <summary>The auxiliary-accelerometer twin of
        /// <see cref="MotionLeanDescriptor"/> (issue #199): tilt derived from
        /// the Nunchuk / left Joy-Con gravity instead of the primary body's.
        /// Exact-match descriptor like the primary; the display label is
        /// contextual per device ("Nunchuk Lean" on Wii remotes) but this one
        /// internal string is what persists. Starts with "Motion " so it
        /// inherits the same benign IsMotionDescriptor classification the
        /// primary already has, and the leading 'M' keeps it clear of the
        /// I/H prefix grammar.</summary>
        public const string MotionLeanAuxDescriptor = "Motion Lean L";

        /// <summary>The shake pair (#364, asked in discussion #358): the
        /// accelerometer's MAGNITUDE leaving 1 g, as an envelope. Shake is a
        /// magnitude event, not an orientation, so the read is tilt-immune
        /// by construction: a slow reorientation keeps |accel| at gravity
        /// and never fires it, which is the discriminator the lean pair
        /// lacks. The envelope (150 ms decay, computed app-side beside the
        /// gravity EMA) bridges the magnitude's zero crossings during an
        /// oscillating shake: Dolphin's canonical emulated shake is 10 cm
        /// of travel at 6 Hz (InputCommon Force.cpp, Shake::Shake), so raw
        /// thresholding would flutter at twice that rate. Same "Motion "
        /// prefix rationale as the lean pair above.</summary>
        public const string MotionShakeDescriptor = "Motion Shake";

        /// <summary>The aux (Nunchuk / left Joy-Con) twin of
        /// <see cref="MotionShakeDescriptor"/>, displayed contextually
        /// ("Nunchuk Shake" on a Wii Remote).</summary>
        public const string MotionShakeAuxDescriptor = "Motion Shake L";

        /// <summary>True when the descriptor is <see cref="MotionShakeDescriptor"/>.</summary>
        public static bool IsMotionShakeDescriptor(string descriptor)
            => descriptor != null
            && string.Equals(descriptor.Trim(), MotionShakeDescriptor, StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the descriptor is <see cref="MotionShakeAuxDescriptor"/>.</summary>
        public static bool IsMotionShakeAuxDescriptor(string descriptor)
            => descriptor != null
            && string.Equals(descriptor.Trim(), MotionShakeAuxDescriptor, StringComparison.OrdinalIgnoreCase);

        /// <summary>Per-device shake envelope, normalized 0..1 with full
        /// scale at 2 g of magnitude deviation. The App computes it beside
        /// the gravity EMA (same tick, same lock) and this returns 0 for an
        /// unknown device or before any accel arrives.</summary>
        public static Func<string, float> ShakeEnvelopeProvider { get; set; }

        /// <summary>Aux twin of <see cref="ShakeEnvelopeProvider"/>, over
        /// the Nunchuk / left Joy-Con accelerometer.</summary>
        public static Func<string, float> ShakeEnvelopeProviderAux { get; set; }

        /// <summary>The shake envelope for a source, sensitivity-scaled and
        /// clamped to 0..1. Unsigned by nature: an envelope has no
        /// direction, so HalfAxis and Invert do not apply.</summary>
        internal static float ReadShakeEnvelope(MappingSource src, string deviceGuid, bool aux)
        {
            var provider = aux ? ShakeEnvelopeProviderAux : ShakeEnvelopeProvider;
            float env = provider?.Invoke(deviceGuid ?? "") ?? 0f;
            float sens = PerSourceSensitivity(src);
            if (sens != 1f) env *= sens;
            return env < 0f ? 0f : (env > 1f ? 1f : env);
        }

        /// <summary>Default button threshold for a shake source, percent of
        /// full scale: 25% of the 2 g range is about 0.5 g of deviation,
        /// which a deliberate flick clears easily and handling noise does
        /// not. The per-source DeadZone overrides it, the same grammar as
        /// every other derived family.</summary>
        internal const int ShakeButtonDefaultThresholdPercent = 25;

        /// <summary>True when the descriptor is <see cref="MotionLeanAuxDescriptor"/>.</summary>
        public static bool IsMotionLeanAuxDescriptor(string descriptor)
            => !string.IsNullOrEmpty(descriptor)
            && string.Equals(descriptor.Trim(), MotionLeanAuxDescriptor, StringComparison.OrdinalIgnoreCase);

        /// <summary>Flick stick descriptors (#225): first-class inputs like
        /// <see cref="MotionLeanDescriptor"/>, picked from the input dropdown
        /// and mapped to the Mouse X (KbmMouseX) target, on any layer. The
        /// suffix names which of the device's sticks flicks; the axes resolve
        /// through <see cref="GamepadAliasTable"/> (Right → Axis 3/4, Left →
        /// Axis 0/1) so the read follows whatever pad feeds the slot. Tuning
        /// rides the source's ParamFlick* fields.</summary>
        public const string FlickStickRightDescriptor = "Flick Stick Right";
        public const string FlickStickLeftDescriptor = "Flick Stick Left";

        /// <summary>Touch-surface flick stick (translator v26):
        /// "Flick Stick Touchpad N[ Left|Right]". The finger position's
        /// centered vector plays the stick pair's role: touching near the
        /// (window) edge flicks to that angle, sliding around the surface
        /// while touching rotates, lifting releases. The trackpad twin of
        /// the stick descriptors, driving the same
        /// SourceKindRuntime.TickFlickStick math.</summary>
        public const string FlickStickTouchpadPrefix = "Flick Stick Touchpad ";

        /// <summary>True for any flick stick descriptor (stick or touch
        /// surface).</summary>
        public static bool IsFlickStickDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, FlickStickRightDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, FlickStickLeftDescriptor, StringComparison.OrdinalIgnoreCase)
                || TryGetFlickStickTouchpad(s, out _, out _);
        }

        /// <summary>Parses the touch-surface flick descriptor
        /// "Flick Stick Touchpad N[ Left|Right]". Only the horizontal
        /// halves compose (the single-pad left_/right_trackpad split).</summary>
        public static bool TryGetFlickStickTouchpad(string descriptor, out int padIdx, out int half)
        {
            padIdx = -1; half = TouchpadHalfNone;
            if (string.IsNullOrEmpty(descriptor)) return false;
            // Full-result memo: the parse Trims and Substrings before its
            // Split, so the shared token cache can't serve it; the whole
            // parse is a pure function of the descriptor string.
            if (!s_flickTouchpadCache.TryGetValue(descriptor, out var hit))
            {
                hit = ParseFlickStickTouchpadUncached(descriptor);
                if (s_flickTouchpadCache.Count < TypeIndexCacheCap)
                    s_flickTouchpadCache[descriptor] = hit;
            }
            padIdx = hit.PadIdx;
            half = hit.Half;
            return hit.Ok;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int PadIdx, int Half, bool Ok)>
            s_flickTouchpadCache = new(StringComparer.Ordinal);

        private static (int PadIdx, int Half, bool Ok) ParseFlickStickTouchpadUncached(string descriptor)
        {
            int padIdx = -1; int half = TouchpadHalfNone;
            string s = descriptor.Trim();
            if (!s.StartsWith(FlickStickTouchpadPrefix, StringComparison.OrdinalIgnoreCase)) return (padIdx, half, false);
            string tail = s.Substring(FlickStickTouchpadPrefix.Length).Trim();
            string[] parts = tail.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 1 && parts.Length != 2) return (padIdx, half, false);
            if (!int.TryParse(parts[0], out padIdx) || padIdx < 0) return (padIdx, half, false);
            if (parts.Length == 2)
            {
                half = ParseTouchpadHalf(parts[1]);
                return (padIdx, half, half == TouchpadHalfLeft || half == TouchpadHalfRight);
            }
            return (padIdx, half, true);
        }

        /// <summary>The touch-surface flick read: the finger 0 centered
        /// vector in the stick frame ([-1..+1] per axis, +Y down, SDL's
        /// touchpad origin is the upper left), (0,0) when no finger is
        /// down in the window. Renormalized inside a half window so the
        /// half behaves as its own surface, like every other windowed
        /// read.</summary>
        internal static (double x, double y) ReadTouchpadFlickVector(CustomInputState state, int padIdx, int half)
        {
            var pads = state?.Touchpads;
            if (pads == null || padIdx < 0 || padIdx >= pads.Length) return (0, 0);
            var pad = pads[padIdx];
            if (pad == null || pad.MaxFingers <= 0) return (0, 0);
            if (!pad.FingerDown[0]) return (0, 0);
            if (!FingerInTouchpadHalf(pad, 0, half)) return (0, 0);
            float x = RenormalizeTouchpadHalf(pad.FingerX[0], 0, half);
            float y = RenormalizeTouchpadHalf(pad.FingerY[0], 1, half);
            return ((x - 0.5f) * 2f, (y - 0.5f) * 2f);
        }

        /// <summary>Resolves a flick stick descriptor to the canonical stick
        /// axis pair it reads ("Axis 3"/"Axis 4" for Right, "Axis 0"/"Axis 1"
        /// for Left, per <see cref="GamepadAliasTable"/>). False for
        /// non-flick descriptors and for the touch-surface forms (those
        /// read the finger vector, not an axis pair).</summary>
        public static bool TryGetFlickStickAxes(string descriptor, out string xAxis, out string yAxis)
        {
            xAxis = yAxis = null;
            if (!IsFlickStickDescriptor(descriptor)) return false;
            if (TryGetFlickStickTouchpad(descriptor, out _, out _)) return false;
            bool left = descriptor.Trim().EndsWith("Left", StringComparison.OrdinalIgnoreCase);
            xAxis = ResolveGamepadAlias(left ? "Gamepad LeftStickX" : "Gamepad RightStickX");
            yAxis = ResolveGamepadAlias(left ? "Gamepad LeftStickY" : "Gamepad RightStickY");
            return xAxis != null && yAxis != null;
        }

        /// <summary>Constant-true source (translator v25): Steam's
        /// always_on_action switch member, "Always On Command"
        /// (ControllerBinding_SwitchesActionSetAlwaysOn in the shipped
        /// strings; Valve's own controller_neptune_webbrowser template
        /// authors one). The read is unconditionally on; scoping to the
        /// hosting action set rides the row's LayerMask (or the macro
        /// layer gate), so an always-on binding asserts exactly while its
        /// set is active.</summary>
        public const string AlwaysOnDescriptor = "Always On";

        /// <summary>The slot's resolved gyro engage state: on while the
        /// slot's gyro is on (its engage button under Hold, Toggle or
        /// Release To Engage, or the SetGyroEngaged macro bit) and no ratchet
        /// is held, the same per-slot bit the gyro rate read gates on
        /// (<see cref="AimEngageStateProvider"/>). A Steam import gates its
        /// gyro tilt rows on it as a source gate: the client centers a
        /// gyro-held stick while the gyro is off (steamclient64.dll's
        /// deflection and joystick classes output zero when the gyro
        /// activation reads inactive).</summary>
        public const string GyroEngagedDescriptor = "Gyro Engaged";

        /// <summary>Stick deflection-ring descriptors (translator v17,
        /// Steam's joystick Outer Ring Binding). The value is the stick
        /// pair's deflection magnitude, sqrt(x*x + y*y) clamped to [0..1],
        /// the same pair read flick stick uses (Left = Axis 0/1, Right =
        /// Axis 3/4 via <see cref="GamepadAliasTable"/>). The bool read
        /// consumes the source flags as ring geometry: DeadZone percent is
        /// the ring RADIUS (Steam's edge_binding_radius on the 0..32767
        /// deflection scale, the v11 grounding, mapped to percent), and
        /// Invert selects the INNER ring ("the command will be sent when
        /// inside the radius instead of outside", Steam's shipped
        /// EdgeBindingInvert string) instead of the default outer ring.</summary>
        public const string LeftStickRingDescriptor = "Gamepad LeftStickRing";
        public const string RightStickRingDescriptor = "Gamepad RightStickRing";

        /// <summary>Source families whose button read thresholds on the
        /// per-source DeadZone and that no older family test in the two grid
        /// view models admits: the stick and touchpad rings (the radius), the
        /// Motion Shake and Motion Lean pairs, MIDI pitch bend, inbound
        /// rumble, the Ring-Con squeeze and pull, and analog keys, whose
        /// deadzone is the actuation point (#468). MappingItem and
        /// MappingSourceItem show the deadzone slider for these on a button
        /// row, or the threshold the read uses has no control.</summary>
        public static bool IsThresholdedButtonFamily(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            return IsStickRingDescriptor(descriptor)
                || TryParseTouchpadRing(descriptor, out _, out _, out _)
                || IsMotionShakeDescriptor(descriptor) || IsMotionShakeAuxDescriptor(descriptor)
                || IsMotionLeanDescriptor(descriptor) || IsMotionLeanAuxDescriptor(descriptor)
                || string.Equals(descriptor.Trim(), "Midi Pitch Bend", StringComparison.Ordinal)
                || IsRumbleDescriptor(descriptor)
                || IsRingConDescriptor(descriptor)
                || IsAnalogKeyDescriptor(descriptor)
                || IsMouseTravelDescriptor(descriptor);
        }

        /// <summary>True for a source with press depth, the inputs Rapid
        /// Trigger (#482) acts on: an analog key, a numbered axis or slider
        /// (the abstract gamepad sticks and triggers fold to one), a MIDI
        /// control change or pitch bend, touchpad pressure, and the Ring-Con
        /// squeeze and pull. Each one's button read crosses the row's DeadZone
        /// as the input deepens, and its trigger-lane pull is that depth.
        /// Motion, pointer, tilt, rumble and ring sources measure speed, aim,
        /// angle or a radius instead, so a Rapid Trigger source on one reads
        /// as Direct. The evaluator and both editors ask here, so the dropdown
        /// never offers what the engine would ignore.</summary>
        public static bool IsRapidTriggerSource(string descriptor)
        {
            string s = CanonicalDescriptor(descriptor);
            if (s.Length == 0) return false;
            if (s.StartsWith("Axis ", StringComparison.Ordinal)
                || s.StartsWith("Slider ", StringComparison.Ordinal))
                return true;
            if (s.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal))
                return IsAnalogKeyDescriptor(s);
            if (s.StartsWith("Midi ", StringComparison.Ordinal))
                return TryParseMidi(s, out char midiKind, out _) && (midiKind == 'C' || midiKind == 'P');
            return IsTouchpadPressureDescriptor(s) || IsRingConDescriptor(s);
        }

        /// <summary>True for either stick-ring descriptor.</summary>
        public static bool IsStickRingDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, LeftStickRingDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, RightStickRingDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Resolves a stick-ring descriptor to the canonical axis
        /// pair it reads, the <see cref="TryGetFlickStickAxes"/> shape.</summary>
        public static bool TryGetStickRingAxes(string descriptor, out string xAxis, out string yAxis)
        {
            xAxis = yAxis = null;
            if (!IsStickRingDescriptor(descriptor)) return false;
            bool left = descriptor.Trim().StartsWith("Gamepad Left", StringComparison.OrdinalIgnoreCase);
            xAxis = ResolveGamepadAlias(left ? "Gamepad LeftStickX" : "Gamepad RightStickX");
            yAxis = ResolveGamepadAlias(left ? "Gamepad LeftStickY" : "Gamepad RightStickY");
            return xAxis != null && yAxis != null;
        }

        /// <summary>The numbered axes a read of <paramref name="descriptor"/>
        /// takes from a device's <see cref="CustomInputState.Axis"/> array,
        /// for the "(Any Device)" gate. "Axis N" (a "Gamepad ..." stick or
        /// trigger alias included) takes N, and "Slider N" takes the overflow
        /// axis <see cref="CustomInputState.MaxAxis"/> + N, the joystick's raw
        /// axis it stores. A stick ring, or a flick stick on a stick, takes
        /// the stick's X and Y. Every other family takes none. Returns how
        /// many, in <paramref name="first"/> then <paramref name="second"/>.</summary>
        public static int NumberedAxesRead(string descriptor, out int first, out int second)
        {
            first = second = -1;
            if (string.IsNullOrEmpty(descriptor)) return 0;
            descriptor = BoundedReads.InnerOf(descriptor);
            // A family member under a device's own placement reads that
            // device's inputs, so it never enters or reads the memo, which
            // holds the SDL layout's answer.
            if (t_placement != null && IsGamepadAliasDescriptor(descriptor))
            {
                var placed = NumberedAxesReadUncached(descriptor);
                first = placed.First;
                second = placed.Second;
                return placed.Count;
            }
            // Full-result memo, as for the flick touchpad parse: the alias
            // fold and the ring and flick resolves build strings, and the
            // gate asks once per wildcard source per device per poll.
            if (!s_axesReadCache.TryGetValue(descriptor, out var hit))
            {
                hit = NumberedAxesReadUncached(descriptor);
                if (s_axesReadCache.Count < TypeIndexCacheCap)
                    s_axesReadCache[descriptor] = hit;
            }
            first = hit.First;
            second = hit.Second;
            return hit.Count;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, int First, int Second)>
            s_axesReadCache = new(StringComparer.Ordinal);

        private static (int Count, int First, int Second) NumberedAxesReadUncached(string descriptor)
        {
            string c = CanonicalDescriptor(descriptor);
            if (TryGetStickRingAxes(c, out string x, out string y)
                || TryGetFlickStickAxes(c, out x, out y))
            {
                int first = NumberedAxisOf(x), second = NumberedAxisOf(y);
                if (first < 0) { first = second; second = -1; }
                return ((first >= 0 ? 1 : 0) + (second >= 0 ? 1 : 0), first, second);
            }
            int only = NumberedAxisOf(c);
            return (only >= 0 ? 1 : 0, only, -1);
        }

        /// <summary>The stick axis a read of numbered axis
        /// <paramref name="axis"/> through <paramref name="src"/> also takes:
        /// the pair partner (0 and 1, 3 and 4) that the Steam Circle
        /// deadzone (shape 2) and its radial anti-deadzone read on a full-axis
        /// read, when either is set. -1 otherwise, the conditions
        /// <see cref="ApplyStickDeadZoneShape"/> and
        /// <see cref="ApplyCurveRangeShaping"/> test.</summary>
        public static int CompanionAxisRead(MappingSource src, int axis)
        {
            if (src == null || src.ParamStickDeadZoneShape != 2 || src.HalfAxis) return -1;
            int companion = axis switch { 0 => 1, 1 => 0, 3 => 4, 4 => 3, _ => -1 };
            if (companion < 0) return -1;
            double inner = src.ParamStickDeadZoneInner, outer = src.ParamRangeOuter, anti = src.ParamAntiDeadzone;
            bool shaped = (inner > 0.0 && inner < 1.0) || (outer > 0.0 && outer < 1.0);
            bool radialFloor = anti > 0.0 && anti < 1.0
                && PerSourceSensitivity(src) == 1f && src.ParamAccel <= 0.0;
            return shaped || radialFloor ? companion : -1;
        }

        private static int NumberedAxisOf(string canonical)
        {
            if (canonical == null || !TryParseTypeIndex(canonical, out var t, out int idx, out _)) return -1;
            if (t == SourceType.Axis)
                return idx >= 0 && idx < CustomInputState.MaxAxis ? idx : -1;
            if (t == SourceType.Slider)
                return idx >= 0 && idx < CustomInputState.MaxSliders ? CustomInputState.MaxAxis + idx : -1;
            return -1;
        }

        /// <summary>Rest floor for the INNER ring read, percent of full
        /// deflection. Steam gates ring commands on the stick actually
        /// being deflected (a centered stick sits inside every radius, and
        /// without a floor an inner-ring key would be held forever at
        /// rest). The only wild inner-ring authoring in the corpus
        /// (789818086, the walk-modifier config) pairs its ring with an
        /// authored stick deadzone of 1638/32767, 5 percent. This floor
        /// matches it. A detection-layer constant by design, not a lineage
        /// value.</summary>
        internal const int StickRingInnerFloorPercent = 5;

        // Ring axis pairs resolved ONCE at type init (P2): the alias table
        // is static (Left = Axis 0/1, Right = Axis 3/4), so the per-tick
        // read must not re-resolve the alias strings and re-split them
        // (~6 transient strings per ring read at the poll rate). Parsed
        // from TryGetStickRingAxes so the constants can never drift from
        // the public resolver the tests pin.
        private static readonly (int X, int Y) _leftRingAxisIndices =
            ParseRingAxisIndices(LeftStickRingDescriptor);
        private static readonly (int X, int Y) _rightRingAxisIndices =
            ParseRingAxisIndices(RightStickRingDescriptor);

        private static (int X, int Y) ParseRingAxisIndices(string ringDescriptor)
        {
            if (!TryGetStickRingAxes(ringDescriptor, out string xDesc, out string yDesc))
                return (-1, -1);
            static int AxisIndex(string d)
            {
                // Plain Split on purpose: this runs from the static field
                // initializers above, BEFORE s_splitCache (declared later
                // in the file) is constructed. Routing it through the
                // token cache faulted the type initializer.
                var parts = d.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2
                    && int.TryParse(parts[1], out int idx)
                    && idx >= 0 && idx < CustomInputState.MaxAxis
                    ? idx : -1;
            }
            return (AxisIndex(xDesc), AxisIndex(yDesc));
        }

        /// <summary>Deflection magnitude of the ring's stick pair,
        /// [0..1]. Same normalization as the flick-stick pair read
        /// (SourceKindRuntime.ReadNormAxis: center 32768, span 32767).</summary>
        internal static float ReadStickRingMagnitude(CustomInputState state, string canonical)
        {
            if (!TryReadRingStick(state, canonical, out float x, out float y)) return 0f;
            float mag = (float)Math.Sqrt(x * x + y * y);
            return mag > 1f ? 1f : mag;
        }

        /// <summary>The ring's stick, -1 to +1 with +Y down.</summary>
        private static bool TryReadRingStick(CustomInputState state, string canonical, out float x, out float y)
        {
            x = y = 0f;
            if (state == null || !IsStickRingDescriptor(canonical)) return false;
            bool left = canonical.Trim().StartsWith("Gamepad Left", StringComparison.OrdinalIgnoreCase);
            var (xi, yi) = left ? _leftRingAxisIndices : _rightRingAxisIndices;
            // A device that places the family itself puts the stick on its
            // own axes (a Bliss-Box port read raw, #469).
            var placement = t_placement;
            if (placement != null)
            {
                xi = PlacedAxisIndex(placement, left ? 0 : 3);
                yi = PlacedAxisIndex(placement, left ? 1 : 4);
            }
            if (xi < 0 || yi < 0) return false;
            x = ReadRingNormAxis(state, xi);
            y = ReadRingNormAxis(state, yi);
            return true;
        }

        /// <summary>True while the ring's stick is past
        /// <paramref name="deadZonePercent"/> and points within
        /// <paramref name="halfWidth"/> degrees of <paramref name="center"/>.
        /// Degrees run counterclockwise from right, so 90 is up.</summary>
        internal static bool ReadStickSector(CustomInputState state, string ring, double center, double halfWidth, int deadZonePercent,
            int deadZoneYPercent = 0, int outerXPercent = 0, int outerYPercent = 0)
        {
            if (!TryReadRingStick(state, ring, out float x, out float y)) return false;
            double mag = Math.Sqrt(x * x + y * y);
            if (mag <= Math.Max(EllipseRadius(deadZonePercent, deadZoneYPercent, x, y, mag), 0.01)) return false;
            if (outerXPercent > 0 && mag > EllipseRadius(outerXPercent, outerYPercent, x, y, mag)) return false;
            double angle = Math.Atan2(-y, x) * 180.0 / Math.PI;
            if (angle < 0) angle += 360.0;
            double off = Math.Abs(angle - center);
            if (off > 180.0) off = 360.0 - off;
            return off <= halfWidth;
        }

        /// <summary>True for an input <see cref="TryReadPair"/> reads: a stick
        /// ring, a touchpad finger ring, or a gyro tilt pair
        /// <c>"Gyro Tilt {inner} {range}"</c>.</summary>
        public static bool IsPairDescriptor(string pair)
            => IsStickRingDescriptor(pair)
               || (pair != null && pair.StartsWith("Touchpad ", StringComparison.Ordinal)
                   && TryParseTouchpadRing(pair, out _, out _, out _))
               || TryParseGyroTiltPair(pair, out _, out _);

        private static readonly ConcurrentDictionary<string, (MappingSource X, MappingSource Y)> s_tiltPairs = new();

        /// <summary>Parses <c>"Gyro Tilt {inner} {range}"</c>: the tilt read's
        /// inner dead zone and full-deflection angle, in degrees.</summary>
        public static bool TryParseGyroTiltPair(string pair, out double inner, out double range)
        {
            inner = range = 0;
            if (pair == null || !pair.StartsWith("Gyro Tilt ", StringComparison.Ordinal)) return false;
            string[] p = pair.Split(' ');
            return p.Length == 4
                && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out inner)
                && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out range)
                && inner >= 0 && range > inner && range <= 90;
        }

        /// <summary>The two-axis position a bounded read tests, -1 to +1 on
        /// each axis in a stick's frame (+X right, +Y down): a stick ring's
        /// stick, a touchpad finger's offset from the center of its surface
        /// (a lifted finger reads the center), or the gyro tilt pair, each
        /// axis past the inner angle scaled to the range as the Gyro Tilt
        /// read scales it. False for an input of another family.</summary>
        internal static bool TryReadPair(CustomInputState state, string pair, int slotIndex, string deviceGuid,
            out double x, out double y)
        {
            x = y = 0;
            if (IsStickRingDescriptor(pair))
            {
                if (!TryReadRingStick(state, pair, out float sx, out float sy)) return false;
                x = sx;
                y = sy;
                return true;
            }
            if (pair != null && pair.StartsWith("Touchpad ", StringComparison.Ordinal)
                && TryParseTouchpadRing(pair, out int padIdx, out int fingerIdx, out int half))
            {
                var pads = state?.Touchpads;
                if (pads == null || padIdx < 0 || padIdx >= pads.Length) return true;
                var pad = pads[padIdx];
                if (pad == null || fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return true;
                if (!pad.FingerDown[fingerIdx] || !FingerInTouchpadHalf(pad, fingerIdx, half)) return true;
                x = Math.Clamp((RenormalizeTouchpadHalf(pad.FingerX[fingerIdx], 0, half) - 0.5f) * 2f, -1f, 1f);
                y = Math.Clamp((RenormalizeTouchpadHalf(pad.FingerY[fingerIdx], 1, half) - 0.5f) * 2f, -1f, 1f);
                return true;
            }
            if (TryParseGyroTiltPair(pair, out double inner, out double range))
            {
                var sources = s_tiltPairs.GetOrAdd(pair, _ => (
                    new MappingSource { Descriptor = GyroTiltXDescriptor, ParamTiltRangeDeg = range, ParamTiltInnerDz = inner },
                    new MappingSource { Descriptor = GyroTiltYDescriptor, ParamTiltRangeDeg = range, ParamTiltInnerDz = inner }));
                x = ReadGyroLean(sources.X, GyroTiltXDescriptor, deviceGuid, slotIndex);
                y = ReadGyroLean(sources.Y, GyroTiltYDescriptor, deviceGuid, slotIndex);
                return true;
            }
            return false;
        }

        private static readonly ConcurrentDictionary<string, string> s_pairClicks = new();
        private static readonly MappingSource s_leftStickClick = new() { Descriptor = "Gamepad LeftStick" };
        private static readonly MappingSource s_rightStickClick = new() { Descriptor = "Gamepad RightStick" };

        /// <summary>True while a pair's own click is held: a stick ring's stick
        /// click, or a touchpad finger ring's pad click ("Touchpad N Click",
        /// or "Touchpad N Click {half}" for a ring with a half window). The
        /// gyro has no click and reads false.</summary>
        internal static bool IsPairClicked(CustomInputState state, string pair, int slotIndex, string deviceGuid)
        {
            if (string.Equals(pair, LeftStickRingDescriptor, StringComparison.OrdinalIgnoreCase))
                return EvaluateForButtonTarget(state, s_leftStickClick, 50, slotIndex, deviceGuid);
            if (string.Equals(pair, RightStickRingDescriptor, StringComparison.OrdinalIgnoreCase))
                return EvaluateForButtonTarget(state, s_rightStickClick, 50, slotIndex, deviceGuid);
            if (pair == null || !pair.StartsWith("Touchpad ", StringComparison.Ordinal)
                || !TryParseTouchpadRing(pair, out _, out _, out _))
                return false;
            string click = s_pairClicks.GetOrAdd(pair, p =>
            {
                string[] parts = p.Split(' ');
                return parts.Length == 6 ? $"Touchpad {parts[1]} Click {parts[5]}" : $"Touchpad {parts[1]} Click";
            });
            return ReadTouchpadBool(state, click);
        }

        /// <summary>An ellipse's radius toward a push, as a fraction of full
        /// travel: reWASD's zone test (jlserv.exe, 0x14007b880) takes
        /// rx ry / hypot(rx sin, ry cos), capped at the larger radius. A
        /// height of 0 is a circle of the width.</summary>
        private static double EllipseRadius(int xPercent, int yPercent, float x, float y, double mag)
        {
            double rx = xPercent / 100.0;
            if (yPercent <= 0 || yPercent == xPercent || mag <= 0) return rx;
            double ry = yPercent / 100.0;
            if (x == 0) return ry;
            if (y == 0) return rx;
            double a = rx * Math.Abs(y) / mag, b = ry * Math.Abs(x) / mag;
            return Math.Min(rx * ry / Math.Sqrt(a * a + b * b), Math.Max(rx, ry));
        }

        /// <summary>The numbered axis <paramref name="placement"/> puts at
        /// SDL's axis position <paramref name="position"/>, or -1 where it
        /// puts none or a button. A placement holds "Axis N" and "Button N"
        /// alone (BlissBoxControllers.GamepadMap).</summary>
        private static int PlacedAxisIndex(GamepadPlacement placement, int position)
            => NumberedAxisOf(placement.Axis(position));

        private static float ReadRingNormAxis(CustomInputState state, int idx)
        {
            float v = (state.Axis[idx] - 32768) / 32767f;
            return v < -1f ? -1f : (v > 1f ? 1f : v);
        }

        /// <summary>The ring's bool read: outer = magnitude at or past the
        /// radius, inner (Invert) = deflected past the rest floor but
        /// inside the radius. The radius rides the per-source DeadZone
        /// percent (falling back to the caller's global threshold, the
        /// standard per-source-DeadZone contract).</summary>
        private static bool ReadStickRingBool(CustomInputState state, MappingSource src,
            string canonical, int globalThresholdPercent)
        {
            float mag = ReadStickRingMagnitude(state, canonical);
            int radiusPct = EffectiveThresholdPercent(src, globalThresholdPercent);
            float r01 = Math.Max(radiusPct, 1) / 100f;
            if (src.Invert)
                return mag > StickRingInnerFloorPercent / 100f && mag <= r01;
            return mag >= r01;
        }

        // ─── "Gyro Lean X/Y" gravity-tilt pair (translator v26) ────────────
        //
        // Sustained controller TILT from the accelerometer's gravity
        // direction, NOT the rotation rate: the channel Steam's gyro-hosted
        // dpad and gyro_to_joystick_deflection read. The value is the tilt
        // angle away from the captured resting grip, normalized so 90
        // degrees = full scale, in the physical-stick sign frame:
        //
        //   Lean X positive = right edge tilted down (stick pushed right)
        //   Lean Y positive = nose up, top edge toward the player
        //                     (stick pulled back = SDL +Y down)
        //
        // Frame grounding (SDL_sensor.h accel notes + Dolphin
        // SDLGamepad.h SDL_AXES_ACCELEROMETER as the proven consumer):
        // the accelerometer reports the reaction force, +X right / +Y top
        // / +Z toward the player, reading +1g on the axis pointing UP.
        // Tilting LEFT leans world-up toward +X (Dolphin "Right" = axis 0
        // scale +1), so gravity-DOWN (the negated read) gains +X when
        // tilting RIGHT; pitching the top edge AWAY turns the face up and
        // leans world-up toward +Z, so gravity-down gains +Z when the
        // nose comes UP. Hence LeanX = asin(gdown.x), LeanY =
        // asin(gdown.z) after neutral realignment.
        //
        // The gravity vector comes from GravityProvider (the App's
        // low-pass EMA over state.Accel, the same source Player/World
        // space projection and TickMotionLean consume), and the resting
        // grip is captured once per device exactly like TickMotionLean's
        // neutral (gate above 4 m/s² so the no-data sentinel never
        // latches), then realigned with the shared RealignToDown.

        // ─── "Gyro L Pitch/Yaw/Roll" aux rate family (issue #252) ──────────
        //
        // The LEFT Joy-Con's gyro on a combined pair, SDL_SENSOR_GYRO_L.
        // SDL feeds the RIGHT half into the primary SDL_SENSOR_GYRO, so on a
        // pair these three are the second physical sensor, not a duplicate
        // view of the first (SDL_hidapi_switch.c SetEnhancedModeAvailable).
        // Only the Switch drivers register it; a Wii Nunchuk has an aux
        // ACCEL but no gyro, so this family never fires for one.
        //
        // Naming: the "L" sits between the family word and the axis so the
        // axis token cannot be mistaken for the primary's. Both spellings
        // fail closed in ParseGyroAxisIndex, but this one also sorts the
        // family together in the picker. Classified BEFORE the generic
        // "Gyro " arm, the Gyro Lean precedent: shared prefix, different
        // sensor.
        public const string GyroAuxPitchDescriptor = "Gyro L Pitch";
        public const string GyroAuxYawDescriptor   = "Gyro L Yaw";
        public const string GyroAuxRollDescriptor  = "Gyro L Roll";
        // The yaw+roll blend, #268 (@eVenent, discussion #258): the aux twin
        // of "Gyro Horizontal". ReadTunedGyroRate's aux and isHorizontal
        // flags are independent and the blend consumes aux-selected
        // components, so the whole chain works once the two predicates
        // accept the spelling.
        public const string GyroAuxHorizontalDescriptor = "Gyro L Horizontal";

        /// <summary>True for any "Gyro L ..." aux rate descriptor. Checked
        /// BEFORE the generic "Gyro " family everywhere, since the aux
        /// family shares the prefix but reads a different sensor.</summary>
        public static bool IsGyroAuxDescriptor(string descriptor)
        {
            // Case-INSENSITIVE deliberately, and pinned that way by
            // Descriptor_Predicates_AreExactAndDisjointFromThePrimary.
            // KNOWN ASYMMETRY (audit 2026-07-25, G8, examined and left
            // alone): ClassifySource, ParseGyroAxisIndex and all three value
            // readers gate on a case-SENSITIVE StartsWith("Gyro "), so a
            // non-canonical "GYRO L Pitch" would classify as a gyro source
            // here and then read as zero downstream. It is unreachable today
            // (no producer emits non-canonical case, and nothing outside this
            // class consumes SourceType.Gyro), and closing it the other way
            // means loosening the SHARED readers, which the primary gyro
            // family also runs through. Not worth that blast radius for a
            // path nothing can reach. Left documented rather than silently
            // half-fixed.
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, GyroAuxPitchDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroAuxYawDescriptor,   StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroAuxRollDescriptor,  StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroAuxHorizontalDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        // Explicit RIGHT-half rate family (#271 item 6). On a combined
        // Joy-Con pair SDL's PRIMARY gyro IS the right half, so these
        // read the primary sensor raw with the primary bias and gravity.
        // They exist because the bare "Gyro ..." names on a pair now read
        // the FUSED stream (both halves averaged), and the raw right half
        // must stay reachable, mirroring how "Gyro L ..." keeps the raw
        // left reachable.
        public const string GyroRPitchDescriptor = "Gyro R Pitch";
        public const string GyroRYawDescriptor   = "Gyro R Yaw";
        public const string GyroRRollDescriptor  = "Gyro R Roll";
        public const string GyroRHorizontalDescriptor = "Gyro R Horizontal";

        /// <summary>True for any "Gyro R ..." rate descriptor. Checked
        /// BEFORE the generic "Gyro " family everywhere, the same
        /// precedence contract as <see cref="IsGyroAuxDescriptor"/>.</summary>
        public static bool IsGyroRDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, GyroRPitchDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroRYawDescriptor,   StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroRRollDescriptor,  StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroRHorizontalDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Which physical sensor (or blend) a gyro rate
        /// descriptor reads (#271 item 6). Fused is the bare family:
        /// both halves averaged on a pair, the primary alone elsewhere.</summary>
        internal enum GyroSide { Fused = 0, Left = 1, Right = 2 }

        public const string GyroLeanXDescriptor = "Gyro Lean X";
        public const string GyroLeanYDescriptor = "Gyro Lean Y";

        /// <summary>True for either gravity-lean descriptor. Checked BEFORE
        /// the generic "Gyro " rate family everywhere, since the lean pair
        /// shares the prefix but reads the accelerometer, not the rate.</summary>
        public static bool IsGyroLeanDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, GyroLeanXDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroLeanYDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        // ─── "Gyro Tilt X/Y" degree-ranged tilt pair (#292) ────────────────
        //
        // The same gravity read as the lean pair, with a configurable
        // envelope: full deflection at ParamTiltRangeDeg degrees of tilt
        // (default 25, the modal deflection_to_joystick_max across 2,344
        // Steam Workshop configs, bracketed by HandheldCompanion's 30)
        // instead of lean's fixed 90, and a subtract-style inner deadzone
        // (DS4Windows Mapping.cs) so there is no step at the threshold.
        // Steam's gyro_to_joystick_deflection with use_gravity, in
        // PadForge terms. Shares the lean pair's neutral dict, so Gyro
        // Recenter and profile-switch hygiene cover it with no new reset
        // site, and it cannot drift: gravity is self-correcting. Yaw is
        // invisible to gravity, which is why this ships as pitch/roll tilt
        // and an integrated-attitude yaw mode stays a separate ticket.
        public const string GyroTiltXDescriptor = "Gyro Tilt X";
        public const string GyroTiltYDescriptor = "Gyro Tilt Y";

        /// <summary>Engine default for <c>ParamTiltRangeDeg</c> when the
        /// stored value is unset/out of range (see the #292 note above).</summary>
        public const double GyroTiltDefaultRangeDeg = 25.0;

        /// <summary>True for either degree-ranged tilt descriptor
        /// (#292). Same precedence contract as the lean pair.</summary>
        public static bool IsGyroTiltDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return string.Equals(s, GyroTiltXDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, GyroTiltYDescriptor, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True for any gravity-tilt POSITION descriptor: the
        /// lean pair or the tilt pair (#292). This is the predicate every
        /// shared "sort before the 'Gyro ' rate arm" site uses; the two
        /// narrow predicates stay for callers that need the family split
        /// (sensitivity gating, the Workshop translator).</summary>
        public static bool IsGravityTiltFamilyDescriptor(string descriptor)
            => IsGyroLeanDescriptor(descriptor) || IsGyroTiltDescriptor(descriptor);

        /// <summary>Per-device captured resting grip for the lean pair
        /// (unit gravity-down vector) tagged with the hold it was captured
        /// under. Shared by both axes so X and Y realign against the same
        /// neutral. Cleared by <see cref="ResetGyroLeanNeutral"/> on
        /// profile switch alongside SourceKindRuntime's motion neutral, and
        /// dropped on read when the hold changes (#392).</summary>
        private static readonly ConcurrentDictionary<string, (double x, double y, double z, string grip)> _gyroLeanNeutral = new();

        private sealed class GyroTiltNeutral
        {
            public readonly object Sync = new();
            public long Generation;
            public string Grip;
            public (double x, double y, double z) Direction;
            public bool Captured;
        }

        private static readonly ConcurrentDictionary<string, GyroTiltNeutral> _gyroTiltNeutral = new();

        private static bool TryCaptureGyroTiltNeutral(string key, string grip, long generation,
            (double x, double y, double z) current, out (double x, double y, double z) neutral)
        {
            var latch = _gyroTiltNeutral.GetOrAdd(key, static _ => new GyroTiltNeutral());
            lock (latch.Sync)
            {
                // A read that crossed an explicit reset cannot overwrite the
                // newer generation's captured pose. Sample gaps keep their generation.
                if (latch.Captured && generation < latch.Generation)
                {
                    neutral = default;
                    return false;
                }
                if (!latch.Captured || generation != latch.Generation
                    || !string.Equals(grip, latch.Grip, StringComparison.Ordinal))
                {
                    latch.Generation = generation;
                    latch.Grip = grip;
                    latch.Direction = current;
                    latch.Captured = true;
                }
                neutral = latch.Direction;
                return true;
            }
        }

        /// <summary>The hold a lean neutral is latched under (#392): the
        /// body read's grip, or the empty string for the aux sensor, which
        /// never rotates. Every neutral latch stores this beside the vector
        /// and every read compares it: a neutral captured under one hold is
        /// a vector in that hold's frame, so after the grip changes it must
        /// be dropped and re-latched from the next real sample. Doing it on
        /// the read covers every way the grip can change (the Gyro group, a
        /// profile switch, external profile control) and closes the window
        /// where the UI-thread recenter ran before the polling thread saw
        /// the new grip and re-latched in the old frame.</summary>
        internal static string LatchGrip(string deviceGuid, int slotIndex, bool aux)
            => aux ? "" : (GetGrip(deviceGuid, slotIndex) ?? "");

        /// <summary>Reads a captured neutral for <paramref name="gid"/> if
        /// one exists in the current hold's frame. A neutral tagged with a
        /// different hold is removed and reported absent so the caller
        /// re-latches.</summary>
        private static bool TryGetLeanNeutral(
            ConcurrentDictionary<string, (double x, double y, double z, string grip)> latches,
            string gid, string grip, out (double x, double y, double z) neutral)
        {
            if (latches.TryGetValue(gid, out var got))
            {
                if (string.Equals(got.grip, grip, StringComparison.Ordinal))
                {
                    neutral = (got.x, got.y, got.z);
                    return true;
                }
                latches.TryRemove(gid, out _);
            }
            neutral = default;
            return false;
        }

        /// <summary>Drops every captured lean neutral so the next real
        /// gravity sample re-latches the resting grip (profile switch /
        /// device re-open hygiene, the TickMotionLean Clear() twin).</summary>
        public static void ResetGyroLeanNeutral()
        {
            _gyroLeanNeutral.Clear();
            _gyroTiltNeutral.Clear();
            _motionLeanNeutralStatic.Clear();
        }

        /// <summary>Drops ONE device's captured lean/tilt neutral (#292):
        /// the Gyro Recenter macro's path, which re-zeroes the resting grip
        /// for the named devices.
        ///
        /// <para>Every slot's latch for that device goes, because the caller
        /// names a device and not a (device, slot). The summary used to
        /// promise the opposite, that another slot's captured grips were
        /// left alone. That stopped being true when the keys took the slot,
        /// and no caller can ask for the narrower behavior: the only
        /// production caller takes a list of guids with no slot in its
        /// signature.</para>
        ///
        /// <para>Keys are canonicalized (see <see cref="LeanNeutralKey"/>),
        /// so the caller's guid format cannot miss a latch made from a
        /// differently-cased profile string.</para></summary>
        public static void ResetGyroLeanNeutral(string deviceGuid)
        {
            // Keys carry the slot now, so retire every slot's latch for this
            // device. The caller names a device, not a (device, slot).
            string prefix = LeanNeutralDevicePrefix(deviceGuid);
            foreach (var key in _gyroLeanNeutral.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    _gyroLeanNeutral.TryRemove(key, out _);
            foreach (var key in _gyroTiltNeutral.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    _gyroTiltNeutral.TryRemove(key, out _);
            // The static lean-on-button latch (#364) re-zeroes with it, or a
            // per-slot Gyro Recenter leaves the button read on the old grip.
            foreach (var key in _motionLeanNeutralStatic.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    _motionLeanNeutralStatic.TryRemove(key, out _);
        }

        /// <summary>Neutral grips for the STATIC "Motion Lean" button read,
        /// keyed like SourceKindRuntime's motion neutral (gid, gid|L). A
        /// separate latch from the runtime's because this read has no
        /// runtime, but captured from the same provider under the same
        /// above-sentinel gate, so the two agree to within one tick.
        /// Cleared with the gyro-lean neutrals on profile switch, and
        /// tagged with the hold like them (#392).</summary>
        private static readonly ConcurrentDictionary<string, (double x, double y, double z, string grip)> _motionLeanNeutralStatic = new();

        /// <summary>The "Motion Lean" / "Motion Lean L" value as a signed
        /// -1..+1, the same math as SourceKindRuntime.TickMotionLean
        /// (JSM-derived: negate to gravity-down, realign to the captured
        /// resting grip, orientation-selected side component, inner/outer
        /// deadzone remap) without the steering-lock bookkeeping. Serves
        /// the BUTTON read: before this, a lean source on a button target
        /// fell through the descriptor parser and evaluated to false,
        /// always, which is #364's reported dead mapping (Nunchuk Lean on
        /// ZR).</summary>
        internal static float ReadMotionLeanValue(MappingSource src, string deviceGuid, bool aux, int slotIndex = -1)
        {
            var grav = ReadGravity(deviceGuid, slotIndex, aux);
            double gx = -grav.gx, gy = -grav.gy, gz = -grav.gz;
            double gLen = Math.Sqrt(gx * gx + gy * gy + gz * gz);
            if (gLen <= 0) return 0f;

            // The latch carries the hold it was captured under (#392): a
            // grip change drops it and the next real sample re-latches in
            // the new frame.
            string gid = LeanNeutralKey(deviceGuid, slotIndex, aux);
            string grip = LatchGrip(deviceGuid, slotIndex, aux);
            bool haveNeutral = TryGetLeanNeutral(_motionLeanNeutralStatic, gid, grip, out var n);
            if (!haveNeutral && gLen > 4.0)
            {
                n = (gx / gLen, gy / gLen, gz / gLen);
                _motionLeanNeutralStatic[gid] = (n.x, n.y, n.z, grip);
                haveNeutral = true;
            }
            if (haveNeutral)
            {
                (gx, gy, gz) = SourceKindRuntime.RealignToDown(gx, gy, gz, n.x, n.y, n.z);
                gLen = Math.Sqrt(gx * gx + gy * gy + gz * gz);
                if (gLen <= 0) return 0f;
            }
            else
            {
                // No real gravity yet (sentinel): no lean, matching the
                // runtime's gate so a unit-length fallback cannot read as
                // a full-scale tilt at rest.
                return 0f;
            }

            double side = (src?.ParamControllerOrientation ?? "Forward") switch
            {
                "Left"     => gz,
                "Right"    => -gz,
                "Backward" => -gx,
                _          => gx,
            };
            double leanDeg = Math.Asin(Math.Clamp(side / gLen, -1.0, 1.0)) * 180.0 / Math.PI;
            double sign = leanDeg < 0 ? -1 : 1;
            double absLean = Math.Abs(leanDeg);
            if (gy > 0) absLean = 180.0 - absLean;

            double innerDz = src?.ParamMotionInnerDz ?? 0;
            double outerDz = src?.ParamMotionOuterDz ?? 0;
            double denom = 180.0 - outerDz - innerDz;
            double remapped = denom > 0
                ? Math.Clamp((absLean - innerDz) / denom, 0.0, 1.0)
                : (absLean >= innerDz ? 1 : 0);
            return (float)(sign * remapped);
        }

        /// <summary>The latch key. It carries the SLOT as well as the device
        /// because the grip it is tagged with is per-(device, slot): a device
        /// on two slots can be held two ways. Keyed by device alone, the two
        /// slots shared one entry, each read found the other slot's grip tag,
        /// dropped the latch and re-latched from the current sample, and
        /// RealignToDown then mapped that sample exactly onto down. Gyro Lean,
        /// Gyro Tilt and the static Motion Lean read a constant zero on both
        /// slots for as long as the assignment stood.
        ///
        /// <para>The device half is the canonical key for a device guid
        /// string: parseable guids collapse to lowercase "d" format, anything
        /// else passes through. The latch, the lookup, and the per-device
        /// reset all agree through this.</para></summary>
        private static string LeanNeutralKey(string deviceGuid, int slotIndex, bool aux = false)
        {
            // One composed key per device text, slot and sensor. Composed on
            // every read, it cost the Guid's text and a joined string each
            // time: a lean read on a button or trigger row allocated about
            // 200 bytes a poll.
            var composed = (deviceGuid ?? "", slotIndex, aux);
            if (s_leanNeutralKeys.TryGetValue(composed, out string key)) return key;
            key = (Guid.TryParse(deviceGuid, out var g) ? g.ToString() : (deviceGuid ?? ""))
                  + "#" + slotIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)
                  + (aux ? "|L" : "");
            return s_leanNeutralKeys.GetOrAdd(composed, key);
        }

        private static readonly ConcurrentDictionary<(string Device, int Slot, bool Aux), string> s_leanNeutralKeys = new();

        /// <summary>The device half of a latch key, without the slot. Used to
        /// retire every slot's latch for one device.</summary>
        private static string LeanNeutralDevicePrefix(string deviceGuid)
            => (Guid.TryParse(deviceGuid, out var g) ? g.ToString() : (deviceGuid ?? "")) + "#";

        /// <summary>The gravity-tilt family read: bipolar [-1..+1]. The
        /// lean pair saturates at 90 degrees of tilt from the resting grip
        /// and scales by the per-source generic Sensitivity, like the other
        /// derived families. The tilt pair (#292) instead runs the
        /// configurable envelope: full scale at ParamTiltRangeDeg with a
        /// subtract-style ParamTiltInnerDz, no sensitivity multiplier (the
        /// range IS the gain, in degrees a user can reason about). Returns
        /// 0 until real gravity arrives (provider sentinel magnitude is
        /// ~1, real gravity ~9.8 m/s²).</summary>
        internal static float ReadGyroLean(MappingSource src, string canonical, string deviceGuid, int slotIndex = -1)
        {
            string c = canonical.Trim();
            bool isTilt = IsGyroTiltDescriptor(c);
            bool isX = string.Equals(c, GyroLeanXDescriptor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c, GyroTiltXDescriptor, StringComparison.OrdinalIgnoreCase);
            var tiltGravity = isTilt ? GyroTiltGravityProvider?.Invoke(deviceGuid ?? "", slotIndex) : null;
            (float gx, float gy, float gz) grav = tiltGravity.HasValue
                ? RotateForGrip(GetGrip(deviceGuid, slotIndex), tiltGravity.Value.X, tiltGravity.Value.Y, tiltGravity.Value.Z)
                : ReadGravity(deviceGuid, slotIndex, aux: false);
            // Reaction force → gravity-down, the TickMotionLean convention.
            double gx = -grav.gx, gy = -grav.gy, gz = -grav.gz;
            double gLen = Math.Sqrt(gx * gx + gy * gy + gz * gz);
            // No real accel yet (sentinel or dead sensor): no lean. Real
            // gravity is ~9.8 m/s²; the unit-length fallback must not
            // produce a full-scale Y at rest.
            if (!double.IsFinite(gLen) || gLen < 4.0) return 0f;

            // The latch carries the hold it was captured under (#392): a
            // grip change drops it and this sample re-latches in the new
            // frame. Body sensor only, so the aux flag is false.
            string gid = LeanNeutralKey(deviceGuid, slotIndex);
            string grip = LatchGrip(deviceGuid, slotIndex, aux: false);
            (double x, double y, double z) n;
            if (tiltGravity.HasValue)
            {
                if (!TryCaptureGyroTiltNeutral(gid, grip, tiltGravity.Value.Generation,
                    (gx / gLen, gy / gLen, gz / gLen), out n)) return 0f;
            }
            else if (!TryGetLeanNeutral(_gyroLeanNeutral, gid, grip, out n))
            {
                n = (gx / gLen, gy / gLen, gz / gLen);
                _gyroLeanNeutral[gid] = (n.x, n.y, n.z, grip);
            }
            (gx, gy, gz) = SourceKindRuntime.RealignToDown(gx, gy, gz, n.x, n.y, n.z);
            gLen = Math.Sqrt(gx * gx + gy * gy + gz * gz);
            if (gLen <= 0) return 0f;

            double comp = isX ? gx : gz;
            double leanDeg = Math.Asin(Math.Clamp(comp / gLen, -1.0, 1.0)) * 180.0 / Math.PI;

            if (isTilt)
            {
                double range = src.ParamTiltRangeDeg;
                if (range < 1.0 || range > 180.0) range = GyroTiltDefaultRangeDeg;
                // The lean angle comes from an arc sine of one gravity
                // component, which tops out at 90 degrees. A range past
                // that can never reach full deflection, and worse, the
                // angle folds back: at 160 degrees of physical tilt the
                // derived angle is 20, so leaning further reads as leaning
                // less. The editor slider already stops at 90. This holds a
                // hand-edited or imported profile to what the math can
                // express instead of giving it a curve that unwinds.
                if (range > 90.0) range = 90.0;
                double dz = Math.Clamp(src.ParamTiltInnerDz, 0.0, range - 0.5);
                double mag = (Math.Abs(leanDeg) - dz) / (range - dz);
                mag = Math.Clamp(mag, 0.0, 1.0);
                return (float)(leanDeg < 0 ? -mag : mag);
            }

            float v = (float)(leanDeg / 90.0);
            float sens = PerSourceSensitivity(src);
            if (sens != 1f) v *= sens;
            return v < -1f ? -1f : (v > 1f ? 1f : v);
        }

        // ─── "Gamepad ...Touch" capsense family (translator v26) ───────────
        //
        // Capacitive touch bools from the SDL fork's SDL_GetGamepadCapSense
        // (SDL_gamepad.h since 3.6.0): stick-top touch on the two sticks,
        // grip touch on the two handles. Channel indices follow the
        // SDL_GamepadCapSenseType enum (LEFT_STICK / RIGHT_STICK /
        // LEFT_GRIP / RIGHT_GRIP = 0..3), which the wrapper mirrors into
        // CustomInputState.CapSense. Steam's own configurator names the
        // same four channels as k_eGamepadButtonBitMask bits 44-47
        // (CapSenseLeftAux / RightAux / LeftStick / RightStick).

        public const string CapSenseLeftStickDescriptor = "Gamepad LeftStickTouch";
        public const string CapSenseRightStickDescriptor = "Gamepad RightStickTouch";
        public const string CapSenseLeftGripDescriptor = "Gamepad LeftGripTouch";
        public const string CapSenseRightGripDescriptor = "Gamepad RightGripTouch";

        /// <summary>Ordered for the picker: descriptor and its
        /// SDL_GAMEPAD_CAPSENSE_* channel index.</summary>
        public static readonly (string Descriptor, int Channel)[] CapSenseTable =
        {
            (CapSenseLeftStickDescriptor,  0),
            (CapSenseRightStickDescriptor, 1),
            (CapSenseLeftGripDescriptor,   2),
            (CapSenseRightGripDescriptor,  3),
        };

        /// <summary>True for any capsense descriptor.</summary>
        public static bool IsCapSenseDescriptor(string descriptor)
            => TryGetCapSenseChannel(descriptor, out _);

        /// <summary>Resolves a capsense descriptor to its
        /// SDL_GAMEPAD_CAPSENSE_* channel index. False for anything else.</summary>
        public static bool TryGetCapSenseChannel(string descriptor, out int channel)
        {
            channel = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            foreach (var (d, ch) in CapSenseTable)
            {
                if (string.Equals(s, d, StringComparison.OrdinalIgnoreCase))
                {
                    channel = ch;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The capsense bool read: touched or not, straight from
        /// the wrapper's per-frame fill. Null array (device without the
        /// fork channel) reads false.</summary>
        private static bool ReadCapSenseBool(CustomInputState state, string canonical)
        {
            if (state?.CapSense == null) return false;
            if (!TryGetCapSenseChannel(canonical, out int ch)) return false;
            return ch >= 0 && ch < state.CapSense.Length && state.CapSense[ch];
        }

        // ─── NFC tag family (issue #241) ───────────────────────────────
        //
        // Tag-present bools from the SDL fork's SDL_GetGamepadNfcTagUid,
        // filled per device into CustomInputState.NfcTag by SdlDeviceWrapper.
        // "Any NFC Tag" reads button 0; "NFC Tag N" reads button N, the
        // stable NfcTagRegistry button the tag's UID occupies. The registry
        // is the shared source of truth across the PC/SC reader path (#150)
        // and this controller path (#241), so a tag registered once binds
        // on either. Numbered descriptor (not by name) keeps the binding
        // stable when a tag is renamed; the display layer resolves N -> name.

        public const string AnyNfcTagDescriptor = "Any NFC Tag";
        private const string NfcTagDescriptorPrefix = "NFC Tag ";

        /// <summary>True for "Any NFC Tag" or a well-formed "NFC Tag N".</summary>
        public static bool IsNfcTagDescriptor(string descriptor)
            => TryGetNfcTagButton(descriptor, out _);

        /// <summary>Resolves an NFC descriptor to its NfcTag button index:
        /// 0 for "Any NFC Tag", N for "NFC Tag N" (N in 1..255). False for
        /// anything else.</summary>
        public static bool TryGetNfcTagButton(string descriptor, out int button)
        {
            button = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            if (string.Equals(s, AnyNfcTagDescriptor, StringComparison.OrdinalIgnoreCase))
            {
                button = 0;
                return true;
            }
            if (s.StartsWith(NfcTagDescriptorPrefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s.AsSpan(NfcTagDescriptorPrefix.Length), out int n)
                && n >= 1 && n <= 255)
            {
                button = n;
                return true;
            }
            return false;
        }

        /// <summary>The per-tag descriptor for a stable registry button.</summary>
        public static string NfcTagDescriptorForButton(int button)
            => button <= 0 ? AnyNfcTagDescriptor : NfcTagDescriptorPrefix + button;

        /// <summary>The NFC tag-present bool read, straight from the
        /// wrapper's per-frame fill. Null array (device without an NFC
        /// reader, or NFC not armed) reads false.</summary>
        // ── MCU demand latches (#248 audit round 2) ──
        // The Switch NFC reader, the right Joy-Con NIR camera and the
        // Ring-Con are demand-armed (the MCU costs real CPU and the three
        // features share it), and enumerating every configuration surface
        // that can name their descriptors proved unwinnable: the audit
        // found missed surfaces twice (params/gates/menus, then four engage
        // families on providers). These latches instrument the READ choke
        // points instead: every consumer, present and future, funnels
        // through ReadNfcTagBool, the "IR Brightness" branches or
        // ReadRingCon, and configured inputs are read every tick, so "a
        // read was requested recently" IS "the configuration uses this
        // family, enabled and active".
        // Disabled macros/menus never evaluate, so they never latch.
        // InputService's arming cadence reads these to drive the SDL hints.
        private static long s_lastNfcReadRequestTick;
        private static long s_lastJoyConIrReadRequestTick;
        private static long s_lastRingConReadRequestTick;

        /// <summary>TickCount64 of the most recent NFC-descriptor read
        /// request from ANY evaluator, 0 = never. The read fires whether
        /// or not the MCU is armed, which is exactly what makes it a
        /// demand signal.</summary>
        public static long LastNfcReadRequestTick
            => System.Threading.Volatile.Read(ref s_lastNfcReadRequestTick);

        /// <summary>TickCount64 of the most recent "IR Brightness" read
        /// request, 0 = never.</summary>
        public static long LastJoyConIrReadRequestTick
            => System.Threading.Volatile.Read(ref s_lastJoyConIrReadRequestTick);

        /// <summary>TickCount64 of the most recent "Ring-Con Squeeze" or
        /// "Ring-Con Pull" read request, 0 = never.</summary>
        public static long LastRingConReadRequestTick
            => System.Threading.Volatile.Read(ref s_lastRingConReadRequestTick);

        /// <summary>Engine Stop clears every latch so a restarted engine
        /// re-derives demand from fresh reads.</summary>
        public static void ResetMcuDemandLatches()
        {
            System.Threading.Volatile.Write(ref s_lastNfcReadRequestTick, 0);
            System.Threading.Volatile.Write(ref s_lastJoyConIrReadRequestTick, 0);
            System.Threading.Volatile.Write(ref s_lastRingConReadRequestTick, 0);
        }

        private static void NoteNfcReadRequest()
            => System.Threading.Volatile.Write(ref s_lastNfcReadRequestTick,
                Environment.TickCount64);

        private static void NoteJoyConIrReadRequest()
            => System.Threading.Volatile.Write(ref s_lastJoyConIrReadRequestTick,
                Environment.TickCount64);

        private static void NoteRingConReadRequest()
            => System.Threading.Volatile.Write(ref s_lastRingConReadRequestTick,
                Environment.TickCount64);

        // ─── Ring-Con family (hifihedgehog/SDL#33 Part 13) ─────────────
        //
        // The Ring-Con reports one strain through the right Joy-Con on its
        // rail. The wrapper turns it into CustomInputState.RingConStrain,
        // positive for a squeeze and negative for a pull, and these two
        // descriptors split it into one unipolar source per direction, so a
        // squeeze and a pull map to separate buttons or triggers with no
        // direction settings. Reading either one latches the demand that
        // powers the Joy-Con's MCU for the ring (InputService).

        public const string RingConSqueezeDescriptor = "Ring-Con Squeeze";
        public const string RingConPullDescriptor = "Ring-Con Pull";

        /// <summary>True for "Ring-Con Squeeze" or "Ring-Con Pull".</summary>
        public static bool IsRingConDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            return s.Equals(RingConSqueezeDescriptor, StringComparison.Ordinal)
                || s.Equals(RingConPullDescriptor, StringComparison.Ordinal);
        }

        /// <summary>The flex in the descriptor's direction, 0..1: the squeeze
        /// half of RingConStrain for "Ring-Con Squeeze", the pull half for
        /// "Ring-Con Pull". Clamped here as well, because a relayed frame
        /// carries whatever value the peer sent.</summary>
        private static float ReadRingCon(CustomInputState state, string canonical)
        {
            NoteRingConReadRequest();
            float v = state?.RingConStrain ?? 0f;
            if (canonical.Trim().Equals(RingConPullDescriptor, StringComparison.Ordinal))
                v = -v;
            return v <= 0f ? 0f : v >= 1f ? 1f : v;
        }

        /// <summary>Descriptor-only read for the plain hardware-bool
        /// families (capsense touch, NFC tag, voice phrase, MIDI, touchpad
        /// contact): the param/gate reader's fallback (#248 audit). These carry no
        /// threshold or direction, so a bare descriptor fully determines
        /// the read. The analog-derived on/off families (IR Brightness, the
        /// Ring-Con, analog keys, the stick and touchpad rings) read at a
        /// fixed half, since a key has no threshold of its own. Families that
        /// need a MappingSource (axes, mouse motion) stay out and read false
        /// here.</summary>
        public static bool ReadHardwareBoolDescriptor(CustomInputState state, string canonical)
        {
            if (state == null || string.IsNullOrEmpty(canonical)) return false;
            if (IsCapSenseDescriptor(canonical)) return ReadCapSenseBool(state, canonical);
            if (IsNfcTagDescriptor(canonical)) return ReadNfcTagBool(state, canonical);
            if (IsVoicePhraseDescriptor(canonical)) return ReadVoicePhraseBool(state, canonical);
            // A stick ring or a touchpad finger ring at the Button row's
            // default radius, half of full deflection: the outer ring, held
            // at or past it. A key carries no Invert, so the inner ring
            // stays a Button row's.
            if (IsStickRingDescriptor(canonical))
                return ReadStickRingMagnitude(state, canonical) >= KeyRingRadius;
            if (TryParseTouchpadRing(canonical, out int ringPad, out int ringFinger, out int ringHalf))
                return ReadTouchpadRingMagnitude(state, ringPad, ringFinger, ringHalf) >= KeyRingRadius;
            // IR cover-as-button at the fixed 50 percent midpoint: the
            // param/gate surfaces carry no per-source threshold, and the
            // main rows keep their tunable read (#248 audit round 3).
            if (canonical.Equals("IR Brightness", StringComparison.Ordinal))
            {
                NoteJoyConIrReadRequest();
                return state.JoyConIrIntensity > 0.5f;
            }
            // The Ring-Con at the same fixed midpoint: half of full scale is
            // the 0x0400 press radius the WebHID Ring-Con demo fires at.
            if (IsRingConDescriptor(canonical))
                return ReadRingCon(state, canonical) > 0.5f;
            // An analog key (#468) at the same fixed half press.
            if (canonical.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal))
                return AnalogKeyPressed(ReadAnalogKey(state, canonical), 50);
            // MIDI: a note held, an encoder detent's pulse (MidiInputDevice
            // holds each one for 24 ms), or a CC at 64 or more. Pedals and
            // control-surface buttons send a CC, and 64 is where MIDI's own
            // on/off controllers turn on (the MIDI Association's control
            // change table: Damper Pedal, CC 64, reads "<=63 off, >=64 on").
            // The Button row's default threshold lands on the same value.
            // Pitch bend is a wheel with no off position and reads false.
            if (canonical.StartsWith("Midi ", StringComparison.Ordinal))
                return ReadMidiBool(state, canonical);
            return ReadTouchpadBool(state, canonical);
        }

        /// <summary>The CC value at which a MIDI CC reads as held. MIDI's
        /// on/off controllers are off at 63 and below and on from 64, and
        /// the Button row's default threshold (more than half of 127)
        /// lands on the same value.</summary>
        internal const int MidiCcOnValue = 64;

        /// <summary>The radius at which a stick ring or a touchpad finger
        /// ring reads as held when it is a key: the Button row's default,
        /// DeadZone 50 (<see cref="ReadStickRingBool"/>,
        /// <see cref="ReadTouchpadRingBool"/>).</summary>
        internal const float KeyRingRadius = 0.5f;

        /// <summary>A MIDI descriptor read as on or off: a note held, an
        /// encoder detent's pulse, or a CC at <see cref="MidiCcOnValue"/>
        /// or more. Pitch bend and anything unparsed read false.</summary>
        private static bool ReadMidiBool(CustomInputState state, string canonical)
        {
            if (state.Midi == null || !TryParseMidi(canonical, out char kind, out int index)) return false;
            return kind switch
            {
                'N' => state.Midi.Notes[index],
                'C' => state.Midi.Cc[index] >= MidiCcOnValue,
                'U' => state.Midi.CcUp[index],
                'D' => state.Midi.CcDown[index],
                _ => false,
            };
        }

        /// <summary>True for the descriptors
        /// <see cref="ReadHardwareBoolDescriptor"/> can read as held: its
        /// families, one for one. It reads no state, so it wakes no Joy-Con
        /// MCU and marks no analog key as mapped. A family added to the read
        /// is added here (UpDownKeyPickerTests runs the two against each
        /// other).</summary>
        public static bool IsHardwareBoolDescriptor(string canonical)
        {
            if (string.IsNullOrEmpty(canonical)) return false;
            return IsCapSenseDescriptor(canonical)
                || IsNfcTagDescriptor(canonical)
                || IsVoicePhraseDescriptor(canonical)
                || IsStickRingDescriptor(canonical)
                || TryParseTouchpadRing(canonical, out _, out _, out _)
                || canonical.Equals("IR Brightness", StringComparison.Ordinal)
                || IsRingConDescriptor(canonical)
                || IsAnalogKeyDescriptor(canonical)
                || IsMidiKeyDescriptor(canonical)
                || IsTouchpadBoolDescriptor(canonical);
        }

        /// <summary>True for the MIDI descriptors that read as on or off: a
        /// note, a CC, or an encoder detent. Pitch bend is a wheel with no
        /// off position and stays out.</summary>
        public static bool IsMidiKeyDescriptor(string canonical)
            => TryParseMidi(canonical, out char kind, out _) && kind != 'P';

        /// <summary>True for "IR Offscreen" (#203): a Wii Remote or a GunCon 2
        /// aimed off the screen. Its read keeps a debounce per device, so a
        /// descriptor alone cannot read it, and the Up and Down keys of an
        /// Incremental or Ramped source and an Invert on Hold modifier read
        /// it through <see cref="ReadSlotEventBool"/>, as a Button row
        /// reads it.</summary>
        public static bool IsIrOffscreenDescriptor(string canonical)
            => string.Equals(canonical, "IR Offscreen", StringComparison.Ordinal);

        /// <summary>True for the input families a descriptor alone cannot
        /// read, because each answers for one slot and one device: touchpad
        /// gestures, mouse gestures and menu cells. The Up and Down keys of an
        /// Incremental or Ramped source and an Invert on Hold modifier read
        /// them through <see cref="ReadSlotEventBool"/>.</summary>
        public static bool IsSlotEventDescriptor(string canonical)
            => IsTouchpadGestureDescriptor(canonical) || IsMouseGestureDescriptor(canonical)
               || IsMenuItemDescriptor(canonical);

        /// <summary>Per-thread source for <see cref="ReadSlotEventBool"/>, the
        /// scratch InputManager's activator reads use. Only Kind, Descriptor
        /// and DeviceGuid change between calls. The one cache the read writes
        /// on it, the menu-cell parse, is keyed by the descriptor instance and
        /// parses again when the descriptor changes.</summary>
        [ThreadStatic] private static MappingSource t_slotEventScratch;

        /// <summary>A slot event family, or IR Offscreen, read as a key: the
        /// read a Button row on <paramref name="slotIndex"/> takes from the
        /// device behind <paramref name="deviceGuid"/>, at the fixed half the
        /// param surfaces use. A tap or swipe holds the key for as long as
        /// its gesture stays fired, the gesture cooldown. A long press, a
        /// touch spot or a radial zone holds it while the finger stays, and
        /// a gesture axis past half. IR Offscreen holds it from 150 ms after
        /// the remote loses the screen until it finds it again.</summary>
        public static bool ReadSlotEventBool(CustomInputState state, string canonical, int slotIndex,
            string deviceGuid)
        {
            var src = t_slotEventScratch ??= new MappingSource();
            src.Kind = "Direct";
            src.Descriptor = canonical ?? "";
            src.DeviceGuid = deviceGuid ?? "";
            return EvaluateForButtonTarget(state, src, 50, slotIndex, deviceGuid);
        }

        private static bool ReadNfcTagBool(CustomInputState state, string canonical)
        {
            NoteNfcReadRequest();
            if (state?.NfcTag == null) return false;
            if (!TryGetNfcTagButton(canonical, out int button)) return false;
            return button >= 0 && button < state.NfcTag.Length && state.NfcTag[button];
        }

        // ─── Voice phrase family (issue #317) ──────────────────────────
        //
        // Recognition pulses on microphone-bearing pads. The App layer's
        // VoicePulse stamps a 175 ms pulse into the pad's raw buttons at
        // VoicePhraseButtonBase + N when its phrase is heard; "Any Voice
        // Phrase" reads slot 0 (stamped on every recognition), "Voice
        // Phrase N" reads the phrase whose stable VoicePhraseRegistry
        // button is N. Numbered descriptor (not by name) keeps the binding
        // stable when a phrase is renamed; the display layer resolves
        // N -> name. Standalone microphone devices need none of this:
        // like the PC/SC NFC reader path, they expose the phrases as
        // named raw buttons directly.

        /// <summary>First raw-button index voice-phrase pulses occupy on a
        /// pad. CustomInputState carries 256 buttons and no physical or
        /// extended surface comes near this from below.</summary>
        public const int VoicePhraseButtonBase = 200;

        public const string AnyVoicePhraseDescriptor = "Any Voice Phrase";
        private const string VoicePhraseDescriptorPrefix = "Voice Phrase ";

        /// <summary>True for "Any Voice Phrase" or a well-formed
        /// "Voice Phrase N".</summary>
        public static bool IsVoicePhraseDescriptor(string descriptor)
            => TryGetVoicePhraseButton(descriptor, out _);

        /// <summary>Resolves a voice descriptor to its registry button:
        /// 0 for "Any Voice Phrase", N for "Voice Phrase N" (N in 1..55,
        /// the span VoicePhraseButtonBase leaves inside the 256-button
        /// state). False for anything else.</summary>
        public static bool TryGetVoicePhraseButton(string descriptor, out int button)
        {
            button = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            if (string.Equals(s, AnyVoicePhraseDescriptor, StringComparison.OrdinalIgnoreCase))
            {
                button = 0;
                return true;
            }
            if (s.StartsWith(VoicePhraseDescriptorPrefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s.AsSpan(VoicePhraseDescriptorPrefix.Length), out int n)
                && n >= 1 && n < CustomInputState.MaxButtons - VoicePhraseButtonBase)
            {
                button = n;
                return true;
            }
            return false;
        }

        /// <summary>The per-phrase descriptor for a stable registry button.</summary>
        public static string VoicePhraseDescriptorForButton(int button)
            => button <= 0 ? AnyVoicePhraseDescriptor : VoicePhraseDescriptorPrefix + button;

        /// <summary>The voice-phrase pulse read: the raw button VoicePulse
        /// stamps, offset into the pad's button block.</summary>
        private static bool ReadVoicePhraseBool(CustomInputState state, string canonical)
        {
            if (state?.Buttons == null) return false;
            if (!TryGetVoicePhraseButton(canonical, out int button)) return false;
            int idx = VoicePhraseButtonBase + button;
            return idx < state.Buttons.Length && state.Buttons[idx];
        }

        // ─── Inbound rumble family (issue #236) ────────────────────────
        //
        // The four game-feedback channels the slot's virtual controller
        // receives, in LfeOutputState voice order. Slot-global: the read
        // ignores DeviceGuid and CustomInputState entirely and pulls the
        // packed pack through SlotRumbleProvider.

        /// <summary>Voice 0: the low-frequency (left / heavy) body motor.</summary>
        public const string RumbleLowDescriptor = "Rumble Low";
        /// <summary>Voice 1: the high-frequency (right / light) body motor.</summary>
        public const string RumbleHighDescriptor = "Rumble High";
        /// <summary>Voice 2: the left impulse-trigger motor.</summary>
        public const string RumbleTriggerLeftDescriptor = "Rumble Trigger Left";
        /// <summary>Voice 3: the right impulse-trigger motor.</summary>
        public const string RumbleTriggerRightDescriptor = "Rumble Trigger Right";

        /// <summary>The four rumble descriptors in
        /// <see cref="LfeOutputState"/> voice order.</summary>
        public static readonly string[] RumbleDescriptorTable =
        {
            RumbleLowDescriptor,
            RumbleHighDescriptor,
            RumbleTriggerLeftDescriptor,
            RumbleTriggerRightDescriptor,
        };

        /// <summary>True for any member of the inbound rumble family.</summary>
        public static bool IsRumbleDescriptor(string descriptor)
            => TryGetRumbleVoice(descriptor, out _);

        /// <summary>True for a touchpad finger PRESSURE descriptor, whole
        /// pad or zone-windowed ("Touchpad N Finger M Pressure [Zone]",
        /// #239). Public so the App layer can classify pressure as
        /// axis-class (it carries an analog magnitude and a threshold),
        /// e.g. the shift-activator dialog's threshold slider.</summary>
        public static bool IsTouchpadPressureDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = CanonicalDescriptor(descriptor);
            if (!s.StartsWith("Touchpad ", StringComparison.Ordinal)) return false;
            return TryParseTouchpadAxis(s, out _, out _, out int axisOffset, out _)
                && axisOffset == 2;
        }

        /// <summary>Resolves a rumble descriptor to its
        /// <see cref="LfeOutputState"/> voice index (0 low, 1 high,
        /// 2 trigger left, 3 trigger right). False for anything else.</summary>
        public static bool TryGetRumbleVoice(string descriptor, out int voice)
        {
            voice = -1;
            if (string.IsNullOrEmpty(descriptor)) return false;
            string s = descriptor.Trim();
            for (int i = 0; i < RumbleDescriptorTable.Length; i++)
            {
                if (string.Equals(s, RumbleDescriptorTable[i], StringComparison.OrdinalIgnoreCase))
                {
                    voice = i;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The rumble scalar read shared by all three reader
        /// branches: the voice's received magnitude as unipolar 0..1
        /// (ushort / 65535). Inactive rumble reads 0, never negative,
        /// so the bipolar branch returns this UNSHIFTED (a value*2-1
        /// mapping would read idle rumble as a full-negative stick
        /// deflection).</summary>
        private static float ReadRumbleUnipolar(int slotIndex, string canonical)
        {
            if (!TryGetRumbleVoice(canonical, out int voice)) return 0f;
            long packed = SlotRumbleProvider?.Invoke(slotIndex) ?? 0L;
            return LfeOutputState.Voice(packed, voice) / 65535f;
        }

        /// <summary>Returns a gyro reading processed through the full
        /// per-device tuning chain:
        /// <list type="number">
        /// <item>bias subtraction (per-device calibration)</item>
        /// <item>deadzone (subtract-style: rates within deadzone → 0,
        ///   rates past deadzone pass through with deadzone subtracted
        ///   so there is no discontinuous jump at the threshold)</item>
        /// <item>axis sensitivity (H for Yaw/Roll, V for Pitch)</item>
        /// <item>per-source <see cref="MappingSource.GyroSensitivity"/>
        ///   multiplier on top of device-level H/V</item>
        /// </list>
        /// Returns 0 for non-gyro descriptors / unknown axes / null
        /// state.Gyro. Used by all three reader branches (bool / bipolar
        /// / unipolar) so device-level tuning applies uniformly.</summary>
        private static float ReadTunedGyroRate(CustomInputState state, MappingSource src, int slotIndex, string srcDeviceGuid, out int gyroAxis, out GyroTuning tuning)
        {
            gyroAxis = -1;
            tuning = default;
            if (state == null || src == null) return 0f;

            tuning = GetGyroTuning(srcDeviceGuid, slotIndex);

            GyroSide side = IsGyroAuxDescriptor(src.Descriptor) ? GyroSide.Left
                : IsGyroRDescriptor(src.Descriptor) ? GyroSide.Right
                : GyroSide.Fused;
            // Left keeps the aux gravity + aux smoothing keys. Right and
            // Fused both ride the primary gravity (the fused stream has no
            // gravity vector of its own, and the right half is the
            // historical bare behavior).
            bool aux = side == GyroSide.Left;
            int descAxis = ParseGyroAxisIndex(src.Descriptor);
            bool isHorizontal = IsHorizontalBlendDescriptor(src.Descriptor);
            bool isPitchSource = descAxis == 0;
            bool isRollSource  = descAxis == 2;
            gyroAxis = isHorizontal ? 1 : descAxis;
            if (descAxis < 0 && !isHorizontal) return 0f;

            // ─── Gates ───────────────────────────────────────────
            // Easy Aim — gate gyro on right-stick deflection past the
            // configured threshold. Threshold 0 = always-on (default).
            if (tuning.EasyAimStickThreshold01 > 0f && slotIndex >= 0)
            {
                float defl = ResolveStickDeflection(slotIndex, tuning.EasyAimStickSide, tuning.EasyAimStickDirection);
                if (defl < tuning.EasyAimStickThreshold01) return 0f;
                PassedEasyAim = true;
            }
            // Aim Engage — per-slot resolved engaged bit. Held button or
            // sticky Toggle bit OR macro engagement; the App layer's
            // UpdateGyroEngageStates settles the bit once per tick from
            // the engage button + GyroAimEngageMode, then OR-combines
            // with the SetGyroEngaged macro action's slot bit. Composes
            // AND-style with Easy Aim (both must be active).
            if (slotIndex >= 0)
            {
                bool engaged = AimEngageStateProvider?.Invoke(slotIndex) ?? true;
                if (!engaged) return 0f;
            }

            // ─── Bias-subtracted gyro components ─────────────────
            string deviceGuid = srcDeviceGuid;
            float gPitch = ReadCalibratedGyroRate(state, 0, deviceGuid, slotIndex, side);
            float gYaw   = ReadCalibratedGyroRate(state, 1, deviceGuid, slotIndex, side);
            float gRoll  = ReadCalibratedGyroRate(state, 2, deviceGuid, slotIndex, side);

            // ─── Space projection ────────────────────────────────
            float yaw, pitch;
            // Which component the Horizontal blend used THIS sample, so
            // the invert tail can honor that component's flag (#321).
            // Outside Local space the projection is a yaw-aim signal and
            // this stays false.
            bool horizRollDominant = false;
            string space = tuning.Space ?? "Local";
            if (space == "Player")
            {
                var grav = ReadGravity(deviceGuid, slotIndex, aux);
                (yaw, pitch) = PlayerSpaceProject(
                    gPitch, gYaw, gRoll, grav.gx, grav.gy, grav.gz, tuning.PlayerYawRelax);
            }
            else if (space == "World")
            {
                var grav = ReadGravity(deviceGuid, slotIndex, aux);
                (yaw, pitch) = WorldSpaceProject(
                    gPitch, gYaw, gRoll, grav.gx, grav.gy, grav.gz, tuning.WorldSideReduction);
            }
            else // Local
            {
                pitch = gPitch;
                // ROLL ENTERS THE YAW LANE NEGATED. Both are horizontal-aim
                // sources and they have to agree, or the same turn drives the
                // view one way through yaw and the other through roll, and
                // the Horizontal blend flips direction the moment roll
                // overtakes yaw.
                //
                // They do NOT agree raw. SDL's frame (SDL_sensor.h): +Z
                // points toward the player and positive rotation is
                // counter-clockwise seen from a positive location on the
                // axis, so +roll tilts the controller's top to the LEFT while
                // +yaw turns its nose to the LEFT. Those are opposite
                // steering intents: tilting the top left banks you right the
                // way leaning a wheel does, which is how it reads in the
                // hand and how it was reported.
                //
                // Mapping path only. The passthrough / DSU chain is
                // ShapePassthroughAxis and keeps SDL's native frame, which
                // the motion-snapshot contract requires.
                if (isHorizontal)
                {
                    horizRollDominant = Math.Abs(gYaw) < Math.Abs(gRoll);
                    yaw = horizRollDominant ? -gRoll : gYaw;
                }
                else if (isRollSource)
                    yaw = -gRoll;
                else
                    yaw = gYaw;
            }

            // ─── Compass-anchored yaw (#271 item 5) ───
            // Yaw-aim lanes only: a Roll row's yaw variable carries roll,
            // and a Pitch row never consumes yaw. Applied before
            // smoothing/sensitivity so the correction rides the same
            // shaping as the signal it corrects.
            // Grip (#392): the correction is measured on the body's yaw
            // axis, so it only belongs on a yaw lane that the grip still
            // feeds from that axis. Sideways (face up) keeps yaw on yaw. The
            // Wii Wheel and Upright holds feed the yaw lane from pitch and
            // roll, where the compass has nothing to say.
            if (tuning.CompassYaw && !isRollSource && !isPitchSource
                && GripAxis(tuning.Grip, 1).source == 1)
            {
                float? compassCorr = CompassYawCorrectionProvider?.Invoke(deviceGuid);
                if (compassCorr.HasValue) yaw += compassCorr.Value;
            }

            // ─── Smoothing (dual-threshold supersedes legacy EMA) ───
            bool useDualThreshold =
                tuning.TighteningRadPerSec > 0f || tuning.SmoothingThresholdRadPerSec > 0f;
            if (useDualThreshold)
            {
                // Channel 3 gives the R family its own ring: channel 0 is
                // the fused bare family (the passthrough uses 1/2), and
                // the key tuple is (guid, slot, aux, channel).
                //
                // A Roll row takes its own ring too (4 fused or left, 5
                // right), the rule the legacy lane below and the
                // passthrough above already follow. In Local space a Roll
                // row carries roll in the yaw variable, so sharing the aim
                // ring let whichever row ran last leave its sample in the
                // window the other averages, for as long as the window is
                // deep. Horizontal deliberately stays on the yaw ring: it
                // is the yaw-equivalent blend, meant to replace a yaw row
                // rather than sit beside one.
                (yaw, pitch) = ApplyDualThresholdSmoothing(
                    deviceGuid, slotIndex, yaw, pitch, tuning, aux,
                    channel: isRollSource
                        ? (side == GyroSide.Right ? 5 : 4)
                        : (side == GyroSide.Right ? 3 : 0));
            }
            else if (tuning.SmoothingAlpha > 0f)
            {
                // v3.3 legacy EMA path, kept for back-compat when the
                // user has a non-zero SmoothingAlpha and both v3.4
                // thresholds at zero. A Roll source gets its own EMA lane
                // (2, matching the passthrough path below): in Local space
                // a Gyro Roll row and a Gyro Yaw row on the same
                // (device, slot) would otherwise both key lane 1, and the
                // per-frame seq gate would hand the second-evaluated row
                // the first's smoothed value. Horizontal stays on lane 1
                // deliberately: it is the yaw-equivalent blend, designed
                // to replace a yaw row, not coexist with one.
                // Lanes 0/1/2 primary, 3/4/5 aux (#252): the two sensors share a
                // device GUID, so a shared lane hands one the other's value.
                // Lanes 0/1/2 fused bare, 3/4/5 aux (#252), 6/7/8 the
                // explicit right family (#271 item 6): three families on
                // one device GUID, each with its own filter state.
                int laneBase = side == GyroSide.Left ? 3 : side == GyroSide.Right ? 6 : 0;
                yaw   = ApplyGyroSmoothing(deviceGuid, slotIndex, laneBase + (isRollSource ? 2 : 1), yaw, tuning.SmoothingAlpha);
                pitch = ApplyGyroSmoothing(deviceGuid, slotIndex, laneBase + 0, pitch, tuning.SmoothingAlpha);
            }

            // In non-Local space, Gyro Roll source has no independent
            // output (roll folds into the yaw projection).
            if (isRollSource && space != "Local") return 0f;

            // ─── Per-axis tuning (deadzone, sens, RWC, invert) ───
            float perSourceSens = (float)(src.GyroSensitivity > 0 ? src.GyroSensitivity : 1.0);
            float rwc = tuning.RealWorldCalibration > 0f ? tuning.RealWorldCalibration : 1f;
            float rate;
            if (isPitchSource)
            {
                rate = ApplyDeadZone(pitch, tuning.DeadZoneRadPerSec)
                       * tuning.SensV * perSourceSens * rwc;
                if (tuning.InvertPitch) rate = -rate;
            }
            else
            {
                rate = ApplyDeadZone(yaw, tuning.DeadZoneRadPerSec)
                       * tuning.SensH * perSourceSens * rwc;
                // The flag follows the SOURCE (#321): a roll row inverts
                // on the roll toggle, a yaw row on the yaw toggle, and
                // the Horizontal blend on whichever component it used
                // this sample.
                bool invert = isRollSource || horizRollDominant
                    ? tuning.InvertRoll
                    : tuning.InvertYaw;
                if (invert) rate = -rate;
            }
            return rate;
        }

        /// <summary>Applies the per-(device, slot) gyro tuning chain to
        /// the raw motion-sensor reading so the virtual controller's
        /// motion passthrough (the Sony report packer and the DSU
        /// broadcast) reflects the Gyro group settings: calibration bias,
        /// deadzone, sensitivity, smoothing, space projection, real-world
        /// calibration, response curve, acceleration, invert, and the
        /// Easy Aim / Aim Engage gates.
        ///
        /// <para>Outputs the tuned pitch / yaw / roll in rad/s, the same
        /// frame and unit as <see cref="CustomInputState.Gyro"/>. The
        /// caller (<c>InputManager.UpdateMotionSnapshots</c>) handles the
        /// rad-to-deg conversion and the DSU sign convention exactly as
        /// before.</para>
        ///
        /// <para>Calibration bias subtraction always applies, both
        /// toggle states — it is drift correction, not tuning. When the
        /// slot's <see cref="GyroTuning.ApplyToPassthrough"/> flag is
        /// off, only the calibrated reading is returned and the
        /// discretionary tuning is skipped. With the flag on and every
        /// Gyro group control at its default, the tuning chain is the
        /// identity, so the on and off paths agree: both relay the
        /// calibrated reading.</para>
        ///
        /// <para>Distinct from <see cref="ReadTunedGyroRate"/>: that
        /// produces one normalized axis for a mapping source; this
        /// produces all three physical-rate axes for the motion report
        /// and is not clamped to the mapping [-1, +1] range.</para></summary>
        public static void GetPassthroughGyro(
            CustomInputState state, string deviceGuid, int slotIndex,
            out float pitch, out float yaw, out float roll, bool aux = false)
        {
            pitch = yaw = roll = 0f;
            // aux (#252): the passthrough streams the LEFT Joy-Con's gyro
            // when the slot's Motion Gyro row selected "Motion Gyro L".
            float[] gyroArr = aux ? state?.GyroAux : state?.Gyro;
            if (state == null || gyroArr == null || gyroArr.Length < 3) return;

            var tuning = GetGyroTuning(deviceGuid, slotIndex);

            // Calibration bias subtraction is mandatory drift correction,
            // NOT optional tuning — it always applies to the passthrough,
            // both toggle states. The at-rest bias the calibration
            // measured would otherwise relay straight into the motion
            // report and the consuming game / emulator would integrate it
            // as continuous drift. The Gyro group's Live rate readout
            // subtracts this same bias for display, so a drifting
            // passthrough still reads ~0 there — the readout was masking
            // the bug.
            float gPitch = ReadCalibratedGyroRate(state, 0, deviceGuid, slotIndex, aux);
            float gYaw   = ReadCalibratedGyroRate(state, 1, deviceGuid, slotIndex, aux);
            float gRoll  = ReadCalibratedGyroRate(state, 2, deviceGuid, slotIndex, aux);

            if (!tuning.ApplyToPassthrough)
            {
                // Toggle off: send the calibrated reading only — no
                // discretionary tuning (sensitivity, smoothing, deadzone,
                // curve, invert, space projection, Easy Aim / Aim Engage
                // gates). Calibration still applies; it is not tuning.
                pitch = gPitch;
                yaw   = gYaw;
                roll  = gRoll;
                return;
            }

            // Gates — Easy Aim (right-stick deflection) and Aim Engage
            // (held button). Both default to no-op; when either is set
            // and not satisfied the passthrough gyro zeroes, the same as
            // the mapping path. Intentional: a user with Toggle/Hold
            // engage configured expects the virtual pad's gyro report
            // to follow the same gate so an emulator sees motion only
            // while engage is active.
            if (tuning.EasyAimStickThreshold01 > 0f && slotIndex >= 0)
            {
                float defl = ResolveStickDeflection(slotIndex, tuning.EasyAimStickSide, tuning.EasyAimStickDirection);
                if (defl < tuning.EasyAimStickThreshold01) return;
            }
            if (slotIndex >= 0)
            {
                bool engaged = AimEngageStateProvider?.Invoke(slotIndex) ?? true;
                if (!engaged) return;
            }

            // Space projection. Local keeps three independent axes;
            // Player / World fold roll into the yaw projection so roll
            // has no separate output (matches the mapping path).
            string space = tuning.Space ?? "Local";
            bool local = space != "Player" && space != "World";
            float pPitch, pYaw, pRoll;
            if (space == "Player")
            {
                var grav = ReadGravity(deviceGuid, slotIndex, aux);
                (pYaw, pPitch) = PlayerSpaceProject(
                    gPitch, gYaw, gRoll, grav.gx, grav.gy, grav.gz, tuning.PlayerYawRelax);
                pRoll = 0f;
            }
            else if (space == "World")
            {
                var grav = ReadGravity(deviceGuid, slotIndex, aux);
                (pYaw, pPitch) = WorldSpaceProject(
                    gPitch, gYaw, gRoll, grav.gx, grav.gy, grav.gz, tuning.WorldSideReduction);
                pRoll = 0f;
            }
            else
            {
                pPitch = gPitch; pYaw = gYaw; pRoll = gRoll;
            }

            // Smoothing. Dual-threshold supersedes the legacy EMA. The
            // dual-threshold filter works on the (yaw, pitch) aim pair;
            // roll gets its own buffer via a channel-suffixed key.
            //
            // The buffers are keyed by device. The passthrough and the
            // gyro-mapping path (ReadTunedGyroRate) are separate signal
            // chains, so the passthrough takes a distinct key suffix —
            // the bare deviceGuid would advance the shared buffer twice
            // per frame on a slot running both, halving the window.
            // No composed key. The aux flag and the channel both ride the
            // tuple, so this path allocates nothing per tick.
            bool useDualThreshold =
                tuning.TighteningRadPerSec > 0f || tuning.SmoothingThresholdRadPerSec > 0f;
            if (useDualThreshold)
            {
                (pYaw, pPitch) = ApplyDualThresholdSmoothing(
                    deviceGuid, slotIndex, pYaw, pPitch, tuning, aux, channel: 1);
                if (local)
                    (pRoll, _) = ApplyDualThresholdSmoothing(
                        deviceGuid, slotIndex, pRoll, 0f, tuning, aux, channel: 2);
            }
            else if (tuning.SmoothingAlpha > 0f)
            {
                // slotIndex in the key: the passthrough tuning is per-(device,
                // slot) like the mapping path's, and the bare "pt" key shared
                // (and double-advanced) one EMA across two slots running
                // passthrough on the same device.
                pYaw   = ApplyGyroSmoothing(deviceGuid, slotIndex, 1, pYaw,   tuning.SmoothingAlpha, channel: aux ? 2 : 1);
                pPitch = ApplyGyroSmoothing(deviceGuid, slotIndex, 0, pPitch, tuning.SmoothingAlpha, channel: aux ? 2 : 1);
                if (local)
                    pRoll = ApplyGyroSmoothing(deviceGuid, slotIndex, 2, pRoll, tuning.SmoothingAlpha, channel: aux ? 2 : 1);
            }

            float rwc = tuning.RealWorldCalibration > 0f ? tuning.RealWorldCalibration : 1f;

            // Pitch uses vertical sensitivity; yaw and roll use
            // horizontal. Invert flags mirror the mapping path, per
            // axis (#321): yaw and roll each follow their own toggle.
            pitch = ShapePassthroughAxis(pPitch, tuning.DeadZoneRadPerSec,
                tuning.SensV * rwc, tuning.InvertPitch, tuning.OutputCurve, tuning.Acceleration);
            yaw = ShapePassthroughAxis(pYaw, tuning.DeadZoneRadPerSec,
                tuning.SensH * rwc, tuning.InvertYaw, tuning.OutputCurve, tuning.Acceleration);
            roll = ShapePassthroughAxis(pRoll, tuning.DeadZoneRadPerSec,
                tuning.SensH * rwc, tuning.InvertRoll, tuning.OutputCurve, tuning.Acceleration);
        }

        /// <summary>Per-axis tail of the passthrough chain: deadzone,
        /// sensitivity, invert, then response curve + acceleration in the
        /// normalized space the mapping path uses. Unlike the mapping
        /// path the result is NOT clamped — the motion report carries a
        /// physical rate, not a [-1, +1] deflection, so a fast spin past
        /// the curve's reference rate must stay a fast spin.</summary>
        private static float ShapePassthroughAxis(
            float rate, float deadZone, float sens, bool invert,
            string curve, float accel)
        {
            float v = ApplyDeadZone(rate, deadZone) * sens;
            if (invert) v = -v;
            bool linear = string.IsNullOrEmpty(curve) || curve == "Linear";
            if (linear && accel <= 0f) return v;
            float norm = v * GyroScale;
            norm = ApplyOutputCurve(norm, curve);
            norm = ApplyGyroAcceleration(norm, accel);
            return norm / GyroScale;
        }

        /// <summary>Subtract-style deadzone: rates within ±dz zero out,
        /// rates past pass through with dz subtracted (no discontinuity
        /// at the threshold).</summary>
        private static float ApplyDeadZone(float rate, float dz)
        {
            if (dz <= 0f) return rate;
            if (rate > dz)  return rate - dz;
            if (rate < -dz) return rate + dz;
            return 0f;
        }

        // ─── Grip: the hold's body-to-game rotation (#392) ──────────────

        public const string GripPointing = "Pointing";
        public const string GripSideways = "Sideways";
        public const string GripWiiWheel = "WiiWheel";
        public const string GripUpright = "Upright";

        /// <summary>Rotates a body-frame sensor vector into the frame a game
        /// expects for the given grip (#392). The driver delivers every
        /// controller in the frame of its natural hold, a Wii Remote aimed
        /// at the screen, +X right, +Y out of the face, +Z toward the
        /// player. Three other holds:
        /// <list type="bullet">
        /// <item>Sideways, face up: the body turned a quarter turn about the
        /// vertical so its top edge points left and the face stays up, the
        /// NES-style hold and Dolphin's "Sideways Wii Remote"
        /// (WiimoteEmu.cpp GetOrientation RotateZ). (x, y, z) becomes
        /// (z, y, -x), the same swap SDL's Switch driver applies to a single
        /// left Joy-Con held sideways (SDL_hidapi_switch.c SendSensorUpdate,
        /// mini-gamepad branch).</item>
        /// <item>Wii Wheel, face toward the player: top edge left AND the
        /// face turned to the player, the wheel shell's hold. The face
        /// normal now points at the screen axis, so the steering motion, a
        /// rotation about the face normal, is body yaw and must come out as
        /// the roll a flat pad reports when rolled like a wheel, and the
        /// remote's right edge points up, so body pitch is the world yaw.
        /// (x, y, z) becomes (z, x, y). Bench-derived on the owner's remote
        /// (2026-09-01): with the face-up table this hold steered on yaw.</item>
        /// <item>Upright: the top edge pointed up. (x, y, z) becomes
        /// (x, -z, y), so gravity at rest lands on +Y where a flat pad reports
        /// it, Dolphin's RotateX. Bench-confirmed on the owner's remote.</item>
        /// </list>
        /// All three are proper rotations (determinant +1), so one table
        /// serves the gyro, the accelerometer, and the gravity estimate alike,
        /// and the snapshot stays frame-consistent. Unknown or empty grips are
        /// the identity.</summary>
        public static (float x, float y, float z) RotateForGrip(string grip, float x, float y, float z)
        {
            switch (grip)
            {
                case GripSideways: return (z, y, -x);
                case GripWiiWheel: return (z, x, y);
                case GripUpright:  return (x, -z, y);
                default:           return (x, y, z);
            }
        }

        /// <summary>The per-axis form of <see cref="RotateForGrip"/>: the
        /// source axis and sign that produce the requested output axis, so
        /// a single-axis read can debias the SOURCE axis before applying
        /// the sign. Pinned against RotateForGrip by test.</summary>
        internal static (int source, float sign) GripAxis(string grip, int axis)
        {
            switch (grip)
            {
                case GripSideways:
                    return axis switch { 0 => (2, 1f), 2 => (0, -1f), _ => (axis, 1f) };
                case GripWiiWheel:
                    return axis switch { 0 => (2, 1f), 1 => (0, 1f), 2 => (1, 1f), _ => (axis, 1f) };
                case GripUpright:
                    return axis switch { 1 => (2, -1f), 2 => (1, 1f), _ => (axis, 1f) };
                default:
                    return (axis, 1f);
            }
        }

        private static string GetGrip(string deviceGuid, int slotIndex)
            => GetGyroTuning(deviceGuid, slotIndex).Grip;

        /// <summary>Rotates a hat reading into the held frame (#392). The
        /// D-pad is a vector in the same body frame as the sensors, so the
        /// grip that turns the gyro turns the hat. With the top edge to the
        /// left (Sideways and Wii Wheel alike) the pad's physical Right
        /// points up in the world, so a physical 9000 reads as 0 (Up), 0 as
        /// 27000 (Left), 18000 as 9000 (Right), 27000 as 18000 (Down), which
        /// is Dolphin's sideways D-pad table (WiimoteEmu.cpp
        /// dpad_sideways_bitmasks), and the angle arithmetic carries the
        /// diagonals for free. Upright keeps the pad's Up pointing up.
        /// Centered (negative) passes through.</summary>
        public static int GripPov(string deviceGuid, int slotIndex, int centidegrees)
        {
            if (centidegrees < 0) return centidegrees;
            string grip = GetGrip(deviceGuid, slotIndex);
            if (grip != GripSideways && grip != GripWiiWheel) return centidegrees;
            return ((centidegrees - 9000) % 36000 + 36000) % 36000;
        }

        /// <summary>Rotates a body-sensor triple in place by the (device,
        /// slot) grip (#392). The App's snapshot builder and the Gyro group's
        /// live readout call this for the accelerometer copy; the gyro copy
        /// already flows through the calibrated read below.</summary>
        public static void ApplyMotionGrip(string deviceGuid, int slotIndex, ref float x, ref float y, ref float z)
        {
            (x, y, z) = RotateForGrip(GetGrip(deviceGuid, slotIndex), x, y, z);
        }

        /// <summary>The gravity estimate every Player Space, World Space,
        /// lean, and tilt read consumes, rotated by the (device, slot) grip
        /// for the body sensor (#392). The aux sensor (Nunchuk, left
        /// Joy-Con) is a separate body in the other hand and keeps its own
        /// frame. The no-data sentinel (0, 0, -1) is returned unrotated so
        /// a sideways grip does not invent a different resting default
        /// before the first real sample.</summary>
        internal static (float gx, float gy, float gz) ReadGravity(string deviceGuid, int slotIndex, bool aux)
        {
            var provider = aux ? GravityProviderAux : GravityProvider;
            var got = provider?.Invoke(deviceGuid ?? "");
            if (got == null) return (0f, 0f, -1f);
            var grav = got.Value;
            if (aux) return grav;
            return RotateForGrip(GetGrip(deviceGuid, slotIndex), grav.gx, grav.gy, grav.gz);
        }

        /// <summary>Bool-aux compatibility entry (the passthrough and
        /// pre-#271 callers): aux picks the left sensor, otherwise the
        /// primary RAW. Deliberately never Fused: the motion passthrough
        /// must stay a real single-sensor stream (native-frame contract),
        /// so fusion is selected only by the mapping path's descriptor
        /// classification.</summary>
        private static float ReadCalibratedGyroRate(CustomInputState state, int gyroAxis, string deviceGuid, int slotIndex, bool aux = false)
            => ReadCalibratedGyroRate(state, gyroAxis, deviceGuid, slotIndex, aux ? GyroSide.Left : GyroSide.Right);

        /// <summary>Reads <c>state.Gyro[gyroAxis]</c> minus the
        /// (device, slot) at-rest bias (looked up via
        /// <see cref="GyroBiasProvider"/>). Returns 0 when the
        /// (device, slot) has no calibration entry — caller gets the
        /// raw reading minus zero, which is the right default for
        /// "uncalibrated yet, just connected." Defensive against null
        /// state.Gyro[].</summary>
        private static float ReadCalibratedGyroRate(CustomInputState state, int gyroAxis, string deviceGuid, int slotIndex, GyroSide side,
            bool gripAux = false)
        {
            // Fused (#271 item 6): both halves debiased by their OWN bias,
            // then averaged. Only when the device really carries the aux
            // sensor: GyroAux is always allocated, so the capability comes
            // from the provider, and without it the bare family reads the
            // primary byte-identically to the pre-fusion behavior. The
            // fused family declares both halves one body (a paired
            // Joy-Con grip), so the left half turns with the grip here and
            // only here (#392): averaging a rotated right half with an
            // unrotated left half would mix two physical axes under a
            // sideways hold. The standalone Left read keeps its own frame.
            if (side == GyroSide.Fused)
            {
                float fusedRight = ReadCalibratedGyroRate(state, gyroAxis, deviceGuid, slotIndex, GyroSide.Right);
                if (HasGyroAuxProvider?.Invoke(deviceGuid) == true)
                {
                    float fusedLeft = ReadCalibratedGyroRate(state, gyroAxis, deviceGuid, slotIndex, GyroSide.Left, gripAux: true);
                    return 0.5f * (fusedRight + fusedLeft);
                }
                return fusedRight;
            }
            bool aux = side == GyroSide.Left;
            float[] srcArr = aux ? state?.GyroAux : state?.Gyro;
            if (srcArr == null) return 0f;
            if (gyroAxis < 0 || gyroAxis >= srcArr.Length) return 0f;
            // Grip (#392): the requested axis reads its SOURCE axis with a
            // sign. The bias is subtracted on the source axis, the frame the
            // calibrator samples, so recalibrating and changing the grip
            // stay independent. Body sensor only, plus the aux half when the
            // Fused caller asks for it: a standalone aux read is a separate
            // body in the other hand.
            float gripSign = 1f;
            bool simulate = false;
            if (!aux || gripAux)
            {
                var tuning = GetGyroTuning(deviceGuid, slotIndex);
                simulate = !aux && tuning.SimulateGyro;
                var (sourceAxis, sign) = GripAxis(tuning.Grip, gyroAxis);
                if (sourceAxis >= 0 && sourceAxis < srcArr.Length)
                {
                    gyroAxis = sourceAxis;
                    gripSign = sign;
                }
            }
            // Simulated pitch and roll (#472): on a body axis the gyro lacks,
            // the accelerometer's rate stands in. It reads the source axis
            // the grip picked and skips the stored bias, which belongs to the
            // real sensor. The aux sensor is a separate body and is never
            // simulated.
            if (simulate && SimulatedGyroProvider?.Invoke(deviceGuid, slotIndex) is { } sim
                && sim.Covers(gyroAxis))
                return gripSign * sim.Get(gyroAxis);
            float raw = srcArr[gyroAxis];
            // The aux sensor is a DIFFERENT physical gyro sharing the device
            // GUID (#252), so it carries its own at-rest bias. Subtracting
            // the right Joy-Con's drift from the left half would be wrong.
            var provider = aux ? GyroAuxBiasProvider : GyroBiasProvider;
            if (provider == null || string.IsNullOrEmpty(deviceGuid)) return gripSign * raw;
            var bias = provider(deviceGuid, slotIndex);
            float debiased = gyroAxis switch
            {
                0 => raw - bias.pitch,
                1 => raw - bias.yaw,
                2 => raw - bias.roll,
                _ => raw,
            };
            return gripSign * debiased;
        }

        // ─── Per-target-type evaluators ────────────────────────────────

        /// <summary>Effective per-source threshold percent: an authored
        /// row DeadZone wins, but 0 (unset) AND 50 (the MappingSource
        /// model's untouched default, the same sentinel the mapping
        /// grid's customized indicator keys on) inherit the caller's
        /// global default. Normal button targets pass 50 as the global,
        /// so the inherit is bit-identical for them; trigger-click
        /// button targets pass 0, the DS4/DualSense any-nonzero
        /// activation contract.</summary>
        internal static int EffectiveThresholdPercent(MappingSource src, int globalThresholdPercent)
            => (src.DeadZone > 0 && src.DeadZone != 50) ? src.DeadZone : globalThresholdPercent;

        /// <summary>Evaluates a source for a button-class target. Returns
        /// the post-Invert pressed state. Axis and slider sources cross a
        /// threshold (per-source DeadZone overrides the global threshold
        /// when set).</summary>
        public static bool EvaluateForButtonTarget(
            CustomInputState state, MappingSource src, int globalThresholdPercent, int slotIndex = -1,
            string evaluatedDeviceGuid = null)
        {
            if (state == null || src == null) return false;
            // The travel family holds a wheel, which the app keeps
            // (TravelPositionProvider).
            if (TravelPosition(state, src, slotIndex, evaluatedDeviceGuid) is double travel)
                return MouseTravelAsButton(travel, src, globalThresholdPercent);
            using var placement = ReadingDevice(src, evaluatedDeviceGuid);

            bool raw = ReadAsBool(state, src, globalThresholdPercent, slotIndex,
                EffectiveDeviceGuid(src, evaluatedDeviceGuid));

            // A plain read (TryPlainTypeIndex): an Axis took Invert inside
            // the read, and a Button, a Slider or a POV did not. Every test
            // below answers the same for these.
            string desc = CanonicalDescriptor(src.Descriptor);
            if (TryPlainTypeIndex(desc, out var plain, out _, out _))
                return plain == SourceType.Axis ? raw : (src.Invert ? !raw : raw);

            // Axis sources internalize Invert inside ReadAsBool. For
            // half-axis it picks which half to test, for full-axis it
            // flips the comparison. Applying Invert again here would
            // double-cancel, which is what broke the standard "two
            // opposing buttons on a centered axis" pattern (Left half
            // never fired because the inner branch returned true and
            // this outer flip turned it back to false).
            if (desc.StartsWith("Axis", System.StringComparison.Ordinal)) return raw;
            // Mouse Motion internalizes Invert the same way (issue #154):
            // with HalfAxis it picks the direction (left/up vs right/down),
            // and without HalfAxis the any-direction test makes Invert
            // irrelevant. Flipping here would double-cancel the directional
            // rows exactly like the axis case above.
            if (desc.StartsWith("Mouse Motion ", System.StringComparison.Ordinal)) return raw;
            // A half-axis gyro read consumes Invert as its direction selector
            // (v15 gyro swipes), same shape as Mouse Motion. Non-half gyro
            // sources keep the legacy outer flip below.
            if (src.HalfAxis && desc.StartsWith("Gyro ", System.StringComparison.Ordinal)) return raw;
            // The stick-ring read consumes Invert as its inner/outer
            // selector (v17): flipping here would turn an inner ring into
            // NOT-inner, which fires at full deflection instead.
            if (IsStickRingDescriptor(desc)) return raw;
            // The gravity-lean pair (v26) mirrors Mouse Motion: HalfAxis
            // consumes Invert as the direction selector, and the non-half
            // any-direction test makes Invert irrelevant.
            if (IsGravityTiltFamilyDescriptor(desc)) return raw;
            // The Motion Lean pair (#364) declares the gravity-tilt
            // family's wedge grammar and reads Invert the same way, so it
            // takes the same exemption. Flipping here left an inverted
            // half-axis lean row PRESSED at rest and released on the very
            // direction the user asked for. Without HalfAxis it was worse:
            // the any-direction test is false at rest, so the flip held the
            // button down whenever the pad was still.
            if (IsMotionLeanDescriptor(desc) || IsMotionLeanAuxDescriptor(desc)) return raw;
            // The touchpad ring (v26) consumes Invert as its inner/outer
            // selector, the stick ring's contract on the touch surface.
            if (TryParseTouchpadRing(desc, out _, out _, out _)) return raw;

            return src.Invert ? !raw : raw;
        }

        /// <summary>Evaluates a source for a bipolar axis target. Returns
        /// a float in [-1, +1]. Buttons map to ±1 (sign from Invert);
        /// unipolar sliders map to 0..+1 → -1..+1 only when not HalfAxis;
        /// otherwise they stay 0..+1 then sign-flipped via Invert.
        /// <paramref name="slotIndex"/> is required for gyro-target
        /// tuning lookups (per-(device, slot) PadSetting); pass -1 for
        /// non-slot contexts (legacy / utility callers).
        /// <para><paramref name="relativeTouchpad"/> picks between the
        /// two touchpad-source readings: <c>true</c> = per-frame delta
        /// (KBM mouse / scroll consume this), <c>false</c> = absolute
        /// pad position (touchpad-output passthrough, stick axes,
        /// extended axes all want this). Default is absolute because
        /// the relative case is the narrower one — only the KBM mouse
        /// path opts in.</para></summary>
        // ─────────────────────────────────────────────
        //  Touchpad → mouse: a RATE, bridged across reports
        // ─────────────────────────────────────────────

        /// <summary>Number of recent samples averaged into the release
        /// velocity. sc-controller's BallModifier keeps ten
        /// (DEFAULT_MEAN_LEN) and means them, which is what stops one stray
        /// final sample from steering the whole fling.</summary>
        private const int TouchVelocityMeanLen = 10;

        private sealed class TouchBall
        {
            // Sample ring, in pad fractions per second, per axis.
            public readonly float[] HistX = new float[TouchVelocityMeanLen];
            public readonly float[] HistY = new float[TouchVelocityMeanLen];
            public int HistCount;
            public int HistNext;

            public float VelX, VelY;        // pad fractions per second
            public float LastRawX, LastRawY;
            public long LastReportTicks;

            /// <summary>Whether the finger was on the pad last poll. Without
            /// momentum the entry dies on lift and re-contact re-seeds, but
            /// a coasting entry OUTLIVES the lift, so the down edge has to be
            /// detected or the first poll after landing measures the distance
            /// between where the finger left and where it returned.</summary>
            public bool WasDown;

            /// <summary>The two mouse axes are read in separate calls inside
            /// one poll. State advances on the first and both components are
            /// served from here, so a poll never integrates twice.</summary>
            public ulong FrameSeq;
            public float FrameCountsX, FrameCountsY;

            /// <summary>EMA of the measured inter-report interval, the
            /// pad's own cadence (#291 backward-creep fix). Decides how
            /// long the velocity hold below may bridge: only a little past
            /// the next report's due time, instead of a fixed 25 ms.</summary>
            public float ReportIntervalEma;

            /// <summary>Stacking mode's held speed (#291): a re-contact
            /// with stacking on PAUSES the roll here instead of killing it,
            /// and the next fling adds it back. Zero outside stacking.</summary>
            public float CarryVelX, CarryVelY;

            /// <summary>Wall-clock stamp of the last advance (#291 defect
            /// fix). A ball that stops being advanced is a suppressed or
            /// orphaned one: a shift layer replaced the row, a macro
            /// postpone ate the source, the device went offline. Freezing
            /// the velocity across that gap meant re-engaging the layer or
            /// reconnecting the device RESUMED a coast from before, and a
            /// finger that stayed down through the gap measured the whole
            /// gap as one giant delta. The advance path checks this stamp
            /// and stops + re-seeds when the gap exceeds
            /// <see cref="TouchStaleAdvanceSeconds"/>.</summary>
            public long LastAdvanceTicks;

            public void PushSample(float vx, float vy)
            {
                HistX[HistNext] = vx;
                HistY[HistNext] = vy;
                HistNext = (HistNext + 1) % TouchVelocityMeanLen;
                if (HistCount < TouchVelocityMeanLen) HistCount++;
            }

            public void ClearSamples() { HistCount = 0; HistNext = 0; }

            /// <summary>Mean of the samples held. This is the whole point:
            /// a fling takes its direction from the last stretch of travel,
            /// not from whichever single report happened to land last.</summary>
            public (float X, float Y) MeanVelocity()
            {
                if (HistCount == 0) return (0f, 0f);
                float sx = 0f, sy = 0f;
                for (int i = 0; i < HistCount; i++) { sx += HistX[i]; sy += HistY[i]; }
                return (sx / HistCount, sy / HistCount);
            }
        }

        // Keyed WITHOUT the axis: friction is direction-proportional, so the
        // two axes have to decelerate as one vector rather than independently.
        private static readonly ConcurrentDictionary<
            (int Slot, string Device, int Pad, int Finger), TouchBall> _touchVelocity = new();

        /// <summary>Drops every momentum ball, touch and stick (#291). The
        /// touch table had no reset site at all: no clear on profile
        /// switch, no per-slot eviction, unlike every comparable runtime
        /// table (gyro aim rings, source-kind runtime). Wired into
        /// ClearSourceKindRuntime, the same profile-switch hygiene the
        /// gravity-lean neutrals ride.</summary>
        public static void ResetTouchMomentum()
        {
            _touchVelocity.Clear();
            _stickCoast.Clear();
        }

        /// <summary>Drops one slot's touch-momentum balls (#291): the
        /// structural-mapping-change twin, wired beside
        /// ResetSourceKindRuntimeForSlot.</summary>
        public static void ResetTouchMomentumForSlot(int slotIndex)
        {
            foreach (var k in _touchVelocity.Keys)
                if (k.Slot == slotIndex) _touchVelocity.TryRemove(k, out _);
            foreach (var k in _stickCoast.Keys)
                if (k.Slot == slotIndex) _stickCoast.TryRemove(k, out _);
        }

        /// <summary>Drops one DEVICE's momentum balls across every slot
        /// (#291): the third reset site the issue named, beside the profile
        /// switch and the per-slot eviction. Both tables key on the device
        /// guid, so an unplugged pad's entries otherwise sat there until the
        /// process ended. The stale velocity itself is already neutralized by
        /// the report-gap guard on re-arrival, so this is about not retaining
        /// per-device state for hardware that is gone, which is the same
        /// hygiene every comparable runtime table keeps.</summary>
        public static void ResetTouchMomentumForDevice(string deviceGuid)
        {
            if (string.IsNullOrEmpty(deviceGuid)) return;
            foreach (var k in _touchVelocity.Keys)
                if (string.Equals(k.Device, deviceGuid, StringComparison.OrdinalIgnoreCase))
                    _touchVelocity.TryRemove(k, out _);
            foreach (var k in _stickCoast.Keys)
                if (string.Equals(k.Device, deviceGuid, StringComparison.OrdinalIgnoreCase))
                    _stickCoast.TryRemove(k, out _);
        }

        /// <summary>Takes what the reads at slot <paramref name="from"/> keep
        /// along to <paramref name="to"/>, the number their controller has from
        /// now on: the aim of a remote that sees no bar, a ball or a stick that
        /// still rolls, and the resting grip a lean or a tilt is measured from.
        /// The gyro's filters and a finger's last place start over, as they
        /// fill again within a moment. The caller holds the pass off.</summary>
        public static void MoveSlot(int from, int to)
        {
            // A forget asked for until now names a slot by its number until now.
            lock (_pollRunLock)
                while (_irForgetsPending.TryDequeue(out var forget))
                    ApplyIrForget(forget.Kind, forget.Dev, forget.Slot);
            foreach (var (key, aim) in _irHeld)
                if (key.Slot == from && _irHeld.TryRemove(key, out _))
                    _irHeld[(key.Dev, to, key.Axis)] = aim;
            foreach (var (key, smoothed) in _irEmaPrev)
                if (key.Slot == from && _irEmaPrev.TryRemove(key, out _))
                    _irEmaPrev[(key.Dev, to, key.Axis)] = smoothed;
            foreach (var (key, ball) in _touchVelocity)
                if (key.Slot == from && _touchVelocity.TryRemove(key, out _))
                    _touchVelocity[(to, key.Device, key.Pad, key.Finger)] = ball;
            foreach (var (key, ball) in _stickCoast)
                if (key.Slot == from && _stickCoast.TryRemove(key, out _))
                    _stickCoast[(to, key.Device)] = ball;
            MoveNeutrals(_gyroLeanNeutral, from, to);
            MoveNeutrals(_gyroTiltNeutral, from, to);
            MoveNeutrals(_motionLeanNeutralStatic, from, to);
        }

        /// <summary>Forgets the resting grip of every lean and tilt read at a
        /// slot whose controller is gone.</summary>
        public static void ForgetRestingGrips(int slot)
        {
            MoveNeutrals(_gyroLeanNeutral, slot, null);
            MoveNeutrals(_gyroTiltNeutral, slot, null);
            MoveNeutrals(_motionLeanNeutralStatic, slot, null);
        }

        /// <summary>Gives the resting grips of slot <paramref name="from"/> the
        /// key each has at <paramref name="to"/>
        /// (<see cref="LeanNeutralKey"/>). Null forgets them.</summary>
        private static void MoveNeutrals<TNeutral>(ConcurrentDictionary<string, TNeutral> neutrals, int from, int? to)
        {
            foreach (var (key, neutral) in neutrals)
            {
                string device = key[..key.LastIndexOf('#')];
                bool aux = key.EndsWith("|L", StringComparison.Ordinal);
                if (key == LeanNeutralKey(device, from, aux) && neutrals.TryRemove(key, out _) && to is { } slot)
                    neutrals[LeanNeutralKey(device, slot, aux)] = neutral;
            }
        }

        /// <summary>The shared coast integrator (#291), extracted verbatim
        /// from the touch ball so the stick trackball decays with the same
        /// physics: constant deceleration applied along the velocity
        /// vector, split between the axes in proportion to their share of
        /// the speed, and capped at the remaining speed so friction stops
        /// the ball rather than reversing it. Constant deceleration is what
        /// both physical-ball references model (sc-controller, DS4Windows /
        /// DS4MapperTest), and the min() cap is the single most important
        /// line: it makes the zero crossing exact instead of asymptotic, so
        /// a jitter spike stops the ball rather than reversing it.</summary>
        internal static void DecayVelocity(ref float velX, ref float velY, float decel, float dtSeconds)
        {
            if (decel <= 0f) return;
            float hyp = MathF.Sqrt(velX * velX + velY * velY);
            float ax = hyp > 0f ? decel * (Math.Abs(velX) / hyp) : decel;
            float ay = hyp > 0f ? decel * (Math.Abs(velY) / hyp) : decel;
            float dvx = Math.Min(Math.Abs(velX), ax * dtSeconds);
            float dvy = Math.Min(Math.Abs(velY), ay * dtSeconds);
            velX -= MathF.CopySign(dvx, velX);
            velY -= MathF.CopySign(dvy, velY);
        }

        // ─── Stick trackball (#291): a coast lane for the KBM mouse stick ──
        //
        // No reference project implements a stick trackball (sc-controller,
        // DS4Windows and DS4MapperTest all coast the TOUCHPAD only), so this
        // lane is a design rather than a port. What it inherits from the
        // proven pieces: the coast physics are the touch ball's exactly
        // (DecayVelocity above), the release velocity comes from recent
        // HISTORY rather than the final sample (the idea behind sc-controller's
        // mean ring, reworked: a stick's return to center passes through small
        // deflections by construction, so a mean would be diluted by the
        // snap-back; the launch takes the PEAK deflection of the last
        // 100 ms instead), and a minimum-launch gate keeps a slow guided
        // return from flinging (DS4MapperTest's min-launch idea moved into
        // deflection space: a deliberate return leaves no recent peak above
        // the gate).
        //
        // Units: velocity is mouse counts per second. The launch is
        // peak-deflection x StickCoastFullScaleCountsPerSec, which mirrors
        // the KBM virtual controller's full-scale cursor rate, so the coast
        // begins at exactly the speed the drag ended at, and the deflection
        // fed in is post-deadzone / post-curve / post-speed-knob, so every
        // upstream shaping carries into the fling.

        private sealed class StickBall
        {
            public const int RingLen = 128;

            /// <summary>The least time between two entries of the ring: the
            /// fling window over the ring's steps, so the ring always
            /// reaches back the whole window. With an entry a pass it reached
            /// back 128 ms at 1000 passes a second and 12.8 ms at 10000,
            /// where a release found only the stick's last steps toward
            /// center and launched on those.</summary>
            public const float EntrySeconds = StickFlingWindowSeconds / (RingLen - 1);

            public readonly float[] Fx = new float[RingLen];
            public readonly float[] Fy = new float[RingLen];
            /// <summary>When each entry began.</summary>
            public readonly long[] Ticks = new long[RingLen];
            public int RingNext, RingCount;
            public float VelX, VelY;          // counts/s, KBM frame (+Y = up)
            public bool WasEngaged;
            public long LastAdvanceTicks;

            /// <summary>Takes one pass's deflection. A pass that comes
            /// sooner than <see cref="EntrySeconds"/> after the newest
            /// entry began joins it, and the entry keeps the stronger of
            /// the two, which is all <see cref="PeakWithin"/> reads.</summary>
            public void Push(float fx, float fy, long ticks, long ticksPerSecond)
            {
                if (RingCount > 0 && ticksPerSecond > 0)
                {
                    int newest = (RingNext - 1 + RingLen) % RingLen;
                    if ((float)(ticks - Ticks[newest]) / ticksPerSecond < EntrySeconds)
                    {
                        if (fx * fx + fy * fy > Fx[newest] * Fx[newest] + Fy[newest] * Fy[newest])
                        {
                            Fx[newest] = fx; Fy[newest] = fy;
                        }
                        return;
                    }
                }
                Fx[RingNext] = fx; Fy[RingNext] = fy; Ticks[RingNext] = ticks;
                RingNext = (RingNext + 1) % RingLen;
                if (RingCount < RingLen) RingCount++;
            }

            /// <summary>The strongest deflection sample within the recent
            /// window, newest first. Vector magnitude decides; the sample's
            /// own components carry the direction, so a diagonal fling
            /// launches on the line the stick drew.</summary>
            public (float X, float Y) PeakWithin(long nowTicks, long ticksPerSecond, float windowSeconds)
            {
                float bx = 0f, by = 0f, best = 0f;
                for (int i = 0; i < RingCount; i++)
                {
                    int idx = (RingNext - 1 - i + RingLen * 2) % RingLen;
                    if (ticksPerSecond > 0
                        && (float)(nowTicks - Ticks[idx]) / ticksPerSecond > windowSeconds)
                        break;
                    float m = Fx[idx] * Fx[idx] + Fy[idx] * Fy[idx];
                    if (m > best) { best = m; bx = Fx[idx]; by = Fy[idx]; }
                }
                return (bx, by);
            }
        }

        private static readonly ConcurrentDictionary<(int Slot, string Device), StickBall> _stickCoast = new();

        /// <summary>Mirrors the KBM virtual controller's
        /// MouseFullScalePxPerSec (DS4Windows-scaled, 1200 px/s at full
        /// deflection), so a fling launches at the exact speed the drag was
        /// moving. If that constant ever changes, this one changes with it.</summary>
        private const float StickCoastFullScaleCountsPerSec = 1200f;

        /// <summary>Deceleration in counts per second squared at the lowest
        /// glide (0.80). 4800 stops a full-speed 1200-counts/s fling in a
        /// quarter second, the same stop-time ballpark the touch ball
        /// produces on a firm fling, and the glide knob scales it to zero
        /// at 1.00 exactly like the touch band.</summary>
        private const float StickCoastFullDecel = 4800f;

        /// <summary>How far back the launch looks for the fling's peak
        /// deflection. A release snap takes 30 to 60 ms of polls to cross
        /// center; 100 ms comfortably contains the pre-release push without
        /// reaching back into unrelated earlier motion.</summary>
        private const float StickFlingWindowSeconds = 0.10f;

        /// <summary>Peak deflection below which a release does not coast.
        /// A slow guided return to center arrives with only small
        /// deflections left inside the window, so it lands under this gate
        /// and the cursor stops where the user parked it; a real flick
        /// carries its full push through the window and clears it.</summary>
        private const float StickMinFlingDeflection = 0.25f;

        /// <summary><para>One poll of the stick trackball for a (slot,
        /// device) pass. Feed the post-deadzone deflection every poll;
        /// returns the coast's mouse counts for this poll, zero while the
        /// stick is engaged (the deflection lane owns the cursor then, and
        /// touching the stick catches a rolling ball, every reference's
        /// unconditional stop-on-contact).</para>
        /// <para>The return value is a COUNTS delta, already time-scaled,
        /// for its own exact-counts lane. It must never ride MouseDeltaX:
        /// that field is a deflection the controller re-spends through the
        /// deadzone, the curve stage and the speed knob, all of which the
        /// launch already carries.</para></summary>
        public static (float X, float Y) TickStickCoast(
            int slotIndex, string deviceGuid, float fx, float fy,
            float dtSeconds, long nowTicks, long ticksPerSecond,
            bool enabled, float glide)
        {
            var key = (slotIndex, deviceGuid ?? "");
            if (!enabled)
            {
                _stickCoast.TryRemove(key, out _);
                return (0f, 0f);
            }
            if (dtSeconds <= 0f) return (0f, 0f);
            var ball = _stickCoast.GetOrAdd(key, _ => new StickBall());
            lock (ball)
            {
                // Stale ball: the pass stopped running (layer suppression,
                // engine pause, device offline). Stop, never resume, the
                // touch ball's #291 contract.
                if (ticksPerSecond > 0 && ball.LastAdvanceTicks != 0
                    && (float)(nowTicks - ball.LastAdvanceTicks) / ticksPerSecond > TouchStaleAdvanceSeconds)
                {
                    ball.RingCount = 0; ball.RingNext = 0;
                    ball.VelX = ball.VelY = 0f;
                    ball.WasEngaged = false;
                }
                ball.LastAdvanceTicks = nowTicks;

                bool engaged = fx != 0f || fy != 0f;
                if (engaged)
                {
                    ball.VelX = ball.VelY = 0f;
                    ball.Push(fx, fy, nowTicks, ticksPerSecond);
                    ball.WasEngaged = true;
                    return (0f, 0f);
                }

                if (ball.WasEngaged)
                {
                    // Release edge: launch on the recent peak, or not at all.
                    ball.WasEngaged = false;
                    var (pfx, pfy) = ball.PeakWithin(nowTicks, ticksPerSecond, StickFlingWindowSeconds);
                    ball.RingCount = 0; ball.RingNext = 0;
                    float mag = MathF.Sqrt(pfx * pfx + pfy * pfy);
                    if (mag >= StickMinFlingDeflection)
                    {
                        ball.VelX = pfx * StickCoastFullScaleCountsPerSec;
                        ball.VelY = pfy * StickCoastFullScaleCountsPerSec;
                    }
                }

                if (ball.VelX == 0f && ball.VelY == 0f) return (0f, 0f);

                float g = Math.Clamp(glide, 0.80f, 1.00f);
                DecayVelocity(ref ball.VelX, ref ball.VelY,
                    StickCoastFullDecel * ((1.00f - g) / 0.20f), dtSeconds);
                if (ball.VelX == 0f && ball.VelY == 0f) return (0f, 0f);
                return (ball.VelX * dtSeconds, ball.VelY * dtSeconds);
            }
        }

        /// <summary>Set while a mouse target's deflection lane is combined, so
        /// touchpad delta sources contribute ZERO there and are counted once
        /// on the rate lane. Touchpad-to-stick rows read the ABSOLUTE variant
        /// and never reach this branch at all.</summary>
        [ThreadStatic] private static bool _suppressTouchForMouseLane;

        /// <summary><para>Counts one pad-width of travel is worth.</para>
        /// <para>Half the old lane's nominal product. That lane scaled a
        /// per-poll delta by <see cref="TouchpadDeltaScale"/> into a
        /// [-1..+1] deflection the KBM controller spent at 15 px, so a
        /// full-width sweep in one report was nominally worth 128 * 15. It
        /// never actually paid that out: the clamp and the per-poll ceiling
        /// swallowed most of it, so the effective sensitivity was far below
        /// the arithmetic. Carrying the nominal figure onto a lane with
        /// neither limit made the cursor about twice as fast as it had been,
        /// and 1.0 on the slider read as roughly the old 0.5. Halved so the
        /// slider means what it says again.</para></summary>
        private const float TouchCountsPerPadWidth = TouchpadDeltaScale * 7.5f;

        /// <summary>CEILING on how long a velocity keeps driving the
        /// cursor after the last position change. The effective hold is
        /// adaptive (#291 backward-creep fix): about 1.5x the pad's own
        /// measured report cadence, floored at 4 ms, capped here. The old
        /// fixed 25 ms bridged a 4 ms DualSense gap with 21 ms to spare,
        /// and that spare was spent on the settle: a stopping fingertip
        /// emits a few tiny backward deltas as it relaxes, and each one
        /// held a backward velocity on the cursor for up to 25 ms, the
        /// observed few-pixel reverse step at the end of a drag. Bridging
        /// only until the next report is overdue keeps the stutter fix and
        /// shrinks the stale spend about fourfold.</summary>
        private const float TouchVelocityHoldSeconds = 0.025f;

        /// <summary>Floor on the adaptive hold, so a burst of back-to-back
        /// reports cannot shrink the bridge below one real gap.</summary>
        private const float TouchVelocityHoldFloorSeconds = 0.004f;

        /// <summary><para>Below this lift speed the ball does not roll at
        /// all. sc-controller calls it MIN_LIFT_VELOCITY and ships 0.2 rad/s
        /// against a pad that spans 40 degrees (0.698 rad) end to end, so in
        /// pad widths per second that is 0.2 / 0.698.</para>
        /// <para>Without it, setting a finger down and lifting it flings the
        /// cursor on whatever residue the last sample held.</para></summary>
        private const float TouchMinLiftVelocity = 0.286f;

        /// <summary><para>Friction as a constant DECELERATION in pad widths
        /// per second squared, at the lowest glide setting.</para>
        /// <para>A real ball loses a fixed amount of speed per unit time and
        /// therefore stops, cleanly, at a predictable moment. Exponential
        /// decay never quite arrives: it trails off asymptotically, which is
        /// the long mushy tail the first cut had. sc-controller models the
        /// ball properly (moment of inertia of a solid sphere,
        /// I = 2*m*r^2/5, giving a = r*friction/I) and its defaults work out
        /// to 15.6 rad/s^2, which over that same 0.698 rad pad is 22.4 pad
        /// widths per second squared. The constant is twice that, so the
        /// default glide of 0.90, half friction, slows the ball at
        /// sc-controller's 22.4. The glide knob scales this to zero at 1.00,
        /// where the ball becomes frictionless.</para></summary>
        private const float TouchFrictionAtMinGlide = 44.8f;

        /// <summary>Clamp on the measured inter-report interval, so a stall
        /// (a dropped report, a debugger break) cannot divide a delta by a
        /// near-zero or enormous interval into a spike or a crawl.</summary>
        private const float TouchMinReportSeconds = 0.002f;
        private const float TouchMaxReportSeconds = 0.030f;

        /// <summary>A ball not advanced for this long stops and re-seeds
        /// rather than resuming (#291). The poll loop advances every ball it
        /// reads about once per millisecond, so a real gap here means the
        /// ball's row was suppressed, its source postponed, or its device
        /// offline, and none of those may freeze a coast for later. Short
        /// enough to catch any human-scale suppression, long enough that a
        /// scheduler hiccup cannot kill a live coast.</summary>
        private const float TouchStaleAdvanceSeconds = 0.1f;

        /// <summary>Stacking mode's built-in launch ceiling in pad widths
        /// per second, applied only when the user's Max Fling Speed is off
        /// (#291). A quick flick measures around 25 pad widths per second
        /// (a tenth of the pad crossed inside one 4 ms report), so the
        /// ceiling sits above any single fling and exists purely so
        /// stacked swipes cannot integrate without bound.</summary>
        private const float TouchStackingSafetyCeiling = 60f;

        /// <summary><para>Touchpad motion as MOUSE COUNTS for one poll,
        /// bridged across the gap between device reports.</para>
        /// <para>The deflection lane recomputed its delta ONCE PER POLL from
        /// a position that only changes when a report arrives. A DualSense
        /// pad reports near 250 Hz against the default 1000 Hz poll, so three polls in
        /// four saw no change and produced zero while the fourth carried the
        /// whole movement. That burst was then clamped to +/-1 (any delta
        /// past 1/128 of the pad saturated) and spent at the KBM
        /// controller's fixed 15 px per poll, so even the poll holding the
        /// motion could not deliver it. Quantized, clipped, and rationed.
        /// </para>
        /// <para>DS4Windows never has this problem because it is event
        /// driven: TouchesMoved runs on the report itself and uses the
        /// device's own DeltaX (MouseCursor.cs). A poll loop cannot borrow
        /// that, so it does the equivalent: each report becomes a VELOCITY,
        /// spent every poll until the next report refreshes it. The cursor
        /// moves every poll instead of every fourth, which is the difference
        /// being felt against Steam, reWASD and lizard mode.</para></summary>
        public static (float X, float Y) ReadTouchpadMouseCounts(
            CustomInputState state, MappingSource src, int slotIndex,
            string deviceGuid, float dtSeconds, bool forX, long nowTicks, long ticksPerSecond)
        {
            if (state == null || src == null || dtSeconds <= 0f) return (0f, 0f);
            if (!TryParseTouchpadAxis(CanonicalDescriptor(src.Descriptor),
                    out int padIdx, out int fingerIdx, out int axisOffset, out int half))
                return (0f, 0f);
            if (axisOffset != 0 && axisOffset != 1) return (0f, 0f);   // pressure is not motion

            var pad = GetTouchpad(state, padIdx);
            if (pad?.FingerDown == null || fingerIdx < 0 || fingerIdx >= pad.FingerDown.Length)
                return (0f, 0f);
            // A windowed source only answers while the finger is inside its
            // window, the per-sample gate the relative-delta contract states
            // and the axis lane already applies. The window was parsed and
            // thrown away here, so a row authored as "X Left" drove the
            // cursor from anywhere on the pad and the half the user picked
            // in the picker did nothing at all.
            if (!FingerInTouchpadWindowForAxis(pad, fingerIdx, half, axisOffset))
                return (0f, 0f);

            string dev = EffectiveDeviceGuid(src, deviceGuid);
            var key = (slotIndex, dev ?? "", padIdx, fingerIdx);
            var tp = TouchpadMouseSettingsProvider?.Invoke(slotIndex, dev, padIdx);

            if (!_touchVelocity.TryGetValue(key, out var ball))
            {
                if (!pad.FingerDown[fingerIdx]) return (0f, 0f);
                ball = new TouchBall
                {
                    LastRawX = pad.FingerX[fingerIdx],
                    LastRawY = pad.FingerY[fingerIdx],
                    LastReportTicks = nowTicks,
                    LastAdvanceTicks = nowTicks,
                    WasDown = true,
                };
                _touchVelocity[key] = ball;
                return (0f, 0f);   // contact alone is not motion
            }

            // The two mouse axes are separate calls inside ONE poll. Advance
            // on the first and serve the second from what that produced, or
            // the ball integrates twice per tick and runs at double speed.
            lock (ball)
            {
                if (ball.FrameSeq != _pollFrameSeq)
                {
                    ball.FrameSeq = _pollFrameSeq;
                    AdvanceTouchBall(ball, pad, fingerIdx, tp, dtSeconds, nowTicks, ticksPerSecond);
                }
                // The SOURCE picks which component to read and the target
                // row picks where it lands. Reading by the target alone
                // meant a "Finger N Y" source bound to Mouse X quietly
                // delivered X, so the axis the user chose was ignored and
                // the row looked like it worked.
                //
                // The row's own Sensitivity applies here rather than inside
                // the ball, because the ball integrates once per poll for
                // whichever row reached it first. Folding a row's scale into
                // that shared step handed the first row's sensitivity to
                // both axes and left the other row's inert. At the default
                // scale of 1 this is the identity, so nothing moves for a
                // row that never set it.
                float v = axisOffset == 0 ? ball.FrameCountsX : ball.FrameCountsY;
                v *= PerSourceSensitivity(src);
                // The row's own direction, as EvaluateForBipolarAxisTarget
                // turns every other source and ReadGyroMouseCounts the gyro.
                if (InvertConsumedByHalfAxisRead(src) ? src.InvertOutput : src.Invert) v = -v;
                return forX ? (v, 0f) : (0f, v);
            }
        }

        /// <summary><para>One tick of the ball, both axes together.</para>
        /// <para>Follows the algorithm of sc-controller's BallModifier, the
        /// open implementation of the Steam Controller's own trackball.
        /// sc-controller is GPL-2.0 and was read for the algorithm only, and
        /// the C# here is original to PadForge. Three things the algorithm
        /// does that a single-delta model does not.</para>
        /// <para>The release velocity is the MEAN of the last ten samples,
        /// not the last one. A finger never leaves the pad cleanly: the final
        /// report or two are slow and often point somewhere else, so taking
        /// the last delta alone lets one stray sample steer the whole fling.
        /// Averaging the recent stretch is what makes a flick go where the
        /// hand was actually going.</para>
        /// <para>Friction is a constant DECELERATION applied along the
        /// velocity vector, not an exponential decay. A real ball sheds a
        /// fixed amount of speed per unit time and therefore stops, at a
        /// predictable moment. Exponential decay only ever approaches zero,
        /// which is the long mushy tail. The deceleration is split between
        /// the axes in proportion to their share of the speed, and capped so
        /// it can never push a component past zero into reverse.</para>
        /// <para>And a lift slower than MIN_LIFT_VELOCITY does not roll at
        /// all, so setting a finger down and picking it up cannot fling the
        /// cursor on whatever residue the last sample held.</para></summary>
        private static void AdvanceTouchBall(
            TouchBall ball, TouchpadInputState pad, int fingerIdx,
            PadForge.Engine.Touchpad.TouchpadGestureSettings tp,
            float dtSeconds, long nowTicks, long ticksPerSecond)
        {
            ball.FrameCountsX = 0f;
            ball.FrameCountsY = 0f;
            bool down = pad.FingerDown[fingerIdx];

            // Stale ball (#291 defect fix): the advance stopped for longer
            // than any live poll gap, so the row was suppressed, the source
            // postponed, or the device offline. A coast must STOP there, not
            // freeze for later, and a finger that stayed down through the
            // gap must not read the whole gap as one delta. Zero the
            // velocity, drop the history, and re-seed the position so the
            // resume is indistinguishable from a fresh contact.
            if (ticksPerSecond > 0 && ball.LastAdvanceTicks != 0
                && (float)(nowTicks - ball.LastAdvanceTicks) / ticksPerSecond > TouchStaleAdvanceSeconds)
            {
                ball.ClearSamples();
                ball.VelX = ball.VelY = 0f;
                ball.CarryVelX = ball.CarryVelY = 0f;
                if (down)
                {
                    ball.LastRawX = pad.FingerX[fingerIdx];
                    ball.LastRawY = pad.FingerY[fingerIdx];
                    ball.LastReportTicks = nowTicks;
                }
                ball.WasDown = down;
                ball.LastAdvanceTicks = nowTicks;
                return;
            }
            ball.LastAdvanceTicks = nowTicks;

            if (down)
            {
                float rawX = pad.FingerX[fingerIdx];
                float rawY = pad.FingerY[fingerIdx];

                if (!ball.WasDown)
                {
                    // Down edge onto a coasting ball. Catching it stops it,
                    // and its stored position is from the last lift, so the
                    // gap to where the finger landed is not motion. With
                    // stacking on (#291), the catch PAUSES the roll instead:
                    // the held speed re-joins the next fling at release, and
                    // a slow or still lift still zeroes everything, which is
                    // what keeps tap-to-stop working in stacking mode too.
                    ball.ClearSamples();
                    if (tp?.MouseMomentumStacking == true)
                    {
                        ball.CarryVelX += ball.VelX;
                        ball.CarryVelY += ball.VelY;
                    }
                    else
                        ball.CarryVelX = ball.CarryVelY = 0f;
                    ball.VelX = ball.VelY = 0f;
                    ball.LastRawX = rawX; ball.LastRawY = rawY;
                    ball.LastReportTicks = nowTicks;
                    ball.WasDown = true;
                    return;
                }

                if (rawX != ball.LastRawX || rawY != ball.LastRawY)
                {
                    float interval = ticksPerSecond > 0
                        ? (float)(nowTicks - ball.LastReportTicks) / ticksPerSecond
                        : TouchMinReportSeconds;
                    interval = Math.Clamp(interval, TouchMinReportSeconds, TouchMaxReportSeconds);
                    ball.ReportIntervalEma = ball.ReportIntervalEma <= 0f
                        ? interval
                        : 0.7f * ball.ReportIntervalEma + 0.3f * interval;
                    ball.PushSample((rawX - ball.LastRawX) / interval,
                                    (rawY - ball.LastRawY) / interval);
                    ball.LastRawX = rawX; ball.LastRawY = rawY;
                    ball.LastReportTicks = nowTicks;
                    var mean = ball.MeanVelocity();
                    ball.VelX = mean.X; ball.VelY = mean.Y;
                }
                else if (ticksPerSecond > 0)
                {
                    // The backward-creep fix, third and final shape (#291,
                    // owner field-tested each round). The objectionable
                    // artifact was JITTER-SCALE velocity being spent long
                    // after the pad went quiet: a settling fingertip's
                    // last few tiny deltas held a small (often backward)
                    // velocity on the cursor for the full window. Real
                    // motion must keep the full 25 ms bridge: report
                    // timing is bursty (Bluetooth bundles reports, so
                    // legitimate gaps run 8-12 ms), and the two earlier
                    // cuts that shortened the window for everything
                    // first killed flings outright, then chopped the drag
                    // tail. So the window is SPEED-gated: at or above the
                    // lift-gate scale the spend bridges the full ceiling,
                    // exactly the shipped-for-months behavior, and only
                    // jitter-scale velocity (which is what the creep is,
                    // by definition: a few pixels over a whole window)
                    // stops after ~1.5 report gaps.
                    float sinceReport = (float)(nowTicks - ball.LastReportTicks) / ticksPerSecond;
                    float speed = MathF.Sqrt(ball.VelX * ball.VelX + ball.VelY * ball.VelY);
                    float hold = speed >= TouchMinLiftVelocity
                        ? TouchVelocityHoldSeconds
                        : (ball.ReportIntervalEma > 0f
                            ? Math.Clamp(ball.ReportIntervalEma * 1.5f,
                                TouchVelocityHoldFloorSeconds, TouchVelocityHoldSeconds)
                            : TouchVelocityHoldSeconds);
                    if (sinceReport > hold)
                    {
                        ball.VelX = ball.VelY = 0f;
                        // Past the ceiling the finger is genuinely resting:
                        // drop the history too, so a pause before lifting
                        // cannot fling stale samples.
                        if (sinceReport > TouchVelocityHoldSeconds)
                            ball.ClearSamples();
                    }
                }

                EmitBallCounts(ball, tp, dtSeconds);
                return;
            }

            // ── finger is off the pad ──────────────────────────────────
            if (ball.WasDown)
            {
                ball.WasDown = false;
                var mean = ball.MeanVelocity();
                ball.VelX = mean.X; ball.VelY = mean.Y;
                ball.ClearSamples();

                // The lift gate, exposed (#291): the field defaults to the
                // old hardcoded sc-controller value, so an untouched
                // profile flings exactly as before.
                float gate = tp != null
                    ? Math.Clamp(tp.MouseMomentumMinLift, 0f, 2f)
                    : TouchMinLiftVelocity;
                float lift = MathF.Sqrt(ball.VelX * ball.VelX + ball.VelY * ball.VelY);
                if (tp?.MouseMomentum != true || lift < gate)
                {
                    // A below-gate lift is a deliberate stop: it kills the
                    // stacked carry too, in every mode.
                    ball.VelX = ball.VelY = 0f;
                    ball.CarryVelX = ball.CarryVelY = 0f;
                    return;
                }

                // Fling gain scales the LAUNCH only (drag feel is the
                // sensitivity sliders' job), then the stacked carry joins,
                // then the ceiling caps the sum.
                float gain = Math.Clamp(tp.MouseMomentumFlingGain, 0.1f, 5f);
                ball.VelX = ball.VelX * gain + ball.CarryVelX;
                ball.VelY = ball.VelY * gain + ball.CarryVelY;
                ball.CarryVelX = ball.CarryVelY = 0f;

                // Max fling speed (#291): the user's cap when set; stacking
                // without a cap gets the built-in ceiling, because stacked
                // swipes would otherwise integrate without bound.
                float max = tp.MouseMomentumMaxSpeed > 0f
                    ? Math.Min(tp.MouseMomentumMaxSpeed, 50f)
                    : (tp.MouseMomentumStacking ? TouchStackingSafetyCeiling : 0f);
                if (max > 0f)
                {
                    float speed = MathF.Sqrt(ball.VelX * ball.VelX + ball.VelY * ball.VelY);
                    if (speed > max)
                    {
                        float k = max / speed;
                        ball.VelX *= k; ball.VelY *= k;
                    }
                }
            }

            if (tp?.MouseMomentum != true || (ball.VelX == 0f && ball.VelY == 0f)) return;

            // Constant deceleration along the velocity vector. Glide 1.00 is
            // frictionless; 0.80 is the full rate.
            float glide = Math.Clamp(tp.MouseMomentumDecay, 0.80f, 1.00f);
            float decel = TouchFrictionAtMinGlide * ((1.00f - glide) / 0.20f);
            DecayVelocity(ref ball.VelX, ref ball.VelY, decel, dtSeconds);

            if (ball.VelX == 0f && ball.VelY == 0f) return;
            EmitBallCounts(ball, tp, dtSeconds);
        }

        /// <summary>Velocity to mouse counts: sensitivity, invert, and the
        /// jitter bend, shared by the finger-down path and the coast so both
        /// feel identical.</summary>
        private static void EmitBallCounts(
            TouchBall ball, PadForge.Engine.Touchpad.TouchpadGestureSettings tp,
            float dtSeconds)
        {
            // Pad-level scales only. The ball is shared by both mouse axes
            // and integrates once per poll, so anything belonging to ONE
            // mapping row is applied by that row at its own read instead.
            float sx = tp?.MouseSensitivityX ?? 1f;
            float sy = tp?.MouseSensitivityY ?? 1f;

            // Worked out for one reference pass and stretched to this one at
            // the end. The Simple gain and the jitter bend both read how far
            // the finger goes in a pass, so on the pass's own length the same
            // movement went a different way at each polling rate.
            const float pass = (float)ReferencePassSeconds;
            float cx = ball.VelX * pass * TouchCountsPerPadWidth * sx;
            float cy = ball.VelY * pass * TouchCountsPerPadWidth * sy;

            // Rate-dependent gain, before the jitter bend so the bend still
            // judges the tremor band on its own scale.
            //
            // Measured on the pass's normalized displacement (on the scale
            // the axis lane accelerates) rather than on counts,
            // which are unbounded and would make the gain depend on
            // sensitivity. Isotropic on the VECTOR speed, not per axis: a
            // diagonal drag must not gain more on one axis and bend the
            // pointer off the line the thumb drew.
            //
            // This lane previously ignored acceleration entirely. Steam
            // configs carry it on exactly these rows (a touchpad finger
            // driving Mouse X/Y), and the per-source ParamAccel that used to
            // hold the imported value never reached here, so an imported
            // "mouse acceleration" was silently dropped on the cursor lane
            // while applying on the axis lane. One setting, one behavior, both
            // lanes.
            // Isotropic on the VECTOR speed in both profiles, not per axis: a
            // diagonal drag must not gain more on one axis and bend the
            // pointer off the line the thumb drew.
            float vx = ball.VelX, vy = ball.VelY;
            float padSpeed = (float)Math.Sqrt(vx * vx + vy * vy);   // pad widths/sec

            if (string.Equals(tp?.PointerResponse, "Trackpad", StringComparison.Ordinal))
            {
                float gain = TrackpadPointerGain(
                    padSpeed, tp.TrackpadThresholdMmPerSec, tp.TrackpadPadWidthMm);
                cx *= gain;
                cy *= gain;
            }
            else
            {
                // Simple, and the fallback for an absent or unrecognized value:
                // this string round-trips through XML a user can hand-edit, so
                // anything unknown must read as the default rather than
                // throwing or silently picking the other profile. With
                // acceleration at its 0 default this branch is the identity,
                // which is why Simple is safe as the default.
                //
                // Measured on the pass's normalized displacement rather than
                // on counts, which are unbounded and would make the gain depend
                // on sensitivity. On the axis lane's scale, 1/128 of the pad
                // in a pass is 1 and nothing counts as more. A value from
                // before that scale (AccelerationSchema 0) counts in pad
                // widths, 128 times less, and goes on doing so, so the pointer
                // of a saved setup moves as it did.
                float accel = tp?.MouseAcceleration ?? 0f;
                if (accel > 0f)
                {
                    float way = padSpeed * pass;
                    if (tp.AccelerationSchema > 0) way = Math.Min(1f, way * TouchpadDeltaScale);
                    float gain = 1f + accel * way;
                    cx *= gain;
                    cy *= gain;
                }
            }

            // Bends the tremor band down a curve rather than cutting it, so a
            // resting hand stops shivering the cursor while fine movement
            // stays continuous. A dead zone would delete it outright.
            if (tp?.MouseJitterReduction != false)
            {
                cx = ApplyGyroJitterCompensation(cx);
                cy = ApplyGyroJitterCompensation(cy);
            }

            if (tp?.MouseInvertX == true) cx = -cx;
            if (tp?.MouseInvertY == true) cy = -cy;
            float passes = dtSeconds / pass;
            ball.FrameCountsX = cx * passes;
            ball.FrameCountsY = cy * passes;
        }


        /// <summary>Scopes <see cref="_suppressTouchForMouseLane"/>.</summary>
        public readonly struct TouchMouseLaneScope : IDisposable
        {
            private readonly bool _prev;
            public TouchMouseLaneScope(bool suppress)
            { _prev = _suppressTouchForMouseLane; _suppressTouchForMouseLane = suppress; }
            public void Dispose() => _suppressTouchForMouseLane = _prev;
        }

        // ─────────────────────────────────────────────
        //  Gyro → mouse: a RATE, not a deflection (#79)
        // ─────────────────────────────────────────────

        /// <summary>Set while the mouse target's deflection lane is being
        /// combined, so gyro sources contribute ZERO there and are counted
        /// once, on the rate lane. Gyro still reads normally for every other
        /// target: a Gyro-to-right-stick row is unaffected.</summary>
        [ThreadStatic] private static bool _suppressGyroForMouseLane;

        /// <summary>Scopes <see cref="_suppressGyroForMouseLane"/> around one
        /// combine. Thread-static because slots may evaluate concurrently.</summary>
        public readonly struct GyroMouseLaneScope : IDisposable
        {
            private readonly bool _prev;
            public GyroMouseLaneScope(bool suppress)
            { _prev = _suppressGyroForMouseLane; _suppressGyroForMouseLane = suppress; }
            public void Dispose() => _suppressGyroForMouseLane = _prev;
        }

        /// <summary>Mouse counts one unit of normalized deflection was worth
        /// on the old lane: the KBM controller's per-poll spend at full
        /// scale. Keeps the rate lane calibrated to the feel users already
        /// tuned.</summary>
        private const float GyroCountsPerUnitAxis = 15.0f;

        /// <summary>The poll interval the old fixed per-poll spend silently
        /// assumed. The polling rate defaults to 1000 Hz, so dividing by
        /// this leaves the default cadence bit-identical and corrects every
        /// other one.</summary>
        private const float GyroNominalPollSeconds = 0.001f;

        /// <summary>The mouse counts of a pass of <paramref name="dtSeconds"/>
        /// at a normalized rate of 1, a gyro's turn of 500 degrees a
        /// second.</summary>
        public static float MouseCountsPerUnit(float dtSeconds)
            => GyroCountsPerUnitAxis * (dtSeconds / GyroNominalPollSeconds);

        /// <summary>Jitter compensation on the curve DS4Windows uses
        /// (MouseCursor.cs, jitterCompensation): below the threshold the
        /// magnitude is bent by pow(x/t, 1.408)*t, which suppresses hand
        /// tremor WITHOUT the discontinuity a deadzone cut leaves. Applied
        /// per axis against that axis's share of the motion vector.</summary>
        private const float GyroJitterThreshold = 0.26f;
        private const float GyroJitterExponent = 1.408f;

        /// <summary><para>Gyro rotation as MOUSE COUNTS for one poll: the
        /// rate-to-counts read the mouse lane needs, instead of the
        /// normalized deflection every other target takes.</para>
        /// <para>Riding the [-1..+1] axis to the mouse broke gyro aim two
        /// ways. It SATURATED, because <see cref="GyroScale"/> puts full
        /// scale at 500 deg/s and the axis clamps there while an ordinary
        /// aiming flick is 300-800 deg/s and a fast one passes 1500, so past
        /// the ceiling the hand kept turning and the cursor did not. And it
        /// was CADENCE-COUPLED, because the KBM controller spends a fixed
        /// 15 px per poll at full deflection, so the same wrist motion
        /// traveled sixteen times as far at a 1 ms poll interval as at
        /// 16 ms.</para>
        /// <para>Both references this feature was built against do neither.
        /// DS4Windows, named in issue #79 as the thing to match, multiplies
        /// the RAW gyro value by elapsed time with no full-scale and no
        /// clamp (MouseCursor.cs sixaxisMoved). JoyShockMapper does the same
        /// through REAL_WORLD_CALIBRATION and deltaTime (main.cpp:1124). Both
        /// then carry the sub-count remainder. Flick stick already
        /// established the shape inside PadForge: it reports exact counts on
        /// its own lane because "its output is calibrated counts, not a
        /// [-1..+1] deflection". Gyro is the same kind of signal.</para>
        /// <para>Calibrated to be INDISTINGUISHABLE from the old path below
        /// the old ceiling at the default 1 ms poll, so tuned profiles keep
        /// their feel and get back the motion they were losing at both ends:
        /// the clamp at the top, the sub-count floor at the bottom.</para>
        /// </summary>
        public static (float X, float Y) ReadGyroMouseCounts(
            CustomInputState state, MappingSource src, int slotIndex,
            string deviceGuid, float dtSeconds, bool forX)
        {
            if (state == null || src == null) return (0f, 0f);
            var s = src.Descriptor;
            if (string.IsNullOrEmpty(s) || !s.StartsWith("Gyro ", StringComparison.Ordinal)) return (0f, 0f);
            if (IsGravityTiltFamilyDescriptor(s)) return (0f, 0f);   // POSITION reads, not rates

            // Read WITHOUT the mouse-lane suppression, which exists to keep
            // the deflection combine from counting the same source twice.
            using (new GyroMouseLaneScope(false))
            {
                float tunedRate = ReadTunedGyroRate(state, src, slotIndex, deviceGuid, out int gyroAxis, out var tuning);
                if (gyroAxis < 0) return (0f, 0f);

                // The same shaping chain, in the same order as the axis path.
                // The curve and acceleration are defined over the normalized
                // magnitude, so they still read it in those units. The clamp
                // the axis path applies next is exactly what is dropped.
                float v = tunedRate * GyroScale;
                v = ApplyOutputCurve(v, tuning.OutputCurve);
                v = ApplyGyroAcceleration(v, tuning.Acceleration);
                // The row's own on the same curve. ApplyPerSourceAccel would
                // bring the clamp back.
                v = ApplyGyroAcceleration(v, (float)src.ParamAccel);
                v = ApplyCurveRangeShaping(v, src, endless: true);

                float counts = v * GyroCountsPerUnitAxis
                               * (dtSeconds / GyroNominalPollSeconds);
                if (counts == 0f) return (0f, 0f);

                // The row's own direction, as EvaluateForBipolarAxisTarget
                // turns every other source: a half read spends Invert on
                // choosing the half and carries its flip in InvertOutput.
                if (InvertConsumedByHalfAxisRead(src) ? src.InvertOutput : src.Invert) counts = -counts;

                // The shaped counts pass through directly (#324). This lane
                // used to add a hidden jitter curve plus a 0.2-count nudge
                // per poll, invisible to every Gyro group setting. The nudge
                // existed to stop small rotations "dying in the sub-count
                // remainder", which was actually the KBM accumulator's
                // reversal-check sign bug, and its per-poll dose at 1000 Hz
                // was several times DS4Windows' per-report calibration, so
                // once accumulation worked it turned a resting pad's sensor
                // noise into real cursor drift (measured by the reporter at
                // deadzones below 0.3). Tremor shaping belongs to the
                // VISIBLE dual-threshold smoothing; the jitter curve stays
                // only where it is a user setting (the touchpad pointer's
                // MouseJitterReduction).
                return forX ? (counts, 0f) : (0f, counts);
            }
        }

        /// <summary>DS4Windows' jitter curve on one axis. Above the
        /// threshold the value passes through untouched, so only the tremor
        /// band is shaped and fast motion stays exactly linear.</summary>
        private static float ApplyGyroJitterCompensation(float counts)
        {
            float abs = Math.Abs(counts);
            if (abs <= 0f || abs > GyroJitterThreshold) return counts;
            return MathF.Sign(counts)
                   * MathF.Pow(abs / GyroJitterThreshold, GyroJitterExponent)
                   * GyroJitterThreshold;
        }

        public static float EvaluateForBipolarAxisTarget(
            CustomInputState state, MappingSource src, int slotIndex = -1,
            bool relativeTouchpad = false, string evaluatedDeviceGuid = null)
        {
            if (state == null || src == null) return 0f;
            if (TravelPosition(state, src, slotIndex, evaluatedDeviceGuid) is double travel)
                return MouseTravelAsBipolar(travel, src);
            using var placement = ReadingDevice(src, evaluatedDeviceGuid);

            float raw = ReadAsBipolar(state, src, slotIndex, relativeTouchpad,
                EffectiveDeviceGuid(src, evaluatedDeviceGuid));
            // HalfAxis on a centered Axis source consumes Invert inside the
            // read as the half selector (lower half instead of upper),
            // mirroring the bool path, so the same row selects the same
            // physical motion whether it feeds a button or an axis target.
            // Negating on top would double-apply the flag. Such a source
            // carries its output flip in InvertOutput instead, which is how it
            // can select a half AND still invert.
            if (InvertConsumedByHalfAxisRead(src)) return src.InvertOutput ? -raw : raw;
            return src.Invert ? -raw : raw;
        }

        /// <summary>Evaluates a source for a unipolar trigger target.
        /// Returns a float in [0, +1]. Bipolar axes contribute their
        /// absolute value; buttons map to 0/1; HalfAxis still respects
        /// the active half.</summary>
        public static float EvaluateForTriggerTarget(
            CustomInputState state, MappingSource src, int slotIndex = -1,
            string evaluatedDeviceGuid = null)
        {
            if (state == null || src == null) return 0f;
            if (TravelPosition(state, src, slotIndex, evaluatedDeviceGuid) is double travel)
                return MouseTravelAsTrigger(travel, src);
            using var placement = ReadingDevice(src, evaluatedDeviceGuid);

            float raw = ReadAsUnipolar(state, src, slotIndex,
                EffectiveDeviceGuid(src, evaluatedDeviceGuid));
            // Mouse Motion internalizes Invert (issue #154): with HalfAxis it
            // picks which direction pulls the trigger; 1-v on a velocity would
            // read "full pull while still", which is never wanted.
            if ((src.Descriptor ?? "").StartsWith("Mouse Motion ", StringComparison.Ordinal)) return raw;
            // Inbound rumble (#236) is an event magnitude with the same
            // shape: 1-v would read "full pull while the game is quiet".
            if (IsRumbleDescriptor(src.Descriptor ?? "")) return raw;
            // So is the shake envelope: 1-v would hold the trigger down
            // whenever the pad is still.
            if (IsMotionShakeDescriptor(src.Descriptor) || IsMotionShakeAuxDescriptor(src.Descriptor)) return raw;
            // Under HalfAxis the "Motion Lean" pair's read spends Invert on
            // the tilt direction, as the gravity-lean pair's does. That pair
            // answers through the predicate below. This one stays out of it
            // because its axis read (TickMotionLean) keeps Invert as an
            // output flip, so the predicate's InvertOutput card would do
            // nothing for it.
            if (src.HalfAxis && (IsMotionLeanDescriptor(src.Descriptor) || IsMotionLeanAuxDescriptor(src.Descriptor))) return raw;
            // HalfAxis on a centered Axis source likewise internalizes
            // Invert as the half selector (lower half pulls the trigger).
            // 1-raw on top would read full-pressed at rest.
            if (InvertConsumedByHalfAxisRead(src)) return raw;
            return src.Invert ? 1f - raw : raw;
        }

        /// <summary>True when the analog reads consume the source's Invert
        /// flag internally as half-SELECTION (HalfAxis on a centered "Axis N"
        /// descriptor picks upper vs lower half, mirroring
        /// ReadButtonLikeBool), so the evaluators must not also apply their
        /// output-side Invert transform. Same internalized-Invert shape as
        /// the Mouse Motion family (issue #154).
        ///
        /// <para>Public because it is the ONE definition of "Invert is spoken
        /// for on this source". Any producer that wants an output flip must ask
        /// here first and write <see cref="MappingSource.InvertOutput"/> when
        /// this returns true, rather than assigning Invert and silently
        /// destroying the half selection. A second copy of this predicate
        /// living in a caller is how the two roles drift apart again.</para></summary>
        public static bool InvertConsumedByHalfAxisRead(MappingSource src)
        {
            if (!src.HalfAxis) return false;
            string s = CanonicalDescriptor(src.Descriptor);
            // Mouse Motion's bipolar read consumes Invert the same way when
            // HalfAxis is set (the read selects the direction); the trigger
            // evaluator already exempts the family unconditionally.
            // The stick ring (v17) consumes Invert as its inner/outer
            // selector. Its scalar reads return the unsigned deflection
            // magnitude either way, so no output flip may ride the flag.
            // The gravity-lean pair (v26) consumes Invert as its wedge
            // direction selector, the Mouse Motion shape.
            // Mouse Travel (#600) is a position and takes the gravity-lean
            // pair's grammar: under Half, Invert picks the side.
            return s.StartsWith("Axis ", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("Mouse Motion ", StringComparison.Ordinal)
                || IsStickRingDescriptor(s)
                || IsGravityTiltFamilyDescriptor(s)
                || IsMouseTravelDescriptor(s);
        }

        /// <summary>Evaluates a source for a POV-direction target
        /// (DPadUp/Down/Left/Right). Same shape as button-target with
        /// PovDirection sources matching the descriptor's direction.</summary>
        public static bool EvaluateForPovDirectionTarget(
            CustomInputState state, MappingSource src, int globalThresholdPercent, int slotIndex = -1,
            string evaluatedDeviceGuid = null)
        {
            // POV-direction targets are bool; reuse the button path (which
            // already special-cases POV-direction sources via the parser).
            return EvaluateForButtonTarget(state, src, globalThresholdPercent, slotIndex, evaluatedDeviceGuid);
        }

        /// <summary>Device attribution for the per-(device, slot) readers.
        /// An empty <see cref="MappingSource.DeviceGuid"/> is a legal
        /// "any device" source (legacy hydration leaves it empty and the
        /// row eval matches every device), so keying tuning / debounce /
        /// EMA state off the bare src.DeviceGuid dropped per-device tuning
        /// and merged cache state across devices. Callers that know which
        /// device's state they are evaluating pass it as
        /// <c>evaluatedDeviceGuid</c>; non-empty source guids win so
        /// device-pinned rows behave exactly as before.</summary>
        internal static string EffectiveDeviceGuid(MappingSource src, string evaluatedDeviceGuid)
            => string.IsNullOrEmpty(src?.DeviceGuid) ? evaluatedDeviceGuid : src.DeviceGuid;

        // ─── Internal readers ──────────────────────────────────────────

        // NOTE (readers below): gesture / mouse-gesture provider lookups pass
        // the caller-resolved <c>deviceGuid</c> (EffectiveDeviceGuid: the
        // source's own guid when pinned, otherwise the device being
        // evaluated), NOT the bare src.DeviceGuid. An empty source guid is
        // the documented "the device on this slot" form (the Workshop
        // translator emits it), and the providers are keyed by a concrete
        // (slot, device, pad) triple, so the bare form always missed.
        private static bool ReadAsBool(CustomInputState state, MappingSource src, int globalThresholdPercent, int slotIndex, string deviceGuid)
        {
            string s = CanonicalDescriptor(src.Descriptor);
            if (string.IsNullOrEmpty(s)) return false;

            // No family below reads a plain "Button N", "Axis N", "Slider N"
            // or "POV N Up", so one goes straight to the type-index read
            // the families end in.
            if (TryPlainTypeIndex(s, out var t, out int idx, out string povDir)) goto typeIndex;

            // Constant-true source (translator v25, Steam's always_on_action
            // member): the binding fires the whole time its hosting layer
            // is active. Layer scoping is the ROW's LayerMask (rows on an
            // inactive layer are never evaluated) or the macro's layer
            // gate; the read itself is unconditionally on.
            if (s.Equals(AlwaysOnDescriptor, StringComparison.Ordinal)) return true;

            // The slot's gyro engage state, a Steam import's tilt gate. Off
            // a slot (a preview read) there is no engage state to gate on.
            if (s.Equals(GyroEngagedDescriptor, StringComparison.Ordinal))
                return slotIndex < 0 || (AimEngageStateProvider?.Invoke(slotIndex) ?? true);

            // A zone, a stick sector or a two-stage pull (BoundedReads): two
            // thresholds or some memory, read on this same device.
            if (BoundedReads.IsBounded(s)) return BoundedReads.Read(state, s, slotIndex, deviceGuid);

            // Touchpad-gesture descriptors route through the per-tick
            // gesture engine's fire set; continuous-axis variants
            // (PinchAxis / RotateAxis) read as "fired" when their
            // magnitude exceeds the source's deadzone (engine-side
            // threshold semantics; one-shot variants ignore deadzone).
            // Mouse-gesture pulses (issue #200): pure one-shot bools from
            // the recognizer fired set, no axis variants.
            if (IsMouseGestureDescriptor(s))
            {
                return MouseGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", ParseMouseGestureName(s)) ?? false;
            }

            // Menu items (#9 B-17): pure one-shot / hold bools from the
            // menu runtime's fired set, same shape as the gesture pulses.
            if (TryParseMenuItemCached(src, s, out int menuFireId, out int menuFireItem))
            {
                return MenuItemFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", menuFireId, menuFireItem) ?? false;
            }

            // Inbound rumble (#236): amplitude past the normal button
            // threshold (per-source DeadZone, else the global percent),
            // the axis-as-button contract.
            if (IsRumbleDescriptor(s))
            {
                int rdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return ReadRumbleUnipolar(slotIndex, s) > Math.Max(rdz, 1) / 100f;
            }

            if (IsTouchpadGestureDescriptor(s))
            {
                if (!TryParseTouchpadGesture(s, out int gPad, out string gName)) return false;
                if (IsTouchpadGestureAxis(gName))
                {
                    float axisVal = TouchpadGestureAxisProvider?.Invoke(
                        slotIndex, deviceGuid ?? "", gPad, gName) ?? 0f;
                    float gThresh = EffectiveThresholdPercent(src, 50) / 100f;
                    return Math.Abs(axisVal) > gThresh;
                }
                return TouchpadGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", gPad, gName) ?? false;
            }

            // Touchpad-as-button stays outside the generic Sensitivity
            // contract (#9 B-13 decision, per the 0c4e56cd precedent of
            // never leaving a visible knob inert): the bool read handles
            // Click and "Finger M Down" (whole-pad or half-windowed, #9
            // B-1) only, all unscaled booleans, and the finger X/Y
            // position axes have NO threshold read here (they fall
            // through ReadTouchpadBool and read false), so there is
            // nothing to scale. The VMs' deadzone gates exclude the
            // finger axes for the same reason.
            if (s.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                // Absolute pointer as a button (#9 B-15): fires when the
                // tuned offset-from-center clears the per-source deadzone,
                // the same shape as the IR pointer's button coercion below.
                if (IsTouchpadPointerDescriptor(s))
                {
                    float pv = ReadTunedTouchpadPointer(state, src, slotIndex, deviceGuid);
                    int pdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                    return Math.Abs(pv) > Math.Max(pdz, 1) / 100f;
                }
                // Finger ring (v26): ring geometry (radius on DeadZone,
                // inner on Invert) is consumed inside the read.
                if (TryParseTouchpadRing(s, out int rPad, out int rFinger, out int rHalf))
                    return ReadTouchpadRingBool(state, src, rPad, rFinger, rHalf, globalThresholdPercent);
                // Pressure as a button / shift activator (#239): fires
                // when the (optionally zone-windowed) pressure clears the
                // per-source DeadZone percent, else the global threshold.
                // This is what makes "whole pad pressed 60% = layer"
                // expressible with an ordinary Axis-shaped activator.
                if (TryParseTouchpadAxis(s, out int prPad, out int prFinger, out int prAxis, out int prHalf)
                    && prAxis == 2)
                {
                    var prState = GetTouchpad(state, prPad);
                    if (prState == null || prFinger < 0 || prFinger >= prState.MaxFingers) return false;
                    if (!prState.FingerDown[prFinger]) return false;
                    if (!FingerInTouchpadWindowForAxis(prState, prFinger, prHalf, prAxis)) return false;
                    float pr = prState.FingerPressure[prFinger];
                    if (pr < 0f) pr = 0f; else if (pr > 1f) pr = 1f;
                    // deviceGuid here is the caller-resolved EFFECTIVE guid
                    // (see the readers NOTE): the bare src.DeviceGuid is ""
                    // for device-free sources and would miss the provider.
                    pr = ApplySyntheticPressure(prState, prFinger, pr,
                        deviceGuid, slotIndex, prPad);
                    int prDz = EffectiveThresholdPercent(src, globalThresholdPercent);
                    return pr > Math.Max(prDz, 1) / 100f;
                }
                return ReadTouchpadBool(state, s);
            }

            if (s.StartsWith("Midi ", StringComparison.Ordinal))
            {
                if (state.Midi == null || !TryParseMidi(s, out char mk, out int mi)) return false;
                switch (mk)
                {
                    case 'N': return state.Midi.Notes[mi];
                    // CC as a button: pressed past the source deadzone
                    // (default half-scale). Covers sustain pedals and
                    // encoder/pad CC buttons.
                    case 'C':
                        int cdz = EffectiveThresholdPercent(src, 50);
                        return state.Midi.Cc[mi] > (int)(127 * cdz / 100.0);
                    case 'U': return state.Midi.CcUp[mi];   // encoder CW pulse
                    case 'D': return state.Midi.CcDown[mi]; // encoder CCW pulse
                    // Bend as a button: past the source deadzone in either
                    // direction, default half scale, the CC arm contract on
                    // the 16-bit span MidiInputState stores. 50 percent of
                    // 32767 is the half this used to hardcode, so a row that
                    // never set a deadzone is bit-identical.
                    case 'P':
                        int pdz = EffectiveThresholdPercent(src, 50);
                        int pdelta = state.Midi.PitchBend - MidiInputState.PitchBendCenter;
                        if (pdelta < 0) pdelta = -pdelta;
                        return pdelta > (int)(32767 * pdz / 100.0);
                }
                return false;
            }

            // Analog key (#468): the row's deadzone is the actuation point, so
            // two rows on one key at two deadzones are a soft press and a full
            // press.
            if (s.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal))
                return AnalogKeyPressed(ReadAnalogKey(state, s),
                    EffectiveThresholdPercent(src, globalThresholdPercent));

            // Gravity-lean pair (v26): a POSITION read, so the wedge grammar
            // mirrors the generic Axis bool contract exactly (threshold on
            // the per-source DeadZone, HalfAxis + Invert as the direction
            // selector, Bidirectional restoring either-side), which is what
            // lets the stick-dpad wedge table lower onto it 1:1.
            if (IsGravityTiltFamilyDescriptor(s))
            {
                float lv = ReadGyroLean(src, s, deviceGuid, slotIndex);
                int ldz = EffectiveThresholdPercent(src, globalThresholdPercent);
                float lth = Math.Max(ldz, 1) / 100f;
                if (src.HalfAxis && !src.Bidirectional)
                    return src.Invert ? lv < -lth : lv > lth;
                return Math.Abs(lv) > lth;
            }

            // The "Motion Lean" pair on a button target (#364): same wedge
            // grammar as the gravity-tilt family above, over the steering
            // lean's own math. Before this arm the pair fell through the
            // numeric-descriptor parser below and read false, always.
            if (IsMotionLeanDescriptor(s) || IsMotionLeanAuxDescriptor(s))
            {
                float mv = ReadMotionLeanValue(src, deviceGuid, IsMotionLeanAuxDescriptor(s), slotIndex);
                int mdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                float mth = Math.Max(mdz, 1) / 100f;
                if (src.HalfAxis && !src.Bidirectional)
                    return src.Invert ? mv < -mth : mv > mth;
                return Math.Abs(mv) > mth;
            }

            // Shake on a button (#364): the envelope has no direction, so
            // the read is any-direction by nature and HalfAxis / Invert do
            // not apply. The default threshold is shake's own (about 0.5 g
            // of deviation), not the generic axis default: an envelope
            // rests at 0, so the generic default would make a gentle bump
            // a press.
            if (IsMotionShakeDescriptor(s) || IsMotionShakeAuxDescriptor(s))
            {
                float env = ReadShakeEnvelope(src, deviceGuid, IsMotionShakeAuxDescriptor(s));
                int sdz = src.DeadZone > 0 ? src.DeadZone : ShakeButtonDefaultThresholdPercent;
                return env > Math.Max(sdz, 1) / 100f;
            }

            if (s.StartsWith("Gyro ", StringComparison.Ordinal))
            {
                float tunedRate = ReadTunedGyroRate(state, src, slotIndex, deviceGuid, out int gyroAxis, out _);
                if (gyroAxis < 0) return false;
                // Per-source DeadZone (when set) overrides the default
                // 30°/s button threshold so users can dial in sensitivity.
                // Device-level deadzone has already been applied inside
                // ReadTunedGyroRate; this knob is the button-activation
                // threshold ON TOP of that.
                float gyroThresh = src.DeadZone > 0
                    ? src.DeadZone / 100f * GyroButtonThreshold * 3f  // DeadZone% × ~90°/s headroom
                    : GyroButtonThreshold;
                // The rate is a SIGNED bipolar axis, so HalfAxis selects one
                // rotation direction exactly like the Axis / Mouse Motion
                // grammar (v15 gyro swipes): Invert picks the half (false =
                // positive rate, true = negative) and Bidirectional restores
                // the any-direction test. Sign frame per SDL_sensor.h with
                // Dolphin's SDLGamepad.h SDL_AXES_GYRO as the proven consumer:
                // positive pitch = nose up, positive yaw = nose left.
                if (src.HalfAxis && !src.Bidirectional)
                    return src.Invert ? tunedRate < -gyroThresh : tunedRate > gyroThresh;
                return Math.Abs(tunedRate) > gyroThresh;
            }

            if (s.StartsWith("Mouse Position ", StringComparison.Ordinal))
            {
                // Cursor-to-button: fire when the normalized, sensitivity-scaled
                // cursor offset clears the per-source deadzone (or the global
                // threshold when none is set).
                float v = ReadTunedMouseCursor(src);
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return Math.Abs(v) > Math.Max(cdz, 1) / 100f;
            }

            if (s.Equals("IR Offscreen", StringComparison.Ordinal))
                return ReadIrOffscreen(state, src, deviceGuid);

            if (s.StartsWith("IR Pointer ", StringComparison.Ordinal))
            {
                float v = ReadTunedIrPointer(state, src, slotIndex, deviceGuid);
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return Math.Abs(v) > Math.Max(cdz, 1) / 100f;
            }

            if (s.StartsWith("Balance ", StringComparison.Ordinal))
            {
                float v = ReadTunedBalanceBoard(state, src, deviceGuid);
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return Math.Abs(v) > Math.Max(cdz, 1) / 100f;
            }

            if (s.Equals("IR Brightness", StringComparison.Ordinal))
            {
                // Cover-as-button (issue #151): pressed while the sensor reads
                // brighter than the threshold. Same per-row DeadZone override /
                // global-threshold fallback as the other derived sources.
                NoteJoyConIrReadRequest();
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return state.JoyConIrIntensity > Math.Max(cdz, 1) / 100f;
            }

            if (IsRingConDescriptor(s))
            {
                // Squeeze or pull as a button: pressed past the threshold in
                // the descriptor's direction, with the same per-row DeadZone
                // override and global fallback as IR Brightness.
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                return ReadRingCon(state, s) > Math.Max(cdz, 1) / 100f;
            }

            if (s.StartsWith("Mouse Motion ", StringComparison.Ordinal))
            {
                // Motion-as-button (issue #154, the "invisible weapon wheel").
                // Default = ANY direction past the threshold (the issue's
                // "activates when cursor leaves small deadzone"). HalfAxis
                // selects ONE direction, Invert picks which (the grid's
                // direction grammar for bipolar sources): HalfAxis = right /
                // down, HalfAxis+Invert = left / up. Four rows give the full
                // up/down/left/right wheel the issue asks for.
                float v = ReadJoyCon2MouseMotion(state, src, deviceGuid);
                int cdz = EffectiveThresholdPercent(src, globalThresholdPercent);
                float th = Math.Max(cdz, 1) / 100f;
                if (src.HalfAxis)
                {
                    // Bidirectional ("Either") restores the any-direction test,
                    // matching the generic Axis contract the UI documents
                    // ("either side of center counts; Invert has no effect").
                    if (src.Bidirectional) return Math.Abs(v) > th;
                    return src.Invert ? v < -th : v > th;
                }
                return Math.Abs(v) > th;
            }

            // Stick deflection ring (v17): ring geometry (radius on
            // DeadZone, inner on Invert) is consumed inside the read.
            if (IsStickRingDescriptor(s))
                return ReadStickRingBool(state, src, s, globalThresholdPercent);

            // Capsense touch (v26): a plain hardware bool, no threshold.
            if (IsCapSenseDescriptor(s))
                return ReadCapSenseBool(state, s);

            // NFC tag present (#241): a plain hardware bool, no threshold.
            if (IsNfcTagDescriptor(s))
                return ReadNfcTagBool(state, s);

            // Voice phrase pulse (#317): a plain hardware bool, no threshold.
            if (IsVoicePhraseDescriptor(s))
                return ReadVoicePhraseBool(state, s);

            if (!TryParseTypeIndex(s, out t, out idx, out povDir))
                return false;

        typeIndex:
            int dz = EffectiveThresholdPercent(src, globalThresholdPercent);
            // Floor 0, not 1: a zero effective threshold means
            // strictly-positive detection ("any nonzero"), the
            // DS4/DualSense digital trigger-follower contract
            // (HidReportBuilder derives those bits as value > 0).
            // Reachable only when both the per-row threshold and the
            // global default are 0: trigger-click buttons, or an
            // authored 0% AxisToButtonThreshold.
            double thresh = Math.Max(dz, 0) / 100.0;

            switch (t)
            {
                case SourceType.Button:
                    return idx >= 0 && idx < state.Buttons.Length && state.Buttons[idx];

                case SourceType.Axis:
                    if (idx < 0 || idx >= CustomInputState.MaxAxis) return false;
                    return AxisPressed(src, state.Axis[idx], thresh);

                case SourceType.Slider:
                    if (idx < 0 || idx >= CustomInputState.MaxSliders) return false;
                    int sv = state.Sliders[idx];
                    // Same sensitivity contract as the Axis leg above,
                    // magnitude-from-zero like the unipolar slider read.
                    float sliderSens = PerSourceSensitivity(src);
                    if (sliderSens != 1f)
                    {
                        float scaledSv = sv * sliderSens;
                        sv = scaledSv > 65535f ? 65535 : (int)scaledSv;
                    }
                    int shi = (int)(thresh * 65535);
                    return sv > shi;

                case SourceType.PovDirection:
                    if (idx < 0 || idx >= CustomInputState.MaxPovs) return false;
                    return PovMatches(GripPov(deviceGuid, slotIndex, state.Povs[idx]), povDir);

                default:
                    return false;
            }
        }

        private static float ReadAsBipolar(CustomInputState state, MappingSource src, int slotIndex, bool relativeTouchpad, string deviceGuid)
        {
            string s = CanonicalDescriptor(src.Descriptor);
            if (string.IsNullOrEmpty(s)) return 0f;

            // No family below reads a plain "Button N", "Axis N", "Slider N"
            // or "POV N Up", so one goes straight to the type-index read
            // the families end in.
            if (TryPlainTypeIndex(s, out var t, out int idx, out string povDir)) goto typeIndex;

            // Constant-true source (translator v25): full assert, the
            // ReadAsBool contract on the analog lanes.
            if (s.Equals(AlwaysOnDescriptor, StringComparison.Ordinal)) return 1f;
            // The slot's gyro engage state, full or nothing (ReadAsBool).
            if (s.Equals(GyroEngagedDescriptor, StringComparison.Ordinal))
                return slotIndex < 0 || (AimEngageStateProvider?.Invoke(slotIndex) ?? true) ? 1f : 0f;
            // A zone, a sector, a two-stage pull or a Steam dpad read, full or nothing (ReadAsBool), so a Custom row's AND reads it.
            if (BoundedReads.IsBounded(s)) return BoundedReads.Read(state, s, slotIndex, deviceGuid) ? 1f : 0f;

            // Touchpad-gesture sources: continuous axes (PinchAxis,
            // RotateAxis) read their bipolar value from the gesture
            // engine's axis provider; one-shot gestures map to ±1
            // when fired (1 on the firing tick, 0 otherwise).
            // Mouse-gesture pulse as an axis contribution (issue #200):
            // 1 while the fired pulse is asserted, 0 otherwise, same as a
            // one-shot touchpad gesture.
            if (IsMouseGestureDescriptor(s))
            {
                bool mgFired = MouseGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", ParseMouseGestureName(s)) ?? false;
                return mgFired ? 1f : 0f;
            }

            // Menu-item fire as an axis contribution (#9 B-17): 1 while
            // asserted / pulsed, 0 otherwise, same as a one-shot gesture.
            if (TryParseMenuItemCached(src, s, out int menuBiId, out int menuBiItem))
            {
                bool menuFired = MenuItemFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", menuBiId, menuBiItem) ?? false;
                return menuFired ? 1f : 0f;
            }

            // Inbound rumble (#236) as an axis contribution: NONNEGATIVE
            // 0..1 (never value*2-1, which would read idle rumble as a
            // full-negative deflection).
            if (IsRumbleDescriptor(s))
                return ReadRumbleUnipolar(slotIndex, s);

            if (IsTouchpadGestureDescriptor(s))
            {
                if (!TryParseTouchpadGesture(s, out int gPad, out string gName)) return 0f;
                if (IsTouchpadGestureAxis(gName))
                {
                    float gv = TouchpadGestureAxisProvider?.Invoke(
                        slotIndex, deviceGuid ?? "", gPad, gName) ?? 0f;
                    // v18: the gesture Stick channel (trackpad-as-stick)
                    // carries the per-source smoothing + curve/range
                    // shaping; defaults are pass-through.
                    return ApplyCurveRangeShaping(gv, src);
                }
                bool fired = TouchpadGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", gPad, gName) ?? false;
                return fired ? 1f : 0f;
            }

            if (s.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                // Absolute pointer (#9 B-15): the tuned absolute read for
                // absolute consumers (stick targets, activators, and Step
                // 3's MouseAbs* routing, which evaluates with the default
                // relativeTouchpad = false). On the relative-delta lane the
                // family reads 0: a position is not a delta, and Step 3
                // falls through to this lane exactly when NO pointer source
                // on the row is engaged, so a mixed row (gyro + pointer,
                // corpus 3456927474) keeps its relative sources alive with
                // the pointer contributing nothing instead of leaking a
                // constant absolute offset into the delta sum every poll.
                if (IsTouchpadPointerDescriptor(s))
                    return relativeTouchpad ? 0f : ReadTunedTouchpadPointer(state, src, slotIndex, deviceGuid);

                // Finger ring (v26) as an analog contribution: the
                // unsigned distance from center [0..1], the stick ring's
                // scalar shape.
                if (TryParseTouchpadRing(s, out int rPad, out int rFinger, out int rHalf))
                    return ReadTouchpadRingMagnitude(state, rPad, rFinger, rHalf);

                // Two readings for touchpad sources:
                //   relative: per-frame delta scaled to mouse-style
                //     bipolar, used by KBM mouse / scroll targets.
                //   absolute: raw pad position [0..1] mapped to
                //     [-1..+1], used by touchpad-output passthrough,
                //     stick axes, and extended-config axes (everything
                //     that needs "where is the finger right now," not
                //     "how far has it moved this frame").
                // Caller signals which one it wants via relativeTouchpad.
                if (relativeTouchpad)
                {
                    if (TryReadTouchpadAxis(state, src, s, slotIndex, deviceGuid, out float bipolar)) return bipolar;
                }
                else
                {
                    if (TryReadTouchpadAxisAbsolute(state, src, s, deviceGuid, out float bipolar, slotIndex)) return bipolar;
                }
                return ReadTouchpadBool(state, s) ? 1f : 0f;
            }

            if (s.StartsWith("Midi ", StringComparison.Ordinal))
            {
                if (state.Midi == null || !TryParseMidi(s, out char mk, out int mi)) return 0f;
                switch (mk)
                {
                    case 'N': return state.Midi.Notes[mi] ? 1f : 0f;
                    // CC 0..127 → unipolar 0..1, then mapped to bipolar
                    // [-1..+1] the same way a slider source is.
                    case 'C': return state.Midi.Cc[mi] / 127f * 2f - 1f;
                    case 'U': return state.Midi.CcUp[mi] ? 1f : 0f;   // pulse as 0/1
                    case 'D': return state.Midi.CcDown[mi] ? 1f : 0f;
                    case 'P': return Math.Max(-1f, Math.Min(1f,
                        (state.Midi.PitchBend - MidiInputState.PitchBendCenter) / 32767f));
                }
                return 0f;
            }

            // Analog key (#468) as a stick contribution: deflection toward one
            // side, NONNEGATIVE 0..1 with rest at center, the way a button and
            // the rumble channels read here. Never depth * 2 - 1, which would
            // hold the stick at full negative while the key rests. The
            // evaluator's Invert sends it the other way, so a pair of keys
            // drives one axis like a pair of buttons.
            if (s.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal))
                return ReadAnalogKey(state, s);

            // Gravity-lean pair (v26): already bipolar [-1..+1]. The
            // HalfAxis wedge shape mirrors the generic Axis contract
            // (selected direction ranges [0, +1], other reads 0, Invert
            // picks the half, Bidirectional folds to magnitude), and the
            // full-axis read carries the per-source smoothing +
            // curve/range channel like the other analog lanes.
            if (IsGravityTiltFamilyDescriptor(s))
            {
                float lv = ReadGyroLean(src, s, deviceGuid, slotIndex);
                if (src.HalfAxis)
                {
                    if (src.Bidirectional) return Math.Min(1f, Math.Abs(lv));
                    if (src.Invert) return lv < 0 ? Math.Min(1f, -lv) : 0f;
                    return lv > 0 ? Math.Min(1f, lv) : 0f;
                }
                return ApplyCurveRangeShaping(lv, src);
            }

            if (s.StartsWith("Gyro ", StringComparison.Ordinal))
            {
                // The mouse target counts gyro on its own rate lane
                // (ReadGyroMouseCounts), so contributing here too would move
                // the cursor twice. Every other target reads gyro normally.
                if (_suppressGyroForMouseLane) return 0f;
                float tunedRate = ReadTunedGyroRate(state, src, slotIndex, deviceGuid, out int gyroAxis, out var tuning);
                if (gyroAxis < 0) return 0f;
                float v = tunedRate * GyroScale;
                // Phase 2 response shaping in normalized space.
                v = ApplyOutputCurve(v, tuning.OutputCurve);
                v = ApplyGyroAcceleration(v, tuning.Acceleration);
                if (v < -1f) v = -1f;
                else if (v > 1f) v = 1f;
                // v18: per-source accel + smoothing + curve/range channel
                // on the gyro lane (the Workshop stamps, each composing
                // after the slot-level preset, all default off). Accel
                // uses the touchpad-feel formula and runs before the EMA,
                // the same order the touchpad chain applies.
                v = ApplyPerSourceAccel(src, v);
                return ApplyCurveRangeShaping(v, src);
            }

            if (s.StartsWith("Mouse Position ", StringComparison.Ordinal))
                return ReadTunedMouseCursor(src);

            if (s.Equals("IR Offscreen", StringComparison.Ordinal))
                return ReadIrOffscreen(state, src, deviceGuid) ? 1f : 0f;

            if (s.StartsWith("IR Pointer ", StringComparison.Ordinal))
                return ReadTunedIrPointer(state, src, slotIndex, deviceGuid);

            if (s.StartsWith("Balance ", StringComparison.Ordinal))
                return ReadTunedBalanceBoard(state, src, deviceGuid);

            if (s.Equals("IR Brightness", StringComparison.Ordinal))
            {
                NoteJoyConIrReadRequest();
                return state.JoyConIrIntensity;
            }

            if (IsRingConDescriptor(s))
                return ReadRingCon(state, s);

            if (s.StartsWith("Mouse Motion ", StringComparison.Ordinal))
            {
                float mv = ReadJoyCon2MouseMotion(state, src, deviceGuid);
                if (src.HalfAxis)
                {
                    // Mirror the generic Axis bipolar+HalfAxis contract
                    // (#154 grammar): the selected direction ranges [0, +1],
                    // the other direction reads 0, Invert picks the half,
                    // Bidirectional folds both to magnitude. Without this the
                    // same persisted flags meant "up only" on a trigger
                    // target but "both directions, flipped" on a stick.
                    if (src.Bidirectional)
                        return Math.Min(1f, Math.Abs(mv));
                    if (src.Invert)
                        return mv < 0 ? Math.Min(1f, -mv) : 0f;
                    return mv > 0 ? Math.Min(1f, mv) : 0f;
                }
                return mv;
            }

            // Stick ring as an analog contribution (v17): the unsigned
            // deflection magnitude [0..1]. Inner/outer is a bool
            // construct, so Invert is consumed as that selector, never
            // as a sign (InvertConsumedByHalfAxisRead).
            if (IsStickRingDescriptor(s))
                return ReadStickRingMagnitude(state, s);

            // Capsense as an analog contribution (v26): 0/1 like a button.
            if (IsCapSenseDescriptor(s))
                return ReadCapSenseBool(state, s) ? 1f : 0f;

            // NFC tag present as an analog contribution (#241): 0/1.
            if (IsNfcTagDescriptor(s))
                return ReadNfcTagBool(state, s) ? 1f : 0f;

            // Voice phrase pulse as an analog contribution (#317): 0/1.
            if (IsVoicePhraseDescriptor(s))
                return ReadVoicePhraseBool(state, s) ? 1f : 0f;

            if (!TryParseTypeIndex(s, out t, out idx, out povDir))
                return 0f;

        typeIndex:
            float axisValue;
            // Set to the axis index by the full-axis read below, so the
            // curve/range tail can floor the anti-deadzone radially over the
            // declared pair (#330). Stays -1 for every other source shape.
            int pairIdx = -1;
            switch (t)
            {
                case SourceType.Button:
                    return (idx >= 0 && idx < state.Buttons.Length && state.Buttons[idx]) ? 1f : 0f;

                case SourceType.Axis:
                    if (idx < 0 || idx >= CustomInputState.MaxAxis) return 0f;
                    int av = state.Axis[idx];
                    if (src.HalfAxis)
                    {
                        // Half selection mirrors ReadButtonLikeBool's contract
                        // for the same flags: default = upper half only,
                        // Invert = lower half only, Bidirectional = either
                        // side. The active half ranges to [0, +1]; the other
                        // half reads 0. (The old read folded BOTH halves to
                        // positive magnitude and left Invert to the evaluator,
                        // so the same row selected one half as a button but
                        // fired on both directions as an analog source.)
                        // Invert is consumed HERE as the half selector. See
                        // InvertConsumedByHalfAxisRead in the evaluators.
                        int delta = CountsFromRest(av);
                        if (src.Bidirectional)
                            axisValue = Math.Min(1f, Math.Abs(delta) / 32767f);
                        else if (src.Invert)
                            axisValue = delta < 0 ? Math.Min(1f, -delta / 32767f) : 0f;
                        else
                            axisValue = delta > 0 ? Math.Min(1f, delta / 32767f) : 0f;
                    }
                    else
                    {
                        axisValue = Math.Max(-1f, Math.Min(1f, CountsFromRest(av) / 32767f));
                        // Stick deadzone geometry (v25): the stamped
                        // inner/outer rescale, radial over the pair or
                        // axial per axis. Full-axis reads only; the
                        // half-axis wedges above keep their own DeadZone
                        // threshold contract.
                        if (src.ParamStickDeadZoneShape != 0)
                            axisValue = ApplyStickDeadZoneShape(state, src, idx, axisValue);
                        pairIdx = idx;
                    }
                    break;

                case SourceType.Slider:
                    if (idx < 0 || idx >= CustomInputState.MaxSliders) return 0f;
                    axisValue = Math.Max(0f, Math.Min(1f, state.Sliders[idx] / 65535f)) * 2f - 1f;
                    break;

                case SourceType.PovDirection:
                    if (idx < 0 || idx >= CustomInputState.MaxPovs) return 0f;
                    return PovMatches(GripPov(deviceGuid, slotIndex, state.Povs[idx]), povDir) ? 1f : 0f;

                default:
                    return 0f;
            }

            // Generic per-source Sensitivity (issue #9): scale the plain
            // analog generic sources (Axis / Slider, including the abstract
            // Gamepad sticks and triggers that canonicalize to them), then
            // re-clamp to the bipolar range. The specialized families (gyro /
            // mouse / IR / touchpad) applied their own sensitivity above and
            // return before reaching here, so there is no double-scaling.
            axisValue *= PerSourceSensitivity(src);
            if (axisValue < -1f) axisValue = -1f;
            else if (axisValue > 1f) axisValue = 1f;
            // Response curve / outer range channel (translator v11): the ONE
            // application seam, deliberately shared with the Sensitivity knob
            // so the specialized families that returned above are never
            // double-shaped and every evaluator lane (Step 3 mapping-set
            // eval, menus steer, the MouseAbs routing) inherits it through
            // EvaluateForBipolarAxisTarget.
            //
            // Round 40 follow-up: the per-source acceleration joins the seam,
            // accel before curve/range, the touchpad-feel order. Until now
            // ONLY the touchpad and gyro lanes read ParamAccel, so a
            // stick-hosted Steam mouse group's acceleration was stamped by
            // the translator and then read by nothing: dead, not merely
            // invisible. The specialized families above cannot double-apply
            // it, since they return before reaching this tail.
            axisValue = ApplyPerSourceAccel(src, axisValue);
            return ApplyCurveRangeShaping(axisValue, src, state, pairIdx);
        }

        private static float ReadAsUnipolar(CustomInputState state, MappingSource src, int slotIndex, string deviceGuid)
        {
            string s = CanonicalDescriptor(src.Descriptor);
            if (string.IsNullOrEmpty(s)) return 0f;

            // No family below reads a plain "Button N", "Axis N", "Slider N"
            // or "POV N Up", so one goes straight to the type-index read
            // the families end in.
            if (TryPlainTypeIndex(s, out var t, out int idx, out string povDir)) goto typeIndex;

            // Constant-true source (translator v25): full pull, the
            // ReadAsBool contract on the trigger lane.
            if (s.Equals(AlwaysOnDescriptor, StringComparison.Ordinal)) return 1f;
            // The slot's gyro engage state, full or nothing (ReadAsBool).
            if (s.Equals(GyroEngagedDescriptor, StringComparison.Ordinal))
                return slotIndex < 0 || (AimEngageStateProvider?.Invoke(slotIndex) ?? true) ? 1f : 0f;
            // A zone, a sector, a two-stage pull or a Steam dpad read, full or nothing (ReadAsBool), so a Custom row's AND reads it.
            if (BoundedReads.IsBounded(s)) return BoundedReads.Read(state, s, slotIndex, deviceGuid) ? 1f : 0f;

            // Touchpad-gesture sources: continuous-axis variants use
            // the absolute value of their bipolar reading (a trigger
            // target driven by PinchAxis fires harder as the pinch
            // gets more extreme in either direction); one-shot fires
            // return 0/1.
            // Mouse-gesture pulse, unipolar (issue #200): 0/1.
            if (IsMouseGestureDescriptor(s))
            {
                bool mgFired = MouseGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", ParseMouseGestureName(s)) ?? false;
                return mgFired ? 1f : 0f;
            }

            // Menu-item fire, unipolar (#9 B-17): 0/1.
            if (TryParseMenuItemCached(src, s, out int menuUniId, out int menuUniItem))
            {
                bool menuFired = MenuItemFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", menuUniId, menuUniItem) ?? false;
                return menuFired ? 1f : 0f;
            }

            // Inbound rumble (#236), unipolar: the voice's received
            // magnitude, ushort / 65535.
            if (IsRumbleDescriptor(s))
                return ReadRumbleUnipolar(slotIndex, s);

            if (IsTouchpadGestureDescriptor(s))
            {
                if (!TryParseTouchpadGesture(s, out int gPad, out string gName)) return 0f;
                if (IsTouchpadGestureAxis(gName))
                {
                    float v = TouchpadGestureAxisProvider?.Invoke(
                        slotIndex, deviceGuid ?? "", gPad, gName) ?? 0f;
                    v = Math.Abs(v);
                    // v18: same smoothing + shaping as the bipolar twin.
                    return ApplyCurveRangeShaping(v, src);
                }
                bool fired = TouchpadGestureFiredProvider?.Invoke(
                    slotIndex, deviceGuid ?? "", gPad, gName) ?? false;
                return fired ? 1f : 0f;
            }

            if (s.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                // Absolute pointer → trigger (#9 B-15): magnitude of the
                // tuned offset-from-center, the IR pointer's unipolar shape.
                if (IsTouchpadPointerDescriptor(s))
                    return Math.Abs(ReadTunedTouchpadPointer(state, src, slotIndex, deviceGuid));
                // Finger ring (v26) as a trigger pull: the unsigned
                // distance from center [0..1].
                if (TryParseTouchpadRing(s, out int rPad, out int rFinger, out int rHalf))
                    return ReadTouchpadRingMagnitude(state, rPad, rFinger, rHalf);
                // Touchpad axis → unipolar: return [0..1] directly (raw finger
                // position; no bipolar centering).
                if (TryReadTouchpadAxisRaw(state, src, s, out float unipolar, slotIndex, deviceGuid)) return unipolar;
                return ReadTouchpadBool(state, s) ? 1f : 0f;
            }

            if (s.StartsWith("Midi ", StringComparison.Ordinal))
            {
                if (state.Midi == null || !TryParseMidi(s, out char mk, out int mi)) return 0f;
                switch (mk)
                {
                    case 'N': return state.Midi.Notes[mi] ? 1f : 0f;
                    // CC 0..127 → unipolar 0..1 (a fader/expression pedal
                    // driving a trigger).
                    case 'C': return state.Midi.Cc[mi] / 127f;
                    case 'U': return state.Midi.CcUp[mi] ? 1f : 0f;
                    case 'D': return state.Midi.CcDown[mi] ? 1f : 0f;
                    case 'P': return Math.Abs(state.Midi.PitchBend - MidiInputState.PitchBendCenter) / 32767f;
                }
                return 0f;
            }

            // Analog key (#468) as a trigger pull: the press depth itself.
            if (s.StartsWith(AnalogKeyPrefix, StringComparison.Ordinal))
                return ReadAnalogKey(state, s);

            // Gravity-lean pair (v26) as a trigger pull: HalfAxis selects
            // one tilt direction (Invert picks which), direction-blind
            // magnitude otherwise, the Mouse Motion unipolar shape.
            if (IsGravityTiltFamilyDescriptor(s))
            {
                float lv = ReadGyroLean(src, s, deviceGuid, slotIndex);
                if (src.HalfAxis && !src.Bidirectional)
                    return Math.Max(0f, src.Invert ? -lv : lv);
                return Math.Abs(lv);
            }

            // The "Motion Lean" pair as a trigger pull: the gravity-lean
            // shape above over the steering lean's own math, the button
            // read's twin. Without this arm the pair fell through the
            // numeric-descriptor parser below and read 0.
            if (IsMotionLeanDescriptor(s) || IsMotionLeanAuxDescriptor(s))
            {
                float mv = ReadMotionLeanValue(src, deviceGuid, IsMotionLeanAuxDescriptor(s), slotIndex);
                if (src.HalfAxis && !src.Bidirectional)
                    return Math.Max(0f, src.Invert ? -mv : mv);
                return Math.Abs(mv);
            }

            // Shake as a trigger pull: the envelope itself, 0 while the pad
            // is still. Same fall-through as the lean pair before this arm.
            if (IsMotionShakeDescriptor(s) || IsMotionShakeAuxDescriptor(s))
                return ReadShakeEnvelope(src, deviceGuid, IsMotionShakeAuxDescriptor(s));

            if (s.StartsWith("Gyro ", StringComparison.Ordinal))
            {
                if (_suppressGyroForMouseLane) return 0f;   // see the bipolar twin
                float tunedRate = ReadTunedGyroRate(state, src, slotIndex, deviceGuid, out int gyroAxis, out var tuning);
                if (gyroAxis < 0) return 0f;
                float v = Math.Abs(tunedRate) * GyroScale;
                // Phase 2 response shaping in normalized space (unsigned trigger).
                v = ApplyOutputCurve(v, tuning.OutputCurve);
                v = ApplyGyroAcceleration(v, tuning.Acceleration);
                if (v > 1f) v = 1f;
                // v18: per-source accel + smoothing + curve/range channel,
                // the bipolar lane's twin (accel before EMA, the
                // touchpad-feel order, with the unsigned value staying in
                // [0, 1] through the symmetric clamp).
                v = ApplyPerSourceAccel(src, v);
                return ApplyCurveRangeShaping(v, src);
            }

            if (s.StartsWith("Mouse Position ", StringComparison.Ordinal))
                return Math.Abs(ReadTunedMouseCursor(src));

            if (s.Equals("IR Offscreen", StringComparison.Ordinal))
                return ReadIrOffscreen(state, src, deviceGuid) ? 1f : 0f;

            if (s.StartsWith("IR Pointer ", StringComparison.Ordinal))
                return Math.Abs(ReadTunedIrPointer(state, src, slotIndex, deviceGuid));

            if (s.StartsWith("Balance ", StringComparison.Ordinal))
                return Math.Abs(ReadTunedBalanceBoard(state, src, deviceGuid));

            if (s.Equals("IR Brightness", StringComparison.Ordinal))
            {
                NoteJoyConIrReadRequest();
                return state.JoyConIrIntensity; // already unipolar 0..1
            }

            if (IsRingConDescriptor(s))
                return ReadRingCon(state, s); // unipolar 0..1 per direction

            if (s.StartsWith("Mouse Motion ", StringComparison.Ordinal))
            {
                // Motion-as-trigger (issue #154): speed = pull, direction-blind
                // by default. HalfAxis selects ONE direction (Invert picks
                // which), so "up movement presses the trigger 0-100%" is a
                // HalfAxis+Invert row on Mouse Motion Y, per the issue's
                // driving use case.
                float mv = ReadJoyCon2MouseMotion(state, src, deviceGuid);
                if (src.HalfAxis)
                {
                    // Bidirectional mirrors around center, so BOTH
                    // directions pull and Invert is inert, matching the
                    // Axis and Gyro-Lean arms of this same read (round
                    // nine, R3: this arm was the one sibling missing the
                    // branch, which made the editors' new Invert
                    // applicability gate lie for a Mouse Motion source on
                    // a trigger target).
                    if (src.Bidirectional) return Math.Min(1f, Math.Abs(mv));
                    return Math.Max(0f, src.Invert ? -mv : mv);
                }
                return Math.Abs(mv);
            }

            // Stick ring as a trigger pull (v17): the unsigned deflection
            // magnitude [0..1], the bipolar read's twin.
            if (IsStickRingDescriptor(s))
                return ReadStickRingMagnitude(state, s);

            // NFC tag present as a trigger pull (#241): 0/1.
            if (IsNfcTagDescriptor(s))
                return ReadNfcTagBool(state, s) ? 1f : 0f;

            // Voice phrase pulse as a trigger pull (#317): 0/1.
            if (IsVoicePhraseDescriptor(s))
                return ReadVoicePhraseBool(state, s) ? 1f : 0f;

            // Capsense as a trigger pull (v26): 0/1 like a button.
            if (IsCapSenseDescriptor(s))
                return ReadCapSenseBool(state, s) ? 1f : 0f;

            if (!TryParseTypeIndex(s, out t, out idx, out povDir))
                return 0f;

        typeIndex:
            float axisValue;
            switch (t)
            {
                case SourceType.Button:
                    return (idx >= 0 && idx < state.Buttons.Length && state.Buttons[idx]) ? 1f : 0f;

                case SourceType.Axis:
                    if (idx < 0 || idx >= CustomInputState.MaxAxis) return 0f;
                    axisValue = AxisPull(state, src, idx, state.Axis[idx]);
                    break;

                case SourceType.Slider:
                    if (idx < 0 || idx >= CustomInputState.MaxSliders) return 0f;
                    axisValue = Math.Max(0f, Math.Min(1f, state.Sliders[idx] / 65535f));
                    break;

                case SourceType.PovDirection:
                    if (idx < 0 || idx >= CustomInputState.MaxPovs) return 0f;
                    return PovMatches(GripPov(deviceGuid, slotIndex, state.Povs[idx]), povDir) ? 1f : 0f;

                default:
                    return 0f;
            }

            return AxisPullTail(src, axisValue);
        }

        /// <summary>How far a centered axis's reading <paramref name="av"/>, 0
        /// to 65535, is from rest, in counts. The range has two middles: a
        /// stick rests on the upper and a mouse on the lower, so both are 0
        /// here. A single count left over is what the Anti-Deadzone lifts to
        /// its whole height.</summary>
        private static int CountsFromRest(int av) => av == 32767 ? 0 : av - 32768;

        /// <summary>A centered axis's reading <paramref name="av"/>, 0 to
        /// 65535, as a button past <paramref name="thresh"/>, a fraction of
        /// full scale: the plain read of an Axis, with its Sensitivity.
        /// Invert is spoken for inside.</summary>
        private static bool AxisPressed(MappingSource src, int av, double thresh)
        {
            // Generic per-source Sensitivity (issue #9) scales the
            // value before the threshold test so the knob acts on
            // button targets too, mirroring how the gyro / mouse /
            // IR families consume theirs inside the read. Origin
            // follows the matching analog leg: deviation-from-center
            // for half-axis, magnitude-from-zero for full-axis
            // (trigger semantics). sens == 1 leaves every comparison
            // bit-identical to the unscaled path.
            float boolSens = PerSourceSensitivity(src);
            if (src.HalfAxis)
            {
                if (boolSens != 1f)
                {
                    float scaled = 32768f + CountsFromRest(av) * boolSens;
                    av = scaled < 0f ? 0 : scaled > 65535f ? 65535 : (int)scaled;
                }
                if (src.Bidirectional)
                {
                    // Either side of center past deadzone counts:
                    // |av − 32768| > 32767 * thresh. Invert is
                    // irrelevant here since mirroring around center
                    // already covers both directions.
                    int delta = CountsFromRest(av);
                    if (delta < 0) delta = -delta;
                    return delta > (int)(32767 * thresh);
                }
                if (src.Invert)
                    return av < (int)(32767 * (1.0 - thresh));
                return av > (int)(32768 + 32767 * thresh);
            }
            if (boolSens != 1f)
            {
                float scaledFull = av * boolSens;
                av = scaledFull > 65535f ? 65535 : (int)scaledFull;
            }
            int hi = (int)(thresh * 65535);
            if (src.Invert)
                return av < 65535 - hi;
            return av > hi;
        }

        /// <summary>A centered axis's reading <paramref name="av"/>, 0 to
        /// 65535, as a trigger's pull before Sensitivity and the curve
        /// (<see cref="AxisPullTail"/>). <paramref name="idx"/> is the axis's
        /// place, for a stamped dead zone's companion axis.</summary>
        private static float AxisPull(CustomInputState state, MappingSource src, int idx, int av)
        {
            float axisValue;
            if (src.HalfAxis)
            {
                // Half-axis trigger: one half of the centered axis
                // drives the pull (rest = 0, full deflection that way
                // = 1). Half selection mirrors ReadButtonLikeBool:
                // default = upper half, Invert = lower half,
                // Bidirectional = either side. (The old read folded
                // both halves positive, so the trigger fired on both
                // directions, and the evaluator's 1-raw Invert
                // transform on top read full-pressed at rest.)
                // Invert is consumed HERE as the half selector. See
                // InvertConsumedByHalfAxisRead in the evaluators.
                int delta = CountsFromRest(av);
                if (src.Bidirectional)
                    axisValue = Math.Min(1f, Math.Abs(delta) / 32767f);
                else if (src.Invert)
                    axisValue = delta < 0 ? Math.Min(1f, -delta / 32767f) : 0f;
                else
                    axisValue = delta > 0 ? Math.Min(1f, delta / 32767f) : 0f;
            }
            else
            {
                // Trigger axes are unipolar 0..65535 with 0 = released
                // (matches the legacy MapToTriggerSingle clamp). Stick
                // axes mapped to triggers without HalfAxis sit at ~50 %
                // at rest, same as legacy. Users who want a clean
                // stick-to-trigger map opt in via HalfAxis.
                axisValue = Math.Max(0f, Math.Min(1f, av / 65535f));
                // A stamped dead zone the fold left on the row, as
                // the bipolar read applies it: a trigger axis has no
                // companion, so the test is the pull alone. The fold
                // clears the stamp when it moves it onto the card.
                if (src.ParamStickDeadZoneShape != 0)
                    axisValue = ApplyStickDeadZoneShape(state, src, idx, axisValue);
            }
            return axisValue;
        }

        /// <summary>The unipolar read's tail for an axis or a slider: the
        /// source's Sensitivity, Acceleration, curve and range.</summary>
        private static float AxisPullTail(MappingSource src, float axisValue)
        {
            // Generic per-source Sensitivity (issue #9): scale the plain
            // analog generic sources (Axis / Slider, including the abstract
            // Gamepad sticks and triggers that canonicalize to them), then
            // re-clamp to the unipolar range. Specialized families return
            // before this tail with their own sensitivity, so there is no
            // double-scaling.
            axisValue *= PerSourceSensitivity(src);
            if (axisValue < 0f) axisValue = 0f;
            else if (axisValue > 1f) axisValue = 1f;
            // Response curve / outer range channel on the unipolar tail
            // (v18): the trigger-pull twin of the bipolar seam, so a
            // trigger-hosted Steam group's curve cluster shapes the pull
            // exactly like a stick's. Magnitude math, one seam; defaults
            // are pass-through.
            //
            // Acceleration joins here too (round 40 follow-up), keeping the
            // two tails twins: accel before curve/range, and the [0,1]
            // magnitude survives ApplyPerSourceAccel's symmetric clamp.
            axisValue = ApplyPerSourceAccel(src, axisValue);
            return ApplyCurveRangeShaping(axisValue, src);
        }

        // ─── Descriptor helpers ────────────────────────────────────────

        // Parse results memoized by the descriptor STRING. Descriptors are
        // parsed on every source evaluation, and at the default 1000 Hz poll rate the
        // Split + ToLowerInvariant + token strings amounted to well over a
        // hundred thousand allocations per second sustained (profiled cost
        // model, 2026-07-16). Keys are immutable strings, so no invalidation
        // exists: an edited mapping carries a different string and simply
        // adds an entry. Capped: descriptors arrive from imported profiles
        // too, and an uncapped cache would root every distinct key until
        // process exit; past the cap, descriptors still parse, they just
        // stop being remembered. Index parsing is invariant so the memoized
        // result cannot depend on whichever culture parsed it first.
        private const int TypeIndexCacheCap = 4096;

        // Shared token-split memo: every descriptor-family reader opens
        // with the identical space-Split of an immutable descriptor
        // string, at source-per-tick rate. No reader writes into the
        // token array (verified across this file and the Step3 legacy
        // parser), so one cached array safely serves them all. Keyed by
        // string VALUE, so a freshly-built canonical string still hits.
        // Same cap rationale as the type-index cache above.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> s_splitCache =
            new(StringComparer.Ordinal);

        public static string[] SplitTokensCached(string s)
        {
            if (!s_splitCache.TryGetValue(s, out var parts))
            {
                parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (s_splitCache.Count < TypeIndexCacheCap) s_splitCache[s] = parts;
            }
            return parts;
        }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SourceType T, int Index, string PovDir, bool Ok)>
            s_typeIndexCache = new(StringComparer.Ordinal);

        private static bool TryParseTypeIndex(string s, out SourceType t, out int index, out string povDir)
        {
            if (!s_typeIndexCache.TryGetValue(s, out var hit))
            {
                hit = ParseTypeIndexUncached(s);
                if (s_typeIndexCache.Count < TypeIndexCacheCap)
                    s_typeIndexCache[s] = hit;
            }
            t = hit.T;
            index = hit.Index;
            povDir = hit.PovDir;
            return hit.Ok;
        }

        // ─── Plain descriptors ─────────────────────────────────────────
        //
        // "Button N", "Axis N", "Slider N" and "POV N" with a direction are
        // most of what a mapping set reads. Each family test in ReadAsBool,
        // ReadAsBipolar and ReadAsUnipolar keys on a name or a first word of
        // its own, so none claims one of these, and a read of one passed
        // some thirty string tests and a dictionary lookup on every pass
        // before it reached the type-index read they all end in. A plain
        // descriptor now goes there at once.

        /// <summary>True for exactly "Button N", "Axis N", "Slider N", or
        /// "POV N" and then Up, Down, Left or Right, where N is one to three
        /// digits and one space stands between the words: the shape
        /// <see cref="TryParseTypeIndex"/> reads, which no family test
        /// claims.</summary>
        internal static bool IsPlainTypeIndexGrammar(string s)
        {
            int at;
            bool pov = false;
            if (s.StartsWith("Button ", StringComparison.Ordinal)) at = 7;
            else if (s.StartsWith("Axis ", StringComparison.Ordinal)) at = 5;
            else if (s.StartsWith("Slider ", StringComparison.Ordinal)) at = 7;
            else if (s.StartsWith("POV ", StringComparison.Ordinal)) { at = 4; pov = true; }
            else return false;
            int first = at;
            while (at < s.Length && char.IsAsciiDigit(s[at])) at++;
            int digits = at - first;
            if (digits == 0 || digits > 3) return false;
            if (!pov) return at == s.Length;
            if (at >= s.Length || s[at] != ' ') return false;
            return s.AsSpan(at + 1) is "Up" or "Down" or "Left" or "Right";
        }

        /// <summary>One string's answer from <see cref="TryPlainTypeIndex"/>.</summary>
        private struct PlainParse
        {
            public string Key;
            public bool Plain;
            public SourceType Type;
            public int Index;
            public string PovDir;
        }

        /// <summary>The slots of a thread's plain-parse table, a power of two.</summary>
        private const int PlainParseSlots = 1024;

        // A table per thread, so no reader meets an entry another thread is
        // writing. Slots are picked by the string's identity: a string whose
        // slot another one took is parsed again, for one dictionary lookup,
        // and the table never grows.
        [ThreadStatic] private static PlainParse[] t_plainParses;

        /// <summary>The type-index parse of <paramref name="canonical"/> when
        /// it is a plain descriptor (<see cref="IsPlainTypeIndexGrammar"/>),
        /// or false. A source holds the same string from one edit of its
        /// descriptor to the next, so the answer is kept by the string's
        /// identity and a read of it compares one reference.</summary>
        private static bool TryPlainTypeIndex(string canonical, out SourceType t, out int index, out string povDir)
        {
            // Most other descriptors begin with another letter ("Touchpad",
            // "Gyro", "Motion", "Mouse", "Midi", "IR") and leave here
            // without the table. An empty one reads nothing.
            char first = canonical.Length != 0 ? canonical[0] : '\0';
            if (first != 'B' && first != 'A' && first != 'S' && first != 'P')
            {
                t = SourceType.Unmapped;
                index = 0;
                povDir = null;
                return false;
            }
            var table = t_plainParses ??= new PlainParse[PlainParseSlots];
            ref var entry = ref table[System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(canonical) & (PlainParseSlots - 1)];
            if (!ReferenceEquals(entry.Key, canonical))
            {
                entry.Plain = IsPlainTypeIndexGrammar(canonical)
                    && TryParseTypeIndex(canonical, out entry.Type, out entry.Index, out entry.PovDir);
                if (!entry.Plain)
                {
                    entry.Type = SourceType.Unmapped;
                    entry.Index = 0;
                    entry.PovDir = null;
                }
                entry.Key = canonical;
            }
            t = entry.Type;
            index = entry.Index;
            povDir = entry.PovDir;
            return entry.Plain;
        }

        private static (SourceType T, int Index, string PovDir, bool Ok) ParseTypeIndexUncached(string key)
        {
            string[] parts = key.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return (SourceType.Unmapped, 0, null, false);

            var pt = parts[0].ToLowerInvariant() switch
            {
                "button" => SourceType.Button,
                "axis"   => SourceType.Axis,
                "slider" => SourceType.Slider,
                "pov"    => SourceType.PovDirection,
                _        => SourceType.Unmapped,
            };
            if (pt == SourceType.Unmapped) return (SourceType.Unmapped, 0, null, false);
            if (!int.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int idx))
                return (SourceType.Unmapped, 0, null, false);
            string dir = (pt == SourceType.PovDirection && parts.Length >= 3) ? parts[2] : null;
            return (pt, idx, dir, true);
        }

        /// <summary>Public because the app layer's mapping-grid preview reads
        /// the same hat through it. A second copy of this sector rule drifted
        /// from this one on three points at once (no "Any" member,
        /// case-sensitive names, exclusive instead of inclusive bounds), so
        /// both sides call this one.</summary>
        public static bool PovMatches(int povCentidegrees, string direction)
        {
            // -1 (or any negative) signals POV centered.
            if (povCentidegrees < 0 || string.IsNullOrEmpty(direction)) return false;

            // Normalize to 0..35999.
            int v = ((povCentidegrees % 36000) + 36000) % 36000;
            // "Any" (v26): any direction held. A physical D-pad is always
            // at full deflection when pressed, so this is the Steam edge /
            // click member's read on a dpad host.
            if (string.Equals(direction, "any", StringComparison.OrdinalIgnoreCase))
                return true;
            // Case-insensitive compares instead of ToLowerInvariant: this runs
            // per POV source per tick and the lowercase copy was a per-call
            // allocation on the poll path.
            if (string.Equals(direction, "up", StringComparison.OrdinalIgnoreCase))
                return v >= 31500 || v <= 4500;        // 315°..360°/0°..45°
            if (string.Equals(direction, "right", StringComparison.OrdinalIgnoreCase))
                return v >= 4500 && v <= 13500;        // 45°..135°
            if (string.Equals(direction, "down", StringComparison.OrdinalIgnoreCase))
                return v >= 13500 && v <= 22500;       // 135°..225°
            if (string.Equals(direction, "left", StringComparison.OrdinalIgnoreCase))
                return v >= 22500 && v <= 31500;       // 225°..315°
            // The diagonals a recorded row can name, 22.5° to each side.
            if (string.Equals(direction, "upright", StringComparison.OrdinalIgnoreCase))
                return v >= 2250 && v <= 6750;
            if (string.Equals(direction, "downright", StringComparison.OrdinalIgnoreCase))
                return v >= 11250 && v <= 15750;
            if (string.Equals(direction, "downleft", StringComparison.OrdinalIgnoreCase))
                return v >= 20250 && v <= 24750;
            if (string.Equals(direction, "upleft", StringComparison.OrdinalIgnoreCase))
                return v >= 29250 && v <= 33750;
            return false;
        }

        // ─── Touchpad bool descriptors ─────────────────────────────────

        /// <summary>Resolves every bool-yielding touchpad descriptor form:
        /// "Touchpad N Click" (per-pad Clicked for N &gt; 0), the windowed
        /// click "Touchpad N Click Left|Right|Upper|Lower" (v18), and
        /// "Touchpad N Finger M Down" with the full window grammar
        /// (Left/Right halves, v18 Upper/Lower, the diamond quadrants,
        /// and the 7-token quadrant-in-half compose). Public because the
        /// legacy per-key path (InputManager.MapTouchpadButton) delegates
        /// here: the two were hand-kept twins and diverged on every v18
        /// token, so the mapping-set path and the legacy path disagreed
        /// on the same descriptor (audit 2026-07-17 G1).</summary>
        public static bool ReadTouchpadBool(CustomInputState state, string descriptor)
        {
            if (state == null || string.IsNullOrEmpty(descriptor)) return false;
            string[] parts = SplitTokensCached(descriptor);
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[1], out int padIdx)) return false;

            // "Touchpad N Click Left|Right|Upper|Lower" (v18): the pad's
            // click AND finger 0 inside the window, the composed gate a
            // half-hosted requires_click D-pad needs.
            if (parts.Length == 4 && parts[2].Equals("Click", StringComparison.Ordinal))
            {
                int clickHalf = ParseTouchpadHalf(parts[3]);
                if (clickHalf == TouchpadHalfNone) return false;
                var cpad = GetTouchpad(state, padIdx);
                if (cpad == null || cpad.MaxFingers <= 0) return false;
                if (!cpad.FingerDown[0] || !FingerInTouchpadHalf(cpad, 0, clickHalf)) return false;
                if (padIdx != 0) return cpad.Clicked;
                return state.FirstPadClicked;
            }

            // "Touchpad N Click"
            if (parts.Length == 3 && parts[2].Equals("Click", StringComparison.Ordinal))
            {
                // Canonical pad-0 click rides Buttons[16] (the slot
                // SdlDeviceWrapper populates from SDL_GAMEPAD_BUTTON_TOUCHPAD),
                // apart from a program's device whose button 16 is its own
                // (CustomInputState.FirstPadClicked).
                // Nonzero pads read their own per-pad Clicked, which the
                // wrapper fills from the fork's touchpad-click-as-button
                // recipe (pad 1 = MISC2 on Deck / SC 2026): Workshop imports
                // emit "Touchpad 1 Click" for right-pad clicks, and the old
                // padIdx!=0 bail made every such row permanently false.
                if (padIdx != 0)
                {
                    // Through the shared lookup, which checks both bounds.
                    // This arm checked only the upper one, so a descriptor
                    // carrying a negative pad index indexed the array at
                    // that value and threw. The two arms around it already
                    // read unavailable instead.
                    var npad = GetTouchpad(state, padIdx);
                    return npad != null && npad.Clicked;
                }
                return state.FirstPadClicked;
            }

            // "Touchpad N Finger M Down", plus the region-windowed
            // "... Down Left" / "Down Right" (#9 B-1): contact only while
            // the finger sits in that half of the pad. The windowed forms
            // carry the trackpad-half button groups a Steam config hosts on
            // one half of a single physical pad (B-19) and the mouse_region
            // engage triggers.
            if ((parts.Length == 5 || parts.Length == 6 || parts.Length == 7)
                && parts[2].Equals("Finger", StringComparison.Ordinal)
                && parts[4].Equals("Down", StringComparison.Ordinal))
            {
                int half = TouchpadHalfNone;
                if (parts.Length == 6)
                {
                    half = ParseTouchpadHalf(parts[5]);
                    if (half == TouchpadHalfNone) return false;
                }
                else if (parts.Length == 7)
                {
                    // v18: "Down North Left" composes a diamond quadrant
                    // with the hosting horizontal half (quadrant token
                    // first, half token second).
                    half = ComposeTouchpadWindow(ParseTouchpadHalf(parts[5]),
                        ParseTouchpadHalf(parts[6]));
                    if (half == TouchpadHalfNone) return false;
                }
                if (!int.TryParse(parts[3], out int fingerIdx)) return false;
                var pad = GetTouchpad(state, padIdx);
                if (pad == null) return false;
                if (fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return false;
                return pad.FingerDown[fingerIdx]
                    && FingerInTouchpadHalf(pad, fingerIdx, half);
            }

            return false;
        }

        /// <summary>True for the descriptors <see cref="ReadTouchpadBool"/>
        /// can read as held: a click, a windowed click, or a finger's
        /// contact with or without a window. These are the read's own token
        /// tests on the read's own split, taken without a state.</summary>
        public static bool IsTouchpadBoolDescriptor(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string[] parts = SplitTokensCached(descriptor);
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[1], out int padIdx) || padIdx < 0) return false;

            if (parts[2].Equals("Click", StringComparison.Ordinal))
                return parts.Length == 3
                    || (parts.Length == 4 && ParseTouchpadHalf(parts[3]) != TouchpadHalfNone);

            if ((parts.Length == 5 || parts.Length == 6 || parts.Length == 7)
                && parts[2].Equals("Finger", StringComparison.Ordinal)
                && parts[4].Equals("Down", StringComparison.Ordinal))
            {
                if (parts.Length == 6 && ParseTouchpadHalf(parts[5]) == TouchpadHalfNone) return false;
                if (parts.Length == 7
                    && ComposeTouchpadWindow(ParseTouchpadHalf(parts[5]), ParseTouchpadHalf(parts[6])) == TouchpadHalfNone)
                    return false;
                return int.TryParse(parts[3], out int fingerIdx) && fingerIdx >= 0;
            }
            return false;
        }

        /// <summary>Returns the <see cref="TouchpadInputState"/> for the
        /// requested pad index, or <c>null</c> when the device has no
        /// touchpad or the requested pad index is out of range. Centralizes
        /// the null + bounds guards every touchpad descriptor reader needs.</summary>
        private static TouchpadInputState GetTouchpad(CustomInputState state, int padIdx)
        {
            if (state == null || state.Touchpads == null) return null;
            if (padIdx < 0 || padIdx >= state.Touchpads.Length) return null;
            return state.Touchpads[padIdx];
        }

        // ─── Touchpad axis descriptors ──────────────────────────────────
        //
        // "Touchpad N Finger M X" / "Touchpad N Finger M Y" — physical finger
        // X/Y as an axis source. Pressure variants ("Pressure") return the
        // pressure scalar where supported. Lets the touchpad output path
        // (and any future user mapping of finger position to other targets)
        // participate in multi-source rows the same way stick axes do.
        //
        // CustomInputState.TouchpadFingers layout matches the legacy passthrough
        // reader in InputManager: [F0.X, F0.Y, F0.Pressure, F1.X, F1.Y,
        // F1.Pressure]. So finger M's X index is M*3, Y index is M*3+1.

        /// <summary>Per-(deviceGuid, finger, axis) delta tracker for the
        /// touchpad bipolar reader. Touchpad X/Y feeding a bipolar target
        /// (notably KBM mouse X/Y) reads as a relative-motion delta, not as
        /// absolute pad position. The state machine here remembers the
        /// previous frame's position so the bipolar reader can return
        /// (current - previous), and seeds itself on every fresh touch-down
        /// so a re-touch doesn't generate a jump. Lifted finger collapses
        /// the entry back to "needs seeding."</summary>
        // One object per tracked axis, updated in place under its own lock.
        // As a struct it was put back in the table on every poll while a
        // finger moved, and the table made a new node for it each time.
        private sealed class TouchpadAxisDelta
        {
            public float PrevValue;
            // Poll-frame gate: the delta is (current - previous) with
            // previous updated on compute, so the first reader consumed the
            // movement and a second row on the same (slot, finger, axis)
            // read a permanent ~0. Compute once per poll, re-serve within it.
            public ulong FrameSeq;
            public float FrameDelta;

            // A movement being spent over the reference pass's time, and
            // how much of that time is left to it. Unused at the reference
            // rate.
            public float Held;
            public double HoldSecondsLeft;

            /// <summary>What a pass spends of the finger's movement. A
            /// scroll row reads the movement as a deflection and its wheel
            /// turns by deflection times time, so a movement is worth the
            /// length of the pass that saw it. At
            /// <see cref="ReferencePassHz"/> that is the movement itself. At
            /// any other rate (<paramref name="passSeconds"/> above 0) the
            /// movement is spent over the reference pass's time, which a
            /// shorter pass holds it for and a longer one has in it: read as
            /// it came, a movement at 10000 passes a second turned the wheel a
            /// tenth as far, and one at 125 eight times as far.</summary>
            public float Spend(float moved, double passSeconds)
            {
                if (passSeconds <= 0 && HoldSecondsLeft <= 0) return moved;
                double pass = passSeconds > 0 ? passSeconds : ReferencePassSeconds;
                if (moved != 0f)
                {
                    // What the last movement had left to spend goes on with
                    // this one, so none of the finger's travel is dropped.
                    Held = moved + (float)(Held * (HoldSecondsLeft / ReferencePassSeconds));
                    HoldSecondsLeft = ReferencePassSeconds;
                }
                if (HoldSecondsLeft <= 0) return 0f;
                double spent = Math.Min(HoldSecondsLeft, pass);
                HoldSecondsLeft -= spent;
                return (float)(Held * (spent / pass));
            }
        }

        // Tuple key: the composed string version allocated on every
        // relative-delta read (poll path). See the device component's note
        // at the key site (round 34).
        private static readonly ConcurrentDictionary<(int Slot, string Device, int Pad, int Finger, int Axis, int Half), TouchpadAxisDelta> _touchpadDeltas = new();

        /// <summary>Per-frame multiplier applied to (current - previous)
        /// touchpad position to convert pad fraction into bipolar source
        /// magnitude. Calibrated to match the proven DualSenseY-v2
        /// touchpad-as-mouse model (see
        /// <c>GitHub/DualSenseY-v2/source/keyboardMouseMapper.cpp:76-102</c>):
        /// the DualSense touchpad reports raw deltas in a 1920×1080
        /// native-pixel space, and DualSenseY-v2 maps 1 native pad-pixel
        /// directly to 1 cursor pixel at sensitivity = 1.0. SDL3
        /// normalizes touchpad position to [0..1], so 1920 native pixels
        /// = 1.0 SDL units. We need
        /// <c>bipolar × KbmMouseSensitivity = native_pixel_delta</c>,
        /// where <c>KbmMouseSensitivity = 15</c>
        /// (see <c>KeyboardMouseVirtualController.cs:38</c>), giving
        /// <c>scale = 1920 / 15 ≈ 128</c>. A full horizontal pad sweep
        /// at sensitivity 1.0 moves the cursor 1920 pixels, matching a
        /// typical laptop trackpad's non-accelerated feel. Users dial
        /// further via the Touchpad group's per-axis Mouse Sensitivity
        /// multipliers and per-row sensitivity curves.
        /// <para>Steam Controller 2026 and other touchpads with
        /// different native resolutions still feel intuitive: SDL3
        /// normalizes every pad to [0..1] before this scale applies,
        /// so the cursor-delta-per-pad-fraction is constant regardless
        /// of the source pad's native pixel resolution.</para></summary>
        private const float TouchpadDeltaScale = 128f;

        /// <summary>Returns the relative-motion delta of a touchpad finger
        /// axis as bipolar [-1..+1]. Used by ReadAsBipolar so touchpad-to-
        /// mouse mappings behave like a real trackpad (finger motion →
        /// proportional cursor motion) instead of absolute position
        /// (holding finger at edge → cursor pegged to that edge at max
        /// speed). Pressure (axisOffset == 2) bypasses delta and returns
        /// the raw [0..1] magnitude — pressure is a unipolar level,
        /// recentering it at 0.5 was nonsense.
        /// <para>Behavior:</para>
        /// <list type="bullet">
        /// <item>Finger not in contact: return 0, mark state as needs-seeding.</item>
        /// <item>First frame after touch-down: seed prev=current, return 0
        /// (no jump on re-touch).</item>
        /// <item>Subsequent frames: return (current - prev) * scale,
        /// clamped to [-1, +1], and update prev=current.</item>
        /// </list>
        /// <para>State is keyed by (slot, effective device, pad, finger,
        /// axis, half window), so two slots or two half windows on one
        /// finger keep their own previous position. Selected by <c>ReadAsBipolar</c> only when its caller flags
        /// the target as relative-motion (KBM mouse / scroll). Absolute-
        /// position targets — touchpad-output passthrough, stick axes,
        /// extended axes — go through <c>TryReadTouchpadAxisAbsolute</c>
        /// instead.</para></summary>
        private static bool TryReadTouchpadAxis(CustomInputState state, MappingSource src, string descriptor, int slotIndex, string evaluatedDeviceGuid, out float bipolar)
        {
            bipolar = 0f;
            if (!TryParseTouchpadAxis(descriptor, out int padIdx, out int fingerIdx, out int axisOffset, out int half))
                return false;
            var pad = GetTouchpad(state, padIdx);
            if (pad == null) return false;
            if (fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return false;

            string deviceGuid = src?.DeviceGuid ?? string.Empty;
            // Key includes slotIndex so two slots sharing one physical touchpad
            // track their own previous-frame position, matching the slot-keyed
            // TouchpadMouseSettingsProvider lookup below. Without it the slot
            // evaluated first each frame overwrites PrevValue and the second
            // slot reads a zero delta. The half window joins the key so a
            // "X Left" row and a whole-pad "X" row on the same finger keep
            // independent previous-frame state (#9 B-1).
            // EFFECTIVE device guid, not the raw src.DeviceGuid. A
            // device-free source on a multi-device slot is evaluated once
            // per device each poll, so keying on the empty raw guid gave
            // both devices ONE tracker and the second device's delta was
            // measured against the first device's previous position (round 34).
            // The pad's cursor-feel card, same (slot, device, pad) key the
            // region read uses. Acceleration is Simple-profile-only on BOTH
            // lanes: the Trackpad profile replaces it and the card hides the
            // slider there, so applying the leftover value here would run an
            // invisible setting the user can neither see nor clear. Round 40
            // found this lane ignoring the profile and doing exactly that.
            var tpFeel = TouchpadMouseSettingsProvider?.Invoke(
                slotIndex, string.IsNullOrEmpty(deviceGuid) ? (evaluatedDeviceGuid ?? "") : deviceGuid,
                padIdx);
            float padAccel = (tpFeel != null
                && !string.Equals(tpFeel.PointerResponse, "Trackpad", StringComparison.Ordinal))
                ? tpFeel.MouseAcceleration : 0f;

            string trackerDevice = string.IsNullOrEmpty(deviceGuid) ? (evaluatedDeviceGuid ?? "") : deviceGuid;
            var key = (slotIndex, trackerDevice, padIdx, fingerIdx, axisOffset, half);

            // Lifted finger → reset delta tracker, return 0. A finger
            // outside the descriptor's half window gates the same way
            // (#9 B-1, "relative-delta reads gate per-sample"): no delta is
            // produced while outside, and dropping the tracker entry makes
            // re-entry seed fresh, so crossing back into the half never
            // manufactures a jump.
            if (!pad.FingerDown[fingerIdx] || !FingerInTouchpadWindowForAxis(pad, fingerIdx, half, axisOffset))
            {
                _touchpadDeltas.TryRemove(key, out _);
                // A lifted finger reads 0. The feel chain (acceleration,
                // then curve/range shaping) maps 0 to 0, so it is not run.
                return true;
            }

            float raw = axisOffset switch
            {
                0 => pad.FingerX[fingerIdx],
                1 => pad.FingerY[fingerIdx],
                2 => pad.FingerPressure[fingerIdx],
                _ => 0f
            }; // [0..1]

            // Pressure is unipolar — pass it through directly (no delta,
            // no recentering) so a pressure → axis mapping reads the
            // actual pressure magnitude.
            if (axisOffset == 2)
            {
                float pr239 = raw < 0f ? 0f : (raw > 1f ? 1f : raw);
                bipolar = ApplySyntheticPressure(pad, fingerIdx, pr239,
                    EffectiveDeviceGuid(src, evaluatedDeviceGuid), slotIndex, padIdx);
                return true;
            }

            // X / Y → delta from previous poll. Seed on first contact.
            // Looked up with no factory: one that captured the sample was
            // built on every read, whether or not it added anything.
            if (!_touchpadDeltas.TryGetValue(key, out var prev))
            {
                _touchpadDeltas[key] = new TouchpadAxisDelta { PrevValue = raw, FrameSeq = _pollFrameSeq };
                // The seed frame reads 0, which the feel chain leaves at 0.
                return true;
            }
            float delta;
            // A preview on the UI thread reads the same tracker as the
            // polling thread, so the three fields change together.
            lock (prev)
            {
                if (prev.FrameSeq == _pollFrameSeq)
                {
                    // Second row on this (slot, finger, axis) in the same poll:
                    // re-serve the delta instead of consuming it to ~0.
                    delta = prev.FrameDelta;
                }
                else
                {
                    delta = prev.Spend(raw - prev.PrevValue, _passSeconds);
                    prev.PrevValue = raw;
                    prev.FrameSeq = _pollFrameSeq;
                    prev.FrameDelta = delta;
                }
            }

            // Y sign: return the RAW delta in SDL convention (raw_y=0 at top,
            // so finger-DOWN → positive delta). DO NOT flip Y here. The KbmMouseY
            // and KbmScroll paths in Step 3 already NegateAxis the evaluator's
            // output — they explicitly document the contract "the evaluator
            // returns SDL convention (positive = down)" (InputManager.Step3.
            // UpdateOutputStates) — and the KBM virtual controller negates once
            // more into screen-Y. A stick → KbmMouseY source rides exactly those
            // two negations. An extra flip here made the touchpad path negate a
            // third time, so finger-up drove the cursor DOWN. X needs no negate
            // at any layer and is already correct.

            // Per-(slot, pad) mouse tuning: sensitivity multiplier per
            // axis plus optional invert. Slot-keyed so two slots sharing
            // the same physical touchpad can carry independent tuning.
            // Falls back to 1.0× / non-inverted when the provider isn't
            // wired (engine standalone tests, early startup before
            // InputService binds).
            // EffectiveDeviceGuid, not the bare source guid. This is the
            // contract the NOTE above EffectiveDeviceGuid states for every
            // provider lookup: an empty source guid is the documented "the
            // device on this slot" form that the Workshop translator emits,
            // and the providers are keyed by a CONCRETE guid. Passing the bare
            // value made Touchpad group Mouse Sensitivity X/Y and Invert X/Y
            // inert on every device-free row, which is all of them on an
            // imported profile. The sibling ApplySyntheticPressure call fifty
            // lines up already resolves it this way.
            var tpSettings = TouchpadMouseSettingsProvider?.Invoke(
                slotIndex, EffectiveDeviceGuid(src, evaluatedDeviceGuid), padIdx);
            float sens = (axisOffset == 0)
                ? (tpSettings?.MouseSensitivityX ?? 1.0f)
                : (tpSettings?.MouseSensitivityY ?? 1.0f);
            bool invert = (axisOffset == 0)
                ? (tpSettings?.MouseInvertX ?? false)
                : (tpSettings?.MouseInvertY ?? false);
            if (invert) delta = -delta;

            // The mouse target counts touch motion on its own rate lane
            // (ReadTouchpadMouseCounts), so contributing here too would move
            // the cursor twice. Only THIS relative branch is scoped: the
            // absolute variant serves stick and extended-axis targets and is
            // untouched.
            if (_suppressTouchForMouseLane) { bipolar = 0f; return true; }
            bipolar = delta * TouchpadDeltaScale * sens;
            // Generic per-source Sensitivity (#9 B-13) multiplies the delta
            // on top of the slot-level Touchpad group tuning, so per-row touch
            // sensitivity from a workshop config (or the row's slider) acts
            // exactly here, before the same clamp the base read had. A delta
            // under a positive multiplier is sign-neutral, and the != 1 guard
            // keeps the default bit-identical to the unscaled read.
            float rowSens = src != null ? PerSourceSensitivity(src) : 1f;
            if (rowSens != 1f) bipolar *= rowSens;
            if (bipolar < -1f) bipolar = -1f;
            else if (bipolar > 1f) bipolar = 1f;
            // Feel chain: the pad's acceleration, the per-source
            // acceleration, then curve/range shaping. Every knob defaults
            // off, so the default reads through unchanged.
            bipolar = ApplyTouchpadFeel(src, bipolar, padAccel);
            return true;
        }

        /// <summary>Returns finger position as bipolar [-1..+1] without
        /// delta tracking. Used by ReadAsBipolar for absolute-position
        /// targets — touchpad-output passthrough, stick axes, extended
        /// axes. SDL touchpad X/Y is reported as [0..1] (top/left = 0,
        /// bottom/right = 1); this reader maps that to [-1..+1] directly
        /// so a DualSense touchpad → DualSense virtual touchpad
        /// passthrough preserves SDL's convention end-to-end. No Y flip
        /// here, and none belongs here: the per-target Y sign is applied
        /// downstream, per consumer. The stick path negates Y in
        /// <c>InputManager.WriteBipolarAxisTarget</c> (finger-up →
        /// stick-up); the touchpad→touchpad passthrough keeps SDL's top=0
        /// as-is; the KBM mouse / scroll path negates in Step 3 plus the
        /// virtual controller. A Y flip added here would corrupt ALL of
        /// them at once — keep this a faithful [0..1] → [-1..+1] pass.
        /// Pressure (axisOffset == 2) is unipolar, kept as
        /// [0..1] without recentering. Pressure isn't a signed axis.
        /// Returns 0 when the finger is not in contact (the caller's
        /// gating wrapper usually filters us out first, but this is
        /// the right defensive default).
        /// <para>Generic per-source Sensitivity (#9 B-13) scales the
        /// recentered X/Y position (deviation-from-center, the same
        /// origin the bipolar Axis leg uses) so the slider the widened
        /// predicate reveals is live on stick / passthrough targets
        /// too, not only on the mouse-delta path. Pressure is never
        /// scaled. 1.0 stays bit-identical.</para></summary>
        private static bool TryReadTouchpadAxisAbsolute(CustomInputState state, MappingSource src, string descriptor, string evaluatedDeviceGuid, out float bipolar, int slotIndex = -1)
        {
            bipolar = 0f;
            if (!TryParseTouchpadAxis(descriptor, out int padIdx, out int fingerIdx, out int axisOffset, out int half))
                return false;
            var pad = GetTouchpad(state, padIdx);
            if (pad == null) return false;
            if (fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return false;
            if (!pad.FingerDown[fingerIdx]) return true; // bipolar already 0
            // Half-windowed source with the finger outside its half:
            // neutral, exactly like a lifted finger (#9 B-1). Pressure
            // zones resolve exclusively (#239).
            if (!FingerInTouchpadWindowForAxis(pad, fingerIdx, half, axisOffset)) return true;
            float raw = axisOffset switch
            {
                0 => pad.FingerX[fingerIdx],
                1 => pad.FingerY[fingerIdx],
                2 => pad.FingerPressure[fingerIdx],
                _ => 0f
            };
            if (raw < 0f) raw = 0f; else if (raw > 1f) raw = 1f;
            if (axisOffset == 2)
            {
                bipolar = ApplySyntheticPressure(pad, fingerIdx, raw,
                    EffectiveDeviceGuid(src, evaluatedDeviceGuid), slotIndex, padIdx);
                return true;
            }
            // Windowed X re-normalizes its half to the full range so the
            // half behaves as a complete miniature pad (#9 B-1); Y and
            // whole-pad X pass through.
            raw = RenormalizeTouchpadHalf(raw, axisOffset, half);
            bipolar = raw * 2f - 1f;
            float rowSens = src != null ? PerSourceSensitivity(src) : 1f;
            if (rowSens != 1f)
            {
                bipolar *= rowSens;
                if (bipolar < -1f) bipolar = -1f;
                else if (bipolar > 1f) bipolar = 1f;
            }
            // v18: the absolute lane (trackpad-as-stick, halves included)
            // carries the same per-source smoothing + curve/range channel
            // the generic bipolar tail applies. Defaults are pass-through.
            if (src != null)
            {
                bipolar = ApplyCurveRangeShaping(bipolar, src);
            }
            return true;
        }

        /// <summary>Returns finger position as unipolar [0..1]. Used by
        /// ReadAsUnipolar so a touchpad axis feeding a trigger target reads
        /// the raw position. Returns 0 when the finger is not in contact.
        /// <para>Generic per-source Sensitivity (#9 B-13) scales the X/Y
        /// position magnitude-from-zero, the same origin the unipolar
        /// Slider leg uses, then re-clamps. Pressure is never scaled.
        /// 1.0 stays bit-identical.</para></summary>
        private static bool TryReadTouchpadAxisRaw(CustomInputState state, MappingSource src, string descriptor, out float unipolar, int slotIndex = -1, string effectiveDeviceGuid = null)
        {
            unipolar = 0f;
            if (!TryParseTouchpadAxis(descriptor, out int padIdx, out int fingerIdx, out int axisOffset, out int half))
                return false;
            var pad = GetTouchpad(state, padIdx);
            if (pad == null) return false;
            if (fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return false;
            if (!pad.FingerDown[fingerIdx]) return true; // unipolar already 0
            // Outside the descriptor's half window: neutral (#9 B-1).
            // Pressure zones resolve exclusively (#239).
            if (!FingerInTouchpadWindowForAxis(pad, fingerIdx, half, axisOffset)) return true;
            float raw = axisOffset switch
            {
                0 => pad.FingerX[fingerIdx],
                1 => pad.FingerY[fingerIdx],
                2 => pad.FingerPressure[fingerIdx],
                _ => 0f
            };
            if (raw < 0f) raw = 0f; else if (raw > 1f) raw = 1f;
            raw = RenormalizeTouchpadHalf(raw, axisOffset, half);
            if (axisOffset == 2)
                raw = ApplySyntheticPressure(pad, fingerIdx, raw,
                    effectiveDeviceGuid ?? src?.DeviceGuid ?? "", slotIndex, padIdx);
            unipolar = raw;
            if (axisOffset != 2)
            {
                // v18: unipolar twin of the absolute lane's shaping (the
                // rowSens block below ends by clamping; shaping runs at
                // the method tail on the clamped value).
                float rowSens = src != null ? PerSourceSensitivity(src) : 1f;
                if (rowSens != 1f)
                {
                    unipolar *= rowSens;
                    if (unipolar < 0f) unipolar = 0f;
                    else if (unipolar > 1f) unipolar = 1f;
                }
                if (src != null) unipolar = ApplyCurveRangeShaping(unipolar, src);
            }
            return true;
        }

        /// <summary>Parses "Touchpad N Finger M X" / "...Y" / "...Pressure",
        /// plus the region-windowed half variants "... X Left" / "X Right" /
        /// "Y Left" / "Y Right" (#9 B-1: Steam splits a single physical
        /// trackpad into left/right halves; the windowed source reads the
        /// finger coordinate only while the finger is in that half).
        /// <paramref name="axisOffset"/> = 0 for X, 1 for Y, 2 for Pressure.
        /// <paramref name="half"/> = <see cref="TouchpadHalfNone"/> for the
        /// classic whole-pad form, <see cref="TouchpadHalfLeft"/> /
        /// <see cref="TouchpadHalfRight"/> for the windowed forms. Pressure
        /// has no windowed variant (the halves model Steam's surface split,
        /// and pressure is a physical magnitude, not a position).
        /// Returns false for "Click" / "Down" / unrecognized formats.</summary>
        private static bool TryParseTouchpadAxis(string descriptor,
            out int padIdx, out int fingerIdx, out int axisOffset, out int half)
        {
            padIdx = 0; fingerIdx = 0; axisOffset = -1; half = TouchpadHalfNone;
            string[] parts = SplitTokensCached(descriptor);
            // Expected: "Touchpad N Finger M X|Y|Pressure" (5 parts) or
            // "Touchpad N Finger M X|Y Left|Right" (6 parts).
            if (parts.Length != 5 && parts.Length != 6) return false;
            if (!parts[0].Equals("Touchpad", StringComparison.Ordinal)) return false;
            if (!int.TryParse(parts[1], out padIdx)) return false;
            if (!parts[2].Equals("Finger", StringComparison.Ordinal)) return false;
            if (!int.TryParse(parts[3], out fingerIdx)) return false;
            axisOffset = parts[4] switch
            {
                "X"        => 0,
                "Y"        => 1,
                "Pressure" => 2,
                _          => -1,
            };
            if (axisOffset < 0) return false;
            if (parts.Length == 6)
            {
                // Windowed Pressure (#239): the zone tokens gate the
                // pressure read to a region of the pad, the DS2/DS3
                // pressure-button surface. Quadrant tokens and Center on
                // a Pressure axis resolve through the EXCLUSIVE five-zone
                // resolver (center carved out of the diamond), because the
                // DS3-sim contract is one zone per finger. X/Y axes keep
                // the plain overlapping window geometry (v18 clicks).
                half = ParseTouchpadHalf(parts[5]);
                if (half == TouchpadHalfNone && axisOffset == 2
                    && parts[5].Equals("Center", StringComparison.Ordinal))
                    half = TouchpadZoneCenter;
                return half != TouchpadHalfNone;
            }
            return true;
        }

        // ─── Touchpad half windows (#9 B-1) ────────────────────────────
        //
        // Steam Input splits a single physical trackpad (DualShock 4 /
        // DualSense: SDL registers exactly ONE touchpad,
        // SDL_hidapi_ps4.c:743 / SDL_hidapi_ps5.c:858 at 7bd9f13988) into left_trackpad /
        // right_trackpad halves. The windowed descriptors mirror that: the
        // source is live only while the finger sits in its half (X < 0.5 =
        // Left, X >= 0.5 = Right), absolute X reads re-normalize the half to
        // the full range, and the relative-delta read gates per sample.

        internal const int TouchpadHalfNone = 0;
        internal const int TouchpadHalfLeft = 1;
        internal const int TouchpadHalfRight = 2;
        // v18: vertical halves (Steam four_buttons N/S cells and any
        // future vertical split) and the diagonal diamond quadrants
        // (Steam's four_buttons zones: |dy| vs |dx| around the region
        // center, exactly the ABXY diamond geometry).
        internal const int TouchpadHalfUpper = 3;
        internal const int TouchpadHalfLower = 4;
        internal const int TouchpadQuadNorth = 5;
        internal const int TouchpadQuadSouth = 6;
        internal const int TouchpadQuadEast = 7;
        internal const int TouchpadQuadWest = 8;
        // Composed quadrant-in-half codes (v18): the quadrant test runs
        // against the HALF's own center (0.25 / 0.75), so a four_buttons
        // group hosted on one half of a single physical pad keeps Steam's
        // diamond geometry inside that half. Layout: 9 + (quad - North)
        // + (right ? 4 : 0).
        internal const int TouchpadQuadComposedBase = 9;

        // Center zone (#239, pressure-axis grammar only): the radial
        // center region of the five-zone DS3-sim layout. Pressure reads
        // with a quadrant token OR this code resolve the finger's zone
        // EXCLUSIVELY (center wins inside the radius, the diamond
        // quadrants split the rest), so a center press never also fires
        // an outer zone the way overlapping click windows would.
        internal const int TouchpadZoneCenter = 17;

        /// <summary>Normalized center-zone radius for the five-zone
        /// pressure layout: distance from pad center (0.5, 0.5) at or
        /// under this = Center. 0.25 puts the center button at half the
        /// pad's half-width, the Steam five-button pad proportion.</summary>
        internal const float FiveZoneCenterRadius = 0.25f;

        /// <summary>Resolves a finger position to its EXCLUSIVE five-zone
        /// code (#239): TouchpadZoneCenter inside the radius, else the
        /// diamond quadrant (|dy| vs |dx| around pad center, the v18
        /// four_buttons geometry).</summary>
        internal static int ResolveFiveZone(float x, float y)
        {
            float dx = x - 0.5f, dy = y - 0.5f;
            if (dx * dx + dy * dy <= FiveZoneCenterRadius * FiveZoneCenterRadius)
                return TouchpadZoneCenter;
            if (Math.Abs(dy) >= Math.Abs(dx))
                return dy < 0 ? TouchpadQuadNorth : TouchpadQuadSouth;
            return dx < 0 ? TouchpadQuadWest : TouchpadQuadEast;
        }

        private static int ParseTouchpadHalf(string token) => token switch
        {
            "Left"  => TouchpadHalfLeft,
            "Right" => TouchpadHalfRight,
            "Upper" => TouchpadHalfUpper,
            "Lower" => TouchpadHalfLower,
            "North" => TouchpadQuadNorth,
            "South" => TouchpadQuadSouth,
            "East"  => TouchpadQuadEast,
            "West"  => TouchpadQuadWest,
            _       => TouchpadHalfNone,
        };

        /// <summary>Composes a quadrant window with a Left/Right half into
        /// one window code, or returns None for combinations outside the
        /// grammar (only quadrant + horizontal half composes).</summary>
        private static int ComposeTouchpadWindow(int quad, int half)
        {
            if (quad < TouchpadQuadNorth || quad > TouchpadQuadWest) return TouchpadHalfNone;
            if (half != TouchpadHalfLeft && half != TouchpadHalfRight) return TouchpadHalfNone;
            return TouchpadQuadComposedBase + (quad - TouchpadQuadNorth)
                + (half == TouchpadHalfRight ? 4 : 0);
        }

        /// <summary>The diamond quadrant test (v18): vertical cells own the
        /// |dy| &gt;= |dx| region, horizontal cells the |dx| &gt; |dy|
        /// remainder, so the four quadrants partition the region
        /// exhaustively with the diagonal boundaries Steam's four_buttons
        /// zones use.</summary>
        private static bool InTouchpadQuadrant(float x, float y, float cx, int quad)
        {
            float dx = x - cx;
            float dy = y - 0.5f;
            float adx = dx < 0f ? -dx : dx;
            float ady = dy < 0f ? -dy : dy;
            return quad switch
            {
                TouchpadQuadNorth => dy < 0f && ady >= adx,
                TouchpadQuadSouth => dy >= 0f && ady >= adx,
                TouchpadQuadEast  => dx >= 0f && adx > ady,
                TouchpadQuadWest  => dx < 0f && adx > ady,
                _ => false,
            };
        }

        /// <summary>True when the finger sits inside the descriptor's
        /// window (always true for the whole-pad form). The boundary finger
        /// X == 0.5 belongs to the Right half, matching the parse-time
        /// convention documented on <see cref="TryParseTouchpadAxis"/>;
        /// Y == 0.5 belongs to Lower the same way.</summary>
        private static bool FingerInTouchpadHalf(TouchpadInputState pad, int fingerIdx, int half)
        {
            float x = pad.FingerX[fingerIdx];
            float y = pad.FingerY[fingerIdx];
            switch (half)
            {
                case TouchpadHalfLeft: return x < 0.5f;
                case TouchpadHalfRight: return x >= 0.5f;
                case TouchpadHalfUpper: return y < 0.5f;
                case TouchpadHalfLower: return y >= 0.5f;
                case TouchpadQuadNorth:
                case TouchpadQuadSouth:
                case TouchpadQuadEast:
                case TouchpadQuadWest:
                    return InTouchpadQuadrant(x, y, 0.5f, half);
                default:
                    if (half >= TouchpadQuadComposedBase && half < TouchpadQuadComposedBase + 8)
                    {
                        int rel = half - TouchpadQuadComposedBase;
                        bool right = rel >= 4;
                        if (right ? x < 0.5f : x >= 0.5f) return false;
                        return InTouchpadQuadrant(x, y, right ? 0.75f : 0.25f,
                            TouchpadQuadNorth + (rel & 3));
                    }
                    return true;
            }
        }

        /// <summary>True when the finger a touchpad finger X or Y source reads
        /// is down inside the source's window, the gate
        /// <see cref="ReadTouchpadMouseCounts"/> applies before it moves the
        /// cursor. A finger resting outside an "X Left" source's half is no
        /// contact for that source.</summary>
        public static bool TouchpadMouseFingerEngaged(CustomInputState state, string descriptor)
        {
            if (state == null || !TryParseTouchpadAxis(CanonicalDescriptor(descriptor),
                    out int padIdx, out int fingerIdx, out int axisOffset, out int half))
                return false;
            if (axisOffset != 0 && axisOffset != 1) return false;
            var pad = GetTouchpad(state, padIdx);
            if (pad?.FingerDown == null || fingerIdx < 0 || fingerIdx >= pad.FingerDown.Length)
                return false;
            return pad.FingerDown[fingerIdx] && FingerInTouchpadWindowForAxis(pad, fingerIdx, half, axisOffset);
        }

        /// <summary>Window membership for AXIS reads (#239 refinement of
        /// <see cref="FingerInTouchpadHalf"/>): a PRESSURE axis with a
        /// quadrant or Center window resolves through the EXCLUSIVE
        /// five-zone resolver (one zone per finger, the DS3-sim
        /// contract), while X/Y axes and half windows keep the plain
        /// overlapping geometry the v18 click windows use.</summary>
        private static bool FingerInTouchpadWindowForAxis(
            TouchpadInputState pad, int fingerIdx, int half, int axisOffset)
        {
            bool fiveZoneCode = half == TouchpadZoneCenter
                || half == TouchpadQuadNorth || half == TouchpadQuadSouth
                || half == TouchpadQuadEast || half == TouchpadQuadWest;
            if (axisOffset == 2 && fiveZoneCode)
                return ResolveFiveZone(pad.FingerX[fingerIdx], pad.FingerY[fingerIdx]) == half;
            if (half == TouchpadZoneCenter)
                return ResolveFiveZone(pad.FingerX[fingerIdx], pad.FingerY[fingerIdx])
                    == TouchpadZoneCenter;
            return FingerInTouchpadHalf(pad, fingerIdx, half);
        }

        /// <summary>Re-normalizes a raw finger coordinate inside a half
        /// window to the full [0..1] range ("absolute reads clamp to the
        /// half re-normalized"): Left maps X [0..0.5] onto [0..1], Right
        /// maps [0.5..1]; Upper / Lower do the same for Y (v18). The
        /// cross coordinate (and whole-pad reads, and the bool-only
        /// quadrant windows) pass through unchanged.</summary>
        private static float RenormalizeTouchpadHalf(float raw, int axisOffset, int half)
        {
            float v;
            if (axisOffset == 0 && (half == TouchpadHalfLeft || half == TouchpadHalfRight))
                v = half == TouchpadHalfLeft ? raw * 2f : (raw - 0.5f) * 2f;
            else if (axisOffset == 1 && (half == TouchpadHalfUpper || half == TouchpadHalfLower))
                v = half == TouchpadHalfUpper ? raw * 2f : (raw - 0.5f) * 2f;
            else
                return raw;
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        // ─── Touchpad finger ring (translator v26) ─────────────────────
        //
        // "Touchpad N Finger M Ring[ Left|Right]": the finger position's
        // distance from the surface center, [0..1] where 1 = the near
        // edge midpoint (corners clamp), the trackpad twin of the v17
        // "Gamepad ...StickRing" family and the read Steam's
        // edge_binding_radius / edge_binding_invert geometry keys
        // describe on trackpad-hosted groups. The bool read consumes the
        // source flags exactly like the stick ring: DeadZone percent is
        // the ring RADIUS and Invert selects the INNER ring. No rest
        // floor is needed here: the gate is the finger contact itself
        // (no touch = no fire; a centered touch IS inside every inner
        // ring, which is Steam's own edge-invert semantics). On a
        // half-windowed form the ring is measured inside the half's own
        // renormalized square, matching how every other windowed read
        // treats the half as its own surface.

        private static bool TryParseTouchpadRing(string descriptor,
            out int padIdx, out int fingerIdx, out int half)
        {
            padIdx = 0; fingerIdx = 0; half = TouchpadHalfNone;
            string[] parts = SplitTokensCached(descriptor);
            if (parts.Length != 5 && parts.Length != 6) return false;
            if (!parts[0].Equals("Touchpad", StringComparison.Ordinal)) return false;
            if (!int.TryParse(parts[1], out padIdx)) return false;
            if (!parts[2].Equals("Finger", StringComparison.Ordinal)) return false;
            if (!int.TryParse(parts[3], out fingerIdx)) return false;
            if (!parts[4].Equals("Ring", StringComparison.Ordinal)) return false;
            if (parts.Length == 6)
            {
                half = ParseTouchpadHalf(parts[5]);
                return half == TouchpadHalfLeft || half == TouchpadHalfRight
                    || half == TouchpadHalfUpper || half == TouchpadHalfLower;
            }
            return true;
        }

        /// <summary>The ring magnitude: 0 when the finger is up or outside
        /// the window, else the distance from the (window) center scaled so
        /// the near edge midpoint = 1, clamped.</summary>
        private static float ReadTouchpadRingMagnitude(CustomInputState state,
            int padIdx, int fingerIdx, int half)
        {
            var pads = state?.Touchpads;
            if (pads == null || padIdx < 0 || padIdx >= pads.Length) return 0f;
            var pad = pads[padIdx];
            if (pad == null || fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return 0f;
            if (!pad.FingerDown[fingerIdx]) return 0f;
            if (!FingerInTouchpadHalf(pad, fingerIdx, half)) return 0f;
            float x = RenormalizeTouchpadHalf(pad.FingerX[fingerIdx], 0, half);
            float y = RenormalizeTouchpadHalf(pad.FingerY[fingerIdx], 1, half);
            float dx = (x - 0.5f) * 2f;
            float dy = (y - 0.5f) * 2f;
            float mag = (float)Math.Sqrt(dx * dx + dy * dy);
            return mag > 1f ? 1f : mag;
        }

        /// <summary>The ring bool read, the stick-ring contract on the
        /// touch surface: outer = touching at or past the radius, inner
        /// (Invert) = touching inside it.</summary>
        private static bool ReadTouchpadRingBool(CustomInputState state, MappingSource src,
            int padIdx, int fingerIdx, int half, int globalThresholdPercent)
        {
            var pads = state?.Touchpads;
            if (pads == null || padIdx < 0 || padIdx >= pads.Length) return false;
            var pad = pads[padIdx];
            if (pad == null || fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return false;
            if (!pad.FingerDown[fingerIdx]) return false;
            if (!FingerInTouchpadHalf(pad, fingerIdx, half)) return false;
            float mag = ReadTouchpadRingMagnitude(state, padIdx, fingerIdx, half);
            int radiusPct = EffectiveThresholdPercent(src, globalThresholdPercent);
            float r01 = Math.Max(radiusPct, 1) / 100f;
            return src.Invert ? mag <= r01 : mag >= r01;
        }

        // ─── Absolute touchpad pointer (#9 B-15) ───────────────────────
        //
        // "Touchpad N Pointer X|Y[ Left|Right]": finger 0's ABSOLUTE
        // position on the pad (or on a region-windowed half), the
        // touchpad twin of the Wii "IR Pointer X/Y" family. On a
        // KbmMouseX/Y row Step 3 routes it to KbmRawState.MouseAbs*
        // (SetCursorPos, the Touchmote idiom) instead of the delta lane,
        // so touching the pad warps the cursor to the matching screen
        // position. Steam's construct with the same semantics is the
        // mouse_region group mode ("treats the pad as a 1:1 map to
        // screen space, so touching a particular place on the pad will
        // always put the cursor in the same place on the screen",
        // Steamworks Input Source Modes doc). Finger 0 only: the first
        // contact owns the pointer, matching the finger the translator's
        // relative-mouse rows read.

        /// <summary>True for the absolute-pointer descriptors
        /// <c>"Touchpad N Pointer X/Y"</c> plus the region-windowed
        /// half forms <c>"... X Left"</c> etc. (#9 B-15).</summary>
        public static bool IsTouchpadPointerDescriptor(string descriptor)
            => TryParseTouchpadPointer(descriptor, out _, out _, out _);

        /// <summary>Parses <c>"Touchpad N Pointer X|Y"</c> (4 parts) or
        /// <c>"Touchpad N Pointer X|Y Left|Right"</c> (5 parts).
        /// <paramref name="axisOffset"/> = 0 for X, 1 for Y. The half
        /// window gates ENGAGEMENT on both axes (a "Y Right" source is
        /// live only while the finger sits in the right half) and
        /// re-normalizes X reads exactly like the Finger family
        /// (<see cref="RenormalizeTouchpadHalf"/>). No finger index in
        /// the grammar: the pointer always follows finger 0.</summary>
        public static bool TryParseTouchpadPointer(string descriptor,
            out int padIdx, out int axisOffset, out int half)
        {
            padIdx = 0; axisOffset = -1; half = TouchpadHalfNone;
            if (string.IsNullOrEmpty(descriptor)) return false;
            // Cheap reject before Split: this predicate runs per poll for every
            // source on a KbM mouse row (FindEngagedTouchpadPointerSource), and
            // the common gyro / stick -> mouse sources are not "Touchpad ..."
            // at all. Splitting them just to fail the parts[0] check below
            // allocated a string[] on the poll path for every such config.
            if (!descriptor.StartsWith("Touchpad ", StringComparison.Ordinal)) return false;
            string[] parts = SplitTokensCached(descriptor);
            if (parts.Length != 4 && parts.Length != 5) return false;
            if (!parts[0].Equals("Touchpad", StringComparison.Ordinal)) return false;
            if (!int.TryParse(parts[1], out padIdx)) return false;
            if (!parts[2].Equals("Pointer", StringComparison.Ordinal)) return false;
            axisOffset = parts[3] switch
            {
                "X" => 0,
                "Y" => 1,
                _   => -1,
            };
            if (axisOffset < 0) return false;
            if (parts.Length == 5)
            {
                half = ParseTouchpadHalf(parts[4]);
                return half != TouchpadHalfNone;
            }
            return true;
        }

        /// <summary>True while the pointer descriptor's finger 0 is in
        /// contact inside the descriptor's half window. Step 3 gates
        /// <c>KbmRawState.MouseAbsValid</c> on this, so a lifted finger
        /// (or one outside the window) FREEZES the cursor at its last
        /// position instead of recentering, the same convention the Wii
        /// pointer applies on sight loss (and Steam's default mouse_region
        /// behavior with teleport_stop off).</summary>
        public static bool IsTouchpadPointerEngaged(CustomInputState state, string descriptor)
        {
            if (state == null) return false;
            if (!TryParseTouchpadPointer(descriptor, out int padIdx, out _, out int half)) return false;
            var pad = GetTouchpad(state, padIdx);
            if (pad == null || pad.MaxFingers <= 0) return false;
            return pad.FingerDown[0] && FingerInTouchpadHalf(pad, 0, half);
        }

        /// <summary>Reads the absolute touchpad pointer axis (#9 B-15) as
        /// bipolar [-1..+1]: window-renormalized finger-0 position, then the
        /// per-(slot, device, pad) margin stretch, then the per-source region
        /// window. Returns 0 (center) when no finger is engaged; the caller's
        /// validity gate keeps that value from driving the cursor.
        /// <para>Order of operations, each in its own space:</para>
        /// <list type="number">
        /// <item>Half renormalize: pad fraction [0..1] within the window
        /// (<see cref="RenormalizeTouchpadHalf"/>).</item>
        /// <item>Region window (screen space):
        /// <c>(2*center - 1) + v * size</c>, clamped. The screen rectangle
        /// the pad maps onto, from the pad's own settings per
        /// (slot, device, pad) via <see cref="TouchpadMouseSettingsProvider"/>
        /// (<see cref="PadForge.Engine.Touchpad.TouchpadGestureSettings.PointerRegionCenterX"/>
        /// and PointerRegionSizeX/Y), looked up with the EFFECTIVE device
        /// guid (the IR pointer's convention) so translated empty-guid rows
        /// read the assigned device's tuning. Defaults 0.5 / 1.0 are the
        /// identity full-screen map, which is Steam's mouse_region default.
        /// Size subsumes the old PointerStretch: the two were algebraically
        /// identical and stretch could not go below 1.0, so it could express
        /// only regions LARGER than the screen while most authored configs
        /// want smaller. The translator's mouse_region channel
        /// (position_x/position_y for center, scale x
        /// sensitivity_horiz/vert_scale for size) lands here.</item>
        /// </list>
        /// Invert is applied by the public Evaluate* wrappers, matching the
        /// IR pointer path.</summary>
        private static float ReadTunedTouchpadPointer(CustomInputState state, MappingSource src,
            int slotIndex, string deviceGuid)
        {
            if (src == null || state == null) return 0f;
            if (!TryParseTouchpadPointer(src.Descriptor ?? "", out int padIdx, out int axisOffset, out int half))
                return 0f;
            var pad = GetTouchpad(state, padIdx);
            if (pad == null || pad.MaxFingers <= 0) return 0f;
            if (!pad.FingerDown[0] || !FingerInTouchpadHalf(pad, 0, half))
                return 0f; // not engaged; Step 3's validity gate freezes the cursor

            float raw = axisOffset == 0 ? pad.FingerX[0] : pad.FingerY[0];
            if (raw < 0f) raw = 0f; else if (raw > 1f) raw = 1f;
            raw = RenormalizeTouchpadHalf(raw, axisOffset, half);

            // The screen rectangle is ONE setting, and it lives on the pad's
            // own settings where the user can see and edit it. It used to be
            // two: a per-pad PointerStretch with a UI and a floor of 1.0, and
            // a per-source ParamPointerCenter/Extent with no UI at all, which
            // is where every imported Steam mouse_region landed. They were the
            // same quantity (stretch S and extent S both yield clamp(u*S)),
            // so the pad could be tuned only in the direction the importer
            // never used.
            var tp = TouchpadMouseSettingsProvider?.Invoke(slotIndex, deviceGuid ?? "", padIdx);
            float size = axisOffset == 0
                ? (tp?.PointerRegionSizeX ?? 1.0f)
                : (tp?.PointerRegionSizeY ?? 1.0f);
            float centerFrac = axisOffset == 0
                ? (tp?.PointerRegionCenterX ?? 0.5f)
                : (tp?.PointerRegionCenterY ?? 0.5f);

            // Handover, NOT a second stage: exactly one of the two applies,
            // never both composed. An imported Steam mouse_region carries its
            // geometry on the source because import runs before any device is
            // assigned and the per-device settings are keyed by device guid.
            // The source drives until the user touches the Absolute Pointer
            // card, at which point the pad settings own the region forever.
            //
            // Keyed on the flag rather than on "the pad is still at 0.5/1.0",
            // because a user who deliberately sets the region back to full
            // screen hits that value test and would silently get the imported
            // rectangle back with no way to undo it.
            if (tp == null || !tp.PointerRegionAuthored)
            {
                size = (float)src.ParamPointerExtent;
                centerFrac = (float)src.ParamPointerCenter;
            }

            // Invert flips the DIRECTION inside the region, not the region
            // itself. The wrapper negates whatever this returns, and the
            // region's own offset is part of that, so an inverted off-center
            // region mirrored to the opposite side of the screen: a rectangle
            // authored on the left answered on the right. Flipping the center
            // here cancels the wrapper's negation of the offset and leaves it
            // negating only the reading, which is what Invert means.
            if (src.Invert) centerFrac = 1f - centerFrac;

            float v = raw * 2f - 1f;
            v = (centerFrac * 2f - 1f) + v * size;
            if (v < -1f) v = -1f;
            else if (v > 1f) v = 1f;
            return v;
        }
    }
}
