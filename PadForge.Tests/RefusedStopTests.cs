using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Common.Input.Flydigi;
using PadForge.Engine;
using PadForge.Engine.Common.BlissBox;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A pad can refuse a write for a moment. A stop it refused leaves its motors
/// running, and a level of a game on another PC comes once, so both go to the
/// pad again after a short pause, until it has taken them. The pads here are
/// one SDL drives, a PlayStation converter and a set of pedals PadForge writes
/// itself, and two whose writers reach nothing.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class RefusedStopTests : IDisposable
{
    const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;

    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly bool[] created = SettingsManager.SlotCreated, enabled = SettingsManager.SlotEnabled;
    readonly Func<UserDevice, string> resolver = XboxImpulseHidWriter.Resolver;
    readonly bool blissBox = BlissBoxApi.Enabled;
    readonly List<Pad> pads = new();

    public RefusedStopTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
        SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
        SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
        XboxImpulseHidWriter.Resolver = static _ => null;
    }

    public void Dispose()
    {
        foreach (var pad in pads) pad.PeerLeaves();
        SettingsManager.UserSettings = settings;
        SettingsManager.UserDevices = devices;
        SettingsManager.SlotCreated = created;
        SettingsManager.SlotEnabled = enabled;
        XboxImpulseHidWriter.Resolver = resolver;
        XboxImpulseHidWriter.InvalidateCachedTargets();
        BlissBoxApi.Enabled = blissBox;
    }

    public enum Kind { Sdl, Converter, Pedals, Xbox, BlissBox, Triggers, Flydigi }

    /// <summary>A device with two motors, whose driver takes a level or
    /// refuses it.</summary>
    public class Motors : DispatchProxy
    {
        internal Pad Owner;
        /// <summary>The pad was opened anew, and this one reaches it no
        /// more.</summary>
        internal bool Closed;

        protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
        {
            "get_InstanceGuid" => Owner.Row.InstanceGuid,
            "get_DevicePath" => Owner.Row.DevicePath,
            "get_VendorId" => Owner.Row.VendorId,
            "get_ProductId" => Owner.Row.ProdId,
            "get_HasRumble" => true,
            "get_HasRumbleTriggers" => Owner.HasTriggerMotors,
            "get_GamepadHandle" => Owner.HasTriggerMotors ? 1 : IntPtr.Zero,
            "SetRumble" => !Closed && Owner.Asks(args[0] + "," + args[1]),
            "StopRumble" => !Closed && Owner.Asks("0,0"),
            "SetTriggerRumble" => Owner.Asks("triggers " + args[0] + "," + args[1]),
            _ => method.ReturnType == typeof(void) || !method.ReturnType.IsValueType ? null : Activator.CreateInstance(method.ReturnType),
        };
    }

    /// <summary>One pad on the first controller, what it was asked to take and
    /// what it took.</summary>
    internal sealed class Pad
    {
        static readonly MethodInfo Pass = typeof(InputManager).GetMethod("ApplyForceFeedback", Own)!,
            Receive = typeof(InputService).GetMethod("ApplyRemoteOutput", Own)!;

        readonly InputManager manager = new();
        readonly InputService link = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
        public readonly UserDevice Row;
        public readonly bool HasTriggerMotors;
        public readonly List<string> Asked = new(), Taken = new();
        /// <summary>Whether the pad takes the write with this number, counted
        /// from the start.</summary>
        public Func<int, bool> Takes = _ => true;

        public Pad(Kind kind)
        {
            var (vendor, product) = kind switch
            {
                Kind.Converter => (PadixConverterIdentity.PadixVid, 0xB047),
                Kind.Pedals => (0x0EB7, 0x6204),
                Kind.Xbox => (0x045E, 0x0B13),
                Kind.BlissBox => (0x16D0, 0x0D04),
                Kind.Flydigi => (FlydigiApexProtocol.NewVendorId, FlydigiApexProtocol.Apex5ProductId),
                _ => (0x1234, 0x5678),
            };
            HasTriggerMotors = kind == Kind.Triggers;
            Row = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(),
                DevicePath = "test://refuses/" + Guid.NewGuid().ToString("N"),
                IsOnline = true,
                VendorId = (ushort)vendor,
                ProdId = (ushort)product,
                ForceFeedbackState = new ForceFeedbackState(),
                InputState = new CustomInputState(),
            };
            Open();
            SettingsManager.UserDevices.Items.Add(Row);
            typeof(InputService).GetField("_inputManager", Own)!.SetValue(link, manager);
            manager.VibrationStates[0] = new Vibration();
        }

        void Open()
        {
            Row.Device = DispatchProxy.Create<ISdlInputDevice, Motors>();
            ((Motors)Row.Device).Owner = this;
        }

        /// <summary>The pad comes back on the path it had, as it does after a
        /// moment without its cable.</summary>
        public void IsOpenedAnew()
        {
            ((Motors)Row.Device).Closed = true;
            Row.ForceFeedbackState = new ForceFeedbackState();
            Open();
        }

        public bool Asks(string what)
        {
            Asked.Add(what);
            if (!Takes(Asked.Count - 1)) return false;
            Taken.Add(what);
            return true;
        }

        void Act(Action act)
        {
            using (RawHidOutput.CaptureForTest((_, report) => Asks(Convert.ToHexString(report)))) act();
        }

        /// <summary>One pass of the poll thread.</summary>
        public void Run() => Act(() => Pass.Invoke(manager, [Row]));

        /// <summary>A game on the first controller sets a level.</summary>
        public void Plays(ushort level, ushort trigger = 0)
        {
            var setting = new UserSetting { InstanceGuid = Row.InstanceGuid, MapTo = 0 };
            setting.SetPadSetting(new PadSetting { ForceOverall = "100" });
            SettingsManager.UserSettings.Items.Add(setting);
            manager.VibrationStates[0].LeftMotorSpeed = level;
            manager.VibrationStates[0].LeftTriggerMotorSpeed = trigger;
            Run();
        }

        /// <summary>The pad leaves the controller.</summary>
        public void LeavesItsController() => SettingsManager.UserSettings.Items.RemoveAll(row => row.InstanceGuid == Row.InstanceGuid);

        /// <summary>A level of a game on another PC arrives.</summary>
        public void FromPeer(ushort level) => Act(() =>
        {
            Assert.True(OutputEffectCodec.TryDecode(OutputEffectCodec.EncodeVibration(new Vibration(level, 0)), out var effect));
            lock (Row.OutputSync) Receive.Invoke(link, [effect, Row.Device, Row, null, null]);
        });

        /// <summary>The other PC lets the pad go.</summary>
        public void PeerLeaves() => RemoteLinkOutputRouter.ReleaseDevice(Row.DevicePath);

        /// <summary>Passes until the condition holds, for ten seconds at most.
        /// Answers how long it took, in milliseconds.</summary>
        public long RunUntil(Func<bool> met)
        {
            var clock = Stopwatch.StartNew();
            for (; !met() && clock.ElapsedMilliseconds < 10_000; Thread.Sleep(2)) Run();
            return clock.ElapsedMilliseconds;
        }

        /// <summary>Passes for a time. Answers how long it was.</summary>
        public long RunFor(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            for (; clock.ElapsedMilliseconds < milliseconds; Thread.Sleep(1)) Run();
            return clock.ElapsedMilliseconds;
        }
    }

    Pad New(Kind kind)
    {
        if (kind == Kind.BlissBox) BlissBoxApi.Enabled = true;
        var pad = new Pad(kind);
        pads.Add(pad);
        return pad;
    }

    /// <summary>What a pad takes that refuses nothing: a level and the
    /// stop.</summary>
    List<string> Whole(Kind kind)
    {
        var pad = New(kind);
        pad.FromPeer(30000);
        pad.FromPeer(0);
        Assert.Equal(2, pad.Taken.Count);
        Assert.NotEqual(pad.Taken[0], pad.Taken[1]);
        return pad.Taken;
    }

    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    public void APadOffItsController_GetsItsStopUntilItTakesIt(Kind kind)
    {
        var whole = Whole(kind);
        var pad = New(kind);
        pad.Plays(30000);
        pad.LeavesItsController();
        pad.Takes = _ => false;
        // It is asked about ten times a second and not on every pass.
        long time = pad.RunUntil(() => pad.Asked.Count == 5);
        Assert.Equal(5, pad.Asked.Count);
        Assert.InRange(time, 250, long.MaxValue);
        pad.Takes = _ => true;
        pad.RunUntil(() => pad.Taken.Count == 2);
        pad.RunFor(150);
        Assert.Equal(whole, pad.Taken);
        Assert.False(pad.Row.ForceFeedbackState.IsActive);
    }

    /// <summary>A pad stops its motors and not its triggers.</summary>
    [Fact]
    public void ARefusedTriggerStop_GoesOutAgain()
    {
        var pad = New(Kind.Triggers);
        pad.Plays(30000, trigger: 20000);
        Assert.Equal(new[] { "30000,0", "triggers 20000,0" }, pad.Taken);
        pad.LeavesItsController();
        int refusals = 0;
        pad.Takes = _ => pad.Asked[^1] != "triggers 0,0" || ++refusals > 1;
        pad.RunUntil(() => pad.Taken[^1] == "triggers 0,0");
        pad.RunFor(150);
        Assert.Equal("triggers 0,0", pad.Taken[^1]);
        Assert.Equal(2, refusals);
    }

    /// <summary>A Flydigi Apex's own writer takes the rumble over from SDL,
    /// whose level has to end first.</summary>
    [Fact]
    public void AFlydigiPadsNewWriter_EndsSdlsLevelUntilThePadTakesIt()
    {
        var opener = FlydigiApexSession.Opener;
        FlydigiApexSession session = null;
        try
        {
            var pad = New(Kind.Flydigi);
            pad.Plays(30000);
            FlydigiApexSession.Opener = FlydigiAuditFixTests.Apex5Pad().Open;
            session = FlydigiApexSession.Open("test://apex5", FlydigiApexModel.Apex5);
            FlydigiApexService.AddForTest(pad.Row.InstanceGuid, "test://apex5", session);
            pad.Takes = write => write != 1;
            pad.RunUntil(() => pad.Taken.Count == 2);
            pad.RunFor(150);
            Assert.Equal(new[] { "30000,0", "0,0" }, pad.Taken);
            Assert.Equal(3, pad.Asked.Count);
        }
        finally
        {
            session?.Dispose();
            FlydigiApexSession.Opener = opener;
            FlydigiApexService.ForgetAllForTest();
        }
    }

    /// <summary>The writers of these two find no way to the pad, so their stop
    /// is still owed.</summary>
    [Theory]
    [InlineData(Kind.Xbox)]
    [InlineData(Kind.BlissBox)]
    public void APadItsWriterCannotReach_IsOwedItsStop(Kind kind)
    {
        var pad = New(kind);
        pad.Plays(30000);
        Assert.True(pad.Row.ForceFeedbackState.IsActive);
        pad.LeavesItsController();
        pad.Run();
        Assert.True(pad.Row.ForceFeedbackState.IsActive);
    }

    /// <summary>To look for an Xbox pad is a walk through Windows' devices. A
    /// stop makes one at once, and then one a second at most.</summary>
    [Fact]
    public void AnXboxPadThatIsNotFound_IsLookedForOnceASecond()
    {
        int looks = 0;
        XboxImpulseHidWriter.Resolver = _ => { looks++; return null; };
        var pad = New(Kind.Xbox);
        pad.Plays(30000);
        Assert.Equal(1, looks);
        pad.LeavesItsController();
        long time = pad.RunFor(400);
        Assert.InRange(looks, 2, 2 + time / XboxImpulseHidWriter.FailedRetryCooldownMs);
    }

    /// <summary>The other PC sends a level when it changes. Whichever of the
    /// two the pad refuses, it gets it after the pause, and nothing
    /// twice.</summary>
    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    [InlineData(Kind.Pedals)]
    public void APeersLevelThePadRefused_GoesToItAgain(Kind kind)
    {
        var whole = Whole(kind);
        for (int refused = 0; refused < 2; refused++)
        {
            var pad = New(kind);
            int number = refused == 0 ? 0 : 1;
            pad.Takes = write => write != number;
            pad.FromPeer(30000);
            pad.RunUntil(() => pad.Taken.Count == 1);
            pad.FromPeer(0);
            pad.RunUntil(() => pad.Taken.Count == 2);
            pad.RunFor(150);
            Assert.Equal(whole, pad.Taken);
            Assert.Equal(3, pad.Asked.Count);
        }
    }

    /// <summary>The pad was gone for a moment when the other PC's level came,
    /// and the level goes to the pad as it is opened now.</summary>
    [Fact]
    public void APeersLevel_GoesToThePadThatWasOpenedAnew()
    {
        var pad = New(Kind.Sdl);
        pad.Takes = _ => false;
        pad.FromPeer(30000);
        Assert.Single(pad.Asked);
        pad.Takes = _ => true;
        pad.IsOpenedAnew();
        pad.RunUntil(() => pad.Taken.Count == 1);
        pad.RunFor(150);
        Assert.Equal(Whole(Kind.Sdl)[..1], pad.Taken);
    }

    /// <summary>A pad that takes nothing is asked for the level it has yet to
    /// take about ten times a second.</summary>
    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    [InlineData(Kind.Pedals)]
    public void APadThatRefusesForGood_IsAskedAfterEachPauseOnly(Kind kind)
    {
        var pad = New(kind);
        pad.Takes = _ => false;
        pad.FromPeer(30000);
        long time = pad.RunUntil(() => pad.Asked.Count == 4);
        Assert.Equal(4, pad.Asked.Count);
        Assert.InRange(time, 250, long.MaxValue);
    }

    /// <summary>The next level is written at once, in the place of the one the
    /// pad refused. Pedals are left alone for the pause, as a wheel is, and get
    /// the next level after it.</summary>
    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    [InlineData(Kind.Pedals)]
    public void ANewerLevel_TakesTheRefusedOnesPlace(Kind kind)
    {
        var healthy = New(kind);
        healthy.FromPeer(9000);
        var pad = New(kind);
        pad.Takes = write => write != 0;
        pad.FromPeer(30000);
        pad.FromPeer(9000);
        if (kind != Kind.Pedals) Assert.Equal(healthy.Taken, pad.Taken);
        pad.RunUntil(() => pad.Taken.Count == 1);
        pad.RunFor(150);
        Assert.Equal(healthy.Taken, pad.Taken);
    }

    /// <summary>The other PC leaves before the pad has taken its level. The pad
    /// gets its stop and not the old level.</summary>
    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    [InlineData(Kind.Pedals)]
    public void WhenThePeerLeaves_ItsRefusedLevelIsDropped(Kind kind)
    {
        var whole = Whole(kind);
        var pad = New(kind);
        pad.Takes = _ => false;
        pad.FromPeer(30000);
        pad.PeerLeaves();
        pad.Takes = _ => true;
        pad.RunUntil(() => pad.Taken.Count > 0);
        pad.RunFor(150);
        Assert.Equal(whole[1..], pad.Taken);
    }

    /// <summary>The other PC leaves before the pad has taken its stop. The pad
    /// gets it all the same.</summary>
    [Theory]
    [InlineData(Kind.Sdl)]
    [InlineData(Kind.Converter)]
    [InlineData(Kind.Pedals)]
    public void WhenThePeerLeaves_ItsRefusedStopStillGoesOut(Kind kind)
    {
        var whole = Whole(kind);
        var pad = New(kind);
        pad.FromPeer(30000);
        pad.Takes = _ => false;
        pad.FromPeer(0);
        pad.PeerLeaves();
        pad.Takes = _ => true;
        pad.RunUntil(() => pad.Taken.Count == 2);
        pad.RunFor(150);
        Assert.Equal(whole, pad.Taken);
    }

    /// <summary>Pedals hold a level until the next report. A game with a
    /// steering force sends the same level with each step of the
    /// force.</summary>
    [Fact]
    public void ALevelThePedalsHold_IsNotWrittenAgain()
    {
        var pad = New(Kind.Pedals);
        for (int i = 0; i < 5; i++) pad.FromPeer(30000);
        Assert.Single(pad.Taken);
        pad.FromPeer(0);
        pad.FromPeer(0);
        Assert.Equal(2, pad.Taken.Count);
    }

    /// <summary>Identify ends at the level the pad had before. Nothing writes a
    /// pad with no controller after that, so the last level is sent until the
    /// pad has it.</summary>
    [Fact]
    public void IdentifysLastLevel_IsSentUntilThePadTakesIt()
    {
        var pad = New(Kind.Sdl);
        int refusals = 0;
        // The three pulses land. The first two of the stops behind them do not.
        pad.Takes = _ => pad.Taken.Count(level => level == "65535,65535") < 3 || pad.Asked[^1] != "0,0" || ++refusals > 2;
        var service = new InputService(new MainViewModel());
        service.IdentifyDevice(pad.Row.InstanceGuid);
        var trains = (ICollection)typeof(InputService).GetField("_identifyInFlight", Own)!.GetValue(service)!;
        Assert.True(SpinWait.SpinUntil(() => trains.Count == 0, 20_000), "Identify is over");
        Assert.Equal(new[] { "65535,65535", "0,0", "65535,65535", "0,0", "65535,65535", "0,0" }, pad.Taken);
    }
}
