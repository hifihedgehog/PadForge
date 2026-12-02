using System;
using PadForge.Services;

namespace PadForge.ViewModels
{
    /// <summary>
    /// The Touch Controller's settings (#599). The switch and the pad that
    /// shows are the profile's, mirrored into each profile by
    /// SnapshotCurrentProfile, SaveActiveProfileState and
    /// UpdateActiveProfileSnapshot as the Touchpad Overlay's switch is, so a
    /// pad per game comes from the profile a game's program switches to.
    /// The rest are app-wide (<see cref="TouchControllerData"/>). Each
    /// property's change marks PadForge.xml dirty through MainWindow's
    /// Dashboard allowlist, and the Touch Controller's service brings the
    /// windows into line.
    /// </summary>
    public partial class DashboardViewModel
    {
        // ── The profile's ──

        private bool _enableTouchController;

        /// <summary>Whether the Touch Controller shows its pad. Off by
        /// default.</summary>
        public bool EnableTouchController
        {
            get => _enableTouchController;
            set => SetProperty(ref _enableTouchController, value);
        }

        private string _touchControllerPadId = string.Empty;

        /// <summary>The id of the pad that shows (TouchControllerPads), empty for none
        /// chosen.</summary>
        public string TouchControllerPadId
        {
            get => _touchControllerPadId;
            set => SetProperty(ref _touchControllerPadId, value ?? string.Empty);
        }

        // ── App-wide ──

        private double _touchControllerOpacity = TouchControllerData.DefaultOpacity;

        /// <summary>The controls' opacity at rest, 0.1 to 1.</summary>
        public double TouchControllerOpacity
        {
            get => _touchControllerOpacity;
            set
            {
                var clamped = TouchControllerData.Within(value, TouchControllerData.MinOpacity, TouchControllerData.MaxOpacity, _touchControllerOpacity);
                if (SetProperty(ref _touchControllerOpacity, clamped))
                    OnPropertyChanged(nameof(TouchControllerOpacityPercent));
            }
        }

        /// <summary>The opacity as a whole percent, 10 to 100, for a number
        /// box or a slider.</summary>
        public int TouchControllerOpacityPercent
        {
            get => (int)Math.Round(_touchControllerOpacity * 100);
            set => TouchControllerOpacity = value / 100.0;
        }

        private int _touchControllerFadeIdleSeconds;

        /// <summary>Fade When Idle: seconds after the last touch, 0 for off.
        /// The first touch brings the pad back.</summary>
        public int TouchControllerFadeIdleSeconds
        {
            get => _touchControllerFadeIdleSeconds;
            set => SetProperty(ref _touchControllerFadeIdleSeconds, Math.Clamp(value, 0, TouchControllerData.MaxFadeIdleSeconds));
        }

        private bool _touchControllerFadeWhileOtherPlays;

        /// <summary>Fade While Another Device Plays: the pad fades while a
        /// device on the same virtual controller sends input. Off by
        /// default.</summary>
        public bool TouchControllerFadeWhileOtherPlays
        {
            get => _touchControllerFadeWhileOtherPlays;
            set => SetProperty(ref _touchControllerFadeWhileOtherPlays, value);
        }

        private double _touchControllerSize = TouchControllerData.DefaultSize;

        /// <summary>How many times its own size the pad is drawn, 0.5 to 2.</summary>
        public double TouchControllerSize
        {
            get => _touchControllerSize;
            set
            {
                var clamped = TouchControllerData.Within(value, TouchControllerData.MinSize, TouchControllerData.MaxSize, _touchControllerSize);
                if (SetProperty(ref _touchControllerSize, clamped))
                    OnPropertyChanged(nameof(TouchControllerSizePercent));
            }
        }

        /// <summary>The size as a whole percent, 50 to 200.</summary>
        public int TouchControllerSizePercent
        {
            get => (int)Math.Round(_touchControllerSize * 100);
            set => TouchControllerSize = value / 100.0;
        }

        private TouchControllerLabels _touchControllerLabels = PadForge.Services.TouchControllerLabels.AsWritten;

        /// <summary>What the controls' labels show.</summary>
        public TouchControllerLabels TouchControllerLabels
        {
            get => _touchControllerLabels;
            set
            {
                if (!Enum.IsDefined(value)) value = PadForge.Services.TouchControllerLabels.AsWritten;
                if (SetProperty(ref _touchControllerLabels, value))
                    OnPropertyChanged(nameof(TouchControllerLabelsIndex));
            }
        }

        /// <summary>The Labels list's position, in
        /// <see cref="Services.TouchControllerLabels"/>'s order. A list made
        /// again in a new language clears the box's selection and pushes -1,
        /// which is no choice and changes nothing (MagnifierItem.ModeIndex).</summary>
        public int TouchControllerLabelsIndex
        {
            get => (int)_touchControllerLabels;
            set
            {
                if (value >= 0) TouchControllerLabels = (PadForge.Services.TouchControllerLabels)value;
            }
        }

        private TouchControllerNewStick _touchControllerNewSticks = TouchControllerNewStick.Floating;

        /// <summary>New Sticks: how a stick added in Arrange, or in a pad made
        /// from a starter, plays.</summary>
        public TouchControllerNewStick TouchControllerNewSticks
        {
            get => _touchControllerNewSticks;
            set
            {
                if (!Enum.IsDefined(value)) value = TouchControllerNewStick.Floating;
                if (SetProperty(ref _touchControllerNewSticks, value))
                    OnPropertyChanged(nameof(TouchControllerNewSticksIndex));
            }
        }

        /// <summary>The New Sticks list's position: 0 floating, 1 fixed. A
        /// -1 is the box's selection cleared by a new list, and changes
        /// nothing.</summary>
        public int TouchControllerNewSticksIndex
        {
            get => (int)_touchControllerNewSticks;
            set
            {
                if (value >= 0) TouchControllerNewSticks = (TouchControllerNewStick)value;
            }
        }

        private int _touchControllerNewDpadWays = 8;

        /// <summary>New D-Pads: 8 or 4 ways, for a D-pad added in Arrange or
        /// in a pad made from a starter.</summary>
        public int TouchControllerNewDpadWays
        {
            get => _touchControllerNewDpadWays;
            set
            {
                if (value is not (4 or 8)) value = 8;
                if (SetProperty(ref _touchControllerNewDpadWays, value))
                    OnPropertyChanged(nameof(TouchControllerNewDpadsIndex));
            }
        }

        /// <summary>The New D-Pads list's position: 0 eight-way, 1 four-way.
        /// A -1 is the box's selection cleared by a new list, and changes
        /// nothing.</summary>
        public int TouchControllerNewDpadsIndex
        {
            get => _touchControllerNewDpadWays == 4 ? 1 : 0;
            set
            {
                if (value >= 0) TouchControllerNewDpadWays = value == 1 ? 4 : 8;
            }
        }

        private bool _touchControllerSlideBetweenButtons = true;

        /// <summary>A thumb that slides from one button onto another lets the
        /// first go and presses the second.</summary>
        public bool TouchControllerSlideBetweenButtons
        {
            get => _touchControllerSlideBetweenButtons;
            set => SetProperty(ref _touchControllerSlideBetweenButtons, value);
        }

        private bool _touchControllerPressSound;

        /// <summary>A short click on each press. Off by default.</summary>
        public bool TouchControllerPressSound
        {
            get => _touchControllerPressSound;
            set => SetProperty(ref _touchControllerPressSound, value);
        }

        private bool _touchControllerPressRumble;

        /// <summary>A short pulse on the rumble devices assigned to the same
        /// virtual controller on each press. Off by default.</summary>
        public bool TouchControllerPressRumble
        {
            get => _touchControllerPressRumble;
            set => SetProperty(ref _touchControllerPressRumble, value);
        }

        private string _touchControllerDisplay = string.Empty;

        /// <summary>The display the pad shows on, by its Windows name. Empty
        /// is the primary display.</summary>
        public string TouchControllerDisplay
        {
            get => _touchControllerDisplay;
            set => SetProperty(ref _touchControllerDisplay, value ?? string.Empty);
        }

        private bool _touchControllerHideFromRecordings;

        /// <summary>The pad stays on the screen and is left out of
        /// screenshots, recordings and streams.</summary>
        public bool TouchControllerHideFromRecordings
        {
            get => _touchControllerHideFromRecordings;
            set => SetProperty(ref _touchControllerHideFromRecordings, value);
        }

        /// <summary>The names of the app-wide settings above, each of which
        /// the settings file keeps and the Touch Controller's windows follow.</summary>
        internal static readonly string[] TouchControllerAppSettings =
        {
            nameof(TouchControllerOpacity), nameof(TouchControllerFadeIdleSeconds), nameof(TouchControllerFadeWhileOtherPlays),
            nameof(TouchControllerSize), nameof(TouchControllerLabels), nameof(TouchControllerNewSticks),
            nameof(TouchControllerNewDpadWays), nameof(TouchControllerSlideBetweenButtons), nameof(TouchControllerPressSound),
            nameof(TouchControllerPressRumble), nameof(TouchControllerDisplay), nameof(TouchControllerHideFromRecordings),
        };

        /// <summary>The app-wide settings as the settings file keeps them.</summary>
        internal TouchControllerData SnapshotTouchController() => new()
        {
            Opacity = _touchControllerOpacity,
            FadeIdleSeconds = _touchControllerFadeIdleSeconds,
            FadeWhileOtherPlays = _touchControllerFadeWhileOtherPlays,
            Size = _touchControllerSize,
            Labels = _touchControllerLabels,
            NewSticks = _touchControllerNewSticks,
            NewDpadWays = _touchControllerNewDpadWays,
            SlideBetweenButtons = _touchControllerSlideBetweenButtons,
            PressSound = _touchControllerPressSound,
            PressRumble = _touchControllerPressRumble,
            Display = _touchControllerDisplay,
            HideFromRecordings = _touchControllerHideFromRecordings,
        };

        /// <summary>Takes the settings file's values. Null, from a file from
        /// before the Touch Controller, is the defaults.</summary>
        internal void LoadTouchController(TouchControllerData data)
        {
            var d = (data?.Clone() ?? new TouchControllerData()).Normalize();
            TouchControllerOpacity = d.Opacity;
            TouchControllerFadeIdleSeconds = d.FadeIdleSeconds;
            TouchControllerFadeWhileOtherPlays = d.FadeWhileOtherPlays;
            TouchControllerSize = d.Size;
            TouchControllerLabels = d.Labels;
            TouchControllerNewSticks = d.NewSticks;
            TouchControllerNewDpadWays = d.NewDpadWays;
            TouchControllerSlideBetweenButtons = d.SlideBetweenButtons;
            TouchControllerPressSound = d.PressSound;
            TouchControllerPressRumble = d.PressRumble;
            TouchControllerDisplay = d.Display;
            TouchControllerHideFromRecordings = d.HideFromRecordings;
        }
    }
}
