using System.IO;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Flydigi;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>A macro's Trigger Rumble on a DualSense whose light stands still,
/// with no game that rumbles. Nothing but the rumble runs the effect writer
/// then, so the poll pass has to ask for it, as it does for a macro's rumble on
/// the motors and for the steering lock's trigger vibration. It did not, and the
/// triggers moved and stopped only when something else next ran the
/// writer.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class MacroTriggerRumbleWakeTests : IDisposable
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    const int Slot = 15, ReportLength = 48;
    static readonly Guid Pad = new("00000000-0000-0000-0000-0000000005d1");
    static readonly string Off = Convert.ToHexString(new byte[11]);
    static readonly string Full = Convert.ToHexString(Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock(255));

    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly bool[] created = SettingsManager.SlotCreated;
    readonly bool[] enabled = SettingsManager.SlotEnabled;
    readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
    readonly Func<int, Guid, (byte right, byte left)> rumble = UserEffectsDispatcher.SlotRumbleForDeviceProvider;
    readonly Func<int, Guid, (byte right, byte left)> triggerRumble = UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider;
    readonly Func<float> peak = UserEffectsDispatcher.AudioPeakProvider;
    readonly Func<int, float> resistance = UserEffectsDispatcher.SteeringAtResistanceProvider;
    readonly Func<int, float> vibration = UserEffectsDispatcher.SteeringTriggerVibProvider;
    readonly Func<int, MacroTriggerEffectState> macroEffects = UserEffectsDispatcher.MacroTriggerEffectsProvider;
    readonly Func<int, Guid> testTarget = UserEffectsDispatcher.TestRumbleTargetGuidProvider;
    readonly string dir = Path.Combine(Path.GetTempPath(), "PadForge-TriggerRumble-" + Guid.NewGuid().ToString("N"));

    readonly InputManager manager = new();
    /// <summary>The controllers the pad is on, the lowest first, whose writer
    /// serves the pad.</summary>
    int[] slots = [Slot];
    /// <summary>What the pad is. One with no path of its own writes to a
    /// file.</summary>
    (ushort Vendor, ushort Product, string Path) model = (0x054C, 0x0CE6, null);
    /// <summary>What the pad was told about each trigger, poll by poll: each
    /// block a report asked it to take.</summary>
    readonly List<(int Poll, string Block)> right = new(), left = new();
    /// <summary>After each poll: whether the pad's writer had the need, and
    /// whether its timer ran.</summary>
    readonly List<bool> needs = new(), runs = new();

    public MacroTriggerRumbleWakeTests()
    {
        AudioPassthroughService.Shutdown();
        foreach (string name in new[] { "_workerThread", "_btThread" })
            if (typeof(AudioPassthroughService).GetField(name, Static)!.GetValue(null) is Thread t && t.IsAlive)
                Assert.True(t.Join(5000));
        Directory.CreateDirectory(dir);
    }

    public void Dispose()
    {
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = configs;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = rumble;
        UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = triggerRumble;
        UserEffectsDispatcher.AudioPeakProvider = peak;
        UserEffectsDispatcher.SteeringAtResistanceProvider = resistance;
        UserEffectsDispatcher.SteeringTriggerVibProvider = vibration;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = macroEffects;
        UserEffectsDispatcher.TestRumbleTargetGuidProvider = testTarget;
        UserEffectsDispatcher.QueueInlineForTest = false;
        SettingsManager.UserDevices = devices;
        SettingsManager.UserSettings = settings;
        SettingsManager.SlotCreated = created;
        SettingsManager.SlotEnabled = enabled;
        ClearExternal();
        try { Directory.Delete(dir, true); } catch { }
    }

    static void ClearExternal()
    {
        var state = typeof(UserEffectsDispatcher).GetField("s_externalState", Static)!.GetValue(null)!;
        var gate = typeof(UserEffectsDispatcher).GetField("s_externalStateLock", Static)!.GetValue(null)!;
        lock (gate) state.GetType().GetMethod("Clear")!.Invoke(state, null);
    }

    /// <summary>The level a writer asks for, as InputService answers it: the
    /// macro's, through the engine's own trigger routing, and the highest of the
    /// controllers the pad is on.</summary>
    (byte right, byte left) TriggerRumble(int writer, Guid device)
    {
        ushort l = 0, r = 0;
        foreach (int slot in slots)
            manager.ApplyTriggerRoutingForSony(slot, device, null, manager.VibrationStates[slot],
                new Vibration(), new Vibration(), ref l, ref r);
        return ((byte)(r >> 8), (byte)(l >> 8));
    }

    /// <summary>Runs the poll thread's pass <paramref name="polls"/> times, each
    /// with a writer's tick after it while that writer's timer runs.</summary>
    void Play(int polls, Action<int> before)
    {
        ClearExternal();
        UserEffectsDispatcher.QueueInlineForTest = true;
        UserEffectsDispatcher.AudioPeakProvider = () => 0f;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => (0, 0);
        UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = TriggerRumble;
        UserEffectsDispatcher.SteeringAtResistanceProvider = _ => 0f;
        UserEffectsDispatcher.SteeringTriggerVibProvider = _ => 0f;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = _ => null;
        UserEffectsDispatcher.TestRumbleTargetGuidProvider = _ => Guid.Empty;

        string file = Path.Combine(dir, "USB-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, []);
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
        SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = Pad, VendorId = model.Vendor, ProdId = model.Product, IsOnline = true, IsEnabled = true,
            DevicePath = model.Path ?? file,
            Device = DispatchProxy.Create<ISdlInputDevice, ScreenColorSettleTests.ReadStub>(),
        });
        foreach (int slot in slots)
        {
            SettingsManager.SlotCreated[slot] = SettingsManager.SlotEnabled[slot] = true;
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = slot });
        }
        var perDevice = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = new() { LightbarMode = LightbarMode.Static } };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => perDevice;

        var pass = typeof(InputManager).GetMethod("UpdateInputStates", Instance)!;
        var tick = typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", Instance)!;
        var timer = typeof(UserEffectsDispatcher).GetField("_animTimer", Instance)!;
        var active = typeof(UserEffectsDispatcher).GetField("_animTickActive", Instance)!;
        var need = typeof(UserEffectsDispatcher).GetField("_slotNeedsRumbleTimer", Instance)!;
        using var dispatcher = Writer(slots[0]);
        using var higher = slots.Length > 1 ? Writer(slots[1]) : null;
        for (int p = 0; p < polls; p++)
        {
            before(p);
            pass.Invoke(manager, null);
            needs.Add((bool)need.GetValue(dispatcher)!);
            Tick(dispatcher);
            if (higher != null) Tick(higher);
            runs.Add((bool)active.GetValue(dispatcher)!);
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            stream.SetLength(0);
            Assert.Equal(0, bytes.Length % ReportLength);
            for (int at = 0; at < bytes.Length; at += ReportLength)
            {
                // Report 0x02: the flags, and after the lights' bytes the right
                // trigger's block and the left one's.
                Assert.Equal(0x02, bytes[at]);
                if ((bytes[at + 1] & 0x04) != 0) right.Add((p, Convert.ToHexString(bytes, at + 11, 11)));
                if ((bytes[at + 1] & 0x08) != 0) left.Add((p, Convert.ToHexString(bytes, at + 22, 11)));
            }
        }

        UserEffectsDispatcher Writer(int slot)
            => new(slot, new DeviceSlotConfig { LightbarMode = LightbarMode.Static }, startTimer: false);

        // A demand starts the real timer. The test runs the ticks.
        void Tick(UserEffectsDispatcher writer)
        {
            Hold(writer);
            if ((bool)active.GetValue(writer)!) tick.Invoke(writer, [null]);
            Hold(writer);
        }

        void Hold(UserEffectsDispatcher writer)
            => (timer.GetValue(writer) as Timer)?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Each rumble a macro or the steering lock holds on a slot is a
    /// need of the poll pass while it lasts, and none after it.</summary>
    [Theory]
    [InlineData(nameof(InputManager.MacroRumbleOverrides))]
    [InlineData(nameof(InputManager.MacroTriggerRumbleOverrides))]
    [InlineData(nameof(InputManager.SteeringTrigVibOverrides))]
    public void AHeldRumble_IsANeedOfThePollPass_WhileItLasts(string overrides)
    {
        var held = ((MacroRumbleOverride[])typeof(InputManager).GetProperty(overrides)!.GetValue(manager)!)[Slot];
        Play(4, p =>
        {
            if (p == 1) held.FireSticky(100, 100);
            if (p == 3) held.Clear();
        });
        Assert.Equal(new[] { false, true, true, false }, needs);
    }

    /// <summary>The triggers vibrate from the poll that finds the rumble. The
    /// poll that finds it over takes the strength away, whether a step stopped
    /// it or its own time ran out, and after the tenth of a second a vibration is
    /// kept for, the triggers are let go and the writer stops.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMacrosTriggerRumble_RunsTheWriter_AndSoDoesItsEnd(bool timed)
    {
        var held = manager.MacroTriggerRumbleOverrides[Slot];
        Play(16, p =>
        {
            if (p == 5)
            {
                if (timed) held.FireReactive(100, 100, 600_000, 0);
                else held.FireSticky(100, 100);
            }
            if (p == 8)
            {
                if (timed) typeof(MacroRumbleOverride).GetField("_expiresAtUtc", Instance)!.SetValue(held, DateTime.UtcNow);
                else held.Clear();
            }
            if (p == 10) TheVibrationsTimeIsOver();
        });
        Assert.DoesNotContain(true, runs.Take(5));
        Assert.Contains(right, w => w == (5, Full));
        Assert.Contains(right, w => w == (7, Full));
        Assert.Contains(right, w => w.Poll == 8);
        Assert.DoesNotContain(right, w => w.Poll >= 8 && w.Block == Full);
        Assert.Equal(Off, right[^1].Block);
        Assert.Single(right, w => w.Block == Off);
        Assert.Equal(right, left);
        Assert.False(runs[^1], "the writer runs on");
    }

    /// <summary>A pad on two controllers has one writer, the lower one's, and it
    /// gives the triggers the rumble of both. What a macro of the higher one holds
    /// is that writer's need as well, on a Flydigi Apex as on a DualSense. An Apex
    /// took it only when something else ran the lower one's writer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHigherControllersTriggerRumble_RunsTheWriterOfASharedPad(bool apex)
    {
        slots = [Slot - 1, Slot];
        var held = manager.MacroTriggerRumbleOverrides[Slot];
        var shown = new List<FlydigiTriggerCommand?>();
        var opener = FlydigiApexSession.Opener;
        FlydigiApexSession session = null;
        try
        {
            if (apex)
            {
                model = (FlydigiApexProtocol.NewVendorId, FlydigiApexProtocol.Apex5ProductId, "test://apex5");
                FlydigiApexSession.Opener = FlydigiAuditFixTests.Apex5Pad().Open;
                session = FlydigiApexSession.Open(model.Path, FlydigiApexModel.Apex5);
                FlydigiApexService.AddForTest(Pad, model.Path, session);
            }
            Play(4, p =>
            {
                if (apex) shown.Add(SteeringCueReleaseTests.Shown(session));
                if (p == 1) held.FireSticky(100, 100);
                if (p == 3) held.Clear();
            });
        }
        finally
        {
            FlydigiApexSession.Opener = opener;
            FlydigiApexService.ForgetAllForTest();
            session?.Dispose();
        }
        Assert.Equal(new[] { false, true, true, false }, needs);
        if (apex) Assert.NotEqual(shown[1], shown[2]);
        else Assert.Contains(right, w => w == (1, Full));
    }

    /// <summary>The tenth of a second after the last level above zero is
    /// over.</summary>
    static void TheVibrationsTimeIsOver()
    {
        var running = ((System.Collections.Concurrent.ConcurrentDictionary<int, UserEffectsDispatcher>)
            typeof(UserEffectsDispatcher).GetField("_instances", Static)!.GetValue(null)!)[Slot];
        foreach (string side in new[] { "_impulseLastNonZeroTickRight", "_impulseLastNonZeroTickLeft" })
        {
            var last = (Dictionary<Guid, long>)typeof(UserEffectsDispatcher).GetField(side, Instance)!.GetValue(running)!;
            foreach (var pad in last.Keys.ToArray()) last[pad] = 0;
        }
    }
}
