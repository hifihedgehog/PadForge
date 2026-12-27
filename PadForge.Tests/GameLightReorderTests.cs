using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A reorder of virtual controllers in the middle of a game. What the game set
/// goes with the controller it writes to: the light and the player lights, the
/// trigger effects and the rumble. A controller that keeps its slot goes on as
/// it was, and no slot keeps anything of a controller that left it. The
/// controllers are published the way a create publishes them and have no
/// device.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameLightReorderTests : GameLightRig
{
    const int A = 9, B = 10, C = 11;
    const string Same = "reorder-light", Other = "reorder-light-other";

    readonly InputManager engine;

    // Made after the rig has put its own devices and settings in place.
    public GameLightReorderTests() => engine = new InputManager();

    public override void Dispose()
    {
        typeof(InputManager).GetMethod("DestroyAllVirtualControllers", Own)!.Invoke(engine, null);
        Torn();
        DualSensePassthroughDispatcher.ReportSeam = null;
        base.Dispose();
    }

    // ── Controllers ──

    static FieldInfo Part(string name) => typeof(HMaestroVirtualController).GetField(name, Own)!;

    static UserEffectsDispatcher Effects(HMaestroVirtualController of)
        => (UserEffectsDispatcher)Part("_userEffectsDispatcher").GetValue(of);

    static DualSensePassthroughDispatcher Lane(HMaestroVirtualController of)
        => (DualSensePassthroughDispatcher)Part("_ds5Dispatcher").GetValue(of);

    static bool Is(DualSensePassthroughDispatcher lane, string flag)
        => (bool)typeof(DualSensePassthroughDispatcher).GetField(flag, Own)!.GetValue(lane)!;

    /// <summary>A virtual DualSense on a slot, as its create publishes it, and
    /// the first pass that follows unless a test holds it back.</summary>
    HMaestroVirtualController Create(int slot, string profile = Same, bool start = true)
    {
        var made = (HMaestroVirtualController)RuntimeHelpers.GetUninitializedObject(typeof(HMaestroVirtualController));
        Part("_dispatcherLock").SetValue(made, new object());
        Part("_deckLock").SetValue(made, new object());
        Part("_gameLightbar").SetValue(made, Light(slot));
        Part("_profile").SetValue(made, new HMProfileBuilder().Id(profile).Vid(0x054C).Pid(DualSense).Build());
        Part("_type").SetValue(made, VirtualControllerType.PlayStation);
        typeof(HMaestroVirtualController).GetProperty(nameof(HMaestroVirtualController.IsConnected))!.SetValue(made, true);
        engine.SlotControllerTypes[slot] = VirtualControllerType.PlayStation;
        engine.SlotProfileIds[slot] = profile;
        engine._deviceSlotConfigs[slot] = On(slot).Values.First();
        made.RegisterFeedbackCallback(slot, engine.VibrationStates);
        Assert.True(engine.TryPublishCreatedController(slot, made, out var prior, out var effects));
        Assert.Null(prior);
        if (start) effects.StartDeferredEffects();
        return made;
    }

    /// <summary>The lane that forwards the game's reports to a DualSense of
    /// the slot. It runs no worker here.</summary>
    static DualSensePassthroughDispatcher WithLane(HMaestroVirtualController controller, int slot)
    {
        var lane = new DualSensePassthroughDispatcher(slot);
        Part("_ds5Dispatcher").SetValue(controller, lane);
        return lane;
    }

    void Reorder(int[] before, params int[] after)
        => engine.RerouteVirtualControllersForReorder(VirtualControllerType.PlayStation, before, after);

    /// <summary>Waits for the controllers a reorder destroyed.</summary>
    void Torn()
    {
        var tasks = (Task[])typeof(InputManager).GetField("_pendingDisposeTask", Own)!.GetValue(engine)!;
        Until(() => tasks.All(t => t is null or { IsCompleted: true }), "a destroyed controller is still being torn down");
    }

    // ── What a slot has of its game ──

    static int ColorOf(int slot) => 0x203040 + slot;
    static byte RowOf(int slot) => (byte)(0x20 + slot);
    static byte[] ProgramOf(int slot) => [0x26, (byte)slot, 2, 3, 4, 5, 6, 7, 8, 9, 10];

    static byte[] LeftProgram(int slot)
    {
        byte[] left = new byte[11], right = new byte[11];
        UserEffectsDispatcher.TryGetInboundTriggerEffects(slot, left, right, out bool haveLeft, out _);
        return haveLeft ? left : null;
    }

    static byte? Rumble(int slot) => UserEffectsDispatcher.PeekExternalOverrides(slot).RumbleRight;

    /// <summary>The color, the player lights and the trigger effect the Sony
    /// pads of a slot take, and the color its mice and keyboards take.</summary>
    static string Held(int slot)
    {
        var pads = UserEffectsDispatcher.PeekExternalOverrides(slot);
        GameLightbarCapture.Read(slot, Environment.TickCount64, Hour, out _, out int? mice);
        return Words(pads.LastLightbarRgb is { } rgb ? Color(rgb, 0) : null, pads.LastPlayerIndicator, LeftProgram(slot), mice);
    }

    static string Words(int? color, byte? row, byte[] program, int? mice)
        => $"color {color:X6}, row {row:X2}, program {(program == null ? "" : Convert.ToHexString(program))}, mice {mice:X6}";

    static string Set(int slot) => Words(ColorOf(slot), RowOf(slot), ProgramOf(slot), ColorOf(slot));

    const string Nothing = "color , row , program , mice ";

    /// <summary>Each slot's game has set its light, its player lights and a
    /// trigger effect two seconds ago and is silent since.</summary>
    void Play(params int[] slots)
    {
        long at = Environment.TickCount64 - 2000;
        foreach (int slot in slots) Output(slot, at, ColorOf(slot), RowOf(slot), left: ProgramOf(slot));
    }

    [Theory]
    [InlineData(B, A, C)]
    [InlineData(B, C, A)]
    public void WhatAGameSet_GoesWithItsController(int first, int second, int third)
    {
        int[] before = { A, B, C }, after = { first, second, third };
        foreach (int slot in before) Pad(slot, DualSense, Hour);
        var effects = before.Select(slot => Effects(Create(slot))).ToArray();
        Play(before);
        NoPassOwed(effects);
        Assert.Equal(before.Select(Set), before.Select(Held));

        Reorder(before, after);
        Assert.Equal(before.Select(Set), after.Select(Held));

        // The pass every slot gets once the new order is stored.
        UserEffectsDispatcher.ApplyOnceAll();
        Assert.Equal(before.Select(Set), after.Select(Held));
    }

    [Fact]
    public void AControllerThatKeepsItsSlot_KeepsItsEffectsAndItsLane()
    {
        int[] before = { A, B, C };
        foreach (int slot in before) Pad(slot, DualSense);
        Create(A);
        Create(B);
        var still = Create(C);
        var effects = Effects(still);
        var lane = WithLane(still, C);

        Reorder(before, B, A, C);
        Assert.Same(effects, Effects(still));
        Assert.Same(lane, Lane(still));
        Assert.False(Is(lane, "_disposed"));
        Assert.True(UserEffectsDispatcher.HasLiveDispatcher(C));
    }

    /// <summary>A pad on another PC takes the game's light from PadForge. It
    /// goes from one game's color to the other's with no player color in
    /// between.</summary>
    [Fact]
    public void ThePadsOfBothSlots_TakeTheirNewGamesLightAtOnce()
    {
        int[] before = { A, B };
        var pads = before.ToDictionary(slot => slot, slot => Pad(slot, DualSense, Hour));
        var effects = before.Select(slot => Effects(Create(slot))).ToArray();
        Play(before);
        foreach (int slot in before) Until(() => Colors(pads[slot]).LastOrDefault() == ColorOf(slot), "the pad shows its game's color");
        NoPassOwed(effects);
        var sent = before.ToDictionary(slot => slot, slot => (Colors: Colors(pads[slot]).Count, Rows: Rows(pads[slot]).Count));

        Reorder(before, B, A);
        foreach (var (slot, from) in new[] { (A, B), (B, A) })
        {
            Assert.Equal(new[] { ColorOf(from) }, Colors(pads[slot]).Skip(sent[slot].Colors));
            Assert.Equal(new[] { (int)RowOf(from) }, Rows(pads[slot]).Skip(sent[slot].Rows));
        }
    }

    /// <summary>The second controller's game goes on rumbling while the first
    /// pass after the reorder runs. That rumble belongs to the slot its
    /// controller has now, or the other slot's pad would vibrate on with no
    /// game to stop it.</summary>
    [Fact]
    public void ARumbleDuringTheReorder_EntersItsControllersNewSlot()
    {
        int[] before = { A, B };
        foreach (int slot in before) Pad(slot, DualSense);
        var first = Create(A);
        var second = Create(B);
        var lanes = new[] { WithLane(first, A), WithLane(second, B) };
        bool entered = false, lanesStopped = false;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) =>
        {
            if (!entered)
            {
                entered = true;
                lanesStopped = lanes.All(lane => Is(lane, "_disposed"));
                Enter(second.FeedbackPadIndex, Light(B), Environment.TickCount64, Payload(rumble: 200));
            }
            return (0, 0);
        };

        Reorder(before, B, A);
        Assert.True(entered, "a pass ran during the reorder");
        Assert.Equal((A, B), (second.FeedbackPadIndex, first.FeedbackPadIndex));
        Assert.Null(Rumble(B));
        Assert.Equal((byte)200, Rumble(A));
        Assert.True(lanesStopped, "a pass ran beside the lane of the old order");
    }

    /// <summary>The report's slot was read before the reorder and is used
    /// after it.</summary>
    [Fact]
    public void AReportOnItsWayDuringTheReorder_EntersItsControllersNewSlot()
    {
        int[] before = { A, B };
        foreach (int slot in before) Pad(slot, DualSense);
        var first = Create(A);
        Create(B);
        int read = first.FeedbackPadIndex;
        byte[] payload = Payload(rumble: 200, left: Program);
        var frame = Frame(Light(A), Environment.TickCount64, payload);

        Reorder(before, B, A);
        UserEffectsDispatcher.NotifyExternalSubsystems(read, payload, frame);
        Assert.Equal((null, (byte?)200), (Rumble(A), Rumble(B)));
        Assert.Null(LeftProgram(A));
        Assert.Equal(Program, LeftProgram(B));
    }

    /// <summary>A lane can take a moment to stop. The game's reports are
    /// entered in the slot's record while a controller has a lane, so one
    /// whose lane has stopped keeps it until the next one is there.</summary>
    [Fact]
    public void WhileOneLaneStops_TheOtherControllersReportsAreStillEntered()
    {
        int[] before = { A, B };
        foreach (int slot in before) Pad(slot, DualSense);
        var first = Create(A);
        var second = Create(B);
        WithLane(first, A);
        var slow = WithLane(second, B);
        bool runs = false, hadOne = false;
        var worker = Task.Run(() =>
        {
            Volatile.Write(ref runs, true);
            Until(() => Is(slow, "_disposed"), "the second lane stops");
            hadOne = Lane(first) != null;
        });
        typeof(DualSensePassthroughDispatcher).GetField("_worker", Own)!.SetValue(slow, worker);
        Until(() => Volatile.Read(ref runs), "the second lane's worker runs");

        Reorder(before, B, A);
        Until(() => worker.IsCompleted, "the second lane's worker has ended");
        Assert.True(hadOne, "the first controller had no lane while the second one's stopped");
    }

    /// <summary>A, B, C to B, C, A with C on another profile: A's controller
    /// takes B, and the two others are destroyed. The lane of the destroyed
    /// one on B may not hand B's pad back, since A's game drives it now. The
    /// pads of A and C have nobody, so their lanes let go of them.</summary>
    [Fact]
    public void ALaneLetsGoOfItsPad_UnlessAnotherControllerTakesTheSlot()
    {
        int[] before = { A, B, C };
        foreach (int slot in before) Pad(slot, DualSense);
        var lanes = before.Select(slot => WithLane(Create(slot, slot == C ? Other : Same), slot)).ToArray();

        Reorder(before, B, C, A);
        Torn();
        Assert.All(lanes, lane => Assert.True(Is(lane, "_disposed")));
        Assert.Equal(new[] { false, true, false }, lanes.Select(lane => Is(lane, "_skipShutdownRelease")));
    }

    /// <summary>A destroyed controller goes in the background, after another
    /// one has taken its slot.</summary>
    [Fact]
    public void ALateTeardown_LeavesTheSlotsNewGameAlone()
    {
        Pad(A, DualSense, Hour);
        var gone = Create(A);
        var next = new GameLightbar();
        GameLightbarCapture.Publish(A, next);
        Enter(A, next, Environment.TickCount64 - 2000, Payload(Game, GameRow));

        gone.Disconnect();
        Assert.Equal(Words(Game, GameRow, null, Game), Held(A));
    }

    // ── A trigger effect on the way ──

    static readonly string Off = Convert.ToHexString(new byte[11]);

    static FieldInfo Stamp => typeof(DualSensePassthroughDispatcher).GetField("_lastSourcePacketTicks", Own)!;

    /// <summary>A DualSense on a slot, and the effect its left trigger was sent
    /// last: by a pass, or on this PC by the lane.</summary>
    Func<string> LeftTriggerOn(int slot, bool anotherPc)
    {
        if (anotherPc)
        {
            var far = Pad(slot, DualSense);
            return () => Convert.ToHexString(Bodies(far).Last(b => (b[0] & 0x08) != 0), 21, 11);
        }
        var (pad, file) = LocalPad(slot);
        Opened(pad);
        var forwarded = new ConcurrentDictionary<string, byte[]>();
        DualSensePassthroughDispatcher.ReportSeam = (path, report) =>
        {
            forwarded[path] = report;
            return true;
        };
        return () =>
        {
            byte[] report = forwarded.TryGetValue(file, out var last) ? last : Report(file);
            return (report[1] & 0x08) != 0 ? Convert.ToHexString(report, 22, 11) : null;
        };
    }

    /// <summary>Swaps the controllers of A and B and gives each a running lane
    /// at its new slot. A controller has one only while it has a device, for
    /// which an empty object stands in.</summary>
    /// <returns>The lane of A's controller, which has B now.</returns>
    DualSensePassthroughDispatcher SwapWithLanes(HMaestroVirtualController first, HMaestroVirtualController second)
    {
        var controllers = new[] { first, second };
        foreach (var controller in controllers)
            Part("_controller").SetValue(controller, RuntimeHelpers.GetUninitializedObject(typeof(HMController)));
        try { Reorder([A, B], B, A); }
        finally { foreach (var controller in controllers) Part("_controller").SetValue(controller, null); }
        return Lane(first);
    }

    /// <summary>A game sets a trigger effect and is never heard again, and a
    /// reorder comes before its lane has forwarded it. The effect goes along to
    /// the new slot's DualSense, on this PC and on another, and leaves it after
    /// fifteen silent seconds like any other.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEffectThatGoesAlong_EndsWhenItsGameStaysSilent(bool anotherPc)
    {
        Pad(A, DualSense);
        var left = LeftTriggerOn(B, anotherPc);
        var first = Create(A);
        var second = Create(B);
        // Dated ahead, so that the reorder finds it fresh on a slow PC too.
        long at = Environment.TickCount64 + 60_000;
        WithLane(first, A).Enqueue(0x02, Payload(left: ProgramOf(A)), at);
        Output(A, at, left: ProgramOf(A));

        var lane = SwapWithLanes(first, second);
        Assert.Equal(Convert.ToHexString(ProgramOf(A)), left());
        long since = (long)Stamp.GetValue(lane)!;

        // Fifteen seconds pass, for the slot's record and for the lane.
        long silent = Environment.TickCount64 - 15_000;
        lock (typeof(UserEffectsDispatcher).GetField("s_externalStateLock", Static)!.GetValue(null)!)
        {
            object entry = Records[B];
            entry.GetType().GetField("LeftTrigTick")!.SetValue(entry, silent);
            Records[B] = entry;
        }
        Stamp.SetValue(lane, silent);
        Until(() => left() == Off, "the pad gets its triggers back");
        Assert.Equal(at, since);
    }

    /// <summary>No effect goes along when the game has set none, or one that is
    /// over for the passes. The pads of the new slot keep the trigger effect of
    /// their own page, so the new lane has nothing to end.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutAnEffectThatGoesAlong_TheNewLaneEndsNone(bool setEarlier)
    {
        Pad(A, DualSense);
        var left = LeftTriggerOn(B, anotherPc: false);
        On(B).Values.Single().LeftTriggerMode = AdaptiveTriggerMode.Weapon;
        var first = Create(A);
        var second = Create(B);
        string own = left();
        Assert.NotEqual(Off, own);
        var old = WithLane(first, A);
        if (setEarlier)
        {
            // The old lane has forwarded it.
            long at = Environment.TickCount64 - 2000;
            Output(A, at, left: ProgramOf(A));
            Stamp.SetValue(old, at);
            typeof(DualSensePassthroughDispatcher).GetField("_drivingState", Own)!.SetValue(old, true);
        }

        var lane = SwapWithLanes(first, second);
        Assert.Equal(own, left());
        Assert.Equal((false, 0L), (Is(lane, "_drivingState"), (long)Stamp.GetValue(lane)!));
    }

    /// <summary>One DualSense stands on two slots. The first writes it, and the
    /// game of the second has put an effect on it through its own lane. That
    /// game's controller moves to another slot, and the pad goes back to what
    /// the first slot's card says.</summary>
    [Fact]
    public void AnEffectOnAPadOfTwoSlots_EndsWhenItsControllerMovesAway()
    {
        var (pad, file) = LocalPad(A);
        Assign(pad, B, new());
        Pad(C, DualSense);
        Opened(pad);
        DualSensePassthroughDispatcher.ReportSeam = static (path, report) =>
        {
            System.IO.File.WriteAllBytes(path, report);
            return true;
        };
        // The left trigger's block in the pad's last report, if it has one.
        string left() => Report(file) is { Length: > 32 } report && (report[1] & 0x08) != 0 ? Convert.ToHexString(report, 22, 11) : null;
        int[] before = { A, B, C };
        var lane = WithLane(before.Select(slot => Create(slot)).ToArray()[1], B);
        lane.Start();
        lane.Enqueue(0x02, Payload(left: ProgramOf(B)));
        Until(() => left() == Convert.ToHexString(ProgramOf(B)), "the pad has the game's effect");

        Reorder(before, A, C, B);
        Until(() => left() == Off, "the pad has its trigger back");
    }

    // ── What no controller takes along ──

    /// <summary>A new controller starts with nothing of the one that had its
    /// slot before.</summary>
    [Fact]
    public void ANewController_RemovesWhatStoodInItsSlot()
    {
        Pad(A, DualSense, Hour);
        Create(A);
        Output(A, Environment.TickCount64 - 2000, left: Program);
        engine.DestroyVirtualControllerAsync(A);
        Torn();
        Assert.Equal(Program, LeftProgram(A));

        Create(A);
        Assert.Equal(Nothing, Held(A));
    }

    /// <summary>The same for one that moves before its first pass could
    /// remove it.</summary>
    [Fact]
    public void AControllerMovedBeforeItsFirstPass_TakesNothingAlong()
    {
        int[] before = { A, B };
        foreach (int slot in before) Pad(slot, DualSense, Hour);
        Create(A);
        Output(B, Environment.TickCount64 - 2000, left: Program);
        Create(B, start: false);

        Reorder(before, B, A);
        Assert.Equal(Nothing, Held(A));
        Assert.Equal(Nothing, Held(B));
    }

    /// <summary>A, B, C to B, C, A with C on another profile again: B's
    /// controller is destroyed, and what its game set does not pass to the one
    /// that takes B.</summary>
    [Fact]
    public void AControllerWithoutAGame_TakesNothingOfTheOneItReplaces()
    {
        int[] before = { A, B, C };
        foreach (int slot in before) Pad(slot, DualSense, Hour);
        Create(A);
        Create(B);
        Create(C, Other);
        Output(B, Environment.TickCount64 - 2000, left: Program);

        Reorder(before, B, C, A);
        Torn();
        Assert.Equal(Nothing, Held(B));
    }
}
