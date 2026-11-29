using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace PadForge.Common.TouchController
{
    /// <summary>A rectangle of whole pixels: a window's place on the screen
    /// or a buffer's area.</summary>
    public readonly record struct PadPixelRect(int X, int Y, int W, int H)
    {
        public int Right => X + W;
        public int Bottom => Y + H;
    }

    /// <summary>
    /// One control's state as it is drawn (#599). Rest is the default value.
    /// </summary>
    public struct PadControlLook
    {
        /// <summary>A button held, a trigger in press style held, a stick
        /// held, a D-pad pushed, a touch area touched: the control lights in
        /// ember and draws at full opacity.</summary>
        public bool Pressed;

        /// <summary>A stick's knob, -1 to 1 of its travel along and down,
        /// 0 at rest. Kept inside the unit circle when drawn.</summary>
        public double KnobX, KnobY;

        /// <summary>A floating stick's base middle while a thumb holds it,
        /// in pixels from its box's top-left. Kept inside the box when drawn.
        /// At rest the base is at the box's middle.</summary>
        public bool BaseShown;
        public double BaseX, BaseY;

        /// <summary>A D-pad's way pushed, 0 to 7 clockwise from up, or -1.</summary>
        public int DpadWay;

        /// <summary>A trigger's pull, 0 to 1.</summary>
        public double Pull;

        /// <summary>A touch area's fingers down, as shares of the area: up
        /// to five, null for none.</summary>
        public (double X, double Y)[] Fingers;

        /// <summary>Arrange: the control is picked, ringed in ember with its
        /// round resize handle at its lower right.</summary>
        public bool Selected;

        public static PadControlLook Rest => new() { DpadWay = -1 };
    }

    /// <summary>The kind of a control's hit shape.</summary>
    public enum PadHitKind
    {
        /// <summary>An ellipse filling <see cref="PadHitShape.Bounds"/>.</summary>
        Ellipse,

        /// <summary>A rectangle with corners of <see cref="PadHitShape.Radius"/>.</summary>
        RoundRect,
    }

    /// <summary>Where a control takes a touch, in screen pixels: its
    /// drawing's shape grown on every side (PadHitShapes). Windows hands a
    /// layered window's touch to it only where the pixel's alpha is above
    /// zero, so the renderer gives every pixel of a hit shape alpha of at
    /// least 1 and every other pixel 0, and the touch windows test a touch
    /// against the same shapes.</summary>
    public readonly record struct PadHitShape(PadHitKind Kind, PadRect Bounds, double Radius)
    {
        /// <summary>Whether a screen point lies in the shape.</summary>
        public bool Contains(double x, double y)
        {
            var b = Bounds;
            if (b.W <= 0 || b.H <= 0 || x < b.X || y < b.Y || x > b.Right || y > b.Bottom) return false;
            if (Kind == PadHitKind.Ellipse)
            {
                double rx = b.W / 2, ry = b.H / 2;
                double dx = (x - (b.X + rx)) / rx, dy = (y - (b.Y + ry)) / ry;
                return dx * dx + dy * dy <= 1;
            }
            double r = Math.Min(Radius, Math.Min(b.W, b.H) / 2);
            if (r <= 0) return true;
            // The nearest point of the inner box, whose sides can meet when
            // the corners take the whole short side.
            double left = b.X + r, right = Math.Max(left, b.Right - r);
            double top = b.Y + r, bottom = Math.Max(top, b.Bottom - r);
            double cx = x < left ? left : x > right ? right : x;
            double cy = y < top ? top : y > bottom ? bottom : y;
            double ex = x - cx, ey = y - cy;
            return ex * ex + ey * ey <= r * r;
        }
    }

    /// <summary>A window's worth of a pad: one cluster's controls and the
    /// place that holds their hit shapes, in whole screen pixels.</summary>
    public sealed class PadClusterWindow
    {
        public int Cluster;
        public int[] Controls = Array.Empty<int>();
        public PadPixelRect Place;
    }

    /// <summary>
    /// A pad placed on a screen, ready to draw and to touch (#599): the pad,
    /// its placement (PadPlacement.Place), each control's label and state,
    /// and the face its words are drawn in. The overlay's windows, Arrange
    /// and the page's pictures all draw from one of these.
    /// </summary>
    public sealed class PadScene
    {
        /// <summary>How far, in units, a hit shape reaches past its drawing
        /// on every side: a thumb that cannot feel an edge lands a little
        /// wide. Never past halfway to a control of another cluster, so the
        /// clusters' windows stay apart.</summary>
        public const double HitMarginUnits = 3;

        /// <summary>A touch area's reach past its edge, in pixels: only the
        /// smoothing of its edge, since the area is the surface.</summary>
        public const double TouchAreaMarginPixels = 2;

        public PadScene(TouchControllerPad pad, PadPlacementResult placement, double screenWidth, double screenHeight)
        {
            Pad = pad ?? throw new ArgumentNullException(nameof(pad));
            Placement = placement ?? throw new ArgumentNullException(nameof(placement));
            ScreenWidth = screenWidth;
            ScreenHeight = screenHeight;
            int n = Math.Min(pad.Controls.Count, placement.Rects.Length);
            Count = n;
            Labels = new string[n];
            Looks = new PadControlLook[n];
            for (int i = 0; i < n; i++) Looks[i] = PadControlLook.Rest;
            HitShapes = BuildHitShapes();
        }

        public TouchControllerPad Pad { get; }
        public PadPlacementResult Placement { get; }
        public double ScreenWidth { get; }
        public double ScreenHeight { get; }

        /// <summary>The controls drawn: the pad's, as far as the placement
        /// has rectangles for them.</summary>
        public int Count { get; }

        /// <summary>Each control's label, null or empty for none
        /// (PadLabels gives them by the Labels setting).</summary>
        public string[] Labels { get; }

        /// <summary>Each control's state as drawn.</summary>
        public PadControlLook[] Looks { get; }

        /// <summary>The face the labels are drawn in: the interface's body
        /// face, chosen on the interface's thread for its language.</summary>
        public FontFamily Face { get; set; } = TextFaces.StandardBody;

        /// <summary>The look's tones the pad is drawn in, set on the
        /// interface's thread with the scene (PadPalette.OfLook).</summary>
        public PadPalette Palette { get; set; } = PadPalette.Stock;

        /// <summary>The display's pixels for each DIP, 1.5 at 150%, set with
        /// the scene: the smallest size a label is drawn at is
        /// PadRenderer.LeastWordSize DIPs in the display's pixels.</summary>
        public double PixelsPerDip { get; set; } = 1;

        /// <summary>Each control's label fitted to its control
        /// (PadRenderer.Fit), made by <see cref="FitLabels"/>. Null until
        /// then.</summary>
        internal PadRenderer.PadWords[] FittedWords { get; private set; }

        /// <summary>
        /// Fits each control's label to its control once, after
        /// <see cref="Labels"/>, <see cref="Face"/> and
        /// <see cref="PixelsPerDip"/> are set: its size, its cut and its
        /// outline, kept with the scene, so every redraw draws them without
        /// measuring text. Call it on the thread that made the scene, before
        /// the scene is handed on. A label set or changed after it is fitted
        /// again on each drawing until this is called again.
        /// </summary>
        public void FitLabels() => FitLabels(null);

        /// <summary>
        /// Fits each control's label as <see cref="FitLabels()"/> does, and
        /// takes the fitting <paramref name="earlier"/> made for a control at
        /// the same place in the pad that is fitted alike there: the same
        /// label, face, scale, kind and shape, a rectangle of the same size
        /// and the same stroke. An editor that makes a scene for each change
        /// measures only the labels the change moved.
        /// </summary>
        public void FitLabels(PadScene earlier)
        {
            var words = new PadRenderer.PadWords[Count];
            var kept = earlier?.FittedWords;
            for (int i = 0; i < Count; i++)
                words[i] = kept != null && i < kept.Length && i < earlier.Count && kept[i] != null && kept[i].MadeFor(this, i) && FitsAlike(earlier, i)
                    ? kept[i] : PadRenderer.Fit(this, i);
            FittedWords = words;
        }

        /// <summary>Whether control <paramref name="i"/> has what a label's
        /// fitting reads, as in <paramref name="earlier"/>: its kind, shape,
        /// size and the stroke the scale gives (PadRenderer.Fit).</summary>
        private bool FitsAlike(PadScene earlier, int i)
        {
            TouchControllerControl a = Control(i), b = earlier.Control(i);
            PadRect ra = Rect(i), rb = earlier.Rect(i);
            return a.Kind == b.Kind && a.Shape == b.Shape && ra.W.Equals(rb.W) && ra.H.Equals(rb.H)
                   && Placement.Scale.Equals(earlier.Placement.Scale);
        }

        /// <summary>Each control's hit shape, in screen pixels.</summary>
        public PadHitShape[] HitShapes { get; }

        public TouchControllerControl Control(int i) => Pad.Controls[i];

        public PadRect Rect(int i) => Placement.Rects[i];

        /// <summary>The control a touch at a whole pixel lands on, as
        /// WM_POINTER's ptPixelLocation gives it in the scene's pixels: the
        /// pixel's middle, where the hit rule tests each pixel of a window
        /// (PadRenderer), so a touch Windows gives the window finds its
        /// control.</summary>
        public int ControlAtPixel(int x, int y, IReadOnlyList<int> among = null) => ControlAt(x + 0.5, y + 0.5, among);

        /// <summary>The first control whose hit shape holds the point, the
        /// nearest by its middle when several do, or -1.</summary>
        public int ControlAt(double x, double y, IReadOnlyList<int> among = null)
        {
            int best = -1;
            double bestDistance = double.PositiveInfinity;
            int count = among?.Count ?? Count;
            for (int k = 0; k < count; k++)
            {
                int i = among != null ? among[k] : k;
                if (!HitShapes[i].Contains(x, y)) continue;
                var r = Rect(i);
                double dx = x - (r.X + r.W / 2), dy = y - (r.Y + r.H / 2);
                double d = dx * dx + dy * dy;
                if (d < bestDistance) { bestDistance = d; best = i; }
            }
            return best;
        }

        /// <summary>The drawing's own shape of each kind of control, in
        /// pixels: a round button's circle, a pill's or a trigger's rounded
        /// box, a fixed stick's circle, a floating stick's whole box (its
        /// zone takes the thumb anywhere in it), a D-pad's box and a touch
        /// area's box.</summary>
        internal PadHitShape ArtShape(int i)
        {
            var w = Control(i);
            var r = Rect(i);
            double small = Math.Min(r.W, r.H);
            switch (w.Kind)
            {
                case TouchControllerControlKinds.Button when w.Shape == TouchControllerControl.ShapeRound:
                    return new PadHitShape(PadHitKind.Ellipse,
                        new PadRect(r.X + (r.W - small) / 2, r.Y + (r.H - small) / 2, small, small), 0);
                case TouchControllerControlKinds.Button:
                    return new PadHitShape(PadHitKind.RoundRect, r, small / 2);
                case TouchControllerControlKinds.Stick when w.IsFloatingStick:
                    return new PadHitShape(PadHitKind.RoundRect, r, small * PadRenderer.ZoneCorner);
                case TouchControllerControlKinds.Stick:
                    return new PadHitShape(PadHitKind.Ellipse,
                        new PadRect(r.X + (r.W - small) / 2, r.Y + (r.H - small) / 2, small, small), 0);
                case TouchControllerControlKinds.Dpad:
                    return new PadHitShape(PadHitKind.RoundRect, r, small * 0.08);
                case TouchControllerControlKinds.Slider:
                    return new PadHitShape(PadHitKind.RoundRect, r, PadRenderer.SliderCornerUnits * Placement.Scale);
                default:
                    return new PadHitShape(PadHitKind.RoundRect, r, PadRenderer.SliderCornerUnits * Placement.Scale);
            }
        }

        private PadHitShape[] BuildHitShapes()
        {
            var shapes = new PadHitShape[Count];
            var clusters = Placement.Clusters;
            for (int i = 0; i < Count; i++)
            {
                var art = ArtShape(i);
                bool touch = Control(i).Kind == TouchControllerControlKinds.Touch;
                double margin = touch ? TouchAreaMarginPixels : Math.Max(TouchAreaMarginPixels, HitMarginUnits * Placement.Scale);
                // Never past halfway to a control of another cluster. Two
                // controls of two clusters are always apart along one way:
                // placement keeps clusters at least GapLeast units apart.
                var mine = Rect(i);
                for (int j = 0; j < Count; j++)
                {
                    if (j == i || (i < clusters.Length && j < clusters.Length && clusters[i] == clusters[j])) continue;
                    var other = Rect(j);
                    double gap = Math.Max(PadPlacement.Apart(mine.X, mine.W, other.X, other.W),
                                          PadPlacement.Apart(mine.Y, mine.H, other.Y, other.H));
                    if (gap > 0) margin = Math.Min(margin, Math.Max(0, gap / 2 - 0.5));
                }
                var b = art.Bounds;
                var grown = new PadRect(b.X - margin, b.Y - margin, b.W + 2 * margin, b.H + 2 * margin);
                shapes[i] = new PadHitShape(art.Kind, grown, art.Kind == PadHitKind.RoundRect ? art.Radius + margin : 0);
            }
            return shapes;
        }

        /// <summary>One window per cluster: its controls, and the whole
        /// pixels that hold their hit shapes, inside the screen. A cluster's
        /// window holds only what it draws, as the crosshairs' windows do.
        /// Two windows can overlap where one cluster's box takes in another
        /// cluster's control (an L of controls around a lone button). Every
        /// pixel of a window outside its own controls' hit shapes has alpha
        /// 0, and hit shapes of two clusters never meet, so a touch there
        /// passes to the other window.</summary>
        public List<PadClusterWindow> ClusterWindows()
        {
            var byCluster = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < Count; i++)
            {
                int c = i < Placement.Clusters.Length ? Placement.Clusters[i] : i;
                if (!byCluster.TryGetValue(c, out var list)) byCluster[c] = list = new List<int>();
                list.Add(i);
            }
            var windows = new List<PadClusterWindow>();
            foreach (var (cluster, members) in byCluster)
            {
                double left = double.PositiveInfinity, top = double.PositiveInfinity;
                double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
                foreach (int i in members)
                {
                    var b = HitShapes[i].Bounds;
                    left = Math.Min(left, b.X);
                    top = Math.Min(top, b.Y);
                    right = Math.Max(right, b.Right);
                    bottom = Math.Max(bottom, b.Bottom);
                }
                int x0 = (int)Math.Floor(Math.Max(0, left)), y0 = (int)Math.Floor(Math.Max(0, top));
                int x1 = (int)Math.Ceiling(Math.Min(ScreenWidth, right)), y1 = (int)Math.Ceiling(Math.Min(ScreenHeight, bottom));
                if (x1 <= x0 || y1 <= y0) continue;
                windows.Add(new PadClusterWindow { Cluster = cluster, Controls = members.ToArray(), Place = new PadPixelRect(x0, y0, x1 - x0, y1 - y0) });
            }
            return windows;
        }

        /// <summary>
        /// The whole pixels a change of control <paramref name="i"/>'s look
        /// from <paramref name="before"/> to <paramref name="after"/> draws
        /// again: a stick's knob, and a floating stick's base, where it was
        /// and where it is; a trigger's band between its two pulls; a touch
        /// area's finger dots where they were and are; and the whole drawing
        /// of a button, a D-pad, or any control that lights or goes out or is
        /// picked in Arrange. Empty when nothing drawn changes. A window draws
        /// that part again with <see cref="ControlsMeeting"/>'s controls.
        /// </summary>
        public PadPixelRect DirtyBetween(int i, PadControlLook before, PadControlLook after)
        {
            var w = Control(i);
            var r = Rect(i);
            double pad = PadRenderer.Stroke(this) + 2;
            var whole = ArtShape(i).Bounds;
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            void Take(double left, double top, double right, double bottom)
            {
                x0 = Math.Min(x0, left - pad); y0 = Math.Min(y0, top - pad);
                x1 = Math.Max(x1, right + pad); y1 = Math.Max(y1, bottom + pad);
            }
            void TakeRect(PadRect b) => Take(b.X, b.Y, b.Right, b.Bottom);
            if (before.Selected != after.Selected) TakeRect(ArrangeBounds(i));
            // A control that lights or goes out draws at another opacity
            // (PadRenderer.DrawControl), the whole of it.
            bool pressed = before.Pressed != after.Pressed;
            if (pressed) TakeRect(whole);
            switch (w.Kind)
            {
                case TouchControllerControlKinds.Stick:
                {
                    var a = PadRenderer.StickParts(r, w.IsFloatingStick, before);
                    var b = PadRenderer.StickParts(r, w.IsFloatingStick, after);
                    if (a.Base != b.Base || pressed)
                    {
                        Take(a.Base.X - a.BaseRadius, a.Base.Y - a.BaseRadius, a.Base.X + a.BaseRadius, a.Base.Y + a.BaseRadius);
                        Take(b.Base.X - b.BaseRadius, b.Base.Y - b.BaseRadius, b.Base.X + b.BaseRadius, b.Base.Y + b.BaseRadius);
                    }
                    if (a.Knob != b.Knob || pressed)
                    {
                        Take(a.Knob.X - a.KnobRadius, a.Knob.Y - a.KnobRadius, a.Knob.X + a.KnobRadius, a.Knob.Y + a.KnobRadius);
                        Take(b.Knob.X - b.KnobRadius, b.Knob.Y - b.KnobRadius, b.Knob.X + b.KnobRadius, b.Knob.Y + b.KnobRadius);
                    }
                    break;
                }
                case TouchControllerControlKinds.Dpad:
                    if (before.DpadWay != after.DpadWay) TakeRect(whole);
                    break;
                case TouchControllerControlKinds.Slider:
                {
                    var (box, _) = PadRenderer.BoxOf(this, r);
                    double a = PadRenderer.FillTop(box, before.Pull), b = PadRenderer.FillTop(box, after.Pull);
                    if (a != b) Take(box.X, Math.Min(a, b), box.Right, Math.Max(a, b));
                    break;
                }
                case TouchControllerControlKinds.Touch:
                {
                    var (box, _) = PadRenderer.BoxOf(this, r);
                    void Dots(PadControlLook look)
                    {
                        if (look.Fingers == null) return;
                        int shown = Math.Min(look.Fingers.Length, PadForge.Engine.TouchControllerDevice.MaxFingers);
                        for (int f = 0; f < shown; f++)
                        {
                            var (m, d) = PadRenderer.FingerDot(this, box, look.Fingers[f].X, look.Fingers[f].Y);
                            Take(m.X - d, m.Y - d, m.X + d, m.Y + d);
                        }
                    }
                    if (!SameFingers(before.Fingers, after.Fingers)) { Dots(before); Dots(after); }
                    break;
                }
            }
            if (double.IsInfinity(x0)) return default;
            int ix0 = (int)Math.Floor(Math.Max(0, x0)), iy0 = (int)Math.Floor(Math.Max(0, y0));
            int ix1 = (int)Math.Ceiling(Math.Min(ScreenWidth, x1)), iy1 = (int)Math.Ceiling(Math.Min(ScreenHeight, y1));
            return ix1 > ix0 && iy1 > iy0 ? new PadPixelRect(ix0, iy0, ix1 - ix0, iy1 - iy0) : default;
        }

        private static bool SameFingers((double X, double Y)[] a, (double X, double Y)[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int k = 0; k < a.Length; k++) if (a[k] != b[k]) return false;
            return true;
        }

        /// <summary>What Arrange's marks of a control cover: its outline and
        /// its handle.</summary>
        internal PadRect ArrangeBounds(int i)
        {
            var r = Rect(i);
            double reach = Math.Max(16, 5.6 * Placement.Scale) / 2 + Math.Max(2, 0.5 * Placement.Scale) + Math.Max(2, 0.77 * Placement.Scale) + 2;
            return new PadRect(r.X - reach, r.Y - reach, r.W + 2 * reach, r.H + 2 * reach);
        }

        /// <summary>The controls among <paramref name="among"/> (all when
        /// null) whose hit shapes meet <paramref name="area"/>: what a part
        /// of a window is drawn again with, so the hit rule of a neighbor
        /// whose shape reaches into the part is kept. In Arrange
        /// (<paramref name="arranging"/>) a control's outline and handle
        /// count too, since they reach past its hit shape.</summary>
        public List<int> ControlsMeeting(PadPixelRect area, IReadOnlyList<int> among = null, bool arranging = false)
        {
            var meeting = new List<int>();
            int count = among?.Count ?? Count;
            for (int k = 0; k < count; k++)
            {
                int i = among != null ? among[k] : k;
                if (Meets(HitShapes[i].Bounds, area) || (arranging && Meets(ArrangeBounds(i), area))) meeting.Add(i);
            }
            return meeting;
        }

        private static bool Meets(PadRect b, PadPixelRect area)
            => b.X < area.Right && b.Right > area.X && b.Y < area.Bottom && b.Bottom > area.Y;

        /// <summary>The whole pixels that hold every control's hit shape:
        /// the area a picture of the whole pad is drawn in.</summary>
        public PadPixelRect Bounds()
        {
            if (Count == 0) return default;
            double left = double.PositiveInfinity, top = double.PositiveInfinity;
            double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
            foreach (var s in HitShapes)
            {
                left = Math.Min(left, s.Bounds.X);
                top = Math.Min(top, s.Bounds.Y);
                right = Math.Max(right, s.Bounds.Right);
                bottom = Math.Max(bottom, s.Bounds.Bottom);
            }
            int x0 = (int)Math.Floor(left), y0 = (int)Math.Floor(top);
            return new PadPixelRect(x0, y0, (int)Math.Ceiling(right) - x0, (int)Math.Ceiling(bottom) - y0);
        }
    }
}
