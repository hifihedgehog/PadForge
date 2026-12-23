namespace PadForge.Engine.RemotePlay;

/// <summary>
/// Where the keys of a PC's keyboard are. A browser names the place
/// (KeyboardEvent.code), whatever the keyboard's own layout has there. Windows
/// knows it by its scan code, and by the E0 flag for the keys that the first
/// PC's keyboard did not have.
///
/// <para>The names and their scan codes are Chromium's
/// (ui/events/keycodes/dom/dom_code_data.inc). Firefox has names of its own for
/// the three volume keys. Power, Sleep and WakeUp are left out: whoever presses
/// one means the device in front of them.</para>
/// </summary>
internal static class PlayKeyPlaces
{
    private const int E0 = 0xE000;

    /// <summary>The key's scan code, with 0xE000 for the E0 flag. 0 for a name
    /// that is no key of a PC.</summary>
    internal static int Of(string code) => s_places.GetValueOrDefault(code);

    private static readonly Dictionary<string, int> s_places = new()
    {
        ["Escape"] = 0x01, ["F1"] = 0x3B, ["F2"] = 0x3C, ["F3"] = 0x3D, ["F4"] = 0x3E, ["F5"] = 0x3F, ["F6"] = 0x40,
        ["F7"] = 0x41, ["F8"] = 0x42, ["F9"] = 0x43, ["F10"] = 0x44, ["F11"] = 0x57, ["F12"] = 0x58,
        ["F13"] = 0x64, ["F14"] = 0x65, ["F15"] = 0x66, ["F16"] = 0x67, ["F17"] = 0x68, ["F18"] = 0x69,
        ["F19"] = 0x6A, ["F20"] = 0x6B, ["F21"] = 0x6C, ["F22"] = 0x6D, ["F23"] = 0x6E, ["F24"] = 0x76,

        ["Backquote"] = 0x29, ["Digit1"] = 0x02, ["Digit2"] = 0x03, ["Digit3"] = 0x04, ["Digit4"] = 0x05, ["Digit5"] = 0x06,
        ["Digit6"] = 0x07, ["Digit7"] = 0x08, ["Digit8"] = 0x09, ["Digit9"] = 0x0A, ["Digit0"] = 0x0B, ["Minus"] = 0x0C,
        ["Equal"] = 0x0D, ["Backspace"] = 0x0E,
        ["Tab"] = 0x0F, ["KeyQ"] = 0x10, ["KeyW"] = 0x11, ["KeyE"] = 0x12, ["KeyR"] = 0x13, ["KeyT"] = 0x14, ["KeyY"] = 0x15,
        ["KeyU"] = 0x16, ["KeyI"] = 0x17, ["KeyO"] = 0x18, ["KeyP"] = 0x19, ["BracketLeft"] = 0x1A, ["BracketRight"] = 0x1B,
        ["Enter"] = 0x1C,
        ["CapsLock"] = 0x3A, ["KeyA"] = 0x1E, ["KeyS"] = 0x1F, ["KeyD"] = 0x20, ["KeyF"] = 0x21, ["KeyG"] = 0x22, ["KeyH"] = 0x23,
        ["KeyJ"] = 0x24, ["KeyK"] = 0x25, ["KeyL"] = 0x26, ["Semicolon"] = 0x27, ["Quote"] = 0x28, ["Backslash"] = 0x2B,
        ["ShiftLeft"] = 0x2A, ["IntlBackslash"] = 0x56, ["KeyZ"] = 0x2C, ["KeyX"] = 0x2D, ["KeyC"] = 0x2E, ["KeyV"] = 0x2F,
        ["KeyB"] = 0x30, ["KeyN"] = 0x31, ["KeyM"] = 0x32, ["Comma"] = 0x33, ["Period"] = 0x34, ["Slash"] = 0x35, ["ShiftRight"] = 0x36,
        ["ControlLeft"] = 0x1D, ["MetaLeft"] = E0 | 0x5B, ["AltLeft"] = 0x38, ["Space"] = 0x39, ["AltRight"] = E0 | 0x38,
        ["MetaRight"] = E0 | 0x5C, ["ContextMenu"] = E0 | 0x5D, ["ControlRight"] = E0 | 0x1D,

        ["PrintScreen"] = E0 | 0x37, ["ScrollLock"] = 0x46, ["Pause"] = 0x45,
        ["Insert"] = E0 | 0x52, ["Home"] = E0 | 0x47, ["PageUp"] = E0 | 0x49, ["Delete"] = E0 | 0x53, ["End"] = E0 | 0x4F,
        ["PageDown"] = E0 | 0x51, ["ArrowUp"] = E0 | 0x48, ["ArrowLeft"] = E0 | 0x4B, ["ArrowDown"] = E0 | 0x50, ["ArrowRight"] = E0 | 0x4D,

        // Windows gives NumLock the flag that no keyboard sends for it. Without it the place is Pause's.
        ["NumLock"] = E0 | 0x45, ["NumpadDivide"] = E0 | 0x35, ["NumpadMultiply"] = 0x37, ["NumpadSubtract"] = 0x4A,
        ["Numpad7"] = 0x47, ["Numpad8"] = 0x48, ["Numpad9"] = 0x49, ["NumpadAdd"] = 0x4E,
        ["Numpad4"] = 0x4B, ["Numpad5"] = 0x4C, ["Numpad6"] = 0x4D, ["NumpadComma"] = 0x7E,
        ["Numpad1"] = 0x4F, ["Numpad2"] = 0x50, ["Numpad3"] = 0x51, ["NumpadEnter"] = E0 | 0x1C,
        ["Numpad0"] = 0x52, ["NumpadDecimal"] = 0x53, ["NumpadEqual"] = 0x59,

        // Japanese, Korean and Brazilian keyboards.
        ["IntlRo"] = 0x73, ["IntlYen"] = 0x7D, ["KanaMode"] = 0x70, ["Convert"] = 0x79, ["NonConvert"] = 0x7B,
        ["Lang1"] = 0x72, ["Lang2"] = 0x71, ["Lang3"] = 0x78, ["Lang4"] = 0x77,

        ["AudioVolumeMute"] = E0 | 0x20, ["AudioVolumeDown"] = E0 | 0x2E, ["AudioVolumeUp"] = E0 | 0x30,
        ["VolumeMute"] = E0 | 0x20, ["VolumeDown"] = E0 | 0x2E, ["VolumeUp"] = E0 | 0x30,
        ["MediaPlayPause"] = E0 | 0x22, ["MediaStop"] = E0 | 0x24, ["MediaTrackPrevious"] = E0 | 0x10, ["MediaTrackNext"] = E0 | 0x19,
        ["MediaSelect"] = E0 | 0x6D, ["Eject"] = E0 | 0x2C, ["LaunchMail"] = E0 | 0x6C, ["LaunchApp1"] = E0 | 0x6B, ["LaunchApp2"] = E0 | 0x21,
        ["BrowserBack"] = E0 | 0x6A, ["BrowserForward"] = E0 | 0x69, ["BrowserRefresh"] = E0 | 0x67, ["BrowserStop"] = E0 | 0x68,
        ["BrowserSearch"] = E0 | 0x65, ["BrowserFavorites"] = E0 | 0x66, ["BrowserHome"] = E0 | 0x32,
        ["Help"] = E0 | 0x3B, ["Undo"] = E0 | 0x08, ["Cut"] = E0 | 0x17, ["Copy"] = E0 | 0x18, ["Paste"] = E0 | 0x0A,
    };
}
