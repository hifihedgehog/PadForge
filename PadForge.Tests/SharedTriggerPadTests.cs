using PadForge.Common.Input;
using PadForge.Common.Input.Flydigi;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>What a game sends to the triggers of a pad that is assigned to two
/// controllers, and what a macro or a game mod holds on them. The writer of the
/// lower controller alone drives such a pad, so it plays what the higher one has
/// too. It read its own controller only, and the other one's effect never
/// came.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class SharedTriggerPadTests : GameLightRig
{
    const int Lower = 14, Higher = 15;
    const string Address = "test://shared-apex5";

    /// <summary>A resistance, a band that gives way, and a game's
    /// off.</summary>
    static readonly byte[] Resists = [0x01, 40, 200, 0, 0, 0, 0, 0, 0, 0, 0],
        GivesWay = [0x02, 40, 160, 200, 0, 0, 0, 0, 0, 0, 0],
        Off = new byte[11];

    readonly Func<string, IHidReportChannel> opener = FlydigiApexSession.Opener;
    readonly Guid apex = Guid.NewGuid();
    readonly FlydigiApexSession session;

    readonly Func<int, MacroTriggerEffectState> macrosBefore = UserEffectsDispatcher.MacroTriggerEffectsProvider;
    readonly Action<int> changedBefore = MacroTriggerEffectState.Changed;
    readonly Dictionary<int, MacroTriggerEffectState> macros = new() { [Lower] = new(Lower), [Higher] = new(Higher) };
    readonly GameModSender mod = new(40000, 0, "Mod.exe", null, Environment.TickCount64);

    /// <summary>The DualSense on both controllers and the writer of the higher
    /// one, once <see cref="Share(bool)"/> has made them.</summary>
    Guid shared;
    UserEffectsDispatcher higher;

    public SharedTriggerPadTests()
    {
        FlydigiApexSession.Opener = FlydigiAuditFixTests.Apex5Pad().Open;
        session = FlydigiApexSession.Open(Address, FlydigiApexModel.Apex5);
        FlydigiApexService.AddForTest(apex, Address, session);
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = apex, VendorId = FlydigiApexProtocol.NewVendorId, ProdId = FlydigiApexProtocol.Apex5ProductId,
            IsOnline = true, IsEnabled = true, DevicePath = Address,
        });
        UserEffectsDispatcher.MacroTriggerEffectsProvider = slot => macros.GetValueOrDefault(slot);
        MacroTriggerEffectState.Changed = UserEffectsDispatcher.NotifyModEffectsChanged;
        GameModEffects.ResetForTest();
        GameModEffects.OrderedSlotsOverrideForTest = static () => new[] { Lower, Higher };
    }

    public override void Dispose()
    {
        base.Dispose();
        UserEffectsDispatcher.MacroTriggerEffectsProvider = macrosBefore;
        MacroTriggerEffectState.Changed = changedBefore;
        GameModEffects.ResetForTest();
        mod.Dispose();
        FlydigiApexSession.Opener = opener;
        FlydigiApexService.ForgetAllForTest();
        session?.Dispose();
    }

    /// <summary>One game alone sends an effect, the higher controller's. The
    /// other one has sent nothing, or an off, before the effect or after
    /// it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(1)]
    public void TheHigherControllersEffect_ReachesThePad(int? otherGamesOff)
    {
        Share();
        long now = Environment.TickCount64;
        if (otherGamesOff is int at) Output(Lower, now + at, left: Off);
        Output(Higher, now, left: Resists);
        UntilShown(Resists, "the pad plays the higher controller's effect");
    }

    /// <summary>Both games send one. The one written last stands, as on a
    /// DualSense, and the other one is back when its game turns it
    /// off.</summary>
    [Theory]
    [InlineData(Lower, Higher)]
    [InlineData(Higher, Lower)]
    public void OfTwoEffects_TheOneWrittenLastStands(int first, int last)
    {
        Share();
        long now = Environment.TickCount64;
        Output(first, now, left: Resists);
        UntilShown(Resists, "the pad plays the first effect");
        Output(last, now + 1, left: GivesWay);
        UntilShown(GivesWay, "the pad plays the last effect");
        Output(last, now + 2, left: Off);
        UntilShown(Resists, "the first effect is back");
    }

    [Fact]
    public void EachTrigger_HasTheEffectWrittenToIt()
    {
        Share();
        long now = Environment.TickCount64;
        // The right trigger's flag and its block.
        var right = Payload();
        right[0] = 0x04;
        Resists.CopyTo(right, 10);
        Enter(Lower, Light(Lower), now, right);
        Output(Higher, now + 1, left: GivesWay);
        UntilShown(GivesWay, "the left trigger plays the higher controller's effect");
        UntilShown(Resists, "the right trigger plays the lower controller's effect", right: true);
    }

    /// <summary>The higher controller's game turns its effect off, or its
    /// controller goes. Nothing stays on the trigger.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEndOfTheHigherControllersEffect_LetsTheTriggerGo(bool controllerGoes)
    {
        var (_, higher) = Share();
        long now = Environment.TickCount64;
        Output(Higher, now, left: Resists);
        UntilShown(Resists, "the pad plays the higher controller's effect");
        if (controllerGoes) higher.Dispose();
        else Output(Higher, now + 1, left: Off);
        UntilShown(Off, "the trigger is let go");
    }

    /// <summary>The higher controller's game is silent for as long as it takes to
    /// count as gone, and the trigger is let go. When it writes the same effect
    /// again, the pad has it again, although the lower writer rests by
    /// then.</summary>
    [Fact]
    public void ASilentGamesEffect_GoesAndReturnsWithTheGame()
    {
        var (lower, _) = Share();
        long now = Environment.TickCount64;
        Output(Higher, now, left: Resists);
        UntilShown(Resists, "the pad plays the higher controller's effect");
        // Its last write is that old.
        Output(Higher, now - GameLightbarCapture.LapseMs, left: Resists);
        UntilShown(Off, "the trigger is let go");
        // The two seconds that a writer runs on for after a change are over.
        Field("_modChangedMs").SetValue(lower, 0L);
        Until(() => !(bool)Field("_animTickActive").GetValue(lower)!, "the lower writer rests");
        Output(Higher, Environment.TickCount64, left: Resists);
        UntilShown(Resists, "the same effect is back");
    }

    /// <summary>The two controllers share another pad, and the Apex is the lower
    /// one's alone. It plays the game of that one and no other.</summary>
    [Fact]
    public void AnApexOnOneController_PlaysThatControllersGameAlone()
    {
        Assign(apex, Lower, Still());
        Assign(XboxPad(Lower), Higher, Still());
        var lower = Start(Lower);
        Start(Higher);
        long now = Environment.TickCount64;
        Output(Higher, now, left: GivesWay);
        lower.ApplyOnce();
        Assert.Equal<FlydigiTriggerCommand?>(Command(Off, right: false), Shown(right: false));
        Output(Lower, now, left: Resists);
        UntilShown(Resists, "the pad plays its own controller's effect");
    }

    /// <summary>A macro or a game mod holds an effect on the higher controller.
    /// The pad has it until it ends, and then the card's own setting, which is
    /// off.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AHoldOnTheHigherController_ReachesThePadUntilItsEnd(bool byMod, bool dualSense)
    {
        var untilLeft = Share(dualSense);
        Begin(byMod, Higher, Resists);
        untilLeft(Resists, "the pad plays what the higher controller holds");
        End(byMod, Higher);
        untilLeft(Off, "the trigger is let go");
    }

    /// <summary>Both controllers hold one. The one that began last stands, and
    /// the other one is back when it ends.</summary>
    [Theory]
    [InlineData(false, false, Lower, Higher)]
    [InlineData(false, false, Higher, Lower)]
    [InlineData(false, true, Lower, Higher)]
    [InlineData(false, true, Higher, Lower)]
    [InlineData(true, false, Lower, Higher)]
    [InlineData(true, false, Higher, Lower)]
    [InlineData(true, true, Lower, Higher)]
    [InlineData(true, true, Higher, Lower)]
    public void OfTwoHolds_TheOneBegunLastStands(bool byMod, bool dualSense, int first, int last)
    {
        var untilLeft = Share(dualSense);
        Begin(byMod, first, Resists);
        untilLeft(Resists, "the pad plays the first effect");
        Begin(byMod, last, GivesWay);
        untilLeft(GivesWay, "the pad plays the last effect");
        End(byMod, last);
        untilLeft(Resists, "the first effect is back");
    }

    /// <summary>A macro's effect on the higher controller also ends at its time,
    /// and with its controller.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AMacrosEffect_EndsAtItsTimeAndWithItsController(bool controllerGoes, bool dualSense)
    {
        var untilLeft = Share(dualSense);
        // An effect with a time keeps the writer of its controller running.
        macros[Higher].Play(Resists, MacroTriggerEffectSide.Left, Environment.TickCount64 + Hour * 1000L, owner: null);
        untilLeft(Resists, "the pad plays the macro's effect");
        if (controllerGoes) higher.Dispose();
        // The same effect once more, with a time that is over. That is no new
        // effect and wakes no writer, so the running one finds the end.
        else macros[Higher].Play(Resists, MacroTriggerEffectSide.Left, Environment.TickCount64, owner: null);
        untilLeft(Off, "the trigger is let go");
    }

    /// <summary>A game's effect on either controller stands before a macro's,
    /// which is back once the game has let the trigger go.</summary>
    [Theory]
    [InlineData(Lower)]
    [InlineData(Higher)]
    public void AGamesEffect_StandsBeforeAMacros(int played)
    {
        Share();
        Begin(byMod: false, Higher, GivesWay);
        UntilShown(GivesWay, "the pad plays the macro's effect");
        long now = Environment.TickCount64;
        Output(played, now - 3000, left: Resists);
        UntilShown(Resists, "the game's effect stands");
        // An off keeps the trigger for a second and a half, and this one is older.
        Output(played, now - 2000, left: Off);
        UntilShown(GivesWay, "the macro's effect is back");
    }

    /// <summary>A macro on the higher controller holds an effect on a DualSense
    /// that both have. Where the game of either plays one, no writer puts the
    /// macro's there, or the two would take turns. An off of the lower one's
    /// game leaves the macro's.</summary>
    [Theory]
    [InlineData(Lower)]
    [InlineData(Higher)]
    public void OnADualSense_AGamesEffectStandsBeforeAMacros(int played)
    {
        var untilLeft = Share(dualSense: true);
        Begin(byMod: false, Higher, GivesWay);
        untilLeft(GivesWay, "the pad plays the macro's effect");
        Output(played, Environment.TickCount64, left: Resists);
        Assert.Null(Held());
        // An off of the macro's own controller keeps the trigger for a second
        // and a half, and this one is older.
        Output(played, Environment.TickCount64 - (played == Lower ? 0 : 2000), left: Off);
        Assert.Equal(GivesWay, Held());

        byte[] Held()
        {
            var asked = new object[] { shared, null };
            Assert.True((bool)typeof(UserEffectsDispatcher).GetMethod("SharedHold", Own)!.Invoke(higher, asked)!);
            return ((GameModEffects.Hold)asked[1])?.LeftTrigger;
        }
    }

    /// <summary>The lower controller starts while the higher one's game holds an
    /// effect, and writes the pad from then on. It lets the trigger go once the
    /// game counts as gone, though nothing else wakes its writer.</summary>
    [Fact]
    public void AControllerThatTakesThePadOver_LetsASilentGamesEffectGo()
    {
        Assign(apex, Lower, Still());
        Assign(apex, Higher, Still());
        Start(Higher);
        // Three seconds are left of the time the game has.
        Output(Higher, Environment.TickCount64 - GameLightbarCapture.LapseMs + 3000, left: Resists);
        UntilShown(Resists, "the pad plays the higher controller's effect");
        Start(Lower);
        UntilShown(Off, "the trigger is let go");
    }

    /// <summary>A game mod colors the light bar of the higher controller. The
    /// DualSense that both have shows it until it ends.</summary>
    [Fact]
    public void AModsColorOnTheHigherController_ReachesASharedDualSense()
    {
        Share(dualSense: true);
        int own = Colors(shared)[^1];
        GameModEffects.Apply(new GameModProtocol.Instruction(GameModProtocol.RgbUpdate,
            new[] { Higher - Lower, 0x11, 0x22, 0x33 }), mod);
        Until(() => Colors(shared)[^1] == Game, "the pad shows the mod's color");
        End(byMod: true, Higher);
        Until(() => Colors(shared)[^1] == own, "the pad has its own color back");
    }

    /// <summary>The two controllers share another pad, and the Apex is the lower
    /// one's alone. What the higher one holds stays off it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnApexOnOneController_PlaysThatControllersHoldAlone(bool byMod)
    {
        Assign(apex, Lower, Still());
        Assign(XboxPad(Lower), Higher, Still());
        var lower = Start(Lower);
        Start(Higher);
        Begin(byMod, Higher, GivesWay);
        lower.ApplyOnce();
        Assert.Equal<FlydigiTriggerCommand?>(Command(Off, right: false), Shown(right: false));
        Begin(byMod, Lower, Resists);
        UntilShown(Resists, "the pad plays what its own controller holds");
    }

    /// <summary>A macro or a game mod puts an effect on a controller's left
    /// trigger.</summary>
    void Begin(bool byMod, int slot, byte[] effect)
    {
        if (byMod)
            // A mod counts the controllers from 0. Mode 12 takes the first byte
            // of a block by its place in a list, 1 for a resistance and 5 for a
            // band that gives way, and the next bytes as they are.
            GameModEffects.Apply(new GameModProtocol.Instruction(GameModProtocol.TriggerUpdate, new[]
            {
                slot - Lower, GameModProtocol.LeftTrigger, 12, effect == Resists ? 1 : 5, effect[1], effect[2], effect[3],
            }), mod);
        else macros[slot].Play(effect, MacroTriggerEffectSide.Left, long.MaxValue, owner: null);
    }

    void End(bool byMod, int slot)
    {
        if (byMod) GameModEffects.Reset(slot - Lower);
        else macros[slot].Stop(MacroTriggerEffectSide.Left);
    }

    /// <summary>An Apex or a DualSense on both controllers, after the first pass
    /// of their writers.</summary>
    /// <returns>The wait until its left trigger has an effect.</returns>
    Action<byte[], string> Share(bool dualSense)
    {
        if (!dualSense)
        {
            higher = Share().High;
            return (effect, what) => UntilShown(effect, what);
        }
        shared = Pad(Lower, DualSense);
        Assign(shared, Higher, Still());
        Start(Lower);
        higher = Start(Higher);
        return (effect, what) => Until(() => LeftBlock().AsSpan().SequenceEqual(effect), what);
    }

    /// <summary>The left trigger's block in the last report that set
    /// it.</summary>
    byte[] LeftBlock()
        => Bodies(shared).Where(b => b.Length >= 47 && (b[0] & 0x08) != 0).Select(b => b[21..32]).LastOrDefault() ?? Off;

    /// <summary>The Apex on both controllers, and their writers after the first
    /// pass.</summary>
    (UserEffectsDispatcher Low, UserEffectsDispatcher High) Share()
    {
        Assign(apex, Lower, Still());
        Assign(apex, Higher, Still());
        return (Start(Lower), Start(Higher));
    }

    /// <summary>A light that keeps no writer running, so only the effects
    /// do.</summary>
    static DeviceSlotConfig Still() => new() { LightbarMode = LightbarMode.Static };

    void UntilShown(byte[] effect, string what, bool right = false)
    {
        var command = Command(effect, right);
        Until(() => Shown(right) == command, what);
    }

    /// <summary>What the pad is sent for an effect. An off is the
    /// release.</summary>
    static FlydigiTriggerCommand Command(byte[] effect, bool right)
    {
        var sent = new List<FlydigiTriggerCommand>();
        new FlydigiTriggerEngine(emulate: true, sent.Add)
            .Set(right ? FlydigiTriggerSide.Right : FlydigiTriggerSide.Left, effect, ours: true, 0);
        return sent[^1];
    }

    /// <summary>The command one of the pad's triggers was sent last.</summary>
    FlydigiTriggerCommand? Shown(bool right)
    {
        object side = typeof(FlydigiTriggerEngine).GetField(right ? "_right" : "_left", Own)!.GetValue(session.Triggers)!;
        return (FlydigiTriggerCommand?)side.GetType().GetField("Last")!.GetValue(side);
    }
}
