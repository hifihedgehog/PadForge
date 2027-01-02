using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;
using PadForge.Models2D;
using PadForge.Resources.Strings;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The colorways on the web controller's pages (#555, #574). A
    /// page asks for any colorway its controller has, the user's own files
    /// among them. The server puts a picture together when the first browser
    /// asks for it and says how long it holds, and gives the start page the
    /// list with its names, its headings and a small picture of each.</summary>
    [Collection("WpfApplicationSingleton")]
    public class WebColorwayTests
    {
        // The Switch 2 Pro Controller, whose flat picture takes any colorway.
        private const string Type = "switch2pro", Family = "Switch2Pro", Body = "2DModels/SWITCH2PRO/NSwitch2Pro_base.png";

        /// <summary>The server on loopback with the program's pictures, and
        /// with no colorway files but the ones a test adds.</summary>
        internal sealed class Site : IDisposable
        {
            internal readonly WebControllerPlainHttpTests.LoopbackRun Run;
            private readonly string _files = ColorwayTests.TempFolder();
            private readonly List<UserShells.Entry> _before = UserShells.SaveRegistry();
            private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(2) };

            internal Site(bool localOnly = true)
            {
                UserShells.LoadRegistry(null);
                Run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly);
                // The server of a test is made without its pictures.
                const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                try
                {
                    PageRenderDump.SetResourceAssembly(typeof(App).Assembly);
                    typeof(WebControllerServer).GetField("_imageCache", hidden).SetValue(Run.Server, typeof(WebControllerServer).GetMethod("LoadImageCache", hidden).Invoke(null, null));
                }
                finally { PageRenderDump.SetResourceAssembly(null); }
            }

            public void Dispose()
            {
                Run.Dispose();
                _http.Dispose();
                UserShells.LoadRegistry(_before);
                ColorwayTests.Drop(_files);
            }

            /// <summary>How many pictures the server has put together.</summary>
            internal int Made => Run.Server.Pictures.Made;

            /// <summary>Adds a colorway file of the user's, or writes it
            /// anew, and gives the id a slot stores for it.</summary>
            internal string Add(string name, Color shell, string family = Family)
            {
                var mine = ColorwayTests.Mine(name, family);
                mine.Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase) { ["shell"] = shell };
                return Id(ColorwayTests.Write(_files, name + ".pfshell", mine));
            }

            internal string Id(string path) => UserShells.Register(path, out _).Id;
            internal string PathOf(string file) => Path.Combine(_files, file);
            /// <summary>What every path of a file added here holds.</summary>
            internal string FolderName => Path.GetFileName(_files);

            internal Task<HttpResponseMessage> Ask(string path, string etag = null, int port = 0, string cookie = null)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{(port == 0 ? Run.MainPort : port)}{path}");
                if (etag != null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                if (cookie != null) request.Headers.Add("Cookie", "PadForgeWebCode=" + cookie);
                return _http.SendAsync(request);
            }

            internal async Task<string> Text(string path)
            {
                using var answer = await Ask(path);
                Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
                return await answer.Content.ReadAsStringAsync();
            }

            internal async Task<JsonElement> Json(string path) => JsonDocument.Parse(await Text(path)).RootElement;

            internal Task<JsonElement> List() => Json("/api/colorways");

            internal Task<JsonElement> Layout(string type, string finish) => Json($"/api/layout?type={type}&finish={Uri.EscapeDataString(finish ?? string.Empty)}");

            /// <summary>The addresses of a layout's pictures, the controller
            /// first. A part without a picture has none.</summary>
            internal async Task<string[]> Art(string type, string finish) => Addresses(await Layout(type, finish));

            internal async Task<byte[]> Picture(string address)
            {
                using var answer = await Ask("/img/" + address);
                Assert.Equal((address, HttpStatusCode.OK, "image/png"), (address, answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
                return await answer.Content.ReadAsByteArrayAsync();
            }
        }

        internal static string[] Addresses(JsonElement layout)
            => layout.GetProperty("overlays").EnumerateArray().Select(o => o.GetProperty("image").GetString())
                .Prepend(layout.GetProperty("basePath").GetString()).Where(address => !address.EndsWith('/')).ToArray();

        private static IEnumerable<(string Heading, string Id, string Name, string Picture)> Colorways(JsonElement layout)
            => from heading in layout.GetProperty("groups").EnumerateArray()
               from c in heading.GetProperty("colorways").EnumerateArray()
               select (heading.GetProperty("name").GetString(), c.GetProperty("id").GetString(), c.GetProperty("name").GetString(), c.GetProperty("picture").GetString());

        private static byte[] Pixels(byte[] png, out int width, out int height)
        {
            var picture = new FormatConvertedBitmap(BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
            (width, height) = (picture.PixelWidth, picture.PixelHeight);
            var pixels = new byte[width * height * 4];
            picture.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        /// <summary>The share of what a picture shows that is clearly red,
        /// green or blue.</summary>
        private static double Share(byte[] png, Color color)
        {
            byte[] pixels = Pixels(png, out _, out _);
            int strong = color.R == 255 ? 2 : color.G == 255 ? 1 : 0, shown = 0, of = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < 128) continue;
                shown++;
                if (pixels[i + strong] > 60 + Math.Max(pixels[i + (strong + 1) % 3], pixels[i + (strong + 2) % 3])) of++;
            }
            return of / (double)shown;
        }

        private static readonly Color Red = Color.FromRgb(255, 0, 0), Lime = Color.FromRgb(0, 255, 0), Blue = Color.FromRgb(0, 0, 255);

        // ─────────────────────────────────────────────
        //  What a page can ask for
        // ─────────────────────────────────────────────

        /// <summary>A file of the user's is a colorway like any other. The
        /// pictures that change with it have an address with its number, and
        /// the rest are the files of the art.</summary>
        [Fact]
        public async Task APageShowsAFileOfTheUsers()
        {
            using var site = new Site();
            string look = site.Add("Mine", Red), id = WebControllerServer.PageIdOf(look);
            Assert.Matches("^mine-[0-9a-f]{10}$", id);

            string[] plain = await site.Art(Type, null), mine = await site.Art(Type, id);
            Assert.Equal(plain.Length, mine.Length);
            var changed = plain.Zip(mine).Where(p => p.First != p.Second).Select(p => p.First.Split('?')[0]).ToHashSet();
            Assert.Contains(Body, changed);
            Assert.Equal(plain.Select(address => address.Split('?')[0]).Where(address => FlatPicture.Has("SWITCH2PRO", Path.GetFileName(address))).ToHashSet(), changed);
            Assert.All(mine, address => Assert.Equal(changed.Contains(address.Split('?')[0]), address.Contains("finish=" + id, StringComparison.Ordinal)));
            // The id a slot stores for the same file asks for it too.
            Assert.Equal(mine, await site.Art(Type, look));

            Assert.InRange(Share(await site.Picture(plain[0]), Red), 0, 0.02);
            Assert.InRange(Share(await site.Picture(mine[0]), Red), 0.2, 1);
        }

        /// <summary>A colorway the controller does not have shows the plain
        /// controller: a name nobody knows, a file that is gone, and another
        /// controller's colorway.</summary>
        [Fact]
        public async Task AnUnknownColorwayIsThePlainController()
        {
            using var site = new Site();
            string gone = WebControllerServer.PageIdOf(site.Add("Gone", Red)), other = WebControllerServer.PageIdOf(site.Add("Other", Red, "DualSense"));
            UserShells.Unregister(ShellCatalog.FilePrefix + site.PathOf("Gone.pfshell"));
            byte[] file = await site.Picture(Body);
            foreach (string id in new[] { "Nothing", gone, other, "CosmicRed", "file:C:\\away.pfshell" })
            {
                Assert.Equal((await site.Layout(Type, null)).GetRawText(), (await site.Layout(Type, id)).GetRawText());
                Assert.Equal(file, await site.Picture(Body + "?finish=" + Uri.EscapeDataString(id)));
                Assert.Equal(await site.Picture("colorways/switch2pro.png"), await site.Picture("colorways/switch2pro.png?finish=" + Uri.EscapeDataString(id)));
            }
            using var none = await site.Ask("/img/colorways/nothing.png");
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        /// <summary>WLG is a finish of the web pages alone. It has a picture
        /// of its own for each part, in the places of the art it was drawn
        /// over, and no other colorway changes that.</summary>
        [Fact]
        public async Task WlgHasItsOwnPicturesAndPlaces()
        {
            using var site = new Site();
            Assert.Equal(new[] { "DualSense", "XBOX360", "XBOXSERIES" }, WlgLayouts.ByFolder.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var (folder, wlg) in WlgLayouts.ByFolder)
            {
                string type = InputService.WebLayoutFor(folder);
                var layout = await site.Layout(type, "WLG");
                string[] art = Addresses(layout);
                Assert.All(art, address => Assert.EndsWith("_WLG.png", address.Split('?')[0]));
                Assert.Equal(wlg.Overlays.Select(o => o.ImageFile).Where(f => !string.IsNullOrEmpty(f)).Prepend(Path.GetFileName(wlg.BasePath)),
                    art.Select(address => Path.GetFileName(address.Split('?')[0])));
                Assert.Equal((wlg.Width, wlg.Height), (layout.GetProperty("baseWidth").GetInt32(), layout.GetProperty("baseHeight").GetInt32()));
                foreach (string address in art) Assert.NotEmpty(await site.Picture(address));
                // The start page shows the controller in it.
                Assert.NotEqual(await site.Picture($"colorways/{type}.png"), await site.Picture($"colorways/{type}.png?finish=WLG"));
            }
        }

        // ─────────────────────────────────────────────
        //  How long a picture holds
        // ─────────────────────────────────────────────

        /// <summary>Nothing is put together before a browser asks for it, and
        /// then once, also when several ask at a time.</summary>
        [Fact]
        public async Task APictureIsMadeWhenItIsAskedFor_AndOnce()
        {
            using var site = new Site();
            string id = WebControllerServer.PageIdOf(site.Add("Mine", Red));
            string body = (await site.Art(Type, id))[0];
            await site.List();
            foreach (string address in await site.Art(Type, null)) await site.Picture(address);
            Assert.Equal(0, site.Made);

            byte[][] got = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => site.Picture(body)));
            Assert.Equal(1, site.Made);
            Assert.All(got, picture => Assert.Equal(got[0], picture));
            await site.Picture(body);
            Assert.Equal(1, site.Made);
        }

        /// <summary>The address in the layout names the picture's mark, so a
        /// browser keeps the picture for good. One that asks without the mark
        /// asks again each time, and is told that what it has still
        /// holds.</summary>
        [Fact]
        public async Task ABrowserKeepsAPictureForAsLongAsItHolds()
        {
            using var site = new Site();
            string id = WebControllerServer.PageIdOf(site.Add("Mine", Red));
            string small = Colorways((await site.List()).GetProperty(Type)).Single(c => c.Id == id).Picture;
            foreach (string address in new[] { (await site.Art(Type, id))[0], (await site.Art(Type, null))[0], (await site.Art("dualsense", "CosmicRed"))[0], (await site.Art("xboxone", "PulseRed"))[0], small })
            {
                string etag;
                using (var first = await site.Ask("/img/" + address))
                {
                    Assert.Equal((address, TimeSpan.FromDays(365), true, false), (address, first.Headers.CacheControl.MaxAge, first.Headers.CacheControl.Private, first.Headers.CacheControl.NoCache));
                    etag = first.Headers.ETag.ToString();
                }
                using (var again = await site.Ask("/img/" + address, etag))
                {
                    Assert.Equal((address, HttpStatusCode.NotModified), (address, again.StatusCode));
                    Assert.Empty(await again.Content.ReadAsByteArrayAsync());
                }
                using var other = await site.Ask("/img/" + address, "\"another\"");
                Assert.Equal((address, HttpStatusCode.OK), (address, other.StatusCode));

                // The same picture under an address without its mark, or with
                // the one of another PadForge.
                foreach (string loose in new[] { Regex.Replace(address, "[?&]v=[^&]*", string.Empty), address[..^1] + (address[^1] == '0' ? '1' : '0') })
                {
                    using var asked = await site.Ask("/img/" + loose);
                    Assert.Equal((loose, (TimeSpan?)null, true, etag), (loose, asked.Headers.CacheControl.MaxAge, asked.Headers.CacheControl.NoCache, asked.Headers.ETag.ToString()));
                    using var kept = await site.Ask("/img/" + loose, etag);
                    Assert.Equal((loose, HttpStatusCode.NotModified), (loose, kept.StatusCode));
                }
            }
        }

        /// <summary>A file the user changes shows at once: its pictures have
        /// other addresses then, in the layout and in the list. The ones of
        /// another file stay.</summary>
        [Fact]
        public async Task AChangedFileShowsAtOnce()
        {
            using var site = new Site();
            string id = WebControllerServer.PageIdOf(site.Add("Mine", Red)), other = WebControllerServer.PageIdOf(site.Add("Other", Lime));
            async Task<(string Body, string Small)> Addressed(string colorway)
                => ((await site.Art(Type, colorway))[0], Colorways((await site.List()).GetProperty(Type)).Single(c => c.Id == colorway).Picture);
            var (body, small) = await Addressed(id);
            var beside = await Addressed(other);
            Assert.InRange(Share(await site.Picture(body), Red), 0.2, 1);
            Assert.InRange(Share(await site.Picture(small), Red), 0.2, 1);

            site.Add("Mine", Blue);
            var (newBody, newSmall) = await Addressed(id);
            Assert.NotEqual(body, newBody);
            Assert.NotEqual(small, newSmall);
            Assert.Equal(beside, await Addressed(other));
            foreach (string address in new[] { newBody, newSmall, body, small })
            {
                byte[] picture = await site.Picture(address);
                Assert.InRange(Share(picture, Blue), 0.2, 1);
                Assert.Equal(0, Share(picture, Red));
            }
        }

        // ─────────────────────────────────────────────
        //  The list
        // ─────────────────────────────────────────────

        /// <summary>The start page gets the names, the headings and the order
        /// of the program, and the dots are some of the same colorways. Every
        /// controller is in the list, also one with one look alone. A file
        /// that cannot be read is not.</summary>
        [Fact]
        public async Task TheListIsTheProgramsOwn()
        {
            using var site = new Site();
            site.Add("zebra", Red);
            site.Add("Apple", Lime);
            site.Add("Pad 10", Lime);
            site.Add("Pad 9", Lime);
            File.WriteAllText(site.PathOf("broken.pfshell"), "no colorway");
            UserShells.Register(site.PathOf("broken.pfshell"), out _);

            var list = await site.List();
            // Standard comes first and the user's own ones last. Between them
            // stands what the program brings for the controller.
            var shown = Colorways(list.GetProperty(Type)).Select(c => (c.Heading, c.Name)).ToList();
            var builtIn = shown.Where(c => c.Heading != "Your Colorways").ToList();
            Assert.Equal(("Colors", "Standard"), builtIn[0]);
            Assert.Equal(builtIn.Concat(new[] { ("Your Colorways", "Apple"), ("Your Colorways", "Pad 9"), ("Your Colorways", "Pad 10"), ("Your Colorways", "zebra") }), shown);

            var types = PhoneHomePageTests.Layouts();
            Assert.Equal(types.Keys.OrderBy(t => t, StringComparer.Ordinal), list.EnumerateObject().Select(layout => layout.Name).OrderBy(t => t, StringComparer.Ordinal));
            foreach (var (type, folder) in types)
            {
                string family = ColorwayChoices.FamilyOf(folder);
                var wanted = ColorwayChoices.For2D(family, folder).Where(c => c.Fault == ShellFault.None)
                    .Select(c => (Heading: c.Group, Id: c.IsOwn ? string.Empty : WebControllerServer.PageIdOf(c.Id), c.Name)).ToList();
                bool wlg = WlgLayouts.ByFolder.ContainsKey(folder);
                var given = Colorways(list.GetProperty(type)).ToList();
                Assert.Equal(wanted, given.Where(c => c.Id != "WLG").Select(c => (c.Heading, c.Id, c.Name)));
                Assert.Equal(wlg ? 1 : 0, given.Count(c => c.Id == "WLG"));
                // WLG stands at its place in the alphabet.
                var colors = given.Where(c => c.Heading == "Colors" && c.Name != "Standard").Select(c => c.Name).ToList();
                Assert.Equal(colors.OrderBy(n => n, StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering)), colors);
                Assert.Equal(1, given.Count(c => c.Id.Length == 0));
                Assert.Equal(given.Count, given.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

                var dots = list.GetProperty(type).GetProperty("dots").EnumerateArray().Select(d => (Id: d.GetProperty("id").GetString(), Name: d.GetProperty("name").GetString(), Color: d.GetProperty("color").GetString())).ToList();
                Assert.All(dots, dot => Assert.Contains(given, c => c.Id == dot.Id && c.Name == dot.Name));
                Assert.All(dots, dot => Assert.Matches("^(#[0-9a-f]{6}|linear-gradient\\(.*\\))$", dot.Color));
                // The look without a choice is the first dot. A row of one
                // dot would be no choice.
                if (dots.Count > 0) Assert.Equal((type, string.Empty, true), (type, dots[0].Id, dots.Count > 1));
                Assert.Equal(dots.Count, dots.Select(d => d.Id).Distinct().Count());
                // The Xbox One controller's blue and red have two ids each. A
                // page that asks for either gets the color of the dot.
                if (type == "xboxone")
                    foreach (string asked in new[] { "Blue", "ShockBlue", "Red", "PulseRed" })
                    {
                        var dot = dots.Single(d => asked.EndsWith(d.Name, StringComparison.Ordinal));
                        Assert.Equal((asked, (await site.Layout(type, dot.Id)).GetRawText()), (asked, (await site.Layout(type, asked)).GetRawText()));
                        Assert.NotEqual((await site.Layout(type, null)).GetRawText(), (await site.Layout(type, asked)).GetRawText());
                    }
            }
        }

        /// <summary>A dot has the color the controller gets.</summary>
        [Fact]
        public async Task EachDotHasTheColorOfItsShell()
        {
            using var site = new Site();
            var list = await site.List();
            int held = 0;
            foreach (var (type, folder) in PhoneHomePageTests.Layouts())
            {
                foreach (var dot in list.GetProperty(type).GetProperty("dots").EnumerateArray())
                {
                    string id = dot.GetProperty("id").GetString();
                    if (FlatPicture.ShellOf(ColorwayChoices.FamilyOf(folder), id)?.Colors.TryGetValue("shell", out var shell) != true) continue;
                    Assert.Equal((type, id, $"#{shell.R:x2}{shell.G:x2}{shell.B:x2}"), (type, id, dot.GetProperty("color").GetString()));
                    held++;
                }
            }
            Assert.InRange(held, 20, int.MaxValue);
        }

        /// <summary>Where a file of the user's lies, who made it and what they
        /// wrote about it stays on this PC.</summary>
        [Fact]
        public async Task NothingTheServerSaysTellsWhereAFileLies()
        {
            using var site = new Site();
            string look = site.Add("Mine", Red);
            Assert.Contains(site.FolderName, look);
            Assert.Contains(UserShells.Files, f => f.Author == "Somebody" && f.About.Length > 0);
            foreach (string path in new[] { "/api/colorways", "/api/layout?type=" + Type, "/api/layout?type=" + Type + "&finish=" + WebControllerServer.PageIdOf(look), "/api/layout?type=" + Type + "&finish=" + Uri.EscapeDataString(look) })
            {
                string text = await site.Text(path);
                foreach (string secret in new[] { site.FolderName, ".pfshell", "file:", "Somebody", "tenth year" }) Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>The pages are English, whatever language PadForge
        /// shows.</summary>
        [Fact]
        public async Task TheListIsEnglishInAnyLanguage()
        {
            using var site = new Site();
            site.Add("Mine", Red);
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                string english = await site.Text("/api/colorways");
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                Assert.Contains(ColorwayChoices.For(Family), c => c.Group == Strings.Instance.Colorway_GroupYours);
                Assert.NotEqual("Your Colorways", Strings.Instance.Colorway_GroupYours);
                Assert.Equal(english, await site.Text("/api/colorways"));
                Assert.Contains("Your Colorways", english);
            }
            finally { Strings.ChangeCulture(before); }
        }

        /// <summary>The small picture of each colorway shows the whole
        /// controller, cut to it. Every layout has one, also a controller
        /// with one look. It draws the triggers from pictures of their own,
        /// so a layout without those has them on the controller's.</summary>
        [Fact]
        public async Task EachColorwayHasASmallPictureOfTheWholeController()
        {
            using var site = new Site();
            site.Add("Mine", Red);
            var list = await site.List();
            foreach (string type in PhoneHomePageTests.Layouts().Keys)
            {
                var layout = await site.Layout(type, null);
                Assert.True(layout.GetProperty("baseDrawsTriggers").GetBoolean()
                    || layout.GetProperty("overlays").EnumerateArray().Count(o => o.GetProperty("type").GetString() == "triggerBase") == 2, type + " has no triggers at rest");

                var all = Colorways(list.GetProperty(type)).ToList();
                // The plain one, the last of the program's and the user's.
                foreach (var (_, id, name, address) in all.Where((c, i) => c.Id.Length == 0 || c.Id.StartsWith("mine-", StringComparison.Ordinal) || i == all.Count - 1))
                {
                    byte[] pixels = Pixels(await site.Picture(address), out int width, out int height);
                    Assert.True(width <= 320 && height <= 212 && (width == 320 || height == 212), $"{type} in {name} is {width} x {height}");
                    bool Shown(int x, int y) => pixels[(y * width + x) * 4 + 3] > 0;
                    Assert.True(Enumerable.Range(0, width).Any(x => Shown(x, 0)) && Enumerable.Range(0, width).Any(x => Shown(x, height - 1))
                        && Enumerable.Range(0, height).Any(y => Shown(0, y)) && Enumerable.Range(0, height).Any(y => Shown(width - 1, y)), $"{type} in {name} has an empty edge");
                }
            }
            byte[] red = await site.Picture(Colorways(list.GetProperty(Type)).Single(c => c.Name == "Mine").Picture);
            Assert.InRange(Share(red, Red), 0.2, 1);
            Assert.InRange(Share(await site.Picture((await site.List()).GetProperty("dualsense").GetProperty("groups")[0].GetProperty("colorways").EnumerateArray()
                .Single(c => c.GetProperty("id").GetString() == "CosmicRed").GetProperty("picture").GetString()), Red), 0.2, 1);
        }

        // ─────────────────────────────────────────────
        //  Who may ask
        // ─────────────────────────────────────────────

        /// <summary>The addresses of the colorways ask for the access code as
        /// the pictures always did, and are as closed as those while the
        /// server serves Remote Play alone. Nobody who is refused has a
        /// picture made.</summary>
        [Fact]
        public async Task TheAccessCodeHoldsForTheColorwaysToo()
        {
            using var site = new Site(localOnly: false);
            string id = WebControllerServer.PageIdOf(site.Add("Mine", Red));
            string[] paths = ["/img/" + Body, "/img/" + Body + "?finish=" + id, "/img/colorways/switch2pro.png", "/img/colorways/switch2pro.png?finish=" + id, "/api/colorways", "/api/layout?type=switch2pro&finish=" + id];
            int plain = site.Run.PlainPort;
            async Task All(HttpStatusCode wanted, int port, string cookie)
            {
                foreach (string path in paths)
                {
                    using var answer = await site.Ask(path, port: port, cookie: cookie);
                    Assert.Equal((path, wanted), (path, answer.StatusCode));
                }
            }
            await All(HttpStatusCode.Forbidden, plain, null);
            await All(HttpStatusCode.Forbidden, plain, "ZZZZZZZZZZ");
            site.Run.Server.SetPages(ServedPages.Play);
            await All(HttpStatusCode.NotFound, plain, site.Run.Code);
            await All(HttpStatusCode.NotFound, site.Run.MainPort, null);
            Assert.Equal(0, site.Made);

            site.Run.Server.SetPages(ServedPages.Controls);
            await All(HttpStatusCode.OK, plain, site.Run.Code);
            await All(HttpStatusCode.OK, site.Run.MainPort, null);
            Assert.Equal(3, site.Made);
        }

        // ─────────────────────────────────────────────
        //  A page that follows a slot
        // ─────────────────────────────────────────────

        /// <summary>The picture page is told the colorway the slot wears by
        /// what an address calls it, also a file of the user's, and is told
        /// again when that file changes.</summary>
        [Fact]
        public async Task ThePicturePageFollowsTheSlotsColorway()
        {
            using var site = new Site();
            string look = site.Add("Mine", Red);
            string layout = Type, wears = null;
            site.Run.Server.DisplaySlot = _ => new WebControllerServer.DisplayFrame(new DisplayPose(), layout, wears ?? string.Empty);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var page = new ClientWebSocket();
            await page.ConnectAsync(new Uri($"ws://127.0.0.1:{site.Run.MainPort}/ws?view=1"), limit.Token);

            async Task<JsonElement> Slot()
            {
                var buffer = new byte[16384];
                while (true)
                {
                    var got = await page.ReceiveAsync(buffer, limit.Token);
                    string text = Encoding.UTF8.GetString(buffer, 0, got.Count);
                    Assert.DoesNotContain(site.FolderName, text);
                    if (text.Contains("\"type\":\"slot\"", StringComparison.Ordinal)) return JsonDocument.Parse(text).RootElement;
                }
            }
            static (string, string) Shown(JsonElement slot) => (slot.GetProperty("layout").GetString(), slot.GetProperty("finish").GetString());

            var first = await Slot();
            Assert.Equal((Type, string.Empty), Shown(first));
            wears = look;
            var mine = await Slot();
            Assert.Equal((Type, WebControllerServer.PageIdOf(look)), Shown(mine));
            string before = (await site.Art(Type, mine.GetProperty("finish").GetString()))[0];

            site.Add("Mine", Blue);
            var changed = await Slot();
            Assert.Equal(Shown(mine), Shown(changed));
            Assert.NotEqual(mine.GetProperty("looks").GetInt32(), changed.GetProperty("looks").GetInt32());
            Assert.NotEqual(before, (await site.Art(Type, mine.GetProperty("finish").GetString()))[0]);

            // A colorway the controller does not have, and another controller.
            wears = "Nothing";
            Assert.Equal((Type, string.Empty), Shown(await Slot()));
            (layout, wears) = ("dualsense", "CosmicRed");
            var last = await Slot();
            while (Shown(last).Item1 != "dualsense" || Shown(last).Item2 != "CosmicRed") last = await Slot();
        }

        // ─────────────────────────────────────────────
        //  The store
        // ─────────────────────────────────────────────

        /// <summary>A page waits for the large pictures, so they come before
        /// the small ones of a list. One that fails is tried again the next
        /// time, and the pictures nobody asked for the longest go when there
        /// is no more room. Two are made at a time.</summary>
        [Fact]
        public async Task TheStoreMakesTheLargePicturesFirst_AndLetsTheOldestGo()
        {
            var made = new List<string>();
            static BitmapSource Plain(byte shade)
            {
                var noise = new byte[64 * 64 * 4];
                new Random(shade).NextBytes(noise);
                var picture = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, noise, 64 * 4);
                picture.Freeze();
                return picture;
            }
            Func<BitmapSource> Make(string name, byte shade = 1) => () => { lock (made) made.Add(name); return Plain(shade); };

            var store = new WebPictures(most: 40_000, hands: 1);
            using var go = new ManualResetEventSlim();
            var held = store.Get("first", false, () => { go.Wait(TimeSpan.FromSeconds(30)); return Plain(0); });
            var small = store.Get("small", true, Make("small"));
            var large = store.Get("large", false, Make("large"));
            Assert.Same(small, store.Get("small", true, Make("small again")));
            go.Set();
            await Task.WhenAll(held, small, large);
            Assert.Equal(new[] { "large", "small" }, made);

            // Each is some 16 KB, so the third one has no room beside the two
            // that were asked for later.
            Assert.All(new[] { held, small, large }, file => Assert.InRange(file.Result.Length, 14_000, 20_000));
            made.Clear();
            await store.Get("large", false, Make("large"));
            await store.Get("small", true, Make("small"));
            Assert.Empty(made);
            await store.Get("first", false, Make("first"));
            Assert.Equal(new[] { "first" }, made);

            int tries = 0;
            for (int i = 0; i < 2; i++) Assert.Null(await store.Get("none", false, () => { tries++; throw new InvalidOperationException(); }));
            Assert.Equal(2, tries);

            // Whoever waits when the server stops gets none.
            go.Reset();
            using var begun = new ManualResetEventSlim();
            var last = store.Get("last", false, () => { begun.Set(); go.Wait(TimeSpan.FromSeconds(30)); return Plain(3); });
            Assert.True(begun.Wait(TimeSpan.FromSeconds(30)));
            var waiting = store.Get("waiting", false, Make("waiting"));
            store.Clear();
            Assert.Null(await waiting.WaitAsync(TimeSpan.FromSeconds(30)));
            go.Set();
            Assert.NotNull(await last.WaitAsync(TimeSpan.FromSeconds(30)));
            made.Clear();
            await store.Get("last", false, Make("last"));
            Assert.Equal(new[] { "last" }, made);

            // Each of the two waits until the other one has begun.
            var two = new WebPictures();
            using var both = new CountdownEvent(2);
            Func<BitmapSource> Meet = () => { both.Signal(); return both.Wait(TimeSpan.FromSeconds(30)) ? Plain(4) : null; };
            Assert.DoesNotContain(null, await Task.WhenAll(two.Get("one", true, Meet), two.Get("other", true, Meet)));
        }
    }
}
