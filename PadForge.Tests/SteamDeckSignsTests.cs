using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Steam Deck's letters, holes, seams and round caps.
    ///
    /// <para>The mesh set has all the letters and holes as real grooves, but
    /// the view casts no shadows, and in the shell's own color they did not
    /// show. The seams were missing, and round caps had 14 to 20 corners.
    /// tools/steam_deck_signs.py repairs it. These tests look at the loaded
    /// model from where a viewer stands, so a sign that is mirrored, upside
    /// down, missing or on the wrong button fails and shows what it
    /// found.</para>
    /// </summary>
    public class SteamDeckSignsTests
    {
        /// <summary>The engraved letters as they read: on the bumpers and the
        /// triggers from above with the back up, where they follow the
        /// slanted edge, and on the rear buttons from behind.</summary>
        private static readonly Dictionary<string, string[]> Engraved = new()
        {
            ["LeftShoulder"] = new[]
            {
                "........#...",
                "......####..",
                "##......##..",
                "##......##..",
                ".#.......#..",
                ".#.......#..",
                ".#.....#####",
                ".#####..#...",
                ".###........",
            },
            ["RightShoulder"] = new[]
            {
                ".###........",
                ".#####......",
                ".##..#..####",
                ".#...#..####",
                ".#####....#.",
                "##.##.....#.",
                "##.##....##.",
                "##..#....##.",
                "....##.####.",
                ".........###",
            },
            ["LeftTrigger"] = new[]
            {
                ".......###..",
                "......#..##.",
                "##.......##.",
                "##.......#..",
                ".#......#...",
                ".#.....#####",
                ".#.###.##...",
                ".###........",
            },
            ["RightTrigger"] = new[]
            {
                ".###........",
                ".####.......",
                ".#..##..###.",
                ".#..##....##",
                "#####.....##",
                "##.##....##.",
                "#..##..###..",
                "....#..###..",
                ".........##.",
            },
            ["Paddle1"] = new[]
            {
                "####.....##.",
                "#..##....##.",
                "#...#...#.#.",
                "#####..#..#.",
                "####..######",
                "#..##.....#.",
                "#...#.....#.",
            },
            ["Paddle2"] = new[]
            {
                "##.......##.",
                "##......###.",
                "##......###.",
                "##.....#.##.",
                "##....######",
                "##.......##.",
                "#####....##.",
            },
            ["Paddle3"] = new[]
            {
                "#####..#####",
                "#..##..##...",
                "#...#..##...",
                "#####..#####",
                "####......##",
                "#..##..#..##",
                "#...#..####.",
            },
            ["Paddle4"] = new[]
            {
                "##.....#####",
                "##.....#....",
                "##.....#....",
                "##.....####.",
                "##........##",
                "##........##",
                "#####..#####",
                "#####..####.",
            },
        };

        /// <summary>The plate on the back as it looks from behind.</summary>
        private static readonly string[] Plate =
        {
            "#########################################################",
            "#########################################################",
            "#########################################################",
            "####...###..######...#######..######...###..####.....####",
            "####...###..#####....#######..#######..###..####.....####",
            "#####..##...#####....#######..#######..##...####..#######",
            "#####..##..######.....######..#######..##...####....#####",
            "#####...#..#####...#..######..#######...#..#####....#####",
            "######..#..#####...#..######..########..#..#####..#######",
            "######.....#####......######..########.....#####.....####",
            "######....######.......#####..########....######.....####",
            "######....#####...###..#####..#########...###############",
            "#######...#####..####..#####......#####...###############",
            "#######..######..####...####......#####..################",
            "#########################################################",
            "#########################################################",
            "#########################################################",
        };

        private static readonly Color Shell = Color.FromRgb(0x20, 0x22, 0x24);
        private static readonly Color Black = Color.FromRgb(0x0E, 0x0F, 0x10);
        private static readonly Color Letter = Color.FromRgb(0x0A, 0x0A, 0x0B);
        private static readonly Color Hole = Color.FromRgb(0x08, 0x09, 0x0A);
        private static readonly Color Print = Color.FromRgb(0xD4, 0xD4, 0xD4);
        private static readonly Vector3D Front = new(0, -1, 0), Behind = new(0, 1, 0), Above = new(0, 0, 1);

        public static TheoryData<string> EngravedButtons() => new(Engraved.Keys);

        private static ControllerModelBase Load() => ControllerModelBase.Create("SteamDeck", null, false);

        /// <summary>Each letter is dark, reads right, closes its groove and is
        /// part of its button's own group, so it moves and lights with the
        /// button and a click on it is a click on the button.</summary>
        [Theory]
        [MemberData(nameof(EngravedButtons))]
        public void TheButtonCarriesItsLetters(string button)
        {
            using var model = Load();
            var host = button switch
            {
                "LeftTrigger" => model.LeftShoulderTrigger,
                "RightTrigger" => model.RightShoulderTrigger,
                _ => Assert.Single(model.ButtonMap[button]),
            };
            var letters = Assert.Single(host.Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            Assert.Equal(Letter, ColorOf(letters.Material));

            var sign = Triangles(letters);
            var viewer = button.StartsWith("Paddle", StringComparison.Ordinal) ? Facing(sign) : Above;
            Assert.True(Vector3D.DotProduct(Facing(sign), viewer) > 0.8, "the letters face away");
            Same(Engraved[button], Drawn(sign, Engraved[button][0].Length, viewer));

            var face = host.Children.OfType<GeometryModel3D>().Where(g => !model.RiderDecals.Contains(g)).SelectMany(Triangles).ToList();
            LiesOn(sign.Select(Middle), face, Facing(sign), 0.05, 0.37);
        }

        /// <summary>The caps were made anew, so the print must lie on them
        /// again.</summary>
        [Fact]
        public void ThePrintLiesOnItsCap()
        {
            using var model = Load();
            foreach (var button in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY", "ButtonBack", "ButtonStart",
                                           "ButtonGuide", "ButtonQuickAccess" })
            {
                var parts = model.ButtonMap[button];
                Assert.Equal(2, parts.Count);
                Assert.Equal(Print, ColorOf(model.DefaultMaterials[parts[1]]));
                LiesOn(Triangles(parts[1]).SelectMany(t => new[] { t.A, t.B, t.C }), Triangles(parts[0]), Front, 0.04, 0.12);
            }
        }

        /// <summary>The word STEAM fills 55 percent of its button. It filled
        /// 59.</summary>
        [Fact]
        public void TheWordSteamIsAsWideAsOnTheRealButton()
        {
            using var model = Load();
            var parts = model.ButtonMap["ButtonGuide"];
            Assert.Equal(0.55, Width(parts[1]) / Width(parts[0]), 0.005);
            static double Width(Model3DGroup part) => part.Bounds.SizeX;
        }

        /// <summary>Every slot of the speakers and the vents, the microphones,
        /// the ports, the screws and the memory card slot is a dark hole, and
        /// the shell beside them is not. The light on the top edge is a light
        /// gray dot.</summary>
        [Fact]
        public void TheHolesInTheShellAreDark()
        {
            using var model = Load();
            var seen = Everything(model);
            void Dark(Point3D from, Vector3D look) => Assert.True(Hole == Seen(seen, from, look), $"no dark hole at {from}");

            foreach (int side in new[] { -1, 1 })
            {
                foreach (var (x, z) in new[] { (104.7, -34.04), (100.23, -34.04), (95.76, -34.04), (91.3, -34.04), (102.46, -37.24),
                                               (98.0, -37.24), (92.41, -37.24), (100.23, -40.44), (95.76, -40.44), (91.3, -40.44), (62.0, 53.82) })
                    Dark(new(side * x, -90, z), Behind);
                foreach (var (x, z) in new[] { (108.0, -48.5), (97.0, 52.0), (28.3, -52.0), (27.0, 40.0) })
                    Dark(new(side * x, 90, z), Front);
                Assert.Equal(Shell, Seen(seen, new(side * 98.0, -90, -34.04), Behind));

                // A slot is 1.47 mm high.
                Dark(new(side * 100.23, -90, -34.04 + 0.7), Behind);
                Dark(new(side * 100.23, -90, -34.04 - 0.7), Behind);
                Assert.Equal(Shell, Seen(seen, new(side * 100.23, -90, -34.04 + 0.8), Behind));
            }
            for (int slot = 0; slot < 6; slot++) Dark(new(34.25 + 9.5 * slot, 90, -25), Front);
            for (int slot = -5; slot <= 5; slot++) Dark(new(5 * slot, 8.54, 90), -Above);
            foreach (double x in new[] { -51.16, 51.16 }) Dark(new(x, 8.54, 90), -Above);
            Assert.Equal(Color.FromRgb(0x4A, 0x4C, 0x4F), Seen(seen, new(64.59, 8.54, 90), -Above));
            Dark(new(73.75, 9.15, -90), Above);
            Assert.Equal(Shell, Seen(seen, new(39.0, 90, -25), Front));
            Assert.Equal(Shell, Seen(seen, new(2.5, 8.54, 90), -Above));
        }

        /// <summary>The black plate on the back leaves the word VALVE
        /// open.</summary>
        [Fact]
        public void TheBackCarriesTheValvePlate()
        {
            using var model = Load();
            var plate = Everything(model).Where(t => t.Color == Hole)
                .Where(t => new[] { t.A, t.B, t.C }.All(p => Math.Abs(p.X) < 18 && Math.Abs(p.Z - 5.5) < 5.1 && p.Y > 18.8))
                .Select(t => (t.A, t.B, t.C)).ToList();
            Assert.NotEmpty(plate);
            Same(Plate, Drawn(plate, Plate[0].Length, Behind));
        }

        /// <summary>On each side a thin seam runs from the outer edge around
        /// the touchpad down to the lower edge.</summary>
        [Fact]
        public void TheSeamsRunAroundTheGrips()
        {
            using var model = Load();
            var seen = Everything(model);
            foreach (int side in new[] { -1, 1 })
                foreach (var (x, z, asideX, asideZ) in new[] { (146.0, 17.565, 0, 1), (138.0, 17.565, 0, 1), (131.6, 8.0, 1, 0),
                                                               (131.6, -7.0, 1, 0), (121.55, -29.56, 1, 0), (109.85, -46.61, 1, 0) })
                {
                    Assert.Equal(Hole, Seen(seen, new(side * x, -90, z), Behind));
                    Assert.Equal(Shell, Seen(seen, new(side * (x + asideX), -90, z + asideZ), Behind));
                    Assert.Equal(Shell, Seen(seen, new(side * (x - asideX), -90, z - asideZ), Behind));
                }
        }

        /// <summary>Holes and seams lie on the shell. They belong to no button
        /// and take no click.</summary>
        [Fact]
        public void HolesAndSeamsBelongToNoButton()
        {
            using var model = Load();
            var parts = model.model3DGroup.Children.OfType<Model3DGroup>()
                .Where(g => g.Children.OfType<GeometryModel3D>().Any(m => ColorOf(m.Material) == Hole)).ToList();
            Assert.Equal(4, parts.Count);   // the holes, the seams and the two stick wells
            Assert.DoesNotContain(model.ButtonMap.Values, buttons => buttons.Intersect(parts).Any());
            Assert.DoesNotContain(parts, model.ClickMap.ContainsKey);
        }

        /// <summary>Seen from the front a round part keeps its radius all the
        /// way around. With 14 corners it falls 0.11 mm short between
        /// them.</summary>
        [Fact]
        public void TheRoundPartsAreRound()
        {
            using var model = Load();
            void Round(Model3DGroup part, double x, double z, double halfX, double halfZ, double radius)
            {
                var corners = Triangles(part).SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                for (int degrees = 0; degrees < 360; degrees += 4)
                {
                    double c = Math.Cos(degrees * Math.PI / 180), s = Math.Sin(degrees * Math.PI / 180);
                    double reach = corners.Max(p => (p.X - x) * c + (p.Z - z) * s);
                    Assert.Equal(halfX * Math.Abs(c) + halfZ * Math.Abs(s) + radius, reach, 0.025);
                }
            }

            Round(model.ButtonMap["ButtonA"][0], 131.71, 30.84, 0, 0, 4.405);
            Round(model.ButtonMap["ButtonB"][0], 140.46, 39.585, 0, 0, 4.405);
            Round(model.ButtonMap["ButtonX"][0], 122.955, 39.59, 0, 0, 4.405);
            Round(model.ButtonMap["ButtonY"][0], 131.71, 48.34, 0, 0, 4.405);
            Round(model.ButtonMap["ButtonBack"][0], -115.12, 51.85, 2.645, 0, 1.815);
            Round(model.ButtonMap["ButtonStart"][0], 115.12, 51.85, 2.645, 0, 1.815);
            Round(model.ButtonMap["ButtonGuide"][0], -97.655, -24.09, 4.88, 0, 3.255);
            Round(model.ButtonMap["ButtonQuickAccess"][0], 97.655, -24.09, 4.88, 0, 3.255);
            Round(model.ButtonMap["LeftTouchpadClick"][0], -105.78, 1.34, 11.875, 11.875, 4.375);
            Round(model.ButtonMap["RightTouchpadClick"][0], 105.78, 1.34, 11.875, 11.875, 4.375);
            Round(model.LeftThumbRing, -102.83, 34.5, 0, 0, 8.05);
            Round(model.RightThumbRing, 102.83, 34.5, 0, 0, 8.05);
        }

        /// <summary>The directional pad and the four letter buttons are black
        /// on the real Deck and stand out from the dark gray shell.</summary>
        [Fact]
        public void TheDirectionalPadAndTheLetterButtonsAreBlack()
        {
            using var model = Load();
            Assert.Equal(Shell, ColorOf(model.DefaultMaterials[model.MainBody]));
            foreach (var button in new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight", "ButtonA", "ButtonB", "ButtonX", "ButtonY" })
                Assert.Equal(Black, ColorOf(model.DefaultMaterials[model.ButtonMap[button][0]]));
        }

        // ── Reading a model ─────────────────────────────

        private static Color ColorOf(Material material)
            => ((SolidColorBrush)(material as DiffuseMaterial ?? ((MaterialGroup)material).Children.OfType<DiffuseMaterial>().First()).Brush).Color;

        private static List<(Point3D A, Point3D B, Point3D C)> Triangles(Model3DGroup part)
            => part.Children.OfType<GeometryModel3D>().SelectMany(Triangles).ToList();

        private static List<(Point3D A, Point3D B, Point3D C)> Triangles(GeometryModel3D geometry)
        {
            var mesh = (MeshGeometry3D)geometry.Geometry;
            var at = mesh.Positions.ToArray();
            var corner = mesh.TriangleIndices.ToArray();
            var list = new List<(Point3D, Point3D, Point3D)>();
            for (int i = 0; i + 2 < corner.Length; i += 3)
                list.Add((at[corner[i]], at[corner[i + 1]], at[corner[i + 2]]));
            return list;
        }

        /// <summary>All the triangles of the model with their colors.</summary>
        private static List<(Point3D A, Point3D B, Point3D C, Color Color)> Everything(ControllerModelBase model)
            => model.model3DGroup.Children.OfType<Model3DGroup>().SelectMany(g => g.Children.OfType<GeometryModel3D>())
                .SelectMany(g => Triangles(g).Select(t => (t.A, t.B, t.C, ColorOf(g.Material)))).ToList();

        /// <summary>The color a line of sight meets first. Only the front of a
        /// triangle counts.</summary>
        private static Color? Seen(List<(Point3D A, Point3D B, Point3D C, Color Color)> triangles, Point3D from, Vector3D look)
        {
            double nearest = double.PositiveInfinity;
            Color? color = null;
            foreach (var (a, b, c, own) in triangles)
            {
                Vector3D ab = b - a, ac = c - a, h = Vector3D.CrossProduct(look, ac);
                double det = Vector3D.DotProduct(ab, h);
                if (det < 1e-9) continue;
                var off = from - a;
                double u = Vector3D.DotProduct(off, h) / det;
                if (u < 0 || u > 1) continue;
                var q = Vector3D.CrossProduct(off, ab);
                double v = Vector3D.DotProduct(look, q) / det, far = Vector3D.DotProduct(ac, q) / det;
                if (v < 0 || u + v > 1 || far < 0 || far >= nearest) continue;
                (nearest, color) = (far, own);
            }
            return color;
        }

        private static Point3D Middle((Point3D A, Point3D B, Point3D C) t) => t.A + ((t.B - t.A) + (t.C - t.A)) / 3;

        /// <summary>The way some triangles face as a whole.</summary>
        private static Vector3D Facing(List<(Point3D A, Point3D B, Point3D C)> triangles)
        {
            var sum = new Vector3D();
            foreach (var (a, b, c) in triangles) sum += Vector3D.CrossProduct(b - a, c - a);
            sum.Normalize();
            return sum;
        }

        /// <summary>The model as a viewer sees it who stands in the given
        /// direction. The top edge is up, and from above the back is.</summary>
        private static Func<Point3D, Point> SeenFrom(Vector3D viewer)
        {
            var right = Vector3D.CrossProduct(Math.Abs(viewer.Z) > 0.9 ? Behind : Above, viewer);
            right.Normalize();
            var up = Vector3D.CrossProduct(viewer, right);
            return p => new Point(Vector3D.DotProduct((Vector3D)p, right), Vector3D.DotProduct((Vector3D)p, up));
        }

        private static double Side(Point from, Point to, Point p) => Vector.CrossProduct(to - from, p - from);

        private static bool Covers((Point A, Point B, Point C) t, Point p, double slack = 0)
        {
            double a = Side(t.A, t.B, p), b = Side(t.B, t.C, p), c = Side(t.C, t.A, p);
            return (a >= -slack && b >= -slack && c >= -slack) || (a <= slack && b <= slack && c <= slack);
        }

        /// <summary>A flat part as rows of cells, top row first: # where the
        /// middle of a cell is inside it.</summary>
        private static string[] Drawn(List<(Point3D A, Point3D B, Point3D C)> part, int across, Vector3D viewer)
        {
            var view = SeenFrom(viewer);
            var flat = part.Select(t => (A: view(t.A), B: view(t.B), C: view(t.C))).ToList();
            var all = flat.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            double left = all.Min(p => p.X), low = all.Min(p => p.Y), high = all.Max(p => p.Y);
            double cell = (all.Max(p => p.X) - left) / across;
            int rows = (int)Math.Round((high - low) / cell);
            return Enumerable.Range(0, rows).Select(row => string.Concat(Enumerable.Range(0, across).Select(column =>
            {
                var p = new Point(left + (column + 0.5) * cell, high - (row + 0.5) * (high - low) / rows);
                return flat.Any(t => Covers(t, p)) ? '#' : '.';
            }))).ToArray();
        }

        private static void Same(string[] expected, string[] actual)
            => Assert.True(expected.SequenceEqual(actual),
                "expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", actual));

        /// <summary>Each point stands so many millimeters in front of the part
        /// behind it, seen by a viewer who stands in the given
        /// direction.</summary>
        private static void LiesOn(IEnumerable<Point3D> points, List<(Point3D A, Point3D B, Point3D C)> part,
            Vector3D viewer, double least, double most)
        {
            var view = SeenFrom(viewer);
            double Toward(Point3D p) => Vector3D.DotProduct((Vector3D)p, viewer);
            var seen = part.Select(t => (Flat: (A: view(t.A), B: view(t.B), C: view(t.C)), At: (A: Toward(t.A), B: Toward(t.B), C: Toward(t.C))))
                .Where(t => Math.Abs(Side(t.Flat.A, t.Flat.B, t.Flat.C)) > 1e-9).ToList();
            foreach (var point in points)
            {
                var p = view(point);
                double surface = double.NegativeInfinity;
                foreach (var (flat, at) in seen)
                {
                    if (!Covers(flat, p, 1e-4)) continue;
                    double area = Side(flat.A, flat.B, flat.C);
                    double a = Side(flat.B, flat.C, p) / area, b = Side(flat.C, flat.A, p) / area;
                    surface = Math.Max(surface, a * at.A + b * at.B + (1 - a - b) * at.C);
                }
                Assert.True(surface > double.NegativeInfinity, $"nothing lies behind the sign at {point}");
                Assert.InRange(Toward(point) - surface, least, most);
            }
        }
    }
}
