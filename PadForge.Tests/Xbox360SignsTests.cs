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
    /// The letters, the words and the numbers of the white Xbox 360
    /// controller, and its two small buttons.
    ///
    /// <para>The mesh came without the words on the shell. Its letters had
    /// the color of the ground they stand on, and BACK and START were gray
    /// lozenges in the wrong place. tools/xbox_360_signs.py makes those
    /// parts. Each sign is read back out of the loaded model here as a small
    /// picture, so a sign that is mirrored, upside down, missing or on the
    /// wrong button fails and shows what it found.</para>
    /// </summary>
    public class Xbox360SignsTests
    {
        /// <summary>The letters below the four clear caps, seen from the
        /// front.</summary>
        private static readonly Dictionary<string, string[]> Letters = new()
        {
            ["ButtonA"] = new[]
            {
                ".....#####.....",
                "....#######....",
                "....#######....",
                "....#######....",
                "...####.####...",
                "...####.####...",
                "...####.####...",
                "..####...####..",
                "..###########..",
                "..###########..",
                "..###########..",
                ".#############.",
                ".####.....####.",
                ".####.....####.",
                "#####.....#####",
                "#####.....#####",
            },
            ["ButtonB"] = new[]
            {
                "##########...",
                "###########..",
                "############.",
                "############.",
                "#####...####.",
                "#####...####.",
                "###########..",
                "##########...",
                "############.",
                "#############",
                "#####...#####",
                "#####...#####",
                "#############",
                "############.",
                "############.",
                "##########...",
            },
            ["ButtonX"] = new[]
            {
                ".####.....####.",
                ".#####...#####.",
                "..####...####..",
                "..#####.#####..",
                "...####.####...",
                "...#########...",
                "....#######....",
                "....#######....",
                "....#######....",
                "....#######....",
                "...#########...",
                "...####.####...",
                "..#####.#####..",
                "..####...####..",
                ".#####...#####.",
                ".####.....####.",
                "#####.....#####",
            },
            ["ButtonY"] = new[]
            {
                "#####...#####",
                ".####...####.",
                ".####...####.",
                "..####.####..",
                "..####.####..",
                "..####.####..",
                "...#######...",
                "...#######...",
                "....#####....",
                "....#####....",
                "....#####....",
                "....#####....",
                "....#####....",
                "....#####....",
                "....#####....",
                "....#####....",
            },
        };

        /// <summary>What is sunk into the shell. The two words run along an
        /// arc over their buttons.</summary>
        private static readonly Dictionary<string, string[]> OnTheShell = new()
        {
            ["BACK"] = new[]
            {
                "...................................###..",
                ".............................###..####..",
                ".........................##..###..###...",
                "......................#####..###.####...",
                ".....................######..###.###....",
                ".....................####....#######....",
                "....................####.....########...",
                "....................###.......#######...",
                ".............##.....###.......###.####..",
                "...........#####....####......###..####.",
                "...........######...#####..######...####",
                "...........#######...############.......",
                "...........###.#####..#######...........",
                "...........###..#####..####.............",
                "............###.######..................",
                ".....##.....##########..................",
                "....####....#####..#....................",
                "...#####....####........................",
                "..######.##..###........................",
                ".###..######.###........................",
                "#####.#########.........................",
                ".#######..###...........................",
                "..#####...##............................",
                "...#####.###............................",
                "....#######.............................",
                ".....#####..............................",
                "......###...............................",
                "........#...............................",
            },
            ["START"] = new[]
            {
                "...#####......................................",
                ".########..##.................................",
                ".########..#####..............................",
                ".###....#.#########...........................",
                ".####........########.........................",
                ".######......#######..........................",
                "..######.....###...#...##.....................",
                "....####....####......#####...................",
                "#....####...####.....#######..................",
                "########....####....####.###..................",
                "########....###....####.###...................",
                ".######....####...####..###....##.............",
                "...........####..####...###...####............",
                "............##..###########..######...........",
                "................###########.########..........",
                ".................##...####.#####..###.........",
                ".......................###.####...###.........",
                "......................##########.####.........",
                ".......................##############.........",
                "........................#####.#######..##.....",
                ".........................###..###.....####....",
                "..........................#..####......###....",
                ".............................####.......###...",
                ".............................###.......#####..",
                "..............................##......######..",
                "...............................#....#########.",
                "...................................######.####",
                ".................................#######...##.",
                ".................................#####........",
                "..................................###.........",
                "..................................#...........",
            },
            ["1"] = new[]
            {
                "....####",
                "...#####",
                "########",
                "########",
                "########",
                "#..#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
                "...#####",
            },
            ["2"] = new[]
            {
                "..#####..",
                ".#######.",
                ".########",
                ".#...####",
                ".....####",
                ".....####",
                "...#####.",
                "..#####..",
                ".#####...",
                ".###.....",
                "#########",
                "#########",
                "#########",
            },
            ["3"] = new[]
            {
                ".######..",
                "########.",
                "#########",
                "#....####",
                ".....####",
                ".#######.",
                ".######..",
                ".#######.",
                "....#####",
                ".....####",
                "#....####",
                "#########",
                "########.",
                "######...",
            },
            ["4"] = new[]
            {
                "....###..",
                "....###..",
                "...####..",
                "..#####..",
                "..##.##..",
                ".###.##..",
                "###..##..",
                "#########",
                "#########",
                ".....##..",
                ".....##..",
            },
        };

        /// <summary>The walls of the triangles sunk into BACK and
        /// START.</summary>
        private static readonly Dictionary<string, string[]> Pointers = new()
        {
            ["ButtonBack"] = new[]
            {
                "..............##.",
                "............##..#",
                "..........###...#",
                ".........##.....#",
                ".......##.......#",
                ".....##.........#",
                "...###..........#",
                "..##............#",
                "##..............#",
                "#...............#",
                "##..............#",
                "..##............#",
                "...###..........#",
                ".....##.........#",
                ".......##.......#",
                ".........##.....#",
                "..........###...#",
                "............##..#",
                "..............##.",
            },
            ["ButtonStart"] = new[]
            {
                ".##..............",
                "#..##............",
                "#...###..........",
                "#.....##.........",
                "#.......##.......",
                "#.........##.....",
                "#..........###...",
                "#............##..",
                "#..............##",
                "#...............#",
                "#..............##",
                "#............##..",
                "#..........###...",
                "#.........##.....",
                "#.......##.......",
                "#.....##.........",
                "#...###..........",
                "#..##............",
                ".##..............",
            },
        };

        private static readonly Color White = Color.FromRgb(0xE4, 0xE5, 0xE2);
        private static readonly Color Sunk = Color.FromRgb(0xA1, 0xA2, 0x9F);
        private static readonly Color Black = Color.FromRgb(0x1C, 0x1D, 0x1F);
        private static readonly Color Lit = Color.FromRgb(0x35, 0xD0, 0x50);

        public static TheoryData<string> LetterButtons() => new(Letters.Keys);
        public static TheoryData<string> ShellSigns() => new(OnTheShell.Keys);
        public static TheoryData<string> SmallButtons() => new(Pointers.Keys);

        private static ControllerModelBase Load() => ControllerModelBase.Create("XBOX360", null, false);

        /// <summary>A letter button's three parts: the floor, the letter on
        /// it and the clear cap over both.</summary>
        private static (Model3DGroup Floor, Model3DGroup Letter, Model3DGroup Cap) Parts(ControllerModelBase model, string button)
        {
            var parts = model.ButtonMap[button];
            Assert.True(parts.Count == 3, $"{button} has {parts.Count} parts, not a floor, a letter and a cap");
            return (parts[0], parts[1], parts[2]);
        }

        [Theory]
        [MemberData(nameof(LetterButtons))]
        public void TheCapCarriesItsLetter(string button)
        {
            using var model = Load();
            Same(Letters[button], Drawn(Triangles(Parts(model, button).Letter), Letters[button]));
        }

        /// <summary>The letter is lighter than its floor and shows through
        /// the cap, which is clear. It lights when its button does, and a
        /// click on it goes to the cap.</summary>
        [Theory]
        [MemberData(nameof(LetterButtons))]
        public void TheLetterShowsThroughTheClearCap(string button)
        {
            using var model = Load();
            var (floor, letter, cap) = Parts(model, button);
            Color ground = ColorOf(model, floor), sign = ColorOf(model, letter), clear = ColorOf(model, cap);

            Assert.Equal(0xFF, ground.A);
            Assert.Equal(0xFF, sign.A);
            Assert.True(Light(sign) - Light(ground) > 40, $"{button}: {sign} on {ground}");
            Assert.InRange(clear.A, 20, 110);
            Assert.Equal(Color.FromRgb(ground.R, ground.G, ground.B), Color.FromRgb(clear.R, clear.G, clear.B));

            Assert.True(model.HighlightMaterials.ContainsKey(letter), $"the letter on {button} stays dark when the button lights");
            Assert.Equal(button, model.ClickMap[cap]);
            Assert.False(model.ClickMap.ContainsKey(letter), $"the letter on {button} takes the click itself");
        }

        /// <summary>The letter's face stands well clear of the floor and
        /// stays under the cap all over.</summary>
        [Theory]
        [MemberData(nameof(LetterButtons))]
        public void TheLetterStandsBetweenTheFloorAndTheCap(string button)
        {
            using var model = Load();
            var (floor, letter, cap) = Parts(model, button);
            var face = Corners(Triangles(letter).Where(t => Up(t).Y < -0.8)).ToList();
            Assert.True(face.Count > 8, $"the letter on {button} has {face.Count} corners in front");
            LiesOn(face, Triangles(floor), 0.8, 1.5);
            LiesOn(face, Triangles(cap), -0.8, -0.2);
        }

        /// <summary>What light passes through is drawn after everything
        /// else, or it would hide what lies below it.</summary>
        [Fact]
        public void TheClearCapsAreDrawnLast()
        {
            using var model = Load();
            var drawn = model.model3DGroup.Children;
            var caps = Letters.Keys.Select(button => (Model3D)Parts(model, button).Cap).ToList();
            Assert.Equal(caps, drawn.Skip(drawn.Count - 4));
        }

        [Theory]
        [MemberData(nameof(ShellSigns))]
        public void TheShellCarriesItsWordsAndNumbers(string sign)
        {
            using var model = Load();
            Same(OnTheShell[sign], Drawn(Sign(model, sign), OnTheShell[sign]));
        }

        /// <summary>BACK, START, the numbers and the step that joins the two
        /// small buttons with the ring are one part. It lies on the shell,
        /// faces the player and belongs to no button.</summary>
        [Fact]
        public void TheSignsOfTheShellBelongToNoButton()
        {
            using var model = Load();
            var part = OnShell(model);
            Assert.Contains(part, model.model3DGroup.Children);
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(part));
            Assert.False(model.ClickMap.ContainsKey(part));

            var signs = Triangles(part);
            Assert.All(signs, t => Assert.True(Up(t).Y < 0, $"a sign shows its back at {t.A}"));
            LiesOn(Corners(signs), Triangles(model.MainBody), 0.04, 0.12);
        }

        /// <summary>BACK and START are white like the shell and nearly round.
        /// They stand level with the ring, and each has a sunken triangle
        /// that points away from it.</summary>
        [Theory]
        [MemberData(nameof(SmallButtons))]
        public void TheSmallButtonPointsAwayFromTheRing(string button)
        {
            using var model = Load();
            var parts = model.ButtonMap[button];
            Assert.True(parts.Count == 2, $"{button} has {parts.Count} parts, not a button and the walls of its triangle");
            var (whole, walls) = (parts[0], parts[1]);

            Same(Pointers[button], Drawn(Triangles(walls), Pointers[button]));
            LiesOn(Corners(Triangles(walls)), Triangles(whole), 0.005, 0.02);
            Assert.Equal(White, ColorOf(model, whole));
            Assert.Equal(Sunk, ColorOf(model, walls));
            Assert.Equal(button, model.ClickMap[whole]);
            Assert.False(model.ClickMap.ContainsKey(walls));

            Rect3D at = whole.Bounds, ring = Ring(model).Bounds;
            Assert.InRange(at.Z + at.SizeZ / 2 - ring.Z - ring.SizeZ / 2, -0.1, 0.1);
            Assert.InRange(at.SizeX / at.SizeZ, 1.1, 1.25);
        }

        /// <summary>The ring around the Xbox button is black. The quarter
        /// from 9 to 12 is lit, as it is for the first player.</summary>
        [Fact]
        public void TheFirstQuarterOfTheRingIsLit()
        {
            using var model = Load();
            var lit = Assert.Single(PartsIn(model, Lit));
            Rect3D ring = Ring(model).Bounds, at = lit.Bounds;
            double x = ring.X + ring.SizeX / 2, z = ring.Z + ring.SizeZ / 2, r = ring.SizeX / 2;

            Assert.InRange(at.X, x - r, x - r + 0.3);
            Assert.InRange(at.X + at.SizeX, x - 0.3, x);
            Assert.InRange(at.Z, z, z + 0.3);
            Assert.InRange(at.Z + at.SizeZ, z + r - 0.3, z + r);
            LiesOn(Corners(Triangles(lit)), Triangles(Ring(model)), 0.01, 0.1);
        }

        /// <summary>The bumpers and the triggers are as white as the shell.
        /// The directional pad and the sticks are gray.</summary>
        [Fact]
        public void TheBumpersAndTheTriggersAreWhiteLikeTheShell()
        {
            using var model = Load();
            foreach (var part in new[] { model.MainBody, model.LeftShoulderTrigger, model.RightShoulderTrigger }.Concat(model.ButtonMap["LeftShoulder"]).Concat(model.ButtonMap["RightShoulder"]))
                Assert.Equal(White, ColorOf(model, part));
            foreach (var part in model.ButtonMap["DPadUp"].Append(model.LeftThumb).Append(model.LeftThumbRing).Append(model.RightThumb).Append(model.RightThumbRing))
                Assert.True(Light(ColorOf(model, part)) < 140);
        }

        /// <summary>The cap of a stick is one piece in one gray. The light in
        /// its hollow runs out level at the edge, where the mesh had a sharp
        /// one and showed a darker disc.</summary>
        [Theory]
        [InlineData("LeftThumbButton")]
        [InlineData("RightThumbButton")]
        public void TheCapOfAStickIsOnePiece(string button)
        {
            using var model = Load();
            var middle = Assert.Single(model.ButtonMap[button]);
            var ring = button == "LeftThumbButton" ? model.LeftThumbRing : model.RightThumbRing;
            Assert.Equal(ColorOf(model, middle), ColorOf(model, ring));

            Rect3D at = ring.Bounds;
            var center = new Point(at.X + at.SizeX / 2, at.Z + at.SizeZ / 2);
            int edge = 0;
            foreach (var geometry in middle.Children.Concat(ring.Children).OfType<GeometryModel3D>())
            {
                var mesh = (MeshGeometry3D)geometry.Geometry;
                foreach (var (place, look) in mesh.Positions.Zip(mesh.Normals))
                {
                    double far = (Seen(place) - center).Length;
                    if (far > 7.95 || far < 7.8 || look.Y > -0.9 * look.Length) continue;
                    Assert.InRange(Math.Abs(look.X) + Math.Abs(look.Z), 0, 0.05 * look.Length);
                    edge++;
                }
            }
            Assert.True(edge > 20, $"only {edge} corners at the edge of the hollow of {button}");
        }

        /// <summary>The tool moves the two small holes in the shell. A
        /// triangle beside them that turned over would show its dark
        /// back.</summary>
        [Fact]
        public void TheShellAroundTheRingFacesThePlayer()
        {
            using var model = Load();
            int seen = 0;
            foreach (var geometry in model.MainBody.Children.OfType<GeometryModel3D>())
            {
                var mesh = (MeshGeometry3D)geometry.Geometry;
                var (at, look, corner) = (mesh.Positions.ToArray(), mesh.Normals.ToArray(), mesh.TriangleIndices.ToArray());
                for (int i = 0; i + 2 < corner.Length; i += 3)
                {
                    Point3D a = at[corner[i]], b = at[corner[i + 1]], c = at[corner[i + 2]];
                    var wanted = look[corner[i]] + look[corner[i + 1]] + look[corner[i + 2]];
                    var up = Vector3D.CrossProduct(b - a, c - a);
                    if (wanted.Y > -2.9 * look[corner[i]].Length || a.Z < 5 || a.Z > 35 || Math.Abs(a.X) > 30 || up.Length < 1e-3) continue;
                    Assert.True(up.Y < 0, $"the shell shows its back at {a}");
                    seen++;
                }
            }
            Assert.True(seen > 100, $"only {seen} triangles of the shell looked at");
        }

        /// <summary>The slit between the front shell and the top edge is
        /// closed from inside. The stems of the buttons showed through it as
        /// colored slivers when the model was seen from the top.</summary>
        [Fact]
        public void NoButtonShowsThroughTheSeamOnTop()
        {
            using var model = Load();
            var inside = Letters.Keys.Concat(Pointers.Keys).SelectMany(button => model.ButtonMap[button]).Append(Ring(model)).ToHashSet();
            var all = model.model3DGroup.Children.OfType<Model3DGroup>()
                .SelectMany(part => Triangles(part).Select(t => (Part: part, At: t))).ToList();
            for (double x = -52; x <= 52; x += 4)
            {
                var near = all.Where(t => Math.Min(t.At.A.X, Math.Min(t.At.B.X, t.At.C.X)) <= x
                    && Math.Max(t.At.A.X, Math.Max(t.At.B.X, t.At.C.X)) >= x).ToList();
                for (double y = -12; y <= -9; y += 0.1)
                {
                    var p = new Point(x, y);
                    double highest = double.NegativeInfinity;
                    Model3DGroup seen = null;
                    foreach (var (part, (a, b, c)) in near)
                    {
                        Point from = new(a.X, a.Y), over = new(b.X, b.Y), to = new(c.X, c.Y);
                        double area = Side(from, over, to);
                        if (Math.Abs(area) < 1e-9 || !Covers((from, over, to), p)) continue;
                        double u = Side(over, to, p) / area, v = Side(to, from, p) / area;
                        double z = u * a.Z + v * b.Z + (1 - u - v) * c.Z;
                        if (z > highest) (highest, seen) = (z, part);
                    }
                    Assert.NotNull(seen);
                    Assert.False(inside.Contains(seen), $"the inside of the shell shows from the top at {p}");
                }
            }
        }

        // ── Reading a model ─────────────────────────────

        private static List<Model3DGroup> PartsIn(ControllerModelBase model, Color color)
            => model.model3DGroup.Children.OfType<Model3DGroup>().Where(part => ColorOf(model, part) == color).ToList();

        /// <summary>The black ring around the Xbox button, 17.2 mm
        /// wide.</summary>
        private static Model3DGroup Ring(ControllerModelBase model)
            => Assert.Single(PartsIn(model, Black), part => Math.Abs(part.Bounds.SizeX - 17.2) < 0.05);

        /// <summary>The part with the signs of the shell. The triangles of
        /// the two small buttons have its color too, but they are far
        /// smaller.</summary>
        private static Model3DGroup OnShell(ControllerModelBase model)
            => Assert.Single(PartsIn(model, Sunk), part => part.Bounds.SizeX > 30);

        /// <summary>One word or number of the shell. The step around the ring
        /// is the one piece that is wider than 30 mm.</summary>
        private static List<(Point3D A, Point3D B, Point3D C)> Sign(ControllerModelBase model, string sign)
        {
            var at = Ring(model).Bounds;
            double x = at.X + at.SizeX / 2, z = at.Z + at.SizeZ / 2;
            bool Is((double X, double Z) middle, double wide) => wide < 30 && sign switch
            {
                "BACK" => middle.X < x - 12,
                "START" => middle.X > x + 12,
                "1" => middle.X > x - 12 && middle.X < x && middle.Z > z,
                "2" => middle.X < x + 12 && middle.X > x && middle.Z > z,
                "3" => middle.X > x - 12 && middle.X < x && middle.Z < z,
                "4" => middle.X < x + 12 && middle.X > x && middle.Z < z,
                _ => false,
            };
            var found = Pieces(Triangles(OnShell(model))).Where(piece =>
            {
                double left = Corners(piece).Min(p => p.X), right = Corners(piece).Max(p => p.X);
                double low = Corners(piece).Min(p => p.Z), high = Corners(piece).Max(p => p.Z);
                return Is(((left + right) / 2, (low + high) / 2), right - left);
            }).SelectMany(piece => piece).ToList();
            Assert.NotEmpty(found);
            return found;
        }

        /// <summary>The triangles sorted into pieces that hang together at
        /// their corners.</summary>
        private static List<List<(Point3D A, Point3D B, Point3D C)>> Pieces(List<(Point3D A, Point3D B, Point3D C)> triangles)
        {
            var pieces = new List<(HashSet<Point3D> At, List<(Point3D, Point3D, Point3D)> Triangles)>();
            foreach (var t in triangles)
            {
                var corners = new[] { t.A, t.B, t.C };
                var touched = pieces.Where(piece => corners.Any(piece.At.Contains)).ToList();
                (HashSet<Point3D> At, List<(Point3D, Point3D, Point3D)> Triangles) one = (new(corners), new() { t });
                foreach (var piece in touched)
                {
                    one.At.UnionWith(piece.At);
                    one.Triangles.AddRange(piece.Triangles);
                    pieces.Remove(piece);
                }
                pieces.Add(one);
            }
            return pieces.Select(piece => piece.Triangles).ToList();
        }

        /// <summary>The color of a part. A clear cap has a shine over its
        /// color, so its first layer is read.</summary>
        private static Color ColorOf(ControllerModelBase model, Model3DGroup part)
        {
            var material = model.DefaultMaterials[part];
            if (material is MaterialGroup layers) material = layers.Children[0];
            return ((SolidColorBrush)((DiffuseMaterial)material).Brush).Color;
        }

        private static double Light(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

        private static List<(Point3D A, Point3D B, Point3D C)> Triangles(Model3DGroup part)
        {
            var list = new List<(Point3D, Point3D, Point3D)>();
            foreach (var geometry in part.Children.OfType<GeometryModel3D>())
            {
                var mesh = (MeshGeometry3D)geometry.Geometry;
                var (at, corner) = (mesh.Positions.ToArray(), mesh.TriangleIndices.ToArray());
                for (int i = 0; i + 2 < corner.Length; i += 3)
                    list.Add((at[corner[i]], at[corner[i + 1]], at[corner[i + 2]]));
            }
            Assert.NotEmpty(list);
            return list;
        }

        private static IEnumerable<Point3D> Corners(IEnumerable<(Point3D A, Point3D B, Point3D C)> triangles)
            => triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct();

        /// <summary>The way a triangle faces.</summary>
        private static Vector3D Up((Point3D A, Point3D B, Point3D C) t)
        {
            var up = Vector3D.CrossProduct(t.B - t.A, t.C - t.A);
            up.Normalize();
            return up;
        }

        /// <summary>A place as the player sees it, who looks at the front
        /// with the top edge up.</summary>
        private static Point Seen(Point3D p) => new(p.X, p.Z);

        private static double Side(Point from, Point to, Point p) => Vector.CrossProduct(to - from, p - from);

        private static bool Covers((Point A, Point B, Point C) t, Point p, double slack = 0)
        {
            double a = Side(t.A, t.B, p), b = Side(t.B, t.C, p), c = Side(t.C, t.A, p);
            return (a >= -slack && b >= -slack && c >= -slack) || (a <= slack && b <= slack && c <= slack);
        }

        /// <summary>A part as rows of cells, top row first and as wide as the
        /// expected picture: # where the middle of a cell lies on the
        /// part.</summary>
        private static string[] Drawn(List<(Point3D A, Point3D B, Point3D C)> part, string[] expected)
        {
            var flat = part.Select(t => (A: Seen(t.A), B: Seen(t.B), C: Seen(t.C))).ToList();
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

        private static void Same(string[] expected, string[] actual)
            => Assert.True(expected.SequenceEqual(actual),
                "expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", actual));

        /// <summary>Each point stands so many millimeters in front of the
        /// part behind it. The slack is for points on an edge between two
        /// triangles.</summary>
        private static void LiesOn(IEnumerable<Point3D> points, List<(Point3D A, Point3D B, Point3D C)> part,
            double least, double most, double slack = 1e-4)
        {
            var flat = part.Select(t => (On: (A: Seen(t.A), B: Seen(t.B), C: Seen(t.C)), Y: (A: t.A.Y, B: t.B.Y, C: t.C.Y)))
                .Where(t => Math.Abs(Side(t.On.A, t.On.B, t.On.C)) > 1e-9).ToList();
            foreach (var point in points)
            {
                var p = Seen(point);
                double surface = double.PositiveInfinity;
                foreach (var (on, y) in flat)
                {
                    if (!Covers(on, p, slack)) continue;
                    double area = Side(on.A, on.B, on.C);
                    double a = Side(on.B, on.C, p) / area, b = Side(on.C, on.A, p) / area;
                    surface = Math.Min(surface, a * y.A + b * y.B + (1 - a - b) * y.C);
                }
                Assert.True(surface < double.PositiveInfinity, $"nothing lies behind the sign at {point}");
                Assert.InRange(surface - point.Y, least, most);
            }
        }
    }
}
