using System;
using System.Linq;
using PadForge.Engine.Data;

namespace PadForge.Engine
{
    /// <summary>
    /// Single source of truth for "does this Wii Remote configuration carry
    /// the IR camera's axes." The SDL fork's Wii driver gives the bare remote,
    /// and the remote with a Nunchuk or a Classic Controller, four IR axes
    /// after the six gamepad axes, and no other configuration
    /// (SDL_hidapi_wii.c, WiiRemoteHasIRCamera). A decoded extension, the
    /// guitar, drum kit, turntable, Taiko drum, the two tablets and the
    /// Shinkansen controller (hifihedgehog/SDL#33 Part 2), spends those axes
    /// on its own controls, and an unknown extension gets none. The names are
    /// the ones the driver gives each configuration
    /// (SDL_hidapi_wii_ext_proto.c, SDL_WiiExt_TypeName). Used by
    /// <see cref="SdlDeviceWrapper"/> for the IR pointer read and by
    /// <c>UserDevice.HasIrCamera</c> for the picker, online or offline.
    /// </summary>
    public static class WiiRemoteIdentity
    {
        public const ushort NintendoVid = 0x057E;

        internal static readonly string[] IrCameraConfigurations =
        {
            "Nintendo Wii Remote",
            "Nintendo Wii Remote with Nunchuk",
            "Nintendo Wii Remote with Classic Controller",
        };

        public static bool CarriesIrCamera(ushort vid, string name)
        {
            if (vid != NintendoVid || string.IsNullOrEmpty(name)) return false;
            string trimmed = name.Trim();
            foreach (string configuration in IrCameraConfigurations)
                if (string.Equals(trimmed, configuration, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>The raw joystick buttons that carry the remote's own B (the
        /// trigger) and Home in a configuration. A bare remote and one with a
        /// Nunchuk post them on the gamepad positions, B as south (0) and Home
        /// as guide (5). With a Classic Controller the Classic takes those
        /// positions, and the remote's buttons stay in the raw block from
        /// misc1 (15): B 16 and Home 21 (SDL_hidapi_wii.c, the extension
        /// switch after HandleNunchuckButtonData, and k_eWiiButtons).</summary>
        public static (int B, int Home) RemoteButtons(string name)
            => string.Equals(name?.Trim(), "Nintendo Wii Remote with Classic Controller", StringComparison.OrdinalIgnoreCase)
                ? (16, 21)
                : (0, 5);

        /// <summary>The raw joystick button of the remote's A. B, 1, 2, Plus,
        /// Minus and Home follow it, and then the D-pad (SDL_hidapi_wii.c,
        /// k_eWiiButtons, which starts at misc1).</summary>
        public const int OwnButtonsRaw = 15;

        /// <summary>A, B, 1, 2, Plus, Minus and Home.</summary>
        public const int OwnButtonCount = 7;

        /// <summary>Where a gamepad read puts them: past the last raw button an
        /// extension has, the turntable's 31. At their raw numbers they would
        /// stand on positions 15 to 21, which are the gamepad's own extended
        /// buttons here.</summary>
        public const int OwnButtonsPosition = 32;

        /// <summary>Whether the driver posts the remote's own buttons beside
        /// those of the extension in it, which no mapping of an extension binds
        /// (SDL_hidapi_wii_ext_proto.c, SDL_WiiExt_GetMapping and GetCaps, 26
        /// raw buttons or more). A bare remote and one with a Nunchuk have
        /// them on the gamepad's positions, and declare 15.</summary>
        public static bool HasOwnButtonsBesideExtension(ushort vid, ushort pid, int rawButtonCount)
            => vid == NintendoVid && pid is 0x0306 or 0x0330 && rawButtonCount >= OwnButtonsRaw + OwnButtonCount;

        /// <summary>Whether a Wii Remote's record lists a control only an
        /// extension has: a stick, a trigger, a shoulder or a stick button.
        /// The remote alone has its seven buttons and the D-pad
        /// (SDL_gamepad.c, the mapping of k_eWiiExtensionControllerType_None).
        /// Null for any other device and for a record that lists nothing. A
        /// Balance Board and a Wii U Pro Controller, which share the remote's
        /// product IDs, always list a stick.</summary>
        public static bool? HasExtensionControls(UserDevice ud)
        {
            if (ud == null || ud.VendorId != NintendoVid || ud.ProdId is not (0x0306 or 0x0330)
                || ud.DeviceObjects is not { Length: > 0 } objects) return null;
            return objects.Any(o => o != null
                && ((o.ObjectType & DeviceObjectTypeFlags.AbsoluteAxis) != 0 && o.InputIndex < 6
                    || (o.ObjectType & DeviceObjectTypeFlags.PushButton) != 0 && o.InputIndex is 4 or 5 or 8 or 9));
        }
    }
}
