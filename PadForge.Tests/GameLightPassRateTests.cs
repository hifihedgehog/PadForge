using System.Diagnostics;
using PadForge.Common.Input;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>How a game's new light reaches a pad on another PC while its slot
/// runs a timer. A timer whose ticks make a pass takes the light along. One
/// that skips its pass, or stops, still brings it. The game's reports come
/// without the watcher here, so no pass of the watcher's hides a lost
/// one.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameLightPassRateTests : GameLightRig
{
    const int Slot = 15;

    readonly Func<float> peak = UserEffectsDispatcher.AudioPeakProvider;
    readonly Func<int, MacroTriggerEffectState> effects = UserEffectsDispatcher.MacroTriggerEffectsProvider;

    public override void Dispose()
    {
        UserEffectsDispatcher.AudioPeakProvider = peak;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = effects;
        base.Dispose();
    }

    static void Set(int color) => UserEffectsDispatcher.NotifyExternalSubsystems(Slot, Payload(color));

    static bool Runs(UserEffectsDispatcher dispatcher) => (bool)Field("_animTickActive").GetValue(dispatcher)!;

    /// <summary>A game that changes its light with every report during a
    /// rumble. The rumble's timer makes thirty passes a second, and each of
    /// them carries the newest color.</summary>
    [Fact]
    public void ARunningTimer_TakesTheLightAlong()
    {
        var pad = Pad(Slot, DualShock4);
        var dispatcher = Start(Slot);
        UserEffectsDispatcher.OnPollingTick(Slot, slotHasGameRumble: true, slotHasAudioRumbleEnabled: false);
        Assert.True(Runs(dispatcher));

        int color = 0x010000, passes = dispatcher.FullLaneVisits;
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 1500)
        {
            Set(++color);
            Thread.Sleep(5);
        }
        passes = dispatcher.FullLaneVisits - passes;
        long ticks = clock.ElapsedMilliseconds / 31 + 3;
        Assert.True(passes <= ticks, $"{passes} passes in the time of {ticks} ticks");
        Until(() => Colors(pad).Last() == color, "the pad shows the game's last color");
    }

    /// <summary>A light that follows the sound skips its pass while the sound
    /// stays as loud as it is.</summary>
    [Fact]
    public void ATimerWhoseSoundIsSteady_StillBringsTheLight()
    {
        UserEffectsDispatcher.AudioPeakProvider = static () => 0.5f;
        var pad = Pad(Slot, DualShock4);
        On(Slot)[pad].LightbarMode = LightbarMode.AudioGradient;
        var dispatcher = Start(Slot);
        dispatcher.StartDeferredEffects();
        Until(() => (float)Field("_lastDispatchedPeak").GetValue(dispatcher)! > 0f, "the timer has made its pass");
        Assert.True(Runs(dispatcher));
        Set(Game);
        Until(() => Colors(pad).Contains(Game), "the pad shows the game's color");
    }

    /// <summary>A macro's trigger effect keeps the timer running until it
    /// ends, and its ticks make no pass.</summary>
    [Fact]
    public void ATimerThatWaitsForAMacrosEffect_StillBringsTheLight()
    {
        var macro = new MacroTriggerEffectState(Slot);
        macro.Play(Program, MacroTriggerEffectSide.Both, Environment.TickCount64 + 600_000, null);
        UserEffectsDispatcher.MacroTriggerEffectsProvider = _ => macro;
        var pad = Pad(Slot, DualShock4);
        var dispatcher = Start(Slot);
        dispatcher.StartDeferredEffects();
        Assert.True(Runs(dispatcher));
        Set(Game);
        Until(() => Colors(pad).Contains(Game), "the pad shows the game's color");
        Assert.True(Runs(dispatcher));
    }

    /// <summary>The game sets its light in the tick that stops the timer,
    /// after that tick has looked for one.</summary>
    [Fact]
    public void ALightThatComesAsTheTimerStops_IsNotLost()
    {
        var pad = Pad(Slot, DualShock4);
        var dispatcher = Start(Slot);
        UserEffectsDispatcher.OnPollingTick(Slot, slotHasGameRumble: true, slotHasAudioRumbleEnabled: false);
        int step = 0;
        UserEffectsDispatcher.MacroTriggerEffectsProvider = _ =>
        {
            // A tick asks for the slot's macro effects itself, once, between
            // its look for work and its stop.
            if (new StackFrame(1).GetMethod()?.Name != "OnAnimTickCore") return null;
            switch (Interlocked.Increment(ref step))
            {
                // This tick still has the rumble. The next one has nothing.
                case 1: Field("_slotNeedsRumbleTimer").SetValue(dispatcher, false); break;
                case 2: Set(Game); break;
            }
            return null;
        };
        Until(() => Volatile.Read(ref step) >= 2 && !Runs(dispatcher), "the timer stops in the tick the light comes in");
        Until(() => Colors(pad).Contains(Game), "the pad shows the game's color");
    }
}
