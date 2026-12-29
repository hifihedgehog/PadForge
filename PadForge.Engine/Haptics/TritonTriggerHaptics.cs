using System;
using System.Threading;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// DualSense trigger effects on a pad whose triggers cannot push back,
    /// played by its two grips: the left trigger's on the left, the right
    /// trigger's on the right.
    ///
    /// <para>A finger feels two things of a trigger effect, the force
    /// against it and the moment that force changes. The grips play both. A
    /// force that sets in is a click. A force that gives way under the pull
    /// is a hard knock. A trigger that moves against a force ticks as it
    /// goes, and one that is held still is silent. An effect that vibrates
    /// plays at its own frequency, a slow one as separate blows.</para>
    ///
    /// <para>The byte layouts are those of Nielk1's TriggerEffectGenerator,
    /// revision 6. A blow is a sine that starts at once and dies away, the
    /// usual model of two hard things that meet.</para>
    ///
    /// <para><see cref="Set"/> and <see cref="Move"/> come from any thread,
    /// the rest from the one that plays.</para>
    /// </summary>
    public sealed class TritonTriggerHaptics
    {
        private enum Kind : byte { None, Force, Break, Bow, Vibration, Gallop, Machine }

        private sealed class Effect
        {
            public static readonly Effect None = new();

            public Kind Kind;
            /// <summary>The strength of each tenth of the pull, or null for
            /// one strength from <see cref="Start"/> on.</summary>
            public float[] Zones;
            public float Start, End = 1f, Strength;
            /// <summary>A machine's two strengths. The second is also a
            /// bow's snap.</summary>
            public float First, Second;
            public float Hz;
            /// <summary>Where in a cycle the blows fall. Below zero for
            /// none.</summary>
            public double FirstBlow, SecondBlow = -1;
            /// <summary>How long a machine keeps each strength.</summary>
            public double HalfPeriod;

            public float At(float position)
                => Zones != null ? Zones[Math.Min(9, (int)(position * 10f))]
                    : position >= Start && position <= End ? Strength : 0f;
        }

        /// <summary>Something that rings when it is struck: a low sine for
        /// the weight of the blow and a high one for its edge.</summary>
        private struct Bell
        {
            private float _lowA, _lowB, _lowKick, _highA, _highB, _highKick;
            private float _low1, _low2, _high1, _high2, _struck;

            public Bell(double hz, double ms, double edgeHz, double edgeMs, double edge, int rate) : this()
            {
                (_lowA, _lowB, _lowKick) = Tune(hz, ms, 1 - edge, rate);
                (_highA, _highB, _highKick) = Tune(edgeHz, edgeMs, edge, rate);
                var trial = this;
                trial.Strike(1f);
                float peak = 0;
                for (int i = 0; i < rate / 20; i++) peak = Math.Max(peak, Math.Abs(trial.Next()));
                _lowKick /= peak;
                _highKick /= peak;
            }

            private static (float A, float B, float Kick) Tune(double hz, double ms, double level, int rate)
            {
                double turn = 2 * Math.PI * hz / rate, keep = Math.Exp(-1000.0 / (ms * rate));
                return ((float)(2 * keep * Math.Cos(turn)), (float)(keep * keep), (float)(level * keep * Math.Sin(turn)));
            }

            /// <summary>A blow of <paramref name="level"/>, the peak of what
            /// follows.</summary>
            public void Strike(float level) => _struck += level;

            public float Next()
            {
                float low = _lowA * _low1 - _lowB * _low2 + _lowKick * _struck;
                float high = _highA * _high1 - _highB * _high2 + _highKick * _struck;
                (_struck, _low2, _low1, _high2, _high1) = (0f, _low1, low, _high1, high);
                return low + high;
            }

            /// <summary>Still rings. One that has all but died away is
            /// stilled.</summary>
            public bool Rings()
            {
                if (_struck != 0 || Math.Abs(_low1) + Math.Abs(_low2) + Math.Abs(_high1) + Math.Abs(_high2) > 1e-4f) return true;
                _low1 = _low2 = _high1 = _high2 = 0f;
                return false;
            }
        }

        private const int Click = 0, Knock = 1, Snap = 2, Tick = 3, Blow = 4, Bells = 5;

        /// <summary>One trigger and what its grip is playing. The effect and
        /// the block it was read from change together, under a lock on the
        /// side.</summary>
        private sealed class Side
        {
            public Effect Effect = Effect.None;
            public float Position;
            public ulong Block;
            public ushort BlockEnd;
            public byte BlockLast;

            // The playing thread's.
            public readonly Bell[] Bell = new Bell[Bells];
            public Effect Playing = Effect.None;
            public float At, Force, Travel, Level;
            public bool Broken, Vibrating;
            public double Phase, Hz, Time, SinceBlow = 1;
        }

        /// <summary>A trigger below this is at rest.</summary>
        private const float Rest = 0.03f;
        /// <summary>Below this a trigger has not moved.</summary>
        private const float Still = 0.01f;
        private const float TickTravel = 0.05f;
        private const double TickApart = 0.008, BlowApart = 0.012;
        /// <summary>From here down single blows are felt.</summary>
        private const float SlowHz = 45f;
        private const long PlayOn = 20_000_000;

        private readonly Side _left = new(), _right = new();
        private int _rate, _stirred;
        private long _until = long.MinValue;

        /// <summary>Gives a trigger the effect of an 11-byte DualSense
        /// block. A type without a meaning here leaves the last one. True
        /// when the playing thread has to look at once.</summary>
        public bool Set(bool right, ReadOnlySpan<byte> block)
        {
            if (block.Length < 11) return false;
            var side = right ? _right : _left;
            ulong first = BitConverter.ToUInt64(block);
            ushort end = BitConverter.ToUInt16(block[8..]);
            lock (side)
            {
                if (first == side.Block && end == side.BlockEnd && block[10] == side.BlockLast) return false;
                (side.Block, side.BlockEnd, side.BlockLast) = (first, end, block[10]);
                var effect = Read(block);
                if (effect == null) return false;
                Volatile.Write(ref side.Effect, effect);
            }
            return Volatile.Read(ref side.Position) >= Rest && Stir();
        }

        /// <summary>Where a trigger is, 0 to 1. True when the playing thread
        /// has to look at once.</summary>
        public bool Move(bool right, float position)
        {
            var side = right ? _right : _left;
            if (Math.Abs(position - Volatile.Read(ref side.Position)) < 0.004f && position != 0f) return false;
            if (position == Volatile.Read(ref side.Position)) return false;
            Volatile.Write(ref side.Position, position);
            return !ReferenceEquals(Volatile.Read(ref side.Effect), Effect.None) && Stir();
        }

        private bool Stir() => Interlocked.Exchange(ref _stirred, 1) == 0;

        /// <summary>There is something to play, or there may be in a
        /// moment.</summary>
        public bool Wanted(long now)
        {
            if (Volatile.Read(ref _stirred) != 0)
            {
                Volatile.Write(ref _stirred, 0);
                _until = now + PlayOn / 2;
            }
            return now < _until;
        }

        /// <summary>Takes both effects off and forgets what rings.</summary>
        public void Reset()
        {
            foreach (var side in (ReadOnlySpan<Side>)[_left, _right])
            {
                lock (side)
                {
                    Volatile.Write(ref side.Effect, Effect.None);
                    (side.Block, side.BlockEnd, side.BlockLast) = (0, 0, 0);
                }
            }
            _rate = 0;
        }

        /// <summary>Adds the next block to interleaved stereo, at the user's
        /// <paramref name="strength"/> of 0 to 1.</summary>
        public void AddTo(Span<float> stereo, int sampleRate, float strength, long now)
        {
            if (sampleRate != _rate) Tune(sampleRate);
            bool left = Add(_left, stereo, 0, strength), right = Add(_right, stereo, 1, strength);
            if (left || right) _until = Math.Max(_until, now + PlayOn);
        }

        private void Tune(int rate)
        {
            _rate = rate;
            foreach (var side in (ReadOnlySpan<Side>)[_left, _right])
            {
                side.Bell[Click] = new Bell(120, 7, 280, 3, 0.4, rate);
                side.Bell[Knock] = new Bell(90, 14, 240, 4, 0.4, rate);
                side.Bell[Snap] = new Bell(75, 22, 210, 6, 0.35, rate);
                side.Bell[Tick] = new Bell(150, 4, 300, 2, 0.3, rate);
                side.Bell[Blow] = new Bell(95, 8, 240, 3, 0.35, rate);
                side.Playing = Effect.None;
                side.Force = side.Level = side.Travel = 0f;
                side.Broken = side.Vibrating = false;
                side.SinceBlow = 1;
            }
        }

        private bool Add(Side s, Span<float> stereo, int channel, float strength)
        {
            int frames = stereo.Length / 2;
            var effect = Volatile.Read(ref s.Effect);
            float position = Volatile.Read(ref s.Position), moved = position - s.At;
            if (Math.Abs(moved) < Still && (position != 0f || s.At == 0f)) moved = 0f;
            else s.At = position;
            s.SinceBlow += (double)frames / _rate;

            Feel(s, effect, moved);
            s.Playing = effect;
            float level = Vibration(s, effect, (double)frames / _rate);

            bool rings = false;
            for (int bell = 0; bell < Bells; bell++) rings |= s.Bell[bell].Rings();
            if (!rings && !s.Vibrating && s.Level == 0f) return false;

            // A tone that ends keeps its pitch while it falls.
            if (s.Vibrating) s.Hz = effect.Hz;
            bool slow = s.Hz < SlowHz;
            float from = s.Level, to = slow ? 0f : level;
            double step = s.Hz / _rate;
            for (int i = 0; i < frames; i++)
            {
                double before = s.Phase, at = before + step;
                if (at >= 1) (before, at) = (before - 1, at - 1);
                s.Phase = at;
                float value = 0f;
                if (slow && level > 0f && (Falls(effect.FirstBlow) || Falls(effect.SecondBlow)))
                    s.Bell[Blow].Strike(0.35f + 0.65f * level);
                if (from != 0f || to != 0f)
                    value = (from + (to - from) * (i + 1) / frames) * 0.8f * (float)Math.Sin(2 * Math.PI * at);
                for (int bell = 0; bell < Bells; bell++) value += s.Bell[bell].Next();
                stereo[i * 2 + channel] += value * strength;

                bool Falls(double blow) => before < blow && at >= blow;
            }
            s.Level = to;
            return strength > 0f;
        }

        /// <summary>The force against the finger, and a blow where it
        /// changes.</summary>
        private static void Feel(Side s, Effect effect, float moved)
        {
            float force = 0f, draw = 1f;
            if (effect.Kind is Kind.Break or Kind.Bow)
            {
                if (s.Playing.Kind != effect.Kind) s.Broken = s.At >= effect.End;
                if (s.At < effect.Start)
                {
                    // The trigger is let go far enough to break again.
                    if (s.Broken) Strike(s, Click, 0.2f);
                    s.Broken = false;
                }
                else if (s.At >= effect.End && !s.Broken)
                {
                    s.Broken = true;
                    s.Force = 0f;
                    bool bow = effect.Kind == Kind.Bow;
                    Strike(s, bow ? Snap : Knock, 0.5f + 0.5f * (bow ? effect.Second : effect.Strength));
                }
                if (s.At >= effect.Start && !s.Broken) force = effect.Strength;
                if (effect.Kind == Kind.Bow) draw = 2f * Math.Clamp((s.At - effect.Start) / (effect.End - effect.Start), 0f, 1f);
            }
            else if (effect.Kind == Kind.Force) force = effect.At(s.At);
            if (s.At < Rest) force = 0f;

            float jump = force - s.Force;
            if (Math.Abs(jump) < 0.1f) s.Force = force;
            else if (s.SinceBlow >= BlowApart)
            {
                s.Force = force;
                if (jump > 0f) Strike(s, Click, 0.6f * MathF.Sqrt(jump));
                else if (moved > 0f) Strike(s, Knock, 0.5f - 0.5f * jump);
                else Strike(s, Click, 0.3f * MathF.Sqrt(-jump));
            }

            if (force == 0f || moved == 0f) return;
            s.Travel += Math.Abs(moved);
            if (s.Travel < TickTravel || s.SinceBlow < TickApart) return;
            Strike(s, Tick, (moved > 0f ? 0.4f : 0.2f) * MathF.Sqrt(force) * draw);
        }

        private static void Strike(Side s, int bell, float level)
        {
            s.Bell[bell].Strike(level);
            s.SinceBlow = 0;
            s.Travel = 0f;
        }

        /// <summary>The strength an effect that vibrates has in the next
        /// block.</summary>
        private static float Vibration(Side s, Effect effect, double seconds)
        {
            float level = effect.Kind >= Kind.Vibration && s.At >= Rest ? effect.At(s.At) : 0f;
            bool begins = level > 0f && !s.Vibrating;
            s.Vibrating = level > 0f;
            if (!s.Vibrating) return 0f;
            if (begins)
            {
                // The first blow falls at once.
                s.Time = 0;
                if (effect.Hz < SlowHz) s.Phase = effect.FirstBlow > 0 ? effect.FirstBlow - 1e-9 : 1 - 1e-9;
            }
            if (effect.Kind == Kind.Machine)
                level = effect.HalfPeriod > 0 && (long)(s.Time / effect.HalfPeriod) % 2 == 1 ? effect.Second : effect.First;
            s.Time += seconds;
            return level;
        }

        /// <summary>What a block asks for, or null for a type that means
        /// nothing here.</summary>
        private static Effect Read(ReadOnlySpan<byte> b)
        {
            byte type = b[0];
            switch (type)
            {
                case 0x00:
                case 0x05:
                    return Effect.None;

                // The older forms: positions and forces as plain bytes, in
                // 0x11 and 0x12 a force up to 10.
                case 0x01:
                case 0x11:
                    return Made(Kind.Force, b[1] / 255f, 1f, Force(b[2]));
                case 0x02:
                case 0x12:
                    return Made(Kind.Break, b[1] / 255f, Math.Max(b[2], b[1] + 5) / 255f, Force(b[3]));
                case 0x06:
                {
                    var effect = Made(b[1] == 0 ? Kind.None : Kind.Vibration, b[3] / 255f, 1f, Force(b[2]));
                    if (effect.Kind != Kind.None) effect.Hz = b[1];
                    return effect;
                }

                case 0x21:
                case 0x22:
                case 0x23:
                case 0x25:
                case 0x26:
                case 0x27:
                    break;

                default:
                    return null;
            }

            int mask = (b[1] | b[2] << 8) & 0x03FF;
            if (mask == 0) return Effect.None;
            int first = System.Numerics.BitOperations.TrailingZeroCount(mask);
            int last = System.Numerics.BitOperations.Log2((uint)mask);
            float start = first / 10f, low = ((b[3] & 7) + 1) / 8f, high = ((b[3] >> 3 & 7) + 1) / 8f;
            switch (type)
            {
                case 0x25:
                    return Made(Kind.Break, start, Math.Max(last, first + 1) / 10f, low);

                case 0x22:
                {
                    var bow = Made(Kind.Bow, start, Math.Max(last, first + 1) / 10f, low);
                    bow.Second = high;
                    return bow;
                }

                case 0x23:
                {
                    if (b[4] == 0) return Effect.None;
                    var gallop = Made(Kind.Gallop, start, (last + 1) / 10f, 0.5f);
                    gallop.Hz = Math.Min(b[4], SlowHz / 2);
                    gallop.FirstBlow = (b[3] >> 3 & 7) / 8.0;
                    gallop.SecondBlow = (b[3] & 7) / 8.0;
                    return gallop;
                }

                case 0x27:
                {
                    if (b[4] == 0) return Effect.None;
                    // Here a strength of 0 is silence and 7 is full.
                    var machine = Made(Kind.Machine, start, (last + 1) / 10f, 1f);
                    machine.First = (b[3] & 7) / 7f;
                    machine.Second = (b[3] >> 3 & 7) / 7f;
                    machine.Hz = b[4];
                    machine.HalfPeriod = b[5] * 0.05;
                    return machine;
                }
            }

            if (type == 0x26 && b[9] == 0) return Effect.None;
            var zoned = Made(type == 0x26 ? Kind.Vibration : Kind.Force, start, 1f, 1f);
            uint strengths = BitConverter.ToUInt32(b[3..]);
            zoned.Zones = new float[10];
            for (int zone = first; zone <= last; zone++)
                if ((mask >> zone & 1) != 0) zoned.Zones[zone] = ((strengths >> zone * 3 & 7) + 1) / 8f;
            if (type == 0x26) zoned.Hz = b[9];
            return zoned;

            Effect Made(Kind kind, float from, float to, float strength)
                => strength == 0f || kind == Kind.None ? Effect.None
                    : new Effect { Kind = kind, Start = from, End = to, Strength = strength };
            float Force(byte value) => Math.Min(1f, value / (type is 0x11 or 0x12 ? 10f : 128f));
        }
    }
}
