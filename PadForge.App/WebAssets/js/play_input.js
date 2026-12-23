// What fingers do on the picture of Remote Play's page. js/play_client.js
// says what counts, and carries it to the PC.
//
//   var input = PlayInput(stage, video, {
//       plays:  function () {},                // a picture is on the screen, and nothing lies over it
//       fills:  function () {},                // it covers the stage, and what does not fit is cut off
//       counts: function () {},                // a finger on it touches the PC's screen
//       missed: function (touch, touches) {},  // this finger was meant for a control of the pad
//       vain:   function () {},                // a tap did nothing, because fingers do not count
//       say:    function (message) {}          // for the PC
//   });
//
// One finger touches the PC's screen where it is in the picture. A second one
// takes that back, and the two zoom and move the picture here, so that a
// small button can be hit. After that nothing counts until every finger is
// up.
var PlayInput = function (stage, video, on) {
    "use strict";
    var MOST_ZOOM = 5;
    var WHOLE_AGAIN = 1.1;       // a picture left with less zoom than this has none
    var EDGE = 16;               // a finger this near the picture touches its edge, where the PC's corners are
    var HOLD_MS = 250;           // the PC lets go after a second without a word
    var TAP_MS = 400;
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

    // ── Fingers ──
    var fingers = {};            // those on the picture, by the browser's number
    var touching = null;         // the one that is down on the PC
    var pinch = null;            // the two that zoom, and what was between them
    var spent = false;
    var holding = null;

    function count() { return Object.keys(fingers).length; }

    function each(list, act) { [].slice.call(list).forEach(act); }

    function tell(phase) {
        var b = box(zoom), share = function (at, length) { return Math.round(clamp(at / length, 0, 1) * 65535); };
        on.say({ type: "touch", at: [[0, phase, share(touching.x - b.x, b.w), share(touching.y - b.y, b.h)]] });
    }

    function down(finger) {
        var b = box(zoom);
        if (finger.x < b.x - EDGE || finger.x > b.x + b.w + EDGE || finger.y < b.y - EDGE || finger.y > b.y + b.h + EDGE) return;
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
        if (finger === touching) lift(phase);
        else if (finger.vain && !spent && phase === UP && Date.now() - finger.since < TAP_MS) on.vain();
        if (pinch && (finger === pinch.a || finger === pinch.b)) {
            pinch = null;
            if (zoom < WHOLE_AGAIN) { zoom = 1; fit(); }
        }
        if (!count()) spent = false;
    }

    function onStart(e) {
        if (!on.plays()) return;
        e.preventDefault();
        // A browser may not say that a finger is gone, as when the page was hidden meanwhile.
        for (var id in fingers) if (![].some.call(e.touches, function (t) { return String(t.identifier) === id; })) lose(id, CANCEL);
        each(e.changedTouches, function (t) {
            if (on.missed(t, e.touches)) return;
            var finger = fingers[t.identifier] = { x: t.clientX - stage.offsetLeft, y: t.clientY - stage.offsetTop, since: Date.now() };
            if (count() === 1 && !spent) down(finger);
            else if (count() === 2) {
                lift(CANCEL);
                spent = true;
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
            if (finger === touching) tell(MOVE);
        });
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
    }

    // The place that was between the two fingers stays between them.
    function follow() {
        var now = between(pinch.a, pinch.b);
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
            spent = count() > 0;
            if (!touching) return;
            clearInterval(holding);
            touching = null;
            on.say({ type: "letGo" });
        },
        /// How many pixels of the stage are free beside the picture without zoom, and under it.
        room: function () {
            var b = box(1);
            return { beside: Math.max(0, (stage.clientWidth - b.w) / 2), under: Math.max(0, (stage.clientHeight - b.h) / 2) };
        }
    };
};
