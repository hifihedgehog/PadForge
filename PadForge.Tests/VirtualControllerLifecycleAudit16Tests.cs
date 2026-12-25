using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Threading;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// Step 5's virtual controller lifecycle: what a reorder moves with a reused
/// controller, and what a submit that throws on every pass raises.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class VirtualControllerLifecycleAudit16Tests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Guid DevGuid = new("5a1e0016-0000-4000-8000-00000000f00d");

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
    private readonly System.Collections.Generic.List<InputManager> _managers = new();

    public void Dispose()
    {
        foreach (var im in _managers)
            typeof(InputManager).GetMethod("DestroyAllVirtualControllers", Private)!.Invoke(im, null);
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
    }

    private static T Field<T>(InputManager im, string name)
        => (T)typeof(InputManager).GetField(name, Private)!.GetValue(im)!;

    private static HMaestroVirtualController Hm(string profile, int pad)
    {
        // Managed state only. Connect is never called.
        var vc = (HMaestroVirtualController)RuntimeHelpers.GetUninitializedObject(typeof(HMaestroVirtualController));
        typeof(HMaestroVirtualController).GetField("_dispatcherLock", Private)!.SetValue(vc, new object());
        typeof(HMaestroVirtualController).GetField("_profile", Private)!.SetValue(vc,
            new HMProfileBuilder().Id(profile).Vid(0xCAFE).Pid(1).Build());
        typeof(HMaestroVirtualController).GetField("_type", Private)!.SetValue(vc, VirtualControllerType.Extended);
        typeof(HMaestroVirtualController).GetProperty(nameof(HMaestroVirtualController.IsConnected))!.SetValue(vc, true);
        vc.FeedbackPadIndex = pad;
        return vc;
    }

    /// <summary>Seeds a pad as PublishExtendedApplied leaves it: every
    /// applied value is the one the slot asked for.</summary>
    private static void Publish(InputManager im, int pad, IVirtualController vc)
    {
        Field<IVirtualController[]>(im, "_virtualControllers")[pad] = vc;
        Field<string[]>(im, "_extendedAppliedProductString")[pad] = im.SlotOemOverrideLabel[pad];
        Field<CustomControllerLayout[]>(im, "_extendedAppliedLayout")[pad] = im.SlotCustomLayouts[pad];
        Field<bool[]>(im, "_extendedAppliedFfbEnabled")[pad] = im.SlotExtendedFfbEnabled[pad];
        Field<bool[]>(im, "_extendedAppliedCustomize")[pad] = im.SlotExtendedCustomize[pad];
        Field<int[]>(im, "_extendedAppliedVendorId")[pad] = im.SlotExtendedVendorId[pad];
        Field<int[]>(im, "_extendedAppliedProductId")[pad] = im.SlotExtendedProductId[pad];
    }

    private static bool Changed(InputManager im, int pad)
        => (bool)typeof(InputManager).GetMethod("ExtendedConfigurationChanged", Private)!.Invoke(im, new object[] { pad })!;

    /// <summary>A same-profile reorder reuses a controller, and every value
    /// it was built with goes with it, the Customize flag among them. Pads A
    /// and B on profile P with Customize on, C on profile Q: A, B, C to B, C,
    /// A reuses A's controller for B and destroys B's and C's, which resets
    /// B's applied Customize. A's controller then landed on B with every
    /// applied value but Customize, and the next pass rebuilt it for a change
    /// no one made.</summary>
    [Fact]
    public void ASameProfileReorderMovesTheAppliedCustomizeWithTheController()
    {
        const int a = 9, b = 10, c = 11;
        var im = new InputManager();
        _managers.Add(im);
        foreach (int pad in new[] { a, b, c })
        {
            im.SlotControllerTypes[pad] = VirtualControllerType.Extended;
            im.SlotExtendedCustomize[pad] = true;
            im.SlotOemOverrideLabel[pad] = "Probe pad";
        }
        im.SlotProfileIds[a] = im.SlotProfileIds[b] = "reorder-probe-p";
        im.SlotProfileIds[c] = "reorder-probe-q";
        var vcA = Hm("reorder-probe-p", a);
        Publish(im, a, vcA);
        Publish(im, b, Hm("reorder-probe-p", b));
        Publish(im, c, Hm("reorder-probe-q", c));
        Assert.False(Changed(im, a));
        Assert.False(Changed(im, b));

        im.RerouteVirtualControllersForReorder(VirtualControllerType.Extended,
            new[] { a, b, c }, new[] { b, c, a });

        Assert.Same(vcA, Field<IVirtualController[]>(im, "_virtualControllers")[b]);
        Assert.True(Field<bool[]>(im, "_extendedAppliedCustomize")[b]);
        Assert.False(Changed(im, b));
        Assert.False(Field<bool[]>(im, "_extendedAppliedCustomize")[a]);
    }

    private const string PadP = "reorder-probe-p", PadQ = "reorder-probe-q";

    /// <summary>A controller as the thread that made it hands it to the
    /// publication: registered on <paramref name="pad"/>.</summary>
    private static HMaestroVirtualController Registered(InputManager im, string profile, int pad)
    {
        var vc = Hm(profile, pad);
        typeof(HMaestroVirtualController).GetField("_deckLock", Private)!.SetValue(vc, new object());
        vc.RegisterFeedbackCallback(pad, im.VibrationStates);
        return vc;
    }

    /// <summary>A pad with a published controller, its game rumbling at
    /// <paramref name="left"/>.</summary>
    private static HMaestroVirtualController Rumbling(InputManager im, string profile, int pad, ushort left)
    {
        im.SlotControllerTypes[pad] = VirtualControllerType.Extended;
        im.SlotProfileIds[pad] = profile;
        var vc = Registered(im, profile, pad);
        im.VibrationStates[pad] = vc.Motors;
        Publish(im, pad, vc);
        GameRumble(vc, left);
        return vc;
    }

    /// <summary>The game's rumble as the output handler takes it: a Steam
    /// Deck's 0xEB, which needs no device.</summary>
    private static void GameRumble(HMaestroVirtualController vc, ushort left)
    {
        var report = new byte[64];
        report[0] = 0xEB;
        report[5] = (byte)left;
        report[6] = (byte)(left >> 8);
        vc.DecodeDeckFeature(report, vc.Motors);
    }

    private static ushort Left(InputManager im, int pad) => im.VibrationStates[pad].LeftMotorSpeed;

    /// <summary>A rumble that runs while two controllers change places goes
    /// with its controller. It used to stay on the old slot, where the game
    /// that set it could not stop it, and a game with one player never
    /// writes to the controller that slot has now.</summary>
    [Fact]
    public void AReorderMovesARunningRumbleWithItsController()
    {
        const int a = 9, b = 10;
        var im = new InputManager();
        _managers.Add(im);
        var vcA = Rumbling(im, PadP, a, 40000);
        Rumbling(im, PadP, b, 0);
        var set = im.VibrationStates[a];
        set.HasDirectionalData = true;
        set.SignedMagnitude = 5000;

        im.RerouteVirtualControllersForReorder(VirtualControllerType.Extended,
            new[] { a, b }, new[] { b, a });

        Assert.Same(vcA, Field<IVirtualController[]>(im, "_virtualControllers")[b]);
        Assert.Equal((0, 40000), ((int)Left(im, a), (int)Left(im, b)));
        Assert.False(im.VibrationStates[a].HasDirectionalData);
        // A test rumble's stop holds the object it wrote to.
        Assert.Same(set, im.VibrationStates[b]);

        GameRumble(vcA, 0);
        Assert.Equal((0, 0), ((int)Left(im, a), (int)Left(im, b)));
    }

    /// <summary>A, B, C to B, C, A with C on another profile: A's controller
    /// goes to B with its rumble, and B's and C's are destroyed. No slot keeps
    /// a rumble whose controller is gone or went elsewhere.</summary>
    [Fact]
    public void AReorderThatDestroysControllersLeavesNoRumbleBehind()
    {
        const int a = 9, b = 10, c = 11;
        var im = new InputManager();
        _managers.Add(im);
        var vcA = Rumbling(im, PadP, a, 10000);
        Rumbling(im, PadP, b, 20000);
        Rumbling(im, PadQ, c, 30000);

        im.RerouteVirtualControllersForReorder(VirtualControllerType.Extended,
            new[] { a, b, c }, new[] { b, c, a });

        Assert.Same(vcA, Field<IVirtualController[]>(im, "_virtualControllers")[b]);
        Assert.Equal((0, 10000, 0), ((int)Left(im, a), (int)Left(im, b), (int)Left(im, c)));
        GameRumble(vcA, 0);
        Assert.Equal(0, Left(im, b));
    }

    /// <summary>A controller comes with the motors its game sets, and at
    /// its publication they become the slot's, whichever the slot had until
    /// then.</summary>
    [Fact]
    public void AControllerPublishedAfterAReorderStillReachesItsSlot()
    {
        const int pad = 9;
        var im = new InputManager();
        _managers.Add(im);
        im.SlotControllerTypes[pad] = VirtualControllerType.Extended;
        im.SlotProfileIds[pad] = PadP;
        var vc = Registered(im, PadP, pad);
        im.VibrationStates[pad] = new Vibration();

        Assert.True(im.TryPublishCreatedController(pad, vc, out var prior, out _));
        Assert.Null(prior);
        GameRumble(vc, 40000);
        Assert.Equal(40000, Left(im, pad));
    }

    /// <summary>A slot's controller is made on a thread of its own, and a
    /// reorder can put another controller on that slot while the new one
    /// registers. Each of the two shakes its own slot alone. With one set of
    /// motors between them, either game would shake both slots.</summary>
    [Fact]
    public void AControllerMadeWhileAnotherPassesThroughItsSlot_RumblesAlone()
    {
        const int pad = 9, next = 10;
        ArrangeActiveSlot(next);
        var im = new InputManager();
        _managers.Add(im);
        im.SlotControllerTypes[next] = VirtualControllerType.Extended;
        im.SlotProfileIds[next] = PadP;
        var passing = Rumbling(im, PadP, pad, 10000);
        var made = Registered(im, PadP, pad);

        im.RerouteVirtualControllersForReorder(VirtualControllerType.Extended,
            new[] { pad, next }, new[] { next, pad });
        Assert.Same(passing, Field<IVirtualController[]>(im, "_virtualControllers")[next]);
        Assert.True(im.TryPublishCreatedController(pad, made, out var prior, out _));
        Assert.Null(prior);

        GameRumble(made, 20000);
        Assert.Equal((20000, 10000), ((int)Left(im, pad), (int)Left(im, next)));
        GameRumble(passing, 0);
        Assert.Equal((20000, 0), ((int)Left(im, pad), (int)Left(im, next)));
    }

    /// <summary>A controller that finds its slot taken is disposed, which can
    /// take seconds. Nothing a program sends it until then reaches the slot,
    /// not even a 0, which would end the rumble of the controller that has the
    /// slot.</summary>
    [Fact]
    public void AControllerThatLosesItsSlot_LeavesTheSlotsRumbleAlone()
    {
        const int pad = 9;
        var im = new InputManager();
        _managers.Add(im);
        var winner = Rumbling(im, PadP, pad, 40000);
        var spare = Registered(im, PadP, pad);
        Assert.True(im.TryPublishCreatedController(pad, spare, out var prior, out _));
        Assert.Same(winner, prior);

        GameRumble(spare, 0);
        Assert.Equal(40000, Left(im, pad));
        GameRumble(spare, 10000);
        Assert.Equal(40000, Left(im, pad));
        GameRumble(winner, 0);
        Assert.Equal(0, Left(im, pad));
    }

    /// <summary>The two output handlers a registration on
    /// <paramref name="pad"/> subscribes, for a test to call as HIDMaestro
    /// does. The SDK controller they are subscribed on only holds them: its
    /// constructor never runs, so it has no device, and
    /// <paramref name="vc"/> lets go of it again.</summary>
    internal static (EventHandler<HMOutputDecodedEventArgs> Decoded, Action<HMController, HMOutputPacket> Received)
        OutputHandlers(HMaestroVirtualController vc, int pad, Vibration[] motors)
    {
        var sdk = (HMController)RuntimeHelpers.GetUninitializedObject(typeof(HMController));
        var controller = typeof(HMaestroVirtualController).GetField("_controller", Private)!;
        controller.SetValue(vc, sdk);
        vc.RegisterFeedbackCallback(pad, motors);
        controller.SetValue(vc, null);
        T Subscribed<T>(string name) => (T)typeof(HMController).GetField(name, Private)!.GetValue(sdk)!;
        return (Subscribed<EventHandler<HMOutputDecodedEventArgs>>(nameof(HMController.OutputDecoded)),
            Subscribed<Action<HMController, HMOutputPacket>>(nameof(HMController.OutputReceived)));
    }

    /// <summary>A report's decoded fields. The first look for
    /// <paramref name="at"/> runs <paramref name="step"/> before it answers,
    /// as another thread can run between two lines of the handler.</summary>
    private sealed class Fields(string at = null, Action step = null)
        : Dictionary<string, object>, IReadOnlyDictionary<string, object>
    {
        private Action _step = step;

        bool IReadOnlyDictionary<string, object>.TryGetValue(string key, out object value)
        {
            if (key == at) Interlocked.Exchange(ref _step, null)?.Invoke();
            return TryGetValue(key, out value);
        }
    }

    private static HMOutputDecodedEventArgs Decoded(Fields fields, int size = 8)
    {
        fields["leftMotor"] = (byte)200;
        fields["rightMotor"] = (byte)100;
        return new HMOutputDecodedEventArgs { Fields = fields, RawBytes = new byte[size] };
    }

    /// <summary>A game's rumble is in the output handler while the slot's
    /// controller is taken away, and the handler writes it after that. The
    /// slot is at rest all the same. In motors the slot still has, the rumble
    /// would stay on until the slot's next controller gets one of its
    /// own.</summary>
    [Fact]
    public void ARumbleThatArrivesWhileItsControllerGoes_LeavesTheSlotAtRest()
    {
        const int pad = 9;
        var im = new InputManager();
        _managers.Add(im);
        im.SlotControllerTypes[pad] = VirtualControllerType.Extended;
        im.SlotProfileIds[pad] = PadP;
        var vc = Hm(PadP, pad);
        var game = OutputHandlers(vc, pad, im.VibrationStates).Decoded;
        Assert.True(im.TryPublishCreatedController(pad, vc, out _, out _));

        game(null, Decoded(new Fields()));
        var set = im.VibrationStates[pad];
        Assert.Equal((200 * 257, 100 * 257), ((int)set.LeftMotorSpeed, (int)set.RightMotorSpeed));
        set.LeftTriggerMotorSpeed = set.RightTriggerMotorSpeed = 9000;
        set.HasDirectionalData = set.HasConditionData = true;
        set.SignedMagnitude = 5000;
        set.DeviceGain = 100;

        game(null, Decoded(new Fields("leftMotor", () => im.DestroyVirtualControllerAsync(pad))));

        Assert.Null(Field<IVirtualController[]>(im, "_virtualControllers")[pad]);
        var rest = im.VibrationStates[pad];
        Assert.Equal((0, 0, 0, 0), ((int)rest.LeftMotorSpeed, (int)rest.RightMotorSpeed,
            (int)rest.LeftTriggerMotorSpeed, (int)rest.RightTriggerMotorSpeed));
        Assert.False(rest.HasDirectionalData || rest.HasConditionData);
        Assert.Equal((0, 255), ((int)rest.SignedMagnitude, (int)rest.DeviceGain));
    }

    /// <summary>A reorder takes a virtual DualSense's lane away while a frame
    /// of its game is in the output handler. The frame keeps its motors. A
    /// second read of the lane would find none and end the handler there, the
    /// motors unwritten.</summary>
    [Fact]
    public void AFrameThatMeetsAReorder_KeepsItsMotors()
    {
        const int pad = 9, next = 10;
        var profile = HMaestroProfileCatalog.GetProfileById("dualsense");
        var vc = new HMaestroVirtualController((HMContext)RuntimeHelpers.GetUninitializedObject(typeof(HMContext)),
            profile, VirtualControllerType.PlayStation);
        // A lane that is never started: it has no thread and writes nothing.
        var lane = typeof(HMaestroVirtualController).GetField("_ds5Dispatcher", Private)!;
        lane.SetValue(vc, new DualSensePassthroughDispatcher(pad));
        try
        {
            var game = OutputHandlers(vc, pad, Enumerable.Range(0, InputManager.MaxPads).Select(_ => new Vibration()).ToArray()).Decoded;
            var fields = new Fields("effectPayload", () => vc.RetargetToPad(next, null))
            {
                ["validFlag0"] = (byte)0x03,
                ["effectPayload"] = new byte[47],
            };
            game(null, Decoded(fields, profile.ExtendedOutputReport.Size));

            Assert.Null(lane.GetValue(vc));
            Assert.Equal(next, vc.FeedbackPadIndex);
            Assert.Equal((200 * 257, 100 * 257), ((int)vc.Motors.LeftMotorSpeed, (int)vc.Motors.RightMotorSpeed));
        }
        finally
        {
            (lane.GetValue(vc) as IDisposable)?.Dispose();
            vc.UnregisterFeedback();
        }
    }

    /// <summary>Both output handlers read the lane once, into a local.
    /// Another thread takes it away. The raw reports' handler does nothing
    /// between its test and its use that a test could step into, so this one
    /// reads the source.</summary>
    [Fact]
    public void EachOutputHandler_ReadsTheLaneOnce()
    {
        string src = ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "HMaestroVirtualController.cs");
        int decoded = src.IndexOf("_controller.OutputDecoded += (ctrl, e) =>", StringComparison.Ordinal);
        int received = src.IndexOf("_controller.OutputReceived += (ctrl, pkt) =>", StringComparison.Ordinal);
        Assert.True(decoded > 0 && received > decoded, "the output handlers moved");
        Assert.Single(Regex.Matches(src[decoded..received], "_ds5Dispatcher"));
        Assert.Single(Regex.Matches(src[received..], "_ds5Dispatcher"));
    }

    /// <summary>A service on this engine. It is never started.</summary>
    private static void WithService(InputManager im, Action<InputService> body)
    {
        var service = new InputService(new MainViewModel());
        var engine = typeof(InputService).GetField("_inputManager", Private)!;
        engine.SetValue(service, im);
        try { body(service); }
        finally { engine.SetValue(service, null); }
    }

    /// <summary>Presses Test on a pad and gives what its timer does when it
    /// ends, half a second later. No dispatcher runs here, so a test ends
    /// when the caller says.</summary>
    private static Action Press(InputService service, int pad, bool triggers)
    {
        var timers = (List<DispatcherTimer>)typeof(Dispatcher).GetField("_timers", Private)!.GetValue(Dispatcher.CurrentDispatcher)!;
        var before = timers.ToArray();
        if (triggers) service.SendTestImpulseTrigger(pad, null, left: true, right: false);
        else service.SendTestRumble(pad, null, left: true, right: false);
        var timer = timers.Except(before).Single();
        var end = (EventHandler)typeof(DispatcherTimer).GetField("Tick", Private)!.GetValue(timer)!;
        return () => end(timer, EventArgs.Empty);
    }

    /// <summary>What a test of the left side sets. On an Extended slot the
    /// main motor's test also pushes a wheel to one side.</summary>
    private static (int Motor, int Trigger, bool Push) Set(Vibration motors)
        => (motors.LeftMotorSpeed, motors.LeftTriggerMotorSpeed, motors.HasDirectionalData);

    private static readonly (int, int, bool) Silent = (0, 0, false);

    private static void TradePlaces(InputManager im, int a, int b)
        => im.RerouteVirtualControllersForReorder(VirtualControllerType.Extended, new[] { a, b }, new[] { b, a });

    /// <summary>Test on a slot, a reorder, and Test on that slot again, in
    /// half a second: the two set the motors of two controllers, and each
    /// ends the ones it set, wherever they are by then. The second press does
    /// not hold the end of the first off, which would leave its motors
    /// on.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ATestRumbleEndsTheMotorsItSet_AfterAReorder(bool triggers, bool andBack)
    {
        const int a = 9, b = 10;
        var on = triggers ? (0, 65535, false) : (65535, 0, true);
        var im = new InputManager();
        _managers.Add(im);
        var first = Rumbling(im, PadP, a, 0).Motors;
        var second = Rumbling(im, PadP, b, 0).Motors;
        WithService(im, service =>
        {
            Action endFirst = Press(service, a, triggers);
            TradePlaces(im, a, b);
            Action endSecond = Press(service, a, triggers);
            if (andBack) TradePlaces(im, a, b);
            Assert.Equal((on, on), (Set(first), Set(second)));

            endFirst();
            Assert.Equal((Silent, on), (Set(first), Set(second)));
            endSecond();
            Assert.Equal((Silent, Silent), (Set(first), Set(second)));
        });
    }

    /// <summary>Two tests of the same motors: the end of the older leaves the
    /// newer one alone, pressed on the same slot or, after a reorder, on the
    /// slot the motors are at now.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ANewerTestOfTheSameMotors_PlaysItsWholeLength(bool triggers, bool moved)
    {
        const int a = 9, b = 10;
        var on = triggers ? (0, 65535, false) : (65535, 0, true);
        var im = new InputManager();
        _managers.Add(im);
        var motors = Rumbling(im, PadP, a, 0).Motors;
        Rumbling(im, PadP, b, 0);
        WithService(im, service =>
        {
            Action endOlder = Press(service, a, triggers);
            if (moved) TradePlaces(im, a, b);
            Action endNewer = Press(service, moved ? b : a, triggers);

            endOlder();
            Assert.Equal(on, Set(motors));
            endNewer();
            Assert.Equal(Silent, Set(motors));
        });
    }

    /// <summary>The two output handlers write to the controller's own motors,
    /// whichever report they take, so every write is read from the
    /// source.</summary>
    [Fact]
    public void NoOutputHandlerFindsItsMotorsByPadIndex()
    {
        string src = ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "HMaestroVirtualController.cs");
        int handlers = src.IndexOf("_controller.OutputDecoded += (ctrl, e) =>", StringComparison.Ordinal);
        Assert.True(handlers > 0, "the decoded-output handler moved");
        Assert.DoesNotContain("vibrationStates", src[handlers..]);
    }

    private sealed class ThrowingPad : IVirtualController
    {
        public bool Throws = true;
        public int Submits;
        public VirtualControllerType Type => VirtualControllerType.Xbox;
        public bool IsConnected => true;
        public int FeedbackPadIndex { get; set; }
        public void Connect() { }
        public void Disconnect() { }
        public void Dispose() { }
        public void SubmitGamepadState(Gamepad state)
        {
            Submits++;
            if (Throws) throw new NotSupportedException("The driver refused the frame.");
        }
        public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates) { }
    }

    private static UserDevice ArrangeActiveSlot(int pad)
    {
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
        for (int i = 0; i < SettingsManager.SlotEnabled.Length; i++) SettingsManager.SlotEnabled[i] = true;
        SettingsManager.SlotCreated[pad] = true;
        var ud = new UserDevice
        {
            InstanceGuid = DevGuid,
            ProductName = "Refused Pad",
            IsOnline = true,
            InputState = new CustomInputState(),
        };
        lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
        lock (SettingsManager.UserSettings.SyncRoot)
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = DevGuid, MapTo = pad });
        return ud;
    }

    private static void RunStep5(InputManager im)
        => typeof(InputManager).GetMethod("UpdateVirtualDevices", Private)!.Invoke(im, null);

    /// <summary>A submit the controller refuses on every pass raises its
    /// error once, on the poll thread, and not a formatted line, a stack
    /// trace into the log and a dispatcher post on every pass. A pass whose
    /// submit goes through arms it again, and a pass with no submit does
    /// not.</summary>
    [Fact]
    public void ASubmitThatThrowsOnEveryPassRaisesItsErrorOnce()
    {
        const int pad = 3;
        var device = ArrangeActiveSlot(pad);
        var im = new InputManager();
        _managers.Add(im);
        im.SlotControllerTypes[pad] = VirtualControllerType.Xbox;
        var vc = new ThrowingPad { FeedbackPadIndex = pad };
        Field<IVirtualController[]>(im, "_virtualControllers")[pad] = vc;
        int raised = 0;
        im.ErrorOccurred += (_, _) => raised++;

        for (int i = 0; i < 5; i++) RunStep5(im);
        Assert.Equal(5, vc.Submits);
        Assert.Equal(1, raised);

        // The device drops: the first inactive pass submits the neutral
        // frame, the next ones submit nothing, and the device comes back.
        device.IsOnline = false;
        for (int i = 0; i < 3; i++) RunStep5(im);
        device.IsOnline = true;
        for (int i = 0; i < 2; i++) RunStep5(im);
        Assert.Equal(8, vc.Submits);
        Assert.Equal(1, raised);

        vc.Throws = false;
        RunStep5(im);
        vc.Throws = true;
        for (int i = 0; i < 3; i++) RunStep5(im);
        Assert.Equal(12, vc.Submits);
        Assert.Equal(2, raised);
    }
}

/// <summary>What a shutdown does with HIDMaestro's context, and a create
/// HIDMaestro's attach gate turned away.</summary>
[Collection("SettingsManagerStatics")]
public sealed class VirtualControllerShutdownAudit16Tests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Guid DevGuid = new("5a1e0016-0000-4000-8000-00000000ca7e");

    // HIDMaestro v2.4.0 UsbipDriverInstaller.HubFilter.cs:293-294, HoldHubRestartGate.
    private const string GateMessage =
        "A USB/IP root hub restart or another program's attach held HIDMaestro's attach gate for 30 s, so the device was not plugged in.";

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();

    public void Dispose()
    {
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
    }

    private static T Field<T>(InputManager im, string name)
        => (T)typeof(InputManager).GetField(name, Private)!.GetValue(im)!;

    /// <summary>A USB/IP create can wait 55 s inside HIDMaestro 2.4.0, past
    /// the 30 s Stop waited. The context leaves the field at Stop, so the
    /// next start sets up its own, and its dispose waits for a create still
    /// running: disposed under it, the create's own teardown ran on a
    /// disposed context after the shutdown overlay had gone.</summary>
    [Fact]
    public async System.Threading.Tasks.Task StopKeepsTheContextWhileACreateStillRuns()
    {
        var im = new InputManager();
        var pending = new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        Field<System.Threading.Tasks.Task[]>(im, "_pendingConnectTask")[5] = pending.Task;
        var ctxField = typeof(InputManager).GetField("_hmaestroContext", BindingFlags.Static | BindingFlags.NonPublic)!;
        var ctx = (HMContext)RuntimeHelpers.GetUninitializedObject(typeof(HMContext));
        try
        {
            var unfinished = (System.Collections.Generic.List<System.Threading.Tasks.Task>)typeof(InputManager)
                .GetMethod("AwaitPendingLifecycleTasks", Private)!.Invoke(im, new object[] { TimeSpan.FromMilliseconds(50) })!;
            Assert.Same(pending.Task, Assert.Single(unfinished));
            ctxField.SetValue(null, ctx);
            var disposed = typeof(HMContext).GetField("_disposed", Private)!;
            var dispose = (System.Threading.Tasks.Task)typeof(InputManager)
                .GetMethod("DisposeHMaestroContextOnShutdown", Private)!.Invoke(im, new object[] { unfinished })!;
            Assert.Null(ctxField.GetValue(null));
            Assert.False((bool)disposed.GetValue(ctx)!);
            Assert.False(dispose.IsCompleted);
            pending.TrySetResult(true);
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((bool)disposed.GetValue(ctx)!);
        }
        finally
        {
            ctxField.SetValue(null, null);
            pending.TrySetResult(true);
        }
        // 5 s for the root hub, 15 s for its restart, 5 s for the hub again
        // and 30 s for the attach gate (UsbipDriverInstaller.HubFilter.cs at
        // v2.4.0, :236, :396, :427, :279).
        Assert.True(InputManager.LifecycleWaitBound >= TimeSpan.FromSeconds(55));
    }

    private sealed class GateRefusedPad : IVirtualController
    {
        public VirtualControllerType Type => VirtualControllerType.Xbox;
        public bool IsConnected => false;
        public int FeedbackPadIndex { get; set; }
        public void Connect() => throw new InvalidOperationException(GateMessage);
        public void Disconnect() { }
        public void Dispose() { }
        public void SubmitGamepadState(Gamepad state) { }
        public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates) { }
    }

    private static void Step(InputManager im, int pad)
    {
        typeof(InputManager).GetMethod("UpdateVirtualDevices", Private)!.Invoke(im, null);
        Field<System.Threading.Tasks.Task[]>(im, "_pendingConnectTask")[pad]?.Wait(5000);
    }

    /// <summary>A create the attach gate turned away failed for a wait on
    /// another party that ends by itself. It tries once more after the hold
    /// with nothing about the slot changed, and a second refusal stays
    /// failed until something does.</summary>
    [Fact]
    public void ACreateTheAttachGateTurnedAwayRetriesOnceAfterTheHold()
    {
        const int pad = 4;
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
        for (int i = 0; i < SettingsManager.SlotEnabled.Length; i++) SettingsManager.SlotEnabled[i] = true;
        SettingsManager.SlotCreated[pad] = true;
        var ud = new UserDevice { InstanceGuid = DevGuid, ProductName = "Gate Pad", IsOnline = true, InputState = new CustomInputState() };
        lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
        lock (SettingsManager.UserSettings.SyncRoot)
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = DevGuid, MapTo = pad });

        var im = new InputManager();
        im.SlotControllerTypes[pad] = VirtualControllerType.Xbox;
        int creates = 0;
        im.HMaestroCreateForTest = (_, _) => { System.Threading.Interlocked.Increment(ref creates); return new GateRefusedPad(); };
        im.CreateGateRetryHoldMs = long.MaxValue / 4;

        for (int i = 0; i < 10; i++) Step(im, pad);
        Assert.Equal(1, creates);
        Assert.True(im.IsVirtualControllerCreateFailed(pad));

        im.CreateGateRetryHoldMs = 0;
        for (int i = 0; i < 10; i++) Step(im, pad);
        Assert.Equal(2, creates);
        Assert.True(im.IsVirtualControllerCreateFailed(pad));
    }
}

/// <summary>The precision touchpad reader leaves HIDMaestro's own devices
/// out, as the Raw Input listener and the tablet reader do.</summary>
public sealed class PrecisionTouchpadOwnDeviceTests
{
    [Fact]
    public void AHidMaestroTouchpadIsNeverListed()
    {
        const string own = @"\\?\HID#HIDMAESTRO&VID_045E&PID_0B13#2&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        const string real = @"\\?\HID#VID_06CB&PID_CE26&Col02#5&2f8d3a1&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        using var reader = new PrecisionTouchpadReader(path => path.Contains("HIDMAESTRO", StringComparison.OrdinalIgnoreCase));
        Assert.False(reader.AdmitDevice((IntPtr)0x1601, new PrecisionTouchpadReader.PtpDeviceState { DevicePath = own }));
        Assert.True(reader.AdmitDevice((IntPtr)0x1602, new PrecisionTouchpadReader.PtpDeviceState { DevicePath = real }));
        Assert.Equal(new[] { real }, reader.GetDevices().Select(d => d.path));
    }
}
