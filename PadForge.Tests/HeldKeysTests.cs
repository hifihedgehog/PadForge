using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Keys that Windows calls something else while they are held
    /// (<see cref="HeldKeys"/>), and the Shift that it lets go of for the number pad
    /// (<see cref="NumberPad"/>). The rows are what a keyboard hook and Raw Input
    /// got on Windows 11 from a keyboard, each in the order it came. First stand the
    /// names of the keys that the recording's hook held back. A step is what was
    /// pressed or let go, by the letter of its first name: 8 and 4 of the number
    /// pad with Num Lock on, the two Shifts L and R, the left Ctrl C, a letter K,
    /// Num Lock N, Scroll Lock S, Pause P and Break B. Pause and Scroll Lock go down
    /// as Break while Ctrl is held, and Num Lock as Pause. After a step comes what
    /// arrived for it. An h is an event of the hook with its key and scan code, x
    /// when it is extended. An r is a record of Raw Input.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class HeldKeysTests : IDisposable
    {
        private const int Eight = 0x68, Up = 0x26, LeftShift = 0xA0, LeftCtrl = 0xA2, Q = 0x51, A = 0x41, B = 0x42, F = 0x46;
        private static readonly Dictionary<char, int> s_keys = new()
        {
            ['8'] = Eight, ['4'] = 0x64, ['L'] = LeftShift, ['R'] = 0xA1, ['C'] = LeftCtrl, ['K'] = 0x4B,
            ['N'] = 0x90, ['S'] = 0x91, ['P'] = 0x13, ['B'] = 0x03, ['Q'] = Q,
        };

        private static readonly string[] s_rows =
        [
            "[] 8+ h68.48+ r68.48+ L+ hA0.2A+ r10.2A+ 8- hA0.22A- h26.48- r10.48- r26.48- L- hA0.22A+ hA0.2A- r10.2A- r10.2A-",
            "[] 8+ h68.48+ r68.48+ L+ hA0.2A+ r10.2A+ 8- hA0.22A- h26.48- r10.48- r26.48- K+ hA0.22A+ h4B.25+ r10.25+ r4B.25+ K- h4B.25- r4B.25- L- hA0.2A- r10.2A-",
            "[] 8+ h68.48+ r68.48+ L+ hA0.2A+ r10.2A+ 8- hA0.22A- h26.48- r10.48- r26.48- 4+ hA0.22A+ hA0.22A- r10.4B+ h25.4B+ r10.4B+ r25.4B+ 4- h25.4B- hA0.2A+ r25.4B- r10.4B- L- hA0.2A- r10.2A-",
            "[] L+ hA0.2A+ r10.2A+ 8+ hA0.22A- h26.48+ r10.48+ r26.48+ 4+ hA0.22A+ hA0.22A- r10.4B+ h25.4B+ r10.4B+ r25.4B+ 8- hA0.22A+ hA0.22A- r10.48- h26.48- r10.48- r26.48- 4- hA0.22A+ hA0.22A- r10.4B- h25.4B- r10.4B- r25.4B- L- hA0.22A+ hA0.2A- r10.2A- r10.2A-",
            "[] L+ hA0.2A+ r10.2A+ R+ hA1.36x+ r10.36+ 8+ hA1.236x- h26.48+ r10.48+ r26.48+ 8- h26.48- hA1.36x+ r26.48- r10.48- R- hA1.36x- r10.36- L- hA0.2A- r10.2A-",
            "[] 8+ h68.48+ r68.48+ L+ hA0.2A+ r10.2A+ R+ hA1.36x+ r10.36+ 8- hA1.236x- h26.48- r10.48- r26.48- R- hA1.236x+ hA1.36x- r10.36- r10.36- L- hA0.2A- r10.2A-",
            "[] L+ hA0.2A+ r10.2A+ 8+ hA0.22A- h26.48+ r10.48+ r26.48+ R+ hA0.22A+ hA1.36x+ r10.36+ r10.36+ R- hA1.36x- r10.36- 8- h68.48- r68.48- L- hA0.2A- r10.2A-",
            "[] L+ hA0.2A+ r10.2A+ 8+ hA0.22A- h26.48+ r10.48+ r26.48+ h26.48+ r26.48+ h26.48+ r26.48+ h26.48+ r26.48+ h26.48+ r26.48+ 8- h26.48+ r26.48+ h26.48- hA0.2A+ r26.48- r10.48- L- hA0.2A- r10.2A-",
            "[] 8+ h68.48+ r68.48+ L+ hA0.2A+ r10.2A+ hA0.2A+ r10.2A+ hA0.2A+ r10.2A+ hA0.2A+ r10.2A+ hA0.2A+ r10.2A+ 8- hA0.2A+ hA0.22A- r10.2A+ h26.48- r10.48- r26.48- 8+ h26.48+ r26.48+ 8- h26.48- hA0.2A+ r26.48- r10.48- L- hA0.2A- r10.2A-",
            "[] R+ hA1.36x+ r10.36+ 8+ hA1.236x- h26.48+ r10.48+ r26.48+ 8- h26.48- hA1.36x+ r26.48- r10.48- R- hA1.36x- r10.36-",
            "[] 8+ h68.48+ r68.48+ R+ hA1.36x+ r10.36+ 8- hA1.236x- h26.48- r10.48- r26.48- R- hA1.236x+ hA1.36x- r10.36- r10.36-",
            "[] R+ hA1.36x+ r10.36+ 8+ hA1.236x- h26.48+ r10.48+ r26.48+ R- hA1.236x+ hA1.36x- r10.36- r10.36- 8- h68.48- r68.48-",
            "[] L+ hA0.2A+ r10.2A+ 8+ hA0.22A- h26.48+ r10.48+ r26.48+ K+ hA0.22A+ h4B.25+ r10.25+ r4B.25+ K- h4B.25- r4B.25- 8- hA0.22A- h26.48- r10.48- r26.48- L- hA0.22A+ hA0.2A- r10.2A- r10.2A-",
            "[] 8+ h68.48+ r68.48+ N+ h90.45x+ r90.45+ N- h90.45x- r90.45- 8- h26.48- r26.48-",
            "[A0] 8+ h68.48+ r68.48+ L+ hA0.2A+ 8- hA0.22A- h26.48- r26.48- L- hA0.22A+ hA0.2A-",
            "[A0] L+ hA0.2A+ 8+ hA0.22A- h26.48+ r26.48+ 8- h26.48- hA0.2A+ r26.48- L- hA0.2A-",
            "[A0] L+ hA0.2A+ 8+ hA0.22A- h26.48+ r26.48+ L- hA0.22A+ hA0.2A- 8- h68.48- r68.48-",
            "[68 26] 8+ h68.48+ L+ hA0.2A+ r10.2A+ 8- hA0.22A- h26.48- r10.48- L- hA0.22A+ hA0.2A- r10.2A- r10.2A-",
            "[68 26] L+ hA0.2A+ r10.2A+ 8+ hA0.22A- h26.48+ r10.48+ 8- h26.48- hA0.2A+ r10.48- L- hA0.2A- r10.2A-",
            "[A0 26 68] L+ hA0.2A+ 8+ hA0.22A- h26.48+ 8- h26.48- hA0.2A+ L- hA0.2A-",
            "[A0 26 68] 8+ h68.48+ L+ hA0.2A+ 8- hA0.22A- h26.48- L- hA0.22A+ hA0.2A-",

            "[] P+ h13.45+ r13.1D+ rFF.45+ C+ hA2.1D+ r11.1D+ P- h03.46x- r03.46x- C- hA2.1D- r11.1D-",
            "[] C+ hA2.1D+ r11.1D+ B+ h03.46x+ r03.46x+ B- h03.46x- r03.46x- C- hA2.1D- r11.1D-",
            "[] C+ hA2.1D+ r11.1D+ B+ h03.46x+ r03.46x+ C- hA2.1D- r11.1D- B- h13.45- r13.1D- rFF.45-",
            "[] S+ h91.46+ r91.46+ C+ hA2.1D+ r11.1D+ S- h03.46- r03.46- C- hA2.1D- r11.1D-",
            "[] C+ hA2.1D+ r11.1D+ B+ h03.46+ r03.46+ C- hA2.1D- r11.1D- B- h91.46- r91.46-",
            "[] N+ h90.45x+ r90.45+ C+ hA2.1D+ r11.1D+ N- h13.45x- r13.45- C- hA2.1D- r11.1D-",
            "[] C+ hA2.1D+ r11.1D+ P+ h13.45x+ r13.45+ C- hA2.1D- r11.1D- P- h90.45x- r90.45-",
            "[13 03] P+ h13.45+ rFF.45+ C+ hA2.1D+ r11.1D+ P- h03.46x- C- hA2.1D- r11.1D-",
            "[03 13] C+ hA2.1D+ r11.1D+ B+ h03.46x+ C- hA2.1D- r11.1D- B- h13.45- rFF.45-",
            "[91 03] S+ h91.46+ C+ hA2.1D+ r11.1D+ S- h03.46- C- hA2.1D- r11.1D-",
            "[03 91] C+ hA2.1D+ r11.1D+ B+ h03.46+ C- hA2.1D- r11.1D- B- h91.46-",
            "[90 13] N+ h90.45x+ C+ hA2.1D+ r11.1D+ N- h13.45x- C- hA2.1D- r11.1D-",
            "[13 90] C+ hA2.1D+ r11.1D+ P+ h13.45x+ C- hA2.1D- r11.1D- P- h90.45x-",
            "[A2] P+ h13.45+ r13.1D+ rFF.45+ C+ hA2.1D+ P- h03.46x- r03.46x- C- hA2.1D-",
            "[A2] C+ hA2.1D+ B+ h03.46x+ r03.46x+ C- hA2.1D- B- h13.45- r13.1D- rFF.45-",
            "[A2] C+ hA2.1D+ P+ h13.45x+ r13.45+ C- hA2.1D- P- h90.45x- r90.45-",
        ];

        /// <summary>Not recorded: the user goes from an English layout to a French
        /// one while the key is held, and Q is A there.</summary>
        private static readonly string[] s_layouts = ["[] Q+ h51.10+ r51.10+ Q- h41.10- r41.10-", "[51 41] Q+ h51.10+ Q- h41.10-"];

        public static TheoryData<string> Rows() => Data(s_rows.Concat(s_layouts));

        /// <summary>Those where Raw Input got everything.</summary>
        public static TheoryData<string> WholeRows() => Data(s_rows.Concat(s_layouts).Where(row => row[1] == ']'));

        private static TheoryData<string> Data(IEnumerable<string> rows)
        {
            var data = new TheoryData<string>();
            foreach (string row in rows) data.Add(row);
            return data;
        }

        private static readonly IntPtr Keyboard = new(0x7A31);

        private readonly bool _paused = InputHookManager.ConsumePaused;
        private readonly Func<bool> _inFront = InputHookManager.OwnWindowInFront;
        private readonly InputHookManager _hooks = new();
        private bool _isInFront;

        public HeldKeysTests()
        {
            InputHookManager.ConsumePaused = false;                    // as while the engine evaluates
            InputHookManager.OwnWindowInFront = () => _isInFront;
            OwnHidOutput.ResetForTests();
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, false);
        }

        public void Dispose()
        {
            InputHookManager.OnDesktopSwitch(_ => false);
            RawInputListener.OnDesktopSwitch(_ => false);
            _hooks.SetSuppressedKeys(null);
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, null);
            InputHookManager.OwnWindowInFront = _inFront;
            InputHookManager.ConsumePaused = _paused;
        }

        /// <summary>The keys that a mapping reads as pressed.</summary>
        private static string Pressed(IntPtr keyboard)
        {
            var keys = new bool[256];
            RawInputListener.GetKeyboardState(keyboard, keys, keys.Length);
            InputHookManager.MergeHookedKeyState(keys, keys.Length);
            return Names(Enumerable.Range(0, 256).Where(key => keys[key]));
        }

        private static string Pressed() => Pressed(Keyboard);

        private static string Names(IEnumerable<int> keys) => string.Join(" ", keys.Order().Select(key => key.ToString("X2")));

        /// <summary>One event as a row has it: the key, its code, whether it is
        /// extended and whether it goes down.</summary>
        private static (int Vk, int Code, bool IsExtended, bool IsDown) Event(string token)
        {
            string[] parts = token[1..^1].TrimEnd('x').Split('.');
            return (int.Parse(parts[0], NumberStyles.HexNumber), int.Parse(parts[1], NumberStyles.HexNumber), token[^2] == 'x', token[^1] == '+');
        }

        private static void Record(IntPtr keyboard, string token)
        {
            var (vk, make, e0, isDown) = Event(token);
            RawInputListener.ApplyKeyboardRecord(keyboard, (ushort)make, (ushort)((isDown ? 0 : 1) | (e0 ? 2 : 0)), (ushort)vk);
        }

        private static void Record(string token) => Record(Keyboard, token);

        /// <summary>True when the hook holds it back.</summary>
        private static bool Hook(string token, bool isInjected = false)
        {
            var (vk, scan, isExtended, isDown) = Event(token);
            return InputHookManager.HandleKeyboardEvent(vk, (uint)scan, (isExtended ? 1u : 0) | (isInjected ? 0x10u : 0), IntPtr.Zero, isDown, 100_000);
        }

        private static string[] Tokens(string row) => row[(row.IndexOf(']') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);

        private static bool IsStep(string token) => token[0] is not ('h' or 'r');

        /// <summary>Goes through a row. After each step a mapping reads those keys
        /// as pressed that the user holds, by their first names.</summary>
        private static void Replay(string row, Action<string> arrives)
        {
            var held = new HashSet<int>();
            string step = "the start";
            foreach (string token in Tokens(row))
            {
                if (!IsStep(token)) { arrives(token); continue; }
                Check();
                step = token;
                if (token[1] == '+') held.Add(s_keys[token[0]]);
                else held.Remove(s_keys[token[0]]);
            }
            Check();

            void Check() => Assert.True(Names(held) == Pressed(), $"after {step} the user holds [{Names(held)}] and a mapping reads [{Pressed()}] in {row}");
        }

        /// <summary>The hook holds back what is mapped and consumed, all of it and
        /// nothing else, whatever Windows calls the key by then.</summary>
        [Theory]
        [MemberData(nameof(Rows))]
        public void AMapping_ReadsTheKeysThatTheUserHolds(string row)
        {
            int[] heldBack = [.. row[1..row.IndexOf(']')].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(key => int.Parse(key, NumberStyles.HexNumber))];
            // A mapping has the first name alone.
            _hooks.SetSuppressedKeys([.. heldBack.Intersect(Tokens(row).Where(IsStep).Select(step => s_keys[step[0]]))]);
            Replay(row, token =>
            {
                if (token[0] == 'r') Record(token);
                else Assert.True(heldBack.Contains(Event(token).Vk) == Hook(token), $"{token} in {row}");
            });
        }

        /// <summary>The hook hears nothing while PadForge's own window is in
        /// front, and Raw Input's records are all there is.</summary>
        [Theory]
        [MemberData(nameof(WholeRows))]
        public void InPadForgesOwnWindow_ItReadsThemToo(string row)
        {
            _hooks.SetSuppressedKeys([.. s_keys.Values, F]);
            Assert.True(Hook("h46.21+") && Hook("h46.21-"));
            _isInFront = true;
            Replay(row, token => { if (token[0] == 'r') Record(token); });
        }

        /// <summary>A key goes down over another program, where the hook holds it
        /// back, and comes up by another name in PadForge's own
        /// window.</summary>
        [Theory]
        [InlineData(Eight, "h68.48+", "r26.48-")]
        [InlineData(0x13, "h13.45+", "r03.46x-")]
        [InlineData(0x91, "h91.46+", "r03.46-")]
        [InlineData(0x90, "h90.45x+", "r13.45-")]
        [InlineData(Q, "h51.10+", "r41.10-")]
        public void AKeyHeldOnTheWayIn_ComesUpByAnotherName(int key, string down, string up)
        {
            _hooks.SetSuppressedKeys([key]);
            Assert.True(Hook(down));
            Assert.Equal(Names([key]), Pressed());
            _isInFront = true;
            Record(up);
            Assert.Equal("", Pressed());
        }

        /// <summary>The other way round. Windows has the key, so it gets the up
        /// too. The next press is held back.</summary>
        [Theory]
        [InlineData(Eight, "r68.48+", "h26.48-", "r26.48-", "h68.48+")]
        [InlineData(0x13, "r13.1D+", "h03.46x-", "r03.46x-", "h13.45+")]
        [InlineData(0x91, "r91.46+", "h03.46-", "r03.46-", "h91.46+")]
        [InlineData(0x90, "r90.45+", "h13.45x-", "r13.45-", "h90.45x+")]
        [InlineData(Q, "r51.10+", "h41.10-", "r41.10-", "h51.10+")]
        public void AKeyHeldOnTheWayOut_ComesUpByAnotherName(int key, string down, string up, string upRecord, string next)
        {
            _hooks.SetSuppressedKeys([key, Up, 0x03, 0x13, A]);
            Assert.True(Hook("h26.48x+") && Hook("h26.48x-"));
            _isInFront = true;
            Record(down);
            Assert.Equal(Names([key]), Pressed());
            _isInFront = false;
            Assert.False(Hook(up));
            Record(upRecord);
            Assert.Equal("", Pressed());
            Assert.True(Hook(next));
            Assert.Equal(Names([key]), Pressed());
        }

        /// <summary>With Num Lock off the keys are arrows, and a mapping of the
        /// Up arrow has always been one of the 8 then.</summary>
        [Fact]
        public void WithNumLockOff_TheKeysAreArrows()
        {
            _hooks.SetSuppressedKeys([Up]);
            Assert.True(Hook("h26.48+"));
            Assert.Equal("26", Pressed());
            Assert.True(Hook("h26.48-"));
            Assert.Equal("", Pressed());

            _hooks.SetSuppressedKeys(null);
            Record("r26.48+");
            Assert.Equal("26", Pressed());
            // Num Lock goes on while the key is held.
            Record("r68.48-");
            Assert.Equal("", Pressed());
        }

        /// <summary>A layout can have Shift on another key, here on the place of
        /// Caps Lock. That is no Shift of Windows' own.</summary>
        [Fact]
        public void AShiftOnAnotherKey_IsPressed()
        {
            Record("r10.3A+");
            Assert.Equal("10", Pressed());
            Record("r10.3A-");
            Assert.Equal("", Pressed());
        }

        /// <summary>What is let go on the lock screen never comes, and the next
        /// press has the name that Windows gives it then.</summary>
        [Fact]
        public void AfterAnotherDesktop_APressHasItsOwnName()
        {
            _hooks.SetSuppressedKeys([Eight]);
            Assert.True(Hook("h68.48+"));
            Record("r51.10+");
            InputHookManager.OnDesktopSwitch(_ => false);
            RawInputListener.OnDesktopSwitch(_ => false);
            Assert.False(Hook("h26.48+"));
            Record("r26.48+");
            Record("r41.10+");
            Assert.Equal("26 41", Pressed());
        }

        /// <summary>A program may give one scan code to everything it types. Its
        /// keys are known by their names.</summary>
        [Fact]
        public void KeysOfAProgram_AreKnownByTheirNames()
        {
            _hooks.SetSuppressedKeys([A]);
            Assert.True(Hook("h41.45+", isInjected: true));
            Assert.False(Hook("h42.45+", isInjected: true));
            Record(IntPtr.Zero, "r42.45+");
            Assert.Equal("41 42", Pressed(IntPtr.Zero));
            Assert.False(Hook("h42.45-", isInjected: true));
            Record(IntPtr.Zero, "r42.45-");
            Assert.Equal("41", Pressed(IntPtr.Zero));
            Assert.True(Hook("h41.45-", isInjected: true));
            Assert.Equal("", Pressed(IntPtr.Zero));
        }

        /// <summary>A program can press the number pad's keys too, for a remote
        /// control or as a keyboard on the screen. The text it types has a letter
        /// in place of the scan code, here H, which is the 8's.</summary>
        [Fact]
        public void TheNumberPadOfAProgram_IsKnownByItsPlace()
        {
            _hooks.SetSuppressedKeys([Eight]);
            Assert.True(Hook("h68.48+", isInjected: true));
            Assert.False(Hook("hE7.48+", isInjected: true) || Hook("hE7.48-", isInjected: true));
            Assert.Equal("68", Pressed(IntPtr.Zero));
            Assert.True(Hook("h26.48-", isInjected: true));
            Assert.Equal("", Pressed(IntPtr.Zero));

            _hooks.SetSuppressedKeys(null);
            Record(IntPtr.Zero, "r68.48+");
            Record(IntPtr.Zero, "r26.48-");
            Assert.Equal("", Pressed(IntPtr.Zero));
        }

        /// <summary>The up of a Japanese Eisu does not come. With Shift the same
        /// key is Caps Lock, which is a key like any other.</summary>
        [Fact]
        public void AKeyWhoseUpDoesNotCome_LeavesItsPlace()
        {
            Assert.False(Hook("hF0.3A+"));
            Record("rF0.3A+");
            _hooks.SetSuppressedKeys([0x14]);
            Assert.True(Hook("h14.3A+"));
            Assert.Equal("14 F0", Pressed());
            Assert.True(Hook("h14.3A-"));
            Record("r14.3A+");
            Record("r14.3A-");
            Assert.Equal("F0", Pressed());
        }
    }
}
