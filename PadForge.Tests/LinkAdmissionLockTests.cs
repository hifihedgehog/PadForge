using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public sealed class LinkAdmissionLockTests
    {
        /// <summary>The lock that keeps two calls to one PC apart is there as
        /// long as an attempt has it or waits for it, and goes with the last
        /// one.</summary>
        [Fact]
        public async Task ThePeersLockGoesWithItsLastAttempt()
        {
            var admissions = new LinkAdmissionCoordinator();
            var locks = (Dictionary<string, SemaphoreSlim>)typeof(LinkAdmissionCoordinator)
                .GetField("_initiators", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(admissions);
            var first = admissions.Capture()(CancellationToken.None);
            var second = admissions.Capture()(CancellationToken.None);
            var third = admissions.Capture()(CancellationToken.None);
            await first.BindAsync("peer", true, true);
            var waiting = second.BindAsync("peer", true, true);
            Assert.False(waiting.IsCompleted);

            // The second attempt waits on the first one's lock, and the third,
            // which comes after the first has ended, waits on it as well.
            first.Dispose();
            await waiting.WaitAsync(TimeSpan.FromSeconds(5));
            waiting = third.BindAsync("peer", true, true);
            Assert.False(waiting.IsCompleted);
            Assert.Single(locks);

            second.Dispose();
            await waiting.WaitAsync(TimeSpan.FromSeconds(5));
            third.Dispose();
            Assert.Empty(locks);
        }
    }
}
