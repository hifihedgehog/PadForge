using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PadForge.Engine.Sound;
using PadForge.ViewModels;
using Wpf.Ui.Appearance;

namespace PadForge.Controls
{
    /// <summary>The graphic EQ (#347): a log-frequency response curve with one
    /// draggable handle per band.
    ///
    /// <para>Drawn in <see cref="OnRender"/> rather than built from a visual
    /// tree of shapes. The curve is a few hundred points and the handles move
    /// continuously during a drag, so churning Ellipse and Path children would
    /// cost far more than drawing does, and this keeps the whole control one
    /// file with no template to keep in sync.</para>
    ///
    /// <para>Drag moves frequency and gain together, which is the gesture
    /// people expect from an EQ. The mouse wheel over a handle changes Q,
    /// because width is the third dimension and there is nowhere else to put
    /// it without a second gesture. Both write straight through to the band,
    /// which re-encodes into the device config, so the curve edits the saved
    /// setting rather than a copy of it.</para></summary>
    public class EqCurveControl : FrameworkElement
    {
        private const double MinHz = 20.0;
        private const double MaxHz = 20000.0;
        private const double MaxDb = 24.0;
        // The rate the editor clamps at, so the drawn curve is the one of the
        // filters. A local copy is how the editor's clamp drifted away from
        // the engine's.
        private const int Rate = EqBand.EditorSampleRate;
        private const double HandleR = 6.0;

        public static readonly DependencyProperty BandsProperty =
            DependencyProperty.Register(nameof(Bands), typeof(ObservableCollection<EqBandVm>),
                typeof(EqCurveControl),
                new FrameworkPropertyMetadata(null,
                    FrameworkPropertyMetadataOptions.AffectsRender, OnBandsChanged));

        public ObservableCollection<EqBandVm> Bands
        {
            get => (ObservableCollection<EqBandVm>)GetValue(BandsProperty);
            set => SetValue(BandsProperty, value);
        }

        // Frozen once. OnRender runs on every mouse-move during a drag, and
        // the Atom x5-Z8350 perf floor is the reason these are not rebuilt
        // there: ten brushes and pens a frame is pure garbage for a drawing
        // that never changes color.
        // The grid's labels take the theme's tertiary text where the app has
        // one (LabelBrush), and this frozen gray where it does not (a test's
        // bare host).
        private static readonly Brush LabelFallback = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xC8, 0xC8, 0xC8)));

        /// <summary>What one look draws the curve with: the field and its grid,
        /// the line of 0 dB, the curve, and a handle with its ring. They are
        /// made once for a look and frozen.</summary>
        internal sealed record Tones(int Version, Brush Field, Pen Grid, Pen Zero, Pen Curve, Brush Handle, Brush HotHandle, Pen Ring);

        private static Tones s_tones;

        /// <summary>The tones of the look in force. A dark ground keeps a veil
        /// over the card with light lines. They vanish on a light ground, and a
        /// white ring around the empty handle of a band that is off does too, so
        /// there the field, its lines and the ring take the theme's brushes. A
        /// contrast theme gives those brushes its own colors, and the curve and
        /// its handles its highlight. The curve is in the look's own tone
        /// otherwise (#591).</summary>
        internal static Tones Look
        {
            get
            {
                int version = PadForge.Common.Themes.ThemeLook.Version;
                if (s_tones?.Version == version) return s_tones;
                var theme = Application.Current == null ? ApplicationTheme.Dark : ApplicationThemeManager.GetAppTheme();
                bool dark = theme == ApplicationTheme.Dark, contrast = theme == ApplicationTheme.HighContrast;
                Brush curve = contrast ? Token("EmberBrush", Colors.White) : PadForge.Common.Themes.ThemeLook.CurveBrush;
                return s_tones = new Tones(version,
                    dark ? Solid(Color.FromArgb(0x30, 0x00, 0x00, 0x00)) : Token("SteelFieldBrush", Colors.White),
                    Line(dark ? Solid(Color.FromArgb(0x38, 0xC8, 0xC8, 0xC8)) : Token("SteelMarkBrush", Colors.Gray), 1),
                    Line(dark ? Solid(Color.FromArgb(0x70, 0xC8, 0xC8, 0xC8)) : Token("TextFillColorTertiaryBrush", Colors.DimGray), 1),
                    Line(curve, 2),
                    curve,
                    contrast ? Token("TextFillColorPrimaryBrush", Colors.White) : PadForge.Common.Themes.ThemeLook.CurveHotBrush,
                    Line(dark ? Solid(Colors.White) : Token("TextFillColorPrimaryBrush", Colors.Black), 1.5));
            }
        }

        private static Brush Solid(Color color) => Frozen(new SolidColorBrush(color));
        private static Brush Token(string key, Color fallback) => Solid(PadForge.Common.Themes.ThemeTokens.Of(key, fallback));
        private static Pen Line(Brush brush, double thickness) => Frozen(new Pen(brush, thickness));
        // The labels at the 12 of a label, the frequency's above the floor.
        private const double LabelSize = 12;
        private static readonly double[] GridHz = { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };

        private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

        // Reused across renders for the same reason: one list per frame of a
        // drag is one list too many.
        private readonly List<EqBand> _scratch = new();
        private double[] _hz = [], _db = [];

        private EqBandVm _drag;
        private EqBandVm _hover;

        public EqCurveControl()
        {
            Focusable = true;
            MinHeight = 190;
            ClipToBounds = true;
            // Low frequencies stay on the left when the interface reads right
            // to left (#505). Without the pin WPF would mirror the whole
            // drawing, and the axis labels with it, into backward text.
            FlowDirection = FlowDirection.LeftToRight;
            // The labels take the body face by resource reference, so they
            // redraw in the face of the interface language, Galactic Basic's
            // Aurebesh included (#590).
            PadForge.Common.TextFaces.Follow(this, PadForge.Common.TextFaces.BodyKey);
            SetResourceReference(LabelBrushProperty, "TextFillColorTertiaryBrush");
            // A look put on while the curve shows draws it again (#591).
            PadForge.Common.Themes.ThemeTokens.Follow(this, InvalidateVisual);
        }

        private static readonly DependencyProperty LabelBrushProperty =
            DependencyProperty.Register("LabelBrush", typeof(Brush), typeof(EqCurveControl),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>The theme's tertiary text, held as a resource reference,
        /// so a theme change draws the labels again in the new theme's
        /// color.</summary>
        private Brush LabelBrush => GetValue(LabelBrushProperty) as Brush ?? LabelFallback;

        /// <summary>The labels are laid out for the display's scale, so a
        /// move to a display of another scale draws them again.</summary>
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            InvalidateVisual();
        }

        private static void OnBandsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (EqCurveControl)d;
            if (e.OldValue is ObservableCollection<EqBandVm> oldC)
            {
                CollectionChangedEventManager.RemoveHandler(oldC, c.OnCollectionChanged);
                foreach (var b in oldC) c.Unwatch(b);
            }
            if (e.NewValue is ObservableCollection<EqBandVm> newC)
            {
                CollectionChangedEventManager.AddHandler(newC, c.OnCollectionChanged);
                foreach (var b in newC) c.Watch(b);
            }
            c.InvalidateVisual();
        }

        // The bands live longer than a flyout that shows them, and they hold no curve: a closed flyout goes with its own.
        private void Watch(EqBandVm band) => PropertyChangedEventManager.AddHandler(band, OnBandChanged, string.Empty);

        private void Unwatch(EqBandVm band) => PropertyChangedEventManager.RemoveHandler(band, OnBandChanged, string.Empty);

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null) foreach (EqBandVm b in e.OldItems) Unwatch(b);
            if (e.NewItems != null) foreach (EqBandVm b in e.NewItems) Watch(b);
            InvalidateVisual();
        }

        private void OnBandChanged(object sender, PropertyChangedEventArgs e) => InvalidateVisual();

        // ── coordinate mapping ──────────────────────────────────────────────

        private double XOf(double hz)
        {
            double t = (Math.Log10(Math.Clamp(hz, MinHz, MaxHz)) - Math.Log10(MinHz))
                     / (Math.Log10(MaxHz) - Math.Log10(MinHz));
            return t * ActualWidth;
        }

        private double HzOf(double x)
        {
            double t = Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1);
            return Math.Pow(10, Math.Log10(MinHz) + t * (Math.Log10(MaxHz) - Math.Log10(MinHz)));
        }

        private double YOf(double db) => (0.5 - Math.Clamp(db, -MaxDb, MaxDb) / (2 * MaxDb)) * ActualHeight;

        private double DbOf(double y) => (0.5 - Math.Clamp(y / Math.Max(1, ActualHeight), 0, 1)) * 2 * MaxDb;

        // ── rendering ───────────────────────────────────────────────────────

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 1 || h <= 1) return;

            var look = Look;
            dc.DrawRectangle(look.Field, null, new Rect(0, 0, w, h));

            var labelBrush = LabelBrush;
            double taken = double.NegativeInfinity;
            foreach (double hz in GridHz)
            {
                double x = Math.Round(XOf(hz)) + 0.5;
                dc.DrawLine(look.Grid, new Point(x, 0), new Point(x, h));
                string t = hz >= 1000 ? (hz / 1000).ToString("0.#", CultureInfo.CurrentCulture) + "k"
                                      : hz.ToString("0", CultureInfo.CurrentCulture);
                var label = Text(t, labelBrush, LabelSize);
                // The last label stands before its line, the curve's edge, so a
                // narrow curve has no room for it beside the one of 10 kHz.
                double at = Math.Min(x + 3, w - label.Width - 3);
                if (at < taken + 4) continue;
                dc.DrawText(label, new Point(at, h - label.Height - 1));
                taken = at + label.Width;
            }
            for (double db = -MaxDb; db <= MaxDb; db += 12)
            {
                double y = Math.Round(YOf(db)) + 0.5;
                dc.DrawLine(Math.Abs(db) < 0.01 ? look.Zero : look.Grid, new Point(0, y), new Point(w, y));
                if (Math.Abs(db) > 0.01)
                    dc.DrawText(Text((db > 0 ? "+" : "") + db.ToString("0", CultureInfo.CurrentCulture), labelBrush, LabelSize),
                                new Point(3, y + 1));
            }

            var src = Bands;
            if (src == null || src.Count == 0) return;
            var bands = _scratch;
            bands.Clear();
            foreach (var v in src) bands.Add(v.ToBandPublic());

            // The response curve, one point per device pixel.
            int steps = Math.Max(64, (int)w);
            if (_hz.Length != steps + 1) (_hz, _db) = (new double[steps + 1], new double[steps + 1]);
            for (int i = 0; i <= steps; i++) _hz[i] = HzOf(i * w / steps);
            EqResponse.MagnitudesDb(bands, _hz, _db, Rate);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                bool started = false;
                for (int i = 0; i <= steps; i++)
                {
                    var p = new Point(i * w / steps, YOf(_db[i]));
                    if (!started) { g.BeginFigure(p, false, false); started = true; }
                    else g.LineTo(p, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, look.Curve, geo);

            // One handle per band, hollow when disabled.
            foreach (var vm in src)
            {
                var c = new Point(XOf(vm.FrequencyHz), YOf(GainForHandle(vm)));
                bool isHot = ReferenceEquals(vm, _hover) || ReferenceEquals(vm, _drag);
                dc.DrawEllipse(vm.Enabled ? (isHot ? look.HotHandle : look.Handle) : null, look.Ring, c, HandleR, HandleR);
            }
        }

        /// <summary>Where the handle sits vertically. Gain for the types that
        /// have one; the pass and notch types have no gain, so their handle
        /// rides the curve itself where the user can still see and grab it.</summary>
        private double GainForHandle(EqBandVm vm)
        {
            if (vm.Type is EqBandType.Peaking or EqBandType.LowShelf or EqBandType.HighShelf)
                return vm.GainDb;
            var one = new List<EqBand> { vm.ToBandPublic() };
            return EqResponse.MagnitudeDb(one, vm.FrequencyHz, Rate);
        }

        /// <summary>A label laid out for the pixels per DIP of the display the
        /// control is on.</summary>
        private FormattedText Text(string s, Brush b, double size) =>
            new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                PadForge.Common.TextFaces.TypefaceOf(this, FontWeights.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // ── interaction ─────────────────────────────────────────────────────

        private EqBandVm HitTest(Point p)
        {
            EqBandVm best = null;
            double bestD = HandleR * 2.5;
            if (Bands == null) return null;
            foreach (var vm in Bands)
            {
                double dx = p.X - XOf(vm.FrequencyHz), dy = p.Y - YOf(GainForHandle(vm));
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < bestD) { bestD = d; best = vm; }
            }
            return best;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            _drag = HitTest(p);
            if (_drag != null)
            {
                CaptureMouse();
                Focus();
                e.Handled = true;
            }
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_drag != null && IsMouseCaptured)
            {
                _drag.FrequencyHz = (float)HzOf(p.X);
                if (_drag.Type is EqBandType.Peaking or EqBandType.LowShelf or EqBandType.HighShelf)
                    _drag.GainDb = (float)DbOf(p.Y);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            var h = HitTest(p);
            if (!ReferenceEquals(h, _hover))
            {
                _hover = h;
                Cursor = h != null ? Cursors.SizeAll : Cursors.Arrow;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _drag = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _hover = null;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }

        /// <summary>Wheel over a handle changes Q, which is the band's width.
        /// Multiplicative so the feel is even across the range: Q moves in
        /// perceptual steps rather than in absolute ones that are enormous at
        /// 0.1 and invisible at 10.</summary>
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var vm = HitTest(e.GetPosition(this));
            if (vm == null) return;
            double f = e.Delta > 0 ? 1.15 : 1 / 1.15;
            vm.Q = (float)Math.Clamp(vm.Q * f, 0.05, 20.0);
            InvalidateVisual();
            e.Handled = true;
        }
    }
}
