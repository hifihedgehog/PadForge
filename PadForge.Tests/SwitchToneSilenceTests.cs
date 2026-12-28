using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Haptics;

namespace PadForge.Tests;

/// <summary>
/// After the last sample of a sound its sink writes a report every 10 ms for
/// 300 ms more, at amplitude 0. A Switch Pro Controller or a Joy-Con has to
/// get the stop group there. It got a loud tone at 654 Hz.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class SwitchToneSilenceTests : IDisposable
{
    static readonly Type Service = typeof(HapticToneService);
    static readonly Type SinkType = Service.GetNestedType("Sink", BindingFlags.NonPublic)!;
    static readonly Type FamilyType = Service.GetNestedType("Family", BindingFlags.NonPublic)!;
    readonly Func<IntPtr, byte[], bool> writer = HapticToneService.OutputReportWriter;
    readonly List<byte[]> reports = new();

    public SwitchToneSilenceTests()
        => HapticToneService.OutputReportWriter = (_, report) => { reports.Add((byte[])report.Clone()); return true; };

    public void Dispose() => HapticToneService.OutputReportWriter = writer;

    static void Set(object sink, string name, object value) => SinkType.GetField(name)!.SetValue(sink, value);

    static void Dispatch(object sink, float hz, float amp)
        => Service.GetMethod("DispatchToneFrame", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [sink, hz, amp, true, false, false, 0L]);

    [Theory]
    [InlineData("Pro")]
    [InlineData("JoyConL")]
    [InlineData("JoyConR")]
    public void TheTicksAfterASound_CarryTheStopGroup(string family)
    {
        object sink = Activator.CreateInstance(SinkType, true)!;
        Set(sink, "Family", Enum.Parse(FamilyType, family));
        Set(sink, "Handle", new IntPtr(1));
        Set(sink, "OutLen", 64);
        Dispatch(sink, 440f, .5f);
        Dispatch(sink, 0f, 0f);

        // The tone goes to the halves the pad has, and the stop to both.
        const string Stop = "00014040";
        string tone = Convert.ToHexString(HapticToneEncoder.EncodeJoyConRumble(440f, .5f));
        Assert.NotEqual(Stop, tone);
        string sound = (family == "JoyConR" ? Stop : tone) + (family == "JoyConL" ? Stop : tone);
        Assert.Equal(new[] { sound, Stop + Stop }, reports.Select(report => Convert.ToHexString(report, 2, 8)));
    }
}
