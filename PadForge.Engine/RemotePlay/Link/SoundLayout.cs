using Concentus;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// 5.1 and 7.1 sound on its way between two PCs: which channel goes into which
/// stream of an Opus packet with several (RFC 7845 5.1.1, opus_multistream.h).
/// The channels are in Windows' order: front left, front right, center, low,
/// back left, back right, side left, side right. With six of them the last two
/// are the pair around the listener, wherever its speakers stand. Each pair is
/// one stream of two channels: the front first, then the back, then the sides.
/// Center and low come after them with a stream each.
///
/// <para>Each layout has a payload type of its own (<see cref="LinkTerms"/>),
/// and both PCs go by this table. Another order would need another
/// type.</para>
/// </summary>
public sealed class SoundLayout
{
    public static readonly SoundLayout Surround51 = new(4, 2, [0, 1, 4, 5, 2, 3]), Surround71 = new(5, 3, [0, 1, 6, 7, 2, 3, 4, 5]);

    /// <summary>The part of the center and of the speakers around that goes into another channel (ITU-R BS.775-3, annex 4).</summary>
    private const float Part = 0.70710678f;

    private readonly byte[] _mapping;

    private SoundLayout(int streams, int pairs, byte[] mapping) => (Streams, Pairs, _mapping) = (streams, pairs, mapping);

    public int Channels => _mapping.Length;
    /// <summary>The Opus streams in a packet, and how many of them have two channels. Those come first.</summary>
    public int Streams { get; }
    /// <inheritdoc cref="Streams"/>
    public int Pairs { get; }
    /// <summary>For each channel the decoded one it is, as Opus takes it. A new array each time.</summary>
    public byte[] Mapping => [.. _mapping];

    /// <summary>The layout for so many channels, or null for stereo, which needs none.</summary>
    public static SoundLayout Of(int channels) => channels switch { 6 => Surround51, 8 => Surround71, _ => null };

    /// <summary>What a speaker setup of so many channels plays of it: 8, 6 or 2.</summary>
    public static int Fit(int channels) => channels >= 8 ? 8 : channels >= 6 ? 6 : 2;

    public IOpusMultiStreamDecoder NewDecoder() => OpusCodecFactory.CreateMultiStreamDecoder(RtpOpus.SampleRate, Channels, Streams, Pairs, Mapping);

    /// <summary>
    /// Puts sound of 2, 6 or 8 channels onto an output of 2, 6 or 8. Stereo stays
    /// in front. 5.1's pair around the listener plays at the sides of 7.1, and
    /// 7.1's two pairs play as one in 5.1. In stereo the center goes to both
    /// sides, and the low channel is left out. Several loud channels can add up
    /// to more than 1 there.
    /// </summary>
    public static void Fold(ReadOnlySpan<float> from, int channels, Span<float> into, int outputs)
    {
        if (channels == outputs) { from.CopyTo(into); return; }
        for (int at = 0, to = 0; at < from.Length; at += channels, to += outputs)
        {
            ReadOnlySpan<float> s = from.Slice(at, channels);
            Span<float> o = into.Slice(to, outputs);
            o.Clear();
            (o[0], o[1]) = (s[0], s[1]);
            if (channels == 2) continue;
            if (outputs == 2)
            {
                o[0] += Part * (s[2] + s[4]);
                o[1] += Part * (s[2] + s[5]);
                if (channels == 8) (o[0], o[1]) = (o[0] + Part * s[6], o[1] + Part * s[7]);
                continue;
            }
            (o[2], o[3]) = (s[2], s[3]);
            if (outputs == 8) (o[6], o[7]) = (s[4], s[5]);
            else (o[4], o[5]) = (Part * (s[4] + s[6]), Part * (s[5] + s[7]));
        }
    }
}
