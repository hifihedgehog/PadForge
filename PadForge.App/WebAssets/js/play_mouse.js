// A mouse on the picture of Remote Play's page, as on a computer or on a
// tablet with a trackpad. js/play_client.js says what counts, and carries it
// to the PC.
//
//   var mouse = PlayMouse(stage, {
//       plays:  function () {},              // a picture is on the screen, and nothing lies over it
//       counts: function () {},              // a mouse on it moves the PC's pointer
//       keeps:  function () {},              // the click that begins now is for the page, and the PC hears nothing of it
//       place:  function (x, y, held) {},    // where that place of the window is in the picture, as {x, y} from 0 to
//                                            // 65535. Outside the picture null, or its nearest edge when held
//       say:    function (message) {},       // for the PC
//       locked: function (on) {}             // the browser has locked the mouse, or it is free again
//   });
//
// On the desktop the PC's pointer goes where the mouse points. A game that
// hides the pointer turns its view by how far the mouse goes, and a hand goes
// further than a window is wide. So a press in the picture locks the mouse
// then. It is free again when the PC shows its pointer, or after Esc.
//
// Fingers belong to js/play_input.js, and so does a pen where the browser makes
// touches of its tip, as on Windows, Android and an iPad. On a Mac, and in
// Firefox on Linux, the browser tells of a pen as of a mouse, and it is one here.
var PlayMouse = function (stage, on) {
    "use strict";
    var STEP_MS = 4;             // at most 250 messages a second
    var HOLD_MS = 250;           // the PC lets go after a second without a word
    var ANSWER_MS = 250;         // the first move waits this long for the PC's word about its pointer
    var SURE_MS = 150;           // a game may show its pointer for a moment between two of its menus
    var FRESH_MS = 2000;         // how long after a press the mouse may still lock
    var REST_MS = 1300;          // Chrome locks no mouse for this long after Esc
    var TAP_MS = 80;             // a game that reads its keys once a frame sees one that is down this long
    var NOTCH = 120;             // of a wheel, as Windows counts
    var PER = [1.2, 40, 120];    // of that in a pixel, a line and a page: 100 pixels are a notch, and so are 3 lines
    var BITS = [1, 4, 2, 8, 16]; // a button in "buttons" of an event, by the button's number
    var FREE = 0, ASKED = 1, LOCKED = 2;
    var MAC = /^Mac/.test(navigator.platform) && !navigator.maxTouchPoints;      // an iPad says that it is one too
    // No touches come of a pen here. Firefox on Android makes them. It can call itself one on Linux, but its platform is always ARM.
    var PENS = MAC || (/^Linux x86/.test(navigator.platform) && /Firefox/.test(navigator.userAgent));

    function now() { return performance.now(); }

    function counting() { return on.plays() && on.counts(); }

    function points(e) { return e.pointerType === "mouse" || (PENS && e.pointerType === "pen"); }

    // ── The PC's pointer ──
    var shown = true, since = 0;                // as the PC said last, and since when
    var stale = true;                           // the page has not asked for it, or has let go since

    // While it is hidden the mouse has no place on the PC. A game would take a
    // place for a wild turn of the view.
    function turns() { return lock === LOCKED || !shown; }

    // A game may have taken the pointer while the page did not look, so the
    // next move waits for the PC's word.
    function askFirst() {
        if (!stale) return;
        stale = false;
        last = now() + ANSWER_MS;
        on.say({ type: "pointer" });
    }

    // The PC draws its pointer into the picture. The browser's own, a little
    // ahead of it, would be a second one.
    function steer() { stage.classList.toggle("steers", inside && shown); }

    // ── Motion ──
    var x = 0, y = 0, moved = false;            // where the mouse is in the window, and the PC has not heard of it
    var dx = 0, dy = 0;                         // how far it went, less what the PC has heard
    var inside = false;                         // it is in the picture
    var raw = null;                             // the browser tells before the frame how far. Null until there is a mouse
    var timer = null, last = -Infinity;

    function track(e) {
        if (lock === LOCKED || (e.clientX === x && e.clientY === y)) return;
        x = e.clientX;
        y = e.clientY;
        moved = true;
    }

    // Safari joins moves into one event, and gives it the distance of the last
    // of them alone. The others stand in its parts, with the system's
    // acceleration in them. So the page does not ask Safari for motion without
    // it, or the last part would not be the event's. Over plain HTTP Safari
    // keeps the parts to itself, and only the last move counts.
    function add(e) {
        var parts = e.getCoalescedEvents ? e.getCoalescedEvents() : [], end = parts[parts.length - 1];
        if (!end || end.movementX !== e.movementX || end.movementY !== e.movementY) parts = [e];
        parts.forEach(function (part) { dx += part.movementX; dy += part.movementY; });
    }

    function go(message) {
        last = now();
        on.say(message);
    }

    // Says what the mouse did up to now.
    function flush() {
        clearTimeout(timer);
        timer = null;
        if (moved && lock !== LOCKED) {
            moved = false;
            // One that has just left the picture or the window is at the
            // picture's edge, where a hidden taskbar waits.
            var here = on.place(x, y, false), near = here || held || inside;
            inside = !!here;
            steer();
            if (!near || shown) dx = dy = 0;
            if (near && shown) {
                here = here || on.place(x, y, true);
                go({ type: "mouse", x: here.x, y: here.y });
            }
        }
        var across = Math.trunc(dx), down = Math.trunc(dy);
        if (!across && !down) return;
        dx -= across;
        dy -= down;
        go({ type: "mouse", dx: across, dy: down });
    }

    // At once, or with what comes meanwhile when the last message was just now.
    function soon() {
        if (timer || !(moved || Math.abs(dx) >= 1 || Math.abs(dy) >= 1)) return;
        var wait = last + STEP_MS - now();
        if (wait > 0) timer = setTimeout(flush, wait); else flush();
    }

    // Chrome and Firefox tell of motion as it comes, and again with the next
    // frame. The first of the two is up to a frame ahead. Firefox 140 to 147
    // says there that every move went nowhere. The buttons are read from the
    // second, which has their changes too.
    function onRaw(e) {
        if (!points(e) || own || !counting()) return;
        askFirst();
        if (e.movementX || e.movementY) raw = true;
        if (turns()) { dx += e.movementX; dy += e.movementY; }
        track(e);
        soon();
    }

    // ── Buttons ──
    var seen = 0;                               // the buttons that are down here
    var held = 0;                               // those that are down on the PC
    var own = false;                            // the page keeps the press that is on, until every button is up
    var pointer = 0, holding = null;

    function tell(bits, down) {
        BITS.forEach(function (bit, button) { if (bits & bit) on.say({ type: "button", button: button, on: down }); });
    }

    // While a button is down the picture keeps the mouse, also outside the
    // window. A locked mouse is kept already, and the browser refuses it.
    function keep() {
        if (held && lock !== LOCKED) try { stage.setPointerCapture(pointer); } catch (e) { /* the press counts without it */ }
    }

    // Only the first button that goes down makes a pointerdown, and only the
    // last one that goes up a pointerup. Between them a change of the buttons
    // is a pointermove that names one. A button that went down beside the
    // picture is not the PC's. One that went up where the page does not hear
    // of it is up with the next event.
    function onPointer(e) {
        if (!points(e)) return;
        var fresh = e.type === "pointerdown" ? e.buttons : e.button < 0 ? 0 : e.buttons & ~seen;
        seen = e.buttons;
        if (e.type === "pointerdown") own = !e.button && on.keeps();
        if (own) { own = seen > 0; return; }
        if (!counting()) { letGo(); return; }
        if (raw === null) {
            // The first mouse. A phone never has to tell of its fingers this way.
            raw = false;
            stage.addEventListener("pointerrawupdate", onRaw);
        }
        askFirst();
        if (e.type === "pointermove" && !raw && turns()) add(e);
        track(e);
        if (fresh && lock !== LOCKED) {
            // It lands where the mouse points, whoever moved the PC's pointer since.
            if (on.place(x, y, false)) moved = true; else fresh = 0;
        }
        var gone = held & (~e.buttons | fresh);
        if (!fresh && !gone) { soon(); return; }
        flush();
        tell(gone, false);
        tell(fresh, true);
        held = (held & ~gone) | fresh;
        clearInterval(holding);
        if (held) holding = setInterval(function () { on.say({ type: "hold" }); }, HOLD_MS);
        if (!fresh) return;
        pointer = e.pointerId;
        keep();
        pressedAt = now();
        follow();
    }

    // ── The lock ──
    var lock = FREE;
    var ours = false;                           // the page ends it, and not the user
    var plain = MAC && /^Apple/.test(navigator.vendor);     // the lock keeps the system's acceleration, always in Safari
    var promised = false;                       // the browser answers a request by a promise
    var resumes = false;                        // it ended because the PC showed its pointer
    var pressedAt = -Infinity, freedAt = -Infinity;
    var sure = null, again = null;

    // The mouse is locked while the PC hides its pointer, and free while it
    // shows it, once the PC has said the same again a moment later. It takes a
    // press in the picture, before or after the pointer went: a click on
    // Resume in a game's menu is one. After that the lock comes back by itself
    // when the game closes its inventory.
    function follow() {
        clearTimeout(sure);
        if (!counting() || shown !== (lock === LOCKED)) return;
        if (!shown && !(inside && (resumes || now() - pressedAt < FRESH_MS))) return;
        if (now() - since < SURE_MS) sure = setTimeout(function () { on.say({ type: "pointer" }); }, SURE_MS);
        else if (shown) { resumes = true; leave(); }
        else ask();
    }

    // The PC adds an acceleration of its own, so the one of this system stays
    // out where the browser can do that for every move.
    function ask() {
        if (lock !== FREE || !stage.requestPointerLock) return;
        lock = ASKED;
        var answer = plain ? stage.requestPointerLock() : stage.requestPointerLock({ unadjustedMovement: true });
        promised = !!answer;
        if (answer) answer.then(null, refused);
    }

    function refused(why) {
        if (lock !== ASKED) return;
        lock = FREE;
        if (!plain && (!why || why.name === "NotSupportedError")) { plain = true; ask(); }
        else if (now() - freedAt < REST_MS) again = setTimeout(follow, freedAt + REST_MS - now());
    }

    function leave() {
        ours = true;
        document.exitPointerLock();
    }

    document.addEventListener("pointerlockchange", function () {
        var is = document.pointerLockElement === stage;
        if (is && lock === FREE) leave();       // the page let go before the browser was ready
        if (is ? lock === ASKED : lock === LOCKED) {
            flush();
            lock = is ? LOCKED : FREE;
            if (is || !ours) resumes = false;
            if (!is) freedAt = now();
            if (!is && !ours) {
                pressedAt = -Infinity;
                esc = setTimeout(sayEscape, 50);
            }
            keep();
            on.locked(is);
            follow();
        }
        if (!is) ours = false;
    });
    document.addEventListener("pointerlockerror", function () { if (!promised) refused(); });

    // ── Esc ──
    var ctrl = false;                           // a Ctrl key is down
    var knownAt = -Infinity;                    // when an Esc that the page heard went up. A finger ends a lock too, in Firefox
    var esc = null, escDown = false;            // the Esc that goes to the PC from here, and it is down there
    var kept = false;                           // the browser kept the one that is down here

    // Esc frees the mouse, and it opens the menu of nearly every game. Chrome
    // and Firefox keep it for themselves, so it goes to the PC from here. A
    // lock that ended because another window is in front was no Esc.
    function sayEscape() {
        if (!document.hasFocus() || document.hidden || now() - knownAt < 500) return;
        kept = escDown = true;
        on.say({ type: "key", code: "Escape", on: true });
        esc = setTimeout(function () {
            escDown = false;
            on.say({ type: "key", code: "Escape", on: false });
        }, TAP_MS);
    }

    // Chrome keeps only the press. While the key stays down the page gets its
    // repeats, and they would open the game's menu a second time.
    window.addEventListener("keydown", function (e) {
        ctrl = e.ctrlKey;
        if (e.code !== "Escape") return;
        if (kept && e.repeat) {
            e.preventDefault();
            e.stopImmediatePropagation();
            return;
        }
        kept = false;
        knownAt = Infinity;                     // it is still down
    }, true);
    window.addEventListener("keyup", function (e) {
        ctrl = e.ctrlKey;
        if (e.code !== "Escape") return;
        kept = false;
        knownAt = now();
    }, true);
    window.addEventListener("touchstart", function () { knownAt = now(); }, { capture: true, passive: true });

    // ── The wheel ──
    var wheelX = 0, wheelY = 0;                 // how far it turned, less what the PC has heard

    // How far a wheel turned on one axis, 120 to a notch. A browser counts
    // whole notches in wheelDelta, and there it does not matter how far one
    // scrolls on this device. Only Firefox on a Mac does not, and onWheel knows
    // a wheel there by its unit. Chrome divides them by the zoom of the page, and
    // the window is wider than the page by about as much. A trackpad has
    // lengths, with a wheelDelta that is three times as long on a Mac and in
    // Firefox. A Mac makes a notch as long as it was fast, down to a tenth of a
    // line, and in Safari only a wheel has such fine fractions of a pixel.
    // There an event is one notch.
    function turned(length, delta, mode) {
        var eighths = length * 8 * (window.devicePixelRatio || 1);
        var count = (delta % NOTCH ? delta * window.outerWidth / window.innerWidth : delta) / NOTCH, whole = Math.round(count);
        var notches = Math.abs(count - whole) < Math.abs(whole) / 20 && Math.abs(delta + 3 * length) > 2;
        if (MAC && (notches || Math.abs(eighths - Math.round(eighths)) > 0.0005)) return length < 0 ? -NOTCH : NOTCH;
        return notches ? -whole * NOTCH : length * PER[mode];
    }

    function onWheel(e) {
        if (!counting()) return;
        e.preventDefault();
        // Two fingers that pinch on a trackpad come as a wheel with Ctrl, and
        // no key is down. That would scroll on the PC, so it goes nowhere.
        if (e.ctrlKey && !ctrl) return;
        track(e);
        if (lock !== LOCKED && !on.place(x, y, false)) return;
        // The lengths are read first. Firefox counts in lines for a script that
        // looks at the unit before them. On a Mac the unit comes first, because
        // only a wheel has lines there. An event of it is one notch.
        var lines = MAC && e.deltaMode === 1;
        function way(length, delta) { return lines ? Math.sign(length) * NOTCH : turned(length, delta, e.deltaMode); }
        var down = way(e.deltaY, e.wheelDeltaY), across = way(e.deltaX, e.wheelDeltaX);
        // A Mac turns the wheel sideways while Shift is down. That is up to the
        // PC, which has the key too.
        if (e.shiftKey && !down) { down = across; across = 0; }
        wheelX += across;
        wheelY -= down;
        var goX = Math.trunc(wheelX), goY = Math.trunc(wheelY);
        if (!goX && !goY) return;
        wheelX -= goX;
        wheelY -= goY;
        flush();
        on.say({ type: "wheel", x: goX, y: goY });
    }

    ["pointerdown", "pointermove", "pointerup", "pointercancel", "pointerleave"].forEach(function (name) { stage.addEventListener(name, onPointer); });
    stage.addEventListener("wheel", onWheel, { passive: false });
    // What a browser does by itself: it scrolls with the middle button, goes
    // back and forward in its history with the buttons at the side when they go
    // up, and Safari zooms the page. A pointerdown that is stopped has no
    // mouseup, so that one stays as it is.
    ["mousedown", "mouseup", "gesturestart"].forEach(function (name) {
        stage.addEventListener(name, function (e) { if (counting()) e.preventDefault(); });
    });

    function letGo() {
        [timer, sure, again, esc].forEach(function (id) { clearTimeout(id); });
        clearInterval(holding);
        if (held || escDown) on.say({ type: "letGo" });
        timer = null;
        held = dx = dy = wheelX = wheelY = 0;
        moved = inside = escDown = ctrl = false;
        stale = true;
        knownAt = -Infinity;
        if (lock === ASKED) lock = FREE;
        if (lock === LOCKED) leave();
        steer();
    }

    return {
        /// The PC says whether its pointer is to be seen.
        pointer: function (news) {
            var is = news.shown !== false;
            if (is !== shown) {
                shown = is;
                since = now();
                steer();
            }
            last = -Infinity;       // the first move waited for this
            flush();
            follow();
        },
        /// Everything goes up on the PC, and a lock ends.
        letGo: letGo
    };
};
