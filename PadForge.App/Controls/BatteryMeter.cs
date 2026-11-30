using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PadForge.Controls
{
    /// <summary>A battery drawn as a meter (#574, the world-class pass): an
    /// outline with a cap at its end and a bar inside that is as long as
    /// the charge. The page's styles color it by state: the text color at
    /// rest and gold while low. A level read faster than its number, in the
    /// one shape every page uses.
    ///
    /// <para>While the battery charges, a bolt in the cold blue stands after
    /// the cap and breathes, and holds steady once the level reads 100
    /// (#611). It is the one mark for charging: the meter keeps its own
    /// colors. The bolt was cut out of the bar in the color under the meter,
    /// so it showed only where the bar ran behind it, nothing below about 37%
    /// and the whole bolt only from about 64%, about 5 by 9 at the meter's
    /// size (owner, 2026-11-29: "Charging isn't obvious").</para>
    ///
    /// <para>It draws itself, so it has the same crisp edge at every size
    /// and needs no icon font: a run of text in an icon font drew two boxes
    /// while it was empty (seen 2026-11-13). It is 26 by 12 unless a Height
    /// is set, 34.5 by 12 while it charges, and its width follows the height
    /// in those proportions: a Width alone does not size it. With no battery
    /// to show (<see cref="Percent"/> under zero) it draws nothing and takes
    /// no room.</para>
    ///
    /// <para>It is a picture beside the percentage, which carries the
    /// number, so it is no automation element.</para></summary>
    public sealed class BatteryMeter : FrameworkElement
    {
        /// <summary>The meter's own width and height, in its own units.</summary>
        internal const double UnitWidth = 26, UnitHeight = 12;

        /// <summary>The bar's room inside the outline, and the least of it a
        /// battery with any charge at all shows.</summary>
        internal const double BarRoom = 17.5, BarLeast = 2.5;

        /// <summary>The room the bolt takes after the cap while the battery
        /// charges: 2 between the cap and the bolt, and the bolt, which is
        /// the meter's height tall.</summary>
        internal const double BoltRoom = 8.5;

        /// <summary>How far the bolt dims as it breathes, and how long one
        /// way takes: a cycle of 2 seconds, as the approved board breathes
        /// it.</summary>
        internal const double BreathLow = 0.35;
        internal static readonly TimeSpan BreathTime = TimeSpan.FromSeconds(1);

        public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
            nameof(Percent), typeof(int), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
                (d, _) => ((BatteryMeter)d).Retarget()));

        public static readonly DependencyProperty ChargingProperty = DependencyProperty.Register(
            nameof(Charging), typeof(bool), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
                (d, _) => ((BatteryMeter)d).Retarget()));

        public static readonly DependencyProperty LowProperty = DependencyProperty.Register(
            nameof(Low), typeof(bool), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
            nameof(Stroke), typeof(Brush), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill), typeof(Brush), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty BoltBrushProperty = DependencyProperty.Register(
            nameof(BoltBrush), typeof(Brush), typeof(BatteryMeter),
            new FrameworkPropertyMetadata(null, (d, _) => ((BatteryMeter)d)._bolt.InvalidateVisual()));

        /// <summary>The charge from 0 to 100, or under zero for no battery.</summary>
        public int Percent
        {
            get => (int)GetValue(PercentProperty);
            set => SetValue(PercentProperty, value);
        }

        /// <summary>Whether the battery is charging, or charged and still on
        /// its cable (SDL's power state): the bolt stands after the cap.</summary>
        public bool Charging
        {
            get => (bool)GetValue(ChargingProperty);
            set => SetValue(ChargingProperty, value);
        }

        /// <summary>Whether the charge is at or under the level the user
        /// asked to be told of. The styles turn the meter gold. The bolt
        /// stays cold blue, so a low battery on its cable shows both.</summary>
        public bool Low
        {
            get => (bool)GetValue(LowProperty);
            set => SetValue(LowProperty, value);
        }

        /// <summary>The outline's and the cap's color.</summary>
        public Brush Stroke
        {
            get => (Brush)GetValue(StrokeProperty);
            set => SetValue(StrokeProperty, value);
        }

        /// <summary>The bar's color.</summary>
        public Brush Fill
        {
            get => (Brush)GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        /// <summary>The bolt's color: the cold blue of the physical side,
        /// followed live across themes.</summary>
        public Brush BoltBrush
        {
            get => (Brush)GetValue(BoltBrushProperty);
            set => SetValue(BoltBrushProperty, value);
        }

        /// <summary>Whether the bolt is breathing.</summary>
        internal bool IsBreathing { get; private set; }

        /// <summary>The bolt's points, in the meter's units.</summary>
        internal static System.Collections.Generic.IReadOnlyList<Point> BoltPoints => Bolt.Points;

        /// <summary>The bolt's opacity, which the breath animates.</summary>
        internal double BoltLevel => _bolt.Opacity;

        /// <summary>Mirrors Windows' animation setting. A test sets it.</summary>
        internal static Func<bool> MotionEnabled = () => SystemParameters.ClientAreaAnimation;

        /// <summary>Whether the app is in front, where an endless breath may
        /// run: the ambient motion probe's answer, as Halo reads it. A test
        /// sets it.</summary>
        internal static Func<bool> AppInFront = () => PadForge.Common.AmbientMotionProbe.Instance.IsAppActive;

        private readonly Bolt _bolt;

        public BatteryMeter()
        {
            _bolt = new Bolt(this) { IsHitTestVisible = false };
            AddVisualChild(_bolt);
            SetResourceReference(BoltBrushProperty, "ColdBrush");
            // Halo's rule: the breath runs only while the meter is in a
            // window, and Loaded can come again with no Unloaded between, so
            // the probe is let go before it is taken. The main window keeps
            // its pages loaded and collapses the ones not shown, so the breath
            // also needs the meter visible: a charging pad on the Devices page
            // keeps no clock alive while Home shows.
            Loaded += (_, _) =>
            {
                PadForge.Common.AmbientMotionProbe.Instance.PropertyChanged -= OnAmbientMotionChanged;
                PadForge.Common.AmbientMotionProbe.Instance.PropertyChanged += OnAmbientMotionChanged;
                Retarget();
            };
            Unloaded += (_, _) =>
            {
                PadForge.Common.AmbientMotionProbe.Instance.PropertyChanged -= OnAmbientMotionChanged;
                Hold();
            };
            IsVisibleChanged += (_, _) => Retarget();
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index)
            => index == 0 ? _bolt : throw new ArgumentOutOfRangeException(nameof(index));

        /// <summary>The bar's length, in the meter's own units, for a charge:
        /// in proportion to it, and never so short that a low battery shows
        /// no bar at all. No bar for an empty or unknown battery.</summary>
        internal static double BarLength(int percent)
            => percent <= 0 ? 0 : Math.Max(BarLeast, BarRoom * Math.Min(percent, 100) / 100.0);

        /// <summary>The meter's width in its own units: the bolt's room is
        /// added while the battery charges.</summary>
        internal static double UnitsWide(bool charging) => UnitWidth + (charging ? BoltRoom : 0);

        /// <summary>Whether the bolt breathes for a state: while the battery
        /// charges and reads under 100, and steady once it reads 100.</summary>
        internal static bool BreathesAt(bool charging, int percent) => charging && percent >= 0 && percent < 100;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Percent < 0)
            {
                _bolt.Measure(default);
                return default;
            }
            double height = double.IsNaN(Height) ? UnitHeight : Height;
            var size = new Size(height * UnitsWide(Charging) / UnitHeight, height);
            _bolt.Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _bolt.Arrange(new Rect(finalSize));
            return finalSize;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Percent < 0 || ActualHeight <= 0) return;
            double u = ActualHeight / UnitHeight;
            Brush stroke = Stroke, fill = Fill ?? Stroke;
            if (stroke == null) return;

            var pen = new Pen(stroke, 1.5 * u);
            pen.Freeze();
            dc.DrawRoundedRectangle(null, pen, new Rect(0.75 * u, 0.75 * u, 21.5 * u, 10.5 * u), 2.75 * u, 2.75 * u);
            dc.DrawRoundedRectangle(stroke, null, new Rect(23.5 * u, 3.5 * u, 2 * u, 5 * u), u, u);
            double bar = BarLength(Percent);
            if (bar > 0)
                dc.DrawRoundedRectangle(fill, null, new Rect(2.75 * u, 2.75 * u, bar * u, 6.5 * u), 1.25 * u, 1.25 * u);
        }

        /// <summary>Puts the bolt at full and stops its breath.</summary>
        private void Hold()
        {
            IsBreathing = false;
            _bolt.BeginAnimation(OpacityProperty, null);
            _bolt.Opacity = 1.0;
        }

        /// <summary>Breathes the bolt or holds it, by the state and by where
        /// the app is.</summary>
        private void Retarget()
        {
            _bolt.InvalidateVisual();
            if (BreathesAt(Charging, Percent) && IsLoaded && IsVisible && MotionEnabled() && AppInFront())
            {
                if (!IsBreathing) Breathe();
                return;
            }
            Hold();
        }

        private void Breathe()
        {
            IsBreathing = true;
            var breath = new DoubleAnimation(1.0, BreathLow, BreathTime)
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            // A slow rise and fall of opacity needs no more than 30 frames a
            // second, as Halo's breath. WPF reads the rate from the root of a
            // clock tree, which an animation begun on a property is.
            Timeline.SetDesiredFrameRate(breath, 30);
            _bolt.BeginAnimation(OpacityProperty, breath);
        }

        private void OnAmbientMotionChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PadForge.Common.AmbientMotionProbe.IsAppActive)) FollowApp();
        }

        /// <summary>The app came to the front or left it. A breath is
        /// ambient motion that costs its frames whether or not anyone can see
        /// it, so the bolt holds at full while the app is behind another
        /// window, minimized or in the tray, and breathes again when the app
        /// is back (Halo.FollowApp).</summary>
        internal void FollowApp() => Retarget();

        /// <summary>The bolt after the cap: the meter's own bolt, the height
        /// of the meter, solid in the bolt's color. A child of its own, so its
        /// opacity can breathe without the meter drawing again.</summary>
        private sealed class Bolt : FrameworkElement
        {
            private readonly BatteryMeter _meter;

            internal Bolt(BatteryMeter meter) => _meter = meter;

            /// <summary>The bolt's points in the meter's units, after the cap:
            /// the points the meter's bolt had over the bar, (12.6, 1.6) to
            /// (11.4, 5.4) at 4.8 by 8.8, set 2 after the cap and scaled to the
            /// meter's height of 12.</summary>
            internal static readonly Point[] Points =
            {
                new(32.14, 0), new(27.5, 6.55), new(31.05, 6.55), new(29.14, 12), new(34.05, 5.18), new(30.5, 5.18),
            };

            protected override void OnRender(DrawingContext dc)
            {
                if (!_meter.Charging || _meter.Percent < 0 || ActualHeight <= 0) return;
                Brush brush = _meter.BoltBrush;
                if (brush == null) return;
                double u = ActualHeight / UnitHeight;
                var bolt = new StreamGeometry();
                using (var g = bolt.Open())
                {
                    g.BeginFigure(new Point(Points[0].X * u, Points[0].Y * u), true, true);
                    for (int i = 1; i < Points.Length; i++)
                        g.LineTo(new Point(Points[i].X * u, Points[i].Y * u), true, true);
                }
                bolt.Freeze();
                dc.DrawGeometry(brush, null, bolt);
            }
        }
    }
}
