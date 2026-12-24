using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common;
using PadForge.Engine.Common;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.Catalog;
using PadForge.Services.RemotePlay;

namespace PadForge.ViewModels
{
    /// <summary>A device that watches this PC, as the Watching Now card lists
    /// it: where it is, since when, and its two buttons.</summary>
    public sealed class RemotePlayWatcherItem : ObservableObject
    {
        private string _name, _line;

        internal RemotePlayWatcherItem(RemotePlayEntry entry, string line, RemotePlaySessions sessions)
        {
            Id = entry.Id;
            Show(entry, line);
            CanBlock = entry.CanRemember;
            StopCommand = new RelayCommand(() => sessions.Stop(Id));
            BlockCommand = new RelayCommand(() => sessions.Stop(Id, block: true));
        }

        /// <summary>Shows the device as its session has it now.</summary>
        internal void Show(RemotePlayEntry entry, string line)
        {
            Name = ShownText.Clean(entry.Name ?? string.Empty);
            Line = line;
        }

        internal int Id { get; }

        public string Name
        {
            get => _name;
            private set => SetProperty(ref _name, value);
        }

        /// <summary>Where it watches from and since when, that its connection
        /// dropped, and that it may control this PC.</summary>
        public string Line
        {
            get => _line;
            private set => SetProperty(ref _line, value);
        }

        /// <summary>Whether it can be shut out for good: only a device PadForge
        /// will know again.</summary>
        public bool CanBlock { get; }

        public RelayCommand StopCommand { get; }
        public RelayCommand BlockCommand { get; }

        public string StopId => "RemotePlay_Stop_" + Id.ToString(CultureInfo.InvariantCulture);
        public string BlockId => "RemotePlay_Block_" + Id.ToString(CultureInfo.InvariantCulture);

        /// <summary>What a screen reader says for the row in a list.</summary>
        public override string ToString() => Name + ". " + Line;
    }

    /// <summary>A device the user answered for, as the Devices card lists it:
    /// when it last watched, whether it may control this PC, whether it may
    /// watch, and Remove.</summary>
    public sealed class RemotePlayDeviceItem : ObservableObject
    {
        /// <summary>The permissions in the order the box shows them.</summary>
        private static readonly RemotePlayPermission[] s_order = { RemotePlayPermission.Always, RemotePlayPermission.Ask, RemotePlayPermission.Never };

        private readonly RemotePlaySessions _sessions;
        private RemotePlayPermission _permission;
        private bool _control;
        private string _name, _line;
        private ReachWords.Language _language;

        internal RemotePlayDeviceItem(RemotePlayDevice device, string line, RemotePlaySessions sessions)
        {
            _sessions = sessions;
            Id = device.Id;
            Show(device, line);
            RemoveCommand = new RelayCommand(() => sessions.Forget(Id));
        }

        /// <summary>Shows the device as the store holds it now.</summary>
        internal void Show(RemotePlayDevice device, string line)
        {
            Name = ShownText.Clean(device.Name ?? string.Empty);
            Line = line;
            SetProperty(ref _control, device.Input, nameof(Control));
            bool newWords = _language.Follow();
            if (newWords) OnPropertyChanged(nameof(Choices));
            if (!newWords && _permission == device.Permission) return;
            _permission = device.Permission;
            OnPropertyChanged(nameof(Choice));
        }

        internal string Id { get; }

        public string Name
        {
            get => _name;
            private set => SetProperty(ref _name, value);
        }

        /// <summary>Whether it watches now, or when it last did.</summary>
        public string Line
        {
            get => _line;
            private set => SetProperty(ref _line, value);
        }

        public IReadOnlyList<string> Choices => Array.ConvertAll(s_order, p => p switch
        {
            RemotePlayPermission.Always => Strings.Instance.Extras_RemotePlay_Permission_Always,
            RemotePlayPermission.Never => Strings.Instance.Extras_RemotePlay_Permission_Never,
            _ => Strings.Instance.Extras_RemotePlay_Permission_Ask,
        });

        /// <summary>What it may do, as the box's place in
        /// <see cref="Choices"/>. Never also ends its picture.</summary>
        public int Choice
        {
            get => Array.IndexOf(s_order, _permission);
            set
            {
                if (value < 0 || value >= s_order.Length || s_order[value] == _permission) return;
                _permission = s_order[value];
                OnPropertyChanged();
                _sessions.SetPermission(Id, _permission);
            }
        }

        /// <summary>It may also control this PC with touch, mouse and keyboard.
        /// Counts at once, also while it watches.</summary>
        public bool Control
        {
            get => _control;
            set
            {
                if (SetProperty(ref _control, value)) _sessions.SetInput(Id, value);
            }
        }

        public RelayCommand RemoveCommand { get; }

        public string ControlId => "RemotePlay_Control_" + Id;
        public string PermissionId => "RemotePlay_Permission_" + Id;
        public string RemoveId => "RemotePlay_Remove_" + Id;

        /// <summary>What a screen reader says for the row in a list.</summary>
        public override string ToString() => Name + ". " + Line;
    }

    /// <summary>
    /// Remote Play's page: where a device opens it, who asks, who watches, and
    /// what the user decided for each device. Everything follows the sessions'
    /// own news, on the thread the window gave it, and nothing here runs while
    /// nobody asks or watches.
    /// </summary>
    public sealed class RemotePlayPage : ObservableObject
    {
        private readonly DashboardViewModel _d;
        private RemotePlaySessions _sessions;
        private Action<Action> _post;
        private Func<DateTimeOffset> _now = () => DateTimeOffset.Now;
        private int _posted;
        private string _why;
        private bool _https;
        private int _heldPort;

        internal RemotePlayPage(DashboardViewModel owner)
        {
            _d = owner;
        }

        /// <summary>Joins the page to the sessions, once.</summary>
        /// <param name="post">Runs an action on the interface's thread: the
        /// sessions speak on whatever thread a device came in on.</param>
        /// <param name="now">Test seam: the clock of the page's times.</param>
        internal void Attach(RemotePlaySessions sessions, Action<Action> post, Func<DateTimeOffset> now = null)
        {
            _sessions = sessions;
            _post = post;
            if (now != null) _now = now;
            sessions.Changed += OnNews;
            sessions.PauseChanged += OnNews;
            sessions.Store.Changed += OnNews;
            sessions.Store.Loaded += OnNews;
            Refresh();
        }

        /// <summary>One change can come as two pieces of news. One pass takes
        /// in all there are.</summary>
        private void OnNews(object sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref _posted, 1) != 0) return;
            _post(() =>
            {
                Interlocked.Exchange(ref _posted, 0);
                Refresh();
            });
        }

        // ─────────────────────────────────────────────
        //  Who asks, who watches, who is known
        // ─────────────────────────────────────────────

        /// <summary>The devices that wait for an answer, oldest first. The
        /// request card shows the same items.</summary>
        public ObservableCollection<RequestItem> Waiting { get; } = new();
        public bool HasWaiting => Waiting.Count > 0;

        public ObservableCollection<RemotePlayWatcherItem> Watching { get; } = new();
        public bool IsWatched => Watching.Count > 0;

        /// <summary>The names of the devices that watch, in the order they
        /// came.</summary>
        internal List<string> Watchers => Watching.Select(w => w.Name).ToList();

        /// <summary>Devices started to watch, by their names. One that comes
        /// back after its connection dropped did not stop, so it is not said
        /// again.</summary>
        internal event Action<IReadOnlyList<string>> StartedWatching;

        public ObservableCollection<RemotePlayDeviceItem> Devices { get; } = new();
        public bool HasDevices => Devices.Count > 0;

        /// <summary>Brings the page in line with the sessions, and its times
        /// with today. A row stays the same object while its device is there, so
        /// a box the user works in stays as it is.</summary>
        internal void Refresh()
        {
            if (_sessions == null) return;
            var entries = _sessions.Entries;
            var asking = entries.Where(e => e.State == RemotePlayState.Waiting).ToArray();
            for (int i = Waiting.Count - 1; i >= 0; i--)
                if (!asking.Any(Waiting[i].Asks)) Waiting.RemoveAt(i);
            // A question only ever joins at the end, so the ones kept are in order.
            for (int i = 0; i < asking.Length; i++)
                if (i >= Waiting.Count || !Waiting[i].Asks(asking[i])) Waiting.Insert(i, new RequestItem(asking[i], _sessions.Answer));
                else Waiting[i].Propose(asking[i].Input);

            var watching = entries.Where(e => e.State != RemotePlayState.Waiting).ToArray();
            var before = Watching.Select(w => w.Id).ToHashSet();
            RowSync.Sync(Watching, watching, row => row.StopId, e => "RemotePlay_Stop_" + e.Id.ToString(CultureInfo.InvariantCulture),
                (e, _) => new RemotePlayWatcherItem(e, WatchLine(e), _sessions), (row, e, _) => row.Show(e, WatchLine(e)));

            RowSync.Sync(Devices, _sessions.Store.Devices, row => row.Id, d => d.Id,
                (d, _) => new RemotePlayDeviceItem(d, DeviceLine(d, watching), _sessions), (row, d, _) => row.Show(d, DeviceLine(d, watching)));

            OnPropertyChanged(nameof(HasWaiting));
            OnPropertyChanged(nameof(IsWatched));
            OnPropertyChanged(nameof(HasDevices));
            RaiseStatus();

            var started = Watching.Where(w => !before.Contains(w.Id)).Select(w => w.Name).ToList();
            if (started.Count > 0) StartedWatching?.Invoke(started);
        }

        private string WatchLine(RemotePlayEntry e)
        {
            var s = Strings.Instance;
            string line = Format(e.State == RemotePlayState.Interrupted ? s.Extras_RemotePlay_Dropped_Format : s.Extras_RemotePlay_Watch_Format,
                ShownText.Clean(e.Address ?? string.Empty), Moment(e.Started ?? e.Asked));
            return e.Input ? line + " " + s.Extras_RemotePlay_Watch_Control : line;
        }

        private string DeviceLine(RemotePlayDevice d, RemotePlayEntry[] watching)
        {
            var s = Strings.Instance;
            string line = watching.Any(e => e.DeviceId == d.Id) ? s.Extras_RemotePlay_Device_Watching
                : d.LastWatched is { } last ? Format(s.Extras_RemotePlay_Device_Last_Format, Moment(last, s.Answer_When_Today_Format))
                : s.Extras_RemotePlay_Device_Never;
            return d.Peer == null ? line : s.Extras_RemotePlay_Device_PairedPc + " " + line;
        }

        private string Moment(DateTimeOffset when, string today = "{0}") => Moment(when, _now(), today);

        /// <summary>A time of today as "10:30 PM", another day's with its
        /// date.</summary>
        internal static string Moment(DateTimeOffset when, DateTimeOffset now, string today)
        {
            var local = when.ToLocalTime();
            string time = local.ToString("t", CultureInfo.CurrentCulture);
            return local.Date == now.ToLocalTime().Date ? Format(today, time)
                : Format(Strings.Instance.Answer_When_Day_Format, local.ToString("d", CultureInfo.CurrentCulture), time);
        }

        private static string Format(string format, params object[] parts) => string.Format(CultureInfo.CurrentCulture, format, parts);

        // ─────────────────────────────────────────────
        //  The status
        // ─────────────────────────────────────────────

        /// <summary>The status card's line, and the tile's: what keeps devices
        /// away, else who watches.</summary>
        public string StatusLine
        {
            get
            {
                var s = Strings.Instance;
                if (!_d.EnableRemotePlay) return s.Extras_RemotePlay_Status_Off;
                if (!_d.IsEngineOn) return s.Extras_RemotePlay_Status_EngineStopped;
                if (!HasAddress) return _why ?? s.Extras_RemotePlay_Status_Starting;
                if (_sessions?.PausedUntil is { } until) return Format(s.Extras_RemotePlay_Status_Paused_Format, Moment(until));
                if (IsPortHeld) return Format(s.Extras_RemotePlay_Status_PortHeld_Format, _heldPort);
                if (IsWatched) return Format(s.Extras_RemotePlay_Status_Watching_Format, MainWindow.JoinNames(Watchers));
                return s.Extras_RemotePlay_Status_Ready;
            }
        }

        /// <summary>The flame's live state: a device can watch now.</summary>
        public bool IsReady => _d.EnableRemotePlay && _d.IsEngineOn && HasAddress && _sessions?.PausedUntil == null && !IsPortHeld;

        private bool IsPortHeld => _heldPort != 0 && _heldPort == _d.WebControllerPort;

        public bool CanPause => _d.EnableRemotePlay && _sessions?.PausedUntil == null;
        public bool CanResume => _d.EnableRemotePlay && _sessions?.PausedUntil != null;

        private void RaiseStatus()
        {
            OnPropertyChanged(nameof(StatusLine));
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
        }

        /// <summary>The dashboard's settings the status reads.</summary>
        internal void Follow(string changed)
        {
            if (changed is not (nameof(DashboardViewModel.EnableRemotePlay) or nameof(DashboardViewModel.EngineStateKey)
                or nameof(DashboardViewModel.WebControllerPort))) return;
            // Another try starts with nothing known against it.
            if (!_d.EnableRemotePlay) _heldPort = 0;
            RaiseStatus();
        }

        /// <summary>The page's words in the language in use now.</summary>
        internal void RefreshText()
        {
            Refresh();
            RaiseStatus();
        }

        /// <summary>The picture's port another program or Windows holds, or 0
        /// once it opened.</summary>
        internal void ShowHeldPort(int port)
        {
            if (_heldPort == port) return;
            _heldPort = port;
            RaiseStatus();
        }

        private RelayCommand<string> _pauseCommand;
        /// <summary>Pauses for as many hours as its parameter says.</summary>
        public RelayCommand<string> PauseCommand => _pauseCommand ??= new RelayCommand<string>(hours =>
        {
            if (int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out int h)) _sessions?.Pause(TimeSpan.FromHours(h));
        });

        private RelayCommand _resumeCommand;
        public RelayCommand ResumeCommand => _resumeCommand ??= new RelayCommand(() => _sessions?.Resume());

        private RelayCommand _stopAllCommand;
        public RelayCommand StopAllCommand => _stopAllCommand ??= new RelayCommand(() => _sessions?.StopAll());

        // ─────────────────────────────────────────────
        //  The address
        // ─────────────────────────────────────────────

        private string _home, _zeroTier;
        private bool _away;

        /// <summary>What a device opens, or null while there is none: this PC's
        /// address in its own network, or the one in its ZeroTier network where
        /// the user picked that.</summary>
        public string Address { get; private set; }
        public bool HasAddress => Address != null;
        public ImageSource Qr { get; private set; }
        public bool HasQr => Qr != null;

        /// <summary>This PC is in a ZeroTier network, where a device away from
        /// home can open the page as well.</summary>
        public bool HasZeroTier => _zeroTier != null;

        /// <summary>The card shows the address in the ZeroTier network. The
        /// pick is the page's own and is not saved.</summary>
        public bool IsAway
        {
            get => _away && HasZeroTier;
            set
            {
                if (IsAway == value) return;
                _away = value;
                ShowAddress();
            }
        }

        public bool IsAtHome { get => !IsAway; set => IsAway = !value; }

        /// <summary>The address is plain HTTP: a browser there brings no key
        /// PadForge could know it by.</summary>
        public bool IsWithoutHttps => HasAddress && !_https;

        /// <summary>The address comes with the certificate PadForge made, which
        /// no browser knows.</summary>
        public bool BrowserWarns => HasAddress && _https;

        /// <summary>The address as the web listener serves it now, or why it
        /// serves none.</summary>
        /// <param name="zeroTier">The same page at this PC's address in a
        /// ZeroTier network, or null while it is in none.</param>
        internal void ShowAddress(string url, string why, bool https, string zeroTier = null)
        {
            _why = why;
            _https = https;
            (_home, _zeroTier) = (url, zeroTier);
            ShowAddress();
        }

        private void ShowAddress()
        {
            string url = IsAway ? _zeroTier : _home;
            if (Address != url)
            {
                Address = url;
                Qr = url == null ? null : WebControllerServer.RenderQr(url);
                OnPropertyChanged(nameof(Address));
                OnPropertyChanged(nameof(HasAddress));
                OnPropertyChanged(nameof(Qr));
                OnPropertyChanged(nameof(HasQr));
            }
            OnPropertyChanged(nameof(HasZeroTier));
            OnPropertyChanged(nameof(IsAway));
            OnPropertyChanged(nameof(IsAtHome));
            OnPropertyChanged(nameof(IsWithoutHttps));
            OnPropertyChanged(nameof(BrowserWarns));
            RaiseStatus();
        }

        private RelayCommand _copyAddressCommand;
        public RelayCommand CopyAddressCommand => _copyAddressCommand ??= new RelayCommand(() =>
        {
            if (Address == null) return;
            try { ShellLaunch.SetClipboardText(Address); } catch { }
        });

        // ─────────────────────────────────────────────
        //  The rows as catalog entries
        // ─────────────────────────────────────────────

        /// <summary>The rows' controls, for Search and for programs. A program
        /// may stop a picture, and asks the user before it watches another PC.
        /// What gives or takes a right is the user's alone.</summary>
        internal IReadOnlyList<LiveItem> CatalogItems()
        {
            var s = Strings.Instance;
            string watching = s.Extras_RemotePlay_Title + ", " + s.Extras_RemotePlay_Card_Watching;
            string devices = s.Extras_RemotePlay_Title + ", " + s.Extras_RemotePlay_Card_Devices;
            var items = new List<LiveItem>();
            foreach (var w in Watching)
            {
                string id = w.Id.ToString(CultureInfo.InvariantCulture);
                items.Add(new LiveItem("remoteplay/stop/" + id, LiveKind.Action, w.Name + ": " + s.Common_Stop, ReachClass.Free)
                { Read = () => w.Line, Press = () => w.StopCommand.Execute(null), Where = watching });
                if (w.CanBlock)
                    items.Add(new LiveItem("remoteplay/block/" + id, LiveKind.Action, w.Name + ": " + s.Extras_RemotePlay_StopBlock, ReachClass.UsersOwn)
                    { Read = () => w.Line, Where = watching });
            }
            foreach (var d in Devices)
            {
                items.Add(new LiveItem("remoteplay/control/" + d.Id, LiveKind.Setting, d.Name + ": " + s.Extras_RemotePlay_Control, ReachClass.UsersOwn)
                { Read = () => d.Control ? s.Common_On : s.Common_Off, Where = devices });
                items.Add(new LiveItem("remoteplay/permission/" + d.Id, LiveKind.Setting, d.Name + ": " + s.Extras_RemotePlay_Permission, ReachClass.UsersOwn)
                { Read = () => d.Choices[d.Choice], Where = devices });
                items.Add(new LiveItem("remoteplay/remove/" + d.Id, LiveKind.Action, d.Name + ": " + s.Common_Remove, ReachClass.UsersOwn)
                { Read = () => d.Line, Where = devices });
            }
            if (_d.RemoteLink != null)
                foreach (var pc in _d.RemoteLink.TrustedPeers.Where(p => p.CanWatch))
                    items.Add(new LiveItem("remoteplay/watch/" + pc.ShortId, LiveKind.Action, pc.Name + ": " + s.Watch_Button, ReachClass.Asks)
                    { Press = () => pc.WatchCommand.Execute(null), Where = s.Extras_RemotePlay_Title + ", " + s.Watch_Card_Title });
            return items;
        }
    }
}
