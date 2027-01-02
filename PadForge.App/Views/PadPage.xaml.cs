using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.ComponentModel;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views
{
    public partial class PadPage : UserControl
    {
        /// <summary>
        /// Raised when the user clicks a controller element to start recording.
        /// The string argument is the TargetSettingName (e.g., "ButtonA", "LeftTrigger").
        /// </summary>
        public event EventHandler<string> ControllerElementRecordRequested;

        /// <summary>What a click on a cell of the mappings list asks for.</summary>
        public sealed class ListCellRecordArgs : EventArgs
        {
            public ListCellRecordArgs(MappingItem row, RowTag tag, Guid device)
            {
                Row = row;
                Tag = tag;
                Device = device;
            }

            /// <summary>The row the cell is in.</summary>
            public MappingItem Row { get; }

            /// <summary>The tag that was clicked, whose input is recorded
            /// again, or null for a click beside the tags, which records
            /// another input.</summary>
            public RowTag Tag { get; }

            /// <summary>The device of the cell's column, the one to listen
            /// to. Empty for the column of sources that name no device.</summary>
            public Guid Device { get; }
        }

        /// <summary>Raised when the user clicks a cell of the mappings list
        /// to record for its row from the cell's device.</summary>
        public event EventHandler<ListCellRecordArgs> ListCellRecordRequested;

        /// <summary>Raised by the header's power button (#574) with the
        /// slot's index and the state to give it, as the flame on the
        /// slot's Home card raises its own.</summary>
        public event EventHandler<(int SlotIndex, bool IsEnabled)> SlotEnabledToggled;

        /// <summary>Raised by the header's Add Device button (#574). The
        /// Devices page is where a device is given to a controller.</summary>
        public event EventHandler AddDeviceRequested;

        /// <summary>Raised with the slot's index when Delete is picked from
        /// the header's More menu. MainWindow deletes the controller, as it
        /// does for the X on the controller's Home card.</summary>
        public event EventHandler<int> DeleteRequested;

        /// <summary>Raised with the slot's index and the device when the X on
        /// a device's pill under Driven by is confirmed (#611). MainWindow
        /// takes the device off the controller, as the controller's chip under
        /// Used By on the Devices page does.</summary>
        public event EventHandler<(int SlotIndex, Guid Device)> UnassignDeviceRequested;

        private PadViewModel _currentPadVm;

        /// <summary>RecorderService reference set by MainWindow at startup
        /// so the shift activator dialog's Record buttons can drive a
        /// freeform recording session through the existing infrastructure.
        /// Static so the dialog handlers can read it without threading a
        /// service reference through every code path.</summary>
        public static PadForge.Services.RecorderService Recorder { get; set; }

        /// <summary>Static InputService reference set by MainWindow, used
        /// by the Touchpad group's recorder dialog + delete-gesture handlers
        /// to add / remove custom gestures from the active profile.</summary>
        public static PadForge.Services.InputService InputService { get; set; }

        /// <summary>
        /// Currently-subscribed <see cref="ExtendedSlotConfig"/> for the active
        /// PadViewModel. Tracked separately from <see cref="_currentPadVm"/>
        /// because <see cref="ApplyProfile"/>'s <c>ApplyExtendedConfigs</c> path
        /// mutates <c>cfg.Customize</c> / <c>cfg.OemNameOverride</c> /
        /// <c>cfg.ProductString</c> on the active slot directly, without
        /// changing DataContext or OutputType. We subscribe to PropertyChanged
        /// on the config instance so the Extended config bar refreshes when
        /// those fields move under us. See recipe
        /// <c>extended-config-bar-profile-switch-stale-ui-recipe.md</c> /
        /// issue #73.
        /// </summary>
        private PadForge.ViewModels.ExtendedSlotConfig _currentExtendedConfig;
        private PadForge.ViewModels.MidiSlotConfig _currentMidiConfig;

        /// <summary>Currently-subscribed MappedDeviceInfo for the selected
        /// device, tracked so the lightbar preview's Battery mode can follow
        /// the slow-lane BatteryText refresh (#167). Re-pointed on
        /// DataContext change and on SelectedMappedDevice change.</summary>
        private PadViewModel.MappedDeviceInfo _currentSelectedDeviceInfo;

        // Lightbar preview scene (#175): BuildLightbarPreview composes the
        // Gamepad-Asset-Pack 2D art into LightbarPreviewHost and stores the
        // animation targets here; SyncLightbarPreview is their only other
        // writer. The lit group carries the bloom effect and takes the
        // opacity animations (Breathing / Strobe); every strip Rectangle
        // shares one Fill brush so a single color animation drives all
        // elements (Rainbow lockstep). The nullable family flag tracks the
        // last-built scene so slot / tab churn never reloads bitmaps.
        private Canvas _lightbarLitGroup;
        private System.Windows.Shapes.Rectangle[] _lightbarRects;
        private Brush _lightbarFill;
        private System.Windows.Media.Effects.DropShadowEffect _lightbarBloom;
        private bool? _lightbarBuiltFamilyIsDs4;

        // Load-once bitmap cache for the preview (static: families are
        // fixed, PadPage instances come and go with navigation).
        private static System.Windows.Media.Imaging.BitmapImage _lightbarDs5Base;
        private static System.Windows.Media.Imaging.BitmapImage _lightbarDs5Mask;
        private static System.Windows.Media.Imaging.BitmapImage _lightbarDs4Base;
        private static System.Windows.Media.Imaging.BitmapImage _lightbarDs4FrontMask;
        private static System.Windows.Media.Imaging.BitmapImage _lightbarDs4RearMask;

        public PadPage()
        {
            InitializeComponent();
            Loaded += PadPage_Loaded;
            Unloaded += PadPage_Unloaded;
            // Pages are shown and hidden, never unloaded: the Screen Color
            // status timer follows the page's visibility.
            IsVisibleChanged += (_, _) => SyncScreenColorStatus();
            // Held weakly by Strings, so no unsubscribe is owed.
            Strings.CultureChanged += SizeFirstRows;
            Strings.CultureChanged += RewordComposedLines;
            DataContextChanged += OnDataContextChanged;
            // Each picture says when a control it draws has moved, and the
            // ring on the picked control moves with it (#574).
            foreach (var picture in PicturesWithPick())
                picture.PickBoundsChanged += OnPickBoundsChanged;
            // The controller stands clear of the touch sensors under it.
            TouchSensors.PickBoundsChanged += (_, _) => SyncPictureFoot();
            TouchSensors.SizeChanged += (_, _) => SyncPictureFoot();
            ControllerModel3D.LegendHeightChanged += (_, _) => SyncButtonsLayout();
            ControllerModel2D.LegendHeightChanged += (_, _) => SyncButtonsLayout();
            EqCurve.SizeChanged += (_, e) => AreEqBandsNarrow = e.NewSize.Width < EqBandWidth;
            // A click on the picture that lands on no control lets go of the
            // picked one, and so does Escape. The release is heard however a
            // picture handled it: the 3D model marks its own as handled.
            PictureHost.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(PictureHost_MouseLeftButtonUp), true);
            KeyDown += PadPage_KeyDown;
        }

        /// <summary>Hands the header the view model that knows each slot's
        /// state (#574). The power button and its state word read
        /// <see cref="DashboardViewModel.SelectedSlotSummary"/>, the summary
        /// the slot's Home card shows, so the page and the card never
        /// disagree. MainWindow calls it once at startup.</summary>
        public void BindSlotState(DashboardViewModel dashboard)
        {
            SlotPowerHost.DataContext = dashboard;
        }

        /// <summary>Hands the header the view model that knows SteamVR's
        /// state (#574), which a VR slot's header says after its name.
        /// MainWindow calls it once at startup, and its periodic refresh
        /// keeps the state current.</summary>
        public void BindSteamVrState(SettingsViewModel settings)
        {
            SteamVrStateHost.DataContext = settings;
        }

        // ─────────────────────────────────────────────
        //  The first rows of a stick's and a trigger's card (#574)
        // ─────────────────────────────────────────────

        /// <summary>The label column of a stick's and a trigger's first
        /// rows: the board's 96 at the least and 150 at the most, where a
        /// label wraps. The rest of such a row (a slider, a value box, a
        /// unit and a reset) takes 264 where the rows stand in a column
        /// beside the card's live view.</summary>
        internal const double FirstRowLabelLeast = 96, FirstRowLabelMost = 150, FirstRowRest = 264;

        /// <summary>What the Clone Device 1:1 confirm asks: the device, and
        /// the layout the slot takes, each kind counted in the Devices page's
        /// words ("1 axis", "12 buttons").</summary>
        internal static string CloneConfirmText(string deviceName, int axes, int buttons, int povs)
            => string.Format(Strings.Instance.Pad_ExtendedClone_Confirm_Format, deviceName,
                Strings.Counted(nameof(Strings.Devices_Caps_Axes_Format), axes),
                Strings.Counted(nameof(Strings.Devices_Caps_Buttons_Format), buttons),
                Strings.Counted(nameof(Strings.Devices_Caps_Povs_Format), povs));

        /// <summary>The paragraph under it when the device has more inputs
        /// than an Extended controller carries: how many of each kind were
        /// mapped, out of the device's own count of that kind.</summary>
        internal static string CloneOverflowText(int axesMapped, int axesAvailable, int buttonsMapped,
            int buttonsAvailable, int povsMapped, int povsAvailable)
            => string.Format(Strings.Instance.Pad_ExtendedClone_Overflow_Format,
                axesMapped, Strings.Counted(nameof(Strings.Devices_Caps_Axes_Format), axesAvailable),
                buttonsMapped, Strings.Counted(nameof(Strings.Devices_Caps_Buttons_Format), buttonsAvailable),
                povsMapped, Strings.Counted(nameof(Strings.Devices_Caps_Povs_Format), povsAvailable));

        /// <summary>The label column's width for labels of these widths: the
        /// widest and two more, so a label never wraps for the part of a
        /// pixel the text was measured short by, within the two bounds.</summary>
        internal static double FirstRowLabelWidth(IEnumerable<double> labelWidths)
        {
            double widest = 0;
            foreach (double width in labelWidths) widest = Math.Max(widest, width);
            return Math.Clamp(Math.Ceiling(widest + 2), FirstRowLabelLeast, FirstRowLabelMost);
        }

        /// <summary>The parts of a stick's live view, across: its well's two
        /// edges (a padding of 16 and a line of 1 each), the radar, the
        /// gap after it, and in the readings a column for each axis and
        /// the captions' column, which is as wide as the wider caption and
        /// 8 more, 38 at the least.</summary>
        internal const double StickWellEdges = 34, StickRadarWidth = 212, StickWellGap = 18, StickAxisColumn = 112,
            StickCaptionLeast = 38, StickCaptionRest = 8;

        /// <summary>The least width a stick's live view takes beside its
        /// settings, for captions of these widths: the radar with the
        /// readings beside it, in the well. English's two captions keep the
        /// column at its least, and the view takes 526.</summary>
        internal static double StickLiveLeast(IEnumerable<double> captionWidths)
        {
            double widest = 0;
            foreach (double width in captionWidths) widest = Math.Max(widest, width);
            double captions = Math.Max(StickCaptionLeast, Math.Ceiling(widest) + StickCaptionRest);
            return StickWellEdges + StickRadarWidth + StickWellGap + captions + 2 * StickAxisColumn;
        }

        /// <summary>Sizes that column to the language. The labels of the
        /// section's first rows are measured in the section's own face and
        /// size, and the section's two numbers (FirstRowLabelWidth and the one
        /// after it in PadPage.xaml) are set from the widest. The section's third
        /// number, the least width of a stick's live view beside its
        /// settings, is set from the readings' two captions, measured in
        /// their own face and size. It runs when the page is shown and when
        /// the language changes. English keeps the board's 96 and 360, and
        /// 526.</summary>
        private void SizeFirstRows()
        {
            var s = Strings.Instance;
            var typeface = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(SticksSectionScroll),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double size = System.Windows.Documents.TextElement.GetFontSize(SticksSectionScroll);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var widths = new List<double>();
            foreach (string label in new[] { s.Pad_Sticks_Section_DeadZone, s.Macro_Sensitivity, s.Pad_Stick_Speed, s.Pad_Stick_Center, s.Pad_Range, s.Pad_AntiDeadZone })
            {
                if (string.IsNullOrEmpty(label)) continue;
                var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection, typeface, size, Brushes.Black, dip);
                widths.Add(text.WidthIncludingTrailingWhitespace);
            }
            double width = FirstRowLabelWidth(widths);
            SticksSectionScroll.Resources["FirstRowLabelWidth"] = width;
            SticksSectionScroll.Resources["FirstRowSettingsMost"] = width + FirstRowRest;

            // The readings' captions, in the section's face at 12.
            var captions = new List<double>();
            foreach (string caption in new[] { s.Instr_Raw, s.Instr_Out })
            {
                if (string.IsNullOrEmpty(caption)) continue;
                var text = new FormattedText(caption, CultureInfo.CurrentUICulture, FlowDirection, typeface, 12, Brushes.Black, dip);
                captions.Add(text.WidthIncludingTrailingWhitespace);
            }
            SticksSectionScroll.Resources["StickLiveLeast"] = StickLiveLeast(captions);
            SizeLightingHold();
        }

        /// <summary>A closed picker's box around its words: its inset, its
        /// arrow and its edges (ComboBoxWidthBehavior's measure), and 8 of
        /// slack, as the Base Color card's pickers keep.</summary>
        internal const double PickerChrome = 52, PickerSlack = 8;

        /// <summary>The Lighting Hold picker's cap for options of these
        /// widths: the widest, its box and the slack.</summary>
        internal static double LightingHoldCap(IEnumerable<double> optionWidths)
        {
            double widest = 0;
            foreach (double width in optionWidths) widest = Math.Max(widest, width);
            return Math.Ceiling(widest) + PickerChrome + PickerSlack;
        }

        /// <summary>Caps the Lighting Hold picker at its widest option in the
        /// language. A row asks for its picker's cap, and the markup's 534,
        /// which holds the Spanish last option, put the row's reset about 90
        /// right of the card's other resets in English (seen in the 6.1.0
        /// screenshots). The picker still gives way in a narrow card. It
        /// runs with SizeFirstRows, when the page is shown and when the
        /// language changes.</summary>
        private void SizeLightingHold()
        {
            var s = Strings.Instance;
            var picker = PeripheralClaimLevelPicker;
            var typeface = new Typeface(picker.FontFamily, picker.FontStyle, picker.FontWeight, picker.FontStretch);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var widths = new List<double>();
            foreach (string option in new[] { s.Pad_Lighting_ClaimLevel_Colors, s.Pad_Lighting_ClaimLevel_Power, s.Pad_Lighting_ClaimLevel_HostMode })
            {
                if (string.IsNullOrEmpty(option)) continue;
                widths.Add(new FormattedText(option, CultureInfo.CurrentUICulture, FlowDirection, typeface, picker.FontSize, Brushes.Black, dip)
                    .WidthIncludingTrailingWhitespace);
            }
            if (widths.Count > 0) picker.MaxWidth = LightingHoldCap(widths);
        }

        // ─────────────────────────────────────────────
        //  Letting go of the picked control (#574)
        // ─────────────────────────────────────────────

        // Where the left button went down on the picture, whether that
        // press has picked or recorded a control since, and whether the
        // pointer has left the click's reach while it was held.
        private Point? _pictureDown;
        private bool _pictureClickActed;
        private bool _pictureDragged;

        /// <summary>How far the pointer may move from where it went down
        /// and the press still be a click. It is the 3D model's own
        /// measure: past it, the press turns the model.</summary>
        internal const double PictureClickSlack = ControllerModelView.DragThreshold;

        /// <summary>Whether the pointer is within a click's reach of where
        /// it went down: no further than <see cref="PictureClickSlack"/>
        /// in a straight line.</summary>
        internal static bool IsPictureClick(Point down, Point at)
        {
            double dx = at.X - down.X, dy = at.Y - down.Y;
            return dx * dx + dy * dy <= PictureClickSlack * PictureClickSlack;
        }

        private void PictureHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pictureDown = e.GetPosition(PictureHost);
            _pictureClickActed = false;
            _pictureDragged = false;
        }

        /// <summary>A press that leaves the click's reach is a drag from
        /// then on, also when it comes back to where it began: the model
        /// has turned by then. A press whose release the picture never saw
        /// (the button came up off the picture) is forgotten once the
        /// pointer moves over the picture with the button up.</summary>
        private void PictureHost_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_pictureDown is not Point down) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _pictureDown = null; return; }
            if (!IsPictureClick(down, e.GetPosition(PictureHost))) _pictureDragged = true;
        }

        /// <summary>A click on the picture that lands on no control lets go
        /// of the picked one (owner, 2026-11-14): there was no way to put
        /// the bar under the picture away again. A click on a control picks
        /// it, a click on a legend tag picks its control, a press that
        /// turned the model is no click, and a button or a list over the
        /// picture keeps its own click.</summary>
        private void PictureHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Point? down = _pictureDown;
            _pictureDown = null;
            if (down is not Point at || _pictureClickActed || _pictureDragged) return;
            if (!IsPictureClick(at, e.GetPosition(PictureHost))) return;
            if (!IsBarePicture(e.OriginalSource as DependencyObject)) return;
            LetGoOfThePick();
        }

        /// <summary>Whether a click's target is the picture itself: inside
        /// the picture's host, and in no button, list, text box or slider
        /// thumb that stands over it.</summary>
        private bool IsBarePicture(DependencyObject source)
        {
            for (var at = source; at != null; at = ParentOf(at))
            {
                if (IsAControlOverThePicture(at)) return false;
                if (ReferenceEquals(at, PictureHost)) return true;
            }
            return false;
        }

        /// <summary>Whether an element is a control that takes its own
        /// clicks: a button of any kind, a list, a text box or a thumb.</summary>
        internal static bool IsAControlOverThePicture(DependencyObject element)
            => element is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.Selector
                or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.Thumb;

        private static DependencyObject ParentOf(DependencyObject at)
            => at is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(at)
                : LogicalTreeHelper.GetParent(at);

        /// <summary>Lets go of the picked control: its bar and its ring go.
        /// A lone recording is canceled first, the way the line's Stop
        /// cancels it, so no control is left listening with nothing to show
        /// for it. Map All runs on: its own Stop ends it.</summary>
        private void LetGoOfThePick()
        {
            if (DataContext is not PadViewModel vm || !vm.IsButtonsPictureView || vm.IsMapAllActive) return;
            if (vm.PickedRow == null) return;
            string recording = vm.CurrentRecordingTarget;
            if (!string.IsNullOrEmpty(recording))
                ControllerElementRecordRequested?.Invoke(this, recording);
            vm.PickedTarget = null;
        }

        /// <summary>Escape lets go of the picked control, for a hand on the
        /// keyboard. Not while a control records: a key may be the input it
        /// waits for. Not by the key that was recorded, which can still be
        /// held. Not from a box being typed into either: the box is in the
        /// picked control's bar, which would close under the edit.</summary>
        private void PadPage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.Handled) return;
            if (EscapeBelongsToTheBox(e.OriginalSource)) return;
            if (DataContext is not PadViewModel vm || !vm.IsButtonsPictureView || vm.PickedRow == null) return;
            if (RecordedKeys.IsInput(e) || vm.IsMapAllActive || !string.IsNullOrEmpty(vm.CurrentRecordingTarget)) return;
            vm.PickedTarget = null;
            e.Handled = true;
        }

        /// <summary>A box the user types into, whose Escape is its own. A
        /// combo box that takes typing is typed into through such a box.</summary>
        internal static bool EscapeBelongsToTheBox(object source)
            => source is TextBoxBase or PasswordBox;

        // ─────────────────────────────────────────────
        //  The ring on the picked control (#574)
        // ─────────────────────────────────────────────

        private bool _pickRingQueued;

        /// <summary>The pictures that can say where a control is drawn. The
        /// touch sensors' capsules come first: they lie over the model, and
        /// a capsule is what was clicked.</summary>
        private IEnumerable<IPictureWithPick> PicturesWithPick()
        {
            yield return TouchSensors;
            yield return ControllerModel3D;
            yield return ControllerModel2D;
            yield return ControllerSchematic;
            yield return MidiPreview;
            yield return KBMPreview;
            yield return VRPreview;
        }

        private void OnPickBoundsChanged(object sender, EventArgs e) => QueuePickRingSync();

        private void PictureHost_SizeChanged(object sender, SizeChangedEventArgs e) => QueuePickRingSync();

        /// <summary>Tells both pictures what the row of touch sensors takes
        /// of their foot. The ring moves with the controller.</summary>
        private void SyncPictureFoot()
        {
            ControllerModel3D.FootRow = ControllerModel2D.FootRow = TouchSensors.FootRow;
            QueuePickRingSync();
        }

        /// <summary>Places the ring once the layout has settled. A pick, a
        /// change of view and a picture drawn again all change the layout
        /// first, and where a control is drawn is read from the layout. One
        /// placement serves every request made before it runs.</summary>
        private void QueuePickRingSync()
        {
            if (_pickRingQueued) return;
            _pickRingQueued = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                _pickRingQueued = false;
                SyncPickRing();
            }));
        }

        /// <summary>Puts the ring on the picked control, or takes it away:
        /// with nothing picked, in the list, on a picture that does not draw
        /// the control, or while a control records, which the picture marks
        /// with its own flash. The control under the pointer takes no ring,
        /// since every picture lights it itself. One mark for one state: a
        /// ring beside the picture's own light was clutter (owner,
        /// 2026-11-14).</summary>
        private void SyncPickRing()
        {
            var place = default(PickRingPlacement);
            if (DataContext is PadViewModel vm && vm.IsButtonsPictureView && string.IsNullOrEmpty(vm.CurrentRecordingTarget))
                place = RingAround(vm.PickedTargets());
            if (place.Line.Width > 0)
            {
                PutPickRing(PickRing, place.Line, place.LineRadius);
                PutPickRing(PickRingBand, place.Band, place.BandRadius);
            }
            else
            {
                PickRing.Visibility = Visibility.Collapsed;
                PickRingBand.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>The ring around the controls targets name, on the
        /// picture that shows. A D-pad's four directions and a stick's axes
        /// are ringed as the one control they are, and a ring around
        /// several parts is round. Empty where the picture draws none of
        /// them.</summary>
        private PickRingPlacement RingAround(IReadOnlyList<string> targets)
        {
            Rect? at = null;
            bool round = false;
            int parts = 0;
            foreach (string target in targets)
            {
                if (!TryFindOnPicture(target, out Rect part, out bool partRound)) continue;
                if (at is not Rect so) { at = part; round = partRound; parts = 1; }
                else if (part != so) { at = Rect.Union(so, part); parts++; }
            }
            if (parts > 1) round = true;
            return at is Rect control
                ? PicturePick.Place(control, round, new Size(PickRingLayer.ActualWidth, PickRingLayer.ActualHeight))
                : default;
        }

        /// <summary>Where the picture that shows draws a target's control,
        /// in the ring layer's coordinates.</summary>
        private bool TryFindOnPicture(string target, out Rect drawn, out bool round)
        {
            drawn = default;
            round = false;
            foreach (var picture in PicturesWithPick())
            {
                var view = (FrameworkElement)picture;
                if (view.Visibility != Visibility.Visible) continue;
                if (!picture.TryGetPickBounds(target, out Rect own, out round)) continue;
                drawn = view.TransformToVisual(PickRingLayer).TransformBounds(own);
                return true;
            }
            return false;
        }

        private static void PutPickRing(Border ring, Rect at, double radius)
        {
            Canvas.SetLeft(ring, at.X);
            Canvas.SetTop(ring, at.Y);
            ring.Width = at.Width;
            ring.Height = at.Height;
            ring.CornerRadius = new CornerRadius(radius);
            ring.Visibility = Visibility.Visible;
        }

        private void PadPage_Loaded(object sender, RoutedEventArgs e)
        {
            SizeFirstRows();
            ApplyViewMode();
            SyncSectionSelection();
            SyncExtendedConfigBar();
            SyncMidiConfigBar();
            SyncLightbarHexBox();
            SyncLightbarPreview();
            SyncScreenColorStatus();
            SyncAudioHexBoxes();
            // Loaded can fire again without a paired Unloaded when the
            // element re-enters the tree — unsubscribe first so handlers
            // never stack.
            PadForge.Common.SoundPackageManager.RegistryChanged -= OnSoundPackageRegistryChanged;
            PadForge.Common.SoundPackageManager.RegistryChanged += OnSoundPackageRegistryChanged;
            RefreshSoundPackages();
            PadForge.Common.IconPackageManager.RegistryChanged -= OnIconPackageRegistryChanged;
            PadForge.Common.IconPackageManager.RegistryChanged += OnIconPackageRegistryChanged;
            RefreshIconPackages();
            SyncBassShakerMeterTimer();
            SyncCenteringLiveTimer();
            // Peripheral outputs (#494): a mouse found to have haptics gains
            // its Force Feedback group, and a path that starts answering
            // changes the tab's line.
            PadForge.Common.Input.Peripherals.PeripheralOutputs.LinksChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.LinksChanged += OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.StatusChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.StatusChanged += OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.ClaimsChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.ClaimsChanged += OnPeripheralOutputsChanged;
            // A pad whose rumble SDL finds after the open gains its Force
            // Feedback group.
            PadForge.Engine.SdlDeviceWrapper.RumbleFoundAfterOpen -= OnRumbleFoundAfterOpen;
            PadForge.Engine.SdlDeviceWrapper.RumbleFoundAfterOpen += OnRumbleFoundAfterOpen;
            // A Flydigi Apex pad's tabs follow the model it answers with (#586).
            PadForge.Common.Input.Flydigi.FlydigiApexService.Changed -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Flydigi.FlydigiApexService.Changed += OnPeripheralOutputsChanged;
            // A device whose lights become known one by one gains its Key
            // Colors card (#557).
            PadForge.Common.Input.Peripherals.PeripheralLightMaps.Changed -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralLightMaps.Changed += OnPeripheralOutputsChanged;
        }

        private void PadPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _screenColorStatusTimer?.Stop();
            PadForge.Common.SoundPackageManager.RegistryChanged -= OnSoundPackageRegistryChanged;
            _bassShakerMeterTimer?.Stop();
            _centeringLiveTimer?.Stop();
            PadForge.Common.IconPackageManager.RegistryChanged -= OnIconPackageRegistryChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.LinksChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.StatusChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.ClaimsChanged -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Peripherals.PeripheralLightMaps.Changed -= OnPeripheralOutputsChanged;
            PadForge.Common.Input.Flydigi.FlydigiApexService.Changed -= OnPeripheralOutputsChanged;
            PadForge.Engine.SdlDeviceWrapper.RumbleFoundAfterOpen -= OnRumbleFoundAfterOpen;
        }

        /// <summary>Raised on the poll thread when SDL reports a rumble
        /// capability a joystick lacked at the open. The tabs read the device's
        /// capabilities again, once for a burst.</summary>
        private void OnRumbleFoundAfterOpen(PadForge.Engine.SdlDeviceWrapper wrapper)
        {
            OnPeripheralOutputsChanged();
        }

        /// <summary>Raised on the peripheral host's thread. One refresh per
        /// burst: a link pass and a status change in the same moment queue a
        /// single tab sync.</summary>
        private int _peripheralSyncQueued;
        private void OnPeripheralOutputsChanged()
        {
            if (System.Threading.Interlocked.Exchange(ref _peripheralSyncQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                System.Threading.Interlocked.Exchange(ref _peripheralSyncQueued, 0);
                SyncTabVisibility();
            }));
        }

        /// <summary>The lighting holds a mouse or keyboard offers above
        /// colors alone (#494): 0 for none, 1 for its lighting power, 2 for
        /// its on-board memory mode as well. Its links say so while a path
        /// of its own lights it
        /// (<see cref="PadForge.Common.Input.Peripherals.DeviceLinks.MaxClaimLevel"/>),
        /// and its record keeps the answer while it sleeps or is unplugged
        /// (<see cref="PadForge.Engine.Data.UserDevice.HasPeripheralLightingLevel1"/>
        /// and <see cref="PadForge.Engine.Data.UserDevice.HasPeripheralLightingLevel2"/>),
        /// so the Lighting Hold row and its options stay on the tab then.
        /// The second hold is offered only on top of the first.</summary>
        internal static int OfferedLightingHold(PadForge.Engine.Data.UserDevice ud)
        {
            if (ud == null) return 0;
            int linked = PadForge.Common.Input.Peripherals.PeripheralOutputs.Links.For(ud.InstanceGuid)?.MaxClaimLevel ?? 0;
            if (!ud.HasPeripheralLightingLevel1 && linked < 1) return 0;
            return ud.HasPeripheralLightingLevel2 || linked >= 2 ? 2 : 1;
        }

        /// <summary>Shows the Lighting Hold row for a device that offers a
        /// hold, and takes the last option out of its list for a device
        /// that does not offer that one. The option stays in the list,
        /// collapsed and disabled, so a choice of it saved earlier still
        /// shows as the selection. Collapsed alone would leave it one arrow
        /// key away: a closed ComboBox steps to the next item that is
        /// enabled, whatever its visibility (dotnet/wpf, PresentationFramework,
        /// ComboBox.cs:1549-1579, SelectItemHelper and IsSelectableHelper).
        /// The picker's tooltip follows the list. Its last sentences say
        /// when to choose the last option and what that switches off, so a
        /// picker without the option takes the text that stops before
        /// them, where "the last option" would name the wrong one. The
        /// options still listed say how many there are: an option's set
        /// size is the item count unless the option gives one, whatever is
        /// collapsed (dotnet/wpf, PresentationFramework,
        /// ItemAutomationPeer.cs:297-351), and a screen reader would read
        /// "2 of 3" on a list of two.</summary>
        internal static void ShowLightingHold(FrameworkElement row, ComboBox picker, ComboBoxItem hostModeItem, int offered)
        {
            if (row != null)
                row.Visibility = offered >= 1 ? Visibility.Visible : Visibility.Collapsed;
            if (hostModeItem != null)
            {
                hostModeItem.Visibility = offered >= 2 ? Visibility.Visible : Visibility.Collapsed;
                hostModeItem.IsEnabled = offered >= 2;
            }
            if (picker != null)
            {
                foreach (var item in picker.Items)
                {
                    if (item is not ComboBoxItem option || ReferenceEquals(option, hostModeItem)) continue;
                    if (offered >= 2 || hostModeItem == null)
                        option.ClearValue(System.Windows.Automation.AutomationProperties.SizeOfSetProperty);
                    else
                        System.Windows.Automation.AutomationProperties.SetSizeOfSet(option, picker.Items.Count - 1);
                }

                string tooltip = offered >= 2
                    ? nameof(Strings.Pad_Lighting_ClaimLevel_Tooltip)
                    : nameof(Strings.Pad_Lighting_ClaimLevel_TooltipNoHostMode);
                // Bound, never set, so the text follows a change of language.
                if (BindingOperations.GetBinding(picker, ToolTipProperty)?.Path?.Path != tooltip)
                    picker.SetBinding(ToolTipProperty, new Binding(tooltip) { Source = Strings.Instance });
            }
        }

        /// <summary>The Lighting Control line's switch stands on the line
        /// (the sections pass of #574), and the line opens to the Lighting
        /// Hold row. A device that offers no hold has the switch alone: the
        /// line does not open, and its hint, which names the hold, is empty.
        /// The hint is bound while it shows, so it follows a change of
        /// language.</summary>
        internal static void ShowLightingControlLine(PadForge.Controls.FoldCard line, int offered)
        {
            if (line == null) return;
            line.CanOpen = offered >= 1;
            const string hint = nameof(Strings.Pad_LightingControl_FoldHint);
            if (offered < 1)
                line.Hint = string.Empty;
            else if (BindingOperations.GetBinding(line, PadForge.Controls.FoldPart.HintProperty)?.Path?.Path != hint)
                line.SetBinding(PadForge.Controls.FoldPart.HintProperty, new Binding(hint) { Source = Strings.Instance });
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_currentPadVm != null)
            {
                _currentPadVm.PropertyChanged -= OnPadVmPropertyChanged;
                _currentPadVm.ActiveDeviceConfigPropertyChanged -= OnDeviceConfigChanged;
                if (_currentPadVm.MappedDevices != null)
                    _currentPadVm.MappedDevices.CollectionChanged -= OnMappedDevicesChanged;
                _currentPadVm.RecordTouchpadGestureRequested -= OnRecordTouchpadGestureRequested;
                _currentPadVm.DeleteTouchpadGestureRequested -= OnDeleteTouchpadGestureRequested;
            }

            _currentPadVm = DataContext as PadViewModel;
            if (_currentPadVm != null)
            {
                _currentPadVm.PropertyChanged += OnPadVmPropertyChanged;
                // The DeviceSlotConfig anchor is per selected device
                // (BindDeviceConfigForDevice swaps it on
                // SelectedMappedDevice change), so subscribe through the view
                // model's ActiveDeviceConfigPropertyChanged forwarder
                // rather than the inner config instance: the forwarder
                // follows the anchor across device swaps (same pattern as
                // InputService).
                _currentPadVm.ActiveDeviceConfigPropertyChanged += OnDeviceConfigChanged;
                if (_currentPadVm.MappedDevices != null)
                    _currentPadVm.MappedDevices.CollectionChanged += OnMappedDevicesChanged;
                _currentPadVm.RecordTouchpadGestureRequested += OnRecordTouchpadGestureRequested;
                _currentPadVm.DeleteTouchpadGestureRequested += OnDeleteTouchpadGestureRequested;
            }
            ResubscribeSelectedDeviceInfo();
            // Another slot has another pick, or none.
            QueuePickRingSync();

            // Track the active slot's ExtendedSlotConfig so we can refresh the
            // Extended config bar when a profile switch mutates its fields
            // without changing DataContext or OutputType (issue #73). The
            // config instance is stable for the lifetime of a PadViewModel —
            // no external code reassigns the property — so subscribing here
            // and tearing down on the next DataContext change is enough.
            if (_currentExtendedConfig != null)
                _currentExtendedConfig.PropertyChanged -= OnExtendedConfigBarPropertyChanged;
            _currentExtendedConfig = _currentPadVm?.ExtendedConfig;
            if (_currentExtendedConfig != null)
                _currentExtendedConfig.PropertyChanged += OnExtendedConfigBarPropertyChanged;

            // The MIDI bar needs the same wire, for the same reason the
            // Extended one does: a profile switch on the SAME slot mutates the
            // config in place, with no OutputType or DataContext change, so
            // nothing above would fire. The six boxes kept the outgoing
            // profile's numbers, and the write-back reads all six whenever one
            // loses focus, so a single click into Channel pushed five stale
            // values over the profile that had just been applied.
            if (_currentMidiConfig != null)
                _currentMidiConfig.PropertyChanged -= OnMidiConfigBarPropertyChanged;
            _currentMidiConfig = _currentPadVm?.MidiConfig;
            if (_currentMidiConfig != null)
                _currentMidiConfig.PropertyChanged += OnMidiConfigBarPropertyChanged;

            // The table's rows follow this slot's view of Buttons from its
            // first frame: the picked control's rows under the picture, every
            // row in the list (#574). A slot that has never had its filter
            // set would show every row under the picture.
            _currentPadVm?.ApplyMappingPickerFilter();

            ApplyViewMode();
            SyncSectionSelection();
            SyncButtonsLayout();
            SyncPickedRowSelection();
            // The table's rows move to this slot only once this handler has
            // returned: an inherited DataContext reaches the grid's binding
            // after its owner's own change handlers. The picked row is
            // selected again then, or a slot that comes back with a pick
            // shows its bar and its ring with no row open.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, new Action(SyncPickedRowSelection));
            SyncExtendedConfigBar();
            SyncMidiConfigBar();
            SyncLightbarHexBox();
            SyncLightbarPreview();
            SyncScreenColorStatus();
            SyncAudioHexBoxes();
            // Slot switch: the meter timer follows the NEW slot's selected
            // tab number (a different slot may sit on a different one).
            SyncBassShakerMeterTimer();
            SyncCenteringLiveTimer();

            // Re-apply the profile dropdowns' SelectedValue after ItemsSource
            // populates. WPF's ComboBox with SelectedValuePath can land on a
            // null selection when the DataContext switch causes SelectedValue
            // to resolve against an in-flight (pre-populated) ItemsSource —
            // which bites fresh slots whose PadViewModel still holds the
            // default OutputType (Xbox=0) so OutputType's setter never
            // raised AvailableProfiles during CreateSlot. Deferring to
            // Loaded-priority lets WPF's binding system populate ItemsSource
            // first, then we force SelectedValue to re-resolve from source.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                HMaestroProfileCombo?
                    .GetBindingExpression(System.Windows.Controls.ComboBox.SelectedValueProperty)?
                    .UpdateTarget();
                // The other preset combo needs it for the same reason, and
                // more so: AvailableKbmSurfaces is an LCID-keyed cache that
                // hands back a NEW array after a language change, and a
                // Selector drops a selection whose item object is gone.
                KbmSurfacesCombo?
                    .GetBindingExpression(System.Windows.Controls.ComboBox.SelectedValueProperty)?
                    .UpdateTarget();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ─────────────────────────────────────────────
        //  2D / 3D Model View
        // ─────────────────────────────────────────────

        private SettingsViewModel GetSettingsVm()
        {
            if (Application.Current.MainWindow?.DataContext is MainViewModel mainVm)
                return mainVm.Settings;
            return null;
        }

        private void ViewModeToggle_Click(object sender, RoutedEventArgs e)
        {
            var settingsVm = GetSettingsVm();
            if (settingsVm != null)
                settingsVm.Use2DControllerView = !settingsVm.Use2DControllerView;
            ApplyViewMode();
        }

        private bool IsExtended()
        {
            // Extended uses the schematic preview, sized to the active
            // HIDMaestro profile, EXCEPT where PadForge ships that
            // controller's own body.
            //
            // The schematic exists because an Extended profile can be
            // anything: a wheel, a flight stick, an arcade panel. Drawing a
            // gamepad under those would be a lie, so the generic view wins
            // by default. But Valve's pads live in this category and
            // PadForge now ships art for every one of them, and a device
            // we can draw correctly should be drawn. HasDedicatedArt is the
            // exact question, since it distinguishes real art from the
            // fallback body an unrecognized profile lands on.
            if (DataContext is not PadViewModel vm
                || vm.OutputType != Engine.VirtualControllerType.Extended)
                return false;

            return !PadForge.Common.Input.HMaestroProfileCatalog.HasDedicatedArt(
                vm.ProfileId, vm.OutputType);
        }

        private bool IsMidi()
        {
            return DataContext is PadViewModel vm && vm.OutputType == Engine.VirtualControllerType.Midi;
        }

        private bool IsKBM()
        {
            return DataContext is PadViewModel vm && vm.OutputType == Engine.VirtualControllerType.KeyboardMouse;
        }

        private bool IsVr()
        {
            return DataContext is PadViewModel vm && vm.OutputType == Engine.VirtualControllerType.Vr;
        }

        private void ApplyViewMode()
        {
            if (ControllerModel3D == null || ControllerModel2D == null || ControllerSchematic == null || MidiPreview == null || KBMPreview == null || VRPreview == null) return;

            bool isMidi = IsMidi();
            bool isKBM = IsKBM();
            bool isSchematic = IsExtended();
            bool is2D = GetSettingsVm()?.Use2DControllerView ?? false;

            if (isKBM)
            {
                // KB+Mouse: show KBM preview, hide everything else
                ControllerModel3D.Visibility = Visibility.Collapsed;
                ControllerModel2D.Visibility = Visibility.Collapsed;
                ControllerSchematic.Visibility = Visibility.Collapsed;
                MidiPreview.Visibility = Visibility.Collapsed;
                KBMPreview.Visibility = Visibility.Visible;
                VRPreview.Visibility = Visibility.Collapsed;
                ViewModeToggle.Visibility = Visibility.Collapsed;
            }
            else if (isMidi)
            {
                // MIDI: show MIDI preview, hide everything else
                ControllerModel3D.Visibility = Visibility.Collapsed;
                ControllerModel2D.Visibility = Visibility.Collapsed;
                ControllerSchematic.Visibility = Visibility.Collapsed;
                MidiPreview.Visibility = Visibility.Visible;
                KBMPreview.Visibility = Visibility.Collapsed;
                VRPreview.Visibility = Visibility.Collapsed;
                ViewModeToggle.Visibility = Visibility.Collapsed;
            }
            else if (isSchematic)
            {
                // Custom Extended: show schematic view, hide 2D/3D toggle
                ControllerModel3D.Visibility = Visibility.Collapsed;
                ControllerModel2D.Visibility = Visibility.Collapsed;
                ControllerSchematic.Visibility = Visibility.Visible;
                MidiPreview.Visibility = Visibility.Collapsed;
                KBMPreview.Visibility = Visibility.Collapsed;
                VRPreview.Visibility = Visibility.Collapsed;
                ViewModeToggle.Visibility = Visibility.Collapsed;
            }
            else if (IsVr())
            {
                // VR: both SteamVR hands side by side. One slot drives the
                // pair, so there is no single controller body to draw and
                // no 2D/3D toggle to offer.
                ControllerModel3D.Visibility = Visibility.Collapsed;
                ControllerModel2D.Visibility = Visibility.Collapsed;
                ControllerSchematic.Visibility = Visibility.Collapsed;
                MidiPreview.Visibility = Visibility.Collapsed;
                KBMPreview.Visibility = Visibility.Collapsed;
                VRPreview.Visibility = Visibility.Visible;
                ViewModeToggle.Visibility = Visibility.Collapsed;
            }
            else
            {
                // Gamepad preset: standard 2D/3D toggle
                ControllerSchematic.Visibility = Visibility.Collapsed;
                MidiPreview.Visibility = Visibility.Collapsed;
                KBMPreview.Visibility = Visibility.Collapsed;
                VRPreview.Visibility = Visibility.Collapsed;
                ControllerModel3D.Visibility = is2D ? Visibility.Collapsed : Visibility.Visible;
                ControllerModel2D.Visibility = is2D ? Visibility.Visible : Visibility.Collapsed;
                ViewModeToggle.Visibility = Visibility.Visible;

                // E8B9 = Photo/flat icon (shown in 3D mode, click to switch TO 2D)
                // F158 = 3D/cube icon (shown in 2D mode, click to switch TO 3D)
                ViewModeIcon.Text = is2D ? "\uF158" : "\uE8B9";
                ViewModeToggle.ToolTip = is2D ? Strings.Instance.Pad_SwitchTo3D : Strings.Instance.Pad_SwitchTo2D;
            }

            SyncTabVisibility();
            // Search reads what the page shows for each controller in turn
            // and binds it back to its controller before anything is drawn,
            // so the picture stays on the controller it shows.
            if (ReadingForSearch) return;
            BindActiveModelView();
            // Another picture shows, which draws the picked control
            // elsewhere or not at all.
            QueuePickRingSync();
        }

        /// <summary>True while Search binds the page to each controller in
        /// turn to read which sections, parts and rows it shows
        /// (SearchService.ReadOtherControllers). The picture is left bound to
        /// the controller it showed, which the page is bound to again before
        /// the read ends: binding a controller's 3D model is most of what a
        /// change of controller costs.</summary>
        internal bool ReadingForSearch { get; set; }

        /// <summary>The Falcon card (#521): shown for a Falcon row. It holds
        /// this slot's settings only. The Falcon's reach belongs to the
        /// device, so Calibrate Reach is on its Devices panel.</summary>
        private void SyncFalconCard(PadForge.Engine.Data.UserDevice falconRow)
        {
            if (FalconCard != null)
                FalconCard.Visibility = falconRow != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncTabVisibility()
        {
            if (TabSticks == null || TabTriggers == null || TabForceFeedback == null) return;

            bool isKbm = IsKBM();
            bool isMidi = IsMidi();
            bool isVrSlot = IsVr();
            // KBM shows Sticks (Mouse X/Y + Scroll) but hides Triggers; MIDI
            // hides both Sticks and Triggers because its mapping surface is
            // CC + note, not stick/trigger. VR hides both too: the Vr lane
            // reads none of the stick/trigger tuning keys those tabs edit.
            TabSticks.Visibility = (isMidi || isVrSlot) ? Visibility.Collapsed : Visibility.Visible;
            // Raw-surface slots whose profile declares no analog triggers
            // (the Switch Pro's ZL/ZR are digital buttons) have nothing
            // for the Triggers group to show. Hide it like the other
            // no-surface gates instead of presenting an empty group.
            bool rawNoTriggers = DataContext is PadViewModel tvm
                && tvm.OutputType is Engine.VirtualControllerType.Extended
                    or Engine.VirtualControllerType.Nintendo
                && (tvm.ExtendedConfig?.TriggerCount ?? 0) == 0;
            TabTriggers.Visibility = (isMidi || isKbm || isVrSlot || rawNoTriggers)
                ? Visibility.Collapsed : Visibility.Visible;

            // Flick Stick tuning card (#225): keyboard/mouse slots only.
            // The flick output is relative mouse movement, so the
            // "Flick Stick ..." sources it tunes (on Mouse X) only
            // evaluate there.
            if (FlickStickCard != null)
                FlickStickCard.Visibility = isKbm ? Visibility.Visible : Visibility.Collapsed;

            // Adaptive Triggers, Lighting, and Force Feedback groups all
            // reflect what the currently-SELECTED physical device on this
            // slot can do. Slots can have multiple devices assigned; the
            // user picks which one's settings they're editing in the
            // header's Driven by list, and the groups follow that
            // selection so a user editing the Xbox controller side of a
            // "DS5 + Xbox both mapped to one slot" setup doesn't see
            // DualSense-specific groups. When they pick the DualSense,
            // the groups reappear.
            //
            // Adaptive Triggers: selected device is a DualSense or
            //   DualSense Edge (Sony VID 0x054C, PID 0x0CE6 or 0x0DF2), or
            //   one that plays its effects another way (a Flydigi Apex pad,
            //   a 2026 Steam Controller).
            // Lighting: above plus DS4 (PIDs 0x05C4, 0x09CC, 0x0BA0).
            // Force Feedback: selected device's CapType is a stick-class
            //   input (Gamepad / Joystick / Driving / Flight / FirstPerson),
            //   or a haptic mouse, keyboard or the Razer Sensa row (#494).
            //   Other keyboards, mice, touchpads and MIDI controllers have
            //   nothing to play rumble on, so the group would be a no-op.
            bool hasAdaptiveTriggers = false;
            // A Flydigi Apex 4, 5 or 6 Pro that answered as one (#586).
            var flydigiModel = PadForge.Engine.Flydigi.FlydigiApexModel.None;
            // A 2026 Steam Controller of this PC. Its grips play the
            // effects, and its triggers do not move, so what the steering
            // lock does to a trigger is not for it.
            bool gripsPlayTriggers = false;
            bool hasLightbar = false;
            bool lightbarIsDs4 = false;
            // A DualSense or DualShock 4, whose light a game's color
            // reaches (#629). The other lightbars never show one.
            bool isSonyPad = false;
            bool hasIndicatorLeds = false;
            // Guide Button LED (#209): XInput-pathed pads (the \\.\XboxGIP
            // GIP LED lane, USB only, though Bluetooth pads share the
            // synthetic path and simply no-op), the 2015 Steam
            // Controller (SDL home-LED hint), and the Switch home LED
            // population (#226: Pro Controller, right Joy-Con, the
            // combined pair, the charging grip; per-device
            // SDL_SetJoystickLED). Puts the Lighting group up for those
            // devices with only the Guide LED card visible.
            bool hasGuideLed = false;
            bool hasForceFeedback = false;
            bool hasGyro = false;      // any motion sensor: the tab (Grip, Tilt, Motion Steering read the accelerometer)
            bool hasGyroRate = false;  // a gyroscope: the rate cards (#392 widened the tab to accelerometer-only devices)
            bool hasMouse = false;
            bool hasIrPointer = false; // #146 Wii Remote IR camera -> Pointer group
            bool hasImpulseTriggers = false;
            bool hasS2Mag = false;
            bool simulatesGyro = false; // #472: a gyro lacking axes the accelerometer can supply
            bool hasRumble = false;
            bool hasTouchpad = false;
            bool hasWheel = false;
            bool hasGenericWheel = false;
            // The selected device's row and what its wheel can do for
            // centering (#588), for the Centering card.
            PadForge.Engine.Data.UserDevice selectedRow = null;
            PadForge.Common.Input.WheelCenteringFacts wheelFacts = default;
            // Controller speaker audio is a Sony-only feature: only the DualSense
            // family and the DualShock 4 have a speaker. Same gating shape as
            // adaptive triggers (DualSense) or impulse triggers (Xbox One+).
            bool hasAudio = false;
            // A haptic mouse, keyboard or the Razer Sensa row (#494).
            bool hasPeripheralHaptics = false;
            PadForge.Engine.Data.UserDevice peripheralRow = null;
            // A lit mouse, keyboard or vendor lighting row (#494), and
            // whether it is a vendor row, which lighting is all it carries.
            bool hasPeripheralLighting = false;
            bool vendorLightingRow = false;
            PadForge.Engine.Data.UserDevice lightingRow = null;
            // A row that only takes output (#494): a lit unit, a vendor's
            // lighting row, a rumble row.
            bool outputOnlyRow = false;
            // A Novint Falcon row (#521): the Force Feedback group with its
            // Falcon card.
            PadForge.Engine.Data.UserDevice falconRow = null;
            int numTouchpads = 0;
            if (DataContext is PadViewModel vmProfile
                && vmProfile.SelectedMappedDevice != null
                && vmProfile.SelectedMappedDevice.InstanceGuid != Guid.Empty
                && SettingsManager.UserDevices != null)
            {
                Guid selectedGuid = vmProfile.SelectedMappedDevice.InstanceGuid;
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    foreach (var ud in SettingsManager.UserDevices.Items)
                    {
                        if (ud == null) continue;
                        if (ud.InstanceGuid != selectedGuid) continue;
                        outputOnlyRow = InputDeviceType.IsOutputOnly(ud.CapType);

                        hasForceFeedback =
                            ud.CapType == InputDeviceType.Gamepad
                            || ud.CapType == InputDeviceType.Joystick
                            || ud.CapType == InputDeviceType.Driving
                            || ud.CapType == InputDeviceType.Flight
                            || ud.CapType == InputDeviceType.FirstPerson
                            || ud.CapType == InputDeviceType.NovintFalcon
                            // A program's device that declares rumble (#600):
                            // the slot's gains, swap and test reach it.
                            || PadForge.Services.InputService.RelaysRumble(ud);
                        if (ud.CapType == InputDeviceType.NovintFalcon) falconRow = ud;

                        // #392: the Grip card, the Gyro Tilt card, and Motion
                        // Steering are accelerometer features, and a bare Wii
                        // Remote (no Motion Plus) is exactly the Wii Wheel case,
                        // so the tab shows on either sensor and the rate-only
                        // cards hide without a gyro.
                        hasGyro = ud.HasGyro || ud.HasAccel;
                        hasGyroRate = ud.HasGyro;
                        hasMouse = ud.IsMouse;
                        hasIrPointer = ud.HasIrCamera;
                        hasImpulseTriggers = ud.HasRumbleTriggers;
                        // Compass UI follows the engine's magnetometer capability.
                        // Mouse and magnetometer axes are enabled independently.
                        hasS2Mag = ud.Device is PadForge.Engine.SdlDeviceWrapper s2w
                                && s2w.HasSwitch2Magnetometer;
                        simulatesGyro = PadForge.Engine.SimulatedGyro.MissingAxes(
                            ud.VendorId, ud.ProdId, ud.HasGyro, ud.HasAccel) != PadForge.Engine.SimulatedGyro.Axes.None;
                        hasTouchpad = ud.HasTouchpad;
                        hasGuideLed =
                            PadForge.Common.Input.XboxGipGuideLedWriter.IsXboxGipPathed(ud)
                         || PadForge.Common.Input.SteamHomeLedSetter.IsSteamController2015(ud.VendorId, ud.ProdId)
                         || PadForge.Common.Input.SwitchHomeLedSetter.IsSwitchHomeLedDevice(ud.VendorId, ud.ProdId);
                        // A Logitech, a Fanatec or a Thrustmaster wheel gets the Wheel
                        // group with both of its cards: Wheel (rotation range, RPM LEDs)
                        // and Centering. The gates are the wheel writers' own.
                        //
                        // A wheel routed through SDL has no range and no RPM LEDs to
                        // set, and still centers, so it gets the group with the
                        // Centering card alone: Spring mode where its driver lists a
                        // spring (ForceFeedbackState.HoldsOnlyTheSpring), Vehicle mode
                        // where it lists a constant force (#588).
                        //
                        // What a wheel can do is asked of the ENGINE's predicates, shared
                        // with the forces themselves, so the card and the forces cannot
                        // drift apart (#282). An inline copy once also required
                        // NumHapticAxes <= 1, which hid the group for a wheelbase with
                        // pedals that reports two axes (Moza). The saved row's type,
                        // Driving, stays as the belt (WheelCenteringFacts.Of).
                        selectedRow = ud;
                        wheelFacts = PadForge.Common.Input.WheelCenteringFacts.Of(ud);
                        hasWheel = wheelFacts.NativeWheel;
                        hasGenericWheel = !hasWheel && wheelFacts.HasCard;
                        // Pad count drives the Touchpad group's per-pad
                        // pivot. Most devices have 1. The Steam Controller
                        // 2015, the Steam Controller 2026 (Triton) and the
                        // Steam Deck have 2.
                        if (hasTouchpad)
                        {
                            // Published snapshot, never Device.GetCurrentState:
                            // the poll thread is the sole reader of the pooled
                            // wrapper buffers, and a UI-thread read would be a
                            // second writer into them.
                            var st = ud.InputState;
                            numTouchpads = st?.Touchpads?.Length
                                ?? (ud.CapTouchpadCount > 0 ? ud.CapTouchpadCount : 1);
                            if (numTouchpads <= 0) numTouchpads = 1;
                        }

                        if (ud.VendorId == 0x054C)
                        {
                            bool isDualSense = ud.ProdId == 0x0CE6;
                            bool isDualSenseEdge = ud.ProdId == 0x0DF2;
                            bool isDs4 = ud.ProdId == 0x05C4 || ud.ProdId == 0x09CC || ud.ProdId == 0x0BA0;
                            // PS Move (#277): the sphere is its lightbar, driven
                            // through the same per-device lighting config by the
                            // dispatcher's Move lane.
                            bool isPsMove = ud.ProdId == 0x03D5;
                            hasAdaptiveTriggers = isDualSense || isDualSenseEdge;
                            isSonyPad = isDualSense || isDualSenseEdge || isDs4;
                            hasLightbar = isSonyPad || isPsMove;
                            lightbarIsDs4 = isDs4;
                            // Speaker audio: DualSense family + DS4 (all have a speaker).
                            hasAudio = isSonyPad;
                            // Indicator LEDs (player row + mic LED + brightness)
                            // are DualSense-family only. DS4 has neither.
                            hasIndicatorLeds = isDualSense || isDualSenseEdge;
                        }
                        else if (ud.Device is PadForge.Engine.IRelayedFeedbackDevice web)
                        {
                            // A phone drawing a DualShock 4 or a DualSense, or a
                            // program's device that takes a light (#600), gets
                            // the same Lighting group the physical pad gets. The
                            // color already reaches it (ResolveWebLightbar
                            // reads this very config), so without the tab the
                            // config existed and could not be edited.
                            //
                            // Asked of the device rather than derived from a
                            // vendor id, because the web device honestly
                            // reports its own: see IRelayedFeedbackDevice.HasLightbar.
                            hasLightbar = web.HasLightbar;
                            lightbarIsDs4 = web.LightbarIsDs4;
                            hasIndicatorLeds = web.HasIndicatorLeds;
                        }
                        else if (PadForge.Common.Input.WiiSpeakerService.DeviceHasSpeaker(ud))
                        {
                            // Wii Remote built-in speaker (#146): macro sounds
                            // play through it like the Sony controller speaker.
                            hasAudio = true;
                        }
                        else if (PadForge.Common.Input.HapticToneService.DeviceHasHaptics(ud))
                        {
                            // Switch HD Rumble / Steam Controller / SInput haptic tones
                            // (#147, #584): macro sounds play as tones through the actuator.
                            hasAudio = true;
                        }
                        // A Flydigi Apex pad (#586): its triggers play the
                        // Adaptive Triggers group's effects and the Impulse
                        // Triggers group's levels, an Apex 4 and 5 by force and
                        // an Apex 6 Pro by vibration. By the model the pad
                        // answered with, which its record keeps while it
                        // sleeps.
                        flydigiModel = PadForge.Common.Input.Flydigi.FlydigiApexService.ModelOf(ud);
                        if (flydigiModel != PadForge.Engine.Flydigi.FlydigiApexModel.None)
                        {
                            hasAdaptiveTriggers = true;
                            hasImpulseTriggers = true;
                        }
                        gripsPlayTriggers = PadForge.Common.Input.HapticToneService.HasSampledGrips(ud);
                        // Grip-motor rumble: modern Xbox (impulse-trigger devices), the
                        // Sony lightbar family (DualSense / Edge / DS4 all rumble), and any
                        // generic SDL gamepad reporting rumble (covers Xbox 360 etc.).
                        hasRumble = hasImpulseTriggers
                                 || hasLightbar
                                 || (ud.Device != null && ud.Device.HasRumble)
                                 || falconRow != null;
                        // A haptic mouse, keyboard or the Razer Sensa row
                        // (#494) gets the tab a gamepad gets: this slot's
                        // rumble reaches it through its own settings. The
                        // record keeps the tab up while the device sleeps.
                        hasPeripheralHaptics = PadForge.Common.Input.Peripherals.PeripheralOutputs.IsHapticPeripheral(ud);
                        if (hasPeripheralHaptics)
                        {
                            hasForceFeedback = true;
                            hasRumble = true;
                            peripheralRow = ud;
                        }
                        // A lit mouse, keyboard or vendor row (#494) gets the
                        // lightbar's mode card, this slot's lighting reaching
                        // it through its own settings. The record keeps the
                        // group up while the device sleeps.
                        hasPeripheralLighting = !hasLightbar
                            && (ud.HasPeripheralLighting
                                || PadForge.Common.Input.Peripherals.PeripheralOutputs.HasLighting(ud.InstanceGuid));
                        if (hasPeripheralLighting)
                        {
                            lightingRow = ud;
                            vendorLightingRow = ud.CapType == InputDeviceType.PeripheralLighting;
                        }
                        break;
                    }
                }
            }
            TabForceFeedback.Visibility = hasForceFeedback ? Visibility.Visible : Visibility.Collapsed;
            SyncFalconCard(falconRow);
            // A slot whose controller is gone rumbles and lights nothing,
            // by the link pass's own rule, which holds through a reorder's
            // dispatcher rebuild, so neither route line blinks then.
            var routeVm = DataContext as PadViewModel;
            int routeSlot = routeVm?.PadIndex ?? -1;
            bool slotLive = routeSlot >= 0 && PadForge.Common.Input.Peripherals.PeripheralOutputs.SlotLive(routeSlot);
            // Nothing on a row that only takes output reaches a stick or a
            // trigger, so neither tab has a setting that acts on it.
            if (outputOnlyRow)
            {
                TabSticks.Visibility = Visibility.Collapsed;
                TabTriggers.Visibility = Visibility.Collapsed;
            }

            if (PeripheralHapticsRoute != null)
            {
                string route = hasPeripheralHaptics
                    ? PadForge.Common.Input.Peripherals.PeripheralRouteText.Haptics(peripheralRow, slotLive)
                    : null;
                PeripheralHapticsRoute.Text = route ?? string.Empty;
                PeripheralHapticsRoute.Visibility = string.IsNullOrEmpty(route) ? Visibility.Collapsed : Visibility.Visible;
            }
            if (TabAdaptiveTriggers != null)
                TabAdaptiveTriggers.Visibility = hasAdaptiveTriggers || gripsPlayTriggers ? Visibility.Visible : Visibility.Collapsed;
            // Each trigger tab's title says in its tooltip what the tab
            // drives, and a Flydigi pad's triggers are neither a DualSense's
            // nor an Xbox pad's (#586), while a 2026 Steam Controller plays
            // the effects on its grips. The switch that plays a DualSense's
            // trigger vibrations on impulse motors is for a pad whose
            // triggers only vibrate through SDL: a Flydigi pad takes the
            // whole effect, so the switch would act on nothing there.
            bool isFlydigi = flydigiModel != PadForge.Engine.Flydigi.FlydigiApexModel.None;
            var words = PadForge.Resources.Strings.Strings.Instance;
            if (ImpulseTriggersTitle != null)
                ImpulseTriggersTitle.ToolTip = isFlydigi
                    ? words.Pad_ImpulseTriggers_Subtitle_Flydigi : words.Pad_ImpulseTriggers_Subtitle;
            if (AdaptiveTriggersTitle != null)
                AdaptiveTriggersTitle.ToolTip = gripsPlayTriggers
                    ? words.Pad_AdaptiveTriggers_Subtitle_Grips
                    : flydigiModel == PadForge.Engine.Flydigi.FlydigiApexModel.Apex6Pro
                    ? words.Pad_AdaptiveTriggers_Subtitle_FlydigiVibration
                    : isFlydigi ? words.Pad_AdaptiveTriggers_Subtitle_Flydigi : words.Pad_AdaptiveTriggers_Subtitle;
            if (AtTranslateRow != null)
                AtTranslateRow.Visibility = isFlydigi ? Visibility.Collapsed : Visibility.Visible;
            if (GameModImpulseLineHost != null)
                GameModImpulseLineHost.Visibility = isFlydigi ? Visibility.Collapsed : Visibility.Visible;
            if (GameModFlydigiLineHost != null)
                GameModFlydigiLineHost.Visibility = isFlydigi ? Visibility.Visible : Visibility.Collapsed;
            if (TabLighting != null)
                TabLighting.Visibility = (hasLightbar || hasGuideLed || hasPeripheralLighting)
                    ? Visibility.Visible : Visibility.Collapsed;
            // Lightbar-specific content hides when the tab is up for a
            // guide-LED-only device (Xbox / 2015 Steam Controller / Switch
            // home-LED devices, #226). A lit mouse, keyboard or vendor row
            // (#494) keeps the mode card and its own panel, without the
            // DualShock 4 or DualSense art or the Sony prose.
            if (LightbarModeCard != null)
                LightbarModeCard.Visibility = (hasLightbar || hasPeripheralLighting)
                    ? Visibility.Visible : Visibility.Collapsed;
            if (GameColorHoldHost != null)
                GameColorHoldHost.Visibility = PadForge.Common.Input.GameColorHold.Reaches(
                    PadForge.Common.Input.HMaestroProfileCatalog.GetProfileById((DataContext as PadViewModel)?.ProfileId),
                    isSonyPad, hasPeripheralLighting) ? Visibility.Visible : Visibility.Collapsed;
            if (LightbarPreviewPanel != null)
                LightbarPreviewPanel.Visibility = hasLightbar ? Visibility.Visible : Visibility.Collapsed;
            if (PeripheralLightingPanel != null)
                PeripheralLightingPanel.Visibility = hasPeripheralLighting ? Visibility.Visible : Visibility.Collapsed;
            // The Lighting Control line holds the switch on its line and the
            // Lighting Hold row under it, for a mouse or keyboard row alone.
            if (PeripheralLightingCard != null)
                PeripheralLightingCard.Visibility = hasPeripheralLighting && !vendorLightingRow
                    ? Visibility.Visible : Visibility.Collapsed;
            // The Lighting Hold row sits under the switch for a mouse or
            // keyboard whose device offers a hold above colors alone. A
            // vendor row or a unit row has no such choice, and its claim
            // asks for colors alone.
            int offeredHold = hasPeripheralLighting && !vendorLightingRow ? OfferedLightingHold(lightingRow) : 0;
            ShowLightingHold(PeripheralClaimLevelRow, PeripheralClaimLevelPicker, PeripheralClaimLevelHostModeItem, offeredHold);
            ShowLightingControlLine(PeripheralLightingCard, offeredHold);
            if (PeripheralLightingRoute != null)
            {
                // The hold this controller's claim carries, as the
                // dispatcher hands it over. The line names what is held at
                // no more than the device offers.
                int claimLevel = vendorLightingRow ? 0
                    : (int)(routeVm?.DeviceConfig?.PeripheralClaimLevel ?? ViewModels.PeripheralClaimLevel.Colors);
                string route = hasPeripheralLighting
                    ? PadForge.Common.Input.Peripherals.PeripheralRouteText.Lighting(lightingRow, routeSlot,
                        slotLive && (vendorLightingRow || routeVm?.DeviceConfig?.PeripheralLightingEnabled == true),
                        claimLevel)
                    : null;
                PeripheralLightingRoute.Text = route ?? string.Empty;
                PeripheralLightingRoute.Visibility = string.IsNullOrEmpty(route) ? Visibility.Collapsed : Visibility.Visible;
            }
            SyncKeyColorsCard(hasPeripheralLighting ? lightingRow : null);
            SyncLedStripsCard(hasPeripheralLighting ? lightingRow : null);
            // The group's label holds in its tooltip what the group's
            // paragraphs said: the lightbar's two for a pad with a lightbar,
            // the peripheral's one for a mouse, keyboard or vendor row. A
            // device with neither (a Guide button LED alone) gets no
            // tooltip, where one with nothing in it would open empty.
            if (LightingLightbarSubtitle != null)
                LightingLightbarSubtitle.Visibility = hasLightbar ? Visibility.Visible : Visibility.Collapsed;
            if (LightingPlayerIdleHint != null)
                LightingPlayerIdleHint.Visibility = hasLightbar ? Visibility.Visible : Visibility.Collapsed;
            if (PeripheralLightingSubtitle != null)
                PeripheralLightingSubtitle.Visibility = hasPeripheralLighting ? Visibility.Visible : Visibility.Collapsed;
            if (LightingGroupLabel != null)
                ToolTipService.SetIsEnabled(LightingGroupLabel, hasLightbar || hasPeripheralLighting);
            if (GuideLedCard != null)
                GuideLedCard.Visibility = hasGuideLed ? Visibility.Visible : Visibility.Collapsed;
            if (TabGyro != null)
                TabGyro.Visibility = hasGyro ? Visibility.Visible : Visibility.Collapsed;
            if (TabImpulseTriggers != null)
                TabImpulseTriggers.Visibility = hasImpulseTriggers ? Visibility.Visible : Visibility.Collapsed;
            if (TabTouchpad != null)
                TabTouchpad.Visibility = hasTouchpad ? Visibility.Visible : Visibility.Collapsed;
            if (TabAudio != null)
                TabAudio.Visibility = hasAudio ? Visibility.Visible : Visibility.Collapsed;
            if (TabPointer != null)
                TabPointer.Visibility = hasIrPointer ? Visibility.Visible : Visibility.Collapsed;
            if (TabMouse != null)
                TabMouse.Visibility = hasMouse ? Visibility.Visible : Visibility.Collapsed;
            if (TabWheel != null)
                TabWheel.Visibility = (hasWheel || hasGenericWheel) ? Visibility.Visible : Visibility.Collapsed;
            // The rotation range and the RPM LEDs are the native writers', so
            // the Wheel card shows for their wheels alone. The Centering card
            // shows for every wheel the group shows for.
            if (WheelCard != null)
                WheelCard.Visibility = hasWheel ? Visibility.Visible : Visibility.Collapsed;
            // The card follows the wheel as it is now: one routed through SDL
            // that connects after its settings loaded has its modes from here.
            _centeringRow = hasWheel || hasGenericWheel ? selectedRow : null;
            if (selectedRow != null && DataContext is PadViewModel centeringVm)
                centeringVm.SetCenteringWheel(wheelFacts);
            SyncCenteringLiveTimer();
            if (IndicatorLedsCard != null)
                IndicatorLedsCard.Visibility = hasIndicatorLeds ? Visibility.Visible : Visibility.Collapsed;

            // Steering Lock Feedback channels — expose each only on a device that can
            // do it. Trigger vibration = Xbox impulse triggers OR DualSense trigger
            // haptics; resistance = DualSense adaptive triggers only; lightbar pulse =
            // DualSense/DS4 lightbar; rumble pulse = grip-motor rumble. Hide the whole
            // card when the selected device can't do any of them.
            bool hasTriggerVib = hasImpulseTriggers || hasAdaptiveTriggers;
            bool anyLockChannel = hasRumble || hasTriggerVib || hasLightbar || hasAdaptiveTriggers;
            if (LockFeedbackCard != null)
                LockFeedbackCard.Visibility = anyLockChannel ? Visibility.Visible : Visibility.Collapsed;
            if (LockRumbleRow != null)
                LockRumbleRow.Visibility = hasRumble ? Visibility.Visible : Visibility.Collapsed;
            if (LockTriggerVibRow != null)
                LockTriggerVibRow.Visibility = hasTriggerVib ? Visibility.Visible : Visibility.Collapsed;
            if (LockLightbarRow != null)
                LockLightbarRow.Visibility = hasLightbar ? Visibility.Visible : Visibility.Collapsed;
            if (LockResistanceRow != null)
                LockResistanceRow.Visibility = hasAdaptiveTriggers ? Visibility.Visible : Visibility.Collapsed;
            // Pulse length drives the rumble/trigger pulse channels (the lightbar has its
            // own Hold + Decay; resistance is continuous, no pulse).
            if (LockPulseSection != null)
                LockPulseSection.Visibility = (hasRumble || hasTriggerVib) ? Visibility.Visible : Visibility.Collapsed;
            if (LockLightbarSection != null)
                LockLightbarSection.Visibility = hasLightbar ? Visibility.Visible : Visibility.Collapsed;
            // Trigger fold (#271 item 2): only meaningful on a device with
            // body rumble but no trigger motors. Those are the devices
            // whose sink drops the game's LT/RT channels. Xbox One+ pads
            // render the triggers natively, so the row hides there.
            if (FfbTriggerFoldChk != null)
                FfbTriggerFoldChk.Visibility = (hasRumble && !hasImpulseTriggers)
                    ? Visibility.Visible : Visibility.Collapsed;
            // Swap Left and Right Motors (#494): a haptic mouse, keyboard or
            // the Razer Sensa row plays one level, the stronger motor
            // (PeripheralOutputs.SetMotors), so swapping changes nothing
            // there and the row hides. Left Motor and Right Motor stay, since
            // each scales its motor before the stronger one is taken.
            if (FfbSwapMotorsRow != null)
                FfbSwapMotorsRow.Visibility = hasPeripheralHaptics ? Visibility.Collapsed : Visibility.Visible;
            // Compass-anchored yaw (#271 item 5): the magnetometer ships on
            // the Switch 2 Joy-Cons, the same identity set as the optical
            // mouse, so the mouse capability doubles as the gate.
            if (CompassYawCard != null)
                CompassYawCard.Visibility = hasS2Mag ? Visibility.Visible : Visibility.Collapsed;
            // Pitch and roll simulation (#472): the DualShock 3, whose gyro
            // measures yaw only. The same predicate gates the engine and the
            // slot summary token.
            if (GyroSimulationCard != null)
                GyroSimulationCard.Visibility = simulatesGyro ? Visibility.Visible : Visibility.Collapsed;
            // Gyro-rate cards (#392): hidden on an accelerometer-only device.
            var rateVis = hasGyroRate ? Visibility.Visible : Visibility.Collapsed;
            // The Gyro card's rows by these names (the sections pass): the
            // card itself stays, since its live horizon reads the
            // accelerometer alone.
            if (GyroPassthroughCard != null) GyroPassthroughCard.Visibility = rateVis;
            if (GyroCalibrationCard != null) GyroCalibrationCard.Visibility = rateVis;
            if (GyroSensitivityCard != null) GyroSensitivityCard.Visibility = rateVis;
            if (GyroSensitivityMore != null) GyroSensitivityMore.Visibility = rateVis;
            if (GyroRatesLive != null) GyroRatesLive.Visibility = rateVis;
            if (GyroResponseCard != null) GyroResponseCard.Visibility = rateVis;
            if (GyroEngageCard != null) GyroEngageCard.Visibility = rateVis;
            if (GyroSpaceCard != null) GyroSpaceCard.Visibility = rateVis;

            // Family-correct preview (#175): same PID split as the
            // capability gates above. Rebuild the art scene only when the
            // Sony family actually changed (this sync re-runs on every slot
            // / tab / device churn and must not reload bitmaps), then let
            // the animation engine re-seed the fresh targets.
            if (hasLightbar)
            {
                if (_lightbarBuiltFamilyIsDs4 != lightbarIsDs4)
                    BuildLightbarPreview(lightbarIsDs4);
                SyncLightbarPreview();
            }

            // Sync the per-pad pivot to the active device. PadViewModel
            // recomputes MaxTouchpadIndex / SelectedTouchpadIndex and
            // triggers a settings reload for the new (device, pad).
            // The zero-reset is the else of THIS branch, not the mouse one
            // below: keyed on hasMouse it fired for every non-mouse device,
            // wiping the count set two lines earlier, so a DualSense or Steam
            // Controller reported zero touchpads and the multi-pad selector
            // never appeared.
            if (DataContext is PadViewModel vmTouch && hasTouchpad)
            {
                vmTouch.RecomputeTouchpadCountForActiveDevice(numTouchpads);
                vmTouch.LoadTouchpadGestureSettingsForActiveDevice();
            }
            else if (DataContext is PadViewModel vmNoTouch)
            {
                vmNoTouch.RecomputeTouchpadCountForActiveDevice(0);
            }

            // Mouse group (#200): reload the per-(slot, device) gesture
            // settings whenever the active device changes.
            if (DataContext is PadViewModel vmMouse && hasMouse)
                vmMouse.LoadMouseGestureSettingsForActiveDevice();

            // SelectedConfigTab tag values: 0 Controller, 1 Macros, 2 Mappings,
            // 3 Sticks, 4 Triggers, 5 Force Feedback, 6 Adaptive Triggers,
            // 7 Lighting, 8 Gyro, 9 Impulse Triggers, 10 Touchpad, 11 Wheel,
            // 12 Audio, 13 Pointer, 14 Mouse, 15 Menus, 16 Bass Shakers,
            // 17 Output. Macros, Mappings and Menus show on every slot type.
            // MIDI and VR hide Sticks and Triggers. Keyboard and Mouse hides
            // Triggers, and so does an Extended or Nintendo slot with no
            // trigger axes. Force Feedback and tabs 6 through 14 follow the
            // selected device's capabilities above. Bass Shakers and Output
            // are slot-type gates (PadViewModel.RumbleAudioTabVisible and
            // OutputTabVisible).
            //
            // Each of tabs 3 to 14 is a group of a section now (#574), and
            // the lines above gave every group its visibility. A section
            // whose groups are all hidden leaves the header, and a selection
            // on a hidden tab moves. One rule covers every tab, where a chain
            // of one test per tab stood. The chain stated each rule a second
            // time and fell out of step with the lines above four times
            // (VR's Sticks and Triggers, a raw device's Triggers and Force
            // Feedback, Lighting, the Wheel), which left the user on a
            // collapsed tab or threw them off a shown one.
            SyncSectionVisibility();
            EnsureSelectedTabAvailable();
        }

        /// <summary>Each group of a stacked section by its x:Name, with the tab
        /// that shows it. The page finds a tab's group here, and Search (#574)
        /// places what it reads from this page's markup by the same table.</summary>
        internal static readonly IReadOnlyDictionary<string, int> TabOfGroupName = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["TabSticks"] = 3,
            ["TabTriggers"] = 4,
            ["TabForceFeedback"] = 5,
            ["TabAdaptiveTriggers"] = 6,
            ["TabLighting"] = 7,
            ["TabGyro"] = 8,
            ["TabImpulseTriggers"] = 9,
            ["TabTouchpad"] = 10,
            ["TabWheel"] = 11,
            ["TabAudio"] = PadViewModel.AudioTabIndex,
            ["TabPointer"] = 13,
            ["TabMouse"] = 14,
            ["TabBassShakers"] = PadViewModel.BassShakersTabIndex,
        };

        /// <summary>The group that holds a tab's content in its section, null
        /// for the tabs that are parts of Buttons and of Macros and
        /// Menus.</summary>
        private FrameworkElement GroupOfTab(int tab)
        {
            foreach (var (name, of) in TabOfGroupName)
                if (of == tab)
                    return FindName(name) as FrameworkElement;
            return null;
        }

        /// <summary>The scrolling column of a stacked section, null for
        /// Buttons and for Macros and Menus.</summary>
        private ScrollViewer ScrollOfSection(int section) => section switch
        {
            PadViewModel.SticksSection => SticksSectionScroll,
            PadViewModel.RumbleSection => RumbleSectionScroll,
            PadViewModel.MotionSection => MotionSectionScroll,
            PadViewModel.LightsSection => LightsSectionScroll,
            _ => null,
        };

        /// <summary>A section's header button, which the guided pointer
        /// rings on the way to a place in it (#600).</summary>
        internal RadioButton SectionButton(int section) => ButtonOfSection(section);

        /// <summary>The header button of a section.</summary>
        private RadioButton ButtonOfSection(int section) => section switch
        {
            PadViewModel.ButtonsSection => SectionButtons,
            PadViewModel.SticksSection => SectionSticks,
            PadViewModel.RumbleSection => SectionRumble,
            PadViewModel.MotionSection => SectionMotion,
            PadViewModel.LightsSection => SectionLights,
            PadViewModel.MacrosSection => SectionMacros,
            _ => null,
        };

        /// <summary>Whether a tab has anything to show for this controller
        /// and its selected device. Preview, Mappings, Macros and Menus
        /// always do. Output and Bass Shakers follow the view model's
        /// slot-type gates, read from the view model: this runs from the
        /// gate's own change notice, which can come before the binding moves
        /// the element. Every other tab is a group whose visibility
        /// SyncTabVisibility set.</summary>
        internal bool IsTabAvailable(int tab)
        {
            if (DataContext is not PadViewModel vm) return tab == 0;
            if (tab == PadViewModel.OutputTabIndex) return vm.OutputTabVisible;
            if (tab == PadViewModel.BassShakersTabIndex) return vm.RumbleAudioTabVisible;
            if (PadViewModel.SectionOfTab(tab) < 0) return false;
            var group = GroupOfTab(tab);
            return group == null || group.Visibility == Visibility.Visible;
        }

        /// <summary>The first tab of a section that has something to show,
        /// in page order, or -1 when the section is empty for this
        /// controller.</summary>
        internal int FirstAvailableTab(int section)
        {
            foreach (int tab in PadViewModel.TabsOfSection(section))
                if (IsTabAvailable(tab))
                    return tab;
            return -1;
        }

        /// <summary>Shows a section's header button while the section has
        /// something for this controller and its selected device. A
        /// controller with no gyro, touchpad or pointer has no Motion and
        /// Touch, as it had none of those three tabs.</summary>
        private void SyncSectionVisibility()
        {
            if (SectionButtons == null) return;
            for (int section = 0; section < PadViewModel.SectionCount; section++)
            {
                var button = ButtonOfSection(section);
                if (button != null)
                    button.Visibility = FirstAvailableTab(section) >= 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>Moves a selection off a tab that has nothing to show: to
        /// the first tab of the same section that has, so the user stays in
        /// the section they were reading, else to the preview.</summary>
        private void EnsureSelectedTabAvailable()
        {
            if (DataContext is not PadViewModel vm) return;
            int tab = vm.SelectedConfigTab;
            if (IsTabAvailable(tab)) return;
            int fallback = FirstAvailableTab(PadViewModel.SectionOfTab(tab));
            GoToTab(vm, fallback >= 0 ? fallback : 0, keepScroll: true);
        }

        private void BindActiveModelView()
        {
            bool isMidi = IsMidi();
            bool isKBM = IsKBM();
            bool isSchematic = IsExtended();
            bool is2D = GetSettingsVm()?.Use2DControllerView ?? false;

            // Unbind all first
            ControllerModel3D.Unbind();
            ControllerModel2D.Unbind();
            ControllerSchematic.Unbind();
            MidiPreview.Unbind();
            KBMPreview.Unbind();
            VRPreview.Unbind();

            if (DataContext is not PadViewModel vm) return;

            // The touch sensors' capsules sit over the 2D and 3D views alike
            // and record through the same funnel.
            TouchSensors.ControllerElementRecordRequested -= OnModelRecordRequested;
            TouchSensors.ControllerElementRecordRequested += OnModelRecordRequested;

            if (isKBM)
            {
                KBMPreview.ControllerElementRecordRequested -= OnModelRecordRequested;
                KBMPreview.ControllerElementRecordRequested += OnModelRecordRequested;
                KBMPreview.Bind(vm);
            }
            else if (isMidi)
            {
                MidiPreview.ControllerElementRecordRequested -= OnModelRecordRequested;
                MidiPreview.ControllerElementRecordRequested += OnModelRecordRequested;
                MidiPreview.Bind(vm);
            }
            else if (IsVr())
            {
                VRPreview.ControllerElementRecordRequested -= OnModelRecordRequested;
                VRPreview.ControllerElementRecordRequested += OnModelRecordRequested;
                VRPreview.Bind(vm);
            }
            else if (isSchematic)
            {
                ControllerSchematic.ControllerElementRecordRequested -= OnModelRecordRequested;
                ControllerSchematic.ControllerElementRecordRequested += OnModelRecordRequested;
                ControllerSchematic.Bind(vm);
            }
            else if (is2D)
            {
                ControllerModel2D.ControllerElementRecordRequested -= OnModelRecordRequested;
                ControllerModel2D.ControllerElementRecordRequested += OnModelRecordRequested;
                ControllerModel2D.Bind(vm);
                ControllerModel2D.AnnotationChipNavigateRequested -= OnAnnotationChipNavigate;
                ControllerModel2D.AnnotationChipNavigateRequested += OnAnnotationChipNavigate;
                ControllerModel2D.AnnotationsToggled -= OnAnnotationsToggled;
                ControllerModel2D.AnnotationsToggled += OnAnnotationsToggled;
                ControllerModel2D.AnnotationsEnabled = vm.AnnotationOverlayEnabled;
            }
            else
            {
                ControllerModel3D.ControllerElementRecordRequested -= OnModelRecordRequested;
                ControllerModel3D.ControllerElementRecordRequested += OnModelRecordRequested;
                ControllerModel3D.Bind(vm);
                ControllerModel3D.AnnotationChipNavigateRequested -= OnAnnotationChipNavigate;
                ControllerModel3D.AnnotationChipNavigateRequested += OnAnnotationChipNavigate;
                ControllerModel3D.AnnotationsToggled -= OnAnnotationsToggled;
                ControllerModel3D.AnnotationsToggled += OnAnnotationsToggled;
                ControllerModel3D.AnnotationsEnabled = vm.AnnotationOverlayEnabled;
            }
        }

        private void OnModelRecordRequested(object sender, string targetName)
        {
            // The press landed on a control, so its release lets go of none.
            _pictureClickActed = true;
            if (DataContext is PadViewModel vm)
            {
                // The record handler's row lookup needs the slot's own row
                // names, and an element with no row of that grammar is
                // ignored.
                targetName = MappingTargetOf(vm, targetName);
                if (targetName == null) return;
                // The clicked control is the picked one, whether or not a
                // recording starts for it (none does with no device to listen
                // to), so the bar under the picture shows its rows (#574).
                vm.PickedTarget = targetName;
            }
            ControllerElementRecordRequested?.Invoke(this, targetName);
        }

        /// <summary>The row a picture's control names. Nintendo slots and a
        /// Valve lettered profile ride the raw surface: the preview art
        /// speaks the Xbox-style element grammar ("ButtonA",
        /// "LeftThumbAxisXNeg") but the mapping grid's rows are
        /// RawBtn/RawAxis/RawPov, so the name is translated. Null for an
        /// element with no raw counterpart.</summary>
        private static string MappingTargetOf(PadViewModel vm, string pictureTarget)
        {
            if (vm.OutputType == Engine.VirtualControllerType.Nintendo
                || (vm.OutputType == Engine.VirtualControllerType.Extended
                    && MacroButtonNames.IsValveLetteredProfile(vm.ProfileId)))
                return Models2D.NintendoPreviewMap.ToRaw(pictureTarget, vm.ProfileId);
            return pictureTarget;
        }

        /// <summary>Write the annotation-overlay toggle back to the VM so the
        /// state survives preview swaps within the session (#175 roadmap 1).
        /// Session-only: PadViewModel.AnnotationOverlayEnabled is never
        /// persisted to PadSetting.</summary>
        private void OnAnnotationsToggled(object sender, bool enabled)
        {
            if (DataContext is PadViewModel vm)
                vm.AnnotationOverlayEnabled = enabled;
        }

        /// <summary>Annotation chip click: pick the chip's control, so the bar
        /// under the picture shows its row with its editor open. It was a
        /// jump to the Mappings tab while the table lived there (#574).</summary>
        private void OnAnnotationChipNavigate(object sender, string targetSettingName)
        {
            // A legend tag was clicked: that click lets go of no control.
            _pictureClickActed = true;
            if (DataContext is not PadViewModel vm) return;
            if (vm.RowOfTarget(targetSettingName) == null) return;
            vm.PickedTarget = targetSettingName;
            // A second click on the chip of the control already picked
            // changes no value, and its row may have been closed since.
            SyncPickedRowSelection();
        }

        // ─────────────────────────────────────────────
        //  Buttons: the picture and the list (#574)
        // ─────────────────────────────────────────────

        /// <summary>What the fields of an equalizer's band take in one
        /// line.</summary>
        private const double EqBandWidth = 576;

        public static readonly DependencyProperty AreEqBandsNarrowProperty =
            DependencyProperty.Register(nameof(AreEqBandsNarrow), typeof(bool), typeof(PadPage));

        /// <summary>The fields of an equalizer's band need two lines.</summary>
        public bool AreEqBandsNarrow
        {
            get => (bool)GetValue(AreEqBandsNarrowProperty);
            private set => SetValue(AreEqBandsNarrowProperty, value);
        }

        /// <summary>The least height the picture has, in a window too short
        /// to give it more, with no labels that need more.</summary>
        private const double PictureMinHeight = 200;

        /// <summary>The picture's height in a viewport: what the viewport has
        /// left after what is always in view with it, the bar under it with
        /// one plain source, and the output cards at their folded
        /// height. So the first look, a control picked and every card
        /// folded, fits the viewport and has nothing to scroll, as the
        /// Buttons board has it (#574). A pick whose bar is taller pushes
        /// the cards down by the difference, and the picture keeps its
        /// height from one pick to the next. With the bar left out, the
        /// bar a pick showed pushed the cards out of view (seen
        /// 2026-11-12), and a fixed room of 124 under the picture before
        /// that cut the second folded card off (seen 2026-11-11).
        ///
        /// <para>The height is a whole number of the screen's pixels, two
        /// less than fits. <paramref name="pixelsPerUnit"/> is the display
        /// scale, 1.5 at 150%. Each row of the page is rounded to whole
        /// pixels on its own, so a page drawn to the last pixel could come
        /// out one taller than its viewport and get a scroll bar with
        /// nothing to scroll. A height that lands on half a pixel, as 575
        /// does at 150%, would be rounded by the page's grid with the rows
        /// around it. The thousandth keeps a sum a hair under a whole pixel
        /// from losing that pixel.</para>
        ///
        /// <para>In a window too short for the labels the page scrolls and the
        /// labels stay whole: <paramref name="legend"/> is the height they
        /// need (<see cref="LegendColumn.HeightFor"/>), taken up to the next
        /// whole pixel, 0 for none. In the program's own first window the
        /// picture had its least height, and up to eight labels lay over its
        /// edge or behind its buttons. While a bar shows, the labels' height
        /// counts only as far as the bar stays in view, since the bar is
        /// where the picked control's source is chosen. The labels then make
        /// do with the height that is left
        /// (<see cref="LegendColumn.Fit"/>).</para></summary>
        internal static double PictureHeightFor(double viewport, double line, double bar, double foldedCards, double pixelsPerUnit, double legend = 0)
        {
            if (!(pixelsPerUnit > 0)) pixelsPerUnit = 1;
            double room = viewport - line - bar - foldedCards;
            double pixels = Math.Floor(room * pixelsPerUnit + 0.001) - 2;
            double least = Math.Ceiling(legend * pixelsPerUnit - 0.001) / pixelsPerUnit;
            if (bar > 0) least = Math.Min(least, (Math.Floor((viewport - line - bar) * pixelsPerUnit + 0.001) - 2) / pixelsPerUnit);
            return Math.Max(Math.Max(PictureMinHeight, least), pixels / pixelsPerUnit);
        }

        /// <summary>The output cards' height with every card folded: the
        /// group as it stands with its margins, less what each open card
        /// shows under its line. An open card therefore leaves the picture's
        /// height as it was, and the page under it grows and scrolls. Not a
        /// number while the group cannot be measured: it is hidden, as it is
        /// in the list, or it has not been laid out. It goes by the group's
        /// own Visibility, as the foot's and the bar's heights do, and not
        /// by whether the page is on a screen: a page drawn off a screen
        /// read no cards and sized its picture as if there were none.</summary>
        private double FoldedOutputHeight()
        {
            // The slot's own card stands over the output cards.
            double own = FoldedSlotCardHeight();
            if (OutputGroup == null || OutputGroup.Visibility != Visibility.Visible || OutputGroup.ActualHeight <= 0) return own > 0 ? own : double.NaN;
            double height = OutputGroup.ActualHeight + OutputGroup.Margin.Top + OutputGroup.Margin.Bottom;
            foreach (var card in new[] { SocdFoldCard, KbmSocdFoldCard, KeepAwakeFoldCard })
            {
                if (card == null || card.Visibility != Visibility.Visible || !card.IsExpanded) continue;
                if (card.Template?.FindName("ExpandSite", card) is FrameworkElement open)
                    height -= open.ActualHeight;
            }
            return Math.Max(0, height) + own;
        }

        /// <summary>The slot's own card under the picture's card, folded: a
        /// MIDI slot's with its More row closed, an Extended slot's without
        /// what Customize shows. Nothing for a slot that has none. It goes
        /// by each card's own Visibility, which the slot's type sets.</summary>
        private double FoldedSlotCardHeight()
        {
            if (MidiConfigBar != null && MidiConfigBar.Visibility == Visibility.Visible && MidiConfigBar.ActualHeight > 0)
            {
                double card = MidiConfigBar.ActualHeight + MidiConfigBar.Margin.Top + MidiConfigBar.Margin.Bottom;
                if (MidiMore != null && MidiMore.IsExpanded
                    && MidiMore.Template?.FindName("ExpandSite", MidiMore) is FrameworkElement more)
                    card -= more.ActualHeight;
                return Math.Max(0, card);
            }
            if (ExtendedConfigBar != null && ExtendedConfigBar.Visibility == Visibility.Visible && ExtendedConfigBar.ActualHeight > 0)
            {
                double card = ExtendedConfigBar.ActualHeight + ExtendedConfigBar.Margin.Top + ExtendedConfigBar.Margin.Bottom;
                if (ExtendedCustomRows != null && ExtendedCustomRows.Visibility == Visibility.Visible)
                    card -= ExtendedCustomRows.ActualHeight;
                return Math.Max(0, card);
            }
            return 0;
        }

        /// <summary>The folded height last measured.</summary>
        private double _foldedOutputMeasured = double.NaN;

        /// <summary>The bar's height with one plain source, before the page
        /// has measured one: its head, the box's head, one source's line,
        /// Add Source and the output's line, with their insets. The picture
        /// is sized from it until a plain row shows and is measured.</summary>
        internal const double PictureBarBaseHeight = 251;

        /// <summary>The bar's height with one plain source, last measured.</summary>
        private double _barMeasured = PictureBarBaseHeight;

        /// <summary>The bar's height at its least, with its margins: the
        /// bar of a control with one row whose one source is plain
        /// (<see cref="IsPlainOneSource"/>). Not a number while the bar
        /// shows a control with several rows or a row with more lines, or
        /// is hidden or not laid out, and the last measurement stands
        /// then. It goes by the bar's own Visibility, as the foot's height
        /// does, and not by whether the bar is on a screen yet.</summary>
        private double PlainBarHeight()
        {
            if (PictureBar == null || PictureBar.Visibility != Visibility.Visible || PictureBar.ActualHeight <= 0) return double.NaN;
            if (PickedBlocks == null || PickedBlocks.Items.Count != 1) return double.NaN;
            // The bar holds the row's lines, and grows with its sources. Its
            // height with one plain source is the one the picture is sized
            // from, so adding a source never resizes the picture.
            if (DataContext is not PadViewModel { PickedRow: { } row } || !IsPlainOneSource(row)) return double.NaN;
            return PictureBar.ActualHeight + PictureBar.Margin.Top + PictureBar.Margin.Bottom;
        }

        /// <summary>Whether a row is one source read through its own input
        /// with nothing under it: the bar is at its least height then.</summary>
        internal static bool IsPlainOneSource(MappingItem row)
            => row != null && row.ExtraSources.Count == 0 && row.IsPrimaryDirect
               && !row.IsDeadZoneApplicable && !row.ShouldShowCustomExpression && !row.IsMotionAxisRow
               && !row.IsInvertOutputApplicable && !row.IsGyroSource && !row.IsGyroLeanSource
               && !row.IsParamAccelApplicable && !row.IsShapingShown && !row.IsMouseCursorSource && !row.IsIrPointerSource
               && !row.IsMouseMotionSource && !row.ShouldShowEmptyDirectionHint;

        /// <summary>The folded height, or the bar's plain height, to
        /// size the picture from. The rules below hold for both, with the
        /// bar's showing in place of a type's having cards.
        ///
        /// <para>A controller type with no output cards needs none, and
        /// leaves the last measurement alone for the type that has
        /// them.</para>
        ///
        /// <para>While the cards cannot be measured the last measurement
        /// stands. The picture is sized the moment the view changes, before
        /// the cards are back on the page, and the cards then come back at
        /// the size they had, which raises no size change to correct a
        /// guess. Sizing from zero there left the picture 17 too tall after
        /// every visit to the list, with the second card cut off (seen
        /// 2026-11-11). Cards that come back at another size do raise the
        /// change, and are measured then.</para>
        ///
        /// <para>A measurement within two of the last one is the last one.
        /// Each part of an open card is rounded to whole pixels on its own,
        /// so the folded height read while a card is open can differ by one
        /// from the height read with it closed, and the picture moved by a
        /// pixel each time a card opened. A card that comes or goes changes
        /// the height by far more than that.</para></summary>
        internal static double SteadyFoldedHeight(bool typeHasCards, double measured, ref double lastMeasured)
        {
            if (!typeHasCards) return 0;
            if (double.IsNaN(measured)) return double.IsNaN(lastMeasured) ? 0 : lastMeasured;
            if (Math.Abs(measured - lastMeasured) < 2) return lastMeasured;
            lastMeasured = measured;
            return measured;
        }

        /// <summary>Under the picture the picked row is the table's selected
        /// row, so its editor and its options show. In the list the picked
        /// row is selected and brought into view, so a switch from the
        /// picture lands on the control that was open there.</summary>
        private void SyncPickedRowSelection()
        {
            if (DataContext is not PadViewModel vm || MappingDataGrid == null) return;
            // A cell's click records and leaves its row as it is.
            if (_keepPickedRowClosed && vm.IsButtonsListView) return;
            var row = vm.RowOfTarget(vm.PickedTarget);
            if (row == null || !MappingDataGrid.Items.Contains(row)) return;
            OpenGroupOf(vm, row);
            if (!ReferenceEquals(MappingDataGrid.SelectedItem, row))
                MappingDataGrid.SelectedItem = row;
        }

        /// <summary>Opens the list's group of a row that is to be shown. A
        /// row in a folded group is on no page.</summary>
        private void OpenGroupOf(PadViewModel vm, MappingItem row)
        {
            if (vm.ListIsGrouped && !vm.IsListGroupOpen(row.Category))
            {
                vm.SetListGroupOpen(row.Category, true);
                SyncLiveListGroups();
            }
        }

        // ─────────────────────────────────────────────
        //  The list's groups (#574). The view model holds which ones are
        //  folded, by category. A group's Expander is rebuilt, or handed
        //  another group, whenever the table's rows change, so it takes
        //  its state from the view model each time, and gives the view
        //  model the state the user sets on it.
        // ─────────────────────────────────────────────

        /// <summary>A group's Expander came on the page.</summary>
        private void ListGroup_Synced(object sender, RoutedEventArgs e) => SyncListGroup(sender as Expander);

        /// <summary>A group's Expander was handed another group.</summary>
        private void ListGroup_ContextChanged(object sender, DependencyPropertyChangedEventArgs e)
            => SyncListGroup(sender as Expander);

        /// <summary>Opens or folds a group's Expander as the view model
        /// holds its category. An Expander that is no group's, one inside
        /// a row, is left alone.</summary>
        private void SyncListGroup(Expander group)
        {
            if (group?.DataContext is not CollectionViewGroup { Name: MappingCategory category }) return;
            if (DataContext is not PadViewModel vm) return;
            bool open = vm.IsListGroupOpen(category);
            if (group.IsExpanded != open) group.IsExpanded = open;
        }

        /// <summary>Brings every group on the page in step with the view
        /// model, after the page's own code opened one.</summary>
        private void SyncLiveListGroups()
        {
            var groups = MappingDataGrid?.Items.Groups;
            if (groups == null) return;
            foreach (object group in groups)
            {
                if (MappingDataGrid.ItemContainerGenerator.ContainerFromItem(group) is GroupItem item)
                    SyncListGroup(FindDescendant<Expander>(item));
            }
        }

        /// <summary>A group was opened or folded, by its band or by a screen
        /// reader. The event bubbles, so one from an Expander inside a row
        /// is passed over.</summary>
        private void ListGroup_Toggled(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander group || !ReferenceEquals(e.OriginalSource, group)) return;
            if (group.DataContext is not CollectionViewGroup { Name: MappingCategory category }) return;
            if (DataContext is PadViewModel vm) vm.SetListGroupOpen(category, group.IsExpanded);
        }

        /// <summary>Buttons went from the picture to the list or back. The
        /// view model has already given the table that view's rows.</summary>
        private void OnButtonsViewChanged()
        {
            SyncButtonsLayout();
            SyncPickedRowSelection();
            // The list's head comes back with the list, and stands over the
            // rows once the table has been laid out again.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(SyncListHeadInset));
        }

        /// <summary>Lays Buttons out for its view. The picture's view is a
        /// page that scrolls: the picture gets a height of its own, what the
        /// section's viewport has left after the top row, the bar and the
        /// folded cards, and the picked control's rows and the output cards
        /// follow at their full height. Sharing one screen among them was
        /// tried first, and an open row with an open card left the 3D view
        /// a strip that showed the middle of the controller (seen
        /// 2026-11-11). The list does not scroll the page: its table has the
        /// section and scrolls its own rows. The List board draws the list
        /// in the page's scroll, and with every row on the page a Keyboard +
        /// Mouse slot's list first opened in 707 ms against 457 (measured
        /// off screen, 2026-11-12), so the table keeps its own.</summary>
        private void SyncButtonsLayout()
        {
            if (ButtonsScroll == null || MappingDataGrid == null) return;
            if (DataContext is not PadViewModel vm) return;
            if (vm.IsButtonsListView)
            {
                ButtonsScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                ButtonsPictureRow.Height = GridLength.Auto;
                ButtonsTableRow.Height = new GridLength(1, GridUnitType.Star);
                ButtonsFillRow.Height = GridLength.Auto;
                MappingDataGrid.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
                return;
            }
            // The page's scroll bar is drawn in the 32 the view keeps at
            // its sides, clear of the cards' right edge.
            ButtonsScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ButtonsTableRow.Height = GridLength.Auto;
            // The empty last row takes what the viewport has left under
            // the cards. A grid with pixels left over hands them to its
            // rows, one each, and to other rows once the page is taller
            // than the viewport: with a card open the line under the
            // picture sat a pixel higher and the first card two (measured
            // 2026-11-11, 1253 and 1315 against 1252 and 1313).
            ButtonsFillRow.Height = new GridLength(1, GridUnitType.Star);
            MappingDataGrid.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            double viewport = ButtonsScroll.ActualHeight;
            if (viewport <= 0) return;
            // What the picture leaves room for: the room the page
            // keeps under its last card, and the foot a Keyboard + Mouse
            // slot has at the card's foot. The top row sits above the page
            // and is not part of its viewport. The line a recording shows
            // is a row under the picture that the page grows by, as the
            // Buttons board draws it, so the picture keeps its size while it
            // shows. Then the bar under the picture, with one plain source,
            // and the folded cards. In a window too short for all of it the
            // cards leave the view first, then labels, and the bar's foot
            // only once the picture has its least height.
            double around = ButtonsPage.Margin.Bottom + ButtonsFootHeight();
            double bar = SteadyFoldedHeight(vm.ShowPictureBar, PlainBarHeight(), ref _barMeasured);
            double folded = SteadyFoldedHeight(vm.OutputTabVisible || vm.ShowMidiCard, FoldedOutputHeight(), ref _foldedOutputMeasured);
            // The view that does not show has no labels.
            double legend = Math.Max(ControllerModel2D.LegendHeight, ControllerModel3D.LegendHeight);
            double scale = VisualTreeHelper.GetDpi(ButtonsScroll).DpiScaleY;
            // The line under the picture takes its whole pixels of the row.
            if (legend > 0) legend += Math.Ceiling(PictureGround.BorderThickness.Bottom * scale) / scale;
            double picture = PictureHeightFor(viewport, around, bar, folded, scale, legend);
            ButtonsPictureRow.Height = new GridLength(picture);
        }

        /// <summary>The bar under the picture changed height: it came with a
        /// pick, or the chosen row has more or fewer lines. While it shows
        /// the picture is sized again, from the bar's plain height, which
        /// the first plain row measures.</summary>
        private void PictureBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.HeightChanged && DataContext is PadViewModel vm && vm.ShowPictureBar) SyncButtonsLayout();
        }

        private void ButtonsRoot_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.HeightChanged) SyncButtonsLayout();
        }

        /// <summary>The height of the slot's own foot at the foot of the
        /// picture's card, with its margins: a Keyboard + Mouse slot's
        /// line. Nothing while the slot has none. It goes by the foot's own
        /// Visibility, which the slot's type sets, and not by whether the
        /// foot is on a screen yet: the picture is sized before it is.</summary>
        private double ButtonsFootHeight()
        {
            if (KbmDeviceBar == null || KbmDeviceBar.Visibility != Visibility.Visible) return 0;
            return KbmDeviceBar.ActualHeight + KbmDeviceBar.Margin.Top + KbmDeviceBar.Margin.Bottom;
        }

        /// <summary>The foot changed height: it wrapped onto a second line,
        /// or a half of the slot came or went. The picture is sized with the
        /// foot in view.</summary>
        private void ButtonsFoot_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.HeightChanged) SyncButtonsLayout();
        }

        /// <summary>The foot came or went with the slot's type.</summary>
        private void ButtonsFoot_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => SyncButtonsLayout();

        /// <summary>The output cards changed height: a card came or went
        /// with the controller's type, or one opened or closed. The picture
        /// is sized from their folded height, which the first layout has not
        /// measured yet and a card's coming or going changes. An open card
        /// changes the group's height and not its folded height, so the
        /// picture stays as it was then.</summary>
        private void OutputGroup_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.HeightChanged) SyncButtonsLayout();
        }

        /// <summary>Under the picture the table shows every one of its few
        /// rows and the page around it scrolls. A data grid's own scroll
        /// viewer takes the wheel even with nothing to scroll, so there the
        /// wheel goes to the page. That also keeps a turn of the wheel over
        /// a closed picker in the row from changing the picker's choice
        /// while the page was meant to move. An open picker's list is a
        /// window of its own, and its wheel never comes here.</summary>
        private void MappingDataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || ButtonsScroll == null) return;
            if (DataContext is not PadViewModel vm || !vm.IsButtonsPictureView) return;
            e.Handled = true;
            ButtonsScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender,
            });
        }

        /// <summary>The line under the picture's Stop: ends Map All when it
        /// runs, else cancels the one recording. The cancel goes the way a
        /// second click on the control goes, through the page's record
        /// event, which the window answers by canceling the recording of
        /// the control it is told is already recording.</summary>
        private void ListeningStop_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            if (vm.IsMapAllActive)
            {
                vm.StopMapAll();
                return;
            }
            string target = vm.CurrentRecordingTarget;
            if (!string.IsNullOrEmpty(target))
                ControllerElementRecordRequested?.Invoke(this, target);
        }

        // ─────────────────────────────────────────────
        //  The bar under the picture (keep16). A stick's or the D-pad's
        //  rows are named in its head, and the chosen one is the current
        //  row: its lines show under the head.
        // ─────────────────────────────────────────────

        /// <summary>A click on a row's name in the bar's head makes it the
        /// bar's current row. Rows of one control are already under the
        /// picture together, so the pick changes no rows.</summary>
        private void PickedRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is MappingItem row && DataContext is PadViewModel vm)
                vm.PickedTarget = row.TargetSettingName;
        }

        /// <summary>The cross at the bar's end lets go of the picked
        /// control, as a click on the bare picture and Escape do.</summary>
        private void PickedLetGo_Click(object sender, RoutedEventArgs e) => LetGoOfThePick();

        // ─────────────────────────────────────────────
        //  The list's cells (keep16). A click on a cell records for its
        //  row from the cell's device. The row stays closed.
        // ─────────────────────────────────────────────

        private RowCell _listCellDown;
        private bool _keepPickedRowClosed;

        private void ListCell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            => _listCellDown = (sender as FrameworkElement)?.DataContext as RowCell;

        /// <summary>A click that began and ended on one cell records for
        /// the cell's row: on a tag, that input again, and beside the tags,
        /// another input. The fold's cell and a cell of a device that is not
        /// connected record nothing, and neither does a row that cannot
        /// record.</summary>
        private void ListCell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var down = _listCellDown;
            _listCellDown = null;
            if ((sender as FrameworkElement)?.DataContext is not RowCell cell || !ReferenceEquals(cell, down)) return;
            if (!CellRecords(cell)) return;
            e.Handled = true;
            Guid device = cell.Column.Device?.InstanceGuid ?? Guid.Empty;
            var tag = TagAt(e.OriginalSource as DependencyObject, sender as DependencyObject);
            // Recording makes the row the picked one. From a cell the row
            // stays as it is, closed or open, so a run of clicks down a
            // column never moves the rows under the pointer.
            _keepPickedRowClosed = true;
            try { ListCellRecordRequested?.Invoke(this, new ListCellRecordArgs(cell.Row, tag, device)); }
            finally { _keepPickedRowClosed = false; }
        }

        /// <summary>Whether a click on a cell records: a cell of a device
        /// that is connected, or of the sources that name no device, in a
        /// row that can record.</summary>
        internal static bool CellRecords(RowCell cell)
            => cell != null && cell.Row != null && cell.Row.IsRecordable
               && !cell.Column.IsFold && !cell.Column.IsAway;

        /// <summary>The tag a click landed on, or null for a click beside
        /// the tags: the first element from the click up to the cell whose
        /// data is a tag.</summary>
        private static RowTag TagAt(DependencyObject source, DependencyObject cell)
        {
            for (var at = source; at != null && !ReferenceEquals(at, cell); at = ParentOf(at))
                if (at is FrameworkElement { DataContext: RowTag tag }) return tag;
            return null;
        }

        /// <summary>Whether an element is inside a cell of the list.</summary>
        private static bool IsInsideListCell(DependencyObject element, DependencyObject within)
        {
            for (var at = element; at != null && !ReferenceEquals(at, within); at = ParentOf(at))
                if (at is FrameworkElement { DataContext: RowCell }) return true;
            return false;
        }

        /// <summary>The head's cells changed width: the list is told how
        /// much room a row has for its cells, which decides whether the
        /// devices that are not connected fold and whether the cells
        /// scroll.</summary>
        private void ListHeadCells_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged && DataContext is PadViewModel vm) vm.SetListCellsWidth(e.NewSize.Width);
        }

        /// <summary>The head ends where the rows end: the table's scroll
        /// bar takes room at the rows' right, so the head leaves the same
        /// room and its columns stand over the rows' own.</summary>
        private void MappingDataGrid_SizeChanged(object sender, SizeChangedEventArgs e) => SyncListHeadInset();

        private void MappingDataGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ViewportWidthChange != 0 || e.ExtentWidthChange != 0) SyncListHeadInset();
        }

        private void SyncListHeadInset()
        {
            if (ListHead == null || MappingDataGrid == null) return;
            var scroll = FindDescendant<ScrollViewer>(MappingDataGrid);
            double inset = scroll == null || scroll.ViewportWidth <= 0 ? 0
                : Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth);
            if (Math.Abs(ListHead.Padding.Right - inset) > 0.5) ListHead.Padding = new Thickness(0, 0, inset, 0);
            if (ListCellsScroll != null && Math.Abs(ListCellsScroll.Margin.Right - (9 + inset)) > 0.5)
                ListCellsScroll.Margin = new Thickness(17, 0, 9 + inset, 2);
        }

        /// <summary>The header's More button, and the list's, opens its menu
        /// under itself. A context menu is outside the page's tree, so it is
        /// handed the page's view model for its commands.</summary>
        private void MoreMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu == null) return;
            button.ContextMenu.DataContext = DataContext;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        /// <summary>The pencil beside a macro's or a menu's name puts the
        /// caret in the name with the name selected, so typing renames it.
        /// The button's Tag is the name's box.</summary>
        private void RenameName_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TextBox box) return;
            box.Focus();
            box.SelectAll();
        }

        // ─────────────────────────────────────────────
        //  Pipeline heat chips (#175 item 10)
        // ─────────────────────────────────────────────

        /// <summary>Per-kind cycle cursor so repeat clicks on a chip step
        /// through every row owning that pipeline instead of pinning the
        /// first. Each entry remembers the row set it was walking; when
        /// the owning set's identity changes (rows edited, remapped, or
        /// rebuilt) the cursor restarts at the first owner instead of
        /// landing mid-list. Session-only UI state.</summary>
        private readonly Dictionary<string, (List<MappingItem> Rows, int Cursor)> _pipelineChipCycle = new();

        /// <summary>Identity check for the cycle cursor: same rows, same
        /// order, by reference.</summary>
        private static bool SameChipRowSet(List<MappingItem> a, List<MappingItem> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }

        /// <summary>Chip click: scroll the mapping grid to the pipeline's
        /// owning row. Ownership uses the same PadViewModel predicates
        /// that light the chips, so the click target always matches the
        /// visual. SHIFT has no single owning row; it cycles the layer
        /// tab strip the way ShiftLayerTab_Click does (authoring
        /// selection only, nothing persisted).</summary>
        private void PipelineChip_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            if (sender is not FrameworkElement fe || fe.Tag is not string kind) return;

            if (kind == "Shift")
            {
                if (vm.LayerTabs.Count < 2) return;
                int cur = 0;
                for (int i = 0; i < vm.LayerTabs.Count; i++)
                {
                    if (string.Equals(vm.LayerTabs[i].LayerMask, vm.ActiveLayerMask, StringComparison.Ordinal))
                    { cur = i; break; }
                }
                vm.ActiveLayerMask = vm.LayerTabs[(cur + 1) % vm.LayerTabs.Count].LayerMask;
                return;
            }

            var rows = new List<MappingItem>();
            foreach (var m in vm.Mappings)
            {
                bool owns = kind switch
                {
                    "Curve" => vm.IsCurvePipelineRow(m),
                    "Gyro" => PadViewModel.IsGyroPipelineRow(m),
                    "Invert" => PadViewModel.IsInvertPipelineRow(m),
                    "DeadZone" => PadViewModel.IsDeadZonePipelineRow(m),
                    _ => false,
                };
                if (owns) rows.Add(m);
            }
            if (rows.Count == 0) return;

            int next = _pipelineChipCycle.TryGetValue(kind, out var prev)
                && SameChipRowSet(prev.Rows, rows)
                ? (prev.Cursor + 1) % rows.Count : 0;
            _pipelineChipCycle[kind] = (rows, next);
            var row = rows[next];

            // Open the row's group, select the row, lay the list out, and
            // bring the row into view. The group opens here since a row that
            // is selected already raises no SelectionChanged. The chip row
            // (ListChipsRow) shows with the list view only, so the list is
            // on screen when a chip is clicked.
            OpenGroupOf(vm, row);
            MappingDataGrid.SelectedItem = row;
            MappingDataGrid.UpdateLayout();
            MappingDataGrid.ScrollIntoView(row);
        }

        // ─────────────────────────────────────────────
        //  Sections and their parts (#574)
        // ─────────────────────────────────────────────

        /// <summary>A part button of Buttons or of Macros and Menus. Its
        /// Tag is the tab's number.</summary>
        private void TabBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && TryGetTagIndex(rb, out int idx) && DataContext is PadViewModel vm)
                GoToTab(vm, idx, keepScroll: true);
        }

        /// <summary>A section button of the header. Its Tag is the section's
        /// number.</summary>
        private void SectionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && TryGetTagIndex(rb, out int section))
                GoToSection(section);
        }

        /// <summary>True while this page sets the strips' checks itself, so
        /// the two Checked handlers below leave those alone.</summary>
        private bool _syncingStrip;

        /// <summary>A section button checked by something other than a click.
        /// UI Automation's Select, which a screen reader's activate gesture
        /// and a UI script both use on a radio button, sets the check and
        /// raises no Click, so a section selected that way showed its
        /// underline over another section's content. A click raises this
        /// first and Click after it, and going to the section twice changes
        /// nothing the second time.</summary>
        private void SectionBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncingStrip) return;
            if (sender is RadioButton rb && TryGetTagIndex(rb, out int section))
                GoToSection(section);
        }

        /// <summary>The same for a part button of Buttons or of Macros and
        /// Menus.</summary>
        private void TabBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncingStrip) return;
            if (sender is RadioButton rb && TryGetTagIndex(rb, out int idx) && DataContext is PadViewModel vm)
                GoToTab(vm, idx, keepScroll: true);
        }

        /// <summary>Opens a section as its header button does, for Search
        /// (#574).</summary>
        internal void OpenSection(int section) => GoToSection(section);

        /// <summary>Jumps to a tab for Search (#574): its section opens on it,
        /// and a group of a stacked section is brought to the top.</summary>
        internal void OpenTab(int tab)
        {
            if (DataContext is PadViewModel vm)
                GoToTab(vm, tab, keepScroll: false);
        }

        /// <summary>The device filter opened. A popup stands outside its
        /// owner's Tab order, so a keyboard that opened it could reach no
        /// box in it. A keyboard is taken to the first box, and Tab stays
        /// among the boxes. A pointer that opened it keeps the focus where
        /// it was.</summary>
        private void DeviceFilterPopup_Opened(object sender, EventArgs e)
        {
            if (sender is not System.Windows.Controls.Primitives.Popup { Child: FrameworkElement body }) return;
            if (System.Windows.Input.InputManager.Current.MostRecentInputDevice is not KeyboardDevice) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                new Action(() => body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))));
        }

        /// <summary>Escape closes the device filter and gives the focus back
        /// to the button that opened it.</summary>
        private void DeviceFilterPopup_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            MappingDeviceFilterToggle.IsChecked = false;
            MappingDeviceFilterToggle.Focus();
            e.Handled = true;
        }

        /// <summary>The lines this page composes from the string table and
        /// writes into a text itself (the peripheral haptics route) are
        /// composed again: the language changed, and nothing else that
        /// rewrites them has.</summary>
        private void RewordComposedLines() => SyncTabVisibility();

        /// <summary>A section's name as its header button says it, for
        /// Search's where line. The button's content is an icon beside a
        /// text, and its accessible name is that text's own words.</summary>
        internal string SectionName(int section)
            => ButtonOfSection(section) is { } button
                ? System.Windows.Automation.AutomationProperties.GetName(button) ?? string.Empty
                : string.Empty;

        /// <summary>Whether a section's header button shows for this
        /// controller: the section has something to show.</summary>
        internal bool IsSectionShown(int section)
            => ButtonOfSection(section) is { Visibility: Visibility.Visible };

        /// <summary>Opens a section where it was left: on the part it last
        /// showed, and at the place its column was scrolled to. A part or
        /// group that has since gone gives way to the section's first one
        /// that shows.</summary>
        private void GoToSection(int section)
        {
            if (DataContext is not PadViewModel vm) return;
            int tab = vm.LastTabOfSection(section);
            if (PadViewModel.SectionOfTab(tab) != section || !IsTabAvailable(tab))
                tab = FirstAvailableTab(section);
            if (tab >= 0)
                GoToTab(vm, tab, keepScroll: true);
        }

        /// <summary>True while a tab is being selected from this page, so
        /// the change handler leaves a stacked section's column where the
        /// user scrolled it. A tab selected from anywhere else is a jump to
        /// that group, and its heading is brought to the top.</summary>
        private bool _keepScroll;

        private void GoToTab(PadViewModel vm, int tab, bool keepScroll)
        {
            bool was = _keepScroll;
            _keepScroll = keepScroll;
            bool same = vm.SelectedConfigTab == tab;
            try { vm.SelectedConfigTab = tab; }
            finally { _keepScroll = was; }
            // A jump to the tab already selected changes no value, so the
            // change handler that brings a group's heading to the top never
            // runs. The jump still goes there.
            if (same && !keepScroll) ScrollGroupToTop(tab);
            // A click on the part or section already selected changes no
            // value, and WPF has still moved the check to what was clicked
            // or left it there. Either way the strip is put right.
            SyncSectionSelection();
        }

        /// <summary>Checks the header button of the section that holds the
        /// selected tab, and in Buttons and in Macros and Menus the button of
        /// the part that shows. The buttons are named, never searched for in
        /// the visual tree: a part switch is in the tree only while its
        /// section shows, and its checks must be right when it comes back.</summary>
        private void SyncSectionSelection()
        {
            if (DataContext is not PadViewModel vm || SectionButtons == null) return;
            bool was = _syncingStrip;
            _syncingStrip = true;
            try
            {
                int section = vm.SelectedSection;
                for (int s = 0; s < PadViewModel.SectionCount; s++)
                {
                    var button = ButtonOfSection(s);
                    if (button != null) button.IsChecked = s == section;
                }
                bool list = vm.IsButtonsListView;
                TabController.IsChecked = !list;
                TabMappings.IsChecked = list;
                int macrosPart = vm.MacrosPartIndex;
                TabMacros.IsChecked = macrosPart == 0;
                TabMenus.IsChecked = macrosPart == 1;
            }
            finally { _syncingStrip = was; }
        }

        /// <summary>Brings a group's heading to the top of its section's
        /// column. Waits for layout first: the header-less TabControl
        /// template only realizes the selected section's content, so a
        /// section that has just been selected has no positions yet.</summary>
        private void ScrollGroupToTop(int tab)
        {
            var group = GroupOfTab(tab);
            var scroll = ScrollOfSection(PadViewModel.SectionOfTab(tab));
            if (group == null || scroll == null) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (!group.IsVisible || scroll.Content is not Visual column || !group.IsDescendantOf(column))
                    return;
                double top = group.TransformToAncestor(column).Transform(new Point(0, 0)).Y;
                scroll.ScrollToVerticalOffset(Math.Max(0, top));
            });
        }

        /// <summary>The config TabControl uses a header-less template, so WPF's
        /// built-in Ctrl+Tab handling in <c>TabControl.OnKeyDown</c> throws
        /// "Value cannot be null (container)" out of <c>IndexFromContainer</c>
        /// (discussion #140). Catch Ctrl+Tab here in the tunneling PreviewKeyDown,
        /// before that bubbling handler runs, swallow it, and cycle the
        /// sections ourselves instead. The handler is on the outer control,
        /// and a tunneling event reaches it before the part switch's own
        /// TabControl inside a section.</summary>
        private void ConfigTabControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Tab || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
                return;
            e.Handled = true;
            try { CycleSection((Keyboard.Modifiers & ModifierKeys.Shift) != 0); }
            catch { /* tab navigation must never crash the app */ }
        }

        /// <summary>Move to the next (or previous) section the header shows
        /// for this controller type and device, wrapping. Each opens where
        /// it was left, as a click on its button does. The key was pressed
        /// inside the old section, whose content leaves the page, so the
        /// focus goes to the new section's first control once it is laid
        /// out. Left there, it fell to the window, and the next Ctrl+Tab
        /// never reached this page.</summary>
        internal void CycleSection(bool backward)
        {
            StepSection(backward);
            TakeSectionFocus();
        }

        /// <summary>Puts the focus on the shown section's first control once
        /// it is laid out, unless it is in the section already: after
        /// Ctrl+Tab, after a key on a control in one section opened another,
        /// and after Search or the Overlays page opened a section. A window
        /// that is not active is left alone.</summary>
        internal void TakeSectionFocus()
            => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (WindowIsActive() && SectionTabs.SelectedContent is UIElement content && content.IsVisible && !content.IsKeyboardFocusWithin)
                    content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));

        /// <summary>Whether the keyboard focus is on a control of a section.
        /// Only the keyboard's own focus counts, which lives in the active
        /// window: an assistant's show opens sections in a window it must
        /// never activate, and a focus moved there would.</summary>
        private bool FocusIsInSection() => SectionTabs.IsKeyboardFocusWithin;

        private void StepSection(bool backward)
        {
            if (DataContext is not PadViewModel vm) return;
            var sections = new List<int>();
            for (int s = 0; s < PadViewModel.SectionCount; s++)
                if (FirstAvailableTab(s) >= 0)
                    sections.Add(s);
            if (sections.Count == 0) return;
            int cur = sections.IndexOf(vm.SelectedSection);
            int next = cur < 0
                ? 0
                : (((cur + (backward ? -1 : 1)) % sections.Count) + sections.Count) % sections.Count;
            GoToSection(sections[next]);
        }

        /// <summary>Whether the last input came from the keyboard, as a key a
        /// screen reader passes on does. A page opened that way takes the
        /// focus (<see cref="TakeFocus"/>), and one opened with the mouse
        /// is left as it was.</summary>
        internal static bool KeyboardWasLast()
            => KeyboardWasLastForTest?.Invoke()
               ?? System.Windows.Input.InputManager.Current.MostRecentInputDevice is KeyboardDevice;

        /// <summary>Stands in for the last input device in tests, which
        /// press no real key. Null outside tests.</summary>
        internal static Func<bool> KeyboardWasLastForTest;

        /// <summary>Whether the page's window is the active one. The key a user
        /// presses always comes to an active window. An assistant's press can
        /// open the page while another program is in front, and a focus moved
        /// then would activate PadForge's window, which an assistant must never
        /// do.</summary>
        private bool WindowIsActive() => WindowIsActiveForTest?.Invoke() ?? Window.GetWindow(this)?.IsActive == true;

        /// <summary>Stands in for whether this page's window is the active one
        /// in tests, whose windows never are. Null outside tests.</summary>
        internal static Func<bool> WindowIsActiveForTest;

        /// <summary>Puts the focus on the page's first control once the page
        /// shows, unless it is in the page already. Home's first-run tiles,
        /// Add a Controller, a Home card, the Profiles page's controller
        /// picture and Search's controller result open this page, and each
        /// left the focus on a control that the page change hid, so the
        /// focus fell to the window and the next Tab started over at the
        /// sidebar. A window that is not active is left alone.</summary>
        internal void TakeFocus()
            => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (WindowIsActive() && IsVisible && !IsKeyboardFocusWithin)
                    MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));

        /// <summary>The header's power button: turn the slot on or off.</summary>
        private void SlotPower_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            // Invert GROUND TRUTH, not the summary, as the Home card's flame
            // does: the summary can be a refresh behind a controller
            // shortcut that flipped the slot while the window was inactive.
            SlotEnabledToggled?.Invoke(this,
                (vm.PadIndex, !PadForge.Common.Input.SettingsManager.SlotEnabled[vm.PadIndex]));
        }

        /// <summary>The header's Add Device button.</summary>
        private void AddDevice_Click(object sender, RoutedEventArgs e)
            => AddDeviceRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Delete, in the header's More menu.</summary>
        private void DeleteController_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is PadViewModel vm)
                DeleteRequested?.Invoke(this, vm.PadIndex);
        }

        /// <summary>What the X on a device's pill asks before it takes the
        /// device off the controller (#611): the device, the controller, and
        /// what goes with them.</summary>
        internal readonly record struct UnassignQuestion(string Title, string Message, string Action, string Detail);

        /// <summary>The question for a device and a controller. The device's
        /// sources leave this controller's mappings, which is said every time.
        /// When the device drives no other controller, unassigning it turns
        /// off its Hide from Games and its Consume Mapped Inputs
        /// (DeviceService.UnassignFromSlot), so the detail says so while
        /// either is on.</summary>
        internal static UnassignQuestion UnassignQuestionFor(string device, string controller, bool lastController, bool hidingOn)
            => new(Strings.Instance.Pad_UnassignConfirmTitle,
                string.Format(Strings.Instance.Pad_UnassignConfirm_Format, device, controller),
                Strings.Instance.Common_Unassign,
                lastController && hidingOn ? Strings.Instance.Pad_UnassignConfirmLast : null);

        /// <summary>The confirm the X shows. An X on a small pill is easy to
        /// click or tap by mistake, so it always asks (owner, 2026-11-29). A
        /// test sets it.</summary>
        internal static Func<Window, UnassignQuestion, bool> ConfirmUnassign = (owner, q) =>
            ConfirmDialog.Show(owner, q.Title, q.Message, q.Action, q.Detail);

        /// <summary>The X on a device's pill under Driven by (#611).</summary>
        private void UnassignDevice_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            if ((sender as FrameworkElement)?.DataContext is not PadViewModel.MappedDeviceInfo device
                || device.InstanceGuid == Guid.Empty) return;
            AskToUnassign(vm, device, Window.GetWindow(this));
        }

        /// <summary>Asks, then raises <see cref="UnassignDeviceRequested"/>
        /// when the answer is yes. The device drives no other controller when
        /// this one is the only slot it is assigned to.</summary>
        internal bool AskToUnassign(PadViewModel vm, PadViewModel.MappedDeviceInfo device, Window owner)
        {
            var slots = SettingsManager.GetAssignedSlots(device.InstanceGuid);
            bool last = slots.All(s => s == vm.PadIndex);
            var ud = SettingsManager.FindDeviceByInstanceGuid(device.InstanceGuid);
            bool hidingOn = ud != null && (ud.HidHideEnabled || ud.ConsumeInputEnabled);
            string controller = vm.OutputTypeDisplayName + " #" + vm.TypeInstanceLabel;
            if (!ConfirmUnassign(owner, UnassignQuestionFor(device.Name, controller, last, hidingOn))) return false;
            UnassignDeviceRequested?.Invoke(this, (vm.PadIndex, device.InstanceGuid));
            return true;
        }

        private static bool TryGetTagIndex(FrameworkElement el, out int index)
        {
            if (el.Tag is int i) { index = i; return true; }
            if (el.Tag is string s && int.TryParse(s, out i)) { index = i; return true; }
            index = -1;
            return false;
        }

        // ─────────────────────────────────────────────
        //  Sound macro action handlers (issue #83)
        // ─────────────────────────────────────────────

        /// <summary>Audio group hub row: jump to the macro editor with the
        /// clicked sound macro selected.</summary>
        private void SoundMacroRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is PadForge.ViewModels.MacroItem macro)
                _currentPadVm?.OpenSoundMacro(macro);
        }

        /// <summary>Re-enumerate render endpoints right before the mirror
        /// source dropdown opens, so hot-plugged devices show up.</summary>
        private void MirrorSource_DropDownOpened(object sender, EventArgs e)
            => _currentPadVm?.RefreshMirrorSources();

        /// <summary>Same hot-plug refresh for the Bass Shakers output
        /// picker (#236).</summary>
        private void RumbleAudioEndpoint_DropDownOpened(object sender, EventArgs e)
            => _currentPadVm?.RefreshRumbleAudioEndpoints();

        /// <summary>Show Touch Controller Pad's Pad box (#599): the pads'
        /// names read again as the list opens, so a pad made or renamed since
        /// the row was made is offered.</summary>
        private void TouchControllerPadName_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is ComboBox box) RereadChoices(box);
        }

        /// <summary>Reads an editable box's list again from its binding. The
        /// typed text stays: a new list without the item the text chose
        /// clears the selection, which clears the text.</summary>
        internal static void RereadChoices(ComboBox box)
        {
            string text = box.Text;
            BindingOperations.GetBindingExpression(box, ItemsControl.ItemsSourceProperty)?.UpdateTarget();
            if (box.Text != text) box.SetCurrentValue(ComboBox.TextProperty, text);
        }

        // ─────────────────────────────────────────────
        //  Centering card (#588)
        // ─────────────────────────────────────────────

        /// <summary>The selected device's row while it is a wheel with a
        /// Centering card, or null. Set by SyncTabVisibility.</summary>
        private PadForge.Engine.Data.UserDevice _centeringRow;

        /// <summary>Drives the card's live view: the mark on the chart, the
        /// angle and the torque, a game's speed, and the line that says what
        /// holds the force back. Runs only while the page is loaded, the
        /// selected device is a wheel in Vehicle mode and its group shows.
        /// Every other state stops the timer, as the Bass Shakers meters'
        /// does.</summary>
        private System.Windows.Threading.DispatcherTimer _centeringLiveTimer;

        private void SyncCenteringLiveTimer()
        {
            var vm = _currentPadVm;
            bool wanted = IsLoaded && vm != null && _centeringRow != null
                && vm.CenteringIsVehicle
                && vm.IsTabShown(PadViewModel.WheelTabIndex);
            if (!wanted)
            {
                _centeringLiveTimer?.Stop();
                // Nothing is live on a card that does not show: the mark and
                // the readouts rest, and the curve goes back to the settings'
                // own speed.
                vm?.UpdateCenteringLive(default);
                return;
            }
            if (_centeringLiveTimer == null)
            {
                _centeringLiveTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(33),
                };
                _centeringLiveTimer.Tick += (s, e) =>
                {
                    // Iconic gate: the tab flag does not flip on minimize.
                    if (PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;
                    UpdateCenteringLive();
                };
            }
            _centeringLiveTimer.Start();
            UpdateCenteringLive();
        }

        private void UpdateCenteringLive()
        {
            var vm = _currentPadVm;
            var row = _centeringRow;
            if (vm == null || row == null)
            {
                _centeringLiveTimer?.Stop();
                return;
            }
            vm.UpdateCenteringLive(row.Centering.Live(PadForge.Engine.Steering.WheelCenteringRuntime.NowMs()));
        }

        /// <summary>Opens the Release Test on the selected wheel. Apply keeps
        /// the measurement with the wheel's row, where Vehicle mode reads it
        /// on its next poll.</summary>
        private void CenteringReleaseTest_Click(object sender, RoutedEventArgs e)
        {
            var vm = _currentPadVm;
            var row = _centeringRow;
            if (vm == null || row == null) return;
            var dialog = new ReleaseTestDialog(row, vm) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            vm.CenteringMeasured = true;
            (Application.Current.MainWindow as MainWindow)?.SettingsService?.MarkDirty();
        }

        // ─────────────────────────────────────────────
        //  Bass Shakers meters (#236)
        // ─────────────────────────────────────────────

        /// <summary>Drives the four voice-activity meters and the endpoint
        /// status line while the Bass Shakers group is on the page. Runs
        /// ONLY while the page is loaded, the slot has the group AND its
        /// section, Rumble and Haptics, is selected. Every other state stops
        /// the timer so a background page costs nothing.</summary>
        private System.Windows.Threading.DispatcherTimer _bassShakerMeterTimer;

        private void SyncBassShakerMeterTimer()
        {
            bool wanted = IsLoaded && _currentPadVm != null
                && _currentPadVm.RumbleAudioTabVisible
                && _currentPadVm.IsTabShown(PadViewModel.BassShakersTabIndex);
            if (!wanted)
            {
                _bassShakerMeterTimer?.Stop();
                return;
            }
            if (_bassShakerMeterTimer == null)
            {
                _bassShakerMeterTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(100),
                };
                _bassShakerMeterTimer.Tick += (s, e) =>
                {
                    // Iconic gate: the tab flag does not flip on minimize.
                    if (PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;
                    UpdateBassShakerMeters();
                };
            }
            _bassShakerMeterTimer.Start();
            // Immediate paint so the status line never shows a 100 ms blank.
            UpdateBassShakerMeters();
        }

        private void UpdateBassShakerMeters()
        {
            var vm = _currentPadVm;
            if (vm == null)
            {
                _bassShakerMeterTimer?.Stop();
                return;
            }

            // Published game-feedback pack only. Test tones live outside the
            // packs by design (provenance rule in RumbleAudioService), so the
            // meters show what the game sends, not the Test buttons.
            long pack = PadForge.Common.Input.RumbleAudioService.ReadPack(vm.PadIndex);
            var voices = vm.RumbleAudioVoices;
            for (int i = 0; i < voices.Count && i < 4; i++)
                voices[i].MeterLevel = PadForge.Engine.Common.LfeOutputState.Voice(pack, i) / 655.35;

            if (BassShakerStatusText == null) return;
            string status = PadForge.Common.Input.RumbleAudioService.GetSlotStatus(vm.PadIndex);
            if (string.IsNullOrEmpty(status))
            {
                BassShakerStatusText.Text = Strings.Instance.Pad_RumbleAudio_Status_Inactive;
                BassShakerStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            }
            else if (status == "!missing")
            {
                // Fail-closed marker: the configured endpoint is gone. The
                // selection is preserved, nothing renders until it returns.
                BassShakerStatusText.Text = Strings.Instance.Pad_RumbleAudio_Status_Missing;
                BassShakerStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
            }
            else
            {
                BassShakerStatusText.Text = string.Format(
                    Strings.Instance.Pad_RumbleAudio_Status_Active_Format, status);
                BassShakerStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            }
        }

        /// <summary>Show Dreamcast Screen (#469): a picture from a file joins
        /// the end of the set, eight at most.</summary>
        private void AddDreamcastFrame_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = PadForge.Resources.Strings.Strings.Instance.DreamcastScreen_PictureFilter,
                Multiselect = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            bool failed = false;
            foreach (var file in dialog.FileNames)
            {
                if (!action.CanAddDreamcastFrame) break;
                byte[] image = null;
                try { image = PadForge.Services.DreamcastScreenService.ImportPicture(file); }
                catch { image = null; }
                if (image == null) failed = true;
                else action.AddDreamcastFrame(image);
            }
            if (failed && Window.GetWindow(this)?.DataContext is PadForge.ViewModels.MainViewModel main)
                main.SetStatus(PadForge.Resources.Strings.Strings.Instance.DreamcastScreen_ImportFailed, persist: true);
        }

        /// <summary>Removes the clicked picture from its action's set.</summary>
        private void RemoveDreamcastFrame_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not DependencyObject element) return;
            DependencyObject parent = element;
            while (parent != null && parent is not ItemsControl)
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            if (parent is not ItemsControl items || items.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var container = ItemsControl.ContainerFromElement(items, element);
            int index = container == null ? -1 : items.ItemContainerGenerator.IndexFromContainer(container);
            action.RemoveDreamcastFrame(index);
        }

        /// <summary>Adds pictures to a Show Keyboard Screen action (#519),
        /// each fitted to the action's kind of screen, the Show Dreamcast
        /// Screen picker's shape.</summary>
        private void AddKeyboardScreenFrame_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = PadForge.Resources.Strings.Strings.Instance.KeyboardScreen_PictureFilter,
                Multiselect = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            bool failed = false;
            foreach (var file in dialog.FileNames)
            {
                if (!action.CanAddScreenFrame) break;
                string frame = null;
                try { frame = PadForge.Services.KeyboardScreenService.ImportFrame(file, action.ScreenKind); }
                catch { frame = null; }
                if (frame == null) failed = true;
                else action.AddScreenFrame(frame);
            }
            if (failed && Window.GetWindow(this)?.DataContext is PadForge.ViewModels.MainViewModel main)
                main.SetStatus(PadForge.Resources.Strings.Strings.Instance.DreamcastScreen_ImportFailed, persist: true);
        }

        /// <summary>Removes the clicked picture from its Show Keyboard Screen
        /// action.</summary>
        private void RemoveKeyboardScreenFrame_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not DependencyObject element) return;
            DependencyObject parent = element;
            while (parent != null && parent is not ItemsControl)
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            if (parent is not ItemsControl items || items.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var container = ItemsControl.ContainerFromElement(items, element);
            int index = container == null ? -1 : items.ItemContainerGenerator.IndexFromContainer(container);
            action.RemoveScreenFrame(index);
        }

        /// <summary>Choose a sound for the Play Sound action card. When packages
        /// are added, the sounds inside them are offered directly. A filesystem
        /// browse is only needed for a package or loose file that hasn't been
        /// added yet (issue #83). The button's DataContext is the MacroAction.</summary>
        private void BrowseSoundFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;

            var packages = PadForge.Common.SoundPackageManager.Packages;
            if (packages.Count > 0)
            {
                // Each sound with its package beside it, and a Play button
                // that sounds it on this controller at the action's volume.
                var items = new System.Collections.Generic.List<PickSoundDialog.Item>();
                foreach (var p in packages)
                    foreach (var entry in PadForge.Common.SoundPackageManager.ListSounds(p.Name))
                        items.Add(new PickSoundDialog.Item(
                            System.IO.Path.GetFileName(entry), p.Name,
                            PadForge.Common.SoundPackageManager.MakeRef(p.Name, entry)));

                if (items.Count > 0)
                {
                    var picker = new PickSoundDialog(items, allowBrowse: true,
                        previewSlot: _currentPadVm?.PadIndex ?? 0, previewVolume: action.SoundVolume,
                        preselectValue: action.SoundFilePath)
                    { Owner = Window.GetWindow(this) };
                    if (picker.ShowDialog() != true) return;
                    if (!picker.BrowseRequested)
                    {
                        if (!string.IsNullOrEmpty(picker.SelectedSound))
                            action.SoundFilePath = picker.SelectedSound;
                        return;
                    }
                    // "Browse files…" — fall through to the filesystem dialog.
                }
            }

            BrowseSoundFileFromDisk(action);
        }

        /// <summary>Filesystem browse for a loose sound file or a <c>.pfsounds</c>
        /// package. Picking a package registers it and offers its sounds; the
        /// action then stores <c>pfsound://Package/entry</c> so a shared profile
        /// resolves on any machine that carries the package file.</summary>
        private void BrowseSoundFileFromDisk(PadForge.ViewModels.MacroAction action)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Macro_Sound_File_Label,
                Filter = PadForge.Resources.Strings.Strings.Instance.FileDialog_SoundFileFilter,
                CheckFileExists = true,
            };
            try
            {
                if (!string.IsNullOrEmpty(action.SoundFilePath)
                    && !PadForge.Common.SoundPackageManager.IsPackageRef(action.SoundFilePath))
                    dlg.InitialDirectory = System.IO.Path.GetDirectoryName(action.SoundFilePath);
            }
            catch { }
            if (dlg.ShowDialog() != true) return;

            if (dlg.FileName.EndsWith(PadForge.Common.SoundPackageManager.FileExtension,
                    StringComparison.OrdinalIgnoreCase))
            {
                string pkg = PadForge.Common.SoundPackageManager.Register(dlg.FileName);
                if (pkg == null) return;
                var sounds = PadForge.Common.SoundPackageManager.ListSounds(pkg);
                if (sounds.Count == 0) return;
                string picked = sounds.Count == 1
                    ? PadForge.Common.SoundPackageManager.MakeRef(pkg, sounds[0])
                    : PromptPickFromList(pkg, sounds, action);
                if (picked != null)
                    action.SoundFilePath = picked;
                return;
            }

            action.SoundFilePath = dlg.FileName;
        }

        /// <summary>The sounds inside one package, in the Pick a Sound
        /// window. Returns the chosen sound's reference into the package, or
        /// null.</summary>
        private string PromptPickFromList(string package, System.Collections.Generic.IReadOnlyList<string> items,
            PadForge.ViewModels.MacroAction action)
        {
            var dlg = new PickSoundDialog(package, items, _currentPadVm?.PadIndex ?? 0, action.SoundVolume)
            { Owner = Window.GetWindow(this) };
            return dlg.ShowDialog() == true ? dlg.SelectedSound : null;
        }

        /// <summary>Pick the program/file the Run Program action launches. The
        /// button's DataContext is the MacroAction. Any file is allowed; the user
        /// owns the choice of what to run.</summary>
        private void RunProgramBrowseFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.MacroAction_RunProgram_Path,
                Filter = PadForge.Resources.Strings.Strings.Instance.FileDialog_ProgramFilter,
                CheckFileExists = true,
            };
            try
            {
                if (!string.IsNullOrEmpty(action.ProgramPath))
                    dlg.InitialDirectory = System.IO.Path.GetDirectoryName(action.ProgramPath);
            }
            catch { }
            if (dlg.ShowDialog() != true) return;
            action.ProgramPath = dlg.FileName;
        }

        /// <summary>Pick the working folder the Run Program action starts in.</summary>
        private void RunProgramBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.MacroAction_RunProgram_WorkingDir,
            };
            try
            {
                if (!string.IsNullOrEmpty(action.ProgramWorkingDir))
                    dlg.InitialDirectory = action.ProgramWorkingDir;
                else if (!string.IsNullOrEmpty(action.ProgramPath))
                    dlg.InitialDirectory = System.IO.Path.GetDirectoryName(action.ProgramPath);
            }
            catch { }
            if (dlg.ShowDialog() != true) return;
            action.ProgramWorkingDir = dlg.FolderName;
        }

        // ─────────────────────────────────────────────
        //  Sound Packages card
        // ─────────────────────────────────────────────

        private void OnSoundPackageRegistryChanged(object sender, EventArgs e)
        {
            // The registry can change from non-UI code paths (profile import).
            Dispatcher.BeginInvoke(new Action(RefreshSoundPackages));
        }

        private void RefreshSoundPackages()
        {
            var packages = PadForge.Common.SoundPackageManager.Packages;
            SoundPackagesList.ItemsSource = packages;
            SoundPackagesEmptyText.Visibility = packages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PackageAdd_Click(object sender, RoutedEventArgs e)
        {
            string ext = PadForge.Common.SoundPackageManager.FileExtension;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Audio_Packages_Add,
                Filter = string.Format(PadForge.Resources.Strings.Strings.Instance.FileDialog_SoundPackageFilter_Format, ext) + "|" + PadForge.Resources.Strings.Strings.Instance.FileDialog_AllFilesFilter,
                Multiselect = true,
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() != true) return;
            foreach (string file in dlg.FileNames)
                PadForge.Common.SoundPackageManager.Register(file);
        }

        private void PackageCreate_Click(object sender, RoutedEventArgs e)
        {
            var pick = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Audio_Packages_PickSounds,
                Filter = PadForge.Resources.Strings.Strings.Instance.FileDialog_AudioFilter,
                Multiselect = true,
                CheckFileExists = true,
            };
            if (pick.ShowDialog() != true || pick.FileNames.Length == 0) return;

            string ext = PadForge.Common.SoundPackageManager.FileExtension;
            var save = new Microsoft.Win32.SaveFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Audio_Packages_Create,
                FileName = string.Format(System.Globalization.CultureInfo.CurrentCulture, PadForge.Resources.Strings.Strings.Instance.Pad_Audio_Packages_DefaultFileName_Format, ext),
                Filter = string.Format(PadForge.Resources.Strings.Strings.Instance.FileDialog_SoundPackageFilter_Format, ext),
            };
            if (save.ShowDialog() != true) return;

            string displayName = System.IO.Path.GetFileNameWithoutExtension(save.FileName);
            if (PadForge.Common.SoundPackageManager.ExportPackage(save.FileName, displayName, pick.FileNames))
                PadForge.Common.SoundPackageManager.Register(save.FileName);
        }

        private void PackageRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SoundPackagesList.SelectedItem is PadForge.Common.SoundPackageManager.PackageRef pkg)
                PadForge.Common.SoundPackageManager.Unregister(pkg.Name);
        }

        // ─────────────────────────────────────────────
        //  Icon Packages card (#390, the Sound Packages shape)
        // ─────────────────────────────────────────────

        private void OnIconPackageRegistryChanged(object sender, EventArgs e)
        {
            // The registry can change from non-UI code paths (profile import).
            Dispatcher.BeginInvoke(new Action(RefreshIconPackages));
        }

        private void RefreshIconPackages()
        {
            var packages = PadForge.Common.IconPackageManager.Packages;
            IconPackagesList.ItemsSource = packages;
            IconPackagesEmptyText.Visibility = packages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void IconPackageAdd_Click(object sender, RoutedEventArgs e)
        {
            string ext = PadForge.Common.IconPackageManager.FileExtension;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Menus_IconPackages_Add,
                Filter = string.Format(PadForge.Resources.Strings.Strings.Instance.FileDialog_IconPackageFilter_Format, ext) + "|" + PadForge.Resources.Strings.Strings.Instance.FileDialog_AllFilesFilter,
                Multiselect = true,
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() != true) return;
            foreach (string file in dlg.FileNames)
                PadForge.Common.IconPackageManager.Register(file);
        }

        private void IconPackageCreate_Click(object sender, RoutedEventArgs e)
        {
            var pick = new Microsoft.Win32.OpenFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Menus_IconPackages_PickImages,
                // The same file types as a keyboard screen's picture.
                Filter = PadForge.Resources.Strings.Strings.Instance.KeyboardScreen_PictureFilter,
                Multiselect = true,
                CheckFileExists = true,
            };
            if (pick.ShowDialog() != true || pick.FileNames.Length == 0) return;

            string ext = PadForge.Common.IconPackageManager.FileExtension;
            var save = new Microsoft.Win32.SaveFileDialog
            {
                Title = PadForge.Resources.Strings.Strings.Instance.Pad_Menus_IconPackages_Create,
                FileName = string.Format(System.Globalization.CultureInfo.CurrentCulture, PadForge.Resources.Strings.Strings.Instance.Pad_Menus_IconPackages_DefaultFileName_Format, ext),
                Filter = string.Format(PadForge.Resources.Strings.Strings.Instance.FileDialog_IconPackageFilter_Format, ext),
            };
            if (save.ShowDialog() != true) return;

            string displayName = System.IO.Path.GetFileNameWithoutExtension(save.FileName);
            if (PadForge.Common.IconPackageManager.ExportPackage(save.FileName, displayName, pick.FileNames))
                PadForge.Common.IconPackageManager.Register(save.FileName);
        }

        private void IconPackageRemove_Click(object sender, RoutedEventArgs e)
        {
            if (IconPackagesList.SelectedItem is PadForge.Common.IconPackageManager.PackageRef pkg)
                PadForge.Common.IconPackageManager.Unregister(pkg.Name);
        }

        /// <summary>Choose a menu cell's icon in the shared picker (#390,
        /// #471): an emoji, a registered package's entry drawn as a picture,
        /// or a browsed image file or package. No Icon clears. The button's
        /// DataContext is the MenuCellItem.</summary>
        private void MenuCellChooseIcon_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MenuCellItem cell)
                return;
            IconPickerHost.Open(sender as UIElement, cell.IconName,
                PadForge.Resources.Strings.Strings.Instance.Menu_Icon_None,
                reference => cell.SetIcon(reference));
        }

        /// <summary>Preview the action's sound through the pad's configured
        /// output device, at the action's volume (no loop).</summary>
        private void PreviewSoundFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PadForge.ViewModels.MacroAction action)
                return;
            int slot = _currentPadVm?.PadIndex ?? 0;
            PadForge.Common.Input.SoundMacroService.Play(slot, null, action.SoundFilePath, action.SoundVolume, loop: false);
        }

        // ─────────────────────────────────────────────
        //  Shift mode UI handlers (Issue #61 Phase 6)
        //
        //  + Shift Layer button opens the modal dialog, on Save splices
        //  the new activator into SettingsManager.SlotMappingSets[N].
        //  ShiftActivators and rebuilds the layer chips. A layer chip's
        //  click sets PadViewModel.ActiveLayerMask, which raises
        //  LayerActivated. InputService.OnLayerActivated reloads
        //  MappingItems from the selected layer's MappingRows.
        // ─────────────────────────────────────────────

        private void AddShiftLayer_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null) return;

            // Pull the cross-device InputChoice list off the first
            // MappingItem on the slot — InputService.PopulateAvailableInputs
            // populates them identically across rows. Filter to button-class
            // inputs only (v1 activator kind is Button; v2 axis kind comes
            // through a different picker).
            var available = new List<PadForge.ViewModels.InputChoice>();
            var first = _currentPadVm.Mappings.FirstOrDefault();
            if (first?.AvailableInputs != null)
            {
                foreach (var c in first.AvailableInputs)
                {
                    if (c == null) continue;
                    // Pass every choice — the dialog filters internally per
                    // Kind selection (buttons + POVs for Button/Chord;
                    // axes + sliders for Axis).
                    available.Add(c);
                }
            }

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            var existing = slotMs?.ShiftActivators
                ?? new System.Collections.Generic.List<Engine.Data.ShiftActivator>();

            var dlg = new ShiftActivatorDialog(available, existing: null, otherActivators: existing,
                recorder: Recorder, padIndex: _currentPadVm.PadIndex, flyoutEnabled: LayerFlyoutIsOn())
            {
                Owner = Window.GetWindow(this),
            };
            if (dlg.ShowDialog() != true || dlg.Result == null) return;

            // Splice the new activator into the slot's MappingSet, rebuild
            // the layer chips, switch to the new layer, mark settings dirty.
            slotMs = GetOrCreateSlotMappingSet(_currentPadVm.PadIndex);
            AddLayer(slotMs, _currentPadVm.PadIndex, dlg.Result, AllPadViewModels());
            _currentPadVm.RebuildLayerTabs(slotMs.ShiftActivators);
            _currentPadVm.ActiveLayerMask = dlg.Result.LayerMask;
            _currentPadVm.ConfigItemDirtyCallback?.Invoke();
        }

        /// <summary>The data half of Add Layer: the new activator joins the
        /// slot's set. A name no layer on the slot has can still hold what a
        /// layer gone before left under it: mapping rows in the set, and gyro
        /// activations and key colors on the slot's devices, saved by a build
        /// whose delete or rename did not take them along. The new layer
        /// would take them over, so they are dropped first. Internal static
        /// so it is testable without the dialog.</summary>
        internal static void AddLayer(
            PadForge.Engine.Data.MappingSet slotMs,
            int slotIndex,
            PadForge.Engine.Data.ShiftActivator added,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            if (!SlotDeclaresLayer(slotMs, added.LayerMask))
            {
                DropLayerRows(slotMs, added.LayerMask);
                DropLayerSettings(slotMs, slotIndex, added.LayerMask, padVms);
            }
            // Build a new list and swap the reference, never Add in place.
            // The poll thread enumerates slotMs.ShiftActivators every frame
            // without our lock (ApplyMappingSetToGamepad and
            // ResolveActiveLayerMask), so an in-place Add could throw
            // "collection was modified" inside its foreach and lose the whole
            // mapping pass for that frame. This is the discipline
            // ApplyShiftLayerSnapshot already documents and follows; the Add
            // and Remove paths here were the two that bypassed it.
            slotMs.ShiftActivators = new System.Collections.Generic.List<Engine.Data.ShiftActivator>(
                slotMs.ShiftActivators ?? (System.Collections.Generic.IEnumerable<Engine.Data.ShiftActivator>)
                    System.Array.Empty<Engine.Data.ShiftActivator>())
                { added };
        }

        /// <summary>Whether the Shift Layer Flyout is on under Extras,
        /// Overlays. The Shift Layer window shows its Flyout row only then
        /// (#581): with the flyout off, a layer's choice would set
        /// nothing a user can see. Off when the main window is not
        /// reachable (design time, a detached host).</summary>
        private static bool LayerFlyoutIsOn()
            => Application.Current?.MainWindow?.DataContext is MainViewModel mainVm
               && mainVm.Dashboard != null
               && mainVm.Dashboard.EnableShiftLayerFlyout;

        private void ShiftLayerTab_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null) return;
            if (sender is not RadioButton rb) return;
            string mask = rb.Tag as string;
            if (string.IsNullOrEmpty(mask)) return;
            _currentPadVm.ActiveLayerMask = mask;
        }

        // ─────────────────────────────────────────────
        //  Shift-layer context-menu handlers (v1.7)
        //
        //  Each handler reads the target layer's LayerMask from the
        //  MenuItem.Tag, then operates against the live MappingSet for
        //  the current slot. Mutations call padVm.ConfigItemDirtyCallback
        //  so the settings file persists the change on the next autosave.
        // ─────────────────────────────────────────────

        /// <summary>Static cross-layer clipboard for Copy / Paste of layer
        /// rows. Static so a user can copy from one slot's layer and paste
        /// into another. Cleared on app exit; not persisted to disk.</summary>
        private static System.Collections.Generic.List<Engine.Data.MappingRow> _shiftLayerClipboard;

        /// <summary>The rows a layer's Copy kept, or null when nothing was
        /// copied, which a program's Paste card reads (#600). Copy assigns a
        /// fresh list each time and nothing changes one after, so the list
        /// a card read is the list its press lands.</summary>
        internal static System.Collections.Generic.IReadOnlyList<Engine.Data.MappingRow> LayerClipboard => _shiftLayerClipboard;

        private static string TagToLayerMask(object sender)
        {
            if (sender is FrameworkElement fe && fe.Tag is string s) return s;
            return null;
        }

        /// <summary>Macro trigger dropdown (#177): arrow keys on the
        /// CLOSED combo open the dropdown instead of stepping the
        /// selection. WPF's closed-combo arrow behavior changes
        /// SelectedItem per keystroke, and with a commit-on-selection
        /// palette each stray step would append an unintended trigger
        /// entry that ANDs into the combo and blocks the macro. With
        /// this suppression, every SelectionChanged that carries an item
        /// is a deliberate pick: a mouse click selects while the
        /// dropdown is open, and Enter commits the highlighted item
        /// right after closing it (WPF selects after the close), both
        /// landing in <see cref="MacroTriggerPick_SelectionChanged"/>.</summary>
        private void MacroTriggerPick_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (sender is not System.Windows.Controls.ComboBox combo) return;
            if (combo.IsDropDownOpen) return;
            // Home / End on a closed combo commit SelectFirst / SelectLast
            // the same way closed arrows step the selection, so all four
            // open the dropdown instead (typeahead is disabled in XAML
            // via IsTextSearchEnabled for the same reason).
            if (e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.Up
                or System.Windows.Input.Key.Home or System.Windows.Input.Key.End)
            {
                combo.IsDropDownOpen = true;
                e.Handled = true;
            }
        }

        /// <summary>Appends the picked input to the macro's multi-device
        /// trigger combo, then clears the selection so the ComboBox acts
        /// as a command palette (the reset re-enters this handler with no
        /// selection, which the guard swallows). Unconvertible
        /// descriptors never reach this handler (the list is pre-filtered
        /// through MacroItem.TryBuildTriggerEntry), but the conversion is
        /// re-run defensively. Duplicate entries are dropped. Persistence
        /// rides SetTriggerInputEntries' existing TriggerInputs change
        /// notification, the same autosave path the trigger recorder
        /// uses.</summary>
        private void MacroTriggerPick_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (sender is not System.Windows.Controls.ComboBox combo) return;
            if (combo.SelectedItem is not PadForge.ViewModels.InputChoice choice) return;
            combo.SelectedIndex = -1;

            if (combo.DataContext is not PadForge.ViewModels.MacroItem macro) return;
            if (!PadForge.ViewModels.MacroItem.TryBuildTriggerEntry(choice, out var entry)) return;

            macro.StopRecordingBeforeTriggerEdit();
            var entries = new System.Collections.Generic.List<PadForge.ViewModels.MacroItem.TriggerInputEntry>(
                macro.GetTriggerInputEntries());
            foreach (var ex in entries)
                if (ex != null && ex.DeviceGuid == entry.DeviceGuid
                    && string.Equals(ex.Spec, entry.Spec, StringComparison.Ordinal))
                    return;
            entries.Add(entry);
            macro.SetTriggerInputEntries(entries);
        }

        private void ShiftLayer_Configure_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null) return;
            string mask = TagToLayerMask(sender);
            if (string.IsNullOrEmpty(mask)) return;

            // Base has no activator. Configure edits its flyout/tab appearance
            // (name + icon + color), stored on the MappingSet (#119), and
            // how long the flyout shows Base (#581).
            if (string.Equals(mask, "Base", StringComparison.Ordinal))
            {
                var baseMs = GetOrCreateSlotMappingSet(_currentPadVm.PadIndex);
                var bdlg = new ShiftActivatorDialog(
                    baseMs.BaseLayerName ?? "", baseMs.BaseColor ?? "", baseMs.BaseIcon ?? "",
                    baseMs.BaseFlyout ?? "", flyoutEnabled: LayerFlyoutIsOn())
                {
                    Owner = Window.GetWindow(this),
                };
                if (bdlg.ShowDialog() != true || bdlg.Result == null) return;
                baseMs.BaseLayerName = bdlg.Result.LayerName ?? "";
                baseMs.BaseColor = bdlg.Result.Color ?? "";
                baseMs.BaseIcon = bdlg.Result.Icon ?? "";
                baseMs.BaseFlyout = bdlg.Result.Flyout ?? "";
                _currentPadVm.RebuildLayerTabs(baseMs.ShiftActivators);
                _currentPadVm.ConfigItemDirtyCallback?.Invoke();
                return;
            }

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.ShiftActivators == null) return;
            var existing = slotMs.ShiftActivators.Find(
                a => a != null && string.Equals(a.LayerMask, mask, StringComparison.Ordinal));
            if (existing == null) return;

            var available = new System.Collections.Generic.List<PadForge.ViewModels.InputChoice>();
            var first = _currentPadVm.Mappings.FirstOrDefault();
            if (first?.AvailableInputs != null)
            {
                // Pass the FULL list, exactly like AddShiftLayer_Click.
                // The dialog segregates buttons vs axes itself, and any
                // family filtered here (Touchpad gestures, MIDI, gyro,
                // mouse, IR, balance...) becomes un-Configurable: the
                // saved activator's input can't be re-selected and Save
                // blocks on the input-required validation.
                foreach (var c in first.AvailableInputs)
                {
                    if (c == null) continue;
                    available.Add(c);
                }
            }

            // For Configure, pass the OTHER activators (all except the one
            // being edited) so the duplicate-name validation doesn't reject
            // the activator's own current name.
            var others = new System.Collections.Generic.List<Engine.Data.ShiftActivator>();
            foreach (var a in slotMs.ShiftActivators)
                if (a != null && !ReferenceEquals(a, existing)) others.Add(a);

            var dlg = new ShiftActivatorDialog(available, existing, others,
                recorder: Recorder, padIndex: _currentPadVm.PadIndex, flyoutEnabled: LayerFlyoutIsOn())
            {
                Owner = Window.GetWindow(this),
            };
            if (dlg.ShowDialog() != true) return;
            // Delete Layer in the window closes it with nothing to save.
            // The delete asks first, as the layer bar's own does.
            if (dlg.DeleteRequested)
            {
                ConfirmAndDeleteLayer(existing.LayerMask);
                return;
            }
            if (dlg.Result == null) return;

            // Apply edits in-place. LayerMask may change when the user
            // renames; if so, retag every MappingRow on the old mask to
            // the new mask so the existing authoring stays attached.
            using (PadForge.Services.InputService.EnterMenuEdit())
            {
                string oldMask = existing.LayerMask;
                string oldMode = existing.Mode;   // round five, X12 inverse
                string oldCycle = existing.CycleLayers;
                ApplyShiftActivatorEdit(_currentPadVm.PadIndex, existing, dlg.Result);

                if (!string.Equals(oldMask, existing.LayerMask, StringComparison.Ordinal))
                {
                    // A mask change renames the LOGICAL layer, and mask
                    // equality is the layer identity across slots (audit
                    // 2026-07-25 round four, R10/R19/R28). Split-config imports
                    // clone the same activator and cycle ring onto both member
                    // slots, so a current-slot-only rewrite left the twin
                    // split-brained: its ring stepped onto the dead mask while
                    // the globally-retagged macros waited on the new one. The
                    // rename therefore follows the mask EVERYWHERE: activators,
                    // cycle rings, rows, menus, gyro activations, key colors
                    // and macros on every slot. For
                    // two independently hand-authored same-named layers this
                    // co-renames both, which is visible and non-lossy; the
                    // half-global alternative silently broke imports. A
                    // slot that already has a layer of the new name keeps
                    // both of its layers as they are.
                    RenameLayer(_currentPadVm, oldMask, existing, AllPadViewModels());

                    // Drop engagement so nothing stays parked on a mask that no
                    // longer exists (R12). Scoped to the slots the rename
                    // actually touched (round five, X12): the all-slots reset
                    // wiped every OTHER pad's live engagement too, which for
                    // Toggle re-fired an edge and for Cycle lost the ring
                    // position, on a pad whose owner did nothing.
                    ClearShiftRuntimeForTouchedSlots(oldMask, existing.LayerMask);
                }

                else if (!string.Equals(oldMode, existing.Mode, StringComparison.Ordinal))
                {
                    // A MODE change with an unchanged mask strands this slot's
                    // runtime just as badly (round five, X12 inverse): Latch and
                    // Cycle park a mask string that only their own mode's tick
                    // rewrites, so Latch -> Hold left the slot stuck engaged.
                    PadForge.Common.Input.InputManager.ClearShiftRuntime(_currentPadVm.PadIndex);
                    PadForge.Services.InputService.ClearMenuRuntimeForSlot(_currentPadVm.PadIndex);
                }

                else if (!string.Equals(oldCycle, existing.CycleLayers, StringComparison.Ordinal))
                {
                    // Same mask, same mode, different ring. The live cursor
                    // indexes the OLD list, so shortening the ring leaves it
                    // pointing past the end and the next press evaluates a stop
                    // that no longer exists. ShiftCycleStepper clamps so this
                    // cannot throw, but a cursor rebased by a clamp lands the
                    // user somewhere they did not choose. Reset it instead.
                    PadForge.Common.Input.InputManager.ClearShiftRuntime(_currentPadVm.PadIndex);
                    PadForge.Services.InputService.ClearMenuRuntimeForSlot(_currentPadVm.PadIndex);
                }

                _currentPadVm.RebuildLayerTabs(slotMs.ShiftActivators);
                // Macros retag LAST (round six, R2): every pad's picker
                // choices now hold the new mask, so the SelectedValue each
                // retag pushes resolves instead of blanking the picker.
                if (!string.Equals(oldMask, existing.LayerMask, StringComparison.Ordinal))
                    RetagMacrosEverywhere(AllPadViewModels(), oldMask, existing.LayerMask);
            }
            _currentPadVm.ActiveLayerMask = existing.LayerMask;
            _currentPadVm.ConfigItemDirtyCallback?.Invoke();
        }

        internal static void ApplyShiftActivatorEdit(int slot, Engine.Data.ShiftActivator existing,
            Engine.Data.ShiftActivator replacement)
        {
            using var publication = PadForge.Services.InputService.EnterMenuEdit();
            bool otherKind = (existing.Kind ?? "Button") != (replacement.Kind ?? "Button");
            // An imported combo names the half of an axis it reads with
            // letters before the axis (ImportBuilder.ActivatorFor). The window
            // lists the axis alone, so one that stays picked keeps its half.
            string Picked(string stored, string storedDevice, string input, string device)
                => !otherKind && !string.IsNullOrEmpty(input) && string.Equals(storedDevice ?? "", device ?? "", StringComparison.OrdinalIgnoreCase)
                    && Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(stored, out _, out _) == input ? stored : input;
            string descriptor = Picked(existing.Descriptor, existing.DeviceGuid, replacement.Descriptor, replacement.DeviceGuid);
            string chordSecond = Picked(existing.ChordSecondDescriptor, existing.ChordSecondDeviceGuid,
                replacement.ChordSecondDescriptor, replacement.ChordSecondDeviceGuid);
            bool runtimeChanged = existing.LayerMask != replacement.LayerMask
                || existing.DeviceGuid != replacement.DeviceGuid
                || existing.Descriptor != descriptor
                || existing.Mode != replacement.Mode
                || existing.Kind != replacement.Kind
                || existing.InheritUnmapped != replacement.InheritUnmapped
                || existing.ChordSecondDeviceGuid != replacement.ChordSecondDeviceGuid
                || existing.ChordSecondDescriptor != chordSecond
                || existing.AxisThreshold != replacement.AxisThreshold
                || existing.AxisRest != replacement.AxisRest
                || existing.HostLayerMask != replacement.HostLayerMask
                || existing.CycleLayers != replacement.CycleLayers
                || existing.CyclePrevDeviceGuid != replacement.CyclePrevDeviceGuid
                || existing.CyclePrevDescriptor != replacement.CyclePrevDescriptor
                || existing.CycleWrap != replacement.CycleWrap
                || existing.CycleIncludeBase != replacement.CycleIncludeBase
                || existing.DelayMs != replacement.DelayMs
                || existing.AutoCancelMs != replacement.AutoCancelMs
                || existing.PostponeMapping != replacement.PostponeMapping
                || existing.FireOnRelease != replacement.FireOnRelease;
            // An imported layer can read half an axis, and can ask for one to
            // three more inputs to be held. Its window has no row for those.
            // They belong to the input they came with, so another input starts
            // without them.
            bool otherInput = otherKind
                || (existing.Descriptor ?? "") != (descriptor ?? "")
                || !string.Equals(existing.DeviceGuid ?? "", replacement.DeviceGuid ?? "", StringComparison.OrdinalIgnoreCase);
            void Apply()
            {
                if (otherInput)
                {
                    existing.AxisHalf = existing.AxisInvert = false;
                    existing.GateDescriptor = existing.Gate2Descriptor = existing.Gate3Descriptor = "";
                }
                existing.LayerName = replacement.LayerName;
                existing.LayerMask = replacement.LayerMask;
                existing.DeviceGuid = replacement.DeviceGuid;
                existing.Descriptor = descriptor;
                existing.Mode = replacement.Mode;
                existing.Kind = replacement.Kind;
                existing.InheritUnmapped = replacement.InheritUnmapped;
                existing.ChordSecondDeviceGuid = replacement.ChordSecondDeviceGuid;
                existing.ChordSecondDescriptor = chordSecond;
                existing.AxisThreshold = replacement.AxisThreshold;
                existing.AxisRest = replacement.AxisRest;
                existing.HostLayerMask = replacement.HostLayerMask;
                existing.CycleLayers = replacement.CycleLayers;
                existing.CyclePrevDeviceGuid = replacement.CyclePrevDeviceGuid;
                existing.CyclePrevDescriptor = replacement.CyclePrevDescriptor;
                existing.CycleWrap = replacement.CycleWrap;
                existing.CycleIncludeBase = replacement.CycleIncludeBase;
                existing.DelayMs = replacement.DelayMs;
                existing.AutoCancelMs = replacement.AutoCancelMs;
                existing.Color = replacement.Color;
                existing.Icon = replacement.Icon;
                // How long the flyout shows the layer (#581). Like the color
                // and the icon it changes nothing about when the layer is on,
                // so it is no reason to clear the slot's shift runtime.
                existing.Flyout = replacement.Flyout;
                existing.PostponeMapping = replacement.PostponeMapping;
                existing.FireOnRelease = replacement.FireOnRelease;
            }
            if (runtimeChanged)
            {
                PadForge.Services.InputService.EditMenuConfiguration(slot, () =>
                {
                    Apply();
                    PadForge.Common.Input.InputManager.ClearShiftRuntime(slot);
                });
            }
            else Apply();
        }

        /// <summary>Clears the shift runtime only for slots a mask rename
        /// touched, plus the edited slot (round five, X12).</summary>
        private void ClearShiftRuntimeForTouchedSlots(string oldMask, string newMask)
        {
            if (_currentPadVm != null)
            {
                PadForge.Common.Input.InputManager.ClearShiftRuntime(_currentPadVm.PadIndex);
                PadForge.Services.InputService.ClearMenuRuntimeForSlot(_currentPadVm.PadIndex);
            }
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            if (sets == null) return;
            for (int i = 0; i < sets.Length; i++)
            {
                var set = sets[i];
                if (set?.ShiftActivators == null) continue;
                if (_currentPadVm != null && i == _currentPadVm.PadIndex) continue;
                // A slot that kept its layer of the old name was not renamed.
                if (SlotDeclaresLayer(set, oldMask)) continue;
                bool touched = false;
                foreach (var a in set.ShiftActivators)
                {
                    if (a == null) continue;
                    if (string.Equals(a.LayerMask, newMask, StringComparison.Ordinal)
                        || PadForge.Common.Input.InputManager.PipeListContains(a.CycleLayers, newMask))
                    { touched = true; break; }
                }
                if (touched)
                {
                    PadForge.Common.Input.InputManager.ClearShiftRuntime(i);
                    PadForge.Services.InputService.ClearMenuRuntimeForSlot(i);
                }
            }
        }

        // ─────────────────────────────────────────────
        //  Inline rename popup
        //
        //  Rename is a name-only change — pop a tiny anchored input next to
        //  the clicked tab rather than reopening the full Configure dialog.
        //  Save commits LayerName (and retags rows when the derived
        //  LayerMask shifts); Cancel restores nothing.
        // ─────────────────────────────────────────────

        private string _renameTargetMask;

        private void ShiftLayer_Rename_Click(object sender, RoutedEventArgs e)
        {
            // The Base tab's Rename edits the base APPEARANCE (name,
            // color, icon) through the same dialog Configure reroutes to;
            // without this the menu item was a silent no-op on any config
            // with no legacy "Base" activator (round eight, R14).
            if (string.Equals(TagToLayerMask(sender), "Base", StringComparison.Ordinal))
            {
                ShiftLayer_Configure_Click(sender, e);
                return;
            }
            if (_currentPadVm == null) return;
            string mask = TagToLayerMask(sender);
            if (string.IsNullOrEmpty(mask)) return;

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.ShiftActivators == null) return;
            var existing = slotMs.ShiftActivators.Find(
                a => a != null && string.Equals(a.LayerMask, mask, StringComparison.Ordinal));
            if (existing == null) return;

            _renameTargetMask = mask;
            RenameLayerBox.Text = string.IsNullOrEmpty(existing.LayerName)
                ? (existing.LayerMask ?? "")
                : existing.LayerName;
            RenameLayerHint.Visibility = Visibility.Collapsed;

            // Anchor the popup to the clicked tab's RadioButton if we can
            // find it; falls back to the strip itself so the popup is never
            // detached from the page.
            var anchor = FindTabRadioButton(mask) ?? (FrameworkElement)ShiftLayerTabStrip;
            RenameLayerPopup.PlacementTarget = anchor;
            RenameLayerPopup.IsOpen = true;

            // Defer focus + select-all to after the popup's been laid out.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                RenameLayerBox.Focus();
                RenameLayerBox.SelectAll();
            });
        }

        private void RenameLayerBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                RenameLayerSave_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                RenameLayerCancel_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void RenameLayerSave_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null || string.IsNullOrEmpty(_renameTargetMask)) return;
            string newName = (RenameLayerBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(newName))
            {
                RenameLayerHint.Text = PadForge.Resources.Strings.Strings.Instance.Pad_Shift_HintNameRequired;
                RenameLayerHint.Visibility = Visibility.Visible;
                RenameLayerBox.Focus();
                return;
            }

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.ShiftActivators == null) { RenameLayerPopup.IsOpen = false; return; }

            var existing = slotMs.ShiftActivators.Find(
                a => a != null && string.Equals(a.LayerMask, _renameTargetMask, StringComparison.Ordinal));
            if (existing == null) { RenameLayerPopup.IsOpen = false; return; }

            // Reject a name already used by another activator on this slot.
            foreach (var a in slotMs.ShiftActivators)
            {
                if (a == null || ReferenceEquals(a, existing)) continue;
                if (string.Equals(a.LayerName, newName, StringComparison.OrdinalIgnoreCase))
                {
                    RenameLayerHint.Text = PadForge.Resources.Strings.Strings.Instance.Pad_Shift_HintNameDuplicate;
                    RenameLayerHint.Visibility = Visibility.Visible;
                    RenameLayerBox.Focus();
                    RenameLayerBox.SelectAll();
                    return;
                }
            }

            existing.LayerName = newName;
            // The LayerMask is the persisted identity; leave it alone so
            // Base/Rows stay attached. (Configure dialog rebuilds the mask
            // from name; Rename keeps mask stable to avoid retag work.)

            _currentPadVm.RebuildLayerTabs(slotMs.ShiftActivators);
            _currentPadVm.ActiveLayerMask = existing.LayerMask;
            _currentPadVm.ConfigItemDirtyCallback?.Invoke();

            _renameTargetMask = null;
            RenameLayerPopup.IsOpen = false;
        }

        private void RenameLayerCancel_Click(object sender, RoutedEventArgs e)
        {
            _renameTargetMask = null;
            RenameLayerPopup.IsOpen = false;
        }

        private System.Windows.Controls.Primitives.ButtonBase FindTabRadioButton(string mask)
        {
            // Walk the visual tree of the ItemsControl looking for the
            // RadioButton whose Tag equals the target mask. The
            // ItemContainerGenerator returns ContentPresenters; the actual
            // RadioButton lives inside the DataTemplate.
            for (int i = 0; i < ShiftLayerTabStrip.Items.Count; i++)
            {
                var container = ShiftLayerTabStrip.ItemContainerGenerator.ContainerFromIndex(i);
                if (container == null) continue;
                var rb = FindDescendant<System.Windows.Controls.RadioButton>(container);
                if (rb != null && string.Equals(rb.Tag as string, mask, StringComparison.Ordinal))
                    return rb;
            }
            return null;
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) return t;
                var d = FindDescendant<T>(c);
                if (d != null) return d;
            }
            return null;
        }

        internal static Engine.Data.MappingRow CloneLayerRow(Engine.Data.MappingRow source, string layer)
        {
            var copy = new Engine.Data.MappingRow
            {
                Target = source.Target,
                LayerMask = layer,
            };
            source.CopySettingsTo(copy);
            copy.Sources = PadForge.Services.InputService.CopyRowSources(source,
                g => g ?? "", out bool suppressPair);
            copy.SuppressBipolarPair = suppressPair;
            return copy;
        }

        private void ShiftLayer_Copy_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null) return;
            string mask = TagToLayerMask(sender);
            if (string.IsNullOrEmpty(mask)) return;

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.Rows == null) return;

            _shiftLayerClipboard = new System.Collections.Generic.List<Engine.Data.MappingRow>();
            foreach (var r in slotMs.Rows)
            {
                if (r == null) continue;
                if (!string.Equals(r.LayerMask, mask, StringComparison.Ordinal)) continue;
                // Deep-clone so a later Paste isn't a reference share.
                var rc = CloneLayerRow(r, r.LayerMask);
                _shiftLayerClipboard.Add(rc);
            }
        }

        private void ShiftLayer_Paste_Click(object sender, RoutedEventArgs e)
            => PasteLayer(_currentPadVm, TagToLayerMask(sender), _shiftLayerClipboard);

        /// <summary>Replaces the rows of the layer <paramref name="mask"/>
        /// names on <paramref name="pad"/>'s controller with copies of
        /// <paramref name="rows"/>: a person's Paste with what Copy kept, and
        /// a program's with the rows its card read, on the controller its
        /// card named (#600).</summary>
        internal static void PasteLayer(PadViewModel pad, string mask, System.Collections.Generic.IReadOnlyList<Engine.Data.MappingRow> rows)
        {
            if (pad == null) return;
            if (string.IsNullOrEmpty(mask)) return;
            // Null is "nothing has been copied". An EMPTY list is a layer the
            // user copied that happened to have no rows, and pasting it is a
            // real instruction to empty the destination. The count test folded
            // the two together, so copying an empty layer and pasting it left
            // the destination untouched with no sign that anything was
            // refused. Copy always assigns a fresh list, so the two states
            // never blur.
            if (rows == null) return;

            var slotMs = GetOrCreateSlotMappingSet(pad.PadIndex);
            if (slotMs.Rows == null)
                slotMs.Rows = new System.Collections.Generic.List<Engine.Data.MappingRow>();

            // Drop existing rows on this layer first so paste is a
            // replace rather than a merge — matches user expectation of
            // "paste rows into layer" overwriting the destination.
            // One reference swap, not an in-place edit. The poll thread reads
            // Rows every tick without taking a lock, so a RemoveAll followed by
            // a run of Adds exposed it to a list that was missing the old rows
            // and did not yet have the new ones.
            var pasted = new System.Collections.Generic.List<Engine.Data.MappingRow>(slotMs.Rows.Count);
            foreach (var keep in slotMs.Rows)
            {
                if (keep != null && string.Equals(keep.LayerMask, mask, StringComparison.Ordinal))
                    continue;
                pasted.Add(keep);
            }

            foreach (var r in rows)
            {
                if (r == null) continue;
                var rc = CloneLayerRow(r, mask);
                pasted.Add(rc);
            }

            // The swap itself. Everything above built the replacement off to
            // the side; this is the single point where the poll thread's view
            // changes, and it changes from one complete list to another.
            slotMs.Rows = pasted;
            // Every row on Base is the user's now, as after a Clear All.
            if (string.Equals(mask, "Base", StringComparison.Ordinal))
                PadForge.Services.DeviceService.CancelOwedMappingForSlot(pad.PadIndex);

            // Force the DataGrid to reflect the pasted rows by triggering
            // a refresh on the active layer.
            if (string.Equals(pad.ActiveLayerMask, mask, StringComparison.Ordinal))
            {
                // Re-read the rows without pretending the layer changed.
                // The old two-step assignment could not raise anything when
                // the active layer WAS Base, since the setter returns on
                // equality, so a paste onto Base left the grid on the
                // pre-paste rows and the next save wrote them back over it.
                pad.ReloadActiveLayerRows();
            }
            pad.ConfigItemDirtyCallback?.Invoke();
        }

        private void ShiftLayer_Clear_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPadVm == null) return;
            string mask = TagToLayerMask(sender);
            if (string.IsNullOrEmpty(mask)) return;

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.Rows == null) return;

            // Reference swap, same reason as the paste handler above.
            slotMs.Rows = slotMs.Rows.FindAll(
                r => !(r != null && string.Equals(r.LayerMask, mask, StringComparison.Ordinal)));
            if (string.Equals(mask, "Base", StringComparison.Ordinal))
                PadForge.Services.DeviceService.CancelOwedMappingForSlot(_currentPadVm.PadIndex);
            // #254 A-3: Clear empties the layer's ROWS only, by design.
            // Macros keep their mask: the layer still exists, so they
            // remain live and re-authoring rows around them is the
            // expected flow.

            if (string.Equals(_currentPadVm.ActiveLayerMask, mask, StringComparison.Ordinal))
            {
                // Same reason as the paste handler above: a clear on Base
                // raised nothing, so the cleared rows came back on the next
                // save from a grid that never re-read them.
                _currentPadVm.ReloadActiveLayerRows();
            }
            _currentPadVm.ConfigItemDirtyCallback?.Invoke();
        }

        private void ShiftLayer_Delete_Click(object sender, RoutedEventArgs e)
            => ConfirmAndDeleteLayer(TagToLayerMask(sender));

        /// <summary>Asks before a layer is deleted, then deletes it. A
        /// layer's Delete on the layer bar comes here, and so does the Shift
        /// Layer window's Delete Layer.</summary>
        private void ConfirmAndDeleteLayer(string mask)
        {
            if (_currentPadVm == null) return;
            if (string.IsNullOrEmpty(mask)) return;

            var slotMs = GetSlotMappingSet(_currentPadVm.PadIndex);
            if (slotMs?.ShiftActivators == null) return;
            var activator = slotMs.ShiftActivators.Find(
                a => a != null && string.Equals(a.LayerMask, mask, StringComparison.Ordinal));
            if (activator == null) return;

            string layerName = string.IsNullOrEmpty(activator.LayerName) ? activator.LayerMask : activator.LayerName;
            // The Base-mask delete HEALS (removes only the bogus legacy
            // activator, never rows or macros), so it gets its own honest
            // confirm text; the standard string promises row deletion
            // that deliberately does not happen there (round eight, R14).
            string confirmText = string.Equals(mask, "Base", StringComparison.Ordinal)
                ? string.Format(Strings.Instance.Pad_Shift_DeleteConfirmBase_Format, layerName)
                : string.Format(Strings.Instance.Pad_Shift_DeleteConfirm_Format, layerName);
            // Capture the pad VM BEFORE the confirm (audit 2026-07-25 round
            // four, R20). The confirm is modal, so no click reaches the page
            // while it is up, but its ShowDialog runs the dispatcher: queued
            // work still lands, an automatic profile switch among it, and
            // _currentPadVm can then point at another slot while slotMs
            // still belongs to the old one. Everything after the confirm
            // targets this capture.
            var padVmAtOpen = _currentPadVm;

            if (!ConfirmDialog.Show(Window.GetWindow(this), Strings.Instance.Pad_Shift_DeleteConfirmTitle,
                    confirmText, Strings.Instance.Pad_Shift_Delete))
                return;

            // Re-validate after the confirm (R20): the activator may have
            // been removed or renamed while the confirm was up. The
            // activator REFERENCE is the identity. A
            // stale mask capture must not sweep rows or macros.
            // The captured set can itself be stale: a profile switch while
            // the confirm was up replaces SlotMappingSets entries with
            // clones, so membership in the captured list proves nothing
            // about the live configuration (round five, X16).
            var liveSet = GetSlotMappingSet(padVmAtOpen.PadIndex);
            if (!ReferenceEquals(liveSet, slotMs)) return;
            if (!slotMs.ShiftActivators.Contains(activator)) return;

            DeleteLayer(padVmAtOpen, slotMs, activator, AllPadViewModels());
            padVmAtOpen.ConfigItemDirtyCallback?.Invoke();
        }

        /// <summary>Deletes a layer from the slot of <paramref name="padVm"/>
        /// and shows Base there. The pad goes to Base first: a change of the
        /// open layer saves the mapping list's rows under the layer the list
        /// is on, so a list still on a layer that was gone wrote its rows
        /// back under that name, and a layer added later under it took them
        /// over. Edits not saved yet are saved while the layer still exists,
        /// and go with it. Internal static so it is testable without the
        /// dialog.</summary>
        internal static void DeleteLayer(PadViewModel padVm,
            PadForge.Engine.Data.MappingSet slotMs,
            PadForge.Engine.Data.ShiftActivator activator,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            padVm.ActiveLayerMask = "Base";
            ExecuteLayerDelete(slotMs, activator, activator.LayerMask, padVms);
            padVm.RebuildLayerTabs(slotMs.ShiftActivators);
        }

        /// <summary>The data half of a layer delete, after the user
        /// confirmed and the handler re-validated. Internal static so the
        /// legacy-"Base" healing below is testable without driving the
        /// dialog (the round-six lesson: pinning only a predicate leaves
        /// the call site unguarded).
        ///
        /// LEGACY-"BASE" HEALING (round seven, R7): a pre-round-six layer
        /// whose persisted MASK is literally "Base" collides with the
        /// base-set identity. Its rows are indistinguishable from base
        /// rows (MappingRow.LayerMask defaults to "Base"), so the normal
        /// sweep below would delete EVERY base mapping on the slot, and
        /// macros scoped "Base" carry the #254 base-set contract, not
        /// this layer. Deleting such an activator therefore removes ONLY
        /// the bogus activator, healing the data; rows, macros, menus,
        /// and rings stay untouched.</summary>
        internal static void ExecuteLayerDelete(
            PadForge.Engine.Data.MappingSet slotMs,
            PadForge.Engine.Data.ShiftActivator activator,
            string mask,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            using var menuPublication = PadForge.Services.InputService.EnterMenuEdit();
            var slotSets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            int slotIndex = slotSets == null ? -1 : Array.IndexOf(slotSets, slotMs);
            try
            {
                // Swap, don't Remove in place: same poll-thread enumeration
                // hazard as the Add path above.
                if (slotMs.ShiftActivators != null)
                {
                    var trimmed = new System.Collections.Generic.List<PadForge.Engine.Data.ShiftActivator>(
                        slotMs.ShiftActivators);
                    // EVERY activator on the mask goes, not just the one the tab
                    // resolved to. A layer is its mask and any number of
                    // activators may engage it (the tab strip draws one tab per
                    // layer for exactly that reason), so removing a single
                    // reference deleted the layer's rows below and left the other
                    // ways into it alive: the tab came straight back on the next
                    // rebuild, engaging a layer with nothing in it, and its
                    // macros stayed armed because the slot still declared it.
                    trimmed.RemoveAll(
                        a => a != null
                             && string.Equals(a.LayerMask, mask, StringComparison.Ordinal));
                    slotMs.ShiftActivators = trimmed;
                }
                if (string.Equals(mask, "Base", StringComparison.Ordinal))
                    return;

                DropLayerRows(slotMs, mask);

                // Scrub the deleted mask from THIS slot's cycle rings FIRST
                // (round five, X9). Running it after the declare scan let a
                // same-slot ring satisfy the scan and spare the macros, and then
                // the scrub removed that very stop: the macros kept a mask
                // nothing declared and went permanently dark, which is the exact
                // failure the scan exists to prevent.
                foreach (var a in slotMs.ShiftActivators)
                {
                    if (a == null || string.IsNullOrEmpty(a.CycleLayers)) continue;
                    var stops = a.CycleLayers.Split('|', StringSplitOptions.RemoveEmptyEntries);
                    var kept = new System.Collections.Generic.List<string>(stops.Length);
                    foreach (var stop in stops)
                        if (!string.Equals(stop, mask, StringComparison.Ordinal)) kept.Add(stop);
                    if (kept.Count != stops.Length) a.CycleLayers = string.Join("|", kept);
                }

                // Does a RELATED slot still declare this mask? Only a slot from
                // the same import counts (round five, X10): keeping the macros
                // alive because an UNRELATED pad happens to own a same-named
                // hand-authored layer handed that pad's controller remote
                // control over these macros through the gate's fallback, which
                // is the coupling this audit lineage removed from the Base
                // branch. Import masks share a "Layer_{fileId}_" domain; a
                // hand-authored mask matches no domain and never counts.
                bool maskStillDeclared = RelatedSlotStillDeclares(
                    PadForge.Common.Input.SettingsManager.SlotMappingSets, slotMs, mask);

                if (!maskStillDeclared)
                {
                    // #254 A-3: deleting a layer keeps its macros (rows die with
                    // the layer because they ARE its content; macros are
                    // standalone authoring). They are DISABLED FIRST and only
                    // then untagged (round four, R18): the engine reads these
                    // shared instances live on the poll thread, and the old
                    // order opened a window where the macro was enabled and
                    // ungated between the two writes, firing once globally
                    // during the delete. Disabled preserves the authoring;
                    // "" clears the dead mask.
                    foreach (var padVm in padVms)
                    {
                        // A controller with a layer of this name of its own
                        // keeps its macros on it.
                        if (OwnSlotHasLayer(padVm, mask)) continue;
                        foreach (var mac in padVm.Macros)
                        {
                            if (mac == null || !string.Equals(mac.LayerMask, mask, StringComparison.Ordinal))
                                continue;
                            mac.IsEnabled = false;
                            mac.LayerMask = "";
                        }
                    }
                    // Keep the menu's authored layer gate after deletion.
                }

                // The layer's gyro activation and key colors on this slot go
                // with it, as its rows do. Left behind, a layer added later
                // under the same name took them over.
                DropLayerSettings(slotMs, slotIndex, mask, padVms);
            }
            finally
            {
                if (slotIndex >= 0)
                {
                    PadForge.Common.Input.InputManager.ClearShiftRuntime(slotIndex);
                    PadForge.Services.InputService.ClearMenuRuntimeForSlot(slotIndex);
                }
            }
        }

        /// <summary>Takes the mapping rows of layer <paramref name="mask"/>
        /// out of <paramref name="slotMs"/>. Base's are never dropped. The
        /// list is swapped, never edited in place, since the poll thread
        /// reads it every tick without a lock.</summary>
        private static void DropLayerRows(PadForge.Engine.Data.MappingSet slotMs, string mask)
        {
            if (slotMs?.Rows == null || string.IsNullOrEmpty(mask)
                || string.Equals(mask, "Base", StringComparison.Ordinal)) return;
            slotMs.Rows = slotMs.Rows.FindAll(
                r => !(r != null && string.Equals(r.LayerMask, mask, StringComparison.Ordinal)));
        }

        /// <summary>Drops the gyro activation and key colors the devices on
        /// slot <paramref name="slotIndex"/> keep for layer
        /// <paramref name="mask"/>, and the import stamp for it in
        /// <paramref name="slotMs"/> when one is given. A delete calls it as
        /// the layer's rows go, and Add Layer, Paste and Copy From before a
        /// new layer takes a name no layer on the slot has, so the new layer
        /// starts as empty as its rows. Another slot's layer of the same name
        /// keeps its own. Base's are never dropped.</summary>
        internal static void DropLayerSettings(
            PadForge.Engine.Data.MappingSet slotMs,
            int slotIndex,
            string mask,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            if (slotMs != null)
                slotMs.WorkshopGyroActivation = PadForge.Engine.Data.GyroActivation.RemoveLayer(
                    slotMs.WorkshopGyroActivation, mask);
            if (slotIndex < 0) return;
            var settings = PadForge.Common.Input.SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    foreach (var us in settings.Items)
                    {
                        if (us == null || us.MapTo != slotIndex) continue;
                        var ps = us.GetPadSetting();
                        if (ps != null)
                            ps.GyroActivation = PadForge.Engine.Data.GyroActivation.RemoveLayer(ps.GyroActivation, mask);
                    }
                }
            }
            if (padVms == null) return;
            foreach (var padVm in padVms)
            {
                if (padVm == null || padVm.PadIndex != slotIndex) continue;
                padVm.GyroActivation = PadForge.Engine.Data.GyroActivation.RemoveLayer(padVm.GyroActivation, mask);
                foreach (var cfg in padVm.PerDeviceSlotConfigs.Values)
                    if (cfg != null)
                        cfg.KeyLighting = PadForge.Common.Input.Peripherals.KeyLightingSettings.Parse(cfg.KeyLighting)
                            .WithoutLayer(mask).Format();
            }
        }

        /// <summary>The masks of the layers slot <paramref name="slotIndex"/>
        /// has: each activator's own and every stop of its ring.</summary>
        internal static System.Collections.Generic.HashSet<string> DeclaredLayers(int slotIndex)
        {
            var masks = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            if (sets == null || slotIndex < 0 || slotIndex >= sets.Length || sets[slotIndex]?.ShiftActivators == null)
                return masks;
            foreach (var a in sets[slotIndex].ShiftActivators)
            {
                if (a == null) continue;
                if (!string.IsNullOrEmpty(a.LayerMask)) masks.Add(a.LayerMask);
                if (!string.IsNullOrEmpty(a.CycleLayers))
                    foreach (string stop in a.CycleLayers.Split('|', StringSplitOptions.RemoveEmptyEntries))
                        masks.Add(stop);
            }
            return masks;
        }

        /// <summary>A Paste or a Copy From that brings another slot's layers
        /// onto slot <paramref name="slotIndex"/>, after the layers land:
        /// drops what a layer gone before left on the slot's devices under
        /// the name of a layer the slot did not have
        /// (<paramref name="before"/>), as Add Layer does. The copy writes its
        /// own gyro activation and key colors after this, onto the devices it
        /// carries them for. The slot's import stamp is left as the copy made
        /// it.</summary>
        internal static void DropLeftoversOfNewLayers(int slotIndex,
            System.Collections.Generic.ISet<string> before,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            foreach (string mask in DeclaredLayers(slotIndex))
                if (before == null || !before.Contains(mask))
                    DropLayerSettings(null, slotIndex, mask, padVms);
        }

        /// <summary>True when an activator of <paramref name="set"/> engages
        /// <paramref name="mask"/>, as its own layer or as a stop of its
        /// ring, which is how the engine reads a slot's layers
        /// (InputManager.SlotDeclaresMask). <paramref name="except"/>'s own
        /// layer does not count, for a rename that has already given it the
        /// mask.</summary>
        private static bool SlotDeclaresLayer(PadForge.Engine.Data.MappingSet set, string mask,
            PadForge.Engine.Data.ShiftActivator except = null)
        {
            if (set?.ShiftActivators == null || string.IsNullOrEmpty(mask)) return false;
            foreach (var a in set.ShiftActivators)
            {
                if (a == null) continue;
                if (!ReferenceEquals(a, except) && string.Equals(a.LayerMask, mask, StringComparison.Ordinal))
                    return true;
                if (PadForge.Common.Input.InputManager.PipeListContains(a.CycleLayers, mask)) return true;
            }
            return false;
        }

        /// <summary>True when <paramref name="padVm"/>'s own slot has the
        /// layer <paramref name="mask"/>. The engine reads a macro's layer on
        /// the macro's own slot first, so macros of such a pad belong to its
        /// own layer, whatever happens to another slot's of the same
        /// name.</summary>
        private static bool OwnSlotHasLayer(PadViewModel padVm, string mask)
        {
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            return sets != null && padVm.PadIndex >= 0 && padVm.PadIndex < sets.Length
                && SlotDeclaresLayer(sets[padVm.PadIndex], mask);
        }

        /// <summary>True when a slot RELATED to <paramref name="ownSet"/>
        /// still declares <paramref name="mask"/> after a delete, so the
        /// layer's macros must be left alone (round five, X10). Related
        /// means the same import domain: keeping macros alive because an
        /// unrelated pad owns a same-named hand-authored layer handed that
        /// pad's controller remote control over them through the gate's
        /// fallback. Internal so the policy is testable without driving the
        /// delete dialog.</summary>
        internal static bool RelatedSlotStillDeclares(
            PadForge.Engine.Data.MappingSet[] allSets,
            PadForge.Engine.Data.MappingSet ownSet,
            string mask)
        {
            if (allSets == null || string.IsNullOrEmpty(mask)) return false;
            foreach (var set in allSets)
            {
                if (set?.ShiftActivators == null) continue;
                foreach (var a in set.ShiftActivators)
                {
                    if (a == null) continue;
                    bool declares = string.Equals(a.LayerMask, mask, StringComparison.Ordinal)
                        || PadForge.Common.Input.InputManager.PipeListContains(a.CycleLayers, mask);
                    if (!declares) continue;
                    // The own slot's own remaining declarations count, and so
                    // does any slot from the same import. Nothing else.
                    if (ReferenceEquals(set, ownSet)) return true;
                    if (PadForge.Common.Input.InputManager.SlotSharesImportDomain(ownSet, mask))
                        return true;
                }
            }
            return false;
        }

        /// <summary>Renames a layer mask across the persisted
        /// configuration: every slot activators list, cycle rings,
        /// mapping rows, and layer-scoped menus (audit 2026-07-25 round
        /// four, R10/R19/R28), and the gyro activation and key colors
        /// the devices on the layer's slots keep by layer, in the stored pad
        /// settings and in <paramref name="padVms"/>. Mask equality is layer identity across
        /// slots; see the Configure caller for the policy note. A slot other
        /// than <paramref name="renamed"/>'s that has a layer of the new name
        /// already keeps both of its layers, with all that is theirs.
        /// MACROS ARE DELIBERATELY NOT HERE (round six, R2): their masks
        /// feed the editor's Layer picker through a SelectedValue
        /// binding, and WPF resolves a changed value only against the
        /// choices that exist at write time. Retagging them before the
        /// tab rebuilds pushed the new mask into pickers that did not
        /// hold it yet, and an item added later never re-resolves a null
        /// selection, so every rename blanked the picker over intact
        /// data. <see cref="RetagMacrosEverywhere"/> runs AFTER all tab
        /// rebuilds instead.</summary>
        internal static void RenameMaskEverywhere(string oldMask, string newMask, PadForge.Engine.Data.ShiftActivator renamed,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            // Read per slot before anything is renamed: whether the slot has
            // the layer being renamed, and whether it already has a layer of
            // the new name. Another slot that has both keeps both. Under one
            // mask its two layers would be one, each with the other's rows,
            // menus and macros, and no later rename could part them. On the
            // renamed layer's own slot only a ring can hold the new name. The
            // renamed layer joins it there, and the rows, gyro activation and
            // key colors already under that name stay.
            // Rows and settings a slot keeps under a name it has no layer of
            // are a leftover of a layer gone before (deleted, or renamed by a
            // build that left them behind). A slot without the renamed layer
            // keeps them as they are, or a leftover under the old name would
            // land on its own layer of the new name. Where the renamed layer
            // takes a name the slot has no layer of, its rows and settings
            // replace a leftover there.
            int slotCount = sets?.Length ?? 0;
            var oldIsLive = new bool[slotCount];
            var newIsLive = new bool[slotCount];
            var keepsBoth = new bool[slotCount];
            bool anyNewLive = false;
            for (int s = 0; s < slotCount; s++)
            {
                bool own = renamed != null && sets[s]?.ShiftActivators?.Exists(a => ReferenceEquals(a, renamed)) == true;
                oldIsLive[s] = own || SlotDeclaresLayer(sets[s], oldMask);
                newIsLive[s] = SlotDeclaresLayer(sets[s], newMask, renamed);
                keepsBoth[s] = !own && oldIsLive[s] && newIsLive[s];
                anyNewLive |= newIsLive[s];
            }
            // Whether the rows and settings on a slot follow the rename, and
            // whether they replace what is already under the new name. A device
            // parked off every slot may come back to any of them: its
            // settings follow, and replace only when no slot has a layer of
            // the new name.
            bool Follows(int slot, out bool replace)
            {
                if (slot < 0 || slot >= slotCount)
                {
                    replace = !anyNewLive;
                    return true;
                }
                replace = !newIsLive[slot];
                return oldIsLive[slot] && !keepsBoth[slot];
            }

            if (sets != null)
            {
                for (int slot = 0; slot < sets.Length; slot++)
                {
                    var set = sets[slot];
                    if (set == null || keepsBoth[slot]) continue;
                    if (set.ShiftActivators != null)
                    {
                        foreach (var a in set.ShiftActivators)
                        {
                            if (a == null) continue;
                            if (!ReferenceEquals(a, renamed)
                                && string.Equals(a.LayerMask, oldMask, StringComparison.Ordinal))
                            {
                                // Mask only. LayerName is documented on
                                // ShiftActivator as independently editable
                                // ("LayerMask=Shift1, LayerName=Pit Stop"),
                                // so copying this activator's name over a
                                // sibling slot's was unrecoverable data loss
                                // (round five, X7).
                                a.LayerMask = newMask;
                            }
                            // v9 host-layer conditions follow the rename
                            // too (#370 follow-up), or the gate goes inert
                            // (it can never match) the moment its host
                            // layer's mask changes. Before the CycleLayers
                            // early-continue: a ringless activator still
                            // carries a condition.
                            if (string.Equals(a.HostLayerMask, oldMask, StringComparison.Ordinal))
                                a.HostLayerMask = newMask;
                            if (string.IsNullOrEmpty(a.CycleLayers)) continue;
                            var stops = a.CycleLayers.Split('|', StringSplitOptions.RemoveEmptyEntries);
                            bool touched = false;
                            for (int si = 0; si < stops.Length; si++)
                            {
                                if (!string.Equals(stops[si], oldMask, StringComparison.Ordinal)) continue;
                                stops[si] = newMask;
                                touched = true;
                            }
                            if (touched) a.CycleLayers = string.Join("|", stops);
                        }
                    }
                    if (set.Rows != null && Follows(slot, out bool replaceRows))
                    {
                        if (replaceRows) DropLayerRows(set, newMask);
                        foreach (var r in set.Rows)
                            if (r != null && string.Equals(r.LayerMask, oldMask, StringComparison.Ordinal))
                                r.LayerMask = newMask;
                    }
                    if (set.Menus != null)
                    {
                        // Menus are the retag family fourth member (R28):
                        // they persist a LayerMask and the runtime requires
                        // exact engagement equality, so a menu left on the
                        // old mask would never open again.
                        foreach (var mn in set.Menus)
                            if (mn != null && string.Equals(mn.LayerMask, oldMask, StringComparison.Ordinal))
                                mn.LayerMask = newMask;
                    }
                    // An import's gyro activation that no device has taken yet.
                    if (Follows(slot, out bool replaceStamp))
                        set.WorkshopGyroActivation = PadForge.Engine.Data.GyroActivation.RenameLayer(
                            set.WorkshopGyroActivation, oldMask, newMask, replaceStamp);
                }
            }

            // The settings keyed by the layer's mask follow it too: the Gyro
            // card's activation by layer on each device of a slot with the
            // layer and on its pad's view of the selected device, and the Key
            // Colors card's colors by layer. Left behind, the renamed layer
            // fell back to Base's gyro activation and colors, and a layer
            // given the old name later took them over.
            var settings = PadForge.Common.Input.SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    foreach (var us in settings.Items)
                    {
                        var ps = us?.GetPadSetting();
                        if (ps != null && Follows(us.MapTo, out bool replaceSetting))
                            ps.GyroActivation = PadForge.Engine.Data.GyroActivation.RenameLayer(
                                ps.GyroActivation, oldMask, newMask, replaceSetting);
                    }
                }
            }
            if (padVms == null) return;
            foreach (var padVm in padVms)
            {
                if (padVm == null || !Follows(padVm.PadIndex, out bool replace)) continue;
                padVm.GyroActivation = PadForge.Engine.Data.GyroActivation.RenameLayer(
                    padVm.GyroActivation, oldMask, newMask, replace);
                foreach (var cfg in padVm.PerDeviceSlotConfigs.Values)
                    if (cfg != null)
                        cfg.KeyLighting = PadForge.Common.Input.Peripherals.KeyLightingSettings.Parse(cfg.KeyLighting)
                            .WithLayerRenamed(oldMask, newMask, replace).Format();
            }
        }

        /// <summary>The macro half of a mask rename (round four R10,
        /// repositioned round six R2). Must run only after EVERY pad's
        /// tabs (and therefore its MacroLayerChoices) have been rebuilt
        /// with the new mask: the picker's SelectedValue binding resolves
        /// the retagged value at write time, so the matching choice has
        /// to exist first. A pad whose slot still has a layer of the old
        /// name kept that layer (RenameMaskEverywhere), and its macros stay
        /// with it. Internal static so the walk is testable
        /// without constructing the page.</summary>
        internal static void RetagMacrosEverywhere(
            System.Collections.Generic.IEnumerable<PadForge.ViewModels.PadViewModel> padVms,
            string oldMask, string newMask)
        {
            if (padVms == null) return;
            foreach (var padVm in padVms)
            {
                if (padVm?.Macros == null || OwnSlotHasLayer(padVm, oldMask)) continue;
                foreach (var mac in padVm.Macros)
                {
                    if (mac == null) continue;
                    if (string.Equals(mac.LayerMask, oldMask, StringComparison.Ordinal))
                        mac.LayerMask = newMask;
                    // SwitchLayer action targets (#377) follow the rename
                    // too, or the jump goes inert (the runtime's
                    // undeclared-mask no-op) the moment a layer's mask
                    // changes.
                    if (mac.Actions == null) continue;
                    foreach (var act in mac.Actions)
                    {
                        if (act != null
                            && act.Type == PadForge.ViewModels.MacroActionType.SwitchLayer
                            && string.Equals(act.SwitchLayerMask, oldMask, StringComparison.Ordinal))
                            act.SwitchLayerMask = newMask;
                    }
                }
            }
        }

        /// <summary>Carries the new mask of <paramref name="renamed"/>, which
        /// has it by now, to all that names the layer by
        /// <paramref name="oldMask"/>, macros apart
        /// (<see cref="RetagMacrosEverywhere"/>), and rebuilds the layer tabs
        /// of every pad but <paramref name="current"/>, whose page the caller
        /// finishes.
        ///
        /// A pad that shows the layer goes to Base first, as for a delete
        /// (<see cref="DeleteLayer"/>): its edits are saved while the rows
        /// still have the old name, and no mapping list is left on that name
        /// to write its rows there again. The other pads then go back to the
        /// layer, so a rename never moves what another page edits. One that
        /// kept its layer of the old name goes back to that one. Internal
        /// static so it is testable without the dialog.</summary>
        internal static void RenameLayer(PadViewModel current, string oldMask,
            PadForge.Engine.Data.ShiftActivator renamed,
            System.Collections.Generic.IEnumerable<PadViewModel> padVms)
        {
            var onTheLayer = new System.Collections.Generic.List<PadViewModel>();
            foreach (var padVm in padVms)
                if (string.Equals(padVm.ActiveLayerMask, oldMask, StringComparison.Ordinal))
                    onTheLayer.Add(padVm);
            foreach (var padVm in onTheLayer)
                padVm.ActiveLayerMask = "Base";

            RenameMaskEverywhere(oldMask, renamed.LayerMask, renamed, padVms);

            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            foreach (var padVm in padVms)
            {
                if (ReferenceEquals(padVm, current)) continue;
                if (onTheLayer.Contains(padVm))
                    padVm.ActiveLayerMask = OwnSlotHasLayer(padVm, oldMask) ? oldMask : renamed.LayerMask;
                var ms = sets != null && padVm.PadIndex >= 0 && padVm.PadIndex < sets.Length
                    ? sets[padVm.PadIndex] : null;
                padVm.RebuildLayerTabs(ms?.ShiftActivators);
            }
        }

        /// <summary>Every pad view-model, for the layer-retag walks (audit
        /// 2026-07-25, C7). Macros on OTHER slots can legitimately carry
        /// this slot's mask through the gate's split-config fallback, and
        /// they are exactly the ones a current-slot-only walk orphans.
        /// Falls back to the current pad alone when the main window is not
        /// reachable (design-time, detached host).</summary>
        private System.Collections.Generic.IEnumerable<PadViewModel> AllPadViewModels()
        {
            if (Application.Current?.MainWindow?.DataContext is MainViewModel mainVm
                && mainVm.Pads != null)
            {
                foreach (var p in mainVm.Pads)
                    if (p?.Macros != null) yield return p;
                yield break;
            }
            if (_currentPadVm?.Macros != null) yield return _currentPadVm;
        }

        /// <summary>Reads the slot's MappingSet from
        /// <see cref="Common.SettingsManager.SlotMappingSets"/> by pad index.
        /// Returns null when the slot is unallocated.</summary>
        private static Engine.Data.MappingSet GetSlotMappingSet(int padIndex)
        {
            if (padIndex < 0 || padIndex >= PadForge.Common.Input.SettingsManager.SlotMappingSets.Length)
                return null;
            return PadForge.Common.Input.SettingsManager.SlotMappingSets[padIndex];
        }

        /// <summary>Returns the slot's MappingSet, creating one in place if
        /// the slot is currently null. Used by the + Shift Layer flow so a
        /// slot that has never had any mappings authored can still hold the
        /// first ShiftActivator the user adds.</summary>
        private static Engine.Data.MappingSet GetOrCreateSlotMappingSet(int padIndex)
        {
            if (padIndex < 0 || padIndex >= PadForge.Common.Input.SettingsManager.SlotMappingSets.Length)
                return null;
            return PadForge.Common.Input.SettingsManager.SlotMappingSets[padIndex]
                ??= new Engine.Data.MappingSet();
        }


        // ─────────────────────────────────────────────
        //  Motor test
        // ─────────────────────────────────────────────

        // The Force Feedback group's Left Motor and Right Motor rows each
        // carry a Test button (#574). They were capsules under the
        // controller's picture.
        private void LeftMotor_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is PadViewModel padVm)
                padVm.FireTestLeftMotor();
        }

        private void RightMotor_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is PadViewModel padVm)
                padVm.FireTestRightMotor();
        }

        // ─────────────────────────────────────────────
        //  Constant Force grid
        // ─────────────────────────────────────────────
        // Click + drag inside the 200x200 visual area maps to signed
        // [-1..+1] X/Y on the active PadViewModel. The Border hosting
        // the grid has 4 px Padding around the visual; subtract that
        // when reading mouse coordinates so cursor-at-center reads
        // exactly (0, 0).

        private const double ConstantForcePadVisualSize = 200.0;
        private const double ConstantForcePadPadding = 4.0;

        private void ConstantForcePad_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                fe.CaptureMouse();
                ApplyConstantForceFromPointer(fe, e);
                e.Handled = true;
            }
        }

        private void ConstantForcePad_MouseMove(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.IsMouseCaptured)
            {
                ApplyConstantForceFromPointer(fe, e);
            }
        }

        private void ConstantForcePad_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.IsMouseCaptured)
            {
                fe.ReleaseMouseCapture();
                e.Handled = true;
            }
        }

        private void ApplyConstantForceFromPointer(FrameworkElement pad, MouseEventArgs e)
        {
            if (DataContext is not PadViewModel padVm) return;
            // Skip pointer-driven edits when the toggle is off — avoids
            // priming a force that won't apply and matches the disabled
            // visual state in XAML (Grid IsEnabled="{Binding ConstantForceEnabled}").
            if (!padVm.ConstantForceEnabled) return;

            var p = e.GetPosition(pad);
            // Map padding-inset coordinates to [-1, +1] across both axes.
            double x = (p.X - ConstantForcePadPadding) / ConstantForcePadVisualSize * 2.0 - 1.0;
            double y = (p.Y - ConstantForcePadPadding) / ConstantForcePadVisualSize * 2.0 - 1.0;
            padVm.ConstantForceX = System.Math.Clamp(x, -1.0, 1.0);
            padVm.ConstantForceY = System.Math.Clamp(y, -1.0, 1.0);
        }

        private void MapAllToggle_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is PadViewModel padVm)
            {
                if (padVm.IsMapAllActive)
                    padVm.StopMapAll();
                else if (padVm.MapAllCommand.CanExecute(null))
                    padVm.MapAllCommand.Execute(null);
            }
        }

        /// <summary>Ctrl+F focuses the picker search box (#322). The box is
        /// one of the list's tools, so from the picture the list comes on
        /// first.</summary>
        private void MappingsTabRoot_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F
                && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
            {
                if (DataContext is PadViewModel vm && !vm.IsButtonsListView)
                    GoToTab(vm, PadViewModel.MappingsTabIndex, keepScroll: true);
                // After the list's tools have been laid out.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                    new Action(() => MappingFilterSearchBox.Focus()));
                e.Handled = true;
            }
        }

        private void ClearAllMappings_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            // Destructive-verb guard (#175 phase 2 item 1d): Clear All wipes
            // every mapping row on the tab, so it asks through the shared
            // ConfirmDialog before ClearMappingsCommand runs.
            bool confirmed = ConfirmDialog.Show(
                Window.GetWindow(this),
                Strings.Instance.Pad_ClearMappings,
                Strings.Instance.Pad_ClearMappingsConfirm,
                Strings.Instance.Pad_ClearAll);
            if (confirmed) vm.ClearMappingsCommand.Execute(null);
        }

        private void CalibrateCenter_Click(object sender, RoutedEventArgs e)
        {
            if (((System.Windows.Controls.Button)sender).DataContext is ViewModels.StickConfigItem item)
                item.StartCalibration();
        }

        // ─────────────────────────────────────────────
        //  ViewModel property changed
        // ─────────────────────────────────────────────

        private void OnPadVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PadViewModel.SelectedConfigTab))
            {
                SyncSectionSelection();
                // Bass Shakers meters (#236) run only while their group
                // shows, and the Centering card's live view (#588) while its
                // does.
                SyncBassShakerMeterTimer();
                SyncCenteringLiveTimer();
                // A tab selected from outside this page is a jump to its
                // group. One selected here keeps the column where it was.
                if (!_keepScroll && sender is PadViewModel tabVm)
                    ScrollGroupToTop(tabVm.SelectedConfigTab);
            }
            else if (e.PropertyName == nameof(PadViewModel.SelectedSection))
            {
                // Another section came on the page. The Screen Color status
                // runs while the Lights section is the one shown.
                SyncScreenColorStatus();
                // A key on a control of the old section opened this one, as
                // a sound row's Open Macro does. That control leaves the page
                // with its section, so the focus goes into the new one.
                if (KeyboardWasLast() && FocusIsInSection())
                    TakeSectionFocus();
                // The Audio and Bass
                // Shakers groups read their device lists when they come on,
                // as each did when its tab was selected. The view model
                // does that for a jump to the group by its number, and the
                // page does it here when the section opens on another of
                // its groups and the slot or device has this one.
                if (sender is PadViewModel sectionVm)
                {
                    int tab = sectionVm.SelectedConfigTab;
                    if (sectionVm.SelectedSection == PadViewModel.LightsSection
                        && tab != PadViewModel.AudioTabIndex
                        && IsTabAvailable(PadViewModel.AudioTabIndex))
                        sectionVm.RefreshAudioGroup();
                    else if (sectionVm.SelectedSection == PadViewModel.RumbleSection
                             && tab != PadViewModel.BassShakersTabIndex
                             && IsTabAvailable(PadViewModel.BassShakersTabIndex))
                        sectionVm.RefreshBassShakersGroup();
                }
            }
            else if (e.PropertyName == nameof(PadViewModel.ButtonsViewIndex))
            {
                OnButtonsViewChanged();
            }
            else if (e.PropertyName == nameof(PadViewModel.PickedTarget))
            {
                SyncPickedRowSelection();
            }
            else if (e.PropertyName == nameof(PadViewModel.PickedRow)
                     || e.PropertyName == nameof(PadViewModel.CurrentRecordingTarget))
            {
                // The pick, the view or the rows changed, or a recording
                // started or ended: the ring goes to the picked control, or
                // goes away with it or while it records.
                QueuePickRingSync();
            }
            else if (e.PropertyName == nameof(PadViewModel.ShowPictureBar))
            {
                // The bar went away with the pick: the picture takes back
                // the room it kept for it. Left as it was, the picture stayed
                // small over an empty band (seen 2026-11-14, the first time a
                // pick could be let go of). The bar's coming is heard from
                // the bar itself, once it has a height to size the picture
                // by (PictureBar_SizeChanged).
                if (sender is PadViewModel barVm && !barVm.ShowPictureBar) SyncButtonsLayout();
            }
            else if (e.PropertyName == nameof(PadViewModel.RumbleAudioTabVisible)
                     || e.PropertyName == nameof(PadViewModel.OutputTabVisible))
            {
                // Slot-type gates of a group and of a part. The section's
                // button follows, a selection on the tab moves within its
                // section before the view model's own fallback to the
                // preview runs, and the meters stop with their group.
                SyncSectionVisibility();
                EnsureSelectedTabAvailable();
                SyncBassShakerMeterTimer();
            }
            else if (e.PropertyName == nameof(PadViewModel.CenteringIsVehicle))
            {
                // The live view runs in Vehicle mode alone (#588).
                SyncCenteringLiveTimer();
            }
            else if (e.PropertyName == nameof(PadViewModel.OutputType))
            {
                SyncExtendedConfigBar();
                SyncMidiConfigBar();
                ApplyViewMode();
            }
            else if (e.PropertyName == nameof(PadViewModel.SelectedMappedDevice))
            {
                // Groups reflect the selected physical device. Refresh on
                // a change of the picked device pill. SetProperty raises this BEFORE the setter
                // swaps the DeviceConfig anchor, so the lighting
                // re-syncs ride the DeviceConfig case below instead;
                // only the device-info subscription is re-pointed here (the
                // backing field is already the new device).
                SyncTabVisibility();
                ResubscribeSelectedDeviceInfo();
            }
            else if (e.PropertyName == nameof(PadViewModel.DeviceConfig))
            {
                // The Lighting group's config anchor swapped to another
                // per-device entry (BindDeviceConfigForDevice on device
                // change). Config events keep flowing through the
                // ActiveDeviceConfigPropertyChanged forwarder; re-seed
                // the value-synced controls against the new instance.
                SyncLightbarHexBox();
                SyncLightbarPreview();
                SyncScreenColorStatus();
                SyncAudioHexBoxes();
                // The route line reads the selected device's Control This
                // Device's Lighting switch, which the anchor now carries.
                SyncTabVisibility();
            }
            else if (e.PropertyName == nameof(PadViewModel.ProfileId))
            {
                // When the user picks a new Extended profile, re-seed every
                // field in the config bar (Name/VID/PID plus layout counts)
                // so the UI reflects the selected profile's identity and
                // capabilities. Without this the fields keep the previous
                // profile's values and only refresh on slot switch.
                if (DataContext is PadViewModel vm
                    && vm.OutputType == Engine.VirtualControllerType.Extended)
                {
                    _syncingExtendedConfig = true;
                    SyncExtendedFields(vm);
                    _syncingExtendedConfig = false;
                }

                // Adaptive Triggers and Lighting group visibility depend on
                // the active profile's VID/PID (DualSense / DualSense Edge
                // / DS4 capability). A profile switch within the same
                // PlayStation slot type doesn't fire OutputType change, so
                // SyncTabVisibility wouldn't run otherwise — leaving the
                // groups stale until app relaunch or slot switch. Re-sync
                // here so the groups and the header's sections follow
                // profile changes too.
                SyncTabVisibility();

                // Which preview to draw depends on the PROFILE now, not
                // only on the slot's output type: an Extended slot shows
                // the controller's own body when PadForge ships one and
                // the generic schematic when it does not. Without this the
                // pane kept whatever the previous profile chose.
                ApplyViewMode();
            }
        }

        // ─────────────────────────────────────────────
        //  Extended configuration bar
        // ─────────────────────────────────────────────

        private bool _syncingExtendedConfig;

        /// <summary>
        /// Refreshes the Extended config bar when the active slot's
        /// <see cref="PadForge.ViewModels.ExtendedSlotConfig"/> mutates from
        /// outside the bar's own UI events — currently only the
        /// <c>ApplyProfile</c> path during profile switching. <c>OnDataContextChanged</c>
        /// and the <c>OutputType</c> PropertyChanged trigger already handle
        /// the slot-switch and type-switch cases, so we only need to react
        /// to the fields ApplyExtendedConfigs writes through (the full
        /// ExtendedSlotConfigData set: Customize, OemNameOverride,
        /// ProductString, the identity overrides, and ForceFeedbackEnabled).
        ///
        /// <para>The <see cref="_syncingExtendedConfig"/> guard short-circuits
        /// when SyncExtendedFields is mid-flight. SyncExtendedFields writes
        /// only to UI controls (no model writes), so PropertyChanged on the
        /// config instance shouldn't fire from inside it — but the guard is
        /// kept as a defensive belt-and-braces against any indirect path
        /// that might cycle back through SetProperty.</para>
        /// </summary>
        private void OnExtendedConfigBarPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_syncingExtendedConfig) return;

            if (e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.Customize)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.OemNameOverride)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.ProductString)
                // The counts are displayed from the config now, so the card
                // has to hear them change. Picking a preset seeds all four
                // through SyncExtendedConfigFromProfile, and without these the
                // boxes kept showing the previous preset's numbers (#395).
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.ThumbstickCount)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.TriggerCount)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.PovCount)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.ButtonCount)
                // The identity boxes read the config too. A profile switch
                // that carries another VID/PID wrote them after the counts,
                // and without these the boxes kept the outgoing ids, which a
                // later focus loss on the box wrote back over the incoming
                // profile's value (#395).
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.VendorId)
                || e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.ProductId))
            {
                SyncExtendedConfigBar();
                // TabTriggers gates on TriggerCount, and the count can change
                // with no OutputType or DataContext change behind it, so the
                // tab kept the outgoing layout's visibility.
                if (e.PropertyName == nameof(PadForge.ViewModels.ExtendedSlotConfig.TriggerCount))
                    SyncTabVisibility();
            }
        }

        private void SyncExtendedConfigBar()
        {
            if (DataContext is not PadViewModel vm) return;

            bool isExtended = vm.OutputType == Engine.VirtualControllerType.Extended;

            // The header's Preset shows for every slot that has an HIDMaestro
            // profile, an Extended slot among them: its card under the picture
            // holds what Customize sets and no picker of its own (#574).
            // Keyboard + Mouse rides the same chip (#408). It has no
            // HIDMaestro profile, so the chip was empty for it, but which
            // halves the slot drives is the same kind of choice as Xbox 360
            // against Elite. The chip carries two combos and shows one.
            bool isKbm = vm.OutputType == Engine.VirtualControllerType.KeyboardMouse;

            HMaestroProfileBar.Visibility = (vm.HasHMaestroProfileBar || isKbm)
                ? Visibility.Visible
                : Visibility.Collapsed;
            HMaestroProfileCombo.Visibility = isKbm ? Visibility.Collapsed : Visibility.Visible;
            KbmSurfacesCombo.Visibility = isKbm ? Visibility.Visible : Visibility.Collapsed;

            // The card shows by the view model (ShowExtendedCard). Its
            // boxes are filled for an Extended slot whether or not it shows.
            if (isExtended)
            {
                _syncingExtendedConfig = true;
                SyncExtendedFields(vm);
                _syncingExtendedConfig = false;
            }
        }

        private void SyncExtendedFields(PadViewModel vm)
        {
            if (vm?.ExtendedConfig == null) return;

            // Resolve the active HIDMaestro profile and drive every field in
            // the Extended config bar from its metadata. The profile IS the
            // VC's identity in v3 — all fields reflect it directly rather
            // than the v2 Extended per-slot overrides.
            var preset = PresetIdentity(vm);

            // ProductString is the OS-visible identity — written to the
            // device registry's iProduct, surfaced to joy.cpl and games via
            // IOCTL_HID_GET_STRING, and used as the Device Manager
            // FriendlyName fallback. HMProfile.Name is catalog-only (SDK
            // search + console). Populate the textbox from ProductString so
            // the value shown is what downstream consumers will see, with
            // Name as a fallback for profiles whose ProductString is unset.
            // Prefer a persisted per-slot ProductString (user-edited) if set;
            // otherwise seed from the active profile's catalog value so the
            // field always shows the OS-visible identity. Falls back to
            // profile.Name for catalog entries where ProductString is unset.
            string persistedProductString = vm.ExtendedConfig?.ProductString ?? string.Empty;
            ExtendedProductStringBox.Text = !string.IsNullOrEmpty(persistedProductString)
                ? persistedProductString
                : preset.Name;
            // Show the user's override when set (non-zero); otherwise display the
            // active profile's identity. Editing persists the override via
            // ExtendedOverride_Changed; 0 means "use the profile's value."
            int vidOverride = vm.ExtendedConfig?.VendorId ?? 0;
            int pidOverride = vm.ExtendedConfig?.ProductId ?? 0;
            ExtendedVidBox.Text = vidOverride > 0 ? $"0x{vidOverride:X4}"
                : (preset.Known ? $"0x{preset.VendorId:X4}" : string.Empty);
            ExtendedPidBox.Text = pidOverride > 0 ? $"0x{pidOverride:X4}"
                : (preset.Known ? $"0x{preset.ProductId:X4}" : string.Empty);
            ExtendedOemOverrideChk.IsChecked = vm.ExtendedConfig?.OemNameOverride == true;
            ExtendedCustomizeChk.IsChecked = vm.ExtendedConfig?.Customize == true;

            // The four count boxes read the SAME field their edits write,
            // which is the field Step 5 builds the virtual controller from
            // (InputService fills CustomControllerLayout straight out of
            // ExtendedConfig, unconditionally). They used to re-derive the
            // counts from the profile's HID descriptor whenever a profile
            // resolved, so a user who set 1 trigger and 24 buttons saw the
            // preset's 2 and 16 instead, and every re-sync (the OEM override
            // checkbox, the Customize checkbox, an edited product string)
            // put the preset's numbers back on screen (#395, @heinthanth).
            //
            // Two further things were wrong with reading the descriptor here.
            // It was a SECOND derivation of a rule PadViewModel already owns
            // in SyncExtendedConfigFromProfile, and a cruder one: it guessed
            // the stick and trigger split from AxisCount instead of reading
            // the profile's own StickCount and TriggerCount, and it knew
            // nothing about the Nintendo lettered-count or Valve wire-table
            // corrections. And the three identity fields above already do
            // the right thing, so one card had two rules.
            //
            // The descriptor still reaches these boxes. It reaches them the
            // way it reaches the controller: picking a preset seeds
            // ExtendedConfig through that one seeder, and this reads what the
            // seeder wrote.
            RawStickCountBox.Text = vm.ExtendedConfig.ThumbstickCount.ToString();
            ExtendedTriggerCountBox.Text = vm.ExtendedConfig.TriggerCount.ToString();
            RawPovCountBox.Text = vm.ExtendedConfig.PovCount.ToString();
            RawButtonCountBox.Text = vm.ExtendedConfig.ButtonCount.ToString();
        }

        /// <summary>The name and the IDs the slot's preset goes out under by
        /// itself, which the identity boxes show while the user has set none.
        /// Known is false while the preset is not in the picker's
        /// list.</summary>
        private static (bool Known, string Name, int VendorId, int ProductId) PresetIdentity(PadViewModel vm)
        {
            var profile = vm.AvailableProfiles?.FirstOrDefault(p =>
                string.Equals(p.Id, vm.ProfileId, System.StringComparison.OrdinalIgnoreCase));
            if (profile == null) return (false, string.Empty, 0, 0);
            return (true, !string.IsNullOrEmpty(profile.ProductString) ? profile.ProductString : profile.Name ?? string.Empty,
                profile.VendorId, profile.ProductId);
        }

        private void ExtendedOverride_Changed(object sender, RoutedEventArgs e)
        {
            // Persist the user-edited override fields to the slot's ExtendedConfig.
            // ProductString feeds HMOemNameOverride when OEM Name Override is active;
            // VID/PID feed HMProfileBuilder.Vid/.Pid at VC-create time (Customize-
            // gated). A VID/PID of 0 (empty or malformed entry) means "use the
            // active profile's value." A box that still shows the preset's own
            // value stores none: leaving it without typing used to keep the
            // value as the user's, and the next preset went out under it.
            if (_syncingExtendedConfig) return;
            if (DataContext is not PadViewModel vm || vm.ExtendedConfig == null) return;
            var preset = PresetIdentity(vm);
            if (sender == ExtendedProductStringBox)
                vm.ExtendedConfig.TakeProductString(ExtendedProductStringBox.Text ?? string.Empty, preset.Name);
            else if (sender == ExtendedVidBox)
                vm.ExtendedConfig.TakeVendorId(ParseHexId(ExtendedVidBox.Text), preset.VendorId);
            else if (sender == ExtendedPidBox)
                vm.ExtendedConfig.TakeProductId(ParseHexId(ExtendedPidBox.Text), preset.ProductId);
            // An entry that stores nothing changes nothing, so no change
            // fills the box again. It shows what is stored, as the count
            // boxes do after an entry.
            SyncExtendedConfigBar();
        }

        /// <summary>Parses a "0xVVVV" / "VVVV" hex VID/PID entry to 0..0xFFFF.
        /// Returns 0 ("use the active profile's value") for empty or malformed input.</summary>
        private static int ParseHexId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            string t = text.Trim();
            if (t.StartsWith("0x", System.StringComparison.OrdinalIgnoreCase))
                t = t.Substring(2);
            return int.TryParse(t, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int v)
                && v > 0 && v <= 0xFFFF ? v : 0;
        }

        private void ExtendedOverride_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ExtendedOverride_Changed(sender, e);
        }

        // ─────────────────────────────────────────────
        //  Groups' visibility on a change of the slot's devices
        // ─────────────────────────────────────────────

        /// <summary>Refreshes the groups' visibility when the slot's
        /// MappedDevices collection changes, as when the user assigns or
        /// unassigns devices on the Devices page.</summary>
        private void OnMappedDevicesChanged(object sender,
            System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            SyncTabVisibility();
        }

        // ─────────────────────────────────────────────
        //  Touchpad recorder dialog hooks
        // ─────────────────────────────────────────────

        private void OnRecordTouchpadGestureRequested(object sender, ViewModels.RecordTouchpadGestureArgs e)
        {
            try
            {
                var dlg = new TouchpadGestureRecorderDialog(e?.DeviceGuid ?? Guid.Empty,
                                                            e?.PadIndex ?? 0,
                                                            e?.DeviceName ?? string.Empty)
                {
                    Owner = System.Windows.Window.GetWindow(this),
                };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PadPage] Recorder dialog failed: {ex}");
            }
        }

        private void OnDeleteTouchpadGestureRequested(object sender, ViewModels.TouchpadCustomGestureItem item)
        {
            if (item == null || item.Source == null) return;
            InputService?.DeleteCustomTouchpadGesture(item.Source.Name);
        }

        // ─────────────────────────────────────────────
        //  Lighting group: the light settings' boxes, the preview and
        //  the key colors
        // ─────────────────────────────────────────────

        private void OnDeviceConfigChanged(object sender, PropertyChangedEventArgs e)
        {
            // Marshal before the first interface touch, not inside the methods
            // below. The forwarder raises on whatever thread wrote the config,
            // and the poll thread writes it for macro lightbar actions. Only the
            // preview sync carried the bounce, while the hex branches read focus
            // and write text ahead of it, so a poll-thread write landing on one
            // of those cases would throw before the guard was reached.
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnDeviceConfigChanged(sender, e)));
                return;
            }

            // Keep the HEX textboxes live-synced with the RGB sliders.
            // Skip the refresh while the user is mid-edit in the textbox
            // itself — *_Apply is what's writing the properties at that
            // moment, and overwriting Text would fight the caret position.
            switch (e.PropertyName)
            {
                case nameof(ViewModels.DeviceSlotConfig.LightbarRed):
                case nameof(ViewModels.DeviceSlotConfig.LightbarGreen):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBlue):
                    if (LightbarHexBox != null && !LightbarHexBox.IsKeyboardFocusWithin)
                        SyncLightbarHexBox();
                    SyncLightbarPreview();
                    break;
                // Preview retune set: mode, the shared period (Breathing /
                // Rainbow / ColorCycle / AudioPulseRainbow / Strobe cadence),
                // Rainbow brightness, and the Battery endpoint colors. Slider
                // drags land here so the running animation retimes live.
                case nameof(ViewModels.DeviceSlotConfig.LightbarMode):
                    SyncScreenColorStatus();
                    SyncLightbarPreview();
                    break;
                case nameof(ViewModels.DeviceSlotConfig.ScreenColorDisplay):
                    SyncScreenColorStatus();
                    break;
                case nameof(ViewModels.DeviceSlotConfig.LightbarPeriodMs):
                case nameof(ViewModels.DeviceSlotConfig.LightbarRainbowBrightness):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryLowR):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryLowG):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryLowB):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryHighR):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryHighG):
                case nameof(ViewModels.DeviceSlotConfig.LightbarBatteryHighB):
                    SyncLightbarPreview();
                    break;
                case nameof(ViewModels.DeviceSlotConfig.AudioLowR):
                case nameof(ViewModels.DeviceSlotConfig.AudioLowG):
                case nameof(ViewModels.DeviceSlotConfig.AudioLowB):
                    if (AudioLowHexBox != null && !AudioLowHexBox.IsKeyboardFocusWithin)
                        SyncOneAudioHex(AudioLowHexBox, "Low");
                    break;
                case nameof(ViewModels.DeviceSlotConfig.AudioMidR):
                case nameof(ViewModels.DeviceSlotConfig.AudioMidG):
                case nameof(ViewModels.DeviceSlotConfig.AudioMidB):
                    if (AudioMidHexBox != null && !AudioMidHexBox.IsKeyboardFocusWithin)
                        SyncOneAudioHex(AudioMidHexBox, "Mid");
                    break;
                case nameof(ViewModels.DeviceSlotConfig.AudioHighR):
                case nameof(ViewModels.DeviceSlotConfig.AudioHighG):
                case nameof(ViewModels.DeviceSlotConfig.AudioHighB):
                    if (AudioHighHexBox != null && !AudioHighHexBox.IsKeyboardFocusWithin)
                        SyncOneAudioHex(AudioHighHexBox, "High");
                    break;
                // The route line follows the switch even where no claim
                // changes, a device offline or asleep, and names the hold
                // this controller asks for.
                case nameof(ViewModels.DeviceSlotConfig.PeripheralLightingEnabled):
                case nameof(ViewModels.DeviceSlotConfig.PeripheralClaimLevel):
                    SyncTabVisibility();
                    break;
                // Palette items (LightbarPaletteEntry) carry their own
                // PropertyChanged via the ObservableCollection wiring in
                // DeviceSlotConfig; their TextBoxes bind directly
                // to entry.Hex with UpdateSourceTrigger=LostFocus, so no
                // explicit sync case is needed here.
            }
        }

        // ── Audio threshold HEX boxes — generic Tag-based handlers ──
        // Each TextBox in the XAML carries Tag="Low" / "Mid" / "High"
        // identifying which color triplet it edits. One set of handlers
        // covers all three; logic mirrors LightbarHexBox_Apply.

        private void SyncAudioHexBoxes()
        {
            SyncOneAudioHex(AudioLowHexBox, "Low");
            SyncOneAudioHex(AudioMidHexBox, "Mid");
            SyncOneAudioHex(AudioHighHexBox, "High");
        }

        private void SyncOneAudioHex(System.Windows.Controls.TextBox box, string tag)
        {
            if (box == null) return;
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;
            var (r, g, b) = ReadAudioRgb(vm.DeviceConfig, tag);
            box.Text = $"{r:X2}{g:X2}{b:X2}";
        }

        private static (byte r, byte g, byte b) ReadAudioRgb(
            ViewModels.DeviceSlotConfig cfg, string tag) => tag switch
        {
            "Low"  => (cfg.AudioLowR,  cfg.AudioLowG,  cfg.AudioLowB),
            "Mid"  => (cfg.AudioMidR,  cfg.AudioMidG,  cfg.AudioMidB),
            "High" => (cfg.AudioHighR, cfg.AudioHighG, cfg.AudioHighB),
            _ => (0, 0, 0),
        };

        private static void WriteAudioRgb(
            ViewModels.DeviceSlotConfig cfg, string tag, byte r, byte g, byte b)
        {
            switch (tag)
            {
                case "Low":  cfg.AudioLowR  = r; cfg.AudioLowG  = g; cfg.AudioLowB  = b; break;
                case "Mid":  cfg.AudioMidR  = r; cfg.AudioMidG  = g; cfg.AudioMidB  = b; break;
                case "High": cfg.AudioHighR = r; cfg.AudioHighG = g; cfg.AudioHighB = b; break;
            }
        }

        private void AudioHexBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox box)
                AudioHexBox_Apply(box);
        }

        private void AudioHexBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox box)
                AudioHexBox_Apply(box);
        }

        private void AudioHexBox_Apply(System.Windows.Controls.TextBox box)
        {
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;
            string tag = box.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;

            string text = (box.Text ?? string.Empty).Trim();
            if (text.StartsWith("#")) text = text.Substring(1);

            if (text.Length == 6
                && byte.TryParse(text.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(text.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(text.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte b))
            {
                WriteAudioRgb(vm.DeviceConfig, tag, r, g, b);
            }

            SyncOneAudioHex(box, tag);
        }

        /// <summary>Populates the HEX textbox from the current
        /// DeviceConfig RGB. Called from DataContextChanged so
        /// switching slots loads the right value, and from
        /// PadPage_Loaded for the initial paint.</summary>
        private void SyncLightbarHexBox()
        {
            if (LightbarHexBox == null) return;
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;
            LightbarHexBox.Text = $"{vm.DeviceConfig.LightbarRed:X2}{vm.DeviceConfig.LightbarGreen:X2}{vm.DeviceConfig.LightbarBlue:X2}";
        }

        /// <summary>Re-points the BatteryText subscription at the
        /// currently selected mapped device so the lightbar preview's
        /// Battery mode tracks the slow-lane percent refresh (#167).
        /// Called from OnDataContextChanged and on every
        /// SelectedMappedDevice change.</summary>
        private void ResubscribeSelectedDeviceInfo()
        {
            if (_currentSelectedDeviceInfo != null)
                _currentSelectedDeviceInfo.PropertyChanged -= OnSelectedDeviceInfoChanged;
            _currentSelectedDeviceInfo = _currentPadVm?.SelectedMappedDevice;
            if (_currentSelectedDeviceInfo != null)
                _currentSelectedDeviceInfo.PropertyChanged += OnSelectedDeviceInfoChanged;
        }

        private void OnSelectedDeviceInfoChanged(object sender, PropertyChangedEventArgs e)
        {
            // Only Battery mode consumes device telemetry; the mode gate
            // keeps a battery tick from restarting other modes' animation
            // clocks.
            if (e.PropertyName == nameof(PadViewModel.MappedDeviceInfo.BatteryText)
                && _currentPadVm?.DeviceConfig?.LightbarMode == ViewModels.LightbarMode.Battery)
                SyncLightbarPreview();
        }

        /// <summary>Builds the lightbar preview scene for one Sony family
        /// out of the project's real 2D controller art (#175): the
        /// Gamepad-Asset-Pack base composite at native resolution inside
        /// the LightbarPreviewHost Viewbox, the triggers and stick caps it
        /// leaves out (AddLightbarRestParts), plus one Rectangle per lightbar
        /// element whose OpacityMask is the pack's own strip PNG, so the
        /// lit shape is the art's shape (the DS4 front strip's alpha fades
        /// at both ends exactly like the baked art). Strip rectangles use
        /// positions measured by alpha-masked template matching against
        /// the pack's baked composites: DualSense ring 411,189 647x293
        /// (mask is native-size), DS4 front 510,228 446x5 and rear
        /// 495,111 474x28 (both stretched: the baked art is larger than
        /// the strip PNGs, drawing them at native size would undershoot
        /// the lit area). All rectangles share one Fill brush and sit in
        /// one subgroup carrying the bloom DropShadowEffect, so
        /// SyncLightbarPreview drives color on the brush and intensity on
        /// the group exactly as it drove the old hand-drawn arc. Bitmaps
        /// load once per family into static fields (EmbeddedBitmaps,
        /// the g.resources idiom shared with ControllerModel2DView).</summary>
        private void BuildLightbarPreview(bool isDs4)
        {
            if (LightbarPreviewHost == null) return;

            if (isDs4)
            {
                _lightbarDs4Base ??= EmbeddedBitmaps.Load(Models2D.DS4Layout.BasePath);
                _lightbarDs4FrontMask ??= EmbeddedBitmaps.Load("2DModels/DS4/DS4_Lightbar_Front.png");
                _lightbarDs4RearMask ??= EmbeddedBitmaps.Load("2DModels/DS4/DS4_Lightbar_Rear.png");
            }
            else
            {
                _lightbarDs5Base ??= EmbeddedBitmaps.Load(Models2D.DualSenseLayout.BasePath);
                _lightbarDs5Mask ??= EmbeddedBitmaps.Load("2DModels/DualSense/DualSense_Lightbar.png");
            }

            double baseW = isDs4 ? Models2D.DS4Layout.BaseWidth : Models2D.DualSenseLayout.BaseWidth;
            double baseH = isDs4 ? Models2D.DS4Layout.BaseHeight : Models2D.DualSenseLayout.BaseHeight;

            var scene = new Canvas { Width = baseW, Height = baseH };
            var baseImg = new PadForge.Controls.DecorativeImage
            {
                Source = isDs4 ? _lightbarDs4Base : _lightbarDs5Base,
                Width = baseW,
                Height = baseH,
                Stretch = Stretch.Fill,
            };
            Canvas.SetLeft(baseImg, 0);
            Canvas.SetTop(baseImg, 0);
            Panel.SetZIndex(baseImg, 1);
            scene.Children.Add(baseImg);
            AddLightbarRestParts(scene, isDs4);

            // Seed fill: the cold Off blue, frozen. SyncLightbarPreview
            // replaces it on the first pass right after this build.
            var seed = new SolidColorBrush(Color.FromRgb(0x58, 0xB6, 0xE4));
            seed.Freeze();
            _lightbarFill = seed;

            // Bloom radius is in native-canvas units under the Viewbox, so
            // it shrinks with the art (the 1467-wide canvas shows at 260).
            // The old arc used 14 at 180 wide shown 1:1; a straight ratio
            // match would be ~114 here, an oversized blur kernel for a
            // strip that no longer needs the halo to carry its shape. 48
            // (~3.5x the old value, roughly 8 on-screen pixels) keeps a
            // visible glow at a sane kernel size.
            _lightbarBloom = new System.Windows.Media.Effects.DropShadowEffect
            {
                ShadowDepth = 0,
                BlurRadius = 48,
                Opacity = 0.55,
                Color = Color.FromRgb(0x58, 0xB6, 0xE4),
            };
            _lightbarLitGroup = new Canvas { Effect = _lightbarBloom };

            _lightbarRects = isDs4
                ? new[]
                {
                    MakeLitRect(_lightbarDs4FrontMask, 510, 228, 446, 5),
                    MakeLitRect(_lightbarDs4RearMask, 495, 111, 474, 28),
                }
                : new[] { MakeLitRect(_lightbarDs5Mask, 411, 189, 647, 293) };
            foreach (var rect in _lightbarRects)
                _lightbarLitGroup.Children.Add(rect);
            Panel.SetZIndex(_lightbarLitGroup, 3);
            scene.Children.Add(_lightbarLitGroup);

            LightbarPreviewHost.Children.Clear();
            LightbarPreviewHost.Children.Add(scene);
            _lightbarBuiltFamilyIsDs4 = isDs4;
        }

        /// <summary>Adds the parts of the controller the base art leaves out,
        /// as the Mappings picture draws them in 2D at rest
        /// (ControllerModel2DView.BuildModel): the L2 and R2 trigger
        /// silhouettes behind the body (z 0, the body at z 1 covers their
        /// lower edge) and the stick caps in front of it (z 2). They stay
        /// still: this picture shows the lightbar, not the input. The lit
        /// strips go above them all.</summary>
        internal static void AddLightbarRestParts(Canvas scene, bool isDs4)
        {
            var overlays = isDs4 ? Models2D.DS4Layout.Overlays : Models2D.DualSenseLayout.Overlays;
            string folder = isDs4 ? "DS4" : "DualSense";
            foreach (var ov in overlays)
            {
                if (ov.ElementType is not (Models2D.OverlayElementType.TriggerBase or Models2D.OverlayElementType.StickRing))
                    continue;
                // A missing bitmap leaves the part empty, the soft degradation
                // the strips and the 2D view use.
                var part = new PadForge.Controls.DecorativeImage
                {
                    Source = EmbeddedBitmaps.Load($"2DModels/{folder}/{ov.ImageFile}"),
                    Width = ov.Width,
                    Height = ov.Height,
                    Stretch = Stretch.Fill,
                };
                Canvas.SetLeft(part, ov.X);
                Canvas.SetTop(part, ov.Y);
                Panel.SetZIndex(part, ov.ElementType == Models2D.OverlayElementType.TriggerBase ? 0 : 2);
                scene.Children.Add(part);
            }
        }

        private System.Windows.Shapes.Rectangle MakeLitRect(
            System.Windows.Media.Imaging.BitmapImage mask, double x, double y, double w, double h)
        {
            // A missing mask bitmap leaves the brush imageless (the strip
            // simply stays dark), the same soft degradation the 2D overlay
            // rig uses for absent resources.
            var maskBrush = new ImageBrush(mask) { Stretch = Stretch.Fill };
            maskBrush.Freeze();
            var rect = new System.Windows.Shapes.Rectangle
            {
                Width = w,
                Height = h,
                Fill = _lightbarFill,
                OpacityMask = maskBrush,
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            return rect;
        }

        /// <summary>Drives the lightbar preview strips so they mirror the
        /// physical bar's behavior over time (#175, user report
        /// 2026-07-05) instead of representing modes spatially. Every
        /// sync first clears the animations the previous mode started,
        /// then rebuilds from the active config: Breathing breathes the
        /// lit group's opacity, Rainbow / ColorCycle / AudioPulseRainbow
        /// loop a hue wheel through the shared fill and bloom, Strobe
        /// blinks, Battery holds the synthesizer's low-to-high lerp at
        /// the selected device's live percent, Off drops the strips to
        /// cold blue at low opacity (game writes win). Timings consume
        /// LightbarPeriodMs exactly as Ds5EffectSynthesizer does (one
        /// full cycle per period). All motion is code-driven
        /// BeginAnimation on the element / the DropShadowEffect (the
        /// MainWindow mini-card heat-ring pattern); nothing animates
        /// from style triggers. Reduced motion
        /// (SystemParameters.ClientAreaAnimation false) holds static
        /// presentations: Breathing at 0.6 opacity, Rainbow at the
        /// configured color, Strobe solid. Audio modes keep the static
        /// cold-to-color gradient because the live audio peak lives on
        /// UserEffectsDispatcher's polling thread and is not reachable
        /// from the view layer.</summary>
        private void SyncLightbarPreview()
        {
            // Macro lightbar actions mutate the per-device config from the
            // polling thread (InputManager Step 4b slot fan-out), and the
            // ActiveDeviceConfigPropertyChanged forwarder raises on the
            // calling thread. DP access and BeginAnimation require the UI
            // thread, so bounce over instead of throwing.
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(SyncLightbarPreview));
                return;
            }
            // Not built yet: the selected device has no lightbar (tab is
            // hidden) or SyncTabVisibility has not run for this family.
            if (_lightbarLitGroup == null || _lightbarBloom == null || _lightbarRects == null) return;
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;
            var cfg = vm.DeviceConfig;
            var baseColor = Color.FromRgb(cfg.LightbarRed, cfg.LightbarGreen, cfg.LightbarBlue);

            // Wipe prior animations first so every mode starts from local
            // values: lit-group opacity (Breathing / Strobe), bloom color
            // (rainbow lockstep), and the outgoing fill's color loop.
            // Frozen brushes can't carry clocks, so only a live brush is
            // cleared.
            _lightbarLitGroup.BeginAnimation(UIElement.OpacityProperty, null);
            _lightbarBloom.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.ColorProperty, null);
            if (_lightbarFill is SolidColorBrush prevFill && !prevFill.IsFrozen)
                prevFill.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _lightbarLitGroup.Opacity = 1.0;

            bool motion = SystemParameters.ClientAreaAnimation;
            // Same floor as Ds5EffectSynthesizer.ComputeLightbarColor: one
            // full Breathing / hue-rotation / Strobe cycle per period.
            int periodMs = Math.Max(cfg.LightbarPeriodMs, 250);
            // Phase-lock every loop to a wall-clock grid (the mini-card heat
            // ring pattern in MainWindow): RGB / period slider drags re-run
            // this sync on every tick, and without the negative BeginTime
            // each restart would snap the loop back to cycle start, pinning
            // Breathing at its trough and Strobe on solid for the whole
            // drag. The engine keys its phase off its own timer, so only
            // the rate matches the physical bar, not the absolute phase.
            var phaseLock = TimeSpan.FromMilliseconds(
                -(DateTime.UtcNow.TimeOfDay.TotalMilliseconds % periodMs));

            Brush fill;
            bool fillAnimated = false;
            Color bloomColor = baseColor;
            switch (cfg.LightbarMode)
            {
                case ViewModels.LightbarMode.PlayerNumber:
                {
                    // #191 default: the idle floor. Preview the Sony
                    // player color the hardware shows while no game has the
                    // light. A game's color takes its place for as long as
                    // Keep the Game's Color says. For a device feeding
                    // several virtual controllers the player color is the
                    // identity winner's (smallest displayed number), not this
                    // slot's own; fall back to the slot number when no
                    // device is selected. The firmware table runs dim on
                    // purpose (0x40 peak channel), so normalize to full
                    // brightness here so the hue reads on screen the way
                    // the physical bar's glow does.
                    Guid selGuid = vm.SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;
                    int player = SettingsManager.SlotOrders.GetIdentityPlayerNumber(selGuid);
                    if (player <= 0)
                        player = SettingsManager.SlotOrders.GetGlobalSlotNumber(vm.PadIndex);
                    // Same documented fallback the physical writers carry
                    // (UserEffectsDispatcher / the pass-through dispatcher):
                    // a slot absent from every order list identifies as its
                    // own index, and the preview must match the bar.
                    if (player <= 0)
                        player = vm.PadIndex + 1;
                    var (pr, pg, pb) = PlayerIdentityDefaults.ColorFor(player);
                    int peak = Math.Max(pr, Math.Max(pg, pb));
                    Color pc = peak > 0
                        ? Color.FromRgb(
                            (byte)(pr * 0xFF / peak),
                            (byte)(pg * 0xFF / peak),
                            (byte)(pb * 0xFF / peak))
                        : Color.FromRgb(0x58, 0xB6, 0xE4);
                    fill = new SolidColorBrush(pc);
                    bloomColor = pc;
                    break;
                }

                case ViewModels.LightbarMode.Off:
                    // Deliberate hard-off (stealth): PadForge authors
                    // black every dispatch, so the strips go dark. A
                    // whisper of steel at low opacity keeps the strip
                    // geometry findable against the shell art; the bloom
                    // dims with the group because Opacity applies to the
                    // element's composite, effect output included.
                    fill = new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x33));
                    bloomColor = Color.FromRgb(0x2A, 0x2E, 0x33);
                    _lightbarLitGroup.Opacity = 0.25;
                    break;

                case ViewModels.LightbarMode.Breathing:
                    fill = new SolidColorBrush(baseColor);
                    if (motion)
                    {
                        // Engine: triangle envelope 0 -> 1 -> 0 across one
                        // period. AutoReverse doubles the effective length,
                        // so one leg is half the period. Floor 0.15 keeps
                        // the strips findable at the trough.
                        var breathe = new DoubleAnimation(0.15, 1.0,
                            new Duration(TimeSpan.FromMilliseconds(periodMs / 2.0)))
                        {
                            AutoReverse = true,
                            RepeatBehavior = RepeatBehavior.Forever,
                            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                            BeginTime = phaseLock, // AutoReverse pair = periodMs
                        };
                        _lightbarLitGroup.BeginAnimation(UIElement.OpacityProperty, breathe);
                    }
                    else
                    {
                        _lightbarLitGroup.Opacity = 0.6;
                    }
                    break;

                case ViewModels.LightbarMode.Rainbow:
                case ViewModels.LightbarMode.ColorCycle:
                case ViewModels.LightbarMode.AudioPulseRainbow:
                    if (motion)
                    {
                        // One full hue rotation per period, the same
                        // R->Y->G->C->B->M wheel the synthesizer walks via
                        // HsvToRgb(phase * 360). Rainbow additionally scales
                        // by the brightness slider (the engine's only Rainbow
                        // dimmer). ColorCycle previews the wheel rather than
                        // the user palette (single-color fill at the
                        // matching traversal period). AudioPulseRainbow shows
                        // the hue rotation without the audio-peak modulation
                        // (the peak is not reachable here).
                        double v = cfg.LightbarMode == ViewModels.LightbarMode.Rainbow
                            ? Math.Clamp(cfg.LightbarRainbowBrightness / 100.0, 0.0, 1.0)
                            : 1.0;
                        Color Hue(byte r, byte g, byte b) => Color.FromRgb(
                            (byte)Math.Round(r * v),
                            (byte)Math.Round(g * v),
                            (byte)Math.Round(b * v));
                        Color[] wheel =
                        {
                            Hue(0xFF, 0x00, 0x00), Hue(0xFF, 0xFF, 0x00),
                            Hue(0x00, 0xFF, 0x00), Hue(0x00, 0xFF, 0xFF),
                            Hue(0x00, 0x00, 0xFF), Hue(0xFF, 0x00, 0xFF),
                            Hue(0xFF, 0x00, 0x00),
                        };
                        var loop = new ColorAnimationUsingKeyFrames
                        {
                            Duration = new Duration(TimeSpan.FromMilliseconds(periodMs)),
                            RepeatBehavior = RepeatBehavior.Forever,
                            BeginTime = phaseLock,
                        };
                        for (int i = 0; i < wheel.Length; i++)
                            loop.KeyFrames.Add(new LinearColorKeyFrame(
                                wheel[i], KeyTime.FromPercent(i / 6.0)));
                        // Animated brush: must NOT be frozen (a frozen brush
                        // rejects BeginAnimation). One shared brush fills
                        // every strip, so one clock drives them all.
                        var animated = new SolidColorBrush(wheel[0]);
                        animated.BeginAnimation(SolidColorBrush.ColorProperty, loop);
                        // Bloom follows in lockstep: code-driven
                        // BeginAnimation on the effect, the approved shape
                        // (mini-card heat ring). Both clocks are created in
                        // the same pass so they tick together.
                        _lightbarBloom.BeginAnimation(
                            System.Windows.Media.Effects.DropShadowEffect.ColorProperty, loop);
                        fill = animated;
                        fillAnimated = true;
                        bloomColor = wheel[0]; // local value under the loop
                    }
                    else
                    {
                        // Reduced motion: hold the configured color.
                        fill = new SolidColorBrush(baseColor);
                    }
                    break;

                case ViewModels.LightbarMode.Strobe:
                    // Engine: square wave at LightbarPeriodMs cadence, first
                    // half of the period on, second half off. Reduced motion
                    // holds the on phase (solid).
                    fill = new SolidColorBrush(baseColor);
                    if (motion)
                    {
                        var blink = new DoubleAnimationUsingKeyFrames
                        {
                            Duration = new Duration(TimeSpan.FromMilliseconds(periodMs)),
                            RepeatBehavior = RepeatBehavior.Forever,
                            BeginTime = phaseLock,
                        };
                        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
                        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(0.5)));
                        _lightbarLitGroup.BeginAnimation(UIElement.OpacityProperty, blink);
                    }
                    break;

                case ViewModels.LightbarMode.Battery:
                {
                    // Mirror the synthesizer's Battery lerp: configured Low ->
                    // High colors at the selected device's live percent
                    // (BatteryText, #167 slow lane, "78%" shape). Unknown or
                    // absent battery mirrors SlotBatteryPercentProvider's
                    // default of 100 (full) so the bar shows the high-charge
                    // color rather than empty red.
                    double t = 1.0;
                    string txt = vm.SelectedMappedDevice?.BatteryText;
                    if (!string.IsNullOrEmpty(txt))
                    {
                        int cut = txt.IndexOf('%');
                        if (cut > 0 && int.TryParse(txt.Substring(0, cut),
                                System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out int pct))
                            t = Math.Clamp(pct, 0, 100) / 100.0;
                    }
                    var mix = Color.FromRgb(
                        (byte)Math.Round(cfg.LightbarBatteryLowR + (cfg.LightbarBatteryHighR - cfg.LightbarBatteryLowR) * t),
                        (byte)Math.Round(cfg.LightbarBatteryLowG + (cfg.LightbarBatteryHighG - cfg.LightbarBatteryLowG) * t),
                        (byte)Math.Round(cfg.LightbarBatteryLowB + (cfg.LightbarBatteryHighB - cfg.LightbarBatteryLowB) * t));
                    fill = new SolidColorBrush(mix);
                    bloomColor = mix;
                    break;
                }

                case ViewModels.LightbarMode.ScreenColor:
                    // A preview reads nothing, so it never keeps a capture
                    // running: a cold-to-warm wash stands for the screen.
                    fill = new LinearGradientBrush(
                        Color.FromRgb(0x58, 0xB6, 0xE4), Color.FromRgb(0xE4, 0x8A, 0x58), 0);
                    break;

                case ViewModels.LightbarMode.AudioPulse:
                case ViewModels.LightbarMode.AudioPulseRandom:
                case ViewModels.LightbarMode.AudioThresholds:
                case ViewModels.LightbarMode.AudioGradient:
                case ViewModels.LightbarMode.AudioCrossFade:
                    // Live audio is not reachable in the view layer (the peak
                    // lives on UserEffectsDispatcher's polling thread), so
                    // audio modes keep the static cold-to-color gradient.
                    fill = new LinearGradientBrush(
                        Color.FromRgb(0x58, 0xB6, 0xE4), baseColor, 0);
                    break;

                default:
                    // Static, the legacy InputReactive family, and anything
                    // new: solid configured color, no animation.
                    fill = new SolidColorBrush(baseColor);
                    break;
            }

            // Single-writer discipline: this method owns Fill. Every strip
            // shares the one brush (solid or the audio gradient alike).
            if (!fillAnimated && fill.CanFreeze) fill.Freeze();
            foreach (var rect in _lightbarRects)
                rect.Fill = fill;
            _lightbarFill = fill;
            _lightbarBloom.Color = bloomColor;
        }

        /// <summary>
        /// The Key Colors card (#557): shown for a lit device whose path
        /// knows its lights one by one, and attached, as the Lightbar card
        /// is bound, to the device's config for this controller, with its
        /// lights and the slot's shift layers. A device asleep or unplugged
        /// has no lights to draw, so the card waits for it, and the colors
        /// stay saved.
        /// </summary>
        private void SyncKeyColorsCard(PadForge.Engine.Data.UserDevice row)
        {
            if (KeyColorsCard == null || DataContext is not PadViewModel vm) return;
            var map = row == null ? null
                : PadForge.Common.Input.Peripherals.PeripheralLightMaps.ForRow(
                    PadForge.Common.Input.Peripherals.PeripheralOutputs.Links.For(row.InstanceGuid), out _);
            if (map == null)
            {
                vm.KeyColors.Detach();
                KeyColorsCard.Visibility = Visibility.Collapsed;
                return;
            }
            vm.KeyColors.Attach(vm.DeviceConfig, map, vm.LayerTabs);
            KeyColorsCard.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// The LED Strips card (#557): shown for a lit device with strips only
        /// its user can size, attached as the Key Colors card is. A strip with
        /// no count can be a single light, which shows no Key Colors card, so
        /// this card does not wait for one.
        /// </summary>
        private void SyncLedStripsCard(PadForge.Engine.Data.UserDevice row)
        {
            if (LedStripsCard == null || DataContext is not PadViewModel vm) return;
            var map = row == null ? null
                : PadForge.Common.Input.Peripherals.PeripheralLightMaps.WithStrips(
                    PadForge.Common.Input.Peripherals.PeripheralOutputs.Links.For(row.InstanceGuid)?.Lighting);
            if (map == null)
            {
                vm.LedStrips.Detach();
                LedStripsCard.Visibility = Visibility.Collapsed;
                return;
            }
            vm.LedStrips.Attach(vm.DeviceConfig, map);
            LedStripsCard.Visibility = Visibility.Visible;
        }

        /// <summary>A layer chip on the Key Colors card picks the layer
        /// being colored, as a layer chip in Buttons picks the layer being
        /// mapped (ShiftLayerTab_Click).</summary>
        private void KeyColorLayer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string mask } && DataContext is PadViewModel vm)
                vm.KeyColors.SelectedLayerMask = mask;
        }

        /// <summary>A Key Colors swatch: the color the selection takes,
        /// given to it at once. Tag carries RRGGBB, as on the Lightbar
        /// card's swatches.</summary>
        private void KeyColorSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string hex } && DataContext is PadViewModel vm)
                vm.KeyColors.PaintHex = hex;
        }

        /// <summary>Enter applies a Key Colors hex box, as it does the
        /// Lightbar card's (LightbarHexBox_KeyDown). Leaving the box
        /// applies it through its binding.</summary>
        private void KeyColorsHexBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox box)
                BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
        }

        // ─────────────────────────────────────────────
        //  Lighting group: hex color entry
        // ─────────────────────────────────────────────

        /// <summary>Parses a HEX color string (with or without leading #)
        /// and writes the components back into DeviceConfig. The
        /// per-channel sliders auto-update via their TwoWay bindings on
        /// the same observable properties, so no extra UI poke is needed.
        /// Invalid input is silently ignored. The textbox is restored
        /// to the current canonical RGB hex on next focus loss.</summary>
        private void LightbarHexBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                LightbarHexBox_Apply();
        }

        private void LightbarHexBox_LostFocus(object sender, RoutedEventArgs e)
        {
            LightbarHexBox_Apply();
        }

        private void LightbarHexBox_Apply()
        {
            if (LightbarHexBox == null) return;
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;

            string text = (LightbarHexBox.Text ?? string.Empty).Trim();
            if (text.StartsWith("#")) text = text.Substring(1);

            if (text.Length == 6
                && byte.TryParse(text.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(text.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(text.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte b))
            {
                vm.DeviceConfig.LightbarRed = r;
                vm.DeviceConfig.LightbarGreen = g;
                vm.DeviceConfig.LightbarBlue = b;
            }

            // Always reformat the textbox to canonical RRGGBB. Catches
            // both successful parse (echo back normalized form) and
            // failed parse (revert to current truth).
            LightbarHexBox.Text = $"{vm.DeviceConfig.LightbarRed:X2}{vm.DeviceConfig.LightbarGreen:X2}{vm.DeviceConfig.LightbarBlue:X2}";
        }

        /// <summary>Preset swatch row in the Lighting group (#175
        /// competitor item 6). Tag carries RRGGBB. Write-through hits
        /// the same LightbarRed/Green/Blue trio the sliders and picker
        /// bind, so the lightbar preview, SV picker, and per-channel
        /// rows all follow on their own. The hex box is code-behind
        /// synced (not value-bound), so re-sync it explicitly, same
        /// contract as LightbarHexBox_Apply.</summary>
        private void LightbarSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not string hex) return;
            if (DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;

            if (hex.Length == 6
                && byte.TryParse(hex.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(hex.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(hex.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte b))
            {
                vm.DeviceConfig.LightbarRed = r;
                vm.DeviceConfig.LightbarGreen = g;
                vm.DeviceConfig.LightbarBlue = b;
                SyncLightbarHexBox();
            }
        }

        // ─────────────────────────────────────────────
        //  Extended configuration fields, the preset and mapping
        //  pickers' arrow keys, and the Extended slot's import and clone
        // ─────────────────────────────────────────────

        private void ExtendedOemOverride_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingExtendedConfig) return;
            if (DataContext is not PadViewModel vm || vm.ExtendedConfig == null) return;
            vm.ExtendedConfig.OemNameOverride = ExtendedOemOverrideChk.IsChecked == true;
        }

        private void ExtendedCustomize_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingExtendedConfig) return;
            if (DataContext is not PadViewModel vm || vm.ExtendedConfig == null) return;
            vm.ExtendedConfig.Customize = ExtendedCustomizeChk.IsChecked == true;
        }

        private void ExtendedResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm || vm.ExtendedConfig == null) return;

            // Resolve the active catalog profile. Every override field below
            // is snapped back to that profile's declared value — the user
            // gets a clean slate matching what HIDMaestro would build if
            // Customize were turned off.
            var profile = vm.AvailableProfiles?.FirstOrDefault(p =>
                string.Equals(p.Id, vm.ProfileId, System.StringComparison.OrdinalIgnoreCase));
            if (profile == null) return;

            // Write the config first (fires property-changed → persist +
            // triggers Pass 1 destroy/rebuild when Customize is active and
            // the values differ from the applied snapshot). _syncingExtendedConfig
            // blocks the nested SyncExtendedFields call from re-firing these
            // setters through the textbox LostFocus path.
            _syncingExtendedConfig = true;
            try
            {
                // No name of the user's is left, so the card shows the
                // preset's and the next preset brings its own.
                vm.ExtendedConfig.ProductString = string.Empty;
                // The counts come from the ONE seeder, which reads the
                // profile's own StickCount and TriggerCount and applies the
                // Nintendo and Valve corrections. Deriving them here from
                // AxisCount put different numbers in the config than picking
                // the same preset does, on exactly the profiles that need
                // the corrections most (#395).
                vm.SyncExtendedConfigFromProfile();
                vm.ExtendedConfig.OemNameOverride = false;
                // VID / PID are override fields too, and the handler's own
                // comment promises every one of them is snapped back. Left
                // set, a reset produced a "default" config still wearing the
                // previous device's identity, which is exactly what
                // ExtendedSlotConfig's own reset helper zeroes (round 34).
                vm.ExtendedConfig.VendorId = 0;
                vm.ExtendedConfig.ProductId = 0;
            }
            finally { _syncingExtendedConfig = false; }

            // Refresh the UI from the freshly-reset config so the textboxes
            // and checkbox reflect the new state.
            SyncExtendedFields(vm);
        }

        /// <summary>
        /// Swallow arrow keys when the preset dropdown is closed. Without this,
        /// the ComboBox handles Up/Down/Left/Right to cycle selections even
        /// with focus held implicitly, which collides with keyboard keys a
        /// user has mapped as input source — pressing Up to drive their
        /// virtual controller would also cycle the preset dropdown.
        /// When the dropdown IS open, arrow keys pass through as normal so
        /// explicit navigation of the list still works.
        /// </summary>
        private void ProfileCombo_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not ComboBox cb || cb.IsDropDownOpen) return;
            if (e.Key == Key.Up || e.Key == Key.Down
                || e.Key == Key.Left || e.Key == Key.Right
                || e.Key == Key.PageUp || e.Key == Key.PageDown
                || e.Key == Key.Home || e.Key == Key.End)
            {
                e.Handled = true;
            }
        }

        /// <summary>A Preview in the Source picker's mouse group (#600): pins
        /// the entry's family, with the line the picker belongs to and the
        /// page's slot, so the preview runs that line's own settings where it
        /// reads the same input. The picker is the one that holds the entry's
        /// row.</summary>
        private void MousePreview_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement button || button.DataContext is not InputChoice choice) return;
            DependencyObject at = button;
            while (at != null && at is not ComboBoxItem) at = VisualTreeHelper.GetParent(at);
            var picker = at is ComboBoxItem item ? ItemsControl.ItemsControlFromItemContainer(item) : null;
            MouseFamilyPreview.Instance.PinCommand.Execute(new object[]
            {
                choice, picker?.DataContext, (DataContext as PadViewModel)?.PadIndex ?? -1,
            });
            e.Handled = true;
        }

        /// <summary>The Source picker closed: a pick, Escape or a click away
        /// ends a Preview (#600).</summary>
        private void SourcePicker_DropDownClosed(object sender, EventArgs e) => MouseFamilyPreview.Instance.Stop();

        /// <summary>
        /// Same defensive measure as <see cref="ProfileCombo_PreviewKeyDown"/>,
        /// but for the mapping list pickers (the Combine-mode dropdown and the
        /// cross-device source dropdowns) — and it also swallows TYPE-AHEAD
        /// keys, not just arrow / page keys.
        ///
        /// <para>Why: those dropdowns sit on rows the user is actively
        /// configuring, often with a keyboard mapped to the same slot. A
        /// closed WPF ComboBox that holds (implicit) keyboard focus still
        /// reacts to keystrokes — arrows cycle the current item, and a letter
        /// / digit selects the first item whose label starts with it
        /// (type-ahead). So pressing the keys the user mapped — Up/Down to
        /// move a stick, "A"/"B"/etc. mapped to face buttons — would silently
        /// flip the Combine mode (e.g. "Average" → "Average... wait,
        /// 'Strongest'") or change a source pick out from under them. We
        /// suppress all of that while the dropdown is CLOSED; when it's open,
        /// every key passes through so explicit navigation / type-ahead in the
        /// list still works.</para>
        ///
        /// <para>Keys deliberately let through even when closed: Enter / Space /
        /// F4 (open the dropdown) and Tab / Escape (focus). Everything that
        /// would mutate the selection — Up, Down, Left, Right, PageUp,
        /// PageDown, Home, End, and any character-producing key (A–Z, the
        /// number-row digits, and the numpad digits) — is handled here so it
        /// never reaches the ComboBox.</para>
        /// </summary>
        private void MappingComboBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not ComboBox cb || cb.IsDropDownOpen) return;

            // Alt+Down arrives as Key.System with the real key in SystemKey;
            // resolve it so an Alt-modified arrow is still seen as an arrow.
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;

            if (KeyStaysOutOfMappings(k))
                e.Handled = true;
        }

        /// <summary>The keys a keyboard-mapped slot uses that the mapping
        /// list keeps from its closed pickers and its rows (#61): the arrows,
        /// Page Up and Down, Home and End, which move a selection, and the
        /// letters and digits, which a closed ComboBox takes as type-ahead.
        /// Letters and digits cover every Combine-mode label ("Strongest",
        /// "Average", …) and input label ("A", "Button 0", "Left Stick X",
        /// …), which is all a user maps. Enter, Space, F4, Tab and Escape stay
        /// live, since they open a picker or a row and move focus.</summary>
        internal static bool KeyStaysOutOfMappings(Key k)
            => k is Key.Up or Key.Down or Key.Left or Key.Right
                    or Key.PageUp or Key.PageDown or Key.Home or Key.End
               || (k >= Key.A && k <= Key.Z)
               || (k >= Key.D0 && k <= Key.D9)
               || (k >= Key.NumPad0 && k <= Key.NumPad9);

        /// <summary>What a key does on a focused Mappings row.</summary>
        internal enum MappingRowKeyAction
        {
            /// <summary>Goes on to the table and the window: Tab and Escape
            /// move focus.</summary>
            PassOn,

            /// <summary>Opens the row, or closes it when it is open.</summary>
            Toggle,

            /// <summary>Does nothing (<see cref="KeyStaysOutOfMappings"/>).</summary>
            Ignore,
        }

        /// <summary>What <paramref name="k"/> does on a focused Mappings row:
        /// Enter and Space open and close it, the keys a slot maps do
        /// nothing, and the rest pass on.</summary>
        internal static MappingRowKeyAction RowKeyAction(Key k)
            => k is Key.Enter or Key.Space ? MappingRowKeyAction.Toggle
               : KeyStaysOutOfMappings(k) ? MappingRowKeyAction.Ignore
               : MappingRowKeyAction.PassOn;

        private void ExtendedCustomValue_Changed(object sender, RoutedEventArgs e)
        {
            ApplyExtendedCustomValues();
        }

        private void ExtendedCustomValue_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                ApplyExtendedCustomValues();
        }

        private void ApplyExtendedCustomValues()
        {
            // The guard ExtendedOverride_Changed has carried all along, and
            // this sibling did not. SyncExtendedFields writes all four boxes
            // programmatically, and this handler reads all four whenever ANY
            // one of them loses focus, so a sync landing mid-edit could push
            // the freshly-written text straight back into the model as if the
            // user had typed it (#395).
            if (_syncingExtendedConfig) return;
            if (DataContext is not PadViewModel vm) return;

            if (int.TryParse(RawStickCountBox.Text, out int sticks))
                vm.ExtendedConfig.ThumbstickCount = sticks;
            if (int.TryParse(ExtendedTriggerCountBox.Text, out int triggers))
                vm.ExtendedConfig.TriggerCount = triggers;
            if (int.TryParse(RawPovCountBox.Text, out int povs))
                vm.ExtendedConfig.PovCount = povs;
            if (int.TryParse(RawButtonCountBox.Text, out int buttons))
                vm.ExtendedConfig.ButtonCount = buttons;

            // Reflect clamped values back into text boxes
            RawStickCountBox.Text = vm.ExtendedConfig.ThumbstickCount.ToString();
            ExtendedTriggerCountBox.Text = vm.ExtendedConfig.TriggerCount.ToString();
            RawPovCountBox.Text = vm.ExtendedConfig.PovCount.ToString();
            RawButtonCountBox.Text = vm.ExtendedConfig.ButtonCount.ToString();
        }

        private void ExtendedImportBtn_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;

            var mainWindow = Application.Current.MainWindow as MainWindow;
            var settingsService = mainWindow?.SettingsService;
            if (settingsService == null) return;

            var dialog = new ManageProfilesDialog(settingsService)
            {
                Owner = Application.Current.MainWindow
            };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ImportedProfileId))
            {
                // Auto-select a newly-imported profile on the current slot.
                // The import published the catalog with it (SettingsService.StorePreparedUserProfile) so the
                // Extended dropdown has the new id before this assignment
                // hits the binding. Dialog returns false on plain close
                // (no import); in that path we don't touch the slot.
                // The import installed rows authored for the imported
                // profile's wire; stamp it so the setter adopts instead of
                // translating them as if they were the previous profile's.
                Common.Input.SettingsManager.StampNintendoWire(vm.PadIndex, dialog.ImportedProfileId);
                vm.ProfileId = dialog.ImportedProfileId;
            }
        }

        /// <summary>
        /// "Clone Device 1:1" sizes the Extended layout to the selected device
        /// and writes identity mappings (physical input i → same-indexed Extended
        /// output) so the slot passes the device straight through to a DirectInput
        /// consumer (issue #196). Reshapes and rewrites this device's rows on the
        /// slot; the confirmation states the counts and any inputs left unmapped
        /// past the Extended caps.
        /// </summary>
        private void ExtendedCloneBtn_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not PadViewModel vm) return;
            if (vm.OutputType != Engine.VirtualControllerType.Extended) return;

            // Any assigned device qualifies, online or not: the clone reads the
            // stored input inventory (persisted DeviceObjects, or capability
            // counts as fallback), never live input, so an unplugged device
            // clones with full fidelity. Unlike Map All, nothing here waits for
            // the user to press anything.
            var sel = vm.SelectedMappedDevice;
            if (sel == null || sel.InstanceGuid == Guid.Empty)
            {
                ConfirmDialog.Notice(Window.GetWindow(this), Strings.Instance.Pad_ExtendedClone_Title,
                    Strings.Instance.Pad_ExtendedClone_NoDevice);
                return;
            }

            Engine.Data.UserDevice ud;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                ud = SettingsManager.UserDevices.Items.Find(d => d.InstanceGuid == sel.InstanceGuid);
            }

            var clone = CloneOf(ud);
            if (clone.Rows.Count == 0)
            {
                ConfirmDialog.Notice(Window.GetWindow(this), Strings.Instance.Pad_ExtendedClone_Title,
                    Strings.Instance.Pad_ExtendedClone_NoInputs);
                return;
            }

            string deviceName = !string.IsNullOrWhiteSpace(sel.Name)
                ? sel.Name
                : (!string.IsNullOrWhiteSpace(ud.DisplayName) ? ud.DisplayName : ud.ProductName);

            string content = CloneConfirmText(deviceName, clone.LayoutAxes, clone.Buttons, clone.Povs);
            if (clone.HasOverflow)
                content += "\n\n" + CloneOverflowText(
                    clone.AxesMapped, clone.AxesAvailable,
                    clone.ButtonsMapped, clone.ButtonsAvailable,
                    clone.PovsMapped, clone.PovsAvailable);

            var cfgAtOpen = vm.ExtendedConfig;
            if (!ConfirmDialog.Show(Window.GetWindow(this), Strings.Instance.Pad_ExtendedClone_Title, content,
                    Strings.Instance.Pad_ExtendedClone_Apply, kind: ConfirmKind.Primary))
                return;

            // Re-validate everything the apply depends on, the discipline the
            // layer-delete confirm on this page already follows. The confirm
            // is modal, so no click reaches the page while it is up, but its
            // ShowDialog runs the dispatcher: queued work still lands, and an
            // automatic profile switch among it can replace the config
            // instance, change the slot's type or take the device away. The
            // apply writes both the page's own controls and the slot's
            // layout, so landing it on a different slot rewrites a
            // configuration nobody asked about.
            if (!ReferenceEquals(DataContext, vm)) return;
            if (vm.OutputType != Engine.VirtualControllerType.Extended) return;
            if (!ReferenceEquals(vm.ExtendedConfig, cfgAtOpen)) return;
            if (!ReferenceEquals(vm.SelectedMappedDevice, sel)) return;

            ApplyPassthroughClone(vm, sel.InstanceGuid, deviceName, clone);
        }

        /// <summary>The clone of a device, made over the inputs its input list
        /// holds: the joystick's own numbers under Force Raw Joystick
        /// Mode.</summary>
        internal static Engine.Data.PassthroughCloneGenerator.CloneResult CloneOf(PadForge.Engine.Data.UserDevice ud)
            => Engine.Data.PassthroughCloneGenerator.Generate(ud, Common.MappingDisplayResolver.RawModeObjects(ud));

        /// <summary>
        /// Applies a generated <see cref="Engine.Data.PassthroughCloneGenerator.CloneResult"/>
        /// to the slot: sets the Extended layout (sticks-only, all axes bipolar)
        /// and replaces the cloned device's contribution on every Base-layer row
        /// with a clean identity mapping. Other devices' contributions survive:
        /// their extra sources stay, and one of their primaries displaced by an
        /// identity row is demoted to an extra source on the same row, so
        /// multi-device combining stays additive. Persists the way a recorded
        /// mapping does (in-memory MappingSet made authoritative immediately,
        /// plus a dirty mark for the debounced full save).
        /// </summary>
        private void ApplyPassthroughClone(PadViewModel vm, Guid deviceGuid, string deviceLabel,
            Engine.Data.PassthroughCloneGenerator.CloneResult clone)
        {
            var cfg = vm.ExtendedConfig;
            if (cfg == null) return;

            // A passthrough must drive unshifted play, so the identity rows are
            // Base-layer rows. PushUiExtraSourcesIntoSlotMappingSets saves into
            // whichever layer is being authored, and RefreshMappingsCore hydrates
            // the grid from that same layer, so snap the authoring layer to Base
            // first (the setter re-hydrates the grid synchronously via
            // LayerActivated when it actually changes).
            vm.ActiveLayerMask = "Base";

            // Shape. The report is made from the device's counts, whatever the
            // preset's are. Drop triggers to 0 FIRST so the stick setter isn't
            // clamped by a leftover trigger count (same ordering the config's
            // own ResetToDefaults uses).
            cfg.TakePlainReport(HMaestroProfileCatalog.GetProfileById(vm.ProfileId));
            cfg.TriggerCount = 0;
            cfg.ThumbstickCount = clone.Sticks;
            cfg.TriggerCount = clone.Triggers;
            cfg.PovCount = clone.Povs;
            cfg.ButtonCount = clone.Buttons;

            // Reflect the applied shape back into the config bar the same way
            // ApplyExtendedCustomValues does. Without this the count boxes keep
            // pre-clone text, and the first LostFocus on any of them would write
            // the stale numbers back and silently revert the clone's layout.
            // _syncingExtendedConfig keeps the Customize checkbox's Toggled
            // handler from re-firing on the programmatic IsChecked write.
            _syncingExtendedConfig = true;
            try
            {
                ExtendedCustomizeChk.IsChecked = true;
                RawStickCountBox.Text = cfg.ThumbstickCount.ToString();
                ExtendedTriggerCountBox.Text = cfg.TriggerCount.ToString();
                RawPovCountBox.Text = cfg.PovCount.ToString();
                RawButtonCountBox.Text = cfg.ButtonCount.ToString();
            }
            finally { _syncingExtendedConfig = false; }

            var byTarget = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in clone.Rows)
                byTarget[row.Target] = row.Descriptor;

            // NOTE: the count setters above fired RebuildMappings, and
            // InputService.OnMappingsRebuilt synchronously re-hydrated the fresh
            // MappingItems from the slot's PRE-CLONE MappingSet (primary, extra
            // sources, combine mode, per-row deadzone, everything). The rows are
            // NOT empty here, and when the shape didn't change no rebuild fired
            // at all. Each row therefore gets an explicit reset below before the
            // identity mapping lands on it.
            string guidStr = deviceGuid.ToString().ToLowerInvariant();
            foreach (var mi in vm.Mappings)
            {
                if (mi == null || string.IsNullOrEmpty(mi.TargetSettingName)) continue;
                bool covered = byTarget.TryGetValue(mi.TargetSettingName, out string desc);

                // The cloned device's old extra-source contributions are
                // superseded by the identity mapping everywhere in the layout.
                // Other devices' extras stay.
                for (int i = mi.ExtraSources.Count - 1; i >= 0; i--)
                {
                    var ex = mi.ExtraSources[i];
                    if (ex != null && string.Equals(ex.DeviceGuid ?? "", guidStr, StringComparison.OrdinalIgnoreCase))
                        mi.ExtraSources.RemoveAt(i);
                }

                bool primaryIsCloneDevice = string.Equals(
                    mi.PrimarySourceDeviceGuid ?? "", guidStr, StringComparison.OrdinalIgnoreCase);

                if (!covered)
                {
                    // A layout slot the device doesn't fill (the tail axis of an
                    // odd-axis device): clear the cloned device's stale primary
                    // so the slot stays a faithful mirror. A row another device
                    // owns here is left alone.
                    if (primaryIsCloneDevice && !string.IsNullOrEmpty(mi.SourceDescriptor))
                        mi.ClearCommand.Execute(null);
                    continue;
                }

                ClearPrimaryForClone(mi, primaryIsCloneDevice);

                mi.PrimarySourceDeviceGuid = guidStr;
                mi.PrimarySourceDeviceLabel = deviceLabel;
                mi.LoadDescriptor(desc);
            }

            // Persist. Commit the grid into the in-memory per-VC MappingSet so
            // the engine sees the clone immediately, then re-hydrate the grid
            // from that now-authoritative MappingSet: RefreshMappingsCore
            // resolves each row's friendly display text and sets
            // MappingsViewLoaded, so the debounced SaveViewModelToPadSetting
            // pushes the rows into the per-device PadSetting. MarkDirty queues
            // the file write. Mirrors MainWindow's RecordingCompleted path.
            var mw = Application.Current.MainWindow as MainWindow;
            mw?.SettingsService?.PushUiExtraSourcesIntoSlotMappingSets();
            PadForge.Services.InputService.RefreshMappingsToViewModel(vm);
            mw?.SettingsService?.MarkDirty();
        }

        /// <summary>One covered row of a passthrough clone, before the
        /// identity mapping lands on it: the primary goes, and one another
        /// device owned rides on as an extra source with everything it
        /// carried, its mouse settings and Steer input included.</summary>
        internal static void ClearPrimaryForClone(MappingItem mi, bool primaryIsCloneDevice)
        {
        // Covered target. Capture a primary another device owned here so
        // it can ride on as an extra source after the identity row takes
        // the primary slot (additive multi-device semantics). Same
        // construction as PromoteNegDescriptorToExtraSource, without the
        // Neg-pair invert flip: a demoted primary keeps its own flags.
        string oldDesc = mi.SourceDescriptor;
        string oldGuid = mi.PrimarySourceDeviceGuid ?? "";
        string oldLabel = mi.PrimarySourceDeviceLabel ?? "";
        int oldDeadZone = mi.MappingDeadZone;
        // Everything else that primary carried. Rebuilding it from the
        // descriptor and a couple of flags silently dropped the rest,
        // so a displaced primary came back stripped: its output
        // inversion gone, its bidirectional flag gone, its sensitivity
        // and curve parameters back at their defaults. The neg-leg
        // promotion this was modeled on really is nothing but a
        // descriptor plus two flags; a whole primary is not.
        bool oldInvertOutput = mi.InvertOutput;
        bool oldBidirectional = mi.IsBidirectional;
        double oldSensitivity = mi.Sensitivity;
        double oldGyroSensitivity = mi.GyroSensitivity;
        double oldMouseCursorSensitivity = mi.MouseCursorSensitivity;
        double oldIrPointerSensitivity = mi.IrPointerSensitivity;
        // What a mouse primary is tuned by (#600), and its
        // Steer input, which is the row's gate: the travel family's,
        // Mouse Speed's and Mouse Position's alike. Both belong to
        // that input, so they move with it, both gates and the device
        // the input is read on, and the row that takes the cloned
        // input starts with none of them.
        bool steers = mi.IsMouseSteerSource;
        string oldSteerInput = steers ? mi.GateDescriptor ?? string.Empty : string.Empty;
        string oldSteerInput2 = steers ? mi.Gate2Descriptor ?? string.Empty : string.Empty;
        var oldTravel = new PadForge.Engine.Data.MappingSource { GateDescriptor = oldSteerInput };
        mi.StoreMouseTravel(oldTravel);
        // A Toggle (#461) or Rapid Trigger (#482) primary reads the
        // same descriptor, so it moves over with its kind rather than
        // as a plain Direct read, and Rapid Trigger with its distance.
        string oldKind = mi.PrimaryKindSource?.DescriptorKind ?? "Direct";
        int oldRapidTriggerDistance = mi.PrimaryKindSource?.ParamRapidTriggerDistance
            ?? PadForge.Engine.Data.MappingSource.DefaultRapidTriggerDistance;
        bool demote = !primaryIsCloneDevice && !string.IsNullOrEmpty(oldDesc)
            && !string.IsNullOrEmpty(oldGuid);

        // Full primary reset: descriptor, Neg pair, Invert/Half/
        // Bidirectional, per-row deadzone, device stamp, and a
        // non-Direct primary kind (whose persist path would otherwise
        // ignore the cloned descriptor entirely).
        mi.ClearCommand.Execute(null);
        mi.GyroSensitivity = 1.0;
        mi.MouseCursorSensitivity = 1.0;
        mi.IrPointerSensitivity = 1.0;
        mi.Sensitivity = 1.0;
        mi.LoadMouseTravel(null);
        if (oldSteerInput.Length > 0) mi.GateDescriptor = string.Empty;
        if (oldSteerInput2.Length > 0) mi.Gate2Descriptor = string.Empty;

        if (demote)
        {
            string clean = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(oldDesc, out bool inv, out bool half);

            bool duplicate = false;
            foreach (var existing in mi.ExtraSources)
            {
                if (existing == null) continue;
                if (string.Equals(existing.Descriptor ?? "", clean, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.DeviceGuid ?? "", oldGuid, StringComparison.OrdinalIgnoreCase))
                { duplicate = true; break; }
            }
            if (!duplicate)
            {
                var moved = new MappingSourceItem
                {
                    Kind = oldKind,
                    DeviceGuid = oldGuid,
                    DeviceLabel = oldLabel,
                    Descriptor = clean,
                    Invert = inv,
                    HalfAxis = half,
                    DeadZone = oldDeadZone,
                    // The rest of what that primary carried. Without
                    // these it came back stripped and behaved
                    // differently from the source the user authored.
                    InvertOutput = oldInvertOutput,
                    Bidirectional = oldBidirectional,
                    Sensitivity = oldSensitivity,
                    GyroSensitivity = oldGyroSensitivity,
                    MouseCursorSensitivity = oldMouseCursorSensitivity,
                    IrPointerSensitivity = oldIrPointerSensitivity,
                    ParamRapidTriggerDistance = oldRapidTriggerDistance,
                };
                // The Steer input first, as a load reads a gate
                // before the settings that go with it.
                if (oldSteerInput.Length > 0) moved.GateDescriptor = oldSteerInput;
                if (oldSteerInput2.Length > 0) moved.Gate2Descriptor = oldSteerInput2;
                moved.LoadMouseTravel(oldTravel);
                mi.ExtraSources.Add(moved);
            }
        }

        // With no extras left the row is a plain identity mapping; a
        // stale combine mode or custom expression from the previous
        // occupant would misdescribe it.
        if (mi.ExtraSources.Count == 0)
        {
            mi.CombineMode = "";
            mi.CombineExpression = "";
        }
        }

        // ─────────────────────────────────────────────
        //  MIDI configuration bar
        // ─────────────────────────────────────────────

        private bool _syncingMidiConfig;

        /// <summary>Re-reads the MIDI bar when its config changes underneath
        /// the page. A box the user is typing in keeps its text: the re-read
        /// would otherwise destroy an in-flight edit and the caret with it.</summary>
        private void OnMidiConfigBarPropertyChanged(object sender,
            System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_syncingMidiConfig) return;
            SyncMidiConfigBar();
        }

        private void SyncMidiConfigBar()
        {
            if (DataContext is not PadViewModel vm) return;

            // The card shows by the view model (ShowMidiCard). Its boxes
            // are filled for a MIDI slot whether or not it shows now.
            bool isMidi = vm.OutputType == Engine.VirtualControllerType.Midi;

            if (isMidi)
            {
                _syncingMidiConfig = true;
                // Skip a box the user is typing in. This runs on a config
                // change now, not only on a page load, so overwriting every
                // box unconditionally would destroy an in-flight edit and the
                // caret with it.
                static void Set(System.Windows.Controls.TextBox box, string text)
                {
                    if (box != null && !box.IsKeyboardFocusWithin) box.Text = text;
                }
                Set(MidiChannelBox, vm.MidiConfig.Channel.ToString());
                Set(MidiCcCountBox, vm.MidiConfig.CcCount.ToString());
                Set(MidiStartCcBox, vm.MidiConfig.StartCc.ToString());
                Set(MidiNoteCountBox, vm.MidiConfig.NoteCount.ToString());
                Set(MidiStartNoteBox, vm.MidiConfig.StartNote.ToString());
                Set(MidiVelocityBox, vm.MidiConfig.Velocity.ToString());
                _syncingMidiConfig = false;
                SyncMidiOutputPortBox(vm, refreshPorts: false);
            }
        }

        // ── Legacy MIDI output port ──
        // The picker lists "None" first, then every output port by the name
        // it is saved under, then the saved port when it is not connected
        // now, so the pick stays visible. The port list is read when the
        // picker opens, never on a config change.

        private List<string> _midiOutputPorts = new();
        private bool _syncingMidiPort;

        private void SyncMidiOutputPortBox(PadViewModel vm, bool refreshPorts)
        {
            if (MidiOutputPortBox == null) return;
            if (refreshPorts)
                _midiOutputPorts = Common.Input.MidiBackendLegacy.ListOutputPortsBounded();
            string saved = vm.MidiConfig.OutputPort ?? string.Empty;
            var items = new List<string> { Strings.Instance.Pad_MidiOutputPortNone };
            items.AddRange(_midiOutputPorts);
            if (saved.Length > 0 && !_midiOutputPorts.Contains(saved)) items.Add(saved);
            // Index 0 is "None" whatever a port happens to be called.
            int selected = saved.Length == 0 ? 0 : items.IndexOf(saved, 1);
            if (!refreshPorts && MidiOutputPortBox.ItemsSource is List<string> shown
                && shown.SequenceEqual(items) && MidiOutputPortBox.SelectedIndex == selected)
                return;
            _syncingMidiPort = true;
            try
            {
                MidiOutputPortBox.ItemsSource = items;
                MidiOutputPortBox.SelectedIndex = selected;
            }
            finally { _syncingMidiPort = false; }
        }

        // The Screen Color Display box follows the port picker above, for the
        // same reason: a list swapped under a two-way binding clears the
        // selection, and the clearing writes through to the setting, of the
        // device being left when the swap comes from a change of device. So the
        // box has no bindings, and only a pick writes the setting.

        private bool _syncingScreenDisplay;

        /// <summary>Shows the displays in <paramref name="box"/>, with
        /// <paramref name="saved"/> selected. Leaves a box alone that already says
        /// all that, and one the user has open. True when it changed the box.</summary>
        internal static bool ShowScreenDisplays(ComboBox box, string saved)
        {
            if (box.IsDropDownOpen) return false;
            var items = ViewModels.ScreenDisplayChoice.ListFor(saved);
            int selected = items.FindIndex(c => c.Id == saved);
            if (box.ItemsSource is List<ViewModels.ScreenDisplayChoice> shown
                && shown.SequenceEqual(items) && box.SelectedIndex == selected)
                return false;
            box.ItemsSource = items;
            box.SelectedIndex = selected;
            return true;
        }

        private void ScreenColorDisplayBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingScreenDisplay || DataContext is not PadViewModel vm || vm.DeviceConfig == null) return;
            if (ScreenColorDisplayBox.SelectedItem is ViewModels.ScreenDisplayChoice picked)
                vm.DeviceConfig.ScreenColorDisplay = picked.Id;
        }

        private System.Windows.Threading.DispatcherTimer _screenColorStatusTimer;

        /// <summary>Whether the Screen Color status line is on screen: the page
        /// shows, its Lights section is the selected one, and the mode is
        /// Screen Color.</summary>
        internal static bool ScreenColorStatusRuns(bool pageShown, int section, ViewModels.LightbarMode? mode)
            => pageShown && section == PadViewModel.LightsSection && mode == ViewModels.LightbarMode.ScreenColor;

        /// <summary>Keeps the Screen Color status line and the Display box current
        /// while the Lighting group shows that mode (#559): what Windows is doing
        /// with the screen, a display plugged in or out, a change of language. A
        /// second is soon enough for all three. The timer stops when the page is
        /// hidden or another section is selected, and starts again when the
        /// Lights section shows (<see cref="ScreenColorStatusRuns"/>).</summary>
        private void SyncScreenColorStatus()
        {
            var vm = DataContext as PadViewModel;
            var cfg = vm?.DeviceConfig;
            bool show = ScreenColorStatusRuns(IsVisible, vm?.SelectedSection ?? -1, cfg?.LightbarMode);
            if (!show)
            {
                _screenColorStatusTimer?.Stop();
                if (ScreenColorStatus != null) ScreenColorStatus.Visibility = Visibility.Collapsed;
                return;
            }
            if (_screenColorStatusTimer == null)
            {
                _screenColorStatusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _screenColorStatusTimer.Tick += (_, _) => SyncScreenColorStatus();
            }
            _screenColorStatusTimer.Start();
            _syncingScreenDisplay = true;
            try { ShowScreenDisplays(ScreenColorDisplayBox, cfg.ScreenColorDisplay); }
            finally { _syncingScreenDisplay = false; }
            string text = PadForge.Common.Input.ScreenColor.ScreenColorSource.StateOf(cfg.ScreenColorDisplay) switch
            {
                PadForge.Common.Input.ScreenColor.ScreenCaptureState.Waiting => Strings.Instance.Pad_Lighting_ScreenWaiting,
                PadForge.Common.Input.ScreenColor.ScreenCaptureState.Unavailable => Strings.Instance.Pad_Lighting_ScreenUnavailable,
                _ => null,
            };
            ScreenColorStatus.Text = text ?? string.Empty;
            ScreenColorStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void MidiOutputPortBox_DropDownOpened(object sender, EventArgs e)
        {
            if (DataContext is PadViewModel vm) SyncMidiOutputPortBox(vm, refreshPorts: true);
        }

        private void MidiOutputPortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingMidiPort || DataContext is not PadViewModel vm) return;
            int index = MidiOutputPortBox.SelectedIndex;
            if (index < 0) return;
            vm.MidiConfig.ChooseOutputPort(index == 0 ? string.Empty : MidiOutputPortBox.SelectedItem as string ?? string.Empty);
        }

        private void MidiConfig_Changed(object sender, RoutedEventArgs e) => ApplyMidiConfigValues();

        private void MidiConfig_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                ApplyMidiConfigValues();
        }

        private void ApplyMidiConfigValues()
        {
            if (DataContext is not PadViewModel vm) return;
            if (_syncingMidiConfig) return;

            int oldCcCount = vm.MidiConfig.CcCount;
            int oldNoteCount = vm.MidiConfig.NoteCount;
            int oldStartCc = vm.MidiConfig.StartCc;
            int oldStartNote = vm.MidiConfig.StartNote;

            if (int.TryParse(MidiChannelBox.Text, out int ch))
                vm.MidiConfig.Channel = ch;
            // Set start values first — they re-clamp counts automatically
            if (int.TryParse(MidiStartCcBox.Text, out int startCc))
                vm.MidiConfig.StartCc = startCc;
            if (int.TryParse(MidiCcCountBox.Text, out int ccCount))
                vm.MidiConfig.CcCount = ccCount;
            if (int.TryParse(MidiStartNoteBox.Text, out int startNote))
                vm.MidiConfig.StartNote = startNote;
            if (int.TryParse(MidiNoteCountBox.Text, out int noteCount))
                vm.MidiConfig.NoteCount = noteCount;
            if (byte.TryParse(MidiVelocityBox.Text, out byte vel))
                vm.MidiConfig.Velocity = vel;

            // Reflect clamped values
            MidiChannelBox.Text = vm.MidiConfig.Channel.ToString();
            MidiCcCountBox.Text = vm.MidiConfig.CcCount.ToString();
            MidiStartCcBox.Text = vm.MidiConfig.StartCc.ToString();
            MidiNoteCountBox.Text = vm.MidiConfig.NoteCount.ToString();
            MidiStartNoteBox.Text = vm.MidiConfig.StartNote.ToString();
            MidiVelocityBox.Text = vm.MidiConfig.Velocity.ToString();

            // Reinitialize mapping rows when counts or start numbers change
            if (vm.MidiConfig.CcCount != oldCcCount || vm.MidiConfig.NoteCount != oldNoteCount ||
                vm.MidiConfig.StartCc != oldStartCc || vm.MidiConfig.StartNote != oldStartNote)
                vm.RebuildMappings();
        }

        // ─────────────────────────────────────────────
        //  Sensitivity curve presets
        // ─────────────────────────────────────────────

        private static string FindPresetSerialized(string displayName)
        {
            return CurveLut.FindSerializedByDisplayName(displayName);
        }

        // The SelectedItem side is OneWay-bound to a name computed by
        // CurveLut.MatchPreset over the NORMALIZED stored curve, so a
        // binding-driven re-selection can arrive while the stored value is a
        // non-canonical spelling of the same preset (legacy single-number
        // values, CurveEditor's F3 output). Writing the canonical spelling
        // back in that case dirties the config without any user action, so
        // each handler skips the write when the stored curve already
        // normalizes to the picked preset.
        //
        // Each handler also requires DataContext and Tag to agree on the row:
        // during container recycling the two rebind in separate passes, and
        // between them a binding-driven SelectionChanged pairs the new row's
        // preset name with the old row's item.
        private void StickPresetX_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && cb.SelectedItem is string name && cb.Tag is StickConfigItem item)
            {
                if (!ReferenceEquals(cb.DataContext, item)) return;
                var serialized = FindPresetSerialized(name);
                if (serialized != null && CurveLut.Normalize(item.SensitivityCurveX) != CurveLut.Normalize(serialized))
                    item.SensitivityCurveX = serialized;
            }
        }

        /// <summary>The stick card's one Sensitivity preset (#574): the
        /// chosen preset becomes the curve of both axes. Custom names no
        /// preset, so picking it changes nothing.</summary>
        private void StickPresetBoth_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && cb.SelectedItem is string name && cb.Tag is StickConfigItem item)
            {
                if (!ReferenceEquals(cb.DataContext, item)) return;
                var serialized = FindPresetSerialized(name);
                if (serialized == null) return;
                string wanted = CurveLut.Normalize(serialized);
                if (CurveLut.Normalize(item.SensitivityCurveX) != wanted || CurveLut.Normalize(item.SensitivityCurveY) != wanted)
                    item.SensitivityCurveBoth = serialized;
            }
        }

        private void StickPresetY_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && cb.SelectedItem is string name && cb.Tag is StickConfigItem item)
            {
                if (!ReferenceEquals(cb.DataContext, item)) return;
                var serialized = FindPresetSerialized(name);
                if (serialized != null && CurveLut.Normalize(item.SensitivityCurveY) != CurveLut.Normalize(serialized))
                    item.SensitivityCurveY = serialized;
            }
        }

        private void TriggerPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && cb.SelectedItem is string name && cb.Tag is TriggerConfigItem item)
            {
                if (!ReferenceEquals(cb.DataContext, item)) return;
                var serialized = FindPresetSerialized(name);
                if (serialized != null && CurveLut.Normalize(item.SensitivityCurve) != CurveLut.Normalize(serialized))
                    item.SensitivityCurve = serialized;
            }
        }

        // ─────────────────────────────────────────────
        //  AppVolume process dropdown
        // ─────────────────────────────────────────────

        private void AppVolumeProcessDropDown_Opened(object sender, EventArgs e)
        {
            if (sender is ComboBox cb && cb.DataContext is MacroAction action)
            {
                // The refresh Clear()s AudioProcessNames, which drops the
                // Selector's current item and pushes an empty Text through the
                // TwoWay ProcessName binding before the re-Add. Capture and
                // restore so opening the picker to look doesn't blank the
                // saved process (same trap as MicLedDevicePicker below).
                var keep = action.ProcessName;
                action.RefreshAudioProcessesCommand.Execute(null);
                if (!string.IsNullOrEmpty(keep) && action.ProcessName != keep)
                    action.ProcessName = keep;
            }
        }

        /// <summary>
        /// Refresh the audio endpoint list backing the mic-LED FollowDeviceMute
        /// picker so unplug / replug between settings opens reflects in the UI.
        /// </summary>
        private void MicLedDevicePicker_DropDownOpened(object sender, EventArgs e)
        {
            if (_currentPadVm?.DeviceConfig is { } cfg)
            {
                // RefreshMicLedDevices replaces the ItemsSource, which triggers a WPF
                // Selector Reset. MicLedDeviceItem is equal by endpoint id, so a saved
                // device that is still listed stays picked. One that is gone, such as an
                // unplugged headset, is not in the new list, and the Selector pushes
                // SelectedValue=null back through the TwoWay binding, ERASING the saved
                // MicLedFollowDeviceId (the DS5 mic LED then follows no endpoint).
                // Capture and restore it across the refresh so a user who just opens
                // the picker to look doesn't lose their saved device.
                var keep = cfg.MicLedFollowDeviceId;
                cfg.RefreshMicLedDevices();
                if (!string.IsNullOrEmpty(keep) && cfg.MicLedFollowDeviceId != keep)
                    cfg.MicLedFollowDeviceId = keep;
            }
        }

        /// <summary>
        /// Populates the device axis picker ComboBox with devices assigned to the current slot.
        /// </summary>
        private void DeviceAxisPicker_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox cb)
                return;
            HookDeviceAxisPickerRefresh(cb, axisPicker: false);
            // Capture before the list is replaced, restore after. Swapping
            // ItemsSource under a live two-way SelectedValue can push a
            // default back into the action while the old selection is
            // momentarily unresolvable, and this handler runs on Loaded and on
            // every dropdown open, so merely LOOKING at the picker could blank
            // the saved device. The refresh hook already guards its own call
            // this way; the markup-wired paths did not.
            using var keep = new PickerSelectionGuard(cb);
            if (_currentPadVm == null)
                return;

            cb.ItemsSource = DevicesOfSlot(_currentPadVm.PadIndex);
        }

        /// <summary>A device of a macro's device picker, by the name the
        /// Devices page shows.</summary>
        internal sealed record AxisPickerDevice(Guid InstanceGuid, string Name);

        /// <summary>The devices on a slot, for a macro's device picker.</summary>
        internal static List<AxisPickerDevice> DevicesOfSlot(int slotIndex)
        {
            var devices = new List<PadForge.Engine.Data.UserDevice>();

            // Both collections are mutated by the polling thread's device /
            // settings passes, so this UI-thread walk takes their SyncRoots
            // exactly as the same file already does at lines ~377 and ~3351.
            // Unlocked, a concurrent Add could throw out of the enumeration
            // or let Find read a torn list (round 34). Lock order is
            // UserDevices BEFORE UserSettings, the codebase-wide rule.
            lock (SettingsManager.UserDevices.SyncRoot)
            lock (SettingsManager.UserSettings.SyncRoot)
            {
                foreach (var setting in SettingsManager.UserSettings.Items)
                {
                    if (setting.MapTo != slotIndex)
                        continue;
                    var ud = SettingsManager.UserDevices.Items
                        .Find(d => d.InstanceGuid == setting.InstanceGuid);
                    if (ud != null && !devices.Contains(ud))
                        devices.Add(ud);
                }
            }

            return devices.ConvertAll(ud => new AxisPickerDevice(ud.InstanceGuid, PadForge.Services.InputService.LocalizedDeviceName(ud)));
        }

        /// <summary>
        /// Populates the axis index picker ComboBox with the axes of the device
        /// selected in SourceDeviceGuid (<see cref="AxesOf"/>).
        /// </summary>
        private void DeviceAxisIndexPicker_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox cb)
                return;
            HookDeviceAxisPickerRefresh(cb, axisPicker: true);
            using var keep = new PickerSelectionGuard(cb);
            if (cb.DataContext is not MacroAction action)
                return;

            if (action.SourceDeviceGuid == Guid.Empty)
            {
                cb.ItemsSource = null;
                return;
            }

            // Same SyncRoot discipline as the sibling picker above.
            PadForge.Engine.Data.UserDevice ud;
            lock (SettingsManager.UserDevices.SyncRoot)
                ud = SettingsManager.UserDevices.Items
                    .Find(d => d.InstanceGuid == action.SourceDeviceGuid);
            cb.ItemsSource = AxesOf(ud);
        }

        /// <summary>The axes a macro's axis picker lists for a device, or null
        /// for one with no object list.</summary>
        internal static List<AxisPickerItem> AxesOf(PadForge.Engine.Data.UserDevice ud)
        {
            var objects = Common.MappingDisplayResolver.ObjectsOf(ud);
            if (objects == null) return null;
            var axes = new List<AxisPickerItem>();
            foreach (var obj in objects)
            {
                // A slider is an axis too and counts from 0 again, so it takes
                // the number behind the axes that the step's readers know.
                if (obj.IsAxis)
                    axes.Add(new AxisPickerItem(obj.IsSlider ? ProgramAxis.FirstSlider + obj.InputIndex : obj.InputIndex,
                        Common.MappingDisplayResolver.LocalizeObjectName(obj.Name)));
            }
            return axes;
        }

        /// <summary>Holds a macro action's device and axis pair across a
        /// picker repopulation.
        ///
        /// <para>Replacing ItemsSource under a live two-way SelectedValue can
        /// write a default back into the bound object while the old selection
        /// is momentarily unresolvable. The page already treats that as a
        /// defect at the app-volume and microphone pickers, both of which
        /// capture and restore by hand. This is the same guard, as a scope so
        /// every path through a picker gets it rather than only the ones
        /// someone remembered.</para>
        ///
        /// <para>Each fill makes its entries anew. A device or an axis with
        /// another name by then is another entry, and the picker drops the one
        /// it had picked. The guard has it read the stored value again, which
        /// picks the new entry.</para></summary>
        private readonly struct PickerSelectionGuard : IDisposable
        {
            private readonly ComboBox _cb;
            private readonly MacroAction _action;
            private readonly Guid _guid;
            private readonly int _axisIndex;

            public PickerSelectionGuard(ComboBox cb)
            {
                _cb = cb;
                _action = cb?.DataContext as MacroAction;
                _guid = _action?.SourceDeviceGuid ?? Guid.Empty;
                _axisIndex = _action?.SourceDeviceAxisIndex ?? -1;
            }

            public void Dispose()
            {
                if (_action == null) return;
                if (_action.SourceDeviceGuid != _guid) _action.SourceDeviceGuid = _guid;
                if (_action.SourceDeviceAxisIndex != _axisIndex) _action.SourceDeviceAxisIndex = _axisIndex;
                _cb.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateTarget();
            }
        }

        /// <summary>
        /// Keeps a device/axis source picker's ItemsSource live outside the
        /// dropdown-open path (owner bug 2026-08-10: the saved axis showed
        /// blank at load and inconsistently after recording). DropDownOpened
        /// and Loaded were the only population triggers, so three real flows
        /// left the combo with a null or stale list that SelectedValue could
        /// not display against: selecting a different action in the editor
        /// (DataContext changes, items stay from the old action's device),
        /// picking a different device (the axis list kept the old device's
        /// axes until reopened), and the axis recorder writing
        /// SourceDeviceGuid + SourceDeviceAxisIndex programmatically (no
        /// dropdown ever opens). One hook per ComboBox instance, installed
        /// on first Loaded/DropDownOpened, repopulates on DataContextChanged
        /// and on the bound action's source-pair PropertyChanged, detaching
        /// its action subscription on Unloaded so recycled template
        /// instances never pile up handlers.
        /// </summary>
        private void HookDeviceAxisPickerRefresh(ComboBox cb, bool axisPicker)
        {
            if (cb.Tag is DeviceAxisPickerHook) return;
            cb.Tag = new DeviceAxisPickerHook(this, cb, axisPicker);
        }

        private sealed class DeviceAxisPickerHook
        {
            private readonly PadPage _page;
            private readonly ComboBox _cb;
            private readonly bool _axisPicker;
            private MacroAction _action;

            public DeviceAxisPickerHook(PadPage page, ComboBox cb, bool axisPicker)
            {
                _page = page;
                _cb = cb;
                _axisPicker = axisPicker;
                cb.DataContextChanged += (s, e) => { Attach(cb.DataContext as MacroAction); Repopulate(); };
                cb.Loaded += (s, e) => { Attach(cb.DataContext as MacroAction); Repopulate(); };
                cb.Unloaded += (s, e) => Attach(null);
                Attach(cb.DataContext as MacroAction);
            }

            private void Attach(MacroAction action)
            {
                if (ReferenceEquals(_action, action)) return;
                if (_action != null) _action.PropertyChanged -= OnActionPropertyChanged;
                _action = action;
                if (_action == null) return;
                _known = (_action.SourceDeviceGuid, _action.SourceDeviceAxisIndex);
                _action.PropertyChanged += OnActionPropertyChanged;
            }

            // The device and axis the step is known to read. Only another
            // pair is a pick, so a step that is merely shown asks nothing.
            private (Guid Device, int Axis) _known;

            /// <summary>Stores the end the axis just picked rests at, which is
            /// the one it is at now. Mouse Move and Mouse Scroll push from
            /// there.</summary>
            private void NoteAxisRest()
            {
                var picked = (Device: _action.SourceDeviceGuid, Axis: _action.SourceDeviceAxisIndex);
                if (picked == _known) return;
                _known = picked;
                _action.SourceDeviceAxisRest = PadForge.Common.Input.InputManager.EndAxisRestsAt(
                    PadForge.Common.Input.InputManager.AxisNameOf(picked.Axis), picked.Device.ToString()) ?? 0;
            }

            private bool _repopulating;

            private void OnActionPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (_repopulating) return;
                if (_axisPicker && e.PropertyName is nameof(MacroAction.SourceDeviceGuid) or nameof(MacroAction.SourceDeviceAxisIndex))
                    NoteAxisRest();
                // Guid change invalidates the axis list (new device, new
                // axes) and is also the recorder's first write. Index change
                // matters only when the list was never built (recorded with
                // the guid already set and the dropdown never opened).
                if (e.PropertyName == nameof(MacroAction.SourceDeviceGuid)
                    || (e.PropertyName == nameof(MacroAction.SourceDeviceAxisIndex) && _cb.ItemsSource == null))
                    Repopulate();
            }

            private void Repopulate()
            {
                if (_repopulating) return;
                _repopulating = true;
                try
                {
                    // Swapping ItemsSource under a live TwoWay SelectedValue
                    // binding can push a null/default back into the action
                    // when the old selection is momentarily unresolvable (the
                    // known null-writeback trap on picker projections). Take
                    // the values first and re-assert them after, so the saved
                    // pair always survives a repopulation.
                    var action = _cb.DataContext as MacroAction ?? _action;
                    Guid savedGuid = action?.SourceDeviceGuid ?? Guid.Empty;
                    int savedIndex = action?.SourceDeviceAxisIndex ?? -1;

                    if (_axisPicker) _page.DeviceAxisIndexPicker_DropDownOpened(_cb, EventArgs.Empty);
                    else _page.DeviceAxisPicker_DropDownOpened(_cb, EventArgs.Empty);

                    if (action != null)
                    {
                        if (action.SourceDeviceGuid != savedGuid) action.SourceDeviceGuid = savedGuid;
                        if (action.SourceDeviceAxisIndex != savedIndex) action.SourceDeviceAxisIndex = savedIndex;
                        // Re-assert the selection now that items exist: a
                        // SelectedValue set while ItemsSource was null does
                        // not always re-resolve on its own.
                        _cb.SelectedValue = _axisPicker ? savedIndex : (object)savedGuid;
                    }
                }
                finally { _repopulating = false; }
            }
        }

        // ─────────────────────────────────────────────
        //  The mapping table: one open row at a time.
        //
        //  A row is its line, and the selected row is the open one: its
        //  options show under its line through the grid's stock
        //  VisibleWhenSelected mode (#574). Multi-source rows used to
        //  force their details strip open permanently via code-behind
        //  DetailsVisibility writes (#175 phase two item 10 killed
        //  that: two devices on a slot turned four outputs into a
        //  scroll wall). SelectionChanged mirrors selection onto each
        //  MappingItem, so the row template can turn an open row's
        //  chevron with a plain DataContext binding.
        // ─────────────────────────────────────────────

        /// <summary>A click on a closed row opens it. The table has no
        /// cells, so WPF's own selection logic, which a click on a cell
        /// starts, never runs. Selecting here opens the row: its options
        /// show under its line via the VisibleWhenSelected path.
        /// The click leaves keyboard focus where the window's click handler
        /// put it, which is nowhere for a row, so a key the slot maps,
        /// pressed to test the mapping, never reaches the table. Tab reaches
        /// the row from the keyboard. A click on an open row is its
        /// controls' own, and its chevron closes it.</summary>
        private void MappingRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not DataGridRow row || row.DataContext is not MappingItem mi) return;
            if (row.IsSelected || MappingDataGrid == null) return;
            // The line's own buttons act on the row and leave it closed
            // (#574). The chevron opens it by its own handler.
            if (IsInsideButton(e.OriginalSource as DependencyObject, row)) return;
            // A cell records (ListCell_MouseLeftButtonUp), and the fold's
            // cell and an away device's do nothing: none opens the row.
            if (IsInsideListCell(e.OriginalSource as DependencyObject, row)) return;
            MappingDataGrid.SelectedItem = mi;
        }

        /// <summary>Whether an element is a button inside
        /// <paramref name="within"/>, or sits in one. The walk goes up the
        /// visual tree, and up the logical one where an element has no
        /// visual parent: a run of text, or content whose host is not
        /// built yet.</summary>
        internal static bool IsInsideButton(DependencyObject element, DependencyObject within)
        {
            while (element != null && !ReferenceEquals(element, within))
            {
                if (element is ButtonBase) return true;
                DependencyObject parent = element is Visual || element is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : null;
                element = parent ?? LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        /// <summary>The chevron at a row's end opens the row, and closes
        /// the open one. Opening selects the row, which shows its options
        /// under its line. Closing leaves the table with no selection, as
        /// Enter or Space on the row does.</summary>
        private void MappingRowToggle_Click(object sender, RoutedEventArgs e)
        {
            if (MappingDataGrid == null || (sender as FrameworkElement)?.DataContext is not MappingItem mi) return;
            MappingDataGrid.SelectedItem = ReferenceEquals(MappingDataGrid.SelectedItem, mi) ? null : mi;
        }

        /// <summary>Enter/Space on a focused row toggles it open and
        /// closed (#175 phase two item 10), and the keys a slot maps do
        /// nothing there (<see cref="RowKeyAction"/>), as on the tab's closed
        /// pickers (#61). Tab reaches each row, which the row style makes a
        /// Tab stop. Gated on the row itself being the original source so the
        /// same keys keep their stock meaning inside the editor's TextBoxes /
        /// ComboBoxes / CheckBoxes.</summary>
        private void MappingRow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is not DataGridRow) return;
            // An Alt arrow is still an arrow, as on the pickers. Alt+Space is
            // not Space: it opens the window menu.
            if (KeyStaysOutOfMappings(e.Key == Key.System ? e.SystemKey : e.Key))
            {
                e.Handled = true;
                return;
            }
            if (RowKeyAction(e.Key) != MappingRowKeyAction.Toggle) return;
            if (sender is not DataGridRow row || row.DataContext is not MappingItem mi) return;
            if (MappingDataGrid == null) return;
            MappingDataGrid.SelectedItem = row.IsSelected ? null : mi;
            e.Handled = true;
        }

        private void MappingDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not DataGrid grid) return;
            // IsRowSelected mirrors selection for the row template's
            // trigger, which turns the open row's chevron.
            foreach (var removed in e.RemovedItems)
            {
                if (removed is MappingItem rm)
                    rm.IsRowSelected = false;
            }
            foreach (var added in e.AddedItems)
            {
                if (added is MappingItem am)
                    am.IsRowSelected = true;
            }
            // The selected row is the picked control (#574), so the picture's
            // bar and the list open on the same one. A row of the picked
            // control's own family changes no rows under the picture.
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is MappingItem picked
                && DataContext is PadViewModel pickVm)
                pickVm.PickedTarget = picked.TargetSettingName;
            // Opening a row grows it by the details strip, which can push
            // the editor below the fold. Deferred so the strip has been
            // measured before the viewport math runs. In the list only:
            // under the picture every row is laid out and the page holds
            // still, since a scroll there moved the picture out from under
            // the pointer right after a click on one of its controls (seen
            // 2026-11-11).
            bool underPicture = DataContext is PadViewModel viewVm && viewVm.IsButtonsPictureView;
            if (!underPicture && e.AddedItems.Count > 0 && e.AddedItems[0] is MappingItem sel)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                {
                    if (ReferenceEquals(grid.SelectedItem, sel))
                        grid.ScrollIntoView(sel);
                });
            }
        }

        // ─────────────────────────────────────────────
        //  Custom formula visual editor (Issue #61)
        //
        //  Each chip Button in the formula editor's WrapPanel carries
        //  its insert text in Tag. The shared Click handler walks up
        //  to the StackPanel that holds the formula TextBox (named
        //  "CustomFormulaBox") and inserts the chip's text at the
        //  current caret. Preset buttons use a separate handler that
        //  replaces the entire formula (so users can start fresh).
        //  Working with TextBox.Text directly + the bound MappingItem's
        //  CombineExpression keeps the data-binding path clean — no
        //  ComboBox-SelectedItem write-back semantics to fight with.
        // ─────────────────────────────────────────────

        private void FormulaChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string token) return;
            var box = FindFormulaTextBox(btn);
            if (box == null) return;
            int caret = box.CaretIndex;
            string current = box.Text ?? "";
            box.Text = current.Insert(Math.Min(caret, current.Length), token);
            box.CaretIndex = Math.Min(caret + token.Length, box.Text.Length);
            box.Focus();
        }

        // Drag state shared across the chip palette. Single-mouse so
        // a single point + token is enough — no per-button tracking.
        private Point _chipDragStart;
        private bool _chipDragArmed;

        private void FormulaChip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string)
            {
                _chipDragStart = e.GetPosition(null);
                _chipDragArmed = true;
            }
        }

        private void FormulaChip_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_chipDragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(null);
            if (Math.Abs(p.X - _chipDragStart.X) > SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(p.Y - _chipDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                if (sender is Button btn && btn.Tag is string token)
                {
                    // Reset BEFORE DoDragDrop so a quick re-click after
                    // the drag finishes doesn't carry stale state.
                    _chipDragArmed = false;
                    ShellDrop.PauseFor(() => DragDrop.DoDragDrop(btn, token, DragDropEffects.Copy));
                }
            }
        }

        // Action-sequence reorder: drag a step chip within the list to move it,
        // dropping onto another step. Mirrors the chip-palette drag idiom above;
        // the commit is a single Actions.Move so selection and bindings survive.
        private Point _actionDragStart;
        private MacroAction _actionDragItem;

        private void ActionsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _actionDragStart = e.GetPosition(null);
            // A drag takes hold of a step by its head. A press on one of the
            // step's buttons is the button's, and a press among the open
            // step's fields is the field's: it starts no drag, or a hand that
            // moves while it presses a step's remove, drags a slider or
            // selects text in a box would carry the step off.
            var pressed = e.OriginalSource as DependencyObject;
            _actionDragItem = IsOffAStepsHead(pressed) ? null : ActionFromVisual(pressed);
        }

        /// <summary>Whether an element of a step stands in one of the step's
        /// buttons or among its fields, and so not on the head a drag takes
        /// hold of.</summary>
        internal static bool IsOffAStepsHead(DependencyObject d)
        {
            while (d != null && d is not ListBoxItem)
            {
                if (d is System.Windows.Controls.Primitives.ButtonBase || d is FrameworkElement { Name: "Fields" }) return true;
                d = PadForge.Common.TreeWalk.Parent(d);
            }
            return false;
        }

        /// <summary>The keys the list of steps moves its pick by.</summary>
        internal static bool MovesTheListsPick(Key key)
            => key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End;

        // A key that reaches the open step's fields' own panel was taken by
        // no field. Left to go on, an arrow pressed in a number box would
        // move the list's pick, which closes the step being edited.
        private void StepFields_KeyDown(object sender, KeyEventArgs e)
        {
            if (MovesTheListsPick(e.Key)) e.Handled = true;
        }

        private void ActionsList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_actionDragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(null);
            if (Math.Abs(p.X - _actionDragStart.X) > SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(p.Y - _actionDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                var item = _actionDragItem;
                _actionDragItem = null; // reset before the modal DoDragDrop
                DragDrop.DoDragDrop((DependencyObject)sender, item, DragDropEffects.Move);
            }
        }

        private void ActionsList_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(typeof(MacroAction)) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void ActionsList_Drop(object sender, DragEventArgs e)
        {
            if (sender is not ListBox lb) return;
            if (e.Data.GetData(typeof(MacroAction)) is not MacroAction dragged) return;
            if (lb.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<MacroAction> actions) return;
            int oldIndex = actions.IndexOf(dragged);
            if (oldIndex < 0) return;
            var target = ActionFromVisual(lb.InputHitTest(e.GetPosition(lb)) as DependencyObject);
            int newIndex = target != null ? actions.IndexOf(target) : actions.Count - 1;
            if (newIndex < 0 || newIndex == oldIndex) return;
            actions.Move(oldIndex, newIndex);
            lb.SelectedItem = dragged;
        }

        // The keyboard path for the same reorder: Alt+Up and Alt+Down move
        // the selected step one place, with the single Actions.Move the drag
        // commits, and the step keeps the focus.
        private void ActionsList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not ListBox lb) return;
            // Only with the focus on the step itself. In one of the open
            // step's fields the keys are the field's: Alt+Down opens a picker.
            if (e.OriginalSource is not ListBoxItem) return;
            int step = ReorderStep(Keyboard.Modifiers, e.Key, e.SystemKey);
            if (step == 0) return;
            e.Handled = true;
            if (lb.SelectedItem is not MacroAction selected) return;
            if (lb.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<MacroAction> actions) return;
            if (!MoveStep(actions, selected, step)) return;
            lb.SelectedItem = selected;
            lb.ScrollIntoView(selected);
            // After layout, once the moved step's container is in place.
            lb.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                (lb.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem)?.Focus()));
        }

        /// <summary>How far Alt+Up (-1) or Alt+Down (+1) moves a step, or 0 for
        /// any other key. With Alt held, WPF reports an arrow as Key.System
        /// and the arrow itself in SystemKey.</summary>
        internal static int ReorderStep(ModifierKeys modifiers, Key key, Key systemKey)
        {
            if (modifiers != ModifierKeys.Alt) return 0;
            Key arrow = key == Key.System ? systemKey : key;
            return arrow == Key.Up ? -1 : arrow == Key.Down ? 1 : 0;
        }

        /// <summary>Moves an item one step with the collection's own Move, so
        /// selection and bindings survive. False at either end.</summary>
        internal static bool MoveStep<T>(System.Collections.ObjectModel.ObservableCollection<T> items, T item, int step)
        {
            int oldIndex = items.IndexOf(item);
            int newIndex = oldIndex + step;
            if (oldIndex < 0 || step == 0 || newIndex < 0 || newIndex >= items.Count) return false;
            items.Move(oldIndex, newIndex);
            return true;
        }

        private static MacroAction ActionFromVisual(DependencyObject d)
        {
            // TreeWalk, not VisualTreeHelper: both callers seed this from
            // OriginalSource / InputHitTest, which can report an inline Run,
            // and GetParent throws on ContentElements (#333).
            while (d != null && d is not ListBoxItem)
                d = PadForge.Common.TreeWalk.Parent(d);
            return (d as ListBoxItem)?.DataContext as MacroAction;
        }

        private void FormulaPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string formula) return;
            var box = FindFormulaTextBox(btn);
            if (box == null) return;
            box.Text = formula;
            box.CaretIndex = formula.Length;
            box.Focus();
        }

        private static TextBox FindFormulaTextBox(DependencyObject start)
        {
            // Walk up the visual tree until we find the FormulaEditor
            // StackPanel that hosts the named TextBox + chip palette.
            // Templated namescopes mean FindName from the Button's
            // own scope might not see siblings reliably — searching
            // the parent's descendants is robust.
            var node = VisualTreeHelper.GetParent(start);
            while (node != null)
            {
                if (node is FrameworkElement fe && fe.Name == "FormulaEditor")
                    return FindDescendantByName<TextBox>(fe, "CustomFormulaBox");
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private static T FindDescendantByName<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T t && t.Name == name) return t;
                var deeper = FindDescendantByName<T>(child, name);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }

    /// <summary>Lightweight wrapper for device axis combo items with localized display name.</summary>
    internal class AxisPickerItem
    {
        public AxisPickerItem(int inputIndex, string displayName)
        {
            InputIndex = inputIndex;
            DisplayName = displayName;
        }
        public int InputIndex { get; }
        public string DisplayName { get; }
        public override string ToString() => DisplayName;
    }

    /// <summary>Two-way 0..1 fraction (setting units) to 0..100 percent
    /// (display) for the Touchpad group's DZ-idiom rows (#175 item 15).
    /// ConvertBack takes a double from sliders and a string from the
    /// percent edit boxes. Unparseable text leaves the source untouched.</summary>
    public sealed class FractionToPercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is double d ? d * 100.0 : Binding.DoNothing;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // NaN or infinity typed into the box leaves the source untouched.
            if (value is double d) return double.IsFinite(d) ? d / 100.0 : Binding.DoNothing;
            return value is string s
                   && double.TryParse(s, NumberStyles.Float, culture, out double p)
                   && double.IsFinite(p)
                ? p / 100.0
                : Binding.DoNothing;
        }
    }
}
