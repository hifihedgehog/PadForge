using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.Views
{
    /// <summary>The Devices page (#574): a title with the count of devices
    /// connected, a search and the Show and connection segments, one list
    /// card (a table of the devices connected now, then the ones PadForge
    /// remembers folded to a line), and the selected device's
    /// panel of up to six cards: the device's picture, facts and the
    /// controllers that use it, its test, its SDL Mapping for a joystick,
    /// its settings and tools, the settings a plugin declared for a
    /// plugin's device, and its details. Wide, the list and the panel scroll
    /// on their own. Narrower than the two need, the panel stands under the
    /// list and the page scrolls whole.</summary>
    public partial class DevicesPage : UserControl
    {
        /// <summary>Static InputService reference wired by MainWindow at
        /// startup so the per-device calibrate-gyro button can reach the
        /// shared <see cref="PadForge.Services.GyroCalibratorService"/>
        /// instance and resolve the selected UserDevice. Same pattern as
        /// PadPage.Recorder.</summary>
        public static PadForge.Services.InputService InputService { get; set; }

        public DevicesPage()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            SizeChanged += (_, e) => ApplyLayout(IsStacked(e.NewSize.Width));
            // Nothing here selects a device as the page is shown (owner,
            // 2026-11-18). A device is selected by a pick in a list or by a
            // request that names it (ShowDevice), never by the page itself.

            // A list's rows change when its view arrives through the
            // binding, when the segment or the search filters it, and when
            // a row moves to another list. The lists live as long as the
            // page. Esc lets go of the pick (#611).
            foreach (var list in Lists)
            {
                ((INotifyCollectionChanged)list.Items).CollectionChanged += OnListViewChanged;
                list.PreviewKeyDown += DeviceList_PreviewKeyDown;
            }
            // The Used By chips are numbered each time their containers are made.
            UsedByChips.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (UsedByChips.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                    NumberUsedBy();
            };
            // So are those of several picked devices, their label not counted.
            BatchUsedByChips.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (BatchUsedByChips.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                    PadForge.Common.ListItemPeers.Number(BatchUsedByChips, item => !ReferenceEquals(item, BatchUsedByLabel));
            };
        }

        /// <summary>Numbers the Used By chips for a screen reader: a chip's
        /// place among the chips and how many there are, the New Controller
        /// button among them while it shows. The label that leads the chips
        /// is one of the list's items, so that it wraps with them, and is
        /// not counted.</summary>
        internal void NumberUsedBy()
        {
            bool canAdd = (DataContext as ViewModels.DevicesViewModel)?.CanAddController == true;
            PadForge.Common.ListItemPeers.Number(UsedByChips,
                item => !ReferenceEquals(item, UsedByLabel) && (canAdd || !ReferenceEquals(item, NewControllerChip.Parent)));
        }

        /// <summary>Raised by Use It on a row and by New Controller under Used
        /// By, with the device and the button that asked. MainWindow answers
        /// by opening Add a Controller with the device picked to drive the
        /// new controller, as for Home's offer.</summary>
        public event EventHandler<(Guid Device, FrameworkElement Anchor)> NewControllerRequested;

        // ── Layout ──

        internal const double PageSide = 36, PageFoot = 36, ListMin = 520, BodyGap = 16, PanelWidth = 372;

        /// <summary>The board's wrap: the list (basis 520) and the panel (372)
        /// share a line while the content, the page less 36 a side, holds both
        /// and the 16 between.</summary>
        internal static bool IsStacked(double pageWidth) => pageWidth - 2 * PageSide < ListMin + BodyGap + PanelWidth;

        /// <summary>The search box's width: basis 220, at most 320. Beside the
        /// segments it takes what the line leaves, and alone on its line it
        /// takes the line, up to 320.</summary>
        internal static double SearchWidth(double rowWidth, double segmentWidth)
            => rowWidth >= 220 + 16 + segmentWidth ? Math.Min(320, rowWidth - 16 - segmentWidth) : Math.Min(320, Math.Max(0, rowWidth));

        /// <summary>The link as Copy Details writes it, the same in every
        /// language, or null where the row has none.</summary>
        internal static string DossierLink(PadForge.Common.DeviceLink link)
            => link switch
            {
                PadForge.Common.DeviceLink.Bluetooth => "BT",
                PadForge.Common.DeviceLink.Usb => "USB",
                PadForge.Common.DeviceLink.Ps2 => "PS/2",
                PadForge.Common.DeviceLink.I2c => "I2C",
                _ => null,
            };

        /// <summary>The least width of the list card that holds Link and
        /// Battery as columns of the table: the columns and the row's
        /// insets take 482, which leaves a name 214.</summary>
        internal const double TableMin = 696;

        /// <summary>Whether a list card of this width shows Link and Battery
        /// as columns. Narrower, each row shows the two after its type.</summary>
        internal static bool IsWide(double listWidth) => listWidth >= TableMin;

        /// <summary>Whether the list is wide enough for the table's Link and
        /// Battery columns. The list card sets it by its own width, and
        /// every row and the table's head read it.</summary>
        public static readonly DependencyProperty IsWideTableProperty = DependencyProperty.RegisterAttached(
            "IsWideTable", typeof(bool), typeof(DevicesPage),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetIsWideTable(DependencyObject element) => (bool)element.GetValue(IsWideTableProperty);

        public static void SetIsWideTable(DependencyObject element, bool value) => element.SetValue(IsWideTableProperty, value);

        /// <summary>The list card's width decides the table's form. The
        /// card's width is the page's, whatever its rows hold, so the form
        /// cannot change the width that chose it.</summary>
        private void ListCard_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged) return;
            bool wide = IsWide(e.NewSize.Width);
            if (GetIsWideTable(DeviceListCard) != wide) SetIsWideTable(DeviceListCard, wide);
        }

        private bool? _stacked;

        /// <summary>The two layouts. Wide, the list and the panel each scroll in
        /// their own column under the fixed title and filter row, and each
        /// scroll bar lies in a padding, never on a card. Stacked, the panel
        /// stands under the list and the body scrolls whole.</summary>
        private void ApplyLayout(bool stacked)
        {
            if (_stacked == stacked) return;
            _stacked = stacked;
            BodyScroll.VerticalScrollBarVisibility = stacked ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            BodyScroll.Padding = stacked ? new Thickness(PageSide, 0, PageSide, PageFoot) : new Thickness(0);
            PanelColumn.Width = new GridLength(stacked ? 0 : PanelWidth + PageSide);
            ListRow.Height = stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            StackGapRow.Height = new GridLength(stacked ? BodyGap : 0);
            PanelRow.Height = stacked ? GridLength.Auto : new GridLength(0);
            ListScroll.VerticalScrollBarVisibility = stacked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            ListScroll.Padding = stacked ? new Thickness(0) : new Thickness(PageSide, 0, BodyGap, PageFoot);
            Grid.SetRow(PanelScroll, stacked ? 2 : 0);
            Grid.SetColumn(PanelScroll, stacked ? 0 : 1);
            PanelScroll.VerticalScrollBarVisibility = stacked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            PanelScroll.Padding = stacked ? new Thickness(0) : new Thickness(0, 0, PageSide, PageFoot);
        }

        private void FilterRow_SizeChanged(object sender, SizeChangedEventArgs e)
            => DeviceSearchBox.Width = SearchWidth(FilterRow.ActualWidth,
                SegmentsWidth(FilterRow.ActualWidth, ShowSegments.ActualWidth, ConnectionSegments.ActualWidth));

        /// <summary>What the segments take beside the search box on its
        /// line: the Show segments and the connection segments where the
        /// line holds both beside a box of 220, and the Show segments alone
        /// where it does not, so the connection segments go to the next
        /// line.</summary>
        internal static double SegmentsWidth(double rowWidth, double showWidth, double connectionWidth)
            => rowWidth >= 220 + 16 + showWidth + 16 + connectionWidth ? showWidth + 16 + connectionWidth : showWidth;

        // ── The lists ──

        /// <summary>A Show segment's Tag is the filter it picks.</summary>
        private void Filter_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement segment && segment.Tag is string tag
                && Enum.TryParse(tag, out ViewModels.DeviceFilter filter)
                && DataContext is ViewModels.DevicesViewModel vm)
                vm.Filter = filter;
        }

        /// <summary>A connection segment's Tag is the connection it picks.</summary>
        private void Connection_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement segment && segment.Tag is string tag
                && Enum.TryParse(tag, out ViewModels.DeviceConnection connection)
                && DataContext is ViewModels.DevicesViewModel vm)
                vm.Connection = connection;
        }

        private bool _syncingSelection;

        /// <summary>The page's three lists, in the order they stand: the
        /// main list, the Not Connected fold and the Hidden fold (#611).</summary>
        private ListBox[] Lists => new[] { MainList, NotConnectedList, HiddenList };

        /// <summary>A pick in any list is the page's pick (#611). A plain
        /// click or arrow picks in that list alone, and the other lists let
        /// go. Ctrl or Shift adds to what the other lists hold, so a pick
        /// can take rows from the main list and a fold at once. The pick
        /// keeps the lists' order. In the stacked layout the panel's first
        /// card comes into view.</summary>
        private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection || DataContext is not ViewModels.DevicesViewModel vm || sender is not ListBox changed) return;
            bool adding = (PadForge.Controls.HeldModifiers.Now & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            // A list drops its picks when its view is read again (a filter, a
            // row that moved to another list), and that is no pick of the
            // user's, with Ctrl or Shift held or not: every row it drops has
            // left the list. The pick stays the view model's, and
            // SyncListSelection puts it back once the list has its rows.
            if (e.AddedItems.Count == 0 && AllLeft(changed, e.RemovedItems)) return;
            // With no Ctrl or Shift, the rows just picked are the pick, as a
            // plain click makes them: a program that selects a row (the
            // guided walk, a screen reader's Select) picks that row, not that
            // row beside what the list held. An arrow onto one of several
            // picked rows picks nothing new and lets go of the others, so
            // what the list still holds is the pick then.
            bool takesAll = adding || e.AddedItems.Count == 0;
            var picked = new List<ViewModels.DeviceRowViewModel>();
            foreach (var list in Lists)
            {
                if (!adding && !ReferenceEquals(list, changed)) continue;
                foreach (object item in list.Items)
                    if (item is ViewModels.DeviceRowViewModel row
                        && (takesAll ? list.SelectedItems.Contains(row) : e.AddedItems.Contains(row)))
                        picked.Add(row);
            }
            vm.SetPicked(picked);
            if (!adding) SyncListSelection();
            if (_stacked == true && (!adding || e.AddedItems.Count > 0))
            {
                if (vm.IsBatch) BatchCard.BringIntoView();
                else IdentityCard.BringIntoView();
            }
        }

        /// <summary>Whether every row a list let go of has left the list,
        /// as a view read again drops them.</summary>
        private static bool AllLeft(ListBox list, System.Collections.IList removed)
        {
            foreach (object row in removed)
                if (list.Items.Contains(row)) return false;
            return true;
        }

        /// <summary>The lists share one pick, the view model's: each list
        /// shows picked the rows of it that it holds, and nothing else. A
        /// list's picks are set here, never bound two ways.</summary>
        private void SyncListSelection()
        {
            if (DataContext is not ViewModels.DevicesViewModel vm) return;
            _syncingSelection = true;
            try
            {
                foreach (var list in Lists)
                {
                    var want = vm.PickedDevices.Where(d => list.Items.Contains(d)).ToList();
                    var have = list.SelectedItems.OfType<ViewModels.DeviceRowViewModel>().ToList();
                    if (want.Count == have.Count && want.All(have.Contains)) continue;
                    list.SelectedItems.Clear();
                    foreach (var row in want) list.SelectedItems.Add(row);
                }
            }
            finally
            {
                _syncingSelection = false;
            }
        }

        /// <summary>Esc lets go of the pick (#611), while one of the lists has
        /// the keyboard.</summary>
        private void DeviceList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || DataContext is not ViewModels.DevicesViewModel vm || vm.PickedCount == 0) return;
            vm.SetPicked(null);
            SyncListSelection();
            e.Handled = true;
        }

        /// <summary>Brings a device to the page, for a search result that
        /// names it (#574): the segments and the search box stop hiding it,
        /// it becomes the selected device, the folded list that holds it
        /// opens, and its row comes into view.</summary>
        internal void ShowDevice(ViewModels.DeviceRowViewModel row)
        {
            if (row == null || DataContext is not ViewModels.DevicesViewModel vm) return;
            vm.EnsureListViews();
            if (ListOf(row) == null)
            {
                vm.SearchText = string.Empty;
                vm.Filter = ViewModels.DeviceFilter.All;
                vm.Connection = ViewModels.DeviceConnection.All;
            }
            vm.SelectedDevice = row;
            // The lists take a changed filter at the next layout, so the
            // row is found then.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var list = ListOf(row);
                if (list == null) return;
                if (ReferenceEquals(list, NotConnectedList)) NotConnectedFold.IsExpanded = true;
                if (ReferenceEquals(list, HiddenList)) HiddenFold.IsExpanded = true;
                SyncListSelection();
                list.UpdateLayout();
                list.ScrollIntoView(row);
            }));
        }

        /// <summary>
        /// The control that keeps a device's row out of both lists now, for a
        /// walk of the guided pointer (#600 item 7), which rings it for the
        /// user to clear or pick: the Show segment's All while the Show
        /// segment leaves the row's kind out, the connection segment's All
        /// while that segment leaves the row out, then the search box while
        /// its words match nothing the row says. Null while a list holds the
        /// row. A walk never empties the search or changes a segment, and
        /// <see cref="ShowDevice"/>, which does both, is Search's landing and
        /// a program's plain show.
        /// </summary>
        internal FrameworkElement HiderOf(ViewModels.DeviceRowViewModel row)
        {
            if (row == null || DataContext is not ViewModels.DevicesViewModel vm || ListOf(row) != null) return null;
            if (vm.Filter != ViewModels.DeviceFilter.All && ViewModels.DevicesViewModel.FilterOf(row.DeviceTypeKey) != vm.Filter)
                return SegmentOf(ShowSegments, nameof(ViewModels.DeviceFilter.All));
            if ((vm.Connection == ViewModels.DeviceConnection.Connected && !row.IsOnline)
                || (vm.Connection == ViewModels.DeviceConnection.NotConnected && row.IsOnline))
                return SegmentOf(ConnectionSegments, nameof(ViewModels.DeviceConnection.All));
            // Both segments let the row through, so the search is what
            // leaves it out. A list not yet in step with a row that just
            // changed is no search's doing, and has nothing to ring.
            return string.IsNullOrWhiteSpace(vm.SearchText) ? null : DeviceSearchBox;
        }

        /// <summary>A segment of a track by the Tag that names its
        /// choice.</summary>
        private static RadioButton SegmentOf(FrameworkElement track, string tag)
            => PadForge.Search.SearchLocator.LogicalDescendants(track).OfType<RadioButton>()
                .FirstOrDefault(segment => string.Equals(segment.Tag as string, tag, StringComparison.Ordinal));

        /// <summary>The list that holds a device's row now, or null while the
        /// segment or the search hides it.</summary>
        private ListBox ListOf(ViewModels.DeviceRowViewModel row)
        {
            foreach (var list in Lists)
                if (list.Items.Contains(row)) return list;
            return null;
        }

        /// <summary>A list's rows changed: its view arrived, the segment or the
        /// search filtered it, or a row moved to another list and left its old
        /// list's pick behind. The picks are set again once the lists have
        /// their rows.</summary>
        private void OnListViewChanged(object sender, NotifyCollectionChangedEventArgs e)
            => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncListSelection));

        /// <summary>Use It on a row: Add a Controller opens, and the
        /// controller made there takes the row's device.</summary>
        private void UseIt_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement button && button.DataContext is ViewModels.DeviceRowViewModel row)
                NewControllerRequested?.Invoke(this, (row.InstanceGuid, button));
        }

        /// <summary>New Controller under Used By, for the selected device.</summary>
        private void NewController_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement button && DataContext is ViewModels.DevicesViewModel { SelectedDevice: { } row })
                NewControllerRequested?.Invoke(this, (row.InstanceGuid, button));
        }

        /// <summary>The full readout is the Test Inputs card's body, or for a
        /// device in the gamepad layout it stands under More, below the
        /// compact test. Its parts keep their names, so the dot updaters and
        /// the MIDI previews reach them wherever it stands.</summary>
        private void PlaceRawView(bool gamepad)
        {
            Border host = gamepad ? RawMoreHost : RawPlainHost;
            if (ReferenceEquals(RawFullView.Parent, host)) return;
            if (RawFullView.Parent is Border old) old.Child = null;
            host.Child = RawFullView;
        }

        // v3.3: gyro UI moved to the pad page's Gyro group. The Calibrate
        // / Reset buttons + tuning sliders + live rate readout live there
        // now, gated per-(device, slot) like FFB / Adaptive Triggers /
        // Lighting. The Devices page intentionally has no gyro UI: it's
        // the device-discovery surface, not the binding-config surface.

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is ViewModels.DevicesViewModel oldVm)
            {
                oldVm.PropertyChanged -= OnVmPropertyChanged;
                oldVm.ConfirmUnassign = null;
            }
            if (e.NewValue is ViewModels.DevicesViewModel newVm)
            {
                newVm.PropertyChanged += OnVmPropertyChanged;
                newVm.ConfirmUnassign = AskToUnassign;
                // The views are made here, on the page's thread.
                newVm.EnsureListViews();
                // A CollectionContainer is outside the tree, so a binding could
                // not reach the chips: they are handed over here, as Home hands
                // its controller cards.
                UsedByContainer.Collection = newVm.ActiveSlotItems;
                BatchUsedByContainer.Collection = newVm.BatchSlotItems;
                PlaceRawView(newVm.ShowGamepadTest);
                SyncListSelection();
            }
        }

        private void OnVmPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ViewModels.DevicesViewModel.SelectedDevice)
                || e.PropertyName == nameof(ViewModels.DevicesViewModel.PickedDevices))
            {
                SyncListSelection();
                return;
            }
            if (e.PropertyName == nameof(ViewModels.DevicesViewModel.ShowGamepadTest))
            {
                if (DataContext is ViewModels.DevicesViewModel shown)
                    PlaceRawView(shown.ShowGamepadTest);
                return;
            }
            if (e.PropertyName == nameof(ViewModels.DevicesViewModel.CanAddController))
            {
                NumberUsedBy();
                return;
            }
            if (e.PropertyName == nameof(ViewModels.DevicesViewModel.IsMidiDevice))
            {
                var vm = DataContext as ViewModels.DevicesViewModel;
                if (vm != null && vm.IsMidiDevice)
                {
                    MidiNotesPreview.BindInput(() => vm.LiveMidi, Views.MidiPreviewView.InputSection.Notes);
                    MidiCcPreview.BindInput(() => vm.LiveMidi, Views.MidiPreviewView.InputSection.Ccs);
                }
                else
                {
                    MidiNotesPreview.UnbindInput();
                    MidiCcPreview.UnbindInput();
                }
                return;
            }

            if (e.PropertyName is nameof(ViewModels.DevicesViewModel.TouchpadX0)
                              or nameof(ViewModels.DevicesViewModel.TouchpadY0)
                              or nameof(ViewModels.DevicesViewModel.TouchpadX1)
                              or nameof(ViewModels.DevicesViewModel.TouchpadY1)
                              or nameof(ViewModels.DevicesViewModel.TouchpadX2)
                              or nameof(ViewModels.DevicesViewModel.TouchpadY2)
                              or nameof(ViewModels.DevicesViewModel.TouchpadX3)
                              or nameof(ViewModels.DevicesViewModel.TouchpadY3)
                              or nameof(ViewModels.DevicesViewModel.TouchpadX4)
                              or nameof(ViewModels.DevicesViewModel.TouchpadY4)
                              or nameof(ViewModels.DevicesViewModel.TouchpadDown0)
                              or nameof(ViewModels.DevicesViewModel.TouchpadDown1)
                              or nameof(ViewModels.DevicesViewModel.TouchpadDown2)
                              or nameof(ViewModels.DevicesViewModel.TouchpadDown3)
                              or nameof(ViewModels.DevicesViewModel.TouchpadDown4))
            {
                UpdateTouchpadDots();
            }
            else if (e.PropertyName is nameof(ViewModels.DevicesViewModel.FalconDotX)
                                   or nameof(ViewModels.DevicesViewModel.FalconDotY)
                                   or nameof(ViewModels.DevicesViewModel.IsFalconDevice))
            {
                UpdateFalconDot();
            }
            else if (e.PropertyName is nameof(ViewModels.DevicesViewModel.Pad2X0)
                              or nameof(ViewModels.DevicesViewModel.Pad2Y0)
                              or nameof(ViewModels.DevicesViewModel.Pad2X1)
                              or nameof(ViewModels.DevicesViewModel.Pad2Y1)
                              or nameof(ViewModels.DevicesViewModel.Pad2X2)
                              or nameof(ViewModels.DevicesViewModel.Pad2Y2)
                              or nameof(ViewModels.DevicesViewModel.Pad2X3)
                              or nameof(ViewModels.DevicesViewModel.Pad2Y3)
                              or nameof(ViewModels.DevicesViewModel.Pad2X4)
                              or nameof(ViewModels.DevicesViewModel.Pad2Y4)
                              or nameof(ViewModels.DevicesViewModel.Pad2Down0)
                              or nameof(ViewModels.DevicesViewModel.Pad2Down1)
                              or nameof(ViewModels.DevicesViewModel.Pad2Down2)
                              or nameof(ViewModels.DevicesViewModel.Pad2Down3)
                              or nameof(ViewModels.DevicesViewModel.Pad2Down4))
            {
                UpdateTouchpad2Dots();
            }
        }

        private void UpdateTouchpadDots()
        {
            if (DataContext is not ViewModels.DevicesViewModel vm) return;
            if (TouchpadPreviewBorder.Visibility != Visibility.Visible) return;

            double w = TouchpadPreviewBorder.ActualWidth;
            double h = TouchpadPreviewBorder.ActualHeight;
            if (w <= 0 || h <= 0) return;

            // Up to 5 simultaneous contacts (Windows PTP max). SDL
            // gamepad touchpads typically expose 1-2 so slots 2-4
            // stay invisible there; the bridge in InputService writes
            // Down=false for missing slots which hides their dots
            // via the XAML BoolToVisibility binding.
            Canvas.SetLeft(TouchpadDot0, vm.TouchpadX0 * w - 7);
            Canvas.SetTop(TouchpadDot0, vm.TouchpadY0 * h - 7);
            Canvas.SetLeft(TouchpadDot1, vm.TouchpadX1 * w - 7);
            Canvas.SetTop(TouchpadDot1, vm.TouchpadY1 * h - 7);
            if (TouchpadDot2 != null)
            {
                Canvas.SetLeft(TouchpadDot2, vm.TouchpadX2 * w - 7);
                Canvas.SetTop(TouchpadDot2, vm.TouchpadY2 * h - 7);
            }
            if (TouchpadDot3 != null)
            {
                Canvas.SetLeft(TouchpadDot3, vm.TouchpadX3 * w - 7);
                Canvas.SetTop(TouchpadDot3, vm.TouchpadY3 * h - 7);
            }
            if (TouchpadDot4 != null)
            {
                Canvas.SetLeft(TouchpadDot4, vm.TouchpadX4 * w - 7);
                Canvas.SetTop(TouchpadDot4, vm.TouchpadY4 * h - 7);
            }
        }

        /// <summary>The Falcon handle's dot (#521), placed as the touchpad
        /// dots are. The square lays out after IsFalconDevice shows it, so
        /// its size change places the dot too.</summary>
        private void UpdateFalconDot()
        {
            if (DataContext is not ViewModels.DevicesViewModel vm || !vm.IsFalconDevice) return;
            double w = FalconPreviewBorder.ActualWidth;
            double h = FalconPreviewBorder.ActualHeight;
            if (w <= 0 || h <= 0) return;
            Canvas.SetLeft(FalconDot, vm.FalconDotX * w - 7);
            Canvas.SetTop(FalconDot, vm.FalconDotY * h - 7);
        }

        private void FalconPreviewBorder_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFalconDot();

        // Second touchpad surface (multi-pad devices). Mirrors UpdateTouchpadDots
        // for the Pad2* finger slots inside Touchpad2PreviewBorder.
        private void UpdateTouchpad2Dots()
        {
            if (DataContext is not ViewModels.DevicesViewModel vm) return;
            if (Touchpad2PreviewBorder.Visibility != Visibility.Visible) return;

            double w = Touchpad2PreviewBorder.ActualWidth;
            double h = Touchpad2PreviewBorder.ActualHeight;
            if (w <= 0 || h <= 0) return;

            Canvas.SetLeft(Pad2Dot0, vm.Pad2X0 * w - 7);
            Canvas.SetTop(Pad2Dot0, vm.Pad2Y0 * h - 7);
            Canvas.SetLeft(Pad2Dot1, vm.Pad2X1 * w - 7);
            Canvas.SetTop(Pad2Dot1, vm.Pad2Y1 * h - 7);
            if (Pad2Dot2 != null) { Canvas.SetLeft(Pad2Dot2, vm.Pad2X2 * w - 7); Canvas.SetTop(Pad2Dot2, vm.Pad2Y2 * h - 7); }
            if (Pad2Dot3 != null) { Canvas.SetLeft(Pad2Dot3, vm.Pad2X3 * w - 7); Canvas.SetTop(Pad2Dot3, vm.Pad2Y3 * h - 7); }
            if (Pad2Dot4 != null) { Canvas.SetLeft(Pad2Dot4, vm.Pad2X4 * w - 7); Canvas.SetTop(Pad2Dot4, vm.Pad2Y4 * h - 7); }
        }

        /// <summary>Test Rumble, the identify buzz (#293): route through
        /// InputService, which picks the sole-writer lane for mapped devices
        /// and the direct train for unmapped ones.</summary>
        private void IdentifyDevice_Click(object sender, RoutedEventArgs e)
        {
            // The button is on the panel's first card, so the target is the
            // SELECTED device (the panel's whole context), not a row.
            if (DataContext is ViewModels.DevicesViewModel vm && vm.SelectedDevice != null)
                InputService?.IdentifyDevice(vm.SelectedDevice.InstanceGuid);
        }

        /// <summary>Remove Device: the X at a row's end removes that row's
        /// device, and the button in the Details card the selected device.
        /// The device the confirm names is the one removed, and another
        /// selected device stays selected.</summary>
        private void RemoveDevice_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DevicesViewModel vm) return;
            var device = (sender as FrameworkElement)?.DataContext as ViewModels.DeviceRowViewModel ?? vm.SelectedDevice;
            if (device == null) return;

            // Destructive-verb guard (#175 phase 2 item 1b): one click
            // deleted the device record plus its settings. Same shared
            // confirm as a Home card's Delete. The body names the device
            // the row holds and states the settings are forgotten.
            bool confirmed = ConfirmDialog.Show(
                Window.GetWindow(this),
                Strings.Instance.Devices_RemoveConfirmTitle,
                string.Format(Strings.Instance.Devices_RemoveConfirm_Format, device.DeviceName),
                Strings.Instance.Common_Remove);
            if (!confirmed) return;
            RemoveRows(vm, new[] { device });
        }

        /// <summary>Remove Devices, on the panel for several devices (#611):
        /// one confirm for all of them, then each removed as one is.</summary>
        private void RemoveDevices_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DevicesViewModel vm || !vm.IsBatch) return;
            var devices = vm.PickedDevices.ToList();
            bool confirmed = ConfirmDialog.Show(
                Window.GetWindow(this),
                Strings.Instance.Devices_RemoveDevices,
                string.Format(Strings.Instance.Devices_RemoveDevicesConfirm_Format, devices.Count),
                Strings.Instance.Common_Remove);
            if (!confirmed) return;
            RemoveRows(vm, devices);
        }

        /// <summary>A click on a lit chip beside Used By asks what the X on
        /// the controller's page asks, and says the same: it takes the device
        /// off the controller and its inputs out of the mappings there.</summary>
        private bool AskToUnassign(int padIndex, IReadOnlyList<ViewModels.DeviceRowViewModel> devices)
        {
            if (DataContext is not ViewModels.DevicesViewModel vm) return true;
            bool hidingEnds = devices.Any(d => SettingsManager.GetAssignedSlots(d.InstanceGuid).All(s => s == padIndex)
                && SettingsManager.FindDeviceByInstanceGuid(d.InstanceGuid) is { } ud
                && (ud.HidHideEnabled || ud.ConsumeInputEnabled));
            return PadPage.ConfirmUnassign(Window.GetWindow(this), PadPage.UnassignQuestionFor(
                string.Join(Strings.Instance.Search_WhereSeparator, devices.Select(d => d.DeviceName)),
                vm.ActiveSlotItems.FirstOrDefault(c => c.PadIndex == padIndex)?.Label,
                lastController: hidingEnds, hidingOn: hidingEnds));
        }

        /// <summary>Whether a row is a DualShock 3, and whether it is of the
        /// PS Move family, whose pairings a removal clears.</summary>
        internal static (bool Ds3, bool MoveFamily) PairingFamilies(ViewModels.DeviceRowViewModel device)
        {
            bool sony = device.VendorId == PadForge.Services.Ds3PairingService.DS3_VID;
            return (sony && device.ProductId == PadForge.Services.Ds3PairingService.DS3_PID,
                sony && (device.ProductId == PadForge.Services.Ds3PairingService.MOVE_PID
                         || device.ProductId == PadForge.Services.Ds3PairingService.NAV_PID));
        }

        /// <summary>Removes the rows, their records and their settings. A
        /// DualShock 3 or a PS Move family controller among them has its
        /// pairing cleared too. Each family's clear takes one claim before the
        /// rows go and runs once after: UnpairAllDs3 clears every DS3 pairing
        /// and releases one claim, and UnpairAllMoveFamily clears the family
        /// and releases one claim on each of the two services, so two DS3s
        /// take one claim and one clear, exactly as one does.</summary>
        private static void RemoveRows(ViewModels.DevicesViewModel vm, IReadOnlyList<ViewModels.DeviceRowViewModel> devices)
        {
            bool isDs3 = false, isMoveFamily = false;
            foreach (var device in devices)
            {
                var (ds3, move) = PairingFamilies(device);
                isDs3 |= ds3;
                isMoveFamily |= move;
            }

            // Detach a live pad before pulling its row, so the still-connected
            // pad can't blip back into the list while its pairing is cleared.
            if (isDs3) PadForge.Common.Input.Ds3DirectService.SuppressAndRelease();
            if (isMoveFamily)
            {
                PadForge.Common.Input.PsMoveDirectService.SuppressAndRelease();
                PadForge.Common.Input.Ds3DirectService.SuppressAndRelease();
            }

            try
            {
                foreach (var device in devices)
                    vm.RemoveDevice(device);
            }
            finally
            {
                // A DualShock 3 lives on in the Bluetooth stack after its row is
                // removed (BthPS3 remembered-device record + link key), so it
                // would silently reconnect. "Forget" should mean forgotten:
                // clear its pairing too, on a background thread, since the
                // clear cycles the radio. Runs even if the row removal threw,
                // because UnpairAllDs3's finally is the ONLY thing that
                // releases the suppress gate set above. Skipping it would
                // strand every DS3, unable to reconnect for the process
                // lifetime.
                if (isDs3)
                {
                    System.Threading.Tasks.Task.Run(
                        () => new PadForge.Services.Ds3PairingService().UnpairAllDs3());
                }
                // Not else: Remove Devices can take a DS3 and a Move together,
                // and each family's claims are released by its own clear. One
                // row is never both.
                if (isMoveFamily)
                {
                    // Adopts and releases BOTH suppress claims taken above
                    // (UnpairAllMoveFamily's finally), mirroring the DS3 contract.
                    System.Threading.Tasks.Task.Run(
                        () => new PadForge.Services.Ds3PairingService().UnpairAllMoveFamily());
                }
            }
        }

        /// <summary>
        /// Handles the HidHide / ConsumeInput / ForceRaw toggle clicks. Uses the
        /// Click event, not Checked/Unchecked, so it fires only on real user
        /// interaction. The Checked event also fired when the TwoWay binding set
        /// IsChecked as the selected device changed, which reverted the box and
        /// popped the warning on every device selection (issue #161).
        /// Shows a warning flyout for mice and keyboards before enabling.
        /// Propagates the change back through DevicesViewModel → DeviceService → InputService.
        /// </summary>
        private void HidingToggle_Click(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ViewModels.DevicesViewModel;
            var dev = vm?.SelectedDevice;
            if (dev == null) return;

            var cb = sender as CheckBox;

            // Say what turning on input blocking does to a mouse or keyboard
            // before it lands. After a click the box has already toggled, so
            // IsChecked == true means the user just turned it on. Consumer
            // Control rows get the keyboard's message, since HidHide's
            // base-container sibling expansion cloaks the whole physical
            // keyboard the consumer collection belongs to.
            bool cloaksKeyboardClass = dev.ShowConsumeToggle || dev.DeviceTypeKey == "ConsumerControl";
            if (cb?.IsChecked == true && cloaksKeyboardClass)
            {
                // Which box it is, by the setting it writes. Its label was
                // read for the word HidHide, which holds only while every
                // language keeps that word in it.
                bool isHidHide = cb.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)
                    ?.ParentBinding?.Path?.Path?.EndsWith(nameof(ViewModels.DeviceRowViewModel.HidHideEnabled), StringComparison.Ordinal) == true;
                bool isMerged = dev.DevicePath?.StartsWith("aggregate://") == true;

                // Immediately revert. Only re-check if the user confirms.
                if (cb != null)
                    cb.IsChecked = false;

                ShowHidingWarningFlyout(cb, vm, dev, HidingWarning(isHidHide, dev.DeviceTypeKey == "Mouse", isMerged), isHidHide);
                return;
            }

            // Force raw mode toggle changes how many buttons/axes are displayed —
            // clear the cached GUID so the raw state collections get rebuilt.
            vm.LastRawStateDeviceGuid = Guid.Empty;

            vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
        }

        /// <summary>What the confirm flyout says before input blocking turns on
        /// for a keyboard, mouse or Consumer Control row. Hide from Games cannot
        /// take a keyboard or mouse away from Windows: HidHide filters the
        /// HIDClass stack only (HidHide Watchdog/App.cpp:114-131), while typing
        /// runs kbdclass > kbdhid > HidUsb and the pointer mouclass > mouhid >
        /// HidUsb. Measured on hardware on 2026-10-31 for a keyboard (discussion
        /// #537) and for a mouse (5809b088): Windows kept both, games included.
        /// So the message says what does happen and names Use Only in PadForge,
        /// which does take a USB keyboard or mouse from Windows. The Consume
        /// message stays a warning, since the hooks really swallow mapped
        /// keys. For a mouse it names that switch too: a game that reads Raw
        /// Input gets the mouse past the hook.</summary>
        internal static string HidingWarning(bool isHidHide, bool isMouse, bool isMerged)
        {
            var s = Strings.Instance;
            string deviceKind = isMouse ? s.Devices_DeviceKind_Mouse : s.Devices_DeviceKind_Keyboard;
            string scope = isMerged ? string.Format(s.Devices_WarnScope_Format, deviceKind) : "";
            string action = isHidHide ? s.Devices_HideHidAction : s.Devices_ConsumeAction;
            string consequence = isHidHide
                ? string.Format(isMouse ? s.Devices_WarnHideHid_Mouse : s.Devices_WarnHideHid_Keyboard, s.Devices_DriverBind_OnlyInPadForge)
                : isMouse ? string.Format(s.Devices_WarnConsumeMouse, s.Devices_DriverBind_OnlyInPadForge) : s.Devices_WarnConsumeKeyboard;
            return string.Format(s.Devices_WarnAction_Format, action, scope, consequence);
        }

        /// <summary>Quick Charge checkbox (#372): the TwoWay binding has
        /// already written the row when Click fires, so this only flushes
        /// the row into the persisted UserDevice, the same lane as the
        /// idle-disconnect box below.</summary>
        private void QuickCharge_Click(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ViewModels.DevicesViewModel;
            var dev = vm?.SelectedDevice;
            if (dev == null) return;
            vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
        }

        /// <summary>Light-gun calibration, the GunCon 2's (hifihedgehog/SDL#33
        /// Part 9) and a Wii Remote's (#485): runs the four-target screen
        /// against the gun's live wrapper, then stores the fitted window on the
        /// row and flushes it through the same lane as the checkboxes above,
        /// which also hands it to the wrapper. A GunCon window equal to the
        /// PC tools' starting one is stored as empty, which means the same.</summary>
        private async void GunCalibrate_Click(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ViewModels.DevicesViewModel;
            var dev = vm?.SelectedDevice;
            if (dev == null || !dev.CanCalibrateGun) return;
            var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(dev.InstanceGuid);
            if (ud?.Device is not PadForge.Engine.SdlDeviceWrapper wrapper) return;
            CalibrationGun gun;
            if (wrapper.IsGunCon2) gun = CalibrationGun.ForGunCon2(ud, wrapper);
            else if (wrapper.HasIrCamera) gun = CalibrationGun.ForWiiRemote(wrapper);
            else return;

            var calibration = await GunCalibrationScreen.RunAsync(ud, gun, Window.GetWindow(this));
            if (calibration == null) return;
            dev.GunCalibration = wrapper.IsGunCon2 && calibration.IsDefault ? string.Empty : calibration.ToString();
            vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
        }

        /// <summary>The Mouse DPI box lost focus (#600): the number goes to the
        /// row and is saved, as the idle countdown's is.</summary>
        private void MouseDpi_LostFocus(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ViewModels.DevicesViewModel;
            var dev = vm?.SelectedDevice;
            if (dev == null) return;
            if (sender is System.Windows.Controls.TextBox tb)
                tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
        }

        /// <summary>
        /// Persists the idle-disconnect minutes (#162) when the box loses focus,
        /// through the same DevicesViewModel → DeviceService channel as the
        /// hiding toggles. The binding is force-committed first: WPF does not
        /// guarantee the LostFocus-triggered source update runs before this
        /// instance handler, and when the handler won the race it persisted the
        /// STALE value, which the next device-list sync then wrote back over
        /// the user's edit (observed: 1 → 0 reverted to 1).
        /// </summary>
        private void IdleDisconnect_LostFocus(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ViewModels.DevicesViewModel;
            var dev = vm?.SelectedDevice;
            if (dev == null) return;
            if (sender is System.Windows.Controls.TextBox tb)
                tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
        }

        /// <summary>
        /// Shows a WPF UI Flyout with a warning and Proceed/Cancel buttons.
        /// Re-checks the toggle and notifies only if the user clicks Proceed.
        /// </summary>
        private void ShowHidingWarningFlyout(CheckBox cb, ViewModels.DevicesViewModel vm,
            ViewModels.DeviceRowViewModel dev, string message, bool isHidHide)
        {
            var warningIcon = new PadForge.Controls.GlyphText
            {
                Text = "\uE7BA",
                FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                FontSize = 20,
                Margin = new Thickness(0, 0, 0, 8)
            };
            warningIcon.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");

            var messageText = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320,
                Margin = new Thickness(0, 0, 0, 12)
            };

            var proceedBtn = new Button
            {
                Content = Strings.Instance.Common_Proceed,
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 80
            };
            // Proceed is the flyout's primary affirmative and wears the shared
            // ember accent (#175 dialog language). The old TextOnAccent-on-accent
            // pair went dark text on ember (user report 2026-07-05).
            proceedBtn.SetResourceReference(FrameworkElement.StyleProperty, "EmberAccentButton");

            var cancelBtn = new Button
            {
                Content = Strings.Instance.Common_Cancel,
                MinWidth = 80
            };

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            buttonPanel.Children.Add(proceedBtn);
            buttonPanel.Children.Add(cancelBtn);

            var content = new StackPanel();
            content.Children.Add(warningIcon);
            content.Children.Add(messageText);
            content.Children.Add(buttonPanel);

            // The flyout's style sets 20 by 20, and inside a setting's row
            // those 20 would narrow the label while the flyout is open.
            var flyout = new Wpf.Ui.Controls.Flyout
            {
                Content = content,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
                MinWidth = 0,
                MinHeight = 0,
            };

            // Add flyout to the visual tree near the target, then open it.
            var target = cb ?? (FrameworkElement)this;
            if (target.Parent is System.Windows.Controls.Panel panel)
            {
                panel.Children.Add(flyout);
            }
            flyout.IsOpen = true;

            // Remove the flyout from the panel once it closes — otherwise
            // every re-toggle on a mouse/keyboard leaks a closed Flyout plus
            // its captured handler closures into the singleton page's panel.
            void RemoveFromPanel()
            {
                if (target.Parent is System.Windows.Controls.Panel p && p.Children.Contains(flyout))
                    p.Children.Remove(flyout);
            }

            proceedBtn.Click += (s, ev) =>
            {
                flyout.IsOpen = false;
                // Set the model value; the TwoWay binding re-checks the box.
                // Programmatic IsChecked changes do not raise Click, so there
                // is no handler to unhook and no re-entry.
                if (isHidHide)
                    dev.HidHideEnabled = true;
                else
                    dev.ConsumeInputEnabled = true;
                vm.NotifyDeviceHidingChanged(dev.InstanceGuid);
                RemoveFromPanel();
            };

            cancelBtn.Click += (s, ev) => { flyout.IsOpen = false; RemoveFromPanel(); };
        }

        private void SubmitMapping_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DevicesViewModel vm || vm.SelectedDevice is not { } dev)
                return;

            var sb = new System.Text.StringBuilder();
            sb.Append("https://github.com/hifihedgehog/PadForge/issues/new?template=device_mapping.yml");
            sb.Append("&title=");
            sb.Append(Uri.EscapeDataString($"[Device Mapping] {dev.DeviceName}"));
            sb.Append("&device_name=");
            sb.Append(Uri.EscapeDataString(dev.DeviceName));
            sb.Append("&vid=");
            sb.Append(Uri.EscapeDataString(dev.VendorIdHex));
            sb.Append("&pid=");
            sb.Append(Uri.EscapeDataString(dev.ProductIdHex));
            sb.Append("&axes=");
            sb.Append(dev.AxisCount);
            sb.Append("&buttons=");
            sb.Append(dev.ButtonCount);
            sb.Append("&hats=");
            sb.Append(dev.PovCount);
            if (!string.IsNullOrEmpty(dev.SdlGuid))
            {
                sb.Append("&sdl_guid=");
                sb.Append(Uri.EscapeDataString(dev.SdlGuid));
            }

            PadForge.Common.ShellLaunch.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = sb.ToString(),
                UseShellExecute = true
            });
        }

        // ── SDL Mapping (#600 items 45 to 48) ──

        /// <summary>The card's data, and the host that reaches SDL.</summary>
        private ViewModels.SdlMappingCard SdlCard => (DataContext as ViewModels.DevicesViewModel)?.SdlMapping;

        private void SdlPaste_Click(object sender, RoutedEventArgs e)
        {
            if (SdlCard is not { Host: { } host } card || card.Instance == Guid.Empty) return;
            var dialog = new SdlMappingDialog(SdlMappingDialog.Mode.Paste, card.DeviceName, SdlGuidOf(card),
                host.ControllerNames(card.Instance).ToList(), null, PadForge.Services.ControllerDatabaseController.NamedByShortcuts(card.Instance));
            if (SdlMappingDialog.Show(dialog, Window.GetWindow(this))) _ = card.ApplyAsync(dialog.PickedRow);
        }

        private async void SdlFind_Click(object sender, RoutedEventArgs e)
        {
            if (SdlCard is not { Host: { } host } card || card.Instance == Guid.Empty) return;
            Guid instance = card.Instance;
            var (rows, missing) = await host.AllRowsAsync(instance);
            if (card.Instance != instance) return;
            var dialog = new SdlMappingDialog(SdlMappingDialog.Mode.Find, card.DeviceName, SdlGuidOf(card),
                host.ControllerNames(instance).ToList(), null, PadForge.Services.ControllerDatabaseController.NamedByShortcuts(instance));
            dialog.SetRows(rows, missing);
            if (SdlMappingDialog.Show(dialog, Window.GetWindow(this))) await card.ApplyAsync(dialog.PickedRow);
        }

        private void SdlGuess_Click(object sender, RoutedEventArgs e)
        {
            if (SdlCard is not { Host: { } host } card || card.Instance == Guid.Empty) return;
            var dialog = new SdlMappingDialog(SdlMappingDialog.Mode.Guess, card.DeviceName, SdlGuidOf(card),
                host.ControllerNames(card.Instance).ToList(), host.GuessRow(card.Instance),
                PadForge.Services.ControllerDatabaseController.NamedByShortcuts(card.Instance));
            if (SdlMappingDialog.Show(dialog, Window.GetWindow(this))) _ = card.ApplyAsync(dialog.PickedRow);
        }

        private void SdlCommunity_Click(object sender, RoutedEventArgs e)
        {
            PadForge.Common.ShellLaunch.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = PadForge.Services.ControllerDatabaseController.CommunityPage,
                UseShellExecute = true
            });
        }

        private static string SdlGuidOf(ViewModels.SdlMappingCard card)
            => PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(card.Instance)?.SdlGuid;

        // ── NFC tag registration (issue #150) ──

        private void RegisterNfcTag_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new RegisterNfcTagDialog { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }


        // ── Opt-in driver switch (hifihedgehog/SDL#33 Part 15) ──

        // Two pairs of buttons ask for the same switch. The Input Hiding
        // pair is a keyboard's or a mouse's Use Only in PadForge, and a
        // touchpad's, with the give-back task. The device tools' pair moves
        // a device that hides nothing to PadForge's WinUSB driver and back,
        // a driver change. Each pair has handlers of its own, so each asks
        // with its own reason (AskFirstSweepTests).
        private void DriverBind_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestDriverBind();

        private void DriverRestore_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestDriverRestore();

        private void DeviceToolsDriverBind_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestDriverBind();

        private void DeviceToolsDriverRestore_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestDriverRestore();

        private void ReadAsICade_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestICadeMode(true);

        private void ReadAsKeyboard_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestICadeMode(false);

        private void UsioTekken_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestUsioLayout(PadForge.Common.Input.InputManager.UsioTekken);

        private void UsioTaiko_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestUsioLayout(PadForge.Common.Input.InputManager.UsioTaiko);

        // Bliss-Box port actions (issue #469). MainWindow owns the dialogs
        // and the transfers.
        private void BlissBoxPlayer_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestBlissBox(ViewModels.BlissBoxAction.Player);

        private void DreamcastScreen_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestBlissBox(ViewModels.BlissBoxAction.DreamcastScreen);

        private void PakBackup_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestBlissBox(ViewModels.BlissBoxAction.PakBackup);

        private void PakRestore_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestBlissBox(ViewModels.BlissBoxAction.PakRestore);

        private void NativeArrows_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestBlissBox(ViewModels.BlissBoxAction.NativeArrows);

        // ── Keyboard screen (issue #519) and Novint Falcon (issue #521) ──

        private void KeyboardScreen_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestKeyboardScreen();

        private void FlydigiScreen_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestFlydigiScreen();

        private void FalconCalibrate_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.RequestFalconCalibrate();

        private void ClearModEffects_Click(object sender, RoutedEventArgs e)
            => (DataContext as ViewModels.DevicesViewModel)?.ClearModEffects();

        // ── Handheld hidden buttons (issue #343) ──

        private void LearnHandheldButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new LearnHandheldButtonDialog { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        // ── Map Key Lights (#557) ──

        private void MapKeyLights_Click(object sender, RoutedEventArgs e)
        {
            var row = (DataContext as PadForge.ViewModels.DevicesViewModel)?.SelectedDevice;
            if (row == null) return;
            var map = PadForge.Common.Input.Peripherals.PeripheralLightMaps.ForRow(
                PadForge.Common.Input.Peripherals.PeripheralOutputs.Links.For(row.InstanceGuid), out var path);
            if (map == null) return;
            var dlg = new MapKeyLightsDialog(path, row.DeviceName) { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        // ── Voice macros (issue #315) ──

        private void ManageVoicePhrases_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new RegisterVoicePhraseDialog { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        private void ManageChatCommands_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ChatCommandsDialog { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        // ── Copy Details (#175 competitor item 7) ──

        /// <summary>
        /// Copies the device's details as plain text, in locale-neutral
        /// token lines (PRODUCT, TYPE, CAPS, APP GUID, SDL GUID, PATH,
        /// VID:PID, LINK, SERIAL, FIRMWARE, REV, BATT). Fields the engine
        /// holds only, absent facts omitted, no placeholders. CAPS is the
        /// capabilities line, which already names rumble, gyro, accel and
        /// touchpad. Same try/catch and status-bar confirmation shape as the
        /// settings and macro copy handlers.
        /// </summary>
        private void CopyDossier_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DevicesViewModel vm || vm.PickedCount == 0)
                return;

            var mainVm = Application.Current.MainWindow?.DataContext as ViewModels.MainViewModel;
            try
            {
                // Several devices picked (#611): each device's dossier, one
                // after another with a blank line between them.
                PadForge.Common.ShellLaunch.SetClipboardText(string.Join(Environment.NewLine,
                    vm.PickedDevices.Select(Dossier)));
                if (mainVm != null)
                    mainVm.StatusText = Strings.Instance.Status_DossierCopied;
            }
            catch (Exception ex)
            {
                if (mainVm != null)
                    mainVm.SetStatus(string.Format(Strings.Instance.Status_CopyFailed_Format, ex.Message), persist: true);
            }
        }

        /// <summary>One device's dossier, as Copy Details writes it.</summary>
        internal static string Dossier(ViewModels.DeviceRowViewModel dev)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"PRODUCT   {dev.ProductName}");
            sb.AppendLine($"TYPE      {dev.DeviceType}");
            sb.AppendLine($"CAPS      {dev.CapabilitiesSummary}");
            sb.AppendLine($"APP GUID  {dev.InstanceGuid}");
            if (!string.IsNullOrEmpty(dev.SdlGuid))
                sb.AppendLine($"SDL GUID  {dev.SdlGuid}");
            if (!string.IsNullOrEmpty(dev.HidHideInstancePath))
                sb.AppendLine($"PATH      {dev.HidHideInstancePath}");
            else if (!string.IsNullOrEmpty(dev.DossierConnectionPath))
                sb.AppendLine($"PATH      {dev.DossierConnectionPath}");
            sb.AppendLine($"VID:PID   {dev.VendorIdHex}:{dev.ProductIdHex}");
            if (DossierLink(dev.Link) is string link)
                sb.AppendLine($"LINK      {link}");
            if (!string.IsNullOrEmpty(dev.SerialNumber))
                sb.AppendLine($"SERIAL    {dev.SerialNumber}");
            if (!string.IsNullOrEmpty(dev.FirmwareVersion))
                sb.AppendLine($"FIRMWARE  {dev.FirmwareVersion}");
            if (!string.IsNullOrEmpty(dev.ProductRevision))
                sb.AppendLine($"REV       {dev.ProductRevision}");
            if (dev.HasBattery)
                sb.AppendLine($"BATT      {dev.BatteryText}" + (dev.BatteryCharging ? " CHG" : string.Empty));
            return sb.ToString();
        }

        // ── A row's drag (to a controller in the sidebar) ──

        private Point _deviceDragStart;
        private bool _deviceDragStarted;

        /// <summary>A plain press on a row that is one of several picked
        /// (#611): the list would make it the only pick on the press
        /// (ListBox.NotifyListItemClicked's MakeSingleSelection), which leaves
        /// a drag nothing but that row. The press is held back, and the row
        /// becomes the only pick when the button comes up with no drag.</summary>
        private ViewModels.DeviceRowViewModel _pickOnRelease;

        private void DeviceCard_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Border card) return;
            if (card.DataContext is not ViewModels.DeviceRowViewModel row) return;
            if (IsInsideButton(e.OriginalSource as DependencyObject, card)) return;
            _pickOnRelease = null;
            if (DataContext is ViewModels.DevicesViewModel { IsBatch: true } vm && vm.PickedDevices.Contains(row)
                && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
            {
                // ListBoxItem.OnMouseLeftButtonDown passes a handled press by.
                _pickOnRelease = row;
                e.Handled = true;
            }
            _deviceDragStart = e.GetPosition(this);
            _deviceDragStarted = true;
            // A release off the card raises no MouseUp here, and the drag
            // stayed armed for the next press anywhere. Leaving the card
            // before the drag has begun ends it: a move is only ever seen
            // while the pointer is on the card.
            card.MouseLeave -= DeviceCard_MouseLeave;
            card.MouseLeave += DeviceCard_MouseLeave;
        }

        private void DeviceCard_MouseLeave(object sender, MouseEventArgs e)
        {
            _deviceDragStarted = false;
            if (sender is Border card) card.MouseLeave -= DeviceCard_MouseLeave;
        }

        private void DeviceCard_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_deviceDragStarted || e.LeftButton != MouseButtonState.Pressed) return;
            if (sender is not Border card) return;
            if (card.DataContext is not ViewModels.DeviceRowViewModel device) return;

            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _deviceDragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y - _deviceDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                _deviceDragStarted = false;
                _pickOnRelease = null;
                // A picked row carries every picked device, itself first
                // (#611). Any other row carries itself.
                var rows = new List<ViewModels.DeviceRowViewModel> { device };
                if (DataContext is ViewModels.DevicesViewModel vm && vm.PickedDevices.Contains(device))
                    rows.AddRange(vm.PickedDevices.Where(d => !ReferenceEquals(d, device)));
                var data = new DataObject();
                data.SetData(DeviceGuidFormat, device.InstanceGuid);
                data.SetData(DeviceGuidsFormat, rows.Select(r => r.InstanceGuid).ToArray());
                DragDevices(card, rows, data);
            }
        }

        private void DeviceCard_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _deviceDragStarted = false;
            var row = _pickOnRelease;
            _pickOnRelease = null;
            if (row != null && sender is Border { DataContext: ViewModels.DeviceRowViewModel released } && ReferenceEquals(released, row)
                && DataContext is ViewModels.DevicesViewModel vm)
            {
                vm.SetPicked(new[] { row });
                SyncListSelection();
                (ListOf(row)?.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
            }
        }

        /// <summary>The drag's data: the first device's Guid, as a drop on a
        /// controller in the sidebar has always read it, and every device's
        /// (#611).</summary>
        internal const string DeviceGuidFormat = "DeviceInstanceGuid";
        internal const string DeviceGuidsFormat = "DeviceInstanceGuids";

        /// <summary>Drags the devices with a card under the pointer: the first
        /// device's tile and name, a stack behind it and the count while it
        /// carries several (#611). Windows' drag runs its own loop, so the card
        /// moves on the source's GiveFeedback, which the loop raises as the
        /// pointer moves, from the pointer's place on the screen.</summary>
        private void DragDevices(Border card, IReadOnlyList<ViewModels.DeviceRowViewModel> rows, DataObject data)
        {
            var root = Window.GetWindow(this)?.Content as UIElement;
            var layer = root != null ? System.Windows.Documents.AdornerLayer.GetAdornerLayer(root) : null;
            DeviceDragCard shown = null;
            if (layer != null)
            {
                shown = new DeviceDragCard(root, rows[0], rows.Count);
                layer.Add(shown);
                MoveDragCard(shown);
            }
            GiveFeedbackEventHandler follow = (_, _) => { if (shown != null) MoveDragCard(shown); };
            card.GiveFeedback += follow;
            try
            {
                DragDrop.DoDragDrop(card, data, DragDropEffects.Link);
            }
            finally
            {
                card.GiveFeedback -= follow;
                if (shown != null) layer.Remove(shown);
            }
        }

        private static void MoveDragCard(DeviceDragCard shown)
        {
            if (!GetCursorPos(out var at)) return;
            shown.MoveTo(shown.AdornedElement.PointFromScreen(new Point(at.X, at.Y)));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X, Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out CursorPoint point);

        private static bool IsInsideButton(DependencyObject source, DependencyObject boundary)
        {
            var current = source;
            while (current != null && current != boundary)
            {
                if (current is Button) return true;
                current = current is System.Windows.Media.Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }
    }
}
