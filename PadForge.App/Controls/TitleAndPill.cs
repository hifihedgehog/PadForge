using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PadForge.Controls
{
    /// <summary>
    /// The head of a card: a title, a line under it, and a pill at the end.
    /// The title has its whole width first. What is left is the pill's, down
    /// to <see cref="LeastPill"/>, and only then the title gives way. So a
    /// long state word is cut before a controller's name, and the number in
    /// the title's last column stays. The line under the title has the
    /// title's room and never pushes the pill.
    /// </summary>
    public sealed class TitleAndPill : Panel
    {
        /// <summary>The pill's flame with an ellipsis beside it.</summary>
        internal const double LeastPill = 62;

        /// <summary>The room between the title and the pill.</summary>
        internal const double Gap = 12;

        private static readonly DependencyPropertyKey IsPillCutKey =
            DependencyProperty.RegisterReadOnly(nameof(IsPillCut), typeof(bool), typeof(TitleAndPill), new PropertyMetadata(false));

        public static readonly DependencyProperty IsPillCutProperty = IsPillCutKey.DependencyProperty;

        /// <summary>The pill has less than it asks for.</summary>
        public bool IsPillCut => (bool)GetValue(IsPillCutProperty);

        private UIElement Pill => InternalChildren[InternalChildren.Count - 1];

        private double LinesHeight => InternalChildren.Cast<UIElement>().SkipLast(1).Sum(line => line.DesiredSize.Height);

        protected override Size MeasureOverride(Size available)
        {
            var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
            Pill.Measure(any);
            InternalChildren[0].Measure(any);
            // One more for the title: on a fraction less than its whole width
            // a name ends in an ellipsis.
            double wanted = Pill.DesiredSize.Width, title = InternalChildren[0].DesiredSize.Width + 1;
            double room = double.IsInfinity(available.Width) ? title + Gap + wanted : available.Width;
            double pill = Math.Min(wanted, Math.Max(LeastPill, room - Gap - title));
            SetValue(IsPillCutKey, pill < wanted);
            Pill.Measure(new Size(pill, available.Height));
            var lines = new Size(Math.Max(0, room - Gap - pill), double.PositiveInfinity);
            foreach (UIElement line in InternalChildren)
                if (!ReferenceEquals(line, Pill)) line.Measure(lines);
            return new Size(room, Math.Max(LinesHeight, Pill.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var pill = Pill.DesiredSize;
            Pill.Arrange(new Rect(Math.Max(0, final.Width - pill.Width), 0, pill.Width, final.Height));
            double top = (final.Height - LinesHeight) / 2, width = Math.Max(0, final.Width - Gap - pill.Width);
            foreach (UIElement line in InternalChildren)
            {
                if (ReferenceEquals(line, Pill)) continue;
                line.Arrange(new Rect(0, top, width, line.DesiredSize.Height));
                top += line.DesiredSize.Height;
            }
            return final;
        }
    }
}
