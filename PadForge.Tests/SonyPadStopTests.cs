using System.Collections.Concurrent;
using System.IO;
using PadForge.Common.Input;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A DualSense and a DualShock 4 hold the last rumble they were sent, and the
/// slot's dispatcher is what sends it. When the slot goes, or the pad leaves
/// it, or the engine stops, the pad gets one report that stops its motors,
/// unless another slot goes on writing it. A pad that plays on another PC gets
/// it from its own PC, once the link between the two is gone. A DualSense holds
/// the effects on its triggers the same way, and the same report ends them.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class SonyPadStopTests : GameLightRig
{
    const int First = 14, Second = 15;

    readonly Func<string, byte[], bool> route = PlayStationEffectWriter.RouteReportSeam;
    readonly Func<string, bool> connected = RemoteLinkOutputRouter.IsPeerConnected;
    /// <summary>The other PCs that have a link to this one.</summary>
    readonly ConcurrentDictionary<string, byte> links = new();
    bool rumbles = true;

    public SonyPadStopTests()
    {
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = (_, _) => rumbles ? ((byte)200, (byte)100) : ((byte)0, (byte)0);
        // A DualShock 4 on USB takes its sound's route beside a report.
        PlayStationEffectWriter.RouteReportSeam = static (_, _) => true;
        RemoteLinkOutputRouter.IsPeerConnected = links.ContainsKey;
    }

    public override void Dispose()
    {
        UserEffectsDispatcher.ResumeAudioRoutes();
        base.Dispose();
        PlayStationEffectWriter.RouteReportSeam = route;
        RemoteLinkOutputRouter.IsPeerConnected = connected;
        DualSensePassthroughDispatcher.ReportSeam = null;
    }

    public enum Where { AnotherPc, Usb, Bluetooth }

    /// <summary>What a report says to a pad's motors, and a DualShock 4's color
    /// with it. A report that leaves the motors alone says nothing.</summary>
    sealed record Word(bool Motors, int Right, int Left, int? Bar);

    static readonly Word Shaking = new(true, 200, 100, null), Stopped = new(true, 0, 0, null);

    sealed record Pads(Guid Id, int Model, Where At, Func<List<byte[]>> Reports)
    {
        public Word Last => Said(Reports().Last());

        public Word Said(byte[] report)
        {
            // Where the flags are, and the motors and the color behind them. A
            // DualShock 4 on another PC takes a report from its motors on.
            var (flags, motors, bar) = (Model, At) switch
            {
                (DualSense, Where.AnotherPc) => (0, 2, 44),
                (DualSense, Where.Usb) => (1, 3, 45),
                (DualSense, _) => (3, 5, 47),
                (_, Where.AnotherPc) => (-1, 0, 2),
                (_, Where.Usb) => (1, 4, 6),
                _ => (3, 6, 8),
            };
            bool sets = flags < 0 || (report[flags] & (Model == DualSense ? 0x03 : 0x01)) != 0
                || (Model == DualSense && (report[flags + 38] & 0x04) != 0);
            bool colors = Model != DualSense && (flags < 0 || (report[flags] & 0x02) != 0);
            return new(sets, sets ? report[motors] : 0, sets ? report[motors + 1] : 0, colors ? Color(report, bar) : null);
        }

        public bool Is(Word word) => Last with { Bar = null } == word;

        /// <summary>Whether the last report turns the trigger effects of a
        /// DualSense on this PC off.</summary>
        public bool TriggersOff()
        {
            byte[] report = Reports().Last();
            int flags = At == Where.Usb ? 1 : 3;
            return (report[flags] & 0x0C) == 0x0C && report[flags + 10] == 0 && report[flags + 21] == 0;
        }
    }

    /// <summary>A pad on a slot and what it was sent: every report when it is
    /// on another PC, the last one on this.</summary>
    Pads Add(int slot, int model, Where where)
    {
        if (where == Where.AnotherPc)
        {
            var far = Pad(slot, model);
            return new(far, model, where, () => Bodies(far));
        }
        var (pad, file) = LocalPad(slot, model, bluetooth: where == Where.Bluetooth);
        return new(pad, model, where, () => Report(file) is { Length: > 0 } report ? [report] : []);
    }

    public static TheoryData<int, Where> EveryPad => new()
    {
        { DualSense, Where.AnotherPc }, { DualSense, Where.Usb }, { DualSense, Where.Bluetooth },
        { DualShock4, Where.AnotherPc }, { DualShock4, Where.Usb }, { DualShock4, Where.Bluetooth },
    };

    [Theory, MemberData(nameof(EveryPad))]
    public void APadThatShakes_StopsWhenItsSlotGoes(int model, Where where)
    {
        var pad = Add(First, model, where);
        var dispatcher = Start(First);
        Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last);
        byte[] before = pad.Reports().Last();

        dispatcher.Dispose();
        Until(() => pad.Is(Stopped), "the pad stops");
        // The stop is framed as the reports before it were, and leaves the
        // color alone or repeats it.
        byte[] stop = pad.Reports().Last();
        Assert.Equal(before.Length, stop.Length);
        if (where != Where.AnotherPc) Assert.Equal(before[0], stop[0]);
        // A DualSense numbers its Bluetooth reports in the second byte.
        if (where == Where.Bluetooth) Assert.Equal(before[2], stop[2]);
        if (where == Where.Bluetooth && model == DualShock4) Assert.Equal(before[1], stop[1]);
        Assert.True(pad.Last.Bar is null || pad.Last.Bar == pad.Said(before).Bar, "the stop changes the color");
        if (model == DualSense) Assert.Equal(0, stop[where switch { Where.AnotherPc => 1, Where.Usb => 2, _ => 4 }]);
    }

    /// <summary>PadForge stops, or Remote Link is turned off, while a pad on
    /// another PC shakes. That PC would go on with the last report for 15
    /// seconds, so the pad's stop goes out before the link does, three times,
    /// and no report of the game follows it.</summary>
    [Theory]
    [InlineData(DualSense)]
    [InlineData(DualShock4)]
    public void APadOnAnotherPc_StopsBeforeTheLinkEnds(int model)
    {
        var pad = Add(First, model, Where.AnotherPc);
        using var dispatcher = Start(First);
        Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last);
        var service = new PadForge.Services.InputService(new MainViewModel());
        typeof(PadForge.Services.InputService).GetMethod("StopRemoteLink",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(service, null);
        var reports = pad.Reports();
        Assert.True(reports.Count > 3, reports.Count + " reports");
        Assert.All(reports[^3..], report => Assert.Equal(Stopped, pad.Said(report) with { Bar = null }));
        Assert.Equal(Shaking, pad.Said(reports[^4]) with { Bar = null });
    }

    /// <summary>A slot's rows go before its controller does when the user
    /// deletes it.</summary>
    [Fact]
    public void APadWhoseRowIsGoneAlready_StopsWhenItsSlotGoes()
    {
        var pad = Add(First, DualSense, Where.Usb);
        var dispatcher = Start(First);
        Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last);
        Unassign(pad.Id, First);
        dispatcher.Dispose();
        Until(() => pad.Is(Stopped), "the pad stops");
    }

    /// <summary>The user takes one of two pads off a slot. The other one goes
    /// on.</summary>
    [Theory, MemberData(nameof(EveryPad))]
    public void APadThatLeavesItsSlot_Stops(int model, Where where)
    {
        var leaves = Add(First, model, where);
        var stays = Add(First, DualSense, Where.AnotherPc);
        var dispatcher = Start(First);
        Assert.True(leaves.Is(Shaking), "the pad shakes: " + leaves.Last);

        Unassign(leaves.Id, First);
        dispatcher.ApplyOnce();
        Until(() => leaves.Is(Stopped), "the pad stops");
        Assert.All(stays.Reports(), report => Assert.True(stays.Said(report).Right == 200, "the other pad was stopped"));
    }

    /// <summary>A game's frame goes to one DualSense of the slot after the
    /// other. The user takes the second one off meanwhile, and the pass that
    /// finds it gone stops it before its own frame lands.</summary>
    [Theory]
    [InlineData(Where.Usb)]
    [InlineData(Where.Bluetooth)]
    public void APadThatLeavesBeforeAGamesFrameReachesIt_Stops(Where where)
    {
        var stays = Add(First, DualSense, Where.Usb);
        var leaves = Add(First, DualSense, where);
        string one = Opened(stays.Id), two = Opened(leaves.Id);
        var dispatcher = Start(First);
        bool gone = false, stopped = false;
        var sent = new ConcurrentQueue<(string Path, byte[] Report)>();
        DualSensePassthroughDispatcher.ReportSeam = (path, report) =>
        {
            File.WriteAllBytes(path, report);
            if (!gone)
            {
                gone = true;
                Unassign(leaves.Id, First);
                dispatcher.ApplyOnce();
                stopped = leaves.Is(Stopped);
            }
            sent.Enqueue((path, report));
            return true;
        };

        using var lane = new DualSensePassthroughDispatcher(First);
        lane.Start();
        lane.Enqueue(0x02, Payload(rumble: 150));
        Until(() => sent.Any(s => s.Path == two), "the frame reaches the second pad");
        Assert.True(stopped, "the pass stopped the pad before");
        // The lane takes the next frame when it is done with this one.
        lane.Enqueue(0x02, Payload(color: Game));
        Until(() => sent.Any(s => s.Path == one && (s.Report[2] & 0x04) != 0), "the next frame reaches the first pad");

        Assert.True(leaves.Is(Stopped), "the pad shakes on: " + leaves.Last);
        // The pad that stays got the game's two frames and no stop.
        Assert.Equal(2, sent.Count(s => s.Path == one));
    }

    /// <summary>The pad is on a second slot too, whose game rumbles.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APadAnotherSlotGoesOnWriting_IsNotStopped(bool slotGoes)
    {
        var pad = Add(First, DualSense, Where.AnotherPc);
        Assign(pad.Id, Second, new());
        var first = Start(First);
        Start(Second);
        Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last);
        int sent = pad.Reports().Count;

        if (slotGoes) first.Dispose();
        else
        {
            Unassign(pad.Id, First);
            first.ApplyOnce();
        }
        Until(() => pad.Reports().Count > sent, "the second slot writes the pad");
        Settled(pad);
        Assert.All(pad.Reports(), report => Assert.True(pad.Said(report).Right == 200, "the pad was stopped in between"));
    }

    /// <summary>A pad that is quiet already gets nothing more.</summary>
    [Fact]
    public void APadThatHasStopped_GetsNoReportWhenItsSlotGoes()
    {
        var pad = Add(First, DualSense, Where.AnotherPc);
        var dispatcher = Start(First);
        rumbles = false;
        dispatcher.ApplyOnce();
        Assert.True(pad.Is(Stopped), "the rumble has ended: " + pad.Last);
        int sent = pad.Reports().Count;
        dispatcher.Dispose();
        Settled(pad);
        Assert.Equal(sent, pad.Reports().Count);
    }

    /// <summary>The engine stops, or the program ends in an error. Nothing
    /// runs later that could stop a pad of this PC, so each one is stopped
    /// before the call returns.</summary>
    [Fact]
    public void WhenTheEngineStops_EveryPadIsStoppedAtOnce()
    {
        var pads = new[]
        {
            Add(First, DualSense, Where.Usb), Add(First, DualShock4, Where.Usb), Add(Second, DualShock4, Where.Bluetooth),
        };
        Start(First);
        Start(Second);
        Assert.All(pads, pad => Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last));
        UserEffectsDispatcher.ReleaseAudioRoutes();
        Assert.All(pads, pad => Assert.True(pad.Is(Stopped), $"{pad.Model:X4} {pad.At}: {pad.Last}"));
    }

    /// <summary>The links to other PCs close before the engine stops, and the
    /// PC a pad is on stops it then. An error leaves the links up, so the stop
    /// still gets there.</summary>
    [Fact]
    public void WhenTheProgramEndsInAnError_APadOnAnotherPcIsStoppedToo()
    {
        var pad = Add(First, DualSense, Where.AnotherPc);
        Start(First);
        Assert.True(pad.Is(Shaking), "the pad shakes: " + pad.Last);
        UserEffectsDispatcher.ReleaseAudioRoutes();
        Assert.True(pad.Is(Stopped), "the pad shakes on: " + pad.Last);
    }

    // ── A trigger effect ──

    /// <summary>The first byte of the left trigger's block in the last report
    /// that speaks of it. Zero is no effect.</summary>
    static int? LeftEffect(Pads pad)
    {
        int flags = pad.At switch { Where.AnotherPc => 0, Where.Usb => 1, _ => 3 };
        return pad.Reports().LastOrDefault(report => (report[flags] & 0x08) != 0)?[flags + 21];
    }

    public enum Gone { Slot, Pad, Engine }

    public static TheoryData<Where, Gone> EveryLeave
    {
        get
        {
            var data = new TheoryData<Where, Gone>();
            foreach (var where in Enum.GetValues<Where>())
                foreach (var gone in Enum.GetValues<Gone>())
                    data.Add(where, gone);
            return data;
        }
    }

    /// <summary>The card gives the left trigger an effect, and the pad does not
    /// shake. The report that ends the effect leaves the motors alone. A card
    /// that changes after the engine's stop says nothing to the pad.</summary>
    [Theory, MemberData(nameof(EveryLeave))]
    public void ACardsTriggerEffect_EndsWhenThePadIsLetGo(Where where, Gone gone)
    {
        rumbles = false;
        var pad = Add(First, DualSense, where);
        var card = On(First)[pad.Id];
        card.LeftTriggerMode = AdaptiveTriggerMode.Weapon;
        var dispatcher = Start(First);
        Assert.Equal(0x02, LeftEffect(pad));

        if (gone == Gone.Slot) dispatcher.Dispose();
        else if (gone == Gone.Pad)
        {
            Unassign(pad.Id, First);
            dispatcher.ApplyOnce();
        }
        else UserEffectsDispatcher.ReleaseAudioRoutes();
        Until(() => LeftEffect(pad) == 0, "the effect ends");
        Assert.False(pad.Last.Motors, "the report speaks of the motors");
        if (gone != Gone.Engine) return;
        card.LeftTriggerMode = AdaptiveTriggerMode.Feedback;
        dispatcher.ApplyOnce();
        Assert.True(LeftEffect(pad) is null or 0, "an effect is back on");
    }

    /// <summary>A game's effect reaches the pad through the pass-through lane,
    /// and no pass of the slot knows of it. When the user deletes the slot its
    /// rows go before its controller does, so the lane has no pad any more to
    /// hand the triggers back to.</summary>
    [Theory]
    [InlineData(Where.Usb, false)]
    [InlineData(Where.Usb, true)]
    [InlineData(Where.Bluetooth, false)]
    [InlineData(Where.Bluetooth, true)]
    public void AGamesTriggerEffect_EndsWhenThePadIsLetGo(Where where, bool slotGoes)
    {
        rumbles = false;
        var pad = Add(First, DualSense, where);
        var dispatcher = Start(First);
        using var lane = Play(pad);
        Unassign(pad.Id, First);
        if (slotGoes)
        {
            lane.Dispose();
            dispatcher.Dispose();
        }
        else dispatcher.ApplyOnce();
        Until(() => LeftEffect(pad) == 0, "the effect ends");
    }

    /// <summary>The program ends in an error, and its message stands on the
    /// screen while the game plays on. The game's effect is off before the call
    /// returns, and no frame of the game reaches the pad after it. An engine
    /// that starts again forwards them.</summary>
    [Theory]
    [InlineData(Where.Usb)]
    [InlineData(Where.Bluetooth)]
    public void AGamesTriggerEffect_EndsWhenTheProgramEndsInAnError(Where where)
    {
        rumbles = false;
        var pad = Add(First, DualSense, where);
        Start(First);
        using var lane = Play(pad);
        UserEffectsDispatcher.ReleaseAudioRoutes();
        Assert.Equal(0, LeftEffect(pad));

        // The worker takes the second frame once it is done with the first.
        foreach (byte mode in new byte[] { 0x21, 0x25 })
        {
            lane.Enqueue(0x02, Payload(left: [mode, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
            Until(() => !(bool)typeof(DualSensePassthroughDispatcher).GetField("_hasLatest", Own)!.GetValue(lane)!, "the worker takes the frame");
        }
        Assert.Equal(0, LeftEffect(pad));

        UserEffectsDispatcher.ResumeAudioRoutes();
        lane.Enqueue(0x02, Payload(left: Program));
        Until(() => LeftEffect(pad) == Program[0], "the pad has the game's effect again");
    }

    /// <summary>The error comes while a frame of the game is on its way to the
    /// pad. What that frame turned on is off once it has landed.</summary>
    [Fact]
    public void AGamesFrameOnItsWay_LeavesNoEffectOnWhenTheProgramEndsInAnError()
    {
        rumbles = false;
        var pad = Add(First, DualSense, Where.Usb);
        Start(First);
        using var lane = Play(pad);
        int landed = 0;
        DualSensePassthroughDispatcher.ReportSeam = (path, report) =>
        {
            UserEffectsDispatcher.ReleaseAudioRoutes();
            File.WriteAllBytes(path, report);
            Interlocked.Increment(ref landed);
            return true;
        };
        lane.Enqueue(0x02, Payload(left: [0x25, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
        Until(() => Volatile.Read(ref landed) == 1, "the frame lands");
        Until(() => LeftEffect(pad) == 0, "the effect is off");
    }

    /// <summary>A second slot has the pad as well, with an effect on its card.
    /// It writes the pad once the first slot is gone, and wrote nothing for as
    /// long as that one did.</summary>
    [Fact]
    public void AGamesTriggerEffect_GivesWayToTheCardOfTheSlotThatStays()
    {
        rumbles = false;
        var pad = Add(First, DualSense, Where.Usb);
        Assign(pad.Id, Second, new() { LeftTriggerMode = AdaptiveTriggerMode.Weapon });
        var dispatcher = Start(First);
        Start(Second);
        using var lane = Play(pad);
        Unassign(pad.Id, First);
        lane.Dispose();
        dispatcher.Dispose();
        Until(() => LeftEffect(pad) == 0x02, "the card's effect is on");
    }

    /// <summary>A game that puts an effect on the left trigger of a
    /// pad.</summary>
    static DualSensePassthroughDispatcher Play(Pads pad)
    {
        Opened(pad.Id);
        DualSensePassthroughDispatcher.ReportSeam = static (path, report) =>
        {
            File.WriteAllBytes(path, report);
            return true;
        };
        var lane = new DualSensePassthroughDispatcher(First);
        lane.Start();
        lane.Enqueue(0x02, Payload(left: Program));
        Until(() => LeftEffect(pad) == Program[0], "the pad has the game's effect");
        return lane;
    }

    // ── A pad of this PC that plays on another one ──

    /// <summary>What ends the other PC's hold on the pad: the link goes, it
    /// goes while a frame of the game is on its way to the pad, this PC shares
    /// the pad no more, or this PC's engine stops.</summary>
    public enum End { LinkGoes, LinkGoesUnderAFrame, NotShared, EngineStops }

    public static TheoryData<int, Where, End> EveryEnd
    {
        get
        {
            var data = new TheoryData<int, Where, End>();
            foreach (int model in new[] { DualSense, DualShock4 })
                foreach (var where in new[] { Where.Usb, Where.Bluetooth })
                    foreach (var end in Enum.GetValues<End>())
                        data.Add(model, where, end);
            return data;
        }
    }

    /// <summary>The game rumbles, and a DualSense has its trigger effect. The
    /// other PC closes PadForge, crashes or loses its network, so nothing from
    /// there ends either.</summary>
    [Theory, MemberData(nameof(EveryEnd))]
    public void APadThatPlaysOnAnotherPc_StopsWhenThatPcsHoldEnds(int model, Where where, End end)
    {
        links["a"] = 0;
        var pad = Lent(model, where);
        Relay(pad, "a", linkGoes: end == End.LinkGoesUnderAFrame);
        if (end == End.LinkGoes) Leave("a");
        else if (end == End.NotShared)
        {
            RemoteLinkOutputRouter.ReleaseDevice(PathOf(pad));
            UserEffectsDispatcher.NoteDeviceUnshared(pad.Id);
        }
        else if (end == End.EngineStops)
        {
            UserEffectsDispatcher.ReleaseAudioRoutes();
            Assert.True(pad.Reports().Count > 0, "the call returned before the pad was stopped");
        }

        Until(() => pad.Reports().Count > 0, "the pad gets a report");
        Assert.True(pad.Is(Stopped), "the pad shakes on: " + pad.Last);
        Assert.Null(pad.Last.Bar);
        if (model == DualSense) Assert.True(pad.TriggersOff(), "the triggers keep the game's effect");
    }

    /// <summary>One of two linked PCs goes. The pad that plays on the other one
    /// goes on, also with a rumble that has not changed for longer than the
    /// lease of three seconds, and a pad whose game ended its rumble before gets
    /// nothing.</summary>
    [Fact]
    public void WhenAnotherPcGoes_OnlyThePadsItLeftShakingAreStopped()
    {
        links["a"] = links["b"] = 0;
        Pads left = Lent(DualSense, Where.Usb), quiet = Lent(DualSense, Where.Usb), quiet4 = Lent(DualShock4, Where.Usb),
            stays = Lent(DualSense, Where.Usb), stays4 = Lent(DualShock4, Where.Usb);
        foreach (var pad in new[] { left, quiet, quiet4 }) Relay(pad, "b");
        foreach (var pad in new[] { stays, stays4 })
        {
            Relay(pad, "a");
            RemoteLinkOutputRouter.ReleaseDevice(PathOf(pad));
        }
        foreach (var pad in new[] { quiet, quiet4 }) Relay(pad, "b", on: false);

        links.TryRemove("b", out _);
        RemoteLinkOutputRouter.ReleasePeer("b");
        UserEffectsDispatcher.LetGoOfPeerMarks();
        Assert.True(left.Reports().Count > 0 && left.Is(Stopped), "the pad is not stopped");
        Assert.All(new[] { quiet, quiet4, stays, stays4 }, pad => Assert.Empty(pad.Reports()));
    }

    /// <summary>A slot of this PC has the pad as well. Its frames leave quiet
    /// motors alone, so it has to say once more what they do.</summary>
    [Theory]
    [InlineData(DualSense, Where.Usb)]
    [InlineData(DualSense, Where.Bluetooth)]
    [InlineData(DualShock4, Where.Usb)]
    [InlineData(DualShock4, Where.Bluetooth)]
    public void APadASlotOfThisPcDrives_GoesBackToThatSlot(int model, Where where)
    {
        rumbles = false;
        links["a"] = 0;
        var pad = Add(First, model, where);
        Start(First).ApplyOnce();
        Assert.False(pad.Last.Motors, "the slot's frames leave the motors alone");
        Relay(pad, "a");
        Leave("a");
        Until(() => pad.Is(Stopped), "the slot stops the motors");
        if (model == DualSense) Assert.True(pad.TriggersOff(), "the triggers keep the game's effect");
        else Assert.Equal(Player(First), pad.Last.Bar);
    }

    /// <summary>A pad of this PC that no slot here has.</summary>
    Pads Lent(int model, Where where)
    {
        var pad = Add(First, model, where);
        Unassign(pad.Id, First);
        return pad;
    }

    static string PathOf(Pads pad) => SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == pad.Id).DevicePath;

    /// <summary>A frame of a game on another PC, applied the way
    /// <c>InputService.ApplyRemoteOutput</c> does it, where SDL writes the pad
    /// between the two calls: a rumble and a DualSense's trigger effect, or the
    /// end of both.</summary>
    void Relay(Pads pad, string peer, bool on = true, bool linkGoes = false)
    {
        string path = PathOf(pad);
        byte motors = on ? (byte)150 : (byte)0;
        byte[] body = pad.Model != DualSense ? [motors, motors, .. new byte[26]]
            : on ? Payload(rumble: motors, left: Program) : Payload(left: new byte[11]);
        Assert.True(RemoteLinkOutputRouter.ClaimOutput(path, peer));
        if (linkGoes) Leave(peer);
        UserEffectsDispatcher.NotePeerEffectBody(pad.Id, path, (ushort)pad.Model, body, peer);
        UserEffectsDispatcher.NotePeerFrameApplied(pad.Id, path, (ushort)pad.Model, body, peer);
    }

    /// <summary>The last session with another PC has dropped.</summary>
    void Leave(string peer)
    {
        links.TryRemove(peer, out _);
        RemoteLinkOutputRouter.ReleasePeer(peer);
        UserEffectsDispatcher.NotePeerDropped(peer);
    }

    /// <summary>Waits until a pad has had no report for a while.</summary>
    static void Settled(Pads pad)
    {
        int sent;
        do
        {
            sent = pad.Reports().Count;
            Thread.Sleep(200);
        }
        while (pad.Reports().Count != sent);
    }
}
