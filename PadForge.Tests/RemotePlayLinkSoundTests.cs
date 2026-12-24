using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Concentus;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// The queue between another PC's sound and this PC's speaker. The
    /// packets are the shared sender's, the decoder is the real one, and the
    /// time is the test's. Nothing sounds.
    /// </summary>
    public class RemotePlayLinkSoundTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;
        private const int Frame = RtpOpus.FrameSamples;

        /// <summary>Ten seconds of chords with a beat.</summary>
        private static readonly Lazy<byte[][]> s_music = new(() =>
        {
            var pcm = new float[10 * RtpOpus.SampleRate * 2];
            double[] roots = [220, 174.6, 130.8, 196];
            for (int i = 0; i < pcm.Length / 2; i++)
            {
                double t = i / (double)RtpOpus.SampleRate, root = roots[(int)(t / 2) % 4], beat = 0.3 * Math.Exp(-(t % 0.5) * 30) * Math.Sin(2 * Math.PI * 60 * t);
                for (int h = 1; h <= 5; h++)
                {
                    pcm[2 * i] += (float)(Math.Sin(2 * Math.PI * root * h * t) / h * 0.15);
                    pcm[2 * i + 1] += (float)(Math.Sin(3 * Math.PI * root * h * t + h) / h * 0.15);
                }
                pcm[2 * i] += (float)beat;
                pcm[2 * i + 1] += (float)beat;
            }
            var packets = new List<byte[]>();
            new RtpOpus((packet, _) => packets.Add(packet.ToArray())).Push(pcm, 0);
            return packets.ToArray();
        });

        private static byte[] Packet(int i) => s_music.Value[i % s_music.Value.Length];

        /// <summary>What a decoder gives for these packets. A number below 0 is a packet that is missing.</summary>
        private static float[] Decoded(params int[] packets)
        {
            var decoder = OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, 2);
            var pcm = new float[packets.Length * Frame * 2];
            for (int i = 0; i < packets.Length; i++)
                decoder.Decode(packets[i] < 0 ? default(ReadOnlySpan<byte>) : Packet(packets[i]), pcm.AsSpan(i * Frame * 2, Frame * 2), Frame, false);
            return pcm;
        }

        private static bool Same(List<float> heard, int from, float[] expected, int start)
            => heard.Count > from && CollectionsMarshal.AsSpan(heard)[from..].SequenceEqual(expected.AsSpan(start, heard.Count - from));

        /// <summary>A sender that makes a packet every 10 ms, a network, and a speaker that takes one block after the other by its own clock.</summary>
        private sealed class Way
        {
            /// <summary>How long a packet takes, in milliseconds, or less than 0 for one that is lost. The network keeps the order.</summary>
            public Func<double, double> Takes = _ => 0.3;
            /// <summary>Whether the other PC makes sound at this moment.</summary>
            public Func<double, bool> Sounds = _ => true;
            /// <summary>By how much the speaker's clock is slower than the other PC's.</summary>
            public double Ppm;
            public int Block = Frame;
            public ushort First = 65_000;
            /// <summary>The next packet to come is the first of its stream.</summary>
            public bool Begins;
            public readonly SoundQueue Queue = new();
            public readonly List<double> Early = new();
            /// <summary>Every sample that came out, unless it is a long run.</summary>
            public List<float> Heard;
            /// <summary>A second queue that gets and gives the same.</summary>
            public SoundQueue Beside;
            public readonly List<float> HeardBeside = new();
            private readonly Queue<(double At, int Number)> _under = new();
            private double _last;
            private int _made, _number;
            private double _reads = 3;                                 // the first read, 3 ms after a packet was made

            public Way Run(double seconds)
            {
                var output = new float[Block * 2];
                for (double until = _reads + seconds * 1000; _reads < until; _reads += Block / 48.0 * (1 + Ppm / 1e6))
                {
                    for (; _made * 10.0 <= _reads; _made++)
                    {
                        double at = _made * 10.0;
                        if (!Sounds(at)) continue;
                        int number = _number++;
                        double takes = Takes(at);
                        if (takes >= 0) _under.Enqueue((_last = Math.Max(_last, at + takes), number));
                    }
                    while (_under.TryPeek(out var next) && next.At <= _reads)
                    {
                        _under.Dequeue();
                        Queue.Put((ushort)(First + next.Number), Packet(next.Number), (long)(next.At * Ms) + Second, Begins);
                        Begins = false;
                        Beside?.Put((ushort)(First + next.Number), Packet(next.Number), (long)(next.At * Ms) + Second);
                        Early.Add(Queue.Early / Ms);
                    }
                    Queue.Take(output, (long)(_reads * Ms) + Second);
                    Heard?.AddRange(output);
                    if (Beside == null) continue;
                    Beside.Take(output, (long)(_reads * Ms) + Second);
                    HeardBeside.AddRange(output);
                }
                return this;
            }

            public double Median { get { var sorted = Early.Order().ToArray(); return sorted[sorted.Length / 2]; } }
        }

        /// <summary>On a good network with clocks that agree, every sample comes out as the decoder made it.</summary>
        [Fact]
        public void AGoodNetwork_ChangesNothing()
        {
            var way = new Way { Heard = new() }.Run(5);
            Assert.Equal((0, 0, 0, 0), (way.Queue.Lost, way.Queue.Empty, way.Queue.Dropped, way.Queue.Trimmed));
            // The first read finds one packet, and the sound begins with the second.
            Assert.All(way.Heard.Take(Frame * 2), s => Assert.Equal(0, s));
            Assert.True(Same(way.Heard, Frame * 2, Decoded(Enumerable.Range(0, 500).ToArray()), 2));
            // It comes 2.7 ms before the next read, which needs three samples more than it gives.
            Assert.Equal(2.7 - 3 / 48.0, way.Early[^1], 3);
        }

        /// <summary>Two PCs' sound clocks are never the same. In ten minutes, 100 ppm are 60 ms. The queue never runs empty and never grows.</summary>
        [Theory]
        [InlineData(100)]
        [InlineData(-100)]
        public void ClocksApart_AreEvenedOut(double ppm)
        {
            var way = new Way { Ppm = ppm }.Run(600);
            Assert.Equal((0, 0, 0), (way.Queue.Lost, way.Queue.Empty, way.Queue.Dropped));
            Assert.InRange(way.Early.Skip(1000).Min(), 1, 5);
            Assert.InRange(way.Early.Skip(1000).Max(), 1, 8);
            Assert.InRange(way.Queue.Trimmed / (double)way.Queue.Blocks, 0.03, 0.08);
        }

        /// <summary>While the queue plays faster or slower, each sample is the decoder's sound at its place, also between two of its
        /// samples. The speed changes seldom and then stays for a while.</summary>
        [Theory]
        [InlineData(500)]
        [InlineData(-500)]
        public void AnotherSpeed_IsHeardAsPitchAlone(double ppm)
        {
            var way = new Way { Heard = new(), Ppm = ppm, Block = 441 };
            var speeds = new List<int>();
            while (speeds.Count < 6000)
            {
                int trimmed = way.Queue.Trimmed;
                way.Run(0.009);                                        // one block
                speeds.Add(way.Queue.Trimmed > trimmed ? Math.Sign(ppm) : 0);
            }
            var whole = Decoded(Enumerable.Range(0, 5600).ToArray());
            double place = 0, worst = 0;
            for (int block = 1; block < speeds.Count; block++)         // the first one is silent
            {
                double step = 1 + speeds[block] / 480.0;
                for (int i = 0; i < way.Block * 2; i++)
                {
                    double at = place + i / 2 * step, f = at - Math.Floor(at);
                    int k = (int)at * 2 + i % 2;
                    // The weights of a Catmull-Rom spline.
                    double expected = whole[k] * (-f + 2 * f * f - f * f * f) / 2 + whole[k + 2] * (2 - 5 * f * f + 3 * f * f * f) / 2
                        + whole[k + 4] * (f + 4 * f * f - 3 * f * f * f) / 2 + whole[k + 6] * (f * f * f - f * f) / 2;
                    worst = Math.Max(worst, Math.Abs(expected - way.Heard[(block * way.Block) * 2 + i]));
                }
                place += way.Block * step;
            }
            Assert.InRange(worst, 0, 1e-5);
            Assert.InRange(speeds.Count(s => s != 0), 300, 3000);
            Assert.InRange(speeds.Zip(speeds.Skip(1)).Count(s => s.First != s.Second), 4, 80);
        }

        /// <summary>The queue learns the network in the first minute. After it the sound seldom stops: the numbers are the ones the design was accepted with, with some room.</summary>
        [Theory]
        [InlineData("jitter", 0, 1.5, 60)]
        [InlineData("jitter", 100, 1.5, 60)]
        [InlineData("standstill", -100, 1, 75)]
        [InlineData("internet", 0, 1, 40)]
        public void ANetworkThatVaries_IsWaitedFor(string kind, double ppm, double mostEmptyPerMinute, double mostWait)
        {
            var random = new Random(5);
            double from = 0;
            var way = new Way
            {
                Ppm = ppm,
                Takes = kind switch
                {
                    "jitter" => _ => 2 - Math.Log(1 - random.NextDouble()) * 5,
                    "internet" => _ => random.NextDouble() < 0.001 ? -1 : 20 - Math.Log(1 - random.NextDouble()) * 2,
                    _ => t =>                                          // the Wi-Fi stands still for 60 ms, every 5 s or so
                    {
                        if (t > from + 60) from = t - Math.Log(1 - random.NextDouble()) * 5000;
                        return t >= from ? 2 + Math.Max(0, from + 60 - t) : 2 + random.NextDouble();
                    },
                },
            }.Run(60);
            int learned = way.Queue.Empty;
            way.Run(300);
            Assert.InRange((way.Queue.Empty - learned) / 5.0, 0, mostEmptyPerMinute);
            Assert.InRange(way.Median, 3, mostWait);
            Assert.Equal(0, way.Queue.Dropped);
            if (kind == "internet") Assert.InRange(way.Queue.Lost, 5, 60);
            else Assert.Equal(0, way.Queue.Lost);
        }

        /// <summary>Lost packets are made up once, and everything after them comes at its time. When the speaker asks for the
        /// first of them nothing says yet that it is lost, and on a good network the queue has nothing else. In the last case the
        /// network gets faster, so the next packet comes when one of the three was made up and two were not.</summary>
        [Theory]
        [InlineData(1, 0.3, 0.3)]
        [InlineData(3, 0.3, 0.3)]
        [InlineData(19, 0.3, 0.3)]
        [InlineData(3, 30.3, 5)]
        public void LostPackets_AreMadeUp(int lost, double before, double after)
        {
            var way = new Way { Heard = new(), Takes = t => t < 1000 ? before : t < 1000 + lost * 10 ? -1 : after }.Run(3);
            Assert.Equal((lost, 0, 0), (way.Queue.Lost, way.Queue.Empty, way.Queue.Trimmed));
            int silent = before < 10 ? 1 : 4;                          // blocks, until the second packet is there
            Assert.True(Same(way.Heard, silent * Frame * 2, Decoded(Enumerable.Range(0, 300).Select(i => i >= 100 && i < 100 + lost ? -1 : i).ToArray()), 2));
        }

        /// <summary>One packet of ten is lost, for a minute. Each is made up, the last one as the first, and the sound is no later for it.</summary>
        [Fact]
        public void ManyLostPackets_AddNoDelay()
        {
            var random = new Random(4);
            var made = new List<int>();
            var way = new Way
            {
                Heard = new(),
                Takes = _ =>
                {
                    made.Add(made.Count > 1 && random.Next(10) == 0 ? -1 : made.Count);
                    return made[^1] < 0 ? -1 : 0.3;
                },
            }.Run(60);
            int lost = made.Count(i => i < 0);
            Assert.InRange(lost, 500, 700);
            Assert.InRange(way.Queue.Lost, lost - 1, lost);            // the last one may still be waited for
            Assert.InRange(way.Queue.Empty, 0, 1);
            Assert.Equal(0, way.Queue.Trimmed);
            Assert.InRange(way.Median, 1, 5);
            Assert.True(Same(way.Heard, Frame * 2, Decoded(made.ToArray()), 2));
        }

        /// <summary>Three packets come at once, and the last of them first. They are played in their order. One is lost among them, and
        /// the later one that is here already says so.</summary>
        [Fact]
        public void PacketsOutOfOrder_ArePlayedInOrder()
        {
            var queue = new SoundQueue();
            var output = new float[Frame * 2];
            var heard = new List<float>();
            for (int i = 0; i < 300; i += 3)
            {
                foreach (int n in new[] { i + 2, i, i + 1 }) if (n != 100) queue.Put((ushort)n, Packet(n), i * 10 * Ms);
                for (int k = 0; k < 3; k++)
                {
                    queue.Take(output, (i + k) * 10 * Ms + 3 * Ms);
                    heard.AddRange(output);
                }
            }
            Assert.Equal((1, 2, 0, 0), (queue.Lost, queue.Empty, queue.Dropped, queue.Trimmed));
            // It begins with the newest two and then waits twice, until it has what this network needs.
            Assert.True(Same(heard, 3 * Frame * 2, Decoded([4, 5, -1, -1, .. Enumerable.Range(6, 294).Select(n => n == 100 ? -1 : n)]), 2));
        }

        /// <summary>The way stands still for half a second, and then everything comes at once. The delay stays bounded and goes away again.</summary>
        [Fact]
        public void AfterAStandstill_TheDelayGoesDown()
        {
            var way = new Way { Takes = t => t is >= 5000 and < 5500 ? 5500 - t : 0.3 };
            way.Run(6);
            Assert.InRange(way.Queue.Empty, 45, 51);
            Assert.InRange(way.Queue.Dropped, 33, 40);
            Assert.InRange(way.Early[^1], 125, 150);
            int dropped = way.Queue.Dropped, empty = way.Queue.Empty;
            way.Run(90);
            Assert.InRange(way.Early[^1], 1, 8);
            Assert.Equal((dropped, empty), (way.Queue.Dropped, way.Queue.Empty));
        }

        /// <summary>A standstill that is too short to drop anything leaves the sound as much later as it was long. Ten seconds after it
        /// that is mostly gone.</summary>
        [Theory]
        [InlineData(100)]
        [InlineData(150)]
        [InlineData(500)]
        public void AfterAStandstill_TheSoundHurries(int standsFor)
        {
            var way = new Way { Takes = t => t >= 5000 && t < 5000 + standsFor ? 5000 + standsFor - t : 0.3 };
            way.Run(6);
            Assert.InRange(way.Early[^1], 80, 150);
            int dropped = way.Queue.Dropped, empty = way.Queue.Empty;
            way.Run(9);
            Assert.InRange(way.Early[^1], 1, 80);
            way.Run(60);
            Assert.InRange(way.Early[^1], 1, 8);
            Assert.Equal((dropped, empty), (way.Queue.Dropped, way.Queue.Empty));
        }

        /// <summary>A network that stands still again and again needs its delay, also when that is more than 70 ms. A sound that hurried
        /// after each time would stop at the next one, and its pitch would never rest.</summary>
        [Theory]
        [InlineData(80, 5)]
        [InlineData(100, 5)]
        [InlineData(100, 10)]
        [InlineData(120, 5)]
        public void ANetworkThatKeepsStandingStill_IsWaitedFor(int standsFor, int seconds)
        {
            var random = new Random(5);
            double from = 0;
            var way = new Way
            {
                Takes = t =>
                {
                    if (t > from + standsFor) from = t - Math.Log(1 - random.NextDouble()) * seconds * 1000;
                    return t >= from ? 2 + Math.Max(0, from + standsFor - t) : 2 + random.NextDouble();
                },
            }.Run(60);
            var (empty, trimmed, blocks) = (way.Queue.Empty, way.Queue.Trimmed, way.Queue.Blocks);
            way.Run(300);
            Assert.InRange((way.Queue.Empty - empty) / 5.0, 0, 5);
            Assert.InRange((way.Queue.Trimmed - trimmed) / (double)(way.Queue.Blocks - blocks), 0, 0.3);
            Assert.InRange(way.Median, standsFor - 10, standsFor + 5);
        }

        /// <summary>The other PC falls silent and sends nothing. After 200 ms this one does nothing for it, and the next sound is heard at once.</summary>
        [Fact]
        public void APause_IsSilence()
        {
            var way = new Way { Heard = new(), Sounds = t => t is < 2000 or >= 62_000 }.Run(63);
            int At(double seconds) => (int)(seconds * RtpOpus.SampleRate) * 2;
            Assert.All(way.Heard.Take(At(62)).Skip(At(2.23)), s => Assert.Equal(0, s));
            Assert.Contains(way.Heard.Take(At(62.04)).Skip(At(62)), s => Math.Abs(s) > 0.01f);
            Assert.Equal(0, way.Queue.Lost);
            // The last thing it makes up fades out, so there is no step into the silence.
            var last = way.Heard.Take(At(2.23)).Skip(At(2.1)).Where(s => s != 0).ToArray();
            Assert.InRange(last.Length, 100, 100_000);
            Assert.InRange(Math.Abs(last[^1]), 0, 0.001f);
        }

        /// <summary>A stream that was asked for again has numbers of its own, before or after the old ones. It sounds as it would on a new
        /// queue. Nothing is left of the old one: no packet that has a number of the new one, no speed, no lateness, no sound that was
        /// made up. The old one is played faster than it was made when the new one comes, or it has been silent for a while.</summary>
        [Theory]
        [InlineData(20_000, false)]
        [InlineData(-20_000, true)]
        [InlineData(32_768, true)]
        [InlineData(64, true)]
        [InlineData(65, false)]
        [InlineData(-64, true)]
        [InlineData(-65, false)]
        [InlineData(-20, false)]
        [InlineData(-20, true)]
        [InlineData(20, false)]
        public void AnotherStream_SoundsAsOnANewQueue(int apart, bool afterASilence)
        {
            var way = new Way { First = 25_000, Block = 441, Ppm = 500 }.Run(40);
            if (afterASilence)
            {
                way.Sounds = _ => false;
                way.Run(0.1);
                way.Sounds = _ => true;
            }
            else for (int trimmed = way.Queue.Trimmed; way.Queue.Trimmed == trimmed;) way.Run(0.009);
            way.First = (ushort)(way.First + apart);
            way.Begins = Math.Abs(apart) < 64;                         // from there on the number alone says it
            int made = 0;
            way.Takes = _ => ++made == 2 ? -1 : 0.3;                   // its second packet is lost
            way.Beside = new SoundQueue();
            for (int came = way.Early.Count; way.Early.Count == came;) way.Run(0.009);                         // until then the old sound goes on
            way.Heard = new();
            way.HeardBeside.Clear();
            way.Run(40);
            Assert.True(Same(way.Heard, 0, way.HeardBeside.ToArray(), 0));
            Assert.InRange(way.Beside.Trimmed, 1, 2000);
            Assert.Equal((1, 0), (way.Beside.Lost, way.Beside.Dropped));
            Assert.Contains(way.Heard.Take(10 * Frame * 2), s => Math.Abs(s) > 0.01f);
        }

        /// <summary>The speaker took a while to open. What came until then is old, and the sound begins with the newest.</summary>
        [Fact]
        public void ASpeakerThatOpensLate_BeginsWithTheNewest()
        {
            foreach (int waiting in new[] { 2, 16, 40, 200 })
            {
                var queue = new SoundQueue();
                for (int i = 0; i < waiting; i++) queue.Put((ushort)i, Packet(i), i * 10 * Ms);
                var output = new float[Frame * 2];
                queue.Take(output, waiting * 10 * Ms);
                Assert.Equal(Decoded(waiting - 2, waiting - 1).Skip(2).Take(output.Length), output);
                Assert.Equal((0, 0, 0), (queue.Lost, queue.Empty, queue.Dropped));
            }
        }

        /// <summary>Copies, packets whose moment has passed, and packets of an impossible length change nothing.</summary>
        [Fact]
        public void WhatIsOfNoUse_IsDropped()
        {
            var queue = new SoundQueue();
            var output = new float[Frame * 2];
            var heard = new List<float>();
            queue.Put(9, default, 0);
            queue.Put(9, new byte[1201], 0);
            queue.Take(output, 0);
            for (int i = 0; i < 200; i++)
            {
                long now = i * 10 * Ms;
                queue.Put((ushort)i, Packet(i), now);
                queue.Put((ushort)i, Packet(i), now);
                queue.Put((ushort)(i - 5), Packet(7), now);
                queue.Put((ushort)i, default, now);
                queue.Take(output, now + 3 * Ms);
                heard.AddRange(output);
            }
            Assert.True(Same(heard, Frame * 2, Decoded(Enumerable.Range(0, 200).ToArray()), 2));
        }

        /// <summary>A second copy comes 40 ms after the first. The first still waits then, because the network was slower before. The copy
        /// says nothing about the network, so the delay goes down as it does without one.</summary>
        [Fact]
        public void ACopyThatComesLater_IsDroppedToo()
        {
            var (queue, without) = (new SoundQueue(), new SoundQueue());
            float[] heard = new float[Frame * 2], expected = new float[Frame * 2];
            int came = 0;
            for (int i = 0; i < 6000; i++)
            {
                long now = i * 10 * Ms;
                for (int newest = i < 100 ? i : i + 5; came <= newest; came++)
                {
                    queue.Put((ushort)came, Packet(came), now);
                    without.Put((ushort)came, Packet(came), now);
                }
                if (i >= 110) queue.Put((ushort)(came - 5), Packet(came - 5), now);
                queue.Take(heard, now + 3 * Ms);
                without.Take(expected, now + 3 * Ms);
                Assert.True(heard.AsSpan().SequenceEqual(expected), $"another sound after {i / 100.0} s");
            }
            Assert.InRange(queue.Early / Ms, 1, 5);
        }

        /// <summary>A packet that cannot be decoded is 10 ms of silence, and not once more what was heard before. The sound begins anew after it.</summary>
        [Fact]
        public void APacketThatCannotBeDecoded_IsSilence()
        {
            byte[] broken = [3];                                       // several frames, says its first byte, and nothing follows
            Assert.ThrowsAny<Exception>(() => OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, 2).Decode(broken, new float[Frame * 2], Frame, false));
            var queue = new SoundQueue();
            var output = new float[Frame * 2];
            var heard = new List<float>();
            for (int i = 0; i < 100; i++)
            {
                queue.Put((ushort)i, i == 50 ? broken : Packet(i), i * 10 * Ms);
                queue.Take(output, i * 10 * Ms + 3 * Ms);
                heard.AddRange(output);
            }
            float[] expected = [.. Decoded(Enumerable.Range(0, 50).ToArray()), .. new float[Frame * 2], .. Decoded(Enumerable.Range(51, 49).ToArray())];
            Assert.True(Same(heard, Frame * 2, expected, 2));
        }

        /// <summary>The bytes come from another PC. The speaker's thread gets its samples whatever they are.</summary>
        [Fact]
        public void DamagedPackets_StopNothing()
        {
            var random = new Random(3);
            var queue = new SoundQueue();
            int number = 0;
            long now = 0;
            for (int i = 0; i < 6000; i++, now += 10 * Ms)
            {
                byte[] packet = Packet(i).ToArray();
                if (random.Next(2) == 0) { packet = new byte[random.Next(1, 1201)]; random.NextBytes(packet); }
                else for (int flips = random.Next(4); flips > 0; flips--) packet[random.Next(packet.Length)] = (byte)random.Next(256);
                number += random.Next(50) == 0 ? random.Next(-70_000, 70_000) : random.Next(20) == 0 ? random.Next(-3, 4) : 1;
                queue.Put((ushort)number, packet, now);
                var output = new float[random.Next(4) == 0 ? random.Next(0, 3000) : Frame * 2];
                Array.Fill(output, float.NaN);
                queue.Take(output, now);
                Assert.DoesNotContain(output, s => !float.IsFinite(s));
            }
            // What follows is a sound stream, and is heard.
            var after = new float[Frame * 2];
            bool heard = false;
            for (int i = 0; i < 20; i++, now += 10 * Ms)
            {
                queue.Put((ushort)(number + 1000 + i), Packet(i), now);
                queue.Take(after, now);
                heard |= after.Any(s => Math.Abs(s) > 0.01f);
            }
            Assert.True(heard);
        }

        /// <summary>However much the device takes at a time, it gets it, and the delay stays short.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(128)]
        [InlineData(441)]
        [InlineData(1056)]
        [InlineData(4800)]
        public void AnyBlockSize_IsServed(int block)
        {
            var queue = new SoundQueue();
            var output = new float[block * 2];
            int made = 0, empty = 0;
            for (long samples = 0; samples < 60 * RtpOpus.SampleRate; samples += block)
            {
                long now = samples * Second / RtpOpus.SampleRate;
                for (; made * 10 * Ms + Ms / 3 <= now; made++) queue.Put((ushort)made, Packet(made), made * 10 * Ms + Ms / 3);
                queue.Take(output, now);
                if (samples < 10 * RtpOpus.SampleRate) empty = queue.Empty;
            }
            Assert.Equal((0, empty, 0), (queue.Lost, queue.Empty, queue.Dropped));
            Assert.InRange(empty, 0, block / Frame + 1);
            Assert.InRange(queue.Early / Ms, 1, 20);
        }
    }
}
