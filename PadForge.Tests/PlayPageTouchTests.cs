namespace PadForge.Tests
{
    /// <summary>
    /// What fingers do on the picture of Remote Play's page,
    /// js/play_input.js with the touchpad it hands them to: one finger
    /// touches the PC, two zoom the picture on the phone, and nothing stays
    /// down when the page is left.
    /// </summary>
    public class PlayPageTouchTests
    {
        /// <summary>A stage of the given size at the given place of the page,
        /// with a video of 1600 by 900 on it.</summary>
        private static PageScript Stage(int width = 800, int height = 450, int top = 0, int left = 0) => new PageScript("play_touchpad.js", "play_input.js").Run($$"""
            var stage = document.body.appendChild(new Node({ left: {{left}}, top: {{top}}, width: {{width}}, height: {{height}} }));
            var video = stage.appendChild(new Node()), plays = true, fills = false, counts = true, touchpad = false, missed = false, vain = 0;
            video.videoWidth = 1600; video.videoHeight = 900;
            var input = PlayInput(stage, video, {
                plays: function () { return plays; }, fills: function () { return fills; }, counts: function () { return counts; },
                touchpad: function () { return touchpad; },
                missed: function () { return missed; }, vain: function () { vain++; }, say: function (m) { said.push(m); }
            });
            // Where the video element's own picture ends up on the stage.
            function shown() {
                var t = /translate\((.*)px, (.*)px\) scale\((.*)\)/.exec(video.style.transform) || [0, 0, 0, 1];
                var whole = Math.min(stage.clientWidth / 1600, stage.clientHeight / 900), s = +t[3];
                return [+t[1] + (stage.clientWidth - 1600 * whole) / 2 * s, +t[2] + (stage.clientHeight - 900 * whole) / 2 * s,
                    1600 * whole * s, 900 * whole * s].map(Math.round);
            }
            """);

        private const string HoldOnly = """[{"type":"hold"}]""";

        private static string Said(PageScript page) => page.Json("news()");

        private static string At(int phase, int x, int y) => $$"""[{"type":"touch","at":[[0,{{phase}},{{x}},{{y}}]]}]""";

        // ─────────────────────────────────────────────
        //  One finger
        // ─────────────────────────────────────────────

        /// <summary>The PC is touched where the finger is in the picture. While
        /// it rests the page says four times a second that it is still down.
        /// Afterward it says nothing.</summary>
        [Fact]
        public void AFinger_TouchesThePc()
        {
            var page = Stage();
            Assert.True(page.Is("touch(stage, 'touchstart', [[7, 400, 225]]).defaultPrevented"));
            Assert.Equal(At(0, 32768, 32768), Said(page));
            page.Run("advance(240)");
            Assert.Equal("[]", Said(page));
            page.Run("advance(20)");
            Assert.Equal(HoldOnly, Said(page));
            Assert.True(page.Is("touch(stage, 'touchmove', [[7, 200, 45]]).defaultPrevented"));
            Assert.Equal(At(1, 16384, 6554), Said(page));
            page.Run("touch(stage, 'touchend', [[7, 200, 45]])");
            Assert.Equal(At(2, 16384, 6554), Said(page));
            page.Run("advance(5000)");
            Assert.Equal("[]", Said(page));

            // The phone takes the finger away, as for a call.
            page.Run("touch(stage, 'touchstart', [[8, 0, 0]]); news(); touch(stage, 'touchcancel', [[8, 0, 0]])");
            Assert.Equal(At(3, 0, 0), Said(page));
        }

        /// <summary>A phone held upright has the picture in a part of the
        /// screen, with black above and under it. The corners of the PC's
        /// screen are easy to miss, so a finger right beside the picture
        /// touches its edge. One further off, or on the page's card, touches
        /// nothing.</summary>
        [Fact]
        public void BesideThePicture_ItsEdgeIsTouched()
        {
            // The picture is 400 by 225, from 137.5 down.
            var page = Stage(400, 275, top: 112, left: 30);
            page.Run("touch(stage, 'touchstart', [[1, 30, 130]])");
            Assert.Equal(At(0, 0, 0), Said(page));
            page.Run("touch(stage, 'touchmove', [[1, 429, 700]]); touch(stage, 'touchend', [[1, 429, 700]])");
            Assert.Equal("[[0,1,65371,65535]]", page.Json("said[0].at"));
            Assert.Equal("[[0,2,65371,65535]]", page.Json("said[1].at"));

            page.Run("news(); touch(stage, 'touchstart', [[2, 230, 120]]); touch(stage, 'touchmove', [[2, 230, 250]]); touch(stage, 'touchend', [[2, 230, 250]])");
            Assert.Equal("[]", Said(page));
            Assert.Equal(0, page.Number("vain"));
            Assert.False(page.Is("plays = false; touch(stage, 'touchstart', [[3, 230, 250]]).defaultPrevented"));
            Assert.Equal("[]", Said(page));
        }

        /// <summary>With Fill Screen on, what does not fit is cut off, and a
        /// finger touches what it sees.</summary>
        [Fact]
        public void AFilledScreen_IsTouchedWhereItIsSeen()
        {
            var page = Stage(900, 450).Run("fills = true; input.fit()");
            // 900 by 506, with 28 cut off above and below.
            Assert.Equal("[0,-28,900,506]", page.Json("shown()"));
            page.Run("touch(stage, 'touchstart', [[1, 450, 0]])");
            Assert.Equal(At(0, 32768, 3641), Said(page));
            page.Run("touch(stage, 'touchmove', [[1, 450, 225]])");
            Assert.Equal(At(1, 32768, 32768), Said(page));
        }

        /// <summary>A thumb that misses a control of the pad does not click on
        /// the PC, and is none of the two fingers that zoom.</summary>
        [Fact]
        public void AFingerForThePad_IsNone()
        {
            var page = Stage().Run("missed = true; touch(stage, 'touchstart', [[1, 60, 60]]); touch(stage, 'touchmove', [[1, 90, 60]])");
            page.Run("missed = false; touch(stage, 'touchstart', [[2, 400, 225]])");
            Assert.Equal(At(0, 32768, 32768), Said(page));
            page.Run("touch(stage, 'touchend', [[1, 90, 60]])");
            Assert.Equal("[]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  Two fingers
        // ─────────────────────────────────────────────

        /// <summary>A second finger takes back what the first one did on the
        /// PC. The two zoom the picture around the place between them, and move
        /// it. Nothing goes over until all of them are up. The next tap touches
        /// what is under it then.</summary>
        [Fact]
        public void TwoFingers_ZoomThePictureHere()
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[1, 300, 100]])");
            Assert.Equal(At(0, 24576, 14563), Said(page));
            page.Run("touch(stage, 'touchstart', [[2, 500, 100]])");
            Assert.Equal(At(3, 24576, 14563), Said(page));
            // Twice as far apart, around the same place.
            page.Run("touch(stage, 'touchmove', [[1, 200, 100], [2, 600, 100]])");
            Assert.Equal("[-400,-100,1600,900]", page.Json("shown()"));
            // Both move left and up by 100.
            page.Run("touch(stage, 'touchmove', [[1, 100, 0], [2, 500, 0]])");
            Assert.Equal("[-500,-200,1600,900]", page.Json("shown()"));
            page.Run("touch(stage, 'touchend', [[1, 100, 0]]); touch(stage, 'touchmove', [[2, 300, 200]]); advance(1000)");
            Assert.Equal("[-500,-200,1600,900]", page.Json("shown()"));
            // A third one before the second is up counts for nothing either.
            page.Run("touch(stage, 'touchstart', [[3, 700, 400]]); touch(stage, 'touchend', [[3, 700, 400]]); touch(stage, 'touchend', [[2, 300, 200]])");
            Assert.Equal("[]", Said(page));
            Assert.Equal(0, page.Number("vain"));

            page.Run("touch(stage, 'touchstart', [[4, 300, 250]])");
            Assert.Equal(At(0, 32768, 32768), Said(page));
        }

        /// <summary>The zoom goes from none to five times. The picture's edge
        /// stays at the screen's edge. One that is left with hardly any zoom has
        /// none, and "whole" takes it away.</summary>
        [Fact]
        public void TheZoom_HasItsLimits()
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[1, 380, 225]]); touch(stage, 'touchstart', [[2, 420, 225]]); news()");
            page.Run("touch(stage, 'touchmove', [[1, 0, 225], [2, 800, 225]])");
            Assert.Equal("[-1600,-900,4000,2250]", page.Json("shown()"));
            page.Run("touch(stage, 'touchmove', [[1, 2400, 1400], [2, 3200, 1400]])");
            Assert.Equal("[0,0,4000,2250]", page.Json("shown()"));
            page.Run("touch(stage, 'touchmove', [[1, 380, 225], [2, 423, 225]])");
            Assert.NotEqual("[0,0,800,450]", page.Json("shown()"));
            page.Run("touch(stage, 'touchend', [[2, 423, 225]]); touch(stage, 'touchend', [[1, 380, 225]])");
            Assert.Equal("[0,0,800,450]", page.Json("shown()"));
            Assert.Equal("", page.Text("video.style.transform"));

            page.Run("touch(stage, 'touchstart', [[3, 380, 225]]); touch(stage, 'touchstart', [[4, 420, 225]]); touch(stage, 'touchmove', [[3, 300, 225], [4, 500, 225]])");
            page.Run("touch(stage, 'touchend', [[3, 300, 225]]); touch(stage, 'touchend', [[4, 500, 225]])");
            Assert.Equal("[4000,2250]", page.Json("shown().slice(2)"));
            Assert.Equal("[0,0,800,450]", page.Run("input.whole()").Json("shown()"));

            // With Fill Screen on the middle is back, too. Two fingers can also start at one place.
            page = Stage(400, 450).Run("fills = true; touch(stage, 'touchstart', [[1, 0, 225]]); touch(stage, 'touchstart', [[2, 0, 225]]); touch(stage, 'touchmove', [[2, 3, 225]])");
            Assert.Equal("[-598,-450,2400,1350]", page.Json("shown()"));
            Assert.Equal("[-200,0,800,450]", page.Run("input.whole()").Json("shown()"));
        }

        /// <summary>A third finger that comes and goes does not end the zoom of
        /// the other two.</summary>
        [Fact]
        public void AThirdFinger_LeavesTheZoomAlone()
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[1, 300, 100]]); touch(stage, 'touchstart', [[2, 500, 100]]); touch(stage, 'touchstart', [[3, 700, 400]])");
            page.Run("touch(stage, 'touchend', [[3, 700, 400]]); touch(stage, 'touchmove', [[1, 200, 100], [2, 600, 100]])");
            Assert.Equal("[-400,-100,1600,900]", page.Json("shown()"));
        }

        /// <summary>Before the picture has a size, and while the page has none,
        /// nothing is moved.</summary>
        [Fact]
        public void WithoutASize_NothingMoves()
        {
            Assert.Equal("[0,0,800,450]", Stage().Run("video.videoWidth = video.videoHeight = 0; input.fit()").Json("shown()"));
            Assert.True(Stage(0, 0).Run("fills = true; input.fit(); input.whole()").Is("!video.style.transform"));
        }

        // ─────────────────────────────────────────────
        //  What counts
        // ─────────────────────────────────────────────

        /// <summary>A device that may not control the PC still zooms. A tap
        /// says why nothing happens. A long press and two fingers want
        /// something else.</summary>
        [Fact]
        public void WithoutTheRight_ATapSaysWhy()
        {
            var page = Stage().Run("counts = false; touch(stage, 'touchstart', [[1, 400, 225]]); advance(100); touch(stage, 'touchend', [[1, 400, 225]])");
            Assert.Equal(1, page.Number("vain"));
            page.Run("touch(stage, 'touchstart', [[1, 400, 225]]); advance(600); touch(stage, 'touchend', [[1, 400, 225]])");
            page.Run("touch(stage, 'touchstart', [[1, 300, 225]]); touch(stage, 'touchstart', [[2, 500, 225]]); touch(stage, 'touchmove', [[1, 200, 225], [2, 600, 225]])");
            page.Run("touch(stage, 'touchend', [[1, 200, 225]]); touch(stage, 'touchend', [[2, 600, 225]])");
            // Nor does a finger the browser takes away.
            page.Run("touch(stage, 'touchstart', [[1, 400, 225]]); touch(stage, 'touchcancel', [[1, 400, 225]])");
            Assert.Equal(1, page.Number("vain"));
            Assert.Equal("[-400,-225,1600,900]", page.Json("shown()"));
            Assert.Equal("[]", Said(page));
        }

        /// <summary>The menu opens, the page is hidden, or the picture stops
        /// while a finger is down. The PC lets go at once and hears nothing more
        /// of that finger. A page without a finger down says nothing.</summary>
        [Fact]
        public void LettingGo_EndsTheFinger()
        {
            var page = Stage().Run("input.letGo()");
            Assert.Equal("[]", Said(page));
            page.Run("touch(stage, 'touchstart', [[1, 400, 225]]); news(); input.letGo(); input.letGo()");
            Assert.Equal("""[{"type":"letGo"}]""", Said(page));
            page.Run("touch(stage, 'touchmove', [[1, 420, 225]]); advance(2000); touch(stage, 'touchend', [[1, 420, 225]])");
            Assert.Equal("[]", Said(page));
            page.Run("touch(stage, 'touchstart', [[2, 400, 225]])");
            Assert.Equal(At(0, 32768, 32768), Said(page));
        }

        /// <summary>Some browsers never say that a finger is gone, as when the
        /// page was hidden meanwhile. The next touch shows that it is, and
        /// counts.</summary>
        [Fact]
        public void AFingerTheBrowserLost_IsForgotten()
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[1, 200, 225]]); news(); fingers = []; touch(stage, 'touchstart', [[2, 400, 225]])");
            Assert.Equal("""[{"type":"touch","at":[[0,3,16384,32768]]},{"type":"touch","at":[[0,0,32768,32768]]}]""", Said(page));
        }

        /// <summary>Chrome gives the next finger the number of one it lost. The
        /// new one counts, and nothing goes on for the old one.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFingerWithALostOnesNumber_IsANewOne(bool letGo)
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[0, 200, 225]]); news(); fingers = []");
            string lost = At(3, 16384, 32768);
            if (letGo)
            {
                page.Run("input.letGo()");
                lost = """[{"type":"letGo"}]""";
            }
            page.Run("touch(stage, 'touchstart', [[0, 400, 225]])");
            Assert.Equal(lost[..^1] + "," + At(0, 32768, 32768)[1..], Said(page));
            page.Run("advance(260); touch(stage, 'touchend', [[0, 400, 225]])");
            Assert.Equal(HoldOnly[..^1] + "," + At(2, 32768, 32768)[1..], Said(page));
            page.Run("advance(5000)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>A phone held sideways has black at both ends of the
        /// picture, where the thumbs hold it. One that rests there is no second
        /// finger, whether it came first or last. Two that land together are
        /// two, wherever they are.</summary>
        [Fact]
        public void AThumbThatHoldsThePhone_IsNoSecondFinger()
        {
            // The picture is 604 by 340, from 124 on.
            var page = Stage(852, 340).Run("touch(stage, 'touchstart', [[1, 40, 200]]); advance(1000)");
            for (int tap = 0; tap < 2; tap++)
            {
                page.Run("touch(stage, 'touchstart', [[2, 426, 170]]); touch(stage, 'touchmove', [[1, 42, 201]]); touch(stage, 'touchend', [[2, 426, 170]])");
                Assert.Equal(At(0, 32768, 32768)[..^1] + "," + At(2, 32768, 32768)[1..], Said(page));
            }
            // The other thumb comes to rest while a finger drags.
            page.Run("touch(stage, 'touchend', [[1, 42, 201]]); touch(stage, 'touchstart', [[2, 426, 170]]); advance(400); news()");
            page.Run("touch(stage, 'touchstart', [[3, 830, 170]]); touch(stage, 'touchmove', [[2, 426, 0]])");
            Assert.Equal(At(1, 32768, 0), Said(page));
            page.Run("touch(stage, 'touchend', [[2, 426, 0]]); touch(stage, 'touchend', [[3, 830, 170]]); news()");
            Assert.Equal("[604,340]", page.Json("shown().slice(2)"));

            page.Run("touch(stage, 'touchstart', [[1, 40, 170]]); advance(200); touch(stage, 'touchstart', [[2, 240, 170]]); touch(stage, 'touchmove', [[2, 440, 170]])");
            Assert.Equal("[]", Said(page));
            Assert.Equal("[1209,680]", page.Json("shown().slice(2)"));
        }

        /// <summary>Windows can take a finger away from a browser that goes on
        /// listing it, as when it turns into a swipe from the screen's edge. One
        /// that has not moved for ten seconds, and is not down on the PC, is no
        /// second finger for the next.</summary>
        [Fact]
        public void AFingerThatNeverGoes_IsForgottenAfterAWhile()
        {
            var page = Stage().Run("touch(stage, 'touchstart', [[1, 200, 225]]); advance(20000); news(); touch(stage, 'touchstart', [[2, 400, 225]])");
            // It was down on the PC, so the second one takes that back.
            Assert.Equal(At(3, 16384, 32768), Said(page));
            page.Run("touch(stage, 'touchend', [[2, 400, 225]]); touch(stage, 'touchstart', [[3, 400, 225]]); touch(stage, 'touchend', [[3, 400, 225]])");
            Assert.Equal(At(0, 32768, 32768)[..^1] + "," + At(2, 32768, 32768)[1..], Said(page));

            // Two that zoom and pause are two.
            page.Run("touch(stage, 'touchend', [[1, 200, 225]]); touch(stage, 'touchstart', [[1, 300, 100]]); touch(stage, 'touchstart', [[2, 500, 100]]); advance(9000); news()");
            page.Run("touch(stage, 'touchmove', [[1, 200, 100], [2, 600, 100]]); touch(stage, 'touchend', [[2, 600, 100]]); advance(9000); touch(stage, 'touchstart', [[2, 600, 100]])");
            Assert.Equal("[]", Said(page));
            Assert.Equal("[-400,-100,1600,900]", page.Json("shown()"));
        }

        /// <summary>A zoom in two strokes, with one of the two fingers beside
        /// the picture. It stays there, and the other one's second stroke goes
        /// on with the zoom and drags nothing on the PC.</summary>
        [Fact]
        public void AZoomFromBesideThePicture_GoesOn()
        {
            // The picture is 604 by 340, from 124 on.
            var page = Stage(852, 340).Run("touch(stage, 'touchstart', [[1, 60, 170]]); advance(100)");
            foreach (string size in new[] { "[907,510]", "[1360,765]" })
            {
                page.Run("touch(stage, 'touchstart', [[2, 260, 170]]); touch(stage, 'touchmove', [[2, 360, 170]]); touch(stage, 'touchend', [[2, 360, 170]]); advance(500)");
                Assert.Equal(("[]", size), (Said(page), page.Json("shown().slice(2)")));
            }
        }

        /// <summary>Both thumbs rest beside the picture. One of them lifts and
        /// taps. And a page that let go of everything counts the next tap, while
        /// a thumb still rests.</summary>
        [Theory]
        [InlineData("touch(stage, 'touchstart', [[1, 40, 200]]); advance(50); touch(stage, 'touchstart', [[2, 800, 200]]); advance(3000); touch(stage, 'touchend', [[2, 800, 200]])")]
        [InlineData("touch(stage, 'touchstart', [[1, 40, 200]]); advance(1000); input.letGo()")]
        public void AfterAThumbsRest_ATapCounts(string before)
        {
            var page = Stage(852, 340).Run(before + "; touch(stage, 'touchstart', [[2, 426, 170]])");
            Assert.Equal(At(0, 32768, 32768), Said(page));
        }

        /// <summary>Windows takes a swipe of three fingers for itself, and a
        /// browser may go on listing them. A tap a while later counts.</summary>
        [Fact]
        public void ASwipeTheSystemTook_BlocksNoTap()
        {
            var page = Stage().Run("[1, 2, 3].forEach(function (n) { touch(stage, 'touchstart', [[n, 100 * n, 300]]); }); touch(stage, 'touchmove', [[1, 100, 100], [2, 200, 100], [3, 300, 100]]); advance(20000); news()");
            Assert.Equal(At(0, 32768, 32768), Said(page.Run("touch(stage, 'touchstart', [[4, 400, 225]])")));
        }

        /// <summary>The PC shows its pointer at the picture's
        /// middle.</summary>
        private const string Pointer = "input.pointer({ type: 'pointer', shown: true, x: 32768, y: 32768 })";

        /// <summary>The picture as a touchpad takes up the whole stage, and a
        /// thumb that rests beside the picture still only holds the phone. It
        /// makes no two of a tap, and it is no right click.</summary>
        [Fact]
        public void OnTheTouchpad_ARestingThumbClicksNothing()
        {
            // The picture is 604 by 340, from 124 on.
            var page = Stage(852, 340).Run("var shaken = 0; navigator.vibrate = function () { shaken++; }; touchpad = true; touch(stage, 'touchstart', [[1, 40, 200]]); " + Pointer + "; advance(1000); news()");
            for (int tap = 0; tap < 2; tap++)
            {
                page.Run("touch(stage, 'touchstart', [[2, 426, 170]]); " + Pointer + "; touch(stage, 'touchmove', [[1, 42, 201]]); touch(stage, 'touchend', [[2, 426, 170]]); advance(1000)");
                Assert.Equal("""[{"type":"pointer"},{"type":"button","button":0,"on":true},{"type":"button","button":0,"on":false}]""", Said(page));
            }
            page.Run("touch(stage, 'touchend', [[1, 42, 201]]); touch(stage, 'touchstart', [[1, 40, 200]]); " + Pointer + "; advance(1000); touch(stage, 'touchend', [[1, 40, 200]]); advance(1000)");
            Assert.Equal(("""[{"type":"pointer"}]""", 0), (Said(page), page.Number("shaken")));
            // The same rest on the picture is one.
            page.Run("touch(stage, 'touchstart', [[1, 426, 170]]); " + Pointer + "; advance(700); touch(stage, 'touchend', [[1, 426, 170]])");
            Assert.Equal(("""[{"type":"pointer"},{"type":"button","button":2,"on":true}]""", 1), (Said(page), page.Number("shaken")));
        }

        /// <summary>The phone takes a finger away, as for a call or for
        /// Android's way back. That was no tap, and nothing is clicked.</summary>
        [Fact]
        public void OnTheTouchpad_AFingerThePhoneTakesClicksNothing()
        {
            var page = Stage().Run("touchpad = true; touch(stage, 'touchstart', [[1, 400, 225]]); " + Pointer + "; news(); touch(stage, 'touchcancel', [[1, 400, 225]]); advance(1000)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>The pointer leaves what is seen of a zoomed picture, and the
        /// picture moves with it. It stays 64 pixels from the screen's
        /// edge.</summary>
        [Fact]
        public void OnTheTouchpad_AZoomedPictureFollowsThePointer()
        {
            var page = Stage().Run("touchpad = true; touch(stage, 'touchstart', [[1, 380, 225]]); touch(stage, 'touchstart', [[2, 420, 225]]); touch(stage, 'touchmove', [[1, 350, 225], [2, 450, 225]])");
            page.Run("touch(stage, 'touchmove', [[1, 300, 225], [2, 500, 225]]); touch(stage, 'touchend', [[1, 300, 225]]); touch(stage, 'touchend', [[2, 500, 225]])");
            Assert.Equal("[-400,-225,1600,900]", page.Json("shown()"));
            page.Run("touch(stage, 'touchstart', [[1, 10, 440]]); " + Pointer + "; for (var i = 1; i <= 40; i++) { advance(100); touch(stage, 'touchmove', [[1, 10 + 10 * i, 440 - 5 * i]]); }");
            Assert.Equal("[736,64]", page.Json("(function (at, picture) { return [picture[0] + at.x / 65535 * 1600, picture[1] + at.y / 65535 * 900].map(Math.round); })(news().pop(), shown())"));
        }

        /// <summary>A finger that slides moves the pointer wherever it came
        /// down, and is no thumb at rest from then on. Upright, where the
        /// picture is a strip across the screen, two fingers scroll with one of
        /// them under it.</summary>
        [Fact]
        public void OnTheTouchpad_TheRoomBesideThePictureCounts()
        {
            var page = Stage(852, 340).Run("touchpad = true; touch(stage, 'touchstart', [[1, 40, 200]]); " + Pointer + "; touch(stage, 'touchmove', [[1, 90, 200]])");
            Assert.Equal("pointer mouse", page.Text("news().map(function (m) { return m.type; }).join(' ')"));
            page.Run("advance(1000); touch(stage, 'touchstart', [[2, 426, 170]]); touch(stage, 'touchmove', [[1, 90, 140], [2, 426, 110]])");
            Assert.Equal("wheel", page.Text("news().map(function (m) { return m.type; }).join(' ')"));

            // The picture is 390 by 219, from 240 down.
            page = Stage(390, 700).Run("touchpad = true; touch(stage, 'touchstart', [[1, 100, 350]]); " + Pointer + "; advance(1000); touch(stage, 'touchstart', [[2, 250, 600]]); news()");
            page.Run("touch(stage, 'touchmove', [[1, 100, 290], [2, 250, 540]])");
            Assert.Equal("wheel", page.Text("news().map(function (m) { return m.type; }).join(' ')"));
        }

        /// <summary>A mouse on the page is at a place of the picture. Beside it
        /// the mouse is nowhere, and while a button is down it is at the nearest
        /// edge.</summary>
        [Fact]
        public void AMouseBesideThePicture_IsNowhere()
        {
            // The picture is 800 by 450, from 80 on and from 12 down.
            var page = Stage(900, 450, top: 12, left: 30);
            string Place(int x, int y, string held = "false") => page.Json($"input.place({x}, {y}, {held})");
            Assert.Equal(("""{"x":0,"y":0}""", """{"x":65535,"y":65535}"""), (Place(80, 12), Place(879, 461)));
            foreach (var (x, y) in new[] { (79, 100), (880, 100), (100, 11), (100, 462) }) Assert.Equal("null", Place(x, y));
            Assert.Equal("""{"x":0,"y":65535}""", Place(79, 462, "true"));
        }

        /// <summary>The page puts its bar where the picture leaves
        /// room.</summary>
        [Fact]
        public void TheRoomBesideThePicture_IsKnown()
        {
            Assert.Equal("""{"beside":50,"under":0}""", Stage(900, 450).Json("input.room()"));
            Assert.Equal("""{"beside":0,"under":25}""", Stage(400, 275).Json("input.room()"));
            Assert.Equal("""{"beside":0,"under":0}""", Stage(900, 450).Run("fills = true").Json("input.room()"));
        }
    }
}
