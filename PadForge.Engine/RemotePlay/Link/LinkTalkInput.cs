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
    /// <summary>A phone's keyboard gives a word or a whole text at once. It goes in parts of this size, each when the last one was
    /// heard. At 63 events that nobody has heard the capture would be over, and the text cut off.</summary>
    private const int MostOnTheWay = 32;
    private const int MostText = 16384;

    private readonly ILinkHost _host;
    private readonly PlayInputSender _sender;
    private readonly ITimer _timer;

    private readonly object _gate = new();
    /// <summary>What waits behind a text, in its order.</summary>
    private readonly Queue<Func<bool>> _later = new();
    private int _x, _y;                                                // the mouse's motion so far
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
        (_x, _y) = (unchecked(_x + x), unchecked(_y + y));
        _sender.Motion(_x, _y, _host.Now);
        return true;
    });

    public void Point(int x, int y) => Do(() =>
    {
        _sender.Point(x, y, _host.Now);
        return true;
    });

    public void Touch(ReadOnlySpan<PlayTouch> touches)
    {
        var said = touches.ToArray();
        Do(() => _sender.Touch(said, _host.Now));
    }

    public void Apply(in PlayInputEvent input)
    {
        var said = input;
        Do(() => _sender.Event(said, _x, _y, _host.Now), said.Kind == PlayInputKind.Character);
    }

    private void Do(Func<bool> call, bool isText = false)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (_later.Count == 0 && !(isText && _sender.Unheard >= MostOnTheWay)) call();
            else if (!isText || _later.Count < MostText) _later.Enqueue(call);
            if (_runs) return;
            _runs = true;
            _timer.Change(Beat, Timeout.InfiniteTimeSpan);
        }
    }

    internal void OnAnswer(ReadOnlySpan<byte> packet)
    {
        _sender.OnAnswer(packet);
        lock (_gate) More();
    }

    /// <summary>Called under the gate.</summary>
    private void More()
    {
        while (!_closed && _sender.Unheard < MostOnTheWay && _later.TryDequeue(out var call))
            if (!call()) _later.Clear();                               // nobody hears, and what was held is let go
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
