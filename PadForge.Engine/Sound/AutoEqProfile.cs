using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PadForge.Engine.Sound
{
    /// <summary>Reads the profiles that AutoEq publishes for thousands of
    /// headphones, and what other programs write in the same format.
    ///
    /// <para>ParametricEQ.txt and FixedBandEQ.txt have lines like
    /// <c>Filter 1: ON PK Fc 105 Hz Gain -3.5 dB Q 0.70</c> behind a
    /// <c>Preamp: -6.0 dB</c>. The filter types map one to one onto the band
    /// types here, which is the whole reason to support the format: it turns a
    /// bank of sliders into something with an answer behind it. GraphicEQ.txt
    /// has one line with the levels of a curve, <c>GraphicEQ: 20 -0.2; 21
    /// -0.3</c>, and <see cref="EqFit"/> finds the bands that sound like
    /// it.</para>
    ///
    /// <para>The format is Equalizer APO's, so a line means what it means there
    /// (filters/BiQuadFilterFactory.cpp, filters/BiQuadFilter.cpp and
    /// filters/GraphicEQFilterFactory.cpp, and the page "Configuration
    /// reference" of its wiki).</para></summary>
    public static class AutoEqProfile
    {
        // With a period or a comma as decimal mark, and with something between the thousands.
        private const string Number = @"([-+]?[\d.,](?:[\d.,\s]*\d)?(?:e[-+]?\d+)?)";

        /// <summary>The level of a curve goes no further, up and down. Nobody
        /// hears more, and a file may say anything.</summary>
        private const double MaxLevelDb = 60;

        private static readonly Regex
            FilterLine = Of(@"^\s*Filter[^:]*:\s*(ON|OFF)\s+(\w+)(.*)"),
            PreampLine = Of($@"^\s*Preamp\s*:\s*{Number}"),
            ChannelLine = Of(@"^\s*Channel\s*:(.*)"),
            CurveLine = Of(@"^\s*GraphicEQ\s*:(.*)"),
            Fc = Of($@"\sFc\s*{Number}\s*H\s*z"),
            Gain = Of($@"\sGain\s*{Number}\s*dB"),
            Q = Of($@"\sQ\s*{Number}"),
            Bandwidth = Of($@"\sBW\s+Oct\s*{Number}"),
            Slope = Of($@"^\s*{Number}\s*dB"),
            Left = Of(@"\b(all|L|1)\b"),
            Thousands = Of(@"^\d+[.,]\d{3}$"),
            Point = Of(@"(?<![\d.])([\d.]+(?:e[-+]?\d+)?)[\s,]+([-+]?[\d.]+(?:e[-+]?\d+)?)");

        private static Regex Of(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Returns the parsed bands and the preamp in dB. Unknown
        /// filter types and malformed lines are skipped rather than throwing:
        /// a pasted profile is user input, and one odd line should not lose
        /// the other twenty. A band over everything there is to hear is left
        /// out like them. Several preamps add up. Where a file has other
        /// filters for each ear, the left one's count, because the bands here
        /// are for all channels.</summary>
        public static (List<EqBand> Bands, float PreampDb) Parse(string text)
        {
            var bands = new List<EqBand>();
            double preamp = 0;
            bool left = true;
            foreach (var line in (text ?? string.Empty).Split('\n'))
            {
                if (ChannelLine.Match(line) is { Success: true } channels) left = Left.IsMatch(channels.Groups[1].Value);
                if (!left) continue;
                if (PreampLine.Match(line) is { Success: true } level) preamp += Value(level) ?? 0;
                else if (FilterLine.Match(line) is { Success: true } filter)
                {
                    if (Band(filter.Groups[2].Value.ToUpperInvariant(), filter.Groups[3].Value) is not { } band) continue;
                    band.Enabled = filter.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase);
                    bands.Add(band);
                }
                else if (CurveLine.Match(line) is { Success: true } graphic && Curve(graphic.Groups[1].Value) is { Count: > 0 } curve)
                {
                    var (fitted, offset) = EqFit.Of(curve);
                    bands.AddRange(fitted);
                    preamp += offset;
                }
            }
            bands.RemoveAll(band => band.IsAbove(EqBand.EditorSampleRate));
            return (bands, (float)preamp);
        }

        private static EqBand Band(string type, string rest)
        {
            EqBandType? kind = type switch
            {
                "PK" or "PEQ" or "MODAL" => EqBandType.Peaking,
                "LSC" or "LS" or "LSQ" => EqBandType.LowShelf,
                "HSC" or "HS" or "HSQ" => EqBandType.HighShelf,
                "HPQ" or "HP" => EqBandType.HighPass,
                "LPQ" or "LP" => EqBandType.LowPass,
                "NO" or "NOTCH" => EqBandType.Notch,
                _ => null,
            };
            double hz = Frequency(rest) ?? 0, gain = Value(Gain.Match(rest)) ?? 0, q = Value(Q.Match(rest)) ?? 0;
            if (kind == null || hz <= 0) return null;
            if (kind is EqBandType.LowShelf or EqBandType.HighShelf)
            {
                // The cookbook's slope S is 1 at 12 dB an octave, and a shelf that names neither a slope nor a Q has 0.9.
                double a = Math.Pow(10, gain / 40), both = a + 1 / a;
                double s = (Value(Slope.Match(rest)) ?? 0) / 12;
                // LS and HS with a slope or a Q name the corner, where the shelf has nearly all of its gain. The others name the middle.
                bool corner = type is "LS" or "HS" && (s > 0 || q > 0);
                if (s <= 0 && q <= 0) s = 0.9;
                if (s > 0) q = 1 / Math.Sqrt(Math.Max(both * (1 / s - 1) + 2, 1 / (EqBand.MaxQ * EqBand.MaxQ)));
                else s = 1 / ((1 / (q * q) - 2) / both + 1);
                if (corner) hz *= Math.Pow(10, (kind == EqBandType.LowShelf ? 1 : -1) * Math.Abs(gain) / 80 / s);
            }
            else if (Value(Bandwidth.Match(rest)) is > 0 and double octaves)
            {
                double w = 2 * Math.PI * Math.Min(hz, EqBand.MaxFrequencyHz()) / EqBand.EditorSampleRate;
                q = 1 / (2 * Math.Sinh(Math.Log(2) / 2 * octaves * w / Math.Sin(w)));
            }
            // Equalizer APO takes 30.
            else if (kind == EqBandType.Notch && q <= 0) q = EqBand.MaxQ;
            return new EqBand { Type = kind.Value, FrequencyHz = (float)hz, GainDb = (float)gain, Q = q > 0 ? (float)q : 0.707f };
        }

        private static double? Frequency(string rest)
        {
            var match = Fc.Match(rest);
            double? hz = Value(match);
            // Room EQ Wizard writes 1,000 Hz for a thousand, and Equalizer APO reads it so. Above all there is to hear it can only have
            // been a decimal mark.
            return hz < 24 && Thousands.IsMatch(match.Groups[1].Value) ? hz * 1000 : hz;
        }

        /// <summary>The number that was found. The last mark in it is the
        /// decimal mark.</summary>
        private static double? Value(Match match)
        {
            string number = string.Concat(match.Groups[1].Value.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
            int mark = number.LastIndexOf('.');
            if (mark > 0) number = number[..mark].Replace(".", string.Empty) + number[mark..];
            // A digit string past float's range parses to infinity.
            return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && float.IsFinite((float)value)
                ? value : null;
        }

        /// <summary>The points of a graphic equalizer, in the order of their
        /// frequencies.</summary>
        private static List<(double Hz, double Db)> Curve(string text)
        {
            // A comma is the decimal mark only where there is no period.
            if (!text.Contains('.')) text = text.Replace(',', '.');
            var curve = new List<(double Hz, double Db)>();
            foreach (Match point in Point.Matches(text))
                if (double.TryParse(point.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz)
                    && double.TryParse(point.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double db)
                    && hz > 0 && double.IsFinite(hz))
                    curve.Add((hz, Math.Clamp(db, -MaxLevelDb, MaxLevelDb)));
            curve.Sort((a, b) => a.Hz.CompareTo(b.Hz));
            return curve;
        }
    }
}
