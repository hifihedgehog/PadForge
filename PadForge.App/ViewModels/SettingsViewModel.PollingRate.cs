using PadForge.Common.Input;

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
            set => SetProperty(ref _pollingRatePick, value);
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
            set => SetProperty(ref _pollingRatePicking, value);
        }

        /// <summary>Takes a pick made for this PC: saved, and its rate set
        /// unless <paramref name="keepRate"/>, which the first launch's pick
        /// asks when a rate was chosen while it measured.</summary>
        internal void TakePollingRatePick(PollingRatePick pick, bool keepRate)
        {
            if (!keepRate) PollingRateHz = pick.Hz;
            PollingRatePickOwed = false;
            PollingRatePick = pick;
        }
    }
}
