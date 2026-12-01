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
