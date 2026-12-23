using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>
    /// What the Home page (#574) reads beside the engine's state and the
    /// controller cards: the word on the engine's button, the offer for a
    /// device that is connected and not in use, and which extras are on.
    /// </summary>
    public partial class DashboardViewModel
    {
        // ─────────────────────────────────────────────
        //  The waiting recording (#600)
        // ─────────────────────────────────────────────

        private string _waitingRecording;
        private DateTime _waitingStarted;

        /// <summary>The newest problem recording that waits for its review,
        /// or null. The window sets it from the recordings' folder.</summary>
        public string WaitingRecording => _waitingRecording;

        /// <summary>Whether Home offers a waiting recording's review.</summary>
        public bool HasWaitingRecording => _waitingRecording != null;

        /// <summary>The card's sentence: when the recording started, its
        /// clock time, or its date too when it is not today's.</summary>
        public string WaitingRecordingText => _waitingRecording == null ? string.Empty
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Instance.Home_RecordingWaiting_Format,
                _waitingStarted.Date == DateTime.Today
                    ? _waitingStarted.ToString("t", System.Globalization.CultureInfo.CurrentCulture)
                    : _waitingStarted.ToString("g", System.Globalization.CultureInfo.CurrentCulture));

        /// <summary>Sets the waiting recording, or clears it with null.</summary>
        public void SetWaitingRecording(string path, DateTime started)
        {
            _waitingRecording = path;
            _waitingStarted = started;
            OnPropertyChanged(nameof(WaitingRecording));
            OnPropertyChanged(nameof(HasWaitingRecording));
            OnPropertyChanged(nameof(WaitingRecordingText));
        }

        // ─────────────────────────────────────────────
        //  The engine's words
        // ─────────────────────────────────────────────

        /// <summary>The line under the engine's state: what the state means,
        /// in one sentence with no numbers in it, so it needs no plural
        /// forms. The numbers stand beside it with labels of their own.</summary>
        public string HeroLine => EngineStateKey switch
        {
            "Running" => Strings.Instance.Home_Hero_Forging,
            "Idle" => Strings.Instance.Home_Hero_Idle,
            "Stopping" => Strings.Instance.Common_Stopping,
            _ => Strings.Instance.Home_Hero_Stopped,
        };

        /// <summary>How many of the controllers are forging.</summary>
        public int LiveControllers
        {
            get
            {
                int live = 0;
                foreach (var slot in SlotSummaries)
                    if (slot.Heat == SlotSummary.HeatForging) live++;
                return live;
            }
        }

        /// <summary>How many controllers there are.</summary>
        public int ControllerCount => SlotSummaries.Count;

        /// <summary>The line under the engine's state at the sidebar's foot:
        /// how many of the controllers are live.</summary>
        public string LiveLine => string.Format(Strings.Instance.Shell_Foot_Live_Format, LiveControllers, ControllerCount);

        /// <summary>The polling rate in three parts, so its number can be set
        /// larger than its unit: what the language puts before the number,
        /// the number, and what comes after. With no rate the number is the
        /// dash and the other two are empty.</summary>
        public string PollingRateLead => PollingFrequency > 0 ? RateParts().Before : string.Empty;

        public string PollingRateNumber => PollingFrequency > 0 ? RateParts().Value : Strings.Instance.Dashboard_PollingDash;

        public string PollingRateTail => PollingFrequency > 0 ? RateParts().After : string.Empty;

        private (string Before, string Value, string After) RateParts()
            => Common.FormatRuns.SplitValue(Strings.Instance.Dashboard_PollingHz_Format, PollingFrequency);

        private void RaisePollingRateParts()
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(PollingRateLead)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(PollingRateNumber)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(PollingRateTail)));
        }

        private void RaiseLiveCounts()
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(LiveControllers)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ControllerCount)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(LiveLine)));
        }

        /// <summary>The list of controllers changed: each one that came is
        /// told the engine's state and watched for its heat, and the counts
        /// follow.</summary>
        private void FollowSlots(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
                foreach (SlotSummary slot in e.NewItems)
                {
                    slot.EngineStopped = EngineStateKey == "Stopped";
                    slot.PropertyChanged += OnSlotChanged;
                }
            if (e.OldItems != null)
                foreach (SlotSummary slot in e.OldItems)
                    slot.PropertyChanged -= OnSlotChanged;
            RaiseLiveCounts();
        }

        private void OnSlotChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SlotSummary.Heat)) RaiseLiveCounts();
        }

        /// <summary>The engine's state changed: every controller is told
        /// whether it is stopped, and the line under the state follows.</summary>
        private void FollowEngineState()
        {
            bool stopped = EngineStateKey == "Stopped";
            foreach (var slot in SlotSummaries) slot.EngineStopped = stopped;
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HeroLine)));
        }

        // ─────────────────────────────────────────────
        //  The offer (Settings > Assignment Prompts)
        // ─────────────────────────────────────────────

        private Guid _homeOfferGuid;
        private string _homeOfferName = string.Empty;
        private string _homeOfferText = string.Empty;

        /// <summary>The device Home is offering a virtual controller of its
        /// own, or Empty. Written by InputService for a device PadForge has
        /// just met that is connected and on no virtual controller. Cleared
        /// by Not Now, when the device goes offline, when it lands on a
        /// virtual controller by any route, and when the prompt's setting is
        /// turned off. Never saved: what is saved is the device's own
        /// HomeOfferPending.</summary>
        public Guid HomeOfferGuid => _homeOfferGuid;

        /// <summary>The offer's sentence, built by the writer so the device's
        /// name is the same localized name the Devices page shows.</summary>
        public string HomeOfferText
        {
            get => _homeOfferText;
            private set => SetProperty(ref _homeOfferText, value ?? string.Empty);
        }

        public bool HasHomeOffer => _homeOfferGuid != Guid.Empty;

        /// <summary>The offer's sentence in three parts, so the page can set
        /// the device's name apart from the words around it: what the
        /// language puts before the name, the name, and what comes after.
        /// A sentence with no place for the name is all lead.</summary>
        public string HomeOfferLead { get; private set; } = string.Empty;

        public string HomeOfferName => _homeOfferName;

        public string HomeOfferTail { get; private set; } = string.Empty;

        private void SetOfferParts()
        {
            string format = Strings.Instance.Home_Offer_Format;
            int at = format.IndexOf("{0}", StringComparison.Ordinal);
            if (!HasHomeOffer)
            {
                HomeOfferLead = string.Empty;
                HomeOfferTail = string.Empty;
            }
            else if (at < 0)
            {
                HomeOfferLead = _homeOfferText;
                HomeOfferTail = string.Empty;
            }
            else
            {
                HomeOfferLead = format.Substring(0, at);
                HomeOfferTail = format.Substring(at + 3);
            }
            OnPropertyChanged(nameof(HomeOfferLead));
            OnPropertyChanged(nameof(HomeOfferName));
            OnPropertyChanged(nameof(HomeOfferTail));
        }

        /// <summary>Raised with the device when the user clicks Not Now.
        /// InputService ends the offer for that device for good.</summary>
        public event EventHandler<Guid> HomeOfferDismissed;

        public void SetHomeOffer(Guid instanceGuid, string deviceName)
        {
            if (instanceGuid == Guid.Empty) { ClearHomeOffer(); return; }
            bool had = HasHomeOffer;
            _homeOfferGuid = instanceGuid;
            _homeOfferName = deviceName ?? string.Empty;
            HomeOfferText = string.Format(Strings.Instance.Home_Offer_Format, _homeOfferName);
            SetOfferParts();
            OnPropertyChanged(nameof(HomeOfferGuid));
            if (!had) OnPropertyChanged(nameof(HasHomeOffer));
        }

        public void ClearHomeOffer()
        {
            if (!HasHomeOffer) return;
            _homeOfferGuid = Guid.Empty;
            _homeOfferName = string.Empty;
            HomeOfferText = string.Empty;
            SetOfferParts();
            OnPropertyChanged(nameof(HomeOfferGuid));
            OnPropertyChanged(nameof(HasHomeOffer));
        }

        private RelayCommand _dismissHomeOfferCommand;

        /// <summary>Not Now. Use It has no command here: it opens Add a
        /// Controller for the device, which the window does, and the offer
        /// stays until the device is on a virtual controller, so a dialog
        /// closed with nothing made leaves it standing.</summary>
        public RelayCommand DismissHomeOfferCommand => _dismissHomeOfferCommand ??= new RelayCommand(() =>
        {
            var guid = _homeOfferGuid;
            if (guid == Guid.Empty) return;
            ClearHomeOffer();
            HomeOfferDismissed?.Invoke(this, guid);
        });

        // ─────────────────────────────────────────────
        //  Extras in use
        // ─────────────────────────────────────────────

        /// <summary>How many extras the Extras page lists. The page's own
        /// list is ExtrasPage.Keys, and a test holds the two to one number.</summary>
        internal const int ExtrasCount = 16;

        /// <summary>How many of the sixteen extras are on, each read through the
        /// switch its tile on the Extras page shows.</summary>
        public int ExtrasInUseCount =>
            (EnableWebController ? 1 : 0)
            + (EnableRemotePlay ? 1 : 0)
            + (HeadTrackingAnyEnabled ? 1 : 0)
            + (EnableGameTelemetry ? 1 : 0)
            + (EnableTwitchChat ? 1 : 0)
            + (EnableRemoteLink ? 1 : 0)
            + (EnableDsuMotionServer ? 1 : 0)
            + (EnableGameModServer ? 1 : 0)
            + (OverlaysAnyEnabled ? 1 : 0)
            + (EnableTouchpadOverlay ? 1 : 0)
            + (EnableTouchController ? 1 : 0)
            + (ScreenOverlaysAnyEnabled ? 1 : 0)
            + (CrosshairsAnyEnabled ? 1 : 0)
            + (Magnifier.Enabled ? 1 : 0)
            + (EnableAutomation ? 1 : 0)
            + (EnablePlugins ? 1 : 0);

        /// <summary>Whether Home lists any extra: its Extras in Use heading
        /// and rows show.</summary>
        public bool HasExtrasInUse => ExtrasInUseCount > 0;

        /// <summary>Whether Home says where the other extras are: some are
        /// on and some are not.</summary>
        public bool ShowsExtrasRestLine
        {
            get
            {
                int on = ExtrasInUseCount;
                return on > 0 && on < ExtrasCount;
            }
        }

        /// <summary>Whether Home introduces the Extras page in place of the
        /// list: no extra is on.</summary>
        public bool ShowsExtrasIntro => ExtrasInUseCount == 0;

        /// <summary>The line under the tiles that says how many other extras
        /// there are, in three parts so the page can make the word that
        /// names the Extras page a link: what comes before that word, the
        /// word, and what comes after. The string marks the word with
        /// square brackets. A string with no brackets is all lead.</summary>
        public string ExtrasRestLead => ExtrasRestPart(0);

        public string ExtrasRestLink => ExtrasRestPart(1);

        public string ExtrasRestTail => ExtrasRestPart(2);

        private string ExtrasRestPart(int part)
            => BracketPart(string.Format(Strings.Instance.Home_MoreExtras, ExtrasCount - ExtrasInUseCount), part);

        /// <summary>The count at the end of the Extras page's head, 2 of 16
        /// on, in three parts so the page can draw the number large: what
        /// the language puts before the number, the number, and what it
        /// puts after, with the total in its place.</summary>
        public string ExtrasOnLead => ExtrasOnParts().Lead;

        public string ExtrasOnNumber => ExtrasInUseCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

        public string ExtrasOnTail => ExtrasOnParts().Tail;

        /// <summary>The same count as one sentence, for a screen reader.</summary>
        public string ExtrasOnSpoken => string.Format(System.Globalization.CultureInfo.CurrentCulture,
            Strings.Instance.Extras_OnCount_Format, ExtrasInUseCount, ExtrasCount);

        private static (string Lead, string Tail) ExtrasOnParts()
            => SettingsViewModel.SplitAroundPlace(Strings.Instance.Extras_OnCount_Format,
                ExtrasCount.ToString(System.Globalization.CultureInfo.CurrentCulture));

        /// <summary>One of the three parts of a text around its first pair
        /// of square brackets: 0 is what stands before the pair, 1 what the
        /// pair holds, 2 what stands after. A text with no closed pair is
        /// all part 0.</summary>
        internal static string BracketPart(string text, int part)
        {
            text ??= string.Empty;
            int open = text.IndexOf('[');
            int close = open < 0 ? -1 : text.IndexOf(']', open + 1);
            if (close < 0) return part == 0 ? text : string.Empty;
            return part switch
            {
                0 => text.Substring(0, open),
                1 => text.Substring(open + 1, close - open - 1),
                _ => text.Substring(close + 1),
            };
        }

        /// <summary>The Home properties that follow <paramref name="changed"/>.
        /// Called from the one OnPropertyChanged override, in the Extras
        /// part, and raised past it so nothing here calls itself.</summary>
        private void HomeFollows(string changed)
        {
            switch (changed)
            {
                case nameof(EngineStateKey):
                    RaiseFirstRunCard();
                    break;
                case nameof(EnableWebController):
                case nameof(EnableRemotePlay):
                case nameof(HeadTrackingEnabled):
                case nameof(HeadTrackingFreeTrack):
                case nameof(HeadTrackingOpenXr):
                case nameof(EnableGameTelemetry):
                case nameof(EnableTwitchChat):
                case nameof(EnableRemoteLink):
                case nameof(EnableDsuMotionServer):
                case nameof(EnableGameModServer):
                case nameof(EnableMenuOverlay):
                case nameof(EnableShiftLayerFlyout):
                case nameof(EnableProfileOverlay):
                case nameof(EnableDeviceDisconnectedOverlay):
                case nameof(EnableDeviceConnectedOverlay):
                case nameof(EnableControllersOverlay):
                case nameof(EnableUnmappedDeviceOverlay):
                case nameof(EnableTouchpadOverlay):
                case nameof(EnableTouchController):
                case nameof(ScreenOverlays):
                case nameof(Crosshairs):
                case nameof(Magnifier):
                case nameof(EnableAutomation):
                case nameof(EnablePlugins):
                    base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasInUseCount)));
                    base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasExtrasInUse)));
                    base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowsExtrasRestLine)));
                    base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowsExtrasIntro)));
                    RaiseExtrasRestParts();
                    break;
            }
        }

        /// <summary>The offer's sentence, the waiting recording's line and
        /// the engine's lines in the new language. Called from
        /// OnCultureChanged.</summary>
        private void RefreshHomeText()
        {
            if (HasHomeOffer)
                HomeOfferText = string.Format(Strings.Instance.Home_Offer_Format, _homeOfferName);
            SetOfferParts();
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HeroLine)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(LiveLine)));
            // The waiting recording's sentence and its time, in the new
            // language's words and clock.
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(WaitingRecordingText)));
            foreach (var slot in SlotSummaries) slot.RefreshWords();
            RaiseExtrasRestParts();
            RefreshFirstRunText();
        }

        /// <summary>The two sentences that hold the count of extras: Home's
        /// line on the others, and the Extras page's count. Both follow the
        /// count and the language.</summary>
        private void RaiseExtrasRestParts()
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasRestLead)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasRestLink)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasRestTail)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasOnLead)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasOnNumber)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasOnTail)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ExtrasOnSpoken)));
        }
    }
}
