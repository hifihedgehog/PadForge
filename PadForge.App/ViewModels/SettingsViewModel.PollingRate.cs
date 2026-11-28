using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>The Polling Rate row of the Engine card: the level picked
    /// for this PC, and whether the settings file still owes one.</summary>
    public partial class SettingsViewModel
    {
        private PollingRatePick _pollingRatePick;

        /// <summary>The level picked for this PC and how (the settings
        /// file's PollingRatePick fields), or null where no pick was made.
        /// The reset of the rate returns to it.</summary>
        internal PollingRatePick PollingRatePick
        {
            get => _pollingRatePick;
            set
            {
                if (SetProperty(ref _pollingRatePick, value)) RewordPollingRateRow();
            }
        }

        private bool _pollingRateChosen;

        /// <summary>Whether the user chose the rate, in the list or the custom
        /// box, since a pick or a reset set it. Saved: a copy of the settings
        /// file moved to another PC owes that PC its own pick only while it
        /// is false.</summary>
        internal bool PollingRateChosen
        {
            get => _pollingRateChosen;
            set => SetProperty(ref _pollingRateChosen, value);
        }

        private bool _pollingRatePickOwed;

        /// <summary>Whether the settings file holds no saved rate, so the
        /// engine measures this PC at its start and saves the rate it picks.
        /// The file goes on holding no rate until then.</summary>
        internal bool PollingRatePickOwed
        {
            get => _pollingRatePickOwed;
            set => SetProperty(ref _pollingRatePickOwed, value);
        }

        private bool _pollingRatePicking;

        /// <summary>Whether this PC is to be measured and a level picked:
        /// set by the first launch's pick and by Pick Again, cleared when
        /// the measurement ends (InputService.RunRatePick). Asked while the
        /// engine is stopped, it runs at the next start.</summary>
        public bool PollingRatePicking
        {
            get => _pollingRatePicking;
            set
            {
                if (SetProperty(ref _pollingRatePicking, value)) RaisePollingPickNote();
            }
        }

        private bool _pollingRatePickEngineRuns;

        /// <summary>Whether an engine runs to measure (InputService sets it at
        /// its start and stop). Pick Again asked while none runs waits for the
        /// next start, and the note says so.</summary>
        internal bool PollingRatePickEngineRuns
        {
            get => _pollingRatePickEngineRuns;
            set
            {
                if (SetProperty(ref _pollingRatePickEngineRuns, value)) RaisePollingPickNote();
            }
        }

        /// <summary>The rate shows as its level again whatever it was: the
        /// reset and a pick set a level even when the rate stays the same.</summary>
        internal void LeavePollingRateCustom()
        {
            _pollingRateCustomChosen = false;
            RaisePollingRateRow();
        }

        /// <summary>Takes a pick made for this PC: saved, and its rate set
        /// unless <paramref name="keepRate"/>, which a pick asks when a rate
        /// was chosen while it measured.</summary>
        internal void TakePollingRatePick(PollingRatePick pick, bool keepRate)
        {
            if (!keepRate)
            {
                PollingRateHz = pick.Hz;
                PollingRateChosen = false;
                LeavePollingRateCustom();
            }
            PollingRatePickOwed = false;
            PollingRatePick = pick;
        }

        // ── The row and its note ──

        private PollingRateChoice[] _pollingRateChoices;

        /// <summary>The Polling Rate list: every level, slowest first, the
        /// level picked for this PC tagged, then Custom Rate after a line.</summary>
        public IReadOnlyList<PollingRateChoice> PollingRateChoices
            => _pollingRateChoices ??= PollingRateLevels.Choices(PollingRatePick?.Hz ?? 0, withGlobal: false);

        /// <summary>Whether Custom Rate was chosen from the list, so the rate
        /// shows as custom even while it is a level's.</summary>
        private bool _pollingRateCustomChosen;

        /// <summary>Whether the custom box is being typed in, which keeps
        /// Custom Rate chosen whatever rate it lands on.</summary>
        private bool _pollingRateTyping;

        /// <summary>The rates chosen in the list or the custom box, counted:
        /// a pick that sees one chosen while it measured keeps the rate.</summary>
        internal int PollingRateChoicesMade { get; private set; }

        /// <summary>The user chose the rate, in the list or the custom box: a
        /// pick owed is owed no more, even where the rate stays the same, as
        /// Custom Rate on the rate already set leaves it.</summary>
        private void PollingRateChosenHere()
        {
            PollingRateChoicesMade++;
            PollingRateChosen = true;
            PollingRatePickOwed = false;
        }

        /// <summary>Whether the rate shows as Custom Rate: chosen so, or a
        /// rate no level holds.</summary>
        public bool PollingRateIsCustom => _pollingRateCustomChosen || !PollingRateLevels.IsLevel(PollingRateHz);

        /// <summary>The entry of the list the rate shows as. A level sets
        /// the rate. Custom Rate keeps it and opens the box beside the
        /// list, which starts at it.</summary>
        public PollingRateChoice SelectedPollingRateChoice
        {
            get
            {
                var choices = PollingRateChoices;
                foreach (var choice in choices)
                    if (PollingRateIsCustom ? choice.IsCustom : !choice.IsCustom && !choice.IsSeparator && choice.Hz == PollingRateHz)
                        return choice;
                return null;
            }
            set
            {
                if (value == null || value.IsSeparator || value.IsGlobal) return;
                if (value.IsCustom)
                {
                    _pollingRateCustomChosen = true;
                    PollingRateChosenHere();
                    RaisePollingRateRow();
                    return;
                }
                _pollingRateCustomChosen = false;
                PollingRateHz = value.Hz;
                PollingRateChosenHere();
                RaisePollingRateRow();
            }
        }

        /// <summary>The custom box: any whole rate the loop runs at.</summary>
        public int PollingRateCustomHz
        {
            get => PollingRateHz;
            set
            {
                _pollingRateCustomChosen = true;
                _pollingRateTyping = true;
                try { PollingRateHz = value; }
                finally { _pollingRateTyping = false; }
                PollingRateChosenHere();
                RaisePollingRateRow();
            }
        }

        /// <summary>The rate changed: a rate set anywhere but the custom box
        /// shows as its level when one holds it.</summary>
        private void PollingRateChanged()
        {
            if (!_pollingRateTyping) _pollingRateCustomChosen = false;
            RaisePollingRateRow();
        }

        private void RaisePollingRateRow()
        {
            OnPropertyChanged(nameof(PollingRateIsCustom));
            OnPropertyChanged(nameof(SelectedPollingRateChoice));
            OnPropertyChanged(nameof(PollingRateCustomHz));
            RaisePollingPickNote();
        }

        /// <summary>The list and the note are worded again: the pick, or
        /// the interface language, changed. The list keeps its entries and
        /// each takes its new words, so the box's selection, an entry of
        /// the list, still stands: a list made anew left the box holding an
        /// entry it no longer had, and it showed nothing.</summary>
        private void RewordPollingRateRow()
        {
            if (_pollingRateChoices != null)
                PollingRateLevels.Reword(_pollingRateChoices, PollingRatePick?.Hz ?? 0, withGlobal: false);
            RaisePollingRateRow();
        }

        private bool _pollingPickHowShown;

        /// <summary>Whether How It Was Picked is open under the note.</summary>
        public bool PollingPickHowShown
        {
            get => _pollingPickHowShown;
            set
            {
                if (SetProperty(ref _pollingPickHowShown, value)) RaisePollingPickNote();
            }
        }

        private RelayCommand _togglePollingPickHowCommand;

        /// <summary>How It Was Picked, and Hide How It Was Picked.</summary>
        public RelayCommand TogglePollingPickHowCommand
            => _togglePollingPickHowCommand ??= new RelayCommand(() => PollingPickHowShown = !PollingPickHowShown);

        private RelayCommand _pickPollingRateAgainCommand;

        /// <summary>Pick Again: this PC is measured as at the first launch
        /// and the level it picks is saved and set.</summary>
        public RelayCommand PickPollingRateAgainCommand
            => _pickPollingRateAgainCommand ??= new RelayCommand(() => PollingRatePicking = true);

        /// <summary>The note's sentence in three runs, the middle one bold:
        /// while it measures, what it is doing, with no pick that none was
        /// made, with the picked level set the words for it bold, and with
        /// another rate set the picked level bold.</summary>
        public string PollingPickLead => PollingPickNote().Lead;
        public string PollingPickBold => PollingPickNote().Bold;
        public string PollingPickTrail => PollingPickNote().Trail;

        private (string Lead, string Bold, string Trail) PollingPickNote()
        {
            var s = Strings.Instance;
            var pick = PollingRatePick;
            if (PollingRatePicking)
                return (PollingRatePickEngineRuns ? s.Settings_PollingPicking : s.Settings_PollingPickAtStart, string.Empty, string.Empty);
            if (pick == null) return (s.Settings_PollingNoPick + " " + s.Settings_PollingPickTail, string.Empty, string.Empty);
            if (!PollingRateIsCustom && PollingRateHz == pick.Hz)
                return (string.Empty, pick.Automatic ? s.Settings_PollingPickedAuto : s.Settings_PollingPickedAgain, " " + s.Settings_PollingPickTail);
            string format = pick.Automatic ? s.Settings_PollingPickedAutoOther_Format : s.Settings_PollingPickedAgainOther_Format;
            int at = format.IndexOf("{0}", StringComparison.Ordinal);
            if (at < 0) return (format + " " + s.Settings_PollingPickTail, string.Empty, string.Empty);
            return (format.Substring(0, at), PollingRateLevels.LevelLabel(pick.Hz, CultureInfo.CurrentCulture),
                format.Substring(at + 3) + " " + s.Settings_PollingPickTail);
        }

        /// <summary>Whether the progress bar shows: while an engine measures.</summary>
        public bool PollingPickMeasuring => PollingRatePicking && PollingRatePickEngineRuns;

        /// <summary>Whether the note's two links show: not while it
        /// measures or waits to. How It Was Picked needs a pick.</summary>
        public bool PollingPickLinksShown => !PollingRatePicking;
        public bool PollingPickHowLinkShown => !PollingRatePicking && PollingRatePick != null;

        /// <summary>How It Was Picked or Hide How It Was Picked.</summary>
        public string PollingPickHowLink => PollingPickHowShown
            ? Strings.Instance.Settings_PollingPickHowHide : Strings.Instance.Settings_PollingPickHowShow;

        /// <summary>Pick Again, or Pick for This PC where none was made.</summary>
        public string PollingPickAgainLink => PollingRatePick != null
            ? Strings.Instance.Settings_PollingPickAgain : Strings.Instance.Settings_PollingPickNow;

        /// <summary>Whether the how is open: asked, with a pick, and not
        /// while it measures.</summary>
        public bool PollingPickHowOpen => PollingPickHowShown && PollingPickHowLinkShown;

        /// <summary>How the pick was made, in words.</summary>
        public string PollingPickHowText => PollingRatePick == null ? string.Empty
            : PollingRateLevels.HowText(PollingRatePick, CultureInfo.CurrentCulture);

        /// <summary>The how's table: each level up to Faster, its rate and
        /// the share of all logical processors together that the measured
        /// passes take at it on this PC.</summary>
        public IReadOnlyList<PollingPickRow> PollingPickRows => PollingRatePick == null
            ? Array.Empty<PollingPickRow>()
            : PollingRateLevels.HowRows(PollingRatePick, CultureInfo.CurrentCulture);

        private void RaisePollingPickNote()
        {
            OnPropertyChanged(nameof(PollingPickLead));
            OnPropertyChanged(nameof(PollingPickBold));
            OnPropertyChanged(nameof(PollingPickTrail));
            OnPropertyChanged(nameof(PollingPickMeasuring));
            OnPropertyChanged(nameof(PollingPickLinksShown));
            OnPropertyChanged(nameof(PollingPickHowLinkShown));
            OnPropertyChanged(nameof(PollingPickHowLink));
            OnPropertyChanged(nameof(PollingPickAgainLink));
            OnPropertyChanged(nameof(PollingPickHowOpen));
            OnPropertyChanged(nameof(PollingPickHowText));
            OnPropertyChanged(nameof(PollingPickRows));
        }
    }
}
