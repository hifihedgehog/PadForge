using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A community game row's cover keeps its decoded pixels and not the
    /// file it was decoded from.
    ///
    /// <para>The cover was decoded with OnLoad from a MemoryStream over the
    /// downloaded file. The frozen BitmapImage keeps that stream as its
    /// StreamSource, and the stream keeps the file's bytes, so every row held
    /// its whole cover file beside a 90-pixel-wide decode of it.</para>
    /// </summary>
    public class CommunityPortraitBufferTests
    {
        private static readonly MethodInfo Decode = typeof(CommunityConfigsPanel)
            .GetMethod("DecodeBitmap", BindingFlags.NonPublic | BindingFlags.Static);

        [Fact]
        public void ACoverLetsGoOfTheFileItWasDecodedFrom()
        {
            var (image, file) = DecodeAndForget();
            Assert.NotNull(image);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(file.IsAlive, "the cover still holds the file it was decoded from");
            GC.KeepAlive(image);
        }

        /// <summary>The cover is pixel for pixel the one the decode that kept
        /// its file made.</summary>
        [Fact]
        public void ACoverDecodesToTheSamePixelsAsBefore()
        {
            byte[] file = Cover();
            var now = (BitmapImage)Decode.Invoke(null, new object[] { file, 90 });

            var before = new BitmapImage();
            before.BeginInit();
            before.CacheOption = BitmapCacheOption.OnLoad;
            before.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            before.StreamSource = new MemoryStream(file);
            before.DecodePixelWidth = 90;
            before.EndInit();
            before.Freeze();

            Assert.True(now.IsFrozen);
            Assert.Equal(before.PixelWidth, now.PixelWidth);
            Assert.Equal(before.PixelHeight, now.PixelHeight);
            Assert.Equal(before.Format, now.Format);
            Assert.Equal(before.DpiX, now.DpiX);
            Assert.Equal(before.DpiY, now.DpiY);
            Assert.Equal(Pixels(before), Pixels(now));
        }

        [Fact]
        public void ACoverThatIsNoPictureIsNull()
        {
            Assert.Null(Decode.Invoke(null, new object[] { new byte[] { 1, 2, 3, 4 }, 90 }));
        }

        /// <summary>The stream a cover is decoded from reads, seeks and
        /// measures as the stream under it until disposed, then reads as
        /// closed, as a disposed MemoryStream does.</summary>
        [Fact]
        public void AReleasingStreamIsTheStreamUnderItUntilDisposed()
        {
            var bytes = new byte[] { 10, 20, 30, 40, 50 };
            var s = new PadForge.Common.ReleasingStream(new MemoryStream(bytes));
            Assert.True(s.CanRead);
            Assert.True(s.CanSeek);
            Assert.True(s.CanWrite);
            Assert.Equal(5, s.Length);
            var buf = new byte[3];
            Assert.Equal(3, s.Read(buf, 0, 3));
            Assert.Equal(new byte[] { 10, 20, 30 }, buf);
            Assert.Equal(3, s.Position);
            Assert.Equal(1, s.Seek(1, SeekOrigin.Begin));
            Assert.Equal(20, s.ReadByte());

            s.Dispose();
            Assert.False(s.CanRead);
            Assert.False(s.CanSeek);
            Assert.False(s.CanWrite);
            Assert.Throws<ObjectDisposedException>(() => s.Length);
            Assert.Throws<ObjectDisposedException>(() => s.Read(buf, 0, 1));
            Assert.Throws<ObjectDisposedException>(() => s.Seek(0, SeekOrigin.Begin));
        }

        /// <summary>The file is made in here, so no frame of the test holds it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (BitmapImage Image, WeakReference File) DecodeAndForget()
        {
            byte[] file = Cover();
            var image = (BitmapImage)Decode.Invoke(null, new object[] { file, 90 });
            return (image, new WeakReference(file));
        }

        /// <summary>A 600 by 900 JPEG, the shape of Steam's library art.</summary>
        private static byte[] Cover()
        {
            const int w = 600, h = 900;
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    pixels[i] = (byte)x;
                    pixels[i + 1] = (byte)y;
                    pixels[i + 2] = (byte)(x ^ y);
                    pixels[i + 3] = 255;
                }
            var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        private static byte[] Pixels(BitmapSource image)
        {
            int stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[(long)stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            return pixels;
        }
    }
}
