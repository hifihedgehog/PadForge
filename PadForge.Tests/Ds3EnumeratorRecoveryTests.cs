using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Nefarius.Utilities.DeviceManagement.Exceptions;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Windows' Bluetooth enumerator after a radio restart, and a radio
    /// restart Windows refuses. On a Surface Pro (2026-12-01) audio services
    /// kept a removed Bluetooth sound device open after a radio restart,
    /// which kept BthEnum.sys in memory, and every later load of it failed
    /// (problem 38 on BTH\MS_BTHBRB and BTH\MS_RFCOMM). Restarting the
    /// services, then removing the two nodes and scanning for hardware
    /// changes, loaded it again without a restart of Windows. The Bluetooth
    /// Support Service also refused the radio's removal three times running
    /// (CONFIGRET 23), and PadForge carried on as if the radio had restarted.
    /// </summary>
    public sealed class Ds3EnumeratorRecoveryTests
    {
        private const string Enumerator = @"BTH\MS_BTHBRB\4&1d42d5cf&0&1";
        private const string Rfcomm = @"BTH\MS_RFCOMM\4&1d42d5cf&0&0";

        [Theory]
        [InlineData(@"BTH\MS_BTHBRB\4&1d42d5cf&0&1", true)]
        [InlineData(@"BTH\MS_RFCOMM\4&1d42d5cf&0&0", true)]
        [InlineData(@"bth\ms_bthbrb\4&1d42d5cf&0&1", true)]
        [InlineData(@"BTH\MS_BTHLE\4&1d42d5cf&0&3", false)]
        [InlineData(@"BTH\MS_BTHPAN\4&1d42d5cf&0&2", false)]
        [InlineData(@"BTHENUM\{1cb831ea-79cd-4508-b0fc-85f7c85ae8e0}_LOCALMFG&0000\5&1a58f167&1&000000000000_00000007", false)]
        [InlineData(null, false)]
        public void TheEnumeratorsNodes_AreTheTwoBthEnumServes(string instanceId, bool expected)
            => Assert.Equal(expected, Ds3DriverInstaller.IsEnumeratorNode(instanceId));

        [Theory]
        [InlineData(38u, true)]
        [InlineData(14u, true)]
        [InlineData(0u, false)]
        [InlineData(10u, false)]
        [InlineData(28u, false)]
        public void ANodeIsStuck_OnlyWhileTheOldDriverBlocksIt(uint problem, bool expected)
            => Assert.Equal(expected, Ds3DriverInstaller.IsStuck(new Ds3DriverInstaller.EnumeratorNode(Enumerator, problem, false)));

        [Fact]
        public void AHealthyEnumerator_IsLeftAlone()
        {
            var steps = new FakeSteps(new[] { Started(Enumerator), Started(Rfcomm) });
            var state = new Ds3DriverInstaller.EnumeratorState();
            var log = new List<string>();

            Assert.True(Reload(steps, state, log.Add, () => 1000, out string heldBy));

            Assert.Null(heldBy);
            Assert.Equal(0, steps.AudioRestarts);
            Assert.Empty(steps.Uninstalled);
            Assert.Equal(0, steps.Rescans);
            Assert.Empty(log);
            Assert.False(state.Held(out _));
        }

        /// <summary>The Surface's recovery, in its order: the audio services
        /// restarted, then each stuck node removed and the hardware scanned
        /// again, and the enumerator runs.</summary>
        [Fact]
        public void AStuckEnumerator_RestartsTheAudioServices_ThenRebuildsItsNodes()
        {
            var steps = new FakeSteps(new[] { Stuck(Enumerator, 38), Stuck(Rfcomm, 38) })
            {
                AfterRescan = _ => new[] { Started(Enumerator), Started(Rfcomm) },
            };
            var state = new Ds3DriverInstaller.EnumeratorState();
            var log = new List<string>();

            Assert.True(Reload(steps, state, log.Add, () => 1000, out string heldBy));

            Assert.Null(heldBy);
            Assert.Equal(new[] { "audio", "sleep", "uninstall " + Enumerator, "uninstall " + Rfcomm, "rescan" },
                steps.Order.Where(s => s != "nodes").Take(5).ToArray());
            Assert.Equal(1, steps.AudioRestarts);
            Assert.Equal(0, steps.HolderReads);
            Assert.Contains(log, line => line.Contains("loaded again", StringComparison.Ordinal));
            Assert.False(state.Held(out _));
        }

        /// <summary>A node a restart of its own turned to problem 14 gets the
        /// same rebuild.</summary>
        [Fact]
        public void ANodeAtProblem14_IsRebuiltToo()
        {
            var steps = new FakeSteps(new[] { Stuck(Enumerator, 14), Started(Rfcomm) })
            {
                AfterRescan = _ => new[] { Started(Enumerator), Started(Rfcomm) },
            };

            Assert.True(Reload(steps, new Ds3DriverInstaller.EnumeratorState(),
                _ => { }, () => 1000, out _));

            Assert.Equal(new[] { Enumerator }, steps.Uninstalled.Distinct().ToArray());
        }

        /// <summary>While a program keeps holding the device, every round
        /// fails, and the programs holding a removed device are named.</summary>
        [Fact]
        public void AnEnumeratorStillHeld_NamesWhatHoldsIt_AndSaysSo()
        {
            var steps = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
                HolderNames = new[] { "Dolby DAX API Service", "Music.exe" },
            };
            var state = new Ds3DriverInstaller.EnumeratorState();
            var log = new List<string>();

            Assert.False(Reload(steps, state, log.Add, () => 1000, out string heldBy));

            Assert.Equal("Dolby DAX API Service, Music.exe", heldBy);
            Assert.Equal(Ds3DriverInstaller.ReloadAttempts, steps.Rescans);
            Assert.Equal(Ds3DriverInstaller.ReloadAttempts, steps.Uninstalled.Count);
            Assert.Equal(1, steps.AudioRestarts);
            Assert.Equal(1, steps.HolderReads);
            Assert.True(state.Held(out string remembered));
            Assert.Equal(heldBy, remembered);
            Assert.Contains(log, line => line.Contains("Dolby DAX API Service, Music.exe", StringComparison.Ordinal));
        }

        [Fact]
        public void AnEnumeratorHeldByNothingFound_ReportsNoName()
        {
            var steps = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
            };
            var state = new Ds3DriverInstaller.EnumeratorState();

            Assert.False(Reload(steps, state, _ => { }, () => 1000, out string heldBy));

            Assert.Null(heldBy);
            Assert.True(state.Held(out string remembered));
            Assert.Null(remembered);
        }

        /// <summary>A ceremony restarts the radio several times in a row.
        /// Within a minute of a failed reload the audio services are not
        /// restarted again, and the nodes are still rebuilt, so a program the
        /// user has quit since lets the enumerator load.</summary>
        [Fact]
        public void AReloadSoonAfterAFailure_DoesNotRestartTheAudioServicesAgain()
        {
            var state = new Ds3DriverInstaller.EnumeratorState();
            var held = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
            };
            Assert.False(Reload(held, state, _ => { }, () => 1000, out _));

            var released = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Started(Enumerator) },
            };
            Assert.True(Reload(released, state, _ => { },
                () => 1000 + Ds3DriverInstaller.FailedReloadMemoryMs - 1, out _));
            Assert.Equal(0, released.AudioRestarts);
            Assert.Single(released.Uninstalled);
            Assert.False(state.Held(out _));

            var later = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
            };
            Assert.False(Reload(later, state, _ => { }, () => 5000, out _));
            Assert.Equal(1, later.AudioRestarts);
        }

        /// <summary>The minute counts from the end of the failed reload. Slow
        /// services can keep one going for longer than that, and the next
        /// radio restart of the same ceremony still leaves the audio services
        /// alone.</summary>
        [Fact]
        public void ALongFailedReload_StillKeepsTheAudioServicesFromASecondRestart()
        {
            var state = new Ds3DriverInstaller.EnumeratorState();
            long now = 1000;
            var held = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
                OnAudioRestart = () => now += Ds3DriverInstaller.FailedReloadMemoryMs + 1000,
            };
            Assert.False(Reload(held, state, _ => { }, () => now, out _));
            Assert.Equal(1, held.AudioRestarts);

            var next = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
            };
            now += 5000;
            Assert.False(Reload(next, state, _ => { }, () => now, out _));
            Assert.Equal(0, next.AudioRestarts);
        }

        /// <summary>A rescanned node that has not started yet is waited for,
        /// up to the start wait.</summary>
        [Fact]
        public void ANodeStillStarting_IsWaitedFor()
        {
            int reads = 0;
            var steps = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => ++reads < 4
                    ? new[] { new Ds3DriverInstaller.EnumeratorNode(Enumerator, 0, false) }
                    : new[] { Started(Enumerator) },
            };

            Assert.True(Reload(steps, new Ds3DriverInstaller.EnumeratorState(),
                _ => { }, () => 1000, out _));
            Assert.Equal(1, steps.Rescans);
        }

        // ── The restart of Windows' audio services ──────────────────────────

        private const string Builder = "AudioEndpointBuilder";

        /// <summary>The services stop in the order Windows lists them, the
        /// builder last, and start in the reverse of it.</summary>
        [Fact]
        public void TheAudioServices_StopDependentsFirst_AndStartTheBuilderFirst()
        {
            var steps = new FakeAudio(("DolbyDAXAPI", 100), ("Audiosrv", 100), (Builder, 100));

            Ds3DriverInstaller.RestartAudioServices(steps, () => false, _ => { });

            Assert.Equal(new[] { "stop DolbyDAXAPI", "stop Audiosrv", "stop " + Builder,
                "start " + Builder, "start Audiosrv", "start DolbyDAXAPI" }, steps.Order);
        }

        /// <summary>A service that ends its stop after the wait for it is
        /// started once it has stopped, the builder's own stop included. A
        /// dependent that is late keeps the builder running.</summary>
        [Theory]
        [InlineData("Audiosrv", false)]
        [InlineData(Builder, true)]
        public void AServiceThatStopsLate_IsStartedOnceItHasStopped(string late, bool builderStops)
        {
            var steps = new FakeAudio(("Audiosrv", late == "Audiosrv" ? 16_000 : 100), (Builder, late == Builder ? 16_000 : 100));
            var log = new List<string>();

            Ds3DriverInstaller.RestartAudioServices(steps, () => false, log.Add);

            Assert.Equal(builderStops, steps.Order.Contains("stop " + Builder));
            Assert.Contains("start " + late, steps.Order);
            Assert.Empty(steps.StartedWhileStopping);
            Assert.All(steps.Asked, name => Assert.True(steps.Runs(name), name + " was left stopped"));
            Assert.Contains("Started the " + late + " service.", log);
        }

        /// <summary>One that never stops is named in the log and keeps none of
        /// the others silent. The wait for late stops has one limit for all
        /// of them.</summary>
        [Fact]
        public void AServiceThatNeverStops_KeepsNoOtherFromStarting()
        {
            var steps = new FakeAudio(("Stuck1", null), ("Audiosrv", 100), ("Stuck2", null), (Builder, 100));
            var log = new List<string>();

            Ds3DriverInstaller.RestartAudioServices(steps, () => false, log.Add);

            Assert.Equal(new[] { "stop Stuck1", "stop Audiosrv", "stop Stuck2", "start Audiosrv" }, steps.Order);
            Assert.Contains("The Stuck1 service still has not stopped, so it was not started again.", log);
            Assert.Contains("The Stuck2 service still has not stopped, so it was not started again.", log);
            Assert.InRange(steps.NowMs(), 0, 2 * 15_000 + 100 + Ds3DriverInstaller.LateStopWaitMs);
        }

        /// <summary>A service Windows refuses to stop is left alone, the
        /// builder with it, and what did stop is started again.</summary>
        [Fact]
        public void AServiceWindowsWillNotStop_LeavesTheBuilderRunning()
        {
            var steps = new FakeAudio(("Refuses", 100), ("Audiosrv", 100), (Builder, 100)) { Refuses = "Refuses" };

            Ds3DriverInstaller.RestartAudioServices(steps, () => false, _ => { });

            Assert.Equal(new[] { "stop Audiosrv", "start Audiosrv" }, steps.Order);
        }

        // ── PadForge's exit during a repair ─────────────────────────────────

        /// <summary>With no repair running the exit waits for nothing, and no
        /// repair begins after it.</summary>
        [Fact]
        public void AnExitWithNoRepair_ReturnsAtOnce_AndLetsNoneBegin()
        {
            var gate = new Ds3DriverInstaller.RepairGate();
            Assert.False(gate.Leaving);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(gate.Close(60_000));
            Assert.InRange(clock.ElapsedMilliseconds, 0, 30_000);
            Assert.True(gate.Leaving);
            Assert.False(gate.Enter());
        }

        /// <summary>The exit waits for a repair that runs, gives up at its
        /// limit, and a second call waits no longer than the first one's
        /// limit.</summary>
        [Fact]
        public async System.Threading.Tasks.Task AnExitDuringARepair_WaitsForItsEnd_AtMostItsLimit()
        {
            var gate = new Ds3DriverInstaller.RepairGate();
            Assert.True(gate.Enter());
            var exit = System.Threading.Tasks.Task.Run(() => gate.Close(120_000));
            Assert.True(System.Threading.SpinWait.SpinUntil(() => gate.Leaving, 60_000));
            Assert.False(exit.IsCompleted);
            gate.Leave();
            Assert.True(await exit.WaitAsync(TimeSpan.FromMinutes(1)));

            var stuck = new Ds3DriverInstaller.RepairGate();
            Assert.True(stuck.Enter());
            Assert.False(stuck.Close(1));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(stuck.Close(120_000));
            Assert.InRange(clock.ElapsedMilliseconds, 0, 60_000);
        }

        /// <summary>PadForge closes after the first service stopped: no
        /// further one is stopped, that one is started, and nobody waits for
        /// it to run.</summary>
        [Fact]
        public void AnExitDuringTheAudioRestart_StopsNoFurtherService_AndStartsWhatStopped()
        {
            var steps = new FakeAudio(("DolbyDAXAPI", 100), ("Audiosrv", 100), (Builder, 100));

            Ds3DriverInstaller.RestartAudioServices(steps, () => steps.Asked.Count > 0, _ => { });

            Assert.Equal(new[] { "stop DolbyDAXAPI", "start DolbyDAXAPI" }, steps.Order);
            Assert.Equal(0, steps.RunningWaits);
        }

        /// <summary>The exit's wait covers the audio restart, and each round
        /// from the first removed node through the scan. A round that has not
        /// begun when PadForge closes does not begin, and the sleeps are not
        /// waited for.</summary>
        [Fact]
        public void AnExit_WaitsForTheAudioRestartAndForARound_AndNoFurtherOneBegins()
        {
            var gate = new Ds3DriverInstaller.RepairGate();
            // Close(0) answers false while a stretch runs and true outside.
            var inside = new List<string>();
            FakeSteps steps = null;
            void Note(string step)
            {
                if (!gate.Close(0)) inside.Add(step);
            }
            steps = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
                OnAudioRestart = () => Note("audio"),
            };
            var log = new List<string>();
            Assert.False(Ds3DriverInstaller.ReloadEnumerator(steps, new Ds3DriverInstaller.EnumeratorState(), gate, log.Add, () => 1000, out _));
            Assert.Equal(new[] { "audio" }, inside);
            Assert.Empty(steps.Uninstalled);
            Assert.Equal(0, steps.Rescans);
            Assert.Contains(log, line => line.Contains("PadForge is closing", StringComparison.Ordinal));

            gate = new Ds3DriverInstaller.RepairGate();
            inside.Clear();
            steps = new FakeSteps(new[] { Stuck(Enumerator, 38), Stuck(Rfcomm, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
                OnUninstall = () => Note("uninstall"),
                OnRescan = () => Note("rescan"),
            };
            var state = new Ds3DriverInstaller.EnumeratorState();
            Assert.False(Ds3DriverInstaller.ReloadEnumerator(steps, state, gate, _ => { }, () => 1000, out _));
            Assert.Equal(new[] { "uninstall", "uninstall", "rescan" }, inside);
            Assert.Equal(1, steps.Rescans);
            // It was cut short, so it is not reported as failed.
            Assert.False(state.Held(out _));
            Assert.Equal(0, steps.HolderReads);
            Assert.True(gate.Close(0));
        }

        /// <summary>An exit while the radio is off for its restart waits
        /// until it is on again. Once PadForge is closing no restart is made,
        /// and the answer is the one of a refused restart. Every restart goes
        /// through that.</summary>
        [Fact]
        public async System.Threading.Tasks.Task AnExitDuringARadioRestart_WaitsUntilTheRadioIsBack_AndNoFurtherOneBegins()
        {
            var gate = new Ds3DriverInstaller.RepairGate();
            System.Threading.Tasks.Task<bool> exit = null;
            bool on = true, onAtExit = false;
            var log = new List<string>();
            Assert.True(Ds3DriverInstaller.RestartRadio(gate, () =>
            {
                on = false;
                exit = System.Threading.Tasks.Task.Run(() =>
                {
                    bool ended = gate.Close(120_000);
                    onAtExit = on;
                    return ended;
                });
                Assert.True(System.Threading.SpinWait.SpinUntil(() => gate.Leaving, 60_000));
                Assert.False(exit.IsCompleted);
                on = true;
                return true;
            }, log.Add));
            Assert.True(await exit.WaitAsync(TimeSpan.FromMinutes(1)));
            Assert.True(onAtExit);
            Assert.Empty(log);

            bool began = false;
            Assert.False(Ds3DriverInstaller.RestartRadio(gate, () => began = true, log.Add));
            Assert.False(began);
            Assert.Equal(new[] { "PadForge is closing, so it does not restart the Bluetooth radio." }, log);

            // A restart that fails ends its stretch too.
            var other = new Ds3DriverInstaller.RepairGate();
            Assert.Throws<InvalidOperationException>(() => Ds3DriverInstaller.RestartRadio(other, () => throw new InvalidOperationException(), log.Add));
            Assert.True(other.Close(0));

            string installer = Read("PadForge.App", "Services", "Ds3DriverInstaller.cs").Replace("\r", "");
            Assert.Equal("RestartRadio(s_repairs, () => RestartRadioNow(radio, log, portCycleDone), log);",
                FenceSource.FirstStatement(installer, "private static bool RestartRadioStack(PnPDevice radio, Action<string> log, string portCycleDone)"));
            // The one call and the method itself.
            Assert.Equal(2, installer.Split("RestartRadioNow(").Length - 1);
        }

        /// <summary>The window's close, an exit that never reaches it and a
        /// session's end each wait for a repair, the last one under the
        /// 5 seconds Windows gives a window.</summary>
        [Fact]
        public void EveryExit_WaitsForARepair()
        {
            string window = Read("PadForge.App", "MainWindow.xaml.cs").Replace("\r", "");
            string closing = FenceSource.Body(window, "private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)");
            int work = closing.IndexOf("await System.Threading.Tasks.Task.Run(() =>", StringComparison.Ordinal);
            int wait = closing.IndexOf("Ds3DriverInstaller.CloseRepairs(Ds3DriverInstaller.ExitRepairWaitMs);", StringComparison.Ordinal);
            Assert.True(work > 0 && wait > work && closing.IndexOf("_shutdownComplete = true;", StringComparison.Ordinal) > wait);

            string app = Read("PadForge.App", "App.xaml.cs").Replace("\r", "");
            int exit = app.IndexOf("AppDomain.CurrentDomain.ProcessExit += (s2, e2) =>", StringComparison.Ordinal);
            Assert.True(exit > 0);
            Assert.Contains("CloseRepairs(Services.Ds3DriverInstaller.ExitRepairWaitMs);", app.Substring(exit, app.IndexOf("};", exit, StringComparison.Ordinal) - exit));
            string ending = FenceSource.Body(app, "protected override void OnSessionEnding(SessionEndingCancelEventArgs e)");
            int sound = ending.IndexOf("EndMuteForSessionEnd();", StringComparison.Ordinal);
            Assert.True(sound > 0 && ending.IndexOf("CloseRepairs(Services.Ds3DriverInstaller.SessionEndRepairWaitMs);", StringComparison.Ordinal) > sound);
            Assert.InRange(Ds3DriverInstaller.SessionEndRepairWaitMs, 1, 4_999);
        }

        // ── A refused radio restart ─────────────────────────────────────────

        [Fact]
        public void ARestartThatRuns_IsNotRetried()
        {
            int runs = 0, sleeps = 0;
            var log = new List<string>();
            Assert.True(Ds3DriverInstaller.RebuildWithRetry(() => runs++, _ => true, log.Add, _ => sleeps++));
            Assert.Equal(1, runs);
            Assert.Equal(0, sleeps);
            Assert.Empty(log);
        }

        [Fact]
        public void ARefusedRestart_IsTriedOnceMore_AfterAPause()
        {
            int runs = 0;
            var slept = new List<int>();
            var log = new List<string>();
            Assert.True(Ds3DriverInstaller.RebuildWithRetry(
                () => { if (runs++ == 0) throw new Refused(); }, ex => ex is Refused, log.Add, slept.Add));
            Assert.Equal(2, runs);
            Assert.Equal(new[] { Ds3DriverInstaller.VetoRetryMs }, slept.ToArray());
            Assert.Single(log);
            Assert.Contains("Trying once more", log[0], StringComparison.Ordinal);
        }

        /// <summary>Refused twice, the restart is reported as not made, never
        /// as made.</summary>
        [Fact]
        public void ARestartRefusedTwice_IsReportedAsNotMade()
        {
            int runs = 0;
            var log = new List<string>();
            Assert.False(Ds3DriverInstaller.RebuildWithRetry(
                () => { runs++; throw new Refused(); }, ex => ex is Refused, log.Add, _ => { }));
            Assert.Equal(2, runs);
            Assert.Equal(2, log.Count);
            Assert.Contains("without the restart", log[1], StringComparison.Ordinal);
        }

        [Fact]
        public void AnyOtherRestartFailure_IsThrownAsBefore()
        {
            Assert.Throws<InvalidOperationException>(() => Ds3DriverInstaller.RebuildWithRetry(
                () => throw new InvalidOperationException(), ex => ex is Refused, _ => { }, _ => { }));
        }

        /// <summary>The refusal is read from the library's own exception:
        /// RemoveAndSetup throws ConfigManagerException with the CONFIGRET in
        /// Value, and a veto is CR_REMOVE_VETOED, 23, the code the Surface's
        /// log showed.</summary>
        [Fact]
        public void TheRefusal_IsTheLibrarysRemoveVetoed()
        {
            Assert.True(Ds3DriverInstaller.IsRemovalVetoed(ConfigManagerError(23)));
            Assert.False(Ds3DriverInstaller.IsRemovalVetoed(ConfigManagerError(0x0D)));
            Assert.False(Ds3DriverInstaller.IsRemovalVetoed(new InvalidOperationException()));
            Assert.Contains("(CONFIGRET: 23)", ConfigManagerError(23).Message, StringComparison.Ordinal);
        }

        private static ConfigManagerException ConfigManagerError(uint code)
        {
            ConstructorInfo ctor = typeof(ConfigManagerException)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(c => c.GetParameters().Length == 2);
            Type result = ctor.GetParameters()[1].ParameterType;
            return (ConfigManagerException)ctor.Invoke(new[] { "Node removal failed.", Enum.ToObject(result, code) });
        }

        // ── The programs holding a removed device ───────────────────────────

        [Theory]
        [InlineData(@"\Device\000085a3", true)]
        [InlineData(@"\Device\000085A3", true)]
        [InlineData(@"\Device\000085a3\GLOBAL", true)]
        [InlineData(@"\Device\0000012f", false)]
        [InlineData(@"\Device\HarddiskVolume3\Windows\System32\drivers\BthEnum.sys", false)]
        [InlineData(@"\Device\000085a3x", false)]
        [InlineData(@"\Device\000085a", false)]
        [InlineData(@"\Device\0000g5a3", false)]
        [InlineData(@"\Device\NamedPipe\x", false)]
        [InlineData(null, false)]
        public void AHandleOnARemovedDevice_IsOneNoPresentNodeNames(string name, bool expected)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\Device\0000012f", @"\Device\000086d2" };
            Assert.Equal(expected, Ds3DriverInstaller.IsRemovedDeviceName(name, present));
        }

        // ── The ceremonies and the dialog ───────────────────────────────────

        /// <summary>Both ceremonies load a stuck enumerator before anything
        /// restarts, report it held when the driver install or the radio
        /// restart leaves it so, and never tell the user to press PS then.
        /// The dialog names what holds it.</summary>
        [Fact]
        public void TheCeremonies_StopOnAHeldEnumerator_AndTheDialogNamesTheHolder()
        {
            string pairing = Read("PadForge.App", "Services", "Ds3PairingService.cs").Replace("\r", "");
            foreach (string signature in new[] { "public PairResult RunPairing(CancellationToken ct = default)",
                                                 "public PairResult RunMovePairing(CancellationToken ct = default, string expectedMacHex = null)" })
            {
                int at = pairing.IndexOf(signature, StringComparison.Ordinal);
                Assert.True(at > 0, signature);
                int loaded = pairing.IndexOf("if (!EnumeratorLoaded(r)) return r;", at, StringComparison.Ordinal);
                int install = pairing.IndexOf("if (!EnsureBthPs3Installed())", at, StringComparison.Ordinal);
                Assert.True(loaded > at && install > loaded, signature + " loads the enumerator before the install");
                int failed = pairing.IndexOf("if (!EnumeratorHeldAfterRestart(r)) r.Error = \"install-failed\";", install, StringComparison.Ordinal);
                Assert.True(failed > install && failed - install < 200, signature + " reports a held enumerator when the install fails");
            }
            foreach (string pressPs in new[] { "_log(\"Bluetooth radio cycled. Unplug the DS3 and press the PS button.\");",
                                               "_log($\"Bluetooth radio cycled. Unplug the {(isNav ? \"Navigation controller\" : \"PlayStation Move\")} and press its PS button.\");" })
            {
                int press = pairing.IndexOf(pressPs, StringComparison.Ordinal);
                Assert.True(press > 0, pressPs);
                int cycle = pairing.LastIndexOf("restarted = CycleRadio();", press, StringComparison.Ordinal);
                int held = pairing.IndexOf("if (EnumeratorHeldAfterRestart(r)) return r;", cycle, StringComparison.Ordinal);
                Assert.True(cycle > 0 && held > cycle && held < press, pressPs);
                int refused = pairing.IndexOf("if (RestartRefused(r, restarted)) return r;", held, StringComparison.Ordinal);
                Assert.True(refused > held && refused < press, pressPs + " after a restart that was not made");
            }

            string dialog = Read("PadForge.App", "Views", "PairDeviceDialog.xaml.cs").Replace("\r", "");
            Assert.Contains("\"bluetooth-held\" => Ds3PairingService.BluetoothHeldText(result.HeldBy),", dialog, StringComparison.Ordinal);
        }

        /// <summary>One text for the dialog and the message line, with the
        /// programs' names when they were found.</summary>
        [Fact]
        public void TheHeldText_NamesThePrograms_WhenTheyWereFound()
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            Assert.Equal(string.Format(s.Ds3Pair_BluetoothHeld, "Music.exe"), Ds3PairingService.BluetoothHeldText("Music.exe"));
            Assert.Equal(s.Ds3Pair_BluetoothHeldUnnamed, Ds3PairingService.BluetoothHeldText(null));
            Assert.Equal(s.Ds3Pair_BluetoothHeldUnnamed, Ds3PairingService.BluetoothHeldText(string.Empty));
        }

        /// <summary>A change of the held state is told once, outside the
        /// state's own lock, and a healthy check that finds it as it was tells
        /// nothing.</summary>
        [Fact]
        public void AChangeOfTheHeldState_IsToldOnce()
        {
            var state = new Ds3DriverInstaller.EnumeratorState();
            var told = new List<string>();
            state.Changed += () =>
            {
                // Another thread can read the state meanwhile.
                Assert.True(System.Threading.Tasks.Task.Run(() => state.Held(out _)).Wait(60_000));
                told.Add(state.Held(out string by) ? "held by " + by : "loaded");
            };

            state.Loaded();
            Assert.Empty(told);
            state.Failed(1000, "Music.exe");
            state.Failed(2000, "Music.exe");
            Assert.Equal(new[] { "held by Music.exe" }, told);
            state.Failed(3000, "Dolby DAX API Service");
            state.Loaded();
            state.Loaded();
            Assert.Equal(new[] { "held by Music.exe", "held by Dolby DAX API Service", "loaded" }, told);
        }

        /// <summary>A radio's arrival checks a held enumerator again, unless a
        /// check has ended since the arrival.</summary>
        [Fact]
        public void AnArrivedRadio_IsCheckedForAHeldEnumerator_NotTwice()
        {
            var state = new Ds3DriverInstaller.EnumeratorState();
            Assert.False(state.HeldSinceBefore(5000));
            state.Failed(1000, null);
            Assert.True(state.HeldSinceBefore(5000));
            state.Failed(6000, null);
            Assert.False(state.HeldSinceBefore(5000));
            state.Loaded();
            Assert.False(state.HeldSinceBefore(9000));

            string arrived = FenceSource.Body(Read("PadForge.App", "Services", "Ds3PairingService.cs").Replace("\r", ""),
                "internal static void OnBluetoothRadioArrived()");
            int check = arrived.IndexOf("CheckHeldEnumerator(arrived)", StringComparison.Ordinal);
            Assert.True(check > 0 && arrived.IndexOf("if (watch == null) return;", StringComparison.Ordinal) > check,
                "a PC whose patch PadForge does not watch checks too");
        }

        /// <summary>The window says a held enumerator whatever restarted the
        /// radio. It posts its work, since the checking thread holds the
        /// radio's locks, and reads the state once at its start. After a
        /// removal of BthPS3 that ran, that line stands over the removal's
        /// own.</summary>
        [Fact]
        public void TheWindow_SaysAHeldEnumerator_WithoutWaitingOnTheCheck()
        {
            string window = Read("PadForge.App", "MainWindow.xaml.cs").Replace("\r", "");
            Assert.Contains("Ds3DriverInstaller.EnumeratorHeldChanged += PostBluetoothHeld;\n            PostBluetoothHeld();", window, StringComparison.Ordinal);
            Assert.StartsWith("Dispatcher.BeginInvoke(SayBluetoothHeld);",
                FenceSource.FirstStatement(window, "private void PostBluetoothHeld()"), StringComparison.Ordinal);
            string removal = FenceSource.Body(window, "private async Task UninstallBthPS3Async()");
            int own = removal.IndexOf("_viewModel.SetStatus(line, persist: true);", StringComparison.Ordinal);
            int held = removal.IndexOf("SayBluetoothHeld();", StringComparison.Ordinal);
            int list = removal.IndexOf("ShowReport(this, report, line);", StringComparison.Ordinal);
            Assert.True(own > 0 && held > own && list > held);
        }

        /// <summary>A radio restart Windows refused ends the ceremony with an
        /// error, never as a finished pairing, and the dialog says what to do.
        /// A held enumerator is reported first, since that line names the
        /// programs.</summary>
        [Fact]
        public void ARestartThatWasNotMade_IsNoFinishedPairing()
        {
            var made = new Ds3PairingService.PairResult();
            Assert.False(Ds3PairingService.RestartRefused(made, restarted: true));
            Assert.Null(made.Error);

            var refused = new Ds3PairingService.PairResult();
            Assert.True(Ds3PairingService.RestartRefused(refused, restarted: false));
            Assert.Equal("radio-not-restarted", refused.Error);
            Assert.False(refused.Success);

            // No restart is made in the test host, and none is claimed.
            Assert.False(Ds3DriverInstaller.CycleBluetoothRadio(_ => { }));

            string cycle = FenceSource.Body(Read("PadForge.App", "Services", "Ds3DriverInstaller.cs").Replace("\r", ""),
                "public static bool CycleBluetoothRadio(Action<string> log)");
            Assert.Contains("restarted = RestartRadioStack(radio, log, ", cycle, StringComparison.Ordinal);
            Assert.EndsWith("return restarted;", cycle.TrimEnd('}', ' ', '\n'), StringComparison.Ordinal);
            Assert.Contains("\"radio-not-restarted\" => Strings.Instance.Ds3Pair_RadioBusy,",
                Read("PadForge.App", "Views", "PairDeviceDialog.xaml.cs"), StringComparison.Ordinal);
        }

        private static string Read(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(Dir(), ".."));
            return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        }

        private static string Dir([CallerFilePath] string me = null) => Path.GetDirectoryName(me);

        private static bool Reload(Ds3DriverInstaller.IEnumeratorSteps steps, Ds3DriverInstaller.EnumeratorState state,
            Action<string> log, Func<long> clock, out string heldBy)
            => Ds3DriverInstaller.ReloadEnumerator(steps, state, new Ds3DriverInstaller.RepairGate(), log, clock, out heldBy);

        private static Ds3DriverInstaller.EnumeratorNode Started(string id) => new(id, 0, true);

        private static Ds3DriverInstaller.EnumeratorNode Stuck(string id, uint problem) => new(id, problem, false);

        private sealed class Refused : Exception { }

        /// <summary>Windows' audio services with a clock of their own. Each
        /// one names how long its stop takes, null for one that never stops.
        /// The last one is the builder.</summary>
        private sealed class FakeAudio : Ds3DriverInstaller.IAudioServiceSteps
        {
            private readonly (string Name, int? StopMs)[] _services;
            private readonly Dictionary<string, long?> _stopsAt = new();
            private long _now;

            internal FakeAudio(params (string Name, int? StopMs)[] services) => _services = services;

            internal string Refuses { get; init; }
            internal List<string> Order { get; } = new();
            internal List<string> Asked { get; } = new();
            internal List<string> StartedWhileStopping { get; } = new();

            internal bool Runs(string name) => !_stopsAt.ContainsKey(name);

            private bool Stopped(string name) => _stopsAt.TryGetValue(name, out long? at) && at <= _now;

            public IReadOnlyList<string> RunningDependents() => _services.SkipLast(1).Select(s => s.Name).ToList();

            public bool Stop(string name)
            {
                if (name == Refuses) return false;
                Order.Add("stop " + name);
                Asked.Add(name);
                _stopsAt[name] = _now + _services.Single(s => s.Name == name).StopMs;
                return true;
            }

            public bool WaitStopped(string name, int ms)
            {
                if (_stopsAt.TryGetValue(name, out long? at) && at is long done && done <= _now + ms)
                {
                    _now = Math.Max(_now, done);
                    return true;
                }
                _now += ms;
                return false;
            }

            public bool Start(string name)
            {
                Order.Add("start " + name);
                // Windows answers this start as if the service ran.
                if (!Stopped(name)) StartedWhileStopping.Add(name);
                else _stopsAt.Remove(name);
                return true;
            }

            internal int RunningWaits { get; private set; }

            public bool WaitRunning(string name, int ms)
            {
                RunningWaits++;
                return Runs(name);
            }

            public long NowMs() => _now;
        }

        private sealed class FakeSteps : Ds3DriverInstaller.IEnumeratorSteps
        {
            private IReadOnlyList<Ds3DriverInstaller.EnumeratorNode> _nodes;

            internal FakeSteps(IReadOnlyList<Ds3DriverInstaller.EnumeratorNode> nodes) => _nodes = nodes;

            internal Func<int, IReadOnlyList<Ds3DriverInstaller.EnumeratorNode>> AfterRescan { get; init; }
            internal Action OnAudioRestart { get; init; }
            internal Action OnUninstall { get; init; }
            internal Action OnRescan { get; init; }
            internal IReadOnlyList<string> HolderNames { get; init; } = Array.Empty<string>();
            internal List<string> Order { get; } = new();
            internal List<string> Uninstalled { get; } = new();
            internal int AudioRestarts { get; private set; }
            internal int Rescans { get; private set; }
            internal int HolderReads { get; private set; }

            public IReadOnlyList<Ds3DriverInstaller.EnumeratorNode> Nodes()
            {
                Order.Add("nodes");
                return Rescans > 0 && AfterRescan != null ? AfterRescan(Rescans) : _nodes;
            }

            public void RestartAudioServices(Action<string> log)
            {
                Order.Add("audio");
                AudioRestarts++;
                OnAudioRestart?.Invoke();
            }

            public void Uninstall(string instanceId, Action<string> log)
            {
                Order.Add("uninstall " + instanceId);
                Uninstalled.Add(instanceId);
                OnUninstall?.Invoke();
            }

            public void Rescan()
            {
                Order.Add("rescan");
                Rescans++;
                OnRescan?.Invoke();
            }

            public IReadOnlyList<string> Holders()
            {
                Order.Add("holders");
                HolderReads++;
                return HolderNames;
            }

            public void Sleep(int ms) => Order.Add("sleep");
        }
    }
}
