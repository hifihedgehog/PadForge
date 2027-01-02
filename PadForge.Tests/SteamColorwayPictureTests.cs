using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;
using PadForge.Models2D;
using PadForge.Models3D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>What the 2D pictures of the Steam Deck and of the two Steam
    /// Controllers bring for colorways. Their models have no atlas: each part
    /// has one color, and a front picture lies on the controller by its
    /// place.</summary>
    public class SteamColorwayPictureTests
    {
        public static TheoryData<string> Folders => new() { "STEAMCONTROLLER", "STEAMCONTROLLER2", "STEAMDECK" };

        private static (string Family, string Base, OverlayElement[] Parts) Of(string folder) => folder switch
        {
            "STEAMCONTROLLER" => ("SteamController", "SC_base", SteamControllerLayout.Overlays),
            "STEAMCONTROLLER2" => ("SteamController2", "SC2_base", SteamController2Layout.Overlays),
            _ => ("SteamDeck", "SD_base", SteamDeckLayout.Overlays),
        };

        /// <summary>A paint of a picture: its region, or 0, how it looks in
        /// the controller's own colors, and the color it has instead where a
        /// colorway makes the region it stands on light.</summary>
        private readonly record struct Paint(int Region, Vector3 Look, string On = null, Vector3 Dark = default)
        {
            internal bool IsSign => Region >= ShellRegions.IndexOfSigns;
        }

        /// <summary>The paints of each picture in a folder's
        /// look.json.</summary>
        private static Dictionary<string, Paint[]> Paints(string folder)
        {
            using var file = EmbeddedBitmaps.Open("2DModels/" + folder + "/look.json");
            Assert.NotNull(file);
            using var look = JsonDocument.Parse(file);
            var colors = look.RootElement.GetProperty("colors");
            static Vector3 Rgb(JsonElement text)
            {
                var c = (Color)ColorConverter.ConvertFromString(text.GetString());
                return new Vector3(c.R, c.G, c.B);
            }
            Paint Read(JsonElement paint)
            {
                if (paint.TryGetProperty("color", out var own)) return new Paint(0, Rgb(own));
                string region = paint.GetProperty("region").GetString();
                var plain = FlatPicture.Lift(Rgb(paint.TryGetProperty("plain", out var alone) ? alone : colors.GetProperty(region)));
                float step = paint.GetProperty("step").GetSingle();
                var drawn = step < 0 ? plain * (1 + step) : Vector3.Lerp(plain, new Vector3(255), step);
                return paint.TryGetProperty("dark", out var dark)
                    ? new Paint(ShellRegions.IndexOf(region), drawn, paint.GetProperty("on").GetString(), Rgb(dark))
                    : new Paint(ShellRegions.IndexOf(region), drawn);
            }
            return look.RootElement.GetProperty("pictures").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(Read).ToArray());
        }

        private static BitmapSource Open(string folder, string file)
        {
            using var stream = EmbeddedBitmaps.Open("2DModels/" + folder + "/" + file);
            Assert.True(stream != null, $"{folder}/{file} is missing");
            return EmbeddedBitmaps.Decode(stream);
        }

        /// <summary>A picture's pixels, four bytes each: blue, green, red and
        /// alpha. In a map those are the share of the first paint, the second
        /// paint, the first, and the cover.</summary>
        private static (byte[] Pixels, int Wide, int High) Load(string folder, string file)
        {
            var bmp = new FormatConvertedBitmap(Open(folder, file), PixelFormats.Bgra32, null, 0);
            var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
            bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
            return (px, bmp.PixelWidth, bmp.PixelHeight);
        }

        /// <summary>Without a colorway's colors the maps give the picture as
        /// it is drawn: a surface to two steps of 255, and the edges between
        /// two paints but for one pixel in a thousand. So a part that a
        /// colorway says nothing about keeps its look. The light lines on the
        /// first Steam Controller's trackpads are marks of PadForge's own. In
        /// a colorway each has a dark one beside it, which the drawn picture
        /// lacks.</summary>
        [Theory]
        [MemberData(nameof(Folders))]
        public void WithoutAColor_TheMapsGiveTheDrawnPicture(string folder)
        {
            int compared = 0;
            foreach (var (name, paints) in Paints(folder))
            {
                if (name is "SC_LeftPadZones" or "SC_RightThumbRing") continue;
                var (drawn, wide, high) = Load(folder, name + ".png");
                var (map, mapWide, mapHigh) = Load(folder, name + ".map.png");
                Assert.Equal((name, wide, high), (name, mapWide, mapHigh));
                int seen = 0, off = 0;
                for (int i = 0; i < map.Length; i += 4)
                {
                    Assert.True(drawn[i + 3] == map[i + 3], $"{name}: the map covers pixel {i / 4 % wide}, {i / 4 / wide} otherwise");
                    if (map[i + 3] == 0) continue;
                    seen++;
                    var look = Vector3.Lerp(paints[map[i + 1]].Look, paints[map[i + 2]].Look, map[i] / 255f);
                    var apart = Vector3.Abs(look - new Vector3(drawn[i + 2], drawn[i + 1], drawn[i]));
                    float worst = Math.Max(apart.X, Math.Max(apart.Y, apart.Z));
                    if (map[i] == 255 && map[i + 3] == 255)
                        Assert.True(worst <= 2.5f, $"{name}: a surface is {worst} steps off at {i / 4 % wide}, {i / 4 / wide}");
                    else if (worst > 6.5f) off++;
                }
                Assert.True(off * 1000L <= seen, $"{name}: {off} of {seen} pixels are more than 6 steps off");
                compared++;
            }
            Assert.True(compared >= 2, $"{folder}: {compared} pictures were compared");
        }

        /// <summary>Each region of the model has a paint in the pictures, so
        /// that a color for it shows, and no paint has a region the model
        /// lacks. Of the back the first Steam Controller shows the grip
        /// buttons, which stand beside it.</summary>
        [Theory]
        [MemberData(nameof(Folders))]
        public void ThePicturesHaveTheRegionsOfTheModel(string folder)
        {
            string family = Of(folder).Family;
            string Names(IEnumerable<int> regions) => string.Join(" ", regions.Where(r => r > 0).Distinct().Order().Select(r => ShellRegions.Names[r]));
            var model = ControllerModelBase.MeshNames(ShellAtlasMap.Of(family).Folder).Select(part => ControllerModelBase.RegionOfPart(family, part)).ToList();
            Assert.NotEmpty(model);
            Assert.Equal(Names(model.Append(ShellRegions.IndexOfShell)), Names(Paints(folder).Values.SelectMany(p => p).Select(p => p.Region)));
        }

        /// <summary>A front picture lies on the controller straight and the
        /// right way around, from one edge of the body to the other, and the
        /// stick at rest shows the piece of it that belongs there.</summary>
        [Theory]
        [MemberData(nameof(Folders))]
        public void AFrontPictureLiesStraightOverTheBodyAndTheSticks(string folder)
        {
            var (_, body, parts) = Of(folder);
            var paints = Paints(folder);
            var (map, wide, high) = Load(folder, body + ".map.png");
            bool IsBody(int i) => map[i * 4 + 3] == 255 && map[i * 4] == 255 && paints[body][map[i * 4 + 2]].Region == ShellRegions.IndexOfShell;
            var shell = Enumerable.Range(0, wide * high).Where(IsBody).ToList();
            Assert.True(shell.Count > wide * high / 8, $"the body has {shell.Count} pixels");
            double left = shell.Min(i => i % wide), right = shell.Max(i => i % wide) + 1, top = shell.Min(i => i / wide), bottom = shell.Max(i => i / wide) + 1;

            // Red is how far across the front a pixel lies, green how far
            // down, in 8191sts, and blue is 31 for a model without an atlas.
            void Check(string name, IEnumerable<int> pixels, double x, double y)
            {
                var places = Open(folder, name + ".on.png");
                Assert.Equal(PixelFormats.Rgb48, places.Format);
                var at = new ushort[places.PixelWidth * places.PixelHeight * 3];
                places.CopyPixels(at, places.PixelWidth * 6, 0);
                int count = 0;
                foreach (int i in pixels)
                {
                    double across = (x + i % places.PixelWidth + 0.5 - left) / (right - left), down = (y + i / places.PixelWidth + 0.5 - top) / (bottom - top);
                    Assert.True(at[i * 3 + 2] == 31 && Math.Abs(at[i * 3] / 8191.0 - across) < 0.006 && Math.Abs(at[i * 3 + 1] / 8191.0 - down) < 0.006,
                        $"{name}: pixel {i % places.PixelWidth}, {i / places.PixelWidth} lies at {at[i * 3]}, {at[i * 3 + 1]} on {at[i * 3 + 2]} and not at {across * 8191:0}, {down * 8191:0}");
                    count++;
                }
                Assert.True(count > 1000, $"{name}: {count} pixels were compared");
            }

            Check(body, shell, 0, 0);
            int rubber = ShellRegions.IndexOf(ShellRegions.Sticks);
            var sticks = parts.Where(o => o.ElementType == OverlayElementType.StickRing && paints[o.ImageFile[..^4]].Any(p => p.Region == rubber)).ToList();
            Assert.NotEmpty(sticks);
            foreach (var stick in sticks)
            {
                var (cover, _, _) = Load(folder, stick.ImageFile);
                Check(stick.ImageFile[..^4], Enumerable.Range(0, cover.Length / 4).Where(i => cover[i * 4 + 3] == 255), stick.X, stick.Y);
            }
        }

        /// <summary>A colorway can leave the signs out. Then the other paint
        /// of a pixel shows, so that one is never a sign.</summary>
        [Theory]
        [MemberData(nameof(Folders))]
        public void BeneathEverySignLiesWhatItIsPrintedOn(string folder)
        {
            string body = Of(folder).Base;
            var paints = Paints(folder)[body];
            var (map, wide, _) = Load(folder, body + ".map.png");
            int signs = 0;
            for (int i = 0; i < map.Length; i += 4)
            {
                if (map[i + 3] == 0) continue;
                bool first = paints[map[i + 2]].IsSign, second = paints[map[i + 1]].IsSign;
                Assert.False(first && second, $"two signs meet at {i / 4 % wide}, {i / 4 / wide}");
                if (first || second) signs++;
            }
            Assert.True(signs > 1000, $"{folder}: {signs} pixels show a sign");
        }

        /// <summary>The light lines on the first Steam Controller's
        /// trackpads could not be seen on light ones. A colorway gets a dark
        /// line beside each, in the trackpad's color darkened all the way, and
        /// the light one stays as it is drawn.</summary>
        [Theory]
        [InlineData("SC_LeftPadZones")]
        [InlineData("SC_RightThumbRing")]
        public void ALineOnATrackpadHasADarkOneBesideIt(string name)
        {
            var paints = Paints("STEAMCONTROLLER")[name];
            var (drawn, _, _) = Load("STEAMCONTROLLER", name + ".png");
            var (map, _, _) = Load("STEAMCONTROLLER", name + ".map.png");
            int light = 0, dark = 0;
            for (int i = 0; i < map.Length; i += 4)
            {
                if (map[i + 3] == 0) continue;
                var paint = paints[map[i + 2]];
                if (paint.Region != 0)
                {
                    dark++;
                    Assert.Equal((ShellRegions.IndexOfTouchpad, Vector3.Zero), (paint.Region, paint.Look));
                }
                else if (map[i] == 255)
                {
                    light++;
                    Assert.Equal((new Vector3(255), drawn[i + 3]), (paint.Look, map[i + 3]));
                }
            }
            Assert.True(light > 1000 && dark > 1000, $"{name}: {light} light pixels and {dark} dark ones");
        }

        /// <summary>The names on the four rear buttons are light in the
        /// picture and dark on the model. On light bumpers a light name could
        /// not be read, so there each has the model's color.</summary>
        [Theory]
        [InlineData("STEAMCONTROLLER2")]
        [InlineData("STEAMDECK")]
        public void ANameOnARearButtonIsDarkWhereTheBumpersAreLight(string folder)
        {
            var (_, body, parts) = Of(folder);
            var paints = Paints(folder)[body];
            var (map, wide, _) = Load(folder, body + ".map.png");
            foreach (string button in new[] { "Paddle1", "Paddle2", "Paddle3", "Paddle4" })
            {
                var box = Assert.Single(parts, o => o.TargetName == button);
                int name = 0;
                for (int y = (int)box.Y; y < box.Y + box.Height; y++)
                    for (int x = (int)box.X; x < box.X + box.Width; x++)
                    {
                        int i = (y * wide + x) * 4;
                        if (map[i + 3] == 0 || !paints[map[i + 2]].IsSign) continue;
                        var paint = paints[map[i + 2]];
                        Assert.Equal((button, ShellRegions.Bumpers), (button, paint.On));
                        Assert.True(paint.Look.X > 180 && paint.Dark.X < 40, $"{button}: the name is {paint.Look} and {paint.Dark} on a light button");
                        name++;
                    }
                Assert.True(name > 200, $"{folder}: the name of {button} has {name} pixels");
            }
        }
    }
}
