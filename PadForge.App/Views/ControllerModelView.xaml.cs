// 3D controller model view adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Modifications for PadForge: PadSetting-based button mapping,
// ViewModel-driven updates via CompositionTarget.Rendering,
// click-to-record hit testing, Map All flash animation.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Wpf;
using PadForge.Engine;
using PadForge.Common.Shells;
using PadForge.Models3D;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views
{
    public partial class ControllerModelView : UserControl, IPictureWithPick
    {
        // ─────────────────────────────────────────────
        //  Events
        // ─────────────────────────────────────────────

        /// <summary>Raised when the user clicks a 3D model part to start recording a mapping.</summary>
        public event EventHandler<string> ControllerElementRecordRequested;

        /// <summary>Raised when the model is drawn elsewhere in the view:
        /// another model was loaded, or the camera or the model turned,
        /// moved or changed size (#574).</summary>
        public event EventHandler PickBoundsChanged;

        // Control -> its shape, read once for each model: its points, and
        // the triangles of the rest of the model that can stand in front of
        // them. The ring on the picked control is the box of its points in
        // view.
        private readonly Dictionary<string, ControllerModelPickBox.Shape> _pickShapes = new(StringComparer.Ordinal);
        // How the model was last put on the screen, to tell a change.
        private Matrix3D _lastToScreen;

        // ─────────────────────────────────────────────
        //  State
        // ─────────────────────────────────────────────

        private PadViewModel _vm;
        private ControllerModelBase _currentModel;
        // Tracks whether the current shared mesh has its extra controls
        // wired in: Share on the Series mesh, C and GL / GR on the Switch 2
        // Pro mesh. A profile switch that keeps the mesh but changes this
        // flag forces a rebuild, so those controls go between inert and live.
        private bool _currentModelExtraControlsEnabled;
        private bool _dirty;

        // Trigger animation state (from HC OverlayModel)
        private float _triggerAngleLeft;
        private float _triggerAngleRight;

        // Map All flash state
        private DispatcherTimer _flashTimer;
        private string _flashTarget;
        private bool _flashOn;

        // Axis arrow overlay (visible until mapping finishes)
        private ModelVisual3D _arrowVisual;

        // Quadrant ring overlay (subset of ring triangles for the target quadrant)
        private ModelVisual3D _quadrantRingVisual;
        private DiffuseMaterial _quadrantRingMaterial;

        // Hover highlight state
        private Model3DGroup _hoverGroup;            // Currently highlighted group (button/trigger)
        private string _hoverQuadrant;                // Current quadrant axis string (e.g., "LeftThumbAxisXNeg")
        private ModelVisual3D _hoverQuadrantVisual;    // Quadrant wedge overlay for hover

        // Touchpad preview state (PlayStation slots only — applied each render frame from
        // PadViewModel.TouchpadFingerN(X,Y,Down) and TouchpadClickPressed)
        private DiffuseMaterial _touchpadHighlightMaterial; // accent-color blue used while click is held
        private bool _touchpadCurrentlyHighlighted;          // tracks current swap so we don't churn materials
        private ModelVisual3D _touchpadFinger0Visual;
        private ModelVisual3D _touchpadFinger1Visual;
        private TranslateTransform3D _touchpadFinger0Transform;
        private TranslateTransform3D _touchpadFinger1Transform;

        // Model rotation via left/right-drag or single-touch drag (turntable-style)
        private bool _isRightDragging;
        private bool _isLeftDragging;
        private bool _leftMouseActive;   // true only when our handler captured the mouse (not button clicks)
        private Point _leftDragStart;          // initial left-down position (for click vs drag threshold)
        // Pixels before a left click becomes a drag. The page reads it too:
        // a press that turned the model is no click on the picture.
        internal const double DragThreshold = 5;
        private Point _rightDragLast;
        private double _modelYaw;    // degrees around Z axis (horizontal drag)
        private double _modelPitch;  // degrees around X axis (vertical drag)
        private int? _touchDragId;   // active touch device ID for rotation
        private int? _touchSecondId; // second touch device ID for pinch-to-zoom
        private Point _touchSecondLast;
        private double _pinchStartDist;
        private Point _pinchMidpoint;  // midpoint of two fingers for panning
        private readonly Transform3DGroup _modelRotation = new();
        private readonly AxisAngleRotation3D _yawRotation = new(new Vector3D(0, 0, 1), 0);
        private readonly AxisAngleRotation3D _pitchRotation = new(new Vector3D(1, 0, 0), 0);
        // Per-model uniform scale, composed into the same Transform3DGroup
        // so the rotation and scale share one assignment to ModelVisual3D's
        // Transform property. Setting Transform = scale-only would clobber
        // the rotation children and break left-drag camera rotation.
        private readonly ScaleTransform3D _modelScaleTransform = new(1, 1, 1);

        // Vertical recenter, computed ONCE per model load from the mesh's
        // static bounds (never live bounds: trigger pulls change the group's
        // bounds a little, and a live binding would make the whole model bob
        // with them). The camera frames the ORIGIN and yaw/pitch pivot
        // there, so a family authored off-center hangs off-center and
        // rotates about the wrong point. The DS4 meshes are authored with
        // their vertical center 21.9 mm below origin (every other family is
        // within 6 mm), which is why it sat low and clipped its handles at
        // the bottom when pitched front-facing.
        private readonly TranslateTransform3D _modelRecenter = new();

        // The default camera (#574). The loaded model's outline, measured
        // once per model load at rest and unturned, sets how far off and
        // how high the camera stands in a view of a given shape
        // (ControllerModelFraming).
        // The camera follows the view's size until the user moves it: a
        // wheel zoom, a pan or a pinch is theirs to keep. Reset View gives
        // the camera back to the view. Turning the model moves no camera.
        private ControllerModelFraming.Outline _modelOutline;
        private bool _cameraIsDefault = true;

        private readonly PadForge.Common.RenderingSubscription _frames;

        public ControllerModelView()
        {
            PadForge.Common.HelixFrames.Stop();
            InitializeComponent();
            // Rendering rides tree presence, matching MousePreviewControl. A
            // ctor-lifetime subscription to the STATIC CompositionTarget.Rendering
            // roots the view forever and keeps its per-frame callback
            // invalidating layout even when the hosting page is swapped out.
            // See the note in ControllerSchematicView for the measurement.
            // It also rides the view's visibility and the window's: hidden or
            // in the tray, no handler is attached, so WPF draws no frames.
            _frames = new PadForge.Common.RenderingSubscription(this, OnRendering);
            Loaded += (s, e) => _frames.Wanted = true;
            Unloaded += (s, e) => _frames.Wanted = false;
            // The user's own colorways can change on disk while one shows.
            // The event is static too, so it rides the tree the same way.
            Colorways.Attach(AppearancePicker, ColorwayNote, this, () => _vm);
            Loaded += (s, e) =>
            {
                ShellCatalog.Changed -= OnShellsChanged;
                ShellCatalog.Changed += OnShellsChanged;
                Strings.CultureChanged -= OnCultureChanged;
                Strings.CultureChanged += OnCultureChanged;
                ShellsChanged();
            };
            Unloaded += (s, e) =>
            {
                ShellCatalog.Changed -= OnShellsChanged;
                Strings.CultureChanged -= OnCultureChanged;
            };
            // The glow is a material made from the accent, so a look put on
            // while the model shows makes it again in the new accent (#591),
            // the touchpad click's with the rest.
            PadForge.Common.Themes.ThemeTokens.Follow(this, () =>
            {
                _currentModel?.RetintAccentHighlights();
                RetintTouchpadHighlight();
            });

            // Order matters: scale first so it applies in the model's local
            // frame, then yaw/pitch rotate the scaled model around its
            // (post-scale) center. With rotation first the rotated controller
            // would scale around its rotated bounding-box center, which
            // shifts when yaw isn't zero.
            // Recenter runs FIRST, in model units, so the scale and the
            // yaw/pitch rotations all see a model whose visual center is
            // the origin: framing and the rotation pivot fix together.
            _modelRotation.Children.Add(_modelRecenter);
            _modelRotation.Children.Add(_modelScaleTransform);
            _modelRotation.Children.Add(new RotateTransform3D(_yawRotation));
            _modelRotation.Children.Add(new RotateTransform3D(_pitchRotation));
            ModelVisual3D.Transform = _modelRotation;

            // Subscribe Preview events on the viewport itself (not the UserControl) so
            // overlay controls like the Reset View button are never intercepted.
            ModelViewPort.PreviewMouseLeftButtonDown += Viewport_PreviewMouseLeftButtonDown;
            ModelViewPort.PreviewMouseLeftButtonUp += Viewport_PreviewMouseLeftButtonUp;
            ModelViewPort.PreviewMouseRightButtonDown += Viewport_MouseRightButtonDown;
            ModelViewPort.PreviewMouseRightButtonUp += Viewport_MouseRightButtonUp;
            ModelViewPort.PreviewMouseMove += Viewport_PreviewMouseMove;
            ModelViewPort.PreviewMouseWheel += Viewport_PreviewMouseWheel;
            ModelViewPort.MouseLeave += Viewport_MouseLeave;

            PreviewTouchDown += Viewport_PreviewTouchDown;
            PreviewTouchMove += Viewport_PreviewTouchMove;
            PreviewTouchUp += Viewport_PreviewTouchUp;

            // Block WPF stylus system gestures (press-and-hold → right-click, flicks)
            // that delay or swallow touch events.
            PreviewStylusSystemGesture += (s, e) => e.Handled = true;

            // Belt-and-suspenders: cancel any WPF manipulation that tries to start
            // (HelixToolkit may re-enable IsManipulationEnabled internally).
            ModelViewPort.ManipulationStarting += (s, e) => { e.Cancel(); e.Handled = true; };

            // Annotation overlay (#175 roadmap 1): belt-and-suspenders
            // re-projection triggers. The 150 ms tick is the primary
            // mechanism; CameraChanged may never fire for this view's
            // direct cam.Position writes.
            ModelViewPort.CameraChanged += (s, e) => ReprojectAnnotations();
            ModelViewPort.SizeChanged += (s, e) =>
            {
                // A view of another shape needs another distance to show
                // the whole controller.
                if (_cameraIsDefault) ApplyDefaultCamera();
                ReprojectAnnotations();
            };
            // The labels keep clear of the corner, which grows with the
            // line of text under the colorway picker.
            CornerTools.SizeChanged += (s, e) => ReprojectAnnotations();
        }

        private Size _footRow;

        /// <summary>What a row of controls takes of the picture's foot
        /// (<see cref="TouchSensorStrip.FootRow"/>). The default camera shows
        /// the controller over it, and the labels keep clear of it.</summary>
        internal Size FootRow
        {
            get => _footRow;
            set
            {
                if (_footRow == value) return;
                _footRow = value;
                if (_cameraIsDefault) ApplyDefaultCamera();
                ReprojectAnnotations();
            }
        }

        /// <summary>Puts the camera where it stands by default for the
        /// loaded model and the view's size: looking the way it always
        /// has, as far off as shows the whole controller, and at the height
        /// that puts the controller in the middle of the view's room.</summary>
        private void ApplyDefaultCamera()
        {
            if (ModelViewPort.Camera is not PerspectiveCamera cam) return;
            var (distance, lift) = ControllerModelFraming.Fit(
                _modelOutline, ModelViewPort.ActualWidth, ModelViewPort.ActualHeight, _footRow.Height);
            cam.Position = ControllerModelFraming.CameraAt(distance, lift);
            cam.LookDirection = ControllerModelFraming.Look;
            cam.UpDirection = ControllerModelFraming.Up;
            cam.FieldOfView = ControllerModelFraming.FieldOfView;
        }

        // ─────────────────────────────────────────────
        //  ViewModel binding
        // ─────────────────────────────────────────────

        public void Bind(PadViewModel vm)
        {
            if (_vm != null)
                _vm.PropertyChanged -= OnVmPropertyChanged;

            _vm = vm;

            if (_vm != null)
            {
                _frames.Wanted = true;
                _vm.PropertyChanged += OnVmPropertyChanged;
                EnsureModel();
                RebuildAnnotations();
            }
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // Model type change (or the pad's colorway selection)
            if (e.PropertyName == nameof(PadViewModel.OutputType)
                || e.PropertyName == nameof(PadViewModel.ProfileId)
                || e.PropertyName == nameof(PadViewModel.Model3DAppearances))
            {
                Dispatcher.Invoke(EnsureModel);
                return;
            }

            // Map All flash target change / recording finished
            if (e.PropertyName == nameof(PadViewModel.CurrentRecordingTarget))
            {
                Dispatcher.Invoke(() =>
                {
                    string target = _vm.CurrentRecordingTarget;
                    UpdateFlashTarget(target);
                    ShowArrowForTarget(target);
                });
                return;
            }

            // High-churn readout properties the 3D render never consumes
            // (gyro noise re-armed the full refresh every tick while the
            // preview was visible with a motion pad at rest).
            switch (e.PropertyName)
            {
                case nameof(PadViewModel.GyroLiveRatePitch):
                case nameof(PadViewModel.GyroLiveRateYaw):
                case nameof(PadViewModel.GyroLiveRateRoll):
                case nameof(PadViewModel.AccelLiveX):
                case nameof(PadViewModel.AccelLiveY):
                case nameof(PadViewModel.AccelLiveZ):
                    return;
            }

            // Any other controller state property marks dirty for the
            // next render frame.
            _dirty = true;
        }

        // ─────────────────────────────────────────────
        //  Model lifecycle
        // ─────────────────────────────────────────────

        private string _currentModelAppearance;
        // The controller and the pad's choice the picker shows.
        private (string Family, string Choice) _picker;
        // The shell the current model is painted with. A file the user
        // changed is read into another object, which paints the model anew.
        private ShellDefinition _currentShell;

        // The look being put together and the one that is ready, held until
        // the model holds it. A shell that gave none is not tried again.
        private ShellDefinition _preparing, _failedShell;
        private ShellLook _readyLook;

        private async void Prepare(string family, string appearance, ShellDefinition shell)
        {
            if (ReferenceEquals(_preparing, shell)) return;
            _preparing = shell;
            var look = await ShellLook.Prepare(family, appearance);
            // Another colorway was picked meanwhile, and its look comes next.
            if (!ReferenceEquals(_preparing, shell)) return;
            _preparing = null;
            _readyLook = look;
            if (look == null) _failedShell = shell;
            EnsureModel();
            _readyLook = null;
        }

        /// <summary>Lists the family's colorways with the pad's one picked.
        /// Picking one writes the pad's Model3DAppearances, whose
        /// PropertyChanged comes back to EnsureModel.</summary>
        private void UpdateAppearancePicker(string family)
        {
            _picker = (family, _vm.GetModelAppearance(family));
            Colorways.Show(family, ColorwayChoices.For(family), _picker.Choice);
        }

        private void OnCultureChanged() => Dispatcher.BeginInvoke(new Action(ShellsChanged));

        // The list raises it on whatever thread changed it.
        private void OnShellsChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(ShellsChanged));

        /// <summary>The user's colorways changed: the list is made again,
        /// and the model when it wears one that did.</summary>
        private void ShellsChanged()
        {
            if (_vm == null || _currentModel == null) return;
            EnsureModel();
            UpdateAppearancePicker(_picker.Family);
        }

        private void EnsureModel()
        {
            if (_vm == null) return;

            // Per-profile asset selection. DualSense profiles get the
            // DualSense mesh, the whole Xbox One/Elite/Series/Adaptive
            // family gets the Series mesh, DualShock and Xbox 360 fall
            // through unchanged.
            var (_, needed) = PadForge.Common.Input.HMaestroProfileCatalog.ResolveAssetFolders(
                _vm.ProfileId, _vm.OutputType);

            // The Series mesh is shared by profiles that do not all have
            // every control on it: it serves Xbox One / Elite / Adaptive too,
            // which have no Share button. Wire the borrowed-but-absent
            // control into the hover / click-to-record / highlight maps ONLY
            // for the profile that actually has it. The mesh draws either
            // way.
            bool wantExtraControls = ControllerModelBase.HasExtraControls(needed, _vm.ProfileId);

            // The pad's colorway, or the family's first when it has none or
            // one that cannot be shown.
            string chosen = _vm.GetModelAppearance(needed);
            string appearance = ControllerStill.FinishFor(needed, chosen);
            var shell = ShellCatalog.Usable(needed, appearance);
            if (_currentModel?.ModelFamily == needed && _currentModelExtraControlsEnabled == wantExtraControls
                && _currentModelAppearance == appearance && ReferenceEquals(_currentShell, shell))
            {
                // Another choice that is shown the same way, as a file that
                // is missing is, or a controller whose colorway was still
                // being made when the pad changed again.
                if (_picker != (needed, chosen)) UpdateAppearancePicker(needed);
                return;
            }

            // A shell nothing has shown yet is put together on a thread of
            // its own. The old model stays until it is ready. A shell that
            // cannot be put together leaves the family's first look, which
            // Create falls back to.
            if (shell != null && !ReferenceEquals(shell, _failedShell) && !ShellLook.IsReady(needed, appearance))
            {
                UpdateAppearancePicker(needed);
                Prepare(needed, appearance, shell);
                return;
            }

            // Model rebuild: drop retained per-thumb transform entries.
            // They key on the OUTGOING model's Model3DGroups, so without
            // this every profile/output switch leaked the old model's
            // transform graphs for the view's lifetime.
            _stickTransforms3D.Clear();
            _stickParts.Clear();
            _pickShapes.Clear();
            // Another model is drawn elsewhere even when its matrix comes
            // out the same, so the next frame says so (PickBoundsChanged).
            _lastToScreen = default;
            // The retained trigger angles key on the OUTGOING model the same
            // way, and they are passed by ref as the running state of the
            // smoothing. Left set, a switch carried the old model's pull angles
            // into the new one and the triggers rendered part-pressed at rest
            // until the next real input moved them.
            _triggerAngleLeft = 0f;
            _triggerAngleRight = 0f;

            // Clear arrow from old model before switching
            RemoveArrow();

            _currentModel?.Dispose();
            _currentModel = null;

            try
            {
                // Pass the flag so a borrowing profile gets inert meshes
                // (no hover / click / highlight) for controls it does not
                // have, while the owning profile wires them into the
                // click-to-record + highlight maps.
                _currentModel = ControllerModelBase.Create(needed, appearance, wantExtraControls);
                _currentModelExtraControlsEnabled = wantExtraControls;
                _currentModelAppearance = appearance;
                _currentShell = shell;
                UpdateAppearancePicker(needed);

                ModelVisual3D.Content = _currentModel.model3DGroup;
                // Update the per-model uniform scale on the existing
                // Transform3DGroup that ModelVisual3D.Transform points at.
                // Don't replace ModelVisual3D.Transform — that's the
                // rotation group used by left-drag turntable rotation; a
                // fresh ScaleTransform3D would un-wire the yaw/pitch
                // children and break rotation.
                double s = _currentModel.ModelScale;
                _modelScaleTransform.ScaleX = s;
                _modelScaleTransform.ScaleY = s;
                _modelScaleTransform.ScaleZ = s;

                // Vertical recenter from the freshly-loaded static bounds
                // (see the field note). Z only: X centers are ~0 on every
                // family, and Y (depth) only shifts apparent zoom.
                var mb = _currentModel.model3DGroup.Bounds;
                _modelRecenter.OffsetZ = ControllerModelFraming.RecenterZ(mb);
                // The outline the default camera fits, from the same
                // freshly loaded model under the placement just set.
                _modelOutline = ControllerModelFraming.Measure(
                    _currentModel.model3DGroup, ControllerModelFraming.Placement(mb, s));
                if (_cameraIsDefault) ApplyDefaultCamera();
                BuildTouchpadFingerVisuals();
                _dirty = true;
                RebuildAnnotations();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ControllerModelView] Failed to load 3D model: {ex}");
            }
        }

        // ─────────────────────────────────────────────
        //  Touchpad preview (PlayStation slots only)
        // ─────────────────────────────────────────────

        private void BuildTouchpadFingerVisuals()
        {
            // Tear down any visuals from a previous model.
            if (_touchpadFinger0Visual != null)
                ModelVisual3D.Children.Remove(_touchpadFinger0Visual);
            if (_touchpadFinger1Visual != null)
                ModelVisual3D.Children.Remove(_touchpadFinger1Visual);
            _touchpadFinger0Visual = _touchpadFinger1Visual = null;
            _touchpadFinger0Transform = _touchpadFinger1Transform = null;
            _touchpadHighlightMaterial = null;
            _touchpadCurrentlyHighlighted = false;

            if (_currentModel?.Touchpad == null) return;

            _touchpadHighlightMaterial = MakeTouchpadHighlight();

            (_touchpadFinger0Visual, _touchpadFinger0Transform) = CreateFingerSphere(
                Color.FromArgb(0xE6, 0xFF, 0x66, 0x00));   // orange — matches the 2D dot
            (_touchpadFinger1Visual, _touchpadFinger1Transform) = CreateFingerSphere(
                Color.FromArgb(0xE6, 0x00, 0x66, 0xFF));   // blue — matches the 2D dot

            ModelVisual3D.Children.Add(_touchpadFinger0Visual);
            ModelVisual3D.Children.Add(_touchpadFinger1Visual);
        }

        private static DiffuseMaterial MakeTouchpadHighlight()
        {
            var accent = ResolveAccentColor();
            // Fully opaque: the HC-era 0xC0 alpha let the interior geometry
            // (motors, shell backs) show through the pressed pad on the
            // hado meshes. Solid accent matches every other pressed button.
            return new DiffuseMaterial(
                new SolidColorBrush(Color.FromArgb(0xFF, accent.R, accent.G, accent.B)));
        }

        /// <summary>Makes the touchpad click's highlight again in the accent
        /// in force, and puts it on the touchpad while the click is held.</summary>
        private void RetintTouchpadHighlight()
        {
            if (_touchpadHighlightMaterial == null) return;
            _touchpadHighlightMaterial = MakeTouchpadHighlight();
            if (_touchpadCurrentlyHighlighted
                && _currentModel?.Touchpad?.Children.Count > 0
                && _currentModel.Touchpad.Children[0] is GeometryModel3D geo)
            {
                geo.Material = _touchpadHighlightMaterial;
                geo.BackMaterial = _touchpadHighlightMaterial;
            }
        }

        private static (ModelVisual3D visual, TranslateTransform3D transform) CreateFingerSphere(Color color)
        {
            var mb = new MeshBuilder();
            mb.AddSphere(new Point3D(0, 0, 0), 2.5, 12, 8);
            var material = new DiffuseMaterial(new SolidColorBrush(color));
            var geo = new GeometryModel3D(mb.ToMesh(), material) { BackMaterial = material };
            var transform = new TranslateTransform3D();
            var visual = new ModelVisual3D
            {
                Content = geo,
                Transform = transform,
            };
            // Hide initially — UpdateTouchpadPreview3D positions and shows the
            // visual only while the corresponding finger is down. We "hide" by
            // translating off-screen since ModelVisual3D has no Visibility.
            transform.OffsetY = -10000;
            return (visual, transform);
        }

        private static Color ResolveAccentColor()
        {
            try
            {
                var brush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                if (brush is SolidColorBrush scb) return scb.Color;
            }
            catch { }
            return Color.FromRgb(0x21, 0x96, 0xF3);
        }

        private void UpdateTouchpadPreview3D()
        {
            if (_currentModel?.Touchpad == null || _vm == null) return;

            // ── Click highlight: swap touchpad surface material ─────────
            // One-pad models only. A pad with two surfaces registers each
            // click as its own button (LeftTouchpadClick / RightTouchpadClick
            // on every Valve model), so those already light through the
            // button path, and swapping the material here as well would
            // fight it and light the LEFT pad for either click.
            bool clickPressed = _currentModel.TouchpadRight == null && _vm.TouchpadClickPressed;
            if (clickPressed != _touchpadCurrentlyHighlighted
                && _currentModel.Touchpad.Children.Count > 0
                && _currentModel.Touchpad.Children[0] is GeometryModel3D geo)
            {
                if (clickPressed && _touchpadHighlightMaterial != null)
                {
                    geo.Material = _touchpadHighlightMaterial;
                    geo.BackMaterial = _touchpadHighlightMaterial;
                    _touchpadCurrentlyHighlighted = true;
                }
                else if (_currentModel.DefaultMaterials.TryGetValue(_currentModel.Touchpad, out var defMat))
                {
                    geo.Material = defMat;
                    geo.BackMaterial = defMat;
                    _touchpadCurrentlyHighlighted = false;
                }
            }

            // ── Finger spheres: position ON the touchpad surface ────────
            // Each finger rides its OWN pad. On a two-pad model that is the
            // left pad and the right pad; on a one-pad model both surfaces
            // are the same face.
            PositionFingerSphere(_touchpadFinger0Transform, _vm.TouchpadFinger0Down,
                _vm.TouchpadFinger0X, _vm.TouchpadFinger0Y,
                _currentModel.TouchpadSurface0, _currentModel);
            PositionFingerSphere(_touchpadFinger1Transform, _vm.TouchpadFinger1Down,
                _vm.TouchpadFinger1X, _vm.TouchpadFinger1Y,
                _currentModel.TouchpadSurface1, _currentModel);
        }

        private static void PositionFingerSphere(
            TranslateTransform3D t, bool down, float normX, float normY,
            PadForge.Models3D.ControllerModelBase.TouchSurface surface,
            PadForge.Models3D.ControllerModelBase model)
        {
            if (t == null) return;
            if (surface.IsEmpty || !down)
            {
                // Park well off-screen so the sphere isn't visible / hit-testable.
                t.OffsetY = -10000;
                return;
            }

            // The pad's OWN plane, not the model's axes. Every Valve pad is
            // canted, the 2026's by 15 degrees and the 2015's by 19, so a
            // point placed on the world-aligned bounding box sits beside the
            // pad rather than on it and runs past its outline at the
            // corners. TouchSurface.At walks the face's own axes.
            //
            // The insets still crop: a mesh can carry more than the touch
            // area, and the DualSense's is the whole central front-face
            // panel, 9.7% wider each side than the pad it draws. Measured
            // faces need none, so every Valve model sets them to zero.
            double xi = model?.TouchpadXInsetFrac ?? 0.03;
            double zt = model?.TouchpadZTopInsetFrac ?? 0.12;
            double zb = model?.TouchpadZBottomInsetFrac ?? 0.12;

            double u = xi + normX * (1.0 - 2 * xi);
            double v = zt + normY * (1.0 - zt - zb);

            var p = surface.At(u, v, 1.5);
            t.OffsetX = p.X;
            t.OffsetY = p.Y;
            t.OffsetZ = p.Z;
        }

        // ─────────────────────────────────────────────
        //  Render-frame batched update
        // ─────────────────────────────────────────────

        private void OnRendering(object sender, EventArgs e)
        {
            // Retained-page guard: pages are eagerly instantiated and
            // visibility-toggled, so Loaded fires at startup even for hidden
            // pages and Unloaded never fires. Without this, a connected
            // device's 30Hz VM updates kept _dirty set and this handler
            // rebuilt the WHOLE WPF3D transform/material graph every frame
            // while completely invisible, burning the render thread on every
            // page of the app. _dirty stays set; the first visible frame
            // catches up.
            // Iconic gate: IsVisible stays TRUE while minimized.
            if (!IsVisible || PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;
            TrackWhereTheModelIsDrawn();
            if (!_dirty || _vm == null || _currentModel == null)
                return;
            _dirty = false;

            HighlightButtons();
            UpdateJoystick(
                _vm.RawThumbLX, _vm.RawThumbLY,
                _currentModel.LeftThumbRing, _currentModel.LeftThumb,
                _currentModel.JoystickRotationPointCenterLeftMillimeter,
                _currentModel.JoystickMaxAngleDeg);
            UpdateJoystick(
                _vm.RawThumbRX, _vm.RawThumbRY,
                _currentModel.RightThumbRing, _currentModel.RightThumb,
                _currentModel.JoystickRotationPointCenterRightMillimeter,
                _currentModel.JoystickMaxAngleDeg);
            UpdateTrigger(
                _vm.LeftTrigger,
                _currentModel.LeftShoulderTrigger,
                _currentModel.ShoulderTriggerRotationPointCenterLeftMillimeter,
                _currentModel.TriggerMaxAngleDeg,
                ref _triggerAngleLeft);
            UpdateTrigger(
                _vm.RightTrigger,
                _currentModel.RightShoulderTrigger,
                _currentModel.ShoulderTriggerRotationPointCenterRightMillimeter,
                _currentModel.TriggerMaxAngleDeg,
                ref _triggerAngleRight);
            UpdateTouchpadPreview3D();
            UpdateAnnotationChipLights();
        }

        // ─────────────────────────────────────────────
        //  Button highlighting (adapted from HC HighLightButtons)
        // ─────────────────────────────────────────────

        /// <summary>Every button role the preview drives, each with the
        /// reader that pulls its current state off the view model.
        ///
        /// <para>ONE table, because two hand-kept lists drifted and the
        /// drift shipped: the reader switch grew the Valve roles (Quick
        /// Access, the four rear buttons, the grips, the two pad clicks)
        /// while the array the press loop iterates did not, so those
        /// controls were read by nothing and never lit on any Valve model.
        /// Adding a role here now reaches both halves at once.</para></summary>
        private static readonly (string Name, Func<PadViewModel, bool> Read)[] ButtonReaders =
        {
            ("ButtonA", vm => vm.ButtonA),
            ("ButtonB", vm => vm.ButtonB),
            ("ButtonX", vm => vm.ButtonX),
            ("ButtonY", vm => vm.ButtonY),
            ("LeftShoulder", vm => vm.LeftShoulder),
            ("RightShoulder", vm => vm.RightShoulder),
            ("ButtonBack", vm => vm.ButtonBack),
            ("ButtonStart", vm => vm.ButtonStart),
            ("ButtonGuide", vm => vm.ButtonGuide),
            ("ButtonShare", vm => vm.ButtonShare),
            ("ButtonMute", vm => vm.ButtonMute),
            ("LeftFunction", vm => vm.LeftFunction),
            ("RightFunction", vm => vm.RightFunction),
            ("ButtonC", vm => vm.ButtonC),
            ("LeftPaddle", vm => vm.LeftPaddle),
            ("RightPaddle", vm => vm.RightPaddle),
            ("DPadUp", vm => vm.DPadUp),
            ("DPadDown", vm => vm.DPadDown),
            ("DPadLeft", vm => vm.DPadLeft),
            ("DPadRight", vm => vm.DPadRight),
            ("LeftThumbButton", vm => vm.LeftThumbButton),
            ("RightThumbButton", vm => vm.RightThumbButton),
            ("ButtonQuickAccess", vm => vm.ButtonQuickAccess),
            ("Paddle1", vm => vm.Paddle1),
            ("Paddle2", vm => vm.Paddle2),
            ("Paddle3", vm => vm.Paddle3),
            ("Paddle4", vm => vm.Paddle4),
            ("LeftGrip", vm => vm.LeftGrip),
            ("RightGrip", vm => vm.RightGrip),
            ("LeftTouchpadClick", vm => vm.LeftTouchpadClick),
            ("RightTouchpadClick", vm => vm.RightTouchpadClick),
        };

        /// <summary>The roles above, by name. Derived, never hand-listed.</summary>
        private static readonly string[] ButtonProperties =
            System.Linq.Enumerable.ToArray(
                System.Linq.Enumerable.Select(ButtonReaders, r => r.Name));

        private static readonly Dictionary<string, Func<PadViewModel, bool>> ButtonReaderByName =
            System.Linq.Enumerable.ToDictionary(ButtonReaders, r => r.Name, r => r.Read, StringComparer.Ordinal);

        /// <summary>Whether a role is one of the buttons this view reads,
        /// and whether that button is held on a controller now. A Home
        /// card's picture lights what this view lights, from this table.
        /// With no controller it answers only whether the role is read.</summary>
        internal static bool TryReadButton(PadViewModel vm, string role, out bool held)
        {
            held = false;
            if (role == null || !ButtonReaderByName.TryGetValue(role, out var read)) return false;
            held = vm != null && read(vm);
            return true;
        }

        /// <summary>The roles this view lights, in the order it lights
        /// them. A Home card's model tells what is held by one bit for each
        /// (<see cref="HeldButtons"/>).</summary>
        internal static IReadOnlyList<string> ButtonRoles => ButtonProperties;

        /// <summary>The buttons held on a controller now, one bit for each
        /// role of <see cref="ButtonRoles"/>, the first role the lowest
        /// bit. A Home card's model lights them as this view does.</summary>
        internal static ulong HeldButtons(PadViewModel vm)
        {
            ulong held = 0;
            if (vm == null) return held;
            for (int i = 0; i < ButtonReaders.Length; i++)
                if (ButtonReaders[i].Read(vm)) held |= 1UL << i;
            return held;
        }

        private void HighlightButtons()
        {
            // The hovered TARGET is owned by the hover highlight while the
            // cursor sits on it, across every one of its ButtonMap groups.
            // A stick's ring is never in that list, so hovering the click
            // leaves the ring dark.
            string hoverTarget = _hoverGroup != null
                && _currentModel.ClickMap.TryGetValue(_hoverGroup, out var ht) ? ht : null;

            foreach (var (prop, read) in ButtonReaders)
            {
                if (!_currentModel.ButtonMap.TryGetValue(prop, out var groups))
                    continue;

                bool pressed = _vm != null && read(_vm);
                if (prop == hoverTarget)
                    continue;

                foreach (var group in groups)
                {
                    if (group.Children.Count == 0 || group.Children[0] is not GeometryModel3D geo)
                        continue;
                    // Stick parts bypass the material-type guard: mid-
                    // deflection their material is the graded MaterialGroup
                    // and the press/restore pass must still own them. The
                    // bumpers now glow the same way, so a pressed one is a
                    // MaterialGroup too and would never be restored.
                    bool isStick = ReferenceEquals(group, _currentModel.LeftThumbRing)
                        || ReferenceEquals(group, _currentModel.RightThumbRing)
                        || ReferenceEquals(group, _currentModel.LeftThumb)
                        || ReferenceEquals(group, _currentModel.RightThumb)
                        || IsShoulderButtonGroup(group);
                    // Drive a group when its CURRENT material is one WE set:
                    // its registered default, or its registered highlight.
                    //
                    // This used to test `geo.Material is not DiffuseMaterial`,
                    // which was a proxy for "nothing else is animating this
                    // part" and silently excluded every part whose DEFAULT is
                    // not a plain DiffuseMaterial. The DualSense mic-mute
                    // button is exactly that: clear plastic over an LED, so
                    // its default runs through AddGloss and is a
                    // MaterialGroup. It hovered and it flashed while
                    // recording, because both take other paths, and it never
                    // lit on press (owner-reported). The stick and bumper
                    // escape hatch above exists for the same reason, one
                    // group at a time; this states the actual rule, so a
                    // future glossy or textured button is covered without
                    // being added to a list.
                    bool ours =
                        (_currentModel.DefaultMaterials.TryGetValue(group, out var curDef)
                            && ReferenceEquals(geo.Material, curDef))
                        || (_currentModel.HighlightMaterials.TryGetValue(group, out var curHl)
                            && ReferenceEquals(geo.Material, curHl));
                    if (!isStick && !ours)
                        continue;
                    if (group == _hoverGroup)
                        continue;

                    if (pressed && _currentModel.HighlightMaterials.TryGetValue(group, out var hlMat))
                    {
                        SetGroupHighlight(group, geo, hlMat);
                    }
                    else if (_currentModel.DefaultMaterials.TryGetValue(group, out var defMat))
                    {
                        geo.Material = defMat;
                        geo.BackMaterial = defMat;
                        RestoreRiderFlash(group, geo);
                    }
                }
            }
        }

        private bool GetButtonState(string prop)
            => _vm != null
            && ButtonReaderByName.TryGetValue(prop, out var read)
            && read(_vm);

        // ─────────────────────────────────────────────
        //  Joystick tilt (adapted from HC UpdateJoystick)
        // ─────────────────────────────────────────────

        /// <summary>The glow factor a touched stick top takes, on the scale
        /// deflection grades the cap by (1 is a click's full glow). The 2D
        /// preview's twin is ControllerModel2DView.StickTouchOpacity.</summary>
        internal const float StickTouchGlow = 0.4f;

        /// <summary>Every group one stick is made of, keyed by its ring.
        /// Built once per model, because the deflection path runs per dirty
        /// frame and must not allocate.</summary>
        private readonly Dictionary<Model3DGroup, Model3DGroup[]> _stickParts = new();

        /// <summary>The whole stick: its cap, its click mesh, and any other
        /// group registered to the same button.
        ///
        /// <para>Two groups is not the whole stick on every pad. The Steam
        /// Deck splits its into THREE, cap and capacitive barrel and collar,
        /// and driving only the cap and the collar left the barrel standing
        /// still in the middle while the rest of the stick leaned.</para></summary>
        private Model3DGroup[] StickParts(Model3DGroup thumbRing, Model3D thumb, string buttonRole)
        {
            if (_stickParts.TryGetValue(thumbRing, out var cached)) return cached;

            var parts = new List<Model3DGroup> { thumbRing };
            if (thumb is Model3DGroup tg && !ReferenceEquals(tg, thumbRing))
                parts.Add(tg);
            if (_currentModel.ButtonMap.TryGetValue(buttonRole, out var registered))
                foreach (var g in registered)
                    if (g != null && !parts.Contains(g))
                        parts.Add(g);

            cached = parts.ToArray();
            _stickParts[thumbRing] = cached;
            return cached;
        }

        private void UpdateJoystick(
            short rawX, short rawY,
            Model3DGroup thumbRing, Model3D thumb,
            Vector3D rotationPoint, float maxAngleDeg)
        {
            if (thumbRing == null) return;

            float normX = rawX / (float)short.MaxValue;
            float normY = rawY / (float)short.MaxValue;

            // Gradient highlight on the whole cap head: every geometry in
            // the ring group (the cap AND its knurl decal riders) grades
            // with deflection so the head glows as one piece.
            // The stick BUTTON's highlight owns the ring while pressed,
            // hovered, or flashing (whole-stick glow at factor 1); this
            // per-frame pass must not stomp it back to rest.
            string btnProp = ReferenceEquals(thumbRing, _currentModel.LeftThumbRing)
                ? "LeftThumbButton" : "RightThumbButton";
            bool buttonOwned = GetButtonState(btnProp)
                || (_hoverGroup != null
                    && _currentModel.ClickMap.TryGetValue(_hoverGroup, out var hovT)
                    && hovT == btnProp)
                || _flashTarget == btnProp;
            if (!buttonOwned)
            {
                // The glow's own dead zone (ModelGlow.StickGlowsFrom). A
                // Home card's model grades its caps by the same rule.
                bool moved = Math.Abs(normX) > ModelGlow.StickGlowsFrom
                    || Math.Abs(normY) > ModelGlow.StickGlowsFrom;
                float factor = Math.Max(Math.Abs(normX), Math.Abs(normY));
                // A finger on the capacitive top (Steam Deck, 2026 Steam
                // Controller) glows the cap faintly, below a click's full
                // glow, so a touch reads as a touch.
                bool touched = _vm != null && (btnProp == "LeftThumbButton"
                    ? _vm.LeftStickTouch : _vm.RightStickTouch);
                if (touched)
                {
                    moved = true;
                    factor = Math.Max(factor, StickTouchGlow);
                }
                void Grade(Model3DGroup grp)
                {
                    _currentModel.DefaultMaterials.TryGetValue(grp, out var defMat);
                    _currentModel.HighlightMaterials.TryGetValue(grp, out var hlMat);
                    foreach (var child in grp.Children)
                    {
                        if (child is not GeometryModel3D g2) continue;
                        if (moved && defMat != null && hlMat != null)
                            g2.Material = ModelGlow.GradientHighlight(g2,
                                ModelGlow.RiderDefault(g2), hlMat, factor,
                                _currentModel.RiderDecals.Contains(g2));
                        else if (ModelGlow.TryRiderDefault(g2, out var d0))
                            g2.Material = d0;
                    }
                }
                // Deflection glow covers the cap and whatever the BUTTON
                // lights, which is not always everything the tilt moves: a
                // base that the cap is wider than shows only a sliver, and
                // lighting it reads as a plate with the stick stuck through
                // it (the Steam Deck's bulb). The model decides by what it
                // puts in ButtonMap.
                Grade(thumbRing);
                if (_currentModel.ButtonMap.TryGetValue(btnProp, out var lit))
                    foreach (var part in lit)
                        if (part != null && !ReferenceEquals(part, thumbRing))
                            Grade(part);
            }

            // Rotation, by the rule a Home card's model moves by.
            var (angleX, angleY) = ControllerPose.StickAngles(rawX, rawY, maxAngleDeg);

            // Retained per-stick transform: allocating the 5-object
            // transform graph per dirty frame was pure churn. Mutate the
            // two angles instead; skip when unchanged.
            if (!_stickTransforms3D.TryGetValue(thumbRing, out var st))
            {
                var ax = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0);
                var ay = new AxisAngleRotation3D(new Vector3D(1, 0, 0), 0);
                var group = new Transform3DGroup();
                group.Children.Add(new RotateTransform3D(ax,
                    new Point3D(rotationPoint.X, rotationPoint.Y, rotationPoint.Z)));
                group.Children.Add(new RotateTransform3D(ay,
                    new Point3D(rotationPoint.X, rotationPoint.Y, rotationPoint.Z)));
                st = (group, ax, ay, float.NaN, float.NaN);
                _stickTransforms3D[thumbRing] = st;
                foreach (var part in StickParts(thumbRing, thumb, btnProp))
                    part.Transform = group;
            }
            if (st.lastX != angleX || st.lastY != angleY)
            {
                st.ax.Angle = angleX;
                st.ay.Angle = angleY;
                _stickTransforms3D[thumbRing] = (st.group, st.ax, st.ay, angleX, angleY);
                // Reassert in case the model was rebuilt around the cache.
                if (!ReferenceEquals(thumbRing.Transform, st.group))
                {
                    foreach (var part in StickParts(thumbRing, thumb, btnProp))
                        part.Transform = st.group;
                }
            }
        }

        private readonly System.Collections.Generic.Dictionary<Model3DGroup,
            (Transform3DGroup group, AxisAngleRotation3D ax, AxisAngleRotation3D ay, float lastX, float lastY)>
            _stickTransforms3D = new();

        // ─────────────────────────────────────────────
        //  Trigger rotation + gradient (adapted from HC UpdateShoulderButtons)
        // ─────────────────────────────────────────────

        private void UpdateTrigger(
            double triggerNorm,
            Model3DGroup triggerModel,
            Vector3D rotationPoint,
            float maxAngleDeg,
            ref float prevAngle)
        {
            if (triggerModel == null) return;
            // The hovered trigger is owned by the hover highlight (#175
            // hover-hold fix, trigger sibling of the button-loop skip).
            if (triggerModel == _hoverGroup) return;

            float value = (float)triggerNorm;

            // Gradient color across the whole trigger (its geometry and
            // the label decal riders) so the pull glow covers the part.
            {
                _currentModel.DefaultMaterials.TryGetValue(triggerModel, out var defMat);
                _currentModel.HighlightMaterials.TryGetValue(triggerModel, out var hlMat);
                foreach (var child in triggerModel.Children)
                {
                    if (child is not GeometryModel3D g2) continue;
                    // The glow's own dead zone (ModelGlow.TriggerGlowsFrom).
                    if (value > ModelGlow.TriggerGlowsFrom && defMat != null && hlMat != null)
                        g2.Material = ModelGlow.GradientHighlight(g2,
                            ModelGlow.RiderDefault(g2), hlMat, value,
                            _currentModel.RiderDecals.Contains(g2));
                    else if (ModelGlow.TryRiderDefault(g2, out var d0))
                        g2.Material = d0;
                }
            }

            // Rotation, by the rule a Home card's model moves by.
            float angle = ControllerPose.TriggerAngle(triggerNorm, maxAngleDeg);
            if (Math.Abs(angle - prevAngle) < 0.01f) return;
            prevAngle = angle;

            var rot = new RotateTransform3D(
                new AxisAngleRotation3D(new Vector3D(1, 0, 0), angle),
                new Point3D(rotationPoint.X, rotationPoint.Y, rotationPoint.Z));
            triggerModel.Transform = rot;
        }

        // ─────────────────────────────────────────────
        //  Click-to-record hit testing
        // ─────────────────────────────────────────────

        private void Viewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _leftMouseActive = true;
            _leftDragStart = e.GetPosition(ModelViewPort);
            _isLeftDragging = false;
            _rightDragLast = _leftDragStart;
            Mouse.Capture(ModelViewPort, CaptureMode.SubTree);
            e.Handled = true;
        }

        private void Viewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool wasDragging = _isLeftDragging;
            _isLeftDragging = false;
            _leftMouseActive = false;
            Mouse.Capture(null);
            SetAnnotationsDragHidden(false);

            if (wasDragging)
            {
                // Was a drag — just end rotation, no hit-test.
                e.Handled = true;
                return;
            }
            if (_currentModel == null) return;

            var pos = e.GetPosition(ModelViewPort);
            var hits = Viewport3DHelper.FindHits(ModelViewPort.Viewport, pos);

            foreach (var hit in hits)
            {
                if (hit.Model is not GeometryModel3D hitGeo)
                    continue;

                if (TryResolveQuadrantHit(hitGeo, hit.Position, out string stickAxis))
                {
                    ControllerElementRecordRequested?.Invoke(this, stickAxis);
                    e.Handled = true;
                    return;
                }

                foreach (var kv in _currentModel.ClickMap)
                {
                    if (kv.Key.Children.Contains(hitGeo))
                    {
                        ControllerElementRecordRequested?.Invoke(this, kv.Value);
                        e.Handled = true;
                        return;
                    }
                }
            }
        }

        // ─────────────────────────────────────────────
        //  Model rotation (right-drag turntable)
        // ─────────────────────────────────────────────

        private void Viewport_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isRightDragging = true;
            SetAnnotationsDragHidden(true);
            _rightDragLast = e.GetPosition(ModelViewPort);
            Mouse.Capture(ModelViewPort, CaptureMode.SubTree);
            e.Handled = true;
        }

        private void Viewport_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isRightDragging)
            {
                _isRightDragging = false;
                Mouse.Capture(null);
                SetAnnotationsDragHidden(false);
                e.Handled = true;
            }
        }

        /// <summary>Preview handler for left-drag rotation, right-drag pan + hover highlighting.</summary>
        private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            // Promote left-button hold to drag once past threshold
            if (_leftMouseActive && !_isLeftDragging && e.LeftButton == MouseButtonState.Pressed)
            {
                var pos = e.GetPosition(ModelViewPort);
                double ddx = pos.X - _leftDragStart.X;
                double ddy = pos.Y - _leftDragStart.Y;
                if (ddx * ddx + ddy * ddy > DragThreshold * DragThreshold)
                {
                    _isLeftDragging = true;
                    SetAnnotationsDragHidden(true);
                }
            }

            if (_isLeftDragging)
            {
                var p = e.GetPosition(ModelViewPort);
                double dx = p.X - _rightDragLast.X;
                double dy = p.Y - _rightDragLast.Y;
                _rightDragLast = p;

                _modelYaw += dx * 0.5;
                _modelPitch = Math.Clamp(_modelPitch + dy * 0.5, -60, 60);

                _yawRotation.Angle = _modelYaw;
                _pitchRotation.Angle = _modelPitch;
                e.Handled = true;
                return;
            }

            if (_isRightDragging)
            {
                var p = e.GetPosition(ModelViewPort);
                double dx = p.X - _rightDragLast.X;
                double dy = p.Y - _rightDragLast.Y;
                _rightDragLast = p;

                if (ModelViewPort.Camera is PerspectiveCamera cam && (Math.Abs(dx) > 0.1 || Math.Abs(dy) > 0.1))
                {
                    var look = cam.LookDirection;
                    look.Normalize();
                    var up = cam.UpDirection;
                    up.Normalize();
                    var right = Vector3D.CrossProduct(look, up);
                    right.Normalize();
                    var trueUp = Vector3D.CrossProduct(right, look);
                    trueUp.Normalize();

                    double panScale = 0.5;
                    cam.Position = new Point3D(
                        cam.Position.X - right.X * dx * panScale + trueUp.X * dy * panScale,
                        cam.Position.Y - right.Y * dx * panScale + trueUp.Y * dy * panScale,
                        cam.Position.Z - right.Z * dx * panScale + trueUp.Z * dy * panScale);
                    _cameraIsDefault = false;
                }
                e.Handled = true;
                return;
            }

            // Hover highlighting (no button held)
            UpdateHoverHighlight(e);
        }

        // ─────────────────────────────────────────────
        //  Mouse wheel zoom (replaces HelixToolkit zoom)
        // ─────────────────────────────────────────────

        private void Viewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (ModelViewPort.Camera is PerspectiveCamera cam)
            {
                var look = cam.LookDirection;
                look.Normalize();
                double zoomDelta = e.Delta * 0.05;
                cam.Position = new Point3D(
                    cam.Position.X + look.X * zoomDelta,
                    cam.Position.Y + look.Y * zoomDelta,
                    cam.Position.Z + look.Z * zoomDelta);
                _cameraIsDefault = false;
                e.Handled = true;
                ReprojectAnnotations();
            }
        }

        // ─────────────────────────────────────────────
        //  Touch rotation (single-finger drag)
        // ─────────────────────────────────────────────

        private void Viewport_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            if (_touchDragId == null)
            {
                // First finger — start rotation tracking.
                _touchDragId = e.TouchDevice.Id;
                _rightDragLast = e.GetTouchPoint(this).Position;
                e.TouchDevice.Capture(this);
                SetAnnotationsDragHidden(true);
                e.Handled = true;
            }
            else if (_touchSecondId == null && e.TouchDevice.Id != _touchDragId)
            {
                // Second finger — start pinch-to-zoom + pan.
                _touchSecondId = e.TouchDevice.Id;
                _touchSecondLast = e.GetTouchPoint(this).Position;
                _pinchStartDist = Distance(_rightDragLast, _touchSecondLast);
                _pinchMidpoint = Midpoint(_rightDragLast, _touchSecondLast);
                e.TouchDevice.Capture(this);
                e.Handled = true;
            }
        }

        private void Viewport_PreviewTouchMove(object sender, TouchEventArgs e)
        {
            var pos = e.GetTouchPoint(this).Position;

            if (_touchSecondId != null)
            {
                // Two fingers down — pinch-to-zoom mode.
                if (e.TouchDevice.Id == _touchDragId.Value)
                    _rightDragLast = pos;
                else if (e.TouchDevice.Id == _touchSecondId.Value)
                    _touchSecondLast = pos;
                else
                    return;

                double dist = Distance(_rightDragLast, _touchSecondLast);
                var mid = Midpoint(_rightDragLast, _touchSecondLast);
                if (ModelViewPort.Camera is PerspectiveCamera cam)
                {
                    // Two fingers zoom and pan the camera.
                    _cameraIsDefault = false;
                    // Zoom by moving camera along look direction.
                    if (_pinchStartDist > 1)
                    {
                        double scale = dist / _pinchStartDist;
                        double zoomDelta = (scale - 1.0) * 50;
                        var look = cam.LookDirection;
                        look.Normalize();
                        cam.Position = new System.Windows.Media.Media3D.Point3D(
                            cam.Position.X + look.X * zoomDelta,
                            cam.Position.Y + look.Y * zoomDelta,
                            cam.Position.Z + look.Z * zoomDelta);
                    }

                    // Pan by moving camera perpendicular to look direction.
                    double panDx = mid.X - _pinchMidpoint.X;
                    double panDy = mid.Y - _pinchMidpoint.Y;
                    if (Math.Abs(panDx) > 0.5 || Math.Abs(panDy) > 0.5)
                    {
                        var look2 = cam.LookDirection;
                        look2.Normalize();
                        var up = cam.UpDirection;
                        up.Normalize();
                        var right = System.Windows.Media.Media3D.Vector3D.CrossProduct(look2, up);
                        right.Normalize();
                        var trueUp = System.Windows.Media.Media3D.Vector3D.CrossProduct(right, look2);
                        trueUp.Normalize();

                        double panScale = 0.5;
                        cam.Position = new System.Windows.Media.Media3D.Point3D(
                            cam.Position.X - right.X * panDx * panScale + trueUp.X * panDy * panScale,
                            cam.Position.Y - right.Y * panDx * panScale + trueUp.Y * panDy * panScale,
                            cam.Position.Z - right.Z * panDx * panScale + trueUp.Z * panDy * panScale);
                    }
                }
                _pinchStartDist = dist;
                _pinchMidpoint = mid;
                e.Handled = true;
            }
            else if (e.TouchDevice.Id == _touchDragId)
            {
                // Single finger — rotation.
                double dx = pos.X - _rightDragLast.X;
                double dy = pos.Y - _rightDragLast.Y;
                _rightDragLast = pos;

                _modelYaw += dx * 0.5;
                _modelPitch = Math.Clamp(_modelPitch + dy * 0.5, -60, 60);

                _yawRotation.Angle = _modelYaw;
                _pitchRotation.Angle = _modelPitch;
                e.Handled = true;
            }
        }

        private void Viewport_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            if (_touchSecondId != null && e.TouchDevice.Id == _touchSecondId.Value)
            {
                // Second finger lifted — return to single-finger rotation.
                _touchSecondId = null;
                e.TouchDevice.Capture(null);
                e.Handled = true;
            }
            else if (_touchDragId != null && e.TouchDevice.Id == _touchDragId.Value)
            {
                if (_touchSecondId != null)
                {
                    // First finger lifted while second still down — promote second to primary.
                    _touchDragId = _touchSecondId;
                    _rightDragLast = _touchSecondLast;
                    _touchSecondId = null;
                }
                else
                {
                    _touchDragId = null;
                    SetAnnotationsDragHidden(false);
                }
                e.TouchDevice.Capture(null);
                e.Handled = true;
            }
        }

        private static double Distance(Point a, Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static Point Midpoint(Point a, Point b)
            => new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);

        // ─────────────────────────────────────────────
        //  Hover highlighting
        // ─────────────────────────────────────────────

        private void UpdateHoverHighlight(MouseEventArgs e)
        {
            if (_currentModel == null) return;

            var hoverPos = e.GetPosition(ModelViewPort);
            var hits = Viewport3DHelper.FindHits(ModelViewPort.Viewport, hoverPos);

            foreach (var hit in hits)
            {
                if (hit.Model is not GeometryModel3D hitGeo)
                    continue;

                // Check quadrant surfaces (stick caps, the 2015 pads)
                if (TryResolveQuadrantHit(hitGeo, hit.Position, out string quadrant))
                {
                    // Same quadrant as before — nothing to do
                    if (quadrant == _hoverQuadrant) return;
                    ClearHover();
                    _hoverQuadrant = quadrant;

                    // Show a hover quadrant wedge
                    ShowHoverQuadrant(quadrant);
                    ModelViewPort.Cursor = Cursors.Hand;
                    return;
                }

                // Check ClickMap (buttons, triggers)
                foreach (var kv in _currentModel.ClickMap)
                {
                    if (kv.Key.Children.Contains(hitGeo))
                    {
                        if (_hoverGroup == kv.Key) return; // Same group
                        ClearHover();
                        _hoverGroup = kv.Key;
                        ApplyHoverHighlight(kv.Key);
                        ModelViewPort.Cursor = Cursors.Hand;
                        return;
                    }
                }
            }

            // Mouse is over the model but not on a mappable element
            ClearHover();
        }

        private void Viewport_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_isRightDragging || _isLeftDragging)
            {
                _isRightDragging = false;
                _isLeftDragging = false;
                Mouse.Capture(null);
                SetAnnotationsDragHidden(false);
            }
            // End the left gesture outright. Leaving this set meant that
            // re-entering with the button still held re-promoted to dragging
            // against the ORIGINAL press point, which is always past the
            // threshold, and then rotated by p - _rightDragLast, a stale
            // position from the moment of exit. The model snapped by the
            // whole exit-to-re-entry cursor distance. Capture is already
            // released above, so the gesture really is over.
            _leftMouseActive = false;
            ClearHover();
        }

        private void ApplyHoverHighlight(Model3DGroup group)
        {
            if (_currentModel == null) return;
            foreach (var g in ResolveTargetGroups(group))
            {
                if (g.Children.Count == 0 || g.Children[0] is not GeometryModel3D geo)
                    continue;
                if (_currentModel.HighlightMaterials.TryGetValue(g, out var hlMat))
                    SetGroupHighlight(g, geo, hlMat);
            }
        }

        /// <summary>All groups that light up with the given group's click
        /// target: that target's ButtonMap list (a multi-mesh button, or a
        /// stick's click mesh plus the Steam Deck's stem). A stick's ring is
        /// never among them. Falls back to just the group itself.</summary>
        private List<Model3DGroup> ResolveTargetGroups(Model3DGroup group)
        {
            if (_currentModel.ClickMap.TryGetValue(group, out var target)
                && _currentModel.ButtonMap.TryGetValue(target, out var list)
                && list.Contains(group))
                return list;
            return new List<Model3DGroup> { group };
        }

        private void RestoreHoverGroup(Model3DGroup group)
        {
            // _currentModel goes null when the slot's OutputType swaps to
            // a non-3D preview (KBM / MIDI) but _hoverGroup can linger from
            // the previous viewport's last hover. The next mouse-leave fires
            // ClearHover → RestoreHoverGroup with that stale group reference,
            // and the material dictionary lookup NRE'd at line 979 before
            // this guard. Treat "no current model" as "nothing to restore."
            if (_currentModel == null) return;
            if (group == null) return;

            foreach (var g in ResolveTargetGroups(group))
            {
                if (g.Children.Count == 0 || g.Children[0] is not GeometryModel3D geo)
                    continue;

                // Don't restore if this group is currently being flash-animated
                if (_flashTarget != null)
                {
                    var flashGroups = ResolveFlashGroups(_flashTarget);
                    if (flashGroups != null && flashGroups.Contains(g))
                        continue;
                }

                if (_currentModel.DefaultMaterials.TryGetValue(g, out var defMat))
                {
                    geo.Material = defMat;
                    geo.BackMaterial = defMat;
                }
                RestoreRiderFlash(g, geo);
            }
        }

        private void ShowHoverQuadrant(string target)
        {
            RemoveHoverQuadrant();

            if (_currentModel == null) return;

            if (!TryFindQuadrantSurface(target, out var ring, out bool isX, out bool isNeg))
                return;

            // Anchor the quadrant wedge on the visible ring mesh's centroid,
            // not the deflection rotation pivot. Same reason as the click-
            // detection fix: those two points can be several mm apart on
            // models like DualSense (left ring centroid X=-33.25, rotation
            // pivot X=-30.34), and the wedge geometry winds up askew if
            // built from the pivot.
            var center = MeshCentroid(ring);

            var quadrantMesh = BuildClippedQuadrantMesh(ring, center, isX, isNeg);
            if (quadrantMesh.Positions.Count == 0) return;

            var accentColor = Color.FromRgb(0x21, 0x96, 0xF3);
            try
            {
                var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                if (accentBrush is SolidColorBrush scb) accentColor = scb.Color;
            }
            catch { }

            var color = Color.FromArgb(120, accentColor.R, accentColor.G, accentColor.B);
            var material = new DiffuseMaterial(new SolidColorBrush(color));
            var quadrantGeo = new GeometryModel3D(quadrantMesh, material) { BackMaterial = material };
            _hoverQuadrantVisual = new ModelVisual3D { Content = quadrantGeo };
            ModelVisual3D.Children.Add(_hoverQuadrantVisual);
        }

        private void RemoveHoverQuadrant()
        {
            if (_hoverQuadrantVisual != null)
            {
                ModelVisual3D.Children.Remove(_hoverQuadrantVisual);
                _hoverQuadrantVisual = null;
            }
        }

        private void ClearHover()
        {
            if (_hoverGroup != null)
            {
                RestoreHoverGroup(_hoverGroup);
                _hoverGroup = null;
            }
            if (_hoverQuadrant != null)
            {
                RemoveHoverQuadrant();
                _hoverQuadrant = null;
            }
            ModelViewPort.Cursor = Cursors.Arrow;
        }

        /// <summary>Resolves a hit on a quadrant surface to the direction
        /// target under the cursor. Anchored on the visible mesh's centroid,
        /// never on JoystickRotationPointCenter*: the rotation pivot is where
        /// the stick tilts FROM, not the middle of what the user sees, and on
        /// the DualSense those are 2.9 mm apart, which skewed the up and down
        /// quadrants by about 10 degrees.</summary>
        private bool TryResolveQuadrantHit(GeometryModel3D hitGeo, Point3D hitPos, out string target)
        {
            target = null;
            if (_currentModel == null) return false;

            // Model-local, so the quadrants stay put while the model turns.
            var localHitPos = TransformToLocal(hitPos);

            foreach (var kv in _currentModel.QuadrantMap)
            {
                if (!kv.Key.Children.Contains(hitGeo)) continue;

                // A surface that is also a click target keeps a click zone in
                // the middle. One that is only quadrants (an ordinary stick
                // cap) is directions edge to edge, as it has always been.
                if (_currentModel.ClickMap.ContainsKey(kv.Key)
                    && !IsOuterCapHit(kv.Key, localHitPos))
                    return false;

                var center = MeshCentroid(kv.Key);
                target = kv.Value[QuadrantSlot(localHitPos, center)];
                return !string.IsNullOrEmpty(target);
            }
            return false;
        }

        /// <summary>Which of the four quadrant slots a point falls in:
        /// 0 up, 1 down, 2 left, 3 right.
        /// Model coords: X = left/right, Z = up/down the face.</summary>
        private static int QuadrantSlot(Point3D hitPos, Vector3D center)
        {
            double dx = hitPos.X - center.X;
            double dz = hitPos.Z - center.Z;
            if (Math.Abs(dx) > Math.Abs(dz)) return dx >= 0 ? 3 : 2;
            return dz >= 0 ? 0 : 1;
        }

        /// <summary>The surface carrying a direction target, and the wedge
        /// direction for it. Every overlay that draws on a direction (the
        /// hover wedge, the recording ring, the arrow) and the flash resolver
        /// ask this, so a pad that carries directions is served by the same
        /// code the sticks are.</summary>
        private bool TryFindQuadrantSurface(string target, out Model3DGroup surface, out bool isX, out bool isNeg)
        {
            surface = null; isX = false; isNeg = false;
            if (_currentModel == null || string.IsNullOrEmpty(target)) return false;
            foreach (var kv in _currentModel.QuadrantMap)
            {
                int slot = System.Array.IndexOf(kv.Value, target);
                if (slot < 0) continue;
                surface = kv.Key;
                isX = slot >= 2;                    // 2 left, 3 right
                isNeg = slot == 0 || slot == 2;     // up and left
                return true;
            }
            return false;
        }

        /// <summary>True when a hit on a ring-less stick head lands on its
        /// OUTER half, measured in the X/Z plane the quadrant math uses.
        /// Half the head's radius leaves a comfortable click zone in the
        /// middle while every edge reads as a direction.</summary>
        private static bool IsOuterCapHit(Model3DGroup cap, Point3D localHitPos)
        {
            var b = cap.Bounds;
            if (b.IsEmpty) return false;
            double rx = b.SizeX / 2.0, rz = b.SizeZ / 2.0;
            if (rx <= 0 || rz <= 0) return false;
            double nx = (localHitPos.X - (b.X + rx)) / rx;
            double nz = (localHitPos.Z - (b.Z + rz)) / rz;
            return nx * nx + nz * nz > 0.25;
        }

        /// <summary>Bounding-box centroid of a Model3DGroup in its own local
        /// coordinate system. Used to anchor click-quadrant detection on the
        /// visible mesh rather than a rotation pivot that may sit off-center.</summary>
        private static Vector3D MeshCentroid(Model3DGroup group)
        {
            var b = group.Bounds;
            return new Vector3D(b.X + b.SizeX / 2.0, b.Y + b.SizeY / 2.0, b.Z + b.SizeZ / 2.0);
        }

        /// <summary>
        /// Transforms a world-space point back to model-local space by applying
        /// the inverse of the model rotation transform.
        /// </summary>
        private Point3D TransformToLocal(Point3D worldPoint)
        {
            var transform = ModelVisual3D.Transform;
            if (transform == null || transform == Transform3D.Identity)
                return worldPoint;

            var inverse = transform.Value;
            if (!inverse.HasInverse)
                return worldPoint;

            inverse.Invert();
            return inverse.Transform(worldPoint);
        }

        /// <summary>
        /// Creates a flat rectangular arrow (box shaft + triangular prism head).
        /// Arrow points along +X/-X (isX) or +Z/-Z (!isX).
        /// For X axis: neg=false → +X (right), neg=true → -X (left).
        /// For Y axis: neg=false → -Z (down), neg=true → +Z (up).
        /// Y is flipped because NegateAxis in Step 3 inverts the output.
        /// </summary>
        private static GeometryModel3D CreateFlatArrow(Point3D center, bool isX, bool negative, Color color)
        {
            double sign;
            if (isX)
                sign = negative ? -1 : 1;
            else
                // Y visual: pos descriptor → down (-Z), neg descriptor → up (+Z)
                sign = negative ? 1 : -1;
            var dir = isX ? new Vector3D(sign, 0, 0) : new Vector3D(0, 0, sign);
            var perp = isX ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);
            var depthDir = new Vector3D(0, 1, 0);

            double shaftHalfLen = 6.0;
            double headLen = 6.0;
            double shaftW = 2.0;
            double headHalfW = 3.0;
            double depth = 2.0;
            double halfDepth = depth / 2;

            var mb = new MeshBuilder();

            // Shaft: axis-aligned box
            if (isX)
                mb.AddBox(center, shaftHalfLen * 2, depth, shaftW);
            else
                mb.AddBox(center, shaftW, depth, shaftHalfLen * 2);

            // Head: triangular prism extending from shaft end to tip
            var headBase = center + dir * shaftHalfLen;
            var tip = center + dir * (shaftHalfLen + headLen);

            // Front face vertices (Y = -halfDepth, toward camera)
            var h0f = headBase - perp * headHalfW - depthDir * halfDepth;
            var h1f = tip - depthDir * halfDepth;
            var h2f = headBase + perp * headHalfW - depthDir * halfDepth;

            // Back face vertices (Y = +halfDepth)
            var h0b = headBase - perp * headHalfW + depthDir * halfDepth;
            var h1b = tip + depthDir * halfDepth;
            var h2b = headBase + perp * headHalfW + depthDir * halfDepth;

            // Front and back triangles
            mb.AddTriangle(h0f, h1f, h2f);
            mb.AddTriangle(h2b, h1b, h0b);

            // Side quads
            mb.AddQuad(h0f, h0b, h1b, h1f);
            mb.AddQuad(h1f, h1b, h2b, h2f);
            mb.AddQuad(h2f, h2b, h0b, h0f);

            var mesh = mb.ToMesh();
            var material = new DiffuseMaterial(new SolidColorBrush(color));
            return new GeometryModel3D(mesh, material) { BackMaterial = material };
        }

        /// <summary>
        /// Shows a guidance arrow for axis recording targets (Map All, auto-prompt, or click).
        /// Non-axis targets just remove any existing arrow.
        /// </summary>
        private void ShowArrowForTarget(string target)
        {
            RemoveArrow();

            if (_currentModel == null || string.IsNullOrEmpty(target))
                return;

            // Nintendo slots record raw grid names; translate like the
            // flash path so the stick-axis checks below can match.
            if (target.StartsWith("Raw", StringComparison.Ordinal))
            {
                target = Models2D.NintendoPreviewMap.ToPreview(target, _vm?.ProfileId);
                if (string.IsNullOrEmpty(target)) return;
            }

            // Anchored on the visible mesh so the arrow sits over the control
            // the user sees, not on a deflection pivot that can be offset
            // (the DualSense's is 2.9 mm right of its ring center). Any
            // surface that carries directions gets one, sticks and the 2015
            // Steam Controller's two pads alike.
            if (!TryFindQuadrantSurface(target, out var ring, out bool isX, out bool isNeg))
                return;
            Vector3D center = MeshCentroid(ring);

            // Place arrow at stick center, floating well in front of the model surface.
            // Rotation center Y is inside the body (~-6); use a large offset to ensure
            // the arrow is clearly visible in front of the controller model.
            var arrowCenter = new Point3D(center.X, center.Y - 25, center.Z);

            var accentColor = Color.FromRgb(0x21, 0x96, 0xF3);
            try
            {
                var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                if (accentBrush is SolidColorBrush scb) accentColor = scb.Color;
            }
            catch { }

            var arrowGeo = CreateFlatArrow(arrowCenter, isX, isNeg, accentColor);
            _arrowVisual = new ModelVisual3D { Content = arrowGeo };
            ModelVisual3D.Children.Add(_arrowVisual);
        }

        private void RemoveArrow()
        {
            if (_arrowVisual != null)
            {
                ModelVisual3D.Children.Remove(_arrowVisual);
                _arrowVisual = null;
            }
        }

        // ─────────────────────────────────────────────
        //  Quadrant highlight (flashing wedge on stick ring)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Builds a quadrant overlay from the stick ring's actual mesh triangles.
        /// Uses Sutherland-Hodgman clipping for clean diagonal edges and
        /// geometric torus-outward offset for reliable z-fighting prevention.
        /// </summary>
        private void ShowQuadrantRingOverlay(string target)
        {
            RemoveQuadrantRing();

            if (_currentModel == null || string.IsNullOrEmpty(target))
                return;

            if (!TryFindQuadrantSurface(target, out var ring, out bool isX, out bool isNeg))
                return;

            // Visible-mesh centroid, same reason as ShowHoverQuadrant.
            var center = MeshCentroid(ring);

            var quadrantMesh = BuildClippedQuadrantMesh(ring, center, isX, isNeg);
            if (quadrantMesh.Positions.Count == 0) return;

            var accentColor = Color.FromRgb(0x21, 0x96, 0xF3);
            try
            {
                var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                if (accentBrush is SolidColorBrush scb) accentColor = scb.Color;
            }
            catch { }

            var color = Color.FromArgb(200, accentColor.R, accentColor.G, accentColor.B);
            _quadrantRingMaterial = new DiffuseMaterial(new SolidColorBrush(color));
            var quadrantGeo = new GeometryModel3D(quadrantMesh, _quadrantRingMaterial)
            {
                BackMaterial = _quadrantRingMaterial
            };
            _quadrantRingVisual = new ModelVisual3D { Content = quadrantGeo };
            ModelVisual3D.Children.Add(_quadrantRingVisual);
        }

        /// <summary>Toggles the quadrant ring overlay visibility for flashing.</summary>
        private void FlashQuadrantRing(bool on)
        {
            if (_quadrantRingVisual == null || _quadrantRingMaterial == null) return;

            var brush = (SolidColorBrush)_quadrantRingMaterial.Brush;
            var c = brush.Color;
            _quadrantRingMaterial.Brush = new SolidColorBrush(
                Color.FromArgb(on ? (byte)200 : (byte)0, c.R, c.G, c.B));
        }

        private void RemoveQuadrantRing()
        {
            if (_quadrantRingVisual != null)
            {
                ModelVisual3D.Children.Remove(_quadrantRingVisual);
                _quadrantRingVisual = null;
                _quadrantRingMaterial = null;
            }
        }

        // ─────────────────────────────────────────────
        //  Quadrant mesh building helpers
        // ─────────────────────────────────────────────
        /// <summary>
        /// Builds a clipped quadrant mesh from the stick ring geometry.
        /// Uses Sutherland-Hodgman clipping for clean diagonal edges and
        /// geometric torus-outward offset to prevent z-fighting.
        /// </summary>
        private static MeshGeometry3D BuildClippedQuadrantMesh(
            Model3DGroup ring, Vector3D center, bool isX, bool isNeg)
        {
            // Quadrant boundary half-planes: a*cx + b*cz >= 0
            // Each quadrant is the intersection of two half-planes at ±45°
            double a1, b1, a2, b2;
            if (isX && !isNeg)       { a1 =  1; b1 = -1; a2 =  1; b2 =  1; } // +X
            else if (isX && isNeg)   { a1 = -1; b1 = -1; a2 = -1; b2 =  1; } // -X
            else if (!isX && isNeg)  { a1 = -1; b1 =  1; a2 =  1; b2 =  1; } // +Z
            else /* !isX && !isNeg */{ a1 =  1; b1 = -1; a2 = -1; b2 = -1; } // -Z

            // Compute torus major radius (average XZ distance from center to vertices)
            double totalDist = 0;
            int vertCount = 0;
            foreach (var child in ring.Children)
            {
                if (child is not GeometryModel3D geo || geo.Geometry is not MeshGeometry3D m)
                    continue;
                foreach (Point3D p in m.Positions)
                {
                    double dx = p.X - center.X, dz = p.Z - center.Z;
                    totalDist += Math.Sqrt(dx * dx + dz * dz);
                    vertCount++;
                }
            }
            double majorR = vertCount > 0 ? totalDist / vertCount : 10.0;

            var quadrantMesh = new MeshGeometry3D();
            foreach (var child in ring.Children)
            {
                if (child is not GeometryModel3D geo || geo.Geometry is not MeshGeometry3D srcMesh)
                    continue;

                var positions = srcMesh.Positions;
                var indices = srcMesh.TriangleIndices;
                for (int t = 0; t + 2 < indices.Count; t += 3)
                {
                    var p0 = positions[indices[t]];
                    var p1 = positions[indices[t + 1]];
                    var p2 = positions[indices[t + 2]];

                    // Clip triangle against both quadrant boundary half-planes
                    var poly = new List<Point3D> { p0, p1, p2 };
                    poly = ClipPolygonByHalfPlane(poly, center, a1, b1);
                    if (poly.Count < 3) continue;
                    poly = ClipPolygonByHalfPlane(poly, center, a2, b2);
                    if (poly.Count < 3) continue;

                    // Triangulate clipped polygon as a fan and offset outward
                    for (int i = 1; i < poly.Count - 1; i++)
                    {
                        int baseIdx = quadrantMesh.Positions.Count;
                        quadrantMesh.Positions.Add(OffsetTorusOutward(poly[0], center, majorR));
                        quadrantMesh.Positions.Add(OffsetTorusOutward(poly[i], center, majorR));
                        quadrantMesh.Positions.Add(OffsetTorusOutward(poly[i + 1], center, majorR));
                        quadrantMesh.TriangleIndices.Add(baseIdx);
                        quadrantMesh.TriangleIndices.Add(baseIdx + 1);
                        quadrantMesh.TriangleIndices.Add(baseIdx + 2);
                    }
                }
            }
            return quadrantMesh;
        }

        /// <summary>
        /// Offsets a point outward from the torus surface by pushing it away
        /// from the nearest point on the torus center circle (skeleton).
        /// Works correctly for all surface orientations (top, bottom, inner, outer).
        /// </summary>
        private static Point3D OffsetTorusOutward(Point3D p, Vector3D center, double majorR)
        {
            const double offset = 0.8;
            double dx = p.X - center.X, dz = p.Z - center.Z;
            double dist = Math.Sqrt(dx * dx + dz * dz);
            if (dist < 0.001) return p;

            // Nearest point on the center circle (in the XZ plane at center.Y)
            double sx = center.X + majorR * dx / dist;
            double sy = center.Y;
            double sz = center.Z + majorR * dz / dist;

            // Direction from skeleton point to surface point = tube outward normal
            double ox = p.X - sx, oy = p.Y - sy, oz = p.Z - sz;
            double odist = Math.Sqrt(ox * ox + oy * oy + oz * oz);
            if (odist < 0.001) return p;

            return new Point3D(
                p.X + ox / odist * offset,
                p.Y + oy / odist * offset,
                p.Z + oz / odist * offset);
        }

        /// <summary>
        /// Sutherland-Hodgman polygon clipping against a half-plane
        /// defined by a*cx + b*cz >= 0, where cx = p.X - center.X, cz = p.Z - center.Z.
        /// </summary>
        private static List<Point3D> ClipPolygonByHalfPlane(
            List<Point3D> poly, Vector3D center, double a, double b)
        {
            var result = new List<Point3D>(poly.Count + 1);
            for (int i = 0; i < poly.Count; i++)
            {
                var curr = poly[i];
                var next = poly[(i + 1) % poly.Count];
                double dCurr = a * (curr.X - center.X) + b * (curr.Z - center.Z);
                double dNext = a * (next.X - center.X) + b * (next.Z - center.Z);

                if (dCurr >= 0) // curr inside
                {
                    result.Add(curr);
                    if (dNext < 0) // next outside → intersection
                    {
                        double t = dCurr / (dCurr - dNext);
                        result.Add(LerpPoint(curr, next, t));
                    }
                }
                else if (dNext >= 0) // curr outside, next inside → intersection
                {
                    double t = dCurr / (dCurr - dNext);
                    result.Add(LerpPoint(curr, next, t));
                }
            }
            return result;
        }

        private static Point3D LerpPoint(Point3D a, Point3D b, double t)
        {
            return new Point3D(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }

        // ─────────────────────────────────────────────
        //  Where a control is drawn (#574)
        // ─────────────────────────────────────────────

        /// <summary>The matrix that puts a point of the model on the
        /// viewport: the model's own turn, size and lift, then the camera.
        /// False while the viewport has no size.</summary>
        private bool TryGetToScreen(out Matrix3D toScreen)
        {
            toScreen = Matrix3D.Identity;
            var viewport = ModelViewPort.Viewport;
            if (viewport == null || !(viewport.ActualWidth >= 1) || !(viewport.ActualHeight >= 1)
                || viewport.Camera == null)
                return false;
            var placed = ModelVisual3D.Transform;
            if (placed != null) toScreen = placed.Value;
            toScreen.Append(Viewport3DHelper.GetTotalTransform(viewport));
            return true;
        }

        /// <summary>Says when the model is drawn elsewhere, once for each
        /// frame that moved it. Dragging and the wheel write the camera and
        /// the model's angles directly, so nothing else reports them.</summary>
        private void TrackWhereTheModelIsDrawn()
        {
            if (PickBoundsChanged == null || _currentModel == null) return;
            if (!TryGetToScreen(out Matrix3D toScreen) || toScreen == _lastToScreen) return;
            _lastToScreen = toScreen;
            PickBoundsChanged.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Where a target's control is drawn: the box that the
        /// part of it in view covers, at rest (ControllerModelPickBox). Its
        /// parts are the ones that flash while the target records, or the
        /// part its label points at. A box about as wide as it is tall is
        /// a round control's.</summary>
        public bool TryGetPickBounds(string target, out Rect bounds, out bool round)
        {
            bounds = default;
            round = false;
            if (string.IsNullOrEmpty(target) || _currentModel == null) return false;
            if (target.StartsWith("Raw", StringComparison.Ordinal))
            {
                target = Models2D.NintendoPreviewMap.ArtRole(
                    Models2D.NintendoPreviewMap.ToPreview(target, _vm?.ProfileId));
                if (string.IsNullOrEmpty(target)) return false;
            }
            var parts = ResolveFlashGroups(target);
            if (parts == null || parts.Count == 0)
            {
                string named = target.EndsWith("Neg", StringComparison.Ordinal) ? target[..^3] : target;
                var anchor = ResolveAnnotationAnchor(named);
                if (anchor == null) return false;
                parts = new List<Model3DGroup> { anchor };
            }
            if (!TryGetToScreen(out Matrix3D toScreen)) return false;

            if (!_pickShapes.TryGetValue(target, out var shape))
                _pickShapes[target] = shape = ControllerModelPickBox.Read(
                    _currentModel.model3DGroup, parts, _currentModel.DefaultMaterials);
            if (!ControllerModelPickBox.TryGetBox(shape, toScreen, out Rect drawn)) return false;
            round = ControllerModelPickBox.IsRound(drawn);
            return PicturePick.TryMap(ModelViewPort.Viewport, this, drawn, out bounds);
        }

        // ─────────────────────────────────────────────
        //  Map All flash animation
        // ─────────────────────────────────────────────

        private void UpdateFlashTarget(string target)
        {
            StopFlash();

            if (string.IsNullOrEmpty(target))
                return;

            // A Nintendo slot's CurrentRecordingTarget is a raw grid name
            // (RawBtn1, RawAxis0Neg); the flash machinery below speaks the
            // preview element grammar. Translate back before resolving,
            // mirroring ControllerModel2DView.UpdateFlashTarget.
            if (target.StartsWith("Raw", StringComparison.Ordinal))
            {
                target = Models2D.NintendoPreviewMap.ArtRole(
                    Models2D.NintendoPreviewMap.ToPreview(target, _vm?.ProfileId));
                if (string.IsNullOrEmpty(target)) return;
            }

            _flashTarget = target;
            _flashOn = false;

            // For stick axis targets, build a quadrant ring overlay from the actual ring mesh
            ShowQuadrantRingOverlay(target);

            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _flashTimer.Tick += FlashTick;
            _flashTimer.Start();
            FlashTick(null, EventArgs.Empty); // immediate first tick
        }

        /// <summary>
        /// Resolves a flash/recording target to the model groups that should flash.
        /// Stick axis targets (LeftThumbAxisX/Y, RightThumbAxisX/Y) all flash the stick ring.
        /// </summary>
        private List<Model3DGroup> ResolveFlashGroups(string target)
        {
            if (_currentModel == null || target == null)
                return null;

            // Direction targets flash the surface that carries them: a
            // stick's cap, or a pad whose quadrants are directions.
            if (TryFindQuadrantSurface(target, out var quadrantSurface, out _, out _))
                return new List<Model3DGroup> { quadrantSurface };

            // Button targets
            if (_currentModel.ButtonMap.TryGetValue(target, out var btnGroups))
                return btnGroups;

            // ClickMap targets (triggers, etc.)
            foreach (var kv in _currentModel.ClickMap)
            {
                if (kv.Value == target)
                    return new List<Model3DGroup> { kv.Key };
            }

            return null;
        }

        private void FlashTick(object sender, EventArgs e)
        {
            if (_currentModel == null || _flashTarget == null) return;

            _flashOn = !_flashOn;

            // For stick axis targets, flash the quadrant ring overlay instead of the full ring
            if (_quadrantRingVisual != null)
            {
                FlashQuadrantRing(_flashOn);
                return;
            }

            var groups = ResolveFlashGroups(_flashTarget);
            if (groups == null) return;

            foreach (var group in groups)
            {
                if (group.Children.Count == 0 || group.Children[0] is not GeometryModel3D geo)
                    continue;

                if (_flashOn && _currentModel.HighlightMaterials.TryGetValue(group, out var hlMat))
                {
                    SetGroupHighlight(group, geo, hlMat);
                }
                else if (_currentModel.DefaultMaterials.TryGetValue(group, out var defMat))
                {
                    geo.Material = defMat;
                    geo.BackMaterial = defMat;
                    RestoreRiderFlash(group, geo);
                }
            }
        }

        /// <summary>The L1/R1 (LB/RB) button groups, which carry their
        /// lettering as a rider decal.</summary>
        private bool IsShoulderButtonGroup(Model3DGroup group)
        {
            foreach (var key in new[] { "LeftShoulder", "RightShoulder" })
                if (_currentModel.ButtonMap.TryGetValue(key, out var list)
                    && list.Count > 0 && ReferenceEquals(group, list[0]))
                    return true;
            return false;
        }

        private bool SetGroupHighlight(Model3DGroup group, GeometryModel3D primary, Material hlMat)
            => ModelGlow.SetGroupHighlight(group, primary, hlMat,
                ReferenceEquals(group, _currentModel.LeftThumbRing)
                || ReferenceEquals(group, _currentModel.RightThumbRing)
                || IsShoulderButtonGroup(group),
                _currentModel.RiderDecals, _currentModel.CoveringRiderDecals);

        private void RestoreRiderFlash(Model3DGroup group, GeometryModel3D primary)
            => ModelGlow.RestoreRiders(group, primary, _currentModel.RiderDecals);

        private void StopFlash()
        {
            if (_flashTimer != null)
            {
                _flashTimer.Stop();
                _flashTimer.Tick -= FlashTick;
                _flashTimer = null;
            }

            // Restore default materials
            if (_currentModel != null && _flashTarget != null)
            {
                var groups = ResolveFlashGroups(_flashTarget);
                if (groups != null)
                {
                    foreach (var group in groups)
                    {
                        if (group.Children.Count == 0 || group.Children[0] is not GeometryModel3D geo)
                            continue;
                        if (_currentModel.DefaultMaterials.TryGetValue(group, out var defMat))
                        {
                            geo.Material = defMat;
                            geo.BackMaterial = defMat;
                        }
                        RestoreRiderFlash(group, geo);
                    }
                }
            }

            _flashTarget = null;

            // Remove quadrant ring overlay
            RemoveQuadrantRing();
            RemoveArrow();
        }

        // ─────────────────────────────────────────────
        //  Reset View
        // ─────────────────────────────────────────────

        private void ResetView_Click(object sender, RoutedEventArgs e)
        {
            // The camera is the view's again: it stands where the whole
            // controller shows, and follows the view's size from here on.
            _cameraIsDefault = true;
            ApplyDefaultCamera();

            // Reset model rotation
            _modelYaw = 0;
            _modelPitch = 0;
            _yawRotation.Angle = 0;
            _pitchRotation.Angle = 0;
            ReprojectAnnotations();
        }

        // ─────────────────────────────────────────────
        //  Cleanup
        // ─────────────────────────────────────────────

        public void Unbind()
        {
            StopFlash();
            RemoveArrow();
            _frames.Wanted = false;
            if (_vm != null)
                _vm.PropertyChanged -= OnVmPropertyChanged;
            TeardownAnnotations();
            _currentModel?.Dispose();
            _currentModel = null;
            _stickTransforms3D.Clear();
            _stickParts.Clear();
            _pickShapes.Clear();
            _vm = null;
        }
    }
}
