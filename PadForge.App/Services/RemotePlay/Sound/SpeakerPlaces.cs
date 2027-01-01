using System.Numerics;
using System.Runtime.InteropServices;
using NAudio.Dmo;
using NAudio.Wave;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Sound
{
    /// <summary>
    /// 48 kHz float with more than two channels, and where each of them is
    /// heard: WAVEFORMATEXTENSIBLE, whose mask has a bit for each speaker.
    /// NAudio's own makes the mask from the number of channels, and its eight
    /// have no side speakers.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 2)]
    internal sealed class SpeakerFormat : WaveFormat
    {
        private readonly short _validBits = 32;
        private readonly int _mask;
        private readonly Guid _kind = AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT;

        internal SpeakerFormat(int channels, int mask) : base(RtpOpus.SampleRate, 32, channels)
        {
            (waveFormatTag, extraSize, _mask) = (WaveFormatEncoding.Extensible, 22, mask);
        }

        /// <summary>The mask of any format, or 0 for one that has none.</summary>
        internal static int MaskOf(WaveFormat format)
        {
            if (format.Encoding != WaveFormatEncoding.Extensible || format.ExtraSize < 22) return 0;
            nint bytes = MarshalToPtr(format);
            try { return Marshal.ReadInt32(bytes, 20); }
            finally { Marshal.FreeHGlobal(bytes); }
        }
    }

    /// <summary>
    /// What a Windows output with more than two channels becomes on its way to
    /// a viewer: 5.1, or 7.1 when it has side speakers and others behind them.
    /// Windows orders channels by their bits in the output's mask, so 5.1 is
    /// front left, front right, center, low and the last pair, and it makes no
    /// difference whether that pair is called back (0x3F) or side (0x60F).
    /// Speakers that the two do not have go in with their neighbors, as FFmpeg
    /// does it (libswresample/rematrix.c). So nothing that is played is
    /// missing.
    ///
    /// <para>A window here that plays another PC's sound goes the other way.
    /// Each channel is heard from its own speaker. Without a center speaker both
    /// front ones play that channel, and without any behind the listener they
    /// play those too, each 3 dB down. Windows would turn everything down for
    /// that.</para>
    /// </summary>
    internal sealed class SpeakerPlaces
    {
        private const int Quad = 0x33, Back51 = 0x3F, Side71 = 0x63F, Back = 0x30, BackCenter = 0x100, Side = 0x600;
        private const float Part = 0.70710677f;

        /// <summary>For each bit of a mask the places it goes to, in the order of
        /// Windows, and how much of it: the eight of 7.1 by their own number.
        /// The two beside the center belong to the front ones, and those at the
        /// ceiling to the ones below them.</summary>
        private static readonly (int[] Into, float Share)[] s_bits =
        [
            ([0], 1), ([1], 1), ([2], 1), ([3], 1), ([4], 1), ([5], 1),
            ([0], 1), ([1], 1),                                       // left and right of the center
            ([4, 5], Part),                                           // back center
            ([6], 1), ([7], 1),
            ([0, 1, 4, 5], Part / 2),                                 // the middle of the ceiling
            ([0], Part), ([0, 1], Part / 2), ([1], Part),             // the ceiling's front
            ([4], Part), ([4, 5], Part / 2), ([5], Part),             // and its back
        ];

        /// <summary>For each of the eight places the bits of the speakers that
        /// play it, and how much of it. The first ones that the output has
        /// do.</summary>
        private static readonly (int[] Bits, float Share)[][] s_speakers =
        [
            [([0], 1)], [([1], 1)], [([2], 1), ([0, 1], Part)], [([3], 1)],
            [([4], 1), ([8], Part), ([9], 1), ([0], Part)], [([5], 1), ([8], Part), ([10], 1), ([1], Part)],
            [([9], 1)], [([10], 1)],
        ];

        private readonly (int From, int Into, float Share)[] _heard, _played;
        /// <summary>For both ways, or null when nothing is added up, because
        /// each channel has a place of its own.</summary>
        private readonly SoundLimiter _hears, _plays;

        /// <summary>6 or 8.</summary>
        internal int Channels { get; }

        /// <summary>The output's own channels, and their mask.</summary>
        internal (int Channels, int Mask) Output { get; }

        /// <summary>48 kHz in the output's own channels.</summary>
        internal SpeakerFormat Format => new(Output.Channels, Output.Mask);

        /// <summary>The output's channels are those of 5.1 or of 7.1 in their
        /// order.</summary>
        internal bool AreTheSame => _hears == null;

        private SpeakerPlaces(int channels, int mask)
        {
            Output = (channels, mask);
            Channels = (mask & Side) != 0 && (mask & (Back | BackCenter)) != 0 ? 8 : 6;
            var parts = new List<(int, int, float)>();
            int from = 0;
            for (uint bits = (uint)mask; bits != 0 && from < channels; bits &= bits - 1, from++)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                if (bit >= s_bits.Length) break;
                foreach (int place in s_bits[bit].Into) parts.Add((from, Channels == 6 && place >= 6 ? place - 2 : place, s_bits[bit].Share));
            }
            _heard = [.. parts];
            if (channels == Channels && parts.TrueForAll(p => p.Item1 == p.Item2 && p.Item3 == 1)) return;

            // The channel of the speaker with that bit, counted from 0.
            int At(int bit) => BitOperations.PopCount((uint)mask & (1u << bit) - 1);
            bool Has(int bit) => (mask >> bit & 1) != 0 && At(bit) < channels;
            parts.Clear();
            for (int place = 0; place < Channels; place++)
                foreach (var (bits, share) in s_speakers[place])
                {
                    if (!Array.TrueForAll(bits, Has)) continue;
                    foreach (int bit in bits) parts.Add((place, At(bit), share));
                    break;
                }
            _played = [.. parts];
            (_hears, _plays) = (new SoundLimiter(Channels), new SoundLimiter(channels));
        }

        /// <summary>The places of an output's channels, or null for one that
        /// gets stereo: it has two channels or one, or so many that nobody knows
        /// where they are heard.</summary>
        internal static SpeakerPlaces Of(int channels, int mask)
        {
            if (mask == 0) mask = channels switch { 4 => Quad, 6 => Back51, 8 => Side71, _ => 0 };
            return channels > RtpOpus.Channels && mask != 0 ? new(channels, mask) : null;
        }

        internal static SpeakerPlaces Of(WaveFormat format) => Of(format.Channels, SpeakerFormat.MaskOf(format));

        /// <summary>What the output plays, for somebody else.</summary>
        /// <param name="from">In its own channels.</param>
        /// <param name="into">As many frames of <see cref="Channels"/>.</param>
        internal void Hear(ReadOnlySpan<float> from, Span<float> into) => Put(from, Output.Channels, into, Channels, _heard, _hears);

        /// <summary>A sound for the output.</summary>
        /// <param name="from">In <see cref="Channels"/>.</param>
        /// <param name="into">As many frames in the output's own
        /// channels.</param>
        internal void Play(ReadOnlySpan<float> from, Span<float> into) => Put(from, Channels, into, Output.Channels, _played, _plays);

        private static void Put(ReadOnlySpan<float> from, int channels, Span<float> into, int outputs, (int From, int Into, float Share)[] parts, SoundLimiter limiter)
        {
            if (limiter == null)
            {
                from.CopyTo(into);
                return;
            }
            into.Clear();
            foreach (var (input, output, share) in parts)
                for (int f = input, t = output; f < from.Length; f += channels, t += outputs) into[t] += from[f] * share;
            limiter.Process(into);
        }
    }

    /// <summary>
    /// A sound in another number of channels than it came in. The sum may be
    /// louder than full scale, so a limiter follows. Stereo from more of them is
    /// the mix of ITU-R BS.775: the center and the surround channels go in 3 dB
    /// down, and the low channel is left out. The front stays as loud as it is.
    /// Windows' own mix has it in too and then turns everything down until no
    /// sum can be too loud, 5.1 by 10.6 dB and 7.1 by 13.5 dB.
    /// </summary>
    internal sealed class SoundMix(int channels)
    {
        private readonly SoundLimiter _limiter = new(channels);
        private float[] _mixed = [];

        internal int Channels => channels;

        /// <summary>That sound in this number of channels. It is good until the
        /// next call, and it is the same one when nothing is to be
        /// done.</summary>
        internal ReadOnlySpan<float> Of(ReadOnlySpan<float> sound, int from)
        {
            if (from == channels) return sound;
            int length = sound.Length / from * channels;
            if (_mixed.Length < length) _mixed = new float[length];
            var mixed = _mixed.AsSpan(0, length);
            SoundLayout.Fold(sound, from, mixed, channels);
            _limiter.Process(mixed);
            return mixed;
        }
    }
}
