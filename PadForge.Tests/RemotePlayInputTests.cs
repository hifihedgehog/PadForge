using System;
using System.Windows;
using PadForge.Engine.RemotePlay;
using PadForge.Services.RemotePlay;

namespace PadForge.Tests
{
    /// <summary>
    /// What a device that watches does on this PC: where on the display a finger
    /// lands, what counts, and when everything goes up.
    /// </summary>
    public class RemotePlayInputTests
    {
        private const string Left = @"\\.\DISPLAY2", Main = @"\\.\DISPLAY1";

        /// <summary>A device that may control a PC with two displays, the left
        /// one of them above and beside the main one.</summary>
        private sealed class Rig : IDisposable
        {
            public readonly TouchedScreen Screen = new();
            public readonly TurnedClock Clock = new();
            public readonly RemotePlayInput Input;
            public Int32Rect MainBounds = new(0, 0, 1920, 1080);

            public Rig()
            {
                Input = new RemotePlayInput(Screen.Touches, name => name == Left ? new Int32Rect(-2560, -300, 2560, 1440) : MainBounds, Clock);
                Input.Show(Main);
                Input.On = true;
            }

            public void Touch(int finger, PlayTouchPhase phase, int x = 0, int y = 0) => Input.Touch(new[] { new PlayTouch(finger, phase, x, y) });
            public void Down(int x = 0, int y = 0, int finger = 0) => Touch(finger, PlayTouchPhase.Down, x, y);

            public void Dispose()
            {
                Input.Dispose();
                Screen.Dispose();
            }
        }

        /// <summary>A place in the picture is that place on its display,
        /// wherever that stands, and never beside it.</summary>
        [Theory]
        [InlineData(Main, 0, 0, "0,0")]
        [InlineData(Main, 65535, 65535, "1919,1079")]
        [InlineData(Main, 32768, 16384, "960,270")]
        [InlineData(Left, 0, 0, "-2560,-300")]
        [InlineData(Left, 65535, 65535, "-1,1139")]
        [InlineData(Left, 32768, 32768, "-1280,420")]
        public void APlaceInThePicture_IsThatPlaceOnItsDisplay(string display, int x, int y, string at)
        {
            using var rig = new Rig();
            rig.Input.Show(display);
            rig.Down(x, y);
            Assert.Equal("0 down " + at, rig.Screen.Next());
        }

        /// <summary>A game changed the display's size: the next finger lands
        /// right. One that is down goes on in the size it began in, since the
        /// picture is still that one.</summary>
        [Fact]
        public void AFinger_FollowsTheDisplaysSize()
        {
            using var rig = new Rig();
            rig.Down(32768, 32768);
            Assert.Equal("0 down 960,540", rig.Screen.Next());
            rig.MainBounds = new Int32Rect(0, 0, 1280, 720);
            rig.Touch(0, PlayTouchPhase.Move, 0, 32768);
            Assert.Equal("0 move 0,540", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Up);
            Assert.Equal("0 up 0,540", rig.Screen.Next());
            rig.Down(32768, 32768);
            Assert.Equal("0 down 640,360", rig.Screen.Next());
        }

        /// <summary>Nothing counts before the user let the device control the
        /// PC, before it has a picture, or while Windows shows no display. A
        /// finger that was down then has to come down again.</summary>
        [Fact]
        public void NothingCounts_WithoutTheRightOrAPicture()
        {
            using var rig = new Rig();
            rig.Down(65535);
            Assert.Equal("0 down 1919,0", rig.Screen.Next());
            rig.Input.On = false;
            Assert.Equal("0 cancel 1919,0", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Move, 1);
            rig.Down();
            rig.Input.On = true;
            rig.Touch(0, PlayTouchPhase.Move, 1);
            rig.Touch(0, PlayTouchPhase.Up);

            using var blind = new RemotePlayInput(rig.Screen.Touches, _ => new Int32Rect(0, 0, 100, 100), rig.Clock) { On = true };
            blind.Touch(new[] { new PlayTouch(0, PlayTouchPhase.Down, 0, 0) });

            rig.MainBounds = default;
            rig.Down();
            rig.MainBounds = new Int32Rect(0, 0, 1920, 1080);
            rig.Touch(0, PlayTouchPhase.Move, 1);

            rig.Down(32768);
            Assert.Equal("0 down 960,0", rig.Screen.Next());
        }

        /// <summary>The device picked another display, or it ends: what it holds
        /// goes up. After the end nothing counts, whoever turns it on
        /// again.</summary>
        [Fact]
        public void AnotherDisplayAndTheEnd_LetGo()
        {
            using var rig = new Rig();
            rig.Down();
            rig.Down(65535, 0, finger: 1);
            Assert.Equal("0 down 0,0", rig.Screen.Next());
            Assert.Equal("0 move 0,0 | 1 down 1919,0", rig.Screen.Next());
            rig.Input.Show(Main);
            rig.Input.Show(Left);
            Assert.Equal("0 cancel 0,0 | 1 cancel 1919,0", rig.Screen.Next());
            rig.Down();
            Assert.Equal("0 down -2560,-300", rig.Screen.Next());
            rig.Input.LetGo();
            Assert.Equal("0 cancel -2560,-300", rig.Screen.Next());
            rig.Down();
            Assert.Equal("0 down -2560,-300", rig.Screen.Next());
            rig.Input.Dispose();
            Assert.Equal("0 cancel -2560,-300", rig.Screen.Next());
            rig.Input.On = true;
            Assert.False(rig.Input.On);
            rig.Down();
            Assert.Equal(0, rig.Clock.Timers);

            using var other = new Rig();
            other.Input.Dispose();
            Assert.Equal(0, other.Clock.Timers);
        }

        /// <summary>The phone's network is gone while a finger is down. A second
        /// later it goes up. While the page says four times a second that it
        /// holds on, it stays down for as long as it takes. Nothing runs while
        /// nothing is down.</summary>
        [Fact]
        public void ASecondWithoutAWord_LetsGo()
        {
            using var rig = new Rig();
            Assert.Equal(0, rig.Clock.Timers);
            rig.Down();
            Assert.Equal("0 down 0,0", rig.Screen.Next());
            for (int i = 0; i < 40; i++)
            {
                rig.Clock.Turn(0.25);
                rig.Input.Hold();
            }
            rig.Clock.Turn(0.9);
            rig.Touch(0, PlayTouchPhase.Move, 65535);
            Assert.Equal("0 move 1919,0", rig.Screen.Next());
            rig.Clock.Turn(0.999);
            Assert.Equal(1, rig.Clock.Timers);
            rig.Clock.Turn(0.001);
            Assert.Equal("0 cancel 1919,0", rig.Screen.Next());
            Assert.Equal(0, rig.Clock.Timers);

            // Its line came back. The finger that still lies on the phone begins nothing.
            rig.Input.Hold();
            rig.Touch(0, PlayTouchPhase.Move, 5);
            rig.Down(32768);
            Assert.Equal("0 down 960,0", rig.Screen.Next());
            rig.Touch(0, PlayTouchPhase.Up);
            Assert.Equal("0 up 960,0", rig.Screen.Next());
            Assert.Equal(0, rig.Clock.Timers);
        }
    }
}
