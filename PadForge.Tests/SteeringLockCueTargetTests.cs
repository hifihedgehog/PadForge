using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The four cues at a steering lock, the rumble pulse, the trigger
/// vibration, the lightbar and the trigger resistance, on every controller
/// type that has sticks, for the stick modes and for Motion Lean. A steering
/// source steers there the same way, so its lock is felt the same way.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class SteeringLockCueTargetTests : IDisposable
{
    private const int Slot = 2;

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
    private readonly Func<string, (float gx, float gy, float gz)> _gravity = SourceCoercion.GravityProvider;

    public SteeringLockCueTargetTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        InputManager.EndDeviceStateMemo();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
    }

    public void Dispose()
    {
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        InputManager.EndDeviceStateMemo();
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        SettingsManager.SlotMappingSets = _sets;
        SourceCoercion.GravityProvider = _gravity;
    }

    private static readonly (VirtualControllerType Type, string X, string Y)[] Sticks =
    {
        (VirtualControllerType.Xbox, "LeftThumbAxisX", "LeftThumbAxisY"),
        (VirtualControllerType.PlayStation, "RightThumbAxisX", "RightThumbAxisY"),
        (VirtualControllerType.Nintendo, "RawAxis0", "RawAxis1"),
        (VirtualControllerType.Nintendo, "RawAxis2", "RawAxis3"),
        (VirtualControllerType.Extended, "RawAxis0", "RawAxis1"),
        (VirtualControllerType.Extended, "RawAxis3", "RawAxis4"),
        (VirtualControllerType.KeyboardMouse, "KbmMouseX", "KbmMouseY"),
        (VirtualControllerType.KeyboardMouse, "KbmScrollH", "KbmScroll"),
    };

    public static IEnumerable<object[]> StickModes =>
        from stick in Sticks from kind in new[] { "WindingStick", "AngleToAxisX", "AngleToAxisY" }
        select new object[] { stick.Type, kind == "AngleToAxisY" ? stick.Y : stick.X, kind };

    public static IEnumerable<object[]> StickAxes =>
        from stick in Sticks select new object[] { stick.Type, stick.X };

    /// <summary>The two layouts as their pads have them: a Nintendo pad's
    /// sticks side by side, an Extended pad's with a trigger after each.</summary>
    private static CustomControllerLayout LayoutOf(VirtualControllerType type) => type switch
    {
        VirtualControllerType.Nintendo => new() { Axes = 4, Sticks = 2, Triggers = 0, Buttons = 4, Povs = 1 },
        VirtualControllerType.Extended => new() { Axes = 6, Sticks = 2, Triggers = 2, Buttons = 4, Povs = 1 },
        _ => default,
    };

    private sealed class Rig
    {
        public readonly InputManager Manager = new();
        public readonly DeviceSlotConfig Lights = new();
        public readonly UserDevice Device;

        public Rig(VirtualControllerType type, string target, MappingSource source)
        {
            var row = new MappingRow { Target = target, LayerMask = "Base" };
            row.Sources.Add(source);
            var set = new MappingSet();
            set.Rows.Add(row);
            SettingsManager.SlotMappingSets[Slot] = set;
            Manager.SlotControllerTypes[Slot] = type;
            if (StickEngine.IsRaw(type))
            {
                Manager.SlotRawHidSurface[Slot] = true;
                Manager.SlotCustomLayouts[Slot] = LayoutOf(type);
            }
            Manager._deviceSlotConfigs[Slot] = Lights;

            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            Device = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state };
            SettingsManager.UserDevices.Items.Add(Device);
            var setting = new UserSetting { InstanceGuid = Device.InstanceGuid, MapTo = Slot };
            setting.SetPadSetting(new PadSetting
            {
                SteeringLockRumbleEnabled = "1", SteeringLockTriggerVibEnabled = "1",
                SteeringLockLightbarEnabled = "1", SteeringLockATResistanceEnabled = "1",
                SteeringLockPulseMs = "60000", SteeringLockLightbarHoldMs = "60000",
            });
            SettingsManager.UserSettings.Items.Add(setting);
        }

        public void Pass(double x = 0, double y = 0)
        {
            Device.InputState.Axis[0] = (int)Math.Clamp(Math.Round(32767.5 + x * 32767.5), 0, 65535);
            Device.InputState.Axis[1] = (int)Math.Clamp(Math.Round(32767.5 + y * 32767.5), 0, 65535);
            typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Manager, null);
        }

        public (bool Rumble, bool Triggers, bool Light, bool Resistance) Cues => (
            Manager.MacroRumbleOverrides[Slot].IsActive, Manager.GetSteeringTrigVib(Slot) > 0.5f,
            Lights.MacroOverrideExpiresAtUtc > DateTime.UtcNow, Manager.SteeringAtResistance[Slot] > 0.9f);
    }

    [Theory]
    [MemberData(nameof(StickModes))]
    public void AtLock_EveryCueFires(VirtualControllerType type, string target, string kind)
    {
        var rig = new Rig(type, target, new MappingSource
        {
            Kind = kind, Descriptor = "Axis 0", ParamYDescriptor = "Axis 1",
            ParamWindRangeDeg = 180, ParamWindPower = 1, ParamStickDeadzone = 0.15,
        });
        rig.Pass(0, -1);
        rig.Pass(0, -1);
        if (kind != "AngleToAxisY") Assert.Equal((false, false, false, false), rig.Cues);

        // A quarter turn to the right from the top. Down is the lock of the
        // vertical mode.
        for (int i = 1; i <= 6; i++) rig.Pass(Math.Sin(i * Math.PI / 12), -Math.Cos(i * Math.PI / 12));
        double endX = kind == "AngleToAxisY" ? 0 : 1, endY = kind == "AngleToAxisY" ? 1 : 0;
        // The rows of a raw controller and of Keyboard + Mouse are read
        // after the cues, so their lock is heard on the pass after it.
        rig.Pass(endX, endY);
        rig.Pass(endX, endY);
        Assert.Equal((true, true, true, true), rig.Cues);
    }

    [Theory]
    [MemberData(nameof(StickAxes))]
    public void MotionLeanAtLock_EveryCueFires(VirtualControllerType type, string target)
    {
        var rig = new Rig(type, target, new MappingSource
        {
            Kind = "Direct", Descriptor = "Motion Lean", ParamMotionInnerDz = 5, ParamMotionOuterDz = 135, ParamControllerOrientation = "Forward",
        });
        SourceCoercion.GravityProvider = _ => (0f, 9.8f, 0f);
        rig.Pass();
        rig.Pass();
        Assert.Equal((false, false, false, false), rig.Cues);
        SourceCoercion.GravityProvider = _ => (9.8f, 0f, 0f);
        rig.Pass();
        rig.Pass();
        Assert.Equal((true, true, true, true), rig.Cues);
    }

    /// <summary>A trigger of a raw controller is no steering axis, whatever
    /// its row holds, as a gamepad's trigger is none.</summary>
    [Theory]
    [InlineData("RawAxis0", true)]
    [InlineData("RawAxis2", false)]
    [InlineData("RawAxis5", false)]
    [InlineData("RawBtn0", false)]
    public void OnlyAStickAxisOfARawController_FeedsTheCues(string target, bool feeds)
    {
        var rig = new Rig(VirtualControllerType.Extended, target, new MappingSource { Kind = "AngleToAxisX", Descriptor = "Axis 0", ParamYDescriptor = "Axis 1" });
        typeof(SourceKindRuntime).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(m => m.Name == "UpdateLock" && m.GetParameters()[0].ParameterType == typeof(ValueTuple<int, string, int>))
            .Invoke(InputManager.GetSlotSourceKindRuntime(Slot), new object[] { (Slot, target, 0), 1.0, null });
        typeof(InputManager).GetMethod("BeginSteeringResistancePass", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Manager, null);
        typeof(InputManager).GetMethod("ApplySteeringLockFeedback", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Manager,
            new object[] { SettingsManager.SlotMappingSets[Slot], Slot, SettingsManager.UserSettings.Items[0].GetPadSetting(), rig.Device });
        typeof(InputManager).GetMethod("PublishSteeringResistance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Manager, null);
        Assert.Equal((feeds, feeds, feeds, feeds), rig.Cues);
    }
}
