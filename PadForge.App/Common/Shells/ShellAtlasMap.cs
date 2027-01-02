using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Models3D;

namespace PadForge.Common.Shells
{
    /// <summary>The atlases a model can be painted with. Every family with
    /// a recipe has the body's, most have the signs', and the others belong
    /// to a few.</summary>
    internal enum ShellAtlas { Body, Signs, Clear, Sticks }

    /// <summary>
    /// What <see cref="ShellComposer"/> works on for one atlas of a family:
    /// the family's own picture, the region of each texel, the fine shading
    /// of the real surface, and for the body the place each texel has on the
    /// model. All of it comes from the files in the program: the family's
    /// base folder and the folder Shell beside it.
    ///
    /// <para>A map is large, 56 MB for a body with its places. So it goes
    /// back to Windows a while after its last use (<see cref="PixelStore"/>).
    /// Two shells of a family put together one after the other share it, as
    /// the builder does at each change of a color.</para>
    /// </summary>
    internal sealed class ShellAtlasMap : PixelStock
    {
        /// <summary>Where a family's art lies: the folder of its base look,
        /// the name of its body atlas or null for a family that has a color
        /// per part, the meshes whose box a front or back picture spans, and
        /// the meshes that read another picture than the body atlas or
        /// none. Printed says that signs are printed into the body atlas, so
        /// that the folder Shell has them cut out, in Signs.png. Own is the
        /// color the body has by itself in a family without an atlas, Case are
        /// the parts beside MainBody that its shell is made of, and Rear the
        /// parts of the back that a back picture covers too.</summary>
        internal sealed record Family(string Folder, string Body, string[] Box, string[] NotBody,
            bool Printed = false, Color Own = default, string[] Case = null, string[] Rear = null)
        {
            /// <summary>Whether a part belongs to the shell of a family
            /// without an atlas, and so lies in the picture of its two
            /// halves.</summary>
            internal bool IsCase(string part) => part == "MainBody" || Case != null && Array.IndexOf(Case, part) >= 0;
        }

        private static readonly Dictionary<string, Family> s_families = new(StringComparer.OrdinalIgnoreCase)
        {
            ["XboxSeries"] = new("XboxSeries.Carbon", "Body", new[] { "MainBody" }, Array.Empty<string>()),
            ["DualSense"] = new("DualSense.White", "Body", new[] { "MainBody" }, new[] { "MuteButton" }),
            ["DualSenseEdge"] = new("DualSenseEdge.Edge", "Body", new[] { "MainBody" },
                new[] { "MuteButton", "StickHousing", "LeftFnButton", "RightFnButton", "Joystick-", "LeftStickClick", "RightStickClick" }),
            // The DualShock 4's front and back are two meshes.
            ["DS4"] = new("DS4.JetBlack", "Body", new[] { "MainBody", "MainBodyBack" }, Array.Empty<string>()),
            ["DS3"] = new("DS3", "Body", new[] { "MainBody" }, new[] { "SonyLogo", "SpecialIcon", "Words", "Label" }, Printed: true),
            ["SwitchPro"] = new("SwitchPro", "SwitchPro_Diffuse", new[] { "MainBody" }, new[] { "InnerLiner", "LED", "ChargeLamp", "Logo", "BackPrint" }),
            ["Switch2Pro"] = new("Switch2Pro", "Switch2Pro_Diffuse", new[] { "MainBody" }, new[] { "WellFill", "InnerLiner", "LED", "Logo" }),
            // Both motors are the lower ends of the grips there. The other
            // families' motors lie inside the closed body.
            ["Xbox360"] = new("XBOX360", null, new[] { "MainBody" }, Array.Empty<string>(),
                Own: Color.FromRgb(0xE4, 0xE5, 0xE2), Case: new[] { "MotorLeft", "MotorRight" }),
            // The glossy field of the first Steam Controller is cut out of
            // its body, and its grip buttons are the wings of the rear.
            ["SteamController"] = new("SteamController", null, new[] { "MainBody" }, Array.Empty<string>(),
                Own: Color.FromRgb(0x20, 0x22, 0x24), Case: new[] { GlossyField }, Rear: new[] { "LeftGrip", "RightGrip" }),
            ["SteamController2"] = new("SteamController2", null, new[] { "MainBody" }, Array.Empty<string>(), Own: Color.FromRgb(0x20, 0x22, 0x24)),
            ["SteamDeck"] = new("SteamDeck", null, new[] { "MainBody" }, Array.Empty<string>(), Own: Color.FromRgb(0x20, 0x22, 0x24)),
        };

        /// <summary>The polished black field on the front of the first Steam
        /// Controller. It keeps its black until a shell gives the front a
        /// color or a picture.</summary>
        internal const string GlossyField = "MainBody-Gloss";

        /// <summary>A family's art, or null for a key that is no
        /// family's.</summary>
        internal static Family Of(string family) => family != null && s_families.TryGetValue(family, out var art) ? art : null;

        /// <summary>The frame a front and a back picture are cut to, in the
        /// model's own coordinates: X runs to the right and Z up as one
        /// looks at the front. It is the box of MainBody, with MainBodyBack
        /// on the DualShock 4. The front picture runs from X to X + SizeX,
        /// the back picture the other way, and both down from Z + SizeZ to
        /// Z. Empty for a key that is no family's. Any thread may
        /// ask.</summary>
        internal static Rect3D FrameOf(string family)
        {
            var box = Rect3D.Empty;
            if (Of(family) is { } art)
                foreach (string part in art.Box)
                    if (ControllerModelBase.MeshesOf(art.Folder, part) is { } group) box.Union(group.Bounds);
            return box;
        }

        internal int Width, Height;
        /// <summary>The family's own picture, a texel as 0xAARRGGBB.</summary>
        internal PixelBlock Base { get; private set; }
        /// <summary>The region of each texel, by its number. The islands
        /// reach 4 texels past the triangles that use them.</summary>
        internal ReadOnlySpan<byte> Regions => _regions.As<byte>();
        /// <summary>The fine shading: 128 leaves a color as it is.</summary>
        internal ReadOnlySpan<byte> Detail => _detail.As<byte>();

        private readonly string _family;
        private readonly ShellAtlas _atlas;
        private readonly object _gate = new();
        private bool _isRead;
        private PixelBlock _regions, _detail, _places;

        private ShellAtlasMap(string family, ShellAtlas atlas) => (_family, _atlas) = (family, atlas);

        /// <summary>The map of a family's atlas, or null when the family has
        /// no such atlas or no recipe for it. The caller disposes it when it is
        /// done with it. Who asks for one while it is read waits for
        /// it.</summary>
        internal static ShellAtlasMap Use(string family, ShellAtlas atlas)
        {
            if (Of(family)?.Body == null) return null;
            var map = PixelStore.Use((family, atlas), static _ => true, () => new ShellAtlasMap(family, atlas));
            bool isThere = false;
            try { isThere = map.Read(); }
            finally
            {
                if (!isThere) map.Dispose();
            }
            return isThere ? map : null;
        }

        /// <summary>Whether a family has an atlas with a recipe.</summary>
        internal static bool Has(string family, ShellAtlas atlas)
        {
            using var map = Use(family, atlas);
            return map != null;
        }

        private IEnumerable<PixelBlock> Blocks => new[] { Base, _regions, _detail, _places }.Where(block => block != null);

        internal override long Size => Blocks.Sum(block => block.Size);

        internal override void Free()
        {
            foreach (var block in Blocks) block.Dispose();
        }

        /// <summary>Reads the files, once. False when one is not
        /// there.</summary>
        private bool Read()
        {
            lock (_gate)
            {
                if (_isRead) return Base != null;
                var art = Of(_family);
                var (picture, maps) = _atlas switch
                {
                    ShellAtlas.Signs => ("Decal", "Decal"),
                    ShellAtlas.Clear => ("Transparent", "Trans"),
                    ShellAtlas.Sticks => ("StickModule", "Stick"),
                    _ => (art.Body, string.Empty),
                };
                string shell = _family + ".Shell";
                _regions = Gray(ControllerModelBase.Picture(shell, maps + "Regions"), out Width, out Height);
                // Most families have no recipe for what is see-through and for
                // the sticks.
                if (_regions != null)
                {
                    _detail = Gray(ControllerModelBase.Picture(shell, maps + "Detail"), out int detailWidth, out int detailHeight);
                    // Signs that are printed into the body atlas lie in its
                    // layout.
                    var own = _atlas == ShellAtlas.Signs && art.Printed
                        ? ControllerModelBase.Picture(shell, "Signs") : ControllerModelBase.Picture(art.Folder, picture);
                    if (_detail != null && own != null && detailWidth == Width && detailHeight == Height) Base = Texels(own, Width, Height);
                }
                _isRead = true;
                return Base != null;
            }
        }

        /// <summary>A picture of one byte a texel, or null for any
        /// other.</summary>
        private static PixelBlock Gray(BitmapSource picture, out int width, out int height)
        {
            width = height = 0;
            if (picture == null || picture.Format.BitsPerPixel != 8) return null;
            (width, height) = (picture.PixelWidth, picture.PixelHeight);
            var bytes = new PixelBlock((width * height + 3) / 4);
            bytes.TakeAsItIs(picture);
            return bytes;
        }

        /// <summary>A picture's texels at a size, as 0xAARRGGBB. WPF's own
        /// scaler reads from a texel's corner and not from its middle, which
        /// moves a picture of half the size by half a texel.</summary>
        private static PixelBlock Texels(BitmapSource picture, int width, int height)
        {
            var texels = new PixelBlock(picture.PixelWidth * picture.PixelHeight);
            texels.Take(picture);
            return ShellComposer.Scaled(texels, picture.PixelWidth, picture.PixelHeight, width, height);
        }

        // ─────────────────────────────────────────────
        //  The place on the model
        // ─────────────────────────────────────────────

        /// <summary>Where each texel of the body atlas lies on the model as
        /// one looks straight at its front, each a Vector2: X from the left
        /// edge of the body to the right one and Y from the top to the bottom,
        /// 0 to 1. A part that sticks out of the body's box lies past 0 or 1.
        /// Worked out on first use, for a shell with a front or a back
        /// picture.</summary>
        internal PixelBlock Places
        {
            get
            {
                lock (_gate) return _places ??= ReadPlaces();
            }
        }

        private PixelBlock ReadPlaces()
        {
            var art = Of(_family);
            // The meshes of the body atlas in the order of their file names,
            // the body's own last. Where two share a texel the first one's
            // place counts. A sign that is a part of its own, a decal and a
            // motor read another picture or none.
            var parts = ControllerModelBase.MeshNames(art.Folder)
                .Where(n => !n.StartsWith("Decal", StringComparison.Ordinal) && !n.StartsWith("Transparent", StringComparison.Ordinal)
                    && !n.StartsWith("Motor", StringComparison.Ordinal) && !n.EndsWith("-Symbol", StringComparison.Ordinal)
                    && !art.NotBody.Any(p => n.StartsWith(p, StringComparison.Ordinal)))
                .OrderBy(n => n.Contains("MainBody", StringComparison.Ordinal)).ThenBy(n => n + ".obj", StringComparer.Ordinal).ToArray();

            var groups = parts.Select(p => ControllerModelBase.MeshesOf(art.Folder, p)).Where(g => g != null).ToList();
            Rect3D box = FrameOf(_family);

            // Every triangle as numbers: its corners in texels and its
            // corners' places. Shared by the threads below, which only read.
            var corners = new List<double>();
            double left = box.X, top = box.Z + box.SizeZ;
            foreach (var group in groups)
                foreach (var child in group.Children)
                {
                    if (child is not GeometryModel3D { Geometry: MeshGeometry3D mesh }) continue;
                    var positions = mesh.Positions;
                    var layout = mesh.TextureCoordinates;
                    var indices = mesh.TriangleIndices;
                    if (layout == null || layout.Count < positions.Count) continue;
                    for (int i = 0; i + 2 < indices.Count; i += 3)
                        for (int k = 0; k < 3; k++)
                        {
                            int at = indices[i + k];
                            corners.Add(layout[at].X * Width);
                            corners.Add(layout[at].Y * Height);
                            corners.Add((positions[at].X - left) / box.SizeX);
                            corners.Add((top - positions[at].Z) / box.SizeZ);
                        }
                }
            var t = corners.ToArray();

            var places = new PixelBlock(Width * Height * 2);
            var covered = new bool[Width * Height];
            // Bands of rows, each on one thread, which takes the triangles
            // in order: the first one to cover a texel is the same whatever
            // the threads do.
            const int band = 64;
            Parallel.For(0, (Height + band - 1) / band, b => Cover(t, places, covered, b * band, Math.Min(Height, (b + 1) * band)));
            Widen(places, covered);
            return places;
        }

        /// <summary>Gives the texels of some rows the place of the triangle
        /// their middle lies in.</summary>
        private void Cover(double[] t, PixelBlock block, bool[] covered, int from, int to)
        {
            var places = block.As<Vector2>();
            for (int i = 0; i < t.Length; i += 12)
            {
                double y0 = t[i + 1], y1 = t[i + 5], y2 = t[i + 9];
                double low = Math.Min(y0, Math.Min(y1, y2)), high = Math.Max(y0, Math.Max(y1, y2));
                if (high < from || low > to) continue;
                double x0 = t[i], x1 = t[i + 4], x2 = t[i + 8];
                double area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (Math.Abs(area) < 1e-12) continue;
                int xa = Math.Max(0, (int)Math.Floor(Math.Min(x0, Math.Min(x1, x2)) - 0.5));
                int xb = Math.Min(Width - 1, (int)Math.Ceiling(Math.Max(x0, Math.Max(x1, x2)) - 0.5));
                int ya = Math.Max(from, (int)Math.Floor(low - 0.5)), yb = Math.Min(to - 1, (int)Math.Ceiling(high - 0.5));
                for (int y = ya; y <= yb; y++)
                    for (int x = xa; x <= xb; x++)
                    {
                        int at = y * Width + x;
                        if (covered[at]) continue;
                        double cx = x + 0.5, cy = y + 0.5;
                        double p = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) / area;
                        double q = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) / area;
                        double r = 1 - p - q;
                        if (p < -1e-6 || q < -1e-6 || r < -1e-6) continue;
                        covered[at] = true;
                        places[at] = new Vector2(
                            (float)(p * t[i + 2] + q * t[i + 6] + r * t[i + 10]),
                            (float)(p * t[i + 3] + q * t[i + 7] + r * t[i + 11]));
                    }
            }
        }

        /// <summary>Gives a texel of an island's widened edge, which no
        /// triangle covers, the place of the nearest one that is
        /// covered.</summary>
        private void Widen(PixelBlock block, bool[] covered)
        {
            const int reach = 5;
            var around = (from dy in Enumerable.Range(-reach, 2 * reach + 1)
                          from dx in Enumerable.Range(-reach, 2 * reach + 1)
                          where (dx != 0 || dy != 0) && dx * dx + dy * dy <= reach * reach
                          orderby dx * dx + dy * dy
                          select (dx, dy)).ToArray();
            Parallel.For(0, Height, y =>
            {
                var places = block.As<Vector2>();
                var regions = Regions;
                for (int x = 0; x < Width; x++)
                {
                    int at = y * Width + x;
                    if (covered[at] || regions[at] == 0) continue;
                    foreach (var (dx, dy) in around)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= Width || ny >= Height || !covered[ny * Width + nx]) continue;
                        places[at] = places[ny * Width + nx];
                        break;
                    }
                }
            });
        }
    }
}
