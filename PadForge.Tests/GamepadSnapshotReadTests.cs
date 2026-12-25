using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using PadForge.Engine;
using static SDL3.SDL;

namespace PadForge.Tests;

/// <summary>
/// A gamepad's controls read from one SDL_GetGamepadSnapshot against the
/// single getters the wrapper called before (hifihedgehog/SDL#58). One pad
/// state answers both: the getters as SDL answers them, and the snapshot as
/// SDL fills it from the same values. The old read below is the wrapper's
/// GetGamepadState at 4702f18cb, its controls part, with each SDL call
/// turned into a call on the pad.
/// </summary>
public sealed class GamepadSnapshotReadTests
{
    /// <summary>A gamepad's values as SDL's getters return them.</summary>
    private sealed class Pad
    {
        public readonly short[] Axes = new short[6];
        public ulong Buttons;
        public int JoystickButtonCount;
        public readonly bool[] JoystickButtons = new bool[400];

        public short GetGamepadAxis(int axis) => axis >= 0 && axis < 6 ? Axes[axis] : (short)0;
        public bool GetGamepadButton(int button) => button >= 0 && button < 64 && ((Buttons >> button) & 1) != 0;
        public bool GetJoystickButton(int button) => button >= 0 && button < JoystickButtonCount && JoystickButtons[button];

        /// <summary>The snapshot SDL_GetGamepadSnapshot fills: the axes and
        /// buttons the getters give, and the first 256 joystick buttons.</summary>
        public SDL_GamepadSnapshot Snapshot()
        {
            var s = new SDL_GamepadSnapshot
            {
                connected = 1,
                axis0 = GetGamepadAxis(0),
                axis1 = GetGamepadAxis(1),
                axis2 = GetGamepadAxis(2),
                axis3 = GetGamepadAxis(3),
                axis4 = GetGamepadAxis(4),
                axis5 = GetGamepadAxis(5),
                num_joystick_buttons = JoystickButtonCount,
            };
            for (int b = 0; b <= SDL_GAMEPAD_BUTTON_MISC6; b++)
                if (GetGamepadButton(b)) s.buttons |= 1UL << b;
            var words = new ulong[4];
            for (int i = 0; i < Math.Min(JoystickButtonCount, SDL_GamepadSnapshot.JoystickButtonCount); i++)
                if (GetJoystickButton(i)) words[i / 64] |= 1UL << (i % 64);
            s.joystick_buttons0 = words[0];
            s.joystick_buttons1 = words[1];
            s.joystick_buttons2 = words[2];
            s.joystick_buttons3 = words[3];
            return s;
        }
    }

    private static readonly int[] ExtendedButtons =
    {
        SDL_GAMEPAD_BUTTON_MISC1, SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1, SDL_GAMEPAD_BUTTON_LEFT_PADDLE1,
        SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2, SDL_GAMEPAD_BUTTON_LEFT_PADDLE2, SDL_GAMEPAD_BUTTON_TOUCHPAD,
        SDL_GAMEPAD_BUTTON_MISC2, SDL_GAMEPAD_BUTTON_MISC3, SDL_GAMEPAD_BUTTON_MISC4,
        SDL_GAMEPAD_BUTTON_MISC5, SDL_GAMEPAD_BUTTON_MISC6,
    };

    /// <summary>GetGamepadState at 4702f18cb, the axes, buttons, raw
    /// buttons and D-pad, with the extra raw axes left out (they stay on
    /// SDL_GetJoystickAxis in both).</summary>
    private static void OldReadControls(Pad p, CustomInputState state, bool[] extPresent, bool hasTouchpad,
        int rawCount, HashSet<int> mappedRaw)
    {
        short lx = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_LEFTX);
        short ly = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_LEFTY);
        short rx = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_RIGHTX);
        short ry = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_RIGHTY);
        state.Axis[0] = (ushort)(lx - short.MinValue);
        state.Axis[1] = (ushort)(ly - short.MinValue);
        state.Axis[3] = (ushort)(rx - short.MinValue);
        state.Axis[4] = (ushort)(ry - short.MinValue);
        short lt = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_LEFT_TRIGGER);
        short rt = p.GetGamepadAxis(SDL_GAMEPAD_AXIS_RIGHT_TRIGGER);
        state.Axis[2] = (int)(lt * 65535L / 32767);
        state.Axis[5] = (int)(rt * 65535L / 32767);

        state.Buttons[0] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_SOUTH);
        state.Buttons[1] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_EAST);
        state.Buttons[2] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_WEST);
        state.Buttons[3] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_NORTH);
        state.Buttons[4] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_LEFT_SHOULDER);
        state.Buttons[5] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER);
        state.Buttons[6] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_BACK);
        state.Buttons[7] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_START);
        state.Buttons[8] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_LEFT_STICK);
        state.Buttons[9] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_RIGHT_STICK);
        state.Buttons[10] = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_GUIDE);
        if (state.Buttons[6] && state.Buttons[7] && state.Buttons[10])
            state.Buttons[10] = false;

        for (int pos = 11; pos <= 21; pos++)
        {
            if (pos == 16 && hasTouchpad) continue;
            if (extPresent != null && !extPresent[pos]) continue;
            state.Buttons[pos] = p.GetGamepadButton(ExtendedButtons[pos - 11]);
        }

        for (int i = 22; i < rawCount && i < CustomInputState.MaxButtons; i++)
        {
            if (mappedRaw != null && mappedRaw.Contains(i))
                continue;
            state.Buttons[i] = p.GetJoystickButton(i);
        }

        bool up = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_DPAD_UP);
        bool down = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_DPAD_DOWN);
        bool left = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_DPAD_LEFT);
        bool right = p.GetGamepadButton(SDL_GAMEPAD_BUTTON_DPAD_RIGHT);
        state.Povs[0] = SdlDeviceWrapper.DpadToCentidegrees(up, down, left, right);
    }

    private static short RandomAxis(Random r) => r.Next(8) switch
    {
        0 => short.MinValue,
        1 => short.MaxValue,
        2 => 0,
        3 => -1,
        _ => (short)r.Next(short.MinValue, short.MaxValue + 1),
    };

    /// <summary>Every control both reads write matches, over pads of many
    /// shapes: absent extended positions or none probed, a touchpad or none,
    /// raw button counts past 256, mapped raw buttons, Back, Start and Guide
    /// held together, and the D-pad's every combination.</summary>
    [Fact]
    public void TheSnapshotRead_MatchesTheSingleGetters_OnTheSameStates()
    {
        var r = new Random(58);
        for (int round = 0; round < 5000; round++)
        {
            var pad = new Pad();
            for (int a = 0; a < 6; a++) pad.Axes[a] = RandomAxis(r);
            pad.Buttons = (ulong)r.NextInt64() & ((1UL << (SDL_GAMEPAD_BUTTON_MISC6 + 1)) - 1);
            if (round % 7 == 0)
                pad.Buttons |= (1UL << SDL_GAMEPAD_BUTTON_BACK) | (1UL << SDL_GAMEPAD_BUTTON_START) | (1UL << SDL_GAMEPAD_BUTTON_GUIDE);
            pad.JoystickButtonCount = r.Next(5) switch { 0 => 0, 1 => r.Next(1, 23), 2 => 256, 3 => r.Next(257, 400), _ => r.Next(23, 256) };
            for (int i = 0; i < pad.JoystickButtons.Length; i++) pad.JoystickButtons[i] = r.Next(2) == 0;

            bool[] extPresent = null;
            if (r.Next(3) != 0)
            {
                extPresent = new bool[22];
                for (int pos = 11; pos <= 21; pos++) extPresent[pos] = r.Next(2) == 0;
            }
            bool hasTouchpad = r.Next(2) == 0;
            int rawCount = r.Next(4) == 0 ? pad.JoystickButtonCount + r.Next(-3, 4) : pad.JoystickButtonCount;
            HashSet<int> mapped = null;
            if (r.Next(3) != 0)
            {
                mapped = new HashSet<int>();
                for (int k = 0; k < 12; k++) mapped.Add(r.Next(0, 300));
            }

            var oldState = new CustomInputState();
            var newState = new CustomInputState();
            OldReadControls(pad, oldState, extPresent, hasTouchpad, rawCount, mapped);
            var snapshot = pad.Snapshot();
            SdlDeviceWrapper.ReadSnapshotControls(in snapshot, newState, extPresent, hasTouchpad, rawCount, mapped);

            Assert.Equal(oldState.Axis, newState.Axis);
            Assert.Equal(oldState.Buttons, newState.Buttons);
            Assert.Equal(oldState.Povs, newState.Povs);
            Assert.Equal(oldState.Sliders, newState.Sliders);

            // The primary touchpad click, as the touchpad block picked it.
            bool mappedClick = r.Next(2) == 0;
            bool pressureClick = r.Next(2) == 0;
            bool oldClick = mappedClick ? pad.GetGamepadButton(SDL_GAMEPAD_BUTTON_TOUCHPAD) : pressureClick;
            Assert.Equal(oldClick, SdlDeviceWrapper.PrimaryTouchpadClick(in snapshot, mappedClick, pressureClick));
        }
    }

    /// <summary>A Wii Remote with an extension: the extension has the
    /// gamepad's positions, and the remote's own A, B, 1, 2, Plus, Minus and
    /// Home, which the driver posts raw at 15 to 21, read at 32 to 38. Their
    /// raw numbers are the gamepad's extended buttons, which stay as they are.
    /// Any other gamepad with 26 raw buttons reads nothing there.</summary>
    [Fact]
    public void AWiiRemotesOwnButtons_ReadBesideItsExtension()
    {
        // The Taiko drum's mapping: two stick buttons, no menu button.
        var mapped = new HashSet<int> { 7, 8 };
        for (int own = 0; own < WiiRemoteIdentity.OwnButtonCount; own++)
        {
            var pad = new Pad { JoystickButtonCount = 26 };
            pad.JoystickButtons[WiiRemoteIdentity.OwnButtonsRaw + own] = true;
            var snapshot = pad.Snapshot();
            var remote = new CustomInputState();
            SdlDeviceWrapper.ReadSnapshotControls(in snapshot, remote, new bool[22], false, 26, mapped, wiiRemoteButtons: true);
            for (int i = 0; i < remote.Buttons.Length; i++)
                Assert.Equal(i == WiiRemoteIdentity.OwnButtonsPosition + own, remote.Buttons[i]);

            var other = new CustomInputState();
            SdlDeviceWrapper.ReadSnapshotControls(in snapshot, other, new bool[22], false, 26, mapped);
            Assert.DoesNotContain(true, other.Buttons);
        }
        // The turntable has raw buttons up to 31, and none of them moves.
        var table = new Pad { JoystickButtonCount = 32 };
        table.JoystickButtons[31] = true;
        var tableSnapshot = table.Snapshot();
        var state = new CustomInputState();
        SdlDeviceWrapper.ReadSnapshotControls(in tableSnapshot, state, new bool[22], false, 32, mapped, wiiRemoteButtons: true);
        Assert.True(state.Buttons[31]);
        Assert.Equal(1, System.Linq.Enumerable.Count(state.Buttons, b => b));
    }

    /// <summary>A gamepad whose snapshot fails or says it is detached reads
    /// as null, before a pooled state is touched, as SDL_JoystickConnected
    /// returning false did. The test host runs no SDL, so the check is read
    /// from the source.</summary>
    [Fact]
    public void ADetachedGamepad_ReadsAsNull()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
            d = d.Parent;
        Assert.NotNull(d);
        string source = File.ReadAllText(Path.Combine(d.FullName, "PadForge.Engine", "Common", "SdlDeviceWrapper.cs"))
            .Replace("\r\n", "\n");
        int read = source.IndexOf("public CustomInputState GetCurrentState(bool forceRaw = false)", StringComparison.Ordinal);
        int end = source.IndexOf("\n        }\n", read, StringComparison.Ordinal);
        Assert.True(read >= 0 && end > read);
        string body = source.Substring(read, end - read);
        const string refusal =
            "                if (!SDL_GetGamepadSnapshot(GameController, out snapshot) || snapshot.connected == 0)\n"
            + "                    return null;\n";
        int check = body.IndexOf(refusal, StringComparison.Ordinal);
        Assert.True(check >= 0, "the gamepad read does not refuse a failed or detached snapshot");
        int pooled = body.IndexOf("GetGamepadState(in snapshot)", StringComparison.Ordinal);
        Assert.True(pooled > check, "the refusal must come before the pooled read");
    }

    /// <summary>The touchpad block takes the click from the snapshot's
    /// touchpad bit, which is what SDL_GetGamepadButton gave it.</summary>
    [Fact]
    public void EachSnapshotBit_ReadsAsItsGetter()
    {
        var r = new Random(20);
        for (int round = 0; round < 500; round++)
        {
            var pad = new Pad
            {
                Buttons = (ulong)r.NextInt64() & ((1UL << (SDL_GAMEPAD_BUTTON_MISC6 + 1)) - 1),
                JoystickButtonCount = r.Next(0, 400),
            };
            for (int i = 0; i < pad.JoystickButtons.Length; i++) pad.JoystickButtons[i] = r.Next(2) == 0;
            for (int a = 0; a < 6; a++) pad.Axes[a] = RandomAxis(r);
            var s = pad.Snapshot();
            for (int b = -1; b <= 64; b++) Assert.Equal(pad.GetGamepadButton(b), s.Button(b));
            for (int i = -1; i <= 256; i++)
                Assert.Equal(i < SDL_GamepadSnapshot.JoystickButtonCount && pad.GetJoystickButton(i), s.JoystickButton(i));
            for (int a = -1; a <= 6; a++) Assert.Equal(pad.GetGamepadAxis(a), s.Axis(a));
        }
    }

    /// <summary>The layout the fork's compile-time asserts pin
    /// (SDL_gamepad.c:4578-4582): 64 bytes, the axes at 2, the buttons at
    /// 16, the joystick button count at 24, the joystick buttons at 32.</summary>
    [Fact]
    public void TheSnapshot_HasTheForksLayout()
    {
        Assert.Equal(64, Marshal.SizeOf<SDL_GamepadSnapshot>());
        Assert.Equal(0, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.connected)));
        Assert.Equal(2, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.axis0)));
        Assert.Equal(12, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.axis5)));
        Assert.Equal(16, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.buttons)));
        Assert.Equal(24, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.num_joystick_buttons)));
        Assert.Equal(32, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.joystick_buttons0)));
        Assert.Equal(56, (int)Marshal.OffsetOf<SDL_GamepadSnapshot>(nameof(SDL_GamepadSnapshot.joystick_buttons3)));
    }
}
