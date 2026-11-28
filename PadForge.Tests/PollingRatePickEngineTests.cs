using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The engine side of the polling rate's pick: the loop holds
    /// 1000 Hz and stays awake while it times its own passes, the cost of
    /// one is the poll thread's cycles over the timed passes, and the first
    /// launch measures only when the settings file holds no saved rate.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class PollingRatePickEngineTests
    {
        [Theory]
        [InlineData(62_000_000UL, 1e9, 2000, 31.0)]
        [InlineData(3_000_000UL, 3e9, 1000, 1.0)]
        [InlineData(62_000_000UL, 0, 2000, 0)]      // the PC does not say its speed
        [InlineData(62_000_000UL, 1e9, 0, 0)]       // nothing counted
        public void APassCostsTheCyclesOverThePasses(ulong cycles, double cyclesPerSecond, int passes, double expected)
            => Assert.Equal(expected, InputManager.PassMicroseconds(cycles, cyclesPerSecond, passes), 9);

        [Fact]
        public async Task AMeasurementHoldsTheRateUntilItsPassesAreCounted()
        {
            using var engine = new InputManager();
            engine.PollingRateHz = 4000;
            Assert.False(engine.RatePickHolds);
            Assert.Equal(4000, engine.PassRateHz());

            Task<InputManager.RatePickMeasure> measure = engine.MeasurePass();
            Assert.True(engine.RatePickHolds);
            Assert.Equal(InputManager.RatePickHz, engine.PassRateHz());
            // A second ask answers with the same measurement.
            Assert.Same(measure, engine.MeasurePass());

            // The warm-up, then all but the last timed pass.
            for (int i = 0; i < InputManager.RatePickWarmupPasses + InputManager.RatePickPasses - 1; i++)
                engine.RatePickPass(passGap: 1);
            Assert.False(measure.IsCompleted);
            Assert.True(engine.RatePickHolds);
            engine.RatePickPass(passGap: 1);
            Assert.True(measure.IsCompleted);
            Assert.False(engine.RatePickHolds);
            // The set rate returns the pass after.
            Assert.Equal(4000, engine.PassRateHz());
            // Eight windows of 250 passes, and the pass costs the median one.
            var taken = await measure;
            Assert.Equal(InputManager.RatePickWindows, taken.WindowMicroseconds.Length);
            Assert.Equal(InputManager.RatePickPasses, InputManager.RatePickWindows * InputManager.RatePickWindowPasses);
            Assert.Equal(InputManager.Median(taken.WindowMicroseconds), taken.PassMicroseconds);
            Assert.InRange(taken.BusyPercent, 0, 100);
        }

        [Theory]
        [InlineData(new[] { 3.0, 1.0, 2.0 }, 2.0)]
        [InlineData(new[] { 4.0, 1.0, 3.0, 2.0 }, 2.5)]
        [InlineData(new[] { 15.0, 15.0, 15.0, 15.0, 15.0, 15.0, 15.0, 60.0 }, 15.0)]
        [InlineData(new[] { 60.0, 60.0, 60.0, 15.0, 15.0, 15.0, 15.0, 15.0 }, 15.0)]
        [InlineData(new double[0], 0)]
        public void APassCostsTheMedianWindow(double[] windows, double expected)
            => Assert.Equal(expected, InputManager.Median(windows));

        /// <summary>The owner's pick ran while a test suite loaded the PC and
        /// saved twice the quiet cost. A window another program slowed does
        /// not decide the level: on a 4-processor PC at 15 us a pass,
        /// Responsive fits the 0.5% budget and one window at 60 us leaves
        /// the pick there, where the mean of the windows would drop it to
        /// Balanced.</summary>
        [Fact]
        public void ALoadedWindowDoesNotDecideTheLevel()
        {
            double[] windows = { 15, 15, 15, 60, 15, 15, 15, 15 };
            Assert.Equal(1000, PollingRateLevels.Pick(InputManager.Median(windows), 4));
            Assert.Equal(500, PollingRateLevels.Pick(windows.Average(), 4));
            // Three loaded windows of eight still leave it.
            double[] three = { 15, 60, 15, 60, 15, 60, 15, 15 };
            Assert.Equal(1000, PollingRateLevels.Pick(InputManager.Median(three), 4));
        }

        [Theory]
        [InlineData(800, 1000, 20.0)]
        [InlineData(0, 1000, 100.0)]
        [InlineData(1000, 1000, 0.0)]
        [InlineData(0, 0, 0.0)]
        public void TheBusyShareIsTheTimeThatWasNotIdle(long idle, long total, double expected)
            => Assert.Equal(expected, InputManager.BusyPercent(idle, total), 9);

        /// <summary>A busy processor is measured again while another
        /// measurement fits in the bound, and the quietest one is kept.</summary>
        [Fact]
        public void ABusyMeasurementIsTakenAgainWithinTheBound()
        {
            Assert.False(InputService.MeasureAgain(InputService.RatePickBusyLimitPercent, 0));
            Assert.True(InputService.MeasureAgain(InputService.RatePickBusyLimitPercent + 1, 0));
            Assert.True(InputService.MeasureAgain(90, InputService.RatePickRetryBoundMs - InputService.RatePickRetryWaitMs));
            Assert.False(InputService.MeasureAgain(90, InputService.RatePickRetryBoundMs - InputService.RatePickRetryWaitMs + 1));

            var none = InputManager.RatePickMeasure.None;
            var busy = new InputManager.RatePickMeasure(72.4, new double[8], 85);
            var quiet = new InputManager.RatePickMeasure(37, new double[8], 6);
            Assert.Equal(busy, InputService.Quieter(none, busy));
            Assert.Equal(quiet, InputService.Quieter(busy, quiet));
            Assert.Equal(quiet, InputService.Quieter(quiet, busy));
        }

        [Fact]
        public void APassAfterARestStartsTheWarmUpAgain()
        {
            using var engine = new InputManager();
            Task<InputManager.RatePickMeasure> measure = engine.MeasurePass();
            for (int i = 0; i < InputManager.RatePickWarmupPasses + InputManager.RatePickPasses - 10; i++)
                engine.RatePickPass(passGap: 1);
            // A rest: the idle branch or a focus suspension ran.
            engine.RatePickPass(passGap: 0);
            for (int i = 0; i < InputManager.RatePickWarmupPasses + InputManager.RatePickPasses - 2; i++)
                engine.RatePickPass(passGap: 1);
            Assert.False(measure.IsCompleted);
            engine.RatePickPass(passGap: 1);
            Assert.True(measure.IsCompleted);
        }

        [Fact]
        public async Task AMeasurementGivenUpAnswersNothingAndLetsTheRateGo()
        {
            using var engine = new InputManager();
            engine.PollingRateHz = 250;
            Task<InputManager.RatePickMeasure> measure = engine.MeasurePass();
            engine.CancelRatePick();
            Assert.True(measure.IsCompleted);
            Assert.Equal(0, (await measure).PassMicroseconds);
            Assert.False(engine.RatePickHolds);
            Assert.Equal(250, engine.PassRateHz());
            // Passes after it count into nothing.
            engine.RatePickPass(passGap: 1);
            Assert.False(engine.RatePickHolds);
        }

        [Fact]
        public void TheLoopTakesItsRateAndCountsItsPassesThroughTheMeasurement()
        {
            string loop = ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "InputManager.cs");
            Assert.Contains("int rateHz = PassRateHz();", loop);
            Assert.DoesNotContain("int rateHz = PollingRateHz;", loop);
            Assert.Matches(@"_pollLoad\.EndPass\(\);\s+RatePickPass\(passGap\);", loop);
            string service = ExtrasPageTests.RepoText("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("bool idle = !s_benchStayAwake && !_inputManager.RatePickHolds && ", service);
            Assert.Contains("if (_inputManager.IsIdle != idle) _inputManager.IsIdle = idle;", service);
            Assert.Matches(@"UpdateIdleState\(\);\s+(//[^\n]*\s+)+StartRatePick\(\);", service);
            Assert.Matches(@"nameof\(SettingsViewModel\.PollingRatePicking\)\)\s+\{\s+RunRatePick\(\);", service);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheEngineStartMeasuresOnlyWhenNoRateIsSaved(bool owed)
        {
            var profiles = SettingsManager.Profiles;
            try
            {
                SettingsManager.Profiles = new List<ProfileData>();
                var vm = new MainViewModel();
                vm.Settings.PollingRatePickOwed = owed;
                using var service = new InputService(vm);
                service.StartRatePick();
                // With no engine running the measurement waits for the next
                // start, still asked for.
                Assert.Equal(owed, vm.Settings.PollingRatePicking);
                Assert.True(vm.Settings.PollingRatePickEngineRuns);
            }
            finally { SettingsManager.Profiles = profiles; }
        }

        [Fact]
        public void AnEngineStopEndsTheMeasurementAndClearsTheAsk()
        {
            var profiles = SettingsManager.Profiles;
            try
            {
                SettingsManager.Profiles = new List<ProfileData>();
                var vm = new MainViewModel();
                using var service = new InputService(vm);
                vm.Settings.PollingRatePickOwed = true;
                service.StartRatePick();
                Assert.True(vm.Settings.PollingRatePicking);
                service.StopRatePick();
                Assert.False(vm.Settings.PollingRatePicking);
                Assert.False(vm.Settings.PollingRatePickEngineRuns);
                // The first launch's pick stays owed for the next start.
                Assert.True(vm.Settings.PollingRatePickOwed);
            }
            finally { SettingsManager.Profiles = profiles; }
            string source = ExtrasPageTests.RepoText("PadForge.App", "Services", "InputService.cs");
            Assert.Matches(@"_mainVm\.Settings\.PropertyChanged -= OnSettingsPropertyChanged;\s+StopRatePick\(\);", source);
        }
    }
}
