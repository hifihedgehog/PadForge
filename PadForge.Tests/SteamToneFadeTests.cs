using System.Reflection;
using PadForge.Common.Input;

namespace PadForge.Tests;

/// <summary>
/// The square wave of a 2015 Steam Controller and a Steam Deck has a pitch and
/// no loudness. A sound that fades out leaves its last pitch at amplitude 0
/// until its stream ends, up to 300 ms later, and the pads held it at full
/// strength for that long.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class SteamToneFadeTests : IDisposable
{
    static readonly Type Service = typeof(HapticToneService);
    static readonly Type SinkType = Service.GetNestedType("Sink", BindingFlags.NonPublic)!;
    static readonly Type FamilyType = Service.GetNestedType("Family", BindingFlags.NonPublic)!;
    readonly Func<IntPtr, byte[], int, bool> writer = HapticToneService.FeatureReportWriter;
    readonly List<string> sent = new();

    public SteamToneFadeTests()
        => HapticToneService.FeatureReportWriter = (_, report, _) =>
        {
            // The report ID, 0x8F, the length, the side, two periods and the
            // number of repeats. A stop is a pulse repeated zero times.
            sent.Add($"{report[1]:X2} {(report[3] == 0 ? "right" : "left")} {(report[8] == 0 && report[9] == 0 ? "stops" : "plays")}");
            return true;
        };

    public void Dispose() => HapticToneService.FeatureReportWriter = writer;

    static void Set(object sink, string name, object value) => SinkType.GetField(name)!.SetValue(sink, value);

    static object Pad(string family)
    {
        object sink = Activator.CreateInstance(SinkType, true)!;
        Set(sink, "Family", Enum.Parse(FamilyType, family));
        Set(sink, "Handle", new IntPtr(1));
        return sink;
    }

    /// <summary>One tick of a stream that runs, with the last write
    /// <paramref name="sinceLast"/> ms ago. Returns what the tick
    /// wrote.</summary>
    string[] Tick(object sink, float amp, int sinceLast)
    {
        sent.Clear();
        Set(sink, "SteamLastBurstMs", Environment.TickCount64 - sinceLast);
        Service.GetMethod("DispatchToneFrame", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [sink, 440f, amp, true, false, false, 0L]);
        return sent.ToArray();
    }

    static readonly string[] Plays = ["8F right plays", "8F left plays"], Stops = ["8F right stops", "8F left stops"];

    [Theory]
    [InlineData("Steam")]
    [InlineData("SteamDeck")]
    public void ASoundThatHasFadedOut_IsStopped_AndTheSameNotePlaysAgain(string family)
    {
        object sink = Pad(family);
        Assert.Equal(Plays, Tick(sink, .5f, 1000));
        Assert.Empty(Tick(sink, .03f, 1000)); // still heard, and the square holds
        Assert.Equal(Stops, Tick(sink, 0f, 1000));
        Assert.Empty(Tick(sink, 0f, 1000));
        Assert.Equal(Plays, Tick(sink, .5f, 1000));
    }

    /// <summary>Each write is a control transfer, and the pads take one pair in
    /// 40 ms. A loudness that flickers around the limit adds no more.</summary>
    [Theory]
    [InlineData("Steam")]
    [InlineData("SteamDeck")]
    public void AStop_AndTheToneAfterIt_KeepTheFortyMilliseconds(string family)
    {
        object sink = Pad(family);
        Assert.Equal(Plays, Tick(sink, .5f, 1000));
        Assert.Empty(Tick(sink, 0f, -5000));
        Assert.Equal(Stops, Tick(sink, 0f, 40));
        Assert.Empty(Tick(sink, .5f, -5000));
        Assert.Equal(Plays, Tick(sink, .5f, 40));
    }
}
