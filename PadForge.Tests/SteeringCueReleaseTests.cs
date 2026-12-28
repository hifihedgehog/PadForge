using System.IO;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Flydigi;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>The steering lock's two trigger cues on a DualSense whose own
/// trigger modes are off: the resistance that rises toward the lock, and the
/// vibration as it is reached. The pad keeps the last trigger block it was sent,
/// so a cue that ends owes each trigger one Off block, and after it the triggers
/// are left alone. A game's effect, a macro's and a trigger's own mode that are
/// there by then are written in its place.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class SteeringCueReleaseTests : IDisposable
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    const int Slot = 15, ReportLength = 48;
    static readonly Guid Pad = new("00000000-0000-0000-0000-0000000005c2");
    static readonly Guid Other = new("00000000-0000-0000-0000-0000000005c3");
    static readonly string Off = Convert.ToHexString(new byte[11]);

    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly bool[] created = SettingsManager.SlotCreated;
    readonly bool[] enabled = SettingsManager.SlotEnabled;
    readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
    readonly Func<int, Guid, (byte right, byte left)> rumble = UserEffectsDispatcher.SlotRumbleForDeviceProvider;
    readonly Func<int, Guid, (byte right, byte left)> impulseProvider = UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider;
    readonly Func<float> peak = UserEffectsDispatcher.AudioPeakProvider;
    readonly Func<int, float> resistanceProvider = UserEffectsDispatcher.SteeringAtResistanceProvider;
    readonly Func<int, float> vibrationProvider = UserEffectsDispatcher.SteeringTriggerVibProvider;
    readonly Func<int, MacroTriggerEffectState> macroProvider = UserEffectsDispatcher.MacroTriggerEffectsProvider;
    readonly Func<int, Guid> testTargetProvider = UserEffectsDispatcher.TestRumbleTargetGuidProvider;
    readonly string dir = Path.Combine(Path.GetTempPath(), "PadForge-Cue-" + Guid.NewGuid().ToString("N"));

    readonly DeviceSlotConfig config = new() { LightbarMode = LightbarMode.Rainbow };
    readonly MacroTriggerEffectState macro = new(Slot);
    float resistance, vibration;
    byte triggerRumble;
    Guid testTarget;
    /// <summary>Whether the writer still ran after the last tick.</summary>
    bool runsOn;
    (ushort Vendor, ushort Product) model = (0x054C, 0x0CE6);

    public SteeringCueReleaseTests()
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
        UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = impulseProvider;
        UserEffectsDispatcher.AudioPeakProvider = peak;
        UserEffectsDispatcher.SteeringAtResistanceProvider = resistanceProvider;
        UserEffectsDispatcher.SteeringTriggerVibProvider = vibrationProvider;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = macroProvider;
        UserEffectsDispatcher.TestRumbleTargetGuidProvider = testTargetProvider;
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

    /// <summary>What the pad was told about each trigger, tick by tick: each
    /// block a report asked it to take. A report that leaves the trigger alone
    /// is not in it, and neither is tick 0, where a writer that finds the pad
    /// puts every part of it to PadForge's own value once.</summary>
    sealed class Told
    {
        public readonly List<(int Tick, string Block)> Right = new(), Left = new();
        public int Reports;
    }

    /// <summary>Runs the writer's ticks and keeps what each report says to the
    /// triggers. A writer whose timer stopped runs no tick.</summary>
    Told Play(int ticks, Action<int> before)
    {
        ClearExternal();
        UserEffectsDispatcher.QueueInlineForTest = true;
        UserEffectsDispatcher.AudioPeakProvider = () => 0f;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => (0, 0);
        UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = (slot, _) => slot == Slot ? (triggerRumble, triggerRumble) : ((byte)0, (byte)0);
        UserEffectsDispatcher.SteeringAtResistanceProvider = slot => slot == Slot ? resistance : 0f;
        UserEffectsDispatcher.SteeringTriggerVibProvider = slot => slot == Slot ? vibration : 0f;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = slot => slot == Slot ? macro : null;
        UserEffectsDispatcher.TestRumbleTargetGuidProvider = slot => slot == Slot ? testTarget : Guid.Empty;

        string file = Path.Combine(dir, "USB-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, []);
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
        SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
        SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = Pad, VendorId = model.Vendor, ProdId = model.Product, IsOnline = true, IsEnabled = true, DevicePath = file,
        });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Slot });
        var perDevice = new Dictionary<Guid, DeviceSlotConfig> { [Pad] = config };
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => perDevice;

        var tick = typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", Instance)!;
        var timer = typeof(UserEffectsDispatcher).GetField("_animTimer", Instance)!;
        var active = typeof(UserEffectsDispatcher).GetField("_animTickActive", Instance)!;
        var told = new Told();
        var anchor = new DeviceSlotConfig { LightbarMode = config.LightbarMode };
        using var dispatcher = new UserEffectsDispatcher(Slot, anchor, startTimer: false);
        bool still = config.LightbarMode == LightbarMode.Static;
        // A demand starts the real timer. The test runs the ticks.
        void Hold() => (timer.GetValue(dispatcher) as Timer)?.Change(Timeout.Infinite, Timeout.Infinite);
        for (int t = 0; t < ticks; t++)
        {
            before(t);
            Hold();
            if (!still || (bool)active.GetValue(dispatcher)!) tick.Invoke(dispatcher, [null]);
            Hold();
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            stream.SetLength(0);
            Assert.Equal(0, bytes.Length % ReportLength);
            for (int at = 0; at < bytes.Length; at += ReportLength)
            {
                told.Reports++;
                // Report 0x02: the flags, and after the lights' bytes the
                // right trigger's block and the left one's.
                Assert.Equal(0x02, bytes[at]);
                if (t > 0 && (bytes[at + 1] & 0x04) != 0) told.Right.Add((t, Convert.ToHexString(bytes, at + 11, 11)));
                if (t > 0 && (bytes[at + 1] & 0x08) != 0) told.Left.Add((t, Convert.ToHexString(bytes, at + 22, 11)));
            }
        }
        runsOn = (bool)active.GetValue(dispatcher)!;
        return told;
    }

    static string Resists(float force) => Convert.ToHexString(Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock((byte)(force * 255f)));
    static string Vibrates(float strength) => Convert.ToHexString(Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock((byte)(strength * 255f)));

    /// <summary>To the lock and slowly back, and to the lock and away from it
    /// at once: the last block is Off, sent once.</summary>
    [Theory]
    [InlineData(new[] { 0.2f, 0.9f, 0.5f, 0.1f })]
    [InlineData(new[] { 0.9f })]
    [InlineData(new[] { 0.002f })]
    public void TheResistance_EndsWithOneOffBlock(float[] forces)
    {
        var told = Play(30, t => resistance = t >= 5 && t - 5 < forces.Length ? forces[t - 5] : 0f);
        Assert.True(told.Reports >= 30, "The writer sent " + told.Reports + " reports.");
        var expected = forces.Select((force, i) => (5 + i, Resists(force))).Append((5 + forces.Length, Off)).ToList();
        Assert.Equal(expected, told.Right);
        Assert.Equal(expected, told.Left);
    }

    [Fact]
    public void TheVibration_EndsWithOneOffBlock()
    {
        float[] strengths = { 1f, 1f, 0.5f, 0.05f };
        var told = Play(30, t => vibration = t >= 5 && t - 5 < strengths.Length ? strengths[t - 5] : 0f);
        var expected = strengths.Select((strength, i) => (5 + i, Vibrates(strength))).Append((9, Off)).ToList();
        Assert.Equal(expected, told.Right);
        Assert.Equal(expected, told.Left);
    }

    /// <summary>On a light that stands still the writer runs for the cue alone,
    /// and it stops with the same one block.</summary>
    [Fact]
    public void OnAStillLight_TheVibrationEndsWithOneOffBlock()
    {
        config.LightbarMode = LightbarMode.Static;
        var told = Play(30, t =>
        {
            if (t == 5)
            {
                vibration = 1f;
                UserEffectsDispatcher.OnPollingTick(Slot, true, false);
            }
            if (t == 8)
            {
                vibration = 0f;
                UserEffectsDispatcher.OnPollingTick(Slot, false, false);
            }
        });
        Assert.Contains(told.Right, w => w.Block == Vibrates(1f));
        Assert.Equal((8, Off), told.Right[^1]);
        Assert.Single(told.Right, w => w.Block == Off);
        Assert.Equal(told.Right, told.Left);
    }

    /// <summary>The vibration comes on top of the resistance. The triggers go
    /// from the one to the other, and to Off only when both are over.</summary>
    [Fact]
    public void FromOneCueToTheOther_NoOffBlockComesBetween()
    {
        var told = Play(30, t =>
        {
            resistance = t is >= 4 and < 9 ? 0.9f : 0f;
            vibration = t switch { 5 => 1f, 6 => 0.5f, _ => 0f };
        });
        var expected = new List<(int, string)>
        {
            (4, Resists(0.9f)), (5, Vibrates(1f)), (6, Vibrates(0.5f)), (7, Resists(0.9f)), (8, Resists(0.9f)), (9, Off),
        };
        Assert.Equal(expected, told.Right);
        Assert.Equal(expected, told.Left);
    }

    /// <summary>A trigger with a mode of its own never had the cue, and keeps
    /// its mode when the other trigger's cue ends. One that gets a mode while
    /// the cue holds it goes to that mode.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void ATriggersOwnMode_IsWrittenAndNotOff(int setAt)
    {
        var told = Play(30, t =>
        {
            if (t == setAt)
            {
                config.RightStartPosition = 2;
                config.RightStrength = 6;
                config.RightTriggerMode = AdaptiveTriggerMode.Feedback;
            }
            resistance = t is >= 5 and < 9 ? 0.9f : 0f;
        });
        var own = new byte[11];
        Ds5EffectSynthesizer.EncodeUserTrigger(config, right: true, own);
        Assert.NotEqual(Off, Convert.ToHexString(own));
        Assert.All(told.Right.Where(w => w.Tick >= setAt), w => Assert.Equal(Convert.ToHexString(own), w.Block));
        Assert.Contains(told.Right, w => w.Tick == 9);
        Assert.DoesNotContain(told.Right, w => w.Block == Off);
        Assert.Equal((9, Off), told.Left[^1]);
        Assert.Single(told.Left, w => w.Block == Off);
    }

    /// <summary>A game writes its own effects as the cue ends. They are what
    /// the triggers get, then and on every later report.</summary>
    [Fact]
    public void AGamesEffect_IsNotWipedByTheEndOfTheCue()
    {
        var payload = new byte[47];
        payload[0] = 0x0C;
        for (int i = 0; i < 11; i++)
        {
            payload[10 + i] = (byte)(i == 0 ? 0x21 : 0x30 + i);
            payload[21 + i] = (byte)(i == 0 ? 0x26 : 0x50 + i);
        }
        var told = Play(20, t =>
        {
            if (t == 9) UserEffectsDispatcher.NotifyExternalSubsystems(Slot, payload);
            resistance = t is >= 5 and < 9 ? 0.9f : 0f;
        });
        Assert.Contains(told.Right, w => w.Tick == 9);
        Assert.All(told.Right.Where(w => w.Tick >= 9), w => Assert.Equal(Convert.ToHexString(payload, 10, 11), w.Block));
        Assert.All(told.Left.Where(w => w.Tick >= 9), w => Assert.Equal(Convert.ToHexString(payload, 21, 11), w.Block));
    }

    /// <summary>A macro's effect starts on one trigger as the cue ends. That
    /// trigger plays it, the other one is let go, and the macro's end lets the
    /// first go too.</summary>
    [Fact]
    public void AMacrosEffect_IsNotWipedByTheEndOfTheCue()
    {
        var block = new byte[11];
        block[0] = 0x21;
        block[1] = 0x77;
        var told = Play(30, t =>
        {
            if (t == 9) macro.Play(block, MacroTriggerEffectSide.Right, long.MaxValue, null);
            if (t == 15) macro.Clear();
            resistance = t is >= 5 and < 9 ? 0.9f : 0f;
        });
        Assert.All(told.Right.Where(w => w.Tick is >= 9 and < 15), w => Assert.Equal(Convert.ToHexString(block), w.Block));
        Assert.Contains(told.Right, w => w.Tick == 9);
        Assert.Equal((15, Off), told.Right[^1]);
        Assert.Single(told.Right, w => w.Block == Off);
        Assert.Equal((9, Off), told.Left[^1]);
        Assert.Single(told.Left, w => w.Block == Off);
    }

    /// <summary>A game's trigger rumble plays on the triggers as a vibration
    /// that is kept for a tenth of a second between two pulses. A writer held up
    /// for longer than that sent no report with a strength of 0, and lets the
    /// triggers go all the same.</summary>
    [Fact]
    public void AGamesTriggerRumble_EndsWithOneOffBlock()
    {
        var told = Play(30, t =>
        {
            triggerRumble = (byte)(t == 5 ? 255 : 0);
            if (t == 6) Thread.Sleep(150);
        });
        var expected = new List<(int, string)> { (5, Vibrates(1f)), (6, Off) };
        Assert.Equal(expected, told.Right);
        Assert.Equal(expected, told.Left);
    }

    /// <summary>On a light that stands still the writer runs for the rumble
    /// alone. It goes on after it for the tenth of a second, and the last
    /// report gives each trigger what its card is set to.</summary>
    [Theory]
    [InlineData(AdaptiveTriggerMode.Off)]
    [InlineData(AdaptiveTriggerMode.Weapon)]
    public void OnAStillLight_AGamesTriggerRumbleGivesWayToTheCard(AdaptiveTriggerMode mode)
    {
        config.LightbarMode = LightbarMode.Static;
        config.RightTriggerMode = config.LeftTriggerMode = mode;
        var told = Play(30, t =>
        {
            triggerRumble = (byte)(t == 5 ? 255 : 0);
            if (t == 5) UserEffectsDispatcher.OnPollingTick(Slot, true, false);
            if (t == 6) UserEffectsDispatcher.OnPollingTick(Slot, false, false);
            if (t == 8) TriggerRumbleIsOver();
        });
        var right = new byte[11];
        var left = new byte[11];
        Ds5EffectSynthesizer.EncodeUserTrigger(config, right: true, right);
        Ds5EffectSynthesizer.EncodeUserTrigger(config, right: false, left);
        Assert.Contains(told.Right, w => w == (5, Vibrates(1f)));
        // The poll's own pass takes the strength away at once.
        Assert.Contains(told.Right, w => w == (6, Vibrates(0f)));
        Assert.Equal((8, Convert.ToHexString(right)), told.Right[^1]);
        Assert.Equal((8, Convert.ToHexString(left)), told.Left[^1]);
        Assert.False(runsOn, "the writer runs on");
    }

    /// <summary>A Flydigi Apex takes the same rumble on its triggers, and its
    /// card's effect after it.</summary>
    [Fact]
    public void OnAStillLight_AFlydigiPadsTriggersGoBackToTheCard()
    {
        config.LightbarMode = LightbarMode.Static;
        config.RightTriggerMode = config.LeftTriggerMode = AdaptiveTriggerMode.Weapon;
        model = (FlydigiApexProtocol.NewVendorId, FlydigiApexProtocol.Apex5ProductId);
        var opener = FlydigiApexSession.Opener;
        FlydigiApexSession session = null;
        try
        {
            FlydigiApexSession.Opener = FlydigiAuditFixTests.Apex5Pad().Open;
            session = FlydigiApexSession.Open("test://apex5", FlydigiApexModel.Apex5);
            FlydigiApexService.AddForTest(Pad, "test://apex5", session);
            var card = new List<FlydigiTriggerCommand>();
            var own = new byte[11];
            Ds5EffectSynthesizer.EncodeUserTrigger(config, right: true, own);
            new FlydigiTriggerEngine(emulate: true, card.Add).Set(FlydigiTriggerSide.Right, own, ours: true, 0);

            var seen = new List<FlydigiTriggerCommand?>();
            Play(30, t =>
            {
                seen.Add(Shown(session));
                triggerRumble = (byte)(t == 5 ? 255 : 0);
                if (t == 5) UserEffectsDispatcher.OnPollingTick(Slot, true, false);
                if (t == 6) UserEffectsDispatcher.OnPollingTick(Slot, false, false);
                if (t == 8) TriggerRumbleIsOver();
            });
            Assert.NotEqual(card[^1], seen[6]);
            Assert.NotEqual(card[^1], seen[8]);
            Assert.Equal(card[^1], seen[9]);
            Assert.False(runsOn, "the writer runs on");
        }
        finally
        {
            FlydigiApexSession.Opener = opener;
            FlydigiApexService.ForgetAllForTest();
            session?.Dispose();
        }
    }

    /// <summary>The command a Flydigi pad's right trigger was sent last.</summary>
    internal static FlydigiTriggerCommand? Shown(FlydigiApexSession session)
    {
        object side = typeof(FlydigiTriggerEngine).GetField("_right", Instance)!.GetValue(session.Triggers)!;
        return (FlydigiTriggerCommand?)side.GetType().GetField("Last")!.GetValue(side);
    }

    static UserEffectsDispatcher Running
        => ((System.Collections.Concurrent.ConcurrentDictionary<int, UserEffectsDispatcher>)
            typeof(UserEffectsDispatcher).GetField("_instances", Static)!.GetValue(null)!)[Slot];

    /// <summary>The tenth of a second after the last pulse is over.</summary>
    static void TriggerRumbleIsOver()
    {
        foreach (string side in new[] { "_impulseLastNonZeroTickRight", "_impulseLastNonZeroTickLeft" })
        {
            var last = (Dictionary<Guid, long>)typeof(UserEffectsDispatcher).GetField(side, Instance)!.GetValue(Running)!;
            foreach (var pad in last.Keys.ToArray()) last[pad] = 0;
        }
    }

    /// <summary>A test aimed at another pad of the controller takes the cue
    /// from this one, which is let go.</summary>
    [Fact]
    public void ATestOnAnotherPad_LetsThisOneGo()
    {
        var told = Play(30, t =>
        {
            resistance = t >= 5 ? 0.9f : 0f;
            testTarget = t >= 8 ? Other : Guid.Empty;
        });
        var expected = new List<(int, string)> { (5, Resists(0.9f)), (6, Resists(0.9f)), (7, Resists(0.9f)), (8, Off) };
        Assert.Equal(expected, told.Right);
        Assert.Equal(expected, told.Left);
    }
}
