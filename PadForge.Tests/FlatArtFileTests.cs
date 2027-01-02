using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The pictures of the 2D art in PadForge.App/2DModels, and the
    /// maps that tools/flat_art.py writes beside them.</summary>
    public class FlatArtFileTests
    {
        private static string RepoRoot([CallerFilePath] string me = null)
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me), ".."));

        /// <summary>Every picture in 2DModels has a reader. The project packs
        /// the whole folder into the program, so a picture nothing asks for
        /// ships too. The names come from the places that put them together:
        /// the layouts, the phone page's finish and light masks, the
        /// touchpad's press, the mouse, the VR controllers and the maps of
        /// the pictures a folder's look.json names. Case does not count, as in
        /// the lookup of a resource.</summary>
        [Fact]
        public void EveryPictureHasAReader()
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var page = typeof(WebControllerServer);
            var lights = ((IDictionary)page.GetField("LightingDefs", hidden).GetValue(null)).Values.Cast<object>().ToList();
            void Drawn(object layout)
            {
                T Get<T>(string field) => (T)layout.GetType().GetField(field).GetValue(layout);
                string root = "2DModels/" + Get<string>("Folder") + "/";
                read.UnionWith(Get<OverlayElement[]>("Overlays").Select(o => o.ImageFile).Where(f => !string.IsNullOrEmpty(f))
                    .Select(f => root + f).Append(Get<string>("BasePath")));
                lights.Add(layout.GetType().GetProperty("Light").GetValue(layout));
                // The finish of the web pages alone has a layout of its own.
                if (Get<object>("Wlg") is { } wlg) Drawn(wlg);
            }
            foreach (object layout in (Array)page.GetField("LayoutDefs", hidden).GetValue(null))
            {
                Drawn(layout);
                string folder = (string)layout.GetType().GetField("Folder").GetValue(layout);
                read.Add("2DModels/" + folder + "/" + ControllerModel2DView.TouchpadClickSprite(folder));
            }
            foreach (object light in lights.Where(light => light != null))
                read.UnionWith((((string Image, double X, double Y, double W, double H)[])light.GetType().GetField("Lightbar").GetValue(light))
                    .Select(mask => mask.Image));

            read.UnionWith(typeof(MouseArt).GetFields(hidden).Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()).Where(v => v.EndsWith(".png", StringComparison.Ordinal)).Select(v => MouseArt.Dir + v));

            // The two hands: the base, a cap for each stick and the parts.
            const string hands = "2DModels/VRCONTROLLER/";
            read.UnionWith(new[] { "VRController_base.png", "VRController_L_StickCap.png", "VRController_R_StickCap.png" }.Select(f => hands + f));
            foreach (object part in (Array)typeof(VRPreviewView).GetField("Elements", hidden).GetValue(null))
                read.Add(hands + part.GetType().GetProperty("File").GetValue(part) + ".png");

            foreach (var (folder, look) in Looks())
                foreach (var picture in look.GetProperty("pictures").EnumerateObject())
                    read.UnionWith(Maps.Select(map => "2DModels/" + folder + "/" + picture.Name + map));

            string models = Path.Combine(RepoRoot(), "PadForge.App", "2DModels");
            var there = Directory.GetFiles(models, "*.png", SearchOption.AllDirectories)
                .Select(f => "2DModels/" + Path.GetRelativePath(models, f).Replace('\\', '/')).ToList();
            Assert.NotEmpty(there);
            var unread = there.Where(f => !read.Contains(f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.True(unread.Count == 0, unread.Count + " pictures ship and nothing reads them:\n" + string.Join("\n", unread));
        }

        /// <summary>What tools/flat_art.py writes beside a picture that takes
        /// every colorway: which paints a pixel is made of, which place of the
        /// model's front it shows, which of its atlas, and which of the
        /// picture of its signs.</summary>
        private static readonly string[] Maps = { ".map.png", ".on.png", ".at.png", ".signs.png" };

        /// <summary>The 2D folders whose pictures take every colorway, with
        /// what their look.json holds.</summary>
        private static List<(string Folder, JsonElement Look)> Looks()
            => Directory.GetFiles(Path.Combine(RepoRoot(), "PadForge.App", "2DModels"), "look.json", SearchOption.AllDirectories)
                .Select(f => (Path.GetFileName(Path.GetDirectoryName(f)), JsonDocument.Parse(File.ReadAllText(f)).RootElement)).ToList();

        /// <summary>A picture a look.json names is there with its maps, pixel
        /// for pixel in its size, and each pixel names paints of the list.
        /// Each paint is a fixed color, or a region the program knows with a
        /// plain color of its own or of the folder. Without that the picture
        /// stays in the controller's first colorway, whatever one picks. The
        /// places lead into the atlas the model has now: beside each stands
        /// the region that lies there.</summary>
        [Fact]
        public void EveryPictureOfALookHasItsMaps()
        {
            var looks = Looks();
            Assert.NotEmpty(looks);
            foreach (var (folder, look) in looks)
            {
                BitmapSource Load(string file)
                {
                    string path = Path.Combine(RepoRoot(), "PadForge.App", "2DModels", folder, file);
                    Assert.True(File.Exists(path), $"{folder}/{file} is missing");
                    return BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                }

                string family = ColorwayChoices.FamilyOf(folder);
                // What lies on the atlas of the body. The DualSense Edge has
                // its sticks on another one.
                using var atlas = ShellAtlasMap.Use(family, ShellAtlas.Body);
                using var atlasOfSigns = ShellAtlasMap.Use(family, ShellAtlas.Signs);
                var body = atlas?.Regions.ToArray().ToHashSet();
                var colors = look.GetProperty("colors").EnumerateObject().Select(c => c.Name).ToList();
                Assert.All(colors, name => Assert.True(ShellRegions.IndexOf(name) > 0, $"{folder}: there is no region {name}"));
                foreach (var picture in look.GetProperty("pictures").EnumerateObject())
                {
                    string name = folder + "/" + picture.Name;
                    var drawn = Load(picture.Name + ".png");
                    var map = Load(picture.Name + Maps[0]);
                    Assert.Equal(PixelFormats.Bgra32, map.Format);
                    Assert.Equal((name, drawn.PixelWidth, drawn.PixelHeight), (name, map.PixelWidth, map.PixelHeight));
                    var painted = picture.Value.EnumerateArray().Where(paint => paint.TryGetProperty("region", out _))
                        .Select(paint => (byte)ShellRegions.IndexOf(paint.GetProperty("region").GetString())).ToList();
                    Assert.True(painted.Count > 0, name + " changes with no colorway");
                    foreach (string ending in Maps.Skip(1))
                    {
                        // A controller without an atlas has the front alone,
                        // and most pictures show no sign.
                        bool there = File.Exists(Path.Combine(RepoRoot(), "PadForge.App", "2DModels", folder, picture.Name + ending));
                        if (ending == Maps[2] ? body == null || !painted.Any(body.Contains) : ending == Maps[3] && !there)
                        {
                            Assert.False(there, name + ending + " is left over");
                            continue;
                        }
                        var places = Load(picture.Name + ending);
                        Assert.Equal(PixelFormats.Rgb48, places.Format);
                        Assert.Equal((name, drawn.PixelWidth, drawn.PixelHeight), (name, places.PixelWidth, places.PixelHeight));

                        var at = new ushort[places.PixelWidth * places.PixelHeight * 3];
                        places.CopyPixels(at, places.PixelWidth * 6, 0);
                        var regions = ending == Maps[1] ? null : ending == Maps[2] ? atlas : atlasOfSigns;
                        int held = 0, other = 0;
                        for (int i = 0; i < at.Length; i += 3)
                        {
                            int region = at[i + 2];
                            if (region == 0) continue;
                            held++;
                            Assert.True(at[i] <= FlatArt.Places && at[i + 1] <= FlatArt.Places && (region < ShellRegions.Names.Length || body == null && region == FlatArt.Any), $"{name}{ending}: no place");
                            if (regions == null) continue;
                            int x = Math.Min(at[i] * regions.Width / FlatArt.Places, regions.Width - 1), y = Math.Min(at[i + 1] * regions.Height / FlatArt.Places, regions.Height - 1);
                            if (regions.Regions[y * regions.Width + x] != region) other++;
                        }
                        Assert.True(held > 0 && other <= held / 100, $"{name}{ending}: {other} of {held} places lie in another region");
                    }

                    int paints = 0;
                    foreach (var paint in picture.Value.EnumerateArray())
                    {
                        paints++;
                        if (paint.TryGetProperty("color", out _)) continue;
                        string region = paint.GetProperty("region").GetString();
                        Assert.True(ShellRegions.IndexOf(region) > 0, $"{name}: there is no region {region}");
                        Assert.True(paint.TryGetProperty("plain", out _) || colors.Contains(region), $"{name}: {region} has no plain color");
                        Assert.InRange(paint.GetProperty("step").GetDouble(), -1, 1);
                        // A dark color names the part it is for.
                        Assert.Equal((name, paint.TryGetProperty("dark", out _)), (name, paint.TryGetProperty("on", out var on)));
                        Assert.True(on.ValueKind == JsonValueKind.Undefined || ShellRegions.IndexOf(on.GetString()) > 0, $"{name}: there is no region {on} to be dark on");
                    }
                    var pixels = new byte[map.PixelWidth * map.PixelHeight * 4];
                    map.CopyPixels(pixels, map.PixelWidth * 4, 0);
                    int off = Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] > 0 && Math.Max(pixels[i * 4 + 1], pixels[i * 4 + 2]) >= paints);
                    Assert.True(off == 0, $"{name}: {off} pixels name a paint beside the list");
                }
            }
        }
    }
}
