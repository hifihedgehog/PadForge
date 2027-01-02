using System;

namespace PadForge.Engine.Sound
{
    /// <summary>Feed-forward peak limiter, no lookahead.
    ///
    /// <para>Structural rather than cosmetic. This chain sits UPSTREAM of the
    /// Opus encoder on Bluetooth and the WASAPI render on USB, so any EQ band
    /// with positive gain eats headroom the encoder then has to deal with, and
    /// Opus clipping sounds far worse than the EQ sounds better.</para>
    ///
    /// <para>Without lookahead a fast transient can pass before the envelope
    /// reacts, so the ceiling is additionally enforced by a hard clamp. That
    /// clamp is the guarantee the tests pin: gain riding reduces how often it
    /// is reached, it is not what makes the ceiling true.</para></summary>
    public sealed class LimiterStage : ISoundStage
    {
        private readonly int _channels;
        private float _ceiling = 0.98f;
        private float _env;
        private float _atk = 0.01f, _rel = 0.0005f;
        private bool _on;

        /// <param name="channels">In one frame. One gain is for all of them,
        /// taken from the loudest, so that nothing moves to another
        /// place.</param>
        public LimiterStage(int channels = 2) => _channels = channels;

        public bool Active => _on;

        public void SetParams(bool enabled, float ceiling, int sampleRate,
                              float attackMs = 1.0f, float releaseMs = 80f)
        {
            _on = enabled;
            _ceiling = Math.Clamp(ceiling, 0.05f, 1f);
            if (sampleRate < 1) return;
            _atk = 1f - (float)Math.Exp(-1.0 / (Math.Max(0.05, attackMs) * 0.001 * sampleRate));
            _rel = 1f - (float)Math.Exp(-1.0 / (Math.Max(1.0, releaseMs) * 0.001 * sampleRate));
        }

        public void Reset() { _env = 0f; }

        /// <summary>Begins where the one before it stands.</summary>
        internal void GoOnFrom(LimiterStage before)
        {
            if (before.Active) _env = before._env;
        }

        public void Process(Span<float> buf, int frames)
        {
            if (!_on) return;
            float ceil = _ceiling, env = _env, atk = _atk, rel = _rel;
            int channels = _channels;
            for (int i = 0; i < frames; i++)
            {
                var frame = buf.Slice(i * channels, channels);
                float peak = 0f;
                foreach (float v in frame) peak = Math.Max(peak, Math.Abs(v));
                // Attack fast toward a rising peak, release slowly.
                env += (peak > env ? atk : rel) * (peak - env);
                float gain = 1f;
                if (env > ceil) gain = ceil / env;
                // Most frames have nothing to hold back and stay as they are.
                else if (peak <= ceil) continue;
                // The ceiling is a guarantee, not an aspiration.
                foreach (ref float v in frame) v = Math.Clamp(v * gain, -ceil, ceil);
            }
            // A non-finite envelope resets, so one NaN sample does not hold
            // the gain riding off after its cause is gone.
            _env = !float.IsFinite(env) || env < 1e-20f ? 0f : env;
        }
    }
}
