using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.Automation.Web;

namespace PadForge.Services.RemotePlay
{
    /// <summary>Where a device's request to watch stands.</summary>
    internal enum RemotePlayState
    {
        /// <summary>The card on this PC asks the user.</summary>
        Waiting,

        /// <summary>It may watch, and is connected.</summary>
        Allowed,

        /// <summary>It may watch, and its connection dropped. It has
        /// <see cref="RemotePlaySessions.Grace"/> to come back.</summary>
        Interrupted,
    }

    /// <summary>Why a request or a picture ended.</summary>
    internal enum RemotePlayEnd
    {
        /// <summary>The user said no.</summary>
        Refused,

        /// <summary>Nobody answered the card.</summary>
        NoAnswer,

        /// <summary>The device's permission is Never.</summary>
        Blocked,

        /// <summary>It asked again too soon after a no.</summary>
        TooSoon,

        /// <summary>The user paused Remote Play.</summary>
        Paused,

        /// <summary><see cref="RemotePlaySessions.MostWatching"/> devices
        /// watch already.</summary>
        Full,

        /// <summary><see cref="RemotePlaySessions.MostQuestions"/> cards wait
        /// already.</summary>
        Busy,

        /// <summary>The user stopped it on this PC.</summary>
        Stopped,

        /// <summary>The device stopped it.</summary>
        Left,

        /// <summary>The connection did not come back in time.</summary>
        Lost,

        /// <summary>The same device opened the picture in another
        /// page.</summary>
        Replaced,

        /// <summary>Remote Play is off.</summary>
        Off,

        /// <summary>This PC could not send the picture. A missing encoder is
        /// one cause of several: another program on the port, a connection
        /// that could not be secured and a display that gives nothing end the
        /// same way.</summary>
        Failed,

        /// <summary>The picture does not reach the device: a firewall holds it
        /// back, or the device is on another network.</summary>
        Unreachable,

        /// <summary>This PC has no display.</summary>
        NoScreen,
    }

    /// <summary>What a device brings when it asks.</summary>
    /// <param name="Name">What it calls itself.</param>
    /// <param name="Address">The address it asks from, or a linked PC's
    /// name.</param>
    /// <param name="Key">The key in a browser's cookie, or null over plain
    /// HTTP.</param>
    /// <param name="Peer">A linked PC's fingerprint, or null.</param>
    /// <param name="Resume">The token of a session that dropped, or
    /// null.</param>
    /// <param name="Pad">The name a page with no key gives its pad, or
    /// null.</param>
    /// <param name="View">What a page with no key picked, or null.</param>
    /// <param name="Viewer">Which place at a linked PC asks, or null. A PC
    /// with a television and a phone has two, and each has a picture of its
    /// own. That PC keeps what each of them picked, so nothing of it is kept
    /// here.</param>
    /// <param name="Plain">Whether it comes by the plain address, past its
    /// access code.</param>
    /// <param name="Controllers">Whether its controllers play here. A linked
    /// PC can say that they do not.</param>
    internal sealed record RemotePlayAsk(string Name, string Address, string Key = null, string Peer = null,
        string Resume = null, string Pad = null, RemotePlayView View = null, string Viewer = null, bool Plain = false, bool Controllers = true);

    /// <summary>The answer to a browser's offer.</summary>
    /// <param name="Turn">The offer's own number. A page that has made another
    /// one since drops the answer.</param>
    internal sealed record RemotePlayAnswer(int Turn, string Sdp);

    /// <summary>This PC's pointer, as a device hears of it.</summary>
    /// <param name="Shown">False while a program hides it.</param>
    /// <param name="At">Its place in the device's picture, from 0 to 65535 each
    /// way, or null while it is not there.</param>
    internal readonly record struct RemotePlayPointer(bool Shown, (int X, int Y)? At);

    /// <summary>One thing a device is told: it waits, it may watch, how its
    /// connection is made, that the picture stands still, where the pointer is,
    /// that this PC let go of what it held or has other displays now, or that it
    /// ended and why.</summary>
    /// <param name="Left">How long a card still waits, how long to wait
    /// before asking again, or how long a pause lasts.</param>
    /// <param name="Resume">The token that brings its session, or its card,
    /// back after a drop.</param>
    /// <param name="Pad">What names its pad, or null while it may not have
    /// one.</param>
    /// <param name="View">What it picked, as this PC holds it.</param>
    /// <param name="Held">Whether Windows keeps the desktop to itself now, for
    /// a security prompt or the lock screen. Null says nothing about
    /// it.</param>
    /// <param name="Input">Whether it may control this PC. Null says nothing
    /// about it.</param>
    /// <param name="Pointer">This PC's pointer. Null says nothing about
    /// it.</param>
    /// <param name="Kept">Whether this PC keeps the device in its
    /// list.</param>
    /// <param name="Released">This PC heard nothing of the device for a second
    /// and let go of all that it held.</param>
    /// <param name="Displays">This PC's displays, which are not those that the
    /// device knows. Null says nothing about them.</param>
    internal sealed record RemotePlayNews(RemotePlayState? State, RemotePlayEnd? End, TimeSpan Left,
        string Resume = null, string Pad = null, RemotePlayView View = null, RemotePlayAnswer Answer = null, bool? Held = null, bool? Input = null,
        RemotePlayPointer? Pointer = null, bool Kept = false, bool Released = false, IReadOnlyList<RemotePlayDisplay> Displays = null);

    /// <summary>One connection of a device. The news comes in the order it
    /// happened, and the last of it says how it ended.</summary>
    internal sealed class RemotePlayLine
    {
        private readonly Channel<RemotePlayNews> _news =
            Channel.CreateUnbounded<RemotePlayNews>(new UnboundedChannelOptions { SingleReader = true });
        private bool _held, _hidden;
        /// <summary>The last news of the pointer, while nobody has read it. It
        /// waits where the first unread one stands.</summary>
        private RemotePlayNews _pointer;
        /// <summary>The displays that the device was told. Two displays' threads can
        /// see a change at once, and under this lock the newest list is told last.
        /// No other lock is taken while it is held.</summary>
        private IReadOnlyList<RemotePlayDisplay> _displays = [];
        private readonly object _displaysGate = new();

        internal RemotePlayLine() => News = new Reader(this);

        internal ChannelReader<RemotePlayNews> News { get; }

        /// <summary>The session this connection serves, or null for one that
        /// was refused at once.</summary>
        internal RemotePlaySession Session { get; init; }

        /// <summary>Nobody looks at the page on this connection now. Changed
        /// under the lock its sessions change under.</summary>
        internal bool Resting { get; set; }

        /// <summary>Tells the device where its session stands. Called under
        /// the lock its sessions change under.</summary>
        internal void Tell(TimeSpan left = default)
            => _news.Writer.TryWrite(new RemotePlayNews(Session.State, null, left, Session.Resume,
                Session.MayHavePad ? Session.Pad : null, Session.View.Clone(), Input: Session.Input, Kept: Session.DeviceId != null));

        internal void Tell(RemotePlayAnswer answer) => _news.Writer.TryWrite(new RemotePlayNews(null, null, default, Answer: answer));

        /// <summary>Says once that Windows keeps the desktop to itself, and
        /// once that it no longer does.</summary>
        internal void Tell(bool held)
        {
            if (held == _held) return;
            _held = held;
            _news.Writer.TryWrite(new RemotePlayNews(null, null, default, Held: held));
        }

        /// <summary>Says whether this PC shows its pointer: when the device
        /// asks, and once for each change. Until it hears otherwise a device
        /// takes the pointer for shown. One that nobody has read yet gives way to
        /// the next, since a device may ask on and on and read
        /// nothing.</summary>
        internal void Tell(RemotePlayPointer pointer, bool asked)
        {
            if (!asked && pointer.Shown != _hidden) return;
            _hidden = !pointer.Shown;
            var news = new RemotePlayNews(null, null, default, Pointer: pointer);
            if (Interlocked.Exchange(ref _pointer, news) == null) _news.Writer.TryWrite(news);
        }

        /// <summary>Says that the user lets the device control this PC, or no
        /// longer.</summary>
        internal void TellInput(bool on) => _news.Writer.TryWrite(new RemotePlayNews(null, null, default, Input: on));

        /// <summary>Says that this PC let go of what the device held, because it
        /// fell silent.</summary>
        internal void TellReleased() => _news.Writer.TryWrite(new RemotePlayNews(null, null, default, Released: true));

        /// <summary>This PC's displays now, for the word that the device may
        /// watch.</summary>
        internal IReadOnlyList<RemotePlayDisplay> FirstDisplays(Func<IReadOnlyList<RemotePlayDisplay>> displays)
        {
            lock (_displaysGate) return _displays = displays();
        }

        /// <summary>Says what displays this PC has, when they are not those that the
        /// device knows.</summary>
        internal void TellDisplays(Func<IReadOnlyList<RemotePlayDisplay>> displays)
        {
            lock (_displaysGate)
            {
                var now = displays();
                if (now.SequenceEqual(_displays)) return;
                _displays = now;
                _news.Writer.TryWrite(new RemotePlayNews(null, null, default, Displays: now));
            }
        }

        internal void Tell(RemotePlayEnd end, TimeSpan left = default)
        {
            _news.Writer.TryWrite(new RemotePlayNews(null, end, left));
            _news.Writer.TryComplete();
        }

        internal void Close() => _news.Writer.TryComplete();

        /// <summary>Reads the news in their order. Where the first unread one of
        /// the pointer stands, it gives the last.</summary>
        private sealed class Reader(RemotePlayLine line) : ChannelReader<RemotePlayNews>
        {
            private readonly ChannelReader<RemotePlayNews> _news = line._news.Reader;

            public override Task Completion => _news.Completion;
            public override bool TryPeek(out RemotePlayNews news) => _news.TryPeek(out news);
            public override ValueTask<bool> WaitToReadAsync(CancellationToken over = default) => _news.WaitToReadAsync(over);

            public override bool TryRead(out RemotePlayNews news)
            {
                if (!_news.TryRead(out news)) return false;
                if (news.Pointer != null) news = Interlocked.Exchange(ref line._pointer, null);
                return true;
            }
        }
    }

    /// <summary>One device's request and, once allowed, its picture. It
    /// outlives a connection that drops. Changed under the lock of its
    /// <see cref="RemotePlaySessions"/> only.</summary>
    internal sealed class RemotePlaySession
    {
        internal int Id { get; init; }

        /// <summary>Which device this is: its key's hash, its fingerprint, or
        /// its address and the name its page gave its pad when it has
        /// neither.</summary>
        internal string Who { get; init; }
        internal string Key { get; init; }
        internal string Peer { get; init; }

        /// <summary>It came by the plain address.</summary>
        internal bool Plain { get; init; }

        /// <summary>The place at a linked PC that keeps its own picks, or
        /// null.</summary>
        internal string Viewer { get; init; }

        internal string Name { get; set; }
        internal string Address { get; set; }

        /// <summary>The kept device, or null while none is kept.</summary>
        internal string DeviceId { get; set; }

        /// <summary>What names its pad. Each place at a linked PC has one of
        /// its own.</summary>
        internal string Pad { get; set; }

        /// <summary>A device kept from an earlier answer has its pad while
        /// its card waits, unless the last answer was a no. A new one gets it
        /// with the picture.</summary>
        internal bool MayHavePad => State != RemotePlayState.Waiting || DeviceId != null && !PadShut;

        /// <summary>The user said no to its device since the last
        /// yes.</summary>
        internal bool PadShut { get; init; }

        /// <summary>Whether its controllers play here, as it last
        /// said.</summary>
        internal bool Controllers { get; set; }

        /// <summary>Whether it may also control this PC, with touch, mouse and
        /// keyboard. While its card waits, what the card
        /// proposes.</summary>
        internal bool Input { get; set; }
        internal RemotePlayView View { get; set; }

        internal RemotePlayState State { get; set; }
        internal RemotePlayLine Line { get; set; }

        /// <summary>What goes to the device, or null before its first
        /// connection. It outlives a line that drops: the device goes on
        /// watching while its page comes back.</summary>
        internal IRemotePlayStream Stream { get; set; }

        /// <summary>Marks what the device does on this PC, on each connection it
        /// has. So the user's word also reaches the text that came over an earlier
        /// one.</summary>
        internal OutputCause Cause { get; } = RemotePlayInput.NewCause();

        /// <summary>The token that brings the session, or its card, back after
        /// a drop. The page holds it while it is open.</summary>
        internal string Resume { get; init; }

        internal DateTimeOffset Asked { get; init; }
        internal DateTimeOffset? Started { get; set; }

        /// <summary>When the card's time is over, as
        /// <see cref="RemotePlaySessions"/> counts.</summary>
        internal TimeSpan QuestionEnds { get; init; }

        /// <summary>When the clock acts next, or null.</summary>
        internal TimeSpan? Due { get; set; }
        internal ITimer Clock { get; set; }
    }

    /// <summary>One connection of a device's pad. It lives on its own: a pad
    /// works before the picture starts and after the device stops
    /// it.</summary>
    internal sealed class RemotePlayPad
    {
        private readonly CancellationTokenSource _ended = new();

        internal string Id { get; init; }
        internal string Name { get; init; }

        /// <summary>Canceled when the user stops, refuses, pauses or removes
        /// its device, or turns Remote Play off.</summary>
        internal CancellationToken Ended => _ended.Token;

        /// <summary>What ends with the token runs on the pool, so this can be
        /// called under a lock.</summary>
        internal void End() => _ = _ended.CancelAsync();
    }

    /// <summary>A session as the interface lists it. A linked PC has its
    /// fingerprint, and its name in the list of paired PCs for an
    /// address.</summary>
    /// <param name="Pad">What names its page's pad.</param>
    /// <param name="Controllers">Whether its controllers play here.</param>
    /// <param name="Input">Whether it may control this PC, or what its card
    /// proposes.</param>
    internal sealed record RemotePlayEntry(int Id, string DeviceId, string Name, string Address, RemotePlayState State,
        bool CanRemember, DateTimeOffset Asked, DateTimeOffset QuestionEnds, DateTimeOffset? Started, string Peer = null,
        string Pad = null, bool Controllers = true, bool Input = false);

    /// <summary>
    /// Who watches this PC, who waits for the user's answer, and whether
    /// Remote Play is paused. Every way in goes through <see cref="Ask"/>:
    /// a browser's page and a linked PC alike.
    ///
    /// <para>A device the user has not decided for puts one card on this PC.
    /// The same device asking again, as a reloaded page does, takes its card
    /// over with the time it has left. An allowed session whose connection
    /// drops comes back within <see cref="Grace"/> with no card: a kept
    /// device by its key, and any other by the token its page holds, from the
    /// address it had.</para>
    ///
    /// <para>A no makes the same address wait before its next card, 30
    /// seconds at first and twice as long after each further no, so a page
    /// that asks in a loop cannot hold the user's screen.</para>
    ///
    /// <para>Each deadline has one timer, set when it begins. Nothing runs
    /// while nobody asks or watches.</para>
    /// </summary>
    internal sealed class RemotePlaySessions
    {
        /// <summary>The most devices that watch at once.</summary>
        internal const int MostWatching = 4;

        /// <summary>The most cards that wait at once.</summary>
        internal const int MostQuestions = 3;

        /// <summary>How long a card waits.</summary>
        internal static readonly TimeSpan QuestionLife = TimeSpan.FromSeconds(60);

        /// <summary>How long a card stays after its page went away: a reload
        /// takes seconds.</summary>
        internal static readonly TimeSpan QuestionGrace = TimeSpan.FromSeconds(10);

        /// <summary>How long an allowed session waits for its
        /// connection.</summary>
        internal static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

        /// <summary>The wait after a first no, and how many times it
        /// doubles: 30 seconds to 32 minutes.</summary>
        internal static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30);
        internal const int MostDoublings = 6;

        /// <summary>How long an address keeps its count of noes.</summary>
        internal static readonly TimeSpan NoLife = TimeSpan.FromHours(1);

        /// <summary>How many stopped pages are remembered.</summary>
        internal const int MostStopped = 16;

        /// <summary>The longest name a page may give its pad, or a linked PC one
        /// of its places.</summary>
        internal const int LongestName = 40;

        private sealed record Noes(int Count, TimeSpan Until, TimeSpan Forget);

        private readonly object _sync = new object();
        private readonly List<RemotePlaySession> _sessions = new();
        private readonly List<RemotePlayPad> _pads = new();
        private readonly Dictionary<string, Noes> _noes = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The tokens of the sessions the user stopped.</summary>
        private readonly Queue<string> _stopped = new();
        /// <summary>The kept devices whose pad stays shut after the user's no,
        /// or a stop on this PC, until the next yes.</summary>
        private readonly HashSet<string> _shut = new();
        private readonly RemotePlayStore _store;
        private readonly TimeProvider _time;
        private readonly long _made;
        private bool _on;
        private DateTimeOffset? _pausedUntil;
        private ITimer _pauseClock;
        private int _lastId;
        /// <summary>When a device last lost its pad or the control of this
        /// PC.</summary>
        private TimeSpan? _lastGone;
        /// <summary>The sessions that connected since the PC fell asleep, or null
        /// while it is awake.</summary>
        private HashSet<RemotePlaySession> _sinceSleep;

        /// <summary>The app's own, with the devices of PadForge.xml.</summary>
        internal static RemotePlaySessions Shared { get; } = new(new RemotePlayStore());

        internal RemotePlaySessions(RemotePlayStore store, TimeProvider time = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _time = time ?? TimeProvider.System;
            _made = _time.GetTimestamp();
            _store.Loaded += (_, _) => FollowList();
        }

        /// <summary>How long this has been here. Every wait is measured with
        /// it, so a clock that is set, as Windows does after another system ran
        /// on the PC, makes none longer. A pause alone ends at a time of
        /// day.</summary>
        private TimeSpan Now => _time.GetElapsedTime(_made);

        /// <summary>Raised when a card comes or goes, or when a device starts,
        /// drops, comes back or stops, on the thread that made the
        /// change.</summary>
        internal event EventHandler Changed;

        /// <summary>Raised when a pause begins or ends, which PadForge.xml
        /// keeps.</summary>
        internal event EventHandler PauseChanged;

        internal RemotePlayStore Store => _store;

        /// <summary>Whether Remote Play is on. While it is off every device
        /// is refused, and turning it off ends every picture and
        /// pad.</summary>
        internal bool On
        {
            get { lock (_sync) return _on; }
            set
            {
                lock (_sync)
                {
                    if (_on == value) return;
                    _on = value;
                }
                if (!value) StopAll(RemotePlayEnd.Off);
            }
        }

        /// <summary>Every card that waits and every device that watches, in
        /// the order they came.</summary>
        internal IReadOnlyList<RemotePlayEntry> Entries
        {
            get
            {
                lock (_sync)
                {
                    var made = _time.GetUtcNow() - Now;
                    return _sessions.Select(s => new RemotePlayEntry(s.Id, s.DeviceId, s.Name, s.Address, s.State,
                        CanKeep(s), s.Asked, made + s.QuestionEnds, s.Started, s.Peer, s.Pad, s.Controllers, s.Input)).ToArray();
                }
            }
        }

        // ─────────────────────────────────────────────
        //  A device
        // ─────────────────────────────────────────────

        /// <summary>A device asks to watch. The line it gets says at once
        /// whether it may, waits, or is refused, and tells it what
        /// follows.</summary>
        internal RemotePlayLine Ask(RemotePlayAsk ask)
        {
            RemotePlayLine line;
            bool started = false, changed = true;
            string startedDevice = null, name = null;
            RemotePlayDevice device;
            if (string.IsNullOrEmpty(ask.Peer) || !IsMadeName(ask.Viewer)) ask = ask with { Viewer = null };
            lock (_sync)
            {
                var now = Now;
                string who = WhoIs(ask);
                device = _store.Find(ask.Key, ask.Peer);
                if (!_on) { line = Refuse(RemotePlayEnd.Off); changed = false; }
                // It was away when the user pressed Stop, and comes back by itself. It has forgotten the token when its user asks again.
                else if (_stopped.Any(token => Same(ask.Resume, token))) { line = Refuse(RemotePlayEnd.Stopped); changed = false; }
                else if (Going(ask, who) is { } going)
                {
                    line = Take(going, ask, device);
                    line.Tell();
                }
                else if (PauseLeft(_time.GetUtcNow()) is { } left) { line = Refuse(RemotePlayEnd.Paused, left); changed = false; }
                else if (device?.Permission == RemotePlayPermission.Never) { line = Refuse(RemotePlayEnd.Blocked); changed = false; }
                else if (_sessions.Find(s => s.State == RemotePlayState.Waiting && (s.Who == who || Brings(ask, s))) is { } waiting)
                {
                    line = Take(waiting, ask, device);
                    line.Tell(waiting.QuestionEnds - now);
                }
                else if (Watching >= MostWatching) { line = Refuse(RemotePlayEnd.Full); changed = false; }
                else if (device?.Permission == RemotePlayPermission.Always)
                {
                    var session = Add(ask, who, device, now);
                    line = session.Line;
                    Start(session, now);
                    started = true;
                    startedDevice = session.DeviceId;
                }
                else if (WaitLeft(AddressOf(ask), now) is { } wait) { line = Refuse(RemotePlayEnd.TooSoon, wait); changed = false; }
                else if (_sessions.Count(s => s.State == RemotePlayState.Waiting) >= MostQuestions) { line = Refuse(RemotePlayEnd.Busy); changed = false; }
                else
                {
                    var session = Add(ask, who, device, now);
                    line = session.Line;
                    SetClock(session, session.QuestionEnds);
                    line.Tell(QuestionLife);
                }
                if (device?.KeyHash != null) name = line.Session?.Name;
            }
            if (name != null) _store.SetName(device.Id, name);
            if (started && startedDevice != null) _store.Watched(startedDevice);
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
            return line;
        }

        /// <summary>A connection dropped. A line another one replaced changes
        /// nothing.</summary>
        internal void Lost(RemotePlayLine line)
        {
            lock (_sync)
            {
                var session = line?.Session;
                if (session == null || !ReferenceEquals(session.Line, line)) return;
                Drop(session, session.State == RemotePlayState.Waiting ? QuestionGrace : Grace);
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The session has no connection any more, and so long to get
        /// another. A card, or a session that dropped before, keeps the time it
        /// had where that is shorter.</summary>
        private void Drop(RemotePlaySession session, TimeSpan grace)
        {
            session.Line?.Close();
            session.Line = null;
            if (session.State == RemotePlayState.Allowed) session.State = RemotePlayState.Interrupted;
            var until = Now + grace;
            SetClock(session, session.Due < until ? session.Due : until);
            Reach(session);
        }

        /// <summary>The device stopped, on purpose.</summary>
        internal void Leave(RemotePlayLine line) => End(s => ReferenceEquals(s.Line, line) && line != null, RemotePlayEnd.Left);

        /// <summary>A place at a linked PC stopped, on purpose, while it had no
        /// line here. It names its session, or its card, by the token. One of
        /// another PC is not meant.</summary>
        internal void Leave(string peer, string resume) => End(s => IsAt(s, peer) && Same(resume, s.Resume), RemotePlayEnd.Left);

        /// <summary>This PC has no picture for a device.</summary>
        internal void Fail(RemotePlayLine line, RemotePlayEnd why = RemotePlayEnd.Failed) => End(s => ReferenceEquals(s.Line, line) && line != null, why);

        /// <summary>A device picked something else for its picture, its sound
        /// or its pad. A kept device keeps it, unless a linked PC does that for
        /// it.</summary>
        internal void Look(RemotePlayLine line, Func<RemotePlayView, RemotePlayView> change)
        {
            string device;
            RemotePlayView view;
            lock (_sync)
            {
                var session = line?.Session;
                if (session == null || !ReferenceEquals(session.Line, line)) return;
                session.View = view = change(session.View);
                session.Stream?.See(view);
                device = session.Viewer == null ? session.DeviceId : null;
            }
            if (device != null) _store.SetView(device, view);
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        /// <summary>Whether the device on that line may watch now.</summary>
        internal bool MayWatch(RemotePlayLine line)
        {
            lock (_sync) return line?.Session is { State: RemotePlayState.Allowed } session && ReferenceEquals(session.Line, line);
        }

        /// <summary>The device gets this from now on and nothing more of what
        /// it had. False when it may not watch: whoever made the stream ends
        /// it then.</summary>
        internal bool Show(RemotePlayLine line, IRemotePlayStream stream)
        {
            lock (_sync)
            {
                if (!MayWatch(line)) return false;
                line.Session.Stream?.End();
                line.Session.Stream = stream;
                if (line.Resting) stream.Rest(true);
                stream.See(line.Session.View);
                Reach(line.Session);
                return true;
            }
        }

        /// <summary>The device's page was left or is seen again. A page that is
        /// left while its card waits, or before its picture is there, starts
        /// resting.</summary>
        internal void Rest(RemotePlayLine line, bool on)
        {
            lock (_sync)
            {
                if (line?.Session is not { } session || !ReferenceEquals(session.Line, line)) return;
                line.Resting = on;
                session.Stream?.Rest(on);
                Reach(session);
            }
        }

        /// <summary>The device has other room for the picture now, decodes
        /// something else, or cannot keep up. Nobody picked that, so it is not
        /// kept.</summary>
        internal void Fit(RemotePlayLine line, LinkStreamWish room)
        {
            lock (_sync)
                if (line?.Session is { } session && ReferenceEquals(session.Line, line)) session.Stream?.Fit(room);
        }

        /// <summary>There can be no picture for the session this stream belongs
        /// to. One that another stream has replaced ends nothing.</summary>
        internal void End(IRemotePlayStream stream, RemotePlayEnd why) => End(s => ReferenceEquals(s.Stream, stream), why);

        /// <summary>This stream's connection never came up. That ends the
        /// session of a page somebody looks at. One that rests, or whose line
        /// dropped, cannot finish a connection and makes another once it is
        /// back.</summary>
        internal void Unconnected(IRemotePlayStream stream, RemotePlayEnd why)
            => End(s => ReferenceEquals(s.Stream, stream) && s.Line is { Resting: false }, why);

        // ─────────────────────────────────────────────
        //  Control of this PC
        // ─────────────────────────────────────────────

        /// <summary>Takes what the device on that line does here, or null while
        /// it has no picture.</summary>
        internal RemotePlayInput InputOf(RemotePlayLine line)
        {
            lock (_sync) return line?.Session is { } session && ReferenceEquals(session.Line, line) ? session.Stream?.Input : null;
        }

        /// <summary>Whether a device that watches may control this
        /// PC.</summary>
        internal bool AnyInput { get { lock (_sync) return _sessions.Exists(s => s.Input && s.State != RemotePlayState.Waiting); } }

        /// <summary>For so long after a device lost its pad, or the control of
        /// this PC, what it sent before can still arrive.</summary>
        internal static readonly TimeSpan Echo = TimeSpan.FromSeconds(3);

        /// <summary>Whether a click, a key or a character that comes now can be
        /// a device's.</summary>
        internal bool MayAct { get { lock (_sync) return AnyPad || AnyInput || _lastGone is { } at && Now - at < Echo; } }

        /// <summary>Lets a kept device control this PC, or no longer. What it
        /// holds down goes up then.</summary>
        internal void SetInput(string deviceId, bool on)
        {
            if (!_store.SetInput(deviceId, on)) return;
            bool changed;
            lock (_sync) changed = LetDevice(deviceId, on);
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The list was read anew. A device that watches goes on, with
        /// the control the list gives it now, or none where the list does not
        /// have it. One that the list blocks is stopped. The list may have a device
        /// under another ID than before, so each is looked up by its key or its
        /// fingerprint.</summary>
        private void FollowList()
        {
            bool changed = false;
            var blocked = new List<string>();
            lock (_sync)
            {
                foreach (var s in _sessions)
                {
                    if (_store.Find(s.Key, s.Peer) is not { } known || known.Id == s.DeviceId) continue;
                    s.DeviceId = known.Id;
                    changed = true;
                }
                var list = _store.Devices.ToDictionary(d => d.Id);
                foreach (string id in _sessions.Select(s => s.DeviceId).Where(id => id != null).Distinct().ToArray())
                {
                    var device = list.GetValueOrDefault(id);
                    if (device?.Permission == RemotePlayPermission.Never) blocked.Add(id);
                    else changed |= LetDevice(id, device?.Input ?? false);
                }
                // A pad with no session is a kept device's.
                EndPads(p => !_sessions.Exists(s => s.Pad == p.Id) && list.GetValueOrDefault(p.Id) is not { Permission: not RemotePlayPermission.Never });
            }
            foreach (string id in blocked) EndDevice(id, RemotePlayEnd.Blocked);
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Every place of that device follows the user's word at once.
        /// False when there was none to change.</summary>
        private bool LetDevice(string deviceId, bool on)
        {
            bool changed = false;
            foreach (var s in _sessions)
            {
                if (s.DeviceId != deviceId || s.Input == on) continue;
                s.Input = on;
                if (!on) s.Stream?.Input.Revoke();
                if (!on && s.State != RemotePlayState.Waiting) _lastGone = Now;
                changed = true;
                Reach(s);
                if (s.State != RemotePlayState.Waiting) s.Line?.TellInput(on);
            }
            return changed;
        }

        /// <summary>What a device does counts while the user lets it, somebody
        /// looks at its page and its connection is there. This alone takes back no
        /// text that waits. Where the user or the end of the session does, Revoke
        /// comes first. Both take the input's lock with this one held, and the
        /// input takes the queue's with its own.</summary>
        private static void Reach(RemotePlaySession s)
        {
            if (s.Stream != null) s.Stream.Input.On = s.Input && s.State == RemotePlayState.Allowed && s.Line is { Resting: false };
        }

        // ─────────────────────────────────────────────
        //  Pads
        // ─────────────────────────────────────────────

        /// <summary>A connection for the pad a device was told of, or null
        /// when it may not have it. A device with a key needs the key too. One
        /// the user kept, and did not block, has its pad also while it neither
        /// asks nor watches, unless the user's last word was a no.</summary>
        internal RemotePlayPad OpenPad(string id, string key)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (_sync)
            {
                if (!_on || PauseLeft(_time.GetUtcNow()) != null) return null;
                string name = null;
                if (_sessions.Find(s => s.Pad == id) is { } session)
                {
                    if (session.MayHavePad && (session.Key == null || Same(key, session.Key))) name = session.Name;
                }
                else if (_store.Find(key, null) is { } device && device.Id == id && device.Permission != RemotePlayPermission.Never && !_shut.Contains(id))
                    name = device.Name;
                if (name == null) return null;
                var pad = new RemotePlayPad { Id = id, Name = name };
                _pads.Add(pad);
                return pad;
            }
        }

        /// <summary>A pad's connection is over.</summary>
        internal void ClosePad(RemotePlayPad pad)
        {
            lock (_sync)
            {
                _pads.Remove(pad);
                _lastGone = Now;
            }
        }

        /// <summary>Whether a device far from this PC has a pad on it
        /// now.</summary>
        internal bool AnyPad { get { lock (_sync) return _pads.Count > 0; } }

        private void EndPads(Predicate<RemotePlayPad> which)
        {
            foreach (var pad in _pads.FindAll(which)) pad.End();
        }

        // ─────────────────────────────────────────────
        //  The user
        // ─────────────────────────────────────────────

        /// <summary>The user's answer to a card. False when no card of that
        /// ID waits any more.</summary>
        /// <param name="remember">Keep the answer for this device: always, or
        /// never.</param>
        /// <param name="input">An allowed device may also control this PC. That
        /// is kept with the device.</param>
        internal bool Answer(int id, bool allow, bool remember, bool input = false)
        {
            RemotePlaySession Card() => _sessions.Find(s => s.Id == id && s.State == RemotePlayState.Waiting);

            RemotePlaySession session;
            lock (_sync) session = Card();
            if (session == null) return false;
            // The list is changed outside the lock: whoever hears of it may
            // read the sessions.
            RemotePlayDevice kept = null;
            if (allow || remember)
                kept = Keep(session, !remember ? null : allow ? RemotePlayPermission.Always : RemotePlayPermission.Never, allow ? input : null);
            bool here, started = false, changed = false;
            lock (_sync)
            {
                // The list has it by now, so it holds for every place of the device, whatever comes of this card.
                if (allow && kept != null)
                {
                    foreach (var s in _sessions)
                    {
                        if (s != session && (s.DeviceId != null || !SamePc(s, session))) continue;
                        s.DeviceId = kept.Id;
                        if (s.Viewer == null) (s.Pad, s.View) = (kept.Id, kept.View.Clone());
                    }
                    changed = LetDevice(kept.Id, input);
                }
                // Its time may have run out, or its page gone, since.
                here = Card() != null;
                if (here) started = Decide(session, allow, input);
                if (allow && remember) started |= StartCards(kept?.Id, Now);
            }
            if (started && kept != null) _store.Watched(kept.Id);
            if (!allow && remember) End(s => SamePc(s, session), RemotePlayEnd.Blocked);
            if (here || started || changed) Changed?.Invoke(this, EventArgs.Empty);
            return here;
        }

        /// <summary>Acts on the answer to a card. True when its device starts to
        /// watch.</summary>
        private bool Decide(RemotePlaySession session, bool allow, bool input)
        {
            var now = Now;
            string address = AddressOf(session.Peer, session.Address);
            if (!allow)
            {
                CountNo(address, now, answered: true);
                Finish(session, RemotePlayEnd.Refused, WaitLeft(address, now) ?? default);
                return false;
            }
            if (Watching >= MostWatching)
            {
                Finish(session, RemotePlayEnd.Full);
                return false;
            }
            session.Input = input;
            _noes.Remove(address);
            Start(session, now);
            return true;
        }

        /// <summary>Stops one device's picture, or takes its card away.
        /// With <paramref name="block"/> it is also refused from now on, and so
        /// is every other place at the same linked PC.</summary>
        internal bool Stop(int id, bool block = false)
        {
            RemotePlaySession session;
            lock (_sync) session = _sessions.Find(s => s.Id == id);
            if (session == null) return false;
            if (block) Keep(session, RemotePlayPermission.Never);
            return End(s => s.Id == id || block && SamePc(s, session), block ? RemotePlayEnd.Blocked : RemotePlayEnd.Stopped);
        }

        /// <summary>Stops every picture and every pad, and takes every card
        /// away.</summary>
        internal void StopAll(RemotePlayEnd why = RemotePlayEnd.Stopped, TimeSpan left = default)
        {
            lock (_sync)
            {
                if (why == RemotePlayEnd.Stopped) _shut.UnionWith(_pads.Select(p => p.Id));
                EndPads(_ => true);
            }
            End(_ => true, why, left);
        }

        /// <summary>Stops every picture that came by the plain address, takes
        /// its cards away, and lets no page come back for one. For a new access
        /// code, which is how the user shuts out whoever had the old
        /// one.</summary>
        internal void StopPlain() => End(s => s.Plain, RemotePlayEnd.Stopped);

        /// <summary>The user removed a linked PC. Every place there is stopped, and
        /// so are its cards. It could not come back, so none has
        /// <see cref="Grace"/>.</summary>
        internal void StopPeer(string peer) => End(s => IsAt(s, peer), RemotePlayEnd.Stopped);

        /// <summary>Changes what a kept device may do. Never also ends its
        /// picture and its pad, and Always answers its cards.</summary>
        internal void SetPermission(string deviceId, RemotePlayPermission permission)
        {
            if (!_store.SetPermission(deviceId, permission)) return;
            lock (_sync) _shut.Remove(deviceId);
            if (permission == RemotePlayPermission.Never) EndDevice(deviceId, RemotePlayEnd.Blocked);
            if (permission != RemotePlayPermission.Always) return;
            bool started;
            lock (_sync) started = StartCards(deviceId, Now);
            if (!started) return;
            _store.Watched(deviceId);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Forgets a device and ends its picture and its pad. It asks
        /// again next time, as a new one.</summary>
        internal void Forget(string deviceId)
        {
            if (_store.Remove(deviceId)) EndDevice(deviceId, RemotePlayEnd.Stopped);
        }

        private void EndDevice(string deviceId, RemotePlayEnd why)
        {
            // A pad with no session, too: its ID is the device's.
            lock (_sync) EndPads(p => p.Id == deviceId);
            End(s => s.DeviceId == deviceId, why);
        }

        // ─────────────────────────────────────────────
        //  Pause
        // ─────────────────────────────────────────────

        /// <summary>When the pause ends, or null while there is
        /// none.</summary>
        internal DateTimeOffset? PausedUntil { get { lock (_sync) return PauseLeft(_time.GetUtcNow()) == null ? null : _pausedUntil; } }

        /// <summary>Stops every picture and refuses every device, with no
        /// card, until that much time has passed.</summary>
        internal void Pause(TimeSpan length) => SetPause(_time.GetUtcNow() + length);

        /// <summary>Ends the pause.</summary>
        internal void Resume() => SetPause(null);

        /// <summary>The pause as PadForge.xml keeps it, so it holds through a
        /// restart: its end in UTC, or the default for none.</summary>
        internal DateTime SavedPause
        {
            get => PausedUntil?.UtcDateTime ?? default;
            set => SetPause(value == default ? null : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));
        }

        private void SetPause(DateTimeOffset? until)
        {
            TimeSpan left = default;
            lock (_sync)
            {
                var now = _time.GetUtcNow();
                if (until <= now) until = null;
                if (_pausedUntil == until) return;
                _pausedUntil = until;
                _pauseClock?.Dispose();
                _pauseClock = null;
                if (until != null)
                {
                    left = until.Value - now;
                    _pauseClock = _time.CreateTimer(_ => PauseDue(), null, TimerLength(left), Timeout.InfiniteTimeSpan);
                }
            }
            if (until != null) StopAll(RemotePlayEnd.Paused, left);
            PauseChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The PC falls asleep. A device may wake it over the network and
        /// watch, before anybody uses it and Windows calls it
        /// <see cref="Awake"/>.</summary>
        internal void Asleep()
        {
            lock (_sync) _sinceSleep = new();
        }

        /// <summary>The PC slept, and somebody uses it again. It did not hear of a
        /// device that went away meanwhile, so each connection from before the
        /// sleep counts as dropped, and has <see cref="QuestionGrace"/> to come
        /// back. A timer does not count the sleep, so a pause that ended meanwhile
        /// ends now.</summary>
        internal void Awake()
        {
            bool any = false;
            lock (_sync)
            {
                foreach (var s in _sessions)
                {
                    if (_sinceSleep?.Contains(s) == true) continue;
                    Drop(s, QuestionGrace);
                    any = true;
                }
                _sinceSleep = null;
            }
            if (any) Changed?.Invoke(this, EventArgs.Empty);
            PauseDue();
        }

        private void PauseDue()
        {
            lock (_sync)
            {
                if (_pausedUntil == null) return;
                if (PauseLeft(_time.GetUtcNow()) is { } left)
                {
                    _pauseClock?.Change(TimerLength(left), Timeout.InfiniteTimeSpan);
                    return;
                }
                _pausedUntil = null;
                _pauseClock?.Dispose();
                _pauseClock = null;
            }
            PauseChanged?.Invoke(this, EventArgs.Empty);
        }

        private TimeSpan? PauseLeft(DateTimeOffset now) => _pausedUntil > now ? _pausedUntil.Value - now : null;

        // ─────────────────────────────────────────────
        //  Inside
        // ─────────────────────────────────────────────

        private int Watching => _sessions.Count(s => s.State != RemotePlayState.Waiting);

        private static bool CanKeep(RemotePlaySession s) => !string.IsNullOrEmpty(s.Key) || !string.IsNullOrEmpty(s.Peer);

        private RemotePlayDevice Keep(RemotePlaySession s, RemotePlayPermission? permission, bool? input = null)
            => _store.Keep(s.Key, s.Peer, s.Name, permission, s.Viewer == null ? s.View : null, input);

        private static bool SamePc(RemotePlaySession a, RemotePlaySession b) => IsAt(b, a.Peer);

        /// <summary>Whether a session is of the linked PC with that
        /// fingerprint.</summary>
        private static bool IsAt(RemotePlaySession s, string peer)
            => !string.IsNullOrEmpty(peer) && string.Equals(peer, s.Peer, StringComparison.OrdinalIgnoreCase);

        private static string WhoIs(RemotePlayAsk ask)
            => !string.IsNullOrEmpty(ask.Key) ? "key:" + WebSecrets.Hash(ask.Key)
                : !string.IsNullOrEmpty(ask.Peer) ? $"pc:{ask.Peer.ToUpperInvariant()}/{ask.Viewer}"
                : $"at:{ask.Address}/{(IsMadeName(ask.Pad) ? ask.Pad : null)}";

        /// <summary>What a no counts against: the address, so a browser that
        /// drops its cookie is the same asker, and a linked PC's fingerprint,
        /// whose address can change.</summary>
        private static string AddressOf(RemotePlayAsk ask) => AddressOf(ask.Peer, ask.Address);
        private static string AddressOf(string peer, string address) => string.IsNullOrEmpty(peer) ? address ?? string.Empty : "pc:" + peer;

        /// <summary>The allowed session this device goes on with: its token's,
        /// or a kept device's own.</summary>
        private RemotePlaySession Going(RemotePlayAsk ask, string who)
        {
            foreach (var s in _sessions)
            {
                if (s.State == RemotePlayState.Waiting) continue;
                if (Brings(ask, s) || (CanKeep(s) && s.Who == who)) return s;
            }
            return null;
        }

        /// <summary>Whether an ask brings a session's token. A page with no key
        /// may have got it over plain HTTP, where others on the network can read
        /// it. So it counts by the way it was given, and without a key from the
        /// same address.</summary>
        private static bool Brings(RemotePlayAsk ask, RemotePlaySession s)
            => Same(ask.Resume, s.Resume) && ask.Plain == s.Plain && (CanKeep(s) || ask.Address == s.Address);

        private static bool Same(string offered, string expected)
            => !string.IsNullOrEmpty(offered)
               && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(offered), Encoding.UTF8.GetBytes(expected));

        /// <summary>What a device that asks is called. A browser's page says it
        /// each time, since the user can type a name there. Safari forgets that
        /// name after seven days, so the kind of device alone does not take the
        /// place of a name with the kind behind it. A linked PC keeps its first,
        /// for each of its places may have one of its own.</summary>
        private static string NameOf(RemotePlayDevice device, string said)
        {
            string name = WebAnswer.CleanName(said);
            if (device == null) return name;
            bool less = name == Resources.Strings.Strings.Instance.Answer_Device_Unnamed || device.Name.EndsWith(" (" + name + ")", StringComparison.Ordinal);
            return device.KeyHash == null || less ? device.Name : name;
        }

        /// <summary>A session's new connection. The one it had is told that
        /// another page took over.</summary>
        private RemotePlayLine Take(RemotePlaySession session, RemotePlayAsk ask, RemotePlayDevice device)
        {
            session.Line?.Tell(RemotePlayEnd.Replaced);
            session.Line = new RemotePlayLine { Session = session };
            _sinceSleep?.Add(session);
            session.Address = ask.Address;
            session.Controllers = ask.Controllers;
            if (session.Viewer != null && ask.View != null)
            {
                session.View = ask.View.Clone().Normalize();
                session.Stream?.See(session.View);
            }
            if (session.Key != null) session.Name = NameOf(device, ask.Name);
            else if (session.State == RemotePlayState.Waiting) session.Name = WebAnswer.CleanName(ask.Name);
            if (session.State == RemotePlayState.Waiting) SetClock(session, session.QuestionEnds);
            else
            {
                session.State = RemotePlayState.Allowed;
                SetClock(session, null);
                Reach(session);
            }
            return session.Line;
        }

        private static RemotePlayLine Refuse(RemotePlayEnd why, TimeSpan left = default)
        {
            var line = new RemotePlayLine();
            line.Tell(why, left);
            return line;
        }

        private RemotePlaySession Add(RemotePlayAsk ask, string who, RemotePlayDevice device, TimeSpan now)
        {
            var session = new RemotePlaySession
            {
                Id = ++_lastId,
                Who = who,
                Key = ask.Key,
                Peer = ask.Peer,
                Plain = ask.Plain,
                Controllers = ask.Controllers,
                // The user's last word on a kept device. For a new one the card proposes it where the page came over HTTPS.
                Input = device?.Input ?? !string.IsNullOrEmpty(ask.Key),
                Viewer = ask.Viewer,
                Name = NameOf(device, ask.Name),
                Address = ask.Address,
                DeviceId = device?.Id,
                Pad = (ask.Viewer == null ? device?.Id : null) ?? (IsMadeName(ask.Pad) ? ask.Pad : ask.Viewer ?? WebSecrets.New(9)),
                PadShut = device != null && _shut.Contains(device.Id),
                View = ((ask.Viewer == null ? device?.View : null) ?? ask.View ?? new RemotePlayView()).Clone().Normalize(),
                State = RemotePlayState.Waiting,
                Resume = WebSecrets.New(),
                Asked = _time.GetUtcNow(),
                QuestionEnds = now + QuestionLife,
            };
            session.Line = new RemotePlayLine { Session = session };
            _sessions.Add(session);
            _sinceSleep?.Add(session);
            return session;
        }

        private static bool IsMadeName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > LongestName) return false;
            foreach (char c in name)
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
            return true;
        }

        /// <summary>The session may watch from now on. A card answered while
        /// its page reloads waits for the page.</summary>
        private void Start(RemotePlaySession session, TimeSpan now)
        {
            session.Started = _time.GetUtcNow();
            session.State = session.Line != null ? RemotePlayState.Allowed : RemotePlayState.Interrupted;
            _shut.Remove(session.DeviceId);
            SetClock(session, session.Line != null ? null : now + Grace);
            session.Line?.Tell();
        }

        /// <summary>Starts the cards of a device that needs none any more: the
        /// places at a linked PC the user always allows, for one. Those beyond
        /// <see cref="MostWatching"/> wait on.</summary>
        private bool StartCards(string deviceId, TimeSpan now)
        {
            bool any = false;
            foreach (var s in _sessions)
            {
                if (deviceId == null || s.DeviceId != deviceId || s.State != RemotePlayState.Waiting || Watching >= MostWatching) continue;
                Start(s, now);
                any = true;
            }
            return any;
        }

        private bool End(Predicate<RemotePlaySession> which, RemotePlayEnd why, TimeSpan left = default)
        {
            bool any = false;
            lock (_sync)
                foreach (var s in _sessions.FindAll(which))
                {
                    Finish(s, why, left);
                    any = true;
                }
            if (any) Changed?.Invoke(this, EventArgs.Empty);
            return any;
        }

        private void Finish(RemotePlaySession session, RemotePlayEnd why, TimeSpan left = default)
        {
            _sessions.Remove(session);
            if (session.Input && session.State != RemotePlayState.Waiting) _lastGone = Now;
            SetClock(session, null);
            if (why == RemotePlayEnd.Stopped)
            {
                _stopped.Enqueue(session.Resume);
                if (_stopped.Count > MostStopped) _stopped.Dequeue();
            }
            // The user's no to a device is one to its pad. A linked PC has its places' pads itself.
            if (why is RemotePlayEnd.Refused or RemotePlayEnd.Stopped or RemotePlayEnd.Blocked)
            {
                EndPads(p => p.Id == session.Pad);
                if (session.DeviceId != null && !string.IsNullOrEmpty(session.Key)) _shut.Add(session.DeviceId);
            }
            // The end of a stream alone lets the text go on, and one that ended earlier takes nothing back.
            session.Stream?.Input.Revoke();
            session.Stream?.End();
            session.Stream = null;
            var line = session.Line;
            session.Line = null;
            line?.Tell(why, left);
        }

        /// <summary>Counts a no. A card nobody answered counts from the second
        /// one on: the first time the user may only have been in another
        /// room.</summary>
        private void CountNo(string address, TimeSpan now, bool answered)
        {
            foreach (string old in _noes.Where(n => n.Value.Forget <= now).Select(n => n.Key).ToArray()) _noes.Remove(old);
            int count = _noes.TryGetValue(address, out var noes) ? noes.Count + 1 : 1;
            var wait = count == 1 && !answered ? TimeSpan.Zero : FirstWait * (1 << Math.Min(count - 1, MostDoublings));
            _noes[address] = new Noes(count, now + wait, now + wait + NoLife);
        }

        private TimeSpan? WaitLeft(string address, TimeSpan now)
            => _noes.TryGetValue(address, out var noes) && noes.Until > now ? noes.Until - now : null;

        /// <summary>When the session's clock acts next, or null to stop
        /// it.</summary>
        private void SetClock(RemotePlaySession session, TimeSpan? due)
        {
            session.Clock?.Dispose();
            session.Clock = null;
            session.Due = due;
            if (due != null)
                session.Clock = _time.CreateTimer(_ => ClockDue(session), null, TimerLength(due.Value - Now), Timeout.InfiniteTimeSpan);
        }

        private void ClockDue(RemotePlaySession session)
        {
            lock (_sync)
            {
                if (session.Due == null || !_sessions.Contains(session)) return;
                var now = Now;
                // A timer another one replaced, or one that ran early.
                if (session.Due > now)
                {
                    SetClock(session, session.Due);
                    return;
                }
                if (session.State != RemotePlayState.Waiting) Finish(session, RemotePlayEnd.Lost);
                else if (session.Line == null) Finish(session, RemotePlayEnd.Left);
                else
                {
                    string address = AddressOf(session.Peer, session.Address);
                    CountNo(address, now, answered: false);
                    Finish(session, RemotePlayEnd.NoAnswer, WaitLeft(address, now) ?? default);
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>What a timer is set to: never below zero, and at most a
        /// day. One that ends before its time is set again.</summary>
        private static TimeSpan TimerLength(TimeSpan left)
            => left < TimeSpan.Zero ? TimeSpan.Zero : left > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : left;
    }
}
