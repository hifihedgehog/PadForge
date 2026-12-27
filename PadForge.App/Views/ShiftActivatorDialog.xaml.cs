using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views
{
    /// <summary>
    /// The Shift Layer window (#574): makes or edits one
    /// <see cref="ShiftActivator"/>. The name, the input and what the
    /// layer's unmapped controls do show at once. The mode, the kind of
    /// input, the timing, how long the flyout shows the layer (#581) and
    /// the color are under More.
    /// </summary>
    public partial class ShiftActivatorDialog : DialogWindow, PadForge.Common.IRecordedInputs
    {
        public ShiftActivator Result { get; private set; }

        /// <summary>Set when the dialog closed by its Delete Layer button.
        /// <see cref="Result"/> is then null, and the caller asks before
        /// it deletes the layer.</summary>
        public bool DeleteRequested { get; private set; }

        private readonly HashSet<string> _existingLayerNames;
        private readonly HashSet<string> _existingLayerMasks;

        /// <summary>The mask identities a new or renamed layer may not
        /// take: every OTHER activator's mask, plus the reserved "Base"
        /// (round six, R8). "Base" is the synthetic base tab's mask AND
        /// the #254 macro-scope contract ("fires while Base is
        /// effectively engaged"), so a user layer whose IDENTITY is
        /// literally Base collides with that semantic and duplicates the
        /// picker entry. The display name may still read "Base"; the
        /// derived mask uniquifies to Base_2. Internal static so the
        /// reservation is testable without constructing the dialog.</summary>
        internal static HashSet<string> BuildReservedMasks(
            IEnumerable<ShiftActivator> otherActivators)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Base" };
            if (otherActivators != null)
            {
                foreach (var a in otherActivators)
                    if (!string.IsNullOrEmpty(a?.LayerMask)) set.Add(a.LayerMask);
            }
            return set;
        }

        /// <summary>Derives a layer's persisted mask from its display
        /// name: the name itself (whitespace-only falls back to "Shift"),
        /// with an underscore for each character that a text keyed by masks
        /// splits on (the key colors, the gyro activation and a Cycle queue),
        /// suffixed _2, _3... until it collides with nothing in
        /// <paramref name="reserved"/>. Split out of the OK handler so
        /// the Base reservation above is lockable by a test.</summary>
        internal static string DeriveUniqueMask(string name, HashSet<string> reserved)
        {
            // No null tolerance (round seven): a caller that forgot
            // BuildReservedMasks would silently skip the whole collision
            // walk, including the Base reservation, which is this
            // function's entire purpose. A null set therefore fails fast
            // (NullReferenceException at the Contains) instead of
            // succeeding wrongly.
            string baseMask = string.IsNullOrWhiteSpace(name) ? "Shift" : string.Join("_", name.Split('|', '>', ',', '=', ';'));
            string mask = baseMask;
            int suffix = 2;
            while (reserved.Contains(mask))
                mask = $"{baseMask}_{suffix++}";
            return mask;
        }
        private readonly IReadOnlyList<InputChoice> _buttonChoices;
        private readonly IReadOnlyList<InputChoice> _axisChoices;
        private readonly IReadOnlyList<ShiftActivator> _otherActivators;
        private readonly ShiftActivator _existing;
        private readonly PadForge.Services.RecorderService _recorder;
        private readonly int _padIndex;
        private bool _colorSet;
        private bool _suppressColorPickerWriteback;
        private bool _recordingPrimary;
        private bool _recordingChord;
        private EventHandler _recorderCanceled;
        private bool _baseMode;   // #119: editing only the Base layer's flyout appearance
        private string _selectedIcon = "";

        // The Flyout row (#581). It shows only while the Shift Layer Flyout
        // is on under Extras, Overlays, which the caller says. The stored
        // value the window opened with is kept, and a save from a window
        // whose row is hidden hands it back unchanged.
        private readonly bool _flyoutShown;
        private readonly string _flyoutStored;

        // Tracked so the matching RemoveValueChanged fires on Closed.
        // DependencyPropertyDescriptor holds a static strong reference to
        // the value-changed handler; without the explicit removal the
        // dialog leaks for the lifetime of the process.
        private System.ComponentModel.DependencyPropertyDescriptor _redDpd;
        private System.ComponentModel.DependencyPropertyDescriptor _greenDpd;
        private System.ComponentModel.DependencyPropertyDescriptor _blueDpd;
        private EventHandler _onRgbHandler;

        /// <summary>Base-appearance mode (#119): edit only the Base layer's
        /// display name, icon, and color dot for the engaged-layer flyout and
        /// the Base tab. Base has no activator input/mode/cycle, so every
        /// activator-specific row is collapsed. Save returns a
        /// <see cref="ShiftActivator"/> carrying just LayerName/Color/Icon
        /// and Flyout (LayerMask = "Base"); the caller stores those on the
        /// MappingSet. <paramref name="baseFlyout"/> is the set's stored
        /// <see cref="MappingSet.BaseFlyout"/>, and
        /// <paramref name="flyoutEnabled"/> says whether the Shift Layer
        /// Flyout is on, which is when the Flyout row shows (#581).</summary>
        public ShiftActivatorDialog(string baseName, string baseColor, string baseIcon,
            string baseFlyout = "", bool flyoutEnabled = false)
        {
            InitializeComponent();

            _baseMode = true;
            _flyoutShown = flyoutEnabled;
            _flyoutStored = baseFlyout ?? "";
            Title = Strings.Instance.Pad_Shift_BaseConfigTitle;
            // The line under the title lists what the window sets, the
            // flyout's time among it while that row shows.
            Subtitle = flyoutEnabled
                ? Strings.Instance.Pad_Shift_BaseSubtitle_Flyout
                : Strings.Instance.Pad_Shift_BaseSubtitle;

            LayerNameBox.Text = baseName ?? "";

            if (!string.IsNullOrEmpty(baseColor))
            {
                var c = ParseColor(baseColor);
                if (c.HasValue)
                {
                    _suppressColorPickerWriteback = true;
                    ColorPicker.Red = c.Value.R;
                    ColorPicker.Green = c.Value.G;
                    ColorPicker.Blue = c.Value.B;
                    _suppressColorPickerWriteback = false;
                    _colorSet = true;
                }
            }

            // Same RGB-watch wiring + leak teardown as the main ctor, scoped
            // to this mode (no recorder, no input lists).
            _redDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.RedProperty, typeof(ColorPickerControl));
            _greenDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.GreenProperty, typeof(ColorPickerControl));
            _blueDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.BlueProperty, typeof(ColorPickerControl));
            _onRgbHandler = (_, __) => OnColorPickerChanged();
            _redDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            _greenDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            _blueDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            UpdateHexBoxFromPicker();

            InitEmojiPicker(baseIcon ?? "");
            InitFlyoutRow();
            CollapseForBaseMode();

            Loaded += (_, __) => { LayerNameBox.Focus(); LayerNameBox.SelectAll(); };
            Closed += (_, __) =>
            {
                if (_onRgbHandler != null)
                {
                    _redDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _greenDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _blueDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _onRgbHandler = null;
                }
            };
        }

        /// <summary>Base mode shows the name row, the flyout row and the
        /// color and nothing else: Base has no input, no mode and no
        /// unmapped controls. The flyout row and the color leave More, which
        /// is hidden with every row it holds, and stand under the name in
        /// that order.</summary>
        private void CollapseForBaseMode()
        {
            foreach (var row in new UIElement[] { InputRow, ChordSecondRow, AxisThresholdRow, UnmappedRow, ShiftMore })
                row.Visibility = Visibility.Collapsed;
            MorePanel.Children.Remove(FlyoutRow);
            BodyPanel.Children.Add(FlyoutRow);
            MorePanel.Children.Remove(ColorBlock);
            BodyPanel.Children.Add(ColorBlock);
        }

        /// <summary>Fills the Flyout row (#581) for the layer the window is
        /// for and shows it while the flyout itself is on. A shift layer has
        /// three choices and starts on While the Layer Is On. Base has two
        /// and starts on For 2 Seconds: it is on whenever no shift layer is,
        /// so it has no time of its own to stay for.</summary>
        private void InitFlyoutRow()
        {
            var s = Strings.Instance;
            var choices = new List<ChoiceOption>();
            if (!_baseMode)
                choices.Add(new ChoiceOption { Value = LayerFlyout.Stay, Name = s.Pad_Shift_Flyout_Stay });
            choices.Add(new ChoiceOption { Value = LayerFlyout.Brief, Name = s.Pad_Shift_Flyout_Brief });
            choices.Add(new ChoiceOption { Value = LayerFlyout.Off, Name = s.Pad_Shift_Flyout_Off });
            FlyoutCombo.ItemsSource = choices;
            FlyoutCombo.SelectedValue = _baseMode
                ? LayerFlyout.OfBase(_flyoutStored)
                : LayerFlyout.OfLayer(_flyoutStored);

            string tip = _baseMode ? s.Pad_Shift_Flyout_Base_Tooltip : s.Pad_Shift_Flyout_Tooltip;
            FlyoutLabel.ToolTip = tip;
            FlyoutCombo.ToolTip = tip;
            FlyoutRow.Visibility = _flyoutShown ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The value a save stores for the layer's Flyout choice:
        /// empty for the layer's default. A window whose row is hidden never
        /// showed the choice, so it hands back what the layer had.</summary>
        internal string FlyoutToStore()
        {
            if (!_flyoutShown) return _flyoutStored;
            string choice = FlyoutCombo.SelectedValue as string;
            return _baseMode ? LayerFlyout.StoreBase(choice) : LayerFlyout.StoreLayer(choice);
        }

        public ShiftActivatorDialog(
            IReadOnlyList<InputChoice> availableInputs,
            ShiftActivator existing,
            IEnumerable<ShiftActivator> otherActivators,
            PadForge.Services.RecorderService recorder = null,
            int padIndex = -1,
            bool flyoutEnabled = false)
        {
            InitializeComponent();
            _existing = existing;
            _recorder = recorder;
            // A click on a button of this window is no input of its
            // recording (RecordedClick).
            DataContext = recorder;
            _padIndex = padIndex;
            // Whether the Shift Layer Flyout is on, which is when the
            // Flyout row shows (#581).
            _flyoutShown = flyoutEnabled;
            _flyoutStored = existing?.Flyout ?? "";

            // A freeform recording that is DROPPED, by a timeout or by the
            // other record button starting one, never calls its callback:
            // RecorderService.CancelRecording nulls _freeformCallback and
            // raises RecordingCanceled instead. Both record buttons here set
            // their flag and swap to the Stop glyph on start and clear it in
            // that callback, so without this a drop left the button
            // showing Stop with _recordingPrimary/_recordingChord latched true,
            // and the next click read as "cancel" instead of starting a new
            // recording. MainWindow subscribes for exactly this reason and
            // hand-heals its own freeform consumers. This dialog is the
            // consumer that was missed. Recorder ticks on a DispatcherTimer
            // (its own thread-model note), so this arrives on the UI thread.
            if (_recorder != null)
            {
                _recorderCanceled = (_, __) =>
                {
                    if (_recordingPrimary) SetPrimaryRecording(false);
                    if (_recordingChord) SetChordRecording(false);
                };
                _recorder.RecordingCanceled += _recorderCanceled;
            }

            // Split the cross-device input list into button-class (Button,
            // POV-direction) and axis-class (Axis, Slider).
            var buttons = new List<InputChoice>();
            var axes = new List<InputChoice>();
            foreach (var c in availableInputs ?? Array.Empty<InputChoice>())
            {
                if (c == null) continue;
                var d = c.Descriptor ?? "";
                // Abstract Gamepad stick/trigger aliases (#9) fold to their
                // canonical "Axis N" form so they land in the axis class.
                d = PadForge.Engine.Common.Mapping.SourceCoercion.ResolveGamepadAlias(d) ?? d;
                // Touchpad pressure (#239) is axis-class: it carries an
                // analog magnitude, and the Axis-kind activator's
                // threshold slider is exactly what makes "whole pad
                // pressed 60% = layer" expressible. Landing it in the
                // button class evaluated it at the fixed default 50.
                if (d.StartsWith("Axis ", StringComparison.OrdinalIgnoreCase)
                    || d.StartsWith("Slider ", StringComparison.OrdinalIgnoreCase)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadPressureDescriptor(d))
                    axes.Add(c);
                else
                    buttons.Add(c);
            }
            _buttonChoices = buttons;
            _axisChoices = axes;
            _otherActivators = otherActivators?.Where(a => a != null).ToList()
                ?? new List<ShiftActivator>();

            // Populate the Cycle layer list with the OTHER layers on this slot.
            // Each item carries a LayerMask.
            var cycleItems = new List<LayerOption>();
            foreach (var a in _otherActivators)
            {
                var display = string.IsNullOrEmpty(a.LayerName) ? a.LayerMask : a.LayerName;
                cycleItems.Add(new LayerOption { LayerMask = a.LayerMask ?? "", DisplayName = display });
            }
            // #119: include the activator's OWN layer in the cycle queue. A
            // Next/Previous pair walking one queue must each list the SAME set
            // of layers to share a cursor, and a queue can include the walker's
            // own layer. Without this the own layer is unreachable and two
            // buttons can never hold an identical list.
            if (existing != null && !string.IsNullOrEmpty(existing.LayerMask)
                && !cycleItems.Exists(o => string.Equals(o.LayerMask, existing.LayerMask, StringComparison.Ordinal)))
            {
                var ownDisplay = string.IsNullOrEmpty(existing.LayerName) ? existing.LayerMask : existing.LayerName;
                cycleItems.Add(new LayerOption { LayerMask = existing.LayerMask, DisplayName = ownDisplay });
            }
            // Canonical order (by mask) so two activators that check the same
            // set produce the same pipe-joined string, the shared-cursor key.
            cycleItems.Sort((x, y) => string.CompareOrdinal(x.LayerMask, y.LayerMask));
            CycleLayersList.ItemsSource = cycleItems;

            // v9 host-layer condition (#370 follow-up): Any Layer (empty
            // mask, the historical behavior), Base, then the slot's layers
            // in the cycle list's canonical order (own layer included when
            // editing: hosted-in-its-own-layer is the release-only shape).
            // A stale host mask (its layer was deleted) is preserved as a
            // raw-mask option instead of being silently rewritten to Any:
            // the gate is inert either way, but Save must not broaden the
            // activator to fire-anywhere behind the user's back.
            var hostItems = new List<LayerOption>
            {
                new LayerOption { LayerMask = "", DisplayName = Strings.Instance.Pad_Shift_HostLayerAny },
                new LayerOption { LayerMask = "Base", DisplayName = "Base" },
            };
            hostItems.AddRange(cycleItems);
            string existingHost = existing?.HostLayerMask ?? "";
            if (!string.IsNullOrEmpty(existingHost)
                && !hostItems.Exists(o => string.Equals(o.LayerMask, existingHost, StringComparison.Ordinal)))
                hostItems.Add(new LayerOption { LayerMask = existingHost, DisplayName = existingHost });
            HostLayerCombo.ItemsSource = hostItems;
            HostLayerCombo.SelectedValue = existingHost;

            // Validation context.
            _existingLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in _otherActivators)
            {
                if (!string.IsNullOrEmpty(a.LayerName)) _existingLayerNames.Add(a.LayerName);
            }
            _existingLayerMasks = BuildReservedMasks(_otherActivators);

            // Bind the data-shaped option lists for the two two-line
            // dropdowns. Set ItemsSource BEFORE SelectedValue so the
            // SelectedValuePath="Value" wiring can resolve the matching item.
            KindCombo.ItemsSource = BuildKindOptions();
            ModeCombo.ItemsSource = BuildModeOptions();

            // Pre-populate fields when editing.
            if (existing != null)
            {
                LayerNameBox.Text = string.IsNullOrEmpty(existing.LayerName)
                    ? (existing.LayerMask ?? "")
                    : existing.LayerName;
                KindCombo.SelectedValue = existing.Kind ?? "Button";
                ModeCombo.SelectedValue = existing.Mode ?? "Hold";
                AxisThresholdSlider.Value = existing.AxisThreshold;
                DelaySlider.Value = existing.DelayMs;
                AutoCancelSlider.Value = existing.AutoCancelMs;
                // Fall Through to Base is the first choice, Do Nothing the second.
                InheritUnmappedCombo.SelectedIndex = existing.InheritUnmapped ? 0 : 1;
                PostponeMappingBox.IsChecked = existing.PostponeMapping;
                FireOnReleaseBox.IsChecked = existing.FireOnRelease;

                // Color: parse hex into picker RGB; set _colorSet flag.
                if (!string.IsNullOrEmpty(existing.Color))
                {
                    var c = ParseColor(existing.Color);
                    if (c.HasValue)
                    {
                        _suppressColorPickerWriteback = true;
                        ColorPicker.Red = c.Value.R;
                        ColorPicker.Green = c.Value.G;
                        ColorPicker.Blue = c.Value.B;
                        _suppressColorPickerWriteback = false;
                        _colorSet = true;
                    }
                }

                // Select Cycle layers from the pipe-separated string.
                SelectCycleLayers(existing.CycleLayers ?? "");
                CycleWrapBox.IsChecked = existing.CycleWrap;
                CycleIncludeBaseBox.IsChecked = existing.CycleIncludeBase;

                Loaded += (_, __) => SelectInputs(existing);
            }
            else
            {
                LayerNameBox.Text = SuggestNextLayerName(_otherActivators);
                KindCombo.SelectedValue = "Button";
                ModeCombo.SelectedValue = "Hold";
                AxisThresholdSlider.Value = 0.5;
                DelaySlider.Value = 0;
                InheritUnmappedCombo.SelectedIndex = 1;
                CycleWrapBox.IsChecked = true;
                CycleIncludeBaseBox.IsChecked = false;
                // Honor the picker's initial color on first save. Without this
                // the user sees blue in the picker but the tab strip shows gray
                // because _colorSet stayed false until they dragged the picker.
                // Reset always takes it back to empty.
                _colorSet = true;
            }

            // Watch the picker's RGB DPs so any user drag flags color-set.
            // DependencyPropertyDescriptor pumps the change events without
            // requiring a custom event on ColorPickerControl. Stash the
            // DPDs + handler on instance fields so Closed can RemoveValueChanged.
            _redDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.RedProperty, typeof(ColorPickerControl));
            _greenDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.GreenProperty, typeof(ColorPickerControl));
            _blueDpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ColorPickerControl.BlueProperty, typeof(ColorPickerControl));
            _onRgbHandler = (_, __) => OnColorPickerChanged();
            _redDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            _greenDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            _blueDpd?.AddValueChanged(ColorPicker, _onRgbHandler);
            UpdateHexBoxFromPicker();

            ApplyKindVisibility();
            ApplyModeVisibility();
            RefreshInputComboSources();
            ShowInputPicks();
            InitEmojiPicker(existing?.Icon ?? "");
            InitFlyoutRow();

            // A layer that exists can be deleted from here. Base never comes
            // through this constructor, and a leftover entry that carries
            // its mask is deleted from the layer bar, which words that
            // confirm for what it does.
            DeleteLayerButton.Visibility = existing != null
                && !string.Equals(existing.LayerMask, "Base", StringComparison.Ordinal)
                ? Visibility.Visible : Visibility.Collapsed;
            ShiftMore.IsExpanded = UsesMore(existing, flyoutEnabled);
            // More's hint lists what More holds, the flyout among it while
            // that row shows.
            if (flyoutEnabled) ShiftMore.Hint = Strings.Instance.Pad_Shift_MoreHint_Flyout;

            Loaded += (_, __) =>
            {
                LayerNameBox.Focus();
                LayerNameBox.SelectAll();
            };

            // Cancel any freeform recording session if the dialog is closed
            // (Cancel button, Esc, or the X close). Without this the
            // recorder keeps polling against a closed dialog and the next
            // input would fire into a vanished callback.
            Closed += (_, __) =>
            {
                if (_recordingPrimary || _recordingChord)
                    _recorder?.CancelRecording();
                // Matching detach for the subscription above. The
                // recorder outlives this dialog, so leaving it attached would
                // hold the closed window alive and fire glyph writes into it.
                if (_recorderCanceled != null && _recorder != null)
                {
                    _recorder.RecordingCanceled -= _recorderCanceled;
                    _recorderCanceled = null;
                }
                if (_onRgbHandler != null)
                {
                    _redDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _greenDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _blueDpd?.RemoveValueChanged(ColorPicker, _onRgbHandler);
                    _onRgbHandler = null;
                }
            };
        }

        private void OnColorPickerChanged()
        {
            if (_suppressColorPickerWriteback) return;
            _colorSet = true;
            UpdateHexBoxFromPicker();
        }

        /// <summary>The swatch and the hex field say the layer's color. A
        /// layer with none shows an empty swatch and an empty field, which
        /// reads None, and not the color the plate happens to stand at.</summary>
        private void UpdateHexBoxFromPicker()
        {
            if (ColorHexBox == null) return;
            ColorHexBox.Text = _colorSet ? $"{ColorPicker.Red:X2}{ColorPicker.Green:X2}{ColorPicker.Blue:X2}" : string.Empty;
            ColorPreviewFill.Visibility = _colorSet ? Visibility.Visible : Visibility.Hidden;
        }

        private void ColorHexBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                ColorHexBox_Apply();
        }

        private void ColorHexBox_LostFocus(object sender, RoutedEventArgs e)
            => ColorHexBox_Apply();

        private void ColorHexBox_Apply()
        {
            if (ColorHexBox == null) return;
            string text = (ColorHexBox.Text ?? "").Trim();
            if (text.StartsWith("#")) text = text.Substring(1);

            if (text.Length == 6
                && byte.TryParse(text.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(text.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(text.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte b))
            {
                ColorPicker.Red = r;
                ColorPicker.Green = g;
                ColorPicker.Blue = b;
                // A typed color is a color, the plate's own one included,
                // which changes nothing on the plate.
                _colorSet = true;
            }

            // Always reformat to canonical RRGGBB (echo back on success,
            // revert on failure).
            UpdateHexBoxFromPicker();
        }

        private void ClearColor_Click(object sender, RoutedEventArgs e)
        {
            _colorSet = false;
            _suppressColorPickerWriteback = true;
            ColorPicker.Red = 0;
            ColorPicker.Green = 0;
            ColorPicker.Blue = 0;
            _suppressColorPickerWriteback = false;
            UpdateHexBoxFromPicker();
        }

        private void ResetRed_Click(object sender, RoutedEventArgs e)
            => ColorPicker.Red = 0;

        private void ResetGreen_Click(object sender, RoutedEventArgs e)
            => ColorPicker.Green = 0;

        private void ResetBlue_Click(object sender, RoutedEventArgs e)
            => ColorPicker.Blue = 0;

        private static Color? ParseColor(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color c) return c;
            }
            catch { }
            return null;
        }

        private void SelectCycleLayers(string pipeSeparated)
        {
            if (string.IsNullOrEmpty(pipeSeparated)) return;
            var masks = new HashSet<string>(
                pipeSeparated.Split('|', StringSplitOptions.RemoveEmptyEntries),
                StringComparer.Ordinal);
            foreach (var item in CycleLayersList.Items)
            {
                if (item is LayerOption opt && masks.Contains(opt.LayerMask))
                {
                    CycleLayersList.SelectedItems.Add(item);
                }
            }
        }

        private void SelectInputs(ShiftActivator existing)
        {
            // Each picker selects the entry on the stored device, or that
            // device's own entry for an abstract "Gamepad ..." name picked
            // under it, which the device groups no longer list. Without it the
            // saved input could not be re-selected and Save would block.
            if (InputCombo.ItemsSource != null)
            {
                var found = PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    InputCombo.Items.OfType<InputChoice>(), existing.Descriptor, existing.DeviceGuid);
                if (found != null) InputCombo.SelectedItem = found;
            }
            // The second picker holds the chord second half (Kind=Chord) or the
            // Cycle Previous button (Mode=Cycle, #119).
            bool isCycle = string.Equals(existing.Mode, "Cycle", StringComparison.Ordinal);
            string secondDesc = isCycle ? existing.CyclePrevDescriptor : existing.ChordSecondDescriptor;
            string secondGuid = isCycle ? existing.CyclePrevDeviceGuid : existing.ChordSecondDeviceGuid;
            if (ChordSecondCombo.ItemsSource != null && !string.IsNullOrEmpty(secondDesc))
            {
                var found = PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    ChordSecondCombo.Items.OfType<InputChoice>(), secondDesc, secondGuid);
                if (found != null) ChordSecondCombo.SelectedItem = found;
            }
        }

        /// <summary>Whether a layer uses a setting that More holds, so More
        /// opens with it: a mode other than Hold, a kind other than one
        /// button, a host layer, Fire on Release, the input's own mapping
        /// kept, a delay, an auto-cancel, a Cycle list, or a Flyout choice
        /// other than the default while the Flyout row shows
        /// (<paramref name="flyoutShown"/>, #581). The color alone does not
        /// open it, and a new layer starts with More closed.</summary>
        internal static bool UsesMore(ShiftActivator existing, bool flyoutShown = false)
            => existing != null
               && (!string.Equals(existing.Mode ?? "Hold", "Hold", StringComparison.Ordinal)
                   || !string.Equals(existing.Kind ?? "Button", "Button", StringComparison.Ordinal)
                   || !string.IsNullOrEmpty(existing.HostLayerMask)
                   || existing.FireOnRelease
                   || existing.PostponeMapping
                   || existing.DelayMs != 0
                   || existing.AutoCancelMs != 0
                   || !string.IsNullOrEmpty(existing.CycleLayers)
                   || (flyoutShown && LayerFlyout.OfLayer(existing.Flyout) != LayerFlyout.Stay));

        /// <summary>An input picker says Choose an Input until it has a
        /// pick, and its tooltip names the device the pick is on, or says
        /// Unassigned with none.</summary>
        private void InputPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // A pick from the list ends the recording that would replace it.
            // The recorder's own pick comes after its recording has ended.
            if (e.AddedItems.Count > 0 && _recordingPrimary && ReferenceEquals(sender, InputCombo))
            {
                _recorder?.CancelRecording();
                SetPrimaryRecording(false);
            }
            if (e.AddedItems.Count > 0 && _recordingChord && ReferenceEquals(sender, ChordSecondCombo))
            {
                _recorder?.CancelRecording();
                SetChordRecording(false);
            }
            ShowInputPicks();
        }

        private void ShowInputPicks()
        {
            ShowInputPick(InputCombo, InputPlaceholder);
            ShowInputPick(ChordSecondCombo, ChordSecondPlaceholder);
        }

        private static void ShowInputPick(ComboBox picker, TextBlock placeholder)
        {
            var pick = picker.SelectedItem as InputChoice;
            placeholder.Visibility = pick == null ? Visibility.Visible : Visibility.Collapsed;
            string device = pick == null ? Strings.Instance.Common_Unassigned : pick.DeviceLabel;
            picker.ToolTip = string.IsNullOrEmpty(device) ? null : device;
            AutomationProperties.SetHelpText(picker, device ?? string.Empty);
        }

        private void RefreshInputComboSources()
        {
            string kind = KindCombo.SelectedValue as string ?? "Button";
            var primaryList = kind == "Axis" ? _axisChoices : _buttonChoices;

            var view = CollectionViewSource.GetDefaultView(primaryList);
            if (view?.GroupDescriptions != null)
            {
                view.GroupDescriptions.Clear();
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
            }
            InputCombo.ItemsSource = view;

            var chordView = CollectionViewSource.GetDefaultView(_buttonChoices);
            if (chordView?.GroupDescriptions != null)
            {
                chordView.GroupDescriptions.Clear();
                chordView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
            }
            ChordSecondCombo.ItemsSource = chordView;
        }

        private void KindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyKindVisibility();
            RefreshInputComboSources();
        }

        private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyModeVisibility();
        }

        /// <summary>A choice of the mode and kind pickers: its name, and a
        /// line on what it does that the open list shows under the name. A
        /// screen reader reads the choice by its name.</summary>
        private class ChoiceOption
        {
            public string Value { get; set; } = "";
            public string Name { get; set; } = "";
            public string Description { get; set; } = "";

            public override string ToString() => Name;
        }

        private static System.Collections.Generic.IReadOnlyList<ChoiceOption> BuildKindOptions()
        {
            var s = Strings.Instance;
            return new[]
            {
                new ChoiceOption { Value = "Button", Name = s.Pad_Shift_KindButton, Description = s.Pad_Shift_KindButton_Subtitle },
                new ChoiceOption { Value = "Chord",  Name = s.Pad_Shift_KindChord,  Description = s.Pad_Shift_KindChord_Subtitle  },
                new ChoiceOption { Value = "Axis",   Name = s.Pad_Shift_KindAxis,   Description = s.Pad_Shift_KindAxis_Subtitle   },
            };
        }

        private static System.Collections.Generic.IReadOnlyList<ChoiceOption> BuildModeOptions()
        {
            var s = Strings.Instance;
            return new[]
            {
                new ChoiceOption { Value = "Hold",   Name = s.Pad_Shift_ModeHold,   Description = s.Pad_Shift_ModeHold_Subtitle   },
                new ChoiceOption { Value = "Toggle", Name = s.Pad_Shift_ModeToggle, Description = s.Pad_Shift_ModeToggle_Subtitle },
                new ChoiceOption { Value = "Custom", Name = s.Pad_Shift_ModeCustom, Description = s.Pad_Shift_ModeCustom_Subtitle },
                new ChoiceOption { Value = "Cycle",  Name = s.Pad_Shift_ModeCycle,  Description = s.Pad_Shift_ModeCycle_Subtitle  },
                new ChoiceOption { Value = "Sticky", Name = s.Pad_Shift_ModeSticky, Description = s.Pad_Shift_ModeSticky_Subtitle },
                new ChoiceOption { Value = "Passive", Name = s.Pad_Shift_ModePassive, Description = s.Pad_Shift_ModePassive_Subtitle },
            };
        }

        private void ApplyKindVisibility()
        {
            string kind = KindCombo.SelectedValue as string ?? "Button";
            bool isChord = kind == "Chord";
            bool isAxis = kind == "Axis";
            ChordSecondRow.Visibility = isChord ? Visibility.Visible : Visibility.Collapsed;
            AxisThresholdRow.Visibility = isAxis ? Visibility.Visible : Visibility.Collapsed;
        }

        // ─────────────────────────────────────────────
        //  Record / Clear handlers for the input pickers
        //
        //  Record routes through RecorderService.StartRecordingFreeform —
        //  the first button / POV / axis on any device assigned to this
        //  slot wins, and we update the ComboBox SelectedItem to the
        //  matching InputChoice. Clear empties the selection. Buttons fall
        //  back to no-op when no recorder was supplied (theoretical guard).
        // ─────────────────────────────────────────────

        private void InputRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_recordingPrimary) { _recorder?.CancelRecording(); SetPrimaryRecording(false); return; }
            if (_recorder == null || _padIndex < 0) return;
            _recorder.StartRecordingFreeform(_padIndex, (guid, descriptor) =>
            {
                SetPrimaryRecording(false);
                AssignToCombo(InputCombo, guid, descriptor);
            });
            SetPrimaryRecording(_recorder.IsRecording);
        }

        private void InputClear_Click(object sender, RoutedEventArgs e)
        {
            if (_recordingPrimary) _recorder?.CancelRecording();
            SetPrimaryRecording(false);
            InputCombo.SelectedItem = null;
        }

        private void ChordSecondRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_recordingChord) { _recorder?.CancelRecording(); SetChordRecording(false); return; }
            if (_recorder == null || _padIndex < 0) return;
            _recorder.StartRecordingFreeform(_padIndex, (guid, descriptor) =>
            {
                SetChordRecording(false);
                AssignToCombo(ChordSecondCombo, guid, descriptor);
            });
            SetChordRecording(_recorder.IsRecording);
        }

        private void ChordSecondClear_Click(object sender, RoutedEventArgs e)
        {
            if (_recordingChord) _recorder?.CancelRecording();
            SetChordRecording(false);
            ChordSecondCombo.SelectedItem = null;
        }

        void PadForge.Common.IRecordedInputs.EndRecording(string picker)
        {
            if (picker == nameof(InputCombo) && _recordingPrimary || picker == nameof(ChordSecondCombo) && _recordingChord)
                _recorder?.CancelRecording();
        }

        private void SetPrimaryRecording(bool on)
        {
            _recordingPrimary = on;
            ShowRecording(InputRecordButton, on);
        }

        private void SetChordRecording(bool on)
        {
            _recordingChord = on;
            ShowRecording(ChordSecondRecordButton, on);
        }

        /// <summary>A record button's content is the glyph that says whether
        /// it records, which its face reads: the square and Stop for E71A,
        /// the dot and Record for E7C8. The glyph is not drawn, so the
        /// button is named by the same word.</summary>
        private static void ShowRecording(System.Windows.Controls.Button button, bool on)
        {
            button.Content = on ? "\uE71A" : "\uE7C8";
            AutomationProperties.SetName(button, on ? Strings.Instance.Common_Stop : Strings.Instance.Common_Record);
        }

        /// <summary>Resolves the (deviceGuid, descriptor) tuple returned by
        /// the freeform recorder to the matching <see cref="InputChoice"/>
        /// in the supplied ComboBox's ItemsSource. Falls back to a
        /// synthetic InputChoice when no match is found so the user's
        /// recorded value still saves through, even if the dropdown
        /// doesn't show a label for it.</summary>
        private static void AssignToCombo(ComboBox combo, string guid, string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) { combo.SelectedItem = null; return; }
            if (combo.ItemsSource is not System.Collections.IEnumerable items) return;
            foreach (var item in items)
            {
                if (item is InputChoice c
                    && string.Equals(c.Descriptor ?? "", descriptor, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.DeviceGuid ?? "", guid ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = c;
                    return;
                }
            }
            // No direct match — pick by descriptor only as a fallback so the
            // user's input lands somewhere visible.
            foreach (var item in items)
            {
                if (item is InputChoice c
                    && string.Equals(c.Descriptor ?? "", descriptor, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = c;
                    return;
                }
            }
        }

        private void ApplyModeVisibility()
        {
            string mode = ModeCombo.SelectedValue as string ?? "Hold";
            bool isCycle = mode == "Cycle";
            bool isPassive = mode == "Passive";
            var strings = Strings.Instance;
            // The line under the title says what the chosen mode does.
            Subtitle = mode switch
            {
                "Toggle" => strings.Pad_Shift_ModeToggle_Subtitle,
                "Custom" => strings.Pad_Shift_ModeCustom_Subtitle,
                "Cycle" => strings.Pad_Shift_ModeCycle_Subtitle,
                "Sticky" => strings.Pad_Shift_ModeSticky_Subtitle,
                "Passive" => strings.Pad_Shift_ModePassive_Subtitle,
                _ => strings.Pad_Shift_ModeHold_Subtitle,
            };
            CycleBlock.Visibility = isCycle ? Visibility.Visible : Visibility.Collapsed;

            // Passive (No Button, #119) layers have no activator at all. They are
            // reached only by a Cycle queue or a macro's Switch Layer action, so
            // hide every input row. Cycle hides the Kind selector (button-driven) and Delay (press-
            // to-step). The Postpone toggle only makes sense with an own input.
            InputRow.Visibility = isPassive ? Visibility.Collapsed : Visibility.Visible;
            // v9 host-layer condition: Passive has no input to gate.
            HostLayerRow.Visibility = isPassive ? Visibility.Collapsed : Visibility.Visible;
            KindRow.Visibility = (isPassive || isCycle) ? Visibility.Collapsed : Visibility.Visible;
            DelayRow.Visibility = (isPassive || isCycle) ? Visibility.Collapsed : Visibility.Visible;
            // Auto-cancel (#206) is Toggle-only: auto-unlatching was
            // flagged as surprising by the requester, and Hold/Sticky
            // have their own release semantics.
            bool isToggle = mode == "Toggle";
            AutoCancelRow.Visibility = isToggle ? Visibility.Visible : Visibility.Collapsed;
            // Fire on Release is edge-mode only: Hold is level-driven (both
            // edges already have jobs) and Passive has no button at all.
            bool edgeMode = mode == "Toggle" || mode == "Custom" || mode == "Cycle" || mode == "Sticky";
            FireOnReleaseBox.Visibility = edgeMode ? Visibility.Visible : Visibility.Collapsed;
            PostponeMappingBox.Visibility = isPassive ? Visibility.Collapsed : Visibility.Visible;

            if (isPassive)
            {
                ChordSecondRow.Visibility = Visibility.Collapsed;
                AxisThresholdRow.Visibility = Visibility.Collapsed;
                return;
            }

            // The input rows are labeled for what the input does in the
            // mode: it is held for a Hold layer, pressed for a Toggle, a
            // Latch or a Sticky one, and steps a Cycle layer on or back.
            if (isCycle)
            {
                if (!string.Equals(KindCombo.SelectedValue as string, "Button", StringComparison.Ordinal))
                    KindCombo.SelectedValue = "Button";   // -> button-only combos
                InputLabel.Text = strings.Pad_Shift_NextLayerWith;
                ChordLabel.Text = strings.Pad_Shift_PreviousLayerWith;
                ChordSecondRow.Visibility = Visibility.Visible;
            }
            else
            {
                InputLabel.Text = mode == "Hold" ? strings.Pad_Shift_HeldWith : strings.Pad_Shift_PressedWith;
                ChordLabel.Text = strings.Pad_Shift_AndWith;
                ApplyKindVisibility();   // chord / axis rows revert to kind-driven
            }
        }

        private static string SuggestNextLayerName(IEnumerable<ShiftActivator> existing)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existing != null)
                foreach (var a in existing)
                    if (a != null && !string.IsNullOrEmpty(a.LayerName)) taken.Add(a.LayerName);
            for (int i = 1; i < 1000; i++)
            {
                var candidate = $"Shift {i}";
                if (!taken.Contains(candidate)) return candidate;
            }
            return "Shift";
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            // A typed value reaches its slider when its box loses focus, and
            // Enter presses Save while the box still has it.
            if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox typed)
                typed.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            if (_baseMode)
            {
                // Base-appearance mode: only name/color/icon and the flyout
                // choice matter. Name may be empty (falls back to the
                // localized Base label downstream).
                string baseColorHex = _colorSet
                    ? $"#{ColorPicker.Red:X2}{ColorPicker.Green:X2}{ColorPicker.Blue:X2}"
                    : "";
                Result = new ShiftActivator
                {
                    LayerMask = "Base",
                    LayerName = (LayerNameBox.Text ?? "").Trim(),
                    Color = baseColorHex,
                    Icon = _selectedIcon ?? "",
                    Flyout = FlyoutToStore(),
                };
                DialogResult = true;
                Close();
                return;
            }

            string name = (LayerNameBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(name))
            {
                ShowHint(Strings.Instance.Pad_Shift_HintNameRequired);
                LayerNameBox.Focus();
                return;
            }
            if (_existingLayerNames.Contains(name))
            {
                ShowHint(Strings.Instance.Pad_Shift_HintNameDuplicate);
                LayerNameBox.Focus();
                LayerNameBox.SelectAll();
                return;
            }
            // Mode decides whether a button is required (#119). Passive (No
            // Button) has none by design. Cycle's Next/Previous are optional, so
            // it can be set up incrementally. Hold/Toggle/Custom/Sticky drive off
            // a button, so require one.
            string mode = ModeCombo.SelectedValue as string ?? "Hold";
            bool isPassive = mode == "Passive";
            bool isCycle = mode == "Cycle";
            InputChoice input = InputCombo.SelectedItem as InputChoice;
            if (!isPassive && !isCycle && input == null)
            {
                ShowHint(Strings.Instance.Pad_Shift_HintInputRequired);
                InputCombo.Focus();
                return;
            }
            string kind = KindCombo.SelectedValue as string ?? "Button";
            InputChoice chordSecond = ChordSecondCombo.SelectedItem as InputChoice;
            // A chord needs both halves, but only when a primary input is set.
            if (input != null && kind == "Chord" && chordSecond == null)
            {
                ShowHint(Strings.Instance.Pad_Shift_HintInputRequired);
                ChordSecondCombo.Focus();
                return;
            }

            string mask = DeriveUniqueMask(name, _existingLayerMasks);

            // v9 host-layer condition. Cleared for Passive (no input to
            // gate), the AutoCancelMs convention: a hidden field must not
            // spring to life if the user later switches the mode.
            string hostLayerMask = isPassive ? "" : (HostLayerCombo.SelectedValue as string ?? "");

            string cycleLayers = "";
            // Only a Cycle activator carries a ring (audit 2026-07-25 round
            // four, R26). The list is merely HIDDEN when the mode is not
            // Cycle, so serializing its lingering selection stamped a
            // phantom ring onto a Hold/Latch/Toggle activator, and
            // SlotDeclaresMask / the picker then treated those dead stops
            // as engageable layers.
            if (isCycle && CycleLayersList.SelectedItems != null && CycleLayersList.SelectedItems.Count > 0)
            {
                // Walk Items (canonical display order), not SelectedItems
                // (selection order), so the saved string is deterministic and
                // two activators that check the same set match byte-for-byte
                // (#119, the shared-cursor key).
                var picked = new List<string>();
                foreach (var item in CycleLayersList.Items)
                    if (item is LayerOption opt && CycleLayersList.SelectedItems.Contains(item)
                        && !string.IsNullOrEmpty(opt.LayerMask))
                        picked.Add(opt.LayerMask);
                cycleLayers = string.Join("|", picked);
            }

            string colorHex = _colorSet
                ? $"#{ColorPicker.Red:X2}{ColorPicker.Green:X2}{ColorPicker.Blue:X2}"
                : "";

            // The second input picker doubles as the chord second half (Kind=
            // Chord) or the Cycle Previous button (Mode=Cycle, #119). mode/isCycle
            // were resolved during validation above.
            Result = new ShiftActivator
            {
                LayerName = name,
                LayerMask = mask,
                DeviceGuid = input?.DeviceGuid ?? "",
                Descriptor = input?.Descriptor ?? "",
                Mode = mode,
                Kind = kind,
                InheritUnmapped = InheritUnmappedCombo.SelectedIndex == 0,
                ChordSecondDeviceGuid = isCycle ? "" : (chordSecond?.DeviceGuid ?? ""),
                ChordSecondDescriptor = isCycle ? "" : (chordSecond?.Descriptor ?? ""),
                AxisThreshold = AxisThresholdSlider.Value,
                AxisRest = kind == "Axis" ? AxisRestOf(input, _existing) : 0,
                HostLayerMask = hostLayerMask,
                CycleLayers = cycleLayers,
                CyclePrevDeviceGuid = isCycle ? (chordSecond?.DeviceGuid ?? "") : "",
                CyclePrevDescriptor = isCycle ? (chordSecond?.Descriptor ?? "") : "",
                CycleWrap = CycleWrapBox.IsChecked == true,
                CycleIncludeBase = CycleIncludeBaseBox.IsChecked == true,
                DelayMs = (int)Math.Round(DelaySlider.Value),
                AutoCancelMs = mode == "Toggle" ? (int)Math.Round(AutoCancelSlider.Value) : 0,
                PostponeMapping = PostponeMappingBox.IsChecked == true,
                // Zeroed for the non-edge modes exactly like AutoCancelMs: a
                // Hold activator must not carry a hidden flag that springs to
                // life if the user later switches the mode.
                FireOnRelease = (mode == "Toggle" || mode == "Custom" || mode == "Cycle" || mode == "Sticky")
                    && FireOnReleaseBox.IsChecked == true,
                Color = colorHex,
                Icon = _selectedIcon ?? "",
                Flyout = FlyoutToStore(),
            };

            DialogResult = true;
            Close();
        }

        /// <summary>The end the picked axis rests at (ShiftActivator.AxisRest),
        /// read as the window is saved. While its device is away the one
        /// saved for the same input stays.</summary>
        internal static int AxisRestOf(InputChoice input, ShiftActivator existing)
            => input == null ? 0
            : PadForge.Common.Input.InputManager.EndAxisRestsAt(input.Descriptor, input.DeviceGuid)
                ?? (existing != null && existing.Descriptor == input.Descriptor
                    && string.Equals(existing.DeviceGuid, input.DeviceGuid, StringComparison.OrdinalIgnoreCase)
                        ? existing.AxisRest : 0);

        private void ResetAutoCancel_Click(object sender, RoutedEventArgs e)
        {
            AutoCancelSlider.Value = 0;
        }

        private void ResetDelay_Click(object sender, RoutedEventArgs e)
        {
            DelaySlider.Value = 0;
        }

        private void ShowHint(string text)
        {
            HintText.Text = text;
            HintText.Visibility = Visibility.Visible;
        }

        /// <summary>Delete Layer closes the dialog with nothing to save.
        /// The caller asks before it deletes, since the layer's rows go
        /// with it.</summary>
        private void DeleteLayerButton_Click(object sender, RoutedEventArgs e)
        {
            DeleteRequested = true;
            DialogResult = true;
        }

        /// <summary>Adapter so the existing list-population code can bind
        /// against simple "(LayerMask, DisplayName)" rows. Mirrors how
        /// InputChoice wraps the (DeviceGuid, Descriptor, DisplayName)
        /// pair for the input picker. A screen reader reads the row by
        /// its name.</summary>
        private class LayerOption
        {
            public string LayerMask { get; set; } = "";
            public string DisplayName { get; set; } = "";

            public override string ToString() => DisplayName;
        }

        // ─────────────────────────────────────────────
        //  Layer icon (the shared icon picker, #471)
        // ─────────────────────────────────────────────

        /// <summary>One category of the emoji catalog the shared icon picker
        /// offers (#471). Shift layers had it first, so it lives here.</summary>
        internal sealed class EmojiCategory
        {
            public string Name { get; set; } = "";
            /// <summary>The category's name in the current language, the
            /// picker's tooltip (#471).</summary>
            public string DisplayName => PadForge.Resources.Strings.Strings.Get("Emoji_Category_" + Name);
            public string Glyph { get; set; } = "";
            public string[] Emojis { get; set; } = Array.Empty<string>();
        }

        private void InitEmojiPicker(string preset)
        {
            _selectedIcon = preset ?? "";
            ShowSelectedIcon();
        }

        /// <summary>The button shows the layer's icon as the flyout will: a
        /// picture that resolves, else the emoji, else the default ⇧ (a
        /// picture that no longer resolves also shows ⇧).</summary>
        private void ShowSelectedIcon()
        {
            var image = PadForge.Common.MenuIconResolver.ResolveLayerIcon(_selectedIcon, out string glyph);
            IconPickerImage.Source = image;
            IconPickerImage.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
            IconPickerGlyph.Visibility = image != null ? Visibility.Collapsed : Visibility.Visible;
            IconPickerGlyph.Text = glyph;
        }

        private void IconPickerButton_Click(object sender, RoutedEventArgs e)
        {
            IconPickerHost.Open(IconPickerButton, _selectedIcon,
                PadForge.Resources.Strings.Strings.Instance.Pad_Shift_Icon_Reset,
                reference =>
                {
                    _selectedIcon = reference ?? "";
                    ShowSelectedIcon();
                });
        }

        internal static readonly EmojiCategory[] EmojiCatalog = new[]
        {
            new EmojiCategory
            {
                Name = "Smileys",
                Glyph = "😀",
                Emojis = new[]
                {
                    "😀","😄","😆","😅","🤣","😂","🙂","🙃","😉","😊",
                    "😇","🥰","😍","🤩","😘","😋","😛","😜","🤪","😝",
                    "🤗","🤭","🤫","🤔","🤐","😐","😑","😶","😏","😒",
                    "🙄","😬","🤥","😌","😔","😴","😷","🤒","🤕","🤢",
                    "🤮","🤧","🥵","🥶","🥴","😵","🤯","🤠","🥳","🥸",
                    "😎","🤓","🧐","🥺","😢","😭","😱","😖","😞","😓",
                    "😩","😫","🥱","😡","😠","🤬","😈","👿","💀","☠️",
                    "👻","👽","🤖","💩","🎃","😸","😺","😻","😼","😽",
                }
            },
            new EmojiCategory
            {
                Name = "Hands",
                Glyph = "👍",
                Emojis = new[]
                {
                    "👋","🤚","✋","🖖","👌","🤏","✌️","🤞","🤟","🤘",
                    "🤙","👈","👉","👆","👇","☝️","👍","👎","✊","👊",
                    "🤛","🤜","👏","🙌","👐","🤲","🤝","🙏","💪","✍️",
                    "🦾","🦿","🦵","🦶","👀","👁️","👅","👄","👂","👃",
                }
            },
            new EmojiCategory
            {
                Name = "Animals",
                Glyph = "🐾",
                Emojis = new[]
                {
                    "🐶","🐱","🐭","🐹","🐰","🦊","🐻","🐼","🐨","🐯",
                    "🦁","🐮","🐷","🐸","🐵","🐔","🐧","🐦","🦆","🦅",
                    "🦉","🦄","🐝","🦋","🐢","🦎","🐍","🐙","🦑","🦐",
                    "🦀","🐠","🐬","🐳","🦈","🐎","🐖","🐏","🐐","🦌",
                    "🦃","🦒","🦓","🦔","🦇","🐺","🐗","🐴","🐂","🐃",
                    "🦘","🦙","🦛","🦏","🦬","🦣","🐊","🦥","🦦","🦨",
                }
            },
            new EmojiCategory
            {
                Name = "Food",
                Glyph = "🍔",
                Emojis = new[]
                {
                    "🍎","🍐","🍊","🍋","🍌","🍉","🍇","🍓","🍒","🍑",
                    "🥭","🍍","🥥","🥝","🍅","🥑","🥦","🥬","🥒","🌶️",
                    "🌽","🥕","🥔","🍞","🥐","🧀","🍳","🥞","🥓","🥩",
                    "🍗","🍖","🌭","🍔","🍟","🍕","🌮","🌯","🥗","🍝",
                    "🍣","🍰","🍦","🍩","🍪","🍫","🍿","🍺","🍷","🍸",
                    "🧋","☕","🍵","🥛","🧃","🥤",
                }
            },
            new EmojiCategory
            {
                Name = "Activities",
                Glyph = "🎮",
                Emojis = new[]
                {
                    "⚽","🏀","🏈","⚾","🎾","🏐","🏉","🥏","🎱","🏓",
                    "🏸","🏒","🏑","🥍","🏏","⛳","🪁","🏹","🎣","🥊",
                    "🎯","🎮","🕹️","🎲","🧩","♟️","🎭","🎨","🎬","🎤",
                    "🎧","🎼","🎹","🥁","🎷","🎺","🎸","🎻","🎰","🎳",
                    "🏆","🏅","🥇","🥈","🥉","🎖️","🏁","🚩",
                }
            },
            new EmojiCategory
            {
                Name = "Travel",
                Glyph = "🚗",
                Emojis = new[]
                {
                    "🚗","🚕","🚙","🚌","🚎","🏎️","🚓","🚑","🚒","🚐",
                    "🚚","🚛","🚜","🛴","🚲","🛵","🏍️","🛺","✈️","🛩️",
                    "💺","🚀","🛸","🚁","🛶","⛵","🚤","⛴️","🚢","🚂",
                    "🚆","🚇","🚊","⛺","🏠","🏢","🏥","🏫","🏪","🌆",
                    "🌃","🌅","🌄","🗻","🗽","🗼","🏝️","🏞️","🏜️","🏟️",
                }
            },
            new EmojiCategory
            {
                Name = "Objects",
                Glyph = "💡",
                Emojis = new[]
                {
                    "⌚","📱","💻","⌨️","🖥️","🖨️","🖱️","💾","💿","📀",
                    "📼","📷","📹","🎥","📞","📺","📻","🔋","🔌","💡",
                    "🔦","🕯️","🧯","💰","💳","💎","⚖️","🔧","🔨","⚒️",
                    "🛠️","⛏️","🔩","⚙️","🔫","💣","⚔️","🗡️","🛡️","🔐",
                    "🔑","🗝️","🚪","🛏️","🛋️","🚽","🚿","🛁","📚","📖",
                    "📝","✏️","🖊️","🖌️","🎁","🎈","🎉","🧸","🪄","🔮",
                }
            },
            new EmojiCategory
            {
                Name = "Symbols",
                Glyph = "❤️",
                Emojis = new[]
                {
                    "❤️","🧡","💛","💚","💙","💜","🖤","🤍","🤎","💔",
                    "❣️","💕","💞","💓","💗","💖","💘","⭐","🌟","✨",
                    "⚡","☄️","💥","🔥","🌈","☀️","🌤️","⛅","☁️","⛈️",
                    "❄️","☃️","⛄","💧","💦","☂️","⌛","⏰","🌍","🌎",
                    "🌏","🌑","🌒","🌓","🌔","🌕","🌖","🌗","🌘","🌙",
                    "☘️","🍀","🌹","🌷","🌻","🌸","🌼","💐","🌺","🌵",
                    "🌴","🌳","⇧","⇩","⇦","⇨","✅","❌","❓","❗",
                }
            },
        };
    }
}
