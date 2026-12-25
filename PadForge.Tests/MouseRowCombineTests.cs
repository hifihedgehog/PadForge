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
}
