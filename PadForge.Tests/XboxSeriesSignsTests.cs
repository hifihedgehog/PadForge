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
    /// The colors of what stands on the Xbox Series pads: the letters, the
    /// signs of the small buttons, the Xbox sign, the four dots, the shells,
    /// the sticks and what is pressed into the back.
    ///
    /// <para>The model came with cyan, lemon and pale green letters, with
    /// signs that could hardly be seen on black, with shells that were too
    /// pale and with a word XBOX in the shell's own color.
    /// tools/xbox_series_signs.py gives them the colors of the real pads. Most
    /// are read here the way a viewer sees them: a line of sight meets the
    /// loaded model, and the picture on the part it meets tells the
    /// color.</para>
    /// </summary>
    public class XboxSeriesSignsTests
    {
        /// <summary>The letters as they look from the front, on the square
        /// around their button.</summary>
        private static readonly Dictionary<string, string[]> Letters = new()
        {
            ["ButtonA"] = new[]
            {
                ".................",
                ".................",
                ".................",
                ".......###.......",
                ".......###.......",
                ".......#.#.......",
                "......##.##......",
                "......##.##......",
                "......##..##.....",
                ".....#######.....",
                ".....#######.....",
                ".....##....##....",
                "....##.....##....",
                "....##.....##....",
                ".................",
                ".................",
                ".................",
            },
            ["ButtonB"] = new[]
            {
                ".................",
                ".................",
                ".................",
                "......####.......",
                "......######.....",
                "......#....##....",
                "......#....##....",
                "......#....##....",
                "......######.....",
                "......#...###....",
                "......#.....#....",
                "......#.....#....",
                "......#....##....",
                "......#######....",
                ".................",
                ".................",
                ".................",
            },
            ["ButtonX"] = new[]
            {
                ".................",
                ".................",
                ".................",
                "....##....###....",
                ".....##...##.....",
                "......##.##......",
                "......##.##......",
                ".......###.......",
                ".......###.......",
                ".......###.......",
                "......##.##......",
                ".....###.##......",
                ".....##...##.....",
                "....##.....##....",
                ".................",
                ".................",
                ".................",
            },
            ["ButtonY"] = new[]
            {
                ".................",
                ".................",
                ".................",
                "....##.....##....",
                ".....##....##....",
                ".....##...##.....",
                "......##..##.....",
                ".......#.##......",
                ".......####......",
                "........##.......",
                "........##.......",
                "........##.......",
                "........##.......",
                "........##.......",
                ".................",
                ".................",
                ".................",
            },
        };

        private static readonly Vector3D Inward = new(0, 1, 0);

        /// <summary>The colors of A, B, X and Y on the pads that got new
        /// ones.</summary>
        public static TheoryData<string, string[]> Inks()
        {
            var classic = new[] { "#6ECE35", "#FD2624", "#008EE4", "#F6DE00" };
            string[] all(string color) => new[] { color, color, color, color };
            return new()
            {
                { "Carbon", classic },
                { "Robot", classic },
                { "Porsche75th", classic },
                { "ElectricVolt", all("#DEF63A") },
                { "ShockBlue", all("#104AC8") },
                { "DeepPink", all("#FF3876") },
                { "VelocityGreen", all("#00C844") },
                { "StellarShift", all("#7E30BC") },
                { "DaystrikeCamo", all("#261618") },
                { "Remix", all("#1C1C1D") },
            };
        }

        /// <summary>The colorways with pictures of their own. The custom
        /// shells take theirs from Carbon.</summary>
        public static TheoryData<string> Looks() => new()
        {
            "Carbon", "Robot", "ElectricVolt", "DaystrikeCamo", "HaloInfinite", "Starfield", "StellarShift",
            "DeepPink", "Porsche75th", "VelocityGreen", "PulseRed", "ShockBlue", "Remix",
        };

        [Theory]
        [MemberData(nameof(Inks))]
        public void TheLettersHaveTheirColor(string look, string[] colors)
        {
            using var model = Load(look);
            foreach (var ((button, letter), color) in Letters.Zip(colors))
            {
                var face = Faces(Assert.Single(model.ButtonMap[button]));
                var found = Cells(face, letter.Length).Select(row => string.Concat(row.Select(from =>
                    Seen(from, Inward, face) is { } seen && Apart(seen, color) <= 14 ? '#' : '.'))).ToArray();
                int apart = letter.Zip(found, (e, f) => e.Zip(f, (a, b) => a == b ? 0 : 1).Sum()).Sum();
                Assert.True(apart <= 16, $"{button} on {look} in {color}, expected\n{string.Join("\n", letter)}\nfound\n{string.Join("\n", found)}");
            }
        }

        /// <summary>The letters' colors end at the letters. The parts share
        /// one picture, and on these two pads everything else a viewer can see
        /// is black, white or gray. The motors inside the shell do not
        /// count.</summary>
        [Theory]
        [InlineData("Carbon")]
        [InlineData("Robot")]
        public void NothingElseTakesTheColorOfALetter(string look)
        {
            using var model = Load(look);
            var apart = Letters.Keys.Select(b => model.ButtonMap[b][0]).Append(model.LeftMotor).Append(model.RightMotor).ToList();
            foreach (var part in model.model3DGroup.Children.OfType<Model3DGroup>().Where(p => !apart.Contains(p)))
                foreach (var face in Faces(part))
                    foreach (var color in face.Colors())
                        Assert.True(Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) <= 24,
                            $"{color} at {face.At[0]} on {look}");
        }

        /// <summary>View, Menu and Share stand on their buttons in a color
        /// that can be read.</summary>
        [Theory]
        [InlineData("Carbon", "#999C9E")]
        [InlineData("HaloInfinite", "#BA9E48")]
        [InlineData("StellarShift", "#8A40C0")]
        [InlineData("Remix", "#1E1E1F")]
        [InlineData("DaystrikeCamo", "#2C1214")]
        public void TheSmallSignsCanBeRead(string look, string color)
        {
            using var model = Load(look);
            var print = Faces(Print(model));
            foreach (var button in new[] { "ButtonBack", "ButtonStart", "ButtonShare" })
            {
                var sign = Cells(Faces(Assert.Single(model.ButtonMap[button])), 40).SelectMany(row => row)
                    .Select(from => Seen(from, Inward, print)).OfType<Color>().Where(c => c.A > 250).ToList();
                Assert.True(sign.Count > 60, $"{sign.Count} points of a sign over {button}");
                Assert.True(Apart(Typical(sign), color) <= 6, $"{button} on {look} is {Typical(sign)}");
            }
        }

        /// <summary>The Xbox sign: the X in the middle and the field below
        /// it.</summary>
        [Theory]
        [InlineData("Porsche75th", "#2E2E2E", "#FFFFFF")]
        [InlineData("StellarShift", "#3A3C4C", "#FFFFFF")]
        [InlineData("Starfield", "#FFFFFF", "#D6D6D6")]
        public void TheXboxSignHasItsColors(string look, string cross, string field)
        {
            using var model = Load(look);
            var button = Faces(Assert.Single(model.ButtonMap["ButtonGuide"]));
            var cells = Cells(button, 9);
            Color x = Seen(cells[2][4], Inward, button).Value, below = Seen(cells[7][4], Inward, button).Value;
            Assert.True(Apart(x, cross) <= 8 && Apart(below, field) <= 8, $"{x} on {below}");
        }

        /// <summary>The four dots between the letters: yellow above, blue,
        /// red and green.</summary>
        [Theory]
        [InlineData("ElectricVolt", "#FFBE00", "#70CC34")]
        [InlineData("ShockBlue", "#FCD60C", "#70CC34")]
        [InlineData("PulseRed", "#FCD60C", "#70CC34")]
        [InlineData("DeepPink", "#FCD60C", "#70CC34")]
        [InlineData("VelocityGreen", "#FCD60C", "#0CB042")]
        public void TheFourDotsHaveTheirColors(string look, string above, string below)
        {
            using var model = Load(look);
            var picture = Art.Of(model.DefaultMaterials[Print(model)]);
            var dots = new[] { (1640, 481, above), (1508, 613, "#0486E8"), (1772, 613, "#EC101C"), (1640, 746, below) };
            Assert.All(dots, d => Assert.True(Apart(picture[d.Item1, d.Item2], d.Item3) <= 2, $"{picture[d.Item1, d.Item2]} for {d.Item3}"));
        }

        /// <summary>The colors of the printed shells, each read where a line
        /// of sight from the front meets the shell, so many millimeters to the
        /// right of the middle and above it.</summary>
        [Theory]
        [InlineData("HaloInfinite", -60, 10, "#5E6165")]
        [InlineData("HaloInfinite", 0, 36, "#323337")]
        [InlineData("Remix", -60, 10, "#628361")]
        [InlineData("Porsche75th", -48, 0, "#FF6210")]
        [InlineData("Porsche75th", -30, 36, "#1CCA34")]
        [InlineData("Porsche75th", -18, 30, "#1180F6")]
        [InlineData("Porsche75th", -12, 30, "#1E2436")]
        [InlineData("Porsche75th", -6, 30, "#F0212E")]
        [InlineData("Porsche75th", 0, 30, "#FCD93A")]
        [InlineData("Porsche75th", -35, 41.6, "#FCD3F4")]
        [InlineData("Porsche75th", 35, 41.6, "#FCD3F4")]
        [InlineData("Porsche75th", 32.4, -3.8, "#FCD3F4")]
        [InlineData("DaystrikeCamo", -60, -10, "#C6373E")]
        [InlineData("DaystrikeCamo", 0, 30, "#E24850")]
        [InlineData("DaystrikeCamo", 60, 10, "#666569")]
        [InlineData("StellarShift", 60, -20, "#54338E")]
        [InlineData("Starfield", 0, 36, "#D03640")]
        [InlineData("Starfield", -6, 36, "#F1B753")]
        public void ThePrintHasItsColors(string look, double right, double up, string color)
        {
            using var model = Load(look);
            var seen = Seen(new Point3D(right, -100, up), Inward, Faces(model.MainBody)).Value;
            Assert.True(Apart(seen, color) <= 10, $"{seen}, not {color}");
        }

        /// <summary>The stick caps of three colorways: dark gray, deep red and
        /// light gray.</summary>
        [Theory]
        [InlineData("Remix", "#696969")]
        [InlineData("DaystrikeCamo", "#A0282F")]
        [InlineData("Starfield", "#CCCCCC")]
        public void TheSticksHaveTheirColor(string look, string color)
        {
            using var model = Load(look);
            foreach (var stick in new[] { model.LeftThumbRing, model.RightThumbRing })
            {
                var seen = Typical(Faces(stick).Where(f => f.Facing.Y < -0.9).SelectMany(f => f.Colors()).ToList());
                Assert.True(Apart(seen, color) <= 12, $"{seen} on {look}");
            }
        }

        /// <summary>Shell and sticks are one plastic.</summary>
        [Theory]
        [InlineData("ElectricVolt", "#D6F608")]
        [InlineData("ShockBlue", "#2C61C8")]
        [InlineData("VelocityGreen", "#4AD45A")]
        [InlineData("DeepPink", "#F25086")]
        public void TheShellHasItsColor(string look, string color)
        {
            using var model = Load(look);
            foreach (var part in new[] { model.MainBody, model.LeftThumbRing, model.RightThumbRing })
            {
                var seen = Typical(Faces(part).Where(f => f.Facing.Y < -0.9).SelectMany(f => f.Colors()).ToList());
                Assert.True(Apart(seen, color) <= 14, $"{seen} on {look}");
            }
        }

        /// <summary>The ball and the word XBOX on the battery's cover are
        /// darker than the plastic they are pressed into, and so are the sign
        /// below them and the waves beside the connect button.</summary>
        [Theory]
        [MemberData(nameof(Looks))]
        public void WhatIsPressedIntoThePlasticIsDarker(string look)
        {
            using var model = Load(look);
            var print = Faces(Print(model));
            var shell = Faces(model.MainBody);
            foreach (var (x, y) in new[] { (270, 1379), (1119, 1288), (108, 966), (362, 981) })
            {
                var plate = print.First(f => f.Holds(new Point(x / 2048.0, y / 2048.0), out _));
                plate.Holds(new Point(x / 2048.0, y / 2048.0), out var at);
                Color sign = plate.Picture[x, y], plain = Seen(at + plate.Facing, -plate.Facing, shell).Value;
                double part = (sign.R + sign.G + sign.B) / (double)(plain.R + plain.G + plain.B);
                Assert.True(sign.A > 250 && part is > 0.4 and < 0.92, $"{sign} on {plain} at {x}, {y}");
            }
        }

        /// <summary>The steel around the USB port and the slot in the back are
        /// dark. The meshes differ in where they lie: the middle of the port
        /// from front to back and the middle of the slot's height.</summary>
        [Theory]
        [InlineData("Carbon", -12.15, -9.3)]
        [InlineData("Robot", -12.15, -9.3)]
        [InlineData("PulseRed", -12.15, -9.3)]
        [InlineData("ElectricVolt", -12.15, -9.8)]
        [InlineData("DaystrikeCamo", -12.15, -9.8)]
        [InlineData("DeepPink", -12.15, -9.8)]
        [InlineData("Porsche75th", -12.15, -9.8)]
        [InlineData("VelocityGreen", -12.15, -9.8)]
        [InlineData("ShockBlue", -12.15, -9.8)]
        [InlineData("HaloInfinite", -11.45, -6.9)]
        [InlineData("Starfield", -11.95, -6.9)]
        [InlineData("StellarShift", -12.95, -9.8)]
        [InlineData("Remix", -12.2, -9.8)]
        public void TheHolesAreDark(string look, double port, double slot)
        {
            using var model = Load(look);
            var shell = Faces(model.MainBody);
            var seen = new[]
            {
                Seen(new Point3D(0, port - 1.43, 100), new Vector3D(0, 0, -1), shell).Value,
                Seen(new Point3D(0, port + 1.43, 100), new Vector3D(0, 0, -1), shell).Value,
                Seen(new Point3D(0, 100, slot), new Vector3D(0, -1, 0), shell).Value,
            };
            Assert.All(seen, c => Assert.True(Math.Max(c.R, Math.Max(c.G, c.B)) <= 90, string.Join(" ", seen)));
        }

        // ── Reading a model ─────────────────────────────

        private static ControllerModelBase Load(string look) => ControllerModelBase.Create("XboxSeries", look, true);

        /// <summary>The part with the small signs, the dots and the word
        /// XBOX. It shares its picture with the Xbox sign, which rides the
        /// guide button.</summary>
        private static Model3DGroup Print(ControllerModelBase model)
        {
            var sign = Assert.Single(model.ButtonMap["ButtonGuide"][0].Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);
            return Assert.Single(model.DefaultMaterials, kv => ReferenceEquals(kv.Value, sign.Material)).Key;
        }

        /// <summary>A picture on a part.</summary>
        private sealed class Art
        {
            private static readonly ConditionalWeakTable<Material, Art> Read = new();
            private readonly byte[] _points;
            private readonly int _width, _height;

            private Art(Material material)
            {
                var brush = (ImageBrush)((DiffuseMaterial)material).Brush;
                var picture = new FormatConvertedBitmap((BitmapSource)brush.ImageSource, PixelFormats.Bgra32, null, 0);
                (_width, _height) = (picture.PixelWidth, picture.PixelHeight);
                picture.CopyPixels(_points = new byte[_width * _height * 4], _width * 4, 0);
            }

            public static Art Of(Material material) => Read.GetValue(material, m => new Art(m));

            public Color this[int x, int y]
            {
                get
                {
                    int i = (Math.Clamp(y, 0, _height - 1) * _width + Math.Clamp(x, 0, _width - 1)) * 4;
                    return Color.FromArgb(_points[i + 3], _points[i + 2], _points[i + 1], _points[i]);
                }
            }

            public Color this[Point on] => this[(int)(on.X * _width), (int)(on.Y * _height)];
        }

        /// <summary>A triangle in space and on its picture.</summary>
        private sealed record Face(Point3D[] At, Point[] On, Art Picture)
        {
            public Vector3D Facing
            {
                get
                {
                    var n = Vector3D.CrossProduct(At[1] - At[0], At[2] - At[0]);
                    n.Normalize();
                    return n;
                }
            }

            private Point Mix(double b, double c) => On[0] + b * (On[1] - On[0]) + c * (On[2] - On[0]);

            /// <summary>The colors on it, corner to corner.</summary>
            public IEnumerable<Color> Colors()
            {
                for (int b = 0; b <= 4; b++)
                    for (int c = 0; b + c <= 4; c++)
                        yield return Picture[Mix(b / 4.0, c / 4.0)];
            }

            /// <summary>Whether a point of the picture lies on it, and where
            /// that is in space.</summary>
            public bool Holds(Point p, out Point3D at)
            {
                Vector ab = On[1] - On[0], ac = On[2] - On[0], ap = p - On[0];
                double area = Vector.CrossProduct(ab, ac);
                double b = Vector.CrossProduct(ap, ac) / area, c = Vector.CrossProduct(ab, ap) / area;
                at = At[0] + b * (At[1] - At[0]) + c * (At[2] - At[0]);
                return b >= 0 && c >= 0 && b + c <= 1;
            }
        }

        private static List<Face> Faces(Model3DGroup part)
        {
            var list = new List<Face>();
            foreach (var geometry in part.Children.OfType<GeometryModel3D>())
            {
                if (geometry.Material is not DiffuseMaterial { Brush: ImageBrush }) continue;
                var mesh = (MeshGeometry3D)geometry.Geometry;
                var (at, on, corner) = (mesh.Positions.ToArray(), mesh.TextureCoordinates.ToArray(), mesh.TriangleIndices.ToArray());
                var picture = Art.Of(geometry.Material);
                for (int i = 0; i + 2 < corner.Length; i += 3)
                    list.Add(new Face(corner[i..(i + 3)].Select(c => at[c]).ToArray(), corner[i..(i + 3)].Select(c => on[c]).ToArray(), picture));
            }
            return list;
        }

        /// <summary>Points in front of a part, spread evenly over the
        /// rectangle around it, top row first.</summary>
        private static Point3D[][] Cells(List<Face> part, int across)
        {
            var all = part.SelectMany(f => f.At).ToList();
            double left = all.Min(p => p.X), wide = all.Max(p => p.X) - left, top = all.Max(p => p.Z), high = top - all.Min(p => p.Z);
            return Enumerable.Range(0, across).Select(row => Enumerable.Range(0, across).Select(column =>
                new Point3D(left + (column + 0.5) / across * wide, -100, top - (row + 0.5) / across * high)).ToArray()).ToArray();
        }

        /// <summary>The color a line of sight meets first.</summary>
        private static Color? Seen(Point3D from, Vector3D look, List<Face> faces)
        {
            double nearest = double.PositiveInfinity;
            Color? seen = null;
            foreach (var face in faces)
            {
                Vector3D ab = face.At[1] - face.At[0], ac = face.At[2] - face.At[0], h = Vector3D.CrossProduct(look, ac);
                double det = Vector3D.DotProduct(ab, h);
                if (Math.Abs(det) < 1e-12) continue;
                var off = from - face.At[0];
                var q = Vector3D.CrossProduct(off, ab);
                double b = Vector3D.DotProduct(off, h) / det, c = Vector3D.DotProduct(look, q) / det, far = Vector3D.DotProduct(ac, q) / det;
                if (b < -1e-9 || c < -1e-9 || b + c > 1 + 1e-9 || far < 0 || far >= nearest) continue;
                nearest = far;
                seen = face.Picture[face.On[0] + b * (face.On[1] - face.On[0]) + c * (face.On[2] - face.On[0])];
            }
            return seen;
        }

        private static Color Typical(List<Color> colors)
        {
            byte middle(Func<Color, byte> channel) => colors.Select(channel).OrderBy(v => v).ElementAt(colors.Count / 2);
            return Color.FromRgb(middle(c => c.R), middle(c => c.G), middle(c => c.B));
        }

        /// <summary>How far two colors are apart in the channel where they
        /// differ most.</summary>
        private static int Apart(Color a, string color)
        {
            var b = (Color)ColorConverter.ConvertFromString(color);
            return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        }
    }
}
