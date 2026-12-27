using System;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.Haptics
{
    /// <summary>The pad's connection, as the stream uses it.</summary>
    public interface ITritonStreamPort
    {
        /// <summary>Sends report 0x86 for both grips. False when it did not
        /// leave.</summary>
        bool Configure(bool enable, byte mode);

        /// <summary>Hands over one report 0x88. False when the connection
        /// takes none right now.</summary>
        bool TrySend(ReadOnlySpan<byte> packet);

        /// <summary>Reports handed over that have not left yet.</summary>
        int InFlight { get; }
    }

    /// <summary>
    /// The sample stream to the grips of one 2026 Steam Controller: when it
    /// starts, what goes into its first packets, when each packet leaves,
    /// and when it starts over.
    ///
    /// <para>The pad plays only what its own buffer holds
    /// (<see cref="TritonPcmFormat"/>). So the stream fills that buffer as
    /// fast as the connection takes it, with silence first and the game's
    /// samples as late as they can be and still last. From the packet the
    /// pad starts with it sends by the clock. A late thread sends what it
    /// owes at once. After a standstill longer than the buffer lasts, the
    /// stream starts over with a full buffer.</para>
    ///
    /// <para>The pad's clock and the PC's part by up to 6 ms a minute, and
    /// in a minute or more that is all the buffer has to spare. So the
    /// stream also starts over in a silence once half of that may be gone,
    /// and a vibration that knows no silence fades out for it, 45 ms in
    /// more than a minute.</para>
    ///
    /// <para>One thread steps it. Times are <see cref="MediaClock"/>'s.</para>
    /// </summary>
    public sealed class TritonHapticStream
    {
        private enum State : byte { Off, Settling, Filling, Running }

        private enum Fade : byte { None, Out, Silence }

        /// <summary>From a stop to the next start (TritonLib
        /// TritonController.cpp:284-302).</summary>
        private const long SettleTime = 10 * MediaClock.Millisecond;
        private const long Poll = MediaClock.Millisecond / 2;
        private const long FillTimeout = 150 * MediaClock.Millisecond;
        private const long RetryTime = MediaClock.Second;
        /// <summary>The time in which two clocks part by one: 100 parts in a
        /// million at the worst, 50 at most in two that are any good.</summary>
        private const long WorstDrift = 10_000, UsualDrift = 20_000;
        private const long RenewalSilence = 250 * MediaClock.Millisecond;
        private const long StallWindow = 20 * MediaClock.Second;
        private const int StallsToGiveUp = 3;
        private const float Silent = 1f / 32768f;

        private readonly ITritonStreamPort _port;
        private readonly float[] _wide, _block;
        private readonly short[] _samples;
        private readonly byte[] _packet = new byte[TritonPcmEncoder.PacketLength];
        private readonly HapticDecimator _decimator;
        private readonly HapticLowPass _lowPass;
        private readonly HapticPeakLimiter _limiter;
        private readonly long[] _stalls = new long[StallsToGiveUp];
        private readonly long _renewAfter, _renewAtLatest;

        private State _state;
        private Fade _fade;
        private long _at, _started, _origin, _second, _pace, _beat, _moved, _quietSince;
        private int _sent, _inBeat, _stallCount;
        private bool _stopped, _built, _refused, _quiet, _loose;

        public TritonHapticStream(TritonPcmFormat format, ITritonStreamPort port, HapticPlayoutRing ring)
        {
            Format = format;
            Ring = ring;
            _port = port;
            _wide = new float[format.FramesPerPacket * format.Factor * 2];
            _block = new float[format.FramesPerPacket * 2];
            _samples = new short[format.FramesPerPacket * 2];
            _decimator = new HapticDecimator(format.Factor);
            _lowPass = new HapticLowPass(format.SampleRate);
            _limiter = new HapticPeakLimiter(format.SampleRate);
            _pace = format.PacketTime / 4;
            _renewAfter = format.SpareTime / 2 * WorstDrift;
            _renewAtLatest = format.SpareTime * 3 / 4 * UsualDrift;
            Array.Fill(_stalls, long.MinValue / 2);
        }

        public TritonPcmFormat Format { get; }

        /// <summary>The game's haptic samples.</summary>
        public HapticPlayoutRing Ring { get; }

        /// <summary>Everything else the grips play, added to a block of
        /// stereo samples at the stream's rate.</summary>
        public Action<float[], long> Add { get; set; }

        /// <summary>The user's strength for the game's samples.</summary>
        public float Gain { get; set; } = 1f;

        /// <summary>The user's upper end for the game's samples, in Hz.
        /// Zero leaves them whole.</summary>
        public int CutoffHz { get; set; }

        /// <summary>The pad is playing, or about to.</summary>
        public bool On => _state != State.Off;

        /// <summary>The connection stood still or failed three times within
        /// twenty seconds, so it does not carry this format.</summary>
        public bool Unfit { get; private set; }

        /// <summary>Times the stream started over because packets left too
        /// late.</summary>
        public int Restarts { get; private set; }

        /// <summary>Does what is due and answers when to come back,
        /// <see cref="long.MaxValue"/> when the stream is off.</summary>
        public long Step(long now, bool wanted)
        {
            if (!wanted)
            {
                Stop(now);
                return long.MaxValue;
            }
            while (true)
            {
                switch (_state)
                {
                    case State.Off when now < _at:
                    case State.Settling when now < _at:
                        return _at;

                    case State.Off when !_stopped:
                        // Another program may have left the stream on.
                        return Settle(now);

                    case State.Off:
                    case State.Settling:
                        if (!_port.Configure(true, Format.Mode)) return Fail(now);
                        Begin(now);
                        break;

                    case State.Filling:
                        // Two on their way are enough. The next one is built
                        // when it can leave, so it carries the newest samples.
                        while (_sent < Format.FillPackets)
                        {
                            // The pad starts with one of these packets, and
                            // its clock with it. Those before it are ahead
                            // of the clock, the first two together, and
                            // those after it are owed already.
                            int packet = _sent + 1;
                            if (packet <= Format.StartPacket)
                                _origin = now + (Format.StartPacket - Math.Max(2, packet)) * _pace;
                            if (_port.InFlight >= 2 || !Send(now, Format.FillPackets - _sent, _origin))
                                return now - _moved > FillTimeout ? Restart(now, connection: true) : now + Poll;
                            if (packet == 2) _second = now;
                            _sent = packet;
                            _moved = now;
                        }
                        _pace = Math.Min(Format.PacketTime / 2, (_moved - _second) / (Format.FillPackets - 2));
                        _beat = _inBeat = 0;
                        _state = State.Running;
                        break;

                    default:
                        return Run(now);
                }
            }
        }

        /// <summary>The pad was sent something that empties its buffer. What
        /// refills it leaves less to spare, so the stream starts over in the
        /// next silence.</summary>
        public void Disturb() => _loose = true;

        /// <summary>Ends the stream. The pad plays nothing more of
        /// it.</summary>
        public void Stop(long now)
        {
            if (_state == State.Off) return;
            _stopped = _port.Configure(false, 0);
            _state = State.Off;
            _at = now + SettleTime;
            Ring.End();
        }

        private long Run(long now)
        {
            long due = _origin + (_beat + 1) * Format.BeatTime;
            while (now >= due)
            {
                if (now - due > Format.StallTime) return Restart(now, _refused);
                if (now - due > Format.SpareTime) _loose = true;
                for (; _inBeat < Format.PacketsPerBeat; _inBeat++)
                    if (!Send(now, Format.PacketsPerBeat - _inBeat, due)) return now + Poll;
                _inBeat = 0;
                _beat++;
                due += Format.BeatTime;
            }

            long age = now - _started, quiet = _quiet ? now - _quietSince : 0;
            if (_fade == Fade.Silence ? quiet >= Format.FillPackets * Format.PacketTime
                : quiet >= RenewalSilence && (_loose || age > _renewAfter))
                return Settle(now);
            if (_fade == Fade.None && age > _renewAtLatest) _fade = Fade.Out;
            return due;
        }

        /// <summary>Turns the pad's stream off, and it goes on in ten
        /// milliseconds.</summary>
        private long Settle(long now)
        {
            if (!_port.Configure(false, 0)) return Fail(now);
            _stopped = true;
            _state = State.Settling;
            return _at = now + SettleTime;
        }

        private void Begin(long now)
        {
            _stopped = false;
            _state = State.Filling;
            _started = _moved = now;
            _sent = 0;
            _fade = Fade.None;
            _built = _refused = _quiet = _loose = false;
            _decimator.Reset();
            _lowPass.Reset();
            _limiter.Reset();
            Ring.Begin();
        }

        private long Restart(long now, bool connection)
        {
            Restarts++;
            if (connection) Blame(now);
            return Settle(now);
        }

        /// <summary>A report 0x86 did not leave. The next try comes in a
        /// second.</summary>
        private long Fail(long now)
        {
            Blame(now);
            _stopped = false;
            _state = State.Off;
            Ring.End();
            return _at = now + RetryTime;
        }

        private void Blame(long now)
        {
            _stalls[_stallCount++ % StallsToGiveUp] = now;
            foreach (long stall in _stalls)
                if (now - stall > StallWindow) return;
            Unfit = true;
        }

        /// <summary>Hands over the next packet, built now unless the
        /// connection refused it before. <paramref name="atOnce"/> packets,
        /// this one included, leave as fast as they can, and by the pad's
        /// clock they are due at the time <paramref name="even"/>.</summary>
        private bool Send(long now, int atOnce, long even)
        {
            if (!_built) Build(now, atOnce, even);
            _built = !_port.TrySend(_packet);
            return !(_refused = _built);
        }

        private void Build(long now, int atOnce, long even)
        {
            Ring.Read(_wide, now, atOnce, even);
            _decimator.Process(_wide, _block);
            _lowPass.Process(_block, CutoffHz);
            float gain = Gain;
            if (gain != 1f)
                for (int i = 0; i < _block.Length; i++) _block[i] *= gain;
            Add?.Invoke(_block, now);
            if (_fade != Fade.None) FadeOut();
            if (_limiter.Process(_block) > Silent) _quiet = false;
            else if (!_quiet)
            {
                _quiet = true;
                _quietSince = now;
            }
            for (int i = 0; i < _block.Length; i++) _samples[i] = TritonPcmEncoder.FloatToS16(_block[i]);
            TritonPcmEncoder.EncodeStereoPacketInto(_packet, _samples, Format.FramesPerPacket, Format.MuLaw);
        }

        /// <summary>One block that falls to silence, and silence after
        /// it.</summary>
        private void FadeOut()
        {
            int frames = _block.Length / 2;
            for (int i = 0; i < frames; i++)
            {
                float down = _fade == Fade.Out ? 1f - (i + 1f) / frames : 0f;
                _block[i * 2] *= down;
                _block[i * 2 + 1] *= down;
            }
            _fade = Fade.Silence;
        }
    }
}
