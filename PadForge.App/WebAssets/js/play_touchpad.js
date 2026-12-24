// The picture of Remote Play's page as a laptop's touchpad. One finger moves
// the PC's pointer from where it is, and a tap clicks there. That is for small
// things on a small phone, and for games that take a mouse and no touches.
// js/play_input.js reads the fingers, leaves out those of the drawn pad, and
// hands the others over.
//
//   var touchpad = PlayTouchpad(stage, {
//       counts: function () {},          // this device may control the PC
//       vain:   function () {},          // a tap did nothing, because it may not
//       say:    function (message) {},   // for the PC
//       box:    function () {},          // {x, y, w, h}: all of the picture on the stage, with its zoom
//       show:   function (x, y) {},      // a zoomed picture moves until this place of it can be seen, 0 to 65535 each
//       zoom:   function () {}           // from now on the two fingers zoom the picture here
//   });
//
// A finger is one object from its down to its up. Its x and y are CSS pixels
// of the stage and change in place. "beside" says that it came down beside the
// picture and has not slid since, as a thumb does that holds the phone.
//
// While the PC shows its pointer, this script knows where that is and says
// where it goes, so a zoomed picture can follow it. A game hides the pointer
// and wants the counts of a mouse. The PC is asked which of the two it is
// whenever a first finger comes down. The motion does not wait for the answer.
// A place that comes after the pointer was moved from here is out of date and
// not used. So the PC is asked again when a finger that moved by counts is up,
// or on a slow line the place would never be known.
var PlayTouchpad = function (stage, on) {
    "use strict";
    var WHOLE = 65535, NOTCH = 120;
    var LEFT = 0, MIDDLE = 1, RIGHT = 2;         // as a browser counts the buttons
    var MOVE = 1, SCROLL = 2;

    // Lengths are CSS pixels, about six to a millimeter of a phone's glass.
    // libinput reads the touchpads of Linux laptops. CRD is Chrome Remote
    // Desktop.
    var STILL = 8;               // a tap may wander this far. libinput, evdev-mt-touchpad-tap.c: 1.3 mm
    var LONG_MS = 650;           // a finger that rests this long is a right click. Moonlight, abstouch.cpp
    // A tapped button goes down when the finger is up again. It stays down
    // long enough for a game that looks at it once a frame, and for a finger
    // that comes back to take it over and drag. libinput and selkies.
    var DOWN_MS = 180;
    var UP_MS = 40;              // between two taps, so that such a game counts two
    var TAP_MS = 400;            // a finger that comes back for longer holds the button, and Windows would see no double click
    var EDGE = 31, EDGE_MS = 300;    // a drag that ran out of glass waits for the finger to come back. libinput, 5 mm
    var HOLD_MS = 250;           // as in js/play_input.js
    var ANSWER_MS = 1000;        // the PC does not answer a device without the right, so a question is not open forever
    // The pointer goes as far on the glass as a slow finger does, and three
    // times as far as a fast one. selkies, input.ts, in pixels a millisecond.
    var SLOW = 0.15, FAST = 1.2, MOST = 3, SMOOTH_MS = 25;
    var COUNTS = 1920;           // of a mouse, for a way as wide as the picture. Moonlight, reltouch.cpp, with a Full HD picture
    var WHEEL = 1296;            // for a way as high as the picture: 1080 lines, 100 to a notch. Chromium, web_input_event_builders_win.cc
    // A quick scroll comes to rest by itself. CRD, gesture_interpreter.cc and fling_tracker.cc. It is over where
    // Android starts none, ViewConfiguration.java: 50 pixels a second. Slower ones look still, and a tap counts.
    var GLIDE_MS = 250, GLIDE_END = 0.05;
    var STOPPED_MS = 80;         // fingers that stood still for this long before they left. Chromium, velocity_tracker.cc

    function clamp(v, lo, hi) { return v < lo ? lo : v > hi ? hi : v; }

    function length(x, y) { return Math.sqrt(x * x + y * y); }

    function say(message) { if (on.counts()) on.say(message); }

    // ── Buttons ──
    var held = null;             // the one that is down on the PC
    var dragged = false;         // the pointer has moved with it
    var next = null;             // the one that goes down in a moment, for a second tap
    var holding = null, waiting = null;

    // One thing waits at a time: a resting finger, a tapped button, a second tap, or a drag at the glass's edge.
    function later(act, ms) {
        clearTimeout(waiting);
        waiting = setTimeout(act, ms);
    }

    function press(button) {
        held = button;
        next = null;
        say({ type: "button", button: held, on: true });
        holding = setInterval(function () { say({ type: "hold" }); }, HOLD_MS);
        later(release, DOWN_MS);
    }

    function release() {
        if (held === null) return;
        clearInterval(holding);
        say({ type: "button", button: held, on: false });
        held = null;
        dragged = false;
    }

    function click(button) {
        var again = held !== null;
        release();
        if (!on.counts()) {
            if (button === LEFT) on.vain();
            return;
        }
        if (go(0, 0)) return;    // the pointer was out of sight, and nobody clicks on what they do not see
        if (again) {
            next = button;
            later(function () { press(next); }, UP_MS);
        } else press(button);
    }

    // ── The pointer ──
    var place = null;            // where the PC shows it, with fractions
    var asked = null;            // since when the PC owes an answer
    var fresh = true;            // the pointer has not moved from here since the question

    function ask() {
        var now = performance.now();
        if (!on.counts() || (asked !== null && now - asked < ANSWER_MS)) return;
        asked = now;
        fresh = true;
        say({ type: "pointer" });
    }

    // Its place along one side of the picture. When that is out of sight, in a
    // zoomed picture or on another display, the middle of what is in sight.
    function seen(v, from, size, room) {
        var first = Math.floor(clamp(-from / size, 0, 1) * WHOLE), last = Math.ceil(clamp((room - from) / size, 0, 1) * WHOLE);
        return v >= first && v <= last ? v : (first + last) / 2;
    }

    // Moves it by pixels of the stage, and tells whether the PC heard of it.
    function go(dx, dy) {
        if (!on.counts()) return false;
        var b = on.box(), to;
        if (place) {
            var x = Math.round(place.x), y = Math.round(place.y);
            place.x = clamp(seen(place.x, b.x, b.w, stage.clientWidth) + dx / b.w * WHOLE, 0, WHOLE);
            place.y = clamp(seen(place.y, b.y, b.h, stage.clientHeight) + dy / b.h * WHOLE, 0, WHOLE);
            to = { type: "mouse", x: Math.round(place.x), y: Math.round(place.y) };
            if (to.x === x && to.y === y) return false;
            on.show(to.x, to.y);
        } else {
            var by = whole(dx / b.w * COUNTS, dy / b.w * COUNTS, 1);
            if (!by) return false;
            to = { type: "mouse", dx: by.x, dy: by.y };
        }
        fresh = false;
        on.say(to);
        return true;
    }

    function gain(speed) {
        var t = clamp((speed - SLOW) / (FAST - SLOW), 0, 1);
        return 1 + (MOST - 1) * t * t * (3 - 2 * t);
    }

    // ── The wheel ──
    var glides = null;           // the way of a scroll that goes on without fingers

    // What is under the pointer goes with the fingers. A game counts notches,
    // so it gets whole ones.
    function scroll(dx, dy) {
        var h = on.box().h, by = whole(-dx * path.across / h * WHEEL, dy * path.down / h * WHEEL, place ? 1 : NOTCH);
        if (by) say({ type: "wheel", x: by.x, y: by.y });
    }

    function glide() {
        var way = path, from = performance.now(), gone = 0, speed = length(way.vx, way.vy);
        if (!place || from - way.at > STOPPED_MS || speed < GLIDE_END) return;
        glides = way;
        requestAnimationFrame(function step() {
            if (glides !== way) return;
            var left = Math.exp((from - performance.now()) / GLIDE_MS), to = GLIDE_MS * (1 - left);
            scroll(way.vx * (to - gone), way.vy * (to - gone));
            gone = to;
            if (place && speed * left > GLIDE_END) requestAnimationFrame(step); else glides = null;
        });
    }

    // ── Fingers ──
    var fingers = [];            // those of this gesture. After it none counts until all are up
    var does = 0;                // what they do. Nothing until they have gone far enough to tell
    var tap = null;              // the button they click if they leave now
    var path = null;             // the way of the finger, or of the middle between two

    function middle() {
        var at = { x: 0, y: 0 };
        fingers.forEach(function (f) { at.x += f.x / fingers.length; at.y += f.y / fingers.length; });
        return at;
    }

    function apart() { return fingers.length === 2 ? length(fingers[0].x - fingers[1].x, fingers[0].y - fingers[1].y) : 0; }

    function begin() {
        var at = middle();
        does = 0;
        path = { fromX: at.x, fromY: at.y, apart: apart(), x: at.x, y: at.y, at: performance.now(), speed: 0, vx: 0, vy: 0, restX: 0, restY: 0 };
    }

    // The whole steps of what has come together. The rest waits for more.
    function whole(x, y, step) {
        x += path.restX;
        y += path.restY;
        path.restX = x % step;
        path.restY = y % step;
        x -= path.restX;
        y -= path.restY;
        return x || y ? { x: x, y: y } : null;
    }

    function end() {
        clearTimeout(waiting);
        fingers = [];
        does = 0;
    }

    function zoom() {
        end();
        on.zoom();
    }

    function atEdge(finger) {
        return Math.min(finger.x, finger.y, stage.clientWidth - finger.x, stage.clientHeight - finger.y) < EDGE;
    }

    // The click waits for the lift, so a finger that rests and then goes on
    // only moves the pointer. One that holds the phone clicks nothing.
    function rested() {
        tap = tap === LEFT && held === null && !fingers[0].beside && on.counts() ? RIGHT : null;
        if (tap === RIGHT && navigator.vibrate) navigator.vibrate(20);
    }

    return {
        /// first: no other finger is on the picture.
        down: function (finger, first) {
            if (first) {
                if (next !== null) press(next);
                // A touch that stops a scroll, or drops what was dragged to the edge, clicks nothing.
                tap = glides || dragged ? null : LEFT;
                glides = null;
                fingers = [finger];
                later(rested, held === null ? LONG_MS : TAP_MS);
                ask();
            } else {
                if (!fingers.length || (does === MOVE && held !== null)) return;     // a drag goes on with its finger
                release();
                fingers.push(finger);
                tap = tap === null || fingers.length > 3 ? null : fingers.length === 2 ? RIGHT : MIDDLE;
            }
            begin();
            if (fingers.length === 2 && !on.counts()) zoom();
        },
        /// At least one finger is at another place.
        moved: function () {
            if (!fingers.length) return;
            var at = middle(), dx = at.x - path.x, dy = at.y - path.y, now = performance.now();
            if (dx || dy) {
                // A browser's clock may stand still between two moves.
                var took = Math.max(1, now - path.at), part = 1 - Math.exp(-took / SMOOTH_MS);
                path.speed += (length(dx, dy) / took - path.speed) * part;
                path.vx += (dx / took - path.vx) * part;
                path.vy += (dy / took - path.vy) * part;
                path.at = now;
            }
            path.x = at.x;
            path.y = at.y;
            if (!does) {
                dx = at.x - path.fromX;
                dy = at.y - path.fromY;
                var far = length(dx, dy), spread = Math.abs(apart() - path.apart);
                if (far < STILL && spread < STILL) return;
                tap = null;
                if (fingers.length > 2) { end(); return; }
                if (spread > far) { zoom(); return; }
                does = fingers.length === 1 ? MOVE : SCROLL;
                dragged = held !== null;
                // A scroll that is mostly along one side keeps to it.
                path.across = Math.abs(dy) < 2 * Math.abs(dx) ? 1 : 0;
                path.down = Math.abs(dx) < 2 * Math.abs(dy) ? 1 : 0;
                if (does === SCROLL) go(0, 0);
                // What it took to tell is left out, so nothing jumps.
                dx *= 1 - STILL / far;
                dy *= 1 - STILL / far;
            }
            if (does === SCROLL) scroll(dx, dy);
            else {
                var fast = gain(path.speed);
                go(dx * fast, dy * fast);
            }
        },
        /// canceled: the browser took the finger away, and it was no tap.
        up: function (finger, canceled) {
            if (fingers.indexOf(finger) < 0) return;
            var did = does;
            end();
            if (canceled) release();
            else if (tap !== null) click(tap);
            else if (did === MOVE && held !== null && atEdge(finger)) later(release, EDGE_MS);
            else release();
            if (did === SCROLL && !canceled) glide();
            if (did === MOVE && !place) ask();
        },
        /// The PC says where its pointer is, or that it shows none.
        pointer: function (news) {
            asked = null;
            if (!news.shown) place = null;
            else if (fresh) place = { x: news.x, y: news.y };
            else if (!place && !fingers.length) ask();       // the finger was up before the answer was here
        },
        /// Buttons go up, and every gesture ends.
        letGo: function () {
            end();
            next = glides = null;
            release();
        }
    };
};
