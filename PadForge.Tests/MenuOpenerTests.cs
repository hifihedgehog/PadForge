using PadForge.Engine.Menus;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Opens With's press rules on a Radial Ring or a Touch Grid (#603,
    /// <see cref="MenuOpener"/>): each Opens On choice acts by the Keyboard
    /// menu's rule, an input held at the first read waits for its release, and
    /// a menu outside its layer is closed and opens only in it.
    /// </summary>
    public class MenuOpenerTests
    {
        private sealed class Run
        {
            public readonly MenuOpenerState S = new();
            public long Now = 1_000;
            public KeyboardOpenPress Press;
            public int Ms;
            public bool LayerOk = true;

            public bool Step(bool held, long advance = 10)
            {
                Now += advance;
                return MenuOpener.Step(S, Press, Ms, held, LayerOk, Now);
            }
        }

        /// <summary>A run past its first read, with nothing held.</summary>
        private static Run Seen(KeyboardOpenPress press, int ms = 0)
        {
            var r = new Run { Press = press, Ms = ms };
            r.Step(false);
            return r;
        }

        [Fact]
        public void OnPress_OpensOnOnePress_AndClosesOnTheNext()
        {
            var r = Seen(KeyboardOpenPress.Press);
            Assert.True(r.Step(true));
            Assert.True(r.Step(true));
            Assert.True(r.Step(false));
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
        }

        [Fact]
        public void WhileHeld_OpensWhileHeld_AndClosesOnRelease()
        {
            var r = Seen(KeyboardOpenPress.WhileHeld);
            Assert.True(r.Step(true));
            Assert.True(r.Step(true));
            Assert.False(r.Step(false));
            Assert.False(r.Step(false));
        }

        [Fact]
        public void OnRelease_ActsWhenLetGo()
        {
            var r = Seen(KeyboardOpenPress.Release);
            Assert.False(r.Step(true));
            Assert.True(r.Step(false));
            Assert.True(r.Step(true));
            Assert.False(r.Step(false));
        }

        [Fact]
        public void OnLongPress_ActsOnceTheHoldTimeIsReached_AndAShortPressDoesNothing()
        {
            var r = Seen(KeyboardOpenPress.Hold, 500);
            Assert.False(r.Step(true));
            Assert.False(r.Step(false, 100));
            Assert.False(r.Step(true));
            Assert.False(r.Step(true, 300));
            Assert.True(r.Step(true, 300));
            // Once a press: still open while it is held, and after.
            Assert.True(r.Step(true, 300));
            Assert.True(r.Step(false));
        }

        [Fact]
        public void OnShortPress_ActsOnAReleaseBeforeTheHoldTime_AndALongPressDoesNothing()
        {
            var r = Seen(KeyboardOpenPress.ShortPress, 500);
            Assert.False(r.Step(true));
            Assert.True(r.Step(false, 100));
            Assert.True(r.Step(true));
            Assert.True(r.Step(false, 600));
        }

        [Fact]
        public void OnDoublePress_ActsOnTheSecondPressInsideTheWindow()
        {
            var r = Seen(KeyboardOpenPress.DoublePress, 400);
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.True(r.Step(true, 100));
            Assert.True(r.Step(false));
            // A press long after starts a new pair.
            Assert.True(r.Step(true, 1000));
            Assert.True(r.Step(false));
            Assert.False(r.Step(true, 100));
        }

        [Fact]
        public void OnTriplePress_ActsOnTheThirdPressInsideTheWindows()
        {
            var r = Seen(KeyboardOpenPress.TriplePress, 400);
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.False(r.Step(true, 100));
            Assert.False(r.Step(false));
            Assert.True(r.Step(true, 100));
        }

        [Fact]
        public void OnSinglePress_ActsWhenTheWindowEnds_AndASecondPressCancelsIt()
        {
            var r = Seen(KeyboardOpenPress.SinglePress, 400);
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.True(r.Step(false, 500));
            // Two presses inside the window: no act, so the menu stays open.
            Assert.True(r.Step(true, 100));
            Assert.True(r.Step(false));
            Assert.True(r.Step(true, 100));
            Assert.True(r.Step(false));
            Assert.True(r.Step(false, 500));
        }

        [Fact]
        public void AnInputHeldAtTheFirstRead_WaitsForItsRelease()
        {
            var r = new Run { Press = KeyboardOpenPress.Press };
            Assert.False(r.Step(true));
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.True(r.Step(true));
        }

        [Fact]
        public void AMenuOutsideItsLayer_IsClosed_AndOpensOnlyInIt()
        {
            var r = Seen(KeyboardOpenPress.Press);
            r.LayerOk = false;
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            r.LayerOk = true;
            Assert.True(r.Step(true));
            r.LayerOk = false;
            Assert.False(r.Step(true));
            r.LayerOk = true;
            Assert.False(r.Step(false));
            Assert.True(r.Step(true));
        }

        [Fact]
        public void WhileHeld_APressBegunOutsideTheLayer_OpensNothing()
        {
            var r = Seen(KeyboardOpenPress.WhileHeld);
            r.LayerOk = false;
            Assert.False(r.Step(true));
            r.LayerOk = true;
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.True(r.Step(true));
        }

        [Fact]
        public void Reset_StartsOver_AsAtTheFirstRead()
        {
            var r = Seen(KeyboardOpenPress.Press);
            Assert.True(r.Step(true));
            r.S.Reset();
            Assert.False(r.Step(true));
            Assert.False(r.Step(false));
            Assert.True(r.Step(true));
        }
    }
}
