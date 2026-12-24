using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// What a user reads in the window that shows another PC, without the
    /// window: the words and the next step for everything that can happen, and
    /// where keyboard and mouse work. The watch's calls are made here, and
    /// <see cref="LinkServerTests"/> has one with a real link. In the statics'
    /// collection for the language, which one test changes.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class WatchSessionTests
    {
        private const string Pc = "Living Room";

        private static Strings S => Strings.Instance;
        private static string F(string format, params object[] parts) => string.Format(CultureInfo.CurrentCulture, format, parts);

        /// <summary>A session that asks a PC nobody has linked. What the watch
        /// would say is said by the test.</summary>
        private sealed class Rig
        {
            public readonly TurnedClock Clock = new();
            public readonly List<LinkWatch> Watches = new();
            public readonly WatchSession Session;
            /// <summary>What the interface's thread was given, while
            /// <see cref="Hold"/> keeps it.</summary>
            public readonly Queue<Action> Posted = new();
            public bool Hold;
            /// <summary>How often the window was to close.</summary>
            public int Left;

            public Rig(RemotePlayView view = null, int volume = 100)
            {
                Session = new WatchSession(Pc, view ?? new RemotePlayView(), volume, () =>
                {
                    Watches.Add(new LinkWatch(() => null, "aa", 800, 600, 60));
                    return Watches[^1];
                }, action => { if (Hold) Posted.Enqueue(action); else action(); }, Clock);
                Session.Leaves += () => Left++;
                Session.Begin();
            }

            public WatchPanel Panel => Session.Panel;
            public void Is(LinkWatchState state) => Watches[^1].StateChanged(state);
            public void Says(string json) => Watches[^1].MessageArrived(json);
            public void Ends(string why, int seconds = 0) => Session.Follow(LinkWatchState.Ended, why, seconds);

            /// <summary>As far as a picture that is to be seen.</summary>
            public Rig Playing(bool input = false)
            {
                Is(LinkWatchState.Asking);
                Says(input ? """{"type":"allowed","input":true}""" : """{"type":"allowed","input":false}""");
                Is(LinkWatchState.Starting);
                Is(LinkWatchState.Watching);
                Session.PictureShows();
                Assert.Null(Panel);
                return this;
            }

            /// <summary>The window says that it is still busy, and offers a way
            /// out.</summary>
            public void Goes(string title, string line = null)
            {
                Assert.Equal(new WatchPanel(title, line, S.Common_Cancel, Busy: true), Panel);
                Assert.Null(Session.Note);
            }
        }

        // ─────────────────────────────────────────────
        //  From the click to the picture
        // ─────────────────────────────────────────────

        /// <summary>From the button to the picture: Connecting, the card on the
        /// other PC with its time, the start, and the picture alone. The panel
        /// stays until the picture is drawn, or a black window would
        /// show.</summary>
        [Fact]
        public void TheWayToThePicture_IsSaidStepByStep()
        {
            var rig = new Rig();
            rig.Goes(S.Watch_Connecting);
            rig.Is(LinkWatchState.Asking);
            rig.Goes(S.Watch_Connecting);

            string asks = F(S.Watch_Waiting_Line_Format, Pc);
            rig.Is(LinkWatchState.Waiting);
            rig.Goes(F(S.Watch_Waiting_Title_Format, Pc), asks);
            rig.Says("""{"type":"waiting","seconds":60}""");
            rig.Goes(F(S.Watch_Waiting_Title_Format, Pc), asks + "\n" + F(S.Watch_Waiting_Left_Format, "1:00"));
            rig.Clock.Turn(1);
            rig.Goes(F(S.Watch_Waiting_Title_Format, Pc), asks + "\n" + F(S.Watch_Waiting_Left_Format, "0:59"));
            rig.Clock.Turn(70);
            rig.Goes(F(S.Watch_Waiting_Title_Format, Pc), asks + "\n" + F(S.Watch_Waiting_Left_Format, "0:00"));
            Assert.Equal(0, rig.Clock.Timers);

            rig.Says("""{"type":"allowed","input":false}""");
            rig.Is(LinkWatchState.Starting);
            rig.Goes(S.Watch_Starting);
            rig.Is(LinkWatchState.Watching);
            rig.Goes(S.Watch_Starting);
            rig.Session.PictureShows();
            Assert.Null(rig.Panel);
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>The connection is back after a drop, and the word that a
        /// picture was drawn before it comes late. The window still waits for
        /// the first new picture.</summary>
        [Fact]
        public void APictureFromBeforeADrop_IsNotTheFirstAfterIt()
        {
            var rig = new Rig().Playing();
            rig.Hold = true;
            rig.Is(LinkWatchState.Starting);
            rig.Session.PictureShows();
            rig.Hold = false;
            while (rig.Posted.TryDequeue(out var next)) next();
            rig.Is(LinkWatchState.Watching);
            rig.Goes(S.Watch_Starting);
            rig.Session.PictureShows();
            Assert.Null(rig.Panel);
        }

        /// <summary>A PC that is slow to answer is named after five seconds. One
        /// that is not linked now is named after one, since the watch first has
        /// to look. The window goes on in both cases.</summary>
        [Fact]
        public void APcThatDoesNotAnswer_IsNamed()
        {
            var rig = new Rig();
            rig.Clock.Turn(0.9);
            rig.Goes(S.Watch_Connecting);
            rig.Clock.Turn(0.1);
            rig.Goes(F(S.Watch_Unlinked_Title_Format, Pc), F(S.Watch_Unlinked_Line_Format, Pc));

            rig.Is(LinkWatchState.Asking);
            rig.Clock.Turn(4.9);
            rig.Goes(S.Watch_Connecting);
            rig.Clock.Turn(0.1);
            rig.Goes(S.Watch_NoAnswerYet_Title, F(S.Watch_NoAnswerYet_Line_Format, Pc));
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>Only a relay leads to the other PC, so a direct way is looked
        /// for, and later the window says what helps.</summary>
        [Fact]
        public void ARelayAlone_IsNotEnough_AndTheWindowSaysSo()
        {
            var rig = new Rig();
            rig.Is(LinkWatchState.Searching);
            rig.Goes(S.Watch_Connecting, F(S.Watch_Searching_Line_Format, Pc));
            rig.Is(LinkWatchState.NoPath);
            rig.Goes(S.Watch_NoPath_Title, F(S.Watch_NoPath_Line_Format, Pc));
        }

        /// <summary>The PadForge there is too old. Nothing is to be done here, so
        /// the button closes the window.</summary>
        [Fact]
        public void AnOldPadForgeThere_IsNamed_AndTheButtonCloses()
        {
            var rig = new Rig();
            rig.Is(LinkWatchState.Unsupported);
            Assert.Equal(new WatchPanel(F(S.Watch_Unsupported_Title_Format, Pc), S.Watch_Unsupported_Line, S.Common_Close), rig.Panel);
            rig.Session.PanelCommand.Execute(null);
            Assert.Equal(1, rig.Left);
        }

        /// <summary>Cancel closes the window in each state that goes on by
        /// itself.</summary>
        [Theory]
        [InlineData(LinkWatchState.Unlinked)]
        [InlineData(LinkWatchState.Searching)]
        [InlineData(LinkWatchState.NoPath)]
        [InlineData(LinkWatchState.Asking)]
        [InlineData(LinkWatchState.Waiting)]
        [InlineData(LinkWatchState.Starting)]
        [InlineData(LinkWatchState.Interrupted)]
        public void Cancel_ClosesTheWindow(LinkWatchState state)
        {
            var rig = new Rig();
            rig.Is(state);
            Assert.Equal(S.Common_Cancel, rig.Panel.Button);
            rig.Session.PanelCommand.Execute(null);
            Assert.Equal(1, rig.Left);
            Assert.Single(rig.Watches);
        }

        // ─────────────────────────────────────────────
        //  While it plays
        // ─────────────────────────────────────────────

        /// <summary>The connection drops. The window says so with the time it
        /// goes on trying, whatever the watch meets on its way back, and the
        /// picture's return ends that.</summary>
        [Fact]
        public void ADroppedConnection_IsTriedForTwoMinutes()
        {
            var rig = new Rig().Playing();
            string dropped = F(S.Watch_Dropped_Line_Format, Pc);
            void Tries(string left) => rig.Goes(S.Watch_Reconnecting, dropped + "\n" + F(S.Watch_Dropped_Left_Format, left));
            rig.Is(LinkWatchState.Interrupted);
            Tries("2:00");
            rig.Clock.Turn(20);
            Tries("1:40");
            foreach (var state in new[] { LinkWatchState.Unlinked, LinkWatchState.Searching, LinkWatchState.NoPath, LinkWatchState.Asking })
            {
                rig.Is(state);
                rig.Clock.Turn(10);
                Tries(state switch { LinkWatchState.Unlinked => "1:30", LinkWatchState.Searching => "1:20", LinkWatchState.NoPath => "1:10", _ => "1:00" });
            }
            rig.Is(LinkWatchState.Starting);
            rig.Goes(S.Watch_Reconnecting, dropped);
            rig.Is(LinkWatchState.Watching);
            rig.Goes(S.Watch_Reconnecting, dropped);
            rig.Session.PictureShows();
            Assert.Null(rig.Panel);

            // The next one has its own two minutes.
            rig.Is(LinkWatchState.Interrupted);
            Tries("2:00");
        }

        /// <summary>A second without news is no new stream. When it goes on, the
        /// picture is there at once.</summary>
        [Fact]
        public void AShortGap_EndsWithoutAnotherStart()
        {
            var rig = new Rig().Playing();
            rig.Is(LinkWatchState.Interrupted);
            Assert.NotNull(rig.Panel);
            rig.Is(LinkWatchState.Watching);
            Assert.Null(rig.Panel);
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>The other PC asks its user again after a drop. The time for
        /// reconnecting is over then, and the card's time shows.</summary>
        [Fact]
        public void ACardAfterADrop_HasItsOwnTime()
        {
            var rig = new Rig().Playing();
            rig.Is(LinkWatchState.Interrupted);
            rig.Is(LinkWatchState.Waiting);
            rig.Says("""{"type":"waiting","seconds":45}""");
            Assert.Equal(F(S.Watch_Waiting_Title_Format, Pc), rig.Panel.Title);
            Assert.EndsWith(F(S.Watch_Waiting_Left_Format, "0:45"), rig.Panel.Line);
            rig.Says("""{"type":"allowed"}""");
            rig.Is(LinkWatchState.Starting);
            rig.Goes(S.Watch_Starting);
        }

        /// <summary>The other PC shows a security prompt or its lock screen, which
        /// nobody may film. The window says so, also when that is so from the
        /// start, and the picture is back at once afterward.</summary>
        [Fact]
        public void WindowsKeepsItsOwnScreens()
        {
            string line = F(S.Watch_Held_Line_Format, Pc);
            var rig = new Rig().Playing(input: true);
            rig.Says("""{"type":"held","on":true}""");
            rig.Goes(S.Watch_Held_Title, line);
            Assert.False(rig.Session.CanControl);
            rig.Is(LinkWatchState.Interrupted);
            Assert.Equal(S.Watch_Reconnecting, rig.Panel.Title);
            rig.Is(LinkWatchState.Watching);
            rig.Goes(S.Watch_Held_Title, line);
            rig.Says("""{"type":"held","on":false}""");
            Assert.Null(rig.Panel);
            Assert.True(rig.Session.CanControl);

            rig = new Rig();
            rig.Says("""{"type":"allowed"}""");
            rig.Is(LinkWatchState.Starting);
            rig.Says("""{"type":"held","on":true}""");
            rig.Goes(S.Watch_Held_Title, line);
            // A new permission begins with nothing held.
            rig.Says("""{"type":"allowed"}""");
            rig.Goes(S.Watch_Starting);
        }

        /// <summary>The right to control the other PC is given and taken there
        /// while the picture runs. The window says each time where keyboard and
        /// mouse work, and how to get them back.</summary>
        [Fact]
        public void TheRightToControl_ComesAndGoes()
        {
            var rig = new Rig().Playing();
            void Notes(string format, bool can)
            {
                Assert.Equal((F(format, Pc), can), (rig.Session.Note, rig.Session.CanControl));
                Assert.Null(rig.Panel);
            }
            Notes(S.Watch_Note_NotAllowed_Format, false);
            rig.Says("""{"type":"input","on":true}""");
            Notes(S.Watch_Note_Click_Format, true);
            rig.Session.Captured = true;
            Notes(S.Watch_Note_Captured_Format, true);
            rig.Says("""{"type":"input","on":false}""");
            Notes(S.Watch_Note_NotAllowed_Format, false);
            rig.Session.Captured = false;
            Notes(S.Watch_Note_NotAllowed_Format, false);
            // "allowed" comes again in a running talk, and says it too.
            rig.Says("""{"type":"allowed","input":true}""");
            Notes(S.Watch_Note_Click_Format, true);
            // Only the word true gives it.
            rig.Says("""{"type":"input","on":1}""");
            Notes(S.Watch_Note_NotAllowed_Format, false);
        }

        /// <summary>A click into the picture took nothing. The window says so and
        /// what to do, until a click works. What it said is over too when nothing
        /// could be taken meanwhile.</summary>
        [Fact]
        public void AClickThatTakesNothing_IsSaid()
        {
            var rig = new Rig().Playing(input: true);
            void Notes(string note) => Assert.Equal(note, rig.Session.Note);
            string click = F(S.Watch_Note_Click_Format, Pc);
            Notes(click);
            rig.Session.Clicked(false);
            Notes(S.Watch_Note_NotTaken);
            rig.Session.Clicked(true);
            Notes(F(S.Watch_Note_Captured_Format, Pc));
            rig.Session.Captured = false;
            Notes(click);
            foreach (var (gone, back) in new[]
            {
                ("""{"type":"input","on":false}""", """{"type":"input","on":true}"""),
                ("""{"type":"held","on":true}""", """{"type":"held","on":false}"""),
            })
            {
                rig.Session.Clicked(false);
                Notes(S.Watch_Note_NotTaken);
                rig.Says(gone);
                rig.Says(back);
                Notes(click);
            }
        }

        /// <summary>The window ends the capture when it hears of the change, so
        /// each change is raised.</summary>
        [Fact]
        public void EachChange_IsRaised()
        {
            var rig = new Rig().Playing();
            var raised = new List<string>();
            ((INotifyPropertyChanged)rig.Session).PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            void Raises(Action change, params string[] names)
            {
                raised.Clear();
                change();
                Assert.Equal(names.Order(), raised.Distinct().Order());
            }
            Raises(() => rig.Says("""{"type":"input","on":true}"""), "CanControl", "Note");
            Raises(() => rig.Says("""{"type":"input","on":true}"""));
            Raises(() => rig.Says("""{"type":"held","on":true}"""), "CanControl", "Note", "Panel");
            Raises(() => rig.Ends("stopped"), "Watch", "Panel");
            Raises(() => rig.Session.PanelCommand.Execute(null), "Watch", "Panel");
        }

        /// <summary>The other PC is linked and trusted, and may still send what
        /// this version does not know, or nothing that makes sense.</summary>
        [Theory]
        [InlineData("nonsense")]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("""{"type":7}""")]
        [InlineData("""{"type":"later","on":true}""")]
        public void WhatItDoesNotKnow_ChangesNothing(string json)
        {
            var rig = new Rig().Playing(input: true);
            string note = rig.Session.Note;
            rig.Says(json);
            Assert.Equal((null, note, true), (rig.Panel, rig.Session.Note, rig.Session.CanControl));
        }

        // ─────────────────────────────────────────────
        //  The end
        // ─────────────────────────────────────────────

        /// <summary>Each end has its reason and one next step. A reason of a
        /// later version still ends the picture with words.</summary>
        [Theory]
        [InlineData("refused", nameof(S.Watch_Refused_Title), nameof(S.Watch_Refused_Line_Format), nameof(S.Watch_AskAgain))]
        [InlineData("noAnswer", nameof(S.Watch_NoAnswer_Title), nameof(S.Watch_NoAnswer_Line_Format), nameof(S.Watch_AskAgain))]
        [InlineData("blocked", nameof(S.Watch_Refused_Title), nameof(S.Watch_Blocked_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData("tooSoon", nameof(S.Watch_TooSoon_Title), nameof(S.Watch_TooSoon_Line_Format), nameof(S.Watch_AskAgain))]
        [InlineData("full", nameof(S.Watch_Full_Title), nameof(S.Watch_Full_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData("busy", nameof(S.Watch_Busy_Title), nameof(S.Watch_Busy_Line_Format), nameof(S.Watch_AskAgain))]
        [InlineData("stopped", nameof(S.Watch_Stopped_Title_Format), nameof(S.Watch_Stopped_Line_Format), nameof(S.Watch_WatchAgain))]
        [InlineData("lost", nameof(S.Watch_Lost_Title), nameof(S.Watch_Lost_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData("off", nameof(S.Watch_Off_Title), nameof(S.Watch_Off_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData("noScreen", nameof(S.Watch_NoScreen_Title), nameof(S.Watch_NoScreen_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData("failed", nameof(S.Watch_Failed_Title), nameof(S.Watch_Failed_Line_Format), nameof(S.Watch_TryAgain))]
        [InlineData(WatchPlayer.NoGraphics, nameof(S.Watch_NoGraphics_Title), nameof(S.Watch_NoGraphics_Line), nameof(S.Watch_TryAgain))]
        [InlineData("replaced", nameof(S.Watch_Ended_Title), null, nameof(S.Watch_TryAgain))]
        [InlineData("a word of tomorrow", nameof(S.Watch_Ended_Title), null, nameof(S.Watch_TryAgain))]
        public void EachEnd_HasItsReason_AndOneNextStep(string why, string title, string line, string button)
        {
            static string Text(string key) => key == null ? "" : F(typeof(Strings).GetProperty(key).GetValue(S).ToString(), Pc);
            var rig = new Rig().Playing();
            rig.Ends(why);
            Assert.Equal(new WatchPanel(Text(title), Text(line), Text(button), Again: true), rig.Panel);
            Assert.Null(rig.Session.Watch);

            rig.Session.PanelCommand.Execute(null);
            Assert.Equal((2, 0), (rig.Watches.Count, rig.Left));
            Assert.Same(rig.Watches[1], rig.Session.Watch);
            rig.Goes(S.Watch_Connecting);
        }

        /// <summary>What the other PC can say to an open window has words of its
        /// own. Three reasons do not get that far. "left" answers this PC's own
        /// goodbye, "replaced" goes to a request that has another one of this PC
        /// in its place, and after "unreachable" the watch looks for a direct
        /// connection.</summary>
        [Fact]
        public void EachReasonOfTheOtherPc_HasWords()
        {
            foreach (var end in Enum.GetValues<RemotePlayEnd>().Except([RemotePlayEnd.Left, RemotePlayEnd.Replaced, RemotePlayEnd.Unreachable]))
            {
                string name = end.ToString();
                var rig = new Rig().Playing();
                rig.Ends(char.ToLowerInvariant(name[0]) + name[1..]);
                Assert.NotEqual((name, S.Watch_Ended_Title), (name, rig.Panel.Title));
            }
        }

        /// <summary>After a no the other PC takes no question for a while. The
        /// button counts that down and can be pressed when it is over, so nobody
        /// presses in vain.</summary>
        [Fact]
        public void AfterANo_TheButtonCountsDown()
        {
            var rig = new Rig();
            rig.Ends("tooSoon", 61);
            Assert.Equal((F(S.Watch_Wait_Format, S.Watch_AskAgain, "1:01"), false), (rig.Panel.Button, rig.Panel.CanPress));
            rig.Session.PanelCommand.Execute(null);
            Assert.Single(rig.Watches);
            rig.Clock.Turn(60.5);
            Assert.Equal((F(S.Watch_Wait_Format, S.Watch_AskAgain, "0:01"), false), (rig.Panel.Button, rig.Panel.CanPress));
            rig.Clock.Turn(0.5);
            Assert.Equal((S.Watch_AskAgain, true), (rig.Panel.Button, rig.Panel.CanPress));
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>A pause says when it is over, with the day when that is not
        /// today. It can end before that, so the button works at once.</summary>
        [Fact]
        public void APause_SaysWhenItIsOver()
        {
            var rig = new Rig();
            string Time(DateTimeOffset when) => when.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
            // A minute after noon in London is the same day in every time zone.
            rig.Ends("paused", 60);
            Assert.Equal(new WatchPanel(S.Watch_Paused_Title, F(S.Watch_Paused_Line_Format, F(S.Answer_When_At_Format, Time(rig.Clock.Now.AddMinutes(1)))),
                S.Watch_TryAgain, Again: true), rig.Panel);

            rig.Session.PanelCommand.Execute(null);
            rig.Ends("paused", 24 * 3600);
            var then = rig.Clock.Now.AddDays(1);
            Assert.Equal(F(S.Watch_Paused_Line_Format, F(S.Answer_When_Day_Format, then.ToLocalTime().ToString("d", CultureInfo.CurrentCulture), Time(then))), rig.Panel.Line);
        }

        /// <summary>This PC cannot decode the picture. The other one hears that
        /// nobody watches, and trying again would change nothing.</summary>
        [Fact]
        public void APictureThisPcCannotShow_EndsTheWatch()
        {
            var rig = new Rig();
            rig.Is(LinkWatchState.Starting);
            rig.Session.PictureFails(WatchPlayer.NoDecoder);
            Assert.Equal(new WatchPanel(S.Watch_NoDecoder_Title, S.Watch_NoDecoder_Line, S.Common_Close), rig.Panel);
            Assert.Null(rig.Session.Watch);
            // The player says it once more, or the watch still had something to say.
            rig.Session.PictureFails(WatchPlayer.NoDecoder);
            rig.Is(LinkWatchState.Watching);
            Assert.Equal(S.Watch_NoDecoder_Title, rig.Panel.Title);
            rig.Session.PanelCommand.Execute(null);
            Assert.Equal((1, 1), (rig.Left, rig.Watches.Count));
        }

        /// <summary>The graphics card here failed again and again. Its driver can
        /// be back by now, so the button tries once more.</summary>
        [Fact]
        public void AGraphicsCardThatFailed_CanBeTriedAgain()
        {
            var rig = new Rig();
            rig.Is(LinkWatchState.Starting);
            rig.Session.PictureFails(WatchPlayer.NoGraphics);
            Assert.Equal(new WatchPanel(S.Watch_NoGraphics_Title, S.Watch_NoGraphics_Line, S.Watch_TryAgain, Again: true), rig.Panel);
            Assert.Null(rig.Session.Watch);
            rig.Session.PanelCommand.Execute(null);
            rig.Goes(S.Watch_Connecting);
            Assert.Equal((0, 2), (rig.Left, rig.Watches.Count));
        }

        /// <summary>What an ended request still says does not reach the one after
        /// it.</summary>
        [Fact]
        public void WhatAnOldRequestSays_IsNotHeard()
        {
            var rig = new Rig();
            var old = rig.Watches[0];
            rig.Hold = true;
            old.StateChanged(LinkWatchState.Waiting);
            old.MessageArrived("""{"type":"waiting","seconds":60}""");
            rig.Ends("refused");
            rig.Session.PanelCommand.Execute(null);
            while (rig.Posted.TryDequeue(out var next)) next();
            rig.Goes(S.Watch_Connecting);
            rig.Hold = false;
            old.StateChanged(LinkWatchState.Waiting);
            old.MessageArrived("""{"type":"held","on":true}""");
            rig.Goes(S.Watch_Connecting);
        }

        /// <summary>The window closes in whatever state it is in. Nothing runs on
        /// after that.</summary>
        [Theory]
        [InlineData(LinkWatchState.Unlinked)]
        [InlineData(LinkWatchState.Unsupported)]
        [InlineData(LinkWatchState.Searching)]
        [InlineData(LinkWatchState.NoPath)]
        [InlineData(LinkWatchState.Asking)]
        [InlineData(LinkWatchState.Waiting)]
        [InlineData(LinkWatchState.Starting)]
        [InlineData(LinkWatchState.Watching)]
        [InlineData(LinkWatchState.Interrupted)]
        [InlineData(LinkWatchState.Ended)]
        public void ItCloses_InEachState(LinkWatchState state)
        {
            var rig = new Rig();
            if (state == LinkWatchState.Ended) rig.Ends("refused", 30);
            else rig.Is(state);
            rig.Says("""{"type":"waiting","seconds":60}""");
            rig.Session.End();
            Assert.Equal((null, 0), (rig.Session.Watch, rig.Clock.Timers));
            var panel = rig.Panel;
            rig.Is(LinkWatchState.Watching);
            Assert.Equal(panel, rig.Panel);
        }

        // ─────────────────────────────────────────────
        //  What the user picks
        // ─────────────────────────────────────────────

        /// <summary>The first request already carries what the user picked the
        /// last time, and the next one what was picked since. The place this
        /// window has at the other PC is always the same one.</summary>
        [Fact]
        public void ARequest_CarriesThePicks()
        {
            var rig = new Rig(new RemotePlayView { Quality = RemotePlayQuality.Best, Pointer = 2, Display = @"\\.\DISPLAY2" }, volume: 40);
            var ask = rig.Watches[0].Ask();
            Assert.Equal((Environment.MachineName, "window", false), ((string)ask["name"], (string)ask["viewer"], ask.ContainsKey("controllers")));
            Assert.Equal(("best", 2.0, @"\\.\DISPLAY2", true), ((string)ask["view"]["quality"], (double)ask["view"]["pointer"], (string)ask["view"]["display"], (bool)ask["view"]["sound"]));

            int kept = 0;
            rig.Session.Picked += () => kept++;
            rig.Session.Quality = RemotePlayQuality.Fastest;
            rig.Session.Sound = false;
            rig.Session.Pointer = 9;
            rig.Session.Fit = RemotePlayFit.Fill;
            rig.Session.Volume = 130;
            Assert.Equal(5, kept);
            ask = rig.Watches[0].Ask();
            Assert.Equal(("fastest", 5.0, false), ((string)ask["view"]["quality"], (double)ask["view"]["pointer"], (bool)ask["view"]["sound"]));
            Assert.Equal((RemotePlayFit.Fill, 5.0, 100), (rig.Session.View.Fit, rig.Session.Pointer, rig.Session.Volume));

            // The same again is no change, and neither is what is no number.
            rig.Session.Quality = RemotePlayQuality.Fastest;
            rig.Session.Volume = 100;
            rig.Session.Pointer = double.NaN;
            Assert.Equal((5, 5.0), (kept, rig.Session.Pointer));
        }

        /// <summary>This PC is slower than the stream, so it takes less than the
        /// window has room for, and the quality's row says so. That stays for the
        /// next request. Another quality is for the whole window again. Nothing
        /// of it is kept.</summary>
        [Fact]
        public void LessThanTheWindowsRoom_LastsUntilTheNextPick()
        {
            var rig = new Rig().Playing();
            var session = rig.Session;
            int kept = 0;
            session.Picked += () => kept++;
            void Is(WatchRoom most) => Assert.Equal((most, most == WatchRoom.All ? null : F(S.Watch_Quality_Less_Format, Pc)), (session.Most, session.LessNote));
            Is(WatchRoom.All);
            session.PictureLags(WatchRoom.All with { Rate = 60 });
            Is(WatchRoom.All with { Rate = 60 });
            session.PictureLags(WatchRoom.All with { Width = 1280, Height = 720 });
            Is(new WatchRoom(1280, 720, 60));

            rig.Ends("stopped");
            session.PanelCommand.Execute(null);
            // The flyout says its choice again when it opens.
            session.Quality = session.Quality;
            Assert.Equal((2, 0), (rig.Watches.Count, kept));
            Is(new WatchRoom(1280, 720, 60));

            session.Quality = RemotePlayQuality.Fastest;
            Is(WatchRoom.All);
            Assert.Equal(1, kept);
        }

        /// <summary>The other PC's displays by their numbers, after the primary
        /// one. The choice shows from two displays on. One that is not attached
        /// now stays picked for the time it is back.</summary>
        [Fact]
        public void TheOtherPcsDisplays_AreOffered()
        {
            const string Two = """[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true},{"id":"\\\\.\\DISPLAY12","width":1920,"height":1080,"main":false}]""";
            var rig = new Rig(new RemotePlayView { Display = @"\\.\DISPLAY12" });
            Assert.Equal((false, 0), (rig.Session.HasDisplays, rig.Session.Display));
            // The card's news has none, and that changes nothing.
            rig.Says("""{"type":"waiting","displays":null}""");
            rig.Says($$"""{"type":"allowed","displays":{{Two}}}""");
            Assert.Equal(new[] { S.Watch_Display_Primary, F(S.Watch_Display_Format, "1", 2560, 1600), F(S.Watch_Display_Format, "12", 1920, 1080) }, rig.Session.Displays);
            Assert.Equal((true, 2), (rig.Session.HasDisplays, rig.Session.Display));

            rig.Session.Display = 1;
            Assert.Equal(@"\\.\DISPLAY1", rig.Session.View.Display);
            // A list that is filled anew first says that nothing is picked.
            rig.Session.Display = -1;
            rig.Session.Display = 3;
            Assert.Equal(1, rig.Session.Display);
            rig.Session.Display = 2;
            rig.Says("""{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true}, 5, {"width":3}]}""");
            Assert.Equal((false, 0, @"\\.\DISPLAY12"), (rig.Session.HasDisplays, rig.Session.Display, rig.Session.View.Display));
            rig.Session.Display = 0;
            Assert.Equal(@"\\.\DISPLAY12", rig.Session.View.Display);
        }

        /// <summary>The window takes the shape of the display that shows in it:
        /// the picked one, else the other PC's primary one. It is not known
        /// before that PC has said it.</summary>
        [Fact]
        public void TheWindowsShape_IsTheShownDisplays()
        {
            var rig = new Rig();
            Assert.Null(rig.Session.Proportions);
            rig.Says("""{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY1","width":3440,"height":1440},{"id":"\\\\.\\DISPLAY2","width":1600,"height":1000,"main":true}]}""");
            Assert.Equal(1.6, rig.Session.Proportions);
            rig.Session.Display = 1;
            Assert.Equal(3440.0 / 1440, rig.Session.Proportions);
            // A size that makes no sense, and a list that does not say which is the primary one.
            rig.Says("""{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY1","width":3440,"height":0},{"id":"\\\\.\\DISPLAY2","width":1600,"height":1000}]}""");
            Assert.Null(rig.Session.Proportions);
            rig.Session.Display = 0;
            Assert.Null(rig.Session.Proportions);
        }

        /// <summary>The words follow the language at once, with the time that is
        /// left.</summary>
        [Fact]
        public void TheWords_FollowTheLanguage()
        {
            var before = CultureInfo.CurrentUICulture;
            var rig = new Rig();
            rig.Is(LinkWatchState.Waiting);
            rig.Says("""{"type":"waiting","seconds":60}""");
            string cancel = rig.Panel.Button;
            rig.Session.PictureLags(WatchRoom.All with { Rate = 60 });
            string less = null;
            rig.Session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WatchSession.LessNote)) less = rig.Session.LessNote; };
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("es"));
                rig.Session.RefreshText();
                Assert.NotEqual(cancel, rig.Panel.Button);
                Assert.Equal(S.Common_Cancel, rig.Panel.Button);
                Assert.Contains("1:00", rig.Panel.Line);
                Assert.Equal(F(S.Watch_Quality_Less_Format, Pc), less);
            }
            finally { Strings.ChangeCulture(before); }
        }
    }
}
