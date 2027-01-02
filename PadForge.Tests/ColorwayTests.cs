using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;
using PadForge.Models2D;
using PadForge.Models3D;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using PadForge.Views.Controls;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The rules behind the colorway list and the colorway builder, without
    /// a control: the parts each controller has, where a side's picture
    /// lands, what a draft keeps and writes, how the list is grouped and
    /// searched, and what a slot stores.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ColorwayTests
    {
        internal static string TempFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "PadForgeColorwayTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        internal static void Drop(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static readonly Color Red = Color.FromRgb(0xC0, 0x10, 0x20), Blue = Color.FromRgb(0x10, 0x40, 0xC0);

        internal static ShellDefinition Mine(string name, string family = "XboxSeries") => new()
        {
            Family = family, Name = name, Author = "Somebody", About = "Painted for the club's tenth year.", Gloss = 0.25,
            Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase) { ["shell"] = Red, ["back"] = Blue },
        };

        internal static string Write(string folder, string name, ShellDefinition shell)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, ShellFile.Serialize(shell));
            return path;
        }

        /// <summary>A picture whose left half is red and whose right half is
        /// blue, with a green line along its top.</summary>
        internal static byte[] Picture(int width = 64, int height = 40, bool clearCorner = false)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    var c = y < height / 8 ? Colors.Lime : x < width / 2 ? Colors.Red : Colors.Blue;
                    pixels[i] = c.B;
                    pixels[i + 1] = c.G;
                    pixels[i + 2] = c.R;
                    pixels[i + 3] = clearCorner && x < width / 4 && y > height / 2 ? (byte)0 : (byte)255;
                }
            var made = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(made));
            using var buffer = new MemoryStream();
            png.Save(buffer);
            return buffer.ToArray();
        }

        /// <summary>A small picture of one color.</summary>
        private static byte[] Plain(Color color)
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { color.B, color.G, color.R, color.A }, 4)));
            using var buffer = new MemoryStream();
            png.Save(buffer);
            return buffer.ToArray();
        }

        internal static Color PixelAt(BitmapSource picture, double across, double down)
        {
            var pixel = new byte[4];
            var plain = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            plain.CopyPixels(new System.Windows.Int32Rect((int)(across * (picture.PixelWidth - 1)), (int)(down * (picture.PixelHeight - 1)), 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) < 24 && Math.Abs(a.G - b.G) < 24 && Math.Abs(a.B - b.B) < 24 && Math.Abs(a.A - b.A) < 24;

        // ─────────────────────────────────────────────
        //  The parts
        // ─────────────────────────────────────────────

        public static IEnumerable<object[]> Families() => ShellRegions.Families.Select(f => new object[] { f });

        /// <summary>A row for a part the controller does not have would do
        /// nothing, and a part without a row could never be changed. The
        /// parts are the ones the maps of the family's layout name and the
        /// ones its meshes are painted by. Some follow another part and have
        /// no row of their own.</summary>
        [Theory]
        [MemberData(nameof(Families))]
        public void EveryPartWithARow_IsOnTheController_AndEveryOtherHasARow(string family)
        {
            var real = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var art = ShellAtlasMap.Of(family);
            Assert.NotNull(art);
            foreach (string part in ControllerModelBase.MeshNames(art.Folder))
                // Where there is a layout, a mesh has a color of its own
                // when it is a sign.
                if (ControllerModelBase.RegionOfPart(family, part) is > 0 and int region && (art.Body == null || region >= ShellRegions.IndexOfSigns))
                    real.Add(ShellRegions.Names[region]);
            if (art.Body == null)
            {
                real.Add(ShellRegions.Shell);
                real.Add(ShellRegions.Back);
            }
            else
            {
                bool any = false;
                foreach (ShellAtlas atlas in Enum.GetValues<ShellAtlas>())
                {
                    using var map = ShellAtlasMap.Use(family, atlas);
                    if (map == null) continue;
                    foreach (byte region in map.Regions.ToArray().Distinct())
                        if (region > 0) any |= real.Add(ShellRegions.Names[region]);
                }
                // A family whose maps are not in PadForge has no menu.
                if (!any)
                {
                    Assert.False(ColorwayChoices.CanPaint(family));
                    return;
                }
            }
            Assert.True(ColorwayChoices.CanPaint(family));
            // A row also counts when another part follows it.
            foreach (string row in new[] { ShellRegions.Signs, ShellRegions.Small })
            {
                var colored = new ShellDefinition { Family = family, Colors = new Dictionary<string, Color> { [row] = Red } };
                if (real.Any(r => ShellRegions.ColorOf(colored, ShellRegions.IndexOf(r)) != null)) real.Add(row);
            }

            var rows = ShellParts.Of(family);
            Assert.Equal(rows.Count, rows.Distinct().Count());
            Assert.All(rows, row => Assert.Contains(row, real));

            // The four letters stand in rows of their own. The maker's mark,
            // the marks on the back, the arrows and the mute button follow
            // another color, and the ring of light and the light strip shine
            // by themselves.
            var without = new[] { "letterA", "letterB", "letterX", "letterY", "mark", "backsigns", "arrows", "mute", "lightstrip" };
            var missing = real.Except(rows, StringComparer.OrdinalIgnoreCase).Except(without, StringComparer.OrdinalIgnoreCase).ToList();
            if (family == "Xbox360") missing.Remove("rings");
            Assert.True(missing.Count == 0, family + " has parts without a row: " + string.Join(", ", missing));
        }

        [Theory]
        [MemberData(nameof(Families))]
        public void EveryPartAndLetterHasItsWords(string family)
        {
            foreach (string part in ShellParts.Of(family).Append(ShellRegions.Letters))
            {
                string label = ShellParts.Label(family, part);
                Assert.False(string.IsNullOrWhiteSpace(label));
                Assert.NotEqual(part, label);
            }
            Assert.Equal(4, ShellParts.Letters.Select(l => ShellParts.LetterLabel(family, l)).Distinct().Count());
            Assert.NotEqual(family, ShellParts.ControllerName(family) == "DualSense" ? string.Empty : ShellParts.ControllerName(family));
        }

        [Fact]
        public void TheLettersGoByPlace()
        {
            Assert.Equal(new[] { "A", "B", "X", "Y" }, ShellParts.Letters.Select(l => ShellParts.LetterLabel("XboxSeries", l)));
            // Nintendo's lowest button is B.
            Assert.Equal(new[] { "B", "A", "Y", "X" }, ShellParts.Letters.Select(l => ShellParts.LetterLabel("Switch2Pro", l)));
            var s = Strings.Instance;
            Assert.Equal(new[] { s.Btn_Cross, s.Btn_Circle, s.Btn_Square, s.Btn_Triangle },
                ShellParts.Letters.Select(l => ShellParts.LetterLabel("DS4", l)));
        }

        /// <summary>Where the parts take a color each there is no layout to
        /// paint.</summary>
        [Theory]
        [InlineData("Xbox360")]
        [InlineData("SteamController")]
        [InlineData("SteamController2")]
        [InlineData("SteamDeck")]
        public void AControllerWithoutALayoutOffersNone(string family)
        {
            Assert.False(ShellParts.HasLayout(family));
            Assert.Null(ShellComposer.Template(family));
        }

        /// <summary>A part that is offered for a picture shows it, and one
        /// that would show none is not offered. The marks are left out,
        /// since a picture would make them hard to read.</summary>
        [Theory]
        [MemberData(nameof(Families))]
        public void APictureLiesOnEveryPartThatIsOfferedForIt(string family)
        {
            if (!ColorwayChoices.CanPaint(family)) return;
            var rows = ShellParts.Of(family);
            var green = new ShellPicture { Bytes = Plain(Colors.Lime), On = rows.ToArray() };
            var shell = new ShellDefinition
            {
                Id = "file:test", Family = family, Name = "Test", Front = green, Back = green,
                Colors = rows.ToDictionary(r => r, _ => Red, StringComparer.OrdinalIgnoreCase),
            };
            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var art = ShellAtlasMap.Of(family);
            if (art.Body != null)
            {
                foreach (ShellAtlas atlas in Enum.GetValues<ShellAtlas>())
                {
                    using var map = ShellAtlasMap.Use(family, atlas);
                    if (map == null || ShellComposer.Compose(shell, atlas) is not { } picture) continue;
                    var texels = new uint[picture.PixelWidth * picture.PixelHeight];
                    new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(texels, picture.PixelWidth * 4, 0);
                    for (int i = 0; i < texels.Length; i++)
                        if (map.Regions[i] > 0 && (texels[i] >> 8 & 255) > 60 && (texels[i] >> 16 & 255) < 20 && (texels[i] & 255) < 20)
                            shown.Add(ShellRegions.Names[map.Regions[i]]);
                }
            }
            else
            {
                ShellTests.RunSta(() =>
                {
                    using var worn = ShellTests.Worn(shell, family);
                    foreach (string part in ControllerModelBase.MeshNames(art.Folder))
                    {
                        var bounds = ControllerModelBase.MeshesOf(art.Folder, part).Bounds;
                        int region = art.IsCase(part) ? ShellRegions.IndexOfShell : ControllerModelBase.RegionOfPart(family, part);
                        foreach (var geometry in ShellTests.Geometry(worn.model3DGroup).Where(g => g.Geometry.Bounds == bounds))
                            if (region > 0 && (geometry.Material is MaterialGroup layers ? layers.Children[0] : geometry.Material) is DiffuseMaterial { Brush: ImageBrush })
                                shown.Add(ShellRegions.Names[region]);
                    }
                });
                // The back half of the case's own picture.
                shown.Add(ShellRegions.Back);
            }
            shown.Remove(ShellRegions.Signs);
            Assert.Equal(shown.OrderBy(r => r), ShellParts.ForPictures(family).OrderBy(r => r));
        }

        [Theory]
        [InlineData("XboxSeries")]
        [InlineData("DualSense")]
        [InlineData("DualSenseEdge")]
        [InlineData("DS4")]
        [InlineData("DS3")]
        [InlineData("SwitchPro")]
        [InlineData("Switch2Pro")]
        public void AControllerWithALayoutHasATemplate(string family)
        {
            Assert.True(ShellParts.HasLayout(family));
            var template = ShellComposer.Template(family);
            Assert.NotNull(template);
            Assert.True(template.IsFrozen);
            Assert.DoesNotContain(ShellRegions.Signs, ShellParts.ForPictures(family));
            Assert.Contains(ShellRegions.Triggers, ShellParts.ForPictures(family));
        }

        // ─────────────────────────────────────────────
        //  Where a picture lands
        // ─────────────────────────────────────────────

        [Fact]
        public void APictureStartsOverItsWholeSideAndCentered()
        {
            // Twice as wide as the side is: it covers the height, and the
            // left and right quarter are cut off.
            var map = ShellPlacement.Start.Map(400, 100, 200, 100);
            Assert.Equal((1.0, 0.0, 0.0, 1.0, -100.0, 0.0), (map.M11, map.M12, map.M21, map.M22, map.X, map.Y));
            // Twice as high.
            map = ShellPlacement.Start.Map(100, 200, 200, 200);
            Assert.Equal((2.0, 0.0, -100.0), (map.M11, map.X, map.Y));
        }

        [Fact]
        public void SizePlaceAndTurnMoveTheMiddleOfThePicture()
        {
            var map = new ShellPlacement(50, 25, -10, 90).Map(100, 100, 200, 100);
            (double X, double Y) At(double x, double y) => (map.M11 * x + map.M21 * y + map.X, map.M12 * x + map.M22 * y + map.Y);
            var middle = At(50, 50);
            Assert.Equal(150, middle.X, 6);
            Assert.Equal(40, middle.Y, 6);
            // A quarter turn clockwise: the picture's top points to the right.
            var top = At(50, 0);
            Assert.Equal(200, top.X, 6);
            Assert.Equal(40, top.Y, 6);
        }

        [Fact]
        public void APlacementStaysInsideItsLimits()
        {
            var held = new ShellPlacement(1000, -500, double.NaN, 270).Held();
            Assert.Equal(new ShellPlacement(400, -100, 0, 180), held);
            Assert.Equal(new ShellPlacement(10, 0, 0, 0), new ShellPlacement(-5, 0, 0, 0).Held());
        }

        [Fact]
        public void ACutPictureShowsWhatThePlacementSays()
        {
            var side = new ShellDraftPicture(ShellRegions.Shell);
            side.Take(Picture());
            var source = ShellPictures.Read(side.Bytes);
            // The picture is 64 by 40 and the side has the same shape.
            var cut = ShellPictures.Cut(source, side, 1.6, 160);
            Assert.True(cut.IsFrozen);
            Assert.Equal((160, 100), (cut.PixelWidth, cut.PixelHeight));
            Assert.True(Near(Colors.Red, PixelAt(cut, 0.25, 0.6)));
            Assert.True(Near(Colors.Blue, PixelAt(cut, 0.75, 0.6)));
            Assert.True(Near(Colors.Lime, PixelAt(cut, 0.25, 0.04)));

            // Half its size: the ground around it is clear.
            side.Placement = new ShellPlacement(50, 0, 0, 0);
            cut = ShellPictures.Cut(source, side, 1.6, 160);
            Assert.Equal(0, PixelAt(cut, 0.1, 0.5).A);
            Assert.True(Near(Colors.Red, PixelAt(cut, 0.4, 0.6)));

            // Turned upside down: blue comes to the left.
            side.Placement = new ShellPlacement(100, 0, 0, 180);
            cut = ShellPictures.Cut(source, side, 1.6, 160);
            Assert.True(Near(Colors.Blue, PixelAt(cut, 0.25, 0.4)));

            // Moved to the right by half the side.
            side.Placement = new ShellPlacement(100, 50, 0, 0);
            cut = ShellPictures.Cut(source, side, 1.6, 160);
            Assert.Equal(0, PixelAt(cut, 0.25, 0.6).A);
            Assert.True(Near(Colors.Red, PixelAt(cut, 0.7, 0.6)));
        }

        [Fact]
        public void APictureThatCoversItsSideIsSavedAsAJpeg_AndOneWithClearPlacesAsAPng()
        {
            var side = new ShellDraftPicture(ShellRegions.Shell);
            side.Take(Picture());
            byte[] whole = ShellPictures.Encode(ShellPictures.Cut(ShellPictures.Read(side.Bytes), side, 1.6, 160));
            Assert.Equal((0xFF, 0xD8), (whole[0], whole[1]));
            side.Placement = new ShellPlacement(60, 0, 0, 0);
            byte[] part = ShellPictures.Encode(ShellPictures.Cut(ShellPictures.Read(side.Bytes), side, 1.6, 160));
            Assert.Equal((0x89, 0x50), (part[0], part[1]));
            Assert.Null(ShellPictures.Read(new byte[] { 1, 2, 3, 4 }));
        }

        // ─────────────────────────────────────────────
        //  The draft
        // ─────────────────────────────────────────────

        private static ShellDefinition Through(ShellDraft draft)
            => ShellFile.Parse(ShellFile.Serialize(draft.Build(p => ShellPictures.Encode(ShellPictures.Cut(ShellPictures.Read(p.Bytes), p, 1.6, 160)))));

        [Fact]
        public void ANewDraftIsUnchangedUntilSomethingIsSet()
        {
            var draft = ShellDraft.New("XBOX360", "My Colorway");
            Assert.Equal("Xbox360", draft.Family);
            Assert.Null(draft.Path);
            Assert.False(draft.IsChanged);
            Assert.True(draft.CanSave);

            draft.SetColor("shell", Red);
            Assert.True(draft.IsChanged);
            draft.SetColor("shell", null);
            Assert.False(draft.IsChanged);

            draft.Front.Take(Picture());
            Assert.True(draft.IsChanged);
            draft.Front.Take(null);
            Assert.False(draft.IsChanged);
            // The parts of a picture that is not there are no change.
            draft.Front.Cover("back", true);
            Assert.False(draft.IsChanged);

            draft.Name = "  ";
            Assert.False(draft.CanSave);
        }

        [Fact]
        public void ADraftComesBackFromItsFileAsItWas()
        {
            var draft = ShellDraft.New("XboxSeries", "Dusk");
            draft.Author = "Somebody";
            draft.About = "The lake at dusk.";
            draft.Gloss = 0.4;
            draft.SetColor("shell", Red);
            draft.SetColor(ShellRegions.LetterA, Blue);
            draft.Front.Take(Picture());
            draft.Front.Cover("triggers", true);
            var read = Through(draft);
            Assert.Equal(ShellFault.None, read.Fault);
            Assert.Equal(("Dusk", "Somebody", "The lake at dusk.", "XboxSeries"), (read.Name, read.Author, read.About, read.Family));
            Assert.Equal(0.4, read.Gloss, 3);
            Assert.Equal(Red, read.Colors["shell"]);
            Assert.Equal(Blue, read.Colors["letterA"]);
            Assert.Equal(new[] { "shell", "triggers" }, read.Front.On.OrderBy(n => n));
            Assert.Null(read.Back);

            // Opened again, the picture is cut already and is written as it is.
            read.Path = @"C:\Shells\dusk.pfshell";
            var again = ShellDraft.Open(read);
            Assert.Equal(read.Path, again.Path);
            Assert.False(again.IsChanged);
            Assert.True(again.Front.SavesAsItIs);
            Assert.Same(read.Front.Bytes, again.Build(_ => throw new InvalidOperationException("cut again")).Front.Bytes);
            again.Front.Placement = new ShellPlacement(120, 0, 0, 0);
            Assert.False(again.Front.SavesAsItIs);
            Assert.True(again.IsChanged);
            again.WasSaved(read.Path);
            Assert.False(again.IsChanged);
        }

        /// <summary>A photo from a phone stands upright in the builder, in
        /// the file it saves and when that file is opened again.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(6)]
        [InlineData(8)]
        public void APhotoIsTurnedOnce(int turn)
        {
            void Upright(byte[] bytes) => Assert.Equal("0123", AuditDelta20260930Tests.CornersOf(ShellPictures.Read(bytes)));
            byte[] photo = AuditDelta20260930Tests.Photo(turn);
            Upright(photo);
            var draft = ShellDraft.New("XboxSeries", "Photo");
            draft.Front.Take(photo);
            var read = Through(draft);
            Upright(read.Front.Bytes);
            Upright(Through(ShellDraft.Open(read)).Front.Bytes);

            // Someone can put the photo into the file by hand.
            var byHand = Mine("By hand");
            byHand.Front = new ShellPicture { Bytes = photo, Name = "front.jpg", On = new[] { "shell" } };
            var opened = ShellDraft.Open(ShellFile.Parse(ShellFile.Serialize(byHand)));
            Upright(Through(opened).Front.Bytes);
            opened.Front.Placement = new ShellPlacement(100, 0, 0, 1);
            Assert.False(opened.Front.SavesAsItIs);
            Upright(Through(opened).Front.Bytes);
        }

        /// <summary>A file can hold colors and pictures the builder has no
        /// row for, also ones of a later PadForge. Opening and saving it
        /// keeps them.</summary>
        [Fact]
        public void WhatTheBuilderDoesNotShowStaysInTheFile()
        {
            var file = Mine("Kept");
            file.Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
            {
                ["shell"] = Red, ["mark"] = Blue, ["backsigns"] = Red, ["arrows"] = Blue, ["mute"] = Red, ["lightstrip"] = Blue, ["somethingNew"] = Red,
            };
            file.LeftOut = new[] { "signs" };
            file.SignsBytes = Picture(32, 32, clearCorner: true);
            file.SignsName = "signs.png";
            var draft = ShellDraft.Open(ShellFile.Parse(ShellFile.Serialize(file)));
            draft.SetColor("shell", Blue);
            Assert.Equal(new[] { "signs" }, Through(draft).LeftOut);
            draft.SetColor("signs", Red);
            var read = Through(draft);
            Assert.Empty(read.LeftOut);
            Assert.Equal(Blue, read.Colors["shell"]);
            Assert.Equal(Red, read.Colors["signs"]);
            Assert.Equal(Blue, read.Colors["mark"]);
            Assert.Equal(Red, read.Colors["backsigns"]);
            Assert.Equal(Blue, read.Colors["arrows"]);
            Assert.Equal(Red, read.Colors["mute"]);
            Assert.Equal(Blue, read.Colors["lightstrip"]);
            Assert.Equal(Red, read.Colors["somethingNew"]);
            Assert.Equal(file.SignsBytes, read.SignsBytes);
        }

        /// <summary>A file can leave a printed sign out. The builder keeps
        /// that, and a color for the sign, or for all letters, brings the
        /// sign back.</summary>
        [Fact]
        public void ASignThatAFileLeavesOutStaysOut_UntilItGetsAColor()
        {
            var file = Mine("Without signs");
            file.LeftOut = new[] { "mark", "letterA" };
            var draft = ShellDraft.Open(ShellFile.Parse(ShellFile.Serialize(file)));
            Assert.False(draft.IsChanged);
            Assert.Equal(new[] { "letterA", "mark" }, Through(draft).LeftOut.OrderBy(n => n));
            draft.SetColor(ShellRegions.Letters, Blue);
            Assert.True(draft.IsChanged);
            var read = Through(draft);
            Assert.Equal(new[] { "mark" }, read.LeftOut);
            Assert.False(ShellRegions.LeavesOut(read, ShellRegions.IndexOf("letterA")));
            Assert.Equal(Blue, ShellRegions.ColorOf(read, ShellRegions.IndexOf("letterA")));

            var copy = ShellDraft.New("XboxSeries", "Copy", file);
            Assert.Equal(new[] { "letterA", "mark" }, Through(copy).LeftOut.OrderBy(n => n));
        }

        [Fact]
        public void TheColorForAllLettersReplacesTheirOwn()
        {
            var draft = ShellDraft.New("XboxSeries", "Letters");
            draft.SetColor(ShellRegions.LetterB, Red);
            Assert.Equal(Red, draft.LetterShown(ShellRegions.LetterB));
            Assert.Null(draft.LetterShown(ShellRegions.LetterA));
            draft.SetColor(ShellRegions.Letters, Blue);
            Assert.All(ShellParts.Letters, l => Assert.Equal(Blue, draft.LetterShown(l)));
            draft.SetColor(ShellRegions.LetterY, Red);
            Assert.Equal(Red, draft.LetterShown(ShellRegions.LetterY));
            Assert.Equal(Blue, draft.LetterShown(ShellRegions.LetterA));
        }

        [Fact]
        public void ANewDraftStartsFromAnotherColorwayOfTheSameController()
        {
            var from = Mine("Start");
            var draft = ShellDraft.New("XboxSeries", "New", from);
            Assert.Equal(Red, draft.ColorOf("shell"));
            // What is written about the other one is about the other one.
            Assert.Equal(("New", null, null), (draft.Name, draft.Author, draft.About));
            Assert.Null(draft.Path);
            Assert.False(draft.IsChanged);
            draft.SetColor("shell", Blue);
            Assert.Equal(Red, from.Colors["shell"]);
            // One for another controller has other parts.
            Assert.Null(ShellDraft.New("DualSense", "New", from).ColorOf("shell"));
        }

        [Fact]
        public void AFileThatCouldNotBeReadAgainIsNotSaved()
        {
            Assert.True(ShellDraft.CanBeRead(ShellFile.Serialize(Mine("Small"))));
            var large = Mine("Large");
            var noise = new byte[ShellFile.MaxPictureBytes + 1024];
            new Random(3).NextBytes(noise);
            noise[0] = 0x89;
            noise[1] = 0x50;
            large.LayoutBytes = noise;
            large.LayoutName = "layout.png";
            Assert.False(ShellDraft.CanBeRead(ShellFile.Serialize(large)));
        }

        // ─────────────────────────────────────────────
        //  The list
        // ─────────────────────────────────────────────

        [Fact]
        public void TheListHasColorsThenEditionsThenTheUsersFiles()
        {
            string folder = TempFolder();
            var before = UserShells.SaveRegistry();
            try
            {
                string mine = Write(folder, "mine.pfshell", Mine("Aurora")), other = Write(folder, "other.pfshell", Mine("For Sony", "DualSense"));
                UserShells.LoadRegistry(null);
                Assert.NotNull(UserShells.Register(mine, out _));
                Assert.NotNull(UserShells.Register(other, out _));
                var list = ColorwayChoices.For("XboxSeries");
                Assert.Equal(list.Select(c => c.Kind).OrderBy(k => k), list.Select(c => c.Kind));
                Assert.Equal("Aurora", Assert.Single(list, c => c.IsFile).Name);
                // Every look PadForge has for it is in the list, once.
                var (ids, _) = ControllerModelBase.Appearances("XboxSeries");
                // Without a choice it is the controller's own look, wherever
                // the alphabet puts that.
                Assert.Equal(ids[0], ColorwayChoices.Picked(list, null).Id);
                Assert.Equal(ids[0], ColorwayChoices.Picked(list, "NoSuchColorway").Id);
                Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal), list.Where(c => !c.IsFile).Select(c => c.Id).OrderBy(i => i, StringComparer.Ordinal));
                Assert.Contains(list, c => c.Kind == ColorwayGroup.Editions && c.Id == "Sonic");
                Assert.Contains(list, c => c.Kind == ColorwayGroup.Colors && c.Id == ids[0]);
                Assert.All(list, c => Assert.False(string.IsNullOrWhiteSpace(c.Group)));
            }
            finally
            {
                UserShells.LoadRegistry(before);
                Drop(folder);
            }
        }

        /// <summary>The lists both views show, each with every colorway of
        /// PadForge's that it can have: the 3D view's by family, the 2D
        /// view's by family and the folder of its art.</summary>
        public static TheoryData<string, string> Lists
        {
            get
            {
                var lists = new TheoryData<string, string>();
                foreach (string family in ShellRegions.Families) lists.Add(family, null);
                foreach (string folder in Folders) lists.Add(ColorwayChoices.FamilyOf(folder), folder);
                return lists;
            }
        }

        /// <summary>The folders of the 2D view's art.</summary>
        internal static readonly string[] Folders = { "DS3", "DS4", "DUALSENSEEDGE", "DualSense", "STEAMCONTROLLER", "STEAMCONTROLLER2",
            "STEAMDECK", "SWITCH2PRO", "SWITCHPRO", "XBOX360", "XBOXONE", "XBOXSERIES" };

        private static List<ColorwayChoice> ListOf(string family, string folder)
            => folder == null ? ColorwayChoices.For(family) : ColorwayChoices.For2D(family, folder);

        /// <summary>A name is found where the alphabet puts it, in the colors
        /// as among the special editions.</summary>
        [Theory]
        [MemberData(nameof(Lists))]
        public void UnderEachHeadingTheNamesRunFromAToZ(string family, string folder)
        {
            var before = UserShells.SaveRegistry();
            try
            {
                UserShells.LoadRegistry(null);
                var list = ListOf(family, folder);
                Assert.Equal(list.Select(c => c.Kind).OrderBy(k => k), list.Select(c => c.Kind));
                foreach (var group in list.GroupBy(c => c.Kind))
                {
                    var names = group.Select(c => c.Name).ToList();
                    // The look of a controller that has no name for it is no
                    // word of the alphabet. It opens the list.
                    if (names.Remove(Strings.Instance.Colorway_Standard))
                        Assert.Equal(Strings.Instance.Colorway_Standard, group.First().Name);
                    var words = names.Select(n => new string(n.Where(sign => !char.IsPunctuation(sign)).ToArray())).ToList();
                    for (int i = 1; i < words.Count; i++)
                        Assert.True(string.Compare(words[i - 1], words[i], CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering) < 0,
                            names[i - 1] + " stands before " + names[i]);
                }
            }
            finally { UserShells.LoadRegistry(before); }
        }

        /// <summary>The heading says that a design is a special edition, so
        /// its name does not say it again.</summary>
        [Theory]
        [MemberData(nameof(Lists))]
        public void ANameDoesNotRepeatTheHeading(string family, string folder)
        {
            Assert.All(ListOf(family, folder).Where(c => !c.IsFile), c =>
            {
                Assert.DoesNotContain("Edition", c.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Limited", c.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>Every colorway PadForge brings tells its story when it is
        /// pointed at, in both views: when it came out, what it was made for,
        /// what is on it. It is no notice of whose mark is whose.</summary>
        [Theory]
        [MemberData(nameof(Lists))]
        public void EveryColorwayOfPadForgesTellsItsStory(string family, string folder)
        {
            Assert.All(ListOf(family, folder).Where(c => !c.IsFile), c =>
            {
                Assert.True(!string.IsNullOrWhiteSpace(c.Tip), family + " " + folder + " " + c.Id + " has no story");
                Assert.DoesNotContain("ColorwayStory_", c.Tip);
                Assert.All(new[] { "trademark", "copyright", "credits", "belongs to", "marks of" },
                    words => Assert.DoesNotContain(words, c.Tip, StringComparison.OrdinalIgnoreCase));
            });
        }

        /// <summary>A copy of one of PadForge's own colorways takes its story
        /// along, and a file of the user's keeps what its maker
        /// wrote.</summary>
        [Fact]
        public void ASavedCopyCarriesTheStory()
        {
            string folder = TempFolder();
            var before = UserShells.SaveRegistry();
            try
            {
                UserShells.LoadRegistry(null);
                var copy = ShellFile.Parse(ColorwayMenu.CopyOf("XBOX360", "Black"));
                Assert.Equal(("Black", "Xbox360", Strings.Get("ColorwayStory_Xbox360_Black")), (copy.Name, copy.Family, copy.About));
                // The catalog's own one is not written on.
                Assert.Null(ShellCatalog.Usable("XBOX360", "Black").About);
                string mine = UserShells.Register(Write(folder, "mine.pfshell", Mine("Mine")), out _).Id;
                Assert.Equal(Mine("Mine").About, ShellFile.Parse(ColorwayMenu.CopyOf("XboxSeries", mine)).About);
                // A look the model draws itself is no file to copy.
                Assert.Null(ColorwayMenu.CopyOf("XboxSeries", "Carbon"));
            }
            finally
            {
                UserShells.LoadRegistry(before);
                Drop(folder);
            }
        }

        /// <summary>No story is left over from a colorway that is gone or
        /// has another id now.</summary>
        [Fact]
        public void EveryStoryHasItsColorway()
        {
            var told = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true)
                .Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key)
                .Where(k => k.StartsWith("ColorwayStory_", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
            Assert.NotEmpty(told);
            foreach (string family in ShellRegions.Families)
            {
                told.Remove("ColorwayStory_" + ColorwayChoices.KeyOf(family) + "_" + ControllerModelBase.FirstAppearance(family).Id);
                foreach (string id in ControllerModelBase.Appearances(family).Ids ?? Array.Empty<string>())
                    told.Remove("ColorwayStory_" + ColorwayChoices.KeyOf(family) + "_" + id);
            }
            // The Xbox One S controller tells its own four in the 2D view.
            var shown = ColorwayChoices.For2D("XboxSeries", "XBOXONE").Select(c => c.Tip).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(4, told.RemoveWhere(k => k.StartsWith("ColorwayStory_XboxOne_", StringComparison.Ordinal) && shown.Contains(Strings.Get(k))));
            Assert.Empty(told);
        }

        /// <summary>The names in the table of special editions are ids the
        /// models have, so that none of them stands among the colors by a
        /// slip of a letter.</summary>
        [Fact]
        public void EveryNameInTheTableOfEditionsIsAColorwaysId()
        {
            var table = (HashSet<string>)typeof(ColorwayChoices).GetField("Editions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            var ids = ShellRegions.Families.SelectMany(f => ControllerModelBase.Appearances(f).Ids ?? Array.Empty<string>()).ToHashSet(StringComparer.Ordinal);
            Assert.All(table, id => Assert.Contains(id, ids));
        }

        /// <summary>A controller of one look can go back to it from a
        /// colorway of the user's.</summary>
        [Theory]
        [InlineData("DS3")]
        [InlineData("XBOX360")]
        [InlineData("SteamDeck")]
        public void AControllerOfOneLookListsIt(string family)
        {
            var before = UserShells.SaveRegistry();
            try
            {
                UserShells.LoadRegistry(null);
                var list = ColorwayChoices.For(family);
                Assert.Equal(ControllerModelBase.FirstAppearance(family).Id, list[0].Id);
                Assert.Equal(ColorwayGroup.Colors, list[0].Kind);
            }
            finally { UserShells.LoadRegistry(before); }
        }

        [Fact]
        public void AFileThatIsGoneOrBrokenStaysListedWithItsReason()
        {
            string folder = TempFolder();
            var before = UserShells.SaveRegistry();
            try
            {
                string broken = Path.Combine(folder, "broken.pfshell"), gone = Path.Combine(folder, "gone.pfshell");
                File.WriteAllText(broken, "{ \"no\": 1 }");
                UserShells.LoadRegistry(new[]
                {
                    new UserShells.Entry("Broken", "XboxSeries", broken), new UserShells.Entry("Gone", "XboxSeries", gone),
                });
                var s = Strings.Instance;
                var list = ColorwayChoices.For("XboxSeries").Where(c => c.IsFile).ToList();
                Assert.Equal(new[] { ("Broken", s.Colorway_NotAColorway), ("Gone", s.Settings_ThemeMissing) }, list.Select(c => (c.Name, c.Note)));
                // The slot's choice is still the picked line, so that it can be removed.
                Assert.Equal("Gone", ColorwayChoices.Picked(ColorwayChoices.For("XboxSeries"), ShellCatalog.FilePrefix + gone).Name);
                Assert.Equal("Gone, " + s.Settings_ThemeMissing, list[1].ToString());
            }
            finally
            {
                UserShells.LoadRegistry(before);
                Drop(folder);
            }
        }

        /// <summary>The 2D view shows the two Xbox controllers in white without
        /// a choice, as their pictures are drawn, and the 3D view shows its
        /// model in black. The list of each view says so. The Xbox One S
        /// controller has its own names for the two.</summary>
        [Theory]
        [InlineData("XBOXSERIES", "Robot White", "Carbon Black")]
        [InlineData("XBOXONE", "White", "Black")]
        public void AnXboxControllerIsWhiteInThe2DViewWithoutAChoice(string folder, string white, string black)
        {
            var list = ColorwayChoices.For2D("XboxSeries", folder);
            var own = Assert.Single(list, c => c.IsOwn);
            Assert.Equal(("Robot", white), (own.Id, own.Name));
            Assert.Same(own, ColorwayChoices.Picked(list, null));
            Assert.Equal(black, list.Single(c => c.Id == "Carbon").Name);
            Assert.Equal("Carbon", Assert.Single(ColorwayChoices.For("XboxSeries"), c => c.IsOwn).Id);
            Assert.DoesNotContain(list, c => c.HasNote);
        }

        /// <summary>PadForge 7.1 stored the Xbox One S controller's blue of
        /// 2016 and its red of 2017 under the ids of two colors of the Series
        /// controller. A slot that has one of them shows the same color as
        /// before in the 2D view. Either is one line there, with the story it
        /// had, and the Series controller's own stand on its list
        /// alone.</summary>
        [Theory]
        [InlineData("Blue", "ShockBlue", "Shock Blue")]
        [InlineData("Red", "PulseRed", "Pulse Red")]
        public void TheXboxOnesBlueAndRedAreTheColorsTheyWere(string one, string stored, string series)
        {
            Assert.Equal((one, stored), (ColorwayChoices.DrawnId("XBOXONE", stored), ColorwayChoices.DrawnId("XBOXSERIES", stored)));
            Assert.Equal(one, ColorwayChoices.DrawnId("XBOXONE", one));
            var list = ColorwayChoices.For2D("XboxSeries", "XBOXONE");
            var line = ColorwayChoices.Picked(list, one);
            Assert.Equal((one, one, Strings.Get("ColorwayStory_XboxOne_" + stored)), (line.Id, line.Name, line.Tip));
            Assert.DoesNotContain(list, c => c.Id == stored || c.Name == series);
            var all = ColorwayChoices.For2D("XboxSeries", "XBOXSERIES");
            Assert.Equal((series, one), (ColorwayChoices.Picked(all, stored).Name, all.Single(c => c.Id == one).Name));
            Assert.Equal(all.Count - 2, list.Count);
        }

        [Theory]
        [MemberData(nameof(Lists))]
        public void NoNameStandsTwiceInAList(string family, string folder)
        {
            var names = ListOf(family, folder).Where(c => !c.IsFile).Select(c => c.Name).ToList();
            Assert.True(names.Distinct().Count() == names.Count, string.Join(", ", names));
        }

        /// <summary>The DualSense lends the Edge four of its colors in the 2D
        /// view, those that PadForge 7.1 had there. They carry the names and
        /// the stories they have on the DualSense and are put together with
        /// its recipes. Everything else on the list is the Edge's
        /// own.</summary>
        [Fact]
        public void TheEdgeHasFourColorsOfTheDualSenseInThe2DView()
        {
            string[] lent = { "CosmicRed", "GalacticPurple", "NovaPink", "StarlightBlue" };
            List<ColorwayChoice> flat = ColorwayChoices.For2D("DualSenseEdge", "DUALSENSEEDGE"), own = ColorwayChoices.For("DualSenseEdge"), sony = ColorwayChoices.For("DualSense");
            Assert.Equal(own.Select(c => c.Id).Concat(lent).OrderBy(id => id, StringComparer.Ordinal), flat.Select(c => c.Id).OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(own.Single(c => c.IsOwn).Id, Assert.Single(flat, c => c.IsOwn).Id);
            foreach (string id in lent)
            {
                ColorwayChoice line = flat.Single(c => c.Id == id), there = sony.Single(c => c.Id == id);
                Assert.Equal((there.Name, there.Tip, there.Kind), (line.Name, line.Tip, line.Kind));
                Assert.Same(FlatPicture.ShellOf("DualSense", id), FlatPicture.ShellOf("DualSenseEdge", id));
                Assert.Equal(DualSenseEdgeLayout.BasePath + "?" + id, FlatPicture.PathIn(DualSenseEdgeLayout.BasePath, id));
            }
            // A color the two controllers both came in is the Edge's own here.
            Assert.Equal("DualSenseEdge", FlatPicture.ShellOf("DualSenseEdge", "Midnight").Family);
            // The DualSense lends nothing else.
            Assert.Null(FlatPicture.ShellOf("DualSenseEdge", "GrayCamo"));
        }

        [Fact]
        public void TypingFindsAColorwayByTheStartOfAnyWord()
        {
            var list = new[] { "Carbon Black", "Astral Purple", "Boba Fett", "Black Ops", "Émeraude" }
                .Select(n => new ColorwayChoice(n, n, ColorwayGroup.Colors)).ToList();
            Assert.Equal(2, ColorwayChoices.Find(list, "fett", 0));
            Assert.Equal(1, ColorwayChoices.Find(list, "Purp", 0));
            // The start of a name comes before the start of a later word.
            Assert.Equal(3, ColorwayChoices.Find(list, "black", 0));
            Assert.Equal(4, ColorwayChoices.Find(list, "eme", 0));
            // From one place on, and around the end.
            Assert.Equal(3, ColorwayChoices.Find(list, "b", 3));
            Assert.Equal(2, ColorwayChoices.Find(list, "b", 4));
            Assert.Equal(-1, ColorwayChoices.Find(list, "arbon", 0));
            Assert.Equal(-1, ColorwayChoices.Find(list, " ", 0));
        }

        // ─────────────────────────────────────────────
        //  What a slot stores
        // ─────────────────────────────────────────────

        [Fact]
        public void ASlotKeepsItsColorwayUnderOneNameForBothViews()
        {
            var pad = new PadViewModel(0);
            pad.SetModelAppearance("XBOX360", @"file:C:\Shells\one, two=three%.pfshell");
            Assert.Equal(@"file:C:\Shells\one, two=three%.pfshell", pad.GetModelAppearance("Xbox360"));
            pad.SetModelAppearance("Xbox360", "Second");
            Assert.Equal("Second", pad.GetModelAppearance("XBOX360"));
            Assert.Equal("Xbox360=Second", pad.Model3DAppearances);
            pad.SetModelAppearance("DualSense", "White");
            pad.SetModelAppearance("Xbox360", null);
            Assert.Null(pad.GetModelAppearance("Xbox360"));
            Assert.Equal("White", pad.GetModelAppearance("DualSense"));
        }

        /// <summary>A Home card's still of the user's file is drawn again
        /// once the file changed, and is kept while it did not. A still that
        /// was drawn while the file changed is not kept.</summary>
        [Fact]
        public void ACardsStillFollowsTheUsersFile()
        {
            string folder = TempFolder();
            var before = UserShells.SaveRegistry();
            var draw = PadForge.Common.StagePictures.DrawStill;
            int drawn = 0;
            try
            {
                PadForge.Common.StagePictures.ForgetStills();
                PadForge.Common.StagePictures.DrawStill = (_, _) =>
                {
                    drawn++;
                    return (BitmapSource)ShellPictures.Read(Picture());
                };
                string path = Write(folder, "card.pfshell", Mine("Card"));
                string id = UserShells.Register(path, out _).Id;
                Assert.False(PadForge.Common.StagePictures.TryGetStill("XboxSeries", id, out _, out _));
                PadForge.Common.StagePictures.MakeStill("XboxSeries", id);
                Assert.True(PadForge.Common.StagePictures.TryGetStill("XboxSeries", id, out var first, out _));
                Assert.NotNull(first);
                PadForge.Common.StagePictures.MakeStill("XboxSeries", id);
                Assert.Equal(1, drawn);

                // What the window does when a file changed.
                PadForge.Common.StagePictures.MakeStill("XboxSeries", "Carbon");
                PadForge.Common.StagePictures.ForgetUserShells();
                Assert.False(PadForge.Common.StagePictures.TryGetStill("XboxSeries", id, out _, out _));
                Assert.True(PadForge.Common.StagePictures.TryGetStill("XboxSeries", "Carbon", out _, out _));

                PadForge.Common.StagePictures.DrawStill = (_, _) =>
                {
                    Write(folder, "card.pfshell", Mine("Card, second"));
                    Assert.NotNull(UserShells.Register(path, out _));
                    return (BitmapSource)ShellPictures.Read(Picture());
                };
                PadForge.Common.StagePictures.MakeStill("XboxSeries", id);
                Assert.False(PadForge.Common.StagePictures.TryGetStill("XboxSeries", id, out _, out _));
            }
            finally
            {
                PadForge.Common.StagePictures.DrawStill = draw;
                PadForge.Common.StagePictures.ForgetStills();
                UserShells.LoadRegistry(before);
                Drop(folder);
            }
        }
    }
}
