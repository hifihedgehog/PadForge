using System;
using System.Collections.Generic;
using System.Text;

namespace PadForge.Engine.Data
{
    /// <summary>One layer's gyro activation: the buttons that turn the gyro
    /// on and how. <see cref="Mode"/> is "Hold" (on while held), "Release"
    /// (on while not held) or "Toggle" (flips on each press). With
    /// <see cref="All"/> every button must be held, else any one. A layer
    /// with no buttons keeps the gyro on.</summary>
    public sealed class GyroActivationEntry
    {
        public string Mode = "Hold";
        public bool All;
        public string[] Buttons = Array.Empty<string>();
    }

    /// <summary>The text form of <see cref="PadSetting.GyroActivation"/>:
    /// "layer=Mode,Any|All,button|button" entries joined by ";". The engaged
    /// layer's entry applies, else Base's, else none. Buttons are
    /// device-free descriptors, held on any device of the slot.</summary>
    public static class GyroActivation
    {
        /// <summary>The entries by layer mask, or null for empty text.
        /// Malformed entries are skipped.</summary>
        public static Dictionary<string, GyroActivationEntry> Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var map = new Dictionary<string, GyroActivationEntry>(StringComparer.Ordinal);
            foreach (string entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string[] parts = entry.Substring(eq + 1).Split(',');
                if (parts.Length < 3) continue;
                map[entry.Substring(0, eq)] = new GyroActivationEntry
                {
                    Mode = parts[0] is "Release" or "Toggle" ? parts[0] : "Hold",
                    All = parts[1] == "All",
                    // A descriptor holds no comma, but rejoin the tail so a
                    // stray one cannot drop the buttons after it.
                    Buttons = string.Join(",", parts, 2, parts.Length - 2)
                        .Split('|', StringSplitOptions.RemoveEmptyEntries),
                };
            }
            return map.Count == 0 ? null : map;
        }

        /// <summary>The text for <paramref name="entries"/>, in the order
        /// given. Null or empty gives "".</summary>
        public static string Encode(IEnumerable<KeyValuePair<string, GyroActivationEntry>> entries)
        {
            if (entries == null) return "";
            var sb = new StringBuilder();
            foreach (var kv in entries)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(kv.Key).Append('=')
                  .Append(kv.Value.Mode is "Release" or "Toggle" ? kv.Value.Mode : "Hold").Append(',')
                  .Append(kv.Value.All ? "All" : "Any").Append(',')
                  .Append(string.Join("|", kv.Value.Buttons ?? Array.Empty<string>()));
            }
            return sb.ToString();
        }

        /// <summary>The text with layer <paramref name="oldMask"/>'s entry
        /// keyed <paramref name="newMask"/> in its place, for a renamed
        /// layer. Every other entry keeps its text and order. Unchanged when
        /// either mask is Base or empty, when the new mask cannot be a key
        /// (it holds ";" or "="), when no entry is keyed by the old mask, or
        /// when one is already keyed by the new mask.</summary>
        public static string RenameLayer(string text, string oldMask, string newMask)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(oldMask) || string.IsNullOrEmpty(newMask)
                || oldMask == "Base" || newMask == "Base"
                || string.Equals(oldMask, newMask, StringComparison.Ordinal)
                || newMask.IndexOfAny(KeyBreakers) >= 0)
                return text;
            string[] entries = text.Split(';');
            bool found = false;
            foreach (string entry in entries)
            {
                string key = KeyOf(entry);
                if (string.Equals(key, newMask, StringComparison.Ordinal)) return text;
                if (string.Equals(key, oldMask, StringComparison.Ordinal)) found = true;
            }
            if (!found) return text;
            for (int i = 0; i < entries.Length; i++)
                if (string.Equals(KeyOf(entries[i]), oldMask, StringComparison.Ordinal))
                    entries[i] = newMask + entries[i].Substring(oldMask.Length);
            return string.Join(";", entries);
        }

        /// <summary>The text without layer <paramref name="mask"/>'s entry,
        /// for a deleted layer. Every other entry keeps its text and order.
        /// Base's entry is never removed.</summary>
        public static string RemoveLayer(string text, string mask)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(mask) || mask == "Base") return text;
            string[] entries = text.Split(';');
            var kept = new List<string>(entries.Length);
            foreach (string entry in entries)
                if (!string.Equals(KeyOf(entry), mask, StringComparison.Ordinal)) kept.Add(entry);
            return kept.Count == entries.Length ? text : string.Join(";", kept);
        }

        private static readonly char[] KeyBreakers = { ';', '=' };

        /// <summary>An entry's layer mask, as <see cref="Parse"/> reads it:
        /// the text before the first "=", or null when there is none.</summary>
        private static string KeyOf(string entry)
        {
            int eq = entry.IndexOf('=');
            return eq <= 0 ? null : entry.Substring(0, eq);
        }
    }
}
