using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine.Privacy;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;

namespace PadForge.Tests
{
    /// <summary>
    /// Who may watch this PC with Remote Play: the card and its answers, what
    /// is remembered, the wait after a no, a session that drops and comes
    /// back, its picture, the pause, and who may have a pad. Every deadline runs
    /// on a clock the test turns.
    /// </summary>
    public class RemotePlaySessionsTests
    {
        private const string Phone = "192.168.1.30", Other = "192.168.1.31";

        /// <summary>Remote Play with a clock, one phone's key and the news each
        /// line heard.</summary>
        private sealed class Rig
        {
            public readonly TurnedClock Clock = new();
            public readonly RemotePlayStore Store;
            public readonly RemotePlaySessions Sessions;
            public readonly string Key = WebSecrets.New();
            public int Changes, Pauses;

            public Rig(bool on = true)
            {
                Store = new RemotePlayStore(Clock);
                Sessions = new RemotePlaySessions(Store, Clock) { On = on };
                Sessions.Changed += (_, _) => Changes++;
                Sessions.PauseChanged += (_, _) => Pauses++;
            }

            public RemotePlayLine Ask(string key = null, string resume = null, string from = Phone, string name = "Pixel 8", string pad = null, bool plain = false)
                => Sessions.Ask(new RemotePlayAsk(name, from, key, Resume: resume, Pad: pad, Plain: plain));

            /// <summary>The phone with the key, allowed. <paramref name="remember"/>
            /// is the card's box.</summary>
            public RemotePlayLine Allowed(bool remember = false)
            {
                var line = Ask(Key);
                Assert.True(Sessions.Answer(Entry.Id, true, remember));
                Assert.Equal(RemotePlayState.Allowed, News(line).State);
                return line;
            }

            public RemotePlayEntry Entry => Assert.Single(Sessions.Entries);
        }

        /// <summary>The last thing a line heard. Every earlier one is read
        /// too.</summary>
        internal static RemotePlayNews News(RemotePlayLine line)
        {
            RemotePlayNews last = null;
            while (line.News.TryRead(out var news)) last = news;
            Assert.NotNull(last);
            return last;
        }

        private static void Ended(RemotePlayLine line, RemotePlayEnd why, double seconds = 0)
        {
            var news = News(line);
            Assert.Equal(why, news.End);
            Assert.Equal(seconds, news.Left.TotalSeconds);
            Assert.Null(news.Pad);
            Assert.True(line.News.Completion.IsCompleted);
        }

        private static bool Quiet(RemotePlayLine line) => !line.News.TryPeek(out _);

        // ─────────────────────────────────────────────
        //  The card
        // ─────────────────────────────────────────────

        /// <summary>A phone nobody decided for waits on a card for a minute
        /// and has no pad. Allow starts it and gives it one.</summary>
        [Fact]
        public void ANewPhone_WaitsOnACard_AndAllowStartsIt()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            var asked = News(line);
            Assert.Equal((RemotePlayState.Waiting, 60.0), (asked.State.Value, asked.Left.TotalSeconds));
            Assert.Null(asked.Pad);
            Assert.False(string.IsNullOrEmpty(asked.Resume));
            Assert.Equal(("Pixel 8", Phone, RemotePlayState.Waiting, true), (rig.Entry.Name, rig.Entry.Address, rig.Entry.State, rig.Entry.CanRemember));
            Assert.Empty(rig.Store.Devices);

            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false));
            var allowed = News(line);
            Assert.Equal(RemotePlayState.Allowed, allowed.State);
            Assert.Equal(rig.Store.Devices.Single().Id, allowed.Pad);
            Assert.Equal(asked.Resume, allowed.Resume);
            Assert.Equal(rig.Clock.Now, rig.Entry.Started);
            // The card is gone: its buttons do nothing any more.
            Assert.False(rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: true));
            Assert.Equal(2, rig.Changes);
        }

        /// <summary>Allow alone: the phone is known, keeps its pad, and is
        /// asked for again next time. Allow with the box: it starts at
        /// once.</summary>
        [Fact]
        public void AllowAsksAgainNextTime_AndAlwaysDoesNot()
        {
            var rig = new Rig();
            rig.Sessions.Leave(rig.Allowed());
            string pad = rig.Store.Devices.Single().Id;
            Assert.Equal(RemotePlayPermission.Ask, rig.Store.Devices.Single().Permission);

            var again = rig.Ask(rig.Key);
            var waiting = News(again);
            Assert.Equal((RemotePlayState.Waiting, pad), (waiting.State.Value, waiting.Pad));
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: true);
            rig.Sessions.Leave(again);

            var third = rig.Ask(rig.Key);
            Assert.Equal((RemotePlayState.Allowed, pad), (News(third).State.Value, rig.Entry.DeviceId));
            Assert.Equal(RemotePlayPermission.Always, rig.Store.Devices.Single().Permission);
            Assert.Equal(rig.Clock.Now, rig.Store.Devices.Single().LastWatched);
        }

        /// <summary>A known phone goes by what its page calls it now: the user
        /// typed a name there, or the page tells the kind of phone better than
        /// it did. Safari forgets a typed name, so the kind alone does not take
        /// its place. The list and the pad have the same name, and coming back
        /// under it writes no more than when the phone watched.</summary>
        [Fact]
        public void AKnownPhone_GoesByWhatItsPageCallsItNow()
        {
            var rig = new Rig();
            rig.Sessions.Leave(rig.Allowed(remember: true));
            string id = rig.Store.Devices.Single().Id;
            void Is(string name)
            {
                Assert.Equal((id, name), (rig.Entry.DeviceId, rig.Entry.Name));
                Assert.Equal((id, name), (rig.Store.Devices.Single().Id, rig.Store.Devices.Single().Name));
                Assert.Equal(name, rig.Sessions.OpenPad(id, rig.Key).Name);
            }
            foreach (var (says, name) in new[]
                     {
                         ("iPad", "iPad"), ("iPhone", "iPhone"), ("Sam (iPhone)", "Sam (iPhone)"), ("iPhone", "Sam (iPhone)"), ("", "Sam (iPhone)"),
                         (null, "Sam (iPhone)"), ("Ann (iPhone)", "Ann (iPhone)"), ("Ann", "Ann"), ("iPad", "iPad"),
                     })
            {
                var line = rig.Ask(rig.Key, name: says);
                Assert.Equal(RemotePlayState.Allowed, News(line).State);
                Is(name);
                rig.Sessions.Leave(line);
            }
            Assert.Equal(RemotePlayPermission.Always, rig.Store.Devices.Single().Permission);

            // The page is loaded again while it watches.
            rig.Ask(rig.Key, name: "iPad");
            var loaded = rig.Ask(rig.Key, name: "iPhone");
            Is("iPhone");
            rig.Sessions.Leave(loaded);

            int written = 0;
            rig.Store.Changed += (_, _) => written++;
            rig.Ask(rig.Key, name: "iPhone");
            Assert.Equal(1, written);
        }

        /// <summary>Don't Allow with the box: the phone is refused from then
        /// on with no card, also after a restart. It keeps the name it was
        /// refused by.</summary>
        [Fact]
        public void NeverShowsNoCard()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: true);
            Ended(line, RemotePlayEnd.Refused, 30);
            rig.Clock.Turn(TimeSpan.FromDays(3));
            int changes = rig.Changes;
            Ended(rig.Ask(rig.Key, name: "Sam's iPhone"), RemotePlayEnd.Blocked);
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal(changes, rig.Changes);
            Assert.Equal("Pixel 8", rig.Store.Devices.Single().Name);
        }

        /// <summary>Over plain HTTP a page has no key. The box is not offered,
        /// and an answer that sets it anyway keeps nothing.</summary>
        [Fact]
        public void WithoutAKey_NothingIsKept()
        {
            var rig = new Rig();
            var line = rig.Ask(pad: "p0123456789abcdef");
            Assert.False(rig.Entry.CanRemember);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: true);
            Assert.Equal("p0123456789abcdef", News(line).Pad);
            Assert.Empty(rig.Store.Devices);
            rig.Sessions.Leave(line);
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask()).State);
        }

        /// <summary>The name a page with no key gives its pad is taken only
        /// when it is one PadForge's page could have made.</summary>
        [Theory]
        [InlineData("p0123456789abcdef", true)]
        [InlineData("A-b_9", true)]
        [InlineData("", false)]
        [InlineData("p 1", false)]
        [InlineData("p/1", false)]
        [InlineData("p1234567890123456789012345678901234567890", false)]
        public void APagesOwnPadName_IsChecked(string name, bool taken)
        {
            var rig = new Rig();
            var line = rig.Ask(pad: name);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            string pad = News(line).Pad;
            Assert.Equal(taken, pad == name);
            Assert.InRange(pad.Length, 1, RemotePlaySessions.LongestName);
        }

        /// <summary>A card nobody answers goes after its minute. The first
        /// time costs the phone nothing, since the user may only have been
        /// away.</summary>
        [Fact]
        public void ACardNobodyAnswers_GoesAfterAMinute()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            News(line);
            rig.Clock.Turn(59);
            Assert.True(Quiet(line));
            rig.Clock.Turn(1);
            Ended(line, RemotePlayEnd.NoAnswer);
            Assert.Empty(rig.Sessions.Entries);
            var second = rig.Ask(rig.Key);
            Assert.Equal(RemotePlayState.Waiting, News(second).State);
            rig.Clock.Turn(60);
            Ended(second, RemotePlayEnd.NoAnswer, 60);
            Ended(rig.Ask(rig.Key), RemotePlayEnd.TooSoon, 60);
        }

        /// <summary>Each no doubles the wait before the same address gets
        /// another card, from 30 seconds to 32 minutes, whatever key the page
        /// brings. Another address is not held up.</summary>
        [Fact]
        public void EachNo_DoublesTheWait()
        {
            var rig = new Rig();
            foreach (int wait in new[] { 30, 60, 120, 240, 480, 960, 1920, 1920 })
            {
                var line = rig.Ask(WebSecrets.New());
                Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false));
                Ended(line, RemotePlayEnd.Refused, wait);
                rig.Clock.Turn(wait - 1);
                Ended(rig.Ask(WebSecrets.New()), RemotePlayEnd.TooSoon, 1);
                var other = rig.Ask(WebSecrets.New(), from: Other);
                Assert.Equal(RemotePlayState.Waiting, News(other).State);
                rig.Sessions.Leave(other);
                rig.Clock.Turn(1);
            }
        }

        /// <summary>An hour after its last wait an address starts at 30 seconds
        /// again, and an Allow clears it at once.</summary>
        [Fact]
        public void TheNoesAreForgotten()
        {
            var rig = new Rig();
            void No(double wait)
            {
                var line = rig.Ask(rig.Key);
                rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
                Ended(line, RemotePlayEnd.Refused, wait);
                rig.Clock.Turn(wait);
            }
            No(30);
            No(60);
            rig.Clock.Turn(RemotePlaySessions.NoLife);
            No(30);
            No(60);
            rig.Sessions.Leave(rig.Allowed());
            No(30);
        }

        /// <summary>A phone that is allowed always is not held up by an
        /// earlier no from its address.</summary>
        [Fact]
        public void AlwaysStartsWhileItsAddressWaits()
        {
            var rig = new Rig();
            rig.Sessions.Leave(rig.Allowed(remember: true));
            rig.Ask(WebSecrets.New());
            rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
            Assert.Equal(RemotePlayState.Allowed, News(rig.Ask(rig.Key)).State);
        }

        // ─────────────────────────────────────────────
        //  Connections that drop and come back
        // ─────────────────────────────────────────────

        /// <summary>A page that is loaded again takes its card over with the
        /// time it has left. The page it was is told so.</summary>
        [Fact]
        public void AReloadedPage_TakesItsCardOver()
        {
            var rig = new Rig();
            var first = rig.Ask(rig.Key);
            int id = rig.Entry.Id;
            rig.Clock.Turn(20);
            var second = rig.Ask(rig.Key);
            Ended(first, RemotePlayEnd.Replaced);
            Assert.Equal(40, News(second).Left.TotalSeconds);
            Assert.Equal(id, rig.Entry.Id);
            // The old line's drop, heard late, changes nothing.
            rig.Sessions.Lost(first);
            rig.Clock.Turn(11);
            rig.Sessions.Answer(id, allow: true, remember: false);
            Assert.Equal(RemotePlayState.Allowed, News(second).State);
        }

        /// <summary>Two phones that reach the plain address through one router
        /// have a card each, and each takes its own over.</summary>
        [Fact]
        public void TwoPhonesBehindOneAddress_HaveACardEach()
        {
            var rig = new Rig();
            var anna = rig.Ask(name: "Anna's phone", pad: "p1", plain: true);
            var ben = rig.Ask(name: "Ben's phone", pad: "p2", plain: true);
            Assert.Equal(new[] { "Anna's phone", "Ben's phone" }, rig.Sessions.Entries.Select(e => e.Name));
            var again = rig.Ask(name: "Anna's phone", pad: "p1", plain: true);
            Ended(anna, RemotePlayEnd.Replaced);
            rig.Sessions.Answer(rig.Sessions.Entries[0].Id, allow: true, remember: false);
            Assert.Equal((RemotePlayState.Allowed, RemotePlayState.Waiting), (News(again).State, News(ben).State));
        }

        /// <summary>A page that went away leaves its card for ten seconds, or
        /// for what is left of its minute.</summary>
        [Theory]
        [InlineData(5, 10)]
        [InlineData(55, 5)]
        public void ACardWhosePageWentAway_GoesSoon(double after, double left)
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            rig.Clock.Turn(after);
            rig.Sessions.Lost(line);
            rig.Clock.Turn(left - 1);
            Assert.Equal(RemotePlayState.Waiting, rig.Entry.State);
            rig.Clock.Turn(1);
            Assert.Empty(rig.Sessions.Entries);
            // It was no answer, so it costs the phone nothing.
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask(rig.Key)).State);
        }

        /// <summary>Allow pressed while the page loads again: the picture waits
        /// for it.</summary>
        [Fact]
        public void AllowWhileThePageReloads_WaitsForIt()
        {
            var rig = new Rig();
            rig.Sessions.Lost(rig.Ask(rig.Key));
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false));
            Assert.Equal(RemotePlayState.Interrupted, rig.Entry.State);
            Assert.Equal(RemotePlayState.Allowed, News(rig.Ask(rig.Key)).State);
        }

        /// <summary>An allowed picture whose connection dropped comes back with
        /// no card, by the phone's key or by the token its page holds. After
        /// two minutes it is over.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ADroppedPicture_ComesBackWithNoCard(bool key)
        {
            var rig = new Rig();
            var line = key ? rig.Allowed() : rig.Ask();
            if (!key) rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            string token = key ? null : News(line).Resume;
            var started = rig.Entry.Started;
            RemotePlayLine Back() => rig.Ask(key ? rig.Key : null, token);

            rig.Sessions.Lost(line);
            Assert.Equal(RemotePlayState.Interrupted, rig.Entry.State);
            rig.Clock.Turn(119);
            line = Back();
            Assert.Equal(RemotePlayState.Allowed, News(line).State);
            Assert.Equal(started, rig.Entry.Started);
            // It is live again: the two minutes no longer run.
            rig.Clock.Turn(600);
            Assert.Equal(RemotePlayState.Allowed, rig.Entry.State);

            rig.Sessions.Lost(line);
            rig.Clock.Turn(120);
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal(RemotePlayState.Waiting, News(Back()).State);
        }

        /// <summary>A phone with no key at the same address, with another
        /// page's token or none, does not get the picture that
        /// dropped.</summary>
        [Fact]
        public void SomebodyElse_DoesNotGetADroppedPicture()
        {
            var rig = new Rig();
            var line = rig.Ask();
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            rig.Sessions.Lost(line);
            foreach (string token in new[] { null, "", WebSecrets.New() })
            {
                var other = rig.Ask(resume: token);
                Assert.Equal(RemotePlayState.Waiting, News(other).State);
                rig.Sessions.Leave(other);
            }
            Assert.Equal(RemotePlayState.Interrupted, rig.Entry.State);
        }

        /// <summary>Over plain HTTP others on the network can read a page's
        /// token. From another address it brings them no picture and no card,
        /// and by the other of the PC's two addresses neither.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void APagesToken_CountsForItsOwnDevice(bool allowed, bool elsewhere)
        {
            var rig = new Rig();
            var line = rig.Ask(pad: "p1", plain: true);
            string token = News(line).Resume;
            if (allowed) rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            var other = elsewhere ? rig.Ask(resume: token, from: Other, plain: true) : rig.Ask(resume: token, plain: false);
            Assert.Equal(RemotePlayState.Waiting, News(other).State);
            Assert.Equal(2, rig.Sessions.Entries.Count);
            Assert.False(line.News.Completion.IsCompleted);
            // The page's own next line gets it, whatever name it brings.
            Assert.Equal(allowed ? RemotePlayState.Allowed : RemotePlayState.Waiting, News(rig.Ask(resume: token, pad: "p9", plain: true)).State);
            Assert.Equal(2, rig.Sessions.Entries.Count);
        }

        /// <summary>The same phone in a second page takes the picture, and the
        /// first page hears why it ended.</summary>
        [Fact]
        public void ASecondPage_TakesThePicture()
        {
            var rig = new Rig();
            var first = rig.Allowed();
            var second = rig.Ask(rig.Key);
            Ended(first, RemotePlayEnd.Replaced);
            Assert.Equal(RemotePlayState.Allowed, News(second).State);
            Assert.Single(rig.Sessions.Entries);
        }

        // ─────────────────────────────────────────────
        //  Limits
        // ─────────────────────────────────────────────

        /// <summary>Four devices watch at once, one whose connection dropped
        /// included, and three cards wait at once.</summary>
        [Fact]
        public void FourWatch_AndThreeCardsWait()
        {
            var rig = new Rig();
            var watching = new List<RemotePlayLine>();
            RemotePlayLine New(int n) => rig.Ask(WebSecrets.New(), from: "192.168.1." + (100 + n));
            int Waiting() => rig.Sessions.Entries.Last(e => e.State == RemotePlayState.Waiting).Id;
            for (int i = 0; i < 3; i++)
            {
                watching.Add(New(i));
                rig.Sessions.Answer(Waiting(), allow: true, remember: false);
            }
            var cards = Enumerable.Range(3, 3).Select(New).ToArray();
            Assert.All(cards, c => Assert.Equal(RemotePlayState.Waiting, News(c).State));
            Ended(New(6), RemotePlayEnd.Busy);

            rig.Sessions.Answer(Waiting(), allow: true, remember: false);
            Assert.Equal(RemotePlayState.Allowed, News(cards[2]).State);
            rig.Sessions.Lost(cards[2]);
            // The cards that wait stay, and no Allow makes a fifth.
            Ended(New(7), RemotePlayEnd.Full);
            rig.Sessions.Answer(Waiting(), allow: true, remember: false);
            Ended(cards[1], RemotePlayEnd.Full);
            Assert.Equal(4, rig.Sessions.Entries.Count(e => e.State != RemotePlayState.Waiting));

            rig.Sessions.Leave(watching[0]);
            Assert.Equal(RemotePlayState.Waiting, News(New(8)).State);
        }

        // ─────────────────────────────────────────────
        //  The user
        // ─────────────────────────────────────────────

        /// <summary>Stop ends the picture and the phone's pad, and leaves what
        /// it may do as it was. Stop and Block refuses it from then on. Both
        /// work on a card too.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void StopEndsThePicture_AndBlockKeepsItOut(bool block, bool card)
        {
            var rig = new Rig();
            rig.Sessions.Leave(rig.Allowed());
            var line = card ? rig.Ask(rig.Key) : rig.Allowed();
            var pad = rig.Sessions.OpenPad(rig.Store.Devices.Single().Id, rig.Key);
            Assert.NotNull(pad);
            Assert.True(rig.Sessions.Stop(rig.Entry.Id, block));
            Ended(line, block ? RemotePlayEnd.Blocked : RemotePlayEnd.Stopped);
            Assert.True(pad.Ended.IsCancellationRequested);
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal(block ? RemotePlayPermission.Never : RemotePlayPermission.Ask, rig.Store.Devices.Single().Permission);
            Assert.False(rig.Sessions.Stop(1));
        }

        /// <summary>A page whose connection had dropped when the user pressed
        /// Stop hears of it when it is back, also on a device that is always
        /// allowed. It does not take over what another page of the same phone
        /// watches since. Asked anew it is as any other.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void StopReachesAPageThatWasAway(bool always)
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            string word = News(line).Resume;
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: always);
            rig.Sessions.Lost(line);
            Assert.True(rig.Sessions.Stop(rig.Entry.Id));
            Ended(rig.Ask(rig.Key, word), RemotePlayEnd.Stopped);
            Assert.Empty(rig.Sessions.Entries);

            var other = rig.Ask(rig.Key);
            Assert.Equal(always ? RemotePlayState.Allowed : RemotePlayState.Waiting, News(other).State);
            if (!always) rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            while (other.News.TryRead(out _)) { }
            Ended(rig.Ask(rig.Key, word), RemotePlayEnd.Stopped);
            Assert.True(Quiet(other));
            Assert.Equal(RemotePlayState.Allowed, rig.Entry.State);
        }

        /// <summary>The words of stopped pages are not kept for ever: the last
        /// sixteen count.</summary>
        [Fact]
        public void TheWordsOfStoppedPages_AreFew()
        {
            var rig = new Rig();
            var words = new List<string>();
            for (int i = 0; i < 17; i++)
            {
                var line = rig.Ask(rig.Key);
                words.Add(News(line).Resume);
                rig.Sessions.Stop(rig.Entry.Id);
            }
            Ended(rig.Ask(rig.Key, words[1]), RemotePlayEnd.Stopped);
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask(rig.Key, words[0])).State);
        }

        /// <summary>Stop and Block works on a phone nothing is kept of
        /// yet.</summary>
        [Fact]
        public void BlockKeepsANewPhoneOut()
        {
            var rig = new Rig();
            rig.Ask(rig.Key);
            rig.Sessions.Stop(rig.Entry.Id, block: true);
            Ended(rig.Ask(rig.Key), RemotePlayEnd.Blocked);
        }

        /// <summary>A new access code stops what came by the plain address: a
        /// picture, one whose page is on its way back, and a card. The phone
        /// that came by the main address watches on.</summary>
        [Fact]
        public void WhatCameByThePlainAddress_StopsTogether()
        {
            var rig = new Rig();
            var own = rig.Allowed();
            RemotePlayLine Plain(string pad, bool allow)
            {
                var line = rig.Ask(from: Other, pad: pad, plain: true);
                if (allow) rig.Sessions.Answer(rig.Sessions.Entries.Last().Id, allow: true, remember: false);
                return line;
            }
            RemotePlayLine watches = Plain("p1", true), away = Plain("p2", true), waits = Plain("p3", false);
            string token = News(away).Resume;
            rig.Sessions.Lost(away);
            var picture = new Stream();
            Assert.True(rig.Sessions.Show(watches, picture));
            var pad = rig.Sessions.OpenPad("p1", null);
            rig.Sessions.StopPlain();
            Ended(watches, RemotePlayEnd.Stopped);
            Ended(waits, RemotePlayEnd.Stopped);
            Assert.Equal("end", picture.Told.Last());
            Assert.True(pad.Ended.IsCancellationRequested);
            Assert.Equal(RemotePlayState.Allowed, rig.Entry.State);
            Assert.True(Quiet(own));
            Ended(rig.Ask(resume: token, from: Other, plain: true), RemotePlayEnd.Stopped);
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask(from: Other, plain: true)).State);
        }

        /// <summary>Always, on a card or in the list, answers every card of
        /// that device, up to the number that may watch. A linked PC has one
        /// for each of its places. Never and Remove take them all
        /// away.</summary>
        [Fact]
        public void AlwaysAnswersEveryCardOfItsDevice()
        {
            RemotePlayLine Place(Rig rig, string viewer) => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            var rig = new Rig();
            RemotePlayLine tv = Place(rig, "tv"), phone = Place(rig, "phone");
            rig.Sessions.Answer(rig.Sessions.Entries[0].Id, allow: true, remember: true);
            Assert.Equal((RemotePlayState.Allowed, RemotePlayState.Allowed), (News(tv).State, News(phone).State));

            // Each of these cards came before the PC was kept.
            foreach (var act in new Action<string>[]
                     {
                         id => rig.Sessions.SetPermission(id, RemotePlayPermission.Always),
                         id => rig.Sessions.SetPermission(id, RemotePlayPermission.Never),
                         id => rig.Sessions.Forget(id),
                     })
            {
                rig = new Rig();
                (tv, phone) = (Place(rig, "tv"), Place(rig, "phone"));
                rig.Sessions.Answer(rig.Sessions.Entries[0].Id, allow: true, remember: false);
                Assert.Equal((RemotePlayState.Allowed, RemotePlayState.Waiting), (News(tv).State, News(phone).State));
                int changes = rig.Changes;
                act(rig.Store.Devices.Single().Id);
                Assert.Equal(changes + 1, rig.Changes);
                if (rig.Store.Devices.SingleOrDefault()?.Permission != RemotePlayPermission.Always) Assert.Empty(rig.Sessions.Entries);
                else Assert.Equal(RemotePlayState.Allowed, News(phone).State);
            }

            rig = new Rig();
            for (int i = 0; i < 3; i++) rig.Sessions.Answer(rig.Sessions.Ask(new RemotePlayAsk("P", "192.168.1." + i, WebSecrets.New())).Session.Id, true, false);
            (tv, phone) = (Place(rig, "tv"), Place(rig, "phone"));
            rig.Sessions.Answer(rig.Sessions.Entries[3].Id, allow: true, remember: true);
            Assert.Equal((RemotePlayState.Allowed, RemotePlayState.Waiting), (News(tv).State, News(phone).State));
        }

        /// <summary>Changing a kept phone to Never, or removing it, ends its
        /// picture and its pad. Every other change leaves them.</summary>
        [Fact]
        public void NeverAndRemove_EndWhatRuns()
        {
            foreach (bool remove in new[] { false, true })
            {
                var rig = new Rig();
                var line = rig.Allowed();
                string id = rig.Store.Devices.Single().Id;
                var pad = rig.Sessions.OpenPad(id, rig.Key);
                rig.Sessions.SetPermission(id, RemotePlayPermission.Always);
                rig.Sessions.SetPermission(id, RemotePlayPermission.Ask);
                Assert.True(Quiet(line));
                Assert.False(pad.Ended.IsCancellationRequested);
                if (remove) rig.Sessions.Forget(id);
                else rig.Sessions.SetPermission(id, RemotePlayPermission.Never);
                Ended(line, remove ? RemotePlayEnd.Stopped : RemotePlayEnd.Blocked);
                Assert.True(pad.Ended.IsCancellationRequested);
                Assert.Equal(remove ? 0 : 1, rig.Store.Devices.Count);
                Assert.Null(rig.Sessions.OpenPad(id, rig.Key));
                rig.Sessions.Forget("no such device");
            }
        }

        /// <summary>Off refuses everyone, and turning it off ends every picture,
        /// card and pad.</summary>
        [Fact]
        public void OffEndsEverything()
        {
            var off = new Rig(on: false);
            Ended(off.Ask(off.Key), RemotePlayEnd.Off);
            Assert.Equal(0, off.Changes);

            var rig = new Rig();
            var line = rig.Allowed(remember: true);
            var card = rig.Ask(WebSecrets.New(), from: Other);
            var pad = rig.Sessions.OpenPad(rig.Store.Devices.Single().Id, rig.Key);
            rig.Sessions.On = false;
            Ended(line, RemotePlayEnd.Off);
            Ended(card, RemotePlayEnd.Off);
            Assert.True(pad.Ended.IsCancellationRequested);
            Assert.Null(rig.Sessions.OpenPad(pad.Id, rig.Key));
            Ended(rig.Ask(rig.Key), RemotePlayEnd.Off);
            Assert.Equal(0, rig.Clock.Timers);
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        /// <summary>A linked PC with a television and a phone has two places
        /// that watch. Each has a card, a picture and picks of its own, and
        /// that PC keeps the picks. What the user decides holds for the whole
        /// PC.</summary>
        [Fact]
        public void TwoPlacesAtALinkedPc_WatchSideBySide()
        {
            const string Pc = "AB12";
            static RemotePlayView Pick(RemotePlayQuality quality) => new() { Quality = quality };
            var rig = new Rig();
            RemotePlayLine Ask(string viewer, RemotePlayQuality quality = RemotePlayQuality.Balanced, string resume = null)
                => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: Pc, Resume: resume, View: Pick(quality), Viewer: viewer));
            int Card() => rig.Sessions.Entries.Single(e => e.State == RemotePlayState.Waiting).Id;

            // Two cards. The same place asking again takes its own card over.
            RemotePlayLine tv = Ask("tv", RemotePlayQuality.Best), phone = Ask("phone", RemotePlayQuality.Fastest), again = Ask("phone", RemotePlayQuality.Fastest);
            Ended(phone, RemotePlayEnd.Replaced);
            Assert.Equal(2, rig.Sessions.Entries.Count);
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[0].Id, true, false));
            Assert.True(rig.Sessions.Answer(Card(), true, true));
            RemotePlayNews shown = News(tv), other = News(again);
            Assert.Equal((RemotePlayState.Allowed, RemotePlayQuality.Best), (shown.State, shown.View.Quality));
            Assert.Equal((RemotePlayState.Allowed, RemotePlayQuality.Fastest), (other.State, other.View.Quality));

            // One device is kept, with nobody's picks. A place that comes back brings its own.
            var device = Assert.Single(rig.Store.Devices);
            Assert.Equal((Pc, RemotePlayPermission.Always, new RemotePlayView().Quality), (device.Peer, device.Permission, device.View.Quality));
            var picture = new Stream();
            Assert.True(rig.Sessions.Show(tv, picture));
            rig.Sessions.Look(tv, _ => Pick(RemotePlayQuality.Balanced));
            rig.Sessions.Lost(tv);
            tv = Ask("tv", RemotePlayQuality.Fastest, shown.Resume);
            Assert.Equal(RemotePlayQuality.Fastest, News(tv).View.Quality);
            Assert.Equal(new[] { "Best", "Balanced", "Fastest" }, picture.Told);
            Assert.Equal(new RemotePlayView().Quality, Assert.Single(rig.Store.Devices).View.Quality);

            // A third place needs no card any more. A name that is none counts as the PC itself, and so does none.
            Assert.Equal(RemotePlayState.Allowed, News(Ask("tablet")).State);
            var whole = Ask(null);
            Assert.Equal(RemotePlayState.Allowed, News(whole).State);
            Assert.Equal(RemotePlayState.Allowed, News(Ask("no name/")).State);
            Ended(whole, RemotePlayEnd.Replaced);

            // Block means the PC.
            Assert.True(rig.Sessions.Stop(rig.Sessions.Entries[0].Id, block: true));
            Assert.Empty(rig.Sessions.Entries);
            Ended(tv, RemotePlayEnd.Blocked);
            Ended(again, RemotePlayEnd.Blocked);
            Ended(Ask("tv"), RemotePlayEnd.Blocked);
        }

        /// <summary>The pad of a place belongs to its own PC. It keeps the name
        /// it has there, or the place's, whether or not this PC keeps that PC,
        /// so two phones behind one PC never share one.</summary>
        [Fact]
        public void EachPlaceAtALinkedPc_KeepsItsOwnPad()
        {
            var rig = new Rig();
            RemotePlayLine Ask(string viewer, string pad) => rig.Sessions.Ask(new RemotePlayAsk("Phone", "Living Room", Peer: "AB12", Pad: pad, Viewer: viewer));
            RemotePlayLine one = Ask("one", "pad1"), two = Ask("two", null), third = Ask("three", "no name/");
            Assert.Equal(new[] { RemotePlayState.Waiting, RemotePlayState.Waiting, RemotePlayState.Waiting }, rig.Sessions.Entries.Select(e => e.State));
            for (int i = 0; i < 3; i++) Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[i].Id, true, remember: i == 2));
            Assert.Equal(("pad1", "two", "three"), (News(one).Pad, News(two).Pad, News(third).Pad));
            Assert.Single(rig.Store.Devices);
            // Now that the PC is kept, a place has its own from the start as well.
            rig.Sessions.StopAll();
            Assert.Equal(("pad1", "two"), (News(Ask("one", "pad1")).Pad, News(Ask("two", null)).Pad));
        }

        /// <summary>Whether a linked PC's controllers play here is what it said
        /// last, coming back after a dropped line as well.</summary>
        [Fact]
        public void ALinkedPcsWordOnItsControllers_IsItsLatest()
        {
            var rig = new Rig();
            RemotePlayLine Ask(bool controllers, string resume = null)
                => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Resume: resume, Viewer: "tv", Controllers: controllers));
            var line = Ask(true);
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, true, false));
            Assert.True(rig.Entry.Controllers);
            string token = News(line).Resume;
            rig.Sessions.Lost(line);
            Ask(false, token);
            Assert.Equal((RemotePlayState.Allowed, false), (rig.Entry.State, rig.Entry.Controllers));
        }

        /// <summary>Never on one place's card answers the other's.</summary>
        [Fact]
        public void NeverForOnePlace_IsNeverForItsPc()
        {
            var rig = new Rig();
            RemotePlayLine Ask(string viewer) => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            RemotePlayLine tv = Ask("tv"), phone = Ask("phone");
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[0].Id, false, true));
            Assert.Equal(RemotePlayEnd.Refused, News(tv).End);
            Ended(phone, RemotePlayEnd.Blocked);
            Assert.Empty(rig.Sessions.Entries);
        }

        /// <summary>What goes to a device. It writes down what it is
        /// told.</summary>
        private sealed class Stream : IRemotePlayStream
        {
            public readonly List<string> Told = new();
            public RemotePlayInput Input { get; } = new(new TouchOutput(_ => 0));
            public void See(RemotePlayView view) => Told.Add(view.Quality.ToString());
            public void Rest(bool on) => Told.Add(on ? "rest" : "go on");
            public void Fit(LinkStreamWish room) => Told.Add($"{room.Width}x{room.Height} at {room.Rate}");
            public void End() => Told.Add("end");
        }

        /// <summary>A device gets a picture once the user allowed it, on the
        /// line it has now. What it picks reaches the picture, which outlives a
        /// line that drops. Another picture for it ends the one before, and the
        /// late trouble of that one ends nothing.</summary>
        [Fact]
        public void APicture_GoesToADeviceThatMayWatch()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            Stream first = new(), second = new();
            Assert.False(rig.Sessions.MayWatch(null));
            Assert.False(rig.Sessions.MayWatch(line));
            Assert.False(rig.Sessions.Show(line, first));
            Assert.Empty(first.Told);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            Assert.True(rig.Sessions.Show(line, first));
            rig.Sessions.Look(line, v => v.With(Json("""{"quality":"best"}""")));
            rig.Sessions.Rest(line, true);
            rig.Sessions.Rest(line, false);
            rig.Sessions.Fit(line, new LinkStreamWish(0, 1152, 720, 60));
            Assert.Equal(new[] { "Balanced", "Best", "rest", "go on", "1152x720 at 60" }, first.Told);

            rig.Sessions.Lost(line);
            rig.Sessions.Rest(line, true);
            rig.Sessions.Fit(line, new LinkStreamWish(0, 1, 1, 1));
            rig.Sessions.Fit(null, new LinkStreamWish(0, 1, 1, 1));
            Assert.False(rig.Sessions.Show(line, second));
            Assert.Equal(5, first.Told.Count);
            var next = rig.Ask(rig.Key);
            Assert.Equal((false, true), (rig.Sessions.MayWatch(line), rig.Sessions.MayWatch(next)));
            rig.Sessions.Look(next, v => v.With(Json("""{"quality":"fastest"}""")));
            Assert.Equal("Fastest", first.Told.Last());

            Assert.True(rig.Sessions.Show(next, second));
            Assert.Equal((7, "end"), (first.Told.Count, first.Told.Last()));
            rig.Sessions.End(first, RemotePlayEnd.Failed);
            Assert.Equal(RemotePlayState.Allowed, rig.Entry.State);
            rig.Sessions.End(second, RemotePlayEnd.Unreachable);
            Ended(next, RemotePlayEnd.Unreachable);
            Assert.Equal(new[] { "Fastest", "end" }, second.Told);
            Assert.Empty(rig.Sessions.Entries);
        }

        /// <summary>The card proposes control of this PC to a browser whose page
        /// came over HTTPS. A linked PC's place stands for whoever sits there,
        /// and the plain address can be read on the network, so those start
        /// without. Until the answer nobody has it.</summary>
        [Fact]
        public void TheCard_ProposesControl_ToABrowserWithAKey()
        {
            var rig = new Rig();
            rig.Ask(rig.Key);
            rig.Ask(from: Other, pad: "p1", plain: true);
            rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Studio PC", Peer: "AB12"));
            Assert.Equal(new[] { true, false, false }, rig.Sessions.Entries.Select(e => e.Input));
            Assert.False(rig.Sessions.AnyInput);

            // The plain address can still be given it, for this one time.
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[1].Id, allow: true, remember: false, input: true));
            Assert.True(rig.Sessions.AnyInput);
            Assert.Empty(rig.Store.Devices);
            rig.Sessions.Stop(rig.Sessions.Entries[1].Id);
            rig.Ask(from: Other, pad: "p1", plain: true);
            Assert.False(rig.Sessions.Entries.Last().Input);
        }

        /// <summary>The answer is kept with the device, whether or not it may
        /// watch without asking. The next card proposes it again. A no says
        /// nothing about it.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheAnswer_IsTheDevicesLastWord(bool control)
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false, control));
            var allowed = News(line);
            Assert.Equal((RemotePlayState.Allowed, control), (allowed.State.Value, allowed.Input.Value));
            Assert.Equal((control, control, control), (rig.Entry.Input, rig.Sessions.AnyInput, rig.Store.Devices.Single().Input));

            rig.Sessions.Leave(line);
            Assert.False(rig.Sessions.AnyInput);
            rig.Ask(rig.Key);
            Assert.Equal((RemotePlayState.Waiting, control), (rig.Entry.State, rig.Entry.Input));
            Assert.False(rig.Sessions.AnyInput);
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: true, !control));
            Assert.Equal((RemotePlayPermission.Never, control), (rig.Store.Devices.Single().Permission, rig.Store.Devices.Single().Input));

            // One that need not ask has it from the start.
            rig.Sessions.SetPermission(rig.Store.Devices.Single().Id, RemotePlayPermission.Always);
            allowed = News(rig.Ask(rig.Key));
            Assert.Equal((RemotePlayState.Allowed, control), (allowed.State.Value, allowed.Input.Value));
        }

        /// <summary>What a device does here counts while the user lets it,
        /// somebody looks at its page and its line is there. The switch in the
        /// Devices list counts at once, and the page is told.</summary>
        [Fact]
        public void ControlCounts_WhileTheDeviceIsThere_AndTheUserLetsIt()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false, input: true));
            Assert.Null(rig.Sessions.InputOf(line));
            Assert.Null(rig.Sessions.InputOf(null));
            Stream picture = new(), other = new();
            Assert.True(rig.Sessions.Show(line, picture));
            Assert.Same(picture.Input, rig.Sessions.InputOf(line));
            Assert.True(picture.Input.On);

            rig.Sessions.Rest(line, true);
            Assert.False(picture.Input.On);
            rig.Sessions.Rest(line, false);
            Assert.True(picture.Input.On);
            rig.Sessions.Lost(line);
            Assert.False(picture.Input.On);
            Assert.Null(rig.Sessions.InputOf(line));
            // The user gave it to a device, so it counts as given while that is away.
            Assert.True(rig.Sessions.AnyInput);
            line = rig.Ask(rig.Key);
            Assert.True(News(line).Input);
            Assert.True(picture.Input.On);

            string id = rig.Store.Devices.Single().Id;
            int changes = rig.Changes;
            rig.Sessions.SetInput(id, false);
            var told = News(line);
            Assert.Equal((null, null, false), (told.State, told.End, told.Input.Value));
            Assert.Equal((false, false, false, false), (picture.Input.On, rig.Entry.Input, rig.Sessions.AnyInput, rig.Store.Devices.Single().Input));
            Assert.Equal(changes + 1, rig.Changes);
            // Another picture for it starts as the user said.
            Assert.True(rig.Sessions.Show(line, other));
            Assert.False(other.Input.On);
            rig.Sessions.SetInput(id, false);
            rig.Sessions.SetInput("nobody", true);
            Assert.True(Quiet(line));
            Assert.Equal(changes + 1, rig.Changes);
            rig.Sessions.SetInput(id, true);
            Assert.True(News(line).Input);
            Assert.True(other.Input.On);
        }

        /// <summary>A click that a device sent before the user took its control
        /// away can still be on its way to PadForge's own window, where it could
        /// give the control back. So for three seconds it counts as if it could
        /// act. A card that only proposes control leaves nothing behind.</summary>
        [Fact]
        public void ADeviceThatLostItsControl_CountsForAMomentMore()
        {
            var rig = new Rig();
            void Passes()
            {
                rig.Clock.Turn(RemotePlaySessions.Echo - TimeSpan.FromTicks(1));
                Assert.True(rig.Sessions.MayAct);
                rig.Clock.Turn(TimeSpan.FromTicks(1));
                Assert.False(rig.Sessions.MayAct);
            }
            rig.Ask(rig.Key);
            Assert.False(rig.Sessions.MayAct);
            rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
            Assert.False(rig.Sessions.MayAct);

            rig.Clock.Turn(60);
            var line = rig.Ask(rig.Key);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: true, input: true);
            Assert.True(rig.Sessions.MayAct);
            string id = rig.Store.Devices.Single().Id;
            rig.Sessions.SetInput(id, false);
            Passes();
            rig.Sessions.SetInput(id, true);
            Assert.True(rig.Sessions.MayAct);
            rig.Sessions.Leave(line);
            Passes();

            var pad = rig.Sessions.OpenPad(id, rig.Key);
            Assert.True(rig.Sessions.MayAct);
            rig.Sessions.ClosePad(pad);
            Passes();
        }

        /// <summary>Two places watch from one linked PC. What the user says of
        /// one holds for that PC: the other's card proposes it, and a place that
        /// watches gets it or loses it.</summary>
        [Fact]
        public void ALinkedPcsPlaces_HaveOneWordOnControl()
        {
            var rig = new Rig();
            RemotePlayLine Ask(string viewer) => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            RemotePlayLine tv = Ask("tv"), phone = Ask("phone");
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[0].Id, allow: true, remember: false, input: true));
            Assert.Equal(new[] { true, true }, rig.Sessions.Entries.Select(e => e.Input));
            // The one that waits hears nothing of it yet.
            Assert.Equal(RemotePlayState.Waiting, News(phone).State);
            var picture = new Stream();
            Assert.True(rig.Sessions.Show(tv, picture));
            Assert.True(News(tv).Input);
            Assert.True(picture.Input.On);

            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[1].Id, allow: true, remember: false, input: false));
            Assert.False(News(phone).Input);
            Assert.False(News(tv).Input);
            Assert.False(picture.Input.On);
            Assert.False(Assert.Single(rig.Store.Devices).Input);
        }

        /// <summary>The answer is the user's word on that PC also where it
        /// starts nothing: its page went at that moment, or four devices watch by
        /// then. A place that watches loses control with it, and the list says
        /// the same.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnAnswerThatStartsNothing_StillCountsForControl(bool gone)
        {
            var rig = new Rig();
            RemotePlayLine Place(string viewer) => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            RemotePlayLine tv = Place("tv"), phone;
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false, input: true));
            var picture = new Stream();
            Assert.True(rig.Sessions.Show(tv, picture));
            phone = Place("phone");
            int card = rig.Sessions.Entries[1].Id;
            Assert.Equal((true, true), (News(tv).Input, News(phone).State == RemotePlayState.Waiting));
            if (gone) rig.Store.Changed += (_, _) => rig.Sessions.Leave(phone);
            else
                for (int i = 0; i < 3; i++)
                {
                    rig.Ask(WebSecrets.New(), from: "192.168.1." + (100 + i));
                    Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Last().Id, allow: true, remember: false));
                }

            bool? told = null;
            rig.Sessions.Changed += (_, _) => told = rig.Sessions.AnyInput;
            Assert.Equal(!gone, rig.Sessions.Answer(card, allow: true, remember: false, input: false));
            Assert.Equal((false, false, false), (told, News(tv).Input, picture.Input.On));
            Assert.False(rig.Store.Devices[0].Input);
            Ended(phone, gone ? RemotePlayEnd.Left : RemotePlayEnd.Full);
        }

        /// <summary>PadForge.xml read again counts at once for the devices that
        /// watch, as the list shows it: one may control this PC no longer, one it
        /// does not know may not either, and one it blocks is stopped.</summary>
        [Fact]
        public void AListReadAgain_CountsForWhoWatches()
        {
            var rig = new Rig();
            string[] keys = { WebSecrets.New(), WebSecrets.New(), WebSecrets.New(), WebSecrets.New() };
            var lines = new List<RemotePlayLine>();
            var pictures = new List<Stream>();
            foreach (string key in keys)
            {
                lines.Add(rig.Ask(key, from: "192.168.1." + (100 + lines.Count)));
                Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Last().Id, allow: true, remember: false, input: true));
                pictures.Add(new Stream());
                Assert.True(rig.Sessions.Show(lines[^1], pictures[^1]));
                Assert.True(News(lines[^1]).Input);
            }
            var pad = rig.Sessions.OpenPad(rig.Store.Devices[2].Id, keys[2]);
            var data = rig.Store.Save();
            data[0].Input = false;
            data[2].Permission = RemotePlayPermission.Never;
            int changes = rig.Changes;
            rig.Store.Load(new[] { data[0], data[2], data[3] });

            Assert.Equal((false, false), (News(lines[0]).Input, pictures[0].Input.On));
            Assert.Equal((false, false), (News(lines[1]).Input, pictures[1].Input.On));
            Ended(lines[2], RemotePlayEnd.Blocked);
            Assert.True(pad.Ended.IsCancellationRequested);
            Assert.True(Quiet(lines[3]));
            Assert.True(pictures[3].Input.On);
            Assert.Equal(new[] { false, false, true }, rig.Sessions.Entries.Select(e => e.Input));
            Assert.True(rig.Changes > changes);
            changes = rig.Changes;
            rig.Store.Load(rig.Store.Save());
            Assert.Equal(changes, rig.Changes);
        }

        /// <summary>The user puts an older PadForge.xml back and reloads it. It has
        /// a browser and a linked PC that watch now under the IDs they had then.
        /// The list's word counts for them all the same, at once and at the switch
        /// in the list, and so it does for a card that waits.</summary>
        [Fact]
        public void AnOlderList_CountsForADeviceItKnowsByAnotherId()
        {
            var rig = new Rig();
            string[] keys = { WebSecrets.New(), WebSecrets.New() };
            var lines = keys.Select((key, i) => rig.Ask(key, from: "192.168.1." + (100 + i))).ToList();
            lines.Add(rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: "tv")));
            foreach (var entry in rig.Sessions.Entries) Assert.True(rig.Sessions.Answer(entry.Id, allow: true, remember: false, input: true));
            var card = rig.Ask(rig.Key);
            var pictures = lines.Select(line =>
            {
                var picture = new Stream();
                Assert.True(rig.Sessions.Show(line, picture));
                Assert.True(News(line).Input);
                return picture;
            }).ToArray();

            var data = rig.Store.Save();
            for (int i = 0; i < 3; i++) data[i].Id = "older" + i;
            data[0].Permission = RemotePlayPermission.Never;
            rig.Store.Load(data.Append(new RemotePlayDeviceData { Id = "older3", KeyHash = WebSecrets.Hash(rig.Key), Permission = RemotePlayPermission.Never }).ToArray());

            Ended(lines[0], RemotePlayEnd.Blocked);
            Ended(card, RemotePlayEnd.Blocked);
            Assert.Equal(new[] { ("older1", true), ("older2", true) }, rig.Sessions.Entries.Select(e => (e.DeviceId, e.Input)));
            Assert.Equal((true, true), (pictures[1].Input.On, pictures[2].Input.On));
            rig.Sessions.SetInput("older1", false);
            rig.Sessions.SetPermission("older2", RemotePlayPermission.Never);
            Assert.Equal((false, false), (pictures[1].Input.On, News(lines[1]).Input));
            Ended(lines[2], RemotePlayEnd.Blocked);
        }

        /// <summary>A page that is left while its card waits is a page nobody
        /// looks at when the user allows it. Its picture rests from the start,
        /// and goes on when the page is seen again. The next page has not been
        /// left.</summary>
        [Fact]
        public void APageThatWasLeftWhileItWaits_StartsResting()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            rig.Sessions.Rest(line, true);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            Stream first = new(), second = new();
            Assert.True(rig.Sessions.Show(line, first));
            rig.Sessions.Rest(line, false);
            Assert.Equal(new[] { "rest", "Balanced", "go on" }, first.Told);
            rig.Sessions.Rest(line, true);
            var next = rig.Ask(rig.Key);
            Assert.True(rig.Sessions.Show(next, second));
            Assert.Equal(new[] { "Balanced" }, second.Told);
        }

        /// <summary>However a session ends, its picture ends with it, once, and
        /// no other takes its place.</summary>
        [Fact]
        public void EveryEnd_EndsThePicture()
        {
            foreach (var (why, end) in new (RemotePlayEnd, Action<Rig, RemotePlayLine>)[]
                     {
                         (RemotePlayEnd.Left, (r, l) => r.Sessions.Leave(l)),
                         (RemotePlayEnd.Failed, (r, l) => r.Sessions.Fail(l)),
                         (RemotePlayEnd.Stopped, (r, _) => r.Sessions.Stop(r.Entry.Id)),
                         (RemotePlayEnd.Blocked, (r, _) => r.Sessions.Stop(r.Entry.Id, block: true)),
                         (RemotePlayEnd.Stopped, (r, _) => r.Sessions.StopAll()),
                         (RemotePlayEnd.Stopped, (r, _) => r.Sessions.Forget(r.Store.Devices.Single().Id)),
                         (RemotePlayEnd.Blocked, (r, _) => r.Sessions.SetPermission(r.Store.Devices.Single().Id, RemotePlayPermission.Never)),
                         (RemotePlayEnd.Paused, (r, _) => r.Sessions.Pause(TimeSpan.FromHours(1))),
                         (RemotePlayEnd.Off, (r, _) => r.Sessions.On = false),
                     })
            {
                var rig = new Rig();
                var line = rig.Allowed();
                var stream = new Stream();
                Assert.True(rig.Sessions.Show(line, stream));
                end(rig, line);
                Assert.Equal(new[] { "Balanced", "end" }, stream.Told);
                Assert.Equal(why, News(line).End);
                Assert.False(rig.Sessions.Show(line, new Stream()));
            }

            // A line that does not come back takes its picture with it after two minutes.
            var gone = new Rig();
            var dropped = gone.Allowed();
            var picture = new Stream();
            gone.Sessions.Show(dropped, picture);
            gone.Sessions.Lost(dropped);
            gone.Clock.Turn(RemotePlaySessions.Grace - TimeSpan.FromSeconds(1));
            Assert.Single(picture.Told);
            gone.Clock.Turn(1);
            Assert.Equal("end", picture.Told.Last());
        }

        // ─────────────────────────────────────────────
        //  Pause
        // ─────────────────────────────────────────────

        /// <summary>A pause stops every picture, card and pad, refuses even a
        /// phone that is always allowed, and ends by itself.</summary>
        [Fact]
        public void APauseStopsEverything_AndEndsByItself()
        {
            var rig = new Rig();
            var line = rig.Allowed(remember: true);
            var pad = rig.Sessions.OpenPad(rig.Store.Devices.Single().Id, rig.Key);
            rig.Sessions.Pause(TimeSpan.FromHours(4));
            Ended(line, RemotePlayEnd.Paused, 4 * 3600);
            Assert.True(pad.Ended.IsCancellationRequested);
            Assert.Null(rig.Sessions.OpenPad(pad.Id, rig.Key));
            Assert.Equal(rig.Clock.Now.AddHours(4), rig.Sessions.PausedUntil);
            Assert.Equal(1, rig.Pauses);

            rig.Clock.Turn(3 * 3600);
            Ended(rig.Ask(rig.Key), RemotePlayEnd.Paused, 3600);
            rig.Clock.Turn(3600);
            Assert.Null(rig.Sessions.PausedUntil);
            Assert.Equal(2, rig.Pauses);
            Assert.Equal(0, rig.Clock.Timers);
            Assert.Equal(RemotePlayState.Allowed, News(rig.Ask(rig.Key)).State);
        }

        /// <summary>A pause holds through a restart, one that is over does not
        /// come back, and the user can end it early.</summary>
        [Fact]
        public void APauseHoldsThroughARestart()
        {
            var rig = new Rig();
            Assert.Equal(default, rig.Sessions.SavedPause);
            rig.Sessions.Pause(TimeSpan.FromDays(1));
            var saved = rig.Sessions.SavedPause;
            Assert.Equal(rig.Clock.Now.UtcDateTime.AddDays(1), saved);

            var next = new Rig();
            next.Clock.Turn(3600);
            next.Sessions.SavedPause = saved;
            Ended(next.Ask(next.Key), RemotePlayEnd.Paused, 23 * 3600);
            next.Sessions.Resume();
            Assert.Null(next.Sessions.PausedUntil);
            Assert.Equal(0, next.Clock.Timers);
            Assert.Equal(RemotePlayState.Waiting, News(next.Ask(next.Key)).State);

            var late = new Rig();
            late.Clock.Turn(TimeSpan.FromDays(2));
            late.Sessions.SavedPause = saved;
            Assert.Null(late.Sessions.PausedUntil);
            Assert.Equal(0, late.Pauses);
        }

        /// <summary>A pause that ends while the PC sleeps ends when it wakes,
        /// since no timer runs meanwhile. One that goes on is left
        /// alone.</summary>
        [Fact]
        public void APauseThatEndsInTheSleep_EndsWithIt()
        {
            var rig = new Rig();
            rig.Sessions.Pause(TimeSpan.FromHours(4));
            rig.Clock.Set(TimeSpan.FromHours(3));
            rig.Sessions.Awake();
            Assert.NotNull(rig.Sessions.PausedUntil);
            Assert.Equal((1, 1), (rig.Pauses, rig.Clock.Timers));
            rig.Clock.Set(TimeSpan.FromHours(1));
            rig.Sessions.Awake();
            Assert.Null(rig.Sessions.PausedUntil);
            Assert.Equal((2, 0), (rig.Pauses, rig.Clock.Timers));
            rig.Sessions.Awake();
            Assert.Equal(2, rig.Pauses);
            string app = OffLimitsSource.Read("PadForge.App/App.xaml.cs");
            Assert.Contains("RemotePlaySessions.Shared.Awake();", app[app.IndexOf("e.Mode == PowerModes.Resume", StringComparison.Ordinal)..]);
        }

        // ─────────────────────────────────────────────
        //  A sleep
        // ─────────────────────────────────────────────

        /// <summary>The PC slept while a phone watched, and never heard that the
        /// phone went away. Awake again it waits ten seconds for it, so it is not
        /// mute for longer and does not list who watched yesterday. A phone whose
        /// line had dropped before has had its time.</summary>
        [Fact]
        public void WhoWatchedBeforeASleep_HasTenSecondsToComeBack()
        {
            var rig = new Rig();
            RemotePlayLine line = rig.Allowed(), dropped = rig.Ask(from: Other);
            var stream = new Stream();
            Assert.True(rig.Sessions.Show(line, stream));
            rig.Sessions.Answer(rig.Sessions.Entries.Last().Id, allow: true, remember: false);
            rig.Clock.Turn(5);
            rig.Sessions.Lost(dropped);
            rig.Sessions.Asleep();
            rig.Clock.Sleep(TimeSpan.FromHours(8));
            Assert.Equal(2, rig.Sessions.Entries.Count);
            int changes = rig.Changes;
            rig.Sessions.Awake();
            Assert.Equal(changes + 1, rig.Changes);
            // Its connection ends, or a page that is still there would not ask again.
            Assert.True(line.News.Completion.IsCompleted);
            rig.Clock.Turn(9.999);
            Assert.Equal((Phone, RemotePlayState.Interrupted), (rig.Entry.Address, rig.Entry.State));
            Assert.DoesNotContain("end", stream.Told);
            rig.Clock.Turn(0.001);
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal("end", stream.Told.Last());
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>After a short sleep the page is still there. It comes back
        /// with its token and goes on, with no card.</summary>
        [Fact]
        public void APageThatIsStillThereAfterASleep_GoesOn()
        {
            var rig = new Rig();
            string token = News(rig.Ask(pad: "p1")).Resume;
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            rig.Sessions.Asleep();
            rig.Clock.Sleep(TimeSpan.FromMinutes(5));
            rig.Sessions.Awake();
            Assert.Equal(RemotePlayState.Interrupted, rig.Entry.State);
            rig.Clock.Turn(5);
            var back = rig.Ask(resume: token, pad: "p1");
            Assert.Equal(RemotePlayState.Allowed, News(back).State);
            rig.Clock.Turn(3600);
            Assert.True(rig.Sessions.MayWatch(back));
        }

        /// <summary>A phone woke the PC over the network and watches. Windows says
        /// that the PC is awake only when somebody uses it, which is in the middle
        /// of the picture. That phone goes on, as a new one and as one that watched
        /// before the sleep. After the next sleep it counts as one from before,
        /// whether anybody used the PC in between or not.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void WhoWokeThePc_GoesOnWatching(bool before, bool used)
        {
            var rig = new Rig();
            if (before) rig.Allowed();
            rig.Sessions.Asleep();
            rig.Clock.Sleep(TimeSpan.FromHours(8));
            var line = before ? rig.Ask(rig.Key) : rig.Allowed();
            if (used)
            {
                rig.Sessions.Awake();
                Assert.True(rig.Sessions.MayWatch(line));
            }
            rig.Sessions.Asleep();
            rig.Sessions.Awake();
            Assert.False(rig.Sessions.MayWatch(line));

            // The app says so before it waits for its window, since the PC may be asleep by then.
            string app = OffLimitsSource.Read("PadForge.App/App.xaml.cs");
            int sleeps = app.IndexOf("e.Mode == PowerModes.Suspend", StringComparison.Ordinal);
            Assert.InRange(app.IndexOf("RemotePlaySessions.Shared.Asleep();", StringComparison.Ordinal), sleeps, app.IndexOf("Dispatcher.Invoke(", sleeps, StringComparison.Ordinal));
        }

        /// <summary>A question that stood over the sleep has ten seconds too, and
        /// no more than it had left. Nobody could answer it meanwhile, so that
        /// counts as no answer of the user's.</summary>
        [Theory]
        [InlineData(5, 10)]
        [InlineData(34, 6)]
        [InlineData(3600, 0)]
        public void ACardOverASleep_StandsNoLongerThanItMay(int slept, int left)
        {
            var rig = new Rig();
            rig.Ask(rig.Key);
            rig.Clock.Turn(20);
            rig.Sessions.Asleep();
            rig.Clock.Sleep(TimeSpan.FromSeconds(slept));
            rig.Sessions.Awake();
            if (left > 0)
            {
                rig.Clock.Turn(left - 0.001);
                Assert.Equal(RemotePlayState.Waiting, rig.Entry.State);
            }
            rig.Clock.Turn(0.001);
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask(rig.Key)).State);
        }

        /// <summary>A pause longer than one timer may run still ends on
        /// time.</summary>
        [Fact]
        public void ALongPause_EndsOnTime()
        {
            var rig = new Rig();
            rig.Sessions.Pause(TimeSpan.FromDays(3.5));
            rig.Clock.Turn(TimeSpan.FromDays(3));
            Assert.NotNull(rig.Sessions.PausedUntil);
            rig.Clock.Turn(TimeSpan.FromDays(0.5));
            Assert.Null(rig.Sessions.PausedUntil);
            Assert.Equal(2, rig.Pauses);
        }

        // ─────────────────────────────────────────────
        //  Pads
        // ─────────────────────────────────────────────

        /// <summary>Who may open a pad: the phone it belongs to, by its key,
        /// once the user allowed it, also while it neither asks nor watches. A
        /// new phone has none while its card waits.</summary>
        [Fact]
        public void APadOpens_ForItsOwnPhoneOnly()
        {
            var rig = new Rig();
            Assert.Null(rig.Sessions.OpenPad(null, rig.Key));
            Assert.Null(rig.Sessions.OpenPad("nobody", rig.Key));
            // A card waits for a phone with a key, then for one with none.
            RemotePlayLine kept = rig.Ask(rig.Key), other = rig.Ask(from: Other, pad: "ptablet");
            Assert.Null(rig.Sessions.OpenPad("ptablet", null));
            foreach (var card in rig.Sessions.Entries) rig.Sessions.Answer(card.Id, allow: true, remember: false);

            string id = rig.Store.Devices.Single().Id;
            Assert.Equal((id, "Pixel 8"), Of(rig.Sessions.OpenPad(id, rig.Key)));
            foreach (string wrong in new[] { null, "", WebSecrets.New() }) Assert.Null(rig.Sessions.OpenPad(id, wrong));
            Assert.Equal(("ptablet", "Pixel 8"), Of(rig.Sessions.OpenPad("ptablet", null)));

            // The phones stop. The kept phone's pad stays its own, and the
            // other's went with its page.
            rig.Sessions.Leave(kept);
            rig.Sessions.Leave(other);
            Assert.Equal((id, "Pixel 8"), Of(rig.Sessions.OpenPad(id, rig.Key)));
            foreach (string wrong in new[] { null, "", WebSecrets.New() }) Assert.Null(rig.Sessions.OpenPad(id, wrong));
            Assert.Null(rig.Sessions.OpenPad("ptablet", null));

            static (string, string) Of(RemotePlayPad pad) => (pad?.Id, pad?.Name);
        }

        /// <summary>A pad outlives a picture that the phone stopped, or whose
        /// connection dropped, and a card nobody answered. A no ends
        /// it.</summary>
        [Fact]
        public void APad_OutlivesThePictureUnlessTheUserSaysNo()
        {
            var rig = new Rig();
            var line = rig.Allowed();
            var pad = rig.Sessions.OpenPad(rig.Store.Devices.Single().Id, rig.Key);
            rig.Sessions.Leave(line);
            rig.Sessions.Lost(rig.Allowed());
            rig.Clock.Turn(RemotePlaySessions.Grace);
            rig.Ask(rig.Key);
            rig.Clock.Turn(RemotePlaySessions.QuestionLife);
            Assert.Empty(rig.Sessions.Entries);
            Assert.False(pad.Ended.IsCancellationRequested);

            rig.Ask(rig.Key);
            rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
            Assert.True(pad.Ended.IsCancellationRequested);
        }

        /// <summary>A kept phone has its pad before it asks. Not after the
        /// user's no, or a stop on this PC: a page that is loaded again would
        /// have it back at once. The next yes brings it back.</summary>
        [Theory]
        [InlineData("no", true)]
        [InlineData("stop", true)]
        [InlineData("stop all", false)]
        public void AfterTheUsersNo_APadStaysShut(string no, bool card)
        {
            var rig = new Rig();
            var line = rig.Allowed();
            string id = rig.Store.Devices.Single().Id;
            Assert.NotNull(rig.Sessions.OpenPad(id, rig.Key));
            if (no == "stop") rig.Sessions.Stop(rig.Entry.Id);
            else
            {
                rig.Sessions.Leave(line);
                if (no == "stop all") rig.Sessions.StopAll();
                else
                {
                    rig.Ask(rig.Key);
                    Assert.NotNull(rig.Sessions.OpenPad(id, rig.Key));
                    rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
                }
            }
            Assert.Null(rig.Sessions.OpenPad(id, rig.Key));
            rig.Clock.Turn(RemotePlaySessions.FirstWait);
            if (card)
            {
                rig.Ask(rig.Key);
                Assert.Null(rig.Sessions.OpenPad(id, rig.Key));
                rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
                Assert.NotNull(rig.Sessions.OpenPad(id, rig.Key));
                rig.Sessions.Leave(rig.Ask(rig.Key));
            }
            else rig.Sessions.SetPermission(id, RemotePlayPermission.Always);
            Assert.NotNull(rig.Sessions.OpenPad(id, rig.Key));
        }

        /// <summary>Stopping everything also ends the pad of a phone that shows
        /// no picture. A closed pad is no longer held.</summary>
        [Fact]
        public void StopAll_EndsAPadWithNoPicture()
        {
            var rig = new Rig();
            rig.Sessions.Leave(rig.Allowed());
            string id = rig.Store.Devices.Single().Id;
            var closed = rig.Sessions.OpenPad(id, rig.Key);
            rig.Sessions.ClosePad(closed);
            var open = rig.Sessions.OpenPad(id, rig.Key);
            rig.Sessions.StopAll();
            Assert.True(open.Ended.IsCancellationRequested);
            Assert.False(closed.Ended.IsCancellationRequested);
        }

        // ─────────────────────────────────────────────
        //  What a device picked
        // ─────────────────────────────────────────────

        /// <summary>What a kept phone picks is kept on this PC, and wins over
        /// what its page brings next time. A line another page took over from
        /// changes nothing.</summary>
        [Fact]
        public void WhatAPhonePicks_IsKeptWithIt()
        {
            var rig = new Rig();
            var line = rig.Allowed();
            rig.Sessions.Look(line, v => v.With(Json("""{"quality":"best","pointer":2.5}""")));
            Assert.Equal((RemotePlayQuality.Best, 2.5), (rig.Store.Devices.Single().View.Quality, rig.Store.Devices.Single().View.Pointer));

            var next = rig.Ask(rig.Key);
            Assert.Equal(RemotePlayQuality.Best, News(next).View.Quality);
            rig.Sessions.Look(line, v => v.With(Json("""{"quality":"fastest"}""")));
            Assert.Equal(RemotePlayQuality.Best, rig.Store.Devices.Single().View.Quality);
            rig.Sessions.Leave(next);

            var later = rig.Sessions.Ask(new RemotePlayAsk("Pixel 8", Phone, rig.Key, View: new RemotePlayView { Quality = RemotePlayQuality.Fastest }));
            Assert.Equal(RemotePlayQuality.Best, News(later).View.Quality);
        }

        /// <summary>A phone nothing is kept of brings what it picked itself,
        /// and that is kept with it when the user allows it.</summary>
        [Fact]
        public void ANewPhonesOwnView_IsTaken()
        {
            var rig = new Rig();
            var line = rig.Sessions.Ask(new RemotePlayAsk("Pixel 8", Phone, rig.Key, View: new RemotePlayView { Fit = RemotePlayFit.Fill, Pointer = 99 }));
            var view = News(line).View;
            Assert.Equal((RemotePlayFit.Fill, RemotePlayView.MostPointer), (view.Fit, view.Pointer));
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            Assert.Equal((RemotePlayFit.Fill, RemotePlayView.MostPointer), (rig.Store.Devices.Single().View.Fit, rig.Store.Devices.Single().View.Pointer));
        }

        private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

        /// <summary>A page changes only what a view has, and only to values it
        /// can have.</summary>
        [Fact]
        public void AView_TakesOnlyWhatItKnows()
        {
            var view = new RemotePlayView();
            foreach (string bad in new[]
                     {
                         "[]", "7", "\"best\"", "{}", """{"quality":3,"fit":true,"sound":"yes","pointer":"2","pad":5,"playOnOpen":null}""",
                         """{"quality":"huge","fit":"stretch","touch":"both","pad":"../x"}""", """{"pad":"custom:012345678901234567890123456789012345"}""",
                         """{"key":"x","permission":"Always"}""", """{"custom":"yes","lines":"1080","frames":true,"kbit":null,"codec":5}""", """{"codec":"av1"}""",
                     })
                Assert.Equal(Written(view), Written(view.With(Json(bad))));

            var all = view.With(Json("""
                {"quality":"Fastest","sound":false,"display":"\\\\.\\DISPLAY2","pointer":0.1,"fit":"fill","touch":"Off","pad":"custom:abc","padOpacity":7,"playOnOpen":false}
                """));
            Assert.Equal("""{"quality":"fastest","custom":false,"lines":0,"frames":0,"kbit":0,"codec":"","sound":false,"display":"\\\\.\\DISPLAY2","pointer":1,"fit":"fill","touch":"off","pad":"custom:abc","padOpacity":1,"playOnOpen":false}""", Written(all));
            // The view it came from is another one.
            Assert.True(view.Sound);
            Assert.Equal("none", view.With(Json("""{"pad":"none"}""")).Pad);
            Assert.Equal(64, view.With(Json("{\"display\":\"" + new string('x', 500) + "\"}")).Display.Length);
            Assert.Equal((RemotePlayQuality.Balanced, 1.0, 0.6), Of(new RemotePlayView { Quality = (RemotePlayQuality)9, Pointer = double.NaN, PadOpacity = double.PositiveInfinity }.Normalize()));

            static (RemotePlayQuality, double, double) Of(RemotePlayView v) => (v.Quality, v.Pointer, v.PadOpacity);
            static string Written(RemotePlayView v)
                => JsonSerializer.Serialize(v.ForPage(), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        private static (bool, int, int, int, RemotePlayCodec) Picks(RemotePlayView v) => (v.Custom, v.Lines, v.Frames, v.Kbit, v.Codec);

        /// <summary>A picture made by hand is kept as it was picked, and the page
        /// hears the same back. The values stay while it is off, so they are there
        /// when it is picked again.</summary>
        [Fact]
        public void ACustomPicture_IsKeptAsItWasPicked()
        {
            var view = new RemotePlayView().With(Json("""{"quality":"best","custom":true,"lines":1440,"frames":144,"kbit":300,"codec":"hevc"}"""));
            Assert.Equal((true, 1440, 144, 300, RemotePlayCodec.Hevc), Picks(view));
            var said = JsonSerializer.SerializeToElement(view.ForPage());
            Assert.Equal(("best", true, 1440, 144, 300, "hevc"), (said.GetProperty("quality").GetString(), said.GetProperty("custom").GetBoolean(),
                said.GetProperty("lines").GetInt32(), said.GetProperty("frames").GetInt32(), said.GetProperty("kbit").GetInt32(), said.GetProperty("codec").GetString()));
            Assert.Equal(Picks(view), Picks(view.With(said)));
            Assert.Equal(Picks(view), Picks(view.With(Json("""{"sound":false,"pointer":2}"""))));

            var off = view.With(Json("""{"quality":"fastest","custom":false}"""));
            Assert.Equal((RemotePlayQuality.Fastest, (false, 1440, 144, 300, RemotePlayCodec.Hevc)), (off.Quality, Picks(off)));
            Assert.Equal((true, 1440, 144, 300, RemotePlayCodec.Hevc), Picks(off.With(Json("""{"custom":true}"""))));
            Assert.Equal((true, 0, 144, 300, RemotePlayCodec.Automatic), Picks(view.With(Json("""{"lines":0,"codec":""}"""))));
            Assert.Equal(RemotePlayCodec.H264, view.With(Json("""{"codec":"h264"}""")).Codec);
        }

        /// <summary>A page or a PC with PadForge 7.1.1 names a quality and knows
        /// nothing of Custom. What is picked there counts.</summary>
        [Fact]
        public void AQualityFromAnOlderPadForge_EndsACustomPicture()
        {
            var view = new RemotePlayView().With(Json("""{"quality":"best","custom":true,"lines":720}""")).With(Json("""{"quality":"balanced"}"""));
            Assert.Equal((RemotePlayQuality.Balanced, (false, 720, 0, 0, RemotePlayCodec.Automatic)), (view.Quality, Picks(view)));
        }

        /// <summary>Each value is automatic or inside its range. A number beyond it
        /// goes to the nearest end, and one below zero is automatic.</summary>
        [Theory]
        [InlineData("lines", "1", 128)]
        [InlineData("lines", "1080", 1080)]
        [InlineData("lines", "100000", 8640)]
        [InlineData("lines", "-5", 0)]
        [InlineData("frames", "1", 5)]
        [InlineData("frames", "59.94", 60)]
        [InlineData("frames", "1e300", 1000)]
        [InlineData("kbit", "1", 100)]
        [InlineData("kbit", "2000000000", 1_000_000)]
        [InlineData("kbit", "-1e300", 0)]
        public void ACustomValue_StaysInsideItsRange(string name, string given, int kept)
        {
            var view = new RemotePlayView().With(Json($$"""{"{{name}}":{{given}}}"""));
            Assert.Equal(name switch { "lines" => (kept, 0, 0), "frames" => (0, kept, 0), _ => (0, 0, kept) }, (view.Lines, view.Frames, view.Kbit));
        }

        // ─────────────────────────────────────────────
        //  Time
        // ─────────────────────────────────────────────

        /// <summary>A PC that also runs another system starts hours ahead, until
        /// Windows sets its clock. A card, a dropped picture and the wait after a
        /// no last as long as they should all the same, and the card's end is
        /// shown by the clock as it is now. A pause ends at its time of
        /// day.</summary>
        [Fact]
        public void AClockThatIsSetBack_MakesNoWaitLonger()
        {
            var ahead = TimeSpan.FromHours(-8);
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            rig.Clock.Turn(20);
            rig.Clock.Set(ahead);
            Assert.Equal(rig.Clock.Now.AddSeconds(40), rig.Entry.QuestionEnds);
            rig.Clock.Turn(40);
            Ended(line, RemotePlayEnd.NoAnswer);

            rig.Sessions.Lost(rig.Allowed());
            rig.Clock.Set(ahead);
            rig.Clock.Turn(120);
            Assert.Empty(rig.Sessions.Entries);

            line = rig.Ask(rig.Key);
            rig.Sessions.Answer(rig.Entry.Id, allow: false, remember: false);
            Ended(line, RemotePlayEnd.Refused, 30);
            rig.Clock.Set(ahead);
            rig.Clock.Turn(30);
            Assert.Equal(RemotePlayState.Waiting, News(rig.Ask(rig.Key)).State);

            rig.Sessions.Pause(TimeSpan.FromHours(1));
            rig.Clock.Set(TimeSpan.FromHours(1));
            Assert.Null(rig.Sessions.PausedUntil);
        }

        // ─────────────────────────────────────────────
        //  At rest
        // ─────────────────────────────────────────────

        /// <summary>Nothing is set to run while nobody asks or watches, and
        /// nothing while a picture runs.</summary>
        [Fact]
        public void NothingRuns_WhileNothingWaits()
        {
            var rig = new Rig();
            Assert.Equal(0, rig.Clock.Timers);
            var line = rig.Ask(rig.Key);
            Assert.Equal(1, rig.Clock.Timers);
            rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false);
            Assert.Equal(0, rig.Clock.Timers);
            rig.Sessions.Lost(line);
            Assert.Equal(1, rig.Clock.Timers);
            rig.Sessions.Leave(rig.Ask(rig.Key));
            Assert.Equal(0, rig.Clock.Timers);
            rig.Sessions.Fail(rig.Allowed());
            Assert.Empty(rig.Sessions.Entries);
            Assert.Equal(0, rig.Clock.Timers);
        }

        // ─────────────────────────────────────────────
        //  The list in PadForge.xml
        // ─────────────────────────────────────────────

        private static string Xml(RemotePlayDeviceData[] data)
        {
            using var text = new StringWriter();
            new XmlSerializer(typeof(RemotePlayDeviceData[])).Serialize(text, data);
            return text.ToString();
        }

        private static RemotePlayDeviceData[] FromXml(string xml)
            => (RemotePlayDeviceData[])new XmlSerializer(typeof(RemotePlayDeviceData[])).Deserialize(new StringReader(xml));

        /// <summary>The list survives the file: who a device is, what it may do
        /// and what it picked. A browser's key is in it as a hash
        /// alone.</summary>
        [Fact]
        public void TheList_SurvivesTheFile_AndHoldsNoKey()
        {
            var rig = new Rig();
            Assert.Null(rig.Store.Save());
            var line = rig.Allowed(remember: true);
            rig.Sessions.Look(line, v => v.With(Json("""{"quality":"best","custom":true,"lines":4320,"frames":480,"kbit":400000,"codec":"h264","sound":false,"pad":"none"}""")));
            rig.Store.Keep(null, "AB12", "Office PC", RemotePlayPermission.Never, null);
            Assert.True(rig.Store.SetInput(rig.Store.Devices[0].Id, true));
            string xml = Xml(rig.Store.Save());
            Assert.DoesNotContain(rig.Key, xml);
            Assert.Contains(WebSecrets.Hash(rig.Key), xml);

            var store = new RemotePlayStore(rig.Clock);
            store.Load(FromXml(xml));
            Assert.Equal(xml, Xml(store.Save()));
            Assert.Equal(rig.Store.Devices[0] with { View = null }, store.Find(rig.Key, null) with { View = null });
            Assert.Equal(RemotePlayQuality.Best, store.Find(rig.Key, null).View.Quality);
            Assert.Equal((true, 4320, 480, 400_000, RemotePlayCodec.H264), Picks(store.Find(rig.Key, null).View));
            // A file of PadForge 7.1.1 has none of it.
            string older = System.Text.RegularExpressions.Regex.Replace(xml, " (Custom|Lines|Frames|Kbit|Codec)=\"[^\"]*\"", "");
            Assert.NotEqual(xml, older);
            store.Load(FromXml(older));
            Assert.Equal((RemotePlayQuality.Best, (false, 0, 0, 0, RemotePlayCodec.Automatic)), (store.Find(rig.Key, null).View.Quality, Picks(store.Find(rig.Key, null).View)));
            Assert.Equal(RemotePlayPermission.Never, store.Find(null, "ab12").Permission);
            Assert.Equal((true, false), (store.Find(rig.Key, null).Input, store.Find(null, "ab12").Input));
            Assert.Null(store.Find(WebSecrets.New(), null));
            Assert.Null(store.Find(null, null));

            // In the interface's own words the list is private.
            var secret = new List<(PrivateKind Kind, string Value)>();
            store.PrivateValues(secret);
            Assert.Equal(new[] { WebSecrets.Hash(rig.Key), "Pixel 8", "AB12", "Office PC" }, secret.Select(s => s.Value));
        }

        /// <summary>A file changed by hand loads what still names a device, one
        /// entry for each.</summary>
        [Fact]
        public void ADamagedList_LoadsWhatIsWhole()
        {
            string hash = WebSecrets.Hash("k");
            var store = new RemotePlayStore(new TurnedClock());
            store.Load(new RemotePlayDeviceData[]
            {
                null, new() { Id = "", KeyHash = hash }, new() { Id = "short", KeyHash = "abc" }, new() { Id = "upper", KeyHash = hash.ToUpperInvariant() },
                new() { Id = "neither" }, new() { Id = "both", KeyHash = hash, Peer = "AB" },
                new() { Id = "good", KeyHash = hash, Permission = (RemotePlayPermission)7, Name = "Pixel\u202e 8", View = null },
                new() { Id = "good", KeyHash = WebSecrets.Hash("other") }, new() { Id = "pc", Peer = " AB12 " },
            });
            Assert.Equal(new[] { "good", "pc" }, store.Devices.Select(d => d.Id));
            var good = store.Find("k", null);
            Assert.Equal((RemotePlayPermission.Ask, false), (good.Permission, good.Input));
            Assert.DoesNotContain('\u202e', good.Name);
            Assert.NotNull(good.View);
            Assert.NotNull(store.Find(null, "AB12"));
            store.Load(null);
            Assert.Empty(store.Devices);
        }

        /// <summary>The list holds 32 devices. A new one takes the place of the
        /// one that asks each time and was gone the longest. One the user
        /// decided for stays.</summary>
        [Fact]
        public void AFullList_DropsTheLongestGone()
        {
            var clock = new TurnedClock();
            var store = new RemotePlayStore(clock);
            RemotePlayDevice Keep(string key, RemotePlayPermission? permission = null)
            {
                clock.Turn(60);
                return store.Keep(key, null, key, permission, null);
            }
            Keep("always", RemotePlayPermission.Always);
            Keep("never", RemotePlayPermission.Never);
            string first = Keep("a0").Id;
            for (int i = 1; i < 30; i++) Keep("a" + i);
            Assert.Equal(RemotePlayStore.MostDevices, store.Devices.Count);
            // The first one watched since, so the second was gone the longest.
            clock.Turn(60);
            store.Watched(first);
            Assert.NotNull(Keep("new"));
            Assert.Equal(RemotePlayStore.MostDevices, store.Devices.Count);
            Assert.Null(store.Find("a1", null));
            Assert.All(new[] { "always", "never", "a0", "a2", "new" }, k => Assert.NotNull(store.Find(k, null)));

            // Every device decided for: a new one is not kept, and may still
            // watch this time.
            foreach (var d in store.Devices) store.SetPermission(d.Id, RemotePlayPermission.Never);
            Assert.Null(Keep("late"));
            var sessions = new RemotePlaySessions(store, clock) { On = true };
            var line = sessions.Ask(new RemotePlayAsk("Late", Phone, "late"));
            Assert.True(sessions.Answer(sessions.Entries.Single().Id, allow: true, remember: true));
            Assert.Equal(RemotePlayState.Allowed, News(line).State);
        }
    }
}
