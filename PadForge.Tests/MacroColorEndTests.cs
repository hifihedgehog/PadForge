using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// How long a light bar color that a macro set stays on the pads of its
/// controller. It rests while PadForge rests behind another program, and goes
/// with its controller and with its macro, as a held trigger effect and held
/// key colors do. Both pads are on another PC, and each keeps every report it
/// was sent.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class MacroColorEndTests : GameLightRig
{
    private const int Slot = 15, Painted = 0xC81428;

    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
    private readonly InputManager _engine = new();
    private readonly Guid _selected, _other;
    private readonly UserEffectsDispatcher _writer;

    public MacroColorEndTests()
    {
        Array.Clear(SettingsManager.SlotCreated);
        SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
        _selected = Pad(Slot, DualSense);
        _other = Pad(Slot, DualShock4);
        _engine._perDeviceSlotConfigs[Slot] = On(Slot);
        DeviceSlotConfig.MacroColorsRest = () => _engine.MacroHoldsRest;
        _writer = Start(Slot, On(Slot)[_selected]);
        Assert.Equal((Player(Slot), Player(Slot)), Shown());
    }

    public override void Dispose()
    {
        DeviceSlotConfig.MacroColorsRest = null;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
        base.Dispose();
    }

    private (int Selected, int Other) Shown() => (Colors(_selected).Last(), Colors(_other).Last());

    private bool ShowTheirOwn() => Shown() == (Player(Slot), Player(Slot));

    private void Pass(bool held)
    {
        _engine.CombinedOutputStates[Slot].Buttons = held ? Gamepad.A : (ushort)0;
        typeof(InputManager).GetMethod("EvaluateMacros", Own).Invoke(_engine, null);
    }

    /// <summary>A While Held macro that has set its color, which both pads
    /// show. A color with a time has an hour of it left. The writer hears of
    /// the selected pad's settings alone, so it is given a pass.</summary>
    private MacroItem Paint(MacroLightbarHoldMode hold, params MacroAction[] more)
    {
        var macro = new MacroItem
        {
            PadIndex = Slot, TriggerButtons = Gamepad.A, TriggerMode = MacroTriggerMode.WhileHeld,
            RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
        };
        macro.Actions.Add(new MacroAction
        {
            Type = MacroActionType.LightbarColor, LightbarHoldMode = hold, LightbarColorSource = MacroLightbarColorSource.Fixed,
            LightbarR = 0xC8, LightbarG = 0x14, LightbarB = 0x28, LightbarHoldMs = 5000,
        });
        foreach (var step in more) macro.Actions.Add(step);
        _engine.MacroSnapshots[Slot] = [macro];
        Pass(held: true);
        if (hold == MacroLightbarHoldMode.Reactive)
            foreach (var pad in On(Slot).Values)
                pad.MacroOverrideHoldEndUtc = pad.MacroOverrideExpiresAtUtc = DateTime.UtcNow.AddHours(1);
        _writer.ApplyOnce();
        Assert.Equal((Painted, Painted), Shown());
        return macro;
    }

    /// <summary>With Continue polling when window loses focus off, the pads
    /// show their own color while another program is in front. In front again,
    /// PadForge shows what is left of the macro's color after a macro
    /// pass.</summary>
    [Theory]
    [InlineData(MacroLightbarHoldMode.Sticky)]
    [InlineData(MacroLightbarHoldMode.Reactive)]
    public void BehindAnotherProgram_ItRests(MacroLightbarHoldMode hold)
    {
        Paint(hold);
        _engine.SuspendWhenBackground = true;
        _engine.HostIsForeground = false;
        Assert.True(_engine.ApplyFocusSuspension(() => { }, () => { }));
        Until(ShowTheirOwn, "the pads show their own color behind another program");

        _engine.HostIsForeground = true;
        Assert.False(_engine.ApplyFocusSuspension(() => { }, () => { }));
        Pass(held: false);
        Until(() => Shown() == (Painted, Painted), "the pads show the macro's color again");
    }

    /// <summary>A controller that is turned off or deleted takes the colors of
    /// its macros along: every pad has its own color back before the writer of
    /// its light goes, a pad that is not the selected one too. So it does when
    /// a profile also gives its number another type of controller. A macro
    /// whose button is still down sets it no more. One that can turn a
    /// controller on goes on while it is off, and keeps a color it holds until
    /// the clear.</summary>
    [Theory]
    [InlineData("turned off", MacroLightbarHoldMode.Sticky, false, false)]
    [InlineData("turned off with another type", MacroLightbarHoldMode.Sticky, false, false)]
    [InlineData("turned off", MacroLightbarHoldMode.Reactive, false, false)]
    [InlineData("turned off", MacroLightbarHoldMode.Sticky, true, true)]
    [InlineData("turned off", MacroLightbarHoldMode.Reactive, true, false)]
    [InlineData("deleted", MacroLightbarHoldMode.Sticky, true, false)]
    public void ItGoesWithItsController(string how, MacroLightbarHoldMode hold, bool turnsOn, bool stays)
    {
        Paint(hold, turnsOn
            ?
            [
                new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 },
                new MacroAction { Type = MacroActionType.ProfileShortcut, ProfileShortcutMode = SwitchProfileMode.ToggleVCsDisabled },
            ]
            : []);
        var controllers = (IVirtualController[])typeof(InputManager).GetField("_virtualControllers", Own).GetValue(_engine);
        controllers[Slot] = new StandIn();
        _engine.SlotControllerTypes[Slot] = how == "turned off with another type" ? VirtualControllerType.Xbox : controllers[Slot].Type;
        (how == "deleted" ? SettingsManager.SlotCreated : SettingsManager.SlotEnabled)[Slot] = false;
        typeof(InputManager).GetMethod("UpdateVirtualDevices", Own).Invoke(_engine, null);
        Assert.Null(controllers[Slot]);
        var expected = stays ? (Painted, Painted) : (Player(Slot), Player(Slot));
        Assert.Equal(expected, Shown());

        // A controller made by HIDMaestro ends off this thread, so its writer
        // lives for a moment longer, and the macros run until the interface
        // hands over an array without them.
        for (int i = 0; i < 4; i++) Pass(held: true);
        _writer.ApplyOnce();
        Assert.Equal(expected, Shown());
        Assert.All(On(Slot).Values, pad => Assert.Equal(stays, pad.HasActiveMacroLightbarOverride));
    }

    /// <summary>A color held until the clear goes with its macro, when another
    /// profile brings its own macros and when the macro is deleted. One with a
    /// time runs it out, and a macro that is still there keeps its
    /// color.</summary>
    [Theory]
    [InlineData(MacroLightbarHoldMode.Sticky, false, false)]
    [InlineData(MacroLightbarHoldMode.Reactive, false, true)]
    [InlineData(MacroLightbarHoldMode.Sticky, true, true)]
    public void ItGoesWithItsMacro(MacroLightbarHoldMode hold, bool macroStays, bool colorStays)
    {
        var macro = Paint(hold);
        var another = new MacroItem { PadIndex = Slot };
        _engine.MacroSnapshots[Slot] = macroStays ? [another, macro] : [another];
        Pass(held: false);
        if (!colorStays) Until(ShowTheirOwn, "the pads show their own color once the macro is gone");
        _writer.ApplyOnce();
        Assert.Equal(!colorStays, ShowTheirOwn());
    }

    /// <summary>A virtual controller that does nothing.</summary>
    private sealed class StandIn : IVirtualController
    {
        public VirtualControllerType Type => VirtualControllerType.PlayStation;
        public bool IsConnected => true;
        public int FeedbackPadIndex { get; set; }
        public void Connect() { }
        public void Disconnect() { }
        public void SubmitGamepadState(Gamepad gp) { }
        public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates) { }
        public void Dispose() { }
    }
}
