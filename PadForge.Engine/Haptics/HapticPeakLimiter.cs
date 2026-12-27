using System;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// Keeps a stereo mix under full scale without cutting its waves flat.
    /// A peak that would go over turns the mix down as a whole, both sides
    /// alike, holds that for the length of a slow wave, and lets go over a
    /// tenth of a second. A mix that stays under full scale passes
    /// untouched. One caller.
    /// </summary>
    public sealed class HapticPeakLimiter
    {
        /// <summary>The highest level that leaves.</summary>
        public const float Ceiling = 0.97f;

        private readonly int _holdFrames;
        private readonly float _release;
        private float _level;
        private int _hold;

        public HapticPeakLimiter(int sampleRate)
        {
            _holdFrames = sampleRate / 40;                            // 25 ms, half a wave of 20 Hz
            _release = (float)Math.Exp(-1.0 / (0.1 * sampleRate));
        }

        public void Reset()
        {
            _level = 0f;
            _hold = 0;
        }

        /// <summary>Limits the frames in place and answers the highest
        /// level they had. A sample that is no number becomes
        /// silence.</summary>
        public float Process(Span<float> stereo)
        {
            float highest = 0f;
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                float left = stereo[i], right = stereo[i + 1];
                if (!float.IsFinite(left)) left = 0f;
                if (!float.IsFinite(right)) right = 0f;
                float peak = Math.Max(Math.Abs(left), Math.Abs(right));
                if (peak > highest) highest = peak;
                if (peak >= _level)
                {
                    _level = peak;
                    _hold = _holdFrames;
                }
                else if (_hold > 0) _hold--;
                else _level *= _release;
                float gain = _level > Ceiling ? Ceiling / _level : 1f;
                stereo[i] = left * gain;
                stereo[i + 1] = right * gain;
            }
            return highest;
        }
    }
}
