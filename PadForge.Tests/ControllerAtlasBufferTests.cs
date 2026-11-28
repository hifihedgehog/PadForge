using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A model's atlas keeps its decoded pixels and nothing else.
    ///
    /// <para>The frozen BitmapImage behind an atlas keeps the MemoryStream it
    /// was decoded from as its StreamSource, and a disposed MemoryStream keeps
    /// its buffer (MemoryStream.Dispose leaves it for GetBuffer and ToArray).
    /// The atlases are stored rather than deflated, so that buffer was the
    /// expanded image, held on the large object heap for as long as the model
    /// lived, beside the pixels WIC had already decoded from it.</para>
    /// </summary>
    public class ControllerAtlasBufferTests
    {
        [Fact]
        public void EveryAtlasLetsGoOfTheBytesItWasDecodedFrom()
        {
            using var model = ControllerModelBase.Create("XboxSeries", "Carbon", true);
            var images = Atlases(model.model3DGroup).ToList();
            Assert.NotEmpty(images);
            long held = 0;
            foreach (var image in images)
                held += Assert.IsType<MemoryStream>(image.StreamSource).GetBuffer().Length;
            Assert.True(held == 0, $"{images.Count} atlases hold {held:N0} bytes of encoded image");
        }

        /// <summary>The atlas a model paints with is pixel for pixel the one a
        /// decode that keeps its buffer makes from the same resource.</summary>
        [Fact]
        public void AnAtlasDecodesToTheSamePixelsAsBefore()
        {
            using var model = ControllerModelBase.Create("XboxSeries", "Carbon", true);
            var load = typeof(ControllerModelBase).GetMethod("TryLoadTexturedMaterial", BindingFlags.NonPublic | BindingFlags.Instance);
            var material = (DiffuseMaterial)load.Invoke(model, new object[] { "Body.png", 1.0, "XboxSeries.Carbon" });
            var painted = (BitmapSource)((ImageBrush)material.Brush).ImageSource;

            var asm = typeof(ControllerModelBase).Assembly;
            string name = asm.GetManifestResourceNames().Single(n =>
                n.EndsWith(".XboxSeries.Carbon.Body.jpg", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith(".XboxSeries.Carbon.Body.pngbr", StringComparison.OrdinalIgnoreCase));
            var bytes = new MemoryStream();
            using (var stream = asm.GetManifestResourceStream(name))
            {
                if (name.EndsWith(".pngbr", StringComparison.OrdinalIgnoreCase))
                {
                    using var brotli = new System.IO.Compression.BrotliStream(stream, System.IO.Compression.CompressionMode.Decompress);
                    brotli.CopyTo(bytes);
                }
                else
                {
                    stream.CopyTo(bytes);
                }
            }
            bytes.Position = 0;
            var plain = new BitmapImage();
            plain.BeginInit();
            plain.CacheOption = BitmapCacheOption.OnLoad;
            plain.StreamSource = bytes;
            plain.EndInit();
            plain.Freeze();

            Assert.Equal(plain.PixelWidth, painted.PixelWidth);
            Assert.Equal(plain.PixelHeight, painted.PixelHeight);
            Assert.Equal(plain.Format, painted.Format);
            Assert.Equal(plain.DpiX, painted.DpiX);
            Assert.Equal(Pixels(plain), Pixels(painted));
        }

        private static byte[] Pixels(BitmapSource image)
        {
            int stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[(long)stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        private static IEnumerable<BitmapImage> Atlases(Model3D model)
        {
            var seen = new HashSet<BitmapImage>(ReferenceEqualityComparer.Instance);
            foreach (var part in Parts(model))
                foreach (var brush in Brushes(part.Material).Concat(Brushes(part.BackMaterial)).OfType<ImageBrush>())
                    if (brush.ImageSource is BitmapImage image && seen.Add(image))
                        yield return image;
        }

        private static IEnumerable<GeometryModel3D> Parts(Model3D model)
        {
            if (model is GeometryModel3D part)
                yield return part;
            else if (model is Model3DGroup group)
                foreach (var child in group.Children)
                    foreach (var inner in Parts(child))
                        yield return inner;
        }

        private static IEnumerable<Brush> Brushes(Material material)
        {
            switch (material)
            {
                case DiffuseMaterial diffuse when diffuse.Brush != null:
                    yield return diffuse.Brush;
                    break;
                case MaterialGroup group:
                    foreach (var child in group.Children)
                        foreach (var brush in Brushes(child))
                            yield return brush;
                    break;
            }
        }
    }
}
