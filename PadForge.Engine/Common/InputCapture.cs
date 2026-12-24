using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Engine.Common
{
    /// <summary>Why the keyboard and the mouse came back to this PC.</summary>
    public enum WatchCaptureEnd
    {
        /// <summary>The program asked, for example because its window closes or
        /// the other PC took the permission back.</summary>
        Asked,
        /// <summary>The user pressed Ctrl+Alt+Shift+Z.</summary>
        Shortcut,
        /// <summary>Another window came to the front.</summary>
        OtherWindow,
        /// <summary>Windows shows another desktop: the lock screen, a security
        /// prompt or what Ctrl+Alt+Del brings.</summary>
        OtherDesktop,
        /// <summary>The stream is over, or it stands still.</summary>
        StreamOver,
        /// <summary>Too much of what was typed did not arrive at the other
        /// PC.</summary>
        NotHeard,
        /// <summary>The hooks are gone. Windows takes away a hook that was too
        /// slow, and says nothing.</summary>
        HookGone,
        /// <summary>Another window that watches took them.</summary>
        OtherCapture,
    }

    /// <summary>What a hook does with a key or a button.</summary>
    public enum CaptureVerdict
    {
        /// <summary>It is no business of the capture's.</summary>
        NotMine,
        /// <summary>This PC does not get it.</summary>
        Swallow,
        /// <summary>This PC gets it too, and nothing else holds it.</summary>
        Pass,
    }

    /// <summary>Takes what a capture says to the other PC. The thread of a hook
    /// calls it, and Windows gives a hook little time, so every call returns at
    /// once.</summary>
    public interface IInputCaptureSink
    {
        /// <summary>What a key, a button or a wheel did, one after the other.
        /// False when there is no room, and the capture ends. One place stays
        /// free for the <see cref="PlayInputKind.ReleaseAll"/> that ends
        /// it.</summary>
        bool Say(in PlayInputEvent input);

        /// <summary>The mouse moved by that many counts. Comes on Raw Input's
        /// thread.</summary>
        void Moved(int x, int y);

        /// <summary>The capture is over, and all of it has been said.</summary>
        void Ended(WatchCaptureEnd why);
    }

    /// <summary>
    /// Gives this PC's keyboard and mouse to another PC that is watched in one
    /// of PadForge's windows, until the user has them back. Decides for each
    /// event of the hooks (<see cref="InputHookManager"/>) whether this PC gets
    /// it and what the other PC hears. No Windows call is made here, so a
    /// recorded sequence runs through it like a real one.
    ///
    /// <para>A key belongs to the PC that got its press. One that was held when
    /// the capture began comes up here, and the other PC hears nothing of it.
    /// One that the capture took stays away from this PC until it is up, also
    /// when the capture ends meanwhile, and the hooks stay for that
    /// (<see cref="NeedsHooks"/>). An up whose press the capture did not take
    /// always passes: a key that stays down does harm, and an up too many does
    /// none.</para>
    ///
    /// <para>Windows may call a key something else by the time it repeats or
    /// comes up (<see cref="HeldKeys"/>). So a key is known by its place, and the
    /// other PC hears its repeats and its up as what went down there.</para>
    ///
    /// <para>Everything happens under one lock, and nothing that can wait runs
    /// under it.</para>
    /// </summary>
    public sealed class InputCapture
    {
        /// <summary>Windows repeats a held key within two seconds at the
        /// latest (Filter Keys). A press after a longer time is a new one, and
        /// the up before it never came, for example because the keyboard was
        /// unplugged.</summary>
        internal const int LongestRepeatMs = 3_000;

        /// <summary>How long a Z waits for the rest of Ctrl+Alt+Shift+Z when
        /// Ctrl or Alt is held. Without it the other PC would undo something on
        /// the way out. Keys that are pressed together come within this time.
        /// A game draws two pictures meanwhile.</summary>
        internal const int LateMs = 40;

        /// <summary>How often the other PC hears of a wheel that turns. Some
        /// send a thousand fine steps a second, and 63 words that were not
        /// heard end a capture. Added up, they last for half a second.</summary>
        internal const int WheelMs = 8;

        /// <summary>Text that another program types without a key
        /// (VK_PACKET). The scan code is the UTF-16 unit.</summary>
        private const int Packet = 0xE7;

        /// <summary>The scan code of the left Ctrl that Windows makes up for
        /// AltGr (AutoHotkey, keyboard_mouse.h, SC_FAKE_LCTRL). The other PC's
        /// Windows makes its own, so this one is not said.</summary>
        internal const uint MadeUpCtrl = 0x21D;

        /// <summary>Its number in <see cref="_taken"/>, which no real key
        /// has.</summary>
        private const int MadeUpCtrlKey = -1;

        /// <summary>The number of a key whose press went to this PC, which is
        /// never in <see cref="_taken"/>.</summary>
        private const int Here = 0;

        /// <summary>This PC's Num Lock decides what the keys of its number pad
        /// are, for the other PC too. So it goes on working here.</summary>
        private static readonly int NumLock = new PlayInputEvent(PlayInputKind.KeyDown, true, 0x90, 0x45).Identity;

        [Flags]
        private enum Part
        {
            None = 0,
            LeftShift = 1, RightShift = 2, Shift = LeftShift | RightShift,
            LeftCtrl = 4, RightCtrl = 8, Ctrl = LeftCtrl | RightCtrl,
            LeftAlt = 16, RightAlt = 32, Alt = LeftAlt | RightAlt,
            Z = 64,
        }

        private readonly object _gate = new();
        private readonly Action<bool> _listen;
        private readonly ITimer _lateClock, _wheelClock;

        // Null while no capture runs.
        private volatile IInputCaptureSink _sink;
        private Func<bool> _inFront;

        // The keys whose press went to this PC, by their place. Those that have
        // none, and those that were held before the hooks were in, are known by
        // their index alone (RawInputListener.KeyIndex).
        private readonly bool[] _hereAt = new bool[Places], _hereAs = new bool[0x100];
        // The keys and buttons whose press the capture took: what went down, its
        // place, and the time of its last down. They outlive the capture.
        private readonly Dictionary<int, (PlayInputEvent Down, int Place, uint Time)> _taken = new(32);
        // Those of them that are down on the other PC.
        private readonly HashSet<int> _said = new(32);
        // What waits for the rest of the shortcut: a Z, and the keys of the
        // shortcut that came after it.
        private readonly PlayInputEvent[] _late = new PlayInputEvent[6];
        private int _lateCount;
        // How far the wheels have turned since the other PC heard of it, and
        // whether that waits for the clock.
        private int _turned, _turnedSideways;
        private bool _turnsWait;
        // What of the shortcut is held, whoever got it.
        private Part _parts;

        /// <param name="listen">Told when the mouse's motion is needed, and
        /// when it is not any more.</param>
        internal InputCapture(Action<bool> listen, TimeProvider time = null)
        {
            _listen = listen;
            _lateClock = Clock(SayLate);
            _wheelClock = Clock(Turn);

            ITimer Clock(Action says) => (time ?? TimeProvider.System).CreateTimer(_ => { lock (_gate) says(); }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>Whether the keyboard and the mouse work on another PC
        /// now.</summary>
        public bool Runs => _sink != null;

        /// <summary>Whether they do so for this one. When not any more, all of
        /// its end has been said, so that the next one cannot get between.</summary>
        public bool RunsFor(IInputCaptureSink sink) { lock (_gate) return ReferenceEquals(_sink, sink); }

        /// <summary>Whether the hooks have to stay: a capture runs, or a key it
        /// took is not up yet.</summary>
        public bool NeedsHooks { get { lock (_gate) return _sink != null || _taken.Count > 0; } }

        /// <summary>The hooks are not needed any more. Comes under the lock, so
        /// it only passes the word on.</summary>
        public event Action HooksFree;

        /// <summary>From now on the keyboard and the mouse work on the other
        /// PC. The hooks are in already. There is one capture at a time, so one
        /// that runs ends.</summary>
        /// <param name="inFront">Whether the window that watches is in front.
        /// Asked at each event, also while the window itself hangs.</param>
        public void Start(IInputCaptureSink sink, Func<bool> inFront)
        {
            lock (_gate)
            {
                Finish(WatchCaptureEnd.OtherCapture);
                // Nothing of an earlier one is down over there or waits.
                _said.Clear();
                _lateCount = _turned = _turnedSideways = 0;
                _turnsWait = false;
                _inFront = inFront;
                // Before a first move can count.
                _listen(true);
                _sink = sink;
            }
        }

        /// <summary>Gives everything back, if it is this one's.</summary>
        public void End(IInputCaptureSink sink, WatchCaptureEnd why)
        {
            lock (_gate) if (RunsFor(sink)) Finish(why);
        }

        /// <summary>Another window may be in front now.</summary>
        public void Look()
        {
            if (_sink == null) return;
            lock (_gate) if (_sink != null && !_inFront()) Finish(WatchCaptureEnd.OtherWindow);
        }

        /// <summary>The hooks did not see everything, because Windows was on
        /// another desktop or they are gone. So nobody knows what is held, and
        /// nothing more is kept from this PC.</summary>
        internal void Lose(WatchCaptureEnd why)
        {
            lock (_gate)
            {
                Finish(why);
                _parts = Part.None;
                if (_taken.Count == 0) return;
                _taken.Clear();
                Freed();
            }
        }

        /// <summary>The hooks see everything from now on. Tells which keys are
        /// held already, by their index. They are this PC's, and those of the
        /// shortcut count for it.</summary>
        internal void NoteHeld(Func<int, bool> isHeld)
        {
            lock (_gate)
            {
                Array.Clear(_hereAt);
                _parts = Part.None;
                for (int key = 0; key < _hereAs.Length; key++)
                    if (_hereAs[key] = isHeld(key)) _parts |= PartOf(key);
            }
        }

        /// <summary>One of those keys is not held by the user after all, or not
        /// any more.</summary>
        internal void NotHeld(int key)
        {
            lock (_gate)
            {
                _hereAs[key] = false;
                _parts &= ~PartOf(key);
            }
        }

        /// <summary>A key went down or up where the hooks did not hear it
        /// (<see cref="InputHookManager.WentPast"/>). This PC has got it.</summary>
        internal void WentPast(int vk, uint scan, bool e0, bool isDown, bool isInjected)
        {
            if (vk is <= 0 or >= 0xFF or Packet || HasNoUp(vk, scan)) return;
            int index = RawInputListener.KeyIndex(vk, (int)scan, e0), place = PlaceOf(vk, scan, e0, isInjected);
            var part = PartOf(index);
            lock (_gate)
            {
                _parts = isDown ? _parts | part : _parts & ~part;
                Up(IdOf(new PlayInputEvent(PlayInputKind.KeyUp, e0, (ushort)vk, (ushort)scan), place, index));
                (_hereAt[place], _hereAs[index]) = (isDown && place != 0, isDown && place == 0);
            }
        }

        // ─────────────────────────────────────────────
        //  What the hooks see
        // ─────────────────────────────────────────────

        /// <summary>Asked for each key that the user pressed, before anything
        /// else can hold it. True when it was the last one of Ctrl+Alt+Shift+Z,
        /// in whatever order they came. The capture is over then, and this last
        /// key goes to neither PC.</summary>
        /// <param name="time">The event's own time in milliseconds.</param>
        /// <param name="isInjected">Whether a program sent it.</param>
        public bool Shortcut(int vk, uint scan, bool e0, bool isDown, uint time, bool isInjected = false)
        {
            var part = PartOf(RawInputListener.KeyIndex(vk, (int)scan, e0));
            if (part == Part.None) return false;
            lock (_gate)
            {
                if (scan == MadeUpCtrl)
                {
                    // Held with its AltGr since before the hooks, it was noted
                    // as the left Ctrl, and it is none.
                    if (_hereAs[0xA2] && _hereAs[0xA5]) _parts &= ~Part.LeftCtrl;
                    return false;
                }
                bool isNew = isDown && (_parts & part) == 0;
                _parts = isDown ? _parts | part : _parts & ~part;
                if (!isNew || (_parts & Part.Z) == 0 || (_parts & Part.Shift) == 0 || (_parts & Part.Ctrl) == 0 || (_parts & Part.Alt) == 0) return false;
                Look();
                if (_sink == null) return false;
                var key = new PlayInputEvent(PlayInputKind.KeyDown, e0, (ushort)vk, (ushort)scan);
                _taken[key.Identity] = (key, PlaceOf(vk, scan, e0, isInjected), time);
                Finish(WatchCaptureEnd.Shortcut);
                return true;
            }
        }

        /// <summary>One event of the keyboard hook.</summary>
        /// <param name="time">The event's own time in milliseconds.</param>
        /// <param name="isInjected">Whether a program sent it.</param>
        public CaptureVerdict Key(int vk, uint scan, bool e0, bool isDown, uint time, bool isInjected = false)
        {
            // Windows calls a key that it does not know 0xFF.
            if (vk is <= 0 or >= 0xFF) return CaptureVerdict.NotMine;
            lock (_gate)
            {
                Look();
                if (vk == Packet)
                {
                    if (_sink == null) return CaptureVerdict.NotMine;
                    if (isDown) SayNow(new PlayInputEvent(PlayInputKind.Character, false, (ushort)scan, 0));
                    return CaptureVerdict.Swallow;
                }

                var key = new PlayInputEvent(isDown ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, e0, (ushort)vk, (ushort)scan);
                if (HasNoUp(vk, scan))
                {
                    if (_sink == null) return CaptureVerdict.NotMine;
                    if (isDown) Tap(key);
                    return CaptureVerdict.Swallow;
                }

                int index = RawInputListener.KeyIndex(vk, (int)scan, e0), place = PlaceOf(vk, scan, e0, isInjected);
                // The made-up Ctrl comes up before AltGr. It does not come at
                // all when the layout has changed to one that makes none.
                if (!isDown && index == 0xA5) Up(MadeUpCtrlKey);
                var verdict = isDown ? Down(key, place, index, time) : Up(IdOf(key, place, index));
                if (verdict == CaptureVerdict.NotMine) (_hereAt[place], _hereAs[index]) = (isDown && place != 0, isDown && place == 0);
                return verdict;
            }
        }

        /// <summary>A handheld's button took the key that came with the Windows
        /// key or Alt. Nothing then stands between the down and the up of that
        /// one, so it would open a menu on the PC that has it. When that is the
        /// other PC, a tap of Ctrl keeps the menu shut there. A Ctrl that is held
        /// does so by itself.</summary>
        /// <returns>False when the menu would open on this PC.</returns>
        internal bool Mask()
        {
            lock (_gate)
            {
                SayWaiting();
                bool isTheirs = false, withCtrl = false;
                foreach (var (id, taken) in _taken)
                {
                    isTheirs |= taken.Down.OpensAMenu;
                    withCtrl |= taken.Down.Code is 0x11 or 0xA2 or 0xA3 && _said.Contains(id);
                }
                if (isTheirs && !withCtrl) Tap(new PlayInputEvent(PlayInputKind.KeyDown, false, 0x11, 0x1D));
                return isTheirs;
            }
        }

        /// <summary>One event of a mouse button, in the hook's numbers: 0 left,
        /// 1 middle, 2 right, 3 and 4 at the side. The left and the right one are
        /// swapped here when the user swapped them.</summary>
        public CaptureVerdict Button(int button, bool isDown)
        {
            lock (_gate)
            {
                Look();
                var down = new PlayInputEvent(PlayInputKind.ButtonDown, false, (ushort)(button + 1), 0);
                // A button does not repeat, so an up is missing when this one is
                // still down.
                var verdict = Up(down.Identity);
                if (!isDown) return verdict;
                if (_sink == null) return CaptureVerdict.NotMine;
                _taken[down.Identity] = (down, 0, 0);
                SayNow(down);
                return CaptureVerdict.Swallow;
            }
        }

        /// <summary>A turn of a wheel, in units of 120 to a notch, up and right
        /// positive. True when this PC does not get it.</summary>
        public bool Wheel(int units, bool sideways)
        {
            if (_sink == null) return false;
            lock (_gate)
            {
                Look();
                if (_sink == null) return false;
                SayLate();
                ref int turned = ref (sideways ? ref _turnedSideways : ref _turned);
                // A script can turn it by more than one word holds.
                if (turned + units is < short.MinValue or > short.MaxValue) SayTurns();
                turned += units;
                if (!_turnsWait) Turn();
                return true;
            }
        }

        /// <summary>The pointer is about to move. True when it stays where it
        /// is. The other PC gets the mouse's own counts, which Raw Input has
        /// (<see cref="Moved"/>).</summary>
        public bool Move()
        {
            Look();
            return _sink != null;
        }

        /// <summary>Raw Input's thread: the mouse moved by that many
        /// counts.</summary>
        internal void Moved(int x, int y) => _sink?.Moved(x, y);

        // ─────────────────────────────────────────────
        //  Called under the lock
        // ─────────────────────────────────────────────

        /// <summary>Keys whose up never comes, or comes only sometimes and as
        /// another key, so nobody waits for it. On a Korean keyboard these are
        /// Hanja and Hangul (QEMU, hw/input/ps2.c 404). On a Japanese one they
        /// are Eisu, the key of Hiragana and Katakana, and Zenkaku while Alt is
        /// held (spice-gtk, src/spice-widget.c 1627, and noVNC,
        /// core/input/keyboard.js 186).</summary>
        private static bool HasNoUp(int vk, uint scan)
            => scan is 0xF1 or 0xF2 || vk is >= 0xF0 and <= 0xF2 or 0xF5 or 0xF8 || vk == 0x19 && scan == 0x29;

        /// <summary>One more than the last place.</summary>
        internal const int Places = 0x201;

        /// <summary>A key's place on the keyboard by the hook's codes, or 0 when
        /// it has none. A program may give one scan code to everything it types,
        /// so of its keys only those of the number pad have a place. A made-up
        /// Shift is the Shift that is held. The made-up Ctrl is a key of its
        /// own, so that it does not let go of a real one. Print Screen has a
        /// second scan code while Alt is held, and Pause while Ctrl is. A key
        /// whose up does not come has no place, and neither have the two that a
        /// Japanese Zenkaku changes between (0xF3 and 0xF4).</summary>
        internal static int PlaceOf(int vk, uint scan, bool e0, bool isInjected)
            => scan == MadeUpCtrl ? 0x200
                : scan == 0 || vk is 0xF3 or 0xF4 || HasNoUp(vk, scan) || isInjected && NumberPad.DigitOf(vk, (int)scan, e0) == 0 ? 0
                : ((int)(scan & 0xFF) | (e0 ? 0x100 : 0)) switch { 0x54 => 0x137, 0x146 => 0x45, int place => place };

        /// <summary><see cref="Here"/>, or the number of the taken key that this
        /// one is, or its own. What is at its place comes first. What it is
        /// called counts when the place says nothing.</summary>
        private int IdOf(in PlayInputEvent key, int place, int index)
        {
            if (_hereAt[place]) return Here;
            if (place != 0)
                foreach (var (id, taken) in _taken)
                    if (taken.Place == place) return id;
            if (_hereAs[index]) return Here;
            if (key.Scan == MadeUpCtrl) return MadeUpCtrlKey;
            return key.Kind == PlayInputKind.KeyDown ? key.Identity : key.IdentityIn(_taken.Keys);
        }

        private CaptureVerdict Down(in PlayInputEvent key, int place, int index, uint time)
        {
            int id;
            while (_taken.TryGetValue(id = IdOf(key, place, index), out var taken))
            {
                if (unchecked((int)(time - taken.Time)) <= LongestRepeatMs)
                {
                    _taken[id] = taken with { Time = time };
                    if (_said.Contains(id)) SayNow(taken.Down);
                    return Verdict(id);
                }
                Up(id);
            }

            if (_sink == null || id == Here) return CaptureVerdict.NotMine;
            _taken[id] = (key, place, time);
            if (id == MadeUpCtrlKey) return CaptureVerdict.Swallow;

            var part = PartOf(index);
            bool waits = _lateCount > 0 ? part is not (Part.None or Part.Z) : part == Part.Z && (_parts & (Part.Ctrl | Part.Alt)) != 0;
            if (!waits || _lateCount == _late.Length) SayNow(key);
            else
            {
                SayTurns();
                _late[_lateCount++] = key;
                if (_lateCount == 1) _lateClock.Change(TimeSpan.FromMilliseconds(LateMs), Timeout.InfiniteTimeSpan);
            }
            return Verdict(id);
        }

        /// <summary>A key or a button is up, or it has to be, because it goes
        /// down again.</summary>
        private CaptureVerdict Up(int id)
        {
            if (!_taken.TryGetValue(id, out var taken)) return CaptureVerdict.NotMine;
            SayWaiting();
            if (_said.Remove(id)) Say(taken.Down with { Kind = taken.Down.Kind == PlayInputKind.KeyDown ? PlayInputKind.KeyUp : PlayInputKind.ButtonUp });
            _taken.Remove(id);
            Freed();
            return Verdict(id);
        }

        private static CaptureVerdict Verdict(int id) => id == NumLock ? CaptureVerdict.Pass : CaptureVerdict.Swallow;

        private void SayNow(in PlayInputEvent input)
        {
            SayWaiting();
            Say(input);
        }

        /// <summary>A key goes down and up at once.</summary>
        private void Tap(in PlayInputEvent down)
        {
            SayNow(down);
            if (_said.Remove(down.Identity)) Say(down with { Kind = PlayInputKind.KeyUp });
        }

        /// <summary>Only one of the two waits: a wheel does not wait behind a Z,
        /// nor a Z behind a wheel.</summary>
        private void SayWaiting()
        {
            SayTurns();
            SayLate();
        }

        private void SayLate()
        {
            int count = _lateCount;
            _lateCount = 0;
            for (int i = 0; i < count; i++) Say(_late[i]);
        }

        /// <summary>For the first step of a wheel, which goes at once, and for
        /// the clock, which says those that came after it. When none came, the
        /// next one is a first one again.</summary>
        private void Turn()
        {
            _turnsWait = SayTurns();
            if (_turnsWait) _wheelClock.Change(TimeSpan.FromMilliseconds(WheelMs), Timeout.InfiniteTimeSpan);
        }

        private bool SayTurns()
        {
            var (turned, sideways) = (_turned, _turnedSideways);
            _turned = _turnedSideways = 0;
            if (turned != 0) Say(new PlayInputEvent(PlayInputKind.Wheel, false, (ushort)turned, 0));
            if (sideways != 0) Say(new PlayInputEvent(PlayInputKind.WheelSideways, false, (ushort)sideways, 0));
            return turned != 0 || sideways != 0;
        }

        private void Say(in PlayInputEvent input)
        {
            if (_sink == null) return;
            if (!_sink.Say(input)) Finish(WatchCaptureEnd.NotHeard);
            else if (input.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown) _said.Add(input.Identity);
        }

        private void Finish(WatchCaptureEnd why)
        {
            var sink = _sink;
            if (sink == null) return;
            // No motion comes from here on. One that came after the release
            // would count for the next capture.
            _sink = null;
            // Holds the window, which may close now.
            _inFront = null;
            sink.Say(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
            sink.Ended(why);
            _listen(false);
            Freed();
        }

        private void Freed()
        {
            if (_sink == null && _taken.Count == 0) HooksFree?.Invoke();
        }

        private static Part PartOf(int key) => key switch
        {
            0x10 or 0xA0 => Part.LeftShift,
            0xA1 => Part.RightShift,
            0xA2 => Part.LeftCtrl,
            0xA3 => Part.RightCtrl,
            0xA4 => Part.LeftAlt,
            0xA5 => Part.RightAlt,
            0x5A => Part.Z,
            _ => Part.None,
        };
    }
}
