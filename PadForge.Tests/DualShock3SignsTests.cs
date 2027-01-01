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
    /// What is printed on the DualShock 3 model, and how its keys stand in
    /// the shell.
    ///
    /// <para>The bought model held every sign in its one picture, at eight
    /// points to the millimeter. The lines of the four symbols were too
    /// heavy, the square was purple, SONY, SELECT and START were blurred,
    /// the field for the label on the back was empty and the keys stood in
    /// fields as dark as the gaps. tools/dualshock3_signs.py makes the
    /// signs as meshes and rebuilds the keys. Each sign is read back out of
    /// the loaded model here as a small picture, so one that is mirrored,
    /// upside down, missing or on the wrong button fails and shows what it
    /// found.</para>
    /// </summary>
    public class DualShock3SignsTests
    {
        private static readonly Color Silver = Color.FromRgb(0xA8, 0xA9, 0xAD);
        private static readonly Color Gray = Color.FromRgb(0xD2, 0xD4, 0xD8);
        private static readonly Vector3D Front = new(0, -1, 0), Behind = new(0, 1, 0);

        private static readonly Dictionary<string, (Color Color, string[] Picture)> Signs = new()
        {
            ["ButtonA"] = (Color.FromRgb(0x8E, 0xB8, 0xFF), new[]
            {
                ".#...........#.",
                "###.........###",
                ".###.......###.",
                "..###.....###..",
                "...###...###...",
                "....###.###....",
                ".....##.##.....",
                "......###......",
                ".....##.##.....",
                "....###.###....",
                "...###...###...",
                "..###.....###..",
                ".###.......###.",
                "###.........###",
                ".#...........#.",
            }),
            ["ButtonB"] = (Color.FromRgb(0xFF, 0x64, 0x64), new[]
            {
                "......#####......",
                "....###...###....",
                "..###.......###..",
                "..#...........#..",
                ".##...........##.",
                ".#.............#.",
                "##.............##",
                "#...............#",
                "#...............#",
                "#...............#",
                "##.............##",
                ".#.............#.",
                ".##...........##.",
                "..#...........#..",
                "...##.......##...",
                "....###...###....",
                "......#####......",
            }),
            ["ButtonX"] = (Color.FromRgb(0xFF, 0xA0, 0xE6), new[]
            {
                "#############",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "#...........#",
                "############.",
            }),
            ["ButtonY"] = (Color.FromRgb(0x42, 0xDE, 0xC8), new[]
            {
                "........#........",
                "........#........",
                ".......###.......",
                ".......#.#.......",
                "......##.##......",
                ".....##...##.....",
                ".....#.....#.....",
                "....##.....##....",
                "....#.......#....",
                "...##.......##...",
                "...#.........#...",
                "..##.........##..",
                ".##...........##.",
                ".#.............#.",
                "#################",
            }),
            ["ButtonGuide"] = (Silver, new[]
            {
                ".........##.............",
                ".........######.........",
                ".........########.......",
                ".........####.####......",
                ".........####.####......",
                ".........####.#####.....",
                ".........####.#####.....",
                ".........####.#####.....",
                ".........####.#####.....",
                ".........####.####......",
                ".......#.####...........",
                "....####.####..######...",
                "..######.####.##########",
                "#####....####.##....####",
                "####..##.####....######.",
                "..######.####.######....",
                ".........####.###.......",
                "...........##...........",
            }),
        };

        private static readonly string[] Maker =
        {
            "..####.#....######...###...####.#####.####",
            "##....##...##....##...###....#...###...##.",
            "##.....#..###.....##..####...#....###.##..",
            "#######...##......##..#.###..#.....####...",
            "..######..##......##..#..###.#......##....",
            "#.....###.###.....##..#...####......##....",
            "##.....#...##....##...#....###......##....",
            "#.#####......#####...####...##....######..",
        };

        private static readonly string[] Select =
        {
            ".#####...######.##.....######...#####..#######",
            "##...##..#......##.....#.......##...##....#...",
            "##.......#......##.....#.......#.....#....#...",
            ".####....#####..##.....######.##..........#...",
            "...####..#......##.....#......##..........#...",
            "#.....#..#......##.....#.......#.....#....#...",
            "##...##..#......##.....#.......##...##....#...",
            ".#####...######.######.######...#####.....#...",
        };

        private static readonly string[] Start =
        {
            ".#####..#######...#....#######.#######",
            "##...##...##.....###...##....#....#...",
            "##........##.....#.#...##....#....#...",
            ".####.....##....##.##..##...##....#...",
            "...####...##....#...#..#######....#...",
            "#.....#...##....######.##....#....#...",
            "##...##...##...#.....#.##....#....#...",
            ".#####....##...#.....#.##....#....#...",
        };

        /// <summary>Two parts of the label as they look from behind: SONY
        /// with the sign beside it, and the marks of the FCC and
        /// UL.</summary>
        private static readonly string[] LabelMaker =
        {
            "....................................................###.....",
            "....#####.#.....#####....####...####.#####..####..#.........",
            "..###...###...###...###...####...##...###....##..#.###..#...",
            "..##......#..###.....###..#####..##....###..##.....#..#.....",
            "..#######....###......##..##.###.##.....#####......###...#..",
            "...########..##.......##..##..#####......###.......#........",
            "..#......##..###.....###..##...####......###.....#.#..#.....",
            "..##.....##...###....##...##....###......###............#...",
            "..#.######.....#######...####....##.....#####......#..#.....",
            "............................................................",
        };

        private static readonly string[] LabelMarks =
        {
            "........................................................",
            "...................................#######..............",
            "..................................##########............",
            ".......##..#..#.......#.........####.....####...........",
            "........#.#.##.#......##.......####........###..........",
            "........#...##.##.#.#.##.......#####.##.....###.........",
            "..........#.##.##.#.####......###.##.##......##.........",
            ".#.#...##.####.##.#.##..#.....##..##.##.#....###........",
            "..............................##..##.##.#....###........",
            "..............................##..##.##.#.....##........",
            "..........................###.##..##.##.#.....##.#.####.",
            "..########......#.........#...##...###..#....###.#.##...",
            ".#########...########.....#...###.......#....###.#.#.##.",
            ".#########.###########....#.#.###.......###..##..#.##.#.",
            ".###......####.###.####...##...###......###.###..##.###.",
            ".###......###.######.###........###........###..........",
            ".###.....###.########............#####..#####...........",
            ".###.....##.###....##.............##########............",
            ".##########.##......................#####...............",
            ".##########.##..........................................",
            ".###.....##.##................#..#.##.##.##.###.........",
            ".###.....######...###.........#..#.#..#..#..#.#.........",
            ".###.....###.########.........#..#.##.#..##.#.#.........",
            ".###......###.#####.###.......#..#..#.#..#..#.#.........",
            ".###.......####...#####.......####.##.#..##.##..........",
            ".###........#########.....#..#..#.###.#..#..#..###..#...",
            ".###..........######......#.#.##.##..#.##.##.#....##....",
            ".........................#..#..#..###.##.#.#...##.##....",
        };

        public static TheoryData<string> SignedButtons() => new(Signs.Keys);

        /// <summary>The sign has its own color, lights when its button does,
        /// and leaves the click to the button behind it.</summary>
        [Theory]
        [MemberData(nameof(SignedButtons))]
        public void TheButtonCarriesItsOwnSign(string button)
        {
            using var model = Load();
            var parts = model.ButtonMap[button];
            Assert.True(parts.Count == 2, $"{button} has {parts.Count} parts, not a button and a sign");
            var (cap, sign) = (parts[0], parts[1]);
            var (color, picture) = Signs[button];

            Same(picture, Drawn(Triangles(sign), picture, Front));
            Assert.Equal(color, ColorOf(model.DefaultMaterials[sign]));
            Assert.All(sign.Children.OfType<GeometryModel3D>(), g => Assert.Equal(color, ColorOf(g.Material)));
            LiesOn(Triangles(sign), Triangles(cap), Front);

            Assert.True(model.HighlightMaterials.ContainsKey(sign), $"the sign on {button} stays dark when the button lights");
            Assert.Equal(button, model.ClickMap[cap]);
            Assert.False(model.ClickMap.ContainsKey(sign), $"the sign on {button} takes the click itself");
            Assert.Contains(sign, model.model3DGroup.Children);
        }

        [Fact]
        public void TheFrontCarriesTheMakersNameAndTheTwoWords()
        {
            using var model = Load();
            var maker = Triangles(OnTheShell(model, m => ColorOf(m) == Silver));
            Same(Maker, Drawn(maker, Maker, Front));

            var words = Triangles(OnTheShell(model, m => ColorOf(m) == Gray));
            Same(Select, Drawn(words.Where(t => t.A.X < 0).ToList(), Select, Front));
            Same(Start, Drawn(words.Where(t => t.A.X > 0).ToList(), Start, Front));

            // Each word stands over its own key.
            foreach (var (button, side) in new[] { ("ButtonBack", -1), ("ButtonStart", 1) })
            {
                var key = model.ButtonMap[button][0].Bounds;
                var word = Corners(words).Where(p => p.X * side > 0).ToList();
                Assert.InRange(word.Min(p => p.Z) - (key.Z + key.SizeZ), 1.0, 4.0);
                Assert.InRange((word.Min(p => p.X) + word.Max(p => p.X)) / 2 - (key.X + key.SizeX / 2), -1.0, 1.0);
            }

            foreach (var sign in new[] { maker, words })
                LiesOn(sign, Triangles(model.MainBody), Front);
        }

        /// <summary>The label lies in its field on the back and its print
        /// reads the right way around.</summary>
        [Fact]
        public void TheBackCarriesTheLabel()
        {
            using var model = Load();
            var label = OnTheShell(model, m => PictureOf(m) is { } p && p != PictureOf(model.DefaultMaterials[model.MainBody]));
            LiesOn(Triangles(label), Triangles(model.MainBody), Behind);

            var at = label.Bounds;
            Assert.InRange(at.SizeX, 39.5, 40.2);
            Assert.InRange(at.SizeZ, 26.8, 27.4);

            // From behind, the label's left edge is at the largest X.
            var picture = Pixels.Of(label);
            string[] Part(double left, double top, double right, double bottom, string[] expected) =>
                Enumerable.Range(0, expected.Length).Select(row => string.Concat(Enumerable.Range(0, expected[0].Length)
                    .Select(column => picture.Tone(
                        at.X + at.SizeX * (1 - left - (column + 0.5) / expected[0].Length * (right - left)),
                        at.Z + at.SizeZ * (1 - top - (row + 0.5) / expected.Length * (bottom - top)), Behind) > 100 ? '#' : '.')))
                .ToArray();
            Same(LabelMaker, Part(0.02, 0.03, 0.42, 0.125, LabelMaker), 6);
            Same(LabelMarks, Part(0.61, 0.278, 0.97, 0.54, LabelMarks), 12);
        }

        /// <summary>The signs lie over places that are free of the former
        /// print, which would show beside their finer lines.</summary>
        [Fact]
        public void NothingOfTheFormerPrintIsLeft()
        {
            using var model = Load();
            var shell = Pixels.Of(model.MainBody);
            foreach (var word in new[] { new Rect(-13.8, 22.6, 26.9, 4.9), new Rect(-20.6, 16.0, 12.5, 2.3), new Rect(8.7, 16.0, 10.2, 2.3) })
                Even(Grid(word).Select(p => shell.Tone(p.X, p.Y, Front)), 34, 50);

            foreach (var button in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY" })
            {
                var cap = model.ButtonMap[button][0];
                Rect3D b = cap.Bounds;
                var picture = Pixels.Of(cap);
                Even(Grid(new Rect(b.X + 1.7, b.Z + 1.7, b.SizeX - 3.4, b.SizeZ - 3.4)).Select(p => picture.Tone(p.X, p.Y, Front)), 34, 46);
            }
        }

        /// <summary>The directional keys, SELECT and START stand in their
        /// holes with a dark gap all around, and the shell outside the gap is
        /// lighter.</summary>
        [Theory]
        [InlineData("DPadUp")]
        [InlineData("DPadDown")]
        [InlineData("DPadLeft")]
        [InlineData("DPadRight")]
        [InlineData("ButtonBack")]
        [InlineData("ButtonStart")]
        public void AGapRunsAroundTheKey(string button)
        {
            using var model = Load();
            var key = Assert.Single(model.ButtonMap[button]);
            var shell = Pixels.Of(model.MainBody);
            var foot = Triangles(key).Select(t => new[] { t.A, t.B, t.C }.Select(p => new Point(p.X, p.Z)).ToArray()).ToList();
            var middle = new Point(key.Bounds.X + key.Bounds.SizeX / 2, key.Bounds.Z + key.Bounds.SizeZ / 2);

            for (int turn = 0; turn < 36; turn++)
            {
                double angle = turn * Math.PI / 18;
                var way = new Vector(Math.Cos(angle), Math.Sin(angle));
                double edge = 0;
                while (foot.Any(t => Covers((t[0], t[1], t[2]), middle + (edge + 0.05) * way))) edge += 0.05;
                foreach (var (off, least, most) in new[] { (0.1, 0, 15), (0.2, 0, 15), (1.6, 24, 50) })
                {
                    var at = middle + (edge + off) * way;
                    double tone = shell.Tone(at.X, at.Y, Front);
                    Assert.True(tone >= least && tone <= most, $"a tone of {tone:F0} {off} mm beside {button} at {at}");
                }
            }

            // The key's own face is lighter than the gap.
            Assert.InRange(Pixels.Of(key).Tone(middle.X, middle.Y, Front), 30, 60);
        }

        /// <summary>The two cross-shaped fields are smooth, where the shell
        /// has a grain.</summary>
        [Fact]
        public void TheFieldsAreSmooth()
        {
            using var model = Load();
            var shell = Pixels.Of(model.MainBody);
            foreach (var place in new[] { new Rect(-65, 5.4, 1.2, 12.6), new Rect(-52.6, -6, 2.6, 2.2), new Rect(44, 9.8, 4.4, 4.2) })
            {
                var tones = Grid(place).Select(p => shell.Tone(p.X, p.Y, Front)).ToList();
                Assert.InRange(tones.Average(), 24, 34);
                Assert.True(tones.Max() - tones.Min() < 6, $"the field at {place} runs from {tones.Min():F0} to {tones.Max():F0}");
            }
        }

        /// <summary>The round buttons and the caps of the sticks have an
        /// outline of 30 sides and more.</summary>
        [Fact]
        public void TheRoundPartsAreRound()
        {
            using var model = Load();
            foreach (var part in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY", "ButtonGuide" }
                         .Select(b => model.ButtonMap[b][0]).Append(model.LeftThumbRing).Append(model.RightThumbRing))
            {
                Rect3D b = part.Bounds;
                double radius = Math.Max(b.SizeX, b.SizeZ) / 2;
                var center = new Point(b.X + b.SizeX / 2, b.Z + b.SizeZ / 2);
                int corners = Corners(Triangles(part)).Select(p => new Point(p.X, p.Z) - center)
                    .Where(v => v.Length > radius - 0.15).Select(v => Math.Round(Math.Atan2(v.Y, v.X), 1)).Distinct().Count();
                Assert.True(corners >= 30, $"an outline of {corners} corners at {center}");
            }
        }

        // ── Reading a model ─────────────────────────────

        private static ControllerModelBase Load() => ControllerModelBase.Create("DS3", null, false);

        /// <summary>The one part of some look that belongs to no button and
        /// takes no click.</summary>
        private static Model3DGroup OnTheShell(ControllerModelBase model, Func<Material, bool> look)
        {
            var part = Assert.Single(model.DefaultMaterials, kv => look(kv.Value)
                && !model.ButtonMap.Values.Any(parts => parts.Contains(kv.Key))).Key;
            Assert.Contains(part, model.model3DGroup.Children);
            Assert.False(model.ClickMap.ContainsKey(part));
            return part;
        }

        private static Color? ColorOf(Material material)
            => ((material as DiffuseMaterial)?.Brush as SolidColorBrush)?.Color;

        private static ImageSource PictureOf(Material material)
            => ((material as DiffuseMaterial)?.Brush as ImageBrush)?.ImageSource;

        private static List<(Point3D A, Point3D B, Point3D C)> Triangles(Model3DGroup part)
        {
            var list = new List<(Point3D, Point3D, Point3D)>();
            foreach (var mesh in part.Children.OfType<GeometryModel3D>().Select(g => (MeshGeometry3D)g.Geometry))
            {
                var at = mesh.Positions.ToArray();
                var corner = mesh.TriangleIndices.ToArray();
                for (int i = 0; i + 2 < corner.Length; i += 3)
                    list.Add((at[corner[i]], at[corner[i + 1]], at[corner[i + 2]]));
            }
            Assert.NotEmpty(list);
            return list;
        }

        private static IEnumerable<Point3D> Corners(List<(Point3D A, Point3D B, Point3D C)> triangles)
            => triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct();

        /// <summary>The model as a viewer sees it who stands in front of it
        /// or behind it. The pad's top edge is up.</summary>
        private static Func<Point3D, Point> SeenFrom(Vector3D viewer) => p => new Point(-viewer.Y * p.X, p.Z);

        private static double Side(Point from, Point to, Point p) => Vector.CrossProduct(to - from, p - from);

        private static bool Covers((Point A, Point B, Point C) t, Point p)
        {
            double a = Side(t.A, t.B, p), b = Side(t.B, t.C, p), c = Side(t.C, t.A, p);
            return (a >= 0 && b >= 0 && c >= 0) || (a <= 0 && b <= 0 && c <= 0);
        }

        private static IEnumerable<Point> Grid(Rect r)
            => from i in Enumerable.Range(0, 12) from j in Enumerable.Range(0, 8)
               select new Point(r.X + r.Width * i / 11, r.Y + r.Height * j / 7);

        private static void Even(IEnumerable<double> tones, double least, double most)
        {
            var all = tones.ToList();
            Assert.True(all.Min() >= least && all.Max() <= most, $"tones from {all.Min():F0} to {all.Max():F0}");
        }

        /// <summary>A part as rows of cells, top row first and as many across
        /// as in the expected picture: # where the middle of a cell is
        /// covered.</summary>
        private static string[] Drawn(List<(Point3D A, Point3D B, Point3D C)> part, string[] expected, Vector3D viewer)
        {
            var view = SeenFrom(viewer);
            var flat = part.Select(t => (A: view(t.A), B: view(t.B), C: view(t.C))).ToList();
            var all = flat.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            double left = all.Min(p => p.X), right = all.Max(p => p.X), low = all.Min(p => p.Y), high = all.Max(p => p.Y);
            int across = expected[0].Length;
            double cell = (right - left) / across;
            int rows = (int)Math.Round((high - low) / cell);
            return Enumerable.Range(0, rows).Select(row => string.Concat(Enumerable.Range(0, across).Select(column =>
            {
                var p = new Point(left + (column + 0.5) * cell, high - (row + 0.5) * (high - low) / rows);
                return flat.Any(t => Covers(t, p)) ? '#' : '.';
            }))).ToArray();
        }

        /// <summary>The two pictures are the same, but for so many cells on
        /// an edge.</summary>
        private static void Same(string[] expected, string[] actual, int apart = 2)
            => Assert.True(expected.Length == actual.Length
                && expected.Zip(actual, (e, a) => e.Zip(a, (x, y) => x == y ? 0 : 1).Sum()).Sum() <= apart,
                "expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", actual));

        /// <summary>A sign faces the viewer, and each of its corners stands
        /// just in front of the part behind it. The tool raises print by
        /// 0.08 mm.</summary>
        private static void LiesOn(List<(Point3D A, Point3D B, Point3D C)> sign, List<(Point3D A, Point3D B, Point3D C)> part, Vector3D viewer)
        {
            Assert.All(sign, t => Assert.True(Vector3D.DotProduct(Vector3D.CrossProduct(t.B - t.A, t.C - t.A), viewer) > 0,
                $"a piece of the sign at {t.A} faces away"));

            var view = SeenFrom(viewer);
            var seen = part.Select(t => (Flat: (A: view(t.A), B: view(t.B), C: view(t.C)), t.A, t.B, t.C)).ToList();
            foreach (var point in Corners(sign))
            {
                var p = view(point);
                double surface = double.NegativeInfinity;
                foreach (var (flat, a, b, c) in seen)
                    if (Mix(flat, p, a.Y, b.Y, c.Y) is var y && !double.IsNaN(y))
                        surface = Math.Max(surface, viewer.Y * y);
                Assert.True(surface > double.NegativeInfinity, $"nothing lies behind the print at {point}");
                Assert.InRange(viewer.Y * point.Y - surface, 0.04, 0.12);
            }
        }

        /// <summary>The value at a place in a triangle, from those at its
        /// corners. Outside the triangle there is none.</summary>
        private static double Mix((Point A, Point B, Point C) t, Point p, double atA, double atB, double atC)
        {
            double area = Side(t.A, t.B, t.C);
            double a = Side(t.B, t.C, p) / area, b = Side(t.C, t.A, p) / area, c = 1 - a - b;
            return a >= -0.001 && b >= -0.001 && c >= -0.001 ? a * atA + b * atB + c * atC : double.NaN;
        }

        /// <summary>A part with its picture: what tone a viewer sees at a
        /// place, from 0 to 255.</summary>
        private sealed class Pixels
        {
            private readonly List<(Point3D[] At, Point[] In)> _triangles = new();
            private readonly byte[] _tones;
            private readonly int _width, _height;

            private Pixels(Model3DGroup part)
            {
                foreach (var geometry in part.Children.OfType<GeometryModel3D>())
                {
                    var mesh = (MeshGeometry3D)geometry.Geometry;
                    var at = mesh.Positions.ToArray();
                    var place = mesh.TextureCoordinates.ToArray();
                    var corner = mesh.TriangleIndices.ToArray();
                    for (int i = 0; i + 2 < corner.Length; i += 3)
                        _triangles.Add((new[] { at[corner[i]], at[corner[i + 1]], at[corner[i + 2]] },
                            new[] { place[corner[i]], place[corner[i + 1]], place[corner[i + 2]] }));
                    if (_tones != null) continue;
                    var gray = new FormatConvertedBitmap((BitmapSource)PictureOf(geometry.Material), PixelFormats.Gray8, null, 0);
                    (_width, _height) = (gray.PixelWidth, gray.PixelHeight);
                    _tones = new byte[_width * _height];
                    gray.CopyPixels(_tones, _width, 0);
                }
            }

            public static Pixels Of(Model3DGroup part) => new(part);

            public double Tone(double x, double z, Vector3D viewer)
            {
                var view = SeenFrom(viewer);
                var p = view(new Point3D(x, 0, z));
                double nearest = double.NegativeInfinity, tone = double.NaN;
                foreach (var (at, place) in _triangles)
                {
                    var flat = (A: view(at[0]), B: view(at[1]), C: view(at[2]));
                    double near = viewer.Y * Mix(flat, p, at[0].Y, at[1].Y, at[2].Y);
                    if (!(near > nearest)) continue;
                    nearest = near;
                    int column = (int)(Mix(flat, p, place[0].X, place[1].X, place[2].X) * _width);
                    int row = (int)(Mix(flat, p, place[0].Y, place[1].Y, place[2].Y) * _height);
                    tone = _tones[Math.Clamp(row, 0, _height - 1) * _width + Math.Clamp(column, 0, _width - 1)];
                }
                Assert.False(double.IsNaN(tone), $"nothing to see at {x:F1}, {z:F1}");
                return tone;
            }
        }
    }
}
