// Keys on Remote Play's page: the phone's own keyboard, a row with the keys
// that a phone lacks, and a keyboard that is attached. js/play_client.js says
// what counts, and carries it to the PC.
//
//   var keys = PlayKeys(field, row, {
//       plays:   function () {},           // a picture is on the screen, and nothing lies over it
//       counts:  function () {},           // this device may control the PC
//       say:     function (message) {},    // for the PC
//       chord:   function () {},           // Ctrl+Alt+Shift+Z, which is the page's own
//       changed: function (open, top) {}   // the row came, moved or went. The picture has the room above top
//   });
//
// The field is a textarea that nobody sees. The phone's keyboard writes into
// it, and what changed there goes to the PC at once, so that suggestions,
// corrections, swiping, dictation and input methods work. An attached
// keyboard acts by the places of its keys.
var PlayKeys = function (field, row, on) {
    "use strict";
    var HOLD_MS = 250;           // the PC lets go after a second without a word
    var LONG_MS = 400;           // a finger this long on a key of the row holds it down
    var AGAIN_MS = 50;           // and an arrow then comes again this often
    var REST_MS = 500;           // nobody is typing any more
    var ALTGR_MS = 20;           // Windows' two events for AltGr come closer together than this
    var MOST_TEXT = 500;         // characters in one message
    var KEYBOARD = 100;          // a keyboard on the screen is higher than this, and no bar of a browser is
    var BAR = 40;                // and this much of the height may still be missing when the keyboard has gone

    // Backspace needs something to delete, so the field is never empty. A
    // delete key that is held goes over to whole words, which are five
    // characters here, and the next word begins on a line of its own.
    var FILLER = new Array(41).join("0\n\n\n\n");

    var apple = /Mac|iP/.test(navigator.platform), windows = /Win/.test(navigator.platform);
    var ios = apple && navigator.maxTouchPoints > 0;         // an iPad calls itself a Mac
    var open = false;

    function ready() { return on.plays() && on.counts(); }

    // ── What is down on the PC ──
    var down = {};               // by the key's place, with who holds it: the row, the field or an attached keyboard
    var last = "";               // the key that went down last
    var holding = null;

    function modifier(code) { return /^(Control|Alt|Shift|Meta)/.test(code); }

    function holds(code, by) { return !!down[code] && !!down[code][by]; }

    function either(name) { return !!(down[name + "Left"] || down[name + "Right"]); }

    function tell(code, goes) { on.say({ type: "key", code: code, on: goes }); }

    function press(code, by) {
        if (!ready()) return;
        if (!down[code]) down[code] = {};
        down[code][by] = true;
        last = code;
        tell(code, true);
        if (!holding) holding = setInterval(function () { if (ready()) on.say({ type: "hold" }); else letGo(); }, HOLD_MS);
    }

    function release(code, by) {
        if (!holds(code, by)) return;
        delete down[code][by];
        if (Object.keys(down[code]).length) return;
        delete down[code];
        tell(code, false);
        if (Object.keys(down).length) return;
        clearInterval(holding);
        holding = null;
    }

    function strike(code, by) {
        press(code, by);
        release(code, by);
        if (!modifier(code)) spend();
    }

    // Everything goes up, or what one of them holds. A Windows key with
    // nothing after it opens the Start menu, and Alt a menu bar. Nobody meant
    // that here, so Ctrl comes in between. The last key goes up first, because
    // Ctrl and then Windows open it too when Ctrl goes up before.
    function drop(by) {
        var held = Object.keys(down).filter(function (code) { return !by || down[code][by]; });
        if (/^(Meta|Alt)/.test(last) && held.indexOf(last) >= 0 && !down.ControlLeft) {
            tell("ControlLeft", true);
            tell("ControlLeft", false);
        }
        held.reverse().forEach(function (code) { Object.keys(down[code]).forEach(function (who) { if (!by || who === by) release(code, who); }); });
    }

    // ── Ctrl, Alt, Shift and Windows in the row ──
    // A tap holds one for the next key or character, a second tap keeps it,
    // and a third lets go of it. It goes down on the PC at the first tap, so
    // that a click on the picture has it too. The Windows key alone opens the
    // Start menu, so a tap presses it at once, and the first letter of a name
    // typed after it is never a shortcut. It has to be held to stay down.
    var ONCE = 1, KEPT = 2;
    var sticky = {};
    var caps = {};               // their buttons

    function step(code) {
        if (sticky[code] === KEPT) free(code);
        else if (sticky[code]) sticky[code] = KEPT;
        else {
            sticky[code] = ONCE;
            press(code, "row");
        }
        paint();
    }

    function free(code) {
        delete sticky[code];
        release(code, "row");
        paint();
    }

    function once() { return Object.keys(sticky).filter(function (code) { return sticky[code] === ONCE; }); }

    // The next key or character has come.
    function spend() { once().forEach(free); }

    function paint() {
        Object.keys(caps).forEach(function (code) {
            var cap = caps[code];
            cap.button.setAttribute("aria-pressed", sticky[code] ? "true" : "false");
            cap.button.setAttribute("aria-label", sticky[code] === KEPT ? cap.name + ", stays down" : cap.name);
            cap.button.classList.toggle("kept", sticky[code] === KEPT);
        });
    }

    // ── The row ──
    var SIGNS = {
        MetaLeft: "M3 3h8v8H3zM13 3h8v8h-8zM3 13h8v8H3zM13 13h8v8h-8z",
        ArrowLeft: "M16 5v14L6 12z", ArrowUp: "M5 16h14L12 6z", ArrowDown: "M5 8h14l-7 10z", ArrowRight: "M8 5v14l10-7z"
    };

    function add(group, code, name) {
        var button = document.createElement("button"), timer = null, held = false;
        button.type = "button";
        button.tabIndex = -1;
        if (SIGNS[code]) {
            button.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="' + SIGNS[code] + '"/></svg>';
            button.setAttribute("aria-label", name);
        } else button.textContent = name;
        if (modifier(code)) caps[code] = { button: button, name: name };

        // A finger that slides the row presses nothing: its click never comes,
        // and the browser takes the pointer away before the time is up.
        button.addEventListener("pointerdown", function (e) {
            if (e.button) return;
            held = false;
            clearTimeout(timer);
            timer = setTimeout(function () {
                if (!open || !ready()) return;
                held = true;
                fill();
                if (modifier(code)) { step(code); return; }
                press(code, "row");
                if (/^(Arrow|Delete)/.test(code)) timer = setInterval(function () { if (holds(code, "row")) press(code, "row"); else clearInterval(timer); }, AGAIN_MS);
            }, LONG_MS);
        });
        ["pointerup", "pointercancel", "pointerleave"].forEach(function (name) {
            button.addEventListener(name, function () {
                clearTimeout(timer);
                if (modifier(code) || !holds(code, "row")) return;
                release(code, "row");
                spend();
            });
        });
        // A screen reader sends a click and nothing else.
        button.addEventListener("click", function () {
            if (held || !ready()) { held = false; return; }
            fill();
            if (modifier(code) && (code !== "MetaLeft" || sticky[code])) step(code);
            else strike(code, "row");
        });
        group.appendChild(button);
    }

    function build() {
        var functions = [];
        for (var n = 1; n <= 12; n++) functions.push(["F" + n, "F" + n]);
        [
            [["Escape", "Esc"], ["Tab", "Tab"]],
            [["MetaLeft", "Windows"], ["ControlLeft", "Ctrl"], ["AltLeft", "Alt"], ["ShiftLeft", "Shift"]],
            [["Delete", "Delete"]],
            [["ArrowLeft", "Left"], ["ArrowUp", "Up"], ["ArrowDown", "Down"], ["ArrowRight", "Right"]],
            [["Home", "Home"], ["End", "End"], ["PageUp", "Page Up"], ["PageDown", "Page Down"]],
            functions
        ].forEach(function (list) {
            var group = document.createElement("div");
            list.forEach(function (key) { add(group, key[0], key[1]); });
            row.appendChild(group);
        });
        paint();
    }

    // ── The field ──
    var text = "";               // what it held when it was last looked at
    var start = 0, caret = 0;    // where what was typed last begins in it, and where the PC's caret stands, right behind that
    var resting = null;

    // What one Backspace takes in Chrome, in Edge and in every program that is
    // made of them: an emoji with its skin tone and with all that is joined to
    // it, a flag, a keycap, and a character with its variation selector. An
    // accent of its own goes alone. A text box of Windows takes some emoji
    // apart, and there a rest stays that goes with the next press. That is
    // better than one press too many, which goes into the word before.
    var VARIANT = "(?:[\\u180B-\\u180D\\u180F\\uFE00-\\uFE0F]|\\uDB40[\\uDD00-\\uDDEF])?";
    var EMOJI = "(?:[\\u2190-\\u2BFF]|[\\uD83C-\\uD83E][\\uDC00-\\uDFFF])" + VARIANT + "(?:\\uD83C[\\uDFFB-\\uDFFF])?(?:\\uDB40[\\uDC20-\\uDC7F])*";
    var PIECE = new RegExp("(?:\\uD83C[\\uDDE6-\\uDDFF]){2}|[0-9#*]" + VARIANT + "\\u20E3|" + EMOJI + "(?:\\u200D" + EMOJI + ")*|(?:[\\uD800-\\uDBFF][\\uDC00-\\uDFFF]|.)" + VARIANT + "|[\\s\\S]", "g");

    function pieces(of) { return of.match(PIECE) || []; }

    // Whatever was typed stands on the PC. The field starts over when a key
    // or a tap may have moved the caret there, because a correction of the
    // last word would delete something else.
    function fill() {
        field.value = text = FILLER;
        start = caret = FILLER.length;
        if (open) field.setSelectionRange(FILLER.length, FILLER.length);
    }

    // What changed in the field since the last look goes to the PC: Backspace
    // from the PC's caret back to the change, then all that stands between the
    // two now. A swipe over the space bar takes the phone's caret into the
    // filler, and the PC's stays where it is. So a word that begins there goes
    // to the PC's caret, and what follows it in the field does not.
    function read(e) {
        if (field.value === text) return;
        var was = pieces(text), now = pieces(field.value), same = 0, end = 0;
        text = field.value;
        function fromBehind(most) { while (end < most && end < now.length - same && was[was.length - 1 - end] === now[now.length - 1 - end]) end++; }
        // Among the filler's line breaks any of them could be the one that is gone. It is the one before the PC's caret.
        fromBehind(was.length - caret);
        while (same < was.length - end && same < now.length - end && was[same] === now[same]) same++;
        fromBehind(was.length - same);
        var till = was.length - end;                 // the change is between same and here
        if (till < start || (same >= caret && till > caret)) start = caret = till;
        // The filler never stood on the PC. What Backspace takes of it alone
        // counts. What a suggestion or a delete by words takes of it along with
        // a word does not. A suggestion can leave the word as it is, and then
        // the event's name tells the two apart. Where nothing is typed Android
        // can call a Backspace a composition, and no browser calls it a
        // replacement. That is a suggestion for an older word.
        var erased = till <= start && same + end === now.length && (/^delete/.test(e.inputType) || (start === caret && e.inputType !== "insertReplacementText"));
        var gone = caret - (erased ? same : Math.max(same, start));
        end = Math.min(end, was.length - caret);
        var fresh = now.slice(same, now.length - end);
        start = Math.min(start, same);
        caret = now.length - end;
        var shortcut = Object.keys(down).some(function (code) { return /^(Control|Alt|Meta)/.test(code); });
        while (gone-- > 0) strike("Backspace", "field");
        type(fresh);
        clearTimeout(resting);
        if (shortcut || fresh.indexOf("\n") >= 0 || (start === caret && start < FILLER.length / 2)) fill();
        else resting = setTimeout(rest, REST_MS);
    }

    function type(characters) {
        var run = "", send = function () {
            if (run && ready()) on.say({ type: "text", text: run });
            if (run) spend();
            run = "";
        };
        characters.forEach(function (one) {
            if (one === "\n") {
                send();
                strike("Enter", "field");
                return;
            }
            // Text comes to the PC as it is, so the row's Shift has to make the capital letter here. Two for one, as of a German sharp s,
            // would be one more than the next Backspace takes.
            var capital = one.toUpperCase();
            run += sticky.ShiftLeft && capital.length === one.length ? capital : one;
            // Ctrl for the next character is not for the rest of a swiped word.
            if (run.length >= MOST_TEXT || once().length) send();
        });
        send();
    }

    // After a Backspace the caret can stand behind a character of the filler,
    // and the next word would hang on to it. A long text is no use here either.
    function rest() {
        if (start === caret || (text.length > 5 * FILLER.length && /\s$/.test(text))) fill();
    }

    field.addEventListener("input", function (e) {
        // Safari takes a composed word out before it puts the final one in.
        if (!/^delete.*Composition/.test(e.inputType)) read(e);
    });
    field.addEventListener("compositionend", read);

    // ── An attached keyboard ──
    var locked = false;          // the browser has given the page the keys that it and the system keep
    var quiet = {};              // modifiers that the field has for itself, as an iPad's Shift and Option
    var waiting = null;          // a ControlLeft that may be the beginning of AltGr

    // Its place. Some keys come with a name alone, as the arrows on an Android
    // keyboard, Delete on an iPad, OK on a TV's remote and Print Screen with Alt
    // in Chrome, and that is their place too. The volume keys are for the device
    // that the sound comes out of.
    var NAMED = /^(Escape|Tab|Enter|Backspace|Insert|Delete|Home|End|PrintScreen|Page(Up|Down)|Arrow(Left|Right|Up|Down)|F\d\d?)$/;

    // What a Japanese or Korean keyboard switches the way of writing with.
    var UNRELEASED = /^(Lang[12]|Zenkaku|Hankaku|ZenkakuHankaku|Alphanumeric|Katakana|Hiragana|Romaji)$/;

    function place(e) {
        if (/Volume/.test(e.code)) return "";
        if (e.code && e.code !== "Unidentified") return e.code;
        return NAMED.test(e.key) ? e.key : "";
    }

    // With the field open, the keys of an input method and of the keyboard on
    // the screen stay there. The screen's keys have no place, except on an
    // iPhone or iPad, which makes one up from the letter. So there the letters
    // of an attached keyboard stay too, unless Ctrl or Cmd is down.
    function typed(e) {
        if (e.isComposing || e.keyCode === 229) return true;
        if ((!ios && e.code) || e.ctrlKey || e.metaKey) return false;
        return !NAMED.test(e.key) || (/^(Enter|Backspace)$/.test(e.key) && !e.shiftKey);
    }

    // The system can keep a modifier's release for itself, as with a shortcut
    // of its own. The next key tells. On a Windows layout with AltGr a key
    // that types something with it names neither Ctrl nor Alt, also when those
    // two are down themselves.
    function heal(e, code) {
        var graph = e.getModifierState("AltGraph");
        var real = { Control: e.ctrlKey || graph, Shift: e.shiftKey, Meta: e.metaKey, Alt: e.altKey || graph };
        Object.keys(down).forEach(function (held) {
            if (held !== code && modifier(held) && !real[held.replace(/Left|Right/, "")]) release(held, "board");
        });
    }

    function settle() {
        if (!waiting) return;
        clearTimeout(waiting);
        waiting = null;
        press("ControlLeft", "board");
    }

    // While the picture plays every key is the PC's. The menu and the card have
    // their own back by then, because the picture does not count as playing
    // under them.
    function onDown(e) {
        var code = place(e);
        if (!code || !ready()) return;
        // Windows says ControlLeft before AltGr. The PC does that by itself, for its own layout.
        if (windows && e.key === "AltGraph") {
            clearTimeout(waiting);
            waiting = null;
            release("ControlLeft", "board");
        }
        settle();
        heal(e, code);
        // By the letter or by its place. AltGr has no Ctrl here, so its Z is typed, which is a letter in Polish.
        if ((e.keyCode === 90 || code === "KeyZ") && either("Control") && either("Alt") && either("Shift")) {
            e.preventDefault();
            on.chord();
            return;
        }
        // The Windows key also opens the Start menu of the computer it is on, until the keyboard lock gives it to the page.
        if (!apple && !locked && (e.metaKey || /^Meta/.test(code))) return;
        if (open && typed(e)) {
            if (modifier(code)) quiet[code] = true;
            return;
        }
        e.preventDefault();
        // The bar's button that was clicked last still has the focus, and the browser would draw its ring at this key.
        if (!open) document.activeElement.blur();
        if (e.repeat && !holds(code, "board")) return;
        // It went up and nobody said so, as on a Mac with a key that is pressed twice while Cmd is down.
        if (e.repeat === false) release(code, "board");
        if (open && !modifier(code)) {
            fill();
            Object.keys(quiet).forEach(function (held) { press(held, "board"); });
            quiet = {};
        }
        if (windows && code === "ControlLeft" && !e.repeat) waiting = setTimeout(settle, ALTGR_MS);
        // Their release does not come, or comes only when the lock goes off. A release that comes here had no press before it.
        else if (e.type === "keyup" || (apple ? code === "CapsLock" : windows && (UNRELEASED.test(code) || UNRELEASED.test(e.key)))) strike(code, "board");
        else press(code, "board");
    }

    function onUp(e) {
        var code = place(e);
        // A Mac's Caps Lock goes up when its light goes off, and Windows tells a program of Print Screen only when it goes up.
        if (apple ? code === "CapsLock" : windows && code === "PrintScreen" && !holds(code, "board")) { onDown(e); return; }
        settle();
        delete quiet[code];
        if (!holds(code, "board")) return;
        e.preventDefault();
        // A Mac says nothing of the keys that go up while Cmd is down, and Windows nothing of one Shift while the other is down.
        if (apple && /^Meta/.test(code)) Object.keys(down).forEach(function (held) { if (!modifier(held)) release(held, "board"); });
        // Safari on a Mac tells of the first of two held Shift keys that goes up as of one that goes down, and of Ctrl, Option and Cmd too.
        if (apple && !ios) heal(e, code);
        if (windows && /^Shift/.test(code)) release(code === "ShiftLeft" ? "ShiftRight" : "ShiftLeft", "board");
        release(code, "board");
        if (!modifier(code)) spend();
    }

    document.addEventListener("keydown", onDown, true);
    document.addEventListener("keyup", onUp, true);

    // A game that crouches with Ctrl and walks with W would close the page
    // outside full screen, where the browser keeps Ctrl+W. It asks first.
    window.addEventListener("beforeunload", function (e) {
        if (!ready() || !either("Control")) return;
        e.preventDefault();
        e.returnValue = "playing";
    });

    // ── Open and closed ──
    var view = window.visualViewport, width = 0, high = 0, low = 0;
    var seen = false;            // a keyboard has come onto the screen

    function show() {
        open = true;
        seen = false;
        width = 0;
        row.hidden = false;
        field.focus({ preventScroll: true });
        fill();
        follow();
    }

    function shut() {
        if (!open) return;
        open = false;
        sticky = {};
        drop("row");
        paint();
        field.blur();
        fill();
        row.hidden = true;
        on.changed(false);
    }

    // The row stands on the phone's keyboard, or at the bottom where there is
    // none.
    function follow() {
        if (!open) return;
        if (view.width !== width) {
            width = view.width;
            high = low = view.height;
        }
        high = Math.max(high, view.height);
        low = Math.min(low, view.height);
        if (high - view.height > KEYBOARD) seen = true;
        // Android says nothing else when its keyboard is closed with Back. An
        // iPad gives the height back also for a keyboard that comes loose, and
        // there the field loses the focus instead.
        if (!apple && seen && high - low > KEYBOARD && high - view.height < BAR) { shut(); return; }
        var bottom = view.offsetTop + view.height;
        // With nothing under it the row keeps clear of the line at an iPad's bottom.
        row.classList.toggle("low", bottom > document.body.clientHeight - BAR);
        row.style.transform = "translateY(" + bottom + "px) translateY(-100%)";
        on.changed(true, bottom - row.offsetHeight);
    }

    // A window that loses the focus leaves it in the field, and gets it back there.
    field.addEventListener("blur", function () { if (document.activeElement !== field) shut(); });
    // A browser too old for this shows no picture either, and the page has to come up to say so.
    if (view) ["resize", "scroll"].forEach(function (name) { view.addEventListener(name, follow); });

    // A tap would take the focus out of the field, and the keyboard with it.
    document.addEventListener("mousedown", function (e) {
        if (!open) return;
        e.preventDefault();
        if (!row.contains(e.target)) fill();
    }, true);
    document.addEventListener("touchstart", function (e) { if (open && !row.contains(e.target)) fill(); }, { capture: true, passive: true });

    function letGo() {
        clearTimeout(waiting);
        waiting = null;
        sticky = {};
        quiet = {};
        drop();
        paint();
        if (!ready()) shut();
        else if (open) fill();
    }

    build();
    fill();

    return {
        /// Opens or closes the phone's keyboard and the row. An iPhone shows its keyboard only inside the tap that asks for it.
        toggle: function () { if (open) shut(); else if (ready()) show(); },
        /// Everything goes up. The keyboard goes too when the picture or the right is gone.
        letGo: letGo,
        /// Full screen began or ended, or the right changed. Alt+Tab, Ctrl+W and the Windows key are the PC's in full screen, where the
        /// browser has that. Esc has to be held to leave.
        lock: function () {
            if (!navigator.keyboard || !navigator.keyboard.lock) return;
            locked = false;
            if (on.counts() && document.fullscreenElement) navigator.keyboard.lock().then(function () { locked = true; }, function () {});
            else navigator.keyboard.unlock();
        }
    };
};
