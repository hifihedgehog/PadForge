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

        /// <summary>The pieces run on a clock of their own: a piece's mark
        /// leaves the part's start where it was.</summary>
        [Fact]
        public void ThePiecesLeaveThePartsAlone()
        {
            var count = new InputManager.QuietPassCount();
            count.From();
            count.SubFrom();
            System.Threading.Thread.SpinWait(2000);
            count.SubMark(InputManager.QuietPassCount.Sub.Travel);
            System.Threading.Thread.SpinWait(2000);
            count.SubMark(InputManager.QuietPassCount.Sub.Bass);
            count.Mark(InputManager.QuietPassCount.Part.Pre);
            long travel = count.SubTicks(InputManager.QuietPassCount.Sub.Travel);
            long bass = count.SubTicks(InputManager.QuietPassCount.Sub.Bass);
            Assert.True(travel > 0 && bass > 0);
            Assert.True(count.PartTicks(InputManager.QuietPassCount.Part.Pre) >= travel + bass);
            Assert.Equal(0, count.SubTicks(InputManager.QuietPassCount.Sub.Menus));
        }
    }
}
