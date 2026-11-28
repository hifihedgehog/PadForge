using System;

namespace PadForge.Services
{
    /// <summary>
    /// The driver status timer's pass, every 5 s. While the window is shown
    /// it reads every driver the Settings page's Drivers card shows
    /// (HidHide, HIDMaestro, BthPS3, Windows MIDI Services and SteamVR). While
    /// the window is hidden nothing draws the cards, so only the duties that
    /// ride the timer run, and the reads are owed: the window's show makes
    /// them, and so does each reader of their answers that can run while the
    /// window is hidden (<see cref="EnsureCurrent"/>), before it reads.
    /// UI thread only.
    /// </summary>
    internal sealed class DriverStatusLane
    {
        private readonly Func<bool> _hidden;
        private readonly Action _readCards;
        private readonly Action _hiddenDuties;
        private readonly Action _duties;
        private volatile bool _owed;

        /// <param name="hidden">Whether the window is hidden now.</param>
        /// <param name="readCards">Every driver read, with what rides it.</param>
        /// <param name="hiddenDuties">What a read carries that is owed while
        /// hidden too: the pending MIDI API switch.</param>
        /// <param name="duties">What every pass does: the owed give-backs and
        /// the status message's decay.</param>
        internal DriverStatusLane(Func<bool> hidden, Action readCards, Action hiddenDuties, Action duties)
        {
            _hidden = hidden;
            _readCards = readCards;
            _hiddenDuties = hiddenDuties;
            _duties = duties;
        }

        /// <summary>Whether the cards' answers are older than the last pass:
        /// a pass ran while the window was hidden and no read has run since.
        /// Any thread may ask.</summary>
        internal bool Owed => _owed;

        /// <summary>One pass of the timer.</summary>
        internal void Tick()
        {
            if (_hidden())
            {
                _hiddenDuties();
                _owed = true;
            }
            else
            {
                _readCards();
                _owed = false;
            }
            _duties();
        }

        /// <summary>Makes the owed reads, for the window's show and for a
        /// reader that runs while the window is hidden. Nothing when none is
        /// owed. True when it read.</summary>
        internal bool EnsureCurrent()
        {
            if (!_owed) return false;
            _readCards();
            _owed = false;
            return true;
        }
    }
}
