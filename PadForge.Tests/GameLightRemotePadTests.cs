using PadForge.Common.Input;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>What a DualSense on another PC shows of a game's player lights,
/// trigger effects and mute light. No pass-through lane reaches it, so each
/// takes a pass of its slot: one when the game sets it, and one when PadForge's
/// own comes back.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameLightRemotePadTests : GameLightRig
{
    const int Slot = 15;

    static readonly string Effect = Convert.ToHexString(Program), Off = Convert.ToHexString(new byte[11]);

    /// <summary>The programs a pad was sent for one trigger, in order.</summary>
    List<string> Programs(Guid pad, bool right = false)
        => Bodies(pad).Where(b => (b[0] & (right ? 0x04 : 0x08)) != 0)
            .Select(b => Convert.ToHexString(b, right ? 10 : 21, 11)).ToList();

    List<byte> MuteLights(Guid pad) => Bodies(pad).Where(b => (b[1] & 0x01) != 0).Select(b => b[8]).ToList();

    /// <summary>The pad's Player LEDs are off on its page. A game's player
    /// lights are gone 1.5 seconds after the game set them, however long the
    /// pad keeps the game's color and although the game goes on with other
    /// output.</summary>
    [Theory]
    [InlineData(GameColorHold.DefaultSeconds)]
    [InlineData(Hour)]
    public void ThePadsOwnPlayerLights_ComeBackAfterTheGames(int keep)
    {
        var pad = Pad(Slot, DualSense, keep);
        On(Slot)[pad].PlayerLedMode = PlayerLedMode.Off;
        Start(Slot);
        int own = Rows(pad).Last();
        Assert.NotEqual(GameRow, own);
        Output(Slot, Environment.TickCount64, row: GameRow);
        Until(() => Rows(pad).Contains(GameRow), "the pad shows the game's player lights");
        Until(() =>
        {
            Output(Slot, Environment.TickCount64);
            return Rows(pad).Last() == own;
        }, "the pad's own player lights come back");
    }

    [Fact]
    public void AGamesTriggerEffect_ReachesThePad_AndSoDoesItsEnd()
    {
        var pad = Pad(Slot, DualSense);
        Start(Slot);
        Output(Slot, Environment.TickCount64, left: Program);
        Until(() => Programs(pad).Contains(Effect), "the pad gets the game's trigger effect");
        Output(Slot, Environment.TickCount64, left: new byte[11]);
        Until(() => Programs(pad).SkipWhile(p => p != Effect).Contains(Off), "the pad gets the end of the effect");
    }

    /// <summary>The game closes with its trigger effects on. A pad on this PC
    /// gets its triggers back from the pass-through lane after fifteen silent
    /// seconds, and this one in the same moment.</summary>
    [Fact]
    public void AClosedGamesTriggerEffects_GoWhenTheLaneLetsGo()
    {
        var pad = Pad(Slot, DualSense);
        Start(Slot);
        using var lane = new DualSensePassthroughDispatcher(Slot);
        lane.Start();
        byte[] both = BothTriggers();
        Enter(Slot, Light(Slot), Environment.TickCount64, both);
        Until(() => Programs(pad).Contains(Effect) && Programs(pad, right: true).Contains(Effect), "the pad gets the game's trigger effects");
        // The game's word counts for 1.5 seconds. The effects stay on the pad.
        Until(() => UserEffectsDispatcher.PeekExternalOverrides(Slot).LeftTriggerEffect == null, "the game's word is over");
        Assert.Equal((Effect, Effect), (Programs(pad, right: true).Last(), Programs(pad).Last()));

        lane.Enqueue(0x02, both, Environment.TickCount64 - 15_000);
        Until(() => Programs(pad).Last() == Off && Programs(pad, right: true).Last() == Off, "the pad gets its triggers back");
    }

    /// <summary>The user deletes the virtual controller while the game's
    /// trigger effects are on.</summary>
    [Fact]
    public void AGamesTriggerEffects_GoWithTheController()
    {
        var pad = Pad(Slot, DualSense);
        var dispatcher = Start(Slot);
        Enter(Slot, Light(Slot), Environment.TickCount64, BothTriggers());
        Until(() => Programs(pad).Contains(Effect) && Programs(pad, right: true).Contains(Effect), "the pad gets the game's trigger effects");
        dispatcher.HandBackGameLights(Light(Slot));
        Assert.Equal((Off, Off), (Programs(pad, right: true).Last(), Programs(pad).Last()));
    }

    static byte[] BothTriggers()
    {
        byte[] payload = Payload(left: Program);
        payload[0] |= 0x04;
        Program.CopyTo(payload, 10);
        return payload;
    }

    [Fact]
    public void AGamesMuteLight_ReachesThePad()
    {
        var pad = Pad(Slot, DualSense);
        Start(Slot);
        Assert.DoesNotContain((byte)1, MuteLights(pad));
        Output(Slot, Environment.TickCount64, mute: 1);
        Until(() => MuteLights(pad).Contains(1), "the pad gets the game's mute light");
    }

    /// <summary>Most games write their whole state with every report. Only a
    /// change costs a pass, or a state written again more than 1.5 seconds
    /// after the last time. The reports here come a millisecond apart by their
    /// dates, which lie ahead, so no wait of a busy PC counts between
    /// them.</summary>
    [Fact]
    public void TheSameEffectsAgain_CostNoPass()
    {
        Pad(Slot, DualSense);
        var dispatcher = Start(Slot);
        long at = Environment.TickCount64 + 60_000;
        Output(Slot, at, Game, GameRow, left: Program, mute: 1);
        NoPassOwed(dispatcher);
        int passes = dispatcher.FullLaneVisits;
        for (int i = 1; i <= 50; i++) Output(Slot, at + i, Game, GameRow, left: Program, mute: 1);
        NoPassOwed(dispatcher);
        Assert.Equal(passes, dispatcher.FullLaneVisits);
    }
}
