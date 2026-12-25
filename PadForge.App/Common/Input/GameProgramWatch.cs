using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PadForge.Common.Input
{
    /// <summary>Whose a frame of output for a virtual controller is
    /// (#629).</summary>
    internal enum GameOutput
    {
        /// <summary>The game's, or no device asks which program that is.</summary>
        TheGame,
        /// <summary>The game has closed, and this sets no light. It renews
        /// nothing the game set.</summary>
        NotTheGame,
        /// <summary>The game has closed and this sets a light, so another
        /// game has started.</summary>
        AnotherGame,
    }

    /// <summary>
    /// Which program the game behind one virtual controller's output is, and
    /// whether it has closed (#629). Until the Game Closes ends by it, and
    /// output from a second game that never sets a light does not renew what
    /// the first one set.
    ///
    /// <para>Nothing on the way from a game to a virtual controller names the
    /// program. The one in front while the output arrives is the game, so the
    /// front window is asked at most every <see cref="SampleMs"/> while
    /// output comes in. PadForge, the Windows shell and Steam are in front
    /// beside a game and never count. The program in front for most of the
    /// output is the game, so a browser someone switched to does not take its
    /// place.</para>
    ///
    /// <para>A launcher can be in front when the game sets its first color.
    /// A program that was in front for a second of the output at most may
    /// still be one, and a program it started, by itself or through others,
    /// takes its place once that one is in front. A game can also set its
    /// lights before it has a window and say nothing more. So until a second
    /// of output has shown the game, the front window is asked between outputs
    /// too (<see cref="Look"/>).</para>
    ///
    /// <para>A program's exit is heard through a registered wait on its
    /// process, the plugin launcher's way. The game has closed when the
    /// program counted most exits. It has also closed when another one exits
    /// that was in front at the last output, within
    /// <see cref="LastOutputMs"/> of it, since a game's output stops with it.
    /// So a browser that ends behind the game closes nothing. A program that
    /// was in front for a second of the output at most closes nothing either,
    /// when another one was for longer, and nor does a launcher once the game
    /// it started has been in front. Output that goes on after the exit takes
    /// a close back, and so does later output behind the program counted most,
    /// when it was another one that exited.</para>
    ///
    /// <para><see cref="NoteOutput"/> runs on the controller's output reader
    /// thread, <see cref="Look"/> on the watcher's timer, and the exit on the
    /// thread pool.</para>
    /// </summary>
    internal sealed class GameProgramWatch
    {
        internal const int SampleMs = 250;

        /// <summary>The time between two looks while no output comes.</summary>
        internal const int LookMs = 1000;

        /// <summary>The looks with output, a second of them, up to which a
        /// program may still be a launcher.</summary>
        internal const int LauncherSamples = 1000 / SampleMs;

        /// <summary>The programs counted at once. The game is among the
        /// first, and the rest are windows someone switched to.</summary>
        internal const int MostPrograms = 8;

        /// <summary>How many programs behind one are looked up. A launcher
        /// stands a step or two behind its game.</summary>
        internal const int MostStarters = 4;

        /// <summary>How long before a program's exit the last output may lie
        /// to have come from it.</summary>
        internal const long LastOutputMs = 3000;

        /// <summary>How long after its exit a game's last frames can still
        /// arrive.</summary>
        internal const long TailMs = 500;

        /// <summary>Programs that are in front beside a game: the shell's
        /// windows, the Game Bar, and Steam with its overlay.</summary>
        private static readonly HashSet<string> s_beside = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
            "ShellHost", "TextInputHost", "LockApp", "ApplicationFrameHost", "GameBar",
            "steam", "steamwebhelper", "gameoverlayui", "gameoverlayui64",
        };

        private sealed class Program
        {
            public uint Id;
            /// <summary>When it started, as in <see cref="Start"/>.</summary>
            public long StartedAt;
            /// <summary>The programs behind it (<see cref="Starters"/>).</summary>
            public Start[] StartedBy;
            public int Samples;
            public ProcessWait Exit;
            public RegisteredWaitHandle Wait;

            public bool MayBeALauncher => Samples <= LauncherSamples;
        }

        private readonly object _gate = new();
        private readonly List<Program> _programs = new(4);
        private readonly Action _closedNow;
        private char[] _path;
        private long _sampledAt;
        private long _lastOutput;
        private bool _stopped;

        /// <summary>The program whose exit closed the game, or null while it
        /// runs or none is known. It stays in the list, so the others' output
        /// is still held against its own. Its handle is gone.</summary>
        private Program _exited;
        private long _closedAt;

        /// <summary>The counted program that was in front at the last output,
        /// or one that a look has found since. PadForge, the shell and Steam in
        /// front leave it as it is.</summary>
        private Program _lastInFront;

        /// <param name="closedNow">Runs on the thread pool when the game has
        /// closed.</param>
        internal GameProgramWatch(Action closedNow = null) => _closedNow = closedNow;

        /// <summary>Whether the game is known and still runs.</summary>
        internal bool Runs
        {
            get { lock (_gate) return _exited == null && _programs.Count > 0; }
        }

        /// <summary>Whether a look between outputs can still find the game:
        /// no program is known, or the one that is may be its
        /// launcher.</summary>
        internal bool LooksOn
        {
            get { lock (_gate) return !_stopped && (_exited ?? Most()) is not { MayBeALauncher: false }; }
        }

        /// <summary>Test seam: the process in front.</summary>
        internal static Func<uint> FrontSeam;

        /// <summary>Set by the test host (TestHostFences) and never by the
        /// app: the PC's own front window is not asked, so no program of the
        /// bench is held or waited on.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Output for the controller, and whose it is: once the game
        /// has closed, only output that sets a light starts another.</summary>
        internal GameOutput NoteOutput(long now, bool setsLight)
        {
            lock (_gate)
            {
                _lastOutput = now;
                if (_exited != null && now - _closedAt < LastOutputMs)
                {
                    if (now - _closedAt < TailMs) return GameOutput.TheGame;
                    Reopen();
                }
                SampleWhenDue(now, output: true);
                if (_exited == null) return GameOutput.TheGame;
                if (!setsLight) return GameOutput.NotTheGame;
                Forget();
                SampleWhenDue(now, output: true);
                return GameOutput.AnotherGame;
            }
        }

        /// <summary>A look at the program in front with no output. It counts
        /// for no program, and finds the game a launcher has started, or a
        /// first program while none is known.</summary>
        internal void Look(long now)
        {
            lock (_gate)
                if (LooksOn) SampleWhenDue(now, output: false);
        }

        private void SampleWhenDue(long now, bool output)
        {
            if (_stopped || (_sampledAt != 0 && now - _sampledAt < SampleMs)) return;
            _sampledAt = Math.Max(now, 1);
            Sample(output);
        }

        private void Sample(bool output)
        {
            uint id = FrontSeam?.Invoke() ?? Front();
            if (id == 0 || id == (uint)Environment.ProcessId) return;
            var seen = _programs.Find(p => p.Id == id && p != _exited);
            if (seen != null)
            {
                if (!output) return;
                if (_exited != null)
                {
                    if (seen != Most()) return;
                    Reopen();
                }
                seen.Samples++;
                _lastInFront = seen;
                return;
            }

            // What comes to the front after the game closed is not that game,
            // and without output only a first program counts. One that a
            // launcher started takes the launcher's place all the same.
            bool counts = _exited == null && _programs.Count < (output ? MostPrograms : 1);
            if (!counts && !_programs.Exists(CanBeALauncher)) return;
            seen = Open(id);
            if (seen == null) return;
            var launcher = LauncherOf(seen);
            if (launcher == null && !counts)
            {
                seen.Exit.Dispose();
                return;
            }
            _programs.Add(seen);
            _lastInFront = seen;
            seen.Wait = ThreadPool.RegisterWaitForSingleObject(seen.Exit, (_, _) => Exited(seen), null,
                Timeout.Infinite, executeOnlyOnce: true);
            for (; launcher != null; launcher = LauncherOf(seen)) Follow(seen, launcher);
        }

        /// <summary>Whether a program that comes to the front now can be the
        /// game of this one.</summary>
        private bool CanBeALauncher(Program program)
            => program.MayBeALauncher && (_exited == null || program == _exited);

        /// <summary>A program behind <paramref name="game"/> that can be its
        /// launcher, or null.</summary>
        private Program LauncherOf(Program game)
            => _programs.Find(p => CanBeALauncher(p) && IsBehind(p.Id, p.StartedAt, game.StartedBy));

        /// <summary>The program with this id, ready to be watched, or null
        /// when it never counts or has exited.</summary>
        private Program Open(uint id)
        {
            IntPtr handle = ProcessImage.OpenWatched(id, ref _path, out string path);
            if (handle == IntPtr.Zero) return null;
            // A handle that answers no wait would end the thread pool's own.
            if (s_beside.Contains(Path.GetFileNameWithoutExtension(path)) || !ProcessImage.StillRuns(handle))
            {
                ProcessImage.Close(handle);
                return null;
            }
            var start = StartOf(handle);
            return new Program
            {
                Id = id,
                StartedAt = start.At,
                StartedBy = Starters(start, StartOf),
                Samples = 1,
                Exit = new ProcessWait(handle),
            };
        }

        /// <summary>Which program started one, by its id, and when that one
        /// itself started, in GetProcessTimes' units. 0 where Windows does not
        /// say.</summary>
        internal readonly record struct Start(uint By, long At);

        private static Start StartOf(IntPtr process)
            => new(ProcessImage.StartedBy(process), GetProcessTimes(process, out long at, out _, out _, out _) ? at : 0);

        private Start StartOf(uint id)
        {
            IntPtr handle = ProcessImage.OpenWatched(id, ref _path, out _);
            if (handle == IntPtr.Zero) return default;
            try { return StartOf(handle); }
            finally { ProcessImage.Close(handle); }
        }

        /// <summary>The programs behind one, the nearest first and
        /// <see cref="MostStarters"/> at most: each by its id, with the start
        /// of the program it started. One that is gone still counts and is the
        /// last. Windows gives its id to another program in time, and that one
        /// is younger than the program it seems to have started, so it does not
        /// count.</summary>
        internal static Start[] Starters(Start of, Func<uint, Start> read)
        {
            var behind = new List<Start>(MostStarters);
            while (of.By != 0 && behind.Count < MostStarters)
            {
                var by = read(of.By);
                if (by.At > of.At) break;
                behind.Add(of);
                of = by;
            }
            return behind.ToArray();
        }

        /// <summary>Whether a program with this id and this start is one of
        /// those behind another. The id alone does not say so: the one behind
        /// can be gone, with its id given to this program later.</summary>
        internal static bool IsBehind(uint id, long at, Start[] behind)
            => Array.Exists(behind, started => started.By == id && at <= started.At);

        /// <summary>The game takes its launcher's place, with the output
        /// counted for it.</summary>
        private void Follow(Program game, Program launcher)
        {
            game.Samples += launcher.Samples;
            if (_lastInFront == launcher) _lastInFront = game;
            if (launcher == _exited) Reopen();
            else
            {
                _programs.Remove(launcher);
                Release(launcher);
            }
        }

        /// <summary>The program that exited was not the game.</summary>
        private void Reopen()
        {
            _programs.Remove(_exited);
            _exited = null;
        }

        /// <summary>The program in front for most of the output, the one seen
        /// first where two are even.</summary>
        private Program Most()
        {
            Program most = null;
            foreach (var program in _programs)
                if (most == null || program.Samples > most.Samples) most = program;
            return most;
        }

        private void Exited(Program program)
        {
            lock (_gate)
            {
                if (!_programs.Contains(program)) return;
                Release(program);
                long now = Environment.TickCount64;
                var most = Most();
                bool closes = _exited == null
                    && (program == most
                        || (program == _lastInFront && now - _lastOutput <= LastOutputMs
                            && (!program.MayBeALauncher || most.MayBeALauncher)));
                if (!closes)
                {
                    _programs.Remove(program);
                    return;
                }
                _exited = program;
                _closedAt = now;
                if (program.MayBeALauncher)
                {
                    var game = _programs.Find(p => IsBehind(program.Id, program.StartedAt, p.StartedBy));
                    if (game != null) Follow(game, program);
                    else Sample(output: false);
                }
                // The next output looks at once which program is in front.
                _sampledAt = 0;
                if (_exited == null) return;
            }
            _closedNow?.Invoke();
        }

        /// <summary>Starts over with no program known.</summary>
        internal void Forget()
        {
            lock (_gate)
            {
                Drop();
                _sampledAt = 0;
            }
        }

        /// <summary>Lets go of every program for good: the controller is
        /// gone.</summary>
        internal void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                Drop();
            }
        }

        private void Drop()
        {
            foreach (var program in _programs)
                if (program != _exited) Release(program);
            _programs.Clear();
            _exited = null;
            _lastInFront = null;
        }

        /// <summary>The registration keeps the handle open until its wait
        /// thread has let go of it.</summary>
        private static void Release(Program program)
        {
            program.Wait.Unregister(null);
            program.Exit.Dispose();
        }

        /// <summary>The process whose window is in front.</summary>
        private static uint Front()
        {
            if (OffLimitsForTest) return 0;
            return InFront(GetForegroundWindow(), CoreWindowIn, ProcessOf);
        }

        /// <summary>The process a front window is, or 0 with no window. A
        /// Store app's window belongs to the frame host, and the app is the
        /// process of the core window inside it.</summary>
        internal static uint InFront(IntPtr window, Func<IntPtr, IntPtr> coreWindowIn, Func<IntPtr, uint> processOf)
        {
            if (window == IntPtr.Zero) return 0;
            IntPtr core = coreWindowIn(window);
            return processOf(core != IntPtr.Zero ? core : window);
        }

        private static IntPtr CoreWindowIn(IntPtr window)
            => FindWindowExW(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);

        private static uint ProcessOf(IntPtr window)
        {
            GetWindowThreadProcessId(window, out uint id);
            return id;
        }

        private sealed class ProcessWait : WaitHandle
        {
            public ProcessWait(IntPtr process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string title);
    }
}
