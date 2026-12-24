using System.Windows;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Services.RemotePlay
{
    /// <summary>
    /// What one device does on this PC, on the display whose picture it has. It
    /// counts while <see cref="On"/>: the user lets the device control the PC,
    /// and somebody looks at its page.
    ///
    /// <para>Its fingers go to <see cref="TouchOutput"/>. Its mouse, its keys
    /// and its text go into the queue that all of PadForge's keys and clicks
    /// wait in, so their order is kept.</para>
    ///
    /// <para>A page that holds something down says so four times a second
    /// (<see cref="Hold"/>). After a second without a word everything goes up,
    /// since its network or the page may be gone. What comes over Remote Link
    /// says no such thing: PlayInputReceiver lets go by itself then.</para>
    /// </summary>
    internal sealed class RemotePlayInput : IPlayPageInput, IDisposable
    {
        internal static readonly TimeSpan Silence = TimeSpan.FromSeconds(1);

        /// <summary>A mouse moves up to 1,000 times a second, and a display
        /// changes its size when a game starts. So Windows is asked where the
        /// display is while the mouse moves, and no more often than this. While
        /// the mouse only says how far it went, the same goes for the pointer. A
        /// place has to know of it each time, and that takes Windows a
        /// microsecond.</summary>
        internal static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(50);

        /// <summary>While so many events wait for Windows, a device adds none but
        /// ups. A text of 131,072 characters is as much.</summary>
        internal const int MostQueued = 1 << 18;

        private static int s_devices;

        private readonly object _gate = new();
        private readonly TouchOutput _touch;
        private readonly RemotePlayDesktop _desktop;
        private readonly TimeProvider _time;
        private readonly OutputCause _cause;
        private string _display;
        private Int32Rect _bounds, _whole;
        private long? _looked;
        private ITimer _clock;
        private bool _ticks;
        private long _heard;
        /// <summary>The fingers that are down, a bit for each.</summary>
        private int _fingers;
        /// <summary>The keys and buttons that are down, in the order they went
        /// down, each with what presses it and lets it go. The user may change
        /// the keyboard's layout or swap the mouse's buttons
        /// meanwhile.</summary>
        private readonly List<(PlayInputEvent Down, Action<bool> Press)> _held = new();
        private bool _on, _over;

        /// <summary>Tells the device whether this PC shows its pointer, and
        /// where. True when it has asked. Called at mouse messages with a lock
        /// held, so it does not wait.</summary>
        internal Action<RemotePlayPointer, bool> PointerSeen;

        /// <summary>Tells the device that no word of it came for a second, and
        /// that what it held went up here. Until it hears that, its page shows a
        /// key as held that is not. Called with a lock held, so it does not
        /// wait.</summary>
        internal Action Released;

        /// <summary>A mark for the output of one more device, by which
        /// <see cref="Revoke"/> finds what still waits of it.</summary>
        internal static OutputCause NewCause() => OutputCause.Watching(Interlocked.Increment(ref s_devices));

        /// <param name="touch">What touches the screen.</param>
        /// <param name="desktop">Test seam: what Windows says of the
        /// desktop.</param>
        /// <param name="cause">The mark of its session, which all connections of
        /// the session share, or null for one of its own.</param>
        internal RemotePlayInput(TouchOutput touch, RemotePlayDesktop desktop = null, TimeProvider time = null, OutputCause? cause = null)
        {
            _cause = cause ?? NewCause();
            _touch = touch;
            _desktop = desktop ?? new RemotePlayDesktop();
            _time = time ?? TimeProvider.System;
        }

        /// <summary>Whether what the device does counts. Off lets go of what it
        /// holds. The text it sent before goes on, since its page may only have
        /// been left: a phone's keyboard hands over the last word in the moment it
        /// closes. <see cref="Revoke"/> ends that too.</summary>
        internal bool On
        {
            get { lock (_gate) return _on; }
            set
            {
                lock (_gate)
                {
                    if (value == _on || _over) return;
                    _on = value;
                    if (!value) ReleaseAll();
                }
            }
        }

        /// <summary>The device sees this display now, by its Windows
        /// name.</summary>
        internal void Show(string display)
        {
            lock (_gate)
            {
                if (display == _display) return;
                _display = display;
                _looked = null;
                ReleaseAll();
            }
        }

        private bool Counts => _on && _display != null;

        // ─────────────────────────────────────────────
        //  Fingers
        // ─────────────────────────────────────────────

        public void Touch(ReadOnlySpan<PlayTouch> touches)
        {
            lock (_gate)
            {
                if (!Counts) return;
                Span<PlayTouch> placed = stackalloc PlayTouch[PlayTouch.MostFingers];
                int count = 0;
                foreach (var touch in touches)
                {
                    int finger = 1 << touch.Finger;
                    if (touch.Phase == PlayTouchPhase.Down)
                    {
                        // A game may have changed the display's size since the last one.
                        _bounds = _desktop.BoundsOf(_display);
                        if (!_bounds.HasArea) continue;
                        _fingers |= finger;
                    }
                    else if ((_fingers & finger) == 0) continue;
                    else if (touch.Phase != PlayTouchPhase.Move) _fingers &= ~finger;
                    placed[count++] = touch with { X = Place(touch.X, _bounds.X, _bounds.Width), Y = Place(touch.Y, _bounds.Y, _bounds.Height) };
                }
                if (count > 0) _touch.Send(this, placed[..count]);
                RestClock();
            }
        }

        private static int Place(int value, int start, int length) => start + (int)((long)value * length >> 16);

        // ─────────────────────────────────────────────
        //  The mouse
        // ─────────────────────────────────────────────

        public void Point(int x, int y)
        {
            lock (_gate)
            {
                if (!Counts) return;
                Look();
                // A game that hides the pointer keeps it in the middle, and turns its view by how far it got away from there.
                if (SeePointer(false) && HasRoom && _bounds.HasArea && _whole.HasArea)
                    InputManager.QueueMouseMoveTo(Place(x, _bounds.X, _bounds.Width), Place(y, _bounds.Y, _bounds.Height), _whole, _cause);
            }
        }

        public void Move(int dx, int dy)
        {
            lock (_gate)
            {
                if (!Counts) return;
                if (Look()) SeePointer(false);
                InputManager.AccumulateMouseMoveInput(dx, dy, _cause);
            }
        }

        /// <summary>The device asks whether this PC shows its pointer.</summary>
        internal void AskPointer()
        {
            lock (_gate)
            {
                if (!Counts) return;
                Look();
                SeePointer(true);
            }
        }

        /// <summary>Asks Windows where the display is, unless it did so a moment
        /// ago. True when it asked.</summary>
        private bool Look()
        {
            long now = _time.GetTimestamp();
            if (_looked is { } last && _time.GetElapsedTime(last, now) < BetweenLooks) return false;
            _looked = now;
            _bounds = _desktop.BoundsOf(_display);
            _whole = _desktop.Whole;
            return true;
        }

        /// <summary>Asks Windows for its pointer and passes it on. True while no
        /// program hides it.</summary>
        private bool SeePointer(bool asked)
        {
            var (shown, at) = _desktop.Pointer;
            (int, int)? place = at is { } p && p.X >= _bounds.X && p.X - _bounds.X < _bounds.Width && p.Y >= _bounds.Y && p.Y - _bounds.Y < _bounds.Height
                ? (InputManager.StepOf(p.X - _bounds.X, _bounds.Width), InputManager.StepOf(p.Y - _bounds.Y, _bounds.Height)) : null;
            PointerSeen?.Invoke(new RemotePlayPointer(shown, place), asked);
            return shown;
        }

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_XDOWN = 0x0080;

        /// <summary>What presses a button and lets it go, or null for a number
        /// that is none.</summary>
        private Action<bool> Button(int number)
        {
            // The device says what the button is for, and Windows wants to know which one it is.
            if (number is 1 or 3 && _desktop.ButtonsSwapped) number = 4 - number;
            var (down, data) = number switch
            {
                1 => (MOUSEEVENTF_LEFTDOWN, 0u),
                2 => (MOUSEEVENTF_MIDDLEDOWN, 0u),
                3 => (MOUSEEVENTF_RIGHTDOWN, 0u),
                4 => (MOUSEEVENTF_XDOWN, 1u),
                5 => (MOUSEEVENTF_XDOWN, 2u),
                _ => default,
            };
            // A button's up is the flag next to its down.
            return down == 0 ? null : on => InputManager.QueueMouseButtonOutput(on ? down : down << 1, data, _cause);
        }

        // ─────────────────────────────────────────────
        //  Keys, buttons and text
        // ─────────────────────────────────────────────

        public void Apply(in PlayInputEvent input)
        {
            lock (_gate)
            {
                if (!Counts) return;
                switch (input.Kind)
                {
                    case PlayInputKind.KeyDown or PlayInputKind.ButtonDown when HasRoom: Press(input); break;
                    case PlayInputKind.KeyUp: Lift(input with { Kind = PlayInputKind.KeyDown }); break;
                    case PlayInputKind.ButtonUp: Lift(input with { Kind = PlayInputKind.ButtonDown }); break;
                    case PlayInputKind.Wheel: InputManager.AccumulateMouseScrollInput((short)input.Code, _cause); break;
                    case PlayInputKind.WheelSideways: InputManager.AccumulateMouseScrollHInput((short)input.Code, _cause); break;
                    case PlayInputKind.Character when HasRoom: Type((char)input.Code); break;
                }
            }
        }

        private static bool HasRoom => InputManager.QueuedEvents < MostQueued;

        private void Press(PlayInputEvent input)
        {
            int at = _held.FindIndex(h => h.Down == input);
            if (at >= 0)
            {
                // A key repeats while it is held. A button does not.
                if (input.Kind == PlayInputKind.KeyDown) _held[at].Press(true);
                return;
            }
            if ((input.Kind == PlayInputKind.KeyDown ? Key(input) : Button(input.Code)) is not { } press) return;
            _held.Add((input, press));
            press(true);
        }

        private void Lift(PlayInputEvent down)
        {
            int at = _held.FindIndex(h => h.Down == down);
            if (at < 0) return;
            _held[at].Press(false);
            _held.RemoveAt(at);
            RestClock();
        }

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004, KEYEVENTF_SCANCODE = 0x0008;
        private const ushort VK_TAB = 0x09, VK_RETURN = 0x0D, VK_CONTROL = 0x11, VK_PAUSE = 0x13, VK_NUMLOCK = 0x90, VK_RSHIFT = 0xA1;

        /// <summary>
        /// What presses a key and lets it go. A page knows the key's place
        /// alone. Windows itself then finds what the layout of the window in
        /// front has there, with NumLock and AltGr, as it does for this PC's own
        /// keyboard.
        ///
        /// <para>A few places are another key to Windows when a program names
        /// them. Those go by their virtual keys.</para>
        /// </summary>
        private Action<bool> Key(PlayInputEvent key)
        {
            uint e0 = key.Extended ? KEYEVENTF_EXTENDEDKEY : 0;
            (ushort Vk, ushort Scan, uint Flags) e = key switch
            {
                // By its place it would be the left Shift.
                { Code: VK_RSHIFT } or { Code: 0, Scan: 0x36, Extended: false } => (VK_RSHIFT, 0x36, 0),
                { Code: not 0, Scan: 0 } => InputManager.MacroKeyEvent(key.Code, false),
                { Code: not 0 } => (key.Code, key.Scan, e0),
                { Scan: 0x45, Extended: true } => (VK_NUMLOCK, 0x45, e0),
                // With Ctrl a keyboard sends another place for Pause, and that is Break.
                { Scan: 0x45 } when _held.Exists(h => IsControl(h.Down)) => (0, 0x46, KEYEVENTF_SCANCODE | KEYEVENTF_EXTENDEDKEY),
                { Scan: 0x45 } => (VK_PAUSE, 0x45, 0),
                // The two language keys, which Korean and Japanese layouts have at places of their own.
                { Scan: 0x72, Extended: false } when _desktop.KeyAt(0xE0F2) is not 0 and var vk => (vk, 0x72, 0),
                { Scan: 0x71, Extended: false } when _desktop.KeyAt(0xE0F1) is not 0 and var vk => (vk, 0x71, 0),
                _ => (0, key.Scan, KEYEVENTF_SCANCODE | e0),
            };
            return on => InputManager.QueueKeyboardOutput(e.Vk, e.Scan, on ? e.Flags : e.Flags | KEYEVENTF_KEYUP, _cause);
        }

        private static bool IsControl(in PlayInputEvent key) => key.Code is VK_CONTROL or 0xA2 or 0xA3 || key.Code == 0 && key.Scan == 0x1D;

        private static bool IsAltOrWindows(in PlayInputEvent key) => InputManager.IsAltOrWindows(key.Code, key.Scan, key.Extended);

        /// <summary>Types a character. While the device holds Ctrl, Alt or the
        /// Windows key it goes as its key, because a program takes Ctrl+C from
        /// two keys only.</summary>
        private void Type(char character)
        {
            ushort vk = character switch { '\r' or '\n' => VK_RETURN, '\t' => VK_TAB, _ => 0 };
            if (vk == 0 && _held.Exists(h => IsControl(h.Down) || IsAltOrWindows(h.Down)))
            {
                // The high byte says what the character needs beside its key. Shift does not count: a phone's keyboard begins with a capital
                // letter. One that needs AltGr stays a character: German has @ on Q, and Ctrl+Q closes programs. A letter that no key has,
                // as no Russian one has C, is the key of that name.
                short key = _desktop.KeyOf(character);
                if ((key >> 8 & 6) == 0) vk = (ushort)(key & 0xFF);
                else if (char.IsAsciiLetterOrDigit(character)) vk = char.ToUpperInvariant(character);
            }
            if (vk != 0) Tap(vk);
            else if (!char.IsControl(character))
                InputManager.QueueKeyboardOutputs([(0, character, KEYEVENTF_UNICODE), (0, character, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP)], _cause);
        }

        private void Tap(ushort vk) => InputManager.QueueKeyboardOutputs([InputManager.MacroKeyEvent(vk, false), InputManager.MacroKeyEvent(vk, true)], _cause);

        // ─────────────────────────────────────────────
        //  Letting go
        // ─────────────────────────────────────────────

        public void Hold()
        {
            lock (_gate)
            {
                _heard = _time.GetTimestamp();
                if (_ticks || _fingers == 0 && _held.Count == 0) return;
                _ticks = true;
                _clock ??= _time.CreateTimer(_ => Listen(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _clock.Change(Silence, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>The page was left. What it said before that still
        /// counts.</summary>
        public void LetGo()
        {
            lock (_gate) ReleaseAll();
        }

        /// <summary>The user stopped the device, or its session is over. Nothing
        /// it does counts any more, and what waits of it is taken back. That holds
        /// also for one that is off or whose picture has ended, and for the text of
        /// its session's earlier connections.</summary>
        internal void Revoke()
        {
            lock (_gate)
            {
                _on = false;
                TakeBack();
            }
        }

        /// <summary>What the device said is taken back as far as Windows has not
        /// got it, and what it holds goes up. In that order: letting go of Alt taps
        /// Ctrl, and that has to stay.</summary>
        private void TakeBack()
        {
            InputManager.TakeBack(_cause);
            ReleaseAll();
        }

        private void ReleaseAll()
        {
            // Alt or the Windows key alone would open a menu as it goes up.
            if (_held.Exists(h => IsAltOrWindows(h.Down))) Tap(VK_CONTROL);
            for (int i = _held.Count - 1; i >= 0; i--) _held[i].Press(false);
            _held.Clear();
            if (_fingers != 0) _touch.LetGo(this);
            _fingers = 0;
            RestClock();
        }

        /// <summary>Stops the clock once nothing is down.</summary>
        private void RestClock()
        {
            if (!_ticks || _fingers != 0 || _held.Count > 0) return;
            _ticks = false;
            _clock.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private void Listen()
        {
            lock (_gate)
            {
                if (!_ticks) return;
                var left = Silence - _time.GetElapsedTime(_heard);
                if (left > TimeSpan.Zero)
                {
                    _clock.Change(left, Timeout.InfiniteTimeSpan);
                    return;
                }
                TakeBack();
                Released?.Invoke();
            }
        }

        /// <summary>Its picture ended. Nothing it says counts any more. What it
        /// said before still does, until <see cref="Revoke"/>.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                On = false;
                _over = true;
                _clock?.Dispose();
                _clock = null;
            }
        }
    }
}
