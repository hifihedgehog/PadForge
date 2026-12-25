using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The Easy Aim Threshold on every controller type: below it the gyro is
/// off, and pushing the stick that Engage Stick names turns it on. The gate
/// read the gamepad's two sticks alone, which every other type leaves at
/// rest, so a threshold above 0% kept the gyro off there for good.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class EasyAimStickGateTests : IDisposable
{
    private const int Slot = 2;

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
    private readonly Func<string, int, SourceCoercion.GyroTuning> _tuning = SourceCoercion.GyroTuningProvider;
    private readonly Func<string, int, (float, float, float)> _bias = SourceCoercion.GyroBiasProvider;
    private readonly Func<int, bool> _engage = SourceCoercion.AimEngageStateProvider;
    private readonly Func<int, bool, (float x, float y)?> _stick = SourceCoercion.SlotStickDeflectionProvider;

    public EasyAimStickGateTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        InputManager.EndDeviceStateMemo();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        SourceCoercion.GyroBiasProvider = null;
        SourceCoercion.AimEngageStateProvider = null;
    }

    public void Dispose()
    {
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        InputManager.EndDeviceStateMemo();
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        SettingsManager.SlotMappingSets = _sets;
        SourceCoercion.GyroTuningProvider = _tuning;
        SourceCoercion.GyroBiasProvider = _bias;
        SourceCoercion.AimEngageStateProvider = _engage;
        SourceCoercion.SlotStickDeflectionProvider = _stick;
    }

    private static CustomControllerLayout LayoutOf(VirtualControllerType type, int sticks) => type switch
    {
        VirtualControllerType.Nintendo => new() { Axes = sticks * 2, Sticks = sticks, Triggers = 0, Buttons = 4, Povs = 1 },
        VirtualControllerType.Extended => new() { Axes = sticks * 2 + 2, Sticks = sticks, Triggers = 2, Buttons = 4, Povs = 1 },
        _ => default,
    };

    /// <summary>Whether a turning pad moves the row on
    /// <paramref name="target"/> with its right stick at rest and pushed all
    /// the way, at a threshold on the slot's right stick.</summary>
    private static (bool AtRest, bool Pushed) Moves(VirtualControllerType type, string target, string stickTarget,
        float threshold = 0.10f, int sticks = 2)
    {
        var rows = new List<MappingRow> { Row(target, "Gyro Yaw") };
        if (stickTarget != null) rows.Add(Row(stickTarget, "Axis 3"));
        var sent = Sends(type, target, rows, threshold, sticks, 32768, 65535);
        return (sent[0] != 0, sent[1] != 0);
    }

    /// <summary>What the row on <paramref name="target"/> sends of a turning
    /// pad with its right stick held at each of the
    /// <paramref name="stick"/> places in turn.</summary>
    private static int[] Sends(VirtualControllerType type, string target, List<MappingRow> rows, float threshold, int sticks, params int[] stick)
    {
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
            EasyAimStickThreshold01 = threshold, EasyAimStickSide = "Right", EasyAimStickDirection = "Full",
        };
        SettingsManager.SlotMappingSets[Slot] = new MappingSet { Rows = rows };
        var manager = new InputManager();
        manager.SlotControllerTypes[Slot] = type;
        if (StickEngine.IsRaw(type))
        {
            manager.SlotRawHidSurface[Slot] = true;
            manager.SlotCustomLayouts[Slot] = LayoutOf(type, sticks);
        }
        SourceCoercion.SlotStickDeflectionProvider = manager.SlotStickDeflection;
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        Array.Fill(state.Povs, -1);
        state.Gyro[1] = 3f;
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state,
            CapType = InputDeviceType.Gamepad, CapAxeCount = 6,
        };
        SettingsManager.UserDevices.Items.Add(device);
        var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = Slot };
        setting.SetPadSetting(new PadSetting());
        SettingsManager.UserSettings.Items.Add(setting);
        return Array.ConvertAll(stick, Pass);

        // The gate reads the stick of the pass before.
        int Pass(int at)
        {
            state.Axis[3] = at;
            for (int i = 0; i < 2; i++)
                typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);
            return target switch
            {
                "LeftThumbAxisX" => setting.OutputState.ThumbLX,
                "RightThumbAxisX" => setting.OutputState.ThumbRX,
                "VrLStickX" => setting.VrRawOutputState.Left.StickX,
                "VrRStickX" => setting.VrRawOutputState.Right.StickX,
                "KbmMouseX" => (int)Math.Ceiling(Math.Abs(setting.KbmRawOutputState.MouseGyroX)),
                "KbmScroll" => setting.KbmRawOutputState.ScrollDelta,
                _ => setting.RawHidOutputState.Axes[target[^1] - '0'],
            };
        }
    }

    private static MappingRow Row(string target, string descriptor) => new()
    {
        Target = target, LayerMask = "Base",
        Sources = new List<MappingSource> { new() { Kind = "Direct", Descriptor = descriptor } },
    };

    [Theory]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2")]
    [InlineData(VirtualControllerType.Extended, "RawAxis0", "RawAxis3")]
    [InlineData(VirtualControllerType.Vr, "VrLStickX", "VrRStickX")]
    [InlineData(VirtualControllerType.KeyboardMouse, "KbmMouseX", null)]
    [InlineData(VirtualControllerType.KeyboardMouse, "KbmScroll", null)]
    public void PushingTheEngageStickTurnsTheGyroOn(VirtualControllerType type, string target, string stickTarget)
        => Assert.Equal((false, true), Moves(type, target, stickTarget));

    [Fact]
    public void ALayoutWithoutThatStickGoesByTheControllersOwn()
        => Assert.Equal((false, true), Moves(VirtualControllerType.Extended, "RawAxis0", null, sticks: 1));

    /// <summary>With the gyro on the stick it is engaged by, the way a gyro
    /// aims beside the right stick, letting the stick go stops the gyro at
    /// once. Its own turn counted as a push and kept the gate open until the
    /// turn slowed down.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", "MaxAbs")]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", "Sum")]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", "Custom")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis2", "MaxAbs")]
    [InlineData(VirtualControllerType.Extended, "RawAxis3", "Sum")]
    [InlineData(VirtualControllerType.Vr, "VrRStickX", "MaxAbs")]
    public void TheGyrosOwnTurnHoldsNoGateOpen(VirtualControllerType type, string target, string combine)
    {
        var row = Row(target, "Axis 3");
        row.Sources.Add(new MappingSource { Kind = "Direct", Descriptor = "Gyro Yaw" });
        row.CombineMode = combine;
        if (combine == "Custom") row.CombineExpression = "a + b";
        // A push of 20%, the stick let go, and a second push.
        var sent = Sends(type, target, new List<MappingRow> { row }, 0.10f, 2, 32768, 39321, 32768, 39321);
        Assert.Equal(0, sent[0]);
        Assert.NotInRange(sent[1], 6000, 7000);
        Assert.Equal(0, sent[2]);
        Assert.Equal(sent[1], sent[3]);
    }

    /// <summary>A gyro alone on the stick that turns it on has nobody to push
    /// that stick, so it stays off.</summary>
    [Fact]
    public void AGyroThatIsTheWholeStickStaysOff()
        => Assert.Equal((false, false), Moves(VirtualControllerType.Xbox, "RightThumbAxisX", null));

    [Theory]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2")]
    public void AThresholdOfZeroLeavesTheGyroOn(VirtualControllerType type, string target, string stickTarget)
        => Assert.Equal((true, true), Moves(type, target, stickTarget, threshold: 0f));
}
