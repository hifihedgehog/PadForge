using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Views;

namespace PadForge.Models2D
{
    /// <summary>A controller's 2D art in a colorway as a small picture, for
    /// the lists of its colorways in the program and on the web controller's
    /// pages. It is what the 2D view draws while nothing is held
    /// (ControllerModel2DView.BuildCanvas): the triggers behind the body, the
    /// body, and over it the sticks and the printed marks.</summary>
    internal static class SmallArt
    {
        /// <summary>How many times as large as the finished picture the art
        /// is put together, where it is large enough. Its thinnest lines stay
        /// whole in a small picture then.</summary>
        private const int Finer = 6;

        /// <summary>The picture of the art the 2D view has for a
        /// folder.</summary>
        internal static BitmapSource Of(string folder, string look, int boxWidth, int boxHeight)
        {
            var (path, width, height, parts, _) = StagePictures.LayoutOf(folder);
            return Of(path, width, height, parts, look, boxWidth, boxHeight);
        }

        /// <summary>The picture of a layout, cut to the controller and no
        /// larger than the box. Frozen. Null when the art draws nothing. Call
        /// it on a thread that ends its dispatcher.</summary>
        internal static BitmapSource Of(string path, int width, int height, OverlayElement[] parts, string look, int boxWidth, int boxHeight)
        {
            string folder = StagePictures.FolderOf(path), family = ColorwayChoices.FamilyOf(folder);
            int every = Math.Max(2, width / (boxWidth * Finer));
            var visual = new DrawingVisual();
            using (var on = visual.RenderOpen())
            {
                void Lay(string file, double x, double y)
                {
                    BitmapSource art = FlatPicture.Small(folder, file, family, look, every);
                    if (art == null && EmbeddedBitmaps.LoadUncached("2DModels/" + folder + "/" + file) is { } whole)
                        art = new TransformedBitmap(whole, new ScaleTransform(1.0 / every, 1.0 / every));
                    if (art != null) on.DrawImage(art, new Rect(Math.Round(x / every), Math.Round(y / every), art.PixelWidth, art.PixelHeight));
                }
                void LayAll(params OverlayElementType[] kinds)
                {
                    foreach (var part in parts)
                        if (Array.IndexOf(kinds, part.ElementType) >= 0) Lay(part.ImageFile, part.X, part.Y);
                }
                LayAll(OverlayElementType.TriggerBase);
                Lay(Path.GetFileName(path), 0, 0);
                LayAll(OverlayElementType.StickRing, OverlayElementType.Decal);
            }
            var drawn = new RenderTargetBitmap(width / every, height / every, 96, 96, PixelFormats.Pbgra32);
            drawn.Render(visual);
            return StagePictures.Fit(drawn, boxWidth, boxHeight, out _);
        }
    }
}
