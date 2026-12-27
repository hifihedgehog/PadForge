using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using static SDL3.SDL;

namespace PadForge.Tests;

/// <summary>
/// A wheel whose driver has a constant force and no wave plays a game's wave
/// and its rumble as one level after the other. A game on another PC sends a
/// frame when its force changes and ten times a second while it stands, so the
/// PC that has the wheel makes the levels in between.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class PeerWaveTests : IDisposable
{
    const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;

    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly HapticEffectFixture h = new();
    readonly InputManager manager = new();
    readonly InputService link = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
    readonly UserDevice row;

    public PeerWaveTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        AWheel(h);
        row = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), DevicePath = "test://wave/" + Guid.NewGuid().ToString("N"), IsOnline = true,
            VendorId = 0x1234, ProdId = 0x5678, Device = h.Device, ForceFeedbackState = h.State, InputState = new CustomInputState(),
        };
        SettingsManager.UserDevices.Items.Add(row);
        typeof(InputService).GetField("_inputManager", Own)!.SetValue(link, manager);
    }

    public void Dispose()
    {
        RemoteLinkOutputRouter.ReleaseDevice(row.DevicePath);
        h.Dispose();
        SettingsManager.UserSettings = settings;
        SettingsManager.UserDevices = devices;
    }

    static void AWheel(HapticEffectFixture wheel)
    {
        wheel.Set("NumHapticAxes", 1);
        wheel.Set("JoystickType", SDL_JoystickType.SDL_JOYSTICK_TYPE_WHEEL);
    }

    static void ConstantForceOnly(HapticEffectFixture wheel)
    {
        wheel.Set("HapticFeatures", SDL_HAPTIC_CONSTANT);
        wheel.Set("HapticStrategy", HapticEffectStrategy.Constant);
    }

    /// <summary>A frame of the other PC arrives.</summary>
    void Arrive(Vibration force)
    {
        Assert.True(OutputEffectCodec.TryDecode(OutputEffectCodec.EncodeVibration(force), out var effect));
        typeof(InputService).GetMethod("ApplyRemoteOutput", Own)!.Invoke(link, new object[] { effect, h.Device, row, null, null });
    }

    /// <summary>A pass of the PC that has the wheel.</summary>
    void Pass() => typeof(InputManager).GetMethod("ApplyForceFeedback", Own)!.Invoke(manager, new object[] { row });

    int WritesOf(int passes)
    {
        int before = h.Calls.Count;
        for (int i = 0; i < passes; i++) Pass();
        return h.Calls.Count - before;
    }

    static Vibration Wave() => new()
    {
        HasDirectionalData = true, EffectType = FfbEffectTypes.Sine, SignedMagnitude = 8000, Direction = 8192, Period = 60,
    };

    static Vibration Rumble() => new(40000, 0);

    /// <summary>Whether the passes push the wheel to one side and to the
    /// other.</summary>
    bool Shakes(HapticEffectFixture wheel)
    {
        bool Both() => wheel.Writes.Any(w => w.constant.level > 5000) && wheel.Writes.Any(w => w.constant.level < -5000);
        var clock = Stopwatch.StartNew();
        while (!Both() && clock.ElapsedMilliseconds < 10000)
        {
            Pass();
            Thread.Sleep(1);
        }
        return Both();
    }

    /// <summary>One frame of a wave or of a rumble shakes the wheel to both
    /// sides for as long as it stands. A steady force of the other PC, the
    /// end of the rumble and the end of the link each end it.</summary>
    [Theory]
    [InlineData(true, "force")]
    [InlineData(true, "rest")]
    [InlineData(true, "gone")]
    [InlineData(false, "force")]
    [InlineData(false, "rest")]
    [InlineData(false, "gone")]
    public void OneFrame_ShakesTheWheelBothWays_UntilTheNext(bool wave, string end)
    {
        ConstantForceOnly(h);
        Arrive(wave ? Wave() : Rumble());
        Assert.True(Shakes(h), "the wheel holds one level of it");
        Assert.True(h.Running);

        if (end == "gone") RemoteLinkOutputRouter.ReleaseDevice(row.DevicePath);
        else Arrive(end == "rest" ? new Vibration()
            : new() { HasDirectionalData = true, EffectType = FfbEffectTypes.Const, SignedMagnitude = 4000, Direction = 8192 });
        Pass();
        Assert.Equal(end == "force", h.Running);
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(0, WritesOf(1));
            Thread.Sleep(1);
        }
    }

    /// <summary>The row can get a fresh wrapper on the same connection while
    /// the wave stands. The wave goes on through that one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWheelOpenedAnew_GoesOnShaking(bool wave)
    {
        ConstantForceOnly(h);
        Arrive(wave ? Wave() : Rumble());
        using var fresh = new HapticEffectFixture();
        AWheel(fresh);
        ConstantForceOnly(fresh);
        (row.Device, row.ForceFeedbackState) = (fresh.Device, fresh.State);
        h.Set("Haptic", IntPtr.Zero);
        Assert.True(Shakes(fresh), "the wave stopped with the old wrapper");
    }

    /// <summary>A wheel that runs the wave itself takes a frame once, and so
    /// does any wheel a steady force.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFrameTheWheelHolds_IsWrittenOnce(bool ownWaves)
    {
        if (!ownWaves) ConstantForceOnly(h);
        Arrive(ownWaves ? Wave() : new() { HasDirectionalData = true, EffectType = FfbEffectTypes.Const, SignedMagnitude = 4000, Direction = 8192 });
        Assert.True(h.Running);
        Assert.Equal(0, WritesOf(50));
    }

    /// <summary>A level that the wheel refuses is asked for again after the
    /// pause that any refused frame of a peer waits, and not on every
    /// pass.</summary>
    [Fact]
    public void ARefusedLevel_WaitsAsAnyOther()
    {
        ConstantForceOnly(h);
        Arrive(Rumble());
        h.FailUpdate = h.FailCreate = true;
        var clock = Stopwatch.StartNew();
        int Creates() => h.Calls.Count(c => c == "create");
        while (Creates() < 2 && clock.ElapsedMilliseconds < 5000) Pass();
        Assert.Equal(2, Creates());
        int asked = h.Calls.Count;
        for (int i = 0; i < 50; i++) Pass();
        Assert.Equal(asked, h.Calls.Count);
    }
}
