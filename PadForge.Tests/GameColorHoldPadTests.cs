using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>What a DualSense and a DualShock 4 are sent while they keep a
/// game's color and when they let it go (#629). Most pads here are on another
/// PC, so each report arrives in order. The game's output comes in the way the
/// virtual controller hands it on, dated a little less than a hold ago, so no
/// test waits for a whole one.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameColorHoldPadTests : IDisposable
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    const int Slot = 15;
    const int DualSense = 0x0CE6, DualShock4 = 0x09CC;
    const int Game = 0x112233, Hour = 3600;
    const byte GameRow = 0x3B;

    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
    readonly Action<string, byte, byte[]> sender = RemoteLinkOutputRouter.SendOutput;
    readonly string folder = Path.Combine(Path.GetTempPath(), "PadForge-hold-" + Guid.NewGuid().ToString("N"));

    readonly Dictionary<Guid, DeviceSlotConfig> choices = new();
    readonly List<string> paths = new();
    readonly List<(Guid Pad, byte[] Body)> reports = new();
    readonly GameLightbar light = new();
    UserEffectsDispatcher dispatcher;
    /// <summary>What a pad shows with no game.</summary>
    int player;

    public GameColorHoldPadTests()
    {
        // A sweep an earlier test armed would go off inside this one.
        UserEffectsDispatcher.StopRetryTimersForTest();
        AudioPassthroughService.Shutdown();
        foreach (string name in new[] { "_workerThread", "_btThread" })
            if (typeof(AudioPassthroughService).GetField(name, Static)!.GetValue(null) is Thread t && t.IsAlive)
                Assert.True(t.Join(5000));
        SettingsManager.UserDevices = new();
        SettingsManager.UserSettings = new();
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => choices;
        RemoteLinkOutputRouter.SendOutput = (pad, _, bytes) =>
        {
            if (!OutputEffectCodec.TryDecode(bytes, out var effect) || effect.SonyBody == null) return;
            lock (reports) reports.Add((Guid.Parse(pad), effect.SonyBody));
        };
        GameLightbarCapture.ResetForTest();
        Records.Clear();
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        dispatcher?.Dispose();
        GameProgramWatch.FrontSeam = null;
        GameLightbarCapture.ResetForTest();
        Records.Clear();
        foreach (string path in paths) RemoteLinkOutputRouter.Unregister(path);
        RemoteLinkOutputRouter.SendOutput = sender;
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = configs;
        SettingsManager.UserDevices = devices;
        SettingsManager.UserSettings = settings;
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static IDictionary Records
        => (IDictionary)typeof(UserEffectsDispatcher).GetField("s_externalState", Static)!.GetValue(null);

    /// <summary>A pad on the slot with its own choice, on another PC unless a
    /// file takes its reports.</summary>
    Guid Pad(int model, int keep = GameColorHold.DefaultSeconds, string file = null)
    {
        var id = Guid.NewGuid();
        string path = file ?? "peer://hold-" + id;
        if (file == null)
        {
            RemoteLinkOutputRouter.Register(path, id.ToString(), 0);
            paths.Add(path);
        }
        choices[id] = new DeviceSlotConfig { GameColorHoldSeconds = keep };
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = id, VendorId = 0x054C, ProdId = (ushort)model, IsOnline = true, IsEnabled = true, DevicePath = path,
        });
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = id, MapTo = Slot });
        return id;
    }

    /// <summary>The controller and its dispatcher, whose first pass shows
    /// every pad its player color. The settings the page shows are the first
    /// pad's unless a test names others.</summary>
    void Start(DeviceSlotConfig shown = null)
    {
        GameLightbarCapture.Publish(Slot, light);
        dispatcher = new UserEffectsDispatcher(Slot, shown ?? choices.Values.First(), startTimer: false);
        dispatcher.ApplyOnce();
        var (r, g, b) = PlayerIdentityDefaults.ColorFor(Slot + 1);
        player = r << 16 | g << 8 | b;
        foreach (var pad in choices.Keys.Where(OnAnotherPc))
        {
            Assert.Equal(player, Shown(pad));
            met[pad] = Colors(pad).Count;
        }
    }

    bool OnAnotherPc(Guid pad) => paths.Contains("peer://hold-" + pad);

    /// <summary>One output report of the game, which rumbles and may set the
    /// color and the player lights.</summary>
    void Output(long at, int? color = null, byte? row = null, byte rumble = 0)
    {
        var payload = new byte[47];
        payload[0] = 0x03;
        payload[2] = payload[3] = rumble;
        if (color is int c)
        {
            payload[1] |= 0x04;
            payload[44] = (byte)(c >> 16);
            payload[45] = (byte)(c >> 8);
            payload[46] = (byte)c;
        }
        if (row is byte lights)
        {
            payload[1] |= 0x10;
            payload[43] = lights;
        }
        var frame = light.NoteFrame(at, color != null, row != null);
        if (color != null && light.Capture(payload[44], payload[45], payload[46], at)) GameLightbarCapture.NotifyChanged(Slot);
        UserEffectsDispatcher.NotifyExternalSubsystems(Slot, payload, frame);
    }

    /// <summary>The colors a pad was sent, in order. A DualSense takes one
    /// with its flag alone, a DualShock 4 with every report.</summary>
    List<int> Colors(Guid pad)
    {
        lock (reports)
            return reports.Where(r => r.Pad == pad && (r.Body.Length < 47 || (r.Body[1] & 0x04) != 0))
                .Select(r => Color(r.Body, r.Body.Length < 47 ? 2 : 44)).ToList();
    }

    static int Color(byte[] body, int at) => body[at] << 16 | body[at + 1] << 8 | body[at + 2];

    int Shown(Guid pad) => Colors(pad).LastOrDefault(-1);

    /// <summary>The player lights a DualSense was sent, in order.</summary>
    List<int> Rows(Guid pad)
    {
        lock (reports)
            return reports.Where(r => r.Pad == pad && (r.Body[1] & 0x10) != 0).Select(r => (int)r.Body[43]).ToList();
    }

    /// <summary>What <see cref="When"/> has met of each pad's colors.</summary>
    readonly Dictionary<Guid, int> met = new();

    /// <summary>Waits until a pad is sent a color and says when it had come.
    /// It looks behind the last color a test waited for and not only at the
    /// newest one, which on a slow PC may have taken its place
    /// already.</summary>
    long When(Guid pad, int color)
    {
        int from = met.GetValueOrDefault(pad), at = -1;
        SpinWait.SpinUntil(() => (at = Colors(pad).FindIndex(from, c => c == color)) >= 0, 10_000);
        long now = Environment.TickCount64;
        Assert.True(at >= 0, $"the pad shows {Shown(pad):X6} and not {color:X6}");
        met[pad] = at + 1;
        return now;
    }

    /// <summary>Waits until every pass the output asked for has run. One
    /// dated back is past its grace time at once, so the watcher asks for a
    /// pass beside the output's own. Read in the order they hand on: the
    /// watcher has reported, its look is over, no refresh is left.</summary>
    void NoPassOwed()
        => Assert.True(SpinWait.SpinUntil(() => GameLightbarCapture.NextWatchMs(Environment.TickCount64) > 1000
            && (int)typeof(GameLightbarCapture).GetField("s_watchBusy", Static)!.GetValue(null)! == 0
            && (int)Field("_peripheralRefreshState").GetValue(dispatcher)! == 0, 10_000), "a pass is still owed");

    /// <summary>How many colors a pad was sent once no more come.</summary>
    int Settled(Guid pad)
    {
        int sent;
        do
        {
            sent = Colors(pad).Count;
            Thread.Sleep(200);
        }
        while (Colors(pad).Count != sent);
        return sent;
    }

    [Theory]
    [InlineData(DualSense, GameColorHold.DefaultSeconds)]
    [InlineData(DualShock4, GameColorHold.DefaultSeconds)]
    [InlineData(DualSense, Hour)]
    [InlineData(DualShock4, Hour)]
    public void APadKeepsTheColorForItsTime_ThenShowsItsPlayerColorByItself(int model, int keep)
    {
        var pad = Pad(model, keep);
        Start();
        long wrote = Environment.TickCount64 - (keep - 1) * 1000L;
        Output(wrote, Game);
        When(pad, Game);
        Assert.InRange(When(pad, player) - wrote, keep * 1000L, keep * 1000L + 8000);
    }

    [Fact]
    public void OneSecond_LetsTheColorGoBeforeTheUsualGraceTime()
    {
        var pad = Pad(DualSense, 1);
        Start();
        long wrote = Environment.TickCount64;
        Output(wrote, Game);
        When(pad, Game);
        Assert.InRange(When(pad, player) - wrote, 1000, 9000);
    }

    [Fact]
    public void TwoPads_EachKeepTheColorForTheirOwnTime()
    {
        var soon = Pad(DualSense);
        var late = Pad(DualSense, Hour);
        Start();
        Output(Environment.TickCount64 - 14_000, Game);
        When(soon, Game);
        When(late, Game);
        When(soon, player);
        dispatcher.ApplyOnce();
        Settled(late);
        Assert.Equal(Game, Shown(late));
        Assert.Equal(1, Colors(late).Count(c => c == player));
    }

    /// <summary>A DualSense on this PC gets the game's reports from the
    /// pass-through. PadForge leaves its bar alone until the hold is over, and
    /// then writes it without being asked.</summary>
    [Fact]
    public void APadOnThisPc_IsLeftAloneDuringTheHold_AndGetsItsPlayerColorAtTheEnd()
    {
        string file = Path.Combine(folder, "usb.bin");
        File.WriteAllBytes(file, []);
        Pad(DualSense, file: file);
        Start();
        Assert.Equal(player, Color(Report(file), 45));

        File.WriteAllBytes(file, []);
        long wrote = Environment.TickCount64 - 14_000;
        PaintedBefore(wrote);
        Output(wrote, Game);
        byte[] report = [];
        Assert.True(SpinWait.SpinUntil(() => (report = Report(file)).Length > 2 && (report[2] & 0x04) != 0, 10_000),
            "the end of the hold writes the bar");
        Assert.InRange(Environment.TickCount64 - wrote, 15_000, 23_000);
        Assert.Equal(player, Color(report, 45));
    }

    /// <summary>Dates the first pass's bars back too, or a pass would take the
    /// game's color, dated before them, for one PadForge has painted
    /// over.</summary>
    void PaintedBefore(long at)
    {
        var painted = (ConcurrentDictionary<Guid, (int Rgb, long At)>)Field("_barPainted").GetValue(dispatcher)!;
        Assert.NotEmpty(painted);
        foreach (var (pad, bar) in painted.ToArray()) painted[pad] = (bar.Rgb, at - 1);
    }

    static FieldInfo Field(string name)
        => typeof(UserEffectsDispatcher).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    static byte[] Report(string file)
    {
        while (true)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (IOException) { Thread.Sleep(1); }
        }
    }

    [Fact]
    public void TheGamesPlayerLights_LastAsLongAsItsColor()
    {
        var pad = Pad(DualSense);
        Start();
        int row = Rows(pad)[^1];
        Assert.NotEqual(GameRow, row);
        Output(Environment.TickCount64 - 14_000, Game, GameRow);
        Assert.True(SpinWait.SpinUntil(() => Rows(pad).Contains(GameRow), 10_000), "the pad shows the game's lights");
        When(pad, player);
        Assert.True(SpinWait.SpinUntil(() => Rows(pad)[^1] == row, 10_000), "and its own after the hold");
    }

    [Fact]
    public void AMacrosColorThatEnds_GivesTheGamesColorBackOnce()
    {
        var pad = Pad(DualSense, Hour);
        Start();
        Output(Environment.TickCount64 - 20_000, Game);
        When(pad, Game);

        var macro = choices[pad];
        macro.MacroOverrideR = 0xAA;
        macro.MacroOverrideG = 0xBB;
        macro.MacroOverrideB = 0xCC;
        macro.MacroOverrideHoldMode = MacroLightbarHoldMode.Sticky;
        macro.MacroOverrideExpiresAtUtc = DateTime.MaxValue;
        When(pad, 0xAABBCC);
        macro.ClearMacroOverride();
        When(pad, Game);
        int sent = Settled(pad);
        dispatcher.ApplyOnce();
        dispatcher.ApplyOnce();
        Assert.Equal(sent, Colors(pad).Count);
    }

    [Fact]
    public void APadThatComesBack_GetsTheGamesColorOnce()
    {
        var pad = Pad(DualSense, Hour);
        Start();
        Output(Environment.TickCount64 - 20_000, Game);
        When(pad, Game);
        int sent = Settled(pad);

        var device = SettingsManager.UserDevices.Items[0];
        device.IsOnline = false;
        dispatcher.ApplyOnce();
        device.IsOnline = true;
        dispatcher.ApplyOnce();
        Assert.Equal(sent + 1, Colors(pad).Count);
        Assert.Equal(Game, Shown(pad));
        dispatcher.ApplyOnce();
        Assert.Equal(sent + 1, Colors(pad).Count);
    }

    /// <summary>Neither the game's later rumble nor a longer choice brings a
    /// color back that is over. The game's next color starts another
    /// hold.</summary>
    [Fact]
    public void AColorThatIsOver_ComesBackWithANewOneOnly()
    {
        var pad = Pad(DualSense);
        Start();
        Output(Environment.TickCount64 - 14_000, Game);
        When(pad, Game);
        When(pad, player);

        Output(Environment.TickCount64);
        dispatcher.ApplyOnce();
        choices[pad].GameColorHoldSeconds = Hour;
        dispatcher.ApplyOnce();
        Settled(pad);
        Assert.Equal(player, Shown(pad));

        Output(Environment.TickCount64, Game);
        When(pad, Game);
    }

    /// <summary>A profile makes the time shorter on a pad whose settings the
    /// page does not show. Its pass asks for one per slot, or the pad would
    /// keep the color until something else moved.</summary>
    [Fact]
    public void AShorterTimeFromAProfile_CountsAtTheNextPass()
    {
        var pad = Pad(DualSense, Hour);
        Start(shown: new DeviceSlotConfig());
        Output(Environment.TickCount64 - 20_000, Game);
        When(pad, Game);
        NoPassOwed();
        choices[pad].GameColorHoldSeconds = GameColorHold.DefaultSeconds;
        Settled(pad);
        Assert.Equal(Game, Shown(pad));
        UserEffectsDispatcher.RequestFullRefreshAll();
        When(pad, player);
    }

    // ── The virtual controller goes ──

    /// <summary>Its last pass gives a pad its own lights back, and the game's
    /// last rumble does not come again with it.</summary>
    [Theory]
    [InlineData(DualSense)]
    [InlineData(DualShock4)]
    public void TheControllersEnd_GivesThePadItsOwnLights(int model)
    {
        var pad = Pad(model, Hour);
        Start();
        Output(Environment.TickCount64, Game, GameRow, rumble: 0x60);
        When(pad, Game);
        dispatcher.HandBackGameLights();
        dispatcher.Dispose();
        Assert.Equal(player, Shown(pad));
        Assert.False(Records.Contains(Slot));
        byte[] last;
        lock (reports) last = reports.Last(r => r.Pad == pad).Body;
        if (model == DualSense)
        {
            Assert.NotEqual(GameRow, Rows(pad)[^1]);
            Assert.Equal((0, 0), (last[2], last[3]));
        }
        else Assert.Equal((0, 0), (last[0], last[1]));
    }

    /// <summary>Without a game's light there is nothing to give back, and a
    /// dispatcher another one has replaced, as when controllers trade
    /// places, leaves the game's record to that one.</summary>
    [Fact]
    public void TheControllersEnd_WritesNothingElsewhere()
    {
        var pad = Pad(DualSense, Hour);
        Start();
        Output(Environment.TickCount64, rumble: 0x60);
        int sent;
        lock (reports) sent = reports.Count;
        dispatcher.HandBackGameLights();
        lock (reports) Assert.Equal(sent, reports.Count);
        Assert.True(Records.Contains(Slot));

        var replaced = dispatcher;
        dispatcher = new UserEffectsDispatcher(Slot, choices[pad], startTimer: false);
        dispatcher.ApplyOnce();
        Output(Environment.TickCount64, Game);
        When(pad, Game);
        replaced.HandBackGameLights();
        replaced.Dispose();
        Assert.True(Records.Contains(Slot));
        Assert.Equal(Game, Shown(pad));
    }

    /// <summary>The game's process is what the color waits for: a minute of
    /// silence changes nothing, its end does.</summary>
    [Fact]
    public void UntilTheGameCloses_ThePadShowsItsPlayerColorWhenTheGameEnds()
    {
        var pad = Pad(DualSense, GameColorHold.UntilGameCloses);
        Start();
        using var game = Process.Start(new ProcessStartInfo(PluginLauncherTests.ProbeExe, "sleep 120000")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Assert.NotNull(game);
        try
        {
            GameProgramWatch.FrontSeam = () => (uint)game.Id;
            Output(Environment.TickCount64 - 60_000, Game);
            When(pad, Game);
            dispatcher.ApplyOnce();
            Settled(pad);
            Assert.Equal(Game, Shown(pad));
        }
        finally { game.Kill(); }
        When(pad, player);
    }

    /// <summary>A record kept for output that sets nothing would hold a writer
    /// awake for a game that is not there.</summary>
    [Fact]
    public void OutputThatSetsNothing_LeavesNoRecord()
    {
        UserEffectsDispatcher.NotifyExternalSubsystems(Slot, new byte[47]);
        Assert.False(Records.Contains(Slot));
        Output(Environment.TickCount64);
        Assert.True(Records.Contains(Slot));
    }
}
