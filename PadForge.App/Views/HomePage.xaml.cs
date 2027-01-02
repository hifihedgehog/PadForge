using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Controls;
using PadForge.Engine;
using PadForge.Search;

namespace PadForge.Views
{
    /// <summary>Home (#574), the first page: whether the engine runs, the
    /// offer for a device that is connected and not in use, one card for
    /// each virtual controller, and the extras that are on. It took the
    /// place of the Dashboard, whose service cards are the Extras page's.
    /// Its view model is still <see cref="ViewModels.DashboardViewModel"/>,
    /// which serves this page and the sixteen Extras pages.</summary>
    public partial class HomePage : UserControl
    {
        public HomePage()
        {
            InitializeComponent();
            WireCardsFit();
            Loaded += (_, _) => WireDragHandlers();
            // A card shows its model moving only where the computer draws 3D
            // with its graphics card, and a remote desktop session changes
            // that while the program runs. A change made while the page was
            // away is read when it comes back.
            _renderTier = System.Windows.Media.RenderCapability.Tier;
            Loaded += (_, _) =>
            {
                System.Windows.Media.RenderCapability.TierChanged -= OnRenderTierChanged;
                System.Windows.Media.RenderCapability.TierChanged += OnRenderTierChanged;
                OnRenderTierChanged(this, EventArgs.Empty);
            };
            Unloaded += (_, _) => System.Windows.Media.RenderCapability.TierChanged -= OnRenderTierChanged;
            // The Add Controller tile shares the slot WrapPanel through a
            // CompositeCollection (#175 phase 2 item 3), and its
            // CollectionContainer sits outside the visual tree, so a
            // DataContext binding can't reach SlotSummaries. Hand it the
            // collection directly whenever the VM lands.
            DataContextChanged += (_, e) =>
            {
                if (e.NewValue is ViewModels.DashboardViewModel vm)
                    SlotsCollectionContainer.Collection = vm.SlotSummaries;
            };
            // The cards are numbered each time their containers are made.
            SlotsItemsControl.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (SlotsItemsControl.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                    NumberCards();
            };
        }

        private int _renderTier;

        private void OnRenderTierChanged(object sender, EventArgs e)
        {
            int tier = System.Windows.Media.RenderCapability.Tier;
            if (tier == _renderTier) return;
            _renderTier = tier;
            (DataContext as ViewModels.DashboardViewModel)?.RenderTierChanged();
        }

        /// <summary>The Add Controller tile, which takes the focus back when
        /// Add a Controller closes.</summary>
        public Border AddControllerCardElement => AddControllerCard;

        /// <summary>Raised when the user clicks the "Add Controller" card.</summary>
        public event EventHandler AddControllerRequested;

        /// <summary>Raised when the user clicks delete on a slot card, carrying the slot index.</summary>
        public event EventHandler<int> DeleteSlotRequested;

        /// <summary>Raised when the user clicks the power button to toggle enabled state.</summary>
        public event EventHandler<(int SlotIndex, bool IsEnabled)> SlotEnabledToggled;

        /// <summary>Raised when the user clicks a slot card's type chip, with
        /// the slot, the card the type bar opens under, and the chip that
        /// takes the focus back (discussion #543).</summary>
        public event EventHandler<(int SlotIndex, FrameworkElement Card, FrameworkElement Chip)> SlotTypeChipClicked;

        /// <summary>Raised when the user drags a card to swap with another card (padIndexA, padIndexB).</summary>
        public event EventHandler<(int PadIndexA, int PadIndexB)> SlotSwapRequested;

        /// <summary>Raised when the user drags a card to insert at a new position (sourcePadIndex, targetVisualPos).</summary>
        public event EventHandler<(int SourcePadIndex, int TargetVisualPos)> SlotMoveRequested;

        /// <summary>Raised when the user clicks a slot card to navigate to that controller's page.</summary>
        public event EventHandler<int> SlotCardClicked;

        /// <summary>Raised by Add Device on a card with no device mapped.</summary>
        public event EventHandler AddDeviceRequested;

        /// <summary>Raised when the user clicks the engine power toggle.</summary>
        public event EventHandler EngineToggleRequested;

        /// <summary>Raised by Use It on the offer, with the device offered
        /// and the button that takes the focus back.</summary>
        public event EventHandler<(Guid Device, FrameworkElement Anchor)> HomeOfferUseRequested;

        /// <summary>Raised by a click on an extra that is in use, with the
        /// extra's key (<see cref="ExtrasPage.Keys"/>).</summary>
        public event EventHandler<string> ExtraOpenRequested;

        /// <summary>Raised by Open Extras.</summary>
        public event EventHandler OpenExtrasRequested;

        /// <summary>Raised by a type tile of the first page, with its type.</summary>
        public event EventHandler<VirtualControllerType> FirstRunTypeChosen;

        /// <summary>Raised by the first page's link to the other types, with
        /// the link, which takes the focus back when Add a Controller
        /// closes.</summary>
        public event EventHandler<IInputElement> FirstRunMoreTypesRequested;

        /// <summary>Raised by the first page's pairing link.</summary>
        public event EventHandler FirstRunPairRequested;

        /// <summary>Raised by the first page's link to the ready-made
        /// profiles.</summary>
        public event EventHandler FirstRunProfileRequested;

        private void FirstRunTile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ViewModels.ControllerTypeChoice choice } && choice.IsAvailable)
                FirstRunTypeChosen?.Invoke(this, choice.Type);
        }

        private void MoreTypes_Click(object sender, RoutedEventArgs e)
            => FirstRunMoreTypesRequested?.Invoke(this, sender as IInputElement);

        private void PairLink_Click(object sender, RoutedEventArgs e) => FirstRunPairRequested?.Invoke(this, EventArgs.Empty);

        private void ProfileLink_Click(object sender, RoutedEventArgs e) => FirstRunProfileRequested?.Invoke(this, EventArgs.Empty);

        // The first page's Start only ever starts: a click that lands as the
        // engine starts some other way stops nothing.
        private void FirstRunStart_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.DashboardViewModel vm && !vm.IsEngineOn)
                EngineToggleRequested?.Invoke(this, EventArgs.Empty);
        }

        // The engine card's flame: the one switch that starts and stops the engine.
        private void EngineToggle_Click(object sender, RoutedEventArgs e)
        {
            EngineToggleRequested?.Invoke(this, EventArgs.Empty);
        }

        private void HomeOfferUse_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.DashboardViewModel vm && vm.HasHomeOffer && sender is FrameworkElement anchor)
                HomeOfferUseRequested?.Invoke(this, (vm.HomeOfferGuid, anchor));
        }

        private void ExtraInUse_OpenRequested(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is PadForge.Controls.ExtraTile tile && !string.IsNullOrEmpty(tile.Key))
                ExtraOpenRequested?.Invoke(this, tile.Key);
        }

        private void OpenExtras_Click(object sender, RoutedEventArgs e)
        {
            OpenExtrasRequested?.Invoke(this, EventArgs.Empty);
        }

        private void AddControllerCard_Click(object sender, RoutedEventArgs e)
        {
            AddControllerRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The card's stage, from the keyboard or a screen reader.
        /// A mouse click on the card is answered once, by OnDragEnd, which
        /// handles the release before the stage hears it.</summary>
        private void OpenSlot_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement stage && stage.Tag is int slotIndex)
                SlotCardClicked?.Invoke(this, slotIndex);
        }

        private void AddDevice_Click(object sender, RoutedEventArgs e)
            => AddDeviceRequested?.Invoke(this, EventArgs.Empty);

        private void DeleteSlot_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is int slotIndex)
            {
                // One click deletes, the same as the sidebar card's X. The
                // confirmation #175 phase 2 put here was never wanted: slot
                // setup and teardown stay a single click on every slot card.
                DeleteSlotRequested?.Invoke(this, slotIndex);
            }
        }

        private void PowerToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is int slotIndex)
            {
                // Invert GROUND TRUTH, not the SlotSummary VM: the summary
                // refreshes on the (now 1 Hz-gated while backgrounded)
                // Home lane, and a controller shortcut can flip
                // SlotEnabled while this window is inactive. A click that
                // also activates the window lands before the next publish,
                // and inverting the stale VM value would re-write the
                // current state instead of toggling it.
                SlotEnabledToggled?.Invoke(this,
                    (slotIndex, !PadForge.Common.Input.SettingsManager.SlotEnabled[slotIndex]));
            }
        }

        private void TypeChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button chip || chip.Tag is not int slotIndex) return;
            // The bar centers under the whole card. The card root is the
            // Border tagged with the slot.
            FrameworkElement card = chip;
            for (DependencyObject d = chip; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is Border border && border.Tag is int tag && tag == slotIndex)
                {
                    card = border;
                    break;
                }
            }
            SlotTypeChipClicked?.Invoke(this, (slotIndex, card, chip));
        }

        // ─────────────────────────────────────────────
        //  Controller card drag reordering
        // ─────────────────────────────────────────────

        private bool _isDragging;
        private Point _dragStartPoint;
        private Border _dragSourceCard;
        // The card BeginDrag hid. EndDrag gives exactly this one its
        // opacity back, whatever has happened to _dragSourceCard since.
        private Border _dragHiddenCard;
        private int _dragSourcePadIndex;
        private int _dragSourceVisualPos;
        private bool _dragIsSwapMode;
        private int _dragSwapTargetPadIndex = -1;
        private int _dragDropIndex = -1;
        private Border _dragSwapHighlight;
        private CardDragAdorner _dragAdorner;
        private InsertionLineAdorner _insertionAdorner;
        private AdornerLayer _dragAdornerLayer;

        private void WireDragHandlers()
        {
            // Detach before attach. The loaded event can fire again without a
            // paired unload when the element re-enters the tree, and this method
            // runs from it, so a re-entry stacked a second copy of every
            // handler. Same rule the pad page already follows.
            SlotsItemsControl.PreviewMouseMove -= OnDragMove;
            SlotsItemsControl.PreviewMouseMove += OnDragMove;
            SlotsItemsControl.PreviewMouseLeftButtonUp -= OnDragEnd;
            SlotsItemsControl.PreviewMouseLeftButtonUp += OnDragEnd;
            SlotsItemsControl.PreviewKeyDown -= OnDragKeyDown;
            SlotsItemsControl.PreviewKeyDown += OnDragKeyDown;
            // THE DRAG'S ONLY OTHER EXIT. BeginDrag hides the source card
            // (Opacity 0) and takes mouse capture; EndDrag is what puts it
            // back. Without this, EndDrag ran from exactly two places, a
            // mouse-up and Escape, so ANY other way of losing capture left
            // the card invisible for the rest of the session while the slot
            // still existed everywhere else. That is the owner-reported
            // vanishing card (2026-08-19): drop fast onto the Add Controller
            // zone and something else takes capture first, so no mouse-up
            // ever reaches OnDragEnd. It also explains why no navigation
            // ever accompanied it, since OnDragEnd never ran at all.
            SlotsItemsControl.LostMouseCapture -= OnDragCaptureLost;
            SlotsItemsControl.LostMouseCapture += OnDragCaptureLost;
        }

        private void SlotCard_Loaded(object sender, RoutedEventArgs e)
        {
            // Detach first: a card border can raise the loaded event more than
            // once over its life, and each extra pass added another copy of this
            // handler to the same element.
            if (sender is Border card)
            {
                card.PreviewMouseLeftButtonDown -= OnCardMouseDown;
                card.PreviewMouseLeftButtonDown += OnCardMouseDown;
            }
        }

        private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Border card || card.Tag is not int) return;
            if (IsInsideButton(e.OriginalSource as DependencyObject, card)) return;
            _dragStartPoint = e.GetPosition(SlotsItemsControl);
            _dragSourceCard = card;
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragSourceCard = null;
                return;
            }

            if (!_isDragging && _dragSourceCard != null)
            {
                var pos = e.GetPosition(SlotsItemsControl);
                if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    BeginDrag(_dragSourceCard, pos);
                }
                return;
            }

            if (_isDragging)
                UpdateDragPosition(e.GetPosition(SlotsItemsControl));
        }

        private void OnDragEnd(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                EndDrag(false);
                // Stop the release bubbling any further. AddControllerCard
                // listens on MouseLeftButtonUp, so finishing a card drag with
                // the pointer over it added a controller the user never asked
                // for. Marking it handled covers that card and any other
                // release handler upstream, rather than teaching one of them
                // about drag state.
                e.Handled = true;
            }
            else if (_dragSourceCard != null && _dragSourceCard.Tag is int padIndex)
            {
                // No drag occurred: a click, which opens the controller.
                // The release is handled here, so the card's stage, which
                // opens it too for the keyboard, does not answer it again.
                SlotCardClicked?.Invoke(this, padIndex);
                e.Handled = true;
            }
            _dragSourceCard = null;
        }

        /// <summary>Capture went away without a drop. Treat it as a cancel so
        /// the hidden card is restored: a drag that cannot be completed must
        /// still leave Home showing every slot it has.</summary>
        private void OnDragCaptureLost(object sender, MouseEventArgs e)
        {
            if (_isDragging) EndDrag(true);
        }

        private void OnDragKeyDown(object sender, KeyEventArgs e)
        {
            if (_isDragging && e.Key == Key.Escape)
            {
                EndDrag(true);
                e.Handled = true;
            }
        }

        private void BeginDrag(Border card, Point startPos)
        {
            if (card.Tag is not int padIndex) return;

            var cards = GetCardBounds();
            int visualPos = -1;
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].PadIndex == padIndex) { visualPos = i; break; }
            }
            if (visualPos < 0) return;

            _isDragging = true;
            _dragSourcePadIndex = padIndex;
            _dragSourceVisualPos = visualPos;
            _dragIsSwapMode = false;
            _dragSwapTargetPadIndex = -1;
            _dragDropIndex = -1;

            // Capture bitmap before hiding the card. The card is its item's
            // whole template, so hiding it leaves nothing in the old spot.
            var snapshot = CaptureCardVisual(card);
            _dragHiddenCard = card;
            card.Opacity = 0;

            Mouse.Capture(SlotsItemsControl, CaptureMode.SubTree);

            // Compute mouse offset from card top-left so the adorner doesn't jump.
            var cardTopLeft = card.TranslatePoint(new Point(0, 0), SlotsItemsControl);
            var grabOffset = new Point(startPos.X - cardTopLeft.X, startPos.Y - cardTopLeft.Y);

            _dragAdornerLayer = AdornerLayer.GetAdornerLayer(SlotsItemsControl);
            if (_dragAdornerLayer != null && snapshot != null)
            {
                _dragAdorner = new CardDragAdorner(SlotsItemsControl, snapshot,
                    new Size(card.ActualWidth, card.ActualHeight), grabOffset);
                _dragAdorner.UpdatePosition(startPos);
                _dragAdornerLayer.Add(_dragAdorner);

                var accent = TryFindResource("SystemAccentColorSecondaryBrush") as Brush
                          ?? Brushes.DodgerBlue;
                _insertionAdorner = new InsertionLineAdorner(SlotsItemsControl, accent);
                _dragAdornerLayer.Add(_insertionAdorner);
            }
        }

        private void UpdateDragPosition(Point pos)
        {
            _dragAdorner?.UpdatePosition(pos);

            var cards = GetCardBounds();
            if (cards.Count < 2) return;

            const double edgeFraction = 0.25;

            bool isSwap = false;
            int swapCardIndex = -1;
            int dropIndex = -1;

            // Check if cursor is over any card.
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i];
                if (pos.X >= c.Left && pos.X <= c.Right && pos.Y >= c.Top && pos.Y <= c.Bottom)
                {
                    double width = c.Right - c.Left;
                    double edgeSize = width * edgeFraction;

                    if (i != _dragSourceVisualPos)
                    {
                        if (pos.X < c.Left + edgeSize)
                        {
                            // Left edge zone — insert before this card.
                            dropIndex = i;
                        }
                        else if (pos.X > c.Right - edgeSize)
                        {
                            // Right edge zone — insert after this card.
                            dropIndex = i + 1;
                        }
                        else
                        {
                            // Middle zone — swap.
                            isSwap = true;
                            swapCardIndex = i;
                        }
                    }
                    else
                    {
                        // Cursor still over the source card. Pin dropIndex
                        // to source's own visual position so the insertion
                        // math resolves to "no move" and the closest-edge
                        // fallback below doesn't pick a far card.
                        dropIndex = _dragSourceVisualPos;
                    }
                    break;
                }
            }

            // If not over any card and not swap, check if between rows or past end.
            if (!isSwap && dropIndex < 0)
            {
                // Find closest insertion point by horizontal distance within the same row,
                // or default to end.
                double bestDist = double.MaxValue;
                dropIndex = cards.Count; // default: append to end

                for (int i = 0; i < cards.Count; i++)
                {
                    var c = cards[i];
                    // Check left edge of each card.
                    double dy = Math.Max(0, Math.Max(c.Top - pos.Y, pos.Y - c.Bottom));
                    double dx = Math.Abs(c.Left - pos.X);
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < bestDist) { bestDist = dist; dropIndex = i; }

                    // Check right edge of each card.
                    dx = Math.Abs(c.Right - pos.X);
                    dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < bestDist) { bestDist = dist; dropIndex = i + 1; }
                }
            }

            // ── Type-group validation ──
            // Block cross-type reordering: only allow swap/insert within the same type group.
            var sourceType = GetSlotOutputType(_dragSourcePadIndex);

            if (isSwap)
            {
                if (GetSlotOutputType(cards[swapCardIndex].PadIndex) != sourceType)
                    isSwap = false;
            }

            if (!isSwap && dropIndex >= 0)
            {
                if (!IsInsertionInSameTypeGroup(dropIndex, sourceType, cards))
                    dropIndex = -1;
            }

            _dragIsSwapMode = isSwap;

            if (isSwap)
            {
                _dragDropIndex = -1;
                _dragSwapTargetPadIndex = cards[swapCardIndex].PadIndex;
                _insertionAdorner?.Update(0, 0, 0, 0, false);
                SetSwapHighlight(cards[swapCardIndex].PadIndex);
            }
            else
            {
                _dragDropIndex = dropIndex;
                _dragSwapTargetPadIndex = -1;
                ClearSwapHighlight();

                bool noMove = dropIndex < 0 || dropIndex == _dragSourceVisualPos || dropIndex == _dragSourceVisualPos + 1;
                if (noMove || _insertionAdorner == null)
                {
                    _insertionAdorner?.Update(0, 0, 0, 0, false);
                }
                else
                {
                    // Draw a vertical insertion line between cards.
                    double lineX, lineTop, lineBottom;

                    if (dropIndex <= 0)
                    {
                        var first = cards[0];
                        lineX = first.Left - 2;
                        lineTop = first.Top;
                        lineBottom = first.Bottom;
                    }
                    else if (dropIndex >= cards.Count)
                    {
                        var last = cards[cards.Count - 1];
                        lineX = last.Right + 2;
                        lineTop = last.Top;
                        lineBottom = last.Bottom;
                    }
                    else
                    {
                        var prev = cards[dropIndex - 1];
                        var next = cards[dropIndex];

                        // Same row? Vertical line between them.
                        if (Math.Abs(prev.Top - next.Top) < 10)
                        {
                            lineX = (prev.Right + next.Left) / 2;
                            lineTop = Math.Min(prev.Top, next.Top);
                            lineBottom = Math.Max(prev.Bottom, next.Bottom);
                        }
                        else
                        {
                            // Different rows — line at end of previous row.
                            lineX = prev.Right + 2;
                            lineTop = prev.Top;
                            lineBottom = prev.Bottom;
                        }
                    }

                    _insertionAdorner?.Update(lineX, lineTop, lineBottom - lineTop, 3, true);
                }
            }
        }

        private void EndDrag(bool cancel)
        {
            // Drop the drag flag BEFORE releasing capture: Mouse.Capture(null)
            // can deliver a pending mouse-up synchronously, re-entering
            // OnDragEnd, which then nulls _dragSourceCard under our feet.
            // The old order plus a missing brace on the guard below made the
            // resumed outer call dereference the nulled card (user-reported
            // NullReferenceException at mouse-up, 2026-07-04).
            _isDragging = false;

            // Take what has to be un-hidden BEFORE releasing capture, and
            // restore it unconditionally afterwards.
            //
            // The comment above says Mouse.Capture(null) can synchronously
            // re-enter OnDragEnd. It does not only null _dragSourceCard for
            // the code below it, it nulls the field this restore was GATED
            // ON, so such a re-entry would skip the un-hide entirely.
            //
            // HARDENING, NOT THE REPORTED BUG. This path cannot be the cause
            // of the vanishing card: OnDragEnd marks the drop Handled, so a
            // re-entry would also fire SlotCardClicked and navigate, and the
            // owner confirms navigation never happens. The real exit that
            // was missing is LostMouseCapture, wired in WireDragHandlers.
            // Reading the fields into locals still costs nothing and closes
            // the documented re-entrancy for the paths that do reach it.
            var hiddenCard = _dragHiddenCard;
            _dragHiddenCard = null;

            Mouse.Capture(null);

            // ClearValue, not 1: the card's style dims a controller with
            // nothing mapped, and a local value would outrank that for the
            // rest of the card's life.
            hiddenCard?.ClearValue(UIElement.OpacityProperty);

            ClearSwapHighlight();

            if (_dragAdornerLayer != null)
            {
                if (_dragAdorner != null) _dragAdornerLayer.Remove(_dragAdorner);
                if (_insertionAdorner != null) _dragAdornerLayer.Remove(_insertionAdorner);
            }
            _dragAdorner = null;
            _insertionAdorner = null;
            _dragAdornerLayer = null;

            if (!cancel)
            {
                if (_dragIsSwapMode && _dragSwapTargetPadIndex >= 0)
                {
                    int srcPad = _dragSourcePadIndex;
                    int tgtPad = _dragSwapTargetPadIndex;
                    Dispatcher.BeginInvoke(new Action(() =>
                        SlotSwapRequested?.Invoke(this, (srcPad, tgtPad))));
                }
                else if (!_dragIsSwapMode && _dragDropIndex >= 0)
                {
                    int targetGlobalPos;
                    if (_dragDropIndex <= _dragSourceVisualPos)
                        targetGlobalPos = _dragDropIndex;
                    else if (_dragDropIndex <= _dragSourceVisualPos + 1)
                        targetGlobalPos = _dragSourceVisualPos; // no move
                    else
                        targetGlobalPos = _dragDropIndex - 1;

                    if (targetGlobalPos != _dragSourceVisualPos)
                    {
                        // Translate the global card position to group-local
                        // (count cards in earlier groups). InputService.MoveSlot
                        // expects an index into the source group's order list.
                        var sourceType = GetSlotOutputType(_dragSourcePadIndex);
                        var cardsAtDrop = GetCardBounds();
                        int startOfGroup = -1;
                        for (int i = 0; i < cardsAtDrop.Count; i++)
                        {
                            if (GetSlotOutputType(cardsAtDrop[i].PadIndex) == sourceType)
                            {
                                startOfGroup = i;
                                break;
                            }
                        }
                        if (startOfGroup >= 0)
                        {
                            int srcPad = _dragSourcePadIndex;
                            int tgtGroupLocalPos = targetGlobalPos - startOfGroup;
                            Dispatcher.BeginInvoke(new Action(() =>
                                SlotMoveRequested?.Invoke(this, (srcPad, tgtGroupLocalPos))));
                        }
                    }
                }
            }

            _dragSourceCard = null;
        }

        // ── Helpers ──

        private VirtualControllerType GetSlotOutputType(int padIndex)
        {
            foreach (var item in SlotsItemsControl.Items)
                if (item is ViewModels.SlotSummary s && s.PadIndex == padIndex)
                    return s.OutputType;
            return VirtualControllerType.Xbox;
        }

        private bool IsInsertionInSameTypeGroup(int insertionVisualPos, VirtualControllerType sourceType, List<CardBounds> cards)
        {
            if (insertionVisualPos < 0) return false;
            if (insertionVisualPos > 0 && GetSlotOutputType(cards[insertionVisualPos - 1].PadIndex) == sourceType)
                return true;
            if (insertionVisualPos < cards.Count && GetSlotOutputType(cards[insertionVisualPos].PadIndex) == sourceType)
                return true;
            return false;
        }

        private record struct CardBounds(int PadIndex, double Left, double Top, double Right, double Bottom);

        private List<CardBounds> GetCardBounds()
        {
            var result = new List<CardBounds>();
            // Walk the ItemsControl visual tree to find card Borders with Tag.
            for (int i = 0; i < SlotsItemsControl.Items.Count; i++)
            {
                var container = SlotsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                var card = FindChildBorder(container);
                if (card != null && card.Tag is int padIndex)
                {
                    try
                    {
                        var transform = card.TransformToVisual(SlotsItemsControl);
                        var topLeft = transform.Transform(new Point(0, 0));
                        result.Add(new CardBounds(padIndex, topLeft.X, topLeft.Y,
                            topLeft.X + card.ActualWidth, topLeft.Y + card.ActualHeight));
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Home] GetCardBounds error:{ex.Message}");
                    }
                }
            }
            return result;
        }

        private static Border FindChildBorder(DependencyObject parent)
        {
            if (parent == null) return null;
            if (parent is Border b && b.Tag is int) return b;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var found = FindChildBorder(VisualTreeHelper.GetChild(parent, i));
                if (found != null) return found;
            }
            return null;
        }

        private static ImageSource CaptureCardVisual(Border card)
        {
            if (card.ActualWidth <= 0 || card.ActualHeight <= 0) return null;
            var dpi = VisualTreeHelper.GetDpi(card);
            // Add 2 physical pixels of padding to prevent edge clipping at high DPI.
            int w = (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX) + 4;
            int h = (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY) + 4;
            // Drawn through a VisualBrush at the origin.
            // RenderTargetBitmap.Render(card) would draw the card at its
            // offset inside its parent, which cuts the ghost.
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(card) { Stretch = Stretch.None },
                    null, new Rect(0, 0, card.ActualWidth, card.ActualHeight));
            }
            var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);

            // While the controller's model moves, the still that lies under it
            // is drawn in its place. WPF needs a device of Direct3D for a 3D
            // scene in a bitmap, and making one on this thread can stop every
            // window for good (SceneDevice).
            var parts = SearchLocator.VisualDescendants(card).ToList();
            var model = parts.OfType<LiveStage>().FirstOrDefault(m => m.Visibility == Visibility.Visible);
            var still = model == null ? null : parts.OfType<Image>().FirstOrDefault(i => i.Source == model.Picture);
            try
            {
                if (model != null) model.Visibility = Visibility.Hidden;
                if (still != null) still.Visibility = Visibility.Visible;
                rtb.Render(dv);
            }
            finally
            {
                // The card's styles say again which of the two shows.
                model?.ClearValue(VisibilityProperty);
                still?.ClearValue(VisibilityProperty);
            }
            return rtb;
        }

        private static bool IsInsideButton(DependencyObject source, DependencyObject boundary)
        {
            var current = source;
            while (current != null && current != boundary)
            {
                if (current is Button) return true;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private void SetSwapHighlight(int padIndex)
        {
            if (_dragSwapHighlight != null && _dragSwapHighlight.Tag is int prevPad && prevPad != padIndex)
                ClearSwapHighlight();

            for (int i = 0; i < SlotsItemsControl.Items.Count; i++)
            {
                var container = SlotsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                var card = FindChildBorder(container);
                if (card != null && card.Tag is int idx && idx == padIndex)
                {
                    var accent = TryFindResource("SystemAccentColorSecondaryBrush") as Brush
                              ?? Brushes.DodgerBlue;
                    card.BorderBrush = accent;
                    _dragSwapHighlight = card;
                    break;
                }
            }
        }

        private void ClearSwapHighlight()
        {
            if (_dragSwapHighlight == null) return;
            // ClearValue, not a hardcoded Transparent. A local value set this
            // way outranks the Style setter and every trigger on the card for
            // the rest of its life, so the border a theme or hover state was
            // supposed to draw stayed invisible after the first drag. Clearing
            // the local value hands control back to the style.
            _dragSwapHighlight.ClearValue(Border.BorderBrushProperty);
            _dragSwapHighlight = null;
        }

        // ── Adorners ──

        private class CardDragAdorner : Adorner
        {
            private readonly ImageBrush _brush;
            private readonly Size _size;
            private readonly Point _grabOffset;
            private Point _position;

            public CardDragAdorner(UIElement adornedElement, ImageSource snapshot, Size cardSize, Point grabOffset)
                : base(adornedElement)
            {
                _brush = new ImageBrush(snapshot);
                _size = cardSize;
                _grabOffset = grabOffset;
                IsHitTestVisible = false;
            }

            public void UpdatePosition(Point pos)
            {
                _position = pos;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRectangle(_brush, null,
                    new Rect(
                        _position.X - _grabOffset.X,
                        _position.Y - _grabOffset.Y,
                        _size.Width, _size.Height));
            }
        }

        /// <summary>Draws a vertical accent line at the insertion point between cards.</summary>
        private class InsertionLineAdorner : Adorner
        {
            private readonly Brush _brush;
            private double _x, _y, _height, _width;
            private bool _visible;

            public InsertionLineAdorner(UIElement adornedElement, Brush accentBrush)
                : base(adornedElement)
            {
                _brush = accentBrush;
                IsHitTestVisible = false;
            }

            public void Update(double x, double y, double height, double width, bool visible)
            {
                _x = x; _y = y; _height = height; _width = width; _visible = visible;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (!_visible) return;
                dc.DrawRectangle(_brush, null, new Rect(_x - _width / 2, _y, _width, _height));
            }
        }
    }
}
