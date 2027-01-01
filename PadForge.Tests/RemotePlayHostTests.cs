using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// How Remote Play's side of the picture answers a browser: who gets an
    /// answer, one port for everybody on an address, and what the PC says when
    /// nothing gets through.
    /// </summary>
    public class RemotePlayHostTests
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

        private sealed class Rig
        {
            public readonly RemotePlaySessions Sessions = new(new RemotePlayStore()) { On = true };
            public readonly ConcurrentQueue<StreamViewer> Viewers = new();
            public readonly RemotePlayHost Host;
            public readonly IPEndPoint Local;

            public Rig()
            {
                Host = new RemotePlayHost(Sessions, () => new[] { new RemotePlayDisplay(@"\\.\DISPLAY1", 2560, 1600, true) }, (_, viewer) => Viewers.Enqueue(viewer));
                using var free = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                free.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                Local = (IPEndPoint)free.LocalEndPoint;
            }

            public RemotePlayLine Ask(string from) => Sessions.Ask(new RemotePlayAsk("Pixel 8", from, Pad: "p" + from.Length));

            public RemotePlayLine Allowed(string from)
            {
                var line = Ask(from);
                Assert.True(Sessions.Answer(Sessions.Entries.Last().Id, allow: true, remember: false));
                return line;
            }

            public string Answer(RemotePlayLine line, string offer) => Host.Answer(line, Local, offer, new LinkStreamWish(0, 1920, 1080, 60));

            public bool PortIsFree
            {
                get
                {
                    using var port = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    try { port.Bind(new IPEndPoint(IPAddress.Loopback, Local.Port)); return true; }
                    catch (SocketException) { return false; }
                }
            }
        }

        /// <summary>The last reason a line was told.</summary>
        private static RemotePlayEnd? End(RemotePlayLine line)
        {
            RemotePlayEnd? why = null;
            while (line.News.TryRead(out var news)) why = news.End;
            return why;
        }

        /// <summary>A device that waits for the user's answer gets none to its
        /// offer, and neither does one that was refused. Its session stays as it
        /// is, and no port is opened for it.</summary>
        /// <summary>A viewer gets three pictures in a hundred more than the
        /// display's rate at most (PicturePace). That has to be room for all that
        /// the display draws, also where Windows cut its rate to a whole
        /// number.</summary>
        [Theory]
        [InlineData(23.976, 24)]
        [InlineData(29.97, 30)]
        [InlineData(50, 50)]
        [InlineData(59.94, 60)]
        [InlineData(60.02, 60)]
        [InlineData(143.86, 144)]
        [InlineData(164.83, 164)]
        [InlineData(0, 0)] // Windows did not say
        public void ADisplaysRate_HasRoomForAllItDraws(double draws, int rate)
        {
            Assert.Equal(rate, RemotePlayDisplay.Whole((int)draws));
            Assert.True(rate * 1.03 >= draws);
        }

        [Fact]
        public void ADeviceThatMayNotWatch_GetsNoAnswer()
        {
            var rig = new Rig();
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            var line = rig.Ask("192.168.1.30");
            Assert.Null(rig.Answer(line, browser.Offer));
            Assert.Equal(RemotePlayState.Waiting, rig.Sessions.Entries.Single().State);
            Assert.True(rig.PortIsFree);
            rig.Sessions.Answer(rig.Sessions.Entries.Single().Id, allow: false, remember: false);
            Assert.Null(rig.Answer(line, browser.Offer));
            Assert.Empty(rig.Viewers);
        }

        /// <summary>Two devices on one address share its port, and it is closed
        /// with the last of them.</summary>
        [Fact]
        public void TwoDevices_ShareOnePort()
        {
            var rig = new Rig();
            using var one = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            using var two = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            RemotePlayLine first = rig.Allowed("192.168.1.30"), second = rig.Allowed("192.168.1.131");
            one.Take(rig.Answer(first, one.Offer));
            two.Take(rig.Answer(second, two.Offer));
            one.Shake();
            two.Shake();
            Assert.True(SpinWait.SpinUntil(() => rig.Viewers.All(v => !v.Starting), Soon));
            Assert.Equal(2, rig.Viewers.Count);
            rig.Sessions.Leave(first);
            Assert.True(one.HearsGoodbye(Soon));
            Assert.False(rig.PortIsFree);
            Assert.True(two.Check(nominate: false));
            rig.Sessions.Leave(second);
            Assert.True(two.HearsGoodbye(Soon));
            Assert.True(rig.PortIsFree);
        }

        /// <summary>Another program has the port, so no picture can be sent.
        /// The page in PadForge hears which port it is, and hears it once more
        /// when the port opened. A second viewer on an open port is no
        /// news.</summary>
        [Fact]
        public void AHeldPort_IsSaid_AndSoIsItsOpening()
        {
            var rig = new Rig();
            var held = new List<int>();
            rig.Host.PortHeld += held.Add;
            using var one = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            using var two = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            var line = rig.Allowed("192.168.1.30");
            using (var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true })
            {
                other.Bind(rig.Local);
                Assert.Null(rig.Answer(line, one.Offer));
                Assert.Equal(new[] { rig.Local.Port }, held);
                Assert.Equal(RemotePlayEnd.Failed, End(line));
            }
            Assert.NotNull(rig.Answer(rig.Allowed("192.168.1.30"), one.Offer));
            Assert.Equal(new[] { rig.Local.Port, 0 }, held);
            Assert.NotNull(rig.Answer(rig.Allowed("192.168.1.131"), two.Offer));
            Assert.Equal(2, held.Count);
            rig.Sessions.StopAll();
        }

        /// <summary>While Windows shows a security prompt or the lock screen,
        /// the picture stands still. The device hears it once, and once that it
        /// is over, whichever of its pictures says so.</summary>
        [Fact]
        public void WhileWindowsKeepsTheDesktop_TheDeviceIsToldOnce()
        {
            var rig = new Rig();
            using var one = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            using var two = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            var line = rig.Allowed("192.168.1.30");
            Assert.NotNull(rig.Answer(line, one.Offer));
            while (line.News.TryRead(out _)) { }
            foreach (bool held in new[] { false, true, true }) rig.Viewers.Last().Held(held);
            Assert.NotNull(rig.Answer(line, two.Offer));
            Assert.Equal(2, rig.Viewers.Count);
            foreach (bool held in new[] { false, false }) rig.Viewers.Last().Held(held);
            var told = new List<bool?>();
            while (line.News.TryRead(out var news)) told.Add(news.Held);
            Assert.Equal(new bool?[] { true, false }, told);
            rig.Sessions.StopAll();
        }

        /// <summary>Nothing of the browser's arrives: a firewall holds it back,
        /// or the phone is on another network. After eight seconds the page is
        /// told so. A phone in a pocket and one whose line dropped do not finish
        /// their connection either. They offer again when they are back, so
        /// their sessions stay.</summary>
        [Fact]
        public void APictureThatDoesNotGetThrough_SaysSo()
        {
            var rig = new Rig();
            var browsers = Enumerable.Range(0, 3).Select(_ => new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm)).ToArray();
            RemotePlayLine Offers(int i, string from)
            {
                var line = rig.Allowed(from);
                Assert.NotNull(rig.Answer(line, browsers[i].Offer));
                return line;
            }
            RemotePlayLine rests = Offers(0, "192.168.1.3"), away = Offers(1, "192.168.1.30"), seen = Offers(2, "192.168.1.130");
            rig.Sessions.Rest(rests, true);
            rig.Sessions.Lost(away);
            Assert.True(SpinWait.SpinUntil(() => rig.Sessions.Entries.Count < 3 && rig.Viewers.All(v => v.Ended), Soon));
            Assert.Equal(new[] { ("192.168.1.3", RemotePlayState.Allowed), ("192.168.1.30", RemotePlayState.Interrupted) },
                rig.Sessions.Entries.Select(e => (e.Address, e.State)));
            Assert.Equal(RemotePlayEnd.Unreachable, End(seen));
            Assert.Null(End(rests));
            Assert.True(SpinWait.SpinUntil(() => rig.PortIsFree, Soon));
            foreach (var browser in browsers) browser.Dispose();
        }
    }
}
