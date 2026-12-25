using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Serialization;

namespace PadForge.Engine.Data
{
    /// <summary>
    /// Contains the complete mapping configuration for a device-to-slot assignment.
    /// All mapping properties are string-typed descriptors in the format used by
    /// the InputManager Step 3 mapping engine:
    ///   "Button N", "Axis N", "IHAxis N", "POV N Dir", "Slider N", or "" (unmapped).
    /// 
    /// PadSettings are stored separately from UserSettings and linked via
    /// <see cref="PadSettingChecksum"/>. Multiple UserSettings can share the same
    /// PadSetting when devices use identical mappings.
    /// 
    /// Numeric settings (deadzones, gains) are stored as strings for XML
    /// serialization consistency with the original format.
    /// </summary>
    public partial class PadSetting
    {
        // ─────────────────────────────────────────────
        //  Identity
        // ─────────────────────────────────────────────

        /// <summary>
        /// Checksum computed from all mapping/setting properties.
        /// Used to link UserSettings to PadSettings and to detect duplicates.
        /// </summary>
        [XmlElement]
        public string PadSettingChecksum { get; set; } = string.Empty;

        // ─────────────────────────────────────────────
        //  Button mappings
        // ─────────────────────────────────────────────

        [XmlElement] public string ButtonA { get; set; } = "";
        [XmlElement] public string ButtonB { get; set; } = "";
        [XmlElement] public string ButtonX { get; set; } = "";
        [XmlElement] public string ButtonY { get; set; } = "";

        [XmlElement] public string LeftShoulder { get; set; } = "";
        [XmlElement] public string RightShoulder { get; set; } = "";

        [XmlElement] public string ButtonBack { get; set; } = "";
        [XmlElement] public string ButtonStart { get; set; } = "";
        [XmlElement] public string ButtonGuide { get; set; } = "";

        /// <summary>Xbox Series Share button. Only surfaced on Xbox Series
        /// virtual-controller profiles; HM drops the bit on profiles whose
        /// descriptor doesn't declare button 13.</summary>
        [XmlElement] public string ButtonShare { get; set; } = "";

        /// <summary>DualSense mic mute button. Only surfaced on DualSense /
        /// Edge virtual-controller profiles; the packers set wire bit 0x04
        /// of the third buttons byte, and HM carries it as Misc1.</summary>
        [XmlElement] public string ButtonMute { get; set; } = "";

        /// <summary>DualSense Edge rear paddles and front Fn buttons,
        /// side-named to match HM's HMButton and SDL's paddle roles (the
        /// Fn pair is SDL's LEFT_PADDLE2 / RIGHT_PADDLE2). Only surfaced
        /// on Edge profiles.</summary>
        [XmlElement] public string LeftPaddle { get; set; } = "";
        [XmlElement] public string RightPaddle { get; set; } = "";
        [XmlElement] public string LeftFunction { get; set; } = "";
        [XmlElement] public string RightFunction { get; set; } = "";

        [XmlElement] public string LeftThumbButton { get; set; } = "";
        [XmlElement] public string RightThumbButton { get; set; } = "";

        // ─────────────────────────────────────────────
        //  D-Pad mappings
        // ─────────────────────────────────────────────

        /// <summary>
        /// Combined D-Pad mapping. If set to a POV descriptor (e.g., "POV 0"),
        /// all four directions are automatically extracted. Individual DPadUp/Down/
        /// Left/Right override this when set.
        /// </summary>
        [XmlElement] public string DPad { get; set; } = "";

        [XmlElement] public string DPadUp { get; set; } = "";
        [XmlElement] public string DPadDown { get; set; } = "";
        [XmlElement] public string DPadLeft { get; set; } = "";
        [XmlElement] public string DPadRight { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Trigger mappings
        // ─────────────────────────────────────────────

        [XmlElement] public string LeftTrigger { get; set; } = "";
        [XmlElement] public string RightTrigger { get; set; } = "";

        /// <summary>
        /// Dead zone for the left trigger (0–100). Values below this
        /// percentage of the trigger range are treated as zero.
        /// </summary>
        [XmlElement] public string LeftTriggerDeadZone { get; set; } = "0";

        /// <summary>
        /// Dead zone for the right trigger (0–100).
        /// </summary>
        [XmlElement] public string RightTriggerDeadZone { get; set; } = "0";

        /// <summary>
        /// Anti-deadzone for the left trigger (0–100%). Offsets the output range minimum
        /// so small physical presses register past the game's built-in trigger deadzone.
        /// </summary>
        [XmlElement] public string LeftTriggerAntiDeadZone { get; set; } = "0";

        /// <summary>Anti-deadzone for the right trigger (0–100%).</summary>
        [XmlElement] public string RightTriggerAntiDeadZone { get; set; } = "0";

        /// <summary>
        /// Max range for the left trigger (1–100%). Caps the output ceiling so full
        /// physical press maps to this percentage of the output range.
        /// </summary>
        [XmlElement] public string LeftTriggerMaxRange { get; set; } = "100";

        /// <summary>Max range for the right trigger (1–100%).</summary>
        [XmlElement] public string RightTriggerMaxRange { get; set; } = "100";

        // ─────────────────────────────────────────────
        //  Button pressure mappings
        // ─────────────────────────────────────────────

        /// <summary>How hard cross, circle, square, triangle, L1, R1 and the
        /// four D-pad directions are pressed (discussion #476). The two
        /// DualShock 3 (SIXAXIS) presets carry them, the plain one from
        /// HIDMaestro 2.4.1, and they read like the trigger fields above. L2 and R2 pressure is the trigger
        /// pull itself.</summary>
        [XmlElement] public string PressureButtonA { get; set; } = "";
        [XmlElement] public string PressureButtonB { get; set; } = "";
        [XmlElement] public string PressureButtonX { get; set; } = "";
        [XmlElement] public string PressureButtonY { get; set; } = "";
        [XmlElement] public string PressureLeftShoulder { get; set; } = "";
        [XmlElement] public string PressureRightShoulder { get; set; } = "";
        [XmlElement] public string PressureDPadUp { get; set; } = "";
        [XmlElement] public string PressureDPadDown { get; set; } = "";
        [XmlElement] public string PressureDPadLeft { get; set; } = "";
        [XmlElement] public string PressureDPadRight { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Thumbstick axis mappings
        // ─────────────────────────────────────────────

        [XmlElement] public string LeftThumbAxisX { get; set; } = "";
        [XmlElement] public string LeftThumbAxisY { get; set; } = "";
        [XmlElement] public string RightThumbAxisX { get; set; } = "";
        [XmlElement] public string RightThumbAxisY { get; set; } = "";

        /// <summary>Negative-direction descriptor for stick axes (used when buttons map to bidirectional axes).</summary>
        [XmlElement] public string LeftThumbAxisXNeg { get; set; } = "";
        [XmlElement] public string LeftThumbAxisYNeg { get; set; } = "";
        [XmlElement] public string RightThumbAxisXNeg { get; set; } = "";
        [XmlElement] public string RightThumbAxisYNeg { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Dead zone settings
        // ─────────────────────────────────────────────

        /// <summary>Left stick deadzone X (0–100%).</summary>
        [XmlElement] public string LeftThumbDeadZoneX { get; set; } = "0";

        /// <summary>Left stick deadzone Y (0–100%).</summary>
        [XmlElement] public string LeftThumbDeadZoneY { get; set; } = "0";

        /// <summary>Right stick deadzone X (0–100%).</summary>
        [XmlElement] public string RightThumbDeadZoneX { get; set; } = "0";

        /// <summary>Right stick deadzone Y (0–100%).</summary>
        [XmlElement] public string RightThumbDeadZoneY { get; set; } = "0";

        /// <summary>Left stick deadzone shape (DeadZoneShape enum). Default 2 = ScaledRadial.</summary>
        [XmlElement] public string LeftThumbDeadZoneShape { get; set; } = "2";

        /// <summary>Right stick deadzone shape (DeadZoneShape enum). Default 2 = ScaledRadial.</summary>
        [XmlElement] public string RightThumbDeadZoneShape { get; set; } = "2";

        /// <summary>
        /// Legacy unified left stick anti-deadzone (0-100%). Consumed during
        /// migration into the per-axis X/Y properties.
        /// </summary>
        [XmlElement] public string LeftThumbAntiDeadZone { get; set; } = "0";

        /// <summary>Legacy unified right stick anti-deadzone (0-100%). Consumed during migration into per-axis X/Y properties.</summary>
        [XmlElement] public string RightThumbAntiDeadZone { get; set; } = "0";

        /// <summary>Left stick anti-deadzone X axis (0–100%).</summary>
        [XmlElement] public string LeftThumbAntiDeadZoneX { get; set; } = "0";

        /// <summary>Left stick anti-deadzone Y axis (0–100%).</summary>
        [XmlElement] public string LeftThumbAntiDeadZoneY { get; set; } = "0";

        /// <summary>Right stick anti-deadzone X axis (0–100%).</summary>
        [XmlElement] public string RightThumbAntiDeadZoneX { get; set; } = "0";

        /// <summary>Right stick anti-deadzone Y axis (0–100%).</summary>
        [XmlElement] public string RightThumbAntiDeadZoneY { get; set; } = "0";

        /// <summary>
        /// Left stick linear response curve (0–100%). 0 = default, 100 = fully linear.
        /// </summary>
        [XmlElement] public string LeftThumbLinear { get; set; } = "0";
        /// <summary>Per-stick output sensitivity multiplier (1 = unchanged).
        /// Applied AFTER the deadzone / range / curve stage, so the Sticks
        /// group scales what the mapping table already produced. This is the
        /// home of the sensitivity knob; the mapping grid does not carry
        /// one for plain analog sources.</summary>
        [XmlElement] public string LeftThumbSensitivity { get; set; } = "1";

        /// <summary>Right stick linear response curve (0–100%).</summary>
        [XmlElement] public string RightThumbLinear { get; set; } = "0";
        /// <summary>Per-stick output sensitivity multiplier (1 = unchanged).
        /// Applied AFTER the deadzone / range / curve stage, so the Sticks
        /// group scales what the mapping table already produced. This is the
        /// home of the sensitivity knob; the mapping grid does not carry
        /// one for plain analog sources.</summary>
        [XmlElement] public string RightThumbSensitivity { get; set; } = "1";

        /// <summary>Left stick X-axis sensitivity curve (-100 to 100). 0 = linear, +100 = exponential, -100 = logarithmic.</summary>
        [XmlElement] public string LeftThumbSensitivityCurveX { get; set; } = "0";
        /// <summary>Left stick Y-axis sensitivity curve (-100 to 100).</summary>
        [XmlElement] public string LeftThumbSensitivityCurveY { get; set; } = "0";

        /// <summary>Right stick X-axis sensitivity curve (-100 to 100).</summary>
        [XmlElement] public string RightThumbSensitivityCurveX { get; set; } = "0";
        /// <summary>Right stick Y-axis sensitivity curve (-100 to 100).</summary>
        [XmlElement] public string RightThumbSensitivityCurveY { get; set; } = "0";

        /// <summary>Left trigger sensitivity curve (-100 to 100).</summary>
        [XmlElement] public string LeftTriggerSensitivityCurve { get; set; } = "0";

        /// <summary>Right trigger sensitivity curve (-100 to 100).</summary>
        [XmlElement] public string RightTriggerSensitivityCurve { get; set; } = "0";

        /// <summary>Left stick X max range (1–100%). Full physical deflection maps to this ceiling.</summary>
        [XmlElement] public string LeftThumbMaxRangeX { get; set; } = "100";

        /// <summary>Left stick Y max range (1–100%).</summary>
        [XmlElement] public string LeftThumbMaxRangeY { get; set; } = "100";

        /// <summary>Right stick X max range (1–100%).</summary>
        [XmlElement] public string RightThumbMaxRangeX { get; set; } = "100";

        /// <summary>Right stick Y max range (1–100%).</summary>
        [XmlElement] public string RightThumbMaxRangeY { get; set; } = "100";

        // Per-direction (negative) max range. Null = inherit from symmetric property above.
        /// <summary>Left stick X negative direction (left) max range (1–100%).</summary>
        [XmlElement] public string LeftThumbMaxRangeXNeg { get; set; }

        /// <summary>Left stick Y max range (1–100%) where the engine's axis
        /// is negative: the push down on Xbox, PlayStation and Keyboard + Mouse,
        /// the push up on Nintendo and Extended, whose axis is positive
        /// downward.</summary>
        [XmlElement] public string LeftThumbMaxRangeYNeg { get; set; }

        /// <summary>Right stick X negative direction (left) max range (1–100%).</summary>
        [XmlElement] public string RightThumbMaxRangeXNeg { get; set; }

        /// <summary>Right stick Y max range (1–100%) where the engine's axis
        /// is negative: the push down on Xbox, PlayStation and Keyboard + Mouse,
        /// the push up on Nintendo and Extended, whose axis is positive
        /// downward.</summary>
        [XmlElement] public string RightThumbMaxRangeYNeg { get; set; }

        // ─────────────────────────────────────────────
        //  Stick center offset calibration
        // ─────────────────────────────────────────────

        /// <summary>Left stick X center offset (-100 to 100%). Corrects stick drift before deadzone.</summary>
        [XmlElement] public string LeftThumbCenterOffsetX { get; set; } = "0";

        /// <summary>Left stick Y center offset (-100 to 100%).</summary>
        [XmlElement] public string LeftThumbCenterOffsetY { get; set; } = "0";

        /// <summary>Right stick X center offset (-100 to 100%).</summary>
        [XmlElement] public string RightThumbCenterOffsetX { get; set; } = "0";

        /// <summary>Right stick Y center offset (-100 to 100%).</summary>
        [XmlElement] public string RightThumbCenterOffsetY { get; set; } = "0";

        // ─────────────────────────────────────────────
        //  Stick boundary calibration (#174)
        // ─────────────────────────────────────────────

        /// <summary>Left stick measured boundary map: space-separated radii
        /// (per angle) scaled by 100. Empty = uncalibrated, no reshaping.</summary>
        [XmlElement] public string LeftThumbBoundaryMap { get; set; } = "";

        /// <summary>Right stick measured boundary map. Empty = uncalibrated.</summary>
        [XmlElement] public string RightThumbBoundaryMap { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Force feedback settings
        // ─────────────────────────────────────────────

        /// <summary>
        /// Force feedback type.
        /// 0 = Off, 1 = SDL Rumble (default for most controllers).
        /// </summary>
        [XmlElement] public string ForceType { get; set; } = "1";

        /// <summary>
        /// Overall force feedback strength (0–100%).
        /// Applied as a multiplier to both motors.
        /// </summary>
        [XmlElement] public string ForceOverall { get; set; } = "100";

        /// <summary>Wheel hardware rotation range in degrees (40–1080). Native
        /// wheel FFB only (Logitech/Fanatec/Thrustmaster), applied via the vendor
        /// HID writer. Default 900.</summary>
        [XmlElement] public string RotationRange { get; set; } = "900";

        /// <summary>Whether PadForge sends <see cref="RotationRange"/> to the wheel
        /// ("1", the default) or leaves the range to the wheel and its own software
        /// ("0", discussion #512).</summary>
        [XmlElement] public string RotationRangeEnabled { get; set; } = "1";

        /// <summary>Wheel auto-center spring strength (0–100%; 0 = off). Native
        /// wheel FFB only (Logitech/Thrustmaster). Default 0.</summary>
        [XmlElement] public string AutoCenterStrength { get; set; } = "0";

        /// <summary>Drive the wheel's RPM / shift LEDs from the running racing
        /// game's telemetry ("0" = off, "1" = on). Logitech / Fanatec only. The
        /// telemetry source (Forza Data Out, Assetto Corsa shared memory) is
        /// auto-detected. Default off.</summary>
        [XmlElement] public string WheelRpmLeds { get; set; } = "0";

        // ─── Novint Falcon (#521) ───
        // The Falcon section of the Force Feedback group, per (slot, device) so
        // a profile carries it per game, the job FalconJoyForce's per-title
        // config files do.

        /// <summary>"0" Joystick (a centering spring, the stick follows the
        /// handle's position) or "1" Aim (a free handle, the stick follows its
        /// speed). Default Joystick.</summary>
        [XmlElement] public string FalconFeel { get; set; } = "0";

        /// <summary>The Joystick feel's spring, percent of 3 N at full
        /// deflection (0–200). Default 100.</summary>
        [XmlElement] public string FalconSpring { get; set; } = "100";

        /// <summary>The grip button (1–4, 0 none) whose hold, and 250 ms
        /// after, turns rumble into a push toward the player. Default 1.</summary>
        [XmlElement] public string FalconKickButton { get; set; } = "1";

        /// <summary>Kick strength, percent (0–200). Default 100.</summary>
        [XmlElement] public string FalconKick { get; set; } = "100";

        /// <summary>Shake strength, percent (0–200). Default 100.</summary>
        [XmlElement] public string FalconShake { get; set; } = "100";

        /// <summary>The Aim feel's brace button (1–4, 0 none): the aim at 0.3
        /// while held. Default none.</summary>
        [XmlElement] public string FalconBraceButton { get; set; } = "0";

        /// <summary>The Aim feel's preload button (1–4, 0 none): 1.6 N along
        /// In/Out while held. Default none.</summary>
        [XmlElement] public string FalconPreloadButton { get; set; } = "0";

        /// <summary>Gravity compensation, percent of standard gravity
        /// (0–200). Default 100.</summary>
        [XmlElement] public string FalconGravity { get; set; } = "100";

        /// <summary>The force cap in newtons (1–8). Default 8, the Falcon's
        /// rated force.</summary>
        [XmlElement] public string FalconForceCap { get; set; } = "8";

        // ── Wheel centering (#588) ──

        /// <summary>How a force feedback wheel centers: "0" the spring of
        /// <see cref="AutoCenterStrength"/>, "1" a vehicle's steering
        /// (PadForge.Engine.Steering).</summary>
        [XmlElement] public string CenteringMode { get; set; } = "0";

        /// <summary>The key of the car Vehicle mode steers
        /// (<see cref="Steering.SteeringVehicle.Id"/>).</summary>
        [XmlElement] public string CenteringVehicle { get; set; } = "sedan";

        /// <summary>Where Vehicle mode takes the car's speed: "0" the game's
        /// telemetry, with <see cref="CenteringFixedSpeed"/> while no game
        /// sends one, "1" always the fixed speed.</summary>
        [XmlElement] public string CenteringSpeedSource { get; set; } = "0";

        /// <summary>The fixed speed in km/h (0 to 320). A wheel starts with
        /// the speed that reads round in this PC's unit
        /// (<see cref="Steering.SpeedUnits.DefaultFixedSpeedKmh"/>).</summary>
        [XmlElement] public string CenteringFixedSpeed { get; set; }
            = Steering.SpeedUnits.DefaultFixedSpeedKmh.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Steering Weight in percent of the car's own (0 to 200):
        /// the tire moment gain.</summary>
        [XmlElement] public string CenteringWeight { get; set; } = "100";

        /// <summary>On-Center Feel in percent of the car's own (0 to 200):
        /// the jacking stiffness.</summary>
        [XmlElement] public string CenteringOnCenter { get; set; } = "100";

        /// <summary>Power Assist in percent of the car's own (0 to 200).</summary>
        [XmlElement] public string CenteringAssist { get; set; } = "100";

        /// <summary>Damping in percent (0 to 200) of the damping that
        /// returns the wheel without overshoot.</summary>
        [XmlElement] public string CenteringDamping { get; set; } = "100";

        /// <summary>Friction in hundredths of a newton meter (0 to 150).</summary>
        [XmlElement] public string CenteringFriction { get; set; } = "30";

        /// <summary>The road's grip: "0" from the game's telemetry, dry while
        /// no game sends one, "1" dry, "2" wet, "3" snow, "4" ice.</summary>
        [XmlElement] public string CenteringGrip { get; set; } = "0";

        /// <summary>The most torque the wheel gives, in tenths of a newton
        /// meter. "0" takes the figure listed for the model.</summary>
        [XmlElement] public string CenteringWheelTorque { get; set; } = "0";

        /// <summary>The rotation range in degrees of a wheel whose range
        /// PadForge does not set, which Vehicle mode needs to read the
        /// wheel's angle (40 to 2520).</summary>
        [XmlElement] public string CenteringWheelRange { get; set; } = "900";

        // ─── Steering at-lock feedback (v3.4 #94) ───
        // Per-slot, opt-in haptic feedback when a steering source (winding / 2D
        // angle-to-axis / motion-lean) saturates at full lock. All off by default.
        // Continuous mapped steering rumble, per assigned device.
        [XmlElement] public string SteeringAngleRumbleEnabled { get; set; } = "0";
        [XmlElement] public string SteeringAngleRumbleAxis { get; set; } = "0";
        [XmlElement] public string SteeringAngleRumbleStrength { get; set; } = "50";
        [XmlElement] public string SteeringAngleRumbleDeadzone { get; set; } = "2";
        /// <summary>The motor the cue plays on (#510): "0" puts left turns on the left
        /// motor and right turns on the right, "1" both on the left motor, "2" both on
        /// the right. Any other value splits as "0" does.</summary>
        [XmlElement] public string SteeringAngleRumbleMotor { get; set; } = "0";

        /// <summary>Rumble pulse on steering lock entry. "0"/"1".</summary>
        [XmlElement] public string SteeringLockRumbleEnabled       { get; set; } = "0";
        /// <summary>Impulse-trigger pulse on steering lock entry. "0"/"1".</summary>
        [XmlElement] public string SteeringLockTriggerVibEnabled   { get; set; } = "0";
        /// <summary>Lightbar pulse on steering lock entry (DualSense / DS4). "0"/"1".</summary>
        [XmlElement] public string SteeringLockLightbarEnabled     { get; set; } = "0";
        /// <summary>Adaptive-trigger resistance ramp toward lock (DualSense). "0"/"1".</summary>
        [XmlElement] public string SteeringLockATResistanceEnabled { get; set; } = "0";
        /// <summary>Lock-entry rumble / trigger pulse length in ms.</summary>
        [XmlElement] public string SteeringLockPulseMs             { get; set; } = "80";
        /// <summary>Lock lightbar pulse color (hex #RRGGBB), used when the color
        /// source is Fixed.</summary>
        [XmlElement] public string SteeringLockLightbarColor       { get; set; } = "#FF0000";
        /// <summary>Lock lightbar color source: "Fixed" (the color above), "RandomHue"
        /// (a fresh random hue each lock), or "PaletteStep" (advance through the dedicated
        /// steering palette below). Mirrors the macro lightbar's color modes.</summary>
        [XmlElement] public string SteeringLockLightbarColorSource { get; set; } = "Fixed";
        /// <summary>Dedicated palette for the PaletteStep color source — CSV of "RRGGBB"
        /// hex triplets. Used only by the steering lock, never shared with another section.</summary>
        [XmlElement] public string SteeringLockLightbarPaletteCsv  { get; set; } = "";
        /// <summary>Lock lightbar hold length in ms — how long the color holds at full before
        /// the decay fade begins (the lightbar's own hold, separate from the rumble/trigger
        /// pulse length).</summary>
        [XmlElement] public string SteeringLockLightbarHoldMs      { get; set; } = "80";
        /// <summary>Lock lightbar decay (fade-back) length in ms after the hold.</summary>
        [XmlElement] public string SteeringLockLightbarFadeMs      { get; set; } = "250";

        /// <summary>
        /// Whether to swap left and right rumble motors.
        /// "0" = no swap, "1" = swap.
        /// </summary>
        [XmlElement] public string ForceSwapMotor { get; set; } = "0";

        /// <summary>
        /// Fold the game's trigger-motor channels into the body motors on
        /// devices without trigger motors (#271 item 2, the Trigger
        /// Routing inverse). "0" = off, "1" = each trigger channel
        /// max-folds into its side's main motor at the scalar write.
        /// </summary>
        [XmlElement] public string TriggerRumbleFold { get; set; } = "0";

        /// <summary>
        /// Left (low-frequency) motor strength (0–100%).
        /// </summary>
        [XmlElement] public string LeftMotorStrength { get; set; } = "100";

        /// <summary>
        /// Right (high-frequency) motor strength (0–100%).
        /// </summary>
        [XmlElement] public string RightMotorStrength { get; set; } = "100";

        /// <summary>
        /// Overall impulse-trigger gain (0–100%, Xbox One+ controllers).
        /// Multiplied with per-trigger strength before reaching the
        /// physical motor — mirrors <see cref="ForceOverall"/>.
        /// </summary>
        [XmlElement] public string ImpulseOverallGain { get; set; } = "100";

        /// <summary>
        /// Left impulse trigger motor strength (0–100%, Xbox One+ controllers).
        /// </summary>
        [XmlElement] public string ImpulseLeftStrength { get; set; } = "100";

        /// <summary>
        /// Right impulse trigger motor strength (0–100%, Xbox One+ controllers).
        /// </summary>
        [XmlElement] public string ImpulseRightStrength { get; set; } = "100";

        /// <summary>
        /// Whether to swap left and right impulse trigger motors.
        /// "0" = no swap, "1" = swap.
        /// </summary>
        [XmlElement] public string ImpulseSwapTriggers { get; set; } = "0";

        /// <summary>
        /// Selective adaptive-trigger translation (#271 item 3): render a
        /// game's vibration-class DS5 trigger programs on this device's
        /// impulse-trigger motors. Resistance-class programs translate to
        /// nothing. "0" = off, "1" = on.
        /// </summary>
        [XmlElement] public string AtVibrationToImpulseEnabled { get; set; } = "0";


        /// <summary>Enable constant-trigger-force override (Xbox One+).
        /// "0" = off (default), "1" = on. Mirrors
        /// <see cref="ConstantForceEnabled"/> for impulse-trigger
        /// motors with the same override-with-resume semantics: when
        /// game/macro trigger rumble is silent the user-set
        /// <see cref="ConstantTriggerForceLeft"/> /
        /// <see cref="ConstantTriggerForceRight"/> values drive the
        /// motors; on the next non-zero game-trigger tick the
        /// constant force pauses.</summary>
        [XmlElement] public string ConstantTriggerForceEnabled { get; set; } = "0";

        /// <summary>Constant left-trigger motor magnitude (0..1 as
        /// InvariantCulture string).</summary>
        [XmlElement] public string ConstantTriggerForceLeft { get; set; } = "0";

        /// <summary>Constant right-trigger motor magnitude (0..1 as
        /// InvariantCulture string).</summary>
        [XmlElement] public string ConstantTriggerForceRight { get; set; } = "0";

        /// <summary>Enable audio-driven impulse-trigger rumble
        /// (Xbox One+). "0" = off (default), "1" = on. Runs a parallel
        /// filter chain inside <see cref="Common.Input.AudioBassDetector"/>
        /// with its own sensitivity / cutoff so it stays independent of
        /// the Force Feedback group's Audio Bass Rumble.</summary>
        [XmlElement] public string AudioRumbleTriggersEnabled { get; set; } = "0";

        /// <summary>Audio-trigger rumble sensitivity (1–20, default 4).</summary>
        [XmlElement] public string AudioRumbleTriggersSensitivity { get; set; } = "4";

        /// <summary>Audio-trigger rumble bass cutoff frequency in Hz
        /// (40–200, default 80).</summary>
        [XmlElement] public string AudioRumbleTriggersCutoffHz { get; set; } = "80";

        /// <summary>Audio-trigger rumble: left trigger motor scale
        /// (0..100%).</summary>
        [XmlElement] public string AudioRumbleLeftTrigger { get; set; } = "100";

        /// <summary>Audio-trigger rumble: right trigger motor scale
        /// (0..100%).</summary>
        [XmlElement] public string AudioRumbleRightTrigger { get; set; } = "100";

        // ─────────────────────────────────────────────
        //  Trigger rumble routing (issue #102)
        //  Routes the main rumble-motor amplitude (XInput rumble + the scalar
        //  magnitude FFB games write through XINPUT_VIBRATION) into the trigger
        //  channel (Xbox impulse triggers and DualSense AT Vibration), gated by
        //  a per-trigger activator. Source None keeps impulse-only behavior.
        // ─────────────────────────────────────────────

        /// <summary>Left-trigger rumble route source: None / MainLeft /
        /// MainRight / MaxOfBoth / SumOfBoth. None routes nothing.</summary>
        [XmlElement] public string LeftTriggerRouteSource { get; set; } = "None";

        /// <summary>Right-trigger rumble route source. See LeftTriggerRouteSource.</summary>
        [XmlElement] public string RightTriggerRouteSource { get; set; } = "None";

        /// <summary>Left-trigger route mode: Duplicate (keep the main motor
        /// spinning while feeding the trigger) or Redirect (silence the main
        /// motor on the physical device). Ignored when source is None.</summary>
        [XmlElement] public string LeftTriggerRouteMode { get; set; } = "Duplicate";

        /// <summary>Right-trigger route mode. See LeftTriggerRouteMode.</summary>
        [XmlElement] public string RightTriggerRouteMode { get; set; } = "Duplicate";

        /// <summary>Left-trigger routed-amplitude scale, 0..200% of the source
        /// main-motor amplitude.</summary>
        [XmlElement] public string LeftTriggerRouteScale { get; set; } = "100";

        /// <summary>Right-trigger routed-amplitude scale, 0..200%.</summary>
        [XmlElement] public string RightTriggerRouteScale { get; set; } = "100";

        /// <summary>Left-trigger route activator descriptor (cross-device, the
        /// same picker as Gyro Aim Engage). Empty = always engaged.</summary>
        [XmlElement] public string LeftTriggerRouteActivator { get; set; } = "";

        /// <summary>Right-trigger route activator descriptor.</summary>
        [XmlElement] public string RightTriggerRouteActivator { get; set; } = "";

        /// <summary>Device GUID the left-trigger route activator reads from
        /// (cross-device, same shape as GyroAimEngageDeviceGuid).</summary>
        [XmlElement] public string LeftTriggerRouteActivatorDeviceGuid { get; set; } = "";

        /// <summary>Device GUID the right-trigger route activator reads from.</summary>
        [XmlElement] public string RightTriggerRouteActivatorDeviceGuid { get; set; } = "";

        /// <summary>Left-trigger route activator mode: Hold / Toggle / ReleaseToEngage / AlwaysOn.
        /// AlwaysOn (and an empty activator) ignore the descriptor.</summary>
        [XmlElement] public string LeftTriggerRouteActivatorMode { get; set; } = "Hold";

        /// <summary>Right-trigger route activator mode. See above.</summary>
        [XmlElement] public string RightTriggerRouteActivatorMode { get; set; } = "Hold";

        /// <summary>Enable audio bass rumble for this device. "0" = off (default), "1" = on.</summary>
        [XmlElement] public string AudioRumbleEnabled { get; set; } = "0";

        /// <summary>Audio rumble sensitivity (1–20, default 4).</summary>
        [XmlElement] public string AudioRumbleSensitivity { get; set; } = "4";

        /// <summary>Audio rumble bass cutoff frequency in Hz (40–200, default 80).</summary>
        [XmlElement] public string AudioRumbleCutoffHz { get; set; } = "80";

        /// <summary>Audio rumble left motor scale (0–100%, default 100).</summary>
        [XmlElement] public string AudioRumbleLeftMotor { get; set; } = "100";

        /// <summary>Audio rumble right motor scale (0–100%, default 100).</summary>
        [XmlElement] public string AudioRumbleRightMotor { get; set; } = "100";

        /// <summary>Constant force toggle. "0" = off (default), "1" = on.
        /// When on, PadForge applies a continuous force to the physical
        /// device at the angle/magnitude defined by ConstantForceX/Y. Game-
        /// driven force from any source overrides while non-zero, then
        /// the constant force resumes.</summary>
        [XmlElement] public string ConstantForceEnabled { get; set; } = "0";

        /// <summary>Constant force X component, signed (-1.0..+1.0).
        /// Default 0. Combined with ConstantForceY into a polar
        /// magnitude+direction; magnitude clamps to 1.0.</summary>
        [XmlElement] public string ConstantForceX { get; set; } = "0";

        /// <summary>Constant force Y component, signed (-1.0..+1.0). Y+
        /// is "up" in the UI grid; the engine converts to HID polar
        /// (0=N CW). Default 0.</summary>
        [XmlElement] public string ConstantForceY { get; set; } = "0";

        // ─────────────────────────────────────────────
        //  v3.3 Gyro tuning — per-(device, slot).
        //  Lives on PadSetting so each binding config (game profile +
        //  slot assignment) gets its own gyro feel AND its own bias
        //  calibration, matching SteamInput's slot-scoped feel and
        //  letting the user re-zero per slot if the IMU drifts in a
        //  particular orientation.
        //  Defaults preserve v3.2 baseline (1× scale, no deadzone /
        //  smoothing / acceleration, Linear curve, always-on Easy Aim,
        //  zero bias / uncalibrated → InputService auto-calibrates on
        //  first (device, slot) sighting).
        // ─────────────────────────────────────────────

        /// <summary>Horizontal sensitivity multiplier — applied to gyro
        /// Yaw and Roll source contributions. Stored as string for the
        /// XML schema's "everything is a string" convention.</summary>
        [XmlElement] public string GyroSensitivityH { get; set; } = "1.0";

        /// <summary>Vertical sensitivity multiplier — applied to gyro
        /// Pitch source contributions.</summary>
        [XmlElement] public string GyroSensitivityV { get; set; } = "1.0";

        /// <summary>Gyro deadzone in degrees per second. Subtract-style:
        /// rates inside the threshold zero out, rates past pass through
        /// with the threshold subtracted. Default 3°/s.</summary>
        [XmlElement] public string GyroDeadZoneDegPerSec { get; set; } = "3.0";

        /// <summary>Single-pole EMA smoothing alpha (0 = off, 0.95 = max).
        /// Applied to the bias-subtracted rate before deadzone.</summary>
        [XmlElement] public string GyroSmoothingAlpha { get; set; } = "0";

        /// <summary>Rate-dependent gain (0 = off, 2 = max). output =
        /// input × (1 + accel × |input|). Composes with the output curve.</summary>
        [XmlElement] public string GyroAcceleration { get; set; } = "0";

        /// <summary>Output curve preset name: Linear, Aggressive, Relaxed,
        /// Wide, ExtraWide. Reshapes the normalized [-1..+1] output.</summary>
        [XmlElement] public string GyroOutputCurve { get; set; } = "Linear";

        /// <summary>Sensitivity unit display mode: Multiplier (× scale,
        /// default) or DegPerScreenTurn (Steam-style — degrees of
        /// physical rotation per one full screen turn). Underlying
        /// stored values remain multipliers; the dropdown only changes
        /// how the slider value is presented + entered, in the box beside
        /// the slider (PadViewModel.GyroSensitivityInDegrees).</summary>
        [XmlElement] public string GyroSensitivityUnits { get; set; } = "Multiplier";

        /// <summary>Easy-Aim right-stick deflection threshold (0–100%).
        /// 0 = always-on (default). When > 0, gyro output is zeroed when
        /// the slot's right stick is deflected less than this threshold
        /// — matches Steam's "gyro engaged while aiming" feel without
        /// requiring a manual Shift Activator setup.</summary>
        [XmlElement] public string GyroEasyAimStickThreshold { get; set; } = "0";

        /// <summary>Which stick's deflection drives the Easy-Aim gate
        /// (<see cref="GyroEasyAimStickThreshold"/>): "Right" (default,
        /// preserves existing profiles), "Left", or "Either" (the larger
        /// of the two deflections). Only consulted when the threshold &gt; 0.
        /// Issue #120.</summary>
        [XmlElement] public string GyroEngageStickSide { get; set; } = "Right";

        /// <summary>Which component of the engage stick(s) the Easy-Aim
        /// gate compares against the threshold (issue #120): "Full"
        /// (default, radial max(|x|,|y|), preserves existing profiles),
        /// "X"/"Y" (full horizontal/vertical), or "XNeg"/"XPos"/"YNeg"/
        /// "YPos" (single direction: left/right/down/up). Composes with
        /// GyroEngageStickSide. Only consulted when the threshold &gt; 0.</summary>
        [XmlElement] public string GyroEngageStickDirection { get; set; } = "Full";

        /// <summary>Wii IR pointer: where the sensor bar sits relative to the
        /// screen (0 = centered, 1 = above, 2 = below). Per (device, slot) like
        /// every other pad-page tunable. Moved here from UserDevice so two
        /// virtual controllers sharing one remote keep independent pointer
        /// feel (issue #146, same move the gyro tuning made in v3.3).</summary>
        [XmlElement] public string IrSensorBarPos { get; set; } = "0";

        /// <summary>Wii IR pointer: sensor-bar vertical compensation magnitude,
        /// 0..0.5 of the pointer range (Touchmote pointer_sensorBarPosCompensation).
        /// Applied above/below per <see cref="IrSensorBarPos"/>.</summary>
        [XmlElement] public string IrSensorBarComp { get; set; } = "0";

        /// <summary>Wii IR pointer smoothing, 0..1. 0 = raw (no lag), higher =
        /// heavier low-pass on the jittery camera (Touchmote position
        /// smoothing).</summary>
        [XmlElement] public string IrSmoothing { get; set; } = "0";

        /// <summary>Wii IR pointer mode (issue #203): "Mouse" (default,
        /// absolute aim), "FpsMouse" (aim offset from center drives cursor
        /// velocity, the Touchmote-lineage fpsmouse), "Mouse43" / "Mouse169"
        /// (cursor confined to an aspect region with border pin). Per
        /// (device, slot). Modes shape the CURSOR drive only; "IR Pointer
        /// X/Y" mapping sources read raw regardless.</summary>
        [XmlElement] public string PointerMode { get; set; } = "Mouse";

        /// <summary>FPS Mouse speed knob (issue #203), pixels per 10 ms at
        /// full deflection. 35 is the Touchmote-lineage fpsmouse_speed
        /// default.</summary>
        [XmlElement] public string PointerFpsSpeed { get; set; } = "35";

        /// <summary>Legacy appearance map, retained for old settings and explicit clipboard copies.
        /// Current appearance ownership is per virtual controller slot.</summary>
        [XmlElement] public string Model3DAppearances { get; set; } = "";

        /// <summary>At-rest bias for Pitch axis (rad/s), subtracted from
        /// the raw SDL3 gyro reading at the source-coercion read point.
        /// Per-(device, slot) — re-running calibration on slot A doesn't
        /// disturb slot B's bias for the same physical pad. "0" = no
        /// correction; <see cref="GyroCalibratedAtUtc"/> default means
        /// InputService auto-calibrates this (device, slot) on first
        /// sight.</summary>
        [XmlElement] public string GyroBiasPitch { get; set; } = "0";

        /// <summary>At-rest bias for Yaw axis (rad/s).</summary>
        [XmlElement] public string GyroBiasYaw { get; set; } = "0";

        /// <summary>At-rest bias for Roll axis (rad/s).</summary>
        [XmlElement] public string GyroBiasRoll { get; set; } = "0";

        /// <summary>At-rest bias for the AUX gyro's Pitch axis (rad/s,
        /// issue #252). The left Joy-Con of a pair is a separate physical
        /// sensor with its own drift, so it never shares the primary's
        /// triple above. Sampled by the same calibration pass.</summary>
        [XmlElement] public string GyroAuxBiasPitch { get; set; } = "0";

        /// <summary>Compass-anchored yaw toggle (#271 item 5, Switch 2
        /// magnetometer devices). "0" = off (default), "1" = the yaw lane
        /// carries the drift-free compass correction.</summary>
        [XmlElement] public string GyroCompassYaw { get; set; } = "0";

        /// <summary>Simulated pitch and roll (#472). "0" = off (default),
        /// "1" = a device whose gyro lacks axes its accelerometer can supply
        /// (the DualShock 3) reads them from the accelerometer.</summary>
        [XmlElement] public string GyroSimulation { get; set; } = "0";

        /// <summary>The simulation's smoothing time constant in ms, 20 to 250.
        /// Longer is steadier and slower to follow the pad.</summary>
        [XmlElement] public string GyroSimulationSmoothingMs { get; set; } = "100";

        /// <summary>Whom the stored gyro bias belongs to (#474), written with
        /// every calibration (GyroCalibratorService.CalibrationOwner): the
        /// device row's InstanceGuid, or on a DualShock 3 whose Bluetooth
        /// address PadForge knows, the pad itself as "address/source", such as
        /// "0123456789ab/direct" or "0123456789ab/node:3.15.0.0/cal". A
        /// DualShock 3 subtracts a stored bias only when it is its own: its yaw
        /// sign changed in #474, and units rest hundreds of counts apart, so a
        /// calibration from before that change or from another unit would add
        /// drift instead of removing it. Empty on calibrations taken before the
        /// field existed.</summary>
        [XmlElement] public string GyroCalibratedDevice { get; set; } = "";

        /// <summary>Magnetometer hard-iron bias, raw wire units, captured
        /// by the figure-8 calibration (per-axis min/max midpoints, the
        /// windows10-gyro reference's method). "0" = uncalibrated; the
        /// compass stays inert until a calibration stores a field norm.</summary>
        [XmlElement] public string MagBiasX { get; set; } = "0";
        [XmlElement] public string MagBiasY { get; set; } = "0";
        [XmlElement] public string MagBiasZ { get; set; } = "0";

        /// <summary>Calibrated field magnitude, raw wire units, from the
        /// same capture. Gates interference rejection: samples whose
        /// debiased magnitude strays far from this norm are ignored.
        /// "0" = uncalibrated, compass off.</summary>
        [XmlElement] public string MagFieldNorm { get; set; } = "0";

        /// <summary>At-rest bias for the AUX gyro's Yaw axis (rad/s).</summary>
        [XmlElement] public string GyroAuxBiasYaw { get; set; } = "0";

        /// <summary>At-rest bias for the AUX gyro's Roll axis (rad/s).</summary>
        [XmlElement] public string GyroAuxBiasRoll { get; set; } = "0";

        /// <summary>UTC timestamp of the most recent successful
        /// calibration for this (device, slot). Default
        /// (DateTime.MinValue) flags "uncalibrated; auto-calibrate on
        /// first poll". Stored as an ISO-8601 round-trip string for
        /// schema consistency; reset to empty by the Reset Calibration
        /// button.</summary>
        [XmlElement] public string GyroCalibratedAtUtc { get; set; } = "";

        // ─────────────────────────────────────────────
        //  JoyShockMapper-canon gyro extensions: Player
        //  Space + dual-threshold smoothing + real-world
        //  calibration + button-gated aim engage +
        //  per-axis invert toggles. Closes the gap
        //  between the SteamInput-parity baseline and
        //  the JoyShockMapper / GamepadMotion canon.
        // ─────────────────────────────────────────────

        /// <summary>Gyro coordinate space: "Local" (default, raw
        /// controller axes), "Player" (yaw projected onto real-world
        /// vertical via gravity; pitch stays local — Jibb's recommended
        /// default), "World" (both yaw and pitch projected onto world
        /// axes). Player is the popular sweet spot.</summary>
        [XmlElement] public string GyroSpace { get; set; } = "Local";

        /// <summary>How the controller is held (#392): "Pointing" (default,
        /// the frame the driver delivers, a Wii Remote aimed at the screen),
        /// "Sideways" (top edge left, face up, the NES-style hold),
        /// "WiiWheel" (top edge left, face toward the player, the wheel
        /// shell's hold), or "Upright" (top edge up). Rotates the body gyro, accelerometer,
        /// and gravity into the frame a game expects, for mapping sources
        /// and for the motion the virtual controller reports. Per (device,
        /// slot) because the hold belongs to the game, not the pad, and
        /// profiles carry PadSettings.</summary>
        [XmlElement] public string MotionGrip { get; set; } = "Pointing";

        /// <summary>Player Space yaw relaxation factor. Default 1.41
        /// (~√2) per GamepadMotion.hpp. Lets the projected yaw range
        /// slightly past the raw magnitude so feel doesn't get muted
        /// at extreme tilts.</summary>
        [XmlElement] public string GyroPlayerSpaceYawRelaxFactor { get; set; } = "1.41";

        /// <summary>World Space side-reduction threshold (0–1, default
        /// 0.125 per GamepadMotion.hpp). Smoothly fades the pitch
        /// contribution as the controller is rolled onto its side,
        /// avoiding feel cliffs.</summary>
        [XmlElement] public string GyroWorldSpaceSideReductionThreshold { get; set; } = "0.125";

        /// <summary>Gyro tightening (lower) threshold in deg/s. Below
        /// this rate, the input is fully replaced by the smoothing
        /// buffer's average — hand tremor and microscopic drift get
        /// attenuated. Default 3°/s.</summary>
        [XmlElement] public string GyroTighteningThresholdDegPerSec { get; set; } = "3.0";

        /// <summary>Gyro smoothing (upper) threshold in deg/s. Above
        /// this rate, the input passes through raw — fast turns retain
        /// precision. Between tightening and smoothing, a linear ramp
        /// blends. Default 8°/s.</summary>
        [XmlElement] public string GyroSmoothingThresholdDegPerSec { get; set; } = "8.0";

        /// <summary>Length of the smoothing-buffer time window in
        /// milliseconds. At 60-fps poll, 50ms ≈ 3 samples. Larger =
        /// heavier smoothing below tightening; smaller = snappier.
        /// Default 50ms.</summary>
        [XmlElement] public string GyroSmoothingWindowMs { get; set; } = "50";

        /// <summary>Real-world calibration: in-game degrees per physical
        /// degree of controller rotation. 0 (default) = disabled. The
        /// user calibrates this once per game profile via the JSM-style
        /// "rotate the pad 360°, look at the in-game rotation, divide"
        /// recipe.</summary>
        [XmlElement] public string GyroRealWorldCalibration { get; set; } = "0";

        /// <summary>Cross-device button descriptor that gates gyro
        /// output: gyro fires only while this button is pressed. Empty
        /// = always-on (gyro is gated only by Easy Aim, if configured).
        /// Pairs naturally with Easy Aim; both are AND-composed (both
        /// must be active).</summary>
        [XmlElement] public string GyroAimEngageButton { get; set; } = "";

        /// <summary>Device GUID owning the
        /// <see cref="GyroAimEngageButton"/> descriptor.</summary>
        [XmlElement] public string GyroAimEngageDeviceGuid { get; set; } = "";

        /// <summary>Activation semantics for <see cref="GyroAimEngageButton"/>.
        /// <c>"Hold"</c> (default): gyro fires while the engage button is held;
        /// empty descriptor = always-on.
        /// <c>"Toggle"</c>: each rising edge of the engage button flips a
        /// sticky per-slot bit; release does nothing; empty descriptor =
        /// never engages from the button (the macro path can still engage).
        /// The button-bit is OR-combined with the
        /// <c>SetGyroEngaged</c> macro action's per-slot bit at read time, so
        /// either source can engage and neither can disengage what the other
        /// engaged. Both bits reset on profile switch and app restart
        /// (volatile per-slot state, not persisted).</summary>
        [XmlElement] public string GyroAimEngageMode { get; set; } = "Hold";

        /// <summary>Buttons that turn the gyro on, by layer, in the
        /// <see cref="PadForge.Engine.Data.GyroActivation"/> text form
        /// ("layer=Mode,Any|All,button|button" joined by ";"). The engaged
        /// layer's entry applies, else Base's, else none, ANDed with the
        /// engage button above. Buttons are device-free descriptors, held on
        /// any device of the slot. Empty = no buttons, the gyro stays on.
        /// The first device on the slot with an entry sets it, as the engage
        /// button does.</summary>
        [XmlElement] public string GyroActivation { get; set; } = "";

        /// <summary>"1" re-centers the gyro each time it turns on, taking the
        /// controller's pose as the resting point (Steam's Use Relative).
        /// Any device on the slot with it on turns it on for the slot.</summary>
        [XmlElement] public string GyroRecenterOnEngage { get; set; } = "0";

        /// <summary>Top-level invert toggle for the projected pitch
        /// axis. Applies post-tuning, after Player/World projection,
        /// so its effect is consistent across gyro spaces.</summary>
        [XmlElement] public string GyroInvertPitch { get; set; } = "0";

        /// <summary>Top-level invert toggle for the projected yaw axis
        /// and, outside Local space, the whole projected horizontal lane.
        /// The XML element name predates the yaw/roll split (#321), so
        /// every profile saved under the combined toggle loads here
        /// unchanged.</summary>
        [XmlElement("GyroInvertYaw")] public string GyroInvertYaw { get; set; } = "0";

        /// <summary>Invert toggle for the roll gyro source and the
        /// roll-dominant half of the Horizontal blend (#321). The empty
        /// string is a SENTINEL: "written before the split existed",
        /// and it resolves to the yaw value so a profile saved with the
        /// combined invert on comes out with both axes inverted, which
        /// is what that profile meant. An authored "0" or "1" always
        /// wins. Consumers read <see cref="GyroInvertRollEffective"/>,
        /// never this field directly.</summary>
        [XmlElement] public string GyroInvertRoll { get; set; } = "";

        /// <summary>The single resolver for the roll invert: the
        /// authored value, or the yaw value while the sentinel says the
        /// profile predates the split.</summary>
        [XmlIgnore] public string GyroInvertRollEffective
            => string.IsNullOrEmpty(GyroInvertRoll) ? GyroInvertYaw : GyroInvertRoll;

        /// <summary>When "1" (default), the Gyro group tuning chain is
        /// applied to this device's motion passthrough on this slot —
        /// the virtual controller's gyro report and the DSU broadcast.
        /// When "0", the passthrough relays the raw sensor reading and
        /// the Gyro group affects only gyro-as-mapping-source reads.
        /// Stored per-(device, slot) like the rest of the gyro tuning.
        /// Defaults to "0" so a fresh profile (or an absent element on
        /// an upgraded one) hands the game a clean passthrough; the
        /// user opts in to having tuning reach the virtual controller.</summary>
        [XmlElement] public string GyroApplyTuningToPassthrough { get; set; } = "0";

        // ─────────────────────────────────────────────
        //  Axis-to-button threshold
        // ─────────────────────────────────────────────

        /// <summary>
        /// Threshold (0–100%) for treating an axis as a button press.
        /// Used when mapping an axis to a digital button.
        /// Default 50 = axis must exceed 50% to register as pressed.
        /// </summary>
        [XmlElement] public string AxisToButtonThreshold { get; set; } = "50";

        // ─────────────────────────────────────────────
        //  Axis inversion overrides
        // ─────────────────────────────────────────────

        /// <summary>Invert left stick X axis. "0" or "1".</summary>
        [XmlElement] public string LeftThumbAxisXInvert { get; set; } = "0";

        /// <summary>Invert left stick Y axis.</summary>
        [XmlElement] public string LeftThumbAxisYInvert { get; set; } = "0";

        /// <summary>Invert right stick X axis.</summary>
        [XmlElement] public string RightThumbAxisXInvert { get; set; } = "0";

        /// <summary>Invert right stick Y axis.</summary>
        [XmlElement] public string RightThumbAxisYInvert { get; set; } = "0";

        // ─────────────────────────────────────────────
        //  PlayStation touchpad mappings
        // ─────────────────────────────────────────────

        [XmlElement] public string TouchpadX1 { get; set; } = "";
        [XmlElement] public string TouchpadY1 { get; set; } = "";
        [XmlElement] public string TouchpadX2 { get; set; } = "";
        [XmlElement] public string TouchpadY2 { get; set; } = "";
        [XmlElement] public string TouchpadContact1 { get; set; } = "";
        [XmlElement] public string TouchpadContact2 { get; set; } = "";
        [XmlElement] public string TouchpadClick { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Motion passthrough sources (Sony-class slots only)
        //
        //  These two descriptors mark whether this device contributes
        //  its bundled gyro / accel stream to the virtual controller's
        //  motion channel on this slot. Value is the bundled-source
        //  descriptor literal "Motion Gyro" / "Motion Accel" when the
        //  device contributes, or empty when the user has opted out
        //  by deleting the row. The MappingSetMigrator and the
        //  EnsureMotionRows backfill keep these in sync with the
        //  per-slot MappingSet rows that the engine reads.
        // ─────────────────────────────────────────────

        [XmlElement] public string MotionGyro  { get; set; } = "";
        [XmlElement] public string MotionAccel { get; set; } = "";

        // ─────────────────────────────────────────────
        //  Touchpad gesture detection settings
        //
        //  One entry per (assigned device, touchpad-index) pair on
        //  this slot. Multi-pad devices like the Steam Controller have
        //  one entry per pad so the left and right pads can have
        //  independent gesture catalogs and thresholds. Empty / null
        //  collection means every touchpad uses
        //  TouchpadGestureSettings.Default() at runtime, which the
        //  InputManager's provider returns when no entry is found.
        // ─────────────────────────────────────────────

        [XmlArray("TouchpadSettings")]
        [XmlArrayItem("Settings")]
        public PadForge.Engine.Touchpad.TouchpadSettingsEntry[] TouchpadSettings { get; set; }

        /// <summary>Per-device mouse-gesture settings (issue #200), twin of
        /// <see cref="TouchpadSettings"/> minus the pad index. Null or empty
        /// means every mouse uses <c>MouseGestureSettings.Default()</c>.</summary>
        [XmlArray("MouseGestureSettings")]
        [XmlArrayItem("Settings")]
        public PadForge.Engine.Mouse.MouseGestureSettingsEntry[] MouseGestureSettings { get; set; }

        // ─────────────────────────────────────────────
        //  Extended custom mappings (dictionary-based)
        //  Used for custom Extended configurations with arbitrary axis/button/POV counts.
        //  Keys use target names like "RawAxis0", "RawAxis0Neg", "RawBtn0",
        //  "RawPov0Up", etc. Values are mapping descriptors (same format as above).
        // ─────────────────────────────────────────────

        /// <summary>Serializable array for XML persistence of Extended mappings.</summary>
        [XmlArray("ExtendedMappings")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] RawMappingEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _rawMappingDict;

        /// <summary>Gets an Extended mapping value by key (e.g., "RawAxis0", "RawBtn5").</summary>
        public string GetRawMapping(string key)
        {
            // Under the lock: the poll thread reads (Step 3 raw eval) while
            // the UI thread writes (grid edits, tuning saves); a plain
            // Dictionary corrupts under concurrent read+write.
            lock (_rawDictLock)
            {
                EnsureRawMappingDict();
                return _rawMappingDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        /// <summary>Sets a raw-surface mapping value by key.</summary>
        public void SetRawMapping(string key, string value)
        {
            lock (_rawDictLock)
            {
                EnsureRawMappingDict();
                if (string.IsNullOrEmpty(value))
                    _rawMappingDict.Remove(key);
                else
                    _rawMappingDict[key] = value;
            }
        }

        /// <summary>Flushes the Extended mapping dict back to the serializable array.</summary>
        public void FlushRawMappings()
        {
            lock (_rawDictLock)
            {
                if (_rawMappingDict == null) return; // The array is canonical until initialization.
                if (_rawMappingDict.Count == 0)
                {
                    RawMappingEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_rawMappingDict.Count];
                int i = 0;
                foreach (var kvp in _rawMappingDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                RawMappingEntries = entries;
            }
        }

        private readonly object _rawDictLock = new();

        private void EnsureRawMappingDict()
        {
            if (_rawMappingDict != null) return;
            lock (_rawDictLock)
            {
                if (_rawMappingDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (RawMappingEntries != null)
                {
                    foreach (var e in RawMappingEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            // Legacy raw-surface keys (pre-rename
                            // "Extended*" spellings) normalize to the
                            // current "Raw*" grammar on first read, so
                            // saves written before the rename load
                            // unchanged and re-save upgraded.
                            dict[MappingSetMigrator.NormalizeRawToken(e.Key)] = e.Value;
                    }
                }
                _rawMappingDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  MIDI mappings (dictionary-based)
        //  Used for MIDI output with arbitrary CC/note counts.
        //  Keys: "MidiCC0", "MidiCC0Neg", "MidiNote0", etc.
        //  Values: mapping descriptors (same format as above).
        // ─────────────────────────────────────────────

        [XmlArray("MidiMappings")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] MidiMappingEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _midiMappingDict;

        // The lock guards the dictionary OPERATIONS, not just the lazy
        // construction it originally wrapped: the poll thread reads these
        // while the UI thread edits mappings, which is the identical shape
        // the raw twin locks on every access (_rawDictLock). Unlocked, a
        // concurrent write can corrupt the buckets and hang a later
        // TryGetValue on the poll thread (round 34).
        public string GetMidiMapping(string key)
        {
            lock (_midiDictLock)
            {
                EnsureMidiDict();
                return _midiMappingDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        public void SetMidiMapping(string key, string value)
        {
            lock (_midiDictLock)
            {
                EnsureMidiDict();
                if (string.IsNullOrEmpty(value))
                    _midiMappingDict.Remove(key);
                else
                    _midiMappingDict[key] = value;
            }
        }

        public void FlushMidiMappings()
        {
            lock (_midiDictLock)
            {
                if (_midiMappingDict == null) return; // Not initialized. Array is canonical.
                if (_midiMappingDict.Count == 0)
                {
                    MidiMappingEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_midiMappingDict.Count];
                int i = 0;
                foreach (var kvp in _midiMappingDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                MidiMappingEntries = entries;
            }
        }

        private readonly object _midiDictLock = new();

        private void EnsureMidiDict()
        {
            if (_midiMappingDict != null) return;
            lock (_midiDictLock)
            {
                if (_midiMappingDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (MidiMappingEntries != null)
                {
                    foreach (var e in MidiMappingEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            dict[e.Key] = e.Value;
                    }
                }
                _midiMappingDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  VR mappings (dictionary-based, issue #49)
        //  Keys: the VrLayout vocabulary ("VrLTrigger", "VrRStickXNeg",
        //  "VrLA", ...). Values: mapping descriptors, same format as the
        //  MIDI/KBM lanes this mirrors, including the lock discipline
        //  (poll thread reads while the UI edits).
        // ─────────────────────────────────────────────

        [XmlArray("VrMappings")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] VrMappingEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _vrMappingDict;

        public string GetVrMapping(string key)
        {
            lock (_vrDictLock)
            {
                EnsureVrDict();
                return _vrMappingDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        public void SetVrMapping(string key, string value)
        {
            lock (_vrDictLock)
            {
                EnsureVrDict();
                if (string.IsNullOrEmpty(value))
                    _vrMappingDict.Remove(key);
                else
                    _vrMappingDict[key] = value;
            }
        }

        public void FlushVrMappings()
        {
            lock (_vrDictLock)
            {
                if (_vrMappingDict == null) return; // Not initialized. Array is canonical.
                if (_vrMappingDict.Count == 0)
                {
                    VrMappingEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_vrMappingDict.Count];
                int i = 0;
                foreach (var kvp in _vrMappingDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                VrMappingEntries = entries;
            }
        }

        private readonly object _vrDictLock = new();

        private void EnsureVrDict()
        {
            if (_vrMappingDict != null) return;
            lock (_vrDictLock)
            {
                if (_vrMappingDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (VrMappingEntries != null)
                {
                    foreach (var e in VrMappingEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            dict[e.Key] = e.Value;
                    }
                }
                _vrMappingDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  KBM mappings (dictionary-based)
        //  Used for KeyboardMouse output with keyboard key + mouse targets.
        //  Keys: "KbmKey41" (VK_A), "KbmMouseX", "KbmMouseXNeg", "KbmMBtn0", etc.
        //  Values: mapping descriptors (same format as above).
        // ─────────────────────────────────────────────

        [XmlArray("KbmMappings")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] KbmMappingEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _kbmMappingDict;

        // Locked per operation for the same reason as the MIDI and raw
        // twins above (round 34).
        public string GetKbmMapping(string key)
        {
            lock (_kbmDictLock)
            {
                EnsureKbmDict();
                return _kbmMappingDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        public void SetKbmMapping(string key, string value)
        {
            lock (_kbmDictLock)
            {
                EnsureKbmDict();
                if (string.IsNullOrEmpty(value))
                    _kbmMappingDict.Remove(key);
                else
                    _kbmMappingDict[key] = value;
            }
        }

        public void FlushKbmMappings()
        {
            lock (_kbmDictLock)
            {
                if (_kbmMappingDict == null) return;
                if (_kbmMappingDict.Count == 0)
                {
                    KbmMappingEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_kbmMappingDict.Count];
                int i = 0;
                foreach (var kvp in _kbmMappingDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                KbmMappingEntries = entries;
            }
        }

        private readonly object _kbmDictLock = new();

        private void EnsureKbmDict()
        {
            if (_kbmMappingDict != null) return;
            lock (_kbmDictLock)
            {
                if (_kbmMappingDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (KbmMappingEntries != null)
                {
                    foreach (var e in KbmMappingEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            dict[e.Key] = e.Value;
                    }
                }
                _kbmMappingDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  Per-mapping deadzones (axis activation threshold)
        // ─────────────────────────────────────────────

        [XmlArray("MappingDeadZones")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] MappingDeadZoneEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _mappingDeadZoneDict;
        private readonly object _mappingDeadZoneDictLock = new();

        // Same hazard and same remedy as the raw / MIDI / KBM triples above:
        // the poll thread reads these per mapping row per device per tick
        // while the UI thread writes them on save, and a plain Dictionary
        // corrupts under concurrent read+write. This family and the
        // Bidirectional twin below were the only two of the five that never
        // took their lock. Reuses the dict's OWN lock object, already declared
        // above for the double-checked init, so creation and access serialize
        // against one another rather than against two unrelated monitors.

        public string GetMappingDeadZone(string key)
        {
            lock (_mappingDeadZoneDictLock)
            {
                EnsureMappingDeadZoneDict();
                return _mappingDeadZoneDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        public void SetMappingDeadZone(string key, string value)
        {
            lock (_mappingDeadZoneDictLock)
            {
                EnsureMappingDeadZoneDict();
                if (string.IsNullOrEmpty(value) || value == "0" || value == "50")
                    _mappingDeadZoneDict.Remove(key);
                else
                    _mappingDeadZoneDict[key] = value;
            }
        }

        public void FlushMappingDeadZones()
        {
            lock (_mappingDeadZoneDictLock)
            {
                if (_mappingDeadZoneDict == null) return;
                if (_mappingDeadZoneDict.Count == 0)
                {
                    MappingDeadZoneEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_mappingDeadZoneDict.Count];
                int i = 0;
                foreach (var kvp in _mappingDeadZoneDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                MappingDeadZoneEntries = entries;
            }
        }

        private void EnsureMappingDeadZoneDict()
        {
            if (_mappingDeadZoneDict != null) return;
            lock (_mappingDeadZoneDictLock)
            {
                if (_mappingDeadZoneDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (MappingDeadZoneEntries != null)
                {
                    foreach (var e in MappingDeadZoneEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            // Legacy raw-surface keys ("ExtendedBtn7"-style,
                            // pre-rename saves) normalize to the current
                            // "Raw*" grammar on first read, matching
                            // EnsureRawMappingDict. Non-raw keys
                            // ("ButtonA") pass through unchanged.
                            dict[MappingSetMigrator.NormalizeRawToken(e.Key)] = e.Value;
                    }
                }
                _mappingDeadZoneDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  Per-mapping Bidirectional flag
        //  Parallel storage to MappingDeadZone — the legacy single-source
        //  descriptor format encodes Invert / HalfAxis as I / H prefixes;
        //  Bidirectional is the third independent axis-to-button flag and
        //  lives in its own dictionary so the descriptor string stays
        //  unchanged. Stored as "1" / "0" / "" (missing = false default).
        // ─────────────────────────────────────────────

        [XmlArray("MappingBidirectional")]
        [XmlArrayItem("Map")]
        public RawMappingEntry[] MappingBidirectionalEntries { get; set; }

        [XmlIgnore]
        private Dictionary<string, string> _mappingBidirectionalDict;
        private readonly object _mappingBidirectionalDictLock = new();

        // Twin of the dead-zone family above. Same poll-thread read / UI-thread
        // write hazard, same lock discipline as the raw / MIDI / KBM triples.

        public string GetMappingBidirectional(string key)
        {
            lock (_mappingBidirectionalDictLock)
            {
                EnsureMappingBidirectionalDict();
                return _mappingBidirectionalDict.TryGetValue(key, out var val) ? val : "";
            }
        }

        public void SetMappingBidirectional(string key, string value)
        {
            lock (_mappingBidirectionalDictLock)
            {
                EnsureMappingBidirectionalDict();
                if (string.IsNullOrEmpty(value) || value == "0")
                    _mappingBidirectionalDict.Remove(key);
                else
                    _mappingBidirectionalDict[key] = value;
            }
        }

        public void FlushMappingBidirectional()
        {
            lock (_mappingBidirectionalDictLock)
            {
                if (_mappingBidirectionalDict == null) return;
                if (_mappingBidirectionalDict.Count == 0)
                {
                    MappingBidirectionalEntries = null;
                    return;
                }
                var entries = new RawMappingEntry[_mappingBidirectionalDict.Count];
                int i = 0;
                foreach (var kvp in _mappingBidirectionalDict)
                    entries[i++] = new RawMappingEntry { Key = kvp.Key, Value = kvp.Value };
                MappingBidirectionalEntries = entries;
            }
        }

        private void EnsureMappingBidirectionalDict()
        {
            if (_mappingBidirectionalDict != null) return;
            lock (_mappingBidirectionalDictLock)
            {
                if (_mappingBidirectionalDict != null) return;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (MappingBidirectionalEntries != null)
                {
                    foreach (var e in MappingBidirectionalEntries)
                    {
                        if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                            // Same legacy-key normalization as the
                            // dead-zone dict above.
                            dict[MappingSetMigrator.NormalizeRawToken(e.Key)] = e.Value;
                    }
                }
                _mappingBidirectionalDict = dict;
            }
        }

        // ─────────────────────────────────────────────
        //  Migration
        // ─────────────────────────────────────────────

        /// <summary>
        /// Migrates legacy unified anti-deadzone values to per-axis properties.
        /// Consumes the legacy values even when modern axis values take precedence.
        /// Later edits to zero must survive repeated loads and view rebinding.
        /// </summary>
        public void MigrateAntiDeadZones()
        {
            if (IsEmptyOrZero(LeftThumbAntiDeadZoneX) && IsEmptyOrZero(LeftThumbAntiDeadZoneY)
                && !IsEmptyOrZero(LeftThumbAntiDeadZone))
            {
                LeftThumbAntiDeadZoneX = LeftThumbAntiDeadZone;
                LeftThumbAntiDeadZoneY = LeftThumbAntiDeadZone;
            }
            if (IsEmptyOrZero(RightThumbAntiDeadZoneX) && IsEmptyOrZero(RightThumbAntiDeadZoneY)
                && !IsEmptyOrZero(RightThumbAntiDeadZone))
            {
                RightThumbAntiDeadZoneX = RightThumbAntiDeadZone;
                RightThumbAntiDeadZoneY = RightThumbAntiDeadZone;
            }
            LeftThumbAntiDeadZone = "0";
            RightThumbAntiDeadZone = "0";
        }

        /// <summary>
        /// Migrates symmetric max range values to per-direction properties.
        /// If negative-direction property is null/empty, copies the symmetric value.
        /// </summary>
        public void MigrateMaxRangeDirections()
        {
            if (string.IsNullOrEmpty(LeftThumbMaxRangeXNeg))
                LeftThumbMaxRangeXNeg = LeftThumbMaxRangeX;
            if (string.IsNullOrEmpty(LeftThumbMaxRangeYNeg))
                LeftThumbMaxRangeYNeg = LeftThumbMaxRangeY;
            if (string.IsNullOrEmpty(RightThumbMaxRangeXNeg))
                RightThumbMaxRangeXNeg = RightThumbMaxRangeX;
            if (string.IsNullOrEmpty(RightThumbMaxRangeYNeg))
                RightThumbMaxRangeYNeg = RightThumbMaxRangeY;
        }

        private static bool IsEmptyOrZero(string v) =>
            string.IsNullOrEmpty(v) || v == "0";

        // ─────────────────────────────────────────────
        //  Checksum computation
        // ─────────────────────────────────────────────

        /// <summary>
        /// Computes a checksum from all mapping and setting properties.
        /// Used to detect identical configurations and link UserSettings to PadSettings.
        /// </summary>
        /// <returns>An 8-character hex checksum string.</returns>
        public string ComputeChecksum()
        {
            var sb = new StringBuilder(1024);

            // Buttons
            sb.Append(ButtonA); sb.Append('|');
            sb.Append(ButtonB); sb.Append('|');
            sb.Append(ButtonX); sb.Append('|');
            sb.Append(ButtonY); sb.Append('|');
            sb.Append(LeftShoulder); sb.Append('|');
            sb.Append(RightShoulder); sb.Append('|');
            sb.Append(ButtonBack); sb.Append('|');
            sb.Append(ButtonStart); sb.Append('|');
            sb.Append(ButtonGuide); sb.Append('|');
            sb.Append(LeftThumbButton); sb.Append('|');
            sb.Append(RightThumbButton); sb.Append('|');
            sb.Append(ButtonShare); sb.Append('|');
            sb.Append(ButtonMute); sb.Append('|');
            sb.Append(LeftPaddle); sb.Append('|');
            sb.Append(RightPaddle); sb.Append('|');
            sb.Append(LeftFunction); sb.Append('|');
            sb.Append(RightFunction); sb.Append('|');

            // D-Pad
            sb.Append(DPad); sb.Append('|');
            sb.Append(DPadUp); sb.Append('|');
            sb.Append(DPadDown); sb.Append('|');
            sb.Append(DPadLeft); sb.Append('|');
            sb.Append(DPadRight); sb.Append('|');

            // Triggers
            sb.Append(LeftTrigger); sb.Append('|');
            sb.Append(RightTrigger); sb.Append('|');
            sb.Append(LeftTriggerDeadZone); sb.Append('|');
            sb.Append(RightTriggerDeadZone); sb.Append('|');
            sb.Append(LeftTriggerAntiDeadZone); sb.Append('|');
            sb.Append(RightTriggerAntiDeadZone); sb.Append('|');
            sb.Append(LeftTriggerMaxRange); sb.Append('|');
            sb.Append(RightTriggerMaxRange); sb.Append('|');

            // Button pressure
            sb.Append(PressureButtonA); sb.Append('|');
            sb.Append(PressureButtonB); sb.Append('|');
            sb.Append(PressureButtonX); sb.Append('|');
            sb.Append(PressureButtonY); sb.Append('|');
            sb.Append(PressureLeftShoulder); sb.Append('|');
            sb.Append(PressureRightShoulder); sb.Append('|');
            sb.Append(PressureDPadUp); sb.Append('|');
            sb.Append(PressureDPadDown); sb.Append('|');
            sb.Append(PressureDPadLeft); sb.Append('|');
            sb.Append(PressureDPadRight); sb.Append('|');

            // Thumbstick axes
            sb.Append(LeftThumbAxisX); sb.Append('|');
            sb.Append(LeftThumbAxisY); sb.Append('|');
            sb.Append(RightThumbAxisX); sb.Append('|');
            sb.Append(RightThumbAxisY); sb.Append('|');
            sb.Append(LeftThumbAxisXNeg); sb.Append('|');
            sb.Append(LeftThumbAxisYNeg); sb.Append('|');
            sb.Append(RightThumbAxisXNeg); sb.Append('|');
            sb.Append(RightThumbAxisYNeg); sb.Append('|');

            // Touchpad
            sb.Append(TouchpadX1); sb.Append('|');
            sb.Append(TouchpadY1); sb.Append('|');
            sb.Append(TouchpadX2); sb.Append('|');
            sb.Append(TouchpadY2); sb.Append('|');
            sb.Append(TouchpadContact1); sb.Append('|');
            sb.Append(TouchpadContact2); sb.Append('|');
            sb.Append(TouchpadClick); sb.Append('|');

            // Dead zones
            sb.Append(LeftThumbDeadZoneX); sb.Append('|');
            sb.Append(LeftThumbDeadZoneY); sb.Append('|');
            sb.Append(RightThumbDeadZoneX); sb.Append('|');
            sb.Append(RightThumbDeadZoneY); sb.Append('|');
            sb.Append(LeftThumbDeadZoneShape); sb.Append('|');
            sb.Append(RightThumbDeadZoneShape); sb.Append('|');
            sb.Append(LeftThumbAntiDeadZone); sb.Append('|');
            sb.Append(RightThumbAntiDeadZone); sb.Append('|');
            sb.Append(LeftThumbAntiDeadZoneX); sb.Append('|');
            sb.Append(LeftThumbAntiDeadZoneY); sb.Append('|');
            sb.Append(RightThumbAntiDeadZoneX); sb.Append('|');
            sb.Append(RightThumbAntiDeadZoneY); sb.Append('|');
            sb.Append(LeftThumbLinear); sb.Append('|');
            sb.Append(RightThumbLinear); sb.Append('|');
            // Without these two, a PadSetting that differs ONLY in stick
            // sensitivity hashes identically to its neighbor, and the
            // checksum-keyed dedup then treats them as the same row.
            sb.Append(LeftThumbSensitivity); sb.Append('|');
            sb.Append(RightThumbSensitivity); sb.Append('|');
            sb.Append(LeftThumbSensitivityCurveX); sb.Append('|');
            sb.Append(LeftThumbSensitivityCurveY); sb.Append('|');
            sb.Append(RightThumbSensitivityCurveX); sb.Append('|');
            sb.Append(RightThumbSensitivityCurveY); sb.Append('|');
            sb.Append(LeftTriggerSensitivityCurve); sb.Append('|');
            sb.Append(RightTriggerSensitivityCurve); sb.Append('|');
            sb.Append(LeftThumbMaxRangeX); sb.Append('|');
            sb.Append(LeftThumbMaxRangeY); sb.Append('|');
            sb.Append(RightThumbMaxRangeX); sb.Append('|');
            sb.Append(RightThumbMaxRangeY); sb.Append('|');
            sb.Append(LeftThumbMaxRangeXNeg); sb.Append('|');
            sb.Append(LeftThumbMaxRangeYNeg); sb.Append('|');
            sb.Append(RightThumbMaxRangeXNeg); sb.Append('|');
            sb.Append(RightThumbMaxRangeYNeg); sb.Append('|');
            sb.Append(LeftThumbCenterOffsetX); sb.Append('|');
            sb.Append(LeftThumbCenterOffsetY); sb.Append('|');
            sb.Append(RightThumbCenterOffsetX); sb.Append('|');
            sb.Append(RightThumbCenterOffsetY); sb.Append('|');
            sb.Append(LeftThumbBoundaryMap); sb.Append('|');
            sb.Append(RightThumbBoundaryMap); sb.Append('|');

            // Force feedback
            sb.Append(ForceType); sb.Append('|');
            sb.Append(ForceOverall); sb.Append('|');
            sb.Append(RotationRange); sb.Append('|');
            sb.Append(RotationRangeEnabled); sb.Append('|');
            sb.Append(AutoCenterStrength); sb.Append('|');
            sb.Append(WheelRpmLeds); sb.Append('|');
            sb.Append(FalconFeel); sb.Append('|');
            sb.Append(FalconSpring); sb.Append('|');
            sb.Append(FalconKickButton); sb.Append('|');
            sb.Append(FalconKick); sb.Append('|');
            sb.Append(FalconShake); sb.Append('|');
            sb.Append(FalconBraceButton); sb.Append('|');
            sb.Append(FalconPreloadButton); sb.Append('|');
            sb.Append(FalconGravity); sb.Append('|');
            sb.Append(FalconForceCap); sb.Append('|');
            sb.Append(CenteringMode); sb.Append('|');
            sb.Append(CenteringVehicle); sb.Append('|');
            sb.Append(CenteringSpeedSource); sb.Append('|');
            sb.Append(CenteringFixedSpeed); sb.Append('|');
            sb.Append(CenteringWeight); sb.Append('|');
            sb.Append(CenteringOnCenter); sb.Append('|');
            sb.Append(CenteringAssist); sb.Append('|');
            sb.Append(CenteringDamping); sb.Append('|');
            sb.Append(CenteringFriction); sb.Append('|');
            sb.Append(CenteringGrip); sb.Append('|');
            sb.Append(CenteringWheelTorque); sb.Append('|');
            sb.Append(CenteringWheelRange); sb.Append('|');
            sb.Append(SteeringAngleRumbleEnabled); sb.Append('|');
            sb.Append(SteeringAngleRumbleAxis); sb.Append('|');
            sb.Append(SteeringAngleRumbleStrength); sb.Append('|');
            sb.Append(SteeringAngleRumbleDeadzone); sb.Append('|');
            sb.Append(SteeringAngleRumbleMotor); sb.Append('|');
            sb.Append(SteeringLockRumbleEnabled); sb.Append('|');
            sb.Append(SteeringLockTriggerVibEnabled); sb.Append('|');
            sb.Append(SteeringLockLightbarEnabled); sb.Append('|');
            sb.Append(SteeringLockATResistanceEnabled); sb.Append('|');
            sb.Append(SteeringLockPulseMs); sb.Append('|');
            sb.Append(SteeringLockLightbarColor); sb.Append('|');
            sb.Append(SteeringLockLightbarColorSource); sb.Append('|');
            sb.Append(SteeringLockLightbarPaletteCsv); sb.Append('|');
            sb.Append(SteeringLockLightbarHoldMs); sb.Append('|');
            sb.Append(SteeringLockLightbarFadeMs); sb.Append('|');
            sb.Append(ForceSwapMotor); sb.Append('|');
            sb.Append(TriggerRumbleFold); sb.Append('|');
            sb.Append(LeftMotorStrength); sb.Append('|');
            sb.Append(RightMotorStrength); sb.Append('|');
            sb.Append(ImpulseOverallGain).Append('|');
            sb.Append(ImpulseLeftStrength).Append('|');
            sb.Append(ImpulseRightStrength).Append('|');
            sb.Append(ImpulseSwapTriggers).Append('|');
            sb.Append(AtVibrationToImpulseEnabled).Append('|');
            sb.Append(ConstantTriggerForceEnabled).Append('|');
            sb.Append(ConstantTriggerForceLeft).Append('|');
            sb.Append(ConstantTriggerForceRight).Append('|');
            sb.Append(AudioRumbleTriggersEnabled).Append('|');
            sb.Append(AudioRumbleTriggersSensitivity).Append('|');
            sb.Append(AudioRumbleTriggersCutoffHz).Append('|');
            sb.Append(AudioRumbleLeftTrigger).Append('|');
            sb.Append(AudioRumbleRightTrigger).Append('|');

            // Audio bass rumble
            sb.Append(AudioRumbleEnabled); sb.Append('|');
            sb.Append(AudioRumbleSensitivity); sb.Append('|');
            sb.Append(AudioRumbleCutoffHz); sb.Append('|');
            sb.Append(AudioRumbleLeftMotor); sb.Append('|');
            sb.Append(AudioRumbleRightMotor); sb.Append('|');

            // Constant force
            sb.Append(ConstantForceEnabled); sb.Append('|');
            sb.Append(ConstantForceX); sb.Append('|');
            sb.Append(ConstantForceY); sb.Append('|');

            // Gyro tuning (per-(device, slot)). Gyro fields not being in
            // the checksum used to let SaveToFile's dedup-by-checksum drop
            // a PadSetting when two devices had identical mapping
            // descriptors but only the gyro tuning differed.
            sb.Append(GyroSensitivityH); sb.Append('|');
            sb.Append(GyroSensitivityV); sb.Append('|');
            sb.Append(GyroDeadZoneDegPerSec); sb.Append('|');
            sb.Append(GyroSmoothingAlpha); sb.Append('|');
            sb.Append(GyroAcceleration); sb.Append('|');
            sb.Append(GyroOutputCurve); sb.Append('|');
            sb.Append(GyroSensitivityUnits); sb.Append('|');
            sb.Append(GyroEasyAimStickThreshold); sb.Append('|');
            sb.Append(GyroEngageStickSide); sb.Append('|');
            sb.Append(GyroEngageStickDirection); sb.Append('|');
            sb.Append(IrSensorBarPos); sb.Append('|');
            sb.Append(IrSensorBarComp); sb.Append('|');
            sb.Append(IrSmoothing); sb.Append('|');
            sb.Append(PointerMode); sb.Append('|');
            sb.Append(PointerFpsSpeed); sb.Append('|');
            sb.Append(Model3DAppearances); sb.Append('|');
            sb.Append(GyroBiasPitch); sb.Append('|');
            sb.Append(GyroBiasYaw); sb.Append('|');
            sb.Append(GyroBiasRoll); sb.Append('|');
            sb.Append(GyroAuxBiasPitch); sb.Append('|');
            sb.Append(GyroCompassYaw); sb.Append('|');
            sb.Append(GyroSimulation); sb.Append('|');
            sb.Append(GyroSimulationSmoothingMs); sb.Append('|');
            sb.Append(GyroCalibratedDevice); sb.Append('|');
            sb.Append(MagBiasX); sb.Append('|');
            sb.Append(MagBiasY); sb.Append('|');
            sb.Append(MagBiasZ); sb.Append('|');
            sb.Append(MagFieldNorm); sb.Append('|');
            sb.Append(GyroAuxBiasYaw); sb.Append('|');
            sb.Append(GyroAuxBiasRoll); sb.Append('|');
            sb.Append(GyroCalibratedAtUtc); sb.Append('|');
            sb.Append(GyroSpace); sb.Append('|');
            sb.Append(MotionGrip); sb.Append('|');
            sb.Append(GyroPlayerSpaceYawRelaxFactor); sb.Append('|');
            sb.Append(GyroWorldSpaceSideReductionThreshold); sb.Append('|');
            sb.Append(GyroTighteningThresholdDegPerSec); sb.Append('|');
            sb.Append(GyroSmoothingThresholdDegPerSec); sb.Append('|');
            sb.Append(GyroSmoothingWindowMs); sb.Append('|');
            sb.Append(GyroRealWorldCalibration); sb.Append('|');
            sb.Append(GyroAimEngageButton); sb.Append('|');
            sb.Append(GyroAimEngageDeviceGuid); sb.Append('|');
            sb.Append(GyroAimEngageMode); sb.Append('|');
            sb.Append(GyroActivation); sb.Append('|');
            sb.Append(GyroRecenterOnEngage); sb.Append('|');
            // Trigger rumble routing (#102)
            sb.Append(LeftTriggerRouteSource); sb.Append('|');
            sb.Append(RightTriggerRouteSource); sb.Append('|');
            sb.Append(LeftTriggerRouteMode); sb.Append('|');
            sb.Append(RightTriggerRouteMode); sb.Append('|');
            sb.Append(LeftTriggerRouteScale); sb.Append('|');
            sb.Append(RightTriggerRouteScale); sb.Append('|');
            sb.Append(LeftTriggerRouteActivator); sb.Append('|');
            sb.Append(RightTriggerRouteActivator); sb.Append('|');
            sb.Append(LeftTriggerRouteActivatorDeviceGuid); sb.Append('|');
            sb.Append(RightTriggerRouteActivatorDeviceGuid); sb.Append('|');
            sb.Append(LeftTriggerRouteActivatorMode); sb.Append('|');
            sb.Append(RightTriggerRouteActivatorMode); sb.Append('|');
            sb.Append(GyroInvertPitch); sb.Append('|');
            sb.Append(GyroInvertYaw); sb.Append('|');
            sb.Append(GyroInvertRoll); sb.Append('|');
            sb.Append(GyroApplyTuningToPassthrough); sb.Append('|');

            // Inversion overrides
            sb.Append(LeftThumbAxisXInvert); sb.Append('|');
            sb.Append(LeftThumbAxisYInvert); sb.Append('|');
            sb.Append(RightThumbAxisXInvert); sb.Append('|');
            sb.Append(RightThumbAxisYInvert); sb.Append('|');

            sb.Append(AxisToButtonThreshold); sb.Append('|');

            // Motion passthrough source markers
            sb.Append(MotionGyro); sb.Append('|');
            sb.Append(MotionAccel); sb.Append('|');

            // Extended custom mappings (sorted for deterministic checksum)
            lock (_rawDictLock)
            {
                EnsureRawMappingDict();
                if (_rawMappingDict.Count > 0)
                {
                    var keys = new List<string>(_rawMappingDict.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    foreach (var key in keys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_rawMappingDict[key]); sb.Append('|');
                    }
                }
            }

            // MIDI custom mappings (sorted for deterministic checksum)
            lock (_midiDictLock)
            {
                EnsureMidiDict();
                if (_midiMappingDict.Count > 0)
                {
                    var midiKeys = new List<string>(_midiMappingDict.Keys);
                    midiKeys.Sort(StringComparer.Ordinal);
                    foreach (var key in midiKeys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_midiMappingDict[key]); sb.Append('|');
                    }
                }
            }

            // KBM custom mappings (sorted for deterministic checksum)
            lock (_kbmDictLock)
            {
                EnsureKbmDict();
                if (_kbmMappingDict.Count > 0)
                {
                    var kbmKeys = new List<string>(_kbmMappingDict.Keys);
                    kbmKeys.Sort(StringComparer.Ordinal);
                    foreach (var key in kbmKeys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_kbmMappingDict[key]); sb.Append('|');
                    }
                }
            }

            // VR custom mappings (sorted for deterministic checksum). The
            // save pipeline dedups PadSettings BY CHECKSUM, so a lane
            // missing here lets two devices whose settings differ only in
            // that lane collapse into one stored object and the loser
            // silently adopts the survivor's rows on reload.
            lock (_vrDictLock)
            {
                EnsureVrDict();
                if (_vrMappingDict.Count > 0)
                {
                    var vrKeys = new List<string>(_vrMappingDict.Keys);
                    vrKeys.Sort(StringComparer.Ordinal);
                    foreach (var key in vrKeys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_vrMappingDict[key]); sb.Append('|');
                    }
                }
            }

            // Per-mapping deadzones (sorted for deterministic checksum)
            // Under the dict's lock like every other access: this walks the
            // keys and indexes back into the dict, so a concurrent UI-thread
            // Set would otherwise invalidate the enumeration mid-checksum.
            lock (_mappingDeadZoneDictLock)
            {
                EnsureMappingDeadZoneDict();
                if (_mappingDeadZoneDict.Count > 0)
                {
                    sb.Append("MDZ:");
                    var mdzKeys = new List<string>(_mappingDeadZoneDict.Keys);
                    mdzKeys.Sort(StringComparer.Ordinal);
                    foreach (var key in mdzKeys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_mappingDeadZoneDict[key]); sb.Append('|');
                    }
                }
            }

            // Per-mapping bidirectional flags (parallel to the deadzone dict).
            // Without these in the checksum, two devices identical except for a
            // per-mapping Bidirectional flag collide on SaveToFile's dedup and
            // the dropped device inherits the survivor's flag.
            lock (_mappingBidirectionalDictLock)
            {
                EnsureMappingBidirectionalDict();
                if (_mappingBidirectionalDict.Count > 0)
                {
                    sb.Append("MBD:");
                    var mbdKeys = new List<string>(_mappingBidirectionalDict.Keys);
                    mbdKeys.Sort(StringComparer.Ordinal);
                    foreach (var key in mbdKeys)
                    {
                        sb.Append(key); sb.Append('='); sb.Append(_mappingBidirectionalDict[key]); sb.Append('|');
                    }
                }
            }

            // Per-(device, pad) touchpad gesture-detection settings.
            // Same shape as the gyro fix above — without these in the
            // checksum, two devices with otherwise-identical mappings
            // collide on SaveToFile's dedup-by-checksum and the second
            // device's per-pad toggles (EnableRadialZones, EnableTaps,
            // GestureMatchThreshold, the lot) get dropped silently.
            // Symptom: user toggles a Touchpad group checkbox, autosave
            // fires, on next launch the checkbox is back to its prior
            // value because the PadSetting that actually carried the
            // mutation lost the dedup race.
            if (TouchpadSettings != null && TouchpadSettings.Length > 0)
            {
                sb.Append("TPS:");
                // Sort by (DeviceGuid, TouchpadIndex) so two PadSettings
                // with the same set of entries in different array order
                // still hash identically — checksum is content-defined,
                // not order-defined.
                var sortedEntries = new List<PadForge.Engine.Touchpad.TouchpadSettingsEntry>(TouchpadSettings);
                sortedEntries.Sort((a, b) =>
                {
                    int c = StringComparer.OrdinalIgnoreCase.Compare(a?.DeviceGuid ?? "", b?.DeviceGuid ?? "");
                    if (c != 0) return c;
                    return (a?.TouchpadIndex ?? 0).CompareTo(b?.TouchpadIndex ?? 0);
                });
                foreach (var entry in sortedEntries)
                {
                    if (entry?.Settings == null) continue;
                    var s = entry.Settings;
                    sb.Append(entry.DeviceGuid ?? ""); sb.Append('@');
                    sb.Append(entry.TouchpadIndex); sb.Append(':');
                    sb.Append(s.Enabled).Append(',').Append(s.Mode).Append(',').Append(s.CooldownMs).Append(',');
                    sb.Append(s.SwipeDistanceThreshold).Append(',').Append(s.SwipeTimeWindowMs).Append(',');
                    sb.Append(s.EnableFourWaySwipes).Append(',').Append(s.EnableEightWaySwipes).Append(',');
                    sb.Append(s.EnableRadialZones).Append(',').Append(s.RadialZoneCount).Append(',').Append(s.RadialCenterDeadzone).Append(',');
                    sb.Append(s.EnableTouchSpots).Append(',');
                    sb.Append(s.EnableTaps).Append(',').Append(s.TapTimeWindowMs).Append(',').Append(s.TapMaxMotion).Append(',').Append(s.MultiTapGapMs).Append(',');
                    sb.Append(s.EnableLongPress).Append(',').Append(s.LongPressTimeWindowMs).Append(',').Append(s.LongPressMaxMotion).Append(',');
                    sb.Append(s.EnableTwoFingerSwipes).Append(',').Append(s.TwoFingerSwipeAngularTolerance).Append(',');
                    sb.Append(s.EnablePinchSpread).Append(',').Append(s.PinchThreshold).Append(',');
                    sb.Append(s.EnableRotate).Append(',').Append(s.RotateThresholdDegrees).Append(',');
                    sb.Append(s.EnableThreeFingerGestures).Append(',').Append(s.EnableFourFingerGestures).Append(',').Append(s.EnableFiveFingerGestures).Append(',');
                    sb.Append(s.EnableShapeGestures).Append(',').Append(s.GestureMatchThreshold).Append(',');
                    sb.Append(s.EnableJoystickOutput).Append(',').Append(s.JoystickMaxRadius).Append(',').Append(s.JoystickInnerDeadzone).Append(',');
                    sb.Append(s.JoystickDPadMode).Append(',').Append(s.JoystickDPadActivationThreshold).Append(',');
                    sb.Append(s.MouseSensitivityX).Append(',').Append(s.MouseSensitivityY).Append(',');
                    sb.Append(s.MouseInvertX).Append(',').Append(s.MouseInvertY).Append(',');
                    // Momentum / jitter: same dedup-by-checksum trap as every
                    // field above. The profile snapshot stores ONE PadSetting
                    // per distinct checksum and rejoins entries by it, so two
                    // devices differing only here collide and the second
                    // silently adopts the first's glide.
                    sb.Append(s.MouseMomentum).Append(',').Append(s.MouseMomentumDecay).Append(',');
                    sb.Append(s.MouseMomentumMaxSpeed).Append(',').Append(s.MouseMomentumMinLift).Append(',');
                    sb.Append(s.MouseMomentumFlingGain).Append(',').Append(s.MouseMomentumStacking).Append(',');
                    sb.Append(s.MouseJitterReduction).Append(',');
                    sb.Append(s.MouseAcceleration).Append(',');
                    // Only where it is stamped, so a setup saved before it
                    // keeps its checksum.
                    if (s.AccelerationSchema != 0) sb.Append(s.AccelerationSchema).Append(',');
                    sb.Append(s.PointerResponse).Append(',').Append(s.TrackpadThresholdMmPerSec).Append(',');
                    sb.Append(s.TrackpadPadWidthMm).Append(',');
                    sb.Append(s.EnableSwipeHaptics).Append(',').Append(s.SwipeHapticsIntensity).Append(',');
                    sb.Append(s.EnableClickHaptics).Append(',').Append(s.ClickHapticsIntensity).Append(',');
                    // Absolute-pointer region (#9 B-15): same dedup-by-
                    // checksum trap as every field above. All FOUR, not just
                    // the size pair: two pads differing only in region center
                    // would otherwise collide and the second silently adopt
                    // the first's rectangle.
                    sb.Append(s.PointerRegionSizeX).Append(',').Append(s.PointerRegionSizeY).Append(',');
                    sb.Append(s.PointerRegionCenterX).Append(',').Append(s.PointerRegionCenterY).Append(',');
                    // Authored too: it decides whether the region comes from
                    // here or from an imported mapping source, so two pads
                    // differing only in it are genuinely different pads.
                    sb.Append(s.PointerRegionAuthored);
                    sb.Append(',').Append(s.RegionSchema);
                    sb.Append('|');
                }
            }

            // Per-device mouse-gesture settings (issue #200). Same dedup-by-
            // checksum trap as the touchpad block above: without these fields
            // in the checksum, two devices with otherwise-identical mappings
            // collide on SaveToFile's dedup and the second device's Mouse group
            // toggles get dropped silently on relaunch. Sorted by DeviceGuid
            // so the hash is content-defined, not order-defined.
            if (MouseGestureSettings != null && MouseGestureSettings.Length > 0)
            {
                sb.Append("MGS:");
                var sortedMgs = new List<PadForge.Engine.Mouse.MouseGestureSettingsEntry>(MouseGestureSettings);
                sortedMgs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a?.DeviceGuid ?? "", b?.DeviceGuid ?? ""));
                foreach (var entry in sortedMgs)
                {
                    if (entry?.Settings == null) continue;
                    var s = entry.Settings;
                    sb.Append(entry.DeviceGuid ?? ""); sb.Append(':');
                    sb.Append(s.Enabled).Append(',').Append(s.GestureButtons).Append(',');
                    sb.Append(s.FlickThresholdCounts).Append(',').Append(s.CooldownMs);
                    // Custom activation (discussion #216): same dedup trap.
                    // Without these two, devices differing only in the
                    // recorded custom input collide and one gets dropped.
                    sb.Append(',').Append(s.CustomEngageButton ?? "");
                    sb.Append(',').Append(s.CustomEngageDeviceGuid ?? "");
                    sb.Append('|');
                }
            }

            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return BitConverter.ToString(hash, 0, 4).Replace("-", "").ToUpperInvariant();
        }

        /// <summary>
        /// Updates the <see cref="PadSettingChecksum"/> property from the current values.
        /// Call this after modifying any mapping properties.
        /// </summary>
        public void UpdateChecksum()
        {
            PadSettingChecksum = ComputeChecksum();
        }

        // ─────────────────────────────────────────────
        //  Convenience: Check if anything is mapped
        // ─────────────────────────────────────────────

        /// <summary>
        /// Returns true if at least one mapping property has a non-empty descriptor.
        /// </summary>
        [XmlIgnore]
        public bool HasAnyMapping =>
            !string.IsNullOrEmpty(ButtonA) ||
            !string.IsNullOrEmpty(ButtonB) ||
            !string.IsNullOrEmpty(ButtonX) ||
            !string.IsNullOrEmpty(ButtonY) ||
            !string.IsNullOrEmpty(LeftShoulder) ||
            !string.IsNullOrEmpty(RightShoulder) ||
            !string.IsNullOrEmpty(ButtonBack) ||
            !string.IsNullOrEmpty(ButtonStart) ||
            !string.IsNullOrEmpty(ButtonGuide) ||
            !string.IsNullOrEmpty(LeftThumbButton) ||
            !string.IsNullOrEmpty(RightThumbButton) ||
            !string.IsNullOrEmpty(ButtonShare) ||
            !string.IsNullOrEmpty(ButtonMute) ||
            !string.IsNullOrEmpty(LeftPaddle) ||
            !string.IsNullOrEmpty(RightPaddle) ||
            !string.IsNullOrEmpty(LeftFunction) ||
            !string.IsNullOrEmpty(RightFunction) ||
            !string.IsNullOrEmpty(DPad) ||
            !string.IsNullOrEmpty(DPadUp) ||
            !string.IsNullOrEmpty(DPadDown) ||
            !string.IsNullOrEmpty(DPadLeft) ||
            !string.IsNullOrEmpty(DPadRight) ||
            !string.IsNullOrEmpty(LeftTrigger) ||
            !string.IsNullOrEmpty(RightTrigger) ||
            !string.IsNullOrEmpty(PressureButtonA) ||
            !string.IsNullOrEmpty(PressureButtonB) ||
            !string.IsNullOrEmpty(PressureButtonX) ||
            !string.IsNullOrEmpty(PressureButtonY) ||
            !string.IsNullOrEmpty(PressureLeftShoulder) ||
            !string.IsNullOrEmpty(PressureRightShoulder) ||
            !string.IsNullOrEmpty(PressureDPadUp) ||
            !string.IsNullOrEmpty(PressureDPadDown) ||
            !string.IsNullOrEmpty(PressureDPadLeft) ||
            !string.IsNullOrEmpty(PressureDPadRight) ||
            !string.IsNullOrEmpty(LeftThumbAxisX) ||
            !string.IsNullOrEmpty(LeftThumbAxisY) ||
            !string.IsNullOrEmpty(RightThumbAxisX) ||
            !string.IsNullOrEmpty(RightThumbAxisY) ||
            !string.IsNullOrEmpty(LeftThumbAxisXNeg) ||
            !string.IsNullOrEmpty(LeftThumbAxisYNeg) ||
            !string.IsNullOrEmpty(RightThumbAxisXNeg) ||
            !string.IsNullOrEmpty(RightThumbAxisYNeg) ||
            !string.IsNullOrEmpty(TouchpadX1) ||
            !string.IsNullOrEmpty(TouchpadY1) ||
            !string.IsNullOrEmpty(TouchpadX2) ||
            !string.IsNullOrEmpty(TouchpadY2) ||
            !string.IsNullOrEmpty(TouchpadContact1) ||
            !string.IsNullOrEmpty(TouchpadContact2) ||
            !string.IsNullOrEmpty(TouchpadClick) ||
            (RawMappingEntries != null && RawMappingEntries.Length > 0) ||
            (_rawMappingDict != null && _rawMappingDict.Count > 0) ||
            (MidiMappingEntries != null && MidiMappingEntries.Length > 0) ||
            (_midiMappingDict != null && _midiMappingDict.Count > 0) ||
            (KbmMappingEntries != null && KbmMappingEntries.Length > 0) ||
            (_kbmMappingDict != null && _kbmMappingDict.Count > 0) ||
            (VrMappingEntries != null && VrMappingEntries.Length > 0) ||
            (_vrMappingDict != null && _vrMappingDict.Count > 0);

        /// <summary>
        /// Replaces standard, raw, MIDI, keyboard/mouse, and VR descriptors and
        /// their deadzone/bidirectional companions. Preserves per-device tuning.
        /// Each dictionary replacement shares its readers' operation lock.
        /// </summary>
        /// <param name="seed">Final descriptor values keyed by target. Frequent
        /// writers supply these values so polling never sees a temporary blank.
        /// Omitted descriptors are cleared.</param>
        /// <param name="deadZoneSeed">Final per-target deadzones. Default values are omitted.</param>
        /// <param name="bidirectionalSeed">Final per-target bidirectional flags.</param>
        public void ClearMappingDescriptors(IReadOnlyDictionary<string, string> seed = null,
            IReadOnlyDictionary<string, string> deadZoneSeed = null,
            IReadOnlyDictionary<string, string> bidirectionalSeed = null)
        {
            // Standard mapping properties. Assigned once each, from the seed when
            // the caller supplied one, so no property is ever transiently empty
            // when it is about to be repopulated.
            string V(string name) =>
                seed != null && seed.TryGetValue(name, out var v) && v != null ? v : "";

            ButtonA = V(nameof(ButtonA));
            ButtonB = V(nameof(ButtonB));
            ButtonX = V(nameof(ButtonX));
            ButtonY = V(nameof(ButtonY));
            LeftShoulder = V(nameof(LeftShoulder));
            RightShoulder = V(nameof(RightShoulder));
            ButtonBack = V(nameof(ButtonBack));
            ButtonStart = V(nameof(ButtonStart));
            ButtonGuide = V(nameof(ButtonGuide));
            LeftThumbButton = V(nameof(LeftThumbButton));
            RightThumbButton = V(nameof(RightThumbButton));
            ButtonShare = V(nameof(ButtonShare));
            ButtonMute = V(nameof(ButtonMute));
            LeftPaddle = V(nameof(LeftPaddle));
            RightPaddle = V(nameof(RightPaddle));
            LeftFunction = V(nameof(LeftFunction));
            RightFunction = V(nameof(RightFunction));
            DPad = V(nameof(DPad));
            DPadUp = V(nameof(DPadUp));
            DPadDown = V(nameof(DPadDown));
            DPadLeft = V(nameof(DPadLeft));
            DPadRight = V(nameof(DPadRight));
            LeftTrigger = V(nameof(LeftTrigger));
            RightTrigger = V(nameof(RightTrigger));
            PressureButtonA = V(nameof(PressureButtonA));
            PressureButtonB = V(nameof(PressureButtonB));
            PressureButtonX = V(nameof(PressureButtonX));
            PressureButtonY = V(nameof(PressureButtonY));
            PressureLeftShoulder = V(nameof(PressureLeftShoulder));
            PressureRightShoulder = V(nameof(PressureRightShoulder));
            PressureDPadUp = V(nameof(PressureDPadUp));
            PressureDPadDown = V(nameof(PressureDPadDown));
            PressureDPadLeft = V(nameof(PressureDPadLeft));
            PressureDPadRight = V(nameof(PressureDPadRight));
            LeftThumbAxisX = V(nameof(LeftThumbAxisX));
            LeftThumbAxisY = V(nameof(LeftThumbAxisY));
            RightThumbAxisX = V(nameof(RightThumbAxisX));
            RightThumbAxisY = V(nameof(RightThumbAxisY));
            LeftThumbAxisXNeg = V(nameof(LeftThumbAxisXNeg));
            LeftThumbAxisYNeg = V(nameof(LeftThumbAxisYNeg));
            RightThumbAxisXNeg = V(nameof(RightThumbAxisXNeg));
            RightThumbAxisYNeg = V(nameof(RightThumbAxisYNeg));
            TouchpadX1 = V(nameof(TouchpadX1));
            TouchpadY1 = V(nameof(TouchpadY1));
            TouchpadX2 = V(nameof(TouchpadX2));
            TouchpadY2 = V(nameof(TouchpadY2));
            TouchpadContact1 = V(nameof(TouchpadContact1));
            TouchpadContact2 = V(nameof(TouchpadContact2));
            TouchpadClick = V(nameof(TouchpadClick));

            // Raw descriptors share storage with device tuning. Copy that tuning
            // before publishing the replacement descriptors under the same lock.
            lock (_rawDictLock)
            {
                EnsureRawMappingDict();
                var preserved = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kvp in _rawMappingDict)
                    if (IsPerDeviceTuningKey(kvp.Key))
                        preserved[kvp.Key] = kvp.Value;
                foreach (var kvp in CopyMappingSeed(seed, "Raw"))
                    preserved[kvp.Key] = kvp.Value;
                _rawMappingDict = preserved;
                RawMappingEntries = null;
            }
            lock (_midiDictLock)
            {
                _midiMappingDict = CopyMappingSeed(seed, "Midi");
                MidiMappingEntries = null;
            }
            lock (_kbmDictLock)
            {
                _kbmMappingDict = CopyMappingSeed(seed, "Kbm");
                KbmMappingEntries = null;
            }
            lock (_vrDictLock)
            {
                _vrMappingDict = CopyMappingSeed(seed, "Vr");
                VrMappingEntries = null;
            }
            lock (_mappingDeadZoneDictLock)
            {
                _mappingDeadZoneDict = CopyMappingSeed(deadZoneSeed, null, static value => value != "0" && value != "50");
                MappingDeadZoneEntries = null;
            }
            lock (_mappingBidirectionalDictLock)
            {
                _mappingBidirectionalDict = CopyMappingSeed(bidirectionalSeed, null, static value => value != "0");
                MappingBidirectionalEntries = null;
            }
        }

        private static Dictionary<string, string> CopyMappingSeed(IReadOnlyDictionary<string, string> seed,
            string prefix, Func<string, bool> includeValue = null)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (seed == null) return result;
            foreach (var pair in seed)
                if ((prefix == null || pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                    && !string.IsNullOrEmpty(pair.Value) && (includeValue == null || includeValue(pair.Value)))
                    result[pair.Key] = pair.Value;
            return result;
        }

        /// <summary>True for Extended-dict keys that are per-device TUNING (steering mode +
        /// tunables, Extended stick/trigger deadzone/range/curve) rather than input-routing
        /// descriptors. These survive <see cref="ClearMappingDescriptors"/> so a descriptor
        /// rewrite can't wipe a device's tuning.</summary>
        private static bool IsPerDeviceTuningKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return false;
            if (k.StartsWith("Stick", StringComparison.Ordinal) && k.Contains("Steer", StringComparison.Ordinal))
                return true;
            // Motion Lean input tuning (Gyro group's Motion Steering card):
            // MotionSteerInner / MotionSteerOuter / MotionSteerOrient. Per-device
            // tuning, not an input-routing descriptor — without this, the
            // descriptor-bleed cleanup reset a non-selected device's tilt setup
            // to defaults on every device-switch save.
            if (k.StartsWith("MotionSteer", StringComparison.Ordinal))
                return true;
            // Flick Stick card tuning (#225): FlickStickDots / Time /
            // Threshold / SnapMode / SnapStrength / ForwardDz / Smoothing /
            // OnEngage. Per-device tuning, not input routing, same as the
            // Motion Steering keys above.
            if (k.StartsWith("FlickStick", StringComparison.Ordinal))
                return true;
            // Stick trackball tuning (#291): KbmMouseMomentum /
            // KbmMouseMomentumGlide, the Sticks group's Momentum rows on a
            // KBM slot's mouse stick. Same class as the steering keys:
            // without this, the descriptor rewrite wiped the toggle within
            // seconds of enabling it (owner-reported: momentum died after
            // 5-10 s and needed the checkbox re-toggled).
            if (k.StartsWith("KbmMouseMomentum", StringComparison.Ordinal))
                return true;
            // Gyro Tilt envelope tuning (#292): GyroTiltRange /
            // GyroTiltInner, the Gyro group's tilt card. Found as the
            // unlisted sibling while fixing the momentum keys above.
            if (k.StartsWith("GyroTilt", StringComparison.Ordinal))
                return true;
            if (k.StartsWith("RawStick", StringComparison.Ordinal))
                return true;
            if (k.StartsWith("RawTrigger", StringComparison.Ordinal)
                && (k.EndsWith("Dz", StringComparison.Ordinal) || k.EndsWith("Adz", StringComparison.Ordinal)
                    || k.EndsWith("Mr", StringComparison.Ordinal) || k.EndsWith("Curve", StringComparison.Ordinal)))
                return true;
            return false;
        }

        /// <summary>
        /// Returns all non-empty mapping descriptor strings from this PadSetting.
        /// Includes standard button/axis/dpad/trigger mappings, Extended, and MIDI custom entries.
        /// </summary>
        public List<string> GetAllMappingDescriptors()
        {
            var result = new List<string>();
            void Add(string d) { if (!string.IsNullOrEmpty(d)) result.Add(d); }

            // Buttons
            Add(ButtonA); Add(ButtonB); Add(ButtonX); Add(ButtonY);
            Add(LeftShoulder); Add(RightShoulder);
            Add(ButtonBack); Add(ButtonStart); Add(ButtonGuide);
            Add(LeftThumbButton); Add(RightThumbButton);
            Add(ButtonShare);
            Add(ButtonMute); Add(LeftPaddle); Add(RightPaddle);
            Add(LeftFunction); Add(RightFunction);

            // D-Pad
            Add(DPad); Add(DPadUp); Add(DPadDown); Add(DPadLeft); Add(DPadRight);

            // Triggers
            Add(LeftTrigger); Add(RightTrigger);

            // Button pressure
            Add(PressureButtonA); Add(PressureButtonB); Add(PressureButtonX); Add(PressureButtonY);
            Add(PressureLeftShoulder); Add(PressureRightShoulder);
            Add(PressureDPadUp); Add(PressureDPadDown); Add(PressureDPadLeft); Add(PressureDPadRight);

            // Thumbstick axes
            Add(LeftThumbAxisX); Add(LeftThumbAxisY);
            Add(RightThumbAxisX); Add(RightThumbAxisY);
            Add(LeftThumbAxisXNeg); Add(LeftThumbAxisYNeg);
            Add(RightThumbAxisXNeg); Add(RightThumbAxisYNeg);

            // Touchpad
            Add(TouchpadX1); Add(TouchpadY1);
            Add(TouchpadX2); Add(TouchpadY2);
            Add(TouchpadContact1); Add(TouchpadContact2);
            Add(TouchpadClick);

            // Extended custom mappings
            if (RawMappingEntries != null)
            {
                foreach (var e in RawMappingEntries)
                    Add(e.Value);
            }

            // MIDI custom mappings
            if (MidiMappingEntries != null)
            {
                foreach (var e in MidiMappingEntries)
                    Add(e.Value);
            }

            // KBM custom mappings
            if (KbmMappingEntries != null)
            {
                foreach (var e in KbmMappingEntries)
                    Add(e.Value);
            }

            // VR custom mappings
            if (VrMappingEntries != null)
            {
                foreach (var e in VrMappingEntries)
                    Add(e.Value);
            }

            return result;
        }

        // ─────────────────────────────────────────────
        //  Display
        // ─────────────────────────────────────────────

        public override string ToString()
        {
            int count = 0;
            if (!string.IsNullOrEmpty(ButtonA)) count++;
            if (!string.IsNullOrEmpty(ButtonB)) count++;
            if (!string.IsNullOrEmpty(ButtonX)) count++;
            if (!string.IsNullOrEmpty(ButtonY)) count++;
            if (!string.IsNullOrEmpty(LeftThumbAxisX)) count++;
            if (!string.IsNullOrEmpty(LeftThumbAxisY)) count++;
            if (!string.IsNullOrEmpty(RightThumbAxisX)) count++;
            if (!string.IsNullOrEmpty(RightThumbAxisY)) count++;
            if (!string.IsNullOrEmpty(LeftTrigger)) count++;
            if (!string.IsNullOrEmpty(RightTrigger)) count++;

            return $"PadSetting [{PadSettingChecksum}] ({count} mapped)";
        }

        // ─────────────────────────────────────────────
        //  JSON serialization for copy/paste
        // ─────────────────────────────────────────────

        /// <summary>
        /// Names every PadForge release's copy has carried since 1.0.0 and no
        /// other program's preset carries (#600). Every release's ToJson
        /// writes every name of its <see cref="CopyablePropertyNames"/>, empty
        /// or not, and these nine are in the list of every release from 1.0.0
        /// on (read from each release's tag). A copy from 2.1.0 on also
        /// carries __OutputType. Another program's preset may share names
        /// such as ButtonA, which must not make it paste: its bindings bind
        /// nothing here and its tuning is in its own units.
        /// </summary>
        internal static readonly IReadOnlyList<string> OwnCopyNames = new[]
        {
            nameof(AxisToButtonThreshold),
            nameof(LeftThumbAntiDeadZone), nameof(RightThumbAntiDeadZone),
            nameof(LeftThumbAxisXInvert), nameof(LeftThumbAxisYInvert),
            nameof(RightThumbAxisXInvert), nameof(RightThumbAxisYInvert),
            nameof(LeftThumbLinear), nameof(RightThumbLinear),
        };

        /// <summary>Names of all copyable properties (excludes identity and game-specific fields).</summary>
        private static readonly string[] CopyablePropertyNames = new[]
        {
            // Buttons
            nameof(ButtonA), nameof(ButtonB), nameof(ButtonX), nameof(ButtonY),
            nameof(LeftShoulder), nameof(RightShoulder),
            nameof(ButtonBack), nameof(ButtonStart), nameof(ButtonGuide),
            nameof(ButtonShare),
            nameof(ButtonMute), nameof(LeftPaddle), nameof(RightPaddle),
            nameof(LeftFunction), nameof(RightFunction),
            nameof(LeftThumbButton), nameof(RightThumbButton),
            // D-Pad
            nameof(DPad), nameof(DPadUp), nameof(DPadDown), nameof(DPadLeft), nameof(DPadRight),
            // Triggers
            nameof(LeftTrigger), nameof(RightTrigger),
            nameof(LeftTriggerDeadZone), nameof(RightTriggerDeadZone),
            nameof(LeftTriggerAntiDeadZone), nameof(RightTriggerAntiDeadZone),
            nameof(LeftTriggerMaxRange), nameof(RightTriggerMaxRange),
            // Button pressure
            nameof(PressureButtonA), nameof(PressureButtonB), nameof(PressureButtonX), nameof(PressureButtonY),
            nameof(PressureLeftShoulder), nameof(PressureRightShoulder),
            nameof(PressureDPadUp), nameof(PressureDPadDown), nameof(PressureDPadLeft), nameof(PressureDPadRight),
            // Sticks
            nameof(LeftThumbAxisX), nameof(LeftThumbAxisY),
            nameof(RightThumbAxisX), nameof(RightThumbAxisY),
            nameof(LeftThumbAxisXNeg), nameof(LeftThumbAxisYNeg),
            nameof(RightThumbAxisXNeg), nameof(RightThumbAxisYNeg),
            // Dead zones
            nameof(LeftThumbDeadZoneX), nameof(LeftThumbDeadZoneY),
            nameof(RightThumbDeadZoneX), nameof(RightThumbDeadZoneY),
            nameof(LeftThumbDeadZoneShape), nameof(RightThumbDeadZoneShape),
            nameof(LeftThumbAntiDeadZone), nameof(RightThumbAntiDeadZone),
            nameof(LeftThumbAntiDeadZoneX), nameof(LeftThumbAntiDeadZoneY),
            nameof(RightThumbAntiDeadZoneX), nameof(RightThumbAntiDeadZoneY),
            nameof(LeftThumbLinear), nameof(RightThumbLinear),
            // The two BARE sensitivity knobs, not just their curve twins. They
            // were the only 2 of 168 persisted [XmlElement] string properties
            // missing from this list AND from ComputeChecksum, so CloneDeep
            // dropped them and the keyboard-and-mouse Mouse/Scroll Speed knob
            // reverted to "1" on every load.
            nameof(LeftThumbSensitivity), nameof(RightThumbSensitivity),
            nameof(LeftThumbSensitivityCurveX), nameof(LeftThumbSensitivityCurveY),
            nameof(RightThumbSensitivityCurveX), nameof(RightThumbSensitivityCurveY),
            nameof(LeftTriggerSensitivityCurve), nameof(RightTriggerSensitivityCurve),
            nameof(LeftThumbMaxRangeX), nameof(LeftThumbMaxRangeY),
            nameof(RightThumbMaxRangeX), nameof(RightThumbMaxRangeY),
            nameof(LeftThumbMaxRangeXNeg), nameof(LeftThumbMaxRangeYNeg),
            nameof(RightThumbMaxRangeXNeg), nameof(RightThumbMaxRangeYNeg),
            nameof(LeftThumbCenterOffsetX), nameof(LeftThumbCenterOffsetY),
            nameof(RightThumbCenterOffsetX), nameof(RightThumbCenterOffsetY),
            nameof(LeftThumbBoundaryMap), nameof(RightThumbBoundaryMap),
            // Force feedback
            nameof(ForceType), nameof(ForceOverall), nameof(ForceSwapMotor),
            nameof(TriggerRumbleFold),
            nameof(LeftMotorStrength), nameof(RightMotorStrength),
            nameof(RotationRange), nameof(RotationRangeEnabled), nameof(AutoCenterStrength), nameof(WheelRpmLeds),
            // Novint Falcon (#521)
            nameof(FalconFeel), nameof(FalconSpring), nameof(FalconKickButton), nameof(FalconKick),
            nameof(FalconShake), nameof(FalconBraceButton), nameof(FalconPreloadButton),
            nameof(FalconGravity), nameof(FalconForceCap),
            // Wheel centering (#588)
            nameof(CenteringMode), nameof(CenteringVehicle), nameof(CenteringSpeedSource), nameof(CenteringFixedSpeed),
            nameof(CenteringWeight), nameof(CenteringOnCenter), nameof(CenteringAssist), nameof(CenteringDamping),
            nameof(CenteringFriction), nameof(CenteringGrip), nameof(CenteringWheelTorque), nameof(CenteringWheelRange),
            nameof(SteeringAngleRumbleEnabled), nameof(SteeringAngleRumbleAxis), nameof(SteeringAngleRumbleStrength), nameof(SteeringAngleRumbleDeadzone),
            nameof(SteeringAngleRumbleMotor),
            // Steering at-lock feedback (#94)
            nameof(SteeringLockRumbleEnabled), nameof(SteeringLockTriggerVibEnabled),
            nameof(SteeringLockLightbarEnabled), nameof(SteeringLockATResistanceEnabled),
            nameof(SteeringLockPulseMs), nameof(SteeringLockLightbarColor), nameof(SteeringLockLightbarFadeMs),
            nameof(SteeringLockLightbarColorSource), nameof(SteeringLockLightbarPaletteCsv),
            nameof(SteeringLockLightbarHoldMs),
            // Impulse trigger motors (Xbox One+)
            nameof(ImpulseOverallGain),
            nameof(ImpulseLeftStrength), nameof(ImpulseRightStrength),
            nameof(ImpulseSwapTriggers),
            nameof(AtVibrationToImpulseEnabled),
            nameof(ConstantTriggerForceEnabled),
            nameof(ConstantTriggerForceLeft), nameof(ConstantTriggerForceRight),
            nameof(AudioRumbleTriggersEnabled),
            nameof(AudioRumbleTriggersSensitivity), nameof(AudioRumbleTriggersCutoffHz),
            nameof(AudioRumbleLeftTrigger), nameof(AudioRumbleRightTrigger),
            // Trigger rumble routing (#102). Omitting these from the clone list
            // makes the Trigger Routing card revert to defaults on restart and
            // breaks copy/paste, the same failure the Gyro tuning note below warns about.
            nameof(LeftTriggerRouteSource), nameof(RightTriggerRouteSource),
            nameof(LeftTriggerRouteMode), nameof(RightTriggerRouteMode),
            nameof(LeftTriggerRouteScale), nameof(RightTriggerRouteScale),
            nameof(LeftTriggerRouteActivator), nameof(RightTriggerRouteActivator),
            nameof(LeftTriggerRouteActivatorDeviceGuid), nameof(RightTriggerRouteActivatorDeviceGuid),
            nameof(LeftTriggerRouteActivatorMode), nameof(RightTriggerRouteActivatorMode),
            // Audio bass rumble
            nameof(AudioRumbleEnabled), nameof(AudioRumbleSensitivity),
            nameof(AudioRumbleCutoffHz), nameof(AudioRumbleLeftMotor), nameof(AudioRumbleRightMotor),
            // Constant force
            nameof(ConstantForceEnabled), nameof(ConstantForceX), nameof(ConstantForceY),
            // Gyro tuning — per-(device, slot). Omitting these from the
            // clone list is the bug that makes Gyro group sliders revert on
            // restart: LoadFromFile's CloneDeep would drop them, leaving
            // every in-memory PadSetting at constructor defaults regardless
            // of what the XML round-tripped through the XmlSerializer.
            nameof(GyroSensitivityH), nameof(GyroSensitivityV),
            nameof(GyroDeadZoneDegPerSec), nameof(GyroSmoothingAlpha),
            nameof(GyroAcceleration), nameof(GyroOutputCurve),
            nameof(GyroSensitivityUnits), nameof(GyroEasyAimStickThreshold),
            nameof(GyroEngageStickSide), nameof(GyroEngageStickDirection),
            nameof(IrSensorBarPos), nameof(IrSensorBarComp), nameof(IrSmoothing),
            nameof(PointerMode), nameof(PointerFpsSpeed),
            // 3D preview colorway per virtual controller. Omitted here it
            // survives the XmlSerializer but CloneDeep drops it on load, so
            // the picked skin reverts on restart (the same failure the notes
            // above describe for the Gyro and Trigger Routing fields).
            nameof(Model3DAppearances),
            nameof(GyroBiasPitch), nameof(GyroBiasYaw), nameof(GyroBiasRoll),
            nameof(GyroAuxBiasPitch), nameof(GyroAuxBiasYaw), nameof(GyroAuxBiasRoll),
            nameof(GyroCompassYaw),
            nameof(GyroSimulation), nameof(GyroSimulationSmoothingMs), nameof(GyroCalibratedDevice),
            nameof(MagBiasX), nameof(MagBiasY), nameof(MagBiasZ), nameof(MagFieldNorm),
            nameof(GyroCalibratedAtUtc),
            nameof(GyroSpace), nameof(MotionGrip), nameof(GyroPlayerSpaceYawRelaxFactor),
            nameof(GyroWorldSpaceSideReductionThreshold),
            nameof(GyroTighteningThresholdDegPerSec),
            nameof(GyroSmoothingThresholdDegPerSec),
            nameof(GyroSmoothingWindowMs), nameof(GyroRealWorldCalibration),
            nameof(GyroAimEngageButton), nameof(GyroAimEngageDeviceGuid),
            nameof(GyroAimEngageMode), nameof(GyroActivation), nameof(GyroRecenterOnEngage),
            nameof(GyroInvertPitch), nameof(GyroInvertYaw), nameof(GyroInvertRoll),
            nameof(GyroApplyTuningToPassthrough),
            // Axis inversion
            nameof(LeftThumbAxisXInvert), nameof(LeftThumbAxisYInvert),
            nameof(RightThumbAxisXInvert), nameof(RightThumbAxisYInvert),
            // Threshold
            nameof(AxisToButtonThreshold),
            // Touchpad
            nameof(TouchpadX1), nameof(TouchpadY1),
            nameof(TouchpadX2), nameof(TouchpadY2),
            nameof(TouchpadContact1), nameof(TouchpadContact2),
            nameof(TouchpadClick),
            // Motion passthrough
            nameof(MotionGyro), nameof(MotionAccel),
        };

        /// <summary>Optional payload populated by the clipboard copy
        /// path with this device's slice of the slot's MappingSet
        /// rows — i.e. every Base/Shift row where this device's
        /// GUID appears in Sources, with only those device-owned
        /// Sources retained. Round-trips multi-source ExtraSources,
        /// CombineMode and CombineExpression across Copy / Paste /
        /// Copy From. Not serialized by the on-disk XML path.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public System.Collections.Generic.List<MappingRow> DeviceScopedMultiSourceRows { get; set; }

        /// <summary>Whole-slot snapshot of every row in the source
        /// slot's MappingSet, with source DeviceGuids preserved as-is.
        /// Used by Copy / Paste so a multi-device slot round-trips ALL
        /// devices' contributions instead of just the source slot's
        /// currently-selected device. Paste replaces the target slot's
        /// MappingSet wholesale from this list; sources whose device
        /// isn't on the target slot stay in the table but are inert
        /// until that device is assigned. Not serialized to the on-disk
        /// XML — this only travels through clipboard JSON.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public System.Collections.Generic.List<MappingRow> SlotMultiSourceRows { get; set; }

        /// <summary>Opaque JSON payload carrying the per-(slot, device)
        /// configs (lighting / adaptive triggers / Mic LED / Player LED
        /// / audio-reactive / palette / tone filter). One entry per
        /// (slot, device) plus the slot anchor. Set by the App-side Copy
        /// path, consumed by the App-side Paste path. PadSetting just
        /// round-trips the string verbatim so the Engine stays free of
        /// App-ViewModel references.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotDeviceConfigsJson { get; set; }

        /// <summary>Opaque JSON payload for the Extended custom layout
        /// snapshot (thumbstick / trigger / POV / button counts, OEM /
        /// Product strings, FFB toggle).</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotExtendedConfigJson { get; set; }

        /// <summary>Opaque JSON payload for the MIDI slot layout
        /// snapshot (channel, velocity, CC + note ranges).</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotMidiConfigJson { get; set; }

        /// <summary>Opaque JSON payload for the KBM slot configuration
        /// snapshot (SOCD mode + key pairs, discussion #205).</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotKbmConfigJson { get; set; }

        /// <summary>Opaque JSON payload for the slot's shift authoring
        /// (ShiftActivators + Base flyout appearance), so Copy / Paste carries
        /// shift layers like Copy From does (#119).</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotShiftActivatorsJson { get; set; }

        /// <summary>Opaque JSON payload for the slot's radial / touch menu
        /// definitions (#9 B-17, MappingSet.Menus), so Copy / Paste carries
        /// the menu editor state like the shift authoring above.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotMenusJson { get; set; }

        /// <summary>Opaque JSON payload for the rest of the slot's own
        /// MappingSet state: the rumble-audio config (#236), the gamepad
        /// SOCD authoring (#240) and Keep Awake (#270).
        ///
        /// <para>These are the "not Rows" family that every OTHER container
        /// copy already carried. CloneMappingSetDeep carries them for profile
        /// snapshots and the whole-slot Copy From carries them in process, but
        /// the clipboard did not, so a Copy / Paste silently left them behind
        /// while claiming to carry all settings. ApplySlotMappingSetFromRows
        /// re-seeds the DESTINATION's values across the row swap, which is
        /// correct on its own and was mistaken for a deliberate exclusion.
        ///
        /// <para>The KBM SOCD twin does NOT ride here. It lives on
        /// KbmSlotConfig rather than the MappingSet and already crosses via
        /// SlotKbmConfigJson, which is exactly why only the gamepad half was
        /// missing.</para></summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotSetExtrasJson { get; set; }

        /// <summary>Opaque JSON payload carrying the slot's macros, as the
        /// same envelope the macro list's own clipboard already uses
        /// (#112), so a slot Copy / Paste and a macro Copy / Paste agree on
        /// the wire shape and the re-scoping rules.
        ///
        /// <para>Macros were left out of slot Copy on purpose when the Macros
        /// tab sat visibly apart and "Copy" on the Mappings tab read as
        /// "not macros" on its own. That stopped being self-explanatory: the
        /// tooltip says all settings, every OTHER whole-slot transfer (profile
        /// apply, the macro list's Copy From) already carries them, and the
        /// one exception the interface did not name became the confusing
        /// part.</para></summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotMacrosJson { get; set; }

        /// <summary>Opaque JSON payload carrying every device's PadSetting
        /// on the source slot. The outer PadSetting that wraps this field
        /// still carries the originally-selected device's tuning (legacy
        /// shape); this array carries the FULL set so all devices'
        /// per-device tuning (deadzones, sensitivity curves, FFB, Gyro,
        /// TouchpadSettings) round-trips through Copy / Paste and Copy
        /// From. Format: <see cref="PerDeviceSettingsEntry"/>[] serialized
        /// via <c>System.Text.Json</c>. Each entry's PadSettingJson is a
        /// nested PadSetting.ToJson() string with slot-level fields
        /// (this one included) zeroed so the nesting doesn't recurse.
        /// Set by the App-side Copy path; consumed by the App-side Paste
        /// path. PadSetting just round-trips the string verbatim so the
        /// Engine stays free of App-ViewModel references.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotPerDeviceSettingsJson { get; set; }

        /// <summary>The HIDMaestro profile of the slot the payload was copied
        /// from. A lettered slot's raw rows are read by its wire: a Switch Pro
        /// and a Switch 2 Pro put one control at different raw indices, and a
        /// Valve pad's wire is not a custom Extended layout. A payload
        /// without it is read as the type's default wire.</summary>
        [System.Xml.Serialization.XmlIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string SlotProfileId { get; set; }

        /// <summary>
        /// Serializes all copyable mapping/deadzone/FF properties to a JSON string.
        /// Used for clipboard copy/paste of controller settings.
        /// </summary>
        public string ToJson(VirtualControllerType outputType = VirtualControllerType.Xbox, bool isExtended = false)
        {
            // Flush live dicts to arrays before serializing.
            FlushRawMappings();
            FlushMidiMappings();
            FlushKbmMappings();
            FlushVrMappings();
            FlushMappingDeadZones();
            FlushMappingBidirectional();

            var dict = new Dictionary<string, string>();
            var type = GetType();

            // Embed layout metadata for cross-layout paste support.
            dict["__OutputType"] = ((int)outputType).ToString();
            dict["__IsExtended"] = isExtended ? "1" : "0";

            foreach (string name in CopyablePropertyNames)
            {
                var prop = type.GetProperty(name);
                if (prop != null)
                    dict[name] = prop.GetValue(this) as string ?? "";
            }

            // Include Extended/MIDI/KBM/VR mapping arrays if present.
            if (RawMappingEntries != null && RawMappingEntries.Length > 0)
            {
                var extendedList = new List<Dictionary<string, string>>();
                foreach (var e in RawMappingEntries)
                    extendedList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__ExtendedMappings"] = JsonSerializer.Serialize(extendedList);
            }
            if (MidiMappingEntries != null && MidiMappingEntries.Length > 0)
            {
                var midiList = new List<Dictionary<string, string>>();
                foreach (var e in MidiMappingEntries)
                    midiList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__MidiMappings"] = JsonSerializer.Serialize(midiList);
            }
            if (KbmMappingEntries != null && KbmMappingEntries.Length > 0)
            {
                var kbmList = new List<Dictionary<string, string>>();
                foreach (var e in KbmMappingEntries)
                    kbmList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__KbmMappings"] = JsonSerializer.Serialize(kbmList);
            }
            if (VrMappingEntries != null && VrMappingEntries.Length > 0)
            {
                var vrList = new List<Dictionary<string, string>>();
                foreach (var e in VrMappingEntries)
                    vrList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__VrMappings"] = JsonSerializer.Serialize(vrList);
            }
            if (MappingDeadZoneEntries != null && MappingDeadZoneEntries.Length > 0)
            {
                var mdzList = new List<Dictionary<string, string>>();
                foreach (var e in MappingDeadZoneEntries)
                    mdzList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__MappingDeadZones"] = JsonSerializer.Serialize(mdzList);
            }
            if (MappingBidirectionalEntries != null && MappingBidirectionalEntries.Length > 0)
            {
                var bidirList = new List<Dictionary<string, string>>();
                foreach (var e in MappingBidirectionalEntries)
                    bidirList.Add(new Dictionary<string, string> { ["Key"] = e.Key, ["Value"] = e.Value });
                dict["__MappingBidirectional"] = JsonSerializer.Serialize(bidirList);
            }

            // v3.3: per-(device, pad) Touchpad group settings (gesture
            // toggles + thresholds + Stick/D-Pad output + Mouse output).
            // Without this, Copy / Paste of a slot's settings silently
            // wipes the target's Touchpad group state because CopyFrom calls
            // DeepCopyTouchpadSettings with a null source, which returns
            // null and overwrites the target's existing array.
            if (TouchpadSettings != null && TouchpadSettings.Length > 0)
            {
                dict["__TouchpadSettings"] = JsonSerializer.Serialize(TouchpadSettings);
            }

            // Per-device mouse-gesture settings (issue #200): same sentinel-
            // key round-trip as the touchpad twin, so Copy / Paste of a
            // slot's settings carries the Mouse group state.
            if (MouseGestureSettings != null && MouseGestureSettings.Length > 0)
            {
                dict["__MouseGestureSettings"] = JsonSerializer.Serialize(MouseGestureSettings);
            }

            // Opaque per-slot config snapshots (the per-(slot, device)
            // lighting / trigger / audio bag, custom layout for Extended,
            // CC + note layout for MIDI). The caller serializes the
            // App-side DTOs into
            // these strings; PadSetting just round-trips them. Keeps the
            // Engine assembly free of dependencies on App ViewModels.
            if (!string.IsNullOrEmpty(SlotDeviceConfigsJson))
                dict["__SlotDeviceConfigs"] = SlotDeviceConfigsJson;
            if (!string.IsNullOrEmpty(SlotExtendedConfigJson))
                dict["__SlotExtendedConfig"] = SlotExtendedConfigJson;
            if (!string.IsNullOrEmpty(SlotMidiConfigJson))
                dict["__SlotMidiConfig"] = SlotMidiConfigJson;
            if (!string.IsNullOrEmpty(SlotKbmConfigJson))
                dict["__SlotKbmConfig"] = SlotKbmConfigJson;
            if (!string.IsNullOrEmpty(SlotShiftActivatorsJson))
                dict["__SlotShiftActivators"] = SlotShiftActivatorsJson;
            if (!string.IsNullOrEmpty(SlotMenusJson))
                dict["__SlotMenus"] = SlotMenusJson;
            if (!string.IsNullOrEmpty(SlotSetExtrasJson))
                dict["__SlotSetExtras"] = SlotSetExtrasJson;
            if (!string.IsNullOrEmpty(SlotMacrosJson))
                dict["__SlotMacros"] = SlotMacrosJson;
            if (!string.IsNullOrEmpty(SlotPerDeviceSettingsJson))
                dict["__SlotPerDeviceSettings"] = SlotPerDeviceSettingsJson;
            if (!string.IsNullOrEmpty(SlotProfileId))
                dict["__SlotProfile"] = SlotProfileId;

            // Issue #61. Round-trip the slot's multi-source row data
            // for this device. Each row snapshot carries Target,
            // LayerMask, CombineMode, CombineExpression, and only
            // the Sources owned by this device. On paste, the apply
            // path substitutes the target device's GUID into those
            // Sources before merging into the target slot's MappingSet.
            if (DeviceScopedMultiSourceRows != null && DeviceScopedMultiSourceRows.Count > 0)
            {
                dict["__MultiSourceRows"] = JsonSerializer.Serialize(DeviceScopedMultiSourceRows);
            }

            // Whole-slot snapshots preserve source DeviceGuids. An empty list
            // is an authored clear. Null means the payload has no whole-slot rows.
            if (SlotMultiSourceRows != null)
            {
                dict["__SlotRows"] = JsonSerializer.Serialize(SlotMultiSourceRows);
            }

            return JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>
        /// Deserializes a JSON string into a new PadSetting.
        /// Returns null if the JSON is invalid or not a PadSetting export.
        /// Also extracts embedded layout metadata (OutputType, IsExtended) if present.
        /// </summary>
        public static PadSetting FromJson(string json)
            => FromJson(json, out _, out _);

        /// <summary>
        /// Deserializes a JSON string into a new PadSetting, also returning the
        /// source layout type embedded in the JSON (if any).
        /// </summary>
        public static PadSetting FromJson(string json,
            out VirtualControllerType sourceOutputType, out bool sourceIsExtended)
        {
            sourceOutputType = VirtualControllerType.Xbox;
            sourceIsExtended = false;

            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (dict == null || dict.Count == 0)
                    return null;

                // Extract layout metadata.
                if (dict.TryGetValue("__OutputType", out var otStr) && int.TryParse(otStr, out int otVal)
                    && Enum.IsDefined(typeof(VirtualControllerType), otVal))
                    sourceOutputType = (VirtualControllerType)otVal;
                if (dict.TryGetValue("__IsExtended", out var cvStr))
                    sourceIsExtended = cvStr == "1";

                var ps = new PadSetting();
                var type = typeof(PadSetting);
                bool recognizedContent = false;
                // Only PadForge's own copy pastes (#600): it carries
                // __OutputType, a section only PadForge writes, or one of the
                // names every release's copy carries (OwnCopyNames).
                bool own = dict.ContainsKey("__OutputType");
                foreach (string name in OwnCopyNames)
                    own |= dict.ContainsKey(name);

                foreach (var kvp in dict)
                {
                    if (kvp.Key.StartsWith("__"))
                    {
                        if (kvp.Key == "__ExtendedMappings")
                        {
                            // Clipboard JSON from a pre-rename build carries
                            // legacy raw keys; normalize on entry so the
                            // translated-copy reads see current grammar.
                            var arr = DeserializeMappingArray(kvp.Value);
                            if (arr != null)
                                foreach (var e in arr)
                                    if (e != null && !string.IsNullOrEmpty(e.Key))
                                        e.Key = MappingSetMigrator.NormalizeRawToken(e.Key);
                            ps.RawMappingEntries = arr;
                        }
                        else if (kvp.Key == "__MidiMappings")
                            ps.MidiMappingEntries = DeserializeMappingArray(kvp.Value);
                        else if (kvp.Key == "__KbmMappings")
                            ps.KbmMappingEntries = DeserializeMappingArray(kvp.Value);
                        else if (kvp.Key == "__VrMappings")
                            ps.VrMappingEntries = DeserializeMappingArray(kvp.Value);
                        else if (kvp.Key == "__MappingDeadZones")
                            ps.MappingDeadZoneEntries = NormalizeRawKeys(DeserializeMappingArray(kvp.Value));
                        else if (kvp.Key == "__MultiSourceRows")
                        {
                            try
                            {
                                ps.DeviceScopedMultiSourceRows =
                                    JsonSerializer.Deserialize<System.Collections.Generic.List<MappingRow>>(kvp.Value)
                                    ?? new System.Collections.Generic.List<MappingRow>();
                            }
                            catch { /* malformed payload — paste degrades to single-source */ }
                        }
                        else if (kvp.Key == "__SlotRows")
                        {
                            try
                            {
                                ps.SlotMultiSourceRows =
                                    JsonSerializer.Deserialize<System.Collections.Generic.List<MappingRow>>(kvp.Value)
                                    ?? new System.Collections.Generic.List<MappingRow>();
                            }
                            catch { /* malformed — paste falls back to device-scoped or single-source */ }
                        }
                        else if (kvp.Key == "__MappingBidirectional")
                            ps.MappingBidirectionalEntries = NormalizeRawKeys(DeserializeMappingArray(kvp.Value));
                        else if (kvp.Key == "__TouchpadSettings")
                        {
                            try
                            {
                                ps.TouchpadSettings = JsonSerializer.Deserialize<
                                    PadForge.Engine.Touchpad.TouchpadSettingsEntry[]>(kvp.Value);
                            }
                            catch { /* malformed payload — leave TouchpadSettings null */ }
                        }
                        else if (kvp.Key == "__MouseGestureSettings")
                        {
                            try
                            {
                                ps.MouseGestureSettings = JsonSerializer.Deserialize<
                                    PadForge.Engine.Mouse.MouseGestureSettingsEntry[]>(kvp.Value);
                            }
                            catch { /* malformed payload. leave MouseGestureSettings null */ }
                        }
                        else if (kvp.Key == "__SlotDeviceConfigs"
                            // Pre-v4.x spelling: payloads copied or exported
                            // by older builds still carry the old key.
                            || kvp.Key == "__SlotPlayStationConfigs")
                            ps.SlotDeviceConfigsJson = kvp.Value;
                        else if (kvp.Key == "__SlotExtendedConfig")
                            ps.SlotExtendedConfigJson = kvp.Value;
                        else if (kvp.Key == "__SlotMidiConfig")
                            ps.SlotMidiConfigJson = kvp.Value;
                        else if (kvp.Key == "__SlotKbmConfig")
                            ps.SlotKbmConfigJson = kvp.Value;
                        else if (kvp.Key == "__SlotShiftActivators")
                            ps.SlotShiftActivatorsJson = kvp.Value;
                        else if (kvp.Key == "__SlotMenus")
                            ps.SlotMenusJson = kvp.Value;
                        else if (kvp.Key == "__SlotSetExtras")
                            ps.SlotSetExtrasJson = kvp.Value;
                        else if (kvp.Key == "__SlotMacros")
                            ps.SlotMacrosJson = kvp.Value;
                        else if (kvp.Key == "__SlotPerDeviceSettings")
                            ps.SlotPerDeviceSettingsJson = kvp.Value;
                        else if (kvp.Key == "__SlotProfile")
                            ps.SlotProfileId = kvp.Value;
                        else
                            continue;
                        recognizedContent = true;
                        own = true;
                        continue;
                    }
                    var prop = type.GetProperty(kvp.Key);
                    if (Array.IndexOf(CopyablePropertyNames, kvp.Key) >= 0
                        && prop != null && prop.PropertyType == typeof(string) && prop.CanWrite)
                    {
                        prop.SetValue(ps, kvp.Value ?? "");
                        recognizedContent = true;
                    }
                }

                // Layout metadata alone carries no settings to apply, and
                // another program's text is not PadForge's copy.
                return recognizedContent && own ? ps : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Normalizes legacy "Extended*" raw-surface keys in a
        /// clipboard-deserialized entry array to the current "Raw*"
        /// grammar. Pre-rename copies paste correctly; current-grammar
        /// keys pass through unchanged.</summary>
        private static RawMappingEntry[] NormalizeRawKeys(RawMappingEntry[] arr)
        {
            if (arr != null)
                foreach (var e in arr)
                    if (e != null && !string.IsNullOrEmpty(e.Key))
                        e.Key = MappingSetMigrator.NormalizeRawToken(e.Key);
            return arr;
        }

        private static RawMappingEntry[] DeserializeMappingArray(string json)
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(json);
                if (list == null) return null;
                var arr = new RawMappingEntry[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    arr[i] = new RawMappingEntry
                    {
                        Key = list[i].TryGetValue("Key", out var k) ? k : "",
                        Value = list[i].TryGetValue("Value", out var v) ? v : ""
                    };
                }
                return arr;
            }
            catch { return null; }
        }

        /// <summary>
        /// Names of mapping properties that identify input sources (buttons, axes, d-pad).
        /// These need positional translation when copying between different layouts.
        /// </summary>
        private static readonly HashSet<string> MappingPropertyNames = new()
        {
            nameof(ButtonA), nameof(ButtonB), nameof(ButtonX), nameof(ButtonY),
            nameof(LeftShoulder), nameof(RightShoulder),
            nameof(ButtonBack), nameof(ButtonStart), nameof(ButtonGuide),
            nameof(ButtonShare),
            nameof(ButtonMute), nameof(LeftPaddle), nameof(RightPaddle),
            nameof(LeftFunction), nameof(RightFunction),
            nameof(LeftThumbButton), nameof(RightThumbButton),
            nameof(DPad), nameof(DPadUp), nameof(DPadDown), nameof(DPadLeft), nameof(DPadRight),
            nameof(LeftTrigger), nameof(RightTrigger),
            // No other layout has pressure, so a cross-layout copy drops it
            // (MappingTranslation names no position for it) and clears it
            // on a gamepad target like every other mapping field.
            nameof(PressureButtonA), nameof(PressureButtonB), nameof(PressureButtonX), nameof(PressureButtonY),
            nameof(PressureLeftShoulder), nameof(PressureRightShoulder),
            nameof(PressureDPadUp), nameof(PressureDPadDown), nameof(PressureDPadLeft), nameof(PressureDPadRight),
            nameof(LeftThumbAxisX), nameof(LeftThumbAxisY),
            nameof(RightThumbAxisX), nameof(RightThumbAxisY),
            nameof(LeftThumbAxisXNeg), nameof(LeftThumbAxisYNeg),
            nameof(RightThumbAxisXNeg), nameof(RightThumbAxisYNeg),
        };

        /// <summary>
        /// Copies mappings from another PadSetting with cross-layout translation.
        /// When source and target use the same layout, delegates to <see cref="CopyFrom"/>.
        /// When layouts differ, translates mapping positions (e.g., ButtonA → RawBtn0)
        /// and copies non-mapping settings (deadzones, sensitivity, FFB) directly.
        /// </summary>
        public void CopyFromTranslated(PadSetting source,
            VirtualControllerType sourceType, bool sourceIsExtended,
            VirtualControllerType targetType, bool targetIsExtended)
        {
            if (source == null) return;

            // Same layout? Use direct copy.
            if (MappingTranslation.IsSameLayout(sourceType, sourceIsExtended, targetType, targetIsExtended))
            {
                CopyFrom(source);
                return;
            }

            source.FlushRawMappings();
            source.FlushMidiMappings();
            source.FlushKbmMappings();
            source.FlushVrMappings();

            // Step 1: Copy non-mapping settings directly (deadzones, sensitivity, FFB, etc.)
            // These use the same property names regardless of output layout.
            var type = GetType();
            foreach (string name in CopyablePropertyNames)
            {
                if (MappingPropertyNames.Contains(name))
                    continue; // Skip mapping properties. They need translation.
                var prop = type.GetProperty(name);
                if (prop != null && prop.CanWrite)
                    prop.SetValue(this, prop.GetValue(source) ?? "");
            }

            // Touchpad/mouse-gesture settings are layout-independent per-(device, pad)
            // tuning, but the reflection loop above cannot carry typed arrays (it would
            // coerce null to "" and throw on SetValue), so they need the same dedicated
            // deep copies CopyFrom uses. Without them a cross-layout paste silently
            // drops both families while a same-layout paste keeps them.
            TouchpadSettings = DeepCopyTouchpadSettings(source.TouchpadSettings);
            MouseGestureSettings = DeepCopyMouseGestureSettings(source.MouseGestureSettings);

            // MappingDeadZoneEntries/MappingBidirectionalEntries are deliberately NOT
            // carried: their keys are layout-specific target names that do not line up
            // across layouts, the same same-layout-only rule the multi-source mapping
            // rows follow at the ApplyPadSettingToCurrentDeviceTranslated call site.

            // Step 2: Collect all source mappings as (position → descriptor value).
            var translated = new Dictionary<MappingSlot, string>();

            // Read from gamepad properties (Xbox / PlayStation / Extended gamepad preset source)
            if (sourceType != VirtualControllerType.Midi &&
                sourceType != VirtualControllerType.KeyboardMouse &&
                sourceType != VirtualControllerType.Vr &&
                !(sourceType is VirtualControllerType.Extended or VirtualControllerType.Nintendo
                  && sourceIsExtended))
            {
                foreach (string propName in MappingPropertyNames)
                {
                    var prop = type.GetProperty(propName);
                    if (prop == null) continue;
                    string val = prop.GetValue(source) as string ?? "";
                    if (string.IsNullOrEmpty(val)) continue;

                    var slot = MappingTranslation.GetPosition(propName, sourceType, false);
                    if (slot != null)
                        translated[slot] = val;
                }
            }

            // Read from Extended dictionary (Extended custom source)
            if (sourceType is VirtualControllerType.Extended or VirtualControllerType.Nintendo
                && sourceIsExtended
                && source.RawMappingEntries != null)
            {
                foreach (var e in source.RawMappingEntries)
                {
                    if (string.IsNullOrEmpty(e.Key) || string.IsNullOrEmpty(e.Value)) continue;
                    var slot = MappingTranslation.GetPosition(e.Key, sourceType, true);
                    if (slot != null)
                        translated[slot] = e.Value;
                }
            }

            // Read from MIDI dictionary (MIDI source)
            if (sourceType == VirtualControllerType.Midi && source.MidiMappingEntries != null)
            {
                foreach (var e in source.MidiMappingEntries)
                {
                    if (string.IsNullOrEmpty(e.Key) || string.IsNullOrEmpty(e.Value)) continue;
                    var slot = MappingTranslation.GetPosition(e.Key, sourceType, false);
                    if (slot != null)
                        translated[slot] = e.Value;
                }
            }

            // Read from KBM dictionary (KeyboardMouse source)
            if (sourceType == VirtualControllerType.KeyboardMouse && source.KbmMappingEntries != null)
            {
                foreach (var e in source.KbmMappingEntries)
                {
                    if (string.IsNullOrEmpty(e.Key) || string.IsNullOrEmpty(e.Value)) continue;
                    var slot = MappingTranslation.GetPosition(e.Key, sourceType, false);
                    if (slot != null)
                        translated[slot] = e.Value;
                }
            }

            // Read from VR dictionary (Vr source)
            if (sourceType == VirtualControllerType.Vr && source.VrMappingEntries != null)
            {
                foreach (var e in source.VrMappingEntries)
                {
                    if (string.IsNullOrEmpty(e.Key) || string.IsNullOrEmpty(e.Value)) continue;
                    var slot = MappingTranslation.GetPosition(e.Key, sourceType, false);
                    if (slot != null)
                        translated[slot] = e.Value;
                }
            }

            // Step 3: Write translated positions to target layout.

            // Clear existing target mappings first.
            if (targetType is VirtualControllerType.Extended or VirtualControllerType.Nintendo
                && targetIsExtended)
            {
                lock (_rawDictLock)
                {
                    RawMappingEntries = null;
                    _rawMappingDict = null;
                }
            }
            else if (targetType == VirtualControllerType.Midi)
            {
                lock (_midiDictLock)
                {
                    MidiMappingEntries = null;
                    _midiMappingDict = null;
                }
            }
            else if (targetType == VirtualControllerType.KeyboardMouse)
            {
                lock (_kbmDictLock)
                {
                    KbmMappingEntries = null;
                    _kbmMappingDict = null;
                }
            }
            else if (targetType == VirtualControllerType.Vr)
            {
                lock (_vrDictLock)
                {
                    VrMappingEntries = null;
                    _vrMappingDict = null;
                }
            }
            else
            {
                // Gamepad target: clear standard mapping properties.
                foreach (string propName in MappingPropertyNames)
                {
                    var prop = type.GetProperty(propName);
                    if (prop != null && prop.CanWrite)
                        prop.SetValue(this, "");
                }
            }

            // Write translated values.
            foreach (var kvp in translated)
            {
                string targetKey = MappingTranslation.GetPropertyName(kvp.Key, targetType, targetIsExtended);
                if (targetKey == null) continue; // No equivalent in target layout — silently dropped.

                if (targetType is VirtualControllerType.Extended or VirtualControllerType.Nintendo
                    && targetIsExtended)
                    SetRawMapping(targetKey, kvp.Value);
                else if (targetType == VirtualControllerType.Midi)
                    SetMidiMapping(targetKey, kvp.Value);
                else if (targetType == VirtualControllerType.KeyboardMouse)
                    SetKbmMapping(targetKey, kvp.Value);
                else if (targetType == VirtualControllerType.Vr)
                    SetVrMapping(targetKey, kvp.Value);
                else
                {
                    // Gamepad target: write to standard property.
                    var prop = type.GetProperty(targetKey);
                    if (prop != null && prop.CanWrite)
                        prop.SetValue(this, kvp.Value);
                }
            }

            // Flush dictionaries to arrays for persistence.
            FlushRawMappings();
            FlushMidiMappings();
            FlushKbmMappings();
            FlushVrMappings();
            FlushMappingDeadZones();
            FlushMappingBidirectional();
        }

        /// <summary>The touchpad and motion rows. They are mappings as well,
        /// and <see cref="MappingPropertyNames"/> does not list them.</summary>
        private static readonly HashSet<string> TouchpadAndMotionRowNames = new()
        {
            nameof(TouchpadX1), nameof(TouchpadY1), nameof(TouchpadX2), nameof(TouchpadY2),
            nameof(TouchpadContact1), nameof(TouchpadContact2), nameof(TouchpadClick),
            nameof(MotionGyro), nameof(MotionAccel),
        };

        /// <summary>The stick and trigger settings that start over with a new
        /// type of the virtual controller (PadViewModel.ResetDeadZoneSettings).</summary>
        private static readonly HashSet<string> DeadZonePropertyNames = new()
        {
            nameof(LeftTriggerDeadZone), nameof(RightTriggerDeadZone),
            nameof(LeftTriggerAntiDeadZone), nameof(RightTriggerAntiDeadZone),
            nameof(LeftTriggerMaxRange), nameof(RightTriggerMaxRange),
            nameof(LeftThumbDeadZoneX), nameof(LeftThumbDeadZoneY),
            nameof(RightThumbDeadZoneX), nameof(RightThumbDeadZoneY),
            nameof(LeftThumbDeadZoneShape), nameof(RightThumbDeadZoneShape),
            nameof(LeftThumbAntiDeadZone), nameof(RightThumbAntiDeadZone),
            nameof(LeftThumbAntiDeadZoneX), nameof(LeftThumbAntiDeadZoneY),
            nameof(RightThumbAntiDeadZoneX), nameof(RightThumbAntiDeadZoneY),
            nameof(LeftThumbLinear), nameof(RightThumbLinear),
            nameof(LeftThumbSensitivity), nameof(RightThumbSensitivity),
            nameof(LeftThumbMaxRangeX), nameof(LeftThumbMaxRangeY),
            nameof(RightThumbMaxRangeX), nameof(RightThumbMaxRangeY),
            nameof(LeftThumbMaxRangeXNeg), nameof(LeftThumbMaxRangeYNeg),
            nameof(RightThumbMaxRangeXNeg), nameof(RightThumbMaxRangeYNeg),
            nameof(LeftThumbCenterOffsetX), nameof(LeftThumbCenterOffsetY),
            nameof(RightThumbCenterOffsetX), nameof(RightThumbCenterOffsetY),
            nameof(LeftThumbBoundaryMap), nameof(RightThumbBoundaryMap),
        };

        /// <summary>
        /// Takes along what was set on a device when its rows are mapped
        /// again (SettingsManager.ReAutoMapSlot). This setting is the fresh
        /// default with the new rows. The settings a copy between two types
        /// carries (<see cref="CopyFromTranslated"/>) come over from
        /// <paramref name="old"/>, and so does the tuning kept with the raw
        /// mappings. With a new type of the virtual controller the dead zones
        /// start over.
        /// </summary>
        public void KeepSettingsOf(PadSetting old, bool newType)
        {
            if (old == null) return;
            var type = GetType();
            foreach (string name in CopyablePropertyNames)
            {
                if (MappingPropertyNames.Contains(name) || TouchpadAndMotionRowNames.Contains(name)
                    || (newType && DeadZonePropertyNames.Contains(name)))
                    continue;
                var prop = type.GetProperty(name);
                if (prop != null && prop.CanWrite)
                    prop.SetValue(this, prop.GetValue(old) ?? "");
            }
            TouchpadSettings = DeepCopyTouchpadSettings(old.TouchpadSettings);
            MouseGestureSettings = DeepCopyMouseGestureSettings(old.MouseGestureSettings);

            // The raw mappings also hold the dead zones of the sticks and
            // triggers past the second and a mouse stick's momentum.
            old.FlushRawMappings();
            foreach (var e in old.RawMappingEntries ?? Array.Empty<RawMappingEntry>())
            {
                if (!IsPerDeviceTuningKey(e?.Key)
                    || (newType && (e.Key.StartsWith("RawStick", StringComparison.Ordinal)
                        || e.Key.StartsWith("RawTrigger", StringComparison.Ordinal)
                        || e.Key.StartsWith("KbmMouseMomentum", StringComparison.Ordinal))))
                    continue;
                SetRawMapping(e.Key, e.Value);
            }
            FlushRawMappings();
            UpdateChecksum();
        }

        /// <summary>
        /// Copies all copyable properties from another PadSetting into this one.
        /// </summary>
        public void CopyFrom(PadSetting source)
        {
            if (source == null) return;

            var type = GetType();
            foreach (string name in CopyablePropertyNames)
            {
                var prop = type.GetProperty(name);
                if (prop != null && prop.CanWrite)
                    prop.SetValue(this, prop.GetValue(source) ?? "");
            }

            // Flush source dicts to arrays so we copy the latest live data
            // (SetRawMapping/SetMidiMapping update the dict, not the array).
            source.FlushRawMappings();
            source.FlushMidiMappings();
            source.FlushKbmMappings();
            source.FlushVrMappings();
            source.FlushMappingDeadZones();
            source.FlushMappingBidirectional();

            // Deep-copy arrays and invalidate our cached dictionaries.
            lock (_rawDictLock)
            {
                RawMappingEntries = DeepCopyMappings(source.RawMappingEntries);
                _rawMappingDict = null;
            }
            lock (_midiDictLock)
            {
                MidiMappingEntries = DeepCopyMappings(source.MidiMappingEntries);
                _midiMappingDict = null;
            }
            lock (_kbmDictLock)
            {
                KbmMappingEntries = DeepCopyMappings(source.KbmMappingEntries);
                _kbmMappingDict = null;
            }
            lock (_vrDictLock)
            {
                VrMappingEntries = DeepCopyMappings(source.VrMappingEntries);
                _vrMappingDict = null;
            }
            lock (_mappingDeadZoneDictLock)
            {
                MappingDeadZoneEntries = DeepCopyMappings(source.MappingDeadZoneEntries);
                _mappingDeadZoneDict = null;
            }
            lock (_mappingBidirectionalDictLock)
            {
                MappingBidirectionalEntries = DeepCopyMappings(source.MappingBidirectionalEntries);
                _mappingBidirectionalDict = null;
            }

            // Touchpad gesture settings — typed per-(device, pad) entries.
            // Reflection-driven CopyablePropertyNames can't touch typed
            // arrays (it would coerce null to "" via the ?? "" guard and
            // throw on SetValue), so they need a dedicated deep-copy
            // parallel to the mapping arrays above. Without this clone,
            // SnapshotCurrentProfile drops the entries entirely and any
            // named-profile save loses every per-pad gesture setting.
            TouchpadSettings = DeepCopyTouchpadSettings(source.TouchpadSettings);

            // Mouse-gesture settings (issue #200): same typed-array deep copy
            // as the touchpad twin, for the same reason (reflection-driven
            // CopyablePropertyNames cannot carry typed arrays, and without
            // this clone named-profile saves drop the entries).
            MouseGestureSettings = DeepCopyMouseGestureSettings(source.MouseGestureSettings);
        }

        private static PadForge.Engine.Mouse.MouseGestureSettingsEntry[] DeepCopyMouseGestureSettings(
            PadForge.Engine.Mouse.MouseGestureSettingsEntry[] src)
        {
            if (src == null || src.Length == 0) return null;
            var arr = new PadForge.Engine.Mouse.MouseGestureSettingsEntry[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var s = src[i];
                if (s == null) continue;
                arr[i] = new PadForge.Engine.Mouse.MouseGestureSettingsEntry
                {
                    DeviceGuid = s.DeviceGuid,
                    Settings = s.Settings?.Clone(),
                };
            }
            return arr;
        }

        private static PadForge.Engine.Touchpad.TouchpadSettingsEntry[] DeepCopyTouchpadSettings(
            PadForge.Engine.Touchpad.TouchpadSettingsEntry[] src)
        {
            if (src == null || src.Length == 0) return null;
            var arr = new PadForge.Engine.Touchpad.TouchpadSettingsEntry[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var s = src[i];
                if (s == null) continue;
                arr[i] = new PadForge.Engine.Touchpad.TouchpadSettingsEntry
                {
                    DeviceGuid = s.DeviceGuid,
                    TouchpadIndex = s.TouchpadIndex,
                    Settings = s.Settings?.Clone(),
                };
            }
            return arr;
        }

        private static RawMappingEntry[] DeepCopyMappings(RawMappingEntry[] src)
        {
            if (src == null || src.Length == 0) return null;
            var arr = new RawMappingEntry[src.Length];
            for (int i = 0; i < src.Length; i++)
                arr[i] = new RawMappingEntry { Key = src[i].Key, Value = src[i].Value };
            return arr;
        }

        /// <summary>
        /// Creates a deep copy of this PadSetting (copies all properties + checksum).
        /// </summary>
        public PadSetting CloneDeep()
        {
            var clone = new PadSetting();
            clone.CopyFrom(this);
            clone.PadSettingChecksum = PadSettingChecksum;
            return clone;
        }
    }

    /// <summary>
    /// Key-value entry for Extended/MIDI mapping persistence in XML.
    /// </summary>
    public class RawMappingEntry
    {
        [XmlAttribute] public string Key { get; set; } = "";
        [XmlAttribute] public string Value { get; set; } = "";
    }
}
