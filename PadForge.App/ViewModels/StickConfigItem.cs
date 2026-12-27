using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common;
using PadForge.Engine.Data;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Represents one thumbstick section in the dynamic Sticks group.
    /// For gamepad presets (Xbox / PlayStation): index 0 = Left, index 1 = Right.
    /// For custom Extended: index 0..N based on ThumbstickCount.
    /// </summary>
    public class StickConfigItem : FiniteObservableObject
    {
        public static string[] CurvePresetNames { get; private set; } =
            Common.CurveLut.BuildPresetDisplayNames();

        // Culture-stamped rebuild, no handler-order dependence: the previous
        // static-ctor lambda landed in CultureChanged's weak list (compiler
        // instance target) and could run AFTER the instance re-raises, so
        // the preset combo re-read the OLD-language list against the NEW
        // localized PresetName and the selection went blank (audit
        // 2026-07-16). The stamp is the culture's name: every language
        // Windows has no number for shares LCID 4096 (#505).
        private static string s_presetCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;

        internal static void EnsurePresetsCultureCurrent()
        {
            string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            if (culture == s_presetCulture) return;
            s_presetCulture = culture;
            CurvePresetNames = Common.CurveLut.BuildPresetDisplayNames();
        }

        public string PresetNameX => Common.CurveLut.MatchPreset(SensitivityCurveX);
        public string PresetNameY => Common.CurveLut.MatchPreset(SensitivityCurveY);

        public string Title { get; }
        public int Index { get; }
        public string IconLabel { get; }

        /// <summary>The card's screen-reader name, its title: the card is a
        /// list item, and ItemAutomationPeer.GetNameCore falls back to the
        /// item's ToString().</summary>
        public override string ToString() => Title ?? string.Empty;

        /// <summary>Per-card "Reset {Title}" tooltip — composes the localized
        /// section reset format with the stick's own localized name so the
        /// tooltip reads "Reset Left Stick" / "Reset Right Stick" / etc.
        /// matching the Pad_ResetLeftTrigger / Pad_ResetRightTrigger style
        /// used by the Adaptive Triggers group. Recomputed on culture change
        /// would require notification, but Title is set at construction
        /// from the localized resource and stays valid for the lifetime
        /// of the slot's stick set.</summary>
        public string ResetAllToolTip
            => string.Format(Resources.Strings.Strings.Instance.Pad_ResetSection_Format, Title);

        // ── Digit conversion helpers (stick axes use signed 16-bit: ±32768) ──
        private static int PctToDigit(double pct) => (int)Math.Round(pct / 100.0 * 32768.0);
        private static double DigitToPct(int digit) => digit / 32768.0 * 100.0;

        private double _deadZoneX;
        public double DeadZoneX
        {
            get => _deadZoneX;
            set { if (SetProperty(ref _deadZoneX, Math.Clamp(value, 0, 100))) { OnPropertyChanged(nameof(DeadZoneXDigit)); OnPropertyChanged(nameof(DeadZoneSteelGeometry)); RaiseDeadZoneBoth(); RebuildCurvePoints(); } }
        }
        public int DeadZoneXDigit
        {
            get => PctToDigit(_deadZoneX);
            set => DeadZoneX = DigitToPct(value);
        }

        private double _deadZoneY;
        public double DeadZoneY
        {
            get => _deadZoneY;
            set { if (SetProperty(ref _deadZoneY, Math.Clamp(value, 0, 100))) { OnPropertyChanged(nameof(DeadZoneYDigit)); OnPropertyChanged(nameof(DeadZoneSteelGeometry)); RaiseDeadZoneBoth(); RebuildCurvePoints(); } }
        }

        // ── The card's two up-front controls (#574) ──
        // A stick card opens on one Deadzone slider and one Sensitivity
        // preset. Each reads and writes the X and Y settings above, so
        // nothing new is stored and the per-axis rows under More stay the
        // truth.

        /// <summary>The stick's deadzone as one value: the larger of X and
        /// Y, which is the one fully in force along its axis. Setting it
        /// sets both.</summary>
        public double DeadZoneBoth
        {
            get => Math.Max(_deadZoneX, _deadZoneY);
            set
            {
                double both = Math.Clamp(value, 0, 100);
                DeadZoneX = both;
                DeadZoneY = both;
            }
        }

        private void RaiseDeadZoneBoth()
        {
            OnPropertyChanged(nameof(DeadZoneBoth));
        }

        /// <summary>The stick's sensitivity curve as one: the X curve, and
        /// setting it sets the Y curve too.</summary>
        public string SensitivityCurveBoth
        {
            get => _sensitivityCurveX;
            set
            {
                SensitivityCurveX = value;
                SensitivityCurveY = value;
            }
        }

        /// <summary>The preset both axes follow, or Custom when the two
        /// curves differ or follow none.</summary>
        public string PresetNameBoth
            => Common.CurveLut.Normalize(_sensitivityCurveX) == Common.CurveLut.Normalize(_sensitivityCurveY)
                ? PresetNameX
                : Resources.Strings.Strings.Instance.Curve_Custom;

        private void RaiseSensitivityBoth()
        {
            OnPropertyChanged(nameof(SensitivityCurveBoth));
            OnPropertyChanged(nameof(PresetNameBoth));
        }

        /// <summary>The key this stick's More row is stored under, so each
        /// stick opens and stays open on its own.</summary>
        public string MoreStateKey => "Pad.Sticks.Stick" + Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".More";
        public int DeadZoneYDigit
        {
            get => PctToDigit(_deadZoneY);
            set => DeadZoneY = DigitToPct(value);
        }

        private double _antiDeadZoneX;
        public double AntiDeadZoneX
        {
            get => _antiDeadZoneX;
            set { if (SetProperty(ref _antiDeadZoneX, Math.Clamp(value, 0, 100))) OnPropertyChanged(nameof(AntiDeadZoneXDigit)); }
        }
        public int AntiDeadZoneXDigit
        {
            get => PctToDigit(_antiDeadZoneX);
            set => AntiDeadZoneX = DigitToPct(value);
        }

        private double _antiDeadZoneY;
        public double AntiDeadZoneY
        {
            get => _antiDeadZoneY;
            set { if (SetProperty(ref _antiDeadZoneY, Math.Clamp(value, 0, 100))) OnPropertyChanged(nameof(AntiDeadZoneYDigit)); }
        }
        public int AntiDeadZoneYDigit
        {
            get => PctToDigit(_antiDeadZoneY);
            set => AntiDeadZoneY = DigitToPct(value);
        }

        private double _linear;
        public double Linear
        {
            get => _linear;
            set { if (SetProperty(ref _linear, Math.Clamp(value, 0, 100))) RebuildCurvePoints(); }
        }

        private double _sensitivity = 1.0;
        /// <summary>Speed multiplier for the KEYBOARD AND MOUSE lane's two
        /// pointer sticks (mouse movement, scroll wheel), where the output is
        /// a rate and a multiplier is the natural control. Surfaced only when
        /// <see cref="IsPointerStick"/> is true.
        ///
        /// <para>Deliberately NOT offered on a gamepad stick. There the
        /// deadzone stage has already mapped full physical deflection to full
        /// scale, so a multiplier above 1 changes only partial deflections and
        /// clamps at the top, which reads as no effect when you test by
        /// pushing the stick to the corner. The per-axis response curves on
        /// the same tab do that job properly. See the 2026-07-27 ruling.</para>
        ///
        /// <para>Per-source Sensitivity on the mapping rows is a different
        /// field, live for mouse, gyro, IR pointer, and touchpad.</para>
        ///
        /// <para>Applied after the deadzone / range / curve stage, so it
        /// scales what the mapping table already produced. Lives here rather
        /// than in the mapping grid: per-row it made the grid's raw and out
        /// readouts agree (the scale was folded in before the readout) and
        /// its slider sat in a column too narrow to show it.</para></summary>
        public double Sensitivity
        {
            get => _sensitivity;
            set => SetProperty(ref _sensitivity, Math.Clamp(value, 0.1, Common.Input.InputManager.MaxKbmStickSpeed));
        }

        private string _sensitivityCurveX = "0,0;1,1";
        public string SensitivityCurveX
        {
            get => _sensitivityCurveX;
            set { if (SetProperty(ref _sensitivityCurveX, value ?? "0,0;1,1")) { RebuildCurvePoints(); OnPropertyChanged(nameof(PresetNameX)); RaiseSensitivityBoth(); } }
        }

        private string _sensitivityCurveY = "0,0;1,1";
        public string SensitivityCurveY
        {
            get => _sensitivityCurveY;
            set { if (SetProperty(ref _sensitivityCurveY, value ?? "0,0;1,1")) { RebuildCurvePoints(); OnPropertyChanged(nameof(PresetNameY)); RaiseSensitivityBoth(); } }
        }

        private double _maxRangeX = 100;
        public double MaxRangeX
        {
            get => _maxRangeX;
            set { if (SetProperty(ref _maxRangeX, Math.Clamp(value, 1, 100))) { OnPropertyChanged(nameof(MaxRangeXDigit)); RebuildCurvePoints(); } }
        }
        public int MaxRangeXDigit
        {
            get => PctToDigit(_maxRangeX);
            set => MaxRangeX = DigitToPct(value);
        }

        private double _maxRangeY = 100;
        /// <summary>The range of the half of the travel where the engine's
        /// vertical axis is positive. That is the push up, and the push down
        /// where <see cref="IsYDownPositive"/> is true. The page shows it by
        /// its direction, as <see cref="MaxRangeUp"/> or
        /// <see cref="MaxRangeDown"/>.</summary>
        public double MaxRangeY
        {
            get => _maxRangeY;
            set { if (SetProperty(ref _maxRangeY, Math.Clamp(value, 1, 100))) { RaiseVerticalRange(down: IsYDownPositive); RebuildCurvePoints(); } }
        }

        private double _maxRangeXNeg = 100;
        public double MaxRangeXNeg
        {
            get => _maxRangeXNeg;
            set { if (SetProperty(ref _maxRangeXNeg, Math.Clamp(value, 1, 100))) { OnPropertyChanged(nameof(MaxRangeXNegDigit)); RebuildCurvePoints(); } }
        }
        public int MaxRangeXNegDigit
        {
            get => PctToDigit(_maxRangeXNeg);
            set => MaxRangeXNeg = DigitToPct(value);
        }

        private double _maxRangeYNeg = 100;
        /// <summary>The range of the other half, where the engine's vertical
        /// axis is negative.</summary>
        public double MaxRangeYNeg
        {
            get => _maxRangeYNeg;
            set { if (SetProperty(ref _maxRangeYNeg, Math.Clamp(value, 1, 100))) { RaiseVerticalRange(down: !IsYDownPositive); RebuildCurvePoints(); } }
        }

        /// <summary>True where the engine maps this stick on the raw vertical
        /// axis, which is positive downward: on Nintendo and Extended
        /// controllers. On Xbox, PlayStation and Keyboard + Mouse the axis is
        /// positive upward. It says which of the two stored vertical ranges is
        /// the push down's.</summary>
        public bool IsYDownPositive { get; init; }

        /// <summary>The range of the push down.</summary>
        public double MaxRangeDown
        {
            get => IsYDownPositive ? _maxRangeY : _maxRangeYNeg;
            set { if (IsYDownPositive) MaxRangeY = value; else MaxRangeYNeg = value; }
        }
        public int MaxRangeDownDigit
        {
            get => PctToDigit(MaxRangeDown);
            set => MaxRangeDown = DigitToPct(value);
        }

        /// <summary>The range of the push up.</summary>
        public double MaxRangeUp
        {
            get => IsYDownPositive ? _maxRangeYNeg : _maxRangeY;
            set { if (IsYDownPositive) MaxRangeYNeg = value; else MaxRangeY = value; }
        }
        public int MaxRangeUpDigit
        {
            get => PctToDigit(MaxRangeUp);
            set => MaxRangeUp = DigitToPct(value);
        }

        private void RaiseVerticalRange(bool down)
        {
            OnPropertyChanged(down ? nameof(MaxRangeDown) : nameof(MaxRangeUp));
            OnPropertyChanged(down ? nameof(MaxRangeDownDigit) : nameof(MaxRangeUpDigit));
        }

        private double _centerOffsetX;
        public double CenterOffsetX
        {
            get => _centerOffsetX;
            set { if (SetProperty(ref _centerOffsetX, Math.Clamp(value, -100, 100))) OnPropertyChanged(nameof(CenterOffsetXDigit)); }
        }
        public int CenterOffsetXDigit
        {
            get => PctToDigit(_centerOffsetX);
            set => CenterOffsetX = DigitToPct(value);
        }

        private double _centerOffsetY;
        public double CenterOffsetY
        {
            get => _centerOffsetY;
            set { if (SetProperty(ref _centerOffsetY, Math.Clamp(value, -100, 100))) OnPropertyChanged(nameof(CenterOffsetYDigit)); }
        }
        public int CenterOffsetYDigit
        {
            get => PctToDigit(_centerOffsetY);
            set => CenterOffsetY = DigitToPct(value);
        }

        private DeadZoneShape _deadZoneShape = DeadZoneShape.ScaledRadial;
        public DeadZoneShape DeadZoneShape
        {
            get => _deadZoneShape;
            set
            {
                if (SetProperty(ref _deadZoneShape, value))
                {
                    OnPropertyChanged(nameof(DeadZoneShapeIndex));
                    OnPropertyChanged(nameof(IsAxialShape));
                    OnPropertyChanged(nameof(IsRadialShape));
                    OnPropertyChanged(nameof(IsSlopedShape));
                    OnPropertyChanged(nameof(IsHybridShape));
                    OnPropertyChanged(nameof(HasSlopedWedges));
                    OnPropertyChanged(nameof(DeadZoneSteelGeometry));
                }
            }
        }

        /// <summary>Display order for the DZ shape dropdown (default first, then grouped by type).</summary>
        private static readonly DeadZoneShape[] ShapeDisplayOrder =
        {
            DeadZoneShape.ScaledRadial,      // 0 — default
            DeadZoneShape.Radial,            // 1
            DeadZoneShape.Axial,             // 2
            DeadZoneShape.Hybrid,            // 3
            DeadZoneShape.SlopedScaledAxial, // 4
            DeadZoneShape.SlopedAxial,       // 5
        };

        /// <summary>Int wrapper for ComboBox SelectedIndex binding (maps display order ↔ enum).</summary>
        public int DeadZoneShapeIndex
        {
            get => Array.IndexOf(ShapeDisplayOrder, _deadZoneShape) is int i and >= 0 ? i : 0;
            set
            {
                if (value >= 0 && value < ShapeDisplayOrder.Length)
                    DeadZoneShape = ShapeDisplayOrder[value];
            }
        }

        /// <summary>True for Axial (independent per-axis, cross-shaped DZ region).</summary>
        public bool IsAxialShape => _deadZoneShape == DeadZoneShape.Axial;

        /// <summary>True for Radial / Scaled Radial (circle/ellipse DZ gate only).</summary>
        public bool IsRadialShape => _deadZoneShape == DeadZoneShape.Radial
                                  || _deadZoneShape == DeadZoneShape.ScaledRadial;

        /// <summary>True for Sloped Axial / Sloped Scaled Axial (wedge-only DZ).</summary>
        public bool IsSlopedShape => _deadZoneShape == DeadZoneShape.SlopedAxial
                                  || _deadZoneShape == DeadZoneShape.SlopedScaledAxial;

        /// <summary>True for Hybrid (circle + wedges).</summary>
        public bool IsHybridShape => _deadZoneShape == DeadZoneShape.Hybrid;

        /// <summary>True for shapes with sloped wedge regions (Sloped, Sloped Scaled, Hybrid).</summary>
        public bool HasSlopedWedges => _deadZoneShape == DeadZoneShape.SlopedAxial
                                    || _deadZoneShape == DeadZoneShape.SlopedScaledAxial
                                    || _deadZoneShape == DeadZoneShape.Hybrid;

        /// <summary>Steel DZ fill for the radar (#175 competitor item 3): the
        /// dead region as one geometry the plot paints in ashen steel.
        /// Coordinates are fixed to the 200x200 plot (center 100,100 so
        /// 1% of deflection = 1px of radius, matching
        /// StickTrailBehavior.PlotSize). Radial shapes fill an ellipse
        /// (rx/ry = DZ X/Y%), axial shapes fill the cross-band (vertical
        /// band 2*DZX% wide, horizontal band 2*DZY% tall), Hybrid fills
        /// both. Sloped variants reuse the axial cross-band silhouette:
        /// their true wedge region tapers to zero at center, and the band
        /// is the honest at-a-glance stand-in. Frozen; recomputed via
        /// change notification from DeadZoneX/DeadZoneY/DeadZoneShape.</summary>
        public Geometry DeadZoneSteelGeometry
        {
            get
            {
                double rx = _deadZoneX;   // DZ% of the 100px plot radius == px
                double ry = _deadZoneY;
                Geometry g;
                if (IsRadialShape)
                {
                    g = new EllipseGeometry(new Point(100, 100), rx, ry);
                }
                else if (HasSlopedWedges)
                {
                    // Sloped variants (user report 2026-07-04: the axial
                    // cross was wrong for these): four wedges from center
                    // to the plot edges, the exact silhouette the proven
                    // SlopedWedgeGeometryConverter drew. X dies inside the
                    // vertical wedge pair, Y inside the horizontal pair.
                    var geo = new PathGeometry();
                    AddDzWedge(geo, 100, 100, 100 - rx, 0, 100 + rx, 0);
                    AddDzWedge(geo, 100, 100, 100 - rx, 200, 100 + rx, 200);
                    AddDzWedge(geo, 100, 100, 200, 100 - ry, 200, 100 + ry);
                    AddDzWedge(geo, 100, 100, 0, 100 - ry, 0, 100 + ry);
                    g = geo;
                }
                else
                {
                    var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                    group.Children.Add(new RectangleGeometry(new Rect(100 - rx, 0, rx * 2, 200)));
                    group.Children.Add(new RectangleGeometry(new Rect(0, 100 - ry, 200, ry * 2)));
                    if (IsHybridShape)
                        group.Children.Add(new EllipseGeometry(new Point(100, 100), rx, ry));
                    g = group;
                }
                g.Freeze();
                return g;
            }
        }

        private static void AddDzWedge(PathGeometry geo,
            double cx, double cy, double x1, double y1, double x2, double y2)
        {
            var fig = new PathFigure { StartPoint = new Point(cx, cy), IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment(new Point(x1, y1), true));
            fig.Segments.Add(new LineSegment(new Point(x2, y2), true));
            geo.Figures.Add(fig);
        }

        private bool _isCalibrating;
        public bool IsCalibrating
        {
            get => _isCalibrating;
            set => SetProperty(ref _isCalibrating, value);
        }

        // Live preview values (0.0-1.0 normalized for Canvas positioning)
        private double _liveX = 0.5;
        public double LiveX
        {
            get => _liveX;
            set => SetProperty(ref _liveX, value);
        }

        private double _liveY = 0.5;
        public double LiveY
        {
            get => _liveY;
            set => SetProperty(ref _liveY, value);
        }

        private short _rawX;
        public short RawX
        {
            get => _rawX;
            set { if (SetProperty(ref _rawX, value)) OnPropertyChanged(nameof(OutDisplayX)); }
        }

        private short _rawY;
        public short RawY
        {
            get => _rawY;
            set { if (SetProperty(ref _rawY, value)) OnPropertyChanged(nameof(OutDisplayY)); }
        }

        /// <summary>The stick's reading before PadForge's pipeline, one axis
        /// each (#175): the axis's own units and its share of the range,
        /// "-644 (49.0%)". Derived from RawPosX and RawPosY. The live view's
        /// table has a column for each axis, so each has its own text.</summary>
        public string InDisplayX => AxisText(_rawPosX * 65535.0 - 32768.0, _rawPosX * 100.0);
        public string InDisplayY => AxisText(_rawPosY * 65535.0 - 32768.0, _rawPosY * 100.0);

        /// <summary>The stick's output, one axis each, in the same form:
        /// "5678 (58.7%)".</summary>
        public string OutDisplayX => AxisText(_rawX, (_rawX + 32768.0) / 655.35);
        public string OutDisplayY => AxisText(_rawY, (_rawY + 32768.0) / 655.35);

        internal static string AxisText(double units, double percent)
            => $"{(int)Math.Round(units)} ({percent:F1}%)";

        /// <summary>Unprocessed hardware value for calibration (not affected by offset/deadzone).</summary>
        // Raw-stage dot position (0-1, pre-pipeline) for the two-stage
        // XY plot (#175). LiveX/LiveY hold the processed stage.
        public double RawPosX
        {
            get => _rawPosX;
            set { if (SetProperty(ref _rawPosX, value)) OnPropertyChanged(nameof(InDisplayX)); }
        }
        private double _rawPosX = 0.5;
        public double RawPosY
        {
            get => _rawPosY;
            set { if (SetProperty(ref _rawPosY, value)) OnPropertyChanged(nameof(InDisplayY)); }
        }
        private double _rawPosY = 0.5;

        public short HardwareRawX { get; set; }

        /// <summary>Unprocessed hardware value for calibration (not affected by offset/deadzone).</summary>
        public short HardwareRawY { get; set; }

        /// <summary>Raw axis index for X in RawHidState.Axes (custom Extended only, -1 for gamepad).</summary>
        public int AxisXIndex { get; }

        /// <summary>Raw axis index for Y in RawHidState.Axes (custom Extended only, -1 for gamepad).</summary>
        public int AxisYIndex { get; }

        // ── Sensitivity curve charts (using CurveEditor UserControl now) ──

        // Live input values for the CurveEditor's LiveInput binding (normalized 0-1 unsigned).
        private double _liveInputX;
        public double LiveInputX { get => _liveInputX; set => SetProperty(ref _liveInputX, value); }
        private double _liveInputY;
        public double LiveInputY { get => _liveInputY; set => SetProperty(ref _liveInputY, value); }

        public void RebuildCurvePoints() { /* CurveEditor redraws via CurveString binding */ }

        /// <summary>Apply curve using spline LUT. Used by preview and Extended processing.</summary>
        internal static double ApplyCurve(double magnitude, string curveString)
        {
            var lut = CurveLut.GetOrBuild(curveString);
            if (lut == null) return magnitude;
            return CurveLut.Lookup(lut, Math.Clamp(magnitude, 0, 1));
        }

        /// <summary>True on a keyboard-and-mouse slot, where stick 0 is
        /// mouse movement and stick 1 is the scroll wheel. Those are rate
        /// outputs, so the speed multiplier row applies there and only
        /// there: on a gamepad stick the per-axis response curves own the
        /// shaping and a flat multiplier can only clip.</summary>
        public bool IsPointerStick { get; init; }

        /// <summary>True only for the KBM slot's stick 0 (mouse movement).
        /// Gates the Momentum rows: the scroll stick (index 1) is also a
        /// pointer stick but a coasting scroll wheel is kinetic scrolling,
        /// deliberately out of #291's scope.</summary>
        public bool IsMouseStick { get; init; }

        private bool _momentumEnabled;
        /// <summary>Stick trackball (#291): flick the mouse stick and
        /// release, and the cursor keeps traveling on the fling, coasting
        /// to a stop on the same constant-deceleration physics the
        /// touchpad's Momentum uses. Off by default.</summary>
        public bool MomentumEnabled
        {
            get => _momentumEnabled;
            set => SetProperty(ref _momentumEnabled, value);
        }

        private double _momentumGlide = 0.90;
        /// <summary>The coast's friction band, identical to the touchpad's
        /// Momentum Glide: 0.80 full friction, 1.00 frictionless (only
        /// moving the stick stops the cursor), default at the midpoint.</summary>
        public double MomentumGlide
        {
            get => _momentumGlide;
            set => SetProperty(ref _momentumGlide, Math.Clamp(value, 0.80, 1.00));
        }

        private RelayCommand _resetMomentumCommand, _resetMomentumGlideCommand;
        public RelayCommand ResetMomentumCommand =>
            _resetMomentumCommand ??= new RelayCommand(() => MomentumEnabled = false);
        public RelayCommand ResetMomentumGlideCommand =>
            _resetMomentumGlideCommand ??= new RelayCommand(() => MomentumGlide = 0.90);

        public StickConfigItem(int index, string title, int axisXIndex = -1, int axisYIndex = -1,
            string iconLabel = "", bool supportsBoundaryCalibration = false)
        {
            Index = index;
            Title = title;
            AxisXIndex = axisXIndex;
            AxisYIndex = axisYIndex;
            IconLabel = iconLabel ?? string.Empty;
            SupportsBoundaryCalibration = supportsBoundaryCalibration;
            // Weak event: no unsubscribe needed.
            Resources.Strings.Strings.CultureChanged += OnCultureChanged;
        }

        /// <summary>Instance accessor over <see cref="CurvePresetNames"/>.
        /// The XAML previously bound the static via x:Static, which WPF
        /// evaluates exactly once, so the static-ctor rebuild above never
        /// reached open views and the preset dropdown kept the old language
        /// after a live switch (owner report 2026-07-16).</summary>
        public string[] CurvePresetChoices => CurvePresetNames;

        private void OnCultureChanged()
        {
            EnsurePresetsCultureCurrent();
            OnPropertyChanged(nameof(CurvePresetChoices));
            OnPropertyChanged(nameof(PresetNameX));
            OnPropertyChanged(nameof(PresetNameY));
            OnPropertyChanged(nameof(PresetNameBoth));
        }

        // ── Steering mode (v3.4 #94) ──
        // Per-stick steering source kind + tunables. SteeringKind is the
        // MappingSource.Kind the engine dispatches on; the params feed the matching
        // Param* fields on the stick's MappingSet rows at build time.
        // Motion Lean is no longer a per-stick mode — it's the "Motion Lean" INPUT
        // descriptor (picked from the input dropdown like any gyro input; tuning
        // lives on the Gyro group's Motion Steering card). The engine MotionLeanX
        // kind still backs that descriptor's evaluation. A stored "MotionLeanX"
        // here falls back to Linear via IndexOf.
        private static readonly string[] SteeringModeKinds =
            { "Direct", "WindingStick", "AngleToAxisX", "AngleToAxisY" };

        private int _steeringModeIndex; // 0 = Linear (Direct)
        public int SteeringModeIndex
        {
            get => _steeringModeIndex;
            set
            {
                if (SetProperty(ref _steeringModeIndex, Math.Clamp(value, 0, SteeringModeKinds.Length - 1)))
                {
                    OnPropertyChanged(nameof(SteeringKind));
                    OnPropertyChanged(nameof(IsSteeringActive));
                    OnPropertyChanged(nameof(IsWindingMode));
                    OnPropertyChanged(nameof(IsAngleMode));
                }
            }
        }

        /// <summary>The MappingSource.Kind this stick's steering mode maps to
        /// ("Direct" when Linear).</summary>
        public string SteeringKind => SteeringModeKinds[Math.Clamp(_steeringModeIndex, 0, SteeringModeKinds.Length - 1)];

        /// <summary>Sets the mode index from a MappingSource.Kind string (load path).</summary>
        public void SetSteeringKind(string kind)
        {
            int i = Array.IndexOf(SteeringModeKinds, kind ?? "Direct");
            SteeringModeIndex = i >= 0 ? i : 0;
        }

        public bool IsSteeringActive => _steeringModeIndex != 0;
        public bool IsWindingMode => _steeringModeIndex == 1;
        public bool IsAngleMode => _steeringModeIndex == 2 || _steeringModeIndex == 3;

        private double _windRangeDeg = 900;
        public double WindRangeDeg { get => _windRangeDeg; set => SetProperty(ref _windRangeDeg, Math.Clamp(value, 90, 2520)); }
        private double _windPower = 1;
        public double WindPower { get => _windPower; set => SetProperty(ref _windPower, Math.Clamp(value, 0, 4)); }
        private double _windUnwindRate = 1800;
        public double WindUnwindRate { get => _windUnwindRate; set => SetProperty(ref _windUnwindRate, Math.Clamp(value, 0, 10000)); }

        private double _angleInnerDz;
        public double AngleInnerDz { get => _angleInnerDz; set => SetProperty(ref _angleInnerDz, Math.Clamp(value, 0, 89)); }
        private double _angleOuterDz = 10;
        public double AngleOuterDz { get => _angleOuterDz; set => SetProperty(ref _angleOuterDz, Math.Clamp(value, 0, 89)); }

        private double _steerStickDeadZone = 15;
        /// <summary>The stick's radial dead zone for both steering modes, in
        /// percent of full deflection: below it the stick reads as centered,
        /// so no wind accrues and no angle is output. The steering source
        /// reads it as MappingSource.ParamStickDeadzone, since the raw-axis
        /// read under the steering math applies none.</summary>
        public double SteerStickDeadZone { get => _steerStickDeadZone; set => SetProperty(ref _steerStickDeadZone, Math.Clamp(value, 0, 90)); }

        // Motion-lean deadzones + controller orientation moved to PadViewModel's
        // Motion Steering (Gyro group); the per-stick steering modes here are Winding
        // and Angle only, which use the Wind*/Angle* params above.

        private ICommand _resetSteeringModeCommand;
        public ICommand ResetSteeringModeCommand => _resetSteeringModeCommand ??= new RelayCommand(() => SteeringModeIndex = 0);
        private ICommand _resetWindRangeCommand, _resetWindPowerCommand, _resetWindUnwindRateCommand;
        public ICommand ResetWindRangeCommand => _resetWindRangeCommand ??= new RelayCommand(() => WindRangeDeg = 900);
        public ICommand ResetWindPowerCommand => _resetWindPowerCommand ??= new RelayCommand(() => WindPower = 1);
        public ICommand ResetWindUnwindRateCommand => _resetWindUnwindRateCommand ??= new RelayCommand(() => WindUnwindRate = 1800);
        private ICommand _resetAngleInnerDzCommand, _resetAngleOuterDzCommand;
        public ICommand ResetAngleInnerDzCommand => _resetAngleInnerDzCommand ??= new RelayCommand(() => AngleInnerDz = 0);
        public ICommand ResetAngleOuterDzCommand => _resetAngleOuterDzCommand ??= new RelayCommand(() => AngleOuterDz = 10);
        private ICommand _resetSteerStickDeadZoneCommand;
        public ICommand ResetSteerStickDeadZoneCommand => _resetSteerStickDeadZoneCommand ??= new RelayCommand(() => SteerStickDeadZone = 15);

        // ── Reset commands ──

        private ICommand _resetAllCommand;
        public ICommand ResetAllCommand => _resetAllCommand ??= new RelayCommand(() =>
        {
            DeadZoneShape = DeadZoneShape.ScaledRadial;
            CenterOffsetX = 0; CenterOffsetY = 0;
            if (IsCalibratingBoundary) StopBoundaryCalibration(commit: false);
            // Center calibration is the other in-flight run this reset has to
            // cancel, and it was the one that got missed.
            if (IsCalibrating) StopCalibration();
            BoundaryMap = ""; // #174: Reset All clears the boundary calibration too
            DeadZoneX = 0; DeadZoneY = 0;
            AntiDeadZoneX = 0; AntiDeadZoneY = 0;
            Linear = 0;
            Sensitivity = 1.0;
            SensitivityCurveX = "0,0;1,1"; SensitivityCurveY = "0,0;1,1";
            MaxRangeX = 100; MaxRangeY = 100;
            MaxRangeXNeg = 100; MaxRangeYNeg = 100;
            SteeringModeIndex = 0;
            WindRangeDeg = 900; WindPower = 1; WindUnwindRate = 1800;
            AngleInnerDz = 0; AngleOuterDz = 10;
            SteerStickDeadZone = 15;
            MomentumEnabled = false; MomentumGlide = 0.90;
        });

        private ICommand _resetDeadZoneShapeCommand;
        public ICommand ResetDeadZoneShapeCommand => _resetDeadZoneShapeCommand ??= new RelayCommand(() => DeadZoneShape = DeadZoneShape.ScaledRadial);

        private ICommand _resetCenterOffsetXCommand, _resetCenterOffsetYCommand;
        public ICommand ResetCenterOffsetXCommand => _resetCenterOffsetXCommand ??= new RelayCommand(() => CenterOffsetX = 0);
        public ICommand ResetCenterOffsetYCommand => _resetCenterOffsetYCommand ??= new RelayCommand(() => CenterOffsetY = 0);
        private ICommand _resetDeadZoneXCommand, _resetDeadZoneYCommand;
        public ICommand ResetDeadZoneXCommand => _resetDeadZoneXCommand ??= new RelayCommand(() => DeadZoneX = 0);
        public ICommand ResetDeadZoneYCommand => _resetDeadZoneYCommand ??= new RelayCommand(() => DeadZoneY = 0);
        private ICommand _resetAntiDeadZoneXCommand, _resetAntiDeadZoneYCommand;
        public ICommand ResetAntiDeadZoneXCommand => _resetAntiDeadZoneXCommand ??= new RelayCommand(() => AntiDeadZoneX = 0);
        public ICommand ResetAntiDeadZoneYCommand => _resetAntiDeadZoneYCommand ??= new RelayCommand(() => AntiDeadZoneY = 0);
        private ICommand _resetLinearCommand;
        public ICommand ResetLinearCommand => _resetLinearCommand ??= new RelayCommand(() => Linear = 0);
        private ICommand _resetSensitivityXCommand, _resetSensitivityYCommand;
        private ICommand _resetStickSensitivityCommand;
        public ICommand ResetStickSensitivityCommand => _resetStickSensitivityCommand ??= new RelayCommand(() => Sensitivity = 1.0);
        public ICommand ResetSensitivityXCommand => _resetSensitivityXCommand ??= new RelayCommand(() => SensitivityCurveX = "0,0;1,1");
        public ICommand ResetSensitivityYCommand => _resetSensitivityYCommand ??= new RelayCommand(() => SensitivityCurveY = "0,0;1,1");
        // The up-front pair (#574) resets both axes to the defaults the
        // two per-axis resets above give.
        private ICommand _resetDeadZoneBothCommand, _resetSensitivityBothCommand;
        public ICommand ResetDeadZoneBothCommand => _resetDeadZoneBothCommand ??= new RelayCommand(() => DeadZoneBoth = 0);
        public ICommand ResetSensitivityBothCommand => _resetSensitivityBothCommand ??= new RelayCommand(() => SensitivityCurveBoth = "0,0;1,1");
        private ICommand _resetMaxRangeXCommand, _resetMaxRangeXNegCommand;
        public ICommand ResetMaxRangeXCommand => _resetMaxRangeXCommand ??= new RelayCommand(() => MaxRangeX = 100);
        public ICommand ResetMaxRangeXNegCommand => _resetMaxRangeXNegCommand ??= new RelayCommand(() => MaxRangeXNeg = 100);
        private ICommand _resetMaxRangeDownCommand, _resetMaxRangeUpCommand;
        public ICommand ResetMaxRangeDownCommand => _resetMaxRangeDownCommand ??= new RelayCommand(() => MaxRangeDown = 100);
        public ICommand ResetMaxRangeUpCommand => _resetMaxRangeUpCommand ??= new RelayCommand(() => MaxRangeUp = 100);

        /// <summary>
        /// Starts center calibration by sampling RawX/RawY over ~0.5s (15 frames)
        /// and setting CenterOffsetX/Y to negate the average drift.
        /// </summary>
        public void StartCalibration()
        {
            if (IsCalibrating) return;
            IsCalibrating = true;

            var samplesX = new List<short>(15);
            var samplesY = new List<short>(15);
            // Held in a field so StopCalibration can reach it. As a local, the
            // run was unstoppable: Reset All zeroed CenterOffsetX/Y and the
            // still-ticking timer wrote its averaged drift back about half a
            // second later, silently undoing the reset.
            var timer = _centerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += (s, e) =>
            {
                try
                {
                    samplesX.Add(HardwareRawX);
                    samplesY.Add(HardwareRawY);
                    if (samplesX.Count >= 15)
                    {
                        timer.Stop();
                        double avgX = 0, avgY = 0;
                        for (int i = 0; i < samplesX.Count; i++)
                        {
                            avgX += samplesX[i];
                            avgY += samplesY[i];
                        }
                        avgX /= samplesX.Count;
                        avgY /= samplesY.Count;

                        // Negate the drift and convert to percentage of full range
                        CenterOffsetX = Math.Round(-avgX / 32768.0 * 100.0, 1);
                        CenterOffsetY = Math.Round(-avgY / 32768.0 * 100.0, 1);
                        IsCalibrating = false;
                    }
                }
                catch
                {
                    timer.Stop();
                    IsCalibrating = false;
                }
            };
            timer.Start();
        }

        private DispatcherTimer _centerTimer;

        /// <summary>Aborts an in-flight center calibration without committing
        /// its samples. Twin of StopBoundaryCalibration(commit: false).</summary>
        public void StopCalibration()
        {
            if (_centerTimer != null)
            {
                try { _centerTimer.Stop(); } catch { }
                _centerTimer = null;
            }
            IsCalibrating = false;
        }

        // ────────────────────────────────────────────────
        //  Boundary calibration (#174)
        // ────────────────────────────────────────────────

        private string _boundaryMap = "";
        /// <summary>Serialized measured boundary (StickBoundary format). Empty =
        /// uncalibrated, no reshaping. The setter rebuilds the radar overlay and
        /// the circularity readout.</summary>
        public string BoundaryMap
        {
            get => _boundaryMap;
            set
            {
                if (SetProperty(ref _boundaryMap, value ?? ""))
                {
                    RebuildBoundaryVisuals();
                    OnPropertyChanged(nameof(HasBoundaryCalibration));
                    OnPropertyChanged(nameof(BoundaryButtonText));
                }
            }
        }

        public bool HasBoundaryCalibration => !string.IsNullOrEmpty(_boundaryMap);

        /// <summary>Boundary calibration is offered only for the two primary
        /// physical thumbsticks the runtime warp actually covers (Step 3
        /// reshapes sticks 0/1). Set at construction: true for the Xbox/
        /// PlayStation two-stick grid and the Extended primary sticks 0/1,
        /// false for the KBM mouse/scroll pseudo-sticks and Extended custom
        /// sticks 2+ (warp deferred). NOT derived from AxisXIndex, which is -1
        /// for gamepad output and would wrongly hide the default case.</summary>
        public bool SupportsBoundaryCalibration { get; }

        private bool _isCalibratingBoundary;
        public bool IsCalibratingBoundary
        {
            get => _isCalibratingBoundary;
            set { if (SetProperty(ref _isCalibratingBoundary, value)) OnPropertyChanged(nameof(BoundaryButtonText)); }
        }

        private int _boundarySectorsRemaining;
        public int BoundarySectorsRemaining
        {
            get => _boundarySectorsRemaining;
            set { if (SetProperty(ref _boundarySectorsRemaining, value)) OnPropertyChanged(nameof(BoundaryButtonText)); }
        }

        /// <summary>Button caption: idle prompt (Calibrate / Recalibrate), the
        /// live "N sectors left" countdown during a sweep, or the second-lap
        /// prompt once every sector is covered but the two-rotation error-
        /// reduction pass is still running.</summary>
        public string BoundaryButtonText => _isCalibratingBoundary
            ? (_boundarySectorsRemaining > 0
                ? string.Format(Resources.Strings.Strings.Instance.Pad_Sticks_Boundary_Sweeping, _boundarySectorsRemaining)
                : Resources.Strings.Strings.Instance.Pad_Sticks_Boundary_SecondLap)
            : (HasBoundaryCalibration
                ? Resources.Strings.Strings.Instance.Pad_Sticks_Boundary_Recalibrate
                : Resources.Strings.Strings.Instance.Pad_Sticks_Boundary_Calibrate);

        private PointCollection _boundaryPolygonPoints = new();
        /// <summary>Measured boundary as a polygon in the 200x200 radar plot,
        /// bound by the card overlay so the calibration reads as part of the
        /// existing instrument.</summary>
        public PointCollection BoundaryPolygonPoints
        {
            get => _boundaryPolygonPoints;
            private set => SetProperty(ref _boundaryPolygonPoints, value);
        }

        private string _boundaryCircularityText = "";
        public string BoundaryCircularityText
        {
            get => _boundaryCircularityText;
            private set => SetProperty(ref _boundaryCircularityText, value);
        }

        private void RebuildBoundaryVisuals()
        {
            // Convex outline so the radar overlay and the circularity readout
            // reflect the same wedge-free boundary the warp uses. A stick the
            // warp does not cover shows none, also with a map that Copy From
            // brought along from a gamepad's stick.
            var data = SupportsBoundaryCalibration ? StickBoundary.Convexify(StickBoundary.Parse(_boundaryMap)) : null;
            BoundaryPolygonPoints = StickBoundary.PlotPolygon(data, IsYDownPositive);
            BoundaryCircularityText = data == null
                ? string.Empty
                : string.Format(Resources.Strings.Strings.Instance.Pad_Sticks_Boundary_Circularity,
                    StickBoundary.Circularity(data));
        }

        private DispatcherTimer _boundaryTimer;
        private double[] _boundaryCapture;
        private bool _boundaryHavePrev;
        private double _boundaryPrevX, _boundaryPrevY;
        private int _boundaryElapsedTicks;
        // Angular travel accumulated near the rim, for the two-rotation
        // requirement. The map is max-only, so a second full lap re-visits
        // every sector and corrects any that lap one only grazed below the
        // true rim (undersampling the auto-commit-on-first-coverage allowed).
        private double _boundaryTravel;
        private double _boundaryPrevAngle;
        private bool _boundaryPrevAngleValid;

        /// <summary>Runs a coverage-driven boundary sweep on a ~60 Hz timer,
        /// growing the map from consecutive raw-position pairs (HardwareRawX/Y,
        /// the pre-tuning source the center calibration also uses) and updating
        /// the live radar. Auto-completes only when every sector is covered AND
        /// at least two full rotations have been swept (the second pass reduces
        /// error: max-only samples can only rise toward the true rim), with a
        /// 30 s safety cap. Clicking again while sweeping commits early.</summary>
        public void StartBoundaryCalibration()
        {
            if (IsCalibratingBoundary) { StopBoundaryCalibration(commit: true); return; }
            IsCalibratingBoundary = true;
            _boundaryCapture = StickBoundary.NewMap();
            _boundaryHavePrev = false;
            _boundaryElapsedTicks = 0;
            _boundaryTravel = 0.0;
            _boundaryPrevAngleValid = false;
            BoundarySectorsRemaining = StickBoundary.SampleCount;

            _boundaryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _boundaryTimer.Tick += (s, e) =>
            {
                try
                {
                    double x = HardwareRawX / 32768.0, y = HardwareRawY / 32768.0;
                    if (_boundaryHavePrev)
                        StickBoundary.UpdateFromSegment(_boundaryCapture, _boundaryPrevX, _boundaryPrevY, x, y);
                    _boundaryPrevX = x; _boundaryPrevY = y; _boundaryHavePrev = true;

                    // Accumulate rim travel: only positions well away from
                    // center count toward the rotation total, so wiggling at
                    // center cannot fake a lap.
                    double r = Math.Sqrt(x * x + y * y);
                    if (r > 0.35)
                    {
                        double a = Math.Atan2(y, x);
                        if (_boundaryPrevAngleValid)
                        {
                            double d = a - _boundaryPrevAngle;
                            if (d > Math.PI) d -= 2 * Math.PI;
                            if (d < -Math.PI) d += 2 * Math.PI;
                            _boundaryTravel += Math.Abs(d);
                        }
                        _boundaryPrevAngle = a;
                        _boundaryPrevAngleValid = true;
                    }
                    else
                    {
                        _boundaryPrevAngleValid = false;
                    }

                    // Show the convex outline live, so the notch a fast transit
                    // paints never appears and snaps out; the user sees a clean
                    // boundary grow.
                    BoundaryPolygonPoints = StickBoundary.PlotPolygon(StickBoundary.Convexify(_boundaryCapture), IsYDownPositive);
                    BoundarySectorsRemaining = StickBoundary.RemainingSectors(_boundaryCapture);

                    _boundaryElapsedTicks++;
                    bool covered = BoundarySectorsRemaining == 0;
                    bool twoLaps = _boundaryTravel >= 4 * Math.PI;
                    if ((covered && twoLaps) || _boundaryElapsedTicks > 1875)
                        StopBoundaryCalibration(commit: true);
                }
                catch { StopBoundaryCalibration(commit: false); }
            };
            _boundaryTimer.Start();
        }

        private void StopBoundaryCalibration(bool commit)
        {
            _boundaryTimer?.Stop();
            _boundaryTimer = null;
            IsCalibratingBoundary = false;
            if (commit && _boundaryCapture != null)
            {
                int filled = StickBoundary.BackfillGaps(_boundaryCapture);
                // Require a genuine sweep (at least half the rim reached) before
                // committing, so a stray click can't save a spike. Store the
                // convex outline so the saved map is wedge-free from the start.
                if (filled >= StickBoundary.SampleCount / 2)
                    BoundaryMap = StickBoundary.Serialize(StickBoundary.Convexify(_boundaryCapture));
                else
                    RebuildBoundaryVisuals(); // discard the partial overlay
            }
            else
            {
                RebuildBoundaryVisuals();
            }
            _boundaryCapture = null;
            _boundaryHavePrev = false;
        }

        private ICommand _calibrateBoundaryCommand;
        public ICommand CalibrateBoundaryCommand =>
            _calibrateBoundaryCommand ??= new RelayCommand(StartBoundaryCalibration);

        private ICommand _resetBoundaryCommand;
        public ICommand ResetBoundaryCommand => _resetBoundaryCommand ??= new RelayCommand(() =>
        {
            if (IsCalibratingBoundary) StopBoundaryCalibration(commit: false);
            BoundaryMap = string.Empty;
        });
    }
}
