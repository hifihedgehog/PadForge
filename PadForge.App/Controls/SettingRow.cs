using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PadForge.Controls
{
    /// <summary>
    /// One setting's row (#574): its label, its control, its value, then
    /// whatever belongs at the row's far right (its reset, a Test button).
    /// Children are placed in order from the left, each at the width it
    /// asks for, and a child docked right (<c>DockPanel.Dock="Right"</c>,
    /// which the reset styles set) is placed from the right edge, the first
    /// of them outermost.
    ///
    /// <para>One child gives way when the row is narrower than its
    /// children. A child marked <see cref="FillsProperty"/> is that child
    /// and takes all the room the row has left, up to its <c>MaxWidth</c>
    /// when it has one, so a line of text beside a switch wraps inside the
    /// row and a pair of meters widens with it. With none marked it is the
    /// first slider that has no width of its own: it takes its
    /// <c>MaxWidth</c> while the row has room and what is left when it has
    /// not, so a narrow window narrows the slider and keeps the reset in
    /// view. A DockPanel hands each child its full width in turn, and the
    /// last one, the reset, got none. With <see cref="Grow"/> set the
    /// slider takes all the room left as well. Grow is the slider's: a
    /// child marked to fill still stops at its MaxWidth.</para>
    ///
    /// <para>A row lays its parts out within its <see cref="ReachProperty"/>,
    /// 660 unless a page sets another, however wide the row itself is: a
    /// row ran the width of its card with its reset at the far end, and on
    /// a wide window a reset stood up to 900 from the slider it resets
    /// (seen 2026-11-13). Within the reach the reset is beside the value,
    /// and the resets of a card stand in one column. A row whose parts need
    /// more than the reach has what they need.</para>
    ///
    /// <para>What follows the child that gives way is the row's value: a
    /// number, and its unit when it has one. With <see cref="ValueWidth"/>
    /// set, the value stands at the start of a column that wide, right
    /// after the slider, so the sliders of a card end at one line and
    /// their value boxes start at one, a box with a unit and one without
    /// alike, as the rows of a card with fixed sliders stand. A value at
    /// the column's right put a box with no unit after it further right
    /// than the boxes over it (seen in the 6.1.0 screenshots).</para>
    ///
    /// <para>With <see cref="EndsProperty"/> set, on the row or on anything
    /// that holds it, the row is the Settings board's: its first child, the
    /// label, takes the room the row has left and wraps in it, every other
    /// child stands at the row's end in the order written, and the reset
    /// comes last, <see cref="EndGap"/> after them. A child marked
    /// <see cref="AsideProperty"/>, a line on what the setting reports,
    /// stands before the controls it was written after, so the switches of
    /// a card stay in one column whatever each row reports. The child
    /// marked to fill is the one that gives way first when the row is
    /// narrow, down to <see cref="FillLeast"/>, and then the label wraps.
    /// Such a row keeps its parts within its reach as every row does, so
    /// its reset stands in the column of its card's other resets, unless
    /// its words on one line need more. The Settings page sets no reach:
    /// it holds its cards to a column and its board puts the controls at
    /// the card's end.</para>
    ///
    /// <para>A row with a child marked <see cref="FoldsProperty"/> folds
    /// when it has no room for all its parts on one line: the marked
    /// children go to a second line under the others. The Diagnostics
    /// card's rows were drawn for a wide window, and in the window PadForge
    /// opens with, the words beside a button stood one letter under the
    /// other and a switch ran out of the card (7.1.0). When what went down
    /// is the child that gave way, the label takes its room and the
    /// controls stand at the row's end, as with Ends set. When another
    /// child gives way the first line stays as it was. On the second line a
    /// child that fills runs from the row's start, and with none the line
    /// starts under the control over it. Where even then the label has less
    /// than <see cref="FoldRoom"/> beside controls that stand at the row's
    /// end, it has a line to itself, its words come next, and the controls
    /// under them.</para>
    /// </summary>
    public sealed class SettingRow : Panel
    {
        public static readonly DependencyProperty GrowProperty = DependencyProperty.Register(
            nameof(Grow), typeof(bool), typeof(SettingRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty ValueWidthProperty = DependencyProperty.Register(
            nameof(ValueWidth), typeof(double), typeof(SettingRow),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty FillsProperty = DependencyProperty.RegisterAttached(
            "Fills", typeof(bool), typeof(SettingRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

        /// <summary>The most width a row lays its parts out in. Set on a
        /// page or a card, every row inside reads it. Infinity lets a row
        /// run its whole width.</summary>
        public static readonly DependencyProperty ReachProperty = DependencyProperty.RegisterAttached(
            "Reach", typeof(double), typeof(SettingRow),
            new FrameworkPropertyMetadata(DefaultReach, FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        /// <summary>A label of 230, a slider of 260, a value with its unit,
        /// a Test button and a reset, which take 649, with a little to
        /// spare.</summary>
        internal const double DefaultReach = 660;

        /// <summary>Whether a row's controls stand at its end, after a label
        /// that takes the room. Set on a page or a card, every row inside
        /// reads it.</summary>
        public static readonly DependencyProperty EndsProperty = DependencyProperty.RegisterAttached(
            "Ends", typeof(bool), typeof(SettingRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        public static bool GetEnds(DependencyObject element) => (bool)element.GetValue(EndsProperty);

        public static void SetEnds(DependencyObject element, bool value) => element.SetValue(EndsProperty, value);

        /// <summary>A child of a row whose controls stand at its end that
        /// stands before those controls: what the setting reports, beside
        /// its switch and not after it.</summary>
        public static readonly DependencyProperty AsideProperty = DependencyProperty.RegisterAttached(
            "Aside", typeof(bool), typeof(SettingRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure
                | FrameworkPropertyMetadataOptions.AffectsParentArrange));

        public static bool GetAside(UIElement element) => (bool)element.GetValue(AsideProperty);

        public static void SetAside(UIElement element, bool value) => element.SetValue(AsideProperty, value);

        /// <summary>A child that goes to a second line when its row has no
        /// room for all its parts on one: the words beside a switch, or the
        /// box that a picker's last choice opens. A row's marked children
        /// go together.</summary>
        public static readonly DependencyProperty FoldsProperty = DependencyProperty.RegisterAttached(
            "Folds", typeof(bool), typeof(SettingRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

        public static bool GetFolds(UIElement element) => (bool)element.GetValue(FoldsProperty);

        public static void SetFolds(UIElement element, bool value) => element.SetValue(FoldsProperty, value);

        /// <summary>The width a label takes on a row of one line, its margin
        /// with it, so what follows the labels of a card starts in one
        /// column. On a row that folds, and on one whose controls stand at
        /// its end, the label takes the room there is. A Width of the
        /// label's own would hold there too, and cut its words.</summary>
        public static readonly DependencyProperty ColumnProperty = DependencyProperty.RegisterAttached(
            "Column", typeof(double), typeof(SettingRow),
            new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

        public static double GetColumn(UIElement element) => (double)element.GetValue(ColumnProperty);

        public static void SetColumn(UIElement element, double value) => element.SetValue(ColumnProperty, value);

        /// <summary>The room a label and a line of words keep, their margin
        /// aside, on a row that can fold: with less, the row folds. The
        /// narrowest the Diagnostics board draws in English is 198.</summary>
        internal const double FoldRoom = 160;

        /// <summary>The room between a row's last control and its reset
        /// where the controls stand at the row's end: the board's 12.</summary>
        internal const double EndGap = 12;

        /// <summary>The least the child that gives way keeps before the
        /// label wraps, unless it asks for less: enough for a few words of
        /// a line that wraps.</summary>
        internal const double FillLeast = 96;

        /// <summary>How far under its wanted width a part's share may fall
        /// and still count as the width it asked for: what the subtractions
        /// that share out the row leave in the last digits.</summary>
        private const double WidthSlack = 0.001;

        /// <summary>How a row whose controls stand at its end shares its
        /// width between the label and the child that gives way. The label
        /// has all the room the other parts leave. A row too narrow for
        /// the label on one line and that child at the width it asks takes
        /// what it lacks off the child first, down to its least, and the
        /// label wraps in what is left. A row with no bound hands both
        /// what they ask.</summary>
        internal static (double Lead, double Fill) EndsWidths(double width, double leadWanted, double fixedWidth,
            double fillWanted, double fillLeast)
        {
            if (double.IsInfinity(width) || double.IsNaN(width)) return (leadWanted, fillWanted);
            double room = Math.Max(0, width - fixedWidth);
            double fill = leadWanted + fillWanted <= room
                ? fillWanted
                : Math.Max(Math.Min(fillLeast, fillWanted), room - leadWanted);
            fill = Math.Min(fill, room);
            return (room - fill, fill);
        }

        public static double GetReach(DependencyObject element) => (double)element.GetValue(ReachProperty);

        public static void SetReach(DependencyObject element, double value) => element.SetValue(ReachProperty, value);

        /// <summary>The room a row of this width lays its parts out in: the
        /// width, or the reach when the row is wider than that, or what its
        /// parts need when that is more than the reach. Never more than the
        /// width.</summary>
        internal static double RoomFor(double width, double reach, double needed)
        {
            if (double.IsInfinity(width) || double.IsNaN(width)) return width;
            if (double.IsNaN(reach) || double.IsInfinity(reach) || reach <= 0 || width <= reach) return width;
            return Math.Min(width, Math.Max(reach, needed));
        }

        /// <summary>Whether the slider takes all the room left in the row.</summary>
        public bool Grow
        {
            get => (bool)GetValue(GrowProperty);
            set => SetValue(GrowProperty, value);
        }

        /// <summary>The least width of the row's value, what follows the
        /// child that gives way. Zero keeps the value against that child.</summary>
        public double ValueWidth
        {
            get => (double)GetValue(ValueWidthProperty);
            set => SetValue(ValueWidthProperty, value);
        }

        public static bool GetFills(UIElement element) => (bool)element.GetValue(FillsProperty);

        public static void SetFills(UIElement element, bool value) => element.SetValue(FillsProperty, value);

        private static bool IsTrailing(UIElement child) => DockPanel.GetDock(child) == Dock.Right;

        private static bool IsFreeSlider(UIElement child)
            => child is Slider slider && double.IsNaN(slider.Width);

        /// <summary>The width the child that gives way takes: all the room
        /// when it grows, and its wanted width or the room, whichever is
        /// less, when it does not. A row with no bound hands it what it
        /// wants.</summary>
        internal static double FlexWidth(double wanted, double room, bool grow)
        {
            if (double.IsInfinity(room)) return wanted;
            room = Math.Max(0, room);
            return grow ? room : Math.Min(wanted, room);
        }

        /// <summary>The room left empty after the value, which follows the
        /// child that gives way: what the value lacks of the row's value
        /// width. A row with nothing after that child leaves none, so a
        /// slider with no number runs to the reset.</summary>
        internal static double ValuePad(double valueWidth, double value)
            => value > 0 && valueWidth > value ? valueWidth - value : 0;

        /// <summary>What the child asks for: its MaxWidth with its margin,
        /// or what it measures at when it has none.</summary>
        private static double Wanted(FrameworkElement flex, double height)
        {
            double margin = flex.Margin.Left + flex.Margin.Right;
            if (!double.IsInfinity(flex.MaxWidth)) return flex.MaxWidth + margin;
            flex.Measure(new Size(double.PositiveInfinity, height));
            return flex.DesiredSize.Width;
        }

        /// <summary>Whether the row's last measure put its marked children
        /// on a second line.</summary>
        private bool _folded;

        /// <summary>The label, when the row's last measure gave it a line to
        /// itself over the controls. Null when it stands beside them.</summary>
        private UIElement _over;

        /// <summary>What the parts of the line being measured need at the
        /// least to stand on it, from the last measure.</summary>
        private double _oneLine;

        // Where the last measure put the lines of a row that has more than
        // one: the controls' line, and the line of what went down.
        private double _lineTop, _lineHeight, _secondTop, _secondHeight;

        /// <summary>Whether a child shows on the line being laid out: the
        /// row's one line, or the one with its controls.</summary>
        private bool Stands(UIElement child)
            => child != null && child.Visibility != Visibility.Collapsed && child != _over && !(_folded && GoesDown(child));

        /// <summary>Whether a child stands on the second line of a row that
        /// folds.</summary>
        private static bool GoesDown(UIElement child)
            => child != null && child.Visibility != Visibility.Collapsed && GetFolds(child) && !IsTrailing(child);

        /// <summary>Whether any child of the row is marked to fold, one that
        /// does not show now among them.</summary>
        private bool CanFold()
        {
            foreach (UIElement child in InternalChildren)
                if (child != null && GetFolds(child)) return true;
            return false;
        }

        /// <summary>Whether the line's controls stand at its end: the row
        /// says so, or the child that gave way has gone to the second line
        /// and its label has the room.</summary>
        private bool AtEnd => GetEnds(this) || (_folded && FindFlex() == null);

        /// <summary>The child that gives way: one marked to fill, else the
        /// first slider with no width of its own. One that stays when the
        /// row folds comes before one that goes down. A child docked right
        /// never is.</summary>
        private UIElement FindFlex()
        {
            UIElement slider = null, folds = null;
            foreach (UIElement child in InternalChildren)
            {
                if (!Stands(child) || IsTrailing(child)) continue;
                if (GetFills(child))
                {
                    if (!GetFolds(child)) return child;
                    folds ??= child;
                }
                else if (slider == null && IsFreeSlider(child)) slider = child;
            }
            return folds ?? slider;
        }

        /// <summary>The least the child that gives way takes on a row that
        /// can fold. Words that go down keep <see cref="FoldRoom"/>. A
        /// picker that stays is asked for less than it wants, and answers
        /// with what it needs: one with a tag leaves the tag out, and its
        /// other words are never cut.</summary>
        private static double FoldLeast(FrameworkElement flex, double wanted, double height)
        {
            double margin = flex.Margin.Left + flex.Margin.Right, least = FoldRoom + margin;
            if (!GetFolds(flex))
            {
                flex.Measure(new Size(Math.Max(0, wanted - 1), height));
                least = flex.DesiredSize.Width;
            }
            return Math.Max(flex.MinWidth + margin, Math.Min(least, wanted));
        }

        /// <summary>The width a child that does not give way takes: its
        /// column when it is a label with one, and what it asks for.</summary>
        private static double WidthOf(UIElement child)
        {
            double column = GetColumn(child);
            return double.IsNaN(column) ? child.DesiredSize.Width : column;
        }

        /// <summary>Whether the child that gives way takes all the room. A
        /// child that fills does when it has no MaxWidth to stop at, and
        /// stops at its MaxWidth in a row that grows too: a picker 260
        /// wide stays 260 in a wide row and narrows in a narrow one. A
        /// slider does when the row grows it.</summary>
        private bool TakesAll(UIElement flex)
            => GetFills(flex) ? double.IsInfinity(((FrameworkElement)flex).MaxWidth) : Grow;

        /// <summary>What the child that gives way asked for at the last
        /// measure, kept for the arrange that follows it.</summary>
        private double _wanted;

        /// <summary>What the row's parts need at the least, from the last
        /// measure: every other part, and the child that gives way at its
        /// own least when it takes all the room and at what it asks for
        /// when it does not.</summary>
        private double _needed;

        private double LeastOf(UIElement flex, double height)
        {
            if (flex is not FrameworkElement element) return 0;
            if (CanFold()) return FoldLeast(element, _wanted, height);
            return TakesAll(flex) ? element.MinWidth + element.Margin.Left + element.Margin.Right : _wanted;
        }

        // What the last measure of a row whose controls stand at its end
        // came to, kept for the arrange that follows it.
        private double _leadWanted, _endsFixed, _fillWanted, _fillLeast;

        /// <summary>The parts of a row whose controls stand at its end: the
        /// label, the child that gives way, and whether it has a control
        /// and a trailing part, between which the gap falls.</summary>
        private (UIElement Lead, UIElement Fill, bool Control, bool Trailing) EndsParts()
        {
            UIElement lead = null, fill = null;
            bool control = false, trailing = false;
            foreach (UIElement child in InternalChildren)
            {
                if (!Stands(child)) continue;
                if (IsTrailing(child)) trailing = true;
                else if (lead == null && _over == null) lead = child;
                else
                {
                    control = true;
                    if (GetFills(child) && (fill == null || (GetFolds(fill) && !GetFolds(child)))) fill = child;
                }
            }
            return (lead, fill, control, trailing);
        }

        private Size MeasureEnds(Size availableSize)
        {
            var (lead, fill, control, trailing) = EndsParts();
            var all = new Size(double.PositiveInfinity, availableSize.Height);
            double fixedWidth = control && trailing ? EndGap : 0, height = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child == lead || child == fill || child == _over || (_folded && GoesDown(child))) continue;
                child.Measure(all);
                if (child.Visibility == Visibility.Collapsed) continue;
                fixedWidth += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }

            double leadWanted = 0;
            if (lead != null)
            {
                lead.Measure(all);
                leadWanted = lead.DesiredSize.Width;
            }
            double leadLeast = Math.Min(leadWanted, FoldRoom + MarginAcross(lead));
            double fillWanted = 0, fillLeast = 0;
            bool tagOut = false;
            if (fill is FrameworkElement part)
            {
                // What it asks for: its MaxWidth when it has one, a field
                // that should be that wide, and else what its content
                // takes, a picker as wide as its longest choice or a line
                // of text on one line.
                double margin = part.Margin.Left + part.Margin.Right;
                if (double.IsInfinity(part.MaxWidth))
                {
                    part.Measure(all);
                    fillWanted = part.DesiredSize.Width;
                }
                else
                    fillWanted = part.MaxWidth + margin;
                fillLeast = CanFold()
                    ? FoldLeast(part, fillWanted, availableSize.Height)
                    : Math.Max(part.MinWidth + margin, Math.Min(FillLeast, fillWanted));
                if (CanFold() && !GetFolds(part))
                {
                    // A picker that stays is whole or without its tag, and
                    // nothing between: whole while the label keeps its room,
                    // wrapped or not.
                    tagOut = availableSize.Width - fixedWidth - fillWanted < leadLeast - WidthSlack;
                    if (tagOut) fillWanted = fillLeast;
                    fillLeast = fillWanted;
                }
            }
            _oneLine = leadLeast + fixedWidth + fillLeast;
            _leadWanted = leadWanted;
            _endsFixed = fixedWidth;
            _fillWanted = fillWanted;
            _fillLeast = fillLeast;

            double room = EndsRoom(availableSize.Width);
            var (leadWidth, fillWidth) = EndsWidths(room, leadWanted, fixedWidth, fillWanted, fillLeast);
            // A part that gets the width it asked for keeps the measure it
            // had with no bound, as FlexLinePanel's parts do. Measured again
            // at that width, which layout rounding may have taken part of a
            // pixel off, a status wrapped its last word ("found.") and a
            // label its last ("Falcon") with the row's room to spare (seen
            // in the 6.0.0 screenshots).
            if (fill is FrameworkElement shared)
            {
                bool keepsItsWidth = !tagOut && double.IsInfinity(shared.MaxWidth) && fillWidth >= fillWanted - WidthSlack;
                if (!keepsItsWidth) fill.Measure(new Size(fillWidth, availableSize.Height));
                else if (CanFold()) fill.Measure(all);
                height = Math.Max(height, fill.DesiredSize.Height);
            }
            if (lead != null)
            {
                if (leadWidth < leadWanted - WidthSlack) lead.Measure(new Size(leadWidth, availableSize.Height));
                height = Math.Max(height, lead.DesiredSize.Height);
            }
            double width = double.IsInfinity(availableSize.Width) ? leadWanted + fixedWidth + fillWanted : availableSize.Width;
            return new Size(width, height);
        }

        /// <summary>The room a row whose controls stand at its end lays its
        /// parts out in: its reach, or what its parts ask for on one line
        /// when that is more, never more than its width.</summary>
        private double EndsRoom(double width)
            => RoomFor(width, GetReach(this), _leadWanted + _endsFixed + _fillWanted);

        private Size ArrangeEnds(Size finalSize, double top)
        {
            var (lead, fill, control, trailing) = EndsParts();
            double room = EndsRoom(finalSize.Width);
            double fillWidth = EndsWidths(room, _leadWanted, _endsFixed, _fillWanted, _fillLeast).Fill;

            // The trailing parts from the end of the row's room, the first
            // outermost.
            double right = room;
            foreach (UIElement child in InternalChildren)
            {
                if (!Stands(child) || !IsTrailing(child)) continue;
                double w = child.DesiredSize.Width;
                right -= w;
                child.Arrange(new Rect(Math.Max(0, right), top, w, finalSize.Height));
            }
            if (control && trailing) right -= EndGap;

            // The controls end there: what stands aside first, then the
            // rest, each in the order written.
            double Width(UIElement child) => child == fill ? fillWidth : child.DesiredSize.Width;
            bool Controls(UIElement child) => child != lead && Stands(child) && !IsTrailing(child);
            double total = 0;
            foreach (UIElement child in InternalChildren)
                if (Controls(child)) total += Width(child);
            double x = Math.Max(0, right - total);
            lead?.Arrange(new Rect(0, top, x, finalSize.Height));
            foreach (bool aside in new[] { true, false })
            {
                foreach (UIElement child in InternalChildren)
                {
                    if (!Controls(child) || GetAside(child) != aside) continue;
                    double w = Width(child);
                    child.Arrange(new Rect(x, top, w, finalSize.Height));
                    x += w;
                }
            }
            return finalSize;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _folded = false;
            _over = null;
            Size line = MeasureLine(availableSize);
            if (Fits(availableSize.Width) || !CanFold()) return line;

            foreach (UIElement child in InternalChildren) _folded |= GoesDown(child);
            if (_folded) line = MeasureLine(availableSize);
            UIElement label = AtEnd ? EndsParts().Lead : null;
            if (label != null && !Fits(availableSize.Width))
            {
                _over = label;
                line = MeasureLine(availableSize);
                label.Measure(availableSize);
            }
            if (!_folded && _over == null) return line;

            _lineHeight = Math.Max(MinHeight, line.Height);
            _lineTop = _over == null ? 0 : Math.Max(MinHeight, _over.DesiredSize.Height);
            _secondTop = _secondHeight = 0;
            if (_folded)
            {
                var (parts, fill, others, lift) = SecondLine(new Size(double.PositiveInfinity, availableSize.Height));
                fill?.Measure(new Size(Math.Max(0, SecondEnd(availableSize.Width, parts) - others), availableSize.Height));
                // A line of words brings its own margins, and one with none is
                // a control, as tall as a row's line.
                double tall = lift > 0 ? 0 : MinHeight;
                foreach (UIElement part in parts) tall = Math.Max(tall, part.DesiredSize.Height);
                _secondHeight = tall;
                // Words are the label's and stand under it, also where it has
                // a line to itself. What belongs to a picker stays under that.
                // The margin over the words kept them off the row's edge, and
                // they move up into it by the room the label leaves under
                // itself, so one of three lines keeps its gap to them as one
                // of a single line does.
                bool underLabel = _over != null && fill != null && FindFlex() == null;
                double over = underLabel ? _lineTop : _lineHeight;
                if (label != null) lift = Math.Min(lift, Math.Floor(Math.Max(0, over - label.DesiredSize.Height) / 2));
                _secondTop = (underLabel ? 0 : _lineTop) + over - lift;
                if (underLabel) _lineTop = _secondTop + tall;
            }
            return new Size(availableSize.Width, Math.Max(_lineTop + _lineHeight, _secondTop + _secondHeight));
        }

        /// <summary>Whether the line just measured has room for what its
        /// parts need at the least.</summary>
        private bool Fits(double width) => _oneLine <= width + WidthSlack;

        /// <summary>The parts of a folded row's second line, what stands
        /// aside first, the one that fills, what the others take together,
        /// and the least margin over them.</summary>
        private (List<UIElement> Parts, UIElement Fill, double Others, double Lift) SecondLine(Size? measure = null)
        {
            var parts = new List<UIElement>();
            foreach (bool aside in new[] { true, false })
                foreach (UIElement child in InternalChildren)
                    if (GoesDown(child) && GetAside(child) == aside) parts.Add(child);
            UIElement fill = parts.Find(GetFills);
            double others = 0, lift = double.PositiveInfinity;
            foreach (UIElement part in parts)
            {
                lift = Math.Min(lift, part is FrameworkElement element ? element.Margin.Top : 0);
                if (part == fill) continue;
                if (measure is Size size) part.Measure(size);
                others += part.DesiredSize.Width;
            }
            return (parts, fill, others, lift);
        }

        /// <summary>Where a folded row's second line ends: where the
        /// controls do on a row that has them at its end, so a status under
        /// a picker ends with it, and else at the end of the row's room.
        /// What the last part keeps from the control after it on one line
        /// has nothing after it here.</summary>
        private double SecondEnd(double width, List<UIElement> parts)
        {
            double end = AtEnd ? EndsRoom(width) : RoomFor(width, GetReach(this), _needed);
            if (!GetEnds(this)) return end;
            var (_, _, control, trailing) = EndsParts();
            foreach (UIElement child in InternalChildren)
                if (Stands(child) && IsTrailing(child)) end -= child.DesiredSize.Width;
            double tail = parts[^1] is FrameworkElement last ? last.Margin.Right : 0;
            return tail + (control && trailing ? end - EndGap : end);
        }

        /// <summary>Lays out a folded row's second line: with a part that
        /// fills, from the row's start to the line's end. With none, from
        /// where the control over it starts, or further left when it needs
        /// more room than that leaves.</summary>
        private void ArrangeSecond(Size finalSize)
        {
            var (parts, fill, others, _) = SecondLine();
            double end = SecondEnd(finalSize.Width, parts), x = 0;
            if (fill == null)
            {
                UIElement over = null;
                foreach (UIElement child in InternalChildren)
                {
                    if (parts.Contains(child)) break;
                    if (Stands(child) && !IsTrailing(child)) over = child;
                }
                // The gap the first part keeps from the control before it
                // has nothing before it here.
                double gap = parts[0] is FrameworkElement first ? first.Margin.Left : 0;
                double under = over == null ? 0 : LayoutInformation.GetLayoutSlot((FrameworkElement)over).X;
                x = Math.Max(-gap, Math.Min(under - gap, end - others));
            }
            foreach (UIElement part in parts)
            {
                double w = part == fill ? Math.Max(0, end - others) : part.DesiredSize.Width;
                part.Arrange(new Rect(x, _secondTop, w, _secondHeight));
                x += w;
            }
        }

        private static double MarginAcross(UIElement child)
            => child is FrameworkElement element ? element.Margin.Left + element.Margin.Right : 0;

        private Size MeasureLine(Size availableSize)
        {
            if (AtEnd) return MeasureEnds(availableSize);
            UIElement flex = FindFlex();
            double fixedWidth = 0, height = 0, value = 0;
            bool afterFlex = false;
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child == _over || (_folded && GoesDown(child))) continue;
                if (child == flex)
                {
                    afterFlex = true;
                    continue;
                }
                double column = GetColumn(child);
                child.Measure(new Size(double.IsNaN(column) ? double.PositiveInfinity : column, availableSize.Height));
                if (child.Visibility == Visibility.Collapsed) continue;
                fixedWidth += WidthOf(child);
                if (afterFlex && !IsTrailing(child)) value += WidthOf(child);
                height = Math.Max(height, child.DesiredSize.Height);
            }
            double flexWidth = 0;
            _needed = fixedWidth;
            if (flex != null)
            {
                fixedWidth += ValuePad(ValueWidth, value);
                _wanted = Wanted((FrameworkElement)flex, availableSize.Height);
                _needed = fixedWidth + LeastOf(flex, availableSize.Height);
                double room = RoomFor(availableSize.Width, GetReach(this), _needed);
                flexWidth = FlexWidth(_wanted, room - fixedWidth, TakesAll(flex));
                flex.Measure(new Size(flexWidth, availableSize.Height));
                height = Math.Max(height, flex.DesiredSize.Height);
            }
            _oneLine = _needed;
            double width = fixedWidth + flexWidth;
            if (!double.IsInfinity(availableSize.Width)) width = Math.Min(width, availableSize.Width);
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!_folded && _over == null) return ArrangeLine(finalSize, 0);
            _over?.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(MinHeight, _over.DesiredSize.Height)));
            ArrangeLine(new Size(finalSize.Width, _lineHeight), _lineTop);
            if (_folded) ArrangeSecond(finalSize);
            return finalSize;
        }

        private Size ArrangeLine(Size finalSize, double top)
        {
            if (AtEnd) return ArrangeEnds(finalSize, top);
            UIElement flex = FindFlex();
            // The parts stand within the row's reach: the reset is at its
            // end, beside the value, not at the far end of a wide card.
            double right = RoomFor(finalSize.Width, GetReach(this), _needed);
            double leading = 0, value = 0;
            bool afterFlex = false;
            foreach (UIElement child in InternalChildren)
            {
                if (!Stands(child)) continue;
                if (child == flex)
                {
                    afterFlex = true;
                }
                else if (IsTrailing(child))
                {
                    double w = child.DesiredSize.Width;
                    right -= w;
                    child.Arrange(new Rect(Math.Max(0, right), top, w, finalSize.Height));
                }
                else
                {
                    leading += WidthOf(child);
                    if (afterFlex) value += WidthOf(child);
                }
            }
            double pad = flex != null ? ValuePad(ValueWidth, value) : 0;
            double flexWidth = flex != null ? FlexWidth(_wanted, right - leading - pad, TakesAll(flex)) : 0;

            double left = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (!Stands(child) || IsTrailing(child)) continue;
                double w = child == flex ? flexWidth : WidthOf(child);
                child.Arrange(new Rect(left, top, w, finalSize.Height));
                left += w;
            }
            return finalSize;
        }
    }
}
