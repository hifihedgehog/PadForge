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
    /// The surfaces of the two Steam Controllers: which parts are glossy
    /// black and which are dull, and what Valve's CAD leaves closed or
    /// coarse.
    ///
    /// <para>tools/steam_controller_2015_surfaces.py and
    /// tools/steam_controller_2026_surfaces.py make the meshes. A test looks
    /// at a place on the controller's front from straight ahead and asks
    /// which part shows there and how far to the front it stands.</para>
    /// </summary>
    public class SteamControllerSurfacesTests
    {
        private static readonly Color Gap = Color.FromRgb(0x05, 0x05, 0x06);

        /// <summary>The two counters of the 2015 pad's B are islands of the
        /// black cap, level with the letter around them. They were half
        /// missing, and one looked 1.2 mm deep into the button beside
        /// them.</summary>
        [Fact]
        public void TheCountersOfTheBAreLevelWithIt()
        {
            using var model = ControllerModelBase.Create("SteamController", null, false);
            var (cap, letter) = (model.ButtonMap["ButtonB"][0], model.ButtonMap["ButtonB"][1]);
            var box = letter.Bounds;
            var look = new Front(cap, letter);

            // The letter as a picture of cells, with a rim of empty ones.
            const double cell = 0.1;
            int across = (int)(box.SizeX / cell) + 2, up = (int)(box.SizeZ / cell) + 2;
            var seen = new (Model3DGroup Part, double Height, Point Place)[across, up];
            for (int i = 0; i < across; i++)
                for (int j = 0; j < up; j++)
                    seen[i, j] = look.At(box.X + (i - 0.5) * cell, box.Z + (j - 0.5) * cell);

            // The face of the cap around the letter, from its rim inward,
            // is everything outside. What is left are the counters.
            double top = seen.Cast<(Model3DGroup Part, double Height, Point Place)>().Where(s => s.Part == letter).Max(s => s.Height);
            bool Ink(int i, int j) => seen[i, j].Part == letter && seen[i, j].Height > top - 0.9;
            var group = new int[across, up];
            var sizes = new List<int>();
            for (int i = 0; i < across; i++)
                for (int j = 0; j < up; j++)
                    if (group[i, j] == 0 && !Ink(i, j)) sizes.Add(Fill(group, i, j, sizes.Count + 1, Ink));
            var holes = Enumerable.Range(1, sizes.Count).Where(k => k != group[0, 0] && sizes[k - 1] > 20).ToList();
            Assert.Equal(2, holes.Count);

            var ink = (from i in Enumerable.Range(0, across) from j in Enumerable.Range(0, up) where Ink(i, j) select (I: i, J: j)).ToList();
            for (int i = 0; i < across; i++)
                for (int j = 0; j < up; j++)
                {
                    if (!holes.Contains(group[i, j])) continue;
                    var near = ink.MinBy(k => (k.I - i) * (k.I - i) + (k.J - j) * (k.J - j));
                    double below = seen[near.I, near.J].Height - seen[i, j].Height;
                    Assert.True(seen[i, j].Part == cap && Math.Abs(below) < 0.25, $"the cap lies {below:F2} mm below the letter");
                }
        }

        private static int Fill(int[,] group, int i, int j, int number, Func<int, int, bool> wall)
        {
            int count = 0;
            var todo = new Stack<(int, int)>();
            todo.Push((i, j));
            while (todo.Count > 0)
            {
                (i, j) = todo.Pop();
                if (i < 0 || j < 0 || i >= group.GetLength(0) || j >= group.GetLength(1) || group[i, j] != 0 || wall(i, j)) continue;
                group[i, j] = number;
                count++;
                todo.Push((i + 1, j)); todo.Push((i - 1, j)); todo.Push((i, j + 1)); todo.Push((i, j - 1));
            }
            return count;
        }

        /// <summary>The 2015 pad's letter buttons, its two small buttons, its
        /// Steam button with the film on it and the polished face are one
        /// glossy black, far darker than the dull shell.</summary>
        [Fact]
        public void TheGlossyPartsOf2015AreOneBlack()
        {
            using var model = ControllerModelBase.Create("SteamController", null, false);
            var black = ColorOf(model, Polished(model));
            Assert.True(2 * black.G < ColorOf(model, model.MainBody).G);
            foreach (string button in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY", "ButtonBack", "ButtonStart", "ButtonGuide" })
                Assert.Equal(black, ColorOf(model, model.ButtonMap[button][0]));
            Assert.Equal(black, ColorOf(model, model.ButtonMap["ButtonGuide"][1]));
        }

        /// <summary>The arrows on the 2015 pad's two small buttons are darker
        /// than the logo between them.</summary>
        [Theory]
        [InlineData("ButtonBack")]
        [InlineData("ButtonStart")]
        public void TheArrowsOf2015AreGray(string button)
        {
            using var model = ControllerModelBase.Create("SteamController", null, false);
            byte arrow = ColorOf(model, model.ButtonMap[button][1]).G, logo = ColorOf(model, model.ButtonMap["ButtonGuide"][2]).G;
            Assert.InRange(arrow, 0.5 * logo, 0.7 * logo);
        }

        /// <summary>The 2015 pad's face is polished around the plate with the
        /// buttons: the strip above it, the inside of both grips and the
        /// bridge below. Each row is a place on the border and the way
        /// outward. The polished part shows 0.6 mm inside of it and the dull
        /// one 0.6 mm outside, and the surface goes on without a step.</summary>
        [Theory]
        [InlineData(5, 34.3, 0, 1)]
        [InlineData(33.5, 33.9, 0, 1)]
        [InlineData(53.4, 31.4, 0.4, 0.9)]
        [InlineData(62.1, 25.7, 0.75, 0.65)]
        [InlineData(67.2, 12.3, 1, 0.15)]
        [InlineData(67.4, -10.5, 1, 0)]
        [InlineData(63.4, -27.8, 0.95, -0.3)]
        [InlineData(58.2, -42.5, 0.9, -0.4)]
        [InlineData(50.1, -59.3, 0.8, -0.6)]
        [InlineData(5, 24.2, 0, -1)]
        [InlineData(24, 24.2, 0, -1)]
        [InlineData(35.6, -20, -0.8, 0.65)]
        [InlineData(5, -32.6, 0, 1)]
        public void TheFaceOf2015IsPolishedAroundThePlate(double x, double z, double outX, double outZ)
        {
            using var model = ControllerModelBase.Create("SteamController", null, false);
            var face = Polished(model);
            var look = new Front(model.MainBody, face);
            foreach (int side in new[] { 1, -1 })
            {
                var inside = look.At(side * (x - 0.6 * outX), z - 0.6 * outZ);
                var outside = look.At(side * (x + 0.6 * outX), z + 0.6 * outZ);
                Assert.True(inside.Part == face, $"the face is dull inside of the border at {side * x}, {z}");
                Assert.True(outside.Part == model.MainBody, $"the face is polished outside of the border at {side * x}, {z}");
                double line = look.At(side * x, z).Height;
                Assert.InRange(line, Math.Min(inside.Height, outside.Height) - 0.1, Math.Max(inside.Height, outside.Height) + 0.1);
            }
        }

        /// <summary>The polished face is shell. It belongs to no button and
        /// takes no click.</summary>
        [Fact]
        public void ThePolishedFaceBelongsToNoButton()
        {
            using var model = ControllerModelBase.Create("SteamController", null, false);
            BelongsToNobody(model, Polished(model));
        }

        private static Model3DGroup Polished(ControllerModelBase model)
        {
            var around = new Front(model.model3DGroup.Children.OfType<Model3DGroup>().ToArray());
            var face = around.At(0, 29).Part;
            Assert.NotSame(model.MainBody, face);
            return face;
        }

        /// <summary>The 2026 pad's D-pad and sticks are the glossy black of
        /// its letter buttons. Its trackpads, View, Menu, the Steam button
        /// and the three dots are the shell's own black.</summary>
        [Fact]
        public void ThePartsOf2026HaveTheirColors()
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var glossy = ColorOf(model, model.ButtonMap["ButtonA"][0]);
            foreach (string button in new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight", "LeftThumbButton", "RightThumbButton" })
                Assert.Equal(glossy, ColorOf(model, Assert.Single(model.ButtonMap[button])));

            var shell = ColorOf(model, model.MainBody);
            Assert.True(2 * glossy.G < shell.G);
            foreach (string pad in new[] { "LeftTouchpadClick", "RightTouchpadClick" })
                Assert.All(model.ButtonMap[pad], part => Assert.Equal(shell, ColorOf(model, part)));
            foreach (string button in new[] { "ButtonBack", "ButtonStart", "ButtonGuide", "ButtonQuickAccess" })
                Assert.Equal(shell, ColorOf(model, model.ButtonMap[button][0]));
        }

        /// <summary>A dark gap runs around each trackpad and each dull
        /// button, on the shell and close to the part. At most the wall of the
        /// opening shows between the two.</summary>
        [Theory]
        [InlineData("LeftTouchpadClick", 0.38)]
        [InlineData("RightTouchpadClick", 0.38)]
        [InlineData("ButtonBack", 0.25)]
        [InlineData("ButtonStart", 0.25)]
        [InlineData("ButtonGuide", 0.25)]
        [InlineData("ButtonQuickAccess", 0.25)]
        public void AGapRunsAroundEachDullPart(string button, double wide)
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var gaps = Gaps(model);
            var part = model.ButtonMap[button];
            var all = new Front(part.Append(gaps).Append(model.MainBody).ToArray());
            var shell = new Front(model.MainBody);

            var box = part[0].Bounds;
            double x = box.X + box.SizeX / 2, z = box.Z + box.SizeZ / 2, narrowest = double.MaxValue;
            for (int turn = 0; turn < 72; turn++)
            {
                double dx = Math.Cos(turn * Math.PI / 36), dz = Math.Sin(turn * Math.PI / 36);
                var way = Enumerable.Range(0, 1200).Select(k => 1 + 0.025 * k)
                    .Select(r => (R: r, See: all.At(x + r * dx, z + r * dz))).ToList();
                int first = way.FindIndex(w => w.See.Part == gaps);
                Assert.True(first > 0, $"no gap beside {button} at {turn * 5} degrees");
                int next = way.FindIndex(first, w => w.See.Part != gaps);
                int edge = way.FindLastIndex(first - 1, w => w.See.Part != model.MainBody);
                Assert.Contains(way[edge].See.Part, part);
                Assert.True(way[first].R - way[edge].R < 0.08, $"the shell shows between {button} and its gap at {turn * 5} degrees");
                Assert.Same(model.MainBody, way[next].See.Part);
                var last = way[next - 1];
                narrowest = Math.Min(narrowest, way[next].R - way[first].R);
                double height = last.See.Height - shell.At(x + last.R * dx, z + last.R * dz).Height;
                Assert.InRange(height, 0.04, 0.12);
            }
            Assert.InRange(narrowest, wide - 0.1, wide + 0.1);
        }

        /// <summary>Each stick stands in an open well. Beside its foot one
        /// sees the black dome, which is part of the stick, and then the dark
        /// wall of the well. A flat ring of shell closed it.</summary>
        [Theory]
        [InlineData("LeftThumbButton", -23.0)]
        [InlineData("RightThumbButton", 23.0)]
        public void EachStickStandsInAnOpenWell(string button, double x)
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var gaps = Gaps(model);
            var stick = Assert.Single(model.ButtonMap[button]);
            var well = new Front(model.MainBody, stick, gaps);
            for (int turn = 0; turn < 24; turn++)
            {
                double dx = Math.Cos(turn * Math.PI / 12), dz = Math.Sin(turn * Math.PI / 12);
                (Model3DGroup Part, double Height, Point Place) At(double r) => well.At(x + r * dx, -31.5 + r * dz);
                double foot = At(7.0).Height, low = At(9.0).Height;
                Assert.Same(stick, At(7.0).Part);
                Assert.Same(stick, At(9.0).Part);
                Assert.InRange(foot, 27.5, 28.2);
                Assert.InRange(low, 24.5, 26.0);
                Assert.Same(gaps, At(9.4).Part);
                Assert.Same(model.MainBody, At(9.7).Part);
            }
        }

        /// <summary>The black disc on each stick ends in a circle, where the
        /// rounding of the dull ring around it begins. The two met along a
        /// ragged line inside the rounding.</summary>
        [Theory]
        [InlineData("LeftThumbButton", -23.0)]
        [InlineData("RightThumbButton", 23.0)]
        public void TheDiscOnEachStickIsRound(string button, double x)
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var ring = x < 0 ? model.LeftThumbRing : model.RightThumbRing;
            var disc = Assert.Single(model.ButtonMap[button]);
            var stick = new Front(ring, disc);
            for (int turn = 0; turn < 90; turn++)
            {
                double dx = Math.Cos(turn * Math.PI / 45), dz = Math.Sin(turn * Math.PI / 45);
                Assert.Same(disc, stick.At(x + 6.2 * dx, -31.5 + 6.2 * dz).Part);
                Assert.Same(ring, stick.At(x + 6.32 * dx, -31.5 + 6.32 * dz).Part);
            }
        }

        /// <summary>The rubber ring on each stick is knurled, 80 scales to a
        /// turn, with a smooth lip beside the disc.</summary>
        [Theory]
        [InlineData(-23.0)]
        [InlineData(23.0)]
        public void TheRingOnEachStickIsKnurled(double x)
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var ring = x < 0 ? model.LeftThumbRing : model.RightThumbRing;
            var brush = Assert.IsType<ImageBrush>(Assert.IsType<DiffuseMaterial>(model.DefaultMaterials[ring]).Brush);
            var picture = new FormatConvertedBitmap((BitmapSource)brush.ImageSource, PixelFormats.Gray8, null, 0);
            var pixels = new byte[picture.PixelWidth * picture.PixelHeight];
            picture.CopyPixels(pixels, picture.PixelWidth, 0);
            var look = new Front(ring);

            // How often a circle on the ring goes from dark to light.
            int Scales(double r)
            {
                var light = Enumerable.Range(0, 1600).Select(k => k * Math.PI / 800)
                    .Select(t => look.At(x + r * Math.Cos(t), -31.5 + r * Math.Sin(t)).Place)
                    .Select(at => pixels[(int)(at.Y * picture.PixelHeight) * picture.PixelWidth + (int)(at.X * picture.PixelWidth)]).ToArray();
                int middle = (light.Min() + light.Max() + 1) / 2;
                return light.Where((l, k) => l < middle && light[(k + 1) % light.Length] >= middle).Count();
            }

            Assert.Equal(0, Scales(6.7));
            Assert.Contains(80, new[] { 7.7, 7.8, 7.9, 8.1, 8.2, 8.3 }.Select(Scales));
        }

        /// <summary>The small round light between View and Menu is black
        /// glass in the dull shell.</summary>
        [Fact]
        public void TheLightBetweenViewAndMenuIsBlack()
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            var gaps = Gaps(model);
            var look = new Front(model.MainBody, gaps);
            Assert.Same(gaps, look.At(0, -8.7).Part);
            for (int turn = 0; turn < 24; turn++)
            {
                double dx = Math.Cos(turn * Math.PI / 12), dz = Math.Sin(turn * Math.PI / 12);
                Assert.Same(gaps, look.At(0.65 * dx, -8.7 + 0.65 * dz).Part);
                Assert.Same(model.MainBody, look.At(0.85 * dx, -8.7 + 0.85 * dz).Part);
            }
        }

        [Fact]
        public void TheGapsBelongToNoButton()
        {
            using var model = ControllerModelBase.Create("SteamController2", null, false);
            BelongsToNobody(model, Gaps(model));
        }

        private static Model3DGroup Gaps(ControllerModelBase model)
            => Assert.Single(model.DefaultMaterials, kv => kv.Value is DiffuseMaterial { Brush: SolidColorBrush b } && b.Color == Gap).Key;

        private static void BelongsToNobody(ControllerModelBase model, Model3DGroup part)
        {
            Assert.Contains(part, model.model3DGroup.Children);
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(part));
            Assert.False(model.ClickMap.ContainsKey(part));
            Assert.False(model.QuadrantMap.ContainsKey(part));
        }

        /// <summary>A part's color, below its gloss if it has one.</summary>
        private static Color ColorOf(ControllerModelBase model, Model3DGroup part)
        {
            var material = model.DefaultMaterials[part];
            if (material is MaterialGroup layers) material = layers.Children[0];
            return ((SolidColorBrush)((DiffuseMaterial)material).Brush).Color;
        }

        /// <summary>Some parts seen from straight ahead: which one shows at a
        /// place, how far to the front it stands there, and its place in the
        /// part's picture if it has one.</summary>
        private sealed class Front
        {
            // The triangles by the square millimeters they touch.
            private readonly Dictionary<(int, int), List<(Model3DGroup Part, MeshGeometry3D Mesh, int A, int B, int C)>> _cells = new();

            public Front(params Model3DGroup[] parts)
            {
                foreach (var part in parts)
                    foreach (var mesh in part.Children.OfType<GeometryModel3D>().Select(g => (MeshGeometry3D)g.Geometry))
                    {
                        var at = mesh.Positions.ToArray();
                        var corner = mesh.TriangleIndices.ToArray();
                        for (int i = 0; i + 2 < corner.Length; i += 3)
                        {
                            Point3D a = at[corner[i]], b = at[corner[i + 1]], c = at[corner[i + 2]];
                            for (int x = Cell(Math.Min(a.X, Math.Min(b.X, c.X))); x <= Cell(Math.Max(a.X, Math.Max(b.X, c.X))); x++)
                                for (int z = Cell(Math.Min(a.Z, Math.Min(b.Z, c.Z))); z <= Cell(Math.Max(a.Z, Math.Max(b.Z, c.Z))); z++)
                                {
                                    if (!_cells.TryGetValue((x, z), out var here)) _cells[(x, z)] = here = new();
                                    here.Add((part, mesh, corner[i], corner[i + 1], corner[i + 2]));
                                }
                        }
                    }
            }

            private static int Cell(double at) => (int)Math.Floor(at);

            public (Model3DGroup Part, double Height, Point Place) At(double x, double z)
            {
                (Model3DGroup Part, double Height, Point Place) front = (null, double.NegativeInfinity, default);
                if (!_cells.TryGetValue((Cell(x), Cell(z)), out var here)) return front;
                foreach (var (part, mesh, i, j, k) in here)
                {
                    Point3D a = mesh.Positions[i], b = mesh.Positions[j], c = mesh.Positions[k];
                    double area = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
                    if (Math.Abs(area) < 1e-9) continue;
                    double u = ((b.X - x) * (c.Z - z) - (c.X - x) * (b.Z - z)) / area;
                    double v = ((c.X - x) * (a.Z - z) - (a.X - x) * (c.Z - z)) / area;
                    if (u < -1e-7 || v < -1e-7 || u + v > 1 + 1e-7) continue;
                    double w = 1 - u - v, height = -(u * a.Y + v * b.Y + w * c.Y);
                    if (height <= front.Height) continue;
                    var place = mesh.TextureCoordinates;
                    front = (part, height, place is not { Count: > 0 } ? default : new Point(
                        u * place[i].X + v * place[j].X + w * place[k].X, u * place[i].Y + v * place[j].Y + w * place[k].Y));
                }
                return front;
            }
        }
    }
}
