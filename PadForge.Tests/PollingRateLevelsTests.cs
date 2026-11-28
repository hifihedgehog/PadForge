using System.Globalization;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Resources.Strings;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The polling rate's levels, the time between two passes as a
    /// person reads it, and the rule that picks a level for a PC.</summary>
    public class PollingRateLevelsTests
    {
        private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

        [Fact]
        public void TheLevelsAreTheEightRatesSlowestFirst()
        {
            Assert.Equal(new[] { 125, 250, 500, 1000, 2000, 4000, 8000, 10000 }, PollingRateLevels.Rates);
            Assert.All(PollingRateLevels.Rates, hz => Assert.InRange(hz, InputManager.MinPollingRateHz, InputManager.MaxPollingRateHz));
            Assert.Contains(InputManager.DefaultPollingRateHz, PollingRateLevels.Rates);
        }

        [Fact]
        public void EachLevelHasItsName()
        {
            Assert.Equal(new[] { "Power saver", "Light", "Balanced", "Responsive", "Fast", "Faster", "Fastest", "Maximum" },
                PollingRateLevels.Rates.Select(hz => Strings.Get(KeyOf(hz))));
            Assert.Equal(Strings.Instance.Settings_PollingLevel_PowerSaver, PollingRateLevels.Name(125));
            Assert.Equal(Strings.Instance.Settings_PollingLevel_Balanced, PollingRateLevels.Name(500));
            Assert.Equal(Strings.Instance.Settings_PollingLevel_Responsive, PollingRateLevels.Name(1000));
            Assert.Equal(Strings.Instance.Settings_PollingLevel_Maximum, PollingRateLevels.Name(10000));
            Assert.Null(PollingRateLevels.Name(1500));
        }

        private static string KeyOf(int hz) => hz switch
        {
            125 => "Settings_PollingLevel_PowerSaver",
            250 => "Settings_PollingLevel_Light",
            500 => "Settings_PollingLevel_Balanced",
            1000 => "Settings_PollingLevel_Responsive",
            2000 => "Settings_PollingLevel_Fast",
            4000 => "Settings_PollingLevel_Faster",
            8000 => "Settings_PollingLevel_Fastest",
            _ => "Settings_PollingLevel_Maximum",
        };

        [Theory]
        [InlineData(125, "8")]
        [InlineData(250, "4")]
        [InlineData(500, "2")]
        [InlineData(1000, "1")]
        [InlineData(2000, "0.5")]
        [InlineData(4000, "0.25")]
        [InlineData(8000, "0.125")]
        [InlineData(10000, "0.1")]
        [InlineData(60, "16.67")]
        [InlineData(1500, "0.667")]
        [InlineData(999, "1")]
        [InlineData(333, "3")]
        [InlineData(700, "1.43")]
        [InlineData(9999, "0.1")]
        public void TheMillisecondsReadAsTheMockupWritesThem(int hz, string expected)
            => Assert.Equal(expected, PollingRateLevels.MsText(hz, En));

        [Fact]
        public void TheNumbersTakeTheCulturesForm()
        {
            Assert.Equal("0,667", PollingRateLevels.MsText(1500, CultureInfo.GetCultureInfo("de-DE")));
            Assert.Equal("10,000", PollingRateLevels.HzText(10000, En));
            Assert.Equal("1,500", PollingRateLevels.HzText(1500, En));
            Assert.Equal("125", PollingRateLevels.HzText(125, En));
        }

        [Theory]
        [InlineData(125, 0)]
        [InlineData(1000, 3)]
        [InlineData(10000, 7)]
        [InlineData(1500, -1)]
        [InlineData(60, -1)]
        [InlineData(1001, -1)]
        public void ARateFindsItsLevelAndOnlyItsOwn(int hz, int index)
        {
            Assert.Equal(index, PollingRateLevels.IndexOf(hz));
            Assert.Equal(index >= 0, PollingRateLevels.IsLevel(hz));
            if (index >= 0) Assert.Equal(hz, PollingRateLevels.Rates[index]);
        }

        // ── The pick ──

        [Fact]
        public void TheMockupsExamplePcPicksBalanced()
        {
            // 4 logical processors, 31 microseconds a pass: 500 Hz is 0.39%,
            // 1000 Hz is 0.78%.
            Assert.Equal(500, PollingRateLevels.Pick(31, 4));
            Assert.Equal(0.775, PollingRateLevels.SharePercent(1000, 31, 4), 10);
        }

        [Theory]
        // 20 us on 4 processors costs exactly 0.5% at 1000 Hz: at the budget
        // counts as within it.
        [InlineData(20, 4, 1000)]
        [InlineData(20.0001, 4, 500)]
        // 40 us on 4 is exactly 0.5% at 500 Hz.
        [InlineData(40, 4, 500)]
        [InlineData(40.0001, 4, 250)]
        // Cheap passes stop at the cap, Responsive.
        [InlineData(0.5, 32, 1000)]
        [InlineData(1, 1, 1000)]
        // Nothing fits: the slowest level.
        [InlineData(1000, 1, 125)]
        // 160 us on 4 is exactly 0.5% at 125 Hz.
        [InlineData(160, 4, 125)]
        // A processor count of 0 reads as one.
        [InlineData(5, 0, 1000)]
        [InlineData(10, 0, 500)]
        public void TheFastestLevelUpToResponsiveWithinHalfAPercentIsPicked(double us, int cpus, int expected)
            => Assert.Equal(expected, PollingRateLevels.Pick(us, cpus));

        [Fact]
        public void TheBudgetAndTheCapAreTheRulesOwn()
        {
            Assert.Equal(1000, PollingRateLevels.PickCapHz);
            Assert.Equal(0.5, PollingRateLevels.PickBudgetPercent);
            // Another cap and budget move the pick.
            Assert.Equal(4000, PollingRateLevels.Pick(1, 8, budgetPercent: 0.5, capHz: 4000));
            Assert.Equal(10000, PollingRateLevels.Pick(1, 8, budgetPercent: 0.5, capHz: 10000));
            Assert.Equal(2000, PollingRateLevels.Pick(20, 4, budgetPercent: 1.0, capHz: 10000));
            Assert.Equal(125, PollingRateLevels.Pick(20, 4, budgetPercent: 0.5, capHz: 125));
        }
    }
}
