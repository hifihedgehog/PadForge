using System.IO;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>The end of a game's light on a slot with and without a Sony pad. A
/// DualSense lets the light and the trigger effect of the same game go after
/// fifteen seconds of silence. On a slot without one the effect stands until
/// the game changes it, because an Xbox pad plays it as vibration for as long
/// as the trigger is held (#271).</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameTriggerProgramHoldTests : GameLightRig
{
    const int Slot = 15;

    public override void Dispose()
    {
        base.Dispose();
        DualSensePassthroughDispatcher.ReportSeam = null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutASonyPad_TheProgramOutlastsTheLight(bool litMouse)
    {
        XboxPad(Slot);
        if (litMouse) LitMouse(Slot);
        EndTheLight();
        Assert.Equal(Program, LeftProgram());
    }

    [Fact]
    public void WithADualSense_TheProgramGoesWithTheLight()
    {
        XboxPad(Slot);
        Pad(Slot, DualSense);
        EndTheLight();
        Assert.Null(LeftProgram());
    }

    /// <summary>After fifteen silent seconds the pass-through lane hands the
    /// triggers back, which asks for a pass where a DualSense on another PC has
    /// the game's effect. This slot has none, and a pass would take the program
    /// from the Xbox pad.</summary>
    [Fact]
    public void WithoutASonyPad_TheProgramOutlastsTheLanesRelease()
    {
        XboxPad(Slot);
        var dispatcher = Start(Slot);
        using var lane = new DualSensePassthroughDispatcher(Slot);
        lane.Start();
        long wrote = Environment.TickCount64 - GameLightbarCapture.LapseMs;
        Output(Slot, wrote, left: Program);
        lane.Enqueue(0x02, Payload(left: Program));
        Until(() => DualSensePassthroughDispatcher.IsHoldingState(Slot), "the lane has the game's frame");
        lane.Enqueue(0x02, Payload(left: Program), wrote);
        Until(() => !DualSensePassthroughDispatcher.IsHoldingState(Slot), "the lane has let go");
        NoPassOwed(dispatcher);
        Assert.Equal(Program, LeftProgram());
    }

    /// <summary>The card gives the left trigger an effect, and a game plays
    /// another one over it. The lane's release turns both triggers off, so the
    /// slot that writes the pad says once more what its card has.</summary>
    [Theory]
    [InlineData(Slot)]
    [InlineData(Slot - 1)]
    public void WithADualSense_TheCardsEffectIsBackAfterTheLanesRelease(int writer)
    {
        var (pad, file) = LocalPad(writer);
        On(writer)[pad].LeftTriggerMode = AdaptiveTriggerMode.Weapon;
        Start(writer);
        if (writer != Slot)
        {
            Assign(pad, Slot, new DeviceSlotConfig());
            Start(Slot);
        }
        byte[] card = Trigger(file);
        Assert.Equal(0x02, card[0]);

        Opened(pad);
        DualSensePassthroughDispatcher.ReportSeam = static (path, report) =>
        {
            File.WriteAllBytes(path, report);
            return true;
        };
        using var lane = new DualSensePassthroughDispatcher(Slot);
        lane.Start();
        long wrote = Environment.TickCount64 - GameLightbarCapture.LapseMs;
        Output(Slot, wrote, left: Program);
        lane.Enqueue(0x02, Payload(left: Program));
        Until(() => Trigger(file).AsSpan().SequenceEqual(Program), "the pad has the game's effect");
        lane.Enqueue(0x02, Payload(left: Program), wrote);
        Until(() => !DualSensePassthroughDispatcher.IsHoldingState(Slot), "the lane has let go");
        Until(() => Trigger(file).AsSpan().SequenceEqual(card), "the card's effect is back");
    }

    /// <summary>What the last report of a pad on USB has for its left
    /// trigger.</summary>
    static byte[] Trigger(string file) => Report(file) is { Length: >= 33 } report ? report[22..33] : [];

    /// <summary>The light ends while the pad is away, and the user picks a
    /// longer time after that. The pad comes back to its player color, since a
    /// light that is over stays over.</summary>
    [Fact]
    public void ALongerTimeChosenAfterTheEnd_DoesNotReviveTheLight()
    {
        var pad = Pad(Slot, DualSense);
        var row = SettingsManager.UserDevices.Items.Single();
        row.IsOnline = false;
        var dispatcher = EndTheLight();

        On(Slot)[pad].GameColorHoldSeconds = Hour;
        row.IsOnline = true;
        dispatcher.ApplyOnce();
        Assert.Equal(new[] { Player(Slot) }, Colors(pad));
        Assert.DoesNotContain(GameRow, Rows(pad));
    }

    /// <summary>The game sets its lights and a trigger program, and is silent
    /// until the lights are over. The watcher's first look may come late on a
    /// busy PC, so the output is dated back to its full silence only once the
    /// watcher has seen the lights.</summary>
    UserEffectsDispatcher EndTheLight()
    {
        var dispatcher = Start(Slot);
        Output(Slot, Environment.TickCount64 - GameLightbarCapture.GraceMs, Game, GameRow, left: Program);
        Assert.Equal(Program, LeftProgram());
        var light = Light(Slot);
        Until(() => light.Reported.Phase == GameLightbarPhase.Held, "the watcher has seen the light");
        Output(Slot, Environment.TickCount64 - GameLightbarCapture.LapseMs, Game, GameRow, left: Program);
        GameLightbarCapture.ArmWatch();
        Until(() => light.Reported == default(GameLightState), "the watcher has seen it end");
        NoPassOwed(dispatcher);
        return dispatcher;
    }

    static byte[] LeftProgram()
    {
        byte[] left = new byte[11], right = new byte[11];
        UserEffectsDispatcher.TryGetInboundTriggerEffects(Slot, left, right, out bool haveLeft, out _);
        return haveLeft ? left : null;
    }
}
