namespace PadForge.Tests
{
    /// <summary>
    /// What a mouse does on the picture of Remote Play's page,
    /// js/play_mouse.js by itself: it points on the PC's desktop, turns the
    /// view in a game that hides its pointer, and leaves no button down on the
    /// PC. The browser's lock is made up here.
    /// </summary>
    public class PlayPageMouseTests
    {
        /// <summary>
        /// The picture is 800 by 450, with 25 of black above it and under it.
        /// <c>move</c>, <c>press</c>, <c>release</c> and <c>wheel</c> are what
        /// a browser makes of a mouse. A press and a release tell whether the
        /// page stopped what the browser does of them itself. A lock is asked
        /// for in <c>requests</c>, and <c>grant</c>, <c>refuse</c> and
        /// <c>free</c> are the browser's answers.
        /// </summary>
        private const string Browser = """
            var BIT = [1, 4, 2, 8, 16], down = 0, plays = true, counts = true, keeps = false, notes = [];
            var stage = document.body.appendChild(new Node({ left: 0, top: 0, width: 800, height: 500 }));
            function place(x, y, held) {
                if (!held && (x < 0 || x > 799 || y < 25 || y > 474)) return null;
                var share = function (at, most) { return Math.round(Math.max(0, Math.min(1, at / most)) * 65535); };
                return { x: share(x, 799), y: share(y - 25, 449) };
            }

            function mouse(name, x, y, more) {
                var e = { pointerType: "mouse", pointerId: 3, clientX: x, clientY: y, button: -1, buttons: down, movementX: 0, movementY: 0 };
                for (var k in more || {}) e[k] = more[k];
                return fire(stage, name, e);
            }
            function move(x, y, dx, dy) { return mouse("pointermove", x, y, { movementX: dx || 0, movementY: dy || 0 }); }
            function raw(x, y, dx, dy) { return mouse("pointerrawupdate", x, y, { movementX: dx || 0, movementY: dy || 0 }); }
            function press(button, x, y) {
                var first = !down;
                down |= BIT[button];
                mouse(first ? "pointerdown" : "pointermove", x, y, { button: button });
                return fire(stage, "mousedown", { button: button, buttons: down }).defaultPrevented;
            }
            function release(button, x, y) {
                down &= ~BIT[button];
                mouse(down ? "pointermove" : "pointerup", x, y, { button: button });
                return fire(stage, "mouseup", { button: button, buttons: down }).defaultPrevented;
            }
            function wheel(values) {
                var e = { clientX: 400, clientY: 250, deltaX: 0, deltaY: 0, deltaMode: 0, wheelDeltaX: 0, wheelDeltaY: 0, ctrlKey: false, shiftKey: false };
                for (var k in values) e[k] = values[k];
                return fire(stage, "wheel", e);
            }
            // Firefox on a Mac counts a wheel in lines of 18 pixels. Whoever reads a length before the unit gets pixels from both.
            var inLines = null;
            function wheelInLines(x, y) {
                inLines = null;
                window.addEventListener("wheel", function (e) {
                    var length = function (lines) { return { get: function () { inLines = !!inLines; return inLines ? lines / 2 : lines * 18; } }; };
                    Object.defineProperty(e, "deltaX", length(x));
                    Object.defineProperty(e, "deltaY", length(y));
                    Object.defineProperty(e, "deltaMode", { get: function () { if (inLines === null) inLines = true; return inLines ? 1 : 0; } });
                }, { capture: true, once: true });
                return wheel({ wheelDeltaX: x * -54, wheelDeltaY: y * -54 });
            }
            function key(name, code, more) {
                var e = { code: code, ctrlKey: false, repeat: false };
                for (var k in more || {}) e[k] = more[k];
                return fire(document.body, name, e);
            }

            var lockOn = null, requests = [], promises = true, front = true, captured = [];
            Object.defineProperty(document, "pointerLockElement", { get: function () { return lockOn; } });
            document.hasFocus = function () { return front; };
            document.exitPointerLock = function () { setTimeout(free, 5); };
            stage.requestPointerLock = function (how) {
                var one = { raw: !!(how && how.unadjustedMovement), then: function (yes, no) { one.no = no; } };
                requests.push(one);
                return promises ? one : undefined;
            };
            stage.setPointerCapture = function (id) {
                if (lockOn) throw new Error("InvalidStateError");
                captured.push(id);
            };
            function grant() { lockOn = stage; fire(stage, "lostpointercapture", { pointerType: "mouse" }); fire(document, "pointerlockchange"); }
            function free() { if (lockOn) { lockOn = null; fire(document, "pointerlockchange"); } }
            function refuse(name) {
                if (promises) requests[requests.length - 1].no({ name: name });
                fire(document, "pointerlockerror");
            }

            // The PC says that its pointer is hidden, and says it again when it is asked.
            function hide() { play.pointer({ type: "pointer", shown: false }); advance(150); play.pointer({ type: "pointer", shown: false }); }
            """;

        private const string Made = """

            var play = PlayMouse(stage, {
                plays: function () { return plays; }, counts: function () { return counts; }, keeps: function () { return keeps; }, place: place,
                say: function (m) { said.push(m); }, locked: function (on) { notes.push(on); }
            });
            advance(1000);
            """;

        /// <summary>A page on which the mouse was moved before, beside the
        /// picture.</summary>
        private static PageScript Stage(string device = "") =>
            new PageScript("play_mouse.js").Run(Browser + device + Made + "move(400, 10); advance(1000); news();");

        /// <summary>A game that hides its pointer, with the mouse locked by a
        /// press in the picture.</summary>
        private static PageScript Game(string device = "") =>
            Stage(device).Run("move(400, 250); hide(); press(0, 400, 250); grant(); release(0, 400, 250); advance(1000); news();");

        private const string Mac = "navigator.platform = 'MacIntel'; navigator.maxTouchPoints = 0; window.devicePixelRatio = 2;";
        private const string Safari = Mac + "navigator.vendor = 'Apple Computer, Inc.';";
        private const string ChromeOnAMac = Mac + "navigator.vendor = 'Google Inc.';";
        private const string FirefoxOnLinux = "navigator.platform = 'Linux x86_64'; navigator.userAgent = 'Mozilla/5.0 (X11; Linux x86_64; rv:162.0) Gecko/20100101 Firefox/162.0';";
        private const string FirefoxOnAndroid = "navigator.maxTouchPoints = 5; navigator.platform = 'Linux armv81'; navigator.userAgent = 'Mozilla/5.0 (X11; Linux x86_64; rv:162.0) Gecko/20100101 Firefox/162.0';";
        private const string IPad = "navigator.platform = 'MacIntel'; navigator.maxTouchPoints = 5; navigator.vendor = 'Apple Computer, Inc.';";

        private static string Said(PageScript page) => page.Json("news()");

        private static string At(int x, int y) => $$"""{"type":"mouse","x":{{x}},"y":{{y}}}""";

        private static string By(int dx, int dy) => $$"""{"type":"mouse","dx":{{dx}},"dy":{{dy}}}""";

        private static string Button(int button, bool on) => $$"""{"type":"button","button":{{button}},"on":{{(on ? "true" : "false")}}}""";

        private static string Wheel(int x, int y) => $$"""{"type":"wheel","x":{{x}},"y":{{y}}}""";

        private const string Ask = """{"type":"pointer"}""";
        private const string Hold = """{"type":"hold"}""";
        private const string LetGo = """{"type":"letGo"}""";
        private const string EscDown = """{"type":"key","code":"Escape","on":true}""";
        private const string EscUp = """{"type":"key","code":"Escape","on":false}""";

        private static string All(params string[] messages) => "[" + string.Join(",", messages) + "]";

        // ─────────────────────────────────────────────
        //  Pointing
        // ─────────────────────────────────────────────

        /// <summary>The PC's pointer goes where the mouse is in the picture, as
        /// far as its corners.</summary>
        [Fact]
        public void TheMouse_PointsOnThePc()
        {
            var page = Stage().Run("move(0, 25)");
            Assert.Equal(All(At(0, 0)), Said(page));
            page.Run("advance(10); move(799, 474)");
            Assert.Equal(All(At(65535, 65535)), Said(page));
            page.Run("advance(10); move(799, 25)");
            Assert.Equal(All(At(65535, 0)), Said(page));
        }

        /// <summary>Somebody opens the page while a game runs. A place would
        /// turn the view there, so the page asks the PC about its pointer first,
        /// and the first move waits for the answer. Without one it waits a
        /// quarter of a second. The first move after the page's menu does the
        /// same, whichever of its two events comes first.</summary>
        [Fact]
        public void TheFirstMove_WaitsForThePcsWord()
        {
            var page = new PageScript("play_mouse.js").Run(Browser + Made + "move(0, 25, 9, 0); advance(100); raw(799, 25, 9, 0)");
            Assert.Equal(All(Ask), Said(page));
            page.Run("play.pointer({ shown: true })");
            Assert.Equal(All(At(65535, 0)), Said(page));

            page.Run("play.letGo(); raw(0, 25, -9, 0); move(0, 25, -9, 0); advance(100); play.pointer({ shown: false })");
            Assert.Equal(All(Ask), Said(page));
            page.Run("raw(4, 25, 4, 0)");
            Assert.Equal(All(By(4, 0)), Said(page));
            page.Run("play.letGo(); raw(9, 25, 5, 0); move(9, 25, 5, 0); play.pointer({ shown: false })");
            Assert.Equal(All(Ask, By(5, 0)), Said(page));

            page = new PageScript("play_mouse.js").Run(Browser + Made + "move(0, 25); advance(240)");
            Assert.Equal(All(Ask), Said(page));
            page.Run("advance(20)");
            Assert.Equal(All(At(0, 0)), Said(page));
        }

        /// <summary>Beside the picture the mouse points at nothing. When it
        /// leaves the picture the PC's pointer goes to the edge there, where a
        /// hidden taskbar waits. The browser tells of no move beyond its window,
        /// only that the mouse has left.</summary>
        [Fact]
        public void BesideThePicture_NothingIsSaid()
        {
            var page = Stage().Run("move(400, 5)");
            Assert.Equal("[]", Said(page));
            page.Run("move(0, 460); advance(10); news(); move(0, 490)");
            Assert.Equal(All(At(0, 65535)), Said(page));
            page.Run("advance(10); move(300, 495); advance(10)");
            Assert.Equal("[]", Said(page));

            page.Run("move(770, 25); advance(10); news(); mouse('pointerleave', 830, -9)");
            Assert.Equal(All(At(65535, 0)), Said(page));
            Assert.False(page.Is("stage.classList.contains('steers')"));
        }

        /// <summary>A mouse tells its place a thousand times a second. The PC
        /// hears at most 250 of them, the last one among them, and the page
        /// does nothing while the mouse rests.</summary>
        [Fact]
        public void AFastMouse_SaysAtMost250PlacesASecond()
        {
            var page = Stage().Run("for (var i = 0; i < 1000; i++) { raw(i % 700, 200); advance(1); }");
            Assert.InRange(page.Number("said.length"), 200, 251);
            page.Run("raw(799, 474); advance(4)");
            Assert.Equal(At(65535, 65535), page.Json("said[said.length - 1]"));
            Assert.Equal(0, page.Number("Object.keys(timers).length"));
        }

        /// <summary>The browser's own pointer is not shown where the PC's is in
        /// the picture. It comes back beside the picture, over a game that hides
        /// its pointer, and when the picture is gone.</summary>
        [Fact]
        public void TwoPointers_AreNeverShown()
        {
            var page = Stage();
            Assert.False(page.Is("stage.classList.contains('steers')"));
            Assert.True(page.Run("move(400, 250)").Is("stage.classList.contains('steers')"));
            Assert.False(page.Run("play.pointer({ shown: false })").Is("stage.classList.contains('steers')"));
            Assert.True(page.Run("play.pointer({ shown: true })").Is("stage.classList.contains('steers')"));
            Assert.False(page.Run("advance(10); move(400, 5)").Is("stage.classList.contains('steers')"));
            Assert.False(page.Run("advance(10); move(400, 250); play.letGo()").Is("stage.classList.contains('steers')"));
        }

        // ─────────────────────────────────────────────
        //  Buttons
        // ─────────────────────────────────────────────

        /// <summary>A press lands where the mouse points, after the motion before
        /// it. While the button is down the page says so four times a second, and
        /// afterward it says nothing.</summary>
        [Fact]
        public void APress_ClicksWhereTheMousePoints()
        {
            var page = Stage().Run("move(0, 25); advance(1); move(500, 250); press(0, 799, 474)");
            Assert.Equal(All(At(0, 0), At(65535, 65535), Button(0, true)), Said(page));
            page.Run("advance(240)");
            Assert.Equal("[]", Said(page));
            page.Run("advance(20)");
            Assert.Equal(All(Hold), Said(page));
            page.Run("release(0, 799, 474)");
            Assert.Equal(All(Button(0, false)), Said(page));
            page.Run("advance(5000)");
            Assert.Equal("[]", Said(page));

            // The place goes over again, since somebody at the PC may have moved the pointer meanwhile.
            page.Run("press(0, 799, 474)");
            Assert.Equal(All(At(65535, 65535), Button(0, true)), Said(page));
        }

        /// <summary>All five buttons go over by the browser's numbers. The
        /// browser does not go back a page with the one at the side, and does not
        /// scroll with the middle one.</summary>
        [Fact]
        public void AllFiveButtons_WorkOnThePc()
        {
            var page = Stage().Run("move(0, 25); advance(10); news()");
            for (int button = 0; button < 5; button++)
            {
                Assert.True(page.Is($"press({button}, 0, 25)"));
                Assert.Equal(All(At(0, 0), Button(button, true)), Said(page));
                Assert.True(page.Is($"release({button}, 0, 25)"));
                Assert.Equal(All(Button(button, false)), Said(page));
            }
            // Whoever stops a pointerdown gets no mouseup, and the browser goes back a page.
            Assert.False(page.Is("mouse('pointerdown', 0, 25, { button: 3, buttons: 8 }).defaultPrevented"));
        }

        /// <summary>Two buttons at once, as for a middle click on a trackpad or
        /// both buttons in a game. The browser tells of the second one by a move.
        /// Chrome tells of it before the frame too.</summary>
        [Fact]
        public void TwoButtons_AreDownAtOnce()
        {
            var page = Stage().Run("move(0, 25); advance(10); press(0, 0, 25); news(); press(2, 0, 25)");
            Assert.Equal(All(At(0, 0), Button(2, true)), Said(page));
            page.Run("release(0, 0, 25)");
            Assert.Equal(All(Button(0, false)), Said(page));
            page.Run("advance(250); release(2, 0, 25); advance(1000)");
            Assert.Equal(All(Hold, Button(2, false)), Said(page));

            page.Run("press(0, 0, 25); news(); down = 5; mouse('pointerrawupdate', 0, 25, { button: 1 }); mouse('pointermove', 0, 25, { button: 1 })");
            Assert.Equal(All(At(0, 0), Button(1, true)), Said(page));
        }

        /// <summary>A drag goes on beside the picture, along its edge, and beside
        /// the window too: the page keeps the mouse until the button is
        /// up.</summary>
        [Fact]
        public void ADrag_GoesOnAtTheEdge()
        {
            var page = Stage().Run("press(0, 799, 474); news(); advance(10); move(-50, 474)");
            Assert.Equal("[3]", page.Json("captured"));
            Assert.Equal(All(At(0, 65535)), Said(page));
            page.Run("advance(10); move(900, -80); advance(10); release(0, 900, -80)");
            Assert.Equal(All(At(65535, 0), Button(0, false)), Said(page));
            page.Run("advance(10); move(900, -90); advance(10)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>A game shows its pointer while a button is down. The lock
        /// ends, and the drag goes on as one that began without it.</summary>
        [Fact]
        public void ADrag_GoesOnAfterTheLock()
        {
            var page = Game().Run("press(0, 400, 250); captured = []; play.pointer({ shown: true }); advance(150); play.pointer({ shown: true }); advance(20)");
            Assert.True(page.Is("lockOn === null"));
            Assert.Equal("[3]", page.Json("captured"));
            page.Run("news(); move(900, -80); advance(10); release(0, 900, -80)");
            Assert.Equal(All(At(65535, 0), Button(0, false)), Said(page));
        }

        /// <summary>A button that went down beside the picture or on a control of
        /// the page is not the PC's, also when it is dragged into the picture and
        /// another one goes down there.</summary>
        [Fact]
        public void APressBesideThePicture_StaysHere()
        {
            var page = Stage().Run("press(0, 400, 10); release(0, 400, 10)");
            Assert.Equal("[]", Said(page));
            page.Run("down = 1; move(0, 25); advance(10); news(); press(2, 0, 25)");
            Assert.Equal(All(At(0, 0), Button(2, true)), Said(page));
            page.Run("release(2, 0, 25); release(0, 0, 25)");
            Assert.Equal(All(Button(2, false)), Said(page));
        }

        /// <summary>The page did not hear that a button went up. The next move
        /// shows it, and the PC does not go on dragging.</summary>
        [Fact]
        public void AReleaseTheBrowserLost_IsFound()
        {
            var page = Stage().Run("press(0, 0, 25); news(); advance(10); down = 0; move(799, 25)");
            Assert.Equal(All(At(65535, 0), Button(0, false)), Said(page));
            // It went up and down again.
            page.Run("press(0, 0, 25); news(); down = 0; press(0, 0, 25)");
            Assert.Equal(All(At(0, 0), Button(0, false), Button(0, true)), Said(page));
        }

        /// <summary>The page keeps a click for itself, as it does with the one
        /// that starts its sound. The PC hears nothing of the mouse until every
        /// button is up.</summary>
        [Fact]
        public void AClickThatThePageKeeps_StaysHere()
        {
            var page = Stage().Run("keeps = true; press(0, 400, 250); keeps = false; move(0, 25); raw(9, 25); press(2, 9, 25); release(0, 9, 25); move(20, 25); release(2, 20, 25); advance(1000)");
            Assert.Equal("[]", Said(page));
            page.Run("move(0, 25); advance(10)");
            Assert.Equal(All(At(0, 0)), Said(page));
            // Another button makes no click.
            page.Run("keeps = true; press(2, 0, 25)");
            Assert.Equal(All(At(0, 0), Button(2, true)), Said(page));
        }

        /// <summary>A finger or a pen on the picture is no mouse where the
        /// browser makes touches of it, since js/play_input.js has them. A phone
        /// is never asked to tell of its fingers before the frame. Firefox on
        /// Android says that it is on a Linux PC when the user asks for the
        /// desktop's page.</summary>
        [Theory]
        [InlineData("touch", "")]
        [InlineData("pen", "")]
        [InlineData("pen", "navigator.platform = 'Win32'; navigator.userAgent = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:162.0) Gecko/20100101 Firefox/162.0';")]
        [InlineData("pen", FirefoxOnAndroid)]
        [InlineData("pen", IPad)]
        [InlineData("touch", FirefoxOnLinux)]
        public void AFingerAndAPen_AreNoMouse(string kind, string device)
        {
            var page = new PageScript("play_mouse.js").Run(Browser + device + Made + $$"""
                ["pointerdown", "pointermove", "pointerup"].forEach(function (name) {
                    mouse(name, 400, 250, { pointerType: "{{kind}}", button: 0, buttons: 1 });
                    advance(100);
                });
                """);
            Assert.Equal("[]", Said(page));
            Assert.False(page.Is("stage.listeners.some(function (l) { return l.name === 'pointerrawupdate'; })"));
            Assert.True(page.Run("move(400, 250)").Is("stage.listeners.some(function (l) { return l.name === 'pointerrawupdate'; })"));
            page.Run("advance(1000); news(); mouse('pointerrawupdate', 300, 250, { pointerType: 'touch', buttons: 1 }); advance(1000)");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>On a Mac and in Firefox on Linux no touches come of a pen.
        /// The browser tells of it as of a mouse, so it points and clicks as one.</summary>
        [Theory]
        [InlineData(ChromeOnAMac)]
        [InlineData(Mac)]
        [InlineData(FirefoxOnLinux)]
        public void APenWithoutTouches_IsAMouse(string device)
        {
            var page = Stage(device).Run("function pen(name, x, y, buttons, button) { mouse(name, x, y, { pointerType: 'pen', buttons: buttons, button: button }); } pen('pointermove', 0, 25, 0, -1)");
            Assert.Equal(All(At(0, 0)), Said(page));
            page.Run("advance(10); pen('pointerdown', 0, 25, 1, 0); advance(10); pen('pointerrawupdate', 799, 25, 1, -1)");
            Assert.Equal(All(At(0, 0), Button(0, true), At(65535, 0)), Said(page));
            page.Run("pen('pointermove', 799, 25, 1, -1); advance(10); pen('pointerup', 799, 25, 0, 0)");
            Assert.Equal(All(Button(0, false)), Said(page));
        }

        // ─────────────────────────────────────────────
        //  The wheel
        // ─────────────────────────────────────────────

        /// <summary>One notch is 120 on the PC, whatever browser it is and
        /// however far a notch scrolls on this device. A trackpad's way goes over
        /// as it is, 100 pixels to a notch.</summary>
        [Theory]
        [InlineData("deltaY: -100, wheelDeltaY: 120", 0, 120)]          // Chrome, away from the user
        [InlineData("deltaY: 100, wheelDeltaY: -120", 0, -120)]
        [InlineData("deltaY: 166.5, wheelDeltaY: -120", 0, -120)]       // five lines to a notch here
        [InlineData("deltaY: 48, wheelDeltaY: -120", 0, -120)]          // Firefox
        [InlineData("deltaY: 300, wheelDeltaY: -360", 0, -360)]         // three at once
        [InlineData("deltaX: 100, wheelDeltaX: -120", 120, 0)]          // tilted to the right
        [InlineData("deltaY: 3, deltaMode: 1, wheelDeltaY: undefined", 0, -120)]
        [InlineData("deltaY: -1, deltaMode: 2, wheelDeltaY: undefined", 0, 120)]
        [InlineData("deltaY: 100, wheelDeltaY: undefined", 0, -120)]
        [InlineData("deltaY: 10, wheelDeltaY: -10", 0, -12)]            // a trackpad in Windows' Chrome
        [InlineData("deltaY: 40, wheelDeltaY: -120", 0, -48)]           // one on a Mac and in Firefox
        [InlineData("deltaX: 100, wheelDeltaX: -120, shiftKey: true", 0, -120)]     // a Mac turns the wheel by Shift
        public void AWheel_CountsAsWindowsDoes(string values, int x, int y)
        {
            var page = Stage();
            Assert.True(page.Is("wheel({" + values + "}).defaultPrevented"));
            page.Run("move(400, 250)");
            Assert.Equal(Wheel(x, y), page.Json("said[1]"));
        }

        /// <summary>The user zoomed the page in the browser. Chrome counts less
        /// for a notch then, and many games do nothing for less than a whole one.
        /// The window tells how far the page is zoomed. Its border and a trackpad
        /// change nothing in that.</summary>
        [Theory]
        [InlineData(1920, 1536, "deltaY: 80, wheelDeltaY: -96", -120)]          // Chrome at 125 percent
        [InlineData(1920, 1536, "deltaY: -240, wheelDeltaY: 288", 360)]         // three at once
        [InlineData(1016, 909, "deltaY: 90.909, wheelDeltaY: -109", -120)]      // 110 percent, a small window
        [InlineData(1920, 2133, "deltaY: 111.111, wheelDeltaY: -133", -120)]    // 90 percent
        [InlineData(1920, 960, "deltaY: 48, wheelDeltaY: -120", -120)]          // Firefox at 200 percent
        [InlineData(1920, 1536, "deltaY: 10, wheelDeltaY: -10", -12)]           // a trackpad in Windows' Chrome
        [InlineData(1920, 1536, "deltaY: 32, wheelDeltaY: -96", -38)]           // one on a Mac
        public void AWheelOnAZoomedPage_HasWholeNotches(int window, int page, string values, int y)
        {
            var stage = Stage($"window.outerWidth = {window}; window.innerWidth = {page};").Run("move(400, 250); advance(10); news(); wheel({" + values + "})");
            Assert.Equal(All(Wheel(0, y)), Said(stage));
        }

        /// <summary>On a Mac the system makes a notch as long as it was fast.
        /// The PC gets one notch for each. A trackpad there and on an iPad, which
        /// says that it is a Mac, has its way.</summary>
        [Theory]
        [InlineData("0", "deltaY: 4.000244140625, wheelDeltaY: -12", -120)]     // Safari, a slow one
        [InlineData("0", "deltaY: 380.0244140625, wheelDeltaY: -1140", -120)]   // Safari, a fast one
        [InlineData("0", "deltaY: -4.000244140625, wheelDeltaY: 120", 120)]     // Chrome
        [InlineData("0", "deltaY: 5, wheelDeltaY: -15", -6)]
        [InlineData("5", "deltaY: 5.000244140625, wheelDeltaY: -15", -6)]
        public void AMacsWheel_IsOneNotchAtATime(string fingers, string values, int y)
        {
            var page = Stage($"navigator.platform = 'MacIntel'; navigator.maxTouchPoints = {fingers}; window.devicePixelRatio = 2;");
            page.Run("move(400, 250); advance(10); news(); wheel({" + values + "})");
            Assert.Equal(All(Wheel(0, y)), Said(page));
        }

        /// <summary>Firefox on a Mac says nothing of notches. It counts a wheel
        /// in lines, more of them when it was fast, and a trackpad in
        /// pixels.</summary>
        [Theory]
        [InlineData(0, 1, 0, -120)]
        [InlineData(0, -1, 0, 120)]
        [InlineData(0, 7, 0, -120)]
        [InlineData(1, 0, 120, 0)]
        public void AMacsWheelInFirefox_IsOneNotchAtATime(int linesX, int linesY, int x, int y)
        {
            var page = Stage(Mac).Run($"move(400, 250); advance(10); news(); wheelInLines({linesX}, {linesY})");
            Assert.Equal(All(Wheel(x, y)), Said(page));
        }

        /// <summary>Everywhere else the page reads how far the wheel turned
        /// before it reads the unit, and gets pixels from Firefox.</summary>
        [Theory]
        [InlineData("navigator.platform = 'Win32';")]
        [InlineData(FirefoxOnLinux)]
        [InlineData(FirefoxOnAndroid)]
        [InlineData(IPad)]
        public void OnlyAMac_IsAskedForTheUnitFirst(string device)
        {
            var page = Stage(device).Run("move(400, 250); wheelInLines(0, 1)");
            Assert.True(page.Is("inLines === false"));
        }

        /// <summary>A trackpad sends many small steps, each less than the PC can
        /// count. None of them is lost.</summary>
        [Fact]
        public void SmallStepsOfATrackpad_AddUp()
        {
            var page = Stage().Run("move(400, 250); advance(10); news(); for (var i = 0; i < 400; i++) wheel({ deltaX: 0.625, deltaY: -0.625 })");
            Assert.Equal(300, page.Number("said.reduce(function (sum, m) { return sum + m.y; }, 0)"));
            Assert.Equal(300, page.Number("said.reduce(function (sum, m) { return sum + m.x; }, 0)"));
            Assert.True(page.Is("said.every(function (m) { return m.x === Math.round(m.x) && m.y === Math.round(m.y); })"));
        }

        /// <summary>Two fingers that pinch on a trackpad come as a wheel with
        /// Ctrl. The page does not zoom, and nothing scrolls on the PC. With the
        /// Ctrl key down it is a wheel, and the PC's program zooms.</summary>
        [Fact]
        public void APinchOnATrackpad_GoesNowhere()
        {
            var page = Stage().Run("move(400, 250); advance(10); news()");
            Assert.True(page.Is("wheel({ deltaY: -2.5, ctrlKey: true }).defaultPrevented"));
            Assert.Equal("[]", Said(page));
            page.Run("key('keydown', 'ControlLeft', { ctrlKey: true })");
            Assert.True(page.Is("wheel({ deltaY: -100, wheelDeltaY: 120, ctrlKey: true }).defaultPrevented"));
            Assert.Equal(All(Wheel(0, 120)), Said(page));
            page.Run("key('keyup', 'ControlLeft'); wheel({ deltaY: -2.5, ctrlKey: true })");
            Assert.Equal("[]", Said(page));
        }

        /// <summary>The wheel turns where the mouse points, after the motion
        /// before it. Beside the picture it turns nothing, and Ctrl does not zoom
        /// the page there either.</summary>
        [Fact]
        public void TheWheel_TurnsInThePictureAlone()
        {
            var page = Stage().Run("move(0, 25); advance(1); move(799, 25); wheel({ clientX: 799, clientY: 25, deltaY: 100, wheelDeltaY: -120 })");
            Assert.Equal(All(At(0, 0), At(65535, 0), Wheel(0, -120)), Said(page));
            Assert.True(page.Is("wheel({ clientX: 400, clientY: 10, deltaY: 100, wheelDeltaY: -120, ctrlKey: true }).defaultPrevented"));
            page.Run("wheel({ clientX: 400, clientY: 10, deltaY: 100, wheelDeltaY: -120 })");
            Assert.Equal("[]", Said(page));
        }

        // ─────────────────────────────────────────────
        //  A game that hides the pointer
        // ─────────────────────────────────────────────

        /// <summary>The PC's pointer is hidden, so the next press in the picture
        /// locks the mouse. The game gets the press, and from then on how far the
        /// mouse goes, without the acceleration of this device.</summary>
        [Fact]
        public void AGameThatHidesItsPointer_LocksTheMouseAtAPress()
        {
            var page = Stage().Run("move(400, 250); hide(); move(410, 250, 10, 0); advance(10); news()");
            Assert.Equal(0, page.Number("requests.length"));
            page.Run("press(0, 410, 250)");
            Assert.Equal(All(Button(0, true)), Said(page));
            Assert.Equal("[true]", page.Json("requests.map(function (r) { return r.raw; })"));
            Assert.Equal("[]", page.Json("notes"));

            // The button stays down when the browser takes the mouse out of the page's hands.
            page.Run("grant(); move(410, 250, 5, -3)");
            Assert.Equal(All(By(5, -3)), Said(page));
            Assert.Equal("[true]", page.Json("notes"));
            page.Run("advance(250); release(0, 410, 250)");
            Assert.Equal(All(Hold, Button(0, false)), Said(page));
            Assert.Equal(1, page.Number("requests.length"));
        }

        /// <summary>The motion goes over in whole counts. What is left of one
        /// goes with the next, so a slow hand turns the view as far as a fast
        /// one. The same motion told twice counts once.</summary>
        [Fact]
        public void ManySmallMoves_LoseNothing()
        {
            var page = Game().Run("""
                for (var i = 0; i < 1000; i++) {
                    raw(400, 250, 0.25, -0.75);
                    if (i % 16 === 15) move(400, 250, 4, -12);
                    advance(1);
                }
                advance(10);
                """);
            Assert.Equal(250, page.Number("said.reduce(function (sum, m) { return sum + m.dx; }, 0)"));
            Assert.Equal(-750, page.Number("said.reduce(function (sum, m) { return sum + m.dy; }, 0)"));
            Assert.True(page.Is("said.every(function (m) { return m.dx === Math.round(m.dx) && m.dy === Math.round(m.dy); })"));
            Assert.InRange(page.Number("said.length"), 100, 251);
            Assert.Equal(0, page.Number("Object.keys(timers).length"));

            // A button does not overtake the motion before it.
            page.Run("news(); raw(400, 250, 1, 0); raw(400, 250, 7, 0); press(2, 400, 250)");
            Assert.Equal(All(By(1, 0), By(7, 0), Button(2, true)), Said(page));
        }

        /// <summary>Safari joins several moves into one event, and gives it the
        /// distance of the last one alone. The parts have the system's
        /// acceleration in them, whatever the page asked for, and the event has
        /// it only when the page did not ask for motion without it.</summary>
        [Fact]
        public void MovesThatSafariJoined_AllCount()
        {
            var page = Game(Safari).Run("""
                var without = requests[0].raw;
                mouse("pointermove", 400, 250, { movementX: without ? 2 : 4, movementY: without ? 0 : 1, getCoalescedEvents: function () {
                    return [{ movementX: 3, movementY: 2 }, { movementX: 4, movementY: 1 }];
                } });
                """);
            Assert.Equal(All(By(7, 3)), Said(page));
        }

        /// <summary>Chrome and Firefox give a joined event the distance of all
        /// its moves, and the parts do not count again. Over plain HTTP Chrome
        /// has no parts. The motion comes without the system's acceleration, on a
        /// Mac too.</summary>
        [Theory]
        [InlineData("navigator.platform = 'Win32'; navigator.vendor = 'Google Inc.';")]
        [InlineData(ChromeOnAMac)]
        [InlineData(Mac)]
        [InlineData(FirefoxOnLinux)]
        public void MovesThatOthersJoined_CountOnce(string device)
        {
            var page = Game(device).Run("""
                mouse("pointermove", 400, 250, { movementX: 7, movementY: 3, getCoalescedEvents: function () {
                    return [{ movementX: 3, movementY: 2 }, { movementX: 4, movementY: 1 }];
                } });
                """);
            Assert.True(page.Is("requests[0].raw"));
            Assert.Equal(All(By(7, 3)), Said(page));
            page.Run("advance(10); move(400, 250, 5, -3)");
            Assert.Equal(All(By(5, -3)), Said(page));
        }

        /// <summary>Firefox 140 to 147 tells of a move before the frame, and says
        /// that it went nowhere. How far it went comes with the frame.</summary>
        [Fact]
        public void AMoveThatWentNowhere_IsNotTheMotion()
        {
            var page = Game().Run("raw(400, 250, 0, 0); move(400, 250, 7, -2); advance(10); raw(400, 250, 0, 0); move(400, 250, 1, 0)");
            Assert.Equal(All(By(7, -2), By(1, 0)), Said(page));
        }

        /// <summary>A game takes a place for a wild turn of the view. So a
        /// hidden pointer hears how far the mouse goes, before the lock and in a
        /// browser without one, as on an iPad. A press there clicks where the
        /// game's own pointer is.</summary>
        [Fact]
        public void AHiddenPointer_NeverJumps()
        {
            var page = Stage("stage.requestPointerLock = undefined;").Run("move(400, 250); hide(); advance(10); news(); move(420, 240, 20, -10)");
            Assert.Equal(All(By(20, -10)), Said(page));
            page.Run("advance(10); press(0, 420, 240); release(0, 420, 240); advance(10); move(425, 240, 5, 0)");
            Assert.Equal(All(Button(0, true), Button(0, false), By(5, 0)), Said(page));
            // Beside the picture it turns nothing.
            page.Run("advance(10); move(425, 10, 0, -230); advance(10); news(); move(425, 5, 0, -5); advance(10)");
            Assert.Equal("[]", Said(page));
            // It is shown again, and points. How far the mouse went just before does not move it away from there.
            page.Run("move(420, 240, 0, 230); news(); move(799, 474, 379, 234); play.pointer({ shown: true })");
            Assert.Equal(All(At(65535, 65535)), Said(page));
        }

        /// <summary>Linux and Android have no motion without the acceleration of
        /// the system. The browser says so by a promise, an older one by an event.
        /// The page asks once more without it, and does not ask for it
        /// again.</summary>
        [Theory]
        [InlineData("true")]
        [InlineData("false")]
        public void WithoutRawMotion_TheMouseLocksAnyway(string promises)
        {
            var page = Stage("promises = " + promises + ";").Run("move(400, 250); hide(); press(0, 400, 250); refuse('NotSupportedError')");
            Assert.Equal("[true,false]", page.Json("requests.map(function (r) { return r.raw; })"));
            page.Run("grant(); release(0, 400, 250); free(); advance(2000); press(0, 400, 250)");
            Assert.Equal("[true,false,false]", page.Json("requests.map(function (r) { return r.raw; })"));
        }

        /// <summary>For more than a second after Esc Chrome locks no mouse. A
        /// press in that time locks it when the time is over. A browser that
        /// refuses for another reason is not asked again until the next
        /// press.</summary>
        [Fact]
        public void APressSoonAfterEsc_LocksALittleLater()
        {
            var page = Game().Run("free(); advance(500); press(0, 400, 250)");
            Assert.Equal(2, page.Number("requests.length"));
            page.Run("refuse('SecurityError'); release(0, 400, 250); advance(790)");
            Assert.Equal(2, page.Number("requests.length"));
            page.Run("advance(20)");
            Assert.Equal(3, page.Number("requests.length"));
            page.Run("refuse('NotAllowedError'); advance(10000)");
            Assert.Equal(3, page.Number("requests.length"));
        }

        /// <summary>The game opens its inventory and shows its pointer. The mouse
        /// is free again a moment later, points in the picture, and no Esc goes
        /// over. When the inventory closes, the mouse locks without another
        /// click.</summary>
        [Fact]
        public void ThePointerIsShownAgain_AndTheLockEnds()
        {
            var page = Game().Run("play.pointer({ shown: true }); advance(140)");
            Assert.Equal("[]", Said(page));
            page.Run("advance(10)");
            Assert.Equal(All(Ask), Said(page));
            Assert.True(page.Is("lockOn === stage"));
            page.Run("play.pointer({ shown: true }); advance(10)");
            Assert.True(page.Is("lockOn === null"));
            Assert.Equal("[true,false]", page.Json("notes"));
            page.Run("advance(1000); move(799, 474)");
            Assert.Equal(All(At(65535, 65535)), Said(page));

            page.Run("hide()");
            Assert.Equal(2, page.Number("requests.length"));
            page.Run("grant(); news(); move(799, 474, 6, 0)");
            Assert.Equal(All(By(6, 0)), Said(page));
        }

        /// <summary>A game shows its pointer for a moment between two menus, or
        /// hides it for a moment on the desktop. The lock neither ends nor begins,
        /// also when the PC says the second change only when it is
        /// asked.</summary>
        [Fact]
        public void AFlickeringPointer_ChangesNothing()
        {
            var page = Game().Run("play.pointer({ shown: true }); advance(50); play.pointer({ shown: false }); advance(3000)");
            Assert.True(page.Is("lockOn === stage"));
            page.Run("play.pointer({ shown: true }); advance(150); play.pointer({ shown: false }); advance(3000)");
            Assert.True(page.Is("lockOn === stage"));

            page = Stage().Run("press(0, 400, 250); release(0, 400, 250); play.pointer({ shown: false }); advance(150); play.pointer({ shown: true }); advance(3000)");
            Assert.Equal(0, page.Number("requests.length"));
        }

        /// <summary>A click on Resume in a game's menu hides the pointer, and the
        /// mouse locks without a second click. Long after a press, and with the
        /// mouse beside the picture, it does not.</summary>
        [Fact]
        public void AClickOnResume_LocksTheMouse()
        {
            var page = Stage().Run("press(0, 400, 250); release(0, 400, 250); advance(300); hide()");
            Assert.Equal(1, page.Number("requests.length"));
            page = Stage().Run("press(0, 400, 250); release(0, 400, 250); advance(2500); hide()");
            Assert.Equal(0, page.Number("requests.length"));
            page = Stage().Run("press(0, 400, 250); release(0, 400, 250); advance(10); move(400, 5); hide()");
            Assert.Equal(0, page.Number("requests.length"));
        }

        // ─────────────────────────────────────────────
        //  Esc
        // ─────────────────────────────────────────────

        /// <summary>Esc frees the mouse, and Chrome and Firefox keep it from the
        /// page. The game gets it all the same, once, and long enough to notice.
        /// The mouse stays free until the next press.</summary>
        [Fact]
        public void Esc_GoesToTheGameToo()
        {
            var page = Game().Run("free(); advance(60)");
            Assert.Equal(All(EscDown), Said(page));
            Assert.Equal("[true,false]", page.Json("notes"));
            page.Run("advance(100)");
            Assert.Equal(All(EscUp), Said(page));
            page.Run("advance(5000)");
            Assert.Equal("[]", Said(page));

            page.Run("play.pointer({ shown: true }); advance(500); hide(); advance(5000)");
            Assert.Equal(1, page.Number("requests.length"));
            page.Run("press(0, 400, 250)");
            Assert.Equal(2, page.Number("requests.length"));
        }

        /// <summary>A game shows its pointer for its inventory and hides it
        /// again, and the lock comes back by itself. Esc frees the mouse after
        /// that too, until the next press.</summary>
        [Fact]
        public void EscAfterALockThatCameBack_FreesTheMouse()
        {
            var page = Game().Run("play.pointer({ shown: true }); advance(150); play.pointer({ shown: true }); advance(10); move(400, 250); requests = []; hide()");
            Assert.Equal(1, page.Number("requests.length"));
            page.Run("grant(); advance(1000); requests = []; free(); for (var i = 0; i < 30; i++) { advance(100); move(400 + i, 250); play.pointer({ shown: false }); }");
            Assert.Equal(0, page.Number("requests.length"));
        }

        /// <summary>Chrome gives the page the repeats of an Esc that stays down.
        /// They do not open the game's menu a second time. The next Esc is the
        /// page's again.</summary>
        [Fact]
        public void AnEscHeldDown_GoesOverOnce()
        {
            var page = Game().Run("var heard = 0; document.addEventListener('keydown', function () { heard++; }); free(); advance(500); news()");
            Assert.True(page.Is("key('keydown', 'Escape', { repeat: true }).defaultPrevented"));
            Assert.Equal(0, page.Number("heard"));
            page.Run("key('keyup', 'Escape')");
            Assert.False(page.Is("key('keydown', 'Escape').defaultPrevented"));
            Assert.Equal(1, page.Number("heard"));
            Assert.Equal("[]", Said(page));
        }

        /// <summary>No Esc goes over from here when the page heard it itself, as
        /// in Safari, and in full screen with the keyboard locked too, where it
        /// has to stay down for a second and a half. Neither does one when
        /// another window came to the front, and when a finger ended the lock, as
        /// in Firefox.</summary>
        [Theory]
        [InlineData("key('keydown', 'Escape'); key('keyup', 'Escape'); free()")]
        [InlineData("key('keydown', 'Escape'); advance(1500); free()")]
        [InlineData("front = false; free()")]
        [InlineData("free(); play.letGo()")]
        [InlineData("free(); touch(document.body, 'touchstart', [[1, 10, 10]])")]
        public void ALockThatEndsOtherwise_SendsNoEsc(string end)
        {
            var page = Game().Run(end + "; advance(5000)");
            Assert.Equal("[]", Said(page));
            Assert.Equal("[true,false]", page.Json("notes"));
        }

        // ─────────────────────────────────────────────
        //  Letting go
        // ─────────────────────────────────────────────

        /// <summary>The menu opens or another window comes to the front while a
        /// button is down. The PC lets go at once and hears nothing more of that
        /// button. With the next move the page asks again whether the PC's pointer
        /// is to be seen.</summary>
        [Fact]
        public void LettingGo_EndsThePress()
        {
            var page = Stage().Run("play.letGo()");
            Assert.Equal("[]", Said(page));
            page.Run("press(0, 400, 250); news(); play.letGo(); play.letGo()");
            Assert.Equal(All(LetGo), Said(page));
            page.Run("advance(2000); move(0, 25); play.pointer({ shown: true })");
            Assert.Equal(All(Ask, At(0, 0)), Said(page));
            page.Run("release(0, 0, 25); advance(2000)");
            Assert.Equal("[]", Said(page));
            page.Run("press(0, 0, 25)");
            Assert.Equal(All(At(0, 0), Button(0, true)), Said(page));
        }

        /// <summary>The page lets go of a locked mouse. It is free again, and no
        /// Esc goes over. A lock that the browser gives only afterward ends at
        /// once, without a word.</summary>
        [Fact]
        public void LettingGo_EndsTheLock()
        {
            var page = Game().Run("press(0, 400, 250); news(); play.letGo(); advance(5000)");
            Assert.True(page.Is("lockOn === null"));
            Assert.Equal(All(LetGo), Said(page));
            Assert.Equal("[true,false]", page.Json("notes"));

            page = Stage().Run("move(400, 250); hide(); press(0, 400, 250); release(0, 400, 250); play.letGo(); news(); grant(); advance(5000)");
            Assert.True(page.Is("lockOn === null"));
            Assert.Equal("[]", Said(page));
            Assert.Equal("[]", page.Json("notes"));
            page.Run("press(0, 400, 250); grant(); advance(1000)");
            Assert.True(page.Is("lockOn === stage"));
        }

        /// <summary>Another window came to the front while Esc was down, and the
        /// page never heard it go up. The next one goes to the game all the
        /// same.</summary>
        [Fact]
        public void LettingGo_ForgetsAnEsc()
        {
            var page = Game().Run("key('keydown', 'Escape'); play.letGo(); advance(5000); press(0, 400, 250); grant(); release(0, 400, 250); advance(1000); news(); free(); advance(60)");
            Assert.Equal(All(EscDown), Said(page));
        }

        /// <summary>The page lets go while the Esc from here is still down on the
        /// PC. It goes up there too.</summary>
        [Fact]
        public void LettingGo_EndsTheEsc()
        {
            var page = Game().Run("free(); advance(60); news(); play.letGo(); advance(5000)");
            Assert.Equal(All(LetGo), Said(page));
        }

        /// <summary>The user at the PC takes the right back, or the menu lies over
        /// the picture. The PC hears nothing, the lock ends, and the browser does
        /// with a click and with the wheel what it always does.</summary>
        [Theory]
        [InlineData("counts = false;")]
        [InlineData("plays = false;")]
        public void WithoutTheRight_NothingGoesOver(string taken)
        {
            var page = Game().Run(taken + "move(400, 250, 5, 5); advance(1000)");
            Assert.True(page.Is("lockOn === null"));
            Assert.False(page.Is("press(3, 400, 250)"));
            Assert.False(page.Is("release(3, 400, 250)"));
            Assert.False(page.Is("wheel({ deltaY: 100, wheelDeltaY: -120 }).defaultPrevented"));
            Assert.False(page.Is("fire(stage, 'gesturestart').defaultPrevented"));
            page.Run("raw(300, 250, 5, 5); hide(); advance(1000)");
            Assert.Equal("[]", Said(page));
            Assert.Equal(1, page.Number("requests.length"));
        }
    }
}
