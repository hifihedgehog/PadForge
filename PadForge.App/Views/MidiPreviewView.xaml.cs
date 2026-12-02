using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views
{
    /// <summary>
    /// MIDI preview showing a piano keyboard for notes and vertical sliders for CCs.
    /// Dynamically generated from MidiSlotConfig (StartNote, NoteCount, StartCc, CcCount).
    /// </summary>
    public partial class MidiPreviewView : UserControl, IPictureWithPick
    {
        public event EventHandler<string> ControllerElementRecordRequested;

        /// <summary>Raised when the sliders and the keys were laid out
        /// again (#574).</summary>
        public event EventHandler PickBoundsChanged;

        private PadViewModel _vm;

        // Input mode (issue #128): the same control reused on the Devices
        // page to visualize a MIDI INPUT device's live state. No PadViewModel,
        // no MidiConfig window, no click-to-record — the full 0-127 namespace
        // is laid out wrapped into octave rows and driven from a live
        // MidiInputState supplied by the caller each render frame.
        /// <summary>Which slice of the MIDI namespace an input-mode preview
        /// renders. Split so the Devices page can place normal-size section
        /// headers OUTSIDE the Viewbox (an in-canvas label would scale down
        /// with the keys and become unreadable).</summary>
        public enum InputSection { Notes, Ccs }

        private bool _inputMode;
        private InputSection _inputSection;
        private Func<MidiInputState> _inputSource;

        private bool _dirty;
        private bool _layoutBuilt;
        private Wpf.Ui.Appearance.ApplicationTheme? _lastTheme;
        // The look the layout was built in (#591): the CC fills and the keys'
        // pressed brushes are that look's, so a look put on while the view
        // shows builds it again.
        private int _builtLook;

        // Colors — pre-cached dark/light variants (zero per-frame allocation)
        private static bool IsDarkTheme =>
            PadForge.Common.EmberTheme.DarkGround;

        private static SolidColorBrush F(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }

        // Ember (#175): output preview surface, pressed states light ember.
        private static Brush AccentBrush => PadForge.Common.Themes.ThemeLook.AccentBrush;
        private static readonly Brush _dimD = F(0x60,0x60,0x60), _dimL = F(0xA0,0xA0,0xA0);
        private static readonly Brush _bgD = F(0x2D,0x2D,0x2D), _bgL = F(0xE0,0xE0,0xE0);
        private static readonly Brush _lblD = F(0xBB,0xBB,0xBB), _lblL = F(0x50,0x50,0x50);
        private static readonly Brush _wkD = F(0xF0,0xF0,0xF0), _wkL = F(0xFF,0xFF,0xFF);
        private static readonly Brush _bkD = F(0x20,0x20,0x20), _bkL = F(0x40,0x40,0x40);
        private static readonly Brush _kbD = F(0x40,0x40,0x40), _kbL = F(0xB0,0xB0,0xB0);

        private static Brush DimBrush => IsDarkTheme ? _dimD : _dimL;
        private static Brush BgBrush => IsDarkTheme ? _bgD : _bgL;
        private static Brush LabelBrush => IsDarkTheme ? _lblD : _lblL;
        private static Brush WhiteKeyBrush => IsDarkTheme ? _wkD : _wkL;
        private static Brush WhiteKeyPressedBrush => PadForge.Common.Themes.ThemeLook.AccentLightBrush;
        private static Brush BlackKeyBrush => IsDarkTheme ? _bkD : _bkL;
        private static Brush BlackKeyPressedBrush => PadForge.Common.Themes.ThemeLook.AccentDeepBrush;
        private static Brush KeyBorderBrush => IsDarkTheme ? _kbD : _kbL;
        private static Brush HoverBrush => PadForge.Common.Themes.ThemeLook.AccentLightBrush;
        private static Brush FlashBrush => PadForge.Common.Themes.ThemeLook.AccentFlashBrush;
        // Relative-encoder pulse flash (input mode): the whole CC bar lights
        // green on an up detent, orange on a down detent (issue #128).
        private static readonly Brush CcUpPulseBrush = F(0x33,0xC0,0x55);
        private static readonly Brush CcDownPulseBrush = F(0xE0,0x88,0x2A);

        // Ember bloom (#175 glow sweep): pressed keys and live CC fills carry
        // a static DropShadowEffect, attached alongside the brush swap and
        // detached when unlit. Frozen and shared, never animated. Encoder
        // pulse floods keep their own colors and stay glowless.
        private static System.Windows.Media.Effects.DropShadowEffect EmberGlow => PadForge.Common.Themes.ThemeLook.Glow(12, 0.5);

        private static void SetGlow(UIElement element, System.Windows.Media.Effects.DropShadowEffect glow)
        {
            if (!ReferenceEquals(element.Effect, glow))
                element.Effect = glow;
        }

        // Pulse latch (input mode): a detent's button pulse is only ~24 ms,
        // too brief to see, so the preview holds the flash this long.
        private const long PulseLatchMs = 180;
        private readonly long[] _ccUpLitUntil = new long[MidiInputState.CcCount];
        private readonly long[] _ccDownLitUntil = new long[MidiInputState.CcCount];

        // Layout constants
        private const double WhiteKeyWidth = 28;
        private const double WhiteKeyHeight = 120;
        private const double BlackKeyWidth = 18;
        private const double BlackKeyHeight = 75;
        private const double CcBarWidth = 20;
        private const double CcBarHeight = 100;
        private const double SectionGap = 20;
        private const double LabelHeight = 16;
        private const double LayoutPadding = 12;

        // Note layout: which notes in an octave are white keys
        // 0=C, 1=C#, 2=D, 3=D#, 4=E, 5=F, 6=F#, 7=G, 8=G#, 9=A, 10=A#, 11=B
        private static readonly bool[] IsBlackKey = { false, true, false, true, false, false, true, false, true, false, true, false };

        // Which chromatic positions are black: 1, 3, 6, 8, 10

        // Widget tracking
        private readonly List<PianoKeyWidget> _keyWidgets = new();
        private readonly List<CcSliderWidget> _ccWidgets = new();

        // Flash state
        private System.Windows.Threading.DispatcherTimer _flashTimer;
        private string _flashTarget;
        private bool _flashOn;

        private readonly PadForge.Common.RenderingSubscription _frames;


        public MidiPreviewView()

        {
            InitializeComponent();
            // Frames ride the view's visibility and the window's too: hidden
            // or in the tray, no Rendering handler is attached (RenderingSubscription).
            _frames = new PadForge.Common.RenderingSubscription(this, OnRendering);
            // Rendering rides tree presence, matching MousePreviewControl. A
            // ctor-lifetime subscription to the STATIC CompositionTarget.Rendering
            // roots the view forever and keeps its per-frame callback
            // invalidating layout even when the hosting page is swapped out.
            // See the note in ControllerSchematicView for the measurement.
            Loaded += (s, e) =>
            {
                _frames.Wanted = true;
            };
            Unloaded += (s, e) => _frames.Wanted = false;
            // The section titles are copied into the canvas as text, and the
            // page that holds the picture is kept, so a language switch
            // redraws it. Held weakly by Strings.
            Strings.CultureChanged += OnCultureChanged;
        }

        /// <summary>Redraws once every handler of the switch has run, as the
        /// keyboard picture does.</summary>
        private void OnCultureChanged()
            => Dispatcher.BeginInvoke(new Action(() => { if (_layoutBuilt) RebuildLayout(); }));

        public void Bind(PadViewModel vm)
        {
            if (_vm != null)
            {
                _vm.PropertyChanged -= OnVmPropertyChanged;
                _vm.MidiConfig.PropertyChanged -= OnMidiConfigPropertyChanged;
            }

            _vm = vm;

            if (_vm != null)
            {
                _frames.Wanted = true;
                _vm.PropertyChanged += OnVmPropertyChanged;
                _vm.MidiConfig.PropertyChanged += OnMidiConfigPropertyChanged;
                RebuildLayout();
            }
        }

        public void Unbind()
        {
            _frames.Wanted = false;
            if (_vm != null)
            {
                _vm.PropertyChanged -= OnVmPropertyChanged;
                _vm.MidiConfig.PropertyChanged -= OnMidiConfigPropertyChanged;
            }
            _vm = null;
            _layoutBuilt = false;
            // A record-flash mid-teardown would leave its DispatcherTimer
            // ticking against a dead view.
            UpdateFlashTarget(null);
        }

        /// <summary>Drives the preview from a live MIDI INPUT state (full
        /// 0-127 namespace, wrapped). Renders one <paramref name="section"/>
        /// (notes or CCs) with no in-canvas title. <paramref name="source"/>
        /// is polled each render frame and may return null until the first
        /// message.</summary>
        public void BindInput(Func<MidiInputState> source, InputSection section)
        {
            Unbind();
            _inputMode = true;
            _inputSection = section;
            _inputSource = source;
            _frames.Wanted = true;
            RebuildLayout();
        }

        public void UnbindInput()
        {
            _frames.Wanted = false;
            _inputMode = false;
            _inputSource = null;
            _layoutBuilt = false;
            MidiCanvas.Children.Clear();
            _keyWidgets.Clear();
            _ccWidgets.Clear();
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PadViewModel.MidiOutputSnapshot))
            {
                _dirty = true;
                return;
            }

            if (e.PropertyName == nameof(PadViewModel.OutputType))
            {
                Dispatcher.Invoke(RebuildLayout);
                return;
            }

            if (e.PropertyName == nameof(PadViewModel.CurrentRecordingTarget))
            {
                Dispatcher.Invoke(() => UpdateFlashTarget(_vm?.CurrentRecordingTarget));
                return;
            }
        }

        private void OnMidiConfigPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            Dispatcher.Invoke(RebuildLayout);
        }

        // ─────────────────────────────────────────────
        //  Layout construction
        // ─────────────────────────────────────────────

        private void RebuildLayout()
        {
            MidiCanvas.Children.Clear();
            _keyWidgets.Clear();
            _ccWidgets.Clear();
            _layoutBuilt = false;

            if (_inputMode)
            {
                BuildInputLayout();
                return;
            }

            if (_vm == null || _vm.OutputType != VirtualControllerType.Midi) return;
            var mc = _vm.MidiConfig;

            double x = LayoutPadding;
            double topY = LayoutPadding;
            // Where the section titles end. With one control or one note the
            // bars and keys alone are narrower than "CC Outputs".
            double titlesRight = 0;

            // ── CC Sliders section ──
            if (mc.CcCount > 0)
            {
                var ccLabel = CreateLabel(Strings.Instance.Preview_CCOutputs, x, topY);
                MidiCanvas.Children.Add(ccLabel);
                titlesRight = Math.Max(titlesRight, x + WidthOf(ccLabel));
                topY += LabelHeight + 4;

                var ccNumbers = mc.GetCcNumbers();
                for (int i = 0; i < mc.CcCount; i++)
                {
                    var w = CreateCcSlider(i, ccNumbers[i], x, topY);
                    _ccWidgets.Add(w);
                    x += CcBarWidth + 6;
                }

                topY += CcBarHeight + LabelHeight + SectionGap;
            }

            // ── Piano Keyboard section ──
            if (mc.NoteCount > 0)
            {
                double pianoX = LayoutPadding;
                var pianoLabel = CreateLabel(Strings.Instance.Preview_NoteOutputs, pianoX, topY);
                MidiCanvas.Children.Add(pianoLabel);
                titlesRight = Math.Max(titlesRight, pianoX + WidthOf(pianoLabel));
                topY += LabelHeight + 4;

                var noteNumbers = mc.GetNoteNumbers();
                BuildPianoKeys(noteNumbers, pianoX, topY);

                // Calculate piano width for canvas sizing
                double pianoWidth = WhiteKeys(noteNumbers).Count * WhiteKeyWidth;
                x = Math.Max(x, pianoX + pianoWidth + LayoutPadding);
                topY += WhiteKeyHeight + LabelHeight + 4;
            }

            MidiCanvas.Width = Math.Max(x, titlesRight) + LayoutPadding;
            MidiCanvas.Height = topY + LayoutPadding;
            _layoutBuilt = true;
            _lastTheme = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme();
            _builtLook = PadForge.Common.Themes.ThemeLook.Version;
            _dirty = true;
            PickBoundsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The width a label's words take on one line.</summary>
        private static double WidthOf(TextBlock label)
        {
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width;
        }

        /// <summary>Where a target's control is drawn (#574): a control's
        /// slider, or a note's key. Neither is round.</summary>
        public bool TryGetPickBounds(string target, out Rect bounds, out bool round)
        {
            bounds = default;
            round = false;
            if (!_layoutBuilt || string.IsNullOrEmpty(target)) return false;
            Shape part = null;
            foreach (var w in _ccWidgets)
                if (target == $"MidiCC{w.CcIndex}" || target == $"MidiCC{w.CcIndex}Neg") { part = w.Background; break; }
            if (part == null)
                foreach (var w in _keyWidgets)
                    if (target == w.FlashName) { part = w.Rect; break; }
            return part != null && PicturePick.TryMap(part, this, PicturePick.OwnRect(part), out bounds);
        }

        // ─────────────────────────────────────────────
        //  Input-mode layout — full 0-127 namespace, wrapped
        // ─────────────────────────────────────────────

        private const int CcPerRow = 32;     // 128 CCs -> 4 rows
        private const int OctavesPerRow = 4;  // 11 octaves -> 3 rows

        private void BuildInputLayout()
        {
            double topY = LayoutPadding;
            double maxRight = 0;

            // Drop any stale encoder-pulse flashes from a previous binding.
            Array.Clear(_ccUpLitUntil, 0, _ccUpLitUntil.Length);
            Array.Clear(_ccDownLitUntil, 0, _ccDownLitUntil.Length);

            // No in-canvas section title — the Devices page draws a normal-
            // size header outside the Viewbox so it stays readable.
            if (_inputSection == InputSection.Ccs)
            {
                // ── CC sliders (all 128, wrapped) ──
                double ccRowH = CcBarHeight + LabelHeight + 8;
                for (int cc = 0; cc < 128; cc++)
                {
                    int row = cc / CcPerRow, col = cc % CcPerRow;
                    double cx = LayoutPadding + col * (CcBarWidth + 6);
                    double cy = topY + row * ccRowH;
                    _ccWidgets.Add(CreateCcSlider(cc, cc, cx, cy, inputMode: true));
                    maxRight = Math.Max(maxRight, cx + CcBarWidth);
                }
                int ccRows = (128 + CcPerRow - 1) / CcPerRow;
                topY += ccRows * ccRowH;
            }
            else
            {
                // ── Piano keyboard (all 11 octaves, wrapped by octave) ──
                double octaveWidth = 7 * WhiteKeyWidth;
                double pianoRowH = WhiteKeyHeight + LabelHeight + 8;
                int totalOctaves = (127 / 12) + 1; // 11 (octaves 0..10)
                for (int oct = 0; oct < totalOctaves; oct++)
                {
                    int row = oct / OctavesPerRow, colOct = oct % OctavesPerRow;
                    double rowX = LayoutPadding + colOct * octaveWidth;
                    double rowY = topY + row * pianoRowH;

                    int first = oct * 12;
                    int last = Math.Min(first + 11, 127);
                    var octNotes = new int[last - first + 1];
                    for (int n = first; n <= last; n++) octNotes[n - first] = n;

                    BuildPianoKeys(octNotes, rowX, rowY, inputMode: true);
                    maxRight = Math.Max(maxRight, rowX + octaveWidth);
                }
                int pianoRows = (totalOctaves + OctavesPerRow - 1) / OctavesPerRow;
                topY += pianoRows * pianoRowH;
            }

            MidiCanvas.Width = maxRight + LayoutPadding;
            MidiCanvas.Height = topY + LayoutPadding;
            _layoutBuilt = true;
            _lastTheme = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme();
            _builtLook = PadForge.Common.Themes.ThemeLook.Version;
            _dirty = true;
        }

        // ─────────────────────────────────────────────
        //  CC Slider widget
        // ─────────────────────────────────────────────

        private CcSliderWidget CreateCcSlider(int index, int ccNumber, double x, double y, bool inputMode = false)
        {
            // Background bar
            var bg = new Rectangle
            {
                Width = CcBarWidth,
                Height = CcBarHeight,
                Fill = BgBrush,
                Stroke = DimBrush,
                StrokeThickness = 1,
                RadiusX = 3, RadiusY = 3,
                Cursor = inputMode ? Cursors.Arrow : Cursors.Hand
            };
            Canvas.SetLeft(bg, x);
            Canvas.SetTop(bg, y);
            MidiCanvas.Children.Add(bg);

            // Fill bar (grows from bottom)
            var fill = new Rectangle
            {
                Width = CcBarWidth - 4,
                Height = 0,
                Fill = AccentBrush,
                RadiusX = 2, RadiusY = 2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(fill, x + 2);
            Canvas.SetTop(fill, y + CcBarHeight - 2);
            MidiCanvas.Children.Add(fill);

            // CC number label below
            var label = CreateLabel($"{ccNumber}", x, y + CcBarHeight + 2);
            label.FontSize = 9;
            label.Width = CcBarWidth;
            label.TextAlignment = TextAlignment.Center;
            MidiCanvas.Children.Add(label);

            // Hover + click-to-record are output-mode affordances only.
            if (!inputMode)
            {
                bg.MouseEnter += (s, e) =>
                {
                    if (_flashTarget != null) return;
                    bg.Stroke = HoverBrush;
                    bg.StrokeThickness = 2;
                };
                bg.MouseLeave += (s, e) =>
                {
                    if (_flashTarget != null) return;
                    bg.Stroke = DimBrush;
                    bg.StrokeThickness = 1;
                };
                bg.MouseLeftButtonDown += (s, e) =>
                {
                    ControllerElementRecordRequested?.Invoke(this, $"MidiCC{index}");
                };
            }

            return new CcSliderWidget
            {
                CcIndex = index,
                CcNumber = ccNumber,
                Background = bg,
                Fill = fill,
                X = x,
                Y = y
            };
        }

        // ─────────────────────────────────────────────
        //  Piano keyboard
        // ─────────────────────────────────────────────

        /// <summary>The white keys a run of notes is drawn on, from the left:
        /// each white note, and the white key next to a black note at either
        /// end of the run, so every black key stands between its two white
        /// keys. A run that ended on A#4 drew it half past A4's edge. The
        /// white key added for it is not a note of the run (IsNote false).</summary>
        internal static List<(int Note, bool IsNote)> WhiteKeys(IReadOnlyList<int> noteNumbers)
        {
            var whites = new List<(int Note, bool IsNote)>();
            if (noteNumbers == null || noteNumbers.Count == 0) return whites;
            int lowest = int.MaxValue, highest = int.MinValue;
            foreach (int note in noteNumbers)
            {
                lowest = Math.Min(lowest, note);
                highest = Math.Max(highest, note);
            }
            // A black key's white neighbors are the notes either side of it.
            if (IsBlackKey[lowest % 12]) whites.Add((lowest - 1, false));
            foreach (int note in noteNumbers)
                if (!IsBlackKey[note % 12]) whites.Add((note, true));
            if (IsBlackKey[highest % 12]) whites.Add((highest + 1, false));
            return whites;
        }

        private void BuildPianoKeys(int[] noteNumbers, double startX, double y, bool inputMode = false)
        {
            // White keys first (they go underneath), then the black keys on
            // top, each between the white key before it and the one after.
            double wx = startX;
            var whiteKeyPositions = new Dictionary<int, double>(); // noteNumber -> x position
            foreach (var (note, isNote) in WhiteKeys(noteNumbers))
            {
                if (isNote)
                    _keyWidgets.Add(CreatePianoKey(Array.IndexOf(noteNumbers, note), note, wx, y, WhiteKeyWidth, WhiteKeyHeight,
                        WhiteKeyBrush, WhiteKeyPressedBrush, false, inputMode));
                else
                    AddEdgeKey(wx, y);
                whiteKeyPositions[note] = wx;
                wx += WhiteKeyWidth;
            }

            for (int idx = 0; idx < noteNumbers.Length; idx++)
            {
                int note = noteNumbers[idx];
                if (!IsBlackKey[note % 12]) continue;
                if (!whiteKeyPositions.TryGetValue(note - 1, out double prevX)) continue;
                double bx = prevX + WhiteKeyWidth - BlackKeyWidth / 2;
                _keyWidgets.Add(CreatePianoKey(idx, note, bx, y, BlackKeyWidth, BlackKeyHeight,
                    BlackKeyBrush, BlackKeyPressedBrush, true, inputMode));
            }
        }

        /// <summary>A white key at the keyboard's edge that is no note of the
        /// run: drawn faint, with no name, and it takes no clicks.</summary>
        private void AddEdgeKey(double x, double y)
        {
            var rect = new Rectangle
            {
                Width = WhiteKeyWidth,
                Height = WhiteKeyHeight,
                Fill = WhiteKeyBrush,
                Stroke = KeyBorderBrush,
                StrokeThickness = 1,
                RadiusX = 3,
                RadiusY = 3,
                Opacity = 0.35,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            MidiCanvas.Children.Add(rect);
        }

        private PianoKeyWidget CreatePianoKey(int noteIndex, int midiNote, double x, double y,
            double width, double height, Brush normalBrush, Brush pressedBrush, bool isBlack, bool inputMode = false)
        {
            var rect = new Rectangle
            {
                Width = width,
                Height = height,
                Fill = normalBrush,
                Stroke = KeyBorderBrush,
                StrokeThickness = 1,
                RadiusX = isBlack ? 2 : 3,
                RadiusY = isBlack ? 2 : 3,
                Cursor = inputMode ? Cursors.Arrow : Cursors.Hand
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            // Black keys need higher Z
            if (isBlack)
                Panel.SetZIndex(rect, 10);
            MidiCanvas.Children.Add(rect);

            // Note label at the bottom of white keys only
            TextBlock label = null;
            if (!isBlack)
            {
                string name = MidiSlotConfig.PitchName(midiNote);
                label = PadForge.Common.TextFaces.Body(new TextBlock
                {
                    Text = name,
                    FontSize = 9,
                    Foreground = DimBrush,
                    IsHitTestVisible = false,
                    TextAlignment = TextAlignment.Center,
                    Width = width
                });
                Canvas.SetLeft(label, x);
                Canvas.SetTop(label, y + height + 2);
                MidiCanvas.Children.Add(label);
            }

            // Hover + click-to-record are output-mode affordances only.
            if (!inputMode)
            {
                rect.MouseEnter += (s, e) =>
                {
                    if (_flashTarget != null) return;
                    rect.Stroke = HoverBrush;
                    rect.StrokeThickness = 2;
                };
                rect.MouseLeave += (s, e) =>
                {
                    if (_flashTarget != null) return;
                    rect.Stroke = KeyBorderBrush;
                    rect.StrokeThickness = 1;
                };
                rect.MouseLeftButtonDown += (s, e) =>
                {
                    ControllerElementRecordRequested?.Invoke(this, $"MidiNote{noteIndex}");
                    e.Handled = true;
                };
            }

            return new PianoKeyWidget
            {
                NoteIndex = noteIndex,
                MidiNote = midiNote,
                IsBlack = isBlack,
                Rect = rect,
                NormalBrush = normalBrush,
                PressedBrush = pressedBrush,
                FlashName = $"MidiNote{noteIndex}"
            };
        }

        // ─────────────────────────────────────────────
        //  Flash animation for recording target
        // ─────────────────────────────────────────────

        private void UpdateFlashTarget(string target)
        {
            if (_flashTimer != null)
            {
                _flashTimer.Stop();
                _flashTimer = null;
            }
            ApplyFlashState(false);
            _flashTarget = target;

            if (string.IsNullOrEmpty(target)) return;

            _flashOn = true;
            _flashTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            _flashTimer.Tick += (s, e) =>
            {
                _flashOn = !_flashOn;
                ApplyFlashState(_flashOn);
            };
            _flashTimer.Start();
            ApplyFlashState(true);
        }

        private void ApplyFlashState(bool highlight)
        {
            if (string.IsNullOrEmpty(_flashTarget)) return;

            // Check CC sliders
            foreach (var w in _ccWidgets)
            {
                if (_flashTarget == $"MidiCC{w.CcIndex}" || _flashTarget == $"MidiCC{w.CcIndex}Neg")
                {
                    w.Fill.Fill = highlight ? FlashBrush : AccentBrush;
                    return;
                }
            }

            // Check piano keys
            foreach (var w in _keyWidgets)
            {
                if (_flashTarget == w.FlashName)
                {
                    w.Rect.Fill = highlight ? FlashBrush : w.NormalBrush;
                    return;
                }
            }
        }

        // ─────────────────────────────────────────────
        //  Rendering
        // ─────────────────────────────────────────────

        private void OnRendering(object sender, EventArgs e)
        {
            // Visibility first (mirrors KBMPreviewView): the theme probe
            // ran per frame against a hidden canvas on the retained page.
            // The first visible frame catches a pending theme change.
            // Iconic gate: IsVisible stays TRUE while minimized.
            if (!IsVisible || PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;

            // Rebuild on a theme or look change.
            var currentTheme = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme();
            if (_layoutBuilt && (_lastTheme != currentTheme || _builtLook != PadForge.Common.Themes.ThemeLook.Version)) RebuildLayout();

            if (!_layoutBuilt) return;

            // Input mode: poll the live MIDI input state every frame (notes
            // and CCs change continuously, so there's no dirty flag). Indexed
            // by actual note / CC number against the full 0-127 arrays.
            if (_inputMode)
            {
                // Skip the ~256-widget repaint when the Devices page is
                // collapsed — the control stays bound (it's a persistent
                // singleton), so without this the loop would run every frame
                // against a hidden canvas.
                if (!IsVisible || PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;

                var midi = _inputSource?.Invoke();
                long now = Environment.TickCount64;
                foreach (var w in _ccWidgets)
                {
                    int cc = w.CcNumber;
                    double value = (midi?.Cc != null && cc < midi.Cc.Length)
                        ? midi.Cc[cc] / 127.0 : 0;
                    double fillH = Math.Clamp(value, 0, 1) * (CcBarHeight - 4);
                    w.Fill.Height = fillH;
                    Canvas.SetTop(w.Fill, w.Y + CcBarHeight - 2 - fillH);

                    // Relative-encoder pulses: latch the flash so a ~24 ms
                    // detent stays visible, then tint the WHOLE bar (an
                    // encoder's value sits near center, so a half-fill is
                    // meaningless — flood the cell). Green = clockwise,
                    // orange = counter-clockwise.
                    if (midi?.CcUp != null && cc < midi.CcUp.Length && midi.CcUp[cc])
                        { _ccUpLitUntil[cc] = now + PulseLatchMs; _ccDownLitUntil[cc] = 0; }
                    if (midi?.CcDown != null && cc < midi.CcDown.Length && midi.CcDown[cc])
                        { _ccDownLitUntil[cc] = now + PulseLatchMs; _ccUpLitUntil[cc] = 0; }
                    if (now < _ccUpLitUntil[cc])
                    {
                        w.Background.Fill = CcUpPulseBrush;
                        w.Fill.Fill = CcUpPulseBrush;
                    }
                    else if (now < _ccDownLitUntil[cc])
                    {
                        w.Background.Fill = CcDownPulseBrush;
                        w.Fill.Fill = CcDownPulseBrush;
                    }
                    else
                    {
                        w.Background.Fill = BgBrush;
                        w.Fill.Fill = AccentBrush;
                    }

                    // Ember bloom on a live (non-pulsing) fill only (#175).
                    bool emberLit = now >= _ccUpLitUntil[cc] && now >= _ccDownLitUntil[cc] && fillH > 0;
                    SetGlow(w.Fill, emberLit ? EmberGlow : null);
                }
                foreach (var w in _keyWidgets)
                {
                    bool pressed = midi?.Notes != null && w.MidiNote < midi.Notes.Length && midi.Notes[w.MidiNote];
                    w.Rect.Fill = pressed ? w.PressedBrush : w.NormalBrush;
                    SetGlow(w.Rect, pressed ? EmberGlow : null);
                }
                return;
            }

            // Retained-page guard for the OUTPUT path, mirroring the input
            // path's guard above: skip the repaint while the hosting page is
            // hidden. _dirty stays set for the first visible frame.
            if (!IsVisible || PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;
            if (!_dirty || _vm == null) return;
            _dirty = false;

            var raw = _vm.MidiOutputSnapshot;

            // Update CC sliders
            foreach (var w in _ccWidgets)
            {
                double value = 0;
                if (raw.CcValues != null && w.CcIndex < raw.CcValues.Length)
                    value = raw.CcValues[w.CcIndex] / 127.0;
                double fillH = Math.Clamp(value, 0, 1) * (CcBarHeight - 4);
                w.Fill.Height = fillH;
                Canvas.SetTop(w.Fill, w.Y + CcBarHeight - 2 - fillH);

                // A visible fill is lit: ember bloom (#175). At rest: none.
                SetGlow(w.Fill, fillH > 0 ? EmberGlow : null);
            }

            // Update piano keys (skip the flashing key during recording).
            foreach (var w in _keyWidgets)
            {
                if (_flashTarget == w.FlashName && _flashOn)
                    continue; // Don't overwrite flash highlight

                bool pressed = raw.Notes != null && w.NoteIndex < raw.Notes.Length && raw.Notes[w.NoteIndex];
                w.Rect.Fill = pressed ? w.PressedBrush : w.NormalBrush;
                SetGlow(w.Rect, pressed ? EmberGlow : null);
            }
        }

        // ─────────────────────────────────────────────
        //  Helper
        // ─────────────────────────────────────────────

        private static TextBlock CreateLabel(string text, double x, double y)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = LabelBrush,
                IsHitTestVisible = false
            };
            // The body face with tabular figures, as the XAML canvases have
            // it.
            PadForge.Common.TextFaces.Numbers(tb);
            Canvas.SetLeft(tb, x);
            Canvas.SetTop(tb, y);
            return tb;
        }

        // ─────────────────────────────────────────────
        //  Widget structs
        // ─────────────────────────────────────────────

        private struct CcSliderWidget
        {
            public int CcIndex;
            public int CcNumber;   // actual MIDI CC number (input mode indexes the live array by this)
            public Rectangle Background;
            public Rectangle Fill;
            public double X, Y;
        }

        private struct PianoKeyWidget
        {
            public int NoteIndex;
            public int MidiNote;   // actual MIDI note number (input mode indexes the live array by this)
            public bool IsBlack;
            public Rectangle Rect;
            public Brush NormalBrush;
            public Brush PressedBrush;
            /// <summary>Prebuilt "MidiNoteN": the flash compare
            /// interpolated a string per key per rendered frame.</summary>
            public string FlashName;
        }
    }
}
