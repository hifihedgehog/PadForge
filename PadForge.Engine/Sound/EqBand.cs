using System;

namespace PadForge.Engine.Sound
{
    /// <summary>What a band of the equalizer does. The types are the ones
    /// AutoEq writes, and the ones Equalizer APO knows beside them.</summary>
    public enum EqBandType
    {
        Peaking = 0,
        LowShelf = 1,
        HighShelf = 2,
        HighPass = 3,
        LowPass = 4,
        Notch = 5,
    }

    /// <summary>One band of a parametric equalizer.</summary>
    public sealed class EqBand
    {
        // What a filter honors. An editor clamps to the same values, so that
        // it never shows a number the sound does not have.
        public const float MinFrequencyHz = 10f;
        public const float MinQ = 0.05f;
        public const float MaxQ = 20f;

        /// <summary>Up and down, in dB.</summary>
        public const float MaxGainDb = 30f;

        /// <summary>The highest band frequency as a fraction of the sample
        /// rate. At half the rate and above there is no filter: the cookbook's
        /// math throws or gives nonsense there.</summary>
        public const float MaxFreqFraction = 0.45f;

        public static float MaxFrequencyHz(int sampleRate) => sampleRate * MaxFreqFraction;

        /// <summary>The rate bands are edited and drawn at, whatever the sound
        /// has. The sound of a controller has it always, and a PC's speaker
        /// almost always.
        ///
        /// <para>Here rather than repeated at each consumer: the editor's
        /// clamp and the curve control's response have to agree on it, and two
        /// of them getting their own copy is how the clamp drifted apart in
        /// the first place.</para></summary>
        public const int EditorSampleRate = 48000;

        /// <summary>The ceiling at the rate bands are edited at.</summary>
        public static float MaxFrequencyHz() => MaxFrequencyHz(EditorSampleRate);

        public bool Enabled = true;
        public EqBandType Type = EqBandType.Peaking;
        public float FrequencyHz = 1000f;
        public float GainDb;
        public float Q = 0.707f;

        /// <summary>Whether the type has a gain. The pass and notch types
        /// ignore it.</summary>
        public static bool HasGain(EqBandType type) => type is EqBandType.Peaking or EqBandType.LowShelf or EqBandType.HighShelf;

        /// <summary>Whether it lies over everything that a sound of that rate
        /// has, and changes nothing in it. At half the rate and above, only a low
        /// shelf and a high pass change what is below them.</summary>
        public bool IsAbove(int sampleRate) => FrequencyHz >= sampleRate / 2f && Type is not (EqBandType.LowShelf or EqBandType.HighPass);
    }
}
