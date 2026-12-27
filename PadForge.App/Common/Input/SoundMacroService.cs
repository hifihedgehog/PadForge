using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Sound playback for macro actions (issue #83). Decodes .wav / .mp3 /
    /// .m4a / .aac / .wma / .flac via Media Foundation, caches the PCM, and
    /// plays each sound into the pad's audio targets.
    ///
    /// <para><b>Routing is per assigned device, by convention.</b> When the
    /// slot has speaker-capable Sony pads (DualSense / Edge / DS4), the
    /// sound is placed into every such pad's controller sink owned by
    /// <see cref="AudioPassthroughService"/> — USB Audio Class endpoint or
    /// the Bluetooth HID audio stream, both per the DualSenseY-v2 reference.
    /// When the slot has no speaker-capable pad, the sound falls back to the
    /// system default output. There is no output picker.</para>
    ///
    /// <para><b>Threading.</b> <see cref="Play"/> is called from the polling
    /// thread inside macro execution and must not block: uncached files
    /// decode on the thread pool, cached files start within mixer latency.</para>
    ///
    /// <para><b>Loop lifecycle.</b> A looping sound stops on (a) a SoundStop
    /// action, (b) the owning While-Held / Until-Release macro's trigger
    /// release, (c) Stop All in the Audio group, (d) another profile's macros,
    /// (e) the end of the last output it plays on, (f) engine stop. One-shots
    /// play out and self-remove from their mixers.</para>
    /// </summary>
    public static class SoundMacroService
    {
        private const int MaxPads = 16;
        internal const int MixSampleRate = 48000; // matches the controller sinks
        private const int MixChannels = 2;
        private const long CacheByteCap = 128L * 1024 * 1024;

        private static readonly object _lock = new();

        // ── Decoded-file cache ──
        private sealed class CachedSound
        {
            public float[] Samples;        // 48k stereo interleaved
            public long LastUsedTicks;
            public long Bytes => (long)Samples.Length * sizeof(float);
        }
        private static readonly Dictionary<string, CachedSound> _cache =
            new(StringComparer.OrdinalIgnoreCase);

        // ── System-default fallback output, per slot ──
        private sealed class SlotOutput
        {
            public OutputPlayer Player;
            public MixingSampleProvider Mixer;
        }

        /// <summary>Test seam: what plays in place of the PC's default output.
        /// Null opens that.</summary>
        internal static Func<IWavePlayer> PlayerForTest;

        private static readonly SlotOutput[] _outputs = new SlotOutput[MaxPads];
        private static readonly bool[] _controllerRouted = new bool[MaxPads];
        private static readonly int[] _masterVolume = CreateFilled(100);

        private static int[] CreateFilled(int v)
        {
            var a = new int[MaxPads];
            for (int i = 0; i < a.Length; i++) a[i] = v;
            return a;
        }

        // ── Active sounds: one logical sound = placements in 1..N mixers ──
        private sealed class ActiveSound
        {
            public List<(MixingSampleProvider Mixer, VolumeSampleProvider Volume, ISampleProvider Input, bool OwnsMaster)> Placements = new();
            public float ActionVolume;           // 0..1, from the action
            public bool Loop;
            public object MacroKey;
            public string FilePath;              // loop idempotence key
        }
        private static readonly List<ActiveSound>[] _active = CreateLists();

        private static List<ActiveSound>[] CreateLists()
        {
            var a = new List<ActiveSound>[MaxPads];
            for (int i = 0; i < a.Length; i++) a[i] = new List<ActiveSound>();
            return a;
        }

        // ─────────────────────────────────────────────
        //  Per-slot configuration
        // ─────────────────────────────────────────────

        /// <summary>Per-slot master volume (0-100). A sink that owns its
        /// loudness applies it there: a DualSense's firmware speaker volume
        /// byte (the DS5 dispatcher reads <see cref="GetSlotVolume"/> per
        /// output report) and a haptic-tone pad's sink. Every other placement
        /// scales its samples (<see cref="PlacementVolume"/>), so live sounds
        /// retune immediately on every path.</summary>
        public static void SetSlotVolume(int slot, int volumePct)
        {
            if ((uint)slot >= MaxPads) return;
            int v = Math.Clamp(volumePct, 0, 100);
            lock (_lock)
            {
                _masterVolume[slot] = v;
                foreach (var a in _active[slot])
                    foreach (var p in a.Placements)
                        p.Volume.Volume = PlacementVolume(a.ActionVolume, p.OwnsMaster, v);
            }
        }

        /// <summary>A placement's sample gain: the action's volume, times the
        /// slot's master volume unless the sink owns its loudness. The PC
        /// fallback, a DualShock 4 on either link and a Wii Remote drive their
        /// speakers at one level, so their samples carry the master
        /// volume.</summary>
        internal static float PlacementVolume(float actionVolume, bool sinkOwnsMaster, int masterPct)
            => actionVolume * (sinkOwnsMaster ? 1f : Math.Clamp(masterPct, 0, 100) / 100f);

        /// <summary>Current per-slot master volume (0-100).</summary>
        public static int GetSlotVolume(int slot)
            => (uint)slot < MaxPads ? _masterVolume[slot] : 100;

        /// <summary>Set by <see cref="AudioPassthroughService"/>: when a slot
        /// has at least one live controller sink, the system-default fallback
        /// output is torn down (sounds go to the controller instead).</summary>
        internal static void SetSlotControllerRouted(int slot, bool routed, Func<bool> current = null)
        {
            if ((uint)slot >= MaxPads) return;
            lock (_lock)
            {
                if (current != null && !current()) return;
                if (_controllerRouted[slot] == routed) return;
                _controllerRouted[slot] = routed;
                if (routed) TeardownSlotOutput_NoLock(slot);
            }
        }

        // ─────────────────────────────────────────────
        //  Playback
        // ─────────────────────────────────────────────

        /// <summary>Plays a sound file on the slot's targets (controller
        /// sinks, or the system default when the slot has none). Non-blocking.
        /// <paramref name="macroKey"/> identifies the starting macro so
        /// trigger-release / SoundStop can stop what it started.</summary>
        public static void Play(int slot, object macroKey, string filePath, int volumePct, bool loop)
        {
            if ((uint)slot >= MaxPads || string.IsNullOrWhiteSpace(filePath)) return;

            CachedSound snd;
            lock (_lock)
            {
                DropEndedOutput_NoLock(slot);
                // Loop idempotence: an Until-Release macro restarts its action
                // list every cycle while held. Re-firing a loop this macro
                // already has running for this file, or still reads the file
                // of, must not stack a second instance.
                if (loop && macroKey != null)
                {
                    if (_pending.Count > 0 && _pending.Exists(p => p.IsLoopOf(slot, macroKey, filePath))) return;
                    foreach (var a in _active[slot])
                    {
                        if (a.Loop && ReferenceEquals(a.MacroKey, macroKey)
                            && string.Equals(a.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                            return;
                    }
                }
                _cache.TryGetValue(filePath, out snd);
            }
            if (snd != null)
            {
                snd.LastUsedTicks = Environment.TickCount64;
                StartSound(slot, macroKey, snd, filePath, volumePct, loop);
                return;
            }

            // Uncached: the decode runs async, so a trigger release that calls
            // StopLoopsForMacro DURING the decode window finds nothing to stop (the
            // loop isn't registered yet) and the loop would then start after the stop
            // and play forever. Register the request as pending so StopLoopsForMacro
            // can cancel it, and only start if it's still pending when decode finishes.
            var pending = new PendingSound { Slot = slot, MacroKey = macroKey, FilePath = filePath, Loop = loop };
            lock (_lock) _pending.Add(pending);

            Task.Run(() =>
            {
                var decoded = DecodeAndCache(filePath);
                lock (_lock)
                    if (!_pending.Remove(pending)) return;   // a stop canceled it mid-decode
                if (decoded != null)
                    StartSound(pending.Slot, pending.MacroKey, decoded, filePath, volumePct, loop);
            });
        }

        /// <summary>A sound whose file is still being read. It starts at the
        /// number and for the macro that stand here once it is read, and not at
        /// all once a stop took it off the list. Guarded by _lock.</summary>
        private sealed class PendingSound
        {
            public int Slot;
            public object MacroKey;
            public string FilePath;
            public bool Loop;

            public bool IsLoopOf(int slot, object macroKey, string filePath)
                => Loop && Slot == slot && ReferenceEquals(MacroKey, macroKey)
                    && (filePath == null || string.Equals(FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        }
        private static readonly List<PendingSound> _pending = new();

        /// <summary>Short generated beep (880 Hz, 200 ms) for the Audio group's
        /// Test button. Plays a short beep through ONLY the assigned device
        /// picked among the header's device pills (the Audio group follows that
        /// pick), or nowhere when that device has no live speaker
        /// sink. It never fans out to the slot's other pads.</summary>
        public static void PlayTestBeep(int slot, Guid deviceGuid)
        {
            if ((uint)slot >= MaxPads) return;
            StartPlacements(slot, macroKey: null, filePath: null, actionVolume: 1f, loop: false,
                makeInput: () =>
                {
                    var gen = new SignalGenerator(MixSampleRate, MixChannels)
                    {
                        Type = SignalGeneratorType.Sin,
                        Frequency = 880,
                        Gain = 1.0, // full scale so the Test button demos max loudness
                    };
                    return new OffsetSampleProvider(gen) { Take = TimeSpan.FromMilliseconds(200) };
                },
                deviceFilter: deviceGuid);
        }

        /// <summary>The Touch Controller's Press Sound (#599): a short click
        /// on the slot's targets, the speakers of its pads or the PC's
        /// default output, as a sound macro plays, at the slot's volume.
        /// Non-blocking.</summary>
        public static void PlayPressClick(int slot)
        {
            if ((uint)slot >= MaxPads) return;
            StartPlacements(slot, macroKey: null, filePath: null, actionVolume: 1f, loop: false,
                makeInput: () => new CachedSoundProvider(s_pressClick, false));
        }

        /// <summary>The click: 20 ms of a 2.4 kHz tone that dies away from
        /// half scale, both channels, at the mix's rate.</summary>
        private static readonly float[] s_pressClick = MakePressClick();

        private static float[] MakePressClick()
        {
            int frames = MixSampleRate / 50;
            var samples = new float[frames * MixChannels];
            for (int i = 0; i < frames; i++)
            {
                double t = (double)i / MixSampleRate;
                float v = (float)(0.5 * Math.Exp(-t / 0.004) * Math.Sin(2 * Math.PI * 2400 * t));
                for (int c = 0; c < MixChannels; c++) samples[i * MixChannels + c] = v;
            }
            return samples;
        }

        /// <summary>Stops every loop the given macro started on the slot, or
        /// its loop of one file. One-shots play out, so a release never clips
        /// an explosion.</summary>
        public static void StopLoopsForMacro(int slot, object macroKey, string filePath = null)
        {
            if ((uint)slot >= MaxPads || macroKey == null) return;
            lock (_lock)
            {
                // Cancel any in-flight uncached decode for this macro's loops, so a
                // decode that finishes after this release can't start an orphan loop.
                _pending.RemoveAll(p => p.IsLoopOf(slot, macroKey, filePath));

                var list = _active[slot];
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i].Loop && ReferenceEquals(list[i].MacroKey, macroKey)
                        && (filePath == null || string.Equals(list[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                    {
                        RemovePlacements_NoLock(list[i]);
                        list.RemoveAt(i);
                    }
                }
            }
        }

        /// <summary>Stops every sound on the slot (SoundStop action / Stop All).</summary>
        public static void StopSlot(int slot)
        {
            if ((uint)slot >= MaxPads) return;
            lock (_lock)
            {
                _pending.RemoveAll(p => p.Slot == slot);   // cancel in-flight decodes too
                foreach (var a in _active[slot])
                    RemovePlacements_NoLock(a);
                _active[slot].Clear();
            }
        }

        /// <summary>Ends every sound of a controller that is gone, and closes
        /// the output they had on this PC.</summary>
        internal static void EndSlot(int slot)
        {
            StopSlot(slot);
            lock (_lock) TeardownSlotOutput_NoLock(slot);
        }

        /// <summary>Takes a controller's sounds along to its new number, with
        /// the output they have on this PC. What the number had goes to the one
        /// the controller leaves. The volume comes from the page
        /// (<see cref="SetSlotVolume"/>).</summary>
        internal static void MoveSlot(int was, int now)
        {
            lock (_lock)
            {
                (_active[was], _active[now]) = (_active[now], _active[was]);
                (_outputs[was], _outputs[now]) = (_outputs[now], _outputs[was]);
                (_controllerRouted[was], _controllerRouted[now]) = (_controllerRouted[now], _controllerRouted[was]);
                foreach (var sound in _pending)
                    if (sound.Slot == was) sound.Slot = now;
            }
        }

        /// <summary>Gives the sounds of a macro to the one made anew from it,
        /// which stops them from now on.</summary>
        internal static void HandOver(object was, object now)
        {
            lock (_lock)
            {
                foreach (var sound in _active.SelectMany(sounds => sounds))
                    if (ReferenceEquals(sound.MacroKey, was)) sound.MacroKey = now;
                foreach (var sound in _pending)
                    if (ReferenceEquals(sound.MacroKey, was)) sound.MacroKey = now;
            }
        }

        /// <summary>Takes the speaker of a controller away from the sounds that
        /// play on it, once the speaker is gone. A sound that played nowhere
        /// else has ended, so a loop starts again when its macro plays it
        /// again.</summary>
        internal static void DropMixer(MixingSampleProvider mixer)
        {
            lock (_lock)
                foreach (var sounds in _active)
                {
                    foreach (var sound in sounds) sound.Placements.RemoveAll(p => p.Mixer == mixer);
                    sounds.RemoveAll(sound => sound.Placements.Count == 0);
                }
        }

        /// <summary>Stops all macro sounds and releases their audio clients.</summary>
        public static void StopAll()
        {
            lock (_lock)
            {
                _pending.Clear();   // cancel every in-flight decode
                for (int s = 0; s < MaxPads; s++)
                {
                    foreach (var a in _active[s]) RemovePlacements_NoLock(a);
                    _active[s].Clear();
                    TeardownSlotOutput_NoLock(s);
                }
            }
            // System audio belongs to the engine. LoadMacros reaches this
            // method on profile switches, including switches to controllers
            // with no composite audio persona to restart the mirror.
            // WiiSpeakerService and HapticToneService deliberately do NOT
            // ride this method, the same carve-out RumbleAudioService got
            // below and for the same reason. Both latch _suppressed in
            // Shutdown and clear it ONLY in EnsureStarted, which has one
            // call site: engine start (InputService). LoadMacros calls
            // StopAll on EVERY profile apply, so shutting them down here
            // killed the Wii speaker and the Switch/Steam haptic-tone
            // stream (and, since 2026-07-24, the NFC vibration re-arm that
            // rides HapticToneService's tag subscription) until the next
            // engine restart. Their external Reconcile callers cannot
            // revive them: Reconcile early-returns on _suppressed. Their
            // lifecycle is the ENGINE's, so InputManager.Stop tears them
            // down (audit 2026-07-24, lens 1m/1q).
            // #236 audit: RumbleAudioService.StopAll deliberately does NOT
            // ride this method. SettingsService.LoadMacros calls StopAll on
            // EVERY profile apply (macro sounds are profile-scoped), and
            // killing the shaker renderer there silenced it on every
            // profile switch until the next edit or engine restart. The
            // renderer's lifecycle is the ENGINE's: InputManager.Stop owns
            // its StopAll, and the poll lane plus the silence edges keep
            // it correct across profile transitions.
        }

        /// <summary>True when a macro snapshot contains any PlaySound
        /// action. This is THE demand signal for controller-routed macro
        /// audio: AudioPassthroughService derives sink demand from it on
        /// every reconcile pass (desired state, computed from current
        /// config), replacing a play-time latch that could only ever
        /// grow. Deleting the macro or switching profiles now tears the
        /// transport down on the next pass, and a configured sound
        /// macro pre-builds it before the first trigger. Pure and
        /// allocation-free; callers pass the engine's atomically-swapped
        /// MacroSnapshots entry. Element reads follow the engine's own
        /// contract for these snapshots (simple fields, no locking).</summary>
        internal static bool SnapshotWantsControllerAudio(PadForge.ViewModels.MacroItem[] macros)
        {
            if (macros == null) return false;
            for (int i = 0; i < macros.Length; i++)
            {
                var acts = macros[i]?.Actions;
                if (acts == null) continue;
                for (int j = 0; j < acts.Count; j++)
                {
                    var a = acts[j];
                    if (a != null && a.Type == PadForge.ViewModels.MacroActionType.PlaySound)
                        return true;
                }
            }
            return false;
        }

        // ─────────────────────────────────────────────
        //  Internals
        // ─────────────────────────────────────────────

        private static void StartSound(int slot, object macroKey, CachedSound snd, string filePath, int volumePct, bool loop)
        {
            StartPlacements(slot, macroKey, filePath, Math.Clamp(volumePct, 0, 100) / 100f, loop,
                makeInput: () => new CachedSoundProvider(snd.Samples, loop));
        }

        private static void StartPlacements(int slot, object macroKey, string filePath,
            float actionVolume, bool loop, Func<ISampleProvider> makeInput, Guid? deviceFilter = null)
        {
            try
            {
                // Controller sinks first (per assigned device, by convention);
                // fall back to the system default output only when the slot
                // has no speaker-capable pad at all. pendingActivation means
                // the worker is still opening the pad's transport — drop the
                // sound rather than leak it to the PC speakers; the next
                // trigger lands on the pad.
                var targets = AudioPassthroughService.GetSlotSinkMixers(slot, out bool pendingActivation, deviceFilter);
                // Wii Remote speakers are a parallel sink family (#146); fan the
                // same macro sound into them too. They play at full hardware
                // volume, so the samples carry the master volume.
                foreach (var m in WiiSpeakerService.GetSlotSinkMixers(slot, deviceFilter))
                    targets.Add((m, false));
                // Switch HD Rumble + Steam Controller haptics are a parallel
                // tone-sink family (#147); fan the same macro sound to them.
                // Their sink applies the master volume itself.
                foreach (var m in HapticToneService.GetSlotSinkMixers(slot, deviceFilter))
                    targets.Add((m, true));

                lock (_lock)
                {
                    bool onController = targets.Count > 0;
                    if (!onController)
                    {
                        // Device-scoped play (the Audio group test signal targets only the
                        // selected device): play on that device or nowhere, never on the
                        // PC speakers.
                        if (deviceFilter != null) return;
                        if (pendingActivation || _controllerRouted[slot]) return;
                        var o = EnsureDefaultOutput_NoLock(slot);
                        if (o?.Mixer == null) return;
                        targets = new List<(MixingSampleProvider Mixer, bool OwnsMaster)> { (o.Mixer, false) };
                    }

                    var entry = new ActiveSound
                    {
                        ActionVolume = actionVolume,
                        Loop = loop,
                        MacroKey = macroKey,
                        FilePath = filePath,
                    };
                    foreach (var (mixer, ownsMaster) in targets)
                    {
                        var input = makeInput();
                        var vol = new VolumeSampleProvider(input)
                        {
                            Volume = PlacementVolume(actionVolume, ownsMaster, _masterVolume[slot]),
                        };
                        entry.Placements.Add((mixer, vol, vol, ownsMaster));
                        mixer.AddMixerInput((ISampleProvider)vol);
                    }

                    // Reap finished one-shots (their mixers already dropped them).
                    _active[slot].RemoveAll(a =>
                        a.Placements.Count == 0
                        || a.Placements.All(p => !p.Mixer.MixerInputs.Contains(p.Input)));
                    _active[slot].Add(entry);
                }
            }
            catch
            {
                lock (_lock) TeardownSlotOutput_NoLock(slot);
            }
        }

        private static void RemovePlacements_NoLock(ActiveSound a)
        {
            foreach (var p in a.Placements)
            {
                try { p.Mixer.RemoveMixerInput(p.Input); } catch { }
            }
            a.Placements.Clear();
        }

        private static SlotOutput EnsureDefaultOutput_NoLock(int slot)
        {
            DropEndedOutput_NoLock(slot);
            var o = _outputs[slot] ??= new SlotOutput();
            if (o.Player != null) return o;
            if (PlayerForTest != null) return Open(o, PlayerForTest);
            // The test host plays nothing through the PC's speakers.
            if (AudioEndpointAccess.Refuses) return o;
            return Open(o, () => new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 60));
        }

        private static SlotOutput Open(SlotOutput o, Func<IWavePlayer> makePlayer)
        {
            try
            {
                var mixer = new MixingSampleProvider(
                    WaveFormat.CreateIeeeFloatWaveFormat(MixSampleRate, MixChannels))
                {
                    ReadFully = true, // keep the stream open; ended inputs auto-remove
                };
                var player = new OutputPlayer(makePlayer());
                player.Play(new SampleToWaveProvider(mixer));
                o.Mixer = mixer;
                o.Player = player;
            }
            catch
            {
                o.Player = null;
                o.Mixer = null;
            }
            return o;
        }

        /// <summary>Lets go of an output whose stream has ended by itself, as it
        /// does when a headset is pulled out. The next sound opens the output
        /// that is the default by then.</summary>
        private static void DropEndedOutput_NoLock(int slot)
        {
            if (_outputs[slot]?.Player is { IsPlaying: false }) TeardownSlotOutput_NoLock(slot);
        }

        private static void TeardownSlotOutput_NoLock(int slot)
        {
            var o = _outputs[slot];
            if (o == null) return;
            // Its sounds end with it. A loop that a held trigger starts again and
            // again counts as running for as long as it is on this list.
            _active[slot].RemoveAll(a => a.Placements.Exists(p => p.Mixer == o.Mixer));
            o.Player?.Dispose();
            o.Player = null;
            o.Mixer = null;
        }

        private static CachedSound DecodeAndCache(string filePath)
        {
            try
            {
                // Sound-package reference (pfsound://Package/entry): bytes
                // come straight out of the registered package zip — no
                // extraction, no temp files. Plain paths use the file
                // route unchanged. The cache key is the reference string
                // either way.
                MemoryStream packageStream = null;
                if (SoundPackageManager.IsPackageRef(filePath))
                {
                    byte[] bytes = SoundPackageManager.TryReadSound(filePath);
                    if (bytes == null) return null;
                    packageStream = new MemoryStream(bytes, writable: false);
                }
                else if (!File.Exists(filePath)) return null;

                // Media Foundation decodes wav/mp3/m4a/aac/wma/flac on Win10+.
                using var reader = packageStream != null
                    ? (WaveStream)new StreamMediaFoundationReader(packageStream)
                    : new MediaFoundationReader(filePath);
                ISampleProvider sp = reader.ToSampleProvider();
                if (sp.WaveFormat.Channels == 1)
                    sp = new MonoToStereoSampleProvider(sp);
                else if (sp.WaveFormat.Channels != MixChannels)
                    return null; // >2ch sources are out of scope
                if (sp.WaveFormat.SampleRate != MixSampleRate)
                    sp = new WdlResamplingSampleProvider(sp, MixSampleRate);

                var all = new List<float>(1 << 18);
                var buf = new float[MixSampleRate]; // ~0.5s stereo per read
                int read;
                while ((read = sp.Read(buf, 0, buf.Length)) > 0)
                {
                    for (int i = 0; i < read; i++) all.Add(buf[i]);
                    if ((long)all.Count * sizeof(float) > CacheByteCap) break;
                }
                if (all.Count == 0) return null;

                var snd = new CachedSound
                {
                    Samples = all.ToArray(),
                    LastUsedTicks = Environment.TickCount64,
                };

                lock (_lock)
                {
                    long total = _cache.Values.Sum(c => c.Bytes) + snd.Bytes;
                    while (total > CacheByteCap && _cache.Count > 0)
                    {
                        var oldest = _cache.OrderBy(kv => kv.Value.LastUsedTicks).First();
                        total -= oldest.Value.Bytes;
                        _cache.Remove(oldest.Key);
                    }
                    _cache[filePath] = snd;
                }
                return snd;
            }
            catch
            {
                return null; // unreadable/unsupported file — the action is a no-op
            }
        }

        /// <summary>Reads cached PCM, optionally looping forever. Returning 0
        /// at the end makes the mixer drop the input (one-shot cleanup).</summary>
        private sealed class CachedSoundProvider : ISampleProvider
        {
            private readonly float[] _samples;
            private readonly bool _loop;
            private long _pos;

            public CachedSoundProvider(float[] samples, bool loop)
            {
                _samples = samples;
                _loop = loop;
            }

            public WaveFormat WaveFormat { get; } =
                WaveFormat.CreateIeeeFloatWaveFormat(MixSampleRate, MixChannels);

            public int Read(float[] buffer, int offset, int count)
            {
                int written = 0;
                while (written < count)
                {
                    long remain = _samples.Length - _pos;
                    if (remain <= 0)
                    {
                        if (!_loop) break;
                        _pos = 0;
                        remain = _samples.Length;
                    }
                    int n = (int)Math.Min(remain, count - written);
                    Array.Copy(_samples, _pos, buffer, offset + written, n);
                    _pos += n;
                    written += n;
                }
                return written;
            }
        }
    }
}
