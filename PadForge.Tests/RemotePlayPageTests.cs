using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play's page in a browser of its own making: js/play_client.js
    /// and the scripts play.html links before it run in Jint on that page's
    /// elements, with sockets, a video, a clock and storage the test drives. It
    /// holds what the page says at each step, how it comes back after a dropped
    /// line, how the picture starts and starts again, what it sends of its
    /// pad, of fingers, mouse and keys, and where the pad and the bar are
    /// drawn.
    /// </summary>
    public class RemotePlayPageTests
    {
        private const string Phone = "Mozilla/5.0 (Linux; Android 16) Mobile";
        private static readonly string Html = Web("play.html");

        private static string Web(params string[] parts)
            => ExtrasPageTests.RepoText(new[] { "PadForge.App", "WebAssets" }.Concat(parts).ToArray());

        // ─────────────────────────────────────────────
        //  Asking and hearing
        // ─────────────────────────────────────────────

        /// <summary>A page asks as it opens, by the name its phone goes by.
        /// What it is called on the plain address, and what was picked, are
        /// kept for its next visit.</summary>
        [Fact]
        public void APageAsksAsItOpens()
        {
            var page = new Page().Load();
            Assert.Equal("wss://192.168.1.24:8080/play/socket", page.Text("sockets[0].url"));
            Assert.Equal(("asking", "Connecting", "", ""), page.Card);
            page.Run("emit(0, 'open')");
            var ask = page.Read("sockets[0].sent[0]");
            Assert.Equal(("ask", "Android phone", JsonValueKind.Null),
                (ask.GetProperty("type").GetString(), ask.GetProperty("name").GetString(), ask.GetProperty("resume").ValueKind));
            Assert.Matches("^p[0-9a-f]{24}$", ask.GetProperty("pad").GetString());
            // The page starts from the view the PC gives a new device.
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new RemotePlayView().ForPage()), ask.GetProperty("view")));

            var next = new Page(kept: page.Text("localStorage.getItem('padforge_play')")).Load().Run("emit(0, 'open')");
            Assert.Equal(ask.GetProperty("pad").GetString(), next.Text("sockets[0].sent[0].pad"));
            Assert.Equal("ws://192.168.1.24:8080/play/socket", new Page(protocol: "http:").Load().Text("sockets[0].url"));
            // A page that shows one of several PCs says which one in its address, and the talk's address does too.
            Assert.Equal("wss://192.168.1.24:8080/play/socket?pc=ab12", new Page(before: "location.search = '?pc=ab12'").Load().Text("sockets[0].url"));
        }

        /// <summary>One address can show several PCs. The pad's name, what was
        /// picked, and what brings a dropped picture back are kept for each of
        /// them. The plain address's access code changes none of it.</summary>
        [Fact]
        public void EachPcHasItsOwnValues_InTheSameBrowser()
        {
            var first = new Page(before: "location.search = '?pc=ab12'").Load().Run("emit(0, 'open')");
            first.Hear("""{"type":"allowed","pc":"STUDY","seconds":0,"resume":"r1","pad":null,"view":{"quality":"fastest"}}""");
            string kept = first.Text("localStorage.getItem('padforge_play?pc=ab12')");
            Assert.Equal("null", first.Json("localStorage.getItem('padforge_play')"));
            Assert.Equal("r1", first.Text("sessionStorage.getItem('padforge_play_resume?pc=ab12')"));

            string stored = "localStorage.setItem('padforge_play?pc=ab12', " + JsonSerializer.Serialize(kept) + "); sessionStorage.setItem('padforge_play_resume?pc=ab12', 'r1'); ";
            JsonElement Ask(string search) => new Page(before: stored + "location.search = '" + search + "'").Load().Run("emit(0, 'open')").Read("sockets[0].sent[0]");
            string pad = first.Text("sockets[0].sent[0].pad");
            foreach (string search in new[] { "?pc=ab12", "?code=4711&pc=ab12", "?pc=ab12&code=4711" })
            {
                var again = Ask(search);
                Assert.Equal((pad, "r1", "fastest"), (again.GetProperty("pad").GetString(), again.GetProperty("resume").GetString(), again.GetProperty("view").GetProperty("quality").GetString()));
            }
            foreach (string search in new[] { "", "?code=4711", "?pc=cd34" })
            {
                var other = Ask(search);
                Assert.NotEqual(pad, other.GetProperty("pad").GetString());
                Assert.Equal((JsonValueKind.Null, "balanced"), (other.GetProperty("resume").ValueKind, other.GetProperty("view").GetProperty("quality").GetString()));
            }
        }

        /// <summary>The card on the PC names the phone by what its owner typed
        /// on the home page and by its model, where the browser gives
        /// either.</summary>
        [Theory]
        [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 19_1 like Mac OS X)", null, null, "iPhone")]
        [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 19_1 like Mac OS X)", null, "Ann", "Ann (iPhone)")]
        [InlineData(Phone, "Pixel 8", null, "Pixel 8")]
        [InlineData(Phone, "Pixel 8", "Ann", "Ann (Pixel 8)")]
        [InlineData(Phone, "", "Ann", "Ann (Android phone)")]
        [InlineData("Mozilla/5.0 (Linux; Android 16; SM-X710) Safari/537.36", null, null, "Android tablet")]
        [InlineData("Mozilla/5.0 (X11; Linux x86_64)", null, "Ann", "Ann")]
        [InlineData("Mozilla/5.0 (X11; Linux x86_64)", null, null, "")]
        public void ThePhonesName(string agent, string model, string typed, string name)
        {
            var page = new Page(agent: agent);
            if (model != null)
                page.Run("navigator.userAgentData = { getHighEntropyValues: function () { return Promise.resolve({ model: " + JsonSerializer.Serialize(model) + " }); } };");
            if (typed != null) page.Run("localStorage.setItem('padforge_viewer_name', " + JsonSerializer.Serialize(typed) + ")");
            Assert.Equal(name, page.Load().Run("emit(0, 'open')").Text("sockets[0].sent[0].name"));
        }

        /// <summary>An iPad says that it is a Mac, and so does an iPhone that
        /// asks for desktop websites. Fingers on the glass tell both from a Mac,
        /// and the long screen tells the iPhone from the iPad, held either
        /// way.</summary>
        [Theory]
        [InlineData(5, 393, 852, "iPhone")]
        [InlineData(5, 852, 393, "iPhone")]
        [InlineData(5, 375, 667, "iPhone")]
        [InlineData(5, 744, 1133, "iPad")]
        [InlineData(5, 1133, 744, "iPad")]
        [InlineData(5, 1024, 1366, "iPad")]
        [InlineData(0, 1728, 1117, "Mac")]
        public void ADeviceThatSaysItIsAMac(int fingers, int width, int height, string name)
        {
            var page = new Page(agent: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/19.1 Safari/605.1.15",
                before: $"navigator.maxTouchPoints = {fingers}; var screen = {{ width: {width}, height: {height} }};");
            Assert.Equal(name, page.Load().Run("emit(0, 'open')").Text("sockets[0].sent[0].name"));
        }

        /// <summary>While the card waits, the page counts its time down and
        /// offers to give up, which tells the PC.</summary>
        [Fact]
        public void WhileTheCardWaits_ThePageCountsDown()
        {
            var page = new Page().Load().Run("emit(0, 'open')");
            page.Hear("""{"type":"waiting","pc":"STUDY","seconds":60,"resume":"r1","pad":null,"view":{}}""");
            Assert.Equal(("waiting", "Allow It on STUDY", "A card on the PC asks whether to show its screen here. It waits 1:00.", "Cancel"), page.Card);
            page.Run("advance(51000)");
            Assert.EndsWith("It waits 0:09.", page.Card.Line);
            Assert.Equal(1, page.Number("sockets.length"));
            page.Click("act");
            Assert.Equal("""{"type":"leave"}""", page.Json("sockets[0].sent[1]"));
            Assert.Equal(("idle", "Remote Play", "", "Play"), page.Card);
            page.Run("emit(0, 'close'); advance(60000)");
            Assert.Equal(1, page.Number("sockets.length"));
            page.Click("act");
            Assert.Equal(("asking", 2), (page.Card.State, page.Number("sockets.length")));
        }

        /// <summary>A line that drops is tried again, soon and then less often,
        /// with the word that brings its picture back. After the two minutes
        /// the PC keeps that picture, the page gives up and says so.</summary>
        [Fact]
        public void ADroppedLine_IsTriedAgainForTwoMinutes()
        {
            var page = new Page().Load().Run("emit(0, 'open')");
            page.Hear("""{"type":"allowed","pc":"STUDY","seconds":0,"resume":"r1","pad":null,"view":{}}""");
            Assert.Equal(("starting", "Starting the Picture", "", "Cancel"), page.Card);
            double from = page.Number("clock");
            page.Run("emit(0, 'close')");
            Assert.Equal(("lost", "Reconnecting", "The connection to STUDY dropped.", "Cancel"), page.Card);
            int tries = 1;
            foreach (int wait in new[] { 500, 1000, 2000, 3000, 5000, 5000 })
            {
                page.Run($"advance({wait - 1})");
                Assert.Equal(tries, page.Number("sockets.length"));
                page.Run("advance(1)");
                Assert.Equal(++tries, page.Number("sockets.length"));
                page.Run("emit(sockets.length - 1, 'close')");
            }
            page.Run("advance(5000); emit(sockets.length - 1, 'open')");
            Assert.Equal("r1", page.Text("sockets[sockets.length - 1].sent[0].resume"));
            while (page.Card.State == "lost") page.Run("emit(sockets.length - 1, 'close'); if (document.body.attributes['data-state'] === 'lost') advance(5000)");
            Assert.InRange(page.Number("clock") - from, 120_000, 126_000);
            Assert.Equal(("ended", "Connection Lost", "STUDY did not come back.", "Try Again"), page.Card);
            Assert.Equal("null", page.Json("sessionStorage.getItem('padforge_play_resume')"));
            double last = page.Number("sockets.length");
            page.Run("advance(60000)");
            Assert.Equal(last, page.Number("sockets.length"));
        }

        /// <summary>The line of a phone in a pocket drops at once. When the page
        /// is seen again an hour later, its two minutes begin then.</summary>
        [Fact]
        public void APhoneThatWasPutAway_HasItsTwoMinutes()
        {
            var page = Playing().Run("hide(true); emit(0, 'close'); advance(3600000); hide(false)");
            Assert.Equal(("lost", 2), (page.Card.State, page.Number("sockets.length")));
            page.Run("emit(1, 'close')");
            Assert.Equal(("lost", "Reconnecting", "The connection to STUDY dropped.", "Cancel"), page.Card);
            page.Run("advance(500); emit(2, 'open')");
            Assert.Equal("r1", page.Text("sockets[2].sent[0].resume"));
        }

        /// <summary>A PC that does not answer at all is not called dropped. The
        /// page says so after five seconds, also while its first try still
        /// hangs, and goes on trying.</summary>
        [Fact]
        public void APcThatNeverAnswers()
        {
            var page = new Page(kept: """{"pc":"STUDY"}""").Load().Run("advance(4999)");
            Assert.Equal(("asking", "Connecting", "", ""), page.Card);
            page.Run("advance(1)");
            Assert.Equal(("asking", "No Answer Yet", "STUDY does not answer. This page keeps trying.", ""), page.Card);
            page.Run("emit(0, 'close'); advance(500)");
            Assert.Equal(("No Answer Yet", 2), (page.Card.Title, page.Number("sockets.length")));
            // Asked again, it has as long again.
            page.Run("while (document.body.attributes['data-state'] === 'asking') { emit(sockets.length - 1, 'close'); advance(5000); }");
            Assert.Equal("Connection Lost", page.Card.Title);
            Assert.Equal("Connecting", page.Click("act").Card.Title);
        }

        /// <summary>A page that opens where nobody sees it asks nothing. Seen
        /// at last it asks, and the PC gets its five seconds from
        /// then.</summary>
        [Fact]
        public void APageThatOpensHidden_AsksWhenItIsSeen()
        {
            var page = new Page(before: "document.hidden = true").Load().Run("advance(10000)");
            Assert.Equal(0, page.Number("sockets.length"));
            page.Run("hide(false)");
            Assert.Equal((1, "asking", "Connecting"), (page.Number("sockets.length"), page.Card.State, page.Card.Title));
            Assert.Equal("Connecting", page.Run("advance(4999)").Card.Title);
            Assert.Equal("No Answer Yet", page.Run("advance(1)").Card.Title);
        }

        /// <summary>The PC ends a card whose time is over. Where it says
        /// nothing, the line is dead and the page dials anew. The card has its
        /// whole time first, and a page nobody sees ends nothing.</summary>
        [Fact]
        public void ACardWhoseTimeIsOver_OnADeadLine()
        {
            Page Waiting() => new Page().Load().Run("emit(0, 'open')")
                .Hear("""{"type":"waiting","pc":"STUDY","seconds":60,"resume":"r1","pad":null,"view":{}}""");
            var page = Waiting().Run("advance(67999)");
            Assert.Equal((1, 0, "waiting"), (page.Number("sockets.length"), page.Number("sockets[0].closeCalls"), page.Card.State));
            page.Run("advance(1)");
            Assert.Equal((1, "lost", "Reconnecting"), (page.Number("sockets[0].closeCalls"), page.Card.State, page.Card.Title));
            page.Run("advance(500); emit(1, 'open')");
            Assert.Equal("r1", page.Text("sockets[1].sent[0].resume"));

            page = Waiting().Run("advance(10000); hide(true); advance(3600000)");
            Assert.Equal((1, 0, "waiting"), (page.Number("sockets.length"), page.Number("sockets[0].closeCalls"), page.Card.State));
            Assert.Equal("waiting", page.Run("hide(false); advance(7999)").Card.State);
            Assert.Equal(2, page.Run("advance(501)").Number("sockets.length"));

            // Seen again while the card still waits, it has the rest of its time.
            page = Waiting().Run("advance(10000); hide(true); advance(10000); hide(false); advance(47999)");
            Assert.Equal(("waiting", 1), (page.Card.State, page.Number("sockets.length")));
            Assert.Equal("lost", page.Run("advance(1)").Card.State);
        }

        /// <summary>Every reason the PC can end a talk with has its own words
        /// here, and the way on.</summary>
        [Fact]
        public void EveryEnd_HasItsWords()
        {
            var titles = Enum.GetNames<RemotePlayEnd>().ToDictionary(n => n, n =>
            {
                var page = Allowed();
                page.Hear("{\"type\":\"ended\",\"why\":\"" + char.ToLowerInvariant(n[0]) + n.Substring(1) + "\",\"seconds\":0}");
                var card = page.Card;
                Assert.Equal(n == "Left" ? "idle" : "ended", card.State);
                Assert.Contains(card.Act, new[] { "Play", "Play Again", "Play Here", "Ask Again", "Try Again" });
                Assert.DoesNotContain("{", card.Line);
                return card.Title;
            });
            Assert.Equal(15, titles.Count);
            // "No Picture" is also what an end without words of its own is called.
            Assert.Equal(new[] { "Failed", "Unreachable" }, titles.Where(t => t.Value == "No Picture").Select(t => t.Key).OrderBy(k => k));
            Assert.Equal(("Not Allowed", "Not Allowed", "Not Yet"), (titles["Refused"], titles["Blocked"], titles["TooSoon"]));
        }

        /// <summary>These ends have more than one cause, and their words are so
        /// for each. The wait after a no is the address's, which several devices
        /// can have. Remote Play is off for a page also while the engine stands
        /// still or PadForge is closed.</summary>
        [Theory]
        [InlineData("tooSoon", "Not Yet", "STUDY takes no new request from this address yet.")]
        [InlineData("off", "Remote Play Is Not Running", "Open PadForge on STUDY, and check that its engine is started and Remote Play is on.")]
        public void AnEndWithSeveralCauses_IsTrueForEach(string why, string title, string line)
        {
            var card = Allowed().Hear("{\"type\":\"ended\",\"why\":\"" + why + "\",\"seconds\":0}").Card;
            Assert.Equal((title, line), (card.Title, card.Line));
        }

        /// <summary>A PC sends no picture without an encoder, while another
        /// program has its port, over a connection that could not be secured
        /// and from a display that gives none. The page and the window that
        /// shows another PC say the same of it, and it is so for each.</summary>
        [Fact]
        public void APcThatSendsNoPicture_BlamesNoSingleCause()
        {
            const string line = "STUDY could not send the picture. If it has an N edition of Windows, install the Media Feature Pack there.";
            var card = Allowed().Hear("""{"type":"ended","why":"failed","seconds":0}""").Card;
            Assert.Equal(("No Picture", line), (card.Title, card.Line));
            Assert.Equal(line, string.Format(LocaleFiles.Read("Strings.resx")["Watch_Failed_Line_Format"], "STUDY"));
        }

        /// <summary>A PC whose access code was replaced refuses the page and
        /// each of its sockets. No socket says why, so a press of Play also asks
        /// for the page, and the PC's own page about the code comes up. Any
        /// other PC is asked as ever.</summary>
        [Theory]
        [InlineData(405, 0)]
        [InlineData(403, 1)]
        public void PlayAgain_AfterTheCodeWasReplaced(int status, int reloads)
        {
            var page = Allowed().Hear("""{"type":"ended","why":"stopped","seconds":0}""");
            Assert.Equal("[]", page.Json("checks"));
            page.Run($"status = {status}").Click("act");
            Assert.Equal((2, "asking"), (page.Number("sockets.length"), page.Card.State));
            Assert.Equal(("""["HEAD https://192.168.1.24:8080/play"]""", reloads), (page.Json("checks"), page.Number("reloads")));
        }

        /// <summary>After a No the button waits as long as the PC refuses to
        /// ask again. During a pause it does not, since the user may end that
        /// at any time.</summary>
        [Fact]
        public void AfterANo_TheButtonWaits()
        {
            var page = Allowed().Hear("""{"type":"ended","why":"refused","seconds":30}""");
            Assert.Equal(("ended", "Not Allowed", "The answer on STUDY was Don’t Allow.", "Ask Again in 0:30"), page.Card);
            Assert.True(page.Is("nodes.act.disabled && nodes.playButton.disabled"));
            page.Run("advance(29500)");
            Assert.Equal("Ask Again in 0:01", page.Card.Act);
            page.Run("advance(500)");
            Assert.Equal("Ask Again", page.Card.Act);
            Assert.False(page.Is("nodes.act.disabled || nodes.playButton.disabled"));

            page = Allowed().Hear("""{"type":"ended","why":"paused","seconds":3600}""");
            Assert.Equal(("ended", "Remote Play Is Paused", "It is back at 18:13.", "Try Again"), page.Card);
            Assert.False(page.Is("nodes.act.disabled"));
            page = Allowed().Hear("""{"type":"ended","why":"paused","seconds":86400}""");
            Assert.Equal("It is back Thursday 17:13.", page.Card.Line);
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        /// <summary>Once the PC allows it, the page offers to receive: the
        /// picture and both channels of the sound, for the phone's own pixels
        /// as they are held sideways. It plays with the first picture on the
        /// screen, and without sound until it is touched.</summary>
        [Fact]
        public void ThePicture_Starts()
        {
            var page = Allowed();
            Assert.Equal("[]", page.Json("sockets[0].sent.slice(1)"));
            page.Run("advance(400)");
            var offer = page.Read("sockets[0].sent[1]");
            Assert.Equal(("offer", 1), (offer.GetProperty("type").GetString(), offer.GetProperty("turn").GetInt32()));
            Assert.Equal("""{"width":2532,"height":1170,"rate":60,"codecs":[{"codec":"h264","width":2532,"height":1170}]}""", page.Json("sockets[0].sent[1].stream"));
            Assert.Contains("a=fmtp:111 minptime=10;useinbandfec=1;stereo=1\r\n", offer.GetProperty("sdp").GetString());
            Assert.Equal("""["video recvonly","audio recvonly"]""", page.Json("peers[0].takes"));

            page.Run("reply(0, 1)");
            Assert.Equal("the PC's", page.Text("peers[0].answer.sdp"));
            Assert.Equal(("starting", "Starting the Picture", "", "Cancel"), page.Card);
            page.Run("nodes.picture.frame()");
            Assert.Equal("playing", page.Card.State);
            Assert.True(page.Is("nodes.picture.muted"));
        }

        /// <summary>A phone that draws 120 pictures a second gets them only
        /// where its decoder says it keeps up.</summary>
        [Theory]
        [InlineData(null, 60)]
        [InlineData("{ smooth: true, powerEfficient: true }", 120)]
        [InlineData("{ smooth: true, powerEfficient: false }", 60)]
        [InlineData("{ smooth: false, powerEfficient: true }", 60)]
        public void AFastScreen_GetsFastPictures(string can, int rate)
        {
            var page = can == null ? new Page() : Decoding("what.type === 'webrtc' && /^video\\/H264;/.test(what.video.contentType) ? " + can + " : {}");
            page.Load().Run("for (var i = 0; i < 11; i++) { clock += 1000 / 120; frame(); }");
            page.Run("emit(0, 'open')").Hear(Allows).Run("advance(0)");
            Assert.Equal((rate, "h264"), (page.Number("sockets[0].sent[1].stream.rate"), page.Text(Codecs(1))));
            if (can != null) Assert.Equal("[[1920,1080,120]]", page.Json("asked.filter(function (v) { return v.framerate > 60; }).map(function (v) { return [v.width, v.height, v.framerate]; })"));
        }

        /// <summary>A screen that draws more than 120 pictures a second gets as many,
        /// up to 240, where the decoder says it keeps up with them. Where it says so
        /// for 120 alone, the page asks for 120. A browser's rounded clock misses the
        /// screen's own rate by one or two, and a screen that draws 240 would show
        /// one of 239 pictures twice.</summary>
        [Theory]
        [InlineData(144, "{ smooth: true, powerEfficient: true }", 144, "[120,144]")]
        [InlineData(165, "{ smooth: true, powerEfficient: true }", 165, "[120,165]")]
        [InlineData(239.76, "{ smooth: true, powerEfficient: true }", 240, "[120,240]")]
        [InlineData(239.2, "{ smooth: true, powerEfficient: true }", 240, "[120,240]")]
        [InlineData(170, "{ smooth: true, powerEfficient: true }", 170, "[120,170]")]
        [InlineData(360, "{ smooth: true, powerEfficient: true }", 240, "[120,240]")]
        [InlineData(240, "{ smooth: what.video.framerate <= 120, powerEfficient: true }", 120, "[120,240]")]
        [InlineData(240, "{ smooth: what.video.framerate <= 60, powerEfficient: true }", 60, "[120,240]")]
        [InlineData(120, "{ smooth: true, powerEfficient: true }", 120, "[120]")]
        [InlineData(90, "{ smooth: true, powerEfficient: true }", 60, "[]")]
        public void AVeryFastScreen_GetsAsManyPicturesAsItDraws(double draws, string can, int rate, string asked)
        {
            var page = Decoding("/^video\\/H264;/.test(what.video.contentType) ? " + can + " : {}");
            page.Load().Run($"for (var i = 0; i < 11; i++) {{ clock += 1000 / {draws.ToString(System.Globalization.CultureInfo.InvariantCulture)}; frame(); }}");
            page.Run("emit(0, 'open')").Hear(Allows).Run("advance(0)");
            Assert.Equal(rate, page.Number("sockets[0].sent[1].stream.rate"));
            Assert.Equal(asked, page.Json("asked.filter(function (v) { return v.framerate > 60; }).map(function (v) { return v.framerate; })"));
        }

        /// <summary>A page that loads in a tab nobody looks at draws nothing, so its
        /// screen is measured once it is seen.</summary>
        [Fact]
        public void AFastScreen_IsMeasuredOnceThePageIsSeen()
        {
            var page = new Page(before: "document.hidden = true; navigator.mediaCapabilities = { decodingInfo: function () { return Promise.resolve({ smooth: true, powerEfficient: true }); } };")
                .Load().Run("advance(60000); hide(false); for (var i = 0; i < 11; i++) { clock += 1000 / 144; frame(); }");
            page.Run("emit(0, 'open')").Hear(Allows).Run("advance(0)");
            Assert.Equal(144, page.Number("sockets[0].sent[1].stream.rate"));
            Assert.Equal(60, new Page(before: "document.hidden = true").Load().Run("advance(60000); hide(false); emit(0, 'open')").Hear(Allows).Run("advance(400)")
                .Number("sockets[0].sent[1].stream.rate"));
        }

        /// <summary>The room is the screen's own pixels, whatever the browser's
        /// zoom. Chromium has the zoom in the ratio of the pixels and not in the
        /// screen's size, Firefox has it in both, and Safari in neither. Chromium on
        /// Android lays a desktop's page out wider and shows all of it smaller, and
        /// that is no zoom.</summary>
        [Theory]
        [InlineData("Google Inc.", 1920, 1080, 1, 1920, 1, 1920, "1920x1080")]
        [InlineData("Google Inc.", 1920, 1080, 0.5, 3840, 1, 1920, "1920x1080")]
        [InlineData("Google Inc.", 2560, 1440, 1.2, 1980, 1, 1600, "3840x2160")]
        [InlineData("Google Inc.", 412, 915, 1.3125, 824, 1, 412, "2402x1082")]
        [InlineData("Google Inc.", 412, 915, 2.625, 980, 0.42, 412, "2402x1082")]
        [InlineData("Google Inc.", 1920, 1080, 1, 960, 1, 0, "1920x1080")]
        [InlineData("", 3840, 2160, 0.5, 3840, 1, 3840, "1920x1080")]
        [InlineData("Apple Computer, Inc.", 1512, 982, 2, 3024, 1, 1512, "3024x1964")]
        public void TheRoom_IsTheScreensOwnPixelsAtAnyZoom(string vendor, int width, int height, double ratio, int inside, double pinch, int window, string room)
        {
            var page = new Page(before: FormattableString.Invariant($"screen = {{ width: {width}, height: {height} }}; window.devicePixelRatio = {ratio}; navigator.vendor = '{vendor}'; ")
                + FormattableString.Invariant($"viewport.width = {inside}; viewport.scale = {pinch}; window.outerWidth = {window};"));
            page.Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400)");
            Assert.Equal(room, page.Text("sockets[0].sent[1].stream.width + 'x' + sockets[0].sent[1].stream.height"));
        }

        /// <summary>A window that went to another display has another screen, and so
        /// has a phone that was unfolded. The PC hears what that one takes and how
        /// often it draws. A phone that is turned has the same one, whatever its
        /// browser says on the way there, and so has a page whose zoom another
        /// rounding comes with.</summary>
        [Fact]
        public void AnotherScreen_GetsAPictureOfItsOwnSize()
        {
            var page = new Page(width: 412, height: 915, before: "navigator.vendor = 'Google Inc.'; window.devicePixelRatio = 2; window.outerWidth = 412; "
                + "navigator.mediaCapabilities = { decodingInfo: function () { return Promise.resolve({ smooth: true, powerEfficient: true }); } };");
            string Told() => page.Text("sockets[0].sent.splice(0).filter(function (m) { return m.stream; }).map(function (m) { return m.type + ' ' + m.stream.width + 'x' + m.stream.height + ' at ' + m.stream.rate; }).join(', ')");
            page.Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400)");
            Assert.Equal("offer 1830x824 at 60", Told());
            page.Run("viewport.width = 915; fire(window, 'resize'); advance(100); window.outerWidth = 915; screen = { width: 915, height: 412 }; fire(window, 'resize'); advance(1000)");
            page.Run("window.devicePixelRatio = 2.2; screen = { width: 832, height: 374 }; fire(window, 'resize'); advance(1000)");
            Assert.Equal("", Told());
            page.Run("window.devicePixelRatio = 2; screen = { width: 1088, height: 906 }; viewport.width = window.outerWidth = 1088; fire(window, 'resize'); advance(500)")
                .Run("for (var i = 0; i < 11; i++) { clock += 1000 / 120; frame(); } advance(0)");
            Assert.Equal("view 2176x1812 at 120", Told());
        }

        /// <summary>A browser that has just started may hold the page for seconds
        /// before it can say what it decodes. So the PC is asked first, and the
        /// browser only then, once. It hears every question at the same time, so
        /// the page waits no longer for many sizes than for one.</summary>
        [Fact]
        public void ThePcIsAsked_BeforeTheBrowserIs()
        {
            var page = Decoding("{ smooth: true, powerEfficient: true }").Load().Run("emit(0, 'open')");
            Assert.Equal(("ask", 0), (page.Text("sockets[0].sent[0].type"), page.Number("asked.length")));
            double asked = page.Run("advance(400)").Number("asked.length");
            Assert.NotEqual(0, asked);
            page.Run("emit(0, 'close'); advance(500); emit(1, 'open')").Run("advance(400)");
            Assert.Equal(("ask", asked), (page.Text("sockets[1].sent[0].type"), page.Number("asked.length")));
            Assert.Equal(asked, Decoding("new Promise(function () { })").Load().Run("emit(0, 'open')").Run("advance(400)").Number("asked.length"));
        }

        private const string Allows = """{"type":"allowed","pc":"STUDY","resume":"r1","pad":null,"view":{}}""";

        /// <summary>A page whose browser says that of each video it is asked
        /// about.</summary>
        private static Page Decoding(string can, (int Width, int Height)? screen = null)
            => new(before: (screen is { } s ? $"screen = {{ width: {s.Width}, height: {s.Height} }}; window.devicePixelRatio = 1; " : "")
                + "var asked = []; navigator.mediaCapabilities = { decodingInfo: function (what) { asked.push(what.video); return Promise.resolve(" + can + "); } };");

        /// <summary>The codecs in a message to the PC.</summary>
        private static string Codecs(int message) => $"sockets[0].sent[{message}].stream.codecs.map(function (c) {{ return c.codec; }}).join(' ')";

        /// <summary>The codecs in the last message that has any, each with the
        /// largest picture the browser takes in it, and with the most pictures a
        /// second where the page says it.</summary>
        private const string Entries = "sockets[0].sent.filter(function (m) { return m.stream; }).pop().stream.codecs.map(function (c) { "
            + "return c.codec + ' ' + c.width + 'x' + c.height + (c.asIs ? ' as it is' : '') + (c.rate ? ' at ' + c.rate : ''); }).join(', ')";

        /// <summary>HEVC comes first where the browser's graphics card decodes it,
        /// with the largest size that the card takes. It may be larger than the
        /// screen, for a picture that the user wants sharper. The PC sends an
        /// upright display upright, so the page says when the card takes that size
        /// sideways alone. Where the processor would do it, or the browser cannot
        /// answer, it is H.264 alone.</summary>
        [Theory]
        [InlineData("{ smooth: true, powerEfficient: true }", 2532, 1170, "hevc 8192x4320, h264 2532x1170")]
        [InlineData("{ smooth: true, powerEfficient: false }", 2532, 1170, "h264 2532x1170")]
        [InlineData("{ smooth: what.video.width <= 4096, powerEfficient: what.video.width <= 4096 }", 5120, 2880, "hevc 4096x2304, h264 5120x2880")]
        [InlineData("{ smooth: true, powerEfficient: Math.min(what.video.width, what.video.height) <= 2176 }", 3840, 2400, "hevc 4096x2160, h264 3840x2400")]
        [InlineData("{ smooth: true, powerEfficient: Math.max(what.video.width, what.video.height) <= 7680 }", 2532, 1170, "hevc 7680x4320, h264 2532x1170")]
        [InlineData("{ smooth: true, powerEfficient: Math.max(what.video.width, what.video.height) <= 6144 }", 6016, 3384, "hevc 6016x3384, h264 6016x3384")]
        [InlineData("{ smooth: true, powerEfficient: Math.max(what.video.width, what.video.height) <= 3840 }", 2400, 1080, "hevc 3840x2160, h264 2400x1080")]
        [InlineData("{ smooth: what.video.width <= 2400, powerEfficient: what.video.width <= 2400 }", 2400, 1080, "hevc 2400x1080, h264 2400x1080")]
        [InlineData("{ smooth: what.video.width <= 1920, powerEfficient: what.video.width <= 1920 }", 2400, 1080, "hevc 1920x1080, h264 2400x1080")]
        [InlineData("{ smooth: true, powerEfficient: what.video.width <= 4096 && what.video.height <= 2304 }", 2560, 1440, "hevc 4096x2304 as it is, h264 2560x1440")]
        [InlineData("{ smooth: true, powerEfficient: what.video.width > what.video.height }", 2532, 1170, "hevc 8192x4320 as it is, h264 2532x1170")]
        [InlineData("{ smooth: true, powerEfficient: what.video.width < what.video.height }", 2532, 1170, "h264 2532x1170")]
        [InlineData("Promise.reject(new TypeError('webrtc is no type'))", 2532, 1170, "h264 2532x1170")]
        // Safari judges HEVC by the level that the question names, and by nothing else of it.
        [InlineData("/level-id=(\\d+)/.exec(what.video.contentType)[1] <= 153 ? { smooth: true, powerEfficient: true } : {}", 2532, 1170, "hevc 4096x2160, h264 2532x1170")]
        [InlineData("/level-id=(\\d+)/.exec(what.video.contentType)[1] <= 123 ? { smooth: true, powerEfficient: true } : {}", 2532, 1170, "hevc 1920x1080, h264 2532x1170")]
        public void WhereTheGraphicsCardDecodesHevc_ItComesFirst(string can, int width, int height, string codecs)
        {
            var page = Decoding("what.type === 'webrtc' && /^video\\/H265/.test(what.video.contentType) ? " + can + " : {}", (width, height));
            page.Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400)");
            Assert.Equal(codecs, page.Text(Entries));
        }

        /// <summary>What Chromium lists where the graphics card decodes HEVC with 10
        /// bits a color, and a display whose HDR a test turns on and off.</summary>
        private const string TenBits = "{ mimeType: 'video/H264', sdpFmtpLine: 'packetization-mode=1;profile-level-id=64001f' }, { mimeType: 'video/H265', sdpFmtpLine: 'level-id=180;profile-id=1;tier-flag=0;tx-mode=SRST' }, "
            + "{ mimeType: 'video/H265', sdpFmtpLine: 'level-id=180;profile-id=2;tier-flag=0;tx-mode=SRST' }";

        private static Page Bright(string agent = "Windows NT 10.0; Win64; x64", string lists = TenBits, string tenBits = "true", bool now = true)
            => new(agent: $"Mozilla/5.0 ({agent}) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.0.0 Safari/537.36",
                before: $"screen = {{ width: 2560, height: 1440 }}; window.devicePixelRatio = 1; var bright = {(now ? "true" : "false")}, turned = null; "
                    + "window.matchMedia = function (what) { var is = { addEventListener: function (on, call) { turned = call; } }; Object.defineProperty(is, 'matches', { get: function () { return bright; } }); return is; }; "
                    + "window.RTCRtpReceiver = { getCapabilities: function () { return { codecs: [" + lists + "] }; } }; "
                    + "navigator.mediaCapabilities = { decodingInfo: function (what) { var ten = /profile-id=2/.test(what.video.contentType); "
                    + "return Promise.resolve(what.video.width <= 4096 && (!ten || " + tenBits + ") ? { supported: true, smooth: true, powerEfficient: true } : {}); } };");

        /// <summary>The codecs in the last message that has any, each with whether
        /// the page asks for HDR in it.</summary>
        private const string Lights = "sockets[0].sent.filter(function (m) { return m.stream; }).pop().stream.codecs.map(function (c) { return c.codec + (c.hdr === true ? ' hdr' : 'hdr' in c ? ' ?' : ''); }).join(', ')";

        /// <summary>The page asks for HDR where the browser makes a picture in HDR of
        /// it: Chromium on Windows, whose graphics card takes 10 bits at that size.
        /// The offer names those first then. Safari and the phones make no HDR of
        /// it, whatever their display can, so their list and their offer are what
        /// they were.</summary>
        [Theory]
        [InlineData("Windows NT 10.0; Win64; x64", TenBits, "true", "hevc hdr, h264", "profile-id=2")]
        [InlineData("Windows NT 10.0; Win64; x64", TenBits, "false", "hevc, h264", "profile-id=2")]
        [InlineData("Windows NT 10.0; Win64; x64", "{ mimeType: 'video/H264', sdpFmtpLine: 'packetization-mode=1' }, { mimeType: 'video/H265', sdpFmtpLine: 'profile-id=1' }", "true", "hevc, h264", "")]
        [InlineData("Linux; Android 16; Pixel 10", TenBits, "true", "hevc, h264", "")]
        [InlineData("Macintosh; Intel Mac OS X 10_15_7", TenBits, "true", "hevc, h264", "")]
        [InlineData("iPhone; CPU iPhone OS 19_1 like Mac OS X", "{ mimeType: 'video/H264', sdpFmtpLine: '' }, { mimeType: 'video/H265' }", "true", "hevc, h264", "")]
        public void HdrIsAskedFor_WhereTheBrowserShowsIt(string agent, string lists, string tenBits, string codecs, string first)
        {
            var page = Bright(agent, lists, tenBits).Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400)");
            Assert.Equal(codecs, page.Text(Lights));
            Assert.Equal(first, page.Text("peers[0].order ? /profile-id=\\d/.exec(peers[0].order[0].sdpFmtpLine)[0] : ''"));
            if (first.Length > 0) Assert.Equal(3, page.Number("peers[0].order.length"));
        }

        /// <summary>A display goes into HDR and out of it while the page is open.
        /// The PC hears it at once, on the same connection.</summary>
        [Fact]
        public void WhenTheDisplayGoesIntoHdr_ThePcHearsIt()
        {
            var page = Bright(now: false).Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400); reply(0, 1)");
            Assert.Equal("hevc, h264", page.Text(Lights));
            int sent = (int)page.Number("sockets[0].sent.length");
            page.Run("turned(); advance(10)");
            Assert.Equal(sent, page.Number("sockets[0].sent.length"));
            foreach (var (now, codecs) in new[] { ("true", "hevc hdr, h264"), ("false", "hevc, h264") })
            {
                page.Run($"bright = {now}; turned(); advance(10)");
                Assert.Equal((codecs, "view", ++sent, 1), (page.Text(Lights), page.Text("sockets[0].sent[sockets[0].sent.length - 1].type"), (int)page.Number("sockets[0].sent.length"), (int)page.Number("peers.length")));
            }
        }

        /// <summary>H.264 goes to the screen's size in every browser, and no further
        /// in the three qualities. In Custom it goes as far beyond that as the
        /// browser says its graphics card does, up to 4096 by 2304, which is the most
        /// that the PC sends in it. Sideways alone would be less than the screen has
        /// for a display that is turned.</summary>
        [Theory]
        [InlineData("{ smooth: true, powerEfficient: true }", 2532, 1170, "h264 4096x2304")]
        [InlineData("{ smooth: true, powerEfficient: true }", 5120, 2880, "h264 5120x2880")]
        [InlineData("{ smooth: true, powerEfficient: true }", 3840, 2400, "h264 3840x2400")]
        [InlineData("{ smooth: true, powerEfficient: Math.max(what.video.width, what.video.height) <= 3840 }", 2532, 1170, "h264 3840x2160")]
        [InlineData("{ smooth: true, powerEfficient: Math.max(what.video.width, what.video.height) <= 1920 }", 1600, 720, "h264 1920x1080")]
        [InlineData("{ smooth: true, powerEfficient: what.video.width <= 4096 && what.video.height <= 2304 }", 1920, 1080, "h264 4096x2304 as it is")]
        [InlineData("{}", 2532, 1170, "h264 2532x1170")]
        // Firefox judges it by the level that the question names, and by the size where it names none.
        [InlineData("/profile-level-id/.test(what.video.contentType) ? {} : { smooth: true, powerEfficient: true }", 2532, 1170, "h264 4096x2304")]
        public void H264_GoesBeyondTheScreen_InCustom(string can, int width, int height, string codecs)
        {
            var page = Decoding("what.type === 'webrtc' && /^video\\/H264;/.test(what.video.contentType) ? " + can + " : {}", (width, height));
            page.Load().Run("emit(0, 'open')").Hear(Has(new RemotePlayView())).Run("advance(400)");
            Assert.Equal($"h264 {width}x{height}", page.Text(Entries));
            Assert.Equal(codecs, page.Pick("quality", "custom").Text(Entries));
            Assert.Equal($"h264 {width}x{height}", page.Pick("quality", "fastest").Text(Entries));
        }

        /// <summary>What the PC heard of the picture since the last look.</summary>
        private const string Rooms = "sockets[0].sent.splice(0).map(function (m) { var s = m.stream; return [m.type, "
            + "s ? s.width + 'x' + s.height + ' at ' + s.rate + ' in ' + s.codecs.map(function (c) { return c.codec; }).join(' ') : m.view]; })";

        /// <summary>A browser that says it decodes HEVC and shows none of it gets
        /// H.264 after three seconds, on the same connection and as large as
        /// before. The page asks for no HEVC again, also not after a dropped
        /// line. Its menu says nothing, since nothing is less.</summary>
        [Fact]
        public void ABrowserThatFailsAtHevc_GetsH264()
        {
            var page = Decoding("{ smooth: true, powerEfficient: true }").Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400); reply(0, 1)");
            Assert.EndsWith("hevc h264\"]]", page.Json(Rooms));
            page.Second(5, 0, times: 2);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(5, 0);
            Assert.Equal(("""[["view","2532x1170 at 60 in h264"]]""", true, 1), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden"), page.Number("peers.length")));
            page.Second(5, 0, times: 10);
            Assert.Equal("[]", page.Json(Rooms));

            page.Run("nodes.picture.frame()").Second(60, 60, times: 5);
            Assert.Equal(("playing", "[]"), (page.Card.State, page.Json(Rooms)));
            page.Run("ends(0); advance(500)");
            Assert.Equal("""[["offer","2532x1170 at 60 in h264"]]""", page.Json(Rooms));
        }

        /// <summary>A page that plays HEVC of 1728 by 1080.</summary>
        /// <param name="coded">What its browser says of the codec.</param>
        private static Page PlayingHevc(string coded = "H265")
            => Decoding("{ smooth: true, powerEfficient: true }").Load().Run("emit(0, 'open')").Hear(Allows).Run("advance(400); reply(0, 1); nodes.picture.frame()")
                .Run($"nodes.picture.videoWidth = 1728; nodes.picture.videoHeight = 1080; coded = '{coded}'; sockets[0].sent = []").Second(60, 60);

        private static (int Came, int Shown, int Lost)[] Seconds(string text)
            => text.Split(", ").Select(s => s.Split(' ').Select(int.Parse).ToArray()).Select(s => (s[0], s[1], s[2])).ToArray();

        /// <summary>HEVC whose decoder fails later is left too, after three
        /// seconds in which pictures came and none was shown. A network that loses
        /// something in each of them does not hide that, and neither does a screen
        /// that stands still in between. H.264 gets its time to start before it is
        /// judged.</summary>
        [Theory]
        [InlineData("60 0 0, 60 0 0, 60 0 0")]
        [InlineData("5 0 1, 5 0 3, 5 0 1")]
        [InlineData("5 0 0, 0 0 0, 5 0 0, 0 0 2, 0 0 0, 1 0 0")]
        public void HevcThatStopsLater_IsLeftToo(string seconds)
        {
            var page = PlayingHevc();
            var all = Seconds(seconds);
            foreach (var (came, shown, lost) in all[..^1]) page.Second(came, shown, lost);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(all[^1].Came, all[^1].Shown, all[^1].Lost);
            Assert.Equal(("""[["view","2532x1170 at 60 in h264"]]""", true), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));

            page.Run("coded = 'H264'").Second(60, 50, times: 5);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(60, 50);
            Assert.Equal("""[["view","1152x720 at 60 in h264"]]""", page.Json(Rooms));
        }

        /// <summary>A device that has smaller pictures already keeps them small
        /// when it leaves HEVC, and its menu still says so.</summary>
        [Fact]
        public void ASmallPictureThatFailsInHevc_StaysSmall()
        {
            var page = PlayingHevc("H264").Second(60, 50, times: 3);
            Assert.Equal("""[["view","1152x720 at 60 in hevc h264"]]""", page.Json(Rooms));
            page.Run("coded = 'H265'").Second(5, 0, times: 3);
            Assert.Equal(("""[["view","1152x720 at 60 in h264"]]""", false), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
        }

        /// <summary>A picture that is shown in the second after the one it came
        /// in is no failure. What the network loses never came.</summary>
        [Theory]
        [InlineData("1 0 0, 0 1 0")]
        [InlineData("0 0 5, 0 0 5, 0 0 0")]
        [InlineData("60 0 0, 60 0 0, 60 180 0")]
        public void HevcThatIsShownLate_Stays(string seconds)
        {
            var page = PlayingHevc();
            for (int i = 0; i < 5; i++)
                foreach (var (came, shown, lost) in Seconds(seconds)) page.Second(came, shown, lost);
            Assert.Equal("[]", page.Json(Rooms));
        }

        /// <summary>A device that is too slow in HEVC gets H.264 of the same size,
        /// because on Android the phone's processor may be what decodes HEVC. Only
        /// when it is too slow in H.264 as well do the pictures become smaller.
        /// They do at once where the PC sends H.264 anyway. The page asks for no
        /// HEVC again, also not when the user picks a quality.</summary>
        [Theory]
        [InlineData("H265", true)]
        [InlineData("", true)] // the browser does not name it
        [InlineData("H264", false)]
        public void ADeviceThatIsTooSlowInHevc_GetsH264First(string coded, bool first)
        {
            var page = PlayingHevc(coded).Second(60, 50, times: 2);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(60, 50);
            if (first)
            {
                Assert.Equal(("""[["view","2532x1170 at 60 in h264"]]""", true), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
                page.Run("coded = 'H264'").Second(60, 50, times: 5);
                Assert.Equal("[]", page.Json(Rooms));
                page.Second(60, 50);
            }
            string codecs = first ? "h264" : "hevc h264";
            Assert.Equal(($"[[\"view\",\"1152x720 at 60 in {codecs}\"]]", false), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
            page.Second(60, 60).Pick("quality", "best");
            Assert.Equal($"[[\"view\",{{\"quality\":\"best\",\"custom\":false}}],[\"view\",\"2532x1170 at 60 in {codecs}\"]]", page.Json(Rooms));
        }

        /// <summary>A device whose decoder takes fewer pictures than arrive
        /// gets smaller ones, a step at a time, and its menu says so. The size
        /// holds for the next connection too, and is no pick: this browser does
        /// not keep it. A quality that is picked again brings the whole picture
        /// back.</summary>
        [Fact]
        public void ADeviceThatIsTooSlow_GetsSmallerPictures()
        {
            var page = Playing().Run("nodes.picture.videoWidth = 1728; nodes.picture.videoHeight = 1080");
            page.Second(60, 50, times: 6);
            Assert.Equal(("[]", true), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
            page.Second(60, 50);
            Assert.Equal("""[["view","1152x720 at 60 in h264"]]""", page.Json(Rooms));
            Assert.False(page.Is("nodes.qualityNote.hidden"));

            // The new size gets its time before it is judged.
            page.Run("nodes.picture.videoWidth = 1152; nodes.picture.videoHeight = 720").Second(60, 50, times: 5);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(60, 50);
            Assert.Equal("""[["view","864x540 at 60 in h264"]]""", page.Json(Rooms));
            page.Run("nodes.picture.videoWidth = 864; nodes.picture.videoHeight = 540").Second(60, 10, times: 20);
            Assert.Equal("[]", page.Json(Rooms));

            page.Run("ends(0); advance(500)");
            Assert.Equal("""[["offer","864x540 at 60 in h264"]]""", page.Json(Rooms));
            Assert.DoesNotContain("540", page.Text("localStorage.getItem('padforge_play')"));
            page.Pick("quality", "balanced");
            Assert.Equal(("""[["view","2532x1170 at 60 in h264"]]""", true), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
            page.Run("reply(0, 2); nodes.picture.frame()").Run("nodes.picture.videoHeight = 1080").Second(60, 40, times: 7);
            page.Run("sockets[0].sent = []").Pick("quality", "best");
            Assert.Equal("""[["view",{"quality":"best","custom":false}],["view","2532x1170 at 60 in h264"]]""", page.Json(Rooms));
        }

        /// <summary>A device that asked for 120 pictures a second and is too slow
        /// for them first gets 60, of the same size. It keeps to 60 when the
        /// pictures become smaller after that.</summary>
        [Fact]
        public void ATooFastStream_GetsSlowerFirst()
        {
            var page = Decoding("/^video\\/H264;/.test(what.video.contentType) ? { smooth: true, powerEfficient: true } : {}").Load()
                .Run("for (var i = 0; i < 11; i++) { clock += 1000 / 120; frame(); }").Run("emit(0, 'open')").Hear(Allows).Run("advance(400); reply(0, 1); nodes.picture.frame()");
            Assert.EndsWith("""["offer","2532x1170 at 120 in h264"]]""", page.Json(Rooms));
            page.Run("nodes.picture.videoWidth = 1152; nodes.picture.videoHeight = 720").Second(110, 90, times: 7);
            Assert.Equal("""[["view","2532x1170 at 60 in h264"]]""", page.Json(Rooms));
            page.Second(60, 50, times: 6);
            Assert.Equal("""[["view","864x540 at 60 in h264"]]""", page.Json(Rooms));
        }

        /// <summary>A device that asked for 240 pictures a second and is too slow
        /// for them first gets 120, still in HEVC. From there on it goes as for a
        /// device that asked for 120: H.264, then 60.</summary>
        [Fact]
        public void AVeryFastStream_ComesAt120First()
        {
            var page = Decoding("{ smooth: true, powerEfficient: true }").Load()
                .Run("for (var i = 0; i < 11; i++) { clock += 1000 / 240; frame(); }").Run("emit(0, 'open')").Hear(Allows).Run("advance(400); reply(0, 1); nodes.picture.frame()");
            Assert.EndsWith("""["offer","2532x1170 at 240 in hevc h264"]]""", page.Json(Rooms));
            page.Run("coded = 'H265'; nodes.picture.videoWidth = 1152; nodes.picture.videoHeight = 720").Second(230, 170, times: 7);
            Assert.Equal("""[["view","2532x1170 at 120 in hevc h264"]]""", page.Json(Rooms));
            page.Second(118, 90, times: 6);
            Assert.Equal("""[["view","2532x1170 at 120 in h264"]]""", page.Json(Rooms));
            page.Run("coded = 'H264'").Second(118, 90, times: 6);
            Assert.Equal("""[["view","2532x1170 at 60 in h264"]]""", page.Json(Rooms));
        }

        /// <summary>A device that keeps up keeps its picture. One or two
        /// pictures may still be in its decoder, what the network lost is not its
        /// fault, a still screen says nothing, and a hitch passes.</summary>
        [Theory]
        [InlineData("60 58 0")]
        [InlineData("60 40 2")]
        [InlineData("15 5 0")]
        [InlineData("60 40 0, 60 40 0, 60 70 0")]
        public void ADeviceThatKeepsUp_KeepsItsPicture(string seconds)
        {
            var page = Playing().Run("nodes.picture.videoWidth = 1728; nodes.picture.videoHeight = 1080");
            for (int i = 0; i < 10; i++)
                foreach (var (came, shown, lost) in Seconds(seconds)) page.Second(came, shown, lost);
            Assert.Equal(("[]", true), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
        }

        /// <summary>A picture that is already running goes on under a dropped
        /// line's card until the next one has its first. An answer to the offer
        /// before is not the new one's.</summary>
        [Fact]
        public void ADroppedLine_KeepsTheLastPicture()
        {
            var page = Playing().Run("emit(0, 'close'); advance(500); emit(1, 'open')");
            Assert.Equal((false, 1), (page.Is("peers[0].closed"), page.Number("peers.length")));
            page.Run("emit(1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r1', pad: null, view: {} })");
            Assert.Equal(("lost", 2, false), (page.Card.State, page.Number("peers.length"), page.Is("peers[0].closed")));
            Assert.Equal(2, page.Number("sockets[1].sent[1].turn"));
            page.Run("emit(1, 'message', { type: 'answer', turn: 1, sdp: 'old' })");
            Assert.True(page.Is("peers[1].answer === undefined && nodes.picture.srcObject === peers[0].stream"));
            page.Run("reply(1, 2)");
            Assert.True(page.Is("peers[0].closed && nodes.picture.srcObject === peers[1].stream"));
            Assert.Equal("lost", page.Card.State);
            page.Run("nodes.picture.frame()");
            Assert.Equal("playing", page.Card.State);
        }

        /// <summary>A security prompt or the lock screen: the last picture
        /// stands still behind a card that says why, and plays on afterward. A
        /// page that begins meanwhile says the same, and one whose line dropped
        /// asks anew.</summary>
        [Fact]
        public void WhileWindowsKeepsTheDesktop_ThePageSaysSo()
        {
            const string On = """{"type":"held","on":true}""", Off = """{"type":"held","on":false}""";
            var card = (State: "held", Title: "Waiting for Windows",
                Line: "STUDY shows a security prompt or its lock screen, and Windows keeps those private. The picture comes back afterward.", Act: "Cancel");
            var page = Playing().Hear(On);
            Assert.Equal(card, page.Card);
            Assert.Equal("playing", page.Hear(Off).Card.State);

            page = Allowed().Run("advance(400)").Hear(On);
            Assert.Equal(card with { State = "starting" }, page.Card);
            page.Run("reply(0, 1); nodes.picture.frame()");
            Assert.Equal(card, page.Card);
            page.Run("emit(0, 'close')");
            Assert.Equal(("lost", "Reconnecting"), (page.Card.State, page.Card.Title));
            page.Run("advance(500); emit(1, 'open'); emit(1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r1', pad: null, view: {} })");
            page.Run("reply(1, 2); nodes.picture.frame()");
            Assert.Equal("playing", page.Card.State);
        }

        /// <summary>A connection that ends while the PC still talks is made
        /// again half a second later, in which the PC may say why. After three
        /// without a picture the page gives up and tells the PC.</summary>
        [Fact]
        public void AConnectionThatEnds_IsMadeAgainThreeTimes()
        {
            var page = Playing().Run("ends(0)");
            Assert.Equal("playing", page.Card.State);
            page.Run("advance(499)");
            Assert.Equal(1, page.Number("peers.length"));
            page.Run("advance(1)");
            for (int i = 1; i <= 3; i++)
            {
                Assert.Equal(("lost", i + 1), (page.Card.State, page.Number("peers.length")));
                page.Run($"reply(0, {i + 1})").Run($"ends({i}); advance(500)");
            }
            Assert.Equal((4, "ended", "No Picture"), (page.Number("peers.length"), page.Card.State, page.Card.Title));
            Assert.Equal("leave", page.Text("sockets[0].sent[sockets[0].sent.length - 1].type"));
            Assert.True(page.Is("peers.every(function (p) { return p.closed; })"));

            page = Playing().Run("ends(0)").Hear("""{"type":"ended","why":"stopped","seconds":0}""");
            page.Run("advance(60000)");
            Assert.Equal((1, "Stopped on the PC", "PadForge on STUDY ended the picture here."), (page.Number("peers.length"), page.Card.Title, page.Card.Line));
        }

        /// <summary>The PC answers an offer at once. Where it says nothing, the
        /// line is dead, and the page dials anew without a pad's line that would
        /// tell it. An answer ends the wait and any other word begins it again.
        /// While nobody sees the page it ends nothing.</summary>
        [Fact]
        public void AnOfferOnADeadLine_IsMadeOnANewOne()
        {
            // An offer is told once the script that asks for it has run, so the time goes on in a script of its own.
            Page Offered() => Playing().Run("ends(0); advance(500)");
            (double, string) Now(Page p) => (p.Number("sockets.length"), p.Card.State);
            var page = Offered().Run("advance(7999)");
            Assert.Equal((2, 0), (page.Number("peers.length"), page.Number("sockets[0].closeCalls")));
            page.Run("advance(1)");
            Assert.Equal((1, "lost"), (page.Number("sockets[0].closeCalls"), page.Card.State));
            page.Run("advance(500); emit(1, 'open')");
            Assert.Equal("r1", page.Text("sockets[1].sent[0].resume"));

            // A phone that wakes up offers too.
            page = Playing().Run("hide(true); advance(3600000)");
            Assert.Equal((1, "playing"), Now(page));
            Assert.Equal((1, "starting"), Now(page.Run("hide(false)").Run("advance(7999)")));
            Assert.Equal((2, "lost"), Now(page.Run("advance(501)")));

            // Left for a moment, it waits again from when it is seen.
            page = Offered().Run("advance(6000); hide(true); advance(4000)");
            Assert.Equal((1, "lost"), Now(page));
            Assert.Equal((1, "lost"), Now(page.Run("hide(false); advance(7999)")));
            Assert.Equal((2, "lost"), Now(page.Run("advance(501)")));

            page = Offered().Run("reply(0, 2); advance(60000)");
            Assert.Equal((1, "lost"), Now(page));
            page = Offered().Run("advance(6000)").Hear("""{"type":"input","on":true}""").Run("advance(7999)");
            Assert.Equal((1, "lost"), Now(page));
            Assert.Equal((2, "lost"), Now(page.Run("advance(501)")));
            page = Offered().Click("act").Run("advance(60000)");
            Assert.Equal((1, "idle"), Now(page));
        }

        /// <summary>A browser without WebRTC, without H.264 in it, or without
        /// the word that a picture is on the screen, says so and leaves, so the
        /// PC shows nobody watching. The last is an older browser's, which has
        /// the other two.</summary>
        [Theory]
        [InlineData("RTCPeerConnection = undefined")]
        [InlineData("delete HTMLVideoElement.prototype.requestVideoFrameCallback")]
        [InlineData("SDP = SDP.replace('H264/90000', 'VP8/90000')")]
        public void ABrowserWithoutThePicture_SaysSo(string without)
        {
            var page = Allow(new Page(before: without));
            Assert.Equal(("ended", "This Browser Cannot Show It", "The picture needs a newer browser, with WebRTC and H.264 video. On an iPhone, Lockdown Mode turns it off.",
                "Try Again"), page.Card);
            Assert.Equal("""[{"type":"leave"}]""", page.Json("sockets[0].sent.slice(1)"));
        }

        /// <summary>A phone that saves power plays nothing before a tap. The
        /// page asks for one, and that tap also turns the sound on.</summary>
        [Fact]
        public void APhoneThatWaitsForATap()
        {
            var page = Allowed().Run("refuses = 'all'; advance(400); reply(0, 1); nodes.picture.frame()");
            Assert.Equal(("tap", "Tap to Play", "This browser plays nothing before a tap.", "Play"), page.Card);
            page.Run("refuses = ''; fire(document, 'click')").Click("act");
            Assert.Equal("playing", page.Card.State);
            Assert.False(page.Is("nodes.picture.muted"));

            page = Allow(new Page(before: "navigator.maxTouchPoints = 0")).Run("refuses = 'all'; advance(400); reply(0, 1); nodes.picture.frame()");
            Assert.Equal(("tap", "Click to Play", "This browser plays nothing before a click.", "Play"), page.Card);
        }

        /// <summary>The sound comes with the first touch and follows the menu's
        /// switch. Where the browser still refuses it, the picture goes on
        /// without. A controller's button turns it on only where the browser
        /// takes that for the user's word, and a hint says so where it does
        /// not.</summary>
        [Fact]
        public void TheSound_WaitsForATouch()
        {
            var page = Playing().Run("fire(document, 'touchend')");
            Assert.False(page.Is("nodes.picture.muted"));
            Assert.True(page.Click("sound").Is("nodes.picture.muted"));
            Assert.False(page.Click("sound").Is("nodes.picture.muted"));

            page = Playing().Run("refuses = 'sound'; fire(document, 'touchend')");
            Assert.True(page.Is("nodes.picture.muted && !nodes.picture.paused"));

            const string Press = """
                var gp = { index: 0, id: 'Xbox', mapping: 'standard', connected: true, axes: [0, 0, 0, 0], buttons: [] };
                for (var i = 0; i < 17; i++) gp.buttons.push({ pressed: false, value: 0 });
                gamepads = [gp];
                fire(window, 'gamepadconnected');
                gp.buttons[0] = { pressed: true, value: 1 };
                frame();
                """;
            page = Playing();
            Assert.Equal("", page.Note);
            page.Run(Press);
            Assert.Equal((true, "Tap the picture for sound"), (page.Is("nodes.picture.muted"), page.Note));
            page.Run("fire(document, 'touchend')");
            Assert.Equal((false, ""), (page.Is("nodes.picture.muted"), page.Note));
            Assert.False(Playing().Run("navigator.userActivation = { isActive: true };" + Press).Is("nodes.picture.muted"));

            // With no pad on the screen nothing else invites a touch, or a click.
            const string NoPad = "nodes.padPick.value = 'none'; fire(nodes.padPick, 'change')";
            Assert.Equal("Tap the picture for sound", Playing().Run(NoPad).Note);
            page = Playing(new Page(before: "navigator.maxTouchPoints = 0")).Run(NoPad);
            Assert.Equal("Click the picture for sound", page.Note);
            Assert.Equal("", page.Click("sound").Note);
        }

        /// <summary>What a browser needs for the sound's own way, with an
        /// output for that many channels.</summary>
        private static string WithSound(int outputs, string kept = "{}") => $$"""
            localStorage.setItem("padforge_sound", JSON.stringify({{kept}}));
            var contexts = [], refused = false;
            function MediaStreamTrackProcessor() { }
            function AudioContext() { this.state = "running"; this.destination = { maxChannelCount: {{outputs}} }; this.audioWorklet = { addModule: function () { return new Promise(function () { }); } }; contexts.push(this); }
            AudioContext.prototype = { close: function () { this.state = "closed"; return Promise.resolve(); }, resume: function () { return Promise.resolve(); }, suspend: function () { return Promise.resolve(); } };
            RTCPeerConnection.prototype.setLocalDescription = function (offer) {
                if (refused && /multiopus/.test(offer.sdp)) return Promise.reject(new Error("no"));
                this.localDescription = offer;
                return Promise.resolve();
            };
            """;

        /// <summary>A page whose output has more than two channels offers to
        /// take them, and says in the "stream" how many it plays. A browser
        /// that refuses such an offer gets one without, on a new
        /// connection.</summary>
        [Theory]
        [InlineData(8, "{}", 8, true)]
        [InlineData(6, "{}", 6, true)]
        [InlineData(8, "{ crossfeed: 3 }", 0, true)]
        [InlineData(2, "{}", 0, false)]
        public void Surround_IsForAnOutputThatHasIt(int outputs, string kept, int channels, bool offers)
        {
            var page = Allow(new Page(before: WithSound(outputs, kept))).Run("advance(400)");
            Assert.Equal((channels, offers), (page.Number("sockets[0].sent[1].stream.channels || 0"), page.Is("/ multiopus\\/48000\\/8\\r/.test(sockets[0].sent[1].sdp)")));
            Assert.Equal(0, page.Number("contexts.filter(function (c) { return c.state === 'running'; }).length"));
            if (!offers) return;

            page = Allow(new Page(before: WithSound(outputs, kept) + "refused = true;")).Run("advance(400)");
            Assert.Equal((2, 2, 0, false), (page.Number("peers.length"), page.Number("sockets[0].sent[1].turn"), page.Number("sockets[0].sent[1].stream.channels || 0"),
                page.Is("/multiopus/.test(sockets[0].sent[1].sdp)")));
        }

        /// <summary>What is switched on for the sound takes its way with the
        /// first touch, not before, and leaves it when the sound is off or the
        /// picture ends. The element plays until that way is heard.</summary>
        [Fact]
        public void TheSoundsOwnWay_FollowsThePicture()
        {
            var page = Playing(new Page(before: WithSound(2, "{ eq: true, bands: 'PK:1000:6:1:1' }") + "nodes.picture.volume = 1;"));
            page.Run("peers[0].stream.getAudioTracks = function () { return [{}]; }");
            Assert.Equal((1, "closed"), (page.Number("contexts.length"), page.Text("contexts[0].state")));
            page.Run("fire(document, 'touchend')");
            Assert.Equal((2, false), (page.Number("contexts.length"), page.Is("nodes.picture.muted")));
            page.Click("sound");
            Assert.Equal((2, true), (page.Number("contexts.length"), page.Is("nodes.picture.muted")));
            page.Click("sound").Click("act");
            page.Run("advance(100)");
            Assert.Equal((2, "idle"), (page.Number("contexts.length"), page.Card.State));
        }

        /// <summary>A sound that breaks off on its own way comes back by itself.
        /// The element plays as long as the shaper says nothing, and after three
        /// seconds of that another context begins. An output with a single
        /// channel throws for every number of them, the one it has by itself
        /// too.</summary>
        [Fact]
        public void TheSoundsOwnWay_ComesBackByItself()
        {
            var page = Playing(new Page(before: WithSound(1, "{ eq: true, bands: 'PK:1000:6:1:1' }") + """
                nodes.picture.volume = 1;
                var shapers = [];
                function AudioWorkletNode() { this.port = { postMessage: function () { } }; shapers.push(this); }
                AudioWorkletNode.prototype = { connect: function () { }, disconnect: function () { } };
                AudioContext.prototype.createMediaStreamSource = function () { return { connect: function () { }, disconnect: function () { } }; };
                AudioContext.prototype.createGain = function () {
                    return { gain: { setValueAtTime: function () { }, linearRampToValueAtTime: function () { } }, connect: function () { }, disconnect: function () { } };
                };
                var Plain = AudioContext;
                AudioContext = function () {
                    Plain.call(this);
                    this.audioWorklet = { addModule: function () { return Promise.resolve(); } };
                    Object.defineProperty(this.destination, "channelCount", { get: function () { return 2; }, set: function () { throw new Error("IndexSizeError"); } });
                };
                AudioContext.prototype = Plain.prototype;
                function plays(ms) { for (var t = 0; t < ms; t += 100) { says(true); advance(100); } }
                function says(comes) { shapers[shapers.length - 1].port.onmessage({ data: { runs: comes } }); }
                """));
            (double Contexts, double Shapers, bool Muted) After(string js)
            {
                page.Run(js);
                return (page.Number("contexts.length"), page.Number("shapers.length"), page.Is("nodes.picture.muted"));
            }
            page.Run("peers[0].stream.getAudioTracks = function () { return [{}]; }");
            Assert.Equal((2, 1, false), After("fire(document, 'touchend'); advance(100)"));
            Assert.Equal((2, 1, true), After("plays(4000)"));

            // A gap that somebody hears: the element takes over, and gives way again.
            Assert.Equal((2, 1, false), After("advance(700)"));
            Assert.Equal(1, page.Number("nodes.picture.volume"));
            Assert.Equal((2, 1, true), After("plays(300)"));

            // Nothing more at all, and then a context that gives nothing either. The second one has twice as long.
            Assert.Equal((3, 2, false), After("advance(3500)"));
            Assert.Equal("closed", page.Text("contexts[1].state"));
            Assert.Equal((3, 2, false), After("advance(4000)"));
            Assert.Equal((4, 3, false), After("advance(2500)"));
            Assert.Equal((4, 3, true), After("plays(400)"));

            // A PC that is silent changes nothing, and neither does a phone that holds the sound for a call.
            Assert.Equal((4, 3, true), After("for (var i = 0; i < 90; i++) { says(false); advance(100); }"));
            Assert.Equal((4, 3, false), After("contexts[3].state = 'interrupted'; contexts[3].onstatechange(); advance(9000)"));
            Assert.Equal((4, 3, true), After("contexts[3].state = 'running'; contexts[3].onstatechange(); plays(300)"));

            // An output that does not begin again. Chromium needs no tap for another one.
            Assert.Equal((5, 4, false), After("contexts[3].state = 'suspended'; contexts[3].onstatechange(); advance(3500)"));
            Assert.Equal((5, 4, true), After("plays(300)"));
        }

        /// <summary>The tap that the line asks for starts the sound and does
        /// nothing on the PC. The next one plays there, also when the first
        /// brought no sound, as an iPhone has it after a slide. Without the
        /// line no tap is lost.</summary>
        [Theory]
        [InlineData("screen", "[[0,32768,26214],[2,32768,26214]]")]
        [InlineData("touchpad", """["pointer","button","button"]""")]
        public void TheTapForTheSound_DoesNothingOnThePc(string touch, string plays)
        {
            Page Quiet() => Playing(new Page(width: 800, height: 450, kept: $$$"""{"view":{"pad":"none","touch":"{{{touch}}}"}}"""), input: true);
            string Tap(Page page) => page.Finger("touchstart", (1, 400, 180)).Finger("touchend", (1, 400, 180)).Run("advance(1000)").Said();
            var page = Quiet();
            Assert.Equal("Tap the picture for sound", page.Note);
            page.Finger("touchstart", (1, 400, 180)).Finger("touchstart", (2, 440, 180)).Run("advance(300)").Finger("touchmove", (1, 300, 180), (2, 540, 180));
            page.Finger("touchend", (1, 300, 180)).Finger("touchmove", (2, 440, 180)).Finger("touchend", (2, 440, 180));
            Assert.Equal(("[]", "", false), (page.Run("advance(1000)").Said(), page.Note, page.Is("nodes.picture.muted")));
            Assert.Equal(plays, Tap(page));

            page = Quiet().Run("refuses = 'sound'");
            Assert.Equal(("[]", "Tap the picture for sound"), (Tap(page), page.Note));
            Assert.Equal(plays, Tap(page));
            Assert.Equal(plays, Tap(Quiet().Run("fire(document, 'click')")));
        }

        /// <summary>The same for the click of a computer's mouse. A key goes to
        /// the PC while the line stands, since it asks for no key.</summary>
        [Fact]
        public void TheClickForTheSound_DoesNothingOnThePc()
        {
            const string Click = """
                mouse('pointerdown', 9, 9, 1); mouse('pointerrawupdate', 99, 9, 1); mouse('pointermove', 99, 9, 1); mouse('pointerup', 99, 9, 0); fire(nodes.picture, 'click');
                """;
            var page = AComputer(quiet: true).Run("mouse('pointermove', 9, 9, 0)").Hear("""{"type":"pointer","shown":true}""");
            Assert.Equal(("Click the picture for sound", """["pointer","mouse"]"""), (page.Note, page.Said()));
            Assert.Equal(("[]", "", false), (page.Run(Click + "advance(1000)").Said(), page.Note, page.Is("nodes.picture.muted")));
            Assert.Equal("""["mouse","button","mouse","button"]""", page.Run(Click).Said());

            page = AComputer(quiet: true).Run("key('keydown', 'KeyW'); key('keyup', 'KeyW')");
            Assert.Equal(("+KeyW -KeyW", "", false), (page.Text("keysSaid()"), page.Note, page.Is("nodes.picture.muted")));

            // The right button brings no sound, so it is the PC's. In a game it locks the mouse, and another line stands then.
            page = AComputer(quiet: true).Run("mouse('pointermove', 9, 9, 0)").Hear("""{"type":"pointer","shown":false}""");
            page.Run("advance(200); mouse('pointerdown', 9, 9, 2); mouse('pointerup', 9, 9, 0)");
            Assert.Equal(("""["pointer","button","button"]""", true), (page.Said(), page.Note.StartsWith("The mouse is in the game.")));
            Assert.Equal("""["button","button"]""", page.Run("mouse('pointerdown', 9, 9, 1); mouse('pointerup', 9, 9, 0)").Said());
            Assert.Equal("Click the picture for sound", page.Run("advance(8000)").Note);
            Assert.Equal(("[]", true), (page.Run("mouse('pointerdown', 9, 9, 1); mouse('pointerup', 9, 9, 0)").Said(), page.Is("document.pointerLockElement === nodes.stage")));
        }

        /// <summary>A page nobody sees tells the PC, which sends nothing
        /// meanwhile. Seen again soon it goes on with the same connection, and
        /// starts what the phone paused. After longer the phone has ended the
        /// connection, so it makes another, whatever its card says.</summary>
        [Fact]
        public void APageNobodySees_Rests()
        {
            var page = Playing().Run("hide(true); nodes.picture.paused = true; advance(4000); hide(false)");
            Assert.Equal("""[{"type":"rest","on":true},{"type":"rest","on":false}]""", page.Json("sockets[0].sent"));
            Assert.Equal((1, false, "playing"), (page.Number("peers.length"), page.Is("nodes.picture.paused"), page.Card.State));
            page.Run("hide(true); advance(5001); hide(false)");
            Assert.Equal(2, page.Number("peers.length"));

            foreach (var left in new[]
                     {
                         Playing().Hear("""{"type":"held","on":true}"""),
                         Allowed().Run("advance(400); reply(0, 1)"),
                         Allowed().Run("refuses = 'all'; advance(400); reply(0, 1); nodes.picture.frame()"),
                     })
            {
                string state = left.Card.State;
                left.Run("hide(true); nodes.picture.paused = true; advance(4000); hide(false)");
                Assert.Equal((1, state, state == "tap"), (left.Number("peers.length"), left.Card.State, left.Is("nodes.picture.paused")));
                left.Run("hide(true); advance(5001); hide(false)");
                Assert.Equal((2, "starting"), (left.Number("peers.length"), left.Card.State));
            }
        }

        /// <summary>A page that is left while its line opens says so once it has
        /// asked, so the PC sends a dark phone nothing.</summary>
        [Theory]
        [InlineData("hide(true); emit(0, 'open')")]
        [InlineData("emit(0, 'open'); hide(true)")]
        public void APageLeftWhileItConnects_SaysSo(string order)
            => Assert.Equal("""["ask","rest",true]""", new Page().Load().Run(order).Json("[sockets[0].sent[0].type, sockets[0].sent[1].type, sockets[0].sent[1].on]"));

        /// <summary>The menu offers this PC's displays by the names PadForge
        /// gives them, once there is more than one. A display that is gone
        /// shows as the main one, which is what the PC sends then.</summary>
        [Fact]
        public void TheDisplays_AreOffered()
        {
            const string One = """{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true}""", Two = """{"id":"\\\\.\\DISPLAY12","width":1920,"height":1080,"main":false}""";
            string Allowed(string displays, string view = "{}") => $$"""{"type":"allowed","pc":"STUDY","resume":"r1","pad":null,"view":{{view}},"displays":[{{displays}}]}""";
            var page = new Page().Load().Run("emit(0, 'open')").Hear(Allowed(One));
            Assert.True(page.Is("nodes.displayRow.hidden"));
            page.Hear(Allowed(One + "," + Two));
            Assert.False(page.Is("nodes.displayRow.hidden"));
            Assert.Equal("""[["","Primary Display"],["\\\\.\\DISPLAY1","Display 1 (2560 x 1600)"],["\\\\.\\DISPLAY12","Display 12 (1920 x 1080)"]]""",
                page.Json("nodes.display.children.map(function (o) { return [o.value, o.textContent]; })"));
            page.Run("nodes.display.value = nodes.display.children[2].value; fire(nodes.display, 'change')");
            Assert.Equal("""{"type":"view","view":{"display":"\\\\.\\DISPLAY12"}}""", page.Json("sockets[0].sent[sockets[0].sent.length - 1]"));
            Assert.Equal(@"\\.\DISPLAY12", page.Text("nodes.display.value"));
            page.Hear(Allowed(One, """{"display":"\\\\.\\DISPLAY12"}"""));
            Assert.Equal("", page.Text("nodes.display.value"));
        }

        // ─────────────────────────────────────────────
        //  What is picked
        // ─────────────────────────────────────────────

        /// <summary>The PC keeps what a phone picked, so its copy wins over the
        /// page's. What was picked before the PC spoke is newer, and is sent
        /// once a line can carry it.</summary>
        [Fact]
        public void WhatIsPicked_ReachesThePcOnce()
        {
            var page = new Page(kept: """{"view":{"sound":true,"padOpacity":0.3,"fit":5}}""").Load();
            page.Pick("quality", "best").Run("emit(0, 'open')");
            Assert.Equal(("best", 0.3, "whole"), (page.Text("sockets[0].sent[0].view.quality"),
                page.Number("sockets[0].sent[0].view.padOpacity"), page.Text("sockets[0].sent[0].view.fit")));
            page.Hear("""{"type":"allowed","pc":"STUDY","resume":"r1","pad":null,"view":{"quality":"balanced","custom":false,"sound":false,"padOpacity":0.8,"fit":"fill"}}""");
            Assert.Equal("""[{"type":"view","view":{"quality":"best"}}]""", page.Json("sockets[0].sent.slice(1)"));
            Assert.Equal(("best", "false", "80%", "fill"), (page.Checked("quality"), page.Text("nodes.sound.attributes['aria-checked']"),
                page.Text("nodes.opacityValue.textContent"), page.Checked("fit")));

            page.Pick("quality", "fastest").Pick("quality", "fastest").Click("sound");
            page.Run("nodes.opacity.value = '45'; fire(nodes.opacity, 'input')");
            Assert.Equal(0.45, page.Number("Number(nodes.pad.style.opacity)"));
            page.Run("fire(nodes.opacity, 'change'); nodes.pointer.value = '2.5'; fire(nodes.pointer, 'change')");
            Assert.Equal("""[{"quality":"fastest","custom":false},{"sound":true},{"padOpacity":0.45},{"pointer":2.5}]""",
                page.Json("sockets[0].sent.slice(2).map(function (m) { return m.view; })"));
            var kept = page.Read("JSON.parse(localStorage.getItem('padforge_play')).view");
            Assert.Equal(("fastest", true, 2.5), (kept.GetProperty("quality").GetString(), kept.GetProperty("sound").GetBoolean(), kept.GetProperty("pointer").GetDouble()));
        }

        /// <summary>What was picked on a line that was dead already, which a
        /// phone notices late, is told again once the PC says that it has
        /// something else.</summary>
        [Theory]
        [InlineData("balanced", true)]
        [InlineData("fastest", false)]
        public void WhatWasPickedOnADeadLine_IsToldAgain(string has, bool again)
        {
            var page = Playing().Pick("quality", "fastest");
            Assert.Equal("fastest", page.Text("sockets[0].sent[sockets[0].sent.length - 1].view.quality"));
            page.Run("emit(0, 'close'); advance(500); emit(1, 'open')");
            string allowed = "emit(1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r1', pad: null, view: { quality: '" + has + "', custom: false } })";
            page.Run(allowed);
            Assert.Equal("fastest", page.Checked("quality"));
            Assert.Equal(again ? """[{"type":"view","view":{"quality":"fastest"}}]""" : "[]", page.Json(Views));
        }

        /// <summary>What the page told on its second line about what is picked.</summary>
        private const string Views = "sockets[1].sent.filter(function (m) { return m.type === 'view'; })";

        /// <summary>Another page of the same phone took the picture over, and
        /// the user picked something else there. That is newer than what this
        /// page told, so it counts when this one plays again.</summary>
        [Fact]
        public void WhatAnotherPagePicked_IsNewer()
        {
            var page = Playing().Pick("quality", "fastest").Hear("""{"type":"ended","why":"replaced"}""");
            Assert.Equal("ended", page.Card.State);
            page.Click("act").Run("emit(1, 'open'); emit(1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r2', pad: null, view: { quality: 'best' } })");
            Assert.Equal(("best", "[]"), (page.Checked("quality"), page.Json(Views)));
        }

        /// <summary>A phone that does not play as its page opens keeps its pad.
        /// It asks when Play is pressed.</summary>
        [Fact]
        public void APageThatDoesNotPlayAsItOpens_StillHasItsPad()
        {
            var page = new Page(kept: """{"pad":"d1","view":{"playOnOpen":false}}""").Load().Run("emit(0, 'open')");
            Assert.Equal((1, "wss://192.168.1.24:8080/play/pad?id=d1"), (page.Number("sockets.length"), page.Text("sockets[0].url")));
            Assert.Equal(("idle", "Remote Play", "The controller works without the picture.", "Play"), page.Card);
            Assert.False(page.Is("nodes.pad.classList.contains('off')"));
            page.Click("act");
            Assert.EndsWith("/play/socket", page.Text("sockets[1].url"));
        }

        // ─────────────────────────────────────────────
        //  A picture made by hand
        // ─────────────────────────────────────────────

        /// <summary>What a PC says that knows Custom: what this device picked,
        /// and its displays.</summary>
        private static string Has(RemotePlayView view, params object[] displays)
            => JsonSerializer.Serialize(new { type = "allowed", pc = "STUDY", resume = "r1", pad = (string)null, view = view.ForPage(), displays });

        private static object Display(int number, int width, int height, int rate, bool main = false)
            => new { id = @"\\.\DISPLAY" + number, width, height, main, rate };

        /// <summary>A page that plays from such a PC, whose display shows 120
        /// pictures a second in 4K.</summary>
        private static Page ByHand(RemotePlayView view, Page of = null)
            => (of ?? new Page()).Load().Run("emit(0, 'open')").Hear(Has(view, Display(1, 3840, 2160, 120, true)))
                .Run("advance(400); reply(0, 1); nodes.picture.frame()").Run("sockets[0].sent = []");

        /// <summary>Custom is the best quality with four values of the user's
        /// own. Their lists stand under it while it is picked, and each pick goes
        /// out at once. The values are still there when Custom is picked the next
        /// time.</summary>
        [Fact]
        public void Custom_HasFourValuesOfTheUsersOwn()
        {
            const string Lists = "[nodes.lines, nodes.frames, nodes.kbit, nodes.codec].map(function (l) { return l.value; }).join(' ')";
            var page = ByHand(new RemotePlayView());
            Assert.Equal(("balanced", true, true), (page.Checked("quality"), page.Is("nodes.custom.hidden"), page.Is("nodes.qualityNote.hidden")));
            page.Pick("quality", "custom");
            Assert.Equal("""[["view",{"quality":"best","custom":true}]]""", page.Json(Rooms));
            Assert.Equal(("custom", false, false), (page.Checked("quality"), page.Is("nodes.custom.hidden"), page.Is("nodes.qualityNote.hidden")));
            Assert.StartsWith("Automatic leaves", page.Text("nodes.qualityNote.textContent"));
            Assert.Equal("0 0 0 ", page.Text(Lists));

            page.Choose("lines", "1440").Choose("frames", "90").Choose("kbit", "750").Choose("codec", "h264").Choose("lines", "0").Choose("lines", "1440");
            Assert.Equal("""[["view",{"lines":1440}],["view",{"frames":90}],["view",{"kbit":750}],["view",{"codec":"h264"}],["view",{"lines":0}],["view",{"lines":1440}]]""", page.Json(Rooms));
            page.Pick("quality", "fastest");
            Assert.Equal("""[["view",{"quality":"fastest","custom":false}]]""", page.Json(Rooms));
            Assert.Equal(("fastest", true, true), (page.Checked("quality"), page.Is("nodes.custom.hidden"), page.Is("nodes.qualityNote.hidden")));
            page.Pick("quality", "custom");
            Assert.Equal(("custom", "1440 90 750 h264"), (page.Checked("quality"), page.Text(Lists)));

            // This browser keeps it too, for the time before the PC has spoken.
            page = new Page(kept: page.Text("localStorage.getItem('padforge_play')")).Load();
            Assert.Equal(("custom", "1440 90 750 h264", false), (page.Checked("quality"), page.Text(Lists), page.Is("nodes.custom.hidden")));
        }

        /// <summary>A screen reader calls the buttons of a group radio buttons. So
        /// the arrow keys go from one to the next there and pick it, and from the
        /// last to the first. One that the page does not offer is left
        /// out.</summary>
        [Fact]
        public void AGroupOfTheMenu_GoesByTheArrowKeys()
        {
            static string Press(Page page, string key)
                => page.Run($"var pressed = fire(document.activeElement, 'keydown', {{ key: '{key}' }})").Checked("quality")
                    + (page.Is("pressed.defaultPrevented") ? " " : " and the page moves, ") + page.Text("document.activeElement.attributes['data-value']");
            var page = ByHand(new RemotePlayView()).Click("menuButton").Run("nodes.quality.children[1].focus()");
            Assert.Equal(["best best", "custom custom", "fastest fastest", "custom custom", "best best", "best and the page moves, best"],
                new[] { "ArrowRight", "ArrowDown", "ArrowRight", "ArrowLeft", "ArrowUp", "PageDown" }.Select(key => Press(page, key)));
            page = Playing().Click("menuButton").Run("nodes.quality.children[2].focus()");
            Assert.Equal("fastest fastest", Press(page, "ArrowRight"));
        }

        /// <summary>A page that is enlarged four times in a laptop's browser is lower
        /// than the card, whose button is at its end. So the card scrolls there, as the
        /// menu does, and a finger can move it.</summary>
        [Theory]
        [InlineData("#cover", "max-height: 100dvh;")]
        [InlineData("#menu", "max-height: 62%;")]
        public void WhatIsHigherThanTheWindow_Scrolls(string part, string height)
        {
            string rules = string.Concat(Regex.Matches(Html, @"(?<![\w\]""\-] )" + part + @" \{([^}]*)\}").Select(m => m.Groups[1].Value));
            Assert.Contains(height, rules);
            Assert.Contains("overflow-y: auto;", rules);
            Assert.Contains("touch-action: pan-y;", rules);
            Assert.Contains(part + " > * { flex: none; }", Html);
        }

        /// <summary>The head of the Sound page stays in sight and lies over what
        /// scrolls under it. What the Tab key reaches stands below the head, with
        /// its ring of 4 pixels. The head's own buttons are no part of that. To a
        /// browser they would lie outside a menu with so much padding, and the page
        /// would move by half its height when Undo hands the focus to Reset.</summary>
        [Fact]
        public void TheHeadOfTheSoundPage_CoversNothingTheTabKeyReaches()
        {
            int Pixels(string rule)
            {
                var found = Regex.Match(Html, rule);
                Assert.True(found.Success, rule);
                return found.Groups.Values.Skip(1).Sum(g => int.Parse(g.Value));
            }
            int covered = Pixels(@"\.mhead \{[^}]* padding: (\d+)px 0 (\d+)px;") + Pixels(@"\.go, \.no \{[^}]* min-height: (\d+)px;")
                + Pixels(@"#shape \.mhead \{ position: sticky;[^}]* top: (-\d+)px;");
            int edge = Pixels(@"#menu \{[^}]* scroll-padding: (\d+)px 0;"), clear = Pixels(@"#shape > :not\(\.mhead\), #shape > :not\(\.mhead\) \* \{ scroll-margin-top: (\d+)px;");
            Assert.InRange(edge + clear, covered + 4, covered + 20);
            Assert.Single(Regex.Matches(Html, "scroll-padding"));
        }

        /// <summary>A screen reader hears what each part of the page is. The field
        /// behind the phone's keyboard holds forty lines of filler, so it hears of
        /// that only while the keyboard is open. What a slider says itself is not
        /// read a second time.</summary>
        [Fact]
        public void AScreenReader_HearsOfWhatCounts()
        {
            Assert.Matches("<video [^>]*aria-label=\"The PC’s screen\"", Html);
            Assert.Matches("<textarea id=\"typing\" [^>]*aria-hidden=\"true\"", Html);
            Assert.All(Regex.Matches(Html, "<output [^>]*>"), m => Assert.Contains("aria-hidden=\"true\"", m.Value));
            const string Hidden = "nodes.typing.attributes['aria-hidden']";
            var page = Playing(new Page(width: 390, height: 844), input: true).Click("keyButton");
            Assert.Equal("false", page.Text(Hidden));
            Assert.Equal("true", page.Click("keyButton").Text(Hidden));
        }

        /// <summary>The page has the lists in its own script, and they are those
        /// of the window that shows another PC: up to what the PC's display has,
        /// and with what is picked. A PC with an older PadForge does not say how
        /// many pictures its display shows.</summary>
        [Theory]
        [InlineData(2560, 1600, 240, 60, 0, 0, 0)]
        [InlineData(1366, 768, 60, 60, 2160, 240, 1234)]
        [InlineData(1440, 2560, 165, 90, 1080, 45, 1500)]
        [InlineData(7680, 4320, 360, 240, 4320, 90, 80_000)]
        [InlineData(1920, 1080, 0, 170, 0, 0, 0)]
        public void TheLists_AreThoseOfTheWindow(int width, int height, int rate, int draws, int lines, int frames, int kbit)
        {
            var page = new Page().Load().Run($"for (var i = 0; i < 11; i++) {{ clock += 1000 / {draws}; frame(); }}").Run("emit(0, 'open')")
                .Hear(Has(new RemotePlayView { Custom = true, Lines = lines, Frames = frames, Kbit = kbit }, Display(1, width, height, rate, true)));
            void Same(int[] window, string list, int picked)
            {
                Assert.Equal(window.Prepend(0), page.Read($"nodes.{list}.children.map(function (o) {{ return Number(o.value); }})").EnumerateArray().Select(n => n.GetInt32()));
                Assert.Equal(picked.ToString(), page.Text($"nodes.{list}.value"));
            }
            Same(PictureChoices.Lines(Math.Min(width, height), lines), "lines", lines);
            Same(PictureChoices.Frames(rate, draws, frames), "frames", frames);
            Same(PictureChoices.Kbit(kbit), "kbit", kbit);
        }

        /// <summary>What the lists are called, and what they call their values. The
        /// codecs' own are the words the PC knows them by.</summary>
        [Fact]
        public void TheLists_NameTheirValues()
        {
            var page = new Page().Load().Run("emit(0, 'open')").Hear(Has(new RemotePlayView { Custom = true }, Display(1, 7680, 4320, 60, true)));
            string Names(string list) => page.Text($"nodes.{list}.children.map(function (o) {{ return o.textContent; }}).join(', ')");
            Assert.Equal(["Resolution: lines", "Frames per Second: frames", "Bitrate (Mbit/s): kbit", "Codec: codec"],
                Regex.Matches(Html[Html.IndexOf("id=\"custom\"", StringComparison.Ordinal)..], @"<label class=""row"">([^<]+?)\s*<select id=""(\w+)"">").Take(4)
                    .Select(m => m.Groups[1].Value + ": " + m.Groups[2].Value));
            Assert.Equal("Automatic, 240p, 360p, 480p, 540p, 720p, 800p, 900p, 1080p, 1200p, 1440p, 1600p, 2160p (4K), 2880p (5K), 4320p (8K)", Names("lines"));
            Assert.Equal("Automatic, 10, 15, 24, 30, 45, 60", Names("frames"));
            Assert.StartsWith("Automatic, 0.2, 0.3, 0.5, 0.75, 1, 1.5, 2, 3, 5, 8, 10, 15, 20,", Names("kbit"));
            Assert.Equal("Automatic, HEVC, H.264", Names("codec"));
            Assert.Equal(Enum.GetValues<RemotePlayCodec>().Select(c => JsonSerializer.SerializeToElement(new RemotePlayView { Codec = c }.ForPage()).GetProperty("codec").GetString()),
                page.Read("nodes.codec.children.map(function (o) { return o.value; })").EnumerateArray().Select(v => v.GetString()));
        }

        /// <summary>The lists end at the display that the PC shows: the one that
        /// is picked while it is there, and else the main one.</summary>
        [Fact]
        public void TheLists_FollowTheDisplay()
        {
            const string Ends = "[nodes.lines, nodes.frames].map(function (l) { return l.children[l.children.length - 1].value; }).join(' at ')";
            object small = Display(1, 1920, 1080, 60), large = Display(2, 5120, 2880, 120, main: true);
            var page = new Page().Load().Run("emit(0, 'open')").Hear(Has(new RemotePlayView { Custom = true }, small, large));
            Assert.Equal("2880 at 120", page.Text(Ends));
            Assert.Equal("1080 at 60", page.Choose("display", @"\\.\DISPLAY1").Text(Ends));
            var unplugged = new RemotePlayView { Custom = true, Display = @"\\.\DISPLAY1" };
            Assert.Equal("1080 at 60", page.Hear(Has(unplugged, small, large)).Text(Ends));
            Assert.Equal("2880 at 120", page.Hear(Has(unplugged, large)).Text(Ends));
        }

        /// <summary>A display of the PC changes while the page plays: a game ends
        /// that had it at 720p, or another one is plugged in. The PC says so, and the
        /// lists are those of the displays there are now. The menu stays open, and
        /// what is picked stays picked, also where the display cannot show it, and so
        /// does a slider that a finger holds.</summary>
        [Fact]
        public void ADisplayThatChanges_ChangesTheLists()
        {
            const string Lists = "[nodes.lines, nodes.frames].map(function (l) { return l.value + ' of ' + l.children[l.children.length - 1].value; }).join(', ')";
            const string Shown = "nodes.display.children.map(function (o) { return o.textContent; }).join(', ')";
            string Now(params object[] displays) => JsonSerializer.Serialize(new { type = "displays", displays });
            object game = Display(1, 1280, 720, 60, true), desk = Display(1, 3840, 2160, 120, true), other = Display(2, 1920, 1080, 75);
            var page = new Page().Load().Run("emit(0, 'open')").Hear(Has(new RemotePlayView { Custom = true }, game)).Click("menuButton");
            Assert.Equal(("0 of 720, 0 of 60", true), (page.Text(Lists), page.Is("nodes.displayRow.hidden")));

            page.Hear(Now(desk, other));
            Assert.Equal(("0 of 2160, 0 of 120", false, false), (page.Text(Lists), page.Is("nodes.displayRow.hidden"), page.Is("nodes.menu.hidden")));
            Assert.Equal("Primary Display, Display 1 (3840 x 2160), Display 2 (1920 x 1080)", page.Text(Shown));

            page.Choose("lines", "1440").Choose("frames", "90").Run("sockets[0].sent = []; nodes.pointer.value = '3.1'; fire(nodes.pointer, 'input')").Hear(Now(game));
            Assert.Equal(("1440 of 1440, 90 of 90", true, "3.1"), (page.Text(Lists), page.Is("nodes.displayRow.hidden"), page.Text("String(nodes.pointer.value)")));
            Assert.Equal(("[]", false), (page.Json("sockets[0].sent"), page.Is("nodes.menu.hidden")));

            // The display that is picked goes and comes back.
            page.Hear(Now(desk, other)).Choose("display", @"\\.\DISPLAY2");
            Assert.Equal("1440 of 1440, 90 of 90", page.Text(Lists));
            page.Choose("lines", "0").Choose("frames", "0");
            Assert.Equal("0 of 1080, 0 of 75", page.Text(Lists));
            Assert.Equal(("0 of 2160, 0 of 120", ""), (page.Hear(Now(desk)).Text(Lists), page.Text("nodes.display.value")));
            Assert.Equal(("0 of 1080, 0 of 75", @"\\.\DISPLAY2"), (page.Hear(Now(desk, other)).Text(Lists), page.Text("nodes.display.value")));
        }

        /// <summary>A browser rounds the time of each picture, Chromium to a tenth
        /// of a millisecond and others to a whole one. The list still ends at the
        /// screen's own rate. A hitch while the page loads does not
        /// count.</summary>
        [Theory]
        [InlineData(144, 0.1)]
        [InlineData(165, 0.1)]
        [InlineData(240, 0.1)]
        [InlineData(360, 0.1)]
        [InlineData(120, 1)]
        public void AScreensRate_IsReadFromARoundedClock(int draws, double rounded)
        {
            var page = new Page().Load().Run(FormattableString.Invariant(
                $"var from = clock, at = 0; for (var i = 0; i < 12; i++) {{ at += (i === 3 ? 4 : 1) * 1000 / {draws}; clock = from + Math.round(at / {rounded}) * {rounded}; frame(); }}"));
            page.Run("emit(0, 'open')").Hear(Has(new RemotePlayView { Custom = true }, Display(1, 1920, 1080, 0, true)));
            Assert.Equal(draws.ToString(), page.Text("nodes.frames.children[nodes.frames.children.length - 1].value"));
        }

        /// <summary>Custom that was picked on a line that was dead already is told
        /// again where the PC has something else.</summary>
        [Theory]
        [InlineData("quality: 'balanced', custom: false, lines: 0", """[{"type":"view","view":{"quality":"best","custom":true,"lines":1080}}]""")]
        [InlineData("quality: 'best', custom: true, lines: 1080", "[]")]
        public void CustomThatWasPickedOnADeadLine_IsToldAgain(string has, string told)
        {
            var page = Playing().Pick("quality", "custom").Choose("lines", "1080").Run("emit(0, 'close'); advance(500); emit(1, 'open')");
            page.Run("emit(1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r1', pad: null, view: { " + has + " } })");
            Assert.Equal(("custom", "1080", told), (page.Checked("quality"), page.Text("nodes.lines.value"), page.Json(Views)));
        }

        /// <summary>A page can show several PCs, and one of them may have a PadForge
        /// up to 7.1.1, which does not know Custom. The page does not offer it there,
        /// and the quality is the one that PC has. What was picked on a dead line is
        /// told again without Custom's own words, which such a PC never says back. A
        /// PC that knows Custom brings it back.</summary>
        [Fact]
        public void APcThatDoesNotKnowCustom_IsNotOfferedIt()
        {
            const string Old = "emit(sockets.length - 1, 'message', { type: 'allowed', pc: 'STUDY', resume: 'r1', pad: null, view: { quality: 'QUALITY', sound: true } })";
            const string Again = "emit(sockets.length - 1, 'close'); advance(500); emit(sockets.length - 1, 'open')";
            const string Told = "sockets[sockets.length - 1].sent.filter(function (m) { return m.view && m.type === 'view'; }).map(function (m) { return m.view; })";
            (string, bool, bool) Shows(Page page) => (page.Checked("quality"), page.Is("nodes.quality.classList.contains('three')"), page.Is("nodes.custom.hidden"));

            var kept = new Page(kept: """{"view":{"quality":"best","custom":true,"lines":1080}}""").Load();
            Assert.Equal(("custom", false, false), Shows(kept));
            Assert.Equal(("balanced", true, true), Shows(kept.Run("emit(0, 'open')").Run(Old.Replace("QUALITY", "balanced"))));
            Assert.Equal("[]", kept.Json(Told));

            // Picked before the PC answered, and on a line that was dead.
            var early = new Page().Load().Pick("quality", "custom").Choose("lines", "1080").Run("emit(0, 'open')").Run(Old.Replace("QUALITY", "balanced"));
            Assert.Equal(("best", true, true), Shows(early));
            Assert.Equal("""[{"quality":"best"}]""", early.Json(Told));
            early.Run(Again).Run(Old.Replace("QUALITY", "best"));
            Assert.Equal(("best", "[]"), (early.Checked("quality"), early.Json(Told)));

            early.Run(Again).Run($"emit(sockets.length - 1, 'message', {Has(new RemotePlayView { Quality = RemotePlayQuality.Best, Custom = true })})");
            Assert.Equal(("custom", false, false), Shows(early));
        }

        /// <summary>H.264 that is picked is offered alone. HEVC that is picked comes
        /// first wherever the browser takes it at all, and as large as it takes it,
        /// also where it does not call that smooth or easy for the device.</summary>
        [Theory]
        [InlineData("{ supported: true, smooth: true, powerEfficient: true }", "hevc 8192x4320, h264 2532x1170", "hevc 8192x4320, h264 2532x1170")]
        [InlineData("{ supported: true, smooth: true, powerEfficient: false }", "h264 2532x1170", "hevc 8192x4320, h264 2532x1170")]
        [InlineData("{ supported: what.video.width <= 4096, smooth: what.video.width <= 1920, powerEfficient: true }", "hevc 1920x1080, h264 2532x1170", "hevc 4096x2304, h264 2532x1170")]
        [InlineData("{ supported: what.video.height <= 2304, smooth: false, powerEfficient: true }", "h264 2532x1170", "hevc 4096x2304 as it is, h264 2532x1170")]
        [InlineData("{ supported: false, smooth: false, powerEfficient: false }", "h264 2532x1170", "h264 2532x1170")]
        public void TheCodecThatIsPicked_IsWhatThePageOffers(string can, string automatic, string hevc)
        {
            string Offers(RemotePlayCodec codec, bool custom = true) => Decoding("/^video\\/H265/.test(what.video.contentType) ? " + can + " : {}").Load().Run("emit(0, 'open')")
                .Hear(Has(new RemotePlayView { Quality = RemotePlayQuality.Best, Custom = custom, Codec = codec })).Run("advance(400)").Text(Entries);
            Assert.Equal((automatic, hevc, "h264 2532x1170"), (Offers(RemotePlayCodec.Automatic), Offers(RemotePlayCodec.Hevc), Offers(RemotePlayCodec.H264)));
            Assert.Equal((automatic, automatic), (Offers(RemotePlayCodec.Hevc, custom: false), Offers(RemotePlayCodec.H264, custom: false)));
        }

        /// <summary>HEVC is in the list where this browser decodes it in any way,
        /// and where it was picked before.</summary>
        [Theory]
        [InlineData("{ supported: true, smooth: false, powerEfficient: false }", RemotePlayCodec.Automatic, "|hevc|h264")]
        [InlineData("{ supported: false }", RemotePlayCodec.Automatic, "|h264")]
        [InlineData("{ supported: false }", RemotePlayCodec.Hevc, "|hevc|h264")]
        public void TheListHasTheCodecs_ThatTheBrowserDecodes(string can, RemotePlayCodec picked, string list)
        {
            var page = ByHand(new RemotePlayView { Custom = true, Codec = picked }, Decoding("/^video\\/H265/.test(what.video.contentType) ? " + can + " : {}"));
            Assert.Equal(list, page.Text("nodes.codec.children.map(function (o) { return o.value; }).join('|')"));
        }

        /// <summary>A device that is too slow for the HEVC that was picked keeps
        /// it, and gets smaller pictures. One that shows nothing of it gets H.264.
        /// Each goes as far as the next pick: a value that is picked brings back
        /// all of the picture, and HEVC that is picked anew gets another
        /// try.</summary>
        [Fact]
        public void HevcThatIsPicked_StaysAsLongAsItShowsAnything()
        {
            var page = ByHand(new RemotePlayView { Custom = true, Codec = RemotePlayCodec.Hevc }, Decoding("{ supported: true, smooth: true, powerEfficient: true }"))
                .Run("coded = 'H265'; nodes.picture.videoWidth = 2560; nodes.picture.videoHeight = 1440").Second(60, 50, times: 7);
            Assert.Equal(("""[["view","1920x1080 at 60 in hevc h264"]]""", false), (page.Json(Rooms), page.Is("nodes.qualityNote.hidden")));
            Assert.StartsWith("This device could not keep up,", page.Text("nodes.qualityNote.textContent"));
            page.Second(5, 0, times: 2);
            Assert.Equal("[]", page.Json(Rooms));
            page.Second(5, 0);
            Assert.Equal("""[["view","1920x1080 at 60 in h264"]]""", page.Json(Rooms));

            page.Choose("kbit", "8000");
            Assert.Equal("""[["view",{"kbit":8000}],["view","2532x1170 at 60 in h264"]]""", page.Json(Rooms));
            Assert.StartsWith("Automatic leaves", page.Text("nodes.qualityNote.textContent"));
            page.Choose("codec", "h264").Choose("codec", "hevc");
            Assert.Equal("""[["view",{"codec":"h264"}],["view",{"codec":"hevc"}],["view","2532x1170 at 60 in hevc h264"]]""", page.Json(Rooms));
        }

        /// <summary>What is picked counts beyond this device's own room, so the
        /// less that a slow one gets stands with each of its codecs too, where the
        /// PC always respects it. It holds for a display that is turned, also
        /// where the browser takes a size sideways alone.</summary>
        [Theory]
        [InlineData("Math.max(what.video.width, what.video.height) <= 4096", "", 1440, 2560)]
        [InlineData("what.video.width <= 4096 && what.video.height <= 2304", " as it is", 1296, 2304)]
        public void ASlowDevice_GetsLessThanWasPicked(string takes, string asIs, int turnedWidth, int turnedHeight)
        {
            var view = new RemotePlayView { Quality = RemotePlayQuality.Best, Custom = true, Lines = 2160, Frames = 120, Codec = RemotePlayCodec.Hevc };
            var page = ByHand(view, Decoding("{ supported: " + takes + ", smooth: true, powerEfficient: " + takes + " }")).Run("coded = 'H265'; nodes.picture.videoWidth = 3840; nodes.picture.videoHeight = 2160");
            string Both(string size) => $"hevc {size}{asIs} at 60, h264 {size}{asIs} at 60";
            Assert.Equal(Both("4096x2304"), page.Second(115, 80, times: 7).Text(Entries));
            Assert.Equal(Both(asIs == "" ? "2560x1440" : "2560x2304"), page.Second(60, 40, times: 6).Text(Entries));

            var wish = StreamWish.Of(view, LinkStreamWish.Read(page.Read("sockets[0].sent.pop()")).Value, true);
            (int, int) Sent(int width, int height) => PictureSize.Fit(width, height, wish, int.MaxValue, wish.Hevc.Value);
            Assert.Equal(((2560, 1440), (turnedWidth, turnedHeight)), (Sent(3840, 2160), Sent(2160, 3840)));
        }

        /// <summary>A device that is too slow for 8K does not fall to 1440 lines at
        /// once.</summary>
        [Fact]
        public void ALargePicture_BecomesSmallerStepByStep()
        {
            var page = Playing().Run("nodes.picture.videoWidth = 7680; nodes.picture.videoHeight = 4320").Second(60, 50);
            foreach (int lines in new[] { 2880, 2160, 1440, 1080 })
            {
                page.Second(60, 50, times: 6);
                Assert.Equal($"[[\"view\",\"{lines * 16 / 9}x{lines} at 60 in h264\"]]", page.Json(Rooms));
                page.Run($"nodes.picture.videoWidth = {lines * 16 / 9}; nodes.picture.videoHeight = {lines}");
            }
        }

        /// <summary>Under the lists the menu says what arrives, measured over the
        /// last second. It says nothing before there is one to measure, and nothing
        /// of a picture that stands still behind a card. With the menu closed, or
        /// without Custom, nobody reads it.</summary>
        [Fact]
        public void UnderTheLists_TheMenuSaysWhatArrives()
        {
            var page = ByHand(new RemotePlayView { Custom = true }).Click("menuButton")
                .Run("coded = 'H265'; var counts = peers[0].counts; counts.frameWidth = 2560; counts.frameHeight = 1600");
            string After(int frames, int bytes)
                => page.Run($"counts.bytesReceived += {bytes - 20_000}; counts.headerBytesReceived += 20000").Second(frames, frames).Text("nodes.now.textContent");
            Assert.Equal("", After(60, 5_250_000));
            Assert.Equal("Now: 2560 x 1600, 60 fps, HEVC, 42 Mbit/s", After(60, 5_250_000));
            Assert.Equal("Now: 2560 x 1600, 24 fps, HEVC, 8.0 Mbit/s", After(24, 1_000_000));
            Assert.Equal("Now: 2560 x 1600, 240 fps, HEVC, 10 Mbit/s", After(240, 1_249_000));
            page.Run("coded = 'H264'");
            Assert.Equal("Now: 2560 x 1600, 5 fps, H.264, 0.2 Mbit/s", After(5, 25_000));
            page.Run("coded = ''"); // the browser does not name it
            Assert.Equal("Now: 2560 x 1600, 5 fps, 0.2 Mbit/s", After(5, 25_000));
            Assert.Equal("", After(0, 20_000)); // the PC sends nothing of a screen on which nothing moves

            foreach (var (away, back) in new[]
                     {
                         ("fire(nodes.scrim, 'click')", "fire(nodes.menuButton, 'click')"),
                         ("emit(0, 'message', { type: 'held', on: true })", "emit(0, 'message', { type: 'held', on: false })"),
                         ("fire(nodes.quality.children[2], 'click')", "fire(nodes.quality.children[3], 'click')"),
                     })
            {
                Assert.Equal((away, ""), (away, page.Run(away).Text("nodes.now.textContent")));
                Assert.Equal((away, ""), (away, After(60, 5_250_000)));
                Assert.Equal((away, ""), (away, page.Run(back).Text("nodes.now.textContent")));
                Assert.Equal((away, "Now: 2560 x 1600, 60 fps, 42 Mbit/s"), (away, After(60, 5_250_000)));
            }
        }

        /// <summary>HDR comes over the same kind of HEVC as 8 bits do, so the
        /// browser's report names both alike. The line asks the picture on the
        /// screen, gives it back at once, and asks none of H.264.</summary>
        [Fact]
        public void APictureInHdr_IsCalledSo()
        {
            var page = ByHand(new RemotePlayView { Custom = true }).Click("menuButton")
                .Run("coded = 'H265'; var counts = peers[0].counts, transfer = '', made = 0, open = 0; counts.frameWidth = 2560; counts.frameHeight = 1440").Second(60, 60);
            string Now(string transfer) => page.Run($"transfer = '{transfer}'; counts.bytesReceived += 5250000").Second(60, 60).Text("nodes.now.textContent");
            Assert.Equal("Now: 2560 x 1440, 60 fps, HEVC, 42 Mbit/s", Now("pq")); // this browser has nothing that tells
            page.Run("""
                function VideoFrame(of) {
                    if (of !== nodes.picture || !transfer) throw new Error("There is no picture");
                    made++; open++;
                    this.colorSpace = { transfer: transfer };
                }
                VideoFrame.prototype.close = function () { open--; };
                """);
            Assert.Equal("Now: 2560 x 1440, 60 fps, HEVC HDR, 42 Mbit/s", Now("pq"));
            Assert.Equal("Now: 2560 x 1440, 60 fps, HEVC, 42 Mbit/s", Now("bt709"));
            Assert.Equal("Now: 2560 x 1440, 60 fps, HEVC HDR, 42 Mbit/s", Now("pq"));
            Assert.Equal("Now: 2560 x 1440, 60 fps, HEVC, 42 Mbit/s", Now(""));
            page.Run("coded = 'H264'");
            Assert.Equal("Now: 2560 x 1440, 60 fps, H.264, 42 Mbit/s", Now("pq"));
            Assert.Equal((3, 0), ((int)page.Number("made"), (int)page.Number("open")));
        }

        // ─────────────────────────────────────────────
        //  The pad's line
        // ─────────────────────────────────────────────

        /// <summary>A pad says what it holds, says it again on a new line and
        /// when the PC asks, and answers each ping. Its rumble holds while the
        /// pings carry it.</summary>
        [Fact]
        public void ThePad_SaysWhatItHolds()
        {
            var page = Allowed("d1");
            Assert.Equal("""{"type":"caps","vibrate":true}""", page.Json("sockets[1].sent[0]"));
            page.Touch(A, "touchstart").Run("emit(1, 'message', { type: 'resync' })");
            Assert.Equal("""[{"type":"input","kind":"button","code":0,"value":1},{"type":"input","kind":"button","code":0,"value":1}]""", page.Json("sockets[1].sent.slice(1)"));

            page.Run("shakes = []; emit(1, 'message', { type: 'ping', n: 7, l: 0, r: 65535 }); advance(150)");
            Assert.Equal("""{"type":"hb","n":7}""", page.Json("sockets[1].sent[3]"));
            Assert.Equal("[200,200]", page.Json("shakes"));
            page.Run("emit(1, 'message', { type: 'ping', n: 8, l: 0, r: 0 }); advance(1000)");
            Assert.Equal("[200,200,0]", page.Json("shakes"));

            // The line drops, and the next one hears what is held.
            page.Run("emit(1, 'close')");
            Assert.True(page.Is("nodes.pad.classList.contains('off')"));
            page.Run("advance(500); emit(2, 'open')");
            Assert.Equal("""["caps",0,1]""", page.Json("[sockets[2].sent[0].type, sockets[2].sent[1].code, sockets[2].sent[1].value]"));
            page.Touch(A, "touchend");
            Assert.Equal("""{"type":"input","kind":"button","code":0,"value":0}""", page.Json("sockets[2].sent[2]"));
        }

        /// <summary>A line the PC closed with a reason is no dropped line:
        /// another page has the pad, or the user ended it. It is opened again
        /// only once the page is seen again.</summary>
        [Theory]
        [InlineData("replaced")]
        [InlineData("ended")]
        public void APadThePcTookAway_IsLeftAlone(string reason)
        {
            var page = Playing(pad: "d1").Run("emit(1, 'close', { code: 1000, reason: '" + reason + "' }); advance(60000)");
            Assert.Equal(2, page.Number("sockets.length"));
            page.Run("hide(true); hide(false)");
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[2].url"));
        }

        /// <summary>What the user says on the PC ends the pad as well. A lost
        /// line, a card nobody answered and a page's own Stop leave
        /// it.</summary>
        [Fact]
        public void TheUsersWordOnThePc_EndsThePad()
        {
            var ends = Enum.GetNames<RemotePlayEnd>().Select(n => char.ToLowerInvariant(n[0]) + n.Substring(1)).Where(why =>
            {
                var page = Allowed("d1").Hear("{\"type\":\"ended\",\"why\":\"" + why + "\",\"seconds\":0}");
                bool closed = page.Number("sockets[1].closeCalls") == 1;
                page.Run("advance(60000); hide(true); hide(false)");
                Assert.Equal(2, page.Number("sockets.length"));
                return closed;
            });
            Assert.Equal(new[] { "blocked", "off", "paused", "refused", "replaced", "stopped" }, ends.OrderBy(e => e));
        }

        /// <summary>A line that falls silent is dead, and the page's other one
        /// with it: both are dialed again. One that cannot keep up is replaced
        /// before it delivers the past.</summary>
        [Fact]
        public void ASilentLine_IsReplaced()
        {
            var page = Allowed("d1").Run("emit(1, 'message', { type: 'ping', n: 1, l: 0, r: 0 }); advance(3999)");
            Assert.Equal((2, "starting"), (page.Number("sockets.length"), page.Card.State));
            page.Run("advance(1)");
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[2].url"));
            Assert.Equal("lost", page.Card.State);
            page.Run("advance(500)");
            Assert.EndsWith("/play/socket", page.Text("sockets[3].url"));
            Assert.Equal((1, 1), (page.Number("sockets[0].closeCalls"), page.Number("sockets[1].closeCalls")));

            page = Allowed("d1").Run("sockets[1].bufferedAmount = 70000; emit(1, 'message', { type: 'ping', n: 1, l: 0, r: 0 })");
            Assert.Equal((1, 3), (page.Number("sockets[1].closeCalls"), page.Number("sockets.length")));
            Assert.Equal(1, page.Number("sockets[1].sent.length"));
        }

        /// <summary>A hidden page lets go of what it holds and dials nothing.
        /// Seen again, it dials what it lost.</summary>
        [Fact]
        public void AHiddenPage_LetsGo()
        {
            var page = Allowed("d1").Touch(A, "touchstart").Run("hide(true)");
            Assert.Equal("""{"type":"input","kind":"button","code":0,"value":0}""", page.Json("sockets[1].sent[2]"));
            page.Run("emit(1, 'message', { type: 'ping', n: 4, l: 9, r: 9 }); emit(1, 'close'); emit(0, 'close'); advance(60000)");
            Assert.Equal((2, 3, "lost"), (page.Number("sockets.length"), page.Number("sockets[1].sent.length"), page.Card.State));
            page.Run("hide(false)");
            Assert.Equal("""["/play/pad?id=d1","/play/socket"]""", page.Json("sockets.slice(2).map(function (s) { return s.url.replace('wss://192.168.1.24:8080', ''); })"));
        }

        /// <summary>A controller attached to the phone moves the same pad. The
        /// press that shows it to the page is not sent, the drawn pad steps
        /// aside while it is used, and what it held is let go when it
        /// leaves.</summary>
        [Fact]
        public void AnAttachedController_MovesTheSamePad()
        {
            var page = Allowed("d1").Run(Attach);
            Assert.Equal(new[] { "caps", "caps" }, page.Read("sockets[1].sent.map(function (m) { return m.type; })").EnumerateArray().Select(e => e.GetString()));
            page.Run("sockets[1].sent = []; gp.buttons[0] = { pressed: false, value: 0 }; gp.buttons[1] = { pressed: true, value: 1 }; gp.axes[0] = 1; frame(); frame()");
            Assert.Equal("""[["button",0,0],["button",1,1],["axis",0,65535]]""", page.Json("sockets[1].sent.map(function (m) { return [m.kind, m.code, m.value]; })"));
            Assert.True(page.Is("nodes.pad.classList.contains('aside')"));
            page.Run("fire(document, 'touchstart')");
            Assert.False(page.Is("nodes.pad.classList.contains('aside')"));
            page.Run("sockets[1].sent = []; gamepads = []; frame()");
            Assert.Equal("""[["button",1,0],["axis",0,32767]]""",
                page.Json("sockets[1].sent.filter(function (m) { return m.type === 'input'; }).map(function (m) { return [m.kind, m.code, m.value]; })"));
        }

        /// <summary>A controller attached to the phone, found with a button
        /// held.</summary>
        private const string Attach = """
            var gp = { index: 0, id: 'Xbox', mapping: 'standard', connected: true, axes: [0, 0, 0, 0], buttons: [] };
            for (var i = 0; i < 17; i++) gp.buttons.push({ pressed: i === 0, value: i === 0 ? 1 : 0 });
            gamepads = [gp];
            fire(window, 'gamepadconnected');
            frame();
            """;

        /// <summary>A controller the browser does not know, with its axes 2 and
        /// 5 where they are at first sight. The other axes are at 0.</summary>
        private static Page Unknown(string axis2, string axis5)
            => Allowed("d1").Run(Attach.Replace("'standard'", "''").Replace("[0, 0, 0, 0]", $"[0, 0, {axis2}, 0, 0, {axis5}]")).Run("sockets[1].sent = []");

        /// <summary>What axes went to the PC since the last look, each with its
        /// number and its value.</summary>
        private const string AxesSaid = "sockets[1].sent.splice(0).filter(function (m) { return m.kind === 'axis'; }).map(function (m) { return [m.code, m.value]; })";

        /// <summary>A controller the browser does not know has its axes by
        /// number, and the pad's axes 2 and 5 are its triggers. A trigger there
        /// works and a stick there pulls none. Chromium gives each axis its
        /// place at first sight. Firefox gives an axis that has not moved since
        /// as exactly 0, a trigger too.</summary>
        [Theory]
        // Chromium: two triggers, the right stick, that stick pushed left as the browser shows the controller, and a stick beside a trigger.
        [InlineData("-1", "-1", "[[0, -1], [1, 1], [-1, -1]]", "[[2,32767],[2,65535],[5,65535],[2,0],[5,0]]")]
        [InlineData("0.004", "0.004", "[[1, -1], [-1, 1], [0.004, 0.004]]", "[]")]
        [InlineData("-0.6", "0.004", "[[-1, 0.004], [0.004, -1], [0.004, 0.004]]", "[]")]
        [InlineData("0.004", "-1", "[[-1, 1], [0.004, -1]]", "[[5,65535],[5,0]]")]
        // Firefox: two triggers after a button, the same after the pull of one, and the right stick.
        [InlineData("0", "0", "[[0, 0], [-0.95, 0], [1, 0], [-1, -0.6], [-1, 1], [-1, -1]]", "[[2,1638],[2,65535],[2,0],[5,13107],[5,65535],[5,0]]")]
        [InlineData("0", "-0.85", "[[0, 1], [0, -1], [-0.9, -1], [1, -1]]", "[[5,65535],[5,0],[2,3277],[2,65535]]")]
        [InlineData("0", "0", "[[-0.1, 0], [-1, 0.2], [0.004, -1], [0.004, 0.004]]", "[]")]
        public void AnUnknownControllersTriggers(string axis2, string axis5, string moves, string said)
        {
            var page = Unknown(axis2, axis5).Run(moves + ".forEach(function (at) { gp.axes[2] = at[0]; gp.axes[5] = at[1]; frame(); })");
            Assert.Equal(said, page.Json(AxesSaid));
        }

        /// <summary>A quick first pull is far on its way by the next picture,
        /// and so is a stick that is flicked. The page looks every 4 ms, so it
        /// sees both begin. What it sees there it sends with the picture
        /// only.</summary>
        [Theory]
        [InlineData("-0.8", "[0.2, 1, -1]", "[[5,39321],[5,65535],[5,0]]")]
        [InlineData("-0.2", "[-1, 1, 0.004]", "[]")]
        public void AQuickFirstMove_IsSeenBeforeThePicture(string begins, string pictures, string said)
        {
            var page = Unknown("0", "0").Run($"gp.axes[5] = {begins}; advance(4)");
            Assert.Equal("[]", page.Json(AxesSaid));
            Assert.Equal(said, page.Run(pictures + ".forEach(function (at) { gp.axes[5] = at; frame(); })").Json(AxesSaid));
        }

        /// <summary>The page looks that often only while a trigger's number of
        /// an unknown controller has not moved and somebody sees the
        /// page.</summary>
        [Fact]
        public void TheQuickLook_EndsWithItsReason()
        {
            // The page's other timers that run so soon are done after the 8 ms.
            const string Settle = "advance(8)", Looks = "Object.keys(timers).filter(function (id) { return timers[id].at <= clock + 4; }).length";
            Assert.Equal(0, Unknown("-1", "-1").Run(Settle).Number(Looks));
            Assert.Equal(0, Unknown("0.004", "0.004").Run(Settle).Number(Looks));
            Assert.Equal(0, Allowed("d1").Run(Attach).Run(Settle).Number(Looks));
            Assert.Equal(0, Allowed("d1").Run(Attach.Replace("'standard'", "''").Replace("[0, 0, 0, 0]", "[0, 0]")).Run(Settle).Number(Looks));

            var page = Unknown("0", "0").Run(Settle);
            Assert.Equal(1, page.Number(Looks));
            Assert.Equal(1, page.Run("gp.axes[5] = -0.8; advance(40)").Number(Looks));
            Assert.Equal(0, page.Run("gp.axes[2] = 0.1; advance(4)").Number(Looks));

            page = Unknown("0", "0").Run(Settle).Run("hide(true)");
            Assert.Equal(0, page.Number(Looks));
            Assert.Equal(1, page.Run("hide(false)").Number(Looks));
            Assert.Equal(0, page.Run("gamepads = []; fire(window, 'gamepaddisconnected')").Number(Looks));

            // Another one takes its place.
            page = Unknown("0", "0").Run(Settle).Run("gp = Object.assign({}, gp, { id: 'Other' }); gamepads = [gp]; frame()");
            Assert.Equal(1, page.Number(Looks));
            page.Run("gp = Object.assign({}, gp, { id: 'Third', axes: [0, 0, -1, 0, 0, -1] }); gamepads = [gp]; frame()");
            Assert.Equal(0, page.Number(Looks));
        }

        /// <summary>When an unknown controller leaves, or nobody sees the page,
        /// its triggers end at 0. One that never moved was never sent, and
        /// still counts from its first move. The other axes go where they were
        /// at first sight.</summary>
        [Fact]
        public void AnUnknownController_LetsItsTriggersGo()
        {
            var page = Unknown("-1", "-0.96").Run("gp.axes[2] = 0; gp.axes[5] = 1; gp.axes[3] = 1; frame()");
            Assert.Equal("[[2,32767],[3,65535],[5,65535]]", page.Json(AxesSaid));
            Assert.Equal("[[2,0],[3,32767],[5,0]]", page.Run("gamepads = []; frame()").Json(AxesSaid));

            page = Unknown("0", "-0.85").Run("gp.axes[5] = 1; frame()");
            Assert.Equal("[[5,65535]]", page.Json(AxesSaid));
            Assert.Equal("[[5,0]]", page.Run("hide(true); hide(false)").Json(AxesSaid));
            Assert.Equal("[[2,3277],[5,65535]]", page.Run("gp.axes[2] = -0.9; frame()").Json(AxesSaid));
            Assert.Equal("[[2,0],[5,0]]", page.Run("gamepads = []; frame()").Json(AxesSaid));

            Assert.Equal("[]", Unknown("0", "0").Run("frame(); gamepads = []; frame()").Json(AxesSaid));
        }

        /// <summary>A phone that shows no pad and has no controller has nothing
        /// to play with, so it has no pad's line and is no controller on the
        /// PC. The first thing to play with opens the line, and the last one
        /// that goes ends it.</summary>
        [Fact]
        public void APageWithNothingToPlayWith_HasNoPadsLine()
        {
            string PickPad(string value) => $"nodes.padPick.value = '{value}'; fire(nodes.padPick, 'change')";
            Assert.Equal(0, new Page(kept: """{"pad":"d1","view":{"playOnOpen":false,"pad":"none"}}""").Load().Number("sockets.length"));
            var page = new Page().Load().Run("emit(0, 'open')")
                .Hear("""{"type":"allowed","pc":"STUDY","seconds":0,"resume":"r1","pad":"d1","view":{"pad":"none"}}""");
            Assert.Equal(1, page.Number("sockets.length"));

            page.Run(PickPad("standard"));
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[1].url"));
            page.Run("emit(1, 'open')").Run(PickPad("none"));
            Assert.Equal((2, 1), (page.Number("sockets.length"), page.Number("sockets[1].closeCalls")));

            page.Run(Attach);
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[2].url"));
            page.Run("emit(2, 'open'); gp.buttons[1] = { pressed: true, value: 1 }; frame()");
            Assert.Equal("""{"type":"input","kind":"button","code":1,"value":1}""", page.Json("sockets[2].sent[sockets[2].sent.length - 1]"));
            // The drawn pad beside it changes nothing.
            page.Run(PickPad("standard")).Run(PickPad("none"));
            Assert.Equal((3, 0), (page.Number("sockets.length"), page.Number("sockets[2].closeCalls")));
            page.Run("gamepads = []; frame()");
            Assert.Equal((3, 1), (page.Number("sockets.length"), page.Number("sockets[2].closeCalls")));

            // A dropped line is not dialed again once nothing needs it.
            page = Playing(pad: "d1").Run("emit(1, 'close')").Run(PickPad("none")).Run("advance(60000)");
            Assert.Equal(2, page.Number("sockets.length"));
        }

        // ─────────────────────────────────────────────
        //  Touch, mouse and keys
        // ─────────────────────────────────────────────

        /// <summary>A finger on the picture touches the PC's screen at the same
        /// place, and the PC hears four times a second that it is still down. A
        /// second finger takes it back, and the two zoom the picture
        /// here.</summary>
        [Fact]
        public void AFingerOnThePicture_TouchesThePc()
        {
            var page = Playing(new Page(width: 800, height: 450), input: true);
            page.Finger("touchstart", (1, 400, 180)).Finger("touchmove", (1, 480, 270)).Run("advance(250)");
            Assert.Equal("""[[0,32768,26214],[1,39321,39321],"hold"]""", page.Said());
            page.Finger("touchend", (1, 480, 270)).Run("advance(1000)");
            Assert.Equal("[[2,39321,39321]]", page.Said());

            page.Finger("touchstart", (1, 360, 180)).Finger("touchstart", (2, 440, 180)).Finger("touchmove", (1, 320, 180), (2, 480, 180));
            Assert.Equal(("[[0,29491,26214],[3,29491,26214]]", "translate(-400px, -180px) scale(2)"), (page.Said(), page.Text("nodes.picture.style.transform")));
            // Another way to show the picture begins with all of it.
            page.Pick("fit", "fill");
            Assert.Equal("", page.Text("nodes.picture.style.transform"));
            // So does a picture of another shape, which this one then covers the screen with.
            page.Run("nodes.picture.videoWidth = 1920; nodes.picture.videoHeight = 1200; fire(nodes.picture, 'resize', {}, true)");
            Assert.Matches(@"scale\(1\.11\d+\)$", page.Text("nodes.picture.style.transform"));
        }

        /// <summary>On a far way a finger that moves says so 30 to 60 times a
        /// second, with its newest place. Where it comes down and goes up is said
        /// at once, and what waits goes in front of that. On a near way each move
        /// goes at once.</summary>
        [Theory]
        [InlineData(0, "[[1,36044,26214],[1,39321,26214],[1,42598,26214]]", "[]")]
        [InlineData(59, "[[1,36044,26214],[1,39321,26214],[1,42598,26214]]", "[]")]
        [InlineData(90, "[[1,36044,26214]]", "[[1,42598,26214]]")]
        [InlineData(600, "[[1,36044,26214]]", "[[1,42598,26214]]")]
        public void OnAFarWay_AFingerSaysLess(int roundTrip, string first, string then)
        {
            var page = Playing(new Page(width: 800, height: 450), input: true).Run($"trip = {roundTrip}").Second(60, 60, times: 2);
            page.Finger("touchstart", (1, 400, 180)).Run("advance(40)");
            Assert.Equal("[[0,32768,26214]]", page.Said());
            page.Finger("touchmove", (1, 440, 180)).Run("advance(1)").Finger("touchmove", (1, 480, 180)).Run("advance(1)").Finger("touchmove", (1, 520, 180));
            Assert.Equal(first, page.Said());
            page.Run($"advance({Math.Max(0, Math.Min(roundTrip / 6, 33) - 3)})");
            Assert.Equal("[]", page.Said());
            page.Run("advance(2)");
            Assert.Equal(then, page.Said());

            page.Finger("touchmove", (1, 560, 180)).Finger("touchend", (1, 560, 180));
            Assert.Equal("[[1,45875,26214],[2,45875,26214]]", page.Said());
            page.Run("advance(200)");
            Assert.Equal("[]", page.Said());
        }

        /// <summary>Only the way that the picture takes counts. Firefox tells all
        /// that it tried, in any order, and a second network may be far slower. One
        /// without an entry for the transport marks the way it has picked.</summary>
        [Theory]
        [InlineData("[['P2', far], ['P1', pair], ['P3', far], ['T1', { type: 'transport', selectedCandidatePairId: 'P1' }]]", 20, 3)]
        [InlineData("[['T1', { type: 'transport', selectedCandidatePairId: 'P1' }], ['P1', pair], ['P2', far]]", 20, 3)]
        [InlineData("[['P2', far], ['P1', Object.assign({ selected: true }, pair)], ['P3', Object.assign({ selected: false }, far)]]", 20, 3)]
        [InlineData("[['P2', far], ['P1', pair], ['T1', { type: 'transport', selectedCandidatePairId: 'P2' }]]", 20, 1)]
        public void TheWayThePictureTakes_IsTheOneThatCounts(string ways, int trip, int said)
        {
            var page = Playing(new Page(width: 800, height: 450), input: true)
                .Run("ways = function (pair) { var far = { type: 'candidate-pair', currentRoundTripTime: 0.6 }; return " + ways + $"; }}; trip = {trip}").Second(60, 60, times: 2);
            page.Finger("touchstart", (1, 400, 180)).Run("advance(40)").Said();
            page.Finger("touchmove", (1, 440, 180)).Run("advance(1)").Finger("touchmove", (1, 480, 180)).Run("advance(1)").Finger("touchmove", (1, 520, 180));
            Assert.Equal(said, page.Read("sockets[0].sent").GetArrayLength());
        }

        /// <summary>A device the user did not let control this PC sends no
        /// touches. Its page says once, after a tap, where that can be turned
        /// on: in this PC's list where it has the device, which it has of a
        /// linked PC's page too. Turned on there, it counts at once. Turned
        /// off again, the page says so once more.</summary>
        [Theory]
        [InlineData("https:", true, "To use touch here, turn on Control This PC on PadForge’s Remote Play page on STUDY.")]
        [InlineData("http:", true, "To use touch here, turn on Control This PC on PadForge’s Remote Play page on STUDY.")]
        [InlineData("http:", false, "To use touch here, open this page again and turn on Let It Control This PC Too on the card that STUDY shows.")]
        public void WithoutTheRight_ATapSaysWhy(string protocol, bool kept, string why)
        {
            var page = Playing(new Page(width: 800, height: 450, protocol: protocol), kept: kept);
            Assert.Equal(("", why), (page.Note, page.Text("nodes.touchNote.textContent")));
            Page Tap() => page.Finger("touchstart", (1, 400, 180)).Finger("touchend", (1, 400, 180));
            Assert.Equal(("[]", why), (Tap().Said(), page.Note));
            Assert.Equal("", page.Run("advance(8000)").Note);
            Assert.Equal("", Tap().Note);

            page.Hear("""{"type":"input","on":true}""");
            Assert.StartsWith("A tap clicks,", page.Text("nodes.touchNote.textContent"));
            Assert.Equal("[[0,32768,26214],[2,32768,26214]]", Tap().Said());
            Assert.Equal("""["letGo"]""", page.Finger("touchstart", (1, 400, 180)).Run("sockets[0].sent = []").Hear("""{"type":"input","on":false}""").Said());
            Assert.Equal("[]", page.Finger("touchmove", (1, 480, 180)).Finger("touchend", (1, 480, 180)).Said());
            Assert.Equal(why, Tap().Note);
            Assert.Equal(("", ""), (page.Run("advance(8000)").Note, Tap().Note));
        }

        /// <summary>Touch can be turned off for the picture. A finger there
        /// does nothing on the PC then, the page says so under Touch, and the
        /// pad still plays.</summary>
        [Fact]
        public void TouchOff_LeavesThePadAlone()
        {
            var page = Playing(new Page(width: 800, height: 450), "d1", input: true).Pick("touch", "off");
            Assert.Equal("""[{"type":"view","view":{"touch":"off"}}]""", page.Json("sockets[0].sent.splice(0)"));
            Assert.Equal("A finger on the picture does nothing on the PC. Two fingers zoom it.", page.Text("nodes.touchNote.textContent"));
            page.Finger("touchstart", (1, 400, 180)).Finger("touchend", (1, 400, 180));
            Assert.Equal(("[]", ""), (page.Said(), page.Note));
            Assert.Equal(1, page.Touch(A, "touchstart").Number("sockets[1].sent[sockets[1].sent.length - 1].value"));
        }

        /// <summary>The picture can be a laptop's touchpad. The finger moves
        /// the pointer from where the PC says it is, and a tap clicks there.
        /// What is pressed goes up when the menu opens.</summary>
        [Fact]
        public void TheTouchpad_MovesThePointerAndClicks()
        {
            var page = Playing(new Page(width: 800, height: 450), "d1", input: true).Pick("touch", "touchpad");
            Assert.Equal("""[{"type":"view","view":{"touch":"touchpad"}}]""", page.Json("sockets[0].sent.splice(0)"));
            Assert.StartsWith("A slide moves the pointer,", page.Text("nodes.touchNote.textContent"));
            page.Finger("touchstart", (1, 400, 180)).Hear("""{"type":"pointer","shown":true,"x":1000,"y":2000}""")
                .Run("advance(180)").Finger("touchmove", (1, 418, 180)).Finger("touchend", (1, 418, 180));
            // A slow finger, 8 pixels of whose way tell that it is no tap. The picture is 800 wide.
            Assert.Equal("""[{"type":"pointer"},{"type":"mouse","x":1819,"y":2000}]""", page.Json("sockets[0].sent.splice(0)"));
            page.Finger("touchstart", (1, 400, 180)).Finger("touchend", (1, 400, 180)).Click("menuButton");
            Assert.Equal("""[{"type":"pointer"},{"type":"button","button":0,"on":true},{"type":"button","button":0,"on":false}]""", page.Json("sockets[0].sent.splice(0)"));
        }

        /// <summary>The bar has a button for the keyboard once the PC lets
        /// this device control it. Upright there is room for one button
        /// between the sticks, so the menu has it there.</summary>
        [Fact]
        public void TheKeyboard_IsOfferedWithTheRight()
        {
            Assert.True(Playing().Is("nodes.keyButton.hidden && nodes.keysOpen.hidden"));
            var page = Playing(input: true);
            Assert.False(page.Is("nodes.keyButton.hidden || nodes.keysOpen.hidden"));
            Assert.True(page.Hear("""{"type":"input","on":false}""").Is("nodes.keyButton.hidden"));

            page = Playing(new Page(width: 390, height: 844), input: true);
            Assert.Equal((true, false), (page.Is("nodes.keyButton.hidden"), page.Is("nodes.keysOpen.hidden")));
            page.Click("menuButton").Click("keysOpen");
            Assert.Equal((true, false, "typing"), (page.Is("nodes.menu.hidden"), page.Is("nodes.keys.hidden"), page.Text("document.activeElement.id")));
        }

        /// <summary>The phone's keyboard comes up, and the picture has the room
        /// above the row of keys. The pad is away until the keyboard is, and
        /// the bar stands on the row.</summary>
        [Fact]
        public void WhileSomebodyTypes_ThePictureStandsAboveTheKeys()
        {
            var page = Playing(new Page(width: 390, height: 844), "d1", input: true);
            double before = page.Number("nodes.stage.clientHeight");
            page.Touch(A, "touchstart").Click("menuButton").Click("keysOpen").Run("viewport.height = 508; fire(viewport, 'resize', {}, true)");
            Assert.Equal((461, true, new Rect(131, 417, 128, 44)), (page.Number("nodes.stage.clientHeight"), page.Is("document.body.classList.contains('typing')"), page.Bar));
            // The pad under the keys lets go, and stays a controller.
            Assert.Equal((0, 0), (page.Number("sockets[1].sent[sockets[1].sent.length - 1].value"), page.Number("sockets[1].closeCalls")));
            page.Run("sockets[0].sent = []; nodes.typing.value += 'hi'; fire(nodes.typing, 'input', { inputType: 'insertText' })");
            Assert.Equal("""[{"type":"text","text":"hi"}]""", page.Json("sockets[0].sent"));

            // The button closes it, as the phone's own does.
            page.Click("keyButton");
            Assert.Equal((before, false, true), (page.Number("nodes.stage.clientHeight"), page.Is("document.body.classList.contains('typing')"), page.Is("nodes.keys.hidden")));
            page.Click("menuButton").Click("keysOpen").Hear("""{"type":"held","on":true}""");
            Assert.True(page.Is("nodes.keys.hidden && document.activeElement === document.body"));
        }

        /// <summary>A computer that the PC lets watch and control it, or watch
        /// alone. Its mouse can be locked. The sound plays, unless it is to
        /// wait for a click.</summary>
        private static Page AComputer(bool input = true, int width = 800, bool quiet = false) => Playing(new Page(width: width, height: 450,
            before: "navigator.maxTouchPoints = 0; navigator.platform = 'Win32'"), input: input).Run(quiet ? "" : "fire(document, 'click')").Run("""
            document.hasFocus = function () { return true; };
            document.exitPointerLock = function () { lock(null); };
            nodes.stage.requestPointerLock = function () { lock(this); };
            function lock(on) { document.pointerLockElement = on; fire(document, "pointerlockchange"); }
            function mouse(name, x, y, buttons) {
                fire(nodes.picture, name, { pointerType: "mouse", pointerId: 1, clientX: x, clientY: y, button: name === "pointermove" ? -1 : buttons === 2 ? 2 : 0, buttons: buttons, movementX: 0, movementY: 0 });
            }
            function full(on) { document.fullscreenElement = on ? document.body : null; fire(document, "fullscreenchange"); }
            function key(name, code, more) {
                var values = { code: code, key: code, keyCode: 65, repeat: false, getModifierState: function () { return false; } };
                for (var k in more || {}) values[k] = more[k];
                return fire(document.activeElement, name, values);
            }
            function keysSaid() { return sockets[0].sent.splice(0).map(function (m) { return m.type === "key" ? (m.on ? "+" : "-") + m.code : m.type; }).join(" "); }
            """);

        /// <summary>A computer's mouse points and clicks on the PC. Whatever
        /// comes over the picture, and a right that is taken, lets go of the
        /// button there.</summary>
        [Fact]
        public void AMouse_PointsAndClicksOnThePc()
        {
            var page = AComputer().Run("mouse('pointermove', 799, 449, 0)").Hear("""{"type":"pointer","shown":true}""");
            Assert.Equal("""[{"type":"pointer"},{"type":"mouse","x":65535,"y":65535}]""", page.Json("sockets[0].sent.splice(0)"));
            page.Run("mouse('pointerdown', 0, 0, 1); mouse('pointerup', 0, 0, 0)");
            Assert.Equal("""[{"type":"mouse","x":0,"y":0},{"type":"button","button":0,"on":true},{"type":"button","button":0,"on":false}]""", page.Json("sockets[0].sent.splice(0)"));

            foreach (string end in new[] { "fire(nodes.menuButton, 'click')", "fire(window, 'blur', {}, true)", "hide(true)",
                         "emit(0, 'message', { type: 'held', on: true })", "emit(0, 'message', { type: 'input', on: false })" })
            {
                page = AComputer().Run("mouse('pointerdown', 0, 0, 1); sockets[0].sent = []; " + end + "; advance(1000)");
                Assert.Equal((end, "letGo", 0), (end, page.Text("sockets[0].sent[0].type"), page.Number("sockets[0].sent.filter(function (m) { return m.type === 'hold'; }).length")));
            }
        }

        /// <summary>On a far way a mouse in a game and its wheel say how far they
        /// went since the last word, and nothing of it is lost. A click takes that
        /// along.</summary>
        [Fact]
        public void OnAFarWay_TheWayOfTheMouseAddsUp()
        {
            var page = AComputer().Run("mouse('pointermove', 9, 9, 0)").Hear("""{"type":"pointer","shown":false}""")
                .Run("advance(200); mouse('pointerdown', 9, 9, 1); mouse('pointerup', 9, 9, 0); fire(nodes.picture, 'click'); trip = 600").Second(60, 60);
            page.Run("sockets[0].sent = []; function by(x, y) { fire(nodes.picture, 'pointerrawupdate', { pointerType: 'mouse', clientX: 9, clientY: 9, buttons: 0, movementX: x, movementY: y }); advance(5); }");
            page.Run("by(3, 1); by(4, -2); by(5, 0); by(6, 7); advance(60)");
            Assert.Equal("""[{"type":"mouse","dx":3,"dy":1},{"type":"mouse","dx":15,"dy":5}]""", page.Json("sockets[0].sent.splice(0)"));
            page.Run("by(1, 1); by(2, 2); by(3, 3); mouse('pointerdown', 9, 9, 1)");
            Assert.Equal("""[{"type":"mouse","dx":1,"dy":1},{"type":"mouse","dx":5,"dy":5},{"type":"button","button":0,"on":true}]""", page.Json("sockets[0].sent.splice(0)"));
        }

        /// <summary>A game hides the PC's pointer, and a click locks the mouse
        /// here. The page says once how to get it back. The game gets the Esc
        /// that the browser keeps.</summary>
        [Fact]
        public void AMouseInAGame_IsLocked()
        {
            const string Hidden = """{"type":"pointer","shown":false}""", Click = "advance(200); mouse('pointerdown', 9, 9, 1); mouse('pointerup', 9, 9, 0); fire(nodes.picture, 'click')";
            var page = AComputer().Run("mouse('pointermove', 9, 9, 0)").Hear(Hidden).Run(Click);
            Assert.Equal((true, "The mouse is in the game. Esc frees it, and the game gets that Esc too."), (page.Is("document.pointerLockElement === nodes.stage"), page.Note));
            page.Run("sockets[0].sent = []; lock(null); advance(200)");
            Assert.Equal(("", """[{"type":"key","code":"Escape","on":true},{"type":"key","code":"Escape","on":false}]"""), (page.Note, page.Json("sockets[0].sent")));
            page.Run("advance(2000); " + Click);
            Assert.Equal((true, ""), (page.Is("document.pointerLockElement === nodes.stage"), page.Note));
            Assert.False(page.Click("menuButton").Is("document.pointerLockElement === nodes.stage"));

            page = AComputer().Run("full(true); mouse('pointermove', 9, 9, 0)").Hear(Hidden).Run(Click);
            Assert.Equal("The mouse is in the game. Hold Esc to free it.", page.Note);
        }

        /// <summary>A click without the right says why nothing happens, once,
        /// and the menu says what the mouse and the keys do with it.</summary>
        [Fact]
        public void AClickWithoutTheRight_SaysWhy()
        {
            const string Why = "To use the mouse and the keyboard here, turn on Control This PC on PadForge’s Remote Play page on STUDY.";
            const string Click = "mouse('pointerdown', 9, 9, 1); mouse('pointerup', 9, 9, 0); fire(nodes.picture, 'click')";
            var page = AComputer(input: false, quiet: true).Run(Click);
            Assert.Equal(("", false), (page.Note, page.Is("nodes.picture.muted")));      // This one was for the sound.
            page.Run(Click);
            Assert.Equal(("[]", Why, Why), (page.Said(), page.Note, page.Text("nodes.touchNote.textContent")));
            Assert.Equal("", page.Run("advance(8000); fire(nodes.picture, 'click')").Note);

            page = AComputer().Run("fire(nodes.picture, 'click')");
            Assert.Equal(("", "Mouse and Keyboard", true), (page.Note, page.Text("nodes.touchName.textContent"), page.Is("nodes.touch.hidden")));
            Assert.Equal("They work on STUDY while the picture plays. Ctrl+Alt+Shift+Z opens this menu.", page.Text("nodes.touchNote.textContent"));
        }

        /// <summary>A computer's keyboard plays on the PC while the picture
        /// does, and works the page's menu while that is open. After Esc has
        /// closed the menu the keys are the game's again.</summary>
        [Fact]
        public void AComputersKeys_GoToThePc()
        {
            var page = AComputer();
            Assert.Equal("+KeyW -KeyW", page.Run("key('keydown', 'KeyW'); key('keyup', 'KeyW')").Text("keysSaid()"));
            Assert.Equal("+KeyW -KeyW", page.Run("key('keydown', 'KeyW')").Click("menuButton").Run("key('keyup', 'KeyW')").Text("keysSaid()"));
            Assert.Equal("", page.Run("key('keydown', 'Escape'); key('keyup', 'Escape')").Text("keysSaid()"));
            Assert.Equal((true, "menuButton"), (page.Is("nodes.menu.hidden"), page.Text("document.activeElement.id")));
            Assert.Equal("+Space -Space", page.Run("key('keydown', 'Space'); fire(window, 'blur', {}, true)").Text("keysSaid()"));
            Assert.True(page.Is("nodes.menu.hidden && document.activeElement === document.body"));
        }

        /// <summary>The PC lets go of everything after a second without a
        /// word, as when the network stands still, and says so. The row shows
        /// no key as held then, and keys, buttons and fingers that are still
        /// down here count for nothing.</summary>
        [Fact]
        public void WhenThePcHasLetGo_NothingCountsAsHeld()
        {
            const string Released = """{"type":"released"}""";
            var page = Playing(new Page(width: 390, height: 844), "d1", input: true).Click("menuButton").Click("keysOpen")
                .Run("var ctrl = nodes.keys.children[1].children[1]; fire(ctrl, 'click'); fire(ctrl, 'click')");
            Assert.Equal(("Ctrl", "true"), (page.Text("ctrl.textContent"), page.Text("ctrl.attributes['aria-pressed']")));
            page.Hear(Released).Run("sockets[0].sent = []; nodes.typing.value += 'c'; fire(nodes.typing, 'input', { inputType: 'insertText' }); advance(1000)");
            Assert.Equal(("false", """["text"]"""), (page.Text("ctrl.attributes['aria-pressed']"), page.Said()));

            page = AComputer().Run("key('keydown', 'KeyW'); mouse('pointerdown', 9, 9, 1)").Hear(Released).Run("sockets[0].sent = []");
            Assert.Equal("[]", page.Run("advance(1000); key('keydown', 'KeyW', { repeat: true }); key('keyup', 'KeyW')").Said());
            page = Playing(new Page(width: 800, height: 450), input: true).Finger("touchstart", (1, 400, 180)).Hear(Released).Run("sockets[0].sent = []");
            Assert.Equal("[]", page.Finger("touchmove", (1, 480, 180)).Run("advance(1000)").Finger("touchend", (1, 480, 180)).Said());
        }

        /// <summary>The keys are the PC's, so the page's menu has a chord of
        /// its own. What was down on the PC goes up.</summary>
        [Fact]
        public void TheChord_OpensTheMenu()
        {
            var page = AComputer().Run("""
                key('keydown', 'ControlRight', { ctrlKey: true });
                key('keydown', 'AltLeft', { ctrlKey: true, altKey: true });
                key('keydown', 'ShiftLeft', { ctrlKey: true, altKey: true, shiftKey: true });
                key('keydown', 'KeyZ', { ctrlKey: true, altKey: true, shiftKey: true, keyCode: 90 });
                """);
            Assert.Equal((false, "playButton"), (page.Is("nodes.menu.hidden"), page.Text("document.activeElement.id")));
            Assert.Equal("+ControlRight +AltLeft +ShiftLeft -ShiftLeft -AltLeft -ControlRight", page.Text("keysSaid()"));
        }

        /// <summary>A computer has a mouse and keys, and they need the picture
        /// free. So its page starts without a pad, and is no controller on the
        /// PC until the pad is shown or a controller is attached.</summary>
        [Fact]
        public void AComputersPage_StartsWithoutAPad()
        {
            var page = Allow(new Page(before: "navigator.maxTouchPoints = 0"), "d1");
            Assert.Equal((1, true, "Show Pad"), (page.Number("sockets.length"), page.Is("nodes.pad.classList.contains('away')"), page.Text("nodes.padAway.textContent")));
            page.Click("padButton");
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[1].url"));
            Assert.Equal((false, 0), (page.Is("nodes.pad.classList.contains('away')"), page.Number("sockets[1].closeCalls")));
            page.Run("emit(1, 'open')").Click("padButton");
            Assert.Equal((true, 1), (page.Is("nodes.pad.classList.contains('away')"), page.Number("sockets[1].closeCalls")));
            page.Run(Attach);
            Assert.EndsWith("/play/pad?id=d1", page.Text("sockets[2].url"));
            // The controller plays, and brings no pad onto the picture.
            Assert.True(page.Is("nodes.pad.classList.contains('away')"));

            // To pick no pad opens no line, and to pick one shows it.
            string PickPad(string value) => $"nodes.padPick.value = '{value}'; fire(nodes.padPick, 'change')";
            page = Allow(new Page(before: "navigator.maxTouchPoints = 0"), "d1").Run(PickPad("none"));
            Assert.Equal(1, page.Number("sockets.length"));
            page.Run(PickPad("standard"));
            Assert.Equal((2, 0, false), (page.Number("sockets.length"), page.Number("sockets[1].closeCalls"), page.Is("nodes.pad.classList.contains('away')")));
        }

        /// <summary>In full screen the picture has the whole of a screen of
        /// its own shape, and the bar would lie on the scroll bar of a window
        /// there. So it is gone while the mouse is the PC's. It is there for a
        /// device that only watches, for one with fingers, beside a narrower
        /// picture, and while the menu's chord is not to be had.</summary>
        [Fact]
        public void InFullScreen_TheBarLeavesThePictureToTheMouse()
        {
            bool Bar(Page page) => !page.Is("nodes.bar.hidden");
            var page = AComputer();
            Assert.True(Bar(page));
            Assert.False(Bar(page.Run("full(true)")));
            Assert.True(Bar(page.Hear("""{"type":"held","on":true}""")));
            Assert.False(Bar(page.Hear("""{"type":"held","on":false}""")));
            Assert.True(Bar(page.Hear("""{"type":"input","on":false}""")));
            Assert.False(Bar(page.Hear("""{"type":"input","on":true}""")));
            Assert.True(Bar(page.Click("padButton")));
            Assert.False(Bar(page.Click("padButton")));
            Assert.True(Bar(page.Run("full(false)")));
            Assert.False(Bar(page.Click("menuButton")));

            Assert.True(Bar(AComputer(input: false).Run("full(true)")));
            Assert.True(Bar(AComputer(width: 1000).Run("full(true)")));
            Assert.True(Bar(Playing(new Page(width: 800, height: 450), input: true).Click("padButton").Run("document.fullscreenElement = document.body; fire(document, 'fullscreenchange')")));
        }

        /// <summary>The menu's button for full screen, which the web
        /// controller's pages have too, says what a tap does. The browser can
        /// leave full screen by itself, and the button says so then.</summary>
        [Fact]
        public void TheFullscreenButton_SaysWhatATapDoes()
        {
            var page = new PageScript().Run("""
                function full(on) { document.fullscreenElement = on ? document.body : null; fire(document, "fullscreenchange"); }
                document.documentElement = document.body;
                document.fullscreenEnabled = true;
                document.getElementById = function () { return document.body; };
                document.body.requestFullscreen = function () { full(true); };
                document.exitFullscreen = function () { full(false); };
                """).Run(Web("js", "fullscreen.js"));
            string Says(string then) => page.Run(then).Text("document.body.children[0].textContent");
            const string Tap = "fire(document.body.children[0], 'click')";
            Assert.Equal(("Fullscreen", "Exit Fullscreen", "Fullscreen"), (Says(""), Says(Tap), Says(Tap)));
            Assert.Equal(("Exit Fullscreen", "Fullscreen"), (Says("full(true)"), Says("full(false)")));
        }

        /// <summary>A thumb that misses a control does not click on the PC. A
        /// finger beside the pad counts for nothing within 48 pixels of a
        /// control, while a control is held, and for 0.7 seconds after the last
        /// one was let go.</summary>
        [Fact]
        public void AThumbBesideAControl_DoesNotTouchThePc()
        {
            var page = Playing(new Page(width: 800, height: 450), "d1", input: true);
            var stick = page.Rects()[RightStick];
            bool Counts(double x, double y)
            {
                string said = page.Finger("touchstart", (2, x, y)).Finger("touchend", (2, x, y)).Said();
                Assert.Matches(@"^\[(\[0,\d+,\d+\],\[2,\d+,\d+\])?\]$", said);
                return said != "[]";
            }
            Assert.Equal((false, true), (Counts(stick.X - 47, 280), Counts(stick.X - 49, 280)));
            page.Touch(A, "touchstart");
            Assert.False(Counts(400, 180));
            page.Touch(A, "touchend");
            Assert.False(Counts(400, 180));
            page.Run("advance(699)");
            Assert.False(Counts(400, 180));
            page.Run("advance(1)");
            Assert.True(Counts(400, 180));
        }

        /// <summary>What takes the picture from under a finger lets it go on the
        /// PC. The finger counts again only from its next touch.</summary>
        [Theory]
        [InlineData("hide(true)", "[\"letGo\",\"rest\"]")]
        [InlineData("fire(window, 'blur')", "[\"letGo\"]")]
        [InlineData("fire(nodes.menuButton, 'click')", "[\"letGo\"]")]
        [InlineData("emit(0, 'message', { type: 'held', on: true })", "[\"letGo\"]")]
        [InlineData("fire(nodes.touch.children[1], 'click')", "[\"view\",\"letGo\"]")]
        [InlineData("emit(0, 'message', { type: 'ended', why: 'stopped' })", "[]")]
        [InlineData("emit(0, 'close')", "[]")]
        public void AFingerThatLosesThePicture_IsLetGo(string how, string said)
        {
            var page = Playing(new Page(width: 800, height: 450), input: true).Finger("touchstart", (1, 400, 180));
            page.Run("sockets[0].sent = []").Run(how);
            Assert.Equal(said, page.Said());
            page.Finger("touchmove", (1, 480, 180)).Run("advance(400)").Finger("touchend", (1, 480, 180));
            Assert.Equal("[]", page.Said());
        }

        /// <summary>The bar's button puts the drawn pad away and brings it
        /// back, as does the menu's. The pad lets go of what it holds and stays
        /// connected. Without it the picture has the whole of a screen held
        /// upright, and touches count where its controls were.</summary>
        [Fact]
        public void ThePad_CanBePutAway()
        {
            var page = Playing(new Page(width: 390, height: 844), "d1", input: true);
            double stage = page.Number("nodes.stage.clientHeight");
            var a = page.Rects()[A];
            Assert.Equal((true, "Hide Pad"), (page.Is("nodes.padButton.hidden"), page.Text("nodes.padAway.textContent")));

            page.Touch(A, "touchstart").Click("menuButton").Click("padAway");
            Assert.Equal((0, 0), (page.Number("sockets[1].sent[sockets[1].sent.length - 1].value"), page.Number("sockets[1].closeCalls")));
            Assert.Equal((true, true, 844, "Show Pad", "false"), (page.Is("nodes.menu.hidden"), page.Is("nodes.pad.classList.contains('away')"),
                page.Number("nodes.stage.clientHeight"), page.Text("nodes.padAway.textContent"), page.Text("nodes.padButton.attributes['aria-pressed']")));
            page.Touch(A, "touchend").Said();
            page.Pick("fit", "fill").Said();
            Assert.StartsWith("[[0,", page.Finger("touchstart", (1, a.X, a.Y)).Finger("touchend", (1, a.X, a.Y)).Said());

            page.Click("padButton");
            Assert.Equal((false, stage), (page.Is("nodes.pad.classList.contains('away')"), page.Number("nodes.stage.clientHeight")));
            Assert.Equal("[]", page.Finger("touchstart", (1, a.X, a.Y)).Said());
        }

        /// <summary>While a controller attached to the phone plays, the whole
        /// picture is there to touch. The pad stays away then, until its button
        /// is pressed. Where touches do not count, one brings the pad
        /// back.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WithAController_ATouchIsForThePicture(bool input)
        {
            var page = Playing(new Page(width: 800, height: 450), "d1", input).Run(Attach);
            var stick = page.Rects()[RightStick];
            page.Run("gp.buttons[1] = { pressed: true, value: 1 }; frame(); fire(document, 'click'); sockets[0].sent = []");
            Assert.True(page.Is("nodes.pad.classList.contains('aside')"));
            page.Finger("touchstart", (1, stick.X, stick.Y)).Finger("touchend", (1, stick.X, stick.Y));
            Assert.Equal((input, input), (page.Said() != "[]", page.Is("nodes.pad.classList.contains('aside')")));
            if (input) Assert.False(page.Click("padButton").Is("nodes.pad.classList.contains('aside')"));
        }

        // ─────────────────────────────────────────────
        //  What is drawn
        // ─────────────────────────────────────────────

        // The standard pad's controls, in the order the page draws them.
        private const int LT = 0, LB = 1, DPad = 2, Back = 5, Guide = 6, Start = 7, RB = 8, RT = 9, Y = 10, A = 13, RightStick = 14;

        /// <summary>The standard pad on phones and tablets held both ways. It
        /// is whole and no control meets another, each hand's controls are at
        /// its own side, and the middle of a sideways picture stays free. On a
        /// tablet the controls keep a thumb's size.</summary>
        [Theory]
        [InlineData(844, 390)]
        [InlineData(932, 430)]
        [InlineData(740, 360)]
        [InlineData(667, 375)]
        [InlineData(568, 320)]
        [InlineData(1180, 820)]
        [InlineData(1024, 768)]
        [InlineData(1366, 1024)]
        [InlineData(390, 844)]
        [InlineData(360, 640)]
        [InlineData(320, 568)]
        [InlineData(820, 1180)]
        [InlineData(1024, 1366)]
        public void TheStandardPad_FitsTheScreen(int width, int height)
        {
            var page = new Page(width: width, height: height).Load();
            var at = page.Rects();
            Assert.Equal(16, at.Length);
            bool sideways = width > height;
            for (int i = 0; i < at.Length; i++)
            {
                var r = at[i];
                Assert.True(r.X >= -0.02 && r.Y >= -0.02 && r.Right <= width + 0.02 && r.Bottom <= height + 0.02, $"control {i} leaves the screen: {r}");
                for (int j = i + 1; j < at.Length; j++) Assert.False(r.Touches(at[j]), $"controls {i} and {j} meet: {r} and {at[j]}");
                if (i < Back) Assert.True(r.Right <= width / 2.0, $"control {i} is for the left hand: {r}");
                if (i > Start) Assert.True(r.X >= width / 2.0, $"control {i} is for the right hand: {r}");
                if (sideways) Assert.False(r.Meets(new Rect(width * 0.33, height * 0.2, width * 0.34, height * 0.65)), $"control {i} covers the middle: {r}");
            }
            double unit = Math.Min(Math.Min(width, height) / 100.0, 4.6);
            Assert.Equal(unit * (sideways ? 13.5 : 13), at[A].Width, 2);
            Assert.All(new[] { at[A], at[RightStick] }, r => Assert.Equal(r.Width, r.Height, 6));
            // Guide is for no thumb: at the top, over the picture's edge, on a
            // sideways screen however tall it is.
            if (sideways) Assert.Equal(3 * unit, at[Guide].Y, 2);
            // An upright picture has all the room above the pad, and the note
            // stands on it and not on the sticks.
            double high = Math.Max(width * 9 / 16.0, at.Min(r => r.Y) - 8);
            Assert.Equal(sideways ? "100%" : high + "px", page.Text("nodes.stage.style.height"));
            Assert.Equal((!sideways, sideways ? "" : high - 8 + "px"), (page.Is("nodes.note.classList.contains('above')"), page.Text("nodes.note.style.top")));
            // The bar is at the bottom's middle. Upright it has the menu's button alone.
            int wide = sideways ? 128 : 64;
            Assert.Equal((new Rect((width - wide) / 2.0, height - 44, wide, 44), sideways), (page.Bar, page.Is("!nodes.padButton.hidden")));
            Assert.All(at, r => Assert.False(r.Touches(page.Bar)));
            // So it is with the keyboard's button between the two.
            page = Allow(new Page(width: width, height: height), input: true);
            Assert.Equal(sideways ? 192 : 64, page.Bar.Width);
            Assert.All(page.Rects(), r => Assert.False(r.Touches(page.Bar)));
        }

        /// <summary>A built pad may have a control where the bar is. The bar
        /// goes to the nearest free place then.</summary>
        [Fact]
        public void TheBar_KeepsClearOfABuiltPad()
        {
            var page = Allowed("d1");
            page.Hear("""
                {"type":"choices","pads":[{"id":"abc","name":"Racing","aspect":2.1641,"widgets":[
                  {"kind":"button","code":0,"x":0.43,"y":0.8,"w":0.07,"h":0.15},{"kind":"button","code":1,"x":0.51,"y":0.8,"w":0.07,"h":0.15}]},
                  {"id":"def","name":"Both","aspect":2.1641,"widgets":[
                  {"kind":"button","code":0,"x":0.43,"y":0.8,"w":0.14,"h":0.2},{"kind":"button","code":1,"x":0.43,"y":0,"w":0.14,"h":0.2}]}]}
                """);
            Assert.Equal("""[["standard","Standard"],["custom:abc","Racing"],["custom:def","Both"],["none","None"]]""",
                page.Json("nodes.padPick.children.map(function (o) { return [o.value, o.textContent]; })"));
            Rect Bar(string pad)
            {
                page.Run($"nodes.padPick.value = 'custom:{pad}'; fire(nodes.padPick, 'change')");
                Assert.Equal(2, page.Rects().Length);
                Assert.All(page.Rects(), r => Assert.False(r.Meets(page.Bar)));
                return page.Bar;
            }
            // Beside both controls at the bottom, then above one that takes
            // the top's middle too: along the bottom, just clear of it.
            var beside = Bar("def");
            Assert.Equal(346, beside.Y);
            Assert.InRange(Math.Abs(beside.X + 64 - 422), 123, 131);
            Assert.Equal(new Rect(358, 0, 128, 44), Bar("abc"));
            // A tapped control still answers there.
            page.Touch(1, "touchstart");
            Assert.Equal(1, page.Number("sockets[1].sent[sockets[1].sent.length - 1].code"));
            page.Run("nodes.padPick.value = 'none'; fire(nodes.padPick, 'change')");
            Assert.Equal((0, true, true), (page.Rects().Length, page.Is("nodes.opacityRow.hidden"), page.Is("nodes.padButton.hidden && nodes.padRow.hidden")));
            // The pad that went let go of what was held on it.
            Assert.Equal("""[1,0]""", page.Json("[1, 1].map(function (_, i) { return sockets[1].sent.filter(function (m) { return m.code === 1; })[i].value; })"));
        }

        /// <summary>Without the pad the bar keeps off the middle of the
        /// picture's lower edge, where the PC has its Start button. It is under
        /// the picture where there is room, else beside it, else at the right
        /// edge's middle.</summary>
        [Theory]
        [InlineData(390, 844, "whole", 131, 800, false)]
        [InlineData(1180, 820, "whole", 526, 776, false)]
        [InlineData(844, 390, "whole", 774.33, 282, true)]
        [InlineData(844, 390, "fill", 780, 151, true)]
        [InlineData(800, 450, "whole", 736, 181, true)]
        [InlineData(390, 844, "fill", 326, 378, true)]
        public void TheBar_WithoutThePad(int width, int height, string shown, double x, double y, bool column)
        {
            var page = Playing(new Page(width: width, height: height)).Pick("fit", shown).Click("menuButton").Click("padAway");
            Assert.Equal((x, y, column ? 64 : 128, column ? 88 : 44), (Math.Round(page.Bar.X, 2), Math.Round(page.Bar.Y, 2), page.Bar.Width, page.Bar.Height));
        }

        /// <summary>An iPhone held sideways keeps 47 pixels free at both
        /// sides, because its notch is at one of them, and 21 at the bottom. The
        /// bar has none of that. From the Home Screen the rest beside the
        /// picture is too narrow for it, and in a tab it is not.</summary>
        [Theory]
        [InlineData(390, 733, 118.5)]
        [InlineData(340, 728.61, 188)]
        public void TheBar_KeepsOffANotch(int height, double x, double y)
        {
            var page = Playing(new Page(width: 844, height: height, before: $"nodes.pad.at = {{ left: 47, top: 0, width: 750, height: {height - 21} }}"), input: true).Click("padButton");
            Assert.Equal((x, y, 64, 132), (Math.Round(page.Bar.X, 2), Math.Round(page.Bar.Y, 2), page.Bar.Width, page.Bar.Height));
        }

        /// <summary>A built pad the PC no longer has is the standard one. The
        /// page draws the pad it last had before the PC has spoken.</summary>
        [Fact]
        public void ABuiltPadThatIsGone_IsTheStandardOne()
        {
            var page = new Page(kept: """{"view":{"pad":"custom:abc"},"built":{"id":"abc","name":"Racing","aspect":2,"widgets":[{"kind":"button","code":0,"x":0.1,"y":0.1,"w":0.1,"h":0.2}]}}""").Load();
            Assert.Single(page.Rects());
            Assert.Equal("custom:abc", page.Text("nodes.padPick.value"));
            page.Run("emit(0, 'open')").Hear("""{"type":"choices","pads":[]}""");
            Assert.Equal((16, "standard"), (page.Rects().Length, page.Text("nodes.padPick.value")));
        }

        /// <summary>The standard pad's triggers are pulled all the way by a tap
        /// on their upper part, and partway at their lower edge.</summary>
        [Fact]
        public void ATriggersTap_IsAFullPull()
        {
            var page = Allowed("d1");
            int Pull(double down)
            {
                page.Touch(RT, "touchstart", 0.5, down);
                int value = (int)page.Number("sockets[1].sent[sockets[1].sent.length - 1].value");
                page.Touch(RT, "touchend", 0.5, down);
                Assert.Equal((5, 0), (page.Number("sockets[1].sent[sockets[1].sent.length - 1].code"), page.Number("sockets[1].sent[sockets[1].sent.length - 1].value")));
                return value;
            }
            Assert.Equal((65535, 65535), (Pull(0.1), Pull(0.55)));
            Assert.InRange(Pull(0.8), 32700, 32800);
            Assert.InRange(Pull(0.99), 1, 2000);
        }

        /// <summary>On a far way a stick says its two axes together 30 to 60 times
        /// a second. That it leaves the middle or gets back there is said at once,
        /// and so is a trigger's tap, however short it is.</summary>
        [Fact]
        public void OnAFarWay_AStickSaysLess()
        {
            const string Sent = "sockets[1].sent.splice(0).map(function (m) { return m.code + ':' + Math.round(m.value / 655.35); }).join(' ')";
            var page = Playing(pad: "d1").Run("trip = 600; emit(1, 'message', { type: 'ping', n: 1, l: 0, r: 0 })").Second(60, 60).Run("sockets[1].sent = []");
            page.Touch(RightStick, "touchstart", 0.6, 0.4);
            Assert.Equal("3:60 4:40", page.Text(Sent));
            page.Touch(RightStick, "touchmove", 0.7, 0.4).Run("advance(10)").Touch(RightStick, "touchmove", 0.7, 0.3).Run("advance(10)").Touch(RightStick, "touchmove", 0.7, 0.2);
            Assert.Equal("", page.Text(Sent));
            page.Run("advance(14)");
            Assert.Equal("3:70 4:20", page.Text(Sent));
            page.Touch(RightStick, "touchmove", 0.8, 0.5).Touch(RightStick, "touchend", 0.8, 0.5);
            Assert.Equal("3:80 4:50 3:50 4:50", page.Text(Sent));
            page.Touch(RT, "touchstart", 0.5, 0.1).Touch(RT, "touchend", 0.5, 0.1).Run("advance(100)");
            Assert.Equal("5:100 5:0", page.Text(Sent));

            // The picture is over and the pad plays on. Nothing measures the way then, and the phone may be at home.
            page.Click("playButton").Touch(RightStick, "touchstart", 0.6, 0.4).Touch(RightStick, "touchmove", 0.7, 0.4).Touch(RightStick, "touchmove", 0.8, 0.4);
            Assert.Equal(("idle", "3:60 4:40 3:70 4:40 3:80 4:40"), (page.Card.State, page.Text(Sent)));
        }

        /// <summary>A thumb on the D-pad moves all the time and says its direction
        /// once, and so does a button that gets a second finger. Nothing of it stands
        /// before the stick's next place on a far way, or pushes that out early. After
        /// a lapse, and on a new line, the PC hears all that is held.</summary>
        [Fact]
        public void WhatIsHeld_IsSaidOnce()
        {
            const string Sent = "sockets[sockets.length - 1].sent.splice(0).filter(function (m) { return m.type === 'input'; })"
                + ".map(function (m) { return m.kind + m.code + ':' + (m.kind === 'axis' ? Math.round(m.value / 655.35) : m.value); }).join(' ')";
            var page = Playing(pad: "d1").Run("trip = 600; emit(1, 'message', { type: 'ping', n: 1, l: 0, r: 0 })").Second(60, 60).Run("sockets[1].sent = []");
            page.Run("function other(control, kind, x, y) { var c = nodes.pad.children[control], r = box(c); touch(c, kind, [[2, r.left + r.width * x, r.top + r.height * y]]); }");
            page.Touch(DPad, "touchstart", 0.5, 0.1);
            Assert.Equal("pov0:0", page.Text(Sent));
            page.Run($"other({RightStick}, 'touchstart', 0.6, 0.4); advance(40)");
            Assert.Equal("axis3:60 axis4:40", page.Text(Sent));
            page.Run($"other({RightStick}, 'touchmove', 0.7, 0.4); advance(40)");
            Assert.Equal("axis3:70 axis4:40", page.Text(Sent));

            page.Run($"other({RightStick}, 'touchmove', 0.8, 0.4)").Touch(DPad, "touchmove", 0.52, 0.1).Touch(DPad, "touchmove", 0.5, 0.12).Touch(DPad, "touchmove", 0.48, 0.1);
            Assert.Equal("", page.Text(Sent));
            page.Run("advance(40)");
            Assert.Equal("axis3:80 axis4:40", page.Text(Sent));
            page.Touch(DPad, "touchmove", 0.9, 0.5).Touch(DPad, "touchmove", 0.9, 0.52);
            Assert.Equal("pov0:9000", page.Text(Sent));
            page.Run("emit(1, 'message', { type: 'resync' })");
            Assert.Equal("pov0:9000 axis3:80 axis4:40", page.Text(Sent));
            page.Run("emit(1, 'close'); advance(500); emit(2, 'open')");
            Assert.Equal("pov0:9000 axis3:80 axis4:40", page.Text(Sent));
            page.Touch(DPad, "touchend").Run($"other({RightStick}, 'touchend', 0.8, 0.4)");
            Assert.Equal("pov0:-1 axis3:50 axis4:50", page.Text(Sent));

            page.Touch(A, "touchstart").Run($"other({A}, 'touchstart', 0.4, 0.4)");
            Assert.Equal("button0:1", page.Text(Sent));
            page.Touch(A, "touchend").Touch(A, "touchstart").Touch(A, "touchend");
            Assert.Equal("button0:0 button0:1 button0:0", page.Text(Sent));
        }

        /// <summary>The standard pad's small buttons carry signs, and the
        /// others their letters.</summary>
        [Fact]
        public void TheSmallButtons_CarrySigns()
        {
            var page = new Page().Load();
            foreach (int i in new[] { Back, Guide, Start })
                Assert.Equal((true, ""), (page.Is($"/^<svg /.test(nodes.pad.children[{i}].innerHTML)"), page.Text($"nodes.pad.children[{i}].textContent")));
            Assert.Equal("A Y LB RB", string.Join(" ", new[] { A, Y, LB, RB }.Select(i => page.Text($"nodes.pad.children[{i}].textContent"))));
        }

        /// <summary>The script and the page agree on what both say: the size of
        /// the bar's buttons, and the range of each slider and the values of
        /// each choice with what PadForge keeps.</summary>
        [Fact]
        public void TheScriptAndThePageAgree()
        {
            var size = Regex.Match(Web("js", "play_client.js"), @"BAR_BUTTON = \[(\d+), (\d+)\]");
            string rule = Regex.Match(Html, @"#bar button \{(.*?)\}", RegexOptions.Singleline).Groups[1].Value;
            Assert.Contains("width: " + size.Groups[1].Value + "px;", rule);
            Assert.Contains("height: " + size.Groups[2].Value + "px;", rule);
            Assert.Contains($"id=\"pointer\" type=\"range\" min=\"{RemotePlayView.LeastPointer}\" max=\"{RemotePlayView.MostPointer}\"", Html);
            Assert.Contains($"id=\"opacity\" type=\"range\" min=\"{RemotePlayView.LeastOpacity * 100}\" max=\"{RemotePlayView.MostOpacity * 100}\"", Html);
            Assert.Equal(Enum.GetNames<RemotePlayQuality>().Select(n => n.ToLowerInvariant()).Append("custom").OrderBy(n => n), Values("quality").OrderBy(v => v));
            Assert.Equal(Enum.GetNames<RemotePlayFit>().Select(n => n.ToLowerInvariant()).OrderBy(n => n), Values("fit").OrderBy(v => v));
            Assert.Equal(Enum.GetNames<RemotePlayTouch>().Select(n => n.ToLowerInvariant()).OrderBy(n => n), Values("touch").OrderBy(v => v));
        }

        /// <summary>Safari draws a file field's own button at its full size,
        /// however small the field is made. One that nobody sees takes no click,
        /// so that the button beside it gets its own.</summary>
        [Fact]
        public void AFileFieldNobodySees_TakesNoClick()
        {
            var fields = new[] { "answer.html", "controller.html", "custom.html", "display.html", "gamepad.html", "index.html", "menus.html", "play.html", "touchpad.html" }
                .Select(file => Web(file)).SelectMany(page => Regex.Matches(page, "<input id=\"([^\"]+)\" type=\"file\"").Select(m => Regex.Match(page, "#" + m.Groups[1].Value + @" \{[^}]*\}").Value)).ToArray();
            Assert.NotEmpty(fields);
            Assert.All(fields, rule => Assert.Contains("pointer-events: none;", rule));
        }

        /// <summary>One of Windows' contrast themes makes every fill the window's
        /// color. What only a fill or a color says to be picked, on or held has the
        /// theme's own colors there, and none of the page's is left on it. So it is
        /// on each of the web controller's pages.</summary>
        [Theory]
        [InlineData("play.html", ".seg button[aria-checked=\"true\"]", "#pad .w-slider .fill")]  // how far a trigger is pulled
        [InlineData("pad_widgets.css", ".w-button.pressed", ".w-slider .fill")]
        [InlineData("padforge.css", ".pf-chip.on", ".pf-chip.on")]
        [InlineData("index.html", ".lay[aria-pressed=\"true\"]", ".lay")]
        [InlineData("answer.html", ".go:active", ".no:active")]                                  // what a finger or the mouse is on
        [InlineData("custom.html", "#toolbar button:active", "#toolbar button:active")]
        [InlineData("menus.html", ".tile.down", ".tile.on::after")]
        [InlineData("touchpad.html", ".click-button.active", ".click-button.active")]
        public void WhatIsPicked_ShowsUnderAContrastTheme(string file, string one, string other)
        {
            string style = file.EndsWith(".css") ? Web("css", file) : Web(file);
            if (file.EndsWith(".html")) style = style[style.IndexOf("<style>", StringComparison.Ordinal)..style.IndexOf("</style>", StringComparison.Ordinal)];
            // The theme's rules, which stand last in the file or end with the brace that closes them.
            string[] parts = Regex.Replace(style, @"/\*.*?\*/", "", RegexOptions.Singleline).Split("@media (forced-colors: active)");
            Assert.Equal(2, parts.Length);
            int end = Regex.Match(parts[1], @"\}\s*\}").Index;
            (string rest, string themes) = (parts[0] + parts[1][(end + 1)..], parts[1][..end]);
            Assert.DoesNotContain("var(", themes);
            var theme = Colors(themes + "}", "");
            var picked = Colors(rest, "var(").Where(c => Regex.IsMatch(c.Key, @"\[aria-(checked|pressed|selected|current)=""true""\]|\.(kept|pressed|on|down|active)\b|:active")).ToArray();
            Assert.Contains(one, picked.Select(c => c.Key));
            Assert.Empty(picked.SelectMany(c => c.Except(theme[c.Key]).Select(what => c.Key + " keeps the page's " + what)));
            Assert.Contains(other, theme.Select(c => c.Key));

            // What each part of the page is colored in, by the rules whose value has a word in it.
            static ILookup<string, string> Colors(string css, string word) => Regex.Matches(css, @"([^{};]+)\{([^{}]*)\}")
                .SelectMany(rule => rule.Groups[1].Value.Split(',').SelectMany(part => rule.Groups[2].Value.Split(';')
                    .Select(line => line.Split(':', 2)).Where(line => line.Length == 2 && line[1].Contains(word))
                    .Select(line => (Part: part.Trim(), What: Regex.Replace(line[0].Trim(), "-color$", "")))))
                .ToLookup(c => c.Part, c => c.What);
        }

        /// <summary>The ring around what the Tab key reached has the color of the
        /// theme's words there, also on a part that keeps colors of its own. No page
        /// says with such a ring what is picked, or a picked one would look the same
        /// with the focus and without it.</summary>
        [Fact]
        public void TheFocusRing_ShowsUnderAContrastTheme()
        {
            static string Theme(string style) => Regex.Match(style, @"@media \(forced-colors: active\) \{.*?\}\s*\}", RegexOptions.Singleline).Value;
            Assert.Contains(":root { --focus: CanvasText; }", Theme(Web("css", "padforge.css")));
            foreach (string page in new[] { "play.html", "index.html", "custom.html", "answer.html", "menus.html", "touchpad.html" })
            {
                Assert.Contains("href=\"/css/padforge.css\"", Web(page));
                Assert.NotEqual("", Theme(Web(page)));
                Assert.DoesNotContain("outline:", Theme(Web(page)));
            }
        }

        // ─────────────────────────────────────────────
        //  The page
        // ─────────────────────────────────────────────

        private static string[] Values(string group)
            => Regex.Matches(Regex.Match(Html, "id=\"" + group + "\".*?</div>", RegexOptions.Singleline).Value, "data-value=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();

        /// <summary>A page the user allowed on STUDY, with its pad's line up
        /// when it is given one. The page's talk is socket 0 and the pad
        /// socket 1.</summary>
        private static Page Allowed(string pad = null)
        {
            var page = Allow(new Page(), pad);
            return pad == null ? page : page.Run("emit(1, 'open')");
        }

        private static Page Allow(Page page, string pad = null, bool input = false, bool kept = true)
            => page.Load().Run("emit(0, 'open')")
                .Hear(JsonSerializer.Serialize(new { type = "allowed", input, kept, pc = "STUDY", seconds = 0, resume = "r1", pad, view = new { } }));

        /// <summary>The same with a picture on the screen.</summary>
        private static Page Playing(Page of = null, string pad = null, bool input = false, bool kept = true)
        {
            var page = Allow(of ?? new Page(), pad, input, kept);
            if (pad != null) page.Run("emit(1, 'open')");
            page.Run("advance(400); reply(0, 1); nodes.picture.frame()").Run("sockets[0].sent = []");
            Assert.Equal("playing", page.Card.State);
            return page;
        }

        private readonly record struct Rect(double X, double Y, double Width, double Height)
        {
            public double Right => X + Width;
            public double Bottom => Y + Height;
            public bool Meets(Rect o) => Math.Min(Right, o.Right) - Math.Max(X, o.X) > 0.02 && Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y) > 0.02;

            /// <summary>The same for controls as they are drawn: one as wide
            /// as it is tall is a circle.</summary>
            public bool Touches(Rect o)
            {
                bool round = Math.Abs(Width - Height) < 0.01, otherRound = Math.Abs(o.Width - o.Height) < 0.01;
                if (!round) return otherRound ? o.Touches(this) : Meets(o);
                double x = X + Width / 2, y = Y + Height / 2;
                double nearX = otherRound ? o.X + o.Width / 2 : Math.Clamp(x, o.X, o.Right), nearY = otherRound ? o.Y + o.Height / 2 : Math.Clamp(y, o.Y, o.Bottom);
                return Math.Sqrt((x - nearX) * (x - nearX) + (y - nearY) * (y - nearY)) < Width / 2 + (otherRound ? o.Width / 2 : 0) - 0.02;
            }
        }

        private sealed class Page
        {
            private readonly Jint.Engine _js;

            /// <param name="before">Runs before the page's scripts do.</param>
            public Page(string kept = null, int width = 844, int height = 390, string agent = Phone, string protocol = "https:", string before = "")
            {
                _js = new Jint.Engine(o => { o.TimeoutInterval(TimeSpan.FromSeconds(20)); o.MaxStatements(20_000_000); o.LocalTimeZone(TimeZoneInfo.Utc); });
                var elements = Regex.Matches(Html, "<[^<>]* id=\"([^\"]+)\"([^<>]*)>");
                _js.SetValue("IDS", elements.Select(m => m.Groups[1].Value).ToArray());
                _js.SetValue("HIDDEN", elements.Where(m => m.Groups[2].Value.EndsWith(" hidden")).Select(m => m.Groups[1].Value).ToArray());
                _js.SetValue("WIDTH", width).SetValue("HEIGHT", height).SetValue("AGENT", agent).SetValue("PROTOCOL", protocol);
                Run(PageScript.Browser);
                Run(Browser);
                Run(before);
                foreach (string group in new[] { "quality", "fit", "touch" })
                    foreach (string value in Values(group))
                        Run($"choice('{group}', '{value}')");
                if (kept != null) Run("localStorage.setItem('padforge_play', " + JsonSerializer.Serialize(kept) + ")");
                foreach (string script in Regex.Matches(Html, "<script src=\"/js/([^\"]+)\"></script>").Select(m => m.Groups[1].Value).Where(s => s != "fullscreen.js"))
                    _js.Execute(Web("js", script), script);
            }

            public Page Load() => Run("fire(document, 'DOMContentLoaded')");
            public Page Run(string script) { _js.Execute(script); return this; }
            public Page Hear(string message) => Run("emit(0, 'message', " + message + ")");
            public Page Click(string id) => Run($"if (nodes.{id}.disabled) throw new Error('{id} is disabled'); fire(nodes.{id}, 'click')");
            public Page Pick(string group, string value)
                => Run($"nodes.{group}.children.forEach(function (b) {{ if (b.attributes['data-value'] === '{value}') fire(b, 'click'); }})");

            /// <summary>Picks a value that one of the menu's lists
            /// offers.</summary>
            public Page Choose(string list, string value)
                => Run($"(function (list, value) {{ if (!list.children.some(function (o) {{ return o.value === value; }})) throw new Error('not in the list'); "
                    + $"list.value = value; fire(list, 'change'); }})(nodes.{list}, {JsonSerializer.Serialize(value)})");

            /// <summary>A finger on a control of the pad, at shares of its
            /// width and height.</summary>
            public Page Touch(int control, string kind, double x = 0.5, double y = 0.5)
                => Run(FormattableString.Invariant($"press(nodes.pad.children[{control}], '{kind}', {x}, {y})"));

            /// <summary>Fingers on the picture, each with its number and its
            /// place on the screen.</summary>
            public Page Finger(string kind, params (int Finger, double X, double Y)[] at)
                => Run("touch(nodes.picture, '" + kind + "', " + JsonSerializer.Serialize(at.Select(f => new[] { f.Finger, f.X, f.Y })) + ")");

            /// <summary>Seconds in which so many pictures arrived, so many came
            /// out of the browser's decoder, and so many packets had to be asked
            /// for again.</summary>
            public Page Second(int came, int shown, int lost = 0, int times = 1)
            {
                while (times-- > 0) Run($"second({came}, {shown}, {lost})");
                return this;
            }

            /// <summary>What went to the PC on the talk's line since the last
            /// look, one touch written as its phase and place.</summary>
            public string Said()
                => Json("sockets[0].sent.splice(0).map(function (m) { return m.type === 'touch' ? m.at[0].slice(1) : m.type; })");

            public string Text(string expression) => _js.Evaluate(expression).AsString();
            public double Number(string expression) => _js.Evaluate(expression).AsNumber();
            public bool Is(string expression) => _js.Evaluate(expression).AsBoolean();
            public string Json(string expression) => _js.Evaluate("JSON.stringify(" + expression + ")").AsString();
            public JsonElement Read(string expression) => JsonSerializer.Deserialize<JsonElement>(Json(expression));
            public string Checked(string group) => Text($"nodes.{group}.children.filter(function (b) {{ return b.attributes['aria-checked'] === 'true'; }})[0].attributes['data-value']");
            public string Note => Is("nodes.note.hidden") ? "" : Text("nodes.note.textContent");

            /// <summary>Where the bar is, as large as the buttons it
            /// shows.</summary>
            public Rect Bar
            {
                get
                {
                    int count = new[] { "padButton", "keyButton", "menuButton" }.Count(id => !Is($"nodes.{id}.hidden"));
                    bool column = Is("nodes.bar.classList.contains('column')");
                    return new Rect(Number("parseFloat(nodes.bar.style.left)"), Number("parseFloat(nodes.bar.style.top)"), column ? 64 : 64 * count, column ? 44 * count : 44);
                }
            }

            public Rect[] Rects() => Read("nodes.pad.children.map(box)").EnumerateArray()
                .Select(r => new Rect(r.GetProperty("left").GetDouble(), r.GetProperty("top").GetDouble(), r.GetProperty("width").GetDouble(), r.GetProperty("height").GetDouble())).ToArray();

            /// <summary>What the card on the page says.</summary>
            public (string State, string Title, string Line, string Act) Card
                => (Text("document.body.attributes['data-state']"), Text("nodes.title.textContent"), Text("nodes.line.textContent"),
                    Is("nodes.act.hidden") ? "" : Text("nodes.act.textContent"));
        }

        // What of a browser the page uses beyond PageScript's, whose clock
        // starts on Wednesday, January 14, 2026 at 17:13:20 UTC. The page has
        // been open for a while, so its own clock is far from zero.
        private const string Browser = """
            var sockets = [], gamepads = [], shakes = [], nodes = {};
            performance.now = function () { return clock; };
            Date = class extends Date {
                constructor(...at) { if (at.length) super(...at); else super(clock); }
                static now() { return clock; }
                toLocaleTimeString() { return this.toISOString().slice(11, 16); }
                toLocaleString(_, how) { return (how.weekday ? ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"][this.getUTCDay()] + " " : "") + this.toLocaleTimeString(); }
            };

            // play.html's elements, each as large as the screen but for the stage, whose top and height the page sets.
            window.at = document.body.at = { left: 0, top: 0, width: WIDTH, height: HEIGHT };
            for (var i = 0; i < IDS.length; i++) {
                nodes[IDS[i]] = (IDS[i] === "picture" ? nodes.stage : document.body).appendChild(new Node(window.at));
                nodes[IDS[i]].id = IDS[i];
            }
            for (var i = 0; i < HIDDEN.length; i++) nodes[HIDDEN[i]].hidden = true;
            Object.defineProperties(nodes.stage, {
                offsetTop: { get: function () { return parseFloat(this.style.top) || 0; } },
                clientHeight: { get: function () { return /px$/.test(this.style.height) ? parseFloat(this.style.height) : HEIGHT; } }
            });
            function choice(group, value) { nodes[group].appendChild(new Node()).setAttribute("data-value", value); }
            function box(node) { var s = node.style; return { left: parseFloat(s.left), top: parseFloat(s.top), width: parseFloat(s.width), height: parseFloat(s.height) }; }
            Node.prototype.getBoundingClientRect = function () { return box(this); };
            Node.prototype.querySelector = function (wanted) { return this.children.filter(function (c) { return c.classList.contains(wanted.slice(1)); })[0] || null; };
            Node.prototype.querySelectorAll = function () { return this.children; };
            document.getElementById = function (id) { return nodes[id] || null; };
            // What the phone's keyboard needs: the part of the page that can be seen, and the row of keys.
            var viewport = window.visualViewport = new Node();
            viewport.width = WIDTH;
            viewport.height = HEIGHT;
            viewport.offsetTop = 0;
            nodes.typing.setSelectionRange = function () { };
            nodes.keys.at = { left: 0, top: 0, width: WIDTH, height: 47 };
            document.querySelectorAll = function (wanted) { if (wanted !== ".seg") throw new Error(wanted); return [nodes.quality, nodes.fit, nodes.touch]; };

            function hide(hidden) { document.hidden = hidden; fire(document, "visibilitychange"); }
            // Finger 1 on a control of the pad, at shares of its width and height.
            function press(control, kind, x, y) {
                var r = box(control);
                touch(control, kind, [[1, r.left + r.width * x, r.top + r.height * y]]);
            }

            function Storage() { this.kept = {}; }
            Storage.prototype = {
                getItem: function (k) { return this.kept.hasOwnProperty(k) ? this.kept[k] : null; },
                setItem: function (k, v) { this.kept[k] = String(v); },
                removeItem: function (k) { delete this.kept[k]; }
            };
            var localStorage = new Storage(), sessionStorage = new Storage();
            var crypto = { getRandomValues: function (bytes) { for (var i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256); return bytes; } };
            var reloads = 0, checks = [], status = 200;
            var location = { protocol: PROTOCOL, host: "192.168.1.24:8080", search: "", href: PROTOCOL + "//192.168.1.24:8080/play", reload: function () { reloads++; } };
            function fetch(url, how) { checks.push(how.method + " " + url); return Promise.resolve({ status: status }); }
            var navigator = { userAgent: AGENT, maxTouchPoints: 5, vibrate: function (ms) { shakes.push(ms); return true; }, getGamepads: function () { return gamepads; } };

            function WebSocket(url) { this.url = url; this.readyState = 0; this.closeCalls = 0; this.bufferedAmount = 0; this.sent = []; sockets.push(this); }
            WebSocket.OPEN = 1;
            WebSocket.prototype.close = function () { this.closeCalls++; if (this.readyState < 2) this.readyState = 2; };
            WebSocket.prototype.send = function (text) {
                if (this.readyState !== 1) throw new Error("Send on a closed socket");
                this.sent.push(JSON.parse(text));
            };

            // WebRTC and the video. A connection is one of the peers once it has something to receive: the page also
            // makes an empty one, ahead of time.
            var SDP = "v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 102\r\na=rtpmap:102 H264/90000\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=fmtp:111 minptime=10;useinbandfec=1\r\n";
            var peers = [], refuses = "", coded = "H264";      // coded: what the PC's stream is in, as far as the browser names it
            var trip = 0;                                      // the round trip to the PC in milliseconds, 0 where the browser does not say it
            // What a browser's report has of the ways to the PC that it found, and of the one in use.
            var ways = function (pair) { return [["P1", pair], ["T1", { type: "transport", selectedCandidatePairId: "P1" }]]; };
            // A phone names its screen as it is held upright.
            var screen = { width: Math.min(WIDTH, HEIGHT), height: Math.max(WIDTH, HEIGHT) };
            window.devicePixelRatio = 3;
            function HTMLVideoElement() { }
            HTMLVideoElement.prototype.requestVideoFrameCallback = function () { };
            function RTCPeerConnection() {
                this.takes = [];
                this.closed = false;
                this.connectionState = "new";
                this.line = { state: "new", onstatechange: null };
                this.counts = { framesReceived: 0, framesDecoded: 0, nackCount: 0, packetsLost: 0, bytesReceived: 0, headerBytesReceived: 0 };
            }
            RTCPeerConnection.prototype = {
                addTransceiver: function (kind, how) { if (!this.takes.length) peers.push(this); this.takes.push(kind + " " + how.direction); var it = this; return { setCodecPreferences: function (order) { it.order = order; } }; },
                createOffer: function () { return Promise.resolve({ type: "offer", sdp: SDP }); },
                setLocalDescription: function (offer) { this.localDescription = offer; return Promise.resolve(); },
                setRemoteDescription: function (answer) {
                    var stream = this.stream = {};
                    this.answer = answer;
                    for (var i = 0; i < this.takes.length; i++) this.ontrack({ streams: [stream] });
                    return Promise.resolve();
                },
                getReceivers: function () {
                    var counts = this.counts;
                    return [{ transport: this.line, getStats: function () {
                        return Promise.resolve(new Map([["C1", { type: "codec", mimeType: "video/" + coded }],
                            ["I1", Object.assign({ type: "inbound-rtp", timestamp: clock, codecId: coded ? "C1" : undefined }, counts)]]
                            .concat(ways({ type: "candidate-pair", currentRoundTripTime: trip ? trip / 1000 : undefined }))));
                    } }];
                },
                close: function () { this.closed = true; this.line.state = "closed"; }
            };
            nodes.picture.paused = true;
            nodes.picture.play = function () {
                var no = refuses === "all" || (refuses === "sound" && !this.muted) ? new Error("The user has to touch the page first") : null;
                if (no) { no.name = "NotAllowedError"; return Promise.reject(no); }
                this.paused = false;
                return Promise.resolve();
            };
            nodes.picture.requestVideoFrameCallback = function (fn) { this.frame = function () { fn(clock, {}); }; };
            // The PC's answer on a socket, and its goodbye to a peer.
            function reply(index, turn) { emit(index, "message", { type: "answer", turn: turn, sdp: "the PC's" }); }
            function ends(index) { var line = peers[index].line; line.state = "closed"; line.onstatechange(); }
            function second(came, shown, lost) {
                var counts = peers[peers.length - 1].counts;
                counts.framesReceived += came;
                counts.framesDecoded += shown;
                counts.nackCount += lost;
                advance(1000);
            }

            function emit(index, kind, what) {
                var socket = sockets[index];
                if (kind === "open") { socket.readyState = 1; socket.onopen({}); }
                else if (kind === "message") socket.onmessage({ data: JSON.stringify(what) });
                else { socket.readyState = 3; socket.onclose(what || { code: 1006, reason: "" }); }
            }
            """;
    }
}
