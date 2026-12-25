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
    readonly Func<int, float> steering = UserEffectsDispatcher.SteeringAtResistanceProvider;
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
        UserEffectsDispatcher.SteeringAtResistanceProvider = steering;
        UserEffectsDispatcher.QueueInlineForTest = false;
        AudioMuteService.ReadSeam = null;
        AudioMuteService.ClockSeam = null;
        AudioMuteService.ResetForTest();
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

    /// <summary>A pad the poll thread reads at rest.</summary>
    public class ReadStub : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == "GetCurrentState") return new CustomInputState();
            if (method.ReturnType == typeof(void)) return null;
            return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    /// <summary>The poll thread's pass runs before every tick, on a pad it
    /// reads.</summary>
    static void Polls(Run run)
    {
        run.Manager = new InputManager();
        run.Device.Device = DispatchProxy.Create<ISdlInputDevice, ReadStub>();
    }

    /// <summary>As <see cref="Polls"/>, with the steering resistance's
    /// hold on the scenario's clock, where the ticks are 33 ms apart as the
    /// timer runs them. On the wall clock the test's ticks come about 1 ms
    /// apart, and the 100 ms hold would cover a hundred of them.</summary>
    static void PollsOnTheScenarioClock(Run run)
    {
        Polls(run);
        run.Manager.SteeringResistanceClockForTest = () => run.Now;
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
        /// <summary>The poll thread's pass, run before every tick when set,
        /// with its steering lock feedback.</summary>
        public InputManager Manager;
        /// <summary>The pad is on Bluetooth, set by a setup.</summary>
        public bool Bluetooth;
        /// <summary>Whether the followed microphone is muted, and whether it
        /// is gone, which no read answers.</summary>
        public bool Muted, Gone;
        public float Steer
        {
            set => Manager.SteeringAtResistance[Slot] = value;
        }
        public void Show(int rgb)
        {
            Grabber.Say(ScreenGrabResult.Frame, Solid(rgb));
            Worker.Step();
        }
        public void Poll() => typeof(InputManager).GetMethod("UpdateInputStates", Instance)!.Invoke(Manager, null);
    }

    /// <summary>Runs <paramref name="ticks"/> ticks 33 ms apart and returns the
    /// report each tick's window wrote, or an empty array for none.</summary>
    List<byte[]> Play(bool asBefore, int ticks, Action<int, Run> before) => Play(asBefore, false, ticks, before, out _);

    /// <summary>With <paramref name="sleeps"/>, a tick runs only while the
    /// writer's timer is awake, as the timer would run it, and
    /// <paramref name="ran"/> counts the ticks that ran.</summary>
    List<byte[]> Play(bool asBefore, bool sleeps, int ticks, Action<int, Run> before, out int ran,
        Action<Run> setup = null)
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
        UserEffectsDispatcher.SteeringAtResistanceProvider = slot => run.Manager?.SteeringAtResistance[slot] ?? 0f;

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
        setup?.Invoke(run);
        if (run.Bluetooth)
        {
            file = Path.Combine(dir, "BTHENUM-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllBytes(file, []);
            run.Device.DevicePath = file;
        }
        var perDevice = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = run.Config };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => perDevice;
        // The anchor is the slot's selected config, a different object, so a
        // change to the pad's own config reaches no config handler.
        var anchor = new DeviceSlotConfig { LightbarMode = run.Config.LightbarMode, ScreenColorDisplay = Display };
        var tick = typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", Instance)!;
        var written = new List<byte[]>();
        using (run.Dispatcher = new UserEffectsDispatcher(Slot, anchor, startTimer: false))
        {
            for (int t = 0; t < ticks; t++)
            {
                run.Now = 5000 + 33L * t;
                before(t, run);
                if (run.Manager != null) run.Poll();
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

    /// <summary>A game's color that another device of the slot keeps for an
    /// hour holds no settled Screen Color awake (#629). Fifteen seconds after
    /// the game's last output the writer sleeps, with the color still on
    /// record, and while the game writes it runs.</summary>
    [Theory]
    [InlineData(16_000L, true)]
    [InlineData(0L, false)]
    public void AGamesHeldColor_LetsASettledScreenColorSleepOnceTheGameIsSilent(long silence, bool sleeps)
    {
        var parked = typeof(UserEffectsDispatcher).GetField("_parked", Instance)!;
        bool sleptBefore = false, sleepsAfter = false, held = false;
        Play(asBefore: false, sleeps: true, 160, (t, run) =>
        {
            switch (t)
            {
                case 0:
                    var both = new Dictionary<Guid, DeviceSlotConfig>
                    {
                        [Pad] = run.Config,
                        [new Guid("00000000-0000-0000-0000-0000000005c2")] = new() { GameColorHoldSeconds = 3600 },
                    };
                    UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => both;
                    break;
                case 3: run.Show(0x204060); break;
                case 120:
                    sleptBefore = (bool)parked.GetValue(run.Dispatcher)!;
                    var payload = new byte[47];
                    payload[1] = 0x04;
                    payload[46] = 7;
                    UserEffectsDispatcher.NotifyExternalSubsystems(Slot, payload,
                        new GameFrame(GameOutput.TheGame, false, Environment.TickCount64 - silence));
                    break;
                case 159:
                    sleepsAfter = (bool)parked.GetValue(run.Dispatcher)!;
                    held = UserEffectsDispatcher.PeekExternalOverrides(Slot).LastLightbarRgb != null;
                    break;
            }
        }, out _);
        Assert.True(sleptBefore, "the writer slept before the game wrote");
        Assert.True(held, "the color is still on record");
        Assert.Equal(sleeps, sleepsAfter);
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

    /// <summary>Whether <paramref name="report"/> holds <paramref name="block"/>
    /// anywhere.</summary>
    static bool Holds(byte[] report, byte[] block)
    {
        for (int i = 0; i + block.Length <= report.Length; i++)
            if (report.AsSpan(i, block.Length).SequenceEqual(block)) return true;
        return false;
    }

    void SteeringScenario(int t, Run run)
    {
        switch (t)
        {
            case 3: run.Show(0x204060); break;
            case 120: run.Steer = 0.5f; break;
            case 130: run.Steer = 0.8f; break;
            case 160: run.Steer = 0f; break;
        }
    }

    /// <summary>The steering lock's trigger resistance reaches a DualSense
    /// whose Screen Color has settled and whose timer sleeps, at the tick every
    /// tick before would have written it, and so does its release.</summary>
    [Fact]
    public void ASteeringResistance_ReachesASettledScreenColor_AtTheTickItWouldHave()
    {
        var before = Play(asBefore: true, false, 260, SteeringScenario, out _, PollsOnTheScenarioClock);
        var now = Play(asBefore: false, sleeps: true, 260, SteeringScenario, out int ran, PollsOnTheScenarioClock);
        int repeats = Compare(before, now);
        Assert.True(repeats > 40, $"only {repeats} ticks were left out");
        Assert.True(Holds(before[120], Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock(127)), "the old path wrote no resistance");
        foreach (int change in new[] { 120, 130, 160 })
            Assert.True(now[change].Length > 0, $"tick {change} wrote nothing");
        Assert.False(Holds(now[160], Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock(127)), "the release kept the resistance");
        // Ticks 0 to 61 run before the color settles and the timer sleeps.
        // Each of the three moves runs five: its own tick, the three inside
        // the 100 ms hold, and the tick after it, which repeats the settled
        // pass, the held force's included, and sleeps.
        Assert.Equal(62 + 3 * 5, ran);
    }

    /// <summary>A resistance under one step of its force byte writes a block
    /// of force 0, which differs from no block, so its start and its end
    /// each wake a settled Screen Color's sleeping timer and write at their
    /// own tick.</summary>
    [Fact]
    public void ASteeringResistanceUnderOneStep_WakesASettledScreenColor_AsItStartsAndEnds()
    {
        void Scenario(int t, Run run)
        {
            switch (t)
            {
                case 3: run.Show(0x204060); break;
                case 120: run.Steer = 0.002f; break;
                case 140: run.Steer = 0f; break;
            }
        }
        var before = Play(asBefore: true, false, 180, Scenario, out _, PollsOnTheScenarioClock);
        var now = Play(asBefore: false, sleeps: true, 180, Scenario, out int ran, PollsOnTheScenarioClock);
        Compare(before, now);
        Assert.True(Holds(before[120], Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock(0)), "the old path wrote no block of force 0");
        Assert.True(now[120].Length > 0, "tick 120 wrote nothing");
        Assert.True(now[140].Length > 0, "tick 140 wrote nothing");
        Assert.False(Holds(now[140], Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock(0)), "the release kept the block");
        Assert.Equal(62 + 2 * 5, ran);
    }

    /// <summary>On a slot whose lighting keeps no timer, the resistance reaches
    /// the triggers at the next tick, its release follows, and once the force
    /// holds still the timer stops again.</summary>
    [Fact]
    public void ASteeringResistance_ReachesAPadWithNoOtherTimer_AndTheTimerStopsWhenItHoldsStill()
    {
        var block = Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock(127);
        var active = typeof(UserEffectsDispatcher).GetField("_animTickActive", Instance)!;
        bool runsWhileMoving = false, stopped = false;
        UserEffectsDispatcher.QueueInlineForTest = true;
        var now = Play(asBefore: false, sleeps: true, 40, (t, run) =>
        {
            // The pad's first pass, as a device's arrival runs it.
            if (t == 1) UserEffectsDispatcher.TryApplyOnce(Slot);
            if (t == 10) run.Steer = 0.5f;
            if (t == 20) run.Steer = 0f;
            if (t == 21) runsWhileMoving = (bool)active.GetValue(run.Dispatcher)!;
            if (t == 30)
            {
                Thread.Sleep(InputManager.SteeringResistanceHoldMs + 50);
                run.Poll();
                stopped = !(bool)active.GetValue(run.Dispatcher)!;
            }
        }, out _, run =>
        {
            run.Config.LightbarMode = LightbarMode.PlayerNumber;
            Polls(run);
        });
        Assert.True(now[1].Length > 0, "the first pass wrote nothing");
        Assert.False(Holds(now[1], block), "the first pass held a resistance");
        Assert.True(Holds(now[10], block), "tick 10 wrote no resistance");
        Assert.True(now[20].Length > 0 && !Holds(now[20], block), "tick 20 did not release the resistance");
        // The pad keeps the last block it was sent, so the release is an Off
        // block to each trigger, sent once.
        Assert.Equal(0x0C, now[20][1] & 0x0C);
        Assert.All(now[20][11..33], b => Assert.Equal(0, b));
        for (int t = 21; t < now.Count; t++)
            Assert.True(now[t].Length == 0 || (now[t][1] & 0x0C) == 0, $"tick {t} wrote the triggers again");
        Assert.True(runsWhileMoving, "the timer was not running while the force moved");
        Assert.True(stopped, "the timer kept running with the force still");
        Assert.True(now[35].Length == 0, "a tick wrote with nothing owed");
    }

    /// <summary>A pad two slots share follows the lower slot. When that slot
    /// is turned off, the Screen Color slot, asleep while the other wrote the
    /// pad, wakes and writes it at its next tick.</summary>
    [Fact]
    public void ASharedPadsOwnerTurnedOff_WakesTheSleepingScreenColorSlot_ToTakeThePad()
    {
        const int Owner = Slot - 1;
        ScreenColorSource.ResetForTest();
        var grabber = new ScriptedGrabber();
        ScreenColorSource.GrabberSeam = _ => grabber;
        ScreenColorSource.StartSeam = _ => { };
        UserEffectsDispatcher.WakeArmsNoTimerForTest = true;
        UserEffectsDispatcher.AudioPeakProvider = () => 0f;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => ((byte)0, (byte)0);
        string file = Path.Combine(dir, "USB-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, []);
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.SlotCreated = new bool[16];
        SettingsManager.SlotEnabled = new bool[16];
        SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
        SettingsManager.SlotCreated[Owner] = SettingsManager.SlotEnabled[Owner] = true;
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = Pad, VendorId = 0x054C, ProdId = 0x0CE6, IsOnline = true, IsEnabled = true, DevicePath = file,
        });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Owner });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Slot });
        var ownerCfg = new DeviceSlotConfig { LightbarMode = LightbarMode.Static, LightbarRed = 200 };
        var screenCfg = new DeviceSlotConfig { LightbarMode = LightbarMode.ScreenColor, ScreenColorDisplay = Display };
        var ownerSet = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = ownerCfg };
        var screenSet = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = screenCfg };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = slot => slot == Owner ? ownerSet : screenSet;
        byte[] Take()
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            stream.SetLength(0);
            return bytes;
        }
        var tick = typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", Instance)!;
        var parked = typeof(UserEffectsDispatcher).GetField("_parked", Instance)!;
        var owner = new UserEffectsDispatcher(Owner, ownerCfg, startTimer: false);
        using var screen = new UserEffectsDispatcher(Slot, screenCfg, startTimer: false);
        try
        {
            owner.ApplyOnce();
            Assert.NotEmpty(Take());
            for (int t = 0; t < 10 && !(bool)parked.GetValue(screen)!; t++) tick.Invoke(screen, [null]);
            Assert.True((bool)parked.GetValue(screen)!, "the Screen Color slot never slept");
            Assert.Empty(Take());

            owner.Dispose();
            Assert.False((bool)parked.GetValue(screen)!, "the Screen Color slot slept on");
            tick.Invoke(screen, [null]);
            Assert.NotEmpty(Take());
        }
        finally
        {
            owner.Dispose();
        }
    }

    /// <summary>A pad two slots share follows the lower slot. When that slot
    /// is turned off, a sharing slot whose lighting keeps no timer writes the
    /// pad at once, where it used to keep the other slot's last color.</summary>
    [Theory]
    [InlineData(LightbarMode.Static)]
    [InlineData(LightbarMode.PlayerNumber)]
    public void ASharedPadsOwnerTurnedOff_HandsThePadToASlotWithNoTimer(LightbarMode mode)
    {
        const int Owner = Slot - 1;
        UserEffectsDispatcher.QueueInlineForTest = true;
        UserEffectsDispatcher.AudioPeakProvider = () => 0f;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => ((byte)0, (byte)0);
        string file = Path.Combine(dir, "USB-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, []);
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.SlotCreated = new bool[16];
        SettingsManager.SlotEnabled = new bool[16];
        SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
        SettingsManager.SlotCreated[Owner] = SettingsManager.SlotEnabled[Owner] = true;
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = Pad, VendorId = 0x054C, ProdId = 0x0CE6, IsOnline = true, IsEnabled = true, DevicePath = file,
        });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Owner });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Slot });
        var ownerCfg = new DeviceSlotConfig { LightbarMode = LightbarMode.Static, LightbarRed = 200 };
        var otherCfg = new DeviceSlotConfig { LightbarMode = mode, LightbarBlue = 200 };
        var ownerSet = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = ownerCfg };
        var otherSet = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = otherCfg };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = slot => slot == Owner ? ownerSet : otherSet;
        byte[] Take()
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            stream.SetLength(0);
            return bytes;
        }
        var owner = new UserEffectsDispatcher(Owner, ownerCfg, startTimer: false);
        using var other = new UserEffectsDispatcher(Slot, otherCfg, startTimer: false);
        try
        {
            owner.ApplyOnce();
            byte[] owned = Take();
            Assert.NotEmpty(owned);
            other.ApplyOnce();
            Assert.Empty(Take());

            owner.Dispose();
            byte[] taken = Take();
            Assert.NotEmpty(taken);
            Assert.False(taken.SequenceEqual(owned), "the pad kept the turned-off slot's report");
        }
        finally
        {
            owner.Dispose();
        }
    }

    /// <summary>A slot with no Screen Color keeps no record of a settled pass,
    /// since only a Screen Color tick repeats one, and a Screen Color slot
    /// does.</summary>
    [Theory]
    [InlineData(LightbarMode.Static, false)]
    [InlineData(LightbarMode.Rainbow, false)]
    [InlineData(LightbarMode.ScreenColor, true)]
    public void OnlyAScreenColorSlot_KeepsASettledRecord(LightbarMode mode, bool kept)
    {
        var settled = typeof(UserEffectsDispatcher).GetField("_settled", Instance)!;
        object record = "unread";
        // Past the claimed pad's 60-frame audio burst, whose passes settle
        // nothing.
        Play(asBefore: false, false, 80, (t, run) =>
        {
            if (t > 0 && t < 79) UserEffectsDispatcher.TryApplyOnce(Slot);
            if (t == 79) record = settled.GetValue(run.Dispatcher);
        }, out _, run => run.Config.LightbarMode = mode);
        Assert.Equal(kept, record != null);
    }

    /// <summary>A tick whose color moves runs its pass and no more: the new
    /// picture's color is picked once, and the pad's battery, which the
    /// repeat's pad checks read, is read once, by the pass. So is a tick of
    /// the fade that follows.</summary>
    [Fact]
    public void AMovingColor_PicksItOnce_AndReadsThePadOnce_PerTick()
    {
        int batteryReads = 0;
        long picksAt = 0, picks = -1, fadePicks = -1;
        int readsAt = 0, reads = -1, fadeReads = -1;
        var battery = UserEffectsDispatcher.SlotBatteryPercentProvider;
        UserEffectsDispatcher.SlotBatteryPercentProvider = (_, _) => { Interlocked.Increment(ref batteryReads); return 100; };
        try
        {
            var now = Play(asBefore: false, false, 104, (t, run) =>
            {
                if (t == 3) run.Show(0x204060);
                if (t == 100)
                {
                    run.Show(0xC08020);
                    picksAt = ScreenColorSource.PicksForTest;
                    readsAt = batteryReads;
                }
                if (t == 101)
                {
                    picks = ScreenColorSource.PicksForTest - picksAt;
                    reads = batteryReads - readsAt;
                    picksAt = ScreenColorSource.PicksForTest;
                    readsAt = batteryReads;
                }
                if (t == 102)
                {
                    fadePicks = ScreenColorSource.PicksForTest - picksAt;
                    fadeReads = batteryReads - readsAt;
                }
            }, out _);
            Assert.True(now[99].Length == 0, "the color had not settled before the change");
            Assert.True(now[100].Length > 0 && now[101].Length > 0, "the change wrote nothing");
            Assert.Equal(1, picks);
            Assert.Equal(1, reads);
            Assert.Equal(0, fadePicks);
            Assert.Equal(1, fadeReads);
        }
        finally
        {
            UserEffectsDispatcher.SlotBatteryPercentProvider = battery;
        }
    }

    /// <summary>A Bluetooth DualSense's passes stay unsettled for 15 s after
    /// its connect, so a lightbar color SDL writes late in that time lasts one
    /// tick, as before the repeat, and the repeat starts after it.</summary>
    [Fact]
    public void ABluetoothDualSense_RepeatsNothing_UntilSdlsLateWriteIsPast()
    {
        var settled = typeof(UserEffectsDispatcher).GetField("_settled", Instance)!;
        object record = "unread";
        Action<int, Run> show = (t, run) =>
        {
            if (t == 3) run.Show(0x204060);
            // No pass inside the time keeps a record a tick could repeat.
            if (t == 200) record = settled.GetValue(run.Dispatcher);
        };
        Action<Run> bluetooth = run => run.Bluetooth = true;
        // A Bluetooth report counts its writes, so the two paths' reports
        // differ in that byte, and only the ticks are compared.
        var now = Play(asBefore: false, false, 520, show, out _, bluetooth);
        // The last of InputService's re-apply passes after a device arrives.
        int window = 15000 / 33;
        for (int t = 0; t < window; t++)
            Assert.True(now[t].Length > 0, $"tick {t} wrote nothing inside the late write's time");
        Assert.Null(record);
        int repeats = now.Skip(window).Count(b => b.Length == 0);
        Assert.True(repeats > 40, $"only {repeats} ticks were left out after it");
    }

    /// <summary>On a slot whose only pad is a DualShock 4, whose triggers
    /// take no resistance, a moving steering force starts no timer and writes
    /// nothing.</summary>
    [Fact]
    public void ASteeringResistance_NoPadOnTheSlotShows_StartsNoTimer()
    {
        var active = typeof(UserEffectsDispatcher).GetField("_animTickActive", Instance)!;
        bool ranWhileMoving = false;
        var now = Play(asBefore: false, sleeps: true, 30, (t, run) =>
        {
            if (t == 1) UserEffectsDispatcher.TryApplyOnce(Slot);
            if (t >= 10 && t < 20) run.Steer = 0.05f * (t - 9);
            if (t == 20) run.Steer = 0f;
            if (t > 10 && t <= 21) ranWhileMoving |= (bool)active.GetValue(run.Dispatcher)!;
        }, out _, run =>
        {
            run.Config.LightbarMode = LightbarMode.PlayerNumber;
            run.Device.ProdId = 0x09CC;
            Polls(run);
        });
        Assert.True(now[1].Length > 0, "the first pass wrote nothing");
        Assert.False(ranWhileMoving, "the timer ran for a force no pad shows");
        for (int t = 2; t < 30; t++) Assert.True(now[t].Length == 0, $"tick {t} wrote with nothing owed");
    }

    const string Mic = "pf-test-mic";

    /// <summary>The pad's mic light follows a microphone the test mutes, read
    /// through the service's seam on the scenario's clock.</summary>
    static void FollowsMute(Run run)
    {
        run.Config.MicLedMode = MicLedMode.FollowDeviceMute;
        run.Config.MicLedFollowDeviceId = Mic;
        AudioMuteService.ResetForTest();
        AudioMuteService.ReadSeam = _ => run.Gone ? null : run.Muted;
        AudioMuteService.ClockSeam = () => run.Now;
    }

    /// <summary>The mute, the microphone gone while muted and back unmuted,
    /// more than 30 s, 909 ticks, after a settled Screen Color's last pass
    /// read the mute, past the time an unread endpoint stayed polled.</summary>
    const int MuteAt = 1150, GoneAt = 1165, UnmuteAt = 1180, MuteTicks = 1200;

    /// <summary>The service's 4 Hz poll, and the mute, the loss and the
    /// return unmuted.</summary>
    static void MuteScenario(int t, Run run)
    {
        if (t == 3 && run.Config.LightbarMode == LightbarMode.ScreenColor) run.Show(0x204060);
        if (t == 1 && run.Config.LightbarMode != LightbarMode.ScreenColor) UserEffectsDispatcher.TryApplyOnce(Slot);
        if (t == MuteAt) run.Muted = true;
        if (t == GoneAt) run.Gone = true;
        if (t == UnmuteAt) run.Gone = run.Muted = false;
        if (t % 8 == 0 || t == MuteAt || t == GoneAt || t == UnmuteAt) AudioMuteService.PollForTest();
    }

    /// <summary>Each window's last report, or none. A window can hold two:
    /// a pass the mute change ran, then the tick's.</summary>
    static List<byte[]> Last(List<byte[]> windows, int length)
        => windows.Select(w => w.Length == 0 ? w : w[^length..]).ToList();

    /// <summary>A mute or unmute of the followed microphone reaches the mic
    /// light of a pad whose Screen Color settled and whose timer sleeps, at
    /// the tick every tick before would have written it, long after the last
    /// read of the mute.</summary>
    [Fact]
    public void AMuteChange_ReachesASettledScreenColor_AtTheTickItWouldHave()
    {
        UserEffectsDispatcher.QueueInlineForTest = true;
        var before = Play(asBefore: true, false, MuteTicks, MuteScenario, out _, FollowsMute);
        var now = Play(asBefore: false, sleeps: true, MuteTicks, MuteScenario, out int ran, FollowsMute);
        int length = before.Where(b => b.Length > 0).Min(b => b.Length);
        var was = Last(before, length);
        int repeats = Compare(was, Last(now, length));
        Assert.False(was[MuteAt - 1].SequenceEqual(was[MuteAt]), "the old path's report did not change with the mute");
        Assert.False(was[GoneAt - 1].SequenceEqual(was[GoneAt]), "the old path's report did not change with the loss");
        foreach (int change in new[] { MuteAt, GoneAt, UnmuteAt })
            Assert.True(now[change].Length > 0, $"tick {change} wrote nothing");
        Assert.True(repeats > 1000, $"only {repeats} ticks were left out");
        Assert.True(ran < 300, $"{ran} of {MuteTicks} ticks ran");
    }

    /// <summary>On a slot whose lighting keeps no timer, a mute and an unmute
    /// each write the pad once, and nothing else does.</summary>
    [Fact]
    public void AMuteChange_ReachesAPadWithNoTimer_AndNothingElseWrites()
    {
        UserEffectsDispatcher.QueueInlineForTest = true;
        var now = Play(asBefore: false, sleeps: true, MuteTicks, MuteScenario, out _, run =>
        {
            FollowsMute(run);
            run.Config.LightbarMode = LightbarMode.PlayerNumber;
        });
        Assert.True(now[1].Length > 0, "the first pass wrote nothing");
        Assert.True(now[MuteAt].Length > 0 && !now[MuteAt].SequenceEqual(now[1]), "the mute did not reach the pad");
        Assert.True(now[GoneAt].Length > 0 && !now[GoneAt].SequenceEqual(now[MuteAt]), "the loss did not reach the pad");
        Assert.True(now[UnmuteAt].Length > 0, "the return did not reach the pad");
        for (int t = 2; t < MuteTicks; t++)
            if (t != MuteAt && t != GoneAt && t != UnmuteAt) Assert.True(now[t].Length == 0, $"tick {t} wrote with nothing owed");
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
