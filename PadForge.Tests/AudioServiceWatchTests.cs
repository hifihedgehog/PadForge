using System;
using System.Reflection;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The microphone list was walked once a minute with Windows' endpoint
    /// notices registered, only so that a registration an audio service
    /// restart left silent would not freeze the rows. A restart of
    /// AudioEndpointBuilder or Audiosrv is now heard (NotifyServiceStatusChangeW),
    /// the list registers again and walks at the next device pass, and the
    /// timed walk is a 10 minute backstop.
    /// </summary>
    public class AudioServiceWatchTests
    {
        [Fact]
        public void ARunningStateAfterAStoppedOne_IsARestart()
        {
            var marks = new AudioServiceWatch.Marks(2);
            Assert.False(marks.Note(0, running: true));
            Assert.True(marks.TakeRearm(0));
            Assert.False(marks.TakeRearm(0));
            Assert.False(marks.Note(0, running: false));
            Assert.True(marks.Note(0, running: true));
            // A service first seen stopped that starts is a restart too.
            Assert.False(marks.Note(1, running: false));
            Assert.True(marks.Note(1, running: true));
            Assert.False(marks.Note(1, running: true));
        }

        [Fact]
        public void TheTestHostStartsNoWatch()
            => Assert.Null(AudioServiceWatch.TryStart(() => { }));

        /// <summary>A watched list with nothing reported and no device change
        /// is walked after 10 minutes, not after one.</summary>
        [Fact]
        public void AWatchedQuietList_IsWalkedOnlyAtTheBackstop()
        {
            Assert.Equal(600_000, InputManager.MicBackstopMs);
            var gate = new DeviceScanGate(InputManager.MicBackstopMs);
            long now = 1_000_000;
            Assert.True(gate.Due(now, 0));
            Assert.False(gate.Due(now + 120_000, 0));
            Assert.False(gate.Due(now + 599_999, 0));
            Assert.True(gate.Due(now + 600_000, 0));
        }

        /// <summary>A restart drops the registration and brings the next walk
        /// forward, so the next device pass registers again and walks.</summary>
        [Fact]
        public void ARestart_DropsTheRegistration_AndMakesTheWalkDue()
        {
            var im = new InputManager();
            var watchField = typeof(InputManager).GetField("_micWatch", BindingFlags.Instance | BindingFlags.NonPublic);
            var nextField = typeof(InputManager).GetField("_micNextSweepTicks", BindingFlags.Instance | BindingFlags.NonPublic);
            var watch = new InputManager.MicEndpointWatch(null);
            watch.Take();
            watchField.SetValue(im, watch);
            nextField.SetValue(im, long.MaxValue);
            im.OnAudioServiceRestarted();
            Assert.Null(watchField.GetValue(im));
            long next = (long)nextField.GetValue(im);
            Assert.Equal(0, next);
            Assert.True(InputManager.MicSweepDue(running: false, watched: false, stale: true, now: Environment.TickCount64, nextAt: next));
        }
    }
}
