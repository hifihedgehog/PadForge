using System;
using System.Threading;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// A gamepad's two rumble motors on two grips that play samples: the
    /// heavy one a low tone on the left, the light one a higher tone on the
    /// right. Each is a model of the motor it stands for, a weight that
    /// takes a moment to spin up and to run out and that turns faster the
    /// harder it is driven. A game's short kick stays a kick, and a rumble
    /// that swells rises in pitch.
    ///
    /// <para>The pad's own rumble (report 0x80) pulses in place of growing
    /// stronger, and it stops the sample stream of a grip whose motor is
    /// off (sc26re app/src/haptics.c), so it never plays beside this.</para>
    ///
    /// <para><see cref="Set"/> comes from any thread, the rest from the one
    /// that plays.</para>
    /// </summary>
    public sealed class TritonGripRumble
    {
        /// <summary>What a motor does: its pitch and its level at the
        /// slowest and at the fastest, and how long it takes to get to
        /// two thirds of an order.</summary>
        private readonly record struct Make(double SlowHz, double FastHz, double SlowDb, double FastDb, double UpMs, double DownMs);

        private static readonly Make s_heavy = new(40, 52, -20, -5, 32, 50), s_light = new(56, 74, -15, -8, 20, 32);

        private const double Still = 0.002;
        private const int Chunk = 8;

        private struct Motor { public double Speed, Phase, Level; }

        private Motor _left, _right;
        private int _order;

        /// <summary>The motors' orders, 0 to 65535.</summary>
        public void Set(ushort low, ushort high) => Volatile.Write(ref _order, low << 16 | high);

        /// <summary>A motor is driven or still runs out.</summary>
        public bool Playing => Volatile.Read(ref _order) != 0 || _left.Speed > 0 || _right.Speed > 0;

        public void Reset()
        {
            Volatile.Write(ref _order, 0);
            _left = _right = default;
        }

        /// <summary>Adds the next block to interleaved stereo.</summary>
        public void AddTo(Span<float> stereo, int sampleRate)
        {
            int order = Volatile.Read(ref _order);
            Add(stereo, 0, (ushort)(order >> 16) / 65535.0, s_heavy, ref _left, sampleRate);
            Add(stereo, 1, (ushort)order / 65535.0, s_light, ref _right, sampleRate);
        }

        private static void Add(Span<float> stereo, int side, double order, in Make make, ref Motor motor, int rate)
        {
            if (order == 0 && motor.Speed == 0) return;
            int frames = stereo.Length / 2;
            for (int at = 0; at < frames; at += Chunk)
            {
                int length = Math.Min(Chunk, frames - at);
                double ms = length * 1000.0 / rate, time = order > motor.Speed ? make.UpMs : make.DownMs;
                motor.Speed += (order - motor.Speed) * (1 - Math.Exp(-ms / time));
                if (order == 0 && motor.Speed < Still) motor.Speed = 0;
                double level = motor.Speed == 0 ? 0
                    : Math.Pow(10, (make.SlowDb + (make.FastDb - make.SlowDb) * motor.Speed) / 20) * Math.Min(1, motor.Speed / 0.05);
                double step = 2 * Math.PI * (make.SlowHz + (make.FastHz - make.SlowHz) * motor.Speed) / rate;
                for (int i = 0; i < length; i++)
                {
                    double now = motor.Level + (level - motor.Level) * (i + 1) / length;
                    stereo[(at + i) * 2 + side] += (float)(now * Math.Sin(motor.Phase));
                    motor.Phase += step;
                }
                motor.Level = level;
                if (motor.Phase > 2 * Math.PI) motor.Phase -= 2 * Math.PI * Math.Floor(motor.Phase / (2 * Math.PI));
                if (motor.Speed == 0)
                {
                    motor = default;
                    return;
                }
            }
        }
    }
}
