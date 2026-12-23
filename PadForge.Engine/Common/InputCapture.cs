using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Engine.Common
{
    /// <summary>Why the keyboard and the mouse came back to this PC.</summary>
    public enum WatchCaptureEnd
    {
        /// <summary>The program asked, for example because its window
        /// closes.</summary>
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
        /// <summary>The other PC took the permission back.</summary>
        NotAllowed,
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
    /// the capture began comes up here, as it went down, and the other PC hears
    /// nothing of it. One that the capture took stays away from this PC until
    /// it is up, also when the capture ends meanwhile, and the hooks stay for
    /// that (<see cref="NeedsHooks"/>). An up whose press the capture did not
    /// take always passes: a key that stays down does harm, and an up too many
    /// does none.</para>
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

        /// <summary>Text that another program types without a key
        /// (VK_PACKET). The scan code is the UTF-16 unit.</summary>
        private const int Packet = 0xE7;

        /// <summary>The scan code of the left Ctrl that Windows makes up for
        /// AltGr (AutoHotkey, keyboard_mouse.h, SC_FAKE_LCTRL). The other PC's
        /// Windows makes its own, so this one is not said.</summary>
        private const uint MadeUpCtrl = 0x21D;

        /// <summary>Its number in <see cref="_taken"/>, which no real key
        /// has.</summary>
        private const int MadeUpCtrlKey = -1;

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
        private readonly Func<int, bool> _heldHere;
        private readonly Action<bool> _listen;
        private readonly ITimer _clock;

        // Null while no capture runs.
        private volatile IInputCaptureSink _sink;
        private Func<bool> _inFront;

        // The keys and buttons whose press the capture took, each with the time
        // of its last down. They outlive the capture.
        private readonly Dictionary<int, uint> _taken = new(32);
        // Those of them that are down on the other PC.
        private readonly HashSet<int> _said = new(32);
        // What waits for the rest of the shortcut: a Z, and the keys of the
        // shortcut that came after it.
        private readonly PlayInputEvent[] _late = new PlayInputEvent[6];
        private int _lateCount;
        // What of the shortcut is held, whoever got it.
        private Part _parts;

        /// <param name="heldHere">Whether this PC got the press of the key with
        /// that index (<see cref="RawInputListener.KeyIndex"/>) and not its up
        /// yet.</param>
        /// <param name="listen">Told when the mouse's motion is needed, and
        /// when it is not any more.</param>
        internal InputCapture(Func<int, bool> heldHere, Action<bool> listen, TimeProvider time = null)
        {
            _heldHere = heldHere;
            _listen = listen;
            _clock = (time ?? TimeProvider.System).CreateTimer(_ => { lock (_gate) SayLate(); }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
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
                _inFront = inFront;
                _sink = sink;
                _listen(true);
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

        /// <summary>The hooks see everything from now on. Tells what of the
        /// shortcut is held already.</summary>
        internal void NoteHeld(Func<int, bool> isHeld)
        {
            lock (_gate)
            {
                _parts = Part.None;
                for (int key = 0xA0; key <= 0xA5; key++) if (isHeld(key)) _parts |= PartOf(key);
                if (isHeld(0x5A)) _parts |= Part.Z;
            }
        }

        // ─────────────────────────────────────────────
        //  What the hooks see
        // ─────────────────────────────────────────────

        /// <summary>Asked for each key that the user pressed, before anything
        /// else can hold it. True when it was the last one of Ctrl+Alt+Shift+Z,
        /// in whatever order they came. The capture is over then, and this last
        /// key goes to neither PC.</summary>
        public bool Shortcut(int vk, uint scan, bool e0, bool isDown, uint time)
        {
            var part = scan == MadeUpCtrl ? Part.None : PartOf(RawInputListener.KeyIndex(vk, (int)scan, e0));
            if (part == Part.None) return false;
            lock (_gate)
            {
                bool isNew = isDown && (_parts & part) == 0;
                _parts = isDown ? _parts | part : _parts & ~part;
                if (!isNew || (_parts & Part.Z) == 0 || (_parts & Part.Shift) == 0 || (_parts & Part.Ctrl) == 0 || (_parts & Part.Alt) == 0) return false;
                Look();
                if (_sink == null) return false;
                _taken[new PlayInputEvent(PlayInputKind.KeyDown, e0, (ushort)vk, (ushort)scan).Identity] = time;
                Finish(WatchCaptureEnd.Shortcut);
                return true;
            }
        }

        /// <summary>One event of the keyboard hook.</summary>
        /// <param name="time">The event's own time in milliseconds.</param>
        public CaptureVerdict Key(int vk, uint scan, bool e0, bool isDown, uint time)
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
                int index = RawInputListener.KeyIndex(vk, (int)scan, e0);
                bool isHeldHere = _heldHere(index);
                int id = scan == MadeUpCtrl ? MadeUpCtrlKey : isDown || isHeldHere ? key.Identity : key.IdentityIn(_taken.Keys);
                if (!isDown) return Up(key, id);

                if (_taken.TryGetValue(id, out uint before))
                {
                    if (unchecked((int)(time - before)) <= LongestRepeatMs)
                    {
                        _taken[id] = time;
                        if (_said.Contains(id)) SayNow(key);
                        return Verdict(id);
                    }
                    _taken.Remove(id);
                    Freed();
                }

                if (_sink == null || isHeldHere) return CaptureVerdict.NotMine;
                _taken[id] = time;
                if (id == MadeUpCtrlKey) return CaptureVerdict.Swallow;

                var part = PartOf(index);
                bool waits = _lateCount > 0 ? part is not (Part.None or Part.Z) : part == Part.Z && (_parts & (Part.Ctrl | Part.Alt)) != 0;
                if (!waits || _lateCount == _late.Length) SayNow(key);
                else
                {
                    _late[_lateCount++] = key;
                    if (_lateCount == 1) _clock.Change(TimeSpan.FromMilliseconds(LateMs), Timeout.InfiniteTimeSpan);
                }
                return Verdict(id);
            }
        }

        /// <summary>One event of a mouse button, in the hook's numbers: 0 left,
        /// 1 middle, 2 right, 3 and 4 at the side.</summary>
        public CaptureVerdict Button(int button, bool isDown)
        {
            lock (_gate)
            {
                Look();
                var input = new PlayInputEvent(isDown ? PlayInputKind.ButtonDown : PlayInputKind.ButtonUp, false, (ushort)(button + 1), 0);
                int id = input.Identity;
                if (!isDown) return Up(input, id);
                // A button does not repeat, so an up is missing when this one is
                // still down.
                if (_taken.Remove(id)) Freed();
                if (_sink == null) return CaptureVerdict.NotMine;
                _taken[id] = 0;
                SayNow(input);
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
                SayNow(new PlayInputEvent(sideways ? PlayInputKind.WheelSideways : PlayInputKind.Wheel, false, (ushort)units, 0));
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

        private CaptureVerdict Up(in PlayInputEvent input, int id)
        {
            SayLate();
            if (_said.Remove(id)) SayNow(input);
            if (!_taken.Remove(id)) return CaptureVerdict.NotMine;
            Freed();
            return Verdict(id);
        }

        private static CaptureVerdict Verdict(int id) => id == NumLock ? CaptureVerdict.Pass : CaptureVerdict.Swallow;

        private void SayNow(in PlayInputEvent input)
        {
            SayLate();
            Say(input);
        }

        private void SayLate()
        {
            int count = _lateCount;
            _lateCount = 0;
            for (int i = 0; i < count; i++) Say(_late[i]);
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
            _lateCount = 0;
            _said.Clear();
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
