namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// The way for the touch, the mouse and the keyboard of somebody who watches
/// another PC through this one, as a browser on this PC's page does. The
/// picture goes past this PC and has no stream here, so the packets of
/// <see cref="PlayInputWire"/> go in the talk. Each is sent once and the next
/// one makes up for it, where a message of the talk waits until the one
/// before it was heard.
/// </summary>
internal sealed class LinkTalkInput : IPlayInputOutput
{
    /// <summary>What <see cref="PlayInputSender.Tick"/> asks for.</summary>
    private static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(5);
    /// <summary>A phone's keyboard gives a word or a whole text at once. It goes in parts of this size, one message for each, when
    /// everything before it was heard. At 63 events that nobody has heard the capture would be over, and the text cut off.</summary>
    private const int MostOnTheWay = 32;
    /// <summary>So much waits behind a text at most. A text finds no room in the last third, and loses its end there. When other calls
    /// have filled that too, the capture is over.</summary>
    private const int MostWaiting = 49152, MostText = 32768;

    private readonly ILinkHost _host;
    private readonly PlayInputSender _sender;
    private readonly ITimer _timer;

    private readonly object _gate = new();
    /// <summary>What waits behind a text, in its order. A call is true when the next one belongs to it.</summary>
    private readonly Queue<Func<bool>> _later = new();
    private int _x, _y;                                                // the mouse's motion so far
    private bool _isCut;                                               // the rest of the text is dropped, or it would have a hole
    private bool _goesOn;                                              // what waits did so before the last answer came
    private bool _runs, _closed;

    internal LinkTalkInput(LinkTalk talk)
    {
        _host = talk.Host;
        // A send of the session can wait for a rumble write, and the network thread needs the sender's lock for the answers.
        _sender = new PlayInputSender(packet =>
        {
            var m = LinkTalks.WriteInput(talk.Number, packet);
            _host.OnPool(() => _host.SendTalk(m));
        });
        _sender.Motion(0, 0, _host.Now);
        _timer = _host.Timers.CreateTimer(_ => OnBeat(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Move(int x, int y) => Do(() =>
    {
        _sender.Motion(_x, _y, _host.Now);                             // the first call of a capture says where the totals stand
        (_x, _y) = (unchecked(_x + x), unchecked(_y + y));
        _sender.Motion(_x, _y, _host.Now);
        return false;
    });

    public void Point(int x, int y) => Do(() =>
    {
        _sender.Point(x, y, _host.Now);
        return false;
    });

    public void Touch(ReadOnlySpan<PlayTouch> touches)
    {
        var said = touches.ToArray();
        Do(() =>
        {
            _sender.Touch(said, _host.Now);
            return false;
        });
    }

    public void Apply(in PlayInputEvent input)
    {
        var said = input;
        if (said.Kind == PlayInputKind.ReleaseAll) { End(); return; }
        bool isText = said.Kind == PlayInputKind.Character, isHalf = isText && char.IsHighSurrogate((char)said.Code);
        Do(() =>
        {
            _sender.Event(said, _x, _y, _host.Now);
            return isHalf;
        }, isText, isHalf);
    }

    /// <summary>The capture is over at once. What waits is dropped, and what is held goes up.</summary>
    private void End()
    {
        lock (_gate)
        {
            if (_closed) return;
            _later.Clear();
            _sender.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0), _x, _y, _host.Now);
            Run();
        }
    }

    private void Do(Func<bool> call, bool isText = false, bool isHalf = false)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (_later.Count == 0) _isCut = _goesOn = false;
            if (isText && (_isCut |= _later.Count >= (isHalf ? MostText - 1 : MostText))) return;
            if (_later.Count >= MostWaiting) End();
            else if (_later.Count > 0 || isText && _sender.Unheard > 0) _later.Enqueue(call);
            else call();
            Run();
        }
    }

    /// <summary>Called under the gate.</summary>
    private void Run()
    {
        if (_runs) return;
        _runs = true;
        _timer.Change(Beat, Timeout.InfiniteTimeSpan);
    }

    internal void OnAnswer(ReadOnlySpan<byte> packet)
    {
        lock (_gate)
        {
            // Nobody takes it, and what waits must not come out when somebody does. The ups of what is held may be a part of that.
            if (_sender.OnAnswer(packet, alsoNotTaken: true, _goesOn) && _later.Count > 0) End();
            More();
        }
    }

    /// <summary>Called under the gate.</summary>
    private void More()
    {
        if (_closed || _later.Count == 0 || _sender.Unheard > 0) return;
        _sender.Together(() =>
        {
            bool isHalf = false;                                       // no end comes between the two units of one character
            while (_sender.Unheard < MostOnTheWay + (isHalf ? 1 : 0) && _later.TryDequeue(out var call)) isHalf = call();
        }, _host.Now);
        _goesOn = _later.Count > 0;
    }

    private void OnBeat()
    {
        _sender.Tick(_host.Now);
        lock (_gate)
        {
            More();
            _runs = !_closed && (_later.Count > 0 || !_sender.IsIdle);
            if (_runs) _timer.Change(Beat, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Nothing is sent once this has returned, but for what is with the pool.</summary>
    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _later.Clear();
            _sender.Close();
            _timer.Dispose();
        }
    }
}
