using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>
    /// Another PC's sound on its way to this one's speaker. The speaker is made
    /// up, and the test takes out of it what a real one would play. Nothing is
    /// heard.
    /// </summary>
    public class RemotePlayWatchSoundTests
    {
        /// <summary>A speaker that plays when the test asks for it.</summary>
        internal sealed class MadeUpSpeaker(SpeakerTake take, Action changed, int channels = RtpOpus.Channels, string id = "") : ISpeaker
        {
            private volatile bool _changed, _unplugged;
            public volatile bool Gone;
            /// <summary>What it played last.</summary>
            public readonly float[] Block = new float[RtpOpus.FrameSamples * channels];

            public bool Changed => _changed;
            public bool Unplugged => _unplugged;
            public (string Id, string Name, int Channels) Output => (id, "", channels);

            /// <summary>What Windows does when the user picks another
            /// output.</summary>
            public void Leave()
            {
                _changed = true;
                changed();
            }

            /// <summary>Its plug is pulled.</summary>
            public void Unplug()
            {
                _unplugged = true;
                Leave();
            }

            /// <summary>Plays 10 ms. Returns the loudest sample.</summary>
            public float Play()
            {
                take(Block);
                return Block.Max(Math.Abs);
            }

            public void Dispose() => Gone = true;
        }

        /// <summary>The other PC plays a tone. Each <see cref="Next"/> is 10 ms
        /// of it.</summary>
        internal sealed class Tone
        {
            internal const float Loud = 0.5f;
            private readonly RtpOpus _opus;
            private readonly float[] _block = new float[RtpOpus.FrameSamples * RtpOpus.Channels];
            private int _at;

            public Tone(Action<ReadOnlyMemory<byte>, long> send) => _opus = new RtpOpus(send);

            public void Next()
            {
                for (int i = 0; i < RtpOpus.FrameSamples; i++, _at++)
                    _block[i * 2] = _block[i * 2 + 1] = Loud * MathF.Sin(2 * MathF.PI * 500 * _at / RtpOpus.SampleRate);
                _opus.Push(_block, MediaClock.Now);
            }
        }

        /// <summary>The sound of a watch with a made-up speaker, and the tone
        /// that comes for it.</summary>
        private sealed class Rig : IDisposable
        {
            private readonly Tone _tone;
            private ushort _number;
            private bool _begins = true;
            public readonly List<MadeUpSpeaker> Speakers = [];
            public readonly WatchSound Sound;
            public readonly PlayedHere Here;
            public volatile int NoOutput;
            public volatile bool Stops;
            /// <summary>A speaker was opened before the window had said that it
            /// plays.</summary>
            public volatile bool PlaysUnsaid;

            public Rig(PlayedHere here = null)
            {
                Here = here ?? new PlayedHere();
                Sound = new WatchSound((take, changed) =>
                {
                    if (!Here.Any) PlaysUnsaid = true;
                    if (NoOutput > 0) throw new InvalidOperationException("no output " + NoOutput--);
                    var speaker = new MadeUpSpeaker(take, changed);
                    lock (Speakers) Speakers.Add(speaker);
                    if (Stops) speaker.Leave();
                    return speaker;
                }, Here);
                _tone = new Tone((packet, _) =>
                {
                    Sound.Put(new LinkSound(_number++, packet.ToArray(), _begins));
                    _begins = false;
                });
            }

            public MadeUpSpeaker Last { get { lock (Speakers) return Speakers.LastOrDefault(); } }

            public int Opened { get { lock (Speakers) return Speakers.Count; } }

            public void Next() => _tone.Next();

            /// <summary>The other PC begins another stream, whose numbers have
            /// nothing to do with the former one's.</summary>
            public void Again(int apart) => (_number, _begins) = ((ushort)(_number + apart), true);

            /// <summary>Lets the tone come until the open speaker plays it this
            /// loudly.</summary>
            public void Hears(float loud) => Until(() =>
            {
                Next();
                return Last is { Gone: false } speaker && Math.Abs(speaker.Play() - loud) < 0.08f;
            }, $"the speaker does not play it at {loud}");

            public void Dispose()
            {
                Sound.Dispose();
                Until(() => Last?.Gone != false, "the speaker is still open");
            }
        }

        private static void Until(Func<bool> done, string what)
        {
            for (var clock = Stopwatch.StartNew(); !done(); Thread.Sleep(1)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), what);
        }

        /// <summary>The user hears the other PC, turns it down, and turns it off
        /// and on again. Off gives the speaker back.</summary>
        [Fact]
        public void TheOtherPcsSound_IsHeardAsLoudAsTheUserWants()
        {
            using var rig = new Rig();
            Assert.Equal((true, 1.0, 0), (rig.Sound.On, rig.Sound.Volume, rig.Opened));
            rig.Hears(Tone.Loud);
            rig.Sound.Volume = 0.5;
            rig.Hears(Tone.Loud / 2);
            rig.Sound.Volume = 0;
            rig.Hears(0);
            rig.Sound.Volume = 7;
            Assert.Equal(1, rig.Sound.Volume);
            rig.Hears(Tone.Loud);

            rig.Sound.On = false;
            Until(() => rig.Last.Gone, "the speaker is still open");
            int opened = rig.Opened;
            for (int i = 0; i < 50; i++) rig.Next();
            Assert.Equal(opened, rig.Opened);
            rig.Sound.On = true;
            rig.Hears(Tone.Loud);
        }

        /// <summary>The user plugs in a headset, or picks another output. The
        /// sound goes there, and the old output is closed.</summary>
        [Fact]
        public void AnotherOutput_IsFollowed()
        {
            using var rig = new Rig();
            rig.Hears(Tone.Loud);
            var first = rig.Last;
            first.Leave();
            Until(() =>
            {
                rig.Next();
                return first.Gone;
            }, "the old output is still open");
            rig.Hears(Tone.Loud);
        }

        /// <summary>The output is unplugged, and Windows has no other one for a
        /// moment. Nothing of the old one is heard any more, so it is closed at
        /// once, and the next one is found as soon as it is there.</summary>
        [Fact]
        public void AnUnpluggedOutput_IsLeftAtOnce()
        {
            using var rig = new Rig();
            TimeSpan Leaves(Action<MadeUpSpeaker> how)
            {
                rig.Hears(Tone.Loud);
                // One that was open for a moment alone may be broken, and is not hurried away from.
                for (var open = Stopwatch.StartNew(); open.Elapsed < TimeSpan.FromSeconds(1.1); Thread.Sleep(5)) rig.Next();
                var (speaker, clock) = (rig.Last, Stopwatch.StartNew());
                how(speaker);
                Until(() => speaker.Gone, "the old output is still open");
                return clock.Elapsed;
            }

            // Another program may hold this one up, so the quickest of five counts.
            var least = TimeSpan.MaxValue;
            for (int i = 0; i < 5 && least > TimeSpan.FromMilliseconds(100); i++)
                if (Leaves(speaker => speaker.Unplug()) is var took && took < least) least = took;
            Assert.True(least < TimeSpan.FromMilliseconds(100), $"it was open for {least.TotalMilliseconds} ms more");

            // The user picks another one. The old one goes on until that is ready.
            Assert.True(Leaves(speaker => speaker.Leave()) > TimeSpan.FromMilliseconds(190));

            rig.Hears(Tone.Loud);
            for (var open = Stopwatch.StartNew(); open.Elapsed < TimeSpan.FromSeconds(1.1); Thread.Sleep(5)) rig.Next();
            var (last, looks) = (rig.Last, Stopwatch.StartNew());
            rig.NoOutput = 4;
            last.Unplug();
            Until(() =>
            {
                rig.Next();
                return rig.Last != last;
            }, "no other output is opened");
            Assert.True(looks.Elapsed < TimeSpan.FromSeconds(3.5), $"four looks took {looks.Elapsed}"); // once a second they take four
            rig.Hears(Tone.Loud);
        }

        /// <summary>Windows stops a speaker when its output is unplugged, and also
        /// when the output's format is changed, or some while the user picks
        /// another one. Only the first is gone.</summary>
        [Theory]
        [InlineData(NAudio.CoreAudioApi.DeviceState.Active, false)]
        [InlineData(NAudio.CoreAudioApi.DeviceState.NotPresent, true)]
        [InlineData(NAudio.CoreAudioApi.DeviceState.Unplugged, true)]
        [InlineData(NAudio.CoreAudioApi.DeviceState.Disabled, true)]
        public void AStoppedOutput_IsGoneWhenWindowsSaysSo(NAudio.CoreAudioApi.DeviceState state, bool gone)
        {
            Assert.Equal(gone, Speaker.IsGone(() => state));
            Assert.True(Speaker.IsGone(() => throw new InvalidOperationException("the device is not there")));
        }

        /// <summary>A PC without an output has the picture alone. An output that
        /// comes later is found.</summary>
        [Fact]
        public void WithoutAnOutput_ItIsTriedAgain()
        {
            using var rig = new Rig { NoOutput = 2 };
            var clock = Stopwatch.StartNew();
            rig.Hears(Tone.Loud);
            Assert.Equal(0, rig.NoOutput);
            Assert.True(clock.Elapsed > TimeSpan.FromSeconds(1.9)); // not again and again at once
        }

        /// <summary>An output that opens and stops at once, such as one with a
        /// broken driver, is not opened again and again.</summary>
        [Fact]
        public void AnOutputThatStops_IsOpenedOnceASecond()
        {
            using var rig = new Rig { Stops = true };
            var clock = Stopwatch.StartNew();
            Until(() =>
            {
                rig.Next();
                return rig.Opened >= 3; // this thread may sleep past the third
            }, "the output is not tried again");
            Assert.True(clock.Elapsed > TimeSpan.FromSeconds(1.9));
        }

        /// <summary>Nothing comes from the other PC any more: it rests, or the
        /// watch is over. The speaker is not held for silence, and opens again
        /// with the next sound.</summary>
        [Fact]
        public void WithoutSound_TheSpeakerIsClosed()
        {
            using var rig = new Rig();
            rig.Hears(Tone.Loud);
            Until(() => rig.Last.Gone, "the speaker is still open");
            rig.Hears(Tone.Loud);
        }

        /// <summary>The connection dropped for a moment, and the other PC streams
        /// anew. By chance its numbers begin a little behind the former ones. The
        /// speaker is still open, and the sound is heard at once.</summary>
        [Fact]
        public void AnotherStream_IsHeardAtOnce()
        {
            using var rig = new Rig();
            rig.Hears(Tone.Loud);
            // What the decoder makes up in place of the missing sound fades away.
            Until(() => rig.Last.Play() == 0, "it plays without any sound");
            rig.Again(-20);
            float loudest = 0;
            for (int i = 0; i < 5; i++)
            {
                rig.Next();
                loudest = Math.Max(loudest, rig.Last.Play());
            }
            Assert.InRange(loudest, 0.2f, 0.6f);
        }

        /// <summary>What a window plays is left out of what a linked PC gets of
        /// this one. So the window says that it plays before its speaker is
        /// open, and also while the user picks another output that does not open
        /// at once. It takes that back when its speaker is closed: the user turns
        /// it off, or nothing comes any more.</summary>
        [Fact]
        public void TheWindow_SaysThatItPlaysForAsLongAsItsSpeakerMayBeOpen()
        {
            using var rig = new Rig();
            Assert.False(rig.Here.Any);
            rig.Hears(Tone.Loud);
            Assert.True(rig.Here.Any);

            var first = rig.Last;
            rig.NoOutput = 1;
            first.Leave();
            Until(() =>
            {
                rig.Next();
                Assert.True(rig.Here.Any);
                return rig.Last != first;
            }, "no other output is opened");
            Assert.False(rig.PlaysUnsaid);

            rig.Sound.On = false;
            Until(() => !rig.Here.Any, "it says that it plays while it is off");
            Assert.True(rig.Last.Gone);
            rig.Sound.On = true;
            rig.Hears(Tone.Loud);
            Assert.True(rig.Here.Any);
            Until(() => !rig.Here.Any, "it says that it plays while nothing comes");
            Assert.True(rig.Last.Gone);
        }

        /// <summary>Two windows show two PCs. One is closed, and the other one
        /// still plays.</summary>
        [Fact]
        public void OfTwoWindows_TheLastOneCounts()
        {
            var here = new PlayedHere();
            using (var stays = new Rig(here))
            {
                using (var goes = new Rig(here))
                {
                    goes.Hears(Tone.Loud);
                    stays.Hears(Tone.Loud);
                }
                for (int i = 0; i < 50; i++)
                {
                    stays.Next();
                    Assert.True(here.Any);
                    Thread.Sleep(1);
                }
            }
            Until(() => !here.Any, "it says that it plays after both are closed");
        }

        /// <summary>The test host opens no real output, whoever asks for
        /// one.</summary>
        [Fact]
        public void ARealSpeaker_IsNotOpenedHere()
        {
            Assert.True(AudioEndpointAccess.Refuses);
            Assert.Throws<InvalidOperationException>(() => Speaker.Open(_ => { }, () => { }));
        }
    }
}
