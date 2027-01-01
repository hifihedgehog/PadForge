using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay.Sound;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>
    /// 5.1 and 7.1 from the PC's output to the speakers of whoever listens. Each
    /// channel has a tone of its own, so every place on the way can be asked what
    /// it has of each. The output and the speakers are made up. Nothing is
    /// played, and nothing listens to this PC.
    /// </summary>
    public class RemotePlaySurroundTests
    {
        private const int Frame = RtpOpus.FrameSamples, Rate = RtpOpus.SampleRate;
        private const float Part = 0.70710677f;

        /// <summary>The tone of each channel in the order of Windows, in hertz.
        /// 10 ms have a whole number of waves of each, so none is taken for
        /// another. The low channel's is one that it is made for.</summary>
        internal static readonly int[] Hertz = [500, 700, 900, 100, 1100, 1300, 1500, 1700];

        internal const float Loud = 0.25f;

        /// <summary>So many samples of each channel's tone, from that one
        /// on.</summary>
        private static float[] Played(int channels, int frames, long at = 0, Func<int, float> loud = null, double first = 0)
        {
            var sound = new float[frames * channels];
            for (int c = 0; c < channels; c++)
            {
                double w = 2 * Math.PI * (c == 0 && first > 0 ? first : Hertz[c]) / Rate;
                float level = loud?.Invoke(c) ?? Loud;
                for (int i = 0; i < frames; i++) sound[i * channels + c] = level * (float)Math.Sin(w * (at + i));
            }
            return sound;
        }

        /// <summary>How loud that tone is in one channel of a sound whose length is
        /// a multiple of 10 ms. Each 20 ms are asked alone. The queue plays 481
        /// samples for 480 now and then, and in a longer time such a tone would
        /// fall behind the one it is compared with.</summary>
        internal static double Level(ReadOnlySpan<float> sound, int channels, int channel, double hertz)
        {
            double w = 2 * Math.PI * hertz / Rate, sum = 0;
            int frames = Math.Min(sound.Length / channels, 2 * Frame), pieces = 0;
            for (; sound.Length >= frames * channels; sound = sound[(frames * channels)..], pieces++)
            {
                double re = 0, im = 0;
                for (int i = 0; i < frames; i++)
                {
                    re += sound[i * channels + channel] * Math.Cos(w * i);
                    im += sound[i * channels + channel] * Math.Sin(w * i);
                }
                sum += 2 * Math.Sqrt(re * re + im * im) / frames;
            }
            return sum / pieces;
        }

        /// <summary>What each speaker has of each channel's tone when those
        /// channels are put onto so many, for one that plays as loud as it
        /// came.</summary>
        internal static float[,] Mixed(int channels, int outputs)
        {
            var mix = new float[outputs, channels];
            for (int c = 0; c < channels; c++)
            {
                var one = new float[channels];
                var into = new float[outputs];
                one[c] = 1;
                SoundLayout.Fold(one, channels, into, outputs);
                for (int o = 0; o < outputs; o++) mix[o, c] = into[o];
            }
            return mix;
        }

        /// <summary>Whether each speaker plays what belongs there, and nothing
        /// else.</summary>
        internal static bool Fits(ReadOnlySpan<float> sound, int outputs, int channels, float[,] mix, out string heard)
        {
            bool fits = true;
            heard = "";
            for (int o = 0; o < outputs; o++)
            {
                for (int c = 0; c < channels; c++)
                {
                    double level = Level(sound, outputs, o, Hertz[c]) / Loud;
                    heard += $" {level:0.00}";
                    fits &= Math.Abs(level - mix[o, c]) < 0.06;
                }
                heard += " |";
            }
            return fits;
        }

        private static void Until(Func<bool> done, string what)
        {
            for (var clock = Stopwatch.StartNew(); !done(); Thread.Sleep(1)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), what);
        }

        // ─────────────────────────────────────────────
        //  The coder
        // ─────────────────────────────────────────────

        /// <summary>What goes in on a channel comes out on that channel, with the
        /// layout that both sides have. A packet fits into one datagram.</summary>
        [Theory]
        [InlineData(SoundKind.Surround51, 6, 320)]
        [InlineData(SoundKind.Surround71, 8, 450)]
        public void EachChannel_ComesOutWhereItWentIn(SoundKind kind, int channels, int kbit)
        {
            Assert.Equal(channels, RtpOpus.ChannelsOf(kind));
            var packets = new List<byte[]>();
            var opus = new RtpOpus((packet, _) => packets.Add(packet.ToArray()), kind);
            var sound = Played(channels, 60 * Frame);
            opus.Push(sound.AsSpan(0, 333 * channels), 0);
            Assert.False(opus.IsBetween);
            opus.Push(sound.AsSpan(333 * channels), 333 * MediaClock.Second / Rate);
            Assert.True(opus.IsBetween);
            Assert.Equal(60, packets.Count);
            Assert.All(packets, p => Assert.Equal(Frame, RtpOpus.SamplesIn(p)));

            var decoder = SoundLayout.Of(channels).NewDecoder();
            var heard = new List<float>();
            var pcm = new float[Frame * channels];
            foreach (byte[] packet in packets)
            {
                Assert.Equal(Frame, decoder.DecodeMultistream(packet, pcm, Frame, false));
                heard.AddRange(pcm);
            }
            var late = heard.Skip(20 * pcm.Length).ToArray();
            Assert.True(Fits(late, channels, channels, Mixed(channels, channels), out string levels), levels);

            // Noise wants all the bits there are.
            packets.Clear();
            var random = new Random(3);
            opus.Push([.. Enumerable.Range(0, 200 * pcm.Length).Select(_ => random.NextSingle() - 0.5f)], 0);
            Assert.InRange(packets.Skip(50).Average(p => p.Length) * 8 / 10, kbit * 0.9, kbit * 1.1);
            Assert.InRange(packets.Max(p => p.Length), 1, 1100);
        }

        /// <summary>Somebody begins to take a kind that another one takes already.
        /// A decoder that did not hear what came before gets the sound right from
        /// the first packets on. For the other one nothing changes.</summary>
        [Theory]
        [InlineData(SoundKind.Full)]
        [InlineData(SoundKind.Surround51)]
        public void WhoComesLater_HearsItRightFromTheStart(SoundKind kind)
        {
            int channels = RtpOpus.ChannelsOf(kind);
            double Wrong(bool renews, int from = 30)
            {
                var packets = new List<byte[]>();
                var opus = new RtpOpus((packet, _) => packets.Add(packet.ToArray()), kind);
                var sound = Played(channels, 40 * Frame);
                opus.Push(sound.AsSpan(0, 30 * Frame * channels), 0);
                if (renews) opus.Renew();
                opus.Push(sound.AsSpan(30 * Frame * channels), 30 * 10 * MediaClock.Millisecond);
                var pcm = new float[Frame * channels];
                var stereo = OpusCodecFactory.CreateDecoder(Rate, 2);
                var many = SoundLayout.Of(channels)?.NewDecoder();
                double most = 0;
                for (int i = from; i < 34; i++)
                {
                    if (many != null) many.DecodeMultistream(packets[i], pcm, Frame, false); else stereo.Decode(packets[i], pcm, Frame, false);
                    if (i >= 30 && i > from) most = Math.Max(most, Math.Abs(Level(pcm, channels, 0, Hertz[0]) - Loud) / Loud);
                }
                return most;
            }
            Assert.True(Wrong(false) > 0.2, $"{Wrong(false)} without");
            Assert.InRange(Wrong(true), 0, 0.1);
            Assert.InRange(Wrong(true, 0), 0, 0.05);
        }

        // ─────────────────────────────────────────────
        //  The mix
        // ─────────────────────────────────────────────

        /// <summary>A mix that is within full scale is not touched. One that is not
        /// is turned down as a whole and never cut off once it has begun, and comes
        /// back within half a second.</summary>
        [Fact]
        public void TheLimiter_TurnsDownWhatIsTooLoudAndNothingElse()
        {
            var limiter = new SoundLimiter(2);
            var random = new Random(5);
            var quiet = Enumerable.Range(0, 20 * Frame).Select(_ => random.NextSingle() * 2 - 1).ToArray();
            var same = quiet.ToArray();
            limiter.Process(same);
            Assert.Equal(quiet, same);

            // Twice full scale on the left, and a tenth of it on the right.
            float[] Loudly(int from) => [.. Enumerable.Range(from, Frame).SelectMany(i => new[] { 2 * MathF.Sin(2 * MathF.PI * 500 * i / Rate), 0.2f * MathF.Cos(2 * MathF.PI * 500 * i / Rate) })];
            for (int block = 0; block < 30; block++)
            {
                var sound = Loudly(block * Frame);
                limiter.Process(sound);
                Assert.InRange(sound.Max(Math.Abs), 0.9f, 1);
                if (block == 0) continue;
                Assert.InRange(Level(sound, 2, 0, 500), 0.97, 1.001);
                Assert.InRange(Level(sound, 2, 1, 500), 0.097, 0.101);
                Assert.InRange(Level(sound, 2, 0, 1500), 0, 0.01);    // no corners
            }
            for (int block = 0; block < 50; block++) limiter.Process(new float[2 * Frame]);
            same = [.. quiet];
            limiter.Process(same);
            Assert.Equal(quiet, same);

            // A program that hands over nonsense does not silence the PC.
            limiter.Process([float.NaN, 1, float.PositiveInfinity, 1, 1e30f, 1]);
            for (int block = 0; block < 100; block++) limiter.Process(new float[2 * Frame]);
            limiter.Process(same);
            Assert.Equal(quiet, same);
        }

        /// <summary>Windows names the channels of an output by a mask. What is
        /// behind the listener is the same in both kinds of 5.1. An output with
        /// other speakers becomes one of the two layouts for whoever listens, and
        /// nothing it plays is missing there. The other way round, when it plays
        /// one of the two, every channel but the low one has a speaker.</summary>
        /// <param name="heard">For each of its speakers the places in the
        /// layout.</param>
        /// <param name="played">For each place in the layout its
        /// speakers.</param>
        [Theory]
        [InlineData(2, 0x3, 0, "", "")]
        [InlineData(1, 0x4, 0, "", "")]
        [InlineData(6, 0x3F, 6, "0 1 2 3 4 5", "0 1 2 3 4 5")]
        [InlineData(6, 0x60F, 6, "0 1 2 3 4 5", "0 1 2 3 4 5")]
        [InlineData(8, 0x63F, 8, "0 1 2 3 4 5 6 7", "0 1 2 3 4 5 6 7")]
        [InlineData(4, 0x33, 6, "0 1 4 5", "0 1 0+1 - 2 3")]
        [InlineData(3, 0xB, 6, "0 1 3", "0 1 0+1 2 0 1")]
        [InlineData(5, 0x37, 6, "0 1 2 4 5", "0 1 2 - 3 4")]
        [InlineData(5, 0x607, 6, "0 1 2 4 5", "0 1 2 - 3 4")]
        [InlineData(8, 0xFF, 6, "0 1 2 3 4 5 0 1", "0 1 2 3 4 5")]
        [InlineData(4, 0x107, 6, "0 1 2 4+5", "0 1 2 - 3 3")]
        [InlineData(7, 0x70F, 8, "0 1 2 3 4+5 6 7", "0 1 2 3 4 4 5 6")]
        [InlineData(12, 0x2D63F, 8, "0 1 2 3 4 5 6 7 0 1 4 5", "0 1 2 3 4 5 6 7")]
        [InlineData(4, 0, 6, "0 1 4 5", "0 1 0+1 - 2 3")]
        [InlineData(6, 0, 6, "0 1 2 3 4 5", "0 1 2 3 4 5")]
        [InlineData(8, 0, 8, "0 1 2 3 4 5 6 7", "0 1 2 3 4 5 6 7")]
        [InlineData(10, 0, 0, "", "")]
        public void EverySpeakerOfAnOutput_HasItsPlace(int channels, int mask, int layout, string heard, string played)
        {
            var places = SpeakerPlaces.Of(channels, mask);
            Assert.Equal(layout, places?.Channels ?? 0);
            if (places == null) return;
            string Ways(int from, int into, Action<float[], float[]> put) => string.Join(" ", Enumerable.Range(0, from).Select(c =>
            {
                float[] sound = new float[from * 2], output = new float[into * 2];
                sound[from + c] = 0.5f;                               // in the second of two frames
                Array.Fill(output, 9);
                put(sound, output);
                Assert.All(output[..into], s => Assert.Equal(0, s));
                string way = string.Join("+", Enumerable.Range(0, into).Where(p => output[into + p] > 0.3f));
                return way.Length > 0 ? way : "-";
            }));
            Assert.Equal(heard, Ways(channels, layout, (sound, output) => places.Hear(sound, output)));
            Assert.Equal(played, Ways(layout, channels, (sound, output) => places.Play(sound, output)));
            Assert.Equal(channels == layout && heard == played, places.AreTheSame);

            var format = places.Format;
            Assert.Equal((Rate, channels, 32, channels * 4, WaveFormatEncoding.Extensible), (format.SampleRate, format.Channels, format.BitsPerSample, format.BlockAlign, format.Encoding));
            Assert.Equal(mask != 0 ? mask : channels switch { 4 => 0x33, 6 => 0x3F, _ => 0x63F }, SpeakerFormat.MaskOf(format));
            Assert.Equal(0, SpeakerFormat.MaskOf(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)));
        }

        // ─────────────────────────────────────────────
        //  The PC that is heard
        // ─────────────────────────────────────────────

        /// <summary>An output that has a tone on each channel, at the pace of the
        /// clock. No sample is left out however late it is read.</summary>
        internal sealed class Tones(int channels, int block = Frame, Func<int, float> loud = null, double first = 0) : ISoundCapture
        {
            private readonly long _start = MediaClock.Now;
            private long _at;
            public readonly List<float> Given = [];
            public volatile bool IsChanged, Closed;

            public bool Changed => IsChanged;
            public bool WithoutPadForge => false;
            public int Channels => channels;
            public long TakenAt { get; private set; }

            public ReadOnlySpan<float> Read(int millis)
            {
                Thread.Sleep(Math.Min(millis, 5));
                TakenAt = MediaClock.Now;
                int blocks = (int)Math.Min(((TakenAt - _start) * Rate / MediaClock.Second - _at) / block, 20);
                if (blocks <= 0) return default;
                var sound = Played(channels, blocks * block, _at, loud, first);
                _at += blocks * block;
                lock (Given) Given.AddRange(sound);
                return sound;
            }

            public void Dispose() => Closed = true;
        }

        /// <summary>Somebody who listens, and the packets that reach them, each
        /// with its type.</summary>
        private sealed class Listener : IRtpPath, IDisposable
        {
            private readonly List<(int Type, byte[] Opus)> _heard = [];
            public readonly MediaSender Sender;

            public Listener(int channels, int rate = 20_000_000, SoundKind thin = SoundKind.ThinJoined)
            {
                Sender = new MediaSender(this, new MediaPlan
                {
                    Video = 96, Audio = 98, Audio51 = 101, Audio71 = 102, VideoSsrc = 1, AudioSsrc = 2,
                    VideoExtensions = new RtpExtensions(0, 0, 0, null), AudioExtensions = new RtpExtensions(0, 0, 0, null),
                }, new RateControl(20_000_000, rate));
                Sender.Hears(true, thin, channels);
            }

            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length)
            {
                lock (_heard) _heard.Add((packet[1] & 127, packet[12..length]));
            }
            public void SendRtcp(byte[] packet, int length) { }
            public void Dispose() => Sender.Dispose();

            public List<(int Type, byte[] Opus)> Heard { get { lock (_heard) return [.. _heard]; } }

            public int Of(int type) => Heard.Count(h => h.Type == type);

            /// <summary>What its decoders make of the packets of one type.</summary>
            public float[] Sound(int type)
            {
                int channels = type switch { 101 => 6, 102 => 8, _ => 2 };
                var stereo = OpusCodecFactory.CreateDecoder(Rate, 2);
                var many = SoundLayout.Of(channels)?.NewDecoder();
                var sound = new List<float>();
                foreach (var (_, opus) in Heard.Where(h => h.Type == type))
                {
                    var pcm = new float[RtpOpus.SamplesIn(opus) * channels];
                    Assert.Equal(pcm.Length / channels, many?.DecodeMultistream(opus, pcm, pcm.Length / channels, false) ?? stereo.Decode(opus, pcm, pcm.Length / channels, false));
                    sound.AddRange(pcm);
                }
                return [.. sound];
            }
        }

        private static void HearsTheMix(Listener listener, int type, int from, int into)
        {
            var sound = listener.Sound(type);
            Assert.True(Fits(sound.AsSpan(10 * Frame * into, 10 * Frame * into), into, from, Mixed(from, into), out string heard), heard);
        }

        /// <summary>Everybody gets what they play, from one capture: all channels
        /// of the output, or a mix in fewer of them. Nobody gets more than the
        /// output has.</summary>
        [Theory]
        [InlineData(6, new[] { 98, 101, 101 })]
        [InlineData(8, new[] { 98, 101, 102 })]
        [InlineData(2, new[] { 98, 98, 98 })]
        public void Everybody_GetsTheChannelsTheyPlay(int output, int[] types)
        {
            var ears = new List<Tones>();
            var sound = new PcSound(() => { var ear = new Tones(output); lock (ears) ears.Add(ear); return ear; });
            Listener[] listeners = [new(2), new(6), new(8)];
            foreach (var listener in listeners) sound.Listen(listener.Sender, true);
            Until(() => listeners.All(l => l.Heard.Count > 30), "not everybody hears it");
            foreach (var listener in listeners) sound.Listen(listener.Sender, false);
            Until(() => ears[0].Closed, "the sound is still taken");
            Assert.Single(ears);
            for (int i = 0; i < listeners.Length; i++)
            {
                Assert.All(listeners[i].Heard, h => Assert.Equal(types[i], h.Type));
                HearsTheMix(listeners[i], types[i], output, types[i] switch { 101 => 6, 102 => 8, _ => 2 });
                listeners[i].Dispose();
            }
        }

        /// <summary>In stereo the front is as loud as it was, the center and what
        /// is behind are 3 dB quieter, and the low channel is left out
        /// (ITU-R BS.775).</summary>
        [Theory]
        [InlineData(6, new[] { 1, 0, Part, 0, Part, 0 })]
        [InlineData(8, new[] { 1, 0, Part, 0, Part, 0, Part, 0 })]
        public void Stereo_IsTheStandardsMix(int channels, float[] left)
        {
            var mix = new SoundMix(2);
            var sound = mix.Of(Played(channels, 20 * Frame, loud: _ => 0.1f), channels);
            for (int c = 0; c < channels; c++)
            {
                int across = c is 2 or 3 ? c : c ^ 1;
                Assert.Equal(left[c] * 0.1, Level(sound, 2, 0, Hertz[c]), 3);
                Assert.Equal(left[c] * 0.1, Level(sound, 2, 1, Hertz[across]), 3);
            }
            // All channels at once at their loudest stay within full scale.
            for (int i = 0; i < 10; i++)
                foreach (float s in mix.Of(Played(channels, Frame, i * Frame, _ => 1), channels)) Assert.InRange(s, -1, 1);
        }

        /// <summary>The sound of an output with two channels goes to the coder as
        /// Windows hands it over, and the packets are those of a coder that gets
        /// nothing else. That is so for a listener that plays more channels
        /// too.</summary>
        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void TwoChannels_GoOutAsTheyAre(int plays)
        {
            Tones ear = null;
            var sound = new PcSound(() => ear = new Tones(2, loud: _ => 0.7f));
            using var listener = new Listener(plays);
            sound.Listen(listener.Sender, true);
            Until(() => listener.Heard.Count > 50, "nothing is heard");
            sound.Listen(listener.Sender, false);
            Until(() => ear.Closed, "the sound is still taken");

            var coder = OpusCodecFactory.CreateEncoder(Rate, 2, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            (coder.Bitrate, coder.UseVBR, coder.UseConstrainedVBR, coder.Complexity) = (128_000, true, true, 5);
            var packet = new byte[1276];
            float[] given = [.. ear.Given];
            var heard = listener.Heard;
            for (int i = 0; i < 50; i++)
                Assert.Equal(packet[..coder.Encode(given.AsSpan(i * 2 * Frame, 2 * Frame), Frame, packet, packet.Length)], heard[i].Opus);
        }

        /// <summary>A line gets thin and wide again, and the listener's own output
        /// changes too. Each time another kind of sound begins where the last one
        /// ended: no 10 ms are missing and none come twice. Windows hands the sound
        /// over in blocks that fit no packet.</summary>
        [Theory]
        [InlineData(SoundKind.ThinJoined)]
        [InlineData(SoundKind.ThinSingle)]
        [InlineData(SoundKind.Thin)]
        public void AnotherKindOfSound_BeginsWhereTheLastOneEnded(SoundKind thin)
        {
            const double Tone = 530;                                  // 5.3 waves in 10 ms, so another place in the sound is another phase
            Tones ear = null;
            var sound = new PcSound(() => ear = new Tones(6, block: 441, loud: c => c == 0 ? 0.3f : 0, first: Tone));
            using Listener listener = new(6, thin: thin), other = new(2, 500_000, thin);
            var sender = listener.Sender;
            long ahead = 0;
            sender.Clock = () => MediaClock.Now + Volatile.Read(ref ahead);
            void Carries(double rate) => typeof(RateControl).GetField("_rate", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(sender.Rate, rate);
            void Gets(SoundKind kind, int type)
            {
                int had = listener.Heard.Count;
                Until(() => sender.Sound == kind, $"it does not become {kind}");
                Until(() => listener.Heard is var heard && heard.Count > had + 8 && heard[^1].Type == type, $"no {kind} comes");
            }

            sound.Listen(other.Sender, true);                         // it has the thin kind, and its packets began some time ago
            Until(() => other.Heard.Count > 3, "nothing is heard");
            sound.Listen(sender, true);
            Gets(SoundKind.Surround51, 101);
            Carries(400_000);
            Gets(thin, 98);
            Carries(20e6);
            Gets(thin, 98);                                           // a line that is wide for a moment changes nothing yet
            Volatile.Write(ref ahead, 6 * MediaClock.Second);
            Gets(SoundKind.Surround51, 101);
            sender.Hears(true, thin, 2);
            Gets(SoundKind.Full, 98);
            sender.Hears(true, thin, 6);
            Gets(SoundKind.Surround51, 101);
            sound.Listen(sender, false);
            sound.Listen(other.Sender, false);
            Until(() => ear.Closed, "the sound is still taken");

            // Each packet is decoded, and its tone is where the samples before it put it.
            long at = 0;
            int type = -1, length = 0, fresh = 0;
            IOpusDecoder stereo = null;
            IOpusMultiStreamDecoder many = null;
            double? start = null;
            var kinds = new List<(int, int)>();
            foreach (var (now, opus) in listener.Heard)
            {
                int samples = RtpOpus.SamplesIn(opus), channels = now == 101 ? 6 : 2;
                if ((type, length) != (now, samples))
                {
                    kinds.Add((type, length) = (now, samples));
                    (stereo, many, fresh) = (OpusCodecFactory.CreateDecoder(Rate, 2), SoundLayout.Of(channels)?.NewDecoder(), 0);
                }
                var pcm = new float[samples * channels];
                if (many != null) many.DecodeMultistream(opus, pcm, samples, false); else stereo.Decode(opus, pcm, samples, false);
                double w = 2 * Math.PI * Tone / Rate, re = 0, im = 0;
                for (int i = 0; i < samples; i++) (re, im) = (re + pcm[i * channels] * Math.Cos(w * (at + i)), im + pcm[i * channels] * Math.Sin(w * (at + i)));
                at += samples;
                if (fresh++ < 2) continue;                            // the decoder has to hear a little first
                double phase = Math.Atan2(re, im);
                // The thin sound for a browser has another coder, which is 4 ms later.
                double later = thin == SoundKind.Thin && samples == 1920 ? 0.004 * 2 * Math.PI * Tone : 0;
                start ??= phase;
                double off = Math.IEEERemainder(phase + later - start.Value, 2 * Math.PI);
                Assert.True(Math.Abs(off) < 0.5, $"after {string.Join(", ", kinds)} it is off by {off / (2 * Math.PI * Tone) * 1000:0.0} ms or a wave more");
            }
            int thinSamples = thin == SoundKind.ThinSingle ? Frame : 4 * Frame;
            Assert.Equal([(101, Frame), (98, thinSamples), (101, Frame), (98, Frame), (101, Frame)], kinds);
        }

        /// <summary>A line that carries too little for all channels gets stereo, as
        /// long as that leaves the picture enough. Where it does not, the thin sound
        /// comes at once. All channels come back after five seconds on a line that
        /// has room for them beside the picture.</summary>
        [Fact]
        public void AThinnerLine_GetsStereoWhereThatIsEnough()
        {
            using Listener listener = new(6);
            var sender = listener.Sender;
            long now = MediaClock.Second;
            sender.Clock = () => now;
            string At(double rate, int packets)
            {
                typeof(RateControl).GetField("_rate", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(sender.Rate, rate);
                var kinds = new List<SoundKind>();
                for (; packets > 0; packets--, now += 10 * MediaClock.Millisecond)
                {
                    sender.SendAudio(new byte[300], now, channels: RtpOpus.ChannelsOf(sender.SoundOf(6)));
                    if (kinds.Count == 0 || kinds[^1] != sender.Sound) kinds.Add(sender.Sound);
                }
                return string.Join(" ", kinds);
            }

            Assert.Equal("Surround51", At(3e6, 100));
            Assert.Equal("Surround51", At(1.2e6, 100));
            Assert.Equal("Full", At(1e6, 100));
            Assert.Equal("ThinJoined", At(0.8e6, 100));
            Assert.Equal("ThinJoined", At(1e6, 1000));
            Assert.Equal("ThinJoined", At(3e6, 500));
            Assert.Equal("Surround51", At(3e6, 100)[^10..]);
            Assert.Equal("ThinJoined", At(0.7e6, 100));
            Assert.Equal("ThinJoined Full", At(1.75e6, 2000));
            Assert.Equal("Full", At(3e6, 500));
            Assert.Equal("Surround51", At(3e6, 100)[^10..]);
        }

        /// <summary>The same on a network that carries little for a while. The bits
        /// of each kind come out of the picture's share.</summary>
        [Fact]
        public void EachKindOfSound_TakesItsShareOfTheRate()
        {
            var sounds = new SoundKind[3][];
            Parallel.For(0, 3, i =>
            {
                var heard = new List<SoundKind>();
                bool begun = false;
                var run = new PoorNetwork(i + 1) { IsPc = true, Kbit = t => t is > 15 and < 30 ? 300 : 3000, Trip = 20, Buffer = 128_000 };
                var plan = (MediaPlan)typeof(PoorNetwork).GetField("_plan", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(run);
                (plan.Audio51, plan.Audio71) = (101, 102);
                run.Look = n =>
                {
                    if (!begun) n.Sender.Hears(true, SoundKind.ThinJoined, 8);
                    begun = true;
                    n.Sender.SoundOf(6);
                    if (heard.Count == 0 || heard[^1] != n.Sender.Sound) heard.Add(n.Sender.Sound);
                    int share = n.Sender.Sound switch { SoundKind.Surround51 => 345_000, SoundKind.Full => 150_000, _ => 40_000 };
                    Assert.Contains(n.Sender.Rate.Sound, new[] { share, 2 * share });
                };
                run.Run(60);
                sounds[i] = [.. heard];
            });
            Assert.All(sounds, s => Assert.Equal([SoundKind.Surround51, SoundKind.ThinJoined, SoundKind.Surround51], s.Where(k => k != SoundKind.Full)));
        }

        // ─────────────────────────────────────────────
        //  The PC that listens
        // ─────────────────────────────────────────────

        /// <summary>A window's sound with a made-up output. Its queue has a clock
        /// of its own, which goes on with the packets: one comes, and the output
        /// plays 10 ms. So other programs that take the processor make a test
        /// longer, and what is heard stays the same.</summary>
        internal sealed class Window : IDisposable
        {
            private readonly List<float> _heard = [];
            private long _now = MediaClock.Second;
            public volatile RemotePlayWatchSoundTests.MadeUpSpeaker Speaker;
            public volatile int Channels;
            public readonly List<int> Asked = [];
            public readonly WatchSound Sound;

            public Window(int channels, Func<(string, string, int)> find = null, Action<int> ask = null)
            {
                Channels = channels;
                Sound = new WatchSound((take, changed) => Speaker = new RemotePlayWatchSoundTests.MadeUpSpeaker(take, changed, Channels, $"output {Channels}"),
                    new PlayedHere(), n =>
                    {
                        lock (Asked) Asked.Add(n);
                        ask?.Invoke(n);
                    }, find) { Clock = () => Volatile.Read(ref _now) };
            }

            /// <summary>A packet comes, and 10 ms are played.</summary>
            public void Hear(LinkSound packet)
            {
                Volatile.Write(ref _now, _now + 10 * MediaClock.Millisecond);
                Sound.Put(packet);
                if (Speaker is not { Gone: false } speaker) return;
                speaker.Play();
                lock (_heard) _heard.AddRange(speaker.Block);
            }

            /// <summary>The last so many blocks that were played.</summary>
            public float[] Last(int blocks, int channels)
            {
                lock (_heard) return _heard.Count < blocks * Frame * channels ? [] : [.. _heard.Skip(_heard.Count - blocks * Frame * channels)];
            }

            /// <summary>How many were played since the last
            /// <see cref="Forget"/>.</summary>
            public int Blocks(int channels) { lock (_heard) return _heard.Count / (Frame * channels); }

            public void Forget() { lock (_heard) _heard.Clear(); }

            public int[] Asks { get { lock (Asked) return [.. Asked]; } }

            public void Dispose()
            {
                Sound.Dispose();
                Until(() => Speaker?.Gone != false, "the speaker is still open");
            }
        }

        /// <summary>The other PC: each channel's tone, 10 ms at a time.</summary>
        private sealed class Sends(SoundKind kind, Window to)
        {
            private RtpOpus _opus;
            private SoundKind _sends;
            private ushort _number = 65_500;
            private long _at;
            public SoundKind Kind = kind;

            public void Next()
            {
                if (_opus == null || _sends != Kind)
                {
                    _sends = Kind;
                    _opus = new RtpOpus((packet, _) => to.Hear(new LinkSound(_number++, packet.ToArray(), _number == 65_501, RtpOpus.ChannelsOf(_sends))), Kind);
                }
                _opus.Push(Played(RtpOpus.ChannelsOf(_sends), Frame, _at), 0);
                _at += Frame;
            }

            /// <summary>Goes on until something has happened.</summary>
            public void Until(Func<bool> done, Func<string> what)
            {
                for (var clock = Stopwatch.StartNew(); !done();)
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), what());
                    for (int i = 0; i < 5; i++) Next();
                    Thread.Sleep(1);                                  // another thread opens the speaker
                }
            }

            /// <summary>Each speaker plays what belongs there.</summary>
            public void AreHeard(int from, int speakers)
            {
                string heard = "";
                Until(() => Plays(to, from, speakers, out heard), () => $"{from} channels on {speakers} speakers are{heard}");
            }
        }

        /// <summary>Whether the last 100 ms of so many speakers are right.</summary>
        internal static bool Plays(Window window, int from, int into, out string heard)
        {
            heard = "";
            return window.Last(10, into) is { Length: > 0 } last && Fits(last, into, from, Mixed(from, into), out heard);
        }

        /// <summary>Each channel is heard from its own speaker. An output with
        /// fewer gets the mix, and on one with more the other speakers are
        /// silent.</summary>
        [Theory]
        [InlineData(SoundKind.Surround51, 6)]
        [InlineData(SoundKind.Surround71, 8)]
        [InlineData(SoundKind.Surround51, 2)]
        [InlineData(SoundKind.Surround71, 2)]
        [InlineData(SoundKind.Surround71, 6)]
        [InlineData(SoundKind.Surround51, 8)]
        [InlineData(SoundKind.Full, 6)]
        public void EachChannel_IsHeardFromItsSpeaker(SoundKind kind, int speakers)
        {
            using var window = new Window(speakers);
            new Sends(kind, window).AreHeard(RtpOpus.ChannelsOf(kind), speakers);
        }

        /// <summary>The other PC is asked for as many channels as the output has.
        /// That is known before the first sound comes. The user may want another
        /// number, and the output may become another one while it plays. The
        /// window is told of each output, and keeps the last one while nothing
        /// plays.</summary>
        [Fact]
        public void TheOutput_SaysWhatIsAskedFor()
        {
            using var window = new Window(8, () => ("output 8", "", 8));
            Until(() => window.Asks.SequenceEqual([8]), "nobody asks for 7.1");
            var said = new List<(string, string, int)>();
            window.Sound.OutputChanged += () => said.Add(window.Sound.Output);
            Assert.Equal(("output 8", "", 8), window.Sound.Output);

            var sends = new Sends(SoundKind.Surround71, window);
            void Asks(params int[] all) => sends.Until(() => window.Asks.SequenceEqual(all), () => string.Join(" ", window.Asks) + " were asked for, not " + string.Join(" ", all));
            sends.AreHeard(8, 8);
            window.Channels = 2;                                      // a headset
            window.Speaker.Leave();
            Asks(8, 2);
            window.Forget();
            sends.AreHeard(8, 2);                                     // what is still on its way
            sends.Kind = SoundKind.Full;
            sends.AreHeard(2, 2);

            window.Sound.Channels = 6;
            Asks(8, 2, 6);
            window.Sound.Channels = 0;
            Asks(8, 2, 6, 2);
            window.Channels = 6;
            window.Speaker.Leave();
            Asks(8, 2, 6, 2, 6);
            window.Forget();
            sends.AreHeard(2, 6);
            sends.Kind = SoundKind.Surround51;
            sends.AreHeard(6, 6);

            Until(() => window.Speaker.Gone, "the speaker is still open");
            Assert.Equal(("output 6", "", 6), window.Sound.Output);
            Assert.Equal([("output 2", "", 2), ("output 6", "", 6)], said);
        }

        /// <summary>The user shapes the sound of an output while it plays. That is
        /// heard without a click, and another output has a shape of its
        /// own.</summary>
        [Fact]
        public void AnotherShape_IsHeardWithoutAClick()
        {
            double gain = 1;
            using var window = new Window(2);
            window.Sound.ShapeOf = id => new SoundShape { EqEnabled = true, EqPreampDb = 20 * Math.Log10(id == "output 2" ? gain : 0.25), LimiterEnabled = false };
            var sends = new Sends(SoundKind.Full, window);
            void AreHeard(int speakers, double loud) => sends.Until(() => window.Last(1, speakers) is { Length: > 0 } last
                && Math.Abs(Level(last, speakers, 0, Hertz[0]) - Loud * loud) < 0.02, () => $"the shape {loud} is not heard");
            sends.AreHeard(2, 2);
            foreach (double next in new[] { 0.1, 0.5, 1 })
            {
                window.Forget();
                gain = next;
                window.Sound.Reshape();
                AreHeard(2, next);
                for (int i = 0; i < 12; i++) sends.Next();
                var heard = window.Last(window.Blocks(2), 2);
                double steepest = Loud * 2 * Math.PI * Hertz[0] / Rate;
                for (int i = 2; i < heard.Length; i += 2) Assert.InRange(Math.Abs(heard[i] - heard[i - 2]), 0, steepest * 1.3);
            }
            window.Channels = 6;
            window.Speaker.Leave();
            AreHeard(6, 0.25);
        }

        /// <summary>A headphone that Windows has as 7.1 gets crossfeed once the user
        /// picks stereo. Its front pair plays that. What is still on its way is
        /// heard as a mix.</summary>
        [Fact]
        public void StereoOnAnOutputWithMoreChannels_HasCrossfeed()
        {
            using var window = new Window(8);
            var said = new List<int>();
            window.Sound.OutputChanged += () => said.Add(window.Sound.Output.Channels);
            window.Sound.ShapeOf = _ => new SoundShape { CrossfeedLevel = CrossfeedStage.HighCrossfeed };
            var sends = new Sends(SoundKind.Surround71, window);
            sends.AreHeard(8, 8);

            void Crossfeeds(bool center)
            {
                string heard = "";
                sends.Until(() =>
                {
                    if (window.Last(2, 8) is not { Length: > 0 } last) return false;
                    double Of(int speaker, int channel) => Level(last, 8, speaker, Hertz[channel]) / Loud;
                    heard = string.Join(" |", Enumerable.Range(0, 8).Select(s => string.Concat(Enumerable.Range(0, 8).Select(c => $" {Of(s, c):0.00}"))));
                    return Of(0, 0) > 0.4 && Of(1, 0) is > 0.1 and < 0.6 && Of(0, 1) is > 0.1 and < 0.6 && Of(0, 2) > 0.3 == center
                        && Enumerable.Range(2, 6).All(s => Enumerable.Range(0, 8).All(c => Of(s, c) < 0.03));
                }, () => (center ? "7.1" : "stereo") + " has no crossfeed:" + heard);
            }
            window.Sound.Channels = 2;
            sends.Until(() => window.Asks.SequenceEqual([8, 2]), () => "it still asks for 7.1");
            Crossfeeds(center: true);
            sends.Kind = SoundKind.Full;
            Crossfeeds(center: false);
            window.Sound.Channels = 0;
            sends.Until(() => window.Asks.SequenceEqual([8, 2, 8]), () => "7.1 is not asked for again");
            sends.Kind = SoundKind.Surround71;
            sends.AreHeard(8, 8);
            Assert.Equal([8, 2, 8], said);
        }
    }
}
