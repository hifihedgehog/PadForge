using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PadForge.Engine.Haptics;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Plays macro sounds as HD-haptic TONES through Nintendo Switch HD Rumble
    /// (Joy-Con L/R, Switch Pro) and the Steam Controller 2015 haptic actuator
    /// (issue #147). The Valve/Nintendo analogue of the Sony speaker path
    /// (<see cref="AudioPassthroughService"/>) and the Wii speaker path
    /// (<see cref="WiiSpeakerService"/>): a controller assigned to a slot becomes
    /// an output sink whose <see cref="Sink.MacroMixer"/> is returned to
    /// <see cref="SoundMacroService"/> alongside the Sony and Wii sinks, so a
    /// macro PlaySound fans out to it with no macro-layer change.
    ///
    /// SInput pads (#584) are a family too: their tone is a type 1 frequency
    /// and amplitude frame in output report 0x03 (SINPUT-LIB-HID
    /// sinput_lib_protocol.c:490-526), which SDL's SInput driver never sends.
    ///
    /// Fidelity ceiling, stated up front: a Switch HD Rumble coil and a Steam
    /// Controller actuator are single LRAs, so they play a TONE with an amplitude
    /// envelope, not PCM. Beeps, alerts, and melodic cues land. Speech and music
    /// do not. The macro mix is reduced per rumble tick to one (dominant
    /// frequency, amplitude) by <see cref="HapticToneReducer"/> and encoded by
    /// <see cref="HapticToneEncoder"/> to each device's wire bytes.
    ///
    /// Why raw HID (SDL is amplitude-only): the bundled SDL fork's Switch and
    /// Steam drivers hard-code the rumble carrier and vary only amplitude
    /// (SDL_hidapi_switch.c ActuallyRumble; SDL_hidapi_steam.c RumbleJoystick
    /// since fork dd5b61525a synthesizes fixed-carrier 0x8F pulse trains for
    /// #267 rumble emulation, intensity as duty cycle, still not tone
    /// playback). Tone playback needs the raw-HID writer pattern
    /// PadForge already built for the Wii speaker and the Sony speaker.
    /// Coexistence rule with that rumble emulation: both lanes end as 0x8F
    /// commands and the firmware plays ONE command per actuator, last write
    /// wins, so a tone cue supersedes an active rumble train on that
    /// actuator until the core's 2-second rumble keep-alive re-sends it.
    /// Both lanes send the whole MsgFireHapticPulse with +6 dB to a 2015
    /// pad (hifihedgehog/SDL#64 for the rumble, SteamSendBlob here, #621),
    /// so neither plays at a different gain from the other.
    ///
    /// Switch 2 is deliberately NOT here: no reference plays an audible tone on a
    /// Switch 2 actuator (controller.py defines en_tone/lf_freq/hf_freq but never
    /// sets them; the one PC project that drives Switch 2 frequency, TommyWabg's
    /// switch2-controllers fork, uses it to shape RUMBLE feel, never a melody), so
    /// the Switch 2 tone path was dropped from #147 rather than ship a tab that
    /// can never make sound.
    ///
    /// Protocol bytes are facts from the cloned references (joycon-singer
    /// rumble.h / main_pc.cpp, SteamControllerSinger main.cpp,
    /// Nintendo_Switch_Reverse_Engineering); the C# is original.
    ///
    /// Status: hardware-gated. The encoder cores are unit-tested, but the
    /// streaming sink, the PCM->tone reduction, and SDL coexistence (a raw writer
    /// racing SDL's amplitude-rumble thread on the same handle) are
    /// hypothesis-under-test until a Joy-Con / Pro / Steam controller validates
    /// them.
    /// </summary>
    internal static class HapticToneService
    {
        private const ushort NintendoVid = 0x057E;
        private const ushort ValveVid = 0x28DE;

        // Device families and the EXACT PIDs SDL sorts into each, mirrored from the
        // bundled SDL's controller_list.h (the authoritative VID/PID -> controller-type
        // table). Mirror that table rather than hand-picking PIDs, so a new transport or
        // revision of the same controller is never silently dropped (which is exactly
        // how a Triton-over-BLE Steam Controller 2026, 0x1303, got no Audio group before).
        // Protocol per family is verified against SteamHapticsSinger / SteamControllerSinger
        // / joycon-singer; same-family PIDs are the same controller over a different
        // transport (wired / BLE / dongle) and share the report format.
        private enum Family { None, JoyConL, JoyConR, Pro, JoyConPair, Steam, Steam2026, SteamDeck, SInput, FlydigiApex6 }

        private static bool IsJoyConGen1(Family f) => f == Family.JoyConL || f == Family.JoyConR || f == Family.Pro || f == Family.JoyConPair;

        private static Family FamilyOf(Engine.Data.UserDevice ud)
        {
            if (ud == null) return Family.None;
            if (ud.VendorId == NintendoVid)
            {
                switch (ud.ProdId)
                {
                    case 0x2006: return Family.JoyConL;   // Switch Joy-Con (Left)
                    case 0x2007: return Family.JoyConR;   // Switch Joy-Con (Right)
                    // Combined gen-1 Joy-Con pair (SwitchJoyConPair, controller_list.h:600).
                    // SDL combines two Joy-Cons by default (HIDAPI_COMBINE_JOY_CONS = "1",
                    // SDL_hints.h:1747), so a paired set enumerates as 0x2008. Without
                    // this it would get no Audio group. The sink opens BOTH children and
                    // drives both coils, routing the tone by the slot's commanded motor
                    // sides (#223); with one child missing it degrades to that child's
                    // coil alone (#184) until Reconcile resolves the other. In the
                    // charging grip the halves have no node of their own to open.
                    case 0x2008:
                        return BluetoothLinkHelper.IsDockedJoyConPair(ud.VendorId, ud.ProdId, ud.SdlGuid)
                            ? Family.None : Family.JoyConPair;
                    case 0x2009: return Family.Pro;       // Switch Pro Controller
                    // Switch 2 (0x2066/0x2067/0x2068/0x2069) intentionally excluded:
                    // no reference plays a tone on its actuator (see class doc).
                }
            }
            else if (ud.VendorId == ValveVid)
            {
                switch (ud.ProdId)
                {
                    // Steam Controller, 2015 gen (k_eControllerType_SteamController):
                    // CHELL 0x1101, wired D0G 0x1102, BT D0G 0x1105/0x1106, dongle 0x1142.
                    case 0x1101: case 0x1102: case 0x1105: case 0x1106: case 0x1142:
                    // SteamControllerV2 (HEADCRAB prototype) 0x1201/0x1202: no dedicated
                    // reference, so it rides the closest documented protocol (2015).
                    // Unverified on hardware; rare prototype.
                    case 0x1201: case 0x1202:
                        return Family.Steam;
                    // Steam Deck built-in (k_eControllerType_SteamControllerNeptune).
                    case 0x1205:
                        return Family.SteamDeck;
                    // Steam Controller 2026 / Triton (k_eControllerType_SteamControllerTriton):
                    // controller 0x1302, its BLE id 0x1303, Proteus dongle 0x1304, Nereid
                    // dongle 0x1305. Same controller, same report format.
                    case 0x1302: case 0x1303: case 0x1304: case 0x1305:
                        return Family.Steam2026;
                    // 0x11ff = Steam Virtual Gamepad (not real hardware) -> None.
                }
            }
            // SInput (#584), every ID SDL's SInput driver opens: its tone is a
            // type 1 frame in output report 0x03, which SDL's driver never
            // sends (it writes type 2 only, SDL_hidapi_sinput.c:760-782).
            else if (Engine.SInputControllerIdentity.IsSInput(ud.VendorId, ud.ProdId))
            {
                return Family.SInput;
            }
            // Flydigi Apex 6 Pro (#586): its grips are voice coils that take
            // samples, so the mix plays there as it is and is not reduced to
            // a tone. By the pad's own answer, since the plain Apex 6 shares
            // its IDs and has no such coils.
            else if (Flydigi.FlydigiApexService.HasVoiceCoils(ud))
            {
                return Family.FlydigiApex6;
            }
            return Family.None;
        }

        /// <summary>True when the device can play HD-haptic tones (gates the Audio
        /// group, mirrors the Sony/Wii speaker checks).</summary>
        public static bool DeviceHasHaptics(Engine.Data.UserDevice ud) => FamilyOf(ud) != Family.None;

        // ── High-tone filter (#202) ─────────────────────
        // Resolved per (slot, device) by InputService from the same
        // per-device configs as the mirror toggle. Each sink re-reads its
        // (mode, limit) pair at ~4 Hz on its own stream thread, the same
        // low-cadence idiom as the engage-config refresh. Torn reads of
        // the two ints are benign, like the rest of the file.
        internal const int ToneFilterOff = 0;
        internal const int ToneFilterCut = 1;
        internal const int ToneFilterFold = 2;
        public static Func<int, Guid, (int Mode, int LimitHz)> ToneFilterProvider { get; set; }

        /// <summary>#271 item 1: per-(slot, device) persona-haptics render.
        /// (Enabled, GainPct). When enabled, the slot's virtual-DualSense
        /// authored haptic audio (persona UAC channels 3/4) feeds this
        /// sink's mixer and renders through the sink's chain: the mono tone
        /// reducer on a tone sink, the PCM stream (PcmSource) on a
        /// PcmCapable sink. Read at the
        /// sink's ~4 Hz config cadence, like the tone filter above.</summary>
        public static Func<int, Guid, (bool Enabled, int GainPct)> PersonaHapticsProvider { get; set; }

        /// <summary>#381: per-(slot, device) low-pass cutoff in Hz for the
        /// Triton PCM haptic stream, default 250 (the requester's
        /// hardware-measured audibility threshold, deliberately tunable).
        /// Same low-cadence provider shape as the tone filter: each sink
        /// re-reads at ~4 Hz on its own stream thread.</summary>
        public static Func<int, Guid, int> TritonLowPassProvider { get; set; }

        // ── Combined-pair motor-side audio routing (discussion #223) ─────
        // The reporter holds one Joy-Con per hand and wants the HD-haptic
        // audio to follow the ACTIVE motor: left motor commanded -> left
        // Joy-Con coil plays, right motor -> right. SDL routes the combined
        // pair's rumble exactly that way (the combined driver fans both
        // values to both children, SDL_hidapi_combined.c:102-122, and each
        // child keeps only its own side: the left child zeroes
        // high_frequency_rumble, the right child zeroes
        // low_frequency_rumble, SDL_hidapi_switch.c:3289-3297), so "left
        // motor" = low frequency = left child, "right motor" = high
        // frequency = right child.
        //
        // Wired by InputService to the per-slot merged rumble snapshot
        // (InputManager.FinalVibrationStates: game + macro rumble +
        // per-device gain/swap/trigger routing, refreshed every poll tick).
        // Plain field reads on preallocated Vibration objects, no locks;
        // the pair sink's stream thread calls it once per 10 ms tick.
        public static Func<int, (bool Left, bool Right)> SlotRumbleActiveProvider { get; set; }

        /// <summary>How long a side stays hot after its motor drops. Game
        /// rumble flaps at packet rate (SDL batches Switch writes on a 30 ms
        /// cadence, RUMBLE_WRITE_FREQUENCY_MS in SDL_hidapi_switch.c), so a
        /// pulsing motor would strobe the coil audio without a hold. Same
        /// value as <see cref="HangoverMs"/>, this file's existing "quiet
        /// dips inside a cue must not break the stream" constant, because it
        /// smooths the same class of gap on the same stream.</summary>
        internal const int PairSideHoldMs = 300;

        /// <summary>The #223 side-routing decision, shared by the stream loop
        /// and the unit tests (the HoldEngaged idiom). A side is hot while its
        /// motor is commanded and for <paramref name="holdMs"/> after it drops.
        /// NO motor commanded (or both holds expired) means BOTH coils play:
        /// audio is not rumble, and macro sounds / the system-audio mirror /
        /// remote frames arrive with no motor state at all, so motor state
        /// only steers side emphasis while a game is actually rumbling. Both
        /// motors active means both coils, matching SDL's own fan-out.</summary>
        internal static (bool Left, bool Right) ResolvePairSides(
            bool leftActive, bool rightActive, long nowMs,
            ref long leftLastMs, ref long rightLastMs, int holdMs = PairSideHoldMs)
        {
            if (leftActive) leftLastMs = nowMs;
            if (rightActive) rightLastMs = nowMs;
            bool leftHot = leftActive || (nowMs - leftLastMs) <= holdMs;
            bool rightHot = rightActive || (nowMs - rightLastMs) <= holdMs;
            if (!leftHot && !rightHot) return (true, true);
            return (leftHot, rightHot);
        }

        /// <summary>First path in <paramref name="candidates"/> that no OTHER
        /// live pair sink has already claimed. Pure so the tests can drive it:
        /// <paramref name="claimed"/> is the snapshot of every other sink's
        /// primary and second child path.</summary>
        internal static string FirstUnclaimed(List<string> candidates, HashSet<string> claimed)
        {
            if (candidates == null) return null;
            foreach (var c in candidates)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (claimed != null && claimed.Contains(c)) continue;
                return c;
            }
            return null;
        }

        /// <summary>Child paths every OTHER live pair sink currently holds.</summary>
        private static HashSet<string> ClaimedPairPaths(Sink self)
        {
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                foreach (var x in _sinks)
                {
                    if (ReferenceEquals(x, self) || x.Family != Family.JoyConPair) continue;
                    if (!string.IsNullOrEmpty(x.PairPrimaryPath)) claimed.Add(x.PairPrimaryPath);
                    if (!string.IsNullOrEmpty(x.PairSecondPath)) claimed.Add(x.PairSecondPath);
                }
            }
            return claimed;
        }

        /// <summary>Child paths this pair sink may open: the first left and the
        /// first right no other live pair sink holds. With one combined pair
        /// this is identical to the old first-match resolve. With two, the
        /// second sink gets the second pair's coils instead of stacking a
        /// second writer onto the first pair's.
        ///
        /// <para>Residual, stated plainly: nothing here proves the left it
        /// picks is the physical partner of the right it picks. SDL owns that
        /// pairing (HIDAPI_COMBINE_JOY_CONS) and exposes only the combined
        /// device, whose serial is empty, so no fact available to this layer
        /// joins a specific left to a specific right. What this does
        /// guarantee is one writer per physical Joy-Con and coils for every
        /// assigned pair.</para></summary>
        private static (string Left, string Right) ResolveUnclaimedPairChildren(Sink self)
        {
            var claimed = ClaimedPairPaths(self);
            return (FirstUnclaimed(FindHidPaths(NintendoVid, 0x2006), claimed),
                    FirstUnclaimed(FindHidPaths(NintendoVid, 0x2007), claimed));
        }

        /// <summary>Picks the combined pair's primary child (left 0x2006
        /// preferred, matching the #184 resolver order) and the second child
        /// to fan writes to. Null paths mean "not present": with neither
        /// child found the caller keeps the synthetic path, CreateFileW fails
        /// as before, and the 3 s Reconcile retry stands. With one child the
        /// sink degrades to the #184 single-coil behavior and Reconcile
        /// retries the missing child every 3 s.</summary>
        internal static (string PrimaryPath, string SecondPath, bool PrimaryIsRight)
            SelectPairChildPaths(string leftPath, string rightPath)
        {
            if (leftPath != null) return (leftPath, rightPath, false);
            if (rightPath != null) return (rightPath, null, true);
            return (null, null, false);
        }

        /// <summary>The #202 high-tone transform, shared by the stream loop
        /// and the unit tests (the HoldEngaged idiom). Applies Cut or Fold
        /// to one reduced (pitch, amplitude) pair. <paramref name="lastPassHz"/>
        /// carries the last pitch that left the filter with real amplitude:
        /// Cut re-emits it because the pitch-only 0x8F square (SC 2015 +
        /// Deck) never reads amp, and while other audio keeps the stream
        /// alive a cut tick carrying the beep pitch would re-arm the
        /// full-strength square at the very frequency the user cut.
        /// Non-finite pitches skip the fold: +Inf would halve forever
        /// (same guard as FoldJoyConFrequency, HapticToneEncoder.cs).</summary>
        internal static (float ToneHz, float Amp) ApplyToneFilter(
            int mode, int limitHz, float toneHz, float amp,
            ref float lastPassHz, ref bool aboveLatch)
        {
            // Silence resets the boundary latch so unrelated content that
            // starts later is judged fresh. Cut's own zeroed output never
            // reaches here (amp is the INPUT loudness). The filter itself
            // still runs on amp-0 ticks: the reducer can hold a pitch at
            // zero loudness, and the pitch-only 0x8F square would re-arm at
            // an unfolded above-limit pitch during the hangover window if a
            // silent tick bypassed the fold.
            if (amp <= 0f) aboveLatch = false;
            if (mode == ToneFilterOff)
            {
                aboveLatch = false;
            }
            else if (!float.IsNaN(toneHz) && !float.IsInfinity(toneHz))
            {
                int limit = Math.Clamp(limitHz, 100, 1300);

                // Boundary hysteresis (Schmitt trigger). The reducer measures
                // pitch on the integer-lag grid ReduceRate / lag, so a tone
                // near the limit is reported as one of two adjacent grid
                // pitches, and per-tick noise flips which one wins. A hard
                // ">" alone turns that flip into an octave flap at up to the
                // tick rate (observed on SC 2026 hardware 2026-07-10: a sine
                // sweep flapped exactly at 842-843 Hz with an 800 Hz limit,
                // matching the predicted lag-9.5 boundary 8000 / 9.5 =
                // 842.1). Engage stays crisp (measured > limit). Once
                // engaged, the tie's LOWER grid member (the largest grid
                // pitch at or below the limit) stays engaged too, so the
                // pair folds together (one grid step of warble) instead of
                // alternating folded / unfolded (an octave). Disengage
                // requires the measurement to fall a full grid step below
                // the limit. A fixed percentage would be wrong here: the
                // grid step is ~9% of the limit at 800 Hz but ~15% at 1300
                // and ~1% at 100, so the release point is computed from the
                // actual grid.
                float gridFloor = ReduceRate / MathF.Ceiling((float)ReduceRate / limit);
                bool above = toneHz > limit;
                bool tied = !above && aboveLatch && toneHz >= gridFloor - 0.5f;
                aboveLatch = above || tied;

                if (above || tied)
                {
                    if (mode == ToneFilterFold)
                    {
                        // FoldJoyConFrequency's shape with a user ceiling:
                        // octave-halve into the pass band, pitch class kept.
                        // The latched tie member is already at or below the
                        // limit, so it folds exactly once to track its
                        // partner one octave down.
                        if (tied) toneHz *= 0.5f;
                        else while (toneHz > limit) toneHz *= 0.5f;
                    }
                    else
                    {
                        amp = 0f;
                        toneHz = lastPassHz;
                    }
                }
            }
            if (amp > 0f && toneHz > 0f) lastPassHz = toneHz;
            return (toneHz, amp);
        }

        /// <summary>Plays a fixed, known test tone (880 Hz, off the LRA resonance) on
        /// the device's haptics for <paramref name="durationMs"/>, driven straight to
        /// the encoder. It bypasses the mixer / resampler / pitch reducer entirely, so
        /// the pure tone is never pitch-detected (no garble) and the reducer never
        /// caches it (no bleed into a following macro). Matched by device GUID, not
        /// slot, because a device has exactly one sink and its mapped slot may differ
        /// from the pad index. Forces a clean re-arm so the tone attacks at 880
        /// regardless of prior state. Returns true if a haptic sink received it; the
        /// caller plays the audio beep only when this returns false (speaker devices).</summary>
        public static bool TriggerTestTone(Guid deviceGuid, float freqHz = 880f, int durationMs = 350)
        {
            if (deviceGuid == Guid.Empty) return false;
            bool found = false;
            lock (_lock)
            {
                foreach (var s in _sinks)
                    if (s.DeviceGuid == deviceGuid)
                    {
                        s.TestHz = freqHz;
                        s.TestUntilMs = Environment.TickCount64 + durationMs;
                        s.SteamOn = false;   // force the override's first tick to re-arm at 880
                        found = true;
                    }
            }
            return found;
        }

        /// <summary>Queues one touchpad swipe-haptic tick (#219) for the
        /// device's pad-side actuator. Pad 0 = left actuator, pad 1 =
        /// right (the bundled SDL fork's Steam drivers all send the left
        /// pad as touchpad index 0). Called from the polling thread; the
        /// sink's stream thread drains and sends the family-specific
        /// one-shot, so pulse writes never interleave with tone writes on
        /// the same handle. Matches by device GUID alone: sinks dedup to
        /// one per device (Reconcile's seen-set), while the tick's
        /// per-(slot, device) enable was already applied by the caller.</summary>
        public static void QueueTouchpadPulse(Guid deviceGuid, int padIdx, float amplitude)
        {
            if (deviceGuid == Guid.Empty || amplitude <= 0f) return;
            if (amplitude > 1f) amplitude = 1f;
            int bit = 1 << (padIdx == 0 ? 0 : 1);
            lock (_lock)
            {
                foreach (var s in _sinks)
                {
                    if (s.DeviceGuid != deviceGuid) continue;
                    if (amplitude > s.PulseAmp) s.PulseAmp = amplitude;
                    if (bit == 1) s.PulseAmpLeft = Math.Max(s.PulseAmpLeft, amplitude);
                    else s.PulseAmpRight = Math.Max(s.PulseAmpRight, amplitude);
                    Interlocked.Or(ref s.PulsePendingSides, bit);
                }
            }
        }

        /// <summary>Queues one touchpad click (#622), when a pad goes down
        /// or comes up, for the device's pad-side actuator. Pad 0 = left
        /// actuator, pad 1 = right, as for <see cref="QueueTouchpadPulse"/>,
        /// and the same stream-thread drain: the Steam Controller 2026
        /// plays its own click effect and every other family the pulse its
        /// swipe ticks use, at <paramref name="amplitude"/>.</summary>
        public static void QueueTouchpadClick(Guid deviceGuid, int padIdx, float amplitude)
        {
            if (deviceGuid == Guid.Empty || amplitude <= 0f) return;
            if (amplitude > 1f) amplitude = 1f;
            int bit = 1 << (padIdx == 0 ? 0 : 1);
            lock (_lock)
            {
                foreach (var s in _sinks)
                {
                    if (s.DeviceGuid != deviceGuid) continue;
                    if (bit == 1) s.ClickAmpLeft = Math.Max(s.ClickAmpLeft, amplitude);
                    else s.ClickAmpRight = Math.Max(s.ClickAmpRight, amplitude);
                    Interlocked.Or(ref s.ClickPendingSides, bit);
                }
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _remoteSinkFailUntil = new();
        private static readonly DeferredRemoteToneQueue _remoteToneStarts = new(BuildRemoteToneSink);

        /// <summary>Updates the owner's tone override. Sink preparation stays off the receive thread.</summary>
        public static void ApplyRemoteTone(Engine.Data.UserDevice ud, float toneHz, float amplitude,
            PadForge.Engine.RemoteLink.LinkEffectTicket ticket = null)
        {
            if (ud == null || _suppressed || FamilyOf(ud) == Family.None) return;
            lock (ud.OutputSync)
            {
                var request = new RemoteToneRequest(ud, toneHz, amplitude, ticket);
                request.TryPublish(() =>
                {
                    bool found = false;
                    lock (_lock)
                    {
                        if (_suppressed) return;
                        foreach (var sink in _sinks)
                            if (sink.DeviceGuid == ud.InstanceGuid)
                            {
                                var source = request.Source;
                                var gamepad = source?.GamepadHandle ?? IntPtr.Zero;
                                if (!CanReuseTransport(sink, FamilyOf(ud), ud.DevicePath, source, gamepad)) continue;
                                RefreshSinkConnection(sink, ud, source, FamilyOf(ud), ud.DevicePath, gamepad);
                                Volatile.Write(ref sink.RemoteRequest, request);
                                found = true;
                            }
                    }
                    // Zeros replace pending starts under the same device gate.
                    _remoteToneStarts.Submit(request, !found && request.Amplitude > 0);
                });
            }
        }

        private static void BuildRemoteToneSink(RemoteToneRequest request, Func<RemoteToneRequest> latest)
        {
            var ud = request.Device;
            if (_suppressed || !request.IsCurrent) return;
            long now = Environment.TickCount64;
            if (_remoteSinkFailUntil.TryGetValue(ud.InstanceGuid, out long until) && now < until) return;
            var sink = new Sink
            {
                DeviceGuid = ud.InstanceGuid,
                OwnerDevice = ud,
                Connection = request.Source,
                Slot = -1,
                Family = FamilyOf(ud),
                HidPath = ud.DevicePath,
                GamepadHandle = request.Source?.GamepadHandle ?? IntPtr.Zero,
                Remote = ud.DevicePath != null && ud.DevicePath.StartsWith("peer://", StringComparison.Ordinal),
                RemoteDriven = true,
                RemoteRequest = request,
                MacroMixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(MixRate, 2)) { ReadFully = true },
            };
            Sink existing;
            Sink retired = null;
            lock (_lock)
            {
                if (_suppressed) return;
                existing = _sinks.Find(item => item.DeviceGuid == ud.InstanceGuid);
                if (existing != null && !CanReuseTransport(existing, sink.Family, sink.HidPath, sink.Connection, sink.GamepadHandle))
                {
                    retired = existing;
                    sink.Slot = existing.Slot;
                    sink.RemoteDriven = existing.RemoteDriven;
                    sink.MacroMixer = existing.MacroMixer;
                    _sinks.Remove(existing);
                    existing = null;
                }
                if (existing == null) _sinks.Add(sink);
            }
            if (retired != null) TeardownSink(retired);
            if (existing != null)
            {
                var current = latest();
                current.TryPublish(latest, () =>
                {
                    lock (_lock)
                        if (!_suppressed && _sinks.Contains(existing)
                            && CanReuseTransport(existing, FamilyOf(ud), ud.DevicePath, current.Source, current.Source?.GamepadHandle ?? IntPtr.Zero))
                        {
                            RefreshSinkConnection(existing, ud, current.Source, FamilyOf(ud), ud.DevicePath, current.Source?.GamepadHandle ?? IntPtr.Zero);
                            Volatile.Write(ref existing.RemoteRequest, current);
                        }
                });
                return;
            }
            bool published = false;
            bool built = BuildSink(sink, install =>
            {
                var current = latest();
                if (!ReferenceEquals(current.Source, request.Source)) return false;
                return current.TryPublish(latest, () =>
                {
                    Volatile.Write(ref sink.RemoteRequest, current);
                    install();
                    published = sink.Running;
                });
            });
            if (!published)
            {
                lock (_lock) _sinks.Remove(sink);
            }
            if (!built) _remoteSinkFailUntil[ud.InstanceGuid] = Environment.TickCount64 + 3000;
            else _remoteSinkFailUntil.TryRemove(ud.InstanceGuid, out _);
        }

        // Mixer rate matches SoundMacroService so decoded PCM mixes in cleanly.
        private const int MixRate = 48000;

        // Tone-reduction analysis runs on an anti-aliased mono downmix at this
        // rate. 8 kHz spans the full Joy-Con/Steam playable band (41..1252 Hz)
        // with headroom and keeps the per-tick autocorrelation cheap.
        private const int ReduceRate = 8000;
        // 100 Hz rumble cadence (10 ms). Matches the Wii speaker cadence: gentle
        // on the SDL-shared BT link, and within the Joy-Con HD Rumble update rate
        // joycon-singer streams at. One report per tick, never bursting.
        private const int TickHz = 100;
        private const int SamplesPerTick = ReduceRate / TickHz; // 80

        // Once a cue starts, keep streaming for this long after the last frame
        // above the content threshold, so quiet dips inside a cue do not break the
        // stream. Same idea as the Wii speaker HangoverMs.
        private const int HangoverMs = 300;

        // Joy-Con / Pro HD Rumble output report id (joycon-singer main_pc.cpp:62).
        private const byte JoyConRumbleReportId = 0x10;
        // Joy-Con subcommand (command) output report id (main_pc.cpp:92,105).
        private const byte JoyConCommandReportId = 0x01;

        private sealed class Sink
        {
            public Guid DeviceGuid;
            public Engine.Data.UserDevice OwnerDevice;
            public Engine.ISdlInputDevice Connection;
            public int Slot;
            public Family Family;
            public string HidPath;
            public IntPtr Handle = IntPtr.Zero;
            // SDL gamepad handle, for Steam Controllers whose tone is sent through
            // SDL's connection (SDL_SendGamepadEffect) rather than a raw write handle.
            public IntPtr GamepadHandle = IntPtr.Zero;
            public MixingSampleProvider MacroMixer;
            // Anti-aliased mono downmix of MacroMixer to ReduceRate, so the stream
            // thread reads ReduceRate mono directly. Windowed-sinc
            // (SincResamplingSampleProvider) so the passband stays flat to the
            // tone domain's edge; NAudio's stock wrapper's IIR filter rolled
            // off from ~2 kHz at this ratio.
            public ISampleProvider MonoSource;
            public HapticToneReducer Reducer;
            public Thread Thread;
            public volatile bool Running;

            // Per-sink rolling 4-bit timer for Joy-Con packets (pkt[1] = timer &
            // 0x0F, incremented per packet across init AND stream). joycon-singer
            // uses one global g_timer; PadForge keeps it PER-SINK so a second
            // controller never makes the firmware see the counter jump by two and
            // drop frames (the same per-device-state rule the Sony Ds5Seq follows;
            // never static).
            public byte JoyConTimer;

            // ── Combined-pair dual-coil state (discussion #223) ──
            // A JoyConPair sink drives BOTH physical children when both resolve:
            // Handle carries the PRIMARY child (left 0x2006 preferred),
            // PairSecondHandle the other one. PairPrimaryIsRight records which
            // side Handle drives, so per-child packets fill the correct half
            // even when only the right child resolved first. Each child gets
            // its own rolling timer / probed write path / OutputReportByteLength.
            // That is stricter than joycon-singer's one global g_timer shared
            // across both devices (main_pc.cpp:50): each child here sees a clean
            // +1 sequence, the per-device-state rule above. Zero until the second
            // child resolves; Reconcile retries the missing child every 3 s and
            // publishes the handle last, so a stale first read at worst drops
            // one tick (the file's torn-read tolerance).
            public IntPtr PairSecondHandle = IntPtr.Zero;
            public bool PairPrimaryIsRight;
            // Which physical children this pair sink claimed. Two combined
            // pairs would otherwise both resolve to the first-enumerated left
            // and right: one physical pair driven by two writers with two
            // independent rolling 4-bit timers (the counter corruption the
            // per-sink-timer comment above exists to prevent), the other
            // silent behind a sink that looks live.
            public string PairPrimaryPath;
            public string PairSecondPath;
            public byte PairSecondTimer;
            public bool PairSecondUseWriteFile;
            public int PairSecondOutLen = 64;
            // Motor-side routing state, stream-thread only: wall-clock of the
            // last tick each slot motor was seen commanded (backs the
            // PairSideHoldMs hold window) and the per-side hot/cold edge for
            // the one-neutral-then-quiet stop (the JoyConWasStreaming idiom).
            public long PairLeftMotorLastMs = long.MinValue / 2;
            public long PairRightMotorLastMs = long.MinValue / 2;
            public bool PairLeftWasHot;
            public bool PairRightWasHot;

            // Output report length from HID caps (HidD_SetOutputReport / WriteFile
            // require EXACTLY this length; a short buffer is rejected with
            // ERROR_INVALID_PARAMETER). Queried, never hardcoded.
            public int OutLen = 64;
            // Feature report length (Steam 0x8F SET_FEATURE).
            public int FeatLen = 65;
            // Joy-Con write path probe: overlapped WriteFile when the BT/USB stack
            // accepts it, else synchronous HidD_SetOutputReport (the BT-Joy-Con
            // err-87 case, same split as the Wii speaker).
            public bool UseWriteFile;
            public bool WriteFailing;
            // Triton SERIALIZED-DELIVERY lane (wired 0x1302 + puck
            // 0x1304/0x1305). The one law all five 2026-07-27 benches fit:
            // commands that arrive at the pad TOGETHER render quads clean
            // (direct BLE batches a burst into one connection event), while
            // commands that arrive SPREAD OUT garble quads (the wire
            // serializes ~1 ms/report; the puck relays one message per RF
            // poll turn -- its quad bench read mostly-garbled with lucky
            // clean tones, the wired quad's exact signature). Serialized
            // lanes drive the pair {0,3} bare; only batched BLE keeps the
            // clear + quad. Stamped at build, never flipped by the
            // write-path fallback.
            public bool TritonSerialLane;
            // Steam-2026 family lanes that deliberately chose WriteFile from
            // reference grounding (wired 0x1302: SET_REPORT refused err=31;
            // puck 0x1304/0x1305: SDL/Steam drive it with hid_write and
            // SET_REPORT acceptance is unproven). The one-way
            // WriteFile->SET_REPORT fallback latch never fires for these:
            // each failed write still TRIES SET_REPORT once, visibly, but
            // the next write returns to the reference style.
            public bool TritonPinWriteFile;
            // Edge latch for the pinned lane's WriteFile-specific failure
            // log (S1): on the puck SET_REPORT can succeed while WriteFile
            // fails every write, and the combined-result log would hide it.
            public bool PinnedWfFailing;
            // Set by teardown BEFORE its final stop fan. The stream thread
            // checks it in TritonSend, so a tick already in flight when
            // Join times out cannot re-arm an actuator after the teardown
            // stop and leave it sounding on a dead sink (C18).
            public volatile bool TornDown;
            // A Triton arm burst failed; the next attempt waits for the
            // 40 ms cadence instead of retrying per tick (the flood-wedge
            // hazard the cap exists for). Cleared on a successful arm.
            public bool ArmRetryPending;
            // #381 PCM twin of ArmRetryPending: TickCount64 stamp of the
            // last failed 0x86 arm burst, zero once an arm lands. The tick
            // refuses a new arm for PcmArmRetryGapMs after a failure. An
            // arm is four writes plus a 10 ms settle, so a per-tick retry
            // against a refusing device was up to five bursts and five
            // FAILED lines per idle wake (F14).
            public long PcmArmRetryMs;
            // Edge latch for the PCM arm failure log: one FAILED line when
            // a streak starts, one "arm ok" line when it ends.
            public bool PcmArmFailing;

            public long LastContentMs = long.MinValue / 2;

            // Joy-Con stream-edge state: while a cue is active we write a rumble
            // packet every tick, but when it ends we send ONE neutral and then go
            // quiet, instead of writing neutral at 100 Hz forever (which would
            // fight SDL's input reporting on the shared link). Mirrors the Wii
            // speaker, which only writes while streaming.
            public bool JoyConWasStreaming;

            // Steam re-arm state: the 0x8F square wave sustains (repeat 0x7FFF),
            // so we only re-send when the tone crosses on/off or shifts pitch,
            // not every tick (a control transfer per 10 ms would saturate).
            public bool SteamOn;
            public float SteamLastFreq;
            // Last amplitude sent on the gain-carrying paths (Triton 0x83), so a
            // sustained note re-arms when the envelope steps, not every tick. The
            // 0x8f square (2015 + Deck) encodes pitch only, so it ignores this. A
            // 2015 pad's square carries a fixed +6 dB (SteamSendBlob, #621).
            public float SteamLastAmp;
            // SInput (#584): the pad holds the last type 1 frame it was sent
            // ("SInput sends the state to hold, not a stream of grains",
            // HOJA-LIB-RP2040 core_sinput.c:81), so a frame goes out when the
            // tone changes, and one stop when the cue or a pulse ends.
            // SInputOn is true while the pad holds a sounding frame,
            // SInputLastHz and SInputLastAmp are the frame it holds (-1 forces
            // the next tone frame out), and SInputPulseUntilMs is when a
            // touchpad pulse's frame is stopped. Stream-thread only.
            public bool SInputOn;
            public int SInputLastHz = -1;
            public int SInputLastAmp = -1;
            public long SInputPulseUntilMs;
            public long SInputLastWriteMs;
            // Wall-clock of the last re-arm burst on the Steam-family paths.
            // Busy audio (a macro's wobbling pitch) crosses the 3% pitch gate on
            // many consecutive ticks; the resulting edge flood is what wedged the
            // Triton's haptic engine into a garbled state that persisted into
            // later cues (observed on hardware, 2026-07-01). Bursts are capped at
            // SDL's own write cadence for this pad (40 ms,
            // TRITON_RUMBLE_RESEND_INTERVAL_MS in SDL_hidapi_steam_triton.c).
            public long SteamLastBurstMs;

            // Direct test-tone window (Audio group Test button). While TestUntilMs is in
            // the future the stream loop drives TestHz at full amplitude straight to
            // the encoder, NEVER through the mixer / resampler / pitch reducer. So a
            // pure tone is never pitch-detected (no garble) and the reducer never sees
            // it (no held-pitch bleed into the next macro). No beep is injected either.
            public float TestHz;
            public long TestUntilMs;

            // High-tone filter (#202): per-sink snapshot of the (mode, limit)
            // pair, refreshed at low cadence by the stream loop, plus the
            // last passed pitch backing Cut's re-arm guard (see
            // ApplyToneFilter).
            public int ToneFilterMode;
            public int ToneLimitHz = 800;
            public float ToneLastPassHz;
            public long ToneCfgRefreshMs;
            // Boundary-hysteresis latch (see ApplyToneFilter): true while the
            // measured pitch is being treated as above the limit, including
            // the tie's lower grid member. Stream-thread only.
            public bool ToneAboveLatch;

            // Remote Link lanes (#138 x #147).
            // Consumer side: the device lives on another machine (peer:// path).
            // The sink runs the mixer + reducer as usual but SHIPS the per-tick
            // (freq, amp) pair over the link instead of writing hardware.
            public bool Remote;
            // The immutable request carries its connection and effect sequence through rendering.
            public bool RemoteDriven;
            public RemoteToneRequest RemoteRequest;

            // System-audio passthrough mirror (same option DualSense/Wii expose).
            public bool MirrorOn;
            public string MirrorSourceId = "";
            public WasapiLoopbackCapture MirrorCapture;
            public ISampleProvider MirrorInput;
            public BufferedWaveProvider MirrorBuf;

            // ── #271 item 1: persona authored-haptics input ──
            // Pushed by AudioPassthroughService.OnPersonaFrames (HM pacing
            // thread) via SubmitPersonaHaptics, drained by this sink's
            // MacroMixer read on the stream thread, the mirror's
            // BufferedWaveProvider shape. Attach/detach happens on the
            // stream thread at the 250 ms config cadence.
            public bool PersonaOn;
            public BufferedWaveProvider PersonaBuf;
            public VolumeSampleProvider PersonaVolume;

            // ── #219 touchpad swipe-haptic ticks ──
            // One-shot per-side pulses queued from the polling thread and
            // drained by the stream thread, the TestHz idiom. Sides is an
            // Interlocked bitmask (bit0 = pad 0 / left actuator, bit1 =
            // pad 1 / right). Sides and amplitudes are consumed together
            // under the service lock.
            public int PulsePendingSides;
            public float PulseAmp;
            public float PulseAmpLeft, PulseAmpRight;
            public long PulseLastSendMs;
            public bool PulseRemoteZeroPending;

            // ── #622 touchpad click haptics ──
            // The same lane as the ticks above: a click when a pad goes
            // down and one when it comes up, queued by the polling thread
            // and drained ahead of the ticks.
            public int ClickPendingSides;
            public float ClickAmpLeft, ClickAmpRight;

            // ── #381 Triton native PCM stream lane ──
            // Wired (0x1302) and dongle (0x1304/0x1305) Tritons stream
            // the actuator mix as real PCM through output reports
            // 0x86/0x88 instead of reducing it to a dominant tone. All
            // state below is stream-thread only.
            public bool PcmCapable;
            public bool PcmMuLaw;
            public bool PcmArmed;
            /// <summary>The Flydigi session told the grips are wanted. A
            /// session opened in its place starts with them not wanted.</summary>
            public object PcmArmedFor;
            public ISampleProvider PcmSource;
            public TritonPcmLowPassProvider PcmFilter;
            public long PcmLastContentMs;
            public int PcmCfgHz = 250;
            public float PcmSynthPhase;
            public float PcmPulseEnvLeft, PcmPulseEnvRight;
            public float PcmPulsePhaseLeft, PcmPulsePhaseRight;
            public int PcmInputMode;
            public float PcmInputHz;
            public float PcmInputAmp;
            public float[] PcmFloatBuf;
            // #586: the Apex 6 Pro's grip samples waiting to fill a block of
            // eight. Stream-thread only.
            public sbyte[] GripLeft, GripRight;
            public int GripCount;
            public short[] PcmPending;
            public int PcmPendingCount;
            public byte[] PcmPktScratch;
            public TritonPcmWriteRing PcmRing;
            public long PcmDropCount;
            public long PcmDiagLastMs;

            // ── #371 follow-up: idle catch-up drain (stream thread) ──
            // The idle loop reads one 10 ms mixer block per ~16 ms
            // coarse-timer wake, so wall-clock producers feeding the
            // mixer (PersonaBuf, MirrorBuf) accumulate backlog that
            // becomes onset latency. IdleDrainBlocks counts the extra
            // blocks the catch-up drain consumed to hold those buffers
            // at one tick of depth; BufDiagLastMs paces the HAPTICBUF
            // diagnostic that makes the depth observable while idle.
            public long IdleDrainBlocks;
            public long BufDiagLastMs;
        }

        private static readonly object _lock = new();
        private static readonly List<Sink> _sinks = new();
        private static volatile bool _suppressed;
        private static Timer _reconcileTimer;
        private static int _reconcileBusy;

        private static bool UsesRawTransport(Family family, bool remote, IntPtr gamepad)
            => !remote && !(family == Family.Steam && gamepad != IntPtr.Zero);

        private static bool CanReuseTransport(Sink sink, Family family, string path,
            Engine.ISdlInputDevice connection, IntPtr gamepad)
        {
            bool remote = path != null && path.StartsWith("peer://", StringComparison.Ordinal);
            bool raw = UsesRawTransport(family, remote, gamepad);
            return sink.Family == family && sink.Remote == remote
                && UsesRawTransport(sink.Family, sink.Remote, sink.GamepadHandle) == raw
                && (!raw || (ReferenceEquals(sink.Connection, connection)
                    && string.Equals(sink.HidPath, path, StringComparison.OrdinalIgnoreCase)));
        }

        private static bool SinkConnectionIsCurrent(Sink sink)
            => sink.OwnerDevice?.IsOnline == true
                && ReferenceEquals(sink.OwnerDevice.Device, sink.Connection)
                && sink.OwnerDevice.InstanceGuid == sink.DeviceGuid
                && FamilyOf(sink.OwnerDevice) == sink.Family
                && string.Equals(sink.OwnerDevice.DevicePath, sink.HidPath, StringComparison.OrdinalIgnoreCase);

        private static void RefreshSinkConnection(Sink sink, Engine.Data.UserDevice owner,
            Engine.ISdlInputDevice connection, Family family, string path, IntPtr gamepad)
        {
            if (!ReferenceEquals(sink.Connection, connection) || sink.GamepadHandle != gamepad
                || !string.Equals(sink.HidPath, path, StringComparison.OrdinalIgnoreCase))
            {
                sink.SteamOn = false;
                // A new SInput connection holds no frame of ours (#584).
                sink.SInputOn = false;
                sink.SInputLastHz = sink.SInputLastAmp = -1;
                Interlocked.Exchange(ref sink.PulsePendingSides, 0);
                sink.PulseAmp = 0;
                sink.PulseAmpLeft = sink.PulseAmpRight = 0;
                sink.PulseLastSendMs = 0;
                sink.PulseRemoteZeroPending = false;
                Interlocked.Exchange(ref sink.ClickPendingSides, 0);
                sink.ClickAmpLeft = sink.ClickAmpRight = 0;
            }
            sink.OwnerDevice = owner;
            sink.Family = family;
            sink.HidPath = path;
            sink.GamepadHandle = gamepad;
            sink.Remote = path != null && path.StartsWith("peer://", StringComparison.Ordinal);
            sink.Connection = connection;
        }

        /// <summary>Starts the periodic reconcile so a Joy-Con/Pro/Steam controller
        /// assigned (or removed) mid-session builds/tears down its tone sink,
        /// mirroring the Sony and Wii services. Idempotent.</summary>
        public static void EnsureStarted()
        {
            lock (_lock)
            {
                _suppressed = false;
                if (_reconcileTimer != null) return;
                _reconcileTimer = new Timer(_ => { PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.HapticReconcile); try { Reconcile(); } catch { } }, null, 0, 3000);
                // Reading an NFC tag kills vibration on the controller until a
                // power cycle (owner repro 2026-07-24: tap an amiibo, rumble
                // dies and stays dead). SDL enables vibration exactly once, at
                // device open (SetVibrationEnabled at SDL_hidapi_switch.c:3015),
                // and its NFC machine never re-enables it, so nothing restores
                // the state the MCU session clobbers. Re-assert enable-vibration
                // (subcommand 0x48) on our own sole-writer handle after every
                // tag read. Cheap (one 12-byte command per tap, not per tick)
                // and self-healing: it also covers a tag read by any other
                // consumer of the same reader.
                NfcTagRegistry.ControllerTagDetected += OnControllerTagDetected;
            }
        }

        /// <summary>Re-assert enable-vibration after an NFC tag read. See the
        /// subscription in <see cref="EnsureStarted"/> for why. Runs off the
        /// caller's thread onto a worker so a tag event never blocks the
        /// reader, and touches only live gen-1 Nintendo sinks.</summary>
        private static void OnControllerTagDetected(string uid)
        {
            List<Sink> targets;
            lock (_lock)
            {
                if (_suppressed) return;
                // Gate on the handle this actually writes through. The old
                // gate tested the raw HID handle, which the bench notes below
                // took out of this path: two different objects with two
                // different lifetimes, so a raw handle proved nothing about
                // the gamepad handle the 0x48 goes to.
                targets = _sinks.Where(x => IsJoyConGen1(x.Family) && !x.Remote
                    && x.GamepadHandle != IntPtr.Zero).ToList();
            }
            if (targets.Count == 0) return;
            Task.Run(() =>
            {
                foreach (var s in targets)
                {
                    try
                    {
                        // Re-check liveness: Reconcile may have torn the sink
                        // down between the snapshot and this write. Capture the
                        // gamepad handle under the lock and use that capture,
                        // so the value written is the value checked.
                        IntPtr gp;
                        lock (_lock)
                        {
                            if (!_sinks.Contains(s) || s.GamepadHandle == IntPtr.Zero) continue;
                            gp = s.GamepadHandle;
                        }
                        // Re-enable vibration through SDL's OWN write path, not
                        // our raw handle. Two bench rounds killed the raw-handle
                        // approach: 0x48 alone did nothing, and the full
                        // mode-0x30 + 0x48 sequence did nothing either, while a
                        // controller power cycle (which makes SDL re-open and
                        // re-run SetVibrationEnabled) always works. That points
                        // at our raw writes not landing on this pad, and rumble
                        // surviving only because SDL enables vibration at open
                        // (SDL_hidapi_switch.c:3015).
                        //
                        // SDL_SendGamepadEffect with a >=2-byte payload is the
                        // driver's subcommand passthrough: payload[0] is the
                        // subcommand id, the rest are its args, and it routes
                        // through WriteSubcommand, the same proven path the open
                        // sequence uses (HIDAPI_DriverSwitch_SendJoystickEffect,
                        // the size >= 2 branch). Send enable-vibration there.
                        SDL3.SDL.SDL_SendGamepadEffect(
                            gp, new byte[] { 0x48, 0x01 }, 0, 2);
                    }
                    catch { /* best effort: a dead handle is Reconcile's problem */ }
                }
            });
        }

        // ── HID P/Invoke (same surface as the Wii speaker service) ──
        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetOutputReport(IntPtr h, byte[] buffer, int bufferLength);
        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetFeature(IntPtr h, byte[] buffer, int bufferLength);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr h, IntPtr buf, uint n, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(IntPtr h, IntPtr overlapped, out uint transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIo(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(IntPtr h, IntPtr lpOverlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateEventW(IntPtr attr, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr preparsed);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr preparsed);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        private const uint GENERIC_WRITE = 0x40000000, GENERIC_READ = 0x80000000;
        private const uint SHARE_RW = 0x3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        private const int ERROR_IO_PENDING = 997;
        private static readonly IntPtr INVALID = new IntPtr(-1);

        // ── Combined Joy-Con child-path resolution (issue #184) ──
        // The combined pair (0x057E/0x2008) has the synthetic SDL path
        // "nintendo_joycons_combined", which CreateFileW cannot open. Enumerate HID
        // to find a real child Joy-Con path (Left 0x2006, then Right 0x2007).
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid hidGuid);
        // Native return is BOOLEAN (1 byte), not BOOL. Marshal as U1 like the
        // XboxImpulseHidWriter sibling so a stale upper EAX can't read as true.
        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES attr);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, uint detailSize, out uint requiredSize, IntPtr devInfo);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorID, ProductID, VersionNumber; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
        private const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;

        /// <summary>Enumerates present HID device interfaces and returns the first
        /// whose HIDD_ATTRIBUTES match vid/pid. Standard SetupDi walk. Internal so
        /// BluetoothLinkHelper can resolve the combined pair's children too (#184):
        /// the pair's SDL serial is empty (the combined driver's serial join reads
        /// joystick-&gt;serial, which the Switch driver stopped setting in 2022), so
        /// the disconnect path reads each child's own HID serial instead.</summary>
        internal static string FindHidPath(ushort vid, ushort pid)
        {
            var all = FindHidPaths(vid, pid);
            return all.Count > 0 ? all[0] : null;
        }

        /// <summary>Every present HID interface matching vid/pid, in enumeration
        /// order. Two combined Joy-Con pairs expose two lefts and two rights, and
        /// the first-match resolver above cannot tell them apart (the pair's SDL
        /// serial is empty, and the two halves of a pair are separate Bluetooth
        /// radios with no shared container ID, so no OS-level fact joins them).
        /// The pair sinks claim children off this list instead, skipping paths a
        /// live sink already holds.</summary>
        internal static List<string> FindHidPaths(ushort vid, ushort pid)
        {
            var found = new List<string>();
            HidD_GetHidGuid(out Guid hidGuid);
            IntPtr set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID || set == IntPtr.Zero) return found;
            try
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did); i++)
                {
                    // Zero 'need' each iteration: a failed size call that never
                    // writes RequiredSize must not reuse the previous device's size.
                    uint need = 0;
                    SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need == 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal((int)need);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize is 8 on x64, 6 on x86.
                        // The WCHAR DevicePath[] starts at offset 4 (right after cbSize).
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref did, detail, need, out _, IntPtr.Zero)) continue;
                        string devPath = Marshal.PtrToStringUni(detail + 4);
                        if (string.IsNullOrEmpty(devPath)) continue;
                        IntPtr h = CreateFileW(devPath, 0, SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                        if (h == INVALID || h == IntPtr.Zero) continue;
                        try
                        {
                            var attr = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                            if (HidD_GetAttributes(h, ref attr) && attr.VendorID == vid && attr.ProductID == pid)
                                found.Add(devPath);
                        }
                        finally { CloseHandle(h); }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            catch { /* enumeration failure -> what we have, sink falls back to failing open */ }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        private static (int outLen, int featLen) QueryReportLens(IntPtr h)
        {
            if (!HidD_GetPreparsedData(h, out IntPtr pp) || pp == IntPtr.Zero) return (0, 0);
            try
            {
                if (HidP_GetCaps(pp, out HIDP_CAPS caps) < 0) return (0, 0);
                return (caps.OutputReportByteLength, caps.FeatureReportByteLength);
            }
            finally { HidD_FreePreparsedData(pp); }
        }

        /// <summary>Returns the live macro-sink mixers for the slot's
        /// haptic-tone controllers, so SoundMacroService routes macro sounds in.
        /// Mirrors AudioPassthroughService/WiiSpeakerService.GetSlotSinkMixers.</summary>
        public static List<MixingSampleProvider> GetSlotSinkMixers(int slot, Guid? deviceFilter = null)
        {
            var list = new List<MixingSampleProvider>();
            lock (_lock)
            {
                foreach (var s in _sinks)
                {
                    if (s.Slot != slot) continue;
                    if (deviceFilter.HasValue && s.DeviceGuid != deviceFilter.Value) continue;
                    if (s.MacroMixer != null) list.Add(s.MacroMixer);
                }
            }
            return list;
        }

        // ── #271 item 1: persona authored-haptics feed ──

        /// <summary>Bit per slot with at least one persona-enabled sink, so
        /// the HM pacing thread's submit can bail without a lock in the
        /// common all-off case.</summary>
        private static int _personaSlotMask;

        /// <summary>Scratch for the pair extraction, PER THREAD. HIDMaestro
        /// runs one pacing thread per emulated device (UsbAudioEngine's
        /// per-persona pump), so a machine with two composite-persona slots
        /// has two concurrent SubmitPersonaHaptics callers. A single static
        /// buffer let them interleave their extraction writes and hand each
        /// other's samples to both sinks; the lock below is taken only for
        /// the sink walk and never covered the extraction.</summary>
        [ThreadStatic]
        private static byte[] _personaScratch;

        /// <summary>The (slot, device) pairs whose sink plays the slot's
        /// persona haptics, rebuilt with the mask. The rumble paths read it
        /// without a lock: such a pad plays the haptic track itself and
        /// takes none of it as rumble (discussion #522,
        /// <see cref="PersonaHapticRumble"/>).</summary>
        private static (int Slot, Guid Device)[] _personaSinks = Array.Empty<(int, Guid)>();

        private static void RecomputePersonaMask()
        {
            int mask = 0;
            var pairs = new List<(int Slot, Guid Device)>();
            lock (_lock)
                foreach (var s in _sinks)
                    if (s.PersonaOn && s.Slot >= 0 && s.Slot < 32)
                    {
                        mask |= 1 << s.Slot;
                        pairs.Add((s.Slot, s.DeviceGuid));
                    }
            Volatile.Write(ref _personaSinks, pairs.ToArray());
            Volatile.Write(ref _personaSlotMask, mask);
        }

        /// <summary>Whether the device's sink on the slot plays the slot's
        /// persona haptics (Play DualSense Haptics on This Controller).
        /// Lock-free, any thread.</summary>
        internal static bool RendersPersonaHaptics(int slot, Guid device)
        {
            var pairs = Volatile.Read(ref _personaSinks);
            for (int i = 0; i < pairs.Length; i++)
                if (pairs[i].Slot == slot && pairs[i].Device == device) return true;
            return false;
        }

        private static void DetachPersonaInput(Sink s)
        {
            try { if (s.PersonaVolume != null && s.MacroMixer != null) s.MacroMixer.RemoveMixerInput(s.PersonaVolume); } catch { }
            s.PersonaVolume = null;
            s.PersonaBuf = null;
            s.PersonaOn = false;
            RecomputePersonaMask();
        }

        /// <summary>Extracts the (left, right) s16 sample pairs at the given
        /// byte offsets from one interleaved multi-channel window into
        /// <paramref name="scratch"/> as interleaved stereo s16. Returns the
        /// pair count. Pure; internal for the unit tests.</summary>
        internal static int ExtractStereoPairs(ReadOnlySpan<byte> pcm, int stride, int lOff, int rOff, ref byte[] scratch)
        {
            if (stride <= 0 || lOff < 0 || rOff < 0) return 0;
            int need = Math.Max(lOff, rOff) + 2;
            if (need > stride) return 0;
            int cap = pcm.Length / stride;
            if (cap == 0) return 0;
            if (scratch == null || scratch.Length < cap * 4) scratch = new byte[cap * 4];
            int pairs = 0;
            for (int i = 0; i + stride <= pcm.Length; i += stride)
            {
                scratch[pairs * 4 + 0] = pcm[i + lOff];
                scratch[pairs * 4 + 1] = pcm[i + lOff + 1];
                scratch[pairs * 4 + 2] = pcm[i + rOff];
                scratch[pairs * 4 + 3] = pcm[i + rOff + 1];
                pairs++;
            }
            return pairs;
        }

        /// <summary>HM pacing-thread entry (#271 item 1): pushes one persona
        /// window's haptic channel pairs into every persona-enabled sink on
        /// the slot. The mask check makes the all-off case one volatile
        /// read.</summary>
        public static void SubmitPersonaHaptics(int slot, ReadOnlySpan<byte> pcm, int stride, int lOff, int rOff)
        {
            if (slot < 0 || slot >= 32) return;
            if ((Volatile.Read(ref _personaSlotMask) & (1 << slot)) == 0) return;
            int pairs = ExtractStereoPairs(pcm, stride, lOff, rOff, ref _personaScratch);
            if (pairs == 0) return;
            // Local alias: the field is [ThreadStatic], so this thread owns
            // the buffer for the whole call.
            var scratch = _personaScratch;
            lock (_lock)
            {
                foreach (var s in _sinks)
                    if (s.Slot == slot && s.PersonaOn && s.PersonaBuf != null)
                        try { s.PersonaBuf.AddSamples(scratch, 0, pairs * 4); } catch { }
            }
        }

        /// <summary>Rebuilds the sink set from the current slot assignments.
        /// Called wherever the Sony/Wii reconciles are.</summary>
        public static void Reconcile()
        {
            if (_suppressed) return;
            if (Interlocked.Exchange(ref _reconcileBusy, 1) == 1) return;
            try
            {
                var desired = new List<(int Slot, Guid Guid, string Path, Family Fam, IntPtr Gamepad,
                    Engine.Data.UserDevice Owner, Engine.ISdlInputDevice Connection)>();
                var settings = SettingsManager.UserSettings;
                if (settings != null)
                {
                    var seen = new HashSet<Guid>();
                    var assigned = new List<(int MapTo, Guid Guid)>();
                    lock (settings.SyncRoot)
                    {
                        foreach (var us in settings.Items)
                        {
                            if (us == null || us.MapTo < 0) continue;
                            if (!seen.Add(us.InstanceGuid)) continue;
                            assigned.Add((us.MapTo, us.InstanceGuid));
                        }
                    }
                    // Resolve devices OUTSIDE the UserSettings lock. FindDeviceByInstanceGuid
                    // takes UserDevices.SyncRoot, and holding UserSettings.SyncRoot while
                    // acquiring it inverts the canonical lock order (UserDevices before
                    // UserSettings), which deadlocks against any canonical-order nester.
                    // Same snapshot-then-resolve shape as
                    // AudioPassthroughService.EnumerateAssignedSonyPads.
                    foreach (var (mapTo, guid) in assigned)
                    {
                        var ud = SettingsManager.FindDeviceByInstanceGuid(guid);
                        if (ud == null || !ud.IsOnline || string.IsNullOrEmpty(ud.DevicePath)) continue;
                        var fam = FamilyOf(ud);
                        if (fam == Family.None) continue;
                        // Capture the SDL gamepad handle: only the 2015 Steam path
                        // (Family.Steam) still sends its 0x8f tone through SDL's
                        // connection (SteamSendBlob). Joy-Con, Deck, and the 2026
                        // Triton all write their own raw HID handle opened from
                        // DevicePath; the handle is captured but unused for those.
                        var connection = ud.Device;
                        desired.Add((mapTo, guid, ud.DevicePath, fam, connection?.GamepadHandle ?? IntPtr.Zero, ud, connection));
                    }
                }

                var toBuild = new List<Sink>();
                var toTeardown = new List<Sink>();
                long staleNow = Environment.TickCount64;

                // Resolve RemoteDriven owners OUTSIDE _lock: the lookup takes
                // UserDevices.SyncRoot, and the rest of this file's discipline
                // is snapshot-then-resolve to keep lock orders one-way.
                List<Guid> remoteGuids;
                lock (_lock) remoteGuids = _sinks.Where(s => s.RemoteDriven).Select(s => s.DeviceGuid).ToList();
                var remoteOnline = new HashSet<Guid>();
                foreach (var g in remoteGuids)
                {
                    var owner = SettingsManager.FindDeviceByInstanceGuid(g);
                    if (owner != null && owner.IsOnline) remoteOnline.Add(g);
                }

                lock (_lock)
                {
                    if (_suppressed) return;
                    for (int i = _sinks.Count - 1; i >= 0; i--)
                    {
                        var s = _sinks[i];
                        if (s.RemoteDriven)
                        {
                            // Owner-side link-driven sink: not slot-derived, so
                            // the desired list never contains it. Alive while
                            // frames stay fresh (10 s) and the device is online.
                            // A slot assignment supersedes it: two sinks on one
                            // handle would interleave writes with independent
                            // rolling timers (audit F5). The slot sink takes
                            // over and ApplyRemoteTone drives it instead.
                            bool superseded = desired.Exists(d => d.Guid == s.DeviceGuid);
                            bool stale = !remoteOnline.Contains(s.DeviceGuid)
                                || (staleNow - (Volatile.Read(ref s.RemoteRequest)?.UntilMs ?? 0)) > 10_000;
                            if (!superseded && !stale && SinkConnectionIsCurrent(s)) continue;
                        }
                        else
                        {
                            // Raw handles belong to their source connection.
                            // Updating metadata cannot reopen a retired handle.
                            int keep = desired.FindIndex(
                                d => d.Guid == s.DeviceGuid && d.Slot == s.Slot);
                            if (keep >= 0)
                            {
                                var d = desired[keep];
                                if (CanReuseTransport(s, d.Fam, d.Path, d.Connection, d.Gamepad))
                                {
                                    RefreshSinkConnection(s, d.Owner, d.Connection, d.Fam, d.Path, d.Gamepad);
                                    continue;
                                }
                            }
                        }
                        toTeardown.Add(s);
                        _sinks.RemoveAt(i);
                    }
                    foreach (var d in desired)
                    {
                        if (_sinks.Exists(s => s.DeviceGuid == d.Guid && s.Slot == d.Slot)) continue;
                        var sink = new Sink
                        {
                            DeviceGuid = d.Guid,
                            OwnerDevice = d.Owner,
                            Connection = d.Connection,
                            Slot = d.Slot,
                            Family = d.Fam,
                            HidPath = d.Path,
                            GamepadHandle = d.Gamepad,
                            // Consumer lane: a linked pad reduces locally and
                            // ships the tone pair; no hardware handle exists.
                            Remote = d.Path != null && d.Path.StartsWith("peer://", StringComparison.Ordinal),
                            // Its sounds go along with a new connection and to a new number.
                            MacroMixer = toTeardown.FirstOrDefault(old => old.DeviceGuid == d.Guid)?.MacroMixer
                                ?? new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(MixRate, 2)) { ReadFully = true },
                        };
                        _sinks.Add(sink);
                        toBuild.Add(sink);
                    }
                }

                foreach (var s in toTeardown) TeardownSink(s);
                foreach (var s in toBuild)
                {
                    // HAPTICDIAG (2026-07-24, rumble-regression hunt): this
                    // lane had NO diagnostics, so a dead sink was invisible
                    // and the first diagnosis was a guess. Transition-only,
                    // never per-tick.
                    bool built = BuildSink(s) && s.Running;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"HAPTICDIAG build family={s.Family} slot={s.Slot} remote={s.Remote}"
                        + $" handle={(s.Handle != IntPtr.Zero ? "OPEN" : "NULL")} result={(built ? "ok" : "FAILED")}");
                    if (!built)
                        lock (_lock) _sinks.Remove(s);
                }
                List<MixingSampleProvider> outputsGone;
                lock (_lock) outputsGone = toTeardown.Concat(toBuild).Select(s => s.MacroMixer).Except(_sinks.Select(s => s.MacroMixer)).ToList();
                foreach (var mixer in outputsGone) SoundMacroService.DropMixer(mixer);

                RetryPairSecondHandles();
                ReconcileMirrors();
            }
            finally { Interlocked.Exchange(ref _reconcileBusy, 0); }
        }

        /// <summary>Combined pair, missing-child retry (#223): a pair sink that
        /// built single-coil (one child offline, or its open failed) picks up
        /// the second coil on the same 3 s Reconcile cadence that retries a
        /// fully-failed sink. Runs on the Reconcile timer thread, single-flight
        /// under _reconcileBusy, so it never races another retry and never
        /// blocks the stream loop (the init sleeps stay off that thread). The
        /// handle publishes under _lock only while the sink is still live;
        /// TeardownSink closes it from then on.</summary>
        internal static Func<ushort, ushort, List<string>> PairRetryPathProvider = FindHidPaths;

        private static void RetryPairSecondHandles()
        {
            List<Sink> candidates;
            lock (_lock)
            {
                if (_suppressed) return;
                // Same synthetic-path gate as BuildSink's child resolution: only
                // sinks whose handle came from the #184 child resolver can have
                // a second child to attach.
                candidates = _sinks.Where(x => x.Family == Family.JoyConPair && !x.Remote
                    && x.Handle != IntPtr.Zero && x.PairSecondHandle == IntPtr.Zero
                    && (string.IsNullOrEmpty(x.HidPath)
                        || !x.HidPath.StartsWith(@"\\?\", StringComparison.Ordinal))).ToList();
            }
            if (candidates.Count == 0) return;
            // ONE enumeration for the whole pass. FindHidPaths walks every
            // present HID interface and opens each one to read its
            // attributes, with no early exit, so calling it per candidate
            // (twice, for both PIDs) meant a full device-wide open sweep per
            // pair sink every 3 s. The claim set is recomputed per candidate
            // from these lists, which is the part that has to stay per-sink.
            var leftAll = PairRetryPathProvider(NintendoVid, 0x2006);
            var rightAll = PairRetryPathProvider(NintendoVid, 0x2007);
            foreach (var s in candidates)
            {
                // The missing child is the primary's opposite side.
                ushort pid = s.PairPrimaryIsRight ? (ushort)0x2006 : (ushort)0x2007;
                string path = FirstUnclaimed(pid == 0x2006 ? leftAll : rightAll, ClaimedPairPaths(s));
                if (path == null) continue;
                s.PairSecondPath = path;
                IntPtr h2 = OpenPairSecondChild(s, path);
                if (h2 == IntPtr.Zero) continue;
                lock (_lock)
                {
                    if (!_suppressed && _sinks.Contains(s) && SinkConnectionIsCurrent(s) && s.PairSecondHandle == IntPtr.Zero)
                    {
                        s.PairSecondHandle = h2;
                        h2 = IntPtr.Zero;
                    }
                }
                // Race lost (sink torn down while opening): release the orphan.
                if (h2 != IntPtr.Zero)
                {
                    try { CancelIoEx(h2, IntPtr.Zero); } catch { }
                    try { CloseHandle(h2); } catch { }
                }
            }
        }

        // ── Haptic mirror engage gate (#185) ──
        // The mirror buzzes the pad with everything the system plays, so it can
        // gate on a held input or on game rumble instead of running always. The
        // gate is PER (slot, device), matching ReconcileMirrors' own
        // c.Device == s.DeviceGuid scoping: each sink is gated only by ITS
        // device's config. The first cut keyed one bit per SLOT and walked the
        // slot's configs "first non-Always wins", which let a stale
        // passthrough-enabled config on ANOTHER device GUID (an old instance
        // resurrected at load, or a paste fan-out) mute every sink on the slot
        // even with the selected device on Always (the Steam Controller
        // Always-silent report). Cells are settled once per poll by
        // InputManager's UpdateHapticMirrorEngageStates (third member of the
        // engage family beside gyro and trigger-route), including the per-cell
        // release-delay hold, so the stream thread only reads one bool field.
        // Default true = Always. Macro sounds are never gated: the gate wraps
        // ONLY the mirror's mixer input.

        /// <summary>One device's engage state. Engaged is written by the poll
        /// thread and read by the sink's stream thread (plain volatile bool,
        /// same torn-read tolerance as the rest of the file). LastActiveTick
        /// backs the release-delay hold and is per cell, so two gated devices
        /// on one slot hold independently.</summary>
        internal sealed class EngageCell
        {
            public volatile bool Engaged = true;
            public long LastActiveTick;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Slot, Guid Device), EngageCell>
            _engageCells = new();

        /// <summary>Resolves the engage cell for a (slot, device) pair,
        /// creating it engaged. Called by StartMirror (once per mirror start)
        /// and by InputManager's 4 Hz config refresh, never on the per-poll or
        /// audio paths.</summary>
        internal static EngageCell GetOrCreateEngageCell(int slot, Guid device)
            => _engageCells.GetOrAdd((slot, device), _ => new EngageCell());

        /// <summary>The engage-hold decision shared by the poll-thread updater
        /// and the unit tests: engaged while the source is active, and for
        /// <paramref name="releaseMs"/> after it drops (the release delay that
        /// stops the tone clipping off instantly). Clamps the delay to the
        /// UI's documented 0..10000 range.</summary>
        internal static bool HoldEngaged(bool active, long nowTick, ref long lastActiveTick, int releaseMs)
        {
            if (active) lastActiveTick = nowTick;
            int clamped = Math.Clamp(releaseMs, 0, 10000);
            return active || (nowTick - lastActiveTick) <= clamped;
        }

        /// <summary>Wraps the mirror's sample provider: keeps draining the
        /// loopback buffer while disengaged (so audio never backs up or bursts
        /// stale samples on re-engage) but zeroes the output, which the reducer
        /// reads as silence and the tone stops through the existing
        /// stop-of-stream neutral. Always returns the inner count, so the
        /// MixingSampleProvider never auto-removes the input. Holds its
        /// device's EngageCell directly: zero lookups on the audio thread.
        /// Internal (visible to the tests via InternalsVisibleTo). Only
        /// StartMirror constructs it in production.</summary>
        internal sealed class GatedMirrorSampleProvider : ISampleProvider
        {
            private readonly ISampleProvider _inner;
            private readonly EngageCell _cell;
            public GatedMirrorSampleProvider(ISampleProvider inner, EngageCell cell)
            {
                _inner = inner;
                _cell = cell;
            }
            public WaveFormat WaveFormat => _inner.WaveFormat;
            public int Read(float[] buffer, int offset, int count)
            {
                int n = _inner.Read(buffer, offset, count);
                if (_cell != null && !_cell.Engaged)
                    Array.Clear(buffer, offset, n);
                return n;
            }
        }

        // System-audio loopback mirror, identical shape to WiiSpeakerService.
        private static void ReconcileMirrors()
        {
            if (_suppressed) return;
            var provider = AudioPassthroughService.PassthroughConfigProvider;
            List<Sink> live;
            lock (_lock) live = _suppressed ? new List<Sink>() : _sinks.ToList();
            foreach (var s in live)
            {
                if (_suppressed) break;
                bool wantOn = false; string wantSrc = "";
                try
                {
                    var cfg = provider?.Invoke(s.Slot);
                    if (cfg != null)
                        foreach (var c in cfg)
                            if (c.Device == s.DeviceGuid) { wantOn = c.PassthroughOn; wantSrc = c.MirrorSource ?? ""; break; }
                }
                catch { }

                if (wantOn && (!s.MirrorOn || s.MirrorSourceId != wantSrc))
                {
                    StopMirror(s);
                    bool stillLive;
                    lock (_lock) stillLive = !_suppressed && _sinks.Contains(s);
                    if (stillLive) StartMirror(s, wantSrc);
                }
                else if (!wantOn && s.MirrorOn) StopMirror(s);
            }
        }

        private static void StartMirror(Sink s, string endpointId)
        {
            if (s.MacroMixer == null) return;
            try
            {
                MMDevice dev;
                using (var en = new MMDeviceEnumerator())
                    dev = string.IsNullOrEmpty(endpointId)
                        ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                        : en.GetDevice(endpointId);
                if (dev == null || dev.State != DeviceState.Active) { dev?.Dispose(); return; }

                var cap = new WasapiLoopbackCapture(dev);
                var buf = new BufferedWaveProvider(cap.WaveFormat)
                {
                    BufferDuration = TimeSpan.FromMilliseconds(500),
                    DiscardOnBufferOverflow = true,
                    ReadFully = true,
                };
                cap.DataAvailable += (o, e) =>
                {
                    try { if (e.BytesRecorded > 0) buf.AddSamples(e.Buffer, 0, e.BytesRecorded); } catch { }
                };
                cap.StartRecording();
                dev.Dispose();
                s.MirrorCapture = cap;
                s.MirrorBuf = buf; // visible to the idle catch-up drain

                ISampleProvider sp = buf.ToSampleProvider();
                if (sp.WaveFormat.SampleRate != MixRate) sp = new WdlResamplingSampleProvider(sp, MixRate);
                if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
                else if (sp.WaveFormat.Channels != 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);

                // #185: the engage gate wraps ONLY the mirror branch, never the
                // mixer itself, so macro sounds keep playing while disengaged.
                // The cell is this DEVICE's, so another device's config on the
                // same slot can never gate this sink.
                sp = new GatedMirrorSampleProvider(sp, GetOrCreateEngageCell(s.Slot, s.DeviceGuid));

                s.MacroMixer.AddMixerInput(sp);
                s.MirrorInput = sp;
                s.MirrorOn = true;
                s.MirrorSourceId = endpointId ?? "";

                // Post-start commit re-check, same shape as BuildSink's (line ~884).
                // ReconcileMirrors' stillLive check ran under _lock, but this body
                // (WASAPI COM I/O) runs after that lock released, so a Shutdown /
                // StopAll can set _suppressed, clear _sinks, and run TeardownSink ->
                // StopMirror in between, while MirrorCapture was still null so
                // StopMirror found nothing. Re-read liveness now that the capture is
                // published; if the sink was torn down during the start, stop it here.
                // StopMirror runs OUTSIDE _lock and is idempotent.
                bool live;
                lock (_lock) live = !_suppressed && _sinks.Contains(s);
                if (!live) StopMirror(s);
            }
            catch { try { StopMirror(s); } catch { } }
        }

        private static void StopMirror(Sink s)
        {
            try { if (s.MirrorInput != null && s.MacroMixer != null) s.MacroMixer.RemoveMixerInput(s.MirrorInput); } catch { }
            try { s.MirrorCapture?.StopRecording(); } catch { }
            try { s.MirrorCapture?.Dispose(); } catch { }
            s.MirrorCapture = null;
            s.MirrorInput = null;
            s.MirrorBuf = null;
            s.MirrorOn = false;
        }

        internal static Action<string> RawTransportOpening;
        internal static Action<Guid, RemoteToneRequest> RemoteToneDispatchReady;
        internal static Func<IntPtr, byte[], int, bool> FeatureReportWriter = HidD_SetFeature;
        internal static Func<IntPtr, byte[], bool> PcmPacketWriter;
        internal static Func<IntPtr, byte[], bool> OutputReportWriter;

        /// <summary>Opens the device, runs the per-family init, starts the stream
        /// thread. Returns false if the handle could not be opened (caller drops
        /// the sink to retry). Runs OUTSIDE _lock. Same commit/race discipline as
        /// WiiSpeakerService.BuildSink.</summary>
        private static bool BuildSink(Sink s, Func<Action, bool> publish = null)
        {
            IntPtr h = IntPtr.Zero;
            IntPtr h2 = IntPtr.Zero;
            try
            {
                // The 2026 Triton is driven directly, like every other device:
                // its tone is an OUTPUT report (0x83 LFO tone), which SDL's Steam
                // effect API does not forward (it only sends FEATURE reports). The
                // old "route through SDL, no raw handle" path was built on the
                // belief that a second BT handle caused the ~985 Hz poll dip; that
                // dip is the upstream SDL lizard-mode feature write every 3 s,
                // independent of any second handle (and PadForge already opens its
                // own write handle to a BT DualSense that SDL also owns). Only the
                // 2015 Steam path (Family.Steam, classic 0x8f via SteamSendBlob)
                // still has an SDL lane.
                bool steamViaSdl = s.Family == Family.Steam && s.GamepadHandle != IntPtr.Zero;
                if (s.Remote)
                {
                    // Consumer lane: no hardware here. The peer's machine owns
                    // the handle; this sink only reduces and ships.
                }
                else if (!steamViaSdl)
                {
                    // The combined Joy-Con pair's SDL path is a synthetic placeholder
                    // ("nintendo_joycons_combined", SDL_hidapijoystick.c:1303), not a
                    // real \\?\HID#... path, so CreateFileW fails and the pair gets no
                    // tone (issue #184). Both physical Joy-Cons are still present as
                    // real HID devices (0x057E/0x2006 L, 0x2007 R); resolve BOTH real
                    // paths and drive both coils (discussion #223), the same fan-out
                    // joycon-singer runs for a separate L+R pair (main_pc.cpp:69-84).
                    // One child missing degrades to the #184 single-coil sink; the
                    // other child is retried by Reconcile every 3 s.
                    string path = s.HidPath;
                    string pairSecondPath = null;
                    if (s.Family == Family.JoyConPair &&
                        (string.IsNullOrEmpty(path) || !path.StartsWith(@"\\?\", StringComparison.Ordinal)))
                    {
                        var (leftPath, rightPath) = ResolveUnclaimedPairChildren(s);
                        var (primary, second, primaryIsRight) = SelectPairChildPaths(leftPath, rightPath);
                        if (primary != null)
                        {
                            path = primary;
                            pairSecondPath = second;
                            s.PairPrimaryIsRight = primaryIsRight;
                            s.PairPrimaryPath = primary;
                            s.PairSecondPath = second;
                        }
                    }
                    RawTransportOpening?.Invoke(path);
                    // The test host opens no device (DirectDeviceAccess).
                    if (DirectDeviceAccess.Refuses(path)) return false;
                    h = CreateFileW(path, GENERIC_WRITE | GENERIC_READ, SHARE_RW,
                        IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    if (h == INVALID || h == IntPtr.Zero) return false;

                    var (capOut, capFeat) = QueryReportLens(h);
                    s.OutLen = capOut > 0 ? capOut : 64;
                    s.FeatLen = capFeat > 0 ? capFeat : 65;

                    if (s.Family == Family.Steam2026)
                    {
                        // Transport split by PID, each half owner-verified on
                        // hardware (2026-07-26/27 captures):
                        //
                        // BLE (0x1303): SET_REPORT (HidD_SetOutputReport) with
                        // the phase-locked back-to-back burst -- the 3.6.1
                        // shape, clean on current firmware. WriteFile GARBLES
                        // over BLE and a 3 ms stagger de-phases the LRAs;
                        // both were tried and reverted. UseWriteFile stays
                        // false.
                        //
                        // USB (0x1302): the wired firmware REFUSES SET_REPORT
                        // outright (err=31 on the first 0x80, old and new
                        // firmware alike, caps declaring 64-byte output
                        // reports all along). SDL, and therefore Steam,
                        // drives the wired pad with WriteFile on the
                        // interrupt pipe, and that is the only style it
                        // accepts. WriteFile stays PINNED here: a failure
                        // tries SET_REPORT for that one write and logs the
                        // edge-gated pinned-wf-fail line, but never latches
                        // the lane away from the reference style (round 33,
                        // C1 retired the stale latch claim this comment
                        // used to make).
                        bool usbTriton = path != null
                            && path.IndexOf("pid_1302", StringComparison.OrdinalIgnoreCase) >= 0;
                        // Proteus/Nereid dongle (0x1304/0x1305): the real puck
                        // RELAYS output reports 0x80-0x86 to the connected
                        // pad's slot (OpenPuck PROTOCOL.md 9.1, from Windows
                        // captures -- Steam's own test haptics ride non-0x82
                        // ids through it), and SDL drives the dongle's slot
                        // interfaces (2..5) with the same SDL_hid_write as
                        // the wired pad. Steam's write style (WriteFile,
                        // pinned -- SET_REPORT acceptance on the real puck is
                        // unproven), and the SERIALIZED-lane shape: the relay
                        // forwards one message per RF poll turn, so a quad
                        // arrives spread out and garbles exactly like the
                        // wired quad did (owner bench: mostly garbled, lucky
                        // clean tones -- the quad-over-BLE-shape experiment,
                        // refuted). See TritonSerialLane.
                        bool puckTriton = path != null
                            && (path.IndexOf("pid_1304", StringComparison.OrdinalIgnoreCase) >= 0
                                || path.IndexOf("pid_1305", StringComparison.OrdinalIgnoreCase) >= 0);
                        s.UseWriteFile = usbTriton || puckTriton;
                        s.TritonPinWriteFile = usbTriton || puckTriton;
                        s.TritonSerialLane = usbTriton || puckTriton;
                        // #381: the same two transports carry the PCM
                        // stream. BLE (0x1303) stays on the 0x83 tone lane:
                        // no reference sustains full-rate PCM over direct
                        // BLE (only live-haptics tries it at reduced rates
                        // it marks experimental).
                        s.PcmCapable = usbTriton || puckTriton;
                        s.PcmMuLaw = puckTriton;
                        PadForge.Engine.SdlDiagLog.WriteLine(
                            $"HAPTICDIAG triton-build usb={(usbTriton ? 1 : 0)} puck={(puckTriton ? 1 : 0)} outlenCaps={capOut} featCaps={capFeat} path-tail={(path != null && path.Length > 24 ? path.Substring(path.Length - 24) : path)}");
                    }

                    // SInput (#584) needs no init. Its frames go out the way SDL
                    // writes them, SDL_hid_write, which is WriteFile on the
                    // interrupt OUT endpoint, and HidOutputWriteTo falls back to
                    // SET_REPORT for the rest of a cue if that is refused. Both
                    // reach the firmware: OpenPuck takes the endpoint's write
                    // with its report ID first and SET_REPORT without it
                    // (mode_sinput.cpp:262-281).
                    if (s.Family == Family.SInput)
                        s.UseWriteFile = true;

                    // Flydigi Apex 6 Pro (#586): the samples go out through the
                    // session PadForge has with the pad, which owns every write
                    // to it, so nothing is written through this handle. It
                    // stands for the pad being there, the rule every family
                    // here follows: a pad that does not open gets no sink.
                    if (s.Family == Family.FlydigiApex6)
                    {
                        s.PcmCapable = true;
                        s.PcmCfgHz = FlydigiLowPassHz;
                    }

                    if (IsJoyConGen1(s.Family))
                    {
                        // Joy-Con gen-1 init: set input report mode 0x30 then enable
                        // vibration 0x48, each an 0x01-prefixed 12-byte command packet
                        // with the rolling timer byte, 50 ms apart. open_controller
                        // does set_input_mode (main_pc.cpp:131) then enable_vibration
                        // (132); reproduce that order.
                        s.UseWriteFile = ProbeWriteFile(h, s.OutLen);
                        // When Switch NFC is armed, SDL runs the controller in
                        // input mode 0x31 (NFC). Forcing 0x30 here would knock
                        // it out of that mode and drop taps until the fork's
                        // watchdog re-inits (#248 audit). 0x31 carries the full
                        // input head plus rumble acks, so haptics work either
                        // way; skip the mode write and leave the mode to SDL.
                        if (!NfcTagRegistry.SwitchNfcArmed && !NfcTagRegistry.JoyConIrHintOn)
                        {
                            JoyConSendCommand(h, s, subcommand: 0x03, arg: 0x30); // input report mode 0x30
                            Thread.Sleep(50);
                        }
                        JoyConSendCommand(h, s, subcommand: 0x48, arg: 0x01); // enable vibration
                        Thread.Sleep(50);

                        // Combined pair, second child (#223): open + probe + the
                        // same 0x30/0x48 init, on its own timer/write-path state.
                        // Failure leaves h2 zero and the sink runs single-coil;
                        // Reconcile retries the missing child every 3 s.
                        if (pairSecondPath != null)
                            h2 = OpenPairSecondChild(s, pairSecondPath);
                    }
                    // Steam 2015 (no SDL gamepad) / Deck need no init: each feature
                    // write (HidD_SetFeature, report id 0x00) is self-contained.
                }

                // #381: PCM-capable Tritons read the STEREO mixer through
                // a Butterworth low-pass and the same sinc resampler,
                // bypassing the mono reduction entirely. Only one chain is
                // ever read at runtime (the stream loop branches), so the
                // pull-model single-reader rule holds.
                TritonPcmLowPassProvider pcmLp = null;
                ISampleProvider pcmSrc = null;
                if (s.PcmCapable)
                {
                    pcmLp = new TritonPcmLowPassProvider(s.MacroMixer, s.PcmCfgHz);
                    pcmSrc = new SincResamplingSampleProvider(pcmLp, ReduceRate);
                }

                var mono = new StereoToMonoSampleProvider(s.MacroMixer) { LeftVolume = 0.5f, RightVolume = 0.5f };
                // Sinc mode, not NAudio's stock wrapper: the stock IIR
                // anti-alias filter sits at 2772 Hz for this ratio and was
                // rolling high tones off (-9 dB at 3.2 kHz) before the #202
                // fold could bring them down. See SincResamplingSampleProvider.
                var resampled = new SincResamplingSampleProvider(mono, ReduceRate);
                void Install()
                {
                    lock (_lock)
                    {
                        if (_suppressed || !_sinks.Contains(s) || !SinkConnectionIsCurrent(s)) return;
                        s.Handle = h;
                        h = IntPtr.Zero;
                        s.PairSecondHandle = h2;
                        h2 = IntPtr.Zero;
                        s.MonoSource = resampled;
                        s.PcmFilter = pcmLp;
                        s.PcmSource = pcmSrc;
                        s.Reducer = new HapticToneReducer(ReduceRate);
                        s.Running = true;
                        s.Thread = new Thread(() => StreamLoop(s)) { IsBackground = true, Name = "PadForge HD Haptic" };
                        s.Thread.Start();
                    }
                }
                if (publish == null) Install();
                else publish(Install);
                // A retired request never transfers its prepared handles to a running sink.
                if (h != IntPtr.Zero && h != INVALID) { try { CloseHandle(h); } catch { } h = IntPtr.Zero; }
                if (h2 != IntPtr.Zero && h2 != INVALID) { try { CloseHandle(h2); } catch { } h2 = IntPtr.Zero; }
                return true;
            }
            catch
            {
                if (h != IntPtr.Zero && h != INVALID) { try { CloseHandle(h); } catch { } }
                if (h2 != IntPtr.Zero && h2 != INVALID) { try { CloseHandle(h2); } catch { } }
                TeardownSink(s);
                return false;
            }
        }

        private static void TeardownSink(Sink s)
        {
            try { StopMirror(s); } catch { }
            try { DetachPersonaInput(s); } catch { }
            s.Running = false;
            // The note-off and handle close run UNCONDITIONALLY. The old
            // gate skipped both when the stream thread failed to join
            // within 3 s, which left the last sustained note (0x8F
            // repeat 0x7FFF: minutes at bass pitches) ringing on the
            // actuator with the handle leaked (discussion #179, Steam
            // Deck trackpads buzzing after close). Ordering: family
            // stop first, then null s.Handle to starve the write
            // helpers' guard-then-use (a stream thread that unwedges
            // after the timed-out join cannot start a fresh write once
            // the field is zero), then CancelIoEx (all threads' pending
            // I/O on the handle, unlike CancelIo's calling-thread-only
            // scope) and CloseHandle on the captured value. A write
            // already in flight is kernel-serialized and at worst lands
            // before the close; it cannot crash.
            try { s.Thread?.Join(3000); } catch { }
            if (s.Handle != IntPtr.Zero || s.GamepadHandle != IntPtr.Zero)
            {
                // Quiet the actuator on the way out, per family.
                try
                {
                    switch (s.Family)
                    {
                        case Family.Steam: SteamStop(s); break;     // 2015: classic 0x8f feature stop (both haptics)
                        case Family.Steam2026:
                            // Fence FIRST (C18, F15): a stream tick still
                            // in flight after a timed-out Join must not
                            // re-arm the 0x83 lane past TritonStop, and
                            // must not re-enable the PCM stream past the
                            // 0x86 disable pair below. TritonSend and
                            // ArmTritonPcm both read TornDown. The
                            // teardown's own writes bypass the fence:
                            // TritonStop through TritonSendCore, and the
                            // #381 DisarmTritonPcm through HidOutputWrite,
                            // both while the handle is still live.
                            s.TornDown = true;
                            if (s.PcmArmed)
                                try { DisarmTritonPcm(s); } catch { }
                            try { s.PcmRing?.Dispose(); } catch { }
                            TritonStop(s); // 0x83 stop on the lane's actuator set
                            break;
                        case Family.SteamDeck:                       // Deck: 0x8F note-off on both haptics (same as 2015)
                            SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 0));
                            SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 1));
                            break;
                        case Family.SInput:                          // SInput: the all-zero type 1 frame
                            SInputWrite(s, HapticToneEncoder.EncodeSInputHaptics(0f, 0f, 0f));
                            s.SInputOn = false;
                            break;
                        case Family.FlydigiApex6:                    // the grips go back to the pad's own rumble
                            Flydigi.FlydigiApexService.SessionOf(s.DeviceGuid)?.SetGripPcmWanted(false);
                            break;
                        default:
                            // Joy-Con note-off. A dual-handle pair (#223) quiets
                            // each child through its own handle (stop_all_rumble
                            // fans neutral to both devices, main_pc.cpp:116-119);
                            // everything else keeps the one-packet neutral.
                            if (s.PairSecondHandle != IntPtr.Zero)
                            {
                                var n = HapticToneEncoder.JoyConNeutral();
                                JoyConPairWriteSide(s, rightSide: false, n);
                                JoyConPairWriteSide(s, rightSide: true, n);
                            }
                            else
                            {
                                JoyConWriteRumble(s, HapticToneEncoder.JoyConNeutral());
                            }
                            break;
                    }
                }
                catch { }
                var h = s.Handle;
                s.Handle = IntPtr.Zero;
                if (h != IntPtr.Zero)
                {
                    try { CancelIoEx(h, IntPtr.Zero); } catch { }
                    try { CloseHandle(h); } catch { }
                }
                var h2 = s.PairSecondHandle;
                s.PairSecondHandle = IntPtr.Zero;
                if (h2 != IntPtr.Zero)
                {
                    try { CancelIoEx(h2, IntPtr.Zero); } catch { }
                    try { CloseHandle(h2); } catch { }
                }
            }
            s.Handle = IntPtr.Zero;
            s.PairSecondHandle = IntPtr.Zero;
            // Release the child claims with the handles, so the next pair sink
            // to build can take these coils.
            s.PairPrimaryPath = null;
            s.PairSecondPath = null;
            s.MonoSource = null;
        }

        // One benign overlapped WriteFile (a neutral rumble packet) to learn
        // whether this stack accepts the fast path (else HidD_SetOutputReport,
        // the BT-Joy-Con err-87 fallback). Same probe shape as the Wii speaker.
        private static bool ProbeWriteFile(IntPtr h, int outLen)
        {
            int n = outLen < 10 ? 10 : outLen;
            var buf = new byte[n];
            buf[0] = JoyConRumbleReportId;
            buf[1] = 0x00;
            var neutral = HapticToneEncoder.JoyConNeutral();
            Array.Copy(neutral, 0, buf, 2, 4);
            Array.Copy(neutral, 0, buf, 6, 4);
            GCHandle pin = default; IntPtr ev = IntPtr.Zero, ol = IntPtr.Zero;
            bool leak = false;
            try
            {
                pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
                ev = CreateEventW(IntPtr.Zero, true, false, null);
                ol = Marshal.AllocHGlobal(32);
                for (int o = 0; o < 24; o += 8) Marshal.WriteInt64(ol, o, 0);
                Marshal.WriteIntPtr(ol, 24, ev);
                if (WriteFile(h, pin.AddrOfPinnedObject(), (uint)n, IntPtr.Zero, ol)) return true;
                if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
                if (WaitForSingleObject(ev, 500) != 0)
                {
                    // Drain the canceled write before the finally frees the
                    // pinned buffer + OVERLAPPED (use-after-free otherwise; see
                    // OverlappedWrite and WiiSpeakerService BtWritePool.Dispose).
                    // A drain that itself times out means the kernel still
                    // references them: the finally must leak the trio (bounded,
                    // stalled-stack-only) instead of freeing memory the canceled
                    // completion will write into.
                    try { CancelIo(h); } catch { }
                    try { leak = WaitForSingleObject(ev, 200) != 0; } catch { leak = true; }
                    return false;
                }
                return GetOverlappedResult(h, ol, out _, false);
            }
            catch { return false; }
            finally
            {
                if (!leak)
                {
                    try { if (pin.IsAllocated) pin.Free(); } catch { }
                    try { if (ev != IntPtr.Zero) CloseHandle(ev); } catch { }
                    try { if (ol != IntPtr.Zero) Marshal.FreeHGlobal(ol); } catch { }
                }
            }
        }

        // ── Joy-Con / Pro packet builders (joycon-singer main_pc.cpp) ──

        // Command packet: [0x01, timer&0x0F, neutral(4), neutral(4), subcommand,
        // arg] padded to OutLen (main_pc.cpp:90-99 enable_vibration / 103-113
        // set_input_mode). The rolling timer advances per packet.
        private static void JoyConSendCommand(IntPtr h, Sink s, byte subcommand, byte arg)
            => JoyConSendCommandTo(h, s.OutLen, ref s.JoyConTimer, subcommand, arg);

        // Handle-explicit form so the combined pair's second child inits on its
        // OWN OutputReportByteLength and rolling timer (#223).
        private static void JoyConSendCommandTo(IntPtr h, int outLen, ref byte timer, byte subcommand, byte arg)
        {
            var buf = new byte[outLen < 12 ? 12 : outLen];
            buf[0] = JoyConCommandReportId;
            buf[1] = (byte)(timer++ & 0x0F);
            var neutral = HapticToneEncoder.JoyConNeutral();
            Array.Copy(neutral, 0, buf, 2, 4);
            Array.Copy(neutral, 0, buf, 6, 4);
            buf[10] = subcommand;
            buf[11] = arg;
            // Fire-and-forget init write: a failed subcommand just means this cue
            // won't vibrate, never a crash (same swallow idiom as the Wii/Sony
            // hardware writes). The stream's first rumble packet re-asserts state.
            try { HidD_SetOutputReport(h, buf, buf.Length); } catch { }
        }

        /// <summary>Builds the 0x10 rumble report: [0x10, timer&amp;0x0F, left4,
        /// right4] padded to outLen (joycon-singer main_pc.cpp:54-86; dekuNukem
        /// bluetooth_hid_notes.md:45, "a timing byte, then 4 bytes of rumble
        /// data for left Joy-Con, followed by 4 bytes for right Joy-Con").
        /// Internal for the packet-half tests.</summary>
        internal static byte[] BuildJoyConRumblePacket(byte timer, byte[] left4, byte[] right4, int outLen)
        {
            var buf = new byte[outLen < 10 ? 10 : outLen];
            buf[0] = JoyConRumbleReportId;
            buf[1] = (byte)(timer & 0x0F);
            Array.Copy(left4, 0, buf, 2, 4);
            Array.Copy(right4, 0, buf, 6, 4);
            return buf;
        }

        // Rumble packet on the sink's primary handle. Single Joy-Cons get their
        // 4 bytes in the correct half and neutral in the other (main_pc.cpp:
        // 69-84); Pro and the degraded single-handle pair send the same tone in
        // both halves, and each child only reads its own half.
        private static void JoyConWriteRumble(Sink s, byte[] group4)
        {
            if (s.Handle == IntPtr.Zero) return;
            var neutral = HapticToneEncoder.JoyConNeutral();
            byte[] left = s.Family == Family.JoyConR ? neutral : group4;
            byte[] right = s.Family == Family.JoyConL ? neutral : group4;
            HidOutputWrite(s, BuildJoyConRumblePacket(s.JoyConTimer++, left, right, s.OutLen));
        }

        // One side of the DUAL-handle combined pair (#223): the child's own
        // half carries half4, the other half neutral, exactly the packets
        // joycon-singer sends to its separate g_dev_l / g_dev_r
        // (main_pc.cpp:69-84). Resolves which physical handle serves the side
        // via PairPrimaryIsRight and uses that handle's own timer, probed
        // write path, and report length. No-ops while the side's handle is
        // missing (degraded single-coil mode).
        private static void JoyConPairWriteSide(Sink s, bool rightSide, byte[] half4)
        {
            bool primary = rightSide == s.PairPrimaryIsRight;
            IntPtr h = primary ? s.Handle : s.PairSecondHandle;
            if (h == IntPtr.Zero) return;
            var neutral = HapticToneEncoder.JoyConNeutral();
            byte timer = primary ? s.JoyConTimer++ : s.PairSecondTimer++;
            var buf = BuildJoyConRumblePacket(timer,
                rightSide ? neutral : half4,
                rightSide ? half4 : neutral,
                primary ? s.OutLen : s.PairSecondOutLen);
            if (primary) HidOutputWriteTo(h, buf, ref s.UseWriteFile);
            else HidOutputWriteTo(h, buf, ref s.PairSecondUseWriteFile);
        }

        // Output write with the probed path: overlapped WriteFile, else
        // synchronous HidD_SetOutputReport (BT-Joy-Con err-87 fallback). Used by
        // the Joy-Con 0x10 rumble lane and the Triton 0x80/0x82/0x83 output lane.
        private static bool HidOutputWrite(Sink s, byte[] buf)
        {
            if (OutputReportWriter != null) return OutputReportWriter(s.Handle, buf);
            bool ok;
            if (s.TritonPinWriteFile)
            {
                // Wired/puck Triton: WriteFile is the reference style (see
                // the field's banner), so the one-way WriteFile ->
                // SET_REPORT fallback latch would turn ONE transient
                // WriteFile failure into a permanently degraded lane. Try
                // SET_REPORT for this write only, never latch, and make
                // the WriteFile failure itself edge-visible: on the puck
                // SET_REPORT may SUCCEED, and the combined-result log
                // below would then hide that the reference lane is
                // failing every write (round 33, S1).
                bool wfOk = s.Handle != IntPtr.Zero && OverlappedWrite(s.Handle, buf);
                if (!wfOk && !s.PinnedWfFailing)
                {
                    s.PinnedWfFailing = true;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"HAPTICDIAG pinned-wf-fail family={s.Family} slot={s.Slot} err={Marshal.GetLastWin32Error()} id=0x{buf[0]:X2}");
                }
                else if (wfOk && s.PinnedWfFailing)
                {
                    s.PinnedWfFailing = false;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"HAPTICDIAG pinned-wf-recover family={s.Family} slot={s.Slot}");
                }
                if (wfOk) ok = true;
                else
                {
                    try { ok = s.Handle != IntPtr.Zero && HidD_SetOutputReport(s.Handle, buf, buf.Length); }
                    catch { ok = false; }
                }
            }
            else
            {
                ok = HidOutputWriteTo(s.Handle, buf, ref s.UseWriteFile);
            }
            // Edge-gated failure visibility (VC-freeze discipline applied
            // here): a swallowed write failure is exactly how a garble
            // stays undiagnosable. One line on the first failure, one on
            // recovery, never per tick.
            if (!ok && !s.WriteFailing)
            {
                s.WriteFailing = true;
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"HAPTICDIAG writefail family={s.Family} slot={s.Slot} err={Marshal.GetLastWin32Error()} len={buf.Length} id=0x{buf[0]:X2}");
            }
            else if (ok && s.WriteFailing)
            {
                s.WriteFailing = false;
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"HAPTICDIAG writerecover family={s.Family} slot={s.Slot}");
            }
            return ok;
        }

        // Handle-explicit form: the combined pair's two children each carry
        // their own probed write-path flag (#223).
        private static bool HidOutputWriteTo(IntPtr h, byte[] buf, ref bool useWriteFile)
        {
            if (h == IntPtr.Zero) return false;
            if (useWriteFile)
            {
                if (OverlappedWrite(h, buf)) return true;
                useWriteFile = false; // fall back for the rest of the cue
            }
            // Fire-and-forget rumble write: a dropped tick is inaudible, never a
            // crash. The RESULT is surfaced (edge-gated) by HidOutputWrite.
            try { return HidD_SetOutputReport(h, buf, buf.Length); } catch { return false; }
        }

        /// <summary>Opens and inits the combined pair's second child (#223):
        /// CreateFileW on the child's real HID path, report lengths from ITS
        /// caps, the write-path probe, then the same 0x30/0x48 init sequence
        /// as the primary (open_controller order, main_pc.cpp:126-135), all on
        /// the second child's own state fields. Returns IntPtr.Zero on any
        /// failure; the caller keeps running single-coil. Runs on the
        /// Reconcile timer / build path, never the stream thread (the two
        /// 50 ms init sleeps would starve the 10 ms tick).</summary>
        private static IntPtr OpenPairSecondChild(Sink s, string path)
        {
            if (DirectDeviceAccess.Refuses(path)) return IntPtr.Zero;
            IntPtr h2 = CreateFileW(path, GENERIC_WRITE | GENERIC_READ, SHARE_RW,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h2 == INVALID || h2 == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var (capOut, _) = QueryReportLens(h2);
                s.PairSecondOutLen = capOut > 0 ? capOut : 64;
                s.PairSecondUseWriteFile = ProbeWriteFile(h2, s.PairSecondOutLen);
                // Same NFC-armed guard as the primary init above (#248 audit).
                if (!NfcTagRegistry.SwitchNfcArmed && !NfcTagRegistry.JoyConIrHintOn)
                {
                    JoyConSendCommandTo(h2, s.PairSecondOutLen, ref s.PairSecondTimer, subcommand: 0x03, arg: 0x30);
                    Thread.Sleep(50);
                }
                JoyConSendCommandTo(h2, s.PairSecondOutLen, ref s.PairSecondTimer, subcommand: 0x48, arg: 0x01);
                Thread.Sleep(50);
                return h2;
            }
            catch
            {
                try { CloseHandle(h2); } catch { }
                return IntPtr.Zero;
            }
        }

        // Single in-order overlapped WriteFile that blocks until the write
        // completes (the same one-at-a-time discipline the Wii WiiWritePool uses,
        // so the slow shared BT link never reorders packets).
        private static bool OverlappedWrite(IntPtr h, byte[] buf)
        {
            GCHandle pin = default; IntPtr ev = IntPtr.Zero, ol = IntPtr.Zero;
            bool leak = false;
            try
            {
                pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
                ev = CreateEventW(IntPtr.Zero, true, false, null);
                ol = Marshal.AllocHGlobal(32);
                for (int o = 0; o < 24; o += 8) Marshal.WriteInt64(ol, o, 0);
                Marshal.WriteIntPtr(ol, 24, ev);
                if (WriteFile(h, pin.AddrOfPinnedObject(), (uint)buf.Length, IntPtr.Zero, ol)) return true;
                if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
                if (WaitForSingleObject(ev, 1000) != 0)
                {
                    // Timed out with the write still in flight. CancelIo only
                    // REQUESTS cancellation; the kernel/BT stack keeps a reference
                    // to the pinned buffer + native OVERLAPPED until the (canceled)
                    // completion fires, so the finally must NOT free them yet.
                    // Drain on the event first, exactly as WiiSpeakerService
                    // BtWritePool.Dispose (which cites the Sony BtWritePool).
                    // If even the drain times out (the stalled stack this 1000 ms
                    // timeout exists for), the finally leaks the trio (bounded,
                    // pathological-path-only) rather than freeing memory the
                    // canceled completion will write into.
                    try { CancelIo(h); } catch { }
                    try { leak = WaitForSingleObject(ev, 200) != 0; } catch { leak = true; }
                    return false;
                }
                return GetOverlappedResult(h, ol, out _, false);
            }
            catch { return false; }
            finally
            {
                if (!leak)
                {
                    try { if (pin.IsAllocated) pin.Free(); } catch { }
                    try { if (ev != IntPtr.Zero) CloseHandle(ev); } catch { }
                    try { if (ol != IntPtr.Zero) Marshal.FreeHGlobal(ol); } catch { }
                }
            }
        }

        // ── Steam Controller 2015 (0x8F SET_FEATURE via SDL) ──
        // Only the 2015 (Family.Steam) uses this now. The Triton drives its own raw
        // handle (TritonSend). SteamControllerSinger sends the 64-byte 0x8F blob via
        // libusb SET_REPORT (feature, id 0); on Windows HID that is the report-id
        // byte (0x00) prepended, a 65-byte feature report. Every 0x8F the 2015 pad
        // gets from PadForge (tones, their stop, touchpad pulses) passes here, so
        // the whole MsgFireHapticPulse with +6 dB goes in here once, on both paths
        // (StampSteam2015Gain, #621). The Deck's pulses go through
        // SteamFeatureWrite and keep the 7-byte form.
        private static void SteamSendBlob(Sink s, byte[] blob64)
        {
            if (s.GamepadHandle != IntPtr.Zero)
            {
                // SDL's 2015 Steam driver forwards the feature ONLY at size == 65
                // (SDL_hidapi_steam.c:1453 at 50bbb8d7b4: report-id 0x00 + the 64-byte 0x8f blob
                // as one feature report, written at once over USB and queued to the
                // rumble thread over Bluetooth). Any other size returns
                // SDL_Unsupported and silently drops the tone. The previous 64-byte
                // send both missed that gate AND truncated blob64's last byte
                // (Min(64, 63)).
                var eff = new byte[65];
                eff[0] = 0x00;
                Array.Copy(blob64, 0, eff, 1, Math.Min(blob64.Length, eff.Length - 1));
                HapticToneEncoder.StampSteam2015Gain(eff.AsSpan(1));
                try { SDL3.SDL.SDL_SendGamepadEffect(s.GamepadHandle, eff, 0, eff.Length); } catch { }
                return;
            }
            // Fallback: a raw feature write (no SDL gamepad handle, e.g. a 2015 pad
            // SDL did not open as a gamepad).
            if (s.Handle == IntPtr.Zero) return;
            int n = s.FeatLen > 0 ? s.FeatLen : blob64.Length + 1;
            var buf = new byte[n];
            buf[0] = 0x00;
            Array.Copy(blob64, 0, buf, 1, Math.Min(blob64.Length, n - 1));
            HapticToneEncoder.StampSteam2015Gain(buf.AsSpan(1));
            try { FeatureReportWriter(s.Handle, buf, buf.Length); } catch { }
        }

        private static void SteamStop(Sink s)
        {
            // EncodeSteamClassic(<=0 Hz) emits the reference NOTE_STOP blob
            // (note 0, duration 0) per main.cpp:114-117. Stop both haptics.
            SteamSendBlob(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 0));
            SteamSendBlob(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 1));
            s.SteamOn = false;
        }

        // ── #381 Triton native PCM stream lane ─────────────────────────
        //    Wired and dongle Tritons carry the actuator mix as real PCM
        //    (reports 0x86/0x88, verified against TritonLib, the
        //    live-haptics tool, sc2ds, and the steam-controller-stuff
        //    firmware tables). The mix is the same MacroMixer every
        //    source already feeds, so persona haptics, sound macros, and
        //    the system-audio mirror all ride the stream and nothing is
        //    silenced by it: the requester's exclusive-ownership
        //    limitation dissolves into mixing. The stream is fed
        //    CONTINUOUSLY while armed, silence included, because the
        //    firmware's underrun recovery can itself fail (fwstrings
        //    3849-3854); the idle teardown bounds the cost.

        internal const int PcmFramesPerTick = 80;     // 10 ms at 8 kHz, sizes the write ring (F18 test)
        private const int PcmHangoverMs = 2000;       // idle teardown, re-arm is ~12 ms
        private const int PcmPendingCapFrames = 320;  // 40 ms backlog cap, drop-oldest
        private const float PcmPulseHz = 160f;        // swipe tick pitch
        internal const int PcmArmRetryGapMs = 250;    // wait after a failed arm, the arm itself sleeps 10 ms (F14)

        /// <summary>The PCM arm retry gate (F14): true when no arm has
        /// failed yet (stamp zero) or the last failure is at least
        /// PcmArmRetryGapMs old. Pure, unit-tested directly.</summary>
        internal static bool ShouldRetryPcmArm(long nowMs, long lastFailMs)
            => lastFailMs == 0 || nowMs - lastFailMs >= PcmArmRetryGapMs;

        // ── #371 follow-up: idle catch-up drain ──
        // At idle the loop reads one 10 ms block per ~16 ms wake (the
        // coarse timer rounds Thread.Sleep(15) up), so a producer that
        // writes in wall-clock time out-paces the reader by roughly a
        // third. PersonaBuf then climbs to its 250 ms cap in under a
        // second (the requester's follow-up measurement in discussion
        // #371), and every new haptic onset queues behind that stale
        // audio where the downstream PcmPending cap can never reach it.
        // The MirrorBuf has the identical shape at 500 ms. The drain
        // keeps every wall-clock-fed buffer at one tick of depth by
        // consuming extra blocks on each idle wake, bounded per wake so
        // a post-suspend backlog recovers in a few wakes without a read
        // storm. Blocks are never discarded blind: the PCM drain runs
        // the full tick (audibility, arm, submit), and the mono drain
        // peak-checks and marks content, so an onset buried in backlog
        // starts the stream at most one block late.
        internal const int IdleDrainKeepMs = 15;   // one tick + wake jitter
        internal const int IdleDrainMaxBlocks = 5; // 50 ms per wake, recovery bound

        /// <summary>The idle catch-up drain policy: consume blocks while
        /// the deepest wall-clock-fed buffer holds more than one tick,
        /// stop at the per-wake bound, and stop the moment a drained
        /// block carries content (the stream resumes on the next
        /// iteration and plays the rest at cadence). Returns the number
        /// of blocks drained. Pure control flow, unit-tested directly;
        /// StreamLoop supplies the closures once per sink thread.</summary>
        internal static int IdleCatchUpDrain(Func<double> deepestBufferedMs, Func<bool> drainBlockHasContent)
            => IdleCatchUpDrainOwned(deepestBufferedMs, () => (true, drainBlockHasContent()));

        internal static int IdleCatchUpDrainOwned(Func<double> deepestBufferedMs,
            Func<(bool Read, bool Content)> drainBlock)
        {
            int drained = 0;
            while (drained < IdleDrainMaxBlocks && deepestBufferedMs() > IdleDrainKeepMs)
            {
                var result = drainBlock();
                if (!result.Read) break;
                drained++;
                if (result.Content) break;
            }
            return drained;
        }

        private static (bool Read, bool Content) DrainIdlePcm(Sink sink, long now)
        {
            var owner = sink.OwnerDevice;
            if (owner == null) return (false, false);
            lock (owner.OutputSync)
            {
                lock (_lock)
                    if (_suppressed || !sink.Running || !_sinks.Contains(sink)
                        || !ReferenceEquals(owner, sink.OwnerDevice) || !SinkConnectionIsCurrent(sink)) return (false, false);
                var request = Volatile.Read(ref sink.RemoteRequest);
                if (sink.TestUntilMs > now || (request != null && request.UntilMs > now && request.IsCurrent))
                    return (false, false);
                if (sink.Handle == IntPtr.Zero) return (false, false);
                return (true, sink.Family == Family.FlydigiApex6
                    ? StreamFlydigiPcmTick(sink, 0f, 0f, testActive: false, remoteActive: false, now)
                    : StreamTritonPcmTick(sink, 0f, 0f, testActive: false, remoteActive: false, now));
            }
        }

        private static bool StreamTritonPcmTick(Sink s, float toneHz, float amp,
            bool testActive, bool remoteActive, long nowMs)
        {
            if (s.PcmSource == null) return false;
            s.PcmFloatBuf ??= new float[PcmFramesPerTick * 2];
            s.PcmPending ??= new short[PcmPendingCapFrames * 2];
            s.PcmPktScratch ??= new byte[Engine.Haptics.TritonPcmEncoder.PacketLength];
            var f = s.PcmFloatBuf;
            int inputMode = testActive ? 1 : remoteActive ? 2 : 0;
            float inputHz = inputMode == 0 ? 0f : Math.Clamp(toneHz, 1f, 3900f);
            float inputAmp = inputMode == 0 ? 0f : Math.Clamp(amp, 0f, 1f);
            if (s.PcmInputMode != inputMode || s.PcmInputHz != inputHz || s.PcmInputAmp != inputAmp)
            {
                // Pending samples have not reached the writer. A new control
                // must not submit samples prepared for the preceding one.
                s.PcmPendingCount = 0;
                s.PcmSynthPhase = 0f;
            }
            s.PcmInputMode = inputMode;
            s.PcmInputHz = inputHz;
            s.PcmInputAmp = inputAmp;

            bool audible;
            if (testActive || remoteActive)
            {
                // Direct lanes render as a synthesized sine: with a PCM
                // wire there is no reason to leave the stream for 0x83,
                // and a clean sine beats a re-detected tone. amp arrives
                // slot-volume scaled by the shared tick body.
                float hz = Math.Clamp(toneHz, 1f, 3900f);
                float step = (float)(2 * Math.PI * hz / Engine.Haptics.TritonPcmEncoder.SampleRate);
                float a = Math.Clamp(amp, 0f, 1f);
                for (int i = 0; i < PcmFramesPerTick; i++)
                {
                    float v = a * (float)Math.Sin(s.PcmSynthPhase);
                    s.PcmSynthPhase += step;
                    f[i * 2] = v;
                    f[i * 2 + 1] = v;
                }
                if (s.PcmSynthPhase > 64f) s.PcmSynthPhase %= (float)(2 * Math.PI);
                audible = a > 0.02f;
            }
            else
            {
                int got = 0;
                try { got = s.PcmSource.Read(f, 0, f.Length); } catch { }
                for (int i = got; i < f.Length; i++) f[i] = 0f;
                // On-controller sinks own their loudness (the tone lane's
                // slot-volume contract), applied per sample here.
                float vol = Math.Clamp(SoundMacroService.GetSlotVolume(s.Slot) / 100f, 0f, 1f);
                float peak = 0f;
                for (int i = 0; i < f.Length; i++)
                {
                    float v = f[i] * vol;
                    f[i] = v;
                    if (v < 0f) v = -v;
                    if (v > peak) peak = v;
                }
                audible = peak > 0.002f;
                s.PcmSynthPhase = 0f;
            }

            // Each side keeps its own amplitude, phase, and decay. A
            // touchpad tick or click plays here but is not the stream's
            // content, which alone keeps the stream armed, so the pad's own
            // effects return 2 s after that content ends (#622).
            AddPcmPulse(f, 0, ref s.PcmPulseEnvLeft, ref s.PcmPulsePhaseLeft);
            AddPcmPulse(f, 1, ref s.PcmPulseEnvRight, ref s.PcmPulsePhaseRight);

            if (audible) s.PcmLastContentMs = nowMs;
            bool want = testActive || (nowMs - s.PcmLastContentMs) < PcmHangoverMs;

            if (want && !s.PcmArmed)
            {
                // A failed arm waits PcmArmRetryGapMs before the next
                // attempt, the PCM twin of the 0x83 lane's ArmRetryPending
                // cadence (F14). The stamp is set here on failure and
                // cleared by ArmTritonPcm when an arm lands.
                if (!ShouldRetryPcmArm(nowMs, s.PcmArmRetryMs)) return false;
                if (!ArmTritonPcm(s))
                {
                    s.PcmArmRetryMs = nowMs;
                    return false;
                }
            }
            if (!want)
            {
                if (s.PcmArmed) DisarmTritonPcm(s);
                return false;
            }

            // s16 into the pending buffer. The cap drops OLDEST frames so
            // a stall degrades to a bounded skip, never growing latency
            // (the requester's Puck backlog finding, kept as the safety
            // valve behind the overlapped ring).
            int space = s.PcmPending.Length - s.PcmPendingCount;
            if (space < f.Length)
            {
                int dropShorts = f.Length - space;
                Array.Copy(s.PcmPending, dropShorts, s.PcmPending, 0, s.PcmPendingCount - dropShorts);
                s.PcmPendingCount -= dropShorts;
                s.PcmDropCount += dropShorts / 2;
            }
            for (int i = 0; i < f.Length; i++)
                s.PcmPending[s.PcmPendingCount + i] = Engine.Haptics.TritonPcmEncoder.FloatToS16(f[i]);
            s.PcmPendingCount += f.Length;

            // Submit whole packets through the overlapped ring: up to
            // TritonPcmWriteRing.Slots in flight, so the USB stack fills
            // every interrupt slot and cadence is not bound by per-write
            // completion latency. A ring whose events would not create is
            // refused at construction (F16): the stream is disabled again
            // and this sink falls back to the 0x83 tone lane instead of
            // streaming into a ring that can never reclaim its slots.
            if (s.PcmRing == null)
            {
                try { s.PcmRing = new TritonPcmWriteRing(s.OutLen); }
                catch (InvalidOperationException ex)
                {
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"TRITONPCM ring FAILED slot={s.Slot} {ex.Message}, falling back to 0x83");
                    if (s.PcmArmed) DisarmTritonPcm(s);
                    s.PcmCapable = false;
                    return false;
                }
            }
            int fpp = Engine.Haptics.TritonPcmEncoder.FramesPerPacket(s.PcmMuLaw);
            int consumed = 0;
            while (s.PcmPendingCount - consumed >= fpp * 2)
            {
                Engine.Haptics.TritonPcmEncoder.EncodeStereoPacketInto(
                    s.PcmPktScratch,
                    new ReadOnlySpan<short>(s.PcmPending, consumed, fpp * 2),
                    fpp, s.PcmMuLaw);
                bool submitted = PcmPacketWriter != null
                    ? PcmPacketWriter(s.Handle, s.PcmPktScratch)
                    : s.PcmRing.TrySubmit(s.Handle, s.PcmPktScratch);
                if (!submitted) break;
                consumed += fpp * 2;
            }
            if (consumed > 0)
            {
                Array.Copy(s.PcmPending, consumed, s.PcmPending, 0, s.PcmPendingCount - consumed);
                s.PcmPendingCount -= consumed;
            }

            if (nowMs - s.PcmDiagLastMs >= 5000)
            {
                s.PcmDiagLastMs = nowMs;
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"TRITONPCM stream mulaw={(s.PcmMuLaw ? 1 : 0)} pendingFrames={s.PcmPendingCount / 2} dropped={s.PcmDropCount} hardFail={s.PcmRing.HardFailures} lp={s.PcmCfgHz}"
                    + $" personaMs={(s.PersonaBuf != null ? s.PersonaBuf.BufferedDuration.TotalMilliseconds : 0):F0} idleDrained={s.IdleDrainBlocks}");
            }
            return true;
        }

        // ── #586 Flydigi Apex 6 Pro grip lane ─────────────────────────
        //    The grips take one sample a millisecond, eight to a report,
        //    which the pad's session streams (FlydigiApexSession.StreamLoop).
        //    The mix arrives here at 8 kHz behind a low-pass, the chain the
        //    Triton lane reads, and each millisecond's eight frames are
        //    averaged into one sample: ApexSenseBridge's driver averages
        //    each millisecond of the 48 kHz haptic track the same way
        //    (viiper-v0.7.0-asb.patch consumeAudioHaptics). A sample becomes
        //    a signed byte as that program scales it, 127 for full scale
        //    (Apex6PcmGain.h scaleApex6Pcm at gain 100).

        /// <summary>The cutoff ahead of the Apex 6 Pro's 1 kHz samples,
        /// under their 500 Hz limit with room for the filter's slope.</summary>
        internal const int FlydigiLowPassHz = 400;

        /// <summary>Eight 8 kHz frames to one sample.</summary>
        internal const int FlydigiFramesPerSample = ReduceRate / 1000;

        /// <summary>One millisecond's frames as a grip sample: their mean,
        /// times 127, cut to the pad's range.</summary>
        internal static sbyte FlydigiSample(ReadOnlySpan<float> frames, int channel)
        {
            float sum = 0f;
            int count = 0;
            for (int i = channel; i < frames.Length; i += 2)
            {
                sum += frames[i];
                count++;
            }
            if (count == 0) return 0;
            return (sbyte)Math.Clamp((int)(sum / count * 127f), -127, 127);
        }

        private static bool StreamFlydigiPcmTick(Sink s, float toneHz, float amp,
            bool testActive, bool remoteActive, long nowMs)
        {
            if (s.PcmSource == null) return false;
            var pad = Flydigi.FlydigiApexService.SessionOf(s.DeviceGuid);
            if (pad == null) return false;
            s.PcmFloatBuf ??= new float[PcmFramesPerTick * 2];
            s.GripLeft ??= new sbyte[Engine.Flydigi.FlydigiApexProtocol.Apex6SamplesPerReport * 3];
            s.GripRight ??= new sbyte[s.GripLeft.Length];
            var f = s.PcmFloatBuf;

            bool audible;
            if (testActive || remoteActive)
            {
                // The Test button and a linked pad's tone play as a sine, as
                // on the Triton's stream. A tone above the samples' limit
                // would fold back, so it is held under it.
                float hz = Math.Clamp(toneHz, 1f, FlydigiLowPassHz);
                float step = (float)(2 * Math.PI * hz / ReduceRate);
                float a = Math.Clamp(amp, 0f, 1f);
                for (int i = 0; i < PcmFramesPerTick; i++)
                {
                    float v = a * (float)Math.Sin(s.PcmSynthPhase);
                    s.PcmSynthPhase += step;
                    f[i * 2] = v;
                    f[i * 2 + 1] = v;
                }
                if (s.PcmSynthPhase > 64f) s.PcmSynthPhase %= (float)(2 * Math.PI);
                audible = a > 0.02f;
            }
            else
            {
                int got = 0;
                try { got = s.PcmSource.Read(f, 0, f.Length); } catch { }
                for (int i = got; i < f.Length; i++) f[i] = 0f;
                float vol = Math.Clamp(SoundMacroService.GetSlotVolume(s.Slot) / 100f, 0f, 1f);
                float peak = 0f;
                for (int i = 0; i < f.Length; i++)
                {
                    float v = f[i] * vol;
                    f[i] = v;
                    if (v < 0f) v = -v;
                    if (v > peak) peak = v;
                }
                audible = peak > 0.002f;
                s.PcmSynthPhase = 0f;
            }

            if (audible) s.PcmLastContentMs = nowMs;
            bool want = testActive || (nowMs - s.PcmLastContentMs) < PcmHangoverMs;
            if (want != s.PcmArmed || (want && !ReferenceEquals(s.PcmArmedFor, pad)))
            {
                // The pad's stream stays up through the quiet inside a cue,
                // and goes back to the pad's own rumble once the cue is over.
                // A session opened in place of the armed one is armed too.
                s.PcmArmed = want;
                s.PcmArmedFor = want ? pad : null;
                pad.SetGripPcmWanted(want);
            }
            if (!audible)
            {
                // A grip with no samples plays the rumble, and samples left
                // over from this cue must not open the next.
                s.GripCount = 0;
                return want;
            }

            int perSample = FlydigiFramesPerSample * 2;
            for (int at = 0; at + perSample <= f.Length; at += perSample)
            {
                var frames = new ReadOnlySpan<float>(f, at, perSample);
                s.GripLeft[s.GripCount] = FlydigiSample(frames, 0);
                s.GripRight[s.GripCount] = FlydigiSample(frames, 1);
                s.GripCount++;
                int block = Engine.Flydigi.FlydigiApexProtocol.Apex6SamplesPerReport;
                if (s.GripCount < block) continue;
                pad.SubmitGripPcm(new ReadOnlySpan<sbyte>(s.GripLeft, 0, block), new ReadOnlySpan<sbyte>(s.GripRight, 0, block));
                s.GripCount = 0;
            }
            return true;
        }

        private static void AddPcmPulse(float[] samples, int side, ref float envelope, ref float phase)
        {
            if (envelope <= 0.003f)
            {
                envelope = phase = 0f;
                return;
            }
            float step = (float)(2 * Math.PI * PcmPulseHz / Engine.Haptics.TritonPcmEncoder.SampleRate);
            for (int i = 0; i < PcmFramesPerTick; i++)
            {
                samples[i * 2 + side] += envelope * (float)Math.Sin(phase);
                phase += step;
                envelope *= 0.9908f;
            }
        }

        /// <summary>Arms the PCM stream: disable both targets, settle
        /// 10 ms, enable both with the transport's mode. The leading
        /// disables make the enables idempotent because reconfiguring a
        /// running stream is rejected (0x44 bit 6). Targets 2 and 5 are
        /// the 0x86 table's INT_BOTH and TP_BOTH, all four actuators,
        /// the arrangement every working reference ships. Refused once
        /// the sink is torn down or stopped (F15): TeardownSink fences,
        /// disables the stream, then closes the handle, and a stream
        /// thread that outlived the 3 s Join must not re-enable the
        /// stream in between. The failure log is edge-gated (F14): one
        /// FAILED line per streak, one "arm ok" line when it ends.</summary>
        private static bool ArmTritonPcm(Sink s)
        {
            if (s.TornDown || !s.Running) return false;
            byte mode = s.PcmMuLaw
                ? Engine.Haptics.TritonPcmEncoder.ModePuck8kMuLaw
                : Engine.Haptics.TritonPcmEncoder.ModeWired8k16;
            bool ok = TritonPcmConfigWrite(s, enable: false, Engine.Haptics.TritonPcmEncoder.TargetInternalBoth, mode);
            ok &= TritonPcmConfigWrite(s, enable: false, Engine.Haptics.TritonPcmEncoder.TargetTrackpadBoth, mode);
            Thread.Sleep(10);
            ok &= TritonPcmConfigWrite(s, enable: true, Engine.Haptics.TritonPcmEncoder.TargetInternalBoth, mode);
            ok &= TritonPcmConfigWrite(s, enable: true, Engine.Haptics.TritonPcmEncoder.TargetTrackpadBoth, mode);
            if (!ok)
            {
                if (!s.PcmArmFailing)
                {
                    s.PcmArmFailing = true;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"TRITONPCM arm FAILED mulaw={(s.PcmMuLaw ? 1 : 0)} outLen={s.OutLen}");
                }
                return false;
            }
            s.PcmArmed = true;
            s.PcmPendingCount = 0;
            s.PcmArmRetryMs = 0;
            if (s.PcmArmFailing)
            {
                s.PcmArmFailing = false;
                PadForge.Engine.SdlDiagLog.WriteLine("TRITONPCM arm ok, failure streak ended");
            }
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"TRITONPCM arm mode={mode} targets=2+5 mulaw={(s.PcmMuLaw ? 1 : 0)} outLen={s.OutLen}");
            return true;
        }

        /// <summary>Disables the stream (0x86 disable pair), the
        /// live-haptics teardown shape. Also runs from TeardownSink while
        /// the handle is still live.</summary>
        private static void DisarmTritonPcm(Sink s)
        {
            s.PcmArmed = false;
            s.PcmPendingCount = 0;
            TritonPcmConfigWrite(s, enable: false, Engine.Haptics.TritonPcmEncoder.TargetInternalBoth, 0);
            TritonPcmConfigWrite(s, enable: false, Engine.Haptics.TritonPcmEncoder.TargetTrackpadBoth, 0);
            PadForge.Engine.SdlDiagLog.WriteLine("TRITONPCM disarm");
        }

        private static bool TritonPcmConfigWrite(Sink s, bool enable, byte target, byte mode)
            => HidOutputWrite(s, ResizeOut(
                Engine.Haptics.TritonPcmEncoder.EncodeStreamCommand(enable, target, mode),
                Math.Max(4, s.OutLen)));

        // ── Stream thread: reduce the mono mix to (freq, amp) per tick, encode
        //    per family, write one report. One report per tick, never bursting. ──
        private static bool DispatchToneFrame(Sink s, float toneHz, float amp, bool streaming,
            bool testActive, bool remoteActive, long nowMs)
        {
            if (s.Remote)
            {
                if (streaming || amp > 0f)
                    RemoteLinkOutputRouter.ShipHapticTone(s.HidPath, toneHz, amp);
            }
            else if (s.Handle != IntPtr.Zero || s.GamepadHandle != IntPtr.Zero)
            {
                switch (s.Family)
                {
                    case Family.Steam: StreamSteamTick(s, toneHz, amp, streaming); break;
                    case Family.Steam2026:
                        if (s.PcmCapable)
                            streaming = StreamTritonPcmTick(s, toneHz, amp, testActive, remoteActive, nowMs);
                        else
                            StreamTritonTick(s, toneHz, amp, streaming);
                        break;
                    case Family.SteamDeck: StreamSteamDeckTick(s, toneHz, amp, streaming); break;
                    case Family.SInput: StreamSInputTick(s, toneHz, amp, streaming, nowMs); break;
                    case Family.FlydigiApex6:
                        streaming = StreamFlydigiPcmTick(s, toneHz, amp, testActive, remoteActive, nowMs);
                        break;
                    default: StreamJoyConTick(s, toneHz, amp, streaming, testActive, nowMs); break;
                }
            }
            return streaming;
        }

        private static void StreamLoop(Sink s)
        {
            var monoF = new float[SamplesPerTick];
            // Idle at BelowNormal so a silent haptic sink never preempts the input
            // poll loop (that was occasionally dropping it to ~985 Hz). Only raise to
            // AboveNormal + the 1 ms global timer while a tone is actually streaming.
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
            bool fast = false;
            Engine.ISdlInputDevice frameConnection = null;
            (float Hz, float Amp, bool Streaming, bool Test, bool Remote, long Now) frame = default;
            Func<RemoteToneRequest> latestRequest = () => Volatile.Read(ref s.RemoteRequest);
            Action dispatch = () =>
            {
                lock (_lock)
                {
                    if (_suppressed || !s.Running || !_sinks.Contains(s)
                        || !ReferenceEquals(frameConnection, s.Connection) || !SinkConnectionIsCurrent(s))
                    {
                        frame.Streaming = false;
                        return;
                    }
                }
                frame.Streaming = DispatchToneFrame(s, frame.Hz, frame.Amp, frame.Streaming, frame.Test, frame.Remote, frame.Now);
            };

            // #371 follow-up: the idle catch-up drain's closures, allocated
            // once per sink thread (the idle loop must not churn the GC).
            Func<double> drainDepthMs = () =>
            {
                double d = 0;
                try
                {
                    var pb = s.PersonaBuf;
                    if (pb != null) d = pb.BufferedDuration.TotalMilliseconds;
                    var mb = s.MirrorBuf;
                    if (mb != null)
                    {
                        double m = mb.BufferedDuration.TotalMilliseconds;
                        if (m > d) d = m;
                    }
                }
                catch { }
                return d;
            };
            Func<(bool Read, bool Content)> drainBlock = () =>
            {
                long wakeMs = Environment.TickCount64;
                if (s.PcmCapable)
                {
                    // The full tick: reads 10 ms, checks audibility, arms
                    // and submits when the backlog carries an onset. Only
                    // with a live handle; a sink mid-teardown skips it.
                    return DrainIdlePcm(s, wakeMs);
                }
                int n = 0;
                try { n = s.MonoSource.Read(monoF, 0, SamplesPerTick); } catch { }
                float pk = 0f;
                for (int i = 0; i < n; i++) { float a = monoF[i]; if (a < 0f) a = -a; if (a > pk) pk = a; }
                if (pk > 0.002f) { s.LastContentMs = wakeMs; return (true, true); }
                return (true, false);
            };
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long freq = System.Diagnostics.Stopwatch.Frequency;
                long intervalTicks = freq / TickHz;
                long next = sw.ElapsedTicks + intervalTicks;

                while (s.Running)
                {
                    frameConnection = s.Connection;
                    int got = 0;
                    // #381: PCM-capable sinks read the mixer through their
                    // own stereo chain inside StreamTritonPcmTick; reading
                    // the mono chain here too would double-drain it.
                    if (!s.PcmCapable)
                        try { got = s.MonoSource.Read(monoF, 0, SamplesPerTick); } catch { }
                    for (int i = got; i < SamplesPerTick; i++) monoF[i] = 0f;

                    // Cheap silence gate: an idle sink must not run the per-tick
                    // frequency reduction (an autocorrelation/FFT) on pure silence.
                    // That was ~14% of a core per assigned haptic pad doing nothing.
                    // Scan the peak first; only reduce when there is real signal.
                    long nowMs = Environment.TickCount64;

                    // Low-cadence (mode, limit) refresh for the #202 filter.
                    if (nowMs - s.ToneCfgRefreshMs >= 250)
                    {
                        s.ToneCfgRefreshMs = nowMs;
                        try
                        {
                            var tf = ToneFilterProvider;
                            (s.ToneFilterMode, s.ToneLimitHz) = tf != null
                                ? tf(s.Slot, s.DeviceGuid) : (ToneFilterOff, 800);
                        }
                        catch { s.ToneFilterMode = ToneFilterOff; }

                        // #271 item 1: persona-haptics attach/detach, on THIS
                        // thread so the mixer input set only mutates from its
                        // own reader side (the mirror discipline).
                        try
                        {
                            var php = PersonaHapticsProvider;
                            (bool pOn, int pGain) = php != null
                                ? php(s.Slot, s.DeviceGuid) : (false, 100);
                            if (pOn && !s.PersonaOn && s.MacroMixer != null)
                            {
                                s.PersonaBuf = new BufferedWaveProvider(new WaveFormat(MixRate, 16, 2))
                                {
                                    BufferDuration = TimeSpan.FromMilliseconds(250),
                                    DiscardOnBufferOverflow = true,
                                    ReadFully = true,
                                };
                                s.PersonaVolume = new VolumeSampleProvider(s.PersonaBuf.ToSampleProvider());
                                s.MacroMixer.AddMixerInput(s.PersonaVolume);
                                s.PersonaOn = true;
                                RecomputePersonaMask();
                            }
                            else if (!pOn && s.PersonaOn)
                            {
                                DetachPersonaInput(s);
                            }
                            if (s.PersonaVolume != null)
                                s.PersonaVolume.Volume = Math.Clamp(pGain, 25, 300) / 100f;
                        }
                        catch { }

                        // #381: PCM low-pass cutoff refresh, same cadence.
                        // SetCutoff runs on this thread between reads, the
                        // MirrorDsp swap discipline.
                        if (s.PcmFilter != null && s.Family == Family.Steam2026)
                        {
                            try
                            {
                                var lpp = TritonLowPassProvider;
                                int lpHz = lpp != null ? lpp(s.Slot, s.DeviceGuid) : 250;
                                if (lpHz != s.PcmCfgHz)
                                {
                                    s.PcmCfgHz = lpHz;
                                    s.PcmFilter.SetCutoff(lpHz);
                                }
                            }
                            catch { }
                        }

                        // #371 follow-up diagnostic (the requester's ask):
                        // the wall-clock-fed input depths and the catch-up
                        // counter, emitted armed or idle, any family, so
                        // input-stage accumulation is directly observable.
                        if ((s.PersonaOn || s.MirrorOn) && nowMs - s.BufDiagLastMs >= 5000)
                        {
                            s.BufDiagLastMs = nowMs;
                            double pMs = 0, mMs = 0;
                            try { var pb = s.PersonaBuf; if (pb != null) pMs = pb.BufferedDuration.TotalMilliseconds; } catch { }
                            try { var mb = s.MirrorBuf; if (mb != null) mMs = mb.BufferedDuration.TotalMilliseconds; } catch { }
                            PadForge.Engine.SdlDiagLog.WriteLine(
                                $"HAPTICBUF slot={s.Slot} personaMs={pMs:F0} mirrorMs={mMs:F0} idleDrained={s.IdleDrainBlocks}");
                        }
                    }

                    float toneHz, amp;
                    bool testActive = s.TestUntilMs > nowMs;
                    var remoteRequest = Volatile.Read(ref s.RemoteRequest);
                    bool remoteActive = !testActive && remoteRequest != null
                        && remoteRequest.UntilMs > nowMs && remoteRequest.IsCurrent
                        && ReferenceEquals(remoteRequest.Source, s.Connection);
                    if (testActive)
                    {
                        // Direct fixed test tone: a KNOWN frequency driven straight to
                        // the encoder, never through the mixer/resampler/pitch reducer.
                        // A pure tone is never detected (no garble) and the reducer never
                        // caches it (no bleed). The mono mix is drained but unused; no
                        // beep is injected for haptic devices (see the Test button).
                        toneHz = s.TestHz; amp = 1.0f;
                    }
                    else if (remoteActive)
                    {
                        // Owner lane (#138 x #147): a linked consumer reduced its
                        // macro mix and shipped the pair; drive it straight to the
                        // encoder, same direct idiom as the test tone.
                        toneHz = remoteRequest.Hz; amp = remoteRequest.Amplitude;
                    }
                    else
                    {
                        // Cheap silence gate: an idle sink must not run the per-tick
                        // frequency reduction (autocorrelation) on pure silence.
                        float peak = 0f;
                        for (int i = 0; i < SamplesPerTick; i++) { float a = monoF[i]; if (a < 0f) a = -a; if (a > peak) peak = a; }
                        if (peak <= 0.002f) { toneHz = 0f; amp = 0f; }
                        else { (toneHz, amp) = s.Reducer.Push(monoF, SamplesPerTick); }
                    }

                    // #202 high-tone filter, upstream of the family switch so
                    // every encoder sees the same filtered pair. Runs on the
                    // test tone too (the Test button must not lie about the
                    // setting). Owner-side remote frames are exempt: the
                    // consumer applied ITS filter before shipping, same
                    // principle as the slot volume below.
                    if (!remoteActive && !s.PcmCapable)
                        (toneHz, amp) = ApplyToneFilter(s.ToneFilterMode, s.ToneLimitHz,
                            toneHz, amp, ref s.ToneLastPassHz, ref s.ToneAboveLatch);

                    // This sink owns its loudness (SoundMacroService leaves the
                    // master volume out of its placements, PlacementVolume, as
                    // it does for a DualSense, whose dispatcher applies the slot
                    // volume as the firmware volume byte per report). Apply the same slot
                    // volume here at the sink: it reaches the Triton/Joy-Con gain
                    // and gates the pitch-only 0x8F square. Covers macro sounds,
                    // the system-audio mirror, and the Test button alike. Remote
                    // frames are exempt: the consumer applied ITS slot volume
                    // before shipping, and the owner is a pure transcoder.
                    if (!remoteActive)
                        amp *= Math.Clamp(SoundMacroService.GetSlotVolume(s.Slot) / 100f, 0f, 1f);

                    bool audible = amp > 0.02f;
                    if (audible) s.LastContentMs = nowMs;
                    bool streaming = testActive || (nowMs - s.LastContentMs) < HangoverMs;
                    if (remoteActive) RemoteToneDispatchReady?.Invoke(s.DeviceGuid, remoteRequest);

                    frame = (toneHz, amp, streaming, testActive, remoteActive, nowMs);
                    var owner = s.OwnerDevice;
                    if (owner == null) frame.Streaming = false;
                    else lock (owner.OutputSync)
                    {
                        if (!ReferenceEquals(owner, s.OwnerDevice)) frame.Streaming = false;
                        else if (remoteActive)
                        {
                            // Keep the request and device gates through the actual write.
                            if (!ReferenceEquals(owner, remoteRequest.Device)
                                || !remoteRequest.TryPublish(latestRequest, dispatch)) frame.Streaming = false;
                        }
                        else if (testActive || ReferenceEquals(remoteRequest, latestRequest())) dispatch();
                        else frame.Streaming = false;
                    }
                    streaming = frame.Streaming;

                    // #219 touchpad swipe-haptic ticks, drained after the tone
                    // dispatch so a pulse and a tone re-arm never land in the
                    // same tick out of order.
                    DispatchQueuedPulse(s, nowMs);

                    if (streaming)
                    {
                        if (!fast)
                        {
                            timeBeginPeriod(1);
                            try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; } catch { }
                            fast = true;
                        }
                        long spin = freq / 2000; // ~0.5 ms
                        while (s.Running && (next - sw.ElapsedTicks) > spin) Thread.Sleep(1);
                        while (s.Running && sw.ElapsedTicks < next) Thread.SpinWait(16);
                        next += intervalTicks;
                    }
                    else
                    {
                        if (fast)
                        {
                            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
                            timeEndPeriod(1);
                            fast = false;
                        }
                        Thread.Sleep(15); // idle: coarse timer, minimal CPU, no poll preemption
                        next = sw.ElapsedTicks + intervalTicks;

                        // #371 follow-up: hold the wall-clock-fed inputs at
                        // one tick of depth. Only persona and mirror write
                        // in wall-clock time; a sink without either cannot
                        // accumulate and keeps today's idle cost.
                        if (s.PersonaOn || s.MirrorOn)
                            s.IdleDrainBlocks += IdleCatchUpDrainOwned(drainDepthMs, drainBlock);
                    }
                }
            }
            finally { if (fast) timeEndPeriod(1); }
        }

        private static void DispatchQueuedPulse(Sink s, long nowMs)
        {
            int pulseSides, clickSides;
            float amplitude, left, right, clickLeft, clickRight;
            lock (_lock)
            {
                pulseSides = Interlocked.Exchange(ref s.PulsePendingSides, 0);
                amplitude = s.PulseAmp;
                left = s.PulseAmpLeft;
                right = s.PulseAmpRight;
                s.PulseAmp = s.PulseAmpLeft = s.PulseAmpRight = 0f;
                clickSides = Interlocked.Exchange(ref s.ClickPendingSides, 0);
                clickLeft = s.ClickAmpLeft;
                clickRight = s.ClickAmpRight;
                s.ClickAmpLeft = s.ClickAmpRight = 0f;
            }
            if (s.PcmCapable && s.PcmArmed)
            {
                // #381: while the stream carries content, a tick or a click
                // plays inside it. No reference shows the stock firmware
                // playing a 0x82 effect over a running stream (#622). Only
                // the stream's own content keeps it armed: a tick or a click
                // no longer extends it, so 2 s after that content ends the
                // stream stops and the pad's own effects take over again.
                // A click plays at its full amplitude and a tick at 0.6 of
                // its own, about 4 dB apart, as the pad's own levels are
                // (+6 dB for a click, +2 dB for a tick).
                if ((clickSides & 1) != 0) s.PcmPulseEnvLeft = Math.Max(s.PcmPulseEnvLeft, Math.Clamp(clickLeft, 0f, 1f));
                if ((clickSides & 2) != 0) s.PcmPulseEnvRight = Math.Max(s.PcmPulseEnvRight, Math.Clamp(clickRight, 0f, 1f));
                if ((pulseSides & 1) != 0) s.PcmPulseEnvLeft = Math.Max(s.PcmPulseEnvLeft, Math.Clamp(left, 0f, 1f) * 0.6f);
                if ((pulseSides & 2) != 0) s.PcmPulseEnvRight = Math.Max(s.PcmPulseEnvRight, Math.Clamp(right, 0f, 1f) * 0.6f);
                return;
            }
            // A click goes first, past the tick cap (#622). A remote sink's
            // closing zero frame waits for a dispatch with no click, so the
            // click's own blip is not cut to nothing.
            bool clicked = clickSides != 0;
            if (clicked)
                SendTouchpadPulses(s, clickSides, Math.Max(clickLeft, clickRight), clickLeft, clickRight, nowMs, click: true);
            if (pulseSides != 0 || (!clicked && s.PulseRemoteZeroPending))
                SendTouchpadPulses(s, pulseSides, amplitude, left, right, nowMs, click: false);
        }

        private static void StreamJoyConTick(Sink s, float toneHz, float amp, bool streaming, bool testActive, long nowMs)
        {
            // HAPTICDIAG: transition-only (streaming edge), never per-tick.
            // Answers "is anything driving this coil at all", which no
            // existing signal could (2026-07-24 rumble regression).
            if (streaming != s.JoyConWasStreaming)
            {
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"HAPTICDIAG stream={(streaming ? "ON" : "off")} family={s.Family} slot={s.Slot}"
                    + $" handle={(s.Handle != IntPtr.Zero ? "OPEN" : "NULL")} tone={toneHz:F0}Hz amp={amp:F2} test={testActive}");
            }
            // Dual-coil combined pair (#223): both children live, so the tone
            // routes by the slot's commanded motor sides. A degraded pair
            // (second child unresolved) and every single Joy-Con / Pro keep the
            // exact #184/#147 single-handle behavior below.
            bool dual = s.Family == Family.JoyConPair && s.PairSecondHandle != IntPtr.Zero;
            if (streaming)
            {
                var tone4 = HapticToneEncoder.EncodeJoyConRumble(toneHz, amp);
                if (dual)
                {
                    bool leftHot = true, rightHot = true;
                    if (!testActive)
                    {
                        // The Audio group Test button is exempt: it diagnoses the
                        // sink, so it must prove BOTH coils regardless of what a
                        // game happens to be rumbling. Everything else consults
                        // the slot's merged motor snapshot (RemoteDriven sinks
                        // have Slot -1 and fall through to both-coils).
                        bool leftActive = false, rightActive = false;
                        var p = SlotRumbleActiveProvider;
                        if (p != null && s.Slot >= 0)
                        {
                            try { (leftActive, rightActive) = p(s.Slot); } catch { }
                        }
                        (leftHot, rightHot) = ResolvePairSides(leftActive, rightActive, nowMs,
                            ref s.PairLeftMotorLastMs, ref s.PairRightMotorLastMs);
                    }
                    // Hot side: drive its coil every tick (quiet dips included)
                    // so the firmware FIFO stays fed. Cold side: ONE neutral on
                    // the hot->cold edge, then quiet, the JoyConWasStreaming
                    // idiom per side (no 100 Hz neutral spam on the shared link).
                    StreamPairSide(s, rightSide: false, hot: leftHot, tone4, ref s.PairLeftWasHot);
                    StreamPairSide(s, rightSide: true, hot: rightHot, tone4, ref s.PairRightWasHot);
                }
                else
                {
                    // Cue active: drive the coil every tick (quiet dips included)
                    // so the firmware FIFO stays fed.
                    JoyConWriteRumble(s, tone4);
                }
                s.JoyConWasStreaming = true;
            }
            else if (s.JoyConWasStreaming)
            {
                // Cue just ended: stop the coil with ONE neutral, then go quiet
                // (no 100 Hz neutral spam fighting SDL on the shared link).
                var neutral = HapticToneEncoder.JoyConNeutral();
                if (dual)
                {
                    JoyConPairWriteSide(s, rightSide: false, neutral);
                    JoyConPairWriteSide(s, rightSide: true, neutral);
                    s.PairLeftWasHot = false;
                    s.PairRightWasHot = false;
                }
                else
                {
                    JoyConWriteRumble(s, neutral);
                }
                s.JoyConWasStreaming = false;
            }
        }

        // One side of the dual pair per tick: tone while hot, one neutral on
        // the hot->cold edge, then silent until the side re-heats.
        private static void StreamPairSide(Sink s, bool rightSide, bool hot, byte[] tone4, ref bool wasHot)
        {
            if (hot)
            {
                JoyConPairWriteSide(s, rightSide, tone4);
                wasHot = true;
            }
            else if (wasHot)
            {
                JoyConPairWriteSide(s, rightSide, HapticToneEncoder.JoyConNeutral());
                wasHot = false;
            }
        }

        private static void StreamSteamTick(Sink s, float toneHz, float amp, bool streaming)
        {
            // The 0x8F square wave sustains (repeat 0x7FFF), so re-arm only on an
            // on->off / off->on edge or a pitch shift, not every tick. The 2015 pad
            // has TWO haptics (left + right grip); SteamHapticsSinger drives channels
            // 0 and 1, so play the tone on both for full output. The square encodes
            // pitch only: amplitude is not encoded, and SteamSendBlob gives every
            // pulse the same +6 dB gain (#621).
            if (streaming)
            {
                bool firstArm = !s.SteamOn;
                bool pitchShift = firstArm || Math.Abs(toneHz - s.SteamLastFreq) > s.SteamLastFreq * 0.03f + 1f;
                // Same 40 ms re-arm cap as the Triton path: a pitch-edge flood is
                // a feature-report control transfer per tick here, which the
                // stream comments already flag as saturating. A fresh cue always
                // arms immediately.
                if (pitchShift && (firstArm || Environment.TickCount64 - s.SteamLastBurstMs >= 40))
                {
                    SteamSendBlob(s, HapticToneEncoder.EncodeSteamClassic(toneHz, durationSeconds: -1.0, haptic: 0));
                    SteamSendBlob(s, HapticToneEncoder.EncodeSteamClassic(toneHz, durationSeconds: -1.0, haptic: 1));
                    s.SteamOn = true;
                    s.SteamLastFreq = toneHz;
                    s.SteamLastBurstMs = Environment.TickCount64;
                }
            }
            else if (s.SteamOn)
            {
                SteamStop(s);
            }
        }

        // ── Steam Controller 2026 / Triton: 0x83 LFO-tone OUTPUT report ──
        // Mirrors SteamHapticsSinger's Triton path: drive ALL FOUR LRAs (trackpad
        // L/R + grip L/R, actuator ids 0,1,3,4), each its own 0x83 command, with a
        // 0x7FFF (sustain) duration so a held note needs no re-send. Re-arm only on a
        // pitch change or a meaningful amplitude step (the gain byte tracks the
        // envelope), not every tick -- each 0x83 re-triggers the attack, so a 100 Hz
        // flood latches into a stuck tone. Writes go direct to our own handle.
        private static void StreamTritonTick(Sink s, float toneHz, float amp, bool streaming)
        {
            if (streaming)
            {
                bool firstArm = !s.SteamOn;
                bool pitchShift = firstArm || Math.Abs(toneHz - s.SteamLastFreq) > s.SteamLastFreq * 0.03f + 1f;
                bool ampStep = Math.Abs(amp - s.SteamLastAmp) > 0.10f;
                long nowMs = Environment.TickCount64;
                // Re-arm bursts are capped at 40 ms (SDL's TRITON_RUMBLE_RESEND_
                // INTERVAL_MS, Valve's own write cadence for this pad). Without the
                // cap, busy audio re-arms 4 actuators at up to 100 Hz and the flood
                // wedges the haptic engine into a garbled state that persists into
                // later cues (observed on hardware, 2026-07-01). A fresh cue always
                // arms immediately.
                // A fresh cue arms immediately unless the PREVIOUS attempt
                // failed (ArmRetryPending): failed arms respect the 40 ms
                // cadence too, or a refusing device would eat the burst at
                // 100 Hz, the flood-wedge hazard the cap exists for (C17).
                bool cadenceOk = firstArm && !s.ArmRetryPending
                    || nowMs - s.SteamLastBurstMs >= 40;
                if ((pitchShift || ampStep) && cadenceOk)
                {
                    bool allOk = true;
                    if (firstArm)
                    {
                        // BLE ONLY. The wired bench matrix (2026-07-27, four
                        // builds) tracks BURST SIZE, not the 0x80: 5-write and
                        // 8-write bursts garbled most clicks whatever their
                        // report mix, and the 4-write bare burst was mostly
                        // clean. Wired stays minimal (bare arms); BLE keeps
                        // the proven 2026-07-01 wedge reset, where the radio
                        // batches the burst and the firmware drains it at
                        // its own pace.
                        if (!s.TritonSerialLane)
                            allOk &= TritonSend(s, HapticToneEncoder.EncodeTritonRumbleClear());
                        PadForge.Engine.SdlDiagLog.WriteLine(
                            $"HAPTICDIAG triton-arm slot={s.Slot} hz={toneHz:F0} amp={amp:F2} outlen={s.OutLen} wf={(s.UseWriteFile ? 1 : 0)} serial={(s.TritonSerialLane ? 1 : 0)}");
                    }
                    // Bare arms, one 0x83 per actuator. Wired drives the
                    // PROVEN PAIR only (see TritonActuatorsWired): the
                    // standalone probe showed four-tone wired garbles at the
                    // firmware regardless of burst shape, while pad+grip is
                    // clean and loud enough.
                    foreach (int hap in s.TritonSerialLane
                        ? HapticToneEncoder.TritonActuatorsWired
                        : HapticToneEncoder.TritonActuators)
                        allOk &= TritonSend(s, HapticToneEncoder.EncodeTritonTone(hap, toneHz, amp));
                    // Commit the armed state only when every write landed
                    // (C17): committing a FAILED arm as "on" suppressed the
                    // edge-only model's one retry, and a failed STOP left
                    // the previous 0x7FFF sustain running while the state
                    // said silent. The burst stamp commits either way so
                    // the cadence holds.
                    s.SteamLastBurstMs = nowMs;
                    s.ArmRetryPending = !allOk;
                    if (allOk)
                    {
                        s.SteamOn = true;
                        s.SteamLastFreq = toneHz;
                        s.SteamLastAmp = amp;
                    }
                }
            }
            else if (s.SteamOn)
            {
                if (TritonStop(s))
                {
                    s.SteamOn = false;
                    s.SteamLastAmp = 0f;
                }
                // Failed stop: SteamOn stays true, so this branch retries
                // next tick until the stop lands or Reconcile tears the
                // sink down (a dead handle fails in microseconds and the
                // writefail line is edge-gated).
            }
        }

        private static bool TritonSend(Sink s, byte[] report)
        {
            // Teardown fence (C18): once teardown has sent its final stop,
            // a stream tick still in flight must not re-arm the actuator.
            // The teardown's own stop fan goes through TritonSendCore.
            if (s.TornDown) return false;
            return TritonSendCore(s, report);
        }

        private static bool TritonSendCore(Sink s, byte[] report)
        {
            if (s.Handle == IntPtr.Zero) return false;
            // Back-to-back, no pacing: the best wired shape benched
            // (2026-07-27 matrix). A 5 ms inter-write pacing experiment
            // (c3d1dc9f) benched 0-in-30 clean and is reverted; wider
            // actuator-start spread garbles MORE, so arms land as tight as
            // the pipe allows, exactly like SteamHapticsSinger's chord
            // writes (main.cpp:443-464, back-to-back hid_write per channel).
            // Padded to the queried OutputReportByteLength (HID output writes require
            // exactly that; SteamHapticsSinger writes the full 64-byte report).
            return HidOutputWrite(s, ResizeOut(report, Math.Max(report.Length, s.OutLen)));
        }

        private static bool TritonStop(Sink s)
        {
            if (s.Handle == IntPtr.Zero) return false;
            // Per-actuator 0x83 stop form (gain 0x80), the reference note-off.
            // Back-to-back like the arm: the four LRAs are driven
            // phase-locked. A 3 ms stagger experiment (2026-07-26, aimed at
            // an old-firmware pad) de-phased the actuators and read as
            // garble on current firmware; reverted the same night.
            bool allOk = true;
            foreach (int hap in s.TritonSerialLane
                ? HapticToneEncoder.TritonActuatorsWired
                : HapticToneEncoder.TritonActuators)
                allOk &= TritonSendCore(s, HapticToneEncoder.EncodeTritonTone(hap, 0f, 0f));
            // NO 0x80 on the wired lane. This stop fan IS the reference
            // teardown -- the Singer's abortPlaying sends exactly NOTE_STOP
            // per channel (main.cpp:556-561), nothing else.
            return allOk;
        }


        // ── Steam Deck (Jupiter): classic 0x8F feature blob, same as the 2015 pad ──
        private static void StreamSteamDeckTick(Sink s, float toneHz, float amp, bool streaming)
        {
            // The Deck's built-in controller IS the Steam Controller 0x8F path.
            // SteamControllerSinger opens 0x1205 (main.cpp:58) and drives it with the
            // same SteamController_PlayNote 0x8F square wave as the wired pad (README:
            // "the Steam Deck is also supported... very similar to the Steam
            // Controller"), with a real period frequency. The earlier 0xEA path came
            // from SteamHapticsSinger's Jupiter report, whose freq table was a stub
            // (midiFrequencyDk = {440,0,0...}), so it never played a real note.
            // Transport: our own feature handle (SteamFeatureWrite = SET_REPORT,
            // report id 0, byte-identical to SteamControllerSinger's
            // libusb_control_transfer(0x21,9,0x0300,2,blob,64)). NOT SDL -- the Deck's
            // SDL driver (SDL_hidapi_steamdeck.c) only forwards 0xEB rumble, not 0x8F.
            // The Deck's 0x8F square goes out in the 7-byte form with no gain, pitch
            // only, so amp just gates.
            if (streaming)
            {
                bool firstArm = !s.SteamOn;
                bool pitchShift = firstArm || Math.Abs(toneHz - s.SteamLastFreq) > s.SteamLastFreq * 0.03f + 1f;
                // Same 40 ms re-arm cap as the Triton/2015 paths (see those ticks).
                if (pitchShift && (firstArm || Environment.TickCount64 - s.SteamLastBurstMs >= 40))
                {
                    SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(toneHz, durationSeconds: -1.0, haptic: 0));
                    SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(toneHz, durationSeconds: -1.0, haptic: 1));
                    s.SteamOn = true;
                    s.SteamLastFreq = toneHz;
                    s.SteamLastBurstMs = Environment.TickCount64;
                }
            }
            else if (s.SteamOn)
            {
                SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 0));
                SteamFeatureWrite(s, HapticToneEncoder.EncodeSteamClassic(0f, 0.0, haptic: 1));
                s.SteamOn = false;
            }
        }

        // Steam Deck 0x8F feature write: prepend the report-id byte, size to
        // FeatureReportByteLength (same translation as the 2015 0x8F path).
        private static void SteamFeatureWrite(Sink s, byte[] blob)
        {
            if (s.Handle == IntPtr.Zero) return;
            int n = s.FeatLen > 0 ? s.FeatLen : blob.Length + 1;
            var buf = new byte[n];
            buf[0] = 0x00;
            Array.Copy(blob, 0, buf, 1, Math.Min(blob.Length, n - 1));
            try { FeatureReportWriter(s.Handle, buf, buf.Length); } catch { }
        }

        // ── SInput (#584): type 1 frames in output report 0x03 ──
        // The pad holds the last frame (HOJA core_sinput.c:81), so this writes
        // when the tone changes, not every tick, and ONE stop when the cue
        // ends: the Joy-Con lane's one-neutral-then-quiet shape. A held tone
        // is sent again every SInputRefreshMs, because SDL's own rumble write
        // (type 2, SDL_hidapi_sinput.c:760-782) replaces the frame the pad
        // holds whenever a game changes its rumble. A touchpad pulse's frame
        // (SendTouchpadPulses) holds until SInputPulseUntilMs, then the same
        // stop ends it unless a tone has taken the pad over.
        internal const int SInputRefreshMs = 50;

        private static void StreamSInputTick(Sink s, float toneHz, float amp, bool streaming, long nowMs)
        {
            if (streaming)
            {
                int hz = amp > 0f ? (int)MathF.Round(HapticToneEncoder.FoldSInputFrequency(toneHz)) : 0;
                int amp16 = HapticToneEncoder.SInputAmplitude(amp);
                if (amp16 == 0) hz = 0;
                bool refresh = amp16 != 0 && nowMs - s.SInputLastWriteMs >= SInputRefreshMs;
                if (hz != s.SInputLastHz || amp16 != s.SInputLastAmp || refresh)
                {
                    if (!s.SInputOn)
                        PadForge.Engine.SdlDiagLog.WriteLine(
                            $"HAPTICDIAG stream=ON family={s.Family} slot={s.Slot} handle={(s.Handle != IntPtr.Zero ? "OPEN" : "NULL")} tone={toneHz:F0}Hz amp={amp:F2}");
                    if (SInputWrite(s, HapticToneEncoder.EncodeSInputHaptics(toneHz, amp, amp)))
                    {
                        s.SInputLastHz = hz;
                        s.SInputLastAmp = amp16;
                        s.SInputLastWriteMs = nowMs;
                    }
                    s.SInputOn = true;
                }
                s.SInputPulseUntilMs = 0;
            }
            else if (s.SInputOn && nowMs >= s.SInputPulseUntilMs)
            {
                // A failed stop keeps SInputOn, so the next tick retries it.
                if (SInputWrite(s, HapticToneEncoder.EncodeSInputHaptics(0f, 0f, 0f)))
                {
                    s.SInputOn = false;
                    s.SInputLastHz = s.SInputLastAmp = -1;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"HAPTICDIAG stream=off family={s.Family} slot={s.Slot}");
                }
            }
        }

        /// <summary>One SInput command report on the sink's handle, padded to
        /// the queried OutputReportByteLength (48 on every SInput descriptor,
        /// SINPUT-LIB-HID sinput_lib_hid.c:123-130).</summary>
        private static bool SInputWrite(Sink s, byte[] report)
            => s.Handle != IntPtr.Zero && HidOutputWrite(s, ResizeOut(report, Math.Max(report.Length, s.OutLen)));

        /// <summary>How long an SInput touchpad pulse holds before its stop,
        /// two 10 ms stream ticks. SInput has no one-shot tick: the pad keeps
        /// the frame until the next one.</summary>
        internal const int SInputPulseMs = 20;

        /// <summary>The pulse pitch, the 160 Hz the Triton's PCM lane uses for
        /// the same tick (PcmPulseHz).</summary>
        private const float SInputPulseHz = PcmPulseHz;

        // ── #219 touchpad swipe-haptic tick and #622 click delivery ──
        // One-shot per-side pulses, family-specific:
        //   Steam 2015 / Deck: 0x8F FireHapticPulse, on-time 200-1200 µs by
        //     intensity, off 600 µs, count 1 (DS4MapperTest's TouchpadCircular
        //     feedback packet, SteamControllerDevice.cs:404-489), for a tick
        //     and a click alike, each at its own intensity.
        //   Triton: the pad's own effect, 0x82 HAPTIC_COMMAND tick or click,
        //     one report per pad with the side as an index, 0 left, 1 right,
        //     at a gain below the pad's lizard-mode level
        //     (HapticToneEncoder.EncodeTritonHapticCommand, #622).
        //   Remote (peer:// consumer sink): no native tick crosses the link;
        //     ship a one-frame tone blip through the #147 haptic-tone relay
        //     and close it with a zero frame on the next tick.
        // A click always goes and holds the next tick back by the 40 ms cap,
        // so a tick never lands on it (SteamlessController,
        // SteamController.cpp:475-482). Runs on the sink's stream thread
        // only, so pulse writes serialize with tone writes on the same
        // handle.

        /// <summary>Remote-blip pitch. 880 Hz, the TriggerTestTone default,
        /// rendered for ~one stream tick so it lands as a short tick.</summary>
        private const float PulseRemoteToneHz = 880f;

        private static void SendTouchpadPulses(Sink s, int sides, float amplitude, float left, float right, long nowMs, bool click)
        {
            if (s.Remote)
            {
                if (sides != 0)
                {
                    float rAmp = Math.Clamp(amplitude, 0f, 1f);
                    RemoteLinkOutputRouter.ShipHapticTone(s.HidPath, PulseRemoteToneHz, rAmp);
                    s.PulseRemoteZeroPending = true;
                }
                else if (s.PulseRemoteZeroPending)
                {
                    RemoteLinkOutputRouter.ShipHapticTone(s.HidPath, 0f, 0f);
                    s.PulseRemoteZeroPending = false;
                }
                return;
            }
            if (sides == 0) return;
            if (s.Handle == IntPtr.Zero && s.GamepadHandle == IntPtr.Zero) return;

            // Same 40 ms re-arm cap as the tone paths (SDL's
            // TRITON_RUMBLE_RESEND_INTERVAL_MS): a fast swipe coalesces
            // instead of flooding the haptic engine (the 0x83 flood wedge,
            // observed on hardware 2026-07-01, argues for capping every
            // burst lane on this handle). A click is two at most per press,
            // so it skips the cap, and its stamp below holds the next tick
            // back.
            if (!click && nowMs - s.PulseLastSendMs < 40)
            {
                // Restore the whole request and retain any newer, louder pulse.
                lock (_lock)
                {
                    s.PulseAmp = Math.Max(s.PulseAmp, amplitude);
                    s.PulseAmpLeft = Math.Max(s.PulseAmpLeft, left);
                    s.PulseAmpRight = Math.Max(s.PulseAmpRight, right);
                    Interlocked.Or(ref s.PulsePendingSides, sides);
                }
                return;
            }
            s.PulseLastSendMs = nowMs;
            float pAmp = Math.Clamp(amplitude, 0f, 1f);
            if (pAmp <= 0f) return;

            switch (s.Family)
            {
                case Family.Steam:
                case Family.SteamDeck:
                {
                    int onUs = HapticToneEncoder.SteamPulseOnTimeUs(pAmp);
                    if ((sides & 0x1) != 0)
                    {
                        var blob = HapticToneEncoder.EncodeSteamClassicPulse(
                            HapticToneEncoder.SteamPulsePadLeft, onUs,
                            HapticToneEncoder.SteamPulseOffTimeUs, 1);
                        if (s.Family == Family.Steam) SteamSendBlob(s, blob);
                        else SteamFeatureWrite(s, blob);
                    }
                    if ((sides & 0x2) != 0)
                    {
                        var blob = HapticToneEncoder.EncodeSteamClassicPulse(
                            HapticToneEncoder.SteamPulsePadRight, onUs,
                            HapticToneEncoder.SteamPulseOffTimeUs, 1);
                        if (s.Family == Family.Steam) SteamSendBlob(s, blob);
                        else SteamFeatureWrite(s, blob);
                    }
                    // The 0x8F pulse replaces whatever the channel was
                    // playing, so a streaming square must re-arm. Clearing
                    // SteamOn makes the next tone tick a fresh cue (the
                    // TriggerTestTone idiom); an idle sink is unaffected.
                    s.SteamOn = false;
                    break;
                }
                case Family.Steam2026:
                {
                    // The pad's own tick or click, one 0x82 report per pad:
                    // the side is an index, 0 for the left pad and 1 for the
                    // right (#622). Each is a one-shot that coexists with the
                    // 0x83 tone stream: SteamlessController fires them beside
                    // its rumble heartbeat without re-arming, so no SteamOn
                    // reset.
                    byte command = click ? HapticToneEncoder.TritonCommandClick : HapticToneEncoder.TritonCommandTick;
                    int ceiling = click ? HapticToneEncoder.TritonClickCeilingDb : HapticToneEncoder.TritonTickCeilingDb;
                    if ((sides & 0x1) != 0
                        && HapticToneEncoder.TritonGainDb(left > 0f ? left : pAmp, ceiling) is int leftDb)
                        TritonSend(s, HapticToneEncoder.EncodeTritonHapticCommand(
                            HapticToneEncoder.TritonSideLeftPad, command, leftDb));
                    if ((sides & 0x2) != 0
                        && HapticToneEncoder.TritonGainDb(right > 0f ? right : pAmp, ceiling) is int rightDb)
                        TritonSend(s, HapticToneEncoder.EncodeTritonHapticCommand(
                            HapticToneEncoder.TritonSideRightPad, command, rightDb));
                    break;
                }
                case Family.SInput:
                {
                    // Pad 0 is the left actuator and pad 1 the right, the
                    // side OpenPuck plays each half on (mode_sinput.cpp:292-307).
                    // The frame holds for SInputPulseMs, then StreamSInputTick
                    // stops it. A tone streaming meanwhile re-sends itself on
                    // the next tick, since the pulse replaced the frame it was
                    // holding.
                    float l = (sides & 0x1) != 0 ? Math.Clamp(left > 0f ? left : pAmp, 0f, 1f) : 0f;
                    float r = (sides & 0x2) != 0 ? Math.Clamp(right > 0f ? right : pAmp, 0f, 1f) : 0f;
                    if (SInputWrite(s, HapticToneEncoder.EncodeSInputHaptics(SInputPulseHz, l, r)))
                    {
                        s.SInputOn = true;
                        s.SInputPulseUntilMs = nowMs + SInputPulseMs;
                        s.SInputLastHz = s.SInputLastAmp = -1;
                    }
                    break;
                }
                // Joy-Con families have no touchpad; nothing queues for them.
                default: break;
            }
        }

        private static byte[] ResizeOut(byte[] report, int outLen)
        {
            if (report.Length >= outLen) return report;
            var buf = new byte[outLen];
            Array.Copy(report, buf, report.Length);
            return buf;
        }

        /// <summary>Tears down every haptic-tone sink. Call on app shutdown
        /// alongside the Sony/Wii service shutdowns.</summary>
        public static void Shutdown()
        {
            _suppressed = true;
            // Paired with the subscription in EnsureStarted. Static event, so
            // an un-removed handler would keep this class reachable and fire
            // writes at torn-down handles after shutdown.
            NfcTagRegistry.ControllerTagDetected -= OnControllerTagDetected;
            // Snapshot under the lock, tear down OUTSIDE it. TeardownSink does a
            // Thread.Join(3000) and a WASAPI capture dispose; holding _lock across
            // those stalls every other _lock caller (GetSlotSinkMixers macro playback,
            // Reconcile) for up to 3 s per sink. This matches AudioPassthroughService.
            // Shutdown, WiiSpeakerService.Shutdown, and this service's own Reconcile,
            // which all tear down outside the lock.
            List<Sink> drop;
            lock (_lock)
            {
                try { _reconcileTimer?.Dispose(); } catch { }
                _reconcileTimer = null;
                drop = _sinks.ToList();
                _sinks.Clear();
            }
            foreach (var s in drop) TeardownSink(s);
        }
    }
}
