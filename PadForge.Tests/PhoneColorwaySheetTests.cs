using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The colorways on the phone's start page (#574): the dots of
    /// the picked controller, and the sheet that lists every colorway it has.
    /// The page's whole script runs on a small stand-in for a browser, with
    /// the tiles of the page's own markup.</summary>
    [Collection("WpfApplicationSingleton")]
    public class PhoneColorwaySheetTests
    {
        private static readonly string Html = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "index.html").Replace("\r", "");

        // What the page needs of a browser beside PageScript's own.
        // came(picture) is a picture's answer, and answer(url, text) is the
        // server's, or end(url, 0) when none comes. see(picture, near) says
        // that a picture came near or left.
        private const string Browser = """
            function fits(node, part) {
                var wanted = /\.([\w-]+)|\[([\w-]+)(?:="([^"]*)")?\]/g, m;
                while ((m = wanted.exec(part))) {
                    if (m[1] && !node.classList.contains(m[1])) return false;
                    if (m[2] && (node.getAttribute(m[2]) === null || (m[3] !== undefined && node.getAttribute(m[2]) !== m[3]))) return false;
                }
                return true;
            }
            Node.prototype.querySelectorAll = function (selector) {
                var parts = selector.split(" "), found = [], own = parts.pop();
                function under(node) { for (var n = node.parentNode; n; n = n.parentNode) if (fits(n, parts[0])) return true; return false; }
                (function walk(node) { node.children.forEach(function (c) { if (fits(c, own) && (!parts.length || under(c))) found.push(c); walk(c); }); })(this);
                return found;
            };
            Node.prototype.querySelector = function (selector) { return this.querySelectorAll(selector)[0] || null; };
            Node.prototype.hasAttribute = function (name) { return this.getAttribute(name) !== null; };
            Node.prototype.scrollIntoView = function () { said.push("scrolled to " + this.children[0].textContent); };
            Object.defineProperties(Node.prototype, {
                firstChild: { get: function () { return this.children[0] || null; } },
                innerHTML: { set: function (html) { if (html !== "") throw new Error(html); this.children = []; } },
                tabIndex: { get: function () { return Number(this.getAttribute("tabindex")); }, set: function (at) { this.setAttribute("tabindex", at); } },
                src: { get: function () { return this.getAttribute("src") || ""; }, set: function (url) { this.setAttribute("src", url); this.complete = false; said.push("asked for " + url); } }
            });
            function Image() { return document.createElement("img"); }
            function came(picture) { picture.complete = true; picture.onload(); }

            var requests = [], localStorage = { kept: {}, getItem: function (k) { return this.kept.hasOwnProperty(k) ? this.kept[k] : null; }, setItem: function (k, v) { this.kept[k] = String(v); }, removeItem: function (k) { delete this.kept[k]; } };
            function XMLHttpRequest() { requests.push(this); }
            XMLHttpRequest.prototype = { open: function (how, url) { this.url = url; }, send: function () { } };
            function unanswered(url) { return requests.filter(function (r) { return r.url === url && r.status === undefined; }); }
            function end(url, status, text) {
                if (!unanswered(url).length) throw new Error("nobody asked for " + url);
                unanswered(url).forEach(function (r) {
                    r.status = status; r.responseText = text;
                    if (status && r.onload) r.onload();
                    if (r.onloadend) r.onloadend();
                });
            }
            function answer(url, text) { end(url, 200, text); }
            var location = {};
            window.innerHeight = 844; window.pageYOffset = 0; window.scrollTo = function () { };
            window.matchMedia = function () { return { matches: false }; };
            window.getComputedStyle = function () { return { position: "static" }; };

            var watched = [], watcher = null;
            window.IntersectionObserver = function (act) { watcher = act; };
            window.IntersectionObserver.prototype = {
                observe: function (node) { watched.push(node); },
                unobserve: function (node) { watched = watched.filter(function (w) { return w !== node; }); },
                disconnect: function () { watched = []; }
            };
            var IntersectionObserver = window.IntersectionObserver;
            function see(picture, near) { if (watched.indexOf(picture) >= 0) watcher([{ target: picture, isIntersecting: near }]); }

            var nodes = {};
            function make(id, parent) { var n = nodes[id] = (parent || document.body).appendChild(new Node({ left: 0, top: 0, width: 350, height: 600 })); n.id = id; return n; }
            document.getElementById = function (id) { return nodes[id] || null; };
            function tile(grid, key, href, layout, name) {
                var t = nodes[grid].appendChild(new Node()); t.className = "lay"; t.setAttribute("data-key", key); t.setAttribute("data-href", href);
                if (layout) { var box = t.appendChild(new Node()); box.className = "preview"; box.setAttribute("data-layout", layout); }
                var words = t.appendChild(new Node()); words.className = "name"; words.textContent = name;
            }

            // A dialog as browsers have them. It closes itself at the Escape key.
            function modal(dialog) {
                dialog.showModal = function () { this.setAttribute("open", ""); };
                dialog.close = function () { this.removeAttribute("open"); fire(this, "close", {}, true); };
            }
            function press(key) {
                var e = fire(document.activeElement, "keydown", { key: key });
                if (key === "Escape" && nodes.sheet.close && nodes.sheet.hasAttribute("open")) nodes.sheet.close();
                return e.defaultPrevented;
            }
            function tap(node) { node.focus(); fire(node, "click"); }
            function pick(key) { tap(document.querySelector('[data-key="' + key + '"]')); }
            function shots() { return nodes.sheetList.querySelectorAll(".shot"); }
            function nameOf(shot) { return shot.children[1].textContent; }
            function shot(name) { return shots().filter(function (s) { return nameOf(s) === name; })[0]; }
            function dots() { return nodes.colorwayDots.children; }
            function pictureOf(key) { var all = document.querySelector('[data-layout="' + key + '"]').children; return all.length === 1 ? all[0].src : all.length + " pictures"; }
            function picked(part) { return part.querySelectorAll('[aria-pressed="true"]').map(function (n) { return n.getAttribute("data-finish"); }).join(); }
            // The sheet's tiles in rows of three, each group below its heading.
            function layOut() {
                var top = 0;
                nodes.sheetList.children.forEach(function (group) {
                    top += 40;
                    group.children[1].children.forEach(function (s, i) { s.at = { left: 110 * (i % 3), top: top + 140 * Math.floor(i / 3), width: 100, height: 130 }; });
                    top += 140 * Math.ceil(group.children[1].children.length / 3);
                });
            }
            """;

        private const string List = """
            {"xboxseries":{"dots":[{"id":"","name":"Carbon Black","color":"#1b1f26"},{"id":"Robot","name":"Robot White","color":"#f3f5f8"}],"groups":[
              {"name":"Colors","colorways":[{"id":"Aqua","name":"Aqua Shift","picture":"colorways/a"},{"id":"","name":"Carbon Black","picture":"colorways/own"},{"id":"Robot","name":"Robot White","picture":"colorways/robot"},{"id":"Volt","name":"Volt","picture":"colorways/volt"},{"id":"Zest","name":"Zest","picture":"colorways/zest"}]},
              {"name":"Special Editions","colorways":[{"id":"Halo","name":"Halo Infinite","picture":"colorways/halo"},{"id":"Sonic","name":"Sonic the Hedgehog","picture":"colorways/sonic"}]},
              {"name":"Your Colorways","colorways":[{"id":"mine-0123456789","name":"Mine","picture":"colorways/mine"}]}]},
             "xbox360":{"dots":[{"id":"","name":"White","color":"#f3f5f8"},{"id":"WLG","name":"WLG","color":"#25242b"}],"groups":[
              {"name":"Colors","colorways":[{"id":"","name":"White","picture":"colorways/white"},{"id":"WLG","name":"WLG","picture":"colorways/wlg"}]}]},
             "ds3":{"dots":[],"groups":[{"name":"Colors","colorways":[{"id":"","name":"Standard","picture":"colorways/ds3"}]}]}}
            """;

        /// <summary>The page as it stands once its script has started.</summary>
        /// <param name="list">What the server says of the colorways, or null
        /// while it has not answered.</param>
        /// <param name="before">Runs before the page's script does.</param>
        private static PageScript Open(string list, string before = "")
        {
            string Text(object value) => JsonSerializer.Serialize(value);
            string inside = Regex.Match(Html, "<dialog id=\"sheet\".*?</dialog>", RegexOptions.Singleline).Value;
            var ids = Regex.Matches(Html, " id=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToList();
            Assert.Contains("sheetList", ids);
            var page = new PageScript("home_client.js").Run(Browser)
                .Run(string.Concat(ids.Select(id => $"make({Text(id)}{(id != "sheet" && inside.Contains($" id=\"{id}\"", StringComparison.Ordinal) ? ", nodes.sheet" : "")});")))
                .Run("modal(nodes.sheet); nodes.colorwaySection.hidden = true; nodes.moreGrid.hidden = true;");
            foreach (string grid in new[] { "layoutGrid", "moreGrid" })
            {
                string tiles = Regex.Match(Html, $"<div id=\"{grid}\"[^>]*>(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
                var found = Regex.Matches(tiles, "data-key=\"([^\"]+)\" data-href=\"([^\"]+)\">(?:\\s*<span class=\"preview\" data-layout=\"([^\"]+)\"></span>)?.*?<span class=\"name\">([^<]+)</span>", RegexOptions.Singleline);
                Assert.NotEmpty(found);
                foreach (Match m in found) page.Run($"tile({Text(grid)}, {Text(m.Groups[1].Value)}, {Text(m.Groups[2].Value)}, {Text(m.Groups[3].Value)}, {Text(m.Groups[4].Value)});");
            }
            page.Run(before).Run("fire(document, 'DOMContentLoaded'); answer('/api/custom-layouts', '[]');");
            return list == null ? page : page.Run("answer('/api/colorways', " + Text(list) + ");");
        }

        private static string Said(PageScript page) => page.Text("news().join(', ')");
        private static string Names(PageScript page) => page.Text("shots().map(nameOf).join(', ')");
        private static string Focused(PageScript page) => page.Text("shots().indexOf(document.activeElement) < 0 ? document.activeElement.id : nameOf(document.activeElement)");

        /// <summary>The picked controller's plain colors are one tap away, and
        /// one more button leads to all of its colorways. A controller whose
        /// dots are all it has needs no button, and a page that draws none has
        /// no colorways.</summary>
        [Fact]
        public void TheDotsStandUnderTheTiles_WithAWayToAllColorways()
        {
            var page = Open(null);
            Assert.True(page.Is("nodes.colorwaySection.hidden"));
            page.Run("answer('/api/colorways', " + JsonSerializer.Serialize(List) + ");");
            Assert.False(page.Is("nodes.colorwaySection.hidden"));
            Assert.Equal("Carbon Black, Robot White", page.Text("dots().map(function (d) { return d.getAttribute('aria-label'); }).join(', ')"));
            Assert.Equal("#1b1f26, #f3f5f8", page.Text("dots().map(function (d) { return d.children[0].style.background; }).join(', ')"));
            Assert.Equal((false, "Colors (5), Special Editions (2), Your Colorways (1)", "Carbon Black"),
                (page.Is("nodes.allButton.hidden"), page.Text("nodes.allSummary.textContent"), page.Text("nodes.colorwayName.textContent")));

            page.Run("pick('xbox360');");
            Assert.Equal((2, true, "White"), ((int)page.Number("dots().length"), page.Is("nodes.allButton.hidden"), page.Text("nodes.colorwayName.textContent")));
            foreach (string none in new[] { "touchpad", "ds3" })
            {
                page.Run($"pick('{none}');");
                Assert.True(page.Is("nodes.colorwaySection.hidden"), none);
            }
            page.Run("pick('xboxseries');");
            Assert.False(page.Is("nodes.colorwaySection.hidden"));
        }

        /// <summary>The tiles ask for their pictures once the list has come,
        /// which names the address of each as it is now, and the ones under
        /// More Layouts once that is open. A file the user changed has another
        /// address, and its tile alone asks again. When no list comes the
        /// server still draws the colorway, and the next pick asks for the
        /// list again.</summary>
        [Fact]
        public void TheTilesAskForTheirPicturesOnceTheListHasCome()
        {
            var page = Open(null);
            page.Run("tap(nodes.moreButton);");
            Assert.Equal("", Said(page));
            page.Run("tap(nodes.moreButton); answer('/api/colorways', " + JsonSerializer.Serialize(List) + ");");
            Assert.Equal("asked for /img/colorways/own, asked for /img/colorways/dualsense.png, asked for /img/colorways/switchpro.png", Said(page));
            page.Run("tap(nodes.moreButton);");
            string more = Said(page);
            Assert.StartsWith("asked for /img/colorways/white, asked for ", more);
            Assert.Contains("asked for /img/colorways/ds3, ", more);
            Assert.Equal(PhoneHomePageTests.Layouts().Count - 3, more.Split(", ").Length);

            page.Run("tap(nodes.allButton); tap(shot('Mine')); news(); tap(nodes.allButton); answer('/api/colorways', " + JsonSerializer.Serialize(List.Replace("colorways/mine", "colorways/mine-again")) + ");");
            Assert.Equal("asked for /img/colorways/mine-again", Said(page));

            string kept = page.Run("tap(nodes.continueButton);").Json("localStorage.kept");
            var alone = Open(null, "localStorage.kept = " + kept + ";");
            alone.Run("pick('dualsense'); pick('xboxseries'); end('/api/colorways', 0);");
            Assert.Equal("asked for /img/colorways/xboxseries.png?finish=mine-0123456789, asked for /img/colorways/dualsense.png, asked for /img/colorways/switchpro.png", Said(alone));
            Assert.Equal(0, alone.Number("unanswered('/api/colorways').length"));
            alone.Run("pick('dualsense'); answer('/api/colorways', " + JsonSerializer.Serialize(List) + ");");
            Assert.Equal("asked for /img/colorways/mine", Said(alone));
        }

        /// <summary>A dot shows its colorway on the controller's tile with one
        /// small picture. The one there stays until the new one has come, and
        /// the last of several quick taps wins.</summary>
        [Fact]
        public void ADotShowsItsColorwayOnTheTile()
        {
            var page = Open(List);
            page.Run("document.querySelectorAll('.preview').forEach(function (box) { box.innerHTML = ''; }); news();");
            page.Run("var made = []; var makes = document.createElement; document.createElement = function (kind) { var n = makes(kind); if (kind === 'img') made.push(n); return n; };");
            page.Run("tap(dots()[1]);");
            Assert.Equal("asked for /img/colorways/robot", Said(page));
            Assert.Equal(("Robot White", "Robot", "0 pictures"), (page.Text("nodes.colorwayName.textContent"), page.Text("picked(nodes.colorwayDots)"), page.Text("pictureOf('xboxseries')")));
            page.Run("came(made[0]);");
            Assert.Equal("/img/colorways/robot", page.Text("pictureOf('xboxseries')"));

            page.Run("tap(dots()[0]); tap(dots()[1]); tap(dots()[0]);");
            Assert.Equal("asked for /img/colorways/own, asked for /img/colorways/robot, asked for /img/colorways/own", Said(page));
            page.Run("came(made[3]); came(made[2]);");
            Assert.Equal("/img/colorways/own", page.Text("pictureOf('xboxseries')"));
        }

        /// <summary>The sheet lists every colorway under the headings and in
        /// the order of the server. A picture is asked for when its tile comes
        /// near, and one whose tile has left again before it came is let
        /// go.</summary>
        [Fact]
        public void TheSheetListsEveryColorway_AndLoadsWhatIsNear()
        {
            var page = Open(List).Run("tap(dots()[1]); news(); tap(nodes.allButton);");
            Assert.True(page.Is("nodes.sheet.hasAttribute('open')"));
            Assert.Equal("Xbox Series X|S Colorways", page.Text("nodes.sheetTitle.textContent"));
            Assert.Equal("Colors, Special Editions, Your Colorways", page.Text("nodes.sheetList.children.map(function (g) { return g.children[0].textContent; }).join(', ')"));
            Assert.True(page.Is("nodes.sheetList.children.every(function (g) { return g.getAttribute('aria-labelledby') === g.children[0].id && g.children[0].id; })"));
            Assert.Equal("Aqua Shift, Carbon Black, Robot White, Volt, Zest, Halo Infinite, Sonic the Hedgehog, Mine", Names(page));
            Assert.Equal(("Robot", "Robot White"), (page.Text("picked(nodes.sheetList)"), Focused(page)));

            Assert.Equal("", Said(page));
            page.Run("see(shots()[0].children[0], true); see(shots()[1].children[0], true); see(shots()[1].children[0], false); came(shots()[0].children[0]); see(shots()[0].children[0], false); see(shots()[1].children[0], true);");
            Assert.Equal("asked for /img/colorways/a, asked for /img/colorways/own, asked for /img/colorways/own", Said(page));
            Assert.Equal(("/img/colorways/a", "in"), (page.Text("shots()[0].children[0].src"), page.Text("shots()[0].children[0].className")));

            // A heading's button goes to it, and the Tab key into its group.
            Assert.Equal("Colors, Special Editions, Your Colorways", page.Text("nodes.sheetJumps.children.map(function (j) { return j.textContent; }).join(', ')"));
            page.Run("tap(nodes.sheetJumps.children[1]);");
            Assert.Equal("scrolled to Special Editions", Said(page));
            Assert.Equal("Halo Infinite", page.Text("nodes.sheetList.querySelectorAll('[tabindex=\"0\"]').map(nameOf).join(', ')"));
        }

        /// <summary>The arrow keys walk the tiles as they lie, past a heading
        /// too, and Home and End go to the ends. One tile takes the Tab
        /// key.</summary>
        [Fact]
        public void TheArrowKeysWalkTheSheet()
        {
            var page = Open(List).Run("tap(nodes.allButton); layOut();");
            Assert.Equal("Carbon Black", Focused(page));
            foreach (var (key, name) in new[]
                     {
                         ("ArrowRight", "Robot White"), ("ArrowDown", "Zest"), ("ArrowDown", "Sonic the Hedgehog"), ("ArrowDown", "Mine"), ("ArrowDown", "Mine"), ("ArrowRight", "Mine"),
                         ("ArrowUp", "Halo Infinite"), ("ArrowUp", "Volt"), ("ArrowUp", "Aqua Shift"), ("ArrowUp", "Aqua Shift"), ("ArrowLeft", "Aqua Shift"), ("End", "Mine"), ("Home", "Aqua Shift"),
                     })
            {
                Assert.True(page.Is($"press('{key}')"), key + " scrolls the page");
                Assert.Equal((key, name, name), (key, Focused(page), page.Text("nodes.sheetList.querySelectorAll('[tabindex=\"0\"]').map(nameOf).join(', ')")));
            }
            Assert.False(page.Is("press('a')"));
            // The keys alone pick nothing.
            Assert.Equal("Carbon Black", page.Text("nodes.sheetList.querySelectorAll('[aria-pressed=\"true\"]').map(nameOf).join(', ')"));
            page.Run("nodes.sheetClose.focus();");
            Assert.False(page.Is("press('End')"));
            Assert.Equal("sheetClose", Focused(page));
        }

        /// <summary>A pick closes the sheet. The close button, the Escape key
        /// and a tap beside the sheet do so without one. The focus goes back
        /// to the button that opened it.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void APickClosesTheSheet_AndSoDoTheWaysOut(bool dialogs)
        {
            // A phone from before 2022 has neither dialogs nor a way to tell
            // what is in view. It has the sheet all the same.
            var page = Open(List, dialogs ? "" : "delete nodes.sheet.showModal; delete nodes.sheet.close; window.IntersectionObserver = undefined;");
            (bool, string, string) State() => (page.Is("nodes.sheet.hasAttribute('open')"), page.Text("nodes.colorwayName.textContent"), Focused(page));
            page.Run("news(); tap(nodes.allButton);");
            Assert.Equal((true, "Carbon Black", "Carbon Black"), State());
            Assert.Equal(dialogs ? 0 : 8, page.Number("news().length"));
            page.Run("tap(shot('Sonic the Hedgehog'));");
            Assert.Equal((false, "Sonic the Hedgehog", "allButton"), State());
            Assert.Equal("", page.Text("picked(nodes.colorwayDots)"));
            Assert.Equal("asked for /img/colorways/sonic", Said(page));

            foreach (string way in new[] { "tap(nodes.sheetClose);", "press('Escape');", "fire(nodes.sheet, 'click');" })
            {
                page.Run("tap(nodes.allButton);");
                Assert.Equal((true, "Sonic the Hedgehog", "Sonic the Hedgehog"), State());
                page.Run("fire(nodes.sheetList, 'click');");
                Assert.True(page.Is("nodes.sheet.hasAttribute('open')"));
                page.Run(way);
                Assert.Equal((false, "Sonic the Hedgehog", "allButton"), State());
            }
        }

        /// <summary>Each controller keeps the colorway picked on it, and
        /// Continue opens the page in it. A colorway that is gone the next
        /// time is none.</summary>
        [Fact]
        public void EachControllerKeepsItsColorway()
        {
            var page = Open(List).Run("tap(nodes.allButton); tap(shot('Mine')); pick('xbox360'); tap(dots()[1]); pick('xboxseries'); tap(nodes.continueButton);");
            Assert.Equal("/controller.html?layout=xboxseries&finish=mine-0123456789", page.Text("location.href"));
            string kept = page.Json("localStorage.kept");

            var again = Open(List, "localStorage.kept = " + kept + ";");
            Assert.StartsWith("asked for /img/colorways/mine, ", Said(again));
            Assert.Equal("Mine", again.Text("nodes.colorwayName.textContent"));
            again.Run("pick('xbox360');");
            Assert.Equal("WLG", again.Text("nodes.colorwayName.textContent"));

            var gone = Open(List.Replace("mine-0123456789", "mine-9876543210"), "localStorage.kept = " + kept + ";");
            Assert.Equal("Carbon Black", gone.Text("nodes.colorwayName.textContent"));
            gone.Run("tap(nodes.continueButton);");
            Assert.Equal("/controller.html?layout=xboxseries", gone.Text("location.href"));
        }

        /// <summary>What a page of PadForge 7.1 offered, by layout: the ID the
        /// phone kept and the colorway's name.</summary>
        private static readonly (string Layout, string[] Colorways)[] Of71 =
        {
            ("xbox360", new[] { "=Standard", "WLG=WLG" }),
            ("xboxseries", new[] { "=Robot White", "Carbon=Carbon Black", "DeepPink=Deep Pink", "ElectricVolt=Electric Volt", "PulseRed=Pulse Red", "ShockBlue=Shock Blue", "WLG=WLG" }),
            ("ds4", new[] { "=Jet Black", "GlacierWhite=Glacier White", "Gold=Gold", "MagmaRed=Magma Red", "MidnightBlue=Midnight Blue" }),
            ("dualsense", new[] { "=White", "CosmicRed=Cosmic Red", "GalacticPurple=Galactic Purple", "Midnight=Midnight Black", "NovaPink=Nova Pink", "StarlightBlue=Starlight Blue", "WLG=WLG" }),
        };

        /// <summary>A phone that last had a page of PadForge 7.1 open finds
        /// its controller in the colorway it had there, each in a picture of
        /// its own.</summary>
        [Fact]
        public async Task APhoneFrom71KeepsItsColorway()
        {
            using var site = new WebColorwayTests.Site();
            string list = await site.Text("/api/colorways");
            foreach (var (layout, colorways) in Of71)
            {
                var pictures = new HashSet<string>();
                foreach (string[] colorway in colorways.Select(c => c.Split('=')))
                {
                    string last = JsonSerializer.Serialize(new { key = layout, finish = colorway[0], name = "The Controller" });
                    var page = Open(list, $"localStorage.kept = {{ padforge_last_layout: {JsonSerializer.Serialize(last)} }};");
                    Assert.Equal((layout, colorway[1]), (layout, page.Text("nodes.colorwayName.textContent")));
                    page.Run("tap(nodes.continueButton);");
                    string address = page.Text("location.href");
                    var drawn = await site.Json(address.Replace("/controller.html?layout=", "/api/layout?type="));
                    Assert.True(pictures.Add(Convert.ToBase64String(await site.Picture(drawn.GetProperty("basePath").GetString()))), $"{layout} in {colorway[1]} shows another colorway");
                }
            }
        }

        /// <summary>The user can add a colorway while the page is open. The
        /// sheet asks for the list again as it opens, and shows what came
        /// without moving. When nothing is left to pick it closes.</summary>
        [Fact]
        public void TheSheetShowsAListThatChanged()
        {
            var page = Open(List).Run("tap(nodes.allButton); nodes.sheetList.scrollTop = 90; var first = shots()[0];");
            Assert.Equal(1, page.Number("unanswered('/api/colorways').length"));
            page.Run("answer('/api/colorways', " + JsonSerializer.Serialize(List) + ");");
            Assert.True(page.Is("shots()[0] === first"));

            page.Run("press('Escape'); tap(nodes.allButton); nodes.sheetList.scrollTop = 90; answer('/api/colorways', " + JsonSerializer.Serialize(List.Replace("\"Mine\"", "\"Mine, the newer\"")) + ");");
            Assert.EndsWith("Sonic the Hedgehog, Mine, the newer", Names(page));
            Assert.Equal(90, page.Number("nodes.sheetList.scrollTop"));
            Assert.Equal("Carbon Black", Focused(page));

            page.Run("press('Escape'); tap(nodes.allButton); var fewer = " + List + "; fewer.xboxseries = fewer.ds3; answer('/api/colorways', JSON.stringify(fewer));");
            Assert.Equal((false, true), (page.Is("nodes.sheet.hasAttribute('open')"), page.Is("nodes.colorwaySection.hidden")));
        }

        /// <summary>What the server says fills the page for each controller:
        /// its dots, its sheet and its tile's picture.</summary>
        [Fact]
        public async Task TheServersListFillsThePage()
        {
            using var site = new WebColorwayTests.Site();
            site.Add("Mine", Colors.Red);
            string list = await site.Text("/api/colorways");
            var page = Open(list);
            string script = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "home_client.js");
            int sheets = 0;
            foreach (var layout in JsonDocument.Parse(list).RootElement.EnumerateObject())
            {
                page.Run($"pick('{layout.Name}');");
                string[] Each(JsonElement of, string what) => of.EnumerateArray().Select(c => c.GetProperty(what).GetString()).ToArray();
                var groups = layout.Value.GetProperty("groups").EnumerateArray().ToList();
                var all = groups.SelectMany(g => Each(g.GetProperty("colorways"), "name")).ToList();
                string[] dots = Each(layout.Value.GetProperty("dots"), "name");
                Assert.Equal(dots, JsonSerializer.Deserialize<string[]>(page.Json("dots().map(function (d) { return d.title; })")));
                Assert.Equal((layout.Name, all.Count < 2), (layout.Name, page.Is("nodes.colorwaySection.hidden")));
                if (all.Count < 2) continue;
                Assert.Equal((layout.Name, all.Count == dots.Length), (layout.Name, page.Is("nodes.allButton.hidden")));
                // The names and the colorways are the server's alone.
                foreach (var c in groups.SelectMany(g => g.GetProperty("colorways").EnumerateArray()))
                    foreach (string own in new[] { c.GetProperty("name").GetString(), c.GetProperty("id").GetString() })
                        Assert.False(own.Length > 0 && (script.Contains($"\"{own}\"", StringComparison.Ordinal) || script.Contains($"'{own}'", StringComparison.Ordinal)), own + " stands in the page's script");
                if (all.Count == dots.Length) continue;
                sheets++;
                page.Run("tap(nodes.allButton);");
                Assert.Equal(groups.Select(g => g.GetProperty("name").GetString()), JsonSerializer.Deserialize<string[]>(page.Json("nodes.sheetList.children.map(function (g) { return g.children[0].textContent; })")));
                Assert.Equal(all, JsonSerializer.Deserialize<string[]>(page.Json("shots().map(nameOf)")));
                page.Run("news(); tap(shots()[shots().length - 1]);");
                Assert.Equal("asked for /img/" + Each(groups[^1].GetProperty("colorways"), "picture")[^1], Said(page));
            }
            Assert.True(sheets > 0, "the controller with a file of the user's has no sheet");
        }

        /// <summary>What the markup says to a screen reader.</summary>
        [Fact]
        public void TheSheetHasItsNamesForAScreenReader()
        {
            Assert.Contains("<dialog id=\"sheet\" class=\"sheet\" aria-modal=\"true\" aria-labelledby=\"sheetTitle\">", Html);
            Assert.Matches("<h2 id=\"sheetTitle\"", Html);
            Assert.Matches("<button id=\"sheetClose\"[^>]* aria-label=\"Close\">", Html);
            Assert.Matches("<button id=\"allButton\"[^>]* aria-haspopup=\"dialog\">", Html);
            Assert.Matches("<span id=\"colorwayName\"[^>]* aria-live=\"polite\">", Html);
            Assert.Matches("<div id=\"colorwayDots\"[^>]* role=\"group\" aria-labelledby=\"colorwayHeading\">", Html);
        }
    }
}
