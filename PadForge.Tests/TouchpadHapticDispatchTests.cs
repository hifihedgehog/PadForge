using System.Collections;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Haptics;

namespace PadForge.Tests;

/// <summary>
/// #622: queued touchpad ticks and clicks through the sink's dispatcher,
/// read as the exact reports it writes. The Steam Controller 2026 plays its
/// own effects under its trackpads, with the side as an index, beside
/// whatever its grips play (TritonGripLaneTests). A click skips the 40 ms
/// tick cap and holds the next tick back.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class TouchpadHapticDispatchTests : IDisposable
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    static readonly Type Service = typeof(HapticToneService);
    static readonly Type SinkType = Service.GetNestedType("Sink", BindingFlags.NonPublic)!;
    static readonly Type FamilyType = Service.GetNestedType("Family", BindingFlags.NonPublic)!;
    readonly object gate = Service.GetField("_lock", Static)!.GetValue(null)!;
    readonly IList sinks = (IList)Service.GetField("_sinks", Static)!.GetValue(null)!;
    readonly Func<IntPtr, byte[], int, bool> featureWriter = HapticToneService.FeatureReportWriter;
    readonly List<object> owned = new();
    readonly List<byte[]> outputs = new();
    readonly List<byte[]> features = new();
    readonly long now = Environment.TickCount64;

    public TouchpadHapticDispatchTests()
    {
        Assert.Empty(sinks);
        Assert.Null(Service.GetField("_reconcileTimer", Static)!.GetValue(null));
        HapticToneService.OutputReportWriter = (_, bytes) => { outputs.Add((byte[])bytes.Clone()); return true; };
        HapticToneService.FeatureReportWriter = (_, bytes, count) => { features.Add(bytes.Take(count).ToArray()); return true; };
    }

    object Create(string family)
    {
        var sink = Activator.CreateInstance(SinkType, true)!;
        Set(sink, "DeviceGuid", Guid.NewGuid());
        Set(sink, "Family", Enum.Parse(FamilyType, family));
        Set(sink, "Handle", new IntPtr(1));
        Set(sink, "Running", true);
        Set(sink, "OutLen", 64);
        lock (gate) sinks.Add(sink);
        owned.Add(sink);
        return sink;
    }
    static void Set(object sink, string name, object value) => SinkType.GetField(name)!.SetValue(sink, value);
    static T Get<T>(object sink, string name) => (T)SinkType.GetField(name)!.GetValue(sink)!;
    static Guid Id(object sink) => Get<Guid>(sink, "DeviceGuid");
    static void Dispatch(object sink, long at) => Service.GetMethod("DispatchQueuedPulse", Static)!.Invoke(null, [sink, at]);

    [Fact]
    public void Steam2026_PlaysItsOwnClick_OnThePadThatClicked()
    {
        var sink = Create("Steam2026");
        HapticToneService.QueueTouchpadClick(Id(sink), 0, 1f);
        Dispatch(sink, now);
        var left = Assert.Single(outputs);
        Assert.Equal(64, left.Length);
        Assert.Equal(new byte[] { 0x82, 0x00, 0x02, 0x06 }, left.Take(4));
        Assert.All(left.Skip(4), b => Assert.Equal(0, b));

        outputs.Clear();
        HapticToneService.QueueTouchpadClick(Id(sink), 1, .5f);
        Dispatch(sink, now + 100);
        Assert.Equal(new byte[] { 0x82, 0x01, 0x02, 0x00 }, Assert.Single(outputs).Take(4));
    }

    [Fact]
    public void Steam2026_PlaysItsOwnTick_OneReportPerPad()
    {
        var sink = Create("Steam2026");
        HapticToneService.QueueTouchpadPulse(Id(sink), 0, .5f);
        HapticToneService.QueueTouchpadPulse(Id(sink), 1, 1f);
        Dispatch(sink, now);
        Assert.Equal(2, outputs.Count);
        Assert.Equal(new byte[] { 0x82, 0x00, 0x01, unchecked((byte)(sbyte)-4) }, outputs[0].Take(4));
        Assert.Equal(new byte[] { 0x82, 0x01, 0x01, 0x02 }, outputs[1].Take(4));
    }

    [Fact]
    public void Click_SkipsTheTickCap_AndHoldsTheNextTickBack()
    {
        var sink = Create("Steam2026");
        Set(sink, "PulseLastSendMs", now); // a tick just went out
        HapticToneService.QueueTouchpadClick(Id(sink), 0, 1f);
        HapticToneService.QueueTouchpadPulse(Id(sink), 0, 1f);
        Dispatch(sink, now + 5);

        // The click goes inside the cap, and the tick waits behind it.
        Assert.Equal(0x02, Assert.Single(outputs)[2]);
        Assert.Equal(1, Get<int>(sink, "PulsePendingSides"));
        Assert.Equal(now + 5, Get<long>(sink, "PulseLastSendMs"));

        outputs.Clear();
        Dispatch(sink, now + 44); // 39 ms after the click
        Assert.Empty(outputs);
        Dispatch(sink, now + 45); // 40 ms after the click
        Assert.Equal(new byte[] { 0x82, 0x00, 0x01, 0x02 }, Assert.Single(outputs).Take(4));
        Assert.Equal(0, Get<int>(sink, "PulsePendingSides"));
    }

    [Fact]
    public void TicksThatWaitTogether_KeepEachSidesLoudest()
    {
        var sink = Create("Steam2026");
        foreach (float amplitude in new[] { .4f, .8f, .1f }) HapticToneService.QueueTouchpadPulse(Id(sink), 0, amplitude);
        HapticToneService.QueueTouchpadPulse(Id(sink), 1, .2f);
        Dispatch(sink, now);
        Assert.Equal(new[] { Tick(0, .8f), Tick(1, .2f) }, outputs.Select(b => Convert.ToHexString(b, 0, 4)));
    }

    [Fact]
    public void ATickInsideTheCap_WaitsWhole_AndTakesALouderOneWithIt()
    {
        var sink = Create("Steam2026");
        Set(sink, "PulseLastSendMs", now);
        HapticToneService.QueueTouchpadPulse(Id(sink), 0, .8f);
        HapticToneService.QueueTouchpadPulse(Id(sink), 1, .2f);
        Dispatch(sink, now + 10);
        Assert.Empty(outputs);
        Assert.Equal(3, Get<int>(sink, "PulsePendingSides"));

        HapticToneService.QueueTouchpadPulse(Id(sink), 0, .1f);
        HapticToneService.QueueTouchpadPulse(Id(sink), 1, .5f);
        Dispatch(sink, now + 40);
        Assert.Equal(new[] { Tick(0, .8f), Tick(1, .5f) }, outputs.Select(b => Convert.ToHexString(b, 0, 4)));
    }

    static string Tick(byte side, float amplitude) => Convert.ToHexString(
        [0x82, side, 1, (byte)(sbyte)HapticToneEncoder.TritonGainDb(amplitude, HapticToneEncoder.TritonTickCeilingDb)!.Value]);

    [Fact]
    public void SteamDeck_Click_IsItsTickPulse_AtTheClickIntensity()
    {
        var sink = Create("SteamDeck");
        HapticToneService.QueueTouchpadClick(Id(sink), 0, 1f);
        Dispatch(sink, now);

        Assert.Empty(outputs);
        var report = Assert.Single(features);
        Assert.Equal(65, report.Length);
        Assert.Equal(0x00, report[0]);
        Assert.Equal(0x8F, report[1]);
        Assert.Equal(0x07, report[2]);
        Assert.Equal(0x01, report[3]);          // left pad
        Assert.Equal(1200 & 0xFF, report[4]);   // 1200 µs on, full intensity
        Assert.Equal(1200 >> 8, report[5]);
    }

    [Fact]
    public void RemoteSink_ClickBlip_IsNotCutShortByTheClosingZero()
    {
        var sink = Create("Steam");
        Set(sink, "Handle", IntPtr.Zero);
        Set(sink, "Remote", true);
        Set(sink, "HidPath", "peer://touchpad-dispatch-test/controlled");

        // The click ships its blip, and the zero that closes it waits for
        // the next dispatch instead of following it in the same one.
        HapticToneService.QueueTouchpadClick(Id(sink), 0, 1f);
        Dispatch(sink, now);
        Assert.True(Get<bool>(sink, "PulseRemoteZeroPending"));

        Dispatch(sink, now + 15);
        Assert.False(Get<bool>(sink, "PulseRemoteZeroPending"));
    }

    public void Dispose()
    {
        lock (gate)
            foreach (var sink in owned) sinks.Remove(sink);
        foreach (var sink in owned) Set(sink, "Handle", IntPtr.Zero);
        HapticToneService.OutputReportWriter = null;
        HapticToneService.FeatureReportWriter = featureWriter;
    }
}
