using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Concentus;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Tests
{
    /// <summary>
    /// The PC's sound on its way to the people who watch: one capture for all
    /// of them, what they hear when Windows hands over nothing, and when it
    /// starts and stops. The sound is made up here. Nothing listens to this PC.
    /// </summary>
    public class RemotePlaySoundTests
    {
        private const long Second = MediaClock.Second, Millisecond = MediaClock.Millisecond;

        /// <summary>Noise at the pace of the clock, 10 ms at a time, as Windows
        /// hands over sound.</summary>
        internal sealed class Ear : ISoundCapture
        {
            private readonly Random _random = new(1);
            private readonly float[] _sound = new float[48_000];
            private long _taken = MediaClock.Now;
            internal volatile bool Quiet, Broken, Closed, IsChanged;
            internal int Reads;
            /// <summary>It is quiet up to that moment, as one that was just
            /// opened.</summary>
            internal long ReadyAt;
            /// <summary>How many milliseconds its thread stands still in the
            /// tenth read, right before it takes the sound and right after,
            /// and in how many reads from there on.</summary>
            internal int Before, After, Stalls = 1;
            /// <summary>It is quiet after those.</summary>
            internal bool Ends;

            public bool Changed => IsChanged;
            public bool WithoutPadForge { get; init; }
            public long TakenAt { get; private set; }

            public ReadOnlySpan<float> Read(int millis)
            {
                Assert.False(Closed);
                if (Broken) throw new InvalidOperationException("the output was unplugged");
                Thread.Sleep(millis);
                int read = Interlocked.Increment(ref Reads);
                bool stalls = read >= 10 && read < 10 + Stalls;
                TakenAt = MediaClock.Now;
                if (stalls) Thread.Sleep(Before);
                long now = MediaClock.Now, packets = (now - _taken) / (10 * Millisecond);
                bool quiet = Quiet || now < ReadyAt || (Ends && read >= 10 + Stalls);
                _taken = quiet ? now : _taken + packets * 10 * Millisecond;
                if (quiet) return default;
                // What there is no room for is lost.
                var sound = _sound.AsSpan(0, (int)Math.Min(packets, 50) * RtpOpus.FrameSamples * RtpOpus.Channels);
                foreach (ref float sample in sound) sample = _random.NextSingle() - 0.5f;
                if (stalls) Thread.Sleep(After);
                return sound;
            }

            public void Dispose()
            {
                Assert.False(Closed);
                Closed = true;
            }
        }

        /// <summary>A PC and every capture PadForge opened on it. Its output can
        /// be muted. Which of them a mute silences, and which one is to be opened
        /// again then, is as <see cref="SoundCapture"/> has it.</summary>
        internal sealed class MadeUpPc
        {
            /// <summary>The loopback of the output, of all programs, and of all
            /// but PadForge.</summary>
            internal const string Output = "output", Programs = "programs", Without = "without";

            private readonly List<(string What, Ear Ear)> _opened = new();
            private bool _mute;
            internal readonly PlayedHere Here = new();
            internal readonly PcSound Sound;
            /// <summary>Windows has no loopback without PadForge.</summary>
            internal volatile bool Refuses;
            /// <summary>What happens while one is opened. When it throws, that
            /// one does not open.</summary>
            internal volatile Action<string, Ear> Opening;

            internal MadeUpPc() => Sound = new PcSound(() => Open(_mute ? Programs : Output), () => Open(Programs), () => Open(Without), Here);

            private Ear Open(string what)
            {
                var ear = what == Without && Refuses ? null : new Ear { WithoutPadForge = what == Without };
                // Windows takes a moment to hear all programs.
                if (ear != null && what != Output) ear.ReadyAt = MediaClock.Now + 100 * Millisecond;
                lock (_opened) _opened.Add((what, ear));
                if (ear == null) throw new InvalidOperationException("Windows has no such loopback");
                try { Opening?.Invoke(what, ear); }
                catch
                {
                    ear.Dispose();
                    throw;
                }
                return ear;
            }

            internal void Mute(bool on)
            {
                lock (_opened)
                {
                    _mute = on;
                    foreach (var (what, ear) in _opened)
                        if (what == Output) (ear.Quiet, ear.IsChanged) = (on, on || ear.IsChanged);
                        else if (what == Programs) ear.IsChanged = !on;
                }
            }

            /// <summary>What was opened, one after the other. One that is closed
            /// stands in brackets.</summary>
            internal string Captures
            {
                get { lock (_opened) return string.Join(" ", _opened.Select(o => o.Ear == null ? "refused" : o.Ear.Closed ? $"[{o.What}]" : o.What)); }
            }

            internal void Has(string captures)
            {
                SpinWait.SpinUntil(() => Captures == captures, 10_000);
                Assert.Equal(captures, Captures);
            }

            /// <summary>The one that is read now.</summary>
            internal Ear Present { get { lock (_opened) return _opened.Last(o => o.Ear is { Closed: false }).Ear; } }
        }

        /// <summary>Somebody who watches, and what reaches them.</summary>
        private sealed class Viewer : IRtpPath, IDisposable
        {
            private readonly List<(long At, uint Stamp, byte[] Opus)> _heard = new();
            private readonly Func<long> _clock;
            private readonly long _start;
            private readonly uint _startStamp;
            internal readonly MediaSender Sender;

            /// <param name="rate">What its line carries.</param>
            /// <param name="clock">A made-up one.</param>
            internal Viewer(int rate = 8_000_000, Func<long> clock = null)
            {
                _clock = clock ?? (() => MediaClock.Now);
                _start = _clock() - Second;
                Sender = new MediaSender(this, Plan(111), new RateControl(rate, rate));
                // A packet of a known moment tells which moment each later timestamp stands for. It lies a second back, because over less than 20 ms the sender only counts on.
                Sender.SendAudio(new byte[1], _start);
                _startStamp = _heard[0].Stamp;
                _heard.Clear();
            }

            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length)
            {
                lock (_heard) _heard.Add((_clock(), BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)), packet[12..length]));
            }
            public void SendRtcp(byte[] packet, int length) { }
            public void Dispose() => Sender.Dispose();

            internal List<(long At, uint Stamp, byte[] Opus)> Heard { get { lock (_heard) return [.. _heard]; } }

            internal void Hears(int packets) => Until(() => Heard.Count >= packets);

            /// <summary>How long after its first sample each packet came.</summary>
            internal List<long> Delays() => Heard.ConvertAll(h => h.At - _start - (int)(h.Stamp - _startStamp) * Second / 48_000);

            /// <summary>Each packet's effective value after the decoder. The
            /// noise has 0.29 before it.</summary>
            internal List<double> Loudness(int samples = RtpOpus.FrameSamples)
            {
                var decoder = OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, RtpOpus.Channels);
                var pcm = new float[samples * RtpOpus.Channels];
                return [.. Heard.Select(h =>
                {
                    Assert.Equal(samples, decoder.Decode(h.Opus, pcm, samples));
                    return Math.Sqrt(pcm.Sum(s => s * s) / pcm.Length);
                })];
            }
        }

        private static MediaPlan Plan(int audio) => new()
        {
            Video = 96, Audio = audio, VideoSsrc = 1, AudioSsrc = 2,
            VideoExtensions = new RtpExtensions(0, 0, 0, null), AudioExtensions = new RtpExtensions(0, 0, 0, null),
        };

        private static void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 10_000));

        // ─────────────────────────────────────────────
        //  One capture
        // ─────────────────────────────────────────────

        /// <summary>A viewer on a thin line gets 40 ms in each packet, and the one
        /// beside it on a good line 10 ms, from the same capture.</summary>
        [Theory]
        [InlineData(SoundKind.Thin)]
        [InlineData(SoundKind.ThinJoined)]
        public void AThinLine_HasItsOwnKindOfSound(SoundKind kind)
        {
            var ears = new List<Ear>();
            var sound = new PcSound(() => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; });
            using Viewer good = new(), thin = new(500_000);
            good.Sender.Hears(true, kind);
            thin.Sender.Hears(true, kind);
            Assert.Equal((SoundKind.Full, kind), (good.Sender.Sound, thin.Sender.Sound));
            sound.Listen(good.Sender, true);
            sound.Listen(thin.Sender, true);
            thin.Hears(10);
            sound.Listen(good.Sender, false);
            sound.Listen(thin.Sender, false);
            Assert.Single(ears);
            Until(() => ears[0].Closed);
            Assert.Equal(new uint[] { 1920 }, thin.Heard.Zip(thin.Heard.Skip(1), (a, b) => b.Stamp - a.Stamp).Distinct());
            Assert.Equal(new uint[] { 480 }, good.Heard.Zip(good.Heard.Skip(1), (a, b) => b.Stamp - a.Stamp).Distinct());
            Assert.All(good.Loudness().Skip(2), loud => Assert.InRange(loud, 0.2, 0.4));
            Assert.All(thin.Loudness(1920).Skip(2), loud => Assert.InRange(loud, 0.1, 0.4));     // few bits for noise
        }

        /// <summary>The PC is heard once, however many people listen. Each gets
        /// the same packets from the moment they ask. The capture is closed with
        /// the last of them, and opened again for the next.</summary>
        [Fact]
        public void OneCapture_ServesEveryone()
        {
            var ears = new List<Ear>();
            var sound = new PcSound(() => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; });
            using Viewer first = new(), second = new();
            sound.Listen(first.Sender, true);
            first.Hears(10);
            sound.Listen(second.Sender, true);
            second.Hears(20);
            sound.Listen(first.Sender, false);
            int had = second.Heard.Count;
            second.Hears(had + 10);
            Assert.Single(ears);

            var all = first.Heard.ConvertAll(h => Convert.ToHexString(h.Opus));
            var late = second.Heard.ConvertAll(h => Convert.ToHexString(h.Opus));
            int from = all.IndexOf(late[0]);
            Assert.InRange(from, 9, all.Count - 15);
            Assert.Equal(all.Skip(from), late.Take(all.Count - from));

            sound.Listen(second.Sender, false);
            Until(() => ears[0].Closed);
            had = second.Heard.Count;
            Thread.Sleep(60);
            Assert.Equal((had, all.Count), (second.Heard.Count, first.Heard.Count));

            sound.Listen(first.Sender, true);
            first.Hears(all.Count + 5);
            Assert.Equal(2, ears.Count);
            sound.Listen(first.Sender, false);
            Until(() => ears[1].Closed);
        }

        // ─────────────────────────────────────────────
        //  Silence
        // ─────────────────────────────────────────────

        /// <summary>Windows hands over nothing while nothing plays on some
        /// outputs. Before the first sound a viewer gets nothing either. After
        /// it they get silence, at the pace of the clock, so their player does
        /// not draw out the last sound.</summary>
        [Fact]
        public void AGap_IsSilence()
        {
            var ear = new Ear { Quiet = true };
            var sound = new PcSound(() => ear);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            Until(() => ear.Reads > 10);
            Assert.Empty(viewer.Heard);

            ear.Quiet = false;
            viewer.Hears(20);
            ear.Quiet = true;
            Thread.Sleep(800);
            ear.Quiet = false;
            viewer.Hears(viewer.Heard.Count + 20);
            sound.Listen(viewer.Sender, false);
            Until(() => ear.Closed);
            AssertSteady(viewer);

            var loudness = viewer.Loudness();
            int silent = loudness.FindIndex(l => l < 0.001), loud = loudness.FindIndex(silent, l => l > 0.2);
            Assert.InRange(silent, 20, 40);
            Assert.InRange(loud - silent, 60, 90);
            Assert.All(loudness.Take(20).Skip(2), l => Assert.InRange(l, 0.2, 0.4));
        }

        /// <summary>An output with short sounds that hands over nothing between
        /// them. Each begins at a moment of its own, and each 10 ms are there when
        /// they are over. One read brings all that is there, with the moment of
        /// the read, as <see cref="SoundCapture"/> does.</summary>
        /// <param name="every">How many milliseconds after one the next begins. With 30 there is no pause.</param>
        private class ShortSounds(int every = 97) : ISoundCapture
        {
            /// <summary>Each is 30 ms long.</summary>
            private const long Long = 30 * Millisecond, Piece = 10 * Millisecond, Pieces = Long / Piece;
            private readonly float[] _noise = Noise();
            private long _began;
            private readonly MediaWait _wait = new();
            private long _piece;
            internal volatile bool Closed;

            private static float[] Noise()
            {
                var random = new Random(1);
                var noise = new float[RtpOpus.SampleRate * RtpOpus.Channels];
                foreach (ref float sample in noise.AsSpan()) sample = random.NextSingle() - 0.5f;
                return noise;
            }

            internal virtual long Now => MediaClock.Now;
            protected virtual void Wait(long until) => _wait.Until(until);

            public bool Changed => false;
            public bool WithoutPadForge => false;
            public long TakenAt { get; private set; }

            /// <summary>When the next 10 ms are there.</summary>
            private long Ready => _began + _piece / Pieces * every * Millisecond + (_piece % Pieces + 1) * Piece;

            public ReadOnlySpan<float> Read(int millis)
            {
                if (_began == 0) _began = Now;
                Wait(Math.Min(Ready, Now + millis * Millisecond));
                // On a busy PC its thread stands still at times. Here it does so for 60 ms as every tenth sound begins, and then all of that sound is there.
                if (_piece > 0 && _piece % (10 * Pieces) == 0 && Now >= Ready) Wait(Ready + 60 * Millisecond);
                TakenAt = Now;
                int samples = 0;
                for (; Ready <= TakenAt; _piece++) samples += RtpOpus.FrameSamples * RtpOpus.Channels;
                return _noise.AsSpan(0, samples);
            }

            public void Dispose()
            {
                Closed = true;
                _wait.Dispose();
            }
        }

        /// <summary>The same on a made-up clock that only its reads move. Its
        /// thread is late in each of them, mostly by less than the average and now
        /// and then by far more.</summary>
        private sealed class LateSounds(int seed, int late, int every) : ShortSounds(every)
        {
            private readonly Random _random = new(seed);
            private long _now = Second;

            internal override long Now => _now;
            protected override void Wait(long until) => _now = Math.Max(_now, until) - (long)(Math.Log(1 - _random.NextDouble()) * late * Millisecond);
        }

        /// <summary>A thread that reads late puts each sound a little after its
        /// moment, and the viewers' timestamps do not follow a step of 20 ms or
        /// less. Nothing of that is left after the next pause. Otherwise they would
        /// be further behind the clock with each short sound, by 200 ms in these
        /// four seconds when the thread is late by 6 ms on average. Without a
        /// pause they only count.</summary>
        [Theory]
        [InlineData(1, 97)]
        [InlineData(3, 97)]
        [InlineData(6, 97)]
        [InlineData(10, 97)]
        [InlineData(6, 30)]
        public void AThreadThatReadsLate_LeavesTheSoundWhereTheClockIs(int late, int every)
        {
            var grew = new List<long>();
            for (int seed = 0; seed < 20; seed++)
            {
                var ear = new LateSounds(seed, late, every);
                var sound = new PcSound(() => ear, clock: () => ear.Now);
                using var viewer = new Viewer(clock: () => ear.Now);
                sound.Listen(viewer.Sender, true);
                viewer.Hears(400);
                sound.Listen(viewer.Sender, false);
                Until(() => ear.Closed);
                var delays = viewer.Delays().Take(400).ToList();
                grew.Add((delays.Take(50).Min() - delays.TakeLast(50).Min()) / Millisecond);
                var steps = viewer.Heard.Take(400).Select(h => h.Stamp).ToList();
                Assert.All(steps.Zip(steps.Skip(1), (a, b) => (int)(b - a)), step => Assert.InRange(step, 480, every == 30 ? 480 : 96_000));
            }
            Assert.True(grew.Min() >= -100 && grew.Max() <= 15, string.Join(" ", grew));
        }

        /// <summary>The silence of a pause reaches into the first 10 ms of the
        /// sound after it, and both go out. So the next pause is as much shorter.
        /// Otherwise the viewers would get more sound than the time has: 5 ms with
        /// each short sound, and a linked PC plays all it gets.</summary>
        [Fact]
        public void ShortSounds_LeaveTheSoundAsLateAsItWas()
        {
            var ear = new ShortSounds();
            var sound = new PcSound(() => ear);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(400);
            sound.Listen(viewer.Sender, false);
            Until(() => ear.Closed);
            AssertSteady(viewer);
            // With more sound than the time has, the packets come ever earlier for their timestamps. One that came on time stands for those that a busy PC sent late.
            var delays = viewer.Delays();
            Assert.InRange((delays.Take(50).Min() - delays.TakeLast(50).Min()) / Millisecond, -100, 15);
        }

        /// <summary>The packets follow the clock, one every 10 ms. A busy PC
        /// sends some of them late and then all of them at once, so one packet
        /// that came in time stands for those before it. One that starts eight
        /// test hosts at once can hold the sender for most of a second.</summary>
        private static void AssertSteady(Viewer viewer)
        {
            var heard = viewer.Heard;
            var steps = heard.Zip(heard.Skip(1), (a, b) => (int)(b.Stamp - a.Stamp)).ToList();
            Assert.All(steps, step => Assert.InRange(step, 480, 96_000));
            Assert.True(steps.Count(step => step == 480) > steps.Count * 0.9, string.Join(" ", steps.Where(step => step != 480)));
            var delays = viewer.Delays();
            Assert.InRange(delays.Min() / Millisecond, -20, 100);
            Assert.InRange(delays.TakeLast(20).Min() / Millisecond, -20, 500);
        }

        /// <summary>On a busy PC the sound's thread stands still for a moment
        /// while it takes the sound, once or twice in a row. Each packet still
        /// has the time at which its sound was heard, and so has the silence when
        /// the sound ends there. A browser plays one with another time in the
        /// wrong place, and drops those whose time it has passed.</summary>
        [Theory]
        [InlineData(75, 0, 1, false)]
        [InlineData(0, 75, 1, false)]
        [InlineData(75, 0, 2, false)]
        [InlineData(75, 0, 1, true)]
        public void AStallWhileTheSoundIsTaken_MovesNoPacket(int before, int after, int stalls, bool ends)
        {
            var ear = new Ear { Before = before, After = after, Stalls = stalls, Ends = ends };
            var sound = new PcSound(() => ear);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            Until(() => ear.Reads > 30);
            sound.Listen(viewer.Sender, false);
            Until(() => ear.Closed);
            var heard = viewer.Heard;
            Assert.All(heard.Zip(heard.Skip(1), (a, b) => (int)(b.Stamp - a.Stamp)), step => Assert.Equal(RtpOpus.FrameSamples, step));
        }

        // ─────────────────────────────────────────────
        //  Outputs that come and go
        // ─────────────────────────────────────────────

        /// <summary>The user picks another output. The former one is heard until
        /// Windows has made the new one ready, and the new one after it.</summary>
        [Fact]
        public void AnotherOutput_TakesOver()
        {
            var ears = new List<Ear>();
            var sound = new PcSound(() => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; });
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            var former = ears[0];
            long at = MediaClock.Now;
            former.IsChanged = true;
            Until(() => former.Closed);
            Assert.InRange((MediaClock.Now - at) / Millisecond, 180, 5000);
            viewer.Hears(viewer.Heard.Count + 20);
            Assert.Equal(2, ears.Count);
            sound.Listen(viewer.Sender, false);
            Until(() => ears[1].Closed);
            AssertSteady(viewer);
            // No silence between the two.
            Assert.All(viewer.Loudness().Skip(2), l => Assert.InRange(l, 0.2, 0.4));
        }

        /// <summary>An output that is unplugged cuts off its capture. Another
        /// one is opened, and the viewer's sound goes on.</summary>
        [Fact]
        public void ACaptureThatBreaks_IsOpenedAgain()
        {
            var ears = new List<Ear>();
            var sound = new PcSound(() => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; });
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            ears[0].Broken = true;
            Until(() => { lock (ears) return ears[0].Closed && ears.Count == 2; });
            viewer.Hears(viewer.Heard.Count + 20);
            sound.Listen(viewer.Sender, false);
            Until(() => ears[1].Closed);
            Assert.Equal(2, ears.Count);
            AssertSteady(viewer);
        }

        /// <summary>A PC without an output is asked again once a second, and
        /// heard as soon as it has one. The people who watch do nothing for
        /// it.</summary>
        [Fact]
        public void APcWithoutAnOutput_IsAskedOnceASecond()
        {
            int asked = 0;
            long opened = long.MaxValue;
            Ear ear = null;
            var sound = new PcSound(() =>
            {
                if (Interlocked.Increment(ref asked) < 3) throw new InvalidOperationException("there is no output");
                opened = MediaClock.Now;
                return ear = new Ear();
            });
            using var viewer = new Viewer();
            long at = MediaClock.Now;
            sound.Listen(viewer.Sender, true);
            viewer.Hears(5);
            Assert.True(viewer.Heard[0].At >= opened, "something was heard before there was an output");
            Assert.InRange((MediaClock.Now - at) / Millisecond, 1950, 8000);
            Assert.Equal(3, asked);
            sound.Listen(viewer.Sender, false);
            Until(() => ear.Closed);
        }

        /// <summary>This test host opens none of the PC's outputs.</summary>
        [Fact]
        public void TheTestHost_HearsNothing()
        {
            Assert.Throws<InvalidOperationException>(() => SoundCapture.Open());
            Assert.Throws<InvalidOperationException>(() => SoundCapture.OpenPastMute());
            Assert.Throws<InvalidOperationException>(() => SoundCapture.OpenWithoutPadForge());
        }

        // ─────────────────────────────────────────────
        //  Before a mute
        // ─────────────────────────────────────────────

        /// <summary>PadForge is about to mute an output that is silent for the
        /// viewers then too. A capture that hears past the mute takes the
        /// present one's place first. That one is heard until the other is
        /// ready, so the viewers hear no gap.</summary>
        [Fact]
        public void BeforeAMute_AnotherCaptureTakesOver()
        {
            Ear former = new(), past = null;
            var sound = new PcSound(() => former, () => past = new Ear { ReadyAt = MediaClock.Now + 100 * Millisecond });
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            Assert.True(sound.PassMute());
            Assert.Equal((true, false), (former.Closed, past?.Closed));
            viewer.Hears(viewer.Heard.Count + 20);
            sound.Listen(viewer.Sender, false);
            Until(() => past.Closed);
            AssertSteady(viewer);
            Assert.All(viewer.Loudness().Skip(2), l => Assert.InRange(l, 0.2, 0.4));
        }

        /// <summary>Windows before version 2004 has none that hears past a mute.
        /// The answer says so, and the viewers hear on.</summary>
        [Fact]
        public void WithoutOnePastTheMute_ThePresentOneGoesOn()
        {
            var ear = new Ear();
            var sound = new PcSound(() => ear, () => throw new InvalidOperationException("a mute output is silent here"));
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            Assert.False(sound.PassMute());
            viewer.Hears(viewer.Heard.Count + 20);
            Assert.False(ear.Closed);
            sound.Listen(viewer.Sender, false);
            Until(() => ear.Closed);
            AssertSteady(viewer);
        }

        /// <summary>One that breaks while it gets ready takes over nothing. It is
        /// closed. That is no answer about this Windows, and the mute may try
        /// again.</summary>
        [Fact]
        public void OneThatBreaksBeforeTheMute_TakesOverNothing()
        {
            Ear former = new(), past = new() { Broken = true };
            var sound = new PcSound(() => former, () => past);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            Assert.Throws<InvalidOperationException>(() => sound.PassMute());
            Assert.Equal((false, true), (former.Closed, past.Closed));
            sound.Listen(viewer.Sender, false);
            Until(() => former.Closed);
        }

        /// <summary>Windows gives no answer in time. That is not a no.</summary>
        [Fact]
        public void WithoutAnAnswer_TheWayPastAMuteIsNotRefused()
            => Assert.Throws<TimeoutException>(() => new PcSound(() => new Ear(), () => throw new TimeoutException("no answer")).PassMute());

        /// <summary>Nobody listens yet. A device that asks for the sound later
        /// would hear nothing, so it is tried all the same.</summary>
        [Fact]
        public void WithNobodyListening_TheWayPastAMuteIsTried()
        {
            var past = new Ear();
            Assert.True(new PcSound(() => new Ear(), () => past).PassMute());
            Assert.True(past.Closed);
            Assert.False(new PcSound(() => new Ear(), () => throw new InvalidOperationException("a mute output is silent here")).PassMute());
        }

        /// <summary>The last viewer stops listening while the other capture gets
        /// ready. Neither stays open.</summary>
        [Fact]
        public async Task AViewerWhoLeavesBeforeTheMute_LeavesNothingOpen()
        {
            Ear former = new(), past = new();
            var sound = new PcSound(() => former, () => past);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(5);
            var passes = Task.Run(sound.PassMute);
            Until(() => past.Reads > 2);
            sound.Listen(viewer.Sender, false);
            Assert.True(await passes.WaitAsync(TimeSpan.FromSeconds(10)));
            Until(() => former.Closed && past.Closed);
        }

        // ─────────────────────────────────────────────
        //  Without PadForge's own sound
        // ─────────────────────────────────────────────

        private static void NoGap(Viewer viewer)
        {
            AssertSteady(viewer);
            Assert.All(viewer.Loudness().Skip(2), l => Assert.InRange(l, 0.2, 0.4));
        }

        /// <summary>Everybody stops listening. Nothing stays open.</summary>
        private static void End(MadeUpPc pc, params Viewer[] viewers)
        {
            foreach (var viewer in viewers) pc.Sound.Listen(viewer.Sender, false);
            Until(() => pc.Captures.Split(' ').All(c => c[0] == '[' || c == "refused"));
        }

        /// <summary>A window here begins to play another PC's sound (W), a linked
        /// PC to listen (L), and this PC is muted (M). A small letter is the end
        /// of it. A phone listens all the while. The linked PC gets nothing of
        /// PadForge's own sound, and in every other case the capture is the one
        /// it always was: the window alone changes nothing for the phone, nor
        /// does the linked PC alone. The phone hears no gap, and no
        /// mute.</summary>
        [Theory]
        [InlineData("WLMwlm")]
        [InlineData("WMLlmw")]
        [InlineData("LWMmwl")]
        [InlineData("LMWwml")]
        [InlineData("MWLlwm")]
        [InlineData("MLWmlw")]
        public void PadForgesOwnSound_IsLeftOutWhileAWindowPlaysAndALinkedPcListens(string steps)
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            pc.Sound.Listen(phone.Sender, true);
            phone.Hears(10);
            var expected = new List<string> { MadeUpPc.Output };
            bool plays = false, listens = false, mute = false;
            foreach (char step in steps)
            {
                bool on = char.IsUpper(step);
                switch (char.ToUpperInvariant(step))
                {
                    case 'W': pc.Here.Set("a window", plays = on); break;
                    case 'L': pc.Sound.Listen(linked.Sender, listens = on, linked: true); break;
                    default:
                        if (on) Assert.True(pc.Sound.PassMute());
                        pc.Mute(mute = on);
                        break;
                }
                string now = plays && listens ? MadeUpPc.Without : mute ? MadeUpPc.Programs : MadeUpPc.Output;
                if (now != expected[^1]) expected.Add(now);
                string captures = string.Join(" ", expected.SkipLast(1).Select(e => $"[{e}]").Append(now));
                pc.Has(captures);
                phone.Hears(phone.Heard.Count + 5);
                Assert.Equal(captures, pc.Captures);
            }
            End(pc, phone);
            NoGap(phone);
        }

        /// <summary>A linked PC that begins to listen while a window here plays
        /// hears nothing of that window, not even at first. Windows before
        /// version 2004 cannot leave it out, and the linked PC hears this one all
        /// the same.</summary>
        [Theory]
        [InlineData(false, "without")]
        [InlineData(true, "refused output")]
        public void ALinkedPcThatComesLater_HearsThePc(bool refuses, string captures)
        {
            var pc = new MadeUpPc { Refuses = refuses };
            using var linked = new Viewer();
            pc.Here.Set("a window", true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            linked.Hears(40);
            Assert.Equal(captures, pc.Captures);
            End(pc, linked);
        }

        /// <summary>An output can take a second to open, as a Bluetooth headset
        /// does. Until it has, the former capture is heard, both when the window
        /// begins to play and when it ends.</summary>
        [Fact]
        public void WhileAnotherCaptureOpens_ThePresentOneIsHeard()
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            using var opens = new AutoResetEvent(false);
            pc.Sound.Listen(phone.Sender, true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            phone.Hears(10);
            pc.Opening = (_, ear) =>
            {
                opens.WaitOne(10_000);
                ear.ReadyAt = MediaClock.Now + 100 * Millisecond;
            };
            foreach (var (plays, meanwhile, then) in new[] { (true, "output without", "[output] without"), (false, "[output] without output", "[output] [without] output") })
            {
                pc.Here.Set("a window", plays);
                pc.Has(meanwhile);
                phone.Hears(phone.Heard.Count + 20);
                Assert.Equal(meanwhile, pc.Captures);
                opens.Set();
                pc.Has(then);
            }
            phone.Hears(phone.Heard.Count + 10);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>Windows before version 2004 has no loopback that leaves a
        /// program out. The present one goes on. Windows is not asked again and
        /// again, and once more when a window plays the next time.</summary>
        [Fact]
        public void WhereWindowsCannotLeaveOutPadForge_ThePresentOneGoesOn()
        {
            var pc = new MadeUpPc { Refuses = true };
            using Viewer phone = new(), linked = new();
            pc.Sound.Listen(phone.Sender, true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            phone.Hears(10);
            pc.Here.Set("a window", true);
            pc.Has("output refused");
            phone.Hears(phone.Heard.Count + 30);
            Assert.Equal("output refused", pc.Captures);

            pc.Here.Set("a window", false);
            var ear = pc.Present;
            int reads = ear.Reads;
            Until(() => ear.Reads > reads + 1);                        // the sound's thread has seen that
            pc.Refuses = false;
            pc.Here.Set("a window", true);
            pc.Has("[output] refused without");
            phone.Hears(phone.Heard.Count + 10);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>What a window plays stays out of it when the capture breaks,
        /// as when Windows starts its sound anew. That is so for the open one and
        /// for one that breaks before its turn.</summary>
        [Fact]
        public void ACaptureThatBreaksMeanwhile_IsOpenedAgainWithoutPadForge()
        {
            var pc = new MadeUpPc();
            using var linked = new Viewer();
            pc.Sound.Listen(linked.Sender, true, linked: true);
            linked.Hears(10);
            int opened = 0;
            pc.Opening = (_, ear) => ear.Broken = Interlocked.Increment(ref opened) == 1;
            pc.Here.Set("a window", true);
            pc.Has("[output] [without] without");
            pc.Present.Broken = true;
            pc.Has("[output] [without] [without] without");
            linked.Hears(linked.Heard.Count + 10);
            End(pc, linked);
            AssertSteady(linked);
        }

        /// <summary>For a moment Windows has no sound at all, as when its sound
        /// service starts anew, and nothing opens. That is no refusal. Once the
        /// sound is back, what the window plays is left out as before.</summary>
        [Fact]
        public void AMomentWithoutAnySound_IsNoRefusal()
        {
            var pc = new MadeUpPc();
            using var linked = new Viewer();
            pc.Here.Set("a window", true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            linked.Hears(10);
            pc.Refuses = true;
            pc.Opening = (_, _) => throw new InvalidOperationException("the sound service does not run");
            pc.Present.Broken = true;
            Until(() => pc.Captures.StartsWith("[without] refused [output]"));
            pc.Refuses = false;
            pc.Opening = null;
            Until(() => pc.Captures.EndsWith("] without"));
            linked.Hears(linked.Heard.Count + 10);
            End(pc, linked);
        }

        /// <summary>Windows takes long to refuse. Meanwhile the sound broke and
        /// was opened anew without PadForge. The late answer changes
        /// nothing.</summary>
        [Fact]
        public void ARefusalThatComesLate_ChangesNothing()
        {
            var pc = new MadeUpPc();
            using var linked = new Viewer();
            using var answers = new ManualResetEventSlim();
            pc.Sound.Listen(linked.Sender, true, linked: true);
            linked.Hears(10);
            var first = pc.Present;
            int opened = 0;
            pc.Opening = (_, _) =>
            {
                if (Interlocked.Increment(ref opened) > 1) return;
                answers.Wait(10_000);
                throw new TimeoutException("no answer");
            };
            pc.Here.Set("a window", true);
            pc.Has("output without");
            first.Broken = true;
            pc.Has("[output] without without");
            answers.Set();
            pc.Has("[output] [without] without");
            linked.Hears(linked.Heard.Count + 50);
            Assert.Equal("[output] [without] without", pc.Captures);
            End(pc, linked);
        }

        /// <summary>The window ends just when the PC is muted. The output's own
        /// loopback was on its way back, and it is silent now. It takes over
        /// nothing, and another one is opened that hears past the
        /// mute.</summary>
        [Fact]
        public void ACaptureThatTheMuteSilencesBeforeItsTurn_TakesOverNothing()
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            pc.Here.Set("a window", true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            pc.Sound.Listen(phone.Sender, true);
            phone.Hears(10);
            pc.Opening = (what, _) => { if (what == MadeUpPc.Output) pc.Mute(true); };
            pc.Here.Set("a window", false);
            pc.Has("[without] [output] programs");
            phone.Hears(phone.Heard.Count + 10);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>The PC's output cannot be opened when the window ends, since
        /// a program has it for itself just then. It is tried again as it always
        /// was, and heard as soon as it opens.</summary>
        [Fact]
        public void AnOutputThatIsNotToBeHadWhenTheWindowEnds_IsTriedAgain()
        {
            var pc = new MadeUpPc();
            using var linked = new Viewer();
            pc.Here.Set("a window", true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            linked.Hears(10);
            int tries = 0;
            pc.Opening = (_, _) => { if (Interlocked.Increment(ref tries) < 3) throw new InvalidOperationException("one program has it"); };
            pc.Here.Set("a window", false);
            pc.Has("[without] [output] [output] output");
            linked.Hears(linked.Heard.Count + 10);
            End(pc, linked);
        }

        /// <summary>The PC is about to be muted while the capture changes for a
        /// window that begins or ends. The mute has to wait for that. The capture
        /// without PadForge hears past it, so it needs no other. The output's own
        /// does not.</summary>
        [Theory]
        [InlineData(true, "output without", "[output] without")]
        [InlineData(false, "without output", "[without] [output] programs")]
        public async Task AMuteWhileTheCaptureChanges_IsHeardPast(bool begins, string meanwhile, string then)
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            using var opens = new ManualResetEventSlim();
            pc.Here.Set("a window", !begins);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            pc.Sound.Listen(phone.Sender, true);
            phone.Hears(10);
            pc.Opening = (_, _) => opens.Wait(10_000);
            pc.Here.Set("a window", begins);
            pc.Has(meanwhile);
            var passes = Task.Run(pc.Sound.PassMute);
            phone.Hears(phone.Heard.Count + 20);
            Assert.Equal((false, meanwhile), (passes.IsCompleted, pc.Captures));
            opens.Set();
            Assert.True(await passes.WaitAsync(TimeSpan.FromSeconds(10)));
            pc.Mute(true);
            phone.Hears(phone.Heard.Count + 30);
            Assert.Equal(then, pc.Captures);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>The window begins to play while the way past a mute is being
        /// opened. One comes after the other, and the one without PadForge
        /// stays.</summary>
        [Fact]
        public async Task AWindowThatPlaysWhileTheMuteBegins_IsLeftOutAfterIt()
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            using var opens = new ManualResetEventSlim();
            pc.Sound.Listen(linked.Sender, true, linked: true);
            pc.Sound.Listen(phone.Sender, true);
            phone.Hears(10);
            pc.Opening = (_, _) => opens.Wait(10_000);
            var passes = Task.Run(pc.Sound.PassMute);
            pc.Has("output programs");
            pc.Here.Set("a window", true);
            phone.Hears(phone.Heard.Count + 20);
            Assert.Equal("output programs", pc.Captures);
            opens.Set();
            Assert.True(await passes.WaitAsync(TimeSpan.FromSeconds(10)));
            pc.Mute(true);
            pc.Has("[output] [programs] without");
            phone.Hears(phone.Heard.Count + 10);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>The PC is muted at the very moment the window ends. Whichever
        /// of the two is first, what stays hears past the mute.</summary>
        [Fact]
        public void AMuteAsTheWindowEnds_IsHeardPast()
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            pc.Here.Set("a window", true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            pc.Sound.Listen(phone.Sender, true);
            phone.Hears(10);
            pc.Here.Set("a window", false);
            Assert.True(pc.Sound.PassMute());
            pc.Mute(true);
            Until(() => pc.Captures is "[without] programs" or "[without] [output] programs");
            phone.Hears(phone.Heard.Count + 30);
            End(pc, phone, linked);
            NoGap(phone);
        }

        /// <summary>Everybody stops listening while the other capture opens, and
        /// a phone comes back before it has. The phone hears the PC, and the
        /// capture nobody waits for any more is closed.</summary>
        [Fact]
        public void ACaptureThatNobodyWaitsFor_IsClosed()
        {
            var pc = new MadeUpPc();
            using Viewer phone = new(), linked = new();
            using var opens = new ManualResetEventSlim();
            pc.Sound.Listen(phone.Sender, true);
            pc.Sound.Listen(linked.Sender, true, linked: true);
            phone.Hears(10);
            pc.Opening = (what, _) => { if (what == MadeUpPc.Without) opens.Wait(10_000); };
            pc.Here.Set("a window", true);
            pc.Has("output without");
            pc.Sound.Listen(phone.Sender, false);
            pc.Sound.Listen(linked.Sender, false);
            pc.Has("[output] without");
            pc.Sound.Listen(phone.Sender, true);
            pc.Has("[output] without output");
            opens.Set();
            pc.Has("[output] [without] output");
            phone.Hears(phone.Heard.Count + 10);
            Assert.Equal("[output] [without] output", pc.Captures);
            End(pc, phone);
        }

        // ─────────────────────────────────────────────
        //  When somebody listens
        // ─────────────────────────────────────────────

        /// <summary>The sound runs while the picture does and the device wants
        /// it: from the moment the connection stands, not on a hidden page, not
        /// with its Sound switch off, and not after the end.</summary>
        [Fact]
        public void TheSound_RunsWhileSomebodyListens()
        {
            var ears = new List<Ear>();
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => [], (_, _) => { },
                new PcSound(() => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; }));
            using var viewer = new Viewer();
            RemotePlayStream Stream(int audio) => new(host, viewer, () => { }, Plan(audio), "640c", new LinkStreamWish(0, 1920, 1080, 60));
            void Runs(int opened, bool on)
            {
                (int, bool) Now() { lock (ears) return (ears.Count, ears is [.., { Closed: false }]); }
                Until(() => Now() == (opened, on));
                Thread.Sleep(40);
                Assert.Equal((opened, on), Now());
            }

            // An offer that asks for no sound.
            var mute = Stream(-1);
            mute.See(new RemotePlayView());
            mute.Start();

            var stream = Stream(111);
            stream.See(new RemotePlayView());
            Thread.Sleep(40);
            Assert.Empty(ears);
            stream.Start();
            Runs(1, true);
            stream.See(new RemotePlayView { Quality = RemotePlayQuality.Best });
            Runs(1, true);
            stream.Rest(true);
            Runs(1, false);
            stream.See(new RemotePlayView { Sound = false });
            stream.Rest(false);
            Runs(1, false);
            stream.See(new RemotePlayView());
            Runs(2, true);
            stream.See(new RemotePlayView { Sound = false });
            Runs(2, false);
            stream.See(new RemotePlayView());
            Runs(3, true);
            stream.End();
            Runs(3, false);
            stream.See(new RemotePlayView());
            stream.Rest(false);
            Runs(3, false);
            mute.End();
        }

        /// <summary>On a far way that nobody knows yet the sound begins thin, and
        /// each viewer gets the kind it can take. A linked PC says how many frames it
        /// takes in one packet, and one with an older PadForge says nothing, which
        /// stands for one.</summary>
        [Theory]
        [InlineData(false, 1, SoundKind.Thin)]
        [InlineData(true, 1, SoundKind.ThinSingle)]
        [InlineData(true, 3, SoundKind.ThinSingle)]
        [InlineData(true, 4, SoundKind.ThinJoined)]
        public void TheThinSound_IsTheKindThatTheViewerTakes(bool linked, int frames, SoundKind kind)
        {
            var host = new RemotePlayHost(new RemotePlaySessions(new RemotePlayStore()), () => [], (_, _) => { }, new PcSound(() => new Ear()));
            using var viewer = new Viewer();
            var stream = new RemotePlayStream(host, viewer, () => { }, Plan(111), "640c", new LinkStreamWish(0, 1920, 1080, 60) { SoundFrames = frames }, linked);
            stream.See(new RemotePlayView());
            stream.Start(200 * MediaClock.Millisecond);
            var sender = (MediaSender)typeof(RemotePlayStream).GetField("_sender", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(stream);
            Assert.Equal(kind, sender.Sound);
            stream.End();
        }
    }
}
