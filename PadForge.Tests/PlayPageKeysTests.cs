namespace PadForge.Tests
{
    /// <summary>
    /// The keys of Remote Play's page, js/play_keys.js by itself: what is
    /// typed on a phone stands on the PC, the row has the keys a phone lacks,
    /// an attached keyboard acts by the places of its keys, and no key stays
    /// down.
    /// </summary>
    public class PlayPageKeysTests
    {
        /// <summary>The page on a device of the given kind, 390 by 700. Its
        /// field and its row are closed.</summary>
        private static PageScript Page(string platform = "Linux armv8l", int fingers = 0) => new PageScript("play_keys.js").Run($$"""
            navigator.platform = "{{platform}}"; navigator.maxTouchPoints = {{fingers}};
            var picture = document.body.appendChild(new Node()), menu = document.body.appendChild(new Node());
            var field = document.body.appendChild(new Node()), row = document.body.appendChild(new Node({ left: 0, top: 0, width: 390, height: 56 }));
            row.hidden = true;
            field.setSelectionRange = function (from, to) { this.selectionStart = from; this.selectionEnd = to; };
            var view = window.visualViewport = new Node();
            view.width = 390; view.height = 700;

            var plays = true, counts = true, rows = [], chords = 0;
            var keys = PlayKeys(field, row, {
                plays: function () { return plays; }, counts: function () { return counts; }, say: function (m) { said.push(m); },
                chord: function () { chords++; }, changed: function (open, top) { rows.push(open ? top : null); }
            });
            // What went to the PC, short: +KeyA is down, -KeyA is up, and text stands in quotes.
            function told() {
                return news().map(function (m) { return m.type === "key" ? (m.on ? "+" : "-") + m.code : m.type === "text" ? "'" + m.text + "'" : m.type; }).join(" ");
            }

            // What stands in a text box on the PC after all that was said since the last news.
            var box = "";
            function stands() {
                news().forEach(function (m) {
                    if (m.type === "text") box += m.text;
                    else if (m.code === "Backspace" && m.on) box = box.slice(0, -1);
                });
                return box;
            }

            // The phone's keyboard changes the field, and the page hears of it afterward.
            function put(text, kind) { field.value = text; fire(field, "input", { inputType: kind || "insertText" }); }
            function add(text) { put(field.value + text); }
            function erase(count) { put(field.value.slice(0, field.value.length - count), "deleteContentBackward"); }
            // It slides in and takes a part of the screen.
            function room(height, width) { view.width = width || 390; view.height = height; fire(view, "resize", {}, true); }

            // The row's keys, and what a finger does on one.
            var caps = [];
            row.children.forEach(function (group) { caps = caps.concat(group.children); });
            function cap(name) { return caps.filter(function (c) { return (c.getAttribute("aria-label") || c.textContent).split(",")[0] === name; })[0]; }
            function tap(name) { fire(cap(name), "pointerdown"); fire(cap(name), "pointerup"); click(cap(name)); }
            // A browser moves the focus between the press and the click, unless the page prevents it.
            function click(node) {
                if (!fire(node, "mousedown").defaultPrevented && document.activeElement !== document.body) document.activeElement.blur();
                fire(node, "click");
            }

            // An attached keyboard. It knows its own Ctrl, Alt, Shift and Windows keys.
            var flags = { ctrlKey: false, altKey: false, shiftKey: false, metaKey: false }, altGraph = false;
            function board(name, code, key, more) {
                var flag = (/^(Control|Alt|Shift|Meta)/.exec(code) || [])[0];
                if (key === "AltGraph") altGraph = name === "keydown";
                else if (flag) flags[{ Control: "ctrlKey", Alt: "altKey", Shift: "shiftKey", Meta: "metaKey" }[flag]] = name === "keydown";
                var values = { code: code, key: key, keyCode: 65, repeat: false, isComposing: false, getModifierState: function (m) { return m === "AltGraph" && altGraph; } };
                for (var f in flags) values[f] = flags[f];
                for (var m in more || {}) values[m] = more[m];
                return fire(document.activeElement, name, values);
            }
            function hit(code, key, more) { return board("keydown", code, key || code, more); }
            function lift(code, key, more) { return board("keyup", code, key || code, more); }
            function strike(code, key) { hit(code, key); lift(code, key); }
            """);

        /// <summary>What a Windows browser says at a key that types something
        /// with AltGr: neither Ctrl nor Alt is down, also when those two are,
        /// and not AltGr.</summary>
        private const string WithAltGr = "ctrlKey: false, altKey: false, getModifierState: function (m) { return m === 'AltGraph'; }";

        /// <summary>A browser with the keyboard lock. <c>refuses</c> makes it say
        /// no.</summary>
        private const string Lock = """
            var asked = [], refuses = false;
            navigator.keyboard = {
                lock: function () { asked.push("lock"); return { then: function (yes, no) { if (refuses) no(); else yes(); } }; },
                unlock: function () { asked.push("unlock"); }
            };
            """;

        private static string Told(PageScript page, string js) => page.Run(js).Text("told()");

        private static string Back(int times) => string.Join(" ", Enumerable.Repeat("+Backspace -Backspace", times));

        private static PageScript Open(string platform = "Linux armv8l", int fingers = 0) => Page(platform, fingers).Run("keys.toggle(); room(400)");

        // ─────────────────────────────────────────────
        //  The phone's keyboard
        // ─────────────────────────────────────────────

        /// <summary>What is typed on the phone stands on the PC at once, in
        /// the words of the brief.</summary>
        [Fact]
        public void TypedLetters_StandOnThePc()
        {
            var page = Open();
            page.Run("add('d'); add('oom')");
            Assert.Equal("""[{"type":"text","text":"d"},{"type":"text","text":"oom"}]""", page.Json("news()"));
            page.Run("add('\\n')");
            Assert.Equal("""[{"type":"key","code":"Enter","on":true},{"type":"key","code":"Enter","on":false}]""", page.Json("news()"));

            // Several lines at once, as from the clipboard.
            Assert.Equal("'one' +Enter -Enter 'two'", Told(page, "add('one\\ntwo')"));
            // And a letter that is two of JavaScript's stays whole.
            Assert.Equal("'\U0001F3AE'", Told(page, "add('\U0001F3AE')"));
            Assert.Equal("+Backspace -Backspace '\U0001F3AF'", Told(page, "put(field.value.slice(0, -2) + '\U0001F3AF')"));
        }

        /// <summary>The phone corrects a word at the space after it. The PC
        /// gets as many Backspaces as it takes and the right rest.</summary>
        [Fact]
        public void ACorrectedWord_IsCorrectedOnThePc()
        {
            var page = Open();
            Assert.Equal("'teh'", Told(page, "add('teh')"));
            Assert.Equal("+Backspace -Backspace +Backspace -Backspace 'he'", Told(page, "put(field.value.slice(0, -3) + 'the', 'insertReplacementText')"));
            Assert.Equal("' '", Told(page, "add(' ')"));
        }

        /// <summary>The user takes back a few letters that the PC had and types
        /// the next word at once. The phone corrects it, and the PC has the
        /// whole right word, also where the wrong one ended the same.</summary>
        [Theory]
        [InlineData("hte", "the")]
        [InlineData("im", "I'm")]
        [InlineData("thier", "their")]
        [InlineData("recieve", "receive")]
        public void AWordRightAfterABackspace_IsCorrectedWhole(string typed, string right)
        {
            for (int backspaces = 0; backspaces < 6; backspaces++)
            {
                var page = Open().Run($"for (var i = 0; i < {backspaces}; i++) erase(1); news(); '{typed}'.split('').forEach(add)");
                page.Run($"put(field.value.slice(0, -{typed.Length}) + \"{right}\", 'insertReplacementText'); add(' ')");
                Assert.Equal((backspaces, right + " "), (backspaces, page.Text("stands()")));
            }
        }

        /// <summary>After a few Backspaces the filler can end with a character
        /// that the phone takes for the beginning of the next word. A
        /// suggestion or a Backspace that goes by words takes it away with
        /// what was typed. It never stood on the PC, so the space before the
        /// word stays there.</summary>
        [Theory]
        [InlineData("so the", "'hte'.split('').forEach(add); put(field.value.slice(0, -4) + 'the', 'insertReplacementText')")]
        [InlineData("so ", "add('hte'); put(field.value.slice(0, -4), 'deleteWordBackward')")]
        [InlineData("so OK", "put(field.value.slice(0, -1) + 'OK', 'insertReplacementText')")]
        [InlineData("so hello", "add('hello'); put(field.value.slice(0, -6) + 'hello', 'insertReplacementText')")]
        public void FillerThatGoesWithAWord_IsNoBackspace(string after, string happens)
        {
            var page = Open().Run("box = 'so good'; for (var i = 0; i < 4; i++) erase(1);");
            Assert.EndsWith("0", page.Text("field.value"));
            Assert.Equal(after, page.Run(happens).Text("stands()"));
        }

        /// <summary>The caret was swiped to the beginning of the word that was
        /// typed last. Backspace takes the space there, which only the PC
        /// has.</summary>
        [Fact]
        public void BackspaceBeforeTheWord_TakesWhatThePcHasThere()
            => Assert.Equal("today", Open().Run("box = 'to '; add('day'); put(field.value.slice(0, -4) + 'day', 'deleteContentBackward')").Text("stands()"));

        /// <summary>What a phone does to more than the last word. A suggestion
        /// puts an emoji in place of a word and another one in place of an
        /// emoji, dictation corrects the sentence it has written, and a held
        /// Backspace goes by words.</summary>
        [Fact]
        public void LongerChanges_ComeOutTheSameOnThePc()
        {
            var page = Open().Run("var before = field.value; function all(text) { put(before + text, 'insertReplacementText'); }");
            Assert.Equal(Back(5) + " '\U0001F355'", Told(page, "all('so pizza'); news(); all('so \U0001F355')"));
            Assert.Equal(Back(1) + " '\u2764\uFE0F'", Told(page, "all('so \u2764\uFE0F')"));
            Assert.Equal(Back(3), Told(page, "all('so \u2764\uFE0F\U0001F44D\U0001F3FD '); news(); all('so ')"));
            Assert.Equal("so I can hear you now", page.Text("box = 'so '; all('so I can here you'); all('so I can hear you now'); stands()"));
        }

        /// <summary>One Backspace on the phone takes a whole emoji, and one on
        /// the PC does too: a flag, a keycap, a skin tone, and everybody in a
        /// family. A second one would go into the word before it. An accent
        /// that is a character of its own goes alone.</summary>
        [Theory]
        [InlineData(1, "\U0001F600")]
        [InlineData(1, "\u2764\uFE0F")]
        [InlineData(1, "\U0001F44D\U0001F3FD")]
        [InlineData(1, "\U0001F1FA\U0001F1F8")]
        [InlineData(2, "\U0001F1FA\U0001F1F8\U0001F1EC\U0001F1E7")]
        [InlineData(1, "1\uFE0F\u20E3")]
        [InlineData(1, "\U0001F468\u200D\U0001F469\u200D\U0001F467")]
        [InlineData(1, "\U0001F9D1\U0001F3FD\u200D\u2695\uFE0F")]
        [InlineData(1, "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F")]
        [InlineData(1, "\u8FBB\U000E0100")]
        [InlineData(2, "e\u0301")]
        public void AnEmoji_IsOneBackspaceOnThePc(int presses, string typed)
        {
            var page = Open().Run($"add('so'); var before = field.value; add('{typed}'); news()");
            Assert.Equal(Back(presses), Told(page, "put(before, 'deleteContentBackward')"));
        }

        /// <summary>Another skin tone for an emoji that stands there already
        /// is another emoji.</summary>
        [Fact]
        public void AnotherSkinTone_TakesTheWholeEmoji()
            => Assert.Equal("+Backspace -Backspace '\U0001F44D\U0001F3FF'", Told(Open().Run("var before = field.value; add('\U0001F44D\U0001F3FD'); news()"),
                "put(before + '\U0001F44D\U0001F3FF', 'insertReplacementText')"));

        /// <summary>Backspace works where nothing was typed on the phone,
        /// because there may be a text on the PC. A key that is held never
        /// comes to an end, and nothing of the filler reaches the PC.</summary>
        [Fact]
        public void Backspace_WorksInAnEmptyField()
        {
            // Android can call it a composition.
            var page = Open();
            Assert.Equal("+Backspace -Backspace", Told(page, "put(field.value.slice(0, -1), 'insertCompositionText')"));
            for (int i = 0; i < 500; i++) Assert.Equal("+Backspace -Backspace", Told(page, "erase(1)"));
            // A phone goes over to whole words, of which one is five characters here.
            page.Run("advance(1000)");
            for (int i = 0; i < 100; i++) Assert.Equal(5, page.Run("erase(/0\\n*$/.exec(field.value)[0].length)").Number("news().length / 2"));

            // The next word begins on a line of its own again once nobody types.
            page.Run("keys.letGo(); erase(4)");
            Assert.EndsWith("0", page.Text("field.value"));
            Assert.EndsWith("\n", page.Run("advance(1000)").Text("field.value"));
            Assert.Equal("'x'", Told(page, "news(); add('x')"));
        }

        /// <summary>The caret was swiped into the filler, to the left or back
        /// to the right. A letter is typed there and Backspace is held. Each
        /// one counts, and it never comes to an end there either.</summary>
        [Theory]
        [InlineData(52)]
        [InlineData(151)]
        [InlineData(152)]
        [InlineData(154)]
        public void BackspaceInsideTheFiller_NeverComesToAnEnd(int place)
        {
            var page = Open().Run($$"""
                var at = {{place}};
                function letter() { put(field.value.slice(0, at) + "x" + field.value.slice(at)); at++; }
                function back() {
                    if (!at) return;
                    var left = field.value.slice(0, at - 1) + field.value.slice(at);
                    put(left, "deleteContentBackward");
                    at = field.value === left ? at - 1 : field.selectionStart;
                }
                """);
            Assert.Equal("'x'", Told(page, "letter()"));
            for (int i = 0; i < 300; i++) Assert.Equal((i, Back(1)), (i, Told(page, "back()")));

            page.Run("keys.letGo(); at = 150; letter(); news()");
            for (int i = 1; i < 5; i++) Assert.Equal((i, Back(1)), (i, Told(page, $"at = 151 + {i}; back()")));
        }

        /// <summary>The caret can stand inside the filler, where a swipe over
        /// the space bar took it. The PC's caret did not move. So what is typed
        /// there goes behind what the PC has, and nothing that follows it in
        /// the field does.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("so ")]
        public void TypedInsideTheFiller_OnlyTheNewIsSent(string before)
        {
            var page = Open().Run($"add('{before}'); var front = field.value.slice(0, 152), rest = field.value.slice(152); function inside(text) {{ put(front + text + rest); }}");
            Assert.Equal("'x'", Told(page, "news(); inside('x')"));
            Assert.Equal("+Backspace -Backspace", Told(page, "inside('')"));
            // A word grows there and is corrected as anywhere, also when a composition ends in between.
            Assert.Equal(before + "hte", page.Text("stands(); box = '" + before + "'; inside('h'); inside('ht'); inside('hte'); fire(field, 'compositionend'); stands()"));
            Assert.Equal(before + "the ", page.Text("inside('the'); inside('the '); stands()"));
            Assert.Equal("+Enter -Enter", Told(page, "inside('the \\n')"));
        }

        /// <summary>A number is typed there in front of a 0 of the filler, and
        /// the last 0 of the number is told from that one.</summary>
        [Fact]
        public void ANumberInsideTheFiller_IsCorrectedWhole()
        {
            var page = Open().Run("var front = field.value.slice(0, 155), rest = field.value.slice(155); function inside(text) { put(front + text + rest); }");
            Assert.Equal("0", page.Text("rest.charAt(0)"));
            Assert.Equal("10th", page.Text("inside('1'); inside('10'); inside('10th'); stands()"));
        }

        /// <summary>Something was typed elsewhere after a word, and a suggestion
        /// makes that word shorter. On the PC the caret stands behind the other
        /// text, which stays whole.</summary>
        [Fact]
        public void AnOlderWordThatGetsShorter_TakesNothingFromThePc()
        {
            var page = Open().Run("add('cats'); put(field.value.slice(0, 150) + 'my ' + field.value.slice(150)); put(field.value.slice(0, -1), 'insertReplacementText')");
            Assert.Equal("catsmy ", page.Text("stands()"));
            Assert.Equal("catsmy !", page.Text("add('!'); stands()"));
        }

        /// <summary>The caret was swiped back into the word, or to its
        /// beginning. The PC gets the word as the phone has it.</summary>
        [Fact]
        public void TypedInsideAWord_ThePcGetsTheWholeWord()
        {
            var page = Open();
            Assert.Equal("hello", page.Text("add('helo'); put(field.value.slice(0, -1) + 'lo'); stands()"));
            Assert.Equal("Ohello", page.Text("put(field.value.slice(0, -5) + 'Ohello'); stands()"));
            Assert.Equal("Ohello!", page.Text("add('!'); stands()"));
        }

        /// <summary>A Japanese or Korean word is composed on the phone and
        /// stands on the PC as far as it is. Safari takes the word out of the
        /// field before it puts the final one in, and the PC sees nothing of
        /// that.</summary>
        [Fact]
        public void AComposedWord_GrowsOnThePc()
        {
            var page = Open("iPhone", 5);
            page.Run("""
                var before = field.value;
                function compose(text) { put(before + text, "insertCompositionText"); }
                fire(field, "compositionstart");
                """);
            Assert.Equal("'k'", Told(page, "compose('k')"));
            Assert.Equal("+Backspace -Backspace '\u304B'", Told(page, "compose('\u304B')"));
            Assert.Equal("'\u3093\u3058'", Told(page, "compose('\u304B\u3093\u3058')"));
            // The field is not filled again in the middle of a word, however long the user thinks.
            page.Run("advance(5000)");
            Assert.Equal("\u304B\u3093\u3058", page.Text("field.value.slice(before.length)"));
            Assert.Equal("", Told(page, "put(before, 'deleteCompositionText')"));
            Assert.Equal("+Backspace -Backspace +Backspace -Backspace +Backspace -Backspace '\u6F22\u5B57'", Told(page, "put(before + '\u6F22\u5B57', 'insertFromComposition'); fire(field, 'compositionend')"));

            // Korean: one syllable changes until the next begins.
            page.Run("before = field.value; fire(field, 'compositionstart')");
            Assert.Equal("'\u314E' +Backspace -Backspace '\uD558' +Backspace -Backspace '\uD55C'", Told(page, "compose('\u314E'); compose('\uD558'); compose('\uD55C'); fire(field, 'compositionend')"));

            // Taken back whole: the field says it with the end alone.
            page.Run("before = field.value; fire(field, 'compositionstart'); compose('\u3042'); news()");
            Assert.Equal("+Backspace -Backspace", Told(page, "put(before, 'deleteCompositionText'); fire(field, 'compositionend')"));
        }

        /// <summary>The user types a word, taps another box in the picture or
        /// moves on with a key, and only then the phone corrects the word. It
        /// stands somewhere else now, so nothing is deleted.</summary>
        [Theory]
        [InlineData("touch(picture, 'touchstart', [[1, 9, 9]]); touch(picture, 'touchend', [[1, 9, 9]])")]
        [InlineData("click(picture)")]
        [InlineData("tap('Right')")]
        [InlineData("tap('Ctrl')")]
        [InlineData("strike('Tab')")]
        [InlineData("add('\\n')")]
        public void ACorrectionAfterTheCaretMoved_DeletesNothing(string moves)
        {
            var page = Open();
            page.Run("var typed = field.value; add('teh');" + moves + "; news()");
            Assert.True(page.Is("field.value === typed"));
            Assert.DoesNotContain("Backspace", Told(page, "add(' ')"));
            Assert.True(page.Is("document.activeElement === field"));
        }

        /// <summary>A pasted book goes in pieces that a message can hold, and
        /// a long letter to a friend does not stay in the page.</summary>
        [Fact]
        public void ALongText_GoesInPieces()
        {
            var page = Open();
            page.Run("var book = new Array(1301).join('ab'); add(book)");
            Assert.True(page.Is("said.every(function (m) { return m.text.length <= 500; }) && said.map(function (m) { return m.text; }).join('') === book"));
            page.Run("news(); add(' '); advance(1000)");
            Assert.True(page.Is("field.value.length < 300"));
            Assert.Equal("'x'", Told(page, "news(); add('x')"));
        }

        /// <summary>Nothing that was typed stays in the page, where a browser
        /// keeps the fields of a tab for later.</summary>
        [Theory]
        [InlineData("add('\\n')")]
        [InlineData("keys.toggle()")]
        [InlineData("keys.letGo()")]
        public void WhatWasTyped_DoesNotStayInThePage(string ends)
        {
            var page = Open();
            page.Run("add('secret');" + ends);
            Assert.DoesNotContain("secret", page.Text("field.value"));
        }

        // ─────────────────────────────────────────────
        //  The row
        // ─────────────────────────────────────────────

        /// <summary>The row has the keys a phone lacks, and a tap presses
        /// one. It never takes the focus, or the keyboard would go.</summary>
        [Fact]
        public void ATapOnTheRow_PressesTheKey()
        {
            var page = Open();
            Assert.Equal("Esc Tab Windows Ctrl Alt Shift Delete Left Up Down Right Home End Page Up Page Down F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12",
                page.Text("caps.map(function (c) { return c.getAttribute('aria-label') || c.textContent; }).join(' ')"));
            Assert.Equal("+Escape -Escape +PageDown -PageDown +F11 -F11", Told(page, "tap('Esc'); tap('Page Down'); tap('F11')"));
            Assert.True(page.Is("document.activeElement === field"));
            // As a screen reader presses it.
            Assert.Equal("+Tab -Tab", Told(page, "fire(cap('Tab'), 'click')"));
            Assert.Equal("", Told(page, "advance(5000)"));
        }

        /// <summary>A finger that slides the row starts on some key. The
        /// browser takes the pointer away from the page then, and no key is
        /// pressed.</summary>
        [Fact]
        public void SlidingTheRow_PressesNothing()
        {
            var page = Open();
            Assert.Equal("", Told(page, "fire(cap('Delete'), 'pointerdown'); advance(100); fire(cap('Delete'), 'pointercancel'); advance(5000)"));
        }

        /// <summary>An arrow that is held comes again and again, and Esc stays
        /// down as long as the finger. The click after a held key is not
        /// another press.</summary>
        [Fact]
        public void AHeldKeyOfTheRow_StaysDown()
        {
            var page = Open();
            page.Run("fire(cap('Left'), 'pointerdown'); advance(390)");
            Assert.Equal("", Told(page, ""));
            Assert.Equal("+ArrowLeft", Told(page, "advance(20)"));
            Assert.Equal("+ArrowLeft +ArrowLeft", Told(page, "advance(100)"));
            Assert.Equal("-ArrowLeft", Told(page, "fire(cap('Left'), 'pointerup'); click(cap('Left')); advance(5000)"));

            // A mouse that slides off the key lets go of it. Its button goes up elsewhere.
            Assert.Equal("+ArrowLeft -ArrowLeft", Told(page, "fire(cap('Left'), 'pointerdown'); advance(400); fire(cap('Left'), 'pointerleave'); advance(5000)"));

            Assert.Equal("+Escape hold hold", Told(page, "fire(cap('Esc'), 'pointerdown'); advance(1000)"));
            Assert.Equal("-Escape", Told(page, "fire(cap('Esc'), 'pointerup'); click(cap('Esc'))"));

            // The menu opened under the finger.
            page.Run("fire(cap('Delete'), 'pointerdown'); advance(400); news(); keys.letGo()");
            Assert.Equal("-Delete", Told(page, "advance(5000); fire(cap('Delete'), 'pointerup')"));
            // Another finger closed the row first.
            Assert.Equal("", Told(page, "fire(cap('Ctrl'), 'pointerdown'); keys.toggle(); advance(5000)"));
        }

        /// <summary>A tap on Ctrl holds it for the next key or character, a
        /// second tap keeps it, and a third lets go of it. A screen reader and
        /// the eye are told.</summary>
        [Fact]
        public void Ctrl_HoldsForTheNextKeyOrStays()
        {
            var page = Open();
            string State(string name) => page.Text($"cap('{name}').getAttribute('aria-pressed') + ' ' + cap('{name}').getAttribute('aria-label') + ' ' + cap('{name}').className").Trim();
            Assert.Equal("false Ctrl", State("Ctrl"));
            Assert.Equal("+ControlLeft", Told(page, "tap('Ctrl')"));
            Assert.Equal("true Ctrl", State("Ctrl"));
            // The PC presses the letter as its key while Ctrl is down.
            Assert.Equal("'c' -ControlLeft", Told(page, "add('c')"));
            Assert.Equal("false Ctrl", State("Ctrl"));
            Assert.Equal("'c'", Told(page, "add('c')"));

            Assert.Equal("+ControlLeft +ShiftLeft +Escape -Escape -ControlLeft -ShiftLeft", Told(page, "tap('Ctrl'); tap('Shift'); tap('Esc')"));

            Assert.Equal("+ControlLeft", Told(page, "tap('Ctrl'); tap('Ctrl')"));
            Assert.Equal("true Ctrl, stays down kept", State("Ctrl"));
            Assert.Equal("'c' 'v' +Home -Home hold", Told(page, "add('c'); add('v'); tap('Home'); advance(250)"));
            Assert.Equal("-ControlLeft", Told(page, "tap('Ctrl'); advance(5000)"));
            Assert.Equal("false Ctrl", State("Ctrl"));
        }

        /// <summary>The row closes while two taps keep Ctrl. The key goes up on
        /// the PC, and the row that opens again holds none. A key that an
        /// attached keyboard holds as well stays down.</summary>
        [Fact]
        public void TheRowThatCloses_LetsGoOfItsKeys()
        {
            var page = Open();
            Assert.Equal("+ControlLeft -ControlLeft", Told(page, "tap('Ctrl'); tap('Ctrl'); keys.toggle()"));
            page.Run("keys.toggle(); room(400)");
            Assert.Equal(("false", "Ctrl"), (page.Text("cap('Ctrl').getAttribute('aria-pressed')"), page.Text("cap('Ctrl').getAttribute('aria-label')")));
            Assert.Equal("'c' +ControlLeft 'c' -ControlLeft", Told(page, "add('c'); tap('Ctrl'); add('c')"));

            Assert.Equal("+ShiftLeft +ShiftLeft", Told(page, "hit('ShiftLeft', 'Shift'); tap('Shift')"));
            Assert.Equal("", Told(page, "keys.toggle()"));
            Assert.Equal("-ShiftLeft", Told(page, "lift('ShiftLeft', 'Shift')"));
        }

        /// <summary>A word that is swiped comes whole. Ctrl for the next
        /// character is for its first letter, and a shortcut leaves nothing in
        /// the field that a Backspace of the phone could take back.</summary>
        [Fact]
        public void CtrlOnce_IsForOneCharacter()
        {
            var page = Open();
            Assert.Equal("+ControlLeft 'c' -ControlLeft 'opy'", Told(page, "tap('Ctrl'); add('copy')"));
            Assert.Equal("+ControlLeft +Backspace -Backspace -ControlLeft", Told(page, "tap('Ctrl'); erase(1)"));
            // The row's Shift makes a capital letter, and two taps make all of them capitals.
            Assert.Equal("+ShiftLeft 'H' -ShiftLeft 'ey' +ShiftLeft 'YOU' -ShiftLeft", Told(page, "tap('Shift'); add('hey'); tap('Shift'); tap('Shift'); add('you'); tap('Shift')"));

            // Android composes every word, so the shortcut's letter is one too.
            page.Run("news(); tap('Ctrl'); tap('Ctrl'); fire(field, 'compositionstart'); put(field.value + 'z', 'insertCompositionText')");
            Assert.False(page.Is("/z/.test(field.value)"));
            Assert.Equal("+ControlLeft 'z' 'z'", Told(page, "add('z')"));
        }

        /// <summary>A letter whose capital is two letters stays as it is. The
        /// next Backspace of the phone takes one. Jint has no such capital, so
        /// the test brings the one of a browser.</summary>
        [Fact]
        public void ALetterWhoseCapitalIsTwo_StaysOne()
        {
            var page = Open().Run("""
                var upper = String.prototype.toUpperCase;
                String.prototype.toUpperCase = function () { return upper.call(this).replace("\u00DF", "SS"); };
                """);
            Assert.Equal("+ShiftLeft 'GRO\u00DF'", Told(page, "tap('Shift'); tap('Shift'); add('gro\u00DF')"));
            Assert.Equal(Back(1), Told(page, "erase(1)"));
        }

        /// <summary>A tap on Windows opens the Start menu at once, and the
        /// name of a game typed right after it is a name and no shortcut.
        /// Held, the key stays down for the next one.</summary>
        [Fact]
        public void Windows_OpensTheStartMenuOrHolds()
        {
            var page = Open();
            Assert.Equal("+MetaLeft -MetaLeft 'l' 'oop' +Enter -Enter", Told(page, "tap('Windows'); add('l'); add('oop'); add('\\n')"));

            page.Run("fire(cap('Windows'), 'pointerdown'); advance(400); fire(cap('Windows'), 'pointerup'); click(cap('Windows'))");
            Assert.Equal("+MetaLeft", Told(page, ""));
            Assert.Equal("true", page.Text("cap('Windows').getAttribute('aria-pressed')"));
            Assert.Equal("'d' -MetaLeft", Told(page, "add('d')"));
            // Windows+Shift+S. The PC takes the key of a character, and a capital letter has the same one.
            Assert.Equal("+MetaLeft +ShiftLeft 'S' -MetaLeft -ShiftLeft", Told(page, "fire(cap('Windows'), 'pointerdown'); advance(400); fire(cap('Windows'), 'pointerup'); click(cap('Windows')); tap('Shift'); add('s')").Replace(" hold", ""));

            // From there on it is like the others.
            page.Run("fire(cap('Windows'), 'pointerdown'); advance(400); fire(cap('Windows'), 'pointerup'); tap('Windows')");
            Assert.Equal("+MetaLeft +ArrowLeft -ArrowLeft +ArrowUp -ArrowUp -MetaLeft", Told(page, "tap('Left'); tap('Up'); tap('Windows')"));
        }

        // ─────────────────────────────────────────────
        //  An attached keyboard
        // ─────────────────────────────────────────────

        /// <summary>WASD in a game: every key goes down and up by its place, a
        /// held one comes again, and the browser does nothing with them.</summary>
        [Fact]
        public void AnAttachedKeyboard_ActsByPlace()
        {
            var page = Page("Win32");
            Assert.True(page.Is("hit('KeyW', 'z').defaultPrevented"));
            Assert.Equal("""[{"type":"key","code":"KeyW","on":true}]""", page.Json("news()"));
            Assert.Equal("+KeyW +KeyW hold", Told(page, "hit('KeyW', 'z', { repeat: true }); hit('KeyW', 'z', { repeat: true }); advance(260)"));
            Assert.Equal("+KeyA -KeyW -KeyA", Told(page, "hit('KeyA', 'q'); lift('KeyW', 'z'); lift('KeyA', 'q'); advance(5000)"));
            foreach (string code in new[] { "Tab", "F5", "Space", "Backspace", "ArrowDown" }) Assert.True(page.Is($"hit('{code}').defaultPrevented"));
            page.Run("news(); lift('Tab'); lift('F5'); lift('Space'); lift('Backspace'); lift('ArrowDown')");
            Assert.Equal("-Tab -F5 -Space -Backspace -ArrowDown", Told(page, ""));

            // An input method's own keys have no place. A soft arrow has its name.
            Assert.False(page.Is("hit('', 'Unidentified').defaultPrevented"));
            Assert.Equal("+ArrowLeft -ArrowLeft +Delete -Delete", Told(page, "hit('', 'ArrowLeft'); lift('', 'ArrowLeft'); hit('Unidentified', 'Delete'); lift('Unidentified', 'Delete')"));
            // OK on a TV's remote.
            Assert.Equal("+Enter -Enter", Told(page, "hit('', 'Enter'); lift('', 'Enter')"));
            // The sound comes out here, so its keys act here.
            Assert.False(page.Is("hit('AudioVolumeUp').defaultPrevented || hit('VolumeUp', 'AudioVolumeUp').defaultPrevented"));
            Assert.Equal("", Told(page, ""));
        }

        /// <summary>Without a picture, under the page's menu or without the
        /// right the keys are the page's own. A button that was clicked while
        /// the picture plays gets none of them, or W would do nothing in the
        /// game and Space would press the button again.</summary>
        [Fact]
        public void KeysThatAreNotForThePc_StayHere()
        {
            var page = Page("Win32");
            Assert.False(page.Is("plays = false; hit('F5').defaultPrevented"));
            Assert.False(page.Is("plays = true; counts = false; hit('F5').defaultPrevented"));
            // The key that closed the menu is still down, and comes again.
            Assert.Equal("", Told(page, "counts = true; hit('F5', 'F5', { repeat: true }); lift('F5')"));

            Assert.True(page.Is("menu.focus(); hit('Space', ' ').defaultPrevented && document.activeElement === document.body"));
            Assert.Equal("+Space -Space", Told(page, "lift('Space', ' ')"));
        }

        /// <summary>A Mac says nothing of a key that goes up while Cmd is
        /// down. Cmd is the PC's Windows key, by its place, and everything
        /// goes up with it. CapsLock is a press when it goes on and another
        /// when it goes off.</summary>
        [Fact]
        public void OnAMac_NothingStaysDownAfterCmd()
        {
            var page = Page("MacIntel");
            Assert.Equal("+ShiftLeft +MetaLeft +KeyS hold", Told(page, "hit('ShiftLeft', 'Shift'); hit('MetaLeft', 'Meta'); hit('KeyS', 's'); advance(250)"));
            Assert.Equal("-KeyS -MetaLeft", Told(page, "lift('MetaLeft', 'Meta')"));
            Assert.Equal("-ShiftLeft", Told(page, "lift('ShiftLeft', 'Shift'); advance(5000)"));
            // Twice to the left is two presses on the PC, and no key that is held.
            Assert.Equal("+MetaLeft +ArrowLeft -ArrowLeft +ArrowLeft -ArrowLeft -MetaLeft", Told(page, "hit('MetaLeft', 'Meta'); hit('ArrowLeft'); hit('ArrowLeft'); lift('MetaLeft', 'Meta')"));
            Assert.Equal("+CapsLock -CapsLock", Told(page, "hit('CapsLock')"));
            Assert.Equal("+CapsLock -CapsLock", Told(page, "lift('CapsLock')"));
        }

        /// <summary>Safari on a Mac tells of the first of two held Shift, Ctrl,
        /// Option or Cmd keys that goes up as of one that goes down. Both are up
        /// on the PC after the second one.</summary>
        [Theory]
        [InlineData("Shift", "Shift", "Left", "Right")]
        [InlineData("Shift", "Shift", "Right", "Left")]
        [InlineData("Control", "Control", "Left", "Right")]
        [InlineData("Alt", "Alt", "Left", "Right")]
        [InlineData("Meta", "Meta", "Left", "Right")]
        public void BothKeysOfAPairOnAMac_GoUp(string name, string key, string first, string second)
        {
            var page = Page("MacIntel").Run($"hit('{name}{first}', '{key}'); hit('{name}{second}', '{key}'); hit('{name}{first}', '{key}'); news()");
            Assert.Equal($"-{name}{first} -{name}{second}", Told(page, $"lift('{name}{second}', '{key}'); advance(5000)"));
        }

        /// <summary>Another modifier stays down when a key goes up on a
        /// Mac.</summary>
        [Fact]
        public void AModifierThatIsHeldOnAMac_StaysDown()
        {
            var page = Page("MacIntel").Run("hit('ShiftLeft', 'Shift'); hit('ControlLeft', 'Control'); hit('KeyW', 'w'); news()");
            Assert.Equal("-KeyW", Told(page, "lift('KeyW', 'w')"));
            Assert.Equal("-ControlLeft", Told(page, "lift('ControlLeft', 'Control')"));
            Assert.Equal("-ShiftLeft", Told(page, "lift('ShiftLeft', 'Shift')"));
        }

        /// <summary>Windows says ControlLeft before AltGr. The PC gets AltGr
        /// alone, also when the two came far apart. A real Ctrl waits a
        /// moment that nobody feels, and never behind the next key.</summary>
        [Fact]
        public void AltGr_IsOneKey()
        {
            var page = Page("Win32");
            Assert.Equal("+AltRight +KeyQ -KeyQ -AltRight",
                Told(page, "flags.ctrlKey = false; hit('ControlLeft', 'Control'); flags.ctrlKey = false; hit('AltRight', 'AltGraph'); strike('KeyQ', '@'); lift('ControlLeft', 'Control'); lift('AltRight', 'AltGraph'); advance(1000)"));
            Assert.Equal("+ControlLeft -ControlLeft +AltRight -AltRight",
                Told(page, "hit('ControlLeft', 'Control'); advance(30); flags.ctrlKey = false; hit('AltRight', 'AltGraph'); lift('ControlLeft', 'Control'); lift('AltRight', 'AltGraph')"));

            Assert.Equal("+ControlLeft", Told(page, "hit('ControlLeft', 'Control'); advance(30)"));
            Assert.Equal("-ControlLeft", Told(page, "lift('ControlLeft', 'Control')"));
            Assert.Equal("+ControlLeft +KeyC -KeyC -ControlLeft", Told(page, "hit('ControlLeft', 'Control'); strike('KeyC', 'c'); lift('ControlLeft', 'Control')"));
            Assert.Equal("+ControlLeft -ControlLeft", Told(page, "strike('ControlLeft', 'Control'); advance(1000)"));
        }

        /// <summary>Windows says nothing of one Shift while the other is down,
        /// and never lets go of the Japanese and Korean keys that switch the
        /// way of writing.</summary>
        [Fact]
        public void KeysWhoseReleaseWindowsKeeps_GoUp()
        {
            var page = Page("Win32");
            Assert.Equal("+ShiftLeft +ShiftRight -ShiftLeft -ShiftRight", Told(page, "hit('ShiftLeft', 'Shift'); hit('ShiftRight', 'Shift'); lift('ShiftRight', 'Shift'); advance(1000)"));
            Assert.Equal("+Backquote -Backquote +Lang1 -Lang1", Told(page, "hit('Backquote', 'Zenkaku'); hit('Lang1', 'HangulMode'); advance(1000)"));
        }

        /// <summary>Windows tells a program of Print Screen when the key goes
        /// up, and the PC gets one press then. With Alt it has no place in
        /// Chrome. With the Windows key it stays with the computer it is on, as
        /// every key does.</summary>
        [Fact]
        public void PrintScreen_IsPressedWhenItGoesUp()
        {
            var page = Page("Win32");
            Assert.Equal("+PrintScreen -PrintScreen", Told(page, "lift('PrintScreen'); advance(1000)"));
            Assert.Equal("+AltLeft +PrintScreen -PrintScreen -AltLeft", Told(page, "hit('AltLeft', 'Alt'); lift('', 'PrintScreen'); lift('AltLeft', 'Alt')"));
            Assert.Equal("", Told(page, "hit('MetaLeft', 'Meta'); lift('PrintScreen'); lift('MetaLeft', 'Meta')"));
            // Where a browser tells of both it is one press too.
            Assert.Equal("+PrintScreen -PrintScreen", Told(page, "strike('PrintScreen')"));
            Assert.Equal("", Told(page, "plays = false; lift('PrintScreen')"));
        }

        /// <summary>On a Windows layout with AltGr, Ctrl and Alt stay down on
        /// the PC while a key types something with them.</summary>
        [Fact]
        public void CtrlAndAlt_StayDownOnALayoutWithAltGr()
            => Assert.Equal("+ControlLeft +AltLeft +KeyQ -KeyQ +KeyS", Told(Page("Win32"),
                "hit('ControlLeft', 'Control'); hit('AltLeft', 'Alt'); hit('KeyQ', '@', { " + WithAltGr + " }); lift('KeyQ', '@'); hit('KeyS', 's')"));

        /// <summary>Ctrl+Alt+Shift+Z is the page's own, by the letter or by
        /// the key's place, on every layout. The PC does not hear of the Z.
        /// While nothing here is the PC's, it is the browser's.</summary>
        [Theory]
        [InlineData("Win32", "'KeyZ', 'Z', { keyCode: 90 }")]
        [InlineData("Win32", "'KeyY', 'Z', { keyCode: 90 }")]
        [InlineData("Win32", "'KeyZ', 'Y', { keyCode: 89 }")]
        [InlineData("Win32", "'KeyZ', '\u017b', { keyCode: 90, " + WithAltGr + " }")]
        [InlineData("MacIntel", "'KeyZ', '\u00b8', { keyCode: 90 }")]
        public void TheChord_IsThePages(string platform, string key)
        {
            var page = Page(platform);
            const string Held = "hit('ControlLeft', 'Control'); hit('AltLeft', 'Alt'); hit('ShiftRight', 'Shift')";
            Assert.Equal("+ControlLeft +AltLeft +ShiftRight", Told(page, Held + "; var z = hit(" + key + ")"));
            Assert.True(page.Is("z.defaultPrevented"));
            Assert.Equal(1, page.Number("chords"));
            Assert.Equal("-ShiftRight -AltLeft -ControlLeft", Told(page, "keys.letGo()"));

            page = Page(platform).Run("counts = false; " + Held + "; var z = hit(" + key + ")");
            Assert.Equal((false, 0, ""), (page.Is("z.defaultPrevented"), page.Number("chords"), page.Text("told()")));
        }

        /// <summary>Two of the three make no chord. Ctrl+Shift+Z is Redo in
        /// many programs.</summary>
        [Theory]
        [InlineData("ControlLeft", "ShiftLeft")]
        [InlineData("ControlLeft", "AltLeft")]
        [InlineData("AltLeft", "ShiftLeft")]
        public void ZWithTwoOfTheThree_GoesToThePc(string one, string other)
        {
            var page = Page("Win32");
            Assert.Equal($"+{one} +{other} +KeyZ", Told(page, $"hit('{one}'); hit('{other}'); hit('KeyZ', 'Z', {{ keyCode: 90 }})"));
            Assert.Equal(0, page.Number("chords"));
        }

        /// <summary>A Polish keyboard makes a letter of AltGr+Shift+Z. The PC
        /// gets it.</summary>
        [Fact]
        public void AltGrShiftZ_IsALetter()
        {
            var page = Page("Win32");
            Assert.Equal("+AltRight +ShiftLeft +KeyZ", Told(page, "hit('ControlLeft', 'Control'); flags.ctrlKey = false; hit('AltRight', 'AltGraph'); "
                + "hit('ShiftLeft', 'Shift'); hit('KeyZ', '\u017b', { keyCode: 90 })"));
            Assert.Equal(0, page.Number("chords"));
        }

        /// <summary>The system took a shortcut for itself and with it the
        /// release of Alt, Shift or Cmd. The next key without that one says so,
        /// also when it is a letter for an iPad's field.</summary>
        [Fact]
        public void ALostModifier_GoesUpWithTheNextKey()
        {
            var page = Page("Linux x86_64");
            Assert.Equal("+AltLeft", Told(page, "hit('AltLeft', 'Alt'); flags.altKey = false"));
            Assert.Equal("-AltLeft +KeyW -KeyW", Told(page, "strike('KeyW', 'w')"));
            Assert.Equal("+AltRight +KeyQ -KeyQ -AltRight", Told(page, "hit('AltRight', 'AltGraph'); strike('KeyQ', '@'); lift('AltRight', 'AltGraph')"));
            page = Page("MacIntel");
            Assert.Equal("+ShiftLeft -ShiftLeft +KeyW -KeyW", Told(page, "hit('ShiftLeft', 'Shift'); flags.shiftKey = false; strike('KeyW', 'w')"));
            Assert.Equal("+MetaLeft -MetaLeft +KeyW -KeyW", Told(page, "hit('MetaLeft', 'Meta'); flags.metaKey = false; strike('KeyW', 'w')"));
            page = Open("MacIntel", 5);
            Assert.Equal("+ControlLeft -ControlLeft 'c'", Told(page, "hit('ControlLeft', 'Control'); flags.ctrlKey = false; hit('KeyC', 'c'); add('c')"));
        }

        /// <summary>The Windows key of another PC opens that one's Start menu
        /// too, and what is pressed with it is that one's. It is the PC's once
        /// the browser has given it to the page, which counts in full
        /// screen.</summary>
        [Fact]
        public void TheWindowsKeyOfAnotherPc_CountsUnderTheLock()
        {
            var page = Page("Win32").Run(Lock + """
                function winE() { hit('MetaLeft', 'Meta'); strike('KeyE', 'e'); lift('MetaLeft', 'Meta'); }
                function screen(full, no) { document.fullscreenElement = full ? picture : null; refuses = !!no; keys.lock(); }
                """);
            Assert.False(page.Is("hit('MetaLeft', 'Meta').defaultPrevented"));
            Assert.Equal("", Told(page, "strike('KeyE', 'e'); lift('MetaLeft', 'Meta')"));
            Assert.Equal("+MetaLeft +KeyE -KeyE -MetaLeft", Told(page, "screen(true); winE()"));
            Assert.Equal("", Told(page, "screen(false); winE()"));
            Assert.Equal("", Told(page, "screen(true, true); winE()"));
        }

        /// <summary>At a computer the row is the way to the Windows key. The
        /// user opens the Start menu with it, types the name of a game and
        /// plays, so the keyboard goes on by place with the row open.</summary>
        [Theory]
        [InlineData("Win32")]
        [InlineData("MacIntel")]
        [InlineData("Linux x86_64")]
        public void WithTheRowOpen_AComputersKeysActByPlace(string platform)
        {
            var page = Open(platform);
            Assert.Equal("+MetaLeft -MetaLeft +KeyN -KeyN +Backspace -Backspace +Enter -Enter", Told(page, "tap('Windows'); strike('KeyN', 'n'); strike('Backspace'); strike('Enter')"));
            Assert.Equal("+ShiftLeft +KeyW +KeyW hold", Told(page, "hit('ShiftLeft', 'Shift'); hit('KeyW', 'W'); hit('KeyW', 'W', { repeat: true }); advance(250)"));
            Assert.Equal("-KeyW -ShiftLeft", Told(page, "lift('KeyW', 'W'); lift('ShiftLeft', 'Shift'); advance(5000)"));
            Assert.Equal("+ControlLeft +KeyC -KeyC -ControlLeft", Told(page, "tap('Ctrl'); strike('KeyC', 'c')"));
            Assert.True(page.Is("hit('Space', ' ').defaultPrevented && document.activeElement === field && !row.hidden"));
        }

        /// <summary>The keys of an input method make a word in the field, and
        /// an Android phone's Enter and Backspace change something there. The
        /// PC gets what comes out, and none of the keys.</summary>
        [Theory]
        [InlineData("'KeyA', 'Process', { keyCode: 229 }")]
        [InlineData("'KeyK', 'k', { isComposing: true }")]
        [InlineData("'ArrowDown', 'ArrowDown', { isComposing: true }")]
        [InlineData("'Tab', 'Tab', { keyCode: 229 }")]
        [InlineData("'', 'Enter'")]
        [InlineData("'', 'Backspace'")]
        public void TheKeysOfAnInputMethod_StayInTheField(string key)
        {
            var page = Open();
            Assert.False(page.Is($"hit({key}).defaultPrevented || lift({key}).defaultPrevented"));
            Assert.Equal("", Told(page, ""));
        }

        /// <summary>An iPhone and an iPad give the keys on the glass a place
        /// too, which they make up from the letter. No suggestion would work
        /// if those were taken from the field, so letters stay there, also
        /// those of a keyboard that is attached. All that makes no letter acts
        /// as a key, and takes Shift along.</summary>
        [Theory]
        [InlineData("iPhone")]
        [InlineData("MacIntel")]
        public void OnAnIPad_LettersGoThroughTheField(string platform)
        {
            var page = Open(platform, 5);
            foreach (string key in new[] { "'KeyA', 'a'", "'Enter'", "'Backspace'", "'CapsLock'", "'Unidentified', '\u00E9'" })
                Assert.False(page.Is($"hit({key}).defaultPrevented || lift({key}).defaultPrevented"));
            Assert.Equal("", Told(page, "hit('ShiftLeft', 'Shift'); strike('KeyA', 'A'); lift('ShiftLeft', 'Shift')"));

            Assert.Equal("+ControlLeft +KeyA -KeyA -ControlLeft", Told(page, "hit('ControlLeft', 'Control'); strike('KeyA', 'a'); lift('ControlLeft', 'Control')"));
            Assert.Equal("+MetaLeft +Backspace -Backspace -MetaLeft", Told(page, "hit('MetaLeft', 'Meta'); hit('Backspace'); lift('MetaLeft', 'Meta')"));
            Assert.Equal("+ShiftLeft +Tab -Tab -ShiftLeft", Told(page, "hit('ShiftLeft', 'Shift'); strike('Tab'); lift('ShiftLeft', 'Shift')"));
            // A new line in a chat, where Enter alone sends.
            Assert.Equal("+ShiftLeft +Enter -Enter -ShiftLeft", Told(page, "hit('ShiftLeft', 'Shift'); strike('Enter'); lift('ShiftLeft', 'Shift')"));

            // Option makes letters too.
            Assert.False(page.Is("hit('AltLeft', 'Alt'); hit('KeyL', '@').defaultPrevented"));
            Assert.Equal("+AltLeft +ArrowLeft -ArrowLeft -AltLeft", Told(page, "lift('KeyL', '@'); strike('ArrowLeft'); lift('AltLeft', 'Alt')"));
        }

        /// <summary>The row's Ctrl and a real one are one key on the PC. It
        /// goes up once, when neither holds it.</summary>
        [Fact]
        public void TwoWhoHoldAKey_LetGoOnce()
        {
            var page = Page("MacIntel");
            page.Run("tap('Ctrl'); tap('Ctrl'); hit('ControlLeft', 'Control'); news()");
            Assert.Equal("", Told(page, "lift('ControlLeft', 'Control')"));
            Assert.Equal("-ControlLeft", Told(page, "tap('Ctrl'); advance(1000)"));
        }

        // ─────────────────────────────────────────────
        //  Nothing stays down
        // ─────────────────────────────────────────────

        /// <summary>The window lost the focus, or the menu opened. Every key
        /// goes up once, and its own release later says nothing more.</summary>
        [Fact]
        public void LettingGo_LiftsEveryKeyOnce()
        {
            var page = Page("Win32");
            page.Run("hit('KeyW', 'w'); hit('ShiftLeft', 'Shift'); tap('Ctrl'); news(); keys.letGo()");
            Assert.Equal("-ControlLeft -ShiftLeft -KeyW", Told(page, ""));
            Assert.Equal("false", page.Text("cap('Ctrl').getAttribute('aria-pressed')"));
            Assert.Equal("", Told(page, "lift('KeyW', 'w'); lift('ShiftLeft', 'Shift'); keys.letGo(); advance(5000)"));
            // Still held when the window is back: it counts from its next press.
            Assert.Equal("", Told(page, "hit('KeyD', 'd'); keys.letGo(); news(); hit('KeyD', 'd', { repeat: true })"));
            // Ctrl that was not sent yet is not sent afterward.
            Assert.Equal("", Told(page, "hit('ControlLeft', 'Control'); keys.letGo(); advance(1000)"));
        }

        /// <summary>Cmd+Tab on a Mac or Alt+Tab on a PC takes the focus away
        /// with one key down. Its release would open the Start menu or a menu
        /// bar on the PC, so Ctrl comes in between.</summary>
        [Theory]
        [InlineData("MacIntel", "MetaLeft", "Meta")]
        [InlineData("Win32", "AltLeft", "Alt")]
        public void LeavingWithAlt_OpensNoMenu(string platform, string code, string key)
        {
            var page = Page(platform);
            Assert.Equal($"+{code} +ControlLeft -ControlLeft -{code}", Told(page, $"hit('{code}', '{key}'); keys.letGo()"));
            Assert.Equal($"+{code} +Tab -Tab -{code}", Told(page, $"hit('{code}', '{key}'); hit('Tab'); keys.letGo()"));
            // Ctrl that is down already keeps the menu away as long as it is.
            Assert.Equal($"+ControlLeft +{code} -{code} -ControlLeft", Told(page, $"hit('ControlLeft', 'Control'); hit('{code}', '{key}'); keys.letGo()"));
            Assert.Equal($"+{code} -{code}", Told(page, $"hit('{code}', '{key}'); lift('{code}', '{key}')"));
        }

        /// <summary>The PC takes the right away while a key is down. The page
        /// says so once more by itself, no later than a quarter of a second,
        /// and the keyboard goes with it.</summary>
        [Fact]
        public void ATakenRight_LiftsTheKeysAndTheKeyboard()
        {
            var page = Open();
            page.Run("tap('Ctrl'); tap('Ctrl'); news(); counts = false");
            Assert.Equal("-ControlLeft", Told(page, "advance(5000)"));
            Assert.True(page.Is("row.hidden && document.activeElement === document.body"));
            Assert.Equal("", Told(page, "tap('Esc'); add('x'); strike('KeyA', 'a')"));
            Assert.True(page.Is("keys.toggle(); row.hidden"));
            Assert.Equal("+KeyA -KeyA", Told(page, "counts = true; hit('KeyA', 'a'); counts = false; lift('KeyA', 'a')"));
        }

        /// <summary>A game that crouches with Ctrl and walks with W would close
        /// the page. The browser asks first, but only while Ctrl is down and the
        /// picture plays.</summary>
        [Fact]
        public void ClosingThePageWithCtrlDown_AsksFirst()
        {
            var page = Page("Win32");
            Assert.False(page.Is("fire(window, 'beforeunload').defaultPrevented"));
            Assert.True(page.Is("hit('ControlLeft', 'Control'); advance(30); fire(window, 'beforeunload').defaultPrevented"));
            Assert.Equal("playing", page.Text("fire(window, 'beforeunload').returnValue"));
            Assert.False(page.Is("plays = false; fire(window, 'beforeunload').defaultPrevented"));
            Assert.False(page.Is("plays = true; lift('ControlLeft', 'Control'); fire(window, 'beforeunload').defaultPrevented"));
            Assert.True(page.Is("hit('ControlRight', 'Control'); fire(window, 'beforeunload').defaultPrevented"));
        }

        // ─────────────────────────────────────────────
        //  Opening and closing
        // ─────────────────────────────────────────────

        /// <summary>The keyboard slides in after the tap, and the row comes to
        /// stand on it. The page hears of it each time, so that the picture
        /// has the room above the row.</summary>
        [Fact]
        public void TheRow_StandsOnTheKeyboard()
        {
            var page = Page();
            page.Run("keys.toggle()");
            Assert.True(page.Is("!row.hidden && document.activeElement === field"));
            page.Run("room(400); view.at.top = 30; fire(view, 'scroll', {}, true); keys.toggle(); room(700)");
            Assert.Equal("[644,344,374,null]", page.Json("rows"));
            Assert.Equal("translateY(430px) translateY(-100%)", page.Text("row.style.transform"));
            // Without a keyboard on the screen it is at the bottom, where a phone draws its own line.
            page.Run("document.body.at.height = 700; view.at.top = 0; keys.toggle()");
            Assert.True(page.Is("row.classList.contains('low')"));
            Assert.False(page.Run("room(400)").Is("row.classList.contains('low')"));
            page.Run("keys.toggle()");
            Assert.True(page.Is("row.hidden && document.activeElement === document.body"));
        }

        /// <summary>The page's keyboard button is tapped a second time. The tap
        /// must not take the focus out of the field first, because the button
        /// would then open what had just closed.</summary>
        [Fact]
        public void TheKeyboardButton_ClosesIt()
        {
            var page = Page();
            page.Run("var button = document.body.appendChild(new Node()); button.addEventListener('click', keys.toggle); click(button); room(400)");
            Assert.False(page.Is("row.hidden"));
            page.Run("click(button)");
            Assert.True(page.Is("row.hidden && document.activeElement === document.body"));
            Assert.False(page.Is("fire(button, 'mousedown').defaultPrevented"));
        }

        /// <summary>Android closes the keyboard with Back and tells nobody. The
        /// room it gives back tells it, and the button opens it again. Turning
        /// the phone, another height of the keyboard and a small bar for
        /// dictation close nothing.</summary>
        [Fact]
        public void BackOnAndroid_ClosesTheRow()
        {
            var page = Open();
            page.Run("tap('Ctrl'); news(); room(360); room(620); room(150, 750); room(180, 750)");
            Assert.False(page.Is("row.hidden"));
            Assert.Equal("-ControlLeft", Told(page, "room(340, 750)"));
            Assert.True(page.Is("row.hidden && document.activeElement === document.body && rows[rows.length - 1] === null"));
            page.Run("keys.toggle()");
            Assert.True(page.Is("!row.hidden && document.activeElement === field"));
        }

        /// <summary>At a computer no keyboard comes onto the screen. The row
        /// stays when the window grows, as it does in full screen.</summary>
        [Fact]
        public void AWindowThatGrows_KeepsTheRow()
        {
            var page = Page("Win32").Run("keys.toggle(); room(840); room(500, 1400); room(900, 1400)");
            Assert.False(page.Is("row.hidden"));
        }

        /// <summary>An iPhone's Done and the key of an iPad take the focus out
        /// of the field. An iPad's keyboard that comes loose gives its room
        /// back and stays, and a window that loses the focus gets it
        /// back.</summary>
        [Fact]
        public void DoneOnAnIPad_ClosesTheRow()
        {
            var page = Open("MacIntel", 5);
            page.Run("room(700); fire(field, 'blur', {}, true)");
            Assert.False(page.Is("row.hidden"));
            page.Run("field.blur()");
            Assert.True(page.Is("row.hidden && rows[rows.length - 1] === null"));
        }

        /// <summary>In full screen the page asks for the keys a browser keeps,
        /// where the browser has that and only while they are for the PC. A
        /// browser that has it not, or refuses, goes on without.</summary>
        [Fact]
        public void FullScreen_AsksForTheBrowsersKeys()
        {
            var page = Page("Win32").Run("document.fullscreenElement = picture; keys.lock();" + Lock + "keys.lock(); counts = false; keys.lock(); counts = refuses = true; keys.lock()");
            Assert.Equal("""["lock","unlock","lock"]""", page.Json("asked"));
            // Nothing is asked for before.
            Assert.Equal("""["unlock"]""", page.Run("asked = []; document.fullscreenElement = null; keys.lock()").Json("asked"));
        }

        /// <summary>A browser too old for the picture is told so by the page,
        /// which must not fail over the keyboard first.</summary>
        [Fact]
        public void AnOldBrowser_StillLoadsThePage() =>
            Assert.Equal(27, new PageScript("play_keys.js").Run("""
                navigator.platform = "Win32";
                var row = new Node(), no = function () { return false; }, count = 0;
                PlayKeys(new Node(), row, { plays: no, counts: no, say: no, changed: no });
                row.children.forEach(function (group) { count += group.children.length; });
                """).Number("count"));

        /// <summary>What somebody types is nobody else's business.</summary>
        [Fact]
        public void TheScript_WritesNothingDown() =>
            Assert.DoesNotContain("console", ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "play_keys.js"));
    }
}
