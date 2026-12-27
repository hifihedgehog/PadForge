using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The stick rows of an Extended controller's preset, from the page to the
/// axis of the report each one moves. A wheel has a row that turns it, and no
/// two rows move one axis.
/// </summary>
// Swaps the process-global HIDMaestro context and reads the slot orders.
[Collection("SettingsManagerStatics")]
public sealed class PresetStickRowTests : IDisposable
{
    private const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
    private const VirtualControllerType Extended = VirtualControllerType.Extended;
    private const int Slot = 0;

    private static readonly FieldInfo Context =
        typeof(InputManager).GetField("_hmaestroContext", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly object _context = Context.GetValue(null);
    private readonly SavedSlotOrders _orders = new();
    private readonly HMContext _shell = (HMContext)RuntimeHelpers.GetUninitializedObject(typeof(HMContext));

    public PresetStickRowTests()
    {
        // HIDMaestro's catalog with nothing in it. It makes no device, and
        // the engine takes the preset from PadForge's own catalog.
        typeof(HMContext).GetField("_lock", Own)!.SetValue(_shell, new object());
        typeof(HMContext).GetField("_profilesById", Own)!.SetValue(_shell, new Dictionary<string, HMProfile>());
        Context.SetValue(null, _shell);
        SettingsManager.SlotOrders.Add(Slot, Extended);
    }

    public void Dispose()
    {
        Context.SetValue(null, _context);
        _orders.Dispose();
    }

    /// <summary>The presets whose rows follow what they declare. PadForge's
    /// own button tables give the rest their layout.</summary>
    private static IEnumerable<HMProfile> Presets => HMaestroProfileCatalog.ExtendedProfiles
        .Where(p => !NintendoPreviewMap.IsLettered(p.Id) && p.Id != HMaestroProfileCatalog.CustomProfileId);

    private static IEnumerable<HMProfile> Wheels => Presets.Where(p => p.AsWheel()?.Wheel != null);

    private static PadViewModel Page(string preset) => new(Slot) { OutputType = Extended, ProfileId = preset };

    /// <summary>The page of a controller that was saved with the sticks and
    /// triggers HIDMaestro lists for its preset. It keeps their number.</summary>
    private static PadViewModel Saved(HMProfile preset)
    {
        var page = Page(preset.Id);
        page.ExtendedConfig.TriggerCount = 0;
        page.ExtendedConfig.ThumbstickCount = preset.StickCount;
        page.ExtendedConfig.TriggerCount = preset.TriggerCount;
        Assert.Equal((preset.StickCount, preset.TriggerCount), (page.ExtendedConfig.ThumbstickCount, page.ExtendedConfig.TriggerCount));
        return page;
    }

    /// <summary>The controller the engine builds for the page.</summary>
    private HMaestroVirtualController Controller(PadViewModel page, bool customize)
    {
        var cfg = page.ExtendedConfig;
        var layout = new CustomControllerLayout
        {
            Axes = cfg.ThumbstickCount * 2 + cfg.TriggerCount, Sticks = cfg.ThumbstickCount,
            Triggers = cfg.TriggerCount, Povs = cfg.PovCount, Buttons = cfg.ButtonCount,
        };
        object build = Activator.CreateInstance(typeof(InputManager).GetNestedType("ExtendedBuild", BindingFlags.NonPublic)!,
            customize, false, "", layout, false, 0, 0);
        using var engine = new InputManager();
        return (HMaestroVirtualController)typeof(InputManager).GetMethod("CreateHMaestroController", Own)!
            .Invoke(engine, new[] { Extended, page.ProfileId, Slot, build })!;
    }

    /// <summary>The axis rows of the page, each with its place in the raw
    /// state and its value at rest.</summary>
    private static List<(string Row, int Index, short Still)> AxisRows(PadViewModel page) => page.StickConfigs
        .SelectMany((stick, i) => new[] { ($"Stick {i + 1} X", stick.AxisXIndex, (short)0), ($"Stick {i + 1} Y", stick.AxisYIndex, (short)0) })
        .Concat(page.TriggerConfigs.Select((trigger, i) => ($"Trigger {i + 1}", trigger.AxisIndex, short.MinValue)))
        .ToList();

    /// <summary>The axes of the report with every axis row of the page at
    /// rest, but for the one at <paramref name="pushed"/>, which is at its
    /// end.</summary>
    private static Dictionary<HMAxis, float> Report(PadViewModel page, HMaestroVirtualController controller, int pushed = -1)
    {
        var rows = AxisRows(page);
        var raw = RawHidState.Create(rows.Count, 128, 4);
        foreach (var (_, index, rest) in rows) raw.Axes[index] = index == pushed ? short.MaxValue : rest;
        return new(controller.BuildRawHidState(raw, page.ExtendedConfig.ThumbstickCount, page.ExtendedConfig.TriggerCount, default).Axes);
    }

    /// <summary>The axes of the report that each axis row of the page moves
    /// when it alone is pushed to its end.</summary>
    private static List<(string Row, HMAxis[] Moved)> Rows(PadViewModel page, HMaestroVirtualController controller)
    {
        var still = Report(page, controller);
        return AxisRows(page).Select(row => (row.Row, Report(page, controller, row.Index).Where(axis => axis.Value != still[axis.Key]).Select(axis => axis.Key).ToArray())).ToList();
    }

    /// <summary>Every wheel's first stick turns the wheel, on the preset as
    /// it is and with Customize on, where the report is built from the page's
    /// counts.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryWheelHasARowThatTurnsIt(bool customize)
    {
        Assert.NotEmpty(Wheels);
        var without = new List<string>();
        foreach (var preset in Wheels)
        {
            var page = Page(preset.Id);
            var wheel = Rows(page, Controller(page, customize)).FirstOrDefault(row => row.Row == "Stick 1 X");
            if (wheel.Moved is not [HMAxis.X]) without.Add(preset.Id);
        }
        Assert.Equal(Array.Empty<string>(), without);
    }

    /// <summary>The RC adapter's Rx and Dial are on the second stick of a new
    /// controller, and on the third of one that was saved with three. The
    /// second of that one moves nothing, since the triggers hold its axes.</summary>
    [Fact]
    public void TheRcAdapterKeepsRxAndDialOnTheStickTheyWereSavedOn()
    {
        var preset = Presets.Single(p => p.Id == "phoenixrc-pxrc");
        string Moves(PadViewModel page) => string.Join(", ", Rows(page, Controller(page, false)).Select(row => $"{row.Row} {string.Join("+", row.Moved)}".Trim()));
        Assert.Equal("Stick 1 X X, Stick 1 Y Y, Stick 2 X Rx, Stick 2 Y Dial, Trigger 1 Z, Trigger 2 Rz", Moves(Page(preset.Id)));
        Assert.Equal("Stick 1 X X, Stick 1 Y Y, Stick 2 X, Stick 2 Y, Stick 3 X Rx, Stick 3 Y Dial, Trigger 1 Z, Trigger 2 Rz", Moves(Saved(preset)));
    }

    /// <summary>Every row of a controller saved with HIDMaestro's lists moves
    /// what it moved then: the axis HIDMaestro lists at its place, or nothing
    /// where a trigger row holds that axis.</summary>
    [Fact]
    public void ASavedControllersRowsMoveWhatTheyMoved()
    {
        var changed = new List<string>();
        foreach (var preset in Presets)
        {
            var held = preset.Triggers.Select(t => t.Axis).ToList();
            var moved = preset.Sticks
                .SelectMany((stick, i) => new[] { ($"Stick {i + 1} X", stick.XAxis), ($"Stick {i + 1} Y", stick.YAxis) })
                .Select(row => (Row: row.Item1, Axis: held.Contains(row.Item2) ? "nothing" : row.Item2.ToString()))
                .Concat(held.Select((axis, i) => (Row: $"Trigger {i + 1}", Axis: axis.ToString())));
            var page = Saved(preset);
            var moves = Rows(page, Controller(page, false)).ToDictionary(row => row.Row, row => row.Moved.Length == 0 ? "nothing" : string.Join("+", row.Moved));
            foreach (var row in moved)
                if (moves[row.Row] != row.Axis) changed.Add($"{preset.Id}: {row.Row} moved {row.Axis} and moves {moves[row.Row]}");
        }
        Assert.True(changed.Count == 0, string.Join("\n", changed));
    }

    /// <summary>The recorder takes the row that turns the wheel for the
    /// wheel's, on a new controller and on a saved one, and no other row. A
    /// mouse records on it as the wheel's travel.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheRecorderKnowsTheRowThatTurnsTheWheel(bool customize)
    {
        var differ = new List<string>();
        foreach (var preset in Presets)
            foreach (var page in new[] { Page(preset.Id), Saved(preset) })
            {
                page.ExtendedConfig.Customize = customize;
                var turn = preset.AsWheel()?.Wheel == null ? Array.Empty<string>()
                    : Rows(page, Controller(page, customize)).Where(row => row.Moved.Contains(HMAxis.X)).Select(row => row.Row).ToArray();
                var sticks = page.GetSteerableSticks();
                var known = sticks.SelectMany((stick, i) => new[] { (Row: $"Stick {i + 1} X", Target: stick.XTarget), (Row: $"Stick {i + 1} Y", Target: stick.YTarget) })
                    .Where(row => RecorderService.IsVirtualWheelSteeringRow(page.Mappings.Single(m => m.TargetSettingName == row.Target)))
                    .Select(row => row.Row).ToArray();
                if (!turn.SequenceEqual(known))
                    differ.Add($"{preset.Id} with {sticks.Count}: [{string.Join(", ", turn)}] turns it, [{string.Join(", ", known)}] is known");
            }
        Assert.Equal(Array.Empty<string>(), differ);
    }

    /// <summary>A push of one row never writes over another's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoTwoRowsMoveOneAxis(bool customize)
    {
        var shared = new List<string>();
        foreach (var preset in Presets)
        {
            var page = Page(preset.Id);
            foreach (var axis in Rows(page, Controller(page, customize)).SelectMany(row => row.Moved.Select(axis => (axis, row.Row))).GroupBy(x => x.axis))
                if (axis.Count() > 1) shared.Add($"{preset.Id}: {axis.Key} moved by {string.Join(" and ", axis.Select(x => x.Row))}");
        }
        Assert.Equal(Array.Empty<string>(), shared);
    }

    /// <summary>With every row at rest, an axis that is neither the wheel's nor
    /// in HIDMaestro's lists is in the report of these wheels alone, in the
    /// middle: their report has two axes, and Y holds both pedals. On every
    /// other wheel such an axis holds a single pedal or none. It is left out,
    /// and HIDMaestro sends it released.</summary>
    [Fact]
    public void OnlyPedalsThatShareAnAxisRestInTheMiddle()
    {
        var resting = new List<string>();
        foreach (var preset in Wheels)
        {
            var page = Page(preset.Id);
            var known = preset.Sticks.SelectMany(stick => new[] { stick.XAxis, stick.YAxis }).Concat(preset.Triggers.Select(trigger => trigger.Axis))
                .Append(HMaestroProfileCatalog.WheelAxisOf(preset)).ToList();
            foreach (var (axis, value) in Report(page, Controller(page, false)))
                if (!known.Contains(axis)) resting.Add(FormattableString.Invariant($"{preset.Id}: {axis} at {value:0.00}"));
        }
        Assert.Equal(new[]
        {
            "logitech-driving-force-pro: Y at 0.50",
            "logitech-driving-force: Y at 0.50",
            "logitech-gt-force: Y at 0.50",
            "logitech-momo-force: Y at 0.50",
            "logitech-momo-racing: Y at 0.50",
            "logitech-wingman-formula-gp: Y at 0.50",
        }, resting.Order(StringComparer.Ordinal));
    }

    /// <summary>A stick row that moves nothing is there on a wheel alone, as
    /// the second way of one whose pedals do not share an axis.</summary>
    [Fact]
    public void ARowThatMovesNothingIsTheSecondWayOfAWheel()
    {
        var idle = new List<string>();
        foreach (var preset in Presets)
        {
            var page = Page(preset.Id);
            foreach (var row in Rows(page, Controller(page, false)))
                if (row.Moved.Length == 0 && !(preset.AsWheel()?.Wheel != null && row.Row == "Stick 1 Y")) idle.Add($"{preset.Id}: {row.Row}");
        }
        Assert.Equal(Array.Empty<string>(), idle);
    }

    /// <summary>These presets show other sticks than they declare: a wheel
    /// that declares none has one, and two pedals are no stick. Every other
    /// preset has what it declares.</summary>
    [Fact]
    public void EveryOtherPresetHasTheSticksItDeclares()
    {
        var differ = Presets.Select(p => (p.Id, p.StickCount, Shown: Page(p.Id).ExtendedConfig.ThumbstickCount))
            .Where(p => p.StickCount != p.Shown).Select(p => $"{p.Id} {p.StickCount} to {p.Shown}").Order(StringComparer.Ordinal);
        Assert.Equal(new[]
        {
            "logitech-driving-force 0 to 1",
            "logitech-driving-force-gt 0 to 1",
            "logitech-driving-force-pro 0 to 1",
            "logitech-formula-vibration 0 to 1",
            "logitech-g-pro-ps 0 to 1",
            "logitech-g-pro-xbox 2 to 1",
            "logitech-g29-ps4 2 to 1",
            "logitech-g920 2 to 1",
            "logitech-g923-xbox 2 to 1",
            "logitech-gt-force 0 to 1",
            "logitech-momo-force 0 to 1",
            "logitech-momo-racing 0 to 1",
            "logitech-speed-force-wireless 0 to 1",
            "logitech-wingman-formula-gp 0 to 1",
            "phoenixrc-pxrc 3 to 2",
            "steelseries-srws1 0 to 1",
            "thrustmaster-t150 0 to 1",
            "thrustmaster-t300rs 2 to 1",
            "thrustmaster-t300rs-ps3-adv 0 to 1",
            "thrustmaster-t80 1 to 2",
        }, differ);
        foreach (var preset in HMaestroProfileCatalog.NintendoProfiles)
            Assert.Equal(preset.Sticks, HMaestroProfileCatalog.SticksOf(preset));
    }
}
