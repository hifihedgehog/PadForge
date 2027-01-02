using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Room in memory for pixels of four bytes or for other small values. All
    /// of it is zero at first, and it goes back to Windows when the block is
    /// disposed.
    ///
    /// <para>A controller in a colorway is put together from 15 to 210 MB of
    /// maps and pictures. As arrays they stayed until .NET collected them, and
    /// it lets large arrays grow to several times what is in use first: three
    /// hundred flat pictures in a row took the tests to 5 GB.</para>
    /// </summary>
    internal sealed unsafe class PixelBlock : IDisposable
    {
        private uint* _first;
        private int _length;
        private static long s_all;

        /// <summary><paramref name="length"/> counts pixels.</summary>
        internal PixelBlock(int length)
        {
            _first = (uint*)NativeMemory.AllocZeroed((nuint)length, sizeof(uint));
            _length = length;
            Interlocked.Add(ref s_all, Size);
        }

        /// <summary>The pixels. There are none once the block is
        /// disposed.</summary>
        internal Span<uint> Pixels => new(_first, _length);

        /// <summary>The same room as values of another kind.</summary>
        internal Span<T> As<T>() where T : unmanaged => new(_first, checked((int)(Size / sizeof(T))));

        /// <summary>Its room in bytes.</summary>
        internal long Size => 4L * _length;

        /// <summary>The room of every block there is.</summary>
        internal static long All => Interlocked.Read(ref s_all);

        /// <summary>Fills the block with a picture of its size, a pixel as
        /// 0xAARRGGBB.</summary>
        internal void Take(BitmapSource picture)
            => TakeAsItIs(picture.Format == PixelFormats.Bgra32 ? picture : new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0));

        /// <summary>Fills the block with the values of a picture in the
        /// picture's own format.</summary>
        internal void TakeAsItIs(BitmapSource picture)
            => picture.CopyPixels(new Int32Rect(0, 0, picture.PixelWidth, picture.PixelHeight), (IntPtr)_first, checked((int)Size),
                (picture.PixelWidth * picture.Format.BitsPerPixel + 7) / 8);

        /// <summary>A frozen picture of the pixels. It has a copy of them and
        /// stays when the block goes.</summary>
        internal BitmapSource Picture(int width, int height, PixelFormat format)
        {
            var picture = BitmapSource.Create(width, height, 96, 96, format, null, (IntPtr)_first, checked((int)Size), width * 4);
            picture.Freeze();
            return picture;
        }

        public void Dispose()
        {
            Interlocked.Add(ref s_all, -Size);
            NativeMemory.Free(_first);
            _first = null;
            _length = 0;
            GC.SuppressFinalize(this);
        }

        /// <summary>For one that nobody disposed.</summary>
        ~PixelBlock() => Dispose();
    }

    /// <summary>Blocks that several pictures are made of. Whoever asks the
    /// store for them uses them until it disposes them, and so does the store
    /// while they wait there for the next picture (<see cref="PixelStore"/>).
    /// The last one to go frees them.</summary>
    internal abstract class PixelStock : IDisposable
    {
        /// <summary>What they are found under.</summary>
        internal object Key;

        internal int Users;

        /// <summary>The room of the blocks in bytes.</summary>
        internal abstract long Size { get; }

        internal abstract void Free();

        public void Dispose() => PixelStore.Leave(this);
    }

    /// <summary>
    /// The maps and the colorways somebody works with, each of them once, and
    /// what was used last. That stays until <see cref="Seconds"/> seconds after
    /// its last use, so that the next colorway and the next picture of the same
    /// one are quick, and it is limited in size. Nothing runs while nobody asks
    /// for a picture. Any thread may ask.
    /// </summary>
    internal static class PixelStore
    {
        private const int Seconds = 20;

        private static readonly Dictionary<object, PixelStock> s_used = new();
        private static readonly LinkedList<(object What, long Size)> s_kept = new();

        /// <summary>It runs once, after the last use.</summary>
        private static readonly Timer s_end = new(static _ => Forget());

        /// <summary>What stands under a key and still fits, or a new one,
        /// which reads nothing yet. The caller disposes it when it is done
        /// with it.</summary>
        internal static T Use<T>(object key, Func<T, bool> fits, Func<T> make) where T : PixelStock
        {
            lock (s_used)
            {
                if (!s_used.TryGetValue(key, out var stock) || !fits((T)stock))
                {
                    s_used[key] = stock = make();
                    stock.Key = key;
                }
                stock.Users++;
                return (T)stock;
            }
        }

        internal static void Leave(PixelStock stock)
        {
            lock (s_used)
            {
                if (--stock.Users > 0) return;
                if (s_used.TryGetValue(stock.Key, out var standing) && ReferenceEquals(standing, stock)) s_used.Remove(stock.Key);
            }
            stock.Free();
        }

        /// <summary>Holds something that was used just now, and of what was
        /// used before it as much as fits into <paramref name="most"/> bytes
        /// together with it.</summary>
        internal static void Keep(object what, long size, long most)
        {
            lock (s_kept)
            {
                if (what is PixelStock stock)
                    lock (s_used) stock.Users++;
                long all = size;
                for (var node = s_kept.First; node != null;)
                {
                    var next = node.Next;
                    if (ReferenceEquals(node.Value.What, what) || (all += node.Value.Size) > most) Drop(node);
                    node = next;
                }
                s_kept.AddFirst((what, size));
                s_end.Change(Seconds * 1000, Timeout.Infinite);
            }
        }

        /// <summary>Lets go of everything that waits for the next
        /// picture.</summary>
        internal static void Forget()
        {
            lock (s_kept)
                while (s_kept.First is { } node) Drop(node);
        }

        private static void Drop(LinkedListNode<(object What, long Size)> node)
        {
            s_kept.Remove(node);
            if (node.Value.What is PixelStock stock) Leave(stock);
        }
    }
}
