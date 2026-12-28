using System.Diagnostics;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A macro's Fire Mode is set on the window's thread while the engine runs the
/// macro on its own. A pass can fall at any point of that change, and the steps
/// still begin once under the new mode. What the old mode's run held ends with
/// it: a key, an axis the user took over, an effect on the triggers. The change
/// itself is no press and no release. A macro that is turned off ends its run in
/// the same place. The passes run here from the setter's own events and from a
/// macro's step, so each one falls where it has to. The last fact alone has a
/// second thread.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class MacroFireModeChangeTests : IDisposable
{
    private const int Slot = 6;
    private const int InertKey = 0xFC;    // VK_NONAME, which no keyboard has
    private const int AnHour = 3_600_000; // a step that ends in no test

    private static readonly FieldInfo Restricted = typeof(InputManager)
        .GetField("_currentMacroSlotRestricted", BindingFlags.Static | BindingFlags.NonPublic);

    private readonly Action<KeyboardScreenStopwatchAction> _stopwatch = InputManager.MacroStopwatchSink;
    private readonly List<InputManager.InjectedEvent> _sent = [];
    private readonly InputManager _im = new();

    // How often the steps began. A Stopwatch step stands first to count it.
    private int _begun;

    public MacroFireModeChangeTests()
    {
        // The pad is the person's own, so a window with rights in front of the
        // test run holds no key.
        _im.SlotMacroCauses[Slot] = OutputCause.Own;
        InputManager.MacroStopwatchSink = _ => _begun++;
        InputManager.FlushPendingInput();
        InputManager.SentForTest = batch => { lock (_sent) _sent.AddRange(batch); };
    }

    public void Dispose()
    {
        Restricted.SetValue(null, false);
        InputManager.MacroStopwatchSink = _stopwatch;
        InputManager.FlushPendingInput();
        InputManager.SentForTest = null;
    }

    private static MacroAction Began() => new() { Type = MacroActionType.Stopwatch };

    private static MacroAction Wait(int ms = AnHour) => new() { Type = MacroActionType.Delay, DurationMs = ms };

    private static MacroAction Key() => new()
    {
        Type = MacroActionType.KeyPress, KeyCode = InertKey, KeyString = "", DurationMs = AnHour,
    };

    private static MacroItem Macro(MacroTriggerMode mode, bool extended, params MacroAction[] steps)
    {
        var macro = new MacroItem
        {
            IsEnabled = true, PadIndex = Slot, TriggerMode = mode, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
        };
        if (extended) macro.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
        else macro.TriggerButtons = Gamepad.A;
        foreach (var step in steps) macro.Actions.Add(step);
        return macro;
    }

    /// <summary>One walk over the macro on either kind of controller: whether
    /// the game still gets the trigger's button, and where the stick
    /// stands.</summary>
    private (bool Button, int Stick) Walk(MacroItem macro, bool extended, bool held = true, short stick = 0)
    {
        if (extended)
        {
            var raw = RawHidState.Create(8, 32, 1);
            if (held) raw.Buttons[0] = 1;
            raw.Axes[0] = stick;
            _im.EvaluateSlotMacrosExtended(ref raw, [macro]);
            return (raw.Buttons[0] != 0, raw.Axes[0]);
        }
        var gp = new Gamepad { Buttons = held ? Gamepad.A : (ushort)0, ThumbLX = stick };
        _im.EvaluateSlotMacros(ref gp, [macro]);
        return ((gp.Buttons & Gamepad.A) != 0, gp.ThumbLX);
    }

    /// <summary>One whole pass with the button held, as the polling loop runs
    /// it.</summary>
    private void Pass(bool extended)
    {
        _im.SlotRawHidSurface[Slot] = extended;
        _im.CombinedRawHidStates[Slot] = RawHidState.Create(8, 32, 1);
        _im.CombinedRawHidStates[Slot].Buttons[0] = 1;
        _im.CombinedOutputStates[Slot].Buttons = Gamepad.A;
        typeof(InputManager).GetMethod("EvaluateMacros", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_im, null);
    }

    /// <summary>How often the key went down, and up.</summary>
    private (int Down, int Up) Keys()
    {
        InputManager.FlushPendingInput();
        lock (_sent)
        {
            var key = _sent.FindAll(e => e.Keyboard && e.Vk == InertKey);
            int ups = key.Count(e => (e.Flags & 2) != 0); // KEYEVENTF_KEYUP
            return (key.Count - ups, ups);
        }
    }

    /// <summary>Two passes fall into the change, and the button goes down with
    /// the second. They begin the steps under the new mode, and the setter leaves
    /// that run alone. When it ended the run, Always, While Held, Turbo and
    /// Toggle began the steps a second time. With a mode that a press starts, the
    /// run was over after its first step, since no second press came.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Always, false)]
    [InlineData(MacroTriggerMode.Always, true)]
    [InlineData(MacroTriggerMode.WhileHeld, false)]
    [InlineData(MacroTriggerMode.WhileHeld, true)]
    [InlineData(MacroTriggerMode.Turbo, false)]
    [InlineData(MacroTriggerMode.Turbo, true)]
    [InlineData(MacroTriggerMode.Toggle, false)]
    [InlineData(MacroTriggerMode.Toggle, true)]
    [InlineData(MacroTriggerMode.OnPress, false)]
    [InlineData(MacroTriggerMode.OnPress, true)]
    [InlineData(MacroTriggerMode.CustomExpression, false)]
    [InlineData(MacroTriggerMode.CustomExpression, true)]
    public void APassInsideTheChange_BeginsTheStepsOnce(MacroTriggerMode to, bool extended)
    {
        var macro = Macro(MacroTriggerMode.OnRelease, extended, Began(), Wait());
        macro.TriggerExpression = "0";
        Walk(macro, extended, held: false);
        // The new mode is stored by now, and the setter is still at work.
        macro.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MacroItem.TriggerMode)) return;
            Walk(macro, extended, held: false);
            macro.TriggerExpression = "1";
            Walk(macro, extended);
        };

        macro.TriggerMode = to;
        Assert.Equal(1, _begun);
        for (int i = 0; i < 3; i++) Walk(macro, extended);
        Assert.Equal((1, true), (_begun, macro.IsExecuting));
    }

    /// <summary>A change of the mode is no press and no release. The first pass
    /// under the new mode took the old one's last state for the button's. A macro
    /// that was on Always, on a true formula or toggled on ran on On Release with
    /// the button up. One that was toggled off ran on On Press with the button
    /// still down.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Always, MacroTriggerMode.OnRelease, false, false)]
    [InlineData(MacroTriggerMode.Always, MacroTriggerMode.OnRelease, false, true)]
    [InlineData(MacroTriggerMode.CustomExpression, MacroTriggerMode.OnRelease, false, false)]
    [InlineData(MacroTriggerMode.CustomExpression, MacroTriggerMode.OnRelease, false, true)]
    [InlineData(MacroTriggerMode.Toggle, MacroTriggerMode.OnRelease, false, false)]
    [InlineData(MacroTriggerMode.Toggle, MacroTriggerMode.OnRelease, false, true)]
    [InlineData(MacroTriggerMode.Toggle, MacroTriggerMode.OnPress, true, false)]
    [InlineData(MacroTriggerMode.Toggle, MacroTriggerMode.OnPress, true, true)]
    public void AChangeOfTheMode_IsNoPressAndNoRelease(MacroTriggerMode from, MacroTriggerMode to, bool held, bool extended)
    {
        var macro = Macro(from, extended, Began(), Wait());
        macro.TriggerExpression = "1";
        // One press toggles the macro on. The second, which stays down, toggles
        // it off.
        var before = held ? new[] { false, true, false, true } : new[] { false, true, false };
        foreach (bool down in before) Walk(macro, extended, down);
        Assert.Equal((1, !held), (_begun, macro.WasTriggerActive));

        _begun = 0;
        macro.TriggerMode = to;
        for (int i = 0; i < 3; i++) Walk(macro, extended, held);
        Assert.Equal((0, false), (_begun, macro.IsExecuting));

        // A real press and its release start the steps once.
        foreach (bool down in new[] { false, true, false }) Walk(macro, extended, down);
        Assert.Equal((1, true), (_begun, macro.IsExecuting));
    }

    /// <summary>The modes that run as long as the button is down, and Always,
    /// start at the change.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.WhileHeld, false)]
    [InlineData(MacroTriggerMode.WhileHeld, true)]
    [InlineData(MacroTriggerMode.Turbo, false)]
    [InlineData(MacroTriggerMode.Turbo, true)]
    [InlineData(MacroTriggerMode.Always, false)]
    [InlineData(MacroTriggerMode.Always, true)]
    public void AModeThatRunsWhileTheButtonIsDown_StartsAtTheChange(MacroTriggerMode to, bool extended)
    {
        var macro = Macro(MacroTriggerMode.OnRelease, extended, Began(), Wait());
        Walk(macro, extended);
        Assert.Equal(0, _begun);

        macro.TriggerMode = to;
        for (int i = 0; i < 3; i++) Walk(macro, extended);
        Assert.Equal((1, true), (_begun, macro.IsExecuting));
    }

    /// <summary>The first press of a menu cell after the change counts. The macro
    /// has no trigger of its own, so no pass reads one before that
    /// press.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMenuCellsFirstPressAfterTheChange_Counts(bool extended)
    {
        var macro = new MacroItem { IsEnabled = true, PadIndex = Slot, TriggerMode = MacroTriggerMode.OnRelease, RepeatMode = MacroRepeatMode.Once };
        macro.Actions.Add(Began());
        macro.Actions.Add(Wait());
        Walk(macro, extended);
        macro.TriggerMode = MacroTriggerMode.OnPress;
        Walk(macro, extended);
        Assert.Equal(0, _begun);

        macro.MenuTriggerTick = _im.MacroPassTick;
        Walk(macro, extended);
        Assert.Equal((1, true), (_begun, macro.IsExecuting));
    }

    /// <summary>An engine that starts takes the mode that it finds as a first
    /// one, also when it was changed since the last run. A formula that is true
    /// starts its macro then, as on every start.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterAStop_TheModeIsNoChange(bool extended)
    {
        var macro = Macro(MacroTriggerMode.OnPress, extended, Began(), Wait());
        macro.TriggerExpression = "1";
        Walk(macro, extended, held: false);

        macro.TriggerMode = MacroTriggerMode.CustomExpression;
        macro.ForgetRun();
        Walk(macro, extended, held: false);
        Assert.Equal((1, true), (_begun, macro.IsExecuting));
    }

    /// <summary>A macro is turned off while a pass is at it, and that pass goes
    /// on with the run. The next pass ends it. Turned on again, the macro went on
    /// in the middle of its steps, and the key it had toggled went down once
    /// more, all without a press.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMacroTurnedOffDuringAPass_KeepsNothingOfThatRun(bool extended)
    {
        var toggle = new MacroAction { Type = MacroActionType.ToggleKey, KeyCode = InertKey, KeyString = "" };
        var macro = Macro(MacroTriggerMode.SinglePress, extended, toggle, Wait());
        var now = DateTime.UtcNow;
        _im.SinglePressUtcNow = () => now;
        Walk(macro, extended);
        Walk(macro, extended, held: false);

        // The single press is due. The pass asks for the time after it has
        // found the macro on, and before it starts the run.
        now = now.AddMilliseconds(macro.TriggerDoublePressMs + 1);
        _im.SinglePressUtcNow = () =>
        {
            macro.IsEnabled = false;
            return now;
        };
        Walk(macro, extended, held: false);
        Assert.Equal((false, true, true), (macro.IsEnabled, macro.IsExecuting, toggle.KeyToggleLatched));

        _im.SinglePressUtcNow = () => now;
        Walk(macro, extended, held: false);
        macro.IsEnabled = true;
        Walk(macro, extended, held: false);
        Assert.Equal((false, 0, false), (macro.IsExecuting, macro.CurrentActionIndex, toggle.KeyToggleLatched));
    }

    /// <summary>The same while the engine idles. Its passes read only the macros
    /// whose formula asks for a device's connection, and one that was turned off
    /// comes along once more for the end of its run.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMacroTurnedOffWhileTheEngineIdles_EndsThere(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, Wait());
        Walk(macro, extended);
        _im.SlotRawHidSurface[Slot] = extended;
        _im.CombinedRawHidStates[Slot] = RawHidState.Create(8, 32, 1);
        _im.MacroSnapshots[Slot] = [macro];

        macro.IsEnabled = false;
        // What the pass under way at that moment writes back.
        macro.IsExecuting = true;
        _im.EvaluateConnectionMacros();
        Assert.False(macro.IsExecuting);
    }

    /// <summary>A pass just before the store goes on with the old mode's run.
    /// If the setter ended that run first, this pass would begin the steps
    /// again under the old mode, and the next one once more under the new
    /// one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APassJustBeforeTheStore_GoesOnWithTheRun(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, Began(), Wait());
        Walk(macro, extended);
        macro.PropertyChanging += (_, e) =>
        {
            if (e.PropertyName == nameof(MacroItem.TriggerMode)) Walk(macro, extended);
        };
        macro.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MacroItem.TriggerMode)) Walk(macro, extended);
        };

        macro.TriggerMode = MacroTriggerMode.Always;
        for (int i = 0; i < 3; i++) Walk(macro, extended);
        // Once under each mode.
        Assert.Equal(2, _begun);
    }

    /// <summary>A mode that changes in the middle of a pass counts from the next
    /// one on. The button was held under While Held, so the macro still eats it
    /// on this pass. Always reads no button and eats none.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangeInTheMiddleOfAPass_WaitsForTheNextOne(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, Began(), Wait());
        macro.ConsumeTriggerButtons = true;
        InputManager.MacroStopwatchSink = _ =>
        {
            _begun++;
            macro.TriggerMode = MacroTriggerMode.Always;
        };

        Assert.Equal((false, 1), (Walk(macro, extended).Button, _begun));
        for (int i = 0; i < 3; i++) Assert.Equal((true, 2), (Walk(macro, extended).Button, _begun));
    }

    /// <summary>The key that the old mode's run holds comes up, also when the
    /// change falls into a pass that has already looked for keys nobody holds.
    /// The new run forgot the press then, and the key stayed down.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeyTheOldModeHeld_ComesUp(bool extended)
    {
        var wait = Wait(0);
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, wait, Key());
        _im.MacroSnapshots[Slot] = [macro];
        for (int i = 0; i < 3; i++) Pass(extended);
        Assert.Equal((1, 0), Keys());

        // The new run stays at its first step, so it presses nothing.
        wait.DurationMs = AnHour;
        // The macro before it changes the mode with its first step.
        InputManager.MacroStopwatchSink = _ => macro.TriggerMode = MacroTriggerMode.Always;
        _im.MacroSnapshots[Slot] = [Macro(MacroTriggerMode.Always, extended, Began(), Wait()), macro];
        for (int i = 0; i < 3; i++) Pass(extended);
        Assert.Equal((MacroTriggerMode.Always, true), (macro.TriggerMode, macro.IsExecuting));
        Assert.Equal((1, 1), Keys());
    }

    /// <summary>The key comes up on a slot that may press nothing by then, since
    /// a PC that may send the gamepad alone has joined it. The new run presses
    /// nothing there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeyTheOldModeHeld_ComesUpWhereNoneMayGoDown(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, Key());
        Walk(macro, extended);
        Assert.Equal((1, 0), Keys());

        macro.TriggerMode = MacroTriggerMode.Always;
        Restricted.SetValue(null, true);
        Walk(macro, extended);
        Assert.True((bool)Restricted.GetValue(null));
        Assert.Equal((1, 1), Keys());
    }

    /// <summary>A hold that gave way to the user's stick writes again in the new
    /// mode's run. When nothing took that back, it gave way there too, with the
    /// stick at rest.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAxisTheUserTookOver_IsFreeForTheNewModesRun(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, new MacroAction
        {
            Type = MacroActionType.AxisHold, AxisTarget = MacroAxisTarget.LeftStickX, AxisValue = 20000,
            DurationMs = AnHour, AxisYieldToPhysical = true,
        });
        Assert.Equal(20000, Walk(macro, extended).Stick);
        Assert.Equal(-30000, Walk(macro, extended, stick: -30000).Stick);
        Assert.Equal(0, Walk(macro, extended).Stick);

        macro.TriggerMode = MacroTriggerMode.Always;
        Assert.Equal(20000, Walk(macro, extended).Stick);
    }

    /// <summary>An adaptive trigger effect that waits for its macro's trigger to
    /// let go ends with the old mode. A macro that was on Always may have no
    /// trigger recorded, and nothing ended its effect then.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEffectTheOldModeHeld_Ends(bool extended)
    {
        var macro = new MacroItem { IsEnabled = true, PadIndex = Slot, TriggerMode = MacroTriggerMode.Always };
        macro.Actions.Add(new MacroAction { Type = MacroActionType.TriggerEffect, TriggerEffectHold = MacroTriggerEffectHold.UntilRelease });
        macro.Actions.Add(Wait());
        Walk(macro, extended);
        Assert.True(_im.MacroTriggerEffects[Slot].AnyOwned);

        macro.TriggerMode = MacroTriggerMode.OnPress;
        Walk(macro, extended);
        Assert.False(_im.MacroTriggerEffects[Slot].Any);
    }

    /// <summary>A run that a program started keeps the program's mark until it
    /// ends. The run after it is the person's own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheNewModesRun_CarriesNoMarkOfTheOldOne(bool extended)
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, extended, Wait());
        Walk(macro, extended);
        macro.RunCause = OutputCause.Program(7);
        Walk(macro, extended);
        Assert.Equal(7, macro.RunCause.Session);

        macro.TriggerMode = MacroTriggerMode.Always;
        Walk(macro, extended);
        Assert.Equal((true, true), (macro.IsExecuting, macro.RunCause.IsOwn));
    }

    /// <summary>The two threads for real, with up to 2000 changes in a second.
    /// Each change waits until the engine has begun the steps under the one
    /// before, so the count is right however the threads fall.</summary>
    [Fact]
    public async Task ManyChangesWhileThePassesRun_BeginTheStepsOnceEach()
    {
        var macro = Macro(MacroTriggerMode.WhileHeld, false, Began(), Wait());
        Walk(macro, false);
        bool stop = false;
        var passes = Task.Run(() =>
        {
            while (!Volatile.Read(ref stop)) Walk(macro, false);
        });
        int changes = 0;
        var clock = Stopwatch.StartNew();
        while (changes < 2000 && clock.ElapsedMilliseconds < 1000 && !passes.IsCompleted)
        {
            macro.TriggerMode = changes++ % 2 == 0 ? MacroTriggerMode.Always : MacroTriggerMode.WhileHeld;
            while (Volatile.Read(ref _begun) <= changes && !passes.IsCompleted) Thread.SpinWait(20);
        }
        Volatile.Write(ref stop, true);
        await passes;
        Assert.Equal(changes + 1, _begun);
    }
}
