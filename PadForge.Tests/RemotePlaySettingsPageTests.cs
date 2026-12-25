using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using PadForge.Common;
using PadForge.Services.Automation;
using PadForge.Services.Automation.Web;
using PadForge.Services.Catalog;
using PadForge.Services.RemotePlay;
using PadForge.ViewModels;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play's page in the program, without its window: what its status
    /// says, who asks, who watches, and what the user decided for each device.
    /// The sessions are real and run on a clock the test turns. It runs beside
    /// no other, since two of its tests change the language.
    /// </summary>
    [Collection("CultureSwitching")]
    public class RemotePlaySettingsPageTests
    {
        private const string Phone = "192.168.1.30", Tablet = "192.168.1.31";

        private static Strings S => Strings.Instance;

        /// <summary>The page with Remote Play on, the engine running and an
        /// address served. News is taken in at once unless a test holds
        /// it.</summary>
        private sealed class Rig
        {
            public readonly TurnedClock Clock = new();
            public readonly RemotePlaySessions Sessions;
            public readonly DashboardViewModel Dash = new();
            public readonly string Key = WebSecrets.New();
            /// <summary>What the interface's thread was given, while
            /// <see cref="Hold"/> keeps it.</summary>
            public readonly Queue<Action> Posted = new();
            public bool Hold;

            public Rig()
            {
                Sessions = new RemotePlaySessions(new RemotePlayStore(Clock), Clock) { On = true };
                Dash.EnableRemotePlay = true;
                Dash.EngineStateKey = "Running";
                Page.Attach(Sessions, action => { if (Hold) Posted.Enqueue(action); else action(); }, () => Clock.Now);
                Page.ShowAddress("https://192.168.1.20:8080/play", null, https: true);
            }

            public RemotePlayPage Page => Dash.RemotePlay;

            public RemotePlayLine Ask(string key = null, string name = "Pixel 9", string from = Phone, string peer = null, string resume = null)
                => Sessions.Ask(new RemotePlayAsk(name, from, key, Peer: peer, Resume: resume, Pad: key == null && peer == null ? "p1" : null));

            /// <summary>A device the user let watch.</summary>
            public RemotePlayLine Watch(string key = null, string name = "Pixel 9", string from = Phone, string peer = null, bool always = false)
            {
                var line = Ask(key, name, from, peer);
                Assert.True(Sessions.Answer(Sessions.Entries.Last().Id, allow: true, remember: always));
                return line;
            }

            /// <summary>A time as the page writes it, of the day the clock
            /// shows.</summary>
            public string Time(DateTimeOffset when) => when.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
            public string DayAndTime(DateTimeOffset when)
                => string.Format(S.Answer_When_Day_Format, when.ToLocalTime().ToString("d", CultureInfo.CurrentCulture), Time(when));
        }

        /// <summary>A phone that comes back under another name keeps its two
        /// rows, and they say the new one. So does the status line.</summary>
        [Fact]
        public void TheRows_FollowTheNameOfTheirDevice()
        {
            var rig = new Rig();
            rig.Watch(rig.Key, "iPad", always: true);
            RemotePlayWatcherItem watching = rig.Page.Watching.Single();
            RemotePlayDeviceItem device = rig.Page.Devices.Single();
            var raised = new List<string>();
            watching.PropertyChanged += (_, e) => raised.Add("watching " + e.PropertyName);
            device.PropertyChanged += (_, e) => raised.Add("device " + e.PropertyName);
            rig.Ask(rig.Key, "iPhone");
            Assert.Same(watching, rig.Page.Watching.Single());
            Assert.Same(device, rig.Page.Devices.Single());
            Assert.Equal(("iPhone", "iPhone"), (watching.Name, device.Name));
            Assert.Contains("watching Name", raised);
            Assert.Contains("device Name", raised);
            Assert.Equal(string.Format(S.Extras_RemotePlay_Status_Watching_Format, "iPhone"), rig.Page.StatusLine);
        }

        // ─────────────────────────────────────────────
        //  The status
        // ─────────────────────────────────────────────

        /// <summary>The line names the first thing that keeps devices away,
        /// and only then who watches. The flame burns where a device can watch
        /// now. Pause and Resume are there one at a time, and neither while
        /// the switch is off.</summary>
        [Fact]
        public void TheStatus_SaysWhatKeepsDevicesAway_ThenWhoWatches()
        {
            var rig = new Rig();
            var page = rig.Page;
            void Reads(string line, bool ready, bool pause = true, bool resume = false)
                => Assert.Equal((line, ready, pause, resume), (page.StatusLine, page.IsReady, page.CanPause, page.CanResume));

            Reads(S.Extras_RemotePlay_Status_Ready, ready: true);
            rig.Watch(rig.Key);
            Reads(string.Format(S.Extras_RemotePlay_Status_Watching_Format, "Pixel 9"), ready: true);

            page.ShowHeldPort(rig.Dash.WebControllerPort);
            string held = string.Format(S.Extras_RemotePlay_Status_PortHeld_Format, rig.Dash.WebControllerPort);
            Reads(held, ready: false);
            rig.Sessions.Pause(TimeSpan.FromHours(1));
            Reads(string.Format(S.Extras_RemotePlay_Status_Paused_Format, rig.Time(rig.Clock.Now.AddHours(1))), ready: false, pause: false, resume: true);
            page.ShowAddress(null, null, https: false);
            Reads(S.Extras_RemotePlay_Status_Starting, ready: false, pause: false, resume: true);
            page.ShowAddress(null, "Port 8080 in use", https: false);
            Reads("Port 8080 in use", ready: false, pause: false, resume: true);
            rig.Dash.EngineStateKey = "Stopped";
            Reads(S.Extras_RemotePlay_Status_EngineStopped, ready: false, pause: false, resume: true);
            rig.Dash.EnableRemotePlay = false;
            Reads(S.Extras_RemotePlay_Status_Off, ready: false, pause: false);

            // Everything back, in the other order.
            rig.Dash.EnableRemotePlay = true;
            rig.Dash.EngineStateKey = "Idle";
            page.ShowAddress("https://192.168.1.20:8080/play", null, https: true);
            rig.Sessions.Resume();
            Reads(S.Extras_RemotePlay_Status_Ready, ready: true);
        }

        /// <summary>Each thing the status hangs on raises it, or the page and
        /// the tile would show what was.</summary>
        [Fact]
        public void TheStatus_IsRaisedByEverythingItReads()
        {
            var rig = new Rig();
            var page = rig.Page;
            var raised = new List<string>();
            ((INotifyPropertyChanged)page).PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            void Raises(Action change)
            {
                raised.Clear();
                change();
                Assert.Contains(nameof(page.StatusLine), raised);
                Assert.Contains(nameof(page.IsReady), raised);
                Assert.Contains(nameof(page.CanPause), raised);
                Assert.Contains(nameof(page.CanResume), raised);
            }
            Raises(() => rig.Dash.EnableRemotePlay = false);
            Raises(() => rig.Dash.EnableRemotePlay = true);
            Raises(() => rig.Dash.EngineStateKey = "Stopped");
            Raises(() => rig.Dash.EngineStateKey = "Running");
            Raises(() => rig.Dash.WebControllerPort++);
            Raises(() => page.ShowAddress(null, null, https: false));
            Raises(() => page.ShowHeldPort(8080));
            Raises(() => rig.Sessions.Pause(TimeSpan.FromHours(1)));
            // The pause ends by itself.
            Raises(() => rig.Clock.Turn(TimeSpan.FromHours(1)));
            Raises(() => rig.Watch());
            // A setting the page does not read leaves it alone.
            raised.Clear();
            rig.Dash.EnableGameModServer = !rig.Dash.EnableGameModServer;
            Assert.Empty(raised);
        }

        /// <summary>Several devices are named in one line, as the title bar
        /// names the programs that drive PadForge.</summary>
        [Fact]
        public void TheStatus_NamesEveryoneWhoWatches()
        {
            var rig = new Rig();
            rig.Watch(rig.Key);
            rig.Watch(WebSecrets.New(), "iPad", Tablet);
            Assert.Equal(string.Format(S.Extras_RemotePlay_Status_Watching_Format, MainWindow.JoinNames(new[] { "Pixel 9", "iPad" })), rig.Page.StatusLine);
        }

        /// <summary>One PC that watches in its window and in a browser is two
        /// watchers with one name. The words name it once, and the count beside
        /// the mark stays two.</summary>
        [Fact]
        public void APcThatWatchesTwice_IsNamedOnce()
        {
            var rig = new Rig();
            rig.Watch(null, "living-room", peer: new string('A', 64));
            rig.Watch(rig.Key, "living-room");
            Assert.Equal(string.Format(S.Extras_RemotePlay_Status_Watching_Format, "living-room"), rig.Page.StatusLine);
            Assert.Equal(S.Common_PadForge + "\n" + string.Format(S.Main_Watched_Format, "living-room"), MainWindow.TrayText(rig.Page.Watchers));
            var mark = MainWindow.WatchedMarkState(rig.Page.Watchers, "Devices", null);
            Assert.Equal((2, string.Format(S.Main_WatchedMark_Format, "living-room")), (mark.Count, mark.Words));
        }

        /// <summary>A port another program held counts while it is the port in
        /// use. Another port, or the switch turned off and on, starts with
        /// nothing known against it.</summary>
        [Fact]
        public void AHeldPort_CountsForThePortInUseAlone()
        {
            var rig = new Rig();
            var page = rig.Page;
            int port = rig.Dash.WebControllerPort;
            page.ShowHeldPort(port);
            Assert.False(page.IsReady);
            rig.Dash.WebControllerPort = port + 1;
            Assert.True(page.IsReady);
            rig.Dash.WebControllerPort = port;
            Assert.False(page.IsReady);
            page.ShowHeldPort(0);
            Assert.True(page.IsReady);

            page.ShowHeldPort(port);
            rig.Dash.EnableRemotePlay = false;
            rig.Dash.EnableRemotePlay = true;
            Assert.True(page.IsReady);
        }

        /// <summary>The three pauses, Resume and Stop All reach the
        /// sessions.</summary>
        [Fact]
        public void PauseResumeAndStopAll_ReachTheSessions()
        {
            var rig = new Rig();
            var page = rig.Page;
            foreach (int hours in new[] { 1, 4, 24 })
            {
                page.PauseCommand.Execute(hours.ToString(CultureInfo.InvariantCulture));
                Assert.Equal(rig.Clock.Now.AddHours(hours), rig.Sessions.PausedUntil);
                page.ResumeCommand.Execute(null);
                Assert.Null(rig.Sessions.PausedUntil);
            }
            rig.Watch(rig.Key);
            rig.Watch(WebSecrets.New(), "iPad", Tablet);
            page.StopAllCommand.Execute(null);
            Assert.Empty(rig.Sessions.Entries);
            Assert.False(page.IsWatched);
        }

        // ─────────────────────────────────────────────
        //  Who asks
        // ─────────────────────────────────────────────

        /// <summary>A device that asks brings a question with its name, where
        /// it is and what it gets, and the user's answer and boxes go to the
        /// sessions. The box that remembers starts empty, and a no gives no
        /// control.</summary>
        [Fact]
        public void AQuestion_NamesTheDevice_AndItsAnswerCarriesTheBoxes()
        {
            var rig = new Rig();
            var line = rig.Ask(rig.Key);
            var item = Assert.Single(rig.Page.Waiting);
            Assert.True(rig.Page.HasWaiting);
            Assert.Equal((string.Format(S.Extras_RemotePlay_Ask_Title_Format, "Pixel 9"), string.Format(S.Extras_RemotePlay_Ask_FromBrowser_Format, Phone)),
                (item.Title, item.From));
            Assert.Equal(new[] { S.Extras_RemotePlay_Ask_Detail }, item.Detail);
            Assert.Equal((ApprovalKind.Consent, rig.Clock.Now.AddMinutes(1)), (item.Kind, item.Expires));
            Assert.Equal((true, false), (item.CanRemember, item.Remember));
            Assert.Equal(("RemotePlay_Allow_" + item.Id, "RemotePlay_Deny_" + item.Id, "RemotePlay_Remember_" + item.Id), (item.AllowId, item.DenyId, item.RememberId));
            Assert.Equal((true, true, "RemotePlay_AskControl_" + item.Id), (item.CanControl, item.Control, item.ControlId));

            item.Remember = true;
            item.AllowCommand.Execute(null);
            Assert.False(rig.Page.HasWaiting);
            Assert.Equal((RemotePlayPermission.Always, true), (rig.Sessions.Store.Devices.Single().Permission, rig.Sessions.Store.Devices.Single().Input));
            rig.Sessions.Leave(line);

            rig.Ask(WebSecrets.New(), "iPad", Tablet);
            item = Assert.Single(rig.Page.Waiting);
            item.Remember = true;
            item.DenyCommand.Execute(null);
            Assert.Equal(new[] { (RemotePlayPermission.Always, true), (RemotePlayPermission.Never, false) }, rig.Sessions.Store.Devices.Select(d => (d.Permission, d.Input)));

            // Without the box the answer counts once.
            rig.Ask(WebSecrets.New(), "TV", "192.168.1.32");
            Assert.Single(rig.Page.Waiting).DenyCommand.Execute(null);
            Assert.Equal(2, rig.Sessions.Store.Devices.Count);
        }

        /// <summary>A device with no key cannot be known again, so its
        /// question has no box. A linked PC is named as one.</summary>
        [Fact]
        public void TheQuestion_HasNoBoxWithoutAKey_AndNamesAPairedPc()
        {
            var rig = new Rig();
            rig.Ask();
            Assert.False(Assert.Single(rig.Page.Waiting).CanRemember);
            rig.Ask(name: "Living Room", from: "Studio PC", peer: "AB12");
            var item = rig.Page.Waiting[1];
            Assert.True(item.CanRemember);
            Assert.Equal(string.Format(S.Extras_RemotePlay_Ask_FromPc_Format, "Studio PC"), item.From);
        }

        /// <summary>Two places ask from one PC. The answer for one holds for
        /// that PC, so the box in the other's question follows it. Other news
        /// leaves what the user ticked alone.</summary>
        [Fact]
        public void TheControlBox_FollowsTheUsersWordOnTheSameDevice()
        {
            var rig = new Rig();
            foreach (string viewer in new[] { "tv", "phone" })
                rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            RequestItem tv = rig.Page.Waiting[0], phone = rig.Page.Waiting[1];
            Assert.Equal((false, false), (tv.Control, phone.Control));
            tv.Control = true;
            tv.AllowCommand.Execute(null);
            Assert.Same(phone, Assert.Single(rig.Page.Waiting));
            Assert.True(phone.Control);

            phone.Control = false;
            rig.Ask(rig.Key);
            Assert.False(phone.Control);
            phone.AllowCommand.Execute(null);
            Assert.False(rig.Sessions.Store.Devices.Single().Input);
        }

        /// <summary>A question stays the same object while it waits, since the
        /// card is showing it and its box may be ticked. A page that asks again
        /// under another name puts another question.</summary>
        [Fact]
        public void AQuestionStaysItself_UntilItIsAnotherQuestion()
        {
            var rig = new Rig();
            rig.Ask(rig.Key);
            var first = rig.Page.Waiting.Single();
            first.Remember = true;
            rig.Ask(WebSecrets.New(), "iPad", Tablet);
            Assert.Equal(2, rig.Page.Waiting.Count);
            Assert.Same(first, rig.Page.Waiting[0]);
            Assert.True(first.Remember);

            rig.Ask(rig.Key, "Pixel 9 Pro");
            Assert.Equal(new[] { "Pixel 9 Pro", "iPad" }.Select(n => string.Format(S.Extras_RemotePlay_Ask_Title_Format, n)).ToHashSet(),
                rig.Page.Waiting.Select(w => w.Title).ToHashSet());
            Assert.DoesNotContain(first, rig.Page.Waiting);
            Assert.All(rig.Page.Waiting, w => Assert.False(w.Remember));

            rig.Clock.Turn(TimeSpan.FromMinutes(2));
            Assert.Empty(rig.Page.Waiting);
        }

        /// <summary>The card's list holds a program's questions and a
        /// device's, in the order they came, the same items the pages
        /// show.</summary>
        [Fact]
        public void TheCardsList_HoldsBothKindsInTheOrderTheyCame()
        {
            var rig = new Rig();
            RequestItem Program(int id) => new(new PendingApproval(id, new ApprovalRequest(AutomationProgram.Unknown, "Import a profile", null),
                rig.Clock.Now, rig.Clock.Now.AddMinutes(2)), (_, _) => true);

            var before = Program(1);
            rig.Dash.AutomationRequests.Add(before);
            var all = rig.Dash.Requests;
            Assert.Same(before, Assert.Single(all));
            rig.Ask(rig.Key);
            var after = Program(2);
            rig.Dash.AutomationRequests.Add(after);
            Assert.Equal(new[] { before, rig.Page.Waiting[0], after }, all);
            rig.Dash.AutomationRequests.Remove(before);
            Assert.Equal(new[] { rig.Page.Waiting[0], after }, all);
            rig.Page.Waiting[0].DenyCommand.Execute(null);
            Assert.Same(after, Assert.Single(all));
            Assert.Same(all, rig.Dash.Requests);
        }

        // ─────────────────────────────────────────────
        //  Who watches
        // ─────────────────────────────────────────────

        /// <summary>A device that watches has a row with where it is and since
        /// when. A dropped connection says so in the same row. Stop ends the
        /// picture, and Stop and Block shuts a known device out.</summary>
        [Fact]
        public void AWatchersRow_SaysWhereAndSinceWhen_AndItsButtonsWork()
        {
            var rig = new Rig();
            var line = rig.Watch(rig.Key);
            var row = Assert.Single(rig.Page.Watching);
            string since = rig.Time(rig.Clock.Now);
            Assert.Equal(("Pixel 9", string.Format(S.Extras_RemotePlay_Watch_Format, Phone, since), true), (row.Name, row.Line, row.CanBlock));
            rig.Clock.Turn(60);
            rig.Sessions.Lost(line);
            Assert.Same(row, Assert.Single(rig.Page.Watching));
            Assert.Equal(string.Format(S.Extras_RemotePlay_Dropped_Format, Phone, since), row.Line);
            row.StopCommand.Execute(null);
            Assert.Empty(rig.Page.Watching);
            Assert.Equal(RemotePlayPermission.Ask, rig.Sessions.Store.Devices.Single().Permission);

            rig.Watch(rig.Key);
            Assert.Single(rig.Page.Watching).BlockCommand.Execute(null);
            Assert.False(rig.Page.IsWatched);
            Assert.Equal(RemotePlayPermission.Never, rig.Sessions.Store.Devices.Single().Permission);

            // Nothing to know it by: Block would shut nobody out.
            rig.Watch(from: Tablet);
            Assert.False(Assert.Single(rig.Page.Watching).CanBlock);
        }

        /// <summary>The row of a device that may control this PC says so. One on
        /// the plain address has no row in the Devices list, so nothing else
        /// would.</summary>
        [Fact]
        public void AWatchersRow_SaysThatItMayControlThisPc()
        {
            var rig = new Rig();
            var line = rig.Ask(from: Tablet);
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Single().Id, allow: true, remember: false, input: true));
            var row = Assert.Single(rig.Page.Watching);
            string since = rig.Time(rig.Clock.Now);
            Assert.False(rig.Page.HasDevices);
            Assert.Equal(string.Format(S.Extras_RemotePlay_Watch_Format, Tablet, since) + " " + S.Extras_RemotePlay_Watch_Control, row.Line);
            rig.Sessions.Lost(line);
            Assert.Equal(string.Format(S.Extras_RemotePlay_Dropped_Format, Tablet, since) + " " + S.Extras_RemotePlay_Watch_Control, row.Line);

            rig.Watch(rig.Key);
            rig.Page.Devices.Single().Control = true;
            Assert.EndsWith(S.Extras_RemotePlay_Watch_Control, rig.Page.Watching[1].Line);
            rig.Page.Devices.Single().Control = false;
            Assert.Equal(string.Format(S.Extras_RemotePlay_Watch_Format, Phone, since), rig.Page.Watching[1].Line);
        }

        /// <summary>A browser does not know the certificate PadForge made, and
        /// says so before it shows the page. The steps tell the user while the
        /// address is served with it.</summary>
        [Fact]
        public void TheSteps_NameTheBrowsersWarning_WhereThereIsOne()
        {
            var page = new Rig().Page;
            Assert.True(page.BrowserWarns);
            var raised = new List<string>();
            ((INotifyPropertyChanged)page).PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            page.ShowAddress("http://192.168.1.20:8080/play", null, https: false);
            Assert.False(page.BrowserWarns);
            Assert.Contains(nameof(page.BrowserWarns), raised);
            page.ShowAddress(null, null, https: true);
            Assert.False(page.BrowserWarns);
        }

        // ─────────────────────────────────────────────
        //  What the user decided
        // ─────────────────────────────────────────────

        /// <summary>A device's row says whether it watches, or when it last
        /// did: today by the time, another day with its date. A paired PC is
        /// called one.</summary>
        [Fact]
        public void ADevicesRow_SaysWhenItLastWatched()
        {
            var rig = new Rig();
            var line = rig.Watch(rig.Key);
            var row = Assert.Single(rig.Page.Devices);
            Assert.Equal(S.Extras_RemotePlay_Device_Watching, row.Line);
            var ended = rig.Clock.Now;
            rig.Sessions.Leave(line);
            Assert.Same(row, Assert.Single(rig.Page.Devices));
            Assert.Equal(string.Format(S.Extras_RemotePlay_Device_Last_Format, string.Format(S.Answer_When_Today_Format, rig.Time(ended))), row.Line);

            // The page reads its times again when it is shown.
            rig.Clock.Turn(TimeSpan.FromDays(2));
            rig.Page.Refresh();
            Assert.Equal(string.Format(S.Extras_RemotePlay_Device_Last_Format, rig.DayAndTime(ended)), row.Line);

            rig.Ask(WebSecrets.New(), "iPad", Tablet);
            rig.Page.Waiting.Single().Remember = true;
            rig.Page.Waiting.Single().DenyCommand.Execute(null);
            Assert.Equal(S.Extras_RemotePlay_Device_Never, rig.Page.Devices[1].Line);

            rig.Watch(name: "Living Room", from: "Studio PC", peer: "AB12");
            Assert.Equal(S.Extras_RemotePlay_Device_PairedPc + " " + S.Extras_RemotePlay_Device_Watching, rig.Page.Devices[2].Line);
        }

        /// <summary>The box shows what the store holds, whoever changed it, and
        /// a pick goes into the store. Never ends the picture too. Remove takes
        /// the device away, and it is a stranger again.</summary>
        [Fact]
        public void ThePermissionBox_AndRemove()
        {
            var rig = new Rig();
            var line = rig.Watch(rig.Key);
            var row = Assert.Single(rig.Page.Devices);
            Assert.Equal(new[] { S.Extras_RemotePlay_Permission_Always, S.Extras_RemotePlay_Permission_Ask, S.Extras_RemotePlay_Permission_Never }, row.Choices);
            Assert.Equal(1, row.Choice);
            var raised = new List<string>();
            row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            string id = rig.Sessions.Store.Devices.Single().Id;
            rig.Sessions.SetPermission(id, RemotePlayPermission.Always);
            Assert.Equal(0, row.Choice);
            Assert.Contains(nameof(row.Choice), raised);
            Assert.True(rig.Page.IsWatched);
            // A list that is being filled sets the box to nothing.
            row.Choice = -1;
            Assert.Equal((0, RemotePlayPermission.Always), (row.Choice, rig.Sessions.Store.Devices.Single().Permission));

            row.Choice = 2;
            Assert.Equal(RemotePlayPermission.Never, rig.Sessions.Store.Devices.Single().Permission);
            Assert.False(rig.Page.IsWatched);
            Assert.True(line.News.Completion.IsCompleted || line.News.TryRead(out _));

            row.RemoveCommand.Execute(null);
            Assert.False(rig.Page.HasDevices);
            rig.Ask(rig.Key);
            Assert.True(rig.Page.HasWaiting);
        }

        /// <summary>The switch shows whether a device may control this PC,
        /// whoever changed that, and counts at once.</summary>
        [Fact]
        public void TheControlSwitch_ShowsTheRight_AndSetsIt()
        {
            var rig = new Rig();
            rig.Watch(rig.Key);
            var row = Assert.Single(rig.Page.Devices);
            Assert.Equal((false, "RemotePlay_Control_" + row.Id), (row.Control, row.ControlId));
            row.Control = true;
            Assert.True(rig.Sessions.Store.Devices.Single().Input);
            Assert.True(rig.Sessions.AnyInput);

            var raised = new List<string>();
            row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            rig.Sessions.SetInput(row.Id, false);
            Assert.False(row.Control);
            Assert.Contains(nameof(row.Control), raised);
            Assert.False(rig.Sessions.AnyInput);
        }

        /// <summary>PadForge.xml read again shows its devices with no other
        /// news.</summary>
        [Fact]
        public void AListReadFromTheFile_IsShown()
        {
            var rig = new Rig();
            rig.Sessions.Store.Load(new[]
            {
                new RemotePlayDeviceData { Id = "d1", Name = "Pixel 9", KeyHash = new string('a', 64), Permission = RemotePlayPermission.Never, Added = rig.Clock.Now.UtcDateTime },
            });
            Assert.Equal(("Pixel 9", 2), (rig.Page.Devices.Single().Name, rig.Page.Devices.Single().Choice));
            rig.Sessions.Store.Load(null);
            Assert.False(rig.Page.HasDevices);
        }

        // ─────────────────────────────────────────────
        //  News, words and the address
        // ─────────────────────────────────────────────

        /// <summary>The sessions speak on any thread, often twice for one
        /// change. The interface gets one pass for all of it, and another for
        /// what comes after.</summary>
        [Fact]
        public void NewsThatComesTogether_MakesOnePass()
        {
            var rig = new Rig { Hold = true };
            rig.Watch(rig.Key, always: true);
            rig.Ask(WebSecrets.New(), "iPad", Tablet);
            Assert.Empty(rig.Page.Watching);
            Assert.Single(rig.Posted).Invoke();
            rig.Posted.Clear();
            Assert.Equal((1, 1, 1), (rig.Page.Watching.Count, rig.Page.Waiting.Count, rig.Page.Devices.Count));
            rig.Sessions.StopAll();
            Assert.Single(rig.Posted).Invoke();
            Assert.False(rig.Page.IsWatched);
        }

        /// <summary>A device that starts to watch is said once, by its name,
        /// whether the user or its permission let it. A question is not said,
        /// nor a device whose connection dropped and came back, nor another
        /// language, nor an end.</summary>
        [Fact]
        public void ADeviceThatStartsToWatch_IsSaidOnce()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                var rig = new Rig();
                var said = new List<string>();
                rig.Page.StartedWatching += names => said.Add(string.Join("|", names));

                var line = rig.Ask(rig.Key);
                string word = null;
                while (line.News.TryRead(out var news)) word = news.Resume ?? word;
                Assert.Empty(said);
                Assert.True(rig.Sessions.Answer(Assert.Single(rig.Sessions.Entries).Id, allow: true, remember: true));
                Assert.Equal(new[] { "Pixel 9" }, said);

                rig.Sessions.Lost(line);
                Assert.Equal(RemotePlayState.Interrupted, Assert.Single(rig.Sessions.Entries).State);
                Assert.Equal(new[] { "Pixel 9" }, rig.Page.Watchers);
                rig.Ask(rig.Key, resume: word);
                Assert.Equal(RemotePlayState.Allowed, Assert.Single(rig.Sessions.Entries).State);
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("es"));
                rig.Page.StopAllCommand.Execute(null);
                Assert.Empty(rig.Page.Watchers);
                Assert.Single(said);

                // The next time its permission lets it watch, and it is said.
                rig.Ask(rig.Key);
                Assert.Equal(new[] { "Pixel 9", "Pixel 9" }, said);
            }
            finally { Strings.ChangeCulture(before); }
        }

        /// <summary>Devices that start within one pass are said together, so
        /// one note names them all.</summary>
        [Fact]
        public void DevicesThatStartTogether_AreSaidTogether()
        {
            var rig = new Rig { Hold = true };
            var said = new List<string>();
            rig.Page.StartedWatching += names => said.Add(string.Join("|", names));
            rig.Watch(rig.Key);
            rig.Watch(WebSecrets.New(), "iPad", Tablet);
            Assert.Empty(said);
            Assert.Single(rig.Posted).Invoke();
            Assert.Equal(new[] { "Pixel 9|iPad" }, said);
        }

        /// <summary>Another language: the rows' times and the box's choices are
        /// given again, and each row stays the same object with its
        /// permission.</summary>
        [Fact]
        public void AnotherLanguage_RewordsTheRows()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                var rig = new Rig();
                rig.Sessions.Leave(rig.Watch(rig.Key, always: true));
                var row = Assert.Single(rig.Page.Devices);
                string english = row.Line;
                var raised = new List<string>();
                row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("es"));
                Assert.Same(row, Assert.Single(rig.Page.Devices));
                Assert.NotEqual(english, row.Line);
                Assert.Contains(nameof(row.Choices), raised);
                Assert.Contains(nameof(row.Choice), raised);
                Assert.Equal(0, row.Choice);
            }
            finally { Strings.ChangeCulture(before); }
        }

        /// <summary>The address comes with its code. One without HTTPS says so,
        /// and with no address there is nothing to say it of.</summary>
        [Fact]
        public void TheAddress_ComesWithItsCode()
        {
            var rig = new Rig();
            var page = rig.Page;
            Assert.Equal(("https://192.168.1.20:8080/play", true, true, false), (page.Address, page.HasAddress, page.HasQr, page.IsWithoutHttps));
            var code = page.Qr;
            page.ShowAddress("https://192.168.1.20:8080/play", null, https: true);
            Assert.Same(code, page.Qr);
            page.ShowAddress("http://192.168.1.20:8080/play", null, https: false);
            Assert.True(page.IsWithoutHttps);
            Assert.NotSame(code, page.Qr);
            page.ShowAddress(null, null, https: false);
            Assert.Equal((null, false, false, false), (page.Address, page.HasAddress, page.HasQr, page.IsWithoutHttps));
        }

        /// <summary>A PC in a ZeroTier network has a second address, for a
        /// device away from home. The card offers it beside the first one, with
        /// its own code, and goes back to the first when the network is gone.</summary>
        [Fact]
        public void AZeroTierNetwork_GivesTheCardASecondAddress()
        {
            const string Home = "https://192.168.1.20:8080/play", Away = "https://10.147.17.5:8080/play";
            var page = new Rig().Page;
            Assert.Equal((false, true, false), (page.HasZeroTier, page.IsAtHome, page.IsAway));

            page.ShowAddress(Home, null, https: true, Away);
            Assert.Equal((true, Home), (page.HasZeroTier, page.Address));
            var code = page.Qr;
            var raised = new List<string>();
            ((INotifyPropertyChanged)page).PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            page.IsAway = true;
            Assert.Equal((Away, false, true), (page.Address, page.IsAtHome, page.IsAway));
            Assert.NotSame(code, page.Qr);
            foreach (string name in new[] { nameof(page.Address), nameof(page.Qr), nameof(page.IsAtHome), nameof(page.IsAway) }) Assert.Contains(name, raised);

            // The two buttons of the choice each write their own part.
            page.IsAtHome = false;
            Assert.Equal(Away, page.Address);
            page.IsAtHome = true;
            Assert.Equal((Home, false), (page.Address, page.IsAway));

            page.IsAway = true;
            page.ShowAddress(Home, null, https: true);
            Assert.Equal((false, Home, true, false), (page.HasZeroTier, page.Address, page.IsAtHome, page.IsAway));
            page.ShowAddress(null, null, https: false);
            Assert.Equal((null, false, false), (page.Address, page.HasQr, page.HasZeroTier));
        }

        /// <summary>The rows are in the catalog, where Search and programs find
        /// them. A program may stop a picture. What gives or takes a right has
        /// nothing it could press or write.</summary>
        [Fact]
        public void TheRowsInTheCatalog_LetAProgramStopAPicture_AndNoMore()
        {
            var rig = new Rig();
            rig.Watch(rig.Key);
            rig.Watch(from: Tablet, name: "TV");
            int phone = rig.Page.Watching[0].Id, tv = rig.Page.Watching[1].Id;
            string device = rig.Sessions.Store.Devices.Single().Id;
            var items = rig.Page.CatalogItems();
            Assert.Equal(new[]
            {
                ("remoteplay/stop/" + phone, ReachClass.Free), ("remoteplay/block/" + phone, ReachClass.UsersOwn), ("remoteplay/stop/" + tv, ReachClass.Free),
                ("remoteplay/control/" + device, ReachClass.UsersOwn), ("remoteplay/permission/" + device, ReachClass.UsersOwn), ("remoteplay/remove/" + device, ReachClass.UsersOwn),
            }, items.Select(i => (i.Id, i.Reach)));
            Assert.All(items.Where(i => i.Reach == ReachClass.UsersOwn), i => Assert.True(i.Press == null && i.Write == null, i.Id));
            Assert.Equal((S.Common_Off, S.Extras_RemotePlay_Permission_Ask), (items[3].Read(), items[4].Read()));
            items[0].Press();
            Assert.Equal("TV", Assert.Single(rig.Page.Watching).Name);
        }
    }
}
