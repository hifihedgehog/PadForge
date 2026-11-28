using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The peripheral link thread passed every 500 ms and read the vendor
    /// programs every 5 s with nothing lit. With nothing lit or owed it now
    /// sleeps until a notice: a claim, an assignment, a device change,
    /// Identify, a Chroma macro, a backend's snapshot or the window's show.
    /// While anything is lit or owed it keeps the 500 ms pass. The pass a
    /// notice wakes makes the presence read and the 30 s walk first when
    /// their time has passed. A failed container lookup is asked again on a
    /// doubling wait from one pass, and at once after a device change.
    /// </summary>
    [Collection("PeripheralOutputStatics")]
    public class LinkPassSleepTests : IDisposable
    {
        private const string MousePath = @"\\?\hid#vid_046d&pid_c539&mi_01#sleep";
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private long _tick = 1_000_000;
        private bool _shown;

        public LinkPassSleepTests()
        {
            PeripheralOutputs.ResetForTest();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            PeripheralOutputs.ResetForTest();
        }

        private long Tick() => Interlocked.Read(ref _tick);

        private sealed class QuietBackend : IDirectUnitBackend
        {
            public OutputFamily Family => OutputFamily.SteelSeriesUnit;
            public DirectBackendSnapshot Snapshot { get; } = new(Array.Empty<DirectUnit>());
            public event Action SnapshotChanged { add { } remove { } }
            public event Action RescanRequested { add { } remove { } }
            public void Start() { }
            public void Stop() { }
            public void Rescan(IReadOnlyList<HidCollectionInfo> present) { }
            public void SignalStop() { }
            public void ReleaseClaimedNow(long deadline) { }
            public void Dispose() { }
        }

        private PeripheralOutputHost Host(Func<PeripheralPresence> readPresence = null, IReadOnlyList<IDirectUnitBackend> direct = null,
            Func<IReadOnlyList<HidCollectionInfo>> enumerate = null, Func<string, Guid> containerOf = null,
            WaitHandle[] installSignals = null, Func<bool> installWatchComplete = null)
            => new(new HidppBackend(() => Array.Empty<VendorHidCollection>(), (c, s) => null, _ => Guid.Empty, 1, 5),
                new GameSenseBackend(() => new GameSenseClient(HidppHapticsTests.MissingCoreProps(), 100), _ => 0, 20),
                () => new SensaHapticsService(30000, 16, 1000, () => 0f) { PlatformCanLoadEngine = () => false },
                containerOf: containerOf ?? (_ => Guid.Empty),
                readPresence: readPresence ?? (() => PeripheralPresence.None),
                direct: direct ?? Array.Empty<IDirectUnitBackend>(),
                enumerate: enumerate ?? (() => Array.Empty<HidCollectionInfo>()),
                ticks: Tick,
                windowShown: () => Volatile.Read(ref _shown), installSignals: installSignals,
                installWatchComplete: installWatchComplete);

        private static void Asleep(PeripheralOutputHost host)
            => Assert.True(SpinWait.SpinUntil(() => host.PassCount > 0 && host.WaitMs == Timeout.Infinite, 10000), "the pass went to sleep");

        private static void WokenBy(PeripheralOutputHost host, Action notice, string what)
        {
            int before = host.PassCount;
            notice();
            Assert.True(SpinWait.SpinUntil(() => host.PassCount > before, 5000), what);
        }

        [Fact]
        public void NothingLit_ThePassSleeps_AndEachNoticeWakesIt()
        {
            using var host = Host();
            host.Start();
            // The wait the pass chose is read, not a count of passes over
            // time: the assignment notice is static, and a test in another
            // collection that writes a setting wakes this host too.
            Asleep(host);

            WokenBy(host, () => host.DevicesChanged(), "a device change");
            Asleep(host);
            WokenBy(host, () =>
            {
                lock (SettingsManager.UserSettings.SyncRoot)
                    SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = 3 });
            }, "an assignment");
            Asleep(host);
            var device = Guid.NewGuid();
            WokenBy(host, () => PeripheralOutputs.BeginIdentify(device, 60_000, Tick()), "Identify");
            Assert.True(SpinWait.SpinUntil(() => host.WaitMs == PeripheralOutputHost.LinkMs, 5000), "Identify keeps the cadence");
            PeripheralOutputs.EndIdentify(device);
            Asleep(host);
            WokenBy(host, () => PeripheralOutputs.SetLighting(device, slot: 0, player: 1, 1, 2, 3), "a claim");
            // The claim's device is not assigned, so the pass prunes it, and
            // with no claim left the pass sleeps again.
            Asleep(host);
            WokenBy(host, () => PeripheralOutputs.AssertChromaMacro(0, 1, 2, 3, Tick()), "a Chroma macro");
        }

        [Fact]
        public void WhileShown_OrWithAnAssignedRowItReaches_ThePassKeepsItsCadence()
        {
            using var host = Host();
            host.Start();
            Asleep(host);
            Volatile.Write(ref _shown, true);
            host.Nudge();
            Assert.True(SpinWait.SpinUntil(() => host.WaitMs == PeripheralOutputHost.LinkMs, 5000), "the window shown");
            Volatile.Write(ref _shown, false);
            Asleep(host);

            var mouse = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), IsOnline = true, CapType = InputDeviceType.Mouse,
                VendorId = PeripheralLinker.LogitechVid, ProdId = 0xC539, DevicePath = MousePath,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(mouse);
            host.DevicesChanged();
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = mouse.InstanceGuid, MapTo = 0 });
            Assert.True(SpinWait.SpinUntil(() => host.WaitMs == PeripheralOutputHost.LinkMs, 5000), "an assigned row the pass reaches");
        }

        /// <summary>A wake after a quiet spell longer than the presence
        /// interval and the slow rescan reads the vendor programs and walks
        /// the collections on that pass.</summary>
        [Fact]
        public void TheFirstPassAfterAQuietSpell_ReadsThePresence_AndWalks()
        {
            int reads = 0, walks = 0;
            using var host = Host(readPresence: () => { Interlocked.Increment(ref reads); return PeripheralPresence.None; },
                direct: new IDirectUnitBackend[] { new QuietBackend() },
                enumerate: () => { Interlocked.Increment(ref walks); return Array.Empty<HidCollectionInfo>(); });
            host.Start();
            Asleep(host);
            int readsBefore = Volatile.Read(ref reads), walksBefore = Volatile.Read(ref walks);
            Interlocked.Add(ref _tick, PeripheralOutputHost.RescanMs + 1);
            WokenBy(host, () =>
            {
                lock (SettingsManager.UserSettings.SyncRoot)
                    SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = 1 });
            }, "an assignment");
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reads) > readsBefore && Volatile.Read(ref walks) > walksBefore, 5000),
                "the presence read and the walk came with the pass");
        }

        /// <summary>A change to anything the presence read looks at (an
        /// install, a key, a file, a vendor program starting or exiting)
        /// wakes the sleeping pass, and the presence is read on that pass,
        /// so a vendor row and the links follow it for every reader. The
        /// pass then sleeps again.</summary>
        [Fact]
        public void AVendorStateNotice_ReadsThePresenceAtOnce_AndThePassSleepsAgain()
        {
            int reads = 0;
            using var changed = new AutoResetEvent(false);
            using var host = Host(readPresence: () => { Interlocked.Increment(ref reads); return PeripheralPresence.None; },
                installSignals: new WaitHandle[] { changed });
            host.Start();
            Asleep(host);
            int before = Volatile.Read(ref reads);
            changed.Set();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reads) > before, 5000), "the notice read the presence");
            Asleep(host);
        }

        /// <summary>Where a source could not be watched, the presence read
        /// stays due every 5 s while the pass sleeps, as before it could.</summary>
        [Fact]
        public void AnIncompleteWatch_KeepsThePresenceReadDue()
        {
            using var changed = new AutoResetEvent(false);
            using var host = Host(installSignals: new WaitHandle[] { changed }, installWatchComplete: () => false);
            host.Start();
            Assert.True(SpinWait.SpinUntil(() => host.PassCount > 0 && host.WaitMs > 0
                && host.WaitMs <= PeripheralOutputHost.PresenceMs, 10000), "the presence read is the wait");
        }

        /// <summary>The registry watches are on the keys the presence read
        /// opens: Services, the CLSID keys, SOFTWARE\Razer and
        /// SOFTWARE\InterHaptics for their names alone, and the keys the read
        /// opens under them on their own, while they exist. A subtree watch on
        /// Services woke the link pass for every service's write.</summary>
        [Fact]
        public void TheRegistryWatches_AreOnTheKeysThePresenceReadOpens()
        {
            var specs = new List<(Microsoft.Win32.RegistryHive Hive, Microsoft.Win32.RegistryView View, string Path, bool Subtree, bool Optional)>();
            foreach (var key in (Array)typeof(VendorStateNotice).GetField("s_keys", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null))
            {
                var type = key.GetType();
                specs.Add(((Microsoft.Win32.RegistryHive)type.GetProperty("Hive").GetValue(key), (Microsoft.Win32.RegistryView)type.GetProperty("View").GetValue(key),
                    (string)type.GetProperty("Path").GetValue(key), (bool)type.GetProperty("Subtree").GetValue(key), (bool)type.GetProperty("Optional").GetValue(key)));
            }
            var lm = Microsoft.Win32.RegistryHive.LocalMachine;
            var x64 = Microsoft.Win32.RegistryView.Registry64;
            (bool Subtree, bool Optional)? Spec(Microsoft.Win32.RegistryHive hive, Microsoft.Win32.RegistryView view, string path)
            {
                foreach (var s in specs)
                    if (s.Hive == hive && s.View == view && string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)) return (s.Subtree, s.Optional);
                return null;
            }

            Assert.Equal((false, false), Spec(lm, x64, @"SYSTEM\CurrentControlSet\Services"));
            Assert.Equal(false, Spec(lm, x64, MysticLightNative.ServiceKey)?.Subtree);
            Assert.Equal(true, Spec(lm, x64, MysticLightNative.ServiceKey)?.Optional);
            Assert.Equal((false, true), Spec(lm, x64, @"SOFTWARE\Razer"));
            Assert.Equal((false, true), Spec(lm, x64, @"SOFTWARE\InterHaptics"));
            foreach (string runtimeKey in SensaHapticsService.RuntimeKeys)
                Assert.Equal((false, true), Spec(lm, x64, runtimeKey));
            string ledClass = LogiLedEngineNative.ServerBinaryKey.Substring(0, LogiLedEngineNative.ServerBinaryKey.LastIndexOf('\\'));
            string auraClass = "{" + AuraSdkNative.AuraSdkClsid.ToString("D") + "}";
            foreach (var (hive, clsid, optional) in new[]
            {
                (lm, @"SOFTWARE\Classes\CLSID", false),
                (Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Classes\CLSID", true),
            })
            {
                foreach (var view in new[] { x64, Microsoft.Win32.RegistryView.Registry32 })
                {
                    Assert.Equal((false, optional), Spec(hive, view, clsid));
                    Assert.Equal((true, true), Spec(hive, view, clsid + @"\" + auraClass));
                    Assert.Equal((true, true), Spec(hive, view, clsid + ledClass.Substring(@"SOFTWARE\Classes\CLSID".Length)));
                }
            }
            Assert.Equal((true, true), Spec(lm, x64, ledClass));
            // The Uninstall keys are read whole.
            Assert.Equal((true, false), Spec(lm, x64, PadForge.Common.UninstallRegistry.UninstallPath));
            Assert.Equal((true, false), Spec(lm, Microsoft.Win32.RegistryView.Registry32, PadForge.Common.UninstallRegistry.UninstallPath));
        }

        /// <summary>A process trace that WMI ends leaves the watch incomplete
        /// at once, so the presence read is due every 5 s again, and the host
        /// is woken to read it now.</summary>
        [Fact]
        public void AProcessTraceThatEnds_LeavesTheWatchIncompleteAtOnce()
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            // Built without Start: nothing is watched and no WMI query is made.
            var notice = (VendorStateNotice)Activator.CreateInstance(typeof(VendorStateNotice), nonPublic: true);
            try
            {
                Array.Fill((bool[])typeof(VendorStateNotice).GetField("_armed", flags).GetValue(notice), true);
                typeof(VendorStateNotice).GetField("_filesOk", flags).SetValue(notice, true);
                typeof(VendorStateNotice).GetField("_processesOk", flags).SetValue(notice, true);
                Assert.True(notice.Complete);
                var stopped = typeof(VendorStateNotice).GetMethod("TracesStopped", flags);
                Assert.NotNull(stopped);
                stopped.Invoke(notice, null);
                Assert.False(notice.Complete);
                Assert.True(notice.Handles[^1].WaitOne(0), "the host was not woken");
            }
            finally { notice.Dispose(); }

            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string code = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "Peripherals", "VendorStateNotice.cs")).Replace("\r\n", "\n");
            Assert.Contains("watcher.Stopped += (_, _) => TracesStopped();\n                    watcher.Start();", code);
            Assert.Contains("_processesOk = ok && !_tracesStopped;", code);
        }

        [Fact]
        public void TheProcessQuery_NamesEveryVendorProgram_AndTheWatchPoint_IsTheDeepestFolder()
        {
            string start = VendorStateNotice.ProcessQuery("Win32_ProcessStartTrace");
            Assert.StartsWith("SELECT * FROM Win32_ProcessStartTrace WHERE ", start);
            Assert.Contains("ProcessName = 'lghub_agent.exe'", start);
            Assert.Contains("(ProcessName >= 'SteelSeriesGG' AND ProcessName < 'SteelSeriesGH')", start);
            // A LIKE test on a process trace makes the WMI service grow without bound.
            Assert.DoesNotContain(" LIKE ", start);
            foreach (var program in VendorPrograms.All)
                foreach (string name in program.Processes)
                {
                    if (program.WholeNames)
                    {
                        Assert.Contains("ProcessName = '" + VendorStateNotice.WqlString(name + ".exe") + "'", start);
                        continue;
                    }
                    string end = VendorStateNotice.PrefixEnd(name);
                    Assert.Contains("(ProcessName >= '" + VendorStateNotice.WqlString(name) + "' AND ProcessName < '"
                        + VendorStateNotice.WqlString(end) + "')", start);
                    // The range holds the program's names whichever way case is folded.
                    foreach (Func<string, string> fold in new Func<string, string>[] { s => s.ToUpperInvariant(), s => s.ToLowerInvariant() })
                    {
                        string image = fold(name + "64.exe");
                        Assert.True(string.CompareOrdinal(image, fold(name)) >= 0 && string.CompareOrdinal(image, fold(end)) < 0, name);
                    }
                }
            Assert.Equal("SteelSeriesGH", VendorStateNotice.PrefixEnd("SteelSeriesGG"));
            Assert.Equal(@"o\'k", VendorStateNotice.WqlString("o'k"));
            Assert.Equal(@"a\\b", VendorStateNotice.WqlString(@"a\b"));

            var exists = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\", @"C:\Program Files" };
            var point = VendorStateNotice.WatchPoint(@"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe", exists.Contains);
            Assert.Equal((@"C:\Program Files", "Corsair"), point);
            exists.Add(@"C:\Program Files\Corsair\Corsair iCUE5 Software");
            exists.Add(@"C:\Program Files\Corsair");
            point = VendorStateNotice.WatchPoint(@"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe", exists.Contains);
            Assert.Equal((@"C:\Program Files\Corsair\Corsair iCUE5 Software", "iCUE.exe"), point);
            Assert.Null(VendorStateNotice.Start());
        }

        [Fact]
        public void AFailedContainerLookup_IsAskedAgainOnADoublingWait()
        {
            Assert.Equal(500, PeripheralOutputHost.ContainerRetryMs(1));
            Assert.Equal(1000, PeripheralOutputHost.ContainerRetryMs(2));
            Assert.Equal(PeripheralOutputHost.ContainerRetryMaxMs, PeripheralOutputHost.ContainerRetryMs(20));
            var cache = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            var retry = new Dictionary<string, (long At, int Fails)>(StringComparer.OrdinalIgnoreCase);
            int asked = 0;
            Guid answer = Guid.Empty;
            Guid Lookup(string _) { asked++; return answer; }
            Assert.Equal(Guid.Empty, PeripheralOutputHost.ResolveContainer(cache, retry, "p", Lookup, 0));
            PeripheralOutputHost.ResolveContainer(cache, retry, "p", Lookup, 499);
            Assert.Equal(1, asked);
            PeripheralOutputHost.ResolveContainer(cache, retry, "p", Lookup, 500);
            Assert.Equal(2, asked);
            PeripheralOutputHost.ResolveContainer(cache, retry, "p", Lookup, 1499);
            Assert.Equal(2, asked);
            answer = Guid.NewGuid();
            Assert.Equal(answer, PeripheralOutputHost.ResolveContainer(cache, retry, "p", Lookup, 1500));
            Assert.Empty(retry);
            PeripheralOutputHost.ForgetRetries(retry, new HashSet<string>());
        }

        /// <summary>The host waits to a failed lookup's retry time, and a
        /// device change asks again at once.</summary>
        [Fact]
        public void TheHostWaitsToTheRetryTime_AndADeviceChangeAsksAtOnce()
        {
            int asked = 0;
            using var host = Host(containerOf: _ => { Interlocked.Increment(ref asked); return Guid.Empty; });
            var mouse = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), IsOnline = true, CapType = InputDeviceType.Mouse,
                VendorId = PeripheralLinker.LogitechVid, ProdId = 0xC539, DevicePath = MousePath,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(mouse);
            host.Start();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref asked) >= 1 && host.WaitMs == PeripheralOutputHost.LinkMs, 5000),
                "the retry is the wait");
            int before = Volatile.Read(ref asked);
            WokenBy(host, () => host.DevicesChanged(), "a device change");
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref asked) > before, 5000), "the device change asked again at once");
        }

        /// <summary>Every writer of an assignment is heard: a record's slot or
        /// device, the list's adds and removals, and a new settings set.</summary>
        [Fact]
        public void EveryAssignmentWriter_RaisesTheNotice()
        {
            int heard = 0;
            int thread = Environment.CurrentManagedThreadId;
            // Only this thread's writes are counted: tests in other
            // collections write settings at the same time.
            void Count() { if (Environment.CurrentManagedThreadId == thread) Interlocked.Increment(ref heard); }
            UserSetting.AssignmentNotice += Count;
            try
            {
                var us = new UserSetting();
                int n = Volatile.Read(ref heard);
                us.MapTo = 2;
                Assert.Equal(n + 1, Volatile.Read(ref heard));
                us.MapTo = 2;
                Assert.Equal(n + 1, Volatile.Read(ref heard));
                us.InstanceGuid = Guid.NewGuid();
                Assert.Equal(n + 2, Volatile.Read(ref heard));
                var list = new SettingList();
                list.Add(us);
                list.Remove(us);
                list.AddRange(new[] { us });
                list.RemoveAll(_ => true);
                list.Insert(0, us);
                list.Clear();
                Assert.Equal(n + 8, Volatile.Read(ref heard));
                SettingsManager.UserSettings = new SettingsCollection();
                Assert.Equal(n + 9, Volatile.Read(ref heard));
            }
            finally { UserSetting.AssignmentNotice -= Count; }
        }
    }
}
