using NAudio.Dsp;
using PadForge.Common.Input;
using PadForge.Engine.Sound;

namespace PadForge.Tests;

/// <summary>
/// The engine's own filter against NAudio's BiQuadFilter, which filtered the
/// sound of a controller before it. Both follow the Audio EQ Cookbook. Only the
/// shelves of NAudio take the cookbook's slope S where the engine takes a Q.
/// </summary>
public class SoundFilterTests
{
    private const int Rate = 48000;

    /// <summary>Noise and a step, loud and quiet.</summary>
    private static float[] Sound(int frames)
    {
        var random = new Random(271);
        var sound = new float[frames];
        for (int i = 0; i < frames; i++)
            sound[i] = (float)((i < frames / 2 ? 0.6 : 0.01) * (random.NextDouble() * 2 - 1)) + (i % 400 < 200 ? 0.2f : -0.2f);
        return sound;
    }

    /// <summary>The slope of a shelf with that Q. The cookbook has one alpha
    /// for each, and here they are the same.</summary>
    private static float SlopeOf(EqBand b)
    {
        double a = Math.Pow(10, b.GainDb / 40);
        return (float)(1 / ((1 / ((double)b.Q * b.Q) - 2) / (a + 1 / a) + 1));
    }

    private static BiQuadFilter NAudioFilter(EqBand b) => b.Type switch
    {
        EqBandType.LowShelf => BiQuadFilter.LowShelf(Rate, b.FrequencyHz, SlopeOf(b), b.GainDb),
        EqBandType.HighShelf => BiQuadFilter.HighShelf(Rate, b.FrequencyHz, SlopeOf(b), b.GainDb),
        EqBandType.HighPass => BiQuadFilter.HighPassFilter(Rate, b.FrequencyHz, b.Q),
        EqBandType.LowPass => BiQuadFilter.LowPassFilter(Rate, b.FrequencyHz, b.Q),
        EqBandType.Notch => BiQuadFilter.NotchFilter(Rate, b.FrequencyHz, b.Q),
        _ => BiQuadFilter.PeakingEQ(Rate, b.FrequencyHz, b.Q, b.GainDb),
    };

    /// <summary>Sample for sample the same on both channels, from 20 Hz to the
    /// highest frequency a band may have. A shelf's slope is rounded to single
    /// precision on its way into NAudio's filter. At 20 Hz with Q 10 and 24 dB,
    /// where the history in single precision is as wrong by itself, that makes
    /// half a thousandth.</summary>
    [Theory]
    [InlineData(EqBandType.Peaking)]
    [InlineData(EqBandType.LowShelf)]
    [InlineData(EqBandType.HighShelf)]
    [InlineData(EqBandType.HighPass)]
    [InlineData(EqBandType.LowPass)]
    [InlineData(EqBandType.Notch)]
    public void AControllersBandPlaysAsNAudiosFilterDoes(EqBandType type)
    {
        var sound = Sound(1200);
        double most = type is EqBandType.LowShelf or EqBandType.HighShelf ? 0.001 : 0;
        foreach (float hz in new[] { 20f, 31.5f, 105f, 1000f, 7333f, 16000f, EqBand.MaxFrequencyHz(Rate) })
            foreach (float gain in new[] { -24f, -3.5f, 5.5f, 24f })
                foreach (float q in new[] { 0.1f, 0.707f, 1.8f, 10f })
                {
                    var band = new EqBand { Type = type, FrequencyHz = hz, GainDb = gain, Q = q };
                    var chain = new MirrorChain(Rate);
                    chain.Configure(CrossfeedStage.Off, false, EqBandCodec.Encode([band]), 0, false, 100);
                    // A band comes in over 20 ms. Silence takes it there, and its filter has heard nothing yet.
                    chain.Process(new float[2 * Rate / 50], Rate / 50);
                    var heard = new float[sound.Length * 2];
                    for (int i = 0; i < sound.Length; i++) (heard[i * 2], heard[i * 2 + 1]) = (sound[i], -sound[i]);
                    chain.Process(heard, sound.Length);

                    BiQuadFilter left = NAudioFilter(band), right = NAudioFilter(band);
                    for (int i = 0; i < sound.Length; i++)
                    {
                        float l = left.Transform(sound[i]), r = right.Transform(-sound[i]);
                        Assert.True(Math.Abs(l - heard[i * 2]) <= most && Math.Abs(r - heard[i * 2 + 1]) <= most,
                            $"{type} {hz} Hz {gain} dB Q {q}: {heard[i * 2]} for {l} at {i}");
                    }
                }
    }
}
