using System;
using System.Runtime.InteropServices;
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

        /// <summary>The windows the timed passes fall in, 250 passes each.
        /// A pass costs the median window's cost, so a few windows another
        /// program slowed do not decide it.</summary>
        internal const int RatePickWindows = 8;

        /// <summary>The passes of one window.</summary>
        internal const int RatePickWindowPasses = RatePickPasses / RatePickWindows;

        /// <summary>What a measurement found: one pass's cost (the median
        /// window's) and how busy the whole processor was across the timed
        /// span, in percent. A cost of 0 is a measurement given up, or a PC
        /// that does not say its processor's speed.</summary>
        internal readonly record struct RatePickMeasure(double PassMicroseconds, double BusyPercent)
        {
            internal static readonly RatePickMeasure None = new(0, 0);
        }

        /// <summary>One measurement of the pass. Its counts are the poll
        /// thread's alone.</summary>
        private sealed class RatePickRun
        {
            internal readonly TaskCompletionSource<RatePickMeasure> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>Passes since the warm-up ended, negative during it.</summary>
            internal int Counted = -RatePickWarmupPasses;

            /// <summary>The poll thread's cycles when the window began.</summary>
            internal ulong StartCycles;

            /// <summary>Each window's cost of a pass, in microseconds.</summary>
            internal readonly double[] Windows = new double[RatePickWindows];

            /// <summary>The processor's idle and whole times when the timed
            /// span began (GetSystemTimes).</summary>
            internal long StartIdle, StartTotal;
        }

        private volatile RatePickRun _ratePick;

        /// <summary>The processor's rated cycles a second a measurement
        /// counts at: the heartbeat's (<see cref="PollLoad"/>), or a test's.</summary>
        internal Func<double> RatedCyclesPerSecond = static () => PollLoad.CyclesPerSecond;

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
        /// passes at <see cref="RatePickHz"/>, in <see cref="RatePickWindows"/>
        /// windows, and answers what one costs the poll thread in
        /// microseconds, its sleep and wake included: each window's thread
        /// cycles (as the heartbeat's thread share reads them,
        /// <see cref="PollLoad"/>) over its passes, and the median window's
        /// for the pass. With it, how busy the whole processor was. A second
        /// call while one runs answers with the same measurement. On a PC
        /// that does not say its processor's speed no pass has a cost, so it
        /// answers 0 at once and neither holds the rate nor keeps the engine
        /// awake.</summary>
        internal Task<RatePickMeasure> MeasurePass()
        {
            if (!(RatedCyclesPerSecond() > 0)) return Task.FromResult(RatePickMeasure.None);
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
            run.Done.TrySetResult(RatePickMeasure.None);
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
                SystemTimes(out run.StartIdle, out run.StartTotal);
                return;
            }
            if (run.Counted < 0 || run.Counted % RatePickWindowPasses != 0) return;
            // A window ended: its cost, and the next window starts here.
            QueryThreadCycleTime(GetCurrentThread(), out ulong cycles);
            run.Windows[run.Counted / RatePickWindowPasses - 1] =
                PassMicroseconds(cycles - run.StartCycles, RatedCyclesPerSecond(), RatePickWindowPasses);
            run.StartCycles = cycles;
            if (run.Counted < RatePickPasses) return;
            SystemTimes(out long idle, out long total);
            var measure = new RatePickMeasure(Median(run.Windows), BusyPercent(idle - run.StartIdle, total - run.StartTotal));
            if (Interlocked.CompareExchange(ref _ratePick, null, run) == run)
            {
                PadForge.Services.UiWake.Request();
                run.Done.TrySetResult(measure);
            }
        }

        /// <summary>The middle of the values, or the mean of the middle two
        /// for an even count: a few windows slowed by another program, on
        /// either side, move it not at all.</summary>
        internal static double Median(double[] values)
        {
            if (values == null || values.Length == 0) return 0;
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            int half = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[half] : (sorted[half - 1] + sorted[half]) / 2;
        }

        /// <summary>How busy the whole processor was over a span, in percent:
        /// the share of all processors' time that was not idle. 0 when the
        /// span holds no time.</summary>
        internal static double BusyPercent(long idle, long total)
            => total > 0 ? Math.Clamp(100.0 * (total - idle) / total, 0, 100) : 0;

        /// <summary>The processor's idle time and whole time (kernel and
        /// user, the kernel's including the idle), in 100 ns units, summed
        /// over every processor. Both 0 where Windows does not answer.</summary>
        private static void SystemTimes(out long idle, out long total)
        {
            if (GetSystemTimes(out idle, out long kernel, out long user))
                total = kernel + user;
            else
                idle = total = 0;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

        /// <summary>What one pass cost in microseconds: the cycles over the
        /// passes at the processor's rated cycles a second, or 0 where the
        /// rate is unknown or nothing was counted.</summary>
        internal static double PassMicroseconds(ulong cycles, double cyclesPerSecond, int passes)
            => cyclesPerSecond > 0 && passes > 0 ? cycles / cyclesPerSecond / passes * 1e6 : 0;
    }
}
