using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay.Link;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// This PC's keyboard and mouse while they work on another PC that is
    /// watched in PadForge's window. Sequences of the hooks' events, as Windows
    /// gives them, run through the decision. No hook is installed and nothing
    /// is typed.
    /// </summary>
    public sealed class InputCaptureTests
    {
        /// <summary>A key as the keyboard hook names it.</summary>
        internal readonly record struct Key(string Name, int Vk, uint Scan, bool E0 = false, bool IsSent = false)
        {
            internal int Index => RawInputListener.KeyIndex(Vk, (int)Scan, E0);
            /// <summary>Where it is on the keyboard. Alt gives Print Screen a
            /// second scan code, and Ctrl gives Pause one. The Ctrl that Windows
            /// makes up is at a place of its own. A key that a program sends has
            /// nothing but its name.</summary>
            internal int Place => IsSent ? 0x1000 | Index : Scan == 0x54 ? 0x137 : Scan == 0x46 && E0 ? 0x45
                : (int)(Scan == 0x21D ? Scan : Scan & 0xFF) | (E0 ? 0x100 : 0);
            internal int Identity => new PlayInputEvent(PlayInputKind.KeyDown, E0, (ushort)Vk, (ushort)Scan).Identity;
        }

        private static readonly Key
            LeftCtrl = new("Ctrl", 0xA2, 0x1D), RightCtrl = new("RightCtrl", 0xA3, 0x1D, true),
            LeftAlt = new("Alt", 0xA4, 0x38), RightAlt = new("AltGr", 0xA5, 0x38, true),
            LeftShift = new("Shift", 0xA0, 0x2A), RightShift = new("RightShift", 0xA1, 0x36, true),
            Z = new("Z", 0x5A, 0x2C), Y = new("Y", 0x59, 0x15), A = new("A", 0x41, 0x1E), Q = new("Q", 0x51, 0x10),
            Windows = new("Windows", 0x5B, 0x5B, true), Tab = new("Tab", 0x09, 0x0F), Esc = new("Esc", 0x1B, 0x01), F4 = new("F4", 0x73, 0x3E),
            Enter = new("Enter", 0x0D, 0x1C), PadEnter = new("PadEnter", 0x0D, 0x1C, true), NumLock = new("NumLock", 0x90, 0x45, true),
            Pad8 = new("Pad8", 0x68, 0x48), PadUp = new("PadUp", 0x26, 0x48), Up = new("Up", 0x26, 0x48, true),
            // The same key while Ctrl or Alt is held.
            ScrollLock = new("ScrollLock", 0x91, 0x46), Break = new("Break", 0x03, 0x46),
            PrintScreen = new("PrintScreen", 0x2C, 0x37, true), SysRq = new("SysRq", 0x2C, 0x54),
            Pause = new("Pause", 0x13, 0x45), CtrlPause = new("CtrlPause", 0x03, 0x46, true),
            // The two keys with a German layout.
            YInGerman = new("Y in German", 0x5A, 0x15), ZInGerman = new("Z in German", 0x59, 0x2C),
            // Keys that do not say when they come up: two of a Korean keyboard,
            // and three of a Japanese one, the last with Alt.
            Hangul = new("Hangul", 0x15, 0xF2, true), Hanja = new("Hanja", 0x19, 0xF1, true),
            Eisu = new("Eisu", 0xF0, 0x3A), Kana = new("Kana", 0xF2, 0x70), Kanji = new("Kanji", 0x19, 0x29),
            // What Windows makes up: AltGr's Ctrl on a German keyboard, and the
            // Shift around a key of the number pad.
            MadeUpCtrl = new("made-up Ctrl", 0xA2, 0x21D), MadeUpShift = new("made-up Shift", 0xA0, 0x22A);

        private static readonly Key[] s_keys =
            [Hangul, Hanja, Eisu, Kana, Kanji,
             LeftCtrl, RightCtrl, LeftAlt, RightAlt, LeftShift, RightShift, Z, Y, A, Q, Windows, Tab, Esc, F4, Enter, PadEnter, NumLock, Pad8, PadUp, Up, ScrollLock, PrintScreen, SysRq, Pause, CtrlPause];

        private static readonly Key[] s_shortcut = [LeftCtrl, LeftAlt, LeftShift, Z];

        /// <summary>The PC that is watched: what it hears, and what is down on
        /// it.</summary>
        private sealed class OtherPc : IInputCaptureSink
        {
            internal readonly List<string> Heard = new();
            internal readonly HashSet<int> Held = new();
            internal int Room = int.MaxValue, X, Y;
            internal Action AtTheRelease;
            private readonly Dictionary<int, PlayInputEvent> _downs = new();
            private bool _isOver;

            public bool Say(in PlayInputEvent input)
            {
                Assert.False(_isOver, "something came after the end");
                if (input.Kind == PlayInputKind.ReleaseAll) { AtTheRelease?.Invoke(); Held.Clear(); _isOver = true; }
                else if (Room-- <= 0) return false;
                else if (input.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown)
                {
                    if (!Held.Add(input.Identity)) Assert.Equal(_downs[input.Identity], input);
                    _downs[input.Identity] = input;
                }
                else if (input.Kind is PlayInputKind.KeyUp or PlayInputKind.ButtonUp)
                {
                    // It can only let go of what it pressed itself.
                    Assert.True(Held.Remove(input.Identity), Describe(input) + " without its press");
                    Assert.Equal(_downs[input.Identity], input with { Kind = _downs[input.Identity].Kind });
                }
                Heard.Add(Describe(input));
                return true;
            }

            public void Moved(int x, int y) => (X, Y) = (X + x, Y + y);

            public void Ended(WatchCaptureEnd why)
            {
                Assert.True(_isOver, "the end came before the release");
                Heard.Add(why.ToString());
            }

            /// <summary>What it heard since the last look.</summary>
            internal string[] Take()
            {
                string[] heard = [.. Heard];
                Heard.Clear();
                return heard;
            }

            private static string Describe(PlayInputEvent input) => input.Kind switch
            {
                PlayInputKind.KeyDown => NameOf(input) + " down",
                PlayInputKind.KeyUp => NameOf(input) + " up",
                PlayInputKind.ButtonDown => $"button {input.Code} down",
                PlayInputKind.ButtonUp => $"button {input.Code} up",
                PlayInputKind.Wheel => $"wheel {(short)input.Code}",
                PlayInputKind.WheelSideways => $"sideways {(short)input.Code}",
                PlayInputKind.Character => $"text {(char)input.Code}",
                _ => "all up",
            };

            private static string NameOf(PlayInputEvent input)
                => s_keys.FirstOrDefault(k => k.Vk == input.Code && k.Scan == input.Scan && k.E0 == input.Extended).Name ?? $"{input.Code:X} at {input.Scan:X}";
        }

        /// <summary>This PC: its hooks, the places of the keys and buttons that
        /// are down on it, and which window is in front.</summary>
        private sealed class ThisPc
        {
            internal readonly TurnedClock Clock = new();
            internal readonly InputCapture Capture;
            internal readonly HashSet<int> Held = new();
            internal bool IsInFront = true, Listens;
            internal int Freed;

            internal ThisPc()
            {
                Capture = new InputCapture(on => Listens = on, Clock);
                Capture.HooksFree += () => Freed++;
            }

            // Windows' own time starts over after 49 days, here after a second.
            private uint Time => unchecked((uint)(Clock.GetTimestamp() / TimeSpan.TicksPerMillisecond) - 1_000);

            internal OtherPc Watch()
            {
                var pc = new OtherPc();
                Capture.Start(pc, () => IsInFront);
                return pc;
            }

            /// <summary>One event of the keyboard hook, in the hook's own order
            /// of questions. True when this PC's programs get it.</summary>
            internal bool Say(Key key, bool isDown)
            {
                if (Capture.Shortcut(key.Vk, key.Scan, key.E0, isDown, Time, key.IsSent)) return false;
                if (Capture.Key(key.Vk, key.Scan, key.E0, isDown, Time, key.IsSent) == CaptureVerdict.Swallow) return false;
                Got(key.Place, isDown);
                return true;
            }

            internal bool Press(Key key) => Say(key, true);
            internal bool Release(Key key) => Say(key, false);

            internal bool Button(int button, bool isDown)
            {
                if (Capture.Button(button, isDown) == CaptureVerdict.Swallow) return false;
                Got(~button, isDown);
                return true;
            }

            private void Got(int what, bool isDown)
            {
                if (isDown) Held.Add(what); else Held.Remove(what);
            }

            /// <summary>Windows shows its lock screen and comes back. What the
            /// user holds then is what Windows says.</summary>
            internal void LockAndUnlock(params Key[] held)
            {
                Capture.Lose(WatchCaptureEnd.OtherDesktop);
                Held.Clear();
                foreach (var key in held) Held.Add(key.Place);
                Capture.NoteHeld(index => held.Any(k => k.Index == index));
            }

            /// <summary>Everything works on this PC as if it had never been
            /// given away.</summary>
            internal void IsItsOwnAgain()
            {
                Assert.False(Capture.Runs);
                Assert.False(Capture.NeedsHooks);
                Assert.False(Listens);
                Assert.Empty(Held);
                foreach (var key in s_keys)
                {
                    Assert.True(Press(key), key.Name);
                    Assert.True(Release(key), key.Name);
                }
                for (int i = 0; i < 5; i++) Assert.True(Button(i, true) && Button(i, false));
                Assert.False(Capture.Wheel(120, false) || Capture.Move());
            }
        }

        private readonly ThisPc _pc = new();

        /// <summary>A key goes to the other PC, with its repeats, and this one
        /// sees nothing of it.</summary>
        [Fact]
        public void AKey_WorksOnTheOtherPcOnly()
        {
            var other = _pc.Watch();
            Assert.True(_pc.Capture.Runs && _pc.Listens);
            Assert.False(_pc.Press(A));
            Assert.False(_pc.Press(A));
            Assert.False(_pc.Release(A));
            Assert.Equal(["A down", "A down", "A up"], other.Take());

            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            Assert.Equal(["all up", "Asked"], other.Take());
            _pc.IsItsOwnAgain();
        }

        /// <summary>A key that the user holds when the capture begins was
        /// pressed here, so its repeats and its up come here too, and nothing
        /// stays down. Pressed again it is the other PC's.</summary>
        [Fact]
        public void AKeyHeldAtTheStart_ComesUpHere()
        {
            Assert.True(_pc.Press(A));
            Assert.True(_pc.Button(2, true));
            var other = _pc.Watch();
            Assert.True(_pc.Press(A));
            Assert.True(_pc.Release(A));
            Assert.Single(_pc.Held);
            Assert.True(_pc.Button(2, false));
            Assert.Empty(_pc.Held);
            Assert.Empty(other.Take());

            Assert.False(_pc.Press(A) || _pc.Button(2, true));
            Assert.Equal(["A down", "button 3 down"], other.Take());
        }

        /// <summary>With Shift the number pad's 8 repeats and comes up as an
        /// arrow, and a German layout makes a Z of the Y. Held at the start,
        /// both are this PC's under any name. Taken for new keys, they would
        /// never come up here.</summary>
        [Fact]
        public void AKeyHeldAtTheStart_ComesUpHereUnderAnotherName()
        {
            _pc.Press(Pad8);
            _pc.Press(Y);
            var other = _pc.Watch();
            _pc.Press(LeftShift);
            Assert.True(_pc.Press(PadUp) && _pc.Press(YInGerman));
            Assert.True(_pc.Release(PadUp) && _pc.Release(YInGerman));
            Assert.Empty(_pc.Held);
            Assert.False(_pc.Press(Pad8) || _pc.Press(Y));
            Assert.Equal(["Shift down", "Pad8 down", "Y down"], other.Take());
        }

        /// <summary>The two Enter keys have one name in Windows. The one held
        /// from before comes up here also while the other one works over
        /// there.</summary>
        [Fact]
        public void AHeldEnter_IsNotTakenForTheOther()
        {
            _pc.Press(Enter);
            var other = _pc.Watch();
            Assert.False(_pc.Press(PadEnter));
            Assert.True(_pc.Release(Enter));
            Assert.Equal(["PadEnter down"], other.Take());
            Assert.False(_pc.Release(PadEnter));
            Assert.Equal(["PadEnter up"], other.Take());
        }

        /// <summary>A key that is held when the capture ends goes up over there
        /// at once. Here it never went down, so no program of this PC sees its
        /// repeats or its up, and the hooks stay in for that. The next press is
        /// this PC's.</summary>
        [Fact]
        public void AKeyHeldAtTheEnd_IsKeptFromThisPcUntilItIsUp()
        {
            var other = _pc.Watch();
            _pc.Press(A);
            _pc.Button(0, true);
            _pc.Capture.End(other, WatchCaptureEnd.StreamOver);
            Assert.Equal(["A down", "button 1 down", "all up", "StreamOver"], other.Take());
            Assert.True(_pc.Capture.NeedsHooks);
            Assert.Equal(0, _pc.Freed);

            Assert.False(_pc.Press(A));
            Assert.True(_pc.Press(Q));
            Assert.True(_pc.Release(Q));
            Assert.False(_pc.Release(A));
            Assert.Equal(0, _pc.Freed);
            Assert.False(_pc.Button(0, false));
            Assert.Equal(1, _pc.Freed);
            Assert.Empty(other.Take());
            _pc.IsItsOwnAgain();
        }

        public static TheoryData<int[]> Orders()
        {
            var orders = new TheoryData<int[]>();
            for (int i = 0; i < 256; i++)
            {
                int[] order = [i & 3, i >> 2 & 3, i >> 4 & 3, i >> 6];
                if (order.Distinct().Count() == 4) orders.Add(order);
            }
            return orders;
        }

        /// <summary>Ctrl+Alt+Shift+Z gives everything back, whichever key goes
        /// down last. The last one goes to neither PC. The other PC hears no Z
        /// after a Ctrl or an Alt, or it would undo something on the way out. A
        /// Z that came before both is a letter, as in a game.</summary>
        [Theory]
        [MemberData(nameof(Orders))]
        public void CtrlAltShiftZ_GivesEverythingBack(int[] order)
        {
            var other = _pc.Watch();
            _pc.Capture.Moved(3, 4);
            foreach (int i in order)
            {
                Assert.True(_pc.Capture.Runs);
                Assert.False(_pc.Press(s_shortcut[i]));
                _pc.Clock.Turn(0.010);
            }
            Assert.False(_pc.Capture.Runs);
            var heard = other.Take();
            Assert.Equal(["all up", "Shortcut"], heard[^2..]);
            Assert.DoesNotContain("Z down", heard.SkipWhile(h => h is not ("Ctrl down" or "Alt down")));
            Assert.DoesNotContain(s_shortcut[order[3]].Name + " down", heard);
            Assert.Empty(other.Held);

            _pc.Clock.Turn(1);
            foreach (int i in order) Assert.False(_pc.Release(s_shortcut[i]));
            Assert.Empty(other.Take());
            Assert.Equal(1, _pc.Freed);
            _pc.IsItsOwnAgain();
        }

        /// <summary>The keys on the right count as those on the left do.</summary>
        [Fact]
        public void TheShortcut_WorksWithTheKeysOnTheRight()
        {
            var other = _pc.Watch();
            _pc.Press(RightCtrl);
            _pc.Press(RightAlt);
            _pc.Press(RightShift);
            Assert.False(_pc.Press(Z));
            Assert.Equal(["RightCtrl down", "AltGr down", "RightShift down", "all up", "Shortcut"], other.Take());
        }

        /// <summary>A Ctrl that was held when the capture began counts, though
        /// it is this PC's. It comes up here.</summary>
        [Fact]
        public void TheShortcut_CountsWhatWasHeldBefore()
        {
            _pc.Press(LeftCtrl);
            var other = _pc.Watch();
            _pc.Press(LeftAlt);
            _pc.Press(LeftShift);
            _pc.Press(Z);
            Assert.Equal(["Alt down", "Shift down", "all up", "Shortcut"], other.Take());
            Assert.True(_pc.Release(LeftCtrl));
            foreach (var key in (Key[])[LeftAlt, LeftShift, Z]) Assert.False(_pc.Release(key));
            _pc.IsItsOwnAgain();
        }

        /// <summary>The same for a key that was held before the hooks were in
        /// at all.</summary>
        [Fact]
        public void TheShortcut_CountsWhatWasHeldBeforeTheHooks()
        {
            _pc.LockAndUnlock(LeftCtrl, LeftAlt);
            var other = _pc.Watch();
            _pc.Press(LeftShift);
            _pc.Press(Z);
            Assert.Equal(["Shift down", "all up", "Shortcut"], other.Take());
            Assert.True(_pc.Release(LeftCtrl) && _pc.Release(LeftAlt));
        }

        /// <summary>Pressed slowly, one key after the other, the shortcut ends
        /// the capture too. The Z has gone over by then.</summary>
        [Fact]
        public void TheShortcutPressedSlowly_StillGivesEverythingBack()
        {
            var other = _pc.Watch();
            foreach (var key in (Key[])[LeftCtrl, Z, LeftAlt, LeftShift])
            {
                _pc.Press(key);
                _pc.Clock.Turn(0.1);
            }
            Assert.Equal(["Ctrl down", "Z down", "Alt down", "all up", "Shortcut"], other.Take());
        }

        /// <summary>A key of the shortcut that is let go does not count any
        /// more, and one that repeats is no new press.</summary>
        [Fact]
        public void PartOfTheShortcut_GivesNothingBack()
        {
            var other = _pc.Watch();
            _pc.Press(LeftCtrl);
            _pc.Press(LeftAlt);
            _pc.Release(LeftAlt);
            _pc.Press(LeftShift);
            _pc.Press(Z);
            _pc.Clock.Turn(1);
            _pc.Press(Z);
            Assert.True(_pc.Capture.Runs);
            Assert.Equal(["Ctrl down", "Alt down", "Alt up", "Shift down", "Z down", "Z down"], other.Take());
        }

        /// <summary>A Z that comes with Ctrl or Alt waits a moment for the rest
        /// of the shortcut, and then it goes over. A Z in a word or a game goes
        /// at once.</summary>
        [Fact]
        public void AZ_WaitsOnlyWithCtrlOrAlt()
        {
            var other = _pc.Watch();
            _pc.Press(Z);
            Assert.Equal(["Z down"], other.Take());
            _pc.Release(Z);
            _pc.Press(LeftShift);
            _pc.Press(Z);
            Assert.Equal(["Z up", "Shift down", "Z down"], other.Take());
            _pc.Release(Z);
            _pc.Release(LeftShift);
            _pc.Press(LeftCtrl);
            other.Take();

            Assert.False(_pc.Press(Z));
            _pc.Clock.Turn(0.039);
            Assert.Empty(other.Take());
            _pc.Clock.Turn(0.001);
            Assert.Equal(["Z down"], other.Take());
            _pc.Release(Z);
            Assert.Equal(["Z up"], other.Take());
        }

        /// <summary>Whatever comes after a Z that waits stays behind it.</summary>
        [Fact]
        public void NothingOvertakesAZThatWaits()
        {
            var other = _pc.Watch();
            _pc.Press(LeftCtrl);
            _pc.Press(Z);
            _pc.Press(A);
            Assert.Equal(["Ctrl down", "Z down", "A down"], other.Take());
            _pc.Release(A);
            _pc.Release(Z);
            _pc.Press(Z);
            _pc.Release(Z);
            Assert.Equal(["A up", "Z up", "Z down", "Z up"], other.Take());
            _pc.Press(Z);
            _pc.Button(0, true);
            _pc.Release(Z);
            _pc.Press(Z);
            _pc.Capture.Wheel(-120, false);
            Assert.Equal(["Z down", "button 1 down", "Z up", "Z down", "wheel -120"], other.Take());
            _pc.Release(Z);
            _pc.Press(Z);
            _pc.Press(LeftShift);
            Assert.Equal(["Z up"], other.Take());
            _pc.Clock.Turn(0.04);
            Assert.Equal(["Z down", "Shift down"], other.Take());
        }

        /// <summary>On a German keyboard AltGr+Q is an @. Windows makes up a
        /// Ctrl for each AltGr, and the other PC's Windows does so by itself.
        /// Sent from here it would be there twice, and stay there.</summary>
        [Fact]
        public void AltGr_SendsNoCtrlOfItsOwn()
        {
            var other = _pc.Watch();
            Assert.False(_pc.Press(MadeUpCtrl));
            Assert.False(_pc.Press(RightAlt));
            Assert.False(_pc.Press(MadeUpCtrl));
            Assert.False(_pc.Press(RightAlt));
            Assert.False(_pc.Press(Q));
            Assert.False(_pc.Release(Q));
            Assert.False(_pc.Release(MadeUpCtrl));
            Assert.False(_pc.Release(RightAlt));
            Assert.Equal(["AltGr down", "AltGr down", "Q down", "Q up", "AltGr up"], other.Take());
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            _pc.IsItsOwnAgain();
        }

        /// <summary>AltGr held at the start comes up here with its made-up
        /// Ctrl. Otherwise Ctrl would stay down on this PC.</summary>
        [Fact]
        public void AnAltGrHeldAtTheStart_ComesUpHereWithItsCtrl()
        {
            _pc.Press(MadeUpCtrl);
            _pc.Press(RightAlt);
            var other = _pc.Watch();
            Assert.True(_pc.Press(MadeUpCtrl) && _pc.Press(RightAlt));
            Assert.True(_pc.Release(MadeUpCtrl) && _pc.Release(RightAlt));
            Assert.Empty(_pc.Held);
            Assert.Empty(other.Take());
        }

        /// <summary>AltGr+Shift+Z types something in some languages. The Ctrl
        /// that Windows made up does not make a shortcut of it.</summary>
        [Fact]
        public void AltGrShiftZ_IsNotTheShortcut()
        {
            var other = _pc.Watch();
            _pc.Press(LeftShift);
            _pc.Press(MadeUpCtrl);
            _pc.Press(RightAlt);
            _pc.Press(Z);
            _pc.Clock.Turn(1);
            Assert.True(_pc.Capture.Runs);
            Assert.Equal(["Shift down", "AltGr down", "Z down"], other.Take());
        }

        /// <summary>AltGr is held on a German keyboard when the hooks go in, and
        /// Windows calls the Ctrl that it made up held as well. That one is no
        /// Ctrl for the shortcut, not while AltGr repeats and not when it is up.
        /// Otherwise Alt+Shift+Z would end the capture.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnAltGrHeldBeforeTheHooks_LeavesNoCtrlBehind(bool repeats)
        {
            _pc.LockAndUnlock(MadeUpCtrl, RightAlt);
            if (repeats) Assert.True(_pc.Press(MadeUpCtrl) && _pc.Press(RightAlt));
            Assert.True(_pc.Release(MadeUpCtrl) && _pc.Release(RightAlt));
            Assert.Empty(_pc.Held);

            var other = _pc.Watch();
            _pc.Press(LeftAlt);
            _pc.Press(LeftShift);
            _pc.Press(Z);
            _pc.Clock.Turn(1);
            Assert.Equal(["Alt down", "Shift down", "Z down"], other.Take());
            Assert.True(_pc.Capture.Runs);
        }

        /// <summary>A left Ctrl that the user holds counts for the shortcut,
        /// before and after an AltGr, whenever it was pressed.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ACtrlHeldWithAltGr_CountsForTheShortcut(bool beforeTheHooks)
        {
            if (beforeTheHooks) _pc.LockAndUnlock(LeftCtrl); else _pc.Press(LeftCtrl);
            foreach (var key in (Key[])[MadeUpCtrl, RightAlt]) _pc.Press(key);
            foreach (var key in (Key[])[MadeUpCtrl, RightAlt]) _pc.Release(key);
            var other = _pc.Watch();
            foreach (var key in (Key[])[LeftAlt, LeftShift, Z]) _pc.Press(key);
            Assert.Equal(["Alt down", "Shift down", "all up", "Shortcut"], other.Take());
        }

        /// <summary>With Num Lock on, Shift makes an arrow of the 8, and Windows
        /// lets Shift go for as long as the arrow is down. The 8 that was
        /// pressed before Shift comes up as an arrow. The other PC hears the up
        /// of what it pressed, and both PCs end with nothing held.</summary>
        [Fact]
        public void TheNumberPadWithShift_LeavesNothingDown()
        {
            var other = _pc.Watch();
            _pc.Press(LeftShift);
            _pc.Release(MadeUpShift);
            _pc.Press(PadUp);
            _pc.Release(PadUp);
            _pc.Press(LeftShift);
            _pc.Release(LeftShift);
            Assert.Equal(["Shift down", "Shift up", "PadUp down", "PadUp up", "Shift down", "Shift up"], other.Take());
            Assert.Empty(other.Held);

            _pc.Press(Pad8);
            _pc.Press(LeftShift);
            Assert.False(_pc.Release(PadUp));
            _pc.Release(LeftShift);
            Assert.Equal(["Pad8 down", "Shift down", "Pad8 up", "Shift up"], other.Take());
            Assert.Empty(other.Held);

            // Another key while the arrow is held: Windows makes up the Shift's
            // down as well.
            _pc.Press(LeftShift);
            _pc.Release(MadeUpShift);
            _pc.Press(PadUp);
            _pc.Press(MadeUpShift);
            _pc.Press(Esc);
            _pc.Release(Esc);
            _pc.Release(LeftShift);
            _pc.Release(Pad8);
            Assert.Empty(other.Held);
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            _pc.IsItsOwnAgain();
        }

        /// <summary>Shift is held at the start, and Windows lets it go for an
        /// arrow of the number pad. It goes up here, where it went down, and
        /// nothing hangs on either PC.</summary>
        [Fact]
        public void AShiftHeldAtTheStart_GivesWayToTheNumberPad()
        {
            _pc.Press(LeftShift);
            var other = _pc.Watch();
            Assert.True(_pc.Release(MadeUpShift));
            Assert.False(_pc.Press(PadUp) || _pc.Release(PadUp));
            _pc.Press(LeftShift);
            _pc.Release(LeftShift);
            Assert.Empty(_pc.Held);
            Assert.Empty(other.Held);
        }

        /// <summary>Another program switches this PC from English to German
        /// while Y and Z are held, and Windows gives each of the two the other
        /// one's name. The other PC hears them repeat and come up as what went
        /// down there, so neither stays down, and this PC sees none of
        /// it.</summary>
        [Fact]
        public void KeysHeldWhileTheLayoutChanges_ComeUpAsTheyWentDown()
        {
            var other = _pc.Watch();
            Assert.False(_pc.Press(Y) || _pc.Press(Z));
            Assert.False(_pc.Press(ZInGerman));
            Assert.False(_pc.Release(YInGerman) || _pc.Release(ZInGerman));
            Assert.Equal(["Y down", "Z down", "Z down", "Y up", "Z up"], other.Take());

            _pc.Press(YInGerman);
            Assert.False(_pc.Press(Y) || _pc.Release(Y));
            Assert.Equal(["5A at 15 down", "5A at 15 down", "5A at 15 up"], other.Take());

            _pc.Press(Y);
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            Assert.False(_pc.Press(YInGerman) || _pc.Release(YInGerman));
            _pc.IsItsOwnAgain();
        }

        /// <summary>The up of a key that was held for a long time under another
        /// name never came. Its next press is a new one with the name it has by
        /// now, and the old one does not stay down over there.</summary>
        [Fact]
        public void AnUpThatNeverCame_LeavesNoOldNameDown()
        {
            var other = _pc.Watch();
            _pc.Press(Y);
            _pc.Clock.Turn(3.001);
            _pc.Press(YInGerman);
            Assert.Equal(["Y down", "Y up", "5A at 15 down"], other.Take());
            _pc.Release(YInGerman);
            Assert.Empty(other.Held);
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            _pc.IsItsOwnAgain();
        }

        /// <summary>Ctrl makes Break of Scroll Lock, and Alt gives Print Screen
        /// another scan code, also between its press and its up.</summary>
        [Fact]
        public void AKeyWithTwoNames_ComesUpAsItWentDown()
        {
            var other = _pc.Watch();
            foreach (var (down, up) in ((Key, Key)[])[(ScrollLock, Break), (PrintScreen, SysRq)])
            {
                Assert.False(_pc.Press(down) || _pc.Release(up));
                Assert.Equal([down.Name + " down", down.Name + " up"], other.Take());
            }
        }

        /// <summary>Print Screen with Alt and Pause with Ctrl send another scan
        /// code than alone, and which one their up has depends on whether Alt or
        /// Ctrl is still held. In either order each is one key on the PC that got
        /// its press, and stays down nowhere, not on the next PC
        /// either.</summary>
        [Fact]
        public void AKeyWithTwoPlaces_IsOneKey()
        {
            foreach (var (held, with, alone) in ((Key, Key, Key)[])[(LeftAlt, SysRq, PrintScreen), (LeftCtrl, CtrlPause, Pause)])
            {
                HeldFirst();
                HeldLast();
                Assert.Empty(_pc.Held);

                var other = _pc.Watch();
                HeldFirst();
                Assert.Equal([held.Name + " down", with.Name + " down", held.Name + " up", with.Name + " up"], other.Take());
                HeldLast();
                Assert.Equal([alone.Name + " down", held.Name + " down", alone.Name + " up", held.Name + " up"], other.Take());
                Assert.Empty(_pc.Held);
                _pc.Capture.End(other, WatchCaptureEnd.Asked);
                _pc.IsItsOwnAgain();

                void HeldFirst()
                {
                    _pc.Press(held);
                    _pc.Press(with);
                    _pc.Release(held);
                    _pc.Release(alone);
                }

                void HeldLast()
                {
                    _pc.Press(alone);
                    _pc.Press(held);
                    _pc.Release(with);
                    _pc.Release(held);
                }
            }
        }

        /// <summary>AltGr is held on a German keyboard while a window with an
        /// English layout comes to the front. Windows makes up no Ctrl for its
        /// up then, and no hook stays in for one.</summary>
        [Fact]
        public void AltGrThatComesUpInAnotherLayout_LeavesNothingBehind()
        {
            var other = _pc.Watch();
            _pc.Press(MadeUpCtrl);
            _pc.Press(RightAlt);
            _pc.IsInFront = false;
            Assert.False(_pc.Release(RightAlt));
            Assert.Equal(["AltGr down", "all up", "OtherWindow"], other.Take());
            _pc.IsItsOwnAgain();
        }

        /// <summary>Ctrl is held at the start, and AltGr on a German keyboard is
        /// pressed after it. AltGr is the other PC's with the Ctrl that Windows
        /// makes up for it, and does not let go of the one that is held
        /// here.</summary>
        [Fact]
        public void AltGr_LeavesACtrlAloneThatIsHeldHere()
        {
            _pc.Press(LeftCtrl);
            var other = _pc.Watch();
            Assert.False(_pc.Press(MadeUpCtrl) || _pc.Press(RightAlt));
            Assert.False(_pc.Release(MadeUpCtrl) || _pc.Release(RightAlt));
            Assert.Single(_pc.Held);
            Assert.True(_pc.Release(LeftCtrl));
            Assert.Equal(["AltGr down", "AltGr up"], other.Take());
        }

        /// <summary>The number pad's 8 and the arrow key are two keys, also
        /// while Num Lock is off and Windows calls both the same.</summary>
        [Fact]
        public void TheArrowAndTheNumberPad_AreTwoKeys()
        {
            var other = _pc.Watch();
            _pc.Press(PadUp);
            _pc.Press(Up);
            _pc.Release(PadUp);
            _pc.Release(Up);
            Assert.Equal(["PadUp down", "Up down", "PadUp up", "Up up"], other.Take());
        }

        /// <summary>Each Shift goes down and up by itself.</summary>
        [Fact]
        public void BothShifts_AreTwoKeys()
        {
            var other = _pc.Watch();
            _pc.Press(LeftShift);
            _pc.Press(RightShift);
            _pc.Release(LeftShift);
            _pc.Press(A);
            _pc.Release(A);
            _pc.Release(RightShift);
            Assert.Equal(["Shift down", "RightShift down", "Shift up", "A down", "A up", "RightShift up"], other.Take());
            Assert.Empty(other.Held);
        }

        /// <summary>What Windows itself listens to reaches the other PC's
        /// Windows and not this one's.</summary>
        [Fact]
        public void TheWindowsKeyAltTabAltF4AndCtrlEsc_GoToTheOtherPc()
        {
            var other = _pc.Watch();
            foreach (var (held, key) in ((Key, Key)[])[(Windows, Tab), (LeftAlt, Tab), (LeftAlt, F4), (LeftCtrl, Esc)])
            {
                Assert.False(_pc.Press(held) || _pc.Press(key) || _pc.Release(key) || _pc.Release(held));
                Assert.Equal([held.Name + " down", key.Name + " down", key.Name + " up", held.Name + " up"], other.Take());
            }
        }

        /// <summary>The five buttons and both wheels.</summary>
        [Fact]
        public void ButtonsAndWheels_WorkOnTheOtherPcOnly()
        {
            var other = _pc.Watch();
            for (int i = 0; i < 5; i++) Assert.False(_pc.Button(i, true) || _pc.Button(i, false));
            Assert.Equal(["button 1 down", "button 1 up", "button 2 down", "button 2 up", "button 3 down", "button 3 up",
                "button 4 down", "button 4 up", "button 5 down", "button 5 up"], other.Take());
            Assert.True(_pc.Capture.Wheel(120, false) && _pc.Capture.Wheel(-120, true));
            _pc.Clock.Turn(1);
            Assert.True(_pc.Capture.Wheel(-7, false));
            Assert.Equal(["wheel 120", "sideways -120", "wheel -7"], other.Take());
        }

        /// <summary>A wheel with fine steps turns a thousand times a second, and
        /// 63 words that were not heard end a capture. So its steps go over
        /// added up, 125 times a second at most. The first one goes at once, the
        /// last ones do not stay behind, and none is lost.</summary>
        [Fact]
        public void AFastWheel_IsAddedUp()
        {
            var other = _pc.Watch();
            Assert.True(_pc.Capture.Wheel(15, false));
            Assert.Equal(["wheel 15"], other.Take());
            for (int i = 0; i < 400; i++)
            {
                _pc.Clock.Turn(0.001);
                Assert.True(_pc.Capture.Wheel(-15, false));
            }
            var turns = Turns();
            Assert.InRange(turns.Length, 45, 51);
            Assert.Equal(-15 * 400, turns.Sum());

            // Down and up again at once is no turn.
            _pc.Capture.Wheel(-15, false);
            _pc.Capture.Wheel(-15, false);
            _pc.Capture.Wheel(15, false);
            Assert.Equal([-15], Turns());

            // The 500 notches of a script do not fit into one word.
            for (int i = 0; i < 500; i++) _pc.Capture.Wheel(120, false);
            Assert.Equal(120 * 500, Turns().Sum());

            int[] Turns()
            {
                _pc.Clock.Turn(1);
                return [.. other.Take().Select(w => int.Parse(w["wheel ".Length..]))];
            }
        }

        /// <summary>The steps that wait come before the key, the click or the
        /// other wheel that follows them, and do not hurry a Z on that waits for
        /// the rest of Ctrl+Alt+Shift+Z.</summary>
        [Fact]
        public void AWheelThatWaits_KeepsItsPlace()
        {
            var other = _pc.Watch();
            _pc.Capture.Wheel(1, false);
            _pc.Capture.Wheel(2, false);
            _pc.Press(A);
            _pc.Capture.Wheel(3, false);
            _pc.Button(0, true);
            _pc.Capture.Wheel(4, false);
            _pc.Capture.Wheel(5, true);
            _pc.Release(A);
            Assert.Equal(["wheel 1", "wheel 2", "A down", "wheel 3", "button 1 down", "wheel 4", "sideways 5", "A up"], other.Take());

            _pc.Press(LeftCtrl);
            _pc.Press(LeftAlt);
            _pc.Capture.Wheel(6, false);
            _pc.Press(Z);
            _pc.Clock.Turn(0.01);
            _pc.Press(LeftShift);
            Assert.Equal(["Ctrl down", "Alt down", "wheel 6", "all up", "Shortcut"], other.Take());
        }

        /// <summary>This PC's pointer stays where it is, and the other PC gets
        /// the mouse's own counts, only while the capture runs.</summary>
        [Fact]
        public void TheMouse_MovesTheOtherPcsPointerOnly()
        {
            _pc.Capture.Moved(100, 100);
            Assert.False(_pc.Capture.Move());
            var other = _pc.Watch();
            Assert.True(_pc.Capture.Move());
            _pc.Capture.Moved(5, -3);
            _pc.Capture.Moved(1, 1);
            Assert.Equal((6, -2), (other.X, other.Y));
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            _pc.Capture.Moved(100, 100);
            Assert.False(_pc.Capture.Move());
            Assert.Equal((6, -2), (other.X, other.Y));
        }

        /// <summary>When another window is in front, the next key, click, turn
        /// or move belongs to it, also when nobody told the capture. The other
        /// PC hears none of it.</summary>
        [Theory]
        [InlineData("key")]
        [InlineData("click")]
        [InlineData("wheel")]
        [InlineData("move")]
        [InlineData("nothing")]
        public void AnotherWindowInFront_HasTheKeyboardAndTheMouse(string what)
        {
            var other = _pc.Watch();
            _pc.Press(LeftAlt);
            _pc.IsInFront = false;
            Assert.True(what switch
            {
                "key" => _pc.Press(A),
                "click" => _pc.Button(0, true),
                "wheel" => !_pc.Capture.Wheel(120, false),
                "move" => !_pc.Capture.Move(),
                _ => Looked(),
            });
            Assert.Equal(["Alt down", "all up", "OtherWindow"], other.Take());
            Assert.False(_pc.Release(LeftAlt));
            Assert.False(_pc.Capture.NeedsHooks);

            bool Looked() { _pc.Capture.Look(); return true; }
        }

        /// <summary>The shortcut's last key, pressed when another window is in
        /// front already, is that window's.</summary>
        [Fact]
        public void TheShortcutInAnotherWindow_IsThatWindows()
        {
            var other = _pc.Watch();
            foreach (var key in s_shortcut[..3]) _pc.Press(key);
            _pc.IsInFront = false;
            Assert.True(_pc.Press(Z));
            Assert.Equal("OtherWindow", other.Take()[^1]);
        }

        /// <summary>When too much was not heard, the user has the keyboard back,
        /// and the key that did not fit is not left hanging here.</summary>
        [Fact]
        public void WhatDoesNotFit_EndsTheCapture()
        {
            var other = _pc.Watch();
            other.Room = 2;
            Assert.False(_pc.Press(A) || _pc.Release(A));
            Assert.False(_pc.Press(Q));
            Assert.Equal(["A down", "A up", "all up", "NotHeard"], other.Take());
            Assert.False(_pc.Release(Q));
            _pc.IsItsOwnAgain();

            // The wheel in front of a click does not fit. The click is not left
            // to this PC, where it would hit the window.
            other = _pc.Watch();
            _pc.Capture.Wheel(1, false);
            _pc.Capture.Wheel(2, false);
            other.Room = 0;
            Assert.False(_pc.Button(0, true));
            Assert.Equal(["wheel 1", "all up", "NotHeard"], other.Take());
            Assert.False(_pc.Button(0, false));
            _pc.IsItsOwnAgain();
        }

        /// <summary>Two windows that watch: the second one takes the keyboard
        /// and the mouse from the first. A key that was held then works in
        /// neither, until it is pressed again. The first one's end does not
        /// touch the second.</summary>
        [Fact]
        public void ASecondWindow_EndsTheFirst()
        {
            var first = _pc.Watch();
            _pc.Press(A);
            var second = _pc.Watch();
            Assert.Equal(["A down", "all up", "OtherCapture"], first.Take());
            Assert.True(_pc.Capture.RunsFor(second) && !_pc.Capture.RunsFor(first));
            Assert.True(_pc.Listens);
            Assert.False(_pc.Press(A) || _pc.Release(A));
            Assert.Empty(second.Take());

            _pc.Capture.End(first, WatchCaptureEnd.Asked);
            _pc.Press(A);
            Assert.Equal(["A down"], second.Take());
            Assert.Empty(first.Take());
        }

        /// <summary>The mice are ready before the first move counts. Otherwise
        /// a pointer that reports places would jump over there, from where the
        /// last capture left it.</summary>
        [Fact]
        public void TheMice_AreReadyBeforeTheFirstMoveCounts()
        {
            InputCapture capture = null;
            bool? ran = null;
            capture = new InputCapture(_ => ran ??= capture.Runs);
            capture.Start(new OtherPc(), () => true);
            Assert.False(ran);
            Assert.True(capture.Runs);
        }

        /// <summary>A capture ends on the hook's thread while its window asks
        /// whether it runs. The window hears no when all of the end has been
        /// said, so nothing of its next capture gets in front of that.</summary>
        [Fact]
        public void ACapture_IsOverWhenItsEndHasBeenSaid()
        {
            var other = _pc.Watch();
            bool? runs = null;
            var window = new Thread(() => runs = _pc.Capture.RunsFor(other)) { IsBackground = true };
            other.AtTheRelease = () => { window.Start(); Assert.False(window.Join(50)); };
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            Assert.True(window.Join(30_000));
            Assert.False(runs);
        }

        /// <summary>Ctrl+Alt+Del, the lock screen or a security prompt. Windows
        /// shows the hooks nothing of it, so the capture is over, and no key is
        /// kept back that may have come up there.</summary>
        [Fact]
        public void AnotherDesktop_LeavesNothingBehind()
        {
            var other = _pc.Watch();
            _pc.Press(LeftCtrl);
            _pc.Press(LeftAlt);
            _pc.Press(Z);
            _pc.LockAndUnlock();
            Assert.Equal(["Ctrl down", "Alt down", "all up", "OtherDesktop"], other.Take());
            Assert.Equal(1, _pc.Freed);
            _pc.IsItsOwnAgain();

            // The two did not stay behind as a part of the shortcut either.
            other = _pc.Watch();
            _pc.Press(LeftShift);
            _pc.Press(Z);
            Assert.Equal(["Shift down", "Z down"], other.Take());
        }

        /// <summary>A key whose up never came, because its keyboard was
        /// unplugged: its next press is a press, on whichever PC has the
        /// keyboard then.</summary>
        [Fact]
        public void AnUpThatNeverCame_DoesNotKeepTheNextPress()
        {
            var other = _pc.Watch();
            _pc.Press(A);
            _pc.Press(Q);
            _pc.Clock.Turn(3.001);
            _pc.Press(A);
            Assert.Equal(["A down", "Q down", "A up", "A down"], other.Take());
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            _pc.Clock.Turn(2);
            Assert.False(_pc.Press(A));
            Assert.True(_pc.Press(Q));
            Assert.False(_pc.Release(A));
            Assert.True(_pc.Release(Q));
            _pc.IsItsOwnAgain();
        }

        /// <summary>The same for a button, which does not repeat.</summary>
        [Fact]
        public void AButtonThatNeverCameUp_DoesNotKeepTheNextClick()
        {
            var other = _pc.Watch();
            _pc.Button(0, true);
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            Assert.True(_pc.Button(0, true));
            Assert.True(_pc.Button(0, false));
            _pc.IsItsOwnAgain();

            other = _pc.Watch();
            _pc.Button(0, true);
            _pc.Button(0, true);
            Assert.Equal(["button 1 down", "button 1 up", "button 1 down"], other.Take());
        }

        /// <summary>This PC's Num Lock decides whether its number pad sends
        /// digits or arrows, so it works here, and the other PC's lamp goes
        /// along.</summary>
        [Fact]
        public void NumLock_WorksOnBoth()
        {
            var other = _pc.Watch();
            Assert.True(_pc.Press(NumLock));
            Assert.True(_pc.Release(NumLock));
            Assert.Equal(["NumLock down", "NumLock up"], other.Take());
            _pc.Press(NumLock);
            _pc.Capture.End(other, WatchCaptureEnd.Asked);
            Assert.True(_pc.Release(NumLock));
            _pc.IsItsOwnAgain();
        }

        /// <summary>An on-screen keyboard or a dictation types text that has no
        /// key. It goes over as text.</summary>
        [Fact]
        public void TextWithoutAKey_GoesOverAsText()
        {
            var packet = new Key("text", 0xE7, 'é');
            Assert.True(_pc.Press(packet) && _pc.Release(packet));
            var other = _pc.Watch();
            Assert.False(_pc.Press(packet) || _pc.Release(packet));
            Assert.Equal(["text é"], other.Take());
        }

        /// <summary>Some keys of a Korean and a Japanese keyboard do not say
        /// when they come up, or say so as another key and only sometimes. So
        /// Windows calls such a key held for good once it was pressed. Each
        /// press of it goes over as a short one, and no hook waits for its up
        /// afterwards.</summary>
        [Fact]
        public void AKeyWithoutAnUp_IsAShortPressThere()
        {
            foreach (var key in (Key[])[Hangul, Hanja, Eisu, Kana, Kanji])
            {
                Assert.True(_pc.Press(key));
                _pc.LockAndUnlock(key);
                var other = _pc.Watch();
                Assert.False(_pc.Press(key));
                _pc.Clock.Turn(5);
                Assert.False(_pc.Press(key));
                // Of these two Windows sometimes says that the other came up.
                if (key == Eisu || key == Kana) Assert.False(_pc.Release(key with { Vk = key == Eisu ? Kana.Vk : Eisu.Vk }));
                string[] heard = [key.Name + " down", key.Name + " up"];
                Assert.Equal([.. heard, .. heard], other.Take());
                _pc.Capture.End(other, WatchCaptureEnd.Asked);
                Assert.False(_pc.Capture.NeedsHooks);
                Assert.True(_pc.Press(key));
            }
        }

        /// <summary>A key that Windows has no name for, such as one that a
        /// laptop's own software listens to, stays this PC's. So does an up
        /// whose press nobody saw.</summary>
        [Fact]
        public void WhatIsNoKey_StaysHere()
        {
            var other = _pc.Watch();
            foreach (int vk in (int[])[0, 0xFF])
                Assert.True(_pc.Press(new Key("none", vk, 0x5D)) && _pc.Release(new Key("none", vk, 0x5D)));
            Assert.True(_pc.Release(A));
            Assert.Empty(other.Take());
        }

        /// <summary>
        /// Thousands of keys, clicks, starts and ends in no order at all, and
        /// after each one: nothing is down on a PC that the user does not hold,
        /// no new press reaches this PC while the other one has the keyboard,
        /// and none reaches the other PC without a capture. With everything let
        /// go, this PC is its user's own. The same with the Hangul key of a
        /// Korean keyboard, which does not say when it comes up, and when a
        /// remote control program sends all of it and gives its keys one scan
        /// code.
        /// </summary>
        [Theory]
        [InlineData(1, false, false)]
        [InlineData(2, false, false)]
        [InlineData(3, false, false)]
        [InlineData(4, false, false)]
        [InlineData(5, false, true)]
        [InlineData(6, false, true)]
        [InlineData(7, false, true)]
        [InlineData(8, false, true)]
        [InlineData(1, true, false)]
        [InlineData(2, true, false)]
        [InlineData(3, true, false)]
        [InlineData(4, true, false)]
        public void WhateverTheUserDoes_NothingStaysDown(int seed, bool isSent, bool isKorean)
        {
            var random = new Random(seed);
            var madeUpCtrl = MadeUpCtrl with { IsSent = isSent };
            // The keys under the user's fingers. A key repeats with the name it
            // has at that moment.
            Key[] keys = [LeftCtrl, RightCtrl, LeftAlt, RightAlt, LeftShift, RightShift, Z, Y, A, Enter, PadEnter, Pad8, Tab, Windows, PrintScreen, Pause];
            if (isKorean) keys = [.. keys, Hangul];
            var held = new List<Key>();
            // What Windows has called each of them since it went down.
            var names = new Dictionary<Key, HashSet<int>>();
            // The keys that the hooks know by their index alone, because they
            // were held on the lock screen.
            var noted = new HashSet<int>();
            // The Shifts that Windows has let go for a key of the number pad.
            var gone = new List<Key>();
            var buttons = new HashSet<int>();
            OtherPc other = null;
            bool isGerman = false;

            for (int step = 0; step < 6_000; step++)
            {
                switch (random.Next(20))
                {
                    case < 7:
                        var key = keys[random.Next(keys.Length)];
                        if (held.Contains(key)) break;
                        Down(key, isNew: true);
                        if (key != Hangul) held.Add(key);
                        break;
                    case < 14 when held.Count > 0:
                        key = held[random.Next(held.Count)];
                        Up(key);
                        held.Remove(key);
                        break;
                    case 14 when held.Count > 0:
                        Down(held[^1], isNew: false);
                        break;
                    case 15:
                        int button = random.Next(5);
                        if (buttons.Remove(button)) _pc.Button(button, false);
                        else
                        {
                            bool runs = _pc.Capture.Runs && _pc.IsInFront;
                            Assert.Equal(!runs, _pc.Button(button, true));
                            buttons.Add(button);
                        }
                        break;
                    case 16:
                        _pc.Clock.Turn(random.Next(60) / 1000.0);
                        break;
                    case 17:
                        _pc.IsInFront = true;
                        other = _pc.Watch();
                        break;
                    case 18 when random.Next(3) == 0:
                        if (random.Next(2) == 0) _pc.IsInFront = false;
                        else if (other != null) other.Room = random.Next(4);
                        break;
                    case 18:
                        // A program's key that changes its name is another key.
                        isGerman = !isGerman && !isSent;
                        _pc.Capture.Wheel(random.Next(3) - 1, random.Next(2) == 0);
                        break;
                    case 19 when random.Next(6) == 0:
                        // Some of the keys come up on the lock screen.
                        held.RemoveAll(_ => random.Next(2) == 0);
                        buttons.Clear();
                        var still = held.Select(Now).ToList();
                        if (held.Contains(RightAlt)) still.Add(madeUpCtrl);
                        // Windows calls this one held since its first press.
                        if (isKorean) still.Add(Hangul);
                        gone.Clear();
                        _pc.LockAndUnlock([.. still]);
                        noted = still.Select(k => k.Index).ToHashSet();
                        break;
                }
                var down = held.Select(k => Now(k).Place).Concat(buttons.Select(b => ~b)).ToHashSet();
                if (held.Contains(RightAlt)) down.Add(madeUpCtrl.Place);
                if (isKorean) down.Add(Hangul.Place);
                Assert.Subset(down, _pc.Held);
                if (other != null)
                {
                    Assert.Subset(held.SelectMany(k => names[k]).Concat(buttons.Select(b => 0x10000 | b + 1)).ToHashSet(), other.Held);
                    if (!_pc.Capture.Runs) Assert.Empty(other.Held);
                }
            }

            if (other != null) _pc.Capture.End(other, WatchCaptureEnd.Asked);
            foreach (var key in held.ToList())
            {
                Up(key);
                held.Remove(key);
            }
            foreach (int button in buttons) _pc.Button(button, false);
            _pc.Clock.Turn(4);
            _pc.Held.Remove(Hangul.Place);
            _pc.IsItsOwnAgain();

            void Down(Key key, bool isNew)
            {
                if (key == Pad8) LetShiftGo(); else if (isNew) PutShiftBack(isMadeUp: true);
                bool runs = _pc.Capture.Runs && _pc.IsInFront;
                if (isNew) names[key] = new();
                names[key].Add(Now(key).Identity);
                bool isNoted = noted.Contains(Now(key).Index);
                if (key == RightAlt) Say(madeUpCtrl, true);
                bool isHere = Say(Now(key), true);
                if (isNew && runs && (!isNoted || key == Hangul)) Assert.False(isHere, key.Name);
                // The Z that a German layout makes of a Y counts as the Z that
                // is held already.
                if (isNew && !runs && !_pc.Capture.Runs && !held.Any(k => names[k].Contains(Now(key).Identity))) Assert.True(isHere, key.Name);
            }

            void Up(Key key)
            {
                if (key == Pad8) LetShiftGo();
                if (key == RightAlt) Say(madeUpCtrl, false);
                Say(Now(key), false);
                gone.Remove(key);
                if (key == Pad8) PutShiftBack(isMadeUp: false);
            }

            // With Num Lock on, the arrow on the number pad's 8 is one without
            // Shift. So Windows lets Shift go before the 8 goes down or up. It
            // puts Shift back when the 8 is up, or before the next other key.
            void LetShiftGo()
            {
                if (isSent) return;
                foreach (var shift in (Key[])[LeftShift, RightShift])
                    if (held.Contains(shift) && !gone.Contains(shift))
                    {
                        gone.Add(shift);
                        Say(shift with { Scan = shift.Scan | 0x200 }, false);
                    }
            }

            void PutShiftBack(bool isMadeUp)
            {
                foreach (var shift in gone) Say(isMadeUp ? shift with { Scan = shift.Scan | 0x200 } : shift, true);
                gone.Clear();
            }

            bool Say(Key key, bool isDown)
            {
                noted.Remove(key.Index);
                return _pc.Say(key, isDown);
            }

            // Shift makes an arrow of the number pad's 8, and Print Screen and
            // Pause have another scan code with Alt and with Ctrl.
            Key Now(Key key) => isSent ? key with { Scan = 0x1D, IsSent = true }
                : key == Pad8 && (held.Contains(LeftShift) || held.Contains(RightShift)) ? PadUp
                : key == PrintScreen && (held.Contains(LeftAlt) || held.Contains(RightAlt)) ? SysRq
                : key == Pause && (held.Contains(LeftCtrl) || held.Contains(RightCtrl)) ? CtrlPause
                : isGerman && key == Y ? YInGerman : isGerman && key == Z ? ZInGerman : key;
        }
    }
}
