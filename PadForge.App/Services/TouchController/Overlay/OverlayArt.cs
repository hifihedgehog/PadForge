using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common;
using PadForge.Common.TouchController;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// The drawing of the Touch Controller's grip and of its menu (#599), on
    /// the overlay's own thread, in the pad's colors: the steel of
    /// PadForge's tiles (PadRenderer's raised face, ring and third text)
    /// with the look's accent for a press (PadPalette). Every pixel of the
    /// grip's window and of the menu's takes a touch, so each is drawn with
    /// alpha of at least 1 everywhere, the hit rule PadRenderer keeps inside
    /// a control's hit shape.
    /// </summary>
    internal static class OverlayArt
    {
        private static readonly Color Raised = Color.FromRgb(0x18, 0x20, 0x2E);
        private static readonly Color Ring = Color.FromRgb(0x3A, 0x47, 0x5A);
        private static readonly Color Text1 = Color.FromRgb(0xEE, 0xF2, 0xF7);
        private static readonly Color Text3 = Color.FromRgb(0x86, 0x93, 0xA6);

        private static readonly SolidColorBrush RaisedBrush = Frozen(Raised), RingBrush = Frozen(Ring),
            Text1Brush = Frozen(Text1), Text3Brush = Frozen(Text3);

        /// <summary>How bright a hidden pad's grip stays, so it can be found
        /// again and tapped.</summary>
        internal const double DimmedOpacity = 0.35;

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        [ThreadStatic] private static DrawingVisual t_visual;
        [ThreadStatic] private static Dictionary<(int, int), RenderTargetBitmap> t_targets;

        /// <summary>Lets go of the calling thread's targets. The touch
        /// thread calls it when its pad comes down.</summary>
        internal static void ForgetThreadTargets() => t_targets = null;

        /// <summary>Test seam: how many targets the calling thread
        /// keeps.</summary>
        internal static int ThreadTargetsForTest() => t_targets?.Count ?? 0;

        /// <summary>The grip: a rounded bar with two short lines across it,
        /// in the middle of its window. <paramref name="mark"/> is the bar's
        /// place inside the window, in its pixels.</summary>
        internal static void DrawGrip(byte[] bgra, int width, int height, Rect mark, PadPalette palette, bool pressed, double opacity)
        {
            Draw(bgra, width, height, dc =>
            {
                dc.PushOpacity(Math.Clamp(opacity, 0, 1));
                double radius = mark.Height / 2;
                double stroke = Math.Max(1.25, mark.Height * 0.08);
                var fill = pressed ? palette.Ember : RaisedBrush;
                dc.DrawRoundedRectangle(fill, Pen(pressed ? palette.Ember : RingBrush, stroke),
                    new Rect(mark.X + stroke / 2, mark.Y + stroke / 2, Math.Max(0, mark.Width - stroke), Math.Max(0, mark.Height - stroke)), radius, radius);
                var lines = pressed ? palette.EmberInk : Text3Brush;
                double lineW = mark.Width * 0.42, lineH = Math.Max(1.5, mark.Height * 0.12);
                double cx = mark.X + mark.Width / 2, cy = mark.Y + mark.Height / 2;
                double gap = mark.Height * 0.16;
                dc.DrawRoundedRectangle(lines, null, new Rect(cx - lineW / 2, cy - gap - lineH / 2, lineW, lineH), lineH / 2, lineH / 2);
                dc.DrawRoundedRectangle(lines, null, new Rect(cx - lineW / 2, cy + gap - lineH / 2, lineW, lineH), lineH / 2, lineH / 2);
                dc.Pop();
            });
        }

        /// <summary>The grip's menu: a card of <paramref name="words"/>, one
        /// row each, the row a finger holds lit in the accent.</summary>
        internal static void DrawMenu(byte[] bgra, int width, int height, IReadOnlyList<string> words, int pressedRow,
            PadPalette palette, FontFamily face, double rowHeight, double pad)
        {
            Draw(bgra, width, height, dc =>
            {
                double stroke = Math.Max(1.25, rowHeight * 0.04);
                double corner = Math.Max(4, rowHeight * 0.22);
                dc.DrawRoundedRectangle(RaisedBrush, Pen(RingBrush, stroke),
                    new Rect(stroke / 2, stroke / 2, Math.Max(0, width - stroke), Math.Max(0, height - stroke)), corner, corner);
                var typeface = new Typeface(face ?? TextFaces.StandardBody, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                double size = Math.Max(14, rowHeight * 0.40);
                for (int r = 0; r < words.Count; r++)
                {
                    var row = RowRect(r, width, rowHeight, pad);
                    bool lit = r == pressedRow;
                    if (lit) dc.DrawRoundedRectangle(palette.Ember, null, row, corner * 0.7, corner * 0.7);
                    var text = new FormattedText(words[r] ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        typeface, size, lit ? palette.EmberInk : Text1Brush, 1.0);
                    double room = row.Width - 2 * pad;
                    if (text.Width > room && text.Width > 0)
                        text = new FormattedText(words[r] ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            typeface, Math.Max(1, size * room / text.Width), lit ? palette.EmberInk : Text1Brush, 1.0);
                    var at = new Point(row.X + pad, row.Y + (row.Height - text.Height) / 2);
                    dc.DrawGeometry(lit ? palette.EmberInk : Text1Brush, null, text.BuildGeometry(at));
                }
            });
        }

        /// <summary>Row <paramref name="r"/> of the menu, in its window's
        /// pixels.</summary>
        internal static Rect RowRect(int r, int width, double rowHeight, double pad)
            => new(pad, pad + r * rowHeight, Math.Max(0, width - 2 * pad), rowHeight);

        private static Pen Pen(Brush brush, double thickness)
        {
            var pen = new Pen(brush, thickness);
            pen.Freeze();
            return pen;
        }

        private static void Draw(byte[] bgra, int width, int height, Action<DrawingContext> draw)
        {
            if (width <= 0 || height <= 0) return;
            var visual = t_visual ??= NewVisual();
            using (var dc = visual.RenderOpen()) draw(dc);
            var targets = t_targets ??= new Dictionary<(int, int), RenderTargetBitmap>();
            if (!targets.TryGetValue((width, height), out var target))
            {
                if (targets.Count > 8) targets.Clear();
                targets[(width, height)] = target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            }
            target.Clear();
            target.Render(visual);
            target.CopyPixels(new Int32Rect(0, 0, width, height), bgra, width * 4, 0);
            // The whole window takes the touch.
            for (int p = 3; p < width * height * 4; p += 4)
                if (bgra[p] == 0) bgra[p] = 1;
        }

        private static DrawingVisual NewVisual()
        {
            var v = new DrawingVisual();
            TextOptions.SetTextRenderingMode(v, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(v, TextFormattingMode.Ideal);
            return v;
        }
    }
}
