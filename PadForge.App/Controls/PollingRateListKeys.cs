using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadForge.Common.Input;

namespace PadForge.Controls
{
    /// <summary>
    /// The arrow keys and the mouse wheel on a closed Polling Rate list
    /// step from entry to entry over the lines between groups. WPF's own
    /// step takes the next entry whose item and container both read
    /// enabled (wpf ComboBox.cs SelectItemHelper), and a list's containers
    /// are made when it first opens, so until then a line counted as an
    /// entry: Down stopped on it, and Custom Rate could not be reached.
    /// An open list steps over a line by itself, as its containers say it
    /// takes no focus.
    /// </summary>
    public static class PollingRateListKeys
    {
        public static readonly DependencyProperty StepsOverLinesProperty = DependencyProperty.RegisterAttached(
            "StepsOverLines", typeof(bool), typeof(PollingRateListKeys), new PropertyMetadata(false, OnStepsOverLines));

        public static bool GetStepsOverLines(DependencyObject box) => (bool)box.GetValue(StepsOverLinesProperty);

        public static void SetStepsOverLines(DependencyObject box, bool value) => box.SetValue(StepsOverLinesProperty, value);

        private static void OnStepsOverLines(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ComboBox box) return;
            box.PreviewKeyDown -= OnKey;
            box.PreviewMouseWheel -= OnWheel;
            if (e.NewValue is not true) return;
            box.PreviewKeyDown += OnKey;
            box.PreviewMouseWheel += OnWheel;
        }

        /// <summary>The keys a closed box steps with (wpf ComboBox.cs
        /// KeyDownHandler): Up and Down, and Left and Right, which a right to
        /// left box swaps. Alt with Up or Down opens the list instead.</summary>
        private static void OnKey(object sender, KeyEventArgs e)
        {
            var box = (ComboBox)sender;
            if (box.IsDropDownOpen || e.Key == Key.System || (HeldModifiers.Now & ModifierKeys.Alt) != 0) return;
            bool rtl = box.FlowDirection == FlowDirection.RightToLeft;
            int direction = e.Key switch
            {
                Key.Down => +1,
                Key.Up => -1,
                Key.Right => rtl ? -1 : +1,
                Key.Left => rtl ? +1 : -1,
                _ => 0,
            };
            if (direction != 0 && Step(box, direction)) e.Handled = true;
        }

        /// <summary>The wheel on a closed box with the focus in it (wpf
        /// ComboBox.cs OnMouseWheel): down steps forward.</summary>
        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var box = (ComboBox)sender;
            if (box.IsDropDownOpen || !box.IsKeyboardFocusWithin) return;
            if (Step(box, e.Delta < 0 ? +1 : -1)) e.Handled = true;
        }

        /// <summary>Steps the box to the next entry that way, or leaves it at
        /// the end as WPF does. False for a list that is not a Polling Rate
        /// list, which WPF steps.</summary>
        private static bool Step(ComboBox box, int direction)
        {
            var entries = box.Items.OfType<PollingRateChoice>().ToList();
            if (entries.Count == 0 || entries.Count != box.Items.Count) return false;
            int to = PollingRateLevels.Step(entries, box.SelectedIndex, direction);
            if (to >= 0) box.SelectedIndex = to;
            return true;
        }
    }
}
