using System.Collections.Generic;
using System.Xml.Serialization;

namespace PadForge.Engine.Menus
{
    /// <summary>Menu layout family. Values mirror Steam Input's two menu
    /// group modes (<c>radial_menu</c> / <c>touch_menu</c>): a radial ring
    /// selected by direction, or a grid selected by touch position.</summary>
    public enum MenuKind
    {
        Radial = 0,
        Grid = 1,
        /// <summary>The On-Screen Keyboard (#566): types the keys of the
        /// Windows layout in use, with every control a recorded input.
        /// Appended: the numbers are saved, never reorder.</summary>
        Keyboard = 2,
        /// <summary>A bar of cells run by four inputs, Steam Input's hotbar
        /// mode (steamclient64.dll CHotbarMode): Show or Hide opens and
        /// closes the bar, Previous and Next step the selection, Fire fires
        /// the selected cell. Appended: the numbers are saved, never
        /// reorder.</summary>
        Hotbar = 3,
    }

    /// <summary>When a hovered menu item fires. Values are Steam Input's
    /// serialized <c>touchmenu_button_fire_type</c> (shipped configurator:
    /// "Touch Menu Activation Style" / "Radial Menu Button Type" with
    /// options Click / Release / Touch Release / Always; corpus carries
    /// 0, 2 and 3, and the option order in the shipped strings pins the
    /// numbering).</summary>
    public enum MenuFireType
    {
        /// <summary>"Button Click": the hovered item is active while the
        /// hosting surface is clicked (pad click / stick click).</summary>
        Click = 0,

        /// <summary>"Button Release": the hovered item fires once when the
        /// click releases.</summary>
        ClickRelease = 1,

        /// <summary>"Touch Release": the hovered item fires once when the
        /// surface disengages (touch lift, stick back inside the deadzone,
        /// or the hosting mode-shift layer ending). Shipped configurator:
        /// "when the trackpad is no longer touched or when the mode shift
        /// button is released. For joysticks any position outside of the
        /// deadzone is considered touched".</summary>
        TouchRelease = 2,

        /// <summary>"Always": the hovered item is active the whole time it
        /// is hovered ("Send the menu command continuously while the
        /// trackpad or joystick is being touched").</summary>
        Always = 3,
    }

    /// <summary>
    /// One cell of a menu. <see cref="Index"/> is the Steam-compatible slot
    /// index: grid cells are 0-based positions in the grid; radial index 0
    /// is the CENTER button (shipped configurator:
    /// "ControllerBinding_RadialMenuButton0" = "Radial Menu Center Button")
    /// and 1..N are the ring slots clockwise from the top.
    ///
    /// <para>Bindings come in two shapes. Imported Workshop menus leave the
    /// direct-binding fields at 0 and deliver through mapping rows / macros
    /// keyed on the item's fired descriptor ("Menu {id} Item {k}").
    /// Hand-authored items may instead carry ONE direct binding (a virtual
    /// key or a virtual-controller button mask) that the menu runtime fires
    /// itself, so authoring a simple item never requires a hidden row.</para>
    /// </summary>
    public sealed class MenuItemDefinition
    {
        [XmlAttribute] public int Index { get; set; }

        /// <summary>Display label rendered by the overlay (Steam configs
        /// carry it as the binding's comma-separated action label).</summary>
        [XmlAttribute] public string Label { get; set; } = "";

        /// <summary>Direct key binding: Win32 virtual-key code, 0 = none.</summary>
        [XmlAttribute] public int VirtualKey { get; set; }

        /// <summary>Direct virtual-controller binding: Xbox button bitmask
        /// (Gamepad.* constants), 0 = none. Delivered on Xbox and
        /// PlayStation slots (the Sony packer translates the shared mask).</summary>
        [XmlAttribute] public int XboxButtons { get; set; }

        /// <summary>Direct virtual-controller binding for Extended slots:
        /// 1-based raw button number in the slot's custom layout, 0 = none.
        /// Extended output is raw HID (up to 128 buttons), where an Xbox
        /// mask has no meaning, so Extended cells bind by button number the
        /// same way macro custom-button actions do. Schema append-only:
        /// absent in older files = 0.</summary>
        [XmlAttribute] public int ExtendedButton { get; set; }

        /// <summary>Macro cell (#390): the name of a saved macro on the
        /// same slot this cell triggers while fired. The cell acts as an
        /// additional trigger source for the macro, so the macro's own
        /// trigger mode keeps its semantics (a While Held macro runs
        /// while a Click cell is held, one-shot fire types present their
        /// commit pulse as one clean edge). A name the slot no longer
        /// declares is an inert no-op, the #377 stale-mask convention.
        /// Renames retag through the macro name-change hook. Schema
        /// append-only: absent in older files = empty.</summary>
        [XmlAttribute] public string MacroName { get; set; } = "";

        /// <summary>Open Menu (#630): the <see cref="MenuDefinitionEntry.MenuId"/>
        /// of the menu on the same slot this cell opens when it fires, in
        /// place of the menu that holds the cell. 0 = none. A number and not
        /// a name, so a rename needs no retag. A number the slot no longer
        /// declares is an inert no-op, as a stale macro name is. Schema
        /// append-only: absent in older files = 0.</summary>
        [XmlAttribute]
        public int OpenMenuId
        {
            get => _openMenuId;
            set
            {
                MenuLinks.Named(value);
                _openMenuId = value;
            }
        }
        private int _openMenuId;
        public bool ShouldSerializeOpenMenuId() => OpenMenuId > 0;

        /// <summary>Cell icon reference. Three forms, resolved by the
        /// app-side MenuIconResolver in this order: a
        /// "pficon://Package/entry" icon-pack reference (#390), a loose
        /// image file path (exe-relative preferred), or a bare Steam
        /// binding-icon file name (the binding string's third comma
        /// field, e.g. "ghost_050_menu_0030.png") resolved against the
        /// local Steam client's art
        /// (tenfoot\resource\images\library\controller\binding_icons).
        /// The overlay falls back to the text label when nothing
        /// resolves. The Workshop translator's carry gate stores only
        /// names passing <see cref="IsValidIconName"/>. Schema
        /// append-only: absent in older files = empty.</summary>
        [XmlAttribute] public string Icon { get; set; } = "";

        /// <summary>Cell icon size as percent of the menu's normal icon box
        /// (#413). 100 = the identity, so every file written before this
        /// field renders exactly as it did. The editor and the overlay both
        /// clamp to 25..200. The editor resets it to 100 when the icon is
        /// cleared, so no size sits on a cell that renders none. Schema
        /// append-only: absent in older files = 100.</summary>
        [XmlAttribute] public int IconScalePercent { get; set; } = 100;

        /// <summary>Whether <paramref name="name"/> is a plausible Steam
        /// binding-icon file name: a bare "*.png" with no directory
        /// separators, drive colons, or characters outside the set the
        /// client's own art uses, which is letters, digits, '_', '-',
        /// and '.' (census over the shipped binding_icons directory,
        /// 2026-07-18). Shared
        /// by the Workshop translator's carry gate and the display-time
        /// resolver so both sides agree on what an icon reference is.</summary>
        public static bool IsValidIconName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) return false;
            if (!name.EndsWith(".png", System.StringComparison.OrdinalIgnoreCase)) return false;
            if (name.Length <= ".png".Length) return false;
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// XML-serializable per-(device) menu definition. Lives on
    /// <see cref="PadForge.Engine.Data.MappingSet.Menus"/> (the slot-scoped
    /// home shared with shift activators), with per-entry device scope via
    /// <see cref="DeviceGuid"/>. An empty <see cref="DeviceGuid"/> means
    /// "any device on the slot", the documented device-free form Workshop
    /// imports use.
    /// </summary>
    public sealed class MenuDefinitionEntry
    {
        [XmlAttribute] public string DeviceGuid { get; set; } = "";

        /// <summary>Stable id unique within the owning PadSetting. Rides
        /// the fired descriptor grammar ("Menu {MenuId} Item {k}").</summary>
        [XmlAttribute] public int MenuId { get; set; } = 1;

        [XmlAttribute] public string Name { get; set; } = "";

        [XmlAttribute] public MenuKind Kind { get; set; } = MenuKind.Radial;

        /// <summary>The input surface that drives the menu: an abstract
        /// stick ("Gamepad LeftStick" / "Gamepad RightStick") or a touchpad
        /// ("Touchpad 0".."Touchpad 2"). Sticks engage on deflection past
        /// <see cref="EngageDeadzonePercent"/>; touchpads engage on touch.</summary>
        [XmlAttribute] public string HostDescriptor { get; set; } = "Gamepad RightStick";

        /// <summary>Horizontal half-window for single-physical-pad hosts
        /// (DS4 / DualSense trackpad halves, #9 B-1): 0 = whole surface,
        /// 1 = left half, 2 = right half. Sticks are always 0.</summary>
        [XmlAttribute] public int HostHalf { get; set; }

        /// <summary>Custom opener: when <see cref="HostDescriptor"/> is
        /// <c>"Custom"</c>, these two RAW axis descriptors ("Axis 3",
        /// "Slider 0", ...) steer the menu instead of a named stick or
        /// touchpad. This is what makes joysticks, wheels, and other
        /// non-gamepad devices first-class openers: "Left/Right Stick" is
        /// a gamepad-only convention that means nothing on them. Engage
        /// follows the same deadzone rule as sticks. Schema append-only:
        /// absent in older files = empty.</summary>
        [XmlAttribute] public string CustomXDescriptor { get; set; } = "";

        [XmlAttribute] public string CustomYDescriptor { get; set; } = "";

        /// <summary>Assignable Click input for the Click / Click Release
        /// fire modes, any button-family descriptor. Empty = the host's
        /// default (stick click for stick hosts, pad click for touchpads,
        /// none for Custom). The default used to be HARD-WIRED to the
        /// under-stick button, which is not a convention non-gamepad
        /// devices share. Schema append-only.</summary>
        [XmlAttribute] public string ClickDescriptor { get; set; } = "";

        /// <summary>Shift layer this menu belongs to. Empty or "Base" =
        /// always available; anything else engages the menu only while
        /// that layer is held (imported mode-shift menus).</summary>
        [XmlAttribute] public string LayerMask { get; set; } = "";

        [XmlAttribute] public MenuFireType FireType { get; set; } = MenuFireType.Click;

        /// <summary>Grid: total cell count (Steam's
        /// <c>touch_menu_button_count</c>; absent in the config = the
        /// command count). Radial: ring slot count (center excluded).</summary>
        [XmlAttribute] public int CellCount { get; set; } = 4;

        /// <summary>Radial only: item index 0 exists as the center cell,
        /// selected while the surface rests inside the deadzone.</summary>
        [XmlAttribute] public bool HasCenter { get; set; }

        /// <summary>Overlay: render item labels (Steam
        /// <c>touch_menu_show_labels</c>; absent = on).</summary>
        [XmlAttribute] public bool ShowLabels { get; set; } = true;

        /// <summary>Overlay center position as percent of the work area
        /// (Steam <c>touch_menu_position_x</c>/<c>_y</c>; 50/50 = centered).</summary>
        [XmlAttribute] public int PosXPercent { get; set; } = 50;

        [XmlAttribute] public int PosYPercent { get; set; } = 50;

        /// <summary>Overlay size percent (Steam <c>touch_menu_scale</c>).</summary>
        [XmlAttribute] public int ScalePercent { get; set; } = 100;

        /// <summary>Overlay opacity percent (Steam <c>touch_menu_opacity</c>).</summary>
        [XmlAttribute] public int OpacityPercent { get; set; } = 90;

        /// <summary>Stick engage / radial center deadzone as percent of
        /// full deflection. Grounded defaults: Steam's shipped strings say
        /// "any position outside of the deadzone is considered touched"
        /// without a serialized per-menu knob in the corpus; sc-controller
        /// engages its stick menus at 1/3 deflection and cancels inside
        /// 1/8 (scc/special_actions.py MIN_STICK_DISTANCE, scc/osd/menu.py
        /// _control_equals_cancel). 25% sits between the two and matches
        /// Steam's default stick deadzone neighborhood; imported groups
        /// carrying deadzone_inner_radius override it.</summary>
        [XmlAttribute] public int EngageDeadzonePercent { get; set; } = 25;

        /// <summary>In-Menu Sensitivity as percent (Steam's touch_menu
        /// <c>sensitivity</c> key, translator v26): scales the hover
        /// vector before selection, so a higher value reaches the ring /
        /// crosses the engage deadzone with less physical deflection and
        /// a lower value demands more. 100 = the identity. Schema
        /// append-only: absent in older files = 100.</summary>
        [XmlAttribute] public int SensitivityPercent { get; set; } = 100;

        [XmlAttribute] public bool Enabled { get; set; } = true;

        /// <summary>Stay-open mode (#413, discussion #409). When true and
        /// <see cref="LayerMask"/> names a real layer (nonempty and not
        /// "Base"), the layer being engaged is what keeps the menu open, and
        /// the host surface only steers the hover. Entering the layer opens
        /// the menu, leaving it closes the menu. Empty or "Base" cannot hold
        /// a menu open (there is no exit), so the runtime falls back to
        /// ordinary surface engagement for them. Schema append-only: absent
        /// in older files = false, which is byte-identical behavior to
        /// before the field existed.</summary>
        [XmlAttribute] public bool LayerHoldsOpen { get; set; }

        /// <summary>Web Menus (#471): a phone assigned to the slot shows this
        /// menu as a page of the web controller's Web Menus layout, where a
        /// tap fires a cell. Touch Grid menus only: the phone and the runtime
        /// both ignore the flag on a radial menu. Schema append-only: absent
        /// in older files = false.</summary>
        [XmlAttribute] public bool ShowOnWebController { get; set; }

        [XmlElement("Item")] public List<MenuItemDefinition> Items { get; set; } = new();

        // ── Keyboard menus (#566). Schema append-only, and written only for
        // a keyboard menu, so a radial or grid menu saves as it did. Opens
        // With is the exception: a Radial Ring, a Touch Grid and a Hotbar
        // take it too (#603), and write it while it is set. ──

        /// <summary>The keyboard's layout.</summary>
        [XmlAttribute] public KeyboardLayout KeyboardLayout { get; set; } = KeyboardLayout.Grid;
        public bool ShouldSerializeKeyboardLayout() => Kind == MenuKind.Keyboard;

        /// <summary>Opens With: an input that opens the menu and closes it
        /// on the next press, in the descriptor form a keyboard control
        /// takes. A hotbar's Show or Hide. Empty: the menu has no such input
        /// of its own. A push on its Steer With opens a ring or a grid then,
        /// a hotbar shows by the Show or Hide saved before or by its host's
        /// own direction, and an Open Menu can open any menu. A keyboard menu
        /// writes it empty too, as it always has.</summary>
        [XmlAttribute] public string OpenDescriptor { get; set; } = "";
        public bool ShouldSerializeOpenDescriptor() => Kind == MenuKind.Keyboard || !string.IsNullOrEmpty(OpenDescriptor);

        /// <summary>The device Opens With reads, or "" for every device that
        /// drives the menu.</summary>
        [XmlAttribute] public string OpenDeviceGuid { get; set; } = "";
        public bool ShouldSerializeOpenDeviceGuid() => !string.IsNullOrEmpty(OpenDeviceGuid);

        /// <summary>A second input held with Opens With, which makes it a
        /// combination. Empty: none.</summary>
        [XmlAttribute] public string OpenAndDescriptor { get; set; } = "";
        public bool ShouldSerializeOpenAndDescriptor() => !string.IsNullOrEmpty(OpenAndDescriptor);

        [XmlAttribute] public string OpenAndDeviceGuid { get; set; } = "";
        public bool ShouldSerializeOpenAndDeviceGuid() => !string.IsNullOrEmpty(OpenAndDeviceGuid);

        /// <summary>Where an analog Opens With counts as pressed, in percent.
        /// 0 takes the default (KeyboardInput.DefaultThreshold).</summary>
        [XmlAttribute] public int OpenThreshold { get; set; }
        public bool ShouldSerializeOpenThreshold() => OpenThreshold > 0;

        /// <summary>What press of Opens With opens or closes the menu,
        /// as a macro trigger takes its press modes. Steam's Long_Press,
        /// Double_Press and Release activators on a Show Keyboard binding
        /// import here, so a short press of the same button keeps its own
        /// binding.</summary>
        [XmlAttribute] public KeyboardOpenPress OpenPress { get; set; } = KeyboardOpenPress.Press;
        public bool ShouldSerializeOpenPress() => OpenPress != KeyboardOpenPress.Press;

        /// <summary>The hold time of a long or short press, or the press
        /// window of a double, triple or single press, in milliseconds. 0
        /// takes the macro trigger's default for the press.</summary>
        [XmlAttribute] public int OpenPressMs { get; set; }
        public bool ShouldSerializeOpenPressMs() => OpenPressMs > 0;

        /// <summary>Opens the keyboard when a text box in a Windows app or a
        /// browser takes focus, and closes it when focus leaves text boxes.</summary>
        [XmlAttribute] public bool OpenOnTextFocus { get; set; }
        public bool ShouldSerializeOpenOnTextFocus() => Kind == MenuKind.Keyboard;

        /// <summary>Where the keys go: "" Windows Input, "slot:N" the
        /// Keyboard device of the Keyboard + Mouse slot at pad index N, or a
        /// HIDMaestro keyboard profile id for a virtual keyboard the menu
        /// makes itself.</summary>
        [XmlAttribute] public string TypesThrough { get; set; } = "";
        public bool ShouldSerializeTypesThrough() => Kind == MenuKind.Keyboard && !string.IsNullOrEmpty(TypesThrough);

        /// <summary>The function row: Esc, F1 to F12 and Delete.</summary>
        [XmlAttribute] public bool FunctionRow { get; set; }
        public bool ShouldSerializeFunctionRow() => Kind == MenuKind.Keyboard;

        /// <summary>Word suggestions from Windows' text prediction.</summary>
        [XmlAttribute] public bool Suggestions { get; set; } = true;
        public bool ShouldSerializeSuggestions() => Kind == MenuKind.Keyboard;

        /// <summary>The symbols page's characters, as text. Empty: the
        /// default set.</summary>
        [XmlAttribute] public string Symbols { get; set; } = "";
        public bool ShouldSerializeSymbols() => Kind == MenuKind.Keyboard && !string.IsNullOrEmpty(Symbols);

        /// <summary>The controls whose input differs from their layout's
        /// default (<see cref="KeyboardMenuDefaults"/>).</summary>
        [XmlElement("KeyboardControl")] public List<KeyboardControlEntry> KeyboardControls { get; set; } = new();
        public bool ShouldSerializeKeyboardControls() => Kind == MenuKind.Keyboard && KeyboardControls != null && KeyboardControls.Count > 0;

        // ── Hotbar menus. Schema append-only, and written only for a hotbar,
        // so every other menu saves as it did. ──

        /// <summary>The input that shows or hides the bar (Steam's Down).
        /// Empty: the host's own (<see cref="MenuHotbar.DefaultControl"/>).</summary>
        [XmlAttribute] public string HotbarShowDescriptor { get; set; } = "";
        public bool ShouldSerializeHotbarShowDescriptor() => Kind == MenuKind.Hotbar && !string.IsNullOrEmpty(HotbarShowDescriptor);

        /// <summary>The input that selects the previous cell (Steam's Left).</summary>
        [XmlAttribute] public string HotbarPreviousDescriptor { get; set; } = "";
        public bool ShouldSerializeHotbarPreviousDescriptor() => Kind == MenuKind.Hotbar && !string.IsNullOrEmpty(HotbarPreviousDescriptor);

        /// <summary>The input that selects the next cell (Steam's Right).</summary>
        [XmlAttribute] public string HotbarNextDescriptor { get; set; } = "";
        public bool ShouldSerializeHotbarNextDescriptor() => Kind == MenuKind.Hotbar && !string.IsNullOrEmpty(HotbarNextDescriptor);

        /// <summary>The input that fires the selected cell (Steam's Up).</summary>
        [XmlAttribute] public string HotbarFireDescriptor { get; set; } = "";
        public bool ShouldSerializeHotbarFireDescriptor() => Kind == MenuKind.Hotbar && !string.IsNullOrEmpty(HotbarFireDescriptor);

        /// <summary>Stepping past the last cell goes to the first and back
        /// (Steam's scroll_wrap, off by default).</summary>
        [XmlAttribute] public bool HotbarWrap { get; set; }
        public bool ShouldSerializeHotbarWrap() => Kind == MenuKind.Hotbar;

        /// <summary>Fire hides the bar (Steam's Dismiss After Activation,
        /// test_param_0, on by default).</summary>
        [XmlAttribute] public bool HotbarDismissOnFire { get; set; } = true;
        public bool ShouldSerializeHotbarDismissOnFire() => Kind == MenuKind.Hotbar;

        /// <summary>The selection goes back to the middle cell while the bar
        /// is hidden (Steam's Re-Center Each Time, test_param_1, on by
        /// default).</summary>
        [XmlAttribute] public bool HotbarRecenter { get; set; } = true;
        public bool ShouldSerializeHotbarRecenter() => Kind == MenuKind.Hotbar;

        /// <summary>Deep copy. Every clone site (profile apply, slot copy,
        /// editor round-trips) must use this so item lists never alias.</summary>
        public MenuDefinitionEntry Clone()
        {
            var copy = new MenuDefinitionEntry
            {
                DeviceGuid = DeviceGuid,
                MenuId = MenuId,
                Name = Name,
                Kind = Kind,
                HostDescriptor = HostDescriptor,
                HostHalf = HostHalf,
                CustomXDescriptor = CustomXDescriptor,
                CustomYDescriptor = CustomYDescriptor,
                ClickDescriptor = ClickDescriptor,
                LayerMask = LayerMask,
                FireType = FireType,
                CellCount = CellCount,
                // Was the one persisted [XmlAttribute] this Clone did not
                // carry, out of 30. Every profile snapshot / apply and every
                // Copy From Slot silently reset In-Menu Sensitivity to its
                // 100 default and then persisted the 100.
                SensitivityPercent = SensitivityPercent,
                HasCenter = HasCenter,
                ShowLabels = ShowLabels,
                PosXPercent = PosXPercent,
                PosYPercent = PosYPercent,
                ScalePercent = ScalePercent,
                OpacityPercent = OpacityPercent,
                EngageDeadzonePercent = EngageDeadzonePercent,
                Enabled = Enabled,
                LayerHoldsOpen = LayerHoldsOpen,
                ShowOnWebController = ShowOnWebController,
                KeyboardLayout = KeyboardLayout,
                OpenDescriptor = OpenDescriptor,
                OpenDeviceGuid = OpenDeviceGuid,
                OpenAndDescriptor = OpenAndDescriptor,
                OpenAndDeviceGuid = OpenAndDeviceGuid,
                OpenThreshold = OpenThreshold,
                OpenPress = OpenPress,
                OpenPressMs = OpenPressMs,
                OpenOnTextFocus = OpenOnTextFocus,
                TypesThrough = TypesThrough,
                FunctionRow = FunctionRow,
                Suggestions = Suggestions,
                Symbols = Symbols,
                HotbarShowDescriptor = HotbarShowDescriptor,
                HotbarPreviousDescriptor = HotbarPreviousDescriptor,
                HotbarNextDescriptor = HotbarNextDescriptor,
                HotbarFireDescriptor = HotbarFireDescriptor,
                HotbarWrap = HotbarWrap,
                HotbarDismissOnFire = HotbarDismissOnFire,
                HotbarRecenter = HotbarRecenter,
            };
            if (KeyboardControls != null)
                foreach (var c in KeyboardControls)
                    if (c != null) copy.KeyboardControls.Add(c.Clone());
            if (Items != null)
            {
                foreach (var it in Items)
                {
                    if (it == null) continue;
                    copy.Items.Add(new MenuItemDefinition
                    {
                        Index = it.Index,
                        Label = it.Label,
                        VirtualKey = it.VirtualKey,
                        XboxButtons = it.XboxButtons,
                        ExtendedButton = it.ExtendedButton,
                        MacroName = it.MacroName,
                        OpenMenuId = it.OpenMenuId,
                        Icon = it.Icon,
                        IconScalePercent = it.IconScalePercent,
                    });
                }
            }
            return copy;
        }
    }
}
