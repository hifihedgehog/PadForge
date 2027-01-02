using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Puts a shell's recipe together into the atlas a model is painted
    /// with. Everything is worked out on the values as a picture stores them
    /// (sRGB), with no change to linear light, in this order for each texel
    /// whose region is not 0:
    ///
    /// <para>1. The color the shell gives the region
    /// (<see cref="ShellRegions.ColorOf"/>). Without one the family's own
    /// texel, and step 3 is left out.</para>
    ///
    /// <para>2. The front picture, when it names the region, over it by its
    /// alpha, and then the back picture the same way. The place in the
    /// picture is the texel's place on the model: across from the body's
    /// left edge to its right one for the front, from the right to the left
    /// for the back, and down from the top edge to the bottom. The box is
    /// that of MainBody.obj, on the DualShock 4 of MainBody.obj and
    /// MainBodyBack.obj together.</para>
    ///
    /// <para>3. The result times the fine shading over 128, held to 255.</para>
    ///
    /// <para>4. The layout picture over it by its alpha, texel by
    /// texel.</para>
    ///
    /// <para>5. The signs that are printed into the body atlas of the
    /// DualShock 3, over it by their alpha. They are put together first, by
    /// the steps 1 and 3 and their own maps, as the other families' picture
    /// of the signs is.</para>
    ///
    /// <para>How a picture is read: bilinear between the four texels around
    /// the place, a texel's color standing in its middle, and past the edge
    /// the edge's own. The four are weighed by their alpha, so what is clear
    /// brings no color in. A picture of more than <see cref="PictureSide"/>
    /// texels a side is scaled down first. A layout picture of another size
    /// than the atlas is scaled to it.</para>
    ///
    /// <para>How a value is rounded: the steps are worked out in single
    /// precision and rounded once, at the end, a half up.</para>
    ///
    /// <para>Where the widened edge of an island lies: Regions.png carries
    /// each island on by 4 texels, so that a texture filter finds color
    /// there. A texel of that edge belongs to no triangle and takes the
    /// place on the model of the nearest texel that does. The fine shading
    /// and the regions are widened in their own files.</para>
    ///
    /// <para>Any thread may call this. The work is spread over the
    /// processors, and the result is frozen and a copy. The family's maps stay
    /// a while for the next shell (<see cref="PixelStore"/>), and the shell's
    /// own pictures go with the atlas they lie on.</para>
    /// </summary>
    internal static class ShellComposer
    {
        /// <summary>The most room in bytes of what stays for the next shell:
        /// the maps of the DualSense Edge, which has the most.</summary>
        internal const long Most = 128L << 20;

        /// <summary>The widest and tallest a picture of a shell is
        /// read.</summary>
        internal const int PictureSide = 2048;

        /// <summary>A picture with a longer side is not read at all: every
        /// pixel would be decoded before it is scaled down. A file that
        /// brings one is no shell (<see cref="ShellFile.Read"/>).</summary>
        internal const int LongestSide = 16384;

        /// <summary>The body atlas of a shell, frozen. Null for a family
        /// that has no atlas of its own, and for a shell that cannot be
        /// put together: one with a fault, or with a picture that is
        /// none.</summary>
        internal static BitmapSource Compose(ShellDefinition shell) => Compose(shell, ShellAtlas.Body);

        /// <summary>One atlas of a shell, frozen, or null when the family has
        /// none. Pictures lie on the body's alone. The one of the signs is
        /// put together with colors alone, over the family's own signs or the
        /// shell's picture of them, whose alpha it keeps. A family whose signs
        /// are printed into the body atlas has them there.</summary>
        internal static BitmapSource Compose(ShellDefinition shell, ShellAtlas atlas)
        {
            if (shell == null || shell.Fault != ShellFault.None) return null;
            bool printed = ShellAtlasMap.Of(shell.Family) is { Printed: true };
            if (printed && atlas == ShellAtlas.Signs) return null;
            using var map = ShellAtlasMap.Use(shell.Family, atlas);
            if (map == null) return null;

            using var paint = new Paint(shell, map);
            if (atlas == ShellAtlas.Signs && !paint.TakeSigns(shell)) return null;
            if (atlas == ShellAtlas.Body && !paint.TakePictures(shell)) return null;
            if (atlas == ShellAtlas.Body && printed)
            {
                using var signsMap = ShellAtlasMap.Use(shell.Family, ShellAtlas.Signs);
                if (signsMap == null || signsMap.Width != map.Width || signsMap.Height != map.Height) return null;
                using var signs = new Paint(shell, signsMap);
                if (!signs.TakeSigns(shell)) return null;
                paint.TakePrinted(signs.Run());
            }

            // The view and the hover boxes take a texture with an alpha
            // channel for see-through, so the body's has none.
            var format = atlas == ShellAtlas.Body || atlas == ShellAtlas.Sticks ? PixelFormats.Bgr32 : PixelFormats.Bgra32;
            using var made = paint.Run();
            return made.Picture(map.Width, map.Height, format);
        }

        /// <summary>The picture of some parts of a family that has no atlas,
        /// frozen: their front half on the left and their back half on the
        /// right, each as one looks straight at it, in the frame of the
        /// whole body. For the shell itself the front has the shell's color
        /// and the back that of the back, with the pictures on them. For
        /// another region that a picture names, both halves have its color.
        /// <paramref name="own"/> is the color its parts have by themselves,
        /// for a region the shell gives none. Halves without a picture need
        /// one texel each. Null for a shell that cannot be put
        /// together.</summary>
        internal static BitmapSource ComposeHalves(ShellDefinition shell, int region = ShellRegions.IndexOfShell, Color? own = null)
        {
            if (shell == null || shell.Fault != ShellFault.None || ShellAtlasMap.Of(shell.Family) is not { Body: null } art) return null;
            using var front = Side.Read(shell.Front?.Bytes, mirrored: false);
            using var back = Side.Read(shell.Back?.Bytes, mirrored: true);
            if (front == null && shell.Front?.Bytes != null || back == null && shell.Back?.Bytes != null) return null;

            Vector3 Under(int half)
            {
                Color color = ShellRegions.ColorOf(shell, half) ?? own ?? art.Own;
                return new Vector3(color.R, color.G, color.B);
            }
            int left = region, right = region == ShellRegions.IndexOfShell ? ShellRegions.IndexOfBack : region;
            var under = new[] { Under(left), Under(right) };
            var fronts = new[] { LiesOn(shell.Front, left), LiesOn(shell.Front, right) };
            var backs = new[] { LiesOn(shell.Back, left), LiesOn(shell.Back, right) };

            int half = 1, height = 1;
            if (fronts[0] || fronts[1] || backs[0] || backs[1])
            {
                var box = ShellAtlasMap.FrameOf(shell.Family);
                half = PictureSide / 2;
                height = Math.Clamp((int)Math.Round(half * box.SizeZ / box.SizeX), 1, PictureSide);
            }
            using var made = new PixelBlock(2 * half * height);
            Parallel.For(0, height, y =>
            {
                var row = made.Pixels.Slice(y * 2 * half, 2 * half);
                for (int x = 0; x < row.Length; x++)
                {
                    int side = x < half ? 0 : 1;
                    float across = (x - side * half + 0.5f) / half;
                    // The back half runs from the body's right to its left.
                    var place = new Vector2(side == 0 ? across : 1 - across, (y + 0.5f) / height);
                    Vector3 color = under[side];
                    if (fronts[side]) color = Paint.Over(front.At(place), color);
                    if (backs[side]) color = Paint.Over(back.At(place), color);
                    row[x] = 0xFF000000 | Paint.Texel(color);
                }
            });
            return made.Picture(2 * half, height, PixelFormats.Bgr32);
        }

        /// <summary>What the inside of such a shell shows, frozen, for the
        /// coordinates of its halves: the color of each half in the place of
        /// the other, without the side pictures. Through a gap in the back one
        /// looks at the inside of the front, and it has the color of what is
        /// around the gap. <paramref name="width"/> is that of the picture of
        /// the halves, so the same coordinates stay inside their half. Null
        /// for a family with an atlas.</summary>
        internal static BitmapSource ComposeInside(ShellDefinition shell, int width)
        {
            if (shell == null || ShellAtlasMap.Of(shell.Family) is not { Body: null } art) return null;
            uint ColorOf(int region)
            {
                Color color = ShellRegions.ColorOf(shell, region) ?? art.Own;
                return 0xFF000000 | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
            }
            var made = new uint[width];
            Array.Fill(made, ColorOf(ShellRegions.IndexOfBack), 0, width / 2);
            Array.Fill(made, ColorOf(ShellRegions.IndexOfShell), width / 2, width - width / 2);
            var picture = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgr32, null, made, width * 4);
            picture.Freeze();
            return picture;
        }

        /// <summary>A color as 0x00RRGGBB, each channel held to 0 to 255 and
        /// rounded, a half up.</summary>
        internal static uint Texel(Vector3 color) => Paint.Texel(color);

        /// <summary>Whether a picture lies on a region.</summary>
        internal static bool LiesOn(ShellPicture picture, int region)
        {
            // 0 is no region, and also the number of a name that is none.
            if (region > 0 && picture?.Bytes != null)
                foreach (string name in picture.On)
                    if (ShellRegions.IndexOf(name) == region) return true;
            return false;
        }

        /// <summary>The same texels when they have the size asked for. Others
        /// are read the way a side picture is, into a new block, and theirs is
        /// disposed.</summary>
        internal static PixelBlock Scaled(PixelBlock texels, int ownWidth, int ownHeight, int width, int height)
        {
            if (ownWidth == width && ownHeight == height) return texels;
            using var from = new Side(texels, ownWidth, ownHeight, Mirrored: false);
            var made = new PixelBlock(width * height);
            Parallel.For(0, height, y =>
            {
                var row = made.Pixels.Slice(y * width, width);
                for (int x = 0; x < row.Length; x++)
                {
                    Vector4 weighed = from.At(new Vector2((x + 0.5f) / width, (y + 0.5f) / height));
                    if (weighed.W <= 0) continue;
                    row[x] = (uint)Math.Clamp(weighed.W * 255 + 0.5f, 0f, 255f) << 24
                        | Paint.Texel(new Vector3(weighed.X, weighed.Y, weighed.Z) / weighed.W);
                }
            });
            return made;
        }

        /// <summary>A side picture as it is read: straight colors are
        /// multiplied by their alpha, so four texels can be mixed. The back's
        /// is <paramref name="Mirrored"/>: it runs from right to
        /// left.</summary>
        internal sealed record Side(PixelBlock Texels, int Width, int Height, bool Mirrored) : IDisposable
        {
            /// <summary>Null for no bytes and for a picture that is
            /// none.</summary>
            internal static Side Read(byte[] bytes, bool mirrored)
                => BoundedBitmap.BlockFromBytes(bytes, PictureSide, PictureSide, LongestSide, out int width, out int height) is { } texels
                    ? new Side(texels, width, height, mirrored) : null;

            public void Dispose() => Texels.Dispose();

            /// <summary>The color at a place, red, green and blue already
            /// weighed by the alpha, which comes fourth, 0 to 1.</summary>
            internal Vector4 At(Vector2 place)
            {
                ReadOnlySpan<uint> texels = Texels.Pixels;
                float x = (Mirrored ? 1 - place.X : place.X) * Width - 0.5f, y = place.Y * Height - 0.5f;
                float left = MathF.Floor(x), top = MathF.Floor(y);
                float fx = x - left, fy = y - top;
                int xa = Math.Clamp((int)left, 0, Width - 1), xb = Math.Clamp((int)left + 1, 0, Width - 1);
                int ya = Math.Clamp((int)top, 0, Height - 1) * Width, yb = Math.Clamp((int)top + 1, 0, Height - 1) * Width;
                return (Weighed(texels[ya + xa]) * (1 - fx) + Weighed(texels[ya + xb]) * fx) * (1 - fy)
                     + (Weighed(texels[yb + xa]) * (1 - fx) + Weighed(texels[yb + xb]) * fx) * fy;
            }

            private static Vector4 Weighed(uint texel)
            {
                float alpha = (texel >> 24) / 255f;
                return new Vector4((texel >> 16 & 255) * alpha, (texel >> 8 & 255) * alpha, (texel & 255) * alpha, alpha);
            }
        }

        /// <summary>One atlas being put together. The shell's pictures go with
        /// it.</summary>
        private sealed class Paint : IDisposable
        {
            private readonly ShellAtlasMap _map;
            /// <summary>What goes with the paint.</summary>
            private readonly List<IDisposable> _own = new();
            /// <summary>By region: the color, and whether there is one.</summary>
            private readonly Vector3[] _color = new Vector3[256];
            private readonly bool[] _colored = new bool[256];
            /// <summary>By region with a color and no picture: the finished
            /// texel for each value of the fine shading.</summary>
            private readonly uint[][] _plain = new uint[256][];
            private readonly Side[] _front = new Side[256], _back = new Side[256];
            private bool _sides;
            /// <summary>By region: whether the picture of the signs is clear
            /// there, since the shell leaves the sign out.</summary>
            private readonly bool[] _clear = new bool[256];
            /// <summary>The caps whose letter the shell leaves out
            /// (<see cref="ShellCaps"/>).</summary>
            private Vector2[] _blank = Array.Empty<Vector2>();
            private PixelBlock _layout;
            /// <summary>Signs that lie over the finished body, or null.</summary>
            private PixelBlock _printed;
            /// <summary>What the shell is laid on in place of the family's own
            /// picture: the shell's own signs, or null.</summary>
            private PixelBlock _under;

            internal Paint(ShellDefinition shell, ShellAtlasMap map)
            {
                _map = map;
                for (int r = 1; r < ShellRegions.Names.Length; r++)
                    if (ShellRegions.ColorOf(shell, r) is { } color)
                    {
                        _colored[r] = true;
                        _color[r] = new Vector3(color.R, color.G, color.B);
                        var plain = _plain[r] = new uint[256];
                        for (int shade = 0; shade < 256; shade++) plain[shade] = Texel(_color[r] * (shade / 128f));
                    }
            }

            /// <summary>Reads the shell's pictures. False when one of them
            /// is no picture.</summary>
            internal bool TakePictures(ShellDefinition shell)
            {
                _blank = ShellCaps.BlankIn(shell);
                if (!Take(shell.Front, _front, mirrored: false) || !Take(shell.Back, _back, mirrored: true)) return false;
                return shell.LayoutBytes == null || (_layout = Whole(shell.LayoutBytes)) != null;
            }

            /// <summary>Puts the shell's own picture of the signs in the
            /// place of the family's, without the signs the shell leaves out.
            /// False when it is no picture.</summary>
            internal bool TakeSigns(ShellDefinition shell)
            {
                for (int r = 1; r < ShellRegions.Names.Length; r++) _clear[r] = ShellRegions.LeavesOut(shell, r);
                return shell.SignsBytes == null || (_under = Whole(shell.SignsBytes)) != null;
            }

            internal void TakePrinted(PixelBlock signs) => _own.Add(_printed = signs);

            /// <summary>A picture over the whole atlas, or null for one that is
            /// none.</summary>
            private PixelBlock Whole(byte[] bytes)
            {
                if (BoundedBitmap.BlockFromBytes(bytes, _map.Width, _map.Height, LongestSide, out int width, out int height) is not { } texels) return null;
                texels = Scaled(texels, width, height, _map.Width, _map.Height);
                _own.Add(texels);
                return texels;
            }

            private bool Take(ShellPicture picture, Side[] by, bool mirrored)
            {
                if (picture?.Bytes == null) return true;
                if (Side.Read(picture.Bytes, mirrored) is not { } side) return false;
                _own.Add(side);
                foreach (string name in picture.On)
                    if (ShellRegions.IndexOf(name) is > 0 and int region)
                    {
                        by[region] = side;
                        _sides = true;
                    }
                return true;
            }

            /// <summary>Every texel of the atlas.</summary>
            internal PixelBlock Run()
            {
                var made = new PixelBlock(_map.Width * _map.Height);
                var places = _sides ? _map.Places : null;
                Parallel.For(0, _map.Height, y => Row(made, places, y * _map.Width));
                PixelStore.Keep(_map, _map.Size, Most);
                return made;
            }

            public void Dispose()
            {
                foreach (var own in _own) own.Dispose();
            }

            private void Row(PixelBlock block, PixelBlock placesBlock, int from)
            {
                int width = _map.Width;
                Span<uint> made = block.Pixels.Slice(from, width);
                ReadOnlySpan<uint> own = (_under ?? _map.Base).Pixels.Slice(from, width);
                ReadOnlySpan<uint> layout = _layout == null ? default : _layout.Pixels.Slice(from, width), signs = _printed == null ? default : _printed.Pixels.Slice(from, width);
                ReadOnlySpan<byte> regions = _map.Regions.Slice(from, width), detail = _map.Detail.Slice(from, width);
                ReadOnlySpan<Vector2> places = placesBlock == null ? default : placesBlock.As<Vector2>().Slice(from, width);
                for (int i = 0; i < made.Length; i++)
                {
                    uint under = own[i];
                    int region = regions[i];
                    if (_clear[region]) continue;
                    int shade = detail[i];
                    if (_blank.Length > 0 && region == ShellRegions.IndexOfButtons && IsBlank((i + 0.5f) / width, (from / width + 0.5f) / _map.Height))
                    {
                        under = under & 0xFF000000 | ShellCaps.Color;
                        shade = ShellCaps.Shade;
                    }
                    uint laid = layout.IsEmpty || region == 0 ? 0 : layout[i], sign = signs.IsEmpty ? 0 : signs[i];
                    bool above = laid >> 24 != 0 || sign >> 24 != 0;
                    if (region == 0 && !above)
                    {
                        made[i] = under;
                        continue;
                    }
                    Side front = _front[region], back = _back[region];
                    uint alpha = under & 0xFF000000;
                    if (front == null && back == null && !above)
                    {
                        made[i] = _colored[region] ? alpha | _plain[region][shade] : under;
                        continue;
                    }

                    Vector3 color = _colored[region] ? _color[region] : Rgb(under);
                    if (front != null) color = Over(front.At(places[i]), color);
                    if (back != null) color = Over(back.At(places[i]), color);
                    if (_colored[region]) color = Vector3.Min(color * (shade / 128f), new Vector3(255));
                    if (laid >> 24 != 0) color = Mix(Rgb(laid), color, (laid >> 24) / 255f);
                    if (sign >> 24 != 0) color = Mix(Rgb(sign), color, (sign >> 24) / 255f);
                    made[i] = alpha | Texel(color);
                }
            }

            /// <summary>Whether a texel lies on a cap without its
            /// letter.</summary>
            private bool IsBlank(float x, float y)
            {
                foreach (Vector2 middle in _blank)
                    if (Vector2.DistanceSquared(new Vector2(x, y), middle) < ShellCaps.Radius * ShellCaps.Radius) return true;
                return false;
            }

            private static Vector3 Rgb(uint texel) => new(texel >> 16 & 255, texel >> 8 & 255, texel & 255);

            private static Vector3 Mix(Vector3 top, Vector3 under, float share) => top * share + under * (1 - share);

            internal static Vector3 Over(Vector4 weighed, Vector3 under)
                => new Vector3(weighed.X, weighed.Y, weighed.Z) + under * (1 - weighed.W);

            /// <summary>The three colors as 0x00RRGGBB, each held to 0 to
            /// 255 and rounded, a half up.</summary>
            internal static uint Texel(Vector3 color)
            {
                static uint Channel(float v) => (uint)Math.Clamp(v + 0.5f, 0f, 255f);
                return Channel(color.X) << 16 | Channel(color.Y) << 8 | Channel(color.Z);
            }
        }

        /// <summary>The layout of a family's atlas with its parts outlined,
        /// for people who paint a layout picture: each region in a color of
        /// its own over the fine shading, a line between two regions, and
        /// clear ground where no part reads. Null for a family that has no
        /// atlas.</summary>
        internal static BitmapSource Template(string family)
        {
            using var map = ShellAtlasMap.Use(family, ShellAtlas.Body);
            if (map == null) return null;
            int width = map.Width, height = map.Height;
            using var made = new PixelBlock(width * height);
            Parallel.For(0, height, y =>
            {
                ReadOnlySpan<byte> regions = map.Regions, detail = map.Detail;
                var row = made.Pixels.Slice(y * width, width);
                for (int x = 0; x < row.Length; x++)
                {
                    int i = y * width + x, region = regions[i];
                    if (region == 0) continue;
                    bool edge = x == 0 || y == 0 || x == width - 1 || y == height - 1
                        || regions[i - 1] != region || regions[i + 1] != region
                        || regions[i - width] != region || regions[i + width] != region;
                    row[x] = edge ? 0xFF101418 : 0xFF000000 | TemplateColor(region, detail[i]);
                }
            });
            return made.Picture(width, height, PixelFormats.Bgra32);
        }

        /// <summary>A pale color per region, told apart by its hue, times
        /// the fine shading.</summary>
        private static uint TemplateColor(int region, int shade)
        {
            // Steps of the golden angle keep neighbors in the table apart.
            Color pale = new Themes.Lch(0.86, 0.075, region * 137.508).ToColor();
            uint Channel(byte v) => (uint)Math.Clamp(v * shade / 128, 0, 255);
            return Channel(pale.R) << 16 | Channel(pale.G) << 8 | Channel(pale.B);
        }
    }
}
