using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// What a user reads in the window that shows another PC, without the
    /// window: the words and the next step for everything that can happen, and
    /// where keyboard and mouse work. The watch's calls are made here, and
    /// <see cref="LinkServerTests"/> has one with a real link. It runs beside no
    /// other, since one test changes the language.
    /// </summary>
    [Collection("CultureSwitching")]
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

        /// <summary>A picture made by hand is another one too, and so is each
        /// change of its values. Whoever hears of the pick finds the whole window
        /// again already, so the other PC makes one change and not two.</summary>
        [Fact]
        public void EveryPickOfThePicture_IsForTheWholeWindowAgain()
        {
            var session = new Rig().Playing().Session;
            var less = new WatchRoom(1280, 720, 60);
            foreach (var (name, pick) in new (string, Action)[]
            {
                (nameof(session.Quality), () => session.Custom = true),
                (nameof(session.Resolution), () => session.Resolution = 1),
                (nameof(session.FrameRate), () => session.FrameRate = 1),
                (nameof(session.Bitrate), () => session.Bitrate = 1),
                (nameof(session.Codec), () => session.Codec = 1),
                (nameof(session.Quality), () => session.Quality = RemotePlayQuality.Best),
            })
            {
                session.PictureLags(less);
                var heard = new List<(string, WatchRoom)>();
                void Hears(object sender, PropertyChangedEventArgs e) => heard.Add((e.PropertyName, session.Most));
                session.PropertyChanged += Hears;
                pick();
                session.PropertyChanged -= Hears;
                Assert.Equal((name, WatchRoom.All), heard[0]);
                Assert.Contains((nameof(session.Most), WatchRoom.All), heard);
                Assert.Contains((nameof(session.LessNote), WatchRoom.All), heard);
                // The same again changes nothing, as when a flyout opens and checks what is picked.
                session.PictureLags(less);
                pick();
                Assert.Equal(less, session.Most);
            }
        }

        // ─────────────────────────────────────────────
        //  A picture made by hand
        // ─────────────────────────────────────────────

        /// <summary>The picture's part of the view that the next request
        /// carries.</summary>
        private static string Asks(Rig rig)
        {
            var view = rig.Watches[0].Ask()["view"];
            return string.Join(" ", new[] { "quality", "custom", "lines", "frames", "kbit", "codec" }.Select(name => view[name].ToString()));
        }

        /// <summary>The place of a label in a row's list.</summary>
        private static int At(IReadOnlyList<string> row, string label) => row.ToList().IndexOf(label) is >= 0 and var place ? place : throw new ArgumentException(label);

        /// <summary>The user makes the picture by hand, and all of it goes over. A
        /// PadForge that does not know that reads the best picture. The values stay
        /// when PadForge makes the picture again, and are there the next
        /// time.</summary>
        [Fact]
        public void APictureMadeByHand_GoesOver()
        {
            var rig = new Rig();
            var session = rig.Session;
            int kept = 0;
            session.Picked += () => kept++;
            Assert.Equal((RemotePlayQuality.Balanced, false), (session.Quality, session.Custom));
            session.Custom = true;
            Assert.Equal((null, true, 1), (session.Quality, session.Custom, kept));
            Assert.Equal("best true 0 0 0 ", Asks(rig));
            Assert.Equal((0, 0, 0, 0), (session.Resolution, session.FrameRate, session.Bitrate, session.Codec));

            session.Resolution = At(session.Resolutions, "2160p (4K)");
            session.FrameRate = At(session.FrameRates, "120");
            session.Bitrate = At(session.Bitrates, "0.75");
            session.Codec = At(session.Codecs, "HEVC");
            Assert.Equal(("best true 2160 120 750 hevc", 5), (Asks(rig), kept));
            // A list that is filled anew first says that nothing is picked.
            (session.Resolution, session.FrameRate, session.Bitrate, session.Codec) = (-1, -1, -1, -1);
            (session.Resolution, session.FrameRate, session.Bitrate, session.Codec) = (99, 99, 99, 99);
            session.Custom = true;
            session.Quality = null;
            Assert.Equal(("best true 2160 120 750 hevc", 5), (Asks(rig), kept));

            session.Quality = RemotePlayQuality.Best;
            Assert.Equal((RemotePlayQuality.Best, false, "best false 2160 120 750 hevc"), (session.Quality, session.Custom, Asks(rig)));
            session.Custom = true;
            session.Codec = At(session.Codecs, "H.264");
            session.Bitrate = 0;
            Assert.Equal("best true 2160 120 0 h264", Asks(rig));
            Assert.Equal(("2160p (4K)", "120", S.Watch_Automatic, "H.264"),
                (session.Resolutions[session.Resolution], session.FrameRates[session.FrameRate], session.Bitrates[session.Bitrate], session.Codecs[session.Codec]));
        }

        /// <summary>What can be picked ends with the display that shows here, and
        /// for the pictures a second also with the one that the window is on. What
        /// was picked before stays in its list.</summary>
        [Fact]
        public void WhatCanBePicked_EndsWithTheDisplays()
        {
            const string Two = """{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true,"rate":240},{"id":"\\\\.\\DISPLAY2","width":1080,"height":1920,"rate":60}]}""";
            var rig = new Rig(new RemotePlayView { Custom = true, Lines = 777, Frames = 33, Kbit = 123 });
            var session = rig.Session;
            void Are(string lines, string frames) => Assert.Equal((lines, frames), (string.Join(" ", session.Resolutions.Skip(1)), string.Join(" ", session.FrameRates.Skip(1))));
            // Nobody knows either display yet.
            Are("240p 360p 480p 540p 720p 777p 800p 900p 1080p 1200p 1440p 1600p 2160p (4K) 2880p (5K) 4320p (8K)", "10 15 24 30 33 45 60 75 90 120");
            Assert.Equal(("Automatic", "0.123", "0.2", "800"), (session.Bitrates[0], session.Bitrates[1], session.Bitrates[2], session.Bitrates[^1]));
            Assert.Equal(["Automatic", "HEVC", "H.264"], session.Codecs);

            session.Hertz = 144;
            rig.Says(Two);
            Are("240p 360p 480p 540p 720p 777p 800p 900p 1080p 1200p 1440p 1600p", "10 15 24 30 33 45 60 75 90 120 144");
            Assert.Equal(("777p", "33"), (session.Resolutions[session.Resolution], session.FrameRates[session.FrameRate]));
            session.Display = 2;
            Are("240p 360p 480p 540p 720p 777p 800p 900p 1080p", "10 15 24 30 33 45 60");

            // A row reads its list and then the place in it. The same list again is left alone, or an open one would close.
            var raised = new List<string>();
            session.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            session.Display = 1;
            Assert.Equal([nameof(session.Display), nameof(session.Resolutions), nameof(session.Resolution), nameof(session.FrameRates), nameof(session.FrameRate)], raised);
            raised.Clear();
            rig.Says(Two);
            session.Hertz = 144;
            Assert.Equal([nameof(session.Displays), nameof(session.Display), nameof(session.HasDisplays)], raised);
            // The list stays as it is while the user is at it.
            session.Resolution = 1;
            Assert.Equal((240, true), (session.View.Lines, session.Resolutions.Contains("777p")));
        }

        /// <summary>The display that shows here gets its full size and rate back, as
        /// when a game there ends, and one more is plugged in. What can be picked
        /// follows, what was picked stays, and so does all else that was
        /// said.</summary>
        [Fact]
        public void OtherDisplaysThere_MoveWhatCanBePicked()
        {
            var rig = new Rig(new RemotePlayView { Custom = true, Lines = 720, Frames = 30 }).Playing(input: true);
            var session = rig.Session;
            session.Hertz = 240;
            (string, string, string, string, int) Offers() => (session.Resolutions[^1], session.FrameRates[^1],
                session.Resolutions[session.Resolution], session.FrameRates[session.FrameRate], session.Displays.Count);
            rig.Says("""{"type":"allowed","input":true,"displays":[{"id":"\\\\.\\DISPLAY1","width":1280,"height":720,"main":true,"rate":60}]}""");
            Assert.Equal(("720p", "60", "720p", "30", 2), Offers());
            bool control = session.CanControl;
            rig.Says("""{"type":"displays","displays":[{"id":"\\\\.\\DISPLAY1","width":3840,"height":2160,"main":true,"rate":144},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080,"rate":60}]}""");
            Assert.Equal(("2160p (4K)", "144", "720p", "30", 3), Offers());
            Assert.Equal((null, control), (rig.Panel, session.CanControl));
        }

        /// <summary>Windows cuts a rate of 143.86 to 143. The list ends with 144, as
        /// the other PC says it of a display of its own, and that is the rate it
        /// hears.</summary>
        [Fact]
        public void ARateThatWindowsCut_IsAWholeOneAgain()
        {
            var rig = new Rig(new RemotePlayView { Custom = true });
            var session = rig.Session;
            rig.Says("""{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1440,"main":true,"rate":144}]}""");
            session.Hertz = 143;
            Assert.Equal(("144", 144), (session.FrameRates[^1], session.Room(1920, 1080).Rate));
        }

        /// <summary>The room for the picture is the window's until the user picks a
        /// size or a rate. Then it is that one, with no end to the longer side, as
        /// a PadForge up to 7.1.1 reads it nowhere else. In both cases it is never
        /// more than this PC keeps up with, whichever way the picture
        /// lies.</summary>
        [Theory]
        [InlineData(false, 2160, 120, 0, 0, 0, 1280, 720, 60)]
        [InlineData(true, 0, 0, 0, 0, 0, 1280, 720, 60)]
        [InlineData(true, 2160, 0, 0, 0, 0, int.MaxValue, 2160, 60)]
        [InlineData(true, 0, 120, 0, 0, 0, 1280, 720, 120)]
        [InlineData(true, 0, 30, 0, 0, 0, 1280, 720, 30)]
        [InlineData(true, 4320, 120, 5120, 2880, 90, 5120, 2880, 90)]
        [InlineData(true, 4320, 120, 2880, 5120, 90, 5120, 2880, 90)]
        [InlineData(true, 480, 24, 5120, 2880, 90, 5120, 480, 24)]
        [InlineData(false, 0, 0, 960, 540, 30, 960, 540, 30)]
        public void TheRoom_IsTheWindowsOrWhatIsPicked(bool custom, int lines, int frames, int mostWidth, int mostHeight, double mostRate, int width, int height, double rate)
        {
            var session = new Rig(new RemotePlayView { Custom = custom, Lines = lines, Frames = frames }).Session;
            session.Hertz = 60;
            if (mostWidth > 0) session.PictureLags(new WatchRoom(mostWidth, mostHeight, mostRate));
            Assert.Equal(new WatchRoom(width, height, rate), session.Room(1280, 720));
        }

        /// <summary>A PC that reads the picks in the view hears the window's own
        /// room beside them, from its answer on. So the view alone ends a picture
        /// made by hand, and that PC makes one other picture of it. It made a second
        /// one when the room followed half a second later. One that does not read
        /// them, as up to 7.1.1, still finds them in the room and the
        /// codecs.</summary>
        [Fact]
        public void APcThatReadsThePicks_HearsTheWindowsOwnRoom()
        {
            var rig = new Rig(new RemotePlayView { Custom = true, Lines = 720, Frames = 30, Codec = RemotePlayCodec.H264 });
            var session = rig.Session;
            session.Hertz = 144;
            var own = (new WatchRoom(1920, 1080, 144), new WatchTakes(WatchRoom.All, false));
            var picks = (new WatchRoom(int.MaxValue, 720, 30), new WatchTakes(WatchRoom.All, true));
            (WatchRoom, WatchTakes) Says() => (session.Room(1920, 1080), session.Takes);
            StreamWish Makes(WatchRoom room) => StreamWish.Of(session.View, new LinkStreamWish(1, Math.Min(room.Width, 16384), room.Height, room.Rate), true);
            // The window tells its room again after that.
            var told = new List<(WatchRoom, WatchTakes)>();
            session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(session.Most)) told.Add(Says()); };
            Assert.Equal(picks, Says());
            var made = Makes(picks.Item1);

            rig.Says("""{"type":"waiting","view":{"quality":"best","custom":true,"lines":720}}""");
            rig.Says("""{"type":"allowed","view":{"quality":"best","custom":true,"lines":720}}""");
            Assert.Equal([own], told);
            Assert.Equal(made, Makes(own.Item1));
            var heard = session.Room(1920, 1080);
            foreach (var quality in Enum.GetValues<RemotePlayQuality>())
            {
                session.Custom = true;
                Assert.Equal((own, made), (Says(), Makes(own.Item1)));
                session.Quality = quality;
                Assert.Equal(Makes(heard), Makes(session.Room(1920, 1080)));
            }

            session.Custom = true;
            rig.Says("""{"type":"allowed","view":{"quality":"best"}}""");
            Assert.Equal([own, picks], told);
        }

        /// <summary>The player offers H.264 alone when the user picked that for a
        /// picture made by hand, and no more than this PC keeps up with.</summary>
        [Fact]
        public void ThePlayer_HearsOfThePickedCodec()
        {
            var session = new Rig(new RemotePlayView { Codec = RemotePlayCodec.H264 }).Session;
            Assert.Equal(new WatchTakes(WatchRoom.All, false), session.Takes);
            session.Custom = true;
            Assert.Equal(new WatchTakes(WatchRoom.All, true), session.Takes);
            session.PictureLags(WatchRoom.All with { Rate = 60 });
            Assert.Equal(new WatchTakes(WatchRoom.All with { Rate = 60 }, true), session.Takes);
            session.Codec = (int)RemotePlayCodec.Hevc;
            Assert.Equal(new WatchTakes(WatchRoom.All, false), session.Takes);
        }

        /// <summary>The session looks at what comes once a second while the flyout is
        /// open, and at no other time.</summary>
        [Fact]
        public void NothingIsCounted_WhileNobodyReadsIt()
        {
            var rig = new Rig().Playing();
            var session = rig.Session;
            void Are(int timers) => Assert.Equal((timers, null), (rig.Clock.Timers, session.NowLine));
            session.Custom = true;
            Are(0);
            session.SettingsShow = true;
            Are(1);
            rig.Clock.Turn(5); // no picture came
            Are(1);
            session.Quality = RemotePlayQuality.Best; // whether HDR comes counts for each quality
            Are(1);
            session.Custom = true;
            Are(1);
            session.SettingsShow = false;
            Are(0);
            session.SettingsShow = true;
            session.End();
            Are(0);
            // The flyout goes a moment after its window.
            session.SettingsShow = false;
            Are(0);
        }

        /// <summary>A stream's own counts from look to look: after how many seconds,
        /// and how many pictures and bytes had come by then. A still screen sends
        /// none, and another stream counts from 0 again.</summary>
        [Fact]
        public void WhatComes_IsCountedFromLookToLook()
        {
            var flow = new WatchFlow();
            var at = TimeSpan.FromHours(1);
            (double, double)? Look(double after, long pictures, long bytes) => flow.Look(at += TimeSpan.FromSeconds(after), new LinkWatchNumbers(0, 0, bytes, pictures, 0, 0, 0));
            Assert.Null(Look(0, 1000, 5_000_000));
            Assert.Equal((240.0, 42.0), Look(1, 1240, 10_250_000));
            Assert.Equal((60.0, 8.0), Look(2, 1360, 12_250_000));
            Assert.Null(Look(1, 1360, 12_250_100));
            Assert.Null(Look(1, 30, 400_000));
            Assert.Equal((30.0, 2.0), Look(1, 60, 650_000));
            Assert.Null(Look(0, 90, 900_000));
        }

        /// <summary>What comes now in one line, with a decimal for a small stream,
        /// and with the word HDR behind the codec of such a picture.</summary>
        [Theory]
        [InlineData(2560, 1600, 239.7, PictureCodec.Hevc, 42.3, "Now: 2560 x 1600, 240 fps, HEVC, 42 Mbit/s")]
        [InlineData(3840, 2160, 120, PictureCodec.Hevc, 120, "Now: 3840 x 2160, 120 fps, HEVC HDR, 120 Mbit/s", true)]
        [InlineData(1280, 720, 30, PictureCodec.H264, 9.94, "Now: 1280 x 720, 30 fps, H.264, 9.9 Mbit/s")]
        [InlineData(1280, 720, 30, PictureCodec.H264, 9.96, "Now: 1280 x 720, 30 fps, H.264, 10 Mbit/s")]
        [InlineData(7680, 4320, 60, PictureCodec.Hevc, 500, "Now: 7680 x 4320, 60 fps, HEVC, 500 Mbit/s")]
        public void WhatComes_IsSaidInOneLine(int width, int height, double pictures, PictureCodec codec, double mbit, string words, bool hdr = false)
            => Assert.Equal(words, WatchSession.NowWords(new WatchShown(width, height, codec), pictures, mbit, hdr));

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
            rig.Says("""{"type":"allowed","displays":[{"id":"\\\\.\\DISPLAY2","width":1600,"height":1000},{"id":"\\\\.\\DISPLAY1","width":3440,"height":0}]}""");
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
            var raised = new List<string>();
            rig.Session.PropertyChanged += (_, e) =>
            {
                raised.Add(e.PropertyName);
                if (e.PropertyName == nameof(WatchSession.LessNote)) less = rig.Session.LessNote;
            };
            Assert.Equal("0.2", rig.Session.Bitrates[1]);
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("es"));
                rig.Session.RefreshText();
                Assert.Equal(("0,2", "8,4"), (rig.Session.Bitrates[1], WatchSession.NowWords(new WatchShown(1, 1, PictureCodec.H264), 1, 8.4).Split(' ')[^2]));
                foreach (var (list, place) in new[] { ("Displays", "Display"), ("Resolutions", "Resolution"), ("FrameRates", "FrameRate"), ("Bitrates", "Bitrate"), ("Codecs", "Codec") })
                    Assert.Equal(raised.IndexOf(list) + 1, raised.IndexOf(place));
                Assert.NotEqual(cancel, rig.Panel.Button);
                Assert.Equal(S.Common_Cancel, rig.Panel.Button);
                Assert.Contains("1:00", rig.Panel.Line);
                Assert.Equal(F(S.Watch_Quality_Less_Format, Pc), less);
            }
            finally { Strings.ChangeCulture(before); }
        }
    }
}
