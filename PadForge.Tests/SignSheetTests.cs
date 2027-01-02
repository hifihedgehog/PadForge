using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common;
using PadForge.Models3D;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The signs that lie on a part as a thin sheet, whose picture is clear
    /// beside the sign. A sheet reaches a little past the edge of its part,
    /// and a clear texel writes its depth like any other, so what is drawn
    /// after the sheet does not show behind it. The ground showed so between
    /// the bumpers and the triggers of the Xbox Series, as white dots on a
    /// light page.
    /// </summary>
    public class SignSheetTests
    {
        [Theory]
        [InlineData("XboxSeries", "Carbon")]
        [InlineData("DS4", "JetBlack")]
        [InlineData("DualSense", "White")]
        [InlineData("DualSenseEdge", "Edge")]
        public void WhatLiesBehindASheetIsDrawn(string family, string look) => ShellTests.RunSta(() =>
        {
            using var model = ControllerModelBase.Create(family, look, true);
            var pictures = new Dictionary<ImageSource, bool>();
            var solid = new Model3DGroup();
            int sheets = 0;
            foreach (var part in model.model3DGroup.Children.Cast<Model3DGroup>().SelectMany(group => group.Children.Cast<GeometryModel3D>()))
                if (IsClear(part.Material, pictures)) sheets++;
                else solid.Children.Add(part);
            Assert.InRange(sheets, 5, 40);

            foreach (var (turn, down) in new[] { (0, 37.5), (0, 60), (30, 30), (-30, 30), (60, 30), (-60, 30), (120, 0), (-120, 0), (150, 30), (-150, 30), (180, 37.5) })
            {
                double around = turn * Math.PI / 180, tilt = down * Math.PI / 180;
                var gaze = new Vector3D(Math.Sin(around) * Math.Cos(tilt), Math.Cos(around) * Math.Cos(tilt), -Math.Sin(tilt));
                bool[] whole = Covered(model.model3DGroup, model.model3DGroup.Bounds, gaze), parts = Covered(solid, model.model3DGroup.Bounds, gaze);
                Assert.InRange(parts.Count(covered => covered), 100_000, 600_000);
                int lost = parts.Zip(whole, (part, shown) => part && !shown).Count(hole => hole);
                Assert.True(lost == 0, $"{family} from {turn} degrees and {down} above: the ground shows in {lost} pixels of a part");
            }
        });

        /// <summary>Whether a material lets something through: its picture
        /// has a texel that does, or its color does.</summary>
        private static bool IsClear(Material material, Dictionary<ImageSource, bool> pictures)
        {
            if (material is MaterialGroup layers) return layers.Children.Any(layer => layer is DiffuseMaterial && IsClear(layer, pictures));
            if (((DiffuseMaterial)material).Brush is not ImageBrush { ImageSource: BitmapSource picture } brush)
                return ((DiffuseMaterial)material).Brush is SolidColorBrush { Color.A: < 255 };
            if (!pictures.TryGetValue(picture, out bool clear))
            {
                var texels = new uint[picture.PixelWidth * picture.PixelHeight];
                new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(texels, picture.PixelWidth * 4, 0);
                pictures[picture] = clear = texels.Any(texel => texel >> 24 < 250);
            }
            return clear || brush.Opacity < 1;
        }

        /// <summary>The pixels a model covers, seen along a line.</summary>
        private static bool[] Covered(Model3DGroup model, Rect3D box, Vector3D gaze)
        {
            const int wide = 1056, high = 704;
            var middle = new Point3D(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2);
            double across = new Vector3D(box.SizeX, box.SizeY, box.SizeZ).Length;
            var shown = new ModelVisual3D { Content = model };
            var view = new Viewport3D
            {
                Width = wide,
                Height = high,
                Camera = new PerspectiveCamera(middle - gaze * across * 1.3, gaze, ControllerModelFraming.Up, 45),
                Children = { new ModelVisual3D { Content = new AmbientLight(Colors.White) }, shown },
            };
            view.Measure(new Size(wide, high));
            view.Arrange(new Rect(0, 0, wide, high));
            view.UpdateLayout();
            // Other tests open windows at the same time.
            var bitmap = SceneDevice.Draw(view, wide, high);
            shown.Content = null;
            var pixels = new uint[wide * high];
            bitmap.CopyPixels(pixels, wide * 4, 0);
            // A part covers a pixel with 254 of 255.
            return Array.ConvertAll(pixels, pixel => pixel >> 24 >= 250);
        }
    }
}
