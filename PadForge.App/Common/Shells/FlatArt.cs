using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Views;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// What a controller's 2D folder brings so that <see cref="FlatPicture"/>
    /// can show it in every colorway. The art scripts write it
    /// (tools/flat_art.py).
    ///
    /// <para>look.json has the plain color of each region and the paints of
    /// each picture. NAME.map.png says of each pixel which two paints it is
    /// made of, how much of it is the first, and how far it covers. Three
    /// more pictures lead each pixel to a place: NAME.at.png to one on the
    /// model's atlas, NAME.on.png to one on the model as one looks straight
    /// at its front, and NAME.signs.png to one on the picture of the signs.
    /// Beside the place stands the region that lies there. A picture that
    /// has no use for one of the three comes without it.</para>
    /// </summary>
    internal sealed class FlatArt
    {
        /// <summary>The region of a place that fits every paint. The
        /// controllers without an atlas have it.</summary>
        internal const int Any = 31;

        /// <summary>A place runs from 0 to this, across and down.</summary>
        internal const int Places = 8191;

        /// <summary>A paint: a fixed color when the region is 0, and else the
        /// region with a step, lighter above zero and darker below it, and
        /// the color it has when the colorway gives the region none. That of
        /// a light sign can be another one where the part it stands on is
        /// light: <paramref name="On"/> is the region of the part, or 0, and
        /// <paramref name="Dark"/> the color.</summary>
        internal readonly record struct Paint(int Region, float Step, Vector3 Color, int On = 0, Vector3 Dark = default);

        private readonly Dictionary<string, Paint[]> _pictures = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Opens a file of the 2D art. A test puts a folder of its
        /// own here.</summary>
        internal static Func<string, Stream> Open = EmbeddedBitmaps.Open;

        private static readonly Dictionary<string, FlatArt> s_folders = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A folder's, or null when it brings none.</summary>
        internal static FlatArt Of(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            lock (s_folders)
            {
                if (!s_folders.TryGetValue(folder, out var art)) s_folders[folder] = art = Read(folder);
                return art;
            }
        }

        /// <summary>The paints of a picture by its name without the ending,
        /// or null when its colors stay as they are.</summary>
        internal Paint[] PaintsOf(string name) => _pictures.GetValueOrDefault(name);

        /// <summary>The pictures that change with the colorway.</summary>
        internal IReadOnlyCollection<string> Names => _pictures.Keys;

        private static FlatArt Read(string folder)
        {
            try
            {
                using var stream = Open("2DModels/" + folder + "/look.json");
                if (stream == null) return null;
                using var document = JsonDocument.Parse(stream);
                var plain = new Dictionary<string, Vector3>();
                foreach (var color in document.RootElement.GetProperty("colors").EnumerateObject()) plain[color.Name] = Rgb(color.Value);
                var art = new FlatArt();
                foreach (var picture in document.RootElement.GetProperty("pictures").EnumerateObject())
                {
                    var paints = new List<Paint>();
                    foreach (var paint in picture.Value.EnumerateArray())
                    {
                        if (paint.TryGetProperty("color", out var color))
                        {
                            paints.Add(new Paint(0, 0, Rgb(color)));
                            continue;
                        }
                        string region = paint.GetProperty("region").GetString();
                        bool turns = paint.TryGetProperty("dark", out var dark);
                        paints.Add(new Paint(ShellRegions.IndexOf(region), paint.GetProperty("step").GetSingle(),
                            paint.TryGetProperty("plain", out var own) ? Rgb(own) : plain[region],
                            turns ? ShellRegions.IndexOf(paint.GetProperty("on").GetString()) : 0, turns ? Rgb(dark) : default));
                    }
                    art._pictures[picture.Name] = paints.ToArray();
                }
                return art;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException)
            {
                Debug.WriteLine("The look of " + folder + " cannot be read: " + ex.Message);
                return null;
            }
        }

        private static Vector3 Rgb(JsonElement text)
        {
            int value = Convert.ToInt32(text.GetString().Substring(1), 16);
            return new Vector3(value >> 16 & 255, value >> 8 & 255, value & 255);
        }

        // ─────────────────────────────────────────────
        //  The maps of one picture
        // ─────────────────────────────────────────────

        /// <summary>One file of numbers, a pixel in each.</summary>
        internal sealed record Map(int Width, int Height, PixelBlock Block)
        {
            internal ReadOnlySpan<uint> Pixels => Block.Pixels;
        }

        /// <summary>The maps of one picture, each read when something first
        /// asks for it. One that the picture does not have is null.</summary>
        internal sealed class Sheet : PixelStock
        {
            /// <summary>0xAARRGGBB: how far a pixel covers, its two paints
            /// and the share of the first.</summary>
            internal readonly Lazy<Map> Shares;

            /// <summary>A place is the region in the top six bits, then 13
            /// bits across and 13 down.</summary>
            internal readonly Lazy<Map> Atlas, Front, Signs;

            /// <summary><paramref name="path"/> is the picture's without the
            /// ending. Of each <paramref name="every"/> pixels across and
            /// down the middle one is read.</summary>
            internal Sheet(string path, int every)
            {
                Shares = new(() => Read(path + ".map.png", every));
                Atlas = new(() => Read(path + ".at.png", every));
                Front = new(() => Read(path + ".on.png", every));
                Signs = new(() => Read(path + ".signs.png", every));
            }

            /// <summary>What was read.</summary>
            private IEnumerable<PixelBlock> Blocks
                => new[] { Shares, Atlas, Front, Signs }.Where(map => map.IsValueCreated && map.Value != null).Select(map => map.Value.Block);

            internal override long Size => Blocks.Sum(block => block.Size);

            internal override void Free()
            {
                foreach (var block in Blocks) block.Dispose();
            }
        }

        /// <summary>How many rows are unpacked at a time.</summary>
        private const int Band = 64;

        /// <summary>Reads a map. A band of rows is unpacked and put into
        /// numbers before the next one, so that the picture as the file holds
        /// it never stands in memory as a whole. Call it on a thread that ends
        /// its dispatcher.</summary>
        private static Map Read(string path, int every)
        {
            using var stream = Open(path);
            if (stream == null) return null;
            BitmapSource picture = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames[0];
            bool places = picture.Format == PixelFormats.Rgb48;
            if (!places && picture.Format != PixelFormats.Bgra32) throw new FormatException(path + " is no map.");
            int width = picture.PixelWidth, height = picture.PixelHeight, across = width / every, down = height / every;
            int stride = width * (places ? 6 : 4);
            var made = new PixelBlock(across * down);
            byte[] band = ArrayPool<byte>.Shared.Rent(stride * Band);
            try
            {
                for (int top = 0, y = every / 2; top < height && y < down * every; top += Band)
                {
                    int rows = Math.Min(Band, height - top);
                    picture.CopyPixels(new Int32Rect(0, top, width, rows), band, stride, 0);
                    for (; y < top + rows && y < down * every; y += every)
                    {
                        var row = band.AsSpan((y - top) * stride, stride);
                        var into = made.Pixels.Slice(y / every * across, across);
                        if (places)
                        {
                            var from = MemoryMarshal.Cast<byte, ushort>(row);
                            for (int x = 0, k = every / 2 * 3; x < into.Length; x++, k += every * 3)
                                into[x] = (uint)from[k + 2] << 26 | (uint)from[k] << 13 | from[k + 1];
                        }
                        else
                        {
                            var from = MemoryMarshal.Cast<byte, uint>(row);
                            for (int x = 0, k = every / 2; x < into.Length; x++, k += every) into[x] = from[k];
                        }
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(band); }
            return new Map(across, down, made);
        }
    }
}
