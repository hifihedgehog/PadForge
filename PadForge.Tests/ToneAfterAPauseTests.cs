using PadForge.Common.Input;
using PadForge.Engine.Haptics;

namespace PadForge.Tests;

/// <summary>
/// A pad that plays sounds as tones gets one pitch and one loudness every
/// 10 ms, measured over the last 83 ms. A pause is not measured, so the first
/// ticks of a sound were measured together with the end of the sound before it.
/// </summary>
public sealed class ToneAfterAPauseTests
{
    const int Rate = 8000, TickSamples = 80; // HapticToneService.ReduceRate and SamplesPerTick
    readonly HapticToneReducer reducer = new(Rate);
    readonly float[] samples = new float[TickSamples];
    long clock;

    static Func<long, double> Tone(double hz, double level) => at => level * Math.Sin(2 * Math.PI * hz * at / Rate);
    static double Silence(long at) => 0;

    (float Hz, float Amp) Tick(Func<long, double> sound)
    {
        for (int i = 0; i < TickSamples; i++) samples[i] = (float)sound(clock++);
        return HapticToneService.ReduceTick(reducer, samples);
    }

    List<(float Hz, float Amp)> Play(int ticks, Func<long, double> sound)
    {
        var played = new List<(float Hz, float Amp)>();
        for (int n = 0; n < ticks; n++) played.Add(Tick(sound));
        return played;
    }

    [Fact]
    public void ASoundAfterAPause_StartsWithItsOwnPitch()
    {
        Play(30, Tone(880, .8));
        Play(30, Silence);
        Assert.All(Play(8, Tone(220, .8)), tick => Assert.InRange(tick.Hz, 213f, 227f));
    }

    [Fact]
    public void AQuietSoundAfterALoudOne_StartsWithItsOwnLoudness()
    {
        Play(30, Tone(220, .8));
        Play(30, Silence);
        Assert.All(Play(4, Tone(220, .1)), tick => Assert.InRange(tick.Amp, .08f, .12f));
    }

    /// <summary>A gap inside one sound, a silent tick or 3 ms of zeros inside
    /// a tick, leaves its tone as it is.</summary>
    [Theory]
    [InlineData(60f)]
    [InlineData(100f)]
    [InlineData(220f)]
    [InlineData(880f)]
    public void AShortGap_KeepsTheTone(float hz)
    {
        var tone = Tone(hz, .8);
        Play(20, tone);
        Assert.Equal((0f, 0f), Tick(Silence));
        var after = Play(12, tone);
        long gap = clock + 20;
        after.AddRange(Play(12, at => at >= gap && at < gap + 24 ? 0 : tone(at)));
        Assert.All(after, tick => Assert.InRange(tick.Hz, hz * .95f, hz * 1.05f));
    }

    /// <summary>One period in 10 ms is too short to show its pitch. A run of
    /// such pulses still has one, the first of them aside.</summary>
    [Fact]
    public void ARunOfShortPulses_KeepsItsPitch()
    {
        var pitches = new List<float>();
        for (int n = 0; n < 8; n++)
        {
            pitches.Add(Tick(Tone(100, .8)).Hz);
            Tick(Silence);
        }
        Assert.All(pitches.Skip(1), hz => Assert.InRange(hz, 97f, 103f));
    }
}
