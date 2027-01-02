using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A controller's flat 2D picture in a colorway
    /// (<see cref="FlatPicture"/>). TestData/FlatPicture has small drawings,
    /// small recipes, the pictures that tools/flat_look.py makes of them, and
    /// the script that makes all of it. The user's files are one list for
    /// the program, so these run apart from the tests that draw with
    /// it.</summary>
    [Collection("StagePictureStatics")]
    public class FlatPictureTests
    {
        private static string Beside([CallerFilePath] string file = null) => Path.GetDirectoryName(file);

        private static string Data => Path.Combine(Beside(), "TestData", "FlatPicture");

        /// <summary>Runs with the drawings as folders of the 2D art and the
        /// recipes as files of the user's, each under its name.</summary>
        private static void With(Action<Dictionary<string, ShellDefinition>> body)
        {
            var (open, user) = (FlatArt.Open, ShellCatalog.UserShell);
            var recipes = Directory.GetDirectories(Path.Combine(Data, "recipes")).Select(Recipe).ToDictionary(r => r.Name);
            try
            {
                FlatArt.Open = path =>
                {
                    string drawing = Path.Combine(Data, "drawings", path["2DModels/".Length..]);
                    return File.Exists(drawing) ? File.OpenRead(drawing) : open(path);
                };
                ShellCatalog.UserShell = name => recipes.GetValueOrDefault(name);
                ShellTests.RunSta(() => body(recipes));
            }
            finally { (FlatArt.Open, ShellCatalog.UserShell) = (open, user); }
        }

        private static ShellDefinition Recipe(string folder)
        {
            using var package = new MemoryStream();
            using (var archive = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
                foreach (string file in Directory.GetFiles(folder)) archive.CreateEntryFromFile(file, Path.GetFileName(file));
            var shell = ShellFile.Parse(package.ToArray());
            Assert.Equal(ShellFault.None, shell.Fault);
            shell.Id = ShellCatalog.FilePrefix + shell.Name;
            return shell;
        }

        private static byte[] Pixels(BitmapSource picture)
        {
            Assert.Equal(PixelFormats.Bgra32, picture.Format);
            var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return pixels;
        }

        /// <summary>The recipes show every rule between them: the color of a
        /// region and of its group, a paint's own plain color, its dark one
        /// on a part that is light and not on one that is less so, a step up
        /// and down, a front and a back picture on some regions, a layout
        /// picture at a place of the same region, a sign left out, and a
        /// picture of the signs in place of the painted ones. The tools work
        /// in double precision, which can round to the next value.</summary>
        [Theory]
        [InlineData("atlas", "plain")]
        [InlineData("atlas", "colors")]
        [InlineData("atlas", "pictures")]
        [InlineData("bare", "fronts")]
        public void APictureIsWhatTheToolsMakeOfIt(string folder, string recipe) => With(recipes =>
        {
            var made = FlatPicture.Of(folder, "front.png", recipes[recipe].Family, recipes[recipe].Id);
            Assert.NotNull(made);
            Assert.True(made.IsFrozen);
            using var file = File.OpenRead(Path.Combine(Data, folder + "-" + recipe + ".png"));
            var wanted = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal((wanted.PixelWidth, wanted.PixelHeight), (made.PixelWidth, made.PixelHeight));
            byte[] ours = Pixels(made), theirs = Pixels(wanted);
            for (int i = 0; i < ours.Length; i++)
                Assert.True(Math.Abs(ours[i] - theirs[i]) <= (i % 4 == 3 ? 0 : 1),
                    $"pixel {i / 4 % made.PixelWidth}, {i / 4 / made.PixelWidth}, channel {i % 4}: {ours[i]} for {theirs[i]}");
        });

        /// <summary>A small picture has the large one's own pixels, from the
        /// middle of each square. What is left over at the edge is cut
        /// off.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(8)]
        public void ASmallPictureHasEveryNthPixelOfTheLargeOne(int every) => With(_ =>
        {
            foreach (var (folder, family, look) in new[] { ("atlas", "XboxSeries", "file:pictures"), ("bare", "Xbox360", "file:fronts") })
            {
                var large = FlatPicture.Of(folder, "front", family, look);
                var small = FlatPicture.Small(folder, "front", family, look, every);
                Assert.True(small.IsFrozen);
                Assert.Equal((large.PixelWidth / every, large.PixelHeight / every), (small.PixelWidth, small.PixelHeight));
                byte[] all = Pixels(large), some = Pixels(small);
                for (int y = 0; y < small.PixelHeight; y++)
                    for (int x = 0; x < small.PixelWidth; x++)
                        for (int c = 0; c < 4; c++)
                            Assert.Equal(all[((y * every + every / 2) * large.PixelWidth + x * every + every / 2) * 4 + c], some[(y * small.PixelWidth + x) * 4 + c]);
            }
        });

        [Fact]
        public void APictureIsMadeOnceForEverybodyWhoAsksForIt() => With(recipes =>
        {
            BitmapSource Ask() => FlatPicture.Of("atlas", "front.png", "XboxSeries", "file:colors");
            var asked = new BitmapSource[6];
            var threads = Enumerable.Range(0, asked.Length).Select(i => new Thread(() =>
            {
                asked[i] = Ask();
                // A thread of the pool lives on, and a dispatcher would stay
                // with it.
                if (Dispatcher.FromThread(Thread.CurrentThread) != null) asked[i] = null;
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            Assert.NotNull(asked[0]);
            Assert.All(asked, picture => Assert.Same(asked[0], picture));
            Assert.Same(asked[0], Ask());

            // The user saved the file again: it is another recipe under the
            // same name.
            recipes["colors"] = Recipe(Path.Combine(Data, "recipes", "colors"));
            var again = Ask();
            Assert.NotSame(asked[0], again);
            Assert.Equal(Pixels(asked[0]), Pixels(again));
            Assert.Same(again, Ask());
            GC.KeepAlive(asked);
        });

        /// <summary>The caller shows the file as it is for the look the file
        /// has, for a colorway of another controller or of none, and for a
        /// picture that does not change.</summary>
        [Fact]
        public void TheFileStaysWhereNothingOfItChanges() => With(_ =>
        {
            foreach (string look in new[] { null, string.Empty, "Robot", "NoSuchLook", "file:fronts", "file:away" })
                Assert.Null(FlatPicture.Of("atlas", "front.png", "XboxSeries", look));
            Assert.Null(FlatPicture.Of("atlas", "press.png", "XboxSeries", "file:colors"));
            Assert.Null(FlatPicture.Small("atlas", "press.png", "XboxSeries", "file:colors", 2));
            Assert.Null(FlatPicture.Of("MOUSE", "mouse_body.png", "XboxSeries", "file:colors"));
            Assert.Equal((true, true, false), (FlatPicture.Has("atlas", "front.png"), FlatPicture.Has("atlas", "front"), FlatPicture.Has("atlas", "press.png")));
            Assert.Equal((false, false, false), (FlatPicture.Has("MOUSE", "mouse_body.png"), FlatPicture.Has(null, null), FlatPicture.Has("no such folder", "front.png")));
        });

        /// <summary>What the pictures are made of stands in blocks that go
        /// back at once. Many colorways in a row take no more room than what
        /// is kept for the next one, and a few that are being made at that
        /// moment.</summary>
        [Fact]
        public void ManyColorwaysInARowTakeNoMoreRoom() => With(_ =>
        {
            // What an earlier test still draws comes to an end.
            static bool AllGone() => SpinWait.SpinUntil(() =>
            {
                FlatPicture.Forget();
                return PixelBlock.All == 0;
            }, 10_000);
            Assert.True(AllGone(), $"{PixelBlock.All >> 20} MB before");
            const int Hands = 3;
            string family = ColorwayChoices.FamilyOf("XBOXSERIES"), file = StagePictures.BasePath("XBOXSERIES");
            var looks = ShellCatalog.For(family).Where(s => s.LayoutBytes != null).Select(s => s.Id).ToList();
            Assert.True(looks.Count > 12, looks.Count + " looks with a layout");
            long most = 0;
            Parallel.ForEach(looks, new ParallelOptions { MaxDegreeOfParallelism = Hands }, look =>
            {
                Assert.NotNull(FlatPicture.Small("XBOXSERIES", file, family, look, 8));
                lock (looks) most = Math.Max(most, PixelBlock.All);
            });
            // A colorway has a front, a back, a layout and signs at most.
            long one = 4L * 4 * ShellComposer.PictureSide * ShellComposer.PictureSide;
            Assert.True(most <= FlatPicture.Most + Hands * one, $"{most >> 20} MB");
            Assert.InRange(PixelBlock.All, 1, FlatPicture.Most);
            Assert.True(AllGone(), $"{PixelBlock.All >> 20} MB after");
        });

        /// <summary>A recipe can bring a picture that turns out to be none.
        /// The file as it is shows then.</summary>
        [Fact]
        public void ABrokenPictureOfARecipeLeavesTheFile() => With(recipes =>
        {
            var broken = recipes["pictures"] = recipes["pictures"].Copy();
            broken.LayoutBytes = new byte[] { 1, 2, 3 };
            Assert.Null(FlatPicture.Of("atlas", "front.png", "XboxSeries", "file:pictures"));
        });

        /// <summary>Every colorway in the 2D view's lists can be laid on the
        /// art of its controller. The look without a choice is the files'
        /// own.</summary>
        [Fact]
        public void EveryColorwayOfTheListsIsPutTogether() => With(_ =>
        {
            var not = new List<string>();
            int made = 0;
            foreach (string folder in ColorwayTests.Folders)
            {
                string family = ColorwayChoices.FamilyOf(folder), file = StagePictures.BasePath(folder);
                Assert.True(FlatPicture.Has(folder, file), folder + " has no maps");
                Parallel.ForEach(ColorwayChoices.For2D(family, folder).Where(c => !c.IsFile), new ParallelOptions { MaxDegreeOfParallelism = 4 }, choice =>
                {
                    Interlocked.Increment(ref made);
                    if (FlatPicture.Small(folder, file, family, choice.Id, 8) == null != choice.IsOwn) lock (not) not.Add(folder + " " + choice.Id);
                });
            }
            Assert.True(made > 250, made + " colorways");
            Assert.True(not.Count == 0, "no picture of " + string.Join(", ", not));
        });

        /// <summary>A slot that PadForge 7.1 dressed in a color of its 2D view
        /// has that color in it still. Beside each id it stored stands the
        /// color the shell had in the picture then. The pictures are others
        /// now. They have the colors of the real controllers and show dark
        /// ones lighter, and of the colors of then, shown the same way, the
        /// same one is the nearest to each.</summary>
        [Theory]
        [InlineData("DS4", "JetBlack #1C1917, GlacierWhite #E1E2E4, Gold #D1C57D, MagmaRed #98302D, MidnightBlue #203353")]
        [InlineData("DUALSENSEEDGE", "White #EBEEF0, Midnight #232529, CosmicRed #AA1450, GalacticPurple #493199, NovaPink #D94E9A, StarlightBlue #6DBAF0")]
        [InlineData("DualSense", "White #EBEEF0, Midnight #232529, CosmicRed #AA1450, GalacticPurple #493199, NovaPink #D94E9A, StarlightBlue #6DBAF0")]
        [InlineData("XBOX360", "White #F2F2F2, Black #1A1A1A")]
        [InlineData("XBOXONE", "Robot #F2F2F2, Carbon #1A1A1A, ShockBlue #099FF8, PulseRed #AB3F45")]
        [InlineData("XBOXSERIES", "Robot #F2F2F2, Carbon #1A1A1A, ElectricVolt #D4EE64, ShockBlue #1D4388, PulseRed #A31307, DeepPink #CC5276")]
        public void AColorThatPadForge71StoredIsTheColorItWas(string folder, string stored) => With(_ =>
        {
            var then = stored.Split(", ").Select(pair => pair.Split(' ')).ToDictionary(pair => pair[0], pair =>
            {
                var color = (Color)ColorConverter.ConvertFromString(pair[1]);
                return FlatPicture.Lift(new Vector3(color.R, color.G, color.B));
            });
            string path = StagePictures.BasePath(folder);
            var on = Showing(path, ShellRegions.Shell);
            Assert.True(on.Count > 50_000, on.Count + " pixels of shell");
            foreach (string id in then.Keys)
            {
                var pixels = Pixels(FlatPicture.Load(FlatPicture.PathIn(path, id)));
                int Middle(int channel) => on.Select(p => (int)pixels[p.At * 4 + channel]).Order().ElementAt(on.Count / 2);
                var now = new Vector3(Middle(2), Middle(1), Middle(0));
                Assert.Equal((folder, id), (folder, then.MinBy(color => Vector3.Distance(now, color.Value)).Key));
                // The list has it as well, and picks the same picture.
                string drawn = ColorwayChoices.DrawnId(folder, id);
                var line = ColorwayChoices.Picked(ColorwayChoices.For2D(ColorwayChoices.FamilyOf(folder), folder), drawn);
                Assert.Equal((id, FlatPicture.PathIn(path, id)), (id, FlatPicture.PathIn(path, line.Id)));
            }
        });

        /// <summary>The pixels of a picture that show one region and nothing
        /// else, without its dark outline, each with the step of its
        /// paint.</summary>
        private static List<(int At, float Step)> Showing(string path, string region)
        {
            string name = Path.ChangeExtension(path, null);
            var paints = FlatArt.Of(StagePictures.FolderOf(path)).PaintsOf(Path.GetFileName(name));
            var sheet = new FlatArt.Sheet(name, 1);
            var shares = sheet.Shares.Value.Pixels.ToArray();
            sheet.Free();
            return Enumerable.Range(0, shares.Length).Where(i => shares[i] >> 24 == 255 && (shares[i] & 255) == 255)
                .Select(i => (At: i, Paint: paints[shares[i] >> 16 & 255])).Where(p => p.Paint.Region == ShellRegions.IndexOf(region) && p.Paint.Step > -0.5f)
                .Select(p => (p.At, p.Paint.Step)).ToList();
        }

        /// <summary>The DualSense Edge shows four colors of the DualSense,
        /// which has no grips. They stayed white in each of the four, and have
        /// the shell's color now (2027-01-02).</summary>
        [Fact]
        public void TheGripsOfTheEdgeHaveAColorOfTheDualSenseToo() => With(_ =>
        {
            string path = StagePictures.BasePath("DUALSENSEEDGE");
            var grips = Showing(path, ShellRegions.Grips);
            Assert.True(grips.Count > 10_000, grips.Count + " pixels of grips");
            foreach (string look in new[] { "CosmicRed", "GalacticPurple", "NovaPink", "StarlightBlue" })
            {
                var color = FlatPicture.ShellOf("DualSenseEdge", look).Colors[ShellRegions.Shell];
                var shell = FlatPicture.Lift(new Vector3(color.R, color.G, color.B));
                var pixels = Pixels(FlatPicture.Load(FlatPicture.PathIn(path, look)));
                Assert.All(grips, p =>
                {
                    for (int c = 0; c < 3; c++) Assert.InRange(pixels[p.At * 4 + c] - shell[2 - c] * (1 + p.Step), -1, 1);
                });
            }
        });

        /// <summary>The looks the models bring as textures of their own have
        /// a recipe for the flat picture each, but for the one look that the
        /// files show. A recipe names regions PadForge knows.</summary>
        [Fact]
        public void EveryLookOfAModelsOwnHasARecipe() => With(_ =>
        {
            const string Prefix = "PadForge.FlatLooks.";
            var left = typeof(ShellCatalog).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToHashSet();
            foreach (var (family, looks, shown) in new[]
            {
                ("XboxSeries", ControllerModelXboxSeries.AppearanceIds, "Robot"),
                ("DS4", ControllerModelDS4.AppearanceIds, "JetBlack"),
                ("DualSense", ControllerModelDualSense.AppearanceIds, "White"),
            })
                foreach (string look in looks)
                {
                    string said = family + " " + look;
                    var recipe = FlatPicture.ShellOf(family, look);
                    Assert.Equal(look != shown, ShellCatalog.HasFlatLook(family, look));
                    if (look == shown)
                    {
                        Assert.Null(recipe);
                        continue;
                    }
                    Assert.True(left.Remove(Prefix + family + "." + look + ShellFile.Extension), said);
                    Assert.True(recipe != null, said);
                    Assert.Equal((family, look, ShellFault.None), (recipe.Family, recipe.Id, recipe.Fault));
                    Assert.All(recipe.Colors.Keys, region => Assert.True(ShellRegions.IndexOf(region) > 0, said + " " + region));
                    Assert.All(recipe.Front?.On ?? Array.Empty<string>(), region => Assert.True(ShellRegions.IndexOf(region) > 0, said + " " + region));
                    Assert.True(FlatPicture.Small("atlas", "front.png", family, look, 8) != null, said);
                }
            Assert.Empty(left);
        });
    }
}
