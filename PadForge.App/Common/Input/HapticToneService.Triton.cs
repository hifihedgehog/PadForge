using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PadForge.Engine;
using PadForge.Engine.Haptics;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Common.Input
{
    /// <summary>What the user set for the grips of one 2026 Steam Controller
    /// on one slot.</summary>
    /// <param name="HapticsTopHz">The upper end of a game's own haptics. From
    /// <see cref="WholeHz"/> on they play whole.</param>
    /// <param name="SteadyRumble">The grips play a game's rumble as steady
    /// tones, in place of the pad's own rumble.</param>
    /// <param name="TriggerPercent">The strength of trigger effects, 0 for
    /// none.</param>
    internal readonly record struct TritonGripSettings(int HapticsTopHz, bool SteadyRumble, int TriggerPercent)
    {
        public const int WholeHz = 3600;

        public static readonly TritonGripSettings Default = new(WholeHz, SteadyRumble: true, TriggerPercent: 50);
    }

    // The 2026 Steam Controller's half of the service. Its grips play
    // samples, so a sink of that family has a TritonGrips, and the tone loop
    // of the other families takes over only when the pad does not play them.
    internal static partial class HapticToneService
    {
        /// <summary>The settings of one (slot, device), read four times a
        /// second on the sink's own thread.</summary>
        public static Func<int, Guid, TritonGripSettings> TritonGripSettingsProvider { get; set; }

        /// <summary>Test seam: the pad's next input report, its ID first, or
        /// null when none came within that many milliseconds.</summary>
        internal static Func<IntPtr, int, byte[]> PadReportReader;

        /// <summary>The grips of every such pad, for the threads that must
        /// not wait for <see cref="_lock"/>.</summary>
        private static TritonGrips[] _grips = [];

        /// <summary>Under <see cref="_lock"/>, whenever a sink got its grips
        /// or lost them.</summary>
        private static void ListGrips()
            => Volatile.Write(ref _grips, _sinks.Where(s => s.Grips != null).Select(s => s.Grips).ToArray());

        /// <summary>A pad was polled. Trigger effects follow its triggers.
        /// Engine thread, for every device.</summary>
        internal static void OnPolled(Engine.Data.UserDevice ud, CustomInputState state)
        {
            foreach (var grips in Volatile.Read(ref _grips))
                if (grips.Device == ud.InstanceGuid) grips.Pull(ud, state);
        }

        /// <summary>One window of a game's haptics for the grips on its slot.
        /// It copies, wakes the stream and waits for no lock.</summary>
        internal static void SubmitGripHaptics(int slot, ReadOnlySpan<byte> pcm, int stride, int lOff, int rOff)
        {
            foreach (var grips in Volatile.Read(ref _grips))
            {
                if (!grips.Plays(slot)) continue;
                int pairs = ExtractStereoPairs(pcm, stride, lOff, rOff, ref _personaScratch);
                if (pairs > 0) grips.Feel(MemoryMarshal.Cast<byte, short>(_personaScratch.AsSpan(0, pairs * 4)));
            }
        }

        /// <summary>The device's grips while they play trigger effects, or
        /// null.</summary>
        internal static ITriggerEffectPad TriggerPadOf(Guid device)
        {
            foreach (var grips in Volatile.Read(ref _grips))
                if (grips.Device == device && grips.TakesEffects) return grips;
            return null;
        }

        /// <summary>
        /// The grips of one 2026 Steam Controller on this PC. One stream of
        /// samples carries all there is to feel: the game's own haptics, its
        /// rumble, its trigger effects, and the sounds and tones PadForge
        /// plays on a pad.
        ///
        /// <para>The pad answers a stream order (input report 0x44), and only
        /// a pad that said yes gets its rumble from here. One that says
        /// nothing gets the stream beside its own rumble. One that says no
        /// keeps the tones, and so does a Bluetooth pad that has no such
        /// report to write to.</para>
        ///
        /// <para>The sink's thread runs <see cref="Play"/>. What other threads
        /// hand over is taken note of and wakes it.</para>
        /// </summary>
        private sealed class TritonGrips : ITritonStreamPort, ITriggerEffectPad
        {
            private enum Answer : byte { Unsent, None, Yes, No }

            // The pad's answer: a grip in the second byte, 0 left and 1
            // right, and these bits in the third (steam-controller-stuff
            // dissector.lua, readme.md).
            private const byte StreamStatusReport = 0x44, FormatRefused = 0x10, FormatTaken = 0x20, StillRunning = 0x40;

            private const long AnswerTime = 250 * MediaClock.Millisecond;
            /// <summary>Questions without an answer before the lane settles
            /// for what it has. A pad that connected a moment ago may be too
            /// busy for the first.</summary>
            private const int MostQuestions = 3;
            private const long QuestionsApart = 1500 * MediaClock.Millisecond;

            private const int SettingsMs = 250;
            /// <summary>The longest rest while a sound may begin.</summary>
            private const int SoundMs = 15;
            private const long ReportTime = 5 * MediaClock.Second;

            /// <summary>How long the stream stays on after the last thing to
            /// feel. A start costs 10 ms by cable and up to 45 over
            /// Bluetooth, and within a game the next thing comes soon.</summary>
            private const long Linger = 10 * MediaClock.Second;

            private readonly Sink _sink;
            private readonly TritonPcmFormat[] _formats;
            private readonly int _inputLength;
            private readonly bool _bluetooth;
            private readonly HapticPlayoutRing _ring = new();
            private readonly TritonGripRumble _rumble = new();
            private readonly TritonTriggerHaptics _triggers = new();
            private readonly MediaWait _wait = new();
            private readonly Action<ushort, ushort> _rumbleWriter;

            private TritonPcmWriteRing _writes;
            private TritonHapticStream _stream;
            private GripSounds _sounds;
            private volatile bool _on;
            private volatile int _strength;
            private long _soundDue;
            private long _keep;
            private volatile bool _haptics;
            private bool _holdsRumble, _hurried;
            private int _zeroSideRumbles;
            private float _volume = 1f, _toneHz, _toneLevel, _toneNow;
            private double _tonePhase;
            private IntPtr _task;

            /// <param name="formats">The ways this connection carries samples,
            /// best first.</param>
            /// <param name="inputLength">The length of an input report.</param>
            public TritonGrips(Sink sink, TritonPcmFormat[] formats, int inputLength)
            {
                _sink = sink;
                _formats = formats;
                _inputLength = inputLength;
                _bluetooth = formats[0] == TritonPcmFormat.Bluetooth;
                Device = sink.DeviceGuid;
                _rumbleWriter = (low, high) =>
                {
                    _rumble.Set(low, high);
                    if (!_on) _wait.Wake();
                };
            }

            public Guid Device { get; }

            /// <summary>The grips play trigger effects now.</summary>
            public bool TakesEffects => _strength > 0;

            public bool MovesTriggers => false;

            // ── What other threads hand over ──

            /// <summary>There is something new to look at.</summary>
            public void Wake() => _wait.Wake();

            /// <summary>A sound is about to go into the sink's mixer.</summary>
            public void ExpectSound()
            {
                Volatile.Write(ref _soundDue, Environment.TickCount64 + 1000);
                _wait.Wake();
            }

            /// <summary>The user wants a game's haptics from that slot
            /// here.</summary>
            public bool Plays(int slot) => _haptics && _sink.Slot == slot;

            /// <summary>The game's haptics: interleaved stereo at 48 kHz.</summary>
            public void Feel(ReadOnlySpan<short> stereo)
            {
                if (_ring.Write(stereo, MediaClock.Now) && !_on) _wait.Wake();
            }

            /// <summary>Where the triggers are now.</summary>
            public void Pull(Engine.Data.UserDevice ud, CustomInputState state)
            {
                if (_strength == 0 || state?.Axis is not { Length: > 5 } axis) return;
                var (left, right) = InputManager.TriggerAxes(ud);
                bool stirred = _triggers.Move(right: false, axis[left] / 65535f)
                    | _triggers.Move(right: true, axis[right] / 65535f);
                if (stirred && !_on) _wait.Wake();
            }

            public void SetTriggerBlock(bool right, ReadOnlySpan<byte> block, bool ours)
            {
                if (_triggers.Set(right, block) && !_on) _wait.Wake();
            }

            // ── The sink's thread ──

            /// <summary>Plays until the sink ends. False when this pad does
            /// not play samples, and the sink goes on with tones.</summary>
            public bool Play()
            {
                try
                {
                    _writes = new TritonPcmWriteRing(_sink.OutLen);
                    int at = 0, unheard = 0;
                    while (_sink.Running)
                    {
                        if (!Here())
                        {
                            _wait.Rest(SettingsMs);
                            continue;
                        }
                        var format = _formats[at];
                        var answer = Ask(format);
                        if (!_sink.Running) break;
                        Note($"{format} answer={answer}");
                        bool last = answer is Answer.Yes or Answer.No || ++unheard >= MostQuestions;
                        long again = last ? long.MaxValue : MediaClock.Now + unheard * QuestionsApart;
                        if (answer == Answer.Unsent && _bluetooth)
                        {
                            if (last) return false;
                            Pause(again);
                            continue;
                        }
                        if (answer != Answer.No && Stream(format, rumble: answer == Answer.Yes, again)) continue;

                        // The connection does not carry this format.
                        if (at + 1 < _formats.Length) at++;
                        else if (answer == Answer.No || format != TritonPcmFormat.Cable) return false;
                    }
                    return true;
                }
                catch (InvalidOperationException ex)
                {
                    Note("no events for its writes: " + ex.Message);
                    return false;
                }
                finally
                {
                    _writes?.Dispose();
                    _wait.Dispose();
                }
            }

            /// <summary>The sink's thread did not end in time. The pad's
            /// stream ends here.</summary>
            public void Close()
            {
                if (_stream is { On: true }) Configure(false, 0);
            }

            /// <summary>One of the pad's own effects while the stream may
            /// run: among its packets, so no packet waits for it.</summary>
            public bool SendBeside(byte[] report)
                => _on && PcmPacketWriter == null && OutputReportWriter == null
                    ? _writes.TrySubmit(_sink.Handle, report)
                    : TritonSendCore(_sink, report);

            private void Note(string what)
                => SdlDiagLog.WriteLine($"TRITONPCM slot={_sink.Slot} {what}");

            private bool Here() => !_suppressed && !_sink.TornDown && SinkConnectionIsCurrent(_sink);

            /// <summary>Asks the pad whether it takes a format: starts the
            /// stream, hears the answer, and ends it before there is anything
            /// to play.</summary>
            private Answer Ask(TritonPcmFormat format)
            {
                using var reader = PadReportReader == null ? new TritonReportReader(_sink.Handle, _inputLength) : null;
                byte said = 0;
                for (int i = 0; i < 3 && _sink.Running; i++)
                {
                    if (!Configure(false, 0)) return Answer.Unsent;
                    Thread.Sleep(10);
                    // What the pad said before the order is no answer to it.
                    for (int old = 0; old < 64 && Next(reader, 0).Length > 0; old++) { }
                    if (!Configure(true, format.Mode)) return Answer.Unsent;
                    said = Hear(reader);
                    if ((said & StillRunning) == 0) break;
                }
                Configure(false, 0);
                return (said & FormatRefused) != 0 ? Answer.No
                    : (said & (FormatTaken | StillRunning)) == FormatTaken ? Answer.Yes : Answer.None;
            }

            /// <summary>What both grips say of the order that just left, or
            /// the one that spoke in time.</summary>
            private byte Hear(TritonReportReader reader)
            {
                byte said = 0;
                int grips = 0;
                for (long end = MediaClock.Now + AnswerTime; grips != 3 && _sink.Running && reader is not { Failed: true };)
                {
                    long left = end - MediaClock.Now;
                    if (left <= 0) break;
                    var report = Next(reader, (int)(left / MediaClock.Millisecond) + 1);
                    if (report.Length < 3 || report[0] != StreamStatusReport || report[1] > 1) continue;
                    byte status = (byte)(report[2] & (FormatRefused | FormatTaken | StillRunning));
                    if (status == 0) continue;
                    said |= status;
                    grips |= 1 << report[1];
                }
                return said;
            }

            private ReadOnlySpan<byte> Next(TritonReportReader reader, int milliseconds)
                => reader != null ? reader.Next(milliseconds) : PadReportReader(_sink.Handle, milliseconds);

            /// <summary>Until the next question. The pad's own clicks go on.</summary>
            private void Pause(long until)
            {
                while (_sink.Running && MediaClock.Now < until)
                {
                    if (Here()) Pulse();
                    _wait.Rest(100);
                }
            }

            /// <summary>Plays in one format until the sink ends, or until
            /// the first rest after <paramref name="until"/>. False when the
            /// connection does not carry it.</summary>
            private bool Stream(TritonPcmFormat format, bool rumble, long until)
            {
                var stream = _stream = new TritonHapticStream(format, this, _ring) { Add = Mix };
                _sounds = new GripSounds(_sink.MacroMixer, format.SampleRate);
                _keep = long.MinValue;
                long settingsAt = long.MinValue, reportAt = long.MinValue;
                try
                {
                    while (_sink.Running)
                    {
                        long now = MediaClock.Now;
                        if (now >= settingsAt)
                        {
                            settingsAt = now + SettingsMs * MediaClock.Millisecond;
                            ReadSettings(rumble);
                        }
                        bool here = Here();
                        if (here) Pulse();
                        // SDL's own rumble report empties a grip whose side
                        // is at zero. So does the stop SDL sends when this
                        // stream takes the rumble over.
                        int emptied = (_sink.Connection as SdlDeviceWrapper)?.ZeroSideRumbles ?? 0;
                        if (emptied != _zeroSideRumbles)
                        {
                            _zeroSideRumbles = emptied;
                            stream.Disturb();
                        }
                        now = MediaClock.Now;
                        long back = stream.Step(now, here && Wanted(now));
                        if (stream.Unfit) return false;
                        if (stream.On != _on)
                        {
                            _on = stream.On;
                            Hurry(_on);
                            // What came in while it ended woke nobody.
                            if (!_on) continue;
                        }
                        if (!_on && now >= until) return true;
                        if (_on && now >= reportAt)
                        {
                            reportAt = now + ReportTime;
                            Note($"{format} level={_ring.Level} cushion={_ring.CushionFrames} gaps={_ring.Gaps}"
                                + $" restarts={stream.Restarts} failed={_writes.HardFailures} rumble={(_holdsRumble ? 1 : 0)}");
                        }
                        if (back != long.MaxValue) _wait.Until(Math.Min(back, settingsAt));
                        else _wait.Rest(MayStartSoon(now) ? SoundMs : SettingsMs);
                    }
                    return true;
                }
                finally
                {
                    if (stream.Unfit) Note($"{format} does not get through, restarts={stream.Restarts} failed={_writes.HardFailures}");
                    stream.Stop(MediaClock.Now);
                    _on = false;
                    Hurry(false);
                    HoldRumble(false);
                    PlayHaptics(false);
                    _strength = 0;
                    _triggers.Reset();
                }
            }

            private void ReadSettings(bool rumble)
            {
                var settings = TritonGripSettings.Default;
                (bool On, int Gain) haptics = (false, 100);
                int soundsTop = 250;
                try
                {
                    if (TritonGripSettingsProvider is { } grips) settings = grips(_sink.Slot, Device);
                    if (PersonaHapticsProvider is { } persona) haptics = persona(_sink.Slot, Device, true);
                    if (TritonLowPassProvider is { } lowPass) soundsTop = lowPass(_sink.Slot, Device);
                }
                catch { return; }                                       // the ones it has stand

                _stream.Gain = Math.Clamp(haptics.Gain, 25, 300) / 100f;
                _stream.CutoffHz = settings.HapticsTopHz >= TritonGripSettings.WholeHz ? 0 : settings.HapticsTopHz;
                _sounds.CutoffHz = soundsTop;
                int strength = Math.Clamp(settings.TriggerPercent, 0, 100);
                bool turned = strength > 0 != _strength > 0;
                _strength = strength;
                // The slot's effects pass finds the triggers, or no longer
                // does, and hands them what they should show.
                if (turned) UserEffectsDispatcher.RequestFullRefreshAll();
                PlayHaptics(haptics.On);
                HoldRumble(rumble && settings.SteadyRumble);
                TrimMirror();
            }

            private void PlayHaptics(bool on)
            {
                _haptics = on;
                if (_sink.PersonaOn == on) return;
                _sink.PersonaOn = on;
                RecomputePersonaMask();
            }

            private void HoldRumble(bool hold)
            {
                if (hold == _holdsRumble || _sink.Connection is not SdlDeviceWrapper pad) return;
                _holdsRumble = hold;
                if (hold)
                {
                    pad.GiveRumbleTo(_rumbleWriter);
                    return;
                }
                pad.TakeRumbleFrom(_rumbleWriter);
                _rumble.Set(0, 0);
            }

            /// <summary>The PC's sound, played on the pad, arrives by the
            /// sound card's clock and leaves by this one. What the two have
            /// parted by goes, some seconds a day.</summary>
            private void TrimMirror()
            {
                var mirror = _sink.MirrorBuf;
                if (mirror == null || mirror.BufferedDuration.TotalMilliseconds <= 120) return;
                int over = mirror.BufferedBytes - mirror.WaveFormat.ConvertLatencyToByteSize(60);
                over -= over % mirror.WaveFormat.BlockAlign;
                if (over > 0) mirror.Read(new byte[over], 0, over);
            }

            /// <summary>Whether there is something to play, or was in the
            /// last ten seconds.</summary>
            private bool Wanted(long now)
            {
                _volume = Math.Clamp(SoundMacroService.GetSlotVolume(_sink.Slot) / 100f, 0f, 1f);
                ReadTone();
                bool play = _toneLevel > 0f || _rumble.Playing;
                if (!_stream.On) play |= _sounds.Hears(now, _volume);
                if (_strength > 0) play |= _triggers.Wanted(now);
                if (play) _keep = now + Linger;
                return now < _keep || _haptics && now - _ring.LastFelt < Linger;
            }

            private bool MayStartSoon(long now)
                => _sounds.Open(now) || Environment.TickCount64 < Volatile.Read(ref _soundDue)
                    || Volatile.Read(ref _sink.PulsePendingSides) != 0;

            /// <summary>The tone of the Test button, or the one a linked PC
            /// sends.</summary>
            private void ReadTone()
            {
                long now = Environment.TickCount64;
                var sent = Volatile.Read(ref _sink.RemoteRequest);
                if (_sink.TestUntilMs > now) (_toneHz, _toneLevel) = (_sink.TestHz, _volume);
                else if (sent != null && sent.UntilMs > now && sent.Amplitude > 0.02f && sent.IsCurrent
                    && ReferenceEquals(sent.Source, _sink.Connection)) (_toneHz, _toneLevel) = (sent.Hz, sent.Amplitude);
                else _toneLevel = 0f;                                   // its pitch stays while it falls
            }

            /// <summary>Everything but the game's haptics, for one packet.</summary>
            private void Mix(float[] block, long now)
            {
                int rate = _stream.Format.SampleRate;
                _rumble.AddTo(block, rate);
                if (_strength > 0) _triggers.AddTo(block, rate, _strength / 100f, now);
                if (_sounds.AddTo(block, _volume, now)) _keep = Math.Max(_keep, now + Linger);
                AddTone(block, rate);
            }

            private void AddTone(float[] block, int rate)
            {
                float from = _toneNow, to = _toneNow = _toneLevel;
                if (from == 0f && to == 0f)
                {
                    _tonePhase = 0;
                    return;
                }
                int frames = block.Length / 2;
                double step = 2 * Math.PI * Math.Clamp(_toneHz, 1.0, rate * 0.45) / rate;
                for (int i = 0; i < frames; i++)
                {
                    float value = (from + (to - from) * (i + 1) / frames) * (float)Math.Sin(_tonePhase);
                    block[i * 2] += value;
                    block[i * 2 + 1] += value;
                    _tonePhase += step;
                }
                _tonePhase %= 2 * Math.PI;
            }

            private void Pulse()
            {
                if (Volatile.Read(ref _sink.PulsePendingSides) != 0 || Volatile.Read(ref _sink.ClickPendingSides) != 0)
                    DispatchQueuedPulse(_sink, Environment.TickCount64);
            }

            // ── The pad's connection ──

            /// <summary>An order to both grips. By cable and over the Puck it
            /// goes the way every report goes there. Over Bluetooth it is
            /// written as the packets are, so the two keep their order.</summary>
            public bool Configure(bool enable, byte mode)
            {
                if (enable && (_sink.TornDown || !_sink.Running)) return false;
                var report = ResizeOut(TritonPcmEncoder.EncodeStreamCommand(enable, TritonPcmEncoder.TargetInternalBoth, mode),
                    Math.Max(4, _sink.OutLen));
                bool sent = _bluetooth && OutputReportWriter == null
                    ? _sink.Handle != IntPtr.Zero && OverlappedWrite(_sink.Handle, report)
                    : HidOutputWrite(_sink, report);
                if (sent) _writes.Forgive();
                return sent;
            }

            /// <summary>Over Bluetooth one packet at a time is on its way, as
            /// steam-controller-live-haptics sends them.</summary>
            public bool TrySend(ReadOnlySpan<byte> packet)
            {
                if (_sink.TornDown) return false;
                return PcmPacketWriter is { } writer
                    ? writer(_sink.Handle, packet.ToArray())
                    : _writes.TrySubmit(_sink.Handle, packet, _bluetooth ? 1 : TritonPcmWriteRing.Slots);
            }

            public int InFlight => PcmPacketWriter != null ? 0 : _writes.InFlight(_sink.Handle);

            // ── The thread itself ──

            [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
            [DllImport("avrt.dll", SetLastError = true)]
            private static extern bool AvRevertMmThreadCharacteristics(IntPtr task);

            /// <summary>While the stream runs, Windows' multimedia scheduler
            /// keeps the thread on time under a game's load, as it does for a
            /// program that plays sound.</summary>
            private void Hurry(bool on)
            {
                if (on == _hurried) return;
                _hurried = on;
                try
                {
                    if (on)
                    {
                        uint index = 0;
                        _task = AvSetMmThreadCharacteristicsW("Pro Audio", ref index);
                    }
                    else if (_task != IntPtr.Zero)
                    {
                        AvRevertMmThreadCharacteristics(_task);
                        _task = IntPtr.Zero;
                    }
                }
                catch (DllNotFoundException) { }                        // a Windows without media features
                if (_task == IntPtr.Zero) Thread.CurrentThread.Priority = on ? ThreadPriority.AboveNormal : ThreadPriority.BelowNormal;
            }
        }

        /// <summary>
        /// PadForge's own sounds on the grips, out of the sink's mixer: under
        /// the user's low-pass and at the stream's rate. With nothing in the
        /// mixer it reads nothing.
        /// </summary>
        private sealed class GripSounds
        {
            /// <summary>What still comes out of the filters after a sound's
            /// end.</summary>
            private const long Tail = 30 * MediaClock.Millisecond;
            private const float Audible = 0.002f;

            private readonly MixingSampleProvider _mixer;
            private readonly TritonPcmLowPassProvider _lowPass;
            private readonly SincResamplingSampleProvider _source;
            private readonly float[] _kept;
            private readonly int _rate;
            private float[] _block = [];
            private int _from, _to;
            private long _read = MediaClock.Now, _openUntil = long.MinValue;

            public GripSounds(MixingSampleProvider mixer, int rate)
            {
                _mixer = mixer;
                _rate = rate;
                _lowPass = new TritonPcmLowPassProvider(mixer, 250);
                _source = new SincResamplingSampleProvider(_lowPass, rate);
                _kept = new float[rate / 10 * 2];                       // 100 ms
            }

            public int CutoffHz { set => _lowPass.SetCutoff(value); }

            /// <summary>There is a sound in the mixer, or the end of
            /// one.</summary>
            public bool Open(long now)
            {
                if (_mixer.MixerInputs is not ICollection<ISampleProvider> inputs || inputs.Count > 0) _openUntil = now + Tail;
                return now < _openUntil;
            }

            /// <summary>While the stream is off: reads what has come due, so
            /// the PC's sound does not pile up, and keeps the first block
            /// that can be heard. The stream that starts for it plays it
            /// first.</summary>
            public bool Hears(long now, float volume)
            {
                if (_from < _to) return true;
                if (!Open(now))
                {
                    _read = now;
                    return false;
                }
                int frames = (int)Math.Clamp((now - _read) * _rate / MediaClock.Second, 0, _kept.Length / 2);
                if (frames == 0) return false;
                _read = frames == _kept.Length / 2 ? now : _read + frames * MediaClock.Second / _rate;
                Fill(_kept, 0, frames * 2);
                if (Peak(_kept.AsSpan(0, frames * 2)) * volume <= Audible) return false;
                (_from, _to) = (0, frames * 2);
                return true;
            }

            /// <summary>Adds the next block. True when it can be
            /// heard.</summary>
            public bool AddTo(float[] block, float volume, long now)
            {
                _read = now;
                if (_from == _to && !Open(now)) return false;
                if (_block.Length != block.Length) _block = new float[block.Length];
                int kept = Math.Min(_block.Length, _to - _from);
                Array.Copy(_kept, _from, _block, 0, kept);
                _from += kept;
                if (kept < _block.Length) Fill(_block, kept, _block.Length - kept);
                for (int i = 0; i < block.Length; i++) block[i] += _block[i] * volume;
                return Peak(_block) * volume > Audible;
            }

            private void Fill(float[] into, int at, int count)
            {
                int got = 0;
                try { got = _source.Read(into, at, count); }
                catch { }                                               // a sound that breaks is silent
                Array.Clear(into, at + got, count - got);
            }

            private static float Peak(ReadOnlySpan<float> samples)
            {
                float peak = 0f;
                foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
                return peak;
            }
        }
    }
}
