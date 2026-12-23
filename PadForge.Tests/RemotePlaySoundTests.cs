using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Concentus;
using PadForge.Engine;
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
        private sealed class Ear : ISoundCapture
        {
            private readonly Random _random = new(1);
            private readonly float[] _sound = new float[48_000];
            private long _taken = MediaClock.Now;
            internal volatile bool Quiet, Broken, Closed, IsChanged;
            internal int Reads;
            /// <summary>It is quiet up to that moment, as one that was just
            /// opened.</summary>
            internal long ReadyAt;

            public bool Changed => IsChanged;

            public ReadOnlySpan<float> Read(int millis)
            {
                Assert.False(Closed);
                if (Broken) throw new InvalidOperationException("the output was unplugged");
                Thread.Sleep(millis);
                Interlocked.Increment(ref Reads);
                long now = MediaClock.Now;
                int packets = (int)Math.Min((now - _taken) / (10 * Millisecond), 50);
                bool quiet = Quiet || now < ReadyAt;
                _taken = quiet ? now : _taken + packets * 10 * Millisecond;
                if (quiet) return default;
                var sound = _sound.AsSpan(0, packets * RtpOpus.FrameSamples * RtpOpus.Channels);
                foreach (ref float sample in sound) sample = _random.NextSingle() - 0.5f;
                return sound;
            }

            public void Dispose()
            {
                Assert.False(Closed);
                Closed = true;
            }
        }

        /// <summary>Somebody who watches, and what reaches them.</summary>
        private sealed class Viewer : IRtpPath, IDisposable
        {
            private readonly List<(long At, uint Stamp, byte[] Opus)> _heard = new();
            private readonly long _start = MediaClock.Now;
            private readonly uint _startStamp;
            internal readonly MediaSender Sender;

            internal Viewer()
            {
                Sender = new MediaSender(this, Plan(111), new RateControl(8_000_000, 8_000_000));
                // A packet of a known moment tells which moment each later timestamp stands for.
                Sender.SendAudio(new byte[1], _start);
                _startStamp = _heard[0].Stamp;
                _heard.Clear();
            }

            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length)
            {
                lock (_heard) _heard.Add((MediaClock.Now, BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)), packet[12..length]));
            }
            public void SendRtcp(byte[] packet, int length) { }
            public void Dispose() => Sender.Dispose();

            internal List<(long At, uint Stamp, byte[] Opus)> Heard { get { lock (_heard) return [.. _heard]; } }

            internal void Hears(int packets) => Until(() => Heard.Count >= packets);

            /// <summary>How long after its first sample each packet came.</summary>
            internal List<long> Delays() => Heard.ConvertAll(h => h.At - _start - (int)(h.Stamp - _startStamp) * Second / 48_000);

            /// <summary>Each packet's effective value after the decoder. The
            /// noise has 0.29 before it.</summary>
            internal List<double> Loudness()
            {
                var decoder = OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, RtpOpus.Channels);
                var pcm = new float[RtpOpus.FrameSamples * RtpOpus.Channels];
                return [.. Heard.Select(h =>
                {
                    Assert.Equal(RtpOpus.FrameSamples, decoder.Decode(h.Opus, pcm, RtpOpus.FrameSamples));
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

        /// <summary>The packets follow the clock, one every 10 ms. A busy PC
        /// sends some of them late and then all of them at once, so one packet
        /// that came in time stands for those before it.</summary>
        private static void AssertSteady(Viewer viewer)
        {
            var heard = viewer.Heard;
            var steps = heard.Zip(heard.Skip(1), (a, b) => (int)(b.Stamp - a.Stamp)).ToList();
            Assert.All(steps, step => Assert.InRange(step, 480, 24_000));
            Assert.True(steps.Count(step => step == 480) > steps.Count * 0.9, string.Join(" ", steps.Where(step => step != 480)));
            var delays = viewer.Delays();
            Assert.InRange(delays.Min() / Millisecond, -20, 100);
            Assert.InRange(delays.TakeLast(20).Min() / Millisecond, -20, 500);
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
            Until(() => ears[0].Closed && ears.Count == 2);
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
            Ear ear = null;
            var sound = new PcSound(() =>
            {
                if (Interlocked.Increment(ref asked) < 3) throw new InvalidOperationException("there is no output");
                return ear = new Ear();
            });
            using var viewer = new Viewer();
            long at = MediaClock.Now;
            sound.Listen(viewer.Sender, true);
            Until(() => asked == 2);
            Assert.Empty(viewer.Heard);
            viewer.Hears(5);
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
        /// closed.</summary>
        [Fact]
        public void OneThatBreaksBeforeTheMute_TakesOverNothing()
        {
            Ear former = new(), past = new() { Broken = true };
            var sound = new PcSound(() => former, () => past);
            using var viewer = new Viewer();
            sound.Listen(viewer.Sender, true);
            viewer.Hears(10);
            Assert.False(sound.PassMute());
            Assert.Equal((false, true), (former.Closed, past.Closed));
            sound.Listen(viewer.Sender, false);
            Until(() => former.Closed);
        }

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
                () => { var ear = new Ear(); lock (ears) ears.Add(ear); return ear; });
            using var viewer = new Viewer();
            RemotePlayStream Stream(int audio) => new(host, viewer, () => { }, Plan(audio), "640c", 1920, 1080, 60);
            void Runs(int opened, bool on)
            {
                Until(() => ears.Count == opened && ears[^1].Closed != on);
                Thread.Sleep(40);
                Assert.Equal((opened, on), (ears.Count, !ears[^1].Closed));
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
    }
}
