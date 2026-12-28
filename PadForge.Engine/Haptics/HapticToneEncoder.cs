using System;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// Pure tone-encoder cores for issue #147 (HD haptic tones through Nintendo
    /// Switch HD Rumble and Steam Controller actuators). These turn a (frequency,
    /// amplitude/duration) request into the exact wire bytes each device's single
    /// LRA expects. They are deterministic and side-effect free so they can be
    /// unit-tested against the reference implementations without hardware.
    ///
    /// The streaming sink that pages a decoded-audio tone series through these per
    /// rumble tick (the AudioPassthroughService extension) is the remaining,
    /// hardware-gated part of M1; these cores are its foundation.
    ///
    /// Fidelity ceiling: a single actuator plays a tone with an amplitude
    /// envelope, not PCM. Beeps, alerts, and melodic cues land. Speech/music do
    /// not. Bytes are facts from BSD/MIT/unlicensed references; the C# is original.
    /// </summary>
    public static class HapticToneEncoder
    {
        // ─────────────────────────────────────────────────────────────
        //  Joy-Con / Switch Pro HD Rumble (output report 0x10 payload)
        //  Ground truth: joycon-singer rumble.h encode_rumble(), cross-
        //  checked against Nintendo_Switch_Reverse_Engineering
        //  rumble_data_table.md. Closed-form log2 encoding.
        // ─────────────────────────────────────────────────────────────

        public const float JoyConFreqMin = 41.0f;
        public const float JoyConFreqMax = 626.0f;
        public const float JoyConAmpMax = 0.8f;

        /// <summary>Neutral (silent) 4-byte rumble half: {0x00,0x01,0x40,0x40}
        /// (RUMBLE_NEUTRAL, rumble.h:10). The unused half of a single Joy-Con's
        /// packet carries this.</summary>
        public static byte[] JoyConNeutral() => new byte[] { 0x00, 0x01, 0x40, 0x40 };

        /// <summary>Octave-folds a frequency into the LF band [41, 626] Hz so an
        /// out-of-range note keeps its pitch class instead of clipping
        /// (fold_frequency, rumble.h:27-32).</summary>
        public static float FoldJoyConFrequency(float freq)
        {
            // NaN and infinity have no pitch class. Fold them to the band floor:
            // +Infinity would otherwise spin forever (Inf * 0.5f == Inf keeps
            // the upper loop's condition true), and NaN slips past every
            // comparison (all are unordered-false) and would propagate a
            // non-finite value into MathF.Log2 and a garbage byte. The reference
            // fold_frequency (rumble.h:27-32) has the same latent +Inf spin; the
            // guard is the deliberate divergence that keeps it bounded.
            if (float.IsNaN(freq) || float.IsInfinity(freq) || freq <= 0.0f) return JoyConFreqMin;
            while (freq < JoyConFreqMin) freq *= 2.0f;
            while (freq > JoyConFreqMax) freq *= 0.5f;
            return freq;
        }

        /// <summary>Encodes one (frequency Hz, amplitude 0..1) tone into the
        /// 4-byte Joy-Con rumble group, after encode_rumble (rumble.h:87-113).
        /// Amplitude 0 is the neutral group. A tone of 80 Hz or less plays an
        /// octave up in the high band, where encode_rumble wraps.</summary>
        public static byte[] EncodeJoyConRumble(float freqHz, float amp)
        {
            // Silence has no pitch. joycon-singer sends the stop group for a
            // channel at amplitude 0 too (main_pc.cpp:222-226).
            if (!(amp > 0.0f)) return JoyConNeutral();
            freqHz = FoldJoyConFrequency(freqHz);
            if (amp > JoyConAmpMax) amp = JoyConAmpMax;

            // Frequency: enc_freq = round(log2(freq/10) * 32). Computed in
            // float32 with MathF.Log2 and MathF.Round, NOT Math.Log2 (double),
            // to be bit-faithful to the proven-on-hardware reference
            // rumble.h:95 (roundf(log2f(...) * 32.0f), all float). A double log2
            // of the same input diverges from the reference by one enc_freq step
            // at a thin set of boundary frequencies, shifting the wire pitch one
            // quantization step. MidpointRounding.AwayFromZero matches C roundf
            // (round half away from zero, not C# default banker's ToEven).
            byte encFreq = (byte)MathF.Round(MathF.Log2(freqHz / 10.0f) * 32.0f, MidpointRounding.AwayFromZero);

            // The high band's codes run from 0x0004 to 0x01FC, 82 to 1253 Hz
            // (rumble_data_table.md:21 and :93). It has none for a tone of 80 Hz
            // or less, so such a tone plays there one octave up, which is 0x20
            // codes, and the low band keeps its own pitch. Without the octave the
            // subtraction goes below zero and sets every amplitude bit: 41 Hz
            // came out as 654 Hz at a strength the table calls unsafe for the
            // actuator (:329 and :359).
            int encHigh = encFreq <= 0x60 ? encFreq + 0x20 : encFreq;
            ushort hf = (ushort)((encHigh - 0x60) * 4);
            byte lf = (byte)(encFreq - 0x40);

            // Amplitude: two log segments, dead below 0.12. The second segment
            // log2(amp*17)*16 is only non-negative for amp >= 1/17 (~0.0588),
            // so the threshold MUST sit above that or a quiet tone computes a
            // negative enc_amp that the (byte) cast wraps to a near-max value
            // (quietest tones play loudest). rumble.h:103 uses 0.012f, but that
            // value lands inside the negative-garbage band; the
            // Nintendo_Switch_Reverse_Engineering rumble_data_table.md:30 value
            // 0.12f is authoritative for this threshold because it is the one
            // that keeps the formula in its valid domain. The float32 path
            // itself still matches rumble.h:102/104. The Max(0, .) is a
            // belt-and-suspenders clamp so a negative round can never wrap.
            byte encAmp = 0;
            if (amp > 0.23f)
                encAmp = (byte)Math.Max(0f, MathF.Round(MathF.Log2(amp * 8.7f) * 32.0f, MidpointRounding.AwayFromZero));
            else if (amp > 0.12f)
                encAmp = (byte)Math.Max(0f, MathF.Round(MathF.Log2(amp * 17.0f) * 16.0f, MidpointRounding.AwayFromZero));

            ushort hfAmp = (ushort)(encAmp * 2);
            byte lfAmp = (byte)((encAmp >> 1) + 0x40);

            return new byte[]
            {
                (byte)(hf & 0xFF),
                (byte)(((hf >> 8) & 0xFF) | (hfAmp & 0xFF)),
                (byte)(lf | ((lfAmp << 7) & 0x80)),
                (byte)(lfAmp >> 1),
            };
        }

        /// <summary>Converts a MIDI note number to its frequency in Hz
        /// (midi_note_to_freq, rumble.h). Convenience for melodic cues.</summary>
        public static float MidiNoteToFrequency(int note)
            => 440.0f * (float)Math.Pow(2.0, (note - 69) / 12.0);

        // ─────────────────────────────────────────────────────────────
        //  Steam Controller 2015 (feature report 0x8F, 64-byte blob)
        //  Ground truth: SteamControllerSinger main.cpp:100-134.
        // ─────────────────────────────────────────────────────────────

        /// <summary>Period-to-command scale (STEAM_CONTROLLER_MAGIC_PERIOD_RATIO,
        /// main.cpp:14). periodCommand = period_seconds * this.</summary>
        public const double SteamMagicPeriodRatio = 495483.0;

        /// <summary>Encodes a square-wave tone for the Steam Controller 2015
        /// haptic into the 64-byte <c>0x8F</c> feature blob. <paramref name="haptic"/>
        /// 0 = right, 1 = left. <paramref name="durationSeconds"/> &lt; 0 sustains
        /// (repeat 0x7FFF). Mirrors SteamController_PlayNote.
        ///
        /// Note: the reference splits the 16-bit period and repeat values with
        /// <c>% 0xFF</c> / <c>/ 0xFF</c>, not <c>0x100</c> / <c>&gt;&gt; 8</c>. This
        /// is a real protocol quirk (the split desyncs from a clean low/high byte at
        /// byte boundaries), but it is confirmed byte-identical to the proven
        /// SteamControllerSinger main.cpp:129-134 on all six bytes (e.g. period
        /// 0x0166 = 358: % 0xFF gives LSB 0x67 where 0x100 would give 0x66).
        /// Do not "fix" it to 0x100; that would diverge from the only
        /// same-transport reference.</summary>
        public static byte[] EncodeSteamClassic(float freqHz, double durationSeconds, int haptic = 0)
        {
            var blob = new byte[64];
            blob[0] = 0x8F;
            blob[1] = 0x07;

            // NOTE_STOP: the reference does not zero the blob. It sets note 0
            // (midiFrequency[0] = 8.1758 Hz) and duration 0, then falls through
            // the same encode path, so the note-0 period is still written and
            // only the repeat count is zeroed (main.cpp:114-134). Reproduce that
            // exactly: a stop is "this tone, repeated zero times", not a blank
            // packet. Use the same 8.1758 Hz note-0 frequency.
            if (!float.IsFinite(freqHz) || freqHz <= 0f)
            {
                freqHz = 8.1758f;
                durationSeconds = 0.0;
            }

            double period = 1.0 / freqHz;
            // Clamp before the ushort narrowing (round 33, S7): below
            // ~7.6 Hz the period command exceeds 65535 and the raw cast
            // wraps to arbitrary wire bytes. 65535 = the lowest tone the
            // 16-bit field can express, the honest floor.
            double pc = period * SteamMagicPeriodRatio;
            ushort periodCommand = pc >= 65535.0 ? (ushort)65535 : (ushort)pc;
            double rc = durationSeconds >= 0.0 ? durationSeconds / period : -1.0;
            ushort repeatCount = rc < 0.0
                ? (ushort)0x7FFF
                : rc >= 65535.0 ? (ushort)65535 : (ushort)rc;

            blob[2] = (byte)haptic;
            blob[3] = (byte)(periodCommand % 0xFF); // LSB pulse-high
            blob[4] = (byte)(periodCommand / 0xFF); // MSB pulse-high
            blob[5] = (byte)(periodCommand % 0xFF); // LSB pulse-low (square: same period)
            blob[6] = (byte)(periodCommand / 0xFF); // MSB pulse-low
            blob[7] = (byte)(repeatCount % 0xFF);   // LSB repeat
            blob[8] = (byte)(repeatCount / 0xFF);   // MSB repeat
            return blob;
        }

        // ─────────────────────────────────────────────────────────────
        //  Steam Controller 2015 / Deck one-shot haptic pulse (0x8F)
        //  for touchpad swipe ticks (discussion #219).
        //  Ground truth: DS4MapperTest's TouchpadCircular feedback path,
        //  the working per-detent haptic on this hardware. Its packet
        //  builder (SteamControllerDevice.cs PrepareHapticsData,
        //  :404-489) writes PT_FEEDBACK 0x8F, PL 0x07, position
        //  (HAPTIC_POS_LEFT = 0x01, HAPTIC_POS_RIGHT = 0x00, :101-102),
        //  then amplitude u16 LE, period u16 LE, count u16 LE. Fields
        //  match Valve's MsgFireHapticPulse (SDL controller_structs.h
        //  :72-80: which_pad, pulse_duration, pulse_interval,
        //  pulse_count). This encoder leaves the trailing dBgain and
        //  priority at zero, and a 2015 pad's send path fills them with
        //  StampSteam2015Gain below. The
        //  side codes agree with SteamControllerSinger's own comment
        //  ("Trackpad select : 0x01 = left, 0x00 = right", main.cpp:102).
        //  Unlike the tone path above, the reference writes clean
        //  little-endian u16s (no % 0xFF quirk), so this encoder does too.
        // ─────────────────────────────────────────────────────────────

        /// <summary>0x8F which_pad code for the LEFT actuator
        /// (DS4MapperTest SteamControllerDevice.cs:101).</summary>
        public const byte SteamPulsePadLeft = 0x01;

        /// <summary>0x8F which_pad code for the RIGHT actuator
        /// (DS4MapperTest SteamControllerDevice.cs:102).</summary>
        public const byte SteamPulsePadRight = 0x00;

        /// <summary>Fixed pulse off-time in µs. DS4MapperTest sends
        /// period_command = 600 for every active feedback pulse
        /// (SteamControllerDevice.cs:455).</summary>
        public const int SteamPulseOffTimeUs = 600;

        /// <summary>Intensity → pulse on-time in µs: (1200 − 200) ×
        /// ratio + 200, DS4MapperTest SteamControllerDevice.cs:433. The
        /// 2015 pulse encodes strength as on-duration.</summary>
        public static int SteamPulseOnTimeUs(float amp)
        {
            if (amp < 0f) amp = 0f;
            if (amp > 1f) amp = 1f;
            return (int)((1200 - 200) * amp + 200);
        }

        /// <summary>Encodes one one-shot haptic pulse for a Steam
        /// Controller 2015 / Steam Deck actuator into the 64-byte 0x8F
        /// feature blob (report id prepended by the caller's send path,
        /// same as <see cref="EncodeSteamClassic"/>).</summary>
        public static byte[] EncodeSteamClassicPulse(byte whichPad, int onTimeUs, int offTimeUs, int count)
        {
            if (onTimeUs < 0) onTimeUs = 0;
            if (onTimeUs > 0xFFFF) onTimeUs = 0xFFFF;
            if (offTimeUs < 0) offTimeUs = 0;
            if (offTimeUs > 0xFFFF) offTimeUs = 0xFFFF;
            if (count < 0) count = 0;
            if (count > 0x7FFF) count = 0x7FFF;

            var blob = new byte[64];
            blob[0] = 0x8F;               // PT_FEEDBACK
            blob[1] = 0x07;               // PL_FEEDBACK
            blob[2] = whichPad;           // 0x01 left, 0x00 right
            blob[3] = (byte)(onTimeUs & 0xFF);
            blob[4] = (byte)(onTimeUs >> 8);
            blob[5] = (byte)(offTimeUs & 0xFF);
            blob[6] = (byte)(offTimeUs >> 8);
            blob[7] = (byte)(count & 0xFF);
            blob[8] = (byte)(count >> 8);
            return blob;
        }

        // ─────────────────────────────────────────────────────────────
        //  Steam Controller 2015: the whole MsgFireHapticPulse (#621)
        //  Valve's message for 0x8F (SDL steam/controller_structs.h:72-80,
        //  packed by the pragma at :24) carries which_pad, pulse_duration,
        //  pulse_interval and pulse_count, then short dBgain and unsigned
        //  char priority. The encoders above stop after pulse_count, the
        //  short form, which leaves the gain unset. Linux's hid-steam
        //  documents the gain as decibels "ranging from -24 to +6"
        //  (drivers/hid/hid-steam.c:487), and the SDL fork's rumble sends
        //  +6 since hifihedgehog/SDL#64. The 2015 pad's only haptic command
        //  is 0x8F: Valve's list puts 0xEA and 0xEB under "Deck only"
        //  (controller_constants.h:108-110).
        // ─────────────────────────────────────────────────────────────

        /// <summary>The gain in dB every 0x8F pulse to a 2015 Steam
        /// Controller carries: +6, the top of hid-steam's documented
        /// range, the same gain the SDL fork's rumble sends.</summary>
        public const sbyte Steam2015PulseGainDb = 6;

        /// <summary>The payload length of the whole MsgFireHapticPulse:
        /// which_pad 1, pulse_duration 2, pulse_interval 2, pulse_count 2,
        /// dBgain 2, priority 1.</summary>
        public const byte SteamFullPulseLength = 0x0A;

        /// <summary>Turns a 0x8F blob (the 64 bytes after the report ID)
        /// into the whole MsgFireHapticPulse for a 2015 Steam Controller:
        /// length 0x0A, dBgain <see cref="Steam2015PulseGainDb"/> little-endian
        /// in bytes 9 and 10, priority HAPTIC_PULSE_NORMAL (0) in byte 11.
        /// The pad, on, off and count fields stay as they are. A blob that is
        /// not 0x8F, or too short to hold the priority, is left alone. The
        /// bytes 06 00 00 read +6 dB at normal priority whether the firmware
        /// takes the gain as one byte, as hid-steam sends it, or as Valve's
        /// two-byte field.</summary>
        public static void StampSteam2015Gain(Span<byte> blob)
        {
            if (blob.Length < 12 || blob[0] != 0x8F) return;
            short gain = Steam2015PulseGainDb;
            blob[1] = SteamFullPulseLength;
            blob[9] = (byte)(gain & 0xFF);
            blob[10] = (byte)((gain >> 8) & 0xFF);
            blob[11] = 0; // HAPTIC_PULSE_NORMAL (controller_constants.h:549)
        }

        // ─────────────────────────────────────────────────────────────
        //  Steam Controller 2026 / Triton (OUTPUT report 0x83, 10 bytes)
        //
        //  The Triton does NOT speak the 2015 classic 0x8f TriggerHapticPulse
        //  FEATURE report. Two independent references agree: Valve's own SDL
        //  driver (SDL_hidapi_steam_triton.c) drives its actuators only through
        //  OUTPUT reports and never sends 0x8f, and OpenPuck (haptics.cpp, whose
        //  comments are marked "CONFIRMED from real Windows USB captures of the
        //  Valve puck") uses output reports 0x80 (rumble) / 0x82 (click) / 0x87
        //  (settings), also never 0x8f.
        //
        //  The Triton's tone generator is ID_OUT_REPORT_HAPTIC_LFO_TONE = 0x83
        //  (SDL steam/controller_structs.h:229), payload MsgHapticLfoTone
        //  (controller_structs.h:193-202, #pragma pack(1)):
        //    side u8 | gain_db i8 | frequency u16 | duration_ms u16 |
        //    lfo_freq u16 | lfo_depth u8        -> 9 bytes + 1 report-id = 10
        //    (HID_HAPTIC_LFO_TONE_REPORT_BYTES, the #def includes the OR id).
        //  The "side" byte is the actuator index 0,1,3,4 (not a bitmask), per
        //  SteamHapticsSinger main.cpp:255-259. The byte layout is reference-grounded
        //  and runtime-confirmed audible. The remaining open part is per-actuator
        //  tuning fidelity, not whether it makes sound.
        // ─────────────────────────────────────────────────────────────

        /// <summary>The Triton's four addressable LRAs, by actuator index. Per
        /// SteamHapticsSinger main.cpp:255-259, the 4 channels map to haptic ids
        /// 0,1,3,4 (the 0x83 byte-1 field): 0/1 = trackpads, 3/4 = grips. (Index 2
        /// is skipped by the reference's <c>haptic + (haptic &gt;&gt; 1)</c> map.)</summary>
        public static readonly int[] TritonActuators = { 0, 1, 3, 4 };

        /// <summary>The SERIALIZED-DELIVERY tone set (wired 0x1302 AND the
        /// Proteus/Nereid puck 0x1304/0x1305): one trackpad + one grip.
        /// The puck relays one message per RF poll turn, so its quads arrive
        /// spread out and garble like the wired quad (owner bench
        /// 2026-07-27); only batched direct BLE renders quads clean.
        /// Standalone-probe verdict (2026-07-27, owner-heard, PadForge/SDL/Steam
        /// all out of the process, SteamHapticsSinger's exact bytes and write
        /// style): four simultaneous actuators garble over USB whether the arms
        /// are back-to-back or paced, a single actuator is clean but quiet, and
        /// this pad+grip pair is clean and loud enough -- with garbled quads on
        /// both sides of it in the same run. Four-tone wired is firmware-
        /// unstable regardless of sender; the pair is the proven wired shape.
        /// BLE keeps all four (hardware-clean there).</summary>
        public static readonly int[] TritonActuatorsWired = { 0, 3 };

        public static bool TritonIsGrip(int haptic) => haptic > 2;

        // SteamHapticsSinger's per-note drive-frequency tables (main.cpp:36-37). The
        // reference drives trackpad = TritonTrackpadHz[n] and grip = TritonGripHz[n]
        // for the SAME note, and the two actuators sound matched on hardware. These are
        // the proven grip/trackpad pitch relationship verbatim -- a grip needs a higher
        // drive than a trackpad for the same pitch, and the exact ratio is per-note
        // (it runs ~1.027 low, ~1.024 mid, ~1.016 high), NOT a single constant.
        private static readonly ushort[] TritonTrackpadHz = new ushort[128]
        {
            0, 9, 9, 10, 10, 11, 12, 12, 13, 14, 15, 15, 16, 17, 18, 19,
            21, 22, 23, 24, 26, 28, 29, 31, 33, 35, 37, 39, 41, 44, 46, 49,
            52, 55, 58, 62, 65, 69, 73, 78, 82, 87, 92, 98, 104, 110, 117, 123,
            131, 139, 147, 156, 165, 175, 185, 196, 208, 220, 233, 247, 261, 276, 293, 310,
            328, 349, 369, 391, 414, 439, 466, 493, 522, 552, 584, 621, 658, 696, 738, 781,
            828, 877, 929, 985, 1043, 1105, 1171, 1240, 1314, 1392, 1475, 1562, 1655, 1754, 1858, 1969,
            2085, 2209, 2340, 2480, 2627, 2784, 2949, 3124, 3311, 3507, 3716, 3938, 4173, 4422, 4686, 4965,
            5261, 5575, 5907, 6259, 6632, 7027, 7446, 7889, 8359, 8857, 9384, 9943, 10535, 11162, 11827, 12531
        };

        private static readonly ushort[] TritonGripHz = new ushort[128]
        {
            0, 10, 10, 11, 11, 12, 13, 13, 14, 15, 16, 16, 17, 18, 19, 20,
            22, 23, 24, 25, 27, 29, 30, 32, 34, 36, 38, 40, 42, 45, 47, 50,
            53, 56, 59, 63, 66, 70, 75, 80, 84, 89, 94, 100, 107, 113, 120, 126,
            134, 142, 151, 160, 169, 179, 189, 200, 213, 226, 239, 253, 267, 283, 300, 318,
            336, 357, 377, 399, 423, 449, 477, 505, 535, 566, 598, 636, 674, 713, 756, 800,
            848, 898, 951, 1008, 1068, 1131, 1199, 1270, 1345, 1425, 1510, 1600, 1693, 1792, 1897, 2008,
            2125, 2249, 2381, 2521, 2669, 2826, 2992, 3168, 3354, 3552, 3761, 3983, 4218, 4467, 4731, 5010,
            5306, 5620, 5952, 6304, 6677, 7072, 7491, 7934, 8404, 8902, 9429, 9988, 10580, 11207, 11872, 12576
        };

        /// <summary>Grip-LRA drive frequency that perceives the SAME pitch as a trackpad
        /// driven at <paramref name="trackpadHz"/>. The reference establishes the
        /// matched pairs (trackpad = TritonTrackpadHz[n], grip = TritonGripHz[n]), so the
        /// exact grip drive is the piecewise-linear image of trackpadHz under that map.
        /// This reproduces the proven grip/trackpad pitch relationship at EVERY frequency
        /// (the inter-actuator beat is ~0 at every tabulated point), not a constant
        /// approximation that only fits one band.</summary>
        public static float TritonGripDriveHz(float trackpadHz)
        {
            var tr = TritonTrackpadHz; var rb = TritonGripHz;
            int last = tr.Length - 1;
            if (trackpadHz <= tr[1]) return trackpadHz * ((float)rb[1] / tr[1]);          // below 9 Hz: low-end ratio
            if (trackpadHz >= tr[last]) return trackpadHz * ((float)rb[last] / tr[last]);  // above 12.5 kHz: end ratio
            int lo = 1;
            for (int i = 1; i < last; i++)
                if (tr[i] <= trackpadHz && trackpadHz < tr[i + 1]) { lo = i; break; }
            int hi = lo + 1;
            float span = tr[hi] - tr[lo];
            if (span <= 0f) return rb[lo];
            float t = (trackpadHz - tr[lo]) / span;
            return rb[lo] + (rb[hi] - rb[lo]) * t;
        }

        /// <summary>Encodes one (frequency Hz, amplitude 0..1) tone for ONE Triton
        /// actuator into the 10-byte <c>0x83</c> LFO-tone OUTPUT report, byte for
        /// byte against SteamHapticsSinger's Triton path (main.cpp:252-285):
        /// byte1 = actuator index, byte2 = <c>gain_db</c> (signed int8 dB), freq
        /// u16 LE, duration 0x7FFF = sustain. amp&lt;=0 or freq&lt;=0 emits the
        /// reference stop form (byte2 = 0x80 silent, byte6 = 0x80). Drive every
        /// actuator with its own report. The firmware addresses one LRA per command.
        ///
        /// gain_db is dB, NOT a linear velocity. SteamHapticsSinger's proven default
        /// (directVel = false, main.cpp:51) sends the per-note gain CURVE, and the
        /// shipped Triton curves are all zero (DEFAULT_GAIN = 0, main.cpp:24) -- so
        /// the audible reference level is 0 dB = unity. amp tracks the envelope BELOW
        /// 0 dB (20*log10(amp)), never positive. Positive dB drives the firmware
        /// limiter into harsh clipping. The directVel velocity*255/127-128 path, which
        /// hits +127, is a non-default experimental flag, not the song-playing one.</summary>
        public static byte[] EncodeTritonTone(int haptic, float freqHz, float amp)
        {
            var b = new byte[10];
            b[0] = 0x83;              // ID_OUT_REPORT_HAPTIC_LFO_TONE
            b[1] = (byte)haptic;      // actuator index (0,1,3,4)

            if (amp <= 0f || freqHz <= 0f)
            {
                b[2] = 0x80;          // gain -128 = silent (reference stop form)
                b[6] = 0x80;
                return b;
            }

            if (amp > 1f) amp = 1f;
            b[2] = (byte)(sbyte)AmpToGainDb(amp);   // 0 dB at amp=1, floored at -40

            // Frequency: the SDL struct (controller_structs.h MsgHapticLfoTone) is a
            // uint16 LE in Hz. Use exact LE (the firmware reads LE). The reference's
            // freq%0xFF / freq/0xFF split is a propagated SteamControllerSinger quirk
            // that is ~1 Hz off and inaudible, so the exact form is preferred.
            // Grips are driven through the per-note Tr->Rb map so they sound the same
            // pitch as the trackpads (midiFrequencyRb vs midiFrequencyTr, main.cpp:36-37).
            float driveHz = TritonIsGrip(haptic) ? TritonGripDriveHz(freqHz) : freqHz;
            ushort f = driveHz > 65535f ? (ushort)65535 : (ushort)driveHz;
            b[3] = (byte)(f & 0xFF);
            b[4] = (byte)(f >> 8);

            b[5] = 0xFF; b[6] = 0x7F; // duration 0x7FFF = sustain (re-armed on note edges)
            b[7] = 0; b[8] = 0;       // lfo_freq = 0
            b[9] = 0;                 // lfo_depth = 0 (pure tone, no tremolo)
            return b;
        }

        /// <summary>The Triton zero-rumble command: report 0x80
        /// (ID_OUT_REPORT_HAPTIC_RUMBLE) with the whole payload zero, byte-identical
        /// to SDL's HIDAPI_DriverSteamTriton_RumbleJoystick with both speeds 0
        /// (SDL_hidapi_steam_triton.c: type 0, intensity 0, left/right speed 0,
        /// gain 0). BLE ONLY: sent before arming a fresh tone cue because a plain
        /// rumble write is what cleared the haptic engine's wedged state on real
        /// hardware over BLE (observed 2026-07-01). NEVER send on the wired pad
        /// (PID 0x1302): the owner-benched 2026-07-27 matrix showed a zero 0x80,
        /// leading OR trailing, leaves wired firmware garbling the next 0x83 cue.
        /// No reference mixes 0x80 with 0x83 on one pad; only BLE tolerates it.</summary>
        public static byte[] EncodeTritonRumbleClear()
        {
            var b = new byte[10];
            b[0] = 0x80; // ID_OUT_REPORT_HAPTIC_RUMBLE, payload all zero
            return b;
        }

        // ─────────────────────────────────────────────────────────────
        //  Triton named haptic command (OUTPUT report 0x82, 4 bytes):
        //  touchpad swipe ticks (discussion #219) and clicks (#622).
        //  Layout is Valve's MsgHapticCommand (SDL fork
        //  steam/controller_structs.h:186-190: side u8, command u8,
        //  gain_db i8), which SDL's Triton driver sends as an output
        //  report (SDL_hidapi_steam_triton.c:651). The command is Valve's
        //  haptic_type_t (controller_structs.h:86-95): 1 tick, 2 click.
        //  The side is an index, not a mask: 0 is the left pad's actuator,
        //  1 the right pad's and 2 both (sc26re app/src/haptics.c:548-569,
        //  sc2-research docs/HAPTICS.md:14, and SteamlessController's
        //  hardware fix cb6b1f3, "this firmware is 0 = left / 1 = right").
        //  The 0x01 / 0x02 / 0x03 mask in the comment at
        //  controller_structs.h:106 belongs to the Deck's 0xEA
        //  MsgTriggerHaptic. Read as an index it played a left-pad tick on
        //  the right pad and a right-pad tick on both (#622).
        //  Gains are dB, clamped by the pad to -23..+24 (steam-controller-
        //  stuff readme.md:99). The ceilings are sc26re's lizard-mode
        //  levels, the pad's own feel: +2 dB for a tick and +6 dB for a
        //  click (haptics.c:30-31). Steam sends -3 and -14
        //  (libvirtualgamepad sc26_usb.h:278) and SteamlessController 0
        //  and 0 (SteamController.cpp:477-493), both below the ceilings.
        // ─────────────────────────────────────────────────────────────

        /// <summary>0x82 side index of the left pad's actuator.</summary>
        public const byte TritonSideLeftPad = 0;

        /// <summary>0x82 side index of the right pad's actuator.</summary>
        public const byte TritonSideRightPad = 1;

        /// <summary>Valve's HAPTIC_TYPE_TICK.</summary>
        public const byte TritonCommandTick = 1;

        /// <summary>Valve's HAPTIC_TYPE_CLICK.</summary>
        public const byte TritonCommandClick = 2;

        /// <summary>Tick gain at full intensity: sc26re's
        /// HAPTICS_LIZARD_TICK_GAIN_DB (haptics.c:30).</summary>
        public const int TritonTickCeilingDb = 2;

        /// <summary>Click gain at full intensity: sc26re's
        /// HAPTICS_LIZARD_CLICK_GAIN_DB (haptics.c:31).</summary>
        public const int TritonClickCeilingDb = 6;

        /// <summary>The lowest gain the pad takes (steam-controller-stuff
        /// readme.md:99).</summary>
        public const int TritonGainFloorDb = -23;

        /// <summary>Intensity to 0x82 gain: <paramref name="ceilingDb"/> at
        /// full intensity and 20 log10(amp) dB below it, floored at
        /// <see cref="TritonGainFloorDb"/>. Returns null for amp at or
        /// below 0: nothing is sent, since the floor still plays.</summary>
        public static int? TritonGainDb(float amp, int ceilingDb)
        {
            if (!(amp > 0f)) return null;
            if (amp > 1f) amp = 1f;
            double db = ceilingDb + 20.0 * Math.Log10(amp);
            if (db < TritonGainFloorDb) db = TritonGainFloorDb;
            return (int)Math.Round(db, MidpointRounding.AwayFromZero);
        }

        /// <summary>Encodes one 0x82 MsgHapticCommand for one pad.
        /// <paramref name="side"/> is <see cref="TritonSideLeftPad"/> or
        /// <see cref="TritonSideRightPad"/>, and <paramref name="command"/>
        /// is <see cref="TritonCommandTick"/> or
        /// <see cref="TritonCommandClick"/>.</summary>
        public static byte[] EncodeTritonHapticCommand(byte side, byte command, int gainDb)
        {
            if (gainDb < sbyte.MinValue) gainDb = sbyte.MinValue;
            if (gainDb > sbyte.MaxValue) gainDb = sbyte.MaxValue;
            return new byte[]
            {
                0x82,                // ID_OUT_REPORT_HAPTIC_COMMAND
                side,                // side index
                command,             // haptic_type_t
                (byte)(sbyte)gainDb,
            };
        }

        /// <summary>Maps amplitude 0..1 to the Steam haptic <c>gain_db</c> field: 0 dB
        /// at amp=1 (unity, the proven reference ceiling), 20*log10(amp) below, floored
        /// at -40 dB. Never positive -- positive dB drives the firmware limiter into
        /// clipping. Shared by the Triton (0x83) and Deck (0xEA) gain bytes.</summary>
        public static int AmpToGainDb(float amp)
        {
            if (amp <= 0f) return -128;          // silent
            if (amp > 1f) amp = 1f;
            double db = 20.0 * Math.Log10(amp);  // amp=1 -> 0 dB
            if (db > 0.0) db = 0.0;
            if (db < -40.0) db = -40.0;
            return (int)Math.Round(db, MidpointRounding.AwayFromZero);
        }

        // ─────────────────────────────────────────────────────────────
        //  Steam Deck (Jupiter, PID 0x1205). The built-in controller is the Steam
        //  Controller's 0x8F path: SteamControllerSinger opens 0x1205 (main.cpp:58)
        //  and drives it with the SAME SteamController_PlayNote 0x8F square wave as
        //  the wired pad, with a real period frequency (README: "the Steam Deck is
        //  also supported... very similar to the Steam Controller"). So the Deck
        //  reuses EncodeSteamClassic above -- there is no separate Deck encoder.
        //
        //  The removed 0xEA path came from SteamHapticsSinger's Jupiter report, whose
        //  frequency table was a stub (midiFrequencyDk = {440,0,0...}, main.cpp:35),
        //  so it never played a real note. SDL's Deck driver
        //  (SDL_hidapi_steamdeck.c) uses 0xEB for amplitude RUMBLE, not tones. The
        //  proven tone path is 0x8F.
        // ─────────────────────────────────────────────────────────────

        // ─────────────────────────────────────────────────────────────
        //  SInput (#584): output report 0x03, command 0x01, haptics type 1.
        //  Ground truth: SINPUT-LIB-HID 8dd1e5a, the packed sinput_haptic_s
        //  (sinput_lib_protocol.c:216-261) that _sinput_protocol_haptic_process
        //  (:490-526) reads from byte 2: the type, then frequency 1,
        //  amplitude 1, frequency 2 and amplitude 2 for the left side and the
        //  same four for the right, each a little-endian uint16. HOJA-LIB-RP2040
        //  faf3cad core_sinput.c:67-82 plays it: amplitude over 65535,
        //  frequency in Hz, band 1 on its high oscillator and band 2 on its low
        //  one, both frequencies read from the LEFT side and each band's
        //  amplitude the louder side's. OpenPuck 0020aa6 mode_sinput.cpp:292-299
        //  plays amplitude only, the louder band per side on that side's motor.
        // ─────────────────────────────────────────────────────────────

        /// <summary>The SInput command report's length with its report ID:
        /// report 0x03 carries 47 bytes (SINPUT-LIB-HID sinput_lib_hid.c:123-130,
        /// SDL_hidapi_sinput.c:49).</summary>
        public const int SInputCommandLength = 48;

        /// <summary>The band a tone is folded into, the Switch HD Rumble span
        /// (41 Hz at the bottom of its low band to 1252 Hz at the top of its high
        /// one, Nintendo_Switch_Reverse_Engineering rumble_data_table.md), which
        /// HOJA's oscillators already take from the Switch 2 rumble it plays
        /// (HOJA-LIB-RP2040 ns2_ble.c:210, the same
        /// pcm_frequency_to_fixedpoint_increment).</summary>
        public const float SInputFreqMin = 41f;
        public const float SInputFreqMax = 1252f;

        /// <summary>Octave-folds a frequency into [<see cref="SInputFreqMin"/>,
        /// <see cref="SInputFreqMax"/>], keeping its pitch class, the
        /// <see cref="FoldJoyConFrequency"/> shape with the same guard against
        /// NaN, infinity and non-positive input.</summary>
        public static float FoldSInputFrequency(float freq)
        {
            if (float.IsNaN(freq) || float.IsInfinity(freq) || freq <= 0.0f) return SInputFreqMin;
            while (freq < SInputFreqMin) freq *= 2.0f;
            while (freq > SInputFreqMax) freq *= 0.5f;
            return freq;
        }

        /// <summary>Encodes one SInput type 1 haptics frame, the full 48-byte
        /// output report: the tone on band 1 of both sides, each side at its own
        /// amplitude 0..1, band 2 silent. Both sides carry the frequency even
        /// when one is silent, because HOJA reads its oscillator frequencies from
        /// the left side alone (core_sinput.c:78-79). Both amplitudes at zero is
        /// the stop: every pair zero.</summary>
        public static byte[] EncodeSInputHaptics(float freqHz, float leftAmp, float rightAmp)
        {
            var b = new byte[SInputCommandLength];
            b[0] = 0x03; // REPORT_ID_SINPUT_OUTPUT_CMDDAT (sinput_lib_protocol.c:20)
            b[1] = 0x01; // SINPUT_COMMAND_HAPTIC (:22)
            b[2] = 0x01; // type 1, frequency and amplitude pairs (:505-516)
            ushort left = SInputAmplitude(leftAmp);
            ushort right = SInputAmplitude(rightAmp);
            ushort freq = left == 0 && right == 0
                ? (ushort)0
                : (ushort)MathF.Round(FoldSInputFrequency(freqHz));
            // Left: frequency 1 at 3 and amplitude 1 at 5. Band 2, at 7 and 9, stays 0.
            b[3] = (byte)freq; b[4] = (byte)(freq >> 8);
            b[5] = (byte)left; b[6] = (byte)(left >> 8);
            // Right: frequency 1 at 11 and amplitude 1 at 13. Band 2, at 15 and 17, stays 0.
            b[11] = (byte)freq; b[12] = (byte)(freq >> 8);
            b[13] = (byte)right; b[14] = (byte)(right >> 8);
            return b;
        }

        /// <summary>An amplitude 0..1 as SInput's uint16, full scale 65535, the
        /// scale HOJA divides by (core_sinput.c:73-74). NaN reads as silence.</summary>
        public static ushort SInputAmplitude(float amp)
        {
            if (!(amp > 0f)) return 0;
            if (amp >= 1f) return ushort.MaxValue;
            return (ushort)MathF.Round(amp * ushort.MaxValue);
        }

        // Switch 2 was dropped from the #147 tone scope. No reference plays an
        // audible tone on a Switch 2 actuator: switch2-controllers/controller.py
        // defines en_tone/lf_freq/hf_freq but never sets them, and the one PC
        // project that drives Switch 2 frequency (TommyWabg/switch2-controllers-
        // windows10-gyro) uses it to shape RUMBLE feel (bass_thump vs sharp_click),
        // never en_tone, never a melody. The gen-1 Joy-Con (joycon-singer) and
        // Steam (SteamControllerSinger) tone paths above are the grounded ones.
    }
}
