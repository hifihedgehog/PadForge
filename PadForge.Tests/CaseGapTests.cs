using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The gaps in the cases of the first Steam Controller and the Steam
    /// Deck. Through them one sees the inside of the case, and the edges
    /// beside them are rounded in rows as thin as hairs. With a front and a
    /// back in two colors each of these took one of the two, so a light back
    /// shone as dots and lines through a dark front, and a light front
    /// through a dark back. The inside is a part of its own that no shell
    /// paints.
    /// </summary>
    [Collection("StagePictureStatics")]
    public class CaseGapTests
    {
        private const int Wide = 1200, High = 800;

        /// <summary>From how many pixels on a group is no speck, but a part
        /// of the other half that one sees past the edge.</summary>
        private const int Speck = 40;

        // The whole controller or a place and a width in millimeters, the side
        // the camera stands on, and the most specks there.
        [Theory]
        // The gaps around the buttons of the first Steam Controller.
        [InlineData("SteamController", null, 0, 30, 0, 10)]
        [InlineData("SteamController", null, 0, -30, 20, 12)]
        // The seam between a bumper and the front shell.
        [InlineData("SteamController", "-60,-9,33", 24, 60, 30, 5)]
        [InlineData("SteamController", "-60,-9,33", 24, 75, 10, 15)]
        [InlineData("SteamController", "60,-9,33", 24, -60, 30, 5)]
        // The seam between the two shells on a grip.
        [InlineData("SteamController", "-80,2,-35", 24, 60, 10, 5)]
        [InlineData("SteamController", "-80,2,-35", 24, 120, 10, 3)]
        // An opening of the Steam Deck for a bumper and a trigger.
        [InlineData("SteamDeck", "-125,20,46", 60, 180, 0, 10)]
        [InlineData("SteamDeck", "-125,20,46", 60, 180, 30, 10)]
        [InlineData("SteamDeck", "-125,20,46", 60, 150, 10, 5)]
        // The speakers of the Steam Deck, seen along its front.
        [InlineData("SteamDeck", null, 0, 0, 80, 8)]
        // The keys, the sticks and the seams of the first Switch Pro
        // Controller, from the front, from behind and along its top edge.
        // From an angle a speck or two of the border between front and back
        // lies on the outline or in the gap beside ZL. From above that border
        // runs along the outline at both ends.
        [InlineData("SwitchPro", null, 0, 0, 0, 0)]
        [InlineData("SwitchPro", null, 0, 35, 20, 3)]
        [InlineData("SwitchPro", null, 0, -35, -20, 3)]
        [InlineData("SwitchPro", null, 0, 180, 0, 0)]
        [InlineData("SwitchPro", null, 0, 150, 25, 3)]
        [InlineData("SwitchPro", "0,0,48", 130, 0, 65, 15)]
        public void TheOtherHalfDoesNotShowThroughAGap(string family, string place, double width, double turn, double down, int most)
            => ShellTests.RunSta(() =>
        {
            int specks = Groups(OtherHalf(family, place, width, turn, down)).Count(size => size <= Speck);
            Assert.True(specks <= most, $"{family} at {place ?? "its middle"} from {turn} degrees and {down} above: the other half shows in {specks} specks");
        });

        /// <summary>From straight ahead the back of the first Steam Controller
        /// shows nowhere, and around its touchpads from no side: behind those
        /// gaps are the arms of the two paddles and the grooves beside
        /// them.</summary>
        [Theory]
        [InlineData(null, 0, 0, 0)]
        [InlineData("-38,-18,8", 50, 0, 0)]
        [InlineData("38,-18,8", 50, 0, 0)]
        [InlineData("-38,-18,8", 50, 0, 20)]
        [InlineData("38,-18,8", 50, 0, 20)]
        [InlineData("-38,-18,8", 50, 30, 20)]
        [InlineData("38,-18,8", 50, -30, 20)]
        public void TheBackDoesNotShowAroundTheTouchpads(string place, double width, double turn, double down) => ShellTests.RunSta(()
            => Assert.Equal(0, OtherHalf("SteamController", place, width, turn, down).Count(shown => shown)));

        /// <summary>The shell of the Steam Deck curves back at the outer end
        /// of the directional pad, and the dark face around the pad goes with
        /// it. It was level, the walls of the opening were missing, and one
        /// looked under it into the case. On the other side are the letter
        /// buttons.</summary>
        [Theory]
        [InlineData("-143,1,42")]
        [InlineData("143,1,42")]
        public void TheBackDoesNotShowBesideTheDirectionalPad(string place) => ShellTests.RunSta(()
            => Assert.InRange(OtherHalf("SteamDeck", place, 12, 0, 80).Count(shown => shown), 0, 10));

        /// <summary>The groove beside a paddle on the back of the first Steam
        /// Controller has a floor. One saw the ground through it and through
        /// the gap around a touchpad, and under the dark face around the
        /// Steam Deck's directional pad.</summary>
        [Theory]
        [InlineData("SteamController", "-42,25,-15", 60, 180, 0)]
        [InlineData("SteamController", "42,25,-15", 60, 180, 0)]
        [InlineData("SteamDeck", "-142,1,41", 14, -60, 10)]
        [InlineData("SwitchPro", "0,-10,10", 160, 0, 0)]
        [InlineData("SwitchPro", "0,0,40", 160, 0, 60)]
        [InlineData("SwitchPro", "0,0,40", 160, 180, 50)]
        [InlineData("SwitchPro", "0,0,-15", 160, 0, -60)]
        public void TheGroundDoesNotShowThroughTheModel(string family, string place, double width, double turn, double down) => ShellTests.RunSta(() =>
        {
            var ground = Picture(family, "#000000", "#000000", place, width, turn, down).Select(pixel => pixel >> 24 < 128).ToArray();
            Assert.DoesNotContain(Groups(ground), size => size < 1000);
        });

        /// <summary>The two openings of the Steam Deck for its bumpers and
        /// triggers are each other's mirror image, and so is what shows of
        /// the back through them. The right one's edge was a part of its own
        /// that belonged to the back as a whole.</summary>
        [Fact]
        public void TheDecksTwoOpeningsShowTheSameOfTheBack() => ShellTests.RunSta(() =>
        {
            int left = OtherHalf("SteamDeck", "-125,20,46", 60, 0, 37.5).Count(shown => shown);
            int right = OtherHalf("SteamDeck", "125,20,46", 60, 0, 37.5).Count(shown => shown);
            Assert.InRange(right, left * 0.8, left * 1.2);
        });

        /// <summary>The inside keeps the color of the black case, whatever a
        /// shell gives every region and wherever its pictures lie.</summary>
        [Theory]
        [InlineData("SteamController")]
        [InlineData("SteamDeck")]
        public void NoShellPaintsTheInside(string family) => ShellTests.RunSta(() =>
        {
            var inside = ControllerModelBase.MeshesOf(ShellAtlasMap.Of(family).Folder, "MainBody-Inside").Children.OfType<GeometryModel3D>().Single().Geometry;
            var shell = new ShellDefinition
            {
                Id = "file:test",
                Family = family,
                Name = "Test",
                Colors = ShellRegions.Names.Skip(1).ToDictionary(name => name, _ => Colors.White),
                Gloss = 1,
            };
            using var worn = ShellTests.Worn(shell, family);
            var part = ShellTests.Geometry(worn.model3DGroup).Single(geometry => ReferenceEquals(geometry.Geometry, inside));
            foreach (var material in new[] { part.Material, part.BackMaterial })
                Assert.Equal(ShellAtlasMap.Of(family).Own, ((SolidColorBrush)((DiffuseMaterial)material).Brush).Color);
        });

        /// <summary>The pixels in which the half on the other side of the
        /// controller shows: the picture changes there when that half is
        /// white in place of black.</summary>
        private static bool[] OtherHalf(string family, string place, double width, double turn, double down)
        {
            bool fromBehind = Math.Abs(turn) > 90;
            var black = Picture(family, "#000000", "#000000", place, width, turn, down);
            var two = Picture(family, fromBehind ? "#FFFFFF" : "#000000", fromBehind ? "#000000" : "#FFFFFF", place, width, turn, down);
            return black.Zip(two, (one, both) => Math.Abs((int)(one & 255) - (int)(both & 255)) > 30).ToArray();
        }

        /// <summary>The picture of a model in two colors in even
        /// light.</summary>
        private static uint[] Picture(string family, string front, string back, string place, double width, double turn, double down)
        {
            var shell = new ShellDefinition
            {
                Id = "file:test",
                Family = family,
                Name = "Test",
                Colors = new Dictionary<string, Color>
                {
                    ["shell"] = (Color)ColorConverter.ConvertFromString(front),
                    ["back"] = (Color)ColorConverter.ConvertFromString(back),
                },
            };
            using var model = ShellTests.Worn(shell, family);
            var box = model.model3DGroup.Bounds;
            double across = new Vector3D(box.SizeX, box.SizeY, box.SizeZ).Length, away = across * 1.6;
            double around = turn * Math.PI / 180, tilt = down * Math.PI / 180;
            var gaze = new Vector3D(Math.Sin(around) * Math.Cos(tilt), Math.Cos(around) * Math.Cos(tilt), -Math.Sin(tilt));
            var middle = place == null ? new Point3D(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2) : Point3D.Parse(place);
            var shown = new ModelVisual3D { Content = model.model3DGroup };
            var view = new Viewport3D
            {
                Width = Wide,
                Height = High,
                Camera = new PerspectiveCamera(middle - gaze * away, gaze, new Vector3D(0, 0, 1), 2 * Math.Atan((place == null ? across : width) / 2 / away) * 180 / Math.PI),
                Children = { new ModelVisual3D { Content = new AmbientLight(Colors.White) }, shown },
            };
            view.Measure(new Size(Wide, High));
            view.Arrange(new Rect(0, 0, Wide, High));
            view.UpdateLayout();
            var bitmap = SceneDevice.Draw(view, Wide, High);
            shown.Content = null;
            var pixels = new uint[Wide * High];
            bitmap.CopyPixels(pixels, Wide * 4, 0);
            return pixels;
        }

        /// <summary>The sizes of the groups of pixels that touch.</summary>
        private static List<int> Groups(bool[] pixels)
        {
            var sizes = new List<int>();
            var left = (bool[])pixels.Clone();
            var next = new Stack<int>();
            for (int start = 0; start < left.Length; start++)
            {
                if (!left[start]) continue;
                int size = 0;
                left[start] = false;
                next.Push(start);
                while (next.TryPop(out int at))
                {
                    size++;
                    for (int y = Math.Max(0, at / Wide - 1); y <= Math.Min(High - 1, at / Wide + 1); y++)
                        for (int x = Math.Max(0, at % Wide - 1); x <= Math.Min(Wide - 1, at % Wide + 1); x++)
                            if (left[y * Wide + x])
                            {
                                left[y * Wide + x] = false;
                                next.Push(y * Wide + x);
                            }
                }
                sizes.Add(size);
            }
            return sizes;
        }
    }
}
