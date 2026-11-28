using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        /// <summary>The rate the loop holds while it measures its pass for
        /// the polling rate's pick.</summary>
        internal const int RatePickHz = 1000;

        /// <summary>The passes a measurement times, about two seconds at
        /// <see cref="RatePickHz"/>.</summary>
        internal const int RatePickPasses = 2000;

        /// <summary>The passes run before the timed ones, at the held rate,
        /// so the timed span starts after the change of rate and after a
        /// rest: the first passes of a run also pay for code the runtime is
        /// still compiling.</summary>
        internal const int RatePickWarmupPasses = 250;

        /// <summary>One measurement of the pass. Its counts are the poll
        /// thread's alone.</summary>
        private sealed class RatePickRun
        {
            internal readonly TaskCompletionSource<double> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>Passes since the warm-up ended, negative during it.</summary>
            internal int Counted = -RatePickWarmupPasses;

            /// <summary>The poll thread's cycles when the timed span began.</summary>
            internal ulong StartCycles;
        }

        private volatile RatePickRun _ratePick;

        /// <summary>Whether a measurement of the pass runs: while it does the
        /// loop runs at <see cref="RatePickHz"/> whatever the rate is set to,
        /// and the engine is held awake (InputService.UpdateIdleState), as
        /// the PADFORGE_POLL_AWAKE bench switch holds it. The engine's own
        /// rate and idling return the pass after it ends.</summary>
        internal bool RatePickHolds => _ratePick != null;

        // Each start and end of a measurement asks the UI for a pass
        // (UiWake), whose UpdateIdleState holds the engine awake or lets it
        // idle at once: with the window hidden the UI timer ticks once a
        // second.

        /// <summary>Times <see cref="RatePickPasses"/> of the loop's own
        /// passes at <see cref="RatePickHz"/> and answers what one costs the
        /// poll thread in microseconds, its sleep and wake included: the
        /// thread's own cycles over the span (as the heartbeat's thread
        /// share reads them, <see cref="PollLoad"/>) over the passes. 0 when
        /// the measurement was given up or this PC does not say its
        /// processor's speed. A second call while one runs answers with
        /// the same measurement.</summary>
        internal Task<double> MeasurePassMicroseconds()
        {
            var run = new RatePickRun();
            var running = Interlocked.CompareExchange(ref _ratePick, run, null);
            PadForge.Services.UiWake.Request();
            return (running ?? run).Done.Task;
        }

        /// <summary>Gives a running measurement up: it answers 0, and the
        /// loop's own rate and idling return at its next pass.</summary>
        internal void CancelRatePick()
        {
            if (Interlocked.Exchange(ref _ratePick, null) is not { } run) return;
            PadForge.Services.UiWake.Request();
            run.Done.TrySetResult(0);
        }

        /// <summary>The loop's rate for the next pass: the held rate while a
        /// measurement runs, the set one otherwise.</summary>
        internal int PassRateHz() => _ratePick != null ? RatePickHz : PollingRateHz;

        /// <summary>Poll thread, at the end of every active pass. Counts the
        /// pass into a running measurement. A pass after a rest
        /// (<paramref name="passGap"/> 0: the start, idle, a focus
        /// suspension) starts the warm-up again, so the timed span holds
        /// active passes back to back and nothing else.</summary>
        internal void RatePickPass(long passGap)
        {
            var run = _ratePick;
            if (run == null) return;
            if (passGap == 0) run.Counted = -RatePickWarmupPasses;
            if (++run.Counted == 0)
            {
                QueryThreadCycleTime(GetCurrentThread(), out run.StartCycles);
                return;
            }
            if (run.Counted < RatePickPasses) return;
            QueryThreadCycleTime(GetCurrentThread(), out ulong cycles);
            double us = PassMicroseconds(cycles - run.StartCycles, PollLoad.CyclesPerSecond, run.Counted);
            if (Interlocked.CompareExchange(ref _ratePick, null, run) == run)
            {
                PadForge.Services.UiWake.Request();
                run.Done.TrySetResult(us);
            }
        }

        /// <summary>What one pass cost in microseconds: the cycles over the
        /// passes at the processor's rated cycles a second, or 0 where the
        /// rate is unknown or nothing was counted.</summary>
        internal static double PassMicroseconds(ulong cycles, double cyclesPerSecond, int passes)
            => cyclesPerSecond > 0 && passes > 0 ? cycles / cyclesPerSecond / passes * 1e6 : 0;
    }
}
