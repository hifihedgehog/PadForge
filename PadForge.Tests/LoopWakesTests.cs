using System;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The bench's wake counts (LoopWakes): off unless PADFORGE_DIAG
    /// is set, and its line names only the counts that moved.</summary>
    public class LoopWakesTests
    {
        [Fact]
        public void WithTheBenchVariableUnset_AMarkCountsNothing()
        {
            Assert.True(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADFORGE_DIAG")));
            Assert.False(LoopWakes.On);
            LoopWakes.Take();
            for (int i = 0; i < 5; i++) LoopWakes.Mark(LoopWakes.Site.PtpInput);
            string line = LoopWakes.Take();
            Assert.StartsWith("WAKES | poolItems=", line);
            Assert.DoesNotContain("PtpInput", line);
        }

        [Fact]
        public void TheLine_EndsWithThePoolAndTheTimers()
        {
            string line = LoopWakes.Take();
            Assert.Matches(@"^WAKES( \w+=-?\d+)* \| poolItems=\d+ poolThreads=\d+ timers=\d+ alloc=-?\d+ gc=\d+/\d+/\d+$", line);
        }
    }
}
