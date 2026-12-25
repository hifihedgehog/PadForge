using System;
using System.Collections.Generic;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Resolves <see cref="DeviceSlotConfig"/> into a parsed-field
    /// dictionary for DualSense effect output. The dictionary is fed to
    /// <c>HMOutputEncoder.Encode(profile, fields)</c>, which packs the bytes
    /// per the active profile's <c>extendedOutputReport</c> spec — USB
    /// (Report 0x02, 48B) or BT (Report 0x31, 78B with CRC32). The same
    /// dictionary serves both transports; the encoder picks the fields it
    /// needs from the profile spec and ignores the rest.
    ///
    /// <para>HIDMaestro v1.3.5 introduced the data-driven encoder; the
    /// pre-v1.3.5 implementation hand-packed a 47-byte <c>Span&lt;byte&gt;</c>
    /// at compile-time-known offsets, plus a separate BT-envelope wrapper
    /// with hand-rolled CRC32. Now: one dictionary, the SDK does the rest.</para>
    ///
    /// <para>══════════════════════════════════════════════════════════════</para>
    /// <para><b>SOLE-WRITER CONTRACT — read before changing rumble bytes.</b></para>
    /// <para>══════════════════════════════════════════════════════════════</para>
    /// <para>This synthesizer's output is the ONLY effect packet that
    /// reaches a DualSense from PadForge. <c>InputManager.Step2.ApplyForceFeedback</c>
    /// returns early for Sony VID 0x054C / DS5 PIDs so SDL_RumbleJoystick
    /// is never called for these devices. That asymmetry is load-bearing:
    /// two writers (PadForge dispatcher + SDL3's PS5 driver) competing on
    /// an asynchronously-sampled audio peak (<see cref="AudioBassDetector"/>)
    /// produced the v3.1.x audio-rumble + animated-lightbar regression.
    /// One writer cannot race with itself.</para>
    /// <para>Therefore: the rumble bytes (rightMotor / leftMotor) are
    /// written in every dispatch, and the rumble mode bits follow one
    /// rule. While PadForge authors rumble, the frame asserts haptics
    /// select, the original emulation and the improved emulation
    /// together, the set DS4Windows ships (DualSenseDevice.cs: "Accurate
    /// rumble emulation mode requires 2.24 firmware or newer. On official
    /// hardware it takes priority over normal/legacy rumble"), and it
    /// keeps asserting them for
    /// one frame after the motors drop to zero so the firmware sees the
    /// stop. While a game drives rumble through the pass-through lane,
    /// the frame carries the game's last rumble bits, and its motors
    /// through the pad's own gains, as the lane does, including a frame
    /// that cleared every rumble bit, which
    /// the firmware treats as a stop (SDL3 SDL_hidapi_ps5.c
    /// HIDAPI_DriverPS5_UpdateEffects: "Leaving emulated rumble bits off
    /// will restore audio haptics", and that is how SDL3 stops rumble).
    /// PadForge adds none of its own bits there, so the pad never
    /// alternates between the game's mode and PadForge's, and a release
    /// the game signaled by clearing the bits is not undone by the next
    /// pass frame (#434). An idle frame claims no rumble at all. While
    /// PadForge authors the rumble on a pad the pass-through lane also
    /// writes, the dispatcher publishes this frame's rumble half
    /// (<see cref="ResolveRumble"/>) and the lane writes it into every game
    /// frame that leaves haptics select clear, so the game's audio haptics
    /// frames do not cancel it. The
    /// dispatcher computes audio-mix + per-device gain in
    /// <c>InputService.SlotRumbleForDeviceProvider</c> and feeds those
    /// bytes here.</para>
    /// <para>See memory: sony-rumble-sole-writer-architecture.md.</para>
    /// </summary>
    internal static class Ds5EffectSynthesizer
    {
        // EnableBits1 (low byte of the u16 LE header; HM field "validFlag0").
        // Bit 0 is the original DualShock 4 motor emulation (Linux
        // COMPATIBLE_VIBRATION, SDL3 "Enable rumble emulation"). Bit 1
        // selects emulated rumble over audio haptics (Linux HAPTICS_SELECT,
        // SDL3 "Disable audio haptics", duaLib UseRumbleNotHaptics). The
        // improved emulation firmware 2.24 added lives in validFlag2 bit 2
        // (EnableImprovedRumbleEmulation below). Linux, SDL3 and duaLib
        // select bit 1 plus one emulation by firmware version. DS4Windows
        // asserts bit 0, bit 1 and the improved bit together, and PadForge
        // has always done the same for rumble it authors. The defect
        // (#434) was asserting that set on frames that MIRROR a game's
        // rumble, which rewrote the mode of a game driving the pad with
        // bit 0 alone thirty times a second.
        private const ushort LegacyRumbleEmulation  = 0x0001;  // bit 0
        private const ushort HapticsSelect          = 0x0002;  // bit 1
        private const ushort EnableRightTrigger     = 0x0004;
        private const ushort EnableLeftTrigger      = 0x0008;
        // validFlag0 bit 4 = AllowHeadphoneVolume, "Enable setting
        // VolumeHeadphones" (duaLib dataStructures.h /*0.4*/). Gates
        // byte 4 the same way bit 6 gates the mic byte.
        private const ushort EnableHeadphoneVolume  = 0x0010;
        // validFlag0 bit 5 = AllowSpeakerVolume (duaLib /*0.5*/). Gates byte 5.
        private const ushort EnableSpeakerVolume    = 0x0020;
        // validFlag0 bit 7 = AllowAudioControl, "Enable setting
        // AudioControl section" (duaLib /*0.7*/). Gates byte 7, whose
        // bits 4-5 are OutputPathSelect.
        private const ushort EnableAudioControl     = 0x0080;
        // validFlag0 bit 6 = AllowMicVolume, "Enable setting VolumeMic"
        // (duaLib dataStructures.h /*0.6*/). Gates byte 6.
        private const ushort EnableMicVolume        = 0x0040;

        // VolumeMic (byte 6). duaLib: "not linier, seems to max at 64,
        // 0 is not fully muted". 64 is therefore the ceiling worth
        // writing, and the "not fully muted" note is why a pad left at
        // 0 by a previous owner reads as QUIET rather than silent.
        private const byte MicVolumeMax = 0x40;

        // EnableBits2 (high byte; HM field "validFlag1").
        private const ushort EnableMicLight         = 0x0100;
        // validFlag1 bit 1 = AllowAudioMute, "Enable setting MuteControl
        // section" (duaLib dataStructures.h /*1.1*/). The MuteControl byte
        // itself (duaLib output offset 9: MicMute 0x10, SpeakerMute 0x20,
        // HeadphoneMute 0x40, HapticMute 0x80, plus four power-save bits)
        // is NOT declared by any Sony profile's extendedOutputReport, so
        // HM zero-fills it — which reads as "nothing muted, no power
        // save". Asserting this enable bit is therefore a pure unmute.
        private const ushort EnableAudioMuteControl = 0x0200;
        private const ushort EnableLightbar         = 0x0400;
        /// <summary>validFlag1 bit 3: "Release the LEDs from Wireless
        /// firmware control" (duaLib dataStructures.h:259). Over Bluetooth
        /// the DualSense keeps running its own connect animation, default
        /// blue, and IGNORES every lightbar write until a host asserts
        /// this. Sent as part of the one-shot connect release only, the
        /// way duaLib sends it at enumeration (duaLib.cpp:211).</summary>
        private const ushort ResetLights            = 0x0800;
        private const ushort EnablePlayerIndicator  = 0x1000;
        // validFlag1 bit 7 = AllowAudioControl2, "Enable setting
        // AudioControl2 section" (duaLib dataStructures.h /*1.7*/), the
        // pre-gain byte PlayStationEffectWriter.ApplyAudioControl2 places.
        private const ushort EnableAudioControl2    = 0x8000;

        // validFlag2 (byte 38) defines only three bits. duaLib
        // dataStructures.h names them at /*38.0*/../*38.2*/ and declares
        // the rest "UNKBITC : 5; // unused":
        //   bit 0 AllowLightBrightnessChange   gates lightBrightness  (byte 42)
        //   bit 1 AllowColorLightFadeAnimation gates lightFadeAnimation (byte 41)
        //   bit 2 EnableImprovedRumbleEmulation
        //
        // PadForge shipped a flat 0xFF here, which asserts all three on
        // every packet. Two of them are authority claims, and reasserting
        // them 30 Hz is what made external brightness impossible to hold
        // and drove the bar to black (see the lightbarSetup comment).
        private const byte AllowLightBrightnessChange    = 0x01;
        private const byte AllowColorLightFadeAnimation  = 0x02;
        private const byte EnableImprovedRumbleEmulation = 0x04;

        // BT DS5 framing tag — byte 1 of Report 0x31. Real Sony DS5 BT
        // firmware infers header length from byte 1's low nibble:
        //   - low nibble nonzero (e.g. 0x02): 1-byte header → firmware
        //     reads validFlag0 at byte 2 of the on-wire packet.
        //   - low nibble zero (e.g. 0x10, 0x20, …, 0xF0): 2-byte header
        //     → firmware reads byte 2 as a framing flag (must be 0x10)
        //     and validFlag0 at byte 3.
        // HM v1.3.5's extendedOutputReport places validFlag0 at byte 3
        // and writes 0x10 at byte 2, so we MUST signal 2-byte header
        // mode via a rolling (seq << 4) counter at byte 1. A constant
        // like 0x02 here mixes the two conventions and the firmware
        // silently drops the effect packet (no lightbar, no AT, no
        // rumble enable). Cycles 0x10, 0x20, …, 0xF0, then wraps.
        // dualsense-tester reference: ds.util.ts sendOutputReport.
        private static int s_btSeqCounter;
        private static byte NextBtSeqTag()
        {
            int s = System.Threading.Interlocked.Increment(ref s_btSeqCounter);
            return (byte)((s & 0x0F) << 4);
        }

        // playerIndicator bit 5 (0x20) is the "no fade" flag — tells the
        // firmware to skip any in-progress lightbar fade animation
        // (notably the BT-connect blue fade) and apply the requested
        // state immediately. SDL3's PS5 driver ORs this same bit in
        // SetLightsForPlayerIndex; OpenRGB ALSO sets it in their
        // SonyDualSenseController. Without it, late-connect (and BT
        // reconnect) packets are received but visually overridden by
        // the firmware's default lightbar animation/state.
        private const byte PlayerIndicatorNoFade = 0x20;

        // Wire bits for the 5-LED player indicator strip below the
        // touchpad. Indexed by PlayerLedMode (0=Off..5=All). Per
        // dualsense-tester's PlayerLedControl enum.
        private static readonly byte[] PlayerLedBits =
            { 0x00, 0x04, 0x0A, 0x15, 0x1B, 0x1F };

        /// <summary>The charge as a bar of pips filling from the left, one
        /// pip per fifth: 1-20% lights one, 81-100% all five, 0% none. Bit
        /// 0 is the leftmost LED (DualSense-Windows DS5State.h,
        /// DS5W_OSTATE_PLAYER_LED_LEFT 0x01 through _RIGHT 0x10). An
        /// unknown charge arrives as 100, as it does for the Battery
        /// lightbar.</summary>
        internal static byte BatteryPips(byte batteryPercent)
        {
            int lit = Math.Clamp((batteryPercent + 19) / 20, 0, 5);
            return (byte)((1 << lit) - 1);
        }

        // DS5 firmware trigger mode opcodes. The simple set (0x01/0x02/0x06)
        // takes scalar parameters; the official set (0x21/0x26) takes a
        // 10-zone bitmap + packed 3-bit strengths and is what
        // multi-position and slope effects need. Both sets are recognized
        // by current PC HID firmware — see Nielk1's TriggerEffectGenerator
        // (DualSenseY-v2/thirdparty/duaLib/src/source/triggerFactory.cpp).
        private const byte HidModeOff           = 0x00;
        private const byte HidModeResistance    = 0x01;  // [start_pos, force]
        private const byte HidModeSoftTrigger   = 0x02;  // [start_pos, end_pos, force]
        private const byte HidModeAutoTrigger   = 0x06;  // [frequency, force, start_pos]
        private const byte HidModeFeedback      = 0x21;  // multi-position resistance
        private const byte HidModeVibration     = 0x26;  // multi-position vibration

        // Frequency parameter for impulse-trigger → AT Vibration auto-routing.
        // Matches Special K's value (SpecialK/src/input/hid_reports/playstation.cpp:4926
        // — the AutoTrigger effect data array's byte 1 default of 15). Produces
        // a noticeable buzz across the trigger's range without feeling too sharp.
        private const byte ImpulseAtVibrationFrequency = 15;

        /// <summary>The rumble half of one DualSense effect frame: the
        /// validFlag0 rumble bits (bit 0 and bit 1), the validFlag2 improved
        /// emulation bit, the right motor (payload byte 2) and the left motor
        /// (payload byte 3), and whether the values mirror a game's.</summary>
        internal readonly record struct RumbleState(
            byte Flag0Bits, byte Flag2Bits, byte Right, byte Left, bool External);

        /// <summary>The rumble half of the frame <see cref="BuildFields"/>
        /// builds from the same arguments, so the dispatcher can tell the
        /// pass-through lane what its frame asserts without decoding the
        /// field dictionary. While a game's rumble is mirrored it carries the
        /// game's bits and motors. While PadForge authors rumble it carries
        /// haptics select, the original emulation and the improved emulation
        /// with PadForge's motors, and with no assert it carries no bits.
        /// Pure.</summary>
        internal static RumbleState ResolveRumble(byte rumbleRight, byte rumbleLeft,
            bool assertRumbleEnable, in UserEffectsDispatcher.ExternalSubsystemOverrides overrides)
        {
            if (overrides.RumbleRight.HasValue && overrides.RumbleLeft.HasValue)
                return new RumbleState(
                    (byte)(overrides.RumbleFlag0Bits & 0x03),
                    (byte)(overrides.RumbleFlag2Bits & EnableImprovedRumbleEmulation),
                    overrides.RumbleRight.Value, overrides.RumbleLeft.Value, External: true);
            return assertRumbleEnable
                ? new RumbleState((byte)(HapticsSelect | LegacyRumbleEmulation),
                    EnableImprovedRumbleEmulation, rumbleRight, rumbleLeft, External: false)
                : new RumbleState(0, 0, rumbleRight, rumbleLeft, External: false);
        }

        /// <summary>Builds the parsed-field dictionary for one DualSense
        /// effect packet. Pass to <c>HMOutputEncoder.Encode</c> with either
        /// the USB (Report 0x02) or BT (Report 0x31) DualSense profile —
        /// the dict carries both transports' fields and the encoder picks
        /// what it needs.</summary>
        /// <param name="audioPeak">System audio peak in 0..1. Used by
        /// the AudioPulse* and AudioThresholds/Gradient/CrossFade modes
        /// only; ignored by static / time-based / input-reactive modes.</param>
        /// <param name="nowMs">Wall-clock timestamp in milliseconds for
        /// time-based animations (Breathing / Rainbow / ColorCycle /
        /// AudioPulseRainbow). 0 is fine for non-animated dispatches.</param>
        /// <param name="randomColor">Packed RGB (0xRRGGBB) the dispatcher
        /// rolled at the most recent audio onset. Read by
        /// <see cref="LightbarMode.AudioPulseRandom"/>.</param>
        /// <param name="pulseColor">Packed RGB (0xRRGGBB) of the current
        /// input-reactive pulse. Read by
        /// <see cref="LightbarMode.InputReactive"/>.</param>
        /// <param name="pulseIntensity">Decay envelope of the current
        /// input-reactive pulse, 0..1. Read by
        /// <see cref="LightbarMode.InputReactive"/>.</param>
        public static Dictionary<string, object> BuildFields(
            DeviceSlotConfig cfg,
            float audioPeak = 0f,
            long nowMs = 0,
            uint randomColor = 0,
            uint pulseColor = 0,
            float pulseIntensity = 0f,
            byte rumbleRight = 0,
            byte rumbleLeft = 0,
            bool assertRumbleEnable = true,
            bool assertRightTriggerEnable = true,
            bool assertLeftTriggerEnable = true,
            UserEffectsDispatcher.ExternalSubsystemOverrides overrides = default,
            byte batteryPercent = 100,
            int playerNumber = 0,
            bool assertMicLightEnable = true,
            bool assertAudioHardwareClaim = true,
            bool assertPlayerIndicatorEnable = true,
            int headphoneVolumePercent = 100,
            bool assertHeadphoneVolume = false,
            int audioOutputPath = 0,
            bool assertAudioControl = false,
            // assertLightbarEnable: false while the DS5 pass-through owns
            // this pad's lightbar. The game's own bytes are already being
            // forwarded verbatim, so mirroring them again here puts TWO
            // writers on one subsystem: the pass-through at up to 500 Hz
            // carrying the live value, and this pass at 30 Hz carrying a
            // one-frame-stale copy. The pad then alternates between them,
            // which the reporter described exactly (#300): "an overlap
            // between two, one lagging and the other not lagging, and the
            // controller is flashing between them." Suppressing the enable
            // bit leaves the field untouched so only the pass-through
            // writes it. Same reasoning already applied to rumble in
            // UserEffectsDispatcher, which zeroes its motor bytes for a
            // pass-through target.
            bool assertLightbarEnable = true,
            // btConnectRelease: the Bluetooth connect one-shot. A DS5 on BT
            // holds its firmware default blue and ignores lightbar writes
            // until the host releases the LEDs: ResetLights (validFlag1 bit
            // 3) plus a flag2-gated FadeOut of the default animation. Both
            // references send exactly this once per BT connect and never in
            // the steady loop: duaLib at enumeration (duaLib.cpp:198-218,
            // DUALSENSE && HID_API_BUS_BLUETOOTH), OpenRGB in its BT branch
            // ("bypass default blue color when connected to bluetooth",
            // SonyDualSenseController.cpp:68). PadForge used to get this
            // accidentally from the standing FadeOut d4c011f5 removed, which
            // is when reconnected pads started sitting on firmware blue
            // until an app restart happened to re-open the device (#334).
            bool btConnectRelease = false)
        {
            ushort enableBits = 0;

            // Per-subsystem external mirroring: when a host has recently
            // written a particular subsystem to the virtual, our dispatch
            // mirrors that subsystem's bytes instead of writing
            // our own animated / configured value. PadForge keeps owning
            // every subsystem the external writer didn't touch, so the
            // animation lightbar (or any other unaffected subsystem)
            // continues running while rumble / triggers / mic stay under
            // the external writer's control. Each PadForge packet always
            // carries a complete validFlag bitset and field dict. This
            // is just about which value goes in for each owned subsystem.

            // Rumble: when external owns it, mirror their bytes AND their
            // mode bits, and add none of PadForge's own. The pass-through
            // lane is already forwarding the game's frames, so the pad
            // sees one state from both writers, and a game's release by
            // clearing the bits arrives here as zero bits with zero motors.
            // When PadForge owns it, assert its established set (haptics
            // select, the original emulation and the improved emulation)
            // while rumble is on plus one drop frame (the caller's
            // assertRumbleEnable). Idle frames claim nothing.
            var rumble = ResolveRumble(rumbleRight, rumbleLeft, assertRumbleEnable, overrides);
            byte effectiveRumbleR = rumble.Right;
            byte effectiveRumbleL = rumble.Left;
            byte rumbleFlag2Bits = rumble.Flag2Bits;
            enableBits |= rumble.Flag0Bits;

            // Snapshot the override window once so the rest of the function
            // sees a single time-of-check. Intensity is 1.0 for Sticky,
            // ramps 1.0 → 0.0 over the decay window for Reactive, 0 when
            // no override is active.
            float macroOverrideIntensity = cfg?.ComputeMacroOverrideIntensity() ?? 0f;
            bool macroOverrideActive = macroOverrideIntensity > 0f;
            bool inputReactiveActive = cfg != null && cfg.InputReactiveMode != InputReactiveMode.Off;

            // The floor is armed until a game writes the lightbar, and
            // again once the device's hold on the game's color is over
            // (see the stand-down comment below).
            bool floorArmed = playerNumber > 0 && !overrides.LightbarEverExternal;

            // A deliberate LIGHTBAR choice that PadForge must author: a
            // non-default base mode (the hard Off included, which authors
            // black), a macro override, or a reactive overlay. Pips
            // (PlayerLedMode) are a SEPARATE subsystem, handled in full
            // below with their own enable bit, and must not appear here.
            // Coupling them would assert the lightbar enable bit for a
            // pips-only change and, once the floor has stood down after a
            // game write, ship black over the game's persisted color. The
            // pure-floor / stand-down branch below owns the bar whenever
            // no lightbar feature is configured, whatever the pips do.
            bool lightbarConfigured = cfg != null && (
                cfg.LightbarMode != LightbarMode.PlayerNumber
                || macroOverrideActive
                || inputReactiveActive);

            // The player-indicator update bit (validFlag1 bit 4) gates the
            // playerIndicator byte: without it the firmware ignores the
            // byte entirely, so a transition from a pattern (say, Player1)
            // back to Off needs the bit set to land. PlayerLedBits[Off] is
            // 0, so the byte degenerates to PlayerIndicatorNoFade alone
            // (0x20), no LED bits set, no-fade asserted, which cleanly
            // extinguishes the row.
            //
            // That does NOT license holding the bit every tick. Held, it
            // republishes our pips over an external writer's 1.5 s after
            // their grace window closes. SDL3's PS5 driver writes this row
            // event-driven only, from SDL_SetJoystickPlayerIndex and its
            // player-LED hint (SDL_hidapi_ps5.c SetLightsForPlayerIndex,
            // reached via HIDAPI_DriverPS5_SetDevicePlayerIndex), so it
            // sets the pips once and expects the firmware to keep them.
            // The caller gates this the same way the lightbar's identity
            // floor (#191) already stands down: assert while PadForge is
            // authoring, while mirroring, or for one transition frame.
            if (assertPlayerIndicatorEnable) enableBits |= EnablePlayerIndicator;
            byte playerIndicator;
            if (overrides.PlayerIndicator.HasValue)
            {
                playerIndicator = overrides.PlayerIndicator.Value;
            }
            else if (cfg == null || cfg.PlayerLedMode == PlayerLedMode.PlayerNumber)
            {
                // Player-identity idle floor (#191): at the PlayerNumber
                // default (or with no config yet) the row shows the
                // virtual controller number. Game writes keep winning
                // via the override branch above.
                playerIndicator = (byte)(PlayerIndicatorNoFade
                    | (playerNumber > 0 ? PlayerIdentityDefaults.PipsFor(playerNumber) : (byte)0));
            }
            else if (cfg.PlayerLedMode == PlayerLedMode.Battery)
            {
                playerIndicator = (byte)(PlayerIndicatorNoFade | BatteryPips(batteryPercent));
            }
            else
            {
                // Deliberate mode: Off extinguishes the row
                // (PlayerLedBits[0] == 0, so the byte degenerates to the
                // no-fade bit alone), PlayerN / All show their fixed
                // pattern. PlayerNumber (6) never reaches this branch,
                // so the index stays inside PlayerLedBits.
                int ledIdx = (int)cfg.PlayerLedMode;
                if (ledIdx < 0 || ledIdx >= PlayerLedBits.Length) ledIdx = 0;
                playerIndicator = (byte)(PlayerIndicatorNoFade | PlayerLedBits[ledIdx]);
            }
            byte ledBrightness = overrides.LedBrightness
                ?? (cfg != null ? (byte)cfg.PlayerLedBrightness : (byte)0);

            // Lightbar / RGB block. Reference: OpenRGB's
            // SonyDualSenseController.cpp + dualsense-tester's
            // OutputPanel.vue. The firmware needs ALL of:
            //   - validFlag1 bit 2 (lightbar enable) — gate for the RGB bytes
            //   - validFlag1 bit 4 (player indicator) — already set above
            //   - validFlag2 bit 0 (AllowLightBrightnessChange). Without
            //     it, hot-plug locks the lightbar even though
            //     SDL_SendGamepadEffect succeeds. Assert it only while
            //     PadForge is authoring, the way duaLib does (it sets the
            //     bit on a brightness change or a reconnect and clears it
            //     on every other tick, duaLib.cpp:576).
            //   - lightbarSetup (byte 41) is LightFadeAnimation, NOT a
            //     generic "setup" byte: 0 Nothing, 1 FadeIn (black to
            //     blue), 2 FadeOut (blue to BLACK). It defaulted to 2 here
            //     under the label "bypass BT default blue", which is what
            //     a ONE-SHOT 2 does. Sent every tick with bit 1 asserted
            //     it is a standing fade-to-black order, and the bar
            //     devolved to black exactly as commanded. Both references
            //     send FadeOut once at connect and only over Bluetooth:
            //     duaLib at enumeration (duaLib.cpp:915) and never in its
            //     steady loop, OpenRGB in its BT branch alone
            //     (SonyDualSenseController.cpp:69, absent from the USB
            //     branch). Default to Nothing; carry an external writer's
            //     value when they ask for a fade themselves.
            //   - playerIndicator bit 0x20 (PlayerIndicatorNoFade).
            //     Releases the in-progress connection animation. SDL3's
            //     PS5 driver also ORs this bit in SetLightsForPlayerIndex.
            byte ledR = 0, ledG = 0, ledB = 0;
            bool lightbarExternal = overrides.LightbarRgb != null && overrides.LightbarRgb.Length >= 3;
            if (lightbarExternal)
            {
                // External writer owns the lightbar this frame: mirror their
                // RGB verbatim and assert the lightbar enable bit so the
                // firmware applies it. PadForge's animation pauses on this
                // subsystem only — every other subsystem still updates.
                if (assertLightbarEnable) enableBits |= EnableLightbar;
                ledR = overrides.LightbarRgb[0];
                ledG = overrides.LightbarRgb[1];
                ledB = overrides.LightbarRgb[2];
            }
            else if (lightbarConfigured)
            {
                if (assertLightbarEnable) enableBits |= EnableLightbar;

                // Priority: macro override > input-reactive overlay > base
                // mode. Macro override blends the configured macro RGB
                // ×macroIntensity directly (legacy behavior, full
                // override during the hold window). The input-reactive
                // overlay layers OVER the base mode by lerping between
                // the base color and the reactive flash by pulseIntensity
                // — at intensity 1.0 you see the flash, as it decays
                // toward 0 the base mode shows through. Off + overlay
                // collapses to a black base, matching legacy
                // InputReactive*-as-base-mode behavior.
                if (macroOverrideActive)
                {
                    ledR = (byte)Math.Round(cfg.MacroOverrideR * macroOverrideIntensity);
                    ledG = (byte)Math.Round(cfg.MacroOverrideG * macroOverrideIntensity);
                    ledB = (byte)Math.Round(cfg.MacroOverrideB * macroOverrideIntensity);
                }
                else
                {
                    // Base under the overlay: PlayerNumber = the armed
                    // floor color (black once a game has claimed the bar
                    // or with no player yet), Off = black (the hard-off
                    // the stealth request asked for), anything else =
                    // the configured animation.
                    byte baseR = 0, baseG = 0, baseB = 0;
                    if (cfg.LightbarMode == LightbarMode.PlayerNumber)
                    {
                        if (floorArmed)
                            (baseR, baseG, baseB) = PlayerIdentityDefaults.ColorFor(playerNumber);
                    }
                    else if (cfg.LightbarMode != LightbarMode.Off)
                    {
                        (baseR, baseG, baseB) = ComputeLightbarColor(
                            cfg, audioPeak, nowMs, randomColor, pulseColor, pulseIntensity, batteryPercent);
                    }

                    if (inputReactiveActive && pulseIntensity > 0f)
                    {
                        var (rR, rG, rB) = ResolveReactiveOverlayColor(
                            cfg, randomColor, pulseColor);
                        LerpColor(pulseIntensity,
                            baseR, baseG, baseB,
                            rR, rG, rB,
                            out ledR, out ledG, out ledB);
                    }
                    else
                    {
                        ledR = baseR; ledG = baseG; ledB = baseB;
                    }
                }
            }
            else if (floorArmed)
            {
                // Player-identity idle floor (#191): nothing claims the
                // lightbar (no game grace, no macro, no configured mode,
                // no reactive overlay) and no game's color is held, so it
                // shows the Sony player color for this pad's virtual
                // controller number, the way a console idles. Once any
                // game touches the lightbar the floor stands down for as
                // long as the device keeps the game's color (#629), and
                // the game's last write persists in firmware meanwhile
                // (the enable bit stays clear).
                if (assertLightbarEnable) enableBits |= EnableLightbar;
                (ledR, ledG, ledB) = PlayerIdentityDefaults.ColorFor(playerNumber);
            }
            else if (overrides.LastLightbarRgb != null && overrides.LastLightbarRgb.Length >= 3)
            {
                // Standing down: an external writer owns the bar and its
                // grace window has expired, so the enable bit deliberately
                // stays CLEAR and PadForge claims nothing. Carry their last
                // color in the RGB bytes anyway instead of zeros, so a
                // firmware that acts on the RGB regardless of the enable
                // bit re-applies the same color rather than blanking it.
                ledR = overrides.LastLightbarRgb[0];
                ledG = overrides.LastLightbarRgb[1];
                ledB = overrides.LastLightbarRgb[2];
            }

            // Mic LED mode: 0 = off, 1 = solid, 2 = pulse. Values 0-2
            // map directly from MicLedMode enum. FollowDeviceMute (3) is
            // resolved at write-time via AudioMuteService — muted
            // endpoint -> Solid (1), unmuted -> Off (0). External
            // writer's value (overrides.MuteLed) wins when they own the
            // mic-LED subsystem during the grace window.
            byte muteLed;
            if (overrides.MuteLed.HasValue)
            {
                muteLed = overrides.MuteLed.Value;
            }
            else if (cfg != null && cfg.MicLedMode == MicLedMode.FollowDeviceMute)
            {
                bool? muted = AudioMuteService.GetMuteState(cfg.MicLedFollowDeviceId);
                muteLed = (muted == true) ? (byte)1 : (byte)0;
            }
            else
            {
                muteLed = cfg != null ? (byte)cfg.MicLedMode : (byte)0;
            }
            // Same retain-on-idle rule the triggers use below. Asserting
            // the mic-light enable every tick republishes our MicLedMode
            // over whatever an external writer set, 1.5 s after their
            // grace window closes. The caller gates this on PadForge
            // having a deliberate mic-LED intent, external currently
            // mirroring, or a one-shot frame to carry an Off transition.
            if (assertMicLightEnable) enableBits |= EnableMicLight;

            // Keep the pad's microphone unmuted (owner ruling 2026-07-31).
            // On PC the HOST owns DualSense mute state: the mute button is
            // momentary and the firmware does not self-toggle, so a pad
            // muted by any earlier owner (Steam, a prior session, a
            // console) stays muted forever unless something writes the
            // unmute. PadForge wrote only the mute LED, so a hardware-muted
            // mic went unnoticed AND uncorrected. Confirmed live, input
            // status byte 0x14 with MicMuted set, every captured Opus frame
            // decoding to pure silence while the LED sat dark because we
            // force it from MicLedMode.
            //
            // Asserting AllowAudioMute over the zero-filled MuteControl
            // byte unmutes the mic, speaker, headphones and haptics, and
            // clears every power-save bit. That is a correction to make
            // ONCE when we claim a pad, not a standing order: held every
            // tick it also un-mutes anything an external program
            // deliberately muted, within one dispatch frame. duaLib
            // asserts AllowAudioMute in letGo alone (duaLib.cpp:180) and
            // never in its steady loop. The caller runs it as a bounded
            // burst per device claim.
            //
            // Mic VOLUME is the same story one byte over, and was the
            // missing half. PadForge declared micVolume in every Sony
            // profile but never wrote it and never asserted bit 6, so the
            // pad kept whatever gain its last owner left and nothing here
            // could raise it. A controller power cycle was the only cure,
            // which is exactly how the owner found it. duaLib asserts
            // AllowMicVolume on a change or a reconnect and clears it
            // otherwise (duaLib.cpp:613); our claim burst is that event.
            //
            // Owner ruling 2026-08-01: the HARDWARE mic volume stays at
            // maximum. Attenuation belongs to Windows and to our own gain
            // stage, not to a firmware register no PC UI exposes.
            if (assertAudioHardwareClaim)
                enableBits |= EnableAudioMuteControl | EnableMicVolume;

            // Headphone jack hardware volume (byte 4). Percent maps onto
            // Sony's own scePad window: duaLib writes headsetVolume + 64,
            // so the PS5-used range is 0x40..0x7F and the struct's
            // "max 0x7f" agrees. DS4Windows-hbashton's 0x4F cap sits
            // inside that window and was rejected as needlessly low.
            // 0% writes 0x00. The VALUE ships on every packet, like
            // micVolume, so a stray enable bit can never apply HM's
            // zero-fill; the ENABLE bit rides the claim burst or a
            // config change, per the retain-on-idle rule.
            // User-selected output path (byte 7 bits 4-5). Enum values
            // 1-4 map to firmware paths 0-3 (duaLib SCE_PAD_AUDIO_PATH_*:
            // stereo headset, mono headset, mono headset + speaker,
            // speaker only). Automatic (0) authors nothing: the byte
            // ships as 0 with the enable bit clear, and the dispatcher's
            // #83 macro-speaker block stays the byte's owner. The enable
            // bit is change/claim-gated by the caller, duaLib's own
            // discipline (duaLib.cpp:597).
            byte audioControlFlags = 0;
            if (audioOutputPath > 0)
            {
                audioControlFlags = (byte)(Math.Clamp(audioOutputPath - 1, 0, 3) << 4);
                if (assertAudioControl) enableBits |= EnableAudioControl;
            }

            byte headphoneByte = headphoneVolumePercent <= 0
                ? (byte)0
                : (byte)(0x40 + Math.Clamp(headphoneVolumePercent, 0, 100) * (0x7F - 0x40) / 100);
            if (assertHeadphoneVolume) enableBits |= EnableHeadphoneVolume;

            // Triggers — 11 bytes per trigger (mode + 10 param bytes). The
            // simple modes (Feedback / Weapon / Vibration) use scalar
            // opcodes 0x01/0x02/0x06; multi-position modes (MultiplePosition*,
            // Slope) use the official 0x21/0x26 zone-bitmap encoding.
            // Always assert the trigger-write enable bits when User Effects
            // are on. Without these, switching the mode to Off doesn't
            // release the trigger because the firmware ignores the trigger
            // bytes entirely (mode byte 0x00 + zeros never reaches the
            // haptic motor). Setting the enable bit unconditionally tells
            // the firmware "process the trigger bytes," which carries the
            // 0x00 mode through and releases.
            byte[] rightTrig;
            byte[] leftTrig;
            if (overrides.RightTriggerEffect != null && overrides.RightTriggerEffect.Length >= 11)
            {
                rightTrig = overrides.RightTriggerEffect;
            }
            else
            {
                rightTrig = new byte[11];
                if (cfg != null)
                {
                    EncodeTrigger(cfg.RightTriggerMode,
                        cfg.RightStartPosition, cfg.RightEndPosition,
                        cfg.RightStrength, cfg.RightFrequency,
                        rightTrig);
                }
            }
            if (overrides.LeftTriggerEffect != null && overrides.LeftTriggerEffect.Length >= 11)
            {
                leftTrig = overrides.LeftTriggerEffect;
            }
            else
            {
                leftTrig = new byte[11];
                if (cfg != null)
                {
                    EncodeTrigger(cfg.LeftTriggerMode,
                        cfg.LeftStartPosition, cfg.LeftEndPosition,
                        cfg.LeftStrength, cfg.LeftFrequency,
                        leftTrig);
                }
            }
            // AT trigger enable bits are gated by the dispatcher's
            // per-device tracking. Asserted when PadForge wants AT (cfg
            // mode != Off), when external is currently mirroring, or for
            // a one-shot drop frame on cfg's Off-transition. Otherwise
            // cleared so the firmware retains the last applied state —
            // critical for letting an external program's AT engagement
            // persist past our 1500ms mirror grace window when the user
            // has no PadForge-side AT configured.
            if (assertRightTriggerEnable) enableBits |= EnableRightTrigger;
            if (assertLeftTriggerEnable)  enableBits |= EnableLeftTrigger;
            // The connect one-shot releases the TRIGGERS alongside the
            // lights. Idle retention deliberately leaves the trigger
            // enables clear so an external writer's effect survives, and
            // that same retention preserved a STALE effect across a pad
            // reconnect and across PadForge restarts: whatever program set
            // it last session stayed stiff until a profile switch happened
            // to send a release (discussion #350's exact report). The
            // trigger bytes in this frame are the cfg encode, so Off ships
            // zeros (release) and a configured effect ships itself, the
            // same one-packet handoff the lightbar release uses.
            if (btConnectRelease)
                enableBits |= ResetLights | EnableRightTrigger | EnableLeftTrigger;

            // validFlag2, composed per-bit rather than blanket 0xFF.
            //
            // Brightness control is an authority claim over byte 42, so it
            // rides with the lightbar: assert while PadForge is authoring
            // the bar (which also covers the hot-plug case the flat 0xFF
            // was added for, since a fresh claim authors), or while we are
            // mirroring an external writer's own brightness. Idle, it stays
            // clear and the firmware retains what they set.
            //
            // The fade-animation bit gates byte 41. PadForge never runs a
            // fade of its own, so assert it only when an external writer
            // explicitly asked for one.
            //
            // The improved-rumble bit rides with the rumble ownership
            // decided above: the game's own bit while mirrored, set while
            // PadForge authors rumble, clear when idle. It used to be
            // unconditional (#434).
            bool lightbarAuthored = (enableBits & EnableLightbar) != 0;
            byte validFlag2 = rumbleFlag2Bits;
            if (lightbarAuthored || overrides.LedBrightness.HasValue)
                validFlag2 |= AllowLightBrightnessChange;
            if (overrides.LightbarSetup.HasValue || btConnectRelease)
                validFlag2 |= AllowColorLightFadeAnimation;

            // BT DS5 spec adds "btTag" at byte 1 (USB spec ignores it).
            // The encoder writes only the fields its profile declares. Sized
            // for its sixteen fields, so filling it never grows it, and each
            // byte goes in as its one shared box (BoxedBytes): a dictionary
            // grown twice and a box per field were most of this frame's
            // garbage at 30 frames a second (measured 2026-11-16).
            return new Dictionary<string, object>(16)
            {
                { "btTag",            BoxedBytes.Of(NextBtSeqTag()) },
                { "validFlag0",       BoxedBytes.Of((byte)(enableBits & 0xFF)) },
                { "validFlag1",       BoxedBytes.Of((byte)((enableBits >> 8) & 0xFF)) },
                { "rightMotor",       BoxedBytes.Of(effectiveRumbleR) },
                { "leftMotor",        BoxedBytes.Of(effectiveRumbleL) },
                { "muteLed",          BoxedBytes.Of(muteLed) },
                { "rightTriggerEffect", rightTrig },
                { "leftTriggerEffect",  leftTrig  },
                { "micVolume",        BoxedBytes.Of(MicVolumeMax) },
                { "headphoneVolume",  BoxedBytes.Of(headphoneByte) },
                { "audioControlFlags", BoxedBytes.Of(audioControlFlags) },
                { "validFlag2",       BoxedBytes.Of(validFlag2) },
                // The connect one-shot fades the firmware's default blue
                // out (FadeOut = 2); an external writer's own fade request
                // still wins the byte when both land on the same tick.
                { "lightbarSetup",    BoxedBytes.Of(overrides.LightbarSetup ?? (btConnectRelease ? (byte)0x02 : (byte)0x00)) },
                { "ledBrightness",    BoxedBytes.Of(ledBrightness) },
                { "playerIndicator",  BoxedBytes.Of(playerIndicator) },
                { "lightbar",         new byte[] { ledR, ledG, ledB } },
            };
        }

        /// <summary>A report that changes the audio path alone: the headphone
        /// path and the pre-gain the dispatcher's speaker-path one-shot
        /// restores, with every other valid flag clear, the way duaLib's letGo
        /// sets only the flags it means to change (duaLibUtils.cpp). PadForge
        /// sends it to a pad it left off the headset when it lets go
        /// (UserEffectsDispatcher.ReleaseAudioRoutes, #546). Every field the
        /// dictionary leaves out encodes as zero (HIDMaestro
        /// VendorBlobCodec.EncodeOutput).</summary>
        internal static Dictionary<string, object> HeadsetPathFields() => new()
        {
            { "btTag",             NextBtSeqTag() },
            { "validFlag0",        (byte)(EnableAudioControl & 0xFF) },
            { "validFlag1",        (byte)(EnableAudioControl2 >> 8) },
            { "audioControlFlags", (byte)0 },
            { "audioControl2",     (byte)0 },
        };

        /// <summary>A report that sets only the audio fields named here, with every
        /// other valid flag clear: what a pad goes back to when a peer leaves
        /// (UserEffectsDispatcher.SettlePeerWords).</summary>
        internal static Dictionary<string, object> PeerAudioFields(byte? audioControlFlags, byte? audioControl2,
            byte? headphoneVolume, byte? speakerVolume)
        {
            var fields = new Dictionary<string, object> { { "btTag", NextBtSeqTag() } };
            int flags = 0;
            if (audioControlFlags is byte path)
            {
                flags |= EnableAudioControl;
                fields["audioControlFlags"] = path;
            }
            if (headphoneVolume is byte level)
            {
                flags |= EnableHeadphoneVolume;
                fields["headphoneVolume"] = level;
            }
            if (speakerVolume is byte speaker)
            {
                flags |= EnableSpeakerVolume;
                fields["speakerVolume"] = speaker;
            }
            fields["validFlag0"] = (byte)(flags & 0xFF);
            if (audioControl2 is byte control2)
            {
                fields["validFlag1"] = (byte)(EnableAudioControl2 >> 8);
                fields["audioControl2"] = control2;
            }
            return fields;
        }

        /// <summary>The Headphone Volume register at full, what the slider's
        /// default of 100 writes (duaLib's struct comment: "max 0x7f").</summary>
        internal const byte HeadphoneVolumeFull = 0x7F;

        /// <summary>A report that sets the Headphone Volume register to full
        /// alone, with every other valid flag clear. PadForge sends it to a
        /// pad it left lower when it lets go
        /// (UserEffectsDispatcher.ReleaseAudioRoutes).</summary>
        internal static Dictionary<string, object> FullHeadphoneVolumeFields() => new()
        {
            { "btTag",           NextBtSeqTag() },
            { "validFlag0",      (byte)(EnableHeadphoneVolume & 0xFF) },
            { "headphoneVolume", HeadphoneVolumeFull },
        };

        /// <summary>A report that ends what a pad still plays when no slot drives
        /// it any more, with every other valid flag clear
        /// (UserEffectsDispatcher.StopOrphanedMotors).</summary>
        /// <param name="motors">Stops the motors: the bits of rumble PadForge
        /// authors (<see cref="ResolveRumble"/>) over two motors at zero, as in
        /// the frame that ends a rumble. Without them a pad that does not shake
        /// keeps its audio haptics.</param>
        /// <param name="triggers">The trigger effects to turn off, by their bits
        /// in validFlag0. Their blocks are zero here.</param>
        internal static Dictionary<string, object> MotorStopFields(bool motors, byte triggers) => new()
        {
            { "btTag",      NextBtSeqTag() },
            { "validFlag0", (byte)((motors ? HapticsSelect | LegacyRumbleEmulation : 0) | triggers) },
            { "rightMotor", (byte)0 },
            { "leftMotor",  (byte)0 },
            { "validFlag2", motors ? EnableImprovedRumbleEmulation : (byte)0 },
        };

        /// <summary>Both trigger effects, by their bits in validFlag0.</summary>
        internal const byte BothTriggers = EnableRightTrigger | EnableLeftTrigger;

        /// <summary>The trigger effects that are on after a report, by their bits
        /// in validFlag0. The firmware keeps an effect until a report ends it, so
        /// a trigger whose bit is clear stays as it was. A block whose first byte
        /// is 0x00 or 0x05 is no effect.</summary>
        /// <param name="before">The ones that were on before it.</param>
        /// <param name="right">The first byte of the right trigger's block.</param>
        /// <param name="left">The first byte of the left trigger's block.</param>
        internal static byte TriggersOnAfter(byte before, byte validFlag0, byte right, byte left)
        {
            int on = before & ~validFlag0;
            if ((validFlag0 & EnableRightTrigger) != 0 && right is not (0x00 or 0x05)) on |= EnableRightTrigger;
            if ((validFlag0 & EnableLeftTrigger) != 0 && left is not (0x00 or 0x05)) on |= EnableLeftTrigger;
            return (byte)on;
        }

        // Linear interpolation between two RGB colors. t is clamped
        // 0..1; t=0 returns color A, t=1 returns color B.
        private static void LerpColor(
            float t,
            byte aR, byte aG, byte aB,
            byte bR, byte bG, byte bB,
            out byte r, out byte g, out byte b)
        {
            t = Math.Clamp(t, 0f, 1f);
            r = (byte)Math.Round(aR + (bR - aR) * t);
            g = (byte)Math.Round(aG + (bG - aG) * t);
            b = (byte)Math.Round(aB + (bB - aB) * t);
        }

        // ────────────────────────────────────────────────
        //  Lightbar mode dispatch (LightbarMode -> RGB triple)
        // ────────────────────────────────────────────────

        /// <summary>Public adapter for <see cref="ComputeLightbarColor"/>
        /// so the <see cref="Ds4EffectSynthesizer"/> can reuse the same
        /// per-mode logic without duplicating it. The DS4 path skips DS5-
        /// only fields (player LEDs, mic LED, AT) but the lightbar-mode
        /// resolution itself is device-agnostic.</summary>
        public static (byte r, byte g, byte b) ComputeLightbarColorPublic(
            DeviceSlotConfig cfg,
            float audioPeak,
            long nowMs,
            uint randomColor,
            uint pulseColor,
            float pulseIntensity,
            byte batteryPercent = 100)
            => ComputeLightbarColor(cfg, audioPeak, nowMs, randomColor, pulseColor, pulseIntensity, batteryPercent);

        /// <summary>Public adapter for <see cref="ResolveReactiveOverlayColor"/>
        /// so the DS4 synthesizer can compose the same overlay logic
        /// without duplicating it. Reactive variants (Random, Cycle,
        /// Fixed) all read dispatcher-rolled state for randomColor /
        /// pulseColor + the slot's static base RGB for Fixed.</summary>
        public static (byte r, byte g, byte b) ResolveReactiveOverlayColorPublic(
            DeviceSlotConfig cfg,
            uint randomColor,
            uint pulseColor)
            => ResolveReactiveOverlayColor(cfg, randomColor, pulseColor);

        /// <summary>Picks the overlay color based on
        /// <see cref="DeviceSlotConfig.InputReactiveMode"/>:
        /// Random uses the dispatcher's per-press random hue,
        /// Cycle uses the per-press palette pick, and Fixed
        /// uses the slot's configured base RGB. Caller is
        /// responsible for blending this with the base mode color
        /// via <see cref="LerpColor"/> at the current pulse intensity.</summary>
        private static (byte r, byte g, byte b) ResolveReactiveOverlayColor(
            DeviceSlotConfig cfg,
            uint randomColor,
            uint pulseColor)
        {
            switch (cfg.InputReactiveMode)
            {
                case InputReactiveMode.Random:
                case InputReactiveMode.Cycle:
                    return (
                        (byte)((pulseColor >> 16) & 0xFF),
                        (byte)((pulseColor >> 8) & 0xFF),
                        (byte)(pulseColor & 0xFF));
                case InputReactiveMode.Fixed:
                    return (cfg.InputReactiveR, cfg.InputReactiveG, cfg.InputReactiveB);
                default:
                    return (0, 0, 0);
            }
        }

        /// <summary>Reduces the active <see cref="LightbarMode"/> plus
        /// dynamic inputs (audio peak, wall-clock timestamp, dispatcher-
        /// rolled random color, dispatcher-tracked input pulse) to a final
        /// RGB triple for the lightbar field. Stateless; the dispatcher
        /// owns all state.</summary>
        private static (byte r, byte g, byte b) ComputeLightbarColor(
            DeviceSlotConfig cfg,
            float audioPeak,
            long nowMs,
            uint randomColor,
            uint pulseColor,
            float pulseIntensity,
            byte batteryPercent = 100)
        {
            float p = Math.Clamp(audioPeak, 0f, 1f);
            int periodMs = Math.Max(cfg.LightbarPeriodMs, 250);
            double phase = nowMs > 0 ? (double)((nowMs % periodMs + periodMs) % periodMs) / periodMs : 0.0;

            switch (cfg.LightbarMode)
            {
                case LightbarMode.Static:
                    return (cfg.LightbarRed, cfg.LightbarGreen, cfg.LightbarBlue);

                case LightbarMode.Breathing:
                {
                    // Triangle envelope 0 → 1 → 0 across the period.
                    double m = phase < 0.5 ? phase * 2.0 : (1.0 - phase) * 2.0;
                    return (
                        (byte)Math.Round(cfg.LightbarRed   * m),
                        (byte)Math.Round(cfg.LightbarGreen * m),
                        (byte)Math.Round(cfg.LightbarBlue  * m));
                }

                case LightbarMode.Rainbow:
                {
                    // Scale HSV V by user-configured brightness (0..100 →
                    // 0..1.0). Rainbow has no per-color picker for the user
                    // to dim explicitly, so this slider is the only knob.
                    double rainbowV = Math.Clamp(cfg.LightbarRainbowBrightness / 100.0, 0.0, 1.0);
                    return HsvToRgb(phase * 360.0, 1.0, rainbowV);
                }

                case LightbarMode.ColorCycle:
                {
                    // Snapshot once: timer thread can't safely Count + index
                    // the live ObservableCollection while the UI thread is
                    // mutating it.
                    var palette = cfg.SnapshotLightbarPalette();
                    int n = palette.Length;
                    if (n == 0) return (0, 0, 0);
                    if (n == 1) return PaletteAt(palette, 0);
                    double scaled = phase * n;
                    int idx = (int)Math.Floor(scaled) % n;
                    int next = (idx + 1) % n;
                    var (r1, g1, b1) = PaletteAt(palette, idx);
                    if (!cfg.LightbarColorCycleSmooth)
                        return (r1, g1, b1);
                    var (r2, g2, b2) = PaletteAt(palette, next);
                    double t = scaled - Math.Floor(scaled);
                    return (
                        (byte)Math.Round(r1 + (r2 - r1) * t),
                        (byte)Math.Round(g1 + (g2 - g1) * t),
                        (byte)Math.Round(b1 + (b2 - b1) * t));
                }

                case LightbarMode.AudioPulse:
                    return (
                        (byte)Math.Round(cfg.LightbarRed   * p),
                        (byte)Math.Round(cfg.LightbarGreen * p),
                        (byte)Math.Round(cfg.LightbarBlue  * p));

                case LightbarMode.AudioPulseRandom:
                {
                    byte rr = (byte)((randomColor >> 16) & 0xFF);
                    byte rg = (byte)((randomColor >> 8) & 0xFF);
                    byte rb = (byte)(randomColor & 0xFF);
                    return (
                        (byte)Math.Round(rr * p),
                        (byte)Math.Round(rg * p),
                        (byte)Math.Round(rb * p));
                }

                case LightbarMode.AudioPulseRainbow:
                {
                    var (rr, rg, rb) = HsvToRgb(phase * 360.0, 1.0, 1.0);
                    return (
                        (byte)Math.Round(rr * p),
                        (byte)Math.Round(rg * p),
                        (byte)Math.Round(rb * p));
                }

                case LightbarMode.AudioThresholds:
                case LightbarMode.AudioGradient:
                case LightbarMode.AudioCrossFade:
                    return ComputeAudioBands(cfg, p);

                case LightbarMode.InputReactive:
                case LightbarMode.InputReactiveCycle:
                {
                    float i = Math.Clamp(pulseIntensity, 0f, 1f);
                    byte pr = (byte)((pulseColor >> 16) & 0xFF);
                    byte pg = (byte)((pulseColor >> 8) & 0xFF);
                    byte pb = (byte)(pulseColor & 0xFF);
                    return (
                        (byte)Math.Round(pr * i),
                        (byte)Math.Round(pg * i),
                        (byte)Math.Round(pb * i));
                }

                case LightbarMode.InputReactiveFixed:
                {
                    float i = Math.Clamp(pulseIntensity, 0f, 1f);
                    return (
                        (byte)Math.Round(cfg.LightbarRed * i),
                        (byte)Math.Round(cfg.LightbarGreen * i),
                        (byte)Math.Round(cfg.LightbarBlue * i));
                }

                case LightbarMode.Battery:
                {
                    // Linear interpolation between the user-configured Low
                    // (default red @ 0%) and High (default green @ 100%)
                    // colors driven by the per-device battery percent. -1
                    // sentinel from SDL ("unknown") falls back to High so
                    // the user sees the full-charge color rather than the
                    // empty-battery red on a controller that's plugged in
                    // but not yet reporting.
                    float t = batteryPercent >= 100 ? 1f
                            : batteryPercent <=   0 ? 0f
                            : batteryPercent / 100f;
                    return (
                        (byte)Math.Round(cfg.LightbarBatteryLowR  + (cfg.LightbarBatteryHighR - cfg.LightbarBatteryLowR) * t),
                        (byte)Math.Round(cfg.LightbarBatteryLowG  + (cfg.LightbarBatteryHighG - cfg.LightbarBatteryLowG) * t),
                        (byte)Math.Round(cfg.LightbarBatteryLowB  + (cfg.LightbarBatteryHighB - cfg.LightbarBatteryLowB) * t));
                }

                case LightbarMode.ScreenColor:
                {
                    var screen = ScreenColor.ScreenColorSource.ColorFor(cfg);
                    return (screen.R, screen.G, screen.B);
                }

                case LightbarMode.Strobe:
                {
                    // Square wave at LightbarPeriodMs cadence: first half
                    // of the period shows the configured base color, second
                    // half is off. Phase already wraps via the period
                    // calculation at the top of this method.
                    if (phase < 0.5)
                        return (cfg.LightbarRed, cfg.LightbarGreen, cfg.LightbarBlue);
                    return (0, 0, 0);
                }

                default:
                    return (0, 0, 0);
            }
        }

        private static (byte r, byte g, byte b) PaletteAt(LightbarPaletteEntry[] palette, int idx)
        {
            if (palette == null || palette.Length == 0) return (0, 0, 0);
            int n = palette.Length;
            int wrapped = ((idx % n) + n) % n;
            var entry = palette[wrapped];
            return (entry.R, entry.G, entry.B);
        }

        private static (byte r, byte g, byte b) HsvToRgb(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double rp, gp, bp;
            if (h < 60)       { rp = c; gp = x; bp = 0; }
            else if (h < 120) { rp = x; gp = c; bp = 0; }
            else if (h < 180) { rp = 0; gp = c; bp = x; }
            else if (h < 240) { rp = 0; gp = x; bp = c; }
            else if (h < 300) { rp = x; gp = 0; bp = c; }
            else              { rp = c; gp = 0; bp = x; }
            return (
                (byte)Math.Round((rp + m) * 255),
                (byte)Math.Round((gp + m) * 255),
                (byte)Math.Round((bp + m) * 255));
        }

        private static (byte r, byte g, byte b) ComputeAudioBands(DeviceSlotConfig cfg, float p)
        {
            float lowMid  = (float)(cfg.AudioLowToMidPercent / 100.0);
            float midHigh = (float)(cfg.AudioMidToHighPercent / 100.0);
            // Self-correct if the user dragged sliders out of order — the
            // Mid band would otherwise be stranded.
            if (midHigh < lowMid) midHigh = lowMid;

            byte r, g, b;

            if (cfg.LightbarMode == LightbarMode.AudioThresholds)
            {
                if (p < lowMid)        { r = cfg.AudioLowR;  g = cfg.AudioLowG;  b = cfg.AudioLowB; }
                else if (p < midHigh)  { r = cfg.AudioMidR;  g = cfg.AudioMidG;  b = cfg.AudioMidB; }
                else                   { r = cfg.AudioHighR; g = cfg.AudioHighG; b = cfg.AudioHighB; }
                return (r, g, b);
            }

            if (cfg.LightbarMode == LightbarMode.AudioGradient)
            {
                if (p <= lowMid)
                {
                    // When the user collapses the low band to zero
                    // (lowMid == 0) the only sample that lands in this
                    // branch is p == 0 (silence). Treat that as the
                    // bottom of the gradient so silence shows the low
                    // color rather than jumping to the mid color via a
                    // 1f fallback.
                    float t = lowMid > 0 ? p / lowMid : 0f;
                    LerpColor(t,
                        cfg.AudioLowR, cfg.AudioLowG, cfg.AudioLowB,
                        cfg.AudioMidR, cfg.AudioMidG, cfg.AudioMidB,
                        out r, out g, out b);
                }
                else if (p <= midHigh)
                {
                    float span = midHigh - lowMid;
                    float t = span > 0 ? (p - lowMid) / span : 1f;
                    LerpColor(t,
                        cfg.AudioMidR,  cfg.AudioMidG,  cfg.AudioMidB,
                        cfg.AudioHighR, cfg.AudioHighG, cfg.AudioHighB,
                        out r, out g, out b);
                }
                else
                {
                    r = cfg.AudioHighR; g = cfg.AudioHighG; b = cfg.AudioHighB;
                }
                return (r, g, b);
            }

            // CrossFade — discrete with crossfade window around each threshold.
            float halfWindow = (float)(cfg.AudioCrossFadePercent / 100.0);
            float maxAtLowMid = MathF.Min(lowMid, MathF.Min(midHigh - lowMid, 1f - midHigh)) * 0.5f;
            if (halfWindow > maxAtLowMid && maxAtLowMid > 0)
                halfWindow = maxAtLowMid;

            float lo1 = lowMid  - halfWindow;
            float hi1 = lowMid  + halfWindow;
            float lo2 = midHigh - halfWindow;
            float hi2 = midHigh + halfWindow;

            if (p < lo1)
            {
                r = cfg.AudioLowR; g = cfg.AudioLowG; b = cfg.AudioLowB;
            }
            else if (p < hi1)
            {
                float span = hi1 - lo1;
                float t = span > 0 ? (p - lo1) / span : 1f;
                LerpColor(t,
                    cfg.AudioLowR, cfg.AudioLowG, cfg.AudioLowB,
                    cfg.AudioMidR, cfg.AudioMidG, cfg.AudioMidB,
                    out r, out g, out b);
            }
            else if (p < lo2)
            {
                r = cfg.AudioMidR; g = cfg.AudioMidG; b = cfg.AudioMidB;
            }
            else if (p < hi2)
            {
                float span = hi2 - lo2;
                float t = span > 0 ? (p - lo2) / span : 1f;
                LerpColor(t,
                    cfg.AudioMidR,  cfg.AudioMidG,  cfg.AudioMidB,
                    cfg.AudioHighR, cfg.AudioHighG, cfg.AudioHighB,
                    out r, out g, out b);
            }
            else
            {
                r = cfg.AudioHighR; g = cfg.AudioHighG; b = cfg.AudioHighB;
            }
            return (r, g, b);
        }

        /// <summary>Builds an 11-byte trigger effect block in AdaptiveTrigger
        /// Vibration mode (HidModeAutoTrigger, 0x06) for the impulse-trigger
        /// auto-route. When the virtual controller is XInput-class and the
        /// game writes an impulse trigger motor value (XINPUT_VIBRATION_EX
        /// bytes 4 / 5), the dispatcher synthesizes one of these blocks and
        /// stuffs it into <see cref="UserEffectsDispatcher.ExternalSubsystemOverrides.RightTriggerEffect"/>
        /// (or LeftTriggerEffect), which takes precedence over the user's
        /// configured Adaptive Triggers group cfg. The user's cfg resumes the
        /// moment the game stops writing the motor — override-with-resume
        /// semantics, same shape as <c>ConstantTriggerForceEvaluator</c>.
        /// Reference: Special K's playstation.cpp:3004 / 4926.</summary>
        /// <param name="strength">Amplitude byte (0..255). Caller has already
        /// scaled by ImpulseOverallGain / Impulse{Left,Right}Strength + audio-
        /// trigger mix + ImpulseSwapTriggers via
        /// <c>InputManager.ScaleTriggerRumbleForDevice</c>.</param>
        public static byte[] BuildAtVibrationOverrideBlock(byte strength)
        {
            var block = new byte[11];
            block[0] = HidModeAutoTrigger;
            block[1] = ImpulseAtVibrationFrequency;
            block[2] = strength;
            block[3] = 0; // start position 0 — buzz active across full trigger range
            return block;
        }

        /// <summary>Builds a HID Resistance (Feedback) override block — constant
        /// resistance from the start of the trigger pull, scaled by
        /// <paramref name="force"/> (0..255). Used by the steering at-lock
        /// AT-resistance ramp (#94): force tracks how close the wheel is to lock.</summary>
        public static byte[] BuildAtResistanceOverrideBlock(byte force)
        {
            var block = new byte[11];
            block[0] = HidModeResistance;  // 0x01 — [start_pos, force]
            block[1] = 0;                  // start position 0 — resist across the full pull
            block[2] = force;
            return block;
        }

        /// <summary>The Adaptive Triggers group's setting for one trigger as
        /// its 11-byte block, for a pad that takes the block and no
        /// DualSense report (#586, the Flydigi lane).</summary>
        internal static void EncodeUserTrigger(DeviceSlotConfig cfg, bool right, Span<byte> block)
        {
            if (cfg == null || block.Length < 11) return;
            if (right)
                EncodeTrigger(cfg.RightTriggerMode, cfg.RightStartPosition, cfg.RightEndPosition,
                    cfg.RightStrength, cfg.RightFrequency, block);
            else
                EncodeTrigger(cfg.LeftTriggerMode, cfg.LeftStartPosition, cfg.LeftEndPosition,
                    cfg.LeftStrength, cfg.LeftFrequency, block);
        }

        /// <summary>Encodes one trigger's 11-byte effect block (mode +
        /// 10 parameter bytes). The simple modes (Feedback / Weapon /
        /// Vibration) use scalar opcodes 0x01/0x02/0x06 with the
        /// dualsense-tester layout; the multi-position modes
        /// (MultiplePositionFeedback / SlopeFeedback /
        /// MultiplePositionVibration) use the official 0x21/0x26 zone-
        /// bitmap encoding from Nielk1's TriggerEffectGenerator.
        ///
        /// <list type="bullet">
        /// <item>Off → 0x00 (no params)</item>
        /// <item>Feedback → 0x01: <c>[start_pos, force]</c></item>
        /// <item>Weapon → 0x02: <c>[start_pos, end_pos, force]</c></item>
        /// <item>Vibration → 0x06: <c>[frequency, force, start_pos]</c></item>
        /// <item>MultiplePositionFeedback → 0x21 with active-zone bitmap +
        /// per-zone 3-bit strengths covering [start_pos, end_pos]</item>
        /// <item>SlopeFeedback → 0x21 with strengths interpolated linearly
        /// from 1 at start_pos to <c>strength</c> at end_pos</item>
        /// <item>MultiplePositionVibration → 0x26 with active-zone bitmap +
        /// per-zone amplitudes covering [start_pos, end_pos] and
        /// frequency in byte 9</item>
        /// </list>
        ///
        /// <para>UI parameter values are 0-255 (full byte range). The 10
        /// multi-position zones are at trigger positions 0..9 mapped
        /// linearly across the byte range.</para>
        /// </summary>
        private static void EncodeTrigger(
            AdaptiveTriggerMode mode,
            byte startPosition,
            byte endPosition,
            byte strength,
            byte frequency,
            Span<byte> block)
        {
            block.Clear();
            switch (mode)
            {
                case AdaptiveTriggerMode.Off:
                    block[0] = HidModeOff;
                    break;

                case AdaptiveTriggerMode.Feedback:
                    // HID Resistance — params: [start_pos, force].
                    block[0] = HidModeResistance;
                    block[1] = startPosition;
                    block[2] = strength;
                    break;

                case AdaptiveTriggerMode.Weapon:
                    // HID Soft Trigger — params: [start_pos, end_pos, force].
                    block[0] = HidModeSoftTrigger;
                    block[1] = startPosition;
                    block[2] = endPosition;
                    block[3] = strength;
                    break;

                case AdaptiveTriggerMode.Vibration:
                    // HID Auto Trigger — params: [frequency, force, start_pos].
                    // Note the parameter ORDER differs from the other
                    // modes — frequency is param 0, not param 3.
                    block[0] = HidModeAutoTrigger;
                    block[1] = frequency;
                    block[2] = strength;
                    block[3] = startPosition;
                    break;

                case AdaptiveTriggerMode.MultiplePositionFeedback:
                    EncodeMultiPosFeedback(block, startPosition, endPosition, strength);
                    break;

                case AdaptiveTriggerMode.SlopeFeedback:
                    EncodeSlopeFeedback(block, startPosition, endPosition, strength);
                    break;

                case AdaptiveTriggerMode.MultiplePositionVibration:
                    EncodeMultiPosVibration(block, startPosition, endPosition, strength, frequency);
                    break;

                default:
                    block[0] = HidModeOff;
                    break;
            }
        }

        // ────────────────────────────────────────────────
        //  Multi-position helpers (mode 0x21 / 0x26).
        //
        //  10 zones map linearly across the trigger throw, so a
        //  byte position p ∈ [0, 255] corresponds to zone index
        //  ⌊p / 25.6⌋ ∈ [0, 9]. Each zone carries a 3-bit strength
        //  (1-8 in user-facing terms; firmware decodes (strength-1)).
        //  Strength 0 = inactive zone. The wire format packs all 10
        //  3-bit strengths into a 32-bit forceZones word and the
        //  active-zone bitmap into a 16-bit activeZones word.
        // ────────────────────────────────────────────────

        private static int PositionToZone(byte position) => Math.Clamp(position * 10 / 256, 0, 9);

        // Convert a 0-255 strength byte to a 0-8 zone strength
        // (0 = off, 1-8 = increasing force). Round-half-up so a slider
        // at 255 hits the maximum 8 and 0 stays exactly 0.
        private static int StrengthToZone(byte strength)
        {
            if (strength == 0) return 0;
            int v = (strength * 8 + 127) / 255;
            return Math.Clamp(v, 1, 8);
        }

        private static void EncodeMultiPosFeedback(Span<byte> block, byte startPosition, byte endPosition, byte strength)
        {
            int strZone = StrengthToZone(strength);
            if (strZone == 0)
            {
                block[0] = HidModeOff;
                return;
            }

            int startIdx = PositionToZone(startPosition);
            int endIdx   = PositionToZone(endPosition);
            if (endIdx < startIdx) (startIdx, endIdx) = (endIdx, startIdx);

            // Alternating active/inactive zones in [start, end] — gives a
            // distinct ratcheting feel: trigger meets force at one zone,
            // releases at the next, meets force again, etc. Without the
            // alternation, "constant strength across a range" is exactly
            // what Weapon mode already does, and the two presets are
            // indistinguishable.
            uint forceZones = 0;
            ushort activeZones = 0;
            int forceValue = (strZone - 1) & 0x07;
            for (int i = startIdx; i <= endIdx; i++)
            {
                if (((i - startIdx) & 1) != 0) continue; // skip every other zone
                forceZones |= (uint)(forceValue << (3 * i));
                activeZones |= (ushort)(1 << i);
            }

            WriteFeedbackBlock(block, HidModeFeedback, activeZones, forceZones);
        }

        private static void EncodeSlopeFeedback(Span<byte> block, byte startPosition, byte endPosition, byte strength)
        {
            int endZone = StrengthToZone(strength);
            if (endZone == 0)
            {
                block[0] = HidModeOff;
                return;
            }

            int startIdx = PositionToZone(startPosition);
            int endIdx   = PositionToZone(endPosition);
            if (endIdx <= startIdx) endIdx = Math.Min(9, startIdx + 1);

            // Linear ramp from 1 at startIdx to endZone at endIdx, held
            // at endZone past endIdx so a fully pressed trigger keeps
            // the peak resistance.
            uint forceZones = 0;
            ushort activeZones = 0;
            int span = endIdx - startIdx;
            for (int i = startIdx; i < 10; i++)
            {
                int s;
                if (i <= endIdx)
                {
                    double t = span > 0 ? (double)(i - startIdx) / span : 1.0;
                    s = (int)Math.Round(1.0 + t * (endZone - 1));
                }
                else
                {
                    s = endZone;
                }
                s = Math.Clamp(s, 1, 8);
                int forceValue = (s - 1) & 0x07;
                forceZones |= (uint)(forceValue << (3 * i));
                activeZones |= (ushort)(1 << i);
            }

            WriteFeedbackBlock(block, HidModeFeedback, activeZones, forceZones);
        }

        private static void EncodeMultiPosVibration(Span<byte> block, byte startPosition, byte endPosition, byte strength, byte frequency)
        {
            int ampZone = StrengthToZone(strength);
            if (ampZone == 0 || frequency == 0)
            {
                block[0] = HidModeOff;
                return;
            }

            int startIdx = PositionToZone(startPosition);
            int endIdx   = PositionToZone(endPosition);
            if (endIdx < startIdx) (startIdx, endIdx) = (endIdx, startIdx);

            // Alternating active/inactive zones across [start, end] —
            // gives a stuttering / pulsing buzz feel as the trigger
            // pulls through the range. Without alternation, "buzz inside
            // a range" is what users already get from Vibration with a
            // narrowed Range slider, and the two presets feel the same.
            uint strengthZones = 0;
            ushort activeZones = 0;
            int strengthValue = (ampZone - 1) & 0x07;
            for (int i = startIdx; i <= endIdx; i++)
            {
                if (((i - startIdx) & 1) != 0) continue;
                strengthZones |= (uint)(strengthValue << (3 * i));
                activeZones |= (ushort)(1 << i);
            }

            block[0] = HidModeVibration;
            block[1] = (byte)(activeZones & 0xff);
            block[2] = (byte)((activeZones >> 8) & 0xff);
            block[3] = (byte)(strengthZones & 0xff);
            block[4] = (byte)((strengthZones >> 8) & 0xff);
            block[5] = (byte)((strengthZones >> 16) & 0xff);
            block[6] = (byte)((strengthZones >> 24) & 0xff);
            block[9] = frequency;
        }

        private static void WriteFeedbackBlock(Span<byte> block, byte mode, ushort activeZones, uint forceZones)
        {
            block[0] = mode;
            block[1] = (byte)(activeZones & 0xff);
            block[2] = (byte)((activeZones >> 8) & 0xff);
            block[3] = (byte)(forceZones & 0xff);
            block[4] = (byte)((forceZones >> 8) & 0xff);
            block[5] = (byte)((forceZones >> 16) & 0xff);
            block[6] = (byte)((forceZones >> 24) & 0xff);
        }
    }
}
