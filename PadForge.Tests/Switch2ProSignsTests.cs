using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The signs of the Switch 2 Pro Controller's model.
    ///
    /// <para>The model shipped without the logo between minus and plus and
    /// without the print on its back, its letters and arrows were a few
    /// texels wide in the atlas and nearly twice as heavy as the real print,
    /// its C was thin, and its sunken signs were dark red or as white as the
    /// triggers they are in. tools/switch2_pro_signs.py makes the print as
    /// meshes and gives the sunken signs their colors. Each sign is read back
    /// out of the loaded model here as a small picture, so one that is
    /// mirrored, upside down, missing or on the wrong button fails and shows
    /// what it found.</para>
    /// </summary>
    public class Switch2ProSignsTests
    {
        /// <summary>The logo as it looks from the front.</summary>
        private static readonly string[] Logo =
        {
            ".................................................#######..........",
            ".....############...##########................#############.......",
            "...##############...###########.............################......",
            "..#####.......###...############...........##################.....",
            ".####.........###...#############.........####################....",
            ".###..........###...##############......#######################...",
            "####..........###...##############.....#########################..",
            "###...........###...##############.....#########################..",
            "###...#####...###...##############......#########......##########.",
            "###...######..###...###############......######..........########.",
            "###..#######..###...###############.......####...........########.",
            "###..#######..###...###############........##............########.",
            "###...#####...###...###############......................########.",
            "###....####...###...###############......................########.",
            "###...........###...###############......................########.",
            "###...........###...###############.....................########..",
            "###...........###...#####....######....................#########..",
            "###...........###...####......#####...................##########..",
            "###...........###...####......#####..................##########...",
            "###...........###...###.......#####.................##########....",
            "###...........###...####......#####...............###########.....",
            "###...........###...####......#####..............###########......",
            "###...........###...#####....######.............###########.......",
            "###...........###...###############............###########........",
            "###...........###...###############...........###########.........",
            "###...........###...###############..........###########..........",
            "###...........###...###############........############...........",
            "###...........###...##############........###########.............",
            "###...........###...##############.......#########################",
            ".###..........###...##############......##########################",
            ".####.........###...#############.......##########################",
            "..####........###...#############.......##########################",
            "...##############...############........##########################",
            "....#############...###########.........##########################",
            "......###########...#########...........##########################",
            "..................................................................",
            "..................................................................",
            "..................................................................",
            "..................................................................",
            "..................................................................",
            "..................................................................",
            "..................................................................",
            "...#...#...##...##..#....####....####....#...#....###......###....",
            "...##..#...##...##..#.....#......#.......##..#....#..#....##..#...",
            "...###.#...##...#.#.#.....#......####....###.#....#...#...#...#...",
            "...#.#.#...##...#..##.....#......#.......#.#.#....#..##...#...#...",
            "...#..##...##...#..##.....#......####....#..##....####.....####...",
            "............................................................#.....",
            "..................................................................",
            "..................................................................",
            "....######...##...##....##...##..########....######....##....##...",
            "...#######...##...###...##...##..########...########...##....##...",
            "...##........##...###...##...##.....##.....###....##...##....##...",
            "...###........##..#.#..##....##.....##.....##..........##....##...",
            "....######....##.##.##.##....##.....##.....##..........########...",
            "......#####...##.##.##.##....##.....##.....##..........########...",
            ".........##...##.##.####.....##.....##.....###.........##....##...",
            "...#.....##....###...###.....##.....##......###..###...##....##...",
            "...########....###...###.....##.....##......########...##....##...",
            "....######.....###...###.....##.....##........####.....##....##...",
        };

        /// <summary>The sign on the back, seen from behind.</summary>
        private static readonly string[] Nintendo =
        {
            ".........##################################################################################.........",
            "......########################################################################################......",
            ".....##########################################################################################.....",
            "....#####..................................................................................#####....",
            "...####......................................................................................####...",
            "..####........................................................................................####..",
            ".####.....####.....###..####................................................###...........##...####.",
            ".###......####.....###..####................................................###..........####...###.",
            ".###......#####....###..####..............###...............................###...........#.#...###.",
            "###.......#####....###..................#######.............................###..................###",
            "###.......###.##...###..####..###.####....###....######...###.####.....########...###.###........###",
            "###.......###..##..###..####..####.####...###...##...###..####..###...###..####..###...###.......###",
            "###.......###..##..###..####..###...####..###..###...####.###....###.####...###.####...###.......###",
            "###.......###...##.###..####..###...####..###..##########.###....###.####...###.####...###.......###",
            "###.......###....#.###..####..###...####..###..###........###....###.####...###.####...###.......###",
            ".###......###....#####..####..###...####..###..###...####.###....###..###...###..###...###......###.",
            ".###......###.....####..####..###...####..###...##...###..###....###..###..####..###..###.......###.",
            ".####.....###.....####..####..###...####..###....######...###....###....###.###....#####.......####.",
            "..####........................................................................................####..",
            "...####......................................................................................####...",
            "....#####..................................................................................#####....",
            ".....##########################################################################################.....",
            "......########################################################################################......",
            ".........##################################################################################.........",
        };

        /// <summary>The type line below it in three pieces: BEE-008 INPUT /,
        /// then ENTRÉE / ENTRADA, then : 5 V, the sign for direct current
        /// and FCC ID: BKEBEE008.</summary>
        private static readonly string[][] TypeLine =
        {
            new[]
            {
                "###..####.###.......#....#....##.....#.##..#.###..#..#.#####......#",
                "#.##.#....#........#.#..###..####....#.##..#.#.#..#..#...#........#",
                "#..#.#....#........#.#..#.##.#..#....#.##..#.#..#.#..#...#.......#.",
                "#..#.#....#.......##.##.#..#.#..#....#.##..#.#..#.#..#...#.......#.",
                "#.##.#....#.......#...#.#..#.###.....#.#.#.#.#..#.#..#...#.......#.",
                "####.###..###.....#...#.#..#.####....#.#.#.#.###..#..#...#......##.",
                "#..#.#....#...###.#...#.#..#.#..#....#.#.#.#.##...#..#...#......#..",
                "#..#.#....#.......##.##.#..#.#..#....#.#..##.#....#..#...#......#..",
                "#..#.#....#........#.#..#.##.#..#....#.#..##.#....#..#...#......#..",
                "#.##.#....#........#.#..###..####....#.#..##.#....####...#.....##..",
                ".##..####.###.......#....#....##.....#.#..##.#.....##....#.....#...",
            },
            new[]
            {
                "............................................................#..............",
                "......................#.....................................#...........#..",
                "####.#..#.#####.##...###.####.....#..####.#..#.#####.##.....#...##......#..",
                "#....#..#...#...#.#..#...##......#...#....#..#...#...#.##...#...#.##...##..",
                "#....#..#...#...#..#.#...##......#...#....##.#...#...#..#...##..#..#...##..",
                "#....##.#...#...#..#.#...##......#...#....##.#...#...#..#..#.#..#..#...##..",
                "#....##.#...#...#.##.#...##......#...#....##.#...#...#..#..#.#..#..##..#.#.",
                "###..##.#...#...###..###.####...#....###..##.#...#...###...#.#..#..##..#.#.",
                "#....#.##...#...#.#..#...##.....#....#....#.##...#...#.#...#.#..#..##.#..#.",
                "#....#.##...#...#.#..#...##.....#....#....#.##...#...#.#..#####.#..#..####.",
                "#....#.##...#...#.#..#...##....##....#....#.##...#...#.#..#...#.#..#..#..##",
                "#....#.##...#...#.##.#...##....#.....#....#..#...#...#..#.#...#.#.##..#...#",
                "####.#..#...#...#..#.###.####..#.....####.#..#...#...#..#.#...#.###..##...#",
            },
            new[]
            {
                "....###...#...#..............###.............#.##.........##...#..#.####.###..####.###...#....#....#..",
                "....#.....#...#..............#....###..###...#.#.##.......#.##.#..#.##...#.##.#....#....###..###..###.",
                "....#.....##..#..............#...##....#.....#.#..#.......#..#.#.#..##...#..#.#....#....#.#..#.##.#..#",
                "....#......#..#..............#...#....##.....#.#..#.......#..#.###..##...#..#.#....#...##.#..#..#.#..#",
                "#...###....#.#..######.......#...#....#......#.#...#.#....#.##.##...##...#.##.#....#...#..##.#..#.###.",
                "....#.##...#.#...............###.#....#......#.#...#......####.##...####.####.###..###.#..##.#..#.####",
                ".......#...#.#...............#...#....#......#.#..##......#..#.##...##...#..#.#....#...#..##.#..#.#..#",
                ".......#....##..####.#.......#...#....#......#.#..#.......#..#.#.#..##...#..#.#....#...##.#..#..#.#..#",
                "......##....##...............#....#....#.....#.#..#.......#..#.#.##.##...#..#.#....#....#.#..#.##.#..#",
                "#...###.....#................#....###..###...#.####..#....####.#..#.####.####.####.###..###..###..####",
                "#...........#................#...............#.##....#....##...#....####..#...####.###...#....#.......",
                "............#.........................................................................................",
                "......................................................................................................",
            },
        };

        /// <summary>The type line of the first Switch Pro Controller:
        /// HAC-013.</summary>
        private static readonly string[] FirstTypeLine =
        {
            ".........................................",
            ".........#...............................",
            ".........#........................#......",
            "#...##...##.....###.......###....##..###.",
            "#...##...##....##.#.......#.##..###..#.#.",
            "#...##...##....#..........#..#..###....##",
            "#...##..###...##.........##..#...##....##",
            "#...##..#.##..##.........##..#...##....#.",
            "######..#.##..##.........##..#...#######.",
            "#...##..#..#..##.....###.##..#...##....##",
            "#...##.#####..##.....###.##..#...##....##",
            "#...##.######.##.........##..#...##.....#",
            "#...##.#...##..#..........#.##...##....##",
            "#...##.#....#..####.......####...##..###.",
            "#...####....#....#.........##....##..##..",
        };

        /// <summary>The letters that are sunk into the triggers, seen from
        /// above, and into the grip buttons, seen from behind: the lower left
        /// corner of the picture, what is brighter than the letter, and the
        /// letter in cells of 0.2 mm.</summary>
        private static readonly Dictionary<string, (double Left, double Low, int Limit, string[] Sign)> Sunken = new()
        {
            ["LeftShoulder"] = (-40.4, -9.5, 186, new[]
            {
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".#.........",
                ".########..",
                "...........",
            }),
            ["RightShoulder"] = (38.2, -9.5, 186, new[]
            {
                "............",
                ".########...",
                ".#.......#..",
                ".#.......#..",
                ".#.......#..",
                ".#.......#..",
                ".#......##..",
                ".#######....",
                ".#....##....",
                ".#.....#....",
                ".#.....##...",
                ".#......#...",
                ".#......##..",
                ".#.......#..",
                "............",
            }),
            ["LeftTrigger"] = (-41.4, 2.3, 186, new[]
            {
                "......................",
                ".#########..#.........",
                "........#...#.........",
                ".......##...#.........",
                "......##....#.........",
                "......#.....#.........",
                ".....##.....#.........",
                "....##......#.........",
                "....#.......#.........",
                "...##.......#.........",
                "...#........#.........",
                "..#.........#.........",
                ".##.........#.........",
                ".#########..#########.",
                "......................",
            }),
            ["RightTrigger"] = (37.2, 2.3, 186, new[]
            {
                ".......................",
                "..########...########..",
                "........#....#......##.",
                ".......##....#.......#.",
                ".......#.....#.......#.",
                "......##.....#.......#.",
                ".....##......########..",
                ".....#.......######....",
                "....##.......#....#....",
                "...##........#....##...",
                "...#.........#.....#...",
                "..##.........#......#..",
                "..#..........#......#..",
                ".#########...#.......#.",
                ".......................",
            }),
            ["LeftPaddle"] = (42.6, -11.4, 24, new[]
            {
                ".......................",
                ".......##..............",
                "........##.............",
                ".........#.............",
                "..........#.........#..",
                "....##.....#.......#...",
                "...#........#.....#....",
                "..#..........#...#.....",
                ".#.......#...##.#......",
                ".#......##....##.......",
                ".#.....#..#............",
                ".#.....#...#...........",
                ".#..........#..........",
                ".#.........#...........",
                "..#........#...........",
                "..##......#............",
                "...##...##.............",
                ".....####..............",
                ".......................",
            }),
            ["RightPaddle"] = (-46.8, -11.8, 24, new[]
            {
                "......................",
                "....#####.............",
                "...##....#............",
                "..##......#...........",
                ".##........#..........",
                ".#....................",
                ".#..........#.........",
                ".#....................",
                ".#.....#.......#......",
                ".#......#.....###.....",
                ".#......##....#..#....",
                "..#.....#....#....#...",
                "...#...#....#......#..",
                "....###....##......#..",
                "..........#..#......#.",
                ".........##...#.....#.",
                "........##.....#...#..",
                "........#.......###...",
                "..............#.......",
                "..............#.......",
                "..............#.......",
                "..............#.......",
                ".............#........",
                "......................",
                "......................",
            }),
        };

        /// <summary>The letters and the arrows as they look from the
        /// front.</summary>
        private static readonly Dictionary<string, string[]> Printed = new()
        {
            ["ButtonA"] = new[]
            {
                ".......#.......",
                "......###......",
                "......#.#......",
                ".....##.##.....",
                ".....##.##.....",
                ".....#...#.....",
                "....##...##....",
                "....#.....#....",
                "...##.....##...",
                "...##.....##...",
                "...#########...",
                "..###########..",
                "..##.......##..",
                ".##.........##.",
                ".##.........##.",
                ".#...........#.",
                "##...........##",
            },
            ["ButtonB"] = new[]
            {
                "########....",
                "##########..",
                "##.......##.",
                "##.......##.",
                "##.......##.",
                "##.......##.",
                "##.......##.",
                "##....####..",
                "#########...",
                "##......###.",
                "##........##",
                "##........##",
                "##........##",
                "##........##",
                "##.......##.",
                "##########..",
                "#########...",
            },
            ["ButtonX"] = new[]
            {
                ".##.........##.",
                ".##.........##.",
                "..##.......##..",
                "...##.....##...",
                "...##.....##...",
                "....##...##....",
                ".....##.##.....",
                "......####.....",
                "......###......",
                "......###......",
                ".....##.##.....",
                ".....#...#.....",
                "....##...##....",
                "...##.....##...",
                "..##.......##..",
                "..##.......##..",
                ".##.........##.",
                "##...........##",
            },
            ["ButtonY"] = new[]
            {
                "##...........##",
                ".##.........##.",
                "..#.........#..",
                "..##.......##..",
                "...##.....##...",
                "...##.....##...",
                "....##...##....",
                ".....#...#.....",
                ".....##.##.....",
                "......###......",
                "......###......",
                ".......#.......",
                ".......#.......",
                ".......#.......",
                ".......#.......",
                ".......#.......",
                ".......#.......",
                ".......#.......",
            },
            ["DPadUp"] = new[]
            {
                "....#....",
                "...###...",
                "...###...",
                "..#####..",
                "..#####..",
                ".#######.",
                ".#######.",
                "#########",
            },
            ["DPadDown"] = new[]
            {
                "#########",
                ".#######.",
                ".#######.",
                "..#####..",
                "..#####..",
                "...###...",
                "...###...",
                "....#....",
            },
            ["DPadLeft"] = new[]
            {
                ".......#",
                ".....###",
                "...#####",
                ".#######",
                "########",
                ".#######",
                "...#####",
                ".....###",
                ".......#",
            },
            ["DPadRight"] = new[]
            {
                "#.......",
                "###.....",
                "#####...",
                "#######.",
                "########",
                "#######.",
                "#####...",
                "###.....",
                "#.......",
            },
        };

        private static readonly Color Black = Color.FromRgb(0x07, 0x07, 0x08);
        private static readonly Color LetterGray = Color.FromRgb(0xC6, 0xC8, 0xC9);
        private static readonly Color ArrowGray = Color.FromRgb(0xB4, 0xB7, 0xB9);

        /// <summary>The middle of the directional pad, and how far the
        /// middle of each arrow's height lies from it. The old arrows were
        /// half a millimeter farther out.</summary>
        private static readonly Point PadMiddle = new(-21.19, -0.90);
        private const double ArrowReach = 7.42;

        public static TheoryData<string> PrintedButtons() => new(Printed.Keys);

        private static ControllerModelBase Load() => ControllerModelBase.Create("Switch2Pro", null, true);

        /// <summary>The print on the shell is black and belongs to no
        /// button. On the front it is the logo.</summary>
        [Fact]
        public void TheShellCarriesTheLogo()
        {
            using var model = Load();
            var print = Rider(model, model.MainBody);
            Assert.Equal(Black, ColorOf(print.Material));
            Assert.False(model.ClickMap.ContainsKey(model.MainBody));
            Assert.DoesNotContain(model.ButtonMap.Values, parts => parts.Contains(model.MainBody));

            var logo = Triangles(print).Where(FacesFront).ToList();
            Same(Logo, Drawn(logo, Logo[0].Length));
            LiesOn(logo, Part(model.MainBody));
        }

        [Fact]
        public void TheBackCarriesTheNintendoSignAndTheTypeLine()
        {
            using var model = Load();
            var print = Triangles(Rider(model, model.MainBody), Behind).Where(FacesFront).ToList();
            Same(Nintendo, Drawn(print.Where(t => t[0].At.Z > 10).ToList(), Nintendo[0].Length));

            var line = print.Where(t => t[0].At.Z < 10).ToLookup(t => t.Average(c => c.At.X) switch { < -7 => 0, < 2.7 => 1, _ => 2 });
            for (int i = 0; i < TypeLine.Length; i++)
                Same(TypeLine[i], Drawn(line[i].ToList(), TypeLine[i][0].Length));
            LiesOn(print, Part(model.MainBody, Behind));
        }

        /// <summary>The first Switch Pro Controller is drawn with this model
        /// too, on its page and on Home. It has that controller's own print:
        /// the logo without the 2, as in its flat picture, and its type
        /// number under the Nintendo sign.</summary>
        [Theory]
        [InlineData("Switch2Pro", false)]
        [InlineData("SwitchPro", true)]
        public void TheFirstSwitchProCarriesItsOwnPrint(string family, bool extraControls)
        {
            using var model = ControllerModelBase.Create(family, null, extraControls);
            Assert.DoesNotContain("ButtonC", model.ButtonMap.Keys);
            var print = Rider(model, model.MainBody);
            Assert.Equal(Black, ColorOf(print.Material));

            var logo = Triangles(print).Where(FacesFront).ToList();
            LikeTheFlatPicture(Drawn(logo, 66), "2DModels/SWITCHPRO/NSwitchPro_base.png", green => green > 130, 652.5, 112.1, 169.5, 181.0, 80);
            LiesOn(logo, Part(model.MainBody));

            var behind = Triangles(print, Behind).Where(FacesFront).ToList();
            Same(Nintendo, Drawn(behind.Where(t => t[0].At.Z > 10).ToList(), Nintendo[0].Length));
            Same(FirstTypeLine, Drawn(behind.Where(t => t[0].At.Z < 10).ToList(), FirstTypeLine[0].Length));
            LiesOn(behind, Part(model.MainBody, Behind));
        }

        /// <summary>A letter or an arrow is part of its own button's group,
        /// so it moves and lights with it and passes its clicks on. It has
        /// the print's gray, not white.</summary>
        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheButtonCarriesItsOwnSign(string button)
        {
            using var model = Load();
            var host = Assert.Single(model.ButtonMap[button]);
            var sign = Rider(model, host);
            Assert.Equal(button, model.ClickMap[host]);
            Assert.Equal(button.StartsWith("DPad", StringComparison.Ordinal) ? ArrowGray : LetterGray, ColorOf(sign.Material));

            Same(Printed[button], Drawn(Triangles(sign), Printed[button][0].Length));
            LiesOn(Triangles(sign), Part(host));
        }

        [Theory]
        [InlineData("DPadUp", 0, 1)]
        [InlineData("DPadDown", 0, -1)]
        [InlineData("DPadLeft", -1, 0)]
        [InlineData("DPadRight", 1, 0)]
        public void TheArrowLiesAtItsPlace(string button, int right, int up)
        {
            using var model = Load();
            var box = Rider(model, model.ButtonMap[button][0]).Bounds;
            var middle = new Point(box.X + box.SizeX / 2, box.Z + box.SizeZ / 2);
            Assert.InRange((middle - (PadMiddle + ArrowReach * new Vector(right, up))).Length, 0, 0.1);
        }

        /// <summary>The signs that are sunk into the buttons are black: a
        /// place on each stroke, and beside it the button's own dark
        /// gray.</summary>
        [Theory]
        [InlineData("ButtonBack", -17.56, 31.42, -17.56, 32.60)]
        [InlineData("ButtonStart", 17.77, 30.40, 18.60, 30.40)]
        [InlineData("ButtonStart", 16.60, 31.42, 16.60, 32.40)]
        [InlineData("ButtonGuide", 8.95, 21.20, 8.95, 19.65)]
        [InlineData("ButtonC", -1.15, -12.05, 0.20, -12.05)]
        [InlineData("ButtonC", 0.20, -10.70, 1.55, -12.05)]
        [InlineData("ButtonC", 0.20, -13.40, 2.40, -12.05)]
        public void TheSunkenSignIsBlack(string button, double x, double z, double besideX, double besideZ)
        {
            using var model = Load();
            var part = Assert.Single(model.ButtonMap[button]);
            var sign = ColorAt(model, part, x, z);
            Assert.InRange(Math.Max(sign.R, Math.Max(sign.G, sign.B)), 0, 14);
            var beside = ColorAt(model, part, besideX, besideZ);
            Assert.InRange(Math.Min(beside.R, Math.Min(beside.G, beside.B)), 24, 60);
        }

        public static TheoryData<string> SunkenButtons() => new(Sunken.Keys);

        /// <summary>L, R, ZL, ZR, GL and GR are darker than what they are
        /// sunk into.</summary>
        [Theory]
        [MemberData(nameof(SunkenButtons))]
        public void TheSunkenLettersCanBeRead(string button)
        {
            using var model = Load();
            var part = model.ClickMap.Single(p => p.Value == button).Key;
            var (left, low, limit, sign) = Sunken[button];
            Func<Point3D, Point3D> seen = button.EndsWith("Paddle", StringComparison.Ordinal) ? Behind : Above;
            Same(sign, sign.Select((row, up) => string.Concat(row.Select((_, right) =>
                Brightest(ColorAt(model, part, left + (right + 0.5) * 0.2, low + (sign.Length - up - 0.5) * 0.2, seen)) < limit ? '#' : '.')))
                .ToArray());
        }

        /// <summary>The plate, the bumpers and the triggers are light gray.
        /// They were pure white, which left no room for light and
        /// shade.</summary>
        [Theory]
        [InlineData(0, 3.5)]
        [InlineData(0, 8)]
        [InlineData(-41, -8)]
        [InlineData(41.2, -8)]
        [InlineData(-41.8, 4)]
        [InlineData(42.4, 4)]
        public void TheTopEdgeIsLightGray(double x, double y)
        {
            using var model = Load();
            var color = SeenFromAbove(model, x, y);
            Assert.InRange(color.R, 196, 212);
            Assert.InRange(color.B - color.R, 0, 10);
        }

        /// <summary>The port is a black hole with a dark gray tongue. A strip
        /// inside the shell showed on its floor.</summary>
        [Fact]
        public void ThePortIsABlackHole()
        {
            using var model = Load();
            foreach (var (x, y) in new[] { (0.0, -1.0), (0.0, 0.7), (-4.0, -0.17), (4.0, -0.17) })
                Assert.InRange(Brightest(SeenFromAbove(model, x, y)), 0, 18);
            Assert.InRange(Brightest(SeenFromAbove(model, 0, -0.17)), 40, 62);
        }

        /// <summary>The lamps that are off are gray: the three beside the one
        /// of player 1, and the one beside the port.</summary>
        [Theory]
        [InlineData(-1.92, -8, 0x5D, 0x62, 0x66)]
        [InlineData(1.92, -8, 0x5D, 0x62, 0x66)]
        [InlineData(5.86, -8, 0x5D, 0x62, 0x66)]
        [InlineData(11.01, -0.17, 0x54, 0x58, 0x5C)]
        public void TheLampThatIsOffIsGray(double x, double y, int r, int g, int b)
        {
            using var model = Load();
            var color = SeenFromAbove(model, x, y);
            Assert.InRange(color.R - r, -4, 4);
            Assert.InRange(color.G - g, -4, 4);
            Assert.InRange(color.B - b, -4, 4);
        }

        /// <summary>The light dome below a stick is one smooth gray, without
        /// the grain and the smudge it had, and goes into the shadow of the
        /// well toward its rim.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheDomeBelowTheStickIsSmooth(bool right)
        {
            using var model = Load();
            var dome = right ? model.RightThumb : model.LeftThumb;
            var box = dome.Bounds;
            List<int> Around(double r) => Enumerable.Range(0, 24).Select(i => i * Math.PI / 12).Select(a => (int)ColorAt(model, dome,
                box.X + box.SizeX / 2 + r * Math.Cos(a), box.Z + box.SizeZ / 2 + r * Math.Sin(a)).G).ToList();

            var light = new[] { 4.0, 5.0, 6.0, 7.0 }.SelectMany(Around).ToList();
            Assert.InRange(light.Min(), 200, 218);
            Assert.InRange(light.Max() - light.Min(), 0, 6);
            Assert.All(Around(9.2), g => Assert.InRange(g, 104, 126));
        }

        /// <summary>The flat picture shows the same logo as the model, not
        /// the first Switch's, and as black as it is there.</summary>
        [Fact]
        public void TheFlatPictureShowsTheSameLogo()
        {
            using var model = Load();
            StandsInTheFlatPicture(Logo, Triangles(Rider(model, model.MainBody)).Where(FacesFront), green => green < 37, 80);
        }

        /// <summary>Its letters and arrows are the model's too, in light
        /// gray.</summary>
        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheFlatPictureShowsTheSameLettersAndArrows(string button)
        {
            using var model = Load();
            var sign = Printed[button];
            StandsInTheFlatPicture(sign, Triangles(Rider(model, model.ButtonMap[button][0])), green => green > 140, sign.Length * sign[0].Length / 20);
        }

        /// <summary>The picture is the model seen from the front, so a sign
        /// stands in it where it lies on the model: the model's zero point is
        /// at 918, 582, and a millimeter takes 9.6 pixels.</summary>
        private static void StandsInTheFlatPicture(string[] sign, IEnumerable<Corner[]> part, Func<double, bool> printed, int either)
        {
            var at = part.SelectMany(t => t).Select(c => c.At).ToList();
            double left = at.Min(p => p.X), right = at.Max(p => p.X), low = at.Min(p => p.Z), high = at.Max(p => p.Z);
            LikeTheFlatPicture(sign, "2DModels/SWITCH2PRO/NSwitch2Pro_base.png", printed,
                918 + 9.6 * left, 582 - 9.6 * high, 9.6 * (right - left), 9.6 * (high - low), either);
        }

        /// <summary>The picture's tone at the middle of each cell, blended
        /// from the four pixels around it, is the sign's where the sign lies
        /// and not beside it. Cells on an edge may fall either way, as many
        /// as given.</summary>
        private static void LikeTheFlatPicture(string[] sign, string file, Func<double, bool> printed,
            double left, double top, double wide, double high, int either)
        {
            var picture = new FormatConvertedBitmap(EmbeddedBitmaps.Load(file), PixelFormats.Bgra32, null, 0);
            double Green(double x, double y)
            {
                var four = new byte[16];
                picture.CopyPixels(new Int32Rect((int)x, (int)y, 2, 2), four, 8, 0);
                double u = x % 1, v = y % 1;
                return (four[1] * (1 - u) + four[5] * u) * (1 - v) + (four[9] * (1 - u) + four[13] * u) * v;
            }
            var found = sign.Select((row, down) => string.Concat(row.Select((_, right) =>
                printed(Green(left + (right + 0.5) * wide / row.Length - 0.5, top + (down + 0.5) * high / sign.Length - 0.5)) ? '#' : '.'))).ToArray();
            int off = sign.Zip(found, (a, b) => a.Zip(b, (c, d) => c == d ? 0 : 1).Sum()).Sum();
            Assert.True(off <= either, $"{off} cells differ\nexpected\n" + string.Join("\n", sign) + "\nfound\n" + string.Join("\n", found));
        }

        /// <summary>The old letters and arrows are gone from the picture, so
        /// none looks out from under the new ones.</summary>
        [Theory]
        [MemberData(nameof(PrintedButtons))]
        public void TheOldSignIsPaintedOver(string button)
        {
            using var model = Load();
            var host = model.ButtonMap[button][0];
            var box = Rider(model, host).Bounds;
            for (double x = box.X - 0.8; x <= box.X + box.SizeX + 0.8; x += 0.1)
                for (double z = box.Z - 0.8; z <= box.Z + box.SizeZ + 0.8; z += 0.1)
                {
                    var color = ColorAt(model, host, x, z);
                    Assert.True(color.R < 60 && color.G < 60 && color.B < 60, $"{color} at {x:F1}, {z:F1} on {button}");
                }
        }

        // ── Reading a model ─────────────────────────────

        private static GeometryModel3D Rider(ControllerModelBase model, Model3DGroup host)
            => Assert.Single(host.Children.OfType<GeometryModel3D>(), model.RiderDecals.Contains);

        /// <summary>The part itself, without what is printed on it.</summary>
        private static List<Corner[]> Part(Model3DGroup host, Func<Point3D, Point3D> seen = null) => Triangles((GeometryModel3D)host.Children[0], seen);

        // What faces the front is what one sees. These turn the model so that
        // its back or its top edge does.
        private static Point3D Behind(Point3D p) => new(-p.X, -p.Y, p.Z);
        private static Point3D Above(Point3D p) => new(p.X, -p.Z, p.Y);

        private static Color ColorOf(Material material) => ((SolidColorBrush)((DiffuseMaterial)material).Brush).Color;

        private readonly record struct Corner(Point3D At, Point Place);

        private static int Brightest(Color color) => Math.Max(color.R, Math.Max(color.G, color.B));

        private static List<Corner[]> Triangles(GeometryModel3D geometry, Func<Point3D, Point3D> seen = null)
        {
            var mesh = (MeshGeometry3D)geometry.Geometry;
            var places = mesh.TextureCoordinates;
            var points = mesh.Positions.Select(p => seen == null ? p : seen(p)).ToArray();
            var corners = mesh.TriangleIndices.Select(i => new Corner(points[i], i < places.Count ? places[i] : default)).ToArray();
            return corners.Chunk(3).ToList();
        }

        private static Vector3D Normal(Corner[] t) => Vector3D.CrossProduct(t[1].At - t[0].At, t[2].At - t[0].At);

        private static bool FacesFront(Corner[] t) => Normal(t).Y < 0;

        /// <summary>The shares of a triangle's corners in a place on the
        /// front, or null when the place lies beside it.</summary>
        private static double[] Shares(Corner[] t, double x, double z, double slack)
        {
            Point3D a = t[0].At, b = t[1].At, c = t[2].At;
            double size = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
            if (Math.Abs(size) < 1e-9) return null;
            double v = ((x - a.X) * (c.Z - a.Z) - (c.X - a.X) * (z - a.Z)) / size;
            double w = ((b.X - a.X) * (z - a.Z) - (x - a.X) * (b.Z - a.Z)) / size;
            return v < -slack || w < -slack || v + w > 1 + slack ? null : new[] { 1 - v - w, v, w };
        }

        /// <summary>The frontmost triangle at a place on the front, and how
        /// far back its surface lies there.</summary>
        private static (Corner[] Triangle, double[] Shares, double Y) Front(List<Corner[]> part, double x, double z)
        {
            (Corner[], double[], double Y) front = (null, null, double.PositiveInfinity);
            foreach (var t in part)
                if (Shares(t, x, z, 1e-4) is { } s && s[0] * t[0].At.Y + s[1] * t[1].At.Y + s[2] * t[2].At.Y is var y && y < front.Y)
                    front = (t, s, y);
            Assert.True(front.Y < double.PositiveInfinity, $"nothing lies at {x:F2}, {z:F2}");
            return front;
        }

        /// <summary>The atlas color a part shows at a place on the front, or
        /// on the side that is turned there.</summary>
        private static Color ColorAt(ControllerModelBase model, Model3DGroup part, double x, double z, Func<Point3D, Point3D> seen = null)
        {
            var (t, s, _) = Front(Near(Part(part, seen), x, z), x, z);
            return ColorOf(model.DefaultMaterials[part], t, s);
        }

        private static Color ColorOf(Material material, Corner[] t, double[] s)
        {
            if (((DiffuseMaterial)material).Brush is not ImageBrush brush) return ColorOf(material);
            var picture = (BitmapSource)brush.ImageSource;
            int Texel(double share, int size) => Math.Clamp((int)(share * size), 0, size - 1);
            var pixel = new byte[4];
            new FormatConvertedBitmap(new CroppedBitmap(picture, new Int32Rect(
                Texel(s[0] * t[0].Place.X + s[1] * t[1].Place.X + s[2] * t[2].Place.X, picture.PixelWidth),
                Texel(s[0] * t[0].Place.Y + s[1] * t[1].Place.Y + s[2] * t[2].Place.Y, picture.PixelHeight), 1, 1)),
                PixelFormats.Bgra32, null, 0).CopyPixels(pixel, 4, 0);
            return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
        }

        /// <summary>The color one sees at a place from above: the highest
        /// surface of the whole model there.</summary>
        private static Color SeenFromAbove(ControllerModelBase model, double x, double y)
        {
            var (t, s, _, material) = model.model3DGroup.Children.OfType<Model3DGroup>()
                .SelectMany(part => part.Children.OfType<GeometryModel3D>())
                .Where(geometry => geometry.Bounds is var b && b.X <= x && b.X + b.SizeX >= x && b.Y <= y && b.Y + b.SizeY >= y)
                .Select(geometry => (Near(Triangles(geometry, Above), x, y), geometry.Material))
                .Where(found => found.Item1.Any(t => Shares(t, x, y, 1e-4) != null))
                .Select(found => Front(found.Item1, x, y) is var (t, s, height) ? (t, s, height, found.Material) : default)
                .MinBy(found => found.height);
            return ColorOf(material, t, s);
        }

        private static List<Corner[]> Near(List<Corner[]> part, double x, double z)
            => part.Where(t => t.Min(c => c.At.X) <= x + 0.01 && t.Max(c => c.At.X) >= x - 0.01
                            && t.Min(c => c.At.Z) <= z + 0.01 && t.Max(c => c.At.Z) >= z - 0.01).ToList();

        /// <summary>A sign as rows of cells, top row first: # where the
        /// middle of a cell is inside it.</summary>
        private static string[] Drawn(List<Corner[]> sign, int across)
        {
            var all = sign.SelectMany(t => t).Select(c => c.At).ToList();
            double left = all.Min(p => p.X), right = all.Max(p => p.X), low = all.Min(p => p.Z), high = all.Max(p => p.Z);
            double cell = (right - left) / across;
            int rows = (int)Math.Round((high - low) / cell);
            return Enumerable.Range(0, rows).Select(row => string.Concat(Enumerable.Range(0, across).Select(column =>
            {
                double x = left + (column + 0.5) * cell, z = high - (row + 0.5) * (high - low) / rows;
                return sign.Any(t => Shares(t, x, z, 1e-4) != null) ? '#' : '.';
            }))).ToArray();
        }

        private static void Same(string[] expected, string[] actual)
            => Assert.True(expected.SequenceEqual(actual),
                "expected\n" + string.Join("\n", expected) + "\nfound\n" + string.Join("\n", actual));

        /// <summary>Each piece of a sign faces the front and stands about
        /// 0.08 mm above the part behind it.</summary>
        private static void LiesOn(List<Corner[]> sign, List<Corner[]> part)
        {
            Assert.All(sign, t => Assert.True(FacesFront(t), "a piece of the sign faces away"));
            var behind = part.Where(FacesFront).ToList();
            foreach (var at in sign.SelectMany(t => t).Select(c => c.At).Distinct())
                Assert.InRange(Front(Near(behind, at.X, at.Z), at.X, at.Z).Y - at.Y, 0.04, 0.12);
        }
    }
}
