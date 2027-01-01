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
    /// What is printed on the two Steam Controllers' models and what is
    /// engraved in the 2026 one.
    ///
    /// <para>Valve's CAD of the 2026 pad carries neither the print nor the
    /// letters of the bumpers and the triggers, and the model shipped
    /// without them: four blank black caps and a Steam button with no
    /// logo. The 2015 pad's CAD lacks the logo alone.
    /// tools/steam_controller_2026_signs.py and
    /// tools/steam_controller_2015_logo.py make them from Valve's drawing.
    /// Each one is read back out of the loaded model here as a small
    /// picture, so a sign that is mirrored, upside down, missing or on the
    /// wrong button fails and shows what it found.</para>
    /// </summary>
    public class SteamControllerSignsTests
    {
        /// <summary>The 2026 pad's printed signs as they look from the
        /// front.</summary>
        private static readonly Dictionary<string, string[]> Printed = new()
        {
            ["ButtonA"] = new[]
            {
                ".....###.....",
                ".....###.....",
                "....#####....",
                "....#####....",
                "....#####....",
                "...###.###...",
                "...###.###...",
                "...###..##...",
                "..###...###..",
                "..###...###..",
                "..#########..",
                ".###########.",
                ".###.....###.",
                "###.......###",
                "###.......###",
            },
            ["ButtonB"] = new[]
            {
                "#########..",
                "##########.",
                "##########.",
                "###.....###",
                "###.....###",
                "###....####",
                "##########.",
                "#########..",
                "##########.",
                "###.....###",
                "###.....###",
                "###.....###",
                "###########",
                "##########.",
                "#########..",
            },
            ["ButtonX"] = new[]
            {
                "####.....####",
                ".###....####.",
                "..###...###..",
                "..###..####..",
                "...###.###...",
                "...#######...",
                "....#####....",
                ".....###.....",
                "....#####....",
                "....#####....",
                "...#######...",
                "...###.###...",
                "..###...###..",
                ".####...####.",
                ".###.....###.",
                "####.....####",
            },
            ["ButtonY"] = new[]
            {
                "####.....####",
                ".###.....###.",
                ".####....###.",
                "..###...###..",
                "..###...###..",
                "...###.###...",
                "...#######...",
                "....#####....",
                "....#####....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
                ".....###.....",
            },
            ["ButtonGuide"] = new[]
            {
                "..................####....",
                "................########..",
                "...............###....###.",
                "...............##.####.###",
                "..............##..#####.##",
                "..............##.######.##",
                "..............##.######.##",
                ".............####.#####.##",
                "............#####..##..##.",
                "##..........#######..####.",
                "####.......#############..",
                "#######..#############....",
                "#########..########.......",
                "###########..####.........",
                ".###########.###..........",
                "....#########.#...........",
                "......#######.#...........",
                "......######.#............",
                ".......##...##............",
                "........####..............",
            },
            ["ButtonBack"] = new[]
            {
                "############......",
                "############......",
                "##................",
                "##................",
                "##....############",
                "####..############",
                "......############",
                "......############",
                "......############",
                "......############",
            },
            ["ButtonStart"] = new[]
            {
                "###############",
                "###############",
                "...............",
                "...............",
                "###############",
                "...............",
                "...............",
                "###############",
                "###############",
            },
            ["ButtonQuickAccess"] = new[]
            {
                ".###..........###..........###.",
                "#####........#####........#####",
                "#####........#####........#####",
                "#####........#####........#####",
                ".###..........###..........###.",
            },
        };

        /// <summary>Its engraved letters: the bumpers' and the triggers' as
        /// the player sees them, looking down on the top edge from the front,
        /// and the rear buttons' as they look straight on.</summary>
        private static readonly Dictionary<string, string[]> Engraved = new()
        {
            ["LeftShoulder"] = new[]
            {
                "............###.",
                ".##......######.",
                "###.......#####.",
                "####......#####.",
                "####........###.",
                "####........###.",
                ".###........###.",
                ".###........####",
                ".###........####",
                ".###...##....###",
                ".########....###",
                ".########....###",
                ".#####..........",
            },
            ["RightShoulder"] = new[]
            {
                ".#####...........",
                ".########.....##.",
                ".#########..#####",
                ".###..####..#####",
                ".###...####...###",
                ".###...###....###",
                "##########...####",
                "#########....###.",
                "###..###.....###.",
                "###..####....###.",
                "###...###....###.",
                "..#...####...###.",
                ".............###.",
            },
            ["LeftTrigger"] = new[]
            {
                "...........#####..",
                "###.......#######.",
                "###......########.",
                "###.......##..###.",
                "###...........###.",
                "###..........###..",
                ".###........####..",
                ".###.......###....",
                ".###......########",
                ".#######..########",
                ".#######..#####...",
                ".#####............",
            },
            ["RightTrigger"] = new[]
            {
                ".#####...............",
                ".########.......#....",
                ".#########...#######.",
                ".###..#####.#########",
                ".###....###..###.####",
                ".###....###.......###",
                ".##########......####",
                "##########......####.",
                "########.......#####.",
                "####.####....#####...",
                "###...###..#####.....",
                "###...####.##########",
                ".......###.#########.",
                "................####.",
            },
            ["Paddle1"] = new[]
            {
                ".#####.............",
                ".#######.......###.",
                ".##.#####.....####.",
                ".##....##....#####.",
                "###...###...######.",
                "#########..###.###.",
                "########...##..###.",
                "###..##...#########",
                "###..###...########",
                ".##...###......###.",
                "...............##..",
            },
            ["Paddle2"] = new[]
            {
                "..............###..",
                "..#..........####..",
                "###..........####..",
                "###.........#####..",
                "###........###.##..",
                "###........##..##..",
                "###.......##...####",
                ".##.......#########",
                ".##.......########.",
                ".#######.......###.",
                ".#######.......#...",
                ".#####.............",
            },
            ["Paddle3"] = new[]
            {
                ".#####.............",
                ".########...######.",
                ".########...#######",
                ".##....###..#######",
                ".##....###..##.....",
                "#####.####.######..",
                "#########...######.",
                "########........###",
                "###..###........###",
                "###..###...###.####",
                "###...###..#######.",
                "............#####..",
            },
            ["Paddle4"] = new[]
            {
                ".............#####.",
                "..#.......########.",
                "###.......########.",
                "###........##......",
                "###........##.###..",
                "###........#######.",
                "###........########",
                ".###............###",
                ".###............###",
                ".###.......########",
                ".#######..########.",
                ".########...#####..",
                ".######............",
            },
        };

        /// <summary>The plate on its back as it looks from behind.</summary>
        private static readonly string[] Plate =
        {
            "#########################################################",
            "#########################################################",
            "#########################################################",
            "#####..###..######..########..######..###..####....######",
            "#####..###..######...#######..######..###..####....######",
            "######.###..#####....#######..#######.###..####..########",
            "######..##.######..#.#######..#######..##.#####....######",
            "######..#..######.##..######..#######..#..#####..########",
            "#######.#..#####..##..######..#######..#..#####..########",
            "#######.#..#####......######..########.#.######....######",
            "#######...######..###.######..########...################",
            "#######...######.####..#####......####...################",
            "########..#####..####..#####......#####..################",
            "#########################################################",
            "#########################################################",
            "#########################################################",
        };

        /// <summary>The logo on the 2015 pad's Steam button.</summary>
        private static readonly string[] Logo2015 =
        {
            "...................#####....",
            ".................########...",
            "................####..####..",
            "...............###......###.",
            "...............##..#####.###",
            "..............###.######.###",
            "..............###.#######.##",
            "..............###.#######.##",
            ".............####.######.###",
            ".............####..#####.###",
            "............######......###.",
            "...........#########..####..",
            "##........###############...",
            "#####.....##############....",
            "####################........",
            ".########...#######.........",
            ".##########..#####..........",
            ".###########.###............",
            "..##########.##.............",
            "....########.##.............",
            ".....#######.#..............",
            ".....##..#..##..............",
            "......##...##...............",
            ".......#####................",
        };

        private static readonly Color SignGray = Color.FromRgb(0xD4, 0xD4, 0xD4);
        private static readonly Color Dark = Color.FromRgb(0x0A, 0x0A, 0x0B);
        private static readonly Vector3D Front = new(0, -1, 0), Behind = new(0, 1, 0), Above = new(0, 0, 1);

        public static TheoryData<string> PrintedButtons() => new(Printed.Keys);
        public static TheoryData<string> EngravedButtons() => new(Engraved.Keys);
        public static TheoryData<string> CutButtons() => new(Engraved.Keys.Where(IsOnTop));

        private static bool IsOnTop(string button) => !button.StartsWith("Paddle", StringComparison.Ordinal);

        private static ControllerModelBase Load(string family = "SteamController2")
            => ControllerModelBase.Create(family, null, false);

        /// <summary>A button's two parts: its cap, which the standard table
        /// loads, and the sign that rides it.</summary>
        private static (Model3DGroup Cap, Model3DGroup Sign) Parts(ControllerModelBase model, string button)
        {
            var parts = model.ButtonMap[button];
            Assert.True(parts.Count == 2, $"{button} has {parts.Count} parts, not a cap and a sign");
            return (parts[0], parts[1]);
        }

        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheButtonCarriesItsOwnSign(string button)
        {
            using var model = Load();
            Same(Printed[button], Drawn(Triangles(Parts(model, button).Sign), Printed[button], Front));
        }

        /// <summary>The sign is painted in the print's gray and not in its
        /// cap's color, it lights when its button does, and a click on it
        /// goes to the cap behind it.</summary>
        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheSignRidesItsButton(string button)
        {
            using var model = Load();
            var (cap, sign) = Parts(model, button);
            Rides(model, button, cap, sign);
        }

        /// <summary>Every corner of a sign stands just in front of its own
        /// cap: over the cap's edge there would be nothing behind it, and
        /// under the cap's surface it could not be seen.</summary>
        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheSignLiesOnItsCap(string button)
        {
            using var model = Load();
            var (cap, sign) = Parts(model, button);
            LiesOn(Corners(Triangles(sign)), Triangles(cap), Front, 0.04, 0.12);
        }

        /// <summary>L1, R1, L2 and R2 are cut into the button's own
        /// mesh.</summary>
        [Theory]
        [MemberData(nameof(CutButtons))]
        public void TheLettersAreEngravedInTheButton(string button)
        {
            using var model = Load();

            // A letter's walls stand upright and are as high as the letter
            // is deep. Seen from above they are its outline.
            var rim = new HashSet<(Point From, Point To)>();
            foreach (var (a, b, c) in Triangles(Host(model, button), model.RiderDecals.Contains))
                foreach (var (p, q, r) in new[] { (a, b, c), (b, c, a), (c, a, b) })
                {
                    Point low = new(p.X, p.Y), high = new(q.X, q.Y), next = new(r.X, r.Y);
                    if ((low - high).Length > 1e-6 || Math.Abs(Math.Abs(p.Z - q.Z) - 0.30) > 0.002) continue;
                    rim.Add(low.X < next.X || (low.X == next.X && low.Y < next.Y) ? (low, next) : (next, low));
                }
            Assert.NotEmpty(rim);

            bool Inside(Point p) => rim.Count(e => (e.From.Y > p.Y) != (e.To.Y > p.Y)
                && e.From.X + (p.Y - e.From.Y) / (e.To.Y - e.From.Y) * (e.To.X - e.From.X) > p.X) % 2 == 1;
            Same(Engraved[button], Draw(rim.SelectMany(e => new[] { e.From, e.To }), Engraved[button][0].Length, Inside));
        }

        /// <summary>The inside of every engraved letter is dark and is part
        /// of the button's own group, so L2 and R2 turn with their trigger.
        /// It lies 0.02 mm inside the groove, which is where the few cells
        /// go.</summary>
        [Theory]
        [MemberData(nameof(EngravedButtons))]
        public void TheEngravedLettersAreDark(string button)
        {
            using var model = Load();
            var host = Host(model, button);
            var (_, floor, viewer) = Letters(model, button);
            Same(Engraved[button], Drawn(floor, Engraved[button], viewer), apart: IsOnTop(button) ? 5 : 0);
            LiesOn(floor.Select(Middle), Triangles(host, model.RiderDecals.Contains), viewer, 0.01, 0.03, slack: 1e-9);
        }

        /// <summary>A letter keeps its whole shape when it is seen from the
        /// side, since its walls are dark as well. The page looks at L1, R1,
        /// L2 and R2 from low in front, where the near wall hides most of the
        /// floor and what is left of it looks like specks.</summary>
        [Theory]
        [MemberData(nameof(EngravedButtons))]
        public void TheLettersAreDarkFromEverySide(string button)
        {
            using var model = Load();
            var (all, floor, viewer) = Letters(model, button);
            var plain = Triangles(Host(model, button), model.RiderDecals.Contains);

            // Slants are measured from the letters' own surface, which leans
            // on the triggers.
            var face = Facing(floor);
            var across = Vector3D.CrossProduct(face, Math.Abs(face.Z) < 0.9 ? Above : Front);
            across.Normalize();
            var along = Vector3D.CrossProduct(face, across);

            var (right, up) = Axes(viewer);
            double high = floor.Max(t => Vector3D.DotProduct((Vector3D)t.A, viewer)) + 1;
            int looks = 0;
            foreach (var cell in Cells(Corners(floor).Select(SeenFrom(viewer)), Engraved[button][0].Length).SelectMany(row => row))
            {
                var over = (Point3D)(cell.X * right + cell.Y * up + high * viewer);
                double down = Reach(over, -viewer, floor);
                if (double.IsInfinity(down) || Reach(over, -viewer, all) < down - 1e-6) continue;

                // From inside the opening, 0.2 mm over the floor.
                var from = over - (down - 0.2) * viewer;
                for (int side = 0; side < 8; side++)
                {
                    double turn = side * Math.PI / 4, slant = 75 * Math.PI / 180;
                    var look = Math.Sin(slant) * (Math.Cos(turn) * across + Math.Sin(turn) * along) - Math.Cos(slant) * face;
                    Assert.True(Reach(from, look, all) < Reach(from, look, plain),
                        $"the button's own color shows in the letters on {button} at {from}");
                    looks++;
                }
            }
            Assert.True(looks > 400, $"only {looks} looks into the letters on {button}");
        }

        /// <summary>The black plate on the back leaves VALVE open. It lies on
        /// the shell and belongs to no button.</summary>
        [Fact]
        public void TheBackCarriesTheValvePlate()
        {
            using var model = Load();
            var plate = Assert.Single(model.DefaultMaterials, kv => kv.Value is DiffuseMaterial { Brush: SolidColorBrush b } && b.Color == Dark).Key;
            Assert.Contains(plate, model.model3DGroup.Children);
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(plate));
            Assert.False(model.ClickMap.ContainsKey(plate));

            Same(Plate, Drawn(Triangles(plate), Plate, Behind));
            LiesOn(Corners(Triangles(plate)), Triangles(model.MainBody), Behind, 0.04, 0.12);
        }

        /// <summary>The 2015 pad's Steam button is a cap, the film on it and
        /// the logo on the film.</summary>
        [Fact]
        public void TheSteamButtonOf2015CarriesTheLogo()
        {
            using var model = Load("SteamController");
            var parts = model.ButtonMap["ButtonGuide"];
            Assert.Equal(3, parts.Count);
            var (cap, film, logo) = (parts[0], parts[1], parts[2]);

            Same(Logo2015, Drawn(Triangles(logo), Logo2015, Front));
            Rides(model, "ButtonGuide", cap, logo);
            Assert.NotEqual(SignGray, ColorOf(model.DefaultMaterials[film]));
            LiesOn(Corners(Triangles(logo)), Triangles(film), Front, 0.04, 0.12);
        }

        // ── Reading a model ─────────────────────────────

        private static void Rides(ControllerModelBase model, string button, Model3DGroup cap, Model3DGroup sign)
        {
            Assert.Equal(SignGray, ColorOf(model.DefaultMaterials[sign]));
            Assert.All(sign.Children.OfType<GeometryModel3D>(), g => Assert.Equal(SignGray, ColorOf(g.Material)));
            Assert.NotEqual(SignGray, ColorOf(model.DefaultMaterials[cap]));

            Assert.True(model.HighlightMaterials.ContainsKey(sign), $"the sign on {button} stays dark when the button lights");
            Assert.Equal(button, model.ClickMap[cap]);
            Assert.False(model.ClickMap.ContainsKey(sign), $"the sign on {button} takes the click itself");
            Assert.Contains(sign, model.model3DGroup.Children);
        }

        private static Model3DGroup Host(ControllerModelBase model, string button) => button switch
        {
            "LeftTrigger" => model.LeftShoulderTrigger,
            "RightTrigger" => model.RightShoulderTrigger,
            _ => Assert.Single(model.ButtonMap[button]),
        };

        /// <summary>The dark inside of a button's letters: all of it, its
        /// floor alone, and where a viewer stands who sees it straight on.
        /// The bumpers' and the triggers' were cut straight down. The rear
        /// buttons lean, and their letters face the way they do.</summary>
        private static (List<(Point3D A, Point3D B, Point3D C)> All, List<(Point3D A, Point3D B, Point3D C)> Floor, Vector3D Viewer)
            Letters(ControllerModelBase model, string button)
        {
            var host = Host(model, button);
            var inside = Assert.Single(host.Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            Assert.Equal(Dark, ColorOf(inside.Material));
            Assert.NotEqual(Dark, ColorOf(model.DefaultMaterials[host]));

            var all = Triangles(inside);
            var viewer = IsOnTop(button) ? Above : Facing(all);
            var floor = all.Where(t => Vector3D.DotProduct(Facing(new() { t }), viewer) > 0.5).ToList();
            Assert.NotEmpty(floor);
            return (all, floor, viewer);
        }

        private static Color ColorOf(Material material)
            => ((SolidColorBrush)((DiffuseMaterial)material).Brush).Color;

        private static List<(Point3D A, Point3D B, Point3D C)> Triangles(Model3DGroup part,
            Func<GeometryModel3D, bool> except = null)
        {
            var list = part.Children.OfType<GeometryModel3D>()
                .Where(g => except == null || !except(g)).SelectMany(Triangles).ToList();
            Assert.NotEmpty(list);
            return list;
        }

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

        private static IEnumerable<Point3D> Corners(List<(Point3D A, Point3D B, Point3D C)> triangles)
            => triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct();

        private static Point3D Middle((Point3D A, Point3D B, Point3D C) t) => t.A + ((t.B - t.A) + (t.C - t.A)) / 3;

        /// <summary>The way some triangles face as a whole.</summary>
        private static Vector3D Facing(List<(Point3D A, Point3D B, Point3D C)> triangles)
        {
            var sum = new Vector3D();
            foreach (var (a, b, c) in triangles) sum += Vector3D.CrossProduct(b - a, c - a);
            sum.Normalize();
            return sum;
        }

        /// <summary>How far a line of sight goes before it meets one of the
        /// triangles, from either side.</summary>
        private static double Reach(Point3D from, Vector3D look, List<(Point3D A, Point3D B, Point3D C)> triangles)
        {
            double nearest = double.PositiveInfinity;
            foreach (var (a, b, c) in triangles)
            {
                Vector3D ab = b - a, ac = c - a, h = Vector3D.CrossProduct(look, ac);
                double det = Vector3D.DotProduct(ab, h);
                if (Math.Abs(det) < 1e-12) continue;
                var off = from - a;
                var q = Vector3D.CrossProduct(off, ab);
                double u = Vector3D.DotProduct(off, h) / det, v = Vector3D.DotProduct(look, q) / det;
                if (u < -1e-9 || v < -1e-9 || u + v > 1 + 1e-9) continue;
                double far = Vector3D.DotProduct(ac, q) / det;
                if (far > 1e-6) nearest = Math.Min(nearest, far);
            }
            return nearest;
        }

        /// <summary>The model as a viewer sees it who stands in the given
        /// direction. The pad's top edge is up, and from above its back
        /// is.</summary>
        private static Func<Point3D, Point> SeenFrom(Vector3D viewer)
        {
            var (right, up) = Axes(viewer);
            return p => new Point(Vector3D.DotProduct((Vector3D)p, right), Vector3D.DotProduct((Vector3D)p, up));
        }

        private static (Vector3D Right, Vector3D Up) Axes(Vector3D viewer)
        {
            var right = Vector3D.CrossProduct(Math.Abs(viewer.Z) > 0.9 ? Behind : Above, viewer);
            right.Normalize();
            return (right, Vector3D.CrossProduct(viewer, right));
        }

        private static double Side(Point from, Point to, Point p) => Vector.CrossProduct(to - from, p - from);

        private static bool Covers((Point A, Point B, Point C) t, Point p, double slack = 0)
        {
            double a = Side(t.A, t.B, p), b = Side(t.B, t.C, p), c = Side(t.C, t.A, p);
            return (a >= -slack && b >= -slack && c >= -slack) || (a <= slack && b <= slack && c <= slack);
        }

        /// <summary>A part as a picture as wide as the expected one.</summary>
        private static string[] Drawn(List<(Point3D A, Point3D B, Point3D C)> part, string[] expected, Vector3D viewer)
        {
            var view = SeenFrom(viewer);
            var flat = part.Select(t => (A: view(t.A), B: view(t.B), C: view(t.C))).ToList();
            return Draw(flat.SelectMany(t => new[] { t.A, t.B, t.C }), expected[0].Length, p => flat.Any(t => Covers(t, p)));
        }

        /// <summary>A flat shape as rows of cells, top row first: # where the
        /// middle of a cell is inside it.</summary>
        private static string[] Draw(IEnumerable<Point> corners, int across, Func<Point, bool> inside)
            => Cells(corners, across).Select(row => string.Concat(row.Select(p => inside(p) ? '#' : '.'))).ToArray();

        /// <summary>The middles of a picture's cells, row by row from the
        /// top.</summary>
        private static Point[][] Cells(IEnumerable<Point> corners, int across)
        {
            var all = corners.ToList();
            double left = all.Min(p => p.X), right = all.Max(p => p.X), low = all.Min(p => p.Y), high = all.Max(p => p.Y);
            double cell = (right - left) / across;
            int rows = (int)Math.Round((high - low) / cell);
            return Enumerable.Range(0, rows).Select(row => Enumerable.Range(0, across).Select(column =>
                new Point(left + (column + 0.5) * cell, high - (row + 0.5) * (high - low) / rows)).ToArray()).ToArray();
        }

        /// <summary>The two pictures are the same, but for so many
        /// cells.</summary>
        private static void Same(string[] expected, string[] actual, int apart = 0)
            => Assert.True(expected.Length == actual.Length
                && expected.Zip(actual, (e, a) => e.Zip(a, (x, y) => x == y ? 0 : 1).Sum()).Sum() <= apart,
                "expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", actual));

        /// <summary>Each point stands so many millimeters in front of the
        /// part behind it, seen by a viewer who stands in the given
        /// direction. The tools raise print by 0.08 mm and the inside of a
        /// groove by 0.02 mm. The slack is for points on an edge between two
        /// triangles.</summary>
        private static void LiesOn(IEnumerable<Point3D> points, List<(Point3D A, Point3D B, Point3D C)> part,
            Vector3D viewer, double least, double most, double slack = 1e-4)
        {
            var View = SeenFrom(viewer);
            double Toward(Point3D p) => Vector3D.DotProduct((Vector3D)p, viewer);

            var seen = part.Select(t => (Flat: (A: View(t.A), B: View(t.B), C: View(t.C)), At: (A: Toward(t.A), B: Toward(t.B), C: Toward(t.C))))
                .Where(t => Math.Abs(Side(t.Flat.A, t.Flat.B, t.Flat.C)) > 1e-9).ToList();
            foreach (var point in points)
            {
                var p = View(point);
                double surface = double.NegativeInfinity;
                foreach (var (flat, at) in seen)
                {
                    if (!Covers(flat, p, slack)) continue;
                    double area = Side(flat.A, flat.B, flat.C);
                    double a = Side(flat.B, flat.C, p) / area, b = Side(flat.C, flat.A, p) / area;
                    surface = Math.Max(surface, a * at.A + b * at.B + (1 - a - b) * at.C);
                }
                Assert.True(surface > double.NegativeInfinity, $"nothing lies behind the print at {point}");
                Assert.InRange(Toward(point) - surface, least, most);
            }
        }
    }
}
