using System.Xml.Serialization;

namespace PadForge.Engine.Sound
{
    /// <summary>
    /// How somebody wants to hear a sound: an equalizer with its preamp,
    /// crossfeed for headphones, and a limiter behind both. One of them belongs
    /// to one output, since a headphone's curve is wrong for a speaker.
    /// </summary>
    public sealed class SoundShape
    {
        [XmlAttribute] public bool EqEnabled { get; set; }

        /// <summary>The bands as one line of text
        /// (<c>EqBandCodec</c>).</summary>
        [XmlAttribute] public string EqBands { get; set; } = string.Empty;

        public const double MinPreampDb = -30;
        public const double MaxPreampDb = 12;

        /// <summary>In dB, before the equalizer.</summary>
        [XmlAttribute] public double EqPreampDb { get; set; }

        /// <summary>0 is off, 1 to 3 crossfeed, 4 to 6 easy crossfeed, 7 Jan
        /// Meier, 8 the default of bs2b, 9 the two values below.</summary>
        [XmlAttribute] public int CrossfeedLevel { get; set; }

        public const int DefaultCrossfeedCutHz = 700;
        public const double DefaultCrossfeedFeedDb = 4.5;

        [XmlAttribute] public int CrossfeedCutHz { get; set; } = DefaultCrossfeedCutHz;

        [XmlAttribute] public double CrossfeedFeedDb { get; set; } = DefaultCrossfeedFeedDb;

        [XmlAttribute] public bool LimiterEnabled { get; set; } = true;

        public const int MinLimiterCeiling = 5;
        public const int DefaultLimiterCeiling = 98;

        /// <summary>In percent of full scale.</summary>
        [XmlAttribute] public int LimiterCeiling { get; set; } = DefaultLimiterCeiling;
    }
}
