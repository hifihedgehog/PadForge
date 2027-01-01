using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;

namespace PadForge.Common.Themes
{
    /// <summary>
    /// The themes PadForge knows and the one place a look is put on (#591).
    ///
    /// There are three kinds beside PadForge's own System, Light and Dark:
    /// the starters inside PadForge, the theme files the user listed, and a
    /// Steam profile's game look. A theme file is listed where it is and
    /// read when it is first asked for (<see cref="ListedFiles{T}"/>), so the
    /// start reads the picked one alone. One on a share is read on a pool
    /// thread and counts as missing until then.
    ///
    /// The look in force is, in this order: the theme the builder is working
    /// on, the active profile's game look, the theme the user picked. Every
    /// member runs on the UI thread, and the events come there.
    /// </summary>
    internal static class ThemeManager
    {
        internal const string StarterPrefix = "Starter:", FilePrefix = "File:", GamePrefix = "Game:";
        private const string ResourcePrefix = "PadForge.Themes.";

        /// <summary>How much of the engine card's fill stands over a
        /// theme's picture, of 255, where the card's text reads over the
        /// picture at that, and the least it takes otherwise
        /// (<see cref="EngineCardAlpha"/>).</summary>
        internal const byte PictureCardAlpha = 118;

        /// <summary>The starters, in the gallery's order.</summary>
        private static readonly string[] StarterSlugs =
        {
            "sonic-blue-blur", "sonic-night-run", "rings-the-one-ring", "rings-map-of-middle-earth",
            "potter-gryffindor", "potter-four-houses", "starwars-opening-crawl", "starwars-dark-side",
            "startrek-lcars", "startrek-starfleet",
        };

        private sealed class ThemeFiles : ListedFiles<ThemeDefinition>
        {
            protected override ThemeDefinition Read(string path) => ThemeFile.Read(path);

            protected override ThemeDefinition Away(string path)
                => new() { Kind = ThemeKind.File, Name = Path.GetFileNameWithoutExtension(path), Path = path, Fault = ThemeFault.Missing };

            protected override ListedState StateOf(ThemeDefinition theme) => theme.Fault switch
            {
                ThemeFault.None => ListedState.Whole,
                ThemeFault.Missing => ListedState.Missing,
                ThemeFault.Unreadable => ListedState.Unreadable,
                _ => ListedState.Other,
            };

            protected override bool Take(Line line, ThemeDefinition theme)
            {
                theme.Id = FilePrefix + line.StoredPath;
                if (theme.Fault != ThemeFault.None)
                {
                    if (!string.IsNullOrEmpty(line.Name)) theme.Name = line.Name;
                    return false;
                }
                bool edited = line.Name != theme.Name;
                line.Name = theme.Name;
                return edited;
            }

            protected override void Tell(bool edited) => FilesChanged(edited);
        }

        private static readonly ThemeFiles _files = new();
        private static List<ThemeDefinition> _starters;
        private static int _stockIndex;
        private static string _selectedId = string.Empty;
        // The picked theme as it was when the look went on, beside the looks
        // that can stand over it.
        private static ThemeDefinition _picked, _gameLook, _preview, _current;
        private static Action _undo;

        /// <summary>Raised after a look is put on.</summary>
        internal static event EventHandler Applied;

        /// <summary>Raised when the list of theme files changes or one of them is read again.</summary>
        internal static event EventHandler ListChanged;

        /// <summary>Raised when the user lists a file or takes one off the
        /// list, and when a file turns out to have another name: the settings
        /// have a change to save. Loading the saved list does not raise
        /// it.</summary>
        internal static event EventHandler ListEdited;

        /// <summary>The theme in force, or null under PadForge's own look.</summary>
        internal static ThemeDefinition Current => _current;

        /// <summary>The picture in force, or null.</summary>
        internal static BitmapSource Picture => _current?.Picture;

        /// <summary>The theme the user picked: empty for System, Light or Dark.</summary>
        internal static string SelectedId => _selectedId;

        /// <summary>PadForge's own look the user picked: 0 System, 1 Light, 2 Dark.</summary>
        internal static int StockIndex => _stockIndex;

        /// <summary>The active profile's game look, when one is in force over the pick.</summary>
        internal static ThemeDefinition GameLook => _gameLook;

        /// <summary>The starters, read from PadForge on first use.</summary>
        internal static IReadOnlyList<ThemeDefinition> Starters
        {
            get
            {
                if (_starters == null)
                {
                    var loaded = new List<ThemeDefinition>();
                    foreach (string slug in StarterSlugs)
                    {
                        var theme = ReadStarter(slug);
                        if (theme != null) loaded.Add(theme);
                    }
                    _starters = loaded;
                }
                return _starters;
            }
        }

        /// <summary>The listed theme files, in the order they were listed.</summary>
        internal static IReadOnlyList<ThemeDefinition> Files => _files.All;

        /// <summary>The list itself, whose way to the files a test
        /// replaces.</summary>
        internal static ListedFiles<ThemeDefinition> Listed => _files;

        private static ThemeDefinition ReadStarter(string slug)
        {
            byte[] data = StarterBytes(slug);
            var theme = data == null ? null : ThemeFile.Parse(data, slug);
            if (theme == null) return null;
            theme.Kind = ThemeKind.Starter;
            theme.Id = StarterPrefix + slug;
            return theme;
        }

        /// <summary>A starter's file as it is inside PadForge: what Save a Copy writes.</summary>
        internal static byte[] StarterBytes(string slug)
        {
            using var stream = typeof(ThemeManager).Assembly.GetManifestResourceStream(ResourcePrefix + slug + ThemeFile.Extension);
            if (stream == null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        // ─────────────────────────────────────────────
        //  The list of theme files
        // ─────────────────────────────────────────────

        /// <summary>Replaces the list from the saved settings. No file is
        /// read here.</summary>
        internal static void LoadRegistry(IEnumerable<(string Name, string Path)> entries)
        {
            _files.Load(entries?.Select(e => (e.Name, (string)null, e.Path)));
            ListChanged?.Invoke(null, EventArgs.Empty);
        }

        internal static List<(string Name, string Path)> SaveRegistry() => _files.Save().ConvertAll(l => (l.Name, l.Path));

        /// <summary>Lists a theme file where it is. Returns its theme, or
        /// null when the file cannot be listed. Listing a file that is
        /// already listed reads it again.</summary>
        internal static ThemeDefinition Register(string filePath) => Register(filePath, out _);

        /// <summary>Lists a theme file where it is, and says why when it
        /// cannot: the file is not there, cannot be read, or holds no theme.</summary>
        internal static ThemeDefinition Register(string filePath, out ThemeFault fault)
        {
            var theme = _files.Register(filePath);
            fault = theme.Fault;
            return fault == ThemeFault.None ? theme : null;
        }

        /// <summary>Takes a theme file off the list. The file stays where it is.</summary>
        internal static void Unregister(string id) => _files.Unregister(StoredPathOf(id));

        /// <summary>The theme of that id among the starters and the listed files, or null.</summary>
        internal static ThemeDefinition Find(string id)
            => id != null && id.StartsWith(StarterPrefix, StringComparison.Ordinal)
                ? Starters.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal))
                : _files.Find(StoredPathOf(id));

        /// <summary>The stored path a file's id holds, or null for an id of
        /// another kind.</summary>
        private static string StoredPathOf(string id)
            => id != null && id.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase) ? id.Substring(FilePrefix.Length) : null;

        /// <summary>The list changed, or a file on it was read again, which
        /// happens on a pool thread when it changed on disk or is on a share.
        /// When it is the picked one the look goes on again, also while a
        /// profile's look or the builder's theme stands over it.</summary>
        private static void FilesChanged(bool edited)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(() => FilesChanged(edited)));
                return;
            }
            ListChanged?.Invoke(null, EventArgs.Empty);
            if (edited) ListEdited?.Invoke(null, EventArgs.Empty);
            if (Find(_selectedId) is { } picked && !ReferenceEquals(picked, _picked)) Reapply();
        }

        // ─────────────────────────────────────────────
        //  Putting a look on
        // ─────────────────────────────────────────────

        /// <summary>Puts on the look the settings name: the stock look of
        /// that index (0 System, 1 Light, 2 Dark), or the theme of that id
        /// over its own base.</summary>
        internal static void Apply(int stockIndex, string themeId)
        {
            _stockIndex = stockIndex;
            _selectedId = themeId ?? string.Empty;
            Reapply();
        }

        /// <summary>The active profile's game look goes on over the user's
        /// pick, and null takes it off.</summary>
        internal static void SetGameLook(ThemeDefinition look)
        {
            if (ReferenceEquals(_gameLook, look)) return;
            _gameLook = look;
            Reapply();
        }

        /// <summary>The theme the builder is working on goes on over
        /// everything, so each change shows on the real pages, and null
        /// takes it off.</summary>
        internal static void SetPreview(ThemeDefinition theme)
        {
            _preview = theme;
            Reapply();
        }

        /// <summary>Whether Windows' high contrast is on. A test gives its own.</summary>
        internal static Func<bool> HighContrastOn = () => SystemParameters.HighContrast;

        private static bool _followsHighContrast;

        /// <summary>Puts the look on again when Windows' high contrast is
        /// turned on or off while PadForge runs, so it stands over a theme
        /// from that moment and the theme is back when it goes.</summary>
        private static void FollowHighContrast()
        {
            if (_followsHighContrast) return;
            _followsHighContrast = true;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        }

        private static void OnSystemParameterChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted) return;
            dispatcher.BeginInvoke(new Action(Reapply));
        }

        private static void Reapply()
        {
            var app = Application.Current;
            if (app == null) return;
            FollowHighContrast();
            _picked = Find(_selectedId);
            ThemeDefinition theme = _preview ?? _gameLook ?? _picked;
            // A picked file that is gone or is no theme: Dark, until it is
            // back. Under high contrast the contrast theme stands over that
            // Dark too.
            bool faulted = theme != null && theme.Fault != ThemeFault.None;
            // Windows' own high contrast colors stand over every look,
            // PadForge's Light and Dark included.
            bool contrast = HighContrastOn();
            bool themed = theme != null && !faulted && !contrast;

            // One redraw for the whole change: while the application's
            // dictionary is between BeginInit and EndInit a changed key
            // tells no one, and EndInit tells every element once.
            var res = app.Resources;
            res.BeginInit();
            try
            {
                _undo?.Invoke();
                _undo = null;

                if (themed) ApplicationThemeManager.Apply(theme.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                else if (contrast) ApplicationThemeManager.Apply(ApplicationTheme.HighContrast);
                else if (faulted || _stockIndex == 2) ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                else if (_stockIndex == 1) ApplicationThemeManager.Apply(ApplicationTheme.Light);
                else ApplicationThemeManager.ApplySystemTheme();

                // Theme applies re-derive the accent from the system color,
                // so the stock look's own tables go on first (#175).
                EmberTheme.ApplyAccent();

                if (themed)
                {
                    Action undoEngine = new ThemeEngine(theme.Seeds).Apply(app);
                    Action undoCard = SetEngineCard(app, theme.Picture, theme.Dark);
                    _undo = () =>
                    {
                        undoCard();
                        undoEngine();
                    };
                }
            }
            finally
            {
                res.EndInit();
            }

            _current = themed ? theme : null;
            ThemeTokens.Instance.Refresh();
            Applied?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>The text on Home's engine card and the floor each holds,
        /// as the engine holds them on a card (ThemeEngine): the state, the
        /// line under it and the stats' numbers, their labels, the measured
        /// rate, and the rate's quiet mark while nothing is measured.</summary>
        private static readonly (string Key, double Floor)[] EngineCardText =
        {
            ("TextFillColorPrimaryBrush", 7.0), ("TextFillColorSecondaryBrush", 5.5), ("TextFillColorTertiaryBrush", 4.5),
            ("ColdBrush", ThemeEngine.TextContrast), ("QuietGlyphBrush", 3.0),
        };

        /// <summary>Home's engine card under a theme: the card's own fill in
        /// force (the engine leaves the key alone, since the card it copies
        /// is no stock color), and translucent while a picture is up, so the
        /// picture shows through it.</summary>
        private static Action SetEngineCard(Application app, BitmapSource picture, bool dark)
        {
            const string key = EmberTheme.HomeEngineCardKey;
            object before = ThemeEngine.IsOwn(app.Resources, key) ? app.Resources[key] : null;
            object inForce = app.TryFindResource("CardBackgroundFillColorDefaultBrush");
            if (picture == null)
            {
                if (inForce != null) app.Resources[key] = inForce;
            }
            else
            {
                Color card = inForce is SolidColorBrush fill ? fill.Color : Color.FromRgb(0x12, 0x19, 0x25);
                Color page = Solid(app.TryFindResource("ApplicationBackgroundBrush"), dark ? Colors.Black : Colors.White);
                var texts = new List<(Color, double)>();
                foreach (var (text, floor) in EngineCardText)
                    if (app.TryFindResource(text) is SolidColorBrush brush) texts.Add((brush.Color, floor));
                byte alpha = EngineCardAlpha(picture, Color.FromRgb(card.R, card.G, card.B), page, texts);
                var through = new SolidColorBrush(Color.FromArgb(alpha, card.R, card.G, card.B));
                through.Freeze();
                app.Resources[key] = through;
            }
            return () =>
            {
                if (before != null) app.Resources[key] = before;
                else app.Resources.Remove(key);
            };
        }

        private static Color Solid(object brush, Color ground)
            => brush is SolidColorBrush solid ? Mix(solid.Color, ground) : ground;

        /// <summary>A color laid over a solid ground, as WPF draws it.</summary>
        private static Color Mix(Color color, Color ground)
        {
            if (color.A == 255) return color;
            double a = color.A / 255.0;
            static byte Channel(byte top, byte under, double share) => (byte)Math.Round(top * share + under * (1 - share));
            return Color.FromRgb(Channel(color.R, ground.R, a), Channel(color.G, ground.G, a), Channel(color.B, ground.B, a));
        }

        /// <summary>
        /// How much of the engine card's fill stands over a picture, of 255:
        /// the approved <see cref="PictureCardAlpha"/> where every text on
        /// the card holds its floor over every pixel of the picture, else
        /// the least that does. A pixel is laid over the page first, then
        /// the card's fill over it. A text holds when its lightness is
        /// outside the range the grounds cover and it reads at its floor on
        /// the nearest of them, which covers every ground between.
        /// </summary>
        internal static byte EngineCardAlpha(BitmapSource picture, Color card, Color page, IReadOnlyList<(Color Text, double Floor)> texts)
        {
            if (picture == null || texts == null || texts.Count == 0) return PictureCardAlpha;
            var bgra = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            int width = bgra.PixelWidth, height = bgra.PixelHeight;
            var pixels = new byte[width * height * 4];
            bgra.CopyPixels(pixels, width * 4, 0);
            // Each pixel over the page, once.
            for (int i = 0; i < pixels.Length; i += 4)
            {
                Color under = Mix(Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]), page);
                pixels[i] = under.B;
                pixels[i + 1] = under.G;
                pixels[i + 2] = under.R;
            }

            bool Holds(byte alpha)
            {
                // The light each channel gives at each value under the card's fill at this alpha.
                double a = alpha / 255.0;
                var red = new double[256];
                var green = new double[256];
                var blue = new double[256];
                for (int v = 0; v < 256; v++)
                {
                    red[v] = 0.2126 * ThemeColor.Linear((byte)Math.Round(card.R * a + v * (1 - a)));
                    green[v] = 0.7152 * ThemeColor.Linear((byte)Math.Round(card.G * a + v * (1 - a)));
                    blue[v] = 0.0722 * ThemeColor.Linear((byte)Math.Round(card.B * a + v * (1 - a)));
                }
                double darkest = double.MaxValue, lightest = double.MinValue;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    double light = red[pixels[i + 2]] + green[pixels[i + 1]] + blue[pixels[i]];
                    if (light < darkest) darkest = light;
                    if (light > lightest) lightest = light;
                }
                foreach (var (text, floor) in texts)
                {
                    double own = ThemeColor.Luminance(text);
                    if (own >= darkest && own <= lightest) return false;
                    double reads = own > lightest ? (own + 0.05) / (lightest + 0.05) : (darkest + 0.05) / (own + 0.05);
                    if (reads < floor) return false;
                }
                return true;
            }

            if (Holds(PictureCardAlpha)) return PictureCardAlpha;
            // More fill only brings every ground nearer the card's own, where
            // the text holds, so the least alpha that holds is found by halves.
            int low = PictureCardAlpha, high = 255;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (Holds((byte)mid)) high = mid; else low = mid;
            }
            return (byte)high;
        }

        /// <summary>The colors a theme's tile is drawn in.</summary>
        internal static ThemeSwatch SwatchOf(ThemeDefinition theme)
            => theme == null || theme.Fault != ThemeFault.None ? ThemeEngine.StockSwatch(true) : new ThemeEngine(theme.Seeds).Swatch();
    }
}
