using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Models2D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The 2D preview of the three Valve pads.
    ///
    /// <para>Every case here is a defect the owner reported on 2026-08-29,
    /// in one sitting: triggers, pads and rear paddles that showed no hover
    /// highlight; a 2026 layout with no bumpers, triggers or grips at all; a
    /// 2015 layout with no d-pad and no right stick; and touch dots that drew
    /// themselves off the pad they happened on. They share one root, which is
    /// that a control the front art does not draw was left out of the layout
    /// instead of being drawn some other way.</para></summary>
    public class ValvePreview2DTests
    {
        private static readonly (string Model, string Folder, OverlayElement[] Overlays)[] Valve =
        {
            ("STEAMDECK", "STEAMDECK", SteamDeckLayout.Overlays),
            ("STEAMCONTROLLER", "STEAMCONTROLLER", SteamControllerLayout.Overlays),
            ("STEAMCONTROLLER2", "STEAMCONTROLLER2", SteamController2Layout.Overlays),
        };

        private static string RepoText(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
        }

        private static (double R, double G, double B) MeanColor(string resourcePath)
        {
            var bmp = EmbeddedBitmaps.Load(resourcePath);
            Assert.NotNull(bmp);
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);
            double b = 0, g = 0, r = 0;
            long n = 0;
            for (int i = 0; i < w * h; i++)
            {
                if (px[i * 4 + 3] <= 128) continue;
                b += px[i * 4]; g += px[i * 4 + 1]; r += px[i * 4 + 2];
                n++;
            }
            Assert.True(n > 0, resourcePath + " has no opaque pixels");
            return (r / n, g / n, b / n);
        }

        /// <summary>The pack press blue, which every Valve layout lights in.
        /// tools/flat_art.py has it as PRESS.</summary>
        private static void AssertPressBlue(string resourcePath)
        {
            var mean = MeanColor(resourcePath);
            Assert.True(mean.B > 200 && mean.G > 170 && mean.R < 90,
                resourcePath + " means RGB " + mean.R.ToString("F0") + ","
                + mean.G.ToString("F0") + "," + mean.B.ToString("F0")
                + ", which is not the pack press blue");
        }

        /// <summary>Every pad names its click by the layout own convention,
        /// because that naming is what the view hover and click-to-record
        /// resolve through. A pad whose click cannot be found by name showed
        /// no highlight at all and bound nothing: the one-pad highlight the
        /// old code reached for is built only for the packs that ship
        /// single-touchpad art, so all three Valve pads fell through to an
        /// overlay image their layout never gave them.</summary>
        [Theory]
        [InlineData("STEAMDECK")]
        [InlineData("STEAMCONTROLLER")]
        [InlineData("STEAMCONTROLLER2")]
        public void EveryValvePadNamesItsClick(string model)
        {
            var overlays = Valve.Single(v => v.Model == model).Overlays;
            var pads = overlays.Where(o => o.ElementType == OverlayElementType.Touchpad).ToList();
            Assert.Equal(2, pads.Count);
            foreach (var pad in pads)
            {
                string want = pad.TargetName + "Click";
                var click = Assert.Single(overlays, o => o.TargetName == want);
                Assert.Equal(OverlayElementType.Button, click.ElementType);
                Assert.False(string.IsNullOrEmpty(click.ImageFile),
                    want + " has no art, so a hover on the pad would show nothing");
            }
        }

        /// <summary>A pad touch area is measured from its click art, and a
        /// coordinate off the pad is pulled onto it. The layout entry is a
        /// bounding box; the 2015 pads are discs and the 2026 pads are canted
        /// rounded squares, so a touch near a box corner drew its dot on the
        /// body next to the pad.</summary>
        [Theory]
        [InlineData("STEAMCONTROLLER", "SC_LeftTouchpadClick.png")]
        [InlineData("STEAMCONTROLLER", "SC_RightTouchpadClick.png")]
        [InlineData("STEAMCONTROLLER2", "SC2_LeftTouchpadClick.png")]
        [InlineData("STEAMCONTROLLER2", "SC2_RightTouchpadClick.png")]
        [InlineData("STEAMDECK", "SD_LeftTouchpadClick.png")]
        [InlineData("STEAMDECK", "SD_RightTouchpadClick.png")]
        public void APadPullsAnOffPadTouchOntoItself(string folder, string file)
        {
            var area = PadTouchArea.Measure(
                EmbeddedBitmaps.Load("2DModels/" + folder + "/" + file));
            Assert.NotNull(area);
            Assert.True(area.Contains(0.5, 0.5), "the middle of a pad is on the pad");

            foreach (var corner in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
            {
                var clamped = area.Clamp(corner.Item1, corner.Item2);
                Assert.True(area.Contains(clamped.X, clamped.Y),
                    "a corner clamped to a point that is still off the pad");
                Assert.InRange(clamped.X, 0.0, 1.0);
                Assert.InRange(clamped.Y, 0.0, 1.0);
            }
        }

        /// <summary>A coordinate already on the pad is left exactly where it
        /// was. A clamp that moved every touch would make the dot lag the
        /// finger everywhere, not just at the rim.</summary>
        [Fact]
        public void APadLeavesAnOnPadTouchAlone()
        {
            var area = PadTouchArea.Measure(
                EmbeddedBitmaps.Load("2DModels/STEAMCONTROLLER/SC_LeftTouchpadClick.png"));
            Assert.NotNull(area);
            for (double u = 0.35; u <= 0.65; u += 0.1)
                for (double v = 0.35; v <= 0.65; v += 0.1)
                {
                    var clamped = area.Clamp(u, v);
                    Assert.Equal(u, clamped.X, 9);
                    Assert.Equal(v, clamped.Y, 9);
                }
        }

        /// <summary>The 2026 pads are CANTED, and the measured area says so on
        /// its own: its two top corners sit at visibly different heights,
        /// which no bounding box and no circle can express. The pad's frame
        /// has the same angle, taken from the mesh, and
        /// SteamController2PictureTests holds the two together.</summary>
        [Fact]
        public void The2026PadAreaIsCanted()
        {
            var area = PadTouchArea.Measure(
                EmbeddedBitmaps.Load("2DModels/STEAMCONTROLLER2/SC2_LeftTouchpadClick.png"));
            Assert.NotNull(area);

            double TopEdge(double u)
            {
                for (int y = 0; y < area.Height; y++)
                    if (area.Contains(u, y / (double)(area.Height - 1)))
                        return y / (double)(area.Height - 1);
                return 1.0;
            }
            double left = TopEdge(0.2), right = TopEdge(0.8);
            Assert.True(Math.Abs(left - right) > 0.02,
                "the 2026 pad top edge is level, so the area is not canted");
        }

        /// <summary>The Deck triggers light in the pack blue. An older set
        /// gave them their silhouette at rest, in body gray, so a Deck trigger
        /// hovered or pulled filled gray while every other control on the same
        /// layout lit blue.</summary>
        [Theory]
        [InlineData("SD_LeftTrigger.png")]
        [InlineData("SD_RightTrigger.png")]
        public void TheDeckTriggersLightInThePackBlue(string file)
            => AssertPressBlue("2DModels/STEAMDECK/" + file);

        /// <summary>The Deck rear buttons light in the same blue. They once
        /// lit white, which is a color no other control on any layout
        /// uses.</summary>
        [Theory]
        [InlineData("SD_Paddle1.png")]
        [InlineData("SD_Paddle2.png")]
        [InlineData("SD_Paddle3.png")]
        [InlineData("SD_Paddle4.png")]
        public void TheDeckRearButtonsLightInThePackBlue(string file)
            => AssertPressBlue("2DModels/STEAMDECK/" + file);

        /// <summary>Every Valve layout press sprite is the same blue, so no
        /// control on any of the three reads as a different kind of thing.
        /// Rest silhouettes and printed markings are excluded: those are body
        /// gray and neutral white on purpose.</summary>
        [Theory]
        [InlineData("STEAMDECK")]
        [InlineData("STEAMCONTROLLER")]
        [InlineData("STEAMCONTROLLER2")]
        public void EveryValvePressSpriteIsThePackBlue(string model)
        {
            var entry = Valve.Single(v => v.Model == model);
            foreach (var ov in entry.Overlays)
            {
                if (ov.ElementType == OverlayElementType.TriggerBase
                    || ov.ElementType == OverlayElementType.StickRing
                    || ov.ElementType == OverlayElementType.Decal)
                    continue;
                if (string.IsNullOrEmpty(ov.ImageFile)) continue;
                AssertPressBlue("2DModels/" + entry.Folder + "/" + ov.ImageFile);
            }
        }

        /// <summary>The 2026 carries its bumpers, its analog triggers and its
        /// four rear buttons. The set before this one was built from a front
        /// drawing that shows none of them and left all eight out, so they
        /// could be bound on the 3D model and nowhere else. The bumpers and
        /// the triggers now stand on the controller's top edge. The rear
        /// buttons cannot be seen from the front, so they lie beside the
        /// grips, drawn at rest as well, and never on the body: there one
        /// would claim touches from whatever it covered.</summary>
        [Theory]
        [InlineData("LeftShoulder", false)]
        [InlineData("RightShoulder", false)]
        [InlineData("LeftTrigger", false)]
        [InlineData("RightTrigger", false)]
        [InlineData("Paddle1", true)]
        [InlineData("Paddle2", true)]
        [InlineData("Paddle3", true)]
        [InlineData("Paddle4", true)]
        public void The2026CarriesItsBumpersItsTriggersAndItsRearButtons(string target, bool behind)
        {
            var ov = Assert.Single(SteamController2Layout.Overlays, o => o.TargetName == target);
            Assert.False(string.IsNullOrEmpty(ov.ImageFile));

            var rest = new FormatConvertedBitmap(EmbeddedBitmaps.Load(SteamController2Layout.BasePath), PixelFormats.Bgra32, null, 0);
            int w = rest.PixelWidth;
            var px = new byte[w * rest.PixelHeight * 4];
            rest.CopyPixels(px, w * 4, 0);
            bool Drawn(double x, double y) => px[((int)y * w + (int)x) * 4 + 3] > 128;
            Assert.True(Drawn(ov.X + ov.Width / 2, ov.Y + ov.Height / 2), target + " is not drawn at rest");

            // The strip of the picture just inside of it, toward the
            // controller's middle line.
            bool onTheLeft = ov.X + ov.Width / 2 < w / 2;
            double inside = onTheLeft ? ov.X + ov.Width + 2 : ov.X - 3;
            bool clear = Enumerable.Range((int)ov.Y, (int)ov.Height).All(y => !Drawn(inside, y));
            if (behind)
                Assert.True(clear, target + " touches the body");
            else
                Assert.True(!clear && ov.Y + ov.Height < SteamController2Layout.BaseHeight / 5.0, target + " is not on the top edge");
        }

        /// <summary>A decal is a printed marking, so it never carries a hit
        /// path: the view gives it no hit rectangle and the control it
        /// explains keeps the whole area.</summary>
        [Fact]
        public void ADecalIsNeverAHitTarget()
        {
            foreach (var entry in Valve)
                foreach (var ov in entry.Overlays)
                    if (ov.ElementType == OverlayElementType.Decal)
                        Assert.Null(ov.HitPath);
        }

        /// <summary>The 2015 prints what its front view cannot draw: the
        /// borders of the four directions on the left pad, and a thin line
        /// along the edge of each rear grip, which stands beside the body. A
        /// direction shows only while it is pressed, so without its borders
        /// the pad reads as having none.</summary>
        [Theory]
        [InlineData("LeftPadZones")]
        [InlineData("LeftGripZone")]
        [InlineData("RightGripZone")]
        public void The2015PrintsItsUnseenControls(string target)
        {
            var ov = Assert.Single(SteamControllerLayout.Overlays, o => o.TargetName == target);
            Assert.Equal(OverlayElementType.Decal, ov.ElementType);
            Assert.False(string.IsNullOrEmpty(ov.ImageFile));
        }

        /// <summary>On the web controller the 2015 wedges and stand-in stick
        /// are DRAWINGS, so they get no touch zone of their own. The client
        /// builds one unified d-pad zone from every DPad overlay, and these
        /// four span the entire left pad, so a zone would be laid over the pad
        /// surface and swallow every drag on it.</summary>
        [Theory]
        [InlineData("DPadUp")]
        [InlineData("DPadDown")]
        [InlineData("DPadLeft")]
        [InlineData("DPadRight")]
        [InlineData("RightThumbRing")]
        [InlineData("RightThumbButton")]
        [InlineData("LeftTouchpadClick")]
        [InlineData("RightTouchpadClick")]
        public void TheWebLayoutYieldsThe2015DrawingsToItsPadSurfaces(string target)
        {
            string web = RepoText("PadForge.App", "Services", "WebControllerServer.cs");
            int at = web.IndexOf("[\"steamcontroller\"] = new()", StringComparison.Ordinal);
            Assert.True(at > 0);
            int end = web.IndexOf("};", at, StringComparison.Ordinal);
            string block = web.Substring(at, end - at);
            Assert.Contains("[\"" + target + "\"] = (\"none\", 0)", block);
        }

        /// <summary>The 2015's two repurposed pad surfaces LIGHT what they
        /// drive. Every other zone type on the page adds the active class to
        /// its own overlay on the way down, so a press is visible; the pad
        /// surfaces sent their hat and their axes and lit nothing at all, and
        /// on this pad the surfaces ARE the d-pad and the right stick, so
        /// nothing else on the page could say a direction was pressed (owner
        /// report 2026-08-29).</summary>
        [Fact]
        public void TheWebPadSurfacesLightTheControlsTheyDrive()
        {
            string js = RepoText("PadForge.App", "WebAssets", "js", "controller_client.js");

            int dpad = js.IndexOf("function bindDpadSurface", StringComparison.Ordinal);
            Assert.True(dpad > 0);
            string dpadBody = js.Substring(dpad, js.IndexOf("function bindStickSurface",
                StringComparison.Ordinal) - dpad);
            Assert.Contains("lightDpadWedges(pov)", dpadBody);
            Assert.Contains("lightDpadWedges(-1)", dpadBody);

            int stick = js.IndexOf("function bindStickSurface", StringComparison.Ordinal);
            string stickBody = js.Substring(stick, 2400);
            Assert.Contains("moveStickOverlay(ringTarget, p.x, p.y)", stickBody);
            Assert.Contains("moveStickOverlay(ringTarget, 0, 0)", stickBody);
        }

        /// <summary>A diagonal lights BOTH of its cardinals, the way the
        /// desktop preview renders a hat diagonal. The wedge table is what
        /// carries that, so it has all eight of a hat's steps.</summary>
        [Fact]
        public void TheWebWedgeTableCoversEveryHatStep()
        {
            string js = RepoText("PadForge.App", "WebAssets", "js", "controller_client.js");
            int at = js.IndexOf("var DPAD_WEDGES", StringComparison.Ordinal);
            Assert.True(at > 0);
            string table = js.Substring(at, js.IndexOf("];", at, StringComparison.Ordinal) - at);
            Assert.Equal(8, table.Split("[\"DPad").Length - 1);
            foreach (var d in new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight" })
                Assert.Contains(d, table);
        }

        /// <summary>The web client renders a decal and never binds one.</summary>
        [Fact]
        public void TheWebClientRendersDecalsWithoutBindingThem()
        {
            string js = RepoText("PadForge.App", "WebAssets", "js", "controller_client.js");
            Assert.Contains("ov.type === \"decal\"", js);
            string css = RepoText("PadForge.App", "WebAssets", "css", "controller.css");
            Assert.Contains("img.overlay.decal", css);
        }
    }
}
