using System;
using System.Text.RegularExpressions;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The controller pages in a browser that keeps nothing for them, as one
    /// does whose user blocks cookies and site data. The first look at its
    /// storage throws there. Each page still opens its line to the PC, under a
    /// name that it has for this visit alone. The one reload that three of them
    /// ask for as they open is left out, since nothing could say that it was
    /// done.
    /// </summary>
    public class WebPagesWithoutStorageTests
    {
        // What of a browser the pages use beyond PageScript's. The page was
        // opened from a link.
        private const string Browser = """
            var nodes = {}, sockets = [], requests = [], reloads = 0, names = 0;
            document.getElementById = function (id) { return nodes[id] || (nodes[id] = document.body.appendChild(new Node({ left: 0, top: 0, width: 800, height: 400 }))); };
            performance.getEntriesByType = function () { return [{ type: "navigate" }]; };
            var location = { protocol: "https:", host: "padforge.test", pathname: "/", search: "?id=p1", reload: function () { reloads++; } };
            var crypto = { randomUUID: function () { return "name" + ++names; } };
            var console = { log: function () { }, error: function () { } };
            function URLSearchParams(text) { this.get = function (name) { var found = new RegExp("[?&]" + name + "=([^&]*)").exec(text); return found && found[1]; }; }
            function XMLHttpRequest() { requests.push(this); }
            XMLHttpRequest.prototype = { open: function () { }, send: function () { } };
            function WebSocket(url) { this.url = url; this.readyState = 0; sockets.push(this); }
            WebSocket.CONNECTING = 0;
            WebSocket.OPEN = 1;
            function Storage(kept) { this.kept = kept || {}; }
            Storage.prototype = {
                getItem: function (k) { return this.kept.hasOwnProperty(k) ? this.kept[k] : null; },
                setItem: function (k, v) { this.kept[k] = String(v); },
                removeItem: function (k) { delete this.kept[k]; }
            };
            function opens() { return sockets.length === 1 ? /[?&]id=(name\d+)/.exec(sockets[0].url)[1] : sockets.length + " lines"; }
            """;

        /// <summary>The page as it is once the PC has answered what it asks
        /// for.</summary>
        /// <param name="storage">Runs before the page's scripts do.</param>
        private static PageScript Open(string page, string storage)
        {
            bool custom = page == "custom_client.js";
            var open = new PageScript(custom ? ["pad_fit.js", "pad_widgets.js"] : []).Run(Browser).Run(storage);
            if (page.EndsWith(".html", StringComparison.Ordinal))
                return open.Run(Assert.Single(Regex.Matches(ExtrasPageTests.RepoText("PadForge.App", "WebAssets", page), "<script>(.*?)</script>", RegexOptions.Singleline)).Groups[1].Value);
            string answer = custom ? """[{"id":"p1","name":"Mine","widgets":[]}]""" : """{"baseWidth":1000,"baseHeight":600,"overlays":[],"zones":{}}""";
            return open.Run(ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", page))
                .Run("fire(document, 'DOMContentLoaded'); requests[0].status = 200; requests[0].responseText = '" + answer + "'; requests[0].onload();");
        }

        public static TheoryData<string, string> Refusals()
        {
            var all = new TheoryData<string, string>();
            foreach (string page in new[] { "controller_client.js", "custom_client.js", "menus.html", "touchpad.html" })
                foreach (string storage in new[]
                         {
                             // Chromium, Firefox and Safari with site data blocked.
                             "Object.defineProperty(globalThis, 'sessionStorage', { get: function () { throw new Error('The operation is insecure.'); } });",
                             // An app that shows the page and has storage off.
                             "var sessionStorage = null;",
                             // A storage without room, as an older Safari has for a private page.
                             "var sessionStorage = new Storage(); sessionStorage.setItem = function () { throw new Error('The quota has been exceeded.'); };",
                         })
                    all.Add(page, storage);
            return all;
        }

        [Theory]
        [MemberData(nameof(Refusals))]
        public void APage_OpensItsLineAnyway(string page, string storage)
        {
            var open = Open(page, storage);
            Assert.Equal("name1", open.Text("opens()"));
            Assert.Equal(0, open.Number("reloads"));
        }

        /// <summary>With a storage, a page reloads once when it is opened and has
        /// one name for as long as its tab is there. The mark that it leaves ends the
        /// reloads, also where a browser does not tell a reload from a visit. The
        /// custom pad's page needs no reload.</summary>
        [Theory]
        [InlineData("controller_client.js", 1)]
        [InlineData("custom_client.js", 0)]
        [InlineData("menus.html", 1)]
        [InlineData("touchpad.html", 1)]
        public void WithStorage_APageReloadsOnceAndKeepsItsName(string page, int reloads)
        {
            var first = Open(page, "var sessionStorage = new Storage();");
            Assert.Equal(reloads, first.Number("reloads"));
            string name = first.Text("opens()"), kept = first.Json("sessionStorage.kept");
            foreach (string visit in new[] { "reload", "navigate" })
            {
                var second = Open(page, "names = 7; performance.getEntriesByType = function () { return [{ type: '" + visit + "' }]; }; var sessionStorage = new Storage(" + kept + ");");
                Assert.Equal((0, name), (second.Number("reloads"), second.Text("opens()")));
            }
        }
    }
}
