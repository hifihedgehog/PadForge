using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Views;

namespace PadForge.Models2D
{
    /// <summary>Where each control of a 2D picture answers a finger on the
    /// web controller's page, measured off the art.
    ///
    /// <para>A control answers on all that shows of it. Where two are drawn
    /// over each other the front one has the place, on its own outline and no
    /// further: many a trigger looks out from behind its bumper as a strip
    /// that a box around the bumper would cover.</para>
    ///
    /// <para>It also answers in the free room around it, since a finger is
    /// wide. Every control grows out from its outline, a pixel at a time,
    /// until it meets another or the end of its room. So a touch has one
    /// control, wherever it lands.</para></summary>
    internal static class TouchZones
    {
        /// <summary>The alpha above which art shows, and above which the body
        /// hides what is behind it. Press art is a thin wash in places.</summary>
        private const byte Shows = 40, Hides = 128;

        /// <summary>The zone of each control by its name, as the corners of
        /// its outline: across and down for each, in the picture's pixels. The
        /// four arms of a d-pad are one control, DPad. The page lays the
        /// sticks and the plain touchpads out itself, so those have no zone
        /// here, but no other zone goes over them.</summary>
        /// <param name="kindOf">What a target drives on the page: "none" for
        /// a drawing, null for a plain touchpad and for a target the page has
        /// no input for.</param>
        internal static Dictionary<string, List<int>> Measure(string basePath, int width, int height,
            OverlayElement[] overlays, Func<string, string> kindOf)
        {
            // The picture with an edge around it, for the rooms that go past
            // it. A cell is one pixel and holds the number of its control.
            int edge = width / 8, w = width + 2 * edge, h = height + 2 * edge;
            var cells = new byte[w * h];
            string folder = basePath[..(basePath.LastIndexOf('/') + 1)];

            void Draw(OverlayElement art, byte above, int mark)
            {
                int left = (int)art.X + edge, top = (int)art.Y + edge, wide = (int)art.Width, high = (int)art.Height;
                // The touchpads of the Sony pads have no art, only a box.
                byte[] px = { 0, 0, 0, 255 };
                int pw = 1, ph = 1;
                if (EmbeddedBitmaps.LoadUncached(folder + art.ImageFile) is { } image)
                {
                    px = new byte[(pw = image.PixelWidth) * (ph = image.PixelHeight) * 4];
                    new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(px, pw * 4, 0);
                }
                for (int y = 0; y < high; y++)
                    for (int x = 0; x < wide; x++)
                        if (px[((2 * y + 1) * ph / (2 * high) * pw + (2 * x + 1) * pw / (2 * wide)) * 4 + 3] > above)
                            cells[(top + y) * w + left + x] = (byte)mark;
            }

            // What shows: the triggers that stand behind the body, the body
            // over them, then the rest, the later one in front as on the page.
            var zones = new Dictionary<string, List<int>>();
            var controls = new List<(string Name, double Room, bool Trigger)> { default };
            var front = new List<(OverlayElement Art, int Mark)>();
            foreach (var part in overlays)
            {
                string name = part.TargetName, kind = kindOf(name);
                bool pad = part.ElementType == OverlayElementType.Touchpad, stick = part.ElementType == OverlayElementType.StickRing;
                if (kind == "none" || kind == null && !pad || part.ElementType == OverlayElementType.StickClick
                    || name.EndsWith("TouchpadClick", StringComparison.Ordinal)) continue;
                bool arm = name.StartsWith("DPad", StringComparison.Ordinal);
                if (arm) name = "DPad";
                int mark = controls.FindIndex(c => c.Name == name);
                if (mark < 0)
                {
                    mark = controls.Count;
                    // How far its room goes past its box on each side, in
                    // parts of the box. The page lays the d-pad's and the
                    // sticks' elements out by the same parts (setupDpadZone,
                    // setupOneStick). A touchpad ends at its edge.
                    controls.Add((name, kind == null ? -1 : pad ? 0 : stick ? 0.5 : arm ? 0.15 : 0.2, part.ElementType == OverlayElementType.Trigger));
                    if (kind != null && !stick) zones[name] = new List<int>();
                }
                if (Array.Find(overlays, o => o.TargetName == name + "Base") is { } rest) Draw(rest, Shows, mark);
                else front.Add((pad ? part with { ImageFile = Array.Find(overlays, o => o.TargetName == name + "Click")?.ImageFile } : part, mark));
            }
            Draw(new OverlayElement(basePath[folder.Length..], null, default, 0, 0, width, height), Hides, 0);
            foreach (var (art, mark) in front) Draw(art, Shows, mark);

            // The room of each control, from the box of what shows of it.
            var rooms = new Rect[controls.Count];
            Array.Fill(rooms, Rect.Empty);
            var grown = new Queue<int>();
            for (int i = 0; i < cells.Length; i++)
                if (cells[i] != 0)
                {
                    rooms[cells[i]].Union(new Point(i % w, i / w));
                    grown.Enqueue(i);
                }
            for (int k = 1; k < rooms.Length; k++)
            {
                var box = rooms[k];
                if (box.IsEmpty) continue;
                rooms[k].Inflate(box.Width * controls[k].Room, box.Height * controls[k].Room);
                // A trigger stands at the top with nothing above it or outside
                // it, and little of it shows. Its room takes that corner.
                if (controls[k].Trigger)
                    rooms[k].Union(new Point(box.Left + box.Right < w ? box.Left - edge : box.Right + edge, box.Top - edge));
                rooms[k].Intersect(new Rect(0, 0, w - 1, h - 1));
            }

            int[] steps = { -w, -1, 1, w };
            while (grown.TryDequeue(out int i))
                foreach (int step in steps)
                    if (rooms[cells[i]].Contains((i + step) % w, (i + step) / w) && cells[i + step] == 0)
                    {
                        cells[i + step] = cells[i];
                        grown.Enqueue(i + step);
                    }

            // The outline of each zone, from its first cell around, with the
            // zone on the right hand. Corners within a pixel of the line past
            // them are left out. A browser holds a finger's whole width
            // against every outline near it, and the time that takes grows
            // with the square of the corners.
            foreach (var (name, line) in zones)
            {
                int mark = controls.FindIndex(c => c.Name == name), first = Array.IndexOf(cells, (byte)mark);
                if (first < 0) continue;
                bool In(int cx, int cy) => cx >= 0 && cy >= 0 && cx < w && cy < h && cells[cy * w + cx] == mark;
                int x = first % w, y = first / w, dx = 1, dy = 0;
                var corners = new List<Point> { new(x, y) };
                do
                {
                    x += dx;
                    y += dy;
                    if (!In(x + (dx - dy - 1) / 2, y + (dx + dy - 1) / 2)) (dx, dy) = (-dy, dx);
                    else if (In(x + (dx + dy - 1) / 2, y + (dy - dx - 1) / 2)) (dx, dy) = (dy, -dx);
                    else continue;
                    corners.Add(new Point(x, y));
                } while (x != first % w || y != first / w);

                for (int from = 0, to; from < corners.Count - 1; from = to)
                {
                    line.Add((int)corners[from].X - edge);
                    line.Add((int)corners[from].Y - edge);
                    for (to = from + 1; to < corners.Count - 1 && Straight(corners, from, to + 1); to++) { }
                }
            }
            return zones;
        }

        /// <summary>Whether every corner between two of a line lies within a
        /// pixel of the way from the one to the other.</summary>
        private static bool Straight(List<Point> line, int from, int to)
        {
            Vector way = line[to] - line[from];
            for (int i = from + 1; i < to; i++)
            {
                Vector off = line[i] - line[from];
                double along = way.LengthSquared == 0 ? 0 : Math.Clamp(off * way / way.LengthSquared, 0, 1);
                if ((off - along * way).Length > 1) return false;
            }
            return true;
        }
    }
}
