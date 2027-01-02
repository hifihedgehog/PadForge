using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadForge.Common.Shells;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views
{
    public partial class ControllerModel2DView : UserControl, IPictureWithPick
    {
        // ─────────────────────────────────────────────
        //  Events
        // ─────────────────────────────────────────────

        public event EventHandler<string> ControllerElementRecordRequested;

        /// <summary>Raised when the model's art was laid out again, so a
        /// control may be drawn elsewhere (#574).</summary>
        public event EventHandler PickBoundsChanged;

        // Control -> where the art draws it, in the canvas's pixels: the
        // outline the layout traced for it where it has one, its box
        // otherwise. The page rings the picked control there (#574).
        private readonly Dictionary<string, Rect> _pickRects = new();

        // ─────────────────────────────────────────────
        //  State
        // ─────────────────────────────────────────────

        private PadViewModel _vm;
        private bool _dirty;

        // What the canvas shows: the folder of the art and the recipe of its
        // colorway (FlatPicture), or null where the files show the colorway
        // as they are. A file the user changed is read into another recipe.
        // The store is PadViewModel.Model3DAppearances, shared with the 3D
        // picker.
        private string _loadedModel;
        private ShellDefinition _loadedShell;

        // The art that is put together for the canvas, or null when the
        // canvas shows what it should. A recipe that gave no picture is not
        // tried again.
        private (string Folder, ShellDefinition Shell)? _coming;
        private bool _isMaking;
        private ShellDefinition _failedShell;

        // The images whose picture changes with the recipe, and its file.
        private readonly List<(Image Image, string File)> _painted = new();

        // Visual overlay elements
        private Image _baseImage;
        private readonly Dictionary<string, Image> _overlayImages = new();
        private readonly Dictionary<string, TranslateTransform> _stickTransforms = new();
        private readonly Dictionary<string, RectangleGeometry> _triggerClips = new();
        private readonly Dictionary<string, OverlayElementType> _elementTypes = new();

        // Flash animation
        private DispatcherTimer _flashTimer;
        private string _flashTarget;
        private string _flashRawTarget; // Original target before resolution (e.g., "LeftThumbAxisXNeg")
        private Geometry _flashStickClip; // Stored clip for re-application on each tick
        private bool _flashOn;

        // Hover state
        private string _hoverTarget;

        // Stick quadrant highlight (uses stick click overlay image, clipped to quadrant)
        private readonly Dictionary<string, Image> _stickHighlights = new();

        // Touchpad preview (PlayStation slots only — built once at canvas time, updated each frame)
        private Image _touchpadClickHighlight; // full-zone blue overlay when click is held
        private Ellipse _touchpadFinger0Dot;
        private Ellipse _touchpadFinger1Dot;
        private OverlayElement _touchpadOverlay;   // layout entry for positioning the dots
        // The SECOND pad, on a layout that has two. Every Valve layout does:
        // it declares LeftTouchpad and RightTouchpad where a one-pad layout
        // declares Touchpad. Finger 0 rides the left, finger 1 the right,
        // the split the frame packers use.
        private OverlayElement _touchpadOverlay1;
        // A pad's click role, keyed by the pad's own target. One-pad
        // layouts say "Touchpad" -> "TouchpadClick"; every Valve layout has
        // two pads and per-side click art, and this is what lets the hover
        // and the click-to-record reach the right side's.
        private readonly Dictionary<string, string> _padClickTarget = new();
        // Each pad's touch area, measured from its own click art.
        private readonly Dictionary<string, PadTouchArea> _padAreas = new();

        // Layout data
        private double _stickMaxTravel;

        private readonly PadForge.Common.RenderingSubscription _frames;


        public ControllerModel2DView()

        {
            InitializeComponent();
            // Frames ride the view's visibility and the window's too: hidden
            // or in the tray, no Rendering handler is attached (RenderingSubscription).
            _frames = new PadForge.Common.RenderingSubscription(this, OnRendering);
            // Rendering rides tree presence, matching MousePreviewControl. A
            // ctor-lifetime subscription to the STATIC CompositionTarget.Rendering
            // roots the view forever and keeps its per-frame callback
            // invalidating layout even when the hosting page is swapped out.
            // See the note in ControllerSchematicView for the measurement.
            Loaded += (s, e) =>
            {
                _frames.Wanted = true;
            };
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
                EnsureModel();
            };
            Unloaded += (s, e) =>
            {
                ShellCatalog.Changed -= OnShellsChanged;
                Strings.CultureChanged -= OnCultureChanged;
            };
            // Annotation overlay (#175): anchors move only when the Viewbox
            // rescales, so a size change is the one geometry trigger the 2D
            // layer needs beside the row at the picture's foot (FootRow): no
            // camera, no timer-driven re-projection. It is the overlay
            // canvas's own size, not the view's. The canvas fills
            // the same grid cell, so it resizes with the view, and it gets its
            // first size only after the toggle shows it: WPF never arranges a
            // collapsed element, so at the toggle it reads 0 wide and
            // LayoutAnnotations bails. SizeChanged is a direct event, so the
            // view never heard the canvas grow, and turning the overlay on
            // drew nothing until the window was resized.
            AnnotationCanvas.SizeChanged += (s, e) => LayoutAnnotations();
            // The labels keep clear of the corner, which grows with the
            // line of text under the colorway picker.
            CornerTools.SizeChanged += (s, e) => LayoutAnnotations();
        }

        private Size _footRow;

        /// <summary>What a row of controls takes of the picture's foot
        /// (<see cref="TouchSensorStrip.FootRow"/>). The pad stands over it,
        /// and the labels keep clear of it.</summary>
        internal Size FootRow
        {
            get => _footRow;
            set
            {
                if (_footRow == value) return;
                _footRow = value;
                InvalidateMeasure();
                // The labels point at the pad, which the layout moves first.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(LayoutAnnotations));
            }
        }

        /// <summary>Keeps the room the 3D controller keeps around it clear
        /// around the pad, so its triggers stand below the picture's top and
        /// its grips above the picture's foot. The annotations, the pick
        /// ring and the clicks find the pad through the layout, so they
        /// follow it. The room is set in the measure, from the size the view
        /// is measured at, so the pad is measured with it. The picture
        /// arranges the view at that size, where the arrange's set changes
        /// nothing. The arrange's set changes the room only for a view
        /// measured with no bound.</summary>
        protected override Size MeasureOverride(Size constraint)
        {
            if (!double.IsInfinity(constraint.Width) && !double.IsInfinity(constraint.Height))
                ModelBox.Margin = ControllerModelFraming.PictureRoom(constraint.Width, constraint.Height, _footRow.Height);
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size arrangeBounds)
        {
            ModelBox.Margin = ControllerModelFraming.PictureRoom(arrangeBounds.Width, arrangeBounds.Height, _footRow.Height);
            return base.ArrangeOverride(arrangeBounds);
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
            }
        }

        public void Unbind()
        {
            StopFlash();
            _frames.Wanted = false;
            if (_vm != null)
                _vm.PropertyChanged -= OnVmPropertyChanged;
            TeardownAnnotations();
            _coming = null;
            _vm = null;
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PadViewModel.OutputType)
                || e.PropertyName == nameof(PadViewModel.ProfileId)
                || e.PropertyName == nameof(PadViewModel.Model3DAppearances))
            {
                Dispatcher.Invoke(EnsureModel);
                return;
            }

            if (e.PropertyName == nameof(PadViewModel.CurrentRecordingTarget))
            {
                Dispatcher.Invoke(() => UpdateFlashTarget(_vm.CurrentRecordingTarget));
                return;
            }

            // In a picture too short for all labels the picked control's own
            // comes first.
            if (e.PropertyName == nameof(PadViewModel.PickedTarget)) Dispatcher.Invoke(LayoutAnnotations);

            _dirty = true;
        }

        // ─────────────────────────────────────────────
        //  Model lifecycle
        // ─────────────────────────────────────────────

        private void EnsureModel()
        {
            if (_vm == null) return;

            // Per-profile asset selection (DualSense, Xbox One S, Xbox Series,
            // ...). Falls back to DS4 / Xbox 360 for unrecognized profiles.
            var (needed, _) = PadForge.Common.Input.HMaestroProfileCatalog.ResolveAssetFolders(
                _vm.ProfileId, _vm.OutputType);

            // Colorway rides the same guard: a change in the pad's stored
            // appearance puts the recolored pictures on the canvas.
            string family = ColorwayChoices.FamilyOf(needed), chosen = ColorwayChoices.DrawnId(needed, _vm.GetModelAppearance(family));
            var shell = FlatPicture.ShellOf(family, chosen);
            if (ReferenceEquals(shell, _failedShell)) shell = null;

            if (_loadedModel == needed && ReferenceEquals(_loadedShell, shell)) _coming = null;
            else if (shell != null) Prepare(needed, shell);
            else Show(needed, null, null);
            UpdateAppearancePicker(needed);
        }

        /// <summary>Puts the art of a folder together in a colorway on a
        /// thread of its own, and then on the canvas. What is there stays
        /// until it is ready. One colorway is made at a time, and of those
        /// that are picked meanwhile the last one alone.</summary>
        private async void Prepare(string folder, ShellDefinition shell)
        {
            _coming = (folder, shell);
            if (_isMaking) return;
            _isMaking = true;
            try
            {
                while (_coming is { } next)
                {
                    var pictures = await FlatPicture.Prepare(next.Folder, next.Shell.Family, next.Shell.Id);
                    if (_coming != next) continue;
                    if (pictures.Count > 0)
                    {
                        Show(next.Folder, next.Shell, pictures);
                        continue;
                    }
                    _coming = null;
                    _failedShell = next.Shell;
                    EnsureModel();
                }
            }
            finally { _isMaking = false; }
        }

        /// <summary>Shows a folder's art in a colorway.
        /// <paramref name="pictures"/> are those that were put together, by
        /// file. Where the canvas has that controller already it stays, and
        /// its pictures alone are changed.</summary>
        private void Show(string folder, ShellDefinition shell, Dictionary<string, BitmapSource> pictures)
        {
            _coming = null;
            bool stands = _loadedModel == folder;
            _loadedModel = folder;
            _loadedShell = shell;
            if (stands)
            {
                foreach (var (image, file) in _painted) image.Source = PictureOf(folder, file, pictures);
                return;
            }
            BuildCanvas(folder, pictures);
            _dirty = true;
        }

        private static BitmapSource PictureOf(string folder, string file, Dictionary<string, BitmapSource> pictures)
            => pictures != null && pictures.TryGetValue(file, out var made) ? made : EmbeddedBitmaps.Load($"2DModels/{folder}/{file}");

        /// <summary>The 2D colorway picker, twin of the 3D view's. A pick
        /// writes the pad's shared appearance store, whose PropertyChanged
        /// comes back to EnsureModel.</summary>
        private void UpdateAppearancePicker(string folder)
        {
            var (_, family) = PadForge.Common.Input.HMaestroProfileCatalog.ResolveAssetFolders(_vm.ProfileId, _vm.OutputType);
            string chosen = ColorwayChoices.DrawnId(folder, _vm.GetModelAppearance(family));
            Colorways.Show(family, ColorwayChoices.For2D(family, folder), chosen, folder);
        }

        // The list raises it on whatever thread changed it.
        private void OnShellsChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(EnsureModel));

        // The list is made again in the language.
        private void OnCultureChanged() => Dispatcher.BeginInvoke(new Action(EnsureModel));

        private void BuildCanvas(string modelName, Dictionary<string, BitmapSource> pictures)
        {
            ModelCanvas.Children.Clear();
            _painted.Clear();
            _overlayImages.Clear();
            _stickTransforms.Clear();
            _triggerClips.Clear();
            _elementTypes.Clear();
            _stickHighlights.Clear();
            _padClickTarget.Clear();
            _padAreas.Clear();
            _pickRects.Clear();
            _hoverTarget = null;

            int baseW, baseH;
            string basePath;
            OverlayElement[] overlays;

            switch (modelName)
            {
                case "DS3":
                    baseW = DualShock3Layout.BaseWidth; baseH = DualShock3Layout.BaseHeight;
                    basePath = DualShock3Layout.BasePath; overlays = DualShock3Layout.Overlays;
                    _stickMaxTravel = DualShock3Layout.StickMaxTravel;
                    break;
                case "DS4":
                    baseW = DS4Layout.BaseWidth; baseH = DS4Layout.BaseHeight;
                    basePath = DS4Layout.BasePath; overlays = DS4Layout.Overlays;
                    _stickMaxTravel = DS4Layout.StickMaxTravel;
                    break;
                case "DualSense":
                    baseW = DualSenseLayout.BaseWidth; baseH = DualSenseLayout.BaseHeight;
                    basePath = DualSenseLayout.BasePath; overlays = DualSenseLayout.Overlays;
                    _stickMaxTravel = DualSenseLayout.StickMaxTravel;
                    break;
                case "DUALSENSEEDGE":
                    baseW = DualSenseEdgeLayout.BaseWidth; baseH = DualSenseEdgeLayout.BaseHeight;
                    basePath = DualSenseEdgeLayout.BasePath; overlays = DualSenseEdgeLayout.Overlays;
                    _stickMaxTravel = DualSenseEdgeLayout.StickMaxTravel;
                    break;
                case "XBOXONE":
                    baseW = XboxOneSLayout.BaseWidth; baseH = XboxOneSLayout.BaseHeight;
                    basePath = XboxOneSLayout.BasePath; overlays = XboxOneSLayout.Overlays;
                    _stickMaxTravel = XboxOneSLayout.StickMaxTravel;
                    break;
                case "XBOXSERIES":
                    baseW = XboxSeriesXLayout.BaseWidth; baseH = XboxSeriesXLayout.BaseHeight;
                    basePath = XboxSeriesXLayout.BasePath; overlays = XboxSeriesXLayout.Overlays;
                    _stickMaxTravel = XboxSeriesXLayout.StickMaxTravel;
                    break;
                case "SWITCHPRO":
                    baseW = SwitchProLayout.BaseWidth; baseH = SwitchProLayout.BaseHeight;
                    basePath = SwitchProLayout.BasePath; overlays = SwitchProLayout.Overlays;
                    _stickMaxTravel = SwitchProLayout.StickMaxTravel;
                    break;
                case "SWITCH2PRO":
                    baseW = Switch2ProLayout.BaseWidth; baseH = Switch2ProLayout.BaseHeight;
                    basePath = Switch2ProLayout.BasePath; overlays = Switch2ProLayout.Overlays;
                    _stickMaxTravel = Switch2ProLayout.StickMaxTravel;
                    break;
                case "STEAMDECK":
                    baseW = SteamDeckLayout.BaseWidth; baseH = SteamDeckLayout.BaseHeight;
                    basePath = SteamDeckLayout.BasePath; overlays = SteamDeckLayout.Overlays;
                    _stickMaxTravel = SteamDeckLayout.StickMaxTravel;
                    break;
                case "STEAMCONTROLLER":
                    baseW = SteamControllerLayout.BaseWidth; baseH = SteamControllerLayout.BaseHeight;
                    basePath = SteamControllerLayout.BasePath; overlays = SteamControllerLayout.Overlays;
                    _stickMaxTravel = SteamControllerLayout.StickMaxTravel;
                    break;
                case "STEAMCONTROLLER2":
                    baseW = SteamController2Layout.BaseWidth; baseH = SteamController2Layout.BaseHeight;
                    basePath = SteamController2Layout.BasePath; overlays = SteamController2Layout.Overlays;
                    _stickMaxTravel = SteamController2Layout.StickMaxTravel;
                    break;
                default:
                    baseW = Xbox360Layout.BaseWidth; baseH = Xbox360Layout.BaseHeight;
                    basePath = Xbox360Layout.BasePath; overlays = Xbox360Layout.Overlays;
                    _stickMaxTravel = Xbox360Layout.StickMaxTravel;
                    break;
            }
            string folder = modelName;
            string baseFile = System.IO.Path.GetFileName(basePath);

            // Annotation overlay (#175): the layout table is also the anchor
            // position source, so the chips point at exactly what the model
            // draws.
            SetAnnotationAnchors(overlays);

            ModelCanvas.Width = baseW;
            ModelCanvas.Height = baseH;

            // Base image (Z=1) — sits ABOVE TriggerBase/Trigger (Z=0,0)
            // so the controller body silhouette covers the lower
            // portion of the trigger PNG.
            _baseImage = CreateImage(PictureOf(folder, baseFile, pictures), 0, 0, baseW, baseH);
            if (FlatPicture.Has(folder, baseFile)) _painted.Add((_baseImage, baseFile));
            Panel.SetZIndex(_baseImage, 1);
            ModelCanvas.Children.Add(_baseImage);

            // Overlay images (Z=1) + hit-test rectangles (Z=10)
            foreach (var ov in overlays)
            {
                var img = CreateImage(PictureOf(folder, ov.ImageFile, pictures), ov.X, ov.Y, ov.Width, ov.Height);
                if (FlatPicture.Has(folder, ov.ImageFile)) _painted.Add((img, ov.ImageFile));
                img.IsHitTestVisible = false; // Hit rect handles clicks
                _elementTypes[ov.TargetName] = ov.ElementType;

                if (ov.ElementType == OverlayElementType.StickRing)
                {
                    // Always visible, translates with stick input
                    img.Visibility = Visibility.Visible;
                    var tt = new TranslateTransform();
                    img.RenderTransform = tt;
                    _stickTransforms[ov.TargetName] = tt;
                }
                else if (ov.ElementType == OverlayElementType.Trigger)
                {
                    // Always visible, clip controls fill level (gas tank effect)
                    img.Visibility = Visibility.Visible;
                    img.Opacity = 1.0;
                    var clip = new RectangleGeometry(new Rect(0, ov.Height, ov.Width, 0));
                    img.Clip = clip;
                    _triggerClips[ov.TargetName] = clip;
                }
                else if (ov.ElementType == OverlayElementType.TriggerBase)
                {
                    // Rest-state trigger silhouette under the active-press
                    // overlay; always visible, no clip, no hit-test (the
                    // Trigger element above owns the hit area).
                    img.Visibility = Visibility.Visible;
                    img.Opacity = 1.0;
                }
                else if (ov.ElementType == OverlayElementType.Decal)
                {
                    // Printed markings, not a control: always visible, in
                    // front of the body, and no hit rectangle, so the
                    // control it explains keeps the whole area. The 2015
                    // pad's wedge boundaries are the first of these.
                    img.Visibility = Visibility.Visible;
                    img.Opacity = 1.0;
                }
                else
                {
                    // Buttons, StickClicks: hidden until pressed
                    img.Visibility = Visibility.Collapsed;
                }

                // TriggerBase z-index 0 (under Trigger), all others z-index 1
                // TriggerBase (rest-state silhouette) renders BEHIND the
                // base PNG (Z=0 < base Z=1) so the controller body
                // covers its lower portion. The active blue Trigger
                // overlay stays in FRONT (Z=2) so the press fill is
                // fully visible. All other overlays at Z=2.
                int z = ov.ElementType == OverlayElementType.TriggerBase ? 0 : 2;
                Panel.SetZIndex(img, z);
                _overlayImages[ov.TargetName] = img;
                ModelCanvas.Children.Add(img);

                // StickClick, TriggerBase and Decal: no hit-test rect
                if (ov.ElementType == OverlayElementType.StickClick ||
                    ov.ElementType == OverlayElementType.TriggerBase ||
                    ov.ElementType == OverlayElementType.Decal)
                    continue;

                // Hit-test rectangle (always visible, transparent, catches all clicks)
                var hitRect = new Rectangle
                {
                    Width = ov.Width,
                    Height = ov.Height,
                    Fill = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Tag = ov.TargetName,
                };
                // Per-pixel hit zone: the generator traces each overlay's
                // opaque region into polygons, and UIElement.Clip bounds
                // hit-testing as well as rendering, so hover/click only
                // fire where the art actually shows (a trigger's thin arc,
                // not the empty box around it).
                if (!string.IsNullOrEmpty(ov.HitPath))
                    hitRect.Clip = BuildHitGeometry(ov.HitPath, ov.Width, ov.Height);
                Rect drawn = hitRect.Clip is { } traced && !traced.Bounds.IsEmpty
                    ? traced.Bounds
                    : new Rect(0, 0, ov.Width, ov.Height);
                drawn.Offset(ov.X, ov.Y);
                _pickRects[ov.TargetName] = drawn;
                Canvas.SetLeft(hitRect, ov.X);
                Canvas.SetTop(hitRect, ov.Y);
                Panel.SetZIndex(hitRect, 10);
                hitRect.MouseLeftButtonDown += HitArea_Click;
                hitRect.MouseEnter += HitArea_MouseEnter;
                hitRect.MouseLeave += HitArea_MouseLeave;
                ModelCanvas.Children.Add(hitRect);

                if (ov.ElementType == OverlayElementType.StickRing)
                    hitRect.MouseMove += StickHitArea_MouseMove;
            }

            // Touchpad preview: a full-zone blue highlight (shown when
            // TouchpadClick is held) plus two finger dots positioned by the
            // VM's TouchpadFingerN(X,Y,Down) properties. Mirrors the DS4 web
            // controller's preview shape. Built for every layout that
            // declares a Touchpad element and ships the click art: the gate
            // used to name the two folders that had it when it was written,
            // which silently excluded the Edge the day it got its own folder.
            _touchpadClickHighlight = null;
            _touchpadFinger0Dot = null;
            _touchpadFinger1Dot = null;
            _touchpadOverlay = default;
            _touchpadOverlay1 = default;
            {
                // A one-pad layout declares "Touchpad"; a two-pad one
                // declares "LeftTouchpad" and "RightTouchpad", which every
                // Valve layout does. The dots used to be gated on the
                // one-pad CLICK SPRITE, so no Steam controller ever drew a
                // touch point even though its layout carried both pads and
                // the view model carried both fingers.
                OverlayElement left = default, right = default, single = default, click = default;
                foreach (var ov in overlays)
                {
                    if (ov.ElementType != OverlayElementType.Touchpad)
                    {
                        if (ov.TargetName == "TouchpadClick") click = ov;
                        continue;
                    }
                    if (ov.TargetName == "LeftTouchpad") left = ov;
                    else if (ov.TargetName == "RightTouchpad") right = ov;
                    else single = ov;
                }

                // Each pad's click role, by the layouts' own naming: a
                // pad is called X and its click X + "Click". Resolved from
                // the table rather than assumed, so a layout that names
                // them otherwise simply gets no entry instead of a
                // silently wrong one.
                foreach (var ov in overlays)
                {
                    if (ov.ElementType != OverlayElementType.Touchpad) continue;
                    string want = ov.TargetName == "Touchpad"
                        ? "TouchpadClick" : ov.TargetName + "Click";
                    foreach (var c in overlays)
                    {
                        if (c.TargetName != want) continue;
                        _padClickTarget[ov.TargetName] = want;
                        _padAreas[ov.TargetName] = PadTouchArea.Measure(
                            EmbeddedBitmaps.Load($"2DModels/{folder}/{c.ImageFile}"));
                        break;
                    }
                }

                _touchpadOverlay = left ?? single;
                _touchpadOverlay1 = right ?? single;
                if (_touchpadOverlay != null)
                {
                    // Click highlight visual uses TouchpadClick bounds (sized to
                    // the click PNG); finger dots use Touchpad
                    // bounds (the smaller actual touchpad surface). The
                    // highlight is a one-pad affordance: a two-pad layout
                    // gives each click its own button art, which lights
                    // through the ordinary button path.
                    BuildTouchpadPreview(click ?? single ?? _touchpadOverlay, modelName);
                }
            }

            // Create stick quadrant highlights using the stick click overlay image
            foreach (var ov in overlays)
            {
                if (ov.ElementType != OverlayElementType.StickClick) continue;

                // Map stick click target to its ring target
                string ringTarget = ov.TargetName == "LeftThumbButton" ? "LeftThumbRing" : "RightThumbRing";

                var highlight = CreateImage(EmbeddedBitmaps.Load($"2DModels/{folder}/{ov.ImageFile}"), ov.X, ov.Y, ov.Width, ov.Height);
                highlight.IsHitTestVisible = false;
                highlight.Opacity = 0.4;
                highlight.Visibility = Visibility.Collapsed;
                Panel.SetZIndex(highlight, 5);
                _stickHighlights[ringTarget] = highlight;
                ModelCanvas.Children.Add(highlight);

                // The click art and the highlight lie on the cap, so they
                // move with it.
                if (_stickTransforms.TryGetValue(ringTarget, out var shift))
                    _overlayImages[ov.TargetName].RenderTransform = highlight.RenderTransform = shift;
            }

            // Chips re-anchor against the new layout table. Queued (not
            // inline) so the Viewbox has re-measured the resized canvas
            // before anchors translate.
            QueueAnnotationRebuild();
            PickBoundsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Where a target's control is drawn (#574): the art that
        /// flashes while the target records. A raw row names its art through
        /// the wire table, a direction is its axis, and a stick's axes and
        /// its button are the stick. A stick is round, and so is a button
        /// whose art is about as wide as it is tall.</summary>
        public bool TryGetPickBounds(string target, out Rect bounds, out bool round)
        {
            bounds = default;
            round = false;
            if (string.IsNullOrEmpty(target) || _pickRects.Count == 0) return false;
            if (target.StartsWith("Raw", StringComparison.Ordinal))
            {
                target = NintendoPreviewMap.ArtRole(NintendoPreviewMap.ToPreview(target, _vm?.ProfileId));
                if (string.IsNullOrEmpty(target)) return false;
            }
            if (target.EndsWith("Neg", StringComparison.Ordinal)) target = target[..^3];
            string name = target;
            if (!_pickRects.TryGetValue(name, out Rect drawn))
            {
                name = ResolveFlashTarget(target);
                if (!_pickRects.TryGetValue(name, out drawn)) return false;
            }
            _elementTypes.TryGetValue(name, out var kind);
            double shape = drawn.Width / drawn.Height;
            round = kind == OverlayElementType.StickRing
                || (kind == OverlayElementType.Button && shape > 0.8 && shape < 1.25);
            return PicturePick.TryMap(ModelCanvas, this, drawn, out bounds);
        }

        /// <summary>The touchpad-click sprite each 2D asset folder ships, or
        /// null for a folder with no single-touchpad preview art. Keyed on the
        /// folder because the art family and the folder name diverge (the
        /// DualSense Edge folder carries the DualSense sprites).</summary>
        internal static string TouchpadClickSprite(string folder) => folder switch
        {
            "DS4" => "DS4_Touchpad_Click.png",
            "DualSense" or "DUALSENSEEDGE" => "DualSense_Touchpad_Click.png",
            _ => null,
        };

        private void BuildTouchpadPreview(OverlayElement ov, string modelName)
        {
            // Full-zone touchpad-click highlight, hidden by default. Shown when
            // the TouchpadClick button is held, on hover (lower opacity), and
            // during the Map All flash. Uses the folder's touchpad-click
            // PNG at the layout-defined Touchpad rectangle so it lines up with
            // the visible touchpad surface on the rendered controller body.
            //
            // The sprite's stem is the ART family, not the folder: the Edge
            // has its own folder but ships the DualSense sprites, so
            // interpolating the folder name asked for a file that does not
            // exist and the preview never built.
            // The click highlight needs the one-pad sprite; the finger dots
            // do NOT, and returning here for want of it is what left every
            // Steam controller without a touch point. A two-pad layout ships
            // per-side click art instead, which lights through the button
            // path, so it takes the dots and skips the highlight.
            string stem = TouchpadClickSprite(modelName);
            if (stem != null)
            {
                string clickPng = $"2DModels/{modelName}/{stem}";
                _touchpadClickHighlight = CreateImage(EmbeddedBitmaps.Load(clickPng), ov.X, ov.Y, ov.Width, ov.Height);
                _touchpadClickHighlight.IsHitTestVisible = false;
                _touchpadClickHighlight.Visibility = Visibility.Collapsed;
                Panel.SetZIndex(_touchpadClickHighlight, 6);
                ModelCanvas.Children.Add(_touchpadClickHighlight);
            }

            const double dotDiameter = 22;
            _touchpadFinger0Dot = new Ellipse
            {
                Width = dotDiameter,
                Height = dotDiameter,
                Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x66, 0x00)), // orange
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            _touchpadFinger1Dot = new Ellipse
            {
                Width = dotDiameter,
                Height = dotDiameter,
                Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x00, 0x66, 0xFF)), // blue
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Panel.SetZIndex(_touchpadFinger0Dot, 7);
            Panel.SetZIndex(_touchpadFinger1Dot, 7);
            ModelCanvas.Children.Add(_touchpadFinger0Dot);
            ModelCanvas.Children.Add(_touchpadFinger1Dot);
        }

        private void UpdateTouchpadPreview()
        {
            if (_touchpadFinger0Dot == null || _touchpadFinger1Dot == null)
                return;

            // Don't overwrite hover state — HitArea_MouseEnter sets the
            // highlight visible at 0.4 opacity for the click-mapping
            // affordance and HitArea_MouseLeave restores via _dirty=true.
            // Same goes for the Map All flash animation: FlashTick toggles
            // visibility on the same rectangle, and writing here every render
            // frame would race with it.
            bool flashClaimsTouchpad = _flashTarget == "TouchpadClick";
            if (_touchpadClickHighlight != null
                && _hoverTarget != "Touchpad" && _hoverTarget != "TouchpadClick"
                && !flashClaimsTouchpad)
            {
                _touchpadClickHighlight.Visibility = _vm.TouchpadClickPressed
                    ? Visibility.Visible : Visibility.Collapsed;
                _touchpadClickHighlight.Opacity = 1.0;
            }

            UpdateFingerDot(_touchpadFinger0Dot, _touchpadOverlay, _vm.TouchpadFinger0Down,
                _vm.TouchpadFinger0X, _vm.TouchpadFinger0Y);
            UpdateFingerDot(_touchpadFinger1Dot, _touchpadOverlay1, _vm.TouchpadFinger1Down,
                _vm.TouchpadFinger1X, _vm.TouchpadFinger1Y);
        }

        private void UpdateFingerDot(Ellipse dot, OverlayElement pad, bool down,
            double normX, double normY)
        {
            if (pad == null)
            {
                dot.Visibility = Visibility.Collapsed;
                return;
            }
            if (!down)
            {
                dot.Visibility = Visibility.Collapsed;
                return;
            }
            dot.Visibility = Visibility.Visible;
            _padAreas.TryGetValue(pad.TargetName, out var area);
            Point at = FingerPoint(pad, area, normX, normY);
            Canvas.SetLeft(dot, at.X - dot.Width / 2);
            Canvas.SetTop(dot, at.Y - dot.Height / 2);
        }

        /// <summary>The canvas point a finger's reading stands for on a
        /// pad.</summary>
        internal static Point FingerPoint(OverlayElement pad, PadTouchArea area, double normX, double normY)
        {
            // A reading runs along the pad's own edges. On a canted pad
            // those are its frame's, not the box's.
            if (pad.Frame is { } frame)
            {
                var (x, y) = frame.At(normX, normY);
                normX = (x - pad.X) / pad.Width;
                normY = (y - pad.Y) / pad.Height;
            }
            // Pulled onto the pad's own touch area. The layout entry is a
            // bounding BOX, and a pad is only rarely a box: the 2015 pads are
            // discs and the 2026 pads are rounded squares canted a few
            // degrees, so a corner of the box is off the pad and a touch
            // reported near the rim drew its dot in mid-air. The area is
            // measured from the pad's own click art, which is why this needs
            // no per-layout shape table.
            if (area != null) (normX, normY) = area.Clamp(normX, normY);
            return new Point(pad.X + normX * pad.Width, pad.Y + normY * pad.Height);
        }

        /// <summary>Builds the hit-zone clip from the generator's normalized
        /// polygon groups ("x,y x,y ...;x,y ..."), scaled to the rendered
        /// entry size. Culture-invariant parse; frozen for sharing.</summary>
        private static Geometry BuildHitGeometry(string hitPath, double w, double h)
        {
            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = sg.Open())
            {
                foreach (var poly in hitPath.Split(';'))
                {
                    var pts = poly.Split(' ');
                    Point Parse(string t)
                    {
                        int c = t.IndexOf(',');
                        return new Point(
                            double.Parse(t.Substring(0, c), System.Globalization.CultureInfo.InvariantCulture) * w,
                            double.Parse(t.Substring(c + 1), System.Globalization.CultureInfo.InvariantCulture) * h);
                    }
                    if (pts.Length < 3) continue;
                    ctx.BeginFigure(Parse(pts[0]), isFilled: true, isClosed: true);
                    for (int i = 1; i < pts.Length; i++)
                        ctx.LineTo(Parse(pts[i]), isStroked: false, isSmoothJoin: false);
                }
            }
            sg.Freeze();
            return sg;
        }

        // Bitmap loading lives in EmbeddedBitmaps (shared with the PadPage
        // lightbar preview, #175): assembly .g.resources stream, never
        // pack:// URIs, which crash on .NET 10 single-file publish.
        private static Image CreateImage(BitmapSource bitmap, double x, double y, double w, double h)
        {
            if (bitmap == null)
            {
                // Resource not found. Return an empty placeholder to avoid a crash.
                return new PadForge.Controls.DecorativeImage { Width = w, Height = h };
            }
            var img = new PadForge.Controls.DecorativeImage
            {
                Source = bitmap,
                Width = w,
                Height = h,
                Stretch = Stretch.Fill,
            };
            Canvas.SetLeft(img, x);
            Canvas.SetTop(img, y);
            return img;
        }

        // ─────────────────────────────────────────────
        //  Render-frame batched update
        // ─────────────────────────────────────────────

        private void OnRendering(object sender, EventArgs e)
        {
            // Retained-page guard (see ControllerModelView.OnRendering): skip
            // the overlay repaint while hidden; _dirty catches up on the first
            // visible frame.
            // Iconic gate: IsVisible stays TRUE while the window is
            // minimized, so without this the overlay repainted per display
            // frame while nothing could render.
            if (!IsVisible || PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;
            if (!_dirty || _vm == null || _loadedModel == null)
                return;
            _dirty = false;

            UpdateButtons();
            UpdateTriggers();
            UpdateSticks();
            UpdateTouchpadPreview();
            UpdateAnnotationChipLights();
        }

        private void UpdateButtons()
        {
            SetOverlayVisible("ButtonA", _vm.ButtonA);
            SetOverlayVisible("ButtonB", _vm.ButtonB);
            SetOverlayVisible("ButtonX", _vm.ButtonX);
            SetOverlayVisible("ButtonY", _vm.ButtonY);
            SetOverlayVisible("DPadUp", _vm.DPadUp);
            SetOverlayVisible("DPadDown", _vm.DPadDown);
            SetOverlayVisible("DPadLeft", _vm.DPadLeft);
            SetOverlayVisible("DPadRight", _vm.DPadRight);
            SetOverlayVisible("LeftShoulder", _vm.LeftShoulder);
            SetOverlayVisible("RightShoulder", _vm.RightShoulder);
            SetOverlayVisible("ButtonBack", _vm.ButtonBack);
            SetOverlayVisible("ButtonStart", _vm.ButtonStart);
            SetOverlayVisible("ButtonGuide", _vm.ButtonGuide);
            SetOverlayVisible("ButtonShare", _vm.ButtonShare);
            SetOverlayVisible("ButtonMute", _vm.ButtonMute);
            SetOverlayVisible("LeftPaddle", _vm.LeftPaddle);
            SetOverlayVisible("RightPaddle", _vm.RightPaddle);
            SetOverlayVisible("LeftFunction", _vm.LeftFunction);
            SetOverlayVisible("RightFunction", _vm.RightFunction);
            SetOverlayVisible("ButtonC", _vm.ButtonC);
            SetStickCapVisible("LeftThumbButton", _vm.LeftThumbButton, _vm.LeftStickTouch);
            SetStickCapVisible("RightThumbButton", _vm.RightThumbButton, _vm.RightStickTouch);
            SetOverlayVisible("ButtonQuickAccess", _vm.ButtonQuickAccess);
            SetOverlayVisible("Paddle1", _vm.Paddle1);
            SetOverlayVisible("Paddle2", _vm.Paddle2);
            SetOverlayVisible("Paddle3", _vm.Paddle3);
            SetOverlayVisible("Paddle4", _vm.Paddle4);
            SetOverlayVisible("LeftGrip", _vm.LeftGrip);
            SetOverlayVisible("RightGrip", _vm.RightGrip);
            SetOverlayVisible("LeftTouchpadClick", _vm.LeftTouchpadClick);
            SetOverlayVisible("RightTouchpadClick", _vm.RightTouchpadClick);
        }

        private void UpdateTriggers()
        {
            SetTriggerFill("LeftTrigger", _vm.LeftTrigger);
            SetTriggerFill("RightTrigger", _vm.RightTrigger);
        }

        private void UpdateSticks()
        {
            // Normalize short (-32768..32767) to -1..1
            double lx = _vm.RawThumbLX / 32767.0;
            double ly = _vm.RawThumbLY / 32767.0;
            double rx = _vm.RawThumbRX / 32767.0;
            double ry = _vm.RawThumbRY / 32767.0;

            if (_stickTransforms.TryGetValue("LeftThumbRing", out var lt))
            {
                lt.X = lx * _stickMaxTravel;
                lt.Y = -ly * _stickMaxTravel; // Y is inverted (up = negative in screen coords)
            }
            if (_stickTransforms.TryGetValue("RightThumbRing", out var rt))
            {
                rt.X = rx * _stickMaxTravel;
                rt.Y = -ry * _stickMaxTravel;
            }
        }

        /// <summary>How strongly a touched stick top shows its cap's art, where
        /// a click shows it whole. The 3D preview's twin is
        /// ControllerModelView.StickTouchGlow.</summary>
        internal const double StickTouchOpacity = 0.4;

        /// <summary>A stick's cap: full art while clicked, a faint wash while a
        /// finger rests on a capacitive top (Steam Deck, 2026 Steam
        /// Controller), nothing otherwise. The art has no touch state of its
        /// own, so the click art at partial strength stands for it.</summary>
        private void SetStickCapVisible(string target, bool clicked, bool touched)
        {
            if (!_overlayImages.TryGetValue(target, out var img)) return;
            if (_flashTarget == target || _hoverTarget == target) return;
            bool show = clicked || touched;
            img.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) img.Opacity = clicked ? 1.0 : StickTouchOpacity;
        }

        private void SetOverlayVisible(string target, bool visible)
        {
            if (_overlayImages.TryGetValue(target, out var img))
            {
                if (_flashTarget == target || _hoverTarget == target) return;
                img.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible) img.Opacity = 1.0;
            }
        }

        private void SetTriggerFill(string target, double value)
        {
            if (_triggerClips.TryGetValue(target, out var clip) &&
                _overlayImages.TryGetValue(target, out var img))
            {
                if (_flashTarget == target || _hoverTarget == target) return;
                double h = img.Height;
                double w = img.Width;
                double v = Math.Clamp(value, 0.0, 1.0);
                double clipY = h * (1.0 - v);
                clip.Rect = new Rect(0, clipY, w, h - clipY);
                img.Opacity = 1.0;
            }
        }

        // ─────────────────────────────────────────────
        //  Click-to-record (via hit-test rectangles)
        // ─────────────────────────────────────────────

        private void HitArea_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Rectangle rect && rect.Tag is string target)
            {
                ControllerElementRecordRequested?.Invoke(this, ClickTargetAt(rect, target, e.GetPosition(rect)));
                e.Handled = true;
            }
        }

        /// <summary>What a click at <paramref name="pos"/> on a hit area
        /// records: a stick ring's direction or click by where it lands, a
        /// touchpad's click, or the area's own target.</summary>
        private string ClickTargetAt(Rectangle rect, string target, Point pos)
        {
            _elementTypes.TryGetValue(target, out var elemType);
            if (elemType == OverlayElementType.StickRing)
                return DetermineAxisFromQuadrant(pos, rect.Width, rect.Height, target);
            if (elemType == OverlayElementType.Touchpad)
            {
                // Touchpad surface routes to the click button. This is the
                // affordance for binding the touchpad-press button via the
                // big visible region rather than the narrow strip above.
                // On a two-pad layout that is the click of THIS pad. A
                // fixed "TouchpadClick" named a control no Valve layout
                // has, so clicking either pad bound nothing.
                return _padClickTarget.TryGetValue(target, out var side) ? side : "TouchpadClick";
            }
            return target;
        }

        private static string DetermineAxisFromQuadrant(Point pos, double w, double h, string stickTarget)
        {
            double cx = w / 2, cy = h / 2;
            double dx = pos.X - cx, dy = pos.Y - cy;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double radius = Math.Min(w, h) / 2;

            bool isLeft = stickTarget == "LeftThumbRing";

            // Center click → stick button (L3/R3)
            if (dist < radius * 0.3)
                return isLeft ? "LeftThumbButton" : "RightThumbButton";

            string xAxis = isLeft ? "LeftThumbAxisX" : "RightThumbAxisX";
            string yAxis = isLeft ? "LeftThumbAxisY" : "RightThumbAxisY";

            if (Math.Abs(dx) >= Math.Abs(dy))
                return dx >= 0 ? xAxis : xAxis + "Neg";
            else
                return dy >= 0 ? yAxis : yAxis + "Neg"; // Down = positive Y (screen coords, inverted by Step 3)
        }

        // ─────────────────────────────────────────────
        //  Hover highlight (via hit-test rectangles)
        // ─────────────────────────────────────────────

        private void HitArea_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is Rectangle rect && rect.Tag is string target)
            {
                _elementTypes.TryGetValue(target, out var elemType);

                // Sticks are always visible — skip hover ghost
                if (elemType == OverlayElementType.StickRing)
                    return;

                if (_flashTarget == target) return;

                // Touchpad family has no per-element overlay image (the zone
                // is rendered by the click highlight rectangle from
                // BuildTouchpadPreview), and the click strip's hit rect
                // extends above the pad surface, so both targets show that
                // rectangle at low opacity for the hover affordance. This
                // must run before the overlay-image lookup: the strip has no
                // image, and bailing there left its exclusive band with a
                // hand cursor and no highlight.
                if (elemType == OverlayElementType.Touchpad || target == "TouchpadClick")
                {
                    if (_touchpadClickHighlight != null)
                    {
                        _hoverTarget = target;
                        _touchpadClickHighlight.Visibility = Visibility.Visible;
                        _touchpadClickHighlight.Opacity = 0.4;
                        return;
                    }
                    // Two pads: there is no shared highlight to show,
                    // because each pad ships its own click art, so the
                    // hover lights that side's sprite. _hoverTarget names
                    // the SPRITE, not the zone, so the per-frame
                    // SetOverlayVisible leaves it alone until the pointer
                    // leaves. Without this every Valve layout hovered its
                    // pads onto an image the layout never gave them, which
                    // showed nothing at all.
                    if (_padClickTarget.TryGetValue(target, out var side)
                        && _overlayImages.TryGetValue(side, out var sideImg))
                    {
                        _hoverTarget = side;
                        sideImg.Visibility = Visibility.Visible;
                        sideImg.Opacity = 0.4;
                        return;
                    }
                }

                if (!_overlayImages.TryGetValue(target, out var img))
                    return;

                _hoverTarget = target;
                img.Visibility = Visibility.Visible;
                img.Opacity = 0.4;

                // For triggers, show full image during hover (override clip)
                if (_triggerClips.TryGetValue(target, out var clip))
                    clip.Rect = new Rect(0, 0, img.Width, img.Height);
            }
        }

        private void HitArea_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is Rectangle rect && rect.Tag is string target &&
                _stickHighlights.TryGetValue(target, out var highlight))
            {
                highlight.Visibility = Visibility.Collapsed;
                highlight.Clip = null;
            }
            _hoverTarget = null;
            _dirty = true; // Next render frame restores proper state
        }

        private void StickHitArea_MouseMove(object sender, MouseEventArgs e)
        {
            if (sender is not Rectangle rect || rect.Tag is not string target)
                return;
            if (!_stickHighlights.TryGetValue(target, out var highlight))
                return;

            // Hit rect is stick ring coords; highlight image is stick click coords (slightly larger)
            // Compute clip in the highlight image's local coordinate space
            double hw = highlight.Width, hh = highlight.Height;
            double hcx = hw / 2, hcy = hh / 2;
            double hrx = hw / 2, hry = hh / 2;

            // Mouse position relative to stick ring hit rect
            var pos = e.GetPosition(rect);
            double rw = rect.Width, rh = rect.Height;
            double rcx = rw / 2, rcy = rh / 2;
            double dx = pos.X - rcx, dy = pos.Y - rcy;
            double rdist = Math.Sqrt(dx * dx / (rcx * rcx) + dy * dy / (rcy * rcy));
            double centerR = 0.3;

            Geometry clip;
            if (rdist < centerR)
            {
                clip = new EllipseGeometry(new Point(hcx, hcy), hrx * centerR, hry * centerR);
            }
            else
            {
                var fullEllipse = new EllipseGeometry(new Point(hcx, hcy), hrx, hry);
                var centerEllipse = new EllipseGeometry(new Point(hcx, hcy), hrx * centerR, hry * centerR);

                Rect halfRect;
                if (Math.Abs(dx) >= Math.Abs(dy))
                    halfRect = dx >= 0
                        ? new Rect(hcx, 0, hw / 2, hh)
                        : new Rect(0, 0, hw / 2, hh);
                else
                    halfRect = dy >= 0
                        ? new Rect(0, hcy, hw, hh / 2)
                        : new Rect(0, 0, hw, hh / 2);

                var quadrant = new CombinedGeometry(GeometryCombineMode.Intersect,
                    fullEllipse, new RectangleGeometry(halfRect));
                clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                    quadrant, centerEllipse);
            }

            highlight.Clip = clip;
            highlight.Visibility = Visibility.Visible;
        }

        // ─────────────────────────────────────────────
        //  Flash animation (Map All)
        // ─────────────────────────────────────────────

        private void UpdateFlashTarget(string target)
        {
            StopFlash();
            if (string.IsNullOrEmpty(target)) return;

            // A Nintendo slot's CurrentRecordingTarget is a raw grid name
            // (RawBtn1, RawAxis0Neg); the flash machinery below speaks the
            // preview element grammar. Translate back before resolving.
            if (target.StartsWith("Raw", StringComparison.Ordinal))
            {
                target = NintendoPreviewMap.ArtRole(NintendoPreviewMap.ToPreview(target, _vm?.ProfileId));
                if (string.IsNullOrEmpty(target)) return;
            }

            _flashRawTarget = target;
            _flashTarget = ResolveFlashTarget(target);

            // For stick axes, compute and store the quadrant clip
            _flashStickClip = null;
            if (IsStickAxisTarget(target) && _stickHighlights.TryGetValue(_flashTarget, out var highlight))
            {
                _flashStickClip = GetStickQuadrantClip(target, highlight.Width, highlight.Height);
                highlight.Clip = _flashStickClip;
                highlight.Opacity = 0.4;
            }

            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _flashTimer.Tick += FlashTick;
            _flashTimer.Start();
            FlashTick(null, EventArgs.Empty);
        }

        private string ResolveFlashTarget(string target)
        {
            if (target.Contains("LeftThumbAxis")) return "LeftThumbRing";
            if (target.Contains("RightThumbAxis")) return "RightThumbRing";
            if (target == "LeftThumbButton") return "LeftThumbRing";
            if (target == "RightThumbButton") return "RightThumbRing";
            return target;
        }

        private static bool IsStickAxisTarget(string target) =>
            target.Contains("ThumbAxis") || target == "LeftThumbButton" || target == "RightThumbButton";

        private static Geometry GetStickQuadrantClip(string target, double w, double h)
        {
            double cx = w / 2, cy = h / 2;
            double rx = w / 2, ry = h / 2;
            double centerR = 0.3;
            var fullEllipse = new EllipseGeometry(new Point(cx, cy), rx, ry);
            var centerEllipse = new EllipseGeometry(new Point(cx, cy), rx * centerR, ry * centerR);

            if (target == "LeftThumbButton" || target == "RightThumbButton")
                return centerEllipse;

            // Determine quadrant from axis name
            Rect halfRect;
            if (target.Contains("AxisX"))
            {
                bool neg = target.EndsWith("Neg");
                halfRect = neg
                    ? new Rect(0, 0, w / 2, h)        // Left
                    : new Rect(cx, 0, w / 2, h);      // Right
            }
            else // AxisY
            {
                bool neg = target.EndsWith("Neg");
                halfRect = neg
                    ? new Rect(0, 0, w, h / 2)        // Top (Neg = up in screen coords)
                    : new Rect(0, cy, w, h / 2);      // Bottom
            }

            var quadrant = new CombinedGeometry(GeometryCombineMode.Intersect,
                fullEllipse, new RectangleGeometry(halfRect));
            return new CombinedGeometry(GeometryCombineMode.Exclude,
                quadrant, centerEllipse);
        }

        private void FlashTick(object sender, EventArgs e)
        {
            _flashOn = !_flashOn;
            if (_flashTarget == null) return;

            // Stick axis/button targets: flash the quadrant highlight image
            if (IsStickAxisTarget(_flashRawTarget) && _stickHighlights.TryGetValue(_flashTarget, out var highlight))
            {
                // Re-apply clip on every tick to guard against it being cleared
                if (_flashStickClip != null)
                    highlight.Clip = _flashStickClip;
                highlight.Visibility = _flashOn ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            // Touchpad-click target uses the rectangle highlight built in
            // BuildTouchpadPreview (the layout has no per-element PNG asset
            // for the touch surface, so the standard _overlayImages flow
            // doesn't render anything visible).
            if (_flashTarget == "TouchpadClick" && _touchpadClickHighlight != null)
            {
                _touchpadClickHighlight.Visibility = _flashOn ? Visibility.Visible : Visibility.Collapsed;
                _touchpadClickHighlight.Opacity = 1.0;
                return;
            }

            // All other targets: flash the overlay image
            if (_overlayImages.TryGetValue(_flashTarget, out var img))
            {
                _elementTypes.TryGetValue(_flashTarget, out var elemType);

                if (elemType == OverlayElementType.StickRing)
                {
                    img.Opacity = _flashOn ? 1.0 : 0.2;
                }
                else if (_triggerClips.TryGetValue(_flashTarget, out var clip))
                {
                    // A trigger flashes through its CLIP, full to empty, the
                    // same channel its live level uses. Toggling Visibility
                    // here instead left the image Collapsed whenever the
                    // flash happened to stop on an off phase, because the
                    // restore path's trigger branch only resets the clip and
                    // never puts Visibility back.
                    img.Visibility = Visibility.Visible;
                    img.Opacity = 1.0;
                    clip.Rect = _flashOn
                        ? new Rect(0, 0, img.Width, img.Height)
                        : new Rect(0, img.Height, img.Width, 0);
                }
                else
                {
                    img.Visibility = _flashOn ? Visibility.Visible : Visibility.Collapsed;
                    if (_flashOn) img.Opacity = 1.0;
                }
            }
        }

        private void StopFlash()
        {
            if (_flashTimer != null)
            {
                _flashTimer.Stop();
                _flashTimer.Tick -= FlashTick;
                _flashTimer = null;
            }

            // Hide stick quadrant highlight (don't clear clip — UpdateFlashTarget will set it fresh)
            if (_flashTarget != null && _stickHighlights.TryGetValue(_flashTarget, out var highlight))
            {
                highlight.Visibility = Visibility.Collapsed;
            }
            _flashStickClip = null;

            // Touchpad rectangle: hide so UpdateTouchpadPreview's next frame
            // can set the press-state-driven visibility cleanly.
            if (_flashTarget == "TouchpadClick" && _touchpadClickHighlight != null)
            {
                _touchpadClickHighlight.Visibility = Visibility.Collapsed;
                _touchpadClickHighlight.Opacity = 1.0;
            }

            // Restore the flashed element to its default state
            if (_flashTarget != null && _overlayImages.TryGetValue(_flashTarget, out var img))
            {
                _elementTypes.TryGetValue(_flashTarget, out var elemType);

                if (_triggerClips.TryGetValue(_flashTarget, out var clip))
                {
                    clip.Rect = new Rect(0, img.Height, img.Width, 0);
                }
                else if (elemType == OverlayElementType.StickRing)
                {
                    img.Visibility = Visibility.Visible;
                }
                else
                {
                    img.Visibility = Visibility.Collapsed;
                }
                img.Opacity = 1.0;
            }
            _flashTarget = null;
            _flashRawTarget = null;
            _flashOn = false;
            _dirty = true;
        }
    }
}
