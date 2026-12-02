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

            Assert.True(Ds3DriverInstaller.ReloadEnumerator(steps, state, log.Add, 1000, out string heldBy));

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

            Assert.True(Ds3DriverInstaller.ReloadEnumerator(steps, state, log.Add, 1000, out string heldBy));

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

            Assert.True(Ds3DriverInstaller.ReloadEnumerator(steps, new Ds3DriverInstaller.EnumeratorState(),
                _ => { }, 1000, out _));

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

            Assert.False(Ds3DriverInstaller.ReloadEnumerator(steps, state, log.Add, 1000, out string heldBy));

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

            Assert.False(Ds3DriverInstaller.ReloadEnumerator(steps, state, _ => { }, 1000, out string heldBy));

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
            Assert.False(Ds3DriverInstaller.ReloadEnumerator(held, state, _ => { }, 1000, out _));

            var released = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Started(Enumerator) },
            };
            Assert.True(Ds3DriverInstaller.ReloadEnumerator(released, state, _ => { },
                1000 + Ds3DriverInstaller.FailedReloadMemoryMs - 1, out _));
            Assert.Equal(0, released.AudioRestarts);
            Assert.Single(released.Uninstalled);
            Assert.False(state.Held(out _));

            var later = new FakeSteps(new[] { Stuck(Enumerator, 38) })
            {
                AfterRescan = _ => new[] { Stuck(Enumerator, 38) },
            };
            Assert.False(Ds3DriverInstaller.ReloadEnumerator(later, state, _ => { }, 5000, out _));
            Assert.Equal(1, later.AudioRestarts);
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

            Assert.True(Ds3DriverInstaller.ReloadEnumerator(steps, new Ds3DriverInstaller.EnumeratorState(),
                _ => { }, 1000, out _));
            Assert.Equal(1, steps.Rescans);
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
                int cycle = pairing.LastIndexOf("CycleRadio();", press, StringComparison.Ordinal);
                int held = pairing.IndexOf("if (EnumeratorHeldAfterRestart(r)) return r;", cycle, StringComparison.Ordinal);
                Assert.True(cycle > 0 && held > cycle && held < press, pressPs);
            }

            string dialog = Read("PadForge.App", "Views", "PairDeviceDialog.xaml.cs").Replace("\r", "");
            Assert.Contains("\"bluetooth-held\" => string.IsNullOrEmpty(result.HeldBy)\n"
                + "                        ? Strings.Instance.Ds3Pair_BluetoothHeldUnnamed\n"
                + "                        : string.Format(Strings.Instance.Ds3Pair_BluetoothHeld, result.HeldBy),",
                dialog, StringComparison.Ordinal);
        }

        private static string Read(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(Dir(), ".."));
            return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        }

        private static string Dir([CallerFilePath] string me = null) => Path.GetDirectoryName(me);

        private static Ds3DriverInstaller.EnumeratorNode Started(string id) => new(id, 0, true);

        private static Ds3DriverInstaller.EnumeratorNode Stuck(string id, uint problem) => new(id, problem, false);

        private sealed class Refused : Exception { }

        private sealed class FakeSteps : Ds3DriverInstaller.IEnumeratorSteps
        {
            private IReadOnlyList<Ds3DriverInstaller.EnumeratorNode> _nodes;

            internal FakeSteps(IReadOnlyList<Ds3DriverInstaller.EnumeratorNode> nodes) => _nodes = nodes;

            internal Func<int, IReadOnlyList<Ds3DriverInstaller.EnumeratorNode>> AfterRescan { get; init; }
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
            }

            public void Uninstall(string instanceId, Action<string> log)
            {
                Order.Add("uninstall " + instanceId);
                Uninstalled.Add(instanceId);
            }

            public void Rescan()
            {
                Order.Add("rescan");
                Rescans++;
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
