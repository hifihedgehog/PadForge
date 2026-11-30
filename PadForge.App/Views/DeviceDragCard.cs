using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PadForge.Controls;
using PadForge.ViewModels;

namespace PadForge.Views
{
    /// <summary>The card under the pointer while devices are dragged from the
    /// Devices page to a controller in the sidebar (#611): the first device's
    /// tile and name, and while the drag carries several, a stack behind it
    /// and the count in ember at its corner. It draws nothing the pointer can
    /// hit, so the drop lands on the controller under it.</summary>
    internal sealed class DeviceDragCard : Adorner
    {
        private readonly FrameworkElement _card;
        private Point _at;

        internal DeviceDragCard(UIElement root, DeviceRowViewModel first, int count) : base(root)
        {
            IsHitTestVisible = false;
            _card = Build(first, count);
            AddVisualChild(_card);
        }

        /// <summary>How many devices the card says it carries.</summary>
        internal int Count { get; private set; }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _card;

        protected override Size MeasureOverride(Size constraint)
        {
            _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // Below and to the right of the pointer, clear of its arrow.
            _card.Arrange(new Rect(new Point(_at.X + 14, _at.Y + 12), _card.DesiredSize));
            return finalSize;
        }

        /// <summary>Puts the card at the pointer, in the root's
        /// coordinates.</summary>
        internal void MoveTo(Point at)
        {
            _at = at;
            InvalidateArrange();
        }

        private FrameworkElement Build(DeviceRowViewModel first, int count)
        {
            Count = count;
            var grid = new Grid();

            // The stack: one card behind for two devices, two for three or
            // more, each 6 further down and to the right.
            for (int behind = System.Math.Min(2, count - 1); behind >= 1; behind--)
            {
                var back = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(6 * behind, 6 * behind, -6 * behind, -6 * behind),
                };
                back.SetResourceReference(Border.BackgroundProperty, behind == 1 ? "SteelRaisedBrush" : "SteelFieldBrush");
                back.SetResourceReference(Border.BorderBrushProperty, "SteelLineBrush");
                grid.Children.Add(back);
            }

            var front = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 8, 14, 8),
                MinWidth = 200,
                MaxWidth = 280,
            };
            front.SetResourceReference(Border.BackgroundProperty, "SteelLiftBrush");
            front.SetResourceReference(Border.BorderBrushProperty, "DashLineBrush");

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var tile = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
            };
            tile.SetResourceReference(Border.BackgroundProperty, "SteelFieldBrush");
            tile.SetResourceReference(Border.BorderBrushProperty, "SteelLineSoftBrush");
            var kind = new KindIcon
            {
                Glyph = first.KindGlyph,
                Shape = first.KindShape,
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            kind.SetResourceReference(KindIcon.ForegroundProperty, "TextFillColorPrimaryBrush");
            tile.Child = kind;
            line.Children.Add(tile);

            var name = new TextBlock
            {
                Text = first.DeviceName,
                Margin = new Thickness(10, 0, 0, 0),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 200,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            line.Children.Add(name);
            front.Child = line;
            grid.Children.Add(front);

            if (count > 1)
            {
                var badge = new Border
                {
                    MinWidth = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(7, 0, 7, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -10, -10, 0),
                };
                badge.SetResourceReference(Border.BackgroundProperty, "EmberBrush");
                var number = new TextBlock
                {
                    Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                number.SetResourceReference(TextBlock.ForegroundProperty, "EmberInkBrush");
                badge.Child = number;
                grid.Children.Add(badge);
            }
            return grid;
        }
    }
}
