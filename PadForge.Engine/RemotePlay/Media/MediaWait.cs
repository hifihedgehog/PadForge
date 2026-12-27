using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// One thread's wait for a moment on the media clock, which any other thread
/// can cut short. It runs on Windows' high-resolution timer. The ordinary
/// clock ticks every 15.6 ms, about as long as a picture lasts.
/// </summary>
public sealed class MediaWait : IDisposable
{
    private readonly AutoResetEvent _woken = new(false);
    private readonly WaitableTimer _timer = new();
    private readonly WaitHandle[] _any;

    /// <param name="also">Ends a wait too, for as long as it is set.</param>
    public MediaWait(WaitHandle also = null) => _any = also == null ? [_woken, _timer] : [_woken, _timer, also];

    /// <summary>Ends the wait that runs, or the next one.</summary>
    public void Wake()
    {
        try { _woken.Set(); }
        catch (ObjectDisposedException) { }                            // the thread that waited has ended
    }

    /// <summary>Returns at that moment, or sooner when somebody wakes it.</summary>
    public void Until(long time)
    {
        long left = time - MediaClock.Now;
        if (left <= 0) return;
        SetWaitableTimer(_timer.SafeWaitHandle, -left, 0, 0, 0, false);
        WaitHandle.WaitAny(_any, (int)(left / MediaClock.Millisecond) + 20);          // a timer that could not be set ends late, and still ends
    }

    /// <summary>Returns when somebody wakes it.</summary>
    public void Rest() => _woken.WaitOne();

    /// <summary>Returns when somebody wakes it, or after about that long.
    /// It runs on the ordinary clock.</summary>
    public void Rest(int milliseconds) => _woken.WaitOne(milliseconds);

    public void Dispose()
    {
        _woken.Dispose();
        _timer.Dispose();
    }

    private sealed class WaitableTimer : WaitHandle
    {
        private const uint HighResolution = 2, TimerAllAccess = 0x1F0003;

        public WaitableTimer()
        {
            var timer = CreateWaitableTimerExW(0, 0, HighResolution, TimerAllAccess);
            SafeWaitHandle = timer.IsInvalid ? CreateWaitableTimerExW(0, 0, 0, TimerAllAccess) : timer;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, nint completion, nint argument, bool resume);
}
