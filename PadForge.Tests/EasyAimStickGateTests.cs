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
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
            EasyAimStickThreshold01 = threshold, EasyAimStickSide = "Right", EasyAimStickDirection = "Full",
        };
        var set = new MappingSet();
        set.Rows.Add(Row(target, "Gyro Yaw"));
        if (stickTarget != null) set.Rows.Add(Row(stickTarget, "Axis 3"));
        SettingsManager.SlotMappingSets[Slot] = set;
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
        state.Gyro[1] = 1f;
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state,
            CapType = InputDeviceType.Gamepad, CapAxeCount = 6,
        };
        SettingsManager.UserDevices.Items.Add(device);
        var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = Slot };
        setting.SetPadSetting(new PadSetting());
        SettingsManager.UserSettings.Items.Add(setting);
        bool atRest = Pass();
        state.Axis[3] = 65535;
        return (atRest, Pass());

        // The gate reads the stick of the pass before.
        bool Pass()
        {
            for (int i = 0; i < 2; i++)
                typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);
            return target switch
            {
                "LeftThumbAxisX" => setting.OutputState.ThumbLX,
                "VrLStickX" => setting.VrRawOutputState.Left.StickX,
                "KbmMouseX" => setting.KbmRawOutputState.MouseGyroX,
                "KbmScroll" => setting.KbmRawOutputState.ScrollDelta,
                _ => setting.RawHidOutputState.Axes[0],
            } != 0;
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

    [Theory]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2")]
    public void AThresholdOfZeroLeavesTheGyroOn(VirtualControllerType type, string target, string stickTarget)
        => Assert.Equal((true, true), Moves(type, target, stickTarget, threshold: 0f));
}
