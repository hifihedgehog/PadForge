using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;

namespace PadForge.Common
{
    /// <summary>
    /// Decodes a picture to fit a box of pixels, whatever its shape, into a
    /// bitmap that holds nothing but its own pixels.
    ///
    /// <para>DecodePixelWidth alone lets the height follow the aspect ratio,
    /// so a tall picture decodes tall: a 227-byte PNG one pixel wide and
    /// 20,000 high came out 80 by 1,600,000 at a width of 80, 512 MB of
    /// memory, and one 60,000 high threw OverflowException at a width of 256.
    /// The size is read from the header first and both decode dimensions are
    /// set from it, worked out in 64-bit arithmetic, since WPF's own
    /// calculation of the missing one multiplies in 32 bits. The bound is on
    /// the bitmap returned: reading the header still sets up the decoder,
    /// which lists every frame of a multi-frame picture, and the callers'
    /// bound on the file is what limits that.</para>
    ///
    /// <para>A picture wider than the box's shape decodes as a width bound
    /// always decoded it. A taller one now fits the box's height instead: in a
    /// square box a 100 by 200 picture comes out 40 by 80 at a box of 80,
    /// where it came out 80 by 160.</para>
    ///
    /// <para>The pixels are copied out of the decoded image, because a
    /// BitmapImage built on a stream keeps that stream, and the stream keeps
    /// the picture's encoded bytes, for as long as the image lives. A cached
    /// icon held its whole file that way.</para>
    ///
    /// <para>A phone or a camera saves a photo the way its sensor saw it and
    /// writes beside it how the photo is turned. WPF leaves that to the
    /// program, so a photo taken upright lay on its side. It is turned here,
    /// and <see cref="Upright"/> does the same for whoever decodes a picture
    /// without this class.</para>
    /// </summary>
    internal static class BoundedBitmap
    {
        /// <summary>The picture in <paramref name="bytes"/>, decoded no wider
        /// than <paramref name="maxWidth"/> and no taller than
        /// <paramref name="maxHeight"/>, and frozen. Null when the bytes hold
        /// no picture WPF decodes. Never throws for a bad picture. A picture
        /// smaller than the box scales up to it, unless
        /// <paramref name="scaleUp"/> is false, which keeps its own size. One with
        /// a side longer than <paramref name="maxSide"/> is refused by its header,
        /// since every pixel is decoded before the picture is scaled
        /// down.</summary>
        internal static BitmapSource FromBytes(byte[] bytes, int maxWidth, int maxHeight, bool scaleUp = true, int maxSide = int.MaxValue)
        {
            if (bytes == null || bytes.Length == 0 || maxWidth <= 0 || maxHeight <= 0) return null;
            try
            {
                if (HeaderOf(bytes, maxSide) is not var (width, height, turn)) return null;
                // The box is for the picture as it stands upright.
                bool onItsSide = turn >= 5;
                if (onItsSide) (width, height) = (height, width);
                if (!scaleUp && width <= maxWidth && height <= maxHeight)
                {
                    maxWidth = (int)width;
                    maxHeight = (int)height;
                }

                // Taller than the box's shape: the height binds and the width
                // follows. Otherwise the width binds, as it always did.
                long decodeWidth, decodeHeight;
                if (height * maxWidth > width * maxHeight)
                {
                    decodeHeight = maxHeight;
                    decodeWidth = Math.Max(1, width * maxHeight / height);
                }
                else
                {
                    decodeWidth = maxWidth;
                    decodeHeight = Math.Max(1, height * maxWidth / width);
                }

                var img = new BitmapImage();
                using (var stream = new MemoryStream(bytes, writable: false))
                {
                    img.BeginInit();
                    img.StreamSource = stream;
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.DecodePixelWidth = (int)(onItsSide ? decodeHeight : decodeWidth);
                    img.DecodePixelHeight = (int)(onItsSide ? decodeWidth : decodeHeight);
                    img.EndInit();
                }

                var upright = Turned(img, turn);
                int stride = (upright.PixelWidth * upright.Format.BitsPerPixel + 7) / 8;
                var pixels = new byte[(long)stride * upright.PixelHeight];
                upright.CopyPixels(pixels, stride, 0);
                var copy = BitmapSource.Create(upright.PixelWidth, upright.PixelHeight, upright.DpiX, upright.DpiY,
                    upright.Format, upright.Palette, pixels, stride);
                copy.Freeze();
                return copy;
            }
            catch (Exception ex) when (IsOfThePicture(ex)) { return null; }
        }

        /// <summary>The same picture as 0xAARRGGBB in a block, never scaled
        /// up. One that fits the box, stands upright and brings no color
        /// profile goes from the file into the block and stands nowhere else
        /// in memory. Null when the bytes hold no picture WPF
        /// decodes.</summary>
        internal static PixelBlock BlockFromBytes(byte[] bytes, int maxWidth, int maxHeight, int maxSide, out int width, out int height)
        {
            width = height = 0;
            if (bytes == null || bytes.Length == 0) return null;
            PixelBlock made = null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var frames = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.None).Frames;
                if (frames.Count == 0) return null;
                BitmapSource picture = frames[0];
                if (picture.PixelWidth > maxWidth || picture.PixelHeight > maxHeight || frames[0].ColorContexts != null || TurnOf(frames[0]) != 1)
                    picture = FromBytes(bytes, maxWidth, maxHeight, scaleUp: false, maxSide);
                if (picture == null) return null;
                made = new PixelBlock(picture.PixelWidth * picture.PixelHeight);
                made.Take(picture);
                (width, height) = (picture.PixelWidth, picture.PixelHeight);
                return made;
            }
            catch (Exception ex) when (IsOfThePicture(ex))
            {
                made?.Dispose();
                return null;
            }
        }

        /// <summary>Whether the bytes hold a picture that
        /// <see cref="FromBytes"/> does not refuse by its header: one that
        /// opens and has no side longer than <paramref name="maxSide"/>. Never
        /// throws.</summary>
        internal static bool Opens(byte[] bytes, int maxSide)
        {
            try { return bytes != null && HeaderOf(bytes, maxSide) != null; }
            catch (Exception) { return false; }
        }

        /// <summary>The size of a picture in pixels and how it is turned, as
        /// its header has them. Null when a side is longer than
        /// <paramref name="maxSide"/>.</summary>
        private static (long Width, long Height, int Turn)? HeaderOf(byte[] bytes, int maxSide)
        {
            using var header = new MemoryStream(bytes, writable: false);
            var frames = BitmapDecoder.Create(header, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames;
            if (frames.Count == 0) return null;
            int width = frames[0].PixelWidth, height = frames[0].PixelHeight;
            if (width <= 0 || height <= 0 || width > maxSide || height > maxSide) return null;
            return (width, height, TurnOf(frames[0]));
        }

        /// <summary>A picture a caller decoded itself, turned the way the
        /// file says it stands. One that stands upright comes back as it is.
        /// Ask while the stream behind it is open.</summary>
        internal static BitmapSource Upright(BitmapFrame frame) => Turned(frame, TurnOf(frame));

        /// <summary>How a photo is turned and mirrored in its file, as the
        /// EXIF tag 274 numbers it from 1 to 8. 1 is upright, and so is a
        /// picture without the tag or with one that cannot be read.</summary>
        private static int TurnOf(BitmapFrame frame)
        {
            try
            {
                return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort turn and >= 1 and <= 8 ? turn : 1;
            }
            catch (Exception ex) when (IsOfThePicture(ex)) { return 1; }
        }

        private static BitmapSource Turned(BitmapSource picture, int turn)
        {
            if (turn == 1) return picture;
            var upright = turn switch
            {
                2 => new Matrix(-1, 0, 0, 1, 0, 0),
                3 => new Matrix(-1, 0, 0, -1, 0, 0),
                4 => new Matrix(1, 0, 0, -1, 0, 0),
                5 => new Matrix(0, 1, 1, 0, 0, 0),
                6 => new Matrix(0, 1, -1, 0, 0, 0),
                7 => new Matrix(0, -1, -1, 0, 0, 0),
                _ => new Matrix(0, -1, 1, 0, 0, 0),
            };
            return new TransformedBitmap(picture, new MatrixTransform(upright));
        }

        /// <summary>Whether a picture that is none, or a broken one, can be
        /// the reason. FileFormatException is what WPF raises for a truncated
        /// or corrupt picture, OverflowException what it raised for a decode
        /// size past its limit, OutOfMemoryException what it makes of WIC's own
        /// out-of-memory result, and COMException (an ExternalException) what it
        /// makes of a WIC result it has no mapping for.</summary>
        private static bool IsOfThePicture(Exception ex)
            => ex is IOException or NotSupportedException
                or ArgumentException or InvalidOperationException or FileFormatException
                or OverflowException or OutOfMemoryException
                or System.Runtime.InteropServices.ExternalException;
    }
}
