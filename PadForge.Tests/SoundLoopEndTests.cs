using System.Collections;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// What ends a Play Sound step with Loop Until Stopped: its macro, when that
/// is turned off or removed, and the release of a While Held macro, as the
/// option's tooltip says. The sound is heard through a player that stands for
/// the PC's output.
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

    private static MacroAction Loop(string file = Tone) => new()
    {
        Type = MacroActionType.PlaySound, SoundFilePath = file, SoundVolume = 100, SoundLoop = true,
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
            case "step removed": macro.Actions.Remove(step); break;
            case "step loops no more": step.SoundLoop = false; break;
        }
        Pass(im, held: false);
        // The macro's other loop goes on where its step does.
        Assert.Equal(how.StartsWith("step", StringComparison.Ordinal) ? 0.25f : 0f, Heard());
    }
}
