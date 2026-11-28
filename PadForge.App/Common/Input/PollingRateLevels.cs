using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using PadForge.Resources.Strings;

namespace PadForge.Common.Input
{
    /// <summary>The polling rate's levels: each a name for one rate, slowest
    /// first, and the rule that picks one for a PC from what a pass costs
    /// there. A level is only a rate. The setting stays the rate, and a rate
    /// no level holds is a custom rate.</summary>
    internal static class PollingRateLevels
    {
        /// <summary>The levels' rates, slowest first.</summary>
        internal static readonly int[] Rates = { 125, 250, 500, 1000, 2000, 4000, 8000, 10000 };

        /// <summary>The string keys of the levels' names, in the order of
        /// <see cref="Rates"/>.</summary>
        private static readonly string[] s_nameKeys =
        {
            nameof(Strings.Settings_PollingLevel_PowerSaver),
            nameof(Strings.Settings_PollingLevel_Light),
            nameof(Strings.Settings_PollingLevel_Balanced),
            nameof(Strings.Settings_PollingLevel_Responsive),
            nameof(Strings.Settings_PollingLevel_Fast),
            nameof(Strings.Settings_PollingLevel_Faster),
            nameof(Strings.Settings_PollingLevel_Fastest),
            nameof(Strings.Settings_PollingLevel_Maximum),
        };

        /// <summary>The level of a rate, or -1 for a rate no level holds.</summary>
        internal static int IndexOf(int hz) => Array.IndexOf(Rates, hz);

        /// <summary>Whether a level holds the rate.</summary>
        internal static bool IsLevel(int hz) => IndexOf(hz) >= 0;

        /// <summary>A level's name in the interface language, or null for a
        /// rate no level holds.</summary>
        internal static string Name(int hz)
        {
            int at = IndexOf(hz);
            return at < 0 ? null : Strings.Get(s_nameKeys[at]);
        }

        /// <summary>A rate as a person reads it, with the culture's group
        /// separator: "10,000".</summary>
        internal static string HzText(int hz, CultureInfo culture) => hz.ToString("N0", culture);

        /// <summary>The time between two passes at a rate in milliseconds,
        /// as a person reads it: two decimals at most from 1 ms up, three
        /// significant digits below, and no trailing zero. 60 Hz is 16.67,
        /// 1500 Hz is 0.667 and 125 Hz is 8.</summary>
        internal static string MsText(int hz, CultureInfo culture)
        {
            double ms = 1000.0 / Math.Max(1, hz);
            // Every rate is at least 60 and at most 10000, so below 1 ms the
            // interval is at least 0.1, where three decimals are three
            // significant digits.
            return ms.ToString(ms >= 1 ? "0.##" : "0.###", culture);
        }

        /// <summary>The fastest level a pick may land on: Responsive.</summary>
        internal const int PickCapHz = 1000;

        /// <summary>The most of the whole processor a picked level may cost
        /// PadForge's poll thread, in percent.</summary>
        internal const double PickBudgetPercent = 0.5;

        /// <summary>The share of the whole processor, in percent, that a
        /// rate costs when one pass with its wake costs
        /// <paramref name="passMicroseconds"/> on a PC of
        /// <paramref name="processors"/> logical processors: the share of all
        /// logical processors together that passes of that cost take at that
        /// rate.</summary>
        internal static double SharePercent(int hz, double passMicroseconds, int processors)
            => hz * passMicroseconds / 1e6 / Math.Max(1, processors) * 100;

        /// <summary>Whether a rate's share stays at or under
        /// <paramref name="budgetPercent"/>. The comparison is done on whole
        /// products, so a share that lands on the budget exactly counts as
        /// within it.</summary>
        internal static bool Fits(int hz, double passMicroseconds, int processors, double budgetPercent = PickBudgetPercent)
            // hz * us / 1e6 / cpus * 100 <= budget, without the divisions.
            => hz * passMicroseconds * 100 <= budgetPercent * Math.Max(1, processors) * 1e6;

        /// <summary>The level picked for a PC: the fastest at or under
        /// <paramref name="capHz"/> whose share stays at or under
        /// <paramref name="budgetPercent"/> (<see cref="Fits"/>), and the
        /// slowest level when none does.</summary>
        internal static int Pick(double passMicroseconds, int processors,
            double budgetPercent = PickBudgetPercent, int capHz = PickCapHz)
        {
            int best = Rates[0];
            foreach (int hz in Rates)
            {
                if (hz <= capHz && Fits(hz, passMicroseconds, processors, budgetPercent))
                    best = hz;
            }
            return best;
        }

        /// <summary>The pick a settings file holds, or null for a file with
        /// none (one saved before picks, or a field out of its range): a
        /// level's rate, a cost above 0, at least one processor and a day.
        /// The processor's name may be missing.</summary>
        internal static PollingRatePick ReadPick(int hz, double passMicroseconds, int processors, string date, bool automatic, string processor)
        {
            if (!IsLevel(hz) || !(passMicroseconds > 0) || double.IsInfinity(passMicroseconds) || processors <= 0
                || !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
                return null;
            return new PollingRatePick(hz, passMicroseconds, processors, day, automatic, processor);
        }

        /// <summary>This PC's processor as Windows names it (processor 0's
        /// ProcessorNameString, "AMD Ryzen 9 7950X 16-Core Processor"), or
        /// empty where it does not say. It names the processor's model, never
        /// a user or the machine. Read once.</summary>
        internal static string ThisProcessor => s_thisProcessor ??= ReadProcessor();

        private static string s_thisProcessor;

        private static string ReadProcessor()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? string.Empty;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                return string.Empty;
            }
        }

        /// <summary>Whether a pick was made on a PC of
        /// <paramref name="processors"/> logical processors of the model
        /// <paramref name="processor"/>: a settings file copied with the
        /// PadForge folder to another PC holds the first PC's pick. A pick
        /// that names no processor is another PC's wherever Windows names
        /// this one's.</summary>
        internal static bool MadeOn(PollingRatePick pick, int processors, string processor)
            => pick.Processors == processors
                && string.Equals(pick.Processor ?? string.Empty, processor ?? string.Empty, StringComparison.Ordinal);

        /// <summary>Whether a pick was made on this PC (<see cref="MadeOn"/>).</summary>
        internal static bool MadeHere(PollingRatePick pick) => MadeOn(pick, Environment.ProcessorCount, ThisProcessor);

        /// <summary>A level as the note names it: "Balanced, 500 Hz (2 ms)".</summary>
        internal static string LevelLabel(int hz, CultureInfo culture)
            => string.Format(culture, Strings.Instance.Settings_PollingLevelLabel_Format,
                Name(hz) ?? HzText(hz, culture), HzText(hz, culture), Strings.Instance.Common_Hz,
                MsText(hz, culture), Strings.Instance.Common_Ms);

        /// <summary>The entries of a Polling Rate list, in the interface
        /// language: with <paramref name="withGlobal"/> a profile's "use the
        /// global rate" first and a line, then every level slowest first,
        /// the one at <paramref name="pickedHz"/> tagged as picked for this
        /// PC, a line, and Custom Rate.</summary>
        internal static PollingRateChoice[] Choices(int pickedHz, bool withGlobal)
        {
            var culture = CultureInfo.CurrentCulture;
            var s = Strings.Instance;
            var list = new List<PollingRateChoice>(Rates.Length + 4);
            if (withGlobal)
            {
                list.Add(new PollingRateChoice { IsGlobal = true, Name = s.ProfileDialog_PollingDefault });
                list.Add(new PollingRateChoice { IsSeparator = true });
            }
            foreach (int hz in Rates)
                list.Add(new PollingRateChoice
                {
                    Hz = hz,
                    Name = Name(hz),
                    HzText = HzText(hz, culture) + " " + s.Common_Hz,
                    MsText = MsText(hz, culture) + " " + s.Common_Ms,
                    Tag = hz == pickedHz ? s.Settings_PollingPickedTag : null,
                });
            list.Add(new PollingRateChoice { IsSeparator = true });
            list.Add(new PollingRateChoice { IsCustom = true, Name = s.Settings_PollingRateCustom });
            return list.ToArray();
        }

        /// <summary>The entry a closed list steps to from
        /// <paramref name="from"/> (-1 for none) in
        /// <paramref name="direction"/> (+1 or -1), over the lines between
        /// groups, or -1 where none is left that way.</summary>
        internal static int Step(IReadOnlyList<PollingRateChoice> entries, int from, int direction)
        {
            for (int i = from + direction; i >= 0 && i < entries.Count; i += direction)
                if (!entries[i].IsSeparator) return i;
            return -1;
        }

        /// <summary>Words a list's entries again in place, for a new pick
        /// or a new interface language: the entries stay the same objects,
        /// so a box bound to one of them keeps showing it. A list made by
        /// <see cref="Choices"/> with the same <paramref name="withGlobal"/>.</summary>
        internal static void Reword(IReadOnlyList<PollingRateChoice> choices, int pickedHz, bool withGlobal)
        {
            var fresh = Choices(pickedHz, withGlobal);
            for (int i = 0; i < choices.Count && i < fresh.Length; i++)
                choices[i].TakeWords(fresh[i]);
        }

        /// <summary>The fastest level How It Was Picked lists.</summary>
        internal const int HowRowsUpToHz = 4000;

        /// <summary>How a pick was made, in words: the passes timed, what
        /// one cost, the processors, and the rule. Where even the slowest
        /// level does not fit, which Pick then gives, one more sentence says
        /// so.</summary>
        internal static string HowText(PollingRatePick pick, CultureInfo culture)
        {
            string how = string.Format(culture, Strings.CountFormat(nameof(Strings.Settings_PollingPickHow_Format), pick.Processors),
                pick.Processors,
                InputManager.RatePickPasses.ToString("N0", culture),
                pick.PassMicroseconds.ToString("0.#", culture),
                Name(PickCapHz),
                (PickBudgetPercent / 100).ToString("P1", culture));
            return pick.Hz == Rates[0] && !Fits(Rates[0], pick.PassMicroseconds, pick.Processors)
                ? how + " " + Strings.Instance.Settings_PollingPickNoneFits
                : how;
        }

        /// <summary>How It Was Picked's table: each level up to
        /// <see cref="HowRowsUpToHz"/>, its rate, and the share of all logical
        /// processors together that the measured passes take at it.</summary>
        internal static PollingPickRow[] HowRows(PollingRatePick pick, CultureInfo culture)
        {
            var rows = new List<PollingPickRow>();
            foreach (int hz in Rates)
            {
                if (hz > HowRowsUpToHz) break;
                rows.Add(new PollingPickRow
                {
                    Name = Name(hz),
                    HzText = HzText(hz, culture) + " " + Strings.Instance.Common_Hz,
                    ShareText = FormatShare(SharePercent(hz, pick.PassMicroseconds, pick.Processors), culture),
                    IsPicked = hz == pick.Hz,
                });
            }
            return rows.ToArray();
        }

        /// <summary>A share in percent as the table writes it, to two
        /// decimals with a half going up: 0.775 reads 0.78%. The share is
        /// first held to nine decimals, so a product that lands a hair
        /// under a half in binary still goes up.</summary>
        internal static string FormatShare(double percent, CultureInfo culture)
            => (Math.Round(Math.Round(percent, 9), 2, MidpointRounding.AwayFromZero) / 100).ToString("P2", culture);
    }

    /// <summary>A pick saved beside the rate: the rate picked, what one
    /// pass with its wake cost, the PC's logical processors, the day,
    /// whether PadForge made it on its own for a PC that owed one or Pick
    /// Again did, and the
    /// processor's model (<see cref="PollingRateLevels.ThisProcessor"/>),
    /// which with the processors tells the PC it was made on.</summary>
    internal sealed record PollingRatePick(int Hz, double PassMicroseconds, int Processors, DateTime Date, bool Automatic, string Processor = null);

    /// <summary>One entry of a Polling Rate list (PollingRateLevels.Choices):
    /// a level with its rate and interval, a line between groups, Custom
    /// Rate, or a profile's "use the global rate". Its words change in place
    /// (<see cref="PollingRateLevels.Reword"/>), so a list that is worded
    /// again keeps its entries and the box keeps the one it shows.</summary>
    public sealed class PollingRateChoice : INotifyPropertyChanged
    {
        /// <summary>The level's rate, 0 for every other entry.</summary>
        public int Hz { get; init; }
        public string Name { get => _name; init => _name = value; }
        /// <summary>"500 Hz", or null.</summary>
        public string HzText { get => _hzText; init => _hzText = value; }
        /// <summary>"2 ms", or null.</summary>
        public string MsText { get => _msText; init => _msText = value; }
        /// <summary>"Picked for this PC" on the picked level, or null.</summary>
        public string Tag { get => _tag; init => _tag = value; }
        public bool IsSeparator { get; init; }
        public bool IsCustom { get; init; }
        public bool IsGlobal { get; init; }

        private string _name, _hzText, _msText, _tag;

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Takes the words of <paramref name="from"/>, the same
        /// entry of a list made again, and says which changed.</summary>
        internal void TakeWords(PollingRateChoice from)
        {
            Set(ref _name, from.Name, nameof(Name));
            Set(ref _hzText, from.HzText, nameof(HzText));
            Set(ref _msText, from.MsText, nameof(MsText));
            Set(ref _tag, from.Tag, nameof(Tag));
        }

        private void Set(ref string field, string value, string name)
        {
            if (string.Equals(field, value, StringComparison.Ordinal)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public override string ToString() => Name ?? string.Empty;
    }

    /// <summary>One line of How It Was Picked's table.</summary>
    public sealed class PollingPickRow
    {
        public string Name { get; init; }
        public string HzText { get; init; }
        /// <summary>The share of all logical processors together that the
        /// measured passes take at the row's rate: "0.78%".</summary>
        public string ShareText { get; init; }
        public bool IsPicked { get; init; }
    }
}
