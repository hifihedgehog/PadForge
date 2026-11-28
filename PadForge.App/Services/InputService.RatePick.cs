using System;
using System.Threading.Tasks;
using PadForge.Common.Input;

namespace PadForge.Services
{
    public partial class InputService
    {
        /// <summary>The longest a measurement of the pass may take before it
        /// is given up: its warm-up and its timed passes take about 2.3 s,
        /// and a focus suspension or a stop holds it.</summary>
        internal const int RatePickTimeoutMs = 15_000;

        /// <summary>The whole processor's busy share above which a
        /// measurement is taken again: another program's load slows the
        /// pass, and a pick from it would differ from the quiet PC's.</summary>
        internal const double RatePickBusyLimitPercent = 20;

        /// <summary>The wait before a busy measurement is taken again.</summary>
        internal const int RatePickRetryWaitMs = 3_000;

        /// <summary>The longest a pick goes on measuring a busy PC again,
        /// from its first measurement's start. Past it the quietest
        /// measurement is saved.</summary>
        internal const int RatePickRetryBoundMs = 20_000;

        /// <summary>Whether to measure again: the last measurement ran on a
        /// busy processor, and another fits in the bound.</summary>
        internal static bool MeasureAgain(double busyPercent, long elapsedMs)
            => busyPercent > RatePickBusyLimitPercent && elapsedMs + RatePickRetryWaitMs <= RatePickRetryBoundMs;

        /// <summary>The measurement a pick keeps: the one taken on the
        /// quieter processor.</summary>
        internal static InputManager.RatePickMeasure Quieter(InputManager.RatePickMeasure kept, InputManager.RatePickMeasure next)
            => kept.PassMicroseconds <= 0 || next.BusyPercent < kept.BusyPercent ? next : kept;

        private bool _ratePickRunning;

        /// <summary>Engine start: a settings file with no saved rate has this
        /// PC measured and a rate picked (the first launch's pick), and a
        /// Pick Again asked while the engine was stopped runs now.</summary>
        internal void StartRatePick()
        {
            var settings = _mainVm?.Settings;
            if (settings == null) return;
            settings.PollingRatePickEngineRuns = true;
            if (settings.PollingRatePickOwed) settings.PollingRatePicking = true;
            RunRatePick();
        }

        /// <summary>Engine stop: a measurement running ends at once and saves
        /// nothing, and the ask is cleared. A first launch's pick stays owed
        /// and runs at the next start. Pick Again asked while the engine is
        /// stopped waits for the next start (the note says so).</summary>
        internal void StopRatePick()
        {
            _inputManager?.CancelRatePick();
            var settings = _mainVm?.Settings;
            if (settings == null) return;
            settings.PollingRatePickEngineRuns = false;
            settings.PollingRatePicking = false;
        }

        /// <summary>Measures the engine's own pass while
        /// <see cref="ViewModels.SettingsViewModel.PollingRatePicking"/> asks
        /// for it, picks the level for this PC
        /// (<see cref="PollingRateLevels.Pick"/>) and saves it. Runs on the
        /// UI thread. With the PADFORGE_POLL_HZ bench switch set nothing is
        /// measured: the loop runs at the bench's rate. A measurement given
        /// up saves nothing, so a first launch's pick stays owed. A
        /// measurement taken while the processor was busy is taken again
        /// after a wait, within <see cref="RatePickRetryBoundMs"/>, and the
        /// one taken on the quietest processor is saved.</summary>
        private async void RunRatePick()
        {
            var settings = _mainVm?.Settings;
            var engine = _inputManager;
            if (settings == null || engine == null || !settings.PollingRatePicking || _ratePickRunning) return;
            if (s_benchPollingRateHz > 0)
            {
                settings.PollingRatePicking = false;
                return;
            }
            _ratePickRunning = true;
            bool firstLaunch = settings.PollingRatePickOwed;
            var kept = InputManager.RatePickMeasure.None;
            long started = Environment.TickCount64;
            try
            {
                while (true)
                {
                    var measure = engine.MeasurePass();
                    if (await Task.WhenAny(measure, Task.Delay(RatePickTimeoutMs)) != measure) break;
                    var taken = await measure;
                    if (taken.PassMicroseconds <= 0) break;
                    kept = Quieter(kept, taken);
                    if (!MeasureAgain(taken.BusyPercent, Environment.TickCount64 - started)) break;
                    // The engine's own rate and idling return while it waits.
                    await Task.Delay(RatePickRetryWaitMs);
                    // A stop in the wait ends the pick: StopRatePick cleared the ask.
                    if (!settings.PollingRatePicking || _inputManager != engine) break;
                }
            }
            finally
            {
                // The engine's own rate and idling return the pass after.
                engine.CancelRatePick();
                _ratePickRunning = false;
            }
            double us = settings.PollingRatePicking ? kept.PassMicroseconds : 0;
            if (us > 0)
            {
                int cpus = Environment.ProcessorCount;
                var pick = new PollingRatePick(PollingRateLevels.Pick(us, cpus), us, cpus, DateTime.Today, firstLaunch);
                // A rate chosen while the first launch measured stays.
                settings.TakePollingRatePick(pick, keepRate: firstLaunch && !settings.PollingRatePickOwed);
            }
            settings.PollingRatePicking = false;
        }
    }
}
