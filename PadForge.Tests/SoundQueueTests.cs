using System;
using System.Collections.Generic;
using System.Linq;
using Concentus;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// The queue between a linked PC's sound and this PC's speaker, on a network
    /// that stands still for 60 ms now and then. The packets are the shared
    /// sender's, and the time is the test's. Nothing sounds.
    /// </summary>
    public class SoundQueueTests
    {
        private const int Frame = RtpOpus.FrameSamples;
        /// <summary>So many packets a standstill holds back, and so many times 10 ms
        /// are made up in their place.</summary>
        private const int Held = 6;

        /// <summary>A tone of 440 Hz in all channels, one packet for every 10 ms of
        /// it.</summary>
        /// <param name="loudness">The height of its wave in each
        /// packet.</param>
        private static byte[][] Packets(int count, int channels, Func<int, float> loudness)
        {
            var packets = new List<byte[]>();
            var opus = new RtpOpus((packet, _) => packets.Add(packet.ToArray()), channels == 6 ? SoundKind.Surround51 : SoundKind.Full);
            var pcm = new float[Frame * channels];
            for (int i = 0; i < count; i++)
            {
                for (int s = 0; s < Frame; s++)
                    pcm.AsSpan(s * channels, channels).Fill(loudness(i) * (float)Math.Sin(2 * Math.PI * 440 * (i * Frame + s) / RtpOpus.SampleRate));
                opus.Push(pcm, 0);
            }
            return packets.ToArray();
        }

        /// <summary>Each packet comes 3 ms before it is needed, and 10 ms are taken
        /// every 10 ms. What a standstill held back comes at once when the network
        /// goes on.</summary>
        /// <param name="standstills">The first packet that each of them holds
        /// back.</param>
        /// <returns>What is heard, and how many frames were made up by each
        /// time.</returns>
        private static (float[] Sound, int[] MadeUp) Hear(byte[][] packets, int channels, params int[] standstills)
        {
            var queue = new SoundQueue(channels);
            var sound = new float[packets.Length * Frame * channels];
            var madeUp = new int[packets.Length];
            int put = 0;
            for (int i = 0; i < packets.Length; i++)
            {
                long now = (i + 1) * 10 * MediaClock.Millisecond;
                if (!standstills.Any(first => i >= first && i < first + Held))
                    for (; put <= i; put++) queue.Put((ushort)put, packets[put], now, put == 0, channels);
                queue.Take(sound.AsSpan(i * Frame * channels, Frame * channels), now + 3 * MediaClock.Millisecond);
                madeUp[i] = queue.Empty + queue.Lost;
            }
            return (sound, madeUp);
        }

        /// <summary>A network stands still for 60 ms in the middle of a sound. That
        /// much is made up, then every packet is played, and all of it is 60 ms
        /// later from there on. The next time that it does so, nothing is missing.
        /// So it is the sound of a decoder that made up six frames once, to the last
        /// sample.</summary>
        [Theory]
        [InlineData(2)]
        [InlineData(6)]
        public void AStandstillInASound_IsMadeUpOnce(int channels)
        {
            const int Count = 300, First = 100, Second = 200;
            var packets = Packets(Count, channels, _ => 0.2f);
            var (sound, madeUp) = Hear(packets, channels, First, Second);
            Assert.Equal((0, Held, Held), (madeUp[First - 1], madeUp[Second - 1], madeUp[^1]));

            var stereo = channels == 2 ? OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, 2) : null;
            var surround = channels == 2 ? null : SoundLayout.Of(channels).NewDecoder();
            var expected = new float[(Count + Held) * Frame * channels];
            for (int i = 0; i < Count + Held; i++)
            {
                var packet = i < First ? packets[i] : i < First + Held ? default(ReadOnlySpan<byte>) : packets[i - Held];
                var into = expected.AsSpan(i * Frame * channels, Frame * channels);
                if (stereo != null) stereo.Decode(packet, into, Frame, false);
                else surround.DecodeMultistream(packet, into, Frame, false);
            }
            // The sound begins with the second packet, and 5.1 fades in during its first 10 ms.
            // The queue makes each sample from those around it, so the very first one is not heard.
            var heard = sound.AsSpan(2 * Frame * channels);
            int same = heard.CommonPrefixLength(expected.AsSpan((Frame + 1) * channels, heard.Length));
            Assert.True(same == heard.Length, $"another sound from {same / channels / 48 + 20} ms on");
        }

        /// <summary>The network stands still while the linked PC is silent, or while
        /// it plays something that is hardly heard. The queue could win those 60 ms
        /// back without a sound, but it needs them: the next standstill would tear
        /// the sound that plays by then.</summary>
        [Theory]
        [InlineData(0f)]
        [InlineData(0.004f)]
        public void AStandstillInSilence_IsRemembered(float quiet)
        {
            // A second of sound, two of silence and two of sound.
            const int Silent = 200, Loud = 400;
            var packets = Packets(500, 2, i => i is >= 100 and < 300 ? quiet : 0.2f);
            var (_, madeUp) = Hear(packets, 2, Silent, Loud);
            Assert.Equal((0, Held), (madeUp[Silent - 1], madeUp[Loud - 1]));
            Assert.Equal(madeUp[Loud - 1], madeUp[^1]);
        }
    }
}
