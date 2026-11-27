using System.Diagnostics;
using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The VR consumer's retry waits while SteamVR is closed: one
    /// wake per retry, and Stop ends a wait at once.</summary>
    public class OpenVrIdleWaitTests
    {
        [Fact]
        public void ARetryWait_WakesOnce_AtItsEnd()
        {
            var svc = new OpenVrConsumerService();
            var clock = Stopwatch.StartNew();
            svc.SleepInterruptibly(300);
            Assert.True(clock.ElapsedMilliseconds >= 250, $"the wait ended after {clock.ElapsedMilliseconds} ms");
            Assert.Equal(1, svc.SleepWakes);
        }

        [Fact]
        public void Stop_EndsARetryWait_AtOnce()
        {
            var svc = new OpenVrConsumerService();
            var waiter = new Thread(() => svc.SleepInterruptibly(30000)) { IsBackground = true };
            waiter.Start();
            Thread.Sleep(100);
            Assert.Equal(0, svc.SleepWakes);
            svc.Stop();
            Assert.True(waiter.Join(2000));
            Assert.Equal(1, svc.SleepWakes);
        }
    }
}
