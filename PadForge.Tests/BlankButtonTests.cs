using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Some Xbox controllers have blank buttons. On this model a
    /// letter is a piece of its button's mesh, in front of a cap that is
    /// whole, and the family's picture holds the letter's shadow on that cap.
    /// A shell that leaves a letter out shows the cap alone and even, in 3D
    /// and in the flat pictures.</summary>
    [Collection("StagePictureStatics")]
    public class BlankButtonTests
    {
        private static readonly string[] Letters = { "letterA", "letterB", "letterX", "letterY" };
        private static readonly string[] Buttons = { "ButtonA", "ButtonB", "ButtonX", "ButtonY" };

        private static ShellDefinition Shell(string letters, string buttons = "#2080C0", byte[] layout = null, params string[] leftOut) => new()
        {
            Id = ShellCatalog.FilePrefix + "blank",
            Family = ShellCaps.Family,
            Name = "Blank",
            Colors = new[] { ("buttons", buttons), ("letters", letters) }.Where(c => c.Item2 != null)
                .ToDictionary(c => c.Item1, c => (Color)ColorConverter.ConvertFromString(c.Item2), StringComparer.OrdinalIgnoreCase),
            LeftOut = leftOut,
            LayoutBytes = layout,
        };

        private static byte[] Png(int width, int height, Func<int, int, uint> texel)
        {
            var texels = new uint[width * height];
            for (int i = 0; i < texels.Length; i++) texels[i] = texel(i % width, i / width);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, texels, width * 4)));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return buffer.ToArray();
        }

        private static uint[] Texels(BitmapSource picture)
        {
            var bgra = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            var texels = new uint[bgra.PixelWidth * bgra.PixelHeight];
            bgra.CopyPixels(texels, bgra.PixelWidth * 4, 0);
            return texels;
        }

        private static MeshGeometry3D Button(ControllerModelBase model, int button)
            => (MeshGeometry3D)ShellTests.Geometry(Assert.Single(model.ButtonMap[Buttons[button]])).First().Geometry;

        private static Vector2 Atlas(System.Windows.Point place) => new((float)place.X, (float)place.Y);

        /// <summary>The table of the caps is what the meshes say: the first
        /// triangles of each button are its cap, whose face lies around the
        /// middle the table names, and a place on the model leads to the
        /// texel the mesh has there.</summary>
        [Fact]
        public void TheTableOfTheCapsFitsTheMeshes() => ShellTests.RunSta(() =>
        {
            using var model = ControllerModelBase.Create(ShellCaps.Family, null, true);
            Rect3D frame = ShellAtlasMap.FrameOf(ShellCaps.Family);
            for (int b = 0; b < 4; b++)
            {
                var mesh = Button(model, b);
                Assert.True(mesh.TriangleIndices.Count > ShellCaps.Triangles * 3, Buttons[b] + " has a letter");
                Vector2 middle = ShellCaps.BlankIn(Shell(null, leftOut: Letters[b])).Single();
                int faces = 0;
                float farthest = 0;
                for (int t = 0; t < ShellCaps.Triangles; t++)
                {
                    int[] corners = Enumerable.Range(t * 3, 3).Select(i => mesh.TriangleIndices[i]).ToArray();
                    Point3D p = mesh.Positions[corners[0]];
                    var normal = Vector3D.CrossProduct(mesh.Positions[corners[1]] - p, mesh.Positions[corners[2]] - p);
                    if (Math.Abs(normal.Y) < 0.6 * normal.Length || corners.Average(c => mesh.Positions[c].Y) > -22.5) continue;
                    faces++;
                    foreach (int c in corners)
                    {
                        var at = mesh.Positions[c];
                        var place = new Vector2((float)((at.X - frame.X) / frame.SizeX), (float)((frame.Z + frame.SizeZ - at.Z) / frame.SizeZ));
                        Vector2 texel = Atlas(mesh.TextureCoordinates[c]);
                        Assert.InRange((ShellCaps.Below(ShellRegions.IndexOf(Letters[b]), place) - texel).Length() * 2048, 0, 1.5);
                        farthest = Math.Max(farthest, (texel - middle).Length());
                    }
                }
                Assert.InRange(faces, 300, ShellCaps.Triangles);
                // The outermost ring of triangles is the face's rounded edge.
                Assert.InRange(farthest * 2048, ShellCaps.Radius * 2048 - 1, ShellCaps.Radius * 2048 + 2);
            }
        });

        /// <summary>Only the letter that is left out goes, and its cap
        /// stays.</summary>
        [Fact]
        public void TheModelShowsTheCapAlone() => ShellTests.RunSta(() =>
        {
            using var with = ShellTests.Worn(Shell("#FFFFFF"), ShellCaps.Family);
            for (int gone = 0; gone < 4; gone++)
            {
                using var without = ShellTests.Worn(Shell("#FFFFFF", leftOut: Letters[gone]), ShellCaps.Family);
                for (int b = 0; b < 4; b++)
                {
                    var (all, left) = (Button(with, b).TriangleIndices, Button(without, b).TriangleIndices);
                    Assert.Equal(all.Take(b == gone ? ShellCaps.Triangles * 3 : all.Count), left);
                }
            }
            using var blank = ShellTests.Worn(Shell(null, leftOut: "letters"), ShellCaps.Family);
            Assert.All(Enumerable.Range(0, 4), b => Assert.Equal(ShellCaps.Triangles * 3, Button(blank, b).TriangleIndices.Count));
        });

        /// <summary>The letter's shadow goes with it, in a color of the
        /// shell's and in the family's own. What a layout picture paints on
        /// the cap stays.</summary>
        [Theory]
        [InlineData("#2080C0", 0xFF2080C0u)]
        [InlineData(null, 0xFF2C2C2Cu)]
        public void TheCapIsEven(string buttons, uint color) => ShellTests.RunSta(() =>
        {
            uint[] with = Texels(ShellComposer.Compose(Shell("#FFFFFF", buttons))), blank = Texels(ShellComposer.Compose(Shell(null, buttons, leftOut: "letters")));
            Vector2 first = ShellCaps.BlankIn(Shell(null, leftOut: Letters[0])).Single();
            uint[] painted = Texels(ShellComposer.Compose(Shell(null, buttons, leftOut: "letters",
                layout: Png(2048, 2048, (x, y) => new Vector2(x + 0.5f - first.X * 2048, y + 0.5f - first.Y * 2048).Length() < 10 ? 0xFFE0C010u : 0))));
            using var map = ShellAtlasMap.Use(ShellCaps.Family, ShellAtlas.Body);
            int shaded = 0;
            foreach (Vector2 middle in ShellCaps.BlankIn(Shell(null, leftOut: "letters")))
                for (int y = (int)(middle.Y * 2048) - 50; y < (int)(middle.Y * 2048) + 50; y++)
                    for (int x = Math.Max(0, (int)(middle.X * 2048) - 50); x < Math.Min(2048, (int)(middle.X * 2048) + 50); x++)
                    {
                        float far = new Vector2(x + 0.5f - middle.X * 2048, y + 0.5f - middle.Y * 2048).Length();
                        int i = y * 2048 + x;
                        if (far >= ShellCaps.Radius * 2048)
                        {
                            // The letters' own texels lie beside some caps.
                            if (map.Regions[i] is < ShellRegions.IndexOfLetterA or >= ShellRegions.IndexOfLetterA + 4) Assert.Equal(with[i], blank[i]);
                            continue;
                        }
                        Assert.Equal(color, blank[i]);
                        Assert.Equal(middle == first && far < 10 ? 0xFFE0C010u : color, painted[i]);
                        if (with[i] != color) shaded++;
                    }
            Assert.InRange(shaded, 4000, 4 * 5600);
        });

        /// <summary>A sign in a family's picture of the signs goes the same
        /// way as one that is a part of its own: it is clear there, and every
        /// other sign stays.</summary>
        [Theory]
        [InlineData("XboxSeries")]
        [InlineData("DualSense")]
        [InlineData("DualSenseEdge")]
        [InlineData("DS4")]
        [InlineData("DS3")]
        public void ASignInThePictureOfTheSignsCanBeLeftOut(string family) => ShellTests.RunSta(() =>
        {
            using var map = ShellAtlasMap.Use(family, ShellAtlas.Signs);
            byte[] regions = map.Regions.ToArray();
            // The DualShock 3's are printed into its body.
            var atlas = ShellAtlasMap.Of(family).Printed ? ShellAtlas.Body : ShellAtlas.Signs;
            uint[] Worn(string sign, string color, params string[] leftOut) => Texels(ShellComposer.Compose(new ShellDefinition
            {
                Id = ShellCatalog.FilePrefix + "sign", Family = family, Name = "Sign", LeftOut = leftOut,
                Colors = new[] { ("shell", "#6A2FB0"), ("back", "#6A2FB0"), (sign, color) }.Where(c => c.Item2 != null)
                    .ToDictionary(c => c.Item1, c => (Color)ColorConverter.ConvertFromString(c.Item2), StringComparer.OrdinalIgnoreCase),
            }, atlas));
            var signs = regions.Distinct().Where(r => r is >= ShellRegions.IndexOfSigns and <= ShellRegions.IndexOfArrows).ToArray();
            Assert.True(signs.Length > 1, family + " has signs");
            foreach (int sign in signs)
            {
                string name = ShellRegions.Names[sign];
                uint[] with = Worn(name, "#01FE02"), without = Worn(name, null, name);
                int gone = 0;
                for (int i = 0; i < with.Length; i++)
                {
                    bool same = regions[i] == sign || name == "signs" && regions[i] is ShellRegions.IndexOfBackSigns or ShellRegions.IndexOfArrows;
                    if (!same) Assert.Equal(with[i], without[i]);
                    else if (atlas == ShellAtlas.Signs) Assert.Equal(0u, without[i]);
                    else Assert.NotEqual(0x01FE02u, without[i] & 0xFFFFFF);
                    if (with[i] != without[i]) gone++;
                }
                Assert.True(gone > 500, $"{family} {name}: {gone}");
            }
        });

        /// <summary>The flat pictures show the cap where the letter was, with
        /// what the layout picture paints on the cap's own face.</summary>
        [Theory]
        [InlineData("XBOXSERIES")]
        [InlineData("XBOXONE")]
        public void TheFlatPictureShowsTheCapAlone(string folder) => ShellTests.RunSta(() =>
        {
            // The layout picture paints the caps' faces in stripes of the
            // model's height, and the texels of the letters in a color that
            // must not show.
            byte[] regions = null;
            int across = 0;
            using (var map = ShellAtlasMap.Use(ShellCaps.Family, ShellAtlas.Body)) (regions, across) = (map.Regions.ToArray(), map.Width);
            uint Paint(int x, int y)
            {
                int region = regions[y * across + x];
                return region is >= ShellRegions.IndexOfLetterA and < ShellRegions.IndexOfLetterA + 4 ? 0xFFFF00FFu
                    : region == ShellRegions.IndexOfButtons ? 0xFF40A060u : 0;
            }
            byte[] layout = Png(across, regions.Length / across, Paint);
            var user = ShellCatalog.UserShell;
            try
            {
                uint[] Picture(ShellDefinition shell, string id)
                {
                    shell.Id = ShellCatalog.FilePrefix + id;
                    ShellCatalog.UserShell = name => name == id ? shell : null;
                    string file = FlatArt.Of(folder).Names.Single(name => name.EndsWith("_base", StringComparison.OrdinalIgnoreCase));
                    return Texels(FlatPicture.Of(folder, file, ShellCaps.Family, shell.Id));
                }
                // Letters in the color of the caps are as good as none.
                uint[] plain = Picture(Shell("#2080C0"), "one"), blank = Picture(Shell(null, leftOut: "letters"), "two");
                Assert.Equal(plain, blank);
                uint[] letters = Picture(Shell("#FFFFFF"), "three");
                Assert.InRange(letters.Where((c, i) => c != plain[i]).Count(), 3000, 30000);
                // On painted caps the letters leave no trace either.
                uint[] painted = Picture(Shell(null, layout: layout, leftOut: "letters"), "four");
                uint cap = letters.Zip(painted).Where(p => p.First != p.Second).GroupBy(p => p.Second).OrderByDescending(g => g.Count()).First().Key;
                for (int i = 0; i < painted.Length; i++)
                    if (letters[i] == 0xFFFFFFFF && plain[i] != 0xFFFFFFFF) Assert.Equal(cap, painted[i]);
                Assert.DoesNotContain(painted, c => (c & 0xFF00FF) == 0xFF00FF && (c >> 8 & 255) < 60);
            }
            finally { ShellCatalog.UserShell = user; }
        });
    }
}
