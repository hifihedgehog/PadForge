using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PadForge.Services
{
    /// <summary>
    /// Bench meter of the window thread, armed only by PADFORGE_DIAG. It
    /// counts what the window thread runs and what that costs in thread
    /// cycles: each dispatcher operation by its source (a DispatcherTimer by
    /// its interval and Tick handler, a post by its delegate), the posts that
    /// come from other threads, each window message the thread pulls from its
    /// queue (the cycles from that message to the next one, so a message's
    /// count holds the operations it ran), and the sections of the engine's
    /// UI timer tick (<see cref="Lap"/>). Every 10 s a thread-pool timer
    /// writes one UITHREAD line through SdlDiagLog with the window thread's
    /// own cycle total over the same window. Unset, <see cref="On"/> is a
    /// constant false after the JIT, nothing is attached, and the laps are
    /// empty calls.
    /// </summary>
    internal static class UiThreadMeter
    {
        internal static readonly bool On =
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADFORGE_DIAG"));

        private static Tally s_tally;
        private static int s_uiThreadId;
        private static IntPtr s_uiThread;
        private static Timer s_report;
        private static double s_cyclesPerUs;
        private static double s_selfCyclesPerCall;
        private static DispatcherHooks s_hooks;
        private static ulong s_lastTotalCycles;
        private static long s_lastTimes100ns;
        private static long s_lastReportTs;
        private static readonly Stack<(DispatcherOperation Op, ulong Start)> s_running = new();
        private static int s_prevMsg = -1;
        private static IntPtr s_prevHwnd;
        private static ulong s_prevMsgCycles;
        private static readonly Dictionary<IntPtr, string> s_classOf = new();

        /// <summary>What the UI timer's last tick read from its gates, for
        /// the line: the display mirrors stopped, the dashboard gate in ms,
        /// and which pages count as shown.</summary>
        internal static volatile int GateMirrorsOff, GateDashMs, GateHome, GatePad, GateDevices;

        /// <summary>True while the meter is attached to a dispatcher.</summary>
        internal static bool Attached => s_tally != null;

        /// <summary>Attaches the meter to <paramref name="dispatcher"/>, the
        /// window thread's, from that thread. Does nothing when unset.</summary>
        internal static void Install(Dispatcher dispatcher)
        {
            if (!On) return;
            Attach(dispatcher, 10_000);
        }

        /// <summary>Attaches the meter to <paramref name="dispatcher"/> from
        /// its thread and writes a line every <paramref name="reportMs"/>.
        /// <see cref="Install"/> calls it only when PADFORGE_DIAG is set.</summary>
        internal static void Attach(Dispatcher dispatcher, int reportMs)
        {
            if (s_tally != null) return;
            try
            {
                s_tally = new Tally();
                s_uiThreadId = Environment.CurrentManagedThreadId;
                s_uiThread = OpenThread(ThreadQueryLimitedInformation, false, GetCurrentThreadId());
                var hooks = s_hooks = dispatcher.Hooks;
                hooks.OperationPosted += OnPosted;
                hooks.OperationStarted += OnStarted;
                hooks.OperationCompleted += OnEnded;
                ComponentDispatcher.ThreadPreprocessMessage += OnMessage;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    s_cyclesPerUs = MeasureCyclesPerUs();
                    s_selfCyclesPerCall = MeasureSelfCyclesPerCall();
                    QueryThreadCycleTime(s_uiThread, out s_lastTotalCycles);
                    s_lastTimes100ns = ThreadTimes100ns(s_uiThread);
                    s_lastReportTs = Stopwatch.GetTimestamp();
                    s_report = new Timer(_ => Report(), null, reportMs, reportMs);
                });
            }
            catch (Exception ex)
            {
                PadForge.Engine.SdlDiagLog.WriteLine("UITHREAD meter not attached: " + ex.Message);
            }
        }

        /// <summary>Takes the meter off the dispatcher <see cref="Attach"/>
        /// put it on, from that dispatcher's thread, for the tests.</summary>
        internal static void Detach()
        {
            if (s_tally == null) return;
            s_report?.Dispose();
            s_report = null;
            s_hooks.OperationPosted -= OnPosted;
            s_hooks.OperationStarted -= OnStarted;
            s_hooks.OperationCompleted -= OnEnded;
            ComponentDispatcher.ThreadPreprocessMessage -= OnMessage;
            s_tally = null;
            s_running.Clear();
            s_prevMsg = -1;
        }

        /// <summary>The window thread's cycle count now, for the first
        /// <see cref="Lap"/> of a tick. Zero when unset.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ulong Mark() => On ? Cycles() : 0;

        /// <summary>Adds the cycles since <paramref name="mark"/> to the UI
        /// timer section <paramref name="section"/> and moves the mark to now.
        /// Window thread only. Nothing when unset.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Lap(ref ulong mark, string section)
        {
            if (On) LapCore(ref mark, section);
        }

        private static void LapCore(ref ulong mark, string section)
        {
            var t = s_tally;
            if (t == null) return;
            ulong now = Cycles();
            t.Add(Tally.Kind.Tick, section, now - mark);
            mark = now;
        }

        private static ulong Cycles()
        {
            QueryThreadCycleTime(GetCurrentThread(), out ulong c);
            return c;
        }

        private static void OnPosted(object sender, DispatcherHookEventArgs e)
        {
            var t = s_tally;
            if (t == null || Environment.CurrentManagedThreadId == s_uiThreadId) return;
            t.Add(Tally.Kind.Cross, OpName(e.Operation), 0);
        }

        private static void OnStarted(object sender, DispatcherHookEventArgs e)
        {
            if (s_tally == null) return;
            s_running.Push((e.Operation, Cycles()));
        }

        private static void OnEnded(object sender, DispatcherHookEventArgs e)
        {
            var t = s_tally;
            if (t == null) return;
            ulong now = Cycles();
            // An operation that threw never reports its end, so the stack
            // is unwound to the one that ended.
            while (s_running.Count > 0)
            {
                var (op, start) = s_running.Pop();
                if (ReferenceEquals(op, e.Operation))
                {
                    t.Add(Tally.Kind.Op, OpName(op), now - start);
                    break;
                }
            }
        }

        private static void OnMessage(ref MSG msg, ref bool handled)
        {
            var t = s_tally;
            if (t == null) return;
            ulong now = Cycles();
            if (s_prevMsg >= 0)
                t.Add(Tally.Kind.Msg, MessageName(s_prevMsg, s_prevHwnd), now - s_prevMsgCycles);
            s_prevMsg = msg.message;
            s_prevHwnd = msg.hwnd;
            s_prevMsgCycles = now;
        }

        private static string MessageName(int id, IntPtr hwnd)
        {
            if (!s_classOf.TryGetValue(hwnd, out string cls))
            {
                var sb = new StringBuilder(128);
                cls = hwnd == IntPtr.Zero ? "thread" : GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "?";
                if (cls.StartsWith("HwndWrapper[", StringComparison.Ordinal)) cls = "HwndWrapper";
                s_classOf[hwnd] = cls;
            }
            string name = id switch
            {
                0x0113 => "WM_TIMER",
                0x0219 => "WM_DEVICECHANGE",
                0x00FF => "WM_INPUT",
                0x0400 => "WM_USER",
                0x000F => "WM_PAINT",
                0x0200 => "WM_MOUSEMOVE",
                _ => id >= 0xC000 ? RegisteredName(id) : "0x" + id.ToString("X4"),
            };
            return name + "@" + cls;
        }

        private static string RegisteredName(int id)
        {
            var sb = new StringBuilder(128);
            return GetClipboardFormatName((uint)id, sb, sb.Capacity) > 0 ? sb.ToString() : "0x" + id.ToString("X4");
        }

        private static readonly FieldInfo s_opMethod =
            typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo s_opArgs =
            typeof(DispatcherOperation).GetField("_args", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo s_timerTick =
            typeof(DispatcherTimer).GetField("Tick", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly ConditionalWeakTable<DispatcherTimer, string> s_timerNames = new();

        /// <summary>A dispatcher operation's source: "timer 33ms
        /// InputService.UiTimer_Tick" for a DispatcherTimer, the delegate a
        /// post carries otherwise, and for a SynchronizationContext post the
        /// delegate it posts.</summary>
        internal static string OpName(DispatcherOperation op)
        {
            try
            {
                object args = s_opArgs?.GetValue(op);
                if (args is DispatcherTimer timer)
                    return s_timerNames.GetValue(timer, TimerName);
                if (args is Delegate posted)
                    return "post " + MethodName(posted.Method);
                return s_opMethod?.GetValue(op) is Delegate d ? MethodName(d.Method) : "?";
            }
            catch { return "?"; }
        }

        private static string TimerName(DispatcherTimer timer)
        {
            var handlers = (s_timerTick?.GetValue(timer) as EventHandler)?.GetInvocationList();
            string handler = handlers == null || handlers.Length == 0
                ? "none"
                : string.Join("+", handlers.Select(h => MethodName(h.Method)));
            return $"timer {timer.Interval.TotalMilliseconds:F0}ms {handler}";
        }

        /// <summary>Type.Method, with a lambda's compiler-made type named by
        /// the type that holds it.</summary>
        internal static string MethodName(MethodInfo m)
        {
            var type = m.DeclaringType;
            while (type != null && type.Name.StartsWith('<') && type.DeclaringType != null)
                type = type.DeclaringType;
            return (type?.Name ?? "?") + "." + m.Name;
        }

        private static void Report()
        {
            try
            {
                var t = s_tally;
                if (t == null || s_cyclesPerUs <= 0) return;
                long ts = Stopwatch.GetTimestamp();
                double seconds = (ts - s_lastReportTs) / (double)Stopwatch.Frequency;
                s_lastReportTs = ts;
                QueryThreadCycleTime(s_uiThread, out ulong total);
                long times = ThreadTimes100ns(s_uiThread);
                ulong cycles = total - s_lastTotalCycles;
                long timesDelta = times - s_lastTimes100ns;
                s_lastTotalCycles = total;
                s_lastTimes100ns = times;
                var probe = PadForge.Common.AmbientMotionProbe.Instance;
                long calls = t.Calls;
                string head = $"UITHREAD {seconds:F1}s cpu={cycles / s_cyclesPerUs / 1000.0:F2}ms"
                    + $" self={calls * s_selfCyclesPerCall / s_cyclesPerUs / 1000.0:F2}ms"
                    + $" times={timesDelta / 10000.0:F1}ms"
                    + $" probe=min{(probe.IsWindowMinimized ? 1 : 0)},act{(probe.IsAppActive ? 1 : 0)}"
                    + $" gates=mir{GateMirrorsOff},dash{GateDashMs},home{GateHome},pad{GatePad},dev{GateDevices}";
                PadForge.Engine.SdlDiagLog.WriteLine(t.TakeLine(head, s_cyclesPerUs));
            }
            catch (Exception ex)
            {
                PadForge.Engine.SdlDiagLog.WriteLine("UITHREAD report failed: " + ex.Message);
            }
        }

        /// <summary>Thread cycles per microsecond, from a short spin on this
        /// thread against the Stopwatch, the best of three.</summary>
        private static double MeasureCyclesPerUs()
        {
            double best = 0;
            for (int i = 0; i < 3; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                ulong c0 = Cycles();
                while (Stopwatch.GetTimestamp() - t0 < Stopwatch.Frequency / 50) { }
                ulong c1 = Cycles();
                double us = (Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency;
                best = Math.Max(best, (c1 - c0) / us);
            }
            return best;
        }

        /// <summary>The meter's own cycles for one record (a cycle read and a
        /// tally add, as each hook and lap makes), from 2000 of them on a
        /// scratch tally on this thread, the best of three. A started
        /// operation makes one more cycle read than this counts.</summary>
        private static double MeasureSelfCyclesPerCall()
        {
            double best = double.MaxValue;
            var scratch = new Tally();
            for (int round = 0; round < 3; round++)
            {
                ulong c0 = Cycles();
                for (int i = 0; i < 2000; i++)
                    scratch.Add(Tally.Kind.Op, i % 2 == 0 ? "a" : "b", Cycles());
                best = Math.Min(best, (Cycles() - c0) / 2000.0);
            }
            return best;
        }

        private static long ThreadTimes100ns(IntPtr thread)
            => GetThreadTimes(thread, out _, out _, out long kernel, out long user) ? kernel + user : 0;

        /// <summary>The counts of one report window, by kind and source.
        /// Written on the window thread, except cross-thread posts, and
        /// taken on the report timer, all under one lock.</summary>
        internal sealed class Tally
        {
            internal enum Kind { Op, Cross, Msg, Tick }

            private readonly object _sync = new();
            private Dictionary<(Kind, string), (long N, ulong Cycles)> _rows = new();
            private long _calls;

            /// <summary>The records the window thread added since the last
            /// <see cref="TakeLine"/>: every kind but cross-thread posts.</summary>
            internal long Calls { get { lock (_sync) return _calls; } }

            internal void Add(Kind kind, string name, ulong cycles)
            {
                lock (_sync)
                {
                    if (kind != Kind.Cross) _calls++;
                    _rows.TryGetValue((kind, name), out var row);
                    _rows[(kind, name)] = (row.N + 1, row.Cycles + cycles);
                }
            }

            /// <summary>One line: <paramref name="head"/>, then each kind's
            /// rows, dearest first, as name n=count us=microseconds. Empties
            /// the window.</summary>
            internal string TakeLine(string head, double cyclesPerUs)
            {
                Dictionary<(Kind, string), (long N, ulong Cycles)> rows;
                lock (_sync)
                {
                    rows = _rows;
                    _rows = new();
                    _calls = 0;
                }
                var sb = new StringBuilder(head);
                foreach (Kind kind in new[] { Kind.Op, Kind.Msg, Kind.Tick, Kind.Cross })
                {
                    var mine = rows.Where(r => r.Key.Item1 == kind).ToList();
                    long n = mine.Sum(r => r.Value.N);
                    double us = mine.Sum(r => (double)r.Value.Cycles) / cyclesPerUs;
                    sb.Append(" | ").Append(kind.ToString().ToLowerInvariant())
                      .Append(" n=").Append(n);
                    if (kind != Kind.Cross) sb.Append(" us=").Append(us.ToString("F0"));
                    foreach (var r in mine.OrderByDescending(r => r.Value.Cycles).ThenByDescending(r => r.Value.N))
                    {
                        sb.Append("; ").Append(r.Key.Item2).Append(" n=").Append(r.Value.N);
                        if (kind != Kind.Cross)
                            sb.Append(" us=").Append((r.Value.Cycles / cyclesPerUs).ToString("F0"));
                    }
                }
                return sb.ToString();
            }
        }

        private const uint ThreadQueryLimitedInformation = 0x0800;

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

        [DllImport("kernel32.dll")]
        private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

        [DllImport("kernel32.dll")]
        private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClipboardFormatName(uint format, StringBuilder name, int max);
    }
}
