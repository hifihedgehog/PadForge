namespace PadForge.Tests
{
    /// <summary>
    /// The picture of Remote Play's page as a touchpad, js/play_touchpad.js by
    /// itself: what one, two and three fingers do to the PC's pointer, its
    /// buttons and its wheel, and that nothing stays down.
    /// </summary>
    public class PlayPageTouchpadTests
    {
        /// <summary>A stage of 800 by 450 that the picture fills. The PC shows
        /// its pointer at the picture's middle. <c>down</c>, <c>slide</c> and
        /// <c>up</c> are what fingers do, each with its number, and
        /// <c>slide</c> takes as many steps as it is told, one every 16
        /// ms.</summary>
        private static PageScript Glass() => new PageScript("play_touchpad.js").Run("""
            var stage = document.body.appendChild(new Node({ left: 0, top: 0, width: 800, height: 450 }));
            var counts = true, vain = 0, zooms = 0, shaken = [], picture = { x: 0, y: 0, w: 800, h: 450 }, hands = {};
            navigator.vibrate = function (ms) { shaken.push(ms); };
            var on = {
                counts: function () { return counts; }, vain: function () { vain++; }, say: function (m) { said.push(m); },
                box: function () { return picture; },
                // As the page does it: the zoomed picture moves until the place is 50 pixels inside the stage.
                show: function (x, y) {
                    var inside = function (from, size, room, at) {
                        var spot = from + at / 65535 * size, to = Math.max(50, Math.min(room - 50, spot));
                        return Math.max(room - size, Math.min(0, from + to - spot));
                    };
                    picture = { x: inside(picture.x, picture.w, 800, x), y: inside(picture.y, picture.h, 450, y), w: picture.w, h: picture.h };
                },
                zoom: function () { zooms++; }
            }, pad = PlayTouchpad(stage, on);
            function answer(x, y) { pad.pointer({ type: "pointer", shown: true, x: x, y: y }); }
            function hide() { pad.pointer({ type: "pointer", shown: false }); }
            function down(id, x, y) { hands[id] = { x: x, y: y }; pad.down(hands[id], Object.keys(hands).length === 1); }
            function up(id, canceled) { var hand = hands[id]; delete hands[id]; pad.up(hand, !!canceled); }
            // Every finger named in ids goes that far.
            function slide(ids, dx, dy, steps) {
                var from = [].concat(ids).map(function (id) { return { hand: hands[id], x: hands[id].x, y: hands[id].y }; });
                for (var i = 1; i <= steps; i++) {
                    advance(16);
                    from.forEach(function (f) { f.hand.x = f.x + dx * i / steps; f.hand.y = f.y + dy * i / steps; });
                    pad.moved();
                }
            }
            function tap() { for (var id = 1; id <= arguments.length; id++) down(id, arguments[id - 1], 200); advance(60); while (--id) up(id); }
            function only(type) { return news().filter(function (m) { return m.type === type; }); }
            function sum(name) { return news().reduce(function (all, m) { return all + (m[name] || 0); }, 0); }
            function idle() { return Object.keys(timers).length + frames.length === 0; }
            down(9, 0, 0); answer(32768, 32768); up(9, true); news();
            """);

        private const string Asks = """{"type":"pointer"}""";
        private const string Hold = """{"type":"hold"}""";

        private static string Said(PageScript page) => page.Json("news()");

        private static string Button(int button, bool on) => $$"""{"type":"button","button":{{button}},"on":{{(on ? "true" : "false")}}}""";

        private static string Place(double x, double y) => $$"""{"type":"mouse","x":{{Math.Round(x)}},"y":{{Math.Round(y)}}}""";

        /// <summary>So many pixels of the picture, in the numbers of a
        /// place.</summary>
        private static double Way(double pixels, double picture = 800) => pixels * 65535 / picture;

        // ─────────────────────────────────────────────
        //  The pointer
        // ─────────────────────────────────────────────

        /// <summary>A slow finger takes the pointer along as far as it goes
        /// itself, pixel by pixel. What it needs to show that it is no tap is
        /// left out, so the pointer starts without a jump.</summary>
        [Fact]
        public void ASlowFinger_IsExact()
        {
            var page = Glass().Run("down(1, 200, 200); news(); slide(1, 9, 0, 9)");
            // One pixel of 800.
            Assert.Equal("[" + Place(32768 + Way(1), 32768) + "]", Said(page));
            page.Run("slide(1, 99, 0, 99)");
            Assert.Equal(Place(32768 + Way(100), 32768), page.Json("news().pop()"));
            page.Run("slide(1, 0, -45, 45)");
            Assert.Equal(Place(32768 + Way(100), 32768 - Way(45, 450)), page.Json("news().pop()"));
        }

        /// <summary>A fast swipe over less than half of the glass takes the
        /// pointer across the PC's whole screen.</summary>
        [Fact]
        public void AFastFinger_CrossesTheScreen()
        {
            var page = Glass().Run("down(1, 200, 200); answer(0, 32768); slide(1, 320, 0, 11)");
            Assert.Equal(Place(65535, 32768), page.Json("news().pop()"));
            // The same way done slowly.
            page.Run("up(1); down(1, 200, 200); answer(0, 32768); slide(1, 320, 0, 320)");
            Assert.Equal(Place(Way(312), 32768), page.Json("news().pop()"));
        }

        /// <summary>A quick finger that turns back takes the pointer back as
        /// far, so that a game's view does not drift to one side.</summary>
        [Fact]
        public void AFingerThatTurnsBack_ComesBackAsFar()
        {
            var page = Glass().Run("down(1, 100, 200); hide(); slide(1, 160, 0, 10); news(); slide(1, 160, 0, 10)");
            double there = page.Number("sum('dx')"), back = page.Run("slide(1, -160, 0, 10)").Number("sum('dx')");
            Assert.InRange(there, 1070, 1090);
            Assert.InRange(back, -there - 2, -there + 2);
        }

        /// <summary>A browser whose clock has coarse steps gives several moves
        /// the same time. The finger is as fast as it is.</summary>
        [Fact]
        public void MovesInOneMoment_CountForTheSpeed()
        {
            var page = Glass().Run("""
                down(1, 100, 200); hide(); slide(1, 160, 0, 10); news();
                for (var i = 0; i < 20; i++) { if (i % 2) advance(16); hands[1].x += 8; pad.moved(); }
                """);
            // 160 pixels in 160 ms, as the finger that turns back above.
            Assert.InRange(page.Number("sum('dx')"), 1000, 1100);
        }

        /// <summary>A finger that creeps moves the pointer as far as one that
        /// makes the same way in a few steps, whether the PC shows its pointer
        /// or takes counts.</summary>
        [Fact]
        public void ManySmallMoves_LoseNothing()
        {
            var page = Glass().Run("down(1, 200, 200); slide(1, 100, 0, 1000)");
            Assert.Equal(Place(32768 + Way(92), 32768), page.Json("news().pop()"));
            page.Run("up(1); down(1, 200, 200); hide(); news(); slide(1, 100, -50, 1000)");
            // The way left out is 8 pixels of 112. Then 1920 counts for 800 pixels.
            Assert.Equal("[222,-111]", page.Json("(function () { var all = news(); return ['dx', 'dy'].map(function (k) { return all.reduce(function (s, m) { return s + m[k]; }, 0); }); })()"));
        }

        /// <summary>The pointer stays on the PC's screen. A finger that pushes
        /// on at the edge says nothing, and one that turns back moves the
        /// pointer at once.</summary>
        [Fact]
        public void AtTheEdgeOfTheScreen_ThePointerStops()
        {
            var page = Glass().Run("down(1, 400, 200); answer(500, 65000); slide(1, -20, 20, 20)");
            Assert.Equal(Place(0, 65535), page.Json("news().pop()"));
            page.Run("slide(1, -100, 100, 100)");
            Assert.Equal("[]", Said(page));
            page.Run("slide(1, 1, 0, 1)");
            Assert.Equal("[" + Place(Way(1), 65535) + "]", Said(page));
        }

        /// <summary>A game hides the pointer and turns with the counts of a
        /// mouse. It may do so in the middle of a movement. When it shows the
        /// pointer again, that movement goes on in counts, and the next one
        /// starts where the pointer is.</summary>
        [Fact]
        public void AGameThatHidesThePointer_GetsCounts()
        {
            var page = Glass().Run("down(1, 200, 200); slide(1, 18, 0, 18)");
            Assert.Equal(Place(32768 + Way(10), 32768), page.Json("news().pop()"));
            page.Run("hide(); slide(1, 6, -6, 6)");
            Assert.Equal("""{"type":"mouse","dx":2,"dy":-2}""", page.Json("said[0]"));
            // 14.4 counts, and 28.8 with the second half.
            Assert.Equal(14, page.Number("sum('dx')"));
            page.Run("answer(100, 100); slide(1, 6, 0, 6)");
            Assert.Equal(14, page.Number("sum('dx')"));

            page.Run("up(1); down(1, 200, 200); answer(100, 100); news(); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(100 + Way(1), 100) + "]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  The question where the pointer is
        // ─────────────────────────────────────────────

        /// <summary>Whoever is at the PC may have moved the pointer, so the PC
        /// is asked at each first finger. The pointer goes on from where it
        /// is.</summary>
        [Fact]
        public void ANewTouch_StartsWhereThePointerIs()
        {
            var page = Glass().Run("down(1, 200, 200)");
            Assert.Equal("[" + Asks + "]", Said(page));
            page.Run("answer(1000, 2000); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(1000 + Way(1), 2000) + "]", Said(page));
            page.Run("up(1); down(1, 200, 200)");
            Assert.Equal("[" + Asks + "]", Said(page));
        }

        /// <summary>A line to the PC may be slow. The movement starts without
        /// the answer, and one that comes in its middle does not move the
        /// pointer.</summary>
        [Fact]
        public void ALateAnswer_DoesNotMoveThePointer()
        {
            var page = Glass().Run("down(1, 200, 200); news(); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(32768 + Way(1), 32768) + "]", Said(page));
            // It was asked for before the pointer moved. A second touch meanwhile asks nothing.
            page.Run("up(1); down(1, 300, 200); answer(32768, 32768); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(32768 + Way(2), 32768) + "]", Said(page));
            page.Run("up(1); down(1, 300, 200)");
            Assert.Equal("[" + Asks + "]", Said(page));
            // Without an answer the next touch after a second asks again.
            page.Run("advance(900); up(1, true); down(1, 300, 200)");
            Assert.Equal("[]", Said(page));
            page.Run("advance(100); up(1, true); down(1, 300, 200)");
            Assert.Equal("[" + Asks + "]", Said(page));
        }

        /// <summary>The first touch of all may move before the PC has said
        /// anything. The pointer then goes by counts from where it is, until
        /// the finger is up.</summary>
        [Fact]
        public void BeforeTheFirstAnswer_CountsMoveThePointer()
        {
            var page = Glass().Run("hide(); down(1, 200, 200); news(); slide(1, 14, 0, 14)");
            Assert.Equal(14, page.Number("sum('dx')"));
            page.Run("answer(5000, 5000); slide(1, 6, 0, 6)");
            Assert.Equal(14, page.Number("sum('dx')"));
        }

        /// <summary>On a slow line the answer comes when the finger is under
        /// way already, each time. The PC is asked again when the finger is up,
        /// so only the first way after a game goes by counts, and a zoomed
        /// picture follows the next one.</summary>
        [Fact]
        public void OnASlowLine_ThePlaceComesWhenTheFingerIsUp()
        {
            const string next = "down(1, 200, 200); news(); slide(1, 9, 0, 9)";
            var page = Glass().Run("hide(); down(1, 200, 200); slide(1, 14, 0, 14); answer(5000, 5000); slide(1, 6, 0, 6); news(); up(1)");
            Assert.Equal("[" + Asks + "]", Said(page));
            page.Run("answer(6000, 5000); " + next);
            Assert.Equal("[" + Place(6000 + Way(1), 5000) + "]", Said(page));

            // The finger is up before the first answer is there. That one is out of date, and a new one is asked for.
            page.Run("up(1); hide(); down(1, 200, 200); news(); slide(1, 14, 0, 14); up(1)");
            Assert.Equal("[]", page.Json("only('pointer')"));
            page.Run("answer(5000, 5000)");
            Assert.Equal("[" + Asks + "]", Said(page));
            page.Run("answer(6000, 5000); " + next);
            Assert.Equal("[" + Place(6000 + Way(1), 5000) + "]", Said(page));

            // A game that hides its pointer is not asked over and over.
            page.Run("up(1); hide(); down(1, 200, 200); hide(); slide(1, 14, 0, 14); up(1); news(); hide(); advance(5000)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>The page's mouse asks where the pointer is too, and both
        /// hear the answer. A device that is not touched asks nothing of its
        /// own because of that, and its first way goes by places at
        /// once.</summary>
        [Fact]
        public void AnAnswerForTheMouse_IsTaken()
        {
            var page = Glass().Run("pad = PlayTouchpad(stage, on); answer(1000, 2000)");
            Assert.Equal("[]", Said(page));
            page.Run("down(1, 200, 200); news(); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(1000 + Way(1), 2000) + "]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  A zoomed picture
        // ─────────────────────────────────────────────

        /// <summary>In a picture zoomed three times the pointer goes as far on
        /// the glass as before, so a third as far on the PC. The picture
        /// follows it.</summary>
        [Fact]
        public void AZoomedPicture_FollowsThePointer()
        {
            var page = Glass().Run("picture = { x: -800, y: -450, w: 2400, h: 1350 }; down(1, 200, 200); news(); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(32768 + Way(1, 2400), 32768) + "]", Said(page));
            Assert.Equal("[-800,-450]", page.Json("[picture.x, picture.y]"));
            page.Run("slide(1, 400, 0, 400)");
            Assert.Equal(Place(32768 + Way(401, 2400), 32768), page.Json("news().pop()"));
            // It was 400 from the stage's right edge, and stays 50 inside.
            Assert.Equal("[-851,-450]", page.Json("[picture.x, picture.y].map(Math.round)"));
        }

        /// <summary>Two fingers zoomed in on something far from the pointer.
        /// The pointer comes to the middle of what is seen, and the picture does
        /// not fly off to where the pointer was. A tap shows it there and does
        /// not click on what nobody sees.</summary>
        [Fact]
        public void APointerOutOfSight_ComesIntoSight()
        {
            const string upperRight = "picture = { x: -1600, y: 0, w: 2400, h: 1350 }; ";
            var page = Glass().Run(upperRight + "down(1, 200, 200); answer(1000, 1000); slide(1, 0, 9, 9)");
            // Its height could be seen, and is kept.
            Assert.Equal("[" + Asks + "," + Place(54613, 1000) + "," + Place(54613, 1000 + Way(1, 1350)) + "]", Said(page));

            page = Glass().Run(upperRight + "down(1, 200, 200); answer(1000, 65000); news(); advance(60); up(1)");
            Assert.Equal("[" + Place(54613, 10923) + "]", Said(page));
            page.Run("advance(300); down(1, 200, 200); answer(54613, 10923); news(); advance(60); up(1)");
            Assert.Equal("[" + Button(0, true) + "]", Said(page));
        }

        /// <summary>The pointer is on another display of the PC. It comes to
        /// the middle of the one that is seen.</summary>
        [Fact]
        public void APointerOnAnotherDisplay_ComesOver()
        {
            var page = Glass().Run("down(1, 200, 200); pad.pointer({ type: 'pointer', shown: true }); news(); advance(60); up(1)");
            Assert.Equal("[" + Place(32768, 32768) + "]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  Taps
        // ─────────────────────────────────────────────

        /// <summary>A tap clicks when the finger is up. The button stays down
        /// long enough for a game that looks once a frame. A finger that
        /// wanders a little on its way does not move the pointer.</summary>
        [Fact]
        public void ATap_Clicks()
        {
            var page = Glass().Run("down(1, 200, 200); news(); slide(1, 5, 5, 4)");
            Assert.Equal("[]", Said(page));
            page.Run("up(1)");
            Assert.Equal("[" + Button(0, true) + "]", Said(page));
            page.Run("advance(179)");
            Assert.Equal("[]", Said(page));
            page.Run("advance(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("advance(5000)");
            Assert.Equal("[]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>Two quick taps are two clicks in one place, with the button
        /// up for a moment between them, so Windows sees a double click and a
        /// game sees two shots. A third tap counts too, even when it comes in
        /// that moment.</summary>
        [Fact]
        public void TwoTaps_AreADoubleClick()
        {
            var page = Glass().Run("tap(200); advance(90); news(); down(1, 203, 200); advance(50)");
            Assert.Equal("[]", Said(page));
            page.Run("up(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("advance(40)");
            Assert.Equal("[" + Button(0, true) + "]", Said(page));
            page.Run("advance(180)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));

            page.Run("tap(200); advance(90); tap(200); advance(20); down(1, 200, 200); news(); advance(50); up(1); advance(40)");
            Assert.Equal("[" + Button(0, false) + "," + Button(0, true) + "]", Said(page));
            page.Run("advance(1000)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>Two fingers tapped together are a right click, three are a
        /// middle click, four are nothing. They do not land or leave in the
        /// same moment.</summary>
        [Theory]
        [InlineData(2, 2)]
        [InlineData(3, 1)]
        [InlineData(4, -1)]
        public void SeveralFingersTapped_ClickAnotherButton(int fingers, int button)
        {
            var page = Glass().Run($"for (var id = 1; id <= {fingers}; id++) {{ down(id, id * 100, 200); advance(20); }} news(); while (--id) {{ up(id); advance(20); }}");
            Assert.Equal(button < 0 ? "[]" : "[" + Button(button, true) + "]", Said(page));
            page.Run("advance(1000)");
            Assert.Equal(button < 0 ? "[]" : "[" + Button(button, false) + "]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>Two fingers that rest for a while, or slide a third one's
        /// company, click nothing.</summary>
        [Fact]
        public void FingersThatRestOrSlideTogether_ClickNothing()
        {
            var page = Glass().Run("down(1, 200, 200); down(2, 300, 200); news(); advance(700); up(1); up(2)");
            Assert.Equal("[]", Said(page));
            page.Run("down(1, 200, 200); down(2, 300, 200); down(3, 400, 200); news(); slide([1, 2, 3], 0, 60, 6); up(1); up(2); up(3); advance(1000)");
            Assert.Equal("[]", Said(page));
            Assert.Equal(0, page.Number("zooms"));
        }

        /// <summary>A finger that rests is a right click. The phone shakes a
        /// little when the time is reached, and the click comes when the finger
        /// is up. One that rests and then goes on only moves the
        /// pointer.</summary>
        [Fact]
        public void AFingerThatRests_IsARightClick()
        {
            var page = Glass().Run("down(1, 200, 200); news(); advance(649)");
            Assert.Equal("[]", page.Json("shaken"));
            page.Run("advance(1)");
            Assert.Equal("[20]", page.Json("shaken"));
            Assert.Equal("[]", Said(page));
            page.Run("up(1); advance(180)");
            Assert.Equal("[" + Button(2, true) + "," + Button(2, false) + "]", Said(page));

            page.Run("down(1, 200, 200); news(); advance(700); slide(1, 9, 0, 9); up(1); advance(1000)");
            Assert.Equal("[" + Place(32768 + Way(1), 32768) + "]", Said(page));

            // An iPhone has nothing to shake with.
            page.Run("navigator.vibrate = undefined; down(1, 200, 200); news(); advance(700); up(1)");
            Assert.Equal("[" + Button(2, true) + "]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  Drags
        // ─────────────────────────────────────────────

        /// <summary>A tap and then a slide drags. The PC sees one press that
        /// lasts, and hears four times a second that it does. The button goes
        /// up with the finger.</summary>
        [Fact]
        public void ATapAndASlide_Drags()
        {
            var page = Glass().Run("tap(200); advance(100); down(1, 200, 200)");
            Assert.Equal("[" + Asks + "," + Button(0, true) + "]", Said(page));
            page.Run("slide(1, 40, 0, 40)");
            Assert.Equal(Place(32768 + Way(32), 32768), page.Json("only('mouse').pop()"));
            page.Run("advance(1000)");
            Assert.Equal("[" + string.Join(",", Enumerable.Repeat(Hold, 4)) + "]", Said(page));
            page.Run("up(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("advance(1000)");
            Assert.Equal("[]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>A tap and then a finger that rests keeps the button down,
        /// as a game wants it. There is no right click and no second one, also
        /// when it rests for less than half a second.</summary>
        [Theory]
        [InlineData(400)]
        [InlineData(2000)]
        public void ATapAndARest_HoldsTheButton(int rests)
        {
            var page = Glass().Run($"tap(200); advance(100); down(1, 200, 200); news(); advance({rests})");
            Assert.Equal("[]", page.Json("only('button')"));
            Assert.Equal("[]", page.Json("shaken"));
            page.Run("up(1); advance(1000)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
        }

        /// <summary>Two fingers tapped and then one that slides drag with the
        /// right button, which turns the view in many games.</summary>
        [Fact]
        public void TwoFingersTappedAndASlide_DragWithTheRightButton()
        {
            var page = Glass().Run("tap(200, 300); advance(100); down(1, 200, 200); hide(); slide(1, 14, 0, 14); up(1)");
            Assert.Equal("[" + Button(2, true) + "," + Button(2, false) + "]", page.Json("said.filter(function (m) { return m.type === 'button'; })"));
            Assert.Equal(14, page.Number("sum('dx')"));
        }

        /// <summary>The finger runs out of glass in the middle of a drag. It
        /// may come back somewhere else and go on. Away from the glass's edge
        /// the button goes up at once, so that nothing is dropped
        /// late.</summary>
        [Fact]
        public void ADragAtTheEdgeOfTheGlass_GoesOn()
        {
            var page = Glass().Run("tap(700); down(1, 700, 200); slide(1, 78, 0, 78); up(1); advance(299)");
            Assert.Equal("[" + Button(0, true) + "]", page.Json("only('button')"));
            page.Run("down(1, 100, 200); slide(1, 19, 0, 19)");
            // 70 pixels, and 11 after the finger came back.
            Assert.Equal(Place(32768 + Way(81), 32768), page.Json("said[said.length - 1]"));
            Assert.Equal("[]", page.Json("only('button')"));
            page.Run("up(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));

            // It does not come back.
            page.Run("advance(1000); tap(700); down(1, 700, 200); slide(1, 78, 0, 78); up(1); news(); advance(299)");
            Assert.Equal("[]", page.Json("only('button')"));
            page.Run("advance(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));

            // The glass has four edges.
            foreach (string way in new[] { "100, 200); slide(1, -78, 0, 78)", "400, 100); slide(1, 0, -78, 78)", "400, 350); slide(1, 0, 78, 78)" })
            {
                page.Run("tap(700); down(1, " + way + "; news(); up(1); advance(299)");
                Assert.Equal("[]", page.Json("only('button')"));
                page.Run("advance(1)");
                Assert.Equal("[" + Button(0, false) + "]", Said(page));
            }

            // A tap only drops what was dragged.
            page.Run("tap(700); down(1, 700, 200); slide(1, 78, 0, 78); up(1); advance(100); down(1, 400, 200); news(); advance(60); up(1); advance(1000)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>The hand that holds the phone touches the glass during a
        /// drag. The drag goes on with its own finger.</summary>
        [Fact]
        public void AnotherFingerDuringADrag_IsIgnored()
        {
            var page = Glass().Run("tap(200); down(1, 200, 200); slide(1, 18, 0, 18); down(2, 700, 400); news(); slide([1, 2], 10, 0, 10)");
            Assert.Equal(Place(32768 + Way(20), 32768), page.Json("only('mouse').pop()"));
            page.Run("up(1)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("slide(2, 50, 0, 5); up(2); advance(1000)");
            Assert.Equal("[]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  Two fingers
        // ─────────────────────────────────────────────

        /// <summary>What is under the pointer goes with the fingers. In a
        /// browser on a screen of 1080 lines it goes as far as they do: ten
        /// notches and a bit for the picture's whole height. Fingers that go
        /// down turn the wheel away from the user, as a touchpad does.</summary>
        [Fact]
        public void TwoFingers_Scroll()
        {
            var page = Glass().Run("down(1, 300, 100); down(2, 400, 110); news(); slide([1, 2], 3, 8, 8); slide([1, 2], 3, 225, 225)");
            Assert.Equal(0, page.Number("said.reduce(function (s, m) { return s + m.x; }, 0)"));
            Assert.InRange(page.Number("sum('y')"), 648, 650);
            page.Run("advance(100); up(1); up(2)");
            Assert.True(page.Is("idle()"));

            // Fingers that go left show what is to the right.
            page.Run("down(1, 300, 100); down(2, 400, 110); news(); slide([1, 2], -58, 3, 58); advance(100); up(1); up(2)");
            Assert.Equal(0, page.Number("said.reduce(function (s, m) { return s + m.y; }, 0)"));
            Assert.InRange(page.Number("sum('x')"), 143, 144);

            // A slanted one does both.
            page.Run("down(1, 300, 100); down(2, 400, 110); news(); slide([1, 2], 40, 40, 40); advance(100); up(1); up(2)");
            Assert.InRange(page.Number("said.reduce(function (s, m) { return s + m.x; }, 0)"), -99, -96);
            Assert.InRange(page.Number("sum('y')"), 96, 99);
        }

        /// <summary>Fingers that leave quickly let the page run on, slower and
        /// slower, for about as far as their speed takes them. The next touch
        /// stops it, and does not click on what happens to be there. The one
        /// after that clicks.</summary>
        [Fact]
        public void AQuickScroll_ComesToRest()
        {
            const string quick = "down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -160, 5); up(1); news(); up(2); ";
            var page = Glass().Run(quick + "var ran = []; for (var i = 0; i < 200 && frames.length; i++) { advance(16); frame(); ran.push(sum('y')); }");
            // 1.92 pixels a millisecond take the page on by 467 of the picture's 450 pixels, or 1345 units, in 0.9 seconds.
            Assert.InRange(page.Number("ran.reduce(function (s, y) { return s + y; }, 0)"), -1347, -1343);
            Assert.InRange(page.Number("ran.length"), 56, 58);
            Assert.True(page.Is("ran.every(function (y, i) { return y <= 0 && (!i || y >= ran[i - 1] - 1); })"));
            // The page stands still to the eye, and a tap counts.
            page.Run("tap(300)");
            Assert.Equal("[" + Button(0, true) + "]", page.Json("only('button')"));
            page.Run("advance(500)");
            Assert.True(page.Is("idle()"));

            page.Run(quick + "advance(16); frame(); news(); down(1, 300, 200); answer(32768, 32768); news(); advance(16); frame(); advance(40); up(1); advance(500)");
            Assert.Equal("[]", Said(page));
            Assert.True(page.Is("idle()"));
            page.Run("tap(300)");
            Assert.Equal("[" + Button(0, true) + "]", page.Json("only('button')"));
        }

        /// <summary>Fingers that stood still before they left, or hardly moved,
        /// leave nothing running. Nor does a scroll in a game, or one during
        /// which a game takes the pointer.</summary>
        [Fact]
        public void ASlowOrStoppedScroll_EndsWithTheFingers()
        {
            var page = Glass().Run("down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -160, 5); advance(81); up(1); up(2)");
            Assert.True(page.Is("idle()"));
            page.Run("down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -20, 30); up(1); up(2)");
            Assert.True(page.Is("idle()"));
            page.Run("down(1, 300, 400); hide(); down(2, 400, 400); slide([1, 2], 0, -160, 5); up(1); up(2)");
            Assert.True(page.Is("idle()"));
            page.Run("down(1, 300, 400); answer(32768, 32768); down(2, 400, 400); slide([1, 2], 0, -160, 5); up(1); up(2)");
            Assert.False(page.Is("idle()"));
            page.Run("hide(); advance(16); frame()");
            Assert.True(page.Is("idle()"));
        }

        /// <summary>A game changes weapons with each message of the wheel. With
        /// a hidden pointer it gets whole notches, one for each 42 pixels or
        /// so, and fingers that tremble do not turn the wheel back and
        /// forth.</summary>
        [Fact]
        public void AGame_GetsWholeNotches()
        {
            var page = Glass().Run("down(1, 300, 100); hide(); down(2, 400, 100); news(); slide([1, 2], 0, 49, 49)");
            Assert.Equal("[]", Said(page));
            page.Run("slide([1, 2], 0, 1, 1); slide([1, 2], 0, -2, 2); slide([1, 2], 0, 2, 2)");
            Assert.Equal("""[{"type":"wheel","x":0,"y":120}]""", Said(page));
            page.Run("slide([1, 2], 0, 84, 84)");
            Assert.Equal("""[{"type":"wheel","x":0,"y":120},{"type":"wheel","x":0,"y":120}]""", Said(page));
        }

        /// <summary>Fingers that spread or close zoom the picture on the phone,
        /// and the PC hears nothing. What the two began, they go on with: a zoom
        /// never scrolls, and a scroll never zooms.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void FingersThatSpreadOrClose_ZoomThePictureHere(int way)
        {
            var page = Glass().Run($"down(1, 300, 200); down(2, 400, 200); news(); slide(2, {way * 7}, 0, 7)");
            Assert.Equal(0, page.Number("zooms"));
            page.Run($"slide(2, {way}, 0, 1); slide([1, 2], 0, 100, 10); up(1); slide(2, 0, 100, 10); up(2); advance(1000)");
            Assert.Equal(1, page.Number("zooms"));
            Assert.Equal("[]", Said(page));

            page.Run($"zooms = 0; down(1, 300, 200); down(2, 400, 200); news(); slide([1, 2], 0, 20, 20); slide(2, {way * 80}, 0, 20)");
            Assert.Equal(0, page.Number("zooms"));
            Assert.True(page.Is("said.length > 0 && said.every(function (m) { return m.type === 'wheel'; })"));
        }

        /// <summary>After a scroll one finger is left on the glass for a
        /// moment. It moves nothing and does not click, and one that joins it
        /// does nothing either. Then all are up, and the next one
        /// counts.</summary>
        [Fact]
        public void TheFingerLeftFromAScroll_DoesNothing()
        {
            var page = Glass().Run("down(1, 300, 100); down(2, 400, 100); slide([1, 2], 0, 40, 40); advance(100); up(2); news()");
            page.Run("slide(1, 60, 0, 6); down(3, 500, 200); slide([1, 3], 0, 60, 6); up(3); up(1); advance(1000)");
            Assert.Equal("[]", Said(page));
            page.Run("down(1, 200, 200); news(); slide(1, 9, 0, 9)");
            Assert.Equal("[" + Place(32768 + Way(1), 32768) + "]", Said(page));
        }

        /// <summary>A finger moves the pointer to a window, and a second one
        /// comes down to scroll it. The pointer stays there, and when the
        /// fingers leave there is no click.</summary>
        [Fact]
        public void ASecondFingerWhileThePointerMoves_Scrolls()
        {
            var page = Glass().Run("down(1, 200, 200); slide(1, 18, 0, 18); down(2, 400, 200); news(); slide([1, 2], 0, 33, 33); advance(100)");
            Assert.True(page.Is("said.every(function (m) { return m.type === 'wheel'; })"));
            Assert.InRange(page.Number("sum('y')"), 71, 72);
            page.Run("up(1); up(2); down(1, 200, 200); slide(1, 18, 0, 18); down(2, 400, 200); news(); advance(50); up(2); up(1); advance(1000)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>A tap, and at once two fingers that scroll. The tapped
        /// button goes up when the second finger is down, so the PC does not
        /// take the scroll for a drag.</summary>
        [Fact]
        public void AScrollRightAfterATap_DoesNotDrag()
        {
            var page = Glass().Run("tap(200); advance(50); down(1, 300, 100); news(); down(2, 400, 100)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("slide([1, 2], 0, 40, 40); advance(100); up(1); up(2); advance(1000)");
            Assert.True(page.Is("said.length > 0 && news().every(function (m) { return m.type === 'wheel'; })"));
        }

        /// <summary>A third finger ends a scroll, and nothing runs on.</summary>
        [Fact]
        public void AThirdFinger_EndsAScroll()
        {
            var page = Glass().Run("down(1, 300, 200); down(2, 400, 200); slide([1, 2], 0, 40, 4); down(3, 600, 200); news(); slide([1, 2, 3], 0, 60, 6); up(1); up(2); up(3); advance(1000)");
            Assert.Equal("[]", Said(page));
            Assert.True(page.Is("idle()"));
        }

        /// <summary>With the pointer out of sight a scroll brings it into sight
        /// first, since the PC scrolls what is under it.</summary>
        [Fact]
        public void AScrollInAZoomedPicture_ScrollsWhatIsSeen()
        {
            var page = Glass().Run("picture = { x: -1600, y: 0, w: 2400, h: 1350 }; down(1, 300, 200); answer(1000, 65000); down(2, 400, 200); news(); slide([1, 2], 0, 20, 20)");
            Assert.Equal(Place(54613, 10923), page.Json("said[0]"));
            Assert.Equal("wheel", page.Text("said[1].type"));
        }

        // ─────────────────────────────────────────────
        //  Ends
        // ─────────────────────────────────────────────

        /// <summary>The phone takes the fingers away, as for a call. That is no
        /// tap, a drag drops at once, and nothing runs on.</summary>
        [Fact]
        public void FingersTheBrowserTakesAway_ClickNothing()
        {
            var page = Glass().Run("down(1, 200, 200); news(); advance(60); up(1, true); down(1, 200, 200); down(2, 300, 200); up(1, true); up(2, true); advance(1000)");
            Assert.Equal("[]", page.Json("only('button')"));
            page.Run("tap(700); down(1, 700, 200); slide(1, 78, 0, 78); news(); up(1, true)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("tap(700); down(1, 700, 200); news(); up(1, true)");
            Assert.Equal("[" + Button(0, false) + "]", Said(page));
            page.Run("down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -160, 5); up(1, true); up(2, true)");
            Assert.True(page.Is("idle()"));
        }

        /// <summary>The menu opens, the page is hidden, or the picture stops,
        /// whatever the fingers are doing. The button goes up on the PC, no
        /// timer is left, and the fingers that are still down count for
        /// nothing.</summary>
        [Theory]
        [InlineData("", false)]
        [InlineData("down(1, 200, 200)", false)]
        [InlineData("down(1, 200, 200); advance(700)", false)]
        [InlineData("down(1, 200, 200); slide(1, 60, 0, 6)", false)]
        [InlineData("tap(200)", true)]
        [InlineData("tap(200); advance(90); tap(200)", false)]
        [InlineData("tap(200); down(1, 200, 200)", true)]
        [InlineData("tap(200); down(1, 200, 200); slide(1, 60, 0, 6)", true)]
        [InlineData("tap(700); down(1, 700, 200); slide(1, 78, 0, 6); up(1)", true)]
        [InlineData("down(1, 200, 200); down(2, 300, 200)", false)]
        [InlineData("down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -160, 5)", false)]
        [InlineData("down(1, 300, 400); down(2, 400, 400); slide([1, 2], 0, -160, 5); up(1); up(2)", false)]
        [InlineData("down(1, 300, 200); down(2, 400, 200); slide(2, 60, 0, 6)", false)]
        public void LettingGo_EndsEveryGesture(string gesture, bool isDown)
        {
            var page = Glass().Run(gesture + "; news(); pad.letGo(); pad.letGo()");
            Assert.Equal(isDown ? "[" + Button(0, false) + "]" : "[]", Said(page));
            page.Run("frame()");
            Assert.True(page.Is("idle()"));
            page.Run("Object.keys(hands).forEach(function (id) { slide(id, 60, 60, 6); }); Object.keys(hands).forEach(function (id) { up(id); }); advance(1000)");
            Assert.Equal("[]", Said(page));
            page.Run("tap(200)");
            Assert.Equal("[" + Asks + "," + Button(0, true) + "]", Said(page));
        }

        /// <summary>The user at the PC takes the right away in the middle of a
        /// drag. The PC lets go by itself and hears nothing more. When the
        /// right is back, the next touch counts.</summary>
        [Fact]
        public void TheRightTakenDuringADrag_EndsIt()
        {
            var page = Glass().Run("tap(200); down(1, 200, 200); slide(1, 18, 0, 18); news(); counts = false; slide(1, 100, 0, 50); advance(1000); up(1); advance(1000)");
            Assert.Equal("[]", Said(page));
            Assert.True(page.Is("idle()"));
            Assert.Equal(0, page.Number("vain"));
            page.Run("counts = true; tap(200)");
            Assert.Equal("[" + Asks + "," + Button(0, true) + "]", Said(page));
        }

        /// <summary>A device that may not control the PC says nothing to it. A
        /// short tap tells why nothing happens. Two fingers zoom the picture
        /// and move it.</summary>
        [Fact]
        public void WithoutTheRight_TwoFingersStillZoom()
        {
            var page = Glass().Run("counts = false; tap(200)");
            Assert.Equal(1, page.Number("vain"));
            page.Run("down(1, 200, 200); advance(700); up(1); down(1, 200, 200); slide(1, 60, 0, 6); up(1); tap(200, 300)");
            Assert.Equal(1, page.Number("vain"));
            Assert.Equal("[]", page.Json("shaken"));
            // It takes no slide to tell what they do.
            page.Run("zooms = 0; down(1, 200, 200)");
            Assert.Equal(0, page.Number("zooms"));
            page.Run("down(2, 300, 200)");
            Assert.Equal(1, page.Number("zooms"));
            page.Run("slide([1, 2], 0, 40, 4); up(1); slide(2, 0, 40, 4); up(2); advance(1000)");
            // The first one slides before the second is down.
            page.Run("down(1, 200, 200); slide(1, 60, 0, 6); down(2, 400, 200); up(1); up(2)");
            Assert.Equal(2, page.Number("zooms"));
            Assert.Equal("[]", Said(page));
            Assert.Equal("""{"x":0,"y":0,"w":800,"h":450}""", page.Json("picture"));
            Assert.True(page.Is("idle()"));
        }
    }
}
