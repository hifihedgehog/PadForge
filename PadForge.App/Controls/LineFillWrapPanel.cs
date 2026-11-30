using System.Windows;
using System.Windows.Controls;

namespace PadForge.Controls
{
    /// <summary>A WrapPanel that asks for the whole width it is given once its
    /// children run to a second line. The controller page's device pills
    /// (#611): a pill holds its device's whole name, so a few long names take
    /// two lines, and the list then spans the line it stands in. Add Device,
    /// which follows the list, starts under the pills rather than beside their
    /// first line.
    ///
    /// <para>WrapPanel measures every child against the whole width (its
    /// MeasureOverride in the WPF source), so the line breaks are found the
    /// same way here: a child goes to a new line when the one it would join is
    /// full.</para></summary>
    public sealed class LineFillWrapPanel : WrapPanel
    {
        protected override Size MeasureOverride(Size constraint)
        {
            Size size = base.MeasureOverride(constraint);
            if (double.IsInfinity(constraint.Width) || Orientation != Orientation.Horizontal) return size;
            return RunsToSecondLine(constraint.Width) ? new Size(constraint.Width, size.Height) : size;
        }

        /// <summary>Whether the children, measured, need more than one line of
        /// <paramref name="width"/>.</summary>
        internal bool RunsToSecondLine(double width)
        {
            double line = 0;
            bool any = false;
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                double w = child.DesiredSize.Width;
                if (any && line + w > width + 1e-6) return true;
                line += w;
                any = true;
            }
            return false;
        }
    }
}
