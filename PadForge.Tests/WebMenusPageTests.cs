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

        // What of a browser the page uses beyond PageScript's. An element that
        // is taken out has no parent, and the focus it had falls to the body.
        // hear(layer) is a feed: one grid, and while its layer is on a second
        // one, which the first one's second tile opens.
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
            (function (text) {
                Object.defineProperty(Node.prototype, "textContent", { get: text.get, set: function (words) {
                    if (this.children.length && this.contains(document.activeElement)) document.activeElement = document.body;
                    this.children.forEach(function (c) { c.parentNode = null; });
                    text.set.call(this, words);
                } });
            })(Object.getOwnPropertyDescriptor(Node.prototype, "textContent"));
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

            function pages(layer) {
                var first = { slot: 0, number: 1, menu: 1, name: "First", count: 2, labels: true, cells: [{ i: 0, label: "Talk" }, { i: 1, label: "More" }] };
                var second = { slot: 0, number: 1, menu: 2, name: "Second", count: 1, labels: true, cells: [{ i: 0, label: "Map" }] };
                if (layer) first.cells[1].open = 2;
                return layer ? [first, second] : [first];
            }
            function tell(pages) { sockets[0].onmessage({ data: JSON.stringify({ type: "menus", state: "ok", slots: [1], pages: pages }) }); }
            function hear(layer) { tell(pages(layer)); }
            var third = { slot: 0, number: 1, menu: 3, name: "Third", count: 0, labels: true, cells: [] };
            function tile(cell) { return nodes.grid.querySelector('[data-cell="' + cell + '"]'); }
            function press(cell, finger) { fire(tile(cell), "pointerdown", { pointerType: "touch", pointerId: finger || 1, button: 0 }); }
            function lift(node, finger) { fire(node, "pointerup", { pointerType: "touch", pointerId: finger || 1, button: 0 }); }
            function shown() { return nodes.tabs.querySelector('[aria-selected="true"]').textContent; }
            function tap(name) { fire(nodes.tabs.children.filter(function (t) { return t.textContent === name; })[0], "click"); }
            function tabHasFocus() { return document.activeElement === nodes.tabs.querySelector('[aria-selected="true"]'); }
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
            page.Run("lift(held)");
            Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
        }

        /// <summary>The finger alone lets go of its tile: as it lifts, as the
        /// browser takes it, and as it comes down elsewhere after a lift the
        /// page never heard of. A key or the focus does not.</summary>
        [Theory]
        [InlineData("lift(tile(0))", "[\"up 1:0\"]")]
        [InlineData("fire(tile(0), 'pointercancel', { pointerId: 1 })", "[\"up 1:0\"]")]
        [InlineData("fire(tile(0), 'lostpointercapture', { pointerId: 1 })", "[\"up 1:0\"]")]
        [InlineData("press(1)", "[\"up 1:0\",\"down 1:1\"]")]
        [InlineData("lift(tile(0), 2)", "[]")]
        [InlineData("fire(tile(0), 'keyup', { key: ' ' })", "[]")]
        [InlineData("fire(tile(0), 'blur', {}, true)", "[]")]
        public void ATileLetsGoWithItsFinger(string then, string told)
        {
            var page = Page().Run("hear(false); press(0); news(); " + then);
            Assert.Equal(told, page.Json("news()"));
            Assert.Equal(told == "[]", page.Is("tile(0).classList.contains('down')"));
        }

        /// <summary>A tile may be what holds a page's layer on (#630). Its
        /// finger goes on holding it when another finger opens that page, and
        /// the lift counts on the page that is there by then, on the tile that
        /// is gone, or on the whole document, as browsers send it.</summary>
        [Theory]
        [InlineData("lift(tile(0))")]
        [InlineData("lift(held)")]
        [InlineData("fire(held, 'pointercancel', { pointerId: 1 })")]
        [InlineData("lift(document)")]
        [InlineData("fire(document, 'pointercancel', { pointerId: 1 })")]
        public void AHeldTileOutlivesThePageAnotherFingerTurns(string lifts)
        {
            var page = Page().Run("hear(false); press(0); var held = tile(0); hear(true); news(); press(1, 2);");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.Equal("[\"down 1:1\",\"up 1:1\"]", page.Json("news()"));

            // The tile that is gone loses its pointer, and the other finger
            // lifts. Neither lets go of it.
            page.Run("fire(held, 'lostpointercapture', { pointerId: 1 }); lift(tile(0), 2); hear(true);");
            Assert.Equal("[]", page.Json("news()"));

            // After a lapse the PC hears of it again, off screen or not.
            const string Resync = "sockets[0].onmessage({ data: '{\"type\":\"resync\"}' });";
            page.Run(Resync);
            Assert.Equal("[\"down 1:0\"]", page.Json("news()"));
            page.Run(lifts);
            Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
            page.Run("lift(held);" + Resync);
            Assert.Equal("[]", page.Json("news()"));
        }

        /// <summary>A tab turns the page under a held tile too, and the tile
        /// shows its press when its page is back. Of two fingers on one tile
        /// the later one holds it, so a tap frees a tile whose lift never
        /// came.</summary>
        [Fact]
        public void AHeldTileOutlivesATab_AndShowsItsPressOnItsPage()
        {
            var page = Page().Run("hear(true); press(0); news(); tap('Second');");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.Equal("[]", page.Json("news()"));
            page.Run("tap('First')");
            Assert.True(page.Is("tile(0).classList.contains('down') && !tile(1).classList.contains('down')"));
            page.Run("press(0, 2); lift(tile(0));");
            Assert.Equal("[]", page.Json("news()"));
            page.Run("lift(tile(0), 2)");
            Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
            Assert.False(page.Is("tile(0).classList.contains('down')"));
        }

        /// <summary>A held tile lets go once its page is gone, or has other
        /// cells, on screen or not.</summary>
        [Theory]
        [InlineData("tell([pages(true)[1]])")]
        [InlineData("var changed = pages(true); changed[0].cells[0].label = 'Listen'; tell(changed)")]
        public void AHeldTileLetsGo_WhenThePcTakesItsPageAway(string feed)
        {
            foreach (string turn in new[] { "", "tap('Second'); " })
            {
                var page = Page().Run("hear(true); press(0); news(); " + turn);
                Assert.Equal("[]", page.Json("news()"));
                page.Run(feed);
                Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
            }
        }

        /// <summary>A key holds the tile that has the focus. It lets go with its
        /// page, since the tile no longer hears the key come up.</summary>
        [Fact]
        public void ATileAKeyHolds_LetsGoWithItsPage()
        {
            var page = Page().Run("hear(true); tile(0).focus(); fire(tile(0), 'keydown', { key: ' ' });");
            Assert.Equal("[\"down 1:0\"]", page.Json("news()"));
            page.Run("lift(tile(0)); tap('Second');");
            Assert.Equal("[\"up 1:0\"]", page.Json("news()"));
        }

        /// <summary>The PC turns a page's layer on with one tile, and the phone
        /// hears of the page a moment later. A tile pressed in between opens it
        /// then, lifted or not. One that a finger holds may be that layer's
        /// switch itself, so it goes with the lift, and one that a key holds
        /// goes with its page.</summary>
        [Theory]
        [InlineData("press(1); lift(more);", "[\"down 1:1\",\"up 1:1\"]", "[]")]
        [InlineData("press(1);", "[\"down 1:1\"]", "[\"up 1:1\"]")]
        [InlineData("more.focus(); fire(more, 'keydown', { key: ' ' });", "[\"down 1:1\",\"up 1:1\"]", "[]")]
        public void ATilePressedJustBeforeItsPageComes_TurnsToIt(string presses, string told, string atTheLift)
        {
            var page = Page().Run("hear(false); var more = tile(1); " + presses + " advance(150); hear(true);");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.Equal(told, page.Json("news()"));
            page.Run("lift(more);");
            Assert.Equal(atTheLift, page.Json("news()"));
        }

        /// <summary>Not when the press is long over, or when another tile or a
        /// tab came after it.</summary>
        [Theory]
        [InlineData("advance(500); hear(true);")]
        [InlineData("press(0, 2); hear(true);")]
        [InlineData("tap('Third'); tell(pages(true).concat(third)); tap('First');")]
        public void ATilePressedBeforeItsPageComes_TurnsNoPageLater(string then)
        {
            var page = Page().Run("tell(pages(false).concat(third)); press(1); lift(tile(1)); " + then);
            Assert.Equal("First", page.Text("shown()"));
            page.Run("press(1);");
            Assert.Equal("Second", page.Text("shown()"));
        }

        /// <summary>A tile whose cell opens a menu this phone shows turns the
        /// page to it (#630), and lets go with its own page. The feed that came
        /// last says whether it does.</summary>
        [Fact]
        public void ATileTurnsToThePageItOpens()
        {
            var page = Page().Run("hear(false); press(1);");
            Assert.Equal("First", page.Text("shown()"));
            page.Run("lift(tile(1)); news(); advance(500); hear(true); press(1);");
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
            Assert.True(page.Is("tabHasFocus()"));
        }

        /// <summary>It stays on its tab when a feed changes a tile, and in the
        /// tabs when it changes those.</summary>
        [Fact]
        public void AFeedLeavesTheFocusInTheTabs()
        {
            var page = Page().Run("hear(true); tap('Second'); var tab = nodes.tabs.children[1]; tab.focus();");
            Assert.True(page.Is("tabHasFocus()"));
            page.Run("var changed = pages(true); changed[0].cells[0].on = true; tell(changed);");
            Assert.True(page.Is("tabHasFocus() && document.activeElement === tab"));
            page.Run("tell(changed.concat(third))");
            Assert.True(page.Is("tabHasFocus()"));
            Assert.Equal("Second", page.Text("shown()"));
            page.Run("tell([changed[0], third])");
            Assert.True(page.Is("tabHasFocus()"));
            Assert.Equal("First", page.Text("shown()"));
        }

        /// <summary>The page numbers slots as the PC names them, and a press
        /// still goes to the slot's index.</summary>
        [Fact]
        public void ThePageShowsTheNumbersPadForgeShows()
        {
            const string Feed = "function two(all) { sockets[0].onmessage({ data: JSON.stringify("
                + "{ type: 'menus', state: all.length ? 'ok' : 'empty', slots: [1, 2], pages: all }) }); }"
                + "var here = pages(false)[0], there = pages(false)[0]; here.slot = 5; there.slot = 3; there.number = 2;";
            var page = Page().Run(Feed + "two([here, there]);");
            Assert.Equal("Slots 1, 2", page.Text("nodes.slots.textContent"));
            Assert.Equal("[\"Slot 1 \u00b7 First\",\"Slot 2 \u00b7 First\"]",
                page.Json("nodes.tabs.children.map(function (t) { return t.textContent; })"));

            page.Run("two([]);");
            Assert.StartsWith("Under Macros & Menus for slot 1 or 2, turn on Show on Web Controller",
                page.Text("nodes.emptyText.textContent"));
        }

        /// <summary>A finger's press has no focus to hand on.</summary>
        [Fact]
        public void ATouchThatTurnsThePage_MovesNoFocus()
        {
            var page = Page().Run("hear(true); press(1);");
            Assert.Equal("Second", page.Text("shown()"));
            Assert.True(page.Is("document.activeElement === document.body"));
        }
    }
}
