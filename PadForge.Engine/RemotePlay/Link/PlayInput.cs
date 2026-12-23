using System.Buffers.Binary;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>What a keyboard or a mouse did.</summary>
public enum PlayInputKind : byte
{
    KeyDown = 1, KeyUp = 2, ButtonDown = 3, ButtonUp = 4,
    /// <summary>Signed units, 120 to a notch.</summary>
    Wheel = 5, WheelSideways = 6,
    /// <summary>One UTF-16 unit, for text without a key.</summary>
    Character = 7,
    /// <summary>The capture has ended: everything goes up.</summary>
    ReleaseAll = 8,
}

/// <param name="Extended">The key's E0 flag.</param>
/// <param name="Code">A key's virtual key, a button's number (1 left, 2 middle, 3 right, 4 and 5 at the side), wheel units, or a UTF-16 unit.</param>
/// <param name="Scan">A key's scan code, or 0 when it has none.</param>
public readonly record struct PlayInputEvent(PlayInputKind Kind, bool Extended, ushort Code, ushort Scan)
{
    /// <summary>One number for a key or a button, for the lists of what is held. A key of the number pad is known by its place: with NumLock on
    /// it goes down as 8, and comes up as an arrow when Shift was pressed meanwhile. The other keys are known by their virtual key,
    /// because a program that types may give all of them one scan code. Ctrl makes Pause of NumLock and Break of ScrollLock.</summary>
    internal int Identity => Kind is PlayInputKind.ButtonDown or PlayInputKind.ButtonUp ? 0x10000 | Code
        : !Extended && (Scan & 0x7F) is >= 0x47 and <= 0x53 ? 0x20000 | Scan & 0x7F
        : (Extended ? 0x40000 : 0) | Code switch { 0x13 => 0x90, 0x03 => 0x91, _ => Code };

    /// <summary>The number an up's key has in such a list. Its E0 flag may be another one than the down's: Print Screen has none while
    /// Alt is down, and some programs that type set it for the down alone. An up that found nothing would leave its key down.</summary>
    internal int IdentityIn(ICollection<int> held) => held.Contains(Identity) ? Identity : (this with { Extended = !Extended }).Identity;
}

/// <summary>What the streaming PC does with the other PC's keyboard and mouse. Called from several threads, one call at a time,
/// and a lock is held around it. So it puts what it gets into a queue and returns. What it throws is logged and costs that one call.</summary>
public interface IPlayInputOutput
{
    /// <summary>Moves the pointer by that many counts of the mouse.</summary>
    void Move(int x, int y);
    /// <summary>One event. An up has the codes its down had, whatever they are on the other PC by then.</summary>
    void Apply(in PlayInputEvent input);
}

/// <summary>
/// The watching PC's keyboard and mouse in the stream's own datagrams, where
/// no rumble write and no lock of the session is in front of them.
///
/// A message (all numbers little-endian):
///   [0, 1]    1, 0
///   [2..5]    u32 its number, from 1
///   [6..9]    u32 the number of the first event in it, from 1
///   [10..17]  i32 x and y: all motion in the stream so far, in the mouse's own counts
///   [18..]    up to 64 events of 14 bytes: the kind, 1 for a key with the E0 flag, u16 code, u16 scan code, i32 x and y at that event
///
/// The answer: 2, 0, and u32 the number of the event the streaming PC waits for.
///
/// Every message carries all events that were not heard yet. So the next one
/// that arrives makes up for all that were lost, and nothing waits for order.
/// </summary>
internal static class PlayInputWire
{
    public const byte Message = 1, Answer = 2;
    public const int Head = 18, EventSize = 14, AnswerSize = 6;
    /// <summary>This many in one message are 914 bytes.</summary>
    public const int MostEvents = 64;
}

/// <summary>
/// The watching PC's half, for one stream. The program calls it from the
/// threads its keys and its mouse come on, and may do so from several at once.
/// </summary>
public sealed class PlayInputSender
{
    /// <summary>What is new goes out again after these times, in case it got lost. An event goes on at the last of them until it was heard.</summary>
    private static readonly long[] s_again = [10 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, 40 * MediaClock.Millisecond];
    /// <summary>A mouse reports up to 8,000 times a second, and the picture shows less than 250 of them.</summary>
    private const long BetweenMotions = 4 * MediaClock.Millisecond;
    /// <summary>While something is held, the other PC hears that this one is there.</summary>
    private const long WhileHeld = 100 * MediaClock.Millisecond;

    private readonly object _gate = new();
    private readonly LinkPacket _send;
    private readonly byte[] _message = new byte[PlayInputWire.Head + PlayInputWire.MostEvents * PlayInputWire.EventSize];
    private readonly List<(PlayInputEvent Input, int X, int Y)> _unheard = new(PlayInputWire.MostEvents);
    private readonly HashSet<int> _held = new();
    private uint _number, _first = 1;
    /// <summary>How far the program's totals are ahead of the stream's. Null until the first call of a capture says so.</summary>
    private (int X, int Y)? _zero;
    private int _x, _y, _sentX, _sentY;
    private int _again = s_again.Length;
    private long _sentAt = long.MinValue / 2;
    private bool _closed;

    /// <param name="send">Sends one plain packet in the stream.</param>
    internal PlayInputSender(LinkPacket send) => _send = send;

    /// <summary>One event, which goes out at once. False when the stream is over, or when 63 events have not been heard. The capture
    /// is over then, and the other PC lets go of everything as soon as it hears again.</summary>
    /// <param name="x">The running total of the mouse's motion to the right at this moment, in its own counts. It may start anywhere, and
    /// may go on while no capture runs: the first call of a stream and the first one after <see cref="PlayInputKind.ReleaseAll"/>
    /// say where it stands, and move nothing.</param>
    /// <param name="y">The same for motion toward the user.</param>
    /// <param name="now">The media clock's time.</param>
    public bool Event(in PlayInputEvent input, int x, int y, long now)
    {
        lock (_gate)
        {
            if (_closed || _unheard.Count == PlayInputWire.MostEvents) return false;
            Stands(x, y);
            // The last place is for the end of the capture. Otherwise a key whose up finds no place would stay down over there.
            bool fits = _unheard.Count < PlayInputWire.MostEvents - 1 || input.Kind == PlayInputKind.ReleaseAll;
            var said = fits ? input : new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0);
            if (said.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown) _held.Add(said.Identity);
            else if (said.Kind is PlayInputKind.KeyUp or PlayInputKind.ButtonUp) _held.Remove(said.IdentityIn(_held));
            else if (said.Kind == PlayInputKind.ReleaseAll)
            {
                _held.Clear();
                _zero = null;                                          // what the mouse does until the next capture stays here
            }
            _unheard.Add((said, _x, _y));
            _again = 0;
            Send(now);
            return fits;
        }
    }

    /// <summary>The mouse moved. Goes out at once when the last message is 4 ms old, and otherwise with the next event or tick. After
    /// <see cref="Event"/> was false it moves nothing until the other PC hears again.</summary>
    /// <param name="x">The running total again, as for <see cref="Event"/>, and not the difference. The first call after
    /// <see cref="PlayInputKind.ReleaseAll"/> belongs to the next capture, so let none of the old one come late.</param>
    public void Motion(int x, int y, long now)
    {
        lock (_gate)
        {
            // With a full list the capture is over. A motion that still comes from it would count as the first one of the next.
            if (_closed || _unheard.Count == PlayInputWire.MostEvents) return;
            Stands(x, y);
            SendMotion(now);
        }
    }

    /// <summary>Every 5 ms: sends what waits, and repeats what was not heard.</summary>
    internal void Tick(long now)
    {
        lock (_gate)
        {
            if (_closed || SendMotion(now)) return;
            long since = now - _sentAt;
            if ((_unheard.Count > 0 || _again < s_again.Length - 1) && since >= s_again[Math.Min(_again, s_again.Length - 1)])
            {
                _again++;
                Send(now);
            }
            else if (_held.Count > 0 && since >= WhileHeld) Send(now);
        }
    }

    /// <summary>The other PC's answer: it has every event before this number.</summary>
    internal void OnAnswer(ReadOnlySpan<byte> m)
    {
        if (m.Length != PlayInputWire.AnswerSize) return;
        uint next = BinaryPrimitives.ReadUInt32LittleEndian(m[2..]);
        lock (_gate)
        {
            int heard = (int)(next - _first);
            if (heard <= 0 || heard > _unheard.Count) return;
            _unheard.RemoveRange(0, heard);
            _first = next;
        }
    }

    /// <summary>Nothing is sent once this has returned.</summary>
    internal void Close() { lock (_gate) _closed = true; }

    private void Stands(int x, int y)
    {
        var (zeroX, zeroY) = _zero ??= (unchecked(x - _x), unchecked(y - _y));
        (_x, _y) = (unchecked(x - zeroX), unchecked(y - zeroY));
    }

    private bool SendMotion(long now)
    {
        if (_x == _sentX && _y == _sentY || now - _sentAt < BetweenMotions) return false;
        _again = 0;
        Send(now);
        return true;
    }

    private void Send(long now)
    {
        var b = _message.AsSpan();
        b[0] = PlayInputWire.Message;
        b[1] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(b[2..], ++_number);
        BinaryPrimitives.WriteUInt32LittleEndian(b[6..], _first);
        BinaryPrimitives.WriteInt32LittleEndian(b[10..], _x);
        BinaryPrimitives.WriteInt32LittleEndian(b[14..], _y);
        int length = PlayInputWire.Head;
        foreach (var (input, x, y) in _unheard)
        {
            var e = b[length..];
            e[0] = (byte)input.Kind;
            e[1] = input.Extended ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt16LittleEndian(e[2..], input.Code);
            BinaryPrimitives.WriteUInt16LittleEndian(e[4..], input.Scan);
            BinaryPrimitives.WriteInt32LittleEndian(e[6..], x);
            BinaryPrimitives.WriteInt32LittleEndian(e[10..], y);
            length += PlayInputWire.EventSize;
        }
        (_sentX, _sentY, _sentAt) = (_x, _y, now);
        _send(b[..length]);
    }
}

/// <summary>The streaming PC's half, for one stream. The bytes come from another PC, so every length is checked, and only the keys 1 to 254 and the buttons 1 to 5 are taken.</summary>
internal sealed class PlayInputReceiver
{
    /// <summary>After so long without a message, nothing stays held: the way is gone, and the user cannot let go of a key any more.</summary>
    private const long MostSilent = 500 * MediaClock.Millisecond;
    /// <summary>What a network kept while it stood still has arrived so long after the first of it.</summary>
    private const long Settles = 50 * MediaClock.Millisecond;

    private readonly object _gate = new();
    private readonly Dictionary<int, PlayInputEvent> _held = new();    // what the other PC holds
    private readonly HashSet<int> _down = new();                       // what of it is down on this one: all, except after a silence
    private IPlayInputOutput _output;
    private uint _next = 1, _newest;
    private int _x, _y;
    private long _cameAt, _backAt;                                     // the last message, and the first one after a silence
    private bool _closed;

    /// <summary>
    /// Null while the other PC may not type here. Its events are then counted
    /// and forgotten, so none of them comes out later, and they are not
    /// answered, so its capture ends. What is held goes up when this changes.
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
                _output = value;
            }
        }
    }

    /// <summary>Takes one message. True when the answer has to go back.</summary>
    public bool OnMessage(ReadOnlySpan<byte> m, long now, Span<byte> answer)
    {
        int events = m.Length - PlayInputWire.Head;
        if (events < 0 || events % PlayInputWire.EventSize != 0) return false;
        uint number = BinaryPrimitives.ReadUInt32LittleEndian(m[2..]), n = BinaryPrimitives.ReadUInt32LittleEndian(m[6..]);
        lock (_gate)
        {
            if (_closed) return false;
            if (now - _cameAt >= MostSilent) _backAt = now;
            _cameAt = now;
            for (var e = m[PlayInputWire.Head..]; e.Length > 0; e = e[PlayInputWire.EventSize..], n++)
            {
                if (n != _next) continue;                              // it came before
                _next++;
                MoveTo(e[6..]);
                // Seven bits of the scan code are the key's. Windows puts marks of its own in the bits above.
                Do(new PlayInputEvent((PlayInputKind)e[0], (e[1] & 1) != 0, BinaryPrimitives.ReadUInt16LittleEndian(e[2..]), (ushort)(e[4] & 0x7F)));
            }
            if ((int)(number - _newest) > 0)
            {
                _newest = number;
                MoveTo(m[10..]);
            }
            if (_output == null || events == 0) return false;
            answer[0] = PlayInputWire.Answer;
            answer[1] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(answer[2..], _next);
            return true;
        }
    }

    /// <summary>
    /// Lets go of everything after half a second of silence. What is still
    /// held after it goes down again, once everything the network kept has
    /// arrived: the key may have gone up meanwhile, and nobody pressed it a
    /// second time. Shift and its like go down earlier when another key needs
    /// them (<see cref="Do"/>).
    /// </summary>
    public void Tick(long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (now - _cameAt >= MostSilent) LetGo();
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

    private void Do(in PlayInputEvent input)
    {
        if (_output == null) return;
        int key = input.Identity;
        switch (input.Kind)
        {
            case PlayInputKind.KeyDown when input.Code is 0 or > 254:
            case PlayInputKind.ButtonDown when input.Code is 0 or > 5:
                break;
            case PlayInputKind.KeyDown or PlayInputKind.ButtonDown:
                // Its repeat may come as another virtual key. The one that is down would stay down beside it.
                bool isDown = _down.Contains(key), again = _held.TryGetValue(key, out var before);
                if (isDown && before.Code != input.Code) GoesUp(before);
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
            case PlayInputKind.Wheel or PlayInputKind.WheelSideways:
                HoldModifiers();
                Apply(input);
                break;
            case PlayInputKind.Character:
                Apply(input);
                break;
            // A kind of a later version is counted and left out.
        }
    }

    /// <summary>The events come in their order, so a Shift that is held here was held when this one happened. After a silence it is still up on this PC, and an A would be an a.</summary>
    private void HoldModifiers()
    {
        if (_down.Count == _held.Count) return;
        foreach (var (key, input) in _held)
            if (input.Kind == PlayInputKind.KeyDown && input.Code is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C && _down.Add(key)) Apply(input);
    }

    private void LetGo()
    {
        foreach (int key in _down) GoesUp(_held[key]);
        _down.Clear();
    }

    /// <summary>What goes up is what went down. Otherwise Windows would keep the 8 down when its key comes up as an arrow.</summary>
    private void GoesUp(in PlayInputEvent down) => Apply(down with { Kind = down.Kind == PlayInputKind.ButtonDown ? PlayInputKind.ButtonUp : PlayInputKind.KeyUp });

    private void MoveTo(ReadOnlySpan<byte> place)
    {
        int x = BinaryPrimitives.ReadInt32LittleEndian(place), y = BinaryPrimitives.ReadInt32LittleEndian(place[4..]);
        int right = unchecked(x - _x), down = unchecked(y - _y);
        (_x, _y) = (x, y);
        if (_output == null || right == 0 && down == 0) return;
        try { _output.Move(right, down); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }

    /// <summary>A fault of the program stays here. Otherwise the key after the one it failed at would never go up.</summary>
    private void Apply(in PlayInputEvent input)
    {
        try { _output.Apply(input); }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY input: " + e); }
    }
}
