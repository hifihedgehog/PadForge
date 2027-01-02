using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Common.Shells;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Models3D;
using PadForge.ViewModels;
using Xunit;
using static PadForge.Tests.Switch2ProSignsTests;

namespace PadForge.Tests
{
    /// <summary>
    /// The model of Nintendo's first Switch Pro Controller (HAC-013, 2017).
    ///
    /// <para>A virtual Switch Pro Controller was drawn with the Switch 2 Pro
    /// Controller's model: that one's shell, and the C, GL and GR buttons
    /// that the first one does not have. It has a model of its own now, and
    /// what one does to it (a click, a colorway) lands on that model. The
    /// list of the user's colorways is one for the program, so these run
    /// apart from the tests that draw stills with it.</para>
    /// </summary>
    [Collection("StagePictureStatics")]
    public class SwitchProModelTests
    {
        private const string Family = "SwitchPro", Preset = "switch-pro";

        private static ControllerModelBase Load() => ControllerModelBase.Create(Family, null, true);

        /// <summary>Every way to the first Switch Pro Controller leads to its
        /// own model: the preset over Bluetooth and the one over USB, the
        /// card on Home and the controller that is plugged in. The Switch 2
        /// Pro Controller keeps its own.</summary>
        [Fact]
        public void EveryWayLeadsToItsOwnModel()
        {
            foreach (string preset in new[] { Preset, "switch-pro-usb" })
            {
                Assert.Equal(("SWITCHPRO", Family), HMaestroProfileCatalog.ResolveAssetFolders(preset, VirtualControllerType.Nintendo));
                Assert.Equal(Family, StagePictures.StillFor(preset, VirtualControllerType.Nintendo, null).Family);
            }
            Assert.Equal(("SWITCHPRO", Family), StagePictures.ForDevice(0x057E, 0x2009));
            Assert.Equal(("SWITCH2PRO", "Switch2Pro"), HMaestroProfileCatalog.ResolveAssetFolders("switch2-pro", VirtualControllerType.Nintendo));
            using var model = Load();
            Assert.Equal(Family, model.ModelFamily);
        }

        /// <summary>It has every control of the real one and no other. C, GL
        /// and GR came with the Switch 2 Pro Controller, and on this model
        /// they were shapes that answered nothing.</summary>
        [Fact]
        public void ItHasTheControlsOfTheRealOne_AndNoCNorGripButtons()
        {
            using var model = Load();
            var real = NintendoPreviewMap.ButtonTable(Preset).Except(new[] { "LeftTrigger", "RightTrigger" })
                .Concat(new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight" }).OrderBy(r => r);
            Assert.Equal(real, model.ButtonMap.Keys.OrderBy(r => r));
            Assert.All(model.ButtonMap, role => Assert.Single(role.Value));
            Assert.Empty(model.ExtraControlRoles);

            var parts = ControllerModelBase.MeshNames(Family);
            Assert.NotEmpty(parts);
            Assert.DoesNotContain(parts, part => part is "CButton" or "GL" or "GR");
            using var second = ControllerModelBase.Create("Switch2Pro", null, true);
            Assert.All(new[] { "ButtonC", "LeftPaddle", "RightPaddle" }, role => Assert.Contains(role, second.ButtonMap.Keys));
        }

        /// <summary>Every part that was made for it stands on the model. A
        /// part that nothing loads is a piece of the controller that no one
        /// sees.</summary>
        [Fact]
        public void EveryPartOfItsSetIsOnTheModel()
        {
            using var model = Load();
            var drawn = ShellTests.Geometry(model.model3DGroup).Select(g => g.Geometry.Bounds).ToHashSet();
            Assert.All(ControllerModelBase.MeshNames(Family),
                part => Assert.True(drawn.Contains(ControllerModelBase.MeshesOf(Family, part).Bounds), part + " is not on the model"));
        }

        /// <summary>Its shell is that of the real one and not the Switch 2
        /// Pro Controller's.</summary>
        [Fact]
        public void ItsShellIsItsOwn()
        {
            using var model = Load();
            using var second = ControllerModelBase.Create("Switch2Pro", null, true);
            Rect3D own = model.MainBody.Bounds, other = second.MainBody.Bounds;
            Assert.True(Math.Abs(own.SizeX - other.SizeX) + Math.Abs(own.SizeY - other.SizeY) + Math.Abs(own.SizeZ - other.SizeZ) > 1,
                $"its shell measures {own.Size}, as the Switch 2 Pro Controller's does");
        }

        /// <summary>It is as large as the real one, which Nintendo gives as
        /// 152 by 60 by 106 mm, and its keys have the sizes that Nintendo's
        /// front picture shows at that scale.</summary>
        [Fact]
        public void ItMeasuresWhatTheRealOneMeasures()
        {
            using var model = Load();
            static void Measures(Rect3D box, double wide, double high, double either, string what)
                => Assert.True(Math.Abs(box.SizeX - wide) <= either && Math.Abs(box.SizeZ - high) <= either,
                    $"{what} measures {box.SizeX:0.00} by {box.SizeZ:0.00} mm and not {wide} by {high}");
            var whole = model.model3DGroup.Bounds;
            Measures(whole, 152, 106, 0.5, "the controller");
            Assert.InRange(whole.SizeY, 59.5, 60.5);

            Rect3D Key(string role) => model.ButtonMap[role][0].Bounds;
            foreach (string role in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY" }) Measures(Key(role), 10.5, 10.5, 0.15, role);
            foreach (string role in new[] { "ButtonBack", "ButtonStart" }) Measures(Key(role), 6.15, 6.15, 0.15, role);
            var pad = Key("DPadUp");
            foreach (string role in new[] { "DPadDown", "DPadLeft", "DPadRight" }) pad.Union(Key(role));
            Measures(pad, 22.1, 22.4, 0.2, "the directional pad");
        }

        /// <summary>ZL and ZR hang over the slope behind their opening, and a
        /// pulled one comes down toward it. Seen from above no point of its
        /// cap lies below the shell, as some do when it turns twice as
        /// far.</summary>
        [Fact]
        public void APulledTriggerStaysOutOfTheShell()
        {
            using var model = Load();
            // From above. The picture shows x and y, and the depth is -z.
            static Point3D Seen(Point3D p) => new(p.X, -p.Z, p.Y);
            foreach (var (trigger, hinge) in new[]
            {
                (model.LeftShoulderTrigger, model.ShoulderTriggerRotationPointCenterLeftMillimeter),
                (model.RightShoulderTrigger, model.ShoulderTriggerRotationPointCenterRightMillimeter),
            })
            {
                var box = trigger.Bounds;
                var shell = Part(model.MainBody, Seen)
                    .Where(t => t.All(c => c.At.Z > hinge.Y) && t.Any(c => -c.At.Y > box.Z) && t.Min(c => c.At.X) < box.X + box.SizeX && t.Max(c => c.At.X) > box.X)
                    .ToList();

                // How far the shell lies above a point of the turned cap.
                double Deepest(float degrees)
                {
                    var pull = new RotateTransform3D(
                        new AxisAngleRotation3D(new Vector3D(1, 0, 0), ControllerPose.TriggerAngle(1, degrees)),
                        new Point3D(hinge.X, hinge.Y, hinge.Z));
                    double deepest = 0;
                    foreach (var at in Part(trigger, p => Seen(pull.Transform(p))).SelectMany(t => t).Select(c => c.At).Distinct())
                        foreach (var t in shell)
                            if (Shares(t, at.X, at.Z, 0) is { } s)
                                deepest = Math.Max(deepest, at.Y - s[0] * t[0].At.Y - s[1] * t[1].At.Y - s[2] * t[2].At.Y);
                    return deepest;
                }

                double pulled = Deepest(model.TriggerMaxAngleDeg), further = Deepest(2 * model.TriggerMaxAngleDeg);
                Assert.True(pulled == 0, $"the cap pulled by {model.TriggerMaxAngleDeg} degrees lies {pulled:0.00} mm deep in the shell");
                Assert.True(further > 0.5, $"turned twice as far the cap lies only {further:0.00} mm deep in the shell");
            }
        }

        /// <summary>Each triangle reads one place of the picture. Walls with
        /// a corner on the dark strip at its edge and two on the shell's field
        /// drew a streak of all that lies between them, and a colorway painted
        /// the stick rings in five colors.</summary>
        [Fact]
        public void NoTriangleReachesAcrossThePicture()
        {
            using var model = Load();
            foreach (var part in model.model3DGroup.Children.OfType<Model3DGroup>())
            {
                var mesh = (MeshGeometry3D)((GeometryModel3D)part.Children[0]).Geometry;
                if (mesh.TextureCoordinates.Count == 0) continue;
                var points = mesh.Positions.ToArray();
                var places = mesh.TextureCoordinates.ToArray();
                var corners = mesh.TriangleIndices.ToArray();
                for (int i = 0; i < corners.Length; i++)
                {
                    int a = corners[i], b = corners[i % 3 == 2 ? i - 2 : i + 1];
                    double texels = (places[a] - places[b]).Length * 2048, length = (points[a] - points[b]).Length;
                    Assert.True(texels < 12 || texels < 60 * length,
                        $"{model.ClickMap.GetValueOrDefault(part, "a part")} at {points[a]}: an edge of {length:0.00} mm is {texels:0} texels long");
                }
            }
        }

        private static Point3D Middle(ControllerModelBase model, string role)
        {
            var box = (role switch
            {
                "LeftTrigger" => model.LeftShoulderTrigger,
                "RightTrigger" => model.RightShoulderTrigger,
                _ => Assert.Single(model.ButtonMap[role]),
            }).Bounds;
            return new Point3D(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2);
        }

        /// <summary>A click on a part picks that part's button: each role
        /// stands at the place where the real controller has the button, and
        /// its part answers a click with it. Nintendo has A on the right and
        /// B below, X on top and Y on the left.</summary>
        [Fact]
        public void EachPartAnswersAClickWithItsButton()
        {
            using var model = Load();
            foreach (var (role, groups) in model.ButtonMap) Assert.Equal(role, model.ClickMap[groups[0]]);
            Assert.Equal("LeftTrigger", model.ClickMap[model.LeftShoulderTrigger]);
            Assert.Equal("RightTrigger", model.ClickMap[model.RightShoulderTrigger]);
            Assert.False(model.ClickMap.ContainsKey(model.MainBody));

            Point3D At(string role) => Middle(model, role);
            // The four face buttons, around their middle.
            double x = (At("ButtonA").X + At("ButtonY").X) / 2, z = (At("ButtonB").Z + At("ButtonX").Z) / 2;
            Assert.InRange(x, 30, 45);
            Assert.InRange(At("ButtonA").X - x, 8, 16);
            Assert.InRange(At("ButtonY").X - x, -16, -8);
            Assert.InRange(At("ButtonX").Z - z, 7, 16);
            Assert.InRange(At("ButtonB").Z - z, -16, -7);
            Assert.InRange(Math.Abs(At("ButtonA").Z - At("ButtonY").Z), 0, 1);
            Assert.InRange(Math.Abs(At("ButtonX").X - At("ButtonB").X), 0, 1);
            // The directional pad, in the lower left.
            double padX = (At("DPadLeft").X + At("DPadRight").X) / 2, padZ = (At("DPadUp").Z + At("DPadDown").Z) / 2;
            Assert.InRange(padX, -32, -12);
            Assert.True(padZ < z - 10, "the directional pad stands below the face buttons");
            Assert.True(At("DPadLeft").X < padX - 3 && At("DPadRight").X > padX + 3);
            Assert.True(At("DPadUp").Z > padZ + 3 && At("DPadDown").Z < padZ - 3);
            // Minus and plus beside the middle, and below them Capture on the
            // left and Home on the right.
            Assert.True(At("ButtonBack").X < -8 && At("ButtonStart").X > 8);
            Assert.InRange(Math.Abs(At("ButtonBack").Z - At("ButtonStart").Z), 0, 1);
            Assert.True(At("ButtonShare").X < -4 && At("ButtonGuide").X > 4);
            Assert.True(At("ButtonShare").Z < At("ButtonBack").Z - 5 && At("ButtonGuide").Z < At("ButtonStart").Z - 5);
            // The sticks: the left one high, the right one low.
            Assert.True(At("LeftThumbButton").X < -30 && At("RightThumbButton").X > 8);
            Assert.True(At("LeftThumbButton").Z > At("RightThumbButton").Z + 10);
            // L and R before ZL and ZR, each on its side.
            Assert.True(At("LeftShoulder").X < -25 && At("RightShoulder").X > 25);
            Assert.True(At("LeftTrigger").X < -25 && At("RightTrigger").X > 25);
            Assert.True(At("LeftTrigger").Y > At("LeftShoulder").Y + 3 && At("RightTrigger").Y > At("RightShoulder").Y + 3);
            // Each has a place on the controller that Windows sees.
            Assert.All(model.ButtonMap.Keys.Where(r => !r.StartsWith("DPad", StringComparison.Ordinal)).Append("LeftTrigger").Append("RightTrigger"),
                role => Assert.True(NintendoPreviewMap.IndexOf(Preset, role) >= 0, role + " is no button of this controller"));
        }

        /// <summary>The lamp of player 1 shines in the color of the theme, and
        /// the other three are off, as on the other models. A lamp that is off
        /// is as dark as the window it lies in, and the one beside the port
        /// too.</summary>
        [Fact]
        public void TheLampOfPlayerOneShines()
        {
            using var model = Load();
            Brush On(string part)
            {
                var bounds = ControllerModelBase.MeshesOf(Family, part).Bounds;
                var lamp = Assert.Single(ShellTests.Geometry(model.model3DGroup), g => g.Geometry.Bounds == bounds);
                return ((DiffuseMaterial)lamp.Material).Brush;
            }
            object accent = System.Windows.Application.Current?.Resources["AccentButtonBackground"] ?? Color.FromRgb(0x21, 0x96, 0xF3);
            var first = On("LED1");
            Assert.True(accent is Brush brush ? ReferenceEquals(brush, first) : ((SolidColorBrush)first).Color == (Color)accent);
            var off = Assert.Single(new[] { "LED2", "LED3", "LED4", "ChargeLamp" }.Select(part => ((SolidColorBrush)On(part)).Color).Distinct());
            Assert.NotEqual(off, ((SolidColorBrush)first).Color);
            Assert.InRange(Math.Max(off.R, Math.Max(off.G, off.B)), 30, 60);
        }

        private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        private static ShellDefinition Colorway(string family, params (string Part, string Color)[] colors) => new()
        {
            Id = "file:test",
            Family = family,
            Name = "Test",
            Colors = colors.ToDictionary(c => c.Part, c => Rgb(c.Color), StringComparer.OrdinalIgnoreCase),
        };

        private static BitmapSource PictureOn(ControllerModelBase model)
            => (model.DefaultMaterials[model.MainBody] as DiffuseMaterial)?.Brush is ImageBrush { ImageSource: BitmapSource picture } ? picture : null;

        /// <summary>A colorway made for it lands on its own shell, by its own
        /// layout: the shell takes the color where the layout says shell, and
        /// each part that has a color of its own takes it.</summary>
        [Fact]
        public void AColorwayLandsOnItsOwnShell() => ShellTests.RunSta(() =>
        {
            Assert.Equal(Family, ShellRegions.FamilyKey("switchpro"));
            Assert.Equal("Switch Pro Controller", ShellParts.ControllerName(Family));
            Assert.True(ColorwayChoices.CanPaint(Family));
            Assert.True(ShellParts.HasLayout(Family));
            Assert.NotNull(ShellComposer.Template(Family));

            using var plain = Load();
            using var worn = ShellTests.Worn(Colorway(Family, ("shell", "#C81010"), ("mark", "#01FE02")), Family);
            Assert.Equal(plain.GetType(), worn.GetType());
            var picture = PictureOn(worn);
            Assert.NotNull(picture);
            Assert.NotSame(PictureOn(plain), picture);

            // The picture is laid out as this controller's own, and not as the
            // Switch 2 Pro Controller's.
            using var own = ShellAtlasMap.Use(Family, ShellAtlas.Body);
            Assert.Equal((own.Width, own.Height), (picture.PixelWidth, picture.PixelHeight));
            var texels = new uint[own.Width * own.Height];
            new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(texels, own.Width * 4, 0);
            int red = 0, shell = 0;
            for (int i = 0; i < texels.Length; i++)
            {
                if (own.Regions[i] != ShellRegions.IndexOfShell || own.Detail[i] < 100) continue;
                shell++;
                if ((texels[i] >> 16 & 255) > 140 && (texels[i] >> 8 & 255) < 40 && (texels[i] & 255) < 40) red++;
            }
            Assert.True(shell > 50000 && red == shell, $"{red} of {shell} texels of the shell are red");

            // The front of the model shows that red.
            var mesh = (MeshGeometry3D)ShellTests.Geometry(worn.MainBody).First(g => !worn.RiderDecals.Contains(g)).Geometry;
            var places = mesh.TextureCoordinates.ToArray();
            int front = 0, redFront = 0;
            var corners = mesh.TriangleIndices.ToArray();
            var points = mesh.Positions.ToArray();
            for (int i = 0; i + 2 < corners.Length; i += 3)
            {
                var look = Vector3D.CrossProduct(points[corners[i + 1]] - points[corners[i]], points[corners[i + 2]] - points[corners[i]]);
                if (look.Y > -0.9 * look.Length || look.Length < 0.2) continue;
                double u = (places[corners[i]].X + places[corners[i + 1]].X + places[corners[i + 2]].X) / 3, v = (places[corners[i]].Y + places[corners[i + 1]].Y + places[corners[i + 2]].Y) / 3;
                uint texel = texels[Math.Clamp((int)(v * own.Height), 0, own.Height - 1) * own.Width + Math.Clamp((int)(u * own.Width), 0, own.Width - 1)];
                front++;
                if ((texel >> 16 & 255) > 2 * (texel >> 8 & 255) + 20) redFront++;
            }
            Assert.True(front > 20 && redFront > front / 5, $"{redFront} of {front} triangles of the front are red");

            // The print takes the color for the mark.
            Assert.Contains(ShellTests.Geometry(worn.model3DGroup), g => g.Material is DiffuseMaterial { Brush: SolidColorBrush brush } && brush.Color == Rgb("#01FE02"));
        });

        /// <summary>The letters go by place in a colorway. Nintendo has A on
        /// the right and B below, so the row for B colors the letter of the
        /// lowest button, on this controller and on the Switch 2 Pro
        /// Controller.</summary>
        [Theory]
        [InlineData("SwitchPro")]
        [InlineData("Switch2Pro")]
        public void ALettersColorLandsOnThatLetter(string family) => ShellTests.RunSta(() =>
        {
            Assert.Equal(new[] { "B", "A", "Y", "X" }, ShellParts.Letters.Select(l => ShellParts.LetterLabel(family, l)));
            foreach (string letter in ShellParts.Letters)
            {
                string label = ShellParts.LetterLabel(family, letter);
                using var worn = ShellTests.Worn(Colorway(family, (letter, "#01FE02")), family);
                var painted = Assert.Single(worn.RiderDecals, g => g.Material is DiffuseMaterial { Brush: SolidColorBrush brush } && brush.Color == Rgb("#01FE02"));
                Assert.Contains(painted, worn.ButtonMap["Button" + label][0].Children);
            }
        });

        /// <summary>A colorway for the Switch 2 Pro Controller is none for
        /// this one. A slot that names one, from the time when both had the
        /// same model, loads without an error and shows the plain
        /// look.</summary>
        [Fact]
        public void AColorwayOfTheSwitch2Pro_LeavesThePlainLook() => ShellTests.RunSta(() =>
        {
            var other = Colorway("Switch2Pro", ("shell", "#C81010"));
            var before = ShellCatalog.UserShell;
            ShellCatalog.UserShell = id => id == "test" ? other : null;
            try
            {
                // What such a slot has saved, and what it would say if the
                // file were picked for this controller.
                foreach (string saved in new[] { "Switch2Pro=file:test", "SwitchPro=file:test", "SwitchPro=NoSuchColorway" })
                {
                    string chosen = PadViewModel.ModelAppearanceIn(saved, Family);
                    string finish = ControllerStill.FinishFor(Family, chosen);
                    Assert.Equal("Standard", finish);
                    Assert.Null(ShellLook.For(Family, chosen));
                    Assert.Equal((Family, finish), StagePictures.StillFor(Preset, VirtualControllerType.Nintendo, family => PadViewModel.ModelAppearanceIn(saved, family)));
                    using var plain = Load();
                    using var model = ControllerModelBase.Create(Family, chosen, true);
                    Assert.Equal(Family, model.ModelFamily);
                    Assert.Same(PictureOn(plain), PictureOn(model));
                }
                // The Switch 2 Pro Controller still wears it.
                Assert.Equal("file:test", ControllerStill.FinishFor("Switch2Pro", "file:test"));
            }
            finally { ShellCatalog.UserShell = before; }
        });
    }
}
