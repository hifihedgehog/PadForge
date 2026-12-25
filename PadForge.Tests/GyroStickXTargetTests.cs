using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// A gyro turn moves a stick the same way on every controller type. The
/// axis-frame correction for a stick's X went by the gamepad names alone, so
/// Gyro Yaw, Gyro Roll and Gyro Horizontal turned a Nintendo, Extended or VR
/// stick the other way.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class GyroStickXTargetTests : IDisposable
{
    private const int Slot = 2;

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
    private readonly Func<string, int, SourceCoercion.GyroTuning> _tuning = SourceCoercion.GyroTuningProvider;
    private readonly Func<string, int, (float, float, float)> _bias = SourceCoercion.GyroBiasProvider;
    private readonly Func<int, bool> _engage = SourceCoercion.AimEngageStateProvider;

    public GyroStickXTargetTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        InputManager.EndDeviceStateMemo();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        SourceCoercion.GyroBiasProvider = null;
        SourceCoercion.AimEngageStateProvider = null;
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
        };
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
    }

    /// <summary>A Nintendo pad's sticks sit side by side, an Extended pad's
    /// have a trigger after each.</summary>
    private static CustomControllerLayout LayoutOf(VirtualControllerType type) => type switch
    {
        VirtualControllerType.Nintendo => new() { Axes = 4, Sticks = 2, Triggers = 0, Buttons = 4, Povs = 1 },
        VirtualControllerType.Extended => new() { Axes = 6, Sticks = 2, Triggers = 2, Buttons = 4, Povs = 1 },
        _ => default,
    };

    private static readonly (VirtualControllerType Type, string X)[] StickXs =
    {
        (VirtualControllerType.PlayStation, "RightThumbAxisX"),
        (VirtualControllerType.Nintendo, "RawAxis0"), (VirtualControllerType.Nintendo, "RawAxis2"),
        (VirtualControllerType.Extended, "RawAxis0"), (VirtualControllerType.Extended, "RawAxis3"),
        (VirtualControllerType.Vr, "VrLStickX"), (VirtualControllerType.Vr, "VrRStickX"),
    };

    public static IEnumerable<object[]> Turns =>
        from stick in StickXs
        from source in new[] { "Gyro Yaw", "Gyro Roll", "Gyro Horizontal", "Gyro Pitch" }
        select new object[] { stick.Type, stick.X, source };

    /// <summary>What a row on <paramref name="target"/> gives while the pad
    /// turns nose up, left and top to the left, each at a rate of its
    /// own.</summary>
    private static int Turned(VirtualControllerType type, string target, string descriptor)
    {
        SettingsManager.UserSettings.Items.Clear();
        SettingsManager.UserDevices.Items.Clear();
        InputManager.EndDeviceStateMemo();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        var set = new MappingSet();
        set.Rows.Add(new MappingRow
        {
            Target = target, LayerMask = "Base",
            Sources = new List<MappingSource> { new() { Kind = "Direct", Descriptor = descriptor } },
        });
        SettingsManager.SlotMappingSets[Slot] = set;
        var manager = new InputManager();
        manager.SlotControllerTypes[Slot] = type;
        if (StickEngine.IsRaw(type))
        {
            manager.SlotRawHidSurface[Slot] = true;
            manager.SlotCustomLayouts[Slot] = LayoutOf(type);
        }
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        Array.Fill(state.Povs, -1);
        state.Gyro[0] = 0.5f;
        state.Gyro[1] = 1f;
        state.Gyro[2] = 0.25f;
        var device = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state, CapType = InputDeviceType.Gamepad };
        SettingsManager.UserDevices.Items.Add(device);
        var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = Slot };
        setting.SetPadSetting(new PadSetting());
        SettingsManager.UserSettings.Items.Add(setting);
        for (int i = 0; i < 2; i++)
            typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);
        return target switch
        {
            "LeftThumbAxisX" => setting.OutputState.ThumbLX,
            "RightThumbAxisX" => setting.OutputState.ThumbRX,
            "VrLStickX" => setting.VrRawOutputState.Left.StickX,
            "VrRStickX" => setting.VrRawOutputState.Right.StickX,
            _ => setting.RawHidOutputState.Axes[int.Parse(target["RawAxis".Length..])],
        };
    }

    [Theory]
    [MemberData(nameof(Turns))]
    public void ATurnMovesTheStickAsItDoesOnAnXboxController(VirtualControllerType type, string target, string descriptor)
    {
        int xbox = Turned(VirtualControllerType.Xbox, "LeftThumbAxisX", descriptor);
        int here = Turned(type, target, descriptor);
        Assert.True(Math.Abs(xbox) > 500, $"{descriptor} does not move the Xbox stick: {xbox}");
        Assert.InRange(here, xbox - 2, xbox + 2);
        if (descriptor == "Gyro Yaw") Assert.True(here < 0, $"a turn to the left gives {here}");
    }

    [Fact]
    public void OnlyASticksXCountsAsOne()
    {
        var nintendo = LayoutOf(VirtualControllerType.Nintendo);
        var extended = LayoutOf(VirtualControllerType.Extended);
        Assert.Equal(new[] { 0, 2 }, Enumerable.Range(0, 8).Where(nintendo.IsStickX));
        Assert.Equal(new[] { 0, 3 }, Enumerable.Range(0, 8).Where(extended.IsStickX));
        Assert.DoesNotContain(Enumerable.Range(0, 8), new CustomControllerLayout { Axes = 3, Triggers = 3 }.IsStickX);
    }
}
