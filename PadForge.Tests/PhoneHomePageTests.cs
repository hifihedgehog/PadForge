using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Jint;
using PadForge.Common.Shells;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The phone's home page (#574, board WebController): the layout this
    /// phone used last is one button, four common layouts sit under it, and
    /// the rest open under More Layouts. Every card of the old grid is a tile
    /// that opens the page it opened, and the page's script stores and reads
    /// its pick with care. The script's pure functions run in Jint, as the
    /// touchpad page's do. The colorways have tests of their own
    /// (<see cref="WebColorwayTests"/>, <see cref="PhoneColorwaySheetTests"/>).
    /// </summary>
    public class PhoneHomePageTests
    {
        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        private static string Web(params string[] parts)
            => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "PadForge.App", "WebAssets" }.Concat(parts).ToArray()));

        // The data-key values of one grid, in order. A tile holds no div, so the
        // grid's markup ends at the first closing div.
        private static string[] Keys(string html, string gridId)
        {
            var grid = Regex.Match(html, "<div id=\"" + gridId + "\"[^>]*>(.*?)</div>", RegexOptions.Singleline);
            Assert.True(grid.Success, gridId + " is missing");
            return Regex.Matches(grid.Groups[1].Value, "data-key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        }

        // The server's layouts and the folders of their art, read the way
        // BrowserGamepadForwardingTests reads _targetInputMap.
        internal static Dictionary<string, string> Layouts()
            => Defs().Cast<object>().ToDictionary(def => Of<string>(def, "TypeKey"), def => Of<string>(def, "Folder"));

        private static Array Defs()
        {
            var field = typeof(WebControllerServer).GetField("LayoutDefs", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(field);
            return (Array)field.GetValue(null);
        }

        private static T Of<T>(object def, string field) => (T)def.GetType().GetField(field).GetValue(def);

        // The page script with its start line swapped for an export, run in Jint
        // as TouchpadConnectionLifetimeTests runs touchpad.html.
        private const string StartLine = "    document.addEventListener(\"DOMContentLoaded\", start);";
        private const string ExportLine = "    window.homeTest = { list: function (all) { listed = all; }, pictureOf: pictureOf, continueHref: continueHref, parseLast: parseLast, parseColorways: parseColorways, lastRecord: lastRecord, summaryText: summaryText };";

        // What /api/colorways says of two controllers, a file of the user's
        // among one's colorways.
        private const string List = """
            window.homeTest.list({
                xboxseries: { dots: [], groups: [
                    { name: "Colors", colorways: [{ id: "", name: "Carbon Black", picture: "colorways/xboxseries.png?v=1" }, { id: "Robot", name: "Robot White", picture: "colorways/xboxseries.png?finish=Robot&v=1" }] },
                    { name: "Your Colorways", colorways: [{ id: "mine-0123456789", name: "Mine", picture: "colorways/xboxseries.png?finish=mine-0123456789&v=2" }] }] },
                xbox360: { dots: [], groups: [{ name: "Colors", colorways: [{ id: "", name: "White", picture: "a" }, { id: "WLG", name: "WLG", picture: "b" }] }] }
            });
            """;

        private static Jint.Engine PageScript()
        {
            string source = Web("js", "home_client.js");
            Assert.Single(Regex.Matches(source, Regex.Escape(StartLine)));
            var engine = new Jint.Engine(o => { o.TimeoutInterval(TimeSpan.FromSeconds(5)); o.MaxStatements(100_000); });
            engine.Execute("var window = {}; var document = {};");
            engine.Execute(source.Replace(StartLine, ExportLine), "home_client.js");
            return engine;
        }

        private static string Js(Jint.Engine engine, string expression) => engine.Evaluate(expression).ToString();

        // A CSS rule's body. The newline and the brace keep ".go" off ".go-name".
        private static string Rule(string html, string selector)
        {
            var m = Regex.Match(html, @"\n\s*" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
            Assert.True(m.Success, selector + " has no rule");
            return m.Groups[1].Value;
        }

        [Fact]
        public void TheFourCommonLayoutsComeFirstAndTheRestFoldUnderMore()
        {
            string html = Web("index.html");
            Assert.Equal(new[] { "xboxseries", "dualsense", "switchpro", "touchpad" }, Keys(html, "layoutGrid"));
            Assert.Equal(new[] { "xbox360", "xboxone", "ds4", "dualsenseedge", "ds3", "switch2pro", "steamdeck", "steamcontroller", "steamcontroller2", "gamepad", "menus", "build" },
                Keys(html, "moreGrid"));
            Assert.Matches("<div id=\"moreGrid\" class=\"grid\" hidden>", html);
        }

        [Fact]
        public void EveryTileOpensThePageItsCardOpened()
        {
            string html = Web("index.html");
            var pairs = Regex.Matches(html, "data-key=\"([^\"]+)\" data-href=\"([^\"]+)\"")
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            foreach (string layout in new[] { "xboxseries", "dualsense", "switchpro", "xbox360", "xboxone", "ds4", "dualsenseedge", "ds3", "switch2pro", "steamdeck", "steamcontroller", "steamcontroller2" })
                Assert.Equal("/controller.html?layout=" + layout, pairs[layout]);
            Assert.Equal("/touchpad.html", pairs["touchpad"]);
            Assert.Equal("/gamepad.html", pairs["gamepad"]);
            Assert.Equal("/menus.html", pairs["menus"]);
            Assert.Equal("/custom.html?id=new", pairs["build"]);
            Assert.Equal(16, pairs.Count);
        }

        [Fact]
        public void EveryControllerTileIsALayoutTheServerDraws()
        {
            string html = Web("index.html");
            var served = Layouts();
            var tiles = Regex.Matches(html, "data-key=\"([^\"]+)\" data-href=\"/controller.html\\?layout=([^\"]+)\">\\s*<span class=\"preview\" data-layout=\"([^\"]+)\"");
            // Every layout has its tile, so a phone can pick each one.
            Assert.Equal(served.Keys.OrderBy(k => k), tiles.Select(t => t.Groups[1].Value).OrderBy(k => k));
            foreach (Match tile in tiles)
            {
                Assert.Equal(tile.Groups[1].Value, tile.Groups[2].Value);
                Assert.Equal(tile.Groups[1].Value, tile.Groups[3].Value);
                Assert.True(served.ContainsKey(tile.Groups[1].Value), tile.Groups[1].Value + " is no layout the server draws");
            }
        }

        /// <summary>A page can ask for every colorway the program offers for
        /// its controller, and for WLG where its pictures are.</summary>
        [Fact]
        public async Task EachLayoutNamesTheColorwaysOfItsController()
        {
            using var run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly: true);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var wrong = new List<string>();
            foreach (object def in Defs())
            {
                string key = Of<string>(def, "TypeKey"), folder = Of<string>(def, "Folder");
                var offered = ColorwayChoices.For2D(ColorwayChoices.FamilyOf(folder), folder).Where(c => !c.IsOwn).Select(c => c.Id);
                if (File.Exists(Path.Combine(RepoRoot(), "PadForge.App", Path.ChangeExtension(Of<string>(def, "BasePath"), null) + "_WLG.png"))) offered = offered.Append("WLG");
                var layout = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{run.MainPort}/api/layout?type={key}")).RootElement;
                string has = Listed(offered), names = Listed(layout.GetProperty("finishes").EnumerateArray().Select(finish => finish.GetString()));
                if (names != has) wrong.Add($"{key} names [{names}] and the program has [{has}]");
            }
            Assert.True(wrong.Count == 0, string.Join(". ", wrong));

            static string Listed(IEnumerable<string> finishes) => string.Join(", ", finishes.OrderBy(finish => finish, StringComparer.Ordinal));
        }

        [Fact]
        public void ContinueGoesWhereTheCardsWent()
        {
            var page = PageScript();
            string Href(string href, string key, string finish)
                => Js(page, $"window.homeTest.continueHref({JsonSerializer.Serialize(href)}, {JsonSerializer.Serialize(key)}, {JsonSerializer.Serialize(finish)})");
            // The choice this phone kept goes along before the list has come.
            Assert.Equal("/controller.html?layout=xboxseries&finish=Robot", Href("/controller.html?layout=xboxseries", "xboxseries", "Robot"));
            page.Execute(List);
            Assert.Equal("/controller.html?layout=xboxseries&finish=Robot", Href("/controller.html?layout=xboxseries", "xboxseries", "Robot"));
            Assert.Equal("/controller.html?layout=xboxseries&finish=mine-0123456789", Href("/controller.html?layout=xboxseries", "xboxseries", "mine-0123456789"));
            Assert.Equal("/controller.html?layout=xboxseries", Href("/controller.html?layout=xboxseries", "xboxseries", ""));
            Assert.Equal("/controller.html?layout=xboxseries", Href("/controller.html?layout=xboxseries", "xboxseries", "Gold"));
            Assert.Equal("/controller.html?layout=ds3", Href("/controller.html?layout=ds3", "ds3", "Gold"));
            Assert.Equal("/controller.html?layout=xbox360&finish=WLG", Href("/controller.html?layout=xbox360", "xbox360", "WLG"));
            Assert.Equal("/touchpad.html", Href("/touchpad.html", "touchpad", "WLG"));
            Assert.Equal("/custom.html?id=a1b2", Href("/custom.html?id=a1b2", "custom:a1b2", ""));
        }

        [Fact]
        public void TheStoredPickIsReadWithCare()
        {
            var page = PageScript();
            foreach (string junk in new[] { "null", "\"\"", "\"junk\"", "\"[1]\"", "'{\"key\":\"\"}'" })
                Assert.Equal("null", Js(page, "JSON.stringify(window.homeTest.parseLast(" + junk + "))"));
            Assert.Equal("{\"key\":\"ds4\",\"finish\":\"Gold\",\"name\":\"DualShock 4\"}",
                Js(page, "JSON.stringify(window.homeTest.parseLast('{\"key\":\"ds4\",\"finish\":\"Gold\",\"name\":\"DualShock 4\"}'))"));
            Assert.Equal("{\"key\":\"ds4\",\"finish\":\"\",\"name\":\"\"}",
                Js(page, "JSON.stringify(window.homeTest.parseLast('{\"key\":\"ds4\",\"finish\":7,\"name\":5}'))"));
            Assert.Equal("null", Js(page, "JSON.stringify(window.homeTest.lastRecord(\"build\", \"\", \"Build Your Own\"))"));
            Assert.Equal("{\"key\":\"ds4\",\"finish\":\"Gold\",\"name\":\"DualShock 4\"}",
                Js(page, "window.homeTest.lastRecord(\"ds4\", \"Gold\", \"DualShock 4\")"));
            page.Execute(List);
            Assert.Equal("{\"key\":\"xboxseries\",\"finish\":\"\",\"name\":\"Xbox Series X|S\"}",
                Js(page, "window.homeTest.lastRecord(\"xboxseries\", \"Bogus\", \"Xbox Series X|S\")"));
            Assert.Equal("{\"key\":\"xboxseries\",\"finish\":\"Robot\",\"name\":\"Xbox Series X|S\"}",
                Js(page, "window.homeTest.lastRecord(\"xboxseries\", \"Robot\", \"Xbox Series X|S\")"));
            Assert.Single(Regex.Matches(Web("js", "home_client.js"), Regex.Escape("localStorage.setItem(LAST_KEY")));
        }

        /// <summary>The colorway of each controller is kept by its layout.
        /// What is no such list reads as none.</summary>
        [Fact]
        public void TheColorwayOfEachControllerIsReadWithCare()
        {
            var page = PageScript();
            foreach (string junk in new[] { "null", "\"\"", "\"junk\"", "\"7\"", "\"null\"", "'{\"ds4\":7}'" })
                Assert.Equal("{}", Js(page, "JSON.stringify(window.homeTest.parseColorways(" + junk + "))"));
            Assert.Equal("{\"ds4\":\"Gold\",\"xbox360\":\"\"}",
                Js(page, "JSON.stringify(window.homeTest.parseColorways('{\"ds4\":\"Gold\",\"xbox360\":\"\",\"dualsense\":{}}'))"));
        }

        [Fact]
        public void TheMoreLineNamesTheFirstFourAndCountsTheRest()
        {
            string html = Web("index.html");
            var more = Regex.Match(html, "<div id=\"moreGrid\"[^>]*>(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
            var names = Regex.Matches(more, "<span class=\"name\">([^<]+)</span>").Select(m => m.Groups[1].Value).ToArray();
            Assert.Equal(12, names.Length);
            var page = PageScript();
            string line = Js(page, "window.homeTest.summaryText(" + JsonSerializer.Serialize(names) + ")");
            Assert.Equal("Xbox 360, Xbox One, DualShock 4, DualSense Edge and 8 more", line);
            Assert.Equal("A, B", Js(page, "window.homeTest.summaryText([\"A\", \"B\"])"));
            Assert.Contains("id=\"moreSummary\" class=\"more-summary\">" + line + "</span>", html);
        }

        [Fact]
        public void TheNameFieldKeepsItsRules()
        {
            string html = Web("index.html");
            var field = Regex.Match(html, "<input id=\"viewerName\"[^>]*>").Value;
            Assert.Contains("maxlength=\"" + WebControllerServer.MaxViewerNameLength + "\"", field);
            Assert.Contains("autocomplete=\"nickname\"", field);
            Assert.Contains("placeholder=\"Shown to the streamer\"", field);
            string home = Web("js", "home_client.js");
            Assert.Contains("var NAME_KEY = \"padforge_viewer_name\";", home);
            Assert.Contains("localStorage.setItem(NAME_KEY, input.value.trim())", home);
        }

        [Fact]
        public void ThePageShowsTheAppsOwnIcon()
        {
            Assert.Equal("Resources/PadForge-icon.png", WebControllerServer.HomeMarkPath);
            Assert.Contains("src=\"/img/Resources/PadForge-icon.png\"", Web("index.html"));
            string server = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "Services", "WebControllerServer.cs"));
            int load = server.IndexOf("private static Dictionary<string, byte[]> LoadImageCache()", StringComparison.Ordinal);
            int end = server.IndexOf("return cache;", load, StringComparison.Ordinal);
            Assert.True(load > 0 && end > load);
            Assert.Contains("Load(HomeMarkPath);", server.Substring(load, end - load));
            Assert.Contains("<Resource Include=\"Resources\\PadForge-icon.png\" />",
                File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "PadForge.App.csproj")));
        }

        /// <summary>A tile shows one small picture that the server makes. Its
        /// address is the list's once that has come, which a browser
        /// keeps.</summary>
        [Fact]
        public void ATileShowsTheServersSmallPicture()
        {
            var page = PageScript();
            string Picture(string key, string finish) => Js(page, $"window.homeTest.pictureOf('{key}', '{finish}')");
            Assert.Equal("/img/colorways/xboxseries.png", Picture("xboxseries", ""));
            Assert.Equal("/img/colorways/xboxseries.png?finish=Robot", Picture("xboxseries", "Robot"));
            page.Execute(List);
            Assert.Equal("/img/colorways/xboxseries.png?v=1", Picture("xboxseries", ""));
            Assert.Equal("/img/colorways/xboxseries.png?finish=mine-0123456789&v=2", Picture("xboxseries", "mine-0123456789"));
            // A colorway the list does not have.
            Assert.Equal("/img/colorways/ds3.png?finish=Gold", Picture("ds3", "Gold"));
        }

        [Fact]
        public void EveryTouchTargetIsAtLeast44Pixels()
        {
            string html = Web("index.html");
            Assert.Contains("width: 44px;", Rule(html, ".dotb"));
            Assert.Contains("height: 44px;", Rule(html, ".dotb"));
            Assert.Contains("min-height: 64px;", Rule(html, ".go"));
            Assert.Contains("min-height: 118px;", Rule(html, ".lay"));
            Assert.Contains("min-height: 52px;", Rule(html, ".more"));
            Assert.Contains("height: 46px;", Rule(html, ".field input"));
            Assert.Contains("width: 44px; height: 44px;", Rule(html, ".sheet-close"));
            Assert.Contains("min-height: 44px;", Rule(html, ".jump"));
            Assert.Contains("--field-height: 80px;", Rule(html, ".shot"));
        }
    }
}
