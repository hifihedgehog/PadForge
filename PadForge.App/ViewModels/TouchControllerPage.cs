using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.TouchController;

namespace PadForge.ViewModels
{
    /// <summary>
    /// What the Touch Controller's page asks of the Touch Controller's
    /// service (#599): its status, Arrange on the screen, and the labels a
    /// pad shows when they follow the mapping. Set once by the input service
    /// (<see cref="TouchControllerServiceActions"/>), as the plugins' part
    /// sets <see cref="DashboardViewModel.PluginActions"/>. Interface thread.
    /// </summary>
    internal interface ITouchControllerPageActions
    {
        TouchControllerStatus Status { get; }
        event EventHandler StatusChanged;
        void ArrangePad(string padId);
        void ArrangeNewPad(TouchControllerStarter starter);
        /// <summary>Ends the Arrange open now as its Cancel does, the pad
        /// left as the store keeps it.</summary>
        void CancelArrange();
        /// <summary>The words each control of <paramref name="pad"/> shows
        /// under Follow the Mapping, null where the mapping names
        /// nothing.</summary>
        IReadOnlyList<string> MappingLabels(TouchControllerPad pad);
    }

    /// <summary>The page's pads (#599), the Touch Controller's store
    /// (TouchControllerPads). A seam, so a test or a picture of the page never
    /// writes the store PadForge.xml keeps.</summary>
    internal interface ITouchControllerPadStore
    {
        List<TouchControllerPad> Ordered();
        TouchControllerPad Find(string id);
        string Save(TouchControllerPad pad);
        bool Delete(string id);
        event Action Changed;
        event Action Reloaded;
    }

    /// <summary>The store PadForge.xml keeps (TouchControllerPads).</summary>
    internal sealed class SharedPadStore : ITouchControllerPadStore
    {
        internal static readonly SharedPadStore Instance = new();
        public List<TouchControllerPad> Ordered() => TouchControllerPads.Ordered();
        public TouchControllerPad Find(string id) => TouchControllerPads.Find(id);
        public string Save(TouchControllerPad pad) => TouchControllerPads.Save(pad);
        public bool Delete(string id) => TouchControllerPads.Delete(id);
        public event Action Changed { add => TouchControllerPads.Changed += value; remove => TouchControllerPads.Changed -= value; }
        public event Action Reloaded { add => TouchControllerPads.Reloaded += value; remove => TouchControllerPads.Reloaded -= value; }
    }

    /// <summary>The service as the page reaches it.</summary>
    internal sealed class TouchControllerServiceActions : ITouchControllerPageActions
    {
        private readonly TouchControllerService _service;
        private readonly MainViewModel _vm;

        internal TouchControllerServiceActions(TouchControllerService service, MainViewModel vm)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        }

        public TouchControllerStatus Status => _service.Status;

        public event EventHandler StatusChanged
        {
            add => _service.StatusChanged += value;
            remove => _service.StatusChanged -= value;
        }

        public void ArrangePad(string padId) => _service.ArrangePad(padId);
        public void ArrangeNewPad(TouchControllerStarter starter) => _service.ArrangeNewPad(starter);
        public void CancelArrange() => _service.ArrangeHost.Cancel();

        public IReadOnlyList<string> MappingLabels(TouchControllerPad pad)
            => PadMappingLabels.Resolve(pad, _service.Device.InstanceGuid, _vm);
    }

    /// <summary>
    /// The Touch Controller's page (#599), beside the settings the core part
    /// keeps on <see cref="DashboardViewModel"/>: the status line and the
    /// flame, the Pads card's rows with their pictures and commands, the
    /// display list, the choices' names, and each card's Reset All. The
    /// Magnifier's page is the precedent (MagnifierItem): an object of the
    /// page's own, owned by the dashboard, its lists in the language in use.
    ///
    /// <para>The rows and their pictures are made only while the page shows,
    /// and once each burst of changes: a pad saved by Arrange, a setting
    /// moved, a look put on. While the page is away nothing here listens to
    /// the store or the look, and the first show after builds them
    /// again.</para>
    /// </summary>
    public sealed class TouchControllerPage : FiniteObservableObject
    {
        private readonly DashboardViewModel _d;
        private readonly Dispatcher _dispatcher;
        private ITouchControllerPageActions _actions;
        private ITouchControllerPadStore _store = SharedPadStore.Instance;
        private bool _pageShown;
        private bool _listening;
        private int _rebuildPosted;

        /// <summary>The well each pad's picture stands in, in layout
        /// units.</summary>
        internal const double PictureWidth = 192, PictureHeight = 120;

        internal TouchControllerPage(DashboardViewModel owner)
        {
            _d = owner;
            _dispatcher = Dispatcher.CurrentDispatcher;
        }

        // ── The service ──

        /// <summary>Joins the page to the service, once, on the interface's
        /// thread. The status as it stands is read at once, since the service
        /// raises nothing for the status it starts with.</summary>
        internal void Attach(ITouchControllerPageActions actions)
        {
            if (_actions != null) _actions.StatusChanged -= OnStatusChanged;
            _actions = actions;
            if (_actions != null) _actions.StatusChanged += OnStatusChanged;
            OnStatusChanged(null, EventArgs.Empty);
        }

        private void OnStatusChanged(object sender, EventArgs e)
        {
            if (!Status.Arranging) Asked(false, null, null);
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(IsShowing));
            OnPropertyChanged(nameof(StatusLine));
        }

        /// <summary>Test seam: the pads' store. The shared store when not
        /// set.</summary>
        internal ITouchControllerPadStore Store
        {
            get => _store;
            set
            {
                bool listening = _listening;
                if (listening) Listen(false);
                _store = value ?? SharedPadStore.Instance;
                if (listening) Listen(true);
                Rebuild();
            }
        }

        /// <summary>Test seam: what Remove asks before it removes a pad that
        /// a profile shows, with the pad's name and the profiles' names. The
        /// page sets PadForge's confirmation. Unset, nothing is
        /// removed.</summary>
        internal Func<string, IReadOnlyList<string>, bool> ConfirmRemove { get; set; }

        /// <summary>Test seam: the scale of the pictures' pixels to the
        /// layout's units, the display's scale under the page. The page sets
        /// it from where it stands.</summary>
        private double _pictureScale = 1.5;
        internal double PictureScale
        {
            get => _pictureScale;
            set
            {
                double v = value > 0 && value <= 8 ? value : 1;
                if (Math.Abs(v - _pictureScale) < 0.001) return;
                _pictureScale = v;
                RedrawPictures();
            }
        }

        // ── The status ──

        /// <summary>What shows, or why nothing does. Without a service,
        /// as on a test's page, the switch alone.</summary>
        internal TouchControllerStatus Status => _actions?.Status
            ?? new TouchControllerStatus(_d.EnableTouchController, _d.TouchControllerPadId, null,
                _d.EnableTouchController ? TouchControllerAbsence.EngineStopped : TouchControllerAbsence.Off,
                false, false, TouchControllerService.DisplayOf(_d.TouchControllerDisplay));

        /// <summary>The flame's live state: the pad is on the screen and
        /// takes touches.</summary>
        public bool IsShowing => Status is { Absence: TouchControllerAbsence.None, Showing: true };

        /// <summary>The status card's line, and the tile's.</summary>
        public string StatusLine => LineOf(Status, _arrangeAsked ? _arrangedName : null);

        /// <summary>The line for <paramref name="status"/>. While Arrange is
        /// open it names the pad arranged, whatever the switch and the pad
        /// shown are: <paramref name="arranged"/> when the page asked for
        /// that Arrange, else the pad shown, which the grip's Arrange
        /// takes.</summary>
        internal static string LineOf(TouchControllerStatus status, string arranged = null)
        {
            var s = Strings.Instance;
            var culture = CultureInfo.CurrentCulture;
            string pad = (status.Arranging ? arranged : null) ?? status.PadName ?? string.Empty;
            string where = DisplayWords(status.Display?.Name);
            return status.Absence switch
            {
                _ when status.Arranging => string.Format(culture, s.Extras_TouchController_Status_Arranging_Format, pad, where),
                TouchControllerAbsence.Off => s.Common_Stopped,
                TouchControllerAbsence.NoPadChosen => s.Extras_TouchController_Status_NoPad,
                TouchControllerAbsence.PadMissing => s.Extras_TouchController_Status_PadMissing,
                TouchControllerAbsence.EngineStopped => s.Extras_TouchController_Status_EngineStopped,
                TouchControllerAbsence.ExclusiveFullScreen => string.Format(culture, s.Extras_TouchController_Status_Exclusive_Format, pad, where),
                _ when status.HiddenToGrip => string.Format(culture, s.Extras_TouchController_Status_Hidden_Format, pad, where),
                _ => string.Format(culture, s.Extras_TouchController_Status_Showing_Format, pad, where),
            };
        }

        /// <summary>A display in a sentence: the primary one, or the
        /// display of that number.</summary>
        internal static string DisplayWords(string name)
        {
            var s = Strings.Instance;
            if (string.IsNullOrEmpty(name)) return s.Extras_TouchController_PrimaryDisplay;
            const string prefix = @"\\.\DISPLAY";
            string number = name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name.Substring(prefix.Length) : name;
            return string.Format(CultureInfo.CurrentCulture, s.Extras_TouchController_Display_Format, number);
        }

        // ── The choices ──

        public IReadOnlyList<string> LabelNames => new[]
        {
            Strings.Instance.Extras_TouchController_Labels_AsWritten,
            Strings.Instance.Extras_TouchController_Labels_None,
            Strings.Instance.Extras_TouchController_Labels_FollowMapping,
        };

        public IReadOnlyList<string> StickNames => new[]
        {
            Strings.Instance.Extras_TouchController_Stick_Floating,
            Strings.Instance.Extras_TouchController_Stick_Fixed,
        };

        public IReadOnlyList<string> DpadNames => new[]
        {
            Strings.Instance.Extras_TouchController_Dpad_Eight,
            Strings.Instance.Extras_TouchController_Dpad_Four,
        };

        private List<ScreenDisplayChoice> _displays;

        /// <summary>The Display box's lines, the Lighting group's list, as
        /// the Crosshair and Magnifier pages show it.</summary>
        public IReadOnlyList<ScreenDisplayChoice> DisplayChoices => _displays ??= ScreenDisplayChoice.ListFor(_d.TouchControllerDisplay);

        /// <summary>A display plugged in or out, or a new language: a new
        /// list when it says anything new. The new list clears the box's
        /// selection, which writes nothing, so the display goes back to the
        /// box after it (MagnifierItem.RefreshDisplays).</summary>
        internal void RefreshDisplays()
        {
            var now = ScreenDisplayChoice.ListFor(_d.TouchControllerDisplay);
            if (_displays != null && _displays.SequenceEqual(now)) return;
            _displays = now;
            OnPropertyChanged(nameof(DisplayChoices));
            OnPropertyChanged(nameof(Display));
            RequestRedraw();
        }

        /// <summary>The Display box's choice: the display's Windows name,
        /// empty for the primary display. Null is the box's selection
        /// cleared by a new list, and changes nothing
        /// (MagnifierItem.Display).</summary>
        public string Display
        {
            get => _d.TouchControllerDisplay;
            set
            {
                if (value == null) return;
                _d.TouchControllerDisplay = value;
            }
        }

        // ── The pads ──

        /// <summary>One row for each pad, in the order Show Touch Controller
        /// Pad steps through (TouchControllerPads.Ordered).</summary>
        public ObservableCollection<TouchControllerPadRow> Pads { get; } = new();

        /// <summary>Whether the store holds no pad: the card says how to make
        /// one.</summary>
        public bool HasNoPads => Pads.Count == 0;

        /// <summary>Whether the page is on the screen. The rows follow the
        /// store and the look only while it is.</summary>
        internal bool PageShown
        {
            get => _pageShown;
            set
            {
                if (_pageShown == value) return;
                _pageShown = value;
                Listen(value);
                if (value)
                {
                    RefreshDisplays();
                    Rebuild();
                }
            }
        }

        private void Listen(bool on)
        {
            if (on == _listening) return;
            _listening = on;
            if (on)
            {
                _store.Changed += RequestRebuild;
                _store.Reloaded += RequestRebuild;
                PadForge.Common.Themes.ThemeTokens.Changed += OnLookChanged;
            }
            else
            {
                _store.Changed -= RequestRebuild;
                _store.Reloaded -= RequestRebuild;
                PadForge.Common.Themes.ThemeTokens.Changed -= OnLookChanged;
            }
        }

        private void OnLookChanged(object sender, EventArgs e) => RequestRedraw();

        /// <summary>Asks for the rows to be made again, once for a burst, on
        /// the interface's thread. Any thread: the store raises its change
        /// on the thread that saved.</summary>
        internal void RequestRebuild()
        {
            if (Interlocked.Exchange(ref _rebuildPosted, 1) != 0) return;
            try { _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunPosted)); }
            catch { Volatile.Write(ref _rebuildPosted, 0); }
        }

        private int _redrawPosted;

        /// <summary>Asks for the pictures to be drawn again, once for a burst
        /// of settings.</summary>
        internal void RequestRedraw()
        {
            if (!_pageShown) return;
            if (Interlocked.Exchange(ref _redrawPosted, 1) != 0) return;
            try { _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunPosted)); }
            catch { Volatile.Write(ref _redrawPosted, 0); }
        }

        private void RunPosted()
        {
            bool rebuild = Interlocked.Exchange(ref _rebuildPosted, 0) != 0;
            bool redraw = Interlocked.Exchange(ref _redrawPosted, 0) != 0;
            if (rebuild) Rebuild();
            else if (redraw) RedrawPictures();
        }

        /// <summary>Test seam: runs what waits, now.</summary>
        internal void Flush() => RunPosted();

        /// <summary>The rows made again from the store: a row that stands for
        /// the same pad keeps its place in the list, so a screen reader and
        /// the keyboard's focus stay on it.</summary>
        internal void Rebuild()
        {
            Volatile.Write(ref _rebuildPosted, 0);
            if (!_pageShown) return;
            var pads = _store.Ordered();
            for (int i = 0; i < pads.Count; i++)
            {
                int at = -1;
                for (int j = i; j < Pads.Count; j++)
                    if (Pads[j].Id == pads[i].Id) { at = j; break; }
                if (at < 0) Pads.Insert(i, new TouchControllerPadRow(this, pads[i]));
                else
                {
                    if (at != i) Pads.Move(at, i);
                    Pads[i].Take(pads[i]);
                }
                Pads[i].Number = i + 1;
            }
            while (Pads.Count > pads.Count) Pads.RemoveAt(Pads.Count - 1);
            OnPropertyChanged(nameof(HasNoPads));
            RefreshPadChoices(pads);
            RedrawPictures();
        }

        /// <summary>Every row's picture drawn again for the settings as they
        /// stand.</summary>
        internal void RedrawPictures()
        {
            Volatile.Write(ref _redrawPosted, 0);
            if (!_pageShown) return;
            foreach (var row in Pads) row.Picture = Draw(row.Pad);
        }

        /// <summary>A pad as the overlay draws it on the display chosen, at
        /// the Size and the Labels set, in the look's tones and the
        /// language's face, shrunk to the well: the core renderer
        /// (PadRenderer) without the hit rule, which would clear everything
        /// between the controls. The controls are drawn at full strength so
        /// a pad is told by its picture whatever the Opacity.</summary>
        internal BitmapSource Draw(TouchControllerPad pad)
        {
            if (pad == null) return null;
            try
            {
                var display = TouchControllerService.DisplayOf(_d.TouchControllerDisplay);
                double dw = display.Width > 0 ? display.Width : 1920, dh = display.Height > 0 ? display.Height : 1080;
                double w = PictureWidth, h = PictureWidth * dh / dw;
                if (h > PictureHeight) { h = PictureHeight; w = PictureHeight * dw / dh; }
                int pw = Math.Max(1, (int)Math.Round(w * _pictureScale)), ph = Math.Max(1, (int)Math.Round(h * _pictureScale));
                var placement = PadPlacement.Place(PadPlacement.Read(pad), pw, ph, _d.TouchControllerSize);
                var scene = new PadScene(pad, placement, pw, ph);
                var mode = _d.TouchControllerLabels;
                IReadOnlyList<string> following = mode == TouchControllerLabels.FollowMapping ? _actions?.MappingLabels(pad) : null;
                var labels = PadLabels.For(pad, mode, following);
                for (int i = 0; i < scene.Count && i < labels.Length; i++) scene.Labels[i] = labels[i];
                scene.Face = TextFaces.OwnNameFace(LanguageCatalog.Resolve(CultureInfo.CurrentUICulture));
                scene.Palette = PadPalette.OfLook();
                // The picture's pixels for each DIP, so its labels are no
                // smaller than the overlay's, fitted once before drawing.
                scene.PixelsPerDip = _pictureScale;
                scene.FitLabels();
                return PadRenderer.RenderBitmap(scene, null, new PadPixelRect(0, 0, pw, ph),
                    new PadRenderOptions { Opacity = 1, HitFill = false });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        // ── Pad Shown ──

        private List<TouchControllerPadChoice> _padChoices;

        /// <summary>Pad Shown's lines: None, then each pad by name in the
        /// rows' order, a name that repeats told apart by its place, and the
        /// chosen pad's id while no pad has it (a pad removed in another
        /// profile, or gone with a settings load), so the box still says what
        /// the profile holds.</summary>
        public IReadOnlyList<TouchControllerPadChoice> PadChoices => _padChoices ??= ChoicesOf(_store.Ordered());

        private List<TouchControllerPadChoice> ChoicesOf(List<TouchControllerPad> pads)
        {
            var s = Strings.Instance;
            var list = new List<TouchControllerPadChoice> { new(string.Empty, s.Extras_TouchController_PadNone) };
            var seen = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var pad in pads)
            {
                string name = pad.Name ?? string.Empty;
                seen[name] = seen.TryGetValue(name, out int n) ? n + 1 : 1;
                string label = seen[name] == 1 ? name
                    : string.Format(CultureInfo.CurrentCulture, s.Extras_TouchController_PadRepeat_Format, name, seen[name]);
                list.Add(new TouchControllerPadChoice(pad.Id, label));
            }
            string chosen = _d.TouchControllerPadId ?? string.Empty;
            if (chosen.Length > 0 && !list.Any(c => c.Id == chosen))
                list.Add(new TouchControllerPadChoice(chosen, s.Extras_TouchController_PadGone));
            return list;
        }

        /// <summary>A new list when it says anything new. The new list clears
        /// the box's selection, which writes nothing (see
        /// <see cref="PadShown"/>), so the choice goes back to the box after
        /// it, as the Display box's does.</summary>
        internal void RefreshPadChoices(List<TouchControllerPad> pads = null)
        {
            var now = ChoicesOf(pads ?? _store.Ordered());
            if (_padChoices != null && _padChoices.SequenceEqual(now)) return;
            _padChoices = now;
            OnPropertyChanged(nameof(PadChoices));
            OnPropertyChanged(nameof(PadShown));
        }

        /// <summary>Pad Shown: the profile's pad by its id, empty for None.
        /// Null is the box's selection cleared by a new list, and changes
        /// nothing.</summary>
        public string PadShown
        {
            get => _d.TouchControllerPadId;
            set
            {
                if (value == null) return;
                _d.TouchControllerPadId = value;
            }
        }

        // ── What a row asks ──

        internal bool IsChosen(string id) => !string.IsNullOrEmpty(id) && _d.TouchControllerPadId == id;

        internal void Arrange(TouchControllerPadRow row) => AskArrange(row.Id, row.Name, () => _actions.ArrangePad(row.Id));

        // The Arrange the page asked for: the pad's id (none for New Pad's
        // pad) and its name, kept while that Arrange is open.
        private bool _arrangeAsked;
        private string _arrangedId, _arrangedName;

        private void Asked(bool asked, string id, string name)
        {
            _arrangeAsked = asked;
            _arrangedId = id;
            _arrangedName = name;
        }

        /// <summary>Asks the service for an Arrange of the pad named. The
        /// page keeps which pad that is only when the Arrange opens, since
        /// the service opens none while one is open.</summary>
        private void AskArrange(string id, string name, Action ask)
        {
            if (_actions == null) return;
            bool open = Status.Arranging;
            if (!open) Asked(true, id, name);
            ask();
            if (!open && !Status.Arranging) Asked(false, null, null);
            OnPropertyChanged(nameof(StatusLine));
        }

        /// <summary>The id of the pad the Arrange open now holds: the pad the
        /// page asked for, else the pad shown, which the grip's Arrange
        /// takes. Null while no Arrange is open, and for New Pad's
        /// pad.</summary>
        internal string ArrangedId => !Status.Arranging ? null : _arrangeAsked ? _arrangedId : Status.PadId;

        /// <summary>Ends the Arrange of the pad <paramref name="id"/> as a
        /// Cancel, before the page renames or removes that pad, so its Done
        /// cannot write the pad back over the change.</summary>
        private void CancelArrangeOf(string id)
        {
            if (!string.IsNullOrEmpty(id) && ArrangedId == id) _actions?.CancelArrange();
        }

        /// <summary>A copy of the pad under a new id, named as the copy of
        /// it, at most 40 characters as the store keeps a name.</summary>
        internal string Duplicate(TouchControllerPadRow row)
        {
            var pad = _store.Find(row.Id);
            if (pad == null) return null;
            var copy = pad.Clone();
            copy.Id = null;
            copy.Name = NameWithin(string.Format(CultureInfo.CurrentCulture, Strings.Instance.Extras_TouchController_CopyName_Format, pad.Name));
            string id = _store.Save(copy);
            Rebuild();
            return id;
        }

        /// <summary>A new name for the pad, as the store keeps names: trimmed
        /// and at most 40 characters. An empty name puts the old one
        /// back.</summary>
        internal void Rename(TouchControllerPadRow row, string name)
        {
            string wanted = NameWithin(name);
            var pad = _store.Find(row.Id);
            if (pad == null || wanted.Length == 0 || wanted == pad.Name)
            {
                row.Take(pad ?? row.Pad);
                return;
            }
            CancelArrangeOf(row.Id);
            pad.Name = wanted;
            _store.Save(pad);
            Rebuild();
        }

        /// <summary>A name as the store keeps it, or empty when nothing of it
        /// is kept.</summary>
        internal static string NameWithin(string name) => TouchControllerPadRules.TypedName(name);

        /// <summary>Removes the pad. A pad a profile shows is removed only
        /// when the user says so, since those profiles then show no pad, and
        /// the profile in force then shows None. An Arrange open on the pad
        /// ends first, as a Cancel. True when it was removed.</summary>
        internal bool Remove(TouchControllerPadRow row)
        {
            string id = row.Id;
            var showing = ProfilesShowing(id);
            if (showing.Count > 0 && ConfirmRemove?.Invoke(row.Name, showing) != true) return false;
            CancelArrangeOf(id);
            bool removed = _store.Delete(id);
            if (removed && _d.TouchControllerPadId == id) _d.TouchControllerPadId = string.Empty;
            Rebuild();
            return removed;
        }

        /// <summary>The profiles that show the pad: the profile in force by
        /// the page's own setting, every other profile by what it keeps, and
        /// Default by its snapshot while another profile is in force. Each
        /// once, by name, Default by its word.</summary>
        internal IReadOnlyList<string> ProfilesShowing(string id)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(id)) return names;
            string active = SettingsManager.ActiveProfileId;
            string defaultName = Strings.Instance.Profile_Default;
            var profiles = SettingsManager.Profiles?.ToList() ?? new List<ProfileData>();
            void Add(string name)
            {
                if (!string.IsNullOrEmpty(name) && !names.Contains(name, StringComparer.CurrentCultureIgnoreCase)) names.Add(name);
            }
            if (_d.TouchControllerPadId == id)
                Add(active == null ? defaultName : profiles.FirstOrDefault(p => p?.Id == active)?.Name ?? defaultName);
            if (active != null && SettingsManager.PendingDefaultSnapshot?.TouchControllerPadId == id) Add(defaultName);
            foreach (var p in profiles)
                if (p != null && p.Id != active && p.TouchControllerPadId == id) Add(p.Name);
            return names;
        }

        // ── New Pad ──

        private RelayCommand<string> _newPadCommand;

        /// <summary>New Pad: a pad from the starter named, arranged on the
        /// screen. Saved with Done, it is the pad that shows.</summary>
        public RelayCommand<string> NewPadCommand => _newPadCommand ??= new RelayCommand<string>(name =>
        {
            if (Enum.TryParse(name, out TouchControllerStarter starter) && Enum.IsDefined(starter))
                AskArrange(null, TouchControllerStarters.NameOf(starter), () => _actions.ArrangeNewPad(starter));
        });

        public string StarterFullGamepad => TouchControllerStarters.NameOf(TouchControllerStarter.FullGamepad);
        public string StarterRacing => TouchControllerStarters.NameOf(TouchControllerStarter.Racing);
        public string StarterHandheld => TouchControllerStarters.NameOf(TouchControllerStarter.Handheld);
        public string StarterTouchArea => TouchControllerStarters.NameOf(TouchControllerStarter.TouchArea);

        // ── Reset All, one for each card ──

        internal static readonly string[] LookSettings =
        {
            nameof(DashboardViewModel.TouchControllerOpacityPercent), nameof(DashboardViewModel.TouchControllerFadeIdleSeconds),
            nameof(DashboardViewModel.TouchControllerFadeWhileOtherPlays), nameof(DashboardViewModel.TouchControllerSizePercent),
            nameof(DashboardViewModel.TouchControllerLabelsIndex),
        };

        internal static readonly string[] FeelSettings =
        {
            nameof(DashboardViewModel.TouchControllerNewSticksIndex), nameof(DashboardViewModel.TouchControllerNewDpadsIndex),
            nameof(DashboardViewModel.TouchControllerSlideBetweenButtons), nameof(DashboardViewModel.TouchControllerPressSound),
            nameof(DashboardViewModel.TouchControllerPressRumble),
        };

        internal static readonly string[] DisplaySettings =
        {
            nameof(DashboardViewModel.TouchControllerDisplay), nameof(DashboardViewModel.TouchControllerHideFromRecordings),
        };

        private RelayCommand _resetLook, _resetFeel, _resetDisplay;
        public RelayCommand ResetLookCommand => _resetLook ??= new RelayCommand(() => ResetAll(LookSettings));
        public RelayCommand ResetFeelCommand => _resetFeel ??= new RelayCommand(() => ResetAll(FeelSettings));
        public RelayCommand ResetDisplayCommand => _resetDisplay ??= new RelayCommand(() => ResetAll(DisplaySettings));

        private void ResetAll(IEnumerable<string> names)
        {
            foreach (string name in names) _d.ResetSettingCommand.Execute(name);
        }

        // ── Following the dashboard ──

        /// <summary>A dashboard setting changed: the rows' choice, the
        /// status without a service, and the pictures follow.</summary>
        internal void Follow(string name)
        {
            switch (name)
            {
                case nameof(DashboardViewModel.TouchControllerPadId):
                    foreach (var row in Pads) row.RaiseChosen();
                    // Away, the list is made again when it is next read: a
                    // profile switch with the page closed reads no pads.
                    if (_pageShown) RefreshPadChoices();
                    else _padChoices = null;
                    OnPropertyChanged(nameof(PadShown));
                    if (_actions == null) OnStatusChanged(null, EventArgs.Empty);
                    break;
                case nameof(DashboardViewModel.EnableTouchController):
                    if (_actions == null) OnStatusChanged(null, EventArgs.Empty);
                    break;
                case nameof(DashboardViewModel.TouchControllerDisplay):
                    if (_displays != null && !_displays.Any(c => c.Id == _d.TouchControllerDisplay)) RefreshDisplays();
                    OnPropertyChanged(nameof(Display));
                    RequestRedraw();
                    break;
                case nameof(DashboardViewModel.TouchControllerSize):
                case nameof(DashboardViewModel.TouchControllerLabels):
                    RequestRedraw();
                    break;
            }
        }

        /// <summary>A new language: the choices' names, the status line, the
        /// display list and the pictures' words.</summary>
        internal void RefreshText()
        {
            OnPropertyChanged(nameof(LabelNames));
            OnPropertyChanged(nameof(StickNames));
            OnPropertyChanged(nameof(DpadNames));
            OnPropertyChanged(nameof(StatusLine));
            OnPropertyChanged(nameof(StarterFullGamepad));
            OnPropertyChanged(nameof(StarterRacing));
            OnPropertyChanged(nameof(StarterHandheld));
            OnPropertyChanged(nameof(StarterTouchArea));
            if (_displays != null) RefreshDisplays();
            if (_pageShown) RefreshPadChoices();
            else _padChoices = null;
            RequestRedraw();
        }
    }

    /// <summary>One line of Pad Shown (#599): a pad's id, empty for None,
    /// and its name. A record, so two lists compare by what they
    /// say.</summary>
    public sealed record TouchControllerPadChoice(string Id, string Label)
    {
        /// <summary>What a screen reader says for the line.</summary>
        public override string ToString() => Label;
    }

    /// <summary>
    /// One pad on the Touch Controller's page (#599): its picture, its name
    /// typed over in place, whether it is the pad that shows, and Arrange,
    /// Duplicate and Remove. Its controls' ids carry the row's number, never
    /// the pad's name, as a crosshair's card does.
    /// </summary>
    public sealed class TouchControllerPadRow : FiniteObservableObject
    {
        private readonly TouchControllerPage _page;

        internal TouchControllerPadRow(TouchControllerPage page, TouchControllerPad pad)
        {
            _page = page;
            Pad = pad;
            _name = pad.Name ?? string.Empty;
        }

        internal TouchControllerPad Pad { get; private set; }

        public string Id => Pad.Id;

        /// <summary>The pad as the store has it now.</summary>
        internal void Take(TouchControllerPad pad)
        {
            if (pad == null) return;
            Pad = pad;
            _name = pad.Name ?? string.Empty;
            OnPropertyChanged(nameof(Name));
        }

        private string _name;

        /// <summary>The pad's name. A typed name is kept when the box loses
        /// the focus or Enter is pressed.</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (value == _name) return;
                _page.Rename(this, value);
            }
        }

        /// <summary>Whether this pad is the one the Touch Controller shows,
        /// in the profile in force: the row's one mark. Pad Shown, at the
        /// card's top, chooses it.</summary>
        public bool IsChosen => _page.IsChosen(Id);

        internal void RaiseChosen() => OnPropertyChanged(nameof(IsChosen));

        private BitmapSource _picture;

        /// <summary>The pad drawn by the overlay's own renderer.</summary>
        public BitmapSource Picture
        {
            get => _picture;
            internal set => SetProperty(ref _picture, value);
        }

        private int _number;

        /// <summary>The row's place in the list, from 1.</summary>
        public int Number
        {
            get => _number;
            internal set
            {
                if (!SetProperty(ref _number, value)) return;
                OnPropertyChanged(nameof(NameId));
                OnPropertyChanged(nameof(ArrangeId));
                OnPropertyChanged(nameof(DuplicateId));
                OnPropertyChanged(nameof(RemoveId));
            }
        }

        public string NameId => "TouchController_PadName_" + _number;
        public string ArrangeId => "TouchController_PadArrange_" + _number;
        public string DuplicateId => "TouchController_PadDuplicate_" + _number;
        public string RemoveId => "TouchController_PadRemove_" + _number;

        private RelayCommand _arrange, _duplicate, _remove;
        public RelayCommand ArrangeCommand => _arrange ??= new RelayCommand(() => _page.Arrange(this));
        public RelayCommand DuplicateCommand => _duplicate ??= new RelayCommand(() => _page.Duplicate(this));
        public RelayCommand RemoveCommand => _remove ??= new RelayCommand(() => _page.Remove(this));

        /// <summary>What a screen reader says for the row.</summary>
        public override string ToString() => _name;
    }

    /// <summary>The Touch Controller's page (#599): its own object, as the
    /// Magnifier's is, beside the settings this view model keeps.</summary>
    public partial class DashboardViewModel
    {
        private TouchControllerPage _touchControllerPage;

        /// <summary>The status, the pads' rows and the lists of the Touch
        /// Controller's page.</summary>
        public TouchControllerPage TouchControllerPage => _touchControllerPage ??= new TouchControllerPage(this);
    }
}
