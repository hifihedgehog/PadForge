using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>The Lighting card of a PS Move that is on another PC. The card is
/// there for such a wand, and the color it sets goes over the link to the
/// sphere. What the pass sends here is received the way the wand's own PC
/// receives it, on a wand service with no wand behind it.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class PeerMoveSphereTests : GameLightRig
{
    const int Slot = 14, Wand = 0x03D5, Ds3 = 0x0268;
    const uint Instance = 123;

    static readonly FieldInfo Current = typeof(PsMoveDirectService).GetField("_current", Static)!;
    static readonly MethodInfo Receive = typeof(InputService).GetMethod("ApplyRemoteOutput", Own)!;

    readonly object was = Current.GetValue(null);
    readonly Func<int, Guid, byte> battery = UserEffectsDispatcher.SlotBatteryPercentProvider;
    readonly PsMoveDirectService wand = new();
    readonly InputService owner = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
    readonly InputManager engine = (InputManager)RuntimeHelpers.GetUninitializedObject(typeof(InputManager));
    readonly bool[] created = SettingsManager.SlotCreated;
    readonly Func<string, bool> connected = RemoteLinkOutputRouter.IsPeerConnected;
    readonly UserDevice row = new()
    {
        InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = Wand, IsOnline = true, DevicePath = "test://move",
    };
    readonly List<byte[]> sent = new();

    public PeerMoveSphereTests()
    {
        Of("_sdlJoystick").SetValue(wand, new IntPtr(1));
        Of("_instanceId").SetValue(wand, Instance);
        Current.SetValue(null, wand);
        RemoteLinkOutputRouter.SendOutput = (_, _, bytes) => { sent.Add(bytes); Arrive(bytes); };
    }

    public override void Dispose()
    {
        base.Dispose();
        UserEffectsDispatcher.SlotBatteryPercentProvider = battery;
        RemoteLinkOutputRouter.IsPeerConnected = connected;
        if (!ReferenceEquals(SettingsManager.SlotCreated, created))
        {
            SettingsManager.SlotOrders.GetOrderFor(VirtualControllerType.PlayStation).Remove(3);
            SettingsManager.SlotCreated = created;
        }
        RemoteLinkOutputRouter.ReleaseDevice(row.DevicePath);
        Current.SetValue(null, was);
        Of("_sdlJoystick").SetValue(wand, IntPtr.Zero);
        ((AutoResetEvent)Of("_writeSignal").GetValue(wand)!).Dispose();
    }

    static FieldInfo Of(string name) => typeof(PsMoveDirectService).GetField(name, Own)!;

    public class OpenDevice : DispatchProxy
    {
        public int Product = Wand;

        protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
        {
            "get_VendorId" => (ushort)0x054C,
            "get_ProductId" => (ushort)Product,
            "get_SdlInstanceId" => Instance,
            "get_DevicePath" => "test://move",
            "get_GamepadHandle" => IntPtr.Zero,
            _ => throw new InvalidOperationException("An unexpected call: " + method.Name),
        };
    }

    /// <summary>One frame on the PC the device is plugged into.</summary>
    void Arrive(byte[] bytes, int product = Wand)
    {
        if (!OutputEffectCodec.TryDecode(bytes, out var effect)) return;
        var source = DispatchProxy.Create<ISdlInputDevice, OpenDevice>();
        ((OpenDevice)(object)source).Product = product;
        Receive.Invoke(owner, new object[] { effect, source, row, "the other PC", null });
    }

    /// <summary>What the sphere shows on its own PC.</summary>
    int Sphere() => (byte)Of("_r").GetValue(wand)! << 16 | (byte)Of("_g").GetValue(wand)! << 8 | (byte)Of("_b").GetValue(wand)!;

    static int Player(byte number)
    {
        var (r, g, b) = PsMoveDirectService.DefaultSphereColor(number);
        return r << 16 | g << 8 | b;
    }

    static void Paint(DeviceSlotConfig config, int color)
    {
        config.LightbarMode = LightbarMode.Static;
        (config.LightbarRed, config.LightbarGreen, config.LightbarBlue) = ((byte)(color >> 16), (byte)(color >> 8), (byte)color);
    }

    (UserEffectsDispatcher Pass, DeviceSlotConfig Card, string Path) Linked()
    {
        var id = Pad(Slot, Wand);
        var card = On(Slot)[id];
        return (Start(Slot), card, SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == id).DevicePath);
    }

    [Fact]
    public void TheCardsColorReachesTheSphere()
    {
        var (pass, card, _) = Linked();
        Assert.Equal(Player(Slot + 1), Sphere());

        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(0x102030, Sphere());

        // The card makes no second frame of a color that stands.
        int frames = sent.Count;
        pass.ApplyOnce();
        Assert.Equal(frames, sent.Count);

        Paint(card, 0x405060);
        pass.ApplyOnce();
        Assert.Equal(0x405060, Sphere());

        card.LightbarMode = LightbarMode.Off;
        pass.ApplyOnce();
        Assert.Equal(0, Sphere());

        card.LightbarMode = LightbarMode.PlayerNumber;
        pass.ApplyOnce();
        Assert.Equal(Player(Slot + 1), Sphere());
    }

    [Fact]
    public void AMacrosColorReachesItAndGoes()
    {
        var (pass, card, _) = Linked();
        (card.MacroOverrideR, card.MacroOverrideG, card.MacroOverrideB) = (100, 110, 120);
        card.MacroOverrideHoldMode = MacroLightbarHoldMode.Sticky;
        card.MacroOverrideExpiresAtUtc = DateTime.UtcNow.AddMinutes(1);
        pass.ApplyOnce();
        Assert.Equal(100 << 16 | 110 << 8 | 120, Sphere());
        card.MacroOverrideExpiresAtUtc = DateTime.MinValue;
        pass.ApplyOnce();
        Assert.Equal(Player(Slot + 1), Sphere());
    }

    /// <summary>Battery mode shows the wand's own charge, which the slot reads
    /// for a device on another PC as for one on this PC.</summary>
    [Fact]
    public void BatteryModeShowsTheWandsCharge()
    {
        byte charge = 100;
        UserEffectsDispatcher.SlotBatteryPercentProvider = (_, _) => charge;
        var (pass, card, _) = Linked();
        card.LightbarMode = LightbarMode.Battery;
        pass.ApplyOnce();
        int full = Sphere();
        charge = 5;
        pass.ApplyOnce();
        Assert.NotEqual(Player(Slot + 1), full);
        Assert.NotEqual(full, Sphere());
    }

    /// <summary>The player number goes over the link on its own and paints the
    /// sphere of a PC that knows no color. The card's color comes behind
    /// it.</summary>
    [Fact]
    public void TheColorComesBackAfterAPlayerNumber()
    {
        var (pass, card, path) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.True(RemoteLinkOutputRouter.ShipPlayerIndex(path, 2));
        pass.ApplyOnce();
        Assert.Equal(0x102030, Sphere());
    }

    /// <summary>The PC that takes the wand next may send its number alone, as
    /// every version before this did.</summary>
    [Fact]
    public void ANumberFromTheNextPcPaintsTheSphere()
    {
        var (pass, card, _) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(0x102030, Sphere());
        Arrive(OutputEffectCodec.EncodePlayerIndex(4));
        Assert.Equal(Player(4), Sphere());
    }

    /// <summary>A slot on the wand's own PC that holds it lights it about 30
    /// times a second. The two do not take turns.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASlotOnTheWandsOwnPcKeepsTheSphere(bool playerColor)
    {
        var (pass, card, _) = Linked();
        if (playerColor)
        {
            PsMoveDirectService.ReleaseLedClaim(Instance);
            PsMoveDirectService.TrySetPlayerNumber(Instance, 1);
        }
        else PsMoveDirectService.TrySetLed(Instance, 1, 2, 3);
        int own = playerColor ? Player(1) : 0x010203;
        Assert.Equal(own, Sphere());
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(own, Sphere());
    }

    /// <summary>The wand's own PC gives a wand on none of its slots the
    /// player's color twice a second. The linked PC sends a color that stands
    /// once, so it stays for as long as the two PCs are linked. A number, the
    /// one thing older versions send, is no different.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheColorStays_WhileTheTwoPcsAreLinked(bool number)
    {
        var (pass, card, _) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        if (number) Arrive(OutputEffectCodec.EncodePlayerIndex(2));
        int linked = number ? Player(2) : 0x102030;
        Assert.Equal(linked, Sphere());
        OnThisPc(slot: null);
        Walk();
        Assert.Equal(linked, Sphere());

        RemoteLinkOutputRouter.IsPeerConnected = _ => false;
        Walk();
        Assert.Equal(Player(1), Sphere());
        RemoteLinkOutputRouter.IsPeerConnected = null;
        Walk();
        Assert.Equal(Player(1), Sphere());
    }

    /// <summary>The wand is not shared with the linked PC any more.</summary>
    [Fact]
    public void TheColorGoes_WhenTheWandIsNotSharedAnyMore()
    {
        var (pass, card, _) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        OnThisPc(slot: null);
        PsMoveDirectService.ForgetLinked(Instance);
        Walk();
        Assert.Equal(Player(1), Sphere());
    }

    /// <summary>A slot whose color stands still writes the wand once. It keeps
    /// the sphere for as long as it has the wand, and the linked PC's color
    /// shows after it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASlotWithAStillColorKeepsTheSphere(bool playerColor)
    {
        var (pass, card, _) = Linked();
        const int near = 3;
        OnThisPc(near);
        Walk();
        if (playerColor)
        {
            PsMoveDirectService.ReleaseLedClaim(Instance);
            PsMoveDirectService.TrySetPlayerNumber(Instance, 1);
        }
        else PsMoveDirectService.TrySetLed(Instance, 1, 2, 3);
        int own = playerColor ? Player(1) : 0x010203;
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(own, Sphere());
        Walk();
        Assert.Equal(own, Sphere());

        Unassign(row.InstanceGuid, near);
        Walk();
        Assert.Equal(0x102030, Sphere());
    }

    /// <summary>The player light of a DualShock 3 on Bluetooth, which its own
    /// PC sets twice a second the same way.</summary>
    [Fact]
    public void ADualShock3KeepsTheNumberTheLinkedPcSent()
    {
        var pad = new Ds3DirectService();
        FieldInfo of(string name) => typeof(Ds3DirectService).GetField(name, Own)!;
        var current = typeof(Ds3DirectService).GetField("_current", Static)!;
        object before = current.GetValue(null);
        int Lit() => (byte)of("_ledMask").GetValue(pad)!;
        void Pass() => Walk("_ds3Direct", pad, "_ds3PlayerNumberTick", "UpdateDs3PlayerNumber");
        of("_sdlJoystick").SetValue(pad, new IntPtr(1));
        of("_instanceId").SetValue(pad, Instance);
        current.SetValue(null, pad);
        try
        {
            OnThisPc(slot: null);
            Arrive(OutputEffectCodec.EncodePlayerIndex(3), Ds3);
            Assert.Equal(1 << 3, Lit());
            Pass();
            Assert.Equal(1 << 3, Lit());

            // A slot of its own PC takes it, and lets it go.
            Assign(row.InstanceGuid, 3, new());
            Pass();
            Assert.Equal(1 << 1, Lit());
            Arrive(OutputEffectCodec.EncodePlayerIndex(4), Ds3);
            Assert.Equal(1 << 1, Lit());
            Unassign(row.InstanceGuid, 3);
            Pass();
            Assert.Equal(1 << 4, Lit());

            RemoteLinkOutputRouter.IsPeerConnected = _ => false;
            Pass();
            Assert.Equal(1 << 1, Lit());
        }
        finally
        {
            current.SetValue(null, before);
            of("_sdlJoystick").SetValue(pad, IntPtr.Zero);
            ((AutoResetEvent)of("_writeSignal").GetValue(pad)!).Dispose();
        }
    }

    /// <summary>The PC next door takes the wand or the DualShock 3 off its
    /// controller. The pad is told number 0 once, which is the color and the
    /// light it rests with, and nothing is said to one that a controller
    /// holds or that never had a number.</summary>
    [Theory]
    [InlineData(Wand, true)]
    [InlineData(Ds3, true)]
    [InlineData(Wand, false)]
    [InlineData(DualSense, true)]
    public void OffItsController_ThePadIsToldSoOnce(int product, bool numbered)
    {
        var id = Pad(Slot, product);
        string path = SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == id).DevicePath;
        RemoteLinkOutputRouter.SendOutput = (_, _, bytes) => sent.Add(bytes);
        if (numbered) RemoteLinkOutputRouter.ShipPlayerIndex(path, 3);
        sent.Clear();
        for (int i = 0; i < 2; i++) InputService.LetGoOfUnheldRelayedDevices(SettingsManager.UserDevices, new[] { id });
        Assert.Empty(sent);
        for (int i = 0; i < 2; i++) InputService.LetGoOfUnheldRelayedDevices(SettingsManager.UserDevices, Array.Empty<Guid>());
        Assert.Equal(numbered && product != DualSense ? new[] { OutputEffectCodec.EncodePlayerIndex(0) } : Array.Empty<byte[]>(), sent);
    }

    /// <summary>The wand is open on this PC, on one of its slots or on
    /// none. The slot is the only one there is, so it has number 1.</summary>
    void OnThisPc(int? slot)
    {
        var open = new SdlDeviceWrapper();
        typeof(SdlDeviceWrapper).GetProperty(nameof(SdlDeviceWrapper.SdlInstanceId))!.SetValue(open, Instance);
        row.Device = open;
        SettingsManager.UserDevices.Items.Add(row);
        SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
        SettingsManager.SlotCreated[3] = true;
        SettingsManager.SlotOrders.Add(3, VirtualControllerType.PlayStation);
        if (slot is int at) Assign(row.InstanceGuid, at, new());
    }

    /// <summary>The pass of the wand's own PC that sets the player's color
    /// twice a second.</summary>
    void Walk() => Walk("_psMoveDirect", wand, "_movePlayerNumberTick", "UpdateMovePlayerNumber");

    void Walk(string service, object of, string last, string name)
    {
        typeof(InputManager).GetField(service, Own)!.SetValue(engine, of);
        typeof(InputManager).GetField(last, Own)!.SetValue(engine, 0L);
        typeof(InputManager).GetMethod(name, Own)!.Invoke(engine, null);
    }

    /// <summary>The color claims nothing else of the wand, whose rumble a game
    /// on its own PC may play.</summary>
    [Fact]
    public void TheColorLeavesTheRumbleToTheWandsOwnPc()
    {
        var (pass, card, _) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(0x102030, Sphere());
        Assert.False(RemoteLinkOutputRouter.IsClaimedByPeer(row.DevicePath));
    }

    /// <summary>The two older kinds do not change. No other device takes the
    /// color.</summary>
    [Fact]
    public void NoOtherDeviceTakesIt()
    {
        var (pass, card, _) = Linked();
        Paint(card, 0x102030);
        pass.ApplyOnce();
        Assert.Equal(0x102030, Sphere());
        byte[] frame = sent[^1];
        PsMoveDirectService.TrySetPlayerNumber(Instance, 1);
        Assert.Equal(Player(1), Sphere());
        Arrive(frame, DualSense);
        Assert.Equal(Player(1), Sphere());
        Arrive(frame);
        Assert.Equal(0x102030, Sphere());
    }
}
