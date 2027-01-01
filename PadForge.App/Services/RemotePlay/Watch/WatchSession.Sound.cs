using PadForge.Resources.Strings;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>What the user picks for the sound's channels and for HDR, and why
    /// no HDR comes.</summary>
    public sealed partial class WatchSession
    {
        private string _hdrNote;

        /// <summary>The output that plays here with its settings, or null in a
        /// test without a window.</summary>
        public WatchOutput Output { get; init; }

        /// <summary>The channels of the sound: 2, 6 or 8, or 0 for as many as the
        /// output has.</summary>
        public int Channels
        {
            get => _view.Channels;
            set => Pick(nameof(Channels), value != _view.Channels, view => view.Channels = value);
        }

        /// <summary>The picture comes in HDR while both displays are in
        /// it.</summary>
        public bool Hdr
        {
            get => _view.Hdr;
            set
            {
                if (value == _view.Hdr) return;
                Pick(nameof(Hdr), true, view => view.Hdr = value);
                // The other PC needs a moment to change over, so the next look
                // comes a whole second later.
                HdrNote = null;
                if (_settingsShow) _counts.Change(Second, Second);
            }
        }

        /// <summary>Tells whether the display that the window is on can show HDR
        /// now, and whether the picture there came in it. Null while none is there,
        /// and on a PC whose graphics card does not decode it. The window has the
        /// player, so it says this.</summary>
        internal Func<(bool Here, bool Shows)?> HdrNow { get; set; }

        /// <summary>Why no HDR comes although the user wants it. Null when it
        /// comes, and while there is nothing to say of a picture.</summary>
        public string HdrNote
        {
            get => _hdrNote;
            private set => SetProperty(ref _hdrNote, value);
        }

        private void LookAtHdr() => HdrNote = !Hdr || HdrNow?.Invoke() is not { Shows: false } now ? null
            : now.Here ? F(Strings.Instance.Watch_Hdr_NotThere_Format, Name) : Strings.Instance.Watch_Hdr_NotHere;
    }
}
