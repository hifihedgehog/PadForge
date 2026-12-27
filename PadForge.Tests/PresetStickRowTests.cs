using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Serialization;
using HIDMaestro;
using HIDMaestro.Internal;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The stick and trigger rows of an Extended controller's preset, from the
/// page to the axis of the report each one moves. A wheel has a row that turns
/// it, no two rows move one axis, and a row at rest leaves its axis at rest.
/// A released pedal leaves as the real one sends it, but for a controller saved
/// before PadForge knew that some of them count down: it sends what it sent.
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

    /// <summary>What HIDMaestro 2.4.3 listed for the presets whose lists 2.4.4
    /// changed, sticks before the bar and triggers after it.</summary>
    private static readonly Dictionary<string, string> Listed243 = new()
    {
        ["amazon-luna-usb"] = "X/Y Z/Rz Rx/Ry |",
        ["joypad-generic-hid"] = "X/Y Z/Rz Rx/Ry |",
        ["joypad-steam-input"] = "X/Y Z/Rz Rx/Ry | Vx Vy",
        ["logitech-driving-force"] = "|",
        ["logitech-driving-force-gt"] = "| Z",
        ["logitech-driving-force-pro"] = "|",
        ["logitech-formula-vibration"] = "| Z",
        ["logitech-g-pro-ps"] = "|",
        ["logitech-g-pro-xbox"] = "X/Y Rx/Ry | Rx Ry",
        ["logitech-g29-ps4"] = "X/Y Rx/Ry | Rx Ry",
        ["logitech-g920"] = "X/Y Rx/Ry | Rx Ry",
        ["logitech-g923-xbox"] = "X/Y Rx/Ry | Rx Ry",
        ["logitech-gt-force"] = "|",
        ["logitech-momo-force"] = "|",
        ["logitech-momo-racing"] = "|",
        ["logitech-speed-force-wireless"] = "| Z",
        ["logitech-wingman-formula-gp"] = "|",
        ["p5general-activtor"] = "X/Y Z/Rz Rx/Ry |",
        ["phoenixrc-pxrc"] = "X/Y Z/Rz Rx/Dial | Z Rz",
        ["razer-panthera-ps4"] = "Rx/Ry |",
        ["saitek-x52"] = "X/Y | Z Rz",
        ["steelseries-srws1"] = "|",
        ["thrustmaster-t-flight-hotas-4"] = "X/Y Rx/Ry | Z Rz",
        ["thrustmaster-t-flight-hotas-one"] = "X/Y Rx/Ry | Z Rz",
        ["thrustmaster-t-rudder-pedals"] = "| X",
        ["thrustmaster-t150"] = "| Slider Rz",
        ["thrustmaster-t248"] = "X/Y | Slider Rz",
        ["thrustmaster-t300rs"] = "X/Y Rx/Ry | Rx Ry",
        ["thrustmaster-t300rs-ps3"] = "X/Y | Z Rz",
        ["thrustmaster-t300rs-ps3-adv"] = "| Slider Rz",
        ["thrustmaster-t500rs"] = "X/Y | Z Rz",
        ["thrustmaster-t80"] = "Rx/Ry | Z Rz",
        ["thrustmaster-ts-pc-racer"] = "X/Y | Z Rz",
        ["thrustmaster-ts-xw"] = "X/Y | Z Rz",
        ["thrustmaster-tx-xbox"] = "X/Y | Z Rz",
    };

    /// <summary>The wheels whose pedals are on other axes since HIDMaestro
    /// 2.4.4. 2.4.3 listed the accelerator and the brake of each as its
    /// triggers, and the clutch as the second way of its stick.</summary>
    private static readonly string[] PedalsMoved =
    {
        "logitech-g-pro-xbox", "logitech-g920", "logitech-g923-xbox", "thrustmaster-t300rs-ps3", "thrustmaster-t500rs",
        "thrustmaster-ts-pc-racer", "thrustmaster-ts-xw", "thrustmaster-tx-xbox",
    };

    /// <summary>The axes behind the rows of a controller that was saved on
    /// this preset through 7.0.0, as HIDMaestro listed them then: two for each
    /// stick, and one for each trigger.</summary>
    private static (string[] Sticks, string[] Triggers) SavedLists(HMProfile preset)
    {
        if (!Listed243.TryGetValue(preset.Id, out var lists))
            return (preset.Sticks.SelectMany(stick => new[] { $"{stick.XAxis}", $"{stick.YAxis}" }).ToArray(), preset.Triggers.Select(t => $"{t.Axis}").ToArray());
        var parts = lists.Split('|').Select(part => part.Split(new[] { ' ', '/' }, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        return (parts[0], parts[1]);
    }

    /// <summary>The page of a controller that was saved with the sticks and
    /// triggers HIDMaestro listed for its preset then. It keeps their
    /// number.</summary>
    private static PadViewModel Saved(HMProfile preset)
    {
        var (sticks, triggers) = SavedLists(preset);
        var page = Page(preset.Id);
        page.ExtendedConfig.TriggerCount = 0;
        page.ExtendedConfig.ThumbstickCount = sticks.Length / 2;
        page.ExtendedConfig.TriggerCount = triggers.Length;
        page.ExtendedConfig.AxesThatCountDown = "";
        Assert.Equal((sticks.Length / 2, triggers.Length), (page.ExtendedConfig.ThumbstickCount, page.ExtendedConfig.TriggerCount));
        return page;
    }

    /// <summary>The layout the engine has of the page.</summary>
    private static CustomControllerLayout Layout(PadViewModel page)
    {
        var cfg = page.ExtendedConfig;
        return new CustomControllerLayout
        {
            Axes = cfg.ThumbstickCount * 2 + cfg.TriggerCount, Sticks = cfg.ThumbstickCount,
            Triggers = cfg.TriggerCount, Povs = cfg.PovCount, Buttons = cfg.ButtonCount, AxesThatCountDown = cfg.AxesThatCountDown,
        };
    }

    /// <summary>The controller the engine builds for the page.</summary>
    private HMaestroVirtualController Controller(PadViewModel page, bool customize)
    {
        object build = Activator.CreateInstance(typeof(InputManager).GetNestedType("ExtendedBuild", BindingFlags.NonPublic)!,
            customize, false, "", Layout(page), false, 0, 0);
        using var engine = new InputManager();
        return (HMaestroVirtualController)typeof(InputManager).GetMethod("CreateHMaestroController", Own)!
            .Invoke(engine, new[] { Extended, page.ProfileId, Slot, build })!;
    }

    /// <summary>The profile the controller is made with: the preset, or the
    /// one built from the page's counts.</summary>
    private static HMProfile Built(HMaestroVirtualController controller)
        => (HMProfile)typeof(HMaestroVirtualController).GetField("_profile", Own)!.GetValue(controller)!;

    /// <summary>HIDMaestro's encoder for the profile.</summary>
    private static HidReportBuilder Encoder(HMProfile profile)
    {
        object inner = typeof(HMProfile).GetProperty("Inner", Own)!.GetValue(profile)!;
        return (HidReportBuilder)inner.GetType().GetMethod("GetOrBuildReportBuilder", Own)!.Invoke(inner, null)!;
    }

    /// <summary>The axis rows of the page, each with its place in the raw
    /// state and its value at rest.</summary>
    private static List<(string Row, int Index, short Still)> AxisRows(PadViewModel page) => page.StickConfigs
        .SelectMany((stick, i) => new[] { ($"Stick {i + 1} X", stick.AxisXIndex, (short)0), ($"Stick {i + 1} Y", stick.AxisYIndex, (short)0) })
        .Concat(page.TriggerConfigs.Select((trigger, i) => ($"Trigger {i + 1}", trigger.AxisIndex, short.MinValue)))
        .ToList();

    /// <summary>The axes of the report with every axis row of the page at
    /// rest, but for the one at <paramref name="pushed"/>, which is at
    /// <paramref name="to"/>, its end.</summary>
    private static Dictionary<HMAxis, float> Report(PadViewModel page, HMaestroVirtualController controller, int pushed = -1, short to = short.MaxValue)
    {
        var rows = AxisRows(page);
        var raw = RawHidState.Create(rows.Count, 128, 4);
        foreach (var (_, index, rest) in rows) raw.Axes[index] = index == pushed ? to : rest;
        return new(controller.BuildRawHidState(raw, Layout(page), default).Axes);
    }

    /// <summary>The axes of the report that each axis row of the page moves
    /// when it alone is pushed to its end. HIDMaestro leaves out an axis the
    /// report does not have.</summary>
    private static List<(string Row, HMAxis[] Moved)> Rows(PadViewModel page, HMaestroVirtualController controller)
    {
        var still = Report(page, controller);
        var report = Built(controller).AvailableAxes;
        return AxisRows(page).Select(row => (row.Row, Report(page, controller, row.Index)
            .Where(axis => axis.Value != still[axis.Key] && report.Contains(axis.Key)).Select(axis => axis.Key).ToArray())).ToList();
    }

    /// <summary>The axis the wheel turns. A report built from the page's
    /// counts has it on X.</summary>
    private static HMAxis TurnOf(HMProfile wheel, bool customize) => customize ? HMAxis.X : wheel.AsWheel().Wheel.Axis;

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
            if (wheel.Moved is not [var axis] || axis != TurnOf(preset, customize)) without.Add(preset.Id);
        }
        Assert.Equal(Array.Empty<string>(), without);
    }

    /// <summary>The axis each row of the page moves, in words.</summary>
    private string Moves(PadViewModel page) => string.Join(", ", Rows(page, Controller(page, false)).Select(row => $"{row.Row} {string.Join("+", row.Moved)}".Trim()));

    /// <summary>A wheel's pedals are triggers, the clutch the last of them, a
    /// rudder is a stick with one way, and each pedal of a set is a trigger. A
    /// controller that was saved with HIDMaestro's lists keeps the clutch on
    /// its stick, the rudder on its trigger, and the RC adapter's Rx and Dial
    /// on its third stick. The second of that one moves nothing, since the
    /// triggers hold its axes. The G920's pedals are on other axes since
    /// HIDMaestro 2.4.4, and each saved row went with its pedal.</summary>
    [Theory]
    [InlineData("logitech-g29", "Stick 1 X X, Stick 1 Y, Trigger 1 Z, Trigger 2 Rz, Trigger 3 Y",
        "Stick 1 X X, Stick 1 Y Y, Trigger 1 Z, Trigger 2 Rz")]
    [InlineData("logitech-g920", "Stick 1 X X, Stick 1 Y, Trigger 1 Y, Trigger 2 Z, Trigger 3 Rz",
        "Stick 1 X X, Stick 1 Y Rz, Stick 2 X, Stick 2 Y, Trigger 1 Y, Trigger 2 Z")]
    [InlineData("thrustmaster-t-rudder-pedals", "Stick 1 X Z, Stick 1 Y, Trigger 1 X, Trigger 2 Y", "Trigger 1 X")]
    [InlineData("thrustmaster-t16000m", "Stick 1 X X, Stick 1 Y Y, Stick 2 X Rz, Stick 2 Y, Trigger 1 Slider",
        "Stick 1 X X, Stick 1 Y Y, Trigger 1 Slider, Trigger 2 Rz")]
    [InlineData("phoenixrc-pxrc", "Stick 1 X X, Stick 1 Y Y, Stick 2 X Z, Stick 2 Y Rx, Stick 3 X Ry, Stick 3 Y, Trigger 1 Rz",
        "Stick 1 X X, Stick 1 Y Y, Stick 2 X, Stick 2 Y, Stick 3 X Rx, Stick 3 Y Dial, Trigger 1 Z, Trigger 2 Rz")]
    public void ANewControllerHasThePagesRowsAndASavedOneItsOwn(string id, string page, string saved)
    {
        var preset = Presets.Single(p => p.Id == id);
        Assert.Equal((page, saved), (Moves(Page(id)), Moves(Saved(preset))));
    }

    /// <summary>A T80 was saved with as many sticks and triggers as its page
    /// has, and the numbers are all that tells the two apart. Its rows are the
    /// page's: the stick turns the wheel, and the triggers are its pedals.
    /// Through 7.0.0 the stick moved the pedals' axes, and the triggers two
    /// that no part of the wheel moves.</summary>
    [Fact]
    public void ASavedT80TurnsItsWheel()
        => Assert.Equal("Stick 1 X X, Stick 1 Y, Trigger 1 Ry, Trigger 2 Rx", Moves(Saved(Presets.Single(p => p.Id == T80))));

    private const string T80 = "thrustmaster-t80";

    /// <summary>Every row of a controller saved with HIDMaestro's lists moves
    /// what it moved then: the axis HIDMaestro listed at its place, or nothing
    /// where a trigger row holds that axis or the report no longer has it. On
    /// a wheel whose pedals went to other axes, it moves the same
    /// pedal.</summary>
    [Fact]
    public void ASavedControllersRowsMoveWhatTheyMoved()
    {
        var changed = new List<string>();
        foreach (var preset in Presets.Where(p => p.Id != T80))
        {
            var (sticks, held) = SavedLists(preset);
            string Now(string axis)
            {
                string Pedal(HMAxisRole role) => $"{preset.AsWheel().Pedals.Single(pedal => pedal.Role == role).Axis}";
                if (PedalsMoved.Contains(preset.Id))
                    axis = axis == held[0] ? Pedal(HMAxisRole.Accelerator) : axis == held[1] ? Pedal(HMAxisRole.Brake) : axis == sticks[1] ? Pedal(HMAxisRole.Clutch) : axis;
                return preset.AvailableAxes.Any(has => $"{has}" == axis) ? axis : "nothing";
            }
            var moved = sticks
                .Select((axis, i) => (Row: $"Stick {i / 2 + 1} {(i % 2 == 0 ? "X" : "Y")}", Axis: axis == "None" || held.Contains(axis) ? "nothing" : Now(axis)))
                .Concat(held.Select((axis, i) => (Row: $"Trigger {i + 1}", Axis: Now(axis))));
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
                    : Rows(page, Controller(page, customize)).Where(row => row.Moved.Contains(TurnOf(preset, customize))).Select(row => row.Row).ToArray();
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
            "logitech-formula-vibration: Y at 0.50",
            "logitech-gt-force: Y at 0.50",
            "logitech-momo-force: Y at 0.50",
            "logitech-momo-racing: Y at 0.50",
            "logitech-wingman-formula-gp: Y at 0.50",
        }, resting.Order(StringComparer.Ordinal));
    }

    /// <summary>With every row of the page at rest, every axis of the report
    /// is where HIDMaestro leaves one that nobody writes: a stick, a wheel and
    /// a rudder in the middle, and a trigger, a pedal and a throttle at the low
    /// end.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARowAtRestLeavesItsAxisAtRest(bool customize)
    {
        var restOf = typeof(HMProfile).GetMethod("RestOf", Own)!;
        var (differ, seen) = (new List<string>(), 0);
        foreach (var preset in Presets)
        {
            var page = Page(preset.Id);
            var controller = Controller(page, customize);
            foreach (var (axis, value) in Report(page, controller))
            {
                double? rest = (double?)restOf.Invoke(Built(controller), new object[] { axis });
                seen++;
                if (rest == null || Math.Abs(rest.Value - value) > 0.01) differ.Add(FormattableString.Invariant($"{preset.Id}: {axis} at {value:0.00} and not {rest:0.00}"));
            }
        }
        Assert.Equal(Array.Empty<string>(), differ);
        Assert.True(seen > Presets.Count() * 2, $"{seen} axes");
    }

    /// <summary>A stick row that moves nothing is the second way of a stick
    /// with one: a wheel's whose pedals do not share an axis, and a
    /// rudder's.</summary>
    [Fact]
    public void ARowThatMovesNothingIsTheSecondWayOfAWheelOrARudder()
    {
        var idle = new List<string>();
        foreach (var preset in Presets)
        {
            var page = Page(preset.Id);
            foreach (var row in Rows(page, Controller(page, false)))
                if (row.Moved.Length == 0 && !(preset.AsWheel()?.Wheel != null && row.Row == "Stick 1 Y")) idle.Add($"{preset.Id}: {row.Row}");
        }
        Assert.Equal(new[]
        {
            "phoenixrc-pxrc: Stick 3 Y",
            "saitek-x52: Stick 3 Y",
            "sidewinder-force-feedback-2: Stick 2 Y",
            "thrustmaster-t-flight-hotas-4: Stick 2 Y",
            "thrustmaster-t-flight-hotas-one: Stick 2 Y",
            "thrustmaster-t-rudder-pedals: Stick 1 Y",
            "thrustmaster-t16000m: Stick 2 Y",
        }, idle.Order(StringComparer.Ordinal));
    }

    /// <summary>These presets show other rows than HIDMaestro lists: a wheel's
    /// clutch is a trigger, a rudder is a stick, and each pedal of a set is a
    /// trigger. Every other preset has as many sticks and triggers as
    /// HIDMaestro lists.</summary>
    [Fact]
    public void EveryOtherPresetHasTheRowsHIDMaestroLists()
    {
        var differ = Presets.Select(p => (p.Id, Listed: $"{p.StickCount}+{p.TriggerCount}", Page(p.Id).ExtendedConfig))
            .Select(p => (p.Id, p.Listed, Shown: $"{p.ExtendedConfig.ThumbstickCount}+{p.ExtendedConfig.TriggerCount}"))
            .Where(p => p.Listed != p.Shown).Select(p => $"{p.Id} {p.Listed} to {p.Shown}").Order(StringComparer.Ordinal);
        Assert.Equal(new[]
        {
            "heusinkveld-ultimate-pedals 0+2 to 0+3",
            "logitech-g-pro-ps 1+2 to 1+3",
            "logitech-g-pro-xbox 1+2 to 1+3",
            "logitech-g25 1+2 to 1+3",
            "logitech-g27 1+2 to 1+3",
            "logitech-g29 1+2 to 1+3",
            "logitech-g29-ps4 1+2 to 1+3",
            "logitech-g920 1+2 to 1+3",
            "logitech-g923-ps 1+2 to 1+3",
            "logitech-g923-xbox 1+2 to 1+3",
            "phoenixrc-pxrc 2+2 to 3+1",
            "saitek-x52 2+2 to 3+1",
            "sidewinder-force-feedback-2 1+2 to 2+1",
            "thrustmaster-t-flight-hotas-4 1+2 to 2+1",
            "thrustmaster-t-flight-hotas-one 1+2 to 2+1",
            "thrustmaster-t-rudder-pedals 0+2 to 1+2",
            "thrustmaster-t150 1+2 to 1+3",
            "thrustmaster-t16000m 1+2 to 2+1",
            "thrustmaster-t248 1+2 to 1+3",
            "thrustmaster-t300rs 1+2 to 1+3",
            "thrustmaster-t300rs-ps3 1+2 to 1+3",
            "thrustmaster-t300rs-ps3-adv 1+2 to 1+3",
            "thrustmaster-t500rs 1+2 to 1+3",
            "thrustmaster-ts-pc-racer 1+2 to 1+3",
            "thrustmaster-ts-xw 1+2 to 1+3",
            "thrustmaster-tx-xbox 1+2 to 1+3",
            "vrs-dfp-pedals 0+2 to 0+3",
        }, differ);
        foreach (var preset in HMaestroProfileCatalog.NintendoProfiles)
            Assert.Equal((preset.StickCount, preset.TriggerCount), (HMaestroProfileCatalog.RowsOf(preset).Sticks.Length, HMaestroProfileCatalog.RowsOf(preset).Triggers.Length));
    }

    // ── Axes that count down ──

    private static List<HMProfile> CountDown => Presets.Where(p => p.AxesThatCountDown.Count > 0).ToList();

    /// <summary>The number HIDMaestro's encoder puts into the field of each
    /// axis for a state on the preset, with the two ends of the
    /// field.</summary>
    private static Dictionary<HMAxis, (int Value, int Low, int High)> Sent(HMProfile preset, Dictionary<HMAxis, float> axes)
    {
        var builder = Encoder(preset);
        var report = new BigInteger(builder.BuildReport(axes), isUnsigned: true);
        int id = builder.InputReportId != 0 ? 8 : 0;
        return builder.AxisFields.ToDictionary(axis => axis.Key, axis =>
        {
            var field = axis.Value;
            int value = (int)((report >> (field.BitOffset + id)) & ((BigInteger.One << field.BitSize) - 1));
            if (field.LogicalMin < 0 && value >> (field.BitSize - 1) == 1) value -= 1 << field.BitSize;
            return (value, field.LogicalMin, field.LogicalMax);
        });
    }

    /// <summary>A real wheel sends its highest value for a released pedal, and
    /// some flight sticks theirs for an idle throttle. Each such axis has a
    /// trigger of its own, which sends the highest value released and the
    /// lowest pressed. Two have none: the T.Flight HOTAS One's toe brakes are
    /// on pedals sold apart from it. They are released.</summary>
    [Fact]
    public void ANewControllerSendsAReleasedPedalAtTheHighEnd()
    {
        var (wrong, without) = (new List<string>(), new List<string>());
        foreach (var preset in CountDown)
        {
            var page = Page(preset.Id);
            var controller = Controller(page, false);
            var released = Sent(preset, Report(page, controller));
            var rows = Rows(page, controller).Zip(AxisRows(page), (row, place) => (row.Row, row.Moved, place.Index)).ToList();
            foreach (var axis in preset.AxesThatCountDown)
            {
                if (released[axis].Value != released[axis].High) wrong.Add($"{preset.Id}: {axis} released at {released[axis]}");
                var row = rows.SingleOrDefault(r => r.Moved.Contains(axis));
                if (row.Row == null) { without.Add($"{preset.Id}: {axis}"); continue; }
                if (!row.Row.StartsWith("Trigger", StringComparison.Ordinal)) wrong.Add($"{preset.Id}: {axis} is on {row.Row}");
                var pressed = Sent(preset, Report(page, controller, row.Index));
                if (pressed[axis].Value != pressed[axis].Low) wrong.Add($"{preset.Id}: {axis} pressed at {pressed[axis]}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(new[] { "thrustmaster-t-flight-hotas-one: Rx", "thrustmaster-t-flight-hotas-one: Ry" }, without);
        Assert.Contains("logitech-g29", CountDown.Select(p => p.Id));
        Assert.Contains("saitek-x52", CountDown.Select(p => p.Id));
    }

    /// <summary>A controller saved with PadForge 7.0.0 or before sends what it
    /// sent then: the number in the field of every row grows with the row. Its
    /// user may have set Invert on a pedal to make a game read it right. An
    /// axis that counts down and that no row of it moves is
    /// released.</summary>
    [Fact]
    public void ASavedControllerSendsWhatItSent()
    {
        var changed = new List<string>();
        foreach (var preset in CountDown)
        {
            var page = Saved(preset);
            var controller = Controller(page, false);
            var rows = Rows(page, controller).Zip(AxisRows(page), (row, place) => (row.Row, row.Moved, place.Index)).ToList();
            foreach (var row in rows)
                foreach (short at in new short[] { short.MinValue, -20000, 0, 20000, short.MaxValue })
                {
                    var sent = Sent(preset, Report(page, controller, row.Index, at));
                    foreach (var axis in row.Moved.Where(sent.ContainsKey))
                    {
                        var (value, low, high) = sent[axis];
                        double was = low + Math.Round((at + 32768) / 65535f * (double)(high - low));
                        if (value != was) changed.Add($"{preset.Id}: {row.Row} at {at} sent {was} on {axis} and sends {value}");
                    }
                }
            var still = Sent(preset, Report(page, controller));
            foreach (var axis in preset.AxesThatCountDown.Where(axis => !rows.Any(row => row.Moved.Contains(axis))))
                if (still[axis].Value != still[axis].High) changed.Add($"{preset.Id}: {axis} rests at {still[axis]}");
        }
        Assert.True(changed.Count == 0, string.Join("\n", changed));
    }

    /// <summary>The turns there and back are two roundings. In a field of ten
    /// bits a saved pedal is at most one count from where it was, over every
    /// value a row has.</summary>
    [Fact]
    public void ASavedPedalIsNeverMoreThanACountFromWhereItWas()
    {
        var fields = CountDown.SelectMany(p => p.AxesThatCountDown.Select(axis => (Preset: p, Axis: axis, Field: Sent(p, new())[axis])))
            .DistinctBy(f => (f.Field.Low, f.Field.High)).ToList();
        foreach (var (preset, axis, (_, low, high)) in fields)
            for (int at = 0; at <= ushort.MaxValue; at++)
            {
                float value = at / 65535f;
                int sent = Sent(preset, new() { [axis] = 1f - value })[axis].Value;
                Assert.InRange(sent - Math.Round(value * (double)(high - low)) - low, -1, 1);
            }
        Assert.NotEmpty(fields);
    }

    /// <summary>The preset names its axes that count down when it is picked,
    /// on a new controller and on one that had another preset or another
    /// type, and the engine's layout has them.</summary>
    [Fact]
    public void APickedPresetNamesItsAxesThatCountDown()
    {
        string Of(string id) => string.Join(' ', HMaestroProfileCatalog.GetProfileById(id).AxesThatCountDown);
        string Named(PadViewModel page) => page.ExtendedConfig.AxesThatCountDown;
        var page = Page("logitech-g29");
        Assert.Equal((Of("logitech-g29"), 3), (Named(page), Named(page).Split(' ').Length));

        page.ExtendedConfig.AxesThatCountDown = "";
        page.ProfileId = "saitek-x52";
        Assert.Equal(Of("saitek-x52"), Named(page));
        page.ProfileId = HMaestroProfileCatalog.CustomProfileId;
        Assert.Equal("", Named(page));

        page.ProfileId = "logitech-g29";
        page.ExtendedConfig.AxesThatCountDown = "";
        page.ResetSlotOwnedConfigs();
        Assert.Equal(Of("logitech-g29"), Named(page));
    }

    /// <summary>A settings file of 7.0.0 names no such axis, and one written
    /// for a controller without any still does not. The names a controller has
    /// are read back.</summary>
    [Fact]
    public void TheSettingsFileKeepsTheNames()
    {
        var file = new XmlSerializer(typeof(ExtendedSlotConfigData));
        string Written(ExtendedSlotConfig config)
        {
            var text = new StringWriter();
            file.Serialize(text, config.ToStored(Slot));
            return text.ToString();
        }
        ExtendedSlotConfig Read(string text)
        {
            var config = new ExtendedSlotConfig { AxesThatCountDown = "Slider" };
            config.TakeStored((ExtendedSlotConfigData)file.Deserialize(new StringReader(text))!, null);
            return config;
        }

        Assert.DoesNotContain("AxesThatCountDown", Written(new ExtendedSlotConfig()));
        Assert.Equal("", Read("<ExtendedSlotConfigData SlotIndex=\"0\" ThumbstickCount=\"1\" TriggerCount=\"2\" />").AxesThatCountDown);
        Assert.Contains("AxesThatCountDown=\"Y Z Rz\"", Written(new ExtendedSlotConfig { AxesThatCountDown = "Y Z Rz" }));
        Assert.Equal("Y Z Rz", Read(Written(new ExtendedSlotConfig { AxesThatCountDown = "Y Z Rz" })).AxesThatCountDown);
    }

    /// <summary>The Xbox and PlayStation controllers have no such axis, and
    /// their settings have no place for its name. Of the Nintendo ones the plain
    /// Switch 2 Pro has two.</summary>
    [Fact]
    public void TheOtherTypesHaveNoneButTheSwitch2Pro()
        => Assert.Equal(new[] { "switch2-pro-controller Y Rz" },
            new[] { HMaestroProfileCatalog.XboxProfiles, HMaestroProfileCatalog.PlayStationProfiles, HMaestroProfileCatalog.NintendoProfiles }
                .SelectMany(list => list).Select(preset => $"{preset.Id} {HMaestroProfileCatalog.AxesThatCountDownOn(preset)}")
                .Where(line => !line.EndsWith(' ')));

    // ── The report of a preset with more than 32 buttons ──

    /// <summary>Each button of the page is a bit of the report, and no two are
    /// the same one, past the 32nd too: the Saitek X52 has 34. HIDMaestro
    /// gives a gamepad's buttons their own places on the PS Move. The PS3
    /// remote's first button is its key byte, which is 255 while no key is
    /// down.</summary>
    [Fact]
    public void EachButtonOfThePageIsABitOfTheReport()
    {
        var wrong = new List<string>();
        foreach (var preset in Presets.Where(p => p.Id != "ps-move"))
        {
            var page = Page(preset.Id);
            var controller = Controller(page, false);
            BigInteger Sent(int pressed)
            {
                var raw = RawHidState.Create(AxisRows(page).Count, page.ExtendedConfig.ButtonCount, 1);
                raw.SetButton(pressed, true);
                var state = controller.BuildRawHidState(raw, Layout(page), default);
                return new BigInteger(Encoder(preset).BuildReport(buttonMask: (uint)state.Buttons, highButtons: state.HighButtons), isUnsigned: true);
            }
            var still = Sent(-1);
            var bits = Enumerable.Range(0, page.ExtendedConfig.ButtonCount).Select(i => Sent(i) ^ still).ToList();
            wrong.AddRange(Enumerable.Range(0, bits.Count).Where(i => !bits[i].IsPowerOfTwo || bits.IndexOf(bits[i]) != i).Select(i => $"{preset.Id}: button {i + 1} of {bits.Count} is {bits[i]:x}"));
        }
        Assert.Equal(new[] { "ps3-remote: button 1 of 25 is 0fe00000000" }, wrong);
        Assert.Equal(34, Page("saitek-x52").ExtendedConfig.ButtonCount);
    }

    /// <summary>What HIDMaestro is handed in place of a controller.</summary>
    private sealed class Handed : IHMaestroSubmitTarget
    {
        public readonly List<string> Said = new();
        public void SubmitState(in HMGamepadState state) => Said.Add("a state");
        public void SubmitRawReport(ReadOnlySpan<byte> report) => Said.Add($"a report of {report.Length} bytes");
        public void SubmitRawExtendedReport(ReadOnlySpan<byte> report) => Said.Add($"an extended report of {report.Length} bytes");
    }

    /// <summary>The Saitek X52 has 34 buttons and a report of 14 bytes with
    /// fields of 11, 10 and 8 bits. Its state goes to HIDMaestro, which knows
    /// that report. With Customize on, the report is made from the counts, and
    /// PadForge lays out its 20 bytes.</summary>
    [Theory]
    [InlineData(false, "a state")]
    [InlineData(true, "a report of 20 bytes")]
    public void APresetsOwnReportIsHidMaestrosToMake(bool customize, string handed)
    {
        var (settings, devices) = (SettingsManager.UserSettings, SettingsManager.UserDevices);
        var (created, enabled) = (SettingsManager.SlotCreated, SettingsManager.SlotEnabled);
        try
        {
            var device = Guid.NewGuid();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
            SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = device, IsOnline = true, InputState = new CustomInputState() });
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device, MapTo = Slot });

            var page = Page("saitek-x52");
            var said = new Handed();
            using var controller = Controller(page, customize);
            controller.CreateControllerSeam = (_, _) => null;
            controller.SubmitTargetSeam = () => said;
            controller.Connect();

            using var engine = new InputManager();
            T Of<T>(string name) => (T)typeof(InputManager).GetField(name, Own)!.GetValue(engine)!;
            engine.SlotControllerTypes[Slot] = Extended;
            engine.SlotProfileIds[Slot] = page.ProfileId;
            engine.SlotRawHidSurface[Slot] = true;
            engine.SlotCustomLayouts[Slot] = Of<CustomControllerLayout[]>("_extendedAppliedLayout")[Slot] = Layout(page);
            engine.SlotExtendedCustomize[Slot] = Of<bool[]>("_extendedAppliedCustomize")[Slot] = customize;
            Of<bool[]>("_extendedAppliedFfbEnabled")[Slot] = engine.SlotExtendedFfbEnabled[Slot];
            engine.CombinedRawHidStates[Slot] = RawHidState.Create(AxisRows(page).Count, 34, 1);
            Of<IVirtualController[]>("_virtualControllers")[Slot] = controller;
            typeof(InputManager).GetMethod("UpdateVirtualDevices", Own)!.Invoke(engine, null);

            Assert.Equal(new[] { handed }, said.Said);
        }
        finally
        {
            (SettingsManager.UserSettings, SettingsManager.UserDevices) = (settings, devices);
            (SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = (created, enabled);
        }
    }

    /// <summary>A report PadForge lays out is as long as the one the
    /// controller has, on every preset with Customize on.</summary>
    [Fact]
    public void AReportMadeFromTheCountsHasTheLengthOfTheOneLaidOut()
    {
        var other = new List<string>();
        int seen = 0;
        foreach (var preset in Presets)
        {
            var page = Page(preset.Id);
            var controller = Controller(page, true);
            if (!controller.ReportFromCounts) continue;
            seen++;
            var builder = Encoder(Built(controller));
            int has = builder.InputReportByteSize - (builder.InputReportId != 0 ? 1 : 0), laidOut = ExtendedReportPacker.ReportSize(Layout(page));
            if (has != laidOut) other.Add($"{preset.Id}: {laidOut} bytes laid out, {has} in the report");
        }
        Assert.Equal(Array.Empty<string>(), other);
        Assert.True(seen > 0);
        Assert.All(Presets, preset => Assert.False(Controller(Page(preset.Id), false).ReportFromCounts));
    }
}
