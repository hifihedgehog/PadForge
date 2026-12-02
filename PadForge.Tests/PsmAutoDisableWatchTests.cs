using System.IO;
using Microsoft.Win32;
using PadForge.Services;

namespace PadForge.Tests;

/// <summary>
/// Discussion #602: BthPS3 refuses an incoming Bluetooth HID connection from a
/// pad outside the PlayStation 3 family, a DualShock 4 or a DualSense, and
/// turns PSM patching off on filter instance 0 so the pad's retry reaches
/// Windows' own HID stack (BthPS3 v3.2.1 L2CAP.Connect.c:215-279). Its own
/// timer turns patching back on only while AutoEnableFilter is set, and
/// PadForge clears that value when it owns the patch, so a DualShock 3 was
/// refused until PadForge started again. PadForge now answers the refusal: it
/// turns patching off on every filter instance and back on after a grace.
/// </summary>
public sealed class PsmAutoDisableWatchTests : IDisposable
{
    private const string TestRoot = @"Software\PadForgeTests\PsmAutoDisableWatch";
    private const string Radio = TestRoot + @"\Radio0\Device Parameters";

    public PsmAutoDisableWatchTests()
    {
        Registry.CurrentUser.DeleteSubKeyTree(TestRoot, throwOnMissingSubKey: false);
        using var key = Registry.CurrentUser.CreateSubKey(Radio, writable: true);
        key.SetValue(PsmAutoDisableWatch.PatchValue, 1, RegistryValueKind.DWord);
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(TestRoot, throwOnMissingSubKey: false); }
        catch { }
    }

    private static void SetPatch(int value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Radio, writable: true);
        key.SetValue(PsmAutoDisableWatch.PatchValue, value, RegistryValueKind.DWord);
    }

    [Theory]
    [InlineData(true, true, true, false, true)]   // off, owned, wanted, no Wii scan: turn it back on
    [InlineData(false, true, true, false, false)] // still on: nothing to do
    [InlineData(true, false, true, false, false)] // DsHidMini's stack: its driver turns it back on itself
    [InlineData(true, true, false, false, false)] // no PlayStation 3 family pad here: off is the policy
    [InlineData(true, true, true, true, false)]   // a Wii scan holds it off and reconciles at its end
    public void Rearm_OnlyForAPatchPadForgeOwnsAndWants_WithNoWiiScanHoldingItOff(
        bool patchOff, bool padForgeOwnsPatch, bool policyWantsPatching, bool wiiScanHoldsItOff, bool expected)
    {
        Assert.Equal(expected, Ds3PairingService.ShouldRearmPsmPatch(
            patchOff, padForgeOwnsPatch, policyWantsPatching, wiiScanHoldsItOff));
    }

    [Theory]
    [InlineData(null, 15_000)]  // the driver's default of 10 s (Bluetooth.Context.c:298), raised to the floor
    [InlineData(10, 15_000)]    // what BthPS3.inf installs
    [InlineData(3, 15_000)]
    [InlineData(0, 15_000)]
    [InlineData(-5, 15_000)]
    [InlineData(30, 30_000)]    // a longer delay set in BthPS3's own tool is kept
    [InlineData(600, 60_000)]
    [InlineData("10", 15_000)]  // not a DWORD: the default
    public void RearmDelay_IsTheDriversDelay_NeverShorterThan15Seconds(object configured, int expectedMs)
    {
        Assert.Equal(expectedMs, Ds3PairingService.PsmRearmDelayMs(configured));
    }

    [Fact]
    public void ADisableWrittenToARadiosKey_IsSeen_AndTheWatchStaysArmed()
    {
        var seen = new System.Collections.Concurrent.BlockingCollection<string>();
        using var watch = new PsmAutoDisableWatch(Registry.CurrentUser, () => new[] { Radio }, seen.Add);
        watch.Refresh();
        Assert.Equal(1, watch.WatchedCount);

        // The filter writes 0 when the profile driver turns patching off
        // (BthPS3PSM Sideband.c:430-471, :603-643).
        SetPatch(0);
        Assert.True(seen.TryTake(out string first, 5000), "the disable was not seen");
        Assert.Equal(Radio, first);

        // Turned back on: a change, but no disable to act on.
        SetPatch(1);
        Assert.False(seen.TryTake(out _, 750));

        // Each notice arms the watch again, so the next disable is seen too.
        SetPatch(0);
        Assert.True(seen.TryTake(out _, 5000), "the second disable was not seen");
    }

    [Fact]
    public void ARadioThatIsGone_IsDropped_AndOneThatAppears_IsWatchedAtTheNextRefresh()
    {
        const string second = TestRoot + @"\Radio1\Device Parameters";
        var paths = new List<string> { Radio, second };
        var seen = new System.Collections.Concurrent.BlockingCollection<string>();
        using var watch = new PsmAutoDisableWatch(Registry.CurrentUser, () => paths, seen.Add);
        watch.Refresh();
        Assert.Equal(1, watch.WatchedCount); // the second radio has no key yet

        using (var key = Registry.CurrentUser.CreateSubKey(second, writable: true))
            key.SetValue(PsmAutoDisableWatch.PatchValue, 1, RegistryValueKind.DWord);
        watch.Refresh();
        Assert.Equal(2, watch.WatchedCount);

        using (var key = Registry.CurrentUser.OpenSubKey(second, writable: true))
            key.SetValue(PsmAutoDisableWatch.PatchValue, 0, RegistryValueKind.DWord);
        Assert.True(seen.TryTake(out string path, 5000), "the second radio's disable was not seen");
        Assert.Equal(second, path);

        paths.Remove(second);
        watch.Refresh();
        Assert.Equal(1, watch.WatchedCount);
    }

    [Fact]
    public void ARadiosArrival_IsToldFromEveryOtherDeviceNotice()
    {
        // GUID_BLUETOOTH_RADIO_INTERFACE, the interface a radio registers
        // (Nefarius.Utilities.Bluetooth HostRadio.cs:134).
        var radio = new Guid("92383b0e-f90e-4ac9-8d44-8c2d0d0ebda2");
        var hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        const int arrival = 0x8000, removal = 0x8004, devnodesChanged = 0x0007;
        const int deviceInterface = 0x5, handle = 0x6;
        Assert.True(Notice(arrival, deviceInterface, radio));
        Assert.False(Notice(arrival, deviceInterface, hid));
        Assert.False(Notice(removal, deviceInterface, radio));
        Assert.False(Notice(arrival, handle, radio));
        Assert.False(PsmAutoDisableWatch.IsRadioArrival((IntPtr)devnodesChanged, IntPtr.Zero));
        Assert.False(PsmAutoDisableWatch.IsRadioArrival((IntPtr)arrival, IntPtr.Zero));
    }

    /// <summary>A DEV_BROADCAST_DEVICEINTERFACE as Windows sends it: size,
    /// device type, reserved, then the class GUID at offset 12.</summary>
    private static bool Notice(int wParam, int deviceType, Guid classGuid)
    {
        IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(32);
        try
        {
            System.Runtime.InteropServices.Marshal.WriteInt32(buffer, 0, 30);
            System.Runtime.InteropServices.Marshal.WriteInt32(buffer, 4, deviceType);
            System.Runtime.InteropServices.Marshal.WriteInt32(buffer, 8, 0);
            System.Runtime.InteropServices.Marshal.Copy(classGuid.ToByteArray(), 0, buffer + 12, 16);
            System.Runtime.InteropServices.Marshal.WriteInt16(buffer, 28, 0);
            return PsmAutoDisableWatch.IsRadioArrival((IntPtr)wParam, buffer);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }

    [Fact]
    public void ARadioThatArrivesAfterLaunch_IsWatchedFromItsArrival()
    {
        const string second = TestRoot + @"\Radio1\Device Parameters";
        var paths = new[] { Radio, second };
        var seen = new System.Collections.Concurrent.BlockingCollection<string>();
        var field = typeof(Ds3PairingService).GetField("s_patchWatch",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        using var watch = new PsmAutoDisableWatch(Registry.CurrentUser, () => paths, seen.Add);
        watch.Refresh();
        Assert.Equal(1, watch.WatchedCount); // the second radio is not here yet

        // It arrives, holding the patch state its filter saved.
        using (var key = Registry.CurrentUser.CreateSubKey(second, writable: true))
            key.SetValue(PsmAutoDisableWatch.PatchValue, 1, RegistryValueKind.DWord);
        field.SetValue(null, watch);
        try
        {
            Ds3PairingService.OnBluetoothRadioArrived();
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (watch.WatchedCount < 2 && wait.ElapsedMilliseconds < 5000)
                System.Threading.Thread.Sleep(10);
            Assert.Equal(2, watch.WatchedCount);

            // BthPS3 refuses a pad there and its filter saves 0.
            using (var key = Registry.CurrentUser.OpenSubKey(second, writable: true))
                key.SetValue(PsmAutoDisableWatch.PatchValue, 0, RegistryValueKind.DWord);
            Assert.True(seen.TryTake(out string path, 5000), "the late radio's disable was not seen");
            Assert.Equal(second, path);
        }
        finally { field.SetValue(null, null); }
    }

    [Fact]
    public void AReArmThatFails_IsTriedAgain_WhilePatchingIsStillOwed()
    {
        // The first try reaches no radio, the second arms patching.
        int tries = 0, retries = 0;
        bool Rearm() => ++tries > 1;
        void Retry()
        {
            retries++;
            Ds3PairingService.RearmPsmPatch(Rearm, () => true, Retry);
        }
        Ds3PairingService.RearmPsmPatch(Rearm, () => true, Retry);
        Assert.Equal(2, tries);
        Assert.Equal(1, retries);

        // Not owed (the policy wants it off, DsHidMini's stack, or a Wii
        // scan holds it off): one try, no retry.
        tries = 0;
        retries = 0;
        Ds3PairingService.RearmPsmPatch(() => { tries++; return false; }, () => false, () => retries++);
        Assert.Equal(1, tries);
        Assert.Equal(0, retries);

        // Armed: no retry, and the owed check, a policy read, is not made.
        bool asked = false;
        Ds3PairingService.RearmPsmPatch(() => true, () => asked = true, () => retries++);
        Assert.False(asked);
        Assert.Equal(0, retries);

        // It runs on a timer's thread: a policy read that throws is caught
        // there and ends the retries.
        Ds3PairingService.RearmPsmPatch(() => false, () => throw new InvalidOperationException("policy read"), () => retries++);
        Assert.Equal(0, retries);
    }

    [Fact]
    public void AReArmThatCannotSucceed_StopsRetrying_AndWaitsForAnArrival()
    {
        var owedField = typeof(Ds3PairingService).GetField("s_rearmOwed",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var triesField = typeof(Ds3PairingService).GetField("s_rearmTries",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        triesField?.SetValue(null, 0);
        try
        {
            // A radio stays present, and its PSM control device never comes
            // back, so every re-arm fails. Each scheduled retry runs at once
            // here, and the test stops at 50 in case they never stop.
            int tries = 0, scheduled = 0;
            bool Rearm() { tries++; return false; }
            void Retry() => Ds3PairingService.RetryPsmRearm(() => true, Schedule);
            void Schedule()
            {
                if (++scheduled < 50) Ds3PairingService.RearmPsmPatch(Rearm, () => true, Retry);
            }
            Ds3PairingService.RearmPsmPatch(Rearm, () => true, Retry);
            Assert.Equal(Ds3PairingService.PsmRearmTimerRetries, scheduled);
            Assert.Equal(Ds3PairingService.PsmRearmTimerRetries + 1, tries);
            // The next radio's arrival runs it again.
            Assert.True((bool)owedField.GetValue(null));
        }
        finally
        {
            owedField.SetValue(null, false);
            triesField?.SetValue(null, 0);
        }
    }

    [Fact]
    public void ARadioTheFilterHasNotWrittenTo_IsWatched_AndItsFirstDisableIsSeen()
    {
        // Every present radio's device key is listed, with or without the
        // saved value, and a key that is both is listed once.
        const string saved = @"SYSTEM\CurrentControlSet\Enum\USB\VID_0A12&PID_0001\5&1\Device Parameters";
        var paths = PsmAutoDisableWatch.WatchPaths(new[] { saved },
            new[] { @"USB\VID_0A12&PID_0001\5&1", @"USB\VID_8087&PID_0036\5&2" });
        Assert.Equal(new[] { saved, @"SYSTEM\CurrentControlSet\Enum\USB\VID_8087&PID_0036\5&2\Device Parameters" }, paths);

        // A radio whose key holds no value yet: the filter's first save of 0
        // is a change to the key, and is seen.
        const string fresh = TestRoot + @"\Radio2\Device Parameters";
        Registry.CurrentUser.CreateSubKey(fresh, writable: true).Dispose();
        var seen = new System.Collections.Concurrent.BlockingCollection<string>();
        using var watch = new PsmAutoDisableWatch(Registry.CurrentUser, () => new[] { fresh }, seen.Add);
        watch.Refresh();
        Assert.Equal(1, watch.WatchedCount);
        using (var key = Registry.CurrentUser.OpenSubKey(fresh, writable: true))
            key.SetValue(PsmAutoDisableWatch.PatchValue, 0, RegistryValueKind.DWord);
        Assert.True(seen.TryTake(out string path, 5000), "the new radio's first disable was not seen");
        Assert.Equal(fresh, path);
    }

    [Fact]
    public void TheMainWindow_HandsARadiosArrivalToTheWatch()
    {
        string window = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "MainWindow.xaml.cs")).Replace("\r\n", "\n");
        int register = window.IndexOf("filter.dbcc_classguid = Ds3DriverInstaller.RadioInterface;", StringComparison.Ordinal);
        Assert.True(register > 0, "the window must register for the Bluetooth radio interface");
        Assert.Contains("_radioNotify = RegisterDeviceNotification(", window.Substring(register, 300));
        int ask = window.IndexOf("if (msg == WM_DEVICECHANGE && PsmAutoDisableWatch.IsRadioArrival(wParam, lParam))", StringComparison.Ordinal);
        Assert.True(ask > 0, "a device notice must be asked whether a radio arrived");
        Assert.Contains("Ds3PairingService.OnBluetoothRadioArrived();", window.Substring(ask, 200));
        Assert.Contains("UnregisterDeviceNotification(_radioNotify)", window);
    }

    [Fact]
    public void TheTestHost_WatchesNoRadio()
    {
        // Ds3DriverOffLimits fences the BthPS3 stack for the test process.
        Assert.Null(PsmAutoDisableWatch.StartForRadios(_ => { }));
    }

    [Fact]
    public void Startup_StartsTheWatch_AfterTheUpgradeAndTheReconcile()
    {
        string app = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "App.xaml.cs")).Replace("\r\n", "\n");
        int upgrade = app.IndexOf("Ds3PairingService.UpgradeDriversAtStartup();", StringComparison.Ordinal);
        int reconcile = app.IndexOf("Ds3PairingService.ReconcilePsmPatchForCrashSafety(\"startup\");", StringComparison.Ordinal);
        int watch = app.IndexOf("Ds3PairingService.StartPsmAutoDisableWatch();", StringComparison.Ordinal);
        Assert.True(upgrade > 0 && reconcile > upgrade && watch > reconcile,
            "the watch must start after the startup upgrade and the startup reconcile");

        // The re-arm ends the grace and runs the whole policy under the radio
        // gate the pairing ceremonies and the driver upgrade hold.
        string pairing = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "Services", "Ds3PairingService.cs")).Replace("\r\n", "\n");
        int rearm = pairing.IndexOf("private static void RearmPsmPatchNow()", StringComparison.Ordinal);
        Assert.True(rearm > 0);
        string body = pairing.Substring(rearm, 400);
        int gate = body.IndexOf("lock (_radioGate)", StringComparison.Ordinal);
        int end = body.IndexOf("Ds3DriverInstaller.EndPsmRefusalGrace();", StringComparison.Ordinal);
        int rearmReconcile = body.IndexOf("ReconcilePsmPatchForCrashSafety(\"auto-disabled\")", StringComparison.Ordinal);
        Assert.True(gate > 0 && end > gate && rearmReconcile > end,
            "the re-arm must end the grace before the reconcile turns patching back on, under the radio gate");
        // A re-arm that arms no radio is tried again while it is owed.
        Assert.Contains("}, PsmPatchStillOwed, RetryPsmRearm);", pairing.Substring(rearm, 600));

        // A refusal turns every instance off before the re-arm is scheduled,
        // and only a refusal that starts a grace schedules one.
        int answer = pairing.IndexOf("private static void OnPsmPatchTurnedOff(string radioKey)", StringComparison.Ordinal);
        Assert.True(answer > 0);
        string handler = pairing.Substring(answer, 2600);
        int grace = handler.IndexOf("if (!Ds3DriverInstaller.BeginPsmRefusalGrace(LogLine))", StringComparison.Ordinal);
        int schedule = handler.IndexOf("s_rearmTimer.Change(", StringComparison.Ordinal);
        Assert.True(grace > 0 && schedule > grace,
            "every filter instance is turned off before the re-arm is scheduled");
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }
}
