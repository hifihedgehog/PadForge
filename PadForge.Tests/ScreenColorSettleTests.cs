using System.IO;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>A DualSense on Screen Color whose color has stopped changing: the
/// tick that repeats the last pass writes nothing, and the pad holds what every
/// tick before the change would have written. Each scenario runs twice on the
/// same frames and the same clock, once as before (every tick runs its pass) and
/// once with the repeat, and every report of every tick is compared.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class ScreenColorSettleTests : IDisposable
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    const int Slot = 15;
    const string Display = @"\\.\DISPLAY611";
    static readonly Guid Pad = new("00000000-0000-0000-0000-0000000005c1");

    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly bool[] created = SettingsManager.SlotCreated;
    readonly bool[] enabled = SettingsManager.SlotEnabled;
    readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
    readonly Func<int, Guid, (byte right, byte left)> rumble = UserEffectsDispatcher.SlotRumbleForDeviceProvider;
    readonly Func<float> peak = UserEffectsDispatcher.AudioPeakProvider;
    readonly string dir = Path.Combine(Path.GetTempPath(), "PadForge-Settle-" + Guid.NewGuid().ToString("N"));

    public ScreenColorSettleTests()
    {
        AudioPassthroughService.Shutdown();
        foreach (string name in new[] { "_workerThread", "_btThread" })
            if (typeof(AudioPassthroughService).GetField(name, Static)!.GetValue(null) is Thread t && t.IsAlive)
                Assert.True(t.Join(5000));
        Directory.CreateDirectory(dir);
    }

    public void Dispose()
    {
        UserEffectsDispatcher.SettledSkipOffForTest = false;
        UserEffectsDispatcher.WakeArmsNoTimerForTest = false;
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = configs;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = rumble;
        UserEffectsDispatcher.AudioPeakProvider = peak;
        SettingsManager.UserDevices = devices;
        SettingsManager.UserSettings = settings;
        SettingsManager.SlotCreated = created;
        SettingsManager.SlotEnabled = enabled;
        ScreenColorSource.GrabberSeam = null;
        ScreenColorSource.StartSeam = null;
        ScreenColorSource.ClockSeam = null;
        ScreenColorSource.ResetForTest();
        ClearExternal();
        try { Directory.Delete(dir, true); } catch { }
    }

    static void ClearExternal()
    {
        var state = typeof(UserEffectsDispatcher).GetField("s_externalState", Static)!.GetValue(null)!;
        var gate = typeof(UserEffectsDispatcher).GetField("s_externalStateLock", Static)!.GetValue(null)!;
        lock (gate) state.GetType().GetMethod("Clear")!.Invoke(state, null);
    }

    static ScreenFrame Solid(int rgb) => new(4, 4, Enumerable.Repeat(rgb, 16).ToArray());

    /// <summary>What a scenario can do before a tick.</summary>
    sealed class Run
    {
        public long Now = 5000;
        public ScreenCaptureWorker Worker;
        public readonly ScriptedGrabber Grabber = new();
        public UserDevice Device;
        public DeviceSlotConfig Config;
        public UserEffectsDispatcher Dispatcher;
        public byte Right, Left;
        public void Show(int rgb)
        {
            Grabber.Say(ScreenGrabResult.Frame, Solid(rgb));
            Worker.Step();
        }
    }

    /// <summary>Runs <paramref name="ticks"/> ticks 33 ms apart and returns the
    /// report each tick's window wrote, or an empty array for none.</summary>
    List<byte[]> Play(bool asBefore, int ticks, Action<int, Run> before) => Play(asBefore, false, ticks, before, out _);

    /// <summary>With <paramref name="sleeps"/>, a tick runs only while the
    /// writer's timer is awake, as the timer would run it, and
    /// <paramref name="ran"/> counts the ticks that ran.</summary>
    List<byte[]> Play(bool asBefore, bool sleeps, int ticks, Action<int, Run> before, out int ran)
    {
        ClearExternal();
        ScreenColorSource.ResetForTest();
        var run = new Run();
        ScreenColorSource.ClockSeam = () => run.Now;
        ScreenColorSource.GrabberSeam = _ => run.Grabber;
        ScreenColorSource.StartSeam = w => run.Worker = w;
        UserEffectsDispatcher.SettledSkipOffForTest = asBefore;
        UserEffectsDispatcher.WakeArmsNoTimerForTest = sleeps;
        var parked = typeof(UserEffectsDispatcher).GetField("_parked", Instance)!;
        ran = 0;
        UserEffectsDispatcher.AudioPeakProvider = () => 0f;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => (run.Right, run.Left);

        string file = Path.Combine(dir, "USB-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, []);
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.SlotCreated = new bool[16];
        SettingsManager.SlotEnabled = new bool[16];
        SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
        run.Device = new UserDevice
        {
            InstanceGuid = Pad, VendorId = 0x054C, ProdId = 0x0CE6, IsOnline = true, IsEnabled = true, DevicePath = file,
        };
        SettingsManager.UserDevices.Items.Add(run.Device);
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Slot });
        run.Config = new DeviceSlotConfig
        {
            LightbarMode = LightbarMode.ScreenColor,
            ScreenColorDisplay = Display,
            ScreenColorMethod = ScreenColorMethod.Average,
            ScreenColorSmoothing = 30,
        };
        var perDevice = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = run.Config };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => perDevice;
        // The anchor is the slot's selected config, a different object, so a
        // change to the pad's own config reaches no config handler.
        var anchor = new DeviceSlotConfig { LightbarMode = LightbarMode.ScreenColor, ScreenColorDisplay = Display };
        var tick = typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", Instance)!;
        var written = new List<byte[]>();
        using (run.Dispatcher = new UserEffectsDispatcher(Slot, anchor, startTimer: false))
        {
            for (int t = 0; t < ticks; t++)
            {
                run.Now = 5000 + 33L * t;
                if (run.Worker != null) before(t, run);
                // A demand starts the real timer. The test runs the ticks.
                (typeof(UserEffectsDispatcher).GetField("_animTimer", Instance)!.GetValue(run.Dispatcher) as Timer)
                    ?.Change(Timeout.Infinite, Timeout.Infinite);
                if (!sleeps || !(bool)parked.GetValue(run.Dispatcher)!)
                {
                    tick.Invoke(run.Dispatcher, [null]);
                    ran++;
                }
                using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                stream.SetLength(0);
                written.Add(bytes);
            }
        }
        return written;
    }

    /// <summary>Every tick: a report the new path writes is the one the old
    /// path wrote at that tick, and a tick the new path leaves out is one where
    /// the old path wrote what the pad already held. Returns how many ticks it
    /// left out.</summary>
    static int Compare(List<byte[]> before, List<byte[]> now)
    {
        Assert.Equal(before.Count, now.Count);
        byte[] held = null;
        int repeats = 0;
        for (int t = 0; t < before.Count; t++)
        {
            if (now[t].Length > 0)
            {
                Assert.True(before[t].SequenceEqual(now[t]), $"tick {t} wrote a different report");
                held = now[t];
            }
            else if (before[t].Length > 0)
            {
                Assert.True(held != null && before[t].SequenceEqual(held), $"tick {t} left out a report the pad did not hold");
                repeats++;
            }
        }
        return repeats;
    }

    void Scenario(int t, Run run)
    {
        // A claimed pad takes 60 frames of its audio burst first, which no
        // tick repeats, so the changes start after it.
        switch (t)
        {
            case 3: run.Show(0x204060); break;
            case 90: run.Show(0xC08020); break;
            case 110: run.Config.LightbarRed = 7; break;      // a change no report carries
            case 120: run.Config.PlayerLedMode = PlayerLedMode.Player3; break;
            case 140:
                run.Right = 120; run.Left = 40;
                UserEffectsDispatcher.OnPollingTick(Slot, true, false);
                break;
            case 150:
                run.Right = run.Left = 0;
                UserEffectsDispatcher.OnPollingTick(Slot, false, false);
                break;
            case 170: run.Show(0xC08020); break;              // the same colors in a new picture
            case 190: run.Config.ScreenColorBrightness = 40; break;
            // The device list's change runs ApplyOnce for the slot, as
            // InputService's re-apply loop does.
            case 210:
                run.Device.IsOnline = false;
                UserEffectsDispatcher.TryApplyOnce(Slot);
                break;
            case 220:
                run.Device.IsOnline = true;
                UserEffectsDispatcher.TryApplyOnce(Slot);
                break;
            case 300: run.Show(0x10F010); break;
            case 330:
                var payload = new byte[47];
                payload[1] = 0x04;
                payload[44] = 9; payload[45] = 8; payload[46] = 7;
                UserEffectsDispatcher.NotifyExternalSubsystems(Slot, payload);
                break;
        }
    }

    [Fact]
    public void ASettledScreenColor_WritesWhatEveryTickWouldHave_AndLeavesTheRepeatsOut()
    {
        var before = Play(asBefore: true, 345, Scenario);
        var now = Play(asBefore: false, 345, Scenario);
        int repeats = Compare(before, now);
        // Positive controls: the old path wrote on every tick the pad was
        // online, the new one left most of the still ticks out, and it wrote on
        // each change.
        Assert.True(before.Count(b => b.Length > 0) >= 335, "the old path did not write every tick");
        Assert.True(repeats > 150, $"only {repeats} ticks were left out");
        foreach (int change in new[] { 3, 90, 120, 140, 150, 190, 220, 300, 330 })
            Assert.True(now[change].Length > 0, $"tick {change} wrote nothing");
    }

    /// <summary>The timer sleeps once the color has settled, and the ticks
    /// that still run, woken by a new picture, a config change, a demand, a
    /// device's return and a game's write, write what every tick before the
    /// change would have, at the same ticks.</summary>
    [Fact]
    public void ASleepingTimer_WakesForEachChange_AndWritesWhatEveryTickWouldHave()
    {
        var before = Play(asBefore: true, 345, Scenario);
        var now = Play(asBefore: false, sleeps: true, 345, Scenario, out int ran);
        int repeats = Compare(before, now);
        Assert.True(repeats > 150, $"only {repeats} ticks were left out");
        Assert.True(ran < 345 - 100, $"{ran} of 345 ticks ran");
        foreach (int change in new[] { 3, 90, 120, 140, 150, 190, 220, 300, 330 })
            Assert.True(now[change].Length > 0, $"tick {change} wrote nothing");
    }

    /// <summary>A demand that lands after a tick read its inputs and before
    /// it slept, here a game's rumble from the poll thread, keeps the timer
    /// awake, and the next tick writes it.</summary>
    [Fact]
    public void AWakeBetweenTheChecksAndTheSleep_KeepsTheTimerAwake()
    {
        int woke = -1, at = 0;
        Run current = null;
        UserEffectsDispatcher.BeforeParkForTest = () =>
        {
            if (woke >= 0) return;
            woke = at;
            current.Right = 120;
            UserEffectsDispatcher.OnPollingTick(Slot, true, false);
        };
        try
        {
            var now = Play(asBefore: false, sleeps: true, 140, (t, run) =>
            {
                current = run;
                at = t;
                if (t == 3) run.Show(0x204060);
            }, out _);
            Assert.True(woke > 0, "the timer never went to sleep");
            Assert.True(now[woke + 1].Length > 0, $"tick {woke + 1}, after the wake at {woke}, wrote nothing");
        }
        finally
        {
            UserEffectsDispatcher.BeforeParkForTest = null;
        }
    }

    /// <summary>With no tick left out the comparison would prove nothing, so
    /// the same scenario with the repeat switched off leaves none out.</summary>
    [Fact]
    public void TheOldPath_LeavesNoTickOut()
    {
        var before = Play(asBefore: true, 60, Scenario);
        Assert.All(before, b => Assert.NotEmpty(b));
    }
}
