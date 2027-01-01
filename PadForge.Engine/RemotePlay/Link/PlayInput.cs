using System.Buffers.Binary;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>What a keyboard, a mouse or a finger did.</summary>
public enum PlayInputKind : byte
{
    KeyDown = 1, KeyUp = 2, ButtonDown = 3, ButtonUp = 4,
    /// <summary>Signed units, 120 to a notch.</summary>
    Wheel = 5, WheelSideways = 6,
    /// <summary>One UTF-16 unit, for text without a key.</summary>
    Character = 7,
    /// <summary>The capture has ended: everything goes up.</summary>
    ReleaseAll = 8,
    /// <summary>Between the two halves alone. A program says them with <see cref="PlayInputSender.Touch"/> and hears them in
    /// <see cref="IPlayInputOutput.Touch"/>.</summary>
    TouchDown = 9, TouchUp = 10, TouchCancel = 11,
    /// <summary>Between the two halves alone: the pointer changes from a place to motion, or back.</summary>
    Turns = 12,
}

/// <param name="Extended">The key's E0 flag.</param>
/// <param name="Code">A key's virtual key, or 0 when only its place on the keyboard is known, which is all that a browser says. A button's
/// number (1 left, 2 middle, 3 right, 4 and 5 at the side), wheel units, or a UTF-16 unit.</param>
/// <param name="Scan">A key's scan code, which is its place. 0 for a key that has a virtual key alone.</param>
public readonly record struct PlayInputEvent(PlayInputKind Kind, bool Extended, ushort Code, ushort Scan)
{
    /// <summary>One number for a key or a button, for the lists of what is held. A key of the number pad that has a virtual key is known by
    /// its place: with NumLock on it goes down as 8, and comes up as an arrow when Shift was pressed meanwhile. The other keys are known
    /// by their virtual key, because a program that types may give all of them one scan code. Ctrl makes Pause of NumLock and Break of
    /// ScrollLock. A key without a virtual key has its place alone, with the E0 flag as a part of it. It is never the same key as one
    /// with a virtual key, on the number pad either: two programs say them, and the up of the one is not the up of the other.</summary>
    internal int Identity => Kind is PlayInputKind.ButtonDown or PlayInputKind.ButtonUp ? 0x10000 | Code
        : !Extended && Code != 0 && (Scan & 0x7F) is >= 0x47 and <= 0x53 ? 0x20000 | Scan & 0x7F
        : (Extended ? 0x40000 : 0) | (Code == 0 ? 0x80000 | Scan & 0x7F : Code switch { 0x13 => 0x90, 0x03 => 0x91, _ => Code });

    /// <summary>The number an up's key has in such a list. Its E0 flag may be another one than the down's: Print Screen has none while
    /// Alt is down, and some programs that type set it for the down alone. An up that found nothing would leave its key down. Where the
    /// place is all there is, the other flag is another key.</summary>
    internal int IdentityIn(ICollection<int> held) => Code == 0 || held.Contains(Identity) ? Identity : (this with { Extended = !Extended }).Identity;

    /// <summary>Shift, Ctrl, Alt and the Windows key, which change what comes after them.</summary>
    internal bool IsModifier => Kind == PlayInputKind.KeyDown && (Code != 0
        ? Code is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C
        : (Scan & 0x7F) is 0x1D or 0x38 || (Scan & 0x7F) is 0x2A or 0x36 && !Extended || (Scan & 0x7F) is 0x5B or 0x5C && Extended);

    /// <summary>Alt and the Windows key, which open a menu when they come up and nothing was pressed meanwhile.</summary>
    internal bool OpensAMenu => IsModifier && (Code != 0 ? Code is 0x12 or 0xA4 or 0xA5 or 0x5B or 0x5C : (Scan & 0x7F) is 0x38 or 0x5B or 0x5C);
}

/// <summary>What the streaming PC does with the other PC's touch, mouse and keyboard. Called from several threads, one call at a time,
/// and a lock is held around it. So it puts what it gets into a queue and returns. What it throws is logged and costs that one call.
///
/// <para>A place is where in the picture something is: 0 to 65535 from its left edge to its right one, and from the top down.</para></summary>
public interface IPlayInputOutput
{
    /// <summary>Moves the pointer by that many counts of the mouse.</summary>
    void Move(int x, int y);
    /// <summary>Puts the pointer at a place. It comes in front of every button and wheel that was used there, also when the pointer was
    /// put there before, and in front of a key when the place is new.</summary>
    void Point(int x, int y);
    /// <summary>One event. An up has the codes its down had, whatever they are on the other PC by then. A key with the code 0 is the
    /// one that this PC's keyboard layout has at that place.</summary>
    void Apply(in PlayInputEvent input);
    /// <summary>What fingers did, all at one moment and each at most once. A finger's first word is <see cref="PlayTouchPhase.Down"/>,
    /// and one <see cref="PlayTouchPhase.Up"/> or <see cref="PlayTouchPhase.Cancel"/> ends it. The up can be at another place than the
    /// last move. Fingers that go down or up together come in calls of their own, one after the other.</summary>
    void Touch(ReadOnlySpan<PlayTouch> touches);
}

/// <summary>
/// The watching PC's touch, mouse and keyboard in the stream's own datagrams,
/// where no rumble write and no lock of the session is in front of them.
///
/// A message (all numbers little-endian):
///   [0]       1
///   [1]       how many places stand at its end
///   [2..5]    u32 its number, from 1
///   [6..9]    u32 the number of the first event in it, from 1
///   [10..17]  i32 x and y: all motion in the stream so far, in the mouse's own counts
///   [18..]    up to 64 events of 14 bytes: the kind, the flags, u16 code, u16 scan code, i32 x and y at that event
///   [..]      up to 11 places of 5 bytes: 0 to 9 for a finger that is down or 255 for the pointer, u16 x and y
///
/// The flags of an event: 1 for a key with the E0 flag, and 2 when its x and y are the pointer's place. Without the 2 they are the
/// motion so far. The x and y of a finger are its own place, and its number is the code.
///
/// The event <see cref="PlayInputKind.Turns"/> with the 2 has the place that the mouse leaves. Without the 2 a place comes after it, and
/// the motion up to its x and y moves nothing any more.
///
/// The answer:
///   [0]       2
///   [1]       its two low bits: 0, or 1 when nobody takes the events, or 2 when somebody does by now and some of these came before that.
///             Above them, how often the permission was taken away, modulo 64
///   [2..5]    u32 the number of the event the streaming PC waits for
///
/// Every message carries all events that were not heard yet. So the next one
/// that arrives makes up for all that were lost, and nothing waits for order.
/// The motion and the places at its end are as of now, behind all its events:
/// a move is no event, because a finger moves up to 240 times a second.
/// </summary>
internal static class PlayInputWire
{
    public const byte Message = 1, Answer = 2;
    public const int Head = 18, EventSize = 14, PlaceSize = 5, AnswerSize = 6;
    /// <summary>With the most events and every place a message is 969 bytes, which fit in one packet.</summary>
    public const int MostEvents = 64;
    public const int MostPlaces = PlayTouch.MostFingers + 1;
    public const byte Pointer = 255;
    public const byte IsExtended = 1, IsAtAPlace = 2;
    public const byte NobodyTakes = 1, NobodyTook = 2, Mark = 3;
}

/// <summary>
/// The watching PC's half, for one stream. The program calls it from the
/// threads its keys, its mouse and its fingers come on, and may do so from
/// several at once.
/// </summary>
public sealed class PlayInputSender
{
    /// <summary>What is new goes out again after these times, in case it got lost. An event goes on at the last of them until it was heard.</summary>
    private static readonly long[] s_again = [10 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, 40 * MediaClock.Millisecond];
    /// <summary>A mouse reports up to 8,000 times a second, and the picture shows less than 250 of them. A finger waits as long. With its headers a
    /// message has 80 bytes, so 250 a second are 160 kbit/s. That may be more than a poor line carries, and a poor line is a far one: there it
    /// is 60 a second, and the way takes many times the 12 ms.</summary>
    private const long BetweenMotions = 4 * MediaClock.Millisecond, BetweenMotionsFar = 16 * MediaClock.Millisecond, Far = 60 * MediaClock.Millisecond;
    /// <summary>While something is held, the other PC hears that this one is there.</summary>
    private const long WhileHeld = 100 * MediaClock.Millisecond;
    /// <summary>With so many unheard events what the wheel turns is added up, and goes out as one event once there is room again, or
    /// when something else comes after it. A wheel that spins freely has 63 events in half a second, so a link that stands still for
    /// that long would end the capture.</summary>
    private const int MostOfAWheel = 32;

    private readonly object _gate = new();
    private readonly LinkPacket _send;
    private readonly byte[] _message = new byte[PlayInputWire.Head + PlayInputWire.MostEvents * PlayInputWire.EventSize + PlayInputWire.MostPlaces * PlayInputWire.PlaceSize];
    private readonly List<(PlayInputEvent Input, bool IsAtAPlace, int X, int Y)> _unheard = new(PlayInputWire.MostEvents);
    private readonly HashSet<int> _held = new();
    private uint _number, _first = 1;
    /// <summary>How far the program's totals are ahead of the stream's. Null until the first call of a capture says so.</summary>
    private (int X, int Y)? _zero;
    private int _x, _y;
    /// <summary>Where the pointer was put. Null once the mouse has moved it from there.</summary>
    private (int X, int Y)? _pointer;
    /// <summary>Where the fingers are that are down.</summary>
    private readonly (int X, int Y)?[] _fingers = new (int, int)?[PlayTouch.MostFingers];
    private readonly int[] _turned = new int[2];                       // what the wheel has, up and sideways, and no event says yet
    private bool _isRefused;                                           // the last answer said that nobody takes the events
    private bool _moved;                                               // something has, since the last message
    private bool _untold;                                              // the mouse has, since the last event that says how far
    private bool _together, _waits;                                    // see Together
    private int _again = s_again.Length;
    private long _sentAt = long.MinValue / 2;
    private bool _isFar;
    private int? _takenAway;                                           // how often, as the last answer said
    private bool _closed;

    /// <param name="send">Sends one plain packet in the stream.</param>
    internal PlayInputSender(LinkPacket send) => _send = send;

    /// <summary>One event, which goes out at once. False when the stream is over, or when 63 events have not been heard. The capture
    /// is over then, and the other PC lets go of everything as soon as it hears again. A wheel does not fill the list: its turns come
    /// together in one event while 32 have not been heard.</summary>
    /// <param name="x">The running total of the mouse's motion to the right at this moment, in its own counts. It may start anywhere, and
    /// may go on while no capture runs: the first call of a stream and the first one after <see cref="PlayInputKind.ReleaseAll"/>
    /// say where it stands, and move nothing.</param>
    /// <param name="y">The same for motion toward the user.</param>
    /// <param name="now">The media clock's time.</param>
    public bool Event(in PlayInputEvent input, int x, int y, long now)
    {
        lock (_gate)
        {
            if (IsOver) return false;
            if (_pointer is { } at)
            {
                _zero = (unchecked(x - _x), unchecked(y - _y));        // the place holds until Motion says otherwise
                return Say(input, true, at.X, at.Y, now);
            }
            Stands(x, y);
            return Say(input, false, _x, _y, now);
        }
    }

    /// <summary>What fingers did, all at one moment, in one message. A down, an up and a cancel go out at once, as an
    /// <see cref="Event"/> does, and the answer is false when that would be. Moves alone go out as a <see cref="Motion"/> does.</summary>
    /// <param name="touches">A finger keeps its number from its down to its end, and another one may have it then. A second down counts
    /// as a move. What a finger does that is not down counts for nothing, and so does a finger that is not 0 to 9.</param>
    /// <param name="now">The media clock's time.</param>
    public bool Touch(ReadOnlySpan<PlayTouch> touches, long now)
    {
        lock (_gate)
        {
            if (IsOver) return false;
            bool isNew = false, fits = true;
            foreach (var touch in touches)
            {
                if (touch.Finger is < 0 or >= PlayTouch.MostFingers) continue;
                (int X, int Y) at = (Math.Clamp(touch.X, 0, 65535), Math.Clamp(touch.Y, 0, 65535));
                bool isDown = _fingers[touch.Finger] != null, goesDown = touch.Phase == PlayTouchPhase.Down;
                if (isDown && (goesDown || touch.Phase == PlayTouchPhase.Move))
                {
                    if (_fingers[touch.Finger] == at) continue;
                    _fingers[touch.Finger] = at;
                    _moved = true;
                    continue;
                }
                if (isDown == goesDown) continue;                      // no finger to move or to lift
                var kind = goesDown ? PlayInputKind.TouchDown : touch.Phase == PlayTouchPhase.Up ? PlayInputKind.TouchUp : PlayInputKind.TouchCancel;
                _fingers[touch.Finger] = goesDown ? at : null;
                isNew = true;
                fits = Add(new PlayInputEvent(kind, false, (ushort)touch.Finger, 0), false, at.X, at.Y);
                if (!fits) break;                                      // everything has ended, the other fingers too
            }
            if (isNew) Send(now); else SendMotion(now);
            return fits;
        }
    }

    /// <summary>The pointer is at a place in the picture, for a program that shows its own and does not capture the mouse. It stays the
    /// place until <see cref="Motion"/> has moved the pointer from there. The totals of an <see cref="Event"/> meanwhile say where they
    /// stand and move nothing. Goes out as a motion does.</summary>
    /// <param name="x">0 to 65535 from the picture's left edge to its right one.</param>
    /// <param name="y">The same from the top down.</param>
    /// <param name="now">The media clock's time.</param>
    public void Point(int x, int y, long now)
    {
        (int X, int Y) at = (Math.Clamp(x, 0, 65535), Math.Clamp(y, 0, 65535));
        lock (_gate)
        {
            if (IsOver || _pointer == at) return;
            // An event at a place does not say how far the mouse had come. What the other PC has not heard of that would move the pointer
            // from the new place later on.
            if (_pointer == null && !AddWheel() || _untold && !Add(new PlayInputEvent(PlayInputKind.Turns, false, 0, 0), false, _x, _y))
            {
                Send(now);
                return;
            }
            _pointer = at;
            _moved = true;
            SendMotion(now);
        }
    }

    /// <summary>How many events the other PC has not heard yet. At 64 the capture is over.</summary>
    public int Unheard { get { lock (_gate) return _unheard.Count; } }

    /// <summary>What these calls say goes out in one message.</summary>
    internal void Together(Action calls, long now)
    {
        lock (_gate)
        {
            _together = true;
            try { calls(); }
            finally { _together = false; }
            if (_waits) Send(now);
        }
    }

    /// <summary>With a full list the capture is over. What still comes from it would count for the next one.</summary>
    private bool IsOver => _closed || _unheard.Count == PlayInputWire.MostEvents;

    private bool Say(in PlayInputEvent input, bool isAtAPlace, int x, int y, long now)
    {
        if (IsAddedUp(input)) return true;
        bool fits = Add(input, isAtAPlace, x, y);
        Send(now);
        return fits;
    }

    /// <summary>A turn of the wheel waits with those before it. An event that went out cannot take it, because the other PC may have
    /// made that one already.</summary>
    private bool IsAddedUp(in PlayInputEvent input)
    {
        if (input.Kind is not (PlayInputKind.Wheel or PlayInputKind.WheelSideways) || _unheard.Count < MostOfAWheel || _isRefused) return false;
        ref int turned = ref _turned[input.Kind - PlayInputKind.Wheel];
        int all = turned + (short)input.Code;
        if (all is < short.MinValue or > short.MaxValue) return false; // then it is an event of its own, behind the others
        turned = all;
        return true;
    }

    private bool WheelWaits => _turned[0] != 0 || _turned[1] != 0;

    /// <summary>What the wheel has turned goes in front of what comes now, at the place where the pointer is by now: the other PC has seen
    /// it move on, and it must not go back. False when that found the list full.</summary>
    private bool AddWheel()
    {
        for (int i = 0; i < _turned.Length; i++)
        {
            if (_turned[i] == 0) continue;
            var turn = new PlayInputEvent((PlayInputKind)((int)PlayInputKind.Wheel + i), false, (ushort)_turned[i], 0);
            _turned[i] = 0;
            var (isAtAPlace, x, y) = Here;
            if (!Add(turn, isAtAPlace, x, y)) return false;
        }
        return true;
    }

    /// <summary>Where the pointer is, as an event has it.</summary>
    private (bool IsAtAPlace, int X, int Y) Here => _pointer is { } at ? (true, at.X, at.Y) : (false, _x, _y);

    private bool Add(in PlayInputEvent input, bool isAtAPlace, int x, int y)
    {
        // Without room for the wheel everything has ended, and that may be what the input is.
        if (!AddWheel()) return input.Kind == PlayInputKind.ReleaseAll;
        // The last place is for the end of the capture. Otherwise a key whose up finds no place would stay down over there.
        bool fits = _unheard.Count < PlayInputWire.MostEvents - 1 || input.Kind == PlayInputKind.ReleaseAll;
        var said = fits ? input : new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0);
        if (said.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown) _held.Add(said.Identity);
        else if (said.Kind is PlayInputKind.KeyUp or PlayInputKind.ButtonUp) _held.Remove(said.IdentityIn(_held));
        else if (said.Kind == PlayInputKind.ReleaseAll)
        {
            _held.Clear();
            Array.Clear(_fingers);
            if (!fits) (isAtAPlace, x, y) = Here;
            (_zero, _pointer) = (null, null);                          // what the mouse does until the next capture stays here
        }
        _unheard.Add((said, isAtAPlace, x, y));
        if (!isAtAPlace && said.Kind is not (PlayInputKind.TouchDown or PlayInputKind.TouchUp or PlayInputKind.TouchCancel)) _untold = false;
        _again = 0;
        return fits;
    }

    /// <summary>The mouse moved. Goes out at once when the last message is 4 ms old, or 16 on a far way, and otherwise with the next event or tick. After
    /// <see cref="Event"/> was false it moves nothing until the other PC hears again.</summary>
    /// <param name="x">The running total again, as for <see cref="Event"/>, and not the difference. The first call after
    /// <see cref="PlayInputKind.ReleaseAll"/> belongs to the next capture, so let none of the old one come late.</param>
    public void Motion(int x, int y, long now)
    {
        lock (_gate)
        {
            if (IsOver) return;
            if (Stands(x, y)) SendMotion(now);
            else Send(now);
        }
    }

    /// <summary>Nothing waits, nothing is repeated and nothing is held, so <see cref="Tick"/> has nothing to do until the next call.</summary>
    internal bool IsIdle { get { lock (_gate) return _closed || !_moved && _unheard.Count == 0 && _again >= s_again.Length - 1 && !Holds && !WheelWaits; } }

    private bool Holds => _held.Count > 0 || Array.Exists(_fingers, at => at != null);

    /// <summary>Every 5 ms: sends what waits, and repeats what was not heard.</summary>
    /// <param name="trip">The round trip, or -1 while it is unknown.</param>
    internal void Tick(long now, long trip = -1)
    {
        lock (_gate)
        {
            if (_closed) return;
            _isFar = trip > Far;
            if (WheelWaits && _unheard.Count < MostOfAWheel)
            {
                AddWheel();
                Send(now);
                return;
            }
            if (SendMotion(now)) return;
            if (_moved) return;                                        // that goes out in a moment, and says the rest again
            long since = now - _sentAt;
            if ((_unheard.Count > 0 || _again < s_again.Length - 1) && since >= s_again[Math.Min(_again, s_again.Length - 1)])
            {
                _again++;
                Send(now);
            }
            else if (since >= WhileHeld && Holds) Send(now);
        }
    }

    /// <summary>The other PC's answer: it has every event before this number. True when some of those that were not heard before met
    /// nobody who takes them.</summary>
    /// <param name="alsoNotTaken">Events that nobody takes count as heard. Otherwise they stay unheard, and end the capture.</param>
    /// <param name="goesOn">What comes next was said before the last answer came. Then it is true as well when the permission was taken
    /// away since that answer, also when somebody has it again.</param>
    internal bool OnAnswer(ReadOnlySpan<byte> m, bool alsoNotTaken = false, bool goesOn = false)
    {
        if (m.Length != PlayInputWire.AnswerSize) return false;
        int mark = m[1] & PlayInputWire.Mark, takenAway = m[1] & ~PlayInputWire.Mark;
        uint next = BinaryPrimitives.ReadUInt32LittleEndian(m[2..]);
        lock (_gate)
        {
            int heard = (int)(next - _first);
            if (heard < 0 || heard > _unheard.Count) return false;
            _isRefused = mark == PlayInputWire.NobodyTakes;
            bool isAnother = _takenAway is { } before && before != takenAway;
            // The wheel turned while nobody took it, or may have.
            if (mark != 0 || isAnother) Array.Clear(_turned);
            if (heard == 0 || _isRefused && !alsoNotTaken) return false;
            _unheard.RemoveRange(0, heard);
            _first = next;
            _takenAway = takenAway;
            return mark != 0 || goesOn && isAnother;
        }
    }

    /// <summary>Nothing is sent once this has returned.</summary>
    internal void Close() { lock (_gate) _closed = true; }

    /// <summary>The mouse has come so far. False when that found the list full, so that the capture is over.</summary>
    private bool Stands(int x, int y)
    {
        var (zeroX, zeroY) = _zero ??= (unchecked(x - _x), unchecked(y - _y));
        (x, y) = (unchecked(x - zeroX), unchecked(y - zeroY));
        if (x == _x && y == _y) return true;
        // The motion counts from the place that the mouse leaves. The message that had the place may be lost.
        if (_pointer is { } left && !Add(new PlayInputEvent(PlayInputKind.Turns, false, 0, 0), true, left.X, left.Y)) return false;
        (_x, _y) = (x, y);
        _pointer = null;
        _moved = _untold = true;
        return true;
    }

    private bool SendMotion(long now)
    {
        if (!_moved || now - _sentAt < (_isFar ? BetweenMotionsFar : BetweenMotions)) return false;
        _again = 0;
        Send(now);
        return true;
    }

    private void Send(long now)
    {
        _waits = _together;
        if (_together) return;
        var b = _message.AsSpan();
        b[0] = PlayInputWire.Message;
        b[1] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(b[2..], ++_number);
        BinaryPrimitives.WriteUInt32LittleEndian(b[6..], _first);
        BinaryPrimitives.WriteInt32LittleEndian(b[10..], _x);
        BinaryPrimitives.WriteInt32LittleEndian(b[14..], _y);
        int length = PlayInputWire.Head;
        foreach (var (input, isAtAPlace, x, y) in _unheard)
        {
            var e = b[length..];
            e[0] = (byte)input.Kind;
            e[1] = (byte)((input.Extended ? PlayInputWire.IsExtended : 0) | (isAtAPlace ? PlayInputWire.IsAtAPlace : 0));
            BinaryPrimitives.WriteUInt16LittleEndian(e[2..], input.Code);
            BinaryPrimitives.WriteUInt16LittleEndian(e[4..], input.Scan);
            BinaryPrimitives.WriteInt32LittleEndian(e[6..], x);
            BinaryPrimitives.WriteInt32LittleEndian(e[10..], y);
            length += PlayInputWire.EventSize;
        }
        for (int i = 0; i < _fingers.Length; i++) Place(ref length, (byte)i, _fingers[i]);
        Place(ref length, PlayInputWire.Pointer, _pointer);
        (_moved, _sentAt) = (false, now);
        _send(b[..length]);
    }

    private void Place(ref int length, byte what, (int X, int Y)? at)
    {
        if (at is not { } place) return;
        var p = _message.AsSpan(length);
        p[0] = what;
        BinaryPrimitives.WriteUInt16LittleEndian(p[1..], (ushort)place.X);
        BinaryPrimitives.WriteUInt16LittleEndian(p[3..], (ushort)place.Y);
        _message[1]++;
        length += PlayInputWire.PlaceSize;
    }
}

/// <summary>The streaming PC's half, for one stream. The bytes come from another PC, so every length is checked, and only the keys 1 to 254, keys with a place alone, the buttons 1 to 5 and the fingers 0 to 9 are taken.</summary>
internal sealed class PlayInputReceiver
{
    /// <summary>After so long without a message, nothing stays held: the way is gone, and the user cannot let go of a key any more.</summary>
    private const long MostSilent = 500 * MediaClock.Millisecond;
    /// <summary>How often <see cref="Tick"/> is called, and the most that one call counts for. A PC that was busy misses calls as it
    /// misses messages. A comparison of times would take that for silence, before the messages that wait are read.</summary>
    internal static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(100);
    /// <summary>What a network kept while it stood still has arrived so long after the first of it.</summary>
    private const long Settles = 50 * MediaClock.Millisecond;

    private readonly object _gate = new();
    private readonly Dictionary<int, PlayInputEvent> _held = new();    // what the other PC holds
    private readonly HashSet<int> _down = new();                       // what of it is down on this one: all, except after a silence
    private readonly (int X, int Y)?[] _fingers = new (int, int)?[PlayTouch.MostFingers]; // those that are down on this one
    private IPlayInputOutput _output;
    private uint _next = 1, _newest;
    private int _x, _y;
    private (int X, int Y)? _pointer;                                  // where this side has put it, until a motion took it from there
    private byte _takenAway;                                           // how often the output was taken away
    private uint? _nobodyTook;                                         // the last event that came while there was no output
    private long _silent, _seenAt, _backAt;                            // how long, up to when, and the first message after a silence
    private bool _closed;

    /// <summary>
    /// Null while the other PC may not type here. Its events are then counted
    /// and forgotten, so none of them comes out later, and the answer says
    /// that nobody takes them. What is held goes up when this changes.
    /// No call goes to the old one once the setter has returned.
    /// </summary>
    public IPlayInputOutput Output
    {
        get { lock (_gate) return _output; }
        set
        {
            lock (_gate)
            {
                if (ReferenceEquals(value, _output)) return;
                LetGo();
                _held.Clear();
                _pointer = null;                                       // the new one has put it nowhere
                _output = value;
                if (value == null) _takenAway++;
            }
        }
    }

    /// <summary>Takes one message. True when the answer has to go back.</summary>
    public bool OnMessage(ReadOnlySpan<byte> m, long now, Span<byte> answer)
    {
        if (m.Length < PlayInputWire.Head) return false;
        int events = m.Length - PlayInputWire.Head - m[1] * PlayInputWire.PlaceSize;
        if (m[1] > PlayInputWire.MostPlaces || events < 0 || events % PlayInputWire.EventSize != 0) return false;
        uint number = BinaryPrimitives.ReadUInt32LittleEndian(m[2..]), n = BinaryPrimitives.ReadUInt32LittleEndian(m[6..]);
        lock (_gate)
        {
            if (_closed) return false;
            if (_silent >= MostSilent) _backAt = now;
            (_silent, _seenAt) = (0, now);
            uint first = n;
            for (var e = m.Slice(PlayInputWire.Head, events); e.Length > 0; e = e[PlayInputWire.EventSize..], n++)
            {
                if (n != _next) continue;                              // it came before
                _next++;
                if (_output == null) _nobodyTook = n;
                var kind = (PlayInputKind)e[0];
                ushort code = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
                int x = BinaryPrimitives.ReadInt32LittleEndian(e[6..]), y = BinaryPrimitives.ReadInt32LittleEndian(e[10..]);
                if (kind is PlayInputKind.TouchDown or PlayInputKind.TouchUp or PlayInputKind.TouchCancel)
                {
                    Finger(kind, code, Math.Clamp(x, 0, 65535), Math.Clamp(y, 0, 65535));
                    continue;
                }
                if (kind is 0 or > PlayInputKind.Turns) continue;      // a kind of a later version, whose x and y can be anything
                bool isAtAPlace = (e[1] & PlayInputWire.IsAtAPlace) != 0;
                // A click hits what the user saw under the pointer, also when somebody else has moved it over here.
                if (isAtAPlace) PointTo(Math.Clamp(x, 0, 65535), Math.Clamp(y, 0, 65535),
                    kind is PlayInputKind.ButtonDown or PlayInputKind.ButtonUp or PlayInputKind.Wheel or PlayInputKind.WheelSideways);
                else if (kind == PlayInputKind.Turns) (_x, _y) = (x, y);
                else MoveTo(x, y);
                // Seven bits of the scan code are the key's. Windows puts marks of its own in the bits above.
                bool isExtended = kind is PlayInputKind.KeyDown or PlayInputKind.KeyUp && (e[1] & PlayInputWire.IsExtended) != 0;
                Do(new PlayInputEvent(kind, isExtended, code, (ushort)(e[4] & 0x7F)));
            }
            // The newest message knows of every event that came so far, so what it says of now is behind all of them.
            if ((int)(number - _newest) > 0)
            {
                _newest = number;
                Now(BinaryPrimitives.ReadInt32LittleEndian(m[10..]), BinaryPrimitives.ReadInt32LittleEndian(m[14..]), m[(PlayInputWire.Head + events)..]);
            }
            if (events == 0) return false;
            if (_nobodyTook is { } last && (int)(last - first) < 0) _nobodyTook = null;                              // the other PC knows of it
            answer[0] = PlayInputWire.Answer;
            answer[1] = (byte)(_takenAway * (PlayInputWire.Mark + 1) | (_output == null ? PlayInputWire.NobodyTakes : _nobodyTook != null ? PlayInputWire.NobodyTook : 0));
            BinaryPrimitives.WriteUInt32LittleEndian(answer[2..], _next);
            return true;
        }
    }

    /// <summary>
    /// Every 100 ms (<see cref="Beat"/>), and never while another call runs.
    /// Lets go of everything after half a second of silence. What is still
    /// held after it goes down again, once everything the network kept has
    /// arrived: the key may have gone up meanwhile, and nobody pressed it a
    /// second time. Shift and its like go down earlier when another key needs
    /// them (<see cref="Do"/>). A finger is canceled and does not come back,
    /// since it would touch what is under it a second time.
    /// </summary>
    public void Tick(long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            _silent += Math.Clamp(now - _seenAt, 0, Beat.Ticks);
            _seenAt = now;
            if (_silent >= MostSilent) LetGo();
            else if (now - _backAt >= Settles)
                foreach (var (key, input) in _held)
                    if (_down.Add(key)) Apply(input);
        }
    }

    /// <summary>The stream is over. What is held goes up, and nothing comes out once this has returned.</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            LetGo();
        }
    }

    private static readonly PlayInputEvent s_ctrl = new(PlayInputKind.KeyDown, false, 0x11, 0x1D);

    private void Do(in PlayInputEvent input)
    {
        if (_output == null) return;
        int key = input.Identity;
        switch (input.Kind)
        {
            case PlayInputKind.KeyDown when input.Code > 254 || input.Code == 0 && input.Scan == 0:
            case PlayInputKind.ButtonDown when input.Code is 0 or > 5:
                break;
            case PlayInputKind.KeyDown or PlayInputKind.ButtonDown:
                // Its repeat may come as another virtual key or with another scan code. The one that is down would stay down beside it.
                bool isDown = _down.Contains(key), again = _held.TryGetValue(key, out var before);
                if (isDown && before != input) GoesUp(before);
                if (!again) HoldModifiers();
                _held[key] = input;
                if (again && !isDown) break;                           // a repeat after a silence says that it is held, and Tick presses it
                _down.Add(key);
                Apply(input);                                          // a second one is the key's own repeat
                break;
            case PlayInputKind.KeyUp or PlayInputKind.ButtonUp:
                key = input.IdentityIn(_held.Keys);
                if (_held.Remove(key, out var down) && _down.Remove(key)) GoesUp(down);
                break;
            case PlayInputKind.ReleaseAll:
                LetGo();
                _held.Clear();
                break;
            // With Ctrl held a character is the press of its key.
            case PlayInputKind.Wheel or PlayInputKind.WheelSideways or PlayInputKind.Character:
                HoldModifiers();
                Apply(input);
                break;
        }
    }

    /// <summary>The events come in their order, so a Shift that is held here was held when this one happened. After a silence it is still up on this PC, and an A would be an a.</summary>
    private void HoldModifiers()
    {
        if (_down.Count == _held.Count) return;
        foreach (var (key, input) in _held)
            if (input.IsModifier && _down.Add(key)) Apply(input);
    }

    private void LetGo()
    {
        Span<PlayTouch> gone = stackalloc PlayTouch[PlayTouch.MostFingers];
        int count = 0;
        for (int i = 0; i < _fingers.Length; i++)
            if (_fingers[i] is { } at) gone[count++] = new PlayTouch(i, PlayTouchPhase.Cancel, at.X, at.Y);
        Array.Clear(_fingers);
        Touch(gone[..count]);
        // Nobody meant to open a menu here, so Ctrl comes in between.
        if (_down.Any(key => _held[key].OpensAMenu))
        {
            Apply(s_ctrl);
            GoesUp(s_ctrl);
        }
        foreach (int key in _down) GoesUp(_held[key]);
        _down.Clear();
    }

    /// <summary>A finger went down or is gone. What it does without being down here was canceled, or its down came while nothing was allowed.</summary>
    private void Finger(PlayInputKind kind, int finger, int x, int y)
    {
        if (_output == null || finger >= _fingers.Length) return;
        bool isDown = _fingers[finger] != null, goesDown = kind == PlayInputKind.TouchDown;
        if (isDown == goesDown) return;                                // PadForge sends no second down
        if (goesDown) HoldModifiers();
        _fingers[finger] = goesDown ? (x, y) : null;
        Touch([new PlayTouch(finger, goesDown ? PlayTouchPhase.Down : kind == PlayInputKind.TouchUp ? PlayTouchPhase.Up : PlayTouchPhase.Cancel, x, y)]);
    }

    /// <summary>What goes up is what went down. Otherwise Windows would keep the 8 down when its key comes up as an arrow.</summary>
    private void GoesUp(in PlayInputEvent down) => Apply(down with { Kind = down.Kind == PlayInputKind.ButtonDown ? PlayInputKind.ButtonUp : PlayInputKind.KeyUp });

    /// <summary>The motion so far, and where the pointer and the fingers are now. A pointer that has a place was put there after the last motion.</summary>
    private void Now(int x, int y, ReadOnlySpan<byte> places)
    {
        (int X, int Y)? pointer = null;
        Span<PlayTouch> moves = stackalloc PlayTouch[PlayTouch.MostFingers];
        int count = 0, moved = 0;
        for (; places.Length > 0; places = places[PlayInputWire.PlaceSize..])
        {
            int what = places[0];
            (int X, int Y) at = (BinaryPrimitives.ReadUInt16LittleEndian(places[1..]), BinaryPrimitives.ReadUInt16LittleEndian(places[3..]));
            if (what == PlayInputWire.Pointer) pointer = at;
            else if (what < _fingers.Length && (moved & 1 << what) == 0 && _fingers[what] is { } before && before != at)
            {
                moved |= 1 << what;
                _fingers[what] = at;
                moves[count++] = new PlayTouch(what, PlayTouchPhase.Move, at.X, at.Y);
            }
        }
        Touch(moves[..count]);
        if (pointer is not { } place) { MoveTo(x, y); return; }
        (_x, _y) = (x, y);
        PointTo(place.X, place.Y, false);
    }

    private void MoveTo(int x, int y)
    {
        int right = unchecked(x - _x), down = unchecked(y - _y);
        if (right == 0 && down == 0) return;
        (_x, _y, _pointer) = (x, y, null);
        if (_output == null) return;
        try { _output.Move(right, down); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }

    /// <param name="again">Also when it was put there before.</param>
    private void PointTo(int x, int y, bool again)
    {
        if (_output == null || _pointer == (x, y) && !again) return;
        _pointer = (x, y);
        try { _output.Point(x, y); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }

    private void Touch(ReadOnlySpan<PlayTouch> touches)
    {
        if (touches.IsEmpty) return;
        try { _output.Touch(touches); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }

    /// <summary>A fault of the program stays here. Otherwise the key after the one it failed at would never go up.</summary>
    private void Apply(in PlayInputEvent input)
    {
        try { _output.Apply(input); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }
}
