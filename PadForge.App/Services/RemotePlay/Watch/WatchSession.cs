using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>What the window says in place of the picture.</summary>
    /// <param name="Line">Below the title, or null.</param>
    /// <param name="Button">The next step.</param>
    /// <param name="Busy">PadForge goes on by itself.</param>
    /// <param name="Again">The button asks the other PC anew. Without this it
    /// closes the window.</param>
    /// <param name="CanPress">False while the other PC takes no question
    /// yet.</param>
    public sealed record WatchPanel(string Title, string Line, string Button, bool Busy = false, bool Again = false, bool CanPress = true);

    /// <summary>A picture that is on the screen, with its size in
    /// pixels.</summary>
    internal sealed record WatchShown(int Width, int Height, PictureCodec Codec);

    /// <summary>
    /// A linked PC that is watched from here, without the window that shows
    /// it: where the request stands, the words and the next step for that, and
    /// what the user picked for the picture. Everything runs on the interface's
    /// thread. A watch speaks on other threads, so what it says is posted.
    /// </summary>
    public sealed partial class WatchSession : FiniteObservableObject
    {
        /// <summary>This PC's window has one place at the other PC. A request
        /// after a crash takes the place of the one before.</summary>
        private const string Viewer = "window";

        /// <summary>The window says so when the connection or the answer takes
        /// longer. A watch says that there is no connection until it has looked
        /// for one, a moment after it began.</summary>
        private static readonly TimeSpan Slow = TimeSpan.FromSeconds(5), SlowToFind = TimeSpan.FromSeconds(1);

        /// <summary>For so long a watch asks again after the connection
        /// dropped.</summary>
        private static readonly TimeSpan GivesUp = TimeSpan.FromMinutes(2);

        private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

        private const int MostDisplays = 16;

        private readonly Func<LinkWatch> _make;
        private readonly Action<Action> _post;
        private readonly TimeProvider _time;
        private readonly ITimer _clock, _counts;

        // The watch's threads read these three.
        private volatile LinkWatch _watch;
        private volatile RemotePlayView _view;
        /// <summary>The view the other PC heard last.</summary>
        private volatile RemotePlayView _told;

        private LinkWatchState _state;
        /// <summary>The player has drawn a picture since the stream
        /// began.</summary>
        private bool _shown;
        private string _why;
        private bool _held, _input, _captured, _missed, _canControl;
        private int _volume;
        private (string Id, int Width, int Height, int Rate, bool Main)[] _displays = [];
        /// <summary>What the user can pick from for a picture made by hand. A list
        /// stays as it is while its own row is used.</summary>
        private int[] _lines = [], _frames = [], _kbit;
        private int _hertz;
        private WatchPanel _panel;
        private string _note, _nowLine;
        private WatchRoom _most = WatchRoom.All;
        /// <summary>The other PC reads in the view what is picked by hand. It says
        /// its own view with each answer, and a PadForge up to 7.1.1 has no word of
        /// that in it.</summary>
        private bool _readsPicks;
        private bool _settingsShow;
        private WatchFlow _flow;

        /// <summary>On <see cref="Now"/>'s clock: since when the state is what
        /// it is, when the connection dropped, and when the time ends that the
        /// other PC named.</summary>
        private TimeSpan _since;
        private TimeSpan? _droppedAt, _until;
        private DateTimeOffset _backAt;

        /// <param name="view">What the user picked for this PC before.</param>
        /// <param name="volume">0 to 100.</param>
        /// <param name="make">Makes a watch for each request, with the size the
        /// picture has now.</param>
        /// <param name="post">Runs an action on the interface's thread.</param>
        internal WatchSession(string name, RemotePlayView view, int volume, Func<LinkWatch> make, Action<Action> post, TimeProvider time = null)
        {
            Name = ShownText.Clean(name);
            (_view, _volume, _make, _post, _time) = (view, volume, make, post, time ?? TimeProvider.System);
            _clock = _time.CreateTimer(_ => _post(Refresh), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _counts = _time.CreateTimer(_ => _post(Count), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _kbit = PictureChoices.Kbit(view.Kbit);
            TakeChoices();
            PanelCommand = new RelayCommand(() =>
            {
                if (Panel is not { CanPress: true } panel) return;
                if (panel.Again) Begin(); else Leaves?.Invoke();
            });
            LeaveCommand = new RelayCommand(() => Leaves?.Invoke());
        }

        /// <summary>The other PC, as the user knows it.</summary>
        public string Name { get; private set; }

        /// <summary>The user gave it another name.</summary>
        internal void Rename(string name)
        {
            name = ShownText.Clean(name);
            if (name == Name) return;
            Name = name;
            OnPropertyChanged(nameof(Name));
            RefreshText();
        }

        // ─────────────────────────────────────────────
        //  The request
        // ─────────────────────────────────────────────

        /// <summary>The watch that runs, for the player that shows its picture,
        /// or null after its end.</summary>
        internal LinkWatch Watch => _watch;

        /// <summary>The user is done, so the window closes.</summary>
        internal event Action Leaves;

        /// <summary>Asks the other PC, the first time and after each
        /// end.</summary>
        internal void Begin()
        {
            (_shown, _held, _input, _droppedAt, _until, _why) = (false, false, false, null, null, null);
            (_state, _since) = (LinkWatchState.Unlinked, Now);
            var watch = _make();
            watch.Ask = Ask;
            watch.StateChanged = state =>
            {
                if (watch == _watch) _post(() => { if (watch == _watch) Follow(state, watch.Why, watch.Seconds); });
            };
            watch.MessageArrived = json => _post(() => { if (watch == _watch) Hear(json); });
            _watch = watch;
            Refresh();
            OnPropertyChanged(nameof(Watch));
        }

        /// <summary>The window closes. The other PC hears of it at
        /// once.</summary>
        internal void End()
        {
            Drop();
            _clock.Dispose();
            _counts.Dispose();
        }

        private void Drop()
        {
            var watch = _watch;
            if (watch == null) return;
            _watch = null;
            watch.Dispose();
            OnPropertyChanged(nameof(Watch));
        }

        /// <summary>This PC's part of a request. Its controllers play there
        /// unless a request says that they do not.</summary>
        private JsonObject Ask()
        {
            var view = _told = _view;
            return new JsonObject { ["name"] = Environment.MachineName, ["viewer"] = Viewer, ["view"] = JsonSerializer.SerializeToNode(view.ForPage()) };
        }

        /// <summary>The watch is in another state.</summary>
        internal void Follow(LinkWatchState state, string why = null, int seconds = 0)
        {
            if (state != _state) _since = Now;
            _state = state;
            if (state == LinkWatchState.Starting) _shown = false;
            if (state == LinkWatchState.Interrupted) _droppedAt ??= Now;
            if (state == LinkWatchState.Ended)
            {
                _why = why;
                _until = Now + TimeSpan.FromSeconds(seconds);
                _backAt = _time.GetUtcNow().AddSeconds(seconds);
                Drop();
            }
            SdlDiagLog.WriteLine("REMOTE PLAY watching another PC: " + state + (why == null ? "" : ", " + ShownText.Clean(why)));
            Refresh();
        }

        /// <summary>The other PC said something.</summary>
        internal void Hear(string json)
        {
            if (RemotePlayTalk.Read(Encoding.UTF8.GetBytes(json)) is not { } message) return;
            string type = RemotePlayTalk.Text(message, "type");
            switch (type)
            {
                case "waiting":
                case "allowed":
                    _held = false;
                    _input = IsOn(message, "input");
                    _until = type == "waiting" ? Now + TimeSpan.FromSeconds(Whole(message, "seconds")) : null;
                    if (type == "allowed") Offer(message);
                    Learn(message);
                    if (_told != _view) Tell();
                    break;
                case "input": _input = IsOn(message, "on"); break;
                case "held": _held = IsOn(message, "on"); break;
                case "displays": Offer(message); break;
                default: return;
            }
            Refresh();
        }

        /// <summary>The player has drawn the first picture of a stream, or the
        /// first after a gap.</summary>
        internal void PictureShows()
        {
            _shown = true;
            Refresh();
        }

        /// <summary>The player cannot show the picture.</summary>
        internal void PictureFails(string why)
        {
            if (_watch != null) Follow(LinkWatchState.Ended, why);
        }

        /// <summary>The player found that this PC is slower than the
        /// stream.</summary>
        internal void PictureLags(WatchRoom less)
        {
            Most = Most.Within(less);
            SdlDiagLog.WriteLine("REMOTE PLAY watching another PC: this one is too slow and takes " + Most);
        }

        // ─────────────────────────────────────────────
        //  The words
        // ─────────────────────────────────────────────

        /// <summary>What stands in place of the picture, or null while the
        /// picture is to be seen.</summary>
        public WatchPanel Panel
        {
            get => _panel;
            private set => SetProperty(ref _panel, value);
        }

        public RelayCommand PanelCommand { get; }
        public RelayCommand LeaveCommand { get; }

        /// <summary>Where the keyboard and the mouse work, while the picture is
        /// to be seen.</summary>
        public string Note
        {
            get => _note;
            private set => SetProperty(ref _note, value);
        }

        /// <summary>A click into the picture takes the keyboard and the mouse
        /// there.</summary>
        public bool CanControl
        {
            get => _canControl;
            private set => SetProperty(ref _canControl, value);
        }

        /// <summary>They are there now.</summary>
        internal bool Captured
        {
            get => _captured;
            set
            {
                if (SetProperty(ref _captured, value)) Refresh();
            }
        }

        /// <summary>The user clicked into the picture. When that took nothing, the
        /// window says so until a click works.</summary>
        /// <param name="captured">The keyboard and the mouse are there
        /// now.</param>
        internal void Clicked(bool captured)
        {
            (_missed, Captured) = (!captured, captured);
            Refresh();
        }

        /// <summary>Everything again, in the language and with the name in use
        /// now.</summary>
        internal void RefreshText()
        {
            Refresh();
            // A list before its place, which the row loses when the list changes.
            foreach (string name in (ReadOnlySpan<string>)[nameof(Displays), nameof(Display), nameof(Resolutions), nameof(Resolution), nameof(FrameRates), nameof(FrameRate),
                nameof(Bitrates), nameof(Bitrate), nameof(Codecs), nameof(Codec), nameof(LessNote)]) OnPropertyChanged(name);
            LookAtHdr();
            Output?.RefreshText();
        }

        private TimeSpan Now => _time.GetElapsedTime(0);

        /// <summary>Brings the words in line with the state. Wakes itself for
        /// the next one that only time brings.</summary>
        private void Refresh()
        {
            _clock.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            bool here = _state == LinkWatchState.Watching && _shown;
            if (here || _state == LinkWatchState.Waiting) _droppedAt = null;
            var s = Strings.Instance;
            Panel = here && !_held ? null : Words(s);
            CanControl = Panel == null && _input;
            _missed &= CanControl;
            Note = Panel != null ? null : F(!_input ? s.Watch_Note_NotAllowed_Format : _captured ? s.Watch_Note_Captured_Format
                : _missed ? s.Watch_Note_NotTaken : s.Watch_Note_Click_Format, Name);
        }

        private WatchPanel Words(Strings s)
        {
            WatchPanel Goes(string title, string line = null) => new(title, line, s.Common_Cancel, Busy: true);
            bool comes = _state is LinkWatchState.Starting or LinkWatchState.Watching;
            if (_state == LinkWatchState.Ended) return Ends(s);
            if (_state == LinkWatchState.Unsupported)
                return new(F(s.Watch_Unsupported_Title_Format, Name), s.Watch_Unsupported_Line, s.Common_Close);
            if (_state == LinkWatchState.Waiting)
                return Goes(F(s.Watch_Waiting_Title_Format, Name), F(s.Watch_Waiting_Line_Format, Name)
                    + (_until is { } answer ? "\n" + F(s.Watch_Waiting_Left_Format, Left(answer)) : ""));
            if (comes && _held) return Goes(s.Watch_Held_Title, F(s.Watch_Held_Line_Format, Name));
            if (_droppedAt is { } dropped)
                return Goes(s.Watch_Reconnecting, F(s.Watch_Dropped_Line_Format, Name)
                    + (comes ? "" : "\n" + F(s.Watch_Dropped_Left_Format, Left(dropped + GivesUp))));
            if (comes) return Goes(s.Watch_Starting);
            if (_state == LinkWatchState.Searching) return Goes(s.Watch_Connecting, F(s.Watch_Searching_Line_Format, Name));
            if (_state == LinkWatchState.NoPath) return Goes(s.Watch_NoPath_Title, F(s.Watch_NoPath_Line_Format, Name));
            bool linked = _state != LinkWatchState.Unlinked;
            var quick = _since + (linked ? Slow : SlowToFind) - Now;
            if (quick > TimeSpan.Zero)
            {
                Wake(quick);
                return Goes(s.Watch_Connecting);
            }
            return linked ? Goes(s.Watch_NoAnswerYet_Title, F(s.Watch_NoAnswerYet_Line_Format, Name))
                : Goes(F(s.Watch_Unlinked_Title_Format, Name), F(s.Watch_Unlinked_Line_Format, Name));
        }

        private WatchPanel Ends(Strings s)
        {
            if (_why == WatchPlayer.NoDecoder) return new(s.Watch_NoDecoder_Title, s.Watch_NoDecoder_Line, s.Common_Close);
            (string title, string line, string button) = _why switch
            {
                "refused" => (s.Watch_Refused_Title, s.Watch_Refused_Line_Format, s.Watch_AskAgain),
                "noAnswer" => (s.Watch_NoAnswer_Title, s.Watch_NoAnswer_Line_Format, s.Watch_AskAgain),
                "blocked" => (s.Watch_Refused_Title, s.Watch_Blocked_Line_Format, s.Watch_TryAgain),
                "tooSoon" => (s.Watch_TooSoon_Title, s.Watch_TooSoon_Line_Format, s.Watch_AskAgain),
                "paused" => (s.Watch_Paused_Title, s.Watch_Paused_Line_Format, s.Watch_TryAgain),
                "full" => (s.Watch_Full_Title, s.Watch_Full_Line_Format, s.Watch_TryAgain),
                "busy" => (s.Watch_Busy_Title, s.Watch_Busy_Line_Format, s.Watch_AskAgain),
                "stopped" => (F(s.Watch_Stopped_Title_Format, Name), s.Watch_Stopped_Line_Format, s.Watch_WatchAgain),
                "lost" => (s.Watch_Lost_Title, s.Watch_Lost_Line_Format, s.Watch_TryAgain),
                "off" => (s.Watch_Off_Title, s.Watch_Off_Line_Format, s.Watch_TryAgain),
                "noScreen" => (s.Watch_NoScreen_Title, s.Watch_NoScreen_Line_Format, s.Watch_TryAgain),
                "failed" => (s.Watch_Failed_Title, s.Watch_Failed_Line_Format, s.Watch_TryAgain),
                WatchPlayer.NoGraphics => (s.Watch_NoGraphics_Title, s.Watch_NoGraphics_Line, s.Watch_TryAgain),
                _ => (s.Watch_Ended_Title, "", s.Watch_TryAgain),
            };
            // A pause may be over before its time, so it can be asked at any time.
            bool paused = _why == "paused", wait = !paused && _until > Now;
            return new(title, F(line, paused ? RemotePlayPage.Moment(_backAt, _time.GetUtcNow(), s.Answer_When_At_Format) : Name),
                wait ? F(s.Watch_Wait_Format, button, Left(_until.Value)) : button, Again: true, CanPress: !wait);
        }

        /// <summary>The time until then, as "1:05". Its next second wakes the
        /// words. A sentence with it has a line of its own, so the words before
        /// it stay where they are.</summary>
        private string Left(TimeSpan until)
        {
            var left = until - Now;
            int seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
            if (seconds > 0) Wake(left - TimeSpan.FromSeconds(seconds - 1));
            return string.Create(CultureInfo.CurrentCulture, $"{seconds / 60}:{seconds % 60:00}");
        }

        private void Wake(TimeSpan after) => _clock.Change(after, Timeout.InfiniteTimeSpan);

        private static string F(string format, params object[] parts) => string.Format(CultureInfo.CurrentCulture, format, parts);

        // ─────────────────────────────────────────────
        //  What the user picks
        // ─────────────────────────────────────────────

        /// <summary>The user picked something, which PadForge.xml
        /// keeps.</summary>
        internal event Action Picked;

        internal RemotePlayView View => _view;

        /// <summary>One of the three that PadForge makes, or null while the picture
        /// is made by hand.</summary>
        public RemotePlayQuality? Quality
        {
            get => _view.Custom ? null : _view.Quality;
            set
            {
                if (value is { } quality && value != Quality) PickMaker(quality, false);
            }
        }

        /// <summary>The picture is made by hand, with the values below. They are
        /// kept while it is not.</summary>
        public bool Custom
        {
            get => _view.Custom;
            set
            {
                if (value != _view.Custom) PickMaker(RemotePlayQuality.Best, value);
            }
        }

        private void PickMaker(RemotePlayQuality quality, bool custom)
        {
            PickPicture(nameof(Quality), true, view => (view.Quality, view.Custom) = (quality, custom));
            OnPropertyChanged(nameof(Custom));
            CountAnew();
        }

        /// <summary>What this PC takes at most, once it could not keep up. It
        /// lasts until the user picks another picture, also over another request,
        /// and PadForge.xml does not keep it.</summary>
        internal WatchRoom Most
        {
            get => _most;
            set
            {
                if (SetProperty(ref _most, value)) OnPropertyChanged(nameof(LessNote));
            }
        }

        /// <summary>That the other PC sends less than the quality says, or
        /// null.</summary>
        public string LessNote => _most == WatchRoom.All ? null : F(Strings.Instance.Watch_Quality_Less_Format, Name);

        /// <summary>The sizes to pick from, by the lines of the picture's shorter
        /// side. The first one is "Automatic", here and in the next
        /// three.</summary>
        public IReadOnlyList<string> Resolutions => [Strings.Instance.Watch_Automatic, .. _lines.Select(lines => lines + "p" + lines switch
        {
            2160 => " (4K)",
            2880 => " (5K)",
            4320 => " (8K)",
            _ => "",
        })];

        /// <summary>The place in <see cref="Resolutions"/>.</summary>
        public int Resolution
        {
            get => PlaceOf(_lines, _view.Lines);
            set => PickValue(nameof(Resolution), _lines, value, _view.Lines, (view, lines) => view.Lines = lines);
        }

        /// <summary>Pictures a second.</summary>
        public IReadOnlyList<string> FrameRates => [Strings.Instance.Watch_Automatic, .. _frames.Select(frames => frames.ToString(CultureInfo.CurrentUICulture))];

        /// <summary>The place in <see cref="FrameRates"/>.</summary>
        public int FrameRate
        {
            get => PlaceOf(_frames, _view.Frames);
            set => PickValue(nameof(FrameRate), _frames, value, _view.Frames, (view, frames) => view.Frames = frames);
        }

        /// <summary>Millions of bits a second, with the decimal mark of the user's
        /// language.</summary>
        public IReadOnlyList<string> Bitrates => [Strings.Instance.Watch_Automatic, .. _kbit.Select(kbit => (kbit / 1000.0).ToString("0.###", CultureInfo.CurrentUICulture))];

        /// <summary>The place in <see cref="Bitrates"/>.</summary>
        public int Bitrate
        {
            get => PlaceOf(_kbit, _view.Kbit);
            set => PickValue(nameof(Bitrate), _kbit, value, _view.Kbit, (view, kbit) => view.Kbit = kbit);
        }

        /// <summary>In the order of <see cref="RemotePlayCodec"/>.</summary>
        public IReadOnlyList<string> Codecs => [Strings.Instance.Watch_Automatic, NameOf(PictureCodec.Hevc), NameOf(PictureCodec.H264)];

        /// <summary>The place in <see cref="Codecs"/>.</summary>
        public int Codec
        {
            get => (int)_view.Codec;
            set
            {
                if (Enum.IsDefined((RemotePlayCodec)value)) PickPicture(nameof(Codec), value != Codec, view => view.Codec = (RemotePlayCodec)value);
            }
        }

        private static string NameOf(PictureCodec codec) => codec == PictureCodec.Hevc ? "HEVC" : "H.264";

        private static int PlaceOf(int[] values, int picked) => 1 + Array.IndexOf(values, picked);

        /// <summary>Takes the value at a place in a list. A list that is filled
        /// anew first says that nothing is picked, which is no pick.</summary>
        private void PickValue(string name, int[] values, int place, int picked, Action<RemotePlayView, int> change)
        {
            if (place < 0 || place > values.Length) return;
            int value = place == 0 ? 0 : values[place - 1];
            PickPicture(name, value != picked, view => change(view, value));
        }

        /// <summary>The refresh rate of the display that this window is on. Windows
        /// cuts it, and it is whole again here, as the other PC's are.</summary>
        internal int Hertz
        {
            get => _hertz;
            set
            {
                value = RemotePlayDisplay.Whole(value);
                if (value == _hertz) return;
                _hertz = value;
                TakeChoices();
            }
        }

        /// <summary>Brings the sizes and the rates in line with the display that
        /// shows here and with the one that this window is on.</summary>
        private void TakeChoices()
        {
            void Take(ref int[] values, int[] now, string names, string name)
            {
                if (now.AsSpan().SequenceEqual(values)) return;
                values = now;
                OnPropertyChanged(names);
                OnPropertyChanged(name);
            }
            var shown = ShownDisplay;
            Take(ref _lines, PictureChoices.Lines(Math.Min(shown.Width, shown.Height), _view.Lines), nameof(Resolutions), nameof(Resolution));
            Take(ref _frames, PictureChoices.Frames(shown.Rate, _hertz, _view.Frames), nameof(FrameRates), nameof(FrameRate));
        }

        /// <summary>The room for the picture that the other PC hears of: the
        /// window's and its display's, or less when this PC does not keep up with
        /// that. For a PadForge up to 7.1.1, and until an answer is there, what the
        /// user picked stands in its place, because that one reads the size and the
        /// rate here and nowhere else. The longer side has no end then, and follows
        /// the shape of that PC's display.</summary>
        /// <param name="width">What the window has, in pixels.</param>
        internal WatchRoom Room(int width, int height)
        {
            var (lines, frames) = PicksInRoom ? (_view.Lines, _view.Frames) : default;
            var room = new WatchRoom(width, height, frames > 0 ? frames : _hertz).Within(_most);
            if (lines > 0) room = room with { Width = Math.Max(_most.Width, _most.Height), Height = Math.Min(lines, Math.Min(_most.Width, _most.Height)) };
            return room;
        }

        /// <summary>What the player says of this PC's decoder. The codec that was
        /// picked stands here as the size does in <see cref="Room"/>.</summary>
        internal WatchTakes Takes => new(_most, PicksInRoom && _view.Codec == RemotePlayCodec.H264);

        private bool PicksInRoom => _view.Custom && !_readsPicks;

        /// <summary>Hears from an answer whether the other PC reads what is picked by
        /// hand in the view. One that does gets the window's own room beside that, so
        /// the view alone ends a picture made by hand. With the picks in the room too
        /// that PC made the next picture in their size, and half a second later,
        /// when the room followed (<see cref="LinkWatch.Resize"/>), another
        /// one.</summary>
        private void Learn(JsonElement message)
        {
            bool reads = message.TryGetProperty("view", out var view) && view.ValueKind == JsonValueKind.Object && view.TryGetProperty("custom", out _);
            if (reads == _readsPicks) return;
            _readsPicks = reads;
            OnPropertyChanged(nameof(Most)); // the window says its room and what this PC takes again
        }

        public RemotePlayFit Fit
        {
            get => _view.Fit;
            set => Pick(nameof(Fit), value != _view.Fit, view => view.Fit = value);
        }

        /// <summary>How many times its own size the other PC's pointer is
        /// drawn.</summary>
        public double Pointer
        {
            get => _view.Pointer;
            set => Pick(nameof(Pointer), !double.IsNaN(value) && value != _view.Pointer, view => view.Pointer = value);
        }

        public bool Sound
        {
            get => _view.Sound;
            set => Pick(nameof(Sound), value != _view.Sound, view => view.Sound = value);
        }

        /// <summary>0 to 100.</summary>
        public int Volume
        {
            get => _volume;
            set
            {
                if (SetProperty(ref _volume, Math.Clamp(value, 0, 100))) Picked?.Invoke();
            }
        }

        /// <summary>The primary display, whichever that is, and then each one by
        /// its number.</summary>
        public IReadOnlyList<string> Displays =>
            [Strings.Instance.Watch_Display_Primary, .. _displays.Select(d => F(Strings.Instance.Watch_Display_Format, string.Concat(d.Id.Where(char.IsAsciiDigit)), d.Width, d.Height))];

        public bool HasDisplays => _displays.Length > 1;

        /// <summary>The place in <see cref="Displays"/>. A picked display that
        /// is not attached now stays picked, and the primary one shows until it
        /// is back.</summary>
        public int Display
        {
            get => 1 + Array.FindIndex(_displays, d => d.Id == _view.Display);
            set
            {
                if (value < 0 || value > _displays.Length) return;
                Pick(nameof(Display), value != Display, view => view.Display = value == 0 ? "" : _displays[value - 1].Id);
                TakeChoices();
            }
        }

        /// <summary>The display that shows here, without a size until the other PC
        /// has said it.</summary>
        private (string Id, int Width, int Height, int Rate, bool Main) ShownDisplay
            => Display is > 0 and var picked ? _displays[picked - 1] : _displays.FirstOrDefault(d => d.Main);

        /// <summary>The width of the display that shows here by its height, or
        /// null until the other PC has said it.</summary>
        internal double? Proportions
        {
            get
            {
                var shown = ShownDisplay;
                return shown.Width > 0 && shown.Height > 0 ? (double)shown.Width / shown.Height : null;
            }
        }

        /// <summary>Picks something that makes another picture. This PC tries again
        /// to keep up with that, and the other one hears of both
        /// together.</summary>
        private void PickPicture(string name, bool isNew, Action<RemotePlayView> change)
        {
            if (!isNew) return;
            bool wasLess = _most != WatchRoom.All;
            _most = WatchRoom.All;
            Pick(name, true, change);
            if (!wasLess) return;
            OnPropertyChanged(nameof(Most));
            OnPropertyChanged(nameof(LessNote));
        }

        private void Pick(string name, bool isNew, Action<RemotePlayView> change)
        {
            if (!isNew) return;
            var view = _view.Clone();
            change(view);
            _view = view.Normalize();
            OnPropertyChanged(name);
            Tell();
            Picked?.Invoke();
        }

        /// <summary>Tells the other PC the view. While no talk runs, the next
        /// request carries it.</summary>
        private void Tell()
        {
            var view = _view;
            if (_watch?.Say(new JsonObject { ["type"] = "view", ["view"] = JsonSerializer.SerializeToNode(view.ForPage()) }.ToJsonString()) == true) _told = view;
        }

        /// <summary>Takes the other PC's displays.</summary>
        private void Offer(JsonElement message)
        {
            if (!message.TryGetProperty("displays", out var all) || all.ValueKind != JsonValueKind.Array) return;
            // A PadForge up to 7.1.1 does not say what a display shows a second. It sends 120 at most.
            int unsaid = _watch?.MostRate ?? 0;
            _displays = all.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object).Take(MostDisplays)
                .Select(d => (Id: RemotePlayTalk.Text(d, "id"), Whole(d, "width"), Whole(d, "height"), d.TryGetProperty("rate", out _) ? Whole(d, "rate") : unsaid, IsOn(d, "main")))
                .Where(d => !string.IsNullOrEmpty(d.Id)).ToArray();
            OnPropertyChanged(nameof(Displays));
            OnPropertyChanged(nameof(Display));
            OnPropertyChanged(nameof(HasDisplays));
            TakeChoices();
        }

        // ─────────────────────────────────────────────
        //  What comes now
        // ─────────────────────────────────────────────

        /// <summary>Tells the picture that is on the screen, or null while none is.
        /// The window has the player, so it says this.</summary>
        internal Func<WatchShown> OnScreen { get; set; }

        /// <summary>The flyout is open, where <see cref="NowLine"/> can be
        /// read.</summary>
        internal bool SettingsShow
        {
            get => _settingsShow;
            set
            {
                _settingsShow = value;
                CountAnew();
            }
        }

        /// <summary>What came in the last second, for the values that the user
        /// picked. Null while no picture comes, and nothing is counted while nobody
        /// can read it.</summary>
        public string NowLine
        {
            get => _nowLine;
            private set => SetProperty(ref _nowLine, value);
        }

        private bool Counts => _settingsShow && _view.Custom;

        private void CountAnew()
        {
            var every = _settingsShow ? Second : Timeout.InfiniteTimeSpan;
            _counts.Change(every, every);
            _flow = default;
            NowLine = null;
            Count();
        }

        /// <summary>A second has passed, or the first one begins.</summary>
        private void Count()
        {
            if (_settingsShow) LookAtHdr();
            if (!Counts) return; // the flyout may have closed while this was on its way
            NowLine = _flow.Look(Now, _watch?.Numbers ?? default) is { } flow && OnScreen?.Invoke() is { } shown
                ? NowWords(shown, flow.Pictures, flow.Mbit, HdrNow?.Invoke() is { Shows: true }) : null;
        }

        /// <summary>"Now: 2560 x 1600, 240 fps, HEVC, 42 Mbit/s". A small stream has
        /// one decimal more.</summary>
        /// <param name="hdr">The picture came in HDR, which stands behind its
        /// codec.</param>
        internal static string NowWords(WatchShown shown, double pictures, double mbit, bool hdr = false)
            => string.Format(CultureInfo.CurrentUICulture, Strings.Instance.Watch_Now_Format, shown.Width, shown.Height, Math.Round(pictures),
                NameOf(shown.Codec) + (hdr ? " HDR" : ""), mbit.ToString(mbit < 9.95 ? "0.0" : "0", CultureInfo.CurrentUICulture));

        private static bool IsOn(JsonElement message, string name) => message.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        /// <summary>A number from 0 up.</summary>
        private static int Whole(JsonElement message, string name)
            => message.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? Math.Max(n, 0) : 0;
    }
}
