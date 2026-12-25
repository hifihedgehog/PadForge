using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// A stick's center offset and its boundary calibration together. The saved
/// outline is in the stick's own raw frame, whichever of the two was
/// calibrated first, and the engine applies it as it is seen from the offset
/// center. The page's live view shows what the engine sends.
/// </summary>
public class StickBoundaryOffsetTests
{
    private static readonly VirtualControllerType[] Pads =
        { VirtualControllerType.Xbox, VirtualControllerType.PlayStation, VirtualControllerType.Nintendo, VirtualControllerType.Extended };

    public static IEnumerable<object[]> Calibrations =>
        from type in Pads from stick in new[] { 0, 1 }
        from offset in new[] { 5.0, -5.0 } from centerFirst in new[] { true, false }
        select new object[] { type, stick, offset, centerFirst };

    public static IEnumerable<object[]> PadsAndSticks =>
        from type in Pads from stick in new[] { 0, 1 } select new object[] { type, stick };

    /// <summary>Two laps along a circle of raw positions, as Calibrate
    /// Boundary samples them: the positions the page reads for the stick,
    /// and the calibration's own end.</summary>
    private static void SweepTheRim(PadViewModel pad, int stick, double centerX, double centerY, double radius)
    {
        var item = pad.StickConfigs[stick];
        var map = StickBoundary.NewMap();
        double px = 0, py = 0;
        for (int i = 0; i <= 720; i++)
        {
            double a = i * Math.PI / 180.0;
            StickEngine.Feed(pad, stick,
                Math.Clamp(centerX + radius * Math.Cos(a), -1, 1), Math.Clamp(centerY + radius * Math.Sin(a), -1, 1));
            double x = item.HardwareRawX / 32768.0, y = item.HardwareRawY / 32768.0;
            if (i > 0) StickBoundary.UpdateFromSegment(map, px, py, x, y);
            px = x; py = y;
        }
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(StickConfigItem).GetField("_boundaryCapture", instance)!.SetValue(item, map);
        typeof(StickConfigItem).GetMethod("StopBoundaryCalibration", instance)!.Invoke(item, new object[] { true });
        Assert.True(item.HasBoundaryCalibration);
    }

    /// <summary>What Calibrate Center writes for a stick that rests at the
    /// raw position the page reads.</summary>
    private static void RestAt(PadViewModel pad, int stick, double x, double y)
    {
        var item = pad.StickConfigs[stick];
        StickEngine.Feed(pad, stick, x, y);
        item.CenterOffsetX = Math.Round(-item.HardwareRawX / 32768.0 * 100.0, 1);
        item.CenterOffsetY = Math.Round(-item.HardwareRawY / 32768.0 * 100.0, 1);
    }

    [Theory]
    [MemberData(nameof(Calibrations))]
    public void AStickThatRestsOffCenter_ReachesFullTravelOnAllFourSides(VirtualControllerType type, int stick, double offset, bool centerFirst)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        double rest = -offset / 100.0;
        if (centerFirst) { RestAt(pad, stick, rest, rest); SweepTheRim(pad, stick, 0, 0, 1); }
        else { SweepTheRim(pad, stick, 0, 0, 1); RestAt(pad, stick, rest, rest); }
        Assert.Equal(Math.Abs(offset), Math.Abs(pad.StickConfigs[stick].CenterOffsetX), 1);
        Assert.Equal(Math.Abs(offset), Math.Abs(pad.StickConfigs[stick].CenterOffsetY), 1);

        var settings = StickEngine.Saved(pad);
        foreach (var (x, y) in new[] { (1.0, rest), (-1.0, rest), (rest, 1.0), (rest, -1.0) })
        {
            var sent = StickEngine.Send(type, settings, stick, x, y);
            var shown = StickEngine.Show(pad, stick, x, y);
            double along = Math.Abs(x) == 1 ? sent.X * x : sent.Y * y;
            double seen = Math.Abs(x) == 1 ? shown.X * x : shown.Y * y;
            Assert.True(along > 0.995, $"{type}, stick {stick}, offset {offset}: the push to ({x}, {y}) sends {along:0.000}");
            Assert.True(seen > 0.995, $"{type}, stick {stick}, offset {offset}: the push to ({x}, {y}) shows {seen:0.000}");
        }
        var center = StickEngine.Send(type, settings, stick, rest, rest);
        Assert.InRange(Math.Sqrt(center.X * center.X + center.Y * center.Y), 0, 0.01);
    }

    /// <summary>A stick whose whole range sits off center, calibrated in
    /// either order, ends as a stick with none of it: every push reads its
    /// true direction, full at the rim and half at half way.</summary>
    [Theory]
    [MemberData(nameof(Calibrations))]
    public void AnOutlineOffCenter_IsReadFromTheOffsetCenter(VirtualControllerType type, int stick, double offset, bool centerFirst)
    {
        double cx = offset / 50.0, cy = -offset / 25.0;
        const double radius = 0.6;
        var pad = new PadViewModel(0) { OutputType = type };
        if (centerFirst) { RestAt(pad, stick, cx, cy); SweepTheRim(pad, stick, cx, cy, radius); }
        else { SweepTheRim(pad, stick, cx, cy, radius); RestAt(pad, stick, cx, cy); }

        var settings = StickEngine.Saved(pad);
        for (int degrees = 0; degrees < 360; degrees += 15)
            foreach (double share in new[] { 1.0, 0.5 })
            {
                double dx = share * Math.Cos(degrees * Math.PI / 180.0), dy = share * Math.Sin(degrees * Math.PI / 180.0);
                var sent = StickEngine.Send(type, settings, stick, cx + radius * dx, cy + radius * dy);
                Assert.True(Math.Abs(sent.X - dx) < 0.02 && Math.Abs(sent.Y - dy) < 0.02,
                    $"{type}, stick {stick}: {share:P0} of the way at {degrees} degrees sends ({sent.X:0.000}, {sent.Y:0.000})");
            }
    }

    /// <summary>The live view and the engine take the offset, the outline,
    /// the dead zone and the four ranges the same way around.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void TheLiveView_ShowsWhatTheEngineSends(VirtualControllerType type, int stick)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        // No boundary is applied on Keyboard + Mouse, whose second stick is
        // the scroll wheel: each of its two ways is tuned alone.
        bool mouse = type == VirtualControllerType.KeyboardMouse;
        if (!mouse) SweepTheRim(pad, stick, 0.08, 0.15, 0.7);
        var item = pad.StickConfigs[stick];
        item.DeadZoneX = item.DeadZoneY = 12;
        item.MaxRangeX = 70; item.MaxRangeXNeg = 80; item.MaxRangeY = 90; item.MaxRangeYNeg = 60;
        item.CenterOffsetX = 7; item.CenterOffsetY = -9;

        var settings = StickEngine.Saved(pad);
        for (int degrees = 0; degrees < 360; degrees += mouse && stick == 1 ? 10 : 20)
            for (double share = 0.1; share < 0.75; share += 0.1)
            {
                double a = degrees * Math.PI / 180.0;
                double x = share * Math.Cos(a), y = share * Math.Sin(a);
                var sent = StickEngine.Send(type, settings, stick, x, y);
                var shown = StickEngine.Show(pad, stick, x, y);
                Assert.True(Math.Abs(sent.X - shown.X) < 0.01 && Math.Abs(sent.Y - shown.Y) < 0.01,
                    $"{type}, stick {stick}, push ({x:0.00}, {y:0.00}): sent ({sent.X:0.000}, {sent.Y:0.000}), shown ({shown.X:0.000}, {shown.Y:0.000})");
            }
    }

    /// <summary>Copy From brings a gamepad's outline to a Keyboard + Mouse
    /// controller, where no boundary is applied. The page draws none there,
    /// its live view shows what the engine sends, and the settings keep the
    /// outline.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void OnKeyboardAndMouse_ACopiedOutlineShowsNowhere(int stick)
    {
        const VirtualControllerType mouse = VirtualControllerType.KeyboardMouse;
        var gamepad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox };
        SweepTheRim(gamepad, stick, 0, 0, 0.7);
        var copy = new PadSetting();
        copy.CopyFromTranslated(StickEngine.Saved(gamepad), VirtualControllerType.Xbox, false, mouse, false);
        string Outline(PadSetting of) => stick == 0 ? of.LeftThumbBoundaryMap : of.RightThumbBoundaryMap;
        Assert.False(string.IsNullOrEmpty(Outline(copy)));

        var pad = new PadViewModel(0) { OutputType = mouse };
        pad.LeftThumbBoundaryMap = copy.LeftThumbBoundaryMap;
        pad.RightThumbBoundaryMap = copy.RightThumbBoundaryMap;
        pad.SyncAllConfigItemsFromVm();
        var item = pad.StickConfigs[stick];
        item.DeadZoneX = item.DeadZoneY = 12;
        Assert.Empty(item.BoundaryPolygonPoints);
        Assert.Equal("", item.BoundaryCircularityText);
        var settings = StickEngine.Saved(pad);
        foreach (double x in new[] { 0.3, 0.5, -0.65 })
        {
            double sent = StickEngine.Send(mouse, settings, stick, x, 0).X, shown = StickEngine.Show(pad, stick, x, 0).X;
            Assert.True(Math.Abs(sent - shown) < 0.01, $"stick {stick} at {x}: sent {sent:0.000}, shown {shown:0.000}");
        }
        Assert.Equal(Outline(copy), Outline(settings));
    }

    /// <summary>A stick that rests off center keeps the scroll wheel turning
    /// until its card's Center Offset takes the rest away, as Calibrate Center
    /// sets it. A way at exact rest has no input on it, or a button that is
    /// not pressed, and no offset turns the wheel there.</summary>
    [Fact]
    public void TheScrollWheelsOffset_StopsADriftingStick_AndTurnsNothingByItself()
    {
        const VirtualControllerType mouse = VirtualControllerType.KeyboardMouse;
        var pad = new PadViewModel(0) { OutputType = mouse };
        const double restX = 0.04, restY = -0.06;
        var drift = StickEngine.Send(mouse, StickEngine.Saved(pad), 1, restX, restY);
        Assert.True(drift.X > 0.03 && drift.Y < -0.05, $"the stick turns the wheel by ({drift.X:0.000}, {drift.Y:0.000})");

        RestAt(pad, 1, restX, restY);
        var settings = StickEngine.Saved(pad);
        foreach (var (what, at) in new[]
        {
            ("sent", StickEngine.Send(mouse, settings, 1, restX, restY)), ("shown", StickEngine.Show(pad, 1, restX, restY)),
            ("sent with no input", StickEngine.Send(mouse, settings, 1, 0, 0)), ("shown with no input", StickEngine.Show(pad, 1, 0, 0)),
        })
            Assert.True(Math.Abs(at.X) < 0.001 && Math.Abs(at.Y) < 0.001, $"{what}: ({at.X:0.0000}, {at.Y:0.0000})");

        // One way pushed, and the other with nothing on it.
        var sideways = StickEngine.Send(mouse, settings, 1, 0.5, 0);
        Assert.Equal((0.46, 0.0), (Math.Round(sideways.X, 2), Math.Round(Math.Abs(sideways.Y), 4)));
    }

    /// <summary>The live view of a Keyboard + Mouse controller is handed both
    /// ways of the scroll wheel, which Calibrate Center reads as
    /// well.</summary>
    [Fact]
    public void TheLiveView_IsHandedBothWaysOfTheScrollWheel()
    {
        var sticks = PadForge.Services.InputService.KbmSticks(new KbmRawState
        {
            PreDzMouseDeltaX = 1, PreDzMouseDeltaY = 2, PreDzScrollDeltaH = 3, PreDzScrollDelta = 4,
        });
        Assert.Equal(new short[] { 1, 2, 3, 4 }, new[] { sticks.ThumbLX, sticks.ThumbLY, sticks.ThumbRX, sticks.ThumbRY });
    }

    /// <summary>The page draws the outline where the input dot goes, on
    /// every type: a push to the rim lies on it, also for an outline that
    /// reaches farther one way than the other.</summary>
    [Theory]
    [MemberData(nameof(PadsAndSticks))]
    public void TheDrawnOutline_IsWhereTheInputDotGoes(VirtualControllerType type, int stick)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        SweepTheRim(pad, stick, 0.1, 0.25, 0.6);
        var item = pad.StickConfigs[stick];
        var outline = item.BoundaryPolygonPoints;
        Assert.Equal(StickBoundary.SampleCount, outline.Count);
        for (int degrees = 0; degrees < 360; degrees += 30)
        {
            double a = degrees * Math.PI / 180.0;
            StickEngine.Feed(pad, stick, 0.1 + 0.6 * Math.Cos(a), 0.25 + 0.6 * Math.Sin(a));
            double dotX = item.RawPosX * 200.0, dotY = item.RawPosY * 200.0;
            double off = outline.Min(p => Math.Sqrt((p.X - dotX) * (p.X - dotX) + (p.Y - dotY) * (p.Y - dotY)));
            Assert.True(off < 2.0, $"{type}, stick {stick}: at {degrees} degrees the dot is {off:0.0} away from the outline");
        }
    }

    private static MethodInfo Moved => typeof(StickBoundary).GetMethods()
        .SingleOrDefault(m => m.Name == "GetOrBuild" && m.GetParameters().Length == 3);

    /// <summary>With no offset a calibrated stick reads the table it always
    /// read, and the poll's read of a moved table costs no allocation.</summary>
    [Fact]
    public void NoOffset_IsTheSameTable_AndAReadAllocatesNothing()
    {
        Assert.True(Moved != null, "the boundary has no table for an offset center");
        string map = StickBoundary.Serialize(Enumerable.Range(0, StickBoundary.SampleCount).Select(i => 0.8 + 0.0003 * i).ToArray());
        var read = Moved.CreateDelegate<Func<string, int, int, double[]>>();
        Assert.Same(StickBoundary.GetOrBuild(map), read(map, 0, 0));
        Assert.Null(read("", 1638, 0));
        Assert.Null(read(null, 0, 0));

        var moved = read(map, 1638, -900);
        Assert.NotSame(StickBoundary.GetOrBuild(map), moved);
        Assert.Same(moved, read(map, 1638, -900));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) read(map, 1638, -900);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        // A slider drag passes many offsets. Each is its own table, and the
        // earlier ones still answer.
        var seen = Enumerable.Range(0, 600).Select(i => read(map, 10 * i + 10, i)).ToArray();
        Assert.Equal(600, seen.Distinct().Count());
        var again = read(map, 1638, -900);
        for (int b = 0; b < moved.Length; b++) Assert.Equal(moved[b], again[b], 9);
    }

    /// <summary>Two outlines with one offset keep two tables, and two strings
    /// with the same text share one.</summary>
    [Fact]
    public void ATable_BelongsToItsOutlineAndItsOffset()
    {
        Assert.True(Moved != null, "the boundary has no table for an offset center");
        var read = Moved.CreateDelegate<Func<string, int, int, double[]>>();
        string round = StickBoundary.Serialize(Enumerable.Repeat(0.8, StickBoundary.SampleCount).ToArray());
        string wide = StickBoundary.Serialize(Enumerable.Range(0, StickBoundary.SampleCount).Select(i => 0.9 + 0.05 * Math.Cos(i * Math.PI / 90.0)).ToArray());
        Assert.NotSame(read(round, 500, 500), read(wide, 500, 500));
        Assert.NotSame(read(round, 500, 500), read(round, 500, -500));
        Assert.NotSame(read(round, 500, 500), read(round, -500, 500));
        string sameText = new(round.AsSpan());
        Assert.Same(read(round, 500, 500), read(sameText, 500, 500));
    }
}
