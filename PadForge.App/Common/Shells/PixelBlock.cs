using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Pixels of four bytes in a block of memory that goes back to Windows
    /// when it is freed.
    ///
    /// <para>A flat picture in a colorway is made of 15 to 80 MB of maps and
    /// pictures. As arrays they stayed until .NET collected them, and it lets
    /// large arrays grow to several times what is in use first: three hundred
    /// pictures in a row took the tests to 5 GB.</para>
    /// </summary>
    internal sealed unsafe class PixelBlock
    {
        private uint* _first;
        private int _length;
        private static long s_all;

        internal PixelBlock(int length)
        {
            _first = (uint*)NativeMemory.Alloc((nuint)length, sizeof(uint));
            _length = length;
            Interlocked.Add(ref s_all, Size);
        }

        /// <summary>The pixels. There are none once the block is
        /// freed.</summary>
        internal Span<uint> Pixels => new(_first, _length);

        /// <summary>Its room in bytes.</summary>
        internal long Size => 4L * _length;

        /// <summary>The room of every block there is.</summary>
        internal static long All => Interlocked.Read(ref s_all);

        /// <summary>Fills the block with a picture of its size.</summary>
        internal void Take(BitmapSource picture)
        {
            if (picture.Format != PixelFormats.Bgra32) picture = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            picture.CopyPixels(new System.Windows.Int32Rect(0, 0, picture.PixelWidth, picture.PixelHeight), (IntPtr)_first, checked((int)Size), picture.PixelWidth * 4);
        }

        internal void Free()
        {
            Interlocked.Add(ref s_all, -Size);
            NativeMemory.Free(_first);
            _first = null;
            _length = 0;
            GC.SuppressFinalize(this);
        }

        /// <summary>For one that nobody freed.</summary>
        ~PixelBlock() => Free();
    }

    /// <summary>Blocks that several pictures are made of. Whoever works with
    /// them counts as a user, and so does the place where they wait for the
    /// next picture. The last one to go frees them.</summary>
    internal abstract class PixelStock
    {
        /// <summary>What they are found under.</summary>
        internal object Key;

        internal int Users;

        /// <summary>The room of the blocks in bytes.</summary>
        internal abstract long Size { get; }

        internal abstract void Free();
    }
}
