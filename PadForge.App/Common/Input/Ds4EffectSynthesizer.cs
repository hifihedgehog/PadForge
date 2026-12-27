using System;
using System.Collections.Generic;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Resolves <see cref="DeviceSlotConfig"/> into a parsed-field
    /// dictionary for DualShock 4 effect output. The dictionary is fed to
    /// <c>HMOutputEncoder.Encode(profile, fields)</c>, which packs the bytes
    /// per the active profile's <c>extendedOutputReport</c> spec — USB
    /// (Report 0x05, 32B) or BT (Report 0x11, 78B with CRC32). The same
    /// dictionary serves both transports; the encoder picks the fields it
    /// needs from the profile spec and ignores the rest.
    ///
    /// <para>HIDMaestro v1.3.5 introduced the data-driven encoder; the
    /// pre-v1.3.5 implementation hand-packed the full 32 / 78-byte report
    /// at compile-time-known offsets, plus a separate hand-rolled CRC32
    /// for the BT envelope. Now: one dictionary, the SDK does the rest.</para>
    ///
    /// <para>DS4 is much simpler than DualSense. It has no adaptive
    /// triggers, no player-indicator row and no mic LED. Its Bluetooth audio rides the
    /// audio lane's own reports, and this packet carries the audio mode in
    /// byte 2 plus the headphone and microphone levels when they change
    /// (#528). On USB it carries the speaker level while the pad's route
    /// plays the speaker, and the route itself rides beside it as feature
    /// report 0xE0 (#546, <see cref="Ds4UsbAudio"/>). Two output report
    /// shapes (both expressed via a single dictionary):</para>
    ///
    /// <list type="bullet">
    /// <item><b>USB Report 0x05</b> — 32 bytes. Encoder consumes
    /// <c>validFlag0 / validFlag1 / rightMotor / leftMotor / lightbar /
    /// flashOn / flashOff</c>.</item>
    /// <item><b>Bluetooth Report 0x11</b> — 78 bytes. Encoder additionally
    /// consumes <c>btTag / btReserved</c> (the ds4drv two-byte BT framing
    /// header) and writes the CRC32 footer at bytes 74-77.</item>
    /// </list>
    ///
    /// <para>Lightbar override priority matches the DS5 synthesizer:</para>
    /// <list type="number">
    /// <item>Game-driven Feature A passthrough (separate dispatcher,
    /// not handled here).</item>
    /// <item>Macro-driven override (<see cref="DeviceSlotConfig.HasActiveMacroLightbarOverride"/>).</item>
    /// <item>Configured <see cref="LightbarMode"/> (animated audio /
    /// breathing / palette / etc.) — same <see cref="ComputeLightbarColor"/>
    /// helper as DS5.</item>
    /// <item>Off — bytes left zero.</item>
    /// </list>
    ///
    /// <para>══════════════════════════════════════════════════════════════</para>
    /// <para><b>SOLE-WRITER CONTRACT — read before changing rumble bytes.</b></para>
    /// <para>══════════════════════════════════════════════════════════════</para>
    /// <para>Same architecture as <see cref="Ds5EffectSynthesizer"/>:
    /// <c>InputManager.Step2.ApplyForceFeedback</c> skips Sony VID 0x054C
    /// / DS4 PIDs so SDL_RumbleJoystick is never called for these
    /// devices. This synthesizer's packet is the ONLY DS4 effect write
    /// from PadForge — rumble + lightbar + flash, all in one.</para>
    /// <para>Therefore: validFlag0 = 0x07 unconditionally (bit 0 = rumble
    /// enable, bits 1-2 = lightbar/flash enable). Rumble bytes are always
    /// carried; the dispatcher produces audio-mixed + gain-scaled values
    /// via <c>InputService.SlotRumbleForDeviceProvider</c>. Do NOT clear
    /// bit 0 "when rumble is silent" — the firmware retains the last
    /// applied value, and gating bit 0 just creates dead zones in the
    /// dispatch stream.</para>
    /// <para>The one writer is <see cref="UserEffectsDispatcher"/>.</para>
    /// </summary>
    internal static class Ds4EffectSynthesizer
    {
        // Validity flags: rumble (bit 0), lightbar RGB (bit 1) and lightbar
        // flash (bit 2). Bits 4 to 7 enable the headphone, mic and speaker
        // volume bytes. They stay clear unless a level changes, because an
        // asserted bit with no value behind it wrote volume 0 over the pad's
        // own levels. SDL, Linux hid-playstation, DS4Windows, OpenRGB and
        // RPCS3 all send 0x07 for effects alone.
        private const byte ValidFlagsAll = 0x07;

        // BT framing header bytes, placed at byte 1 (btTag) and byte 2
        // (btReserved) of Report 0x11 by the encoder when the BT profile
        // is selected. ds4drv's reference implementation uses 0xC0 / 0xA0;
        // OpenRGB matches. Byte 2 is also the audio mode (#528): 0xA0
        // keeps ordinary input, 0xA1 adds the headset microphone, per the
        // hbashton DS4Windows fork's hardware sweeps. The USB profile
        // encoder ignores these fields because they aren't declared in the
        // USB spec.
        private const byte BtFramingTag      = 0xC0;

        /// <summary>Builds the parsed-field dictionary for one DualShock 4
        /// effect packet. Pass to <c>HMOutputEncoder.Encode</c> with either
        /// the USB (Report 0x05) or BT (Report 0x11) DS4 profile — the dict
        /// carries both transports' fields and the encoder picks what it
        /// needs.</summary>
        public static Dictionary<string, object> BuildFields(
            DeviceSlotConfig cfg,
            float audioPeak,
            long nowMs,
            uint randomColor,
            uint pulseColor,
            float pulseIntensity,
            byte rumbleRight,
            byte rumbleLeft,
            bool assertRumbleEnable = true,
            UserEffectsDispatcher.ExternalSubsystemOverrides overrides = default,
            byte batteryPercent = 100,
            int playerNumber = 0,
            byte headphoneVolume = Ds4BtAudio.VolumeMax,
            byte speakerVolume = Ds4BtAudio.VolumeMax,
            bool assertVolumes = false,
            byte audioMode = Ds4BtAudio.ModeSpeaker,
            bool assertMicGain = false,
            int usbRoute = -1)
        {
            // Per-subsystem mirroring: when a host has recently written
            // rumble or lightbar to our virtual, mirror their bytes
            // instead of overwriting with PadForge's own values. The
            // rumble comes with this pad's own gains in it.
            // PadForge keeps owning whichever subsystems the external
            // writer DIDN'T touch (animation continues on lightbar if the
            // writer only sent rumble, and vice versa). Same pattern as
            // Ds5EffectSynthesizer — see there for the long version.

            bool rumbleExternal = overrides.RumbleRight.HasValue && overrides.RumbleLeft.HasValue;
            // A release, every rumble bit clear, switches the virtual
            // DualSense to audio haptics, which this pad cannot play. The
            // release still holds the enable bit for its grace window so the
            // stop lands (#434), and the bytes are PadForge's own: no game
            // rumble, which the release zeroed, and the haptics as rumble
            // (discussion #522).
            bool rumbleReleased = rumbleExternal
                && overrides.RumbleFlag0Bits == 0 && overrides.RumbleFlag2Bits == 0;
            byte effectiveRumbleR = rumbleExternal && !rumbleReleased ? overrides.RumbleRight.Value : rumbleRight;
            byte effectiveRumbleL = rumbleExternal && !rumbleReleased ? overrides.RumbleLeft.Value  : rumbleLeft;

            // The game's color, and past its grace window the last one for as
            // long as the pad keeps it (#629). This pad's frame always sets
            // the bar, so it has to carry the held color, where a DualSense
            // frame leaves the bar alone.
            byte[] game = overrides.LightbarRgb ?? (IsUnconfigured(cfg) ? overrides.LastLightbarRgb : null);
            byte r, g, bRgb;
            if (game != null && game.Length >= 3)
            {
                r = game[0];
                g = game[1];
                bRgb = game[2];
            }
            else
            {
                ResolveLightbarRgb(cfg, audioPeak, nowMs, randomColor, pulseColor, pulseIntensity, batteryPercent,
                    playerNumber, out r, out g, out bRgb);
            }

            // Rumble enable bit (validFlag0 bit 0) is asserted whenever
            // rumble is owned by either side (PadForge or external) so the
            // firmware applies the bytes the dict carries. PadForge's
            // own-rumble drop-frame logic is in the dispatcher upstream;
            // external mirroring forces the bit on for the duration of
            // the grace window.
            bool emitRumble = rumbleExternal || assertRumbleEnable;
            byte validFlag0 = emitRumble
                ? ValidFlagsAll
                : (byte)(ValidFlagsAll & ~0x01);

            // The route's volumes (#528, Ds4BtAudio.VolumesFor): the jack's
            // Headphone Volume and the speaker, each muted on the other's
            // routes. Enabled only when the level or the route changed or the
            // audio claim burst runs, the DualSense rule. The microphone gain
            // goes out once when the headset microphone arms.
            if (assertVolumes)
                validFlag0 |= Ds4BtAudio.FlagHeadphoneLeft | Ds4BtAudio.FlagHeadphoneRight
                            | Ds4BtAudio.FlagSpeaker;
            if (assertMicGain)
                validFlag0 |= Ds4BtAudio.FlagMicrophone;

            // USB (#546): the route goes out as feature report 0xE0 beside
            // this packet, and a route with the speaker turns its volume on
            // here, with byte 23 the writer places after encoding. The
            // headphone bytes stay off: Windows keeps the USB headset's level.
            bool usbSpeaker = usbRoute >= 0 && Ds4UsbAudio.RouteHasSpeaker(usbRoute);
            if (usbSpeaker)
                validFlag0 |= Ds4BtAudio.FlagSpeaker;

            // No user-configurable flash for now. Leave on/off zeroed so
            // the firmware holds the chosen color without blinking. Sized
            // for every field it can carry and filled with shared boxes, as
            // the DualSense frame is (Ds5EffectSynthesizer.BuildFields).
            var fields = new Dictionary<string, object>(15)
            {
                { "btTag",       BoxedBytes.Of(BtFramingTag) },  // BT only
                { "btReserved",  BoxedBytes.Of(audioMode) },     // BT only
                { "validFlag0",  BoxedBytes.Of(validFlag0) },
                { "validFlag1",  BoxedBytes.Of(0) },
                { "rightMotor",  BoxedBytes.Of(effectiveRumbleR) },
                { "leftMotor",   BoxedBytes.Of(effectiveRumbleL) },
                { "lightbar",    new byte[] { r, g, bRgb } },
                { "flashOn",     BoxedBytes.Of(0) },
                { "flashOff",    BoxedBytes.Of(0) },
                { "headphoneVolumeLeft",  BoxedBytes.Of(headphoneVolume) },
                { "headphoneVolumeRight", BoxedBytes.Of(headphoneVolume) },
                { "micVolume",   BoxedBytes.Of(Ds4BtAudio.MicGainMax) },
                { "speakerVolume", BoxedBytes.Of(usbSpeaker ? Ds4BtAudio.VolumeMax : speakerVolume) },
            };
            if (usbRoute >= 0)
                fields["ds4UsbRoute"] = BoxedBytes.Of((byte)usbRoute);
            if (usbSpeaker)
                fields["ds4UsbAudioConfig"] = Ds4UsbAudio.SpeakerAudioConfig;
            return fields;
        }

        /// <summary>A report that stops the motors alone. PadForge sends it to a
        /// pad that still shakes when no slot drives it any more
        /// (UserEffectsDispatcher.StopOrphanedMotors). The audio mode and the
        /// color are those of <paramref name="last"/>, the last frame the pad
        /// took: no flag guards the mode, and a pad on another PC takes the color
        /// without its flag
        /// (<see cref="PlayStationEffectWriter.SonyEffectBodyOffset"/>).</summary>
        internal static Dictionary<string, object> MotorStopFields(IReadOnlyDictionary<string, object> last) => new()
        {
            { "btTag",      BtFramingTag },
            { "btReserved", last["btReserved"] },
            { "validFlag0", (byte)(ValidFlagsAll & 0x01) },
            { "rightMotor", (byte)0 },
            { "leftMotor",  (byte)0 },
            { "lightbar",   last["lightbar"] },
        };

        // ────────────────────────────────────────────────
        //  Lightbar resolution
        // ────────────────────────────────────────────────

        /// <summary>Whether nothing on the Lighting card or from a macro
        /// colors the device now: no macro color, the mode at its
        /// player-number default, and no reactive overlay. It then shows the
        /// game's color while it keeps one, and its player color
        /// otherwise.</summary>
        internal static bool IsUnconfigured(DeviceSlotConfig cfg)
            => cfg == null
                || (cfg.ComputeMacroOverrideIntensity() <= 0f
                    && cfg.LightbarMode == LightbarMode.PlayerNumber
                    && cfg.InputReactiveMode == InputReactiveMode.Off);

        /// <summary>Composes macro and reactive colors over the base mode.
        /// Callers can supply their device's player-identity color.</summary>
        internal static void ResolveLightbarRgb(
            DeviceSlotConfig cfg,
            float audioPeak,
            long nowMs,
            uint randomColor,
            uint pulseColor,
            float pulseIntensity,
            byte batteryPercent,
            int playerNumber,
            out byte r, out byte g, out byte b,
            (byte R, byte G, byte B)? identityColor = null)
        {
            // Player-identity idle floor (#191): when the lighting is
            // fully unconfigured (no macro, mode at the PlayerNumber
            // default, no reactive overlay), the lightbar shows the
            // Sony player color for this pad's virtual controller
            // number instead of the black this method used to paint.
            // Everything configured keeps its existing priority below;
            // the deliberate Off (stealth) resolves to black through
            // the base-mode branch.
            if (IsUnconfigured(cfg))
            {
                if (playerNumber > 0 || identityColor.HasValue)
                {
                    (r, g, b) = identityColor ?? PlayerIdentityDefaults.ColorFor(playerNumber);
                    return;
                }
                r = 0; g = 0; b = 0;
                return;
            }

            r = 0; g = 0; b = 0;

            // Priority 1: macro-driven override. Intensity = 1.0 for
            // Sticky holds, fades 1.0 → 0.0 over the Reactive decay
            // window. RGB scaled by intensity so a Reactive flash fades
            // out smoothly. Macro override always wins.
            float overrideIntensity = cfg.ComputeMacroOverrideIntensity();
            if (overrideIntensity > 0f)
            {
                r = (byte)Math.Round(cfg.MacroOverrideR * overrideIntensity);
                g = (byte)Math.Round(cfg.MacroOverrideG * overrideIntensity);
                b = (byte)Math.Round(cfg.MacroOverrideB * overrideIntensity);
                return;
            }

            // Priority 2: configured base mode (animated / static / audio).
            // Off collapses to a black base; the overlay below can still
            // flash a reactive color over it. PlayerNumber (reached here
            // only when the overlay is active, else the unconfigured
            // early-return above fired) keeps the floor color as the
            // base so the flash decays back to the player identity.
            byte baseR = 0, baseG = 0, baseB = 0;
            if (cfg.LightbarMode == LightbarMode.PlayerNumber)
            {
                if (playerNumber > 0 || identityColor.HasValue)
                    (baseR, baseG, baseB) = identityColor ?? PlayerIdentityDefaults.ColorFor(playerNumber);
            }
            else if (cfg.LightbarMode != LightbarMode.Off)
            {
                (baseR, baseG, baseB) = Ds5EffectSynthesizer.ComputeLightbarColorPublic(
                    cfg, audioPeak, nowMs, randomColor, pulseColor, pulseIntensity, batteryPercent);
            }

            // Priority 3: input-reactive overlay. Lerps from the base
            // color toward the overlay color by pulseIntensity, so a
            // press flashes the reactive flavor and decays back to the
            // base. Off + reactive collapses to a black base, matching
            // legacy InputReactive*-as-base behavior.
            if (cfg.InputReactiveMode != InputReactiveMode.Off && pulseIntensity > 0f)
            {
                var (rR, rG, rB) = Ds5EffectSynthesizer.ResolveReactiveOverlayColorPublic(
                    cfg, randomColor, pulseColor);
                float t = Math.Clamp(pulseIntensity, 0f, 1f);
                r = (byte)Math.Round(baseR + (rR - baseR) * t);
                g = (byte)Math.Round(baseG + (rG - baseG) * t);
                b = (byte)Math.Round(baseB + (rB - baseB) * t);
                return;
            }

            r = baseR; g = baseG; b = baseB;
        }
    }
}
