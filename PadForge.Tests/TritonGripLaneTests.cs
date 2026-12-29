using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests;

/// <summary>
/// The grips of a 2026 Steam Controller from end to end: the real service on
/// its real thread, and a simulated pad (<see cref="TritonPadModel"/>) behind
/// the three places where reports leave and arrive. The tests look at what
/// the grips played and at the reports the pad was sent. They run in real
/// time, so they wait for a thing to happen and never count milliseconds.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class TritonGripLaneTests : IDisposable
{
    private const int Slot = 14, Cable = 0x1302, Bluetooth = 0x1303, Puck = 0x1304;
    private const byte Taken = 0x20, Refused = 0x10;
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly Type Service = typeof(HapticToneService);

    private readonly ITestOutputHelper _output;
    private readonly Action _restore;
    private readonly string _directory;
    private readonly List<HeldRumbleRenewalTests.Rig> _rigs = [];
    private Pad _pad = new();
    private TritonGripSettings _grips = TritonGripSettings.Default;
    private (bool Enabled, int GainPct)? _haptics;

    public TritonGripLaneTests(ITestOutputHelper output)
    {
        _output = output;
        Assert.Empty((IList)Service.GetField("_sinks", Hidden)!.GetValue(null)!);
        Assert.Null(Service.GetField("_reconcileTimer", Hidden)!.GetValue(null));
        var suppressed = Service.GetField("_suppressed", Hidden)!;
        var oldSettings = SettingsManager.UserSettings;
        var oldDevices = SettingsManager.UserDevices;
        var oldMirror = AudioPassthroughService.PassthroughConfigProvider;
        var oldHaptics = HapticToneService.PersonaHapticsProvider;
        var oldGrips = HapticToneService.TritonGripSettingsProvider;
        var oldLowPass = HapticToneService.TritonLowPassProvider;
        var oldFilter = HapticToneService.ToneFilterProvider;
        var oldConfigs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
        var oldImpulse = UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider;
        var oldPulse = UserEffectsDispatcher.SteeringTriggerVibProvider;
        var oldResistance = UserEffectsDispatcher.SteeringAtResistanceProvider;
        UserEffectsDispatcher.StopRetryTimersForTest();
        GameModEffects.ResetForTest();
        int oldLifetime = RemoteToneRequest.LifetimeMs, oldVolume = SoundMacroService.GetSlotVolume(Slot);
        bool oldSuppressed = (bool)suppressed.GetValue(null)!;
        _restore = () =>
        {
            SettingsManager.UserSettings = oldSettings;
            SettingsManager.UserDevices = oldDevices;
            AudioPassthroughService.PassthroughConfigProvider = oldMirror;
            HapticToneService.PersonaHapticsProvider = oldHaptics;
            HapticToneService.TritonGripSettingsProvider = oldGrips;
            HapticToneService.TritonLowPassProvider = oldLowPass;
            HapticToneService.ToneFilterProvider = oldFilter;
            HapticToneService.OutputReportWriter = null;
            HapticToneService.PcmPacketWriter = null;
            HapticToneService.PadReportReader = null;
            UserEffectsDispatcher.SlotPerDeviceConfigsProvider = oldConfigs;
            UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = oldImpulse;
            UserEffectsDispatcher.SteeringTriggerVibProvider = oldPulse;
            UserEffectsDispatcher.SteeringAtResistanceProvider = oldResistance;
            ((IDictionary)typeof(UserEffectsDispatcher).GetField("s_externalState", Hidden)!.GetValue(null)!).Remove(Slot);
            GameModEffects.ResetForTest();
            RemoteToneRequest.LifetimeMs = oldLifetime;
            SoundMacroService.SetSlotVolume(Slot, oldVolume);
            suppressed.SetValue(null, oldSuppressed);
        };
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        AudioPassthroughService.PassthroughConfigProvider = _ => Array.Empty<(Guid, bool, string)>();
        HapticToneService.PersonaHapticsProvider = (_, _, byDefault) => _haptics ?? (byDefault, 100);
        HapticToneService.TritonGripSettingsProvider = (_, _) => _grips;
        HapticToneService.TritonLowPassProvider = (_, _) => 250;
        HapticToneService.ToneFilterProvider = (_, _) => (0, 800);
        HapticToneService.OutputReportWriter = (_, report) => _pad.TakeReport(report);
        HapticToneService.PcmPacketWriter = (_, packet) => _pad.TakePacket(packet);
        HapticToneService.PadReportReader = (_, milliseconds) => _pad.Say(milliseconds);
        // A linked PC's tone ends when the test ends it.
        RemoteToneRequest.LifetimeMs = 600_000;
        SoundMacroService.SetSlotVolume(Slot, 100);
        suppressed.SetValue(null, false);
        _directory = Path.Combine(Path.GetTempPath(), "PadForge-grips-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        HapticToneService.Shutdown();
        _restore();
        foreach (var rig in _rigs) rig.Dispose();
        foreach (string file in Directory.GetFiles(_directory))
        {
            // Every report went to the simulated pad and none to the file
            // that stands for its connection.
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(file));
            File.Delete(file);
        }
        Directory.Delete(_directory);
    }

    // ── The pad, its owner and a game ──

    /// <summary>What the service writes to and hears.</summary>
    private sealed class Pad
    {
        private readonly object _gate = new();
        private readonly TritonPadModel _grips = new(packetTime: MediaClock.Millisecond / 10);
        private readonly Queue<byte[]> _says = new();
        private readonly List<byte[]> _reports = [];
        private int _packets, _failedOrders, _mode;

        /// <summary>Its answer to an order that starts the stream, or null
        /// when it says nothing.</summary>
        public byte? Answer { get; init; } = Taken;

        /// <summary>It has no stream reports, so writing one fails.</summary>
        public bool TakesNoOrders { get; init; }

        /// <summary>The formats whose packets do not get through.</summary>
        public int[] LosesModes { get; init; } = [];

        public byte[][] Reports
        {
            get { lock (_gate) return [.. _reports]; }
        }

        public int Packets
        {
            get { lock (_gate) return _packets; }
        }

        public int FailedOrders
        {
            get { lock (_gate) return _failedOrders; }
        }

        public (long Time, float Left, float Right)[] Played
        {
            get
            {
                lock (_gate)
                {
                    _grips.Advance(MediaClock.Now);
                    return [.. _grips.Played];
                }
            }
        }

        public bool TakeReport(byte[] report)
        {
            lock (_gate)
            {
                _grips.Advance(MediaClock.Now);
                if (report[0] == 0x86)
                {
                    if (TakesNoOrders)
                    {
                        _failedOrders++;
                        return false;
                    }
                    bool start = report[1] == 2;
                    if (!start || Answer != Refused) _grips.Configure(start, report[3]);
                    if (start) _mode = report[3];
                    if (start && Answer is { } answer)
                    {
                        _says.Enqueue([0x44, 0, answer]);
                        _says.Enqueue([0x44, 1, answer]);
                    }
                }
                _reports.Add([.. report]);
                return true;
            }
        }

        public bool TakePacket(byte[] packet)
        {
            lock (_gate)
            {
                _grips.Advance(MediaClock.Now);
                if (LosesModes.Contains(_mode)) return false;
                _packets++;
                return _grips.TrySend(packet);
            }
        }

        /// <summary>The next report it sends, or null after that long.</summary>
        public byte[] Say(int milliseconds)
        {
            lock (_gate)
                if (_says.TryDequeue(out var report)) return report;
            if (milliseconds > 0) Thread.Sleep(Math.Min(milliseconds, 20));
            return null;
        }

        public override string ToString()
        {
            lock (_gate)
                return $"packets={_packets} starts={_grips.Starts} dropouts={_grips.Underruns} full={_grips.Overruns}"
                    + $" failedOrders={_failedOrders} reports={_reports.Count}: "
                    + string.Join(" ", _reports.TakeLast(12).Select(r => Convert.ToHexString(r, 0, 8)));
        }
    }

    /// <summary>A pad that connects, with SDL's side of it.</summary>
    private (UserDevice Device, HeldRumbleRenewalTests.Rig Sdl) Plug(int product, bool assigned = true, ushort rumble = 0)
    {
        var sdl = new HeldRumbleRenewalTests.Rig();
        _rigs.Add(sdl);
        if (rumble != 0) sdl.Device.SetRumble(rumble, 0);
        string path = Path.Combine(_directory, $"hid_vid_28de&pid_{product:x4}.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), ProductGuid = Guid.NewGuid(), Device = sdl.Device, DevicePath = path,
            VendorId = 0x28DE, ProdId = (ushort)product, IsOnline = true, IsEnabled = true, CapType = InputDeviceType.Gamepad
        };
        SettingsManager.UserDevices.Items.Add(device);
        if (assigned)
            SettingsManager.UserSettings.Items.Add(new UserSetting
            {
                InstanceGuid = device.InstanceGuid, ProductGuid = device.ProductGuid, MapTo = Slot, IsEnabled = true
            });
        HapticToneService.Reconcile();
        return (device, sdl);
    }

    /// <summary>A game that vibrates until it is over, a tone on each grip,
    /// 10 ms at a time as HIDMaestro hands them on.</summary>
    private sealed class Game : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _over;

        public Game(double leftHz, double left, double rightHz, double right)
        {
            _thread = new Thread(() =>
            {
                using var wait = new MediaWait();
                var window = new byte[480 * 8];
                long frame = 0, next = MediaClock.Now;
                while (!_over)
                {
                    for (int i = 0; i < 480; i++, frame++)
                    {
                        double angle = 2 * Math.PI * frame / 48000.0;
                        BitConverter.TryWriteBytes(window.AsSpan(i * 8 + 4), (short)(left * 32767 * Math.Sin(leftHz * angle)));
                        BitConverter.TryWriteBytes(window.AsSpan(i * 8 + 6), (short)(right * 32767 * Math.Sin(rightHz * angle)));
                    }
                    HapticToneService.SubmitGripHaptics(Slot, window, stride: 8, lOff: 4, rOff: 6);
                    HapticToneService.SubmitPersonaHaptics(Slot, window, stride: 8, lOff: 4, rOff: 6);
                    wait.Until(next += 10 * MediaClock.Millisecond);
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _over = true;
            _thread.Join();
        }
    }

    /// <summary>A sound of one pitch that lasts half a second.</summary>
    private sealed class Beep(double hz, float level) : ISampleProvider
    {
        private int _frame;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = Math.Min(count / 2, 24000 - _frame);
            for (int i = 0; i < frames; i++, _frame++)
                buffer[offset + i * 2] = buffer[offset + i * 2 + 1] = level * (float)Math.Sin(2 * Math.PI * hz * _frame / 48000);
            return frames * 2;
        }
    }

    /// <summary>The slot's effects pass, with what the user set for the pad.
    /// It has made its first pass.</summary>
    private UserEffectsDispatcher Effects(UserDevice device, DeviceSlotConfig config)
    {
        Until(() => HapticToneService.TriggerPadOf(device.InstanceGuid) != null, "the pad takes trigger effects");
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => new Dictionary<Guid, DeviceSlotConfig> { [device.InstanceGuid] = config };
        var effects = new UserEffectsDispatcher(Slot, config, startTimer: false);
        effects.ApplyOnce();
        Assert.True(UserEffectsDispatcher.SlotHasTriggerEffectPad(Slot));
        return effects;
    }

    /// <summary>The pass comes again by itself, for something that changes or
    /// ends without a word.</summary>
    private static bool GoesOn(UserEffectsDispatcher effects)
        => (bool)typeof(UserEffectsDispatcher).GetMethod("HasTimerDemand", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(effects, null)!;

    /// <summary>One tick of the timer that brings those passes.</summary>
    private static void Tick(UserEffectsDispatcher effects)
        => typeof(UserEffectsDispatcher).GetMethod("OnAnimTickCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(effects, [null]);

    /// <summary>The game writes an effect to a trigger of the slot's virtual
    /// DualSense.</summary>
    private static void GameSets(bool right, params byte[] block)
    {
        var report = new byte[47];
        report[0] = (byte)(right ? 0x04 : 0x08);
        block.CopyTo(report, right ? 10 : 21);
        UserEffectsDispatcher.NotifyExternalSubsystems(Slot, report);
    }

    /// <summary>The pad is polled with its triggers this far down.</summary>
    private static void Pull(UserDevice device, int left, int right)
    {
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        var (l, r) = device.ForceRawJoystickMode ? (4, 5) : (2, 5);
        (state.Axis[l], state.Axis[r]) = (left, right);
        HapticToneService.OnPolled(device, state);
    }

    // ── What a test looks at ──

    private void Until(Func<bool> done, string what)
    {
        for (long end = Environment.TickCount64 + 20_000; !done(); Thread.Sleep(5))
            Assert.True(Environment.TickCount64 < end, $"Never came: {what}. {_pad}");
    }

    private void Ready(UserDevice device)
        => Until(() => HapticToneService.RendersPersonaHaptics(Slot, device.InstanceGuid), "the pad takes the slot's haptics");

    private static bool GripsHaveTheRumble(HeldRumbleRenewalTests.Rig sdl)
        => typeof(SdlDeviceWrapper).GetField("_rumbleWriter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sdl.Device) != null;

    /// <summary>The strongest a pitch came out of a grip in any twentieth of
    /// a second.</summary>
    private double Strongest(bool right, double hz) => Strengths(right, hz).DefaultIfEmpty(0).Max();

    /// <summary>How strong a pitch came out of a grip in most of them. On a
    /// busy PC the game's thread comes over 20 ms late, and the gap in its
    /// tones leaves up to .04 of every pitch in one or two.</summary>
    private double Usual(bool right, double hz)
    {
        var all = Strengths(right, hz);
        all.Sort();
        return all[all.Count / 2];
    }

    private List<double> Strengths(bool right, double hz)
    {
        const int Length = 400;
        var played = _pad.Played;
        var all = new List<double>();
        for (int from = 0; from + Length <= played.Length; from += Length / 2)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Length; i++)
            {
                double value = right ? played[from + i].Right : played[from + i].Left, angle = 2 * Math.PI * hz * i / 8000;
                re += value * Math.Cos(angle);
                im += value * Math.Sin(angle);
            }
            all.Add(2 * Math.Sqrt(re * re + im * im) / Length);
        }
        return all;
    }

    /// <summary>The peak of what a grip played in the last 60 ms. A stream
    /// that has ended plays nothing.</summary>
    private float Loudest(bool right)
    {
        long now = MediaClock.Now;
        return _pad.Played.TakeLast(800).Where(s => s.Time > now - 60 * MediaClock.Millisecond)
            .Select(s => Math.Abs(right ? s.Right : s.Left)).DefaultIfEmpty(0f).Max();
    }

    /// <summary>The rumble calls SDL got: low, high, milliseconds.</summary>
    private static (int Low, int High, uint Ms)[] Calls(HeldRumbleRenewalTests.Rig sdl)
        => sdl.Main.Select(m => ((int)m.A, (int)m.B, m.Ms)).ToArray();

    private int[] ModesAskedFor => _pad.Reports.Where(r => r[0] == 0x86 && r[1] == 2).Select(r => (int)r[3]).Distinct().ToArray();

    // ── The tests ──

    [Theory]
    [InlineData(Cable, 0)]
    [InlineData(Bluetooth, 9)]
    [InlineData(Puck, 8)]
    public void AGamesHaptics_ReachTheGripsTheyWereMadeFor_WithNothingSet(int product, int mode)
    {
        var (device, _) = Plug(product);
        Ready(device);
        // The pad was asked, and nothing plays before there is something to
        // feel.
        Assert.Equal(0, _pad.Packets);
        Assert.All(_pad.Reports, r => Assert.Equal(0x86, r[0]));

        using (new Game(160, .5, 320, .3))
            Until(() => Strongest(false, 160) > .45 && Strongest(true, 320) > .27, "the game's haptics");
        _output.WriteLine(_pad.ToString());
        Assert.InRange(Strongest(false, 160), .45, .55);
        Assert.InRange(Strongest(true, 320), .27, .33);
        Assert.True(Usual(true, 160) < .03, "the left grip's tone came out of the right one");
        Assert.True(Usual(false, 320) < .03, "the right grip's tone came out of the left one");
        Assert.Equal(new[] { mode }, ModesAskedFor);
        Assert.All(_pad.Reports.Where(r => r[0] == 0x86), r => Assert.Equal(2, r[2]));
    }

    [Fact]
    public void AGamesHaptics_StartWhenItsTransferArrives_AndDoNotComeAgainAtItsEnd()
    {
        var (device, _) = Plug(Cable);
        Ready(device);
        var audio = PersonaFeedOwnershipTests.Audio();
        var feed = AudioPassthroughService.RegisterPersonaFeed(new AudioPassthroughService.PersonaOwner(), Slot, audio);
        try
        {
            // 10 ms of a tone on the two haptic channels.
            var pcm = new byte[480 * 8];
            for (int i = 0; i < 480; i++)
            {
                short value = (short)(16000 * Math.Sin(2 * Math.PI * 200 * i / 48000));
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 8 + 4), value);
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 8 + 6), value);
            }
            void Play(string field, Func<bool> done)
            {
                using var wait = new MediaWait();
                long next = MediaClock.Now, end = next + 5 * MediaClock.Second;
                while (!done() && MediaClock.Now < end)
                {
                    PersonaFeedOwnershipTests.Raise(audio, field, pcm);
                    wait.Until(next += 10 * MediaClock.Millisecond);
                }
            }

            int ends = 0;
            Play("FramesReceived", () => ++ends > 30);
            Assert.Equal(0, _pad.Packets);
            Play("_framesSubmitted", () => Strongest(false, 200) > .45);
            Assert.InRange(Strongest(false, 200), .45, .55);
            Assert.InRange(Strongest(true, 200), .45, .55);

            AudioPassthroughService.RetirePersonaFeed(feed);
            Assert.Null(typeof(HIDMaestro.HMAudioOutput).GetField("_framesSubmitted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(audio.Output));
        }
        finally
        {
            AudioPassthroughService.RetirePersonaFeed(feed);
            AudioPassthroughService.DrainRetiredPersonaFeeds();
        }
    }

    [Fact]
    public void ARumbleInForce_MovesIntoTheStream_AndEveryLevelAfterIt()
    {
        var (_, sdl) = Plug(Bluetooth, rumble: 50000);
        Until(() => GripsHaveTheRumble(sdl), "the grips take the rumble over");
        Until(() => Loudest(right: false) > .2f, "the level that was in force");
        // SDL was told to stop its own, once, and nothing since.
        Assert.Equal(new[] { (50000, 0, uint.MaxValue), (0, 0, 0u) }, Calls(sdl));

        sdl.Device.SetRumble(0, 60000);
        Until(() => Loudest(right: true) > .15f && Loudest(right: false) < .02f, "the light motor's level alone");
        sdl.Device.SetRumble(0, 0);
        Until(() => Loudest(right: true) < .01f, "its end");
        Assert.Equal(2, sdl.Main.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TheRumble_StaysThePadsOwn_WhenTheUserSaysSo_OrThePadNeverAnswered(bool answers, bool steady)
    {
        _pad = new Pad { Answer = answers ? Taken : null };
        _grips = _grips with { SteadyRumble = steady };
        var (device, sdl) = Plug(Bluetooth);
        Ready(device);
        sdl.Device.SetRumble(50000, 0);
        using (new Game(160, .5, 160, .5))
            Until(() => Strongest(false, 160) > .45, "the game's haptics");
        Assert.False(GripsHaveTheRumble(sdl));
        Assert.Equal((50000, 0, uint.MaxValue), Assert.Single(Calls(sdl)));
        Assert.True(Usual(false, 50) < .05, "the rumble also came out of the stream");
    }

    /// <summary>SDL's rumble report with a side at zero empties that grip's
    /// buffer. The stream hears of it and starts over in the silence that
    /// follows.</summary>
    [Fact]
    public void TheEndOfThePadsOwnRumble_StartsTheStreamOver()
    {
        _grips = _grips with { SteadyRumble = false };
        var (device, sdl) = Plug(Bluetooth);
        Ready(device);
        using (new Game(160, .5, 160, .5))
            Until(() => Strongest(false, 160) > .45, "the game's haptics");
        int Starts() => _pad.Reports.Count(r => r[0] == 0x86 && r[1] == 2);
        // A stream whose thread woke late starts over as well, so once
        // would not say much.
        for (int time = 1; time <= 5; time++)
        {
            int before = Starts();
            sdl.Device.SetRumble(50000, 0);
            sdl.Device.SetRumble(0, 0);
            Until(() => Starts() > before, $"new start {time} of the stream");
        }
        Assert.False(GripsHaveTheRumble(sdl));
    }

    [Fact]
    public void SteadyRumble_ComesAndGoesWithItsSwitch()
    {
        var (_, sdl) = Plug(Cable);
        Until(() => GripsHaveTheRumble(sdl), "the grips take the rumble over");
        sdl.Device.SetRumble(40000, 0);
        Until(() => Loudest(right: false) > .15f, "the rumble in the grips");
        Assert.Empty(sdl.Main);

        _grips = _grips with { SteadyRumble = false };
        Until(() => sdl.Main.Count == 1, "the pad's own rumble");
        Assert.Equal((40000, 0, uint.MaxValue), Calls(sdl)[0]);
        Until(() => Loudest(right: false) < .01f, "silence in the stream");

        _grips = _grips with { SteadyRumble = true };
        Until(() => Loudest(right: false) > .15f, "the rumble in the grips again");
        Assert.Equal((0, 0, 0u), Calls(sdl)[^1]);
    }

    [Theory]
    [InlineData(Cable, new[] { 0 })]
    [InlineData(Puck, new[] { 8, 9 })]
    public void APadThatSaysNo_KeepsItsTones_AndItsOwnRumble(int product, int[] asked)
    {
        _pad = new Pad { Answer = Refused };
        var (_, sdl) = Plug(product);
        using (new Game(160, .5, 160, .5))
            Until(() => _pad.Reports.Any(r => r[0] == 0x83), "a tone for the game's haptics");
        Assert.Equal(asked, ModesAskedFor);
        Assert.Equal(0, _pad.Packets);
        Assert.False(GripsHaveTheRumble(sdl));
    }

    [Fact]
    public void ABluetoothPadWithoutTheStream_IsAskedThreeTimes_AndClicksMeanwhile()
    {
        _pad = new Pad { TakesNoOrders = true };
        var (device, sdl) = Plug(Bluetooth);
        Until(() => _pad.FailedOrders == 1, "the first question");
        HapticToneService.QueueTouchpadClick(device.InstanceGuid, 1, 1f);
        Until(() => _pad.Reports.Any(r => r[0] == 0x82 && r[1] == 1 && r[2] == 2), "the click");
        Assert.True(_pad.FailedOrders < 3, "the click waited for the last question");

        using (new Game(160, .5, 160, .5))
            Until(() => _pad.Reports.Any(r => r[0] == 0x83), "a tone for the game's haptics");
        Assert.Equal(3, _pad.FailedOrders);
        Assert.Equal(0, _pad.Packets);
        Assert.False(GripsHaveTheRumble(sdl));
    }

    [Theory]
    [InlineData(Puck, 8)]
    [InlineData(Bluetooth, 9)]
    public void AFormatThatDoesNotGetThrough_GivesWayToTheNext_AndThenToTones(int product, int lost)
    {
        _pad = new Pad { LosesModes = [lost] };
        var (_, sdl) = Plug(product);
        using (new Game(160, .5, 160, .5))
        {
            if (product == Puck)
            {
                Until(() => Strongest(false, 160) > .45, "the game's haptics in the narrow format");
                Assert.Equal(new[] { 8, 9 }, ModesAskedFor);
                Assert.True(GripsHaveTheRumble(sdl));
                return;
            }
            Until(() => _pad.Reports.Any(r => r[0] == 0x83), "a tone for the game's haptics");
        }
        Assert.Equal(0, _pad.Packets);
        Assert.False(GripsHaveTheRumble(sdl));
    }

    [Fact]
    public void ATouchpadsClick_PlaysBesideTheStream_WhichGoesOn()
    {
        var (device, _) = Plug(Bluetooth);
        Ready(device);
        using var game = new Game(160, .5, 160, .5);
        Until(() => Loudest(right: false) > .4f, "the game's haptics");
        // A PC that stands still for a moment starts the stream over, click
        // or no click. So one click of five has to pass without that.
        bool wentOn = false;
        for (int i = 0; i < 5 && !wentOn; i++)
        {
            int before = _pad.Reports.Length;
            HapticToneService.QueueTouchpadClick(device.InstanceGuid, 0, 1f);
            Until(() => _pad.Reports.Skip(before).Any(r => r[0] == 0x82), "the click");
            Assert.Equal(new byte[] { 0x82, 0, 2, 6 }, _pad.Reports.Skip(before).First(r => r[0] == 0x82)[..4]);
            int packets = _pad.Packets;
            Until(() => _pad.Packets >= packets + 20, "the packets after it");
            wentOn = _pad.Reports.Skip(before).All(r => r[0] == 0x82);
        }
        Assert.True(wentOn, "every click started the stream over");
    }

    // A vibration of 80 Hz at full strength (type 0x06: frequency, strength,
    // start).
    private static readonly byte[] Vibration = [0x06, 80, 128, 0, 0, 0, 0, 0, 0, 0, 0];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATriggerEffect_IsFeltInTheGripOnItsSide_WhileTheTriggerIsPulled(bool raw)
    {
        var (device, _) = Plug(Cable);
        device.ForceRawJoystickMode = raw;
        ITriggerEffectPad triggers = null;
        Until(() => (triggers = HapticToneService.TriggerPadOf(device.InstanceGuid)) != null, "the pad takes trigger effects");
        Assert.False(triggers.MovesTriggers);
        triggers.SetTriggerBlock(right: false, Vibration, ours: false);
        Pull(device, 0, 0);
        Thread.Sleep(100);
        Assert.Empty(_pad.Played);

        Pull(device, 65535, 0);
        Until(() => Strongest(false, 80) > .1, "the vibration");
        _output.WriteLine($"left={Strongest(false, 80):F3} right={Strongest(true, 80):F3} {_pad}");
        Assert.Equal(0, Strongest(true, 80), 3);

        Pull(device, 0, 0);
        Until(() => Loudest(right: false) < .01f, "its end with the pull's");

        _grips = _grips with { TriggerPercent = 0 };
        Until(() => HapticToneService.TriggerPadOf(device.InstanceGuid) == null, "a strength of 0 turns them off");
    }

    /// <summary>A game sets a trigger effect once, and it holds until the game
    /// sets another, as on a DualSense. The effects pass hands it on, and goes
    /// on by itself only as long as there is one.</summary>
    [Fact]
    public void AGamesTriggerEffect_ComesThroughTheEffectsPass_AndGoesWhenTheGameEndsIt()
    {
        var (device, _) = Plug(Cable);
        using var effects = Effects(device, new DeviceSlotConfig());
        Assert.False(GoesOn(effects));
        Pull(device, 0, 65535);
        GameSets(right: true, Vibration);
        Until(() => Strongest(true, 80) > .1, "the game's vibration");
        Assert.Equal(0, Strongest(false, 80), 3);
        Assert.True(GoesOn(effects));

        // An off stands for a tenth of a second before it counts, and
        // nothing but the timer's ticks brings the pass that ends it.
        GameSets(right: true, 0x05);
        Until(() =>
        {
            if (!GoesOn(effects)) return true;
            Tick(effects);
            return false;
        }, "the pass at rest");
        Until(() => Loudest(right: true) < .01f, "its end");
    }

    /// <summary>The triggers of this pad do not move. Xbox trigger rumble and
    /// the steering lock's cues have rows of their own that bring them to the
    /// motors, so they stay off the triggers here, where they would be felt
    /// twice. What the user set for a trigger is felt.</summary>
    [Fact]
    public void XboxTriggerRumble_AndTheSteeringLock_StayOffTheTriggers()
    {
        var (device, _) = Plug(Cable);
        UserEffectsDispatcher.SlotImpulseTriggerForDeviceProvider = (_, _) => (255, 255);
        UserEffectsDispatcher.SteeringTriggerVibProvider = _ => 1f;
        UserEffectsDispatcher.SteeringAtResistanceProvider = _ => 1f;
        var config = new DeviceSlotConfig();
        using var effects = Effects(device, config);
        Pull(device, 65535, 65535);
        effects.ApplyOnce();
        Thread.Sleep(200);
        Assert.Empty(_pad.Played);

        config.RightTriggerMode = AdaptiveTriggerMode.Vibration;
        effects.ApplyOnce();
        Until(() => Loudest(right: true) > .05f, "the user's own effect");
        Assert.Equal(0f, Loudest(right: false));
        Until(() => !GoesOn(effects), "a pass that holds nothing of a game's rests");
    }

    /// <summary>A game mod's trigger effect (#529) plays as a game's does, and
    /// the Devices page says whose it is.</summary>
    [Fact]
    public void AGameModsTriggerEffect_IsFelt_AndTheDevicesPageSaysSo()
    {
        var (device, _) = Plug(Cable);
        using var effects = Effects(device, new DeviceSlotConfig());
        GameModEffects.OrderedSlotsOverrideForTest = () => [Slot];
        Pull(device, 65535, 0);
        Assert.Equal(string.Empty, InputService.GameModDeviceLine(device));
        // The mod's first controller, its left trigger, a custom effect of
        // DSX: vibrate, at 80 Hz and full strength.
        var instructions = GameModProtocol.Parse(Encoding.ASCII.GetBytes(
            "{\"instructions\":[{\"type\":1,\"parameters\":[0,1,12,9,80,128,0,0,0,0,0]}]}"));
        Assert.NotNull(instructions);
        foreach (var instruction in instructions)
            GameModEffects.Apply(instruction, new GameModSender(40000, 0, "Mod.exe", null, Environment.TickCount64));
        effects.ApplyOnce();
        Until(() => Strongest(false, 80) > .1, "the mod's vibration");
        Assert.Equal(string.Format(Strings.Instance.Devices_GameModTriggers_Format, "Mod.exe"), InputService.GameModDeviceLine(device));
    }

    [Fact]
    public void TheSwitchAndTheGain_ActWhileAGamePlays()
    {
        var (device, _) = Plug(Cable);
        Ready(device);
        using var game = new Game(160, .5, 160, .5);
        Until(() => Loudest(right: false) is > .45f and < .55f, "the game's haptics");
        _haptics = (false, 100);
        Until(() => !HapticToneService.RendersPersonaHaptics(Slot, device.InstanceGuid), "the switch");
        Until(() => Loudest(right: false) < .01f, "silence");
        _haptics = (true, 50);
        Until(() => Loudest(right: false) is > .22f and < .28f, "the haptics at half their strength");
    }

    [Fact]
    public void AMacrosSound_AndTheTestButton_PlayAndEnd()
    {
        var (device, _) = Plug(Cable);
        Ready(device);
        foreach (var mixer in HapticToneService.GetSlotSinkMixers(Slot)) mixer.AddMixerInput(new Beep(180, .5f));
        Until(() => Strongest(false, 180) > .35 && Strongest(true, 180) > .35, "the sound");
        Until(() => Loudest(right: false) < .01f, "the sound's end");
        Assert.True(HapticToneService.TriggerTestTone(device.InstanceGuid, 320, 400));
        Until(() => Strongest(false, 320) > .7 && Strongest(true, 320) > .7, "the Test button's tone");
        Until(() => Loudest(right: false) < .01f, "the tone's end");
    }

    [Fact]
    public void ALinkedPcsTone_PlaysOnAPadThatHasNoSlotHere()
    {
        var (device, _) = Plug(Cable, assigned: false);
        Assert.Empty(_pad.Reports);
        HapticToneService.ApplyRemoteTone(device, 240, .5f);
        Until(() => Strongest(false, 240) > .45 && Strongest(true, 240) > .45, "the tone");
        HapticToneService.ApplyRemoteTone(device, 0, 0);
        Until(() => Loudest(right: false) < .01f, "its end");
    }

    [Fact]
    public void APadThatLeaves_IsStoppedLast_AndSdlGoesOnWithTheRumble()
    {
        var (device, sdl) = Plug(Cable);
        Until(() => GripsHaveTheRumble(sdl), "the grips take the rumble over");
        sdl.Device.SetRumble(50000, 0);
        Until(() => Loudest(right: false) > .2f, "the rumble");
        Assert.Empty(sdl.Main);
        lock (SettingsManager.UserDevices.SyncRoot) device.IsOnline = false;
        HapticToneService.Reconcile();
        Assert.Equal(new byte[] { 0x86, 1, 2, 0 }, _pad.Reports[^1][..4]);
        Assert.Equal((50000, 0, uint.MaxValue), Assert.Single(Calls(sdl)));
        Assert.False(GripsHaveTheRumble(sdl));
        Assert.Null(HapticToneService.TriggerPadOf(device.InstanceGuid));
        Assert.False(HapticToneService.RendersPersonaHaptics(Slot, device.InstanceGuid));
    }
}
