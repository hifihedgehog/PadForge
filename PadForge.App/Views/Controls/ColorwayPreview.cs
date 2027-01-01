using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Models3D;
using PadForge.Resources.Strings;

namespace PadForge.Views.Controls
{
    /// <summary>
    /// One side of the controller in the colorway builder, seen from
    /// straight ahead, as a picture for that side is cut. Dragging turns the
    /// controller, the arrow keys do the same, and a double-click or Home
    /// puts it back. The front and the back share one model.
    /// </summary>
    public sealed class ColorwayPreview : Border
    {
        private const double FieldOfView = 24, TurnPerUnit = 0.6, KeyTurn = 15, MostTilt = 90;

        private readonly Viewport3D _view;
        private readonly ModelVisual3D _shown = new();
        private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 0, 1), 0), _pitch = new(new Vector3D(1, 0, 0), 0);
        private readonly TranslateTransform3D _center = new();
        private readonly PerspectiveCamera _camera = new() { LookDirection = new Vector3D(0, 1, 0), UpDirection = new Vector3D(0, 0, 1), FieldOfView = FieldOfView };
        private Rect3D _bounds = Rect3D.Empty;
        private Point? _last;

        public ColorwayPreview()
        {
            Background = Brushes.Transparent;
            Focusable = true;
            Cursor = Cursors.Hand;
            ClipToBounds = true;
            CornerRadius = new CornerRadius(6);
            BorderThickness = new Thickness(1);
            SetResourceReference(BorderBrushProperty, "SteelLineBrush");
            SetResourceReference(FocusVisualStyleProperty, "DefaultControlFocusVisualStyle");
            // A controller looks the same in every language.
            FlowDirection = FlowDirection.LeftToRight;
            var turn = new Transform3DGroup();
            turn.Children.Add(_center);
            turn.Children.Add(new RotateTransform3D(_yaw));
            turn.Children.Add(new RotateTransform3D(_pitch));
            _shown.Transform = turn;
            // The page's lights, with the head light on the camera's line.
            var lights = new Model3DGroup();
            lights.Children.Add(new DirectionalLight(ControllerStill.HeadLight, new Vector3D(0, 1, 0)));
            lights.Children.Add(new DirectionalLight(ControllerStill.RimLight, new Vector3D(0, -0.7, 0.7)));
            _view = new Viewport3D { Camera = _camera, IsHitTestVisible = false };
            _view.Children.Add(new HelixToolkit.Wpf.SunLight());
            _view.Children.Add(new ModelVisual3D { Content = lights });
            _view.Children.Add(_shown);
            Child = _view;
            SizeChanged += (_, _) => Fit();
            Reset();
        }

        /// <summary>Whether it shows the back at rest.</summary>
        public bool IsBack
        {
            get => _isBack;
            set
            {
                _isBack = value;
                Reset();
            }
        }
        private bool _isBack;

        /// <summary>Shows a model, turned the way the last one was. Null
        /// lets go of it.</summary>
        internal void Show(Model3DGroup model)
        {
            _shown.Content = model;
            if (model == null) return;
            var bounds = model.Bounds;
            if (bounds.IsEmpty || bounds == _bounds) return;
            _bounds = bounds;
            _center.OffsetX = -(bounds.X + bounds.SizeX / 2);
            _center.OffsetY = -(bounds.Y + bounds.SizeY / 2);
            _center.OffsetZ = -(bounds.Z + bounds.SizeZ / 2);
            Fit();
        }

        /// <summary>As far off as shows the whole controller, however it is
        /// turned about its upright line.</summary>
        private void Fit()
        {
            if (_bounds.IsEmpty || ActualWidth < 1 || ActualHeight < 1) return;
            double half = Math.Tan(FieldOfView * Math.PI / 360), shape = ActualHeight / ActualWidth;
            double across = _bounds.SizeX / 2, up = _bounds.SizeZ / 2;
            double away = Math.Max(across / half, up / (half * shape)) * 1.08 + _bounds.SizeY / 2;
            _camera.Position = new Point3D(0, -away, 0);
        }

        private void Reset()
        {
            _yaw.Angle = _isBack ? 180 : 0;
            _pitch.Angle = 0;
        }

        private void Turn(double yaw, double pitch)
        {
            _yaw.Angle += yaw;
            _pitch.Angle = Math.Clamp(_pitch.Angle + pitch, -MostTilt, MostTilt);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // The press is the controller's: without this the dialog itself
            // would be dragged.
            e.Handled = true;
            Focus();
            if (e.ClickCount == 2)
            {
                Reset();
                return;
            }
            _last = e.GetPosition(this);
            CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_last is not { } last || !IsMouseCaptured) return;
            var at = e.GetPosition(this);
            Turn((at.X - last.X) * TurnPerUnit, (at.Y - last.Y) * TurnPerUnit);
            _last = at;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_last == null) return;
            _last = null;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _last = null;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Left: Turn(-KeyTurn, 0); break;
                case Key.Right: Turn(KeyTurn, 0); break;
                case Key.Up: Turn(0, -KeyTurn); break;
                case Key.Down: Turn(0, KeyTurn); break;
                case Key.Home: Reset(); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        /// <summary>A screen reader reads it as a picture, by its name.</summary>
        private sealed class Peer : FrameworkElementAutomationPeer
        {
            internal Peer(ColorwayPreview owner) : base(owner) { }
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
            protected override string GetClassNameCore() => nameof(ColorwayPreview);
            protected override string GetHelpTextCore() => Strings.Instance.ColorwayBuilder_PreviewTip;
        }
    }
}
