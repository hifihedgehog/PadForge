using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.RemotePlay;

namespace PadForge.Tests
{
    /// <summary>Stands in for what Windows says of the desktop: two displays,
    /// the left one of them above and beside the main one.</summary>
    internal sealed class StandInDesktop : RemotePlayDesktop
    {
        internal const string Left = @"\\.\DISPLAY2", Main = @"\\.\DISPLAY1";

        internal Int32Rect MainBounds = new(0, 0, 1920, 1080);
        internal bool Swapped;
        /// <summary>What the layout has: the key of each character, and the keys
        /// at places.</summary>
        internal readonly Dictionary<char, short> Keys = new();
        internal readonly Dictionary<ushort, ushort> Places = new();
        /// <summary>Whether the pointer shows, and where it is.</summary>
        internal (bool Shown, (int X, int Y)? At) Arrow = (true, (0, 0));
        /// <summary>How often it was asked where a display is, and for the
        /// pointer.</summary>
        internal int Looks, Glances;

        internal override Int32Rect BoundsOf(string display)
        {
            Looks++;
            return display == Left ? new Int32Rect(-2560, -300, 2560, 1440) : MainBounds;
        }

        internal override Int32Rect Whole => new(-2560, -300, 4480, 1440);
        internal override bool ButtonsSwapped => Swapped;
        internal override (bool Shown, (int X, int Y)? At) Pointer { get { Glances++; return Arrow; } }
        internal override short KeyOf(char character) => Keys.GetValueOrDefault(character, (short)-1);
        internal override ushort KeyAt(ushort place) => Places.GetValueOrDefault(place);
    }

    /// <summary>Stands in for Windows behind PadForge's output queue, and reads
    /// what it takes from there. The queue is one for the whole
    /// program.</summary>
    internal sealed class QueuedInput : IDisposable
    {
        private readonly List<InputManager.InjectedEvent> _taken = new();
        private readonly Int32Rect _desktop;

        /// <summary>How many events of a call it takes. It takes none while a
        /// prompt for rights or the lock screen has the display.</summary>
        internal volatile int Takes = int.MaxValue;

        internal QueuedInput(RemotePlayDesktop desktop)
        {
            _desktop = desktop.Whole;
            InputManager.FlushPendingInput();
            InputManager.TakenForTest = batch =>
            {
                var taken = batch.Take(Takes).ToArray();
                lock (_taken) _taken.AddRange(taken);
                return (uint)taken.Length;
            };
        }

        /// <summary>What Windows took since it was asked last. A key by its
        /// place is "1E" or "E048", one by its virtual key "A1/36", and a
        /// character stands in quotes. + is down and - is up.</summary>
        internal string Next()
        {
            InputManager.FlushPendingInput();
            return Taken();
        }

        /// <summary>The same, of what somebody else sent on.</summary>
        internal string Taken()
        {
            lock (_taken)
            {
                string words = string.Join(" ", _taken.Select(Word));
                _taken.Clear();
                return words;
            }
        }

        private string Word(InputManager.InjectedEvent e)
        {
            const uint ExtendedKey = 1, KeyUp = 2, Unicode = 4, ByPlace = 8;
            if (e.Keyboard)
            {
                string place = ((e.Flags & ExtendedKey) != 0 ? "E0" : "") + e.Scan.ToString("X2");
                string key = (e.Flags & Unicode) != 0 ? "'" + (char)e.Scan + "'" : (e.Flags & ByPlace) != 0 ? place : $"{e.Vk:X2}/{place}";
                return key + ((e.Flags & KeyUp) != 0 ? "-" : "+");
            }
            return e.Flags switch
            {
                0x0001 => $"by {e.Dx},{e.Dy}",
                // Windows takes a share of the whole desktop, and drops what is left of a pixel.
                0xC001 => $"at {(e.Dx * _desktop.Width >> 16) + _desktop.X},{(e.Dy * _desktop.Height >> 16) + _desktop.Y}",
                0x0002 => "left+", 0x0004 => "left-", 0x0008 => "right+", 0x0010 => "right-", 0x0020 => "middle+", 0x0040 => "middle-",
                0x0080 => $"x{e.Data}+", 0x0100 => $"x{e.Data}-",
                0x0800 => $"wheel {(int)e.Data}", 0x1000 => $"sideways {(int)e.Data}",
                _ => e.ToString(),
            };
        }

        public void Dispose()
        {
            InputManager.TakenForTest = null;
            InputManager.FlushPendingInput();
        }
    }

    /// <summary>
    /// What a device that watches does on this PC: where on the display a finger
    /// or the pointer lands, which keys, clicks and characters go to Windows and
    /// in what order, what counts, and when everything goes up. The screen is a
    /// stand-in, and what the output queue sends is read before it reaches
    /// Windows, which the test host never lets it.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RemotePlayInputTests
    {
        private const string Left = StandInDesktop.Left, Main = StandInDesktop.Main;

        /// <summary>A PC and a device that may control it.</summary>
        private sealed class Rig : IDisposable
        {
            public readonly TouchedScreen Screen = new();
            public readonly TurnedClock Clock = new();
            public readonly StandInDesktop Desk = new();
            public readonly RemotePlayLine Line = new();
            public readonly RemotePlayInput Input;
            private readonly QueuedInput _sent;

            public Rig()
            {
                _sent = new QueuedInput(Desk);
                Input = Another();
            }

            /// <summary>One more device that sees the main display.</summary>
            public RemotePlayInput Another()
            {
                var input = new RemotePlayInput(Screen.Touches, Desk, Clock) { PointerSeen = Line.Tell, Released = Line.TellReleased };
                input.Show(Main);
                input.On = true;
                return input;
            }

            /// <summary>One message of the page, as PlayPageInput hands it
            /// on.</summary>
            public void Touch(int finger, PlayTouchPhase phase, int x = 0, int y = 0)
            {
                Input.Touch(new[] { new PlayTouch(finger, phase, x, y) });
                Input.Hold();
            }

            public void Down(int x = 0, int y = 0, int finger = 0) => Touch(finger, PlayTouchPhase.Down, x, y);

            public void Key(int scan, bool on, bool extended = false, int code = 0)
                => Input.Apply(new PlayInputEvent(on ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, extended, (ushort)code, (ushort)scan));

            public void Tap(int scan, bool extended = false, int code = 0)
            {
                Key(scan, true, extended, code);
                Key(scan, false, extended, code);
            }

            public void Button(int number, bool on)
                => Input.Apply(new PlayInputEvent(on ? PlayInputKind.ButtonDown : PlayInputKind.ButtonUp, false, (ushort)number, 0));

            public void Turn(PlayInputKind wheel, int units) => Input.Apply(new PlayInputEvent(wheel, false, (ushort)units, 0));

            public void Type(string text) => Type(Input, text);

            public static void Type(RemotePlayInput input, string text)
            {
                foreach (char c in text) input.Apply(new PlayInputEvent(PlayInputKind.Character, false, c, 0));
            }

            public string Sent() => _sent.Next();

            /// <summary>How many events of a call Windows takes.</summary>
            public int Takes { set => _sent.Takes = value; }

            /// <summary>What the device has heard since it was asked last: of the
            /// pointer, and that this PC let go of what it held.</summary>
            public string Told()
            {
                var words = new List<string>();
                while (Line.News.TryRead(out var news))
                    words.Add(news.Released ? "released"
                        : (news.Pointer.Value.Shown ? "shown" : "hidden") + (news.Pointer.Value.At is { } at ? $" {at.X},{at.Y}" : ""));
                return string.Join(" | ", words);
            }

            public void Dispose()
            {
                Input.Dispose();
                Screen.Dispose();
                _sent.Dispose();
            }
        }

        // ─────────────────────────────────────────────
        //  Fingers and the pointer
        // ─────────────────────────────────────────────

        /// <summary>A place in the picture is that place on its display,
        /// wherever that stands, and never beside it.</summary>
        [Theory]
        [InlineData(Main, 0, 0, "0,0")]
        [InlineData(Main, 65535, 65535, "1919,1079")]
        [InlineData(Main, 32768, 16384, "960,270")]
        [InlineData(Left, 0, 0, "-2560,-300")]
        [InlineData(Left, 65535, 65535, "-1,1139")]
        [InlineData(Left, 32768, 32768, "-1280,420")]
        public void APlaceInThePicture_IsThatPlaceOnItsDisplay(string display, int x, int y, string at)
        {
            using var rig = new Rig();
            rig.Input.Show(display);
            rig.Down(x, y);
            Assert.Equal("0 down " + at, rig.Screen.Next());
            rig.Input.Point(x, y);
            Assert.Equal("at " + at, rig.Sent());
        }

        /// <summary>A game changed the display's size: the next finger lands
        /// right. One that is down goes on in the size it began in, since the
        /// picture is still that one.</summary>
        [Fact]
        public void AFinger_FollowsTheDisplaysSize()
        {
            using var rig = new Rig();
            rig.Down(32768, 32768);
            Assert.Equal("0 down 960,540", rig.Screen.Next());
            rig.Desk.MainBounds = new Int32Rect(0, 0, 1280, 720);
            rig.Touch(0, PlayTouchPhase.Move, 0, 32768);
            Assert.Equal("0 move 0,540", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Up);
            Assert.Equal("0 up 0,540", rig.Screen.Next());
            rig.Down(32768, 32768);
            Assert.Equal("0 down 640,360", rig.Screen.Next());
        }

        /// <summary>A mouse moves up to 1,000 times a second, and Windows is
        /// asked where the display is 20 times at most. A game's new size counts
        /// from then on, and another display at once.</summary>
        [Fact]
        public void ThePointer_FollowsTheDisplaysSize_AndSeldomAsks()
        {
            using var rig = new Rig();
            rig.Input.Point(65535, 0);
            rig.Desk.MainBounds = new Int32Rect(0, 0, 1280, 720);
            for (int i = 0; i < 49; i++)
            {
                rig.Clock.Turn(0.001);
                rig.Input.Point(65535, 0);
            }
            Assert.Equal((1, "at 1919,0"), (rig.Desk.Looks, rig.Sent()));
            rig.Clock.Turn(0.001);
            rig.Input.Point(65535, 0);
            Assert.Equal((2, "at 1279,0"), (rig.Desk.Looks, rig.Sent()));

            rig.Input.Show(Left);
            rig.Input.Point(0, 0);
            Assert.Equal((3, "at -2560,-300"), (rig.Desk.Looks, rig.Sent()));
            // It was unplugged.
            rig.Desk.MainBounds = default;
            rig.Input.Show(Main);
            rig.Input.Point(0, 0);
            Assert.Equal("", rig.Sent());
        }

        /// <summary>A click lands where the pointer was put before it, and
        /// motion counts from where it was then.</summary>
        [Fact]
        public void PlacesMotionAndClicks_KeepTheirOrder()
        {
            using var rig = new Rig();
            rig.Input.Move(5, -3);
            rig.Input.Move(1, 1);
            rig.Input.Point(32768, 16384);
            rig.Button(1, true);
            rig.Input.Move(7, 7);
            rig.Turn(PlayInputKind.Wheel, -120);
            rig.Turn(PlayInputKind.WheelSideways, 40);
            rig.Button(1, false);
            rig.Input.Point(0, 0);
            Assert.Equal("by 6,-2 at 960,270 left+ by 7,7 wheel -120 sideways 40 left- at 0,0", rig.Sent());
        }

        /// <summary>While Windows is busy only the last place counts, unless
        /// something came between two. Another device has its own.</summary>
        [Fact]
        public void PlacesThatWait_BecomeTheLast()
        {
            using var rig = new Rig();
            using var tablet = rig.Another();
            rig.Input.Point(0, 0);
            rig.Input.Point(65535, 0);
            rig.Input.Point(65535, 65535);
            Assert.Equal("at 1919,1079", rig.Sent());
            rig.Input.Point(0, 0);
            rig.Input.Move(1, 1);
            rig.Input.Point(0, 65535);
            tablet.Point(65535, 0);
            tablet.Point(65535, 65535);
            rig.Input.Point(0, 0);
            rig.Button(1, true);
            rig.Input.Point(0, 65535);
            Assert.Equal("at 0,0 by 1,1 at 0,1079 at 1919,1079 at 0,0 left+ at 0,1079", rig.Sent());
        }

        /// <summary>The device says what a button is for. A user who swapped the
        /// left and the right one has the other one pressed for it.</summary>
        [Theory]
        [InlineData(false, "left+ left- middle+ middle- right+ right- x1+ x1- x2+ x2-")]
        [InlineData(true, "right+ right- middle+ middle- left+ left- x1+ x1- x2+ x2-")]
        public void AButton_IsTheOneForWhatItDoes(bool swapped, string sent)
        {
            using var rig = new Rig();
            rig.Desk.Swapped = swapped;
            for (int number = 0; number <= 6; number++)
            {
                rig.Button(number, true);
                rig.Button(number, false);
            }
            Assert.Equal(sent, rig.Sent());
        }

        // ─────────────────────────────────────────────
        //  Whether this PC shows its pointer
        // ─────────────────────────────────────────────

        /// <summary>Each question has its answer, also when it is the same one.
        /// The pointer's place is counted in the device's picture, so that a
        /// mouse that goes there leaves the pointer on its pixel. On another
        /// display it has none, and neither has one that Windows says nothing
        /// about.</summary>
        [Theory]
        [InlineData(true, 1919, 270, "shown 65518,16414")]
        [InlineData(false, 0, 1079, "hidden 17,65505")]
        [InlineData(true, 1920, 0, "shown")]
        [InlineData(true, -1, 0, "shown")]
        [InlineData(false, 0, 1080, "hidden")]
        [InlineData(true, null, null, "shown")]
        public void AQuestionForThePointer_IsAnsweredEachTime(bool shown, int? x, int? y, string told)
        {
            using var rig = new Rig();
            rig.Desk.Arrow = (shown, x is { } atX && y is { } atY ? (atX, atY) : null);
            for (int i = 0; i < 2; i++)
            {
                rig.Input.AskPointer();
                Assert.Equal(told, rig.Told());
            }

            string[] parts = told.Split(' ', ',');
            if (parts.Length == 1) return;
            rig.Desk.Arrow = (true, null);
            rig.Input.Point(int.Parse(parts[1]), int.Parse(parts[2]));
            Assert.Equal($"at {x},{y}", rig.Sent());
        }

        /// <summary>A page asks on and on and reads nothing. One answer waits for
        /// it, with what was said last, or they would fill PadForge's
        /// memory.</summary>
        [Fact]
        public void AnswersThatNobodyReads_AreOne()
        {
            using var rig = new Rig();
            for (int x = 0; x < 1000; x++)
            {
                rig.Desk.Arrow = (true, (x, 270));
                rig.Input.AskPointer();
            }
            Assert.Equal($"shown {InputManager.StepOf(999, 1920)},16414", rig.Told());
            rig.Input.AskPointer();
            rig.Desk.Arrow = (false, null);
            rig.Input.Point(0, 0);
            Assert.Equal("hidden", rig.Told());
        }

        /// <summary>A game hides the pointer, keeps it in the middle, and turns
        /// its view by how far it got away from there. So a place that comes
        /// then is left out, and the device hears of it right then, without a
        /// question. How far its mouse goes counts, and so does a click. Once the
        /// pointer shows again, a place counts too.</summary>
        [Fact]
        public void WhileAGameHidesThePointer_NoPlaceMovesIt()
        {
            using var rig = new Rig();
            rig.Input.Point(0, 0);
            Assert.Equal(("at 0,0", ""), (rig.Sent(), rig.Told()));
            rig.Desk.Arrow = (false, (960, 540));
            for (int i = 0; i < 3; i++) rig.Input.Point(65535, 0);
            rig.Button(1, true);
            rig.Input.Move(3, 4);
            rig.Button(1, false);
            Assert.Equal(("left+ by 3,4 left-", "hidden 32785,32798"), (rig.Sent(), rig.Told()));

            // Its picture got another connection meanwhile. The device still knows.
            using var next = rig.Another();
            next.Point(65535, 0);
            Assert.Equal(("", ""), (rig.Sent(), rig.Told()));
            rig.Desk.Arrow = (true, (960, 540));
            next.Point(65535, 0);
            Assert.Equal(("at 1919,0", "shown 32785,32798"), (rig.Sent(), rig.Told()));
        }

        /// <summary>While a mouse says how far it goes, Windows is asked for the
        /// pointer 20 times a second at most. The answer is compared with what
        /// the device heard last. So a change between two looks is told with the
        /// next one, however long the mouse rested.</summary>
        [Fact]
        public void APointerThatShowsAgain_IsToldWithTheNextMotion()
        {
            using var rig = new Rig();
            (int, string) After(double seconds)
            {
                rig.Clock.Turn(seconds);
                rig.Input.Move(1, 1);
                return (rig.Desk.Glances, rig.Told());
            }
            Assert.Equal((1, ""), After(0));
            rig.Desk.Arrow = (false, null);
            Assert.Equal((1, ""), After(0.049));
            Assert.Equal((2, "hidden"), After(0.001));
            Assert.Equal((3, ""), After(0.05));
            rig.Desk.Arrow = (true, null);
            Assert.Equal((3, ""), After(0.01));
            Assert.Equal((4, "shown"), After(60));
        }

        /// <summary>A program hides the pointer by a count, or by taking its
        /// shape away. After a touch, and on a PC without a mouse, Windows draws
        /// none by itself. If that counted as hidden, a click on the desktop
        /// would lock the mouse of the browser that watches.</summary>
        [Theory]
        [InlineData(1, 65539, true, true)]
        [InlineData(0, 65539, true, false)]
        [InlineData(1, 0, true, false)]
        [InlineData(2, 65539, true, true)]
        [InlineData(2, 0, true, true)]
        [InlineData(0, 65539, false, true)]
        [InlineData(0, 0, false, true)]
        public void OnlyAProgram_HidesThePointer(int flags, int shape, bool hasMouse, bool shown)
            => Assert.Equal(shown, RemotePlayDesktop.IsShown(flags, shape, hasMouse));

        /// <summary>The structure is laid out as winuser.h has it. Windows
        /// refuses one of another size.</summary>
        [Fact]
        public void ThePointersStructure_IsWindowsOwn()
        {
            static int At(string field) => (int)Marshal.OffsetOf<RemotePlayDesktop.CursorInfo>(field);
            Assert.Equal((24, 0, 4, 8, 16, 20), (Marshal.SizeOf<RemotePlayDesktop.CursorInfo>(), At("Size"), At("Flags"), At("Shape"), At("X"), At("Y")));
        }

        // ─────────────────────────────────────────────
        //  Keys
        // ─────────────────────────────────────────────

        /// <summary>A page names a key's place. It goes out as that, and Windows
        /// finds the key in the layout of the window in front.</summary>
        [Fact]
        public void APagesKey_GoesByItsPlace()
        {
            using var rig = new Rig();
            rig.Tap(0x1E);
            rig.Tap(0x48);
            rig.Tap(0x48, extended: true);
            rig.Tap(0x72);
            Assert.Equal("1E+ 1E- 48+ 48- E048+ E048- 72+ 72-", rig.Sent());
        }

        /// <summary>A few places are another key to Windows, or none, when a
        /// program names them: the right Shift would be the left one, NumLock and
        /// Pause are told apart by a flag, and a Korean or Japanese layout has
        /// its two language keys at places of their own. Those go by the key, with
        /// the scan code a keyboard sends, which some games read.</summary>
        [Theory]
        [InlineData(0x36, false, "A1/36")]
        [InlineData(0x45, true, "90/E045")]
        [InlineData(0x45, false, "13/45")]
        [InlineData(0x72, false, "15/72")]
        [InlineData(0x71, false, "19/71")]
        public void AFewPlaces_GoByTheirKey(int scan, bool extended, string key)
        {
            using var rig = new Rig();
            (rig.Desk.Places[0xE0F2], rig.Desk.Places[0xE0F1]) = (0x15, 0x19);
            rig.Tap(scan, extended);
            Assert.Equal($"{key}+ {key}-", rig.Sent());
        }

        /// <summary>With Ctrl the Pause key of a keyboard is Break, which ends a
        /// program in a console.</summary>
        [Fact]
        public void PauseWithCtrl_IsBreak()
        {
            using var rig = new Rig();
            rig.Key(0x1D, true);
            rig.Key(0x45, true);
            rig.Key(0x1D, false);
            rig.Key(0x45, false);
            Assert.Equal("1D+ E046+ 1D- E046-", rig.Sent());
        }

        /// <summary>A linked PC names the key. A keyboard hook there gives the
        /// right Shift a flag that Windows does not take back, and a program that
        /// types may name no place.</summary>
        [Fact]
        public void ALinkedPcsKey_GoesAsItCame()
        {
            using var rig = new Rig();
            rig.Tap(0x1E, code: 0x41);
            rig.Tap(0x36, extended: true, code: 0xA1);
            rig.Tap(0, code: 0x2E);
            Assert.Equal("41/1E+ 41/1E- A1/36+ A1/36- 2E/E053+ 2E/E053-", rig.Sent());
        }

        /// <summary>What goes up is what went down, also when the user changes
        /// the layout or swaps the mouse's buttons meanwhile.</summary>
        [Fact]
        public void WhatGoesUp_IsWhatWentDown()
        {
            using var rig = new Rig();
            rig.Desk.Places[0xE0F2] = 0x15;
            rig.Key(0x72, true);
            rig.Button(1, true);
            rig.Desk.Places.Clear();
            rig.Desk.Swapped = true;
            rig.Key(0x72, false);
            rig.Button(1, false);
            rig.Button(1, true);
            Assert.Equal("15/72+ left+ 15/72- left- right+", rig.Sent());
        }

        /// <summary>A key that is held repeats, a button does not, and what is
        /// not down does not go up.</summary>
        [Fact]
        public void AKeyRepeats_AndAButtonDoesNot()
        {
            using var rig = new Rig();
            for (int i = 0; i < 2; i++)
            {
                rig.Key(0x1E, false);
                rig.Button(1, false);
            }
            for (int i = 0; i < 3; i++)
            {
                rig.Key(0x1E, true);
                rig.Button(1, true);
            }
            for (int i = 0; i < 2; i++)
            {
                rig.Key(0x1E, false);
                rig.Button(1, false);
            }
            Assert.Equal("1E+ left+ 1E+ 1E+ 1E- left-", rig.Sent());
        }

        // ─────────────────────────────────────────────
        //  Text
        // ─────────────────────────────────────────────

        private static string Key(ushort vk) => $"{vk:X2}/{InputManager.MacroKeyEvent(vk, false).Scan:X2}";

        /// <summary>Text is typed whatever the layout has. A line break is
        /// Enter, a tab is Tab, and no other control character is
        /// typed.</summary>
        [Fact]
        public void Text_IsTypedCharacterByCharacter()
        {
            using var rig = new Rig();
            rig.Desk.Keys['a'] = 0x41;
            const string face = "\ud83d\ude00";
            rig.Type("a\u00e9\n\t\r" + (char)8 + (char)27 + (char)127 + face);
            Assert.Equal($"'a'+ 'a'- '\u00e9'+ '\u00e9'- 0D/1C+ 0D/1C- 09/0F+ 09/0F- 0D/1C+ 0D/1C- '{face[0]}'+ '{face[0]}'- '{face[1]}'+ '{face[1]}'-", rig.Sent());
        }

        /// <summary>A phone's keyboard has no Ctrl. The page has one, and the
        /// letter comes as text. A program takes Ctrl+C from two keys alone, so
        /// the letter goes as its key then, without a Shift that the phone's
        /// keyboard began a line with. What needs AltGr stays a character: the
        /// German @ is on Q, and Ctrl+Q closes programs. A letter no key has is
        /// the key of that name.</summary>
        [Fact]
        public void WithCtrl_ALetterIsItsKey()
        {
            using var rig = new Rig();
            (rig.Desk.Keys['z'], rig.Desk.Keys['C'], rig.Desk.Keys['@']) = (0x59, 0x143, 0x651);
            rig.Key(0x1D, true);
            rig.Type("zC@\u044fv\n");
            rig.Key(0x1D, false);
            rig.Type("z");
            Assert.Equal($"1D+ {Key(0x59)}+ {Key(0x59)}- {Key(0x43)}+ {Key(0x43)}- '@'+ '@'- '\u044f'+ '\u044f'- {Key(0x56)}+ {Key(0x56)}- 0D/1C+ 0D/1C- 1D- 'z'+ 'z'-",
                rig.Sent());
        }

        /// <summary>Which keys make a letter its key, and which open a menu when
        /// they go up alone. Those are masked with a tap of Ctrl when they go up
        /// because the device is gone.</summary>
        [Theory]
        [InlineData(0x1D, false, 0, true, false)]
        [InlineData(0x1D, true, 0, true, false)]
        [InlineData(0x1D, false, 0x11, true, false)]
        [InlineData(0x1D, false, 0xA2, true, false)]
        [InlineData(0x1D, true, 0xA3, true, false)]
        [InlineData(0x38, false, 0, true, true)]
        [InlineData(0x38, true, 0, true, true)]
        [InlineData(0x38, false, 0x12, true, true)]
        [InlineData(0x38, false, 0xA4, true, true)]
        [InlineData(0x38, true, 0xA5, true, true)]
        [InlineData(0x5B, true, 0, true, true)]
        [InlineData(0x5C, true, 0, true, true)]
        [InlineData(0x5B, true, 0x5B, true, true)]
        [InlineData(0x5C, true, 0x5C, true, true)]
        [InlineData(0x5B, false, 0, false, false)]
        [InlineData(0x2A, false, 0, false, false)]
        [InlineData(0x36, false, 0, false, false)]
        [InlineData(0x1E, false, 0, false, false)]
        public void CtrlAltAndTheWindowsKey(int scan, bool extended, int code, bool isCommand, bool opensAMenu)
        {
            using var rig = new Rig();
            rig.Desk.Keys['c'] = 0x43;
            rig.Key(scan, true, extended, code);
            string key = rig.Sent().TrimEnd('+');
            rig.Type("c");
            rig.Input.LetGo();
            Assert.Equal((isCommand ? $"{Key(0x43)}+ {Key(0x43)}- " : "'c'+ 'c'- ") + (opensAMenu ? "11/1D+ 11/1D- " : "") + key + "-", rig.Sent());

            // Its own up is what the user wants.
            rig.Tap(scan, extended, code);
            Assert.Equal($"{key}+ {key}-", rig.Sent());
        }

        /// <summary>The page is left, or a linked PC stops, while Alt or the
        /// Windows key is all that is held. No menu opens on this PC, whichever
        /// way its end comes.</summary>
        [Theory]
        [InlineData("page")]
        [InlineData("capture")]
        [InlineData("silence")]
        [InlineData("stream")]
        public void AltOrTheWindowsKeyAlone_OpensNoMenuAtTheEnd(string end)
        {
            foreach (var (code, scan, extended, key) in new[] { ("AltLeft", 0x38, false, "38"), ("MetaLeft", 0x5B, true, "E05B") })
            {
                using var rig = new Rig();
                if (end == "page")
                {
                    void Says(string json) => PlayPageInput.Give(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json), rig.Input);
                    Says($$"""{"type":"key","code":"{{code}}","on":true}""");
                    Says("""{"type":"letGo"}""");
                }
                else
                {
                    var receiver = new PlayInputReceiver { Output = rig.Input };
                    var sender = new PlayInputSender(m => receiver.OnMessage(m, 0, new byte[PlayInputWire.AnswerSize]));
                    sender.Event(new PlayInputEvent(PlayInputKind.KeyDown, extended, 0, (ushort)scan), 0, 0, 0);
                    if (end == "capture") sender.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0), 0, 0, 0);
                    else if (end == "stream") receiver.Close();
                    else for (int i = 1; i <= 10; i++) receiver.Tick(i * PlayInputReceiver.Beat.Ticks);
                }
                Assert.Equal($"{key}+ 11/1D+ 11/1D- {key}-", rig.Sent());
            }
        }

        /// <summary>The device is gone or stopped while a prompt for rights has
        /// the display, and Windows takes no key then. What the device held goes up
        /// once the prompt is gone. Alt opens no menu then either.</summary>
        [Fact]
        public void WhatWindowsRefuses_GoesUpLater()
        {
            using var rig = new Rig();
            rig.Key(0x11, true);
            rig.Button(1, true);
            Assert.Equal("11+ left+", rig.Sent());
            rig.Takes = 0;
            rig.Input.LetGo();
            Assert.Equal("", rig.Sent());
            rig.Takes = int.MaxValue;
            Assert.Equal("left- 11-", rig.Sent());

            rig.Key(0x38, true);
            Assert.Equal("38+", rig.Sent());
            rig.Takes = 0;
            rig.Input.On = false;
            Assert.Equal("", rig.Sent());
            rig.Takes = int.MaxValue;
            Assert.Equal("11/1D+ 11/1D- 38-", rig.Sent());

            // Its up waits already as the user stops the device. It is said once.
            rig.Input.On = true;
            rig.Key(0x11, true);
            Assert.Equal("11+", rig.Sent());
            rig.Takes = 0;
            rig.Key(0x11, false);
            Assert.Equal("", rig.Sent());
            rig.Input.Revoke();
            rig.Takes = int.MaxValue;
            Assert.Equal("11-", rig.Sent());
        }

        // ─────────────────────────────────────────────
        //  What counts, and when everything goes up
        // ─────────────────────────────────────────────

        /// <summary>Nothing counts before the user let the device control the
        /// PC, before it has a picture, or while Windows shows no display. A
        /// finger that was down then has to come down again.</summary>
        [Fact]
        public void NothingCounts_WithoutTheRightOrAPicture()
        {
            using var rig = new Rig();
            rig.Down(65535);
            Assert.Equal("0 down 1919,0", rig.Screen.Next());
            rig.Input.On = false;
            Assert.Equal("0 cancel 1919,0", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Move, 1);
            rig.Down();
            All(rig.Input);
            Assert.Equal("", rig.Sent());
            rig.Input.On = true;
            rig.Touch(0, PlayTouchPhase.Move, 1);
            rig.Touch(0, PlayTouchPhase.Up);

            using var blind = new RemotePlayInput(rig.Screen.Touches, rig.Desk, rig.Clock) { On = true, PointerSeen = rig.Line.Tell };
            blind.Touch(new[] { new PlayTouch(0, PlayTouchPhase.Down, 0, 0) });
            All(blind);
            Assert.Equal(("", ""), (rig.Sent(), rig.Told()));

            rig.Desk.MainBounds = default;
            rig.Down();
            rig.Desk.MainBounds = new Int32Rect(0, 0, 1920, 1080);
            rig.Touch(0, PlayTouchPhase.Move, 1);

            rig.Down(32768);
            Assert.Equal("0 down 960,0", rig.Screen.Next());

            static void All(RemotePlayInput input)
            {
                input.Move(1, 1);
                input.Point(1, 1);
                foreach (var kind in Enum.GetValues<PlayInputKind>()) input.Apply(new PlayInputEvent(kind, false, 1, 1));
                input.AskPointer();
                input.Hold();
            }
        }

        /// <summary>The device picked another display, or it ends: what it holds
        /// goes up. After the end nothing counts, whoever turns it on
        /// again.</summary>
        [Fact]
        public void AnotherDisplayAndTheEnd_LetGo()
        {
            using var rig = new Rig();
            rig.Down();
            rig.Down(65535, 0, finger: 1);
            rig.Key(0x1E, true);
            Assert.Equal("0 down 0,0", rig.Screen.Next());
            Assert.Equal("0 move 0,0 | 1 down 1919,0", rig.Screen.Next());
            rig.Input.Show(Main);
            Assert.Equal("1E+", rig.Sent());
            rig.Input.Show(Left);
            Assert.Equal("0 cancel 0,0 | 1 cancel 1919,0", rig.Screen.Next());
            Assert.Equal("1E-", rig.Sent());
            rig.Down();
            Assert.Equal("0 down -2560,-300", rig.Screen.Next());
            rig.Input.LetGo();
            Assert.Equal("0 cancel -2560,-300", rig.Screen.Next());
            rig.Down();
            rig.Key(0x1E, true);
            Assert.Equal("0 down -2560,-300", rig.Screen.Next());
            Assert.Equal("1E+", rig.Sent());
            rig.Input.Dispose();
            Assert.Equal("0 cancel -2560,-300", rig.Screen.Next());
            Assert.Equal("1E-", rig.Sent());
            rig.Input.On = true;
            Assert.False(rig.Input.On);
            rig.Down();
            rig.Key(0x1E, true);
            Assert.Equal((0, ""), (rig.Clock.Timers, rig.Sent()));

            using var other = new Rig();
            other.Input.Dispose();
            Assert.Equal(0, other.Clock.Timers);
        }

        /// <summary>What was pressed last goes up first, so Ctrl does not go up
        /// before the key that was pressed with it.</summary>
        [Fact]
        public void LettingGo_GoesBackwards()
        {
            using var rig = new Rig();
            rig.Key(0x1D, true);
            rig.Key(0x2A, true);
            rig.Button(1, true);
            rig.Key(0x01, true);
            rig.Input.LetGo();
            Assert.Equal("1D+ 2A+ left+ 01+ 01- left- 2A- 1D-", rig.Sent());
        }

        /// <summary>The phone's network is gone while a finger is down. A second
        /// later it goes up. While the page says four times a second that it
        /// holds on, it stays down for as long as it takes. Nothing runs while
        /// nothing is down.</summary>
        [Fact]
        public void ASecondWithoutAWord_LetsGo()
        {
            using var rig = new Rig();
            Assert.Equal(0, rig.Clock.Timers);
            rig.Down();
            Assert.Equal("0 down 0,0", rig.Screen.Next());
            for (int i = 0; i < 40; i++)
            {
                rig.Clock.Turn(0.25);
                rig.Input.Hold();
            }
            rig.Clock.Turn(0.9);
            rig.Touch(0, PlayTouchPhase.Move, 65535);
            Assert.Equal("0 move 1919,0", rig.Screen.Next());
            rig.Clock.Turn(0.999);
            Assert.Equal(1, rig.Clock.Timers);
            rig.Clock.Turn(0.001);
            Assert.Equal("0 cancel 1919,0", rig.Screen.Next());
            Assert.Equal(0, rig.Clock.Timers);

            // Its line came back. The finger that still lies on the phone begins nothing.
            rig.Input.Hold();
            rig.Touch(0, PlayTouchPhase.Move, 5);
            rig.Down(32768);
            Assert.Equal("0 down 960,0", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Up);
            Assert.Equal("0 up 960,0", rig.Screen.Next());
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>A key that a page holds goes up the same way. What comes
        /// over Remote Link brings no word while it is held, for as long as the
        /// user drives a car with it, and the link lets go by itself.</summary>
        [Fact]
        public void AKeyIsHeld_ForAPageThatSpeaks_AndForALinkedPc()
        {
            using var rig = new Rig();
            rig.Key(0x11, true);
            rig.Button(3, true);
            Assert.Equal(0, rig.Clock.Timers);
            rig.Clock.Turn(600);
            Assert.Equal("11+ right+", rig.Sent());

            rig.Input.Hold();
            rig.Clock.Turn(0.999);
            Assert.Equal((1, ""), (rig.Clock.Timers, rig.Sent()));
            rig.Clock.Turn(0.001);
            Assert.Equal((0, "right- 11-"), (rig.Clock.Timers, rig.Sent()));

            // The clock rests as soon as the last of them is up.
            rig.Key(0x11, true);
            rig.Input.Hold();
            rig.Key(0x11, false);
            Assert.Equal(0, rig.Clock.Timers);
        }

        /// <summary>The device hears once that its silence let go of what it
        /// held, so its page no longer shows Ctrl as held. Nothing says so when
        /// the page let go itself, when the user took the control back, which the
        /// page hears in another way, at another display or at the
        /// end.</summary>
        [Fact]
        public void TheDeviceHears_ThatItsSilenceLetGo()
        {
            using var rig = new Rig();
            void Holds()
            {
                rig.Input.On = true;
                rig.Key(0x1D, true);
                rig.Input.Hold();
            }
            Holds();
            rig.Clock.Turn(0.999);
            Assert.Equal(("1D+", ""), (rig.Sent(), rig.Told()));
            rig.Clock.Turn(0.001);
            Assert.Equal(("1D-", "released"), (rig.Sent(), rig.Told()));
            rig.Input.Hold();
            rig.Clock.Turn(10);
            Assert.Equal("", rig.Told());

            foreach (Action ends in new Action[] { rig.Input.LetGo, () => rig.Input.On = false, () => rig.Input.Show(Left), rig.Input.Dispose })
            {
                Holds();
                Assert.Equal("1D+", rig.Sent());
                ends();
                rig.Clock.Turn(10);
                Assert.Equal(("1D-", ""), (rig.Sent(), rig.Told()));
            }
        }

        /// <summary>A finger rests on the picture at a linked PC, as for a long
        /// press. The link brings its down, and then nothing until it moves. It
        /// is still down after three seconds.</summary>
        [Fact]
        public void AFingerThatRests_AtALinkedPc_StaysDown()
        {
            using var rig = new Rig();
            IPlayInputOutput link = rig.Input;
            link.Touch([new PlayTouch(0, PlayTouchPhase.Down, 32768, 0)]);
            Assert.Equal("0 down 960,0", rig.Screen.Next());
            rig.Clock.Turn(3);
            Assert.Equal(0, rig.Clock.Timers);
            link.Touch([new PlayTouch(0, PlayTouchPhase.Move, 0, 0)]);
            Assert.Equal("0 move 0,0", rig.Screen.Next());
            link.Touch([new PlayTouch(0, PlayTouchPhase.Up, 0, 0)]);
            Assert.Equal("0 up 0,0", rig.Screen.Next());
        }

        /// <summary>The user stops a device in the middle of a long text or of
        /// more clicks than Windows takes, or it falls silent: what Windows has
        /// not got yet is taken back, and what may be down goes up. The stop counts
        /// also for a device that is away already or whose picture has ended. What
        /// another device does goes on.</summary>
        [Theory]
        [InlineData("stop")]
        [InlineData("off")]
        [InlineData("end")]
        [InlineData("silence")]
        public void AStop_TakesBackWhatWaits(string how)
        {
            using var rig = new Rig();
            using var tablet = rig.Another();
            rig.Key(0x2A, true);
            Assert.Equal("2A+", rig.Sent());
            rig.Input.Hold();
            rig.Type("some text");
            Rig.Type(tablet, "b");
            rig.Input.Point(0, 0);
            for (int i = 0; i < 500; i++)
            {
                rig.Button(1, true);
                rig.Button(1, false);
                rig.Input.Move(1, 1);
                rig.Tap(0x1E);
            }
            Rig.Type(tablet, "c");
            if (how == "off") rig.Input.On = false;
            else if (how == "end") rig.Input.Dispose();
            if (how == "silence") rig.Clock.Turn(1);
            else rig.Input.Revoke();
            Assert.Equal("'b'+ 'b'- left- 1E- 'c'+ 'c'- 2A-", rig.Sent());
        }

        /// <summary>A page that is left says what counts before that: a phone's
        /// keyboard hands over the last word in the moment it closes.</summary>
        [Fact]
        public void APageThatIsLeft_TakesNothingBack()
        {
            using var rig = new Rig();
            rig.Key(0x2A, true);
            rig.Type("ok");
            rig.Input.LetGo();
            Assert.Equal("2A+ 'o'+ 'o'- 'k'+ 'k'- 2A-", rig.Sent());
        }

        /// <summary>A page that is not PadForge's own types faster than Windows
        /// takes it. What waits has an end, and what is down still goes
        /// up.</summary>
        [Fact]
        public void AFlood_FillsTheQueueOnlySoFar()
        {
            using var rig = new Rig();
            rig.Key(0x1E, true);
            rig.Type(new string('a', RemotePlayInput.MostQueued));
            Assert.InRange(InputManager.QueuedEvents, RemotePlayInput.MostQueued, RemotePlayInput.MostQueued + 1);
            int full = InputManager.QueuedEvents;
            rig.Key(0x30, true);
            rig.Button(1, true);
            rig.Input.Point(0, 0);
            Assert.Equal(full, InputManager.QueuedEvents);
            rig.Key(0x1E, false);
            Assert.Equal(full + 1, InputManager.QueuedEvents);
            rig.Input.Revoke();
            Assert.Equal("1E-", rig.Sent());
        }
    }
}
