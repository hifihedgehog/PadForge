using System.Collections;
using System.IO;
using System.Reflection;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// What ends a Play Sound step with Loop Until Stopped: its macro, when that
/// is turned off, removed or given another Fire Mode, the release of a While
/// Held macro, as the option's tooltip says, and an end of the passes that
/// would see that release. The sound is heard through a player that stands
/// for the PC's output. What does not end it is a new number for its
/// controller, once one before it is deleted.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class SoundLoopEndTests : IDisposable
{
    private const int Slot = 15;
    private const string Tone = "a loop that is on no disk", Other = "another loop that is on no disk";
    private static readonly IDictionary Cache = (IDictionary)typeof(SoundMacroService)
        .GetField("_cache", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

    private readonly List<SoundAfterALostOutputTests.Player> _players = [];

    public SoundLoopEndTests()
    {
        foreach (string file in new[] { Tone, Other })
        {
            var sound = Activator.CreateInstance(typeof(SoundMacroService).GetNestedType("CachedSound", BindingFlags.NonPublic), true);
            sound.GetType().GetField("Samples").SetValue(sound, Enumerable.Repeat(0.25f, 96000).ToArray());
            Cache[file] = sound;
        }
        SoundMacroService.StopAll();
        SoundMacroService.PlayerForTest = () =>
        {
            var player = new SoundAfterALostOutputTests.Player();
            _players.Add(player);
            return player;
        };
    }

    public void Dispose()
    {
        SoundMacroService.StopAll();
        SoundMacroService.PlayerForTest = null;
        Cache.Remove(Tone);
        Cache.Remove(Other);
    }

    private float Heard() => _players.Count == 0 ? 0f : _players.Max(p => p.Loudest());

    private static MacroAction Loop(string file = Tone, int volume = 100) => new()
    {
        Type = MacroActionType.PlaySound, SoundFilePath = file, SoundVolume = volume, SoundLoop = true,
    };

    private static MacroItem Macro(MacroTriggerMode mode, MacroRepeatMode repeat, bool extended, params MacroAction[] steps)
    {
        var macro = new MacroItem { IsEnabled = true, PadIndex = Slot, TriggerMode = mode, RepeatMode = repeat, ConsumeTriggerButtons = false };
        if (extended) macro.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
        else macro.TriggerButtons = Gamepad.A;
        foreach (var step in steps) macro.Actions.Add(step);
        return macro;
    }

    private static void Pass(InputManager im, bool held, bool extended = false)
    {
        im.SlotRawHidSurface[Slot] = extended;
        im.CombinedRawHidStates[Slot] = RawHidState.Create(8, 32, 1);
        if (held) im.CombinedRawHidStates[Slot].Buttons[0] = 1;
        im.CombinedOutputStates[Slot].Buttons = held ? Gamepad.A : (ushort)0;
        typeof(InputManager).GetMethod("EvaluateMacros", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(im, null);
    }

    /// <summary>An On Press loop goes on after the release until a Stop Sounds
    /// step runs, and it went on when nothing of its macro was left to stop
    /// it.</summary>
    [Theory]
    [InlineData("macro off")]
    [InlineData("macro removed")]
    [InlineData("controller removed")]
    [InlineData("another mode")]
    [InlineData("step removed")]
    [InlineData("step loops no more")]
    public void ALoopEndsWithItsMacro(string how)
    {
        var im = new InputManager();
        var step = Loop();
        var macro = Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false, step, Loop(Other));
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        for (int i = 0; i < 3; i++) Pass(im, held: true);
        for (int i = 0; i < 3; i++) Pass(im, held: false);
        Assert.Equal(0.5f, Heard());

        switch (how)
        {
            case "macro off": macro.IsEnabled = false; break;
            case "macro removed": im.MacroSnapshots[Slot] = []; break;
            case "controller removed": im.MacroSnapshots[Slot] = null; break;
            case "another mode": macro.TriggerMode = MacroTriggerMode.DoublePress; break;
            case "step removed": macro.Actions.Remove(step); break;
            case "step loops no more": step.SoundLoop = false; break;
        }
        Pass(im, held: false);
        // The macro's other loop goes on where its step does.
        Assert.Equal(how.StartsWith("step", StringComparison.Ordinal) ? 0.25f : 0f, Heard());
    }

    /// <summary>A loop that its trigger holds waits for a release, and the
    /// new Fire Mode has none to give it, so the loop ends with the
    /// change.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Always, MacroTriggerMode.OnPress)]
    [InlineData(MacroTriggerMode.Always, MacroTriggerMode.Toggle)]
    [InlineData(MacroTriggerMode.WhileHeld, MacroTriggerMode.HoldForMs)]
    public void AnotherFireMode_EndsTheLoop(MacroTriggerMode from, MacroTriggerMode to)
    {
        var im = new InputManager();
        var macro = Macro(from, MacroRepeatMode.Once, false, Loop());
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        for (int i = 0; i < 3; i++) Pass(im, held: from == MacroTriggerMode.WhileHeld);
        Assert.Equal(0.25f, Heard());
        macro.TriggerMode = to;
        for (int i = 0; i < 3; i++) Pass(im, held: false);
        Assert.Equal(0f, Heard());
        // The same mode chosen again changes nothing.
        macro.TriggerMode = from;
        for (int i = 0; i < 3; i++) Pass(im, held: from == MacroTriggerMode.WhileHeld);
        Assert.Equal(0.25f, Heard());
        macro.TriggerMode = from;
        Pass(im, held: from == MacroTriggerMode.WhileHeld);
        Assert.Equal(0.25f, Heard());
    }

    /// <summary>A mode that changes in the middle of a pass comes after that
    /// pass has looked for loops to end. The old mode's loop ends all the same,
    /// and the loop that the new mode's run starts plays on. It ended one pass
    /// later before, as if it were the old one.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Always, false, 0.25f)]
    [InlineData(MacroTriggerMode.Always, true, 0.25f)]
    [InlineData(MacroTriggerMode.OnPress, false, 0f)]
    [InlineData(MacroTriggerMode.OnPress, true, 0f)]
    public void AnotherFireModeDuringAPass_EndsTheOldLoopAlone(MacroTriggerMode to, bool extended, float heard)
    {
        static MacroAction Step(MacroActionType type) => new() { Type = type, DurationMs = 60000 };
        var im = new InputManager();
        var macro = Macro(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, extended, Loop(), Step(MacroActionType.Delay));
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false, extended);
        Pass(im, held: true, extended);
        Assert.Equal(0.25f, Heard());

        var stopwatch = InputManager.MacroStopwatchSink;
        try
        {
            // The macro before it changes the mode with its first step.
            InputManager.MacroStopwatchSink = _ => macro.TriggerMode = to;
            im.MacroSnapshots[Slot] =
            [
                Macro(MacroTriggerMode.Always, MacroRepeatMode.Once, extended, Step(MacroActionType.Stopwatch), Step(MacroActionType.Delay)),
                macro,
            ];
            for (int i = 0; i < 4; i++) Pass(im, held: true, extended);
        }
        finally
        {
            InputManager.MacroStopwatchSink = stopwatch;
        }
        Assert.Equal(to, macro.TriggerMode);
        Assert.Equal(heard, Heard());
    }

    /// <summary>With background polling off the passes stop while another
    /// window has the focus, and no pass sees the release there. The keys the
    /// macros hold go up at that moment, and a loop that a held trigger or an
    /// open layer keeps ends with them. A loop that nothing holds goes on, an
    /// Always macro's of every layer among them.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, "", false)]
    [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease, "", false)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, "", false)]
    [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, "", false)]
    [InlineData(MacroTriggerMode.Always, MacroRepeatMode.Once, "Base", false)]
    [InlineData(MacroTriggerMode.Always, MacroRepeatMode.Once, "", true)]
    [InlineData(MacroTriggerMode.Toggle, MacroRepeatMode.Once, "", true)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.Once, "", true)]
    [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilNextPress, "", true)]
    public void ALoopThatSomethingHolds_EndsWhenThePassesStop(MacroTriggerMode mode, MacroRepeatMode repeat, string layer, bool goesOn)
    {
        var im = new InputManager();
        var macro = Macro(mode, repeat, false, Loop());
        macro.LayerMask = layer;
        macro.RepeatDelayMs = 0;
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        for (int i = 0; i < 3; i++) Pass(im, held: true);
        Assert.Equal(0.25f, Heard());
        im.ReleaseAllLatchedMacroKeys();
        Assert.Equal(goesOn ? 0.25f : 0f, Heard());
        // The trigger is still held when the passes come back.
        for (int i = 0; i < 3; i++) Pass(im, held: true);
        Assert.Equal(0.25f, Heard());
    }

    /// <summary>A Combo Break ends the run and parks the macro, and the next
    /// press goes on behind the break. A loop above the break plays while the
    /// macro is parked, and ends as every loop of that macro does: at the
    /// release with Turbo or the repeat Until Release. The macro stays
    /// parked.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, false)]
    [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, true)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, false)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, true)]
    public void ALoopAboveAComboBreak_EndsWhenItsMacroLetsGo(MacroTriggerMode mode, MacroRepeatMode repeat, bool extended)
    {
        var im = new InputManager();
        var macro = Parked(mode, repeat, extended);
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false, extended);
        Pass(im, held: true, extended);
        Pass(im, held: true, extended);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0.25f, Heard());
        Pass(im, held: false, extended);
        Assert.Equal(0f, Heard());

        Pass(im, held: true, extended);
        Assert.True(macro.IsExecuting);
        Assert.Equal(2, macro.CurrentActionIndex);
        Assert.Equal(0f, Heard());
    }

    /// <summary>A Toggle's loop plays while the toggle is on: through the
    /// break, and through the press that goes on behind it. The press that
    /// turns the toggle off ends it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoopAboveAComboBreak_PlaysWhileItsToggleIsOn(bool extended)
    {
        var im = new InputManager();
        var macro = Parked(MacroTriggerMode.Toggle, MacroRepeatMode.Once, extended);
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false, extended);
        for (int i = 0; i < 6; i++) Pass(im, held: i < 3, extended);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0.25f, Heard());

        Pass(im, held: true, extended);
        Pass(im, held: false, extended);
        Assert.True(macro.IsExecuting);
        Assert.Equal(2, macro.CurrentActionIndex);
        Assert.Equal(0.25f, Heard());

        Pass(im, held: true, extended);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0f, Heard());
    }

    /// <summary>The same loop when the passes stop with the trigger held: one
    /// that a release ends has no pass left to see it. A Toggle and a macro
    /// that runs once keep theirs, since nothing holds those.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, false)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, false)]
    [InlineData(MacroTriggerMode.Toggle, MacroRepeatMode.Once, true)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.Once, true)]
    public void ALoopAboveAComboBreak_WhenThePassesStop(MacroTriggerMode mode, MacroRepeatMode repeat, bool goesOn)
    {
        var im = new InputManager();
        var macro = Parked(mode, repeat, false);
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        for (int i = 0; i < 3; i++) Pass(im, held: true);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0.25f, Heard());
        im.ReleaseAllLatchedMacroKeys();
        Assert.Equal(goesOn ? 0.25f : 0f, Heard());
    }

    /// <summary>An On Release macro begins with the trigger up. Its loop waits
    /// for no release, so it plays on while the macro is parked.</summary>
    [Fact]
    public void ALoopThatBeganAtTheRelease_PlaysOnAboveAComboBreak()
    {
        var im = new InputManager();
        var macro = Parked(MacroTriggerMode.OnRelease, MacroRepeatMode.UntilRelease, false);
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        Pass(im, held: true);
        for (int i = 0; i < 3; i++) Pass(im, held: false);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0.25f, Heard());
        im.ReleaseAllLatchedMacroKeys();
        Assert.Equal(0.25f, Heard());
    }

    // A loop, the break, and a step that is still under way when a test ends.
    private static MacroItem Parked(MacroTriggerMode mode, MacroRepeatMode repeat, bool extended)
        => Macro(mode, repeat, extended, Loop(), new MacroAction { Type = MacroActionType.ComboBreak },
            new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 });

    /// <summary>The idle pass runs the macros that read a device's connection
    /// and no others. So a connection macro's loop goes on in it, and one that
    /// waits for the release of a controller that is gone ends.</summary>
    [Fact]
    public void TheIdlePass_EndsTheLoopsItDoesNotRun()
    {
        var saved = SettingsManager.UserDevices;
        var im = new InputManager();
        var running = typeof(InputManager).GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true, ProductName = "Pad" };
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserDevices.Items.Add(pad);
            int run = im.StampRun();
            running.SetValue(im, true);
            im.NoteEnumerationBegan(run, 1000);
            im.NoteDevicesEnumerated(run);

            var gone = Macro(MacroTriggerMode.CustomExpression, MacroRepeatMode.UntilRelease, false, Loop());
            gone.TriggerExpression = "!a";
            gone.TriggerExpressionVariables.Add(new MacroExpressionVariable { Spec = "con:" + pad.InstanceGuid });
            var held = Macro(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, false, Loop(Other));
            im.MacroSnapshots[Slot] = [gone, held];
            Pass(im, held: false);
            Pass(im, held: true);
            Assert.Equal(0.25f, Heard());

            pad.IsOnline = false;
            void Idle()
            {
                im.EvaluateConnectionMacros();
                im.ReleaseAllLatchedMacroKeys(idle: true);
            }
            Idle();
            // The held one's loop is over and the connection macro's plays.
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(0.25f, Heard());
                Idle();
            }
            // The pad is back, which is this macro's release.
            pad.IsOnline = true;
            Idle();
            Assert.Equal(0f, Heard());
        }
        finally
        {
            running.SetValue(im, false);
            SettingsManager.UserDevices = saved;
        }
    }

    /// <summary>With the repeat Once or Fixed Count the run is over long
    /// before the release, so nothing ended the loop. Until Release is the
    /// control.</summary>
    [Theory]
    [InlineData(MacroRepeatMode.Once, false)]
    [InlineData(MacroRepeatMode.Once, true)]
    [InlineData(MacroRepeatMode.FixedCount, false)]
    [InlineData(MacroRepeatMode.UntilRelease, false)]
    public void AWhileHeldLoop_EndsAtTheRelease(MacroRepeatMode repeat, bool extended)
    {
        var im = new InputManager();
        im.MacroSnapshots[Slot] = [Macro(MacroTriggerMode.WhileHeld, repeat, extended, Loop())];
        Pass(im, held: false, extended);
        for (int press = 0; press < 2; press++)
        {
            for (int i = 0; i < 5; i++) Pass(im, held: true, extended);
            Assert.Equal(0.25f, Heard());
            Pass(im, held: false, extended);
            Assert.Equal(0f, Heard());
        }
    }

    /// <summary>A quick tap: the run reaches the loop after the release, and
    /// it is not heard.</summary>
    [Fact]
    public void AWhileHeldLoop_ThatItsRunReachesAfterTheRelease_IsNotHeard()
    {
        var im = new InputManager();
        var wait = new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 };
        var macro = Macro(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, false, wait, Loop());
        im.MacroSnapshots[Slot] = [macro];
        Pass(im, held: false);
        Pass(im, held: true);
        Pass(im, held: false);
        Assert.True(macro.IsExecuting);
        wait.DurationMs = 0;
        for (int i = 0; i < 3; i++) Pass(im, held: false);
        Assert.False(macro.IsExecuting);
        Assert.Equal(0f, Heard());
    }

    /// <summary>An Always macro on a layer is held by that layer.</summary>
    [Fact]
    public void AnAlwaysLoop_EndsWhenItsLayerCloses()
    {
        var set = new MappingSet();
        set.ShiftActivators.Add(new ShiftActivator { LayerMask = "Aim", LayerName = "Aim", Descriptor = "Button 9", Mode = "Hold" });
        var saved = SettingsManager.SlotMappingSets[Slot];
        SettingsManager.SlotMappingSets[Slot] = set;
        try
        {
            var im = new InputManager();
            var macro = Macro(MacroTriggerMode.Always, MacroRepeatMode.Once, false, Loop());
            macro.LayerMask = "Aim";
            im.MacroSnapshots[Slot] = [macro];
            void PassWithLayer(bool open)
            {
                var pad = new CustomInputState();
                pad.Buttons[9] = open;
                InputManager.ResolveActiveLayerMask(Slot, set, pad, "");
                Pass(im, held: false);
            }
            for (int i = 0; i < 3; i++) PassWithLayer(open: true);
            Assert.Equal(0.25f, Heard());
            PassWithLayer(open: false);
            Assert.Equal(0f, Heard());
        }
        finally { SettingsManager.SlotMappingSets[Slot] = saved; }
    }

    /// <summary>Three controllers with a macro each, on A, and the engine that
    /// runs them. The pages and the deletion are the program's own.</summary>
    private sealed class Three : IDisposable
    {
        private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Engine = typeof(InputService).GetField("_inputManager", Inside);
        private readonly DeviceUnassignConfigLifecycleTests _statics = new();
        private readonly InputManager _im = new();
        private readonly InputService _input;
        private readonly DeviceService _devices;
        public readonly MainViewModel Vm;

        public Three(params MacroItem[] macros)
        {
            (Vm, _input, _devices, _) = DeviceUnassignConfigLifecycleTests.ArrangeThreeControllers();
            for (int i = 0; i < macros.Length; i++) Add(i, macros[i]);
            Engine.SetValue(_input, _im);
        }

        public void Dispose()
        {
            Engine.SetValue(_input, null);
            _statics.Dispose();
        }

        public void Add(int controller, MacroItem macro)
        {
            macro.PadIndex = controller;
            Vm.Pads[controller].Macros.Add(macro);
        }

        public void Pass(bool held)
        {
            typeof(InputService).GetMethod("SyncMacroSnapshots", Inside).Invoke(_input, null);
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < 3; i++) _im.CombinedOutputStates[i].Buttons = held ? Gamepad.A : (ushort)0;
                typeof(InputManager).GetMethod("EvaluateMacros", Inside).Invoke(_im, null);
            }
        }

        public void Press()
        {
            Pass(held: false);
            Pass(held: true);
        }

        public void Delete(int controller)
        {
            var info = _devices.DeleteSlot(controller);
            _input.OnSlotDeleted(controller, info.Type, info.OldGroupPosition);
        }
    }

    /// <summary>Each controller plays a loop, and one is deleted. Its loop ends
    /// with the output it had. The others play on through theirs, and stop at
    /// the numbers they have now.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TheOthersPlayOn_WhenAControllerIsDeleted(int gone)
    {
        using var three = new Three([.. new[] { 100, 50, 25 }.Select(volume =>
            Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false, Loop(Tone, volume)))]);
        three.Press();
        three.Pass(held: false);
        float[] loud = [0.25f, 0.125f, 0.0625f];
        Assert.Equal(loud, _players.Select(p => p.Loudest()));

        three.Delete(gone);
        three.Pass(held: false);
        loud[gone] = 0f;
        Assert.Equal(loud, _players.Select(p => p.Loudest()));
        Assert.Equal(Enumerable.Range(0, 3).Select(i => i == gone ? 1 : 0), _players.Select(p => p.Disposals));

        int now = 0;
        foreach (int was in Enumerable.Range(0, 3).Where(i => i != gone))
        {
            SoundMacroService.StopSlot(now++);
            loud[was] = 0f;
            Assert.Equal(loud, _players.Select(p => p.Loudest()));
        }
    }

    /// <summary>At the new number a loop ends as before, and pressed again it
    /// plays once.</summary>
    [Theory]
    [InlineData("pressed again", 0.25f)]
    [InlineData("macro off", 0f)]
    [InlineData("another mode", 0f)]
    [InlineData("Stop Sounds", 0f)]
    public void ALoopThatPlayedOn_EndsAsBefore(string how, float heard)
    {
        using var three = new Three(Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false),
            Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false, Loop()));
        three.Press();
        three.Pass(held: false);
        three.Delete(0);
        three.Pass(held: false);
        Assert.Equal(0.25f, Heard());

        var macro = three.Vm.Pads[0].Macros[0];
        switch (how)
        {
            case "macro off": macro.IsEnabled = false; break;
            case "another mode": macro.TriggerMode = MacroTriggerMode.DoublePress; break;
            case "Stop Sounds":
                three.Add(0, Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false, new MacroAction { Type = MacroActionType.SoundStop }));
                break;
        }
        three.Pass(held: how is "pressed again" or "Stop Sounds");
        Assert.Equal(heard, Heard());
        Assert.Single(_players);
    }

    /// <summary>The macros are made anew at the new numbers, so a run ends, and
    /// a loop that the run, a held trigger or a Toggle keeps ends with it. A
    /// trigger still held plays it again.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, 0)]
    [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, 0)]
    [InlineData(MacroTriggerMode.Toggle, MacroRepeatMode.Once, 0)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, 0)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilNextPress, 0)]
    [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.Once, 60000)]
    public void ALoopThatARunKeeps_EndsWithTheRun(MacroTriggerMode mode, MacroRepeatMode repeat, int thenWaitMs)
    {
        foreach (bool held in new[] { true, false })
        {
            using var three = new Three(Macro(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false),
                Macro(mode, repeat, false, Loop(), new MacroAction { Type = MacroActionType.Delay, DurationMs = thenWaitMs }));
            three.Press();
            Assert.Equal(0.25f, Heard());
            three.Delete(0);
            three.Pass(held);
            Assert.Equal((held, held ? 0.25f : 0f), (held, Heard()));
            SoundMacroService.StopAll();
        }
    }

    /// <summary>A file takes a moment to read the first time. A loop that waits
    /// for it goes along to the new number and to the macro made anew, and it
    /// plays once when a macro that repeats asked for it again
    /// meanwhile.</summary>
    [Fact]
    public void ALoopWhoseFileIsStillRead_GoesAlongAndPlaysOnce()
    {
        object Kept(string field) => typeof(SoundMacroService).GetField(field, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        string file = Path.Combine(Path.GetTempPath(), $"PadForge-loop-{Guid.NewGuid():N}.wav");
        var gate = Kept("_lock");
        try
        {
            using (var wav = new WaveFileWriter(file, new WaveFormat(48000, 16, 2)))
                wav.WriteSamples(Enumerable.Repeat((short)8192, 9600).ToArray(), 0, 9600);
            object was = new(), now = new();
            // Reading a file ends with the lock, so all of this comes first.
            lock (gate)
            {
                for (int i = 0; i < 3; i++) SoundMacroService.Play(Slot, was, file, 100, loop: true);
                Assert.Single((IEnumerable)Kept("_pending"));
                SoundMacroService.MoveSlot(Slot, 3);
                SoundMacroService.HandOver(was, now);
            }
            float HeardNow() { lock (gate) return Heard(); }
            Assert.True(SpinWait.SpinUntil(() => HeardNow() > 0f, 5000));
            Assert.Equal(0.25f, HeardNow(), 3);
            SoundMacroService.StopLoopsForMacro(Slot, was);
            Assert.Equal(0.25f, HeardNow(), 3);
            SoundMacroService.StopLoopsForMacro(3, now);
            Assert.Equal(0f, HeardNow());
        }
        finally
        {
            lock (gate) Cache.Remove(file);
            File.Delete(file);
        }
    }

    /// <summary>A controller whose own speaker or motors play the loop is
    /// gone, and the loop with it. The next press starts it again, on the PC's
    /// output while the controller is away. It counted as playing, so nothing
    /// was heard until a Stop Sounds step ran.</summary>
    [Theory]
    [InlineData(typeof(AudioPassthroughService))]
    [InlineData(typeof(HapticToneService))]
    [InlineData(typeof(WiiSpeakerService))]
    public void ALoopEndsWithTheControllerItPlaysOn(Type outputs)
    {
        const BindingFlags inside = BindingFlags.Static | BindingFlags.NonPublic;
        var suppressed = outputs.GetField("_suppressed", inside);
        var before = suppressed?.GetValue(null);
        var type = outputs.GetNestedType("Sink", BindingFlags.NonPublic);
        var sink = Activator.CreateInstance(type, true);
        var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
        var pad = Guid.NewGuid();
        type.GetField("DeviceGuid").SetValue(sink, pad);
        type.GetField("Slot").SetValue(sink, Slot);
        type.GetField("MacroMixer").SetValue(sink, mixer);
        type.GetField("IsPeer")?.SetValue(sink, true);
        var macro = new object();
        void Play() => SoundMacroService.Play(Slot, macro, Tone, 100, loop: true);
        try
        {
            suppressed?.SetValue(null, false);
            lock (outputs.GetField("_lock", inside).GetValue(null))
            {
                var sinks = outputs.GetField("_sinks", inside).GetValue(null);
                if (sinks is IDictionary byPad) byPad[pad] = sink;
                else ((IList)sinks).Add(sink);
                Play();
                Assert.Single(mixer.MixerInputs);
                Assert.Empty(_players);
            }
            outputs.GetMethod("Reconcile").Invoke(null, null);
            Assert.True(SpinWait.SpinUntil(() => { Play(); return Heard() > 0f; }, 5000));
            Assert.Equal(0.25f, Heard());
        }
        finally { suppressed?.SetValue(null, before); }
    }
}
