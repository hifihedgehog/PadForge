using System.Text.Json;
using System.Text.Json.Nodes;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>Where a request to watch another PC stands.</summary>
public enum LinkWatchState
{
    /// <summary>There is no connection with that PC right now. It goes on when there is one.</summary>
    Unlinked,
    /// <summary>That PC's PadForge does not know Remote Play yet.</summary>
    Unsupported,
    /// <summary>The two PCs reach each other through a relay only, and a direct path is looked for.</summary>
    Searching,
    /// <summary>The search has gone on for ten seconds. It goes on.</summary>
    NoPath,
    /// <summary>The request is on its way.</summary>
    Asking,
    /// <summary>The user of that PC is asked.</summary>
    Waiting,
    /// <summary>Allowed. The first picture has not come yet.</summary>
    Starting,
    /// <summary>Pictures come, or would if that PC's screen changed.</summary>
    Watching,
    /// <summary>Nothing has come for a second. After another one it is asked for again, for two minutes.</summary>
    Interrupted,
    /// <summary>It is over. <see cref="LinkWatch.Why"/> says the reason.</summary>
    Ended,
}

/// <summary>Counts of the stream that runs, for a line of statistics.</summary>
/// <param name="RoundTrip">On the media clock, or -1 while it is unknown.</param>
/// <param name="Lost">Packets of the picture that did not come the first time.</param>
/// <param name="Repaired">Those of them that came when they were asked for.</param>
public readonly record struct LinkWatchNumbers(long RoundTrip, long Packets, long Bytes, long Pictures, long Lost, long Repaired, long KeyFramesAsked);

/// <summary>
/// The watching PC's side: asks another PC for its picture, receives picture
/// and sound, sends the reports the other PC steers by, and asks again when
/// the way was lost. It has no thread. Whoever shows the picture calls
/// <see cref="Tick"/>.
/// </summary>
public sealed class LinkWatch : IDisposable
{
    /// <summary>Finds the talks with the PC to watch. False while it is not linked, and null for one that does not know Remote Play.</summary>
    internal delegate bool FindTalks(out LinkTalks talks);

    private const long LookInterval = 100 * MediaClock.Millisecond;
    private const long AskInterval = 2 * MediaClock.Second;
    /// <summary>"waiting", "allowed" or "ended" follow at once when a request was heard.</summary>
    private const long MostUntilAnAnswer = 10 * MediaClock.Second;
    private const long SearchIsLong = 10 * MediaClock.Second;
    /// <summary>The other PC reports every 250 ms, on a still screen too. So a silent second is the way's fault.</summary>
    private const long Quiet = MediaClock.Second;
    private const long Silent = 2 * MediaClock.Second;
    private const long MostUntilTheFirst = 5 * MediaClock.Second;
    /// <summary>The other PC keeps its permission for so long.</summary>
    private const long MostTrouble = 120 * MediaClock.Second;
    private const long ResizeSettles = 500 * MediaClock.Millisecond;
    /// <summary>The other PC may put so many frames of sound in one packet where the network carries little. Four take a quarter of the headers, and
    /// 30 ms more.</summary>
    private const int SoundFrames = 4;
    private const int MostPixels = 16384;

    private readonly FindTalks _find;

    /// <summary>Guards the fields below. The receiver has a lock of its own and calls handlers under it, so nothing of the receiver is called under this one.</summary>
    private readonly object _gate = new();
    private int _width, _height;
    private double _rate;
    private LinkCodec[] _codecs;                                       // null for H.264 alone, which needs no word
    private int _channels = RtpOpus.Channels, _mostRate;
    private bool _resized, _newWish;                                   // the second is said at once
    private long _sayViewAt;
    private Request _request;
    private string _resume;
    private bool _sawAStream;
    private bool _toldUnreachable;
    private long _troubleSince, _searchSince, _nextLook, _nextAsk;      // 0 for none
    private LinkWatchState _between;                                   // the state while no request runs
    private LinkWatchState _state;
    private (string Why, int Seconds)? _end;
    private bool _disposed;

    /// <param name="link">The link server that runs now, or null while none does.</param>
    /// <param name="fingerprint">The linked PC to watch.</param>
    /// <param name="width">The room for the picture, in pixels, cut to what the decoder takes.</param>
    /// <param name="rate">The display's refresh rate in hertz.</param>
    public LinkWatch(Func<LinkServer> link, string fingerprint, int width, int height, double rate)
        : this((out LinkTalks talks) => { talks = null; return link() is { } server && server.TryFindTalks(fingerprint, out talks); }, width, height, rate) { }

    internal LinkWatch(FindTalks find, int width, int height, double rate)
    {
        _find = find;
        Take(width, height, rate);
    }

    private void Take(int width, int height, double rate)
    {
        _width = Math.Clamp(width, 1, MostPixels);
        _height = Math.Clamp(height, 1, MostPixels);
        _rate = double.IsFinite(rate) && rate > 0 ? rate : 0;
    }

    /// <summary>What this PC decodes, its favorite first, each with the largest picture its decoder takes. H.264 alone, of any size, until the
    /// program says more, which it does before the first <see cref="Tick"/>. The other PC takes the first one it can encode. It may be set again,
    /// as by a program whose decoder failed: the other PC hears of it at the next <see cref="Tick"/> and goes on in what is left, with a key
    /// picture. Pictures of the old codec that were on their way still come.</summary>
    public LinkCodec[] Codecs
    {
        get { lock (_gate) return _codecs ?? LinkCodec.H264Alone; }
        set
        {
            var codecs = value?.Select(c => c with { Width = Math.Clamp(c.Width, 1, MostPixels), Height = Math.Clamp(c.Height, 1, MostPixels),
                Rate = Math.Max(c.Rate, 0), Bits = Math.Max(c.Bits, 0) }).DistinctBy(c => c.Codec).ToArray();
            if (codecs is null or { Length: 0 } || codecs.AsSpan().SequenceEqual(LinkCodec.H264Alone)) codecs = null;
            lock (_gate)
            {
                _newWish |= !_codecs.AsSpan().SequenceEqual(codecs);
                _codecs = codecs;
            }
        }
    }

    /// <summary>The most channels that this PC's sound output plays: 8 for 7.1, 6 for 5.1, or 2, which it is until the program says more. The other PC
    /// sends no more than that, and fewer while its own output has fewer or the network carries little. Each packet says what it is
    /// (<see cref="LinkSound.Channels"/>). It may be set again at any time, as when another output is picked. The other PC hears of it at the next
    /// <see cref="Tick"/>, and packets of the old kind that were on their way still come.</summary>
    public int Channels
    {
        get { lock (_gate) return _channels; }
        set
        {
            int channels = SoundLayout.Fit(value);
            lock (_gate)
            {
                _newWish |= channels != _channels;
                _channels = channels;
            }
        }
    }

    /// <summary>The program's own fields of "ask": name, controllers, view. Called for each request. The type, the
    /// resume token and the field "stream" are added here.</summary>
    public Func<JsonObject> Ask;

    /// <summary>One whole picture, in order. Called on the network thread or in <see cref="Tick"/>, so it only puts the picture where the
    /// decoder takes it. A program without room for it says <see cref="NeedKeyFrame"/> right here, because the pictures after it build on it.</summary>
    public Action<LinkPicture> PictureReady;

    /// <summary>10 ms of sound, as they came. Called like <see cref="PictureReady"/>.</summary>
    public Action<LinkSound> SoundReady;

    /// <summary>Each message of the other PC, after this class has read it, for what it does not use itself: displays, view, permissions.</summary>
    public Action<string> MessageArrived;

    /// <summary>The state changed. Called in <see cref="Tick"/>.</summary>
    public Action<LinkWatchState> StateChanged;

    public LinkWatchState State { get { lock (_gate) return _state; } }

    /// <summary>The reason of <see cref="LinkWatchState.Ended"/>: the "why" the other PC said, which may be a word this version does not know,
    /// "lost" when it did not come back within two minutes, or "failed" when nothing it sends can be shown.</summary>
    public string Why { get { lock (_gate) return _end?.Why; } }

    /// <summary>The "seconds" that came with it: how long to wait before asking again, or how long a pause lasts.</summary>
    public int Seconds { get { lock (_gate) return _end?.Seconds ?? 0; } }

    /// <summary>The most pictures a second that the other PC gives, as it said with the last stream it allowed. 120 for a PC that did not say, and 0
    /// before the first stream. A program with a faster display can ask for a whole part of its refresh rate then, with <see cref="Resize"/>.</summary>
    public int MostRate { get { lock (_gate) return _mostRate; } }

    public LinkWatchNumbers Numbers => Current?.Receiver?.Numbers ?? new LinkWatchNumbers(-1, 0, 0, 0, 0, 0, 0);

    /// <summary>This PC's keyboard and mouse, for the stream that runs. Null while none does. Each stream has a new one, so nobody keeps it.</summary>
    public PlayInputSender Input => Current?.Input;

    private Request Current { get { lock (_gate) return _request; } }

    /// <summary>Does what is due: asks, reports, asks for lost packets again, notices a lost way. One thread calls it, every 5 ms while
    /// <see cref="Input"/> is there, else ten times a second. Four times are enough while the user of the other PC is asked, or while that PC
    /// rests and has heard all input. An answer shows in <see cref="State"/> after the next call, so whoever waits for one calls it at once
    /// after <see cref="MessageArrived"/>.</summary>
    /// <param name="now">The media clock's time.</param>
    public void Tick(long now)
    {
        Request request, lost = null;
        LinkTalk talk = null;
        string view = null;
        bool look;
        lock (_gate)
        {
            if (_disposed || _state == LinkWatchState.Ended) return;
            request = _request;
            if (request != null && IsLost(request, now))
            {
                lost = request;
                request = null;
                Trouble(now);
            }
            if (request == null && _troubleSince != 0 && now - _troubleSince > MostTrouble) _end ??= ("lost", 0);
            look = request == null && _end == null && now >= _nextLook;
            if (look) _nextLook = now + LookInterval;
            if (_resized) _sayViewAt = now + ResizeSettles;
            _resized = false;
            if (_newWish || _sayViewAt != 0 && now >= _sayViewAt)
            {
                _newWish = false;
                _sayViewAt = 0;
                talk = request?.Talk;
                view = new JsonObject { ["type"] = "view", ["stream"] = Wish() }.ToJsonString();
            }
        }
        // The other PC hears of a loss, and keeps the permission. "leave" would give it up, and this PC is about to ask again with it.
        lost?.Talk.Lose();
        talk?.Say(view);
        if (look) Look(now);
        request?.Receiver?.Tick(now);
        request?.Input?.Tick(now, request.Receiver.Numbers.RoundTrip);

        LinkWatchState state;
        lock (_gate)
        {
            state = StateAt(now);
            if (_disposed || state == _state) return;
            _state = state;
        }
        StateChanged?.Invoke(state);
    }

    /// <summary>The field "stream" of "view", and of "ask" with the slot besides. Called under the gate.</summary>
    private JsonObject Wish()
    {
        var wish = new JsonObject { ["width"] = _width, ["height"] = _height, ["rate"] = _rate, ["soundFrames"] = SoundFrames };
        if (_channels != RtpOpus.Channels) wish["channels"] = _channels;
        if (_codecs != null) wish["codecs"] = new JsonArray(_codecs.Select(c => (JsonNode)c.Write()).ToArray());
        return wish;
    }

    /// <summary>Called under the gate.</summary>
    private LinkWatchState StateAt(long now)
    {
        if (_end != null) return LinkWatchState.Ended;
        if (_request is not { } r) return _between;
        if (r.Receiver == null) return r.Waits ? LinkWatchState.Waiting : _between;
        if (r.LastCame != 0 && now - r.LastCame > Quiet) return LinkWatchState.Interrupted;
        return r.Shows ? LinkWatchState.Watching : LinkWatchState.Starting;
    }

    /// <summary>Called under the gate.</summary>
    private bool IsLost(Request r, long now)
    {
        if (r.Receiver == null) return !r.Waits && now - r.AskedAt > MostUntilAnAnswer;
        long came = r.LastCame;
        if (came == 0 ? now - r.OpenedAt > MostUntilTheFirst : now - came > Silent) return true;
        // The two minutes begin anew once a stream has really run.
        if (r.Shows || came - r.OpenedAt > MostUntilTheFirst) _troubleSince = 0;
        return r.IsUsedUp;
    }

    /// <summary>The request that ran is over, and the user did not end it. Called under the gate.</summary>
    private void Trouble(long now)
    {
        _request = null;
        _nextLook = 0;
        if (_troubleSince == 0) _troubleSince = now;
        _between = _sawAStream ? LinkWatchState.Interrupted : LinkWatchState.Asking;
    }

    /// <summary>No request runs. Sees what is in the way, and asks when nothing is.</summary>
    private void Look(long now)
    {
        bool linked = _find(out var talks), direct = talks?.Host.IsDirect == true;
        if (!linked || talks == null)
        {
            lock (_gate)
            {
                _searchSince = 0;
                _toldUnreachable = false;
                _between = linked ? LinkWatchState.Unsupported : LinkWatchState.Unlinked;
            }
            return;
        }
        bool offer = false, ask;
        lock (_gate)
        {
            if (direct && !_toldUnreachable)
            {
                _searchSince = 0;
                _between = _sawAStream ? LinkWatchState.Interrupted : LinkWatchState.Asking;
            }
            else
            {
                offer = _searchSince == 0;
                if (offer) _searchSince = now;
                _between = now - _searchSince > SearchIsLong ? LinkWatchState.NoPath : LinkWatchState.Searching;
            }
            ask = direct && now >= _nextAsk;
        }
        // The link offers a way every 15 seconds by itself. The user waits for this one.
        if (offer) talks.Host.OfferPath();
        if (ask) Begin(talks, now);
    }

    private void Begin(LinkTalks talks, long now)
    {
        var ask = Ask?.Invoke() ?? new JsonObject();
        int number = talks.Host.TakeNumber();
        if (number < 0) return;
        var talk = talks.Open();
        if (talk == null) { talks.Host.GiveBack(number); return; }
        var request = new Request(this, talk, number, now);
        if (!talk.Carry(request)) { request.Dispose(); return; }       // the connection went just now
        talk.MessageArrived = json => OnMessage(request, json);
        talk.Closed = _ => OnClosed(request);
        ask["type"] = "ask";
        lock (_gate)
        {
            if (_disposed) talk = null;
            else _request = request;
            _nextAsk = now + AskInterval;
            if (_resume != null) ask["resume"] = _resume;
            var wish = Wish();
            wish["slot"] = number;
            ask["stream"] = wish;
        }
        if (talk == null) request.Talk.End();
        else if (!talk.Say(ask.ToJsonString())) OnClosed(request);     // the connection went before the request was the one that runs
    }

    private void OnMessage(Request request, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var m = document.RootElement;
            switch (Text(m, "type"))
            {
                case "waiting": OnAnswer(request, m, true); break;
                case "allowed":
                    OnAnswer(request, m, false);
                    if (request.Receiver != null) break;               // it says something new about the stream that runs
                    if (LinkTerms.Read(m) is { } terms)
                    {
                        lock (_gate) if (request == _request) _mostRate = terms.Rate;
                        request.Open(terms);
                    }
                    else OnEnded(request, "failed", 0, Leave);         // nothing in it can be shown
                    break;
                case "ended": OnEnded(request, Text(m, "why") ?? "failed", m.TryGetProperty("seconds", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out int n) ? n : 0, null); break;
            }
        }
        catch (JsonException) { }
        MessageArrived?.Invoke(json);
    }

    private const string Leave = "{\"type\":\"leave\"}";

    private static string Text(JsonElement o, string name)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private void OnAnswer(Request request, JsonElement m, bool waits)
    {
        lock (_gate)
        {
            if (request != _request) return;
            _resume = Text(m, "resume") ?? _resume;
            _toldUnreachable = false;
            // Somebody is asked, and has a minute to answer. "allowed" does not take that back: until the stream is open, the request
            // would look like one that nobody answered.
            if (waits) (request.Waits, _troubleSince) = (true, 0);
            else _sawAStream = true;
        }
    }

    private void OnEnded(Request request, string why, int seconds, string last)
    {
        lock (_gate)
        {
            if (request == _request)
            {
                _request = null;
                // The other PC sees no direct way yet. That is for this one to wait for.
                if (why == "unreachable") { _toldUnreachable = true; _nextLook = 0; _between = LinkWatchState.Searching; }
                else _end ??= (why, seconds);
            }
        }
        request.Talk.End(last);
    }

    private void OnClosed(Request request)
    {
        lock (_gate) if (request == _request) Trouble(request.Talk.Host.Now);
    }

    /// <summary>Says something in the talk that runs, as "rest" or a changed "view". False while there is none.</summary>
    public bool Say(string json)
    {
        return Current?.Talk.Say(json) == true;
    }

    /// <summary>The room for the picture has changed, or the refresh rate of the display it is on. The other PC hears of it half a second
    /// after the last change.</summary>
    public void Resize(int width, int height, double rate)
    {
        lock (_gate)
        {
            var before = (_width, _height, _rate);
            Take(width, height, rate);
            _resized |= before != (_width, _height, _rate);
        }
    }

    /// <summary>The decoder has to start anew. No picture comes until the next key frame.</summary>
    public void NeedKeyFrame()
    {
        if (Current is { } request) request.Receiver?.NeedKeyFrame(request.Talk.Host.Now);
    }

    /// <summary>Stops watching and tells the other PC. While no request runs, or one that has no answer yet asks for a session to go on, a
    /// talk of its own says so with the session's token, and the request is void. A PC that finds no direct way would refuse the request
    /// and never read what comes behind it. The talk needs no direct way. One more picture may come while this runs.</summary>
    public void Dispose()
    {
        LinkTalk talk;
        string resume = null;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            talk = _request?.Talk;
            if (_end == null && (_request is null or { Receiver: null, Waits: false })) resume = _resume;
            _request = null;
        }
        if (resume == null) { talk?.End(Leave); return; }
        talk?.Lose();
        if (_find(out var talks)) talks?.Open()?.End(new JsonObject { ["type"] = "leave", ["resume"] = resume }.ToJsonString());
    }

    /// <summary>One "ask" and the stream that came of it. The talk disposes of it at its end, whatever ends it.</summary>
    private sealed class Request(LinkWatch watch, LinkTalk talk, int number, long askedAt) : IDisposable
    {
        private readonly object _gate = new();
        private LinkCarrier _carrier;
        private bool _disposed;
        private long _lastCame;

        public readonly LinkTalk Talk = talk;
        public readonly long AskedAt = askedAt;
        /// <summary>The user of the other PC was asked. It means nothing once there is a <see cref="Receiver"/>.</summary>
        public bool Waits;
        public volatile StreamReceiver Receiver;
        public volatile PlayInputSender Input;
        public long OpenedAt { get; private set; }
        /// <summary>When the last packet came, or 0.</summary>
        public long LastCame => Volatile.Read(ref _lastCame);
        public bool Shows { get; private set; }
        public bool IsUsedUp => _carrier.IsUsedUp;

        /// <summary>Opens the receiving half. The other PC sends nothing before it knows that this has happened.</summary>
        public void Open(LinkTerms terms)
        {
            lock (_gate)
            {
                if (_disposed || Receiver != null) return;
                var host = Talk.Host;
                var carrier = _carrier = new LinkCarrier(host.DataKey, terms.KeySalt(Talk.Number), false, (byte)terms.Slot, host.SendStream);
                var receiver = new StreamReceiver(terms.Plan(), (packet, length) => carrier.Send(packet.AsSpan(0, length)), host.Now)
                {
                    PictureReady = OnPicture,
                    SoundReady = sound => watch.SoundReady?.Invoke(sound),
                };
                var input = new PlayInputSender(packet => carrier.Send(packet));
                OpenedAt = host.Now;
                Receiver = receiver;
                Input = input;
                host.Attach(number, carrier, packet =>
                {
                    long now = host.Now;
                    Volatile.Write(ref _lastCame, now);
                    if (packet[0] == PlayInputWire.Answer) input.OnAnswer(packet);
                    else receiver.OnPacket(packet, now);
                }, true);
            }
        }

        private void OnPicture(LinkPicture picture)
        {
            Shows = true;
            if (watch.PictureReady is { } ready) ready(picture);
            else picture.Dispose();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _carrier?.Close();
            Receiver?.Close();
            Input?.Close();
            Talk.Host.GiveBack(number);
        }
    }
}
