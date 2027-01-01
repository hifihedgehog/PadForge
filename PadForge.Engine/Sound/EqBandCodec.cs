using System;
using System.Collections.Generic;
using System.Globalization;

namespace PadForge.Engine.Sound
{
    /// <summary>Compact text encoding for a band list, so the whole EQ round
    /// trips through one XML attribute alongside every other per-device audio
    /// setting rather than needing its own element shape.
    ///
    /// <para><c>PK:1050:-3.5:1.20:1|LSC:105:5.5:0.70:1</c>, one band per pipe,
    /// fields type, frequency, gain, Q, enabled. Invariant culture throughout,
    /// because a decimal comma would collide with nothing here but would still
    /// make a config unportable between machines.</para></summary>
    public static class EqBandCodec
    {
        private static readonly (EqBandType T, string Tok)[] Toks =
        {
            (EqBandType.Peaking, "PK"), (EqBandType.LowShelf, "LSC"), (EqBandType.HighShelf, "HSC"),
            (EqBandType.HighPass, "HP"), (EqBandType.LowPass, "LP"), (EqBandType.Notch, "NO"),
        };

        public static string Encode(IReadOnlyList<EqBand> bands)
        {
            if (bands == null || bands.Count == 0) return string.Empty;
            var sb = new System.Text.StringBuilder();
            foreach (var b in bands)
            {
                if (b == null) continue;
                if (sb.Length > 0) sb.Append('|');
                sb.Append(Tok(b.Type)).Append(':')
                  .Append(b.FrequencyHz.ToString("0.##", CultureInfo.InvariantCulture)).Append(':')
                  .Append(b.GainDb.ToString("0.##", CultureInfo.InvariantCulture)).Append(':')
                  .Append(b.Q.ToString("0.###", CultureInfo.InvariantCulture)).Append(':')
                  .Append(b.Enabled ? '1' : '0');
            }
            return sb.ToString();
        }

        public static List<EqBand> Decode(string s)
        {
            var list = new List<EqBand>();
            if (string.IsNullOrWhiteSpace(s)) return list;
            foreach (var part in s.Split('|'))
            {
                var f = part.Split(':');
                if (f.Length < 4) continue;
                var t = Type(f[0]);
                if (t == null) continue;
                if (!float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float fc)
                    || !float.IsFinite(fc)) continue;
                float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float g);
                float.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float q);
                // A stored NaN would reach the filter coefficients.
                if (!float.IsFinite(g)) g = 0f;
                if (!float.IsFinite(q)) q = 0f;
                list.Add(new EqBand
                {
                    Type = t.Value,
                    FrequencyHz = fc,
                    GainDb = g,
                    Q = q <= 0f ? 0.707f : q,
                    Enabled = f.Length < 5 || f[4] != "0",
                });
            }
            return list;
        }

        private static string Tok(EqBandType t)
        {
            foreach (var (tt, tok) in Toks) if (tt == t) return tok;
            return "PK";
        }

        private static EqBandType? Type(string tok)
        {
            foreach (var (tt, tk) in Toks)
                if (string.Equals(tk, tok, StringComparison.OrdinalIgnoreCase)) return tt;
            return null;
        }
    }
}
