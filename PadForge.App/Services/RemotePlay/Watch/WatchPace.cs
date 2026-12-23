using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// When a picture goes to the display. The display takes one at each
    /// refresh, and the other PC's come a little faster or slower than that and
    /// never evenly. A picture goes at once when none has gone for the coming
    /// refresh yet. If one has, it waits for that refresh, and a newer one takes
    /// its place there. So the pile that comes behind a gap in the network
    /// delays the picture by one refresh and no more.
    ///
    /// <para>That refresh is won back by leaving a picture out, but only after
    /// 600 in a row had time to spare. The time a picture needs follows its
    /// size, and with a quicker rule the large ones made the display show one
    /// picture twice and leave another out, for ten minutes at a time (measured
    /// with 60 pictures a second on a 60 Hz display).</para>
    /// </summary>
    internal struct WatchPace
    {
        internal const int Patience = 600;
        internal const long Spare = 2 * MediaClock.Millisecond;

        /// <summary>A picture that went this shortly before a refresh may have
        /// missed it. 0.65 ms is the least a display was seen to
        /// take.</summary>
        internal const long Lead = MediaClock.Millisecond;

        private long _went, _ready; // on the media clock, 0 for none
        private int _early;

        /// <summary>The next refresh matters.</summary>
        public readonly bool WantsRefresh => _went != 0 || _ready != 0;

        /// <summary>A picture is ready. True when it goes to the display now, and
        /// false when it waits.</summary>
        public bool Ready(long now)
        {
            if (_went != 0)
            {
                _ready = now;
                return false;
            }
            (_went, _ready, _early) = (now, 0, 0);
            return true;
        }

        /// <summary>The display has begun a refresh. True when the picture that
        /// waits goes to it now.</summary>
        /// <param name="at">When that was.</param>
        public bool Refreshed(long at, long now)
        {
            if (_went != 0 && at - _went < Lead) return false;
            _went = 0;
            if (_ready == 0) return false;
            _early = at - _ready > Spare ? _early + 1 : 0;
            if (_early == Patience)
            {
                _early = 0; // the next one goes in its place, or this one at the next refresh when none comes
                return false;
            }
            (_went, _ready) = (now, 0);
            return true;
        }
    }
}
