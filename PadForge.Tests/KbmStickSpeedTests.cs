using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Recording;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Recording;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The Speed on a Keyboard + Mouse controller's Mouse Movement and Scroll
/// Wheel cards, from the push of a stick to what the mouse is told, and two
/// devices of one controller that push at once.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class KbmStickSpeedTests
{
    private static readonly MethodInfo Map = typeof(InputManager)
        .GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        .Single(m => m.Name == "MapInputToKbmRaw" && m.GetParameters().Length == 5);

    private static CustomInputState At(int axis)
    {
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        Array.Fill(state.Povs, -1);
        state.Axis[0] = axis;
        return state;
    }

    private static KbmRawState Pass(PadSetting settings, string target, int axis)
        => (KbmRawState)Map.Invoke(null, new object[] { At(axis), settings, StickEngine.Rows(target), "", 0 });

    private static int Sent(KbmRawState raw, string target) => target switch
    {
        "KbmMouseX" => raw.MouseDeltaX,
        "KbmMouseY" => raw.MouseDeltaY,
        "KbmScroll" => raw.ScrollDelta,
        _ => raw.ScrollDeltaH,
    };

    private static PadSetting Speed(string speed) => new() { LeftThumbSensitivity = speed, RightThumbSensitivity = speed };

    public static IEnumerable<object[]> Ways =>
        from target in new[] { "KbmMouseX", "KbmMouseY", "KbmScroll", "KbmScrollH" }
        from axis in new[] { 0, 65535 }
        select new object[] { target, axis };

    /// <summary>A full push at a Speed above 1 goes that many times as fast
    /// as at 1, both ways, up to the highest value the card has.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public void ASpeedAboveOne_RaisesTheTopSpeed(string target, int axis)
    {
        int one = Sent(Pass(Speed("1"), target, axis), target);
        Assert.InRange(Math.Abs(one), 32765, 32768);
        foreach (var (speed, times) in new[] { ("1.5", 1.5), ("2", 2.0), ("5", 5.0), ("9", 5.0) })
            Assert.Equal((int)(one * times), Sent(Pass(Speed(speed), target, axis), target));
    }

    /// <summary>At 1 and below a push is worth what it always was, rounded
    /// the same way.</summary>
    [Fact]
    public void ASpeedOfOneOrLess_SendsWhatItAlwaysDid()
    {
        foreach (string target in new[] { "KbmMouseX", "KbmMouseY", "KbmScroll", "KbmScrollH" })
            for (int axis = 0; axis <= 65535; axis += 4369)
            {
                int one = Sent(Pass(Speed("1"), target, axis), target);
                foreach (string speed in new[] { "0.1", "0.5", "0.9" })
                    Assert.Equal((short)(one * double.Parse(speed, System.Globalization.CultureInfo.InvariantCulture)),
                        Sent(Pass(Speed(speed), target, axis), target));
                Assert.Equal(one, Sent(Pass(Speed("0"), target, axis), target));
            }
    }

    /// <summary>The mouse is told the raised speed as pixels and as
    /// notches.</summary>
    [Fact]
    public void TheControllerSpendsTheRaisedSpeed()
    {
        var raw = Pass(Speed("5"), "KbmMouseX", 65535);
        Assert.InRange(KeyboardMouseVirtualController.MouseStickPixels(raw.MouseDeltaX, 1f), 5999f, 6001f);
        raw = Pass(Speed("5"), "KbmScrollH", 65535);
        Assert.InRange(KeyboardMouseVirtualController.ScrollStickNotches(raw.ScrollDeltaH, 1f), 166.6f, 166.7f);
    }

    /// <summary>Stick Momentum launches a released push at the speed it was
    /// moving the cursor.</summary>
    [Fact]
    public void AFlingStartsAtTheRaisedSpeed()
    {
        float Fling(string speed)
        {
            var settings = Speed(speed);
            settings.SetRawMapping("KbmMouseMomentum", "1");
            // The launch looks a tenth of a second back, so a pass that was
            // held up longer than that starts over.
            for (int tries = 0; tries < 200; tries++)
            {
                Pass(settings, "KbmMouseX", 65535);
                float counts = Pass(settings, "KbmMouseX", 32768).MouseStickCoastX;
                if (counts != 0f) return counts;
            }
            return 0f;
        }
        var delta = (double[])typeof(InputManager).GetField("_currentFrameDelta", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        double was = delta[0];
        try
        {
            delta[0] = 0.001;
            float one = Fling("1");
            Assert.InRange(one, 1.0f, 1.2f);
            Assert.InRange(Fling("5") / one, 4.9f, 5.1f);
        }
        finally
        {
            delta[0] = was;
            Pass(Speed("1"), "KbmMouseX", 32768);   // Momentum off again
        }
    }

    // ── Two devices on one controller ──

    public static IEnumerable<object[]> Compared => new[]
    {
        nameof(KbmRawState.MouseDeltaX), nameof(KbmRawState.MouseDeltaY), nameof(KbmRawState.MouseFlickX),
        nameof(KbmRawState.ScrollDelta), nameof(KbmRawState.ScrollDeltaH),
        nameof(KbmRawState.PreDzMouseDeltaX), nameof(KbmRawState.PreDzMouseDeltaY),
        nameof(KbmRawState.PreDzScrollDelta), nameof(KbmRawState.PreDzScrollDeltaH),
    }.Select(name => new object[] { name });

    private static KbmRawState With(string field, int value)
    {
        var f = typeof(KbmRawState).GetField(field);
        object raw = new KbmRawState();
        f.SetValue(raw, Convert.ChangeType(value, f.FieldType));
        return (KbmRawState)raw;
    }

    private static int Read(string field, KbmRawState raw) => Convert.ToInt32(typeof(KbmRawState).GetField(field).GetValue(raw));

    /// <summary>The farther push of two wins, the lowest value a field can
    /// hold among them.</summary>
    [Theory]
    [MemberData(nameof(Compared))]
    public void TheFartherPushWins_AtTheLowestValueToo(string field)
    {
        int lowest = typeof(KbmRawState).GetField(field).FieldType == typeof(int) ? int.MinValue : short.MinValue;
        foreach (int low in new[] { lowest, (int)short.MinValue })
        {
            Assert.Equal(low, Read(field, KbmRawState.Combine(With(field, low), With(field, 5))));
            Assert.Equal(low, Read(field, KbmRawState.Combine(With(field, 5), With(field, low))));
            Assert.Equal(low, Read(field, KbmRawState.Combine(With(field, low), With(field, low))));
        }
        Assert.Equal(-7, Read(field, KbmRawState.Combine(With(field, -7), With(field, 6))));
        Assert.Equal(7, Read(field, KbmRawState.Combine(With(field, 6), With(field, 7))));
        // Of two that push equally far the first one is taken.
        Assert.Equal(7, Read(field, KbmRawState.Combine(With(field, 7), With(field, -7))));
    }

    /// <summary>One of two sticks of a controller is pushed all the way
    /// left. The pass answers with that push, and the next one with the
    /// stick back at rest.</summary>
    [Fact]
    public void TwoDevicesOnOneController_AFullPushLeftMovesTheMouse()
    {
        var settings = SettingsManager.UserSettings;
        var created = SettingsManager.SlotCreated;
        var sets = SettingsManager.SlotMappingSets;
        try
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = true;
            var devices = Enumerable.Range(0, 2).Select(_ =>
            {
                var setting = new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = 0 };
                setting.SetPadSetting(new PadSetting());
                SettingsManager.UserSettings.Items.Add(setting);
                return setting;
            }).ToArray();
            using var engine = new InputManager();
            engine.SlotControllerTypes[0] = VirtualControllerType.KeyboardMouse;
            var combine = typeof(InputManager).GetMethod("CombineOutputStates", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate<Action>(engine);
            foreach (int axis in new[] { 65535, 0, 32768 })
            {
                devices[0].KbmRawOutputState = Pass(new PadSetting(), "KbmMouseX", axis);
                combine();
                Assert.Equal(devices[0].KbmRawOutputState.MouseDeltaX, engine.CombinedKbmRawStates[0].MouseDeltaX);
                Assert.Equal(devices[0].KbmRawOutputState.PreDzMouseDeltaX, engine.CombinedKbmRawStates[0].PreDzMouseDeltaX);
            }
        }
        finally
        {
            SettingsManager.UserSettings = settings;
            SettingsManager.SlotCreated = created;
            SettingsManager.SlotMappingSets = sets;
        }
    }

    // ── The recording ──

    /// <summary>A recording keeps the mouse's movement and the wheel's turn
    /// in fields of a size. A push beyond it is written at the end of the
    /// field, and what reads the file gets the same number.</summary>
    [Fact]
    public void ARecordingHoldsARaisedSpeedAtTheEndOfItsField()
    {
        using var host = new RecorderTestHost();
        var recorder = new ProblemRecorder(host) { FrozenClock = System.Diagnostics.Stopwatch.GetTimestamp() };
        Assert.True(recorder.Start().Ok);
        var capture = recorder.CaptureForTest;
        var fast = Pass(Speed("5"), "KbmMouseX", 65535);
        var back = Pass(Speed("5"), "KbmMouseX", 0);
        fast.ScrollDelta = back.MouseDeltaX; fast.ScrollDeltaH = fast.MouseDeltaX;
        foreach (var raw in new[] { fast, back, default })
        {
            capture.Advance(0.001);
            capture.OutKbm(0, in raw);
            capture.EndPass();
        }
        string path = recorder.Stop(wait: true).Path;
        var said = RecorderTestKit.Events(path).Where(e => e.Layer == RecordingCodec.LayerOutput)
            .SelectMany(e => e.Payload.Split(' ')).Where(t => t.StartsWith("km", StringComparison.Ordinal) || t.StartsWith("ks", StringComparison.Ordinal));
        Assert.Equal(new[] { "km=32767,0", "ks=-32768,32767", "km=-32768,0", "ks=0,0", "km=0,0" }, said);
    }
}
