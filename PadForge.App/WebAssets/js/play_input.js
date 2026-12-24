// What fingers do on the picture of Remote Play's page. js/play_client.js
// says what counts, and carries it to the PC.
//
//   var input = PlayInput(stage, video, {
//       plays:  function () {},                // a picture is on the screen, and nothing lies over it
//       fills:  function () {},                // it covers the stage, and what does not fit is cut off
//       counts: function () {},                // a finger on it counts on the PC
//       touchpad: function () {},              // and moves the PC's pointer, as js/play_touchpad.js has it
//       missed: function (touch, touches) {},  // this finger was meant for the page or a control of the pad
//       vain:   function () {},                // a tap did nothing, because fingers do not count
//       say:    function (message) {}          // for the PC
//   });
//
// One finger touches the PC's screen where it is in the picture. A second one
// takes that back, and the two zoom and move the picture here, so that a
// small button can be hit. After that nothing counts until every finger is
// up. A thumb that rests beside the picture, where it holds the phone, is
// neither. With the touchpad the whole stage counts, and such a thumb still
// is none once another finger comes.
var PlayInput = function (stage, video, on) {
    "use strict";
    var MOST_ZOOM = 5;
    var WHOLE_AGAIN = 1.1;       // a picture left with less zoom than this has none
    var EDGE = 16;               // a finger this near the picture touches its edge, where the PC's corners are
    var AROUND = 64;             // so much is seen around the PC's pointer in a zoomed picture
    var HOLD_MS = 250;           // the PC lets go after a second without a word
    var TAP_MS = 400;
    var TOGETHER_MS = 300;       // two fingers land this soon after each other, or one of them only holds the phone
    var GONE_MS = 10000;         // one that has not moved for this long may be gone, whatever the browser says
    var DOWN = 0, MOVE = 1, UP = 2, CANCEL = 3;      // as the PC's PlayTouchPhase counts them

    function clamp(v, lo, hi) { return v < lo ? lo : v > hi ? hi : v; }

    // ── Where the picture is ──
    // Its zoom, and which place of it is at the stage's middle, as shares of
    // its width and height.
    var zoom = 1, midX = 0.5, midY = 0.5;

    // Its box on the stage, and how many times its size without zoom and
    // whole that is. It covers the stage where it can, and stands at the
    // middle where it is smaller.
    function box(zoom) {
        var w = stage.clientWidth, h = stage.clientHeight, vw = video.videoWidth || 16, vh = video.videoHeight || 9;
        var whole = Math.min(w / vw, h / vh), scale = (on.fills() ? Math.max(w / vw, h / vh) : whole) * zoom;
        var from = function (room, length, mid) {
            return length <= room ? (room - length) / 2 : clamp(room / 2 - mid * length, room - length, 0);
        };
        return { x: from(w, vw * scale, midX), y: from(h, vh * scale, midY), w: vw * scale, h: vh * scale, times: scale / whole };
    }

    function fit() {
        var w = stage.clientWidth, h = stage.clientHeight, b = box(zoom);
        if (!(b.w > 0 && b.h > 0)) return;
        midX = (w / 2 - b.x) / b.w;
        midY = (h / 2 - b.y) / b.h;
        // The video element is as large as the stage and has the whole picture at its middle.
        video.style.transform = b.times === 1 ? "" : "translate(" + (b.x - (w * b.times - b.w) / 2) + "px, " +
            (b.y - (h * b.times - b.h) / 2) + "px) scale(" + b.times + ")";
    }

    // Moves a zoomed picture until this place of it can be seen.
    function show(x, y) {
        var b = box(zoom), atX = b.x + x / 65535 * b.w, atY = b.y + y / 65535 * b.h;
        midX += (atX - clamp(atX, AROUND, stage.clientWidth - AROUND)) / b.w;
        midY += (atY - clamp(atY, AROUND, stage.clientHeight - AROUND)) / b.h;
        fit();
    }

    // ── Fingers ──
    var fingers = {};            // those on the picture, by the browser's number
    var touching = null;         // the one that is down on the PC
    var pinch = null;            // the two that zoom, and what was between them
    var holding = null;

    var touchpad = PlayTouchpad(stage, {
        counts: on.counts, vain: on.vain, say: on.say,
        box: function () { return box(zoom); }, show: show, zoom: begin
    });

    function count() { return Object.keys(fingers).length; }

    function each(list, act) { [].slice.call(list).forEach(act); }

    function tell(phase) {
        var b = box(zoom), share = function (at, length) { return Math.round(clamp(at / length, 0, 1) * 65535); };
        on.say({ type: "touch", at: [[0, phase, share(touching.x - b.x, b.w), share(touching.y - b.y, b.h)]] });
    }

    function lands(t) {
        var b = box(zoom), x = t.clientX - stage.offsetLeft, y = t.clientY - stage.offsetTop, now = Date.now();
        return { x: x, y: y, from: { x: x, y: y }, since: now, moved: now,
                 beside: x < b.x - EDGE || x > b.x + b.w + EDGE || y < b.y - EDGE || y > b.y + b.h + EDGE };
    }

    function landedLately(finger) { return Date.now() - finger.since <= TOGETHER_MS; }

    // Not down on the PC: a thumb that holds the phone, or a finger that may be gone.
    function rests(id) {
        var finger = fingers[id];
        return finger !== touching && (finger.beside && !pinch ? !landedLately(finger) : Date.now() - finger.moved > GONE_MS);
    }

    function down(finger) {
        if (finger.beside) return;
        if (!on.counts()) { finger.vain = true; return; }
        touching = finger;
        tell(DOWN);
        holding = setInterval(function () { on.say({ type: "hold" }); }, HOLD_MS);
    }

    function lift(phase) {
        if (!touching) return;
        clearInterval(holding);
        tell(phase);
        touching = null;
    }

    function lose(id, phase) {
        var finger = fingers[id];
        delete fingers[id];
        touchpad.up(finger, phase === CANCEL);
        if (finger === touching) lift(phase);
        else if (finger.vain && phase === UP && Date.now() - finger.since < TAP_MS) on.vain();
        if (pinch && (finger === pinch.a || finger === pinch.b)) {
            pinch = null;
            if (zoom < WHOLE_AGAIN) { zoom = 1; fit(); }
        }
    }

    function onStart(e) {
        if (!on.plays()) return;
        e.preventDefault();
        // A browser may not say that a finger is gone, as when the page was hidden meanwhile. The next one can have its number.
        for (var id in fingers) if (rests(id) || ![].some.call(e.touches, function (t) { return String(t.identifier) === id; })) lose(id, CANCEL);
        each(e.changedTouches, function (t) {
            if (fingers[t.identifier]) lose(t.identifier, CANCEL);
            if (on.missed(t, e.touches)) return;
            var finger = lands(t);
            if (finger.beside && touching && !landedLately(touching)) return;
            fingers[t.identifier] = finger;
            if (on.touchpad()) touchpad.down(finger, count() === 1);
            else if (count() === 1) down(finger);
            else if (count() === 2) {
                lift(CANCEL);
                begin();
            }
        });
    }

    function onMove(e) {
        each(e.changedTouches, function (t) {
            var finger = fingers[t.identifier];
            if (!finger) return;
            e.preventDefault();
            finger.x = t.clientX - stage.offsetLeft;
            finger.y = t.clientY - stage.offsetTop;
            finger.moved = Date.now();
            if (finger === touching) tell(MOVE);
            // One that slides on the touchpad holds no phone, wherever it came down.
            else if (on.touchpad() && between(finger, finger.from).apart > EDGE) finger.beside = false;
        });
        touchpad.moved();
        if (pinch) follow();
    }

    function onEnd(e, phase) {
        each(e.changedTouches, function (t) { if (fingers[t.identifier]) lose(t.identifier, phase); });
    }

    // ── Two fingers ──
    function between(a, b) {
        return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2, apart: Math.max(1, Math.sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y))) };
    }

    function begin() {
        var two = Object.keys(fingers).map(function (id) { return fingers[id]; }), now = between(two[0], two[1]), b = box(zoom);
        pinch = { a: two[0], b: two[1], apart: now.apart, zoom: zoom, x: (now.x - b.x) / b.w, y: (now.y - b.y) / b.h };
        two[0].vain = two[1].vain = false;               // no taps any more
    }

    // The place that was between the two fingers stays between them.
    function follow() {
        var now = between(pinch.a, pinch.b);
        // Two that zoom hold no phone, so the one that stays waits for the next stroke.
        if (Math.abs(now.apart - pinch.apart) > EDGE) pinch.a.beside = pinch.b.beside = false;
        zoom = clamp(pinch.zoom * now.apart / pinch.apart, 1, MOST_ZOOM);
        var b = box(zoom);
        midX = pinch.x + (stage.clientWidth / 2 - now.x) / b.w;
        midY = pinch.y + (stage.clientHeight / 2 - now.y) / b.h;
        fit();
    }

    // Touch events and not pointer events: one of them has every finger that
    // moved at that moment, and they stop the clicks a browser makes of
    // touches.
    stage.addEventListener("touchstart", onStart, { passive: false });
    stage.addEventListener("touchmove", onMove, { passive: false });
    stage.addEventListener("touchend", function (e) { onEnd(e, UP); });
    stage.addEventListener("touchcancel", function (e) { onEnd(e, CANCEL); });

    return {
        /// The stage or the picture has another size.
        fit: fit,
        /// Shows all of the picture again.
        whole: function () {
            zoom = 1;
            midX = midY = 0.5;
            fit();
        },
        /// Everything goes up on the PC, and the fingers that are still down count for nothing.
        letGo: function () {
            touchpad.letGo();
            if (!touching) return;
            clearInterval(holding);
            touching = null;
            on.say({ type: "letGo" });
        },
        /// The PC says where its pointer is.
        pointer: touchpad.pointer,
        /// Where a place of the window is in the picture, as {x, y} from 0 to 65535. Beside the picture null, or its nearest edge when held.
        place: function (x, y, held) {
            var b = box(zoom), left = x - stage.offsetLeft - b.x, top = y - stage.offsetTop - b.y;
            if (!held && (left < 0 || top < 0 || left >= b.w || top >= b.h)) return null;
            // A mouse gets to the last pixel here and never past it, and that is the PC's last one, where a hidden taskbar waits.
            return { x: Math.round(clamp(left / (b.w - 1), 0, 1) * 65535), y: Math.round(clamp(top / (b.h - 1), 0, 1) * 65535) };
        },
        /// How many pixels of the stage are free beside the picture without zoom, and under it.
        room: function () {
            var b = box(1);
            return { beside: Math.max(0, (stage.clientWidth - b.w) / 2), under: Math.max(0, (stage.clientHeight - b.h) / 2) };
        }
    };
};
