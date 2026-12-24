using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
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

        /// <summary>A launcher and the game it started, both running until
        /// they are ended.</summary>
        private (Process Launcher, Process Game) Launch()
        {
            string exe = PluginLauncherTests.ProbeExe;
            Assert.True(File.Exists(exe), "the helper was not built beside the tests: " + exe);
            var launcher = Process.Start(new ProcessStartInfo(exe, "launch 120000")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            Assert.NotNull(launcher);
            _programs.Add(launcher);
            string line = launcher.StandardOutput.ReadLine();
            Assert.True(int.TryParse(line, out int id), "the launcher names its game: " + line);
            var game = Process.GetProcessById(id);
            _programs.Add(game);
            return (launcher, game);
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

        private static T Of<T>(GameProgramWatch watch, string field)
            => (T)typeof(GameProgramWatch).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(watch);

        private int Known => Of<ICollection>(_watch, "_programs").Count;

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

        // ── Launchers ──

        /// <summary>The first color comes with the launcher in front. The game
        /// it started takes its place, so the launcher's exit means nothing
        /// and the game's ends it.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(GameProgramWatch.LauncherSamples)]
        public void TheGameALauncherStarted_TakesItsPlace(int looks)
        {
            var (launcher, game) = Launch();
            long now = Environment.TickCount64;
            Output(launcher, looks, now);
            Output(game, 1, now + GameProgramWatch.SampleMs);
            Assert.Equal(1, Known);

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
            Output(launcher, looks, Environment.TickCount64);
            _front = (uint)game.Id;
            int asked = _asked;
            End(launcher);
            WaitForALook(asked);
            Assert.True(_watch.Runs);
            Assert.Equal(1, Known);
            Assert.Equal(0, _closes);

            CloseGame(game);
            Assert.Equal(1, _closes);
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

        /// <summary>Once the controller is gone nothing is watched and no exit
        /// is reported.</summary>
        [Fact]
        public void AStoppedWatch_LetsGoOfEveryProgram()
        {
            var game = Run();
            Output(game, 1, Environment.TickCount64);
            _watch.Stop();
            Assert.Equal(0, Known);
            Assert.False(_watch.Runs);
            _watch.NoteOutput(Environment.TickCount64 + 5000, setsLight: true);
            Assert.False(_watch.Runs);
            End(game);
            Assert.False(_heard.Wait(300));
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
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _asked) >= 4, Bound), "it looks without any output");
            // The first question came with the color, and one more at the end
            // of the color's first 1.5 seconds.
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
    }
}
