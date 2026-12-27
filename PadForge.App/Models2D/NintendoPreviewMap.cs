// Hand-written. Lives in its OWN file on purpose: it used to sit at the tail
// of ControllerOverlayLayout.cs, which tools/overlay_positions.py OVERWRITES
// wholesale, so every regeneration silently deleted this class.
namespace PadForge.Models2D;

/// <summary>
/// Two-way translation between the preview element grammar (the Xbox-style
/// TargetNames the 2D/3D preview art, hit zones, quadrant emitter, and
/// annotation anchors all speak) and a lettered Extended slot's raw mapping
/// grid (RawBtn / RawAxis / RawPov rows). Axis names map mechanically with
/// the Neg suffix preserved: the quadrant emitter speaks screen convention
/// (positive Y = down), which is also HID wire convention, so no direction
/// crossing is needed (the gamepad path's Step 3 inversion is XInput-only).
///
/// The class keeps its original name, but it is the raw wire map for EVERY
/// profile family whose rows carry real control names rather than "Button
/// N": the two Nintendo families, the three Valve families and SInput. A family is
/// a wire: every raw index means the same control on every profile in it,
/// and nothing else can be assumed across families.
///
/// The button table FORKS BY FAMILY, and not merely by length. The original
/// Pro Controller reports its D-pad as a HID hat switch and ends at Capture;
/// the Switch 2 Pro reports its D-pad as four discrete buttons, puts the
/// right-hand controls before the left-hand ones, and carries GR / GL / C.
/// The Valve pads add trackpad clicks, rear grips or paddles and the Quick
/// Access button, and the 2015 pad has one stick where the others have two.
/// Feeding a pad through another family's table lights the wrong art and
/// binds the wrong wire.
///
/// THIS FILE IS THE ONLY PLACE ANY OF THESE WIRE ORDERS IS WRITTEN DOWN. The
/// Switch order was once copied into five consumers, each copy silently
/// went stale for the Switch 2 Pro, and each produced its own visible bug.
/// Add a family here and nowhere else. The Valve frame packers resolve their
/// slots through <see cref="IndexOf"/> for the same reason.
/// </summary>
public static class NintendoPreviewMap
{
    // Index = raw button number on the switch-pro wire: face B A Y X, L R,
    // ZL ZR (digital), Minus Plus, stick clicks, Home, Capture.
    private static readonly string[] PreviewBySwitchProBtn =
    {
        "ButtonB", "ButtonA", "ButtonY", "ButtonX",           // 0-3
        "LeftShoulder", "RightShoulder",                       // 4-5  L R
        "LeftTrigger", "RightTrigger",                         // 6-7  ZL ZR (digital)
        "ButtonBack", "ButtonStart",                           // 8-9  Minus Plus
        "LeftThumbButton", "RightThumbButton",                 // 10-11
        "ButtonGuide", "ButtonShare",                          // 12-13 Home Capture
    };

    // Index = raw button number on the switch2-pro wire. Order is the field
    // list of the profile's report 0x09 button masks, byte 3 then 4 then 5.
    private static readonly string[] PreviewBySwitch2ProBtn =
    {
        "ButtonB", "ButtonA", "ButtonY", "ButtonX",            // 0-3
        "RightShoulder", "RightTrigger",                        // 4-5  R ZR
        "ButtonStart", "RightThumbButton",                      // 6-7  Plus RS
        "DPadDown", "DPadRight", "DPadLeft", "DPadUp",          // 8-11 D-pad, as discrete buttons
        "LeftShoulder", "LeftTrigger",                          // 12-13 L ZL
        "ButtonBack", "LeftThumbButton",                        // 14-15 Minus LS
        "ButtonGuide", "ButtonShare",                           // 16-17 Home Capture
        "RightPaddle", "LeftPaddle",                            // 18-19 GR GL
        "ButtonC",                                              // 20    C
    };

    // Steam Deck (steam-deck, steam-deck-composite). This is the automap
    // slot space the Deck frame packer was authored against: A0 B1 X2 Y3
    // LB4 RB5 View6 Menu7 LS8 RS9 Steam10 QAM11, then the rear buttons in
    // SDL's R1 L1 R2 L2 order (Paddle1 = R4, Paddle2 = L4, Paddle3 = R5,
    // Paddle4 = L5, the translator convention the 3D model uses too), then
    // the two pad clicks, then the capacitive stick tops. Those two came
    // with HIDMaestro 1.12.0, which names their bits, and SDL reads them as
    // SDL_GAMEPAD_CAPSENSE_LEFT_STICK and _RIGHT_STICK. Append only: a
    // saved binding names its slot by index. The D-pad is a hat on this
    // wire.
    private static readonly string[] PreviewByDeckBtn =
    {
        "ButtonA", "ButtonB", "ButtonX", "ButtonY",            // 0-3
        "LeftShoulder", "RightShoulder",                        // 4-5  L1 R1
        "ButtonBack", "ButtonStart",                            // 6-7  View Menu
        "LeftThumbButton", "RightThumbButton",                  // 8-9  L3 R3
        "ButtonGuide", "ButtonQuickAccess",                     // 10-11 Steam QAM
        "Paddle1", "Paddle2", "Paddle3", "Paddle4",             // 12-15 R4 L4 R5 L5
        "LeftTouchpadClick", "RightTouchpadClick",              // 16-17
        "LeftStickTouch", "RightStickTouch",                    // 18-19 capacitive
    };

    // Steam Controller 2015 (steam-controller, steam-controller-composite).
    // One stick, so no right stick click; the right pad rides the right
    // stick axes. Two rear grips. The left pad's four directional click
    // zones are the "D-pad", a hat on this wire (SDL_hidapi_steam.c's
    // STEAM_DPAD_* masks are the left pad's quadrant bits).
    private static readonly string[] PreviewBySteamControllerBtn =
    {
        "ButtonA", "ButtonB", "ButtonX", "ButtonY",            // 0-3
        "LeftShoulder", "RightShoulder",                        // 4-5  bumpers
        "ButtonBack", "ButtonStart",                            // 6-7  the < and > buttons
        "LeftThumbButton",                                      // 8    stick click
        "ButtonGuide",                                          // 9    Steam
        "LeftGrip", "RightGrip",                                // 10-11
        "LeftTouchpadClick", "RightTouchpadClick",              // 12-13
    };

    /// <summary>Roles that share a wire slot with another role.
    ///
    /// <para>The 2015 pad's right click is ONE bit doing TWO jobs, and SDL
    /// reports it as both: SDL_GAMEPAD_BUTTON_RIGHT_STICK
    /// (SDL_hidapi_steam.c 1705) AND the right touchpad's click on the
    /// touchpad surface (1663), from the same
    /// STEAM_BUTTON_RIGHTPAD_CLICKED_MASK. The pad is the right stick, so
    /// clicking it is the right stick button, and it is still the pad's
    /// click.</para>
    ///
    /// <para>The TABLE names the slot once, so the grid gets one row per
    /// wire bit and the pad click keeps its own row. The alias is what lets
    /// the stick button reach that same row: a preview or a model can name
    /// either role and land on the same RawBtn.</para></summary>
    private static readonly Dictionary<Family, Dictionary<string, string>> Aliases = new()
    {
        [Family.SteamController] = new()
        {
            ["RightThumbButton"] = "RightTouchpadClick",
        },
    };

    /// <summary>The art a role lights when the previews flash it for
    /// recording. A capacitive stick top has no art of its own, so it flashes
    /// its stick's cap, the part a touch preview washes. Every other role,
    /// grip touch included, is its own art or has none.</summary>
    public static string ArtRole(string role) => role switch
    {
        "LeftStickTouch" => "LeftThumbButton",
        "RightStickTouch" => "RightThumbButton",
        _ => role,
    };

    /// <summary>The role a wire slot is actually named, resolving an alias.
    /// Returns the name unchanged when the family has no alias for it.</summary>
    public static string ResolveAlias(string profileId, string previewName)
        => previewName != null
           && Aliases.TryGetValue(FamilyOf(profileId), out var map)
           && map.TryGetValue(previewName, out var real)
            ? real : previewName;

    /// <summary>The place two controls share on a wire: its raw target, the
    /// role the table names it by, and the role that reaches it by its alias
    /// (<see cref="Aliases"/>).</summary>
    public sealed record SharedPlace(string Raw, string Named, string Shares);

    /// <summary>The shared place of a profile's wire, the 2015 Steam
    /// Controller's right click. Null on every other wire, where each control
    /// has a place of its own.</summary>
    public static SharedPlace SharedPlaceOf(string profileId)
    {
        if (!Aliases.TryGetValue(FamilyOf(profileId), out var map)) return null;
        var (shares, named) = map.Single();
        return new SharedPlace(ToRaw(named, profileId), named, shares);
    }

    // Steam Controller 2026 (steam-controller-2). Two sticks, a real D-pad
    // reported as four buttons (sc2-research HID_REPORT_FORMAT.md, the
    // TritonButtons table, verbatim from SDL3's controller_structs.h), four
    // rear buttons in the same R4 L4 R5 L5 order as the Deck, Quick Access,
    // then the capacitive stick tops and grips, appended with HIDMaestro
    // 1.12.0 (SDL_hidapi_steam_triton.c reads them as
    // SDL_GAMEPAD_CAPSENSE_*). Append only, as on the Deck.
    private static readonly string[] PreviewBySteamController2Btn =
    {
        "ButtonA", "ButtonB", "ButtonX", "ButtonY",            // 0-3
        "LeftShoulder", "RightShoulder",                        // 4-5
        "ButtonBack", "ButtonStart",                            // 6-7  View Menu
        "LeftThumbButton", "RightThumbButton",                  // 8-9  L3 R3
        "ButtonGuide", "ButtonQuickAccess",                     // 10-11 Steam QAM
        "Paddle1", "Paddle2", "Paddle3", "Paddle4",             // 12-15 R4 L4 R5 L5
        "LeftTouchpadClick", "RightTouchpadClick",              // 16-17
        "DPadUp", "DPadDown", "DPadLeft", "DPadRight",          // 18-21 discrete buttons
        "LeftStickTouch", "RightStickTouch",                    // 22-23 capacitive
        "LeftGripTouch", "RightGripTouch",                      // 24-25 capacitive
    };

    // SInput (sinput, #584). The order is the wire's own bit order, report
    // 0x01 bytes 3 to 5 (SINPUT-LIB-HID include/sinput_lib_types.h:222-283,
    // which SDL reads in that order, SDL_hidapi_sinput.c:842-864), less the
    // two digital trigger bits, which the packer sets at the analog pull as
    // the Valve packers do (TriggerClickPull). The paddles take SDL's names:
    // the left paddle 1 bit is SDL's paddle2, LEFT_PADDLE1, Paddle2 here, as
    // SDL's SInput mapping binds it (SDL_gamepad.c:1082-1084 and 1111-1113,
    // names at 2061-2064). The D-pad is four buttons on this wire. Append
    // only, as on the Valve tables.
    private static readonly string[] PreviewBySInputBtn =
    {
        "ButtonA", "ButtonB", "ButtonX", "ButtonY",            // 0-3   south east west north
        "DPadUp", "DPadDown", "DPadLeft", "DPadRight",          // 4-7   discrete buttons
        "LeftThumbButton", "RightThumbButton",                  // 8-9
        "LeftShoulder", "RightShoulder",                        // 10-11
        "Paddle2", "Paddle1",                                   // 12-13 L4 R4
        "ButtonStart", "ButtonBack",                            // 14-15
        "ButtonGuide", "ButtonShare",                           // 16-17 guide, misc 1
        "Paddle4", "Paddle3",                                   // 18-19 L5 R5
        "LeftTouchpadClick", "RightTouchpadClick",              // 20-21
    };

    // Nintendo pads have no analog triggers, so ComputeAxisLayout packs the
    // two sticks at 0-3 with nothing between them.
    private static readonly string[] PreviewByNintendoAxis =
    {
        "LeftThumbAxisX", "LeftThumbAxisY",
        "RightThumbAxisX", "RightThumbAxisY",
    };

    // Valve pads carry two sticks and two analog triggers, which
    // ComputeAxisLayout interleaves as [LX LY LT | RX RY RT], the same order
    // the automap and the frame packers use. On the 2015 pad "RightThumb"
    // is the right trackpad ridden as a stick. SInput's two sticks and two
    // analog triggers take the same table.
    private static readonly string[] PreviewByValveAxis =
    {
        "LeftThumbAxisX", "LeftThumbAxisY", "LeftTrigger",
        "RightThumbAxisX", "RightThumbAxisY", "RightTrigger",
    };

    /// <summary>A wire family. Every profile in a family shares one raw
    /// index space; none is shared across families.</summary>
    public enum Family { None, SwitchPro, Switch2Pro, SteamDeck, SteamController, SteamController2, SInput }

    private static bool Starts(string id, string prefix) =>
        !string.IsNullOrEmpty(id) && id.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase);

    /// <summary>The wire family of a profile id, or None for a profile whose
    /// rows are numbered. Order matters: "steam-controller-2" starts with
    /// "steam-controller".</summary>
    public static Family FamilyOf(string profileId)
    {
        if (string.IsNullOrEmpty(profileId)) return Family.None;
        if (Starts(profileId, "switch2-pro")) return Family.Switch2Pro;
        // The original Pro Controller on either descriptor: Bluetooth's, and
        // the USB one HIDMaestro 2.0.0 added, whose buttons are the same and
        // whose right stick sits on Z and Rz.
        if (string.Equals(profileId, "switch-pro", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(profileId, "switch-pro-usb", System.StringComparison.OrdinalIgnoreCase)) return Family.SwitchPro;
        if (Starts(profileId, "steam-deck")) return Family.SteamDeck;
        if (Starts(profileId, "steam-controller-2")) return Family.SteamController2;
        if (Starts(profileId, "steam-controller")) return Family.SteamController;
        if (Starts(profileId, "sinput")) return Family.SInput;
        return Family.None;
    }

    /// <summary>True for any profile whose grid rows carry real control
    /// names and whose raw indices are resolved through this map.</summary>
    public static bool IsLettered(string profileId) => FamilyOf(profileId) != Family.None;

    /// <summary>True for the three Valve families.</summary>
    public static bool IsValve(string profileId) => FamilyOf(profileId) is
        Family.SteamDeck or Family.SteamController or Family.SteamController2;

    /// <summary>True for the wires whose rows are the Valve roles: the three
    /// Valve families and SInput (#584). SInput's controls are the same Xbox
    /// names, two analog triggers, two touchpads and an IMU, so it takes the
    /// Valve automap, grid, touchpad and motion paths. Every decision that
    /// reads a Valve wire's roles asks this rather than <see cref="IsValve"/>.</summary>
    public static bool UsesValveRoles(string profileId) => FamilyOf(profileId) is
        Family.SteamDeck or Family.SteamController or Family.SteamController2 or Family.SInput;

    /// <summary>True for the SInput wire.</summary>
    public static bool IsSInput(string profileId) => FamilyOf(profileId) == Family.SInput;

    private static bool IsSwitch2(string profileId) => FamilyOf(profileId) == Family.Switch2Pro;

    /// <summary>True when the two profiles share a wire: every raw button
    /// index means the same control on both, so existing raw targets need
    /// no translation between them.</summary>
    public static bool SameWireFamily(string profileIdA, string profileIdB) =>
        FamilyOf(profileIdA) == FamilyOf(profileIdB);

    /// <summary>True when two slots whose raw positions carry roles are
    /// read through the same tables, so a raw index names the same control
    /// on both. An id that names no wire is read through the original Pro
    /// Controller's tables (<see cref="ButtonTable"/>), so it shares them
    /// with "switch-pro" and with any other such id, where
    /// <see cref="SameWireFamily"/> sets the two apart.</summary>
    public static bool SameWireTables(string profileIdA, string profileIdB) =>
        ReferenceEquals(ButtonTable(profileIdA), ButtonTable(profileIdB))
        && ReferenceEquals(AxisTable(profileIdA), AxisTable(profileIdB));

    /// <summary>The wire table for a profile. Each family gets its own;
    /// an unlettered or unrecognized id falls back to the original Pro
    /// Controller's, which is the safe answer for a null.</summary>
    public static string[] ButtonTable(string profileId) => FamilyOf(profileId) switch
    {
        Family.Switch2Pro => PreviewBySwitch2ProBtn,
        Family.SteamDeck => PreviewByDeckBtn,
        Family.SteamController => PreviewBySteamControllerBtn,
        Family.SteamController2 => PreviewBySteamController2Btn,
        Family.SInput => PreviewBySInputBtn,
        _ => PreviewBySwitchProBtn,
    };

    /// <summary>The axis table for a profile: raw axis index to preview
    /// element. Valve pads and SInput interleave their analog triggers.
    /// Nintendo pads have none.</summary>
    public static string[] AxisTable(string profileId) =>
        UsesValveRoles(profileId) ? PreviewByValveAxis : PreviewByNintendoAxis;

    /// <summary>Stick count the raw surface has to be sized for. Two on
    /// every family: the 2015 pad has one physical stick and rides its
    /// right trackpad as the other.</summary>
    public static int StickCount(string profileId) => 2;

    /// <summary>Analog trigger count on the wire (zero on Nintendo, whose
    /// ZL / ZR are buttons).</summary>
    public static int TriggerCount(string profileId) => UsesValveRoles(profileId) ? 2 : 0;

    /// <summary>Number of role-mapped buttons on a profile's wire. Sizes
    /// every raw surface: grid rows, SOCD bounds, macro pickers.</summary>
    public static int ButtonCount(string profileId) => ButtonTable(profileId).Length;

    /// <summary>Wire index of a preview role, or -1 when the pad has no such
    /// control. Callers author against ROLES and let this resolve the index,
    /// which is what keeps a second wire order from being written down.</summary>
    public static int IndexOf(string profileId, string previewName)
    {
        if (string.IsNullOrEmpty(previewName)) return -1;
        previewName = ResolveAlias(profileId, previewName);
        var table = ButtonTable(profileId);
        for (int i = 0; i < table.Length; i++)
            if (table[i] == previewName) return i;
        return -1;
    }

    /// <summary>Wire axis index of a preview axis role, or -1.</summary>
    public static int AxisIndexOf(string profileId, string previewName)
    {
        var table = AxisTable(profileId);
        for (int i = 0; i < table.Length; i++)
            if (table[i] == previewName) return i;
        return -1;
    }

    /// <summary>True when the profile reports its D-pad as a HID hat switch
    /// rather than as four discrete buttons. A target that binds the wrong
    /// one binds nothing.</summary>
    public static bool DPadIsHat(string profileId) =>
        IndexOf(profileId, "DPadUp") < 0;

    /// <summary>Preview element name (optionally with a "Neg" suffix on a
    /// stick axis) to the raw grid target. Null when the element has no
    /// raw-surface counterpart.</summary>
    public static string ToRaw(string previewName, string profileId)
    {
        if (string.IsNullOrEmpty(previewName)) return null;

        bool neg = previewName.EndsWith("Neg", System.StringComparison.Ordinal);
        string name = neg ? previewName.Substring(0, previewName.Length - 3) : previewName;

        // Axes first: on a Valve pad "LeftTrigger" is an analog axis, on a
        // Nintendo pad it is a button, and the axis table decides which.
        var axes = AxisTable(profileId);
        for (int i = 0; i < axes.Length; i++)
            if (name == axes[i])
                return neg ? $"RawAxis{i}Neg" : $"RawAxis{i}";
        if (neg) return null;

        var table = ButtonTable(profileId);
        name = ResolveAlias(profileId, name);
        for (int i = 0; i < table.Length; i++)
            if (name == table[i])
                return $"RawBtn{i}";

        // A D-pad the table did not resolve is a hat, on the families that
        // have one. Falling through to a POV row on a pad that spends real
        // buttons on its D-pad would invent a control its wire lacks.
        if (DPadIsHat(profileId)
            && name.StartsWith("DPad", System.StringComparison.Ordinal))
            return "RawPov0" + name.Substring(4);
        return null;
    }

    /// <summary>Rewrite a raw grid target from one profile's wire to
    /// another's, preserving the ROLE. Raw indices are wire-relative, so
    /// without this every existing binding silently changes meaning when the
    /// profile changes: RawBtn8 is Minus on the original Pro Controller and
    /// the D-pad's Down button on the Switch 2 Pro.
    ///
    /// Returns the new target, the input unchanged when the wires agree, or
    /// null when the target pad has no such control (the caller drops the
    /// binding rather than pointing it at wire that is not there). Tuning
    /// keys pass through untouched; axes translate by role, because the
    /// Valve and Nintendo axis tables disagree about where the right stick
    /// sits.</summary>
    public static string TranslateRawTarget(string rawName, string fromProfileId, string toProfileId)
    {
        if (string.IsNullOrEmpty(rawName)) return rawName;
        if (SameWireFamily(fromProfileId, toProfileId)) return rawName;

        bool isButton = rawName.StartsWith("RawBtn", System.StringComparison.Ordinal);
        bool isHat = rawName.StartsWith("RawPov", System.StringComparison.Ordinal);
        bool isAxis = rawName.StartsWith("RawAxis", System.StringComparison.Ordinal);
        if (!isButton && !isHat && !isAxis) return rawName;

        string role = ToPreview(rawName, fromProfileId);
        if (role == null)
        {
            // A button index the OUTGOING wire does not role-map cannot
            // have been authored by its grid: it is an orphan from an
            // earlier translation bug or hand-edited XML. Preserving it
            // would carry it forever and can mint DUPLICATE targets, so a
            // cross-family translation prunes it.
            return null;
        }
        return ToRaw(role, toProfileId);   // null when the target pad lacks the role
    }

    /// <summary>The move of a slot's raw names from one lettered profile's
    /// wire onto another's.</summary>
    public sealed record WireMove(string From, string To)
    {
        /// <summary>A raw target's name on the new wire
        /// (<see cref="TranslateRawTarget"/>), null where that wire has no such
        /// control.</summary>
        public string Of(string rawName) => TranslateRawTarget(rawName, From, To);
    }

    /// <summary>Raw grid target back to the preview element name (Neg
    /// preserved on axes). Null when the raw target has no preview element
    /// (e.g. an out-of-range index).</summary>
    public static string ToPreview(string rawName, string profileId)
    {
        if (string.IsNullOrEmpty(rawName)) return null;

        if (rawName.StartsWith("RawAxis", System.StringComparison.Ordinal))
        {
            var axes = AxisTable(profileId);
            bool neg = rawName.EndsWith("Neg", System.StringComparison.Ordinal);
            string idxStr = rawName.Substring(7, rawName.Length - 7 - (neg ? 3 : 0));
            if (int.TryParse(idxStr, out int i) && i >= 0 && i < axes.Length)
                return neg ? axes[i] + "Neg" : axes[i];
            return null;
        }
        if (rawName.StartsWith("RawBtn", System.StringComparison.Ordinal))
        {
            var table = ButtonTable(profileId);
            if (int.TryParse(rawName.Substring(6), out int i)
                && i >= 0 && i < table.Length)
                return table[i];
            return null;
        }
        if (rawName.StartsWith("RawPov0", System.StringComparison.Ordinal))
            return "DPad" + rawName.Substring(7);
        return null;
    }

    /// <summary>How a position of SDL's gamepad layout is read on a pad: a
    /// button, an axis, or one direction of the D-pad's hat.</summary>
    public enum GamepadInput { Button, Axis, Hat }

    /// <summary>One position of SDL's gamepad layout and the role it takes on
    /// a lettered wire.
    ///
    /// <para><paramref name="Target"/> is the position's target on a gamepad
    /// slot, null where a gamepad slot has none. <paramref name="Input"/> and
    /// <paramref name="Index"/> say where the automap reads the position on a
    /// pad, in SDL's gamepad order. A D-pad direction is read from the hat
    /// and needs no index. The Nintendo role serves both Switch wires and
    /// the Valve roles serve the three Valve wires and SInput's. A wire that
    /// lacks a role binds nothing for it, and of the two Valve roles a wire
    /// has at most one.</para></summary>
    public sealed record GamepadPosition(string Target, GamepadInput Input, int Index,
        string NintendoRole, string ValveRole, string ValveAlternateRole = null)
    {
        /// <summary>The position's roles on a Valve wire or a Nintendo one,
        /// in the order a wire takes them.</summary>
        public IEnumerable<string> Roles(bool valve)
        {
            if (!valve)
            {
                if (NintendoRole != null) yield return NintendoRole;
                yield break;
            }
            if (ValveRole != null) yield return ValveRole;
            if (ValveAlternateRole != null) yield return ValveAlternateRole;
        }
    }

    /// <summary>Where each position of a pad in SDL's gamepad layout lands on
    /// a lettered wire, by placement: south button to south button (owner
    /// direction 2026-07-19), so an Xbox pad's A lands on a Switch pad's B.
    /// The automap binds a pad's inputs by it
    /// (SettingsManager.CreateDefaultPadSetting), and Paste and Copy From
    /// carry a gamepad slot's bindings onto a lettered slot and back by it
    /// (InputService.TranslateTarget), so the two cannot disagree. Misc 1 is
    /// one position with two gamepad targets, the Xbox pad's Share button and
    /// the DualSense's mic button.</summary>
    public static IReadOnlyList<GamepadPosition> GamepadPositions { get; } = new GamepadPosition[]
    {
        new("ButtonA", GamepadInput.Button, 0, "ButtonB", "ButtonA"),               // south
        new("ButtonB", GamepadInput.Button, 1, "ButtonA", "ButtonB"),               // east
        new("ButtonX", GamepadInput.Button, 2, "ButtonY", "ButtonX"),               // west
        new("ButtonY", GamepadInput.Button, 3, "ButtonX", "ButtonY"),               // north
        new("LeftShoulder", GamepadInput.Button, 4, "LeftShoulder", "LeftShoulder"),
        new("RightShoulder", GamepadInput.Button, 5, "RightShoulder", "RightShoulder"),
        new("ButtonBack", GamepadInput.Button, 6, "ButtonBack", "ButtonBack"),     // Minus, View
        new("ButtonStart", GamepadInput.Button, 7, "ButtonStart", "ButtonStart"),  // Plus, Menu
        new("LeftThumbButton", GamepadInput.Button, 8, "LeftThumbButton", "LeftThumbButton"),
        new("RightThumbButton", GamepadInput.Button, 9, "RightThumbButton", "RightThumbButton"),
        new("ButtonGuide", GamepadInput.Button, 10, "ButtonGuide", "ButtonGuide"), // Home, Steam
        // Misc 1 is Quick Access on a Valve wire and Share on SInput's
        // (SDL_gamepad.c:1101-1104 maps SInput's share bit as misc1).
        new("ButtonShare", GamepadInput.Button, 11, "ButtonShare", "ButtonQuickAccess", "ButtonShare"),   // misc 1
        new("ButtonMute", GamepadInput.Button, 11, "ButtonShare", "ButtonQuickAccess", "ButtonShare"),    // misc 1
        new("RightPaddle", GamepadInput.Button, 12, "RightPaddle", "Paddle1", "RightGrip"),
        new("LeftPaddle", GamepadInput.Button, 13, "LeftPaddle", "Paddle2", "LeftGrip"),
        new("RightFunction", GamepadInput.Button, 14, null, "Paddle3"),
        new("LeftFunction", GamepadInput.Button, 15, null, "Paddle4"),
        new(null, GamepadInput.Button, 17, "ButtonC", null),                         // misc 2
        new("LeftThumbAxisX", GamepadInput.Axis, 0, "LeftThumbAxisX", "LeftThumbAxisX"),
        new("LeftThumbAxisY", GamepadInput.Axis, 1, "LeftThumbAxisY", "LeftThumbAxisY"),
        new("LeftTrigger", GamepadInput.Axis, 2, "LeftTrigger", "LeftTrigger"),     // ZL is a button
        new("RightThumbAxisX", GamepadInput.Axis, 3, "RightThumbAxisX", "RightThumbAxisX"),
        new("RightThumbAxisY", GamepadInput.Axis, 4, "RightThumbAxisY", "RightThumbAxisY"),
        new("RightTrigger", GamepadInput.Axis, 5, "RightTrigger", "RightTrigger"),  // ZR is a button
        new("DPadUp", GamepadInput.Hat, 0, "DPadUp", "DPadUp"),
        new("DPadDown", GamepadInput.Hat, 0, "DPadDown", "DPadDown"),
        new("DPadLeft", GamepadInput.Hat, 0, "DPadLeft", "DPadLeft"),
        new("DPadRight", GamepadInput.Hat, 0, "DPadRight", "DPadRight"),
    };

    /// <summary>The raw target a gamepad slot's target lands on, on a
    /// lettered wire: the first of its position's roles the wire has
    /// (<see cref="ToRaw"/>). Null when the wire has none of them, or the
    /// target is no position of SDL's layout.</summary>
    public static string RawForGamepadTarget(string gamepadTarget, string profileId, bool valve)
    {
        if (string.IsNullOrEmpty(gamepadTarget)) return null;
        foreach (var position in GamepadPositions)
        {
            if (!string.Equals(position.Target, gamepadTarget, System.StringComparison.Ordinal)) continue;
            foreach (string role in position.Roles(valve))
                if (ToRaw(role, profileId) is { } raw) return raw;
        }
        return null;
    }

    /// <summary>The gamepad targets whose positions land on a raw target of
    /// a lettered wire (<see cref="RawForGamepadTarget"/>), in the table's
    /// order. Empty when none does.</summary>
    public static List<string> GamepadTargetsForRaw(string rawTarget, string profileId, bool valve)
    {
        var targets = new List<string>();
        if (string.IsNullOrEmpty(rawTarget)) return targets;
        foreach (var position in GamepadPositions)
        {
            if (position.Target == null || targets.Contains(position.Target)) continue;
            if (string.Equals(RawForGamepadTarget(position.Target, profileId, valve), rawTarget,
                    System.StringComparison.Ordinal))
                targets.Add(position.Target);
        }
        return targets;
    }
}
