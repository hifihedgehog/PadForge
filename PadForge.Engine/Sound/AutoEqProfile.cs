using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PadForge.Engine.Sound
{
    /// <summary>Parses AutoEq's published parametric format into bands.
    ///
    /// <para>AutoEq ships settings for thousands of headphones as lines like
    /// <c>Filter 1: ON PK Fc 105 Hz Gain -3.5 dB Q 0.70</c>, plus an optional
    /// <c>Preamp: -6.0 dB</c>. The filter types map one to one onto the band
    /// types here, which is the whole reason to support the format: it turns a
    /// bank of sliders into something with an answer behind it.</para></summary>
    public static class AutoEqProfile
    {
        private static readonly Regex FilterLine = new(
            @"^\s*Filter\s+\d+\s*:\s*(ON|OFF)\s+(\w+)\s+Fc\s+([-\d.]+)\s*Hz(?:\s+Gain\s+([-\d.]+)\s*dB)?(?:\s+Q\s+([-\d.]+))?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PreampLine = new(
            @"^\s*Preamp\s*:\s*([-\d.]+)\s*dB", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Returns the parsed bands and the preamp in dB. Unknown
        /// filter types and malformed lines are skipped rather than throwing:
        /// a pasted profile is user input, and one odd line should not lose
        /// the other twenty.</summary>
        public static (List<EqBand> Bands, float PreampDb) Parse(string text)
        {
            var bands = new List<EqBand>();
            float preamp = 0f;
            if (string.IsNullOrWhiteSpace(text)) return (bands, preamp);

            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                var pm = PreampLine.Match(line);
                if (pm.Success
                    && float.TryParse(pm.Groups[1].Value, NumberStyles.Float,
                                      CultureInfo.InvariantCulture, out float pre)
                    && float.IsFinite(pre))
                {
                    preamp = pre;
                    continue;
                }

                var m = FilterLine.Match(line);
                if (!m.Success) continue;

                var type = MapType(m.Groups[2].Value);
                if (type == null) continue;

                if (!float.TryParse(m.Groups[3].Value, NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out float fc)
                    || !float.IsFinite(fc)) continue;

                float gain = 0f;
                if (m.Groups[4].Success)
                    float.TryParse(m.Groups[4].Value, NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out gain);

                float q = 0.707f;
                if (m.Groups[5].Success)
                    float.TryParse(m.Groups[5].Value, NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out q);
                // A digit string past float's range parses to infinity.
                if (!float.IsFinite(gain)) gain = 0f;
                if (!float.IsFinite(q)) q = 0.707f;

                bands.Add(new EqBand
                {
                    Enabled = string.Equals(m.Groups[1].Value, "ON", StringComparison.OrdinalIgnoreCase),
                    Type = type.Value,
                    FrequencyHz = fc,
                    GainDb = gain,
                    Q = q <= 0f ? 0.707f : q,
                });
            }
            return (bands, preamp);
        }

        /// <summary>AutoEq's type tokens. PK, LSC and HSC cover essentially
        /// every published profile; the rest are accepted because the format
        /// permits them.</summary>
        private static EqBandType? MapType(string tok) => tok.ToUpperInvariant() switch
        {
            "PK" or "PEQ" or "MODAL" => EqBandType.Peaking,
            "LSC" or "LS" or "LSQ" => EqBandType.LowShelf,
            "HSC" or "HS" or "HSQ" => EqBandType.HighShelf,
            "HPQ" or "HP" => EqBandType.HighPass,
            "LPQ" or "LP" => EqBandType.LowPass,
            "NO" or "NOTCH" => EqBandType.Notch,
            _ => null,
        };
    }
}
