using System.Reflection;
using NAudio.Wave;
using PadForge.Common.Input;

namespace PadForge.Tests;

/// <summary>
/// The bass detector starts its capture on a pool thread, and opening a sound
/// device can take seconds. Whoever stops the detector or moves it to another
/// device meanwhile does not wait for that, and the capture is not disposed
/// under the thread that still opens it.
/// </summary>
public sealed class BassCaptureStartTests
{
    const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A capture whose start returns when the test lets it.</summary>
    sealed class SlowCapture : IWaveIn
    {
        public readonly ManualResetEventSlim Entered = new(), Go = new();
        public int Starts, Disposals, DisposedDuringItsStart;
        bool starting;

        public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
#pragma warning disable CS0067 // Nothing is captured here.
        public event EventHandler<WaveInEventArgs> DataAvailable;
        public event EventHandler<StoppedEventArgs> RecordingStopped;
#pragma warning restore CS0067

        public void StartRecording()
        {
            Volatile.Write(ref starting, true);
            Interlocked.Increment(ref Starts);
            Entered.Set();
            Go.Wait(TimeSpan.FromSeconds(30));
            Volatile.Write(ref starting, false);
        }

        public void StopRecording() { }

        public void Dispose()
        {
            if (Volatile.Read(ref starting)) Interlocked.Increment(ref DisposedDuringItsStart);
            Interlocked.Increment(ref Disposals);
        }
    }

    static void Call(AudioBassDetector detector, string name) => typeof(AudioBassDetector).GetMethod(name, Own)!.Invoke(detector, null);

    static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, 15_000), what);

    /// <summary>The user turns the bass rumble off, or the default sound
    /// device changes, while the first capture is being opened.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaptureLetGoDuringItsStart_IsDisposedByTheThreadThatStartsIt(bool deviceChanges)
    {
        var made = new List<SlowCapture>();
        var detector = new AudioBassDetector
        {
            NewCapture = () =>
            {
                var capture = new SlowCapture();
                made.Add(capture);
                return capture;
            },
        };
        Call(detector, "StartCapture");
        var first = Assert.Single(made);
        Until(() => first.Entered.IsSet, "the start runs");
        try
        {
            // Both calls return although the start does not.
            if (deviceChanges)
            {
                Call(detector, "StopCapture");
                Call(detector, "StartCapture");
            }
            else detector.Dispose();
            Assert.Equal((0, 0), (first.DisposedDuringItsStart, first.Disposals));
        }
        finally { first.Go.Set(); }
        Until(() => Volatile.Read(ref first.Disposals) == 1, "the capture is disposed once its start is over");
        Assert.Equal((1, 0), (first.Starts, first.DisposedDuringItsStart));

        if (!deviceChanges) return;
        // The next capture runs, and one that has started goes at once.
        var second = made[1];
        Until(() => second.Entered.IsSet, "the next capture starts");
        second.Go.Set();
        detector.Dispose();
        Until(() => Volatile.Read(ref second.Disposals) == 1, "the next capture is disposed");
        Assert.Equal((1, 0), (second.Starts, second.DisposedDuringItsStart));
    }

    /// <summary>A capture dropped before the pool had a thread for it is
    /// disposed and never started. One dropped after its start is disposed by
    /// who drops it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaptureIsDisposedOnce(bool startedFirst)
    {
        var recorder = new SlowCapture();
        recorder.Go.Set();
        var capture = new AudioBassDetector.StartedCapture(recorder);
        if (startedFirst) capture.Start();
        capture.Drop();
        Assert.Equal((startedFirst ? 1 : 0, 1), (recorder.Starts, recorder.Disposals));
    }
}
