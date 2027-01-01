using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What is printed on the DualShock 4's model and the colors of its
    /// parts, in both colorways.
    ///
    /// <para>The bought model had bold words, symbols and arrows in colors
    /// of its own, a plain touchpad, a strip of light in the wrong place,
    /// light letters on the shoulder buttons, a narrow SONY and a label
    /// that said nothing. tools/dualshock4_signs.py puts the measured signs
    /// and colors in their place. They are read back here as a viewer sees
    /// them: through the loaded meshes, out of the pictures on them.</para>
    /// </summary>
    public class DualShock4SignsTests
    {
        private static readonly Vector3D Front = new(0, -1, 0), Behind = new(0, 1, 0), Above = new(0, 0, 1);

        /// <summary>The top edge leans, and SONY stands on it with its feet
        /// toward the light bar.</summary>
        private static readonly Vector3D Edge = new(0, 0.447, 0.894), UpOnEdge = new(0, -0.894, 0.447);

        /// <summary>The words: from where they are read, the box around
        /// their letters in millimeters, to the right and up as the reader
        /// sees them, and what stands in it.</summary>
        private static readonly Dictionary<string, (Vector3D Viewer, Vector3D Up, Rect Box, string[] Letters)> Words = new()
        {
            ["SHARE"] = (Front, Above, Box(-38.92, 21.83, -30.73, 23.25), new[]
            {
                "..##........#.........#.......###.......#....###...##.......",
                ".##.........#.........#......####.......#.....##...##.......",
                ".##.........#.........#......##.##......#......#...##.......",
                "..###.......#.........#.....##..##......#.....##...##.......",
                "...####.....###########.....##...##.....#######....#######..",
                "......###...#.........#....##....##.....#...##.....##.......",
                ".......##...#.........#....#########....#....##....##.......",
                "........#...#.........#...##.......#....#.....#....##.......",
                ".......##...#.........#...#........##...#.....##...##.......",
                "..######....#.........#..##.........#...#......##..########.",
            }),
            ["OPTIONS"] = (Front, Above, Box(30.03, 21.83, 41.17, 23.25), new[]
            {
                "...##.....##....##...###.....##......#.....##....###....##.......##...##......",
                "..##.......##...##.....#......#......#....#........##...###......##...#.......",
                ".##.........##..##.....#......#......#...##.........#...#.##.....##...#.......",
                ".#..........##..##.....#......#......#...#..........##..##.##....##...##......",
                ".#...........#..##...##.......#......#...#..........##..##...#...##....###....",
                ".#..........##..######........#......#...#..........##..##...##..##.......##..",
                ".##.........##..##............#......#...#..........#...##....##.##........##.",
                "..#........##...##............#......#...##........##...##.....####........##.",
                "..###.....##....##............#......#....###.....##....##......###........##.",
                "....#######.....##............#......#......######......##.......##...######..",
            }),
            ["SONY"] = (Edge, UpOnEdge, Box(-6.43, 10.38, 6.43, 12.63), new[]
            {
                "..#######.#.....#########...#####....#####.#######..#####",
                ".###...####....####...####...#####....###...#####....###.",
                "###......##...####......###...#####....##.....###...###..",
                "#####.....#...###.......####..######...##......###.###...",
                ".#########....###.......####..##.#####.##.......#####....",
                "..##########..###.......####..##..#######.......####.....",
                "##......####..###.......###...##...######........###.....",
                "###......###..####.....####...##....#####........###.....",
                "###########.....##########..######....###......#######...",
                "....#####.........#####.....######.....##................",
            }),
            ["CUH-ZCT2U"] = (Behind, Above, Box(-29.741, -14.579, -20.920, -13.358), new[]
            {
                "....#####..##....##..##.....#........#######....#####.########.####....#.....#..",
                "...##...#..##....##..##.....#.............##...###..#....####..#..##...#.....#..",
                "..##.......##....##..##.....#............##...##.........#.........#...#.....#..",
                "..#........##....##..##.....#............##...##.........##........#...#.....#..",
                "..#........##....##..##....##...........##...##..........##.......##...#.....#..",
                ".##........##....##..########...........#....##..........##.......##...#.....#..",
                ".##........##....##..##....##..#####...##....##..........##.....###....#.....##.",
                ".##........##....##..##.....#.........##......#..........##....##......#.....#..",
                "..##.......##....##..##.....#........##.......##.........##...##.......##....#..",
                "...##...#...##..##...##.....#........####......##...#....##...##.......##...##..",
                "....#####...#####....##.....#........#######....#####....##...#######...#####...",
            }),
        };

        private static readonly Dictionary<string, Color> Symbols = new()
        {
            ["ButtonA"] = Color.FromRgb(146, 185, 231),
            ["ButtonB"] = Color.FromRgb(255, 125, 133),
            ["ButtonX"] = Color.FromRgb(212, 167, 211),
            ["ButtonY"] = Color.FromRgb(28, 204, 211),
        };

        public static TheoryData<string> Colorways() => new(ControllerModelDS4.AppearanceIds);

        public static TheoryData<string, string> WordsInBothColorways()
        {
            var rows = new TheoryData<string, string>();
            foreach (var colorway in ControllerModelDS4.AppearanceIds)
                foreach (var word in Words.Keys)
                    rows.Add(colorway, word);
            return rows;
        }

        private static ControllerModelBase Load(string colorway) => ControllerModelBase.Create("DS4", colorway, false);

        /// <summary>SHARE and OPTIONS in thin letters, SONY in its full
        /// width, and the name of the model on the label.</summary>
        [Theory]
        [MemberData(nameof(WordsInBothColorways))]
        public void TheWordStandsInItsPlace(string colorway, string word)
        {
            using var model = Load(colorway);
            var (viewer, up, box, letters) = Words[word];
            var print = new Look(Meshes(Overlay(model)), viewer, up);

            double cell = box.Width / letters[0].Length, row = box.Height / letters.Length;
            var found = Enumerable.Range(0, letters.Length).Select(r => string.Concat(Enumerable.Range(0, letters[0].Length).Select(c =>
            {
                int ink = 0;
                for (int i = 0; i < 9; i++)
                    if (print.At(box.Left + (c + (i % 3 + 0.5) / 3) * cell, box.Bottom - (r + (i / 3 + 0.5) / 3) * row) is { } color
                        && Light(color) > 100)
                        ink++;
                return ink >= 4 ? '#' : '.';
            }))).ToArray();
            int apart = letters.Zip(found, (e, a) => e.Zip(a, (x, y) => x == y ? 0 : 1).Sum()).Sum();
            Assert.True(apart <= 6, $"{apart} cells differ. expected\n{string.Join("\n", letters)}\nfound\n{string.Join("\n", found)}");
        }

        /// <summary>The new plates cover their words, stand a tenth of a
        /// millimeter in front of the part below them and face outward. They
        /// belong to no button and take no click, and the touchpad under the
        /// strip of light is still what a click and a finger meet.</summary>
        [Theory]
        [InlineData("SHARE", 8.19)]
        [InlineData("OPTIONS", 11.14)]
        [InlineData("SONY", 12.85)]
        [InlineData("strip", 47.4)]
        public void TheSignLiesOnTheShell(string sign, double wide)
        {
            using var model = Load("JetBlack");
            var overlay = Overlay(model);
            var (viewer, up, box, _) = sign == "strip" ? (Front, Above, Box(-23.65, 19.48, 23.75, 20.40), null) : Words[sign];
            var right = Vector3D.CrossProduct(up, viewer);
            var plate = Meshes(overlay).SelectMany(Triangles).Where(t =>
            {
                var (x, y) = Flat((Point3D)(((Vector3D)t.A + (Vector3D)t.B + (Vector3D)t.C) / 3), right, up);
                return Dot(Facing(t), viewer) > 0.3 && x > box.Left - 1 && x < box.Right + 1 && y > box.Top - 0.5 && y < box.Bottom + 0.5;
            }).ToList();
            Assert.NotEmpty(plate);

            var across = plate.SelectMany(t => new[] { t.A, t.B, t.C }).Select(p => Flat(p, right, up).X).ToList();
            Assert.True(across.Max() - across.Min() > wide, $"the plate of {sign} is narrower than what it shows");

            var behind = new Look(model.model3DGroup.Children.OfType<Model3DGroup>().Where(g => g != overlay)
                .SelectMany(Meshes).Where(m => !model.RiderDecals.Contains(m)), viewer, up);
            foreach (var t in plate)
                foreach (var p in new[] { t.A, t.B, t.C })
                {
                    var (x, y) = Flat(p, right, up);
                    Assert.InRange((Dot((Vector3D)p, viewer) - behind.Near(x, y)) * Dot(Facing(t), viewer), 0.04, 0.12);
                }

            Assert.Same(overlay, model.model3DGroup.Children[^1]);
            Assert.False(model.ClickMap.ContainsKey(overlay));
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(overlay));
            Assert.Equal("TouchpadClick", model.ClickMap[model.Touchpad]);
        }

        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheSymbolsHaveTheirColors(string colorway)
        {
            using var model = Load(colorway);
            foreach (var (button, color) in Symbols)
            {
                var ink = Ink(model, model.ButtonMap[button][0], Front, Above);
                Assert.All(ink, p => Assert.Equal(color, Color.FromRgb(p.Color.R, p.Color.G, p.Color.B)));
            }

            // The circle was a tenth too large.
            var ring = Ink(model, model.ButtonMap["ButtonB"][0], Front, Above);
            double wide = ring.Max(p => p.X) - ring.Min(p => p.X), high = ring.Max(p => p.Y) - ring.Min(p => p.Y);
            Assert.InRange(wide, 7.0, 7.4);
            Assert.InRange(high, 7.0, 7.4);
        }

        /// <summary>The letters on L1, L2, R1 and R2 are darker than their
        /// button.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheShoulderLettersAreDark(string colorway)
        {
            using var model = Load(colorway);
            foreach (var button in new[] { model.ButtonMap["LeftShoulder"][0], model.ButtonMap["RightShoulder"][0],
                                           model.LeftShoulderTrigger, model.RightShoulderTrigger })
            {
                var ink = Ink(model, button, Above, Behind);
                var below = new Look(Meshes(button).Where(m => !model.RiderDecals.Contains(m)), Above, Behind);
                Assert.All(ink, p => Assert.InRange(Light(p.Color), 0, 20));
                Assert.All(ink, p => Assert.InRange(Light(below.At(p.X, p.Y).Value), 35, 70));
            }
        }

        /// <summary>The arrows around the directional pad, EXT and the
        /// headset are only a little lighter than the shell.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheArrowsAreFaint(string colorway)
        {
            using var model = Load(colorway);
            var print = new Look(Meshes(Overlay(model)), Front, Above);
            var shell = new Look(Meshes(model.MainBody), Front, Above);
            foreach (var box in new[] { Box(-55.8, 14.3, -50.4, 18.6), Box(-55.8, -19.9, -50.4, -15.5), Box(-72.4, -3.3, -68.0, 2.1),
                                        Box(-38.2, -3.3, -33.9, 2.1), Box(-6.3, -34.2, 6.6, -31.9) })
            {
                var ink = Spots(box, 0.1).Where(p => print.At(p.X, p.Y) != null).ToList();
                Assert.True(ink.Count > 100, $"no sign at {box}");
                foreach (var p in ink)
                    Assert.InRange(Light(print.At(p.X, p.Y).Value) - Light(shell.At(p.X, p.Y).Value), 5, 45);
            }
        }

        /// <summary>The touchpad has 37 dots in each of 17 rows, each one
        /// lighter than the ground between it and its neighbors.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheTouchpadHasItsDots(string colorway)
        {
            using var model = Load(colorway);
            var pad = new Look(Meshes(model.Touchpad), Front, Above);
            const double across = 1.456, down = 1.375, top = 18.24;
            int dots = 0;
            for (int row = 0; row < 17; row++)
                for (int column = -18; column <= 18; column++)
                {
                    double x = column * across, y = top - row * down;
                    double dot = Spots(Box(x - 0.15, y - 0.15, x + 0.15, y + 0.15), 0.1).Max(p => Light(pad.At(p.X, p.Y).Value));
                    double ground = new[] { (-1, -1), (-1, 1), (1, -1), (1, 1) }
                        .Max(s => Light(pad.At(x + s.Item1 * across / 2, y + s.Item2 * down / 2).Value));
                    Assert.True(ground < 32, $"the ground is light at {x}, {y}");
                    if (dot > ground + 12) dots++;
                }
            Assert.Equal(37 * 17, dots);
        }

        /// <summary>The strip of light is deep blue, brighter in its middle,
        /// and lies 6 mm below the upper edge. Nothing is left at its former
        /// place above.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheStripOfLightIsDeepBlue(string colorway)
        {
            using var model = Load(colorway);
            var print = new Look(Meshes(Overlay(model)), Front, Above);
            for (double x = -23; x <= 23; x += 0.5)
            {
                Assert.True(print.At(x, 19.94) is { } color && color.B > 1.8 * color.G && color.B > 4 * color.R,
                    $"the strip is {print.At(x, 19.94)} at {x}");
                Assert.Null(print.At(x, 21.5));
            }
            double middle = Light(print.At(0, 19.94).Value);
            Assert.InRange(Light(print.At(-23, 19.94).Value), 50, middle - 50);
            Assert.InRange(Light(print.At(23, 19.94).Value), 50, middle - 50);
        }

        /// <summary>The label says who made the controller and has no serial
        /// number: its place below the bars stays empty.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheLabelHasNoSerialNumber(string colorway)
        {
            using var model = Load(colorway);
            var print = new Look(Meshes(Overlay(model)), Behind, Above);
            double Ink(Rect box) => Spots(box, 0.05).Average(p => Light(print.At(p.X, p.Y).Value) > 70 ? 1.0 : 0.0);

            Assert.InRange(Ink(Box(-13.9, -18.7, 13.7, -17.5)), 0.10, 0.40);        // Sony Interactive Entertainment Inc.
            Assert.InRange(Ink(Box(-15.4, -22.4, 15.0, -20.3)), 0.35, 0.65);        // the bars
            Assert.Equal(0, Ink(Box(-18.0, -24.2, 18.0, -22.9)));
        }

        /// <summary>Buttons, directional keys and sticks are a dark gray in
        /// both colorways, a little lighter than the black shell.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheButtonsAreDarkGray(string colorway)
        {
            using var model = Load(colorway);
            foreach (var button in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY", "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
                                           "ButtonBack", "ButtonStart" }.Select(name => model.ButtonMap[name][0])
                         .Concat(new[] { model.LeftThumbRing, model.RightThumbRing }))
                Assert.InRange(Light(Middle(model, button, Front)), 48, 70);
        }

        /// <summary>The front of the Magma Red shell is a warm red and its
        /// back a darker one.</summary>
        [Fact]
        public void TheMagmaRedShellHasItsTwoReds()
        {
            using var model = Load("MagmaRed");
            foreach (var (part, viewer, expected) in new[] { (model.MainBody, Front, Color.FromRgb(214, 52, 54)), (Rear(model), Behind, Color.FromRgb(150, 30, 29)) })
            {
                var found = Middle(model, part, viewer);
                Assert.InRange(found.R, expected.R - 10, expected.R + 10);
                Assert.InRange(found.G, expected.G - 10, expected.G + 10);
                Assert.InRange(found.B, expected.B - 10, expected.B + 10);
            }
        }

        /// <summary>Beyond the edges of the shell its picture goes on in the
        /// color of the shell. It was black there, and the black shone in as
        /// seams and specks.</summary>
        [Theory]
        [MemberData(nameof(Colorways))]
        public void TheShellHasNoBlackSeams(string colorway)
        {
            using var model = Load(colorway);
            foreach (var part in new[] { model.MainBody, Rear(model) })
            {
                var edges = Meshes(part).SelectMany(Edges).ToList();
                Assert.True(edges.Count > 1000);
                Assert.InRange(edges.Count(e => Light(e.Beyond) < 0.6 * Light(e.Inside)), 0, edges.Count / 10);
            }
        }

        // ── Reading a model ─────────────────────────────

        /// <summary>The rear half of the shell.</summary>
        private static Model3DGroup Rear(ControllerModelBase model)
            => Assert.Single(model.model3DGroup.Children.OfType<Model3DGroup>(), part => part != model.MainBody && part.Bounds.SizeX > 150);

        /// <summary>The picture just inside and 3 pixels beyond each edge
        /// that ends a mesh in it, which is an edge of one triangle
        /// only.</summary>
        private static IEnumerable<(Color Inside, Color Beyond)> Edges(GeometryModel3D geometry)
        {
            const double pixel = 1 / 2048.0;
            var art = Picture.Of(geometry.Material);
            var mesh = (MeshGeometry3D)geometry.Geometry;
            var on = mesh.TextureCoordinates.ToArray();
            var corner = mesh.TriangleIndices.ToArray();
            static (double, double) Place(Point p) => (Math.Round(p.X, 5), Math.Round(p.Y, 5));
            var sides = new Dictionary<((double, double), (double, double)), (Point A, Point B, Point C, int Triangles)>();
            for (int i = 0; i < corner.Length; i++)
            {
                int start = i - i % 3;
                Point a = on[corner[i]], b = on[corner[start + (i + 1) % 3]], c = on[corner[start + (i + 2) % 3]];
                var side = Place(a).CompareTo(Place(b)) < 0 ? (Place(a), Place(b)) : (Place(b), Place(a));
                sides[side] = (a, b, c, sides.TryGetValue(side, out var known) ? known.Triangles + 1 : 1);
            }
            foreach (var (a, b, c, triangles) in sides.Values)
            {
                var along = b - a;
                if (triangles != 1 || along.Length < pixel) continue;
                var middle = a + along / 2;
                var away = new Vector(along.Y, -along.X) / along.Length * pixel;
                if (away * (middle - c) < 0) away = -away;
                Point inside = middle - 1.5 * away, beyond = middle + 3 * away;
                yield return (art.At(inside.X, inside.Y), art.At(beyond.X, beyond.Y));
            }
        }

        /// <summary>The part that carries what is printed on the shell: it
        /// wears the picture of the signs that ride the buttons.</summary>
        private static Model3DGroup Overlay(ControllerModelBase model)
        {
            var print = model.RiderDecals.First().Material;
            return Assert.Single(model.DefaultMaterials, kv => ReferenceEquals(kv.Value, print)).Key;
        }

        private static IEnumerable<GeometryModel3D> Meshes(Model3DGroup part) => part.Children.OfType<GeometryModel3D>();

        /// <summary>Every place where the sign that rides a button has ink,
        /// a tenth of a millimeter apart.</summary>
        private static List<(double X, double Y, Color Color)> Ink(ControllerModelBase model, Model3DGroup button, Vector3D viewer, Vector3D up)
        {
            var print = new Look(Meshes(button).Where(model.RiderDecals.Contains), viewer, up);
            var ink = Spots(print.Extent, 0.1).Where(p => print.At(p.X, p.Y) != null)
                .Select(p => (p.X, p.Y, print.At(p.X, p.Y).Value)).ToList();
            Assert.True(ink.Count > 50, "the button has no sign");
            return ink;
        }

        /// <summary>The color that half of a part is lighter than, as a
        /// viewer sees it.</summary>
        private static Color Middle(ControllerModelBase model, Model3DGroup part, Vector3D viewer)
        {
            var look = new Look(Meshes(part).Where(m => !model.RiderDecals.Contains(m)), viewer, Above);
            var seen = Spots(look.Extent, look.Extent.Width / 60).Select(p => look.At(p.X, p.Y)).Where(c => c != null).Select(c => c.Value).ToList();
            byte Half(Func<Color, byte> of) => seen.Select(of).OrderBy(v => v).ElementAt(seen.Count / 2);
            return Color.FromRgb(Half(c => c.R), Half(c => c.G), Half(c => c.B));
        }

        private static Rect Box(double left, double low, double right, double high) => new(new Point(left, low), new Point(right, high));

        /// <summary>Places a step apart that fill a box.</summary>
        private static IEnumerable<Point> Spots(Rect box, double step)
        {
            for (double y = box.Top + step / 2; y < box.Bottom; y += step)
                for (double x = box.Left + step / 2; x < box.Right; x += step)
                    yield return new Point(x, y);
        }

        private static double Light(Color c) => (c.R + c.G + c.B) / 3.0;

        private static double Dot(Vector3D a, Vector3D b) => Vector3D.DotProduct(a, b);

        private static (double X, double Y) Flat(Point3D p, Vector3D right, Vector3D up) => (Dot((Vector3D)p, right), Dot((Vector3D)p, up));

        private static IEnumerable<(Point3D A, Point3D B, Point3D C)> Triangles(GeometryModel3D geometry)
        {
            var mesh = (MeshGeometry3D)geometry.Geometry;
            var at = mesh.Positions.ToArray();
            var corner = mesh.TriangleIndices.ToArray();
            for (int i = 0; i + 2 < corner.Length; i += 3)
                yield return (at[corner[i]], at[corner[i + 1]], at[corner[i + 2]]);
        }

        private static Vector3D Facing((Point3D A, Point3D B, Point3D C) t)
        {
            var normal = Vector3D.CrossProduct(t.B - t.A, t.C - t.A);
            normal.Normalize();
            return normal;
        }

        /// <summary>Meshes as one viewer sees them. Places are millimeters
        /// to the right and up.</summary>
        private sealed class Look
        {
            private readonly record struct Face(Point A, Point B, Point C, Vector3D Near, Point U, Point V, Point W, Picture Art);

            private readonly Dictionary<(int, int), List<Face>> _faces = new();

            /// <summary>The box around all of it.</summary>
            public Rect Extent { get; } = Rect.Empty;

            public Look(IEnumerable<GeometryModel3D> meshes, Vector3D viewer, Vector3D up)
            {
                var right = Vector3D.CrossProduct(up, viewer);
                foreach (var geometry in meshes)
                {
                    var art = Picture.Of(geometry.Material);
                    var mesh = (MeshGeometry3D)geometry.Geometry;
                    var at = mesh.Positions.ToArray();
                    var on = mesh.TextureCoordinates.ToArray();
                    var corner = mesh.TriangleIndices.ToArray();
                    for (int i = 0; i + 2 < corner.Length; i += 3)
                    {
                        int a = corner[i], b = corner[i + 1], c = corner[i + 2];
                        Point View(Point3D p) => new(Dot((Vector3D)p, right), Dot((Vector3D)p, up));
                        var face = new Face(View(at[a]), View(at[b]), View(at[c]),
                            new Vector3D(Dot((Vector3D)at[a], viewer), Dot((Vector3D)at[b], viewer), Dot((Vector3D)at[c], viewer)), on[a], on[b], on[c], art);
                        if (Math.Abs(Vector.CrossProduct(face.B - face.A, face.C - face.A)) < 1e-9) continue;
                        var box = new Rect(face.A, face.B);
                        box.Union(face.C);
                        Extent = Rect.Union(Extent, box);
                        for (int x = Cell(box.Left - 1e-3); x <= Cell(box.Right + 1e-3); x++)
                            for (int y = Cell(box.Top - 1e-3); y <= Cell(box.Bottom + 1e-3); y++)
                            {
                                if (!_faces.TryGetValue((x, y), out var list)) _faces[(x, y)] = list = new();
                                list.Add(face);
                            }
                    }
                }
            }

            private static int Cell(double at) => (int)Math.Floor(at);

            /// <summary>How near the nearest surface at a place is.</summary>
            public double Near(double x, double y)
            {
                var hits = Hits(x, y);
                Assert.True(hits.Count > 0, $"nothing lies at {x}, {y}");
                return hits.Max(h => h.Near);
            }

            /// <summary>The color of the nearest surface at a place that is
            /// not clear there, or null.</summary>
            public Color? At(double x, double y)
            {
                foreach (var hit in Hits(x, y).OrderByDescending(h => h.Near))
                    if (hit.Color.A >= 128)
                        return hit.Color;
                return null;
            }

            private List<(double Near, Color Color)> Hits(double x, double y)
            {
                var hits = new List<(double, Color)>();
                if (!_faces.TryGetValue((Cell(x), Cell(y)), out var faces)) return hits;
                var p = new Point(x, y);
                foreach (var f in faces)
                {
                    double area = Vector.CrossProduct(f.B - f.A, f.C - f.A);
                    double a = Vector.CrossProduct(f.B - p, f.C - p) / area, b = Vector.CrossProduct(f.C - p, f.A - p) / area, c = 1 - a - b;
                    if (a < -1e-5 || b < -1e-5 || c < -1e-5) continue;
                    hits.Add((a * f.Near.X + b * f.Near.Y + c * f.Near.Z,
                        f.Art.At(a * f.U.X + b * f.V.X + c * f.W.X, a * f.U.Y + b * f.V.Y + c * f.W.Y)));
                }
                return hits;
            }
        }

        /// <summary>The pixels of a part's picture.</summary>
        private sealed class Picture
        {
            private static readonly ConditionalWeakTable<ImageSource, Picture> s_read = new();

            private readonly byte[] _pixels;
            private readonly int _wide, _high;

            private Picture(BitmapSource image)
            {
                (_wide, _high) = (image.PixelWidth, image.PixelHeight);
                _pixels = new byte[_wide * _high * 4];
                new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(_pixels, _wide * 4, 0);
            }

            public static Picture Of(Material material)
                => s_read.GetValue(((ImageBrush)((DiffuseMaterial)material).Brush).ImageSource, image => new Picture((BitmapSource)image));

            public Color At(double u, double v)
            {
                int i = (Math.Clamp((int)(v * _high), 0, _high - 1) * _wide + Math.Clamp((int)(u * _wide), 0, _wide - 1)) * 4;
                return Color.FromArgb(_pixels[i + 3], _pixels[i + 2], _pixels[i + 1], _pixels[i]);
            }
        }
    }
}
