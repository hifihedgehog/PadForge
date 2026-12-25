using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;

namespace PadForge.Tests
{
    /// <summary>
    /// What becomes of a device's text that Windows has not got yet. It goes on
    /// while the device is only away: its page rests, its line or its connection
    /// is lost, or it makes a new offer. The user's word takes it back at once,
    /// also from a device that is away. Everything goes through the sessions,
    /// with the streams the program makes and the injector's queue. What the
    /// queue sends is read before it reaches Windows.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RemotePlayWaitingTextTests
    {
        private const string Phone = "192.168.1.30";
        private const string Ok = "'o'+ 'o'- 'k'+ 'k'-";

        /// <summary>A PC and one device that watches and may control
        /// it.</summary>
        private sealed class Rig : IDisposable
        {
            private readonly StandInDesktop _desk = new();
            private readonly TouchedScreen _screen = new();
            private readonly QueuedInput _sent;
            private readonly string _key = WebSecrets.New();
            private readonly bool _plain;
            public readonly TurnedClock Clock = new();
            public readonly RemotePlayStore Store;
            public readonly RemotePlaySessions Sessions;
            public readonly RemotePlayHost Host;
            public RemotePlayLine Line;
            public RemotePlayStream Stream;

            /// <param name="plain">It came by the plain address, so nothing of
            /// it is kept.</param>
            public Rig(bool plain = false)
            {
                _plain = plain;
                _sent = new QueuedInput(_desk);
                Store = new RemotePlayStore(Clock);
                Sessions = new RemotePlaySessions(Store, Clock) { On = true };
                Host = new RemotePlayHost(Sessions, () => new RemotePlayDisplay[] { new(StandInDesktop.Main, 1920, 1080, true), new(StandInDesktop.Left, 2560, 1440, false) },
                    (_, _) => { }, touches: _screen.Touches, desktop: _desk);
                Ask();
                Assert.True(Sessions.Answer(Entry.Id, allow: true, remember: false, input: true));
                Offer();
            }

            public RemotePlayEntry Entry => Assert.Single(Sessions.Entries);
            public string Id => Store.Devices.Single().Id;

            /// <summary>The device asks, or comes back.</summary>
            public void Ask()
                => Line = Sessions.Ask(_plain ? new RemotePlayAsk("Pixel 8", Phone, Pad: "p1", Plain: true) : new RemotePlayAsk("Pixel 8", Phone, _key));

            /// <summary>Its page makes an offer, and has a new connection
            /// then.</summary>
            public void Offer()
            {
                Stream = Host.Make(Line, new RemotePlayPictureTests.NoPath(), () => { }, new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) },
                    "640c", new LinkStreamWish(0, 1920, 1080, 60));
                Assert.True(Sessions.Show(Line, Stream));
            }

            public void Key(int scan, bool on)
                => Sessions.InputOf(Line).Apply(new PlayInputEvent(on ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, false, 0, (ushort)scan));

            public void Type(string text)
            {
                foreach (char c in text) Sessions.InputOf(Line).Apply(new PlayInputEvent(PlayInputKind.Character, false, c, 0));
            }

            /// <summary>The list in PadForge.xml is read again, changed by
            /// hand.</summary>
            public void Reload(Action<RemotePlayDeviceData> change)
            {
                var data = Store.Save();
                change(data.Single());
                Store.Load(data);
            }

            public string Sent() => _sent.Next();

            public void Dispose()
            {
                Sessions.On = false;
                Stream.End();
                _screen.Dispose();
                _sent.Dispose();
            }
        }

        /// <summary>How a device goes away without a word of the
        /// user's.</summary>
        private static readonly Dictionary<string, Action<Rig>> Away = new()
        {
            // The page lets go first and rests right after it.
            ["rest"] = rig =>
            {
                rig.Stream.Input.LetGo();
                rig.Sessions.Rest(rig.Line, true);
            },
            ["line"] = rig => rig.Sessions.Lost(rig.Line),
            ["sleep"] = rig => rig.Sessions.Awake(),
            ["connection"] = rig => rig.Stream.End(),
            ["window"] = rig =>
            {
                rig.Stream.End();
                rig.Sessions.Lost(rig.Line);
            },
            ["offer"] = rig => rig.Offer(),
        };

        /// <summary>A phone's keyboard hands over the last word as the page is
        /// left, and a long text goes on after that. What was held goes up
        /// behind it.</summary>
        [Theory]
        [InlineData("rest")]
        [InlineData("line")]
        [InlineData("sleep")]
        [InlineData("connection")]
        [InlineData("window")]
        [InlineData("offer")]
        public void ADeviceThatIsOnlyAway_HasItsTextTyped(string how)
        {
            using var rig = new Rig();
            rig.Key(0x2A, true);
            Assert.Equal("2A+", rig.Sent());
            rig.Type("ok");
            Away[how](rig);
            Assert.Equal(Ok + " 2A-", rig.Sent());
        }

        /// <summary>The device comes back, sees another display, or the user
        /// allows it what it has already. Nothing of the text is
        /// lost.</summary>
        [Fact]
        public void WhatTakesNothingAway_LeavesTheText()
        {
            foreach (var (what, act) in new (string, Action<Rig>)[]
                     {
                         ("seen again", rig => { Away["rest"](rig); rig.Sessions.Rest(rig.Line, false); }),
                         ("back on a new line", rig => { Away["line"](rig); rig.Ask(); }),
                         ("another page of it", rig => rig.Ask()),
                         ("another display", rig => rig.Sessions.Look(rig.Line, v => { v = v.Clone(); v.Display = StandInDesktop.Left; return v; })),
                         ("may control it", rig => rig.Sessions.SetInput(rig.Id, true)),
                         ("always", rig => rig.Sessions.SetPermission(rig.Id, RemotePlayPermission.Always)),
                         ("ask each time", rig => rig.Sessions.SetPermission(rig.Id, RemotePlayPermission.Ask)),
                         ("the same list", rig => rig.Reload(_ => { })),
                         ("no picture for it", rig =>
                         {
                             var late = rig.Host.Make(new RemotePlayLine(), new RemotePlayPictureTests.NoPath(), () => { }, new MediaPlan { Video = 96, VideoExtensions = new RtpExtensions(1, 0, 0, null) },
                                 "640c", new LinkStreamWish(0, 1920, 1080, 60));
                             late.End();
                         }),
                     })
            {
                using var rig = new Rig();
                rig.Type("ok");
                act(rig);
                Assert.Equal((what, Ok), (what, rig.Sent()));
            }
        }

        /// <summary>The user stops the device, or its session is over. Nothing it
        /// sent is typed after that, whether it is there, away or on another
        /// connection. A key that is down goes up.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("rest")]
        [InlineData("line")]
        [InlineData("sleep")]
        [InlineData("connection")]
        [InlineData("window")]
        [InlineData("offer")]
        public void TheUsersWord_TakesTheTextBack(string away)
        {
            bool lineless = away is "line" or "sleep" or "window";
            var words = new List<(string, Action<Rig>)>
            {
                ("stop", rig => Assert.True(rig.Sessions.Stop(rig.Entry.Id))),
                ("block", rig => Assert.True(rig.Sessions.Stop(rig.Entry.Id, block: true))),
                ("stop all", rig => rig.Sessions.StopAll()),
                ("control taken away", rig => rig.Sessions.SetInput(rig.Id, false)),
                ("a list without control", rig => rig.Reload(d => d.Input = false)),
                ("a list that blocks it", rig => rig.Reload(d => d.Permission = RemotePlayPermission.Never)),
                ("never", rig => rig.Sessions.SetPermission(rig.Id, RemotePlayPermission.Never)),
                ("forget", rig => rig.Sessions.Forget(rig.Id)),
                ("pause", rig => rig.Sessions.Pause(TimeSpan.FromHours(1))),
                ("off", rig => rig.Sessions.On = false),
                ("no picture", rig => rig.Sessions.End(rig.Stream, RemotePlayEnd.Failed)),
            };
            if (!lineless)
            {
                words.Add(("leave", rig => rig.Sessions.Leave(rig.Line)));
                words.Add(("fail", rig => rig.Sessions.Fail(rig.Line)));
                if (away != "rest") words.Add(("unconnected", rig => rig.Sessions.Unconnected(rig.Stream, RemotePlayEnd.Unreachable)));
            }
            else words.Add(("two minutes", rig =>
            {
                rig.Clock.Turn(RemotePlaySessions.Grace);
                Assert.Empty(rig.Sessions.Entries);
            }));
            foreach (var (word, act) in words)
            {
                using var rig = new Rig();
                rig.Key(0x2A, true);
                Assert.Equal("2A+", rig.Sent());
                rig.Type("some text");
                if (away != null) Away[away](rig);
                act(rig);
                Assert.Equal((word, "2A-"), (word, rig.Sent()));
            }
        }

        /// <summary>A new access code stops who came by the plain address, also
        /// while the page rests.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("rest")]
        [InlineData("connection")]
        public void ANewAccessCode_TakesTheTextBack(string away)
        {
            using var rig = new Rig(plain: true);
            rig.Type("some text");
            if (away != null) Away[away](rig);
            rig.Sessions.StopPlain();
            Assert.Equal("", rig.Sent());
        }

        /// <summary>Two places watch from one linked PC. The user allows the
        /// second one without control, which holds for that PC. The first one's
        /// page rests, and its text is taken back all the same.</summary>
        [Fact]
        public void AnAnswerWithoutControl_TakesTheOtherPlacesTextBack()
        {
            using var rig = new Rig();
            rig.Sessions.StopAll();
            RemotePlayLine Ask(string viewer) => rig.Sessions.Ask(new RemotePlayAsk("Living Room", "Living Room", Peer: "AB12", Viewer: viewer));
            rig.Line = Ask("tv");
            Assert.True(rig.Sessions.Answer(rig.Entry.Id, allow: true, remember: false, input: true));
            rig.Offer();
            rig.Type("some text");
            Away["rest"](rig);
            Ask("phone");
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[1].Id, allow: true, remember: false, input: false));
            Assert.Equal("", rig.Sent());
        }

        /// <summary>Another device's text goes on when the user stops this
        /// one.</summary>
        [Fact]
        public void AStop_LeavesAnotherDevicesText()
        {
            using var rig = new Rig();
            int first = rig.Entry.Id;
            rig.Type("some text");
            var line = rig.Sessions.Ask(new RemotePlayAsk("Tablet", "192.168.1.31", WebSecrets.New()));
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries[1].Id, allow: true, remember: false, input: true));
            rig.Line = line;
            var former = rig.Stream;
            rig.Offer();
            rig.Type("ok");
            Away["rest"](rig);
            Assert.True(rig.Sessions.Stop(first));
            Assert.Equal(Ok, rig.Sent());
            former.End();
        }

        /// <summary>Alt is down while text waits, and the user stops the device.
        /// Ctrl is tapped before Alt goes up, so that no menu opens, and the text
        /// is gone.</summary>
        [Fact]
        public void AltHeldWhileTextWaits_OpensNoMenuAtTheStop()
        {
            using var rig = new Rig();
            rig.Key(0x38, true);
            Assert.Equal("38+", rig.Sent());
            rig.Type("some text");
            Assert.True(rig.Sessions.Stop(rig.Entry.Id));
            Assert.Equal("11/1D+ 11/1D- 38-", rig.Sent());
        }
    }
}
