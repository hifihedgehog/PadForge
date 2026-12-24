using System.Text.RegularExpressions;

namespace PadForge.Tests
{
    /// <summary>
    /// The phone's menus page (#471). Its own script runs in Jint, as
    /// RemotePlayPageTests runs play.html's, on the feeds the PC sends while a
    /// finger holds a tile.
    /// </summary>
    public class WebMenusPageTests
    {
        /// <summary>The page, connected.</summary>
        private static PageScript Page()
        {
            string html = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "menus.html");
            string script = Assert.Single(Regex.Matches(html, @"<script>(.*?)</script>", RegexOptions.Singleline)).Groups[1].Value;
            return new PageScript().Run(Browser).Run(script).Run("sockets[0].readyState = 1; sockets[0].onopen({});");
        }

        // What of a browser the page uses beyond PageScript's. hear(layer) is a
        // feed: one grid, and while its layer is on a second one, which the
        // first one's second tile opens.
        private const string Browser = """
            var nodes = {}, sockets = [];
            document.getElementById = function (id) { return nodes[id] || (nodes[id] = document.body.appendChild(new Node())); };
            document.visibilityState = "visible";
            Node.prototype.querySelector = function (wanted) {
                var by = /^\[([a-z-]+)="([^"]*)"\]$/.exec(wanted);
                if (!by) throw new Error(wanted);
                return this.children.filter(function (c) { return c.getAttribute(by[1]) === by[2]; })[0] || null;
            };
            Node.prototype.setPointerCapture = function () { };
            var sessionStorage = { getItem: function () { return null; }, setItem: function () { }, removeItem: function () { } };
            var crypto = { randomUUID: function () { return "test"; } };
            var location = { protocol: "http:", host: "padforge.test" };
            function WebSocket(url) { this.url = url; this.readyState = 0; sockets.push(this); }
            WebSocket.CONNECTING = 0;
            WebSocket.OPEN = 1;
            WebSocket.prototype.close = function () { this.readyState = 3; };
            WebSocket.prototype.send = function (text) {
                var m = JSON.parse(text);
                said.push((m.down ? "down " : "up ") + m.menu + ":" + m.cell);
            };

            function hear(layer) {
                var first = { slot: 0, menu: 1, name: "First", count: 2, labels: true, cells: [{ i: 0, label: "Talk" }, { i: 1, label: "More" }] };
                var second = { slot: 0, menu: 2, name: "Second", count: 1, labels: true, cells: [{ i: 0, label: "Map" }] };
                if (layer) first.cells[1].open = 2;
                sockets[0].onmessage({ data: JSON.stringify({ type: "menus", state: "ok", slots: [0], pages: layer ? [first, second] : [first] }) });
            }
            function tile(cell) { return nodes.grid.querySelector('[data-cell="' + cell + '"]'); }
            function press(cell) { fire(tile(cell), "pointerdown", { pointerType: "touch", pointerId: 1, button: 0 }); }
            function shown() { return nodes.tabs.querySelector('[aria-selected="true"]').textContent; }
            """;

        /// <summary>The second tile's page comes and goes with its layer (#630).
        /// The first tile, held meanwhile, stays held until its finger lifts.</summary>
        [Fact]
        public void AHeldTileOutlivesAPageThatComesAndGoes()
        {
            var page = Page().Run("hear(false); press(0); var held = tile(0);");
            Assert.Equal("[\"down 1:0\"]", page.Json("news()"));
            foreach (string layer in new[] { "true", "false", "true" })
            {
                page.Run($"hear({layer})");
                Assert.True(page.Is("tile(0) === held && held.classList.contains('down')"));
                Assert.Equal("[]", page.Json("news()"));
            }
            page.Run("fire(held, 'pointerup')");
            Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
        }

        /// <summary>A tile whose cell opens a menu this phone shows turns the
        /// page to it (#630), and lets go with its own page. The feed that came
        /// last says whether it does.</summary>
        [Fact]
        public void ATileTurnsToThePageItOpens()
        {
            var page = Page().Run("hear(false); press(1);");
            Assert.Equal("First", page.Text("shown()"));
            page.Run("fire(tile(1), 'pointerup'); news(); hear(true); press(1);");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.Equal("Map", page.Text("tile(0).getAttribute('aria-label')"));
            Assert.Equal("[\"down 1:1\",\"up 1:1\"]", page.Json("news()"));

            page = Page().Run("hear(true); hear(false); press(1);");
            Assert.Equal("First", page.Text("shown()"));
            Assert.Equal("[\"down 1:1\"]", page.Json("news()"));
        }

        /// <summary>By keyboard the focus goes to the new page's tab, since the
        /// tile that had it is gone (#630).</summary>
        [Fact]
        public void ATurnedPageTakesTheFocusOfItsTile()
        {
            var page = Page().Run("hear(true); tile(1).focus(); fire(tile(1), 'keydown', { key: 'Enter' });");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.True(page.Is("document.activeElement === nodes.tabs.querySelector('[aria-selected=\"true\"]')"));
        }
    }
}
