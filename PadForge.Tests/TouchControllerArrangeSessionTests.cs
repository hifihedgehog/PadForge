using System;
using System.Linq;
using PadForge.Common.TouchController;
using PadForge.Services.TouchController;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Arrange's editing rules on the model (#599): a tap picks, a drag
    /// moves, the handle sizes, Grid snaps, a stick and a D-pad stay square,
    /// a button's shape follows its box, the panel's commands, the two
    /// arrangements and the grip. Pointers are fed to the session in the
    /// screen's pixels, the seam the surface's mouse and touch handlers go
    /// through. Nothing here reaches the store or the desktop.
    /// </summary>
    public sealed class TouchControllerArrangeSessionTests
    {
        private const double W = 1920, H = 1080;
        private const int Mouse = -1, Finger = 7;

        private static TouchControllerArrangeSession Open(TouchControllerPad pad = null, double w = W, double h = H, string sticks = "floating", int ways = 4)
            => new(pad ?? TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Mine"), w, h, sticks, ways);

        /// <summary>A pad of one control of a kind, built on a screen held
        /// sideways, at (x, y) with that size, in units of that screen.</summary>
        private static TouchControllerPad One(string kind, double x, double y, double w, double h, string shape = null)
        {
            var board = PadPlacement.Board(16.0 / 9);
            return new TouchControllerPad
            {
                Name = "One",
                Aspect = 16.0 / 9,
                Controls =
                {
                    new TouchControllerControl { Kind = kind, X = x / board.W, Y = y / board.H, W = w / board.W, H = h / board.H, Shape = shape },
                },
            };
        }

        private static (double X, double Y) Middle(PadRect r) => (r.X + r.W / 2, r.Y + r.H / 2);

        private static void Drag(TouchControllerArrangeSession s, int pointer, double x, double y, double dx, double dy, bool touch = false)
        {
            s.Down(pointer, x, y, touch);
            s.Move(pointer, x + dx / 2, y + dy / 2);
            s.Move(pointer, x + dx, y + dy);
            s.Up(pointer);
        }

        private static void Near(double expected, double actual, double within = 1e-6)
            => Assert.True(Math.Abs(expected - actual) <= within, $"expected {expected}, got {actual}");

        [Fact]
        public void ItOpens_WithNothingPicked_GridOn_AndTheScreensOwnArrangement()
        {
            var s = Open();
            Assert.Equal(-1, s.Picked);
            Assert.True(s.Grid);
            Assert.True(s.Shown.Own);
            Assert.Equal(PadPlacement.Sideways, s.Shown.Face);
            Assert.Equal(ArrangeNotice.None, s.Notice);
            Assert.Equal("Mine", s.Name);
            Near(2 * H / 100, s.GridStep);
        }

        [Fact]
        public void ATap_PicksAControl_AndMovesNothing()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            var before = s.RectOf(0);
            var (x, y) = Middle(before);
            s.Down(Mouse, x, y);
            s.Move(Mouse, x + 2, y + 2);
            s.Up(Mouse);
            Assert.Equal(0, s.Picked);
            Assert.Equal(before, s.RectOf(0));
            // A finger rolls further than a mouse before a tap is a drag.
            s.Down(Finger, x, y, touch: true);
            s.Move(Finger, x + 12, y + 12);
            Assert.Equal(ArrangeDrag.Move, s.Drag);
            Assert.False(s.ToolsAside);
            s.Up(Finger);
            Assert.Equal(before, s.RectOf(0));
            // A tap on nothing lets go.
            s.Down(Mouse, 5, H / 2);
            s.Up(Mouse);
            Assert.Equal(-1, s.Picked);
        }

        [Fact]
        public void AMouse_DragsOnlyOutOfWindowsDragRectangle_AFingerPastTwentyPixels()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            s.SetMouseDragDistance(9, 7);
            var (x, y) = Middle(s.RectOf(0));
            s.Down(Mouse, x, y);
            s.Move(Mouse, x + 8, y + 6);
            Assert.False(s.ToolsAside);
            s.Move(Mouse, x + 9, y);
            Assert.True(s.ToolsAside);
            s.Up(Mouse);
            s.Down(Mouse, Middle(s.RectOf(0)).X, Middle(s.RectOf(0)).Y);
            s.Move(Mouse, Middle(s.RectOf(0)).X, Middle(s.RectOf(0)).Y + 7);
            Assert.True(s.ToolsAside);
            s.Up(Mouse);
            // A finger is held to its own 20 pixels, along and down together.
            var (fx, fy) = Middle(s.RectOf(0));
            s.Down(Finger, fx, fy, touch: true);
            s.Move(Finger, fx + 14, fy + 14);
            Assert.False(s.ToolsAside);
            s.Move(Finger, fx + 15, fy + 14);
            Assert.True(s.ToolsAside);
            s.Up(Finger);
            // A distance Windows does not give leaves the default.
            s.SetMouseDragDistance(0, double.NaN);
            const double near = TouchControllerArrangeSession.MouseDragDefault;
            var (dx, dy) = Middle(s.RectOf(0));
            s.Down(Mouse, dx, dy);
            s.Move(Mouse, dx + near - 1, dy + near - 1);
            Assert.False(s.ToolsAside);
            s.Move(Mouse, dx, dy + near);
            Assert.True(s.ToolsAside);
            s.Up(Mouse);
        }

        [Fact]
        public void ACommandThatAddsOrRemovesControls_EndsTheDragInHand()
        {
            foreach (var command in new Action<TouchControllerArrangeSession>[]
                { s => { s.Pick(1); Assert.True(s.Remove()); }, s => Assert.True(s.Add(TouchControllerControlKinds.Button, 2)), s => Assert.True(s.AutoFit()) })
            {
                var s = Open();
                var (x, y) = Middle(s.RectOf(0));
                s.Down(Finger, x, y, touch: true);
                s.Move(Finger, x + 60, y);
                Assert.Equal(ArrangeDrag.Move, s.Drag);
                command(s);
                Assert.Equal(ArrangeDrag.None, s.Drag);
                var after = Enumerable.Range(0, s.Count).Select(s.RectOf).ToArray();
                // The finger's later moves move nothing, and its lift ends
                // nothing.
                s.Move(Finger, x + 200, y + 50);
                s.Up(Finger);
                Assert.Equal(after, Enumerable.Range(0, s.Count).Select(s.RectOf).ToArray());
            }
        }

        [Fact]
        public void ACommandAfterAScreenChangeHeldByADrag_WorksOnTheNewScreen()
        {
            // A drag in hand holds a rotation back. Add ends the drag, takes
            // the rotation and places the pad on the turned screen first, so
            // it leaves the upright arrangement as the starter made it and
            // adds the new control there.
            var s = Open();
            var upright = s.Pad.Controls.Select(w => w.At[PadPlacement.Upright]).ToArray();
            var (x, y) = Middle(s.RectOf(0));
            s.Down(Finger, x, y, touch: true);
            s.Move(Finger, x + 60, y);
            s.ScreenChanged(1080, 1920);
            Assert.Equal(1920.0, s.Width);
            Assert.True(s.Add(TouchControllerControlKinds.Button, 2));
            Assert.Equal(1080.0, s.Width);
            Assert.Equal(PadPlacement.Upright, s.Shown.Face);
            Assert.Equal(upright, s.Pad.Controls.Take(upright.Length).Select(w => w.At[PadPlacement.Upright]).ToArray());
            Assert.True(s.Shown.Own);
            Assert.Equal(s.Count, s.Shown.Rects.Length);
        }

        [Fact]
        public void ADrag_MovesTheControl_ItsMiddleOnTheGridFromTheScreensMiddle()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            var from = s.RectOf(0);
            var (x, y) = Middle(from);
            Drag(s, Mouse, x, y, 137.3, -61.9);
            var r = s.RectOf(0);
            double step = s.GridStep;
            var (mx, my) = Middle(r);
            Near(0, Math.IEEERemainder(mx - W / 2, step), 1e-6);
            Near(0, Math.IEEERemainder(my - H / 2, step), 1e-6);
            Assert.True(Math.Abs(mx - (x + 137.3)) <= step / 2 + 1e-9);
            Assert.Equal(from.W, r.W);
            // Kept as the pad's arrangement for this screen, as shares of it.
            var at = s.Pad.Controls[0].At[PadPlacement.Sideways].Value;
            Near(r.X / W, at.X);
            Near(r.Y / H, at.Y);
        }

        [Fact]
        public void AControlAndItsMirror_StandAlike_OnTheGrid()
        {
            // The grid runs through the middle, so a drag to a place left of
            // the middle and one to the same place right of it land alike,
            // whatever the screen's width (1366 is no number of steps).
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 13, 13), 1366, 768);
            var (x, y) = Middle(s.RectOf(0));
            Drag(s, Mouse, x, y, 300 - x, 0);
            double left = Middle(s.RectOf(0)).X;
            var (x2, y2) = Middle(s.RectOf(0));
            Drag(s, Mouse, x2, y2, (1366 - 300) - x2, 0);
            double right = Middle(s.RectOf(0)).X;
            Near(1366 / 2.0 - left, right - 1366 / 2.0, 1e-6);
        }

        [Fact]
        public void WithoutGrid_AControlFollowsThePointerExactly()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            s.Grid = false;
            var from = s.RectOf(0);
            var (x, y) = Middle(from);
            Drag(s, Finger, x, y, 137.3, -61.9, touch: true);
            Near(from.X + 137.3, s.RectOf(0).X);
            Near(from.Y - 61.9, s.RectOf(0).Y);
        }

        [Fact]
        public void AMovedControl_StaysInsideTheScreen()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            var (x, y) = Middle(s.RectOf(0));
            Drag(s, Mouse, x, y, 5000, 5000);
            var r = s.RectOf(0);
            Near(W - r.W, r.X);
            Near(H - r.H, r.Y);
            Drag(s, Mouse, Middle(r).X, Middle(r).Y, -9000, -9000);
            Near(0, s.RectOf(0).X);
            Near(0, s.RectOf(0).Y);
        }

        [Fact]
        public void TheHandle_SizesFromTheUpperLeft_SnappedToWholeSteps_NeverPastTheScreen()
        {
            var s = Open(One(TouchControllerControlKinds.Slider, 80, 40, 14, 40));
            var from = s.RectOf(0);
            var (hx, hy, _) = s.HandleOf(0);
            Drag(s, Mouse, hx, hy, 51, 23);
            var r = s.RectOf(0);
            Assert.Equal(from.X, r.X);
            Assert.Equal(from.Y, r.Y);
            Near(0, Math.IEEERemainder(r.W, s.GridStep));
            Near(0, Math.IEEERemainder(r.H, s.GridStep));
            Assert.Equal(ArrangeDrag.None, s.Drag);
            var (hx2, hy2, _) = s.HandleOf(0);
            Drag(s, Mouse, hx2, hy2, 9000, 9000);
            Near(W - r.X, s.RectOf(0).W, s.GridStep);
            Assert.True(s.RectOf(0).Right <= W + 1e-9 && s.RectOf(0).Bottom <= H + 1e-9);
        }

        [Fact]
        public void AControl_IsNeverSizedBelowItsLeast()
        {
            var s = Open(One(TouchControllerControlKinds.Slider, 80, 40, 14, 40));
            var (hx, hy, _) = s.HandleOf(0);
            Drag(s, Mouse, hx, hy, -5000, -5000);
            Near(s.LeastSide, s.RectOf(0).W);
            Near(s.LeastSide, s.RectOf(0).H);
            Near(Math.Max(PadPlacement.Smallest * H / 100, 44), s.LeastSide);
            // On a small screen a finger still finds it: 44 pixels.
            var small = Open(One(TouchControllerControlKinds.Slider, 80, 40, 14, 40), 800, 480);
            Near(44, small.LeastSide);
        }

        [Theory]
        [InlineData(TouchControllerControlKinds.Stick)]
        [InlineData(TouchControllerControlKinds.Dpad)]
        public void AStickAndADpad_StayAsWideAsTheyAreTall(string kind)
        {
            var s = Open(One(kind, 60, 40, 34, 34));
            var (hx, hy, _) = s.HandleOf(0);
            Drag(s, Mouse, hx, hy, 97, 12);
            var r = s.RectOf(0);
            Near(r.W, r.H);
            Assert.True(r.W > 34 * H / 100);
        }

        [Fact]
        public void AButtonsShape_FollowsItsBox()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16, TouchControllerControl.ShapeRound));
            var (hx, hy, _) = s.HandleOf(0);
            // Drawn wide, a round button is a pill.
            Drag(s, Mouse, hx, hy, 160, 0);
            Assert.Equal(TouchControllerControl.ShapePill, s.Pad.Controls[0].Choices.Shape);
            Assert.True(s.RectOf(0).W > s.RectOf(0).H * 1.5);
            // Drawn nearly round again, it is round and square.
            var (hx2, hy2, _) = s.HandleOf(0);
            Drag(s, Mouse, hx2, hy2, -(s.RectOf(0).W - s.RectOf(0).H) + 4, 0);
            Assert.Equal(TouchControllerControl.ShapeRound, s.Pad.Controls[0].Choices.Shape);
            Near(s.RectOf(0).W, s.RectOf(0).H);
        }

        [Fact]
        public void AButtonMadeRound_IsSquareInTheOtherArrangementToo()
        {
            var s = Open();
            // A shoulder is a pill in both of the starter's arrangements.
            int lb = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Button && w.Code == 4);
            var up = s.Pad.Controls[lb].At[PadPlacement.Upright].Value;
            var board = PadPlacement.Board(s.Pad.Faces[PadPlacement.Upright]);
            Assert.False(PadPlacement.NearSquare(up.W * board.W, up.H * board.H));
            s.Pick(lb);
            Assert.True(s.SetShape(TouchControllerControl.ShapeRound));
            var round = s.Pad.Controls[lb].At[PadPlacement.Upright].Value;
            Near(round.W * board.W, round.H * board.H, 1e-9);
            // Around its middle there.
            Near(up.X * board.W + up.W * board.W / 2, round.X * board.W + round.W * board.W / 2, 1e-9);
            Near(up.Y * board.H + up.H * board.H / 2, round.Y * board.H + round.H * board.H / 2, 1e-9);
            // A pill again keeps that square box: a pill is drawn as wide as
            // its box, and this screen's box is the one made wide.
            Assert.True(s.SetShape(TouchControllerControl.ShapePill));
            Assert.Equal(round, s.Pad.Controls[lb].At[PadPlacement.Upright].Value);
        }

        [Fact]
        public void TheHandle_ComesBeforeTheControlUnderIt_AndThePickedOnesFirst()
        {
            // Two buttons whose corners meet: the handle of the lower right
            // corner of the first lies on the second.
            var board = PadPlacement.Board(16.0 / 9);
            var pad = new TouchControllerPad
            {
                Name = "Two",
                Aspect = 16.0 / 9,
                Controls =
                {
                    new TouchControllerControl { Kind = TouchControllerControlKinds.Button, X = 60 / board.W, Y = 40 / board.H, W = 16 / board.W, H = 16 / board.H },
                    new TouchControllerControl { Kind = TouchControllerControlKinds.Button, X = 76 / board.W, Y = 56 / board.H, W = 16 / board.W, H = 16 / board.H },
                },
            };
            var s = Open(pad);
            var (hx, hy, _) = s.HandleOf(0);
            Assert.Equal(0, s.HandleAt(hx, hy));
            Assert.Equal(1, s.ControlAt(hx + 3, hy + 3));
            s.Down(Mouse, hx, hy);
            Assert.Equal(ArrangeDrag.Resize, s.Drag);
            Assert.Equal(0, s.Picked);
            s.Up(Mouse);
        }

        [Fact]
        public void ASecondPointer_WaitsForTheFirst_AndALostOneEndsTheDrag()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 80, 40, 16, 16));
            var from = s.RectOf(0);
            var (x, y) = Middle(from);
            s.Down(Finger, x, y, touch: true);
            s.Down(Mouse, 5, 5);
            Assert.Equal(0, s.Picked);
            s.Move(Mouse, 600, 600);
            Assert.Equal(from, s.RectOf(0));
            s.Move(Finger, x + 200, y);
            Assert.True(s.ToolsAside);
            s.Lost(Finger);
            Assert.False(s.ToolsAside);
            var moved = s.RectOf(0);
            s.Move(Finger, x + 400, y);
            Assert.Equal(moved, s.RectOf(0));
        }

        [Fact]
        public void Add_PutsTheKindsChoicesOn_AndPicksTheNewControl()
        {
            var s = Open(sticks: "floating", ways: 4);
            int n = s.Count;
            Assert.True(s.Add(TouchControllerControlKinds.Button, 11));
            Assert.Equal(n, s.Picked);
            var b = s.Pad.Controls[n];
            Assert.Equal(11, b.Code);
            Assert.Equal(TouchControllerControl.ShapeRound, b.Choices.Shape);
            Near(s.RectOf(n).W, s.RectOf(n).H);
            Assert.True(s.Add(TouchControllerControlKinds.Stick, 3));
            Assert.Equal(TouchControllerControl.StickFloating, s.Pad.Controls[n + 1].Choices.StickMode);
            Assert.True(s.Add(TouchControllerControlKinds.Dpad, 0));
            Assert.Equal(4, s.Pad.Controls[n + 2].Choices.DpadWays);
            Assert.True(s.Add(TouchControllerControlKinds.Slider, 5));
            Assert.Equal(TouchControllerControl.TriggerSlide, s.Pad.Controls[n + 3].Choices.TriggerStyle);
            Assert.True(s.Add(TouchControllerControlKinds.Touch, 0));
            Assert.Equal(TouchControllerControlKinds.Touch, s.Pad.Controls[n + 4].Kind);
            Assert.False(s.Add("nonsense", 0));
            // The starter keeps an arrangement for each way of holding the
            // screen, and a new control has a place in both.
            foreach (var wd in s.Pad.Controls.Skip(n)) Assert.True(wd.At[0] != null && wd.At[1] != null);
            // New Sticks fixed: a stick plays as fixed.
            var f = Open(sticks: "fixed", ways: 8);
            f.Add(TouchControllerControlKinds.Stick, 0);
            Assert.Equal(TouchControllerControl.StickFixed, f.Pad.Controls[^1].Choices.StickMode);
            f.Add(TouchControllerControlKinds.Dpad, 0);
            Assert.Equal(8, f.Pad.Controls[^1].Choices.DpadWays);
            // The first new button lands on no control already there.
            var r = s.RectOf(n);
            for (int i = 0; i < n; i++)
            {
                var q = s.RectOf(i);
                Assert.False(PadPlacement.Apart(r.X, r.W, q.X, q.W) < 0 && PadPlacement.Apart(r.Y, r.H, q.Y, q.H) < 0, "the new control lies on control " + i);
            }
        }

        [Fact]
        public void APad_HoldsSixtyFourControlsAtMost()
        {
            var s = Open(One(TouchControllerControlKinds.Button, 10, 10, 8, 8), 3840, 2160);
            while (s.Count < TouchControllerArrangeSession.MostControls) Assert.True(s.Add(TouchControllerControlKinds.Button, 0));
            Assert.False(s.CanAdd);
            Assert.False(s.Add(TouchControllerControlKinds.Button, 1));
            Assert.Equal(ArrangeNotice.Full, s.Notice);
            Assert.Equal(TouchControllerArrangeSession.MostControls, s.Count);
        }

        [Fact]
        public void Remove_TakesThePickedControlOff_FromBothArrangements()
        {
            var s = Open();
            Assert.False(s.Remove());
            int n = s.Count;
            var second = s.Pad.Controls[1];
            s.Pick(0);
            Assert.True(s.CanRemove);
            Assert.True(s.Remove());
            Assert.Equal(n - 1, s.Count);
            Assert.Equal(-1, s.Picked);
            Assert.Same(second, s.Pad.Controls[0]);
            Assert.Equal(n - 1, s.Result().Controls.Count);
            Assert.All(s.Result().Controls, w => Assert.True(w.HasSecond));
        }

        [Fact]
        public void TheName_IsTyped_AndAnEmptyOneKeepsThePadsName()
        {
            var s = Open();
            s.Name = "  Drift  ";
            Assert.Equal("Drift", s.Result().Name);
            s.Name = "   ";
            Assert.Equal("Mine", s.Result().Name);
        }

        [Fact]
        public void APadBuiltForTheOtherWay_IsFitted_UntilTheFirstEditMakesThisScreensArrangement()
        {
            // A pad with only a screen held upright, arranged on one held
            // sideways.
            var pad = TouchControllerStarters.Make(TouchControllerStarter.Racing, "Up");
            pad.Aspect = pad.Aspect2;
            pad.Aspect2 = 0;
            foreach (var w in pad.Controls)
            {
                (w.X, w.Y, w.W, w.H) = (w.X2, w.Y2, w.W2, w.H2);
                w.HasSecond = false;
            }
            var s = Open(pad);
            Assert.False(s.Shown.Own);
            Assert.Equal(ArrangeNotice.Fitted, s.Notice);
            Assert.False(s.CanAutoFit);
            var drawn = Enumerable.Range(0, s.Count).Select(s.RectOf).ToArray();
            var (x, y) = Middle(drawn[0]);
            Drag(s, Mouse, x, y, 100, 0);
            Assert.True(s.Shown.Own);
            Assert.Equal(ArrangeNotice.None, s.Notice);
            Assert.Equal(PadPlacement.Sideways, s.Shown.Face);
            Assert.NotEqual(0.0, s.Pad.Faces[PadPlacement.Upright]);
            // Every other control stays where it was drawn.
            // Placement lets a fitted control lie a hundredth of a pixel
            // past the edge, and the arrangement made here keeps it inside.
            for (int i = 1; i < s.Count; i++)
            {
                Near(drawn[i].X, s.RectOf(i).X, 0.02);
                Near(drawn[i].Y, s.RectOf(i).Y, 0.02);
                Near(drawn[i].W, s.RectOf(i).W, 0.02);
            }
            // Now it has both, and Auto-fit gives this one up again.
            Assert.True(s.CanAutoFit);
            Assert.True(s.AutoFit());
            Assert.False(s.Shown.Own);
            Assert.Equal(0.0, s.Pad.Faces[PadPlacement.Sideways]);
            var written = s.Result();
            Assert.True(written.Aspect < 1);
            Assert.Equal(0.0, written.Aspect2);
        }

        [Fact]
        public void TheWayTheScreenIsHeld_PicksTheArrangementEdited()
        {
            var s = Open();
            var sidewaysBefore = s.Pad.Controls.Select(w => w.At[PadPlacement.Sideways]).ToArray();
            s.ScreenChanged(1080, 1920);
            Assert.Equal(PadPlacement.Upright, s.Shown.Face);
            Assert.True(s.Shown.Own);
            var (x, y) = Middle(s.RectOf(0));
            Drag(s, Mouse, x, y, 0, 120);
            Assert.Equal(sidewaysBefore, s.Pad.Controls.Select(w => w.At[PadPlacement.Sideways]).ToArray());
            Near(s.RectOf(0).Y / 1920, s.Pad.Controls[0].At[PadPlacement.Upright].Value.Y);
        }

        [Fact]
        public void AScreenChangedDuringADrag_IsTakenWhenTheDragEnds()
        {
            var s = Open();
            var (x, y) = Middle(s.RectOf(0));
            s.Down(Mouse, x, y);
            s.Move(Mouse, x + 40, y);
            s.ScreenChanged(1080, 1920);
            Assert.Equal(PadPlacement.Sideways, s.Shown.Face);
            s.Up(Mouse);
            Assert.Equal(PadPlacement.Upright, s.Shown.Face);
            Assert.Equal(1080.0, s.Width);
        }

        [Fact]
        public void TheGrip_StartsAtTheTopsMiddle_Moves_AndIsSavedWithThePad()
        {
            var s = Open();
            var g = s.GripRect;
            Near(W / 2, g.X + g.W / 2);
            Near(H / 100, g.Y);
            Assert.Null(s.Result().Grip);
            Drag(s, Finger, g.X + g.W / 2, g.Y + g.H / 2, -500, 300, touch: true);
            var moved = s.GripRect;
            Assert.True(moved.X < g.X - 400 && moved.Y > g.Y + 200);
            Assert.Equal(-1, s.Picked);
            var written = s.Result();
            Assert.True(written.Grip.HasFirst);
            Near((moved.X + moved.W / 2) / W, written.Grip.X);
            Assert.False(written.Grip.HasSecond);
            // It cannot be removed: Remove takes controls only.
            Assert.False(s.Remove());
            // Kept on the screen.
            Drag(s, Mouse, moved.X + 2, moved.Y + 2, -9000, -9000);
            Near(0, s.GripRect.X);
            Near(0, s.GripRect.Y);
        }

        [Fact]
        public void AGripMovedOnAScreenThePadHasNoArrangementFor_TakesTheScreenFirst()
        {
            var pad = TouchControllerStarters.Make(TouchControllerStarter.TouchArea, "Up");
            pad.Aspect = pad.Aspect2;
            pad.Aspect2 = 0;
            foreach (var w in pad.Controls) { (w.X, w.Y, w.W, w.H) = (w.X2, w.Y2, w.W2, w.H2); w.HasSecond = false; }
            var s = Open(pad);
            Assert.False(s.Shown.Own);
            var g = s.GripRect;
            Drag(s, Mouse, g.X + g.W / 2, g.Y + g.H / 2, 300, 200);
            Assert.True(s.Shown.Own);
            var written = s.Result();
            // Sideways is the first arrangement the pad keeps now, the grip's
            // place with it.
            Assert.True(written.Aspect >= 1);
            Assert.True(written.Grip.HasFirst);
            Near((s.GripRect.X + s.GripRect.W / 2) / W, written.Grip.X);
            var again = PadPlacement.Read(written);
            Assert.NotNull(again.Grip[PadPlacement.Sideways]);
        }

        [Fact]
        public void TheGrip_GoesWithTheFirstEdit_WhereItIsDrawn()
        {
            // A pad with only an upright arrangement, its grip placed there,
            // arranged on a screen held sideways: the grip is drawn at its
            // upright place, and the first edit keeps it there.
            var pad = TouchControllerStarters.Make(TouchControllerStarter.Racing, "G");
            pad.Aspect = pad.Aspect2;
            pad.Aspect2 = 0;
            foreach (var w in pad.Controls) { (w.X, w.Y, w.W, w.H) = (w.X2, w.Y2, w.W2, w.H2); w.HasSecond = false; }
            pad.Grip = new TouchControllerGrip { HasFirst = true, X = 0.8, Y = 0.3 };
            var s = Open(pad);
            Assert.False(s.Shown.Own);
            Assert.Null(s.Pad.Grip[PadPlacement.Sideways]);
            var drawn = s.GripRect;
            Near(0.8, (drawn.X + drawn.W / 2) / W);
            var (x, y) = Middle(s.RectOf(0));
            Drag(s, Mouse, x, y, 30, 0);
            Assert.True(s.Shown.Own);
            Assert.Equal(drawn, s.GripRect);
            Assert.NotNull(s.Pad.Grip[PadPlacement.Sideways]);
            var written = s.Result();
            Assert.True(written.Grip.HasFirst && written.Grip.HasSecond);
            Near(0.8, written.Grip.X);
            Near(0.8, written.Grip.X2);
        }

        [Fact]
        public void TheChoices_OfThePickedControl()
        {
            var s = Open();
            int stick = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Stick);
            int dpad = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Dpad);
            int trigger = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Slider);
            int button = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Button && w.Code == 0);
            s.Pick(stick);
            Assert.True(s.SetStickMode(TouchControllerControl.StickFloating));
            Assert.False(s.SetDpadWays(4));
            Assert.Equal(TouchControllerControl.StickFloating, s.Result().Controls[stick].StickMode);
            s.Pick(dpad);
            Assert.True(s.SetDpadWays(4));
            Assert.Equal(4, s.Result().Controls[dpad].DpadWays);
            s.Pick(trigger);
            Assert.True(s.SetTriggerStyle(TouchControllerControl.TriggerPress));
            Assert.Equal(TouchControllerControl.TriggerPress, s.Result().Controls[trigger].TriggerStyle);
            s.Pick(button);
            var round = s.RectOf(button);
            Assert.True(s.SetShape(TouchControllerControl.ShapePill));
            Assert.True(s.RectOf(button).W >= 2 * round.H - 1e-9);
            Near(round.X + round.W / 2, s.RectOf(button).X + s.RectOf(button).W / 2);
            Assert.True(s.SetShape(TouchControllerControl.ShapeRound));
            Near(s.RectOf(button).W, s.RectOf(button).H);
            Assert.Equal(TouchControllerControl.ShapeRound, s.Result().Controls[button].Shape);
            // The label box keeps a space typed at its end, and Done keeps
            // the label as the store does.
            Assert.True(s.SetLabel("Jump "));
            Assert.Equal("Jump ", s.PickedControl.Label);
            Assert.Equal("Jump", s.Result().Controls[button].Label);
            string longest = "Jump and Run Fast, then Slide Under the Gate";
            Assert.True(s.SetLabel(longest));
            Assert.Equal(TouchControllerPadRules.LabelOf(longest), s.Result().Controls[button].Label);
            Assert.Equal("Jump and Run Fast, then Slide Under the", s.Result().Controls[button].Label);
        }

        [Fact]
        public void TheKeyboard_MovesAndSizesThePickedControl_AndPicksTheNext()
        {
            var s = Open(One(TouchControllerControlKinds.Slider, 80, 40, 14, 40));
            Assert.False(s.Nudge(1, 0, size: false));
            s.PickStep(1);
            Assert.Equal(0, s.Picked);
            var from = s.RectOf(0);
            Assert.True(s.Nudge(1, 0, size: false));
            Assert.True(s.RectOf(0).X > from.X);
            Assert.True(Math.Abs(s.RectOf(0).X - from.X - s.GridStep) <= s.GridStep / 2 + 1e-9);
            var moved = s.RectOf(0);
            Assert.True(s.Nudge(0, 2, size: true));
            Assert.Equal(moved.X, s.RectOf(0).X);
            Assert.True(s.RectOf(0).H > moved.H);
        }

        [Fact]
        public void TheFirstEditOnAScreenOfAnotherShape_MovesNoOtherControl()
        {
            // The starter was made for 16:9, and this screen is 16:10. The
            // first edit makes the pad as drawn here this screen's own
            // arrangement, so every other control stays where it was drawn,
            // at its own size: Arrange draws the pad at its own size,
            // whatever the Size setting does in play, so no size is stored
            // twice.
            var s = Open(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "S"), 1920, 1200);
            var before = Enumerable.Range(0, s.Count).Select(s.RectOf).ToArray();
            Near(1200 / 100.0, s.Shown.Scale, 1e-9);
            var (x, y) = Middle(s.RectOf(3));
            Drag(s, Mouse, x, y, 60, 0);
            Near(1920.0 / 1200, s.Pad.Faces[PadPlacement.Sideways], 1e-9);
            for (int i = 0; i < before.Length; i++)
            {
                if (i == 3) continue;
                Near(before[i].X, s.RectOf(i).X, 1e-6);
                Near(before[i].Y, s.RectOf(i).Y, 1e-6);
                Near(before[i].W, s.RectOf(i).W, 1e-6);
                Near(before[i].H, s.RectOf(i).H, 1e-6);
                Near(before[i].X / 1920, s.Pad.Controls[i].At[PadPlacement.Sideways].Value.X, 1e-9);
            }
        }

        [Fact]
        public void TheScene_IsThePadAsDrawnNow_WithTheLabelsGiven()
        {
            var s = Open();
            var labels = Enumerable.Range(0, s.Count).Select(i => "L" + i).ToArray();
            var scene = s.Scene(labels);
            Assert.Equal(s.Count, scene.Count);
            for (int i = 0; i < s.Count; i++)
            {
                Assert.Equal(s.RectOf(i), scene.Rect(i));
                Assert.Equal("L" + i, scene.Labels[i]);
            }
            Assert.Equal(s.Shown.Scale, scene.Placement.Scale);
        }
    }
}
