using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What is printed on the DualSense's model, and the surfaces that make
    /// it readable, on each of its ten colorways.
    ///
    /// <para>The white one's symbols and arrows are gray on the real pad.
    /// The model had them nearly as light as the keys, under covers that
    /// laid a fifth of white and a wide highlight over them, so the four
    /// symbols could not be seen at all. tools/dualsense_signs.py paints the
    /// pictures from the former ones with the colors of the maker's own
    /// pictures. The rows here read them back out of the loaded model, each
    /// where the model shows it.</para>
    /// </summary>
    public class DualSenseSignsTests
    {
        private static readonly string[] Keys =
        {
            "ButtonA", "ButtonB", "ButtonX", "ButtonY", "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
        };

        /// <summary>The colors of the real ones. The shell is the front above
        /// the arrow keys, "small" the signs above create and options, "sony"
        /// the maker's name on the back. White has its shell and its keys as
        /// before, so only its signs stand here.</summary>
        private static readonly Dictionary<string, (string Part, int R, int G, int B)[]> Real = new()
        {
            ["White"] = new[] { ("symbols", 138, 141, 150), ("arrows", 138, 141, 150), ("small", 140, 153, 161), ("sony", 140, 153, 161) },
            ["Midnight"] = Black(("symbols", 108, 109, 113), ("arrows", 108, 109, 113), ("small", 107, 113, 124)),
            ["FFXVI"] = Black(("symbols", 108, 109, 113), ("arrows", 108, 109, 113), ("small", 107, 113, 124)),
            ["SpiderMan2"] = Black(("keys", 218, 221, 232), ("symbols", 112, 117, 127), ("arrows", 108, 109, 113), ("small", 225, 227, 230)),
            ["GrayCamo"] = new[]
            {
                ("touchpad", 84, 87, 91), ("back", 88, 91, 97), ("keys", 25, 25, 26), ("arrow keys", 25, 25, 26), ("create", 40, 42, 46),
                ("symbols", 108, 109, 113), ("arrows", 108, 109, 113), ("small", 196, 203, 210), ("sony", 50, 52, 59),
            },
            ["NovaPink"] = new[]
            {
                ("shell", 236, 66, 158), ("touchpad", 234, 63, 155), ("back", 221, 53, 143), ("keys", 225, 65, 148), ("arrow keys", 225, 65, 148),
                ("create", 236, 66, 157), ("symbols", 255, 134, 206), ("arrows", 255, 134, 206), ("small", 252, 184, 233), ("sony", 215, 146, 184),
            },
            ["CosmicRed"] = new[]
            {
                ("shell", 170, 32, 83), ("touchpad", 170, 29, 80), ("back", 157, 22, 63), ("keys", 171, 8, 71), ("arrow keys", 171, 8, 71),
                ("create", 177, 31, 84), ("symbols", 246, 91, 143), ("arrows", 246, 91, 143), ("small", 249, 140, 184), ("sony", 178, 78, 114),
            },
            ["DeepEarthCobalt"] = new[]
            {
                ("shell", 50, 56, 188), ("touchpad", 52, 57, 187), ("back", 30, 26, 128), ("keys", 10, 42, 150), ("arrow keys", 10, 42, 150),
                ("create", 24, 23, 155), ("symbols", 191, 206, 237), ("arrows", 191, 206, 237), ("small", 165, 186, 227), ("sony", 112, 118, 190),
            },
            ["DeepEarthSterling"] = new[]
            {
                ("shell", 164, 173, 191), ("touchpad", 161, 172, 191), ("back", 126, 138, 158), ("keys", 143, 150, 171), ("arrow keys", 143, 150, 171),
                ("create", 134, 145, 164), ("symbols", 216, 223, 240), ("arrows", 216, 223, 240), ("small", 219, 224, 240), ("sony", 190, 196, 212),
            },
            ["DeepEarthVolcanic"] = new[]
            {
                ("shell", 190, 28, 60), ("touchpad", 183, 20, 51), ("back", 114, 1, 11), ("keys", 166, 20, 46), ("arrow keys", 166, 20, 46),
                ("create", 132, 2, 26), ("symbols", 253, 183, 186), ("arrows", 253, 183, 186), ("small", 253, 206, 209), ("sony", 150, 90, 93),
            },
        };

        /// <summary>What the three on Sony's black have alike.</summary>
        private static (string, int, int, int)[] Black(params (string Part, int R, int G, int B)[] own)
            => own.Concat(new[]
            {
                ("shell", 43, 44, 48), ("touchpad", 39, 40, 44), ("back", 34, 35, 37), ("keys", 25, 25, 26), ("arrow keys", 25, 25, 26),
                ("create", 40, 42, 46), ("sony", 60, 62, 66),
            }.Where(p => own.All(o => o.Part != p.Item1))).ToArray();

        public static TheoryData<string> Colorways() => new(ControllerModelDualSense.AppearanceIds);

        private static ControllerModelBase Load(string colorway)
            => ControllerModelBase.Create("DualSense", colorway, extraControls: true);

        /// <summary>Every sign on a key stands out from the key below its
        /// clear cover, seen straight on, where the cover's highlight is at
        /// its strongest. On these two they could not be seen.</summary>
        [Theory]
        [InlineData("White")]
        [InlineData("SpiderMan2")]
        public void ASignStandsOutFromItsKey(string colorway)
        {
            using var model = Load(colorway);
            var faces = Faces(model);
            foreach (string key in Keys)
            {
                var plate = model.ButtonMap[key][0];
                var spot = plate.Bounds;
                var sign = Median(faces.Signs.Where(p => p.Color.A > 200 && Over(spot, p.At)));
                var under = Median(Shown(plate).Where(p => p.Facing > 0.98));
                var cover = Median(faces.Clear.Where(p => p.Facing > 0.98 && Over(spot, p.At)));
                double apart = Math.Abs(Seen(sign, cover) - Seen(under, cover));
                Assert.True(apart >= 40, $"{colorway} {key}: sign {sign}, key {under}, cover {cover}, {apart:0} apart");
            }
        }

        /// <summary>The signs above create and options, seen on the shell
        /// around them.</summary>
        [Fact]
        public void TheSignsAboveCreateAndOptionsStandOut()
        {
            using var model = Load("White");
            var faces = Faces(model);
            foreach (string key in new[] { "ButtonBack", "ButtonStart" })
            {
                var button = model.ButtonMap[key][0].Bounds;
                var sign = Median(faces.Signs.Where(p => p.Color.A > 200 && Above(button, p.At)));
                var shell = Median(Shown(model.MainBody, p => Above(button, p)).Where(p => p.Facing > 0.8));
                double apart = Math.Abs(Math.Min(255, Light(sign) * 1.3) - Math.Min(255, Light(shell) * 1.3));
                Assert.True(apart >= 40, $"{key}: sign {sign}, shell {shell}, {apart:0} apart");
            }
        }

        /// <summary>Every part and every sign has the color of the real
        /// one.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void EachPartHasItsColor(string colorway)
        {
            using var model = Load(colorway);
            var signs = Faces(model).Signs.Where(p => p.Color.A > 200).ToList();
            Color On(string key) => Median(Shown(model.ButtonMap[key][0]).Where(p => p.Facing > 0.98));
            Color Sign(string key) => Median(signs.Where(p => Over(model.ButtonMap[key][0].Bounds, p.At)));
            var wrong = new List<string>();
            foreach (var (part, r, g, b) in Real[colorway])
            {
                var color = part switch
                {
                    "shell" => Median(Shown(model.MainBody, p => p.X > -60 && p.X < -45 && p.Z > 33 && p.Z < 42).Where(p => p.Facing > 0.8)),
                    "back" => Median(Shown(model.MainBody, p => Math.Abs(p.X) < 25 && p.Z > 0 && p.Z < 30 && p.Y > 0).Where(p => p.Facing < -0.9)),
                    "touchpad" => Median(Shown(model.Touchpad).Where(p => p.Facing > 0.9)),
                    "keys" => On("ButtonX"),
                    "arrow keys" => On("DPadLeft"),
                    "create" => On("ButtonBack"),
                    "symbols" => Sign("ButtonX"),
                    "arrows" => Sign("DPadLeft"),
                    "small" => Median(signs.Where(p => Above(model.ButtonMap["ButtonBack"][0].Bounds, p.At))),
                    _ => Median(signs.Where(p => p.Facing < -0.5 && p.At.Z < 12)),
                };
                if (Math.Abs(color.R - r) > 6 || Math.Abs(color.G - g) > 6 || Math.Abs(color.B - b) > 6)
                    wrong.Add($"{part} is {color.R}, {color.G}, {color.B} and not {r}, {g}, {b}");
            }
            Assert.True(wrong.Count == 0, $"{colorway}: {string.Join(". ", wrong)}");
        }

        /// <summary>Spider-Man 2 is a deep red below its black web, and the
        /// lines on Final Fantasy XVI are copper and blue.</summary>
        [Theory]
        [InlineData("SpiderMan2", "red", 194, 38, 54)]
        [InlineData("FFXVI", "copper", 186, 136, 112)]
        [InlineData("FFXVI", "blue", 120, 172, 200)]
        public void APatternHasItsInks(string colorway, string ink, int r, int g, int b)
        {
            using var model = Load(colorway);
            int Strength(Color c) => ink == "blue" ? c.B - c.R : c.R - c.B;
            var places = Shown(model.Touchpad).Where(p => p.Facing > 0.9).OrderByDescending(p => Strength(p.Color)).ToList();
            var color = Median(places.Take(places.Count / 200));
            Assert.True(Math.Abs(color.R - r) <= 14 && Math.Abs(color.G - g) <= 14 && Math.Abs(color.B - b) <= 14, $"{ink} is {color}");
        }

        /// <summary>The Deep Earth ones had a touchpad 1.5 mm narrower than
        /// the others, with too much light beside it.</summary>
        [Theory]
        [InlineData("DeepEarthCobalt")]
        [InlineData("DeepEarthSterling")]
        [InlineData("DeepEarthVolcanic")]
        public void TheTouchpadFillsItsFrame(string colorway)
        {
            using var white = Load("White");
            using var model = Load(colorway);
            Assert.InRange(model.Touchpad.Bounds.SizeX - white.Touchpad.Bounds.SizeX, -0.05, 0.05);
        }

        /// <summary>The socket of the cable is dark inside. On these it was
        /// light gray.</summary>
        [Theory]
        [InlineData("DeepEarthCobalt")]
        [InlineData("DeepEarthSterling")]
        [InlineData("DeepEarthVolcanic")]
        [InlineData("SpiderMan2")]
        public void TheSocketIsDark(string colorway)
        {
            using var model = Load(colorway);
            var socket = Median(Shown(model.MainBody, p => Math.Abs(p.X) < 3.8 && p.Y > -10.6 && p.Y < -7.6 && p.Z > 45 && p.Z < 49));
            Assert.True(Light(socket) < 70, $"{colorway}: {socket}");
        }

        /// <summary>The covers over the keys are clear: they lay almost
        /// nothing over what they cover, and their highlight stays weak
        /// where a flat cover shows all of it at once.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheCoversAreClear(string colorway)
        {
            using var model = Load(colorway);
            var faces = Faces(model);
            foreach (string key in Keys)
            {
                var cover = Median(faces.Clear.Where(p => p.Facing > 0.98 && Over(model.ButtonMap[key][0].Bounds, p.At)));
                Assert.True(cover.A <= 20, $"{colorway} {key}: its cover is {cover}");
            }
            Assert.InRange(faces.Highlight, 0.05, 0.25);
        }

        /// <summary>The middle, the sticks and the shoulder buttons are
        /// black with a slight cool tone, not navy, and light enough for the
        /// letters on them. Beside a black shell the tone is a little
        /// cooler.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheBlacksAreBlack(string colorway)
        {
            using var model = Load(colorway);
            int cool = colorway is "Midnight" or "FFXVI" or "SpiderMan2" ? 8 : 0;
            var middle = Median(Shown(model.MainBody, p => Math.Abs(p.X) > 9 && Math.Abs(p.X) < 13 && p.Z > -12 && p.Z < 5)
                .Where(p => p.Facing > 0.9));
            foreach (var (what, color) in new[]
            {
                ("middle", middle),
                ("left stick", Median(Shown(model.LeftThumbRing).Where(p => p.Facing > 0.98))),
                ("right stick", Median(Shown(model.RightThumbRing).Where(p => p.Facing > 0.98))),
                ("L1", Median(Shown(model.ButtonMap["LeftShoulder"][0]))),
                ("R2", Median(Shown(model.RightShoulderTrigger))),
            })
            {
                Assert.True(Light(color) is > 33 and < 50, $"{colorway} {what} is {color}");
                Assert.InRange(color.B - color.R, 1 + cool, 9 + cool);
            }
        }

        /// <summary>The ring of each stick has its 35 stars a turn: turned
        /// by one star it looks the same, turned by half a star it does
        /// not.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheRingsHaveTheirStars(string colorway)
        {
            using var model = Load(colorway);
            foreach (var ring in new[] { model.LeftThumbRing, model.RightThumbRing })
            {
                var art = ring.Children.OfType<GeometryModel3D>().Single(model.RiderDecals.Contains);
                var picture = Picture(art);
                var mesh = (MeshGeometry3D)art.Geometry;
                var middle = new Point((mesh.TextureCoordinates.Min(p => p.X) + mesh.TextureCoordinates.Max(p => p.X)) / 2,
                    (mesh.TextureCoordinates.Min(p => p.Y) + mesh.TextureCoordinates.Max(p => p.Y)) / 2);
                // around the crest, on the upper half, where light falls
                // the same way on every star
                double Apart(double stars)
                {
                    double sum = 0;
                    int count = 0;
                    for (int i = 0; i < 700; i++)
                        for (int r = 270; r < 420; r += 7)
                        {
                            double a = Math.PI * (0.40 + 0.20 * i / 700), b = a + stars * 2 * Math.PI / 35;
                            double One(double turn) => Light(picture.At(
                                middle.X + r / 2048.0 * Math.Cos(turn), middle.Y - r / 2048.0 * Math.Sin(turn)));
                            sum += Math.Abs(One(a) - One(b));
                            count++;
                        }
                    return sum / count;
                }
                double same = Apart(1), other = Apart(0.5);
                Assert.True(other > 5 && same < 0.6 * other, $"{colorway}: {same:0.0} apart after one star, {other:0.0} after half a star");
            }
        }

        /// <summary>The light around the touchpad is deep blue at its two
        /// sides, the strip below the touchpad is dark, and the player light
        /// is a white point in its middle.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheLightIsBlueAndThePlayerLightAPoint(string colorway)
        {
            using var model = Load(colorway);
            var strip = Faces(model).Clear.Where(p => p.Facing > 0.5 && Math.Abs(p.At.X) < 35.5).ToList();
            var side = Median(strip.Where(p => p.At.Z > 25 && p.At.Z < 40));
            var below = Median(strip.Where(p => p.At.Z < 18 && Math.Abs(p.At.X) > 9 && Math.Abs(p.At.X) < 18));
            var point = strip.Where(p => p.At.Z < 18 && Math.Abs(p.At.X) < 0.5).Max(p => Light(p.Color));
            Assert.True(side.A > 200 && side.B > 200 && side.R < 60 && side.G < 110, $"{colorway}: the side is {side}");
            Assert.True(Light(below) < 60, $"{colorway}: the strip is {below}");
            Assert.True(point > 200, $"{colorway}: the player light is {point:0}");
        }

        // ── how the model shows a picture ───────────────────────────

        /// <summary>A place on a part: where it is, how much it faces the
        /// reader, and its color in the part's picture.</summary>
        private record struct Place(Point3D At, double Facing, Color Color);

        /// <summary>The signs' overlay and the clear plastic, with the
        /// strength of its highlight. The model adds them last.</summary>
        private static (List<Place> Signs, List<Place> Clear, double Highlight) Faces(ControllerModelBase model)
        {
            var parts = model.model3DGroup.Children.OfType<Model3DGroup>().ToList();
            var clear = parts[^2];
            var gloss = ((MaterialGroup)clear.Children.OfType<GeometryModel3D>().First().Material)
                .Children.OfType<SpecularMaterial>().Single();
            return (Shown(parts[^3]), Shown(clear), gloss.Brush.Opacity);
        }

        /// <summary>How light a color looks below a cover that faces the
        /// reader and the light: the light on it is 1.3 times its color, cut
        /// off at white, and the cover adds its white and its highlight.</summary>
        private static double Seen(Color below, Color cover)
            => Math.Min(255, Light(below) * 1.3) * (1 - cover.A / 255.0) + Math.Min(255, Light(cover) * 1.3) * cover.A / 255.0;

        private static double Light(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

        private static bool Over(Rect3D part, Point3D p)
            => p.X > part.X && p.X < part.X + part.SizeX && p.Z > part.Z && p.Z < part.Z + part.SizeZ && p.Y < 0;

        /// <summary>Whether a place is where the sign of a small button is
        /// printed.</summary>
        private static bool Above(Rect3D button, Point3D p)
            => p.Z > button.Z + button.SizeZ && p.Z < button.Z + button.SizeZ + 5
               && p.X > button.X - 4 && p.X < button.X + button.SizeX + 4 && p.Y < 0;

        private static Color Median(IEnumerable<Place> places)
        {
            var all = places.Select(p => p.Color).ToList();
            Assert.NotEmpty(all);
            byte Middle(Func<Color, byte> part) => all.Select(part).OrderBy(v => v).ElementAt(all.Count / 2);
            return Color.FromArgb(Middle(c => c.A), Middle(c => c.R), Middle(c => c.G), Middle(c => c.B));
        }

        /// <summary>Places on a part, a tenth of a millimeter to a third
        /// apart, without the signs that ride it. A large part is read only
        /// where asked.</summary>
        private static List<Place> Shown(Model3DGroup part, Func<Point3D, bool> where = null)
        {
            var places = new List<Place>();
            var geometry = part.Children.OfType<GeometryModel3D>().First();
            var picture = Picture(geometry);
            var mesh = (MeshGeometry3D)geometry.Geometry;
            for (int i = 0; i + 2 < mesh.TriangleIndices.Count; i += 3)
            {
                int a = mesh.TriangleIndices[i], b = mesh.TriangleIndices[i + 1], c = mesh.TriangleIndices[i + 2];
                Point3D p = mesh.Positions[a], q = mesh.Positions[b], r = mesh.Positions[c];
                if (where != null && !where(p + (q - p) / 3 + (r - p) / 3)) continue;
                Vector3D facing = Vector3D.CrossProduct(q - p, r - p);
                if (facing.Length < 1e-9) continue;
                facing.Normalize();
                Point t = mesh.TextureCoordinates[a], u = mesh.TextureCoordinates[b], v = mesh.TextureCoordinates[c];
                int steps = Math.Clamp((int)(Math.Max((q - p).Length, (r - p).Length) / 0.15), 1, 24);
                for (int j = 0; j < steps; j++)
                    for (int k = 0; j + k < steps; k++)
                    {
                        double x = (j + 1 / 3.0) / steps, y = (k + 1 / 3.0) / steps;
                        Point at = t + (u - t) * x + (v - t) * y;
                        places.Add(new Place(p + (q - p) * x + (r - p) * y, -facing.Y, picture.At(at.X, at.Y)));
                    }
            }
            return places;
        }

        private static Art Picture(GeometryModel3D geometry)
        {
            var material = geometry.Material is MaterialGroup group
                ? group.Children.OfType<DiffuseMaterial>().First() : (DiffuseMaterial)geometry.Material;
            var brush = (ImageBrush)material.Brush;
            return new Art((BitmapSource)brush.ImageSource, brush.Opacity);
        }

        private sealed class Art
        {
            private static readonly Dictionary<BitmapSource, byte[]> s_read = new();
            private readonly byte[] _pixels;
            private readonly int _width, _height;
            private readonly double _opacity;

            public Art(BitmapSource picture, double opacity)
            {
                (_width, _height, _opacity) = (picture.PixelWidth, picture.PixelHeight, opacity);
                lock (s_read)
                {
                    if (!s_read.TryGetValue(picture, out _pixels))
                    {
                        _pixels = new byte[_width * _height * 4];
                        new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(_pixels, _width * 4, 0);
                        s_read[picture] = _pixels;
                    }
                }
            }

            public Color At(double x, double y)
            {
                int column = Math.Clamp((int)(x * _width), 0, _width - 1), row = Math.Clamp((int)(y * _height), 0, _height - 1);
                int i = (row * _width + column) * 4;
                return Color.FromArgb((byte)(_pixels[i + 3] * _opacity), _pixels[i + 2], _pixels[i + 1], _pixels[i]);
            }
        }
    }
}
