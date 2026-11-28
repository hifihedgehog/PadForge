using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The bench meter's parts of a pass.</summary>
    public class QuietPassPartsTests
    {
        [Fact]
        public void TheBenchMeterSumsItsParts()
        {
            var count = new InputManager.QuietPassCount();
            count.From();
            System.Threading.Thread.SpinWait(2000);
            count.Mark(InputManager.QuietPassCount.Part.Pre);
            Assert.True(count.PartTicks(InputManager.QuietPassCount.Part.Pre) > 0);
            Assert.Equal(0, count.PartTicks(InputManager.QuietPassCount.Part.Motion));
        }
    }
}
