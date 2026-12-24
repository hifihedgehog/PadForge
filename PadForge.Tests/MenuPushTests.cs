using PadForge.Engine.Menus;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// When a push on a menu's Steer With starts, and when it is let go
    /// (#630). A push serves one menu until then, so no position a stick can
    /// rest in may keep one going for good.
    /// </summary>
    public class MenuPushTests
    {
        private MenuPush _push;
        private long _now = 10_000;

        /// <summary>One poll of a stick pushed this far, 5 ms after the last
        /// one. Returns whether a push starts.</summary>
        private bool Stick(double travel, double deadzone = 0.25)
        {
            _now += 5;
            return _push.Step(travel >= deadzone, travel, deadzone, _now);
        }

        [Fact]
        public void APush_StartsAtTheDeadzone_AndIsLetGoUnder70PercentOfIt()
        {
            Assert.False(Stick(0.24));
            Assert.False(_push.On);
            Assert.True(Stick(0.25));
            Assert.True(_push.On);
            Assert.False(Stick(0.18));
            Assert.True(_push.On);
            Assert.False(Stick(0.17));
            Assert.False(_push.On);
            Assert.True(Stick(0.25));
        }

        [Fact]
        public void APushThatGrows_IsOne()
        {
            Assert.True(Stick(0.3));
            foreach (double by in new[] { 0.4, 0.55, 0.7, 0.85, 1 }) Assert.False(Stick(by));
            Assert.True(_push.On);
        }

        [Fact]
        public void NoiseAtTheDeadzone_IsOnePush()
        {
            Assert.True(Stick(0.2505));
            for (int i = 0; i < 40; i++)
            {
                Assert.False(Stick(0.2495));
                Assert.False(Stick(0.2505));
            }
            Assert.True(_push.On);
        }

        /// <summary>A worn stick stops short of the deadzone and stays
        /// there.</summary>
        [Fact]
        public void AStickThatRestsUnderTheDeadzone_LetsGoAfterAWhile()
        {
            Assert.True(Stick(1));
            for (int i = 0; i < MenuPush.RestMs / 5; i++)
            {
                Assert.False(Stick(0.2));
                Assert.True(_push.On);
            }
            Assert.False(Stick(0.2));
            Assert.False(_push.On);
            Assert.True(Stick(1));
        }

        /// <summary>One that stays past the deadzone never lets go by its
        /// place, so a rise by a quarter of the travel is the next
        /// push.</summary>
        [Fact]
        public void AStickThatStaysPastTheDeadzone_PushesAgainByRising()
        {
            Assert.True(Stick(1));
            for (int i = 0; i < 100; i++) Assert.False(Stick(0.3));
            Assert.False(Stick(0.5));
            Assert.True(Stick(0.6));
            Assert.True(_push.On);
            Assert.False(Stick(1));
        }

        [Fact]
        public void AWobble_IsTheSamePush()
        {
            Assert.True(Stick(1));
            Assert.False(Stick(0.8));
            Assert.False(Stick(1));
            Assert.False(Stick(0.7));
            Assert.False(Stick(0.8));
            Assert.True(_push.On);
        }

        /// <summary>A menu that opens under a push goes on with it, and which
        /// of the two menus has the higher deadzone makes no difference: the
        /// lower one says when the push is let go.</summary>
        [Theory]
        [InlineData(0.25, 0.6)]
        [InlineData(0.6, 0.25)]
        public void APushThatCameAlong_IsJudgedByTheLowerDeadzone(double before, double after)
        {
            Assert.True(Stick(0.65, before));
            foreach (double by in new[] { 0.7, 0.5, 0.26, 0.4, 0.18 })
            {
                Assert.False(Stick(by, after));
                Assert.True(_push.On);
            }
            Assert.False(Stick(0.17, after));
            Assert.False(_push.On);
        }

        /// <summary>With a low In-Menu Sensitivity only the corners of the
        /// stick's square reach the deadzone, and a push held in one is one
        /// push.</summary>
        [Fact]
        public void ADeadzonePastTheTravel_KeepsOnePush()
        {
            Assert.True(Stick(1.35, 1.25));
            for (int i = 0; i < 2 * MenuPush.RestMs / 5; i++) Assert.False(Stick(1.3, 1.25));
            Assert.True(_push.On);
            Assert.False(Stick(0.69, 1.25));
            Assert.False(_push.On);
        }

        [Fact]
        public void ATouch_IsLetGoAtOnce()
        {
            Assert.True(_push.Step(true, 1, 1, 10_005));
            Assert.False(_push.Step(true, 1, 1, 10_010));
            Assert.True(_push.On);
            Assert.False(_push.Step(false, 0, 1, 10_015));
            Assert.False(_push.On);
        }

        [Fact]
        public void ThePushAMenuTook_IsItsUntilItIsLetGo()
        {
            Assert.True(Stick(1));
            _push.Taken = true;
            Assert.False(Stick(0.9));
            Assert.True(_push.Taken);
            Assert.False(Stick(0));
            Assert.False(_push.Taken);

            Assert.True(Stick(1));
            _push.Taken = true;
            Assert.False(Stick(0.3));
            Assert.True(_push.Taken);
            Assert.True(Stick(1));
            Assert.False(_push.Taken);
        }
    }
}
