using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Themes;

namespace PadForge.Common.Shells
{
    /// <summary>Makes a side's picture as its placement has it: what the
    /// file of a shell holds, cut to the side's own edges.</summary>
    internal static class ShellPictures
    {
        /// <summary>The largest a chosen picture is read. A side is saved
        /// at half of that.</summary>
        private const int MaxSide = 4096;

        /// <summary>A chosen picture, frozen, or null when the bytes hold
        /// none that Windows reads.</summary>
        internal static BitmapSource Read(byte[] bytes) => BoundedBitmap.FromBytes(bytes, MaxSide, MaxSide, scaleUp: false);

        /// <summary>The picture laid on its side, frozen.
        /// <paramref name="aspect"/> is the side's width over its height. A
        /// picture out of a shell's file fills the side as it is.</summary>
        internal static BitmapSource Cut(BitmapSource source, ShellDraftPicture picture, double aspect, int width = ShellDraft.PictureWidth)
        {
            int height = Math.Max(1, (int)Math.Round(width / aspect));
            double w = picture.IsCut ? width : source.PixelWidth, h = picture.IsCut ? height : source.PixelHeight;
            var map = picture.Placement.Map(w, h, width, height);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new MatrixTransform(map.M11, map.M12, map.M21, map.M22, map.X, map.Y));
                dc.DrawImage(source, new Rect(0, 0, w, h));
            }
            var side = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            side.Render(visual);
            side.Freeze();
            return side;
        }

        /// <summary>The picture for the file: a JPEG when it covers all of
        /// its side, which is a fraction of the size, and a PNG when some of
        /// it is clear.</summary>
        internal static byte[] Encode(BitmapSource picture)
        {
            if (HasClearGround(picture)) return ThemePicture.EncodePng(picture);
            var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return buffer.ToArray();
        }

        private static bool HasClearGround(BitmapSource picture)
        {
            var pixels = picture.Format == PixelFormats.Pbgra32 ? picture : new FormatConvertedBitmap(picture, PixelFormats.Pbgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            var data = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(data, stride, 0);
            for (int i = 3; i < data.Length; i += 4)
                if (data[i] < 250) return true;
            return false;
        }
    }
}
