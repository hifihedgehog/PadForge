using System.Collections.ObjectModel;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The lock order between the lighting palettes and a lighting pass. A pass
/// holds the device lock while it reads the Color Cycle palette, and a palette
/// change's notice starts a pass, which takes the device lock. A palette command
/// that announced its change while it still held the palette lock waited there
/// for the device lock, while a pass holding the device lock waited for the
/// palette lock. Neither could move, and the input loop, which takes the device
/// lock every cycle, stopped behind them. Readers now take the copy each
/// finished change publishes, and writers announce after they let go of the lock.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class LightbarPaletteLockTests
{
    public enum Kind { ColorCycle, InputReactive }

    const string White = "FFFFFF", Red = "FF0000", Green = "00FF00", Blue = "0000FF", Yellow = "FFFF00";
    const string Defaults = Red + " " + Green + " " + Blue + " " + Yellow;

    sealed class Scope : IDisposable
    {
        readonly DeviceCollection devices = SettingsManager.UserDevices;
        readonly SettingsCollection settings = SettingsManager.UserSettings;
        readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
        readonly Func<float> peak = UserEffectsDispatcher.AudioPeakProvider;
        readonly Func<int, Guid> target = UserEffectsDispatcher.TestRumbleTargetGuidProvider;
        readonly Func<int, (byte right, byte left)> rumble = UserEffectsDispatcher.SlotRawRumbleProvider;
        public Scope()
        {
            SettingsManager.UserDevices = new();
            SettingsManager.UserSettings = new();
            UserEffectsDispatcher.SlotPerDeviceConfigsProvider = null;
            UserEffectsDispatcher.AudioPeakProvider = () => 0f;
            UserEffectsDispatcher.SlotRawRumbleProvider = _ => (0, 0);
            UserEffectsDispatcher.TestRumbleTargetGuidProvider = _ => Guid.Empty;
        }
        public void Dispose()
        {
            UserEffectsDispatcher.SlotPerDeviceConfigsProvider = configs;
            UserEffectsDispatcher.AudioPeakProvider = peak;
            UserEffectsDispatcher.TestRumbleTargetGuidProvider = target;
            UserEffectsDispatcher.SlotRawRumbleProvider = rumble;
            SettingsManager.UserDevices = devices;
            SettingsManager.UserSettings = settings;
        }
    }

    static ObservableCollection<LightbarPaletteEntry> Live(DeviceSlotConfig c, Kind k)
        => k == Kind.ColorCycle ? c.LightbarPalette : c.LightbarInputReactivePalette;

    static LightbarPaletteEntry[] Read(DeviceSlotConfig c, Kind k)
        => k == Kind.ColorCycle ? c.SnapshotLightbarPalette() : c.SnapshotLightbarInputReactivePalette();

    static void Replace(DeviceSlotConfig c, Kind k, params LightbarPaletteEntry[] entries)
    {
        if (k == Kind.ColorCycle) c.ReplaceLightbarPalette(entries);
        else c.ReplaceLightbarInputReactivePalette(entries);
    }

    static string Notice(Kind k) => k == Kind.ColorCycle
        ? nameof(DeviceSlotConfig.LightbarPalette)
        : nameof(DeviceSlotConfig.LightbarInputReactivePalette);

    static object Gate(DeviceSlotConfig c, Kind k) => typeof(DeviceSlotConfig)
        .GetField(k == Kind.ColorCycle ? "_lightbarPaletteLock" : "_lightbarInputReactivePaletteLock",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(c)!;

    static System.Windows.Input.ICommand Command(DeviceSlotConfig c, Kind k, string verb) => (k, verb) switch
    {
        (Kind.ColorCycle, "Reset") => c.ResetPaletteCommand,
        (Kind.ColorCycle, "Add") => c.AddPaletteColorCommand,
        (Kind.ColorCycle, _) => c.RemovePaletteColorCommand,
        (_, "Reset") => c.ResetInputReactivePaletteCommand,
        (_, "Add") => c.AddInputReactivePaletteColorCommand,
        _ => c.RemoveInputReactivePaletteColorCommand,
    };

    static LightbarPaletteEntry E(string hex) => new(
        Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..], 16));

    static string Rgb(IEnumerable<LightbarPaletteEntry> palette) => string.Join(" ", palette.Select(e => e.Hex));

    /// <summary>Puts the palette in the state the change starts from, and returns
    /// the change with the palette it leaves.</summary>
    static (Action Change, string After) Prepare(DeviceSlotConfig c, Kind k, string writer)
    {
        switch (writer)
        {
            case "Reset":
                Replace(c, k, E(White));
                return (() => Command(c, k, "Reset").Execute(null), Defaults);
            case "Add":
                Replace(c, k, E(White));
                return (() => Command(c, k, "Add").Execute(null), White + " " + Red);
            case "Remove":
                Replace(c, k, E(White), E(Blue));
                return (() => Command(c, k, "Remove").Execute(Live(c, k)[0]), Blue);
            case "RemoveLast":
                Replace(c, k, E(White));
                return (() => Command(c, k, "Remove").Execute(Live(c, k)[0]), White);
            case "Replace":
                Replace(c, k, E(White));
                return (() => Replace(c, k, E(Green), E(Blue)), Green + " " + Blue);
            default: // "Set": a new list in place of the palette
                Replace(c, k, E(White));
                return (() =>
                {
                    var list = new ObservableCollection<LightbarPaletteEntry> { E(Blue) };
                    if (k == Kind.ColorCycle) c.LightbarPalette = list;
                    else c.LightbarInputReactivePalette = list;
                }, Blue);
        }
    }

    static readonly string[] ChangingWriters = { "Reset", "Add", "Remove", "Replace", "Set" };

    public static IEnumerable<object[]> Changes() =>
        from k in new[] { Kind.ColorCycle, Kind.InputReactive }
        from w in ChangingWriters
        select new object[] { k, w };

    public static IEnumerable<object[]> AllWriters() =>
        Changes().Append(new object[] { Kind.ColorCycle, "RemoveLast" })
                 .Append(new object[] { Kind.InputReactive, "RemoveLast" });

    /// <summary>A lighting pass that holds the device lock reads the palette while
    /// a palette change's own pass waits for that lock. The read must not wait on
    /// the change, and it must see the finished palette. "Set" swapped the list and
    /// announced after the lock before this fix too, so it passes either way.</summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public void APassHoldingTheDeviceLockReadsThePaletteWhileAChangeWaitsForThatLock(Kind kind, string writer)
    {
        using var scope = new Scope();
        var config = new DeviceSlotConfig { LightbarMode = LightbarMode.ColorCycle };
        using var dispatcher = new UserEffectsDispatcher(15, config, startTimer: false);
        var (change, after) = Prepare(config, kind, writer);
        var devices = SettingsManager.UserDevices;
        using var holding = new ManualResetEventSlim();
        using var inPass = new ManualResetEventSlim();
        // Each pass asks for the test-rumble target before it takes the device lock.
        UserEffectsDispatcher.TestRumbleTargetGuidProvider = _ => { inPass.Set(); return Guid.Empty; };

        string seen = null, color = null;
        bool waited = false;
        var pass = new Thread(() =>
        {
            try
            {
                lock (devices.SyncRoot)
                {
                    holding.Set();
                    if (!inPass.Wait(5000)) return;
                    if (kind == Kind.ColorCycle)
                    {
                        // The Color Cycle color, as a pass computes it under the lock.
                        var (r, g, b) = Ds5EffectSynthesizer.ComputeLightbarColorPublic(config, 0f, 0, 0u, 0u, 0f);
                        color = $"{r:X2}{g:X2}{b:X2}";
                    }
                    seen = Rgb(Read(config, kind));
                }
            }
            catch (ThreadInterruptedException) { waited = true; }
        }) { IsBackground = true };
        var writerThread = new Thread(() => { holding.Wait(5000); change(); }) { IsBackground = true };
        pass.Start();
        writerThread.Start();
        if (!pass.Join(3000))
        {
            // Stuck: wake the read so the change can finish and the test can report.
            pass.Interrupt();
            Assert.True(pass.Join(5000));
        }
        Assert.True(writerThread.Join(10000), "the palette change never finished");
        Assert.False(waited, "the read waited on the palette lock while the change's pass waited on the device lock");
        Assert.Equal(after, seen);
        if (kind == Kind.ColorCycle) Assert.Equal(after[..6], color);
    }

    /// <summary>Each change announces itself once, after it lets go of the lock,
    /// and the pass its notice starts reads the finished palette. A refused
    /// removal changes nothing and announces nothing.</summary>
    [Theory]
    [MemberData(nameof(AllWriters))]
    public void AChangeIsAnnouncedOnceWithItsFinishedPaletteAndTheLockFree(Kind kind, string writer)
    {
        var config = new DeviceSlotConfig();
        var (change, after) = Prepare(config, kind, writer);
        var gate = Gate(config, kind);
        var seen = new List<string>();
        bool locked = false;
        config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != Notice(kind)) return;
            seen.Add(Rgb(Read(config, kind)));
            locked |= Monitor.IsEntered(gate);
        };
        change();
        Assert.False(locked, "the change was announced while the palette lock was held");
        Assert.Equal(writer == "RemoveLast" ? Array.Empty<string>() : new[] { after }, seen);
        Assert.Equal(after, Rgb(Read(config, kind)));
    }

    /// <summary>A read takes the published copy and never the palette lock, so
    /// it cannot wait on a writer at all.</summary>
    [Theory]
    [InlineData(Kind.ColorCycle)]
    [InlineData(Kind.InputReactive)]
    public void AReadNeverWaitsOnThePaletteLock(Kind kind)
    {
        var config = new DeviceSlotConfig();
        var gate = Gate(config, kind);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() => { lock (gate) { held.Set(); release.Wait(5000); } }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(5000));
        try
        {
            string seen = null;
            var reader = new Thread(() => seen = Rgb(Read(config, kind))) { IsBackground = true };
            reader.Start();
            Assert.True(reader.Join(2000), "the read waited on the palette lock");
            Assert.Equal(Defaults, seen);
        }
        finally
        {
            release.Set();
            Assert.True(holder.Join(5000));
        }
    }

    [Theory]
    [InlineData(Kind.ColorCycle)]
    [InlineData(Kind.InputReactive)]
    public void ANewConfigReadsItsFourDefaultColors(Kind kind)
        => Assert.Equal(Defaults, Rgb(Read(new DeviceSlotConfig(), kind)));

    [Theory]
    [InlineData(Kind.ColorCycle)]
    [InlineData(Kind.InputReactive)]
    public void AColorEditShowsInTheNextReadWithoutAListChange(Kind kind)
    {
        var config = new DeviceSlotConfig();
        Live(config, kind)[0].G = 0x80;
        Assert.Equal("FF8000 " + Green + " " + Blue + " " + Yellow, Rgb(Read(config, kind)));
    }

    [Theory]
    [InlineData(Kind.ColorCycle)]
    [InlineData(Kind.InputReactive)]
    public void AChangeMadeStraightOnTheListIsReadAndAnnounced(Kind kind)
    {
        var config = new DeviceSlotConfig();
        int notices = 0;
        config.PropertyChanged += (_, e) => { if (e.PropertyName == Notice(kind)) notices++; };
        Live(config, kind).Add(E(White));
        Assert.Equal(1, notices);
        Assert.Equal(Defaults + " " + White, Rgb(Read(config, kind)));
    }

    [Theory]
    [InlineData(Kind.ColorCycle)]
    [InlineData(Kind.InputReactive)]
    public void AListSetInPlaceOfThePaletteIsReadAndFollowed(Kind kind)
    {
        var config = new DeviceSlotConfig();
        var list = new ObservableCollection<LightbarPaletteEntry> { E(Blue) };
        if (kind == Kind.ColorCycle) config.LightbarPalette = list;
        else config.LightbarInputReactivePalette = list;
        Assert.Equal(Blue, Rgb(Read(config, kind)));
        list.Add(E(Green));
        Assert.Equal(Blue + " " + Green, Rgb(Read(config, kind)));
    }
}
