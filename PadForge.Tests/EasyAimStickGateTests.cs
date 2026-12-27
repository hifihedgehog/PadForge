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
        => Sends(type, target, rows, threshold, sticks, "Right", 3, 1, stick);

    /// <summary>The same with the stick that Engage Stick names, the pad's
    /// axis that is pushed, how many pads share the slot, and which of them is
    /// pushed and turned. Of the pads' values the larger counts, as on the
    /// controller PadForge makes.</summary>
    private static int[] Sends(VirtualControllerType type, string target, List<MappingRow> rows, float threshold, int sticks,
        string side, int pushed, int pads, int[] stick, int hand = 0)
    {
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
            EasyAimStickThreshold01 = threshold, EasyAimStickSide = side, EasyAimStickDirection = "Full",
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
        var states = new CustomInputState[pads];
        var settings = new UserSetting[pads];
        for (int pad = 0; pad < pads; pad++)
        {
            var state = states[pad] = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            var device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state,
                CapType = InputDeviceType.Gamepad, CapAxeCount = 6,
            };
            SettingsManager.UserDevices.Items.Add(device);
            settings[pad] = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = Slot };
            settings[pad].SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(settings[pad]);
        }
        states[hand].Gyro[1] = 3f;
        return Array.ConvertAll(stick, Pass);

        // The gate reads the stick of the pass before.
        int Pass(int at)
        {
            states[hand].Axis[pushed] = at;
            for (int i = 0; i < 2; i++)
                typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);
            int most = 0;
            foreach (var setting in settings)
            {
                int value = Of(setting);
                if (Math.Abs(value) > Math.Abs(most)) most = value;
            }
            return most;
        }

        int Of(UserSetting setting) => target switch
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

    /// <summary>A gyro on the right stick that the left one engages. A
    /// Nintendo or Extended slot reads its rows as buttons before it reads its
    /// sticks. The gyro read there counted for the left stick's row, which
    /// then looked let go, and the gyro never came on.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX", "Left")]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX", "Either")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2", "Left")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2", "Either")]
    [InlineData(VirtualControllerType.Extended, "RawAxis0", "RawAxis3", "Left")]
    [InlineData(VirtualControllerType.Extended, "RawAxis0", "RawAxis3", "Either")]
    [InlineData(VirtualControllerType.Vr, "VrLStickX", "VrRStickX", "Left")]
    public void TheLeftStickTurnsOnAGyroOnTheRightOne(VirtualControllerType type, string stickTarget, string target, string side)
    {
        var rows = new List<MappingRow> { Row(stickTarget, "Axis 0"), Row(target, "Gyro Yaw") };
        var sent = Sends(type, target, rows, 0.10f, 2, side, 0, 1, new[] { 32768, 65535, 65535, 32768 });
        Assert.Equal((0, true, 0), (sent[0], sent[1] != 0, sent[3]));
        Assert.Equal(sent[1], sent[2]);
    }

    /// <summary>A button and a trigger may read the gyro too, before the
    /// sticks do.</summary>
    [Theory]
    [InlineData("ButtonA")]
    [InlineData("LeftTrigger")]
    public void AGyroOnAButtonLetsNoStickGo(string other)
    {
        var rows = new List<MappingRow>
        {
            Row(other, "Gyro Yaw"), Row("LeftThumbAxisX", "Axis 0"), Row("RightThumbAxisX", "Gyro Yaw"),
        };
        var sent = Sends(VirtualControllerType.Xbox, "RightThumbAxisX", rows, 0.10f, 2, "Left", 0, 1, new[] { 32768, 65535, 65535 });
        Assert.Equal(0, sent[0]);
        Assert.NotEqual(0, sent[1]);
        Assert.Equal(sent[1], sent[2]);
    }

    /// <summary>Two pads on a slot, whose rows read any of them. The one that
    /// is pushed turns its gyro on, whatever the other one does.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", 0)]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", 1)]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis2", 0)]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis2", 1)]
    [InlineData(VirtualControllerType.Extended, "RawAxis3", 0)]
    [InlineData(VirtualControllerType.Extended, "RawAxis3", 1)]
    [InlineData(VirtualControllerType.Vr, "VrRStickX", 0)]
    [InlineData(VirtualControllerType.Vr, "VrRStickX", 1)]
    public void APadAtRestLetsNoStickGo(VirtualControllerType type, string target, int hand)
    {
        var row = Row(target, "Axis 3");
        row.Sources.Add(new MappingSource { Kind = "Direct", Descriptor = "Gyro Yaw" });
        row.CombineMode = "Sum";
        var one = Sends(type, target, new List<MappingRow> { row }, 0.10f, 2, "Right", 3, 1, new[] { 32768, 39321, 39321, 32768 });
        SettingsManager.UserSettings.Items.Clear();
        SettingsManager.UserDevices.Items.Clear();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        var two = Sends(type, target, new List<MappingRow> { row }, 0.10f, 2, "Right", 3, 2, new[] { 32768, 39321, 39321, 32768 }, hand);
        Assert.NotInRange(one[1], 6000, 7000);
        Assert.Equal(one, two);
    }

    /// <summary>A gyro alone on the stick that turns it on has nobody to push
    /// that stick, so it stays off.</summary>
    [Fact]
    public void AGyroThatIsTheWholeStickStaysOff()
        => Assert.Equal((false, false), Moves(VirtualControllerType.Xbox, "RightThumbAxisX", null));

    /// <summary>A stick that a mouse steers and a gyro aims goes back to
    /// center by its Centering while the gyro is on, as it does without the
    /// gyro.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", false)]
    [InlineData(VirtualControllerType.Xbox, "RightThumbAxisX", true)]
    [InlineData(VirtualControllerType.Extended, "RawAxis3", true)]
    public void ASteeredStickCentersWhileTheGyroIsOn(VirtualControllerType type, string target, bool gyro)
    {
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
            EasyAimStickThreshold01 = 0.10f, EasyAimStickSide = "Right", EasyAimStickDirection = "Full",
        };
        var row = Row(target, "Mouse Travel X");
        row.Sources[0].ParamTravelCentering = MappingSource.TravelCenteringSpring;
        if (gyro) row.Sources.Add(new MappingSource { Kind = "Direct", Descriptor = "Gyro Yaw" });
        SettingsManager.SlotMappingSets[Slot] = new MappingSet { Rows = new List<MappingRow> { row } };
        var manager = new InputManager();
        manager.SlotControllerTypes[Slot] = type;
        if (StickEngine.IsRaw(type))
        {
            manager.SlotRawHidSurface[Slot] = true;
            manager.SlotCustomLayouts[Slot] = LayoutOf(type, 2);
        }
        SourceCoercion.SlotStickDeflectionProvider = manager.SlotStickDeflection;
        var mouse = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = new CustomInputState(), CapType = InputDeviceType.Mouse, CapAxeCount = 3,
        };
        Array.Fill(mouse.InputState.Axis, 32767);
        Array.Fill(mouse.InputState.Povs, -1);
        SettingsManager.UserDevices.Items.Add(mouse);
        var setting = new UserSetting { InstanceGuid = mouse.InstanceGuid, MapTo = Slot };
        setting.SetPadSetting(new PadSetting());
        SettingsManager.UserSettings.Items.Add(setting);
        int Stick() => type == VirtualControllerType.Xbox ? setting.OutputState.ThumbRX : setting.RawHidOutputState.Axes[3];

        var update = typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var clock = InputManager.FrameSecondsForTest;
        double now = 1000;
        InputManager.FrameSecondsForTest = () => now;
        try
        {
            void Pass() { now += 0.010; update.Invoke(manager, null); }
            Pass();
            mouse.InputState.MouseRawDX = 400;
            Pass();
            mouse.InputState.MouseRawDX = 0;
            Pass();
            int turned = Stick();
            Assert.True(turned > 32767 * 0.12, $"the mouse turned the stick to {turned}");
            for (int i = 0; i < 300; i++) Pass();
            Assert.Equal(0, Stick());
        }
        finally
        {
            InputManager.FrameSecondsForTest = clock;
        }
    }

    /// <summary>A stick that winds a wheel unwinds it by the time that
    /// passes, however many devices the controller has.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AWoundWheelUnwindsByTheTime_WhateverSharesTheController(int devices)
        => OnAWheel(devices, anyDevice: false, frame =>
        {
            // Three quarters of a turn at full push, then a second at half
            // push.
            double wheel = 0;
            for (int i = 0; i <= 270; i++) wheel = frame(0, i, 1);
            double wound = wheel;
            Assert.InRange(wound, 260, 275);
            for (int i = 0; i < 1000; i++) wheel = frame(0, 270, 0.5);
            Assert.InRange(wheel, wound - 185, wound - 175);
        });

    /// <summary>The stick of "(Any Device)" winds the wheel on whichever
    /// controller of the slot turns it, and the others leave the wheel alone.
    /// Once it is let go, another one takes the wheel over, and once that one
    /// is away the wheel comes back.</summary>
    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(3, 1, 2)]
    public void AnAnyDeviceWheelTurnsWithTheControllerThatWindsIt(int devices, int winder, int next)
        => OnAWheel(devices, anyDevice: true, frame =>
        {
            double wheel = 0;
            for (int i = 0; i <= 270; i++) wheel = frame(winder, i, 1);
            double wound = wheel;
            Assert.InRange(wound, 260, 275);
            for (int i = 0; i < 250; i++) wheel = frame(winder, 270, 0.5);
            Assert.InRange(wheel, wound - 50, wound - 40);
            // Let go, it comes back by the whole rate.
            wound = wheel;
            for (int i = 0; i < 250; i++) wheel = frame(winder, 270, 0);
            Assert.InRange(wheel, wound - 95, wound - 85);
            wound = wheel;
            for (int i = 0; i <= 90; i++) wheel = frame(next, 270 + i, 1);
            Assert.InRange(wheel, wound + 80, wound + 95);
            wound = wheel;
            for (int i = 0; i < 250; i++) wheel = frame(~next, 0, 0);
            Assert.InRange(wheel, wound - 95, wound - 85);
        });

    /// <summary>A stick that winds a wheel of 900 degrees and comes back by
    /// 360 degrees a second, on a slot of some controllers. The frame it hands
    /// over turns the stick of one controller to an angle, clockwise from up,
    /// by a push of 0 to 1, leaves the others at rest a little off center, as
    /// sticks are, runs one millisecond's pass of each device, and returns the
    /// wheel's angle. A controller given as ~n is away, and no pass reads
    /// it.</summary>
    private static void OnAWheel(int devices, bool anyDevice, Action<Func<int, double, double, double>> drive)
    {
        const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic;
        var read = typeof(InputManager).GetMethod("EvaluateBipolarAxisRow", Statics)!;
        var begin = typeof(InputManager).GetMethod("BeginFrameMultiSourceTracking", Statics)!;
        var deltas = (double[])typeof(InputManager).GetField("_currentFrameDelta", Statics)!.GetValue(null);
        var states = new CustomInputState[devices];
        var guids = new string[devices];
        for (int i = 0; i < devices; i++)
        {
            states[i] = new CustomInputState();
            Array.Fill(states[i].Axis, 32768);
            Array.Fill(states[i].Povs, -1);
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = states[i], CapType = InputDeviceType.Gamepad };
            guids[i] = device.InstanceGuidString;
            SettingsManager.UserDevices.Items.Add(device);
        }
        var row = new MappingRow
        {
            Target = "RawAxis0", LayerMask = "Base",
            Sources = new List<MappingSource>
            {
                new()
                {
                    Kind = "WindingStick", DeviceGuid = anyDevice ? "" : guids[0],
                    Descriptor = anyDevice ? "Gamepad LeftStickX" : "Axis 0",
                    ParamYDescriptor = anyDevice ? "Gamepad LeftStickY" : "Axis 1",
                    ParamWindRangeDeg = 900, ParamWindUnwindRate = 360, ParamWindPower = 1, ParamStickDeadzone = 0,
                },
            },
        };
        double before = deltas[Slot];
        try
        {
            drive((turned, degrees, push) =>
            {
                begin.Invoke(null, null);
                InputManager.EndDeviceStateMemo();
                deltas[Slot] = 0.001;
                double angle = degrees * Math.PI / 180;
                // The devices of a slot meet by the larger push.
                int value = 0;
                for (int i = 0; i < devices; i++)
                {
                    double pushed = i == turned ? push : 0;
                    states[i].Axis[0] = pushed == 0 ? 33000 : (int)(32767.5 + 32767 * pushed * Math.Sin(angle));
                    states[i].Axis[1] = pushed == 0 ? 32768 : (int)(32767.5 - 32767 * pushed * Math.Cos(angle));
                }
                for (int i = 0; i < devices; i++)
                {
                    if (i == ~turned) continue;
                    object[] args = { states[i], row, guids[i], Slot, "RawAxis0", (short)0, false };
                    Assert.True((bool)read.Invoke(null, args));
                    if (Math.Abs((int)(short)args[5]) > Math.Abs(value)) value = (short)args[5];
                }
                return value / 32767.0 * 450;
            });
        }
        finally
        {
            deltas[Slot] = before;
        }
    }

    [Theory]
    [InlineData(VirtualControllerType.Xbox, "LeftThumbAxisX", "RightThumbAxisX")]
    [InlineData(VirtualControllerType.Nintendo, "RawAxis0", "RawAxis2")]
    public void AThresholdOfZeroLeavesTheGyroOn(VirtualControllerType type, string target, string stickTarget)
        => Assert.Equal((true, true), Moves(type, target, stickTarget, threshold: 0f));
}
