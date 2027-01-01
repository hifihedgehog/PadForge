using System;

namespace PadForge.Engine.Sound
{
    /// <summary>Bauer stereophonic-to-binaural crossfeed, ported from Boris
    /// Mikhaylov's bs2b as vendored in openal-soft (core/bs2b.cpp, MIT).
    ///
    /// <para>Headphones present hard-panned material to one ear only, which
    /// never happens with speakers and is what makes some game audio fatiguing
    /// over the DualSense jack. Crossfeed mixes a lowpassed copy of each
    /// channel into the other and boosts the direct path to compensate.</para>
    ///
    /// <para>It carries NO delay line. The inter-aural timing comes out of the
    /// IIR phase response, so this stage adds exactly zero latency, which is
    /// what lets it sit in this lane at all.</para>
    ///
    /// <para>Harmless on the speaker paths by construction rather than by a
    /// special case. Those route a mono downmix, and with L equal to R the
    /// two channels stay equal through the filters, so nothing is "widened"
    /// into a driver that cannot represent it.</para>
    ///
    /// <para>The sum of the two filters is unity at DC, which is what bs2b's
    /// <c>g = 1 / (1 - G_hi + G_lo)</c> normalization exists for: the lowpass
    /// contributes <c>G_lo * g</c> and the highboost <c>(1 - G_hi) * g</c>,
    /// and those add to exactly 1. That makes DC gain a precise check on the
    /// whole coefficient derivation, and the tests use it as one.</para></summary>
    public sealed class CrossfeedStage : ISoundStage
    {
        public const int Off = 0;
        public const int LowCrossfeed = 1;
        public const int MiddleCrossfeed = 2;
        public const int HighCrossfeed = 3;
        public const int LowEasy = 4;
        public const int MiddleEasy = 5;
        public const int HighEasy = 6;      // == BS2B_CMOY_CLEVEL
        public const int JanMeier = 7;
        public const int Bs2bDefault = 8;
        public const int Custom = 9;
        public const int MaxLevel = Custom;

        /// <summary>libbs2b's own limits for the two knobs, from bs2b.h.
        /// init() falls back to the default level when either is outside
        /// these, so clamping here keeps a custom setting from silently
        /// becoming something else.</summary>
        public const int MinCutHz = 300;
        public const int MaxCutHz = 2000;
        public const double MinFeedDb = 1.0;
        public const double MaxFeedDb = 15.0;

        /// <summary>Each level is a (cutoff Hz, feed dB) pair, which is what
        /// libbs2b actually stores: its level constants pack the cutoff in the
        /// low word and the feed in tenths of a dB in the high word.
        ///
        /// <para>Values 1 to 6 are libbs2b's six classic levels and keep their
        /// numbering, so a saved config does not shift meaning. 7 and 8 are the
        /// library's other two NAMED presets, which are not among the six:</para>
        ///
        /// <list type="bullet">
        /// <item>BS2B_CMOY_CLEVEL is 700 Hz / 6.0 dB, which IS High easy, so
        /// level 6 carries the C. Moy name rather than getting a duplicate.</item>
        /// <item>BS2B_JMEIER_CLEVEL is 650 Hz / 9.5 dB, a lower crossover with
        /// a much stronger feed than anything in the six. It had no
        /// representation here at all before.</item>
        /// <item>BS2B_DEFAULT_CLEVEL is 700 Hz / 4.5 dB, also not one of the
        /// six.</item>
        /// </list></summary>
        private static readonly (float FcLo, float FeedDb)[] Levels =
        {
            (0f, 0f),        // 0 unused
            (360f, 6.0f),    // 1 low
            (500f, 4.5f),    // 2 middle
            (700f, 3.0f),    // 3 high
            (360f, 8.4f),    // 4 low easy
            (500f, 7.2f),    // 5 middle easy
            (700f, 6.0f),    // 6 high easy == C. Moy
            (650f, 9.5f),    // 7 Jan Meier
            (700f, 4.5f),    // 8 bs2b default
        };

        /// <summary>libbs2b's own derivation, from bs2b.c init(). The six
        /// hardcoded quads openal-soft ships are exactly what this produces,
        /// verified to fifteen decimals on G_lo and G_hi for all six, so using
        /// the formula rather than the table costs no fidelity and buys the
        /// presets the table never held.</summary>
        private static (double FcHi, double GLo, double GHi) Derive(double fcLo, double feedDb)
        {
            double gbLo = feedDb * -5.0 / 6.0 - 3.0;
            double gbHi = feedDb / 6.0 - 3.0;
            double gLo = Math.Pow(10, gbLo / 20.0);
            double gHi = 1.0 - Math.Pow(10, gbHi / 20.0);
            double fcHi = fcLo * Math.Pow(2.0, (gbLo - 20.0 * Math.Log10(gHi)) / 12.0);
            return (fcHi, gLo, gHi);
        }

        private int _level;
        private int _rate;
        private float _a0Lo, _b1Lo, _a0Hi, _a1Hi, _b1Hi;
        // history[0] is the LEFT input's state, history[1] the RIGHT's.
        private float _lo0, _hi0, _lo1, _hi1;

        public bool Active => _level >= LowCrossfeed && _level <= MaxLevel;

        private float _customCut, _customFeed;

        /// <summary>Recomputes coefficients. Off the audio thread.
        ///
        /// <para><paramref name="customCutHz"/> and
        /// <paramref name="customFeedDb"/> are used only at
        /// <see cref="Custom"/>. That level is libbs2b's real API:
        /// bs2b_set_level_fcut and bs2b_set_level_feed set the two halves of a
        /// level independently, and the header marks the six classic presets
        /// obsolete in their favor.</para></summary>
        public void SetParams(int level, int sampleRate,
                              float customCutHz = 700f, float customFeedDb = 4.5f)
        {
            if (sampleRate < 1) return;
            if (level < LowCrossfeed || level > MaxLevel) { _level = Off; return; }

            float cut = (float)Math.Clamp(customCutHz, MinCutHz, MaxCutHz);
            float feed = (float)Math.Clamp(customFeedDb, MinFeedDb, MaxFeedDb);

            // A preset only needs rebuilding when the level or rate moves.
            // Custom also has to notice its own two knobs changing.
            if (level == _level && sampleRate == _rate
                && (level != Custom || (cut == _customCut && feed == _customFeed)))
                return;

            _level = level;
            _rate = sampleRate;
            _customCut = cut;
            _customFeed = feed;

            var (fcLoF, feedDb) = level == Custom ? (cut, feed) : Levels[level];
            var (fcHi, gLo, gHi) = Derive(fcLoF, feedDb);

            // The g normalization is openal-soft's, not upstream's, and it is
            // the reason the two filters sum to exactly unity at DC. The tests
            // pin that, so it stays.
            float g = (float)(1.0 / (1.0 - gHi + gLo));

            float x = (float)Math.Exp(-2.0 * Math.PI * fcLoF / sampleRate);
            _b1Lo = x;
            _a0Lo = (float)(gLo * (1.0 - x)) * g;

            x = (float)Math.Exp(-2.0 * Math.PI * fcHi / sampleRate);
            _b1Hi = x;
            _a0Hi = (float)(1.0 - gHi * (1.0 - x)) * g;
            _a1Hi = -x * g;

            Reset();
        }

        public void Reset() { _lo0 = _hi0 = _lo1 = _hi1 = 0f; }

        /// <summary>Begins where the one before it stands.</summary>
        internal void GoOnFrom(CrossfeedStage before)
        {
            if (before.Active) (_lo0, _hi0, _lo1, _hi1) = (before._lo0, before._hi0, before._lo1, before._hi1);
        }

        public void Process(Span<float> buf, int frames)
        {
            if (!Active) return;
            float a0lo = _a0Lo, b1lo = _b1Lo, a0hi = _a0Hi, a1hi = _a1Hi, b1hi = _b1Hi;
            float lo0 = _lo0, hi0 = _hi0, lo1 = _lo1, hi1 = _hi1;

            for (int i = 0, n = frames * 2; i < n; i += 2)
            {
                float xl = buf[i], xr = buf[i + 1];

                // Left input: highboost stays on the left, lowpass crosses right.
                float y0l = a0hi * xl + hi0;
                hi0 = a1hi * xl + b1hi * y0l;
                float y1l = a0lo * xl + lo0;
                lo0 = b1lo * y1l;

                // Right input: lowpass crosses left, highboost stays right.
                float y0r = a0lo * xr + lo1;
                lo1 = b1lo * y0r;
                float y1r = a0hi * xr + hi1;
                hi1 = a1hi * xr + b1hi * y1r;

                buf[i] = y0l + y0r;
                buf[i + 1] = y1l + y1r;
            }

            _lo0 = Flush(lo0); _hi0 = Flush(hi0);
            _lo1 = Flush(lo1); _hi1 = Flush(hi1);
        }

        /// <summary>Denormals in a decaying IIR are a real penalty on the
        /// Atom x5-Z8350 in the perf floor, so history is flushed to zero
        /// rather than allowed to drift into the denormal range. A non-finite
        /// history resets to zero too: one NaN sample latched all four, and
        /// SetParams keeps them for an unchanged level, so the audio stayed
        /// silent after the bad value was corrected.</summary>
        private static float Flush(float v) => !float.IsFinite(v) || Math.Abs(v) < 1e-20f ? 0f : v;
    }
}
