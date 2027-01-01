using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>How much of a stream came since the last look at its
    /// counts.</summary>
    internal struct WatchFlow
    {
        private TimeSpan? _at;
        private long _pictures, _bytes;

        /// <summary>Pictures and millions of bits a second. Null at the first look,
        /// while no picture comes, and when another stream counts from 0
        /// again.</summary>
        public (double Pictures, double Mbit)? Look(TimeSpan now, in LinkWatchNumbers numbers)
        {
            var (before, pictures, bytes) = (_at, numbers.Pictures - _pictures, numbers.Bytes - _bytes);
            (_at, _pictures, _bytes) = (now, numbers.Pictures, numbers.Bytes);
            if (before is not { } then || now <= then || pictures <= 0 || bytes <= 0) return null;
            double seconds = (now - then).TotalSeconds;
            return (pictures / seconds, bytes * 8 / seconds / 1e6);
        }
    }
}
