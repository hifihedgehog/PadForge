using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PadForge.Common.Input.ScreenColor
{
    /// <summary>
    /// Bench counters for the Screen Color capture (#559), in a PADFORGE_DIAG
    /// run only: how long each step of a picture's read took, how many reads
    /// came back with a picture, with nothing new or with the capture lost, how
    /// long the thread waited for Windows to hand a frame, and what the capture
    /// thread cost in CPU time. One line every 10 s from the capture thread.
    /// Nothing is counted and nothing is written when the variable is unset.
    /// The copies and the mip build are queued on the GPU, so their own times
    /// are the cost of queuing them and the GPU's work shows in the map. The
    /// counters are for one capture thread: with two displays read at once the
    /// lines mix them.
    /// </summary>
    internal static class ScreenCaptureBench
    {
        internal static readonly bool On = PadForge.Engine.LoopWakes.On;

        private const long LineMs = PadForge.Engine.LoopWakes.LineMs;

        private static long s_copy, s_mips, s_staging, s_map, s_cells, s_acquire;
        private static long s_frames, s_noChange, s_lost, s_pointerOnly;
        private static long s_lineAt;
        private static long s_cpuAt;

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

        /// <summary>One picture's read, as Stopwatch stamps between its steps:
        /// the copy of the desktop, the mip build, the copy of the small level,
        /// the map, and the loop over its cells with the unmap.</summary>
        internal static void Read(long start, long copied, long mipped, long staged, long mapped, long done)
        {
            s_copy += copied - start;
            s_mips += mipped - copied;
            s_staging += staged - mipped;
            s_map += mapped - staged;
            s_cells += done - mapped;
        }

        /// <summary>One wait in AcquireNextFrame, in Stopwatch ticks.</summary>
        internal static void Waited(long ticks) => s_acquire += ticks;

        /// <summary>A frame that moved only the pointer, counted among the
        /// reads with nothing new.</summary>
        internal static void PointerOnly() => s_pointerOnly++;

        /// <summary>What one read came to.</summary>
        internal static void Counted(ScreenGrabResult result)
        {
            if (result == ScreenGrabResult.Frame) s_frames++;
            else if (result == ScreenGrabResult.NoChange) s_noChange++;
            else s_lost++;
        }

        /// <summary>Writes the line once 10 s have passed since the last. Called
        /// by the capture thread after each pass.</summary>
        internal static void MaybeLine(string display)
        {
            long now = Environment.TickCount64;
            if (s_lineAt == 0)
            {
                s_lineAt = now;
                s_cpuAt = ThreadCpu100ns();
                return;
            }
            if (now - s_lineAt < LineMs) return;
            long cpu = ThreadCpu100ns();
            double f = 1000.0 / Stopwatch.Frequency;
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"SCREENBENCH display='{display}' ms={now - s_lineAt} frames={s_frames} noChange={s_noChange} pointerOnly={s_pointerOnly} lost={s_lost}"
                + $" acquireMs={s_acquire * f:F1} copyMs={s_copy * f:F2} mipsMs={s_mips * f:F2} stagingMs={s_staging * f:F2}"
                + $" mapMs={s_map * f:F2} cellsMs={s_cells * f:F2} threadCpuMs={(cpu - s_cpuAt) / 10000.0:F1}");
            s_lineAt = now;
            s_cpuAt = cpu;
            s_copy = s_mips = s_staging = s_map = s_cells = s_acquire = 0;
            s_frames = s_noChange = s_lost = s_pointerOnly = 0;
        }

        private static long ThreadCpu100ns()
            => GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? kernel + user : 0;
    }
}
