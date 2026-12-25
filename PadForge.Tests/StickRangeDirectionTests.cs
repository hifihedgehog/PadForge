using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Input;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The two vertical range rows of a stick shape the push their label names,
/// on every controller type: Min Range Y (Down) at 50 percent makes a push
/// down reach full output at half travel and leaves a push up alone. The
/// field a row writes follows the type's axis, which is positive upward on
/// Xbox, PlayStation and Keyboard + Mouse and positive downward on Nintendo
/// and Extended, so a saved profile keeps what it does.
/// </summary>
public class StickRangeDirectionTests
{
    private const string DownLabel = "Pad_MinRangeYDown", UpLabel = "Pad_MaxRangeYUp";

    /// <summary>What a range row of the page binds.</summary>
    private sealed record Row(string Slider, string Box, string Digit, string Reset);

    private static readonly Lazy<string> Page = new(() => ExtrasPageTests.RepoText("PadForge.App", "Views", "PadPage.xaml"));

    private static string Path(string text, string pattern, string what)
    {
        var match = Regex.Match(text, pattern);
        Assert.True(match.Success, $"the page has no {what}");
        return match.Groups[1].Value;
    }

    private static Row RowOf(string label)
    {
        string page = Page.Value;
        int at = page.IndexOf("{Binding " + label + ",", StringComparison.Ordinal);
        Assert.True(at > 0, $"no row is named {label}");
        string row = page[at..page.IndexOf("</controls:SettingRow>", at, StringComparison.Ordinal)];
        var boxes = Regex.Matches(row, "<TextBox Text=\"\\{Binding (\\w+),");
        Assert.Equal(2, boxes.Count);
        return new Row(
            Path(row, "<Slider Value=\"\\{Binding (\\w+),", $"slider in {label}"),
            boxes[0].Groups[1].Value, boxes[1].Groups[1].Value,
            Path(row, "Command=\"\\{Binding (\\w+)\\}\"", $"reset button in {label}"));
    }

    private static Row Down => RowOf(DownLabel);
    private static Row Up => RowOf(UpLabel);

    /// <summary>How far the controller's axis goes for a push of
    /// <paramref name="y"/>, positive downward.</summary>
    private static double Sent(PadViewModel pad, int stick, double y)
        => Math.Abs(StickEngine.Send(pad.OutputType, StickEngine.Saved(pad), stick, 0, y).Y);

    private static double Shown(PadViewModel pad, int stick, double y)
        => Math.Abs(StickEngine.Show(pad, stick, 0, y).Y);

    private static void HoldsForBothRows(VirtualControllerType type, int stick, Func<PadViewModel, int, double, double> reach)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        var item = pad.StickConfigs[stick];
        double halfDown = reach(pad, stick, 0.5), halfUp = reach(pad, stick, -0.5);
        Assert.InRange(halfDown, 0.3, 0.6);
        Assert.InRange(halfUp, 0.3, 0.6);

        StickEngine.Set(item, Down.Slider, 50.0);
        Assert.True(reach(pad, stick, 0.5) > 0.99, $"{type}, stick {stick}: down at 50 percent reached {reach(pad, stick, 0.5):0.00} at half travel");
        Assert.Equal(halfUp, reach(pad, stick, -0.5), 3);
        StickEngine.Set(item, Down.Slider, 100.0);

        StickEngine.Set(item, Up.Slider, 50.0);
        Assert.True(reach(pad, stick, -0.5) > 0.99, $"{type}, stick {stick}: up at 50 percent reached {reach(pad, stick, -0.5):0.00} at half travel");
        Assert.Equal(halfDown, reach(pad, stick, 0.5), 3);
    }

    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void ARangeRow_ShapesThePushItsLabelNames(VirtualControllerType type, int stick)
        => HoldsForBothRows(type, stick, Sent);

    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void TheLiveView_ShapesTheSamePush(VirtualControllerType type, int stick)
        => HoldsForBothRows(type, stick, Shown);

    /// <summary>The Y chart's right half is the push up. Each half ends at
    /// the range the engine applies to its push.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void TheChart_EndsEachHalfAtItsOwnRange(VirtualControllerType type, int stick)
    {
        string page = Page.Value;
        int live = page.IndexOf("LiveInput=\"{Binding LiveInputY}\"", StringComparison.Ordinal);
        Assert.True(live > 0);
        string chart = page[page.LastIndexOf("<controls:CurveEditor", live, StringComparison.Ordinal)..live];
        string positive = Path(chart, " MaxRange=\"\\{Binding (\\w+)\\}\"", "MaxRange on the Y chart");
        string negative = Path(chart, " MaxRangeNeg=\"\\{Binding (\\w+)\\}\"", "MaxRangeNeg on the Y chart");

        var pad = new PadViewModel(0) { OutputType = type };
        var item = pad.StickConfigs[stick];
        StickEngine.Set(item, Down.Slider, 40.0);
        StickEngine.Set(item, Up.Slider, 70.0);

        StickEngine.Feed(pad, stick, 0, -0.5);
        Assert.Equal(0.5, item.LiveInputY, 2);
        Assert.Equal(70.0, StickEngine.Get(item, positive));
        Assert.Equal(40.0, StickEngine.Get(item, negative));
        Assert.True(Sent(pad, stick, -0.71) > 0.99);
        Assert.True(Sent(pad, stick, -0.6) < 0.95);
        Assert.True(Sent(pad, stick, 0.41) > 0.99);
        Assert.True(Sent(pad, stick, 0.3) < 0.95);
    }

    /// <summary>The value box, the digit box and the reset button of a row
    /// belong to the same range as its slider.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void ARowsBoxesAndItsReset_MoveTheRangeOfItsSlider(VirtualControllerType type, int stick)
    {
        foreach (var (row, sign) in new[] { (Down, 1), (Up, -1) })
        {
            var pad = new PadViewModel(0) { OutputType = type };
            var item = pad.StickConfigs[stick];
            double atRest = Sent(pad, stick, sign * 0.5);

            StickEngine.Set(item, row.Box, 50.0);
            Assert.Equal(50.0, StickEngine.Get(item, row.Slider));
            Assert.Equal(16384, StickEngine.Get(item, row.Digit));
            StickEngine.Set(item, row.Digit, 19661);
            Assert.Equal(60.0, (double)StickEngine.Get(item, row.Slider), 2);
            Assert.True(Sent(pad, stick, sign * 0.61) > 0.99, $"{type}, stick {stick}: {row.Slider} at 60 percent did not shape its own push");

            ((ICommand)StickEngine.Get(item, row.Reset)).Execute(null);
            Assert.Equal(100.0, StickEngine.Get(item, row.Slider));
            Assert.Equal(atRest, Sent(pad, stick, sign * 0.5), 3);
        }
    }

    /// <summary>A profile's two saved fields arrive on the page: both rows
    /// hear of it, and each shows the range the engine applies to its push.
    /// What the profile does is what it did.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void ALoadedProfile_ShowsEachRowTheRangeTheEngineApplies(VirtualControllerType type, int stick)
    {
        var pad = new PadViewModel(0) { OutputType = type };
        var item = pad.StickConfigs[stick];
        var raised = new HashSet<string>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        if (stick == 0) { pad.LeftMaxRangeY = 60; pad.LeftMaxRangeYNeg = 80; }
        else { pad.RightMaxRangeY = 60; pad.RightMaxRangeYNeg = 80; }
        pad.SyncAllConfigItemsFromVm();

        foreach (var (row, sign) in new[] { (Down, 1), (Up, -1) })
        {
            foreach (var path in new[] { row.Slider, row.Box, row.Digit }) Assert.Contains(path, raised);
            double range = (double)StickEngine.Get(item, row.Slider) / 100.0;
            Assert.True(range is 0.6 or 0.8, $"{row.Slider} shows {range}");
            Assert.True(Sent(pad, stick, sign * (range + 0.01)) > 0.99, $"{type}, stick {stick}: {row.Slider} shows {range:P0}, and that push does not reach full output");
            Assert.True(Sent(pad, stick, sign * (range - 0.1)) < 0.95, $"{type}, stick {stick}: {row.Slider} shows {range:P0}, and a shorter push reaches full output");
        }
        Assert.NotEqual(StickEngine.Get(item, Down.Slider), StickEngine.Get(item, Up.Slider));

        // The saved fields themselves keep their meaning by type.
        bool downPositive = StickEngine.IsRaw(type);
        Assert.True(Sent(pad, stick, downPositive ? 0.61 : -0.61) > 0.99);
        Assert.True(Sent(pad, stick, downPositive ? -0.61 : 0.61) < 0.95);
    }

    /// <summary>A third stick of an Extended controller, whose settings are
    /// saved under its own names.</summary>
    [Fact]
    public void AThirdStick_HasItsRowsTheRightWayUp()
    {
        var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Extended };
        pad.ExtendedConfig.ThumbstickCount = 3;
        pad.RebuildStickConfigs();
        var item = pad.StickConfigs[2];
        double Reach(double y)
        {
            var saved = new PadSetting();
            saved.SetRawMapping("RawStick2MrY", item.MaxRangeY.ToString(CultureInfo.InvariantCulture));
            saved.SetRawMapping("RawStick2MrYN", item.MaxRangeYNeg.ToString(CultureInfo.InvariantCulture));
            return Math.Abs(StickEngine.Send(VirtualControllerType.Extended, saved, 2, 0, y, sticks: 3).Y);
        }
        double halfUp = Reach(-0.5);
        Assert.InRange(halfUp, 0.3, 0.6);
        StickEngine.Set(item, Down.Slider, 50.0);
        Assert.True(Reach(0.5) > 0.99);
        Assert.Equal(halfUp, Reach(-0.5), 3);
    }

    /// <summary>The Home page's Sticks line names the direction the engine
    /// shapes, never the other one.</summary>
    [Theory]
    [MemberData(nameof(StickEngine.TypesAndSticks), MemberType = typeof(StickEngine))]
    public void TheHomePagesSticksLine_NeverNamesTheOtherDirection(VirtualControllerType type, int stick)
    {
        foreach (var (row, other) in new[] { (Down, Strings.Instance.Pad_MaxRangeYUp), (Up, Strings.Instance.Pad_MinRangeYDown) })
        {
            var pad = new PadViewModel(0) { OutputType = type };
            Assert.Empty(HomeWords(pad));
            StickEngine.Set(pad.StickConfigs[stick], row.Slider, 50.0);
            var words = HomeWords(pad);
            Assert.Single(words);
            Assert.DoesNotContain(other, words[0]);
        }
    }

    private static List<string> HomeWords(PadViewModel pad)
    {
        var method = typeof(InputService).GetMethod("AppendStickStageTokens", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var words = new List<string>();
        var args = new List<object> { words, StickEngine.Saved(pad), pad.OutputType == VirtualControllerType.KeyboardMouse };
        if (method.GetParameters().Length == 4) args.Add(StickEngine.IsRaw(pad.OutputType));
        method.Invoke(null, args.ToArray());
        return words;
    }
}
