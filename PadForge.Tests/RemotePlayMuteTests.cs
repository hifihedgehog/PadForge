using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Tests
{
    /// <summary>
    /// Mute This PC While Streaming: the PC is mute while somebody watches, and
    /// after that it is as the user had it, whatever happened in between. The
    /// outputs and the settings file are made up here. No output of this PC is
    /// read or changed.
    /// </summary>
    public class RemotePlayMuteTests
    {
        private sealed class Output
        {
            internal bool Mute, Gone;
            /// <summary>Its loopback hears the sound before its mute.</summary>
            internal bool MutesItself = true;
            /// <summary>How many of the next questions it refuses.</summary>
            internal int Busy;
            /// <summary>It never lets itself be muted, or turned on
            /// again.</summary>
            internal bool KeepsSound, KeepsMute;
            /// <summary>It says yes to a mute and is still on after
            /// it.</summary>
            internal bool Deaf;
            /// <summary>It says no to a mute and is mute after it.</summary>
            internal bool Denies;
        }

        /// <summary>A PC with two outputs, and the PadForge that runs on
        /// it.</summary>
        private sealed class Pc
        {
            internal readonly Output Speakers = new(), Headphones = new();
            internal string Default = "speakers";
            internal bool Watched;
            /// <summary>What a save does. False when it fails.</summary>
            internal Func<bool> Saves = () => true;
            /// <summary>Whether those who listen can be taken past a
            /// mute.</summary>
            internal Func<bool> Passes = () => true;
            /// <summary>What the settings file has.</summary>
            internal string[] File = [];
            /// <summary>What was done, in its order.</summary>
            internal readonly List<string> Done = new();
            internal int Opened, Closed;
            internal MutedOutputs Muted;
            internal PcMute Mute;
            private readonly List<Seen> _open = new();
            private int _told;

            internal Pc() => Start();

            /// <summary>PadForge starts. Of the one before it only the settings
            /// file is left.</summary>
            internal void Start()
            {
                lock (_open) _open.Clear();
                (Opened, Closed) = (0, 0);
                Muted = new MutedOutputs(() => { });
                Muted.Add(File);
                Mute = new PcMute(() => Watched, Muted, Save, () => { Done.Add("asked to pass"); return Passes(); }, news => new Seen(this, news));
            }

            private bool Save()
            {
                if (!Saves()) return false;
                File = Muted.Ids;
                Done.Add("saved " + string.Join(" ", File));
                return true;
            }

            internal Output this[string id] => id == "speakers" ? Speakers : Headphones;

            /// <summary>Somebody starts to watch, or the last one
            /// stops.</summary>
            internal void Watch(bool on)
            {
                Watched = on;
                Settles();
            }

            /// <summary>Waits for one turn.</summary>
            internal void Turn() => Assert.True(Mute.Follow().Wait(10_000));

            /// <summary>Waits for a turn, and for those that its own changes
            /// bring.</summary>
            internal void Settles()
            {
                int told;
                do
                {
                    told = Volatile.Read(ref _told);
                    Turn();
                }
                while (told != Volatile.Read(ref _told));
            }

            /// <summary>Windows tells whoever has the outputs open.</summary>
            private void Tell(Func<Seen, bool> hears)
            {
                Seen[] open;
                lock (_open) open = [.. _open.Where(hears)];
                foreach (var seen in open)
                {
                    Interlocked.Increment(ref _told);
                    seen.News();
                }
            }

            /// <summary>The PC plays on another output from now.</summary>
            internal void Plays(string id)
            {
                Default = id;
                Tell(_ => true);
            }

            /// <summary>The user pulls the plug of the output the PC plays on,
            /// and it goes on on the other one.</summary>
            internal void Unplug(string id)
            {
                this[id].Gone = true;
                Plays(id == "speakers" ? "headphones" : "speakers");
            }

            internal void PlugIn(string id)
            {
                this[id].Gone = false;
                Tell(_ => true);
            }

            /// <summary>The user turns an output's sound off or on. Windows
            /// tells of the latter where somebody asked about the
            /// output.</summary>
            internal void UserMutes(string id, bool mute)
            {
                this[id].Mute = mute;
                if (!mute) Tell(seen => seen.Knows(id));
            }

            /// <summary>The outputs as one turn opened them.</summary>
            private sealed class Seen : IPcOutputs
            {
                private readonly Pc _pc;
                private readonly HashSet<string> _known = new();
                private bool _closed;
                internal readonly Action News;

                internal Seen(Pc pc, Action news)
                {
                    (_pc, News) = (pc, news);
                    pc.Opened++;
                    lock (pc._open) pc._open.Add(this);
                }

                internal bool Knows(string id) { lock (_known) return _known.Contains(id); }

                private Output Ask(string id)
                {
                    Assert.False(_closed);
                    var output = _pc[id];
                    if (output.Busy-- > 0) throw new InvalidOperationException("the output is not ready");
                    if (output.Gone) return null;
                    lock (_known) _known.Add(id);
                    return output;
                }

                public string Default => _pc.Default;
                public bool? IsMute(string id) => Ask(id)?.Mute;
                public bool MutesItself(string id) => Ask(id).MutesItself;

                public void SetMute(string id, bool on)
                {
                    var output = Ask(id);
                    if (on ? output.KeepsSound : output.KeepsMute) throw new InvalidOperationException("the output refuses");
                    _pc.Done.Add((on ? "muted " : "turned on ") + id);
                    if (on && output.Deaf) return;
                    if (on) output.Mute = true;
                    else _pc.UserMutes(id, false);
                    if (on && output.Denies) throw new InvalidOperationException("the output refuses");
                }

                public void Dispose()
                {
                    Assert.False(_closed);
                    _closed = true;
                    _pc.Closed++;
                    lock (_pc._open) _pc._open.Remove(this);
                }
            }
        }

        private static void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 10_000));

        // ─────────────────────────────────────────────
        //  While somebody watches
        // ─────────────────────────────────────────────

        /// <summary>The settings file names the output before it is mute, so no
        /// crash can leave one mute that nobody knows of. When nobody watches
        /// anymore, the sound is back and the output is off the
        /// record.</summary>
        [Fact]
        public void TheOutput_IsSavedAndThenMute()
        {
            var pc = new Pc();
            pc.Watch(true);
            Assert.Equal(new[] { "saved speakers", "muted speakers" }, pc.Done);
            Assert.Equal((true, false), (pc.Speakers.Mute, pc.Headphones.Mute));
            pc.Watch(false);
            Assert.Equal(new[] { "saved speakers", "muted speakers", "turned on speakers" }, pc.Done);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>A device leaves while the settings are still being saved for
        /// it. Its news has a turn of its own after this one.</summary>
        [Fact]
        public void ADeviceThatLeavesDuringTheSave_LeavesTheSoundOn()
        {
            var pc = new Pc();
            pc.Saves = () =>
            {
                pc.Watched = false;
                pc.Mute.Follow();
                return true;
            };
            pc.Watch(true);
            // The news brings its turn by itself. Settles, which asks for one, comes after that.
            Until(() => pc.Muted.Ids.Length == 0);
            pc.Settles();
            Assert.Contains("saved speakers", pc.Done);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>A settings file that cannot be written mutes nothing. The
        /// next news tries again.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WithoutTheSave_NothingIsMute(bool throws)
        {
            var pc = new Pc { Saves = () => throws ? throw new IOException("the disk is full") : false };
            pc.Watch(true);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
            pc.Saves = () => true;
            pc.Settles();
            Assert.Equal(new[] { "saved speakers", "muted speakers" }, pc.Done);
        }

        /// <summary>With the setting off, and with nobody there, no output is
        /// even looked at. While one may have to be turned on, they stay open
        /// for their news, and are closed after that.</summary>
        [Fact]
        public void TheOutputs_AreOpenOnlyWhileTheyMatter()
        {
            var pc = new Pc();
            pc.Settles();
            Assert.Equal(0, pc.Opened);
            pc.Watch(true);
            Assert.Equal(1, pc.Opened - pc.Closed);
            pc.Watch(false);
            Assert.Equal(pc.Opened, pc.Closed);
        }

        // ─────────────────────────────────────────────
        //  The user's own mute
        // ─────────────────────────────────────────────

        /// <summary>The user turns the sound on while somebody watches. It stays
        /// on, and when they turn it off after that, it stays off. The next
        /// visit is another one.</summary>
        [Fact]
        public void WhatTheUserTurnsOn_IsTheirs()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.UserMutes("speakers", false);
            Until(() => pc.Muted.Ids.Length == 0);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);

            pc.UserMutes("speakers", true);
            pc.Watch(false);
            Assert.True(pc.Speakers.Mute);

            pc.UserMutes("speakers", false);
            pc.Watch(true);
            Assert.True(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>The PC was mute before. It stays so, and PadForge writes
        /// nothing down. When the user turns the sound on meanwhile, it stays on
        /// too.</summary>
        [Fact]
        public void WhatWasMuteBefore_IsTheUsers()
        {
            var pc = new Pc { Speakers = { Mute = true } };
            pc.Watch(true);
            Assert.True(pc.Opened > 0);
            pc.Watch(false);
            Assert.True(pc.Speakers.Mute);

            pc.Watch(true);
            pc.UserMutes("speakers", false);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.Empty(pc.Done);
        }

        // ─────────────────────────────────────────────
        //  Another output
        // ─────────────────────────────────────────────

        /// <summary>Headphones are plugged in while somebody watches: the
        /// speakers have their sound back and the headphones are mute. The other
        /// way round when they are gone again.</summary>
        [Fact]
        public void TheOutputThePcPlaysOn_IsTheMuteOne()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
            Assert.Equal(new[] { "headphones" }, pc.Muted.Ids);

            pc.Plays("speakers");
            Until(() => pc.Speakers.Mute);
            pc.Settles();
            Assert.False(pc.Headphones.Mute);
            pc.Watch(false);
            Assert.Equal((false, false), (pc.Speakers.Mute, pc.Headphones.Mute));
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>The user turned the sound of the speakers on. The headphones
        /// they plug in after that are mute all the same.</summary>
        [Fact]
        public void TheUsersChange_CountsForOneOutput()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.UserMutes("speakers", false);
            Until(() => pc.Muted.Ids.Length == 0);
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
            pc.Plays("speakers");
            Until(() => !pc.Headphones.Mute);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>The mute headphones are unplugged, and the speakers are mute
        /// in their place. Nobody watches anymore when the headphones are
        /// plugged in again. They have their sound then.</summary>
        [Fact]
        public void AnUnpluggedOutput_HasItsSoundWhenItIsBack()
        {
            var pc = new Pc { Default = "headphones" };
            pc.Watch(true);
            pc.Unplug("headphones");
            Until(() => pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
            Assert.Equal(new[] { "headphones" }, pc.Muted.Ids);

            pc.PlugIn("headphones");
            Until(() => !pc.Headphones.Mute);
            pc.Settles();
            Assert.Empty(pc.Muted.Ids);
            Assert.Equal(pc.Opened, pc.Closed);
        }

        /// <summary>The mute headphones are unplugged and plugged in again while
        /// somebody watches, and they come back with their sound on. The user
        /// did not do that, so they are mute again.</summary>
        [Fact]
        public void AnOutputThatComesBackWithItsSoundOn_IsMuteAgain()
        {
            var pc = new Pc { Default = "headphones" };
            pc.Watch(true);
            pc.Unplug("headphones");
            Until(() => pc.Speakers.Mute);
            pc.Headphones.Mute = false;
            pc.PlugIn("headphones");
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>A PC without any output has nothing to mute. The first one
        /// that is plugged in is mute.</summary>
        [Fact]
        public void APcWithoutAnOutput_MutesTheFirstOne()
        {
            var pc = new Pc { Default = null };
            pc.Watch(true);
            Assert.Empty(pc.Done);
            pc.Plays("speakers");
            Until(() => pc.Speakers.Mute);
        }

        // ─────────────────────────────────────────────
        //  The end, and the start after it
        // ─────────────────────────────────────────────

        /// <summary>The power went off while the PC was mute. The next start
        /// turns it on.</summary>
        [Fact]
        public void AfterACrash_TheNextStartTurnsItOn()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.Watched = false;
            pc.Start();
            Assert.Equal(new[] { "speakers" }, pc.Muted.Ids);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>Somebody watches as soon as PadForge is back. The PC is not
        /// taken for one that the user muted, and has its sound in the end. When
        /// the user turned the sound on before that start, this visit is another
        /// one and mutes the PC.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AfterACrash_TheNextVisitEndsWithTheSoundOn(bool turnedOn)
        {
            var pc = new Pc();
            pc.Watch(true);
            if (turnedOn) pc.Speakers.Mute = false;
            pc.Start();
            pc.Settles();
            Assert.True(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>The same, and the user turns the sound on during that visit.
        /// It stays on.</summary>
        [Fact]
        public void AfterACrash_WhatTheUserTurnsOnIsTheirs()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.Start();
            pc.Settles();
            pc.UserMutes("speakers", false);
            Until(() => pc.Muted.Ids.Length == 0);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>The user turned the sound on before the next start. It is no
        /// longer PadForge's, so a later mute of the user's stays.</summary>
        [Fact]
        public void AfterACrash_WhatIsOnIsForgotten()
        {
            var pc = new Pc { File = ["speakers", "headphones"], Headphones = { Gone = true } };
            pc.Start();
            pc.Settles();
            Assert.Empty(pc.Done);
            // The headphones may still be mute.
            Assert.Equal(new[] { "headphones" }, pc.Muted.Ids);
        }

        /// <summary>PadForge ends while somebody watches. The sound is on when
        /// the end goes on, and nothing mutes it after that.</summary>
        [Fact]
        public void AtTheEnd_TheSoundIsOn()
        {
            var pc = new Pc();
            pc.Watch(true);
            Assert.True(pc.Speakers.Mute);
            pc.Mute.End();
            Assert.False(pc.Speakers.Mute);
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>PadForge ends while the settings are being saved for a
        /// mute. That mute never comes.</summary>
        [Fact]
        public void AnEndDuringTheSave_MutesNothing()
        {
            var pc = new Pc();
            pc.Saves = () =>
            {
                pc.Mute.End();
                return true;
            };
            pc.Watch(true);
            Assert.Equal(new[] { "saved speakers" }, pc.Done);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        // ─────────────────────────────────────────────
        //  Outputs that refuse
        // ─────────────────────────────────────────────

        /// <summary>An output that was just plugged in is not ready at once. The
        /// same turn asks it again.</summary>
        [Fact]
        public void AnOutputThatIsNotReady_IsAskedAgain()
        {
            var pc = new Pc { Speakers = { Busy = 3 }, Watched = true };
            pc.Turn();
            Assert.True(pc.Speakers.Mute);
            pc.Speakers.Busy = 3;
            pc.Watched = false;
            pc.Turn();
            Assert.False(pc.Speakers.Mute);
        }

        /// <summary>An output drops out while the settings are saved for it, and
        /// PadForge cannot even tell whether it is mute. It is not taken for one
        /// that the user turned on.</summary>
        [Fact]
        public void AnOutputThatDropsOutDuringTheSave_IsMuteAfterAll()
        {
            var pc = new Pc();
            pc.Saves = () =>
            {
                pc.Saves = () => true;
                pc.Speakers.Busy = 2;
                return true;
            };
            pc.Watch(true);
            Assert.True(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>One that cannot be muted keeps its sound, and nothing of it
        /// is left in the record. One that says yes and stays on is tried once
        /// in a visit, since each try writes the settings file.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnOutputThatCannotBeMuted_IsLeftAsItIs(bool deaf)
        {
            var pc = new Pc { Speakers = { KeepsSound = !deaf, Deaf = deaf } };
            pc.Watch(true);
            Assert.Contains("saved speakers", pc.Done);
            Assert.False(pc.Speakers.Mute);
            pc.Settles();
            Assert.Empty(pc.Muted.Ids);
            if (deaf) Assert.Equal(new[] { "saved speakers", "muted speakers" }, pc.Done);
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
        }

        /// <summary>One says yes and is mute only a moment later. It is on
        /// record meanwhile, so its sound comes back too.</summary>
        [Fact]
        public void AnOutputThatIsMuteLater_HasItsSoundBack()
        {
            var pc = new Pc { Speakers = { Deaf = true } };
            pc.Watch(true);
            pc.Speakers.Mute = true;
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>One says no and is mute all the same. It stays on record, so
        /// its sound comes back too.</summary>
        [Fact]
        public void AnOutputThatRefusesAndIsMute_HasItsSoundBack()
        {
            var pc = new Pc { Speakers = { Denies = true } };
            pc.Watch(true);
            Assert.True(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>An output that does not let itself be turned on stays on
        /// record until it does. The others have their sound
        /// meanwhile.</summary>
        [Fact]
        public void AnOutputThatStaysMute_StaysOnRecord()
        {
            var pc = new Pc();
            pc.Watch(true);
            pc.Speakers.KeepsMute = true;
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
            pc.Watch(false);
            Assert.False(pc.Headphones.Mute);
            Assert.Equal(new[] { "speakers" }, pc.Muted.Ids);
            pc.Speakers.KeepsMute = false;
            pc.Settles();
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        // ─────────────────────────────────────────────
        //  Whoever listens hears on
        // ─────────────────────────────────────────────

        /// <summary>An output that Windows mutes is silent for the devices too.
        /// They go over to a sound that hears past the mute first. An output
        /// that mutes itself needs none of it.</summary>
        [Theory]
        [InlineData(false, "asked to pass, saved speakers, muted speakers")]
        [InlineData(true, "saved speakers, muted speakers")]
        public void ThoseWhoListen_PassTheMuteFirst(bool mutesItself, string done)
        {
            var pc = new Pc { Speakers = { MutesItself = mutesItself } };
            pc.Watch(true);
            Assert.Equal(done, string.Join(", ", pc.Done));
        }

        /// <summary>Windows before version 2004 has no such sound. The PC is not
        /// muted then, the settings file is not written for it, and that is
        /// asked once in a visit. The headphones mute themselves, so they are
        /// mute there too.</summary>
        [Fact]
        public void WithoutAWayPastIt_NothingIsMute()
        {
            var pc = new Pc { Passes = () => false, Speakers = { MutesItself = false } };
            pc.Watch(true);
            pc.Settles();
            Assert.Equal(new[] { "asked to pass" }, pc.Done);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
            pc.Plays("headphones");
            Until(() => pc.Headphones.Mute);
        }

        /// <summary>The PC's only output goes while the way past its mute is
        /// looked for, as when a display with speakers switches off. So there is
        /// none for the moment. The output is mute when it is back.</summary>
        [Fact]
        public void AnOutputThatGoesMeanwhile_IsMuteWhenItIsBack()
        {
            var pc = new Pc { Speakers = { MutesItself = false } };
            pc.Passes = () =>
            {
                (pc.Speakers.Gone, pc.Default) = (true, null);
                return false;
            };
            pc.Watch(true);
            Assert.Equal(new[] { "asked to pass" }, pc.Done);
            pc.Passes = () => true;
            pc.Default = "speakers";
            pc.PlugIn("speakers");
            pc.Settles();
            Assert.True(pc.Speakers.Mute);
            pc.Watch(false);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>Somebody starts to watch while the PC's output still opens,
        /// which takes a Bluetooth headset a second and more. The sound's thread
        /// takes nothing over until it has. Once it has, the PC is mute, without
        /// any other news.</summary>
        [Fact]
        public void AWayPastThatComesLate_IsTriedAgain()
        {
            var heard = new RemotePlaySoundTests.MadeUpPc();
            using var opens = new ManualResetEventSlim();
            int tries = 0;
            heard.Opening = (what, _) =>
            {
                if (what == RemotePlaySoundTests.MadeUpPc.Output) opens.Wait(10_000);
                else if (Interlocked.Increment(ref tries) == 2) opens.Set();
            };
            using var sender = new MediaSender(new RemotePlayPictureTests.NoPath(), new MediaPlan { Video = 96, Audio = 111, VideoSsrc = 1, AudioSsrc = 2 }, new RateControl(8_000_000, 8_000_000));
            heard.Sound.Listen(sender, true);
            heard.Has(RemotePlaySoundTests.MadeUpPc.Output);
            var pc = new Pc { Speakers = { MutesItself = false }, Passes = heard.Sound.PassMute };
            pc.Watch(true);
            bool mute = pc.Speakers.Mute;
            opens.Set();
            pc.Watch(false);
            heard.Sound.Listen(sender, false);
            Until(() => heard.Captures.Split(' ').All(c => c[0] == '['));
            Assert.True(mute);
            Assert.InRange(tries, 2, 5);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
        }

        /// <summary>A way that never comes to it leaves the sound on, and the
        /// next news tries again.</summary>
        [Fact]
        public void AWayPastThatBreaks_IsTriedWithTheNextNews()
        {
            var pc = new Pc { Speakers = { MutesItself = false }, Passes = () => throw new InvalidOperationException("the output was unplugged") };
            pc.Watch(true);
            Assert.All(pc.Done, done => Assert.Equal("asked to pass", done));
            Assert.InRange(pc.Done.Count, 2, 5);
            Assert.False(pc.Speakers.Mute);
            Assert.Empty(pc.Muted.Ids);
            pc.Passes = () => true;
            pc.Settles();
            Assert.True(pc.Speakers.Mute);
        }

        /// <summary>This test host opens none of the PC's outputs.</summary>
        [Fact]
        public void TheTestHost_ChangesNoOutput() => Assert.Throws<InvalidOperationException>(() => PcOutputs.Open(() => { }));
    }
}
