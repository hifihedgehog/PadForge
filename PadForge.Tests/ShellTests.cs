using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using System.Xml.Serialization;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Common.Themes;
using PadForge.Models3D;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Controller shells: the shell file, the recipe that is put
    /// together over a family's atlas, the models that wear it, the shells
    /// inside PadForge and the user's own files. The list of the user's
    /// files is one for the program, so these run apart from the tests that
    /// draw stills with it.</summary>
    [Collection("StagePictureStatics")]
    public class ShellTests
    {
        internal static void RunSta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the run timed out");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        private static ShellDefinition Shell(string family, params (string Name, string Color)[] colors) => new()
        {
            Id = "file:test",
            Family = family,
            Name = "Test",
            Colors = colors.Where(c => c.Color != "none").ToDictionary(c => c.Name, c => Rgb(c.Color), StringComparer.OrdinalIgnoreCase),
            LeftOut = colors.Where(c => c.Color == "none").Select(c => c.Name).ToArray(),
        };

        private static byte[] Png(int width, int height, Func<int, int, uint> texel)
        {
            var texels = new uint[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) texels[y * width + x] = texel(x, y);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, texels, width * 4)));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return buffer.ToArray();
        }

        private static uint[] Texels(BitmapSource picture)
        {
            BitmapSource bgra = picture.Format == PixelFormats.Bgra32 || picture.Format == PixelFormats.Bgr32
                ? picture : new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            var texels = new uint[bgra.PixelWidth * bgra.PixelHeight];
            bgra.CopyPixels(texels, bgra.PixelWidth * 4, 0);
            return texels;
        }

        private static byte[] Zip(params (string Name, byte[] Data)[] entries)
        {
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, data) in entries)
                    using (var stream = archive.CreateEntry(name).Open()) stream.Write(data);
            return buffer.ToArray();
        }

        private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

        /// <summary>Writes a shell's file, whole or not at all, as the builder
        /// does.</summary>
        private static void Write(ShellDefinition shell, string path) => ThemeFile.WriteBytes(path, ShellFile.Serialize(shell));

        private static readonly string[] AtlasFamilies = { "XboxSeries", "DualSense", "DualSenseEdge", "DS4", "DS3", "SwitchPro", "Switch2Pro" };

        // ── the file ───────────────────────────────────────────────────

        [Fact]
        public void AFileWithColorsIsPlainText_AndComesBackAsItWas()
        {
            var shell = Shell("DualSense", ("shell", "#123456"), ("letterA", "#ABCDEF"), ("aLaterRegion", "#010203"));
            shell.Author = "A. Painter";
            shell.About = "Painted for a race.";
            shell.Gloss = 0.25;
            byte[] data = ShellFile.Serialize(shell);
            Assert.Equal((byte)'{', data[0]);
            var back = ShellFile.Parse(data);
            Assert.Equal(ShellFault.None, back.Fault);
            Assert.Equal(("DualSense", "Test", "A. Painter", "Painted for a race.", 0.25), (back.Family, back.Name, back.Author, back.About, back.Gloss));
            Assert.False(back.HasPictures);
            Assert.Equal(3, back.Colors.Count);
            foreach (var (name, color) in shell.Colors) Assert.Equal(color, back.Colors[name]);
            Assert.Equal(data, ShellFile.Serialize(back));
        }

        [Fact]
        public void AFileWithPicturesIsAPackage_AndBringsAllFour()
        {
            byte[] one = Png(4, 3, (x, y) => 0xFF102030u + (uint)x), two = Png(2, 2, (x, y) => 0x80FFFFFF);
            var shell = Shell("DS4", ("back", "#222222"));
            shell.Front = new ShellPicture { Bytes = one, Name = "a/face.png", On = new[] { "shell", "touchpad", "aLaterRegion" } };
            shell.Back = new ShellPicture { Bytes = two, Name = "face.png", On = new[] { "back" } };
            shell.LayoutBytes = one;
            shell.SignsBytes = two;
            byte[] data = ShellFile.Serialize(shell);
            Assert.Equal(new byte[] { 0x50, 0x4B, 3, 4 }, data.Take(4));
            var back = ShellFile.Parse(data);
            Assert.Equal(ShellFault.None, back.Fault);
            Assert.Equal(one, back.Front.Bytes);
            Assert.Equal(new[] { "shell", "touchpad", "aLaterRegion" }, back.Front.On);
            Assert.Equal(two, back.Back.Bytes);
            Assert.Equal(one, back.LayoutBytes);
            Assert.Equal(two, back.SignsBytes);
        }

        /// <summary>What a file may leave out, and how it may be written by
        /// hand.</summary>
        [Fact]
        public void AHandWrittenFileIsRead()
        {
            var shell = ShellFile.Parse(Json("""
                {
                  // a remark
                  "PadForgeShell": 1, "family": "xbox360", "name": "  Two\nlines  ", "gloss": 7,
                  "colors": { "Shell": "ffFFff", "back": null, },
                }
                """));
            Assert.Equal(ShellFault.None, shell.Fault);
            Assert.Equal("Xbox360", shell.Family);
            Assert.Equal("Two lines", shell.Name);
            Assert.Equal(1.0, shell.Gloss);
            Assert.Equal(Colors.White, Assert.Single(shell.Colors).Value);

            // A side as a string alone, and as an object without a place.
            byte[] picture = Png(1, 1, (_, _) => 0xFF000000);
            var sides = ShellFile.Parse(Zip(("folder/shell.json", Json("""{"padforgeShell":1,"family":"DS3","name":"x","front":"f.png","back":{"picture":"b.png"}}""")),
                ("folder/f.png", picture), ("folder/b.png", picture)));
            Assert.Equal(ShellFault.None, sides.Fault);
            Assert.Equal(new[] { "shell" }, sides.Front.On);
            Assert.Equal(new[] { "back" }, sides.Back.On);
        }

        public static TheoryData<string> NoShells() => new()
        {
            "", "not json", "[]", "{}", """{"family":"DS4","name":"x"}""", """{"padforgeShell":0,"family":"DS4"}""", """{"padforgeShell":"1","family":"DS4"}""",
            """{"padforgeShell":1,"name":"x"}""", """{"padforgeShell":1,"family":"DS4","colors":[]}""", """{"padforgeShell":1,"family":"DS4","colors":{"shell":"purple-ish"}}""",
            """{"padforgeShell":1,"family":"DS4","colors":{"shell":5}}""", """{"padforgeShell":1,"family":"DS4","gloss":"much"}""",
            // Plain text cannot bring pictures.
            """{"padforgeShell":1,"family":"DS4","front":{"picture":"front.png"}}""", """{"padforgeShell":1,"family":"DS4","layout":"layout.png"}""",
            """{"padforgeShell":1,"family":"DS4","signs":"signs.png"}""", """{"padforgeShell":1,"family":"DS4","front":{}}""", """{"padforgeShell":1,"family":"DS4","layout":3}""",
        };

        [Theory]
        [MemberData(nameof(NoShells))]
        public void WhatIsNoShellSaysSo(string text) => Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(Json(text)).Fault);

        [Fact]
        public void ABrokenPackageIsNoShell_AndALaterOneSaysSo()
        {
            byte[] manifest = Json("""{"padforgeShell":1,"family":"DS4","name":"x","front":{"picture":"front.png"}}""");
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(null).Fault);
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(new byte[] { 0x50, 0x4B, 3, 4, 9, 9, 9 }).Fault);
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(Zip(("other.json", manifest))).Fault);
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(Zip(("shell.json", manifest))).Fault);
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(Zip(("shell.json", new byte[ShellFile.MaxManifestBytes + 1]))).Fault);
            // A picture's bytes are counted as they unpack.
            Assert.Equal(ShellFault.NotAShell, ShellFile.Parse(Zip(("shell.json", manifest), ("front.png", new byte[ShellFile.MaxPictureBytes + 1]))).Fault);
            Assert.Equal(ShellFault.OtherVersion, ShellFile.Parse(Json("""{"padforgeShell":2,"family":"DS4","name":"x"}""")).Fault);
            var other = ShellFile.Parse(Json("""{"padforgeShell":1,"family":"DS9","name":"Later"}"""));
            Assert.Equal((ShellFault.OtherVersion, "Later"), (other.Fault, other.Name));
        }

        [Fact]
        public void AFileOnDiskIsReadAndWritten_WholeOrNotAtAll()
        {
            string folder = Path.Combine(Path.GetTempPath(), "PadForgeShell-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "Mine.pfshell");
                var gone = ShellFile.Read(path);
                Assert.Equal((ShellFault.Missing, "Mine"), (gone.Fault, gone.Name));
                Assert.Equal(ShellFault.Missing, ShellFile.Read("no\0path").Fault);
                Write(Shell("DS3", ("shell", "#112233")), path);
                Assert.Equal(new[] { path }, Directory.GetFiles(folder));
                Assert.Equal(Rgb("#112233"), ShellFile.Read(path).Colors["shell"]);
                // A file another program holds stays as it is.
                byte[] before = File.ReadAllBytes(path);
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Equal(ShellFault.Unreadable, ShellFile.Read(path).Fault);
                    Assert.ThrowsAny<Exception>(() => Write(Shell("DS4"), path));
                }
                Assert.Equal(before, File.ReadAllBytes(path));
                Assert.Equal(new[] { path }, Directory.GetFiles(folder));
                using (var large = File.Create(path)) large.SetLength(ShellFile.MaxFileBytes + 1);
                Assert.Equal(ShellFault.Unreadable, ShellFile.Read(path).Fault);
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        // ── the recipe ─────────────────────────────────────────────────

        /// <summary>The value a channel has to get: the color times the fine
        /// shading over 128, held to 255, a half up.</summary>
        private static int Shaded(double color, int detail) => (int)Math.Min(255, Math.Floor(Math.Min(255, color * detail / 128.0) + 0.5));

        private static (int R, int G, int B) Parts(uint texel) => ((int)(texel >> 16 & 255), (int)(texel >> 8 & 255), (int)(texel & 255));

        private static void Near((int R, int G, int B) wanted, uint made, int within, string where)
        {
            var (r, g, b) = Parts(made);
            Assert.True(Math.Abs(r - wanted.R) <= within && Math.Abs(g - wanted.G) <= within && Math.Abs(b - wanted.B) <= within,
                $"{where}: wanted {wanted}, made ({r}, {g}, {b})");
        }

        /// <summary>Every region with a color has it, shaded, on every texel,
        /// and every other texel is the family's own.</summary>
        [Fact]
        public void EveryRegionTakesItsColor_AndTheRestStays()
        {
            foreach (string family in AtlasFamilies)
                foreach (var atlas in new[] { ShellAtlas.Body, ShellAtlas.Signs, ShellAtlas.Clear, ShellAtlas.Sticks })
                {
                    using var map = ShellAtlasMap.Use(family, atlas);
                    if (atlas == ShellAtlas.Body) Assert.True(map != null, family + " has no map of its body");
                    // The signs printed into the DualShock 3's body are laid
                    // over it, and have a test of their own.
                    if (map == null || ShellAtlasMap.Of(family).Printed) continue;
                    var there = map.Regions.ToArray().Distinct().Where(r => r != 0).OrderBy(r => r).ToArray();
                    Assert.NotEmpty(there);
                    Assert.All(there, r => Assert.True(r < ShellRegions.Names.Length, $"{family} {atlas} has a region {r} that has no name"));

                    var shell = Shell(family);
                    shell.Colors = there.Where((_, i) => i % 2 == 0).ToDictionary(r => ShellRegions.Names[r],
                        r => Color.FromRgb((byte)(40 + 9 * r), (byte)(250 - 10 * r), (byte)(20 + r)), StringComparer.OrdinalIgnoreCase);
                    var made = ShellComposer.Compose(shell, atlas);
                    Assert.True(made.IsFrozen);
                    bool opaque = atlas is ShellAtlas.Body or ShellAtlas.Sticks;
                    Assert.Equal(opaque ? PixelFormats.Bgr32 : PixelFormats.Bgra32, made.Format);
                    var texels = Texels(made);
                    long wrong = 0;
                    for (int i = 0; i < texels.Length; i++)
                    {
                        uint wanted = map.Base.Pixels[i];
                        if (ShellRegions.ColorOf(shell, map.Regions[i]) is { } color)
                            wanted = wanted & 0xFF000000 | (uint)Shaded(color.R, map.Detail[i]) << 16 | (uint)Shaded(color.G, map.Detail[i]) << 8 | (uint)Shaded(color.B, map.Detail[i]);
                        if (opaque ? (texels[i] & 0xFFFFFF) != (wanted & 0xFFFFFF) : texels[i] != wanted) wrong++;
                    }
                    Assert.True(wrong == 0, $"{family} {atlas}: {wrong} texels are wrong");
                }
        }

        [Fact]
        public void ARegionWithoutAColorTakesAnotherWhereTheRealOneDoes()
        {
            Color? Of(string family, string region, params (string, string)[] colors) => ShellRegions.ColorOf(Shell(family, colors), ShellRegions.IndexOf(region));
            Assert.Equal(Rgb("#111111"), Of("DualSense", "letterX", ("letters", "#111111")));
            Assert.Equal(Rgb("#222222"), Of("DualSense", "letterX", ("letters", "#111111"), ("letterX", "#222222")));
            Assert.Equal(Rgb("#333333"), Of("DS3", "backsigns", ("signs", "#333333")));
            Assert.Equal(Rgb("#333333"), Of("DS4", "arrows", ("signs", "#333333")));
            Assert.Equal(Rgb("#444444"), Of("DualSense", "mute", ("small", "#444444")));
            Assert.Equal(Rgb("#555555"), Of("XboxSeries", "guide", ("shell", "#555555")));
            Assert.Null(Of("DualSense", "guide", ("shell", "#555555")));
            Assert.Equal(Rgb("#555555"), Of("DS4", "middle", ("shell", "#555555")));
            Assert.Null(Of("DualSense", "middle", ("shell", "#555555")));
            Assert.Null(Of("DS4", "lightstrip", ("shell", "#555555"), ("signs", "#333333")));
            Assert.Null(Of("DS4", "mark", ("signs", "#333333")));
            Assert.Null(ShellRegions.ColorOf(Shell("DS4", ("shell", "#555555")), 0));
            Assert.Equal(ShellRegions.Names.Length - 1, ShellRegions.Names.Skip(1).Distinct().Count());
            // The numbers in the maps.
            Assert.Equal(new[] { 1, 2, 3, 11, 14, 15, 18, 19, 20, 21, 22, 23 },
                new[] { "shell", "back", "middle", "guide", "signs", "letterA", "letterY", "mark", "backsigns", "arrows", "mute", "lightstrip" }.Select(ShellRegions.IndexOf));
        }

        /// <summary>A front picture lies where one sees it looking straight
        /// at the front, and a back picture runs the other way.</summary>
        [Fact]
        public void AFrontAndABackPictureLieAtTheirPlace()
        {
            foreach (string family in new[] { "XboxSeries", "DS4" })
            {
                using var map = ShellAtlasMap.Use(family, ShellAtlas.Body);
                // Red grows to the right and green downward.
                byte[] ramp = Png(256, 256, (x, y) => 0xFF000000 | (uint)x << 16 | (uint)y << 8 | 0x40);
                var shell = Shell(family);
                shell.Front = new ShellPicture { Bytes = ramp, On = new[] { "shell" } };
                shell.Back = new ShellPicture { Bytes = ramp, On = new[] { "back" } };
                var texels = Texels(ShellComposer.Compose(shell));
                var places = map.Places.As<Vector2>();
                int looked = 0;
                double left = 1, right = 0;
                for (int i = 0; i < texels.Length; i += 37)
                {
                    int region = map.Regions[i];
                    if (region is not (1 or 2)) continue;
                    double across = region == 1 ? places[i].X : 1 - places[i].X;
                    var wanted = ((int)Math.Round(Math.Clamp(across * 256 - 0.5, 0, 255)), (int)Math.Round(Math.Clamp(places[i].Y * 256 - 0.5, 0, 255)), 0x40);
                    Near(wanted, texels[i], 1, $"{family} region {region} texel {i}");
                    left = Math.Min(left, places[i].X);
                    right = Math.Max(right, places[i].X);
                    looked++;
                }
                Assert.True(looked > 10000);
                // The places cover the frame from edge to edge.
                Assert.InRange(left, -0.01, 0.05);
                Assert.InRange(right, 0.95, 1.01);
            }
        }

        [Fact]
        public void APictureWithClearGroundLeavesTheColorBelow_AndTheLayoutLiesOnTop()
        {
            using var map = ShellAtlasMap.Use("DualSense", ShellAtlas.Body);
            var shell = Shell("DualSense", ("shell", "#204060"));
            // Half clear white over the shell's color, then the fine shading.
            shell.Front = new ShellPicture { Bytes = Png(8, 8, (_, _) => 0x80FFFFFF), On = new[] { "shell" } };
            // A layout with one opaque and one clear half.
            shell.LayoutBytes = Png(map.Width, map.Height, (x, _) => x < map.Width / 2 ? 0xFF0A141E : 0x00FF00FF);
            var texels = Texels(ShellComposer.Compose(shell));
            const double a = 0x80 / 255.0;
            int below = 0;
            for (int i = 0; i < texels.Length; i += 61)
            {
                int region = map.Regions[i];
                if (region != 0 && i % map.Width < map.Width / 2) Near((10, 20, 30), texels[i], 0, "the layout");
                else if (region == 1)
                {
                    Near((Shaded(255 * a + 0x20 * (1 - a), map.Detail[i]), Shaded(255 * a + 0x40 * (1 - a), map.Detail[i]), Shaded(255 * a + 0x60 * (1 - a), map.Detail[i])), texels[i], 1, "the picture");
                    below++;
                }
                else Assert.Equal(map.Base.Pixels[i] & 0xFFFFFF, texels[i] & 0xFFFFFF);
            }
            Assert.True(below > 1000);
        }

        /// <summary>Four texels are mixed by how much of each there is, so
        /// the color of a clear one does not show at a picture's
        /// edge.</summary>
        [Fact]
        public void AClearTexelBringsNoColorIn()
        {
            var shell = Shell("XboxSeries", ("shell", "#808080"));
            shell.Front = new ShellPicture { Bytes = Png(2, 1, (x, _) => x == 0 ? 0xFFFFFFFF : 0x00000000), On = new[] { "shell" } };
            using var map = ShellAtlasMap.Use("XboxSeries", ShellAtlas.Body);
            var texels = Texels(ShellComposer.Compose(shell));
            for (int i = 0; i < texels.Length; i += 53)
                if (map.Regions[i] == 1) Assert.True((int)(texels[i] >> 16 & 255) >= Shaded(0x80, map.Detail[i]) - 1, "a clear texel darkened the shell");
        }

        [Fact]
        public void SignsKeepTheirAlpha_AndAShellMayBringItsOwn()
        {
            using var map = ShellAtlasMap.Use("DualSense", ShellAtlas.Signs);
            var shell = Shell("DualSense", ("signs", "#FF0000"));
            shell.SignsBytes = Png(map.Width, map.Height, (x, y) => (uint)(x + y) % 251 << 24 | 0x00102030);
            var texels = Texels(ShellComposer.Compose(shell, ShellAtlas.Signs));
            for (int i = 0; i < texels.Length; i += 41)
            {
                uint alpha = (uint)(i % map.Width + i / map.Width) % 251;
                Assert.Equal(alpha, texels[i] >> 24);
                if (map.Regions[i] == ShellRegions.IndexOfSigns) Near((Shaded(255, map.Detail[i]), 0, 0), texels[i], 0, "a colored sign");
                else if (alpha != 0 && ShellRegions.ColorOf(shell, map.Regions[i]) == null) Near((0x10, 0x20, 0x30), texels[i], 0, "a sign of the shell's own");
            }
            // A picture that is none makes the shell unusable, and nothing throws.
            shell.SignsBytes = new byte[] { 1, 2, 3 };
            Assert.Null(ShellComposer.Compose(shell, ShellAtlas.Signs));
        }

        /// <summary>The DualShock 3 has some signs in the body atlas. They
        /// stay on a colored body, and take a color of their own.</summary>
        [Fact]
        public void SignsPrintedIntoTheBodyLieOverIt()
        {
            using var body = ShellAtlasMap.Use("DS3", ShellAtlas.Body);
            using var signs = ShellAtlasMap.Use("DS3", ShellAtlas.Signs);
            Assert.Equal((body.Width, body.Height), (signs.Width, signs.Height));
            Assert.Null(ShellComposer.Compose(Shell("DS3"), ShellAtlas.Signs));
            var plain = Texels(ShellComposer.Compose(Shell("DS3", ("shell", "#C00000"), ("back", "#C00000"))));
            var green = Texels(ShellComposer.Compose(Shell("DS3", ("shell", "#C00000"), ("back", "#C00000"), ("signs", "#00FF00"))));
            int solid = 0, colored = 0;
            for (int i = 0; i < plain.Length; i++)
            {
                uint sign = signs.Base.Pixels[i];
                if (sign >> 24 != 255) continue;
                solid++;
                Near(Parts(sign), plain[i], 0, "a printed sign without a color");
                if (signs.Regions[i] is not (ShellRegions.IndexOfSigns or ShellRegions.IndexOfBackSigns)) continue;
                Near((0, Shaded(255, signs.Detail[i]), 0), green[i], 0, "a printed sign with one");
                colored++;
            }
            Assert.True(solid > 500 && colored > 500, $"{solid} solid, {colored} colored");
        }

        [Fact]
        public void WhatCannotBePutTogetherIsNull()
        {
            Assert.Null(ShellComposer.Compose(null));
            Assert.Null(ShellComposer.Compose(new ShellDefinition { Family = "DS4", Fault = ShellFault.Missing }));
            Assert.Null(ShellComposer.Compose(Shell("Xbox360")));
            Assert.Null(ShellComposer.Compose(Shell("NoSuchFamily")));
            Assert.Null(ShellComposer.ComposeHalves(Shell("DS4")));
            var broken = Shell("DS4");
            broken.Front = new ShellPicture { Bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2 }, On = new[] { "shell" } };
            Assert.Null(ShellComposer.Compose(broken));
        }

        [Fact]
        public void TheTemplateOutlinesEveryPart()
        {
            foreach (string family in AtlasFamilies)
            {
                using var map = ShellAtlasMap.Use(family, ShellAtlas.Body);
                var texels = Texels(ShellComposer.Template(family));
                for (int i = 0; i < texels.Length; i += 101) Assert.Equal(map.Regions[i] != 0, texels[i] >> 24 == 255);
            }
            Assert.Null(ShellComposer.Template("SteamDeck"));
        }

        // ── the room it takes ──────────────────────────────────────────

        /// <summary>A front, a back and a layout picture on a body, and the
        /// body itself. No other atlas takes more.</summary>
        private const long RoomOfAShell = 4L * 4 * ShellComposer.PictureSide * ShellComposer.PictureSide;

        /// <summary>Waits until nothing that an earlier test began has a block
        /// any more.</summary>
        internal static bool NoBlockIsLeft() => SpinWait.SpinUntil(() =>
        {
            PixelStore.Forget();
            return PixelBlock.All == 0;
        }, 10_000);

        /// <summary>What a shell is put together from stands in blocks that go
        /// back at once. Many shells in a row take no more room than what is
        /// kept for the next one, and a few that are being made at that
        /// moment.</summary>
        [Fact]
        public void ManyShellsInARowTakeNoMoreRoom()
        {
            Assert.True(NoBlockIsLeft(), $"{PixelBlock.All >> 20} MB before");
            const int Hands = 3;
            var shells = ShellCatalog.For("XboxSeries").Where(s => s.LayoutBytes != null).ToList();
            Assert.True(shells.Count > 12, shells.Count + " shells with a layout");
            long most = 0;
            Parallel.ForEach(shells, new ParallelOptions { MaxDegreeOfParallelism = Hands }, shell =>
            {
                foreach (var atlas in new[] { ShellAtlas.Body, ShellAtlas.Signs })
                {
                    Assert.NotNull(ShellComposer.Compose(shell, atlas));
                    lock (shells) most = Math.Max(most, PixelBlock.All);
                }
            });
            Assert.True(most <= ShellComposer.Most + Hands * RoomOfAShell, $"{most >> 20} MB");
            Assert.InRange(PixelBlock.All, 1, ShellComposer.Most);
            Assert.True(NoBlockIsLeft(), $"{PixelBlock.All >> 20} MB after");
        }

        /// <summary>The list beside the 3D view, drawn as the program draws
        /// it: the maps of its controller stay from one picture to the next,
        /// and the one shell it is at comes on top.</summary>
        [Fact]
        public void TheListBesideThe3DViewTakesNoMoreRoom() => RunSta(() =>
        {
            Assert.True(NoBlockIsLeft(), $"{PixelBlock.All >> 20} MB before");
            var choices = ColorwayChoices.For("XboxSeries").Where(c => ShellCatalog.IsShell("XboxSeries", c.Id)).Take(12).ToList();
            long most = 0;
            bool done = false;
            var watch = new Thread(() =>
            {
                for (; !Volatile.Read(ref done); Thread.Sleep(1)) most = Math.Max(most, PixelBlock.All);
            }) { IsBackground = true };
            watch.Start();
            try
            {
                ColorwayPictures.Forget();
                ColorwayPictures.Fill("XboxSeries", choices, () => 0, Dispatcher.CurrentDispatcher, CancellationToken.None);
                Until(() =>
                {
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    return choices.All(c => c.Picture != null);
                }, "the pictures did not come");
            }
            finally
            {
                Volatile.Write(ref done, true);
                watch.Join();
                ColorwayPictures.Forget();
            }
            Assert.InRange(most, 1, ShellComposer.Most + RoomOfAShell);
            Assert.True(NoBlockIsLeft(), $"{PixelBlock.All >> 20} MB after");
        });

        /// <summary>All the maps of a family wait for its next shell. One that
        /// did not fit would be read again for each.</summary>
        [Fact]
        public void TheMapsOfEveryFamilyAreKept()
        {
            foreach (string family in AtlasFamilies)
            {
                Assert.True(NoBlockIsLeft(), $"{PixelBlock.All >> 20} MB before {family}");
                var shell = Shell(family, ("shell", "#204060"));
                shell.Front = new ShellPicture { Bytes = Png(8, 8, (_, _) => 0xFF808080), On = new[] { "shell" } };
                foreach (var atlas in Enum.GetValues<ShellAtlas>()) ShellComposer.Compose(shell, atlas);
                long kept = PixelBlock.All, all = 0;
                foreach (var atlas in Enum.GetValues<ShellAtlas>())
                {
                    using var map = ShellAtlasMap.Use(family, atlas);
                    all += map?.Size ?? 0;
                }
                Assert.Equal((family, all), (family, kept));
                Assert.InRange(all, 1, ShellComposer.Most);
            }
        }

        /// <summary>A model keeps its textures for as long as it is shown:
        /// they are copies, and the blocks they were made in go
        /// back.</summary>
        [Fact]
        public void APictureStaysWhenItsBlockGoes()
        {
            BitmapSource picture;
            using (var block = new PixelBlock(64 * 64))
            {
                block.Pixels.Fill(0xFF204060);
                picture = block.Picture(64, 64, PixelFormats.Bgra32);
                block.Pixels.Fill(0xFFFFFFFF);
                Assert.All(Texels(picture), texel => Assert.Equal(0xFF204060, texel));
            }
            Assert.True(picture.IsFrozen);
            Assert.All(Texels(picture), texel => Assert.Equal(0xFF204060, texel));
        }

        /// <summary>The frame of a front and a back picture is the body's
        /// box, in the model's own coordinates.</summary>
        [Fact]
        public void TheFrameIsTheBodysBox()
        {
            foreach (string family in ShellRegions.Families)
            {
                var frame = ShellAtlasMap.FrameOf(family);
                Assert.False(frame.IsEmpty, family);
                Assert.True(frame.SizeX > frame.SizeY && frame.SizeX > 100, family);
            }
            var both = ShellAtlasMap.FrameOf("DS4");
            Assert.True(both.SizeY > ControllerModelBase.MeshesOf("DS4.JetBlack", "MainBody").Bounds.SizeY);
            Assert.True(ShellAtlasMap.FrameOf("none").IsEmpty);
        }

        // ── the models ─────────────────────────────────────────────────

        private static T WithUserShell<T>(ShellDefinition shell, Func<T> body)
        {
            var before = ShellCatalog.UserShell;
            ShellCatalog.UserShell = id => id == "test" ? shell : null;
            try { return body(); }
            finally { ShellCatalog.UserShell = before; }
        }

        internal static ControllerModelBase Worn(ShellDefinition shell, string family)
            => WithUserShell(shell, () => ControllerModelBase.Create(family, "file:test", true));

        internal static IEnumerable<GeometryModel3D> Geometry(Model3DGroup group)
        {
            foreach (var child in group.Children)
                if (child is GeometryModel3D geometry) yield return geometry;
                else if (child is Model3DGroup inner)
                    foreach (var below in Geometry(inner)) yield return below;
        }

        private static Color? PlainColor(Material material)
        {
            if (material is MaterialGroup layers) material = layers.Children[0];
            return material is DiffuseMaterial { Brush: SolidColorBrush brush } ? brush.Color : null;
        }

        private static Color[] PlainColors(ControllerModelBase model)
            => Geometry(model.model3DGroup).Select(g => PlainColor(g.Material)).Where(c => c != null).Select(c => c.Value).ToArray();

        private static BitmapSource PictureOf(Material material)
        {
            if (material is MaterialGroup layers) material = layers.Children[0];
            return (material as DiffuseMaterial)?.Brush is ImageBrush { ImageSource: BitmapSource picture } ? picture : null;
        }

        private static BitmapSource BodyPicture(ControllerModelBase model) => PictureOf(model.DefaultMaterials[model.MainBody]);

        /// <summary>The colors of a model that one sees straight from the
        /// front or from behind, one for each millimeter that it covers. A
        /// triangle that looks away shows its back material. For a model whose
        /// pictures have one row.</summary>
        private static List<Color> Seen(ControllerModelBase model, bool fromBehind)
        {
            const int wide = 400, high = 300;
            var nearest = new double[wide * high];
            Array.Fill(nearest, double.MaxValue);
            var seen = new Color?[nearest.Length];
            var pictures = new Dictionary<BitmapSource, uint[]>();
            foreach (var geometry in Geometry(model.model3DGroup))
            {
                // What one sees through hides nothing.
                if (PlainColor(geometry.Material) is { A: < 255 }) continue;
                var mesh = (MeshGeometry3D)geometry.Geometry;
                var positions = mesh.Positions.ToArray();
                if (!geometry.Transform.Value.IsIdentity) geometry.Transform.Value.Transform(positions);
                var layout = mesh.TextureCoordinates?.ToArray();
                var indices = mesh.TriangleIndices.ToArray();
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    Point3D a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                    double twice = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
                    if (twice == 0) continue;
                    // The rear of the model is at the greater Y, and a
                    // triangle looks there when its corners go clockwise here.
                    bool away = twice < 0 != fromBehind;
                    for (int z = (int)Math.Ceiling(Math.Min(a.Z, Math.Min(b.Z, c.Z))); z <= Math.Max(a.Z, Math.Max(b.Z, c.Z)); z++)
                        for (int x = (int)Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X))); x <= Math.Max(a.X, Math.Max(b.X, c.X)); x++)
                        {
                            double second = ((x - a.X) * (c.Z - a.Z) - (c.X - a.X) * (z - a.Z)) / twice, third = ((b.X - a.X) * (z - a.Z) - (x - a.X) * (b.Z - a.Z)) / twice;
                            if (second < 0 || third < 0 || second + third > 1) continue;
                            double depth = (1 - second - third) * a.Y + second * b.Y + third * c.Y;
                            int at = (z + high / 2) * wide + x + wide / 2;
                            if ((fromBehind ? -depth : depth) is var far && far >= nearest[at]) continue;
                            nearest[at] = far;
                            var material = away ? geometry.BackMaterial : geometry.Material;
                            if (layout is { Length: > 0 } && PictureOf(material) is { } picture)
                            {
                                if (!pictures.TryGetValue(picture, out var row)) row = pictures[picture] = Texels(picture);
                                var (red, green, blue) = Parts(row[Math.Min(row.Length - 1, (int)(layout[indices[i]].X * row.Length))]);
                                seen[at] = Color.FromRgb((byte)red, (byte)green, (byte)blue);
                            }
                            else seen[at] = PlainColor(material);
                        }
                }
            }
            return seen.Where(color => color != null).Select(color => color.Value).ToList();
        }

        [Fact]
        public void EveryFamilyWearsAShell_WithTheSamePartsAsBefore() => RunSta(() =>
        {
            foreach (string family in ShellRegions.Families)
            {
                var shell = Shell(family, ("shell", "#6A2FB0"), ("back", "#101820"), ("signs", "#01FE02"), ("letters", "#03FD04"), ("mark", "#05FC06"));
                string key = family == "Xbox360" ? "XBOX360" : family;
                using var plain = ControllerModelBase.Create(key, null, true);
                using var worn = Worn(shell, key);
                using var twin = Worn(shell, key);
                Assert.Equal(plain.GetType(), worn.GetType());
                Assert.Equal(Geometry(plain.model3DGroup).Count(), Geometry(worn.model3DGroup).Count());
                Assert.Equal(plain.RiderDecals.Count, worn.RiderDecals.Count);
                Assert.Equal(plain.DefaultMaterials.Count, worn.DefaultMaterials.Count);
                Assert.Equal(plain.ButtonMap.Keys, worn.ButtonMap.Keys);
                Assert.All(Geometry(worn.model3DGroup), g => Assert.NotNull(g.Material));

                var picture = BodyPicture(worn);
                Assert.True(picture != null, family + " did not take the shell");
                Assert.True(picture.IsFrozen);
                Assert.NotSame(BodyPicture(plain), picture);
                // Put together once for both.
                Assert.Same(picture, BodyPicture(twin));
                // No body is taken for see-through.
                Assert.Equal(PixelFormats.Bgr32, picture.Format);
            }
        });

        /// <summary>A sign that is a part of its own keeps its place in its
        /// button and takes the color for signs, letters or the mark. A
        /// clear cap stays clear.</summary>
        [Fact]
        public void SignsThatArePartsStay_AndTakeTheirColor() => RunSta(() =>
        {
            foreach (string family in new[] { "Xbox360", "SteamController", "SteamController2", "SteamDeck" })
            {
                using var worn = Worn(Shell(family, ("bumpers", "#111213"), ("triggers", "#141516"), ("buttons", "#171819"), ("signs", "#01FE02"), ("letterA", "#03FD04"), ("mark", "#05FC06")), family);
                using var plain = ControllerModelBase.Create(family, null, true);
                var colors = PlainColors(worn);
                foreach (string there in new[] { "#111213", "#141516", "#171819", "#01FE02", "#03FD04" }) Assert.Contains(Rgb(there), colors);
                Assert.All(worn.RiderDecals, rider => Assert.Equal(Rgb("#01FE02"), PlainColor(rider.Material)));
                Assert.Equal(PlainColors(plain).Where(c => c.A < 255).Select(c => c.A).OrderBy(a => a), PlainColors(worn).Where(c => c.A < 255).Select(c => c.A).OrderBy(a => a));

                // A shell that colors the bumpers alone leaves every sign.
                using var part = Worn(Shell(family, ("bumpers", "#111213"), ("triggers", "#111213")), family);
                Assert.Equal(plain.RiderDecals.Select(r => PlainColor(r.Material)), part.RiderDecals.Select(r => PlainColor(r.Material)));
            }
        });

        /// <summary>The guide button of the Xbox 360 controller shines in
        /// blue on some special editions: its X and the lit quarter of the
        /// ring take a color each, and stay green without one.</summary>
        [Fact]
        public void TheXAndTheLightOfTheXbox360GuideButtonTakeAColor() => RunSta(() =>
        {
            Assert.Equal(ShellRegions.IndexOf("mark"), ControllerModelBase.RegionOfPart("Xbox360", "SpecialLED"));
            Assert.Equal(ShellRegions.IndexOf("lightstrip"), ControllerModelBase.RegionOfPart("Xbox360", "SpecialRingLit"));
            using var blue = Worn(Shell("Xbox360", ("shell", "#5C6866"), ("mark", "#01FE02"), ("lightstrip", "#03FD04")), "Xbox360");
            using var other = Worn(Shell("Xbox360", ("shell", "#5C6866")), "Xbox360");
            var colors = PlainColors(blue);
            Assert.Equal((1, 1), (colors.Count(c => c == Rgb("#01FE02")), colors.Count(c => c == Rgb("#03FD04"))));
            Assert.DoesNotContain(Rgb("#6FA02C"), colors);
            Assert.DoesNotContain(Rgb("#35D050"), colors);
            Assert.Contains(Rgb("#6FA02C"), PlainColors(other));
            Assert.Contains(Rgb("#35D050"), PlainColors(other));
        });

        public static TheoryData<string, string, string, int> SignsBesideAnAtlas() => new()
        {
            { "DualSenseEdge", "Decal-Back", "backsigns", 1 },
            { "DS3", "SonyLogo", "signs", 2 }, { "DS3", "SpecialIcon", "mark", 1 },
            { "DS3", "B1-Symbol", "letterA", 1 }, { "DS3", "B2-Symbol", "letterB", 1 }, { "DS3", "B3-Symbol", "letterX", 1 }, { "DS3", "B4-Symbol", "letterY", 1 },
            // Nintendo has A on the right, B below, X on top and Y on the left.
            { "SwitchPro", "Logo", "mark", 1 }, { "SwitchPro", "BackPrint", "backsigns", 1 }, { "SwitchPro", "B1-Symbol", "letterB", 1 }, { "SwitchPro", "B2-Symbol", "letterA", 1 }, { "SwitchPro", "B3-Symbol", "letterY", 1 }, { "SwitchPro", "B4-Symbol", "letterX", 1 }, { "SwitchPro", "DPadUp-Symbol", "arrows", 4 },
            { "Switch2Pro", "Logo", "mark", 1 }, { "Switch2Pro", "B1-Symbol", "letterB", 1 }, { "Switch2Pro", "B2-Symbol", "letterA", 1 }, { "Switch2Pro", "B3-Symbol", "letterY", 1 }, { "Switch2Pro", "B4-Symbol", "letterX", 1 }, { "Switch2Pro", "DPadUp-Symbol", "arrows", 4 },
        };

        /// <summary>A family with an atlas has signs that are parts with a
        /// color of their own. Each takes the color of its region and
        /// nothing else does, and without one it stays as it is.</summary>
        [Theory]
        [MemberData(nameof(SignsBesideAnAtlas))]
        public void ASignBesideAnAtlasTakesItsColor(string family, string part, string region, int parts) => RunSta(() =>
        {
            Assert.Equal(ShellRegions.IndexOf(region), ControllerModelBase.RegionOfPart(family, part));
            using var worn = Worn(Shell(family, ("shell", "#6A2FB0"), (region, "#01FE02")), family);
            using var other = Worn(Shell(family, ("shell", "#6A2FB0")), family);
            using var plain = ControllerModelBase.Create(family, null, true);
            Assert.Equal(parts, PlainColors(worn).Count(c => c == Rgb("#01FE02")));
            Assert.Equal(PlainColors(plain), PlainColors(other));
        });

        /// <summary>A special edition has its own print where the plain
        /// controller has the maker's logo. "none" in the place of a color
        /// takes the sign off the model, and nothing else.</summary>
        [Theory]
        [MemberData(nameof(SignsBesideAnAtlas))]
        public void ASignBesideAnAtlasCanBeLeftOut(string family, string part, string region, int parts) => RunSta(() =>
        {
            _ = part;
            using var without = Worn(Shell(family, ("shell", "#6A2FB0"), (region, "none")), family);
            using var with = Worn(Shell(family, ("shell", "#6A2FB0"), (region, "#01FE02")), family);
            var left = Geometry(with.model3DGroup).Where(g => PlainColor(g.Material) != Rgb("#01FE02")).Select(g => g.Geometry.Bounds).ToArray();
            Assert.Equal(parts, Geometry(with.model3DGroup).Count() - left.Length);
            Assert.Equal(left, Geometry(without.model3DGroup).Select(g => g.Geometry.Bounds));
        });

        /// <summary>The signs of the families without an atlas are parts in
        /// their buttons, and they go the same way.</summary>
        [Fact]
        public void SignsInTheirButtonsCanBeLeftOut() => RunSta(() =>
        {
            foreach (string family in new[] { "Xbox360", "SteamController", "SteamController2", "SteamDeck" })
            {
                using var without = Worn(Shell(family, ("signs", "none"), ("letters", "none"), ("mark", "none")), family);
                using var with = Worn(Shell(family, ("signs", "#01FE02"), ("letters", "#01FE02"), ("mark", "#01FE02")), family);
                var left = Geometry(with.model3DGroup).Where(g => PlainColor(g.Material) is not { } color || (color.R, color.G, color.B) != (1, 0xFE, 2)).Select(g => g.Geometry.Bounds).ToArray();
                Assert.True(left.Length < Geometry(with.model3DGroup).Count(), family + " has signs");
                Assert.Equal(left, Geometry(without.model3DGroup).Select(g => g.Geometry.Bounds));
            }
        });

        /// <summary>"none" stands for a printed sign alone. A part of the
        /// controller that says it makes the file no shell, and so does any
        /// other word.</summary>
        [Fact]
        public void OnlyASignCanBeLeftOut()
        {
            static ShellDefinition Of(string colors)
                => ShellFile.Parse(Encoding.UTF8.GetBytes("{\"padforgeShell\":1,\"family\":\"SwitchPro\",\"name\":\"x\",\"colors\":{" + colors + "}}"));
            foreach (string name in ShellRegions.ColorNames)
            {
                var read = Of($"\"{name}\":\"none\"");
                bool sign = name.StartsWith("letter", StringComparison.Ordinal) || name is "signs" or "mark" or "backsigns" or "arrows";
                Assert.Equal(sign ? ShellFault.None : ShellFault.NotAShell, read.Fault);
                if (sign) Assert.Equal(new[] { name }, read.LeftOut);
            }
            Assert.Equal(ShellFault.NotAShell, Of("\"mark\":\"nothing\"").Fault);

            // The marks on the back and the arrows follow the name for all
            // signs, and a color of their own comes before it.
            var shared = Of("\"signs\":\"none\",\"arrows\":\"#01FE02\"");
            Assert.True(ShellRegions.LeavesOut(shared, ShellRegions.IndexOf("signs")));
            Assert.True(ShellRegions.LeavesOut(shared, ShellRegions.IndexOf("backsigns")));
            Assert.False(ShellRegions.LeavesOut(shared, ShellRegions.IndexOf("arrows")));
            Assert.False(ShellRegions.LeavesOut(shared, ShellRegions.IndexOf("mark")));
            Assert.Null(ShellRegions.ColorOf(shared, ShellRegions.IndexOf("signs")));
            Assert.Equal(shared.LeftOut, ShellFile.Parse(ShellFile.Serialize(shared)).LeftOut);
        }

        private static readonly string[] PartFamilies = { "Xbox360", "SteamController", "SteamController2", "SteamDeck" };

        /// <summary>The two halves of a shell without an atlas: the front's
        /// triangles read the left half and the back's the right one, on
        /// every part the shell is made of. From inside each shows the color
        /// of the other.</summary>
        [Fact]
        public void AShellWithoutAnAtlasHasTwoHalves() => RunSta(() =>
        {
            foreach (string family in PartFamilies)
            {
                var colors = Shell(family, ("shell", "#C81010"), ("back", "#1010C8"));
                using var worn = Worn(colors, family);
                Assert.Equal(new[] { 0xC81010u, 0x1010C8u }, Texels(BodyPicture(worn)).Select(t => t & 0xFFFFFF));
                var picture = worn.DefaultMaterials[worn.MainBody];
                var laid = Geometry(worn.model3DGroup).Where(g => ReferenceEquals(g.Material, picture)).ToArray();
                Assert.Equal(family is "Xbox360" ? 3 : family is "SteamController" ? 2 : 1, laid.Length);
                foreach (var geometry in laid)
                {
                    var mesh = (MeshGeometry3D)geometry.Geometry;
                    Assert.True(mesh.IsFrozen);
                    Assert.Equal(new[] { 0x1010C8u, 0xC81010u }, Texels(PictureOf(geometry.BackMaterial)).Select(t => t & 0xFFFFFF));
                    var layout = mesh.TextureCoordinates.ToArray();
                    var indices = mesh.TriangleIndices.ToArray();
                    Assert.Equal(mesh.Positions.Count, layout.Length);
                    int ofFront = 0, ofBack = 0;
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        // In the middle of its half's one texel.
                        double u = layout[indices[i]].X;
                        if (layout[indices[i + 1]].X != u || layout[indices[i + 2]].X != u) continue;
                        if (u == 0.25) ofFront++;
                        else if (u == 0.75) ofBack++;
                    }
                    Assert.Equal(indices.Length / 3, ofFront + ofBack);
                }

                // A second model of the same shell takes the same meshes.
                using var twin = Worn(colors, family);
                Assert.Equal(laid.Select(g => g.Geometry), Geometry(twin.model3DGroup).Where(g => ReferenceEquals(g.Material, picture)).Select(g => g.Geometry));

                // A picture on both sides, each as one looks at it.
                byte[] ramp = Png(64, 64, (x, _) => 0xFF000000 | (uint)(x * 4) << 16);
                var shell = Shell(family);
                shell.Front = new ShellPicture { Bytes = ramp, On = new[] { "shell" } };
                shell.Back = new ShellPicture { Bytes = ramp, On = new[] { "back" } };
                var halves = ShellComposer.ComposeHalves(shell);
                var texels = Texels(halves);
                int half = halves.PixelWidth / 2;
                Assert.Equal(Parts(texels[half / 4]), Parts(texels[half + half / 4]));
                Assert.True(Parts(texels[half / 4]).R < Parts(texels[3 * half / 4]).R);
                var frame = ShellAtlasMap.FrameOf(family);
                Assert.InRange(halves.PixelHeight, half * frame.SizeZ / frame.SizeX - 0.51, half * frame.SizeZ / frame.SizeX + 0.51);
            }
            // The colors the bodies have by themselves are the models' own.
            foreach (string family in PartFamilies)
            {
                using var plain = ControllerModelBase.Create(family, null, true);
                Assert.Equal(PlainColor(plain.DefaultMaterials[plain.MainBody]), ShellAtlasMap.Of(family).Own);
            }
        });

        /// <summary>From the front one sees the color of the front and from
        /// behind that of the back, also through the gaps around the battery's
        /// cover, the bumpers and the triggers. A touchpad's color does not
        /// show from behind.</summary>
        [Fact]
        public void EachSideShowsItsOwnColor() => RunSta(() =>
        {
            foreach (string family in PartFamilies)
            {
                using var worn = Worn(Shell(family, ("shell", "#C81010"), ("back", "#1010C8"), ("touchpad", "#01FE02")), family);
                var ahead = Seen(worn, fromBehind: false);
                var behind = Seen(worn, fromBehind: true);
                string seen = $"{family}: ";
                double Share(List<Color> all, string color)
                {
                    int count = all.Count(c => c == Rgb(color));
                    seen += $"{color} {count} of {all.Count}, ";
                    return (double)count / all.Count;
                }
                double front = Share(ahead, "#C81010"), back = Share(behind, "#1010C8"), pads = Share(ahead, "#01FE02");
                double frontBehind = Share(behind, "#C81010"), backAhead = Share(ahead, "#1010C8"), padsBehind = Share(behind, "#01FE02");
                Assert.True(front > 0.3 && back > 0.85, seen);
                Assert.Equal(family != "Xbox360", pads > 0.05);
                Assert.True(backAhead < 0.005 && frontBehind < 0.001 && padsBehind < 0.0005, seen);
            }
        });

        /// <summary>What keeps a painted touchpad dark from behind is a sheet
        /// in the color that the part had. No control has it, so nothing
        /// lights it up, and a shell without the color has none.</summary>
        [Theory]
        [InlineData("SteamController")]
        [InlineData("SteamController2")]
        [InlineData("SteamDeck")]
        public void ASheetLiesBehindAPaintedTouchpad(string family) => RunSta(() =>
        {
            using var plain = ControllerModelBase.Create(family, null, true);
            using var bare = Worn(Shell(family, ("shell", "#C81010")), family);
            using var worn = Worn(Shell(family, ("touchpad", "#01FE02")), family);
            Assert.Equal(Geometry(plain.model3DGroup).Count(), Geometry(bare.model3DGroup).Count());
            var painted = Geometry(worn.model3DGroup).Where(g => PlainColor(g.Material) == Rgb("#01FE02")).ToArray();
            Assert.NotEmpty(painted);
            var groups = worn.model3DGroup.Children.OfType<Model3DGroup>().ToArray();
            Assert.Equal(plain.model3DGroup.Children.Count + 1, groups.Length);
            Assert.False(worn.DefaultMaterials.ContainsKey(groups[^1]));
            Assert.False(worn.ClickMap.ContainsKey(groups[^1]));
            Assert.DoesNotContain(worn.ButtonMap.Values, parts => parts.Contains(groups[^1]));
            var sheets = Geometry(groups[^1]).ToArray();
            Assert.Equal(painted.Length, sheets.Length);
            var before = Geometry(plain.model3DGroup).ToDictionary(g => g.Geometry, g => PlainColor(g.Material));
            for (int i = 0; i < sheets.Length; i++)
            {
                Assert.Equal(before[painted[i].Geometry], PlainColor(sheets[i].Material));
                Assert.Same(sheets[i].Material, sheets[i].BackMaterial);
                Assert.True(sheets[i].Geometry.IsFrozen);
                Rect3D part = painted[i].Geometry.Bounds, sheet = sheets[i].Geometry.Bounds;
                Assert.True(sheet.Y + sheet.SizeY > part.Y + part.SizeY, "the sheet does not reach behind its part");
                Assert.True(sheet.X >= part.X && sheet.X + sheet.SizeX <= part.X + part.SizeX);
            }
        });

        /// <summary>The halves meet in the seam. Across smooth ground they
        /// meet only on a body whose halves run into each other, in one line
        /// without teeth, and neither has patches of the other's color. The
        /// wall of a screw's hole goes with the back it is in, also where it
        /// looks a little to the front, and the top side of the Steam Deck
        /// with its vents goes with the front.</summary>
        [Fact]
        public void TheHalvesMeetInTheSeam() => RunSta(() =>
        {
            // The line across smooth ground in millimeters, and the patches
            // of less than 20 square millimeters beside it, together.
            foreach (var (family, part, longest, largest) in new[]
            {
                ("Xbox360", "MainBody", 0, 0), ("Xbox360", "MotorLeft", 0, 0), ("Xbox360", "MotorRight", 0, 0),
                ("SteamController", "MainBody", 0, 0), ("SteamController2", "MainBody", 560, 1), ("SteamDeck", "MainBody", 0, 0),
            })
            {
                var mesh = (MeshGeometry3D)ControllerModelBase.MeshesOf(ShellAtlasMap.Of(family).Folder, part).Children.OfType<GeometryModel3D>().Single().Geometry;
                var positions = mesh.Positions.ToArray();
                var normals = mesh.Normals.ToArray();
                var indices = mesh.TriangleIndices.ToArray();
                bool[] back = ControllerModelBase.SidesOf(ref positions, ref normals, ref indices);
                Assert.Equal(indices.Length, 3 * back.Length);
                Assert.Equal(positions.Length, normals.Length);
                // Twice the size of each triangle, in the direction it looks.
                var looks = back.Select((_, t) => Vector3D.CrossProduct(positions[indices[3 * t + 1]] - positions[indices[3 * t]], positions[indices[3 * t + 2]] - positions[indices[3 * t]])).ToArray();

                // A patch: triangles of one half that meet at an edge without
                // a crease.
                var patch = Enumerable.Range(0, back.Length).ToArray();
                int Patch(int t)
                {
                    while (patch[t] != t) t = patch[t] = patch[patch[t]];
                    return t;
                }
                var line = new List<(int One, int Other)>();
                double length = 0;
                var edges = new Dictionary<(Point3D, Point3D), int>();
                for (int i = 0; i < indices.Length; i++)
                {
                    int t = i / 3;
                    Point3D from = positions[indices[i]], to = positions[indices[i % 3 == 2 ? i - 2 : i + 1]];
                    // Two neighbors go along their edge in opposite directions.
                    if (!edges.Remove((to, from), out int other)) edges[(from, to)] = t;
                    else if (Vector3D.DotProduct(looks[t], looks[other]) <= 0.7072 * looks[t].Length * looks[other].Length) continue;
                    else if (back[t] == back[other]) patch[Patch(t)] = Patch(other);
                    else
                    {
                        line.Add((t, other));
                        length += (from - to).Length;
                    }
                }
                var size = new double[back.Length];
                for (int t = 0; t < back.Length; t++) size[Patch(t)] += looks[t].Length / 2;
                double stray = line.SelectMany(edge => new[] { Patch(edge.One), Patch(edge.Other) }).Distinct().Select(one => size[one]).Where(one => one < 20).Sum();
                Assert.Equal(longest > 0, line.Count > 0);
                Assert.True(length <= longest && stray <= largest, $"{family} {part}: a line of {length:f1} mm, and patches of {stray:f1} square millimeters");

                int[] Inside(double left, double right, double ahead, double behind, double below, double above) => Enumerable.Range(0, back.Length).Where(t => Enumerable.Range(3 * t, 3)
                    .Select(i => positions[indices[i]]).All(p => Math.Abs(p.X) > left && Math.Abs(p.X) < right && p.Y > ahead && p.Y < behind && p.Z > below && p.Z < above)).ToArray();
                // The screws' holes, on both sides of the middle.
                foreach (var hole in (part, family) switch
                {
                    ("MainBody", "Xbox360") => new[] { Inside(51, 57.5, 2.5, 8, -11, -5) },
                    ("MainBody", "SteamController") => new[] { Inside(63.2, 67.8, 2.3, 22.9, -3.2, 1.6), Inside(65.7, 70.7, -1.6, 31.8, -44.8, -39.6) },
                    _ => Array.Empty<int[]>(),
                })
                {
                    var wall = hole.Where(t => Math.Abs(looks[t].Y) < 0.35 * looks[t].Length).ToArray();
                    Assert.Contains(wall, t => looks[t].Y < 0);
                    Assert.All(wall, t => Assert.True(back[t]));
                }
                if (family != "SteamDeck") continue;
                var top = Inside(-1, 90, 0, 13.4, 40, 60).Where(t => looks[t].Z > 0.9 * looks[t].Length).ToArray();
                Assert.True(top.Length > 250, $"{top.Length} triangles");
                Assert.All(top, t => Assert.False(back[t]));
            }
        });

        /// <summary>A picture that names another region lies on the parts of
        /// that region, over the region's color or the part's own. Clear
        /// caps and the housings under the bumpers take none.</summary>
        [Fact]
        public void APictureLiesOnThePartsItNames() => RunSta(() =>
        {
            byte[] ramp = Png(64, 64, (x, _) => x < 32 ? 0xFF00FF00 : 0x00000000);
            var shell = Shell("Xbox360", ("shell", "#101010"), ("dpad", "#D6D8DA"), ("back", "#202122"));
            shell.Front = new ShellPicture { Bytes = ramp, On = new[] { "shell", "dpad", "middle", "buttons", "aLaterRegion" } };
            shell.Back = new ShellPicture { Bytes = ramp, On = new[] { "back" } };
            using var worn = Worn(shell, "Xbox360");
            using var plain = ControllerModelBase.Create("XBOX360", null, true);
            BitmapSource On(Model3DGroup group) => PictureOf(worn.DefaultMaterials[group]);
            var dpad = On(worn.ButtonMap["DPadUp"][0]);
            Assert.NotNull(dpad);
            Assert.Same(dpad, On(worn.ButtonMap["DPadLeft"][0]));
            var texels = Texels(dpad);
            int half = dpad.PixelWidth / 2;
            Near((0, 255, 0), texels[half / 4], 0, "under the picture");
            Near((0xD6, 0xD8, 0xDA), texels[3 * half / 4], 0, "beside it");
            // The lower edge has no color in this shell and keeps its own.
            var lower = worn.model3DGroup.Children.OfType<Model3DGroup>().Select(On).Where(p => p != null && p != dpad && p != BodyPicture(worn)).Distinct().ToArray();
            Assert.Contains(lower, p => Parts(Texels(p)[3 * p.PixelWidth / 8]) == (0x6E, 0x73, 0x71));
            Assert.Equal(PlainColors(plain).Count(c => c.A < 255), PlainColors(worn).Count(c => c.A < 255));
            Assert.Equal(2, PlainColors(worn).Count(c => c == Rgb("#202122")));
        });

        /// <summary>The polished field of the first Steam Controller stays
        /// black until the shell says what lies on the front.</summary>
        [Fact]
        public void TheGlossyFieldStaysBlackUntilTheFrontIsPainted() => RunSta(() =>
        {
            using var plain = ControllerModelBase.Create("SteamController", null, true);
            var black = PlainColor(ControllerModelOf(plain, "SteamController", ShellAtlasMap.GlossyField));
            Assert.NotNull(black);
            using var signs = Worn(Shell("SteamController", ("signs", "#01FE02"), ("back", "#332211")), "SteamController");
            Assert.Equal(black, PlainColor(ControllerModelOf(signs, "SteamController", ShellAtlasMap.GlossyField)));
            using var front = Worn(Shell("SteamController", ("shell", "#C81010")), "SteamController");
            Assert.Same(front.DefaultMaterials[front.MainBody], ControllerModelOf(front, "SteamController", ShellAtlasMap.GlossyField));

            // The wings of the rear take the back's picture.
            var pictured = Shell("SteamController", ("back", "#332211"));
            pictured.Back = new ShellPicture { Bytes = Png(8, 8, (_, _) => 0xFF00FF00), On = new[] { "back" } };
            using var rear = Worn(pictured, "SteamController");
            Assert.IsType<ImageBrush>(((DiffuseMaterial)ControllerModelOf(rear, "SteamController", "LeftGrip")).Brush);
        });

        /// <summary>The material of a part, told by where its mesh
        /// lies.</summary>
        private static Material ControllerModelOf(ControllerModelBase model, string family, string part)
        {
            var bounds = ControllerModelBase.MeshesOf(ShellAtlasMap.Of(family).Folder, part).Bounds;
            return Geometry(model.model3DGroup).Single(g => g.Geometry.Bounds == bounds).Material;
        }

        [Fact]
        public void GlossLiesOverTheShell_AndNoGlossAddsNothing() => RunSta(() =>
        {
            foreach (string family in new[] { "DS4", "Xbox360" })
            {
                using var matte = Worn(Shell(family, ("shell", "#222222")), family);
                Assert.IsType<DiffuseMaterial>(matte.DefaultMaterials[matte.MainBody]);
                var shell = Shell(family, ("shell", "#222222"));
                shell.Gloss = 1;
                using var shiny = Worn(shell, family);
                var layers = Assert.IsType<MaterialGroup>(shiny.DefaultMaterials[shiny.MainBody]);
                Assert.True(layers.IsFrozen);
                Assert.Equal(0.6, ((SpecularMaterial)layers.Children[1]).Brush.Opacity, 3);
            }
        });

        /// <summary>The front cover of the Edge and the rings around its
        /// sticks have a gloss of their own. When the shell shines too the
        /// stronger of the two stands alone.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(0.5)]
        [InlineData(1)]
        public void TheGlossyPartsOfTheEdgeHaveOneGloss_TheStronger(double gloss) => RunSta(() =>
        {
            static (double Strength, double Power) Gloss(Material material)
            {
                var layers = Assert.IsType<MaterialGroup>(material).Children;
                Assert.Equal(2, layers.Count);
                Assert.IsType<DiffuseMaterial>(layers[0]);
                var sheen = Assert.IsType<SpecularMaterial>(layers[1]);
                return (sheen.Brush.Opacity, sheen.SpecularPower);
            }

            var shell = Shell("DualSenseEdge", ("shell", "#a02020"), ("middle", "#204060"));
            shell.Gloss = gloss;
            using var plain = ControllerModelBase.Create("DualSenseEdge", null, true);
            using var worn = Worn(shell, "DualSenseEdge");
            var given = gloss > 0 ? Gloss(worn.DefaultMaterials[worn.MainBody]) : default;
            foreach (string part in new[] { "FrontCover", "StickHousingL", "StickHousingR" })
            {
                var own = Gloss(ControllerModelOf(plain, "DualSenseEdge", part));
                Assert.Equal((0.70, 90.0), own);
                Assert.Equal(given.Strength > own.Strength ? given : own, Gloss(ControllerModelOf(worn, "DualSenseEdge", part)));
            }
            Assert.Same(BodyPicture(worn), PictureOf(ControllerModelOf(worn, "DualSenseEdge", "FrontCover")));
        });

        /// <summary>A shell that is gone, broken, for another controller or
        /// has a broken picture leaves the family's first look, and an id of
        /// the model's own is never a shell.</summary>
        [Fact]
        public void AShellThatCannotBeWornLeavesTheFirstLook() => RunSta(() =>
        {
            var broken = Shell("DualSense");
            broken.Front = new ShellPicture { Bytes = new byte[] { 1 }, On = new[] { "shell" } };
            foreach (var shell in new[] { null, new ShellDefinition { Family = "DualSense", Fault = ShellFault.Missing }, Shell("DS4", ("shell", "#ff0000")), broken })
            {
                using var plain = ControllerModelBase.Create("DualSense", null, true);
                using var worn = Worn(shell, "DualSense");
                Assert.Same(BodyPicture(plain), BodyPicture(worn));
            }
            Assert.Equal("White", WithUserShell(broken, () => ControllerStill.FinishFor("DualSense", "file:gone")));
            Assert.Equal("file:test", WithUserShell(Shell("DualSense"), () => ControllerStill.FinishFor("DualSense", "file:test")));
            Assert.Null(ShellLook.For("XboxSeries", "Robot"));
            Assert.True(ShellLook.IsReady("XboxSeries", "Robot"));
            Assert.Null(ShellLook.For("XboxSeries", null));
        });

        [Fact]
        public void ALookIsMadeOnItsOwnThread_AndKeptForTheDefinition()
        {
            var shell = Shell("DS4", ("shell", "#335577"));
            WithUserShell(shell, () =>
            {
                Assert.False(ShellLook.IsReady("DS4", "file:test"));
                var look = ShellLook.Prepare("DS4", "file:test").GetAwaiter().GetResult();
                Assert.Same(shell, look.Shell);
                Assert.True(ShellLook.IsReady("DS4", "file:test"));
                Assert.Same(look, ShellLook.For("DS4", "file:test"));
                Assert.True(look.For("Body").IsFrozen);
                Assert.Null(look.For("Shell"));
                // The same id with another definition is another look.
                ShellCatalog.UserShell = _ => Shell("DS4", ("shell", "#775533"));
                Assert.False(ShellLook.IsReady("DS4", "file:test"));
                return 0;
            });
        }

        /// <summary>The list of the user's files keeps every definition it
        /// read. The look of one goes with the last model that wears
        /// it.</summary>
        [Fact]
        public void ALookLastsAsLongAsAModelWearsIt() => RunSta(() =>
        {
            WithUserShell(Shell("DS4", ("shell", "#335577")), () =>
            {
                Worn();
                Collect();
                Assert.False(ShellLook.IsReady("DS4", "file:test"));

                var model = ControllerModelBase.Create("DS4", "file:test", extraControls: true);
                Collect();
                Assert.True(ShellLook.IsReady("DS4", "file:test"));
                Assert.Same(model.WornLook, ShellLook.For("DS4", "file:test"));
                GC.KeepAlive(model);
                return 0;
            });

            [MethodImpl(MethodImplOptions.NoInlining)]
            static void Worn()
            {
                Assert.NotNull(ControllerModelBase.Create("DS4", "file:test", extraControls: true).WornLook);
                Assert.True(ShellLook.IsReady("DS4", "file:test"));
            }
        });

        /// <summary>The model a still of a shell was drawn from holds the
        /// shell's pictures. It lasts as long as a card shows it, and the
        /// still stands. A model in a finish of its own is kept.</summary>
        [Fact]
        public void TheModelOfAShellsStillGoesWithTheLastCard() => RunSta(() =>
        {
            try
            {
                StagePictures.ForgetStills();
                WithUserShell(Shell("DS4", ("shell", "#335577")), () =>
                {
                    var shown = StagePictures.MakeStill("DS4", "file:test");
                    Collect();
                    Assert.True(shown.WearsShell);
                    Assert.Same(shown, StagePictures.LiveModelFor("DS4", "file:test"));
                    Assert.False(StagePictures.IsModelLetGo("DS4", "file:test"));
                    // The model on the controller's page wears the same look.
                    Assert.True(ShellLook.IsReady("DS4", "file:test"));
                    // While a card shows it nothing is drawn again.
                    Assert.Null(StagePictures.MakeStill("DS4", "file:test"));
                    GC.KeepAlive(shown);
                    return 0;
                });
                WithUserShell(Shell("DS4", ("shell", "#335577")), () =>
                {
                    StagePictures.ForgetStills();
                    // What failed before the still was made does not count.
                    Fail();
                    Fail();
                    Shown();
                    Collect();
                    Assert.True(StagePictures.TryGetStill("DS4", "file:test", out var still, out var gray));
                    Assert.NotNull(still);
                    Assert.NotNull(gray);
                    Assert.True(StagePictures.IsModelLetGo("DS4", "file:test"));
                    Assert.Null(StagePictures.LiveModelFor("DS4", "file:test"));
                    Assert.False(ShellLook.IsReady("DS4", "file:test"));

                    // One that cannot be drawn again, in three tries, leaves
                    // the still.
                    for (int tries = 1; tries <= 3; tries++)
                    {
                        Assert.True(StagePictures.IsModelLetGo("DS4", "file:test"), "try " + tries + " is not asked for");
                        Fail();
                        Assert.True(StagePictures.TryGetStill("DS4", "file:test", out var kept, out _));
                        Assert.Same(still, kept);
                    }
                    Assert.False(StagePictures.IsModelLetGo("DS4", "file:test"));
                    return 0;
                });

                StagePictures.MakeStill("DS4", "JetBlack");
                Collect();
                Assert.NotNull(StagePictures.LiveModelFor("DS4", "JetBlack"));
                Assert.False(StagePictures.IsModelLetGo("DS4", "JetBlack"));
            }
            finally { StagePictures.ForgetStills(); }

            [MethodImpl(MethodImplOptions.NoInlining)]
            static void Shown() => Assert.NotNull(StagePictures.MakeStill("DS4", "file:test"));

            static void Fail()
            {
                var draw = StagePictures.DrawStill;
                StagePictures.DrawStill = (_, _) => throw new InvalidOperationException("no room");
                try { Assert.Null(StagePictures.MakeStill("DS4", "file:test")); }
                finally { StagePictures.DrawStill = draw; }
            }
        });

        /// <summary>Lets go of all that nothing holds. A picture is let go by
        /// its finalizer, and the second run takes what it held.</summary>
        private static void Collect()
        {
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        // ── the shells inside PadForge ─────────────────────────────────

        /// <summary>A resource is found by its exact name alone, and the
        /// Xbox 360 controller's model spells its family
        /// differently.</summary>
        [Fact]
        public void AShellInsideIsFoundByEitherSpelling()
        {
            Assert.Equal("Xbox360.Pink.pfshell", ShellCatalog.FileOf("XBOX360", "Pink"));
            Assert.Equal("Xbox360.Pink.pfshell", ShellCatalog.FileOf("Xbox360", "Pink"));
            foreach (var listing in ShellCatalog.List("XBOX360"))
            {
                Assert.Same(ShellCatalog.Usable("Xbox360", listing.Id), ShellCatalog.Usable("XBOX360", listing.Id));
                Assert.NotNull(ShellCatalog.Usable("XBOX360", listing.Id));
            }
            var pad = new PadViewModel(0);
            pad.SetModelAppearance("Xbox360", "Pink");
            Assert.Equal("Pink", pad.GetModelAppearance("XBOX360"));
            pad.SetModelAppearance("XBOX360", "Red");
            Assert.Equal(("XBOX360=Red", "Red"), (pad.Model3DAppearances, pad.GetModelAppearance("Xbox360")));
            pad.SetModelAppearance("Xbox360", null);
            Assert.Equal(string.Empty, pad.Model3DAppearances);
        }

        [Fact]
        public void TheListKeepsItsOrder_AndMarksTheEditions()
        {
            var list = ShellCatalog.ReadList(Json("""{"DS4":[{"id":"B","name":"Beta"},{"id":"A","name":"Alpha","edition":true}],"DS3":[]}"""));
            Assert.Equal(new[] { new ShellCatalog.Listing("B", "Beta"), new ShellCatalog.Listing("A", "Alpha", true) }, list["ds4"]);
            Assert.Empty(list["DS3"]);
            Assert.Empty(ShellCatalog.ReadList(null));
        }

        /// <summary>Every shell in the list is there, is read, belongs to its
        /// family and has a name of its own, no id is one of the model's own
        /// looks, and nothing lies in the program that the list does not
        /// name.</summary>
        [Fact]
        public void EveryShellInsideIsWhole()
        {
            var resources = typeof(ShellCatalog).Assembly.GetManifestResourceNames()
                .Where(n => n.StartsWith("PadForge.Shells.", StringComparison.Ordinal) && n.EndsWith(".pfshell", StringComparison.Ordinal)).ToHashSet();
            foreach (string family in ShellRegions.Families)
            {
                var listed = ShellCatalog.List(family);
                Assert.Equal(listed.Count, listed.Select(l => l.Id).Distinct().Count());
                Assert.Equal(listed.Count, listed.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                foreach (var listing in listed)
                {
                    var shell = ShellCatalog.Usable(family, listing.Id);
                    Assert.True(shell != null, family + " " + listing.Id);
                    Assert.Equal((listing.Id, listing.Name, family), (shell.Id, shell.Name, shell.Family));
                    Assert.False(ControllerModelBase.HasOwnAppearance(family, listing.Id), listing.Id + " is a look of the model's own");
                    Assert.All(shell.Colors.Keys, name => Assert.NotNull(ShellRegions.ColorName(name)));
                    Assert.All((shell.Front?.On ?? Array.Empty<string>()).Concat(shell.Back?.On ?? Array.Empty<string>()), name => Assert.True(ShellRegions.IndexOf(name) > 0));
                    Assert.True(resources.Remove("PadForge.Shells." + family + "." + listing.Id + ".pfshell"));
                    Assert.Same(shell, ShellCatalog.Find(family, listing.Id));
                }
                var (ids, names) = ControllerModelBase.Appearances(family);
                Assert.Equal(ids?.Length, names?.Length);
                if (listed.Count == 0) continue;
                Assert.Equal(listed.Select(l => l.Id), ids.TakeLast(listed.Count));
                Assert.Equal(ControllerModelBase.FirstAppearance(family).Id, ids[0]);
            }
            Assert.Empty(resources);
        }

        // ── the user's own files ───────────────────────────────────────

        private static void Until(Func<bool> done, string otherwise)
        {
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (!done())
            {
                Assert.True(DateTime.UtcNow < limit, otherwise);
                Thread.Sleep(20);
            }
        }

        /// <summary>Runs a test of listed files in a folder of its own, and
        /// puts the list back.</summary>
        private static void InAFolder(Action<string> body)
        {
            string folder = Path.Combine(Path.GetTempPath(), "PadForgeShells-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var before = UserShells.SaveRegistry();
            try { body(folder); }
            finally
            {
                UserShells.LoadRegistry(before);
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        [Fact]
        public void AListedFileIsFound_WatchedAndTakenOff()
        {
            string folder = Path.Combine(Path.GetTempPath(), "PadForgeShells-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var before = UserShells.SaveRegistry();
            int changes = 0, edits = 0;
            void Changed(object s, EventArgs e) => Interlocked.Increment(ref changes);
            void Edited(object s, EventArgs e) => edits++;
            try
            {
                UserShells.LoadRegistry(null);
                ShellCatalog.Changed += Changed;
                UserShells.ListEdited += Edited;
                string path = Path.Combine(folder, "One, two & 100%.pfshell");
                Assert.Null(UserShells.Register(path, out var fault));
                Assert.Equal(ShellFault.Missing, fault);
                Assert.Equal((0, 0), (changes, edits));

                Write(Shell("DS4", ("shell", "#010203")), path);
                var shell = UserShells.Register(path, out fault);
                Assert.Equal((ShellFault.None, "file:" + path, 1, 1), (fault, shell.Id, changes, edits));
                Assert.Same(shell, ShellCatalog.Usable("DS4", shell.Id));
                Assert.Null(ShellCatalog.Usable("DS3", shell.Id));
                Assert.Same(shell, Assert.Single(UserShells.For("DS4")));
                Assert.Empty(UserShells.For("XboxSeries"));
                Assert.Null(UserShells.Find("file:other"));

                // A comma and a percent sign in the name do not break a
                // slot's list of appearances.
                var pad = new PadViewModel(0);
                pad.SetModelAppearance("DS4", shell.Id);
                pad.SetModelAppearance("XboxSeries", "Robot");
                Assert.Equal((shell.Id, "Robot"), (pad.GetModelAppearance("DS4"), pad.GetModelAppearance("XboxSeries")));
                Assert.Equal("XboxSeries=Robot", PadViewModel.WithoutUserShells(pad.Model3DAppearances));

                // An edit on disk shows by itself.
                Write(Shell("DS4", ("shell", "#0A0B0C")), path);
                Until(() => ShellCatalog.Usable("DS4", shell.Id)?.Colors["shell"] == Rgb("#0A0B0C"), "the edit did not show");
                Assert.True(Volatile.Read(ref changes) >= 2);
                Assert.Equal(1, edits);

                // The settings keep the list, with the name and the family
                // of a file that is gone.
                var saved = UserShells.SaveRegistry();
                Assert.Equal(new UserShells.Entry("Test", "DS4", path), Assert.Single(saved));
                UserShells.LoadRegistry(null);
                File.Delete(path);
                UserShells.LoadRegistry(saved);
                var gone = Assert.Single(UserShells.For("DS4"));
                Assert.Equal((ShellFault.Missing, "Test", "DS4"), (gone.Fault, gone.Name, gone.Family));
                Assert.Null(ShellCatalog.Usable("DS4", gone.Id));

                UserShells.Unregister(gone.Id);
                Assert.Empty(UserShells.Files);
                Assert.Equal(2, edits);
            }
            finally
            {
                ShellCatalog.Changed -= Changed;
                UserShells.ListEdited -= Edited;
                UserShells.LoadRegistry(before);
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>A folder that is not there when the file is first asked
        /// for, as on a drive that is out, and one that goes later: the shell
        /// shows when it is back.</summary>
        [Fact]
        public void AListedFileThatIsAwayShowsWhenItIsBack()
        {
            string root = Path.Combine(Path.GetTempPath(), "PadForgeShells-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "a", "b"), path = Path.Combine(folder, "away.pfshell"), id = "file:" + path;
            Directory.CreateDirectory(root);
            var before = UserShells.SaveRegistry();
            try
            {
                UserShells.LoadRegistry(new[] { new UserShells.Entry("Away", "DS4", path) });
                Assert.Equal(ShellFault.Missing, Assert.Single(UserShells.Files).Fault);
                Back("#010203");
                // The whole way to it goes and comes back.
                Directory.Delete(Path.Combine(root, "a"), recursive: true);
                Until(() => ShellCatalog.Usable("DS4", id) == null, "the shell did not go");
                Back("#040506");
                // And an edit still shows.
                Write(Shell("DS4", ("shell", "#070809")), path);
                Until(() => ShellCatalog.Usable("DS4", id)?.Colors["shell"] == Rgb("#070809"), "the edit did not show");
            }
            finally
            {
                UserShells.LoadRegistry(before);
                try { Directory.Delete(root, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            void Back(string color)
            {
                // In steps, as a copy of the folder makes them.
                Directory.CreateDirectory(Path.Combine(root, "a"));
                Thread.Sleep(50);
                Directory.CreateDirectory(folder);
                Thread.Sleep(500);
                Assert.Null(ShellCatalog.Usable("DS4", id));
                Write(Shell("DS4", ("shell", color)), path);
                Until(() => ShellCatalog.Usable("DS4", id)?.Colors["shell"] == Rgb(color), "the shell did not come back");
            }
        }

        /// <summary>A shell for another controller took the place of a
        /// listed file. It stands in that controller's list, whether the old
        /// controller's list is asked for or not, and the settings keep the
        /// new one.</summary>
        [Fact]
        public void AFileThatIsForAnotherControllerNowMovesToItsList() => InAFolder(folder =>
        {
            string path = Path.Combine(folder, "Carbon.pfshell");
            var listed = new[] { new UserShells.Entry("Test", "DualSense", path) };
            int edits = 0;
            void Edited(object s, EventArgs e) => Interlocked.Increment(ref edits);
            Write(Shell("DualSense"), path);
            UserShells.LoadRegistry(listed);
            UserShells.ListEdited += Edited;
            try
            {
                // While PadForge runs.
                Assert.Single(UserShells.For("DualSense"));
                Write(Shell("DS4"), path);
                Until(() => UserShells.For("DS4").Count == 1, "the file did not move");
                Assert.Empty(UserShells.For("DualSense"));
                Until(() => Volatile.Read(ref edits) == 1, "the settings were not told");
                Assert.Equal("DS4", Assert.Single(UserShells.SaveRegistry()).Family);

                // While PadForge was closed.
                UserShells.LoadRegistry(listed);
                Until(() => UserShells.For("DS4").Count == 1, "the file was not looked at");
                Until(() => Volatile.Read(ref edits) == 2, "the settings were not told");
                Assert.Equal("DS4", Assert.Single(UserShells.SaveRegistry()).Family);
            }
            finally { UserShells.ListEdited -= Edited; }
        });

        /// <summary>Another program holds a file when it is first asked for,
        /// as a sync program does. Nothing changes on disk when it lets go,
        /// and the shell shows all the same.</summary>
        [Fact]
        public void AFileThatWasHeldShowsOnceItIsLetGo() => InAFolder(folder =>
        {
            string path = Path.Combine(folder, "held.pfshell"), id = "file:" + path;
            Write(Shell("DS4"), path);
            UserShells.LoadRegistry(new[] { new UserShells.Entry("Held", "DS4", path) });
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal((ShellFault.Unreadable, "Held"), (UserShells.Find(id).Fault, UserShells.Find(id).Name));
            Until(() => ShellCatalog.Usable("DS4", id) != null, "the shell did not show");
        });

        /// <summary>A package with a picture that is none, or with one too
        /// long to be painted, could not be worn. It is not listed, and the
        /// fault says that it is no shell. One that went bad after it was
        /// listed keeps its line, which says the same.</summary>
        [Fact]
        public void AFileWithAPictureThatCannotBePaintedIsNoShell() => InAFolder(folder =>
        {
            string path = Path.Combine(folder, "pictures.pfshell"), id = "file:" + path;
            string[] pictures = { "front.png", "back.png", "layout.png", "signs.png" };
            byte[] settings = Json("""{"padforgeShell":1,"family":"DS4","name":"Test","front":"front.png","back":"back.png","layout":"layout.png","signs":"signs.png"}""");
            byte[] whole = Png(4, 4, (_, _) => 0xFF336699), none = { 1, 2, 3 }, tooLong = Png(16385, 1, (_, _) => 0xFF336699);
            void Put(string bad, byte[] picture) => ThemeFile.WriteBytes(path,
                Zip(pictures.Select(name => (name, name == bad ? picture : whole)).Prepend(("shell.json", settings)).ToArray()));

            UserShells.LoadRegistry(null);
            foreach (string bad in pictures)
                foreach (byte[] picture in new[] { none, tooLong })
                {
                    Put(bad, picture);
                    var listed = UserShells.Register(path, out var fault);
                    Assert.Equal((bad, picture.Length, (string)null, ShellFault.NotAShell), (bad, picture.Length, listed?.Name, fault));
                }
            Assert.Empty(UserShells.Files);

            Put(null, null);
            Assert.NotNull(UserShells.Register(path, out _));
            Assert.NotNull(ShellCatalog.Usable("DS4", id));
            Put("layout.png", none);
            Until(() => UserShells.Find(id).Fault == ShellFault.NotAShell, "the broken picture was not noticed");
            var broken = UserShells.Find(id);
            Assert.Equal(("Test", "DS4"), (broken.Name, broken.Family));
            Assert.False(broken.HasPictures);
        });

        /// <summary>A file that changed is read on a thread of the pool,
        /// which lives on. A picture opened there would leave it a dispatcher
        /// with a hidden window.</summary>
        [Fact]
        public void AThreadOfThePoolKeepsNoWindowFromAFilesPicture() => InAFolder(folder =>
        {
            string path = Path.Combine(folder, "pool.pfshell");
            File.WriteAllBytes(path, Zip(("shell.json", Json("""{"padforgeShell":1,"family":"DS4","name":"Test","front":"front.png"}""")),
                ("front.png", Png(4, 4, (_, _) => 0xFF336699))));
            var read = new ManualResetEventSlim();
            ShellDefinition shell = null;
            bool kept = true;
            void Look(object _)
            {
                // A thread that has one from something else tells nothing. It
                // waits aside, so that the pool takes another.
                if (Dispatcher.FromThread(Thread.CurrentThread) != null)
                {
                    ThreadPool.QueueUserWorkItem(Look);
                    read.Wait();
                    return;
                }
                shell = ShellFile.Read(path);
                kept = Dispatcher.FromThread(Thread.CurrentThread) != null;
                read.Set();
            }
            ThreadPool.QueueUserWorkItem(Look);
            Assert.True(read.Wait(TimeSpan.FromMinutes(1)), "the file was not read");
            Assert.Equal((ShellFault.None, false), (shell.Fault, kept));
        });

        /// <summary>A share whose computer is off takes half a minute to say
        /// so, and the window asks for the shells its cards wear. So nobody
        /// waits for a file on a share: it counts as gone until a pool thread
        /// has read it.</summary>
        [Fact]
        public void NobodyWaitsForAShare() => InAFolder(folder =>
        {
            string path = Path.Combine(folder, "shared.pfshell");
            Write(Shell("DS4"), path);
            // This PC's drive as a share, which an administrator can open.
            string share = @"\\localhost\" + path.Replace(':', '$'), id = "file:" + share;
            UserShells.LoadRegistry(new[] { new UserShells.Entry("Shared", "DS4", share) });
            var asked = UserShells.Find(id);
            Assert.Equal((ShellFault.Missing, "Shared", "DS4"), (asked.Fault, asked.Name, asked.Family));
            if (File.Exists(share)) Until(() => ShellCatalog.Usable("DS4", id) != null, "the shell did not show");
        });

        [Fact]
        public void TheSettingsFileKeepsTheList()
        {
            var settings = new AppSettingsData { ShellFiles = new[] { new ShellFileData { Name = "Mine", Family = "DS4", Path = "shells\\mine.pfshell" } } };
            var serializer = new XmlSerializer(typeof(AppSettingsData));
            using var text = new StringWriter();
            serializer.Serialize(text, settings);
            var back = (AppSettingsData)serializer.Deserialize(new StringReader(text.ToString()));
            var file = Assert.Single(back.ShellFiles);
            Assert.Equal(("Mine", "DS4", "shells\\mine.pfshell"), (file.Name, file.Family, file.Path));
        }

        /// <summary>A profile file for others does not carry the path of a
        /// shell on this PC, and the profile itself keeps it.</summary>
        [Fact]
        public void AnExportedProfileLeavesTheUsersFilesOut()
        {
            var profile = new ProfileData { Name = "P", SlotModel3DAppearances = new[] { "DS4=file:C:\\Users\\someone\\x.pfshell,XboxSeries=Robot", "" } };
            using var made = new MemoryStream();
            ProfileTransfer.Export(profile, made);
            made.Position = 0;
            using var archive = new ZipArchive(made, ZipArchiveMode.Read);
            string all = string.Concat(archive.Entries.Select(e => { using var reader = new StreamReader(e.Open()); return reader.ReadToEnd(); }));
            Assert.DoesNotContain("someone", all);
            Assert.Contains("XboxSeries=Robot", all);
            Assert.Contains("someone", profile.SlotModel3DAppearances[0]);
        }

        [Fact]
        public void AStillOfAUsersShellIsForgottenWithItsFile()
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                StagePictures.DrawStill = (_, _) => null;
                WithUserShell(Shell("DS4"), () =>
                {
                    StagePictures.MakeStill("DS4", "file:test");
                    StagePictures.MakeStill("DS4", "JetBlack");
                    Assert.True(StagePictures.TryGetStill("DS4", "file:test", out _, out _));
                    StagePictures.ForgetUserShells();
                    Assert.False(StagePictures.TryGetStill("DS4", "file:test", out _, out _));
                    Assert.True(StagePictures.TryGetStill("DS4", "JetBlack", out _, out _));
                    // A file saved again while it was drawn: the old picture
                    // is not kept.
                    var saved = Shell("DS4");
                    StagePictures.DrawStill = (_, _) => { ShellCatalog.UserShell = _ => saved; return null; };
                    StagePictures.MakeStill("DS4", "file:test");
                    Assert.False(StagePictures.TryGetStill("DS4", "file:test", out _, out _));
                    StagePictures.MakeStill("DS4", "file:test");
                    Assert.True(StagePictures.TryGetStill("DS4", "file:test", out _, out _));

                    // One that failed twice has three tries again once its
                    // file changed.
                    StagePictures.DrawStill = (_, _) => throw new InvalidOperationException("no room");
                    for (int tries = 1; tries <= 5; tries++)
                    {
                        if (tries is 1 or 3) StagePictures.ForgetUserShells();
                        StagePictures.MakeStill("DS4", "file:test");
                        Assert.Equal((tries, tries == 5), (tries, StagePictures.TryGetStill("DS4", "file:test", out _, out _)));
                    }
                    return 0;
                });
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        }
    }
}
