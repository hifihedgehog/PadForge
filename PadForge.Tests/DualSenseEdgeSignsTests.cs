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
    /// The signs and the colors of the DualSense Edge's model.
    ///
    /// <para>Most of them lie in one picture, and it had them in colors
    /// that hid them or made them glare: create and options white on the
    /// white shell, the symbols on the touchpad black on its black, the
    /// arrows and the four symbols pure white. The words on the back were
    /// thicker than the real ones and ended in SONY without its registered
    /// sign. The black parts were navy or gray, and the light a pale blue.
    /// tools/dualsense_edge_signs.py mends them from Sony's own pictures.
    /// Everything is looked at here through the loaded model, so a sign that
    /// is missing, mirrored, out of place or in another color fails and
    /// shows what was found.</para>
    /// </summary>
    public class DualSenseEdgeSignsTests
    {
        private static readonly Vector3D Front = new(0, -1, 0), Behind = new(0, 1, 0), Above = new(0, 0, 1), Below = new(0, 0, -1);
        private static readonly Color Words = Color.FromRgb(0x50, 0x54, 0x5C);

        /// <summary>SONY with its registered sign, as the back shows
        /// it.</summary>
        private static readonly string[] Maker =
        {
            ".................................................###....",
            "...####.##....#####................####..####..#....#...",
            ".##....###...##...###...###....##...###...##.........#..",
            ".##.....##..##.....###..####...#.....##..##...#....#..#.",
            ".######....###......##..#.###..#.....#####....#....#..#.",
            "..########.###......##..#..#####......###.....#..##...#.",
            ".#.....###..##.....###..#...####.......##.....#....#..#.",
            ".##.....##..###....##...#....###.......##.....#.........",
            ".#.######.....######...####...##.....#####.....#.....#..",
            "................................................####....",
        };

        /// <summary>L B stands beside the lever on the pad's left side,
        /// which is on the right from behind.</summary>
        private static readonly string[] LeftBack =
        {
            "........................",
            ".........##############.",
            ".........#............#.",
            ".#.......#..######....#.",
            ".#.......#..##...##...#.",
            ".#.......#..##....#...#.",
            ".#.......#..##...##...#.",
            ".#.......#..######....#.",
            ".#.......#..#######...#.",
            ".#.......#..##....#...#.",
            ".#.......#..##....##..#.",
            ".#.......#..##....#...#.",
            ".######..#..#######...#.",
            ".........#............#.",
            ".........##..........##.",
            "...........##########...",
        };

        /// <summary>The signs whose shape is new, each with the side it is
        /// seen from and its place there in millimeters: left, top, right,
        /// bottom.</summary>
        public static IEnumerable<object[]> Redrawn() => new[]
        {
            new object[] { "create", "front", new[] { -39.8, 47.0, -36.4, 45.0 }, new byte[] { 140, 148, 158 }, new[]
            {
                ".................",
                "........#........",
                "........#........",
                "........#........",
                ".##.....#.....#..",
                "..#.....#.....#..",
                "..##....#....##..",
                "...#....#....#...",
                "...##.......##...",
                ".................",
            } },
            new object[] { "options", "front", new[] { 37.0, 47.0, 39.4, 45.0 }, new byte[] { 140, 148, 158 }, new[]
            {
                "............",
                ".##########.",
                "............",
                "............",
                "............",
                ".##########.",
                "............",
                "............",
                "............",
                ".##########.",
            } },
            new object[] { "the left switch's marks", "behind", new[] { 22.6, 40.0, 27.0, 30.0 }, new byte[] { 126, 136, 148 }, new[]
            {
                "......................",
                "......................",
                ".....###############..",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                ".............######...",
                ".............######...",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                "................####..",
                "......................",
                "......................",
                "......................",
            } },
            new object[] { "the right switch's marks", "behind", new[] { -27.0, 40.0, -22.6, 30.0 }, new byte[] { 126, 136, 148 }, new[]
            {
                "......................",
                "......................",
                "..###############.....",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                "...#######............",
                "...######.............",
                "......................",
                "......................",
                "......................",
                "......................",
                "......................",
                "..####................",
                "......................",
                "......................",
                "......................",
            } },
        };

        [Theory]
        [MemberData(nameof(Redrawn))]
        public void TheSmallSignsHaveTheirShapeAndColor(string sign, string side, double[] place, byte[] color, string[] picture)
        {
            using var model = new ControllerModelDualSenseEdge();
            var seen = Look(Printed(model), side == "front" ? Front : Behind, place, picture[0].Length, picture.Length);
            Same(picture, seen.Select(row => string.Concat(row.Select(c => c.A > 127 ? '#' : '.'))).ToArray(), sign);
            HasColor(seen, color, sign);
        }

        /// <summary>The other printed signs kept their shape and got the
        /// color they have on the real pad: light gray on the keys, dim over
        /// the port and on the button for the microphone.</summary>
        [Theory]
        [InlineData("triangle", "front", 45.3, 39.3, 54.5, 30.1, 156, 158, 168)]
        [InlineData("circle", "front", 57.0, 27.7, 66.5, 18.4, 156, 158, 168)]
        [InlineData("cross", "front", 45.3, 16.0, 54.5, 6.8, 156, 158, 168)]
        [InlineData("square", "front", 33.6, 27.6, 42.7, 18.5, 156, 158, 168)]
        [InlineData("up", "front", -51.7, 33.4, -48.1, 31.3, 156, 158, 168)]
        [InlineData("down", "front", -51.7, 13.2, -48.1, 11.1, 156, 158, 168)]
        [InlineData("left", "front", -61.0, 24.1, -59.0, 20.4, 156, 158, 168)]
        [InlineData("right", "front", -40.8, 24.1, -38.8, 20.4, 156, 158, 168)]
        [InlineData("microphone", "front", -2.1, -10.7, 2.1, -13.3, 80, 84, 92)]
        [InlineData("SONY over the port", "above", -7.6, -8.2, 7.6, -12.3, 80, 84, 92)]
        public void ThePrintedSignsAreGray(string sign, string side, double left, double top, double right, double bottom,
            byte red, byte green, byte blue)
        {
            using var model = new ControllerModelDualSenseEdge();
            var seen = Look(Printed(model), side == "front" ? Front : Above, new[] { left, top, right, bottom }, 40, 40);
            HasColor(seen, new[] { red, green, blue }, sign);
            Assert.InRange(seen.Sum(row => row.Count(c => c.A > 127)), 40, 1000);
        }

        /// <summary>The symbols on the touchpad are glossy on the real one.
        /// They catch the light and show lighter than the pad, the upper
        /// rows more than the lower ones.</summary>
        [Fact]
        public void TheTouchpadsSymbolsAreLighterThanThePad()
        {
            using var model = new ControllerModelDualSenseEdge();
            int Brightest(Model3DGroup part, double top) => Look(part, Front, new[] { -20, top, 20, top - 4 }, 200, 20)
                .SelectMany(row => row).Where(c => c.A > 127).Max(c => c.G);

            int pad = Brightest(model.Touchpad, 35);
            int[] signs = new[] { 47.0, 36.0, 26.0 }.Select(top => Brightest(Printed(model), top)).ToArray();
            Assert.All(signs, s => Assert.True(s > pad + 45, $"a symbol of {s} on a pad of {pad}"));
            Assert.True(signs[0] > signs[1] && signs[1] > signs[2], string.Join(", ", signs));
        }

        /// <summary>The two Fn signs ride their buttons, on the side that
        /// looks down.</summary>
        [Theory]
        [InlineData("LeftFunction")]
        [InlineData("RightFunction")]
        public void TheFnSignsAreGray(string button)
        {
            using var model = new ControllerModelDualSenseEdge();
            var sign = Assert.Single(model.ButtonMap[button][0].Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            var place = sign.Bounds;
            HasColor(Look(new() { Children = { sign } }, Below,
                new[] { -place.X - place.SizeX, place.Y + place.SizeY, -place.X, place.Y }, 60, 40), new byte[] { 128, 131, 140 }, button);
        }

        /// <summary>L1, L2, R1 and R2 are thin black letters that ride their
        /// buttons. The bold ones that stood there filled two fifths of their
        /// place and more.</summary>
        [Theory]
        [InlineData("L1", -43.65, -5.64, -40.74, -8.08)]
        [InlineData("R1", 40.10, -5.66, 43.40, -8.07)]
        [InlineData("L2", -43.67, 6.51, -40.27, 4.06)]
        [InlineData("R2", 40.14, 6.54, 43.92, 4.11)]
        public void TheShoulderButtonsHaveThinLetters(string sign, double left, double back, double right, double front)
        {
            using var model = new ControllerModelDualSenseEdge();
            var button = sign switch
            {
                "L1" => model.ButtonMap["LeftShoulder"][0],
                "R1" => model.ButtonMap["RightShoulder"][0],
                "L2" => model.LeftShoulderTrigger,
                _ => model.RightShoulderTrigger,
            };
            var print = Assert.Single(button.Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            var seen = Look(new Model3DGroup { Children = { print } }, Above, new[] { left, back, right, front }, 90, 70);
            HasColor(seen, new byte[] { 0, 0, 0 }, sign);
            Assert.InRange(seen.Average(row => row.Average(c => c.A > 127 ? 1.0 : 0.0)), 0.08, 0.22);
        }

        /// <summary>The words on the back are shapes of one color. They lie
        /// on the shell, face the reader who turned the pad over, and belong
        /// to no button.</summary>
        [Fact]
        public void TheBackCarriesItsWords()
        {
            using var model = new ControllerModelDualSenseEdge();
            var words = Assert.Single(model.DefaultMaterials,
                kv => kv.Value is DiffuseMaterial { Brush: SolidColorBrush b } && b.Color == Words).Key;
            Assert.Contains(words, model.model3DGroup.Children);
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(words));
            Assert.False(model.ClickMap.ContainsKey(words));

            string[] Cut(double left, double top, double right, double bottom, string[] like)
                => Look(words, Behind, new[] { left, top, right, bottom }, like[0].Length, like.Length)
                    .Select(row => string.Concat(row.Select(c => c.A > 127 ? '#' : '.'))).ToArray();
            Same(Maker, Cut(-7.0, -1.6, 7.0, -3.9, Maker), "SONY");
            Same(LeftBack, Cut(22.4, -1.4, 27.1, -4.45, LeftBack), "L B");

            var shell = Triangles(model.MainBody);
            foreach (var (at, _) in Triangles(words))
            {
                Assert.True(Vector3D.DotProduct(Vector3D.CrossProduct(at[1] - at[0], at[2] - at[0]), Behind) > 0, $"a word faces inward at {at[0]}");
                foreach (var p in at)
                    Assert.InRange(p.Y - Hit(shell, Behind, new Point(-p.X, p.Z)).Depth, 0.04, 0.12);
            }
        }

        /// <summary>What shows at places all over the pad: each black part
        /// in its own black, the light in its deep blue.</summary>
        [Fact]
        public void EveryPartHasTheColorOfTheRealOne()
        {
            using var model = new ControllerModelDualSenseEdge();
            var parts = Drawn(model);
            var wrong = new List<string>();
            foreach (var (part, viewer, x, y, color) in new (string, Vector3D, double, double, byte[])[]
            {
                ("the front cover", Front, 12, 8, new byte[] { 19, 20, 23 }),
                ("a hole of the loudspeaker", Front, 0, 12.4, new byte[] { 4, 4, 5 }),
                ("the ring around the left stick", Front, -25.7, 10.6, new byte[] { 19, 20, 23 }),
                ("the ring around the right stick", Front, 25.7, 10.6, new byte[] { 19, 20, 23 }),
                ("the left stick's cap", Front, -25.7, 0, new byte[] { 40, 42, 46 }),
                ("the right stick's cap", Front, 25.7, 0, new byte[] { 40, 42, 46 }),
                ("L1", Above, -50, -12, new byte[] { 36, 38, 42 }),
                ("R1", Above, 50, -12, new byte[] { 36, 38, 42 }),
                ("L2", Above, -50, 4, new byte[] { 36, 38, 42 }),
                ("R2", Above, 50, 4, new byte[] { 36, 38, 42 }),
                ("the strip behind the touchpad", Above, 0, -18.5, new byte[] { 10, 10, 12 }),
                ("the gap around create", Front, -39.3, 40.6, new byte[] { 24, 25, 28 }),
                ("the gap around options", Front, 39.3, 40.6, new byte[] { 24, 25, 28 }),
                ("the button for the microphone", Front, 1.5, -8.2, new byte[] { 80, 83, 88 }),
                ("the left light at its top", Front, -33.6, 46, new byte[] { 12, 66, 232 }),
                ("the left light at its foot", Front, -29.5, 20, new byte[] { 12, 66, 232 }),
                ("the right light at its top", Front, 33.6, 46, new byte[] { 12, 66, 232 }),
                ("the right light at its foot", Front, 29.5, 20, new byte[] { 12, 66, 232 }),
            })
            {
                var seen = Nearest(parts, viewer, new Point(x, y)).Color;
                if (Math.Abs(seen.R - color[0]) > 4 || Math.Abs(seen.G - color[1]) > 4 || Math.Abs(seen.B - color[2]) > 4)
                    wrong.Add($"{part} is {seen}");
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        /// <summary>The front cover and the rings around the sticks are
        /// glossy on the real one. A part is glossy as a whole or not at
        /// all, so the cover is one of its own. It is drawn before the signs
        /// and the clear plastic on it, and takes no click.</summary>
        [Fact]
        public void TheFrontCoverAndTheRingsAreGlossy()
        {
            using var model = new ControllerModelDualSenseEdge();
            var parts = Drawn(model);
            Model3DGroup At(double x, double z) => Nearest(parts, Front, new Point(x, z)).Part;

            var cover = At(12, 8);
            Assert.NotSame(model.MainBody, cover);
            Assert.Same(cover, model.model3DGroup.Children[0]);
            Assert.DoesNotContain(model.ButtonMap.Values, of => of.Contains(cover));
            Assert.False(model.ClickMap.ContainsKey(cover));
            foreach (var part in new[] { cover, At(-25.7, 10.6), At(25.7, 10.6) })
                Assert.Contains(Assert.IsType<MaterialGroup>(model.DefaultMaterials[part]).Children, m => m is SpecularMaterial);
        }

        /// <summary>The rubber on the rim of a stick has a raised pattern of
        /// small stars, 35 a turn. The picture has it as light and
        /// dark.</summary>
        [Theory]
        [InlineData(-1)]
        [InlineData(1)]
        public void TheRimsOfTheSticksCarryStars(int side)
        {
            using var model = new ControllerModelDualSenseEdge();
            var stick = side < 0 ? model.LeftThumbRing : model.RightThumbRing;
            var rim = Assert.Single(stick.Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            var parts = Drawn(new Model3DGroup { Children = { rim } });
            double x = rim.Bounds.X + rim.Bounds.SizeX / 2, z = rim.Bounds.Z + rim.Bounds.SizeZ / 2;
            var shade = Enumerable.Range(0, 720).Select(i => (double)Nearest(parts, Front,
                new Point(x + 5.4 * Math.Sin(i * Math.PI / 360), z + 5.4 * Math.Cos(i * Math.PI / 360))).Color.G).ToArray();

            // How strongly the shade comes and goes so many times a turn.
            double Swing(int times) => new Vector(shade.Select((s, i) => s * Math.Cos(times * i * Math.PI / 360)).Average(),
                shade.Select((s, i) => s * Math.Sin(times * i * Math.PI / 360)).Average()).Length * 2;
            Assert.Equal(35, Enumerable.Range(5, 100).MaxBy(Swing));
            Assert.InRange(Swing(35), 3, 12);
        }

        /// <summary>A slot between SONY and the release switch is not there
        /// on the real one. The plate runs on over its place.</summary>
        [Fact]
        public void TheBackHasNoSpareSlot()
        {
            using var model = new ControllerModelDualSenseEdge();
            var shell = Triangles(model.MainBody);
            foreach (double z in new[] { -7.6, -7.0, -6.4 })
                foreach (double x in new[] { -4.0, -2.0, 0.0, 2.0, 4.0 })
                    Assert.Equal(Hit(shell, Behind, new Point(6, z)).Depth, Hit(shell, Behind, new Point(x, z)).Depth, 0.01);
        }

        // ── Looking at a model ──────────────────────────

        /// <summary>The printed layer: the part that shows the same picture
        /// as the Fn signs and belongs to nobody.</summary>
        private static Model3DGroup Printed(ControllerModelBase model)
        {
            var print = model.ButtonMap["LeftFunction"][0].Children.OfType<GeometryModel3D>().Single(model.RiderDecals.Contains).Material;
            return Assert.Single(model.DefaultMaterials, kv => kv.Value == print).Key;
        }

        private static void HasColor(Color[][] seen, byte[] color, string sign)
        {
            var found = seen.SelectMany(row => row).Where(c => c.A > 127).ToList();
            Assert.True(found.Count > 0, $"{sign} is missing");
            Assert.All(found, c => Assert.True(Math.Abs(c.R - color[0]) < 3 && Math.Abs(c.G - color[1]) < 3 && Math.Abs(c.B - color[2]) < 3,
                $"{sign} is {c}"));
        }

        private static void Same(string[] expected, string[] found, string sign)
            => Assert.True(expected.SequenceEqual(found),
                $"{sign}, expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", found));

        /// <summary>A place on a part as rows of cells, top row first, each
        /// with the color of the part's picture there. What the part leaves
        /// open is transparent.</summary>
        private static Color[][] Look(Model3DGroup part, Vector3D viewer, double[] place, int columns, int rows)
        {
            var triangles = Triangles(part);
            var color = Paint(part.Children.OfType<GeometryModel3D>().First().Material);
            return Enumerable.Range(0, rows).Select(row => Enumerable.Range(0, columns).Select(column =>
            {
                var hit = Hit(triangles, viewer, new Point(place[0] + (column + 0.5) * (place[2] - place[0]) / columns,
                    place[1] - (row + 0.5) * (place[1] - place[3]) / rows));
                return double.IsNegativeInfinity(hit.Depth) ? Colors.Transparent : color(hit.Place);
            }).ToArray()).ToArray();
        }

        /// <summary>The color of a material at a place of its
        /// picture.</summary>
        private static Func<Point, Color> Paint(Material material)
        {
            var brush = ((material as MaterialGroup)?.Children.OfType<DiffuseMaterial>().First() ?? (DiffuseMaterial)material).Brush;
            if (brush is SolidColorBrush solid) return _ => solid.Color;
            var picture = new FormatConvertedBitmap((BitmapSource)((ImageBrush)brush).ImageSource, PixelFormats.Bgra32, null, 0);
            int wide = picture.PixelWidth, high = picture.PixelHeight;
            var pixels = new byte[wide * high * 4];
            picture.CopyPixels(pixels, wide * 4, 0);
            return at =>
            {
                int i = (Math.Clamp((int)(at.Y * high), 0, high - 1) * wide + Math.Clamp((int)(at.X * wide), 0, wide - 1)) * 4;
                return Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]);
            };
        }

        /// <summary>Everything a model draws: each part with its triangles
        /// and its colors.</summary>
        private static List<(Model3DGroup Part, List<(Point3D[] At, Point[] Place)> Triangles, Func<Point, Color> Color)> Drawn(ControllerModelBase model)
            => model.model3DGroup.Children.OfType<Model3DGroup>().SelectMany(Drawn).ToList();

        private static List<(Model3DGroup Part, List<(Point3D[] At, Point[] Place)> Triangles, Func<Point, Color> Color)> Drawn(Model3DGroup part)
            => part.Children.OfType<GeometryModel3D>().GroupBy(g => g.Material)
                .Select(g => (part, Triangles(g), Paint(g.Key))).ToList();

        /// <summary>The part that shows at a place, and its color
        /// there.</summary>
        private static (Model3DGroup Part, Color Color) Nearest(
            List<(Model3DGroup Part, List<(Point3D[] At, Point[] Place)> Triangles, Func<Point, Color> Color)> parts, Vector3D viewer, Point p)
            => parts.Select(part => (part.Part, part.Color, Hit: Hit(part.Triangles, viewer, p)))
                .Where(q => !double.IsNegativeInfinity(q.Hit.Depth)).OrderByDescending(q => q.Hit.Depth)
                .Select(q => (q.Part, Color: q.Color(q.Hit.Place))).FirstOrDefault(q => q.Color.A > 127);

        /// <summary>Where a line of sight meets the nearest triangle that
        /// faces the viewer: how far it lies toward him and its place in the
        /// picture.</summary>
        private static (double Depth, Point Place) Hit(List<(Point3D[] At, Point[] Place)> triangles, Vector3D viewer, Point p)
        {
            var up = Math.Abs(viewer.Z) > 0.5 ? Behind : Above;
            var right = Vector3D.CrossProduct(up, viewer);
            (double Depth, Point Place) nearest = (double.NegativeInfinity, default);
            foreach (var (at, place) in triangles)
            {
                double X(int i) => Vector3D.DotProduct((Vector3D)at[i], right) - p.X;
                double Y(int i) => Vector3D.DotProduct((Vector3D)at[i], up) - p.Y;
                double area = (X(1) - X(0)) * (Y(2) - Y(0)) - (Y(1) - Y(0)) * (X(2) - X(0));
                if (area < 1e-9) continue;
                double a = (X(1) * Y(2) - Y(1) * X(2)) / area, b = (X(2) * Y(0) - Y(2) * X(0)) / area, c = 1 - a - b;
                if (a < -1e-6 || b < -1e-6 || c < -1e-6) continue;
                double depth = Vector3D.DotProduct(a * (Vector3D)at[0] + b * (Vector3D)at[1] + c * (Vector3D)at[2], viewer);
                if (depth > nearest.Depth)
                    nearest = (depth, (Point)(a * (Vector)place[0] + b * (Vector)place[1] + c * (Vector)place[2]));
            }
            return nearest;
        }

        private static List<(Point3D[] At, Point[] Place)> Triangles(Model3DGroup part)
            => Triangles(part.Children.OfType<GeometryModel3D>());

        private static List<(Point3D[] At, Point[] Place)> Triangles(IEnumerable<GeometryModel3D> shapes)
        {
            var list = new List<(Point3D[], Point[])>();
            foreach (var mesh in shapes.Select(g => (MeshGeometry3D)g.Geometry))
            {
                var at = mesh.Positions.ToArray();
                var place = mesh.TextureCoordinates.ToArray();
                var corner = mesh.TriangleIndices.ToArray();
                for (int i = 0; i + 2 < corner.Length; i += 3)
                {
                    var c = corner[i..(i + 3)];
                    list.Add((c.Select(k => at[k]).ToArray(), c.Select(k => k < place.Length ? place[k] : default).ToArray()));
                }
            }
            Assert.NotEmpty(list);
            return list;
        }
    }
}
