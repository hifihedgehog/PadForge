using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>What "All Mice (Merged)" reads: the motion and wheels since the
    /// last read, and the buttons down.</summary>
    internal static class AllMice
    {
        public static (int Dx, int Dy, int Wheel, int WheelH, bool[] Buttons) Read()
        {
            var mice = RawInputListener.AggregateMouseHandle;
            RawInputListener.ConsumeMouseDelta(mice, out int dx, out int dy);
            var buttons = new bool[5];
            RawInputListener.GetMouseButtons(mice, buttons);
            return (dx, dy, RawInputListener.ConsumeMouseScroll(mice), RawInputListener.ConsumeMouseScrollH(mice), buttons);
        }
    }

    /// <summary>
    /// The part a device has in "All Keyboards" and "All Mice" while PadForge
    /// reads it without Raw Input. The rows that have one are tested with
    /// their own lanes (WinUsbKeyboardLaneTests, TouchSenseMiceLaneTests,
    /// TouchpadMouseRowTests).
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MergedInputTests
    {
        [Fact]
        public void AMouse_CountsFromItsJoinToItsLeave_AndOnce()
        {
            var one = MergedInput.Mouse();
            var two = MergedInput.Mouse();
            try
            {
                AllMice.Read();
                var before = RawInputListener.MouseTotals();
                one.Report(9, 9, 9, 9, 0x1F);
                var all = AllMice.Read();
                Assert.Equal((0, 0, 0, 0), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.DoesNotContain(true, all.Buttons);

                one.Join();
                one.Join();
                two.Join();
                one.Report(1, 2, 3, 4, 0x01 | 0x08);
                two.Report(10, 20, 30, 40, 0x04 | 0x10);
                all = AllMice.Read();
                Assert.Equal((11, 22, 33, 44), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.Equal(new[] { true, true, false, true, true }, all.Buttons);
                // The Preview reads the running totals, which nothing takes from.
                var after = RawInputListener.MouseTotals();
                Assert.Equal((11L, 22L, 33L, 44L),
                    (after.x - before.x, after.y - before.y, after.wheel - before.wheel, after.wheelH - before.wheelH));

                // A leave drops the one mouse, joined twice or not.
                one.Leave();
                one.Report(5, 5, 5, 5, 0x01);
                all = AllMice.Read();
                Assert.Equal((0, 0, 0, 0), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.Equal(new[] { false, true, false, false, true }, all.Buttons);
            }
            finally
            {
                one.Leave();
                two.Leave();
            }
            Assert.DoesNotContain(true, AllMice.Read().Buttons);
        }
    }
}
