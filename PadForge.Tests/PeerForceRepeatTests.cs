using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A force for a device on another PC goes over a channel that can lose a
/// frame and says nothing of it. A force that moves mends that with its next
/// frame. The last frame after a change goes out three times more, and a force
/// or a spring that stands on a pad ten times a second, since the other PC
/// gives the pad back three seconds after the last frame. A Sony pad's whole
/// report is one such frame, and so are a player's number and a light. When
/// Remote Link ends, everything it drives there is told to stop.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class PeerForceRepeatTests : IDisposable
{
    readonly Action<string, byte, byte[]> sender = RemoteLinkOutputRouter.SendOutput;
    readonly Func<LinkConnectionLifetime, byte, string, byte[], bool> scoped = RemoteLinkOutputRouter.SendScopedOutput;
    readonly Func<long> clock = RemoteLinkOutputRouter.Clock;
    readonly List<string> paths = new();
    readonly List<(byte Device, long At, byte[] Frame)> sent = new();
    long now = 1000;

    public PeerForceRepeatTests()
    {
        RemoteLinkOutputRouter.Clock = () => Volatile.Read(ref now);
        RemoteLinkOutputRouter.SendOutput = (_, device, frame) => { lock (sent) sent.Add((device, now, frame)); };
    }

    public void Dispose()
    {
        foreach (string path in paths) RemoteLinkOutputRouter.Unregister(path);
        RemoteLinkOutputRouter.SendOutput = sender;
        RemoteLinkOutputRouter.SendScopedOutput = scoped;
        RemoteLinkOutputRouter.Clock = clock;
    }

    public enum Far { Wheel, Pad, Falcon }

    static readonly OutputEffectCodec.FalconTail Settings = new(true, 1, 2, 3, 4, 5, 6, 7, 8, 90, 100);

    string Path(byte device = 0)
    {
        string path = "peer://repeats/" + Guid.NewGuid().ToString("N");
        RemoteLinkOutputRouter.Register(path, "repeats", device);
        paths.Add(path);
        return path;
    }

    static bool Ship(Far kind, string path, int level) => kind switch
    {
        Far.Wheel => RemoteLinkOutputRouter.ShipWheel(path, false, true, (short)level, 0, 20000, FfbEffectTypes.Const,
            0, 0, 0, 0, 0, 0, 0, 100, 900, 0, false),
        Far.Pad => RemoteLinkOutputRouter.ShipVibration(path, new Vibration((ushort)level, 0)),
        _ => RemoteLinkOutputRouter.ShipVibration(path, new Vibration((ushort)level, 0), Settings),
    };

    static Vibration Force(bool condition) => condition
        ? new Vibration
        {
            HasConditionData = true, ConditionAxisCount = 1, EffectType = FfbEffectTypes.Spring, DeviceGain = 255,
            ConditionAxes = [new ConditionAxisData { PositiveCoefficient = 5000, NegativeCoefficient = 5000, PositiveSaturation = 10000, NegativeSaturation = 10000 }],
        }
        : new Vibration { HasDirectionalData = true, EffectType = FfbEffectTypes.Const, SignedMagnitude = 4000, Direction = 8192, DeviceGain = 255 };

    static OutputEffectCodec.OutputEffect Read(byte[] frame)
    {
        Assert.True(OutputEffectCodec.TryDecode(frame, out var effect));
        return effect;
    }

    [Theory]
    [InlineData(Far.Wheel, 9000)]
    [InlineData(Far.Wheel, 0)]
    [InlineData(Far.Pad, 9000)]
    [InlineData(Far.Pad, 0)]
    [InlineData(Far.Falcon, 9000)]
    [InlineData(Far.Falcon, 0)]
    public void TheLastFrame_GoesOutThreeTimesMore(Far kind, int level)
    {
        string path = Path();
        Assert.True(Ship(kind, path, 5000));
        now += 5;
        sent.Clear();
        long start = now;
        for (; now < start + 12_000; now++) Assert.True(Ship(kind, path, level));
        Assert.Equal(new[] { start, start + 20, start + 60, start + 140 }, sent.Select(frame => frame.At));
        Assert.All(sent, frame => Assert.Equal(sent[0].Frame, frame.Frame));
    }

    [Theory]
    [InlineData(Far.Wheel)]
    [InlineData(Far.Pad)]
    [InlineData(Far.Falcon)]
    public void AForceThatMoves_IsNotRepeated(Far kind)
    {
        string path = Path();
        for (int level = 1000; level < 1300; level++, now++) Assert.True(Ship(kind, path, level));
        Assert.Equal(300, sent.Count);
        Assert.Equal(300, sent.Select(frame => Convert.ToHexString(frame.Frame)).Distinct().Count());
    }

    /// <summary>A force or a spring that stands crossed the link on every pass
    /// of the poll thread.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStandingForceOnAPad_GoesOutTenTimesASecond(bool condition)
    {
        string path = Path();
        var force = Force(condition);
        long start = now;
        for (; now < start + 1000; now++) Assert.True(RemoteLinkOutputRouter.ShipVibration(path, force));
        long[] expected = [0, 20, 60, 140, 240, 340, 440, 540, 640, 740, 840, 940];
        Assert.Equal(expected, sent.Select(frame => frame.At - start));
        // The force goes, and its end is the next frame.
        sent.Clear();
        Assert.True(RemoteLinkOutputRouter.ShipVibration(path, new Vibration()));
        Assert.True(InputService.IsRelayedStop(Read(Assert.Single(sent).Frame)));
    }

    /// <summary>The poll ships a pad's level on every pass, and one that is the
    /// same as the last makes nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnchangedForceMakesNothing(bool falcon)
    {
        string path = Path();
        var force = Force(condition: true);
        OutputEffectCodec.FalconTail? settings = falcon ? Settings : null;
        Assert.All(AllocationWindow.Clean(() => RemoteLinkOutputRouter.ShipVibration(path, force, settings), 100),
            bytes => Assert.Equal(0, bytes));
        Assert.Single(sent);
    }

    /// <summary>A controller lets a wheel or a pad on another PC go. It is told
    /// to stop, and told so three times more, on the passes of a row that has no
    /// controller.</summary>
    [Theory]
    [InlineData(Far.Wheel)]
    [InlineData(Far.Pad)]
    public void TheStopOfADeviceOffItsController_GoesOutThreeTimesMore(Far kind)
    {
        const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;
        var (settings, created, enabled) = (SettingsManager.UserSettings, SettingsManager.SlotCreated, SettingsManager.SlotEnabled);
        try
        {
            string path = Path();
            var info = new RemotePeerDeviceInfo { HasRumble = true, InputDeviceType = InputDeviceType.Gamepad };
            var row = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), DevicePath = path, IsOnline = true, Device = new RemotePeerDevice(info),
                VendorId = (ushort)(kind == Far.Wheel ? 0x044F : 0x1234), ProdId = (ushort)(kind == Far.Wheel ? 0xB66E : 0x5678),
                ForceFeedbackState = new ForceFeedbackState(), InputState = new CustomInputState(),
            };
            var setting = new UserSetting { InstanceGuid = row.InstanceGuid, MapTo = 0 };
            setting.SetPadSetting(new PadSetting { ForceOverall = "100", WheelRpmLeds = "0" });
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
            var manager = new InputManager();
            manager.VibrationStates[0] = kind == Far.Wheel ? Force(condition: false) : new Vibration(30000, 0);
            void Pass() => typeof(InputManager).GetMethod("ApplyForceFeedback", Own)!.Invoke(manager, [row]);

            Pass();
            Assert.False(InputService.IsRelayedStop(Read(Assert.Single(sent).Frame)));
            sent.Clear();
            SettingsManager.UserSettings.Items.Clear();
            long start = ++now;
            for (; now < start + 1000; now++) Pass();
            Assert.Equal(new long[] { 0, 20, 60, 140 }, sent.Select(frame => frame.At - start));
            Assert.All(sent, frame => Assert.True(InputService.IsRelayedStop(Read(frame.Frame))));
        }
        finally { (SettingsManager.UserSettings, SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = (settings, created, enabled); }
    }

    /// <summary>A DualSense or a DualShock 4 on another PC, and the pass of its
    /// row. Its dispatcher sends a frame when something in it changes.</summary>
    (string Path, Action Pass) SonyPad(int model, byte device = 0) => PadThere(0x054C, model, device: device);

    (string Path, Action Pass) PadThere(int vendor, int model, bool motors = true, byte device = 0)
    {
        string path = Path(device);
        var row = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), DevicePath = path, IsOnline = true, VendorId = (ushort)vendor, ProdId = (ushort)model,
            Device = new RemotePeerDevice(new RemotePeerDeviceInfo { HasRumble = motors, InputDeviceType = InputDeviceType.Gamepad }),
            ForceFeedbackState = motors ? new ForceFeedbackState() : null, InputState = new CustomInputState(),
        };
        var manager = new InputManager();
        var pass = typeof(InputManager).GetMethod("ApplyForceFeedback", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (path, () => pass.Invoke(manager, [row]));
    }

    static bool ShipSony(string path, int level) => RemoteLinkOutputRouter.ShipSonyEffect(path, [3, 0, (byte)level, (byte)(level >> 8)]);

    /// <summary>A Sony pad's frame carries its rumble and its light. The last one
    /// is a stop as often as any, and nothing comes behind it.</summary>
    [Theory]
    [InlineData(0x0CE6)]
    [InlineData(0x0DF2)]
    [InlineData(0x05C4)]
    [InlineData(0x09CC)]
    [InlineData(0x0BA0)]
    public void TheLastFrameOfASonyPad_GoesOutThreeTimesMore(int model)
    {
        var (path, pass) = SonyPad(model);
        Assert.True(ShipSony(path, 200));
        now += 5;
        sent.Clear();
        long start = now;
        Assert.True(ShipSony(path, 0));
        for (; now < start + 2000; now++) pass();
        Assert.Equal(new long[] { 0, 60, 100, 180 }, sent.Select(frame => frame.At - start));
        Assert.All(sent, frame => Assert.Equal(new byte[] { 3, 0, 0, 0 }, Read(frame.Frame).SonyBody));
    }

    /// <summary>A light that moves makes a frame at each of its dispatcher's
    /// ticks, 33 ms apart and up to 47 by Windows' timers. None of them goes out
    /// twice.</summary>
    [Theory]
    [InlineData(33)]
    [InlineData(47)]
    public void ASonyPadsMovingLight_IsNotRepeated(int tick)
    {
        var (path, pass) = SonyPad(0x0CE6);
        for (int color = 1; color <= 100; color++)
        {
            Assert.True(ShipSony(path, color));
            for (int ms = 0; ms < tick; ms++, now++) pass();
        }
        Assert.Equal(100, sent.Count);
        // The one it rests on does.
        for (int ms = 0; ms < 1000; ms++, now++) pass();
        Assert.Equal(103, sent.Count);
        Assert.All(sent.Skip(99), frame => Assert.Equal(sent[99].Frame, frame.Frame));
    }

    /// <summary>The link refuses a repeat while the network adapter is away for a
    /// moment. It is tried again ten times a second, and goes out when the link
    /// takes one.</summary>
    [Fact]
    public void ASonyPadsRepeatTheLinkRefuses_WaitsUntilItTakesOne()
    {
        bool takes = true;
        int asked = 0;
        RemoteLinkOutputRouter.SendOutput = null;
        RemoteLinkOutputRouter.SendScopedOutput = (_, device, _, frame) =>
        {
            asked++;
            if (takes) sent.Add((device, now, frame));
            return takes;
        };
        var (path, pass) = SonyPad(0x0CE6);
        var info = LinkLifetimeFixtures.Info(Guid.NewGuid().ToString("N"), 12);
        RemoteLinkOutputRouter.Register(path, "repeats", 12, LinkLifetimeFixtures.Lifetime([]), new RemotePeerDevice(info));
        long start = now;
        Assert.True(ShipSony(path, 0));
        (takes, asked) = (false, 0);
        for (; now < start + 500; now++) pass();
        Assert.Equal(5, asked);
        takes = true;
        for (; now < start + 1500; now++) pass();
        Assert.Equal(new long[] { 0, 560, 600, 680 }, sent.Select(frame => frame.At - start));
    }

    public enum Shown { Number, GuideLight, Color }

    static bool Show(Shown kind, string path, int value) => kind switch
    {
        Shown.Number => RemoteLinkOutputRouter.ShipPlayerIndex(path, value),
        Shown.GuideLight => RemoteLinkOutputRouter.ShipGuideLed(path, value),
        _ => RemoteLinkOutputRouter.ShipLight(path, (byte)value, 0, 0),
    };

    /// <summary>A player's number, a guide light and the color of a PS Move's
    /// sphere go to a pad there when they change, and the last one of them stays
    /// until the next. A pad without motors has them too.</summary>
    [Theory]
    [InlineData(Shown.Number, 0x057E, 0x2009, 20)]
    [InlineData(Shown.GuideLight, 0x045E, 0x0B12, 20)]
    [InlineData(Shown.Color, 0x054C, 0x03D5, 60)]
    public void TheLastLight_GoesOutThreeTimesMore(Shown kind, int vendor, int model, int first)
    {
        var (path, pass) = PadThere(vendor, model, motors: false);
        Assert.True(Show(kind, path, 1));
        now += 5;
        sent.Clear();
        long start = now;
        Assert.True(Show(kind, path, 3));
        for (; now < start + 2000; now++) pass();
        Assert.Equal(new long[] { 0, first, first + 40, first + 120 }, sent.Select(frame => frame.At - start));
        Assert.All(sent, frame => Assert.Equal(sent[0].Frame, frame.Frame));
    }

    /// <summary>The number paints the sphere of a PS Move there. Each time it
    /// goes out again the color follows at once, and the color has the last
    /// word.</summary>
    [Fact]
    public void ANumberThatIsRepeated_LeavesTheSphereItsColor()
    {
        var (path, pass) = PadThere(0x054C, 0x03D5);
        Assert.True(RemoteLinkOutputRouter.ShipPlayerIndex(path, 2));
        Assert.True(RemoteLinkOutputRouter.ShipLight(path, 1, 2, 3));
        long start = now;
        for (; now < start + 2000; now++) pass();
        Assert.Equal("Number 0, Color 0, Number 20, Color 20, Number 60, Color 60, Color 120, Number 140, Color 140, Color 200, Color 240, Color 320",
            string.Join(", ", sent.Select(frame => (frame.Frame.SequenceEqual(OutputEffectCodec.EncodePlayerIndex(2)) ? "Number " : "Color ") + (frame.At - start))));
        Assert.Equal(OutputEffectCodec.EncodeLight(1, 2, 3), sent[^1].Frame);
    }

    /// <summary>Remote Link ends while a wave on a wheel there is in the middle
    /// of its swing, where the frame's level is 0. The PC there plays the wave on,
    /// so the wheel is told to stop.</summary>
    [Fact]
    public void WhenRemoteLinkEnds_AWaveInItsMiddleIsStopped()
    {
        string path = Path();
        for (int ms = 0; ms < 1000; ms++, now++)
            Assert.True(RemoteLinkOutputRouter.ShipWheel(path, false, true, 0, 0, 20000, FfbEffectTypes.Sine, 17,
                0, 0, 0, 0, 0, 0, 100, 900, 0, false, wave: new WheelWave(9000, FfbEffectTypes.Sine, 17, default)));
        Assert.All(sent, frame => Assert.False(InputService.IsRelayedStop(Read(frame.Frame))));
        sent.Clear();
        RemoteLinkOutputRouter.StopEverything(static () => { });
        Assert.NotEmpty(sent);
        Assert.All(sent, frame => Assert.True(InputService.IsRelayedStop(Read(frame.Frame))));
    }

    /// <summary>Remote Link ends right behind a Sony pad's last frame. The frame
    /// goes out three times more at once, since nothing can repeat it later. A pad
    /// whose repeats are through gets none.</summary>
    [Fact]
    public void WhenRemoteLinkEnds_ASonyPadsLastFrameIsRepeated()
    {
        var (late, _) = SonyPad(0x0CE6, 1);
        var (atRest, pass) = SonyPad(0x09CC, 2);
        Assert.True(ShipSony(atRest, 0));
        for (int ms = 0; ms < 1000; ms++, now++) pass();
        Assert.True(ShipSony(late, 0));
        var before = sent.ToArray();
        RemoteLinkOutputRouter.StopEverything(static () => { });
        Assert.Equal(new byte[] { 1, 1, 1 }, sent.Skip(before.Length).Select(frame => frame.Device));
        Assert.All(sent.Skip(before.Length), frame => Assert.Equal(before[^1].Frame, frame.Frame));
        Assert.Equal(4, before.Count(frame => frame.Device == 2));
    }

    /// <summary>Identify shakes a pad right after a game let it go. The stop's
    /// repeats do not cut the pulse short, and the stop behind the pulse has its
    /// own.</summary>
    [Fact]
    public void IdentifysPulse_IsNotEndedByAnOlderStop()
    {
        string path = Path();
        Ship(Far.Pad, path, 9000);
        Assert.True(RemoteLinkOutputRouter.StopVibration(path));
        sent.Clear();
        long start = ++now;
        Assert.True(RemoteLinkOutputRouter.ShipIdentify(path, 65535, 65535));
        for (; now < start + 200; now++) Assert.False(RemoteLinkOutputRouter.StopVibration(path));
        Assert.True(RemoteLinkOutputRouter.ShipIdentify(path, 0, 0));
        for (; now < start + 1200; now++) Assert.False(RemoteLinkOutputRouter.StopVibration(path));
        Assert.Equal(new long[] { 0, 200, 220, 260, 340 }, sent.Select(frame => frame.At - start));
        Assert.Equal(new[] { false, true, true, true, true }, sent.Select(frame => InputService.IsRelayedStop(Read(frame.Frame))));
    }

    /// <summary>The link refuses a frame while the network adapter is away for a
    /// moment. The stop goes out when it takes one again.</summary>
    [Fact]
    public void AStopTheLinkRefuses_GoesOutOnceItTakesOne()
    {
        string path = "peer://repeats/" + Guid.NewGuid().ToString("N");
        bool takes = true;
        int asked = 0;
        RemoteLinkOutputRouter.SendScopedOutput = (_, device, _, frame) =>
        {
            asked++;
            if (takes) sent.Add((device, now, frame));
            return takes;
        };
        var info = LinkLifetimeFixtures.Info(Guid.NewGuid().ToString("N"), 12);
        RemoteLinkOutputRouter.Register(path, "repeats", 12, LinkLifetimeFixtures.Lifetime([]), new RemotePeerDevice(info));
        paths.Add(path);
        Assert.True(Ship(Far.Pad, path, 30000));
        sent.Clear();
        (takes, asked) = (false, 0);
        long start = now;
        for (; now < start + 500; now++) Assert.False(RemoteLinkOutputRouter.StopVibration(path));
        Assert.Equal(5, asked);
        takes = true;
        for (; now < start + 1500; now++) RemoteLinkOutputRouter.StopVibration(path);
        Assert.Equal(new long[] { 500, 520, 560, 640 }, sent.Select(frame => frame.At - start));
        Assert.All(sent, frame => Assert.True(InputService.IsRelayedStop(Read(frame.Frame))));
    }

    /// <summary>The user stops PadForge or turns Remote Link off while a game
    /// plays on devices of another PC. Nothing tells that PC of the end, and it
    /// notices after 15 seconds, so each device is told to stop first, three
    /// times. A device that holds nothing is not, since the other PC may play on
    /// it itself by then. Forces that a game goes on to make do not follow the
    /// stops.</summary>
    [Fact]
    public void WhenRemoteLinkEnds_WhatItDrivesIsToldToStop()
    {
        string wheel = Path(1), pad = Path(2), falcon = Path(3), tone = Path(4), atRest = Path(5), centered = Path(6), spring = Path(7),
            identified = Path(8);
        Ship(Far.Wheel, wheel, 9000);
        Ship(Far.Pad, pad, 30000);
        Ship(Far.Falcon, falcon, 0);
        RemoteLinkOutputRouter.ShipHapticTone(tone, 200, 0.5f);
        foreach (var (kind, path) in new[] { (Far.Pad, atRest), (Far.Wheel, centered) })
        {
            Ship(kind, path, 9000);
            for (int i = 0; i < 1000; i++, now++) Ship(kind, path, 0);
        }
        RemoteLinkOutputRouter.ShipVibration(spring, Force(condition: true));
        RemoteLinkOutputRouter.ShipIdentify(identified, 65535, 65535);
        sent.Clear();

        var service = new InputService(new MainViewModel());
        bool over = false;
        var game = new Thread(() => { for (int level = 1; !Volatile.Read(ref over); level = level % 20_000 + 1) Ship(Far.Wheel, wheel, level); });
        game.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => { lock (sent) return sent.Count > 100; }, 15_000));
            typeof(InputService).GetMethod("StopRemoteLink", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, null);
        }
        finally
        {
            Volatile.Write(ref over, true);
            game.Join();
        }

        var last = sent.GroupBy(frame => frame.Device).ToDictionary(frames => frames.Key, frames => frames.Select(frame => frame.Frame).ToArray());
        Assert.Equal(new byte[] { 1, 2, 3, 4, 7, 8 }, last.Keys.Order());
        foreach (byte device in last.Keys)
        {
            var stops = last[device][^3..];
            Assert.All(stops, frame => Assert.True(InputService.IsRelayedStop(Read(frame)), "device " + device));
            Assert.All(stops, frame => Assert.Equal(stops[0], frame));
            if (device != 1) Assert.Equal(3, last[device].Length);
        }
        // The wheel keeps its auto-center, and the Falcon is let go.
        Assert.Equal(20000, Read(last[1][^1]).Wheel.Ac);
        Assert.True(Read(last[1][^1]).Wheel.RangeLeftToWheel);
        Assert.False(Read(last[3][^1]).Falcon!.Value.Assigned);
    }
}
