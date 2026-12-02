using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.TouchController;
using PadForge.Common.Themes;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.Services.TouchController;

namespace PadForge.Views
{
    /// <summary>
    /// Arrange (#599): the one place outside play where a pad covers the
    /// whole screen it is played on. A veil over the screen takes every
    /// touch and the mouse, and each control shows its outline and its round
    /// resize handle, drawn by the pad's own renderer (PadRenderer with
    /// Arranging), so the pad looks here as it does in play. The panel holds
    /// Add, Remove, Grid, the pad's name, Auto-fit, Done and Cancel, and its
    /// grip moves it out of the way. What a pointer does is the arrange
    /// session's (<see cref="TouchControllerArrangeSession"/>): the surface
    /// only turns mouse and touch into the screen's pixels.
    ///
    /// <para>It is placed with SetWindowPos in the display's pixels, as
    /// PixelOverlay is, so its pixel layer lies on the display's pixels at
    /// any scale. Unlike the touch windows it takes the focus: the name and
    /// the label are typed into it, which a window that never activates
    /// cannot take.</para>
    /// </summary>
    public partial class TouchControllerArrangeWindow : Window
    {
        /// <summary>Set by the test host: the window lies off every monitor
        /// and shows without taking the focus, so no click on the desktop
        /// reaches it and no key the owner types goes to it. A place a test
        /// sets is no proof, since Windows keeps a window it centers on a
        /// monitor, so the window places itself.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Where a window the test host shows lies: far from every
        /// monitor.</summary>
        internal const int OffLimitsPlace = -32000;

        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int SM_CXDRAG = 68, SM_CYDRAG = 69;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        /// <summary>Test seam: Windows' drag distance, along and down, at a
        /// DPI, in place of the system's.</summary>
        internal static Func<uint, (int Along, int Down)> DragDistanceSeam;

        /// <summary>Windows' drag distance at a DPI, in that DPI's pixels
        /// (GetSystemMetricsForDpi with SM_CXDRAG and SM_CYDRAG), the
        /// distance every drag Windows starts waits for.</summary>
        internal static (double Along, double Down) DragDistanceAt(uint dpi)
        {
            if (DragDistanceSeam is { } seam)
            {
                var (along, down) = seam(dpi);
                return (along, down);
            }
            return (GetSystemMetricsForDpi(SM_CXDRAG, dpi), GetSystemMetricsForDpi(SM_CYDRAG, dpi));
        }

        /// <summary>The mouse's pointer number. Touches carry their touch
        /// device's id, which is never below 0.</summary>
        internal const int MousePointer = -1;

        /// <summary>A veil's alpha over the screen: the game shows through,
        /// dimmed, and every pixel takes input.</summary>
        private const double VeilAlpha = 0.6;

        /// <summary>The panel stands aside to this opacity while a control is
        /// dragged, and lets touches through, so a control can be put where
        /// the panel is.</summary>
        private const double ToolsAsideOpacity = 0.2;

        private readonly TouchControllerArrangeSession _session;
        private readonly Func<TouchControllerPad, string[]> _labelsOf;
        private readonly double _opacity;
        private TouchControllerDisplay _display;

        private readonly List<System.Windows.Controls.Image> _images = new();
        private readonly List<DrawnKey> _drawn = new();
        private string[] _labels = Array.Empty<string>();
        private int _labelsFor = -1;
        private PadPalette _palette;
        private FontFamily _face;
        // The scene drawn last, whose fitted labels the next one takes where
        // a control's label, size and shape stayed.
        private PadScene _lastScene;
        private int _lookVersion;
        private bool _syncing;
        private bool _closing;

        // The panel's own drag, in the window's units.
        private bool _toolsMouse;
        private int? _toolsTouch;
        private Point _toolsFrom;
        private double _toolsLeft, _toolsTop;
        private bool _toolsPlaced;

        /// <summary>What a control was last drawn as. A control drawn again
        /// is one whose key changed.</summary>
        private readonly record struct DrawnKey(PadRect Rect, bool Picked, string Kind, string Shape, string StickMode, int DpadWays,
            string TriggerStyle, string Label, double Scale, int Look);

        /// <param name="request">The pad, its display and the look, as the
        /// service gives them.</param>
        /// <param name="labelsOf">Each control's label for a pad, by the
        /// Labels setting, in the pad's order.</param>
        internal TouchControllerArrangeWindow(TouchControllerArrangeRequest request, Func<TouchControllerPad, string[]> labelsOf)
        {
            if (request?.Pad == null) throw new ArgumentNullException(nameof(request));
            // The panel takes the dialogs' buttons, boxes and segments, which
            // its markup names as static resources, so they are merged before
            // the markup loads, as DialogWindow merges them.
            Resources.MergedDictionaries.Add(DialogWindow.Looks);
            InitializeComponent();
            _display = request.Display ?? TouchControllerService.DisplayOf(string.Empty);
            _labelsOf = labelsOf ?? (pad => PadLabels.For(pad, request.Look?.Labels ?? PadForge.Services.TouchControllerLabels.AsWritten));
            _opacity = request.Look?.Opacity ?? PadForge.Services.TouchControllerData.DefaultOpacity;
            var look = request.Look;
            _session = new TouchControllerArrangeSession(request.Pad, Math.Max(1, _display.Width), Math.Max(1, _display.Height),
                look != null ? PadForge.Services.TouchControllerData.StickModeOf(look.NewSticks) : null, look?.NewDpadWays ?? 0);
            _session.Changed += Draw;
            ShowActivated = !OffLimitsForTest;
            BuildAddMenu();
            NameBox.MaxLength = TouchControllerArrangeSession.NameMost;
            LabelBox.MaxLength = TouchControllerArrangeSession.LabelMost;
            _syncing = true;
            NameBox.Text = _session.Name;
            GridBox.IsChecked = _session.Grid;
            _syncing = false;
            ReadLook();
            ThemeTokens.Changed += OnLookChanged;
            Tools.SizeChanged += (_, _) => PlaceTools();
            SizeChanged += (_, _) => PlaceTools();
            PreviewKeyDown += OnPreviewKeyDown;
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScreenMoved));
        }

        /// <summary>The arrange session the surface drives.</summary>
        internal TouchControllerArrangeSession Session => _session;

        /// <summary>Done was pressed.</summary>
        internal event Action DoneAsked;

        /// <summary>Cancel was pressed. Escape is no Cancel: a key pressed
        /// while a name is typed would throw the whole arrangement away.</summary>
        internal event Action CancelAsked;

        /// <summary>The controls' drawings on the surface, in the pad's
        /// order, for tests.</summary>
        internal IReadOnlyList<System.Windows.Controls.Image> ControlImages => _images;

        /// <summary>How many controls have been drawn since the window
        /// opened: a drag draws only the control it moves.</summary>
        internal int Drawings { get; private set; }

        // ── Placement ──

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        }

        /// <summary>Puts the surface on its display and shows it: the handle
        /// first, then the place in pixels, then the show, and the place again
        /// after it, as PixelOverlay.PlaceAt places a window it has made and
        /// places it again when the rectangle Windows reports is not the one
        /// asked for.</summary>
        internal void Open()
        {
            new WindowInteropHelper(this).EnsureHandle();
            Place();
            Draw();
            Show();
            Place();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // A display plugged in or out, turned or given another
            // resolution (WM_DISPLAYCHANGE, sent after the change).
            if (msg == WM_DISPLAYCHANGE)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScreenMoved));
            // A setting changed, Windows' drag distance among them.
            else if (msg == WM_SETTINGCHANGE)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ReadDragDistance));
            return IntPtr.Zero;
        }

        /// <summary>Covers the display, in pixels, on top. The test host's
        /// window lies off every monitor at the display's size.</summary>
        private void Place()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int x = OffLimitsForTest ? OffLimitsPlace : _display.Left, y = OffLimitsForTest ? OffLimitsPlace : _display.Top;
            int w = Math.Max(1, _display.Width), h = Math.Max(1, _display.Height);
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE);
            // A move onto a display of another scale has WPF size the window
            // to WM_DPICHANGED's suggested rectangle, which keeps its size in
            // DIPs. Placed again on that display, it stays (PixelOverlay).
            if (GetWindowRect(hwnd, out var got) && (got.Left != x || got.Top != y || got.Right - got.Left != w || got.Bottom - got.Top != h))
                SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE);
            var dpi = VisualTreeHelper.GetDpi(this);
            PixelLayer.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
            PixelLayer.Width = w;
            PixelLayer.Height = h;
            Tools.MaxWidth = Math.Max(120, w / dpi.DpiScaleX - 16);
            ReadDragDistance();
        }

        /// <summary>Windows' drag distance at the scale the window is drawn
        /// at, for the mouse: a click that wanders less is still a
        /// click.</summary>
        private void ReadDragDistance()
        {
            if (_closing) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            var (along, down) = DragDistanceAt((uint)Math.Round(dpi.PixelsPerInchX));
            _session.SetMouseDragDistance(along, down);
        }

        /// <summary>The displays changed or this window's scale did: the
        /// display is found again by its name and covered again, and the pad
        /// is fitted to it. A display turned the other way arranges the pad's
        /// other arrangement. Internal for the tests, which call it as the
        /// window's messages do.</summary>
        internal void ScreenMoved()
        {
            if (_closing) return;
            _display = TouchControllerService.DisplayOf(_display.Name);
            Place();
            _session.ScreenChanged(Math.Max(1, _display.Width), Math.Max(1, _display.Height));
            Draw();
            PlaceTools();
        }

        /// <summary>The panel where it covers the least of the pad when it
        /// first has a size, and from then on where it was put, always
        /// inside the window. It is placed once, so it does not jump when a
        /// pick makes it taller.</summary>
        private void PlaceTools()
        {
            double width = ActualWidth, height = ActualHeight;
            double tw = Tools.ActualWidth, th = Tools.ActualHeight;
            if (!(width > 0) || !(height > 0) || !(tw > 0) || !(th > 0)) return;
            double left, top;
            if (_toolsPlaced)
            {
                left = Canvas.GetLeft(Tools);
                top = Canvas.GetTop(Tools);
            }
            else
            {
                (left, top) = LeastCoveringPlace(width, height, tw, th);
                _toolsPlaced = true;
            }
            Canvas.SetLeft(Tools, Math.Max(0, Math.Min(Math.Max(0, width - tw), double.IsFinite(left) ? left : 0)));
            Canvas.SetTop(Tools, Math.Max(0, Math.Min(Math.Max(0, height - th), double.IsFinite(top) ? top : 0)));
        }

        /// <summary>Of the places on a grid of nine along and nine down, the
        /// one where the panel covers the least of the controls and the grip,
        /// and of those the nearest the screen's middle: a pad's controls sit
        /// at its sides and its bottom, where the thumbs reach. In the
        /// window's units.</summary>
        internal (double Left, double Top) LeastCoveringPlace(double width, double height, double tw, double th)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            double roomX = Math.Max(0, width - tw), roomY = Math.Max(0, height - th);
            double best = double.PositiveInfinity, bestFar = double.PositiveInfinity, bestLeft = roomX / 2, bestTop = roomY / 2;
            int n = Math.Min(_session.Count, _session.Shown.Rects.Length);
            for (int a = 0; a <= 8; a++)
            {
                for (int d = 0; d <= 8; d++)
                {
                    double left = roomX * a / 8, top = roomY * d / 8;
                    double x0 = left * sx, y0 = top * sy, x1 = (left + tw) * sx, y1 = (top + th) * sy;
                    double Covered(PadRect r) => Math.Max(0, Math.Min(x1, r.Right) - Math.Max(x0, r.X)) * Math.Max(0, Math.Min(y1, r.Bottom) - Math.Max(y0, r.Y));
                    double covered = Covered(_session.GripRect);
                    for (int i = 0; i < n; i++) covered += Covered(_session.RectOf(i));
                    double far = Math.Abs(left - roomX / 2) + Math.Abs(top - roomY / 2);
                    if (covered < best || (covered == best && far < bestFar))
                    {
                        best = covered;
                        bestFar = far;
                        bestLeft = left;
                        bestTop = top;
                    }
                }
            }
            return (bestLeft, bestTop);
        }

        // ── The look ──

        private void OnLookChanged(object sender, EventArgs e)
        {
            ReadLook();
            Draw();
        }

        /// <summary>The look's tones, the veil, the grid's dots and the face
        /// the labels are drawn in, read on the interface's thread.</summary>
        private void ReadLook()
        {
            _palette = PadPalette.OfLook();
            _face = TextFaces.OwnNameFace(LanguageCatalog.Resolve(CultureInfo.CurrentUICulture));
            _lookVersion++;
            var ground = ThemeTokens.Of("SteelGroundBrush", Color.FromRgb(0x0A, 0x0E, 0x15));
            var veil = new SolidColorBrush(Color.FromArgb((byte)Math.Round(VeilAlpha * 255), ground.R, ground.G, ground.B));
            veil.Freeze();
            Surface.Background = veil;
            _gridStep = -1;
        }

        private double _gridStep = -1, _gridWidth, _gridHeight;

        /// <summary>Where the grid's first dot is, in pixels: the grid runs
        /// through the screen's middle, as the session snaps to it.</summary>
        internal (double X, double Y) GridOrigin
        {
            get
            {
                double step = _session.GridStep;
                if (!(step > 0)) return (0, 0);
                return (_session.Width / 2 % step, _session.Height / 2 % step);
            }
        }

        /// <summary>The grid's dots, one at each place a control's middle
        /// snaps to, and the screen's two middle lines, which PPSSPP's editor
        /// marks too (TouchControlLayoutScreen.cpp SnapGrid).</summary>
        private void DrawGrid()
        {
            var shown = _session.Grid ? Visibility.Visible : Visibility.Collapsed;
            GridDots.Visibility = MiddleAlong.Visibility = MiddleDown.Visibility = shown;
            if (!_session.Grid) return;
            GridDots.Width = _session.Width;
            GridDots.Height = _session.Height;
            double line = Math.Max(1.5, 0.25 * _session.Unit);
            MiddleAlong.Width = _session.Width;
            MiddleAlong.Height = line;
            Canvas.SetTop(MiddleAlong, _session.Height / 2 - line / 2);
            MiddleDown.Width = line;
            MiddleDown.Height = _session.Height;
            Canvas.SetLeft(MiddleDown, _session.Width / 2 - line / 2);
            double step = _session.GridStep;
            if ((step == _gridStep && _session.Width == _gridWidth && _session.Height == _gridHeight) || !(step > 0)) return;
            _gridStep = step;
            _gridWidth = _session.Width;
            _gridHeight = _session.Height;
            var (ox, oy) = GridOrigin;
            var dot = ThemeTokens.Of("SteelLineBrush", Color.FromRgb(0x26, 0x31, 0x42));
            var brush = new SolidColorBrush(dot);
            brush.Freeze();
            var group = new DrawingGroup();
            // A tile of one step with its dot at its middle, laid from half a
            // step before the first place, so each dot falls on a place
            // whole: a tile shows only what lies inside it.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, step, step))));
            group.Children.Add(new GeometryDrawing(brush, null, new EllipseGeometry(new Point(step / 2, step / 2), 1.25, 1.25)));
            group.Freeze();
            var tile = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(ox - step / 2, oy - step / 2, step, step),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, step, step),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None,
            };
            tile.Freeze();
            GridDots.Fill = tile;
        }

        // ── Drawing ──

        /// <summary>Brings the surface and the panel up to the session: each
        /// control whose box, choices, label or pick changed is drawn again,
        /// alone, and the rest stay as they were drawn.</summary>
        private void Draw()
        {
            if (_closing) return;
            if (_labelsFor != _session.Structure || _labels.Length != _session.Count)
            {
                _labels = _labelsOf(_session.Result()) ?? Array.Empty<string>();
                _labelsFor = _session.Structure;
            }
            var scene = _session.Scene(_labels);
            scene.Face = _face ?? TextFaces.StandardBody;
            scene.Palette = _palette ?? PadPalette.Stock;
            // The display's scale, for the smallest size a label is drawn
            // at, and each label fitted once: only those a change moved are
            // measured again.
            scene.PixelsPerDip = VisualTreeHelper.GetDpi(this).DpiScaleX;
            scene.FitLabels(_lastScene);
            _lastScene = scene;
            if (_session.Picked >= 0 && _session.Picked < scene.Count) scene.Looks[_session.Picked].Selected = true;

            while (_images.Count > scene.Count)
            {
                ControlLayer.Children.Remove(_images[^1]);
                _images.RemoveAt(_images.Count - 1);
                _drawn.RemoveAt(_drawn.Count - 1);
            }
            while (_images.Count < scene.Count)
            {
                var image = new System.Windows.Controls.Image { IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
                _images.Add(image);
                _drawn.Add(default);
                ControlLayer.Children.Add(image);
            }
            var options = new PadRenderOptions { Opacity = _opacity, HitFill = false, Arranging = true };
            for (int i = 0; i < scene.Count; i++)
            {
                var w = scene.Control(i);
                var key = new DrawnKey(scene.Rect(i), scene.Looks[i].Selected, w.Kind, w.Shape, w.StickMode, w.DpadWays, w.TriggerStyle,
                    scene.Labels[i], scene.Placement.Scale, _lookVersion);
                if (key == _drawn[i] && _images[i].Source != null) continue;
                var b = scene.ArrangeBounds(i);
                int x0 = (int)Math.Floor(b.X), y0 = (int)Math.Floor(b.Y);
                var area = new PadPixelRect(x0, y0, Math.Max(1, (int)Math.Ceiling(b.Right) - x0), Math.Max(1, (int)Math.Ceiling(b.Bottom) - y0));
                var image = _images[i];
                image.Source = PadRenderer.RenderBitmap(scene, new[] { i }, area, options);
                image.Width = area.W;
                image.Height = area.H;
                Canvas.SetLeft(image, area.X);
                Canvas.SetTop(image, area.Y);
                _drawn[i] = key;
                Drawings++;
            }
            DrawGrip();
            DrawGrid();
            SyncPanel();
        }

        private void DrawGrip()
        {
            var r = _session.GripRect;
            GripMark.Width = r.W;
            GripMark.Height = r.H;
            GripMark.CornerRadius = new CornerRadius(r.H / 2);
            double stroke = Math.Max(1.25, 0.5 * _session.Unit);
            GripMark.BorderThickness = new Thickness(_session.Drag == ArrangeDrag.Grip ? stroke * 1.6 : stroke);
            GripMark.SetResourceReference(Border.BorderBrushProperty, _session.Drag == ArrangeDrag.Grip ? "EmberBrush" : "SteelLineBrush");
            GripDots.Width = r.W * 0.36;
            GripDots.Height = GripDots.Width * 3.2 / 16.2;
            Canvas.SetLeft(GripMark, r.X);
            Canvas.SetTop(GripMark, r.Y);
        }

        /// <summary>The panel as the session stands: what can be done, the
        /// picked control's choice and label, and the line.</summary>
        private void SyncPanel()
        {
            _syncing = true;
            try
            {
                AddButton.IsEnabled = _session.CanAdd;
                RemoveButton.IsEnabled = _session.CanRemove;
                AutoFitButton.Visibility = _session.CanAutoFit ? Visibility.Visible : Visibility.Collapsed;
                if (GridBox.IsChecked != _session.Grid) GridBox.IsChecked = _session.Grid;
                bool aside = _session.ToolsAside;
                Tools.Opacity = aside ? ToolsAsideOpacity : 1;
                Tools.IsHitTestVisible = !aside;

                var wd = _session.PickedControl;
                PickedRow.Visibility = wd != null ? Visibility.Visible : Visibility.Collapsed;
                string kind = wd?.Kind;
                ShapeChoice.Visibility = kind == TouchControllerControlKinds.Button ? Visibility.Visible : Visibility.Collapsed;
                StickChoice.Visibility = kind == TouchControllerControlKinds.Stick ? Visibility.Visible : Visibility.Collapsed;
                DpadChoice.Visibility = kind == TouchControllerControlKinds.Dpad ? Visibility.Visible : Visibility.Collapsed;
                TriggerChoice.Visibility = kind == TouchControllerControlKinds.Slider ? Visibility.Visible : Visibility.Collapsed;
                if (wd != null)
                {
                    var c = wd.Choices;
                    // A button with no shape is drawn as a pill, a circle
                    // when its box is square.
                    ShapeRound.IsChecked = c.Shape == TouchControllerControl.ShapeRound;
                    ShapePill.IsChecked = c.Shape != TouchControllerControl.ShapeRound;
                    StickFloating.IsChecked = c.StickMode == TouchControllerControl.StickFloating;
                    StickFixed.IsChecked = c.StickMode != TouchControllerControl.StickFloating;
                    DpadFour.IsChecked = c.DpadWays == 4;
                    DpadEight.IsChecked = c.DpadWays != 4;
                    TriggerPress.IsChecked = c.TriggerStyle == TouchControllerControl.TriggerPress;
                    TriggerSlide.IsChecked = c.TriggerStyle != TouchControllerControl.TriggerPress;
                    if (LabelBox.Text != wd.Label) LabelBox.Text = wd.Label ?? "";
                }

                var s = Strings.Instance;
                string line = _session.Notice switch
                {
                    ArrangeNotice.Fitted => s.TouchController_Arrange_Fitted,
                    ArrangeNotice.NeedsControl => s.TouchController_Arrange_NeedsControl,
                    ArrangeNotice.Full => string.Format(CultureInfo.CurrentCulture, s.TouchController_Arrange_Full_Format, TouchControllerArrangeSession.MostControls),
                    ArrangeNotice.NotSaved => s.TouchController_Arrange_NotSaved,
                    _ => null,
                };
                NoticeText.Text = line ?? "";
                NoticeText.Visibility = line != null ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { _syncing = false; }
        }

        // ── The surface's pointers, in the screen's pixels ──

        /// <summary>A pointer down at a point of the pixel layer: the seam
        /// the mouse and touch handlers go through, and the tests'.</summary>
        internal void PointerDown(int pointer, Point pixels, bool touch = false)
        {
            // A pointer on the pad takes the keys from the name and label
            // boxes, so the arrows and Delete work on the control it picks.
            if (Keyboard.FocusedElement is TextBox) Keyboard.Focus(Surface);
            _session.Down(pointer, pixels.X, pixels.Y, touch);
        }

        internal void PointerMove(int pointer, Point pixels) => _session.Move(pointer, pixels.X, pixels.Y);

        internal void PointerUp(int pointer) => _session.Up(pointer);

        internal void PointerLost(int pointer) => _session.Lost(pointer);

        private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // A finger arrives through the touch events. WPF raises no mouse
            // events for a touch they handle, and one it raises anyway is
            // passed over here. A pen raises no touch events and comes as
            // the mouse.
            if (IsTouch(e)) return;
            e.Handled = true;
            Surface.CaptureMouse();
            PointerDown(MousePointer, e.GetPosition(PixelLayer));
        }

        private void Surface_MouseMove(object sender, MouseEventArgs e)
        {
            if (IsTouch(e) || !Surface.IsMouseCaptured) return;
            PointerMove(MousePointer, e.GetPosition(PixelLayer));
        }

        private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (IsTouch(e)) return;
            e.Handled = true;
            PointerUp(MousePointer);
            if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        }

        /// <summary>Whether a mouse event was made from a touch, which the
        /// touch events carry already.</summary>
        private static bool IsTouch(MouseEventArgs e) => e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch;

        /// <summary>A capture taken away mid-drag never delivers the button's
        /// release.</summary>
        private void Surface_LostMouseCapture(object sender, MouseEventArgs e) => PointerLost(MousePointer);

        private void Surface_TouchDown(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            Surface.CaptureTouch(e.TouchDevice);
            PointerDown(e.TouchDevice.Id, e.GetTouchPoint(PixelLayer).Position, touch: true);
        }

        private void Surface_TouchMove(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            PointerMove(e.TouchDevice.Id, e.GetTouchPoint(PixelLayer).Position);
        }

        private void Surface_TouchUp(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            PointerUp(e.TouchDevice.Id);
            Surface.ReleaseTouchCapture(e.TouchDevice);
        }

        private void Surface_LostTouchCapture(object sender, TouchEventArgs e) => PointerLost(e.TouchDevice.Id);

        // ── The keyboard ──

        /// <summary>The keys for the picked control, while no text box has
        /// the focus and the key is not the Add menu's: the arrows move it a
        /// grid step, with Shift they size it, Delete removes it, and Page
        /// Down and Page Up pick the next or the previous control. The open
        /// Add menu's keys reach this window too, since the menu's parent is
        /// the Add button, and they stay the menu's.</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            bool size = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            e.Handled = KeyFrom(e.OriginalSource, e.Key, size);
        }

        /// <summary>A key from <paramref name="source"/>: nothing when the
        /// source is the Add menu or one of its entries, else
        /// <see cref="PressKey"/>. True when the key did something.</summary>
        internal bool KeyFrom(object source, Key key, bool size)
        {
            for (var at = source as DependencyObject; at != null; at = LogicalTreeHelper.GetParent(at))
                if (ReferenceEquals(at, AddMenu)) return false;
            return PressKey(key, size);
        }

        /// <summary>What a key does to the pad, true when it did something:
        /// the keyboard's seam.</summary>
        internal bool PressKey(Key key, bool size)
        {
            switch (key)
            {
                case Key.PageDown: _session.PickStep(1); return true;
                case Key.PageUp: _session.PickStep(-1); return true;
                case Key.Delete: return _session.Remove();
                case Key.Left: return _session.Nudge(-1, 0, size);
                case Key.Right: return _session.Nudge(1, 0, size);
                case Key.Up: return _session.Nudge(0, -1, size);
                case Key.Down: return _session.Nudge(0, 1, size);
                default: return false;
            }
        }

        // ── The panel ──

        /// <summary>Add's list: the five kinds of control, each by the slot it
        /// maps to, the buttons named as the Mappings page names their slots,
        /// in groups.</summary>
        private void BuildAddMenu()
        {
            var s = Strings.Instance;
            MenuItem Item(string header, string kind, int code)
            {
                var item = new MenuItem { Header = header, Tag = (kind, code) };
                AutomationProperties.SetAutomationId(item, "TouchControllerArrange_Add_" + kind + "_" + code.ToString(CultureInfo.InvariantCulture));
                item.Click += AddItem_Click;
                return item;
            }
            var buttons = new MenuItem { Header = s.TouchController_Arrange_Buttons };
            foreach (int code in AddableButtons)
                buttons.Items.Add(Item(MappingDisplayResolver.LocalizeObjectName(GamepadObjectNames.Button(code)), TouchControllerControlKinds.Button, code));
            var sticks = new MenuItem { Header = s.TouchController_Arrange_Sticks };
            sticks.Items.Add(Item(s.TouchController_Arrange_LeftStick, TouchControllerControlKinds.Stick, 0));
            sticks.Items.Add(Item(s.TouchController_Arrange_RightStick, TouchControllerControlKinds.Stick, 3));
            var triggers = new MenuItem { Header = s.TouchController_Arrange_Triggers };
            triggers.Items.Add(Item(MappingDisplayResolver.LocalizeObjectName(GamepadObjectNames.Axis(2)), TouchControllerControlKinds.Slider, 2));
            triggers.Items.Add(Item(MappingDisplayResolver.LocalizeObjectName(GamepadObjectNames.Axis(5)), TouchControllerControlKinds.Slider, 5));
            AddMenu.Items.Add(buttons);
            AddMenu.Items.Add(sticks);
            AddMenu.Items.Add(triggers);
            AddMenu.Items.Add(Item(s.Extras_TouchController_DPad, TouchControllerControlKinds.Dpad, 0));
            AddMenu.Items.Add(Item(s.TouchController_TouchArea, TouchControllerControlKinds.Touch, 0));
        }

        /// <summary>The buttons Add offers, by slot: A to Guide, Misc 1, the
        /// four paddles, Misc 2 and Misc 3. Slot 16 is the touch area's click,
        /// which a touch area brings.</summary>
        internal static readonly int[] AddableButtons = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 17, 18 };

        /// <summary>Add's list, for tests: each entry's kind and slot.</summary>
        internal IEnumerable<(string Kind, int Code)> AddChoices()
        {
            foreach (var item in AddMenu.Items)
            {
                if (item is not MenuItem menu) continue;
                if (menu.Tag is ValueTuple<string, int> one) yield return one;
                foreach (var sub in menu.Items)
                    if (sub is MenuItem { Tag: ValueTuple<string, int> pair }) yield return pair;
            }
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            AddMenu.PlacementTarget = AddButton;
            AddMenu.IsOpen = true;
        }

        private void AddItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: ValueTuple<string, int> pick }) _session.Add(pick.Item1, pick.Item2);
        }

        private void Remove_Click(object sender, RoutedEventArgs e) => _session.Remove();

        private void GridBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_syncing) _session.Grid = GridBox.IsChecked == true;
        }

        private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_syncing) _session.Name = NameBox.Text;
        }

        private void LabelBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_syncing) _session.SetLabel(LabelBox.Text);
        }

        private void Choice_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            if (ReferenceEquals(sender, ShapeRound)) _session.SetShape(TouchControllerControl.ShapeRound);
            else if (ReferenceEquals(sender, ShapePill)) _session.SetShape(TouchControllerControl.ShapePill);
            else if (ReferenceEquals(sender, StickFloating)) _session.SetStickMode(TouchControllerControl.StickFloating);
            else if (ReferenceEquals(sender, StickFixed)) _session.SetStickMode(TouchControllerControl.StickFixed);
            else if (ReferenceEquals(sender, DpadEight)) _session.SetDpadWays(8);
            else if (ReferenceEquals(sender, DpadFour)) _session.SetDpadWays(4);
            else if (ReferenceEquals(sender, TriggerSlide)) _session.SetTriggerStyle(TouchControllerControl.TriggerSlide);
            else if (ReferenceEquals(sender, TriggerPress)) _session.SetTriggerStyle(TouchControllerControl.TriggerPress);
            // A choice the session turned down (a pill on a screen too narrow
            // for one) shows as it stands.
            SyncPanel();
        }

        private void AutoFit_Click(object sender, RoutedEventArgs e) => _session.AutoFit();

        private void Done_Click(object sender, RoutedEventArgs e) => DoneAsked?.Invoke();

        private void Cancel_Click(object sender, RoutedEventArgs e) => CancelAsked?.Invoke();

        // The panel's grip: the mouse or one finger moves the panel.

        private void BeginToolsDrag(Point inPanelLayer)
        {
            _toolsFrom = inPanelLayer;
            _toolsLeft = Canvas.GetLeft(Tools);
            _toolsTop = Canvas.GetTop(Tools);
            if (!double.IsFinite(_toolsLeft)) _toolsLeft = 0;
            if (!double.IsFinite(_toolsTop)) _toolsTop = 0;
        }

        private void ToolsDragTo(Point inPanelLayer)
        {
            _toolsPlaced = true;
            Canvas.SetLeft(Tools, _toolsLeft + inPanelLayer.X - _toolsFrom.X);
            Canvas.SetTop(Tools, _toolsTop + inPanelLayer.Y - _toolsFrom.Y);
            PlaceTools();
        }

        private void ToolsGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsTouch(e)) return;
            e.Handled = true;
            _toolsMouse = true;
            BeginToolsDrag(e.GetPosition(PanelLayer));
            ToolsGrip.CaptureMouse();
        }

        private void ToolsGrip_MouseMove(object sender, MouseEventArgs e)
        {
            if (_toolsMouse && !IsTouch(e)) ToolsDragTo(e.GetPosition(PanelLayer));
        }

        private void ToolsGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_toolsMouse) return;
            _toolsMouse = false;
            ToolsGrip.ReleaseMouseCapture();
        }

        private void ToolsGrip_LostMouseCapture(object sender, MouseEventArgs e) => _toolsMouse = false;

        private void ToolsGrip_TouchDown(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            if (_toolsTouch != null) return;
            _toolsTouch = e.TouchDevice.Id;
            ToolsGrip.CaptureTouch(e.TouchDevice);
            BeginToolsDrag(e.GetTouchPoint(PanelLayer).Position);
        }

        private void ToolsGrip_TouchMove(object sender, TouchEventArgs e)
        {
            if (_toolsTouch != e.TouchDevice.Id) return;
            e.Handled = true;
            ToolsDragTo(e.GetTouchPoint(PanelLayer).Position);
        }

        private void ToolsGrip_TouchUp(object sender, TouchEventArgs e)
        {
            if (_toolsTouch != e.TouchDevice.Id) return;
            e.Handled = true;
            _toolsTouch = null;
            ToolsGrip.ReleaseTouchCapture(e.TouchDevice);
        }

        private void ToolsGrip_LostTouchCapture(object sender, TouchEventArgs e)
        {
            if (_toolsTouch == e.TouchDevice.Id) _toolsTouch = null;
        }

        // ── Ending ──

        /// <summary>Closes the window for its host, which has ended the
        /// Arrange.</summary>
        internal void CloseForHost()
        {
            if (_closing) return;
            _closing = true;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _closing = true;
            ThemeTokens.Changed -= OnLookChanged;
            _session.Changed -= Draw;
            base.OnClosed(e);
        }
    }
}
