using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>
    /// PCs that watch each other in a circle. Each one plays another PC's sound
    /// in PadForge's window. If that went on to the next PC, it would come back
    /// and never end. The programs, the outputs and what a loopback hears are
    /// made up, and everything between them is PadForge's own. Nothing is played
    /// on this PC, and nothing listens to it.
    /// </summary>
    public class RemotePlaySoundCircleTests
    {
        private const int Block = RtpOpus.FrameSamples * RtpOpus.Channels;
        private const long Millisecond = MediaClock.Millisecond;

        /// <summary>A PC, and the sound of its programs and of PadForge's window
        /// in the output's mixer.</summary>
        private sealed class Pc : IRtpPath, IDisposable
        {
            private const float Tone = 0.25f, Silence = 0.01f;

            private readonly List<Loopback> _loopbacks = [];
            private readonly PlayedHere _here = new();
            private readonly PcSound _sound;
            private readonly WatchSound _window;
            private readonly MediaSender _sender;
            private volatile RemotePlayWatchSoundTests.MadeUpSpeaker _speaker;
            private int _at;

            /// <summary>The PC whose window shows this one.</summary>
            public Pc Watcher;
            /// <summary>Whether a program here plays a tone.</summary>
            public volatile bool Plays;
            /// <summary>For how many blocks of 10 ms in a row the window here has
            /// been silent.</summary>
            public volatile int Silent = 1;

            /// <param name="old">Its Windows is older than version 2004 and has no
            /// loopback without PadForge.</param>
            public Pc(bool old)
            {
                _sound = new PcSound(() => new Loopback(this, false), () => new Loopback(this, false),
                    () => old ? throw new InvalidOperationException("Windows has no such loopback") : new Loopback(this, true), _here);
                _window = new WatchSound((take, changed) => _speaker = new RemotePlayWatchSoundTests.MadeUpSpeaker(take, changed), _here);
                _sender = new MediaSender(this, new MediaPlan
                {
                    Video = 96, Audio = 111, VideoSsrc = 1, AudioSsrc = 2,
                    VideoExtensions = new RtpExtensions(0, 0, 0, null), AudioExtensions = new RtpExtensions(0, 0, 0, null),
                }, new RateControl(8_000_000, 8_000_000));
            }

            /// <summary>Starts to send this PC's sound to the one that watches
            /// it.</summary>
            public void Send() => _sound.Listen(_sender, true, linked: true);

            public int MaxPacket => 1200;
            public void SendRtp(byte[] packet, int length) => Watcher._window.Put(new LinkSound(
                BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2)), BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)), packet[12..length]));
            public void SendRtcp(byte[] packet, int length) { }

            /// <summary>The next 10 ms of the output. Each loopback gets what
            /// Windows would give it.</summary>
            public void Mix()
            {
                float[] programs = new float[Block], all = new float[Block];
                if (Plays)
                    for (int i = 0; i < Block; i += 2, _at++) programs[i] = programs[i + 1] = Tone * MathF.Sin(2 * MathF.PI * 500 * _at / RtpOpus.SampleRate);
                bool silent = true;
                programs.CopyTo(all, 0);
                if (_speaker is { Gone: false } speaker)
                {
                    silent = speaker.Play() < Silence;
                    for (int i = 0; i < Block; i++) all[i] = Math.Clamp(all[i] + speaker.Block[i], -1, 1);
                }
                Silent = silent ? Silent + 1 : 0;
                lock (_loopbacks)
                    foreach (var loopback in _loopbacks) loopback.Heard.Add(loopback.WithoutPadForge ? programs : all);
            }

            /// <summary>Whether the one loopback that is open leaves PadForge
            /// out.</summary>
            public bool LeavesOutPadForge { get { lock (_loopbacks) return _loopbacks is [{ WithoutPadForge: true }]; } }

            public void Dispose()
            {
                _sound.Listen(_sender, false);
                _window.Dispose();
                Until(() => { lock (_loopbacks) return _loopbacks.Count == 0 && _speaker is not { Gone: false }; }, "something stays open");
                _sender.Dispose();
            }

            private sealed class Loopback : ISoundCapture
            {
                private readonly Pc _pc;
                public readonly BlockingCollection<float[]> Heard = new();

                public Loopback(Pc pc, bool withoutPadForge)
                {
                    (_pc, WithoutPadForge) = (pc, withoutPadForge);
                    lock (pc._loopbacks) pc._loopbacks.Add(this);
                }

                public bool Changed => false;
                public bool WithoutPadForge { get; }
                public long TakenAt { get; private set; }

                public ReadOnlySpan<float> Read(int millis)
                {
                    var sound = new List<float>();
                    for (; Heard.TryTake(out var block, millis); millis = 0) sound.AddRange(block);
                    TakenAt = MediaClock.Now;
                    return sound.ToArray();
                }

                public void Dispose() { lock (_pc._loopbacks) _pc._loopbacks.Remove(this); }
            }
        }

        /// <summary>PCs of which each one watches the one before it, and the
        /// first one the last.</summary>
        private sealed class Circle : IDisposable
        {
            public readonly Pc[] Pcs;
            private readonly Thread _outputs;
            private volatile bool _over;

            public Circle(int pcs, int old = 0)
            {
                Pcs = [.. Enumerable.Range(0, pcs).Select(i => new Pc(i < old))];
                for (int i = 0; i < pcs; i++) Pcs[i].Watcher = Pcs[(i + 1) % pcs];
                foreach (var pc in Pcs) pc.Send();
                _outputs = new Thread(() =>
                {
                    // An output that was held up does not play faster to make up for it.
                    for (long next = MediaClock.Now; !_over; next = Math.Max(next + 10 * Millisecond, MediaClock.Now - 50 * Millisecond))
                    {
                        while (MediaClock.Now < next) Thread.Sleep(1);
                        foreach (var pc in Pcs) pc.Mix();
                    }
                }) { IsBackground = true };
                _outputs.Start();
            }

            public void Dispose()
            {
                foreach (var pc in Pcs) pc.Dispose();
                _over = true;
                _outputs.Join();
            }
        }

        private static void Until(Func<bool> done, string what)
        {
            for (var clock = Stopwatch.StartNew(); !done(); Thread.Sleep(1)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), what);
        }

        /// <summary>A program plays a short tone. It ends as soon as the PC that
        /// watches has it in its window.</summary>
        private static void Play(Pc pc)
        {
            pc.Plays = true;
            Until(() => pc.Watcher.Silent == 0, "the PC that watches does not hear it");
            pc.Plays = false;
        }

        /// <summary>Two friends watch each other's PCs, or three do so in a ring.
        /// A short sound at one PC is heard at the PC that watches it, and then
        /// it is over everywhere. It never comes back to where it was made, and
        /// no third PC hears it.</summary>
        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        public void AShortSound_DoesNotGoRoundInACircle(int pcs)
        {
            using var circle = new Circle(pcs);
            Play(circle.Pcs[0]);
            Until(() => circle.Pcs.All(pc => pc.Silent > 200), "the sound does not end");

            Until(() => circle.Pcs.All(pc => pc.LeavesOutPadForge), "the sound of a window goes on to another PC");
            foreach (var pc in circle.Pcs)
            {
                var others = circle.Pcs.Where(p => p != pc.Watcher).Select(p => (Pc: p, p.Silent)).ToArray();
                Play(pc);
                Until(() => pc.Watcher.Silent > 50, "the sound does not end");
                Assert.All(others, o => Assert.True(o.Pc.Silent > o.Silent, "another PC heard it"));
            }
        }

        /// <summary>Windows before version 2004 cannot leave PadForge out. When
        /// one of the two PCs can, the sound ends all the same.</summary>
        [Fact]
        public void OnePcWithANewerWindows_EndsIt()
        {
            using var circle = new Circle(2, old: 1);
            Play(circle.Pcs[0]);
            Until(() => circle.Pcs.All(pc => pc.Silent > 200), "the sound does not end");
        }

        /// <summary>When neither can, a PC hears its own sound come back. That
        /// also shows that the circle in these tests is one.</summary>
        [Fact]
        public void BetweenTwoPcsWithAnOlderWindows_TheSoundComesBack()
        {
            using var circle = new Circle(2, old: 2);
            circle.Pcs[0].Plays = true;
            Until(() => circle.Pcs[0].Silent == 0, "it does not come back");
            circle.Pcs[0].Plays = false;
        }
    }
}
