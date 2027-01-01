namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// Keeps several channels that were put into fewer within full scale. It goes
/// through a block in pieces of half a millisecond. The loudest sample of a
/// piece, in any channel, says how far all channels are turned down. The gain
/// goes in a straight line from piece to piece and falls one piece early, so a
/// sudden sound finds it down already. It comes back by 1 dB in 20 ms. At the
/// beginning of a block nobody knows what comes, so a sudden sound may be cut
/// off there for a few samples. In return nothing is held back, and the sound is
/// no later (libwebrtc, modules/audio_processing/agc2/limiter.cc and
/// fixed_digital_level_estimator.cc). A sound within full scale goes through
/// bit for bit.
/// </summary>
public sealed class SoundLimiter(int channels)
{
    private const int Piece = RtpOpus.SampleRate / 2000, Sudden = 4;
    /// <summary>What a piece leaves of the level.</summary>
    private const float Decay = 0.9971259f;
    /// <summary>The loudest level that counts, 24 dB over full scale. A program that hands over nonsense is not to silence the sound for
    /// long.</summary>
    private const float Loudest = 16;

    private float _level, _gain = 1;

    /// <param name="samples">Whole frames, one channel after the other.</param>
    public void Process(Span<float> samples)
    {
        float peak = Peak(samples);
        for (bool first = true; !samples.IsEmpty; first = false)
        {
            var piece = samples[..Math.Min(Piece * channels, samples.Length)];
            samples = samples[piece.Length..];
            float next = Peak(samples), loud = Math.Max(peak, next);
            peak = next;
            _level = loud > _level ? loud : loud + (_level - loud) * Decay;
            float from = _gain, to = _gain = _level > 1 ? 1 / _level : 1;
            if (from == 1 && to == 1) continue;
            int frames = piece.Length / channels, way = first && to < from ? Math.Min(Sudden, frames) : frames;
            for (int i = 0; i < frames; i++)
            {
                float gain = i < way ? from + (to - from) * (i + 1) / way : to;
                foreach (ref float sample in piece.Slice(i * channels, channels)) sample = Math.Clamp(sample * gain, -1, 1);
            }
        }
    }

    /// <summary>How loud the first piece of it is.</summary>
    private float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (float sample in samples[..Math.Min(Piece * channels, samples.Length)])
        {
            float loud = Math.Abs(sample);
            if (loud > peak) peak = loud;
        }
        return Math.Min(peak, Loudest);
    }
}
