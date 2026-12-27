using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.AnalogKeyboard;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// A source's switches and dials stand where its row reads them and nowhere
/// else. Every kind of input is read on every kind of row, in every mode, with
/// each setting off and on over one run of movement, and the page's answer is
/// held against whether the row sent anything different. Half could be turned
/// on for a finger on any row and for a gyro's turn on a stick or a trigger,
/// where nothing reads it, and the dials stood the same way.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class SourceSwitchesTests : IDisposable
{
    private const int Slot = 3;
    // A device of its own: the readers keep a window for each.
    private const string Device = "5a1e67c0-2d0b-4c57-9a53-3f6d8c1b7e67";
    private const double Frame = 0.004;
    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic;

    /// <summary>How a row reads its sources: as a press, as a two-way axis or
    /// as a pull (SourceEvaluator's three evaluators).</summary>
    public enum Lane { Press, Axis, Pull }

    /// <summary>Every kind of row, with the evaluator Step 3 reads it
    /// through.</summary>
    public static TheoryData<string, MappingCategory, Lane> Rows => new()
    {
        { "ButtonA", MappingCategory.Buttons, Lane.Press },
        { "DPadUp", MappingCategory.DPad, Lane.Press },
        { "KbmKey41", MappingCategory.Buttons, Lane.Press },
        { "MidiNote0", MappingCategory.Buttons, Lane.Press },
        { "VrLTriggerClick", MappingCategory.Buttons, Lane.Press },
        { "TouchpadClick", MappingCategory.Touchpad, Lane.Press },
        { "LeftThumbAxisX", MappingCategory.LeftStick, Lane.Axis },
        { "RightThumbAxisY", MappingCategory.RightStick, Lane.Axis },
        { "RawAxis0", MappingCategory.LeftStick, Lane.Axis },
        { "KbmMouseX", MappingCategory.LeftStick, Lane.Axis },
        { "KbmMouseY", MappingCategory.LeftStick, Lane.Axis },
        { "KbmScroll", MappingCategory.RightStick, Lane.Axis },
        { "KbmScrollH", MappingCategory.RightStick, Lane.Axis },
        { "MidiCC0", MappingCategory.LeftStick, Lane.Axis },
        { VrLayout.LStickX, MappingCategory.LeftStick, Lane.Axis },
        { "TouchpadX1", MappingCategory.Touchpad, Lane.Axis },
        { MappingSetMigrator.MotionPitchTarget, MappingCategory.Motion, Lane.Axis },
        { "LeftTrigger", MappingCategory.Triggers, Lane.Pull },
        { "RawAxis4", MappingCategory.Triggers, Lane.Pull },
        { VrLayout.LTrigger, MappingCategory.Triggers, Lane.Pull },
        { VrLayout.LGrip, MappingCategory.Triggers, Lane.Pull },
        { "PressureButtonA", MappingCategory.Buttons, Lane.Pull },
    };

    private const string Stick = "Axis 0", Trigger = "Axis 2", SliderOne = "Slider 0", Relative = "Axis 5", RelativeSlider = "Slider 1";
    private const string Pointer = "Mouse Position X";

    /// <summary>Every kind of input. Axis 5 and Slider 1 are marked as moving
    /// relatively, and the mouse pointer's place steers by a smoothing of its
    /// own.</summary>
    private static readonly string[] Inputs =
    {
        Stick, Trigger, "Gamepad LeftStickX", SliderOne, Relative, RelativeSlider,
        "Gyro Pitch", "Gyro Yaw", "Gyro Roll", "Gyro Horizontal", "Gyro Lean X", "Gyro Tilt X",
        "Mouse Motion X", "Mouse Travel X", "Wheel Travel", Pointer,
        "Touchpad 0 Finger 0 X", "Touchpad 0 Finger 0 Y", "Touchpad 0 Finger 0 X Right", "Touchpad 0 Finger 0 Pressure",
        "Touchpad 0 Pointer X", "Touchpad 0 Finger 0 Ring", "Touchpad 0 PinchAxis", "Touchpad 0 Finger 0 Down",
        "Gamepad LeftStickRing", "Motion Lean", "Motion Shake", "Button 0", "POV 0 Up",
        "Midi Note 0", "Midi CC 0", "Midi Pitch", "IR Pointer X", "IR Brightness", "Ring-Con Squeeze", "Balance Lean X",
        "Analog Key W", "Rumble Low",
    };

    private static readonly string[] Modes = { "Direct", "Toggle", "RapidTrigger", "Incremental", "Ramped" };

    private const string Half = "Half", Either = "Bidirectional", Flip = "Flip Output", Accel = "Acceleration";

    /// <summary>Each switch and dial, and what setting it writes.</summary>
    private static readonly (string Name, Action<MappingSource> Set)[] Settings =
    {
        (Half, s => s.HalfAxis = true),
        (Either, s => s.Bidirectional = true),
        (Flip, s => s.InvertOutput = true),
        (Accel, s => s.ParamAccel = 2),
        ("Curve", s => s.ParamCurveExponent = 2),
        ("Outer Range", s => s.ParamRangeOuter = 0.5),
        ("Anti-Deadzone", s => s.ParamAntiDeadzone = 0.3),
        ("Deadzone Shape", s => { s.ParamStickDeadZoneShape = 1; s.ParamStickDeadZoneInner = 0.4; }),
    };

    /// <summary>Read, and never offered: the page gives Half to no Motion Lean
    /// and to no pointer's place, and Flip Output to neither a pointer's place
    /// nor a slider marked as moving relatively.</summary>
    private static bool IsNeverOffered(string input, string setting)
        => (setting == Half && input is "Motion Lean" or Pointer)
        || (setting == Flip && input is Pointer or RelativeSlider);

    /// <summary>The movement, to the one side and then to the other. Its steps
    /// are small, since a latching mode shows a setting only by the frame its
    /// latch turns on.</summary>
    private static readonly double[] Run = Steps(0, .95, .3, .7, 0, -.95, -.3, 0).ToArray();

    private static IEnumerable<double> Steps(params double[] stops)
    {
        double at = stops[0];
        yield return at;
        foreach (double stop in stops.Skip(1))
        {
            while (Math.Abs(stop - at) > 0.023) yield return at += 0.023 * Math.Sign(stop - at);
            yield return at = stop;
        }
    }

    private static readonly IDictionary MouseVelocity =
        (IDictionary)typeof(SourceCoercion).GetField("_jc2MouseVelocity", Statics)!.GetValue(null);
    private static readonly FieldInfo PollFrame = typeof(SourceCoercion).GetField("_pollFrameSeq", Statics);

    private readonly TouchpadInputState _pad = new(2);
    private readonly CustomInputState _state;
    private double _at;
    private long _now;

    private readonly Func<string, int, SourceCoercion.GyroTuning> _tuning = SourceCoercion.GyroTuningProvider;
    private readonly Func<string, int, (float, float, float)> _bias = SourceCoercion.GyroBiasProvider;
    private readonly Func<int, bool> _engage = SourceCoercion.AimEngageStateProvider;
    private readonly Func<int, string, int, Engine.Touchpad.TouchpadGestureSettings> _touch = SourceCoercion.TouchpadMouseSettingsProvider;
    private readonly Func<string, (float, float, float)> _gravity = SourceCoercion.GravityProvider;
    private readonly Func<string, int, GyroTiltGravitySample?> _tilt = SourceCoercion.GyroTiltGravityProvider;
    private readonly Func<string, string, bool> _rests = SourceCoercion.SourceRestsAtZeroProvider;
    private readonly Func<(float, float)> _cursor = SourceCoercion.MouseCursorProvider;
    private readonly Func<(double, double, double, double, double)?> _cursorPoint = SourceCoercion.MouseCursorPointProvider;
    private readonly Func<int, string, int, string, float> _gesture = SourceCoercion.TouchpadGestureAxisProvider;
    private readonly Func<string, float> _shake = SourceCoercion.ShakeEnvelopeProvider;
    private readonly Func<int, long> _rumble = SourceCoercion.SlotRumbleProvider;
    private readonly Func<string, int, (float, float)> _ir = SourceCoercion.IrTuningProvider;
    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool _stale = InputService.VmMappingsStale, _suppress = InputService.SuppressMappingEditPush;

    public SourceSwitchesTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning
        {
            SensH = 1, SensV = 1, OutputCurve = "Linear", Space = "Local", Grip = "Pointing",
        };
        SourceCoercion.GyroBiasProvider = null;
        SourceCoercion.AimEngageStateProvider = null;
        SourceCoercion.TouchpadMouseSettingsProvider = null;
        SourceCoercion.GravityProvider = _ => Tilted();
        SourceCoercion.GyroTiltGravityProvider = (_, _) => { var (x, y, z) = Tilted(); return new(x, y, z, 1); };
        SourceCoercion.SourceRestsAtZeroProvider = InputManager.SourceRestsAtZero;
        SourceCoercion.MouseCursorProvider = () => ((float)_at, (float)_at);
        SourceCoercion.MouseCursorPointProvider = null;
        SourceCoercion.TouchpadGestureAxisProvider = (_, _, _, _) => (float)_at;
        SourceCoercion.ShakeEnvelopeProvider = _ => (float)Math.Max(0, _at);
        SourceCoercion.SlotRumbleProvider = _ => LfeOutputState.Pack((ushort)(Math.Max(0, _at) * 65535), 0, 0, 0);
        SourceCoercion.IrTuningProvider = null;
        SourceCoercion.ResetGyroLeanNeutral();
        _state = new CustomInputState
        {
            Touchpads = new[] { _pad },
            Midi = new MidiInputState(),
            AnalogKeys = new AnalogKeyInputState(),
        };
        Array.Fill(_state.Axis, 32768);
        Array.Fill(_state.Povs, -1);
    }

    public void Dispose()
    {
        SourceCoercion.GyroTuningProvider = _tuning;
        SourceCoercion.GyroBiasProvider = _bias;
        SourceCoercion.AimEngageStateProvider = _engage;
        SourceCoercion.TouchpadMouseSettingsProvider = _touch;
        SourceCoercion.GravityProvider = _gravity;
        SourceCoercion.GyroTiltGravityProvider = _tilt;
        SourceCoercion.SourceRestsAtZeroProvider = _rests;
        SourceCoercion.MouseCursorProvider = _cursor;
        SourceCoercion.MouseCursorPointProvider = _cursorPoint;
        SourceCoercion.TouchpadGestureAxisProvider = _gesture;
        SourceCoercion.ShakeEnvelopeProvider = _shake;
        SourceCoercion.SlotRumbleProvider = _rumble;
        SourceCoercion.IrTuningProvider = _ir;
        SourceCoercion.ResetGyroLeanNeutral();
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        SettingsManager.SlotMappingSets = _sets;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        InputService.VmMappingsStale = _stale;
        InputService.SuppressMappingEditPush = _suppress;
    }

    /// <summary>A pad lying flat, tilted to the side by up to 60 degrees.</summary>
    private (float, float, float) Tilted()
        => ((float)(9.81 * Math.Sin(_at * Math.PI / 3)), (float)(9.81 * Math.Cos(_at * Math.PI / 3)), 0f);

    /// <summary>One frame of the movement on every input at once.</summary>
    private void Move(double to, bool pointerRow)
    {
        double moved = to - _at, up = Math.Max(0, to);
        _at = to;
        _now += (long)(Frame * System.Diagnostics.Stopwatch.Frequency);
        SourceCoercion.BeginPollFrame();
        int both = (int)Math.Round(32768 + to * 32767), one = (int)Math.Round(up * 65535);
        _state.Axis[0] = _state.Axis[3] = _state.Axis[5] = both;
        _state.Axis[2] = one;
        _state.Sliders[0] = one;
        _state.Sliders[1] = both;
        _state.Gyro[0] = _state.Gyro[1] = _state.Gyro[2] = (float)(to * 500 * Math.PI / 180);
        _state.MouseRawDX = _state.MouseRawWheel = (int)Math.Round(moved * 1000);
        _pad.FingerDown[0] = true;
        // A pointer or scroll row reads the way a finger went on the frame,
        // where a 128th of the pad is a full deflection.
        _pad.FingerX[0] = _pad.FingerY[0] = pointerRow ? _pad.FingerX[0] + (float)to / 128 : (float)(0.5 + to * 0.5);
        _pad.FingerPressure[0] = (float)up;
        _state.Buttons[0] = _state.Midi.Notes[0] = to > 0.5;
        _state.Buttons[1] = to > 0.2;
        _state.Buttons[2] = to < -0.2;
        _state.Povs[0] = to > 0.5 ? 0 : -1;
        _state.Midi.Cc[0] = (byte)Math.Round(up * 127);
        _state.Midi.PitchBend = both;
        _state.Ir.Detected = true;
        _state.Ir.X = (float)(to / 2);
        _state.JoyConIrIntensity = _state.RingConStrain = (float)up;
        _state.AnalogKeys.Set(AnalogKeyCodes.W, (float)up);

        // Mouse Motion is a speed over a window of real time: the reader takes
        // the frame's answer from here.
        if (!MouseVelocity.Contains(Device))
            SourceCoercion.EvaluateForBipolarAxisTarget(_state, new MappingSource { Descriptor = "Mouse Motion X" }, Slot, false, Device);
        object velocity = MouseVelocity[Device];
        velocity!.GetType().GetField("FrameSeq")!.SetValue(velocity, PollFrame.GetValue(null));
        velocity.GetType().GetField("CpsX")!.SetValue(velocity, (float)(to * 16000));
    }

    private double Send(MappingSource src, string target, Lane lane, SourceKindRuntime rt)
    {
        if (lane == Lane.Press)
            return SourceEvaluator.EvaluateForButtonTarget(_state, src, 50, Slot, target, 0, rt, Frame, Device) ? 1 : 0;
        if (lane == Lane.Pull)
            return SourceEvaluator.EvaluateForTriggerTarget(_state, src, Slot, target, 0, rt, Frame, Device);
        // The two pointer rows count a gyro's turn and a finger on lanes of
        // their own, in every mode that reads the input (TickGyroMouseSources
        // and TickTouchpadMouseSources).
        bool x = target == "KbmMouseX";
        if ((x || target == "KbmMouseY") && src.Kind is not ("Incremental" or "Ramped"))
        {
            if (SourceCoercion.IsGyroDescriptor(src.Descriptor) && !SourceCoercion.IsGravityTiltFamilyDescriptor(src.Descriptor))
            {
                var turn = SourceCoercion.ReadGyroMouseCounts(_state, src, Slot, Device, (float)Frame, x);
                return x ? turn.X : turn.Y;
            }
            if (SourceCoercion.IsTouchpadFingerAxisDescriptor(src.Descriptor))
            {
                var way = SourceCoercion.ReadTouchpadMouseCounts(_state, src, Slot, Device, (float)Frame, x, _now,
                    System.Diagnostics.Stopwatch.Frequency);
                return x ? way.X : way.Y;
            }
        }
        return SourceEvaluator.EvaluateForBipolarAxisTarget(_state, src, Slot, target, 0, rt, Frame, Device);
    }

    private static MappingSource Source(string input, string mode, bool half) => new()
    {
        Kind = mode, Descriptor = input, HalfAxis = half,
        ParamAxisRelative = input is Relative or RelativeSlider,
        ParamTravelCounts = input is Relative or RelativeSlider ? 32767 : 1000,
        ParamTravelSmoothingMs = input == Pointer ? 5 : 0,
        ParamUp = "Button 1", ParamDown = "Button 2", ParamSticky = false,
    };

    /// <summary>Whether setting each switch and dial changes what the row
    /// sends, by mode, by Half and by setting.</summary>
    private Dictionary<(string Mode, bool Half, string Setting), bool> ReadByTheRow(string input, string target, Lane lane)
    {
        var runs = new List<(string Mode, bool Half, string Setting, MappingSource Source, SourceKindRuntime Runtime, double[] Sent)>();
        foreach (string mode in Modes)
            foreach (bool half in new[] { false, true })
            {
                void Add(string setting, MappingSource src)
                    => runs.Add((mode, half, setting, src, new SourceKindRuntime(), new double[Run.Length]));
                Add(null, Source(input, mode, half));
                foreach (var (name, set) in Settings)
                {
                    if (name == Half && half) continue;
                    var src = Source(input, mode, half);
                    set(src);
                    Add(name, src);
                }
            }
        bool pointerRow = target.StartsWith("KbmMouse", StringComparison.Ordinal) || target.StartsWith("KbmScroll", StringComparison.Ordinal);
        _pad.FingerX[0] = 0.55f;
        for (int frame = 0; frame < Run.Length; frame++)
        {
            Move(Run[frame], pointerRow);
            foreach (var run in runs)
            {
                run.Runtime.FrameSeq++;
                run.Sent[frame] = Send(run.Source, target, lane, run.Runtime);
            }
        }
        var read = new Dictionary<(string, bool, string), bool>();
        double[] plain = null;
        foreach (var run in runs)
        {
            if (run.Setting == null) plain = run.Sent;
            else read[(run.Mode, run.Half, run.Setting)] = run.Sent.Where((v, i) => Math.Abs(v - plain![i]) > 1e-5).Any();
        }
        return read;
    }

    /// <summary>An answer of the page's, or what stood in its place before it
    /// had one.</summary>
    private static bool Answer(object holder, string name, string before)
        => (bool)(holder.GetType().GetProperty(name) ?? holder.GetType().GetProperty(before)!).GetValue(holder)!;

    /// <summary>What the page offers for a source that holds a shaping
    /// value.</summary>
    private static bool Offers(IMappingSourceLine line, string setting)
    {
        object shaping = line.GetType().GetProperty("ShapingHolder")!.GetValue(line);
        return setting switch
        {
            Half => !line.IsLineKeyMode && line.IsHalfAxisApplicable,
            Either => !line.IsLineKeyMode && Answer(line, "IsBidirectionalApplicable", "LineHalf"),
            Flip => !line.IsLineKeyMode && Answer(line, "IsInvertOutputApplicable", null),
            Accel => !line.IsLineKeyMode && Answer(line, "IsParamAccelApplicable", null),
            "Deadzone Shape" => Answer(shaping, "IsDeadZoneShapingShown", "IsShapingShown"),
            _ => Answer(shaping, "IsShapingShown", null),
        };
    }

    /// <summary>The source as its row's first and as an added one.</summary>
    private static IEnumerable<(string Which, IMappingSourceLine Line)> Lines(string input, string mode, bool half, string target, MappingCategory category)
    {
        var src = Source(input, mode, half);
        src.ParamCurveExponent = 1.5;

        var first = new MappingItem(target, target, category);
        first.LoadDescriptor(input);
        first.LoadShapingAndGates(src);
        first.LoadMouseTravel(src);
        first.PrimaryKindSource.Kind = mode;
        first.PrimaryKindSource.ParamCurveExponent = 1.5;
        first.IsHalfAxis = half;
        yield return ("first", first);

        var row = new MappingItem(target, target, category);
        row.LoadDescriptor("Button 9");
        var added = MappingSourceItem.FromDomain(src);
        row.ExtraSources.Add(added);
        yield return ("added", added);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void ASwitchStandsWhereTheRowReadsIt(string target, MappingCategory category, Lane lane)
    {
        var wrong = new List<string>();
        int read = 0;
        foreach (string input in Inputs)
        {
            var byRow = ReadByTheRow(input, target, lane);
            foreach (var ((mode, half, setting), reads) in byRow)
            {
                if (reads) read++;
                foreach (var (which, line) in Lines(input, mode, half, target, category))
                {
                    bool offered = Offers(line, setting);
                    if (offered == reads || (reads && IsNeverOffered(input, setting))) continue;
                    wrong.Add($"{setting} on {input} ({which}, {mode}{(half ? ", Half on" : "")}): "
                        + (offered ? "offered, not read" : "read, not offered"));
                }
            }
        }
        Assert.True(read > 0, "The movement shows no setting at work.");
        Assert.True(wrong.Count == 0, $"{target}: {wrong.Count} of the page's answers are wrong.\n" + string.Join("\n", wrong.Take(60)));
    }

    /// <summary>Another input picked for an added source keeps Half where the
    /// new input has the switch, and turns it off where it has none. Half
    /// stayed on behind a dimmed box there and went on halving the
    /// input.</summary>
    [Theory]
    [InlineData("LeftThumbAxisX", MappingCategory.LeftStick, "Axis 1", true)]
    [InlineData("LeftThumbAxisX", MappingCategory.LeftStick, "Mouse Position X", false)]
    [InlineData("LeftThumbAxisX", MappingCategory.LeftStick, "Button 3", false)]
    [InlineData("ButtonA", MappingCategory.Buttons, "Motion Lean", false)]
    [InlineData("ButtonA", MappingCategory.Buttons, "Axis 4", true)]
    public void AnotherInputKeepsHalfOnlyWhereItHasTheSwitch(string target, MappingCategory category, string picked, bool half)
    {
        var row = new MappingItem(target, target, category);
        row.LoadDescriptor("Button 9");
        var added = MappingSourceItem.FromDomain(new MappingSource { Descriptor = "Axis 0", HalfAxis = true, Invert = true });
        row.ExtraSources.Add(added);
        Assert.True(added.HalfAxis);
        added.SelectedInput = new InputChoice { Descriptor = picked, DeviceGuid = Device, DeviceLabel = "Pad" };
        Assert.Equal(picked, added.Descriptor);
        Assert.Equal((half, half), (added.HalfAxis, added.IsHalfAxisApplicable));
        // Which way it pushes is the row's, whatever the input.
        Assert.True(added.Invert);
    }

    /// <summary>A finger's place on a touchpad row is read as a place in
    /// every mode but Toggle, which reads its input as a press past the
    /// deadzone. The Deadzone slider stood on all four rows and changed
    /// nothing.</summary>
    [Theory]
    [InlineData("TouchpadX1")]
    [InlineData("TouchpadY1")]
    [InlineData("TouchpadX2")]
    [InlineData("TouchpadY2")]
    public void TheDeadzoneStandsOnAPlaceRowOnlyWhereItIsRead(string target)
    {
        var wrong = new List<string>();
        var kept = new HashSet<string>();
        foreach (string input in Inputs)
            foreach (string mode in Modes)
            {
                (MappingSource Source, SourceKindRuntime Runtime) With(int deadZone)
                {
                    var src = Source(input, mode, false);
                    src.DeadZone = deadZone;
                    return (src, new SourceKindRuntime());
                }
                var runs = new[] { With(10), With(90) };
                bool reads = false;
                foreach (double at in Run)
                {
                    Move(at, pointerRow: false);
                    // The movement loads both sides of a balance board alike.
                    if (input == "Balance Lean X")
                        (_state.Axis[0], _state.Axis[3]) = ((int)(32768 + (1 - at) * 16000), (int)(32768 + (1 + at) * 16000));
                    var sent = runs.Select(run =>
                    {
                        run.Runtime.FrameSeq++;
                        return Send(run.Source, target, Lane.Axis, run.Runtime);
                    }).ToArray();
                    reads |= Math.Abs(sent[0] - sent[1]) > 1e-5;
                }
                foreach (var (which, line) in Lines(input, mode, false, target, MappingCategory.Touchpad))
                {
                    if (!line.ShowsLineDeadZone) continue;
                    if (reads) kept.Add(which + " " + mode);
                    else wrong.Add($"{input} ({which}, {mode})");
                }
            }
        Assert.True(wrong.Count == 0, $"{target}: the slider stands and changes nothing on\n" + string.Join("\n", wrong));
        Assert.Equal(new[] { "added Toggle", "first Toggle" }, kept.OrderBy(k => k));
    }

    /// <summary>A saved value on a row that does not read it stays saved: the
    /// page loads it, offers no switch for it, and saves it again.</summary>
    [Fact]
    public void AValueTheRowDoesNotReadStaysSaved()
    {
        MappingSource Saved(string input) => new()
        {
            Descriptor = input, HalfAxis = true, Bidirectional = true, InvertOutput = true, ParamAccel = 1.5,
            ParamCurveExponent = 2, ParamRangeOuter = 0.8, ParamAntiDeadzone = 0.1,
            ParamStickDeadZoneShape = 1, ParamStickDeadZoneInner = 0.05,
        };
        string[] targets = { "LeftThumbAxisX", "RightTrigger", "ButtonA" };
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
        SettingsManager.SlotCreated[0] = true;
        SettingsManager.SlotMappingSets[0] = new MappingSet
        {
            Rows = targets.Select(t => new MappingRow
            {
                Target = t, LayerMask = "Base",
                Sources = new List<MappingSource> { Saved("Touchpad 0 Finger 0 X"), Saved("Gyro Pitch"), Saved("Touchpad 0 Finger 0 Pressure") },
            }).ToList(),
        };
        InputService.VmMappingsStale = false;
        InputService.SuppressMappingEditPush = false;
        var vm = new MainViewModel();
        var ss = new SettingsService(vm);
        typeof(InputService).GetMethod("RefreshMappingsCore", Statics)!.Invoke(null, new object[] { vm.Pads[0] });

        var stick = vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "LeftThumbAxisX");
        Assert.True(stick.IsHalfAxis);
        Assert.False(stick.IsHalfAxisApplicable);
        Assert.True(stick.IsInvertApplicable);
        vm.Pads[0].MappingsViewLoaded = true;
        ss.PushUiExtraSourcesIntoSlotMappingSets();

        foreach (string target in targets)
        {
            var sources = SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == target && r.LayerMask == "Base").Sources;
            Assert.Equal(3, sources.Count);
            foreach (var s in sources)
            {
                Assert.True(s.HalfAxis && s.Bidirectional && s.InvertOutput, target + " " + s.Descriptor);
                Assert.Equal(1.5, s.ParamAccel);
                Assert.Equal(2, s.ParamCurveExponent);
                Assert.Equal(0.8, s.ParamRangeOuter, 6);
                Assert.Equal(0.1, s.ParamAntiDeadzone, 6);
                Assert.Equal(1, s.ParamStickDeadZoneShape);
                Assert.Equal(0.05, s.ParamStickDeadZoneInner, 6);
            }
        }
    }
}
