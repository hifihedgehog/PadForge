using System;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The web controller's main address asks for no code. A browser that has
    /// accepted PadForge's certificate would also let the page of any other
    /// site save pads there and open a controller's socket. Browsers name the
    /// page in Origin with both, so the server takes them from its own pages
    /// alone. On a real http.sys listener, on 127.0.0.1.
    /// </summary>
    [Collection("WebCustomLayoutStore")]
    public sealed class WebControllerOtherSitesTests : IDisposable
    {
        private const string Pad = "{\"name\":\"Mine\",\"widgets\":[{\"kind\":\"button\",\"x\":0.5,\"y\":0.5,\"w\":0.1,\"h\":0.1,\"code\":0}]}";

        private readonly string _before = WebCustomLayoutStore.Json;
        private readonly WebControllerPlainHttpTests.LoopbackRun _run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly: false);
        private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };

        public WebControllerOtherSitesTests() => WebCustomLayoutStore.LoadFrom("[]");

        public void Dispose()
        {
            _http.Dispose();
            _run.Dispose();
            WebCustomLayoutStore.LoadFrom(_before);
        }

        private string Main => $"http://127.0.0.1:{_run.MainPort}";
        private string Plain => $"http://127.0.0.1:{_run.PlainPort}";
        private string Cookie => "PadForgeWebCode=" + _run.Code;

        private async Task<HttpResponseMessage> Send(HttpMethod how, string url, string origin, string forwarded = null, string cookie = null)
        {
            using var request = new HttpRequestMessage(how, url);
            if (how == HttpMethod.Post) request.Content = new StringContent(Pad, Encoding.UTF8, "text/plain");
            foreach (var (name, value) in new[] { ("Origin", origin), ("X-Forwarded-Host", forwarded), ("Cookie", cookie) })
                if (value != null) request.Headers.TryAddWithoutValidation(name, value);
            return await _http.SendAsync(request);
        }

        /// <summary>Whether a controller's socket opens.</summary>
        private static async Task<bool> Opens(string address, string origin, string forwarded = null, string cookie = null)
        {
            using var socket = new ClientWebSocket();
            foreach (var (name, value) in new[] { ("Origin", origin), ("X-Forwarded-Host", forwarded), ("Cookie", cookie) })
                if (value != null) socket.Options.SetRequestHeader(name, value);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await socket.ConnectAsync(new Uri(address.Replace("http://", "ws://") + "/ws?type=xbox360&layout=xbox360&id=" + Guid.NewGuid().ToString("N")), limit.Token);
                return true;
            }
            catch (WebSocketException) { return false; }
        }

        /// <summary>A page in a sandboxed frame has the origin "null".</summary>
        [Theory]
        [InlineData("https://evil.example")]
        [InlineData("http://127.0.0.1.evil.example")]
        [InlineData("null")]
        public async Task APageOfAnotherSite_ChangesNothing_AndOpensNoController(string origin)
        {
            string kept = WebCustomLayoutStore.Upsert(Pad);
            string before = WebCustomLayoutStore.Json;
            using (var post = await Send(HttpMethod.Post, Main + "/api/custom-layouts", origin))
                Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
            using (var delete = await Send(HttpMethod.Delete, Main + "/api/custom-layouts?id=" + kept, origin))
                Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
            Assert.Equal(before, WebCustomLayoutStore.Json);
            Assert.False(await Opens(Main, origin));
        }

        /// <summary>PadForge's own page, a program that is no browser and so
        /// names no page, and a proxy in front of the address. The proxy can
        /// have another port, or give the request another Host and name the
        /// browser's in X-Forwarded-Host.</summary>
        [Theory]
        [InlineData("own", null)]
        [InlineData(null, null)]
        [InlineData("https://127.0.0.1", null)]
        [InlineData("https://pads.example", "pads.example")]
        [InlineData("https://pads.example:8443", "pads.example:8443, 10.0.0.2")]
        public async Task ItsOwnPages_AndAProxysOnes_Work(string origin, string forwarded)
        {
            if (origin == "own") origin = Main;
            using (var post = await Send(HttpMethod.Post, Main + "/api/custom-layouts", origin, forwarded))
                Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            Assert.Contains("\"Mine\"", WebCustomLayoutStore.Json);
            Assert.True(await Opens(Main, origin, forwarded));
        }

        /// <summary>A tunnel to the plain address has a name of its own. The
        /// access code has let the browser in, in a cookie no other site's
        /// page can make it send.</summary>
        [Fact]
        public async Task ThePlainAddress_TakesATunnelsPage()
        {
            using (var post = await Send(HttpMethod.Post, Plain + "/api/custom-layouts", "https://pads.example", cookie: Cookie))
                Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            Assert.True(await Opens(Plain, "https://pads.example", cookie: Cookie));
        }

        /// <summary>A pad past the limit is refused with a word of its own,
        /// which the page puts into a sentence.</summary>
        [Fact]
        public async Task APadTooMany_IsToldSo()
        {
            while (!WebCustomLayoutStore.IsFull) Assert.NotNull(WebCustomLayoutStore.Upsert(Pad));
            using (var post = await Send(HttpMethod.Post, Main + "/api/custom-layouts", Main))
                Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
            string page = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "custom_client.js");
            Assert.Contains("if (xhr.status === 409) { setStatus(\"No room for another pad. Delete one first\"); return; }", page);
        }
    }
}
