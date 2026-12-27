using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// A Mouse X or Mouse Y row's Combine counts a turning gyro, a touchpad
/// finger and a flick stick in. They move the pointer by counts, on lanes of
/// their own that no Combine reached: a formula of <c>b * 0.3</c> stopped the
/// stick and left the gyro at full speed.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class MouseRowCombineTests : IDisposable
{
    private const int Slot = 2;
    private const double FrameSeconds = 0.004;
    private const string Gyro = "Gyro Yaw", Pitch = "Gyro Pitch";
    private const string FingerX = "Touchpad 0 Finger 0 X", FingerY = "Touchpad 0 Finger 0 Y";
    private const string Flick = SourceCoercion.FlickStickRightDescriptor;

    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly MethodInfo Map = typeof(InputManager).GetMethods(Statics)
        .Single(m => m.Name == "MapInputToKbmRaw" && m.GetParameters().Length == 5);
    private static readonly MethodInfo BeginFrame = typeof(InputManager).GetMethod("BeginFrameMultiSourceTracking", Statics);
    private static readonly double[] FrameDeltas =
        (double[])typeof(InputManager).GetField("_currentFrameDelta", Statics)!.GetValue(null);

    private static readonly IDictionary TouchBalls =
        (IDictionary)typeof(SourceCoercion).GetField("_touchVelocity", Statics)!.GetValue(null);

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly Func<string, int, SourceCoercion.GyroTuning> _tuning = SourceCoercion.GyroTuningProvider;
    private readonly Func<string, int, (float, float, float)> _bias = SourceCoercion.GyroBiasProvider;
    private readonly Func<int, bool> _engage = SourceCoercion.AimEngageStateProvider;
    private readonly Func<int, string, int, TouchpadGestureSettings> _touch = SourceCoercion.TouchpadMouseSettingsProvider;
    private readonly double _delta = FrameDeltas[Slot];
    private readonly TouchpadInputState _pad = new(2);
    private readonly CustomInputState _state;

    public MouseRowCombineTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        InputManager.EndDeviceStateMemo();
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        SourceCoercion.GyroBiasProvider = null;
        SourceCoercion.AimEngageStateProvider = null;
        SourceCoercion.TouchpadMouseSettingsProvider = null;
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
        };
        TouchBalls.Remove((Slot, "", 0, 0));
        _state = new CustomInputState { Touchpads = new[] { _pad } };
        Array.Fill(_state.Axis, 32768);
        Array.Fill(_state.Povs, -1);
        _pad.FingerX[0] = _pad.FingerY[0] = 0.2f;
    }

    public void Dispose()
    {
        FrameDeltas[Slot] = _delta;
        InputManager.GetSlotSourceKindRuntime(Slot).Clear();
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        SourceCoercion.GyroTuningProvider = _tuning;
        SourceCoercion.GyroBiasProvider = _bias;
        SourceCoercion.AimEngageStateProvider = _engage;
        SourceCoercion.TouchpadMouseSettingsProvider = _touch;
    }

    private static MappingSet Row(string target, string combine, string formula, params string[] sources)
    {
        var set = new MappingSet();
        set.Rows.Add(new MappingRow
        {
            Target = target, LayerMask = "Base", CombineMode = combine, CombineExpression = formula,
            Sources = sources.Select(d => new MappingSource { Kind = "Direct", Descriptor = d }).ToList(),
        });
        return set;
    }

    /// <summary>What the row sends on this frame: the stick's deflection, and
    /// the counts of the three lanes, right and down positive.</summary>
    private (int Stick, double Counts) Send(MappingSet set)
    {
        var raw = (KbmRawState)Map.Invoke(null, new object[] { _state, new PadSetting(), set, "", Slot });
        return set.Rows[0].Target == "KbmMouseX"
            ? (raw.MouseDeltaX, -raw.MouseGyroX + raw.MouseTouchX + raw.MouseFlickX)
            : (-raw.MouseDeltaY, -raw.MouseGyroY + raw.MouseTouchY);
    }

    /// <summary>One frame of motion: the gyro turns at a rate of its own on
    /// each axis, the finger goes right and down, and the right stick is
    /// pushed to the right from the second frame on.</summary>
    private void Move(int frame)
    {
        BeginFrame.Invoke(null, null);
        FrameDeltas[Slot] = FrameSeconds;
        SourceCoercion.BeginPollFrame();
        _state.Gyro[0] = -4f;
        _state.Gyro[1] = -14f;   // to the right, past the 500 degrees a second a stick row stops at
        _pad.FingerDown[0] = true;
        _pad.FingerX[0] += 0.004f;
        _pad.FingerY[0] += 0.002f;
        _state.Axis[3] = frame == 0 ? 32768 : 65535;
    }

    /// <summary>The counts of thirty frames of motion for each of the given
    /// rows, all of them read on the same frames.</summary>
    private double[] Sum(params MappingSet[] rows)
    {
        var sums = new double[rows.Length];
        for (int frame = 0; frame < 30; frame++)
        {
            Move(frame);
            for (int i = 0; i < rows.Length; i++) sums[i] += Send(rows[i]).Counts;
        }
        return sums;
    }

    [Theory]
    [InlineData("KbmMouseX", Gyro, "Custom", "b * 0.3", 0.3)]
    [InlineData("KbmMouseY", Pitch, "Custom", "b * 0.3", 0.3)]
    [InlineData("KbmMouseX", FingerX, "Custom", "b * 0.3", 0.3)]
    [InlineData("KbmMouseY", FingerY, "Custom", "b * 0.3", 0.3)]
    [InlineData("KbmMouseX", Flick, "Custom", "b * 0.3", 0.3)]
    [InlineData("KbmMouseX", Gyro, "Custom", "a", 0)]
    [InlineData("KbmMouseX", Gyro, "Custom", "a + b", 1)]
    [InlineData("KbmMouseX", Gyro, "Custom", "max(b, 0)", 1)]
    [InlineData("KbmMouseX", Gyro, "Custom", "min(b, 0)", 0)]
    [InlineData("KbmMouseY", Pitch, "Custom", "max(b, 0)", 1)]
    [InlineData("KbmMouseX", Gyro, "Average", "", 0.5)]
    [InlineData("KbmMouseX", Flick, "Average", "", 0.5)]
    public void TheRowsCombineCountsTheMotionIn(string target, string source, string combine, string formula, double share)
    {
        string stick = target == "KbmMouseX" ? "Axis 0" : "Axis 1";
        var sums = Sum(Row(target, "", "", source), Row(target, combine, formula, stick, source));
        Assert.True(sums[0] > 10, $"{source} alone moves the pointer by {sums[0]}");
        Assert.InRange(sums[1], sums[0] * share - 1.5, sums[0] * share + 1.5);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MaxAbs")]
    [InlineData("Sum")]
    public void StrongestAndCombinedAddTheMotionToTheStick(string combine)
    {
        var alone = Row("KbmMouseX", "", "", Gyro);
        var both = Row("KbmMouseX", combine, "", "Axis 0", Gyro);
        _state.Axis[0] = 60000;
        Move(0);
        Assert.Equal(Send(alone).Counts, Send(both).Counts, 3);
        Assert.True(Send(both).Stick > 20000);
    }

    [Fact]
    public void AFormulaTakesTheStickOrTheGyro()
    {
        var alone = Row("KbmMouseX", "", "", Gyro);
        var either = Row("KbmMouseX", "Custom", "abs(a) > 0.2 ? a : b", "Axis 0", Gyro);
        Move(0);
        Assert.Equal(Send(alone).Counts, Send(either).Counts, 3);
        _state.Axis[0] = 60000;
        Move(1);
        Assert.Equal(0, Send(either).Counts, 3);
        Assert.True(Send(either).Stick > 20000);
    }

    [Fact]
    public void AFormulaTakesTheFingerOrTheGyro()
    {
        var finger = Row("KbmMouseX", "", "", FingerX);
        var either = Row("KbmMouseX", "Custom", "abs(b) > 0 ? b : a", Gyro, FingerX);
        Sum(finger);
        Move(30);
        double alone = Send(finger).Counts;
        Assert.True(alone > 0, $"the finger alone moves the pointer by {alone}");
        Assert.Equal(alone, Send(either).Counts, 3);
    }

    /// <summary>What a row of a stick and a gyro sends on one frame, each
    /// share where 1 is its own full value: the stick at its end, and a turn
    /// of 500 degrees a second.</summary>
    private (double Stick, double Gyro) Shares(string target, string formula, bool gyroFirst, double stick, double gyro)
    {
        BeginFrame.Invoke(null, null);
        FrameDeltas[Slot] = FrameSeconds;
        SourceCoercion.BeginPollFrame();
        bool x = target == "KbmMouseX";
        int axis = x ? 0 : 1;
        _state.Axis[axis] = (int)Math.Round(32767.5 + stick * 32767.5);
        _state.Gyro[x ? 1 : 0] = (float)(-gyro * 500 * Math.PI / 180);
        string of = "Axis " + axis, by = x ? Gyro : Pitch;
        var set = gyroFirst ? Row(target, "Custom", formula, by, of) : Row(target, "Custom", formula, of, by);
        var raw = (KbmRawState)Map.Invoke(null, new object[] { _state, new PadSetting(), set, "", Slot });
        double unit = SourceCoercion.MouseCountsPerUnit((float)FrameSeconds);
        return x ? (raw.PreDzMouseDeltaX / 32767.0, -raw.MouseGyroX / unit) : (-raw.PreDzMouseDeltaY / 32767.0, -raw.MouseGyroY / unit);
    }

    /// <summary>A formula's value goes out in the units of the sources it
    /// came from. A gyro that takes a stick's place takes nothing of the
    /// stick's back at its own speed, a gyro that slows a stick moves no
    /// pointer, and a gyro that does not reach a threshold sends
    /// nothing.</summary>
    [Theory]
    // One in place of the other.
    [InlineData("a != 0 ? a : b", true, 1, 0.001, 0, 0.001)]
    [InlineData("a != 0 ? a : b", true, 0.5, 0.6, 0, 0.6)]
    [InlineData("a != 0 ? a : b", true, 0.5, -0.6, 0, -0.6)]
    [InlineData("a != 0 ? a : b", true, 0.7, 0, 0.7, 0)]
    [InlineData("abs(a) > 0.2 ? a : b", false, 1, 0.6, 1, 0)]
    [InlineData("abs(a) > 0.2 ? a : b", false, 0.03, 0.6, 0, 0.6)]
    [InlineData("max(abs(a), abs(b)) * sign(a + b)", false, 0.3, -0.5, 0, -0.5)]
    [InlineData("max(abs(a), abs(b)) * sign(a + b)", true, 0.3, -0.5, 0, -0.5)]
    [InlineData("max(abs(a), abs(b)) * sign(a + b)", false, 0.5, -0.3, 0.5, 0)]
    // Both together.
    [InlineData("clamp(a + b, -1, 1)", false, 0.4, 0.3, 0.4, 0.3)]
    [InlineData("clamp(a + b, -1, 1)", false, 0.8, 0.5, 0.8, 0.2)]
    [InlineData("clamp(a + b, -1, 1)", false, 1, -0.5, 1, -0.5)]
    [InlineData("a - b", false, 0.4, 0.2, 0.4, -0.2)]
    [InlineData("a - b", true, 0.4, 0.2, -0.4, 0.2)]
    [InlineData("a * 0.7 + b * 0.3", false, 0.5, 0.6, 0.35, 0.18)]
    [InlineData("a * 0.7 + b * 0.3", true, 0.5, 0.6, 0.15, 0.42)]
    [InlineData("a != 0 ? a * 0.5 + b * 0.1 : b", true, 0.5, 0.6, 0.05, 0.3)]
    // One of the two alone.
    [InlineData("a * 0.5", false, 0.8, 0.6, 0.4, 0)]
    [InlineData("a * 0.5", true, 0.8, 0.6, 0, 0.3)]
    [InlineData("-a", true, 0.8, 0.6, 0, -0.6)]
    // One changes the other.
    [InlineData("a * (1 - abs(b))", false, 1, 0.3, 0.7, 0)]
    [InlineData("a * (1 + abs(b))", false, 0.5, 0.4, 0.7, 0)]
    [InlineData("a * (1 + abs(b))", true, 0.5, 0.4, 0, 0.6)]
    [InlineData("a * b", false, 0.5, 0.6, 0, 0.3)]
    [InlineData("(a > 0) && (b > 0) ? 1 : 0", false, 0.5, 0.6, 1, 0)]
    // A threshold in degrees a second: 0.5 is a turn of 250.
    [InlineData("b > 0.5 ? b : 0", false, 0, 0.45, 0, 0)]
    [InlineData("b > 0.5 ? b : 0", false, 0, 0.55, 0, 0.55)]
    public void EachShareKeepsTheUnitOfItsSource(string formula, bool gyroFirst, double stick, double gyro, double stickShare, double gyroShare)
    {
        foreach (string target in new[] { "KbmMouseX", "KbmMouseY" })
        {
            var sent = Shares(target, formula, gyroFirst, stick, gyro);
            Assert.True(Math.Abs(sent.Stick - stickShare) < 0.002 && Math.Abs(sent.Gyro - gyroShare) < 0.002,
                $"{target}, {formula}: the stick sends {sent.Stick:F4} for {stickShare}, the gyro {sent.Gyro:F4} for {gyroShare}");
        }
    }

    /// <summary>The counts one frame sends of a row that reads the motion of
    /// two devices, the passes of both added up as the slot adds them.</summary>
    private double SendOfTwo(MappingSet set, UserDevice[] pads)
    {
        KbmRawState sum = default;
        for (int i = 0; i < pads.Length; i++)
        {
            var raw = (KbmRawState)Map.Invoke(null,
                new object[] { pads[i].InputState, new PadSetting(), set, pads[i].InstanceGuidString, Slot });
            sum = i == 0 ? raw : KbmRawState.Combine(sum, raw);
        }
        return -sum.MouseGyroX + sum.MouseTouchX;
    }

    /// <summary>A formula reads the motion of two devices side by side, on
    /// whichever pass it is read.</summary>
    [Theory]
    [InlineData("Custom", "max(a, b)", 0.5, 0.2, 0.5)]
    [InlineData("Custom", "max(a, b)", 0.2, 0.5, 0.5)]
    [InlineData("Custom", "abs(b) > 0 ? b : a", 0.5, 0.2, 0.2)]
    [InlineData("Custom", "abs(b) > 0 ? b : a", 0.5, 0, 0.5)]
    [InlineData("Custom", "a + b", 0.5, 0.2, 0.7)]
    [InlineData("Average", "", 0.5, 0.2, 0.35)]
    [InlineData("MaxAbs", "", 0.5, 0.2, 0.7)]
    public void AFormulaReadsTheMotionOfTwoDevicesTogether(string combine, string formula, double first, double second, double sent)
    {
        var pads = new UserDevice[2];
        for (int i = 0; i < 2; i++)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            state.Gyro[1] = (float)(-(i == 0 ? first : second) * 500 * Math.PI / 180);
            SettingsManager.UserDevices.Items.Add(pads[i] = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state, CapType = InputDeviceType.Gamepad,
            });
            var setting = new UserSetting { InstanceGuid = pads[i].InstanceGuid, MapTo = Slot, IsEnabled = true };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
        }
        var set = Row("KbmMouseX", combine, formula, Gyro, Gyro);
        for (int i = 0; i < 2; i++) set.Rows[0].Sources[i].DeviceGuid = pads[i].InstanceGuidString;
        double unit = SourceCoercion.MouseCountsPerUnit((float)FrameSeconds);
        for (int frame = 0; frame < 3; frame++)
        {
            BeginFrame.Invoke(null, null);
            InputManager.EndDeviceStateMemo();
            FrameDeltas[Slot] = FrameSeconds;
            SourceCoercion.BeginPollFrame();
            Assert.Equal(sent, SendOfTwo(set, frame == 2 ? pads.Reverse().ToArray() : pads) / unit, 3);
        }
    }
}
