using System.Collections.Concurrent;
using System.IO;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>One DualSense on two virtual controllers, with the game on the
/// second. The first one's dispatcher writes the pad, and the lane of the
/// second forwards the game's reports to it. The game's light stays for the
/// time chosen on the second one's page (#629).</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameLightSharedPadTests : GameLightRig
{
    const int Writes = 14, Played = 15;

    sealed record Shared(Guid Pad, string File, UserEffectsDispatcher Writer, UserEffectsDispatcher Other)
    {
        /// <summary>The color and the player lights the last report sets, each
        /// null when it leaves them alone.</summary>
        public (int? Bar, byte? Row) Shown
        {
            get
            {
                byte[] report = Report(File);
                if (report.Length < 48) return (null, null);
                return ((report[2] & 0x04) != 0 ? Color(report, 45) : null, (report[2] & 0x10) != 0 ? report[44] : null);
            }
        }

        /// <summary>One pass of the slot that writes the pad, and what it set.</summary>
        public (int? Bar, byte? Row) Pass()
        {
            System.IO.File.WriteAllBytes(File, []);
            Writer.ApplyOnce();
            Assert.NotEmpty(Report(File));
            return Shown;
        }
    }

    Shared Share(int keep, Action<DeviceSlotConfig> writes = null)
    {
        var (pad, file) = LocalPad(Writes);
        writes?.Invoke(On(Writes)[pad]);
        Assign(pad, Played, new DeviceSlotConfig { GameColorHoldSeconds = keep });
        var shared = new Shared(pad, file, Start(Writes), Start(Played));
        Assert.True(shared.Shown is { Bar: not null, Row: not null }, "the first pass shows the pad its player color and lights");
        return shared;
    }

    /// <summary>The game's output is dated ten seconds back. The watcher has
    /// to see its lights before they end, and its first look may come late on a
    /// busy PC.</summary>
    [Fact]
    public void WhenTheGamesTimeIsOver_ThePadGetsItsOwnLightsBack()
    {
        var pad = Share(GameColorHold.DefaultSeconds);
        var own = pad.Shown;
        File.WriteAllBytes(pad.File, []);
        long wrote = Environment.TickCount64 - 10_000;
        Output(Played, wrote, Game, GameRow);
        Until(() => pad.Shown.Bar == own.Bar, "the pad gets its player color back");
        Assert.InRange(Environment.TickCount64 - wrote, GameLightbarCapture.LapseMs, GameLightbarCapture.LapseMs + 8000);
        Assert.Equal(own, pad.Shown);
    }

    /// <summary>A rumble or any other pass of the first slot leaves the
    /// lights to the game on the second.</summary>
    [Fact]
    public void DuringTheGamesTime_NoPassTakesThePadsLights()
    {
        var pad = Share(Hour);
        long wrote = Environment.TickCount64 - 2000;
        PaintedBefore(pad.Writer, wrote);
        Output(Played, wrote, Game, GameRow);
        NoPassOwed(pad.Writer, pad.Other);
        // The first pass after the game's player lights writes them once more.
        pad.Pass();
        Assert.Equal((null, null), pad.Pass());
    }

    /// <summary>The first slot shows the pad a color of its own. The game's
    /// stays for the usual fifteen seconds then, whatever the second slot's
    /// page says, and the color comes back by itself.</summary>
    [Fact]
    public void AColorOfTheUsersOwn_ReturnsAfterTheUsualTime()
    {
        var pad = Share(Hour, cfg =>
        {
            cfg.LightbarMode = LightbarMode.Static;
            (cfg.LightbarRed, cfg.LightbarGreen, cfg.LightbarBlue) = (0x44, 0x55, 0x66);
        });
        Assert.Equal(0x445566, pad.Shown.Bar);
        long wrote = Environment.TickCount64 - 10_000;
        using var lane = new DualSensePassthroughDispatcher(Played);
        lane.SkipShutdownRelease();
        typeof(DualSensePassthroughDispatcher).GetField("_drivingState", Own)!.SetValue(lane, true);
        typeof(DualSensePassthroughDispatcher).GetField("_lightbarDrivenTicks", Own)!.SetValue(lane, wrote);

        Output(Played, wrote, Game);
        NoPassOwed(pad.Writer, pad.Other);
        Assert.Null(pad.Pass().Bar);
        Until(() => pad.Shown.Bar == 0x445566, "the pad gets the user's color back");
        Assert.InRange(Environment.TickCount64 - wrote, GameLightbarCapture.LapseMs, GameLightbarCapture.LapseMs + 8000);
    }

    /// <summary>Both virtual controllers have a game. When a macro's color has
    /// covered the bar and ended, the lights that come back are those of the
    /// game that wrote last, which is what the pad showed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OfTwoGames_TheLastOnesLightsComeBack(bool secondWroteLast)
    {
        var pad = Share(Hour, cfg => cfg.GameColorHoldSeconds = Hour);
        long now = Environment.TickCount64;
        Output(Writes, now - (secondWroteLast ? 9000 : 5000), 0x445566, 0x24);
        Output(Played, now - (secondWroteLast ? 5000 : 9000), Game, GameRow);
        NoPassOwed(pad.Writer, pad.Other);

        var painted = (ConcurrentDictionary<Guid, (int Rgb, long At)>)Field("_barPainted").GetValue(pad.Writer)!;
        painted[pad.Pad] = (-1, Environment.TickCount64);
        ((Dictionary<Guid, bool>)Field("_prevPadForgeWantsPips").GetValue(pad.Writer)!)[pad.Pad] = true;
        (int?, byte?) last = secondWroteLast ? (Game, GameRow) : (0x445566, (byte)0x24);
        Assert.Equal(last, pad.Pass());
    }
}
