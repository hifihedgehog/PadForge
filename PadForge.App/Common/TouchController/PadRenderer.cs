using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Themes;
using PadForge.Services;

namespace PadForge.Common.TouchController
{
    /// <summary>How a pad is drawn: its opacity at rest, a fade, and what
    /// the pixels around the controls hold.</summary>
    public sealed class PadRenderOptions
    {
        /// <summary>The controls' opacity at rest (the Opacity setting). A
        /// pressed control draws at full opacity.</summary>
        public double Opacity { get; init; } = TouchControllerData.DefaultOpacity;

        /// <summary>A fade over everything drawn, 0 to 1: Fade When Idle and
        /// Fade While Another Device Plays. It never touches the hit shapes'
        /// fill, so a faded pad still takes touches. A window fades by
        /// drawing again with this, never by UpdateLayeredWindow's constant
        /// alpha, which would scale the fill's 1 down to 0.</summary>
        public double Fade { get; init; } = 1;

        /// <summary>The touch windows' rule: every pixel inside a hit shape
        /// has alpha of at least 1, so Windows hands its touches to the
        /// window, and every other pixel is 0, so touches there reach the
        /// game. Off for Arrange's surface, which takes every touch, and for
        /// the page's pictures.</summary>
        public bool HitFill { get; init; } = true;

        /// <summary>Arrange's look: every control's outline and its round
        /// resize handle, and the picked one ringed in ember.</summary>
        public bool Arranging { get; init; }
    }

    /// <summary>
    /// The look's tones a pad is drawn in (#599): the accent, its ink and
    /// the second tone, as frozen brushes any thread may draw with. The
    /// interface's thread reads them from the look when it makes a scene
    /// (<see cref="OfLook"/>), so a theme reaches the touch windows, whose
    /// own thread cannot read the application's resources. The steel
    /// around them is PadForge's in every look, as the Extras page's
    /// pictures draw it.
    /// </summary>
    public sealed class PadPalette : IEquatable<PadPalette>
    {
        private readonly Color _ember, _ink, _cold;
        internal readonly SolidColorBrush Ember, EmberInk, EmberFill, EmberDot, Cold, ColdTint, ColdLine;

        public PadPalette(Color ember, Color emberInk, Color cold)
        {
            _ember = ember;
            _ink = emberInk;
            _cold = cold;
            Ember = PadRenderer.Brush(ember);
            EmberInk = PadRenderer.Brush(emberInk);
            EmberFill = PadRenderer.Brush(ember, 0.75);
            EmberDot = PadRenderer.Brush(ember, 0.60);
            Cold = PadRenderer.Brush(cold);
            ColdTint = PadRenderer.Brush(cold, 0.10);
            ColdLine = PadRenderer.Brush(cold, 0.62);
        }

        /// <summary>PadForge's own look, for a scene no look was read
        /// for.</summary>
        public static PadPalette Stock { get; } = new(EmberTheme.Accent, ThemeEngine.StockInk, ThemeEngine.StockSecondary(dark: true));

        /// <summary>The look in force, read on the application's thread,
        /// whose resources it reads (ThemeTokens). A scene made on another
        /// thread, a test's own, is drawn in PadForge's own look.</summary>
        public static PadPalette OfLook()
        {
            var app = Application.Current;
            if (app != null && !app.CheckAccess()) return Stock;
            return new(
                ThemeTokens.Of("EmberBrush", EmberTheme.Accent),
                ThemeTokens.Of("EmberInkBrush", ThemeEngine.StockInk),
                ThemeTokens.Of("ColdBrush", ThemeEngine.StockSecondary(dark: true)));
        }

        public bool Equals(PadPalette other) => other != null && other._ember == _ember && other._ink == _ink && other._cold == _cold;

        public override bool Equals(object obj) => Equals(obj as PadPalette);

        public override int GetHashCode() => HashCode.Combine(_ember, _ink, _cold);
    }

    /// <summary>
    /// The one drawing of a built pad (#599), for the Touch Controller's
    /// windows, its Arrange surface and the page's pictures of each pad. It
    /// draws each control in PadForge's colors, from the app's brushes: a
    /// control rests in steel and lights in ember while it is pressed, a
    /// touch area is marked in the cold blue. Sizes follow the pad's scale,
    /// so the pad looks the same at any size. Labels are drawn in the
    /// interface's face, never in capitals for emphasis, each at the largest
    /// size that fits its own control, from its usual size down to
    /// <see cref="LeastWordSize"/> and never smaller, and a label that does
    /// not fit at that size is cut at its last whole character that fits.
    ///
    /// <para>Thread rule: <see cref="Render"/> runs on any STA thread, the
    /// touch windows' own and the interface's. It makes its WPF objects on
    /// the calling thread and keeps one drawing visual and a few targets per
    /// thread; its brushes and pens are frozen and shared. The scene and the
    /// options are only read. The buffer is the caller's.</para>
    /// </summary>
    public static class PadRenderer
    {
        // ── The pad's proportions, in units of the screen's shorter side ──

        /// <summary>A stroke: half a unit, never under 1.25 pixels, so an
        /// edge shows on the smallest control and stays thin on a large
        /// one.</summary>
        internal const double StrokeUnits = 0.5;

        /// <summary>A trigger's and a touch area's corner.</summary>
        internal const double SliderCornerUnits = 2.56;

        /// <summary>A fixed stick's knob, as a share of the stick (.knob 44%).</summary>
        internal const double KnobShare = 0.44;

        /// <summary>The knob's travel each way, as a share of the stick
        /// (GlassPad's stick moves its 57-unit nub inside a 119-unit ring,
        /// (119 - 57) / 2 / 119 = 26%, StickZone.cs).</summary>
        internal const double TravelShare = 0.26;

        /// <summary>A floating stick's base, as a share of its zone's side:
        /// room to land anywhere in the zone and stay in it.</summary>
        internal const double BaseShare = 0.62;

        /// <summary>A floating stick's zone corner, as a share of its side.</summary>
        internal const double ZoneCorner = 0.14;

        /// <summary>The smallest size a label is drawn at, in DIPs:
        /// PadForge's smallest type size. The scene's
        /// <see cref="PadScene.PixelsPerDip"/> makes it pixels.</summary>
        public const double LeastWordSize = 12;

        /// <summary>The share of its control's face a label may take across,
        /// so it never touches the control's edge.</summary>
        internal const double WordRoom = 0.86;

        /// <summary>A button's label at its usual size, as a share of the
        /// button's shorter side.</summary>
        internal const double ButtonWordShare = 0.34;

        /// <summary>A trigger's or a touch area's label at its usual size, as
        /// a share of its shorter side.</summary>
        internal const double AreaWordShare = 0.2;

        /// <summary>Test seam: the words each label is drawn as and their
        /// size in pixels, on the drawing thread. Null draws without
        /// telling.</summary>
        [ThreadStatic] internal static Action<string, double> WordsDrawnForTest;

        /// <summary>Test seam: how many times words were measured on this
        /// thread.</summary>
        [ThreadStatic] internal static int WordsMeasuredForTest;

        private static readonly Color Ground = Color.FromRgb(0x0A, 0x0E, 0x15);
        private static readonly Color CardEdge = Color.FromRgb(0x26, 0x31, 0x42);
        private static readonly Color Raised = Color.FromRgb(0x18, 0x20, 0x2E);
        private static readonly Color Well = Color.FromRgb(0x0A, 0x0F, 0x17);
        private static readonly Color Text1 = Color.FromRgb(0xEE, 0xF2, 0xF7);
        private static readonly Color Text2 = Color.FromRgb(0xA9, 0xB4, 0xC4);
        private static readonly Color Text3 = Color.FromRgb(0x86, 0x93, 0xA6);
        private static readonly Color Ring = Color.FromRgb(0x3A, 0x47, 0x5A);

        internal static SolidColorBrush Brush(Color c, double alpha = 1)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * c.A), c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        // The steel of PadForge's tiles, as the Extras page's pictures draw
        // it in every look. The accent and the second tone are the look's
        // (PadPalette).
        private static readonly SolidColorBrush RaisedBrush = Brush(Raised), WellBrush = Brush(Well),
            RingBrush = Brush(Ring), Text1Brush = Brush(Text1), Text2Brush = Brush(Text2),
            Text3Brush = Brush(Text3), CardEdgeBrush = Brush(CardEdge),
            ZoneBrush = Brush(Well, 0.45), GroundBrush = Brush(Ground);

        // The D-pad's cross, in its box of 100: four arms of 32 by 28 round
        // a middle, each with its tip.
        private static readonly Geometry DpadFace = Frozen(Geometry.Parse(
            "M36 4H64a4 4 0 0 1 4 4V32H92a4 4 0 0 1 4 4V64a4 4 0 0 1-4 4H68V92a4 4 0 0 1-4 4H36a4 4 0 0 1-4-4V68H8a4 4 0 0 1-4-4V36a4 4 0 0 1 4-4H32V8a4 4 0 0 1 4-4Z"));
        private static readonly Rect[] DpadArms = { new(34, 6, 32, 28), new(66, 34, 28, 32), new(34, 66, 32, 28), new(6, 34, 28, 32) };
        private static readonly Geometry[] DpadTips =
        {
            Frozen(Geometry.Parse("M50 12L58 24H42Z")), Frozen(Geometry.Parse("M88 50L76 58V42Z")),
            Frozen(Geometry.Parse("M50 88L42 76H58Z")), Frozen(Geometry.Parse("M12 50L24 42V58Z")),
        };

        // The arms lit for each of the eight ways, clockwise from up: north,
        // east, south and west as 0 to 3. A diagonal lights its two arms.
        private static readonly int[][] DpadLit =
        {
            new[] { 0 }, new[] { 0, 1 }, new[] { 1 }, new[] { 1, 2 }, new[] { 2 }, new[] { 2, 3 }, new[] { 3 }, new[] { 3, 0 },
        };

        private static Geometry Frozen(Geometry g)
        {
            g.Freeze();
            return g;
        }

        [ThreadStatic] private static DrawingVisual t_visual;
        [ThreadStatic] private static List<RenderTargetBitmap> t_targets;
        [ThreadStatic] private static bool[] t_inside;

        /// <summary>Lets go of the calling thread's targets and hit marks.
        /// The touch thread calls it when its pad comes down, and its next
        /// drawing makes them again.</summary>
        internal static void ForgetThreadTargets()
        {
            t_targets = null;
            t_inside = null;
        }

        /// <summary>Test seam: how many targets the calling thread keeps,
        /// and whether it keeps its hit marks.</summary>
        internal static (int Targets, bool Marks) ThreadKeepsForTest() => (t_targets?.Count ?? 0, t_inside != null);

        /// <summary>
        /// Draws the controls <paramref name="controls"/> of
        /// <paramref name="scene"/> (all of them when null) into
        /// <paramref name="bgra"/>, a premultiplied BGRA buffer of
        /// <paramref name="area"/>'s size, rows top down, as
        /// UpdateLayeredWindow takes it. <paramref name="area"/> is the part
        /// of the screen the buffer covers, in the scene's pixels: a cluster's
        /// window (PadScene.ClusterWindows) or the whole pad.
        /// </summary>
        public static void Render(PadScene scene, IReadOnlyList<int> controls, PadPixelRect area, PadRenderOptions options, byte[] bgra)
        {
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            options ??= new PadRenderOptions();
            if (area.W <= 0 || area.H <= 0) return;
            int bytes = area.W * area.H * 4;
            if (bgra == null || bgra.Length < bytes) throw new ArgumentException("The buffer is smaller than the area.", nameof(bgra));
            var list = controls ?? AllOf(scene);

            var visual = t_visual ??= NewVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
                foreach (int i in list)
                    if (i >= 0 && i < scene.Count) DrawControl(dc, scene, i, options);
                dc.Pop();
            }
            var target = TargetOf(area.W, area.H);
            target.Clear();
            target.Render(visual);
            target.CopyPixels(new Int32Rect(0, 0, area.W, area.H), bgra, area.W * 4, 0);
            if (options.HitFill) ApplyHitRule(scene, list, area, bgra);
        }

        /// <summary>The same drawing as a frozen bitmap, for the page's
        /// pictures of each pad.</summary>
        public static BitmapSource RenderBitmap(PadScene scene, IReadOnlyList<int> controls, PadPixelRect area, PadRenderOptions options)
        {
            if (area.W <= 0 || area.H <= 0) return null;
            var bgra = new byte[area.W * area.H * 4];
            Render(scene, controls, area, options, bgra);
            var bitmap = BitmapSource.Create(area.W, area.H, 96, 96, PixelFormats.Pbgra32, null, bgra, area.W * 4);
            bitmap.Freeze();
            return bitmap;
        }

        private static DrawingVisual NewVisual()
        {
            var v = new DrawingVisual();
            // Words over a see-through ground smooth in gray: ClearType's
            // colored edges assume an opaque ground behind them.
            TextOptions.SetTextRenderingMode(v, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(v, TextFormattingMode.Ideal);
            return v;
        }

        /// <summary>A target at least <paramref name="width"/> by
        /// <paramref name="height"/>, its sides rounded up to 64 pixels, so
        /// the parts a knob's drag draws, a few pixels apart in size from one
        /// frame to the next, share one. The drawing is read from its top
        /// left.</summary>
        private static RenderTargetBitmap TargetOf(int width, int height)
        {
            int w = (width + 63) & ~63, h = (height + 63) & ~63;
            var targets = t_targets ??= new List<RenderTargetBitmap>();
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (t.PixelWidth == w && t.PixelHeight == h)
                {
                    if (i > 0) { targets.RemoveAt(i); targets.Insert(0, t); }
                    return t;
                }
            }
            var made = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            targets.Insert(0, made);
            // One per window a thread draws, a pad having a few clusters.
            if (targets.Count > 12) targets.RemoveAt(targets.Count - 1);
            return made;
        }

        private static int[] AllOf(PadScene scene)
        {
            var all = new int[scene.Count];
            for (int i = 0; i < all.Length; i++) all[i] = i;
            return all;
        }

        /// <summary>Alpha of at least 1 inside the drawn controls' hit shapes,
        /// and nothing anywhere else.</summary>
        private static void ApplyHitRule(PadScene scene, IReadOnlyList<int> list, PadPixelRect area, byte[] bgra)
        {
            int w = area.W, h = area.H;
            // A thread's own marks, kept from one drawing to the next.
            var inside = t_inside;
            if (inside == null || inside.Length < w * h) t_inside = inside = new bool[w * h];
            else Array.Clear(inside, 0, w * h);
            foreach (int i in list)
            {
                if (i < 0 || i >= scene.Count) continue;
                var shape = scene.HitShapes[i];
                var b = shape.Bounds;
                int x0 = Math.Max(0, (int)Math.Floor(b.X) - area.X), y0 = Math.Max(0, (int)Math.Floor(b.Y) - area.Y);
                int x1 = Math.Min(w, (int)Math.Ceiling(b.Right) - area.X), y1 = Math.Min(h, (int)Math.Ceiling(b.Bottom) - area.Y);
                for (int y = y0; y < y1; y++)
                {
                    double sy = area.Y + y + 0.5;
                    int row = y * w;
                    for (int x = x0; x < x1; x++)
                        if (!inside[row + x] && shape.Contains(area.X + x + 0.5, sy)) inside[row + x] = true;
                }
            }
            for (int p = 0; p < w * h; p++)
            {
                int at = p * 4;
                if (inside[p])
                {
                    if (bgra[at + 3] == 0) bgra[at + 3] = 1;
                }
                else
                {
                    bgra[at] = 0; bgra[at + 1] = 0; bgra[at + 2] = 0; bgra[at + 3] = 0;
                }
            }
        }

        internal static double Stroke(PadScene scene) => Math.Max(1.25, StrokeUnits * scene.Placement.Scale);

        private static Pen PenOf(Brush brush, double thickness, DashStyle dash = null)
        {
            var pen = new Pen(brush, thickness);
            if (dash != null) pen.DashStyle = dash;
            pen.Freeze();
            return pen;
        }

        private static void DrawControl(DrawingContext dc, PadScene scene, int i, PadRenderOptions options)
        {
            var w = scene.Control(i);
            var r = scene.Rect(i);
            if (r.W <= 0 || r.H <= 0) return;
            var look = scene.Looks[i];
            double alpha = (look.Pressed ? 1 : Math.Clamp(options.Opacity, 0, 1)) * Math.Clamp(options.Fade, 0, 1);
            double stroke = Stroke(scene);
            string label = scene.Labels[i];
            dc.PushOpacity(alpha);
            switch (w.Kind)
            {
                case TouchControllerControlKinds.Button: DrawButton(dc, scene, i, w, r, look, stroke, label); break;
                case TouchControllerControlKinds.Stick: DrawStick(dc, scene.Palette, w, r, look, stroke); break;
                case TouchControllerControlKinds.Dpad: DrawDpad(dc, scene.Palette, r, look, stroke); break;
                case TouchControllerControlKinds.Slider: DrawSlider(dc, scene, i, r, look, stroke, label); break;
                case TouchControllerControlKinds.Touch: DrawTouch(dc, scene, i, r, look, stroke, label); break;
            }
            dc.Pop();
            if (options.Arranging) DrawArrangeMarks(dc, scene, r, look, stroke, options.Fade);
        }

        /// <summary>A button's face, where its words go: a round button's
        /// circle's square, or a pill's box inside its stroke.</summary>
        private static Rect ButtonFace(TouchControllerControl w, PadRect r, double stroke)
        {
            double small = Math.Min(r.W, r.H), inset = stroke / 2;
            return w.Shape == TouchControllerControl.ShapeRound
                ? new Rect(r.X + r.W / 2 - small / 2, r.Y + r.H / 2 - small / 2, small, small)
                : new Rect(r.X + inset, r.Y + inset, Math.Max(0, r.W - stroke), Math.Max(0, r.H - stroke));
        }

        private static void DrawButton(DrawingContext dc, PadScene scene, int i, TouchControllerControl w, PadRect r, PadControlLook look, double stroke, string label)
        {
            var p = scene.Palette;
            double small = Math.Min(r.W, r.H);
            var fill = look.Pressed ? p.Ember : RaisedBrush;
            var pen = PenOf(look.Pressed ? p.Ember : RingBrush, stroke);
            double inset = stroke / 2;
            var face = ButtonFace(w, r, stroke);
            if (w.Shape == TouchControllerControl.ShapeRound)
                dc.DrawEllipse(fill, pen, new Point(r.X + r.W / 2, r.Y + r.H / 2), small / 2 - inset, small / 2 - inset);
            else
            {
                double rad = Math.Max(0, small / 2 - inset);
                dc.DrawRoundedRectangle(fill, pen, face, rad, rad);
            }
            if (!string.IsNullOrEmpty(label))
                DrawWords(dc, scene, i, face, look.Pressed ? p.EmberInk : Text1Brush, middle: true);
        }

        /// <summary>A stick's parts as drawn: the base's middle and radius
        /// and the knob's, in screen pixels. A floating stick's base sits
        /// where the thumb landed, kept inside its zone, and the knob never
        /// leaves the base, so neither leaves the stick's hit shape.</summary>
        internal static (Point Base, double BaseRadius, Point Knob, double KnobRadius) StickParts(PadRect r, bool floating, PadControlLook look)
        {
            double side = Math.Min(r.W, r.H);
            double ox = r.X + (r.W - side) / 2, oy = r.Y + (r.H - side) / 2;
            double baseSize = floating ? side * BaseShare : side;
            double half = baseSize / 2;
            double cx = ox + side / 2, cy = oy + side / 2;
            if (floating && look.BaseShown && double.IsFinite(look.BaseX) && double.IsFinite(look.BaseY))
            {
                cx = Math.Clamp(r.X + look.BaseX, ox + half, ox + side - half);
                cy = Math.Clamp(r.Y + look.BaseY, oy + half, oy + side - half);
            }
            double kx = double.IsFinite(look.KnobX) ? look.KnobX : 0, ky = double.IsFinite(look.KnobY) ? look.KnobY : 0;
            double mag = Math.Sqrt(kx * kx + ky * ky);
            if (mag > 1) { kx /= mag; ky /= mag; }
            double travel = baseSize * TravelShare;
            return (new Point(cx, cy), half, new Point(cx + kx * travel, cy + ky * travel), baseSize * KnobShare / 2);
        }

        private static void DrawStick(DrawingContext dc, PadPalette p, TouchControllerControl w, PadRect r, PadControlLook look, double stroke)
        {
            double side = Math.Min(r.W, r.H);
            double ox = r.X + (r.W - side) / 2, oy = r.Y + (r.H - side) / 2;
            double inset = stroke / 2;
            if (w.IsFloatingStick)
            {
                // The zone, then the base where the thumb landed.
                var zone = new Rect(ox + inset, oy + inset, side - stroke, side - stroke);
                dc.DrawRoundedRectangle(ZoneBrush, PenOf(CardEdgeBrush, stroke), zone, side * ZoneCorner, side * ZoneCorner);
            }
            var (center, radius, knob, knobRadius) = StickParts(r, w.IsFloatingStick, look);
            dc.DrawEllipse(WellBrush, PenOf(w.IsFloatingStick ? RingBrush : CardEdgeBrush, stroke), center,
                Math.Max(0, radius - inset), Math.Max(0, radius - inset));
            dc.DrawEllipse(RingBrush, PenOf(look.Pressed ? p.Ember : Text3Brush, stroke), knob,
                Math.Max(0, knobRadius - inset), Math.Max(0, knobRadius - inset));
        }

        private static void DrawDpad(DrawingContext dc, PadPalette p, PadRect r, PadControlLook look, double stroke)
        {
            double side = Math.Min(r.W, r.H);
            double ox = r.X + (r.W - side) / 2, oy = r.Y + (r.H - side) / 2;
            double k = side / 100;
            dc.PushTransform(new MatrixTransform(k, 0, 0, k, ox, oy));
            // The stroke is the same width as the other controls' at any size.
            dc.DrawGeometry(RaisedBrush, PenOf(RingBrush, stroke / k), DpadFace);
            int way = look.DpadWay;
            var lit = way >= 0 && way < 8 ? DpadLit[way] : Array.Empty<int>();
            foreach (int arm in lit) dc.DrawRoundedRectangle(p.Ember, null, DpadArms[arm], 3, 3);
            for (int t = 0; t < 4; t++)
                dc.DrawGeometry(Array.IndexOf(lit, t) >= 0 ? p.EmberInk : Text3Brush, null, DpadTips[t]);
            dc.Pop();
        }

        /// <summary>A trigger's or a touch area's box as drawn, inside its
        /// rectangle by half a stroke, and its corner.</summary>
        internal static (Rect Box, double Corner) BoxOf(PadScene scene, PadRect r)
        {
            double stroke = Stroke(scene), inset = stroke / 2;
            double corner = Math.Min(SliderCornerUnits * scene.Placement.Scale, Math.Min(r.W, r.H) / 2);
            return (new Rect(r.X + inset, r.Y + inset, Math.Max(0, r.W - stroke), Math.Max(0, r.H - stroke)), corner);
        }

        /// <summary>Where a trigger's fill begins, in screen pixels: the
        /// box's bottom at no pull, its top at full.</summary>
        internal static double FillTop(Rect box, double pull)
        {
            pull = double.IsFinite(pull) ? Math.Clamp(pull, 0, 1) : 0;
            return box.Bottom - box.Height * pull;
        }

        private static void DrawSlider(DrawingContext dc, PadScene scene, int i, PadRect r, PadControlLook look, double stroke, string label)
        {
            var p = scene.Palette;
            var (box, corner) = BoxOf(scene, r);
            dc.DrawRoundedRectangle(WellBrush, null, box, corner, corner);
            double top = FillTop(box, look.Pull);
            if (top < box.Bottom)
            {
                dc.PushClip(new RectangleGeometry(box, corner, corner));
                dc.DrawRectangle(p.EmberFill, null, new Rect(box.X, top, box.Width, box.Bottom - top));
                dc.Pop();
            }
            dc.DrawRoundedRectangle(null, PenOf(look.Pressed ? p.Ember : CardEdgeBrush, stroke), box, corner, corner);
            if (!string.IsNullOrEmpty(label))
                DrawWords(dc, scene, i, box, Text2Brush, middle: false);
        }

        /// <summary>A finger's dot on a touch area: its middle and radius,
        /// kept inside the area's box, so the dot never leaves its hit
        /// shape.</summary>
        internal static (Point Middle, double Radius) FingerDot(PadScene scene, Rect box, double fx, double fy)
        {
            double dot = Math.Min(Math.Max(3, 2 * scene.Placement.Scale), Math.Min(box.Width, box.Height) / 2);
            double x = box.X + Math.Clamp(double.IsFinite(fx) ? fx : 0, 0, 1) * box.Width;
            double y = box.Y + Math.Clamp(double.IsFinite(fy) ? fy : 0, 0, 1) * box.Height;
            x = Math.Clamp(x, box.X + dot, Math.Max(box.X + dot, box.Right - dot));
            y = Math.Clamp(y, box.Y + dot, Math.Max(box.Y + dot, box.Bottom - dot));
            return (new Point(x, y), dot);
        }

        private static void DrawTouch(DrawingContext dc, PadScene scene, int i, PadRect r, PadControlLook look, double stroke, string label)
        {
            var p = scene.Palette;
            var (box, corner) = BoxOf(scene, r);
            dc.DrawRoundedRectangle(p.ColdTint, PenOf(look.Pressed ? p.Ember : p.ColdLine, stroke, TouchDash), box, corner, corner);
            if (!string.IsNullOrEmpty(label))
                DrawWords(dc, scene, i, box, p.Cold, middle: false);
            if (look.Fingers == null) return;
            int shown = Math.Min(look.Fingers.Length, PadForge.Engine.TouchControllerDevice.MaxFingers);
            for (int f = 0; f < shown; f++)
            {
                var (fx, fy) = look.Fingers[f];
                var (middle, dot) = FingerDot(scene, box, fx, fy);
                dc.DrawEllipse(p.EmberDot, null, middle, dot, dot);
            }
        }

        private static readonly DashStyle TouchDash = FrozenDash(new[] { 3.0, 2.0 });

        private static DashStyle FrozenDash(double[] dashes)
        {
            var dash = new DashStyle(dashes, 0);
            dash.Freeze();
            return dash;
        }

        private static void DrawArrangeMarks(DrawingContext dc, PadScene scene, PadRect r, PadControlLook look, double stroke, double fade)
        {
            var p = scene.Palette;
            double scale = scene.Placement.Scale;
            double gap = Math.Max(2, 0.5 * scale);
            double ring = look.Selected ? Math.Max(2, 0.77 * scale) : Math.Max(1, stroke / 2);
            dc.PushOpacity(Math.Clamp(fade, 0, 1));
            var outline = new Rect(r.X - gap, r.Y - gap, r.W + 2 * gap, r.H + 2 * gap);
            dc.DrawRectangle(null, PenOf(look.Selected ? p.Ember : Text3Brush, ring), outline);
            // The round resize handle at the lower right, as GlassPad's
            // editor places it (LayoutEditor.cs).
            double handle = Math.Max(16, 5.6 * scale) / (look.Selected ? 2 : 2.6);
            dc.DrawEllipse(p.Ember, PenOf(GroundBrush, Math.Max(1.5, stroke)), new Point(r.Right, r.Bottom), handle, handle);
            dc.Pop();
        }

        /// <summary>
        /// A control's label as it is drawn (#599): the words, cut or whole,
        /// their size in pixels, and their outline at the origin, frozen, so
        /// every thread draws it. Made once for a scene
        /// (<see cref="PadScene.FitLabels"/>), and kept with what it was made
        /// from, so a redraw never measures text.
        /// </summary>
        internal sealed class PadWords
        {
            public string Source;
            public FontFamily Face;
            public double PixelsPerDip;
            public string Text;
            public double Size;
            public Geometry Outline;
            public double Width, Height;

            public bool MadeFor(PadScene scene, int i)
                => string.Equals(Source, scene.Labels[i], StringComparison.Ordinal) && Equals(Face, scene.Face)
                   && PixelsPerDip.Equals(scene.PixelsPerDip);
        }

        /// <summary>
        /// Control <paramref name="i"/>'s label fitted to its control, or null
        /// for none: drawn at its usual size (a button's
        /// <see cref="ButtonWordShare"/> of its shorter side, a trigger's or a
        /// touch area's <see cref="AreaWordShare"/>), or at the smallest size
        /// the type rule allows when that is larger; drawn smaller when it is
        /// wider than <see cref="WordRoom"/> of its face, down to that
        /// smallest size and no further; and cut at its last whole character
        /// that fits when it is wider even at that size.
        /// </summary>
        internal static PadWords Fit(PadScene scene, int i)
        {
            string text = scene.Labels[i];
            if (string.IsNullOrEmpty(text)) return null;
            var w = scene.Control(i);
            var r = scene.Rect(i);
            if (r.W <= 0 || r.H <= 0) return null;
            Rect box;
            double usual;
            FontWeight weight;
            switch (w.Kind)
            {
                case TouchControllerControlKinds.Button:
                    box = ButtonFace(w, r, Stroke(scene));
                    usual = Math.Min(r.W, r.H) * ButtonWordShare;
                    weight = FontWeights.Bold;
                    break;
                case TouchControllerControlKinds.Slider:
                case TouchControllerControlKinds.Touch:
                    box = BoxOf(scene, r).Box;
                    usual = Math.Min(r.W, r.H) * AreaWordShare;
                    weight = FontWeights.Normal;
                    break;
                default:
                    return null;
            }
            var face = new Typeface(scene.Face ?? TextFaces.StandardBody, FontStyles.Normal, weight, FontStretches.Normal);
            double least = LeastWordSize * (double.IsFinite(scene.PixelsPerDip) && scene.PixelsPerDip > 0 ? scene.PixelsPerDip : 1);
            double size = double.IsFinite(usual) ? Math.Max(usual, least) : least;
            double room = box.Width * WordRoom;
            string source = text;
            var words = Words(text, face, size);
            if (words.Width > room && words.Width > 0)
            {
                // Words do not narrow exactly in proportion to their size:
                // measured, their width over their size differs by about one
                // part in ten thousand from one size to another, which on a
                // long label is more than a pixel. So the size is brought
                // down again from where the last step landed, a few times,
                // the later steps a little under the room, until the words
                // fit or reach the smallest size.
                for (int step = 0; step < 6 && words.Width > room + 0.01 && size > least; step++)
                {
                    size = Math.Max(least, size * room / words.Width * (step < 2 ? 1 : 0.995));
                    words = Words(text, face, size);
                }
                // A slip of a hundredth of a pixel is rounding, not a label
                // too long. A label is cut only at the smallest size.
                if (words.Width > room + 0.01 && size > least)
                {
                    size = least;
                    words = Words(text, face, size);
                }
                if (words.Width > room + 0.01)
                {
                    text = Cut(text, face, size, room);
                    if (text.Length == 0) return new PadWords { Source = source, Face = scene.Face, PixelsPerDip = scene.PixelsPerDip, Text = "", Size = size };
                    words = Words(text, face, size);
                }
            }
            // As outlines, smoothed as every shape is: glyphs drawn as text
            // are fitted to the target's grid, so a part of a window drawn
            // again would differ from the rest of the window at its edges.
            var outline = words.BuildGeometry(new Point(0, 0));
            outline.Freeze();
            return new PadWords
            {
                Source = source, Face = scene.Face, PixelsPerDip = scene.PixelsPerDip,
                Text = text, Size = size, Outline = outline, Width = words.Width, Height = words.Height,
            };
        }

        /// <summary>Draws control <paramref name="i"/>'s label across
        /// <paramref name="box"/>, centered along, and down at the middle or
        /// near the top: the scene's fitted words when they were made for
        /// what the scene shows now, else fitted for this drawing alone.</summary>
        private static void DrawWords(DrawingContext dc, PadScene scene, int i, Rect box, Brush brush, bool middle)
        {
            var fitted = scene.FittedWords;
            var words = fitted != null && i < fitted.Length && fitted[i] != null && fitted[i].MadeFor(scene, i) ? fitted[i] : Fit(scene, i);
            if (words == null || words.Text.Length == 0) return;
            WordsDrawnForTest?.Invoke(words.Text, words.Size);
            double x = box.X + (box.Width - words.Width) / 2;
            double y = middle ? box.Y + (box.Height - words.Height) / 2 : box.Y + Math.Max(2, box.Height * 0.04);
            dc.PushTransform(new TranslateTransform(x, y));
            dc.DrawGeometry(brush, null, words.Outline);
            dc.Pop();
        }

        private static FormattedText Words(string text, Typeface face, double size)
        {
            WordsMeasuredForTest++;
            return new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.Black, 1.0);
        }

        /// <summary>The longest start of <paramref name="text"/> that ends on
        /// a whole character (a text element: a surrogate pair, a letter with
        /// its accents) and fits <paramref name="room"/> at
        /// <paramref name="size"/>, without the spaces it ends in, found by
        /// halving. Empty when not even the first character fits.</summary>
        private static string Cut(string text, Typeface face, double size, double room)
        {
            int[] starts = StringInfo.ParseCombiningCharacters(text);
            int End(int count) => count >= starts.Length ? text.Length : starts[count];
            int least = 0, most = starts.Length;
            while (least < most)
            {
                int mid = (least + most + 1) / 2;
                if (Words(text.Substring(0, End(mid)).TrimEnd(), face, size).Width <= room) least = mid;
                else most = mid - 1;
            }
            return text.Substring(0, End(least)).TrimEnd();
        }
    }
}
