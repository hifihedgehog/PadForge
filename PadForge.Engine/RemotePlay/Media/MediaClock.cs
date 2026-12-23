using System.Diagnostics;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// One clock for the picture, the sound and the reports: the performance
/// counter in units of 100 ns. Windows stamps captured frames and recorded
/// sound in the same units of the same counter.
/// </summary>
public static class MediaClock
{
    public const long Second = 10_000_000, Millisecond = 10_000;

    private static readonly long s_toNtp = (DateTime.UtcNow - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks - Now;

    public static long Now => Stopwatch.GetElapsedTime(0).Ticks;

    /// <summary>The time as NTP writes it: seconds since 1900 in the upper 32 bits, the fraction in the lower (RFC 3550 4).</summary>
    public static ulong Ntp(long time)
    {
        ulong t = (ulong)(time + s_toNtp);
        return (t / Second) << 32 | ((t % Second) << 32) / Second;
    }

    /// <summary>The middle 32 bits of the NTP time, which receiver reports hand back (RFC 3550 6.4.1).</summary>
    public static uint NtpMiddle(long time) => (uint)(Ntp(time) >> 16);
}
