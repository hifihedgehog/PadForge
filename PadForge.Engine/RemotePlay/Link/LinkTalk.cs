using System.Text;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>Why a talk is over.</summary>
public enum LinkTalkEnd
{
    /// <summary>This PC ended it.</summary>
    Ended,
    /// <summary>The other PC's end is gone, as when a browser's page was closed. After a last word it comes too, unless this
    /// PC has ended the talk by then. Or that PC went silent: a message was not heard for five seconds, or nothing of its
    /// half of the stream came for two.</summary>
    Lost,
    /// <summary>The connection that carried it is gone: dropped, replaced by a new one, or revoked.</summary>
    Disconnected,
}

/// <summary>
/// One request to watch, from "ask" to its end, between two linked PCs. Both
/// ends have one of these. It carries JSON text and does not judge it.
///
/// <para>The messages arrive in order and once each, whatever the network
/// loses. The handlers are called one after the other on a thread of the
/// pool. A talk lives on one connection and ends with it.</para>
/// </summary>
public sealed class LinkTalk
{
    /// <summary>One message goes out so often, <see cref="Again"/> apart. Then the other PC counts as gone.</summary>
    internal const int Sends = 10;
    /// <summary>In a talk that was ended, a message goes out for 20 seconds, and so does the end behind it. A connection that carries
    /// nothing is dropped after 15 to 18 (LinkServer.IdleDropTicks). So the other PC hears of the end, or its side goes with the
    /// connection. With five seconds, a way that was dead for ten would leave the talk standing there.</summary>
    internal const int EndSends = 40;
    internal static readonly TimeSpan Again = TimeSpan.FromMilliseconds(500);
    internal const int MostWaiting = 32;

    private readonly LinkTalks _talks;
    internal readonly UInt128 Number;

    // Everything below is guarded by the gate of the connection's talks.
    private uint _handled;                                             // the number of the last message whose handler has returned
    private bool _handling;                                            // the one after it is with its handler
    private byte[][] _pieces;                                          // what came of the one after it, when that comes in pieces
    private readonly Queue<(byte[] Text, Action Heard)> _waiting = new();
    private byte[] _onItsWay;                                          // number _said, sent and not heard yet
    private Action _whenHeard;
    private uint _said;
    private int _sends;
    private ITimer _timer;
    private bool _ended;                                               // this PC ended it or gave it up, and may still be saying so
    private bool _saysGone;                                            // that is what is on its way, behind every message
    private bool _gone;                                                // the other PC's end is gone
    private bool _over;                                                // nothing goes out any more
    private IDisposable _stream;
    private readonly Queue<Action> _calls = new();
    private bool _calling;
    private LinkTalkInput _inputWay;
    private ITimer _inputTimer;

    private readonly PlayInputReceiver _input = new();                 // it has a lock of its own

    internal LinkTalk(LinkTalks talks, UInt128 number)
    {
        _talks = talks;
        Number = number;
    }

    internal ILinkHost Host => _talks.Host;

    /// <summary>It only waits for its end to be heard. Read under the gate.</summary>
    internal bool IsEnding => _ended;

    /// <summary>The other PC, by the fingerprint it was linked with.</summary>
    public string PeerFingerprint => Host.PeerFingerprint;

    /// <summary>Whether the two PCs reach each other without a relay right now. A stream needs that, and the talk does not.</summary>
    public bool IsDirect => Host.IsDirect;

    /// <summary>One message of the other PC. That PC is told it was heard when this returns, so a handler makes ready
    /// what the message asks for and leaves a question to the user to somebody else.</summary>
    public Action<string> MessageArrived;

    /// <summary>The talk is over. Called once, after everything else, whoever ended it.</summary>
    public Action<LinkTalkEnd> Closed;

    /// <summary>Takes the touch, the mouse and the keyboard of somebody who watches through the other PC, as a browser on its page
    /// does. That is a talk without a stream. One with a stream has <see cref="LinkStream.Input"/>. Null until the user has allowed
    /// it, and then they meet nothing. What is held goes up when this changes and when the talk ends, and after that nothing comes
    /// to the old one.</summary>
    public IPlayInputOutput Input { get => _input.Output; set => _input.Output = value; }

    /// <summary>The other end of that way, on the PC that somebody watches through: what is put in here comes out of
    /// <see cref="Input"/> over there. It takes calls from any thread and never makes them wait. Nothing needs to be repeated for it
    /// while something is held. <see cref="PlayInputKind.ReleaseAll"/> ends what is held at once, and what waits behind a text with it.
    /// So does the other PC when nobody takes the input there, also when somebody does again by the time it is heard. Of a text
    /// 32,768 units may wait, and it loses its end beyond that. It ends with the talk, and then it takes everything and does nothing.</summary>
    public IPlayInputOutput InputWay
    {
        get
        {
            lock (_talks.Gate)
            {
                _inputWay ??= new LinkTalkInput(this);
                if (_ended || _over) _inputWay.Close();
                return _inputWay;
            }
        }
    }

    /// <summary>Says one message. False when the talk is over, when 32 messages wait, or when it is over 32 KB of UTF-8.</summary>
    /// <param name="heard">Called when the other PC's handler has returned, unless the talk is over by then.</param>
    public bool Say(string json, Action heard = null)
    {
        byte[] text = Encoding.UTF8.GetBytes(json), first;
        if (text.Length > LinkTalks.LongestMessage) return false;
        lock (_talks.Gate)
        {
            if (_ended || _gone || _over || _waiting.Count >= MostWaiting) return false;
            _waiting.Enqueue((text, heard));
            first = Next();
        }
        if (first != null) _talks.Send(first);
        return true;
    }

    /// <summary>
    /// Ends the talk and its stream at once. As with a socket, what was said
    /// before still arrives. Behind it the other PC hears that this end is
    /// gone, and closes its own (<see cref="LinkTalkEnd.Lost"/>) unless it
    /// has done so by then. Input that waits in <see cref="InputWay"/> is
    /// dropped. What was held is up when this returns, also when another
    /// thread has ended the talk just before.
    /// </summary>
    /// <param name="last">One last message.</param>
    public void End(string last = null)
    {
        byte[] text = last == null ? null : Encoding.UTF8.GetBytes(last);
        if (text?.Length > LinkTalks.LongestMessage) throw new ArgumentException("A message has 32 KB at most.", nameof(last));
        Leave(LinkTalkEnd.Ended, text);
    }

    /// <summary>Gives the talk up, because the other PC has gone silent. It is told all the same: it may hear without being
    /// heard, and would keep its side of the talk for as long as the connection lives. What was said before is void.</summary>
    internal void Lose() => Leave(LinkTalkEnd.Lost, null);

    private void Leave(LinkTalkEnd why, byte[] last)
    {
        byte[] next = null;
        bool isFirst;
        lock (_talks.Gate)
        {
            isFirst = !_ended && !_over;
            if (isFirst)
            {
                _ended = true;
                if (why == LinkTalkEnd.Lost) Forget();
                if (last != null) _waiting.Enqueue((last, null));
                if (_gone) Stop();                                     // nobody is there to hear it
                else next = Next();
            }
        }
        LetGo();
        if (!isFirst) return;
        TellClosed(why);
        if (next != null) _talks.Send(next);
    }

    /// <summary>Ends the stream and the input. When this returns, everything that was held is up, whichever thread was first.</summary>
    private void LetGo()
    {
        IDisposable stream;
        LinkTalkInput way;
        lock (_talks.Gate)
        {
            _inputTimer?.Dispose();
            _inputTimer = null;
            (stream, way) = (_stream, _inputWay);
        }
        stream?.Dispose();
        way?.Close();
        _input.Close();
    }

    /// <summary>Each beat sets the next one. So an output that takes its time holds one thread, and not one more every 100 ms.</summary>
    private void OnInputBeat()
    {
        _input.Tick(Host.Now);
        lock (_talks.Gate) _inputTimer?.Change(PlayInputReceiver.Beat, Timeout.InfiniteTimeSpan);
    }

    /// <summary>One packet of the way for touch, mouse and keyboard, or the answer to one. On the network thread.</summary>
    internal void OnInput(ReadOnlySpan<byte> packet)
    {
        if (packet.Length == 0) return;
        lock (_talks.Gate)
        {
            if (_ended || _over) return;
            if (packet[0] == PlayInputWire.Message) _inputTimer ??= Host.Timers.CreateTimer(_ => OnInputBeat(), null, PlayInputReceiver.Beat, Timeout.InfiniteTimeSpan);
        }
        if (packet[0] == PlayInputWire.Answer) Volatile.Read(ref _inputWay)?.OnAnswer(packet);
        else if (packet[0] == PlayInputWire.Message)
        {
            Span<byte> answer = stackalloc byte[PlayInputWire.AnswerSize];
            if (_input.OnMessage(packet, Host.Now, answer)) Host.SendTalk(LinkTalks.WriteInput(Number, answer));
        }
    }

    /// <summary>The streaming PC's half of a stream, for the number the watching PC named in "ask". Null when the talk is
    /// over, had a stream before, or no number is free. It ends with the talk.</summary>
    public LinkStream OpenStream(int slot)
    {
        if (slot is < 0 or > 255) return null;
        var stream = LinkStream.Open(this, (byte)slot);
        if (stream == null || Carry(stream)) return stream;
        stream.Dispose();
        return null;
    }

    /// <summary>Ties a stream to the talk, whose end disposes of it. False when the talk is over or had one before.
    /// The watching PC opens one stream for each talk and no more.</summary>
    internal bool Carry(IDisposable stream)
    {
        lock (_talks.Gate)
        {
            if (_ended || _over || _stream != null) return false;
            _stream = stream;
            return true;
        }
    }

    /// <summary>The connection or the other PC's end is gone, so nothing more is said. Does nothing when the talk was over.</summary>
    internal void Finish(LinkTalkEnd why)
    {
        bool told;
        lock (_talks.Gate)
        {
            told = _ended || _over;
            if (!_over) Stop();
        }
        LetGo();
        if (!told) TellClosed(why);
    }

    private void TellClosed(LinkTalkEnd why) { lock (_talks.Gate) Post(() => Closed?.Invoke(why)); }

    /// <summary>Takes a message of this talk. True when it is answered at once. Called under the gate.</summary>
    internal bool OnMessage(uint n, byte[] m)
    {
        if (n <= _handled) return true;                                // the answer got lost
        // With its handler, or ahead of one that got lost. It comes again.
        if (_handling || n != _handled + 1) return false;
        _handling = true;
        _pieces = null;
        Post(() => Handle(n, m));
        return false;
    }

    /// <summary>Takes a piece of a message of this talk, and the message when none is missing. True when it is answered at once.
    /// Called under the gate.</summary>
    internal bool OnPiece(uint n, byte[] piece)
    {
        int i = piece[LinkTalks.Header], count = piece[LinkTalks.Header + 1];
        if (n <= _handled) return i == count - 1;                      // the answer got lost. One is enough for all pieces.
        if (_handling || n != _handled + 1) return false;
        if (_pieces?.Length != count) _pieces = new byte[count][];
        _pieces[i] = piece;
        if (Array.IndexOf(_pieces, null) >= 0) return false;
        byte[] whole = LinkTalks.Join(_pieces);
        _pieces = null;
        return whole != null && OnMessage(n, whole);
    }

    /// <summary>The other PC's end is gone, and hears nothing any more. What came before is handled first. Called under the gate.</summary>
    internal void OnGone()
    {
        if (_gone) return;                                             // one call waits already
        _gone = true;
        if (_ended) Stop();
        else Post(() => { if (IsOpen) Finish(LinkTalkEnd.Lost); });
    }

    private void Handle(uint n, byte[] m)
    {
        bool ended;
        lock (_talks.Gate) ended = _ended;
        try
        {
            if (!ended) MessageArrived?.Invoke(Encoding.UTF8.GetString(m, LinkTalks.Header, m.Length - LinkTalks.Header));
        }
        finally
        {
            lock (_talks.Gate)
            {
                _handled = n;
                _handling = false;
            }
            _talks.SayHeard(Number, n);
        }
    }

    internal void OnHeard(uint n)
    {
        byte[] next;
        lock (_talks.Gate)
        {
            if (_over || _onItsWay == null || n != _said) return;
            _onItsWay = null;
            _timer.Dispose();
            _timer = null;
            if (_whenHeard is { } heard) Post(() => { if (IsOpen) heard(); });
            next = Next();
        }
        if (next != null) _talks.Send(next);
    }

    private bool IsOpen { get { lock (_talks.Gate) return !_ended && !_over; } }

    /// <summary>What goes out next, when nothing is on its way: a message, and behind the last one of a talk that was ended, that
    /// this end is gone. Once that was heard, the talk is over. Called under the gate, and sent outside of it.</summary>
    private byte[] Next()
    {
        if (_onItsWay != null) return null;
        if (_waiting.TryDequeue(out var message)) return Begin(LinkTalks.WriteMessage(Number, ++_said, message.Text), message.Heard);
        if (!_ended) return null;
        bool isKnown = _said != 0 || _handling || _handled != 0;       // else the other PC never heard of this talk
        if (isKnown && !_saysGone)
        {
            _saysGone = true;
            return Begin(LinkTalks.WriteGone(Number, ++_said), null);
        }
        Stop();
        return null;
    }

    private byte[] Begin(byte[] m, Action heard)
    {
        uint n = _said;
        _onItsWay = m;
        _whenHeard = heard;
        _sends = 1;
        _timer = Host.Timers.CreateTimer(_ => SendAgain(n), null, Again, Timeout.InfiniteTimeSpan);
        return m;
    }

    private void SendAgain(uint n)
    {
        try
        {
            byte[] next = null;
            bool lost = false;
            lock (_talks.Gate)
            {
                if (_over || _onItsWay == null || n != _said) return;
                if (_sends < (_ended ? EndSends : Sends))
                {
                    _sends++;
                    next = _onItsWay;
                    _timer.Change(Again, Timeout.InfiniteTimeSpan);
                }
                else if (!_ended) lost = true;
                else                                                   // a long message can fail where the short end gets through
                {
                    Forget();
                    next = Next();
                }
            }
            if (next != null) _talks.Send(next);
            if (lost) Lose();
        }
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY talk: " + e); }
    }

    /// <summary>What was said is not said again, and what waited is dropped. Called under the gate.</summary>
    private void Forget()
    {
        _timer?.Dispose();
        _timer = null;
        _onItsWay = null;
        _waiting.Clear();
    }

    /// <summary>Nothing goes out any more. Called under the gate.</summary>
    private void Stop()
    {
        _over = true;
        Forget();
        _talks.OnOver(Number);
    }

    /// <summary>Has a handler called, behind the ones that wait already. Called under the gate.</summary>
    internal void Post(Action call)
    {
        _calls.Enqueue(call);
        if (_calling) return;
        _calling = true;
        Host.OnPool(Call);
    }

    private void Call()
    {
        while (true)
        {
            Action call;
            lock (_talks.Gate)
                if (!_calls.TryDequeue(out call)) { _calling = false; return; }
            try { call(); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY talk: " + e); }
        }
    }
}
