using System;
using System.Collections.Generic;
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
        public void AMeasurementHoldsTheRateUntilItsPassesAreCounted()
        {
            using var engine = new InputManager();
            engine.PollingRateHz = 4000;
            Assert.False(engine.RatePickHolds);
            Assert.Equal(4000, engine.PassRateHz());

            Task<double> measure = engine.MeasurePassMicroseconds();
            Assert.True(engine.RatePickHolds);
            Assert.Equal(InputManager.RatePickHz, engine.PassRateHz());
            // A second ask answers with the same measurement.
            Assert.Same(measure, engine.MeasurePassMicroseconds());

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
        }

        [Fact]
        public void APassAfterARestStartsTheWarmUpAgain()
        {
            using var engine = new InputManager();
            Task<double> measure = engine.MeasurePassMicroseconds();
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
            Task<double> measure = engine.MeasurePassMicroseconds();
            engine.CancelRatePick();
            Assert.True(measure.IsCompleted);
            Assert.Equal(0, await measure);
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
