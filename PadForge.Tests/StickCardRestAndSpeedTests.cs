using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The live view of a stick's card at rest, and with the Speed of a
/// Keyboard + Mouse controller's cards. It shows what the engine sends.
/// </summary>
public sealed class StickCardRestAndSpeedTests
{
    private static string Text(double v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>The card's anti-dead zones and Speed beside what
    /// StickEngine.Saved holds of it.</summary>
    private static PadSetting Saved(PadViewModel pad)
    {
        var saved = StickEngine.Saved(pad);
        saved.LeftThumbAntiDeadZoneX = Text(pad.StickConfigs[0].AntiDeadZoneX); saved.LeftThumbAntiDeadZoneY = Text(pad.StickConfigs[0].AntiDeadZoneY);
        saved.RightThumbAntiDeadZoneX = Text(pad.StickConfigs[1].AntiDeadZoneX); saved.RightThumbAntiDeadZoneY = Text(pad.StickConfigs[1].AntiDeadZoneY);
        saved.LeftThumbSensitivity = Text(pad.StickConfigs[0].Sensitivity);
        saved.RightThumbSensitivity = Text(pad.StickConfigs[1].Sensitivity);
        return saved;
    }

    /// <summary>A stick that is let go sits in the middle of its card,
    /// whatever its anti-dead zone, as the engine sends nothing for it.
    /// Halfway between two raw values is no push.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void AStickAtRestShowsTheMiddle(VirtualControllerType type, int stick)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        var item = pad.StickConfigs[stick];
        item.DeadZoneX = item.DeadZoneY = 0;
        item.AntiDeadZoneX = item.AntiDeadZoneY = 20;

        Assert.Equal((0.0, 0.0), Whole(StickEngine.Show(pad, stick, 0, 0)));
        Assert.Equal((0.5, 0.5), (item.LiveX, item.LiveY));
        Assert.Equal((0.5, 0.5), (item.RawPosX, item.RawPosY));

        // One way pushed, and the other let go.
        StickEngine.Feed(pad, stick, 0.5, 0);
        Assert.True(item.LiveX > 0.6 && item.LiveY == 0.5, $"({item.LiveX}, {item.LiveY})");
        StickEngine.Feed(pad, stick, 0, -0.5);
        Assert.True(item.LiveY < 0.4 && item.LiveX == 0.5, $"({item.LiveX}, {item.LiveY})");
    }

    private static (double, double) Whole((double X, double Y) at) => (Math.Abs(at.X), Math.Abs(at.Y));

    /// <summary>A push along one way only sends nothing on the other, and the
    /// card shows nothing there, whatever the shape of the dead zone.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void APushAlongOneWayShowsNothingOnTheOther(VirtualControllerType type, int stick)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        var item = pad.StickConfigs[stick];
        foreach (var shape in Enum.GetValues<DeadZoneShape>())
        {
            item.DeadZoneShape = shape;
            item.DeadZoneX = 10; item.DeadZoneY = 0;
            StickEngine.Feed(pad, stick, 0.4, 0);
            Assert.True(item.LiveX > 0.6 && item.LiveY == 0.5 && item.RawY == 0, $"{shape}: ({item.LiveX}, {item.LiveY}), {item.RawY}");
            item.DeadZoneX = 0; item.DeadZoneY = 10;
            StickEngine.Feed(pad, stick, 0, 0.4);
            Assert.True(item.LiveY > 0.6 && item.LiveX == 0.5 && item.RawX == 0, $"{shape}: ({item.LiveX}, {item.LiveY}), {item.RawX}");
        }
    }

    public static IEnumerable<object[]> SticksAndSpeeds =>
        from stick in new[] { 0, 1 } from speed in new[] { 0.1, 0.5, 1, 2, 3, 5 } select new object[] { stick, speed };

    /// <summary>The numbers and the dot say what the controller's push is
    /// after Speed. The dot leaves the drawn dead zone at its edge, and past
    /// a full push it stops at the rim, in the direction of the
    /// push.</summary>
    [Theory]
    [MemberData(nameof(SticksAndSpeeds))]
    public void TheDotShowsTheSpeedThatIsSent(int stick, double speed)
    {
        const VirtualControllerType mouse = VirtualControllerType.KeyboardMouse;
        var pad = new PadViewModel(0) { OutputType = mouse };
        var item = pad.StickConfigs[stick];
        item.DeadZoneX = item.DeadZoneY = 8;
        item.Sensitivity = speed;
        var settings = Saved(pad);
        static double Reach(double sent) => sent == 0 ? 0 : 0.08 + Math.Min(1, sent) * 0.92;
        foreach (var (x, y) in new[] { (0.3, 0.0), (-0.3, 0.0), (0.0, 0.45), (0.0, -0.45), (0.5, -0.6), (1.0, 0.0), (0.0, -1.0), (0.0, 0.0) })
        {
            var sent = StickEngine.Send(mouse, settings, stick, x, y);
            var shown = StickEngine.Show(pad, stick, x, y);
            double wantX = Math.Clamp(sent.X, -1, 1), wantY = Math.Clamp(sent.Y, -1, 1);
            Assert.True(Math.Abs(wantX - shown.X) < 0.005 && Math.Abs(wantY - shown.Y) < 0.005,
                $"push ({x}, {y}): sent ({sent.X:0.000}, {sent.Y:0.000}), shown ({shown.X:0.000}, {shown.Y:0.000})");
            // The mouse stick's two ways are one push, the wheel's are two.
            double far = Math.Sqrt(sent.X * sent.X + sent.Y * sent.Y);
            var (dotX, dotY) = stick == 1 ? (Math.Sign(sent.X) * Reach(Math.Abs(sent.X)), Math.Sign(sent.Y) * Reach(Math.Abs(sent.Y)))
                : far == 0 ? (0, 0) : (sent.X / far * Reach(far), sent.Y / far * Reach(far));
            Assert.True(Math.Abs((item.LiveX - 0.5) * 2 - dotX) < 0.005 && Math.Abs((item.LiveY - 0.5) * 2 - dotY) < 0.005,
                $"push ({x}, {y}): the dot at ({item.LiveX:0.000}, {item.LiveY:0.000}), sent ({sent.X:0.000}, {sent.Y:0.000})");
        }
        // The input dot shows the stick itself.
        StickEngine.Feed(pad, stick, 0.3, 0);
        Assert.Equal(0.65, item.RawPosX, 3);
    }

    /// <summary>Speed belongs to the mouse and the scroll wheel. On every
    /// other type the card has no such row and nothing reads it.</summary>
    [Theory]
    [InlineData(VirtualControllerType.Xbox)]
    [InlineData(VirtualControllerType.PlayStation)]
    [InlineData(VirtualControllerType.Nintendo)]
    [InlineData(VirtualControllerType.Extended)]
    public void NoOtherTypeReadsTheSpeed(VirtualControllerType type)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        foreach (int stick in new[] { 0, 1 })
        {
            var before = StickEngine.Show(pad, stick, 0.4, -0.6);
            pad.StickConfigs[stick].Sensitivity = 0.5;
            Assert.Equal(before, StickEngine.Show(pad, stick, 0.4, -0.6));
        }
    }
}
