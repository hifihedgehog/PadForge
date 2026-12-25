using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using PadForge.Engine.Menus;

namespace PadForge.Views
{
    /// <summary>
    /// On-screen radial / touch menu (#9 B-17). A click-through,
    /// never-activated HUD window (ShiftLayerFlyout's exact ex-style set:
    /// WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT plus the
    /// WM_MOUSEACTIVATE refusal) that renders the engaged menu's cells and
    /// highlights the hovered one, on the monitor of the window in front, as
    /// the flyouts show (<see cref="FlyoutPlacement"/>). Owned by
    /// InputService, which pulls InputManager.ActiveMenuOverlay on the ~30 Hz
    /// UI timer and calls <see cref="UpdateFromSnapshot"/>. Menu or
    /// appearance changes rebuild the visuals. Other ticks update the hover
    /// style.
    /// </summary>
    public partial class MenuOverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        // Base sizes at 100% scale, in DIPs.
        private const double RingOuterRadius = 170;
        private const double RingInnerRadius = 62;
        private const double GridCellWidth = 112;
        private const double GridCellHeight = 76;
        private const double GridCellGap = 6;

        /// <summary>Rendering sanity cap. Steam's own configurator tops
        /// out at 20 radial buttons / 16 grid cells; a hand-hacked config
        /// past that still hovers and commits (the math is unbounded) but
        /// the window refuses to build an unbounded visual.</summary>
        private const int MaxRenderCells = 64;

        /// <summary>Names what a cell of a slot's menu does, for a cell with
        /// no label.</summary>
        internal Func<int, MenuItemDefinition, string> CellName { get; init; }

        private MenuDefinitionEntry _menu;
        /// <summary>The slot whose menu shows.</summary>
        private int _slot;
        private string _geometrySig;
        /// <summary>The work area of the monitor that held the window in
        /// front when the overlay came up. It stays while the menu is
        /// up.</summary>
        private FlyoutPlacement.WorkArea? _area;
        private (Wpf.Ui.Appearance.ApplicationTheme Theme, Brush Accent, Color? Color, double Opacity) _appearance;
        private int _hovered = int.MinValue;
        private readonly Dictionary<int, Shape> _cellShapes = new();
        private readonly Dictionary<int, TextBlock> _cellLabels = new();
        /// <summary>Emoji icons (#471). Drawn as text in the label brush, so
        /// they restyle on hover with the labels.</summary>
        private readonly Dictionary<int, TextBlock> _cellGlyphs = new();

        // Theme brushes, refreshed on rebuild.
        private Brush _cellFill, _cellStroke, _hoverFill, _labelBrush, _hoverLabelBrush, _emptyFill;

        public MenuOverlayWindow()
        {
            InitializeComponent();
            // A menu is drawn where its designer placed each cell and wedge,
            // so it does not mirror in a right-to-left language (#505).
            PadForge.Common.UiLanguage.KeepLeftToRight(this);
            Loaded += OnLoaded;
            // Through a change of scale, at its Screen Position on the monitor
            // it came up on.
            FlyoutPlacement.KeepPlace(this, (width, height, _) => _area is { } area && _menu is { } menu
                ? FlyoutPlacement.AtInPixels(area, width, height, menu.PosXPercent, menu.PosYPercent) : null);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE,
                exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE) { handled = true; return (IntPtr)MA_NOACTIVATE; }
            return IntPtr.Zero;
        }

        /// <summary>Renders the snapshot: null hides the overlay, a new /
        /// reshaped menu or changed appearance rebuilds the visuals. Other
        /// same-menu ticks update the hover style.</summary>
        public void UpdateFromSnapshot(Common.Input.InputManager.MenuOverlayState snap)
        {
            if (snap?.Menu == null)
            {
                if (Visibility == Visibility.Visible) Hide();
                _menu = null;
                _geometrySig = null;
                return;
            }

            var menu = snap.Menu;
            _slot = snap.Slot;
            // The monitor of the window in front, the game's (#600 item 42),
            // read once as the overlay comes up, before it shows.
            if (Visibility != Visibility.Visible) _area = FlyoutPlacement.Front();
            var accent = Application.Current?.TryFindResource("SystemAccentColorPrimaryBrush") as Brush;
            var appearance = (Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme(),
                accent, (accent as SolidColorBrush)?.Color, accent?.Opacity ?? 1);
            bool appearanceChanged = appearance != _appearance;
            // The sig exists to detect IN-PLACE menu mutation (config edits
            // while displayed). Rebuilding the StringBuilder+string per
            // 30 Hz tick was steady churn during gameplay menus; a 250 ms
            // recheck keeps mutation detection while cutting it 8x. A menu
            // REFERENCE change still rebuilds immediately.
            long sigNow = Environment.TickCount64;
            string sig;
            if (!ReferenceEquals(menu, _menu) || appearanceChanged || sigNow - _sigCheckedTick >= 250)
            {
                sig = GeometrySig(menu);
                _sigCheckedTick = sigNow;
            }
            else
            {
                sig = _geometrySig;
            }
            if (!ReferenceEquals(menu, _menu) || sig != _geometrySig || appearanceChanged)
            {
                _menu = menu;
                _geometrySig = sig;
                _appearance = appearance;
                _hovered = int.MinValue;
                RefreshThemeBrushes();
                if (menu.Kind == MenuKind.Radial) BuildRadial(menu);
                else BuildGrid(menu);
                Opacity = Math.Clamp(menu.OpacityPercent, 5, 100) / 100.0;
                PositionOnWorkArea(menu);
            }

            if (Visibility != Visibility.Visible)
            {
                Show();
                PositionOnWorkArea(menu);
            }

            SetHovered(snap.HoveredIndex);
        }

        private long _sigCheckedTick;

        private string GeometrySig(MenuDefinitionEntry m)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append((int)m.Kind).Append('|').Append(m.CellCount).Append('|')
              .Append(m.HasCenter).Append('|').Append(m.ShowLabels).Append('|')
              .Append(m.ScalePercent).Append('|').Append(m.PosXPercent).Append('|')
              .Append(m.PosYPercent).Append('|').Append(m.OpacityPercent).Append('|')
              .Append(m.Name);
            if (m.Items != null)
            {
                for (int i = 0; i < m.Items.Count; i++)
                {
                    var it = m.Items[i];
                    if (it != null)
                        sb.Append('|').Append(it.Index).Append('=').Append(TextOf(it))
                          .Append('~').Append(it.Icon)
                          .Append('~').Append(it.IconScalePercent);
                }
            }
            return sb.ToString();
        }

        private void RefreshThemeBrushes()
        {
            bool isDark = PadForge.Common.EmberTheme.DarkGround;

            // Hover uses the app accent when resolvable, ember orange
            // otherwise (EmberTheme pins the accent, so this resolves in
            // practice; the fallback keeps the overlay correct standalone).
            var accent = Application.Current?.TryFindResource("SystemAccentColorPrimaryBrush") as Brush
                ?? new SolidColorBrush(Color.FromRgb(0xF2, 0x5C, 0x1F));

            if (isDark)
            {
                _cellFill = WithOpacity(Color.FromRgb(0x2D, 0x2E, 0x2E), 0.92);
                _emptyFill = WithOpacity(Color.FromRgb(0x2D, 0x2E, 0x2E), 0.45);
                _cellStroke = new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x16));
                _labelBrush = Brushes.White;
            }
            else
            {
                _cellFill = WithOpacity(Color.FromRgb(0xEF, 0xEF, 0xEF), 0.94);
                _emptyFill = WithOpacity(Color.FromRgb(0xEF, 0xEF, 0xEF), 0.5);
                _cellStroke = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0));
                _labelBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
            }
            _hoverFill = accent;
            _hoverLabelBrush = Brushes.White;
        }

        private static Brush WithOpacity(Color c, double opacity)
        {
            var b = new SolidColorBrush(c) { Opacity = opacity };
            b.Freeze();
            return b;
        }

        // ── Radial ──────────────────────────────────────────────

        private void BuildRadial(MenuDefinitionEntry menu)
        {
            _cellShapes.Clear();
            _cellLabels.Clear();
            _cellGlyphs.Clear();
            MenuCanvas.Children.Clear();

            double scale = Math.Clamp(menu.ScalePercent, 10, 400) / 100.0;
            double outer = RingOuterRadius * scale;
            double inner = RingInnerRadius * scale;
            double size = outer * 2 + 8;
            MenuCanvas.Width = size;
            MenuCanvas.Height = size;
            double cx = size / 2, cy = size / 2;

            var bound = BoundItems(menu);
            int slots = Math.Clamp(menu.CellCount, 0, MaxRenderCells);

            for (int slot = 1; slot <= slots; slot++)
            {
                bool has = bound.TryGetValue(slot, out var item);
                var path = new Path
                {
                    Data = BuildWedgeGeometry(cx, cy, inner, outer, slot, slots),
                    Fill = has ? _cellFill : _emptyFill,
                    Stroke = _cellStroke,
                    StrokeThickness = 1.5,
                };
                MenuCanvas.Children.Add(path);
                _cellShapes[slot] = path;

                if (has)
                {
                    double mid = (slot - 1) * 2.0 * Math.PI / slots; // clockwise from top
                    double lr = (inner + outer) / 2.0;
                    PlaceCellContent(item, menu.ShowLabels, slot,
                        cx + Math.Sin(mid) * lr, cy - Math.Cos(mid) * lr,
                        outer * 0.62, 13 * Math.Max(scale, 0.7), scale);
                }
            }

            // Center cell (Steam's "Radial Menu Center Button",
            // touch_menu_button_0), selected while inside the deadzone.
            if (menu.HasCenter)
            {
                bool has = bound.TryGetValue(0, out var center);
                var dot = new Ellipse
                {
                    Width = inner * 2 - 10,
                    Height = inner * 2 - 10,
                    Fill = has ? _cellFill : _emptyFill,
                    Stroke = _cellStroke,
                    StrokeThickness = 1.5,
                };
                Canvas.SetLeft(dot, cx - (inner - 5));
                Canvas.SetTop(dot, cy - (inner - 5));
                MenuCanvas.Children.Add(dot);
                _cellShapes[0] = dot;

                if (has)
                {
                    PlaceCellContent(center, menu.ShowLabels, 0, cx, cy,
                        inner * 1.6, 13 * Math.Max(scale, 0.7), scale);
                }
            }
            ExpandRadialCanvasForContent();
        }

        private void ExpandRadialCanvasForContent()
        {
            double padding = 0;
            foreach (FrameworkElement child in MenuCanvas.Children)
            {
                if (child is not Image && child is not TextBlock) continue;
                double width = double.IsNaN(child.Width) ? child.DesiredSize.Width : child.Width;
                double height = double.IsNaN(child.Height) ? child.DesiredSize.Height : child.Height;
                double left = Canvas.GetLeft(child);
                double top = Canvas.GetTop(child);
                padding = Math.Max(padding, Math.Max(-left, -top));
                padding = Math.Max(padding,
                    Math.Max(left + width - MenuCanvas.Width, top + height - MenuCanvas.Height));
            }
            if (padding <= 0) return;
            padding = Math.Ceiling(padding);
            // Symmetric padding keeps the ring centered and preserves every cell's geometry.
            foreach (FrameworkElement child in MenuCanvas.Children)
            {
                double left = Canvas.GetLeft(child);
                double top = Canvas.GetTop(child);
                Canvas.SetLeft(child, (double.IsNaN(left) ? 0 : left) + padding);
                Canvas.SetTop(child, (double.IsNaN(top) ? 0 : top) + padding);
            }
            MenuCanvas.Width += 2 * padding;
            MenuCanvas.Height += 2 * padding;
        }

        /// <summary>Annular sector for ring slot <paramref name="slot"/>
        /// (1-based) of <paramref name="slots"/>: wedge centered at
        /// (slot-1) * 360/N degrees clockwise from the top, the shipped
        /// radial-zone convention. A single slot renders as the full
        /// donut.</summary>
        private static Geometry BuildWedgeGeometry(double cx, double cy,
            double inner, double outer, int slot, int slots)
        {
            if (slots <= 1)
            {
                var full = new GeometryGroup { FillRule = FillRule.EvenOdd };
                full.Children.Add(new EllipseGeometry(new Point(cx, cy), outer, outer));
                full.Children.Add(new EllipseGeometry(new Point(cx, cy), inner, inner));
                return full;
            }

            double span = 2.0 * Math.PI / slots;
            double a0 = (slot - 1) * span - span / 2.0;
            double a1 = a0 + span;
            const double gap = 0.012; // radians of visual separation
            a0 += gap;
            a1 -= gap;

            Point P(double a, double r) => new(cx + Math.Sin(a) * r, cy - Math.Cos(a) * r);

            var fig = new PathFigure { StartPoint = P(a0, outer), IsClosed = true };
            fig.Segments.Add(new ArcSegment(P(a1, outer), new Size(outer, outer), 0,
                isLargeArc: span > Math.PI, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(P(a1, inner), true));
            fig.Segments.Add(new ArcSegment(P(a0, inner), new Size(inner, inner), 0,
                isLargeArc: span > Math.PI, SweepDirection.Counterclockwise, true));

            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            return geo;
        }

        // ── Grid ────────────────────────────────────────────────

        private void BuildGrid(MenuDefinitionEntry menu)
        {
            _cellShapes.Clear();
            _cellLabels.Clear();
            _cellGlyphs.Clear();
            MenuCanvas.Children.Clear();

            double scale = Math.Clamp(menu.ScalePercent, 10, 400) / 100.0;
            double cw = GridCellWidth * scale;
            double ch = GridCellHeight * scale;
            double gap = GridCellGap * scale;
            double fontSize = 13 * Math.Max(scale, 0.7);

            int cellCount = Math.Clamp(menu.CellCount, 0, MaxRenderCells);
            // A hotbar is one row, Steam's own bar (0x1388c1610 lays its
            // cells side by side across the full width).
            var (cols, rows) = menu.Kind == MenuKind.Hotbar
                ? (cellCount, cellCount > 0 ? 1 : 0)
                : MenuSelectionMath.GridShape(cellCount);
            if (cols <= 0) { MenuCanvas.Width = 0; MenuCanvas.Height = 0; return; }
            var bound = BoundItems(menu);
            foreach (var pair in bound)
            {
                if (pair.Key < 0 || pair.Key >= cellCount) continue;
                var item = pair.Value;
                bool hasIcon = HasDrawnIcon(item);
                if (hasIcon)
                {
                    double iconWidth = 30 * Math.Max(scale, 0.7)
                        * Math.Clamp(item.IconScalePercent, 25, 200) / 100.0;
                    cw = Math.Max(cw, iconWidth + 8 * scale);
                }
                if (menu.ShowLabels && TextOf(item).Length > 0)
                    cw = Math.Max(cw, 36);
            }
            foreach (var pair in bound)
            {
                if (pair.Key < 0 || pair.Key >= cellCount) continue;
                var item = pair.Value;
                bool hasIcon = HasDrawnIcon(item);
                double iconSize = 30 * Math.Max(scale, 0.7)
                    * Math.Clamp(item.IconScalePercent, 25, 200) / 100.0;
                string text = menu.ShowLabels ? TextOf(item) : "";
                bool labelShown = text.Length > 0;
                double halfHeight = hasIcon ? iconSize / 2 : 0;
                if (labelShown)
                {
                    var label = MakeLabel(text, cw - 12, fontSize);
                    label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    halfHeight = hasIcon
                        ? Math.Max(iconSize * 0.95, iconSize * 0.55 + label.DesiredSize.Height / 2)
                        : label.DesiredSize.Height / 2;
                }
                ch = Math.Max(ch, 2 * halfHeight + 8 * scale);
            }
            MenuCanvas.Width = cols * cw + (cols - 1) * gap;
            MenuCanvas.Height = rows * ch + (rows - 1) * gap;

            for (int idx = 0; idx < cellCount; idx++)
            {
                int col = idx % cols, row = idx / cols;
                bool has = bound.TryGetValue(idx, out var item);
                var rect = new Rectangle
                {
                    Width = cw,
                    Height = ch,
                    RadiusX = 8,
                    RadiusY = 8,
                    Fill = has ? _cellFill : _emptyFill,
                    Stroke = _cellStroke,
                    StrokeThickness = 1.5,
                };
                Canvas.SetLeft(rect, col * (cw + gap));
                Canvas.SetTop(rect, row * (ch + gap));
                MenuCanvas.Children.Add(rect);
                _cellShapes[idx] = rect;

                if (has)
                {
                    PlaceCellContent(item, menu.ShowLabels, idx,
                        col * (cw + gap) + cw / 2, row * (ch + gap) + ch / 2,
                        cw - 12, 13 * Math.Max(scale, 0.7), scale);
                }
            }
        }

        // ── Shared bits ─────────────────────────────────────────

        /// <summary>True when the cell draws an icon: an emoji (#471), or an
        /// image reference that resolves on this machine.</summary>
        private static bool HasDrawnIcon(MenuItemDefinition item)
            => !string.IsNullOrEmpty(item.Icon)
               && (Common.MenuIconResolver.IsGlyph(item.Icon)
                   || Common.MenuIconResolver.Resolve(item.Icon) != null);

        /// <summary>The text a cell draws: its label, or what it does when it
        /// has none. A cell with an icon and no label keeps to its
        /// icon.</summary>
        private string TextOf(MenuItemDefinition item)
        {
            if (!string.IsNullOrEmpty(item.Label)) return item.Label;
            return HasDrawnIcon(item) ? "" : CellName?.Invoke(_slot, item) ?? "";
        }

        private static Dictionary<int, MenuItemDefinition> BoundItems(MenuDefinitionEntry menu)
        {
            var map = new Dictionary<int, MenuItemDefinition>();
            if (menu.Items == null) return map;
            for (int i = 0; i < menu.Items.Count; i++)
            {
                var it = menu.Items[i];
                if (it != null) map[it.Index] = it;
            }
            return map;
        }

        /// <summary>Renders one bound cell's content centered on (cx, cy):
        /// the Steam icon glyph when the item carries a name the local
        /// Steam install resolves (translator v21, never shipped, read at
        /// display time), the text per ShowLabels (<see cref="TextOf"/>), both
        /// stacked when both exist. An icon that fails to resolve (no Steam,
        /// file absent, bad name) degrades to exactly the pre-icon rendering:
        /// the text alone. Icons never restyle on hover, so only labels
        /// register in <see cref="_cellLabels"/>.</summary>
        private void PlaceCellContent(MenuItemDefinition item, bool showLabels, int index,
            double cx, double cy, double maxLabelWidth, double fontSize, double scale)
        {
            // An emoji (#471) is text: it takes the icon box and the label
            // brush, and never goes through the image resolver.
            bool glyph = Common.MenuIconResolver.IsGlyph(item.Icon);
            ImageSource iconSrc = glyph || string.IsNullOrEmpty(item.Icon)
                ? null : Common.MenuIconResolver.Resolve(item.Icon);
            bool hasIcon = glyph || iconSrc != null;
            string labelText = showLabels ? TextOf(item) : "";
            bool labelShown = labelText.Length > 0;
            // Per-cell size (#413): the menu's shared icon box times the
            // cell's own percent. 100 is the identity, so every menu authored
            // before the field renders exactly as before. The label offsets
            // below key on iconSize, so they follow the cell.
            double iconSize = 30 * Math.Max(scale, 0.7)
                * Math.Clamp(item.IconScalePercent, 25, 200) / 100.0;

            double iconCy = labelShown ? cy - iconSize * 0.45 : cy;
            if (glyph)
            {
                // Font size 0.8 of the box: an emoji's ink sits inside its em
                // square with the ascent and descent around it, so this lands
                // its height on the icon box.
                var text = new TextBlock
                {
                    Text = item.Icon,
                    Foreground = _labelBrush,
                    FontSize = iconSize * 0.8,
                    FontFamily = PadForge.Common.TextFaces.Emoji,
                    TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false,
                };
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(text, cx - text.DesiredSize.Width / 2);
                Canvas.SetTop(text, iconCy - text.DesiredSize.Height / 2);
                MenuCanvas.Children.Add(text);
                _cellGlyphs[index] = text;
            }
            else if (iconSrc != null)
            {
                var icon = new Image
                {
                    Source = iconSrc,
                    Width = iconSize,
                    Height = iconSize,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(icon, cx - iconSize / 2);
                Canvas.SetTop(icon, iconCy - iconSize / 2);
                MenuCanvas.Children.Add(icon);
            }

            if (labelShown)
            {
                var label = MakeLabel(labelText, maxLabelWidth, fontSize);
                PlaceLabel(label, cx, hasIcon ? cy + iconSize * 0.55 : cy);
                _cellLabels[index] = label;
            }
        }

        private TextBlock MakeLabel(string text, double maxWidth, double fontSize)
            => PadForge.Common.TextFaces.Body(new TextBlock
            {
                Text = PadForge.Common.TextFaces.Shown(text),
                Foreground = _labelBrush,
                FontSize = fontSize,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(maxWidth, 24),
                MaxHeight = fontSize * 2.9,
                IsHitTestVisible = false,
            });

        private void PlaceLabel(TextBlock label, double cx, double cy)
        {
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, cx - label.DesiredSize.Width / 2);
            Canvas.SetTop(label, cy - label.DesiredSize.Height / 2);
            MenuCanvas.Children.Add(label);
        }

        private void SetHovered(int hovered)
        {
            if (hovered == _hovered) return;

            if (_cellShapes.TryGetValue(_hovered, out var prev))
            {
                bool prevBound = _cellLabels.ContainsKey(_hovered)
                    || (_menu?.Items != null && _menu.Items.Exists(i => i != null && i.Index == _hovered));
                prev.Fill = prevBound ? _cellFill : _emptyFill;
            }
            if (_cellLabels.TryGetValue(_hovered, out var prevLabel))
                prevLabel.Foreground = _labelBrush;
            if (_cellGlyphs.TryGetValue(_hovered, out var prevGlyph))
                prevGlyph.Foreground = _labelBrush;

            _hovered = hovered;

            if (_cellShapes.TryGetValue(hovered, out var cur))
                cur.Fill = _hoverFill;
            if (_cellLabels.TryGetValue(hovered, out var curLabel))
                curLabel.Foreground = _hoverLabelBrush;
            if (_cellGlyphs.TryGetValue(hovered, out var curGlyph))
                curGlyph.Foreground = _hoverLabelBrush;
        }

        /// <summary>Centers the overlay at the menu's configured work-area
        /// position (Steam's touch_menu_position_x/_y percents; 50/50 =
        /// centered) on the monitor the window in front was on when the
        /// overlay came up, in that monitor's pixels, clamped fully on
        /// it.</summary>
        private void PositionOnWorkArea(MenuDefinitionEntry menu)
        {
            UpdateLayout();
            if (_area is { } area)
                FlyoutPlacement.PlaceAt(this, area, MenuCanvas.Width, MenuCanvas.Height, menu.PosXPercent, menu.PosYPercent);
        }
    }
}
