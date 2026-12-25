using System.Collections.Concurrent;
using PadForge.Common.Input;
using PadForge.Engine.Data;

namespace PadForge.Tests;

/// <summary>Overall Gain, the motor strengths, the swap and the redirect of
/// Trigger Routing act on the rumble a game sends to a virtual DualSense, as
/// they act on every other rumble. The pass-through lane forwards it to a
/// DualSense on this PC, and the dispatcher's pass writes it to every Sony pad
/// of the slot.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameRumbleGainTests : GameLightRig
{
    const int Slot = 14;
    const byte Right = 200, Left = 100;

    readonly Func<int, Guid, (bool Left, bool Right)> redirect = UserEffectsDispatcher.MainMotorRedirectProvider;

    public GameRumbleGainTests() => UserEffectsDispatcher.MainMotorRedirectProvider = null;

    public override void Dispose()
    {
        base.Dispose();
        DualSensePassthroughDispatcher.ReportSeam = null;
        UserEffectsDispatcher.MainMotorRedirectProvider = redirect;
    }

    /// <summary>Trigger Routing of one pad on Redirect, for the motors it
    /// takes.</summary>
    static void Redirect(Guid pad, bool left, bool right)
        => UserEffectsDispatcher.MainMotorRedirectProvider
            = (slot, device) => slot == Slot && device == pad ? (left, right) : default;

    /// <summary>200 at 80 and at 50 percent is 80, 100 at 50 percent is 50, and
    /// the two change sides.</summary>
    static PadSetting Gains() => new()
    {
        ForceOverall = "50", LeftMotorStrength = "100", RightMotorStrength = "80", ForceSwapMotor = "1",
    };

    static void Set(Guid pad, PadSetting gains)
        => SettingsManager.UserSettings.Items.Single(r => r.InstanceGuid == pad).SetPadSetting(gains);

    static byte[] Rumble(byte flags, byte right = Right, byte left = Left)
    {
        var payload = new byte[47];
        (payload[0], payload[2], payload[3]) = (flags, right, left);
        return payload;
    }

    // ── The lane ──

    /// <summary>What the lane writes to the slot's pads for one frame of the
    /// game, by the pad's path.</summary>
    static ConcurrentDictionary<string, byte[]> Forwarded(byte[] frame, int pads)
    {
        var first = new ConcurrentDictionary<string, byte[]>();
        DualSensePassthroughDispatcher.ReportSeam = (path, report) => { first.TryAdd(path, report); return true; };
        using var lane = new DualSensePassthroughDispatcher(Slot);
        lane.Start();
        lane.Enqueue(0x02, frame);
        Until(() => first.Count == pads, "every pad has the game's frame");
        return first;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADualSenseOnThisPc_GetsAGamesRumbleThroughItsGains(bool bluetooth)
    {
        var (pad, _) = LocalPad(Slot, bluetooth: bluetooth);
        Set(pad, Gains());
        string path = Opened(pad);
        byte[] frame = Rumble(0x03);
        byte[] report = Forwarded(frame, 1)[path];
        int at = bluetooth ? 3 : 1;
        Assert.Equal((0x03, 50, 80), (report[at], report[at + 2], report[at + 3]));
        // The game's own frame stays as it was, for the merge and for the slot's other pads.
        Assert.Equal((Right, Left), (frame[2], frame[3]));
        if (!bluetooth) return;
        var stamped = (byte[])report.Clone();
        PlayStationEffectWriter.StampSonyBtOutputCrc(stamped);
        Assert.Equal(stamped, report);
    }

    [Fact]
    public void EachPadOfASlotHasItsOwnGains()
    {
        var (weak, _) = LocalPad(Slot);
        var (full, _) = LocalPad(Slot);
        Set(weak, Gains());
        Set(full, new PadSetting());
        string weakPath = Opened(weak), fullPath = Opened(full);
        var reports = Forwarded(Rumble(0x03), 2);
        Assert.Equal((50, 80), (reports[weakPath][3], reports[weakPath][4]));
        Assert.Equal((Right, Left), (reports[fullPath][3], reports[fullPath][4]));
    }

    [Fact]
    public void AnOverallGainOfZero_IsSilent()
    {
        var (pad, _) = LocalPad(Slot);
        Set(pad, new PadSetting { ForceOverall = "0" });
        string path = Opened(pad);
        byte[] report = Forwarded(Rumble(0x03), 1)[path];
        Assert.Equal((0x03, 0, 0), (report[1], report[3], report[4]));
    }

    /// <summary>Redirect moves a main motor's strength to a trigger, so that
    /// motor is silent. The other motor and the slot's other pads rumble
    /// on.</summary>
    [Theory]
    [InlineData(true, false, 50, 0)]
    [InlineData(false, true, 0, 80)]
    [InlineData(true, true, 0, 0)]
    public void ARedirect_SilencesTheMotorsItTakes(bool left, bool right, int rightByte, int leftByte)
    {
        var (routed, _) = LocalPad(Slot);
        var (plain, _) = LocalPad(Slot);
        Set(routed, Gains());
        Set(plain, new PadSetting());
        Redirect(routed, left, right);
        string routedPath = Opened(routed), plainPath = Opened(plain);
        var reports = Forwarded(Rumble(0x03), 2);
        Assert.Equal((0x03, rightByte, leftByte), (reports[routedPath][1], reports[routedPath][3], reports[routedPath][4]));
        Assert.Equal((Right, Left), (reports[plainPath][3], reports[plainPath][4]));
    }

    /// <summary>A frame goes out byte for byte at the settings a pad starts
    /// with, and so does one whose motors the game has not flagged.</summary>
    [Theory]
    [InlineData(0x03, false)]
    [InlineData(0x0C, true)]
    public void TheFrameStaysAsTheGameWroteIt(byte flags, bool gains)
    {
        var (pad, _) = LocalPad(Slot);
        Set(pad, gains ? Gains() : new PadSetting());
        string path = Opened(pad);
        byte[] frame = Rumble(flags);
        Assert.Equal(frame, Forwarded(frame, 1)[path][1..]);
    }

    // ── The pass ──

    void Play(UserEffectsDispatcher dispatcher)
    {
        Enter(Slot, Light(Slot), Environment.TickCount64, Rumble(0x03));
        dispatcher.ApplyOnce();
    }

    /// <summary>The pass writes the same pads 30 times a second while the game
    /// rumbles them, so it has to say what the lane says.</summary>
    [Theory]
    [InlineData(DualSense, true, 50, 80)]
    [InlineData(DualSense, false, Right, Left)]
    [InlineData(DualShock4, true, 50, 80)]
    [InlineData(DualShock4, false, Right, Left)]
    public void ThePassWritesAGamesRumbleThroughThePadsGains(int model, bool gains, int right, int left)
    {
        var (pad, file) = LocalPad(Slot, model);
        Set(pad, gains ? Gains() : new PadSetting());
        var dispatcher = Start(Slot);
        Play(dispatcher);
        byte[] report = Report(file);
        int at = model == DualSense ? 3 : 4;
        Assert.Equal((right, left), (report[at], report[at + 1]));
        Assert.NotEqual(0, report[1] & 0x01);
    }

    [Theory]
    [InlineData(DualSense)]
    [InlineData(DualShock4)]
    public void ThePassSilencesAMotorTheRedirectTakes(int model)
    {
        var (pad, file) = LocalPad(Slot, model);
        Set(pad, new PadSetting());
        Redirect(pad, left: true, right: false);
        var dispatcher = Start(Slot);
        Play(dispatcher);
        byte[] report = Report(file);
        int at = model == DualSense ? 3 : 4;
        Assert.Equal((Right, 0), (report[at], report[at + 1]));
    }

    [Fact]
    public void ADualSenseOnAnotherPc_GetsItThroughItsGainsToo()
    {
        var pad = Pad(Slot, DualSense);
        Set(pad, Gains());
        var dispatcher = Start(Slot);
        Play(dispatcher);
        byte[] body = Bodies(pad)[^1];
        Assert.Equal((0x03, 50, 80), (body[0] & 0x03, body[2], body[3]));
    }
}
