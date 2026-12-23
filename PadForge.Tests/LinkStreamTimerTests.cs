using PadForge.Services;

namespace PadForge.Tests
{
    /// <summary>
    /// The timer behind Remote Link's stream runs while a PC is connected and
    /// rests while none is, and a PC that connects at any moment starts it.
    /// </summary>
    public class LinkStreamTimerTests
    {
        private readonly TurnedClock _clock = new();
        private Func<bool> _anyone = () => false;
        private int _begun, _sent, _changed;

        private LinkStreamTimer Made(Action send = null)
            => new(() => _anyone(), () => _begun++, () => { _sent++; send?.Invoke(); }, () => _changed++, _clock);

        /// <summary>With nobody connected no timer is set, so nothing
        /// wakes.</summary>
        [Fact]
        public void WithNobodyConnected_NoTimerIsSet()
        {
            using var timer = Made();
            timer.Follow();
            Assert.Equal(0, _clock.Timers);
            _clock.Turn(10);
            Assert.False(timer.Runs);
            Assert.Equal((0, 0, 0), (_begun, _sent, _changed));
        }

        /// <summary>It sends every 8 ms from the first PC to the last. Another
        /// PC that connects meanwhile changes nothing, and after the last one
        /// left it rests at its next tick. Each start and each rest is
        /// told.</summary>
        [Fact]
        public void ItRuns_FromTheFirstPcToTheLast()
        {
            using var timer = Made();
            _anyone = () => true;
            timer.Follow();
            Assert.True(timer.Runs);
            _clock.Turn(0.080);
            Assert.Equal((1, 10), (_begun, _sent));

            timer.Follow();
            _clock.Turn(0.080);
            Assert.Equal((1, 20, 1), (_begun, _sent, _changed));

            _anyone = () => false;
            _clock.Turn(0.008);
            Assert.False(timer.Runs);
            Assert.Equal(0, _clock.Timers);
            _clock.Turn(1);
            Assert.Equal((1, 20, 2), (_begun, _sent, _changed));

            _anyone = () => true;
            timer.Follow();
            _clock.Turn(0.008);
            Assert.Equal((2, 21, 3), (_begun, _sent, _changed));
        }

        /// <summary>A PC connects between the tick's look, which saw nobody,
        /// and its rest. The timer goes on.</summary>
        [Fact]
        public void APcThatConnects_WhileItGoesToRest_IsServed()
        {
            using var timer = Made();
            _anyone = () => true;
            timer.Follow();
            _anyone = () =>
            {
                _anyone = () => true;
                timer.Follow();
                return false;
            };
            _clock.Turn(0.008);
            Assert.True(timer.Runs);
            Assert.Equal((1, 0), (_begun, _sent));
            _clock.Turn(0.080);
            Assert.Equal((1, 10), (_begun, _sent));
        }

        /// <summary>A tick that takes longer than the period is not run into
        /// by the next ones.</summary>
        [Fact]
        public void ASlowTick_IsNotOverlapped()
        {
            using var timer = Made(() => { if (_sent == 1) _clock.Turn(0.040); });
            _anyone = () => true;
            timer.Follow();
            _clock.Turn(0.008);
            Assert.Equal(1, _sent);
            _clock.Turn(0.008);
            Assert.Equal(2, _sent);
        }

        /// <summary>Remote Link stops: a PC that still connects starts
        /// nothing.</summary>
        [Fact]
        public void AfterItsEnd_NothingStartsIt()
        {
            var timer = Made();
            _anyone = () => true;
            timer.Follow();
            timer.Dispose();
            Assert.False(timer.Runs);
            timer.Follow();
            _clock.Turn(1);
            Assert.False(timer.Runs);
            Assert.Equal((1, 0), (_begun, _sent));
        }

        /// <summary>The engine sums a device's motion only while the stream
        /// runs, since nothing takes the sums out otherwise, and Remote Link
        /// has no other timer for its stream.</summary>
        [Fact]
        public void TheEnginesHalf_RestsWithIt()
        {
            string service = OffLimitsSource.Read("PadForge.App/Services/InputService.cs");
            string start = FenceSource.Body(service, "private void StartRemoteLinkIfEnabled()");
            Assert.Contains("_remoteLinkStream = LinkStreamTimer.For(origin, RemoteLinkStreamBegins, RemoteLinkStreamTick, RequestUiPass);", start);
            FenceSource.AsksFirst("PadForge.App/Services/InputService.cs", "private void RemoteLinkPollAccumulate()",
                "if (_remoteLinkStream is not { Runs: true }) return;");
            string stop = FenceSource.Body(service, "private void StopRemoteLink()");
            Assert.Contains("_remoteLinkStream?.Dispose();", stop);
        }
    }
}
