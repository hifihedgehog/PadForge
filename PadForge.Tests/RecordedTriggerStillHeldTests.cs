using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The buttons of a macro's trigger are mostly still held as its recording
/// ends. They were pressed for the recording, and the macro ran from them as
/// soon as the new trigger was in place. Now neither it nor another macro that
/// they hold runs before they were let go once, in any Fire Mode, and the next
/// press counts.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class RecordedTriggerStillHeldTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int Slot = 6;

    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly Action<KeyboardScreenStopwatchAction> _stopwatch = InputManager.MacroStopwatchSink;
    private readonly MainViewModel _vm = new();
    private readonly InputManager _im = new();
    private readonly InputService _service;
    private DateTime _now = DateTime.UtcNow; // Single Press's clock

    // How often a macro's steps began. Each macro here has a Stopwatch step to
    // count them.
    private int _begun;

    public RecordedTriggerStillHeldTests()
    {
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        _im.SlotMacroCauses[Slot] = OutputCause.Own;
        _im.SinglePressUtcNow = () => _now;
        InputManager.MacroStopwatchSink = _ => _begun++;
        _service = new InputService(_vm) { SettingsService = new SettingsService(_vm) };
        typeof(InputService).GetField("_inputManager", Any).SetValue(_service, _im);
        Hold(false, false);
    }

    public void Dispose()
    {
        OneRecording.End();
        InputManager.MacroStopwatchSink = _stopwatch;
        SettingsManager.UserDevices = _devices;
        SettingsManager.UserSettings = _settings;
    }

    /// <summary>A macro on the first button, or one with no trigger yet. Its
    /// times are short where a mode waits for them to pass, and long where it
    /// must not pass them.</summary>
    private MacroItem Macro(MacroTriggerMode mode, bool numbered, bool triggered = true)
    {
        var macro = new MacroItem
        {
            IsEnabled = true, PadIndex = Slot, TriggerMode = mode, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
            TriggerSource = MacroTriggerSource.OutputController,
            ButtonStyle = numbered ? MacroButtonStyle.Numbered : MacroButtonStyle.Xbox360,
            TriggerHoldMs = mode == MacroTriggerMode.HoldForMs ? 50 : 10_000,
            TriggerDoublePressMs = mode == MacroTriggerMode.SinglePress ? 50 : 5_000,
        };
        if (triggered && numbered) macro.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
        else if (triggered) macro.TriggerButtons = Gamepad.A;
        macro.Actions.Add(new MacroAction { Type = MacroActionType.Stopwatch });
        _vm.Pads[Slot].Macros.Add(macro);
        return macro;
    }

    /// <summary>What the controller has held: its first and its second
    /// button.</summary>
    private void Hold(bool first, bool second)
    {
        _im.CombinedOutputStates[Slot].Buttons = (ushort)((first ? (int)Gamepad.A : 0) | (second ? (int)Gamepad.B : 0));
        var raw = RawHidState.Create(8, 32, 1);
        raw.Povs[0] = -1;
        raw.Buttons[0] = (first ? 1u : 0u) | (second ? 2u : 0u);
        _im.CombinedRawHidStates[Slot] = raw;
    }

    /// <summary>One pass of the engine over the controller's macros.</summary>
    private void Pass(bool numbered)
    {
        var macros = _vm.Pads[Slot].Macros.ToArray();
        if (numbered)
        {
            var raw = _im.CombinedRawHidStates[Slot];
            _im.EvaluateSlotMacrosExtended(ref raw, macros);
            return;
        }
        var gp = _im.CombinedOutputStates[Slot];
        _im.EvaluateSlotMacros(ref gp, macros);
    }

    /// <summary>A pass, and another one after the time that a hold and a
    /// single press wait for.</summary>
    private void Passes(MacroTriggerMode mode, bool numbered)
    {
        Pass(numbered);
        _now = _now.AddMilliseconds(100);
        if (mode == MacroTriggerMode.HoldForMs) Thread.Sleep(80);
        Pass(numbered);
    }

    private void Tick() => typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any).Invoke(_service, null);

    /// <summary>Records both buttons for the macro, up to where they are held
    /// and shown.</summary>
    private void RecordBoth(MacroItem macro, bool numbered)
    {
        Pass(numbered);
        _service.StartMacroTriggerRecording(macro, Slot);
        Tick();
        Pass(numbered);
        Hold(true, true);
        Pass(numbered);
        Tick();
    }

    /// <summary>Nothing begins while the buttons stay held after the recording,
    /// as they are let go, or from a press too few after that. Then the mode's
    /// own press runs a macro.</summary>
    private void WaitsForTheNextPress(MacroTriggerMode mode, bool numbered)
    {
        int before = _begun;
        Passes(mode, numbered);
        Assert.True(before == _begun, "ran while the buttons were held");
        Hold(false, false);
        Passes(mode, numbered);
        Assert.True(before == _begun, "ran as the buttons were let go");
        int presses = mode switch { MacroTriggerMode.DoublePress => 2, MacroTriggerMode.TriplePress => 3, _ => 1 };
        for (int press = 1; press <= presses; press++)
        {
            Assert.True(before == _begun, "the recording's press counted");
            Hold(true, true);
            Passes(mode, numbered);
            Hold(false, false);
            Passes(mode, numbered);
        }
        Assert.NotEqual(before, _begun);
    }

    /// <summary>The Fire Modes that a trigger is recorded for, each on a
    /// controller with named and one with numbered buttons.</summary>
    public static TheoryData<MacroTriggerMode, bool> Modes(bool toggle)
    {
        var modes = new TheoryData<MacroTriggerMode, bool>();
        foreach (var mode in Enum.GetValues<MacroTriggerMode>())
        {
            if (mode is MacroTriggerMode.Always or MacroTriggerMode.CustomExpression) continue;
            if (mode == MacroTriggerMode.Toggle && !toggle) continue;
            modes.Add(mode, false);
            modes.Add(mode, true);
        }
        return modes;
    }

    [Theory]
    [MemberData(nameof(Modes), true)]
    public void TheRecordedMacro_WaitsForTheNextPress(MacroTriggerMode mode, bool numbered)
    {
        var macro = Macro(mode, numbered, triggered: false);
        RecordBoth(macro, numbered);
        _service.StopMacroTriggerRecording();
        Assert.Equal(0, _begun);
        WaitsForTheNextPress(mode, numbered);
    }

    /// <summary>Another macro on one of the buttons saw them pressed during the
    /// recording. It takes nothing from that press once the recording is over.
    /// A Toggle macro is on by then and stays on.</summary>
    [Theory]
    [MemberData(nameof(Modes), false)]
    public void AnotherMacroOnOneOfTheButtons_WaitsToo(MacroTriggerMode mode, bool numbered)
    {
        Macro(mode, numbered);
        var recorded = Macro(MacroTriggerMode.OnPress, numbered, triggered: false);
        RecordBoth(recorded, numbered);
        _service.StopMacroTriggerRecording();
        recorded.IsEnabled = false; // the count is the other one's from here on
        WaitsForTheNextPress(mode, numbered);
    }

    /// <summary>Each way a recording ends, and a macro that is off as it
    /// ends.</summary>
    [Theory]
    [InlineData("Time limit")]
    [InlineData("Another recorder")]
    [InlineData("Switched off and on")]
    public void HoweverTheRecordingEnds_TheMacroWaits(string end)
    {
        var macro = Macro(MacroTriggerMode.OnPress, false, triggered: false);
        RecordBoth(macro, false);
        if (end == "Time limit")
        {
            typeof(InputService).GetField("_macroRecordStartTime", Any).SetValue(_service, DateTime.UtcNow.AddSeconds(-6));
            Tick();
        }
        else if (end == "Another recorder") OneRecording.Begin(() => { });
        else
        {
            macro.IsEnabled = false;
            _service.StopMacroTriggerRecording();
            Pass(false);
            macro.IsEnabled = true;
        }
        Assert.False(macro.IsRecordingTrigger);
        Assert.Equal(Gamepad.A | Gamepad.B, macro.TriggerButtons);
        WaitsForTheNextPress(MacroTriggerMode.OnPress, false);
    }

    /// <summary>The trigger that a recording replaces runs nothing while the
    /// new one is pressed, and with nothing recorded it counts again.</summary>
    [Fact]
    public void TheOldTrigger_RunsNothingDuringTheRecording()
    {
        var macro = Macro(MacroTriggerMode.OnPress, false);
        Pass(false);
        _service.StartMacroTriggerRecording(macro, Slot);
        Hold(true, false);
        Pass(false);
        Assert.Equal(0, _begun);
        Hold(false, false);
        Pass(false);
        Tick();
        _service.StopMacroTriggerRecording();
        Assert.Equal(Gamepad.A, macro.TriggerButtons);
        Pass(false);
        Hold(true, false);
        Pass(false);
        Assert.Equal(1, _begun);
    }

    /// <summary>A macro that was held before the recording began has its own
    /// press and goes on.</summary>
    [Fact]
    public void AMacroHeldSinceBefore_GoesOn()
    {
        Macro(MacroTriggerMode.WhileHeld, false);
        Hold(true, false);
        var recorded = Macro(MacroTriggerMode.OnPress, false, triggered: false);
        RecordBoth(recorded, false);
        _service.StopMacroTriggerRecording();
        recorded.IsEnabled = false; // the count is the other one's from here on
        int before = _begun;
        Pass(false);
        Pass(false);
        Assert.True(_begun > before);
    }

    /// <summary>A menu cell runs the macro while the recorded buttons are still
    /// held. The cell's release counts, and theirs does not.</summary>
    [Fact]
    public void AMenuCellsRelease_CountsWhileTheButtonsAreStillHeld()
    {
        var macro = Macro(MacroTriggerMode.OnRelease, false, triggered: false);
        RecordBoth(macro, false);
        _service.StopMacroTriggerRecording();
        Pass(false);
        macro.MenuTriggerTick = _im.MacroPassTick;
        Pass(false);
        Assert.Equal(0, _begun);
        macro.MenuTriggerTick = -1;
        Pass(false);
        Assert.Equal(1, _begun);
        Hold(false, false);
        Pass(false);
        Assert.Equal(1, _begun);
    }

    /// <summary>A trigger that rests past its threshold is no press of the
    /// recording. Learn that ends with nothing recorded leaves its macro as it
    /// was, so the way back still counts as the release.</summary>
    [Fact]
    public void ARecordingWithNothingNew_LeavesARestingTriggerAsItWas()
    {
        var macro = Macro(MacroTriggerMode.OnRelease, false, triggered: false);
        macro.TriggerAxisTargets = new[] { MacroAxisTarget.RightTrigger };
        _im.CombinedOutputStates[Slot].RightTrigger = ushort.MaxValue;
        Pass(false);
        _service.StartMacroTriggerRecording(macro, Slot);
        Tick();
        Pass(false);
        _service.StopMacroTriggerRecording();
        Assert.Equal(new[] { MacroAxisTarget.RightTrigger }, macro.TriggerAxisTargets);
        Pass(false);
        Assert.Equal(0, _begun);
        _im.CombinedOutputStates[Slot].RightTrigger = 0;
        Pass(false);
        Assert.Equal(1, _begun);
    }

    /// <summary>A Toggle macro that repeats until the next press is on, with its
    /// trigger still held. Learn that ends with nothing recorded is no press of
    /// it: the run goes on where it was. The next press ends it, and the one
    /// after that starts it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARecordingWithNothingNew_LeavesAToggleMacroRunning(bool numbered)
    {
        void Pull(bool full)
        {
            _im.CombinedOutputStates[Slot].RightTrigger = full ? ushort.MaxValue : (ushort)0;
            _im.CombinedRawHidStates[Slot].Axes[InputManager.MacroAxisTargetToRawIndex(MacroAxisTarget.RightTrigger, null)]
                = full ? short.MaxValue : short.MinValue;
            Pass(numbered);
        }

        var macro = Macro(MacroTriggerMode.Toggle, numbered, triggered: false);
        macro.RepeatMode = MacroRepeatMode.UntilNextPress;
        macro.TriggerAxisTargets = new[] { MacroAxisTarget.RightTrigger };
        macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay, DurationMs = 10_000 });
        Pull(false);
        Assert.Equal((false, 0), (macro.IsExecuting, _begun));
        Pull(true);
        Assert.Equal((true, 1), (macro.IsExecuting, _begun));

        _service.StartMacroTriggerRecording(macro, Slot);
        Tick();
        Pass(numbered);
        _service.StopMacroTriggerRecording();
        Assert.Equal(new[] { MacroAxisTarget.RightTrigger }, macro.TriggerAxisTargets);
        Pass(numbered);
        Pass(numbered);
        Assert.Equal((true, 1), (macro.IsExecuting, _begun));

        Pull(false);
        Assert.Equal((true, 1), (macro.IsExecuting, _begun));
        Pull(true);
        Assert.Equal((false, 1), (macro.IsExecuting, _begun));
        Pull(false);
        Pull(true);
        Assert.Equal((true, 2), (macro.IsExecuting, _begun));
    }

    /// <summary>A letter of a macro's formula is recorded at the press itself,
    /// and the formula turned true with it.</summary>
    [Fact]
    public void AFormulasRecordedLetter_CountsFromTheNextPress()
    {
        var macro = Macro(MacroTriggerMode.CustomExpression, false);
        var letter = new MacroExpressionVariable { Source = MacroTriggerSource.OutputController };
        macro.TriggerExpressionVariables.Add(letter);
        macro.TriggerExpression = "a";
        Pass(false);
        _service.StartExpressionVariableRecording(letter, Slot);
        Hold(true, false);
        typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any).Invoke(_service, null);
        Assert.False(letter.IsRecording);
        Assert.Equal(MacroOutputChannel.A, letter.OutputChannel);
        WaitsForTheNextPress(MacroTriggerMode.CustomExpression, false);
    }
}
