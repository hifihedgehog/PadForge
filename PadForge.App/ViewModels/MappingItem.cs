using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Represents a single mapping row linking a physical input source
    /// (e.g., "Button 0", "Axis 1") to an XInput output target
    /// (e.g., "ButtonA", "LeftThumbAxisX").
    /// 
    /// Displayed in the mapping grid on the Pad page. Supports input
    /// recording to auto-detect the source.
    /// </summary>
    public partial class MappingItem : FiniteObservableObject, Common.IRecordedInputs
    {
        /// <summary>
        /// Creates a mapping item.
        /// </summary>
        /// <param name="targetLabel">Human-readable label for the XInput target (e.g., "A", "Left Stick X").</param>
        /// <param name="targetSettingName">PadSetting property name (e.g., "ButtonA", "LeftThumbAxisX").</param>
        /// <param name="category">Category for grouping in tabs.</param>
        /// <param name="negSettingName">PadSetting property for negative direction (null for non-axis targets).</param>
        public MappingItem(string targetLabel, string targetSettingName, MappingCategory category,
            string negSettingName = null, bool includeInMapAll = true)
        {
            TargetLabel = targetLabel ?? string.Empty;
            TargetSettingName = targetSettingName ?? string.Empty;
            Category = category;
            Strings.CultureChanged += OnCultureChanged;
            NegSettingName = negSettingName;
            IncludeInMapAll = includeInMapAll;

            // Re-fire computed-property notifications when ExtraSources
            // mutates so the +Add / Remove buttons + hints stay in sync.
            // Also keep per-source AvailableInputs lists in sync as
            // sources are added / removed and as their DeviceGuid
            // changes — this is what enables the cascading
            // device/input picker.
            ExtraSources.CollectionChanged += OnExtraSourcesCollectionChanged;

            // Primary source Kind holder (#111 follow-up). Reuses the per-source
            // MappingSourceItem so the primary can be Ramped / Incremental /
            // InvertOnHold with the same UI and recording as extra sources.
            _primaryKindSource = new MappingSourceItem { ParentMappingItem = this };
            _primaryKindSource.PropertyChanged += OnPrimaryKindSourcePropertyChanged;
        }

        // ─────────────────────────────────────────────
        //  ExtraSources wiring
        //
        //  Each ExtraSource (MappingSourceItem) gets:
        //    - ParentTargetIsDiscrete, ParentTargetIsTrigger and
        //      ParentTargetTakesRapidTrigger pushed from this row so the
        //      per-source deadzone and the Rapid Trigger offer track the
        //      target type.
        //    - SelectedInput synced against the row's cross-device
        //      AvailableInputs list whenever the user adds a source
        //      or this row's AvailableInputs gets rebuilt.
        // ─────────────────────────────────────────────

        private void OnExtraSourcesCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            RaiseMotionRowNote();
            OnPropertyChanged(nameof(IsMultiSource));
            OnPropertyChanged(nameof(HasAnySource));
            OnPropertyChanged(nameof(VariableCount));
            OnPropertyChanged(nameof(ShouldShowEmptyDirectionHint));
            OnPropertyChanged(nameof(ShouldShowCustomExpression));
            OnPropertyChanged(nameof(ShouldShowTrimSettings));
            // Source count changed → custom-expression warning state
            // may have flipped.
            OnPropertyChanged(nameof(IsCombineExpressionWarning));
            RefreshVariableAliases();
            // Adding/removing a secondary can gate InvertOnHold in the primary
            // dropdown on or off (#111 audit C).
            EnforcePrimaryKindGate();
            // The list's cells and the marks on the sources' lines follow.
            OnSourcesChangedForList();

            // Clear() raises Reset with no OldItems, which would skip the
            // per-item unsubscribes below, so the hooked items are kept in
            // a list of their own.
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var hooked in _extraSourcesHooked)
                {
                    hooked.PropertyChanged -= OnExtraSourcePropertyChanged;
                    hooked.ParentMappingItem = null;
                }
                _extraSourcesHooked.Clear();
                foreach (var msi in ExtraSources)
                {
                    if (msi == null) continue;
                    msi.ParentMappingItem = this;
                    msi.PropertyChanged += OnExtraSourcePropertyChanged;
                    _extraSourcesHooked.Add(msi);
                    RefreshExtraSourceInputs(msi);
                }
                return;
            }

            if (e.NewItems != null)
            {
                // First add transitions the row from single→multi-source.
                // Auto-pick a sensible combine mode if the user (or
                // legacy XML) hasn't set one yet, so the dropdown
                // never shows blank for a multi-source row.
                if (ExtraSources.Count > 0)
                    EnsureCombineModeDefault();

                foreach (var added in e.NewItems)
                {
                    if (added is MappingSourceItem msi)
                    {
                        msi.ParentMappingItem = this;
                        msi.PropertyChanged += OnExtraSourcePropertyChanged;
                        _extraSourcesHooked.Add(msi);
                        RefreshExtraSourceInputs(msi);
                    }
                }
            }
            if (e.OldItems != null)
            {
                foreach (var removed in e.OldItems)
                {
                    if (removed is MappingSourceItem msi)
                    {
                        msi.PropertyChanged -= OnExtraSourcePropertyChanged;
                        msi.ParentMappingItem = null;
                        _extraSourcesHooked.Remove(msi);
                    }
                }
            }
        }

        // Subscribed extras tracked explicitly because Reset carries no
        // OldItems (see OnExtraSourcesCollectionChanged).
        private readonly System.Collections.Generic.List<MappingSourceItem> _extraSourcesHooked
            = new System.Collections.Generic.List<MappingSourceItem>();

        private void OnExtraSourcePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(MappingSourceItem.DeviceGuid), StringComparison.Ordinal)
                && sender is MappingSourceItem msi)
            {
                RefreshExtraSourceInputs(msi);
            }
            // A secondary toggling to/from InvertOnHold changes whether it
            // contributes, which gates InvertOnHold in the primary dropdown (#111 audit C).
            if (string.Equals(e.PropertyName, nameof(MappingSourceItem.Kind), StringComparison.Ordinal))
            {
                EnforcePrimaryKindGate();
            }
            // Any change that affects the source's friendly label
            // ripples to the variable-alias display for that position.
            if (e.PropertyName == nameof(MappingSourceItem.Descriptor)
                || e.PropertyName == nameof(MappingSourceItem.DeviceLabel)
                || e.PropertyName == nameof(MappingSourceItem.SelectedInput)
                || e.PropertyName == nameof(MappingSourceItem.Kind)
                || e.PropertyName == nameof(MappingSourceItem.Invert)
                || e.PropertyName == nameof(MappingSourceItem.DeviceGuid))
            {
                RefreshVariableAliases();
            }
            // Binding or clearing any of a secondary's feeds (descriptor,
            // Up/Down keys, modifier key) or flipping its kind can change
            // whether anything feeds the row at all.
            if (e.PropertyName == nameof(MappingSourceItem.Descriptor)
                || e.PropertyName == nameof(MappingSourceItem.ParamUp)
                || e.PropertyName == nameof(MappingSourceItem.ParamDown)
                || e.PropertyName == nameof(MappingSourceItem.ParamModifier)
                || e.PropertyName == nameof(MappingSourceItem.Kind))
            {
                OnPropertyChanged(nameof(HasAnySource));
            }
            if (e.PropertyName == nameof(MappingSourceItem.Descriptor)
                || e.PropertyName == nameof(MappingSourceItem.Kind))
                RaiseMotionRowNote();
            if (ChangesTheList(e.PropertyName)) OnSourcesChangedForList();
        }

        /// <summary>Whether a change of a source changes what the list
        /// draws for it: its input, its device, its mode, its direction or
        /// one of its keys.</summary>
        private static bool ChangesTheList(string property) => property is
            nameof(MappingSourceItem.Descriptor) or nameof(MappingSourceItem.DeviceGuid)
            or nameof(MappingSourceItem.DeviceLabel) or nameof(MappingSourceItem.SelectedInput)
            or nameof(MappingSourceItem.Kind) or nameof(MappingSourceItem.Invert)
            or nameof(MappingSourceItem.ParamUp) or nameof(MappingSourceItem.ParamDown)
            or nameof(MappingSourceItem.ParamModifier) or nameof(MappingSourceItem.ParamUpDeviceGuid)
            or nameof(MappingSourceItem.ParamDownDeviceGuid) or nameof(MappingSourceItem.ParamModifierDeviceGuid);

        /// <summary>Re-syncs a single extra source's
        /// <see cref="MappingSourceItem.SelectedInput"/> to match its
        /// stored DeviceGuid+Descriptor pair against this row's
        /// cross-device <see cref="AvailableInputs"/> list. Also pushes
        /// the parent's discrete-target flag down to the source so the
        /// per-source deadzone visibility tracks the row's target.</summary>
        public void RefreshExtraSourceInputs(MappingSourceItem msi)
        {
            if (msi == null) return;
            msi.ParentMappingItem = this;
            msi.ParentTargetIsDiscrete = IsTargetDiscrete && !IsTouchpadAxisTarget;
            msi.ParentTargetIsTrigger = IsGamepadTriggerTarget;
            msi.ParentTargetTakesRapidTrigger = IsRapidTriggerTarget;
            // An extra source learns its row's target here, so a Rapid
            // Trigger kind the row cannot use drops now. The primary's kind
            // holder answers to EnforcePrimaryKindGate instead, which also
            // knows the row's own input.
            if (!ReferenceEquals(msi, _primaryKindSource)) msi.EnforceRapidTriggerGate();
            msi.SyncSelectedInputFromState(AvailableInputs);
            // ParamUp/Down/Modifier picker bridges resolve their
            // InputChoice against this row's AvailableInputs, so the
            // picker getters re-fire whenever the input list is rebuilt.
            msi.RefreshParamPickerChoices();
            // With the list in, a key saved before keys carried a controller
            // takes the one its picker shows. Not while a load fills the row
            // (BeginLoadRow): the slot's list is rebuilt after the rows load,
            // and the one in hand can still be the previous controllers'.
            // The rebuild's RefreshAllExtraSourceInputs decides then.
            if (!_suppressPrimaryKindGate) msi.AdoptLegacyKeyDevices();
        }

        /// <summary>True when the row's target is a discrete
        /// (button-class) output. Mirrors the second half of
        /// <see cref="IsDeadZoneApplicable"/>: an axis-source row
        /// targeting a button gets a per-mapping deadzone slider; an
        /// axis-source row targeting a stick axis does not. Pushed to
        /// each ExtraSource so the per-source deadzone visibility on
        /// extras matches. A touchpad X/Y row counts here for its live
        /// value, and reads the deadzone in Toggle alone, so its extras
        /// are told no.</summary>
        public bool IsTargetDiscrete => IsDiscreteTarget(TargetSettingName);

        /// <summary><see cref="IsTargetDiscrete"/> by the target's
        /// name.</summary>
        internal static bool IsDiscreteTarget(string target)
        {
            var t = target ?? "";
            if (t.Contains("ThumbAxis", StringComparison.Ordinal)
                || t.StartsWith("RawAxis", StringComparison.Ordinal)
                || t.StartsWith("KbmMouse", StringComparison.Ordinal)
                || t.StartsWith("KbmScroll", StringComparison.Ordinal)
                || t.StartsWith("MidiCC", StringComparison.Ordinal)
                || IsVrAxisTarget(t)
                || Engine.Data.MappingSetMigrator.IsMotionAxisTarget(t))
                return false;
            if (t == "LeftTrigger" || t == "RightTrigger") return false;
            // Button pressure (discussion #476) reads like a trigger.
            if (Engine.Data.MappingSetMigrator.IsPressureTarget(t)) return false;
            return true;
        }

        /// <summary>What the row makes of its sources, which decides the
        /// switches they offer.</summary>
        internal RowRead Reads =>
            IsTriggerTarget || TargetSettingName is VrLayout.LTrigger or VrLayout.LGrip or VrLayout.RTrigger or VrLayout.RGrip ? RowRead.Pull
            : IsTargetDiscrete && !IsTouchpadAxisTarget ? RowRead.Press
            : RowRead.Axis;

        /// <summary>Whether the row reads the setting of its first source that
        /// <paramref name="setting"/> asks about (SourceSwitches).</summary>
        private bool RowReads(Func<MappingSource, RowRead, string, bool> setting)
            => setting(new MappingSource
            {
                Descriptor = LineInput,
                HalfAxis = _isHalfAxis,
                ParamAxisRelative = _paramAxisRelative,
                Kind = PrimaryKindSource?.Kind,
            }, Reads, TargetSettingName);

        /// <summary>What the first source's input, its mode and Half decide of
        /// its switches.</summary>
        private void RaiseSwitchFacts()
        {
            OnPropertyChanged(nameof(IsHalfAxisApplicable));
            OnPropertyChanged(nameof(IsBidirectionalApplicable));
            OnPropertyChanged(nameof(IsInvertApplicable));
            OnPropertyChanged(nameof(IsInvertOutputApplicable));
            OnPropertyChanged(nameof(IsParamAccelApplicable));
            OnPropertyChanged(nameof(IsShapingShown));
            OnPropertyChanged(nameof(IsDeadZoneShapingShown));
        }

        /// <summary>True on the virtual controller's two trigger rows. Rapid
        /// Trigger (#482) acts there as well as on button-class rows: a
        /// controller game fires on the trigger, so the row sends a full pull
        /// while pressed and rest while released. Narrower than
        /// <see cref="IsTriggerTarget"/>, which also admits Extended trigger
        /// axes and the button pressure rows.</summary>
        public bool IsGamepadTriggerTarget =>
            TargetSettingName == "LeftTrigger" || TargetSettingName == "RightTrigger";

        /// <summary>True when the row's output is a press Rapid Trigger can
        /// drive: a button-class target or a virtual trigger. The touchpad
        /// X/Y rows count as discrete for their live value, but they read
        /// every source as a position, so Rapid Trigger would do nothing
        /// there.</summary>
        public bool IsRapidTriggerTarget =>
            (IsTargetDiscrete && !IsTouchpadAxisTarget) || IsGamepadTriggerTarget;

        /// <summary>True when the primary's mode list offers Rapid Trigger: the
        /// row's output is a press and its input has press depth, or none is
        /// picked yet, so the mode can be chosen before the input is
        /// recorded.</summary>
        public bool IsRapidTriggerOffered =>
            IsRapidTriggerTarget
            && (string.IsNullOrEmpty(_sourceDescriptor)
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsRapidTriggerSource(StripLegacyPrefix(_sourceDescriptor)));

        /// <summary>Bulk-refresh every extra source's selected-input
        /// state. Called by InputService after the slot's
        /// AvailableInputs list is rebuilt.</summary>
        public void RefreshAllExtraSourceInputs()
        {
            RefreshExtraSourceInputs(PrimaryKindSource);
            foreach (var msi in ExtraSources)
                RefreshExtraSourceInputs(msi);
        }

        // ─────────────────────────────────────────────
        //  Primary source Kind (#111 follow-up)
        //
        //  The primary mapping can use Incremental / Ramped / InvertOnHold,
        //  not only Direct. The Kind and its kind-specific params live on a
        //  reused MappingSourceItem so the dropdown, cards, cross-device key
        //  pickers, and recording all come for free. For Direct the primary
        //  descriptor still lives in SourceDescriptor; for the stateful kinds
        //  the descriptor is unused and PrimaryKindSource drives the row.
        // ─────────────────────────────────────────────

        private MappingSourceItem _primaryKindSource;
        public MappingSourceItem PrimaryKindSource
        {
            get => _primaryKindSource;
            private set => SetProperty(ref _primaryKindSource, value);
        }

        /// <summary>True when the primary is plain Direct (the default). A
        /// Toggle primary reads the same descriptor but is not Direct.</summary>
        public bool IsPrimaryDirect =>
            string.Equals(PrimaryKindSource?.Kind ?? "Direct", "Direct", StringComparison.Ordinal);

        /// <summary>True when the primary's input lives in the row's own
        /// <see cref="SourceDescriptor"/>, so the Source picker and the Record
        /// button drive it: Direct, and Toggle (#461), which latches that same
        /// input. False for the kinds authored on <see cref="PrimaryKindSource"/>'s
        /// own keys (Incremental, Ramp, Invert On Hold). Gates the Source-column
        /// picker (shown) vs the kind cards (hidden) in the row-detail strip.</summary>
        public bool IsPrimaryDescriptor =>
            PadForge.Engine.Common.Mapping.SourceEvaluator.IsDescriptorKind(PrimaryKindSource?.Kind);

        /// <summary>Friendly name of the primary's current Kind (e.g. "Ramp"), for
        /// any compact display when the primary is non-Direct.</summary>
        public string PrimaryKindLabel
        {
            get
            {
                var k = PrimaryKindSource?.Kind ?? "Direct";
                foreach (var opt in MappingSourceItem.KindOptions)
                    if (string.Equals(opt.Value, k, StringComparison.Ordinal))
                        return opt.Name;
                return k;
            }
        }

        /// <summary>True when the row has at least one secondary source that
        /// contributes a value to the combine (any kind other than InvertOnHold,
        /// which is a pure row modifier). InvertOnHold as the primary only does
        /// something when such a secondary exists for it to flip.</summary>
        private bool HasContributingExtraSource
        {
            get
            {
                foreach (var s in ExtraSources)
                    if (s != null && !string.Equals(s.Kind ?? "Direct", "InvertOnHold", StringComparison.Ordinal))
                        return true;
                return false;
            }
        }

        /// <summary>Kind choices offered in the PRIMARY mode dropdown. Same as
        /// <see cref="MappingSourceItem.KindOptions"/>, but InvertOnHold is hidden
        /// unless the row has a contributing secondary source (#111 audit C). As a
        /// solo primary, InvertOnHold flips nothing, so offering it would invite a
        /// mapping that silently does nothing. The extra-source dropdown still binds
        /// the full list, since that is where InvertOnHold belongs. Rapid Trigger
        /// (#482) is hidden the same way where it cannot act
        /// (<see cref="IsRapidTriggerOffered"/>). While a load fills the row
        /// every mode is offered: the row's input and its other sources land
        /// after or before its mode in any order, and a picker given a mode
        /// its list lacks drops it and stays blank once the list holds it.
        /// The gate judges the finished row (<see cref="EndLoadRow"/>).
        /// The mode the first source holds is always in the list: a list
        /// raised while the gate reads false and before
        /// <see cref="EnforcePrimaryKindGate"/> has moved the mode on left the
        /// picker without it, and the page's picker then wrote Direct into a
        /// row that held Rapid Trigger. The gate, not the list, moves a mode
        /// that cannot act.</summary>
        public System.Collections.Generic.IReadOnlyList<MappingSourceItem.KindChoice> PrimaryKindOptions
        {
            get
            {
                var all = MappingSourceItem.KindOptions;
                if (_suppressPrimaryKindGate) return all;
                string held = PrimaryKindSource?.Kind;
                bool keepInvertOnHold = HasContributingExtraSource || held == "InvertOnHold";
                bool keepRapidTrigger = IsRapidTriggerOffered || held == "RapidTrigger";
                if (keepInvertOnHold && keepRapidTrigger) return all;
                var filtered = new System.Collections.Generic.List<MappingSourceItem.KindChoice>(all.Count);
                foreach (var k in all)
                {
                    if (!keepInvertOnHold && string.Equals(k.Value, "InvertOnHold", StringComparison.Ordinal)) continue;
                    if (!keepRapidTrigger && string.Equals(k.Value, "RapidTrigger", StringComparison.Ordinal)) continue;
                    filtered.Add(k);
                }
                return filtered;
            }
        }

        /// <summary>Set while a reload is repopulating this row. The gate
        /// below reads ExtraSources, and a reload empties that collection
        /// before refilling it, so every firing point saw "no contributing
        /// secondary" mid-load and reverted a perfectly valid stored
        /// InvertOnHold primary to Direct. The loader brackets the row and
        /// runs the gate once at the end, against the finished state, and the
        /// first source's mode list stays whole until then. A key
        /// saved before keys carried a controller takes none inside the
        /// bracket either (<see cref="RefreshExtraSourceInputs"/>).</summary>
        private bool _suppressPrimaryKindGate;

        internal void BeginLoadRow()
        {
            _suppressPrimaryKindGate = true;
            // The first source's picker takes the full list before the
            // stored mode lands (PrimaryKindOptions).
            OnPropertyChanged(nameof(PrimaryKindOptions));
            PrimaryKindSource?.RaiseModeChoices();
        }

        internal void EndLoadRow()
        {
            _suppressPrimaryKindGate = false;
            EnforcePrimaryKindGate();
            // A stored row whose primary kind opens the Combine picker can
            // carry no mode of its own. Give it the default, as the first
            // extra source's add does.
            if (IsMultiSource) EnsureCombineModeDefault();
            // The load made the added lines anew. The other half of the pair
            // that is being recorded (RememberOpposite) is the first of them
            // that reads as the noted one.
            if (_opposite != null && !ExtraSources.Contains(_opposite))
                _opposite = ExtraSources.FirstOrDefault(s => _opposite.ReadsAs(s) && s.Invert == _opposite.Invert);
        }

        /// <summary>Keeps the primary off an option the gate no longer offers. When
        /// the last contributing secondary goes away while the primary is InvertOnHold,
        /// the primary would be inert, so revert it to Direct. Re-fires the options so
        /// the dropdown updates.</summary>
        private void EnforcePrimaryKindGate()
        {
            if (_suppressPrimaryKindGate) return;
            if (!HasContributingExtraSource
                && string.Equals(PrimaryKindSource?.Kind ?? "Direct", "InvertOnHold", StringComparison.Ordinal))
            {
                PrimaryKindSource.Kind = "Direct";
            }
            // Rapid Trigger on a row or an input it cannot act on (#482): a
            // picked input with no press depth, or a stored row whose target
            // is not a press. The engine reads it as Direct there.
            if (PrimaryKindSource?.IsRapidTriggerKind == true && !IsRapidTriggerOffered)
                PrimaryKindSource.Kind = "Direct";
            OnPropertyChanged(nameof(PrimaryKindOptions));
            // The first source's Mode picker reads the list through its
            // mode holder.
            PrimaryKindSource?.RaiseModeChoices();
        }

        private void OnPrimaryKindSourcePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MappingSourceItem.Kind))
            {
                OnPropertyChanged(nameof(IsPrimaryDirect));
                OnPropertyChanged(nameof(IsPrimaryDescriptor));
                RaiseSwitchFacts();
                // A trigger row shows its deadzone only in Rapid Trigger (#482),
                // and a touchpad X/Y row only in Toggle.
                OnPropertyChanged(nameof(IsDeadZoneApplicable));
                OnPropertyChanged(nameof(IsMultiSource));
                OnPropertyChanged(nameof(PrimaryKindLabel));
                OnPropertyChanged(nameof(HasAnySource));
                RefreshVariableAliases();
                // A primary set (or loaded) as InvertOnHold with no contributing
                // secondary is inert; revert it to Direct (#111 audit C).
                EnforcePrimaryKindGate();
                // Incremental or Ramp on a lone source opens the Combine
                // picker. Give it the default then, as a second source does,
                // so the picker never reads blank. A load sets it once the
                // whole row is in (EndLoadRow).
                if (!_suppressPrimaryKindGate && IsMultiSource) EnsureCombineModeDefault();
            }
            if (string.Equals(e.PropertyName, nameof(MappingSourceItem.DeviceGuid), StringComparison.Ordinal)
                && sender is MappingSourceItem msi)
            {
                RefreshExtraSourceInputs(msi);
            }
            if (e.PropertyName == nameof(MappingSourceItem.DeviceGuid)
                || e.PropertyName == nameof(MappingSourceItem.Invert))
                RefreshVariableAliases();
            // A stateful primary's feeds are the Up/Down/Modifier keys on
            // the kind holder; binding or clearing one flips HasAnySource
            // where SourceDescriptor cannot.
            if (e.PropertyName == nameof(MappingSourceItem.Descriptor)
                || e.PropertyName == nameof(MappingSourceItem.ParamUp)
                || e.PropertyName == nameof(MappingSourceItem.ParamDown)
                || e.PropertyName == nameof(MappingSourceItem.ParamModifier))
            {
                OnPropertyChanged(nameof(HasAnySource));
            }
            if (ChangesTheList(e.PropertyName)) OnSourcesChangedForList();
        }

        /// <summary>Hydrates the reused <see cref="PrimaryKindSource"/> from a stored
        /// <see cref="Engine.Data.MappingSource"/> on load. Copies into the existing
        /// object so its PropertyChanged wiring (recording, dirty, picker refresh)
        /// survives. A null or Direct source resets it to a plain Direct holder so the
        /// row falls back to its <see cref="SourceDescriptor"/> primary. A Toggle or
        /// Rapid Trigger source resets it the same way and keeps the kind, since
        /// both read that descriptor too, and the holder keeps the Rapid Trigger
        /// distance. A null source (an unmapped row, Clear All) resets the
        /// distance with the rest.</summary>
        public void LoadPrimaryKind(Engine.Data.MappingSource src)
        {
            var p = PrimaryKindSource;
            if (p == null) return;
            p.ParamRapidTriggerDistance = Engine.Data.MappingSource.EffectiveRapidTriggerDistance(
                src?.ParamRapidTriggerDistance ?? Engine.Data.MappingSource.DefaultRapidTriggerDistance);
            if (src == null || PadForge.Engine.Common.Mapping.SourceEvaluator.IsDescriptorKind(src.Kind))
            {
                p.Invert = false;
                p.ParamUp = "";
                p.ParamDown = "";
                p.ParamModifier = "";
                p.ParamUpDeviceGuid = null;
                p.ParamDownDeviceGuid = null;
                p.ParamModifierDeviceGuid = null;
                p.Kind = src?.Kind is "Toggle" or "RapidTrigger" ? src.Kind : "Direct";
                // The holder names no controller either. The one a key
                // source loaded before had left here was saved as the
                // primary's own once its kind read keys again, and a source
                // on a controller the slot does not have is dropped by the
                // next device merge.
                p.DeviceGuid = "";
                p.DeviceLabel = "";
                return;
            }
            // The device lands before the keys, so no key takes a controller
            // until the whole source is in (MappingSourceItem.LoadingKeys).
            p.LoadingKeys = true;
            try
            {
                p.DeviceGuid = src.DeviceGuid ?? "";
                p.Invert = src.Invert;
                p.ParamUp = src.ParamUp ?? "";
                p.ParamDown = src.ParamDown ?? "";
                p.ParamUpDeviceGuid = src.ParamUpDeviceGuid;
                p.ParamDownDeviceGuid = src.ParamDownDeviceGuid;
                p.ParamRate = src.ParamRate;
                p.ParamSticky = src.ParamSticky;
                p.ParamMin = src.ParamMin;
                p.ParamMax = src.ParamMax;
                p.ParamModifier = src.ParamModifier ?? "";
                p.ParamModifierDeviceGuid = src.ParamModifierDeviceGuid;
                p.ParamAttackTime = src.ParamAttackTime;
                p.ParamReleaseTime = src.ParamReleaseTime;
                p.ParamAutocenter = src.ParamAutocenter;
                p.ParamReverseMultiplier = src.ParamReverseMultiplier >= 1 ? src.ParamReverseMultiplier : 4.0;
                p.Kind = src.Kind; // set Kind last so card visibility settles after params load
            }
            finally { p.LoadingKeys = false; }
            RefreshExtraSourceInputs(p);
        }

        /// <summary>
        /// Whether this row participates in the "Map All" walk-through.
        /// Optional rows (Xbox Series Share, etc.) are visible and
        /// individually mappable but skipped during the bulk sequence.
        /// </summary>
        public bool IncludeInMapAll { get; }

        // ─────────────────────────────────────────────
        //  Target (XInput output)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Human-readable label for the XInput output this row maps to.
        /// Example: "A", "Left Stick X", "Right Trigger".
        /// </summary>
        public string TargetLabel { get; }

        /// <summary>
        /// The PadSetting property name this mapping corresponds to.
        /// Used to read/write the mapping descriptor string from PadSetting.
        /// Example: "ButtonA", "LeftThumbAxisX", "RightTrigger".
        /// </summary>
        public string TargetSettingName { get; }

        /// <summary>
        /// Category for grouping mapping rows in tabs.
        /// </summary>
        public MappingCategory Category { get; }

        /// <summary>
        /// PadSetting property name for the negative direction (e.g., "LeftThumbAxisXNeg").
        /// Null for non-axis targets that don't support bidirectional button mapping.
        /// </summary>
        public string NegSettingName { get; }

        /// <summary>Whether the row has two directions: a stick's axis, the
        /// mouse and scroll rows, a MIDI CC, and Motion Pitch, Yaw and
        /// Roll.</summary>
        public bool HasNegDirection => NegSettingName != null;

        /// <summary>Which of several like controls the row belongs to, on a
        /// slot that has more than one to a category: a custom Extended
        /// slot's sticks past the second share the right stick's category,
        /// and its POVs the D-pad's. Null where a category is one control,
        /// which is every other row. The rows under the picture, and the
        /// ring on it, are the picked control's own (#574).</summary>
        public string Control { get; init; }

        /// <summary>The control a row is, in a gamepad's names
        /// ("LeftThumbButton", "ButtonGuide"), where its target does not
        /// say: a lettered preset's raw button rows are laid out by the
        /// control each one is. Null for every other row, whose target
        /// names it. The bar under the picture reads it for a control's
        /// kind, and to put a stick's click with its stick (#574).</summary>
        public string Role { get; init; }

        /// <summary>The picture's name for the row's control, where that is
        /// not the row's own: a MIDI note's pitch ("C4" for Note 60), which
        /// is what its key on the picture says. Null for every other
        /// row.</summary>
        public string PictureName { get; init; }

        /// <summary>The name the bar under the picture has for the row: the
        /// picture's where it has one, else the row's own.</summary>
        public string BarLabel => PictureName ?? TargetLabel;

        // ─────────────────────────────────────────────
        //  Source (physical input)
        // ─────────────────────────────────────────────

        private string _sourceDescriptor = string.Empty;
        private bool _primarySourceExists;
        private bool _suppressBipolarPair;

        /// <summary>Keeps the copied Custom argument positions during edits.</summary>
        internal bool SuppressBipolarPair
        {
            get => _suppressBipolarPair;
            set
            {
                if (SetProperty(ref _suppressBipolarPair, value)) RefreshVariableAliases();
            }
        }

        /// <summary>Retains a loaded primary position when its input is blank.</summary>
        internal bool PrimarySourceExists
        {
            get => _primarySourceExists;
            set
            {
                if (SetProperty(ref _primarySourceExists, value)) RefreshVariableAliases();
            }
        }

        /// <summary>
        /// The mapping descriptor string identifying the physical input source.
        /// Format: "{MapType} {Index}" or "IH{MapType} {Index}" or "POV {Index} {Direction}"
        /// Examples: "Button 0", "Axis 1", "IHAxis 2", "POV 0 Up", "Slider 0"
        /// Empty string means unmapped.
        /// </summary>
        public string SourceDescriptor
        {
            get => _sourceDescriptor;
            set
            {
                if (!_suppressPrimaryKindGate)
                    PrimarySourceExists = !string.IsNullOrEmpty(value)
                        || (IsCustomCombine && PrimarySourceExists);
                if (SetProperty(ref _sourceDescriptor, value ?? string.Empty))
                {
                    _resolvedSourceText = null; // Clear until re-resolved
                    OnPropertyChanged(nameof(SourceDisplayText));
                    OnPropertyChanged(nameof(IsMapped));
                    OnPropertyChanged(nameof(HasAnySource));
                    OnPropertyChanged(nameof(IsDeadZoneApplicable));
                    RaiseSwitchFacts();
                    OnPropertyChanged(nameof(IsGyroSource));
                    OnPropertyChanged(nameof(IsGyroLeanSource));
                    OnPropertyChanged(nameof(IsMouseCursorSource));
                    OnPropertyChanged(nameof(IsIrPointerSource));
                    OnPropertyChanged(nameof(IsMouseMotionSource));
                    OnPropertyChanged(nameof(IsRapidTriggerOffered));
                    // A newly picked input with no press depth drops Rapid
                    // Trigger (#482). A load runs the gate once the whole row
                    // is in (EndLoadRow).
                    EnforcePrimaryKindGate();
                    OnPropertyChanged(nameof(ShouldShowEmptyDirectionHint));
                    RaiseMotionRowNote();
                    // Toggling the primary source flips the row's
                    // effective source count, which can change whether
                    // a custom formula's `a` reference is in range.
                    OnPropertyChanged(nameof(IsCombineExpressionWarning));
                    RefreshVariableAliases();
                    // Re-resolve the picker selection against the descriptor
                    // that just arrived. PopulateAvailableInputs syncs once,
                    // right after it fills AvailableInputs, which is correct
                    // only when the descriptors are already loaded. On a
                    // profile switch the picker was filled first and the sync
                    // saw an empty descriptor, took its early return, and left
                    // SelectedInput null: an imported row rendered with a
                    // blank picker even though its "(Any device)" entry was
                    // sitting in the list. Re-syncing here makes the order
                    // stop mattering. The sync is a scan of AvailableInputs
                    // and runs under _suppressSelectionSync, so it cannot
                    // recurse back into this setter.
                    if (!_suppressSelectionSync && AvailableInputs != null && AvailableInputs.Count > 0)
                        SyncSelectedInputFromDescriptor();
                }
            }
        }

        private string _resolvedSourceText;

        /// <summary>
        /// Cached base object name without any prefix (e.g., "X Axis", "Button A").
        /// Used by RebuildDescriptor to reconstruct resolved text after prefix changes.
        /// </summary>
        private string _resolvedBaseName;

        // ─────────────────────────────────────────────
        //  Negative direction source (for bidirectional stick axes)
        // ─────────────────────────────────────────────

        private string _negSourceDescriptor = string.Empty;

        /// <summary>
        /// Negative-direction descriptor for stick axes (e.g., the "left" button for an X axis).
        /// Only used when HasNegDirection is true.
        /// </summary>
        public string NegSourceDescriptor
        {
            get => _negSourceDescriptor;
            set
            {
                if (SetProperty(ref _negSourceDescriptor, value ?? string.Empty))
                {
                    _resolvedNegText = null;
                    OnPropertyChanged(nameof(SourceDisplayText));
                    OnPropertyChanged(nameof(IsMapped));
                    OnPropertyChanged(nameof(HasAnySource));
                    OnPropertyChanged(nameof(ShouldShowEmptyDirectionHint));
                }
            }
        }

        private string _resolvedNegText;

        /// <summary>
        /// Sets the human-readable resolved text for the negative direction.
        /// </summary>
        public void SetResolvedNegText(string text)
        {
            _resolvedNegText = text;
            OnPropertyChanged(nameof(SourceDisplayText));
        }

        /// <summary>
        /// Human-readable display text for the source.
        /// For bidirectional axes with both pos and neg set, shows "neg / pos" format.
        /// </summary>
        public string SourceDisplayText
        {
            get
            {
                bool hasPos = !string.IsNullOrEmpty(_sourceDescriptor);
                bool hasNeg = !string.IsNullOrEmpty(_negSourceDescriptor);

                if (!hasPos && !hasNeg) return Strings.Instance.Mapping_NotMapped;

                string posText = hasPos ? (_resolvedSourceText ?? _sourceDescriptor) : "";

                if (!HasNegDirection || (!hasNeg && hasPos))
                    return posText;

                string negText = hasNeg ? (_resolvedNegText ?? _negSourceDescriptor) : "";

                if (hasPos && hasNeg)
                    return $"{negText} / {posText}";
                if (hasNeg)
                    return $"{negText} / ...";
                return $"... / {posText}";
            }
        }

        /// <summary>
        /// Sets the human-readable resolved text for display (e.g., "A" instead of "Button 65").
        /// Called by InputService when loading mappings from a known device.
        /// </summary>
        public void SetResolvedSourceText(string text)
        {
            _resolvedSourceText = text;
            // Cache the base name (without prefix) for RebuildDescriptor.
            if (text != null)
            {
                string invHalfPrefix = Strings.Instance.Mapping_InvHalf + " ";
                string invPrefix = Strings.Instance.Mapping_Inv + " ";
                string halfPrefix = Strings.Instance.Mapping_Half + " ";
                if (text.StartsWith(invHalfPrefix, StringComparison.Ordinal))
                    _resolvedBaseName = text.Substring(invHalfPrefix.Length);
                else if (text.StartsWith(invPrefix, StringComparison.Ordinal))
                    _resolvedBaseName = text.Substring(invPrefix.Length);
                else if (text.StartsWith(halfPrefix, StringComparison.Ordinal))
                    _resolvedBaseName = text.Substring(halfPrefix.Length);
                else
                    _resolvedBaseName = text;
            }
            OnPropertyChanged(nameof(SourceDisplayText));
        }

        /// <summary>
        /// Whether this mapping row has a source assigned.
        /// </summary>
        public bool IsMapped => !string.IsNullOrEmpty(_sourceDescriptor) || !string.IsNullOrEmpty(_negSourceDescriptor);

        /// <summary>
        /// Whether anything feeds this row: a Direct primary descriptor, a
        /// bound stateful primary (Ramp / Incremental / InvertOnHold, whose
        /// feeds are the Up/Down/Modifier keys on
        /// <see cref="PrimaryKindSource"/>, not a descriptor), or any extra
        /// source with a bound feed. The preview annotation layer keys chip
        /// presence on this rather than <see cref="IsMapped"/>, so
        /// stateful-primary rows stay visible.
        /// </summary>
        public bool HasAnySource
        {
            get
            {
                // The row's descriptor feeds the primary only for a descriptor
                // kind. Incremental, Ramp and Invert On Hold keep it from an
                // earlier kind and read their own keys.
                if (IsPrimaryDescriptor
                        ? IsMapped
                        : PrimaryKindSource != null && PrimaryKindSource.HasAnyBoundFeed)
                    return true;
                foreach (var s in ExtraSources)
                    if (s != null && s.HasAnyBoundFeed)
                        return true;
                return false;
            }
        }

        private void OnCultureChanged()
        {
            OnPropertyChanged(nameof(SourceDisplayText));
            OnPropertyChanged(nameof(RecordButtonText));
            OnPropertyChanged(nameof(CombineModeDisplayName));
            // The Kind pickers' option labels are localized. The list getter
            // is culture-aware (LCID-keyed cache), but nothing re-read it on
            // a live language switch, so the dropdowns kept the old language
            // (owner report 2026-07-16, found alongside the Menus tab twin).
            OnPropertyChanged(nameof(PrimaryKindOptions));
            // The mouse pickers' entries copy their words when the list is
            // built, and the counts' unit is read once, so both are built
            // again in the new language.
            OnPropertyChanged(nameof(ParamTravelCenteringChoices));
            OnPropertyChanged(nameof(ParamTravelSteerChoices));
            OnPropertyChanged(nameof(TravelCountsUnit));
            PrimaryKindSource?.RaiseModeChoices();
            foreach (var src in ExtraSources)
                src.RefreshCulture();
            // The words in the list's cells are the language's too.
            MarkListDirty();
        }

        // ─────────────────────────────────────────────
        //  Available input choices (dropdown)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Flat cross-device input choices for the source dropdown.
        /// Populated by InputService once per VC slot (not per Device
        /// dropdown change), spanning every device assigned to the slot.
        /// Each entry carries its own <see cref="InputChoice.DeviceGuid"/>
        /// + <see cref="InputChoice.DeviceLabel"/> so the picker can
        /// group by device via WPF's <c>GroupStyle</c>.
        /// </summary>
        private ObservableCollection<InputChoice> _availableInputs = new();
        public ObservableCollection<InputChoice> AvailableInputs => _availableInputs;

        /// <summary>Points this row at the slot's ONE shared choice list
        /// (#322). Every row used to hold a private copy of the whole
        /// cross-device list, which made a keyboard-and-mouse tab switch
        /// perform tens of thousands of collection inserts and build one
        /// grouped view per row; the shared reference builds the list and
        /// its grouped default view once per slot. Idempotent.</summary>
        internal void UseSharedAvailableInputs(ObservableCollection<InputChoice> shared)
        {
            if (shared == null || ReferenceEquals(_availableInputs, shared)) return;
            _availableInputs = shared;
            _availableInputsView = null;
            OnPropertyChanged(nameof(AvailableInputs));
            OnPropertyChanged(nameof(AvailableInputsView));
        }

        /// <summary>Suppression bracket for the SHARED list rebuild
        /// (#322). The recorded lesson on ReplaceAvailableInputsForTest
        /// applies unchanged: while the list mutates, a live ComboBox
        /// can write its own SelectedItem back through the TwoWay
        /// binding and rebind the row to a concrete device, so every
        /// row suppresses selection sync across the one mutation and
        /// re-resolves from its own stored descriptor afterward.</summary>
        internal void BeginSharedListRebuild() => _suppressSelectionSync = true;

        private ObservableCollection<InputChoice> _paramInputs;
        /// <summary>The slot's full list, for the modifier picker and for
        /// the lookups of the modifier and the Up and Down keys. The Up and
        /// Down pickers offer <see cref="KeyInputs"/>, a part of it. It differs from
        /// <see cref="AvailableInputs"/> only on the Motion rows (#475),
        /// whose source pickers offer the bundled motion sources alone while
        /// an InvertOnHold modifier still needs a button.</summary>
        public ObservableCollection<InputChoice> ParamInputs => _paramInputs ?? _availableInputs;

        private ICollectionView _paramInputsView;
        /// <summary>The grouped view of <see cref="ParamInputs"/>.</summary>
        public ICollectionView ParamInputsView
        {
            get
            {
                if (_paramInputs == null) return AvailableInputsView;
                if (_paramInputsView == null)
                {
                    _paramInputsView = CollectionViewSource.GetDefaultView(_paramInputs);
                    if (_paramInputsView != null
                        && _paramInputsView.GroupDescriptions != null
                        && _paramInputsView.GroupDescriptions.Count == 0)
                    {
                        _paramInputsView.GroupDescriptions.Add(
                            new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
                    }
                }
                return _paramInputsView;
            }
        }

        /// <summary>Points the modifier picker and the parameter lookups at
        /// the slot's full list. Call after <see cref="UseSharedAvailableInputs"/>: the
        /// same list as the row's own collapses back to it.</summary>
        internal void UseSharedParamInputs(ObservableCollection<InputChoice> full)
        {
            if (ReferenceEquals(full, _availableInputs)) full = null;
            if (ReferenceEquals(_paramInputs, full)) return;
            _paramInputs = full;
            _paramInputsView = null;
            OnPropertyChanged(nameof(ParamInputs));
            OnPropertyChanged(nameof(ParamInputsView));
        }

        private ObservableCollection<InputChoice> _keyInputs = new();
        /// <summary>What the Up and Down pickers of an Incremental or Ramp
        /// source offer: the slot's inputs that read as a key
        /// (<c>PadViewModel.SlotKeyInputs</c>). A key saved from the full
        /// list before the pickers were narrowed, a stick or a trigger, is
        /// not in it, so its picker shows no selection. The saved value
        /// stays until the user picks a key or resets the field.</summary>
        public ObservableCollection<InputChoice> KeyInputs => _keyInputs;

        private ICollectionView _keyInputsView;
        /// <summary>The grouped view of <see cref="KeyInputs"/>. One
        /// default view per collection, so every row of the slot shares it
        /// and the grouping is set once.</summary>
        public ICollectionView KeyInputsView
        {
            get
            {
                if (_keyInputsView == null)
                {
                    _keyInputsView = CollectionViewSource.GetDefaultView(_keyInputs);
                    if (_keyInputsView != null
                        && _keyInputsView.GroupDescriptions != null
                        && _keyInputsView.GroupDescriptions.Count == 0)
                    {
                        _keyInputsView.GroupDescriptions.Add(
                            new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
                    }
                }
                return _keyInputsView;
            }
        }

        /// <summary>Points the Up and Down pickers at the slot's key list.</summary>
        internal void UseSharedKeyInputs(ObservableCollection<InputChoice> shared)
        {
            if (shared == null || ReferenceEquals(_keyInputs, shared)) return;
            _keyInputs = shared;
            _keyInputsView = null;
            OnPropertyChanged(nameof(KeyInputs));
            OnPropertyChanged(nameof(KeyInputsView));
            RaiseTravelSteerInput();
        }

        internal void EndSharedListRebuild()
        {
            _suppressSelectionSync = false;
            SyncSelectedInputFromDescriptor();
            // The Steer Input picker of a "Mouse Travel" source lists the
            // slot's on/off inputs of the source's device (#600).
            RaiseTravelSteerInput();
        }

        private ICollectionView _availableInputsView;
        /// <summary>The grouped view of <see cref="AvailableInputs"/> the
        /// XAML ComboBox binds to. <c>GroupDescription</c> lives on
        /// <see cref="InputChoice.DeviceLabel"/> so the picker renders a
        /// single dropdown with device-name headers between each device's
        /// inputs.</summary>
        public ICollectionView AvailableInputsView
        {
            get
            {
                if (_availableInputsView == null)
                {
                    _availableInputsView = CollectionViewSource.GetDefaultView(AvailableInputs);
                    // The default view is ONE object per collection, so on
                    // the shared list (#322) every row lands on the same
                    // view and the grouping is configured exactly once.
                    if (_availableInputsView != null
                        && _availableInputsView.GroupDescriptions != null
                        && _availableInputsView.GroupDescriptions.Count == 0)
                    {
                        _availableInputsView.GroupDescriptions.Add(
                            new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
                    }
                }
                return _availableInputsView;
            }
        }

        private InputChoice _selectedInput;
        private bool _suppressSelectionSync;

        /// <summary>
        /// The currently selected input from the dropdown.
        /// Setting this updates the SourceDescriptor — and the row's
        /// <see cref="PrimarySourceDeviceGuid"/> — accordingly.
        /// </summary>
        public InputChoice SelectedInput
        {
            get => _selectedInput;
            set
            {
                if (_suppressSelectionSync) return;
                if (SetProperty(ref _selectedInput, value) && value != null)
                {
                    if (string.IsNullOrEmpty(value.Descriptor))
                    {
                        ClearCommand.Execute(null);
                    }
                    else
                    {
                        StopRecording();
                        // Tag the row's primary source with the picked
                        // device BEFORE LoadDescriptor so any downstream
                        // notify-listeners see the new device + descriptor
                        // together.
                        PrimarySourceDeviceGuid = value.DeviceGuid ?? "";
                        if (!string.IsNullOrEmpty(value.DeviceLabel))
                            PrimarySourceDeviceLabel = value.DeviceLabel;
                        LoadDescriptor(value.Descriptor);
                        // E7 authoring default: see the shared helper.
                        ApplyScrollUpAuthoringDefault(value.Descriptor);
                        InputSelectedFromDropdown?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
        }

        /// <summary>Replaces the picker's item list and re-resolves the
        /// selection, with the SelectedInput setter suppressed across BOTH
        /// steps.
        ///
        /// <para>The clear-then-refill has to be inside the suppression, not
        /// merely followed by it. A live ComboBox bound TwoWay to
        /// SelectedInput reacts to its ItemsSource emptying and refilling by
        /// driving SelectedItem, and that write lands in the setter, which
        /// stamps the chosen entry's DeviceGuid onto PrimarySourceDeviceGuid
        /// and runs LoadDescriptor. On a Workshop-imported row, whose stored
        /// source is device-free, that silently rebinds the row to whichever
        /// concrete device the picker happened to settle on, and the next
        /// save writes the rebound row into the slot's MappingSet. The old
        /// shape suppressed only SyncSelectedInputFromDescriptor, so the two
        /// list mutations ran wide open. No test caught it because the
        /// provocation needs a real ComboBox: with no visual tree nothing
        /// ever writes back.</para>
        ///
        /// <para>Test seam: runs <paramref name="duringRebuild"/> at the
        /// exact point a live ComboBox would write its SelectedItem back,
        /// so the suppression can be asserted without a visual tree.</para></summary>
        internal void ReplaceAvailableInputsForTest(
            System.Collections.Generic.IEnumerable<InputChoice> choices,
            System.Action duringRebuild)
        {
            _suppressSelectionSync = true;
            try
            {
                AvailableInputs.Clear();
                if (choices != null)
                    foreach (var c in choices) AvailableInputs.Add(c);
                duringRebuild?.Invoke();
            }
            finally { _suppressSelectionSync = false; }
            SyncSelectedInputFromDescriptor();
        }

        /// <summary>
        /// Synchronizes SelectedInput to match the current SourceDescriptor
        /// + <see cref="PrimarySourceDeviceGuid"/> without triggering a
        /// descriptor update. Match is on (DeviceGuid, Descriptor) so a
        /// "Button 0" on the DualSense and a "Button 0" on a keyboard
        /// (which auto-mapping might have stamped) don't get confused.
        /// </summary>
        public void SyncSelectedInputFromDescriptor()
        {
            _suppressSelectionSync = true;
            try
            {
                if (string.IsNullOrEmpty(_sourceDescriptor))
                {
                    _selectedInput = null;
                    OnPropertyChanged(nameof(SelectedInput));
                    return;
                }

                // Strip I/H prefixes for matching.
                string clean = StripLegacyPrefix(_sourceDescriptor);

                string wantGuid = (_primarySourceDeviceGuid ?? "").ToLowerInvariant();
                // An abstract "Gamepad ..." name stored with a concrete device
                // selects that device's own entry for the same read, ahead of
                // the "(Any device)" copy of the name.
                string pinnedCanonical = PadForge.Common.MappingDisplayResolver.PinnedAliasCanonical(clean, wantGuid);
                InputChoice match = null;
                InputChoice canonicalMatch = null;
                InputChoice descriptorOnlyMatch = null;
                foreach (var choice in AvailableInputs)
                {
                    if (pinnedCanonical != null && canonicalMatch == null
                        && string.Equals(choice.Descriptor, pinnedCanonical, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(choice.DeviceGuid ?? "", wantGuid, StringComparison.OrdinalIgnoreCase))
                        canonicalMatch = choice;
                    if (!string.Equals(choice.Descriptor, clean, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (descriptorOnlyMatch == null) descriptorOnlyMatch = choice;
                    // Straight guid equality, INCLUDING the empty guid: an
                    // empty-guid ("any device") source genuinely matches
                    // the picker's empty-guid "(Any device)" entry, so a
                    // device-agnostic mapping resolves into that group
                    // instead of borrowing the first concrete device's
                    // entry and rendering under its header.
                    if (string.Equals(choice.DeviceGuid ?? "", wantGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        match = choice;
                        break;
                    }
                }
                _selectedInput = match ?? canonicalMatch ?? descriptorOnlyMatch;
                OnPropertyChanged(nameof(SelectedInput));
            }
            finally
            {
                _suppressSelectionSync = false;
            }
        }


        /// <summary>Raised when the user selects an input from the dropdown (for display text resolution).</summary>
        public event EventHandler InputSelectedFromDropdown;

        // ─────────────────────────────────────────────
        //  Recording state
        // ─────────────────────────────────────────────

        private bool _isRecording;

        /// <summary>
        /// Whether this mapping row is currently in recording mode,
        /// waiting for the user to press a button or move an axis.
        /// </summary>
        public bool IsRecording
        {
            get => _isRecording;
            set
            {
                if (SetProperty(ref _isRecording, value))
                {
                    OnPropertyChanged(nameof(RecordButtonText));
                    OnPropertyChanged(nameof(RecordButtonIcon));
                }
            }
        }

        /// <summary>
        /// Text for the record button: "Record" or "Recording..." (with a visual cue).
        /// </summary>
        public string RecordButtonText => IsRecording ? Strings.Instance.Common_Recording : Strings.Instance.Common_Record;

        public string RecordButtonIcon => IsRecording ? "\uE71A" : "\uE7C8"; // Stop : Record

        // ─────────────────────────────────────────────
        //  Live value display
        // ─────────────────────────────────────────────

        private string _currentValueText = string.Empty;

        /// <summary>
        /// Shows the current raw value of the source input in real-time.
        /// Updated at 30Hz when the Pad page is visible.
        /// </summary>
        public string CurrentValueText
        {
            get => _currentValueText;
            set => SetProperty(ref _currentValueText, value ?? string.Empty);
        }

        private string _currentPercentText = string.Empty;

        /// <summary>The row's live value as a share of its full scale, as
        /// the bar under the picture reads it (#574): "0 %". A stick's axis
        /// reads from -100 to 100, a button or a trigger from 0 to 100. Set
        /// by InputService with <see cref="CurrentValueText"/>, from the
        /// same value. The two motion rows that list three axes read them
        /// as they are, since they are no one number.</summary>
        public string CurrentPercentText
        {
            get => _currentPercentText;
            set => SetProperty(ref _currentPercentText, value ?? string.Empty);
        }

        private bool _isInputActive;

        /// <summary>True while live input flows on this row (#175 rowfire).
        /// Set by InputService from the numeric value with a deadband, so
        /// stick rows at rest stay dark.</summary>
        public bool IsInputActive
        {
            get => _isInputActive;
            set => SetProperty(ref _isInputActive, value);
        }

        private double _liveLevel;

        /// <summary>The row's live value as a share of its full scale, 0
        /// to 1: what the value meter beside the row fills to (#574). Set
        /// by InputService with the value itself
        /// (<c>InputService.LiveLevelOf</c>). A row whose value is no one
        /// number, as the two motion rows that list three axes, stays at
        /// 0.</summary>
        public double LiveLevel
        {
            get => _liveLevel;
            set => SetProperty(ref _liveLevel, value);
        }

        private bool _isRowSelected;

        /// <summary>Mirror of the row's DataGrid selection state (#175 phase
        /// two item 10). Written by the Pad page's SelectionChanged handler
        /// so the row template can tell the open row, which is the selected
        /// one, with a plain DataContext binding (#574). UI-only state,
        /// never persisted.</summary>
        public bool IsRowSelected
        {
            get => _isRowSelected;
            set => SetProperty(ref _isRowSelected, value);
        }

        // ─────────────────────────────────────────────
        //  Options
        // ─────────────────────────────────────────────

        private bool _isInverted;

        /// <summary>
        /// Sets the source descriptor and syncs the IsInverted/IsHalfAxis flags
        /// from the "I" and "H" prefixes in the descriptor string.
        /// </summary>
        public void LoadDescriptor(string descriptor)
        {
            string d = descriptor ?? string.Empty;
            PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(d, out bool inv, out bool half);

            // Set flags first (without triggering RebuildDescriptor).
            _isInverted = inv;
            OnPropertyChanged(nameof(IsInverted));
            _isHalfAxis = half;
            OnPropertyChanged(nameof(IsHalfAxis));
            OnPropertyChanged(nameof(IsInvertOutputApplicable));

            // Then set the descriptor string.
            SourceDescriptor = d;
        }

        /// <summary>E7 authoring default (2026-07-14 audit, closed
        /// 2026-07-18), the ONE seam shared by the dropdown pick and the
        /// recorder: the wire contract makes an un-inverted press on the
        /// vertical scroll target read DOWN (Step 3's documented negation,
        /// which the Workshop translator compensates for with SCROLL_UP =>
        /// Invert). A user attaching a plain press expects scroll UP, so
        /// every input that pushes one way from rest
        /// (<see cref="MappingSourceItem.IsButtonClass"/>) gets Invert
        /// stamped as the authoring default. Hydration and existing rows are
        /// untouched (no migration), the user can uncheck for scroll down,
        /// and KbmScrollNeg (the explicit down leg) plus horizontal scroll
        /// are never stamped.</summary>
        public void ApplyScrollUpAuthoringDefault(string descriptor)
        {
            if (StartsInverted(descriptor)) IsInverted = true;
        }

        /// <summary>Whether the row gives a press put on it Invert to start
        /// with (<see cref="ApplyScrollUpAuthoringDefault"/>).</summary>
        private bool StartsInverted(string descriptor)
        {
            if (!string.Equals(TargetSettingName, "KbmScroll", StringComparison.Ordinal)) return false;
            var cls = PadForge.Engine.Common.Mapping.SourceCoercion.ClassifyDescriptor(descriptor ?? "");
            return cls == PadForge.Engine.Common.Mapping.SourceCoercion.SourceType.Button
                || cls == PadForge.Engine.Common.Mapping.SourceCoercion.SourceType.PovDirection
                || cls == PadForge.Engine.Common.Mapping.SourceCoercion.SourceType.TouchpadButton
                || cls == PadForge.Engine.Common.Mapping.SourceCoercion.SourceType.NfcTag
                || cls == PadForge.Engine.Common.Mapping.SourceCoercion.SourceType.VoicePhrase
                || MappingSourceItem.IsButtonClass(StripLegacyPrefix(descriptor));
        }

        /// <summary>The primary descriptor with any legacy I/H invert/half
        /// prefix removed (same parse as <see cref="LoadDescriptor"/> and
        /// <see cref="RebuildDescriptor"/>). The primary KEEPS the encoded
        /// form ("IAxis 2") while the flags are set, so every family
        /// predicate below must test grammar on this body; testing the raw
        /// string made the matching slider/checkbox vanish the moment the
        /// user checked Invert or Half.</summary>
        private static string StripLegacyPrefix(string descriptor)
            => PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out _, out _);

        /// <summary>
        /// Loads a negative-direction descriptor, parsing any I/H prefixes.
        /// </summary>
        public void LoadNegDescriptor(string descriptor)
        {
            NegSourceDescriptor = descriptor ?? string.Empty;
        }

        /// <summary>Issue #61 — promotes the legacy
        /// <see cref="NegSourceDescriptor"/> into a visible
        /// <see cref="ExtraSources"/> entry with Invert flipped.
        /// Called by the recording pipeline so the user sees both
        /// directions immediately after a two-phase recording, instead
        /// of having to change the device picked in the header to
        /// trigger a load-time migration. The new ExtraSource inherits its device
        /// origin from <see cref="PrimarySourceDeviceGuid"/>, which
        /// <c>RecorderService.CompleteRecording</c> reliably stamps
        /// with the device that physically fired. The other way of the
        /// pair this one replaces (<see cref="RememberOpposite"/>) takes
        /// the input, and stays the source it is with its mode and
        /// settings. Adds nothing when the Neg is empty or when an
        /// equivalent extra already exists on the row.</summary>
        public void PromoteNegDescriptorToExtraSource()
        {
            string neg = NegSourceDescriptor;
            if (string.IsNullOrEmpty(neg)) return;

            // Strip the legacy I/H prefix off the descriptor — the
            // new schema stores Invert/HalfAxis as separate flags.
            string clean = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(neg, out bool inv, out bool half);

            // The Neg pair's effective Invert is FLIPPED relative to
            // the primary's invert encoding — same convention as the
            // save path's bipolar-pair emission.
            bool effectiveInvert = !inv;
            string deviceGuid = PrimarySourceDeviceGuid ?? "";
            string deviceLabel = PrimarySourceDeviceLabel ?? "";

            // Skip if an equivalent extra is already present
            // (idempotent for repeat calls).
            foreach (var existing in ExtraSources)
            {
                if (existing == null) continue;
                if (string.Equals(existing.Descriptor ?? "", clean, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.DeviceGuid ?? "", deviceGuid, StringComparison.OrdinalIgnoreCase)
                    && existing.Invert == effectiveInvert)
                {
                    // Clear on this path too. The equivalent clear below exists
                    // so the save path doesn't double-emit the Neg, once from
                    // NegSourceDescriptor and once from ExtraSources, and the
                    // load path clears NegSourceDescriptor then rebuilds
                    // ExtraSources from Sources[1..]. Returning early here on an
                    // already-present source skipped it, so a re-add of an
                    // existing Neg left both carriers populated.
                    NegSourceDescriptor = string.Empty;
                    if (!ReferenceEquals(existing, _opposite)) DropOpposite();
                    _opposite = existing;
                    return;
                }
            }

            if (_opposite != null && ExtraSources.Contains(_opposite))
            {
                _opposite.DeviceGuid = deviceGuid;
                _opposite.DeviceLabel = deviceLabel;
                _opposite.Descriptor = clean;
                _opposite.Invert = effectiveInvert;
                _opposite.HalfAxis = half;
                _opposite.SyncSelectedInputFromState(AvailableInputs);
            }
            else
            {
                _opposite = new MappingSourceItem
                {
                    Kind = "Direct",
                    DeviceGuid = deviceGuid,
                    DeviceLabel = deviceLabel,
                    Descriptor = clean,
                    Invert = effectiveInvert,
                    HalfAxis = half,
                    DeadZone = MappingDeadZone,
                };
                ExtraSources.Insert(0, _opposite);
            }

            // Clear the legacy field so the save path doesn't double-
            // emit the Neg (once from NegSourceDescriptor, once from
            // ExtraSources). The ExtraSource is the sole carrier going
            // forward.
            NegSourceDescriptor = string.Empty;
        }

        /// <summary>The added source that is the other way of the row's first
        /// one, noted while a recording may replace the two.</summary>
        private MappingSourceItem _opposite;

        /// <summary>Notes which added source is the other way of the row's
        /// first one, before an input is recorded or written in its place.
        /// Afterwards the row can no longer tell. The two are a pair when
        /// each pushes one way (<see cref="PushesOneWay"/>), the ways are
        /// opposite, and they are on one device or are all the row holds. A
        /// first source that is still empty counts as one: its half of the
        /// pair was never recorded. One slider that stands on a stick both ways
        /// is a pair as well. Any other source is one the user put beside the
        /// pair, and it stays.</summary>
        internal void RememberOpposite()
        {
            var other = HasNegDirection && IsPrimaryDescriptor && ExtraSources.Count > 0 ? ExtraSources[0] : null;
            string first = StripLegacyPrefix(_sourceDescriptor);
            bool oneDevice = string.Equals(other?.DeviceGuid ?? "", _primarySourceDeviceGuid ?? "", StringComparison.OrdinalIgnoreCase);
            bool pair = other != null && !other.IsKindDescriptorless && other.Invert != _isInverted
                && (PushesOneWay(other.Descriptor, other.DeviceGuid)
                    ? (first.Length == 0 || PushesOneWay(first, _primarySourceDeviceGuid)) && (ExtraSources.Count == 1 || oneDevice)
                    : first.StartsWith("Slider ", StringComparison.Ordinal) && other.Descriptor == first && oneDevice);
            _opposite = pair ? other : null;
        }

        /// <summary>Whether an input pushes this row one way from rest: a
        /// press on any row, and on Motion Pitch, Yaw and Roll a slider or a
        /// gamepad's trigger too, which they read from its rest at
        /// zero.</summary>
        private bool PushesOneWay(string descriptor, string deviceGuid)
            => MappingSourceItem.IsButtonClass(descriptor)
                || (IsMotionAxisRow && global::PadForge.Common.Input.InputManager.SourceRestsAtZero(descriptor, deviceGuid));

        /// <summary>Whether the noted source is <paramref name="input"/> of
        /// that device, the slider or trigger that is recorded in the place of
        /// the first one. The same input both ways adds up to nothing, so the
        /// noted source goes at once and does not wait for the press that
        /// takes its place.</summary>
        internal bool OppositeIsTheSame(string input, string deviceGuid)
            => _opposite != null && (SourceCoercion.ResolveGamepadAlias(_opposite.Descriptor) ?? _opposite.Descriptor) == input
                && (string.IsNullOrEmpty(_opposite.DeviceGuid)
                    || string.Equals(_opposite.DeviceGuid, deviceGuid, StringComparison.OrdinalIgnoreCase));

        /// <summary>Takes the noted source off the row, as its Remove does: a
        /// whole axis covers both ways, and so replaces both sources of a
        /// pair.</summary>
        internal void DropOpposite()
        {
            RemoveExtraSourceCommand.Execute(_opposite);
            _opposite = null;
        }

        /// <summary>Whether the axis value should be inverted.</summary>
        public bool IsInverted
        {
            get => _isInverted;
            set
            {
                if (SetProperty(ref _isInverted, value))
                {
                    RebuildDescriptor();
                    OnPropertyChanged(nameof(ShouldShowEmptyDirectionHint));
                }
            }
        }

        private bool _isHalfAxis;

        /// <summary>Whether to use only the upper half of the axis range.</summary>
        public bool IsHalfAxis
        {
            get => _isHalfAxis;
            set
            {
                if (SetProperty(ref _isHalfAxis, value))
                {
                    RebuildDescriptor();
                    RaiseSwitchFacts();
                }
            }
        }

        /// <summary>Whether the Invert checkbox actually does anything in
        /// the current combination (round eight, R15): with Half + Either
        /// both on, the engine reads absolute deflection and Invert is
        /// documented inert, yet the checkbox was offered ungated while
        /// both its neighbors carry applicability gates. Drives the
        /// checkbox's IsEnabled so an inert option is visibly inert. The same
        /// goes for a primary of a key kind (Incremental, Ramp, Invert on
        /// Hold): the save writes that kind's own holder and leaves the row's
        /// flag out, so the switch would change nothing a reload keeps. The
        /// kind's own Invert shows above it. A row that does not read the
        /// source's Half reads its Invert whatever the other two
        /// say.</summary>
        public bool IsInvertApplicable => IsPrimaryDescriptor && !(_isBidirectional && IsBidirectionalApplicable);

        /// <summary>Bidirectional can be set while Half is on and the row
        /// reads both.</summary>
        public bool IsBidirectionalApplicable => RowReads(SourceSwitches.ReadsBidirectional);

        /// <summary>The row reads Half of the input it has.</summary>
        internal bool ReadsHalf => RowReads(SourceSwitches.ReadsHalf);

        private double _paramAccel;

        /// <summary>The primary source's rate-dependent gain
        /// (MappingSource.ParamAccel), the twin of the ExtraSources chip's
        /// control. Hydrated from the row's primary and written back by the
        /// save rebuild; 0 = off; 0..5 covers the translator's maximum.</summary>
        public double ParamAccel
        {
            get => _paramAccel;
            set => SetProperty(ref _paramAccel, Math.Clamp(value, 0.0, 5.0));
        }

        private RelayCommand _resetParamAccelCommand;
        public RelayCommand ResetParamAccelCommand =>
            _resetParamAccelCommand ??= new RelayCommand(() => ParamAccel = 0.0);

        private bool _invertOutput;

        /// <summary><para>Output flip for a primary whose Invert flag is
        /// spoken for: on a half-axis read of a centered axis the engine
        /// consumes Invert inside the read as the half selector, and the
        /// output flip rides this field (MappingSource.InvertOutput).</para>
        /// <para>Hydrated from the row's primary source and written back by
        /// the save rebuild, exactly like IsBidirectional, the previous
        /// boolean to outgrow the legacy I/H descriptor prefixes.</para></summary>
        public bool InvertOutput
        {
            get => _invertOutput;
            set => SetProperty(ref _invertOutput, value);
        }

        /// <summary>True when the engine would actually read
        /// <see cref="InvertOutput"/> for the current primary on this row: the
        /// engine's own answer (SourceSwitches), asked with the
        /// prefix-stripped descriptor body because the raw primary keeps its
        /// legacy I/H encoding.</summary>
        public bool IsInvertOutputApplicable => RowReads(SourceSwitches.ReadsInvertOutput);

        private bool _isBidirectional;

        /// <summary>When <c>true</c> AND <see cref="IsHalfAxis"/> is also on,
        /// the axis-to-button check fires on absolute deflection past the
        /// deadzone — either side of center counts. <see cref="IsInverted"/>
        /// has no effect in this mode (mirroring around center already
        /// covers both directions). Persisted via the per-row
        /// <c>PadSetting.MappingBidirectional</c> dictionary rather than a
        /// descriptor prefix, since I/H prefixes are already consumed and a
        /// third boolean would need a clean storage slot.</summary>
        public bool IsBidirectional
        {
            get => _isBidirectional;
            set
            {
                if (SetProperty(ref _isBidirectional, value))
                {
                    OnPropertyChanged(nameof(IsInvertApplicable));
                }
            }
        }

        private int _mappingDeadZone = 50;

        /// <summary>
        /// Per-mapping deadzone percentage (0–100). When non-zero, overrides the
        /// global AxisToButtonThreshold for this specific axis-to-button mapping.
        /// Only meaningful when the source is an axis or slider.
        /// </summary>
        public int MappingDeadZone
        {
            // Minimum 1: a 0% axis-to-button deadzone is disallowed (0 was treated
            // as "unset" downstream and reverted to the 50% default).
            get => _mappingDeadZone;
            set => SetProperty(ref _mappingDeadZone, Math.Clamp(value, 1, 100));
        }

        private double _gyroSensitivity = 1.0;
        private double _mouseCursorSensitivity = 1.0;

        /// <summary>Per-source mouse-cursor sensitivity for the primary source
        /// (issue #107). Mirrors <see cref="MappingSourceItem.MouseCursorSensitivity"/>,
        /// applied only when the primary descriptor is a "Mouse Position X/Y" axis
        /// (see <see cref="IsMouseCursorSource"/>). 1.0 = full deflection at 10% of
        /// screen width from center.</summary>
        public double MouseCursorSensitivity
        {
            get => _mouseCursorSensitivity;
            set => SetProperty(ref _mouseCursorSensitivity, Math.Clamp(value, 0.1, 5.0));
        }

        private double _irPointerSensitivity = 1.0;
        /// <summary>Per-source Wii IR-pointer sensitivity for the primary source
        /// (issue #146). Mirrors <see cref="MappingSourceItem.IrPointerSensitivity"/>,
        /// applied only when the primary descriptor is an "IR Pointer X/Y" axis.</summary>
        public double IrPointerSensitivity
        {
            get => _irPointerSensitivity;
            set => SetProperty(ref _irPointerSensitivity, Math.Clamp(value, 0.1, 5.0));
        }

        private double _sensitivity = 1.0;
        /// <summary>Generic per-source sensitivity for the primary source
        /// (issue #9). Mirrors <see cref="MappingSourceItem.Sensitivity"/>;
        /// applied only when the primary descriptor is a plain analog source
        /// (SourceCoercion.IsGenericSensitivityDescriptor). 1.0 = unchanged.</summary>
        public double Sensitivity
        {
            get => _sensitivity;
            // The floor is the import's: a rotated stick's row carries the
            // rotation's sine or cosine, which falls under a tenth within
            // about 6 degrees of none or a quarter turn, and the importers
            // drop a leg only under 0.001.
            set => SetProperty(ref _sensitivity, Math.Clamp(value, 0.001, 5.0));
        }

        /// <summary>True when the primary source descriptor is an absolute cursor
        /// axis ("Mouse Position X/Y"). Mirrors
        /// <see cref="MappingSourceItem.IsMouseCursorSource"/>.</summary>
        public bool IsMouseCursorSource => !string.IsNullOrEmpty(_sourceDescriptor)
            && StripLegacyPrefix(_sourceDescriptor).StartsWith("Mouse Position ", StringComparison.Ordinal);

        /// <summary>True when the primary source descriptor is a Wii IR pointer axis
        /// ("IR Pointer X/Y", issue #146). Mirrors
        /// <see cref="MappingSourceItem.IsIrPointerSource"/>.</summary>
        public bool IsIrPointerSource => !string.IsNullOrEmpty(_sourceDescriptor)
            && StripLegacyPrefix(_sourceDescriptor).StartsWith("IR Pointer ", StringComparison.Ordinal);

        /// <summary>True for a "Mouse Motion X/Y" primary source (#154).
        /// Mirrors <see cref="MappingSourceItem.IsMouseMotionSource"/> so the
        /// per-source sensitivity slider's visibility binding resolves on the
        /// legacy-row template too (a missing property leaves the failed
        /// binding at Visibility's default, which is Visible on EVERY row).</summary>
        public bool IsMouseMotionSource => !string.IsNullOrEmpty(_sourceDescriptor)
            && StripLegacyPrefix(_sourceDescriptor).StartsWith("Mouse Motion ", StringComparison.Ordinal);

        /// <summary>Per-source gyro sensitivity multiplier for the primary
        /// source. Mirrors <see cref="MappingSourceItem.GyroSensitivity"/>;
        /// applied only when the primary descriptor is a Gyro axis (see
        /// <see cref="IsGyroSource"/>). 1.0 = the engine's default
        /// 500°/s → ±1 deflection scale.</summary>
        public double GyroSensitivity
        {
            get => _gyroSensitivity;
            set => SetProperty(ref _gyroSensitivity, Math.Clamp(value, 0.1, 10.0));
        }

        /// <summary>True when the primary source descriptor is a gyro RATE
        /// axis ("Gyro Pitch" / "Gyro Yaw" / "Gyro Roll" / horizontal blend).
        /// Mirrors <see cref="MappingSourceItem.IsGyroSource"/> so the
        /// primary's gyro-sensitivity slider can be gated identically. The
        /// gravity-lean pair is sorted out first (#292), the engine's own
        /// precedence: lean scales by the generic Sensitivity field, not
        /// GyroSensitivity.</summary>
        public bool IsGyroSource => !string.IsNullOrEmpty(_sourceDescriptor)
            && StripLegacyPrefix(_sourceDescriptor).StartsWith("Gyro ", StringComparison.Ordinal)
            && !PadForge.Engine.Common.Mapping.SourceCoercion.IsGravityTiltFamilyDescriptor(StripLegacyPrefix(_sourceDescriptor));

        /// <summary>True for a gravity-lean primary ("Gyro Lean X/Y").
        /// Mirrors <see cref="MappingSourceItem.IsGyroLeanSource"/>; gates
        /// the dial bound to <see cref="Sensitivity"/> (#292).</summary>
        public bool IsGyroLeanSource => !string.IsNullOrEmpty(_sourceDescriptor)
            && PadForge.Engine.Common.Mapping.SourceCoercion.IsGyroLeanDescriptor(StripLegacyPrefix(_sourceDescriptor));

        /// <summary>Mirrors <see cref="MappingSourceItem.IsParamAccelApplicable"/>:
        /// the Acceleration slider hides on gravity-tilt primaries because
        /// the engine's lean/tilt path never applies ParamAccel (#292), on
        /// a "Mouse Travel" primary, whose wheel takes none (#600), and on a
        /// row that does not read it.</summary>
        public bool IsParamAccelApplicable => IsContinuousSource && RowReads(SourceSwitches.ReadsAcceleration);

        /// <summary>
        /// True when the deadzone column is applicable for this row:
        /// the source is an axis/slider AND the target is a discrete output
        /// (button, d-pad, POV, key, note) — NOT an axis-to-axis mapping.
        /// A gamepad trigger row in Rapid Trigger (#482) counts too: that
        /// mode turns the trigger into a press, and the deadzone is its
        /// actuation point. So does a touchpad X/Y row in Toggle, the one
        /// mode that reads a press there.
        /// </summary>
        public bool IsDeadZoneApplicable
        {
            get
            {
                // Check source is axis/slider, on the prefix-stripped body
                // (the primary keeps the legacy I/H encoding).
                var desc = StripLegacyPrefix(_sourceDescriptor);
                if (!ButtonReadThresholds(desc)) return false;

                // Check target is a discrete (button-type) output, not an axis.
                var t = TargetSettingName;
                if (t.Contains("ThumbAxis") || t.StartsWith("RawAxis")
                    || t.StartsWith("KbmMouse") || t.StartsWith("KbmScroll")
                    || t.StartsWith("MidiCC") || IsVrAxisTarget(t)
                    || Engine.Data.MappingSetMigrator.IsMotionAxisTarget(t))
                    return false;
                // A trigger row passes the pull straight through, except in
                // Rapid Trigger (#482), where the deadzone is the actuation
                // point. The mode is offered only for inputs with press depth.
                if (t == "LeftTrigger" || t == "RightTrigger")
                    return PrimaryKindSource?.IsRapidTriggerKind == true
                        && PadForge.Engine.Common.Mapping.SourceCoercion.IsRapidTriggerSource(desc);
                if (Engine.Data.MappingSetMigrator.IsPressureTarget(t))
                    return false;
                // A finger's place on the touchpad reads every source as a
                // place, but for the press that Toggle waits for.
                if (IsTouchpadAxis(t))
                    return PrimaryKindSource?.IsToggleKind == true;

                return true;
            }
        }

        /// <summary>True when a button read of a source, given as its
        /// prefix-stripped body, presses at the source's deadzone: an axis or
        /// a slider, the abstract Gamepad sticks and triggers among them, and
        /// the engine's continuous families. The keyboard menu's press point
        /// (#566) asks here, so its rows show the control where a Mappings
        /// row with a button target would.</summary>
        internal static bool ButtonReadThresholds(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return false;
            // Engine-owned continuous families whose button-thresholding
            // reads the per-source DeadZone (same set the grid's
            // MappingSourceItem.IsDeadZoneApplicable exposes, #154).
            bool engineFamily =
                desc.StartsWith("Mouse Motion ", StringComparison.Ordinal)
                || desc.StartsWith("IR Pointer ", StringComparison.Ordinal)
                || desc.StartsWith("IR Brightness", StringComparison.Ordinal)
                || desc.StartsWith("Balance ", StringComparison.Ordinal)
                // The four families the extra-source twin already admits and
                // this one did not, so the same source hid its deadzone knob
                // on the primary row and showed it one row down. Each reads
                // the per-source deadzone for a button target: gyro at its
                // own scale, mouse position and an absolute control change
                // through the shared threshold, and the continuous gesture
                // axes the same way. The encoder pulses are edge-fired and
                // read no threshold, so they stay out. The gesture test sits
                // HERE, ahead of the blanket touchpad exclusion that would
                // otherwise swallow it.
                || desc.StartsWith("Gyro ", StringComparison.Ordinal)
                || desc.StartsWith("Mouse Position ", StringComparison.Ordinal)
                || (desc.StartsWith("Midi CC ", StringComparison.Ordinal)
                    && !desc.EndsWith(" Up", StringComparison.Ordinal)
                    && !desc.EndsWith(" Down", StringComparison.Ordinal))
                || (PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadGestureDescriptor(desc)
                    && PadForge.Engine.Common.Mapping.SourceCoercion.TryParseTouchpadGesture(desc, out _, out string gestureName)
                    && PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadGestureAxis(gestureName))
                // Absolute pointer (#9 B-15): continuous position whose
                // button coercion thresholds on the per-source DeadZone
                // like the IR pointer (same set the grid's
                // MappingSourceItem.IsDeadZoneApplicable exposes), so it
                // joins the family list ahead of the blanket Touchpad
                // exclusion below.
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadPointerDescriptor(desc)
                // Pressure (#239): the bool coercion thresholds on the
                // per-source DeadZone (whole pad or zone-windowed), so
                // it joins the family ahead of the blanket exclusion.
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadPressureDescriptor(desc)
                // Rings, shake, lean, pitch bend and rumble read the
                // per-source DeadZone too and had no slider anywhere.
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsThresholdedButtonFamily(desc);
            if (engineFamily) return true;
            // Touchpad finger X/Y joined the generic Sensitivity family
            // (#9 B-13) but have no axis-to-button threshold read
            // (ReadAsBool's touchpad branch reads Click / "Finger M Down" /
            // Ring / Pressure only, and Pressure is family-listed above), so
            // the remaining touchpad descriptors keep the pre-widening hidden
            // column.
            if (desc.StartsWith("Touchpad ", StringComparison.Ordinal))
                return false;
            // Covers "Axis N" / "Slider N" plus the abstract Gamepad sticks /
            // triggers that canonicalize to one (#9).
            return PadForge.Engine.Common.Mapping.SourceCoercion.IsGenericSensitivityDescriptor(desc);
        }

        /// <summary>True when a button read of a source, given in its legacy
        /// I/H form or plain, never presses: a touchpad finger's X or Y,
        /// whole or windowed, which the button read has no threshold for
        /// (SourceCoercion.ReadAsBool's touchpad branch reads Click, "Finger M
        /// Down", rings, pressure and the absolute pointer, and the finger's
        /// place falls through to false). A list for a button target leaves
        /// these out: the Mappings grid's button rows and a keyboard menu's
        /// press rows (#566).</summary>
        internal static bool ButtonReadPressesNothing(string descriptor)
            => PadForge.Engine.Common.Mapping.SourceCoercion.IsTouchpadFingerAxisDescriptor(
                PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix((descriptor ?? "").Trim(), out _, out _));

        /// <summary>True when the Half checkbox (and the dependent Either) is
        /// meaningful for this row's source: a continuous one, on a row that
        /// reads its Half.</summary>
        public bool IsHalfAxisApplicable => IsContinuousSource && ReadsHalf;

        /// <summary>
        /// True for a continuous-range source: Axis, Slider, Touchpad
        /// X/Y/Pressure, and Gyro Pitch/Yaw/Roll. Discrete sources (Button,
        /// POV direction, Touchpad Click / Finger Down) have no upper or
        /// lower half to pick, and nothing to shape.
        /// </summary>
        private bool IsContinuousSource
        {
            get
            {
                // Evaluate on the prefix-stripped body: the primary keeps
                // the legacy I/H encoding while the flags are set, which
                // otherwise hid the checkbox for every family below the
                // moment Invert was checked.
                var desc = StripLegacyPrefix(_sourceDescriptor);
                if (string.IsNullOrEmpty(desc)) return false;

                // Gyro is always axis-like.
                if (desc.StartsWith("Gyro ", StringComparison.Ordinal))
                    return true;

                // Joy-Con 2 mouse motion is a signed velocity: Half picks one
                // direction, Invert chooses which (#154, mirrors the grid's
                // MappingSourceItem.IsContinuousSource).
                if (desc.StartsWith("Mouse Motion ", StringComparison.Ordinal))
                    return true;

                // A mouse's travel is a wheel's position on either side of
                // center (#600): Half picks one side and Invert which.
                if (PadForge.Engine.Common.Mapping.SourceCoercion.IsMouseTravelDescriptor(desc))
                    return true;

                // Touchpad: X / Y / Pressure (whole-pad or the #9 B-1
                // half-windowed X/Y variants) are continuous; Click and
                // Finger Down (windowed included) are discrete. The finger
                // predicate covers the axis spellings, halves included,
                // and never matches the bool forms.
                if (desc.StartsWith("Touchpad ", StringComparison.Ordinal))
                {
                    return PadForge.Engine.Common.Mapping.SourceCoercion
                            .IsTouchpadFingerAxisDescriptor(desc)
                        || desc.EndsWith(" Pressure", StringComparison.Ordinal);
                }

                // "Axis N" / "Slider N" plus the abstract Gamepad sticks /
                // triggers that canonicalize to one (#9).
                return PadForge.Engine.Common.Mapping.SourceCoercion.IsGenericSensitivityDescriptor(desc);
            }
        }

        /// <summary>
        /// Whether this mapping row supports recording (button press detection).
        /// Touchpad rows can't be isolated by touch (X and Y fire simultaneously).
        /// </summary>
        public bool IsRecordable => Category != MappingCategory.Touchpad;

        /// <summary>
        /// Rebuilds the source descriptor when inversion or half-axis options change.
        /// Adds/removes the "I" and "H" prefixes.
        /// </summary>
        private void RebuildDescriptor()
        {
            if (string.IsNullOrEmpty(_sourceDescriptor))
                return;

            // Engine-owned families ("IR Pointer X/Y", "IR Brightness") and the
            // Hold read do not use the legacy I/H prefix encoding: their names
            // legitimately start with one of its letters. Their Invert rides
            // the mapping-set row flag instead.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.IsPrefixExemptDescriptor(_sourceDescriptor))
                return;

            // Strip existing prefixes.
            string clean = StripLegacyPrefix(_sourceDescriptor);

            // Rebuild with new prefixes.
            string prefix = "";
            if (_isInverted) prefix += "I";
            if (_isHalfAxis) prefix += "H";

            SourceDescriptor = prefix + clean;

            // Rebuild resolved display text from cached base name so the UI
            // doesn't fall back to the raw descriptor (e.g., "IAxis 0").
            if (_resolvedBaseName != null)
            {
                string prefixLabel = prefix.ToUpperInvariant() switch
                {
                    "I" => Strings.Instance.Mapping_Inv,
                    "H" => Strings.Instance.Mapping_Half,
                    "IH" => Strings.Instance.Mapping_InvHalf,
                    _ => null
                };
                _resolvedSourceText = prefixLabel != null
                    ? $"{prefixLabel} {_resolvedBaseName}"
                    : _resolvedBaseName;
                OnPropertyChanged(nameof(SourceDisplayText));
            }
        }

        // ─────────────────────────────────────────────
        //  Commands
        // ─────────────────────────────────────────────

        private RelayCommand _toggleRecordCommand;

        /// <summary>Command to toggle recording mode for this mapping row.</summary>
        public RelayCommand ToggleRecordCommand =>
            _toggleRecordCommand ??= new RelayCommand(() =>
            {
                if (IsRecording)
                    StopRecordingRequested?.Invoke(this, EventArgs.Empty);
                else
                    StartRecordingRequested?.Invoke(this, EventArgs.Empty);
            });

        /// <summary>Ends a recording into the row's first source, or into
        /// whichever of its sources records. An input the user picks, clears
        /// or removes stays that way, and the next press no longer replaces
        /// it. The recorder's own write comes after its recording has
        /// ended.</summary>
        internal void StopRecording(bool anySource = false)
        {
            if (anySource ? RecordsAnySource : IsRecording || PrimaryKindSource?.IsRecording == true)
                RaiseStopRecording();
        }

        /// <summary>Ends the row's own recording when it writes
        /// <paramref name="source"/> too, as that of a pair writes the other
        /// way. The keys of a mode go into the first source alone.</summary>
        internal void StopRecordingOver(MappingSourceItem source)
        {
            if (IsPrimaryDescriptor && ReferenceEquals(source, _opposite)) StopRecording();
        }

        /// <summary>Ends the recording the row was in, also after a reload
        /// took the added input it was for out of the row.</summary>
        internal void RaiseStopRecording() => StopRecordingRequested?.Invoke(this, EventArgs.Empty);

        void Common.IRecordedInputs.EndRecording(string picker)
        {
            if (picker == nameof(SelectedInput)) StopRecording();
        }

        /// <summary>Whether a press is waited for by the first source, by an
        /// added one, or by one that joins the row with it.</summary>
        internal bool RecordsAnySource => IsRowRecording || PrimaryKindSource?.IsRecording == true
            || ExtraSources.Any(s => s?.IsRecording == true);

        /// <summary>The inputs the row reads, its first source's and those of
        /// its added ones, as one text.</summary>
        internal string InputsKey => string.Join("|", ExtraSources.Select(s => s?.InputKey).Where(key => !string.IsNullOrEmpty(key))
            .Prepend(!IsPrimaryDescriptor ? PrimaryKindSource.InputKey
                : string.IsNullOrEmpty(SourceDescriptor) ? string.Empty : PrimarySourceDeviceGuid + " " + SourceDescriptor)).ToLowerInvariant();

        private RelayCommand _clearCommand;

        /// <summary>Command to clear the source assignment.</summary>
        public RelayCommand ClearCommand =>
            _clearCommand ??= new RelayCommand(() =>
            {
                StopRecording();
                SourceDescriptor = string.Empty;
                NegSourceDescriptor = string.Empty;
                IsInverted = false;
                IsHalfAxis = false;
                IsBidirectional = false;
                // Two more marks on how the axis is read, as the three above.
                // The next axis on the row starts without them.
                InvertOutput = false;
                ParamAxisRelative = false;
                MappingDeadZone = 50;
                PrimarySourceDeviceGuid = "";
                PrimarySourceDeviceLabel = "";
                // Also wipe a non-Direct primary kind (#111): empty its Up/Down/
                // Modifier keys and drop back to Direct so Clear leaves nothing
                // assigned, whether the primary is a plain descriptor or a kind.
                var p = PrimaryKindSource;
                if (p != null)
                {
                    p.ParamUp = "";
                    p.ParamDown = "";
                    p.ParamModifier = "";
                    p.ParamUpDeviceGuid = null;
                    p.ParamDownDeviceGuid = null;
                    p.ParamModifierDeviceGuid = null;
                    p.ParamRapidTriggerDistance = Engine.Data.MappingSource.DefaultRapidTriggerDistance;
                    p.Kind = "Direct";
                    // And the controller its keys had put it on
                    // (LoadPrimaryKind does the same for a load).
                    p.DeviceGuid = "";
                    p.DeviceLabel = "";
                }
                SyncSelectedInputFromDescriptor();
                Cleared?.Invoke(this, EventArgs.Empty);
            });

        private RelayCommand _resetDeadZoneCommand;

        /// <summary>Command to reset the per-mapping deadzone to default (50%).</summary>
        public RelayCommand ResetDeadZoneCommand =>
            _resetDeadZoneCommand ??= new RelayCommand(() => MappingDeadZone = 50);

        private RelayCommand _resetMouseCursorSensitivityCommand;
        /// <summary>Resets the primary source's mouse-cursor sensitivity to 1.0 (#107).</summary>
        public RelayCommand ResetMouseCursorSensitivityCommand =>
            _resetMouseCursorSensitivityCommand ??= new RelayCommand(() => MouseCursorSensitivity = 1.0);

        private RelayCommand _resetIrPointerSensitivityCommand;
        /// <summary>Resets the primary source's IR-pointer sensitivity to 1.0 (#146).</summary>
        public RelayCommand ResetIrPointerSensitivityCommand =>
            _resetIrPointerSensitivityCommand ??= new RelayCommand(() => IrPointerSensitivity = 1.0);

        private RelayCommand _resetGyroSensitivityCommand;
        /// <summary>Resets the primary source's gyro sensitivity to 1.0.</summary>
        public RelayCommand ResetGyroSensitivityCommand =>
            _resetGyroSensitivityCommand ??= new RelayCommand(() => GyroSensitivity = 1.0);

        private RelayCommand _resetSensitivityCommand;
        /// <summary>Resets the primary source's generic sensitivity to 1.0 (#9).</summary>
        public RelayCommand ResetSensitivityCommand =>
            _resetSensitivityCommand ??= new RelayCommand(() => Sensitivity = 1.0);

        /// <summary>Raised when Clear empties this row, a row that held
        /// nothing included, which changes no property.</summary>
        public event EventHandler Cleared;

        /// <summary>Raised when the user clicks Record on this row.</summary>
        public event EventHandler StartRecordingRequested;

        /// <summary>Raised when recording should stop on this row.</summary>
        public event EventHandler StopRecordingRequested;

        // ─────────────────────────────────────────────
        //  Phase 2C — multi-source extras (Issue #61)
        //
        //  ExtraSources holds the rest of the row's sources beyond the
        //  primary, which stays bound to SourceDescriptor for legacy
        //  single-source UI compatibility. CombineMode applies to the row
        //  when ExtraSources.Count > 0; the engine's CombineHelper /
        //  MappingExpression consumes it in Step 3.
        // ─────────────────────────────────────────────

        public ObservableCollection<MappingSourceItem> ExtraSources { get; }
            = new ObservableCollection<MappingSourceItem>();

        // ExtraSources collection-changed wiring is set up in the
        // constructor below so IsMultiSource and ShouldShowEmptyDirectionHint
        // re-fire when the list mutates.

        /// <summary>True when this row's Target is a bipolar stick axis
        /// (LeftThumbAxisX/Y, RightThumbAxisX/Y) or one of the Motion
        /// Pitch, Yaw and Roll rows (#475). Two sources of one device that
        /// push such a row both ways share a formula letter
        /// (<see cref="FoldedPairIndex"/>), and its live bar rests in the
        /// middle (<see cref="IsCenteredValue"/>). A row whose sources carry
        /// a direction is any with <see cref="HasNegDirection"/>.</summary>
        public bool IsBipolarAxisTarget =>
            string.Equals(TargetSettingName, "LeftThumbAxisX", StringComparison.Ordinal)
         || string.Equals(TargetSettingName, "LeftThumbAxisY", StringComparison.Ordinal)
         || string.Equals(TargetSettingName, "RightThumbAxisX", StringComparison.Ordinal)
         || string.Equals(TargetSettingName, "RightThumbAxisY", StringComparison.Ordinal)
         || Engine.Data.MappingSetMigrator.IsMotionAxisTarget(TargetSettingName);

        /// <summary>True on a row whose positive value points down: a stick's
        /// Y on every controller type, Mouse Y, the scroll wheel, Motion
        /// Pitch, which takes a stick's Y, and a touchpad's Y, which counts
        /// from the pad's top edge. The slot's own layout says which raw axis
        /// is one.</summary>
        internal bool PositivePointsDown
            => TargetSettingName is VrLayout.LStickY or VrLayout.RStickY or MappingSetMigrator.MotionPitchTarget
                or "TouchpadY1" or "TouchpadY2"
            || Owner?.GetSteerableSticks().Any(stick => stick.YTarget == TargetSettingName) == true;

        /// <summary>Whether the row's Record and Map All ask for its opposite
        /// direction first, and whether an axis is recorded for that
        /// direction: up comes before down, and on a row that points down up
        /// is the opposite. A press on the scroll wheel starts with Invert and
        /// scrolls up, so the wheel's own direction is up already.</summary>
        internal bool RecordsOppositeFirst
            => HasNegDirection && PositivePointsDown && !StartsInverted("Button 0");

        /// <summary>Which way a row with two directions goes for a press
        /// recorded as its own direction or as its opposite one: Map All's
        /// arrow and the word of the window's prompt. A row that points down
        /// goes up and down, and so does a MIDI CC, which up raises. Any other
        /// row goes right and left.</summary>
        internal (string Arrow, string Word) WayOf(bool opposite)
        {
            if (!PositivePointsDown && !TargetSettingName.StartsWith("MidiCC", StringComparison.Ordinal))
                return opposite ? ("\u2190", Strings.Instance.Status_DirectionLeft) : ("\u2192", Strings.Instance.Status_DirectionRight);
            return opposite == RecordsOppositeFirst
                ? ("\u2191", Strings.Instance.Status_DirectionUp) : ("\u2193", Strings.Instance.Status_DirectionDown);
        }

        /// <summary>True when this row's Target is one of the touchpad
        /// X/Y position axes (TouchpadX1/Y1/X2/Y2). The Custom formula
        /// editor surfaces the <c>aD..dD</c> "is source touching" chips
        /// only on these rows — for every other target the touchpad-
        /// passthrough gated evaluator never runs and aD-style references
        /// would always resolve to 0, so the chips would just be confusing.</summary>
        public bool IsTouchpadAxisTarget => IsTouchpadAxis(TargetSettingName);

        /// <summary><see cref="IsTouchpadAxisTarget"/> by the target's
        /// name.</summary>
        internal static bool IsTouchpadAxis(string target)
            => target is "TouchpadX1" or "TouchpadY1" or "TouchpadX2" or "TouchpadY2";

        /// <summary>True when this is a row with two directions whose one
        /// source pushes one way, the way the row gave it, so that only one
        /// direction is mapped. Surfaces a small inline hint nudging the
        /// user to map the opposite direction. Once they add a second
        /// source, or change Invert, the hint disappears.</summary>
        public bool ShouldShowEmptyDirectionHint
        {
            get
            {
                if (!HasNegDirection) return false;
                if (ExtraSources != null && ExtraSources.Count > 0) return false;
                if (string.IsNullOrEmpty(_sourceDescriptor)) return false;
                if (!string.IsNullOrEmpty(_negSourceDescriptor)) return false;
                string clean = StripLegacyPrefix(_sourceDescriptor);
                // Turned around by hand, the row has the way the user wants.
                if (_isInverted != StartsInverted(clean)) return false;

                // An input that is pressed pushes one way. An axis moves
                // both ways on its own. The same test puts the direction on
                // the line, so the two never disagree.
                return MappingSourceItem.IsButtonClass(clean);
            }
        }

        private string _primarySourceDeviceGuid = "";
        /// <summary>Phase 2C — DeviceGuid of the primary source
        /// (Sources[0]) on the per-VC MappingSet row. Surfaces in the
        /// Source column so users can tell which physical device the
        /// primary source is bound to without checking the Device
        /// dropdown. Empty string means "first available device on this
        /// VC."</summary>
        public string PrimarySourceDeviceGuid
        {
            get => _primarySourceDeviceGuid;
            set
            {
                if (SetProperty(ref _primarySourceDeviceGuid, value ?? ""))
                {
                    OnPropertyChanged(nameof(PrimarySourceDeviceLabel));
                    // Whether Axis 0 and 1 are Mouse Speed follows the
                    // device (#600).
                    RaiseMouseTravel();
                    // So do a Custom formula's letters: two opposite inputs
                    // share one while they are on the same controller. Two
                    // controllers of one model have the same label, so the
                    // label's own refresh does not cover it.
                    if (IsCustomCombine) RefreshVariableAliases();
                }
            }
        }

        private string _primarySourceDeviceLabel = "";
        /// <summary>Human-friendly device name for the primary source,
        /// STORED and stamped by the load path from the row's GUID.
        ///
        /// <para>Deriving it live from PrimarySourceDeviceGuid was tried on
        /// 2026-07-28 and reverted the same night. It is a faithful
        /// projection, which is the problem: any path that clobbers the GUID
        /// after the load immediately shows the wrong controller in the row
        /// subtitle. The owner hit that switching between two same-type
        /// profiles, where the subtitle named the other profile's pad while
        /// the picker still listed this one's. The GUID clobber is a real
        /// separate defect and is still open; surfacing it through the
        /// subtitle traded one wrong display for another and regressed a
        /// case that had been correct.</para></summary>
        public string PrimarySourceDeviceLabel
        {
            get => _primarySourceDeviceLabel;
            set
            {
                if (SetProperty(ref _primarySourceDeviceLabel, value ?? ""))
                    RefreshVariableAliases();
            }
        }

        private bool _noInherit;
        /// <summary>Shift-layer "do not inherit from Base" flag. Round-trips
        /// to <see cref="PadForge.Engine.Data.MappingRow.NoInherit"/> on the
        /// active layer's row. Visible only when the user is authoring a
        /// non-Base layer (the Mappings DataGrid's NoInherit cell is
        /// collapsed when <see cref="PadViewModel.ActiveLayerMask"/> ==
        /// <c>"Base"</c>).</summary>
        public bool NoInherit
        {
            get => _noInherit;
            set => SetProperty(ref _noInherit, value);
        }

        private string _combineMode = "";
        /// <summary>Per-row combine mode. Empty = the per-target-type
        /// default (MaxAbs for axes, OR for buttons). Other named modes:
        /// MaxAbs, Sum, Average, OR, AND, XOR, Custom.</summary>
        public string CombineMode
        {
            get => Engine.Data.MappingSetMigrator.IsMotionTarget(TargetSettingName)
                && _combineMode is not ("" or "MaxAbs" or "Sum" or "Average" or "Custom")
                    ? "MaxAbs" : _combineMode;
            set
            {
                if (SetProperty(ref _combineMode, value ?? ""))
                {
                    if (!_suppressPrimaryKindGate && !IsCustomCombine)
                    {
                        PrimarySourceExists = !string.IsNullOrEmpty(_sourceDescriptor) || !IsPrimaryDescriptor;
                        SuppressBipolarPair = false;
                    }
                    RefreshVariableAliases();
                    OnPropertyChanged(nameof(CombineModeDisplayName));
                    OnPropertyChanged(nameof(IsCustomCombine));
                    OnPropertyChanged(nameof(ShouldShowCustomExpression));
                    OnPropertyChanged(nameof(IsStickTrimCombine));
                    OnPropertyChanged(nameof(ShouldShowTrimSettings));
                }
            }
        }


        private string _combineExpression = "";
        /// <summary>Custom combine expression, only meaningful when
        /// <see cref="CombineMode"/> == "Custom".</summary>
        public string CombineExpression
        {
            get => _combineExpression;
            set
            {
                if (SetProperty(ref _combineExpression, value ?? ""))
                {
                    OnPropertyChanged(nameof(CombineExpressionStatus));
                    OnPropertyChanged(nameof(IsCombineExpressionValid));
                    OnPropertyChanged(nameof(IsCombineExpressionInvalid));
                    // The line's color follows this one. A new formula can
                    // name a source the row does not have, or stop naming it.
                    OnPropertyChanged(nameof(IsCombineExpressionWarning));
                }
            }
        }

        public bool IsMultiSource => ExtraSources.Count > 0 || !IsPrimaryDescriptor;

        /// <summary>Number of positions supplied to the combine formula.</summary>
        public int VariableCount => PositionalSourceCount;
        public bool IsCustomCombine => string.Equals(_combineMode, "Custom", StringComparison.Ordinal);

        /// <summary>True only when a row has multiple sources AND the
        /// user picked Custom for the combine mode. Gates the formula
        /// editor so it disappears when the row falls back to single-
        /// source (e.g. the user removed the last extra source).</summary>
        /// <remarks>The touchpad axis targets are the exception: their
        /// evaluator runs a custom formula at ANY source count, because the
        /// active-flag channel makes a one-source formula meaningful (it
        /// overrides the sticky hold-last-position default). Requiring more than
        /// one source there hid a formula the engine was still evaluating, so
        /// the row could not be read or undone from the grid. Every other family
        /// gates on more than one contributing source.</remarks>
        public bool ShouldShowCustomExpression =>
            IsCustomCombine && (IsMultiSource || IsTouchpadAxisTarget);

        public bool IsStickTrimCombine => string.Equals(_combineMode, "StickTrim", StringComparison.Ordinal);

        /// <summary>True when this row targets a trigger-class output,
        /// the only class the engine's StickTrim combine intercepts.
        /// Gates both the dropdown entry and the trim strip so the mode
        /// is never offered where it would silently degrade to the
        /// OR/MaxAbs default (a "trim stick" on a button row would just
        /// OR into the press). Extended rows are admitted by their
        /// creation-time category: PadViewModel builds trigger-slot axis
        /// rows with MappingCategory.Triggers and stick-slot rows with
        /// the stick categories, so stick-configured Extended axes stay
        /// out.</summary>
        public bool IsTriggerTarget =>
            string.Equals(TargetSettingName, "LeftTrigger", StringComparison.Ordinal)
         || string.Equals(TargetSettingName, "RightTrigger", StringComparison.Ordinal)
         || ((TargetSettingName?.StartsWith("RawAxis", StringComparison.Ordinal) ?? false)
             && Category == MappingCategory.Triggers)
         // Button pressure (discussion #476) evaluates through the same
         // trigger read, StickTrim intercept included.
         || Engine.Data.MappingSetMigrator.IsPressureTarget(TargetSettingName);

        /// <summary>Gates the Stick Trim settings strip (#155), same
        /// pattern as <see cref="ShouldShowCustomExpression"/> plus the
        /// trigger-target gate.</summary>
        public bool ShouldShowTrimSettings => IsMultiSource && IsStickTrimCombine && IsTriggerTarget;

        private int _trimDeadzone = 25;
        /// <summary>Stick-trim (#155): trim-axis deflection below this
        /// percentage is ignored (steering wobble guard).</summary>
        public int TrimDeadzone
        {
            get => _trimDeadzone;
            set => SetProperty(ref _trimDeadzone, System.Math.Clamp(value, 0, 95));
        }

        private int _trimRate = 100;
        /// <summary>Stick-trim (#155): full-deflection adjust speed in
        /// percent of the trigger range per second.</summary>
        public int TrimRate
        {
            get => _trimRate;
            set => SetProperty(ref _trimRate, System.Math.Clamp(value, 1, 1000));
        }

        private bool _trimResetOnRelease = true;
        /// <summary>Stick-trim (#155): releasing the gate snaps the
        /// stored level back to 100% when true; false keeps it.</summary>
        public bool TrimResetOnRelease
        {
            get => _trimResetOnRelease;
            set => SetProperty(ref _trimResetOnRelease, value);
        }

        public RelayCommand ResetTrimDeadzoneCommand =>
            _resetTrimDeadzone ??= new RelayCommand(() => TrimDeadzone = 25);
        private RelayCommand _resetTrimDeadzone;

        public RelayCommand ResetTrimRateCommand =>
            _resetTrimRate ??= new RelayCommand(() => TrimRate = 100);
        private RelayCommand _resetTrimRate;

        public RelayCommand ResetTrimResetOnReleaseCommand =>
            _resetTrimResetOnRelease ??= new RelayCommand(() => TrimResetOnRelease = true);
        private RelayCommand _resetTrimResetOnRelease;

        /// <summary>Friendly entry for the Combine dropdown. Pairs the
        /// engine's mode name (Value, e.g. "MaxAbs") with a layman
        /// label and one-line description so non-STEM users aren't
        /// staring at "OR" / "XOR" / "MaxAbs" with no context.</summary>
        public sealed class CombineModeOption
        {
            public string Value { get; set; } = "";
            public string Name { get; set; } = "";
            public string Description { get; set; } = "";
            // Equal by Value: a box finds its pick in a list made again (for a new language, or on a read)
            // by Equals, and an item equal only to itself made the box write null and drop the pick.
            public override bool Equals(object obj) => obj is CombineModeOption o && string.Equals(o.Value, Value, System.StringComparison.Ordinal);
            public override int GetHashCode() => Value?.GetHashCode(System.StringComparison.Ordinal) ?? 0;
            /// <summary>The words Search and an assistant read for the entry,
            /// whose box draws it by a template.</summary>
            public override string ToString() => Name;
        }

        /// <summary>The current combine mode's layman label ("Strongest" /
        /// "Combined"…) for the collapsed row's chip (#292 discoverability:
        /// the chip used to show the raw engine token, "MAXABS" to a user
        /// who never opened the detail strip). Falls back to the raw value
        /// for a mode the option list doesn't carry.</summary>
        public string CombineModeDisplayName
        {
            get
            {
                string m = CombineMode ?? "";
                if (m.Length == 0) return "";
                foreach (var o in AvailableCombineModes)
                    if (string.Equals(o.Value, m, StringComparison.Ordinal))
                        return o.Name;
                return m;
            }
        }

        // Cached once per culture so the WPF ComboBox binding doesn't
        // reallocate seven CombineModeOption objects + run fourteen
        // ResourceManager lookups every time it re-reads the property.
        // Without the cache, hovering / clicking inside the mapping list
        // burned visible CPU because virtualization + per-row binding
        // re-evaluation kept refetching this list.
        // The stamp is the culture's name, not its LCID. Windows gives a
        // language it has no number for LCID 4096, so Bislama, Bikol,
        // Chuukese, Haitian Creole and the rest share one, and a switch
        // between two of them kept the first one's text (#505).
        private static CombineModeOption[] _availableCombineModesCache;
        private static CombineModeOption[] _availableCombineModesNoTrimCache;
        private static string _availableCombineModesCacheCulture;

        /// <summary>Motion rows use axis combine modes. StickTrim is available on trigger rows.</summary>
        public System.Collections.Generic.IReadOnlyList<CombineModeOption> AvailableCombineModes
            => Engine.Data.MappingSetMigrator.IsMotionTarget(TargetSettingName)
                ? GetAvailableMotionCombineModes()
                : IsTriggerTarget ? GetAvailableCombineModes() : GetAvailableCombineModesWithoutTrim();

        private static CombineModeOption[] _motionCombineModes;
        private static CombineModeOption[] _motionModesDerivedFrom;

        private static CombineModeOption[] GetAvailableMotionCombineModes()
        {
            var full = GetAvailableCombineModes();
            if (ReferenceEquals(_motionModesDerivedFrom, full) && _motionCombineModes != null)
                return _motionCombineModes;
            _motionCombineModes = System.Array.FindAll(full,
                option => option.Value is "MaxAbs" or "Sum" or "Average" or "Custom");
            _motionModesDerivedFrom = full;
            return _motionCombineModes;
        }

        // Keyed by reference identity of the full array it was derived
        // from: a culture change swaps the full cache first (inside
        // GetAvailableCombineModes), so a culture-stamp check here would
        // pass while still holding the old culture's strings.
        private static CombineModeOption[] _noTrimDerivedFrom;

        private static CombineModeOption[] GetAvailableCombineModesWithoutTrim()
        {
            var full = GetAvailableCombineModes();
            if (ReferenceEquals(_noTrimDerivedFrom, full) && _availableCombineModesNoTrimCache != null)
                return _availableCombineModesNoTrimCache;
            var filtered = System.Array.FindAll(full, o => o.Value != "StickTrim");
            _availableCombineModesNoTrimCache = filtered;
            _noTrimDerivedFrom = full;
            return filtered;
        }

        private static CombineModeOption[] GetAvailableCombineModes()
        {
            string currentCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            var cached = _availableCombineModesCache;
            if (cached != null && _availableCombineModesCacheCulture == currentCulture)
                return cached;

            var s = PadForge.Resources.Strings.Strings.Instance;
            var arr = new[]
            {
                new CombineModeOption { Value = "MaxAbs",  Name = s.Pad_Combine_MaxAbs_Name,  Description = s.Pad_Combine_MaxAbs_Description },
                new CombineModeOption { Value = "Sum",     Name = s.Pad_Combine_Sum_Name,     Description = s.Pad_Combine_Sum_Description },
                new CombineModeOption { Value = "Average", Name = s.Pad_Combine_Average_Name, Description = s.Pad_Combine_Average_Description },
                new CombineModeOption { Value = "OR",      Name = s.Pad_Combine_OR_Name,      Description = s.Pad_Combine_OR_Description },
                new CombineModeOption { Value = "AND",     Name = s.Pad_Combine_AND_Name,     Description = s.Pad_Combine_AND_Description },
                new CombineModeOption { Value = "XOR",     Name = s.Pad_Combine_XOR_Name,     Description = s.Pad_Combine_XOR_Description },
                new CombineModeOption { Value = "Custom",  Name = s.Pad_Combine_Custom_Name,  Description = s.Pad_Combine_Custom_Description },
                new CombineModeOption { Value = "StickTrim", Name = s.Pad_Combine_StickTrim_Name, Description = s.Pad_Combine_StickTrim_Description },
            };
            _availableCombineModesCache = arr;
            _availableCombineModesCacheCulture = currentCulture;
            return arr;
        }

        /// <summary>Live parse status of <see cref="CombineExpression"/>.
        /// "✓ valid" or a parse-error message; surfaced inline below
        /// the Custom expression TextBox so users get immediate
        /// feedback. Empty/whitespace expression compiles as 0 (always
        /// valid).</summary>
        public string CombineExpressionStatus
        {
            get
            {
                var s = PadForge.Resources.Strings.Strings.Instance;
                if (string.IsNullOrWhiteSpace(_combineExpression))
                    return s.Pad_Formula_Status_Empty;
                var c = Engine.Common.Mapping.MappingExpression.Compile(_combineExpression);
                if (c.HasError)
                    return "✗ " + (c.Error ?? s.Pad_Formula_Status_ParseError);

                var refs = c.ReferencedSingleLetterVars ?? "";
                // Inline the friendly alias for each referenced letter
                // so users see what the variable means here, e.g.
                // "refs: a (DualSense · A), b (Keyboard · W)".
                string refsBit = "";
                if (!string.IsNullOrEmpty(refs))
                {
                    var parts = new System.Collections.Generic.List<string>(refs.Length);
                    foreach (char letter in refs)
                    {
                        string alias = GetVariableAlias(letter - 'a');
                        parts.Add(string.IsNullOrEmpty(alias) ? letter.ToString() : letter + " (" + alias + ")");
                    }
                    refsBit = " · " + s.Pad_Formula_Status_RefsLabel + ": " + string.Join(", ", parts);
                }
                if (c.MaxIndexedRef >= 0)
                    refsBit += (refsBit.Length == 0 ? " · " + s.Pad_Formula_Status_RefsLabel + ": " : ", ") + "s[" + c.MaxIndexedRef + "]";

                // Effective source count: exactly the slots the engine
                // builds, which is NOT primary + ExtraSources.Count once a
                // Neg pair or an InvertOnHold modifier is on the row.
                int sourceCount = PositionalSourceCount;

                var outOfRange = new System.Collections.Generic.List<char>();
                foreach (char letter in refs)
                {
                    int idx = letter - 'a';
                    if (idx >= sourceCount) outOfRange.Add(letter);
                }
                bool indexedOutOfRange = c.MaxIndexedRef >= sourceCount;

                if (outOfRange.Count == 0 && !indexedOutOfRange)
                    return s.Pad_Formula_Status_Valid + refsBit;

                // Warn when the formula reaches past the row's actual
                // sources. The engine returns 0 for missing variables
                // so the formula doesn't crash, but the user almost
                // certainly didn't mean for that source to silently
                // be a constant 0.
                string warn;
                if (outOfRange.Count > 0 && indexedOutOfRange)
                    warn = string.Join(",", outOfRange) + " " + s.Pad_Formula_Status_And + " s[" + c.MaxIndexedRef + "] " + s.Pad_Formula_Status_NoSourcePlural;
                else if (outOfRange.Count > 0)
                    warn = (outOfRange.Count == 1
                            ? outOfRange[0] + " " + s.Pad_Formula_Status_NoSourceSingular
                            : string.Join(",", outOfRange) + " " + s.Pad_Formula_Status_NoSourcePlural);
                else
                    warn = "s[" + c.MaxIndexedRef + "] " + s.Pad_Formula_Status_NoSourceSingular;
                return "⚠ " + s.Pad_Formula_Status_Valid.TrimStart('✓', ' ') + refsBit + " — " + warn + " (" + s.Pad_Formula_Status_TreatedAsZero + ")";
            }
        }

        public bool IsCombineExpressionValid
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_combineExpression)) return true;
                return !Engine.Common.Mapping.MappingExpression.Compile(_combineExpression).HasError;
            }
        }

        public bool IsCombineExpressionInvalid => !IsCombineExpressionValid;

        // ─────────────────────────────────────────────
        //  Variable alias labels (option A from the design note)
        //
        //  The formula text stays positional (a, b, c…). For display
        //  only, we surface friendly labels for each variable so chip
        //  tooltips and the status line tell the user what `a / b / c`
        //  currently mean on THIS row. Engine semantics unchanged —
        //  no parser changes, no storage changes, no rename
        //  brittleness.
        // ─────────────────────────────────────────────

        public string VariableALabel => GetVariableAlias(0);
        public string VariableBLabel => GetVariableAlias(1);
        public string VariableCLabel => GetVariableAlias(2);
        public string VariableDLabel => GetVariableAlias(3);

        /// <summary>Composite tooltip strings for the formula chips.
        /// Show the chip's positional meaning plus the friendly alias
        /// for the row's current source at that position.</summary>
        public string VariableATooltip => BuildVariableTooltip(PadForge.Resources.Strings.Strings.Instance.Pad_Formula_Var_PositionA, VariableALabel);
        public string VariableBTooltip => BuildVariableTooltip(PadForge.Resources.Strings.Strings.Instance.Pad_Formula_Var_PositionB, VariableBLabel);
        public string VariableCTooltip => BuildVariableTooltip(PadForge.Resources.Strings.Strings.Instance.Pad_Formula_Var_PositionC, VariableCLabel);
        public string VariableDTooltip => BuildVariableTooltip(PadForge.Resources.Strings.Strings.Instance.Pad_Formula_Var_PositionD, VariableDLabel);

        private static string BuildVariableTooltip(string positionLabel, string alias)
            => string.IsNullOrEmpty(alias)
                ? positionLabel + " — " + PadForge.Resources.Strings.Strings.Instance.Pad_Formula_Var_NotYetMapped
                : positionLabel + " · " + alias;

        /// <summary>Walks the sources that occupy a Custom formula's
        /// positional slots, mirroring what the engine's contribution builder
        /// does. Two classes are skipped there with NO placeholder, so they
        /// shift every later letter:
        ///
        /// <para>the bipolar Neg pair, which is Sources[1] carrying the same
        /// device as the primary with Invert flipped on a bipolar-axis
        /// target, because it merges into the primary's own slot; and any
        /// InvertOnHold source, which is a row modifier and never enters the
        /// combine. Custom rows with pair suppression keep both positions.
        /// Null and postpone-suppressed sources DO get a 0f
        /// placeholder there, precisely to keep the letters stable, so they
        /// still count here.</para>
        ///
        /// <para>The UI used to count the primary plus ExtraSources.Count
        /// flat. Since the load path materializes Sources[1..] as visible
        /// ExtraSources rows, including the promoted Neg pair, that count ran
        /// ahead of the engine's: a formula referencing the last letter
        /// validated green in the editor and silently read nothing at
        /// runtime, and the chip aliases named the wrong physical input.</para>
        ///
        /// <para>Allocation-free: this walks and either counts
        /// (<paramref name="wanted"/> below zero) or returns the source at
        /// that slot. Both entry points below are UI getters that re-fire on
        /// every source change, so materializing a list per read was pure
        /// churn.</para></summary>
        private MappingSourceItem WalkPositionalSlots(int wanted, out int count)
        {
            count = 0;
            MappingSourceItem hit = null;
            bool primaryIsModifier = string.Equals(
                PrimaryKindSource?.Kind ?? "Direct", "InvertOnHold", StringComparison.Ordinal);
            bool primaryExists = !string.IsNullOrEmpty(_sourceDescriptor) || !IsPrimaryDescriptor
                || (IsCustomCombine && PrimarySourceExists);
            if (primaryExists && !primaryIsModifier)
            {
                if (count == wanted) hit = null;   // slot 0 IS the primary
                count++;
            }

            if (ExtraSources == null) return hit;

            int negPairIdx = FoldedPairIndex(primaryExists, primaryIsModifier);

            for (int i = 0; i < ExtraSources.Count; i++)
            {
                if (i == negPairIdx) continue;
                var extra = ExtraSources[i];
                if (extra != null && string.Equals(extra.Kind ?? "Direct", "InvertOnHold",
                        StringComparison.Ordinal))
                    continue;
                if (count == wanted) hit = extra;
                count++;
            }
            return hit;
        }

        /// <summary>The index in <see cref="ExtraSources"/> of the source
        /// that shares the first source's slot, or -1. The engine's pair
        /// rule: on a row with two directions, two numeric sources on the
        /// same device with opposite inversion are one slot. Only the first
        /// added source can pair, and never while a Custom row keeps both
        /// positions.</summary>
        private int FoldedPairIndex(bool primaryExists, bool primaryIsModifier)
        {
            bool foldsPair = IsBipolarAxisTarget
                || ((TargetSettingName?.StartsWith("RawAxis", StringComparison.Ordinal) ?? false)
                    && Category != MappingCategory.Triggers);
            if (!foldsPair || (IsCustomCombine && SuppressBipolarPair)
                || !primaryExists || primaryIsModifier || ExtraSources.Count == 0)
                return -1;
            PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(
                _sourceDescriptor, out bool primaryInvert, out _);
            string primaryGuid = PrimarySourceDeviceGuid;
            if (!IsPrimaryDescriptor)
            {
                primaryGuid = PrimaryKindSource?.DeviceGuid;
                primaryInvert = PrimaryKindSource?.Invert ?? false;
            }
            var first = ExtraSources[0];
            return first != null
                && !string.Equals(first.Kind ?? "Direct", "InvertOnHold", StringComparison.Ordinal)
                && string.Equals(first.DeviceGuid ?? "", primaryGuid ?? "",
                    StringComparison.OrdinalIgnoreCase)
                && first.Invert != primaryInvert
                    ? 0 : -1;
        }

        /// <summary>How many letters a Custom formula may reference on this
        /// row. See <see cref="WalkPositionalSlots"/> for why this is not
        /// simply the primary plus ExtraSources.Count.</summary>
        internal int PositionalSourceCount
        {
            get { WalkPositionalSlots(-1, out int n); return n; }
        }

        /// <summary>Returns "DeviceLabel · InputName" for the source
        /// at the given position (0 = primary, 1+ = ExtraSources in
        /// UI order). Empty if no source occupies that slot.</summary>
        private string GetVariableAlias(int index)
        {
            // A stored blank primary keeps slot zero with an empty alias.
            // A modifier takes no slot, so the first contributing extra is a.
            bool primaryIsModifier = string.Equals(
                PrimaryKindSource?.Kind ?? "Direct", "InvertOnHold", StringComparison.Ordinal);
            bool primaryOwnsSlotZero = (!string.IsNullOrEmpty(_sourceDescriptor) || !IsPrimaryDescriptor
                || (IsCustomCombine && PrimarySourceExists)) && !primaryIsModifier;

            if (index == 0 && primaryOwnsSlotZero)
            {
                if (IsPrimaryDescriptor && string.IsNullOrEmpty(_sourceDescriptor)) return "";
                string name = _selectedInput?.DisplayName ?? _resolvedSourceText ?? _sourceDescriptor;
                return string.IsNullOrEmpty(_primarySourceDeviceLabel)
                    ? name : _primarySourceDeviceLabel + " · " + name;
            }
            if (index < 0) return "";
            var extra = WalkPositionalSlots(index, out int slotCount);
            if (index >= slotCount || extra == null) return "";
            if (extra == null || string.IsNullOrEmpty(extra.Descriptor)) return "";
            string ename = extra.SelectedInput?.DisplayName ?? extra.Descriptor;
            return string.IsNullOrEmpty(extra.DeviceLabel)
                ? ename : extra.DeviceLabel + " · " + ename;
        }

        private void RefreshVariableAliases()
        {
            OnPropertyChanged(nameof(VariableCount));
            OnPropertyChanged(nameof(IsCombineExpressionWarning));
            OnPropertyChanged(nameof(VariableALabel));
            OnPropertyChanged(nameof(VariableBLabel));
            OnPropertyChanged(nameof(VariableCLabel));
            OnPropertyChanged(nameof(VariableDLabel));
            OnPropertyChanged(nameof(VariableATooltip));
            OnPropertyChanged(nameof(VariableBTooltip));
            OnPropertyChanged(nameof(VariableCTooltip));
            OnPropertyChanged(nameof(VariableDTooltip));
            OnPropertyChanged(nameof(CombineExpressionStatus));
            // The letters beside the sources' lines are the same positions.
            RefreshLineLetters();
        }

        /// <summary>True when the expression is valid but references
        /// variables beyond the row's actual source count — those
        /// silently evaluate to 0 in the engine, which is rarely what
        /// the user intended.</summary>
        public bool IsCombineExpressionWarning
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_combineExpression)) return false;
                var c = Engine.Common.Mapping.MappingExpression.Compile(_combineExpression);
                if (c.HasError) return false;
                int sourceCount = PositionalSourceCount;
                foreach (char letter in c.ReferencedSingleLetterVars ?? "")
                {
                    int idx = letter - 'a';
                    if (idx >= sourceCount) return true;
                }
                return c.MaxIndexedRef >= sourceCount;
            }
        }

        private RelayCommand _addExtraSourceCommand;
        /// <summary>Appends a blank <see cref="MappingSourceItem"/> to
        /// <see cref="ExtraSources"/>. The user fills it in via the
        /// per-source picker.</summary>
        public RelayCommand AddExtraSourceCommand =>
            _addExtraSourceCommand ??= new RelayCommand(() =>
            {
                EnsureCombineModeDefault();
                ExtraSources.Add(new MappingSourceItem());
                OnPropertyChanged(nameof(IsMultiSource));
            });

        /// <summary>If <see cref="CombineMode"/> is still the empty
        /// "implicit-default" sentinel when the user is transitioning a
        /// row to multi-source, auto-select the per-target-class
        /// default — MaxAbs for axes / triggers / sliders, OR for
        /// buttons and POV — so the combine pill never reads as blank
        /// for a multi-source row. The user can override afterwards.
        /// No-op when CombineMode is already set explicitly.</summary>
        private void EnsureCombineModeDefault()
        {
            if (!string.IsNullOrEmpty(_combineMode)) return;

            string t = TargetSettingName ?? "";
            bool isAxis =
                   t.Contains("ThumbAxis", StringComparison.Ordinal)
                || t == "LeftTrigger" || t == "RightTrigger"
                || t.StartsWith("RawAxis", StringComparison.Ordinal)
                || t.StartsWith("KbmMouse", StringComparison.Ordinal)
                || t.StartsWith("KbmScroll", StringComparison.Ordinal)
                || t.StartsWith("MidiCC", StringComparison.Ordinal)
                // Only the finger positions: Touchpad Click and the contact
                // rows are buttons to the engine (EvalTouchpadButton).
                || IsTouchpadAxisTarget
                || IsVrAxisTarget(t)
                || Engine.Data.MappingSetMigrator.IsMotionTarget(t)
                || Engine.Data.MappingSetMigrator.IsMotionAxisTarget(t)
                || Engine.Data.MappingSetMigrator.IsPressureTarget(t);
            CombineMode = isAxis ? "MaxAbs" : "OR";
        }

        /// <summary>True for the VR axis-class targets (stick axes,
        /// trigger and grip pulls). The "...Click" button names end past
        /// these suffixes, so they classify as discrete.</summary>
        internal static bool IsVrAxisTarget(string t)
        {
            if (t == null || !t.StartsWith("Vr", StringComparison.Ordinal)) return false;
            return t.EndsWith("StickX", StringComparison.Ordinal)
                || t.EndsWith("StickY", StringComparison.Ordinal)
                || t.EndsWith("Trigger", StringComparison.Ordinal)
                || t.EndsWith("Grip", StringComparison.Ordinal);
        }

        private RelayCommand<MappingSourceItem> _removeExtraSourceCommand;
        public RelayCommand<MappingSourceItem> RemoveExtraSourceCommand =>
            _removeExtraSourceCommand ??= new RelayCommand<MappingSourceItem>(item =>
            {
                if (item == null) return;
                item.StopRecording();
                ExtraSources.Remove(item);
                OnPropertyChanged(nameof(IsMultiSource));
            });

        private RelayCommand _addOppositeDirectionCommand;
        /// <summary>Companion to the empty-direction hint. Adds an
        /// extra source that mirrors the primary descriptor / device
        /// but with the other Invert, so a row with two directions and
        /// one button gets its other direction with one click. Only
        /// meaningful when <see cref="ShouldShowEmptyDirectionHint"/>
        /// is true.</summary>
        public RelayCommand AddOppositeDirectionCommand =>
            _addOppositeDirectionCommand ??= new RelayCommand(() =>
            {
                // Strip any I/H prefix from the primary so the mirror
                // source descriptor matches the un-prefixed form the
                // ExtraSources picker expects.
                string clean = StripLegacyPrefix(_sourceDescriptor);

                ExtraSources.Add(new MappingSourceItem
                {
                    Kind = "Direct",
                    DeviceGuid = _primarySourceDeviceGuid ?? "",
                    Descriptor = clean,
                    Invert = !_isInverted,
                });
                OnPropertyChanged(nameof(IsMultiSource));
                OnPropertyChanged(nameof(ShouldShowEmptyDirectionHint));
            });

        // ─────────────────────────────────────────────
        //  Display
        // ─────────────────────────────────────────────

        public override string ToString()
        {
            return $"{TargetLabel} ← {SourceDisplayText}";
        }
    }

    /// <summary>
    /// Categories for grouping mapping items in tabs.
    /// </summary>
    public enum MappingCategory
    {
        Buttons,
        DPad,
        Triggers,
        LeftStick,
        RightStick,
        Touchpad,
        // Bundled motion-passthrough rows: MotionGyro / MotionAccel
        // targets bound to a device's Motion Gyro / Motion Accel sources.
        // Auto-created on Sony-class VC slots for every assigned gyro /
        // accel-capable device; rendered as a single combined Motion row
        // in the UI when both sub-channels come from the same source.
        Motion
    }

    /// <summary>
    /// Represents an available input choice in the source dropdown.
    /// Each choice is tagged with the device it belongs to so a single
    /// flat-with-grouping list can span every device assigned to a slot
    /// — the picker uses WPF's <c>GroupStyle</c> + a
    /// <c>CollectionViewSource</c> grouping descriptor on
    /// <see cref="DeviceLabel"/> to render device-name headers between
    /// each device's input rows.
    /// </summary>
    public class InputChoice : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        private bool _isPreviewing;

        /// <summary>True while the Source picker's Preview shows this input's
        /// family (#600). The picker's list recycles its rows, so the row
        /// reads it here, on the entry, rather than keeping it.</summary>
        public bool IsPreviewing
        {
            get => _isPreviewing;
            set
            {
                if (_isPreviewing == value) return;
                _isPreviewing = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsPreviewing)));
            }
        }

        /// <summary>Mapping descriptor (e.g., "Button 0", "Axis 1", "POV 0 Up").</summary>
        public string Descriptor { get; set; }

        /// <summary>Human-readable display name (e.g., "A", "Left Stick X", "Button 0").</summary>
        public string DisplayName { get; set; }

        /// <summary>Lowercase GUID of the device this choice belongs to.
        /// Empty string means "(any device)" / unbound.</summary>
        public string DeviceGuid { get; set; } = "";

        /// <summary>Friendly name of the device this choice belongs to.
        /// Used as the GroupStyle header in the picker.</summary>
        public string DeviceLabel { get; set; } = "";

        /// <summary>What the input does, in a line under its name in the
        /// Source picker (#600): a mouse's families say it. Empty for
        /// every other input.</summary>
        public string Description { get; set; } = "";

        /// <summary>True when <see cref="Description"/> holds words.</summary>
        public bool HasDescription => !string.IsNullOrEmpty(Description);

        /// <summary>The mouse family a Preview in the Source picker shows for
        /// this input (#600): one of the Preview names below, or null for an
        /// input with no Preview.</summary>
        public string PreviewFamily { get; set; }

        /// <summary>True when the input has a Preview.</summary>
        public bool HasPreview => PreviewFamily != null;

        public const string PreviewSpeed = "Speed", PreviewPosition = "Position", PreviewTravel = "Travel", PreviewWheel = "Wheel";

        public override string ToString() => DisplayName;
    }
}
