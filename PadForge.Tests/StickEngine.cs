using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// One push of a stick through Step 3 and through the page's live view, for
/// each controller type that shows stick cards. The pushes and the answers
/// are in one frame for all five: X is positive to the right, Y is positive
/// downward, and 1 is full travel.
/// </summary>
internal static class StickEngine
{
    internal static readonly VirtualControllerType[] Types =
    {
        VirtualControllerType.Xbox, VirtualControllerType.PlayStation, VirtualControllerType.Nintendo,
        VirtualControllerType.Extended, VirtualControllerType.KeyboardMouse,
    };

    /// <summary>Every type with each of its two sticks. On Keyboard + Mouse
    /// they are the mouse and the scroll wheel.</summary>
    public static IEnumerable<object[]> TypesAndSticks =>
        from type in Types from stick in new[] { 0, 1 } select new object[] { type, stick };

    internal static bool IsRaw(VirtualControllerType type)
        => type is VirtualControllerType.Nintendo or VirtualControllerType.Extended;

    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly MethodInfo Gamepad = typeof(InputManager).GetMethods(Statics)
        .Single(m => m.Name == "MapInputToGamepad" && m.GetParameters().Length == 5);
    private static readonly MethodInfo Kbm = typeof(InputManager).GetMethods(Statics)
        .Single(m => m.Name == "MapInputToKbmRaw" && m.GetParameters().Length == 5);

    internal static double Unit(short v) => v < 0 ? v / 32768.0 : v / 32767.0;
    internal static short Short(double v) => (short)Math.Clamp(Math.Round(v < 0 ? v * 32768 : v * 32767), short.MinValue, short.MaxValue);
    private static int Axis(double v) => (int)Math.Clamp(Math.Round(32767.5 + v * 32767.5), 0, 65535);

    internal static MappingSet Rows(params string[] targets)
    {
        var set = new MappingSet();
        for (int i = 0; i < targets.Length; i++)
        {
            var row = new MappingRow { Target = targets[i], LayerMask = "Base" };
            row.Sources.Add(new MappingSource { Kind = "Direct", Descriptor = "Axis " + i });
            set.Rows.Add(row);
        }
        return set;
    }

    /// <summary>What the controller of <paramref name="type"/> sends for its
    /// stick <paramref name="stick"/> pushed to (x, y).</summary>
    internal static (double X, double Y) Send(VirtualControllerType type, PadSetting settings, int stick, double x, double y,
        int sticks = 2)
    {
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        Array.Fill(state.Povs, -1);
        state.Axis[2 * stick] = Axis(x);
        state.Axis[2 * stick + 1] = Axis(y);

        if (IsRaw(type))
        {
            var layout = new CustomControllerLayout { Axes = 2 * sticks, Sticks = sticks, Triggers = 0, Buttons = 4, Povs = 0 };
            var raw = default(RawHidState);
            InputManager.EnsureRawShapeForTest(ref raw, layout);
            InputManager.MapInputToExtendedRaw(ref raw, state, settings, layout,
                Rows(Enumerable.Range(0, 2 * sticks).Select(i => "RawAxis" + i).ToArray()), "", 0);
            return (Unit(raw.Axes[2 * stick]), Unit(raw.Axes[2 * stick + 1]));
        }
        if (type == VirtualControllerType.KeyboardMouse)
        {
            var sent = (KbmRawState)Kbm.Invoke(null, new object[]
                { state, settings, Rows("KbmMouseX", "KbmMouseY", "KbmScrollH", "KbmScroll"), "", 0 });
            return stick == 0
                ? (Unit(sent.MouseDeltaX), -Unit(sent.MouseDeltaY))
                : (Unit(sent.ScrollDeltaH), -Unit(sent.ScrollDelta));
        }
        var mapped = settings;
        mapped.LeftThumbAxisX = "Axis 0"; mapped.LeftThumbAxisY = "Axis 1";
        mapped.RightThumbAxisX = "Axis 2"; mapped.RightThumbAxisY = "Axis 3";
        var pad = (Gamepad)Gamepad.Invoke(null, new object[] { state, mapped, "", 0, null });
        return stick == 0 ? (Unit(pad.ThumbLX), -Unit(pad.ThumbLY)) : (Unit(pad.ThumbRX), -Unit(pad.ThumbRY));
    }

    private static string Text(double v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>The settings the engine reads, as the page's two sticks hold
    /// them.</summary>
    internal static PadSetting Saved(PadViewModel pad) => new()
    {
        LeftThumbMaxRangeX = Text(pad.LeftMaxRangeX), LeftThumbMaxRangeY = Text(pad.LeftMaxRangeY),
        LeftThumbMaxRangeXNeg = Text(pad.LeftMaxRangeXNeg), LeftThumbMaxRangeYNeg = Text(pad.LeftMaxRangeYNeg),
        RightThumbMaxRangeX = Text(pad.RightMaxRangeX), RightThumbMaxRangeY = Text(pad.RightMaxRangeY),
        RightThumbMaxRangeXNeg = Text(pad.RightMaxRangeXNeg), RightThumbMaxRangeYNeg = Text(pad.RightMaxRangeYNeg),
        LeftThumbDeadZoneX = Text(pad.LeftDeadZoneX), LeftThumbDeadZoneY = Text(pad.LeftDeadZoneY),
        RightThumbDeadZoneX = Text(pad.RightDeadZoneX), RightThumbDeadZoneY = Text(pad.RightDeadZoneY),
        LeftThumbCenterOffsetX = Text(pad.LeftCenterOffsetX), LeftThumbCenterOffsetY = Text(pad.LeftCenterOffsetY),
        RightThumbCenterOffsetX = Text(pad.RightCenterOffsetX), RightThumbCenterOffsetY = Text(pad.RightCenterOffsetY),
        LeftThumbBoundaryMap = pad.LeftThumbBoundaryMap, RightThumbBoundaryMap = pad.RightThumbBoundaryMap,
    };

    /// <summary>Hands the page the stick's raw position the way the UI pass
    /// does for the type.</summary>
    internal static void Feed(PadViewModel pad, int stick, double x, double y)
    {
        if (IsRaw(pad.OutputType))
        {
            var item = pad.StickConfigs[stick];
            var axes = new short[8];
            axes[item.AxisXIndex] = Short(x);
            axes[item.AxisYIndex] = Short(y);
            pad.UpdateFromRawDeviceState(new RawHidState { Axes = (short[])axes.Clone(), HardwareAxes = axes });
            return;
        }
        var gp = new Gamepad();
        if (stick == 0) { gp.ThumbLX = Short(x); gp.ThumbLY = Short(-y); }
        else { gp.ThumbRX = Short(x); gp.ThumbRY = Short(-y); }
        pad.UpdateDeviceState(gp);
    }

    /// <summary>Where the live view puts the output dot for the push.</summary>
    internal static (double X, double Y) Show(PadViewModel pad, int stick, double x, double y)
    {
        Feed(pad, stick, x, y);
        var item = pad.StickConfigs[stick];
        return (Unit(item.RawX), -Unit(item.RawY));
    }

    internal static object Get(object item, string path)
    {
        var property = item.GetType().GetProperty(path);
        Xunit.Assert.True(property != null, $"{item.GetType().Name} has no {path}");
        return property.GetValue(item);
    }

    internal static void Set(object item, string path, object value)
    {
        var property = item.GetType().GetProperty(path);
        Xunit.Assert.True(property != null, $"{item.GetType().Name} has no {path}");
        property.SetValue(item, value);
    }
}
