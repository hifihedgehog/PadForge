using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Which program the game is, and whether it has closed (#629). The
    /// programs are real ones, the tests' helper asleep, so each exit comes
    /// through Windows' own wait on a process. The window in front is the
    /// seam's.
    ///
    /// <para>The watch stamps an exit with the clock, so the times a test
    /// passes for output after one are counted from there.</para>
    /// </summary>
    [Collection("PeripheralOutputStatics")]
    public sealed class GameProgramWatchTests : IDisposable
    {
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);
        private const int Close = GameColorHold.UntilGameCloses;

        private readonly List<Process> _programs = new();
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "PadForge-watch-" + Guid.NewGuid().ToString("N"));
        private readonly ManualResetEventSlim _heard = new();
        private readonly GameProgramWatch _watch;
        private uint _front;
        private int _asked;
        private int _closes;

        public GameProgramWatchTests()
        {
            GameLightbarCapture.ResetForTest();
            GameProgramWatch.FrontSeam = () =>
            {
                Interlocked.Increment(ref _asked);
                return _front;
            };
            _watch = new GameProgramWatch(() =>
            {
                Interlocked.Increment(ref _closes);
                _heard.Set();
            });
        }

        public void Dispose()
        {
            _watch.Stop();
            GameProgramWatch.FrontSeam = null;
            GameLightbarCapture.ResetForTest();
            foreach (var program in _programs)
            {
                if (!program.HasExited) program.Kill();
                program.WaitForExit((int)Bound.TotalMilliseconds);
                program.Dispose();
            }
            try { Directory.Delete(_folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>A program that runs until it is ended, under the name
        /// asked for.</summary>
        private Process Run(string name = null)
        {
            string exe = PluginLauncherTests.ProbeExe;
            Assert.True(File.Exists(exe), "the helper was not built beside the tests: " + exe);
            if (name != null)
            {
                string folder = Path.Combine(_folder, name), named = Path.Combine(folder, name + ".exe");
                Directory.CreateDirectory(folder);
                foreach (string file in Directory.GetFiles(Path.GetDirectoryName(exe)))
                    File.Copy(file, file == exe ? named : Path.Combine(folder, Path.GetFileName(file)));
                exe = named;
            }
            var program = Process.Start(new ProcessStartInfo(exe, "sleep 120000")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            Assert.NotNull(program);
            Assert.False(program.HasExited);
            _programs.Add(program);
            return program;
        }

        /// <summary>A launcher and the game it started, by itself or through
        /// a program between the two, all running until they are
        /// ended.</summary>
        private (Process Launcher, Process Game) Launch(bool through = false)
        {
            string exe = PluginLauncherTests.ProbeExe;
            Assert.True(File.Exists(exe), "the helper was not built beside the tests: " + exe);
            var launcher = Process.Start(new ProcessStartInfo(exe, (through ? "relay" : "launch") + " 120000")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            Assert.NotNull(launcher);
            _programs.Add(launcher);
            // The game comes last, behind the program that started it.
            string line = launcher.StandardOutput.ReadLine();
            string[] started = line?.Split(' ') ?? [];
            Assert.Equal(through ? 2 : 1, started.Length);
            foreach (string id in started)
            {
                Assert.True(int.TryParse(id, out int number), "the launcher names what it started: " + line);
                _programs.Add(Process.GetProcessById(number));
            }
            return (launcher, _programs[^1]);
        }

        private static void End(Process program)
        {
            program.Kill();
            Assert.True(program.WaitForExit((int)Bound.TotalMilliseconds), "the program ended");
        }

        /// <summary>Ends the game, waits until the watch has heard it, and
        /// says a time right after.</summary>
        private long CloseGame(Process game)
        {
            End(game);
            Assert.True(_heard.Wait(Bound), "the exit is heard");
            return Environment.TickCount64;
        }

        /// <summary>Ends a program beside the game, and waits until the watch
        /// has let go of it or has taken its exit for the game's.</summary>
        private void EndBeside(Process program)
        {
            int known = Known;
            End(program);
            Assert.True(SpinWait.SpinUntil(() => Known < known || !_watch.Runs, Bound), "the exit is heard");
        }

        private static T Of<T>(object of, string field)
            => (T)of.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(of);

        private int Known => Of<ICollection>(_watch, "_programs").Count;

        /// <summary>The handles a watch holds, one for each program it
        /// knows.</summary>
        private static SafeWaitHandle[] Held(GameProgramWatch watch)
            => Of<IEnumerable>(watch, "_programs").Cast<object>()
                .Select(program => Of<WaitHandle>(program, "Exit").SafeWaitHandle).ToArray();

        /// <summary>The thread pool's wait keeps a handle open as the watch
        /// does, so one is closed only when both have let go of
        /// it.</summary>
        private static void AreClosed(SafeWaitHandle[] handles)
            => Assert.All(handles, handle => Assert.True(SpinWait.SpinUntil(() => handle.IsClosed, Bound), "the handle is closed"));

        /// <summary>How many handles this process has on a program, the
        /// test's own among them.</summary>
        private static int HandlesOn(Process program)
        {
            IntPtr own = program.Handle;
            int count = 0;
            for (int handle = 4; handle < 0x40000; handle += 4)
                if (CompareObjectHandles(handle, own)) count++;
            return count;
        }

        [DllImport("kernelbase.dll")]
        private static extern bool CompareObjectHandles(IntPtr first, IntPtr second);

        /// <summary>Waits until the watch has looked at the window in front
        /// again and is done with it.</summary>
        private void WaitForALook(int asked)
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _asked) > asked, Bound), "the window in front is asked");
            // The look holds the watch's lock, which this takes.
            _ = _watch.Runs;
        }

        /// <summary>Output with <paramref name="program"/> in front for as
        /// many looks as asked for, ending at <paramref name="until"/>.</summary>
        private void Output(Process program, int looks, long until)
        {
            _front = (uint)program.Id;
            for (int i = looks - 1; i >= 0; i--)
                Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(until - i * GameProgramWatch.SampleMs, setsLight: false));
        }

        [Fact]
        public void TheProgramInFrontWhileOutputArrives_IsTheGame_UntilItExits()
        {
            var game = Run();
            Assert.False(_watch.Runs, "no output yet");
            Output(game, 1, Environment.TickCount64);
            Assert.True(_watch.Runs);

            long closed = CloseGame(game);
            Assert.False(_watch.Runs);
            Assert.Equal(1, _closes);

            // Output that sets no light is not the game's any more, whatever
            // is in front.
            _front = (uint)Run().Id;
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + 5000, setsLight: false));
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + 5250, setsLight: false));
            Assert.False(_watch.Runs);
            // The first light after it is another game's, and that one is
            // known at once.
            Assert.Equal(GameOutput.AnotherGame, _watch.NoteOutput(closed + 5500, setsLight: true));
            Assert.True(_watch.Runs);
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + 5750, setsLight: true));
        }

        /// <summary>A game's last frames can arrive after its exit is heard,
        /// and they are still its own.</summary>
        [Fact]
        public void AFrameRightAfterTheExit_IsTheGamesLast()
        {
            var game = Run();
            Output(game, 1, Environment.TickCount64);
            CloseGame(game);
            long closed = Of<long>(_watch, "_closedAt");
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed, setsLight: true));
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + GameProgramWatch.TailMs - 1, setsLight: true));
            Assert.False(_watch.Runs, "the game stays closed");
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + GameProgramWatch.LastOutputMs, setsLight: false));
            Assert.False(_watch.Runs);
        }

        /// <summary>Output that goes on past the exit shows the program was a
        /// launcher, or a window beside the game.</summary>
        [Fact]
        public void OutputThatGoesOnAfterTheExit_TakesTheCloseBack()
        {
            var launcher = Run();
            var game = Run();
            Output(launcher, 1, Environment.TickCount64);
            CloseGame(launcher);
            long closed = Of<long>(_watch, "_closedAt");
            _front = (uint)game.Id;
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + GameProgramWatch.TailMs, setsLight: false));
            Assert.True(_watch.Runs, "the game is the one in front now");
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + 60_000, setsLight: false));
        }

        /// <summary>A browser someone switched to for a while exits long after
        /// the last output: the game, in front for most of it, still
        /// runs.</summary>
        [Fact]
        public void AProgramInFrontForLessOfTheOutput_EndsNothingWhenItExits()
        {
            var game = Run();
            var browser = Run();
            long past = Environment.TickCount64 - 60_000;
            Output(game, 4, past);
            Output(browser, 2, past + 1000);
            Assert.Equal(2, Known);

            End(browser);
            Assert.True(SpinWait.SpinUntil(() => Known == 1, Bound), "the exit is heard");
            Assert.True(_watch.Runs);
            Assert.Equal(0, _closes);

            CloseGame(game);
            Assert.Equal(1, _closes);
        }

        /// <summary>A game started from a launcher that was in front longer
        /// exits as its output stops, so it was the game. Output that comes
        /// back behind the launcher shows it was not.</summary>
        [Fact]
        public void AProgramThatExitsAsTheOutputStops_WasTheGame()
        {
            var launcher = Run();
            var game = Run();
            // Dated ahead, so a slow exit still comes within three seconds of
            // the last output.
            long last = Environment.TickCount64 + 20_000;
            Output(launcher, 4, last - 1000);
            Output(game, 1, last);
            CloseGame(game);
            long closed = Of<long>(_watch, "_closedAt");
            Assert.False(_watch.Runs);

            _front = (uint)Run().Id;
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + 5000, setsLight: false));
            _front = (uint)launcher.Id;
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + 60_000, setsLight: false));
            Assert.True(_watch.Runs);
        }

        /// <summary>A browser that was in front for a second of the output at
        /// most is not the game, also when it exits right after the last
        /// output.</summary>
        [Fact]
        public void AShortLookAtAnotherProgram_EndsNothing_WhenThatOneExits()
        {
            var game = Run();
            var browser = Run();
            long last = Environment.TickCount64 + 20_000;
            Output(game, GameProgramWatch.LauncherSamples + 1, last - 1000);
            Output(browser, GameProgramWatch.LauncherSamples, last);
            Assert.Equal(2, Known);

            End(browser);
            Assert.True(SpinWait.SpinUntil(() => Known == 1, Bound), "the exit is heard");
            Assert.True(_watch.Runs);
            Assert.Equal(0, _closes);
        }

        /// <summary>A browser that was open for longer than a second of the
        /// output is closed, and the game is in front again before the
        /// browser's process ends. That exit comes right after the last output
        /// and is still not the game's.</summary>
        [Fact]
        public void ABrowserThatEndsBehindTheGame_ClosesNothing()
        {
            var game = Run();
            var browser = Run();
            long last = Environment.TickCount64 + 20_000;
            Output(game, 100, last - 5000);
            Output(browser, GameProgramWatch.LauncherSamples + 1, last - 1000);
            Output(game, 1, last);

            EndBeside(browser);
            Assert.True(_watch.Runs);
            Assert.Equal(0, _closes);

            CloseGame(game);
            Assert.False(_watch.Runs);
        }

        /// <summary>A game in front for more than a second of the output has
        /// closed when it exits as the output stops, also beside a program
        /// that was in front for longer.</summary>
        [Fact]
        public void AGameInFrontForLessThanAnotherProgram_HasClosed_WhenTheOutputStopsWithIt()
        {
            var other = Run();
            var game = Run();
            long last = Environment.TickCount64 + 20_000;
            Output(other, 10, last - 2000);
            Output(game, GameProgramWatch.LauncherSamples + 2, last);
            CloseGame(game);
            Assert.False(_watch.Runs);
            Assert.Equal(1, _closes);
        }

        /// <summary>Eight programs are counted, so a long game does not hold
        /// every window someone switches to: the ninth is not counted, and no
        /// handle on it stays open.</summary>
        [Fact]
        public void EightProgramsAreCounted_AndTheNinthIsLetGo()
        {
            long at = Environment.TickCount64;
            var first = Run();
            int own = HandlesOn(first);
            Output(first, 1, at);
            Assert.Equal(own + 1, HandlesOn(first));
            for (int i = 1; i < GameProgramWatch.MostPrograms; i++) Output(Run(), 1, at += GameProgramWatch.SampleMs);
            Assert.Equal(GameProgramWatch.MostPrograms, Known);

            var ninth = Run();
            own = HandlesOn(ninth);
            int asked = _asked;
            Output(ninth, 1, at + GameProgramWatch.SampleMs);
            Assert.Equal(asked + 1, _asked);
            Assert.Equal(GameProgramWatch.MostPrograms, Known);
            Assert.Equal(own, HandlesOn(ninth));
        }

        /// <summary>A Store app's window is its frame host's, which is in
        /// front beside a game and never counts, so the app is found through
        /// the core window in the frame.</summary>
        [Fact]
        public void AStoreGameInItsFrame_IsTheGameAndNotTheFrame()
        {
            IntPtr frame = 10, core = 11, desktopGame = 20;
            IntPtr CoreWindowIn(IntPtr window) => window == frame ? core : IntPtr.Zero;
            uint ProcessOf(IntPtr window) => (uint)window * 100;
            Assert.Equal(1100u, GameProgramWatch.InFront(frame, CoreWindowIn, ProcessOf));
            Assert.Equal(2000u, GameProgramWatch.InFront(desktopGame, CoreWindowIn, ProcessOf));
            Assert.Equal(0u, GameProgramWatch.InFront(IntPtr.Zero, _ => frame, _ => 1));

            Assert.Contains("=> FindWindowExW(window, IntPtr.Zero, \"Windows.UI.Core.CoreWindow\", null);",
                ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "GameProgramWatch.cs"));
        }

        // ── Launchers ──

        /// <summary>The first color comes with the launcher in front. The game
        /// it started, by itself or through another program, takes its place,
        /// so the launcher's exit means nothing and the game's ends
        /// it.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(GameProgramWatch.LauncherSamples, false)]
        [InlineData(GameProgramWatch.LauncherSamples, true)]
        public void TheGameALauncherStarted_TakesItsPlace(int looks, bool through)
        {
            var (launcher, game) = Launch(through);
            long now = Environment.TickCount64;
            Output(launcher, looks, now);
            var held = Held(_watch);
            Output(game, 1, now + GameProgramWatch.SampleMs);
            Assert.Equal(1, Known);
            AreClosed(held);

            End(launcher);
            Assert.False(_heard.Wait(300));
            Assert.True(_watch.Runs);

            CloseGame(game);
            Assert.False(_watch.Runs);
            Assert.Equal(1, _closes);
        }

        /// <summary>The game set its color, said nothing more, and came to the
        /// front behind its launcher's exit.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(GameProgramWatch.LauncherSamples)]
        public void ALauncherThatExitsBehindItsGame_ClosesNothing(int looks)
        {
            var (launcher, game) = Launch();
            long now = Environment.TickCount64;
            Output(launcher, looks, now);
            _front = (uint)game.Id;
            int asked = _asked;
            End(launcher);
            WaitForALook(asked);
            Assert.True(_watch.Runs);
            Assert.Equal(1, Known);
            Assert.Equal(0, _closes);

            // The game's own output counts for it at once, however short ago
            // the launcher's last look was.
            asked = _asked;
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(now + 10, setsLight: false));
            Assert.Equal(asked + 1, _asked);

            CloseGame(game);
            Assert.Equal(1, _closes);
        }

        /// <summary>The game was in front before the launcher that started it,
        /// by itself or through another program. The launcher's exit hands its
        /// output on to the game it left behind and closes nothing.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ALauncherSeenAfterItsGame_ClosesNothingWhenItExits(bool through)
        {
            var (launcher, game) = Launch(through);
            long last = Environment.TickCount64 + 20_000;
            Output(game, 1, last - GameProgramWatch.SampleMs);
            Output(launcher, 1, last);
            Assert.Equal(2, Known);

            EndBeside(launcher);
            Assert.True(_watch.Runs);
            Assert.Equal(1, Known);
            Assert.Equal(0, _closes);

            CloseGame(game);
            Assert.False(_watch.Runs);
        }

        /// <summary>A launcher started another one, and both were in front
        /// while output came. The game behind the two takes the place of
        /// both.</summary>
        [Fact]
        public void TheGameBehindTwoLaunchers_TakesThePlaceOfBoth()
        {
            var (first, game) = Launch(through: true);
            var second = _programs[^2];
            long now = Environment.TickCount64;
            Output(second, 1, now);
            Output(first, 2, now + 2 * GameProgramWatch.SampleMs);
            Assert.Equal(2, Known);
            Output(game, 1, now + 3 * GameProgramWatch.SampleMs);
            Assert.Equal(1, Known);

            CloseGame(game);
            Assert.False(_watch.Runs);
        }

        /// <summary>The way up from a game goes through each program that
        /// started the next. One that is gone still counts and is the last,
        /// for Windows keeps its id with the game. A younger program is one
        /// that was given such an id later, and it started nothing here,
        /// whether it runs or has closed. Four are looked up at most.</summary>
        [Fact]
        public void TheProgramsBehindAGame_AreTheOnesThatStartedIt()
        {
            static GameProgramWatch.Start[] Starters(uint by, params (uint Id, uint By, long At)[] running)
                => GameProgramWatch.Starters(new GameProgramWatch.Start(by, 100),
                    id => running.Where(p => p.Id == id).Select(p => new GameProgramWatch.Start(p.By, p.At)).SingleOrDefault());
            static uint[] Behind(uint by, params (uint Id, uint By, long At)[] running)
                => Starters(by, running).Select(started => started.By).ToArray();

            Assert.Equal(new uint[] { 2, 1 }, Behind(2, (2, 1, 90), (1, 0, 80)));
            Assert.Equal(new uint[] { 2, 1 }, Behind(2, (2, 1, 90)));
            Assert.Equal(new uint[] { 2 }, Behind(2, (2, 1, 90), (1, 0, 95)));
            Assert.Equal(new uint[] { 2 }, Behind(2, (2, 0, 100)));
            Assert.Empty(Behind(2, (2, 1, 110), (1, 0, 80)));
            Assert.Empty(Behind(0));
            Assert.Equal(new uint[] { 9, 8, 7, 6 }, Behind(9, (9, 8, 90), (8, 7, 80), (7, 6, 70), (6, 5, 60), (5, 0, 50)));

            // 2 started the game, and 1, which is gone, started 2.
            var behind = Starters(2, (2, 1, 90));
            Assert.True(GameProgramWatch.IsBehind(2, 90, behind));
            Assert.True(GameProgramWatch.IsBehind(1, 80, behind));
            Assert.False(GameProgramWatch.IsBehind(2, 110, behind), "younger than the game");
            Assert.False(GameProgramWatch.IsBehind(1, 95, behind), "younger than 2");
        }

        /// <summary>A program closes that has the id of an earlier one, and
        /// that earlier one had started the other program here. The other
        /// program does not take the closed one's place, neither when it was in
        /// front before nor when it comes to the front now.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnIdThatWindowsGaveOutAgain_NamesNoLauncher(bool before)
        {
            var (closing, other) = Launch();
            long last = Environment.TickCount64 + 20_000;
            if (before) Output(other, 1, last - GameProgramWatch.SampleMs);
            Output(closing, 1, last);
            // As if it had been given its id after the other one's start.
            object known = Of<IEnumerable>(_watch, "_programs").Cast<object>().Single(p => Of<uint>(p, "Id") == closing.Id);
            known.GetType().GetField("StartedAt").SetValue(known, long.MaxValue);

            _front = (uint)other.Id;
            CloseGame(closing);
            Assert.False(_watch.Runs);
            Assert.Equal(1, _closes);
        }

        /// <summary>A launcher was in front at the last output and exits. The
        /// game it had started before stands in its place, so it has closed
        /// when it exits as the output stops, also beside a program counted as
        /// much.</summary>
        [Fact]
        public void AGameThatTookItsLaunchersPlace_HasClosed_WhenTheOutputStopsWithIt()
        {
            var other = Run();
            var (launcher, game) = Launch();
            long last = Environment.TickCount64 + 20_000;
            Output(other, 2, last - 1000);
            Output(game, 1, last - GameProgramWatch.SampleMs);
            Output(launcher, 1, last);
            EndBeside(launcher);
            Assert.Equal(2, Known);

            CloseGame(game);
            Assert.False(_watch.Runs);
            Assert.Equal(1, _closes);
        }

        /// <summary>A browser was in front at the last output, and then the
        /// watcher's look finds the game a launcher has started. The browser
        /// closes nothing when it ends behind that game.</summary>
        [Fact]
        public void ABrowserThatEndsBehindALaunchersGame_ClosesNothing()
        {
            var (launcher, game) = Launch();
            var browser = Run();
            long last = Environment.TickCount64 + 20_000;
            Output(launcher, 2, last - GameProgramWatch.SampleMs);
            Output(browser, 1, last);
            _front = (uint)game.Id;
            _watch.Look(last + GameProgramWatch.LookMs);
            Assert.Equal(2, Known);

            EndBeside(browser);
            Assert.True(_watch.Runs);
            Assert.Equal(0, _closes);
        }

        /// <summary>The launcher is gone before the game has a window. The
        /// watcher's look finds the game then, without any output.</summary>
        [Fact]
        public void ALauncherGoneBeforeItsGamesWindow_IsFollowedByALook()
        {
            var (launcher, game) = Launch();
            Output(launcher, 1, Environment.TickCount64);
            _front = 0;
            long closed = CloseGame(launcher);
            Assert.False(_watch.Runs);
            Assert.True(_watch.LooksOn, "its game may still come");

            _front = (uint)game.Id;
            _watch.Look(closed + GameProgramWatch.LookMs);
            Assert.True(_watch.Runs);
            Assert.Equal(GameOutput.TheGame, _watch.NoteOutput(closed + 60_000, setsLight: false));
        }

        /// <summary>A launcher that stays open is in front again when its game
        /// has closed. Output then is not the game's.</summary>
        [Fact]
        public void ALauncherThatStaysOpen_IsNotTakenForItsGame()
        {
            var (launcher, game) = Launch();
            long now = Environment.TickCount64;
            Output(launcher, 2, now);
            Output(game, 1, now + GameProgramWatch.SampleMs);
            _front = (uint)launcher.Id;
            long closed = CloseGame(game);
            Assert.False(_watch.Runs);

            _watch.Look(closed + GameProgramWatch.LookMs);
            Assert.False(_watch.Runs);
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + 5000, setsLight: false));
            Assert.False(_watch.Runs);
        }

        /// <summary>What a game starts, a browser or a report of its crash, is
        /// not the game once a second of output has shown which one is:
        /// neither while it runs nor when it stays behind the game's
        /// exit.</summary>
        [Fact]
        public void AProgramTheGameStarts_DoesNotTakeItsPlace()
        {
            var (game, helper) = Launch();
            long last = Environment.TickCount64;
            Output(game, GameProgramWatch.LauncherSamples + 1, last);
            Output(helper, 1, last + GameProgramWatch.SampleMs);
            Assert.Equal(2, Known);

            long closed = CloseGame(game);
            Assert.False(_watch.Runs);
            Assert.False(_watch.LooksOn);
            _watch.Look(closed + GameProgramWatch.LookMs);
            Assert.False(_watch.Runs);
            Assert.Equal(GameOutput.NotTheGame, _watch.NoteOutput(closed + 5000, setsLight: false));
        }

        /// <summary>PadForge's own window, Steam's and a program that is gone
        /// are in front beside a game and are never taken for it. The same
        /// program under another name is.</summary>
        [Fact]
        public void PadForgeSteamAndAnExitedProgram_AreNeverTheGame()
        {
            long now = 1_000_000;
            _front = (uint)Environment.ProcessId;
            _watch.NoteOutput(now, setsLight: true);
            Assert.False(_watch.Runs);

            _front = (uint)Run("steam").Id;
            _watch.NoteOutput(now += GameProgramWatch.SampleMs, setsLight: true);
            _watch.NoteOutput(now += GameProgramWatch.SampleMs, setsLight: true);
            Assert.False(_watch.Runs);

            // Its Process object still holds it, so its id still opens.
            var gone = Run();
            End(gone);
            _front = (uint)gone.Id;
            _watch.NoteOutput(now += GameProgramWatch.SampleMs, setsLight: true);
            Assert.False(_watch.Runs);

            _front = (uint)Run("steamgame").Id;
            _watch.NoteOutput(now += GameProgramWatch.SampleMs, setsLight: true);
            Assert.True(_watch.Runs);
        }

        /// <summary>A second of output a millisecond apart asks four times,
        /// and no output asks nothing.</summary>
        [Fact]
        public void TheWindowInFrontIsAsked_FourTimesASecondAtMost()
        {
            Assert.Equal(0, _asked);
            for (int ms = 0; ms < 1000; ms++) _watch.NoteOutput(1_000_000 + ms, setsLight: true);
            Assert.Equal(4, _asked);
        }

        /// <summary>A game that sets its color once, before it has a window:
        /// the watcher's own look finds it later. The looks end when a second
        /// of output has shown the game, and they count for no
        /// program.</summary>
        [Fact]
        public void ALookBetweenOutputs_FindsAGameThatHadNoWindowYet()
        {
            long at = 1_000_000;
            _watch.NoteOutput(at, setsLight: true);
            Assert.False(_watch.Runs);
            var game = Run();
            _front = (uint)game.Id;
            _watch.Look(at += GameProgramWatch.LookMs);
            Assert.True(_watch.Runs);

            int asked = _asked;
            for (int i = 0; i < 10; i++) _watch.Look(at += GameProgramWatch.LookMs);
            Assert.Equal(asked + 10, _asked);
            Assert.True(_watch.LooksOn, "it may still be a launcher");

            Output(game, GameProgramWatch.LauncherSamples, at + 2000);
            Assert.False(_watch.LooksOn);
            asked = _asked;
            _watch.Look(at + 60_000);
            Assert.Equal(asked, _asked);
        }

        /// <summary>Once the controller is gone nothing is watched, no handle
        /// on a program stays open and no exit is reported.</summary>
        [Fact]
        public void AStoppedWatch_LetsGoOfEveryProgram()
        {
            var game = Run();
            Output(game, 1, Environment.TickCount64);
            var held = Held(_watch);
            Assert.Single(held);
            _watch.Stop();
            Assert.Equal(0, Known);
            Assert.False(_watch.Runs);
            AreClosed(held);
            _watch.NoteOutput(Environment.TickCount64 + 5000, setsLight: true);
            Assert.False(_watch.Runs);
            End(game);
            Assert.False(_heard.Wait(300));
        }

        /// <summary>A watch that starts over lets go of every program too, and
        /// the next output asks at once which one is in front.</summary>
        [Fact]
        public void AWatchThatStartsOver_LetsGoOfEveryProgram()
        {
            var game = Run();
            long now = Environment.TickCount64;
            Output(Run(), 1, now);
            Output(game, 1, now + GameProgramWatch.SampleMs);
            var held = Held(_watch);
            Assert.Equal(2, held.Length);
            _watch.Forget();
            Assert.Equal(0, Known);
            AreClosed(held);

            Output(game, 1, now + GameProgramWatch.SampleMs + 1);
            Assert.Equal(1, Known);
        }

        // ── With the lights ──

        private static void Color(GameLightbar bar, long at)
        {
            bar.NoteFrame(at, setsColor: true);
            bar.Capture(0x11, 0x22, 0x33, at);
        }

        private static int? Last(GameLightbar bar, long at, int seconds)
        {
            bar.Read(at, seconds, out _, out int? last);
            return last;
        }

        /// <summary>Until the Game Closes: an hour of silence of the running
        /// game keeps the color, and its exit ends it, since that silence has
        /// lasted longer than fifteen seconds already.</summary>
        [Fact]
        public void UntilTheGameCloses_KeepsTheColorThroughAnySilence_AndEndsWithTheGame()
        {
            var bar = new GameLightbar();
            long now = Environment.TickCount64, wrote = now - 3_600_000;
            bar.SetHolds(GameColorHold.SetOf(Close), wrote);
            var game = Run();
            _front = (uint)game.Id;
            Color(bar, wrote);
            Assert.True(bar.GameRuns);
            Assert.Equal(0x112233, Last(bar, now, Close));
            Assert.Equal(long.MaxValue, bar.NextChangeAt(now));

            End(game);
            Assert.True(SpinWait.SpinUntil(() => !bar.GameRuns, Bound), "the exit is heard");
            Assert.Null(Last(bar, Environment.TickCount64, Close));
        }

        /// <summary>The game says nothing for a minute and then rumbles. It ran
        /// all the while, so its color is still there.</summary>
        [Fact]
        public void TheNextOutputOfARunningGame_LeavesItsColor()
        {
            var bar = new GameLightbar();
            long now = Environment.TickCount64, wrote = now - 60_000;
            bar.SetHolds(GameColorHold.SetOf(Close), wrote);
            _front = (uint)Run().Id;
            Color(bar, wrote);
            var frame = bar.NoteFrame(now);
            Assert.Equal((GameOutput.TheGame, true), (frame.Whose, frame.GameRan));
            Assert.Equal(0x112233, Last(bar, now, Close));
        }

        /// <summary>The game matters to a length past fifteen seconds alone. It
        /// is let go when no device has one any more, and when the controller
        /// is gone.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AShorterChoice_OrTheControllersEnd_LetsGoOfTheGame(bool controllerEnds)
        {
            var bar = new GameLightbar();
            long now = Environment.TickCount64;
            bar.SetHolds(GameColorHold.SetOf(Close), now);
            _front = (uint)Run().Id;
            Color(bar, now);
            Assert.True(bar.GameRuns);
            var held = Held(Of<GameProgramWatch>(bar, "_program"));
            Assert.Single(held);

            if (controllerEnds) GameLightbarCapture.WithdrawEverywhere(bar);
            else bar.SetHolds(GameColorHold.DefaultSet, now);
            Assert.False(bar.GameRuns);
            AreClosed(held);
        }

        /// <summary>The watcher itself looks once a second while the color
        /// stands without a known game, and stops with it.</summary>
        [Fact]
        public void AGameWithoutAWindowYet_IsLookedForEachSecond()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.SetOf(Close), Environment.TickCount64);
            GameLightbarCapture.Publish(3, bar);
            long began = Environment.TickCount64;
            Color(bar, began);
            GameLightbarCapture.NotifyChanged(3);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _asked) >= 5, Bound), "it looks without any output");
            // The first question came with the color and one more at the end of
            // the color's first 1.5 seconds. The watcher's first tick asks as
            // well where it comes late. The rest are a second apart.
            Assert.InRange(Environment.TickCount64 - began, 2 * GameProgramWatch.LookMs, long.MaxValue);
            Assert.False(bar.GameRuns);

            _front = (uint)Run().Id;
            Assert.True(SpinWait.SpinUntil(() => bar.GameRuns, Bound), "and finds the game");

            // Fifteen seconds of silence end the looks, not the hold of the
            // game that was found.
            long later = began + GameLightbarCapture.LapseMs;
            Assert.Equal(long.MaxValue, bar.NextChangeAt(later));
            Assert.Equal(0x112233, Last(bar, later, Close));
        }

        /// <summary>A second game that never sets a light rumbles on the same
        /// controller: the first one's color ends on time, counted from its
        /// own last output. Without the setting past fifteen seconds nobody
        /// asks which program it is, as before.</summary>
        [Fact]
        public void ASecondGamesRumble_DoesNotRenewTheClosedOnesColor()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.SetOf(30), 1);
            var game = Run();
            _front = (uint)game.Id;
            long now = Environment.TickCount64;
            Color(bar, now);
            End(game);
            Assert.True(SpinWait.SpinUntil(() => !bar.GameRuns, Bound), "the exit is heard");

            _front = (uint)Run().Id;
            long start = Environment.TickCount64 + 4000;
            for (long at = start; at < now + 30_000; at += 1000)
            {
                Assert.Equal(GameOutput.NotTheGame, bar.NoteFrame(at).Whose);
                Assert.Equal(0x112233, Last(bar, at, 30));
            }
            Assert.Null(Last(bar, now + 30_000, 30));

            var asBefore = new GameLightbar();
            _asked = 0;
            Color(asBefore, now);
            for (long at = now + 1000; at < now + 60_000; at += 1000)
                Assert.Equal(GameOutput.TheGame, asBefore.NoteFrame(at).Whose);
            Assert.Equal(0x112233, Last(asBefore, now + 60_000, GameColorHold.DefaultSeconds));
            Assert.Equal(0, _asked);
        }

        /// <summary>The next game's first light ends what the closed one left:
        /// player lights of its own do not stand beside the old color.</summary>
        [Fact]
        public void AnotherGamesFirstLight_EndsTheClosedOnesColor()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.SetOf(900), 1);
            var game = Run();
            _front = (uint)game.Id;
            Color(bar, Environment.TickCount64);
            End(game);
            Assert.True(SpinWait.SpinUntil(() => !bar.GameRuns, Bound), "the exit is heard");
            long later = Environment.TickCount64 + 10_000;
            Assert.Equal(0x112233, Last(bar, later, 900));

            _front = (uint)Run().Id;
            Assert.Equal(GameOutput.AnotherGame, bar.NoteFrame(later, setsPlayerLights: true).Whose);
            Assert.Null(Last(bar, later, 900));
            Assert.Equal(new GameLightState(GameLightbarPhase.None, 0, 1), bar.State(later));
            Assert.True(bar.GameRuns, "and it is known");
        }

        /// <summary>The same the other way around: the closed game's player
        /// lights do not stand beside the next game's color.</summary>
        [Fact]
        public void AnotherGamesFirstColor_EndsTheClosedOnesPlayerLights()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.SetOf(900), 1);
            var game = Run();
            _front = (uint)game.Id;
            bar.NoteFrame(Environment.TickCount64, setsPlayerLights: true);
            End(game);
            Assert.True(SpinWait.SpinUntil(() => !bar.GameRuns, Bound), "the exit is heard");
            long later = Environment.TickCount64 + 10_000;
            Assert.Equal(1, bar.State(later).PlayerHolds);

            _front = (uint)Run().Id;
            Color(bar, later);
            Assert.Equal(new GameLightState(GameLightbarPhase.Fresh, 1, 0), bar.State(later));
        }
    }
}
