using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Services;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play on the web listener: who may open the page and its sockets,
    /// the key in its cookie, what a page is told, how its picture is
    /// connected, its pad as one device on the PC, and which pages a run
    /// serves. The listener is a real one on loopback.
    /// </summary>
    [Collection("WebCustomLayoutStore")]
    public class RemotePlayWebTests
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

        // ─────────────────────────────────────────────
        //  Who may ask
        // ─────────────────────────────────────────────

        /// <summary>The page opens under any address of this PC and under its
        /// name. A socket also has to come from the page itself. The plain
        /// address, whose code has let the request in, takes any
        /// name.</summary>
        [Theory]
        [InlineData("GET", "/play", "192.168.1.24:8080", null, false, false, 200)]
        [InlineData("GET", "/play", "[fe80::1]:8080", null, false, false, 200)]
        [InlineData("GET", "/play", "localhost:8080", null, false, false, 200)]
        [InlineData("GET", "/play", "{pc}:8080", null, false, false, 200)]
        [InlineData("GET", "/play", "{pc}.local:8080", null, false, false, 200)]
        [InlineData("GET", "/play", "evil.example:8080", null, false, false, 403)]
        [InlineData("GET", "/play", "192.168.1.24.evil.example", null, false, false, 403)]
        [InlineData("GET", "/play", "", null, false, false, 403)]
        [InlineData("GET", "/play", null, null, false, false, 403)]
        [InlineData("POST", "/play", "192.168.1.24:8080", null, false, false, 405)]
        [InlineData("GET", "/play", "192.168.1.24:8080", null, true, false, 400)]
        [InlineData("GET", "/play.html", "192.168.1.24:8080", null, false, false, 404)]
        [InlineData("GET", "/play/", "192.168.1.24:8080", null, false, false, 404)]
        [InlineData("GET", "/play/other", "192.168.1.24:8080", null, false, false, 404)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", "https://192.168.1.24:8080", true, false, 200)]
        [InlineData("GET", "/play/pad", "192.168.1.24:8080", "https://192.168.1.24:8080", true, false, 200)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", "https://192.168.1.24:8080", false, false, 400)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", null, true, false, 403)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", "https://evil.example", true, false, 403)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", "http://192.168.1.24:8080", true, false, 403)]
        [InlineData("GET", "/play/socket", "192.168.1.24:8080", "https://192.168.1.24:8081", true, false, 403)]
        [InlineData("GET", "/play/pad", "evil.example", "https://evil.example", true, false, 403)]
        [InlineData("GET", "/play", "pad.tunnel.example", null, false, true, 200)]
        [InlineData("GET", "/play/socket", "pad.tunnel.example", "https://pad.tunnel.example", true, true, 200)]
        public void ARequest_IsJudgedByItsAddressAndItsPage(string method, string path, string host, string origin, bool socket, bool plain, int status)
        {
            host = host?.Replace("{pc}", Environment.MachineName);
            Assert.Equal(status, RemotePlayWeb.Judge(new RemotePlayRequest(method, path, host, origin, null, socket, Secure: !plain, plain)));
        }

        /// <summary>A name of more than 15 letters has two forms, the one
        /// Windows cuts and the whole one a router or a phone knows.</summary>
        [Theory]
        [InlineData("gaming-computer:8080", true)]
        [InlineData("gaming-computer-upstairs:8080", true)]
        [InlineData("Gaming-Computer-Upstairs.local", true)]
        [InlineData("gaming-computer-up.local", false)]
        [InlineData("upstairs.gaming-computer", false)]
        public void ALongName_CountsWholeAndCut(string host, bool ours)
            => Assert.Equal(ours, RemotePlayWeb.NamesThisPc(host, "GAMING-COMPUTER", "gaming-computer-upstairs"));

        /// <summary>The page gives a browser with no key a new one, sends a
        /// good one back so it lasts, and replaces what PadForge cannot have
        /// made. Over plain HTTP there is none.</summary>
        [Fact]
        public void ThePagesCookie_IsAKeyNoScriptCanRead()
        {
            string Cookie(string header, bool secure = true) => RemotePlayWeb.PageCookie(new("GET", "/play", "h", null, header, false, secure, !secure));
            Assert.Null(Cookie(null, secure: false));
            var made = Regex.Match(Cookie(null), "^PadForgePlay=([A-Za-z0-9_-]{43}); Path=/play; Max-Age=34560000; HttpOnly; Secure; SameSite=Lax$");
            Assert.True(made.Success);
            string key = made.Groups[1].Value;
            Assert.NotEqual(Cookie(null), Cookie(null));
            Assert.StartsWith("PadForgePlay=" + key + ";", Cookie("a=1; PadForgePlay=" + key + "; b=2"));
            Assert.Equal(key, RemotePlayWeb.KeyOf("PadForgePlay=" + key));
            foreach (string bad in new[] { null, "", "PadForgePlay=", "PadForgePlay=short", "PadForgePlay=" + key + "x", "Other=" + key, "PadForgePlay=" + key.Substring(1) + "\"" })
            {
                Assert.Null(RemotePlayWeb.KeyOf(bad));
                Assert.DoesNotContain(key, Cookie(bad));
            }
        }

        // ─────────────────────────────────────────────
        //  The page
        // ─────────────────────────────────────────────

        /// <summary>A run for Remote Play alone serves its page, every file
        /// that page links, and nothing of the web controller. The page is
        /// kept by no browser, shown in no frame, and gives the browser its
        /// key.</summary>
        [Fact]
        public async Task ARunForRemotePlayAlone_ServesItsPageAndTheFilesItLinks()
        {
            using var run = new Run(ServedPages.Play);
            using (var page = await run.Get("/play"))
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal("no-store", page.Headers.CacheControl.ToString());
                Assert.Equal("DENY", page.Headers.GetValues("X-Frame-Options").Single());
                Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
                Assert.Equal("no-referrer", page.Headers.GetValues("Referrer-Policy").Single());
                Assert.Contains("HttpOnly; Secure; SameSite=Lax", page.Headers.GetValues("Set-Cookie").Single());
                string html = await page.Content.ReadAsStringAsync();
                Assert.Equal(ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "play.html"), html);
                var links = Regex.Matches(html, "(?:href|src)=\"(/[^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
                Assert.Equal(16, links.Length);
                Assert.All(RemotePlayWeb.Files, f => Assert.Contains(f, links));
                foreach (string link in links)
                    using (var file = await run.Get(link))
                    {
                        // The mark is one of the app's pictures, which a test
                        // host cannot read, so only its address is asked for.
                        if (link.StartsWith("/img/")) continue;
                        Assert.True(file.StatusCode == HttpStatusCode.OK, link + " answered " + (int)file.StatusCode);
                    }
            }
            // The bare address leads to it, and so does one typed with a
            // slash at its end.
            foreach (string near in new[] { "/", "/play/" })
                using (var page = await run.Get(near))
                {
                    Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                    Assert.Equal("/play", page.RequestMessage.RequestUri.AbsolutePath);
                }
            foreach (string path in new[] { "/index.html", "/play.html", "//play.html", "/controller.html", "//controller.html", "/custom.html", "/js/custom_client.js", "/api/info", "/api/custom-layouts", "/ws" })
                using (var refused = await run.Get(path))
                    Assert.True(refused.StatusCode == HttpStatusCode.NotFound, path + " answered " + (int)refused.StatusCode);
            using (var foreign = await run.Get("/play", r => r.Headers.Host = "evil.example"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
                Assert.False(foreign.Headers.Contains("Set-Cookie"));
            }
            using (var post = await run.Http.PostAsync(run.Main + "/play", new StringContent("x")))
                Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        }

        /// <summary>The pages follow their switches while the listener runs.
        /// Taking one away ends its connections and leaves the
        /// other's.</summary>
        [Fact]
        public async Task ThePagesChange_WhileTheListenerRuns()
        {
            using var run = new Run(ServedPages.Controls);
            async Task Serves(string path, bool served)
            {
                using var reply = await run.Get(path);
                Assert.True(served == (reply.StatusCode == HttpStatusCode.OK), path + " answered " + (int)reply.StatusCode);
            }
            await Serves("/play", false);
            using (var bare = await run.Get("/")) Assert.Equal("/", bare.RequestMessage.RequestUri.AbsolutePath);
            await Serves("//play.html", false);
            await Serves("//js/play_client.js", false);
            await Serves("/controller.html", true);
            using var pad = await run.Open("/ws?type=xbox360&layout=xbox360&id=c1");
            Assert.Equal("connected", (await Hear(pad)).GetProperty("type").GetString());

            run.Server.SetPages(ServedPages.Controls | ServedPages.Play);
            await Serves("/play", true);
            var (_, key) = run.AllowedPhone();
            using var phone = await run.Open("/play/pad?id=" + run.Sessions.Store.Devices.Single().Id, key);
            Assert.Equal("connected", (await Hear(phone)).GetProperty("type").GetString());
            Assert.Equal(1, run.Server.ClientCount);
            using var talk = await run.Open("/play/socket", WebSecrets.New());
            await Say(talk, """{"type":"ask"}""");
            Assert.Equal("waiting", Text(await Hear(talk), "type"));

            run.Server.SetPages(ServedPages.Play);
            await Gone(pad);
            await Serves("/controller.html", false);
            await Serves("/play", true);
            Assert.Equal(WebSocketState.Open, phone.State);

            run.Server.SetPages(ServedPages.Controls);
            await Gone(phone);
            await Gone(talk);
            await Serves("/play", false);
            await Serves("/controller.html", true);
        }

        // ─────────────────────────────────────────────
        //  The talk
        // ─────────────────────────────────────────────

        /// <summary>One page's talk from its request to its end. It waits, it
        /// may watch and is told its pad and what it can pick from, what it
        /// picks is kept, and it stops.</summary>
        [Fact]
        public async Task ATalk_FromTheRequestToTheEnd()
        {
            string before = WebCustomLayoutStore.Json;
            using var run = new Run(ServedPages.Play);
            try
            {
                WebCustomLayoutStore.LoadFrom("""[{"id":"abc","name":"Racing","widgets":[{"kind":"button","code":0}]}]""");
                string key = WebSecrets.New();
                using var page = await run.Open("/play/socket", key);
                // What is no message, or not one a page sends, is skipped.
                await Say(page, "nonsense");
                await Say(page, "[1,2]");
                await Say(page, """{"type":"ask","name":"  Pixel 8  ","view":{"quality":"best"}}""");
                var waiting = await Hear(page);
                Assert.Equal(("waiting", Environment.MachineName, JsonValueKind.Null),
                    (Text(waiting, "type"), Text(waiting, "pc"), waiting.GetProperty("pad").ValueKind));
                Assert.InRange(waiting.GetProperty("seconds").GetInt32(), 55, 60);
                var card = Assert.Single(run.Sessions.Entries);
                Assert.Equal(("Pixel 8", "127.0.0.1", true), (card.Name, card.Address, card.CanRemember));

                run.Sessions.Answer(card.Id, allow: true, remember: true);
                var allowed = await Hear(page);
                var device = run.Sessions.Store.Devices.Single();
                Assert.Equal(("allowed", device.Id, Text(waiting, "resume")), (Text(allowed, "type"), Text(allowed, "pad"), Text(allowed, "resume")));
                Assert.Equal("best", Text(allowed.GetProperty("view"), "quality"));
                Assert.Equal((false, true), (waiting.GetProperty("kept").GetBoolean(), allowed.GetProperty("kept").GetBoolean()));
                Assert.Equal(WebSecrets.Hash(key), device.KeyHash);
                var choices = await Hear(page);
                Assert.Equal(("choices", "Racing"), (Text(choices, "type"), Text(choices.GetProperty("pads")[0], "name")));

                await Say(page, """{"type":"view","view":{"sound":false,"pad":"custom:abc"}}""");
                await Until(() => run.Sessions.Store.Devices.Single().View.Pad == "custom:abc");
                Assert.False(run.Sessions.Store.Devices.Single().View.Sound);

                await Say(page, """{"type":"leave"}""");
                Assert.Equal(("ended", "left"), Of(await Hear(page)));
                await Closed(page);
                Assert.Empty(run.Sessions.Entries);
            }
            finally { WebCustomLayoutStore.LoadFrom(before); }
        }

        /// <summary>A refused page hears why, and how long to wait, and its
        /// line is closed.</summary>
        [Fact]
        public async Task ARefusedPage_HearsWhy()
        {
            using var run = new Run(ServedPages.Play);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask","name":"Pixel 8"}""");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: false, remember: false);
            var no = await Hear(page);
            Assert.Equal(("ended", "refused"), Of(no));
            Assert.Equal(30, no.GetProperty("seconds").GetInt32());
            await Closed(page);
            foreach (var (why, act) in new (string, Action)[]
                     {
                         ("tooSoon", () => { }),
                         ("paused", () => run.Sessions.Pause(TimeSpan.FromHours(1))),
                         ("off", () => run.Sessions.On = false),
                     })
            {
                act();
                using var next = await run.Open("/play/socket", WebSecrets.New());
                await Say(next, """{"type":"ask"}""");
                Assert.Equal(("ended", why), Of(await Hear(next)));
                await Closed(next);
            }
        }

        /// <summary>A page that is torn off leaves its picture for its return,
        /// and its next talk goes on with it.</summary>
        [Fact]
        public async Task APageTornOff_ComesBackToItsPicture()
        {
            using var run = new Run(ServedPages.Play);
            string key = WebSecrets.New();
            using (var page = await run.Open("/play/socket", key))
            {
                await Say(page, """{"type":"ask"}""");
                await Hear(page);
                run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
                await Hear(page);
                page.Abort();
            }
            await Until(() => run.Sessions.Entries.Single().State == RemotePlayState.Interrupted);
            using var again = await run.Open("/play/socket", key);
            await Say(again, """{"type":"ask"}""");
            Assert.Equal("allowed", Text(await Hear(again), "type"));
            Assert.Equal(RemotePlayState.Allowed, run.Sessions.Entries.Single().State);
        }

        /// <summary>The PC slept for a moment, and the page is still there. Its
        /// socket ends as the PC is awake again, so it asks once more and goes on
        /// without a card.</summary>
        [Fact]
        public async Task AfterASleep_ThePageAsksAgain()
        {
            using var run = new Run(ServedPages.Play);
            using var page = await run.Open("/play/socket");
            await Say(page, """{"type":"ask","pad":"p1"}""");
            string token = Text(await Hear(page), "resume");
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            await Hear(page);
            run.Sessions.Asleep();
            run.Sessions.Awake();
            await Gone(page);
            using var again = await run.Open("/play/socket");
            await Say(again, $$"""{"type":"ask","pad":"p1","resume":"{{token}}"}""");
            Assert.Equal("allowed", Text(await Hear(again), "type"));
            Assert.Equal(RemotePlayState.Allowed, run.Sessions.Entries.Single().State);
        }

        /// <summary>A message no page would send ends the talk, and so does one
        /// that begins with anything but a request. Sixteen pages talk at
        /// once at most.</summary>
        [Fact]
        public async Task ATalk_HasItsLimits()
        {
            using var run = new Run(ServedPages.Play);
            using (var page = await run.Open("/play/socket"))
            {
                await Say(page, """{"type":"view","view":{}}""");
                await Gone(page);
            }
            using (var page = await run.Open("/play/socket"))
            {
                await Say(page, """{"type":"ask"}""");
                await Hear(page);
                await Say(page, "{\"type\":\"view\",\"x\":\"" + new string('x', RemotePlayWeb.LongestMessage) + "\"}");
                await Gone(page);
            }
            var many = new ClientWebSocket[RemotePlayWeb.MostTalks];
            for (int i = 0; i < many.Length; i++) many[i] = await run.Open("/play/socket");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await run.Refused("/play/socket"));
            foreach (var one in many) { one.Abort(); one.Dispose(); }
        }

        /// <summary>By the plain address a page has no key, whatever cookie it
        /// sends, so the card offers no box. A new access code ends the talk and
        /// the picture, and the page hears so before its line goes. The page's
        /// token brings the picture back by neither address: a page that comes
        /// with it hears that it was stopped. Asked anew it waits on a
        /// card.</summary>
        [Fact]
        public async Task ByThePlainAddress_ThePageHasNoKey_AndANewCodeEndsIt()
        {
            using var run = new Run(ServedPages.Play, plain: true);
            using (var refused = await run.Http.GetAsync(run.Plain + "/play"))
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using (var page = await run.Http.GetAsync(run.Plain + "/play?code=" + run.Code))
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.DoesNotContain(RemotePlayWeb.CookieName, page.Headers.GetValues("Set-Cookie").Single());
            }
            using var talk = new ClientWebSocket();
            talk.Options.SetRequestHeader("Cookie", WebControllerAccess.CookieName + "=" + run.Code + "; " + RemotePlayWeb.CookieName + "=" + WebSecrets.New());
            await talk.ConnectAsync(new Uri(run.Plain.Replace("http:", "ws:") + "/play/socket"), run.Stop.Token);
            await Say(talk, """{"type":"ask","name":"Tab","pad":"ptablet"}""");
            Assert.Equal("waiting", Text(await Hear(talk), "type"));
            Assert.False(run.Sessions.Entries.Single().CanRemember);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            var let = await Hear(talk);
            // No list here has it, so its page names no switch there.
            Assert.False(let.GetProperty("kept").GetBoolean());
            string token = Text(let, "resume");
            await Hear(talk);
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            await Offer(talk, 1, browser.Offer);
            browser.Take(Text(await Hear(talk), "sdp"));
            Assert.True(run.Watched.TryDequeue(out var watched));

            // What the page asks after its Play Again: nothing is refused yet.
            async Task<HttpStatusCode> Asked()
            {
                using var head = new HttpRequestMessage(HttpMethod.Head, run.Plain + "/play");
                head.Headers.Add("Cookie", WebControllerAccess.CookieName + "=" + run.Code);
                using var reply = await run.Http.SendAsync(head, run.Stop.Token);
                return reply.StatusCode;
            }
            Assert.Equal(HttpStatusCode.MethodNotAllowed, await Asked());

            run.Server.SetPlainAccessCode(WebControllerAccess.Generate());
            Assert.Equal(("ended", "stopped"), Of(await Hear(talk)));
            Assert.Null(await Closed(talk));
            Assert.True(watched.Viewer.Ended);
            Assert.Equal(HttpStatusCode.Forbidden, await Asked());
            using var again = await run.Open("/play/socket");
            await Say(again, JsonSerializer.Serialize(new { type = "ask", name = "Tab", pad = "ptablet", resume = token }));
            Assert.Equal("stopped", Text(await Hear(again), "why"));
            using var anew = await run.Open("/play/socket");
            await Say(anew, """{"type":"ask","name":"Tab","pad":"ptablet"}""");
            Assert.Equal("waiting", Text(await Hear(anew), "type"));
        }

        /// <summary>A page that came in with a replaced code and has not asked
        /// yet puts up no card. Its line is cut at once, while a page that
        /// watches still hears why it ends.</summary>
        [Fact]
        public async Task AReplacedCode_PutsUpNoCard()
        {
            using var run = new Run(ServedPages.Play, plain: true);
            int changes = 0;
            run.Sessions.Changed += (_, _) => Interlocked.Increment(ref changes);
            using var talk = new ClientWebSocket();
            talk.Options.SetRequestHeader("Cookie", WebControllerAccess.CookieName + "=" + run.Code);
            await talk.ConnectAsync(new Uri(run.Plain.Replace("http:", "ws:") + "/play/socket"), run.Stop.Token);
            run.Server.SetPlainAccessCode(WebControllerAccess.Generate());
            try { await Say(talk, """{"type":"ask","name":"Tab","pad":"ptablet"}"""); }
            catch (WebSocketException) { }
            await Gone(talk);
            Assert.Equal((0, 0), (Volatile.Read(ref changes), run.Sessions.Entries.Count));
        }

        /// <summary>The same when the thread pool is busy, so that the ask comes
        /// before the new code has cut the line.</summary>
        [Fact]
        public async Task AReplacedCode_PutsUpNoCard_AlsoWhenThePcIsBusy()
        {
            var sessions = new RemotePlaySessions(new RemotePlayStore()) { On = true };
            int changes = 0;
            sessions.Changed += (_, _) => changes++;
            using var replaced = new CancellationTokenSource();
            using var busy = new ManualResetEventSlim();
            var cut = Task.CompletedTask;
            var page = new AskingPage
            {
                Asks = () =>
                {
                    // What was registered last runs first, and the rest waits for it.
                    replaced.Token.Register(() => busy.Wait());
                    cut = replaced.CancelAsync();
                },
            };
            try { await Talk(sessions, page, replaced.Token); }
            finally { busy.Set(); }
            await cut;
            Assert.Equal((0, 0), (page.Heard.Count, changes));
        }

        /// <summary>The code can be replaced while an ask is taken, after the
        /// stop that goes with the new one looked for whom to stop. That ask's
        /// card goes again, and its page hears so.</summary>
        [Fact]
        public async Task ACodeReplacedDuringTheAsk_StopsIt()
        {
            var sessions = new RemotePlaySessions(new RemotePlayStore()) { On = true };
            using var replaced = new CancellationTokenSource();
            sessions.Changed += (_, _) => replaced.Cancel();
            var page = new AskingPage();
            await Talk(sessions, page, replaced.Token);
            Assert.Equal(new[] { "waiting", "ended stopped" }, page.Heard);
            Assert.Empty(sessions.Entries);
        }

        /// <summary>One talk with a page that came in by the plain
        /// address.</summary>
        private static Task Talk(RemotePlaySessions sessions, AskingPage page, CancellationToken codeReplaced)
            => new RemotePlayWeb(sessions, new RemotePlayHost(sessions, () => [], (_, _) => { })).TalkAsync(page,
                new RemotePlayRequest("GET", RemotePlayWeb.TalkPath, "pc", null, null, Socket: true, Secure: false, Plain: true),
                new IPEndPoint(IPAddress.Loopback, 1), IPAddress.Loopback, CancellationToken.None, codeReplaced).WaitAsync(Soon);

        /// <summary>A page that asks, hears, and closes when the PC
        /// does.</summary>
        private sealed class AskingPage : WebSocket
        {
            private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private bool _asked;
            public readonly List<string> Heard = new();
            /// <summary>Runs as its ask arrives.</summary>
            public Action Asks;

            public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken stop)
            {
                if (_asked)
                {
                    await _closed.Task.WaitAsync(stop);
                    return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
                }
                _asked = true;
                Asks?.Invoke();
                return new WebSocketReceiveResult(Encoding.UTF8.GetBytes("""{"type":"ask"}""", buffer), WebSocketMessageType.Text, true);
            }

            public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool last, CancellationToken stop)
            {
                var message = JsonSerializer.Deserialize<JsonElement>(buffer);
                string kind = Text(message, "type");
                if (kind != "choices") Heard.Add(kind == "ended" ? kind + " " + Text(message, "why") : kind);
                return Task.CompletedTask;
            }

            public override Task CloseOutputAsync(WebSocketCloseStatus status, string why, CancellationToken stop) { _closed.TrySetResult(); return Task.CompletedTask; }
            public override Task CloseAsync(WebSocketCloseStatus status, string why, CancellationToken stop) => CloseOutputAsync(status, why, stop);
            public override void Abort() { }
            public override void Dispose() { }
            public override WebSocketState State => WebSocketState.Open;
            public override WebSocketCloseStatus? CloseStatus => null;
            public override string CloseStatusDescription => null;
            public override string SubProtocol => null;
        }

        /// <summary>The bare plain address with its code leads to Remote Play
        /// while that is the only page, and the browser has the code from then
        /// on, since the address it is sent to has none.</summary>
        [Fact]
        public async Task TheBarePlainAddress_KeepsItsCodeOnTheWay()
        {
            using var run = new Run(ServedPages.Play, plain: true);
            using var http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = Soon };
            using var sent = await http.GetAsync(run.Plain + "/?code=" + run.Code);
            Assert.Equal((HttpStatusCode.Found, "/play"), (sent.StatusCode, sent.Headers.Location.ToString()));
            Assert.True(sent.Headers.TryGetValues("Set-Cookie", out var cookies), "the code is lost on the way");
            using var next = new HttpRequestMessage(HttpMethod.Get, run.Plain + "/play");
            next.Headers.Add("Cookie", cookies.Single().Split(';')[0]);
            using var page = await http.SendAsync(next);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        private const string Codecs = """[{"codec":"hevc","width":4096,"height":2176},{"codec":"h264","width":4096,"height":2304}]""";

        private static Task Offer(ClientWebSocket page, int turn, string sdp)
            => Say(page, JsonSerializer.Serialize(new { type = "offer", turn, sdp, stream = new { width = 2532, height = 1170, rate = 60, codecs = JsonDocument.Parse(Codecs).RootElement } }));

        /// <summary>From the offer to the end. The page hears which displays it
        /// can pick from, and the answer to its offer names the page's own
        /// address and port. A viewer for the phone's screen waits at the picked
        /// display, starts once the browser is connected, and follows what the
        /// page says. A page that comes back with another offer gets another
        /// viewer, which has HEVC when that offer has it too. When the PC's displays
        /// are others, the page hears of them once. Stop on the PC hangs up at once,
        /// and the port is free again.</summary>
        [Fact]
        public async Task APicture_FromTheOfferToTheEnd()
        {
            using var run = new Run(ServedPages.Play);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask","name":"Pixel 8","view":{"quality":"best","display":"\\\\.\\DISPLAY2","pointer":2}}""");
            Assert.Equal(JsonValueKind.Null, (await Hear(page)).GetProperty("displays").ValueKind);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            Assert.Equal("""[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true,"rate":240},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080,"main":false,"rate":0}]""",
                (await Hear(page)).GetProperty("displays").GetRawText());
            Assert.Equal("choices", Text(await Hear(page), "type"));

            LinkCodec hevc = new(PictureCodec.Hevc, 4096, 2176), h264 = new(PictureCodec.H264, 4096, 2304);
            async Task<StreamViewer> Connect(RemotePlayRtcTests.Browser browser, int turn, bool withHevc = false)
            {
                await Offer(page, turn, withHevc ? RemotePlayRtcTests.WithHevc(browser.Offer) : browser.Offer);
                var answer = await Hear(page);
                Assert.Equal(("answer", turn), (Text(answer, "type"), answer.GetProperty("turn").GetInt32()));
                Assert.Contains($" 127.0.0.1 {run.Port} typ host", Text(answer, "sdp"));
                Assert.True(run.Watched.TryDequeue(out var watched));
                Assert.Equal((@"\\.\DISPLAY2", new StreamWish(RemotePlayQuality.Best, 2532, 1170, 60, 2) { Hevc = withHevc ? hevc : null, H264 = h264 }), (watched.Display, watched.Viewer.Wish));
                Assert.True(watched.Viewer.Starting);
                browser.Take(Text(answer, "sdp"));
                browser.Shake();
                await Until(() => !watched.Viewer.Starting);
                return watched.Viewer;
            }
            using var first = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            var viewer = await Connect(first, 3);
            int wakes = 0;
            viewer.Wake = () => Interlocked.Increment(ref wakes);
            first.Say(RemotePlayMediaTests.Hex("81ce0002 00000001 01020304")); // the browser lost something
            await Until(() => Volatile.Read(ref wakes) == 1);
            await Say(page, """{"type":"rest","on":true}""");
            await Until(() => viewer.Resting);
            await Say(page, """{"type":"rest","on":false}""");
            await Until(() => !viewer.Resting);
            Assert.False(viewer.Ended);

            using var second = new RemotePlayRtcTests.Browser(SrtpKeys.Aes128CmSha1_80);
            var next = await Connect(second, 4, withHevc: true);
            Assert.True(viewer.Ended);
            Assert.True(first.HearsGoodbye(Soon));
            await Say(page, """{"type":"view","view":{"quality":"fastest"}}""");
            await Until(() => next.Wish.Quality == RemotePlayQuality.Fastest);
            // A phone that cannot keep up asks for less, and names its pictures a second only when it wants fewer of them.
            await Say(page, """{"type":"view","stream":{"width":1152,"height":720,"rate":30}}""");
            await Until(() => next.Wish == new StreamWish(RemotePlayQuality.Fastest, 1152, 720, 30, 2));
            await Say(page, """{"type":"view","view":{"quality":"best"},"stream":{"width":864,"height":540}}""");
            await Until(() => next.Wish == new StreamWish(RemotePlayQuality.Best, 864, 540, 30, 2));
            await Say(page, $$$"""{"type":"view","stream":{"width":864,"height":540,"codecs":{{{Codecs}}}}}""");
            await Until(() => next.Wish == new StreamWish(RemotePlayQuality.Best, 864, 540, 30, 2) { Hevc = hevc, H264 = h264 });
            next.DisplaysChanged();                                   // they are the ones that the page knows
            run.Displays = [new(@"\\.\DISPLAY2", 1280, 720, true, 60)];
            next.DisplaysChanged();
            next.DisplaysChanged();
            var displays = await Hear(page);
            Assert.Equal("displays", Text(displays, "type"));
            Assert.Equal("""[{"id":"\\\\.\\DISPLAY2","width":1280,"height":720,"main":true,"rate":60}]""", displays.GetProperty("displays").GetRawText());
            next.Held(true);
            var held = await Hear(page);
            Assert.Equal(("held", true), (Text(held, "type"), held.GetProperty("on").GetBoolean()));

            run.Sessions.Stop(run.Sessions.Entries.Single().Id);
            Assert.True(next.Ended);
            Assert.True(second.HearsGoodbye(Soon));
            Assert.Equal(("ended", "stopped"), Of(await Hear(page)));
            using var port = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            port.Bind(new IPEndPoint(IPAddress.Loopback, run.Port));
        }

        /// <summary>A page that does not say how large its screen is, or how many
        /// pictures a second it shows, gets what most screens show. One that was
        /// open while PadForge was updated says it in another way.</summary>
        [Theory]
        [InlineData("\"width\":2532,\"height\":1170,\"fps\":120", 1920, 1080, 60)]
        [InlineData("\"stream\":{\"width\":0,\"height\":0,\"rate\":120}", 1920, 1080, 60)]
        [InlineData("\"stream\":{\"width\":2532,\"height\":1170}", 2532, 1170, 60)]
        public async Task APageThatDoesNotSayItsSize_GetsAnOrdinaryPicture(string said, int width, int height, int rate)
        {
            using var run = new Run(ServedPages.Play);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, "{\"type\":\"ask\"}");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            Assert.Equal("choices", Text((await Hear(page), await Hear(page)).Item2, "type"));
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            await Say(page, $"{{\"type\":\"offer\",\"turn\":1,\"sdp\":{JsonSerializer.Serialize(browser.Offer)},{said}}}");
            Assert.Equal("answer", Text(await Hear(page), "type"));
            Assert.True(run.Watched.TryDequeue(out var watched));
            var wish = watched.Viewer.Wish;
            Assert.Equal((width, height, rate), (wish.Long, wish.Short, wish.Fps));
            Assert.Equal((null, default(LinkStreamWish).Codecs[0]), (wish.Hevc, wish.H264));
        }

        /// <summary>A finger on the picture touches the PC, all the way from the
        /// page's socket. The page hears whether it may, and only once the user
        /// allowed it to watch. What it says before it has a picture is nobody's.
        /// The user takes the right back while a finger is down: that finger
        /// goes up, and the page is told.</summary>
        [Fact]
        public async Task AFingerOnThePage_TouchesThePc_WhileTheUserLetsIt()
        {
            using var screen = new TouchedScreen();
            using var run = new Run(ServedPages.Play, touches: screen.Touches);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask","name":"Pixel 8"}""");
            Assert.False((await Hear(page)).GetProperty("input").GetBoolean());
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false, input: true);
            Assert.True((await Hear(page)).GetProperty("input").GetBoolean());
            Assert.Equal("choices", Text(await Hear(page), "type"));

            Task Touch(int phase, int x, int y) => Say(page, JsonSerializer.Serialize(new { type = "touch", at = new[] { new[] { 0, phase, x, y } } }));
            await Touch(0, 1, 1);
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            await Offer(page, 1, browser.Offer);
            Assert.Equal("answer", Text(await Hear(page), "type"));
            await Touch(1, 2, 2);

            // The run's first display has the name of this PC's own.
            var at = PadForge.Common.Crosshairs.DisplayBounds.Of(@"\\.\DISPLAY1");
            string center = (at.X + at.Width / 2) + "," + (at.Y + at.Height / 2);
            await Touch(0, 32768, 32768);
            Assert.Equal("0 down " + center, screen.Next());
            await Touch(2, 0, 0);
            Assert.Equal("0 up " + center, screen.Next());

            await Touch(0, 32768, 32768);
            Assert.Equal("0 down " + center, screen.Next());
            run.Sessions.SetInput(run.Sessions.Store.Devices.Single().Id, false);
            Assert.Equal("0 cancel " + center, screen.Next());
            var told = await Hear(page);
            Assert.Equal(("input", false), (Text(told, "type"), told.GetProperty("on").GetBoolean()));
            await Touch(1, 5, 5);
            run.Sessions.SetInput(run.Sessions.Store.Devices.Single().Id, true);
            told = await Hear(page);
            Assert.Equal(("input", true), (Text(told, "type"), told.GetProperty("on").GetBoolean()));

            // The page closes with a finger down.
            await Touch(0, 0, 0);
            Assert.Equal($"0 down {at.X},{at.Y}", screen.Next());
            await Say(page, """{"type":"leave"}""");
            Assert.Equal($"0 cancel {at.X},{at.Y}", screen.Next());
        }

        /// <summary>The page falls silent with a finger down, as when a phone's
        /// network pauses. A second later that finger goes up on the PC, and the
        /// page hears of it, so it shows nothing as held any more.</summary>
        [Fact]
        public async Task ThePage_HearsThatItsSilenceLetGo()
        {
            using var screen = new TouchedScreen();
            using var run = new Run(ServedPages.Play, touches: screen.Touches);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask"}""");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false, input: true);
            Assert.Equal("choices", Text((await Hear(page), await Hear(page)).Item2, "type"));
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            await Offer(page, 1, browser.Offer);
            Assert.Equal("answer", Text(await Hear(page), "type"));

            await Say(page, """{"type":"touch","at":[[0,0,0,0]]}""");
            Assert.Equal("""{"type":"released"}""", (await Hear(page)).GetRawText());
            Assert.StartsWith("0 down ", screen.Next());
            Assert.StartsWith("0 cancel ", screen.Next());
        }

        /// <summary>The page asks whether the PC shows its pointer, once it has a
        /// picture. It hears by itself when a game has hidden it, at the next
        /// place its mouse goes to.</summary>
        [Fact]
        public async Task ThePage_HearsWhetherThePcShowsItsPointer()
        {
            var desk = new StandInDesktop { Arrow = (true, (960, 270)) };
            using var run = new Run(ServedPages.Play, desktop: desk);
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask"}""");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false, input: true);
            Assert.Equal("choices", Text((await Hear(page), await Hear(page)).Item2, "type"));
            await Say(page, """{"type":"pointer"}""");
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            await Offer(page, 1, browser.Offer);
            Assert.Equal("answer", Text(await Hear(page), "type"));

            await Say(page, """{"type":"pointer"}""");
            Assert.Equal("""{"type":"pointer","shown":true,"x":32785,"y":16414}""", (await Hear(page)).GetRawText());
            desk.Arrow = (false, null);
            await Say(page, """{"type":"mouse","x":5,"y":5}""");
            Assert.Equal("""{"type":"pointer","shown":false}""", (await Hear(page)).GetRawText());
        }

        /// <summary>A browser that closes its connection may come back with
        /// another offer, so the talk goes on. The page's line may drop and the
        /// picture plays on.</summary>
        [Fact]
        public async Task ABrowserThatHangsUp_MayOfferAgain()
        {
            using var run = new Run(ServedPages.Play);
            string key = WebSecrets.New();
            using var page = await run.Open("/play/socket", key);
            await Say(page, """{"type":"ask"}""");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            Assert.Equal("choices", Text((await Hear(page), await Hear(page)).Item2, "type"));
            async Task<StreamViewer> Connect(ClientWebSocket socket, RemotePlayRtcTests.Browser browser)
            {
                await Offer(socket, 1, browser.Offer);
                browser.Take(Text(await Hear(socket), "sdp"));
                browser.Shake();
                Assert.True(run.Watched.TryDequeue(out var watched));
                await Until(() => !watched.Viewer.Starting);
                return watched.Viewer;
            }
            using var first = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            var viewer = await Connect(page, first);
            first.Goodbye();
            await Until(() => viewer.Ended);
            Assert.Equal(RemotePlayState.Allowed, run.Sessions.Entries.Single().State);

            using var second = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            viewer = await Connect(page, second);
            page.Abort();
            await Until(() => run.Sessions.Entries.Single().State == RemotePlayState.Interrupted);
            Assert.False(viewer.Ended);
        }

        /// <summary>An offer PadForge cannot answer, and a port that another
        /// program holds, end the talk with its reason and leave nothing
        /// behind.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AnOfferWithNoAnswer_EndsTheTalk(bool taken)
        {
            using var run = new Run(ServedPages.Play);
            using var browser = new RemotePlayRtcTests.Browser(SrtpKeys.AeadAes128Gcm);
            using var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            if (taken) other.Bind(new IPEndPoint(IPAddress.Loopback, run.Port));
            using var page = await run.Open("/play/socket", WebSecrets.New());
            await Say(page, """{"type":"ask"}""");
            await Hear(page);
            run.Sessions.Answer(run.Sessions.Entries.Single().Id, allow: true, remember: false);
            await Hear(page);
            await Hear(page);
            await Offer(page, 1, taken ? browser.Offer : "v=0\r\n");
            Assert.Equal(("ended", "failed"), Of(await Hear(page)));
            await Closed(page);
            Assert.Empty(run.Sessions.Entries);
            Assert.Empty(run.Watched);
            if (!taken) other.Bind(new IPEndPoint(IPAddress.Loopback, run.Port));
        }

        // ─────────────────────────────────────────────
        //  The pad
        // ─────────────────────────────────────────────

        /// <summary>A phone's pad is one device on the PC, named after it, with
        /// every button there is, whatever page it opens. It opens for that
        /// phone alone, and what it presses arrives.</summary>
        [Fact]
        public async Task APad_IsOneDeviceForOnePhone()
        {
            using var run = new Run(ServedPages.Play);
            var (_, key) = run.AllowedPhone();
            string id = run.Sessions.Store.Devices.Single().Id;
            Assert.Equal(HttpStatusCode.Forbidden, await run.Refused("/play/pad?id=" + id));
            Assert.Equal(HttpStatusCode.Forbidden, await run.Refused("/play/pad?id=" + id, WebSecrets.New()));
            Assert.Equal(HttpStatusCode.Forbidden, await run.Refused("/play/pad?id=other", key));
            Assert.Equal(HttpStatusCode.Forbidden, await run.Refused("/play/pad?id=" + id, key, origin: "https://evil.example"));
            Assert.Empty(run.Connected);

            using var page = await run.Open("/play/pad?id=" + id, key);
            Assert.Equal("Remote Play: Pixel 8", Text(await Hear(page), "name"));
            var device = Assert.Single(run.Connected);
            // Whose pad it is, for its virtual controller.
            Assert.Equal(WebControllerServer.PlayPath(id), device.DevicePath);
            Assert.True(WebControllerServer.IsPlayPad(device));
            Assert.True(device.HasTouchpad);
            Assert.Equal(new[] { 11, 12, 13, 14, 15, 17, 18, 19, 20, 21 },
                device.GetDeviceObjects().Where(o => o.IsButton && o.InputIndex > 10 && o.InputIndex != 16).Select(o => o.InputIndex).Distinct().OrderBy(i => i));
            Assert.Equal(0, run.Server.ClientCount);
            await Say(page, """{"type":"input","kind":"button","code":0,"value":1}""");
            await Say(page, """{"type":"touchpad","finger":0,"x":0.25,"y":0.5,"down":true}""");
            // The state has no touchpad before its first touch, which comes after the button.
            await Until(() => device.GetCurrentState() is { Touchpads: [{ } touch, ..] } state && state.Buttons[0] && touch.FingerDown[0]);

            // The next phone's pad is another device and another product, so an
            // assignment made for one is never taken for the other.
            var (_, second) = run.AllowedPhone("iPad");
            string other = run.Sessions.Store.Devices.Single(d => d.Name == "iPad").Id;
            using var tablet = await run.Open("/play/pad?id=" + other, second);
            await Hear(tablet);
            Assert.Equal(2, run.Connected.Select(d => d.InstanceGuid).Distinct().Count());
            Assert.Equal(2, run.Connected.Select(d => d.ProductGuid).Distinct().Count());
        }

        /// <summary>Another page of the same phone takes the pad as the same
        /// device. The page it was is told so, and does not take it for a
        /// dropped line.</summary>
        [Fact]
        public async Task AnotherPage_TakesThePad()
        {
            using var run = new Run(ServedPages.Play);
            var (_, key) = run.AllowedPhone();
            string path = "/play/pad?id=" + run.Sessions.Store.Devices.Single().Id;
            using var first = await run.Open(path, key);
            await Hear(first);
            using var second = await run.Open(path, key);
            await Hear(second);
            Assert.Equal("replaced", await Closed(first));
            await Until(() => run.Disconnected.Count == 1);
            Assert.Equal(2, run.Connected.Count);
            Assert.Single(run.Connected.Select(d => d.InstanceGuid).Distinct());
            Assert.Equal(WebSocketState.Open, second.State);
        }

        /// <summary>When the user stops a phone, its pad leaves the PC at once,
        /// before its page has answered, and the page is told it was ended. What
        /// the page still sends before it reads that does nothing, and does not
        /// cut the line.</summary>
        [Fact]
        public async Task AStoppedPad_LeavesAtOnce_AndItsPageIsTold()
        {
            using var run = new Run(ServedPages.Play);
            var (line, key) = run.AllowedPhone();
            run.Sessions.Leave(line);
            using var page = await run.Open("/play/pad?id=" + run.Sessions.Store.Devices.Single().Id, key);
            await Hear(page);
            var device = run.Connected.Single();
            Assert.True(device.IsAttached);
            run.Sessions.StopAll();
            // The page has not read its close yet.
            await Until(() => run.Disconnected.Count == 1);
            Assert.False(device.IsAttached);
            for (int i = 0; i < 5; i++)
            {
                await Say(page, """{"type":"input","kind":"button","code":0,"value":1}""");
                await Task.Delay(10);
            }
            Assert.Equal("ended", await Closed(page));
            Assert.False(device.GetCurrentState().Buttons[0]);
        }

        /// <summary>A page that is told the end and never closes its side is cut.
        /// PadForge gives it two seconds.</summary>
        [Fact]
        public async Task AStoppedPadWhosePageNeverCloses_IsCut()
        {
            using (var server = new WebControllerServer(_ => new Lease(), () => new LoopbackListener())) Assert.Equal(TimeSpan.FromSeconds(2), server.PadFarewell);
            using var run = new Run(ServedPages.Play, farewell: TimeSpan.FromMilliseconds(50));
            var (line, key) = run.AllowedPhone();
            run.Sessions.Leave(line);
            using var page = await run.Open("/play/pad?id=" + run.Sessions.Store.Devices.Single().Id, key);
            await Hear(page);
            run.Sessions.StopAll();
            // It reads nothing and talks on until its line is gone.
            using var stop = new CancellationTokenSource(Soon);
            await Assert.ThrowsAsync<WebSocketException>(async () =>
            {
                while (true)
                {
                    await Say(page, "{}");
                    await Task.Delay(10, stop.Token);
                }
            });
        }

        /// <summary>Only a pad Remote Play let in is one of its pads. A web
        /// controller page that names the layout gets the default
        /// one.</summary>
        [Fact]
        public async Task AWebControllerPage_CannotNameItselfARemotePlayPad()
        {
            using var run = new Run(ServedPages.Controls | ServedPages.Play);
            using var page = await run.Open("/ws?type=xbox360&layout=play&id=c1");
            Assert.DoesNotContain("Remote Play", Text(await Hear(page), "name"));
            Assert.Equal(1, run.Server.ClientCount);
            Assert.False(run.Connected.Single().HasTouchpad);
            Assert.False(WebControllerServer.IsPlayPad(run.Connected.Single()));
        }

        /// <summary>A pad whose phone fell silent lets go of everything, the
        /// fingers on its touchpad too, each where it was.</summary>
        [Fact]
        public void ASilentPad_LiftsItsFingers()
        {
            var device = new WebControllerDevice("play:x", "Pad", false, "play:x") { HasTouchpad = true };
            foreach (string message in new[]
                     {
                         """{"type":"input","kind":"button","code":3,"value":1}""", """{"type":"input","kind":"axis","code":5,"value":65535}""",
                         """{"type":"touchpad","finger":0,"x":0.25,"y":0.5,"down":true}""", """{"type":"touchpad","finger":1,"x":0.75,"y":0.5,"down":true}""",
                     })
            {
                var bytes = Encoding.UTF8.GetBytes(message);
                WebControllerServer.ProcessMessage(device, bytes, bytes.Length);
            }
            var pad = device.GetCurrentState().Touchpads[0];
            Assert.Equal((true, true, true), (device.GetCurrentState().Buttons[3], pad.FingerDown[0], pad.FingerDown[1]));
            device.NeutralizeAll();
            var after = device.GetCurrentState();
            Assert.Equal((false, 0), (after.Buttons[3], after.Axis[5]));
            Assert.Equal((false, false, 0.25f, 0.75f),
                (after.Touchpads[0].FingerDown[0], after.Touchpads[0].FingerDown[1], after.Touchpads[0].FingerX[0], after.Touchpads[0].FingerX[1]));
        }

        // ─────────────────────────────────────────────
        //  A listener on loopback
        // ─────────────────────────────────────────────

        /// <summary>A server on a free loopback port that takes itself for the
        /// HTTPS one, with Remote Play on. Its PC has two displays, and the
        /// viewers that come to them are only listed. A pad's page that is told
        /// the end has as long to close as these tests wait for
        /// anything.</summary>
        private sealed class Run : IDisposable
        {
            public volatile RemotePlayDisplay[] Displays = [new(@"\\.\DISPLAY1", 2560, 1600, true, 240), new(@"\\.\DISPLAY2", 1920, 1080, false)];
            public readonly ConcurrentQueue<(string Display, StreamViewer Viewer)> Watched = new();
            public readonly RemotePlaySessions Sessions = new(new RemotePlayStore()) { On = true };
            public readonly ConcurrentQueue<WebControllerDevice> Connected = new(), Disconnected = new();
            public readonly CancellationTokenSource Stop = new(Soon);
            public readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false }) { Timeout = Soon };
            public readonly string Code = WebControllerAccess.Generate();
            public readonly WebControllerServer Server;
            public readonly string Main, Plain;
            public readonly int Port;

            public Run(ServedPages pages, bool plain = false, PadForge.Common.Input.TouchOutput touches = null, RemotePlayDesktop desktop = null, TimeSpan? farewell = null)
            {
                var rng = new Random();
                var play = new RemotePlayWeb(Sessions, new RemotePlayHost(Sessions, () => Displays, (display, viewer) => Watched.Enqueue((display, viewer)),
                    touches: touches, desktop: desktop));
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    int port = Port = 20000 + rng.Next(20000);
                    Server = new WebControllerServer(_ => new Lease(), () => new LoopbackListener()) { Play = play, PadFarewell = farewell ?? Soon };
                    Server.DeviceConnected += Connected.Enqueue;
                    Server.DeviceDisconnected += Disconnected.Enqueue;
                    Server.SetPlainAccessCode(Code);
                    if (Server.Start(port, plain ? new WebControllerServer.PlainHttpOptions(port + 1, false) : null, pages) && Server.IsPlainServing == plain)
                    {
                        Main = "http://127.0.0.1:" + port;
                        Plain = "http://127.0.0.1:" + (port + 1);
                        return;
                    }
                    Server.Dispose();
                }
                throw new InvalidOperationException("no free loopback port");
            }

            /// <summary>A phone the user allowed, with its line and its
            /// key.</summary>
            public (RemotePlayLine Line, string Key) AllowedPhone(string name = "Pixel 8")
            {
                string key = WebSecrets.New();
                var line = Sessions.Ask(new RemotePlayAsk(name, "127.0.0.1", key));
                Assert.True(Sessions.Answer(Sessions.Entries.Last().Id, allow: true, remember: false));
                return (line, key);
            }

            public async Task<HttpResponseMessage> Get(string path, Action<HttpRequestMessage> change = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, Main + path);
                change?.Invoke(request);
                return await Http.SendAsync(request, Stop.Token);
            }

            private ClientWebSocket Socket(string key, string origin)
            {
                var socket = new ClientWebSocket();
                socket.Options.CollectHttpResponseDetails = true;
                socket.Options.SetRequestHeader("Origin", origin ?? Main.Replace("http:", "https:"));
                if (key != null) socket.Options.SetRequestHeader("Cookie", RemotePlayWeb.CookieName + "=" + key);
                return socket;
            }

            public async Task<ClientWebSocket> Open(string path, string key = null)
            {
                var socket = Socket(key, null);
                await socket.ConnectAsync(new Uri(Main.Replace("http:", "ws:") + path), Stop.Token);
                return socket;
            }

            /// <summary>The status a socket is refused with.</summary>
            public async Task<HttpStatusCode> Refused(string path, string key = null, string origin = null)
            {
                using var socket = Socket(key, origin);
                await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri(Main.Replace("http:", "ws:") + path), Stop.Token));
                return socket.HttpStatusCode;
            }

            public void Dispose()
            {
                Sessions.On = false;
                Server.Dispose();
                Http.Dispose();
                Stop.Dispose();
            }
        }

        private sealed class Lease : IDisposable
        {
            public void Dispose() { }
        }

        /// <summary>The production listener's behavior on 127.0.0.1 in place of
        /// the strong wildcard, https as http.</summary>
        private sealed class LoopbackListener : IWebControllerListener
        {
            private readonly HttpListener _listener = new();
            private static string Loopback(string prefix) => prefix.Replace("https://+:", "http://127.0.0.1:").Replace("http://+:", "http://127.0.0.1:");
            public bool IsListening => _listener.IsListening;
            public void Start(string prefix) { _listener.Prefixes.Add(Loopback(prefix)); _listener.Start(); }
            public void AddPrefix(string prefix) => _listener.Prefixes.Add(Loopback(prefix));
            public HttpListenerContext GetContext() => _listener.GetContext();
            public void Stop() => _listener.Stop();
            public void Close() => _listener.Close();
        }

        private static Task Say(ClientWebSocket socket, string text)
            => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

        /// <summary>The next message that is not the pad's ping.</summary>
        private static async Task<JsonElement> Hear(ClientWebSocket socket)
        {
            using var stop = new CancellationTokenSource(Soon);
            while (true)
            {
                var (kind, text) = await Next(socket, stop.Token);
                Assert.Equal(WebSocketMessageType.Text, kind);
                var message = JsonSerializer.Deserialize<JsonElement>(text);
                if (Text(message, "type") is not ("ping" or "led" or "player" or "rumble")) return message;
            }
        }

        private static async Task<(WebSocketMessageType, string)> Next(ClientWebSocket socket, CancellationToken stop)
        {
            var buffer = new byte[64 * 1024];
            int length = 0;
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), stop);
                length += part.Count;
            }
            while (!part.EndOfMessage);
            return (part.MessageType, Encoding.UTF8.GetString(buffer, 0, length));
        }

        /// <summary>The PC closes the line in order. Its reason, or
        /// null.</summary>
        private static async Task<string> Closed(ClientWebSocket socket)
        {
            using var stop = new CancellationTokenSource(Soon);
            while ((await Next(socket, stop.Token)).Item1 != WebSocketMessageType.Close) { }
            Assert.Equal(WebSocketCloseStatus.NormalClosure, socket.CloseStatus);
            string why = socket.CloseStatusDescription;
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token);
            return string.IsNullOrEmpty(why) ? null : why;
        }

        /// <summary>The line ends, closed or cut.</summary>
        private static async Task Gone(ClientWebSocket socket)
        {
            using var stop = new CancellationTokenSource(Soon);
            try { while ((await Next(socket, stop.Token)).Item1 != WebSocketMessageType.Close) { } }
            catch (WebSocketException) { }
        }

        private static async Task Until(Func<bool> so)
        {
            using var stop = new CancellationTokenSource(Soon);
            while (!so()) await Task.Delay(10, stop.Token);
        }

        private static string Text(JsonElement message, string name) => message.GetProperty(name).GetString();
        private static (string, string) Of(JsonElement message) => (Text(message, "type"), Text(message, "why"));
    }
}
