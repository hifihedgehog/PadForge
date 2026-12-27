using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HIDMaestro;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Removing HIDMaestro from Settings (#518): HIDMaestro 2.0.1's
    /// HMUninstall behind a preview. The engine stops before the removal and
    /// is never started by it, the status line says how it ended, and the
    /// dialog lists what a preview found or what a removal could not take.
    /// The test host never runs the removal (TestHostFenceTests,
    /// HIDMaestro_IsNotRemoved), so these tests hand it a seam.
    /// </summary>
    public class HIDMaestroRemovalTests
    {
        private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;

        internal static HMUninstallEntry Entry(string kind, string location, HMUninstallOutcome outcome, string reason = null) =>
            (HMUninstallEntry)Activator.CreateInstance(typeof(HMUninstallEntry), Internal, null,
                new object[] { kind, location, outcome, reason }, null);

        internal static HMRunningProgram Program(int processId, string imagePath) =>
            (HMRunningProgram)Activator.CreateInstance(typeof(HMRunningProgram), Internal, null,
                new object[] { processId, imagePath, "2.0.2" }, null);

        internal static HMUninstallReport Report(bool preview, HMUninstallStatus status,
            HMRunningProgram[] programs, params HMUninstallEntry[] entries) =>
            (HMUninstallReport)Activator.CreateInstance(typeof(HMUninstallReport), Internal, null,
                new object[] { preview, status, programs, entries }, null);

        /// <summary>The engine's stop runs first, then the removal, with the
        /// usbip-win2 choice the user confirmed. With no stop to run, the
        /// removal runs alone.</summary>
        [Fact]
        public void TheEngineStopsBeforeTheRemoval()
        {
            var order = new List<string>();
            HMUninstallOptions seen = null;
            var report = Report(false, HMUninstallStatus.Removed, Array.Empty<HMRunningProgram>());
            HIDMaestroRemoval.RunSeam = o => { order.Add("remove"); seen = o; return report; };
            try
            {
                Assert.Same(report, HIDMaestroRemoval.Run(includeUsbip: true, () => order.Add("stop")));
                Assert.Equal(new[] { "stop", "remove" }, order);
                Assert.True(seen.IncludeUsbip);

                order.Clear();
                Assert.Same(report, HIDMaestroRemoval.Run(includeUsbip: false, stopEngine: null));
                Assert.Equal(new[] { "remove" }, order);
                Assert.False(seen.IncludeUsbip);
            }
            finally { HIDMaestroRemoval.RunSeam = null; }
        }

        /// <summary>The preview reads the PC with the same choice.</summary>
        [Fact]
        public void ThePreviewCarriesTheUsbipChoice()
        {
            var report = Report(true, HMUninstallStatus.Previewed, Array.Empty<HMRunningProgram>());
            var asked = new List<bool>();
            HIDMaestroRemoval.PreviewSeam = o => { asked.Add(o.IncludeUsbip); return report; };
            try
            {
                Assert.Same(report, HIDMaestroRemoval.Preview(includeUsbip: false));
                Assert.Same(report, HIDMaestroRemoval.Preview(includeUsbip: true));
                Assert.Equal(new[] { false, true }, asked);
            }
            finally { HIDMaestroRemoval.PreviewSeam = null; }
        }

        /// <summary>Each way a removal ends has its own status line. A
        /// blocked one names the programs to close, by file name.</summary>
        [Fact]
        public void TheStatusLineSaysHowTheRemovalEnded()
        {
            var none = Array.Empty<HMRunningProgram>();
            Assert.Equal(Strings.Instance.Status_HIDMaestroRemoved,
                HIDMaestroRemoval.StatusLine(Report(false, HMUninstallStatus.Removed, none)));
            Assert.Equal(Strings.Instance.Status_HIDMaestroRemovedRestart,
                HIDMaestroRemoval.StatusLine(Report(false, HMUninstallStatus.RemovedRestartPending, none)));
            Assert.Equal(Strings.Instance.Status_HIDMaestroRemovalFailed,
                HIDMaestroRemoval.StatusLine(Report(false, HMUninstallStatus.Failed, none,
                    Entry("folder", @"C:\ProgramData\HIDMaestro", HMUninstallOutcome.Failed, "in use (Win32 error 32)"))));

            var blocked = Report(false, HMUninstallStatus.Blocked,
                new[] { Program(4528, @"C:\Tools\DS4Windows\DS4Windows.exe"), Program(77, null) });
            Assert.Equal(string.Format(Strings.Instance.Status_HIDMaestroRemovalBlocked_Format,
                    "DS4Windows.exe, " + string.Format(Strings.Instance.HIDMaestroUninstall_Process_Format, "77")),
                HIDMaestroRemoval.StatusLine(blocked));
        }

        /// <summary>A program is named by its executable, or by its process
        /// ID when Windows would not give the path, and "?" when HIDMaestro
        /// knows it runs but could not name it.</summary>
        [Fact]
        public void ABlockingProgramIsNamedAsWellAsWindowsAllows()
        {
            var named = Program(12, @"C:\Games\Handheld Companion\HandheldCompanion.exe");
            Assert.Equal("HandheldCompanion.exe", HIDMaestroRemoval.ProgramName(named, fullPath: false));
            Assert.Equal(@"C:\Games\Handheld Companion\HandheldCompanion.exe", HIDMaestroRemoval.ProgramName(named, fullPath: true));
            Assert.Equal(string.Format(Strings.Instance.HIDMaestroUninstall_Process_Format, "?"),
                HIDMaestroRemoval.ProgramName(Program(0, null), fullPath: true));
        }

        /// <summary>A preview lists every item, with the reason beside each
        /// one that stays or could not be read.</summary>
        [Fact]
        public void ThePreviewListsEveryItemAndWhyOneStays()
        {
            var rows = UninstallHIDMaestroDialog.RowsFor(Report(true, HMUninstallStatus.Failed, Array.Empty<HMRunningProgram>(),
                Entry("driver package", "oem5.inf (hidmaestro.inf)", HMUninstallOutcome.WouldRemove),
                Entry("service setting", "GameInputSvc", HMUninstallOutcome.Kept, "HIDMaestro never recorded its earlier value"),
                Entry("removal step", "running programs", HMUninstallOutcome.Failed, "could not be read: Access is denied")));
            Assert.Equal(3, rows.Count);
            Assert.Equal("oem5.inf (hidmaestro.inf)", rows[0].Location);
            Assert.Equal("driver package", rows[0].Kind);
            Assert.Null(rows[0].Detail);
            Assert.Equal(string.Format(Strings.Instance.HIDMaestroUninstall_Stays_Format, "HIDMaestro never recorded its earlier value"), rows[1].Detail);
            Assert.Equal(string.Format(Strings.Instance.HIDMaestroUninstall_CannotRead_Format, "could not be read: Access is denied"), rows[2].Detail);

            // Each row leads with what the item is, its first letter upper,
            // and ends with what becomes of it. Only an item the removal
            // takes reads quiet.
            Assert.Equal("Driver package", rows[0].Title);
            Assert.Equal("Service setting", rows[1].Title);
            Assert.Equal(Strings.Instance.HIDMaestroUninstall_OutcomeRemoved, rows[0].Outcome);
            Assert.Equal(Strings.Instance.HIDMaestroUninstall_OutcomeKept, rows[1].Outcome);
            Assert.Equal(Strings.Instance.HIDMaestroUninstall_OutcomeUnread, rows[2].Outcome);
            Assert.Equal(new[] { true, false, false }, rows.Select(r => r.IsRemoved));
            Assert.Equal("Driver package, oem5.inf (hidmaestro.inf), " + Strings.Instance.HIDMaestroUninstall_OutcomeRemoved, rows[0].ToString());
        }

        /// <summary>After a removal the list holds only what it could not
        /// take, each with how it failed.</summary>
        [Fact]
        public void ARemovalListsOnlyWhatItCouldNotTake()
        {
            var rows = UninstallHIDMaestroDialog.RowsFor(Report(false, HMUninstallStatus.Failed, Array.Empty<HMRunningProgram>(),
                Entry("devnode", @"ROOT\HIDCLASS\0000", HMUninstallOutcome.Removed),
                Entry("folder", @"C:\Program Files\HIDMaestro", HMUninstallOutcome.RemovedAtRestart),
                Entry("service setting", "GameInputSvc", HMUninstallOutcome.Kept, "HIDMaestro never recorded its earlier value"),
                Entry("OpenVR registration", @"C:\Users\Player\AppData\Local\openvr\openvrpaths.vrpath", HMUninstallOutcome.Failed, "in use (Win32 error 32)")));
            var row = Assert.Single(rows);
            Assert.Equal("OpenVR registration", row.Kind);
            Assert.Equal(string.Format(Strings.Instance.HIDMaestroUninstall_NotRemoved_Format, "in use (Win32 error 32)"), row.Detail);
            Assert.Equal("OpenVR registration", row.Title);
            Assert.Equal(Strings.Instance.HIDMaestroUninstall_OutcomeNotRemoved, row.Outcome);
            Assert.False(row.IsRemoved);
        }

        /// <summary>Uninstall opens only when a removal has something to
        /// do and nothing blocks it. A part of the PC the preview could not
        /// read counts, since the removal reads it again.</summary>
        [Fact]
        public void UninstallOpensOnlyWhenThereIsSomethingToTake()
        {
            var none = Array.Empty<HMRunningProgram>();
            var take = Entry("driver package", "oem5.inf (hidmaestro.inf)", HMUninstallOutcome.WouldRemove);
            var keep = Entry("service setting", "GameInputSvc", HMUninstallOutcome.Kept, "HIDMaestro never recorded its earlier value");
            var unread = Entry("folder", @"C:\Program Files\HIDMaestro", HMUninstallOutcome.Failed, "could not be opened");

            Assert.True(UninstallHIDMaestroDialog.CanRemove(Report(true, HMUninstallStatus.Previewed, none, take, keep)));
            Assert.True(UninstallHIDMaestroDialog.CanRemove(Report(true, HMUninstallStatus.Failed, none, unread)));
            Assert.False(UninstallHIDMaestroDialog.CanRemove(Report(true, HMUninstallStatus.Previewed, none, keep)));
            Assert.False(UninstallHIDMaestroDialog.CanRemove(Report(true, HMUninstallStatus.Previewed, none)));
            Assert.False(UninstallHIDMaestroDialog.CanRemove(Report(true, HMUninstallStatus.Blocked,
                new[] { Program(4528, @"C:\Tools\DS4Windows.exe") }, take)));
            Assert.False(UninstallHIDMaestroDialog.CanRemove(null));
        }

        /// <summary>The Settings flow confirms first, shows the engine
        /// stopping, waits out a stop Home's engine flame started, and only
        /// then runs the removal with the engine's stop. Nothing in it starts
        /// the engine again: starting it installs HIDMaestro again.</summary>
        [Fact]
        public void TheFlowStopsTheEngineFirstAndNeverStartsIt()
        {
            string main = OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs");
            Assert.Contains("_viewModel.Settings.UninstallHIDMaestroRequested += async (s, e) => await UninstallHIDMaestroAsync();",
                main, StringComparison.Ordinal);
            string body = FenceSource.Body(main, "private async Task UninstallHIDMaestroAsync()");
            int confirm = body.IndexOf("Views.UninstallHIDMaestroDialog.Confirm(", StringComparison.Ordinal);
            int stopping = body.IndexOf("if (stopEngine) ShowEngineStopping();", StringComparison.Ordinal);
            int wait = body.IndexOf("try { pendingStop?.Wait(); } catch { }", StringComparison.Ordinal);
            int run = body.IndexOf("report = HIDMaestroRemoval.Run(includeUsbip, stopEngine ? _inputService.Stop : null);", StringComparison.Ordinal);
            Assert.True(confirm >= 0 && stopping > confirm && wait > stopping && run > wait,
                $"confirm {confirm}, stopping {stopping}, wait {wait}, run {run}");
            Assert.DoesNotContain("_inputService.Start", body, StringComparison.Ordinal);
            // Home's button and the automation command set stop the engine
            // through one method, which keeps the task a removal waits on (#597).
            string automation = OffLimitsSource.Read("PadForge.App/MainWindow.Automation.cs");
            Assert.Contains("_engineStopTask = System.Threading.Tasks.Task.Run(() => _inputService.Stop());",
                FenceSource.Body(automation, "private void StopEngine()"), StringComparison.Ordinal);
        }

        /// <summary>A press of Home's engine button while the engine still
        /// stops was dropped: InputService.Start does nothing until the
        /// engine is gone. The press starts it at the end of that stop, unless
        /// PadForge closes or a driver's removal, which leaves the engine
        /// stopped, waits for the same stop.</summary>
        [Fact]
        public void APressWhileTheEngineStops_StartsItAfterTheStop()
        {
            string automation = OffLimitsSource.Read("PadForge.App/MainWindow.Automation.cs");
            string toggle = FenceSource.Body(automation, "private void ToggleEngine()");
            int stop = toggle.IndexOf("if (_viewModel.IsEngineRunning) StopEngine();", StringComparison.Ordinal);
            int wait = toggle.IndexOf("else if (_engineStopTask is { IsCompleted: false }) _startAfterStop = true;", StringComparison.Ordinal);
            int start = toggle.IndexOf("else StartEngine();", StringComparison.Ordinal);
            Assert.True(stop >= 0 && wait > stop && start > wait, $"stop {stop}, wait {wait}, start {start}");

            string stopping = FenceSource.Body(automation, "private void StopEngine()");
            int cleared = stopping.IndexOf("_startAfterStop = false;", StringComparison.Ordinal);
            int run = stopping.IndexOf("_engineStopTask = ", StringComparison.Ordinal);
            int after = stopping.IndexOf("if (_startAfterStop && !_shutdownStarted) StartEngine();", StringComparison.Ordinal);
            Assert.True(cleared >= 0 && run > cleared && after > run, $"cleared {cleared}, run {run}, after {after}");

            string main = OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs");
            foreach (string removal in new[] { "UninstallHIDMaestroAsync", "UninstallBthPS3Async" })
                Assert.Matches(@"var pendingStop = _engineStopTask;\s+_startAfterStop = false;",
                    FenceSource.Body(main, "private async Task " + removal + "()"));
        }

        /// <summary>A program that turns the engine off while it still stops
        /// takes back the press that starts it after the stop. The program is
        /// told that the engine is off, so it stays off.</summary>
        [Fact]
        public void EngineOffWhileTheEngineStops_LeavesItOff()
        {
            const BindingFlags any = Internal | BindingFlags.Public;
            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            var stopping = new TaskCompletionSource();
            typeof(MainWindow).GetField("_engineStopTask", any).SetValue(window, stopping.Task);
            var pressed = typeof(MainWindow).GetField("_startAfterStop", any);
            pressed.SetValue(window, true);
            var programs = typeof(MainWindow).GetNestedType("AutomationTarget", BindingFlags.NonPublic);
            var target = Activator.CreateInstance(programs, any, null, new object[] { window }, null);
            string Turn(bool on) => programs.GetMethod("SetEngine", any).Invoke(target, new object[] { on }).ToString();

            // On is refused while the engine stops, and leaves the press.
            Assert.Equal("Busy", Turn(on: true));
            Assert.True((bool)pressed.GetValue(window));
            Assert.Equal("Done", Turn(on: false));
            Assert.False((bool)pressed.GetValue(window));
            stopping.SetResult();
        }

        /// <summary>The HIDMaestro row of the Drivers card reads the driver
        /// store, or on the USB/IP backend the host controller, and never
        /// constructs an HIDMaestro context: a context's warm-up stages the
        /// driver files again in an elevated process with no driver
        /// installed, which would follow every removal.</summary>
        [Fact]
        public void TheSettingsCardReadsTheDriverStoreAndNoContext()
        {
            string removal = OffLimitsSource.Read("PadForge.App/Services/HIDMaestroRemoval.cs");
            Assert.DoesNotContain("new HMContext(", removal, StringComparison.Ordinal);
            Assert.Contains("Directory.EnumerateDirectories(repository, \"hidmaestro*.inf_*\")", removal, StringComparison.Ordinal);
            string main = OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs");
            Assert.Contains("bool installed = HIDMaestroRemoval.IsDriverInstalled(out string version);", main, StringComparison.Ordinal);

            // In the test host the backend read refuses, so with no seam the
            // read answers false and never throws, whatever this PC holds.
            Assert.False(HIDMaestroRemoval.IsDriverInstalled());
        }

        /// <summary>On a machine whose HIDMaestro backend is USB/IP, as on
        /// Windows on ARM, HIDMaestro installs usbip-win2's host controller
        /// in place of its own driver, so its driver package never reaches
        /// the driver store, and HIDMaestro's own answer reads the host
        /// controller (HMContext.IsDriverInstalled at eb2f2ce0). The row
        /// gives the same answer. On the UMDF2 backend the driver store
        /// answers, whatever the host controller says.</summary>
        [Fact]
        public void OnTheUsbipBackend_TheRowReadsTheHostController()
        {
            var backend = HIDMaestroRemoval.MachineBackendSeam;
            var usbip = HIDMaestroRemoval.UsbipAvailableSeam;
            try
            {
                HIDMaestroRemoval.MachineBackendSeam = () => HMBackend.Usbip;
                HIDMaestroRemoval.UsbipAvailableSeam = () => true;
                Assert.True(HIDMaestroRemoval.IsDriverInstalled());
                HIDMaestroRemoval.UsbipAvailableSeam = () => false;
                Assert.False(HIDMaestroRemoval.IsDriverInstalled());

                string repository = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "DriverStore", "FileRepository");
                bool inStore = System.IO.Directory.Exists(repository)
                    && System.IO.Directory.EnumerateDirectories(repository, "hidmaestro.inf_*").Any()
                    && System.IO.Directory.EnumerateDirectories(repository, "hidmaestro_xusb.inf_*").Any();
                HIDMaestroRemoval.MachineBackendSeam = () => HMBackend.Umdf2;
                HIDMaestroRemoval.UsbipAvailableSeam = () => !inStore;
                Assert.Equal(inStore, HIDMaestroRemoval.IsDriverInstalled());
            }
            finally
            {
                HIDMaestroRemoval.MachineBackendSeam = backend;
                HIDMaestroRemoval.UsbipAvailableSeam = usbip;
            }
        }

        /// <summary>On UMDF2 the driver is installed only while both of its
        /// packages are in the driver store, the test HIDMaestro's own check
        /// makes (PnputilHelper.IsHidMaestroDriverInstalled at v2.4.0: the
        /// fast path needs hasMain and hasXusb, and InstalledFrom every entry
        /// of HidMaestroInfNames). A removal that took hidmaestro_xusb.inf
        /// and left hidmaestro.inf read as installed here, and HIDMaestro
        /// installs again at the next create.</summary>
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, true, true)]
        public void OnUmdf2_TheDriverIsInstalled_OnlyWithBothPackages(bool main, bool xusb, bool installed)
        {
            string repository = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForge_HmRepo_" + Guid.NewGuid().ToString("N"));
            var backend = HIDMaestroRemoval.MachineBackendSeam;
            var seam = HIDMaestroRemoval.RepositorySeam;
            try
            {
                System.IO.Directory.CreateDirectory(repository);
                if (main) System.IO.Directory.CreateDirectory(System.IO.Path.Combine(repository, "hidmaestro.inf_amd64_0123456789abcdef"));
                if (xusb) System.IO.Directory.CreateDirectory(System.IO.Path.Combine(repository, "hidmaestro_xusb.inf_amd64_0123456789abcdef"));
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(repository, "other.inf_amd64_0123456789abcdef"));
                HIDMaestroRemoval.MachineBackendSeam = () => HMBackend.Umdf2;
                HIDMaestroRemoval.RepositorySeam = () => repository;
                Assert.Equal(installed, HIDMaestroRemoval.IsDriverInstalled());
            }
            finally
            {
                HIDMaestroRemoval.MachineBackendSeam = backend;
                HIDMaestroRemoval.RepositorySeam = seam;
                try { System.IO.Directory.Delete(repository, true); } catch { }
            }
        }

        /// <summary>The row's number is the installed driver's: the newest
        /// hidmaestro.inf package's DriverVer, as HIDMaestro's own deploy
        /// reads the installed driver (DriverDeploy.InstalledDriver at
        /// v2.4.0), and no number while the driver is not installed. The
        /// SDK's version stood there, beside a driver that could still be an
        /// older package.</summary>
        [Fact]
        public void TheRowsVersion_IsTheNewestInstalledPackages()
        {
            string repository = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForge_HmRepo_" + Guid.NewGuid().ToString("N"));
            var backend = HIDMaestroRemoval.MachineBackendSeam;
            var seam = HIDMaestroRemoval.RepositorySeam;
            try
            {
                void Package(string folder, string inf, string driverVer)
                {
                    string dir = System.IO.Path.Combine(repository, folder);
                    System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, inf),
                        string.Join(System.Environment.NewLine, "[Version]", "Signature=$Windows NT$", "DriverVer = " + driverVer, ""));
                }
                Package("hidmaestro.inf_amd64_aaaaaaaaaaaaaaaa", "hidmaestro.inf", "05/01/2026,2.1.0.5");
                Package("hidmaestro.inf_amd64_bbbbbbbbbbbbbbbb", "hidmaestro.inf", "11/20/2026,2.4.0.7");
                HIDMaestroRemoval.MachineBackendSeam = () => HMBackend.Umdf2;
                HIDMaestroRemoval.RepositorySeam = () => repository;

                Assert.False(HIDMaestroRemoval.IsDriverInstalled(out string none));
                Assert.Null(none);

                Package("hidmaestro_xusb.inf_amd64_cccccccccccccccc", "hidmaestro_xusb.inf", "11/20/2026,2.4.0.7");
                Assert.True(HIDMaestroRemoval.IsDriverInstalled(out string version));
                Assert.Equal("2.4.0", version);

                HIDMaestroRemoval.MachineBackendSeam = () => HMBackend.Usbip;
                var usbip = HIDMaestroRemoval.UsbipAvailableSeam;
                try
                {
                    HIDMaestroRemoval.UsbipAvailableSeam = () => true;
                    Assert.True(HIDMaestroRemoval.IsDriverInstalled(out string onUsbip));
                    Assert.Null(onUsbip);
                }
                finally { HIDMaestroRemoval.UsbipAvailableSeam = usbip; }
            }
            finally
            {
                HIDMaestroRemoval.MachineBackendSeam = backend;
                HIDMaestroRemoval.RepositorySeam = seam;
                try { System.IO.Directory.Delete(repository, true); } catch { }
            }
        }

        /// <summary>The card shows the installed state in the UI language
        /// and follows a change of it.</summary>
        [Fact]
        public void TheCardStatusFollowsTheDriverStore()
        {
            var vm = new PadForge.ViewModels.SettingsViewModel();
            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.IsHIDMaestroInstalled = true;
            Assert.Equal(Strings.Instance.Common_Installed, vm.HIDMaestroStatusText);
            Assert.Contains(nameof(vm.HIDMaestroStatusText), raised);
            vm.IsHIDMaestroInstalled = false;
            Assert.Equal(Strings.Instance.Common_NotInstalled, vm.HIDMaestroStatusText);
            Assert.True(vm.UninstallHIDMaestroCommand.CanExecute(null));
        }
    }
}
