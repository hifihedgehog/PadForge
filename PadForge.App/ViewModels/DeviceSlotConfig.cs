using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Xml.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Per-slot PlayStation output configuration. Drives the
    /// <c>Adaptive Triggers</c> and <c>Lighting</c> groups on PlayStation
    /// virtual controller slots. Lives parallel to
    /// <see cref="ExtendedSlotConfig"/> — same shape (ObservableObject,
    /// XML round-trip via a paired data record), different content.
    ///
    /// <para>The fields here are output-side: they drive Feature B
    /// (user-configured effect synthesis directly via
    /// <c>SDL_SendGamepadEffect</c>) and provide UI surfaces that
    /// Commit 3 will hook the audio-driven (#55) and macro-driven
    /// (#63) lightbar sources into. Game-driven Feature A passthrough
    /// is handled separately by the <c>DualSensePassthroughDispatcher</c>
    /// and doesn't read from this config.</para>
    /// </summary>
    public partial class DeviceSlotConfig : FiniteObservableObject
    {
        public DeviceSlotConfig()
        {
            HookPalette(_lightbarPalette);
            HookInputReactivePalette(_lightbarInputReactivePalette);
            _lightbarPaletteCopy = _lightbarPalette.ToArray();
            _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
        }

        // Subscribe collection + per-item PropertyChanged so the
        // dispatcher's OnConfigChanged catches any palette edit.
        // Without this, dragging an RGB slider on a palette entry would
        // not retrigger DispatchSnapshot — the entry's PropertyChanged
        // is internal to the entry and the parent collection wouldn't
        // see it.
        // Subscribed entries tracked explicitly, the reactive twin's idiom: a
        // clear raises its notification AFTER emptying the collection, so a
        // handler that re-walks the sender walks nothing and every dropped entry
        // keeps a live handler into this config.
        private readonly List<LightbarPaletteEntry> _basePaletteEntriesHooked = new();

        private void HookPalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged += OnPaletteCollectionChanged;
            foreach (var entry in coll)
                if (entry != null)
                {
                    entry.PropertyChanged += OnPaletteEntryChanged;
                    _basePaletteEntriesHooked.Add(entry);
                }
        }

        private void UnhookPalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged -= OnPaletteCollectionChanged;
            foreach (var hooked in _basePaletteEntriesHooked)
                hooked.PropertyChanged -= OnPaletteEntryChanged;
            _basePaletteEntriesHooked.Clear();
        }

        private void OnPaletteCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Clear() raises Reset with NO OldItems, so the per-entry
            // unsubscribe below never runs for a cleared palette: the
            // dropped entries keep a live handler into this config and a
            // re-added entry double-subscribes (its edits then fire the
            // reactive lane twice). Both palette-replace paths Clear()
            // before repopulating, so re-sync the whole hook set on Reset.
            // The InputReactive twin in this file already tracks exactly
            // this trap (audit 2026-07-24, lens 1q).
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                foreach (var hooked in _basePaletteEntriesHooked)
                    hooked.PropertyChanged -= OnPaletteEntryChanged;
                _basePaletteEntriesHooked.Clear();
                if (sender is ObservableCollection<LightbarPaletteEntry> coll)
                    foreach (var entry in coll)
                        if (entry != null)
                        {
                            entry.PropertyChanged += OnPaletteEntryChanged;
                            _basePaletteEntriesHooked.Add(entry);
                        }
                NoteLightbarPaletteChange();
                return;
            }
            if (e.OldItems != null)
                foreach (LightbarPaletteEntry old in e.OldItems)
                    if (old != null)
                    {
                        old.PropertyChanged -= OnPaletteEntryChanged;
                        _basePaletteEntriesHooked.Remove(old);
                    }
            if (e.NewItems != null)
                foreach (LightbarPaletteEntry add in e.NewItems)
                    if (add != null)
                    {
                        add.PropertyChanged += OnPaletteEntryChanged;
                        _basePaletteEntriesHooked.Add(add);
                    }
            NoteLightbarPaletteChange();
        }

        private void OnPaletteEntryChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(LightbarPalette));
        }

        // ────────────────────────────────────────────────
        //  Adaptive Triggers — per-trigger config
        // ────────────────────────────────────────────────

        private AdaptiveTriggerMode _leftTriggerMode = AdaptiveTriggerMode.Off;
        /// <summary>Left trigger effect mode. Default Off — the trigger
        /// reverts to its standard linear response when no game has
        /// driven a custom effect.</summary>
        public AdaptiveTriggerMode LeftTriggerMode
        {
            get => _leftTriggerMode;
            set => SetProperty(ref _leftTriggerMode, value);
        }

        private AdaptiveTriggerMode _rightTriggerMode = AdaptiveTriggerMode.Off;
        /// <summary>Right trigger effect mode. Default Off.</summary>
        public AdaptiveTriggerMode RightTriggerMode
        {
            get => _rightTriggerMode;
            set => SetProperty(ref _rightTriggerMode, value);
        }

        // Mode-shared parameters. Each mode reads the subset it needs;
        // others are ignored. The synthesizer in Commit 3 reads these
        // by mode and packs the 11-byte per-trigger payload accordingly.

        private byte _leftStartPosition;
        public byte LeftStartPosition
        {
            get => _leftStartPosition;
            set => SetProperty(ref _leftStartPosition, value);
        }

        private byte _leftEndPosition = 255;
        /// <summary>End of the trigger pull range that the active effect
        /// targets. Default 255 (full pull) so a fresh slot exposes the
        /// trigger's full travel; the reset command goes back to this.</summary>
        public byte LeftEndPosition
        {
            get => _leftEndPosition;
            set => SetProperty(ref _leftEndPosition, value);
        }

        private byte _leftStrength = 200;
        /// <summary>Trigger effect force, 0-255. Default 200 (substantial)
        /// so picking a non-Off mode produces immediate noticeable
        /// resistance without the user having to move the slider first.</summary>
        public byte LeftStrength
        {
            get => _leftStrength;
            set => SetProperty(ref _leftStrength, value);
        }

        private byte _leftFrequency = 10;
        /// <summary>Vibration frequency, 0-255 (low end of the range is
        /// where the firmware actually responds — dualsense-tester
        /// caps its UI at 15). Default 10 gives a moderate buzz
        /// frequency for Vibration / MultiplePositionVibration.</summary>
        public byte LeftFrequency
        {
            get => _leftFrequency;
            set => SetProperty(ref _leftFrequency, value);
        }

        private byte _rightStartPosition;
        public byte RightStartPosition
        {
            get => _rightStartPosition;
            set => SetProperty(ref _rightStartPosition, value);
        }

        private byte _rightEndPosition = 255;
        /// <summary>End of the trigger pull range that the active effect
        /// targets. Default 255 (full pull); see <see cref="LeftEndPosition"/>.</summary>
        public byte RightEndPosition
        {
            get => _rightEndPosition;
            set => SetProperty(ref _rightEndPosition, value);
        }

        private byte _rightStrength = 200;
        /// <summary>See <see cref="LeftStrength"/>.</summary>
        public byte RightStrength
        {
            get => _rightStrength;
            set => SetProperty(ref _rightStrength, value);
        }

        private byte _rightFrequency = 10;
        /// <summary>See <see cref="LeftFrequency"/>.</summary>
        public byte RightFrequency
        {
            get => _rightFrequency;
            set => SetProperty(ref _rightFrequency, value);
        }

        // ────────────────────────────────────────────────
        //  Lighting — solid base layer
        // ────────────────────────────────────────────────

        private byte _lightbarRed;
        public byte LightbarRed
        {
            get => _lightbarRed;
            set => SetProperty(ref _lightbarRed, value);
        }

        private byte _lightbarGreen;
        public byte LightbarGreen
        {
            get => _lightbarGreen;
            set => SetProperty(ref _lightbarGreen, value);
        }

        private byte _lightbarBlue = 0xFF;
        /// <summary>Lightbar blue channel. Default 0xFF — Sony's stock
        /// player-1 indicator color is solid blue, so a fresh slot lights
        /// the bar blue rather than dark when the user opens the Lighting group.</summary>
        public byte LightbarBlue
        {
            get => _lightbarBlue;
            set => SetProperty(ref _lightbarBlue, value);
        }

        private bool _lightbarEnabled;
        /// <summary>Master toggle for the user-configured base lightbar
        /// color. Off (default) means the lightbar is whatever the game
        /// last wrote, or dark if no game is writing — matches the
        /// out-of-the-box DualSense experience. On means PadForge
        /// actively writes the configured RGB whenever no higher-priority
        /// source (game, macro, audio) is overwriting it.</summary>
        public bool LightbarEnabled
        {
            get => _lightbarEnabled;
            set => SetProperty(ref _lightbarEnabled, value);
        }

        private bool _audioPassthroughEnabled;
        /// <summary>Issue #83 — mirror the system default audio output to
        /// this pad's built-in speaker (USB Audio Class endpoint matched by
        /// Container ID, or the Bluetooth HID audio stream). Per assigned
        /// device, off by default. Macro sounds play through the speaker
        /// regardless of this toggle; this mirrors EVERYTHING the system
        /// default device plays, in parallel.</summary>
        public bool AudioPassthroughEnabled
        {
            get => _audioPassthroughEnabled;
            set => SetProperty(ref _audioPassthroughEnabled, value);
        }

        private string _audioMirrorSourceId = string.Empty;
        /// <summary>Which render endpoint the mirror captures (MMDevice ID).
        /// Empty = the system default device, re-resolved live. Lets games
        /// that output specific sounds to a separate playback device (e.g.
        /// Death Stranding's controller-speaker audio) target an endpoint
        /// that PadForge then forwards to the pad over USB or Bluetooth.</summary>
        public string AudioMirrorSourceId
        {
            get => _audioMirrorSourceId;
            set => SetProperty(ref _audioMirrorSourceId, value ?? string.Empty);
        }

        private bool _touchpadSyntheticPressure;
        /// <summary>Discussion #239. Synthesize DS2/DS3-style pressure
        /// for pads whose hardware reports touch as pressure 1.0
        /// (DualShock 4, DualSense, Steam Controller 2015): the mapping
        /// reads see no touch = 0, touch = the configured level, pad
        /// click = 100%. Per assigned device, off by default. Valve pads
        /// with true analog pressure need no synthesis and keep raw
        /// readings while this is off.</summary>
        public bool TouchpadSyntheticPressure
        {
            get => _touchpadSyntheticPressure;
            set => SetProperty(ref _touchpadSyntheticPressure, value);
        }

        private int _touchpadSyntheticTouchPercent = 50;
        /// <summary>The touch stop of the #239 synthetic curve, percent
        /// of full pressure a resting (unclicked) touch reads. Default 50
        /// per the discussion's example; clamped 0..100.</summary>
        public int TouchpadSyntheticTouchPercent
        {
            get => _touchpadSyntheticTouchPercent;
            set => SetProperty(ref _touchpadSyntheticTouchPercent, Math.Clamp(value, 0, 100));
        }

        // ────────────────────────────────────────────────
        //  Haptic mirror engage gate (#185)
        // ────────────────────────────────────────────────
        // The haptic-tone mirror buzzes the pad with everything the system
        // plays, so it can gate on an input or on game rumble instead of
        // running always. Applies to haptic-tone sinks only (Joy-Con, Switch
        // Pro, Steam family); the Sony/Wii speaker mirrors play real audio
        // and stay ungated. Macro sounds are never gated.

        private string _audioMirrorEngageMode = "Always";
        /// <summary>When the haptic mirror plays: "Always" (default),
        /// "Input" (only while the chosen input is held), or "Rumble"
        /// (only while the slot's game-driven vibration is active).
        /// Same string-mode convention as GyroAimEngageMode.</summary>
        public string AudioMirrorEngageMode
        {
            get => _audioMirrorEngageMode;
            set => SetProperty(ref _audioMirrorEngageMode, string.IsNullOrEmpty(value) ? "Always" : value);
        }

        private string _audioMirrorEngageDeviceGuid = string.Empty;
        /// <summary>Device carrying the engage input for "Input" mode,
        /// mirroring GyroAimEngageDeviceGuid. Empty = no device chosen.</summary>
        public string AudioMirrorEngageDeviceGuid
        {
            get => _audioMirrorEngageDeviceGuid;
            set => SetProperty(ref _audioMirrorEngageDeviceGuid, value ?? string.Empty);
        }

        private string _audioMirrorEngageButton = string.Empty;
        /// <summary>Input descriptor held to engage the mirror in "Input"
        /// mode, mirroring GyroAimEngageButton. Empty in Input mode reads
        /// as always-on, matching the gyro-engage convention.</summary>
        public string AudioMirrorEngageButton
        {
            get => _audioMirrorEngageButton;
            set => SetProperty(ref _audioMirrorEngageButton, value ?? string.Empty);
        }

        private int _audioMirrorEngageReleaseMs = 500;
        /// <summary>How long the mirror keeps playing after the engage
        /// source drops (ms), so the tone does not clip off instantly.
        /// The reporter's suggested half-second is the default. Clamped
        /// 0..10000 at the consumer.</summary>
        public int AudioMirrorEngageReleaseMs
        {
            get => _audioMirrorEngageReleaseMs;
            set => SetProperty(ref _audioMirrorEngageReleaseMs, value);
        }

        // ────────────────────────────────────────────────
        //  High-tone filter (#202)
        // ────────────────────────────────────────────────
        // The haptic-tone sinks (Steam family, Joy-Con) reduce everything
        // they play — mirror audio, macro sounds, the Test button — to one
        // (pitch, amplitude) pair per tick. These two fields filter that
        // pair upstream of every family encoder, so both Steam Controller
        // generations, the Deck, and the Joy-Cons behave identically. The
        // Sony / Wii speaker mirrors play real audio, not tones, and are
        // unaffected.

        private string _audioToneFilterMode = "Off";
        /// <summary>What happens to detected pitches above
        /// <see cref="AudioToneLimitHz"/>: "Off" (default, everything
        /// plays), "Cut" (silenced), or "Fold" (octave-halved into the
        /// pass band, keeping the pitch class). Same string-mode
        /// convention as <see cref="AudioMirrorEngageMode"/>.</summary>
        public string AudioToneFilterMode
        {
            get => _audioToneFilterMode;
            set => SetProperty(ref _audioToneFilterMode, string.IsNullOrEmpty(value) ? "Off" : value);
        }

        private int _audioToneLimitHz = 800;
        /// <summary>Ceiling for Cut / Fold in Hz. The tone reducer detects
        /// 40-1300 Hz; the UI offers 100-1300 and the consumer clamps.
        /// 800 by default so engine and impact rumble keep their pitch
        /// while beeps above it are folded or cut.</summary>
        public int AudioToneLimitHz
        {
            get => _audioToneLimitHz;
            set => SetProperty(ref _audioToneLimitHz, value);
        }

        // ── Controller-audio DSP chain (#347) ───────────────────────────────
        // Crossfeed, parametric EQ and the limiter that keeps a gain-positive
        // EQ from clipping the Opus encoder downstream. Per (slot, device)
        // like every other member of this bag, and never gated on OutputType.

        private int _audioCrossfeedLevel;
        /// <summary>bs2b crossfeed level: 0 off, 1-3 crossfeed, 4-6 easy
        /// crossfeed, 7 Jan Meier, 8 the bs2b default, 9 custom. Skipped
        /// outright on the speaker paths, which route a mono downmix nothing
        /// can be widened into.</summary>
        public int AudioCrossfeedLevel
        {
            get => _audioCrossfeedLevel;
            set
            {
                if (SetProperty(ref _audioCrossfeedLevel, Math.Clamp(value, 0, 9)))
                    OnPropertyChanged(nameof(AudioCrossfeedIsCustom));
            }
        }

        /// <summary>True while the custom level is picked, so the two knobs
        /// below can show themselves. They are meaningless at every preset,
        /// where the cutoff and feed come from the preset table.</summary>
        public bool AudioCrossfeedIsCustom => _audioCrossfeedLevel == 9;

        private int _audioCrossfeedCutHz = 700;
        /// <summary>Custom crossover cutoff in Hz. Range and default are
        /// libbs2b's own: BS2B_MINFCUT 300, BS2B_MAXFCUT 2000, and the
        /// library's default level is 700 Hz. Below the cutoff the two
        /// channels blend toward mono, above it they stay separated, so a
        /// lower value crossfeeds less material.</summary>
        public int AudioCrossfeedCutHz
        {
            get => _audioCrossfeedCutHz;
            set => SetProperty(ref _audioCrossfeedCutHz, Math.Clamp(value, 300, 2000));
        }

        private double _audioCrossfeedFeedDb = 4.5d;
        /// <summary>Custom feed level in dB, how much of the opposite channel
        /// arrives below the cutoff. BS2B_MINFEED is 10 and BS2B_MAXFEED 150
        /// in the library's tenths-of-a-dB units, so 1.0 to 15.0 here, with
        /// the library's 4.5 dB default.</summary>
        public double AudioCrossfeedFeedDb
        {
            get => _audioCrossfeedFeedDb;
            set => SetProperty(ref _audioCrossfeedFeedDb, Math.Clamp(value, 1.0d, 15.0d));
        }

        private bool _audioEqEnabled;
        /// <summary>Master switch for the parametric EQ. Separate from an
        /// empty band list so a user can mute a tuned EQ without losing it.</summary>
        public bool AudioEqEnabled
        {
            get => _audioEqEnabled;
            set => SetProperty(ref _audioEqEnabled, value);
        }

        private string _audioEqBands = string.Empty;
        /// <summary>The band list, encoded by EqBandCodec. One attribute so
        /// the EQ round trips with the rest of this bag.</summary>
        public string AudioEqBands
        {
            get => _audioEqBands;
            set => SetProperty(ref _audioEqBands, value ?? string.Empty);
        }

        private double _audioEqPreampDb;
        /// <summary>Preamp in dB, applied before the EQ. AutoEq profiles ship
        /// a negative preamp precisely so their boosts do not clip, so an
        /// import that dropped it would be worse than no import.</summary>
        public double AudioEqPreampDb
        {
            get => _audioEqPreampDb;
            set => SetProperty(ref _audioEqPreampDb, Math.Clamp(value, -30d, 12d));
        }

        private bool _audioLimiterEnabled = true;
        /// <summary>On by default. This chain sits upstream of the Opus
        /// encoder, so a positive EQ band without a limiter clips the encoder,
        /// and Opus clipping sounds far worse than the EQ sounds better.</summary>
        public bool AudioLimiterEnabled
        {
            get => _audioLimiterEnabled;
            set => SetProperty(ref _audioLimiterEnabled, value);
        }

        private int _audioLimiterCeiling = 98;
        /// <summary>Ceiling as a percent of full scale.</summary>
        public int AudioLimiterCeiling
        {
            get => _audioLimiterCeiling;
            set => SetProperty(ref _audioLimiterCeiling, Math.Clamp(value, 5, 100));
        }

        private bool _audioPersonaHapticsEnabled;
        /// <summary>#271 item 1: play the virtual DualSense's authored
        /// haptic audio (persona UAC channels 3/4) on this device's
        /// actuators. The track joins the device's haptic mix, which a tone
        /// sink plays as tones derived from the audio and a PcmCapable sink
        /// plays as samples. Off by default: on a tone sink the derived
        /// tones only approximate the designer's track, and the toggle is
        /// the user's choice per device. A 2026 Steam Controller goes by
        /// <see cref="AudioPersonaHapticsOff"/>.</summary>
        public bool AudioPersonaHapticsEnabled
        {
            get => _audioPersonaHapticsEnabled;
            set => SetProperty(ref _audioPersonaHapticsEnabled, value);
        }

        private bool _audioPersonaHapticsOff;
        /// <summary>The track is turned off on a pad that plays it unless
        /// told not to: a 2026 Steam Controller, whose grips take it as it
        /// is.</summary>
        public bool AudioPersonaHapticsOff
        {
            get => _audioPersonaHapticsOff;
            set => SetProperty(ref _audioPersonaHapticsOff, value);
        }

        /// <summary>Whether a pad with these settings plays the
        /// track.</summary>
        /// <param name="byDefault">The pad plays it unless told not
        /// to.</param>
        public bool PlaysPersonaHaptics(bool byDefault)
            => byDefault ? !_audioPersonaHapticsOff : _audioPersonaHapticsEnabled;

        public void SetPersonaHaptics(bool on, bool byDefault)
        {
            if (byDefault) AudioPersonaHapticsOff = !on;
            else AudioPersonaHapticsEnabled = on;
        }

        private int _audioPersonaHapticsGain = 100;
        /// <summary>Input gain for the persona-haptics render, percent
        /// (25-300, default 100). Applied to the persona input before it
        /// joins the device's haptic mix, so a quiet authored track can
        /// still reach the actuators.</summary>
        public int AudioPersonaHapticsGain
        {
            get => _audioPersonaHapticsGain;
            set => SetProperty(ref _audioPersonaHapticsGain, value);
        }

        private int _audioTritonLowPassHz = 250;
        /// <summary>#381: low-pass cutoff in Hz for the sounds PadForge
        /// plays on a 2026 Steam Controller's grips, its own and the PC's
        /// (60-1000, default 250). Above roughly 250 Hz the pad's actuators
        /// start behaving like small speakers. 250 is the requester's
        /// hardware-measured threshold on their unit, kept tunable because
        /// it is one unit's measurement, not a device specification.
        /// A game's own haptics have
        /// <see cref="AudioHapticsTopHz"/>.</summary>
        public int AudioTritonLowPassHz
        {
            get => _audioTritonLowPassHz;
            set => SetProperty(ref _audioTritonLowPassHz, Math.Clamp(value, 60, 1000));
        }

        private int _audioHapticsTopHz = PadForge.Common.Input.TritonGripSettings.WholeHz;
        /// <summary>Where a game's own haptics end on a 2026 Steam
        /// Controller's grips, in Hz (60-3600). At 3600, the default, they
        /// play whole.</summary>
        public int AudioHapticsTopHz
        {
            get => _audioHapticsTopHz;
            set => SetProperty(ref _audioHapticsTopHz,
                Math.Clamp(value, 60, PadForge.Common.Input.TritonGripSettings.WholeHz));
        }

        private bool _steadyGripRumble = PadForge.Common.Input.TritonGripSettings.Default.SteadyRumble;
        /// <summary>A 2026 Steam Controller's grips play a game's rumble as
        /// steady tones, in one stream with the game's haptics. Off, the
        /// pad's own rumble plays.</summary>
        public bool SteadyGripRumble
        {
            get => _steadyGripRumble;
            set => SetProperty(ref _steadyGripRumble, value);
        }

        private int _gripTriggerStrength = PadForge.Common.Input.TritonGripSettings.Default.TriggerPercent;
        /// <summary>How strongly a 2026 Steam Controller's grips play
        /// trigger effects, in percent. At 0 they play none.</summary>
        public int GripTriggerStrength
        {
            get => _gripTriggerStrength;
            set => SetProperty(ref _gripTriggerStrength, Math.Clamp(value, 0, 100));
        }

        // ────────────────────────────────────────────────
        //  Lightbar: macro-driven override (#63)
        // ────────────────────────────────────────────────
        // Transient runtime state set by MacroActionType.LightbarColor
        // when a macro fires. Held until ExpiresAtUtc, then cleared
        // implicitly by HasActiveMacroLightbarOverride flipping false on
        // the next dispatch. Not persisted — overrides are tied to a
        // specific macro execution, not to the slot's saved config. A color
        // held until the clear also ends with the macro that set it
        // (MacroOverrideHolder), and every color ends with its controller and
        // rests while PadForge does (MacroColorsRest).
        //
        // Priority order in the synthesizer:
        //   1. Game-driven Feature A passthrough — packet-level, separate
        //      dispatcher (DualSensePassthroughDispatcher). Game writes win.
        //   2. Macro-driven override (these fields) — held while UtcNow
        //      < ExpiresAtUtc.
        //   3. AudioLightbarEnabled / animated-mode RGB — existing path.
        //   4. LightbarEnabled base color — existing path.
        //   5. Off — bytes left zero.

        private byte _macroOverrideR;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideR
        {
            get => _macroOverrideR;
            set => SetProperty(ref _macroOverrideR, value);
        }

        private byte _macroOverrideG;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideG
        {
            get => _macroOverrideG;
            set => SetProperty(ref _macroOverrideG, value);
        }

        private byte _macroOverrideB;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideB
        {
            get => _macroOverrideB;
            set => SetProperty(ref _macroOverrideB, value);
        }

        private DateTime _macroOverrideStartUtc = DateTime.MinValue;
        /// <summary>Fire timestamp for the active override. Boundary
        /// for the hold window when <see cref="MacroOverrideHoldEndUtc"/>
        /// > Start.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideStartUtc
        {
            get => _macroOverrideStartUtc;
            set => SetProperty(ref _macroOverrideStartUtc, value);
        }

        private DateTime _macroOverrideHoldEndUtc = DateTime.MinValue;
        /// <summary>Hold-end timestamp. The override stays at full
        /// intensity over [Start, HoldEnd], then fades linearly from 1.0
        /// to 0.0 over [HoldEnd, Expires]. HoldEnd == Start means start
        /// fading immediately; HoldEnd == Expires means cut directly to
        /// off after the hold (no fade).</summary>
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideHoldEndUtc
        {
            get => _macroOverrideHoldEndUtc;
            set => SetProperty(ref _macroOverrideHoldEndUtc, value);
        }

        private DateTime _macroOverrideExpiresAtUtc = DateTime.MinValue;
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideExpiresAtUtc
        {
            get => _macroOverrideExpiresAtUtc;
            set => SetProperty(ref _macroOverrideExpiresAtUtc, value);
        }

        private MacroLightbarHoldMode _macroOverrideHoldMode = MacroLightbarHoldMode.Reactive;
        /// <summary>Reactive (decay-fade) or Sticky (held until cleared).
        /// Reactive computes intensity over the [Start, Expires] window;
        /// Sticky returns full intensity until <see cref="ClearMacroOverride"/>
        /// runs.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public MacroLightbarHoldMode MacroOverrideHoldMode
        {
            get => _macroOverrideHoldMode;
            set => SetProperty(ref _macroOverrideHoldMode, value);
        }

        /// <summary>The macro that holds a Sticky color, or null. Its color
        /// ends when the slot runs that macro no more, since no step clears it
        /// then.</summary>
        internal MacroItem MacroOverrideHolder { get; set; }

        /// <summary>Whether the colors of macros rest behind another program
        /// (<see cref="InputManager.MacroHoldsRest"/>). Set while the engine
        /// runs, and asked only while there is a color.</summary>
        internal static Func<bool> MacroColorsRest;

        /// <summary>True while the macro-driven override is still within
        /// its hold window and does not rest behind another program. Read by
        /// the synthesizer and the animation timer's stop-condition. Cleared
        /// implicitly by the timestamp rolling past for Reactive holds;
        /// explicitly via <see cref="ClearMacroOverride"/> for Sticky
        /// holds.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public bool HasActiveMacroLightbarOverride
            => DateTime.UtcNow < _macroOverrideExpiresAtUtc && MacroColorsRest?.Invoke() != true;

        /// <summary>0..1 intensity scalar for the override RGB. 1.0 for
        /// Sticky holds; for Reactive holds, 1.0 across [Start, HoldEnd]
        /// then a linear ramp from 1.0 to 0.0 across [HoldEnd, Expires].
        /// The synthesizer multiplies the override RGB by this so a
        /// Reactive flash fades smoothly the same way the InputReactive
        /// lightbar mode does. Returns 0 when no override is active.</summary>
        public float ComputeMacroOverrideIntensity()
        {
            if (!HasActiveMacroLightbarOverride) return 0f;
            if (_macroOverrideHoldMode == MacroLightbarHoldMode.Sticky) return 1f;
            DateTime now = DateTime.UtcNow;
            if (now <= _macroOverrideHoldEndUtc) return 1f;
            double fade = (_macroOverrideExpiresAtUtc - _macroOverrideHoldEndUtc).TotalMilliseconds;
            if (fade <= 0) return 0f;
            double fadeElapsed = (now - _macroOverrideHoldEndUtc).TotalMilliseconds;
            return (float)Math.Clamp(1.0 - fadeElapsed / fade, 0.0, 1.0);
        }

        /// <summary>Releases any active override (Sticky or Reactive) so
        /// the synthesizer falls back to the configured Lighting group
        /// state on the next dispatch. Drives the
        /// <see cref="MacroActionType.LightbarColorClear"/> action.</summary>
        public void ClearMacroOverride()
        {
            MacroOverrideHolder = null;
            if (_macroOverrideExpiresAtUtc != DateTime.MinValue)
                MacroOverrideExpiresAtUtc = DateTime.MinValue;
            if (_macroOverrideHoldEndUtc != DateTime.MinValue)
                MacroOverrideHoldEndUtc = DateTime.MinValue;
        }

        /// <summary>The whole override, for a controller that takes another
        /// number and has its settings made anew there. The default value is
        /// no override. The expiry is set last, as a macro sets it.</summary>
        internal (byte R, byte G, byte B, MacroLightbarHoldMode Mode, MacroItem Holder, DateTime Start, DateTime HoldEnd, DateTime Expires) MacroOverride
        {
            get => (MacroOverrideR, MacroOverrideG, MacroOverrideB, MacroOverrideHoldMode, MacroOverrideHolder,
                MacroOverrideStartUtc, MacroOverrideHoldEndUtc, MacroOverrideExpiresAtUtc);
            set => (MacroOverrideR, MacroOverrideG, MacroOverrideB, MacroOverrideHoldMode, MacroOverrideHolder,
                MacroOverrideStartUtc, MacroOverrideHoldEndUtc, MacroOverrideExpiresAtUtc) = value;
        }

        // ────────────────────────────────────────────────
        //  Mic LED mode (DualSense only) — mute LED state on the front edge
        // ────────────────────────────────────────────────

        // Headphone jack hardware volume, 0-100%. Maps onto the DS5
        // output report's VolumeHeadphones byte using Sony's own scePad
        // window (duaLib maps headsetVolume + 64, so the PS5-used range
        // is 0x40..0x7F; the struct comment agrees: "max 0x7f").
        // 0% writes 0x00. Owned by the Audio group card and the
        // HeadphoneVolumeUp/Down macro actions.
        private int _headphoneVolume = 100;

        // Output path (byte 7 bits 4-5). Automatic = never authored.
        private AudioOutputPath _audioOutputPath = AudioOutputPath.Automatic;

        public AudioOutputPath AudioOutputPath
        {
            get => _audioOutputPath;
            set
            {
                if (_audioOutputPath == value) return;
                _audioOutputPath = value;
                OnPropertyChanged(nameof(AudioOutputPath));
            }
        }

        public int HeadphoneVolume
        {
            get => _headphoneVolume;
            set
            {
                int v = Math.Clamp(value, 0, 100);
                if (_headphoneVolume == v) return;
                _headphoneVolume = v;
                OnPropertyChanged(nameof(HeadphoneVolume));
            }
        }

        // DualSense Bluetooth audio buffer length (#314, reported by
        // vlue-c on discussion #311). The packet 0x11 header byte that
        // governs the transport carrying speaker audio, haptics AND
        // microphone capture together, so it is not a speaker-only knob.
        //
        // 48 is the default, which is what the reference ships (DS5Dongle
        // src/config.cpp:100). PadForge sent 255 until #314. vlue-c measured
        // speaker delay across the range on two pads against both personas:
        // ~223 ms at 255, 161 at 128, 110 at 64, 70 at 32, 54 at 16, with
        // frequent dropouts at 16 and none above it. 48 is inside the 32-64
        // band he found practical and is the reference's own default.
        //
        // 16 is the floor because the reference refuses anything lower
        // (DS5Dongle src/config.cpp:99, which clamps to [16,128]).
        private int _ds5AudioBufferLength = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault;

        public int Ds5AudioBufferLength
        {
            get => _ds5AudioBufferLength;
            set
            {
                int v = Math.Clamp(value, 16, 255);
                if (_ds5AudioBufferLength == v) return;
                _ds5AudioBufferLength = v;
                OnPropertyChanged(nameof(Ds5AudioBufferLength));
            }
        }

        private MicLedMode _micLedMode;
        /// <summary>Mic mute LED state. The DS5 firmware exposes three
        /// modes at byte 8 (muteLedControl): Off, Solid, Pulse. There's
        /// no separate brightness — these are the firmware-supported
        /// states.</summary>
        public MicLedMode MicLedMode
        {
            get => _micLedMode;
            set
            {
                if (SetProperty(ref _micLedMode, value))
                    OnPropertyChanged(nameof(IsMicLedFollowDevice));
            }
        }

        private string _micLedFollowDeviceId = string.Empty;
        /// <summary>CoreAudio endpoint id (the same string returned by
        /// MMDevice.ID) the FollowDeviceMute mode polls for mute state.
        /// Empty string means "no device picked yet" — synthesizer falls
        /// back to Off in that case. Persisted as a plain string so
        /// settings round-trip survives endpoint reconnects (Windows
        /// keeps the same id for a given physical device across
        /// unplug / replug cycles).</summary>
        public string MicLedFollowDeviceId
        {
            get => _micLedFollowDeviceId;
            set => SetProperty(ref _micLedFollowDeviceId, value ?? string.Empty);
        }

        /// <summary>Bound to the Mic LED follow-device dropdown's
        /// visibility — only show the picker when the user has picked
        /// FollowDeviceMute as the mic-LED mode.</summary>
        public bool IsMicLedFollowDevice => _micLedMode == MicLedMode.FollowDeviceMute;

        // Backwards-compat shim. Old XML uses bool MicLightOn; we keep
        // the property for round-tripping but route it through MicLedMode.
        // True maps to Solid; False maps to Off. Pulse is opt-in via the
        // new MicLedMode property.
        public bool MicLightOn
        {
            get => _micLedMode != MicLedMode.Off;
            set
            {
                var target = value ? MicLedMode.Solid : MicLedMode.Off;
                if (_micLedMode != target)
                    MicLedMode = target;
            }
        }

        private System.Collections.Generic.List<MicLedDeviceItem> _micLedAvailableDevices;
        /// <summary>List of audio endpoints the mic-LED FollowDeviceMute
        /// dropdown picks from. Lazily populated on first access; the
        /// PadPage's DropDownOpened handler calls
        /// <see cref="RefreshMicLedDevices"/> so the user always sees the
        /// current device list when they open the picker (covers
        /// post-launch unplug / replug).</summary>
        public System.Collections.Generic.List<MicLedDeviceItem> MicLedAvailableDevices
        {
            get
            {
                _micLedAvailableDevices ??= BuildMicLedDeviceList();
                return _micLedAvailableDevices;
            }
        }

        public void RefreshMicLedDevices()
        {
            _micLedAvailableDevices = BuildMicLedDeviceList();
            OnPropertyChanged(nameof(MicLedAvailableDevices));
        }

        private static System.Collections.Generic.List<MicLedDeviceItem> BuildMicLedDeviceList()
        {
            var list = new System.Collections.Generic.List<MicLedDeviceItem>();
            try
            {
                var endpoints = PadForge.Common.Input.AudioMuteService.EnumerateEndpoints();
                foreach (var ep in endpoints)
                {
                    string tag = ep.IsInput ? "[In]" : "[Out]";
                    list.Add(new MicLedDeviceItem(ep.Id, $"{tag} {ep.FriendlyName}"));
                }
            }
            catch
            {
                // Audio stack unavailable — combo just shows empty.
            }
            return list;
        }

        private PlayerLedMode _playerLedMode = PlayerLedMode.PlayerNumber;
        /// <summary>Bottom-row player indicator LEDs (1-5 small white
        /// LEDs below the touchpad). PlayerNumber (default, #191) = the
        /// pattern for the virtual controller's number; Off = all dark
        /// (the stealth choice); PlayerN = a fixed pattern; All = every
        /// LED lit.
        /// Bit pattern at byte 43 per dualsense-tester:
        /// Off=0x00, P1=0x04, P2=0x0A, P3=0x15, P4=0x1B, All=0x1F.</summary>
        public PlayerLedMode PlayerLedMode
        {
            get => _playerLedMode;
            set => SetProperty(ref _playerLedMode, value);
        }

        private PlayerLedBrightness _playerLedBrightness = PlayerLedBrightness.High;
        /// <summary>Brightness of the player indicator LEDs at byte 42.
        /// Firmware values: 0=High, 1=Medium, 2=Low. Doesn't affect
        /// the lightbar (lightbar brightness is implicit in RGB).</summary>
        public PlayerLedBrightness PlayerLedBrightness
        {
            get => _playerLedBrightness;
            set => SetProperty(ref _playerLedBrightness, value);
        }

        private GuideLedMode _guideLedMode = GuideLedMode.DeviceDefault;
        /// <summary>Guide/Home button LED handling (discussion #209,
        /// Switch home LED #226). DeviceDefault never writes, leaving the
        /// firmware's own brightness untouched. Fixed holds
        /// <see cref="GuideLedBrightness"/>. Battery re-maps the device's
        /// battery percent to brightness on a slow cadence, floored at 10
        /// so a low battery stays visible. Xbox One and later pads take
        /// the GIP LED command over the \\.\XboxGIP interface (USB only,
        /// XboxGipGuideLedWriter). The 2015 Steam Controller takes SDL's
        /// process-global home-LED hint (SteamHomeLedSetter). Switch Pro
        /// Controllers, right Joy-Cons, the combined pair, and the
        /// charging grip take per-device SDL_SetJoystickLED
        /// (SwitchHomeLedSetter).</summary>
        public GuideLedMode GuideLedMode
        {
            get => _guideLedMode;
            set
            {
                if (SetProperty(ref _guideLedMode, value))
                    OnPropertyChanged(nameof(IsGuideLedFixed));
            }
        }

        /// <summary>True when <see cref="GuideLedMode"/> is Fixed. Gates
        /// the brightness slider row in the Lighting group.</summary>
        [XmlIgnore]
        public bool IsGuideLedFixed => _guideLedMode == GuideLedMode.Fixed;

        private int _guideLedBrightness = 100;
        /// <summary>Fixed-mode Guide LED brightness percent, 0 (off) to
        /// 100 (full). The writers scale it onto each device's own range
        /// (0-47 for GIP per MS-GIPUSB, 0..1 for the SDL hint, a 4-bit
        /// subcommand 0x38 intensity for the Switch home LED).</summary>
        public int GuideLedBrightness
        {
            get => _guideLedBrightness;
            set => SetProperty(ref _guideLedBrightness, Math.Clamp(value, 0, 100));
        }

        // ────────────────────────────────────────────────
        //  Lightbar — unified mode picker. Replaces the old separate
        //  LightbarEnabled and AudioLightbarEnabled toggles. The legacy
        //  bools still exist below for XML round-trip and migration on
        //  load (SettingsService.ApplyDeviceSlotConfigs maps them into
        //  LightbarMode if LightbarMode is at its default).
        // ────────────────────────────────────────────────

        private LightbarMode _lightbarMode = LightbarMode.PlayerNumber;
        /// <summary>Active lightbar BASE effect. PlayerNumber (default,
        /// #191) idles on the Sony player color for the virtual
        /// controller's number and lets a game's write persist for the
        /// session. Off is a deliberate hard-off that paints black every
        /// dispatch (the stealth choice). Animated modes (Breathing /
        /// Rainbow / ColorCycle / Audio*) run on the dispatcher's
        /// periodic timer. The InputReactive* values still live in the
        /// enum for XML round-trip but are migrated on load to
        /// <see cref="InputReactiveMode"/>; see SettingsService's
        /// ApplyDeviceSlotConfigData.</summary>
        public LightbarMode LightbarMode
        {
            get => _lightbarMode;
            set
            {
                if (SetProperty(ref _lightbarMode, value))
                {
                    OnPropertyChanged(nameof(ShowPaletteForBase));
                    OnPropertyChanged(nameof(ShowPaletteForOverlay));
                }
            }
        }

        private InputReactiveMode _inputReactiveMode = InputReactiveMode.Off;
        /// <summary>Active input-reactive OVERLAY effect. Layered on
        /// top of <see cref="LightbarMode"/> — when a button press
        /// pulses, this overlay's color blends over the base color by
        /// the pulse intensity (full override at intensity 1.0, fades
        /// back to base as intensity decays to 0). Macro lightbar
        /// overrides still beat both. Off means no overlay.</summary>
        public InputReactiveMode InputReactiveMode
        {
            get => _inputReactiveMode;
            set
            {
                if (SetProperty(ref _inputReactiveMode, value))
                {
                    OnPropertyChanged(nameof(IsInputReactiveActive));
                    OnPropertyChanged(nameof(ShowPaletteForBase));
                    OnPropertyChanged(nameof(ShowPaletteForOverlay));
                    OnPropertyChanged(nameof(IsInputReactiveFixed));
                }
            }
        }

        /// <summary>True when the input-reactive overlay is enabled
        /// (any non-Off variant). UI binds Hold / Decay slider
        /// visibility to this.</summary>
        public bool IsInputReactiveActive => _inputReactiveMode != InputReactiveMode.Off;

        /// <summary>True when the palette editor is owned by the
        /// LightbarMode = ColorCycle base mode. Drives the palette
        /// instance that lives under the LightbarMode dropdown so its
        /// settings sit directly below the dropdown that revealed them.</summary>
        public bool ShowPaletteForBase =>
            _lightbarMode == LightbarMode.ColorCycle;

        /// <summary>True when the palette editor is owned by the
        /// InputReactive = Cycle overlay AND ColorCycle isn't the base
        /// (so the palette never renders twice). Drives the palette
        /// instance that lives under the InputReactive dropdown so a
        /// user picking Cycle there gets the editor next to the dropdown
        /// they just used.</summary>
        public bool ShowPaletteForOverlay =>
            _inputReactiveMode == InputReactiveMode.Cycle
            // The "AND ColorCycle isn't the base" half of this property's own
            // doc was never implemented, so base=ColorCycle + overlay=Cycle
            // rendered the palette editor TWICE, once above the InputReactive
            // dropdown and once below it, both bound to the same colors. Three
            // comments (here and at PadPage.xaml:8142) asserted the exclusion
            // that this line now actually performs (round 34).
            ;
            // The base-is-cycle exclusion belonged to the era when both modes
            // stepped ONE collection, where a second editor was a duplicate view
            // of the same colors. They own separate collections now, so the
            // exclusion hid the overlay's OWN palette whenever the base was also
            // a cycle, while the dispatcher kept stepping it. Two editors on
            // screen is the correct rendering of two palettes.

        /// <summary>True when the input-reactive overlay is the
        /// Fixed variant — the color picker for the per-press flash
        /// color shows in this case (separate from the base
        /// LightbarRed/Green/Blue used by Static / Breathing).</summary>
        public bool IsInputReactiveFixed =>
            _inputReactiveMode == InputReactiveMode.Fixed;

        // Per-press flash color used by InputReactiveMode.Fixed. Kept
        // separate from LightbarRed/Green/Blue so users can layer
        // (e.g. Static blue base + white reactive flash on press).
        // Defaults to white so a new Fixed selection produces a
        // visible flash without the user immediately reaching for
        // the picker.
        private byte _inputReactiveR = 0xFF;
        public byte InputReactiveR
        {
            get => _inputReactiveR;
            set => SetProperty(ref _inputReactiveR, value);
        }

        private byte _inputReactiveG = 0xFF;
        public byte InputReactiveG
        {
            get => _inputReactiveG;
            set => SetProperty(ref _inputReactiveG, value);
        }

        private byte _inputReactiveB = 0xFF;
        public byte InputReactiveB
        {
            get => _inputReactiveB;
            set => SetProperty(ref _inputReactiveB, value);
        }

        private int _lightbarPeriodMs = 3000;
        /// <summary>Animation period in milliseconds for time-based modes:
        /// one full Breathing fade-in/out cycle, one full Rainbow hue
        /// rotation, one full ColorCycle palette traversal, and the hue
        /// rotation speed for AudioPulseRainbow. Clamped 250..10000.</summary>
        public int LightbarPeriodMs
        {
            get => _lightbarPeriodMs;
            set => SetProperty(ref _lightbarPeriodMs, Math.Clamp(value, 250, 10000));
        }

        private bool _lightbarColorCycleSmooth = true;
        /// <summary>ColorCycle interpolation: true blends linearly between
        /// adjacent palette entries, false hops instantly at each step.</summary>
        public bool LightbarColorCycleSmooth
        {
            get => _lightbarColorCycleSmooth;
            set => SetProperty(ref _lightbarColorCycleSmooth, value);
        }

        private bool _peripheralLightingEnabled;
        /// <summary>Whether this virtual controller lights a mouse or
        /// keyboard whose own software sets its lighting (#494). Off by
        /// default, so assigning a keyboard for its keys never repaints it.
        /// The vendor lighting rows ignore it, since lighting is all they
        /// carry.</summary>
        public bool PeripheralLightingEnabled
        {
            get => _peripheralLightingEnabled;
            set
            {
                if (_peripheralLightingEnabled == value) return;
                // The pair first: the change notice runs a dispatcher pass,
                // which reads it.
                PublishPeripheralClaim(value, _peripheralClaimLevel);
                SetProperty(ref _peripheralLightingEnabled, value);
            }
        }

        private PeripheralClaimLevel _peripheralClaimLevel = PeripheralClaimLevel.Colors;
        /// <summary>How firmly this virtual controller may hold the device's
        /// lighting while it lights it (#494), the Lighting group's Lighting
        /// Hold. It qualifies <see cref="PeripheralLightingEnabled"/> for
        /// the same (slot, device) pair and starts at the lowest hold, so a
        /// device is asked for nothing but its colors until its own group
        /// says more. Only a device that offers a hold shows the choice,
        /// and a backend holds a device at no more than it offers. A vendor
        /// row and a unit row have no such choice and ask for colors alone.
        /// A value the enum does not name leaves the property as it was:
        /// the clipboard carries the number, and a number with no name
        /// would go out as a level nobody chose and fail the next save,
        /// which writes the name.</summary>
        public PeripheralClaimLevel PeripheralClaimLevel
        {
            get => _peripheralClaimLevel;
            set
            {
                if (!Enum.IsDefined(value) || _peripheralClaimLevel == value) return;
                PublishPeripheralClaim(_peripheralLightingEnabled, value);
                SetProperty(ref _peripheralClaimLevel, value);
            }
        }

        private string _keyLighting = string.Empty;
        private PadForge.Common.Input.Peripherals.KeyLightingSettings _keyLightingParsed =
            PadForge.Common.Input.Peripherals.KeyLightingSettings.Empty;

        /// <summary>This device's light colors on this virtual controller,
        /// per shift layer (#557), the Lighting group's Key Colors or Zone
        /// Colors card, in the text form
        /// <see cref="PadForge.Common.Input.Peripherals.KeyLightingSettings"/>
        /// reads and writes. A set value is read and written back, so equal
        /// colors always save as equal text, and a part the reader does not
        /// know is dropped.</summary>
        public string KeyLighting
        {
            get => _keyLighting;
            set
            {
                var parsed = PadForge.Common.Input.Peripherals.KeyLightingSettings.Parse(value);
                string text = parsed.Format();
                if (string.Equals(_keyLighting, text, StringComparison.Ordinal)) return;
                // The parsed form first: the change notice runs a dispatcher
                // pass, which reads it.
                System.Threading.Volatile.Write(ref _keyLightingParsed, parsed);
                SetProperty(ref _keyLighting, text);
            }
        }

        /// <summary>The colors <see cref="KeyLighting"/> holds, whole, for
        /// the dispatcher's thread.</summary>
        internal PadForge.Common.Input.Peripherals.KeyLightingSettings KeyLightingParsed
            => System.Threading.Volatile.Read(ref _keyLightingParsed);

        private string _ledStripCounts = string.Empty;
        private IReadOnlyList<int> _ledStripCountsParsed = PadForge.Common.Input.Peripherals.StripCounts.None;

        /// <summary>How many LEDs each strip of this device has (#557), the
        /// Lighting group's LED Strips card, in the text form
        /// <see cref="PadForge.Common.Input.Peripherals.StripCounts"/> reads and
        /// writes. Empty for a device whose strips no count was set for.</summary>
        public string LedStripCounts
        {
            get => _ledStripCounts;
            set
            {
                var parsed = PadForge.Common.Input.Peripherals.StripCounts.Parse(value);
                string text = PadForge.Common.Input.Peripherals.StripCounts.Format(parsed);
                if (string.Equals(_ledStripCounts, text, StringComparison.Ordinal)) return;
                // The parsed form first: the change notice runs a dispatcher
                // pass, which reads it.
                System.Threading.Volatile.Write(ref _ledStripCountsParsed, parsed);
                SetProperty(ref _ledStripCounts, text);
            }
        }

        /// <summary>The counts <see cref="LedStripCounts"/> holds, whole, for
        /// the dispatcher's thread.</summary>
        internal IReadOnlyList<int> LedStripCountsParsed
            => System.Threading.Volatile.Read(ref _ledStripCountsParsed);

        /// <summary>Sets the count of strip <paramref name="number"/>, from 1.</summary>
        internal void SetLedStripCount(int number, int count)
            => LedStripCounts = PadForge.Common.Input.Peripherals.StripCounts.Format(
                PadForge.Common.Input.Peripherals.StripCounts.With(LedStripCountsParsed, number, count));

        // Bit 8 the switch, the low byte the hold. One field, so a reader
        // on another thread never pairs the switch of one moment with the
        // hold of the next.
        private int _peripheralClaim = (int)PeripheralClaimLevel.Colors;

        private void PublishPeripheralClaim(bool enabled, PeripheralClaimLevel level)
            => System.Threading.Volatile.Write(ref _peripheralClaim, (enabled ? 0x100 : 0) | ((int)level & 0xFF));

        /// <summary>The Control This Device's Lighting switch and the
        /// Lighting Hold as they stood together, in one read. The
        /// dispatcher's pass can run on its timer's thread while a load
        /// writes the two one after the other on the UI thread, in the
        /// order that keeps every pair in between a safe one. True when the
        /// switch is on.</summary>
        internal bool PeripheralLightingClaim(out PeripheralClaimLevel level)
        {
            int pair = System.Threading.Volatile.Read(ref _peripheralClaim);
            level = (PeripheralClaimLevel)(pair & 0xFF);
            return (pair & 0x100) != 0;
        }

        private int _lightbarRainbowBrightness = 100;
        /// <summary>Rainbow mode brightness, 0..100. The base Rainbow effect
        /// runs at full HSV value (V=1.0) which the firmware renders as
        /// peak brightness — fine for showcasing the lightbar but visually
        /// loud at night / desk distance. This scales the final RGB output
        /// linearly so the user can dim Rainbow without affecting other
        /// modes' colors. Static / Breathing / AudioPulse already let the
        /// user pick a darker base RGB; Rainbow has hardcoded saturation
        /// and hue progression so it's the one mode that needs an explicit
        /// brightness control.</summary>
        public int LightbarRainbowBrightness
        {
            get => _lightbarRainbowBrightness;
            set => SetProperty(ref _lightbarRainbowBrightness, Math.Clamp(value, 0, 100));
        }

        // Screen Color (#559): which part of which display, and what to do
        // with its colors.
        private string _screenColorDisplay = string.Empty;
        /// <summary>The GDI name of the display Screen Color reads, or empty
        /// for the primary display. A name no longer attached reads the
        /// primary.</summary>
        public string ScreenColorDisplay
        {
            get => _screenColorDisplay;
            set => SetProperty(ref _screenColorDisplay, value ?? string.Empty);
        }

        private ScreenColorArea _screenColorArea = ScreenColorArea.WholeScreen;
        public ScreenColorArea ScreenColorArea
        {
            get => _screenColorArea;
            set => SetProperty(ref _screenColorArea, value);
        }

        private int _screenColorLeft = 25;
        public int ScreenColorLeft
        {
            get => _screenColorLeft;
            set => SetProperty(ref _screenColorLeft, Math.Clamp(value, 0, 99));
        }

        private int _screenColorTop = 25;
        public int ScreenColorTop
        {
            get => _screenColorTop;
            set => SetProperty(ref _screenColorTop, Math.Clamp(value, 0, 99));
        }

        private int _screenColorWidth = 50;
        public int ScreenColorWidth
        {
            get => _screenColorWidth;
            set => SetProperty(ref _screenColorWidth, Math.Clamp(value, 1, 100));
        }

        private int _screenColorHeight = 50;
        public int ScreenColorHeight
        {
            get => _screenColorHeight;
            set => SetProperty(ref _screenColorHeight, Math.Clamp(value, 1, 100));
        }

        private ScreenColorMethod _screenColorMethod = ScreenColorMethod.MostCommon;
        public ScreenColorMethod ScreenColorMethod
        {
            get => _screenColorMethod;
            set => SetProperty(ref _screenColorMethod, value);
        }

        private int _screenColorSaturation = 100;
        public int ScreenColorSaturation
        {
            get => _screenColorSaturation;
            set => SetProperty(ref _screenColorSaturation, Math.Clamp(value, 0, 200));
        }

        private int _screenColorBrightness = 100;
        public int ScreenColorBrightness
        {
            get => _screenColorBrightness;
            set => SetProperty(ref _screenColorBrightness, Math.Clamp(value, 0, 100));
        }

        private int _screenColorSmoothing = 30;
        public int ScreenColorSmoothing
        {
            get => _screenColorSmoothing;
            set => SetProperty(ref _screenColorSmoothing, Math.Clamp(value, 0, 100));
        }

        private bool _screenColorSpread = true;
        /// <summary>On a device with more than one light, each light shows its
        /// own spot of the area. Off, the device shows one color.</summary>
        public bool ScreenColorSpread
        {
            get => _screenColorSpread;
            set => SetProperty(ref _screenColorSpread, value);
        }

        private int _gameColorHoldSeconds = GameColorHold.DefaultSeconds;
        /// <summary>How long the device keeps a game's color and player lights
        /// at Player Number, counted from the game's last output, in seconds.
        /// <see cref="GameColorHold.UntilGameCloses"/> keeps them until the
        /// game closes.</summary>
        public int GameColorHoldSeconds
        {
            get => _gameColorHoldSeconds;
            set => SetProperty(ref _gameColorHoldSeconds, GameColorHold.Snap(value));
        }

        // Battery-mode endpoint colors. Defaults to red @ 0% → green @ 100%
        // matching the canonical "low fuel = red, full = green" convention.
        // The synthesizer linearly interpolates between Low and High using
        // the current per-device battery percent.
        private byte _lightbarBatteryLowR  = 0xFF;
        public byte LightbarBatteryLowR  { get => _lightbarBatteryLowR;  set => SetProperty(ref _lightbarBatteryLowR,  value); }
        private byte _lightbarBatteryLowG;
        public byte LightbarBatteryLowG  { get => _lightbarBatteryLowG;  set => SetProperty(ref _lightbarBatteryLowG,  value); }
        private byte _lightbarBatteryLowB;
        public byte LightbarBatteryLowB  { get => _lightbarBatteryLowB;  set => SetProperty(ref _lightbarBatteryLowB,  value); }

        private byte _lightbarBatteryHighR;
        public byte LightbarBatteryHighR { get => _lightbarBatteryHighR; set => SetProperty(ref _lightbarBatteryHighR, value); }
        private byte _lightbarBatteryHighG = 0xFF;
        public byte LightbarBatteryHighG { get => _lightbarBatteryHighG; set => SetProperty(ref _lightbarBatteryHighG, value); }
        private byte _lightbarBatteryHighB;
        public byte LightbarBatteryHighB { get => _lightbarBatteryHighB; set => SetProperty(ref _lightbarBatteryHighB, value); }

        // Variable-length palette shared by ColorCycle and InputReactive
        // modes. Defaults to four primaries (red, green, blue, yellow);
        // user can add or remove entries from the Lighting group. Synth
        // iterates with idx % Count so any size from 1..N works.
        //
        // Threading: the collection is changed on the UI thread (palette
        // commands, settings load) and read on the lighting timer thread
        // (Ds5EffectSynthesizer's Color Cycle color) and the engine thread (a
        // macro's palette step). ObservableCollection<T> is not thread-safe, so
        // those reads go through SnapshotLightbarPalette(), the copy each
        // finished change publishes, and never take the lock. A lighting pass
        // reads the palette while it holds the device lock, and a change's
        // notice starts a pass that takes the device lock. A read that waited
        // on this lock while a change held it and waited on the device lock
        // stopped both threads for good. So the writers change the list under
        // the lock and announce the change after letting go of it: nothing
        // waits on another lock while holding this one.
        private readonly object _lightbarPaletteLock = new();
        private ObservableCollection<LightbarPaletteEntry> _lightbarPalette
            = new ObservableCollection<LightbarPaletteEntry>
            {
                new LightbarPaletteEntry(0xFF, 0x00, 0x00),
                new LightbarPaletteEntry(0x00, 0xFF, 0x00),
                new LightbarPaletteEntry(0x00, 0x00, 0xFF),
                new LightbarPaletteEntry(0xFF, 0xFF, 0x00),
            };
        // The palette as its last finished change left it. The entries are the
        // live ones, so a color edit shows in the next read without a republish.
        private volatile LightbarPaletteEntry[] _lightbarPaletteCopy;
        // Set while ChangeLightbarPalette runs a change under the lock. The
        // collection handler then only notes the change, and the writer
        // publishes and announces it once the change is whole.
        private bool _lightbarPaletteChanging, _lightbarPaletteChanged;
        public ObservableCollection<LightbarPaletteEntry> LightbarPalette
        {
            get => _lightbarPalette;
            set
            {
                var v = value ?? new ObservableCollection<LightbarPaletteEntry>();
                if (_lightbarPalette == v) return;
                lock (_lightbarPaletteLock)
                {
                    UnhookPalette(_lightbarPalette);
                    _lightbarPalette = v;
                    HookPalette(_lightbarPalette);
                    _lightbarPaletteCopy = v.ToArray();
                }
                OnPropertyChanged(nameof(LightbarPalette));
            }
        }

        /// <summary>The palette as its last finished change left it. Readers on
        /// other threads call this instead of touching <see cref="LightbarPalette"/>.
        /// It takes no lock, so a lighting pass that holds the device lock never
        /// waits on a palette change. Every caller shares the array: read it,
        /// never write into it.</summary>
        public LightbarPaletteEntry[] SnapshotLightbarPalette() => _lightbarPaletteCopy;

        /// <summary>Replaces the palette's entries in one change. Settings load
        /// drives this when restoring a saved config.</summary>
        public void ReplaceLightbarPalette(IEnumerable<LightbarPaletteEntry> entries)
            => ChangeLightbarPalette(palette =>
            {
                palette.Clear();
                if (entries != null)
                    foreach (var e in entries)
                        palette.Add(e);
            });

        /// <summary>Runs one change to the palette under the lock, publishes the
        /// finished copy, and announces it after letting go of the lock, so the
        /// pass the notice starts reads the whole change.</summary>
        private void ChangeLightbarPalette(Action<ObservableCollection<LightbarPaletteEntry>> change)
        {
            bool changed;
            lock (_lightbarPaletteLock)
            {
                _lightbarPaletteChanging = true;
                _lightbarPaletteChanged = false;
                try { change(_lightbarPalette); }
                finally
                {
                    _lightbarPaletteChanging = false;
                    changed = _lightbarPaletteChanged;
                    if (changed) _lightbarPaletteCopy = _lightbarPalette.ToArray();
                }
            }
            if (changed) OnPropertyChanged(nameof(LightbarPalette));
        }

        /// <summary>A change inside ChangeLightbarPalette waits for the writer to
        /// announce it. One made on the collection by anything else is
        /// published and announced here.</summary>
        private void NoteLightbarPaletteChange()
        {
            if (_lightbarPaletteChanging) { _lightbarPaletteChanged = true; return; }
            _lightbarPaletteCopy = _lightbarPalette.ToArray();
            OnPropertyChanged(nameof(LightbarPalette));
        }

        public RelayCommand AddPaletteColorCommand =>
            _addPalette ??= new RelayCommand(() => ChangeLightbarPalette(palette =>
            {
                // Roll a fresh hue distinct from the last entry. Keeps the
                // newly added swatch visually different from the one above
                // so the user can immediately see it landed.
                byte r = 0xFF, g = 0xFF, b = 0xFF;
                if (palette.Count > 0)
                {
                    var last = palette[palette.Count - 1];
                    if (last.R == 0xFF && last.G == 0x00 && last.B == 0x00) { r = 0x00; g = 0xFF; b = 0x00; }
                    else if (last.R == 0x00 && last.G == 0xFF && last.B == 0x00) { r = 0x00; g = 0x00; b = 0xFF; }
                    else if (last.R == 0x00 && last.G == 0x00 && last.B == 0xFF) { r = 0xFF; g = 0xFF; b = 0x00; }
                    else { r = 0xFF; g = 0x00; b = 0x00; }
                }
                palette.Add(new LightbarPaletteEntry(r, g, b));
            }));
        private RelayCommand _addPalette;

        public RelayCommand<LightbarPaletteEntry> RemovePaletteColorCommand =>
            _removePalette ??= new RelayCommand<LightbarPaletteEntry>(entry =>
            {
                if (entry == null) return;
                ChangeLightbarPalette(palette =>
                {
                    if (palette.Count > 1) palette.Remove(entry); // never let it go empty
                });
            });
        private RelayCommand<LightbarPaletteEntry> _removePalette;

        // ── InputReactive = Cycle palette — SEPARATE from the ColorCycle palette above. ──
        // The base ColorCycle effect and the InputReactive Cycle overlay each step their own
        // palette. They were briefly wired to the one collection above, so editing one changed
        // the other; that was never intended. Same threading contract: other threads read
        // SnapshotLightbarInputReactivePalette(), the copy each finished change publishes,
        // and the writers announce a change after letting go of the lock.
        private readonly object _lightbarInputReactivePaletteLock = new();
        private ObservableCollection<LightbarPaletteEntry> _lightbarInputReactivePalette
            = new ObservableCollection<LightbarPaletteEntry>
            {
                new LightbarPaletteEntry(0xFF, 0x00, 0x00),
                new LightbarPaletteEntry(0x00, 0xFF, 0x00),
                new LightbarPaletteEntry(0x00, 0x00, 0xFF),
                new LightbarPaletteEntry(0xFF, 0xFF, 0x00),
            };
        private volatile LightbarPaletteEntry[] _lightbarInputReactivePaletteCopy;
        private bool _inputReactivePaletteChanging, _inputReactivePaletteChanged;
        public ObservableCollection<LightbarPaletteEntry> LightbarInputReactivePalette
        {
            get => _lightbarInputReactivePalette;
            set
            {
                var v = value ?? new ObservableCollection<LightbarPaletteEntry>();
                if (_lightbarInputReactivePalette == v) return;
                lock (_lightbarInputReactivePaletteLock)
                {
                    UnhookInputReactivePalette(_lightbarInputReactivePalette);
                    _lightbarInputReactivePalette = v;
                    HookInputReactivePalette(_lightbarInputReactivePalette);
                    _lightbarInputReactivePaletteCopy = v.ToArray();
                }
                OnPropertyChanged(nameof(LightbarInputReactivePalette));
            }
        }

        /// <summary>The twin of <see cref="SnapshotLightbarPalette"/>: no lock,
        /// and every caller shares the array.</summary>
        public LightbarPaletteEntry[] SnapshotLightbarInputReactivePalette() => _lightbarInputReactivePaletteCopy;

        public void ReplaceLightbarInputReactivePalette(IEnumerable<LightbarPaletteEntry> entries)
            => ChangeInputReactivePalette(palette =>
            {
                palette.Clear();
                if (entries != null)
                    foreach (var e in entries) palette.Add(e);
            });

        /// <summary>The twin of <see cref="ChangeLightbarPalette"/>.</summary>
        private void ChangeInputReactivePalette(Action<ObservableCollection<LightbarPaletteEntry>> change)
        {
            bool changed;
            lock (_lightbarInputReactivePaletteLock)
            {
                _inputReactivePaletteChanging = true;
                _inputReactivePaletteChanged = false;
                try { change(_lightbarInputReactivePalette); }
                finally
                {
                    _inputReactivePaletteChanging = false;
                    changed = _inputReactivePaletteChanged;
                    if (changed) _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
                }
            }
            if (changed) OnPropertyChanged(nameof(LightbarInputReactivePalette));
        }

        /// <summary>The twin of <see cref="NoteLightbarPaletteChange"/>.</summary>
        private void NoteInputReactivePaletteChange()
        {
            if (_inputReactivePaletteChanging) { _inputReactivePaletteChanged = true; return; }
            _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
            OnPropertyChanged(nameof(LightbarInputReactivePalette));
        }

        // Subscribed entries tracked explicitly because Clear() raises
        // Reset with no OldItems, which would otherwise skip the per-entry
        // unsubscribes (same idiom as MappingItem's _extraSourcesHooked).
        private readonly List<LightbarPaletteEntry> _paletteEntriesHooked = new();

        private void HookInputReactivePalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged += OnInputReactivePaletteCollectionChanged;
            foreach (var entry in coll)
                if (entry != null)
                {
                    entry.PropertyChanged += OnInputReactivePaletteEntryChanged;
                    _paletteEntriesHooked.Add(entry);
                }
        }
        private void UnhookInputReactivePalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged -= OnInputReactivePaletteCollectionChanged;
            foreach (var hooked in _paletteEntriesHooked)
                hooked.PropertyChanged -= OnInputReactivePaletteEntryChanged;
            _paletteEntriesHooked.Clear();
        }
        private void OnInputReactivePaletteCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                foreach (var hooked in _paletteEntriesHooked)
                    hooked.PropertyChanged -= OnInputReactivePaletteEntryChanged;
                _paletteEntriesHooked.Clear();
                if (sender is ObservableCollection<LightbarPaletteEntry> coll)
                    foreach (var entry in coll)
                        if (entry != null)
                        {
                            entry.PropertyChanged += OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Add(entry);
                        }
            }
            else
            {
                if (e.OldItems != null)
                    foreach (LightbarPaletteEntry old in e.OldItems)
                        if (old != null)
                        {
                            old.PropertyChanged -= OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Remove(old);
                        }
                if (e.NewItems != null)
                    foreach (LightbarPaletteEntry add in e.NewItems)
                        if (add != null)
                        {
                            add.PropertyChanged += OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Add(add);
                        }
            }
            NoteInputReactivePaletteChange();
        }
        private void OnInputReactivePaletteEntryChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            => OnPropertyChanged(nameof(LightbarInputReactivePalette));

        public RelayCommand AddInputReactivePaletteColorCommand =>
            _addInputReactivePalette ??= new RelayCommand(() => ChangeInputReactivePalette(palette =>
            {
                byte r = 0xFF, g = 0xFF, b = 0xFF;
                if (palette.Count > 0)
                {
                    var last = palette[palette.Count - 1];
                    if (last.R == 0xFF && last.G == 0x00 && last.B == 0x00) { r = 0x00; g = 0xFF; b = 0x00; }
                    else if (last.R == 0x00 && last.G == 0xFF && last.B == 0x00) { r = 0x00; g = 0x00; b = 0xFF; }
                    else if (last.R == 0x00 && last.G == 0x00 && last.B == 0xFF) { r = 0xFF; g = 0xFF; b = 0x00; }
                    else { r = 0xFF; g = 0x00; b = 0x00; }
                }
                palette.Add(new LightbarPaletteEntry(r, g, b));
            }));
        private RelayCommand _addInputReactivePalette;

        public RelayCommand<LightbarPaletteEntry> RemoveInputReactivePaletteColorCommand =>
            _removeInputReactivePalette ??= new RelayCommand<LightbarPaletteEntry>(entry =>
            {
                if (entry == null) return;
                ChangeInputReactivePalette(palette =>
                {
                    if (palette.Count > 1) palette.Remove(entry); // never let it go empty
                });
            });
        private RelayCommand<LightbarPaletteEntry> _removeInputReactivePalette;

        public RelayCommand ResetInputReactivePaletteCommand =>
            _resetInputReactivePalette ??= new RelayCommand(() => ChangeInputReactivePalette(palette =>
            {
                palette.Clear();
                palette.Add(new LightbarPaletteEntry(0xFF, 0x00, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0xFF, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0x00, 0xFF));
                palette.Add(new LightbarPaletteEntry(0xFF, 0xFF, 0x00));
            }));
        private RelayCommand _resetInputReactivePalette;

        private int _lightbarInputHoldMs;
        /// <summary>Hold time for InputReactive pulses, in milliseconds.
        /// A button press flashes the chosen color at full intensity for
        /// this long before the fade starts. Set to 0 (default) for an
        /// immediate fade out — matches the v3.1.0 behavior.</summary>
        public int LightbarInputHoldMs
        {
            get => _lightbarInputHoldMs;
            set => SetProperty(ref _lightbarInputHoldMs, Math.Clamp(value, 0, 5000));
        }

        private int _lightbarInputDecayMs = 600;
        /// <summary>Fade-out duration for InputReactive pulses (after the
        /// hold period elapses), in milliseconds. Set to 0 for a hard
        /// cutoff — useful with a non-zero <see cref="LightbarInputHoldMs"/>
        /// to produce a clean on/off blink. The pre-v3.1.1 single-decay
        /// behavior is recovered by Hold=0, Decay=600 (the default).</summary>
        public int LightbarInputDecayMs
        {
            get => _lightbarInputDecayMs;
            set => SetProperty(ref _lightbarInputDecayMs, Math.Clamp(value, 0, 5000));
        }

        // ────────────────────────────────────────────────
        //  Master enable for Feature B (user-configured effects)
        // ────────────────────────────────────────────────

        // ────────────────────────────────────────────────
        //  Audio-to-lightbar (DSY-style) — modulates the user's
        //  configured lightbar color by the system audio peak. Taps
        //  AudioBassDetector pre-filter so the lightbar follows the
        //  full audio spectrum, independent of the bass-cutoff setting
        //  the audio-rumble feature uses.
        // ────────────────────────────────────────────────

        private bool _audioLightbarEnabled;
        /// <summary>When true, the lightbar RGB is multiplied by the
        /// system audio peak each tick — pulsing the user's chosen
        /// color with whatever is playing through the default render
        /// device. When the user has both <c>LightbarEnabled</c> and
        /// this on, this wins; the static color is the "max" point of
        /// the modulation.</summary>
        public bool AudioLightbarEnabled
        {
            get => _audioLightbarEnabled;
            set => SetProperty(ref _audioLightbarEnabled, value);
        }

        private double _audioLightbarSensitivity = 4.0;
        /// <summary>Pre-clamp gain applied to the audio peak before it
        /// modulates the lightbar. Same range/default as the audio-rumble
        /// sensitivity so the two controls feel consistent.</summary>
        public double AudioLightbarSensitivity
        {
            get => _audioLightbarSensitivity;
            set => SetProperty(ref _audioLightbarSensitivity, Math.Clamp(value, 1.0, 20.0));
        }

        private AudioLightbarMode _audioLightbarMode = AudioLightbarMode.Pulse;
        /// <summary>Which audio-to-lightbar behavior to use.
        /// <para>Pulse — DSY-style: multiply the user's static base
        /// color by the audio peak each tick. Black at silence, full
        /// color at peak.</para>
        /// <para>Thresholds — issue #55 primary request: pick from
        /// three colors based on which audio band the peak falls into
        /// (quiet / medium / loud). Use case is FPS games where the
        /// lightbar shifts green→yellow→red as ambient noise rises.</para>
        /// </summary>
        public AudioLightbarMode AudioLightbarMode
        {
            get => _audioLightbarMode;
            set => SetProperty(ref _audioLightbarMode, value);
        }

        // Threshold-mode color triplets. Defaults map the FPS use case
        // from the issue: green when quiet, yellow when audio rises,
        // red on loud transients.
        private byte _audioLowR;
        public byte AudioLowR { get => _audioLowR; set => SetProperty(ref _audioLowR, value); }
        private byte _audioLowG = 0xFF;
        public byte AudioLowG { get => _audioLowG; set => SetProperty(ref _audioLowG, value); }
        private byte _audioLowB;
        public byte AudioLowB { get => _audioLowB; set => SetProperty(ref _audioLowB, value); }

        private byte _audioMidR = 0xFF;
        public byte AudioMidR { get => _audioMidR; set => SetProperty(ref _audioMidR, value); }
        private byte _audioMidG = 0xFF;
        public byte AudioMidG { get => _audioMidG; set => SetProperty(ref _audioMidG, value); }
        private byte _audioMidB;
        public byte AudioMidB { get => _audioMidB; set => SetProperty(ref _audioMidB, value); }

        private byte _audioHighR = 0xFF;
        public byte AudioHighR { get => _audioHighR; set => SetProperty(ref _audioHighR, value); }
        private byte _audioHighG;
        public byte AudioHighG { get => _audioHighG; set => SetProperty(ref _audioHighG, value); }
        private byte _audioHighB;
        public byte AudioHighB { get => _audioHighB; set => SetProperty(ref _audioHighB, value); }

        private double _audioLowToMidPercent = 33;
        /// <summary>Audio peak (post-sensitivity) percentage at which
        /// the lightbar transitions from the Low color to the Mid color.
        /// 0..100, default 33 — matches a roughly even split into
        /// thirds against the Mid→High threshold's default of 66.</summary>
        public double AudioLowToMidPercent
        {
            get => _audioLowToMidPercent;
            set => SetProperty(ref _audioLowToMidPercent, Math.Clamp(value, 0, 100));
        }

        private double _audioMidToHighPercent = 66;
        /// <summary>Audio peak (post-sensitivity) percentage at which
        /// the lightbar transitions from the Mid color to the High
        /// color. 0..100, default 66.</summary>
        public double AudioMidToHighPercent
        {
            get => _audioMidToHighPercent;
            set => SetProperty(ref _audioMidToHighPercent, Math.Clamp(value, 0, 100));
        }

        private double _audioCrossFadePercent = 5.0;
        /// <summary>Half-width of the crossfade window (in audio peak
        /// percentage) around each threshold boundary in CrossFade mode.
        /// 0..50, default 5. At 5, a peak within ±5% of a threshold is
        /// blended between the adjacent colors; outside that window the
        /// behavior matches the discrete Thresholds mode. Above 0,
        /// peak% < threshold% - this stays the prior color; peak% >
        /// threshold% + this stays the next color.</summary>
        public double AudioCrossFadePercent
        {
            get => _audioCrossFadePercent;
            set => SetProperty(ref _audioCrossFadePercent, Math.Clamp(value, 0, 50));
        }

        // ────────────────────────────────────────────────
        //  Reset commands (per-control)
        //  Mirror the per-row reset pattern on the Sticks / Triggers groups.
        //  Each command resets one logical control to its safe default;
        //  every PropertyChanged that fires from a Reset feeds through
        //  UserEffectsDispatcher and immediately re-syncs the physical
        //  pad.
        // ────────────────────────────────────────────────

        public RelayCommand ResetLeftTriggerCommand =>
            _resetLeftTrigger ??= new RelayCommand(() =>
            {
                LeftTriggerMode = AdaptiveTriggerMode.Off;
                LeftStartPosition = 0;
                LeftEndPosition = 255;
                LeftStrength = 200;
                LeftFrequency = 10;
            });
        private RelayCommand _resetLeftTrigger;

        public RelayCommand ResetRightTriggerCommand =>
            _resetRightTrigger ??= new RelayCommand(() =>
            {
                RightTriggerMode = AdaptiveTriggerMode.Off;
                RightStartPosition = 0;
                RightEndPosition = 255;
                RightStrength = 200;
                RightFrequency = 10;
            });
        private RelayCommand _resetRightTrigger;

        /// <summary>Both triggers back to their defaults, for the Reset All
        /// of the one card that holds the two (#574).</summary>
        public RelayCommand ResetAdaptiveTriggersCommand =>
            _resetAdaptiveTriggers ??= new RelayCommand(() =>
            {
                ResetLeftTriggerCommand.Execute(null);
                ResetRightTriggerCommand.Execute(null);
                ResetGripTriggerStrengthCommand.Execute(null);
            });
        private RelayCommand _resetAdaptiveTriggers;

        public RelayCommand ResetGripTriggerStrengthCommand =>
            _resetGripTriggerStrength ??= new RelayCommand(
                () => GripTriggerStrength = PadForge.Common.Input.TritonGripSettings.Default.TriggerPercent);
        private RelayCommand _resetGripTriggerStrength;

        public RelayCommand ResetSteadyGripRumbleCommand =>
            _resetSteadyGripRumble ??= new RelayCommand(
                () => SteadyGripRumble = PadForge.Common.Input.TritonGripSettings.Default.SteadyRumble);
        private RelayCommand _resetSteadyGripRumble;

        public RelayCommand ResetHapticsTopCommand =>
            _resetHapticsTop ??= new RelayCommand(
                () => AudioHapticsTopHz = PadForge.Common.Input.TritonGripSettings.WholeHz);
        private RelayCommand _resetHapticsTop;

        public RelayCommand ResetLeftRangeCommand =>
            _resetLeftRange ??= new RelayCommand(() =>
            {
                LeftStartPosition = 0;
                LeftEndPosition = 255;
            });
        private RelayCommand _resetLeftRange;

        public RelayCommand ResetRightRangeCommand =>
            _resetRightRange ??= new RelayCommand(() =>
            {
                RightStartPosition = 0;
                RightEndPosition = 255;
            });
        private RelayCommand _resetRightRange;

        public RelayCommand ResetLeftStrengthCommand =>
            _resetLeftStrength ??= new RelayCommand(() => LeftStrength = 200);
        private RelayCommand _resetLeftStrength;

        public RelayCommand ResetRightStrengthCommand =>
            _resetRightStrength ??= new RelayCommand(() => RightStrength = 200);
        private RelayCommand _resetRightStrength;

        public RelayCommand ResetLeftFrequencyCommand =>
            _resetLeftFrequency ??= new RelayCommand(() => LeftFrequency = 10);
        private RelayCommand _resetLeftFrequency;

        public RelayCommand ResetRightFrequencyCommand =>
            _resetRightFrequency ??= new RelayCommand(() => RightFrequency = 10);
        private RelayCommand _resetRightFrequency;

        // GameCube sub-preset for Weapon mode — fills the Range + Strength
        // sliders with byte values that match DualSenseSupport / DSY's
        // GameCube preset (start ≈ 56 %, end ≈ 63 %, max force) so the
        // physical click feel matches a real GameCube trigger. The user
        // can still tweak the sliders afterwards; this is a one-click
        // loader, not a lock.
        public RelayCommand ApplyLeftGameCubePresetCommand =>
            _applyLeftGameCubePreset ??= new RelayCommand(() =>
            {
                LeftStartPosition = 0x90; // 144 / 255 ≈ 56 %
                LeftEndPosition   = 0xA0; // 160 / 255 ≈ 63 %
                LeftStrength      = 0xFF; // max force
            });
        private RelayCommand _applyLeftGameCubePreset;

        public RelayCommand ApplyRightGameCubePresetCommand =>
            _applyRightGameCubePreset ??= new RelayCommand(() =>
            {
                RightStartPosition = 0x90;
                RightEndPosition   = 0xA0;
                RightStrength      = 0xFF;
            });
        private RelayCommand _applyRightGameCubePreset;

        /// <summary>Section-level reset for the lightbar card on the
        /// Lighting group. Restores every lightbar field to its initial
        /// value: base mode + per-press overlay + palette + base color +
        /// input-reactive color + period + smooth toggle + hold/decay
        /// timing + audio threshold colors + audio mid/high split and
        /// crossfade. Mirrors the catch-all "Reset All" buttons on the
        /// FFB / Sticks / Triggers groups so users have one button to undo
        /// a slot's lighting tweaks without walking the per-row resets.</summary>
        public RelayCommand ResetLightbarAllCommand =>
            _resetLightbarAll ??= new RelayCommand(() =>
            {
                // Before the mode that brings it into use, as a profile is
                // loaded (#629).
                GameColorHoldSeconds = GameColorHold.DefaultSeconds;
                LightbarMode = LightbarMode.PlayerNumber;
                InputReactiveMode = InputReactiveMode.Off;
                LightbarRed = 0;
                LightbarGreen = 0;
                LightbarBlue = 0xFF;
                InputReactiveR = 0xFF;
                InputReactiveG = 0xFF;
                InputReactiveB = 0xFF;
                LightbarPeriodMs = 3000;
                LightbarColorCycleSmooth = true;
                LightbarRainbowBrightness = 100;
                ScreenColorDisplay = string.Empty;
                ScreenColorArea = ScreenColorArea.WholeScreen;
                ScreenColorLeft = 25;
                ScreenColorTop = 25;
                ScreenColorWidth = 50;
                ScreenColorHeight = 50;
                ScreenColorMethod = ScreenColorMethod.MostCommon;
                ScreenColorSaturation = 100;
                ScreenColorBrightness = 100;
                ScreenColorSmoothing = 30;
                ScreenColorSpread = true;
                LightbarBatteryLowR = 0xFF; LightbarBatteryLowG = 0; LightbarBatteryLowB = 0;
                LightbarBatteryHighR = 0; LightbarBatteryHighG = 0xFF; LightbarBatteryHighB = 0;
                LightbarInputHoldMs = 0;
                LightbarInputDecayMs = 600;
                AudioLightbarSensitivity = 4.0;
                AudioLowR = 0; AudioLowG = 0xFF; AudioLowB = 0;
                AudioMidR = 0xFF; AudioMidG = 0xFF; AudioMidB = 0;
                AudioHighR = 0xFF; AudioHighG = 0; AudioHighB = 0;
                AudioLowToMidPercent = 33;
                AudioMidToHighPercent = 66;
                AudioCrossFadePercent = 5.0;
                ResetPaletteCommand?.Execute(null);
                ResetInputReactivePaletteCommand?.Execute(null);
            });
        private RelayCommand _resetLightbarAll;

        /// <summary>Section-level reset for the indicator-LEDs card on
        /// the Lighting group. Player number row brightness + mode + mic
        /// mute LED mode and its follow-device pick. Mirrors the lightbar
        /// card's Reset All shape.</summary>
        public RelayCommand ResetIndicatorLedsAllCommand =>
            _resetIndicatorLedsAll ??= new RelayCommand(() =>
            {
                PlayerLedBrightness = PlayerLedBrightness.High;
                PlayerLedMode = PlayerLedMode.PlayerNumber;
                MicLedMode = MicLedMode.Off;
                MicLedFollowDeviceId = string.Empty;
            });
        private RelayCommand _resetIndicatorLedsAll;

        public RelayCommand ResetLightbarRedCommand =>
            _resetLightbarR ??= new RelayCommand(() => LightbarRed = 0);
        private RelayCommand _resetLightbarR;

        public RelayCommand ResetLightbarGreenCommand =>
            _resetLightbarG ??= new RelayCommand(() => LightbarGreen = 0);
        private RelayCommand _resetLightbarG;

        public RelayCommand ResetLightbarBlueCommand =>
            _resetLightbarB ??= new RelayCommand(() => LightbarBlue = 0xFF);
        private RelayCommand _resetLightbarB;

        // ── Audio-lightbar threshold reset commands ──
        // Defaults match the FPS use case from issue #55: green low,
        // yellow mid, red high.
        public RelayCommand ResetAudioLowRCommand =>
            _resetAudLowR ??= new RelayCommand(() => AudioLowR = 0);
        private RelayCommand _resetAudLowR;
        public RelayCommand ResetAudioLowGCommand =>
            _resetAudLowG ??= new RelayCommand(() => AudioLowG = 0xFF);
        private RelayCommand _resetAudLowG;
        public RelayCommand ResetAudioLowBCommand =>
            _resetAudLowB ??= new RelayCommand(() => AudioLowB = 0);
        private RelayCommand _resetAudLowB;

        public RelayCommand ResetAudioMidRCommand =>
            _resetAudMidR ??= new RelayCommand(() => AudioMidR = 0xFF);
        private RelayCommand _resetAudMidR;
        public RelayCommand ResetAudioMidGCommand =>
            _resetAudMidG ??= new RelayCommand(() => AudioMidG = 0xFF);
        private RelayCommand _resetAudMidG;
        public RelayCommand ResetAudioMidBCommand =>
            _resetAudMidB ??= new RelayCommand(() => AudioMidB = 0);
        private RelayCommand _resetAudMidB;

        public RelayCommand ResetAudioHighRCommand =>
            _resetAudHighR ??= new RelayCommand(() => AudioHighR = 0xFF);
        private RelayCommand _resetAudHighR;
        public RelayCommand ResetAudioHighGCommand =>
            _resetAudHighG ??= new RelayCommand(() => AudioHighG = 0);
        private RelayCommand _resetAudHighG;
        public RelayCommand ResetAudioHighBCommand =>
            _resetAudHighB ??= new RelayCommand(() => AudioHighB = 0);
        private RelayCommand _resetAudHighB;

        // ── Lightbar mode-parameter resets ──
        // One-tap defaults for the per-mode parameter sliders / checkboxes
        // / the palette collection. Match the field initializers so a
        // reset always lands on the same value a fresh slot starts at.

        public RelayCommand ResetLightbarModeCommand =>
            _resetLightbarMode ??= new RelayCommand(() => LightbarMode = LightbarMode.PlayerNumber);
        private RelayCommand _resetLightbarMode;

        public RelayCommand ResetInputReactiveModeCommand =>
            _resetInputReactiveMode ??= new RelayCommand(() => InputReactiveMode = InputReactiveMode.Off);
        private RelayCommand _resetInputReactiveMode;

        public RelayCommand ResetInputReactiveRCommand =>
            _resetInputReactiveR ??= new RelayCommand(() => InputReactiveR = 0xFF);
        private RelayCommand _resetInputReactiveR;
        public RelayCommand ResetInputReactiveGCommand =>
            _resetInputReactiveG ??= new RelayCommand(() => InputReactiveG = 0xFF);
        private RelayCommand _resetInputReactiveG;
        public RelayCommand ResetInputReactiveBCommand =>
            _resetInputReactiveB ??= new RelayCommand(() => InputReactiveB = 0xFF);
        private RelayCommand _resetInputReactiveB;

        public RelayCommand ResetPlayerLedBrightnessCommand =>
            _resetPlayerLedBrightness ??= new RelayCommand(() => PlayerLedBrightness = PlayerLedBrightness.High);
        private RelayCommand _resetPlayerLedBrightness;

        public RelayCommand ResetPlayerLedModeCommand =>
            _resetPlayerLedMode ??= new RelayCommand(() => PlayerLedMode = PlayerLedMode.PlayerNumber);
        private RelayCommand _resetPlayerLedMode;

        public RelayCommand ResetMicLedModeCommand =>
            _resetMicLedMode ??= new RelayCommand(() => MicLedMode = MicLedMode.Off);
        private RelayCommand _resetMicLedMode;

        public RelayCommand ResetHeadphoneVolumeCommand =>
            _resetHeadphoneVolume ??= new RelayCommand(() => HeadphoneVolume = 100);
        private RelayCommand _resetHeadphoneVolume;

        public RelayCommand ResetDs5AudioBufferLengthCommand =>
            _resetDs5AudioBufferLength ??= new RelayCommand(() => Ds5AudioBufferLength = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault);
        private RelayCommand _resetDs5AudioBufferLength;

        public RelayCommand ResetAudioOutputPathCommand =>
            _resetAudioOutputPath ??= new RelayCommand(() => AudioOutputPath = AudioOutputPath.Automatic);
        private RelayCommand _resetAudioOutputPath;

        /// <summary>Section-level reset for the Guide Button LED card on
        /// the Lighting group (#209). Mirrors the indicator-LEDs card's
        /// Reset All shape.</summary>
        public RelayCommand ResetGuideLedAllCommand =>
            _resetGuideLedAll ??= new RelayCommand(() =>
            {
                GuideLedMode = GuideLedMode.DeviceDefault;
                GuideLedBrightness = 100;
            });
        private RelayCommand _resetGuideLedAll;

        public RelayCommand ResetGuideLedModeCommand =>
            _resetGuideLedMode ??= new RelayCommand(() => GuideLedMode = GuideLedMode.DeviceDefault);
        private RelayCommand _resetGuideLedMode;

        public RelayCommand ResetGuideLedBrightnessCommand =>
            _resetGuideLedBrightness ??= new RelayCommand(() => GuideLedBrightness = 100);
        private RelayCommand _resetGuideLedBrightness;

        public RelayCommand ResetLightbarPeriodCommand =>
            _resetLightbarPeriod ??= new RelayCommand(() => LightbarPeriodMs = 3000);
        private RelayCommand _resetLightbarPeriod;

        public RelayCommand ResetLightbarRainbowBrightnessCommand =>
            _resetLightbarRainbowBrightness ??= new RelayCommand(() => LightbarRainbowBrightness = 100);
        private RelayCommand _resetLightbarRainbowBrightness;

        public RelayCommand ResetScreenColorDisplayCommand =>
            _resetScreenColorDisplay ??= new RelayCommand(() => ScreenColorDisplay = string.Empty);
        private RelayCommand _resetScreenColorDisplay;

        public RelayCommand ResetScreenColorAreaCommand =>
            _resetScreenColorArea ??= new RelayCommand(() => ScreenColorArea = ScreenColorArea.WholeScreen);
        private RelayCommand _resetScreenColorArea;

        public RelayCommand ResetScreenColorLeftCommand =>
            _resetScreenColorLeft ??= new RelayCommand(() => ScreenColorLeft = 25);
        private RelayCommand _resetScreenColorLeft;

        public RelayCommand ResetScreenColorTopCommand =>
            _resetScreenColorTop ??= new RelayCommand(() => ScreenColorTop = 25);
        private RelayCommand _resetScreenColorTop;

        public RelayCommand ResetScreenColorWidthCommand =>
            _resetScreenColorWidth ??= new RelayCommand(() => ScreenColorWidth = 50);
        private RelayCommand _resetScreenColorWidth;

        public RelayCommand ResetScreenColorHeightCommand =>
            _resetScreenColorHeight ??= new RelayCommand(() => ScreenColorHeight = 50);
        private RelayCommand _resetScreenColorHeight;

        public RelayCommand ResetScreenColorSpreadCommand =>
            _resetScreenColorSpread ??= new RelayCommand(() => ScreenColorSpread = true);
        private RelayCommand _resetScreenColorSpread;
        public RelayCommand ResetGameColorHoldCommand =>
            _resetGameColorHold ??= new RelayCommand(() => GameColorHoldSeconds = GameColorHold.DefaultSeconds);
        private RelayCommand _resetGameColorHold;

        public RelayCommand ResetScreenColorMethodCommand =>
            _resetScreenColorMethod ??= new RelayCommand(() => ScreenColorMethod = ScreenColorMethod.MostCommon);
        private RelayCommand _resetScreenColorMethod;

        public RelayCommand ResetScreenColorSaturationCommand =>
            _resetScreenColorSaturation ??= new RelayCommand(() => ScreenColorSaturation = 100);
        private RelayCommand _resetScreenColorSaturation;

        public RelayCommand ResetScreenColorBrightnessCommand =>
            _resetScreenColorBrightness ??= new RelayCommand(() => ScreenColorBrightness = 100);
        private RelayCommand _resetScreenColorBrightness;

        public RelayCommand ResetScreenColorSmoothingCommand =>
            _resetScreenColorSmoothing ??= new RelayCommand(() => ScreenColorSmoothing = 30);
        private RelayCommand _resetScreenColorSmoothing;

        // Per-channel resets for the Battery low/high picker — matches
        // the inline ResetButtonTight layout used by the Static base
        // color and the audio-band pickers.
        public RelayCommand ResetLightbarBatteryLowRCommand =>
            _resetBatLowR ??= new RelayCommand(() => LightbarBatteryLowR = 0xFF);
        private RelayCommand _resetBatLowR;
        public RelayCommand ResetLightbarBatteryLowGCommand =>
            _resetBatLowG ??= new RelayCommand(() => LightbarBatteryLowG = 0);
        private RelayCommand _resetBatLowG;
        public RelayCommand ResetLightbarBatteryLowBCommand =>
            _resetBatLowB ??= new RelayCommand(() => LightbarBatteryLowB = 0);
        private RelayCommand _resetBatLowB;

        public RelayCommand ResetLightbarBatteryHighRCommand =>
            _resetBatHighR ??= new RelayCommand(() => LightbarBatteryHighR = 0);
        private RelayCommand _resetBatHighR;
        public RelayCommand ResetLightbarBatteryHighGCommand =>
            _resetBatHighG ??= new RelayCommand(() => LightbarBatteryHighG = 0xFF);
        private RelayCommand _resetBatHighG;
        public RelayCommand ResetLightbarBatteryHighBCommand =>
            _resetBatHighB ??= new RelayCommand(() => LightbarBatteryHighB = 0);
        private RelayCommand _resetBatHighB;

        public RelayCommand ResetLightbarInputHoldCommand =>
            _resetLightbarInputHold ??= new RelayCommand(() => LightbarInputHoldMs = 0);
        private RelayCommand _resetLightbarInputHold;

        public RelayCommand ResetLightbarInputDecayCommand =>
            _resetLightbarInputDecay ??= new RelayCommand(() => LightbarInputDecayMs = 600);
        private RelayCommand _resetLightbarInputDecay;

        public RelayCommand ResetLightbarColorCycleSmoothCommand =>
            _resetLightbarColorCycleSmooth ??= new RelayCommand(() => LightbarColorCycleSmooth = true);
        private RelayCommand _resetLightbarColorCycleSmooth;

        public RelayCommand ResetPeripheralLightingEnabledCommand =>
            _resetPeripheralLightingEnabled ??= new RelayCommand(() => PeripheralLightingEnabled = false);
        private RelayCommand _resetPeripheralLightingEnabled;

        public RelayCommand ResetPeripheralClaimLevelCommand =>
            _resetPeripheralClaimLevel ??= new RelayCommand(() => PeripheralClaimLevel = PeripheralClaimLevel.Colors);
        private RelayCommand _resetPeripheralClaimLevel;

        public RelayCommand ResetLedStripCountsCommand =>
            _resetLedStripCounts ??= new RelayCommand(() => LedStripCounts = string.Empty);
        private RelayCommand _resetLedStripCounts;

        /// <summary>The Key Colors card's Reset All (#557): every layer's
        /// light colors and Other Lights rule, back to none.</summary>
        public RelayCommand ResetKeyLightingCommand =>
            _resetKeyLighting ??= new RelayCommand(() => KeyLighting = string.Empty);
        private RelayCommand _resetKeyLighting;

        public RelayCommand ResetAudioLightbarSensitivityCommand =>
            _resetAudSens ??= new RelayCommand(() => AudioLightbarSensitivity = 4.0);
        private RelayCommand _resetAudSens;

        public RelayCommand ResetAudioLowToMidPercentCommand =>
            _resetAudLowMid ??= new RelayCommand(() => AudioLowToMidPercent = 33);
        private RelayCommand _resetAudLowMid;

        public RelayCommand ResetAudioMidToHighPercentCommand =>
            _resetAudMidHigh ??= new RelayCommand(() => AudioMidToHighPercent = 66);
        private RelayCommand _resetAudMidHigh;

        public RelayCommand ResetAudioCrossFadePercentCommand =>
            _resetAudCrossFade ??= new RelayCommand(() => AudioCrossFadePercent = 5.0);
        private RelayCommand _resetAudCrossFade;

        public RelayCommand ResetPaletteCommand =>
            _resetPalette ??= new RelayCommand(() => ChangeLightbarPalette(palette =>
            {
                palette.Clear();
                palette.Add(new LightbarPaletteEntry(0xFF, 0x00, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0xFF, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0x00, 0xFF));
                palette.Add(new LightbarPaletteEntry(0xFF, 0xFF, 0x00));
            }));
        private RelayCommand _resetPalette;
    }

    /// <summary>Sony's seven canonical adaptive trigger effect modes
    /// from the PS5 SDK (<c>ScePadTriggerEffectParam</c>). Wire-encoding
    /// of each mode into the 11-byte per-trigger payload happens in the
    /// synthesizer that lands in Commit 3.</summary>
    public enum AdaptiveTriggerMode
    {
        Off = 0,
        Feedback = 1,
        Weapon = 2,
        Vibration = 3,
        MultiplePositionFeedback = 4,
        SlopeFeedback = 5,
        MultiplePositionVibration = 6,
    }

    /// <summary>Where the DualSense plays its audio (output report
    /// byte 7 bits 4-5, OutputPathSelect). Values 1-4 map to firmware
    /// paths 0-3, the four Sony names in duaLib's scePad surface
    /// (SCE_PAD_AUDIO_PATH_*). Automatic writes nothing and preserves
    /// the #83 behavior: firmware routing, with PadForge forcing the
    /// speaker only while it plays sounds there. Persisted numerically,
    /// so values are APPEND-ONLY.</summary>
    public enum AudioOutputPath
    {
        Automatic = 0,
        StereoHeadset = 1,      // firmware path 0, L_R_X
        MonoHeadset = 2,        // path 1, L_L_X (left channel, both ears)
        HeadsetAndSpeaker = 3,  // path 2, L_L_R (headset side is MONO)
        SpeakerOnly = 4,        // path 3, X_X_R

        /// <summary>DS5_Bridge's pattern (set_headset /
        /// bt_rearm_speaker_output_route): follow the pad's own jack
        /// detect, headphones while plugged, speaker while not. Jack state
        /// is the PluggedHeadphones bit (status byte bit 0), read from USB
        /// input report 0x01 or Bluetooth report 0x31 by the persona
        /// readers or by AudioPassthroughService's JackWatch. Until a
        /// reading arrives it resolves to Default.</summary>
        FollowHeadphoneJack = 5,
    }

    /// <summary>Mic mute LED mode. Values 0-2 map directly to byte 8
    /// (muteLedControl) per dualsense-tester's MuteButtonLedControl
    /// (0=Off, 1=Solid, 2=Pulse). FollowDeviceMute is resolved by the
    /// synthesizer via <c>AudioMuteService.GetMuteState</c> against
    /// <c>MicLedFollowDeviceId</c> — muted endpoint -> Solid (1),
    /// unmuted -> Off (0). Unknown / disconnected device falls back to
    /// Off so a stale config doesn't strand the LED in a wrong state.</summary>
    public enum MicLedMode
    {
        Off = 0,
        Solid = 1,
        Pulse = 2,
        FollowDeviceMute = 3,
    }

    /// <summary>One row in the mic-LED FollowDeviceMute device-picker
    /// ComboBox. Display carries the user-facing label (already prefixed
    /// with [In] / [Out]); Id is the CoreAudio endpoint string the
    /// synthesizer hands to <c>AudioMuteService.GetMuteState</c>.</summary>
    public sealed class MicLedDeviceItem
    {
        public string Id { get; }
        public string Display { get; }
        public MicLedDeviceItem(string id, string display) { Id = id; Display = display; }

        // Two entries for one endpoint are the same entry: the picker's list
        // is made again each time it opens, and an entry it could not find
        // in the new list was written back as no device, a change to a saved
        // setting from opening a drop-down.
        public override bool Equals(object obj) => obj is MicLedDeviceItem other
            && string.Equals(Id, other.Id, StringComparison.Ordinal);

        public override int GetHashCode() => Id == null ? 0 : StringComparer.Ordinal.GetHashCode(Id);
    }

    /// <summary>Player indicator LED selection. The ComboBox binds it by
    /// SelectedValue and each item's Tag, so the values keep their numbers
    /// whatever the list's order. The synthesizer translates 0-5 to the
    /// wire-form bit patterns
    /// at byte 43 (playerIndicator):
    /// Off=0x00, Player1=0x04, Player2=0x0A, Player3=0x15,
    /// Player4=0x1B, All=0x1F (per dualsense-tester's
    /// PlayerLedControl). The 0x20 no-fade flag is ORed in
    /// independently by the synthesizer.</summary>
    public enum PlayerLedMode
    {
        /// <summary>All pips dark. A deliberate choice since the
        /// PlayerNumber default landed: pre-v4 saves that stored Off
        /// meant "unset" and are lifted to PlayerNumber on load
        /// (LightingRev 0 migration in ApplyDeviceSlotConfigData).</summary>
        Off = 0,
        Player1 = 1,
        Player2 = 2,
        Player3 = 3,
        Player4 = 4,
        All = 5,
        /// <summary>Default (#191): the pips idle showing the virtual
        /// controller's player number. Appended after All. Macro cycle
        /// CSVs persist enum ints, so existing values never renumber.</summary>
        PlayerNumber = 6,
        /// <summary>The pips show the battery charge as a bar filling from
        /// the left, one pip per fifth (Ds5EffectSynthesizer.BatteryPips).
        /// Appended after PlayerNumber for the same reason.</summary>
        Battery = 7,
    }

    /// <summary>Player indicator brightness at byte 42 (ledBrightness).
    /// Firmware values are inverted from intuitive: 0=High, 2=Low.</summary>
    public enum PlayerLedBrightness
    {
        High = 0,
        Medium = 1,
        Low = 2,
    }

    /// <summary>Guide/Home button LED mode (discussion #209). Sequential
    /// 0-2 to map 1:1 with the ComboBox dropdown via
    /// <c>EnumIndexConverter</c>. DeviceDefault is the do-nothing default:
    /// PadForge never writes, so people who like the firmware's own
    /// brightness keep it untouched.</summary>
    public enum GuideLedMode
    {
        /// <summary>Write nothing, ever. The firmware value stands.</summary>
        DeviceDefault = 0,
        /// <summary>Hold <c>GuideLedBrightness</c>.</summary>
        Fixed = 1,
        /// <summary>Track the battery percent (fuller is brighter),
        /// floored at 10, re-applied on a slow cadence.</summary>
        Battery = 2,
    }

    /// <summary>One entry in the user-defined lightbar palette. Used by
    /// ColorCycle (walked over time) and InputReactive (cycled on each
    /// button press when randomize is off). ObservableObject so the
    /// dispatcher repaints whenever the user drags a slider on any entry
    /// — bubble PropertyChanged is wired in DeviceSlotConfig's
    /// constructor.</summary>
    public class LightbarPaletteEntry : ObservableObject
    {
        public LightbarPaletteEntry() { }
        public LightbarPaletteEntry(byte r, byte g, byte b)
        {
            _r = r; _g = g; _b = b;
        }

        private byte _r;
        public byte R { get => _r; set { if (SetProperty(ref _r, value)) OnPropertyChanged(nameof(Hex)); } }

        private byte _g;
        public byte G { get => _g; set { if (SetProperty(ref _g, value)) OnPropertyChanged(nameof(Hex)); } }

        private byte _b;
        public byte B { get => _b; set { if (SetProperty(ref _b, value)) OnPropertyChanged(nameof(Hex)); } }

        /// <summary>Two-way HEX shim. Get formats RRGGBB; set parses and
        /// writes through to R/G/B. Always fires PropertyChanged at the
        /// end so a TextBox bound with UpdateSourceTrigger=LostFocus
        /// re-displays the canonical form after invalid input.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public string Hex
        {
            get => $"{_r:X2}{_g:X2}{_b:X2}";
            set
            {
                if (!string.IsNullOrEmpty(value))
                {
                    var s = value.Trim();
                    if (s.StartsWith("#")) s = s.Substring(1);
                    if (s.Length == 6
                        && byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var nr)
                        && byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var ng)
                        && byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var nb))
                    {
                        R = nr; G = ng; B = nb;
                    }
                }
                OnPropertyChanged(nameof(Hex));
            }
        }
    }

    /// <summary>Unified lightbar effect picker. Replaces the legacy
    /// LightbarEnabled + AudioLightbarEnabled + AudioLightbarMode trio.
    /// Migration runs in SettingsService.ApplyDeviceSlotConfigs when
    /// the saved value is the default Off — old XML maps to Static,
    /// AudioPulse, AudioThresholds, AudioGradient, or AudioCrossFade
    /// based on which legacy bool was on.
    /// <para>Idle modes (Off, Static) only produce work on config
    /// changes. Animated modes (Breathing, Rainbow, ColorCycle, every
    /// Audio* variant, InputReactive) drive the dispatcher's periodic
    /// timer at ~30 Hz.</para></summary>
    public enum LightbarMode
    {
        Off = 0,
        Static = 1,
        Breathing = 2,
        Rainbow = 3,
        ColorCycle = 4,
        AudioPulse = 5,
        AudioPulseRandom = 6,
        AudioPulseRainbow = 7,
        AudioThresholds = 8,
        AudioGradient = 9,
        AudioCrossFade = 10,
        // ── Legacy (v3.1.x) ── these values stay in the enum for
        // XML round-trip + macro-action backward compat. They are NOT
        // exposed in the Lighting group dropdown anymore. The dispatcher
        // migrates them on load and on macro apply into
        // InputReactiveMode (overlay) + LightbarMode = Off (base).
        // See SettingsService.ApplyDeviceSlotConfigData and
        // ApplyLightbarModeSetMigrated in the macro engine.
        InputReactive = 11,           // (legacy) random hue per press
        InputReactiveCycle = 12,      // (legacy) step through the configured palette per press
        InputReactiveFixed = 13,      // (legacy) single color (LightbarRed/Green/Blue) flashed per press
        // v3.3+ additions
        Battery = 14,                 // gradient between Battery Low / High colors driven by current battery level
        Strobe = 15,                  // square-wave on/off at LightbarPeriodMs cadence using LightbarRed/Green/Blue
        /// <summary>Default (#191): the lightbar idles showing the Sony
        /// player color for the virtual controller's number; a game
        /// writing lighting takes over and its last write persists for
        /// <see cref="DeviceSlotConfig.GameColorHoldSeconds"/> after the
        /// game falls silent. Off (above) is now a deliberate hard-off that
        /// paints black. Pre-v4 saves that stored Off meant "unset" and
        /// are lifted to this value on load (LightingRev 0 migration).
        /// Appended after Strobe. Macro cycle CSVs persist enum ints,
        /// so existing values never renumber.</summary>
        PlayerNumber = 16,
        /// <summary>The colors on the screen, from one area of one display
        /// (#559). Appended after PlayerNumber.</summary>
        ScreenColor = 17,
    }

    /// <summary>One line of the Lighting group's Display box (#559). A record, so
    /// two lists compare by what they say.</summary>
    public sealed record ScreenDisplayChoice(string Id, string Label)
    {
        /// <summary>What a screen reader says for the line: a ComboBox names a
        /// data item by its ToString, whatever DisplayMemberPath draws.</summary>
        public override string ToString() => Label;

        /// <summary>Test seam: the displays as (GDI name, width, height). Null
        /// in production.</summary>
        internal static Func<IReadOnlyList<(string Name, int Width, int Height)>> DisplaysSeam;

        private static IReadOnlyList<(string Name, int Width, int Height)> Displays()
        {
            if (DisplaysSeam != null) return DisplaysSeam();
            return System.Windows.Forms.Screen.AllScreens
                .Select(s => (s.DeviceName, s.Bounds.Width, s.Bounds.Height))
                .ToList();
        }

        /// <summary>The primary display first, then every display by its number,
        /// then <paramref name="saved"/> when it is not connected.</summary>
        internal static List<ScreenDisplayChoice> ListFor(string saved)
        {
            var s = Resources.Strings.Strings.Instance;
            var list = new List<ScreenDisplayChoice> { new(string.Empty, s.Pad_Lighting_ScreenDisplayPrimary) };
            var displays = Displays();
            foreach (var d in displays.OrderBy(d => NumberOf(d.Name).Length).ThenBy(d => NumberOf(d.Name), StringComparer.Ordinal))
            {
                // The saved spelling, as the box looks its line up by exact text.
                string id = string.Equals(d.Name, saved, StringComparison.OrdinalIgnoreCase) ? saved : d.Name;
                list.Add(new ScreenDisplayChoice(id, string.Format(s.Pad_Lighting_ScreenDisplayItem, NumberOf(d.Name), d.Width, d.Height)));
            }
            if (!string.IsNullOrEmpty(saved) && !displays.Any(d => string.Equals(d.Name, saved, StringComparison.OrdinalIgnoreCase)))
                list.Add(new ScreenDisplayChoice(saved, string.Format(s.Pad_Lighting_ScreenDisplayGone, NumberOf(saved))));
            return list;
        }

        private static string NumberOf(string name) => name.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
            ? name.Substring(@"\\.\DISPLAY".Length)
            : name;
    }

    /// <summary>One line of the Lighting group's Keep the Game's Color box
    /// (#629). One list serves every page, and a line words itself again when
    /// the language changes, so the list is never replaced under a
    /// selection, which would write an empty one to the setting.</summary>
    public sealed class GameColorHoldChoice : INotifyPropertyChanged
    {
        /// <summary>The lengths, shortest first, with Until the Game Closes
        /// last.</summary>
        public static IReadOnlyList<GameColorHoldChoice> All { get; } =
            GameColorHold.Steps.ToArray().Select(s => new GameColorHoldChoice(s)).ToList();

        private GameColorHoldChoice(int seconds)
        {
            Seconds = seconds;
            // Held weakly by Strings, so no unsubscribe is owed.
            Strings.CultureChanged += OnCultureChanged;
        }

        /// <summary>The setting's value for the line.</summary>
        public int Seconds { get; }

        /// <summary>The length in words: whole minutes from one minute on,
        /// seconds below.</summary>
        public string Label => Seconds == GameColorHold.UntilGameCloses
            ? Strings.Instance.Pad_Lighting_GameColorHold_GameCloses
            : Seconds < 60
                ? Strings.Counted(nameof(Strings.Review_Seconds_Format), Seconds)
                : Strings.Counted(nameof(Strings.Review_Minutes_Format), Seconds / 60);

        /// <summary>What a screen reader says for the line: a ComboBox names a
        /// data item by its ToString, whatever DisplayMemberPath draws.</summary>
        public override string ToString() => Label;

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnCultureChanged()
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
    }

    /// <summary>The part of a display Screen Color reads (#559). Saved as
    /// names, and new ones go at the end.</summary>
    public enum ScreenColorArea
    {
        WholeScreen = 0,
        TopLeft = 1,
        Top = 2,
        TopRight = 3,
        Left = 4,
        Center = 5,
        Right = 6,
        BottomLeft = 7,
        Bottom = 8,
        BottomRight = 9,
        Custom = 10,
    }

    /// <summary>How Screen Color turns an area into one color (#559).</summary>
    public enum ScreenColorMethod
    {
        /// <summary>The color most of the area has, weighed by how colorful it
        /// is.</summary>
        MostCommon = 0,
        /// <summary>The mean of the area.</summary>
        Average = 1,
    }

    /// <summary>Input-reactive overlay variant. Independent of the
    /// base <see cref="LightbarMode"/>: the overlay flashes the
    /// chosen color on top of whatever base mode the user picked,
    /// fading back to the base over the configured Hold + Decay
    /// window. Off disables the overlay entirely.</summary>
    public enum InputReactiveMode
    {
        Off = 0,
        /// <summary>Random hue rolled on each button press.</summary>
        Random = 1,
        /// <summary>Step through the configured lightbar palette
        /// on each button press.</summary>
        Cycle = 2,
        /// <summary>Flash one fixed color on each button press, taken from
        /// <see cref="DeviceSlotConfig.InputReactiveR"/> and friends. That is
        /// deliberately NOT the base LightbarRed/Green/Blue, so a user can
        /// layer a white flash over a blue Static base. This doc used to name
        /// the base RGB, contradicting both IsInputReactiveFixed's own doc and
        /// the consumer.</summary>
        Fixed = 3,
    }

    /// <summary>Audio-driven lightbar behavior. Issue #55 listed the
    /// threshold variant as primary and pulse-modulation as the
    /// alternative; PadForge ships both, plus two interpolation
    /// variants for the threshold path.</summary>
    public enum AudioLightbarMode
    {
        /// <summary>DSY-style brightness modulation: lightbar RGB =
        /// base color × audio peak. Pulses one color with audio.</summary>
        Pulse = 0,
        /// <summary>Three discrete colors with hard boundaries at the
        /// thresholds. Color snaps the moment the peak crosses.
        /// Issue #55 primary description.</summary>
        Thresholds = 1,
        /// <summary>Three colors, linearly interpolated across the peak
        /// range: 0 → Low, lowMid% → Mid, midHigh% → High. Above
        /// midHigh% stays at High. Smooth color transitions.</summary>
        Gradient = 2,
        /// <summary>Three discrete colors with a crossfade window
        /// around each threshold. Mostly the Thresholds behavior, but
        /// the boundary edges blend across <c>AudioCrossFadePercent</c>
        /// width to soften the snap.</summary>
        CrossFade = 3,
    }

    /// <summary>How firmly a virtual controller may hold a Logitech device's
    /// lighting while it lights it (#494), the Lighting group's Lighting
    /// Hold. Each step up takes one more thing from the device for as long
    /// as it is lit, for a device whose own behavior takes the color away
    /// at the step below. The number is the level a lighting claim carries
    /// (<see cref="PadForge.Common.Input.Peripherals.PeripheralOutputs.SetLighting"/>)
    /// and the place of the option in the group's picker, and the clipboard
    /// carries it, so a member is appended and never renumbered. The saved
    /// form is the name.</summary>
    public enum PeripheralClaimLevel
    {
        /// <summary>Colors alone, the default. The device keeps its own
        /// power saving, and the profile saved on it keeps running.</summary>
        Colors = 0,
        /// <summary>Its lighting power too: the device stops dimming and
        /// switching off its lights by itself.</summary>
        Power = 1,
        /// <summary>Its on-board memory mode off as well, so the profile
        /// saved on the device (its buttons, DPI and report rate) does not
        /// apply while it is lit.</summary>
        HostMode = 2,
    }

    /// <summary>Serializable mirror of <see cref="DeviceSlotConfig"/>.
    /// XML round-trip via SettingsService. Fields use XmlAttribute to
    /// keep the serialized form compact and aligned with the adjacent
    /// per-slot config records.</summary>
    public class DeviceSlotConfigData
    {
        [XmlAttribute] public int SlotIndex { get; set; }
        /// <summary>Per-device entry: InstanceGuid of the physical
        /// device this Lighting group config applies to. Empty
        /// (Guid.Empty serialized as "00000000-0000-0000-0000-000000000000")
        /// means a legacy slot-level entry — loader fans out to every
        /// mapped device on the slot.</summary>
        [XmlAttribute] public Guid DeviceGuid { get; set; }
        [XmlAttribute] public AdaptiveTriggerMode LeftTriggerMode { get; set; } = AdaptiveTriggerMode.Off;
        [XmlAttribute] public AdaptiveTriggerMode RightTriggerMode { get; set; } = AdaptiveTriggerMode.Off;
        [XmlAttribute] public byte LeftStartPosition { get; set; }
        [XmlAttribute] public byte LeftEndPosition { get; set; } = 255;
        [XmlAttribute] public byte LeftStrength { get; set; } = 200;
        [XmlAttribute] public byte LeftFrequency { get; set; } = 10;
        [XmlAttribute] public byte RightStartPosition { get; set; }
        [XmlAttribute] public byte RightEndPosition { get; set; } = 255;
        [XmlAttribute] public byte RightStrength { get; set; } = 200;
        [XmlAttribute] public byte RightFrequency { get; set; } = 10;
        [XmlAttribute] public byte LightbarRed { get; set; }
        [XmlAttribute] public byte LightbarGreen { get; set; }
        [XmlAttribute] public byte LightbarBlue { get; set; } = 0xFF;
        [XmlAttribute] public bool LightbarEnabled { get; set; }
        [XmlAttribute] public bool AudioPassthroughEnabled { get; set; }
        [XmlAttribute] public string AudioMirrorSourceId { get; set; } = string.Empty;
        // Synthetic touchpad pressure (#239). Defaults match the VM: off / 50.
        [XmlAttribute] public bool TouchpadSyntheticPressure { get; set; }
        [XmlAttribute] public int TouchpadSyntheticTouchPercent { get; set; } = 50;
        // Haptic mirror engage gate (#185). Defaults match the VM: Always / 500 ms.
        [XmlAttribute] public string AudioMirrorEngageMode { get; set; } = "Always";
        [XmlAttribute] public string AudioMirrorEngageDeviceGuid { get; set; } = string.Empty;
        [XmlAttribute] public string AudioMirrorEngageButton { get; set; } = string.Empty;
        [XmlAttribute] public int AudioMirrorEngageReleaseMs { get; set; } = 500;
        // High-tone filter (#202). Defaults match the VM: Off / 800 Hz.
        [XmlAttribute] public string AudioToneFilterMode { get; set; } = "Off";
        [XmlAttribute] public int AudioToneLimitHz { get; set; } = 800;
        // Audio DSP chain (#347). Defaults match the VM: no crossfeed, no EQ,
        // limiter on at 98 percent. A legacy config missing every attribute
        // therefore loads as the pre-feature behavior except that the
        // limiter is armed, which only ever removes clipping.
        [XmlAttribute] public int AudioCrossfeedLevel { get; set; }
        [XmlAttribute] public int AudioCrossfeedCutHz { get; set; } = 700;
        [XmlAttribute] public double AudioCrossfeedFeedDb { get; set; } = 4.5d;
        [XmlAttribute] public bool AudioEqEnabled { get; set; }
        [XmlAttribute] public string AudioEqBands { get; set; } = string.Empty;
        [XmlAttribute] public double AudioEqPreampDb { get; set; }
        [XmlAttribute] public bool AudioLimiterEnabled { get; set; } = true;
        [XmlAttribute] public int AudioLimiterCeiling { get; set; } = 98;
        // Persona haptics on the actuators (#271 item 1). Defaults match
        // the VM: off / 100%. AudioPersonaHapticsOff is a 2026 Steam
        // Controller's, which plays them unless told not to. A file from
        // before 7.1.0 has no such attribute, so the pad plays them.
        [XmlAttribute] public bool AudioPersonaHapticsEnabled { get; set; }
        [XmlAttribute] public bool AudioPersonaHapticsOff { get; set; }
        [XmlAttribute] public int AudioPersonaHapticsGain { get; set; } = 100;
        // #381: Triton PCM low-pass cutoff. Missing attribute on legacy
        // XML keeps the initializer, the 250 Hz default.
        [XmlAttribute] public int AudioTritonLowPassHz { get; set; } = 250;
        // Where a game's haptics end on that pad. 0 is a file from before
        // 7.1.0, which had one cutoff for haptics and sounds
        // (SettingsService.HapticsTopOf).
        [XmlAttribute] public int AudioHapticsTopHz { get; set; }
        [XmlAttribute] public bool SteadyGripRumble { get; set; } = PadForge.Common.Input.TritonGripSettings.Default.SteadyRumble;
        [XmlAttribute] public int GripTriggerStrength { get; set; } = PadForge.Common.Input.TritonGripSettings.Default.TriggerPercent;
        // Headphone jack hardware volume (0-100, default 100). Missing
        // attribute on legacy XML keeps the initializer, so old configs
        // load as full volume, the pre-feature effective behavior.
        [XmlAttribute] public int HeadphoneVolume { get; set; } = 100;

        /// <summary>#314. 48, the reference implementation's own default.</summary>
        [XmlAttribute] public int Ds5AudioBufferLength { get; set; } = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault;
        [XmlAttribute] public AudioOutputPath AudioOutputPath { get; set; } = AudioOutputPath.Automatic;
        [XmlAttribute] public MicLedMode MicLedMode { get; set; } = MicLedMode.Off;
        [XmlAttribute] public string MicLedFollowDeviceId { get; set; } = string.Empty;
        [XmlAttribute] public PlayerLedMode PlayerLedMode { get; set; } = PlayerLedMode.Off;
        [XmlAttribute] public PlayerLedBrightness PlayerLedBrightness { get; set; } = PlayerLedBrightness.High;
        // Guide Button LED (#209). Defaults match the VM: DeviceDefault / 100,
        // so attribute-absent old saves load as "write nothing".
        [XmlAttribute] public GuideLedMode GuideLedMode { get; set; } = GuideLedMode.DeviceDefault;
        [XmlAttribute] public int GuideLedBrightness { get; set; } = 100;
        // Round-trip the legacy MicLightOn so old XML still loads. Mapped
        // to MicLedMode in the UI binding layer.
        [XmlAttribute] public bool MicLightOn { get; set; }

        // Audio-to-lightbar (Round 2)
        [XmlAttribute] public bool AudioLightbarEnabled { get; set; }
        [XmlAttribute] public double AudioLightbarSensitivity { get; set; } = 4.0;
        [XmlAttribute] public AudioLightbarMode AudioLightbarMode { get; set; } = AudioLightbarMode.Pulse;
        [XmlAttribute] public byte AudioLowR { get; set; } = 0x00;
        [XmlAttribute] public byte AudioLowG { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioLowB { get; set; } = 0x00;
        [XmlAttribute] public byte AudioMidR { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioMidG { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioMidB { get; set; } = 0x00;
        [XmlAttribute] public byte AudioHighR { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioHighG { get; set; } = 0x00;
        [XmlAttribute] public byte AudioHighB { get; set; } = 0x00;
        [XmlAttribute] public double AudioLowToMidPercent { get; set; } = 33;
        [XmlAttribute] public double AudioMidToHighPercent { get; set; } = 66;
        [XmlAttribute] public double AudioCrossFadePercent { get; set; } = 5.0;

        // Unified lightbar mode (v3.1.0+). When this is at the default
        // Off, SettingsService.ApplyDeviceSlotConfigs falls back to the
        // legacy LightbarEnabled / AudioLightbarEnabled / AudioLightbarMode
        // trio above to migrate old saves.
        [XmlAttribute] public LightbarMode LightbarMode { get; set; } = LightbarMode.Off;
        [XmlAttribute] public int LightbarPeriodMs { get; set; } = 3000;
        [XmlAttribute] public bool LightbarColorCycleSmooth { get; set; } = true;
        /// <summary>#494: off when absent, so a save from before the switch
        /// leaves every mouse and keyboard to its own software.</summary>
        [XmlAttribute] public bool PeripheralLightingEnabled { get; set; }
        /// <summary>#494: the lowest hold when absent, so a save from before
        /// the choice asks no device for more than its colors.</summary>
        [XmlAttribute] public PeripheralClaimLevel PeripheralClaimLevel { get; set; } = PeripheralClaimLevel.Colors;
        /// <summary>#557: the device's light colors per shift layer
        /// (KeyLightingSettings text). Empty when absent, so a save from
        /// before them colors no key.</summary>
        [XmlAttribute] public string KeyLighting { get; set; } = string.Empty;

        /// <summary>How many LEDs each strip of the device has (#557,
        /// StripCounts text). Empty when absent, so a save from before the
        /// setting loads as no count on any strip.</summary>
        [XmlAttribute] public string LedStripCounts { get; set; } = string.Empty;
        [XmlAttribute] public int LightbarRainbowBrightness { get; set; } = 100;
        // Screen Color (#559). A save from before it loads these defaults.
        [XmlAttribute] public string ScreenColorDisplay { get; set; } = string.Empty;
        [XmlAttribute] public ScreenColorArea ScreenColorArea { get; set; } = ScreenColorArea.WholeScreen;
        [XmlAttribute] public int ScreenColorLeft { get; set; } = 25;
        [XmlAttribute] public int ScreenColorTop { get; set; } = 25;
        [XmlAttribute] public int ScreenColorWidth { get; set; } = 50;
        [XmlAttribute] public int ScreenColorHeight { get; set; } = 50;
        [XmlAttribute] public ScreenColorMethod ScreenColorMethod { get; set; } = ScreenColorMethod.MostCommon;
        [XmlAttribute] public int ScreenColorSaturation { get; set; } = 100;
        [XmlAttribute] public int ScreenColorBrightness { get; set; } = 100;
        [XmlAttribute] public int ScreenColorSmoothing { get; set; } = 30;
        [XmlAttribute] public bool ScreenColorSpread { get; set; } = true;
        /// <summary>Left out of the file at the default of 15 seconds.</summary>
        [XmlAttribute, DefaultValue(GameColorHold.DefaultSeconds)]
        public int GameColorHoldSeconds { get; set; } = GameColorHold.DefaultSeconds;
        [XmlAttribute] public byte LightbarBatteryLowR  { get; set; } = 0xFF;
        [XmlAttribute] public byte LightbarBatteryLowG  { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryLowB  { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryHighR { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryHighG { get; set; } = 0xFF;
        [XmlAttribute] public byte LightbarBatteryHighB { get; set; } = 0x00;
        [XmlArray("LightbarPalette")]
        [XmlArrayItem("Color")]
        public LightbarPaletteEntryData[] LightbarPalette { get; set; }
        /// <summary>Dedicated palette for the InputReactive = Cycle overlay, separate from
        /// the ColorCycle palette above. Null on pre-split saves — load seeds it from
        /// <see cref="LightbarPalette"/> so existing setups keep their colors.</summary>
        [XmlArray("LightbarInputReactivePalette")]
        [XmlArrayItem("Color")]
        public LightbarPaletteEntryData[] LightbarInputReactivePalette { get; set; }
        [XmlAttribute] public int LightbarInputHoldMs { get; set; } = 0;
        [XmlAttribute] public int LightbarInputDecayMs { get; set; } = 600;
        [XmlAttribute] public bool LightbarInputRandomize { get; set; } = true;

        /// <summary>Input-reactive overlay variant (v3.2+). Independent
        /// of <see cref="LightbarMode"/> so users can layer a reactive
        /// flash over a static / animated base. Defaults to Off so
        /// older saves load with no behavior change.</summary>
        [XmlAttribute] public InputReactiveMode InputReactiveMode { get; set; } = InputReactiveMode.Off;

        /// <summary>Lighting schema revision (#191 follow-up). 0 = the
        /// save predates the PlayerNumber default, when Off doubled as
        /// "unset": the loader lifts Off to PlayerNumber for both
        /// LightbarMode and PlayerLedMode and still runs the v3.0
        /// LightbarEnabled / AudioLightbarEnabled fallback. 1 = the
        /// save wrote PlayerNumber-aware values: Off is a deliberate
        /// hard-off and every mode is taken literally. The enum
        /// defaults above stay at Off so attribute-absent old saves
        /// resolve through the same rev-0 path.</summary>
        [XmlAttribute] public int LightingRev { get; set; }

        /// <summary>Per-press flash color used by
        /// <see cref="InputReactiveMode.Fixed"/>. Kept separate from
        /// LightbarRed/Green/Blue so the base mode (Static / Breathing /
        /// etc.) and the reactive flash can each pick independent
        /// colors. Defaults to white.</summary>
        [XmlAttribute] public byte InputReactiveR { get; set; } = 0xFF;
        [XmlAttribute] public byte InputReactiveG { get; set; } = 0xFF;
        [XmlAttribute] public byte InputReactiveB { get; set; } = 0xFF;
    }

    /// <summary>Serializable mirror of <see cref="LightbarPaletteEntry"/>.
    /// Plain struct: three byte XmlAttributes per Color element.</summary>
    public class LightbarPaletteEntryData
    {
        [XmlAttribute] public byte R { get; set; }
        [XmlAttribute] public byte G { get; set; }
        [XmlAttribute] public byte B { get; set; }
    }
}
