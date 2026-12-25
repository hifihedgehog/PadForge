using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using PadForge.Resources.Strings;
using PadForge.Services;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Touchpad-gestures partial: per-(active device, pad-index) settings
    /// surfaced to the Touchpad group. Mirrors the same load/sync rhythm as
    /// the gyro tuning partial — Load* reads PadSetting.TouchpadSettings[]
    /// into VM fields under <c>_loadingTouchpadGestures</c> guard, setters
    /// push back to the same entry. The write to that entry, which the
    /// live gesture engine reads, happens at the setter tail
    /// (PushIfNotLoading) and in MainWindow's PropertyChanged hook for the
    /// Touchpad group's fields, NOT from
    /// InputService.SyncViewModelToPadSetting, which never calls it.
    /// </summary>
    public partial class PadViewModel
    {
        private bool _loadingTouchpadGestures;

        // ─── Active touchpad pivot ────────────────────

        private int _selectedTouchpadIndex;

        /// <summary>Which pad of the active device the Touchpad group shows
        /// and edits (0..MaxTouchpadIndex-1), and where the recorder and the
        /// live input preview point. Settings are per (device, pad), so a
        /// change reloads the chosen pad's settings into every card. Devices
        /// with one pad pin this to 0 and hide the pivot.</summary>
        public int SelectedTouchpadIndex
        {
            get => _selectedTouchpadIndex;
            set
            {
                if (value < 0) value = 0;
                if (!SetProperty(ref _selectedTouchpadIndex, value)) return;
                // EVERY card pivots on this. Settings are per (device, pad),
                // so switching pads must pull that pad's whole bundle in or
                // the group would show the previous pad's values and the next
                // edit would write them onto the wrong pad.
                if (!_loadingTouchpadGestures) LoadTouchpadGestureSettingsForActiveDevice();
            }
        }

        private int _maxTouchpadIndex = 1;

        /// <summary>Number of touchpads on the active device (0 when no
        /// touchpad-capable device is selected). UI binds the pad pivot's
        /// item-count to this and hides the pivot when &lt;= 1.</summary>
        public int MaxTouchpadIndex
        {
            get => _maxTouchpadIndex;
            private set
            {
                if (SetProperty(ref _maxTouchpadIndex, Math.Max(0, value)))
                {
                    // A pad past the new count goes back to the first, before
                    // the list is raised: a pick the new list does not hold
                    // left the box blank over the old index.
                    if (_selectedTouchpadIndex >= Math.Max(1, _maxTouchpadIndex)) SelectedTouchpadIndex = 0;
                    OnPropertyChanged(nameof(HasMultipleTouchpads));
                    OnPropertyChanged(nameof(TouchpadIndexOptions));
                }
            }
        }

        public bool HasMultipleTouchpads => _maxTouchpadIndex > 1;

        /// <summary>Helper for ComboBox ItemsSource — a fresh sequence
        /// 0..MaxTouchpadIndex-1.</summary>
        public IEnumerable<int> TouchpadIndexOptions =>
            Enumerable.Range(0, Math.Max(1, _maxTouchpadIndex));

        // ─── Detection card ───────────────────────────

        private bool _touchpadGesturesEnabled;
        public bool TouchpadGesturesEnabled
        {
            get => _touchpadGesturesEnabled;
            set
            {
                if (SetProperty(ref _touchpadGesturesEnabled, value))
                {
                    PushIfNotLoading();
                    OnPropertyChanged(nameof(TouchpadInBoxSectionEnabled));
                    OnPropertyChanged(nameof(TouchpadCustomSectionEnabled));
                }
            }
        }

        private string _touchpadGestureMode = "Both";

        /// <summary>"InBoxOnly", "CustomOnly", or "Both". Mirrors
        /// <see cref="TouchpadGestureSettings.Mode"/>.</summary>
        public string TouchpadGestureMode
        {
            get => _touchpadGestureMode;
            set
            {
                var s = string.IsNullOrEmpty(value) ? "Both" : value;
                if (SetProperty(ref _touchpadGestureMode, s))
                {
                    PushIfNotLoading();
                    OnPropertyChanged(nameof(TouchpadInBoxSectionEnabled));
                    OnPropertyChanged(nameof(TouchpadCustomSectionEnabled));
                }
            }
        }

        /// <summary>True while the In-Box Gestures card's toggles can
        /// actually take effect: the master switch is on and Recognize
        /// includes the in-box catalog. The card grays out and shows a
        /// pointer to the Gesture Detection card otherwise. Users kept
        /// checking category boxes with the master off and concluding
        /// the gestures were missing from the mapping list (#177/#178).</summary>
        public bool TouchpadInBoxSectionEnabled =>
            _touchpadGesturesEnabled
            && !string.Equals(_touchpadGestureMode, "CustomOnly", StringComparison.OrdinalIgnoreCase);

        /// <summary>True while the Custom Gestures card can take effect:
        /// master switch on and Recognize includes the custom catalog.</summary>
        public bool TouchpadCustomSectionEnabled =>
            _touchpadGesturesEnabled
            && !string.Equals(_touchpadGestureMode, "InBoxOnly", StringComparison.OrdinalIgnoreCase);

        private int _touchpadCooldownMs = 100;
        public int TouchpadCooldownMs
        {
            get => _touchpadCooldownMs;
            set
            {
                var v = Math.Clamp(value, 0, 5000);
                if (SetProperty(ref _touchpadCooldownMs, v)) PushIfNotLoading();
            }
        }

        // ─── In-box gestures card ─────────────────────

        private double _touchpadSwipeDistanceThreshold = 0.15;
        public double TouchpadSwipeDistanceThreshold
        {
            get => _touchpadSwipeDistanceThreshold;
            set
            {
                var v = Math.Clamp(value, 0.01, 1.0);
                if (SetProperty(ref _touchpadSwipeDistanceThreshold, v)) PushIfNotLoading();
            }
        }

        private int _touchpadSwipeTimeWindowMs = 500;
        public int TouchpadSwipeTimeWindowMs
        {
            get => _touchpadSwipeTimeWindowMs;
            set
            {
                var v = Math.Clamp(value, 50, 5000);
                if (SetProperty(ref _touchpadSwipeTimeWindowMs, v)) PushIfNotLoading();
            }
        }

        private bool _touchpadEnableFourWaySwipes;
        public bool TouchpadEnableFourWaySwipes
        {
            get => _touchpadEnableFourWaySwipes;
            set { if (SetProperty(ref _touchpadEnableFourWaySwipes, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableEightWaySwipes;
        public bool TouchpadEnableEightWaySwipes
        {
            get => _touchpadEnableEightWaySwipes;
            set { if (SetProperty(ref _touchpadEnableEightWaySwipes, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableRadialZones;
        public bool TouchpadEnableRadialZones
        {
            get => _touchpadEnableRadialZones;
            set { if (SetProperty(ref _touchpadEnableRadialZones, value)) PushIfNotLoading(); }
        }

        private int _touchpadRadialZoneCount = 8;
        public int TouchpadRadialZoneCount
        {
            get => _touchpadRadialZoneCount;
            set
            {
                int v = value;
                if (v != 4 && v != 6 && v != 8 && v != 12) v = 8;
                if (SetProperty(ref _touchpadRadialZoneCount, v)) PushIfNotLoading();
            }
        }

        /// <summary>Canonical zone-count choices for the radial-menu UI
        /// dropdown. Static collection — same options on every pad.</summary>
        public IReadOnlyList<int> TouchpadRadialZoneCountOptions { get; } = new[] { 4, 6, 8, 12 };

        private double _touchpadRadialCenterDeadzone = 0.30;
        public double TouchpadRadialCenterDeadzone
        {
            get => _touchpadRadialCenterDeadzone;
            set
            {
                var v = Math.Clamp(value, 0.0, 0.9);
                if (SetProperty(ref _touchpadRadialCenterDeadzone, v)) PushIfNotLoading();
            }
        }

        private bool _touchpadEnableTouchSpots;
        public bool TouchpadEnableTouchSpots
        {
            get => _touchpadEnableTouchSpots;
            set { if (SetProperty(ref _touchpadEnableTouchSpots, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableTaps;
        public bool TouchpadEnableTaps
        {
            get => _touchpadEnableTaps;
            set { if (SetProperty(ref _touchpadEnableTaps, value)) PushIfNotLoading(); }
        }

        private int _touchpadTapTimeWindowMs = 350;
        public int TouchpadTapTimeWindowMs
        {
            get => _touchpadTapTimeWindowMs;
            set
            {
                var v = Math.Clamp(value, 30, 1000);
                if (SetProperty(ref _touchpadTapTimeWindowMs, v)) PushIfNotLoading();
            }
        }

        private int _touchpadMultiTapGapMs = 300;
        public int TouchpadMultiTapGapMs
        {
            get => _touchpadMultiTapGapMs;
            set
            {
                var v = Math.Clamp(value, 50, 2000);
                if (SetProperty(ref _touchpadMultiTapGapMs, v)) PushIfNotLoading();
            }
        }

        private bool _touchpadEnableLongPress;
        public bool TouchpadEnableLongPress
        {
            get => _touchpadEnableLongPress;
            set { if (SetProperty(ref _touchpadEnableLongPress, value)) PushIfNotLoading(); }
        }

        private int _touchpadLongPressTimeWindowMs = 500;
        public int TouchpadLongPressTimeWindowMs
        {
            get => _touchpadLongPressTimeWindowMs;
            set
            {
                var v = Math.Clamp(value, 100, 5000);
                if (SetProperty(ref _touchpadLongPressTimeWindowMs, v)) PushIfNotLoading();
            }
        }

        private bool _touchpadEnableTwoFingerSwipes;
        public bool TouchpadEnableTwoFingerSwipes
        {
            get => _touchpadEnableTwoFingerSwipes;
            set { if (SetProperty(ref _touchpadEnableTwoFingerSwipes, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnablePinchSpread;
        public bool TouchpadEnablePinchSpread
        {
            get => _touchpadEnablePinchSpread;
            set { if (SetProperty(ref _touchpadEnablePinchSpread, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableRotate;
        public bool TouchpadEnableRotate
        {
            get => _touchpadEnableRotate;
            set { if (SetProperty(ref _touchpadEnableRotate, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableThreeFingerGestures;
        public bool TouchpadEnableThreeFingerGestures
        {
            get => _touchpadEnableThreeFingerGestures;
            set { if (SetProperty(ref _touchpadEnableThreeFingerGestures, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableFourFingerGestures;
        public bool TouchpadEnableFourFingerGestures
        {
            get => _touchpadEnableFourFingerGestures;
            set { if (SetProperty(ref _touchpadEnableFourFingerGestures, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableFiveFingerGestures;
        public bool TouchpadEnableFiveFingerGestures
        {
            get => _touchpadEnableFiveFingerGestures;
            set { if (SetProperty(ref _touchpadEnableFiveFingerGestures, value)) PushIfNotLoading(); }
        }

        private bool _touchpadEnableShapeGestures;
        public bool TouchpadEnableShapeGestures
        {
            get => _touchpadEnableShapeGestures;
            set { if (SetProperty(ref _touchpadEnableShapeGestures, value)) PushIfNotLoading(); }
        }

        private double _touchpadGestureMatchThreshold = 3.0;

        /// <summary>Shape-recognizer matching threshold. Lower = stricter
        /// matches; higher = looser. Default 3.0 matches
        /// <see cref="Engine.Touchpad.TouchpadGestureSettings.GestureMatchThreshold"/>'s
        /// default; the engine's $Q-based <see cref="Engine.Touchpad.ShapeRecognizer"/>
        /// uses the same numeric scale as the previous $P implementation
        /// so user-tuned values transfer across the migration.</summary>
        public double TouchpadGestureMatchThreshold
        {
            get => _touchpadGestureMatchThreshold;
            set
            {
                var v = Math.Clamp(value, 0.1, 10.0);
                if (SetProperty(ref _touchpadGestureMatchThreshold, v)) PushIfNotLoading();
            }
        }

        // ─── Joystick / D-pad output card ─────────────

        private bool _touchpadEnableJoystickOutput;
        public bool TouchpadEnableJoystickOutput
        {
            get => _touchpadEnableJoystickOutput;
            set { if (SetProperty(ref _touchpadEnableJoystickOutput, value)) PushIfNotLoading(); }
        }

        private double _touchpadJoystickMaxRadius = 0.30;
        public double TouchpadJoystickMaxRadius
        {
            get => _touchpadJoystickMaxRadius;
            set
            {
                var v = Math.Clamp(value, 0.05, 0.5);
                if (SetProperty(ref _touchpadJoystickMaxRadius, v)) PushIfNotLoading();
            }
        }

        private double _touchpadJoystickInnerDeadzone = 0.02;
        public double TouchpadJoystickInnerDeadzone
        {
            get => _touchpadJoystickInnerDeadzone;
            set
            {
                var v = Math.Clamp(value, 0.0, 0.10);
                if (SetProperty(ref _touchpadJoystickInnerDeadzone, v)) PushIfNotLoading();
            }
        }

        private string _touchpadJoystickDPadMode = "FourWay";

        /// <summary>"Off" / "FourWay" / "EightWay". Mirrors
        /// <see cref="TouchpadGestureSettings.JoystickDPadMode"/>.</summary>
        public string TouchpadJoystickDPadMode
        {
            get => _touchpadJoystickDPadMode;
            set
            {
                var s = string.IsNullOrEmpty(value) ? "FourWay" : value;
                if (SetProperty(ref _touchpadJoystickDPadMode, s)) PushIfNotLoading();
            }
        }

        private double _touchpadJoystickDPadActivationThreshold = 0.15;
        public double TouchpadJoystickDPadActivationThreshold
        {
            get => _touchpadJoystickDPadActivationThreshold;
            set
            {
                var v = Math.Clamp(value, 0.05, 0.5);
                if (SetProperty(ref _touchpadJoystickDPadActivationThreshold, v)) PushIfNotLoading();
            }
        }

        // ─── Mouse output card (touchpad-as-mouse tuning) ─────────────

        private double _touchpadMouseSensitivityX = 1.0;
        public double TouchpadMouseSensitivityX
        {
            get => _touchpadMouseSensitivityX;
            set
            {
                var v = Math.Clamp(value, 0.05, 10.0);
                if (SetProperty(ref _touchpadMouseSensitivityX, v)) PushIfNotLoading();
            }
        }

        private double _touchpadMouseSensitivityY = 1.0;
        public double TouchpadMouseSensitivityY
        {
            get => _touchpadMouseSensitivityY;
            set
            {
                var v = Math.Clamp(value, 0.05, 10.0);
                if (SetProperty(ref _touchpadMouseSensitivityY, v)) PushIfNotLoading();
            }
        }

        private bool _touchpadMouseInvertX;
        public bool TouchpadMouseInvertX
        {
            get => _touchpadMouseInvertX;
            set { if (SetProperty(ref _touchpadMouseInvertX, value)) PushIfNotLoading(); }
        }

        private bool _touchpadMouseInvertY;
        public bool TouchpadMouseInvertY
        {
            get => _touchpadMouseInvertY;
            set { if (SetProperty(ref _touchpadMouseInvertY, value)) PushIfNotLoading(); }
        }

        private bool _touchpadMouseMomentum;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentum"/>:
        /// the cursor coasts on after the finger lifts instead of stopping
        /// dead, the trackball feel the Steam Controller's lizard mode has.</summary>
        public bool TouchpadMouseMomentum
        {
            get => _touchpadMouseMomentum;
            set { if (SetProperty(ref _touchpadMouseMomentum, value)) PushIfNotLoading(); }
        }

        private double _touchpadMouseMomentumDecay = 0.90;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentumDecay"/>:
        /// scales the constant coast deceleration, 0.80 = full friction,
        /// 1.00 = frictionless. Higher glides longer. Clamped to the band
        /// the engine reads.</summary>
        public double TouchpadMouseMomentumDecay
        {
            get => _touchpadMouseMomentumDecay;
            set
            {
                double v = Math.Clamp(value, 0.80, 1.00);
                if (SetProperty(ref _touchpadMouseMomentumDecay, v)) PushIfNotLoading();
            }
        }

        private double _touchpadMomentumMaxSpeed;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentumMaxSpeed"/>:
        /// the fling launch ceiling in pad widths per second, 0 = off.</summary>
        public double TouchpadMomentumMaxSpeed
        {
            get => _touchpadMomentumMaxSpeed;
            set { if (SetProperty(ref _touchpadMomentumMaxSpeed, Math.Clamp(value, 0, 30))) PushIfNotLoading(); }
        }

        private double _touchpadMomentumMinLift = 0.286;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentumMinLift"/>:
        /// the lift-velocity gate, default at the old hardcoded value.</summary>
        public double TouchpadMomentumMinLift
        {
            get => _touchpadMomentumMinLift;
            set { if (SetProperty(ref _touchpadMomentumMinLift, Math.Clamp(value, 0, 2))) PushIfNotLoading(); }
        }

        private double _touchpadMomentumFlingGain = 1.0;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentumFlingGain"/>:
        /// launch-speed multiplier that leaves drag speed alone.</summary>
        public double TouchpadMomentumFlingGain
        {
            get => _touchpadMomentumFlingGain;
            set { if (SetProperty(ref _touchpadMomentumFlingGain, Math.Clamp(value, 0.1, 5.0))) PushIfNotLoading(); }
        }

        private bool _touchpadMomentumStacking;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseMomentumStacking"/>.</summary>
        public bool TouchpadMomentumStacking
        {
            get => _touchpadMomentumStacking;
            set { if (SetProperty(ref _touchpadMomentumStacking, value)) PushIfNotLoading(); }
        }

        private string _touchpadPointerResponse = "Simple";
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.PointerResponse"/>.
        /// Simple applies the Acceleration slider; Trackpad runs the ported
        /// libinput curve, which is the only one of the two that can move the
        /// cursor SLOWER than the finger for fine control.</summary>
        public string TouchpadPointerResponse
        {
            get => _touchpadPointerResponse;
            set
            {
                string x = string.IsNullOrEmpty(value) ? "Simple" : value;
                if (SetProperty(ref _touchpadPointerResponse, x))
                {
                    OnPropertyChanged(nameof(TouchpadPointerResponseIsSimple));
                    OnPropertyChanged(nameof(TouchpadPointerResponseIsTrackpad));
                    PushIfNotLoading();
                }
            }
        }

        /// <summary>Row visibility: each profile's own knobs show only for it,
        /// so the card never presents two competing models at once.</summary>
        public bool TouchpadPointerResponseIsSimple =>
            !string.Equals(_touchpadPointerResponse, "Trackpad", StringComparison.Ordinal);

        public bool TouchpadPointerResponseIsTrackpad =>
            string.Equals(_touchpadPointerResponse, "Trackpad", StringComparison.Ordinal);

        private double _touchpadTrackpadThreshold = 130;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.TrackpadThresholdMmPerSec"/>.
        /// libinput's own default and its single exposed tunable.</summary>
        public double TouchpadTrackpadThreshold
        {
            get => _touchpadTrackpadThreshold;
            set
            {
                double x = Math.Clamp(value, 20.0, 600.0);
                if (SetProperty(ref _touchpadTrackpadThreshold, x)) PushIfNotLoading();
            }
        }

        private double _touchpadTrackpadPadWidthMm = 69;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.TrackpadPadWidthMm"/>.
        /// Decides whether the precision region is reachable at all: a pad
        /// cannot report slower than one coordinate unit per report, and on a
        /// DS4 that quantum only falls under the curve's 7 mm/s knee below
        /// about 54 mm. Range starts at 20 mm so small pads are expressible.</summary>
        public double TouchpadTrackpadPadWidthMm
        {
            get => _touchpadTrackpadPadWidthMm;
            set
            {
                double x = Math.Clamp(value, 20.0, 150.0);
                if (SetProperty(ref _touchpadTrackpadPadWidthMm, x)) PushIfNotLoading();
            }
        }

        private double _touchpadMouseAcceleration;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseAcceleration"/>:
        /// rate-dependent cursor gain, so a fast drag covers more screen than
        /// the same distance dragged slowly. 0 = off, a flat sensitivity.
        /// Sensitivity cannot express this, which is why it is its own knob
        /// and not a widened range on that one.</summary>
        public double TouchpadMouseAcceleration
        {
            get => _touchpadMouseAcceleration;
            set
            {
                double x = Math.Clamp(value, 0.0, 5.0);
                if (SetProperty(ref _touchpadMouseAcceleration, x)) PushIfNotLoading();
            }
        }

        private bool _touchpadMouseJitterReduction = true;
        /// <summary>Mirrors <see cref="TouchpadGestureSettings.MouseJitterReduction"/>:
        /// bends the tremor band down a curve rather than cutting it, so a
        /// resting hand stops shivering the cursor without fine movement
        /// going dead.</summary>
        public bool TouchpadMouseJitterReduction
        {
            get => _touchpadMouseJitterReduction;
            set { if (SetProperty(ref _touchpadMouseJitterReduction, value)) PushIfNotLoading(); }
        }

        private double _touchpadTapMaxMotion = 0.04;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.TapMaxMotion"/>:
        /// How far a finger may travel and still count as a tap, in pad widths.
        /// Its sibling TapTimeWindowMs caps how LONG the tap may take. Both
        /// bound the same gesture, so exposing only the time half let a user
        /// widen the window while a drifting finger still failed the
        /// distance test with nothing on screen to explain why.</summary>
        public double TouchpadTapMaxMotion
        {
            get => _touchpadTapMaxMotion;
            set
            {
                var v = Math.Clamp(value, 0.01, 0.30);
                if (SetProperty(ref _touchpadTapMaxMotion, v)) PushIfNotLoading();
            }
        }

        private double _touchpadLongPressMaxMotion = 0.05;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.LongPressMaxMotion"/>:
        /// How far a finger may drift during a hold and still count as a long
        /// press rather than a swipe. Needs more headroom than a tap because
        /// drift accumulates over the longer window.</summary>
        public double TouchpadLongPressMaxMotion
        {
            get => _touchpadLongPressMaxMotion;
            set
            {
                var v = Math.Clamp(value, 0.01, 0.30);
                if (SetProperty(ref _touchpadLongPressMaxMotion, v)) PushIfNotLoading();
            }
        }

        private double _touchpadTwoFingerSwipeAngularTolerance = 25;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.TwoFingerSwipeAngularTolerance"/>:
        /// Maximum angle between the two fingers' motion vectors for a
        /// two-finger swipe. Wider tolerance accepts sloppier swipes at the
        /// cost of stealing gestures from pinch and rotate.</summary>
        public double TouchpadTwoFingerSwipeAngularTolerance
        {
            get => _touchpadTwoFingerSwipeAngularTolerance;
            set
            {
                var v = Math.Clamp(value, 5, 90);
                if (SetProperty(ref _touchpadTwoFingerSwipeAngularTolerance, v)) PushIfNotLoading();
            }
        }

        private double _touchpadPinchThreshold = 0.25;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.PinchThreshold"/>:
        /// Fractional change in the distance between two fingers before a
        /// pinch or spread fires.</summary>
        public double TouchpadPinchThreshold
        {
            get => _touchpadPinchThreshold;
            set
            {
                var v = Math.Clamp(value, 0.05, 1.00);
                if (SetProperty(ref _touchpadPinchThreshold, v)) PushIfNotLoading();
            }
        }

        private double _touchpadRotateThresholdDegrees = 20;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.RotateThresholdDegrees"/>:
        /// Angular change before a rotate fires.</summary>
        public double TouchpadRotateThresholdDegrees
        {
            get => _touchpadRotateThresholdDegrees;
            set
            {
                var v = Math.Clamp(value, 5, 90);
                if (SetProperty(ref _touchpadRotateThresholdDegrees, v)) PushIfNotLoading();
            }
        }

        // ─── Absolute pointer card (#9 B-15) ──────────────────────────

        /// <summary>Mirrors TouchpadGestureSettings.PointerRegionAuthored.
        /// Not a slider: set by the four region setters below, read by the
        /// engine to decide whether this pad's region comes from these
        /// settings or from an imported mapping source.</summary>
        private bool _touchpadPointerRegionAuthored;

        private double _touchpadPointerRegionSizeX = 1.0;

        /// <summary><para>Mirrors <see cref="TouchpadGestureSettings.PointerRegionSizeX"/>:
        /// the width of the screen rectangle the "Touchpad N Pointer X"
        /// absolute cursor sources map onto, as a fraction of screen width.
        /// 1.0 is Steam's full-screen 1:1 map.</para>
        /// <para>The floor is 0.05, NOT the 1.0 the superseded stretch knob
        /// used. A region smaller than the screen is the common authored
        /// case (an imported config confining a pad to a menu strip), and
        /// the old floor made every one of them unrepresentable.</para></summary>
        public double TouchpadPointerRegionSizeX
        {
            get => _touchpadPointerRegionSizeX;
            set
            {
                var v = Math.Clamp(value, 0.05, 3.0);
                if (!SetProperty(ref _touchpadPointerRegionSizeX, v)) return;
                // A user edit hands this pad's region over from the
                // imported source geometry to these settings.
                if (!_loadingTouchpadGestures) _touchpadPointerRegionAuthored = true;
                PushIfNotLoading();
            }
        }

        private double _touchpadPointerRegionSizeY = 1.0;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.PointerRegionSizeY"/>.</summary>
        public double TouchpadPointerRegionSizeY
        {
            get => _touchpadPointerRegionSizeY;
            set
            {
                var v = Math.Clamp(value, 0.05, 3.0);
                if (!SetProperty(ref _touchpadPointerRegionSizeY, v)) return;
                // A user edit hands this pad's region over from the
                // imported source geometry to these settings.
                if (!_loadingTouchpadGestures) _touchpadPointerRegionAuthored = true;
                PushIfNotLoading();
            }
        }

        private double _touchpadPointerRegionCenterX = 0.5;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.PointerRegionCenterX"/>:
        /// where the rectangle sits horizontally, 0 = left edge, 1 = right.</summary>
        public double TouchpadPointerRegionCenterX
        {
            get => _touchpadPointerRegionCenterX;
            set
            {
                var v = Math.Clamp(value, 0.0, 1.0);
                if (!SetProperty(ref _touchpadPointerRegionCenterX, v)) return;
                // A user edit hands this pad's region over from the
                // imported source geometry to these settings.
                if (!_loadingTouchpadGestures) _touchpadPointerRegionAuthored = true;
                PushIfNotLoading();
            }
        }

        private double _touchpadPointerRegionCenterY = 0.5;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.PointerRegionCenterY"/>:
        /// 0 = TOP edge, 1 = bottom. Top-origin, unlike Steam's authored
        /// position_y, which the translator flips on the way in.</summary>
        public double TouchpadPointerRegionCenterY
        {
            get => _touchpadPointerRegionCenterY;
            set
            {
                var v = Math.Clamp(value, 0.0, 1.0);
                if (!SetProperty(ref _touchpadPointerRegionCenterY, v)) return;
                // A user edit hands this pad's region over from the
                // imported source geometry to these settings.
                if (!_loadingTouchpadGestures) _touchpadPointerRegionAuthored = true;
                PushIfNotLoading();
            }
        }

        // ─── Swipe haptics card (discussion #219) ─────

        private bool _touchpadSwipeHapticsEnabled;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.EnableSwipeHaptics"/>:
        /// short haptic ticks as the finger travels across this pad.
        /// Default off.</summary>
        public bool TouchpadSwipeHapticsEnabled
        {
            get => _touchpadSwipeHapticsEnabled;
            set { if (SetProperty(ref _touchpadSwipeHapticsEnabled, value)) PushIfNotLoading(); }
        }

        private double _touchpadSwipeHapticsIntensity = 0.5;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.SwipeHapticsIntensity"/>
        /// (0..1). Default 0.5, the Medium step of DS4MapperTest's
        /// intensity ladder.</summary>
        public double TouchpadSwipeHapticsIntensity
        {
            get => _touchpadSwipeHapticsIntensity;
            set
            {
                var v = Math.Clamp(value, 0.0, 1.0);
                if (SetProperty(ref _touchpadSwipeHapticsIntensity, v)) PushIfNotLoading();
            }
        }

        // ─── Click haptics card (#622) ─────

        private bool _touchpadClickHapticsEnabled;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.EnableClickHaptics"/>:
        /// a click when this pad goes down and another when it comes up.
        /// Default off.</summary>
        public bool TouchpadClickHapticsEnabled
        {
            get => _touchpadClickHapticsEnabled;
            set { if (SetProperty(ref _touchpadClickHapticsEnabled, value)) PushIfNotLoading(); }
        }

        private double _touchpadClickHapticsIntensity = 0.5;

        /// <summary>Mirrors <see cref="TouchpadGestureSettings.ClickHapticsIntensity"/>
        /// (0..1). Default 0.5.</summary>
        public double TouchpadClickHapticsIntensity
        {
            get => _touchpadClickHapticsIntensity;
            set
            {
                var v = Math.Clamp(value, 0.0, 1.0);
                if (SetProperty(ref _touchpadClickHapticsIntensity, v)) PushIfNotLoading();
            }
        }

        // ─── Custom gestures card ─────────────────────

        /// <summary>Profile-scoped custom touchpad gestures filtered by
        /// the active device's class. UI binds an ItemsControl to this.
        /// Refreshed via <see cref="RefreshCustomTouchpadGestures"/>.</summary>
        public ObservableCollection<TouchpadCustomGestureItem> CustomTouchpadGestures { get; }
            = new();

        /// <summary>True when zero custom gestures are saved. Drives the
        /// "no custom gestures" placeholder text visibility.</summary>
        public bool HasNoCustomTouchpadGestures => CustomTouchpadGestures.Count == 0;

        private RelayCommand _recordTouchpadGestureCommand;

        /// <summary>Opens the recorder dialog. Raises an event so the
        /// View can show the dialog without the VM taking a UI
        /// dependency. The event payload carries the (device, pad)
        /// the user is currently editing so the dialog mirrors live
        /// finger input from the right pad.</summary>
        public RelayCommand RecordTouchpadGestureCommand =>
            _recordTouchpadGestureCommand ??= new RelayCommand(() =>
            {
                var us = GetActiveUserSettingForTouchpad(out var guid);
                var args = new RecordTouchpadGestureArgs
                {
                    DeviceGuid = guid,
                    DeviceName = PadForge.Services.InputService.LocalizedDeviceName(SettingsManager.FindDeviceByInstanceGuid(guid))
                        ?? us?.InstanceName ?? string.Empty,
                    PadIndex = _selectedTouchpadIndex,
                };
                RecordTouchpadGestureRequested?.Invoke(this, args);
            });

        public event EventHandler<RecordTouchpadGestureArgs> RecordTouchpadGestureRequested;

        private RelayCommand<TouchpadCustomGestureItem> _deleteTouchpadGestureCommand;

        public RelayCommand<TouchpadCustomGestureItem> DeleteTouchpadGestureCommand =>
            _deleteTouchpadGestureCommand ??= new RelayCommand<TouchpadCustomGestureItem>(item =>
            {
                if (item == null) return;
                DeleteTouchpadGestureRequested?.Invoke(this, item);
            });

        public event EventHandler<TouchpadCustomGestureItem> DeleteTouchpadGestureRequested;

        // ─── Reset commands (per-row + per-card) ──────
        //
        // Defaults below mirror TouchpadGestureSettings.Default() and
        // the per-property initializers above so a reset round-trips
        // to "the engine's out-of-the-box behavior for this pad."

        private RelayCommand _resetTouchpadGesturesEnabledCommand;
        public RelayCommand ResetTouchpadGesturesEnabledCommand =>
            _resetTouchpadGesturesEnabledCommand ??= new RelayCommand(() => TouchpadGesturesEnabled = false);

        private RelayCommand _resetTouchpadGestureModeCommand;
        public RelayCommand ResetTouchpadGestureModeCommand =>
            _resetTouchpadGestureModeCommand ??= new RelayCommand(() => TouchpadGestureMode = "Both");

        private RelayCommand _resetTouchpadCooldownMsCommand;
        public RelayCommand ResetTouchpadCooldownMsCommand =>
            _resetTouchpadCooldownMsCommand ??= new RelayCommand(() => TouchpadCooldownMs = 100);

        private RelayCommand _resetTouchpadEnableFourWaySwipesCommand;
        public RelayCommand ResetTouchpadEnableFourWaySwipesCommand =>
            _resetTouchpadEnableFourWaySwipesCommand ??= new RelayCommand(() => TouchpadEnableFourWaySwipes = false);

        private RelayCommand _resetTouchpadEnableEightWaySwipesCommand;
        public RelayCommand ResetTouchpadEnableEightWaySwipesCommand =>
            _resetTouchpadEnableEightWaySwipesCommand ??= new RelayCommand(() => TouchpadEnableEightWaySwipes = false);

        private RelayCommand _resetTouchpadSwipeDistanceThresholdCommand;
        public RelayCommand ResetTouchpadSwipeDistanceThresholdCommand =>
            _resetTouchpadSwipeDistanceThresholdCommand ??= new RelayCommand(() => TouchpadSwipeDistanceThreshold = 0.15);

        private RelayCommand _resetTouchpadSwipeTimeWindowMsCommand;
        public RelayCommand ResetTouchpadSwipeTimeWindowMsCommand =>
            _resetTouchpadSwipeTimeWindowMsCommand ??= new RelayCommand(() => TouchpadSwipeTimeWindowMs = 500);

        private RelayCommand _resetTouchpadEnableRadialZonesCommand;
        public RelayCommand ResetTouchpadEnableRadialZonesCommand =>
            _resetTouchpadEnableRadialZonesCommand ??= new RelayCommand(() => TouchpadEnableRadialZones = false);

        private RelayCommand _resetTouchpadEnableTouchSpotsCommand;
        public RelayCommand ResetTouchpadEnableTouchSpotsCommand =>
            _resetTouchpadEnableTouchSpotsCommand ??= new RelayCommand(() => TouchpadEnableTouchSpots = false);

        private RelayCommand _resetTouchpadRadialZoneCountCommand;
        public RelayCommand ResetTouchpadRadialZoneCountCommand =>
            _resetTouchpadRadialZoneCountCommand ??= new RelayCommand(() => TouchpadRadialZoneCount = 8);

        private RelayCommand _resetTouchpadRadialCenterDeadzoneCommand;
        public RelayCommand ResetTouchpadRadialCenterDeadzoneCommand =>
            _resetTouchpadRadialCenterDeadzoneCommand ??= new RelayCommand(() => TouchpadRadialCenterDeadzone = 0.30);

        private RelayCommand _resetTouchpadEnableTapsCommand;
        public RelayCommand ResetTouchpadEnableTapsCommand =>
            _resetTouchpadEnableTapsCommand ??= new RelayCommand(() => TouchpadEnableTaps = false);

        private RelayCommand _resetTouchpadTapTimeWindowMsCommand;
        public RelayCommand ResetTouchpadTapTimeWindowMsCommand =>
            _resetTouchpadTapTimeWindowMsCommand ??= new RelayCommand(() => TouchpadTapTimeWindowMs = 350);

        private RelayCommand _resetTouchpadMultiTapGapMsCommand;
        public RelayCommand ResetTouchpadMultiTapGapMsCommand =>
            _resetTouchpadMultiTapGapMsCommand ??= new RelayCommand(() => TouchpadMultiTapGapMs = 300);

        private RelayCommand _resetTouchpadEnableLongPressCommand;
        public RelayCommand ResetTouchpadEnableLongPressCommand =>
            _resetTouchpadEnableLongPressCommand ??= new RelayCommand(() => TouchpadEnableLongPress = false);

        private RelayCommand _resetTouchpadLongPressTimeWindowMsCommand;
        public RelayCommand ResetTouchpadLongPressTimeWindowMsCommand =>
            _resetTouchpadLongPressTimeWindowMsCommand ??= new RelayCommand(() => TouchpadLongPressTimeWindowMs = 500);

        private RelayCommand _resetTouchpadEnableTwoFingerSwipesCommand;
        public RelayCommand ResetTouchpadEnableTwoFingerSwipesCommand =>
            _resetTouchpadEnableTwoFingerSwipesCommand ??= new RelayCommand(() => TouchpadEnableTwoFingerSwipes = false);

        private RelayCommand _resetTouchpadEnablePinchSpreadCommand;
        public RelayCommand ResetTouchpadEnablePinchSpreadCommand =>
            _resetTouchpadEnablePinchSpreadCommand ??= new RelayCommand(() => TouchpadEnablePinchSpread = false);

        private RelayCommand _resetTouchpadEnableRotateCommand;
        public RelayCommand ResetTouchpadEnableRotateCommand =>
            _resetTouchpadEnableRotateCommand ??= new RelayCommand(() => TouchpadEnableRotate = false);

        private RelayCommand _resetTouchpadEnableThreeFingerGesturesCommand;
        public RelayCommand ResetTouchpadEnableThreeFingerGesturesCommand =>
            _resetTouchpadEnableThreeFingerGesturesCommand ??= new RelayCommand(() => TouchpadEnableThreeFingerGestures = false);

        private RelayCommand _resetTouchpadEnableFourFingerGesturesCommand;
        public RelayCommand ResetTouchpadEnableFourFingerGesturesCommand =>
            _resetTouchpadEnableFourFingerGesturesCommand ??= new RelayCommand(() => TouchpadEnableFourFingerGestures = false);

        private RelayCommand _resetTouchpadEnableFiveFingerGesturesCommand;
        public RelayCommand ResetTouchpadEnableFiveFingerGesturesCommand =>
            _resetTouchpadEnableFiveFingerGesturesCommand ??= new RelayCommand(() => TouchpadEnableFiveFingerGestures = false);

        private RelayCommand _resetTouchpadEnableShapeGesturesCommand;
        public RelayCommand ResetTouchpadEnableShapeGesturesCommand =>
            _resetTouchpadEnableShapeGesturesCommand ??= new RelayCommand(() => TouchpadEnableShapeGestures = false);

        private RelayCommand _resetTouchpadGestureMatchThresholdCommand;
        public RelayCommand ResetTouchpadGestureMatchThresholdCommand =>
            _resetTouchpadGestureMatchThresholdCommand ??= new RelayCommand(() => TouchpadGestureMatchThreshold = 3.0);

        private RelayCommand _resetTouchpadDetectionCardCommand;

        /// <summary>Reset every Detection-card field to defaults.</summary>
        public RelayCommand ResetTouchpadDetectionCardCommand =>
            _resetTouchpadDetectionCardCommand ??= new RelayCommand(() =>
            {
                TouchpadGesturesEnabled = false;
                TouchpadGestureMode = "Both";
                TouchpadCooldownMs = 100;
            });

        private RelayCommand _resetTouchpadInBoxCardCommand;

        /// <summary>Reset every In-box-gestures card field to defaults.</summary>
        public RelayCommand ResetTouchpadInBoxCardCommand =>
            _resetTouchpadInBoxCardCommand ??= new RelayCommand(() =>
            {
                TouchpadEnableTouchSpots = false;
                TouchpadEnableFourWaySwipes = false;
                TouchpadEnableEightWaySwipes = false;
                TouchpadSwipeDistanceThreshold = 0.15;
                TouchpadSwipeTimeWindowMs = 500;
                TouchpadEnableRadialZones = false;
                TouchpadRadialZoneCount = 8;
                TouchpadRadialCenterDeadzone = 0.30;
                TouchpadEnableTaps = false;
                TouchpadTapTimeWindowMs = 350;
                TouchpadMultiTapGapMs = 300;
                TouchpadTapMaxMotion = 0.04;
                TouchpadEnableLongPress = false;
                TouchpadLongPressTimeWindowMs = 500;
                TouchpadLongPressMaxMotion = 0.05;
                TouchpadEnableTwoFingerSwipes = false;
                TouchpadTwoFingerSwipeAngularTolerance = 25;
                TouchpadEnablePinchSpread = false;
                TouchpadPinchThreshold = 0.25;
                TouchpadEnableRotate = false;
                TouchpadRotateThresholdDegrees = 20;
                TouchpadEnableThreeFingerGestures = false;
                TouchpadEnableFourFingerGestures = false;
                TouchpadEnableFiveFingerGestures = false;
                TouchpadEnableShapeGestures = false;
                TouchpadGestureMatchThreshold = 3.0;
            });

        // ─── Joystick / D-pad card reset commands ─────

        private RelayCommand _resetTouchpadEnableJoystickOutputCommand;
        public RelayCommand ResetTouchpadEnableJoystickOutputCommand =>
            _resetTouchpadEnableJoystickOutputCommand ??= new RelayCommand(() => TouchpadEnableJoystickOutput = false);

        private RelayCommand _resetTouchpadJoystickMaxRadiusCommand;
        public RelayCommand ResetTouchpadJoystickMaxRadiusCommand =>
            _resetTouchpadJoystickMaxRadiusCommand ??= new RelayCommand(() => TouchpadJoystickMaxRadius = 0.30);

        private RelayCommand _resetTouchpadJoystickInnerDeadzoneCommand;
        public RelayCommand ResetTouchpadJoystickInnerDeadzoneCommand =>
            _resetTouchpadJoystickInnerDeadzoneCommand ??= new RelayCommand(() => TouchpadJoystickInnerDeadzone = 0.02);

        private RelayCommand _resetTouchpadJoystickDPadModeCommand;
        public RelayCommand ResetTouchpadJoystickDPadModeCommand =>
            _resetTouchpadJoystickDPadModeCommand ??= new RelayCommand(() => TouchpadJoystickDPadMode = "FourWay");

        private RelayCommand _resetTouchpadJoystickDPadActivationThresholdCommand;
        public RelayCommand ResetTouchpadJoystickDPadActivationThresholdCommand =>
            _resetTouchpadJoystickDPadActivationThresholdCommand ??= new RelayCommand(() => TouchpadJoystickDPadActivationThreshold = 0.15);

        private RelayCommand _resetTouchpadJoystickCardCommand;

        /// <summary>Reset every Joystick / D-pad card field to defaults.</summary>
        public RelayCommand ResetTouchpadJoystickCardCommand =>
            _resetTouchpadJoystickCardCommand ??= new RelayCommand(() =>
            {
                TouchpadEnableJoystickOutput = false;
                TouchpadJoystickMaxRadius = 0.30;
                TouchpadJoystickInnerDeadzone = 0.02;
                TouchpadJoystickDPadMode = "FourWay";
                TouchpadJoystickDPadActivationThreshold = 0.15;
            });

        // ─── Mouse-output card reset commands ─────────

        private RelayCommand _resetTouchpadMouseSensitivityXCommand;
        public RelayCommand ResetTouchpadMouseSensitivityXCommand =>
            _resetTouchpadMouseSensitivityXCommand ??= new RelayCommand(() => TouchpadMouseSensitivityX = 1.0);

        private RelayCommand _resetTouchpadMouseSensitivityYCommand;
        public RelayCommand ResetTouchpadMouseSensitivityYCommand =>
            _resetTouchpadMouseSensitivityYCommand ??= new RelayCommand(() => TouchpadMouseSensitivityY = 1.0);

        private RelayCommand _resetTouchpadMouseInvertXCommand;
        public RelayCommand ResetTouchpadMouseInvertXCommand =>
            _resetTouchpadMouseInvertXCommand ??= new RelayCommand(() => TouchpadMouseInvertX = false);

        private RelayCommand _resetTouchpadMouseInvertYCommand;
        public RelayCommand ResetTouchpadMouseInvertYCommand =>
            _resetTouchpadMouseInvertYCommand ??= new RelayCommand(() => TouchpadMouseInvertY = false);

        private RelayCommand _resetTouchpadMouseMomentumCommand;
        public RelayCommand ResetTouchpadMouseMomentumCommand =>
            _resetTouchpadMouseMomentumCommand ??= new RelayCommand(() => TouchpadMouseMomentum = false);

        private RelayCommand _resetTouchpadMouseMomentumDecayCommand;
        public RelayCommand ResetTouchpadMouseMomentumDecayCommand =>
            _resetTouchpadMouseMomentumDecayCommand ??= new RelayCommand(() => TouchpadMouseMomentumDecay = 0.90);

        private RelayCommand _resetTouchpadMomentumMaxSpeedCommand;
        public RelayCommand ResetTouchpadMomentumMaxSpeedCommand =>
            _resetTouchpadMomentumMaxSpeedCommand ??= new RelayCommand(() => TouchpadMomentumMaxSpeed = 0);
        private RelayCommand _resetTouchpadMomentumMinLiftCommand;
        public RelayCommand ResetTouchpadMomentumMinLiftCommand =>
            _resetTouchpadMomentumMinLiftCommand ??= new RelayCommand(() => TouchpadMomentumMinLift = 0.286);
        private RelayCommand _resetTouchpadMomentumFlingGainCommand;
        public RelayCommand ResetTouchpadMomentumFlingGainCommand =>
            _resetTouchpadMomentumFlingGainCommand ??= new RelayCommand(() => TouchpadMomentumFlingGain = 1.0);
        private RelayCommand _resetTouchpadMomentumStackingCommand;
        public RelayCommand ResetTouchpadMomentumStackingCommand =>
            _resetTouchpadMomentumStackingCommand ??= new RelayCommand(() => TouchpadMomentumStacking = false);

        private RelayCommand _resetTouchpadPointerResponseCommand;
        public RelayCommand ResetTouchpadPointerResponseCommand =>
            _resetTouchpadPointerResponseCommand ??= new RelayCommand(() => TouchpadPointerResponse = "Simple");

        private RelayCommand _resetTouchpadTrackpadThresholdCommand;
        public RelayCommand ResetTouchpadTrackpadThresholdCommand =>
            _resetTouchpadTrackpadThresholdCommand ??= new RelayCommand(() => TouchpadTrackpadThreshold = 130);

        private RelayCommand _resetTouchpadTrackpadPadWidthCommand;
        public RelayCommand ResetTouchpadTrackpadPadWidthCommand =>
            _resetTouchpadTrackpadPadWidthCommand ??= new RelayCommand(() => TouchpadTrackpadPadWidthMm = 69);

        private RelayCommand _resetTouchpadMouseAccelerationCommand;
        public RelayCommand ResetTouchpadMouseAccelerationCommand =>
            _resetTouchpadMouseAccelerationCommand ??= new RelayCommand(() => TouchpadMouseAcceleration = 0);

        private RelayCommand _resetTouchpadMouseJitterReductionCommand;
        public RelayCommand ResetTouchpadMouseJitterReductionCommand =>
            _resetTouchpadMouseJitterReductionCommand ??= new RelayCommand(() => TouchpadMouseJitterReduction = true);

        private RelayCommand _resetTouchpadMouseCardCommand;

        /// <summary>Reset every Mouse-output card field to defaults.</summary>
        public RelayCommand ResetTouchpadMouseCardCommand =>
            _resetTouchpadMouseCardCommand ??= new RelayCommand(() =>
            {
                TouchpadMouseSensitivityX = 1.0;
                TouchpadMouseSensitivityY = 1.0;
                TouchpadMouseInvertX = false;
                TouchpadMouseInvertY = false;
                TouchpadMouseMomentum = false;
                TouchpadMouseMomentumDecay = 0.90;
                TouchpadMomentumMaxSpeed = 0;
                TouchpadMomentumMinLift = 0.286;
                TouchpadMomentumFlingGain = 1.0;
                TouchpadMomentumStacking = false;
                TouchpadMouseJitterReduction = true;
                TouchpadMouseAcceleration = 0;
                TouchpadPointerResponse = "Simple";
                TouchpadTrackpadThreshold = 130;
                TouchpadTrackpadPadWidthMm = 69;
            });

        private RelayCommand _resetTouchpadTapMaxMotionCommand;
        public RelayCommand ResetTouchpadTapMaxMotionCommand =>
            _resetTouchpadTapMaxMotionCommand ??= new RelayCommand(() => TouchpadTapMaxMotion = 0.04);

        private RelayCommand _resetTouchpadLongPressMaxMotionCommand;
        public RelayCommand ResetTouchpadLongPressMaxMotionCommand =>
            _resetTouchpadLongPressMaxMotionCommand ??= new RelayCommand(() => TouchpadLongPressMaxMotion = 0.05);

        private RelayCommand _resetTouchpadTwoFingerSwipeAngularToleranceCommand;
        public RelayCommand ResetTouchpadTwoFingerSwipeAngularToleranceCommand =>
            _resetTouchpadTwoFingerSwipeAngularToleranceCommand ??= new RelayCommand(() => TouchpadTwoFingerSwipeAngularTolerance = 25);

        private RelayCommand _resetTouchpadPinchThresholdCommand;
        public RelayCommand ResetTouchpadPinchThresholdCommand =>
            _resetTouchpadPinchThresholdCommand ??= new RelayCommand(() => TouchpadPinchThreshold = 0.25);

        private RelayCommand _resetTouchpadRotateThresholdDegreesCommand;
        public RelayCommand ResetTouchpadRotateThresholdDegreesCommand =>
            _resetTouchpadRotateThresholdDegreesCommand ??= new RelayCommand(() => TouchpadRotateThresholdDegrees = 20);

        // ─── Absolute-pointer card reset commands (#9 B-15) ─────

        private RelayCommand _resetTouchpadPointerRegionSizeXCommand;
        public RelayCommand ResetTouchpadPointerRegionSizeXCommand =>
            _resetTouchpadPointerRegionSizeXCommand ??= new RelayCommand(() => TouchpadPointerRegionSizeX = 1.0);

        private RelayCommand _resetTouchpadPointerRegionSizeYCommand;
        public RelayCommand ResetTouchpadPointerRegionSizeYCommand =>
            _resetTouchpadPointerRegionSizeYCommand ??= new RelayCommand(() => TouchpadPointerRegionSizeY = 1.0);

        private RelayCommand _resetTouchpadPointerRegionCenterXCommand;
        public RelayCommand ResetTouchpadPointerRegionCenterXCommand =>
            _resetTouchpadPointerRegionCenterXCommand ??= new RelayCommand(() => TouchpadPointerRegionCenterX = 0.5);

        private RelayCommand _resetTouchpadPointerRegionCenterYCommand;
        public RelayCommand ResetTouchpadPointerRegionCenterYCommand =>
            _resetTouchpadPointerRegionCenterYCommand ??= new RelayCommand(() => TouchpadPointerRegionCenterY = 0.5);

        private RelayCommand _resetTouchpadPointerCardCommand;

        /// <summary>Reset every Absolute-pointer card field to defaults, i.e.
        /// back to the full-screen 1:1 map.</summary>
        public RelayCommand ResetTouchpadPointerCardCommand =>
            _resetTouchpadPointerCardCommand ??= new RelayCommand(() =>
            {
                TouchpadPointerRegionSizeX = 1.0;
                TouchpadPointerRegionSizeY = 1.0;
                TouchpadPointerRegionCenterX = 0.5;
                TouchpadPointerRegionCenterY = 0.5;
            });

        // ─── Swipe-haptics card reset commands ────────

        private RelayCommand _resetTouchpadSwipeHapticsEnabledCommand;
        public RelayCommand ResetTouchpadSwipeHapticsEnabledCommand =>
            _resetTouchpadSwipeHapticsEnabledCommand ??= new RelayCommand(() => TouchpadSwipeHapticsEnabled = false);

        private RelayCommand _resetTouchpadSwipeHapticsIntensityCommand;
        public RelayCommand ResetTouchpadSwipeHapticsIntensityCommand =>
            _resetTouchpadSwipeHapticsIntensityCommand ??= new RelayCommand(() => TouchpadSwipeHapticsIntensity = 0.5);

        private RelayCommand _resetTouchpadSwipeHapticsCardCommand;

        /// <summary>Reset every Swipe-haptics card field to defaults.</summary>
        public RelayCommand ResetTouchpadSwipeHapticsCardCommand =>
            _resetTouchpadSwipeHapticsCardCommand ??= new RelayCommand(() =>
            {
                TouchpadSwipeHapticsEnabled = false;
                TouchpadSwipeHapticsIntensity = 0.5;
            });

        // ─── Click-haptics card reset commands (#622) ────────

        private RelayCommand _resetTouchpadClickHapticsEnabledCommand;
        public RelayCommand ResetTouchpadClickHapticsEnabledCommand =>
            _resetTouchpadClickHapticsEnabledCommand ??= new RelayCommand(() => TouchpadClickHapticsEnabled = false);

        private RelayCommand _resetTouchpadClickHapticsIntensityCommand;
        public RelayCommand ResetTouchpadClickHapticsIntensityCommand =>
            _resetTouchpadClickHapticsIntensityCommand ??= new RelayCommand(() => TouchpadClickHapticsIntensity = 0.5);

        private RelayCommand _resetTouchpadClickHapticsCardCommand;

        /// <summary>Reset every Click-haptics card field to defaults.</summary>
        public RelayCommand ResetTouchpadClickHapticsCardCommand =>
            _resetTouchpadClickHapticsCardCommand ??= new RelayCommand(() =>
            {
                TouchpadClickHapticsEnabled = false;
                TouchpadClickHapticsIntensity = 0.5;
            });

        // ─── Synthetic-pressure card reset commands (#239) ────────
        // The two fields live on the per-device DeviceSlotConfig, so the
        // resets write through the DeviceConfig anchor and follow the
        // selected device (the ResetAudioMirrorCommand pattern).

        private RelayCommand _resetTouchpadSyntheticPressureEnabledCommand;
        public RelayCommand ResetTouchpadSyntheticPressureEnabledCommand =>
            _resetTouchpadSyntheticPressureEnabledCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.TouchpadSyntheticPressure = false;
            });

        private RelayCommand _resetTouchpadSyntheticTouchPercentCommand;
        public RelayCommand ResetTouchpadSyntheticTouchPercentCommand =>
            _resetTouchpadSyntheticTouchPercentCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.TouchpadSyntheticTouchPercent = 50;
            });

        private RelayCommand _resetTouchpadSyntheticPressureCardCommand;

        /// <summary>Reset every Synthetic Pressure card field to defaults.</summary>
        public RelayCommand ResetTouchpadSyntheticPressureCardCommand =>
            _resetTouchpadSyntheticPressureCardCommand ??= new RelayCommand(() =>
            {
                var cfg = DeviceConfig;
                if (cfg == null) return;
                cfg.TouchpadSyntheticPressure = false;
                cfg.TouchpadSyntheticTouchPercent = 50;
            });

        // ─── Per-pad pivot / topology helpers ─────────

        /// <summary>Update <see cref="MaxTouchpadIndex"/> from the
        /// currently selected device. Touchpad-incapable devices set it
        /// to 0 (SyncTabVisibility hides the Touchpad group for such a
        /// device).</summary>
        public void RecomputeTouchpadCountForActiveDevice(int padCount)
        {
            MaxTouchpadIndex = Math.Max(0, padCount);
            if (_selectedTouchpadIndex >= MaxTouchpadIndex)
                SelectedTouchpadIndex = 0;
        }

        // ─── Load / sync against PadSetting.TouchpadSettings ──────

        /// <summary>Reads the per-(device, pad) gesture settings from
        /// <see cref="PadSetting.TouchpadSettings"/> into VM fields,
        /// resolving the active device's entry for the selected pad via
        /// <see cref="TouchpadGestureSettings.ResolveEntryForPad"/>. Called
        /// when the device pick, the slot or the selected pad changes. Sets
        /// <see cref="_loadingTouchpadGestures"/> for the duration so
        /// setters don't ping-pong back to PadSetting.</summary>
        public void LoadTouchpadGestureSettingsForActiveDevice()
        {
            var us = GetActiveUserSettingForTouchpad(out var guid);
            var ps = us?.GetPadSetting();
            // Per (device, PAD): every card of the Touchpad group belongs to the
            // selected pad, so the whole bundle resolves by pad.
            var s = TouchpadGestureSettings.ResolveEntryForPad(
                        ps?.TouchpadSettings, guid.ToString(), _selectedTouchpadIndex)?.Settings
                    ?? TouchpadGestureSettings.Default();

            // The authored-but-default repair now lives inside
            // ResolveEntryForPad, which every read seam funnels through,
            // including the engine's. Calling it again here would only ever
            // hit the Default() throwaway on a miss.
            _loadingTouchpadGestures = true;
            try
            {
                TouchpadGesturesEnabled = s.Enabled;
                TouchpadGestureMode = s.Mode ?? "Both";
                TouchpadCooldownMs = s.CooldownMs;
                TouchpadSwipeDistanceThreshold = s.SwipeDistanceThreshold;
                TouchpadSwipeTimeWindowMs = s.SwipeTimeWindowMs;
                TouchpadEnableFourWaySwipes = s.EnableFourWaySwipes;
                TouchpadEnableEightWaySwipes = s.EnableEightWaySwipes;
                TouchpadEnableRadialZones = s.EnableRadialZones;
                TouchpadRadialZoneCount = s.RadialZoneCount;
                TouchpadRadialCenterDeadzone = s.RadialCenterDeadzone;
                TouchpadEnableTouchSpots = s.EnableTouchSpots;
                TouchpadEnableTaps = s.EnableTaps;
                TouchpadTapTimeWindowMs = s.TapTimeWindowMs;
                TouchpadMultiTapGapMs = s.MultiTapGapMs;
                TouchpadEnableLongPress = s.EnableLongPress;
                TouchpadLongPressTimeWindowMs = s.LongPressTimeWindowMs;
                TouchpadEnableTwoFingerSwipes = s.EnableTwoFingerSwipes;
                TouchpadEnablePinchSpread = s.EnablePinchSpread;
                TouchpadEnableRotate = s.EnableRotate;
                TouchpadEnableThreeFingerGestures = s.EnableThreeFingerGestures;
                TouchpadEnableFourFingerGestures = s.EnableFourFingerGestures;
                TouchpadEnableFiveFingerGestures = s.EnableFiveFingerGestures;
                TouchpadEnableShapeGestures = s.EnableShapeGestures;
                TouchpadGestureMatchThreshold = s.GestureMatchThreshold;
                TouchpadEnableJoystickOutput = s.EnableJoystickOutput;
                TouchpadJoystickMaxRadius = s.JoystickMaxRadius;
                TouchpadJoystickInnerDeadzone = s.JoystickInnerDeadzone;
                TouchpadJoystickDPadMode = s.JoystickDPadMode ?? "FourWay";
                TouchpadJoystickDPadActivationThreshold = s.JoystickDPadActivationThreshold;
                TouchpadTapMaxMotion = s.TapMaxMotion;
                TouchpadLongPressMaxMotion = s.LongPressMaxMotion;
                TouchpadTwoFingerSwipeAngularTolerance = s.TwoFingerSwipeAngularTolerance;
                TouchpadPinchThreshold = s.PinchThreshold;
                TouchpadRotateThresholdDegrees = s.RotateThresholdDegrees;
                TouchpadMouseSensitivityX = s.MouseSensitivityX;
                TouchpadMouseSensitivityY = s.MouseSensitivityY;
                TouchpadMouseInvertX = s.MouseInvertX;
                TouchpadMouseInvertY = s.MouseInvertY;
                TouchpadMouseMomentum = s.MouseMomentum;
                TouchpadMouseMomentumDecay = s.MouseMomentumDecay;
                TouchpadMomentumMaxSpeed = s.MouseMomentumMaxSpeed;
                TouchpadMomentumMinLift = s.MouseMomentumMinLift;
                TouchpadMomentumFlingGain = s.MouseMomentumFlingGain;
                TouchpadMomentumStacking = s.MouseMomentumStacking;
                TouchpadMouseJitterReduction = s.MouseJitterReduction;
                TouchpadMouseAcceleration = s.MouseAcceleration;
                TouchpadPointerResponse = string.IsNullOrEmpty(s.PointerResponse) ? "Simple" : s.PointerResponse;
                TouchpadTrackpadThreshold = s.TrackpadThresholdMmPerSec;
                TouchpadTrackpadPadWidthMm = s.TrackpadPadWidthMm;
                var rs = s;
                _touchpadPointerRegionAuthored = rs.PointerRegionAuthored;
                // The region the card shows is settled before any of it is
                // assigned. Assigning the stored region and then the seeded
                // one raised two changes on every reload of an imported
                // region, and each change marks the settings dirty.
                double sizeX = rs.PointerRegionSizeX, sizeY = rs.PointerRegionSizeY;
                double centerX = rs.PointerRegionCenterX, centerY = rs.PointerRegionCenterY;
                if (!_touchpadPointerRegionAuthored)
                    SeedPointerRegionFromMappingSources(ref sizeX, ref sizeY, ref centerX, ref centerY);
                TouchpadPointerRegionSizeX = sizeX;
                TouchpadPointerRegionSizeY = sizeY;
                TouchpadPointerRegionCenterX = centerX;
                TouchpadPointerRegionCenterY = centerY;
                TouchpadSwipeHapticsEnabled = s.EnableSwipeHaptics;
                TouchpadSwipeHapticsIntensity = s.SwipeHapticsIntensity;
                TouchpadClickHapticsEnabled = s.EnableClickHaptics;
                TouchpadClickHapticsIntensity = s.ClickHapticsIntensity;
            }
            finally { _loadingTouchpadGestures = false; }
        }

        /// <summary><para>Show an imported region's REAL numbers in the card
        /// before the user has authored one.</para>
        /// <para>A Steam mouse_region import writes its geometry onto the
        /// mapping source, because import runs before a device is assigned
        /// and the per-device settings are keyed by device guid. The engine
        /// reads it from there until the card is used. Without this seed the
        /// card would sit at the 1.00 / 0.50 full-screen default while the
        /// cursor visibly obeyed a different rectangle, and the first touch
        /// of any region slider would author THAT default and silently
        /// discard the imported region.</para>
        /// <para>Only settles the values: the load assigns them through the
        /// setters while <see cref="_loadingTouchpadGestures"/> holds, which
        /// keeps the region unauthored and pushes nothing, so the handover
        /// this is meant to defer never happens, and a value that did not
        /// move raises no change.</para></summary>
        private void SeedPointerRegionFromMappingSources(ref double sizeX, ref double sizeY,
            ref double centerX, ref double centerY)
        {
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            if (sets == null) return;

            // The pad the Touchpad selector picks, in every slot's set.
            // Settings are per (device, pad), so the region shown is the
            // picked pad's own: an imported Steam Deck config puts its region
            // on the right pad, "Touchpad 1 Pointer", which the card shows
            // when the right pad is picked, and the left pad it leaves
            // unmapped sits at the full-screen default.
            int pad = _selectedTouchpadIndex;
            bool gotX = FindPointerRegionAxis(sets, pad, wantX: true, out double sx, out double cx);
            bool gotY = FindPointerRegionAxis(sets, pad, wantX: false, out double sy, out double cy);
            if (gotX) { sizeX = sx; centerX = cx; }
            if (gotY) { sizeY = sy; centerY = cy; }

            PadForge.Engine.SdlDiagLog.WriteLine(
                $"PTRSEED slot={PadIndex} pad={pad} sets={sets.Length} gotX={gotX} gotY={gotY} "
                + $"sizeX={sizeX:0.###} sizeY={sizeY:0.###} cx={centerX:0.###} cy={centerY:0.###}");
        }

        /// <summary><para>One axis of the imported-region search, across EVERY
        /// slot's mapping set.</para>
        /// <para>Internal so a test can reproduce the layout that broke it.
        /// An imported Steam config's pointer rows target KbmMouseX/Y and
        /// therefore live in the KEYBOARD/MOUSE slot's set, which is generally
        /// NOT the slot whose pad page is open. Scoping the search to
        /// PadIndex found the region only when the user happened to be on
        /// that one slot's tab and showed the full-screen default
        /// everywhere else. The region belongs to the PAD, which is a
        /// property of the device, so every set is fair game.</para>
        /// <para>Returns false and leaves the full-screen identity in the
        /// out params when nothing matches, so a miss never shows a stale
        /// or another pad's rectangle.</para></summary>
        internal static bool FindPointerRegionAxis(
            Engine.Data.MappingSet[] sets, int pad, bool wantX,
            out double size, out double center)
        {
            size = 1.0;
            center = 0.5;
            if (sets == null) return false;

            // EXACTLY this pad. An earlier cut fell back to any pad, from
            // when the region was still per device, and the effect was that
            // every pad displayed whichever pad the config happened to
            // configure: select pad 1 or pad 2 and the card read the same
            // rectangle, so the per-pad card looked broken.
            //
            // A pad the config does not map has no region, and the honest
            // answer for it is the full-screen default, NOT a neighbor's
            // rectangle. RCT3 Weno V0.1 maps only the right pad, so the left
            // pad's card should sit at 1.00 / 0.50 and the right pad's should
            // read 1.20 / 0.70.
            string prefix = "Touchpad " + pad.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ";
            string axis = wantX ? "Pointer X" : "Pointer Y";
            string target = wantX ? "KbmMouseX" : "KbmMouseY";

            foreach (var set in sets)
            {
                var rows = set?.Rows;
                if (rows == null) continue;
                foreach (var row in rows)
                {
                    if (row?.Sources == null) continue;
                    if (!string.Equals(row.Target, target, StringComparison.Ordinal)) continue;
                    foreach (var src in row.Sources)
                    {
                        var d = src?.Descriptor;
                        if (string.IsNullOrEmpty(d)) continue;
                        // "Touchpad {p} Pointer X" plus the half-window suffixes.
                        if (!d.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        if (d.IndexOf(axis, StringComparison.Ordinal) < 0) continue;
                        size = src.ParamPointerExtent;
                        center = src.ParamPointerCenter;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Writes VM fields back to the per-(device, pad)
        /// entry. Creates the entry on first write. Public so the
        /// settings-save path can flush before XML serialization.
        ///
        /// <para>No-op while LoadTouchpadGestureSettingsForActiveDevice
        /// is running. That loader sets each VM field in sequence; each
        /// fires PropertyChanged; any external caller (e.g.
        /// MainWindow's pad.PropertyChanged hook for the Touchpad group)
        /// that calls Sync from inside the PropertyChanged dispatch
        /// would otherwise write the VM's not-yet-loaded fields back
        /// to PadSetting and clobber the on-disk state. Symptom: every
        /// Touchpad group toggle except <c>TouchpadGesturesEnabled</c>
        /// (which gets set first in the load and so is the only field
        /// holding the right value when the stampede fires) reverts
        /// across relaunches. PushIfNotLoading does the same check for
        /// the in-class setter path; this gate covers external callers
        /// too.</para></summary>
        public void SyncTouchpadGestureSettingsToActiveDevice()
        {
            if (_loadingTouchpadGestures) return;
            var us = GetActiveUserSettingForTouchpad(out _);
            var ps = us?.GetPadSetting();
            if (ps == null) return;

            string guidStr = us.InstanceGuid.ToString();

            var list = ps.TouchpadSettings != null
                ? new List<TouchpadSettingsEntry>(ps.TouchpadSettings)
                : new List<TouchpadSettingsEntry>();
            // Per (device, PAD). Every card of the group belongs to the pad the
            // selector names, so a controller's left and right pads carry
            // independent tuning, not just independent screen regions.
            int pad = _selectedTouchpadIndex;
            TouchpadSettingsEntry entry = null;
            foreach (var e in list)
            {
                if (e == null) continue;
                if (e.TouchpadIndex != pad) continue;
                if (!string.Equals(e.DeviceGuid, guidStr, StringComparison.OrdinalIgnoreCase)) continue;
                entry = e; break;
            }
            if (entry == null)
            {
                entry = new TouchpadSettingsEntry
                {
                    DeviceGuid = guidStr,
                    TouchpadIndex = pad,
                    Settings = TouchpadGestureSettings.Default(),
                };
                list.Add(entry);
            }
            var s = entry.Settings ?? TouchpadGestureSettings.Default();
            s.Enabled = TouchpadGesturesEnabled;
            s.Mode = string.IsNullOrEmpty(TouchpadGestureMode) ? "Both" : TouchpadGestureMode;
            s.CooldownMs = TouchpadCooldownMs;
            s.SwipeDistanceThreshold = (float)TouchpadSwipeDistanceThreshold;
            s.SwipeTimeWindowMs = TouchpadSwipeTimeWindowMs;
            s.EnableFourWaySwipes = TouchpadEnableFourWaySwipes;
            s.EnableEightWaySwipes = TouchpadEnableEightWaySwipes;
            s.EnableRadialZones = TouchpadEnableRadialZones;
            s.RadialZoneCount = TouchpadRadialZoneCount;
            s.RadialCenterDeadzone = (float)TouchpadRadialCenterDeadzone;
            s.EnableTouchSpots = TouchpadEnableTouchSpots;
            s.EnableTaps = TouchpadEnableTaps;
            s.TapTimeWindowMs = TouchpadTapTimeWindowMs;
            s.MultiTapGapMs = TouchpadMultiTapGapMs;
            s.EnableLongPress = TouchpadEnableLongPress;
            s.LongPressTimeWindowMs = TouchpadLongPressTimeWindowMs;
            s.EnableTwoFingerSwipes = TouchpadEnableTwoFingerSwipes;
            s.EnablePinchSpread = TouchpadEnablePinchSpread;
            s.EnableRotate = TouchpadEnableRotate;
            s.EnableThreeFingerGestures = TouchpadEnableThreeFingerGestures;
            s.EnableFourFingerGestures = TouchpadEnableFourFingerGestures;
            s.EnableFiveFingerGestures = TouchpadEnableFiveFingerGestures;
            s.EnableShapeGestures = TouchpadEnableShapeGestures;
            s.GestureMatchThreshold = (float)TouchpadGestureMatchThreshold;
            s.EnableJoystickOutput = TouchpadEnableJoystickOutput;
            s.JoystickMaxRadius = (float)TouchpadJoystickMaxRadius;
            s.JoystickInnerDeadzone = (float)TouchpadJoystickInnerDeadzone;
            s.JoystickDPadMode = string.IsNullOrEmpty(TouchpadJoystickDPadMode) ? "FourWay" : TouchpadJoystickDPadMode;
            s.JoystickDPadActivationThreshold = (float)TouchpadJoystickDPadActivationThreshold;
            s.TapMaxMotion = (float)TouchpadTapMaxMotion;
            s.LongPressMaxMotion = (float)TouchpadLongPressMaxMotion;
            s.TwoFingerSwipeAngularTolerance = (float)TouchpadTwoFingerSwipeAngularTolerance;
            s.PinchThreshold = (float)TouchpadPinchThreshold;
            s.RotateThresholdDegrees = (float)TouchpadRotateThresholdDegrees;
            s.MouseSensitivityX = (float)TouchpadMouseSensitivityX;
            s.MouseSensitivityY = (float)TouchpadMouseSensitivityY;
            s.MouseInvertX = TouchpadMouseInvertX;
            s.MouseInvertY = TouchpadMouseInvertY;
            s.MouseMomentum = TouchpadMouseMomentum;
            s.MouseMomentumDecay = (float)TouchpadMouseMomentumDecay;
            s.MouseMomentumMaxSpeed = (float)TouchpadMomentumMaxSpeed;
            s.MouseMomentumMinLift = (float)TouchpadMomentumMinLift;
            s.MouseMomentumFlingGain = (float)TouchpadMomentumFlingGain;
            s.MouseMomentumStacking = TouchpadMomentumStacking;
            s.MouseJitterReduction = TouchpadMouseJitterReduction;
            // A value that is set here counts on the scale of now. One that
            // only comes back from the file keeps the scale it was set on.
            float accel = (float)TouchpadMouseAcceleration;
            if (s.MouseAcceleration != accel)
            {
                s.MouseAcceleration = accel;
                s.AccelerationSchema = 1;
            }
            s.PointerResponse = TouchpadPointerResponse;
            s.TrackpadThresholdMmPerSec = (float)TouchpadTrackpadThreshold;
            s.TrackpadPadWidthMm = (float)TouchpadTrackpadPadWidthMm;
            // Stamp the entry as post-repair. Anything this push writes is
            // current user intent by definition, so the one-time
            // authored-but-default repair must never touch it. Only
            // entries deserialized from pre-schema XML carry 0, which is
            // what makes the repair fire exactly once, on exactly them.
            // Without this a deliberate reset to full screen (authored
            // true at the identity region) reads as the poisoned shape
            // and gets cleared on the next resolve.
            s.RegionSchema = 1;
            s.PointerRegionAuthored = _touchpadPointerRegionAuthored;
            s.PointerRegionSizeX = (float)TouchpadPointerRegionSizeX;
            s.PointerRegionSizeY = (float)TouchpadPointerRegionSizeY;
            s.PointerRegionCenterX = (float)TouchpadPointerRegionCenterX;
            s.PointerRegionCenterY = (float)TouchpadPointerRegionCenterY;
            s.EnableSwipeHaptics = TouchpadSwipeHapticsEnabled;
            s.SwipeHapticsIntensity = (float)TouchpadSwipeHapticsIntensity;
            s.EnableClickHaptics = TouchpadClickHapticsEnabled;
            s.ClickHapticsIntensity = (float)TouchpadClickHapticsIntensity;
            entry.Settings = s;

            // No mirroring, no clearing, no pruning. The previous cut kept a
            // device-wide entry AND a per-pad sibling for the region alone,
            // copying fields between them and blanking the region on one side.
            // That is where the values stopped sticking: a push could write
            // PointerRegionAuthored=true onto an entry whose region fields had
            // just been reset to their defaults, and an authored-but-default
            // entry permanently suppresses the import seed, so the card sat at
            // 1.00 / 0.50 with no way back.
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"TPPUSH pad={pad} authored={s.PointerRegionAuthored} "
                + $"sx={s.PointerRegionSizeX:0.###} sy={s.PointerRegionSizeY:0.###} "
                + $"cx={s.PointerRegionCenterX:0.###} cy={s.PointerRegionCenterY:0.###} "
                + $"entries={list.Count}");

            ps.TouchpadSettings = list.ToArray();
        }

        /// <summary>Repopulate <see cref="CustomTouchpadGestures"/> from
        /// the supplied gesture list (typically the active profile's
        /// <c>ProfileData.TouchpadGestures</c>). Pass null to clear.
        /// Called by InputService after profile load / switch.</summary>
        public void RefreshCustomTouchpadGestures(IEnumerable<TouchpadCustomGesture> gestures)
        {
            CustomTouchpadGestures.Clear();
            if (gestures != null)
            {
                foreach (var g in gestures)
                {
                    if (g == null || string.IsNullOrWhiteSpace(g.Name)) continue;
                    CustomTouchpadGestures.Add(new TouchpadCustomGestureItem(g));
                }
            }
            OnPropertyChanged(nameof(HasNoCustomTouchpadGestures));
        }

        // ─── Internals ────────────────────────────────

        private void PushIfNotLoading()
        {
            if (_loadingTouchpadGestures) return;
            SyncTouchpadGestureSettingsToActiveDevice();
        }

        /// <summary>Pick the UserSetting whose finger paths the recorder
        /// should mirror. A slot can have several mapped devices and the
        /// user-selected one isn't necessarily touchpad-capable (a slot
        /// with All Keyboards (Merged) + DualSense leaves SelectedMappedDevice
        /// on the keyboard half the time). Walk every UserSetting on the
        /// slot, intersect with UserDevices to test HasTouchpad, and
        /// pick the first qualifying one — preferring the selected
        /// device if it qualifies, then the first online touchpad-capable
        /// device, then any touchpad-capable device. Returns null only
        /// when no device on the slot has a touchpad at all.</summary>
        private UserSetting GetActiveUserSettingForTouchpad(out Guid deviceGuid)
        {
            deviceGuid = Guid.Empty;
            var settings = SettingsManager.UserSettings;
            if (settings == null) return null;

            // Snapshot slot settings under their own lock; the device
            // lookup below takes a different SyncRoot so don't nest.
            var slotSettings = new List<UserSetting>(4);
            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us != null && us.MapTo == PadIndex)
                        slotSettings.Add(us);
                }
            }
            if (slotSettings.Count == 0) return null;

            Guid selectedGuid = SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;
            var devices = SettingsManager.UserDevices;

            UserSetting selectedMatch = null;
            UserSetting firstOnlineTouchpad = null;
            UserSetting firstAnyTouchpad = null;

            foreach (var us in slotSettings)
            {
                UserDevice ud = null;
                if (devices != null)
                {
                    lock (devices.SyncRoot)
                    {
                        for (int j = 0; j < devices.Items.Count; j++)
                        {
                            var d = devices.Items[j];
                            if (d != null && d.InstanceGuid == us.InstanceGuid)
                            {
                                ud = d;
                                break;
                            }
                        }
                    }
                }
                if (ud == null || !ud.HasTouchpad) continue;

                firstAnyTouchpad ??= us;
                if (ud.IsOnline) firstOnlineTouchpad ??= us;
                if (us.InstanceGuid == selectedGuid) { selectedMatch = us; break; }
            }

            var chosen = selectedMatch ?? firstOnlineTouchpad ?? firstAnyTouchpad;
            if (chosen != null) deviceGuid = chosen.InstanceGuid;
            return chosen;
        }
    }

    /// <summary>Payload carried by
    /// <see cref="PadViewModel.RecordTouchpadGestureRequested"/> so the
    /// View can open the recorder dialog with the right (device, pad)
    /// to mirror live finger input from.</summary>
    public sealed class RecordTouchpadGestureArgs : EventArgs
    {
        public Guid DeviceGuid { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public int PadIndex { get; set; }
    }

    /// <summary>UI-facing wrapper around a <see cref="TouchpadCustomGesture"/>
    /// so list items have a display-friendly summary and the original
    /// gesture reference for delete / edit hooks.</summary>
    public sealed class TouchpadCustomGestureItem
    {
        public TouchpadCustomGesture Source { get; }
        public string Name => Source?.Name ?? string.Empty;
        public int FingerCount => Source?.FingerPaths?.Count ?? 1;
        public string Summary => Strings.Counted(nameof(Strings.Pad_Touchpad_CustomGesture_NFingers_Format), FingerCount);

        public TouchpadCustomGestureItem(TouchpadCustomGesture source) { Source = source; }
    }
}
