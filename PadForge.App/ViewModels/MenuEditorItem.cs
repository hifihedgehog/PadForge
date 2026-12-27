using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>One pickable menu opener (Left Stick / Right Stick /
    /// Touchpad N) on the PHYSICAL controller. Equality is by descriptor and
    /// label: the option lists rebuild on every read, and the ComboBox's
    /// SelectedItem must keep matching across instance churn in one
    /// language. A new language gives the same descriptor a new label, and
    /// an item the box counts as equal to the one it holds would keep the
    /// old label on the closed box.</summary>
    public sealed class MenuHostOption
    {
        public string Descriptor { get; init; } = "";
        public string Label { get; init; } = "";
        public bool IsTouchpad { get; init; }
        public override string ToString() => Label;
        public override bool Equals(object obj)
            => obj is MenuHostOption o && string.Equals(o.Descriptor, Descriptor, StringComparison.Ordinal)
               && string.Equals(o.Label, Label, StringComparison.Ordinal);
        public override int GetHashCode() => Descriptor.GetHashCode();
    }

    /// <summary>Generic labeled int option (fire mode, half, binding kind,
    /// key, button). <see cref="Description"/> feeds the option's tooltip
    /// and, for fire modes, the persistent caption under the combo; empty
    /// for options that need no explanation. Equal by value, label and
    /// description, as <see cref="MenuHostOption"/> is by descriptor and
    /// label: lists built per read hand a combo new objects, and a combo
    /// whose list is replaced keeps its selection only when the new list
    /// holds an equal item. After a language switch the items are not equal,
    /// so the value raised again selects the new item and the closed box
    /// shows the new label.</summary>
    public sealed class MenuIntOption
    {
        public int Value { get; init; }
        public string Label { get; init; } = "";
        public string Description { get; init; } = "";
        public override string ToString() => Label;
        public override bool Equals(object obj)
            => obj is MenuIntOption o && o.Value == Value
               && string.Equals(o.Label, Label, StringComparison.Ordinal)
               && string.Equals(o.Description, Description, StringComparison.Ordinal);
        public override int GetHashCode() => Value;
    }

    /// <summary>What an Open Menu cell or macro step opens (#630): the menus
    /// of the slot to pick from, by their numbers, and how a number
    /// reads.</summary>
    internal static class OpenMenuTargets
    {
        /// <summary>The menu's name, or "Menu 3" for one without a name. A
        /// number no menu of the slot has reads as that, marked.</summary>
        internal static string NameOf(IReadOnlyList<MenuDefinitionEntry> menus, int menuId)
        {
            if (menus == null) return ByNumber(menuId);
            var menu = MenuLinks.Find(menus, menuId);
            return menu == null
                ? string.Format(Strings.Instance.Menu_OpenMenu_Missing_Format, ByNumber(menuId))
                : NameOf(menu);
        }

        private static string NameOf(MenuDefinitionEntry menu)
            => string.IsNullOrWhiteSpace(menu.Name) ? ByNumber(menu.MenuId) : menu.Name;

        private static string ByNumber(int menuId) => string.Format(Strings.Instance.Menu_NewNameFormat, menuId);

        /// <summary>The menu among <paramref name="menus"/> with the kind and
        /// the name of <paramref name="menu"/>, which stands on another slot or
        /// stood on this one before: the one under its own number first, then
        /// any other. Null when none has them. The case of a name does not
        /// count, as in a cell's macro name.</summary>
        internal static MenuDefinitionEntry SameAs(IReadOnlyList<MenuDefinitionEntry> menus, MenuDefinitionEntry menu)
        {
            if (menus == null || menu == null) return null;
            bool Same(MenuDefinitionEntry other) => other != null && other.MenuId > 0 && other.Kind == menu.Kind
                && string.Equals(NameOf(other), NameOf(menu), StringComparison.OrdinalIgnoreCase);
            var numbered = MenuLinks.Find(menus, menu.MenuId);
            if (Same(numbered)) return numbered;
            foreach (var other in menus)
                if (Same(other)) return other;
            return null;
        }

        /// <summary>The slot's menus in their order, without the one of
        /// <paramref name="self"/>, since a menu cannot open itself. A picked
        /// number that is not among them stays listed, so the selection never
        /// lies.</summary>
        internal static List<MenuIntOption> Options(IReadOnlyList<MenuDefinitionEntry> menus, int self, int picked)
        {
            var list = new List<MenuIntOption>();
            if (menus != null)
                foreach (var menu in menus)
                    if (menu != null && menu.MenuId > 0 && menu.MenuId != self)
                        list.Add(new MenuIntOption { Value = menu.MenuId, Label = NameOf(menus, menu.MenuId) });
            if (picked > 0 && !list.Exists(o => o.Value == picked))
                list.Add(new MenuIntOption { Value = picked, Label = NameOf(menus, picked) });
            return list;
        }
    }

    /// <summary>What a cell without a label does, by the name the editor's
    /// list gives it (<see cref="MenuCellItem.RowName"/>), for the places that
    /// draw a menu without its editor: the overlay and the phone's Web Menus
    /// page. Empty for a cell with no binding of its own.</summary>
    internal static class MenuCellNames
    {
        internal static string Of(InputManager im, int slot, MenuItemDefinition item)
        {
            if (item.VirtualKey > 0)
                return MacroAction.VirtualKeyDisplayName((PadForge.Common.VirtualKey)item.VirtualKey);
            if (item.XboxButtons != 0 || item.ExtendedButton > 0)
                return im == null ? "" : ButtonName(im.SlotControllerTypes[slot], im.SlotProfileIds[slot], item);
            if (!string.IsNullOrEmpty(item.MacroName)) return item.MacroName;
            return item.OpenMenuId > 0
                ? OpenMenuTargets.NameOf(SettingsManager.SlotMappingSets?[slot]?.Menus, item.OpenMenuId) : "";
        }

        /// <summary>The button in the slot's lettering, from whichever of the
        /// cell's two values the slot's type reads
        /// (<see cref="MenuCellItem.SelectedButtonFlag"/>).</summary>
        private static string ButtonName(VirtualControllerType type, string preset, MenuItemDefinition item)
        {
            var style = MacroButtonNames.DeriveStyle(type, preset);
            if (style == MacroButtonStyle.Numbered)
            {
                int number = item.ExtendedButton > 0
                    ? item.ExtendedButton : MacroButtonNames.NumberFromMask(item.XboxButtons);
                return number > 0 ? MacroButtonNames.RawButtonLabel(preset, number) : "";
            }
            int flag = item.XboxButtons != 0
                ? item.XboxButtons : MacroButtonNames.MaskFromNumber(item.ExtendedButton);
            foreach (var (label, mask) in MacroButtonNames.GetButtonDefs(style))
                if (mask == flag) return label;
            return "";
        }
    }

    /// <summary>
    /// Editor VM for one radial / touch menu (#9 B-17). Wraps the LIVE
    /// <see cref="MenuDefinitionEntry"/> stored on the slot's MappingSet
    /// (write-through, like the mapping grid edits its live rows); every
    /// mutation raises <see cref="Changed"/> so the owning PadViewModel
    /// can mark the settings dirty. Cells materialize lazily: the editor
    /// shows every cell position for the current shape, and a cell's
    /// entry exists in <see cref="MenuDefinitionEntry.Items"/> only once
    /// it carries a label or a binding.
    /// </summary>
    public partial class MenuEditorItem : ObservableObject, Common.IRecordedInputs
    {
        internal readonly MenuDefinitionEntry Entry;

        /// <summary>Raised after any persisted field changes.</summary>
        public event Action Changed;
        internal Func<Action, bool> RuntimeEdit;

        // ── Culture-current option lists ─────────────────────────
        // NO ordering dependence on the CultureChanged event: a C# `static`
        // lambda compiles to an INSTANCE delegate on a compiler-generated
        // singleton, so it lands in the event's weak list and can run AFTER
        // instance handlers (audit 2026-07-16: dropdowns stayed one
        // culture behind because the re-raise preceded the rebuild). The
        // backing lists are stamped with the name of the culture they were
        // built for, and every consumer path rebuilds them first when the
        // culture moved. Whoever runs first does the work, so order stops
        // mattering. The stamp is the name, not the LCID, because every
        // language Windows has no number for shares LCID 4096 (#505).
        private static string s_optionsCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;

        internal static void EnsureOptionsCultureCurrent()
        {
            string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            if (culture == s_optionsCulture) return;
            s_optionsCulture = culture;
            KindOptionsBacking = BuildKindOptions();
            HostHalfOptionsBacking = BuildHostHalfOptions();
            FireOptionsBacking = BuildFireOptions();
            LayerHoldFireOptionsBacking = BuildLayerHoldFireOptions();
            KeyboardLayoutOptionsBacking = BuildKeyboardLayoutOptions();
            OpenPressOptionsBacking = BuildOpenPressOptions();
            MenuOpenPressOptionsBacking = BuildMenuOpenPressOptions();
            HotbarFireOptionsBacking = BuildHotbarFireOptions();
        }

        /// <summary>Which input the freeform recorder is currently aimed
        /// at: the opener fold, one of the Custom steer axes, or the
        /// Click input.</summary>
        public enum MenuRecordTarget { Host, CustomX, CustomY, Click, HotbarPrevious, HotbarNext, HotbarFire }

        public MenuEditorItem(MenuDefinitionEntry entry)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            // A VM built after a language switch must not serve option
            // lists still stamped for the previous culture.
            EnsureOptionsCultureCurrent();
            RebuildCells();
            RebuildKeyboardControls();
            // Weak event (Strings.CultureChanged): no unsubscribe needed.
            Strings.CultureChanged += OnCultureChanged;
        }

        private MacroButtonStyle _buttonStyle = MacroButtonStyle.Xbox360;

        /// <summary>The slot's button lettering, derived from its output
        /// type exactly like the macro editor
        /// (MacroButtonNames.DeriveStyle). The owning PadViewModel sets it
        /// at construction and re-syncs it when the slot type changes; the
        /// cells' pickers re-letter and re-value themselves on the flip.</summary>
        public MacroButtonStyle ButtonStyle
        {
            get => _buttonStyle;
            set
            {
                if (_buttonStyle == value) return;
                _buttonStyle = value;
                foreach (var cell in Cells)
                    cell.RefreshButtonStyle();
            }
        }

        private bool _supportsControllerButtons = true;

        /// <summary>Whether this slot's output can press controller
        /// buttons at all (Xbox / PlayStation / Extended). MIDI and
        /// Keyboard-Mouse slots CANNOT, and their cells must not offer a
        /// dead Controller Button choice: options are dynamic per slot
        /// type, never offered-then-warned-about.</summary>
        public bool SupportsControllerButtons
        {
            get => _supportsControllerButtons;
            set
            {
                if (_supportsControllerButtons == value) return;
                _supportsControllerButtons = value;
                foreach (var cell in Cells)
                    cell.RefreshButtonStyle();
            }
        }

        private int _extendedButtonCount = 11;

        /// <summary>Raw button count of the Extended slot's custom layout
        /// (bounds the numbered picker), mirroring the macro editor's
        /// CustomButtonCount source.</summary>
        public int RawButtonCount
        {
            get => _extendedButtonCount;
            set
            {
                // 0 is legal: an axis-only Extended layout has no buttons,
                // and clamping to 1 offered a "Btn 1" that the zero-word
                // raw state could never emit.
                value = Math.Max(0, value);
                if (_extendedButtonCount == value) return;
                _extendedButtonCount = value;
                if (_buttonStyle == MacroButtonStyle.Numbered)
                    foreach (var cell in Cells)
                        cell.RefreshButtonStyle();
            }
        }

        private string _extendedProfileId;

        /// <summary>The Extended slot's HIDMaestro profile slug, stamped by
        /// the owning PadViewModel beside ButtonStyle (#215). Re-letters
        /// the numbered picker on Switch Pro profiles; the 1-based value
        /// space is untouched.</summary>
        public string RawProfileId
        {
            get => _extendedProfileId;
            set
            {
                if (string.Equals(_extendedProfileId, value, StringComparison.Ordinal)) return;
                _extendedProfileId = value;
                if (_buttonStyle == MacroButtonStyle.Numbered)
                    foreach (var cell in Cells)
                        cell.RefreshButtonStyle();
            }
        }

        /// <summary>Re-raises every localized computed property after a
        /// language change. The lists themselves were already rebuilt by
        /// the static handler; SelectedHost must re-raise too because the
        /// rebuild replaced the option INSTANCES and the host combo binds
        /// SelectedItem by reference.</summary>
        private void OnCultureChanged()
        {
            // Rebuild-before-raise, with no reliance on handler order.
            EnsureOptionsCultureCurrent();
            // Every replaced list needs its selected value re-raised right
            // after it, the rule the layer-dependent raise already states: the
            // rebuild hands the combo brand-new option instances, a selector
            // drops its selection when its items are replaced, and only a
            // re-raise makes the picker re-resolve the preserved value instead
            // of rendering blank over it. Kind and host half were the two lists
            // rebuilt here without it.
            OnPropertyChanged(nameof(KindOptions));
            OnPropertyChanged(nameof(KindIndex));
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(HostOptions));
            OnPropertyChanged(nameof(HostHalfOptions));
            OnPropertyChanged(nameof(HostHalfIndex));
            OnPropertyChanged(nameof(FireOptions));
            OnPropertyChanged(nameof(FireTypeIndex));
            OnPropertyChanged(nameof(SelectedHost));
            OnPropertyChanged(nameof(SelectedFireDescription));
            OnPropertyChanged(nameof(HostInputLabel));
            OnPropertyChanged(nameof(HostInputTip));
            OnPropertyChanged(nameof(HostInputCaption));
            OnPropertyChanged(nameof(HostResetTip));
            RaiseRecordTexts();
            RefreshLayerChoices();
            RefreshInputChoices();
            foreach (var cell in Cells)
                cell.RefreshCulture();
            OnPropertyChanged(nameof(KeyboardLayoutOptions));
            OnPropertyChanged(nameof(KeyboardLayoutIndex));
            OnPropertyChanged(nameof(OpenPressOptions));
            OnPropertyChanged(nameof(OpenPressIndex));
            OnPropertyChanged(nameof(OpenPressMsLabel));
            OnPropertyChanged(nameof(KeyboardLayoutDescription));
            OnPropertyChanged(nameof(MapAllText));
            RefreshTypesThrough();
            // The rows carry their labels, so they are made again in the new
            // language.
            RebuildKeyboardControls();
            RaiseOpenerDependents();
        }

        private void OnEdited()
        {
            Changed?.Invoke();
        }

        public string Name
        {
            get => Entry.Name;
            set
            {
                if (Entry.Name == value) return;
                Entry.Name = value ?? "";
                OnPropertyChanged();
                OnEdited();
            }
        }

        public bool Enabled
        {
            get => Entry.Enabled;
            set
            {
                if (Entry.Enabled == value) return;
                if (RuntimeEdit != null)
                {
                    if (!RuntimeEdit(() => Entry.Enabled = value))
                    {
                        OnPropertyChanged();
                        return;
                    }
                }
                else Entry.Enabled = value;
                OnPropertyChanged();
                OnEdited();
                StructureChanged?.Invoke();
            }
        }

        public bool IsRadial => Entry.Kind == MenuKind.Radial;

        /// <summary>True for a Touch Grid menu, the only kind the web
        /// controller's Web Menus layout shows (#471).</summary>
        public bool IsGrid => Entry.Kind == MenuKind.Grid;

        /// <summary>The Show on Web Controller row: shown on a Touch Grid, and
        /// while the flag is set on any menu, so a radial menu that keeps it
        /// from an earlier Touch Grid life can still clear it (the layer-hold
        /// row's rule).</summary>
        public bool ShowWebControllerRow => IsGrid || Entry.ShowOnWebController;

        /// <summary>The menu's style in words, which the slot's list of
        /// menus shows at the end of its item.</summary>
        public string KindLabel
        {
            get
            {
                int kind = KindIndex;
                foreach (var option in KindOptions)
                    if (option.Value == kind) return option.Label;
                return string.Empty;
            }
        }

        /// <summary>0 = Radial, 1 = Grid, 2 = Keyboard, 3 = Hotbar (combo index
        /// = enum value). A Selector losing its items pushes -1, which is no
        /// edit.</summary>
        public int KindIndex
        {
            get => (int)Entry.Kind;
            set
            {
                if (value < 0) return;
                var kind = value switch
                {
                    1 => MenuKind.Grid,
                    2 => MenuKind.Keyboard,
                    3 => MenuKind.Hotbar,
                    _ => MenuKind.Radial,
                };
                if (Entry.Kind == kind) return;
                var was = Entry.Kind;
                Entry.Kind = kind;
                // A touch grid and a hotbar have no center cell. A keyboard
                // reads none, so a ring's stays for when it turns back (#566).
                if (kind is MenuKind.Grid or MenuKind.Hotbar) Entry.HasCenter = false;
                if (was == MenuKind.Keyboard) LeaveKeyboardDefaults();
                if (was == MenuKind.Hotbar) LeaveHotbarDefaults();
                if (kind == MenuKind.Keyboard) ApplyKeyboardDefaults();
                if (kind == MenuKind.Hotbar) ApplyHotbarDefaults();
                OnPropertyChanged();
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(IsRadial));
                OnPropertyChanged(nameof(IsGrid));
                OnPropertyChanged(nameof(ShowWebControllerRow));
                OnPropertyChanged(nameof(IsButtonPairGrid));
                OnPropertyChanged(nameof(FireOptions));
                OnPropertyChanged(nameof(FireTypeIndex));
                OnPropertyChanged(nameof(SelectedFireDescription));
                RebuildCells();
                RaiseKeyboardDependents();
                RaiseHotbarDependents();
                OnEdited();
                StructureChanged?.Invoke();
            }
        }

        // ── Layer gate and stay-open (#413, discussion #409) ─────
        // The field, its persistence and the runtime gate all existed;
        // only the editor did not. Copies MacroItem.LayerMask's shape,
        // including its null-write defense.

        /// <summary>Shift layer this menu is gated to. Empty and "Base" are
        /// the same branch at the runtime (a Base menu stays live under an
        /// overlaying layer), and both authored spellings are preserved as
        /// written so a loaded "Base" never turns into "" behind the user's
        /// back. A null write is a picker artifact (the Selector coercing a
        /// vanished item to null), never a user choice, and is ignored.
        /// Clearing the gate also clears the stay-open flag, which has
        /// nothing to hold without a real layer.</summary>
        public string LayerMask
        {
            get => Entry.LayerMask ?? "";
            set
            {
                if (value == null) return;
                if (string.Equals(Entry.LayerMask ?? "", value, StringComparison.Ordinal)) return;
                Entry.LayerMask = value;
                if (!HasNamedLayer && Entry.LayerHoldsOpen)
                    Entry.LayerHoldsOpen = false;
                RefreshLayerChoices();
                OnPropertyChanged();
                RaiseLayerDependents();
                OnEdited();
            }
        }

        /// <summary>True when the menu carries any scope, "Base" included:
        /// the macro editor's visibility predicate.</summary>
        public bool HasLayerScope => !string.IsNullOrEmpty(Entry.LayerMask);

        /// <summary>True when the mask names a real layer, the only shape
        /// that can hold a menu open.</summary>
        public bool HasNamedLayer => HasLayerScope && Entry.LayerMask != "Base";

        /// <summary>The Layer row shows for any scoped menu, and for a menu
        /// whose stay-open flag is set even with no layer (a loaded file can
        /// carry that), so an unrepresentable state is always visible and
        /// clearable rather than silently gating.</summary>
        public bool ShowsLayerRow => HasLayerScope || Entry.LayerHoldsOpen;

        /// <summary>The stay-open checkbox shows once a real layer is chosen,
        /// and stays visible while the flag is set so a malformed loaded
        /// configuration can be reset. A hotbar has no use for it.</summary>
        public bool ShowLayerHold => (HasNamedLayer && !IsHotbar) || Entry.LayerHoldsOpen;

        /// <summary>Stay-open mode: the layer holds the menu open and the
        /// surface only steers. Accepts false always and true only with a
        /// real layer, the same rule the runtime applies.</summary>
        public bool LayerHoldsOpen
        {
            get => Entry.LayerHoldsOpen;
            set
            {
                if (value && !HasNamedLayer) return;
                if (Entry.LayerHoldsOpen == value) return;
                Entry.LayerHoldsOpen = value;
                OnPropertyChanged();
                RaiseLayerDependents();
                OnEdited();
            }
        }

        /// <summary>What the runtime does with the flag: the menu stays open
        /// on a named layer only, and a hotbar never stays open on its layer,
        /// since its own Show or Hide control shows the bar.</summary>
        public bool EffectiveLayerHoldsOpen => Entry.LayerHoldsOpen && HasNamedLayer && !IsHotbar;

        private void RaiseLayerDependents()
        {
            OnPropertyChanged(nameof(HasLayerScope));
            OnPropertyChanged(nameof(HasNamedLayer));
            OnPropertyChanged(nameof(ShowsLayerRow));
            OnPropertyChanged(nameof(ShowLayerHold));
            OnPropertyChanged(nameof(LayerHoldsOpen));
            OnPropertyChanged(nameof(EffectiveLayerHoldsOpen));
            // FireOptions swaps to a different list instance, and WPF drops a
            // Selector's selection when its items are replaced. Re-raising
            // FireTypeIndex right after makes the picker re-resolve the
            // preserved enum instead of showing blank over it.
            OnPropertyChanged(nameof(FireOptions));
            OnPropertyChanged(nameof(FireTypeIndex));
            OnPropertyChanged(nameof(SelectedFireDescription));
            OnPropertyChanged(nameof(HostInputLabel));
            OnPropertyChanged(nameof(HostInputTip));
            OnPropertyChanged(nameof(HostInputCaption));
            // The line under an empty Opens With says when the layer holds the
            // menu open (#630).
            _openRow?.RaiseSubtitle();
        }

        public RelayCommand ResetLayerCommand => _resetLayer ??= new RelayCommand(() =>
        {
            LayerMask = "";
            // The setter above already dropped the flag for a real layer
            // going away. A malformed file can carry the flag with an
            // already-empty mask, which the setter's no-change return would
            // leave in place, so clear it explicitly too.
            LayerHoldsOpen = false;
            if (Entry.LayerHoldsOpen)
            {
                Entry.LayerHoldsOpen = false;
                RaiseLayerDependents();
                OnEdited();
            }
        });
        private RelayCommand _resetLayer;

        public RelayCommand ResetLayerHoldsOpenCommand => _resetLayerHold ??= new RelayCommand(() =>
        {
            if (!Entry.LayerHoldsOpen) return;
            Entry.LayerHoldsOpen = false;
            RaiseLayerDependents();
            OnEdited();
        });
        private RelayCommand _resetLayerHold;

        /// <summary>This menu's layer picker items: the slot's layer choices
        /// (Any Layer, Base, every named layer, every cycle stop) plus, when
        /// the authored mask is not among them, a marked entry carrying it,
        /// so the selection never lies about a mask that arrived by import
        /// or was renamed away. Reconciled IN PLACE by mask, never
        /// Clear()ed: clearing drops the Selector's SelectedItem and a
        /// same-value re-push does not re-resolve it, which blanked the
        /// macro picker over intact data once already.</summary>
        public ObservableCollection<ShiftLayerInfo> LayerChoices { get; } = new();

        /// <summary>Supplies the slot's shared layer choices, wired by the
        /// owning PadViewModel. Null (tests) seeds Any Layer and Base.</summary>
        internal Func<IEnumerable<ShiftLayerInfo>> LayerChoicesProvider;

        private int _layerChoicesVersion;
        /// <summary>Bumped after every reconcile so the width behavior
        /// remeasures a collection whose identity never changes.</summary>
        public int LayerChoicesVersion => _layerChoicesVersion;

        internal void RefreshLayerChoices()
        {
            var desired = new List<(string Mask, string Name, string Color)>();
            var provided = LayerChoicesProvider?.Invoke();
            if (provided != null)
            {
                foreach (var c in provided)
                {
                    if (c == null) continue;
                    string m = c.LayerMask ?? "";
                    bool dup = false;
                    foreach (var d in desired)
                        if (string.Equals(d.Mask, m, StringComparison.Ordinal)) { dup = true; break; }
                    if (!dup) desired.Add((m, c.LayerName ?? m, c.Color ?? ""));
                }
            }
            else
            {
                desired.Add(("", Strings.Instance.Macro_Layer_Any, ""));
                desired.Add(("Base", "Base", ""));
            }

            string cur = Entry.LayerMask ?? "";
            if (cur.Length > 0)
            {
                bool present = false;
                foreach (var d in desired)
                    if (string.Equals(d.Mask, cur, StringComparison.Ordinal)) { present = true; break; }
                if (!present)
                    desired.Add((cur, string.Format(Strings.Instance.Menu_Layer_Missing_Format, cur), ""));
            }

            // Reconcile by index, reusing the instance at each position when
            // its mask matches, moving an existing instance into place when
            // the order changed, inserting only genuine additions, and
            // trimming only the tail. PadViewModel.RebuildLayerTabs does the
            // same dance for the macro picker and for the same reason.
            for (int i = 0; i < desired.Count; i++)
            {
                var (mask, name, color) = desired[i];
                if (i < LayerChoices.Count)
                {
                    var slot = LayerChoices[i];
                    if (string.Equals(slot.LayerMask, mask, StringComparison.Ordinal))
                    {
                        slot.LayerName = name;
                        slot.Color = color;
                        continue;
                    }
                    int found = -1;
                    for (int k = i + 1; k < LayerChoices.Count; k++)
                        if (string.Equals(LayerChoices[k].LayerMask, mask, StringComparison.Ordinal))
                        { found = k; break; }
                    if (found >= 0)
                    {
                        LayerChoices.Move(found, i);
                        LayerChoices[i].LayerName = name;
                        LayerChoices[i].Color = color;
                        continue;
                    }
                    LayerChoices.Insert(i, new ShiftLayerInfo { LayerMask = mask, LayerName = name, Color = color });
                    continue;
                }
                LayerChoices.Add(new ShiftLayerInfo { LayerMask = mask, LayerName = name, Color = color });
            }
            // Retarget the picker BEFORE the tail trim removes the entry it
            // may still be selecting (a rename retags Entry.LayerMask and the
            // old mask's entry is now obsolete). Removing a selected item
            // first would push a null write and leave the picker blank.
            OnPropertyChanged(nameof(LayerMask));
            while (LayerChoices.Count > desired.Count)
                LayerChoices.RemoveAt(LayerChoices.Count - 1);

            _layerChoicesVersion++;
            OnPropertyChanged(nameof(LayerChoicesVersion));
            // A direct model retag (a layer rename rewrites Entry.LayerMask
            // in place) lands here too, so the picker re-reads the mask.
            OnPropertyChanged(nameof(LayerMask));
            RaiseLayerDependents();
        }

        /// <summary>Button-pair GRID hosts (D-pad / diamond hotbars) step and
        /// pulse on their own, independent of Fire Mode, so the fire caption
        /// says so instead of describing a mode that does not apply.</summary>
        public bool IsButtonPairGrid
        {
            get
            {
                if (Entry.Kind != MenuKind.Grid) return false;
                string host = (Entry.HostDescriptor ?? "").Trim();
                return host.Equals("Gamepad DPad", StringComparison.Ordinal)
                    || host.Equals("Gamepad Diamond", StringComparison.Ordinal);
            }
        }

        /// <summary>A Radial Ring or a Touch Grid: the styles Opens With opens
        /// and Steer With steers (#603).</summary>
        public bool IsRingOrGrid => Entry.Kind is MenuKind.Radial or MenuKind.Grid;

        /// <summary>The host row's label. A Radial Ring and a Touch Grid read
        /// "Steer With" (#603): their Opens With opens them, a layer that holds
        /// them open does (#413), or, while both are unset, the host does, as
        /// the line under Opens With says. A hotbar's host fills its empty
        /// controls with its directions and reads "Opens With". A keyboard
        /// shows no host row.</summary>
        public string HostInputLabel => IsRingOrGrid
            ? Strings.Instance.Menu_Host_SteerWith
            : Strings.Instance.Menu_HostInput;

        /// <summary>The host row's reset, named as its row is (#603).</summary>
        public string HostResetTip => IsRingOrGrid
            ? Strings.Instance.Menu_Reset_SteerWith
            : Strings.Instance.Menu_Reset_HostInput;

        public string HostInputTip => EffectiveLayerHoldsOpen
            ? Strings.Instance.Menu_Host_SteerWith_Tip
            : IsRingOrGrid
                ? Strings.Instance.Menu_Host_SteerWith_OpenerTip
                : Strings.Instance.Menu_HostInput_Tip;

        /// <summary>The second half of that tooltip. It says that the layer opens
        /// the menu where the layer does, and not another menu whose cells lead
        /// to this one (#630).</summary>
        public string HostInputCaption => EffectiveLayerHoldsOpen && CellOpenerName() == null
            ? Strings.Instance.Menu_Host_SteerWith_Caption
            : Strings.Instance.Menu_HostInput_Caption;

        // NOTE: the option lists below are instance accessors over static
        // backing fields on purpose. WPF's {Binding X} resolves against
        // the DataContext INSTANCE and never finds static properties, so
        // a static-only list binds silently empty. The backings are NOT
        // readonly: they capture localized labels, so
        // EnsureOptionsCultureCurrent rebuilds them whenever the stamped
        // LCID moved, called from the ctor and every culture-sensitive
        // consumer path (a readonly one-shot capture shipped stale
        // dropdowns after a live language switch, owner report 2026-07-16).
        private static IReadOnlyList<MenuIntOption> KindOptionsBacking = BuildKindOptions();

        private static IReadOnlyList<MenuIntOption> BuildKindOptions() => new[]
        {
            new MenuIntOption { Value = 0, Label = Strings.Instance.Menu_Style_Radial },
            new MenuIntOption { Value = 1, Label = Strings.Instance.Menu_Style_Grid },
            new MenuIntOption { Value = 2, Label = Strings.Instance.Menu_Style_Keyboard },
            new MenuIntOption { Value = 3, Label = Strings.Instance.Menu_Style_Hotbar },
        };

        public IReadOnlyList<MenuIntOption> KindOptions => KindOptionsBacking;

        // ── Opener surface (the PHYSICAL controller side) ────────

        /// <summary>Pickable openers: the full device-agnostic grammar,
        /// always. Mirrors the mapping picker's "(Any device)" convention
        /// (MappingDisplayResolver.BuildDeviceAgnosticChoices): two sticks,
        /// the D-pad and the face buttons, touchpads 0 and 1 (everything the
        /// Workshop translator emits for real hardware), and Custom Axes. Never gated on assignment or
        /// online state: imported profiles land on slots with nothing
        /// assigned yet, and the menu must be fully editable before any
        /// device exists. An authored descriptor outside the grammar
        /// (hand-edited XML, a typeless config's center_trackpad third
        /// pad) is still listed so the selection never silently lies.</summary>
        public IReadOnlyList<MenuHostOption> HostOptions => HostOptionsFor(Entry.HostDescriptor);

        /// <summary>The opener list with <paramref name="current"/> listed:
        /// the two sticks, the D-pad and the face buttons (the button-pair
        /// hosts the runtime has run since translator v25, #566), two
        /// touchpads and Custom Axes.</summary>
        internal IReadOnlyList<MenuHostOption> HostOptionsFor(string current)
        {
            var s = Strings.Instance;
            var list = new List<MenuHostOption>(8)
            {
                new MenuHostOption { Descriptor = "Gamepad LeftStick", Label = s.Menu_Host_LeftStick },
                new MenuHostOption { Descriptor = "Gamepad RightStick", Label = s.Menu_Host_RightStick },
                new MenuHostOption { Descriptor = "Gamepad DPad", Label = s.Menu_Host_DPad },
                new MenuHostOption { Descriptor = "Gamepad Diamond", Label = s.Menu_Host_FaceButtons },
            };
            for (int n = 0; n < 2; n++)
                list.Add(new MenuHostOption
                {
                    Descriptor = $"Touchpad {n}",
                    Label = string.Format(s.Menu_Host_Touchpad_Format, n + 1),
                    IsTouchpad = true,
                });
            // Custom Axes: exists precisely for devices the named
            // surfaces cannot describe (joysticks, wheels, anything
            // not detected as a gamepad).
            list.Add(new MenuHostOption { Descriptor = "Custom", Label = s.Menu_Host_Custom });
            bool found = false;
            foreach (var o in list)
                if (string.Equals(o.Descriptor, current, StringComparison.Ordinal))
                { found = true; break; }
            if (!found && !string.IsNullOrEmpty(current))
            {
                bool touch = current.StartsWith("Touchpad ", StringComparison.Ordinal);
                string label = current;
                var parts = current.Split(' ');
                if (touch && parts.Length == 2 && int.TryParse(parts[1], out int pad) && pad >= 0)
                    label = string.Format(s.Menu_Host_Touchpad_Format, pad + 1);
                list.Add(new MenuHostOption
                {
                    Descriptor = current,
                    Label = label,
                    IsTouchpad = touch,
                });
            }
            return list;
        }

        /// <summary>Re-raises the opener list and selection after a direct
        /// Entry.HostDescriptor mutation (record fold, reset) or a culture
        /// change rebuilds the labels.</summary>
        internal void RefreshHostOptions()
        {
            OnPropertyChanged(nameof(HostOptions));
            OnPropertyChanged(nameof(SelectedHost));
            OnPropertyChanged(nameof(HostIsTouchpad));
            OnPropertyChanged(nameof(ShowsHostHalfRow));
            OnPropertyChanged(nameof(IsCustomHost)); OnPropertyChanged(nameof(ShowsCustomAxesRows));
            // The fire caption follows the host: a hotbar's D-pad host says
            // Fire Mode does not apply, a recorded axis host says it does.
            OnPropertyChanged(nameof(IsButtonPairGrid));
            OnPropertyChanged(nameof(SelectedFireDescription));
            // The line under an empty Opens With names the host (#603).
            _openRow?.RaiseSubtitle();
        }

        public MenuHostOption SelectedHost
        {
            get
            {
                var options = HostOptions;
                foreach (var h in options)
                    if (h.Descriptor == Entry.HostDescriptor) return h;
                return options[0];
            }
            set
            {
                if (value == null || Entry.HostDescriptor == value.Descriptor) return;
                StopRecording(MenuRecordTarget.Host);
                Entry.HostDescriptor = value.Descriptor;
                if (!value.IsTouchpad) Entry.HostHalf = 0;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HostIsTouchpad));
                OnPropertyChanged(nameof(ShowsHostHalfRow));
                OnPropertyChanged(nameof(HostHalfIndex));
                OnPropertyChanged(nameof(IsCustomHost)); OnPropertyChanged(nameof(ShowsCustomAxesRows));
                OnPropertyChanged(nameof(IsButtonPairGrid));
                OnPropertyChanged(nameof(SelectedFireDescription));
                _openRow?.RaiseSubtitle();
                RefreshInputChoices();
                OnEdited();
            }
        }

        public bool HostIsTouchpad => SelectedHost.IsTouchpad;

        private static IReadOnlyList<MenuIntOption> HostHalfOptionsBacking = BuildHostHalfOptions();

        private static IReadOnlyList<MenuIntOption> BuildHostHalfOptions() => new[]
        {
            new MenuIntOption { Value = 0, Label = Strings.Instance.Menu_Half_Whole },
            new MenuIntOption { Value = 1, Label = Strings.Instance.Menu_Half_Left },
            new MenuIntOption { Value = 2, Label = Strings.Instance.Menu_Half_Right },
        };

        public IReadOnlyList<MenuIntOption> HostHalfOptions => HostHalfOptionsBacking;

        public int HostHalfIndex
        {
            get => Math.Clamp(Entry.HostHalf, 0, 2);
            set { if (Entry.HostHalf != value) { Entry.HostHalf = Math.Clamp(value, 0, 2); OnPropertyChanged(); OnEdited(); } }
        }

        /// <summary>Folds a freeform-recorded descriptor onto a host
        /// choice: stick axis / click reads pick the stick, touchpad
        /// family reads pick the pad. Returns false when the recorded
        /// input has no host surface (buttons, gyro, keys).</summary>
        public bool TryApplyRecordedHost(string descriptor)
        {
            string host = FoldHost(descriptor, out string customAxis);
            if (host == null) return false;
            if (customAxis != null)
            {
                // A flight stick, wheel, or throttle axis has no gamepad
                // stick to fold onto: it becomes a Custom Axes opener with
                // the recorded axis as Steer X.
                Entry.HostDescriptor = "Custom";
                Entry.CustomXDescriptor = customAxis;
                RefreshHostOptions();
                OnPropertyChanged(nameof(IsCustomHost)); OnPropertyChanged(nameof(ShowsCustomAxesRows));
                RaiseCustomInput(MenuRecordTarget.CustomX);
                RaiseCustomInput(MenuRecordTarget.Click);
                OnEdited();
                return true;
            }
            foreach (var h in HostOptions)
            {
                if (h.Descriptor == host)
                {
                    SelectedHost = h;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The host a recorded input folds onto: a stick axis or
        /// click picks the stick, a touchpad read the pad, a D-pad press the
        /// D-pad and a face button the four face buttons (the button-pair
        /// hosts, #566). Any other axis picks Custom Axes with the axis in
        /// <paramref name="customAxis"/>. Null when the input has no surface
        /// to steer with (gyro, keys).</summary>
        private static string FoldHost(string descriptor, out string customAxis)
        {
            customAxis = null;
            string d = (descriptor ?? "").Trim();
            if (d.Length == 0) return null;
            string canonical = PadForge.Engine.Common.Mapping.SourceCoercion.ResolveGamepadAlias(d) ?? d;
            if (d.Contains("LeftStick", StringComparison.OrdinalIgnoreCase)
                || canonical is "Axis 0" or "Axis 1")
                return "Gamepad LeftStick";
            if (d.Contains("RightStick", StringComparison.OrdinalIgnoreCase)
                || canonical is "Axis 3" or "Axis 4")
                return "Gamepad RightStick";
            if (d.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                var parts = d.Split(' ');
                return parts.Length >= 2 && int.TryParse(parts[1], out int pad) && pad >= 0 && pad <= 2
                    ? $"Touchpad {pad}" : null;
            }
            if (canonical.StartsWith("POV 0 ", StringComparison.Ordinal)) return "Gamepad DPad";
            if (canonical is "Button 0" or "Button 1" or "Button 2" or "Button 3") return "Gamepad Diamond";
            if (IsAnalogDescriptor(canonical))
            {
                customAxis = canonical;
                return "Custom";
            }
            return null;
        }

        /// <summary>Applies a freeform-recorded descriptor to the given
        /// record target. Custom steer slots accept analog descriptors,
        /// the Click slot accepts button-family ones.</summary>
        public bool TryApplyRecorded(MenuRecordTarget target, string descriptor)
        {
            string d = (descriptor ?? "").Trim();
            if (d.Length == 0) return false;
            string canonical = PadForge.Engine.Common.Mapping.SourceCoercion.ResolveGamepadAlias(d) ?? d;

            switch (target)
            {
                case MenuRecordTarget.Host:
                    return TryApplyRecordedHost(descriptor);

                case MenuRecordTarget.CustomX:
                case MenuRecordTarget.CustomY:
                    if (!IsAnalogDescriptor(canonical)) return false;
                    if (target == MenuRecordTarget.CustomX) Entry.CustomXDescriptor = canonical;
                    else Entry.CustomYDescriptor = canonical;
                    RaiseCustomInput(target);
                    OnEdited();
                    return true;

                case MenuRecordTarget.Click:
                    if (IsAnalogDescriptor(canonical)) return false;
                    Entry.ClickDescriptor = canonical;
                    RaiseCustomInput(MenuRecordTarget.Click);
                    OnEdited();
                    return true;

                case MenuRecordTarget.HotbarPrevious:
                case MenuRecordTarget.HotbarNext:
                case MenuRecordTarget.HotbarFire:
                    // A hotbar control is pressed or not, as Click Input is.
                    if (IsAnalogDescriptor(canonical)) return false;
                    WriteHotbarDescriptor(target, canonical);
                    RaiseCustomInput(target);
                    OnEdited();
                    return true;
            }
            return false;
        }

        private static bool IsAnalogDescriptor(string canonical)
            => canonical.StartsWith("Axis ", StringComparison.Ordinal)
            || canonical.StartsWith("Slider ", StringComparison.Ordinal)
            || canonical.StartsWith("IAxis ", StringComparison.Ordinal)
            || canonical.StartsWith("HAxis ", StringComparison.Ordinal)
            || canonical.StartsWith("IHAxis ", StringComparison.Ordinal);

        /// <summary>Friendly-name lookup for a recorded raw descriptor,
        /// supplied by PadViewModel from the slot's picker choices. Null
        /// (tests) shows the raw descriptor.</summary>
        internal Func<string, string> DescriptorDisplayProvider;

        private string DisplayFor(string descriptor)
            => string.IsNullOrEmpty(descriptor)
                ? Strings.Instance.Menu_NotRecorded
                : DescriptorDisplayProvider?.Invoke(descriptor) ?? descriptor;

        public bool IsCustomHost =>
            string.Equals(Entry.HostDescriptor, "Custom", StringComparison.Ordinal);

        /// <summary>The slot's pickable inputs (the mapping picker's
        /// cross-device list), supplied by PadViewModel. Null (tests)
        /// offers only the sentinel and the authored value.</summary>
        internal Func<IEnumerable<InputChoice>> InputChoicesProvider;

        /// <summary>(menuId, cellIndex) -> whether a Mappings row source
        /// or macro trigger on this slot reads "Menu {menuId} Item
        /// {cellIndex}". Supplied by PadViewModel; null (tests) means
        /// never. Cells consult it so an imported, row-bound cell shows
        /// a marked entry instead of a lying "None".</summary>
        internal Func<int, int, bool> RowBoundProvider;

        /// <summary>#390 macro cells: the slot's macro names for the cell
        /// editor's Macro picker, wired by the owning PadViewModel from
        /// its live macro collection. Null or empty = the slot has no
        /// macros, and the Macro binding kind is not offered fresh (a
        /// cell already carrying a name keeps its marked entry, the
        /// never-lie convention).</summary>
        internal Func<System.Collections.Generic.IReadOnlyList<string>> MacroNamesProvider;

        /// <summary>#630 Open Menu cells: the slot's menus, live, for the cell
        /// editor's Menu picker and for the line under an empty Opens With.
        /// Wired by the owning PadViewModel. Null (tests) offers no menu.</summary>
        internal Func<IReadOnlyList<MenuDefinitionEntry>> MenusProvider;

        /// <summary>Raised after a structural edit (kind, cell count,
        /// center cell, enabled) that changes which "Menu N Item K"
        /// descriptors exist, so the owner can refresh the slot's input
        /// pickers. Label / name typing must NOT raise it.</summary>
        internal Action StructureChanged;

        /// <summary>Builds a Custom-steer / Click dropdown: the slot's
        /// cross-device picker list EXACTLY as the mapping table shows
        /// it (the "(Any device)" abstract group first, then every
        /// assigned device's own group of its mappable items), filtered
        /// by the SAME gate the record path applies: analog families
        /// steer (gamepad axis aliases resolve before the test, so the
        /// abstract stick/trigger entries stay pickable), everything
        /// else clicks. No deduplication and no relabeling: each entry
        /// keeps its device group and its device's naming, so a
        /// non-gamepad's Button 0..N, POV hats, and axes read raw while
        /// a gamepad's read by its object names. The authored value
        /// always gets an "(Any device)" entry when no group lists it,
        /// so the selection never silently lies.</summary>
        private List<InputChoice> BuildInputChoices(bool analog, string current)
        {
            var list = new List<InputChoice>();
            string cur = (current ?? "").Trim();
            bool found = false;
            var provided = InputChoicesProvider?.Invoke();
            if (provided != null)
            {
                foreach (var c in provided)
                {
                    if (c == null || string.IsNullOrEmpty(c.Descriptor)) continue;
                    // A menu reading its own items back would feed itself.
                    if (c.Descriptor.StartsWith("Menu ", StringComparison.Ordinal)) continue;
                    string canonical = PadForge.Engine.Common.Mapping.SourceCoercion
                        .ResolveGamepadAlias(c.Descriptor) ?? c.Descriptor;
                    if (IsAnalogDescriptor(canonical) != analog) continue;
                    list.Add(c);
                    if (cur.Length > 0 && string.Equals(c.Descriptor, cur, StringComparison.Ordinal))
                        found = true;
                }
            }
            if (cur.Length > 0 && !found)
                list.Add(new InputChoice
                {
                    Descriptor = cur,
                    DisplayName = DisplayFor(cur),
                    DeviceGuid = "",
                    DeviceLabel = Strings.Instance.Mapping_AnyDevice,
                });
            return list;
        }

        /// <summary>Grouped view over a choice list, keyed on DeviceLabel
        /// like <c>PadViewModel.SlotAvailableInputsView</c> so the combo
        /// renders the mapping picker's device-name headers.</summary>
        private static System.ComponentModel.ICollectionView BuildChoicesView(List<InputChoice> items)
        {
            var view = new System.Windows.Data.ListCollectionView(items);
            view.GroupDescriptions.Add(
                new System.Windows.Data.PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
            return view;
        }

        public IReadOnlyList<InputChoice> CustomXChoices
            => BuildInputChoices(analog: true, Entry.CustomXDescriptor);

        public IReadOnlyList<InputChoice> CustomYChoices
            => BuildInputChoices(analog: true, Entry.CustomYDescriptor);

        public IReadOnlyList<InputChoice> ClickChoices
            => BuildInputChoices(analog: false, Entry.ClickDescriptor);

        public System.ComponentModel.ICollectionView CustomXChoicesView
            => BuildChoicesView(BuildInputChoices(analog: true, Entry.CustomXDescriptor));

        public System.ComponentModel.ICollectionView CustomYChoicesView
            => BuildChoicesView(BuildInputChoices(analog: true, Entry.CustomYDescriptor));

        public System.ComponentModel.ICollectionView ClickChoicesView
            => BuildChoicesView(BuildInputChoices(analog: false, Entry.ClickDescriptor));

        /// <summary>Subtitle under a steer / Click combo, mirroring the
        /// mapping and macro pickers: the SELECTED entry's owning-device
        /// label (the first provider match, which is also the instance
        /// the combo displays), or the empty-state text when nothing is
        /// assigned ("(not set)"; the Click row of a named opener reads
        /// "(host default)" because its default click still fires).</summary>
        private string SubtitleFor(string descriptor, string emptyLabel)
        {
            string d = (descriptor ?? "").Trim();
            if (d.Length == 0) return emptyLabel;
            var provided = InputChoicesProvider?.Invoke();
            // Resolve in THIS menu's scope, not by first descriptor hit. Menu
            // inputs carry no device of their own: they are built with an empty
            // identity and the runtime evaluates them on the host device. The
            // old walk named whichever group listed the descriptor first, so a
            // menu pinned to the second controller reported the first one's name
            // under an input the runtime reads on the second.
            if (provided != null)
            {
                string wantGuid = (Entry.DeviceGuid ?? "").ToLowerInvariant();
                InputChoice descriptorOnly = null;
                foreach (var c in provided)
                {
                    if (c == null || !string.Equals(c.Descriptor, d, StringComparison.Ordinal)) continue;
                    descriptorOnly ??= c;
                    if (string.Equals(c.DeviceGuid ?? "", wantGuid, StringComparison.OrdinalIgnoreCase))
                        return c.DeviceLabel;
                }
                if (descriptorOnly != null) return descriptorOnly.DeviceLabel;
            }
            return Strings.Instance.Mapping_AnyDevice;
        }

        public string CustomXSubtitle
            => SubtitleFor(Entry.CustomXDescriptor, Strings.Instance.Menu_NotRecorded);

        public string CustomYSubtitle
            => SubtitleFor(Entry.CustomYDescriptor, Strings.Instance.Menu_NotRecorded);

        public string ClickSubtitle
            => SubtitleFor(Entry.ClickDescriptor,
                IsCustomHost ? Strings.Instance.Menu_NotRecorded : Strings.Instance.Menu_ClickDefault);

        public string CustomXSelected
        {
            get => Entry.CustomXDescriptor ?? "";
            set => SetCustomInput(MenuRecordTarget.CustomX, value);
        }

        public string CustomYSelected
        {
            get => Entry.CustomYDescriptor ?? "";
            set => SetCustomInput(MenuRecordTarget.CustomY, value);
        }

        public string ClickSelected
        {
            get => Entry.ClickDescriptor ?? "";
            set => SetCustomInput(MenuRecordTarget.Click, value);
        }

        /// <summary>True while RaiseCustomInput swaps a combo's grouped
        /// ItemsSource view: the WPF Selector transiently clears its
        /// selection during the swap and the TwoWay SelectedValue binding
        /// writes that clear back through the setter, wiping the value
        /// that triggered the raise (a freshly recorded click vanished
        /// this way). Setter writes are ignored while the flag is up; the
        /// Selected re-raise that follows the swap re-asserts the stored
        /// value against the new view.</summary>
        private bool _raisingInputChoices;

        private void SetCustomInput(MenuRecordTarget target, string value)
        {
            if (_raisingInputChoices) return;
            string v = (value ?? "").Trim();
            if (IsHotbarTarget(target))
            {
                if (!WriteHotbarDescriptor(target, v)) return;
                StopRecording(target);
                RaiseCustomInput(target);
                OnEdited();
                return;
            }
            switch (target)
            {
                case MenuRecordTarget.CustomX:
                    if ((Entry.CustomXDescriptor ?? "") == v) return;
                    Entry.CustomXDescriptor = v;
                    break;
                case MenuRecordTarget.CustomY:
                    if ((Entry.CustomYDescriptor ?? "") == v) return;
                    Entry.CustomYDescriptor = v;
                    break;
                default:
                    if ((Entry.ClickDescriptor ?? "") == v) return;
                    Entry.ClickDescriptor = v;
                    break;
            }
            StopRecording(target);
            RaiseCustomInput(target);
            OnEdited();
        }

        /// <summary>Ends a recording for <paramref name="target"/>. What the
        /// user picked or reset there stays, and the next press no longer
        /// replaces it. The recorder's own result comes after its recording
        /// has ended.</summary>
        private void StopRecording(MenuRecordTarget target)
        {
            if (_recordingTarget == target) Views.PadPage.Recorder?.CancelRecording();
        }

        // The lists' properties are named for their targets: SelectedHost,
        // CustomXSelected.
        void Common.IRecordedInputs.EndRecording(string picker)
        {
            if (Enum.TryParse(picker.Replace("Selected", ""), out MenuRecordTarget target)) StopRecording(target);
        }

        /// <summary>Re-raises one input row's selection, choices (the
        /// never-lie entry may appear or vanish), and display.</summary>
        private void RaiseCustomInput(MenuRecordTarget target)
        {
            _raisingInputChoices = true;
            try
            {
                // View before Selected: the Selected re-read must resolve
                // against the NEW ItemsSource, not the one being replaced.
                if (IsHotbarTarget(target))
                {
                    RaiseHotbarInput(target);
                    return;
                }
                switch (target)
                {
                    case MenuRecordTarget.CustomX:
                        OnPropertyChanged(nameof(CustomXChoices));
                        OnPropertyChanged(nameof(CustomXChoicesView));
                        OnPropertyChanged(nameof(CustomXSelected));
                        OnPropertyChanged(nameof(CustomXSubtitle));
                        break;
                    case MenuRecordTarget.CustomY:
                        OnPropertyChanged(nameof(CustomYChoices));
                        OnPropertyChanged(nameof(CustomYChoicesView));
                        OnPropertyChanged(nameof(CustomYSelected));
                        OnPropertyChanged(nameof(CustomYSubtitle));
                        break;
                    default:
                        OnPropertyChanged(nameof(ClickChoices));
                        OnPropertyChanged(nameof(ClickChoicesView));
                        OnPropertyChanged(nameof(ClickSelected));
                        OnPropertyChanged(nameof(ClickSubtitle));
                        break;
                }
            }
            finally
            {
                _raisingInputChoices = false;
            }
        }

        /// <summary>Re-raises the three input dropdowns after the slot's
        /// picker list repopulates (device assignment changes) or the
        /// culture moves. Labels come from the live picker, so both
        /// events can relabel every entry.</summary>
        internal void RefreshInputChoices()
        {
            RaiseCustomInput(MenuRecordTarget.CustomX);
            RaiseCustomInput(MenuRecordTarget.CustomY);
            RaiseCustomInput(MenuRecordTarget.Click);
            RaiseHotbarControls();
            // The keyboard rows' lists come from the same picker.
            OpenRow.Refresh();
            foreach (var row in KeyboardControlRows) row.Refresh();
        }

        public RelayCommand ResetClickCommand => _resetClick ??= new RelayCommand(
            () => SetCustomInput(MenuRecordTarget.Click, ""));
        private RelayCommand _resetClick;

        public RelayCommand ResetCustomXCommand => _resetCustomX ??= new RelayCommand(
            () => SetCustomInput(MenuRecordTarget.CustomX, ""));
        private RelayCommand _resetCustomX;

        public RelayCommand ResetCustomYCommand => _resetCustomY ??= new RelayCommand(
            () => SetCustomInput(MenuRecordTarget.CustomY, ""));
        private RelayCommand _resetCustomY;

        /// <summary>Aims the NEXT record at the given target without
        /// arming the glyphs (the window's recorder handler arms).</summary>
        public void PrepareRecord(MenuRecordTarget target) => PendingRecordTarget = target;

        // ── Record plumbing (one freeform recorder, four targets) ──

        private MenuRecordTarget? _recordingTarget;

        /// <summary>The target the armed record button points at. The
        /// recorder callback routes the captured descriptor through
        /// <see cref="TryApplyRecorded"/> with this value.</summary>
        public MenuRecordTarget PendingRecordTarget { get; private set; } = MenuRecordTarget.Host;

        /// <summary>True while ANY record target is armed. The legacy
        /// setter shape stays for the recorder callback: writing false
        /// ends whatever recording was active.</summary>
        public bool HostRecording
        {
            get => _recordingTarget != null;
            set
            {
                if (!value) RecordingTarget = null;
                else if (_recordingTarget == null) RecordingTarget = MenuRecordTarget.Host;
            }
        }

        private MenuRecordTarget? RecordingTarget
        {
            get => _recordingTarget;
            set
            {
                if (_recordingTarget == value) return;
                _recordingTarget = value;
                OnPropertyChanged(nameof(HostRecording));
                OnPropertyChanged(nameof(HostRecordIcon));
                OnPropertyChanged(nameof(CustomXRecordIcon));
                OnPropertyChanged(nameof(CustomYRecordIcon));
                OnPropertyChanged(nameof(ClickRecordIcon));
                RaiseRecordTexts();
            }
        }

        private void RaiseRecordTexts()
        {
            OnPropertyChanged(nameof(HostRecordText));
            OnPropertyChanged(nameof(CustomXRecordText));
            OnPropertyChanged(nameof(CustomYRecordText));
            OnPropertyChanged(nameof(ClickRecordText));
            RaiseHotbarRecordGlyphs();
        }

        internal void BeginRecord(MenuRecordTarget target)
        {
            PendingRecordTarget = target;
            RecordingTarget = target;
        }

        /// <summary>Runs <paramref name="start"/>, which starts the recorder
        /// and says whether it runs, and arms <paramref name="target"/> only
        /// then. The start cancels any recording another record button left
        /// running, and that cancel clears every menu's Recording state
        /// (MainViewModel.ClearRecordButtons), so the state is set after it.
        /// With no device to record from, nothing is armed.</summary>
        internal bool BeginRecordAfterStart(MenuRecordTarget target, Func<bool> start)
        {
            if (start == null || !start()) return false;
            BeginRecord(target);
            return true;
        }

        /// <summary>Segoe MDL2's Stop and Record glyphs, which every record
        /// button on this tab shows (#566's rows share them).</summary>
        internal static readonly string StopGlyph = ((char)0xE71A).ToString();
        internal static readonly string RecordGlyph = ((char)0xE7C8).ToString();

        private string IconFor(MenuRecordTarget t)
            => _recordingTarget == t ? "" : "";

        /// <summary>Segoe MDL2 glyphs: Stop (E71A) while that target is
        /// recording, Record (E7C8) while idle, mirroring the Aim Engage
        /// record button.</summary>
        public string HostRecordIcon => IconFor(MenuRecordTarget.Host);
        public string CustomXRecordIcon => IconFor(MenuRecordTarget.CustomX);
        public string CustomYRecordIcon => IconFor(MenuRecordTarget.CustomY);
        public string ClickRecordIcon => IconFor(MenuRecordTarget.Click);

        private string TextFor(MenuRecordTarget t)
            => _recordingTarget == t ? Strings.Instance.Common_Recording : Strings.Instance.Common_Record;

        /// <summary>The record buttons' names for screen readers, "Record"
        /// or "Recording" as the glyph shows, the text the Aim Engage record
        /// button's tooltip gives.</summary>
        public string HostRecordText => TextFor(MenuRecordTarget.Host);
        public string CustomXRecordText => TextFor(MenuRecordTarget.CustomX);
        public string CustomYRecordText => TextFor(MenuRecordTarget.CustomY);
        public string ClickRecordText => TextFor(MenuRecordTarget.Click);

        // ── Fire mode / shape ────────────────────────────────────

        private static IReadOnlyList<MenuIntOption> FireOptionsBacking = BuildFireOptions();

        private static IReadOnlyList<MenuIntOption> BuildFireOptions() => new[]
        {
            new MenuIntOption { Value = 0, Label = Strings.Instance.Menu_Fire_Click,
                                Description = Strings.Instance.Menu_Fire_Click_Desc },
            new MenuIntOption { Value = 1, Label = Strings.Instance.Menu_Fire_ClickRelease,
                                Description = Strings.Instance.Menu_Fire_ClickRelease_Desc },
            new MenuIntOption { Value = 2, Label = Strings.Instance.Menu_Fire_TouchRelease,
                                Description = Strings.Instance.Menu_Fire_TouchRelease_Desc },
            new MenuIntOption { Value = 3, Label = Strings.Instance.Menu_Fire_Always,
                                Description = Strings.Instance.Menu_Fire_Always_Desc },
        };

        /// <summary>The same four values and labels with the stay-open
        /// explanations (#413): Touch Release commits on lift or re-center
        /// while the menu stays open, and a resting radial center is live
        /// for the hold-shaped types.</summary>
        private static IReadOnlyList<MenuIntOption> LayerHoldFireOptionsBacking = BuildLayerHoldFireOptions();

        private static IReadOnlyList<MenuIntOption> BuildLayerHoldFireOptions() => new[]
        {
            new MenuIntOption { Value = 0, Label = Strings.Instance.Menu_Fire_Click,
                                Description = Strings.Instance.Menu_Fire_Click_LayerHold_Desc },
            new MenuIntOption { Value = 1, Label = Strings.Instance.Menu_Fire_ClickRelease,
                                Description = Strings.Instance.Menu_Fire_ClickRelease_LayerHold_Desc },
            new MenuIntOption { Value = 2, Label = Strings.Instance.Menu_Fire_TouchRelease,
                                Description = Strings.Instance.Menu_Fire_TouchRelease_LayerHold_Desc },
            new MenuIntOption { Value = 3, Label = Strings.Instance.Menu_Fire_Always,
                                Description = Strings.Instance.Menu_Fire_Always_LayerHold_Desc },
        };

        public IReadOnlyList<MenuIntOption> FireOptions =>
            IsHotbar ? HotbarFireOptionsBacking
            : EffectiveLayerHoldsOpen ? LayerHoldFireOptionsBacking : FireOptionsBacking;

        /// <summary>The selected fire mode's explanation, rendered as a
        /// persistent caption under the combo. A tooltip alone was not
        /// enough: "On Click" reads as self-explanatory while actually
        /// requiring a stick / trackpad CLICK, and the one user test we
        /// have (owner, 2026-07-16) walked straight past it. A button-pair
        /// grid host ignores Fire Mode entirely, and says so.</summary>
        public string SelectedFireDescription => IsButtonPairGrid
            ? Strings.Instance.Menu_Fire_ButtonPairGrid_Desc
            : FireOptions[Math.Clamp((int)Entry.FireType, 0, 3)].Description;

        public int FireTypeIndex
        {
            get => (int)Entry.FireType;
            set
            {
                // A Selector losing its items pushes "nothing selected". That
                // is not an edit, and clamping it to 0 would silently turn
                // Touch Release into Click.
                if (value < 0) return;
                var f = (MenuFireType)Math.Clamp(value, 0, 3);
                if (Entry.FireType == f) return;
                Entry.FireType = f;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedFireDescription));
                OnEdited();
            }
        }

        public int CellCount
        {
            get => Entry.CellCount;
            set
            {
                int v = Math.Clamp(value, 1, MaxCells);
                if (Entry.CellCount == v) return;
                Entry.CellCount = v;
                OnPropertyChanged();
                RebuildCells();
                _addCell?.NotifyCanExecuteChanged();
                _removeLastCell?.NotifyCanExecuteChanged();
                OnEdited();
                StructureChanged?.Invoke();
            }
        }

        public bool HasCenter
        {
            get => Entry.HasCenter;
            set
            {
                if (Entry.HasCenter == value) return;
                Entry.HasCenter = value;
                OnPropertyChanged();
                RebuildCells();
                OnEdited();
                StructureChanged?.Invoke();
            }
        }

        public bool ShowLabels
        {
            get => Entry.ShowLabels;
            set { if (Entry.ShowLabels != value) { Entry.ShowLabels = value; OnPropertyChanged(); OnEdited(); } }
        }

        /// <summary>Show this Touch Grid menu on the web controller's Web
        /// Menus layout (#471).</summary>
        public bool ShowOnWebController
        {
            get => Entry.ShowOnWebController;
            set
            {
                if (Entry.ShowOnWebController == value) return;
                Entry.ShowOnWebController = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowWebControllerRow));
                OnEdited();
            }
        }

        public int PosXPercent
        {
            get => Entry.PosXPercent;
            set { int v = Math.Clamp(value, 0, 100); if (Entry.PosXPercent != v) { Entry.PosXPercent = v; OnPropertyChanged(); OnEdited(); } }
        }

        public int PosYPercent
        {
            get => Entry.PosYPercent;
            set { int v = Math.Clamp(value, 0, 100); if (Entry.PosYPercent != v) { Entry.PosYPercent = v; OnPropertyChanged(); OnEdited(); } }
        }

        public int ScalePercent
        {
            get => Entry.ScalePercent;
            set { int v = Math.Clamp(value, 10, 400); if (Entry.ScalePercent != v) { Entry.ScalePercent = v; OnPropertyChanged(); OnEdited(); } }
        }

        public int OpacityPercent
        {
            get => Entry.OpacityPercent;
            set { int v = Math.Clamp(value, 5, 100); if (Entry.OpacityPercent != v) { Entry.OpacityPercent = v; OnPropertyChanged(); OnEdited(); } }
        }

        public int EngageDeadzonePercent
        {
            get => Entry.EngageDeadzonePercent;
            set { int v = Math.Clamp(value, 1, 95); if (Entry.EngageDeadzonePercent != v) { Entry.EngageDeadzonePercent = v; OnPropertyChanged(); OnEdited(); } }
        }

        // ── Per-row resets (canon: every setting row has one) ────

        public RelayCommand ResetHostCommand => _resetHost ??= new RelayCommand(() =>
        {
            // The next press would replace what is reset here.
            StopRecording(MenuRecordTarget.Host);
            StopRecording(MenuRecordTarget.CustomX);
            StopRecording(MenuRecordTarget.CustomY);
            // Write the MODEL default directly, never by list index: a
            // never-lie entry for an out-of-grammar descriptor can extend
            // the list, so positions are not fixed.
            Entry.HostDescriptor = "Gamepad RightStick";
            Entry.HostHalf = 0;
            Entry.CustomXDescriptor = "";
            Entry.CustomYDescriptor = "";
            OnPropertyChanged(nameof(SelectedHost));
            OnPropertyChanged(nameof(HostOptions));
            OnPropertyChanged(nameof(HostIsTouchpad));
            OnPropertyChanged(nameof(ShowsHostHalfRow));
            OnPropertyChanged(nameof(HostHalfIndex));
            OnPropertyChanged(nameof(IsCustomHost)); OnPropertyChanged(nameof(ShowsCustomAxesRows));
            OnPropertyChanged(nameof(IsButtonPairGrid));
            OnPropertyChanged(nameof(SelectedFireDescription));
            RefreshInputChoices();
            OnEdited();
        });
        private RelayCommand _resetHost;

        public RelayCommand ResetFireCommand => _resetFire ??= new RelayCommand(() => FireTypeIndex = 0);
        private RelayCommand _resetFire;

        public RelayCommand ResetStyleCommand => _resetStyle ??= new RelayCommand(() => KindIndex = 0);
        private RelayCommand _resetStyle;

        public RelayCommand ResetHostHalfCommand => _resetHostHalf ??= new RelayCommand(() => HostHalfIndex = 0);
        private RelayCommand _resetHostHalf;

        public RelayCommand ResetGeometryCommand => _resetGeometry ??= new RelayCommand(() =>
        {
            PosXPercent = 50;
            // A keyboard (#566) sits at the bottom by default.
            PosYPercent = IsKeyboard ? KeyboardMenuDefaults.PosYPercent : 50;
            ScalePercent = 100;
            OpacityPercent = 90;
            ShowLabels = true;
        });
        private RelayCommand _resetGeometry;

        /// <summary>Back to the style's default: a quarter push engages a
        /// ring or a grid, half a push moves a keyboard's selection, and a
        /// hotbar takes Steam's own.</summary>
        public RelayCommand ResetDeadzoneCommand => _resetDeadzone ??= new RelayCommand(
            () => EngageDeadzonePercent = DefaultEngageDeadzonePercent);

        /// <summary>The engage deadzone a menu of this style starts with,
        /// the value a switch to the style sets.</summary>
        internal int DefaultEngageDeadzonePercent => IsKeyboard ? KeyboardMenuDefaults.SteerDeadzonePercent
            : IsHotbar ? MenuHotbar.SteamDeadzonePercent
            : 25;
        private RelayCommand _resetDeadzone;

        // ── Cells ────────────────────────────────────────────────

        public ObservableCollection<MenuCellItem> Cells { get; } = new();

        /// <summary>The most cells a ring, a grid or a hotbar has.</summary>
        internal const int MaxCells = 20;

        private MenuCellItem _selectedCell;

        /// <summary>The cell open in the editor's list, or none. It is not
        /// saved: a menu opens with its cells closed.</summary>
        public MenuCellItem SelectedCell
        {
            get => _selectedCell;
            set => SetProperty(ref _selectedCell, value);
        }

        /// <summary>A cell's pencil: opens that cell, and closes it when it
        /// is the open one.</summary>
        public RelayCommand<MenuCellItem> EditCellCommand => _editCell ??= new RelayCommand<MenuCellItem>(
            cell => SelectedCell = ReferenceEquals(cell, _selectedCell) ? null : cell);
        private RelayCommand<MenuCellItem> _editCell;

        /// <summary>Add Cell: one more cell at the end, open. Cells come and
        /// go at the end alone: a cell's number is what a mapping or a macro
        /// names it by ("Menu 1 Item 3"), so no cell changes its number.</summary>
        public RelayCommand AddCellCommand => _addCell ??= new RelayCommand(() =>
        {
            CellCount = Entry.CellCount + 1;
            SelectedCell = Cells.Count > 0 ? Cells[^1] : null;
        }, () => Entry.CellCount < MaxCells);
        private RelayCommand _addCell;

        /// <summary>Remove: the last cell leaves the menu. What it held
        /// stays with the menu out of reach, as a cell past a smaller
        /// shape's reach does (RebuildCells), and comes back with the cell.</summary>
        public RelayCommand RemoveLastCellCommand => _removeLastCell ??= new RelayCommand(
            () => CellCount = Entry.CellCount - 1, () => Entry.CellCount > 1);
        private RelayCommand _removeLastCell;

        /// <summary>Rebuilds the visible cell rows for the current shape:
        /// grid 0..N-1, radial (optional center 0 +) ring 1..N. Existing
        /// item entries keep their data; out-of-range entries are pruned
        /// from the definition so the serialized shape matches the editor.</summary>
        internal void RebuildCells()
        {
            // The open cell stays open across a rebuild, which makes every
            // row anew: the cell of its number, while the shape has one.
            int open = _selectedCell?.Index ?? -1;
            bool openIsCenter = _selectedCell?.IsCenter == true;
            Cells.Clear();
            SelectedCell = null;
            // A keyboard (#566) has no cells. Items a ring or a grid left keep
            // their data, as an out-of-reach cell does below, for a flip back.
            if (Entry.Kind == MenuKind.Keyboard) return;

            var byIndex = new Dictionary<int, MenuItemDefinition>();
            if (Entry.Items != null)
            {
                foreach (var it in Entry.Items)
                    if (it != null) byIndex[it.Index] = it;
            }

            void AddCell(int index, bool isCenter)
            {
                byIndex.TryGetValue(index, out var item);
                Cells.Add(new MenuCellItem(this, index, isCenter, item));
            }

            if (Entry.Kind == MenuKind.Radial)
            {
                if (Entry.HasCenter) AddCell(0, isCenter: true);
                for (int k = 1; k <= Entry.CellCount; k++) AddCell(k, isCenter: false);
            }
            else
            {
                for (int k = 0; k < Entry.CellCount; k++) AddCell(k, isCenter: false);
            }

            if (open >= 0)
            {
                foreach (var cell in Cells)
                {
                    if (cell.Index != open || cell.IsCenter != openIsCenter) continue;
                    SelectedCell = cell;
                    break;
                }
            }

            // Prune entries the shape no longer reaches (a shrunken ring's
            // tail, a removed center) ONLY when they carry no data. An
            // authored cell surviving out of reach is invisible to the
            // runtime (nothing hovers its index) but reappears intact when
            // the shape flips back; deleting it made a Radial/Grid style
            // toggle silently destroy the user's bindings (audit
            // 2026-07-16: grid cell 0 died on Grid-to-Radial, ring cell N
            // and the center died the other way). "No data" is the same
            // test DropItemIfEmpty applies, MacroName included (#390): a
            // macro-only cell out past a smaller shape's reach was the one
            // value space this list omitted, so Radial 8 to Grid 4 and
            // back deleted it. An Open Menu cell counts the same (#630).
            if (Entry.Items != null)
            {
                Entry.Items.RemoveAll(it => it == null
                    || ((string.IsNullOrEmpty(it.Label) && string.IsNullOrEmpty(it.Icon)
                         && string.IsNullOrEmpty(it.MacroName) && it.OpenMenuId <= 0
                         && it.VirtualKey <= 0 && it.XboxButtons == 0 && it.ExtendedButton <= 0)
                        && (Entry.Kind == MenuKind.Radial
                            ? it.Index > Entry.CellCount || it.Index < 0 || (it.Index == 0 && !Entry.HasCenter)
                            : it.Index >= Entry.CellCount || it.Index < 0)));
            }
        }

        /// <summary>Write-through for a cell edit: materializes the item
        /// entry on first use, drops it again when fully cleared.</summary>
        internal MenuItemDefinition EnsureItem(int index)
        {
            Entry.Items ??= new List<MenuItemDefinition>();
            foreach (var it in Entry.Items)
                if (it != null && it.Index == index) return it;
            var fresh = new MenuItemDefinition { Index = index };
            Entry.Items.Add(fresh);
            Entry.Items.Sort((a, b) => (a?.Index ?? 0).CompareTo(b?.Index ?? 0));
            return fresh;
        }

        internal void DropItemIfEmpty(MenuItemDefinition item)
        {
            if (item == null || Entry.Items == null) return;
            if (string.IsNullOrEmpty(item.Label) && string.IsNullOrEmpty(item.Icon)
                && string.IsNullOrEmpty(item.MacroName)
                && item.OpenMenuId <= 0
                && item.VirtualKey <= 0
                && item.XboxButtons == 0 && item.ExtendedButton <= 0)
                Entry.Items.Remove(item);
        }

        internal void RaiseChanged() => OnEdited();

        /// <summary>Re-raises every cell row's bindings after an external
        /// mutation of the underlying items (#390: the macro-rename
        /// retag) or of the slot's menus (#630). The cell refresh raises
        /// the same property set a culture change does, which covers every
        /// picker.</summary>
        internal void RefreshCellsAfterExternalEdit()
        {
            foreach (var c in Cells) c.RefreshCulture();
        }

        /// <summary>Re-reads the line under an empty Opens With and the tooltip
        /// of Steer With, which another menu's cell can answer (#630), after any
        /// menu of the slot changed.</summary>
        internal void RefreshOpenerLine()
        {
            _openRow?.RaiseSubtitle();
            OnPropertyChanged(nameof(HostInputCaption));
        }
    }

    /// <summary>One cell row in the menu editor: label + one direct
    /// binding (none / keyboard key / virtual-controller button / macro /
    /// another menu).</summary>
    public partial class MenuCellItem : ObservableObject
    {
        private readonly MenuEditorItem _owner;
        private MenuItemDefinition _item; // null until the cell has content

        public int Index { get; }

        public bool IsCenter { get; }

        public string Header => IsCenter
            ? Strings.Instance.Menu_CellCenter
            : string.Format(Strings.Instance.Menu_CellIndex_Format, Index);

        /// <summary>Whether the cell has a label of its own.</summary>
        public bool HasLabel => Label.Length > 0;

        /// <summary>The cell's name in the editor's list, as the Macros board
        /// names a cell (#574): its label, else what it runs ("Quick Combo",
        /// "R"), else its place ("Cell 3", a ring's "Center").</summary>
        public string RowName
        {
            get
            {
                if (HasLabel) return Label;
                string target = TargetName;
                return target.Length > 0 ? target : Header;
            }
        }

        /// <summary>The list names the cell by its place: it has no label
        /// and runs nothing with a name. The list draws a place in the quiet
        /// color.</summary>
        public bool IsPlaceName => !HasLabel && TargetName.Length == 0;

        /// <summary>What the cell does, in the editor's list: the kind of
        /// its binding and, where the kind has one, what it presses or runs
        /// ("Keyboard Key, R").</summary>
        public string Summary
        {
            get
            {
                int kind = BindingKind;
                string kindText = "";
                foreach (var option in BindingKindOptions)
                {
                    if (option.Value != kind) continue;
                    kindText = option.Label;
                    break;
                }
                string target = TargetName;
                return target.Length == 0 ? kindText : kindText + ", " + target;
            }
        }

        /// <summary>What the cell presses, runs or opens, by the name its
        /// picker shows: a key, a controller button, a macro or a menu. Empty
        /// for a cell with none of those.</summary>
        private string TargetName
        {
            get
            {
                int kind = BindingKind;
                string target = "";
                if (kind == 1)
                {
                    int vk = SelectedKeyVk;
                    foreach (var key in KeyOptions)
                    {
                        if (key.Vk != vk) continue;
                        target = key.Label;
                        break;
                    }
                }
                else if (kind == 2)
                {
                    int flag = SelectedButtonFlag;
                    foreach (var button in ButtonOptions)
                    {
                        if (button.Value != flag) continue;
                        target = button.Label;
                        break;
                    }
                }
                else if (kind == MacroKind)
                {
                    string name = SelectedMacroName;
                    foreach (var macro in MacroOptions)
                    {
                        if (!string.Equals(macro.Descriptor, name, StringComparison.OrdinalIgnoreCase)) continue;
                        target = macro.Label;
                        break;
                    }
                }
                else if (kind == OpenMenuKind)
                    target = OpenMenuTargets.NameOf(_owner.MenusProvider?.Invoke(), SelectedMenuId);
                return target;
            }
        }

        public MenuCellItem(MenuEditorItem owner, int index, bool isCenter, MenuItemDefinition item)
        {
            _owner = owner;
            Index = index;
            IsCenter = isCenter;
            _item = item;
        }

        // ── Imported Steam icon (translator v21) ─────────────────
        // Indicator only, no editing UI: imported cells carry the
        // authored icon name and the overlay renders the local Steam
        // client's art at display time. The editor shows the resolved
        // glyph (or a picture placeholder when Steam / the file is
        // absent) so an icon-bearing cell is visibly not just its label.

        /// <summary>Whether the cell carries an authored icon name.</summary>
        public bool HasIcon => !string.IsNullOrEmpty(_item?.Icon);

        /// <summary>The authored icon file name (indicator tooltip).</summary>
        public string IconName => _item?.Icon ?? "";

        /// <summary>The locally resolved icon, or null (no icon authored,
        /// an emoji, Steam absent, or file absent). Cached and frozen by the
        /// shared resolver, so per-read cost is a dictionary hit.</summary>
        public System.Windows.Media.ImageSource IconImage
            => HasIcon && !IsGlyphIcon ? PadForge.Common.MenuIconResolver.Resolve(_item.Icon) : null;

        /// <summary>True when the cell's icon is an emoji (#471), which the
        /// row shows as text rather than as a picture.</summary>
        public bool IsGlyphIcon => HasIcon && PadForge.Common.MenuIconResolver.IsGlyph(_item.Icon);

        /// <summary>True when the cell carries an icon the local machine
        /// cannot render (the placeholder-glyph case).</summary>
        public bool ShowIconGlyph => HasIcon && !IsGlyphIcon && IconImage == null;

        /// <summary>Per-cell icon size as percent of the menu's normal icon
        /// box (#413). Clamped 25..200 both ways. Reading never rewrites the
        /// stored value. A size edit on a cell with no icon authors nothing,
        /// because HasIcon already means an item exists and a size without
        /// an icon is meaningless.</summary>
        public int IconScalePercent
        {
            get => HasIcon ? Math.Clamp(_item.IconScalePercent, 25, 200) : 100;
            set
            {
                if (!HasIcon) return;
                int v = Math.Clamp(value, 25, 200);
                if (_item.IconScalePercent == v) return;
                _item.IconScalePercent = v;
                OnPropertyChanged();
                _owner.RaiseChanged();
            }
        }

        public string Label
        {
            get => _item?.Label ?? "";
            set
            {
                string v = value ?? "";
                if ((_item?.Label ?? "") == v) return;
                if (v.Length == 0 && _item == null) return;
                _item ??= _owner.EnsureItem(Index);
                _item.Label = v;
                _owner.DropItemIfEmpty(_item);
                if (_owner.Entry.Items?.Contains(_item) != true) _item = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLabel));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        /// <summary><para>Sentinel binding-kind value: no direct binding on
        /// the cell, but a Mappings row source or macro trigger reads this
        /// cell's "Menu N Item K" descriptor (the Workshop-import form).</para>
        /// <para>READ-ONLY and DERIVED, which is why the label says the item
        /// is used rather than set: choosing it authors nothing (the setter
        /// returns early), and RowBoundProvider rescans for a listener each
        /// time, so the option appears and disappears with the row or macro
        /// that references the item. It exists so an imported menu item that
        /// carries no key or button of its own does not read as empty, which
        /// would look like the import had lost it.</para></summary>
        internal const int RowBoundKind = 3;

        /// <summary>Binding-kind value 4 (#390): the cell triggers a saved
        /// macro of the same slot by name. Offered fresh only while the
        /// slot has macros; a cell already carrying a name the slot no
        /// longer declares keeps a marked entry (never-lie), and the
        /// runtime treats the stale name as an inert no-op.</summary>
        internal const int MacroKind = 4;

        /// <summary>Binding-kind value 5 (#630): the cell opens another menu
        /// of the same slot, by its number, and its own menu closes. Offered
        /// while the slot has another menu. A cell that names one that was
        /// removed keeps a marked entry (never-lie), and the runtime leaves
        /// the menu open and does nothing.</summary>
        internal const int OpenMenuKind = 5;

        /// <summary>Binding kinds, DYNAMIC per slot type: None and
        /// Keyboard Key everywhere, Controller Button only where the
        /// slot's output can actually press one. A stale button binding
        /// left by a slot-type switch stays visible, marked, so the
        /// selection never lies, but dead choices are never offered
        /// fresh. A cell bound only through mapping rows gets a marked
        /// entry too, instead of a lying "None". Built per read (tiny
        /// list, culture-safe).</summary>
        public IReadOnlyList<MenuIntOption> BindingKindOptions
        {
            get
            {
                var s = Strings.Instance;
                var list = new List<MenuIntOption>(4)
                {
                    new MenuIntOption { Value = 0, Label = s.Menu_Binding_None },
                    new MenuIntOption { Value = 1, Label = s.Menu_Binding_Key },
                };
                if (_owner.SupportsControllerButtons)
                    list.Add(new MenuIntOption { Value = 2, Label = s.Menu_Binding_Button });
                else if (_item != null && (_item.XboxButtons != 0 || _item.ExtendedButton > 0))
                    list.Add(new MenuIntOption
                    {
                        Value = 2,
                        Label = string.Format(s.Menu_Binding_Unsupported_Format, s.Menu_Binding_Button),
                    });
                // #390: Macro is offered fresh only while the slot HAS
                // macros (a picker over nothing is a dead choice); a cell
                // already carrying a name keeps the plain entry so the
                // selection never lies.
                if ((_owner.MacroNamesProvider?.Invoke()?.Count ?? 0) > 0
                    || !string.IsNullOrEmpty(_item?.MacroName))
                    list.Add(new MenuIntOption { Value = MacroKind, Label = s.Menu_Binding_Macro });
                // #630: Open Menu while there is a menu to open, or one the
                // cell names already.
                if (MenuOptions.Count > 0)
                    list.Add(new MenuIntOption { Value = OpenMenuKind, Label = s.MacroAction_Type_OpenMenu });
                if (BindingKind == RowBoundKind)
                    list.Add(new MenuIntOption { Value = RowBoundKind, Label = s.Menu_Binding_RowBound });
                return list;
            }
        }



        /// <summary>Called by the owning editor's culture handler: re-raises
        /// every localized property on this cell row. The owner drives it
        /// (rather than each cell subscribing) so the raise order stays
        /// after the static list rebuilds.</summary>
        internal void RefreshCulture()
        {
            OnPropertyChanged(nameof(Header));
            OnPropertyChanged(nameof(RowName));
            OnPropertyChanged(nameof(IsPlaceName));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(BindingKindOptions));
            OnPropertyChanged(nameof(KeyOptions));
            OnPropertyChanged(nameof(ButtonOptions));
            OnPropertyChanged(nameof(MacroOptions));
            OnPropertyChanged(nameof(MenuOptions));
            // The binding kind was the one selected value not re-raised after
            // its own list was replaced, so that combo went blank on a language
            // switch while its neighbors re-resolved.
            OnPropertyChanged(nameof(BindingKind));
            OnPropertyChanged(nameof(SelectedKeyVk));
            OnPropertyChanged(nameof(SelectedButtonFlag));
            OnPropertyChanged(nameof(SelectedMacroName));
            OnPropertyChanged(nameof(SelectedMenuId));
        }

        /// <summary>0 = none, 1 = key, 2 = VC button (Xbox mask on
        /// Xbox / PlayStation slots, 1-based raw button number on
        /// Extended slots, per the owner's button style), 3 = no direct
        /// binding but bound via mapping rows (read-only sentinel; the
        /// cell still fires as a menu-item source), 4 = a macro, 5 = another
        /// menu.</summary>
        public int BindingKind
        {
            get
            {
                if (_item != null)
                {
                    if (_item.VirtualKey > 0) return 1;
                    if (_item.XboxButtons != 0 || _item.ExtendedButton > 0) return 2;
                    if (!string.IsNullOrEmpty(_item.MacroName)) return MacroKind;
                    if (_item.OpenMenuId > 0) return OpenMenuKind;
                }
                return _owner.RowBoundProvider?.Invoke(_owner.Entry.MenuId, Index) == true
                    ? RowBoundKind : 0;
            }
            set
            {
                int cur = BindingKind;
                if (cur == value) return;
                // The row-bound sentinel is informational: picking it
                // must never author a direct binding.
                if (value == RowBoundKind) return;
                if (value == 0)
                {
                    if (_item != null)
                    {
                        _item.VirtualKey = 0;
                        _item.XboxButtons = 0;
                        _item.ExtendedButton = 0;
                        _item.MacroName = "";
                        _item.OpenMenuId = 0;
                        _owner.DropItemIfEmpty(_item);
                        if (_owner.Entry.Items?.Contains(_item) != true) _item = null;
                    }
                }
                else
                {
                    _item ??= _owner.EnsureItem(Index);
                    if (value == 1)
                    {
                        _item.XboxButtons = 0;
                        _item.ExtendedButton = 0;
                        _item.MacroName = "";
                        _item.OpenMenuId = 0;
                        if (_item.VirtualKey <= 0) _item.VirtualKey = 0x20; // Space
                    }
                    else if (value == MacroKind)
                    {
                        // #390: default to the slot's first macro, the
                        // Space / Gamepad.A convention for this kind.
                        _item.VirtualKey = 0;
                        _item.XboxButtons = 0;
                        _item.ExtendedButton = 0;
                        _item.OpenMenuId = 0;
                        if (string.IsNullOrEmpty(_item.MacroName))
                        {
                            var names = _owner.MacroNamesProvider?.Invoke();
                            _item.MacroName = names != null && names.Count > 0 ? names[0] : "";
                        }
                    }
                    else if (value == OpenMenuKind)
                    {
                        // #630: default to the slot's first other menu.
                        _item.VirtualKey = 0;
                        _item.XboxButtons = 0;
                        _item.ExtendedButton = 0;
                        _item.MacroName = "";
                        if (_item.OpenMenuId <= 0)
                        {
                            var menus = MenuOptions;
                            _item.OpenMenuId = menus.Count > 0 ? menus[0].Value : 0;
                        }
                    }
                    else
                    {
                        _item.VirtualKey = 0;
                        _item.MacroName = "";
                        _item.OpenMenuId = 0;
                        if (_owner.ButtonStyle == MacroButtonStyle.Numbered)
                        {
                            _item.XboxButtons = 0;
                            if (_item.ExtendedButton <= 0) _item.ExtendedButton = 1;
                        }
                        else
                        {
                            _item.ExtendedButton = 0;
                            if (_item.XboxButtons == 0)
                                _item.XboxButtons = PadForge.Engine.Gamepad.A;
                        }
                    }
                    // A Macro pick with no macros available, or an Open Menu
                    // pick with no other menu, authored nothing: prune the
                    // empty item so the kind snaps back instead of stranding
                    // a blank cell.
                    _owner.DropItemIfEmpty(_item);
                    if (_owner.Entry.Items?.Contains(_item) != true) _item = null;
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowKeyPicker));
                OnPropertyChanged(nameof(ShowButtonPicker));
                OnPropertyChanged(nameof(ShowMacroPicker));
                OnPropertyChanged(nameof(ShowMenuPicker));
                OnPropertyChanged(nameof(SelectedKeyVk));
                OnPropertyChanged(nameof(SelectedButtonFlag));
                OnPropertyChanged(nameof(SelectedMacroName));
                OnPropertyChanged(nameof(MacroOptions));
                OnPropertyChanged(nameof(MenuOptions));
                OnPropertyChanged(nameof(SelectedMenuId));
                // The row-bound sentinel entry appears only while no
                // direct binding exists, so the list follows the kind.
                OnPropertyChanged(nameof(BindingKindOptions));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        public bool ShowKeyPicker => BindingKind == 1;
        public bool ShowButtonPicker => BindingKind == 2;
        public bool ShowMacroPicker => BindingKind == MacroKind;
        public bool ShowMenuPicker => BindingKind == OpenMenuKind;

        /// <summary>The slot's macro names for the Macro kind's picker
        /// (#390). A stale name the slot no longer declares appends as a
        /// marked entry so the selection never lies, worded for what it
        /// is (a macro that no longer exists, never "not on this slot
        /// type", which is the button picker's sibling message for a
        /// different condition). Built per read: the list is tiny and
        /// follows live macro edits. Names compare case-insensitively,
        /// the menu runtime's own comparer for resolving a cell.</summary>
        public IReadOnlyList<MenuHostOption> MacroOptions
        {
            get
            {
                var list = new List<MenuHostOption>();
                var names = _owner.MacroNamesProvider?.Invoke();
                if (names != null)
                    foreach (var n in names)
                        if (!string.IsNullOrEmpty(n))
                            list.Add(new MenuHostOption { Descriptor = n, Label = n });
                string cur = _item?.MacroName ?? "";
                if (cur.Length > 0 && !list.Exists(o => string.Equals(o.Descriptor, cur, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new MenuHostOption
                    {
                        Descriptor = cur,
                        Label = string.Format(Strings.Instance.Menu_Macro_Missing_Format, cur),
                    });
                return list;
            }
        }

        /// <summary>The picked macro name. Setting it clears the other
        /// value spaces, the mutual-clear discipline every kind
        /// follows. The no-change test is case-insensitive like the
        /// runtime's resolve and the option list above, so a pick that
        /// differs only in case is not a new binding.</summary>
        public string SelectedMacroName
        {
            get => _item?.MacroName ?? "";
            set
            {
                string v = value ?? "";
                if (v.Length == 0 || string.Equals(_item?.MacroName ?? "", v, StringComparison.OrdinalIgnoreCase)) return;
                _item ??= _owner.EnsureItem(Index);
                _item.MacroName = v;
                _item.VirtualKey = 0;
                _item.XboxButtons = 0;
                _item.ExtendedButton = 0;
                _item.OpenMenuId = 0;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        /// <summary>The menus an Open Menu cell can open (#630): every other
        /// menu of the slot, in the slot's order, and a menu the cell names
        /// that was removed, marked. Built per read, as the macro names
        /// are.</summary>
        public IReadOnlyList<MenuIntOption> MenuOptions
            => OpenMenuTargets.Options(_owner.MenusProvider?.Invoke(), _owner.Entry.MenuId, SelectedMenuId);

        /// <summary>The picked menu's number (#630). Setting it clears the
        /// other value spaces. A number below 1 comes from a list that was
        /// replaced, never from a pick.</summary>
        public int SelectedMenuId
        {
            get => _item?.OpenMenuId ?? 0;
            set
            {
                if (value <= 0 || SelectedMenuId == value) return;
                _item ??= _owner.EnsureItem(Index);
                _item.OpenMenuId = value;
                _item.VirtualKey = 0;
                _item.XboxButtons = 0;
                _item.ExtendedButton = 0;
                _item.MacroName = "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        /// <summary>Sets or clears the cell's icon reference (#390): a
        /// pficon:// pack entry, a loose image path, a Steam art name, or an
        /// emoji (#471).
        /// The view-layer picker calls this; an empty reference clears
        /// and prunes an otherwise-empty item.</summary>
        internal void SetIcon(string reference)
        {
            // Null is not a selection (the picker never passes one; a
            // cancel returns before reaching here). Empty clears.
            if (reference == null) return;
            string v = reference;
            if (v.Length == 0 && _item == null) return;
            // The size rides the icon (#413): a first icon starts at 100, a
            // replacement keeps the size, a clear resets it so no size sits
            // on a cell that renders none. An equal reference still resets
            // a stray size on an icon-free item, which a loaded file can
            // carry.
            bool resetScale = v.Length == 0 || !HasIcon;
            if ((_item?.Icon ?? "") == v
                && (!resetScale || (_item?.IconScalePercent ?? 100) == 100))
                return;
            _item ??= _owner.EnsureItem(Index);
            _item.Icon = v;
            if (resetScale) _item.IconScalePercent = 100;
            _owner.DropItemIfEmpty(_item);
            if (_owner.Entry.Items?.Contains(_item) != true) _item = null;
            OnPropertyChanged(nameof(HasIcon));
            OnPropertyChanged(nameof(IconName));
            OnPropertyChanged(nameof(IconImage));
            OnPropertyChanged(nameof(IsGlyphIcon));
            OnPropertyChanged(nameof(ShowIconGlyph));
            OnPropertyChanged(nameof(IconScalePercent));
            _owner.RaiseChanged();
        }

        private static SocdKeyOption[] _fullKeyOptionsCache;
        private static string _fullKeyOptionsCulture;

        /// <summary>Every key the macro editor's Key Press offers (the
        /// full VirtualKey vocabulary, same localized labels), as cell
        /// key bindings. The SOCD subset the first cut reused was
        /// missing the Windows keys, media keys, and the rest of the
        /// extended set (owner report 2026-07-17). VirtualKey.None is
        /// dropped: a cell with no key is an EMPTY cell, cleared by
        /// its reset button, never by a "None" pick.</summary>
        public System.Collections.Generic.IReadOnlyList<SocdKeyOption> KeyOptions
        {
            get
            {
                string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
                var cached = _fullKeyOptionsCache;
                if (cached != null && _fullKeyOptionsCulture == culture)
                    return cached;
                // Rebuild-before-read: the macro table's own culture
                // rebuild has NO ordering guarantee against this getter
                // (the CultureChanged weak-list trap), so refresh it
                // here instead of trusting handler order.
                MacroAction.RefreshVirtualKeyValues();
                var source = MacroAction.VirtualKeyValues;
                var list = new System.Collections.Generic.List<SocdKeyOption>(source.Count);
                foreach (var k in source)
                    if ((int)k.Key > 0)
                        list.Add(new SocdKeyOption { Vk = (int)k.Key, Label = k.DisplayName });
                var arr = list.ToArray();
                _fullKeyOptionsCache = arr;
                _fullKeyOptionsCulture = culture;
                return arr;
            }
        }

        public int SelectedKeyVk
        {
            get => _item?.VirtualKey ?? 0;
            set
            {
                if (value <= 0 || (_item?.VirtualKey ?? 0) == value) return;
                _item ??= _owner.EnsureItem(Index);
                _item.VirtualKey = value;
                _item.XboxButtons = 0;
                _item.ExtendedButton = 0;
                _item.MacroName = "";
                _item.OpenMenuId = 0;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        /// <summary>Button choices in the SLOT'S lettering, mirrored from
        /// the macro editor's tables (MacroButtonNames.DeriveStyle): Xbox
        /// letters on Xbox slots, DualShock symbols on PlayStation slots,
        /// numbered raw buttons (1..layout count) on Extended slots. Built
        /// fresh per read: the lists are tiny, and both a language switch
        /// and a slot-type switch re-raise this property.</summary>
        public IReadOnlyList<MenuIntOption> ButtonOptions
        {
            get
            {
                var list = new List<MenuIntOption>();
                if (_owner.ButtonStyle == MacroButtonStyle.Numbered)
                {
                    // 0 buttons = empty picker (axis-only Extended layout).
                    // Switch Pro profiles letter each number (#215).
                    int count = Math.Clamp(_owner.RawButtonCount, 0, 128);
                    for (int n = 1; n <= count; n++)
                        list.Add(new MenuIntOption
                        {
                            Value = n,
                            Label = MacroButtonNames.RawButtonLabel(_owner.RawProfileId, n),
                        });
                }
                else
                {
                    foreach (var (label, flag) in MacroButtonNames.GetButtonDefs(_owner.ButtonStyle))
                        list.Add(new MenuIntOption { Value = flag, Label = label });
                }
                return list;
            }
        }

        /// <summary>The picker's value: the Xbox mask on Xbox / PlayStation
        /// slots, the 1-based raw button number on Extended slots. When the
        /// slot's TYPE changed after the cell was authored, the other value
        /// space's stored binding is presented through the shared
        /// mask-to-number equivalence (MacroButtonNames.NumberedMaskOrder)
        /// instead of showing a blank picker over live data.</summary>
        public int SelectedButtonFlag
        {
            get
            {
                if (_item == null) return 0;
                if (_owner.ButtonStyle == MacroButtonStyle.Numbered)
                    return _item.ExtendedButton > 0
                        ? _item.ExtendedButton
                        : MacroButtonNames.NumberFromMask(_item.XboxButtons);
                return _item.XboxButtons != 0
                    ? _item.XboxButtons
                    : MacroButtonNames.MaskFromNumber(_item.ExtendedButton);
            }
            set
            {
                if (value == 0 || SelectedButtonFlag == value) return;
                _item ??= _owner.EnsureItem(Index);
                if (_owner.ButtonStyle == MacroButtonStyle.Numbered)
                {
                    _item.ExtendedButton = value;
                    _item.XboxButtons = 0;
                }
                else
                {
                    _item.XboxButtons = value;
                    _item.ExtendedButton = 0;
                }
                _item.VirtualKey = 0;
                _item.MacroName = "";
                _item.OpenMenuId = 0;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(IsPlaceName));
                _owner.RaiseChanged();
            }
        }

        /// <summary>Called by the owner when the slot's output type changes:
        /// the lettering, the value space, and the option list all follow
        /// the new style.</summary>
        internal void RefreshButtonStyle()
        {
            OnPropertyChanged(nameof(ButtonOptions));
            OnPropertyChanged(nameof(SelectedButtonFlag));
            OnPropertyChanged(nameof(BindingKind));
            OnPropertyChanged(nameof(ShowKeyPicker));
            OnPropertyChanged(nameof(ShowButtonPicker));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(RowName));
            OnPropertyChanged(nameof(IsPlaceName));
        }

        public RelayCommand ResetCellCommand => _resetCell ??= new RelayCommand(() =>
        {
            // Icon first: with the icon counting as cell data, clearing
            // label + binding alone would leave an icon-only item alive
            // and the row un-resettable. Through SetIcon so the size resets
            // with it (#413), unconditionally, so a loaded item carrying a
            // size with no icon is normalized by the same path.
            if (_item != null)
                SetIcon("");
            Label = "";
            BindingKind = 0;
            // Label / BindingKind setters skip their drop when unchanged,
            // so an icon-only cell still needs the empty item pruned.
            if (_item != null)
            {
                _owner.DropItemIfEmpty(_item);
                if (_owner.Entry.Items?.Contains(_item) != true) _item = null;
            }
        });
        private RelayCommand _resetCell;
    }
}
