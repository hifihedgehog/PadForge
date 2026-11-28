using System;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace PadForge.Engine
{
    /// <summary>
    /// How often each background loop wakes, for the PADFORGE_DIAG bench:
    /// one line every <see cref="LineMs"/> through <see cref="SdlDiagLog"/>
    /// with each count since the line before, the thread pool's finished work
    /// items over the same span, and the timers alive. With the variable
    /// unset <see cref="On"/> is false, read once at load, and a mark costs
    /// that one test. The line's own timer is made by the first mark of a
    /// bench run and counts its own wakes (<see cref="Site.Line"/>).
    /// </summary>
    public static class LoopWakes
    {
        /// <summary>The loops and walks counted.</summary>
        public enum Site
        {
            /// <summary>The line's own timer.</summary>
            Line,
            /// <summary>Messages the touchpad reader's window procedure took.</summary>
            PtpMessage,
            /// <summary>WM_INPUT messages among them.</summary>
            PtpInput,
            /// <summary>Reports passed over as HIDMaestro's own touchpads.</summary>
            PtpOwn,
            /// <summary>Touchpad reports parsed, Raw Input and captures together.</summary>
            PtpParsed,
            /// <summary>Messages the Raw Input listener's window procedure took.</summary>
            RawInputMessage,
            OpenVr,
            SpaceMouse,
            SpaceMouseWalk,
            VendorUsb,
            VendorUsbWalk,
            TextFocus,
            Ds3,
            Nav,
            PsMove,
            Tablet,
            Nfc,
            Link,
            LinkProgramsRead,
            LinkRunningRead,
            LinkHidWalk,
            HidLighting,
            Razer,
            LampArray,
            Hidpp,
            SteelSeries,
            OpenRgb,
            GameSense,
            TouchSense,
            Icue,
            WootingSdk,
            /// <summary>Ticks of a controller's lighting and rumble writer.</summary>
            UserEffects,
            /// <summary>Ticks among them that repeated a settled Screen Color
            /// pass and wrote nothing.</summary>
            UserEffectsRepeat,
            /// <summary>Times that writer went to sleep on a settled color.</summary>
            UserEffectsPark,
            /// <summary>Reads of the running processes (RunningProcessList).</summary>
            ProcessWalk,
            /// <summary>WM_DEVICECHANGE messages the main window heard.</summary>
            DeviceChange,
            /// <summary>Ticks of the fixed-period pool timers.</summary>
            AudioMute,
            FlydigiSweep,
            LinkAnnounce,
            LinkNat,
            LinkReaper,
            HapticReconcile,
            RumbleReconcile,
            WiiReconcile,
            CursorControl,
            /// <summary>Checks a PeriodicWorkerCheck started on the pool.</summary>
            PeriodicCheck,
            /// <summary>Comparisons of the present devices' fingerprints
            /// (DeviceChanges.Check).</summary>
            DeviceCheck,
            Count,
        }

        /// <summary>How often the line is written.</summary>
        public const int LineMs = 10000;

        /// <summary>Whether this is a PADFORGE_DIAG bench run, read once.</summary>
        public static readonly bool On = ReadOn();

        private static readonly long[] s_counts = new long[(int)Site.Count];
        private static readonly long[] s_written = new long[(int)Site.Count];
        private static long s_poolWritten, s_allocWritten;
        private static int s_g0, s_g1, s_g2;
        private static int s_armed;
        private static Timer s_timer;

        private static bool ReadOn()
        {
            try { return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADFORGE_DIAG")); }
            catch { return false; }
        }

        /// <summary>Counts one wake of <paramref name="site"/>. Nothing
        /// unless <see cref="On"/>. Any thread.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Mark(Site site)
        {
            if (!On) return;
            Interlocked.Increment(ref s_counts[(int)site]);
            if (Volatile.Read(ref s_armed) == 0) Arm();
        }

        private static void Arm()
        {
            if (Interlocked.CompareExchange(ref s_armed, 1, 0) != 0) return;
            s_poolWritten = ThreadPool.CompletedWorkItemCount;
            s_allocWritten = GC.GetTotalAllocatedBytes();
            s_g0 = GC.CollectionCount(0); s_g1 = GC.CollectionCount(1); s_g2 = GC.CollectionCount(2);
            s_timer = new Timer(_ => Write(), null, LineMs, LineMs);
        }

        private static void Write()
        {
            try
            {
                Interlocked.Increment(ref s_counts[(int)Site.Line]);
                SdlDiagLog.WriteLine(Take());
            }
            catch { }
        }

        /// <summary>The line: every count that moved since the last one,
        /// then the pool's finished work items, its threads and the timers
        /// alive. Takes the counts as written.</summary>
        internal static string Take()
        {
            var line = new StringBuilder("WAKES");
            for (int i = 0; i < (int)Site.Count; i++)
            {
                long now = Interlocked.Read(ref s_counts[i]);
                long delta = now - s_written[i];
                s_written[i] = now;
                if (delta != 0) line.Append(' ').Append(((Site)i).ToString()).Append('=').Append(delta);
            }
            long pool = ThreadPool.CompletedWorkItemCount;
            line.Append(" | poolItems=").Append(pool - s_poolWritten)
                .Append(" poolThreads=").Append(ThreadPool.ThreadCount)
                .Append(" timers=").Append(Timer.ActiveCount);
            s_poolWritten = pool;
            // Collections and allocation over the span, which say what the
            // finalizer and the collector had to do.
            long allocated = GC.GetTotalAllocatedBytes();
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            line.Append(" alloc=").Append(allocated - s_allocWritten)
                .Append(" gc=").Append(g0 - s_g0).Append('/').Append(g1 - s_g1).Append('/').Append(g2 - s_g2);
            s_allocWritten = allocated;
            s_g0 = g0; s_g1 = g1; s_g2 = g2;
            return line.ToString();
        }
    }
}
