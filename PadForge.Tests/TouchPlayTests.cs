using System;
using System.Linq;
using PadForge.Common.TouchController;
using PadForge.Engine;
using PadForge.Services.TouchController;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's controls in play (#599): hit shapes wider than
    /// the drawing, a press that holds while the thumb drifts, the D-pad's
    /// diagonals, Slide Between Buttons, floating and fixed sticks, slide and
    /// press triggers, the five-finger touch area and its click, and every
    /// touch let go. Synthetic pointer events only: nothing reaches the
    /// desktop.
    /// </summary>
    public class TouchPlayTests
    {
        internal const int Width = 1920, Height = 1080;

        internal static (TouchPlay Play, PadScene Scene, TouchControllerDevice Device) Make(TouchControllerPad pad, int width = Width, int height = Height)
        {
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerPadSurface.Of(pad));
            var scene = TouchControllerRendererTests.SceneOf(pad, width, height);
            var play = new TouchPlay(device);
            play.Begin(scene);
            return (play, scene, device);
        }

        /// <summary>Every starter, in the enum's order.</summary>
        internal static IReadOnlyList<TouchControllerStarter> Starters { get; } = Enum.GetValues<TouchControllerStarter>();

        internal static TouchControllerPad Gamepad(string sticks = "fixed", int ways = 8) => TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, null, sticks, ways);

        internal static int Find(PadScene scene, string kind, int code = -1)
        {
            for (int i = 0; i < scene.Count; i++)
                if (scene.Control(i).Kind == kind && (code < 0 || scene.Control(i).Code == code)) return i;
            throw new InvalidOperationException("no " + kind + " " + code);
        }

        internal static (double X, double Y) Middle(PadScene scene, int i)
        {
            var r = scene.Rect(i);
            return (r.X + r.W / 2, r.Y + r.H / 2);
        }

        /// <summary>A pad of one control, alone in the middle of the screen,
        /// so the tests that need room around it have it.</summary>
        internal static TouchControllerPad Lone(string kind, int code = 0, string mode = null, int ways = 0, double w = 0.2, double h = 0.2)
        {
            var control = new TouchControllerControl { Kind = kind, X = 0.4, Y = 0.4, W = w, H = h, Code = code };
            if (kind == TouchControllerControlKinds.Stick) control.StickMode = mode;
            if (kind == TouchControllerControlKinds.Slider) control.TriggerStyle = mode;
            if (kind == TouchControllerControlKinds.Dpad) control.DpadWays = ways;
            var pad = new TouchControllerPad { Id = "lone", Name = "Lone", Aspect = 16.0 / 9 };
            pad.Controls.Add(control);
            return pad;
        }

        private static CustomInputState State(TouchControllerDevice d) => d.PublishedForTest;

        [Fact]
        public void AButton_IsDownWhileTouched_AndLitAsTheRendererDrawsIt()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var (x, y) = Middle(scene, a);
            Assert.True(play.Down(1, x, y, 0));
            Assert.True(State(device).Buttons[0]);
            Assert.True(scene.Looks[a].Pressed);
            Assert.Contains(play.Changes, c => c.Control == a && !c.Before.Pressed);
            play.Up(1, 10);
            Assert.False(State(device).Buttons[0]);
            Assert.False(scene.Looks[a].Pressed);
        }

        [Fact]
        public void TheHitShape_TakesATouchJustOutsideTheDrawing()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var art = scene.ArtShape(a).Bounds;
            var hit = scene.HitShapes[a].Bounds;
            Assert.True(hit.Right > art.Right + 1, "the hit shape is no wider than the drawing");
            double x = art.Right + (hit.Right - art.Right) / 2, y = art.Y + art.H / 2;
            Assert.False(scene.ArtShape(a).Contains(x, y));
            play.Down(1, x, y, 0);
            Assert.True(State(device).Buttons[0]);
        }

        [Fact]
        public void AHeldPress_StaysWhileTheThumbDrifts_AndGoesPastItsRange()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Button, 2));
            play.SlideBetweenButtons = false;
            var hit = scene.HitShapes[0].Bounds;
            var (x, y) = Middle(scene, 0);
            play.Down(1, x, y, 0);
            double scale = scene.Placement.Scale;
            // Past the hit shape, inside the range a held press keeps.
            play.Move(1, hit.Right + TouchPlay.HoldReachUnits * scale / 2, y, 5);
            Assert.True(State(device).Buttons[2]);
            // Past that range: let go, and nothing more until it lifts.
            play.Move(1, hit.Right + TouchPlay.HoldReachUnits * scale * 2, y, 10);
            Assert.False(State(device).Buttons[2]);
            play.Move(1, x, y, 15);
            Assert.False(State(device).Buttons[2]);
            play.Up(1, 20);
            // With Slide Between Buttons, a thumb that comes back presses it
            // again.
            play.SlideBetweenButtons = true;
            play.Down(2, x, y, 30);
            play.Move(2, hit.Right + TouchPlay.HoldReachUnits * scale * 2, y, 35);
            Assert.False(State(device).Buttons[2]);
            Assert.True(play.Move(2, x, y, 40));
            Assert.True(State(device).Buttons[2]);
        }

        [Fact]
        public void SlideBetweenButtons_MovesThePressFromOneButtonToTheNext()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0), b = Find(scene, TouchControllerControlKinds.Button, 1);
            var (ax, ay) = Middle(scene, a);
            var (bx, by) = Middle(scene, b);
            play.Down(1, ax, ay, 0);
            Assert.True(play.Move(1, bx, by, 5), "sliding onto a button is a press");
            Assert.False(State(device).Buttons[0]);
            Assert.True(State(device).Buttons[1]);
            play.Up(1, 10);
            Assert.False(State(device).Buttons[1]);
        }

        [Fact]
        public void WithoutSlideBetweenButtons_ASlideOntoAnotherButtonPressesNothing()
        {
            var (play, scene, device) = Make(Gamepad());
            play.SlideBetweenButtons = false;
            int a = Find(scene, TouchControllerControlKinds.Button, 0), b = Find(scene, TouchControllerControlKinds.Button, 1);
            var (ax, ay) = Middle(scene, a);
            var (bx, by) = Middle(scene, b);
            play.Down(1, ax, ay, 0);
            Assert.False(play.Move(1, bx, by, 5));
            Assert.False(State(device).Buttons[1]);
        }

        [Fact]
        public void AFreeTouch_SlidingOntoAButton_PressesIt()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(scene, a);
            // Lands on a pixel no control holds, then slides on.
            Assert.Equal(-1, scene.ControlAt(ax, 5));
            play.Down(1, ax, 5, 0);
            Assert.False(State(device).Buttons[0]);
            Assert.True(play.Move(1, ax, ay, 5));
            Assert.True(State(device).Buttons[0]);
        }

        [Fact]
        public void TheDpad_ReadsItsDiagonals_ByRetroArchsSensitivity()
        {
            TouchPlay.SlopesOf(TouchPlay.DpadDiagonalSensitivity, out double low, out double high);
            // 80: diagonals of 40 degrees, from 25 to 65 above the line.
            Assert.Equal(25, Math.Atan(low) * 180 / Math.PI, 6);
            Assert.Equal(65, Math.Atan(high) * 180 / Math.PI, 6);
            (double, double) At(double degrees) => (Math.Cos(degrees * Math.PI / 180), -Math.Sin(degrees * Math.PI / 180));
            int Way(double degrees, bool four) { var (dx, dy) = At(degrees); return TouchPlay.WayOf(dx * 0.8, dy * 0.8, four, low, high); }
            Assert.Equal(2, Way(0, false));
            Assert.Equal(2, Way(20, false));
            Assert.Equal(1, Way(30, false));
            Assert.Equal(1, Way(60, false));
            Assert.Equal(0, Way(70, false));
            Assert.Equal(7, Way(135, false));
            Assert.Equal(6, Way(180, false));
            Assert.Equal(5, Way(225, false));
            Assert.Equal(4, Way(270, false));
            Assert.Equal(3, Way(315, false));
            // Four ways: the nearer of the four, never a diagonal.
            Assert.Equal(2, Way(44, true));
            Assert.Equal(0, Way(46, true));
            Assert.Equal(6, Way(200, true));
            // The still middle pushes nothing.
            Assert.Equal(-1, TouchPlay.WayOf(0.09, 0.09, false, low, high));
            Assert.Equal(1, TouchPlay.WayOf(0.1, -0.1, false, low, high));
        }

        [Fact]
        public void TheDpad_SetsTheHat_AndLightsItsWay()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Dpad, ways: 8));
            var r = scene.Rect(0);
            var (x, y) = Middle(scene, 0);
            double half = Math.Min(r.W, r.H) / 2;
            play.Down(1, x + half * 0.6, y - half * 0.6, 0);
            Assert.Equal(4500, State(device).Povs[0]);
            Assert.Equal(1, scene.Looks[0].DpadWay);
            play.Move(1, x, y + half * 0.7, 5);
            Assert.Equal(18000, State(device).Povs[0]);
            play.Move(1, x, y, 10);
            Assert.Equal(-1, State(device).Povs[0]);
            play.Up(1, 15);
            Assert.Equal(-1, State(device).Povs[0]);
            Assert.Equal(-1, scene.Looks[0].DpadWay);
        }

        [Fact]
        public void AFourWayDpad_NeverSendsADiagonal()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Dpad, ways: 4));
            var r = scene.Rect(0);
            var (x, y) = Middle(scene, 0);
            double half = Math.Min(r.W, r.H) / 2;
            play.Down(1, x + half * 0.6, y - half * 0.59, 0);
            Assert.Equal(9000, State(device).Povs[0]);
        }

        [Fact]
        public void AFixedStick_IsAtFullThrowAtItsEdge_AndRestsWhenLetGo()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Stick, 0, TouchControllerControl.StickFixed));
            var r = scene.Rect(0);
            var (x, y) = Middle(scene, 0);
            double half = Math.Min(r.W, r.H) / 2;
            play.Down(1, x, y, 0);
            Assert.InRange(State(device).Axis[0], 32767, 32768);
            play.Move(1, x + half, y, 5);
            Assert.Equal(65535, State(device).Axis[0]);
            Assert.InRange(State(device).Axis[1], 32767, 32768);
            Assert.Equal(1, scene.Looks[0].KnobX, 6);
            play.Move(1, x, y - 3 * half, 10);
            Assert.Equal(0, State(device).Axis[1]);
            play.Up(1, 15);
            Assert.Equal(TouchControllerDevice.AxisMiddle, State(device).Axis[0]);
            Assert.Equal(TouchControllerDevice.AxisMiddle, State(device).Axis[1]);
            Assert.False(scene.Looks[0].Pressed);
        }

        [Fact]
        public void AFloatingStick_PutsItsBaseWhereTheThumbLands_AndTakesItAwayOnLift()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Stick, 3, TouchControllerControl.StickFloating));
            var r = scene.Rect(0);
            double side = Math.Min(r.W, r.H);
            // A quarter in from the left and the top: the base lands there.
            double lx = r.X + (r.W - side) / 2 + side * 0.34, ly = r.Y + (r.H - side) / 2 + side * 0.36;
            play.Down(1, lx, ly, 0);
            var look = scene.Looks[0];
            Assert.True(look.BaseShown);
            Assert.Equal(lx - r.X, look.BaseX, 6);
            Assert.Equal(ly - r.Y, look.BaseY, 6);
            Assert.InRange(State(device).Axis[3], 32767, 32768);
            double reach = side * PadRenderer.BaseShare / 2;
            play.Move(1, lx + reach, ly, 5);
            Assert.Equal(65535, State(device).Axis[3]);
            play.Up(1, 10);
            Assert.False(scene.Looks[0].BaseShown);
            Assert.Equal(TouchControllerDevice.AxisMiddle, State(device).Axis[3]);
        }

        [Fact]
        public void AFloatingStick_TakesTheThumbAnywhereInItsBox()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Stick, 0, TouchControllerControl.StickFloating));
            var r = scene.Rect(0);
            Assert.Equal(0, scene.ControlAt(r.X + 2, r.Y + 2));
            play.Down(1, r.X + 2, r.Y + 2, 0);
            Assert.True(scene.Looks[0].BaseShown);
        }

        [Fact]
        public void AStick_FollowsOneThumb_AndASecondTouchOnItTakesNothing()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Stick, 0, TouchControllerControl.StickFixed));
            var r = scene.Rect(0);
            var (x, y) = Middle(scene, 0);
            double half = Math.Min(r.W, r.H) / 2;
            play.Down(1, x + half, y, 0);
            Assert.False(play.Down(2, x - half, y, 1));
            Assert.Equal(65535, State(device).Axis[0]);
            play.Up(2, 2);
            Assert.Equal(65535, State(device).Axis[0]);
        }

        [Fact]
        public void ASlideTrigger_PullsAsFarAsTheThumbTravels()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Slider, 2, TouchControllerControl.TriggerSlide, w: 0.1, h: 0.4));
            var r = scene.Rect(0);
            // Landing pulls nothing, wherever it lands.
            play.Down(1, r.X + r.W / 2, r.Y + r.H * 0.5, 0);
            Assert.Equal(0, State(device).Axis[2]);
            Assert.True(scene.Looks[0].Pressed);
            play.Move(1, r.X + r.W / 2, r.Y + r.H * 0.25, 3);
            Assert.Equal((int)Math.Round(0.25 * 65535), State(device).Axis[2]);
            Assert.Equal(0.25, scene.Looks[0].Pull, 6);
            // A trigger's height of travel is a full pull, past its top too.
            play.Move(1, r.X + r.W / 2, r.Y - r.H * 0.6, 5);
            Assert.Equal(65535, State(device).Axis[2]);
            play.Move(1, r.X + r.W / 2, r.Bottom, 7);
            Assert.Equal(0, State(device).Axis[2]);
            play.Up(1, 10);
            Assert.Equal(0, State(device).Axis[2]);
        }

        [Fact]
        public void APressTrigger_PullsAllTheWayWhileTouched()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Slider, 5, TouchControllerControl.TriggerPress, w: 0.1, h: 0.4));
            var r = scene.Rect(0);
            Assert.True(play.Down(1, r.X + r.W / 2, r.Bottom - 2, 0));
            Assert.Equal(65535, State(device).Axis[5]);
            Assert.True(scene.Looks[0].Pressed);
            play.Up(1, 5);
            Assert.Equal(0, State(device).Axis[5]);
        }

        [Fact]
        public void TheTouchArea_IsATouchpadOfFiveFingers()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Touch, w: 0.5, h: 0.4));
            var r = scene.Rect(0);
            for (uint f = 0; f < 6; f++) play.Down(10 + f, r.X + r.W * (0.1 + 0.15 * f), r.Y + r.H * 0.5, f);
            var pad = State(device).Touchpads[0];
            for (int f = 0; f < TouchControllerDevice.MaxFingers; f++)
            {
                Assert.True(pad.FingerDown[f]);
                Assert.Equal(0.1 + 0.15 * f, pad.FingerX[f], 3);
                Assert.Equal(0.5, pad.FingerY[f], 3);
            }
            Assert.Equal(5, scene.Looks[0].Fingers.Length);
            // A sixth finger finds no slot; a lifted one frees the lowest.
            play.Up(11, 20);
            Assert.False(State(device).Touchpads[0].FingerDown[1]);
            play.Up(15, 21);
            play.Down(16, r.X + r.W * 0.9, r.Y + r.H * 0.9, 22);
            Assert.True(State(device).Touchpads[0].FingerDown[1]);
            Assert.Equal(0.9, State(device).Touchpads[0].FingerX[1], 3);
            // A finger that drifts past the area stays on it, at its edge.
            play.Move(16, r.Right + 300, r.Y + r.H * 0.9, 23);
            Assert.Equal(1, State(device).Touchpads[0].FingerX[1], 3);
        }

        [Fact]
        public void ADoubleTapOnTheTouchArea_ClicksIt_ForAMoment()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Touch, w: 0.5, h: 0.4));
            var (x, y) = Middle(scene, 0);
            play.Down(1, x, y, 0);
            play.Up(1, 80);
            Assert.False(State(device).Buttons[TouchControllerDevice.TouchpadClick]);
            play.Down(2, x, y, 200);
            play.Up(2, 260);
            Assert.True(State(device).Buttons[TouchControllerDevice.TouchpadClick]);
            Assert.True(State(device).Touchpads[0].Clicked);
            Assert.Equal(260 + TouchPlay.ClickPulseMs, play.NextDeadline);
            play.Tick(260 + TouchPlay.ClickPulseMs - 1);
            Assert.True(State(device).Touchpads[0].Clicked);
            play.Tick(260 + TouchPlay.ClickPulseMs);
            Assert.False(State(device).Touchpads[0].Clicked);
            Assert.False(State(device).Buttons[TouchControllerDevice.TouchpadClick]);
            Assert.Equal(long.MaxValue, play.NextDeadline);
        }

        [Fact]
        public void TwoTapsTooFarApart_OrASwipe_ClickNothing()
        {
            var (play, scene, device) = Make(Lone(TouchControllerControlKinds.Touch, w: 0.5, h: 0.4));
            var (x, y) = Middle(scene, 0);
            play.Down(1, x, y, 0);
            play.Up(1, 50);
            play.Down(2, x, y, 50 + TouchPlay.DoubleTapMs + 50);
            play.Up(2, 50 + TouchPlay.DoubleTapMs + 100);
            Assert.False(State(device).Touchpads[0].Clicked);
            play.Down(3, x, y, 1000);
            play.Move(3, x + 200, y, 1050);
            play.Up(3, 1100);
            Assert.False(State(device).Touchpads[0].Clicked);
        }

        [Fact]
        public void TenFingersAtOnce_EachHoldTheirOwnControl()
        {
            var pad = new TouchControllerPad { Id = "ten", Name = "Ten", Aspect = 16.0 / 9 };
            for (int k = 0; k < 10; k++)
                pad.Controls.Add(new TouchControllerControl { Kind = TouchControllerControlKinds.Button, X = 0.05 + 0.09 * k, Y = 0.5, W = 0.05, H = 0.05, Code = k });
            var (play, scene, device) = Make(pad);
            for (int k = 0; k < 10; k++)
            {
                var (x, y) = Middle(scene, k);
                play.Down((uint)(100 + k), x, y, k);
            }
            Assert.Equal(10, play.ContactCount);
            for (int k = 0; k < 10; k++) Assert.True(State(device).Buttons[k], "button " + k);
            for (int k = 0; k < 10; k++) play.Up((uint)(100 + k), 20 + k);
            Assert.All(Enumerable.Range(0, 10), k => Assert.False(State(device).Buttons[k]));
        }

        [Fact]
        public void ALostPointer_LetsGoOfWhatItHeld()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var (x, y) = Middle(scene, a);
            play.Down(1, x, y, 0);
            play.Lose(1);
            Assert.False(State(device).Buttons[0]);
            Assert.Equal(0, play.ContactCount);
        }

        [Fact]
        public void TwoButtonsOfOneSlot_StayDownWhileEitherIsHeld()
        {
            var pad = new TouchControllerPad { Id = "two", Name = "Two", Aspect = 16.0 / 9 };
            pad.Controls.Add(new TouchControllerControl { Kind = TouchControllerControlKinds.Button, X = 0.1, Y = 0.5, W = 0.08, H = 0.08, Code = 4 });
            pad.Controls.Add(new TouchControllerControl { Kind = TouchControllerControlKinds.Button, X = 0.8, Y = 0.5, W = 0.08, H = 0.08, Code = 4 });
            var (play, scene, device) = Make(pad);
            var (x0, y0) = Middle(scene, 0);
            var (x1, y1) = Middle(scene, 1);
            play.Down(1, x0, y0, 0);
            play.Down(2, x1, y1, 1);
            play.Up(1, 2);
            Assert.True(State(device).Buttons[4]);
            play.Up(2, 3);
            Assert.False(State(device).Buttons[4]);
        }

        [Fact]
        public void Carry_KeepsTheTouches_WhenTheControlsStayPut_AndRefusesWhenTheyMove()
        {
            var pad = Gamepad();
            var (play, scene, device) = Make(pad);
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var (x, y) = Middle(scene, a);
            play.Down(1, x, y, 0);
            var again = TouchControllerRendererTests.SceneOf(pad, Width, Height);
            Assert.True(play.Carry(again));
            Assert.True(again.Looks[a].Pressed);
            Assert.True(State(device).Buttons[0]);
            play.Up(1, 5);
            Assert.False(State(device).Buttons[0]);
            var bigger = TouchControllerRendererTests.SceneOf(pad, Width, Height, 1.5);
            Assert.False(play.Carry(bigger));
        }

        [Fact]
        public void Clear_DropsEveryTouch_AndDrawsEveryControlAtRest()
        {
            var (play, scene, device) = Make(Gamepad());
            int a = Find(scene, TouchControllerControlKinds.Button, 0);
            var (x, y) = Middle(scene, a);
            play.Down(1, x, y, 0);
            play.Clear();
            Assert.Equal(0, play.ContactCount);
            Assert.False(scene.Looks[a].Pressed);
            // The device is the caller's to let go.
            device.ReleaseAll();
            Assert.False(State(device).Buttons[0]);
            // A finger still down needs a new press.
            play.Move(1, x, y, 5);
            Assert.False(State(device).Buttons[0]);
        }
    }
}
