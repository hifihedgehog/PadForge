using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using PadForge.Engine.RemotePlay;
using PadForge.Services.RemotePlay;

namespace PadForge.Tests
{
    /// <summary>
    /// What a device that watches does on this PC, from its page's words to the
    /// places on the display: what counts as a word, where a finger lands, and
    /// when everything goes up.
    /// </summary>
    public class RemotePlayInputTests
    {
        // ─────────────────────────────────────────────
        //  The page's words
        // ─────────────────────────────────────────────

        private sealed class Heard : IPlayPageInput
        {
            public readonly List<string> Words = new();
            public void Touch(ReadOnlySpan<PlayTouch> touches)
                => Words.Add(string.Join(" | ", touches.ToArray().Select(t => $"{t.Finger} {t.Phase} {t.X},{t.Y}")));
            public void Hold() => Words.Add("hold");
            public void LetGo() => Words.Add("let go");
        }

        /// <summary>One message is one moment, for all its fingers. What is no
        /// finger, no phase or no place in the picture is left out, and the rest
        /// of the message counts.</summary>
        [Theory]
        [InlineData("""{"type":"touch","at":[[0,0,0,65535]]}""", "0 Down 0,65535")]
        [InlineData("""{"type":"touch","at":[[0,1,10,20],[9,2,30,40],[3,3,1,2]]}""", "0 Move 10,20 | 9 Up 30,40 | 3 Cancel 1,2")]
        [InlineData("""{"type":"touch","at":[[10,0,1,1],[-1,0,1,1],[1,4,1,1],[1,0,65536,1],[1,0,1,-1],[1,0,1.5,1],["1",0,1,1],[1,0,1],[1,0,1,1,1],7,null,[2,0,5,6]]}""", "2 Down 5,6")]
        [InlineData("""{"type":"touch","at":[[10,0,1,1]]}""", null)]
        [InlineData("""{"type":"touch","at":[]}""", null)]
        [InlineData("""{"type":"touch","at":{"0":1}}""", null)]
        [InlineData("""{"type":"touch"}""", null)]
        [InlineData("""{"type":"hold"}""", "hold")]
        [InlineData("""{"type":"letGo"}""", "let go")]
        [InlineData("""{"type":"letgo"}""", null)]
        [InlineData("""{"type":3}""", null)]
        [InlineData("""{"at":[[0,0,1,1]]}""", null)]
        public void AMessage_IsReadAsItIsMeant(string json, string said)
        {
            var heard = new Heard();
            PlayPageInput.Give(JsonSerializer.Deserialize<JsonElement>(json), heard);
            Assert.Equal(said == null ? Array.Empty<string>() : new[] { said }, heard.Words);
        }

        /// <summary>A message can hold no more than a device's ten fingers. One
        /// that comes while there is no picture is nobody's.</summary>
        [Fact]
        public void AMessage_HasTenFingers_AndMayHaveNobodyToHearIt()
        {
            var many = JsonSerializer.Deserialize<JsonElement>("""{"type":"touch","at":[""" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"[{i % 10},1,{i},{i}]")) + "]}");
            var heard = new Heard();
            PlayPageInput.Give(many, heard);
            Assert.Equal(PlayTouch.MostFingers, Assert.Single(heard.Words).Split('|').Length);
            PlayPageInput.Give(many, null);
        }

        // ─────────────────────────────────────────────
        //  On the display
        // ─────────────────────────────────────────────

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
