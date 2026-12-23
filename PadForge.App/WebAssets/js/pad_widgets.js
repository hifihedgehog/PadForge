// PadForge custom pad: the controls of a build-your-own pad, each as it is
// drawn and as an input. js/pad_fit.js says where a control goes on a screen.
// The pad's own page draws them here and Remote Play's page draws them over
// its picture, with css/pad_widgets.css.
var PadWidgets = (function () {
    "use strict";

    var BTN_LABELS = { 0:"A",1:"B",2:"X",3:"Y",4:"LB",5:"RB",6:"Back",7:"Start",8:"LS",9:"RS",10:"Guide",
                       11:"M1",12:"RP1",13:"LP1",14:"RP2",15:"LP2",17:"M2",18:"M3" };

    // A D-pad's face: a cross, an arm that lights for each way it is pushed,
    // and a tip on each arm. It is drawn in a box of 100 so it is the same
    // cross at any size.
    var DPAD_ART =
        '<svg viewBox="0 0 100 100" aria-hidden="true">' +
        '<path class="face" d="M36 4H64a4 4 0 0 1 4 4V32H92a4 4 0 0 1 4 4V64a4 4 0 0 1-4 4H68V92a4 4 0 0 1-4 4H36a4 4 0 0 1-4-4V68H8a4 4 0 0 1-4-4V36a4 4 0 0 1 4-4H32V8a4 4 0 0 1 4-4Z"/>' +
        '<rect class="arm n" x="34" y="6" width="32" height="28" rx="3"/>' +
        '<rect class="arm e" x="66" y="34" width="28" height="32" rx="3"/>' +
        '<rect class="arm s" x="34" y="66" width="32" height="28" rx="3"/>' +
        '<rect class="arm w" x="6" y="34" width="28" height="32" rx="3"/>' +
        '<path class="tip n" d="M50 12L58 24H42Z"/>' +
        '<path class="tip e" d="M88 50L76 58V42Z"/>' +
        '<path class="tip s" d="M50 88L42 76H58Z"/>' +
        '<path class="tip w" d="M12 50L24 42V58Z"/>' +
        '</svg>';
    // Signs for the buttons whose names are too long for a small one. A
    // control asks for its by icon.
    var ICONS = {
        back: '<rect x="4" y="4" width="11" height="11" rx="2.5"/><path d="M19 9v7.5a2.5 2.5 0 0 1-2.5 2.5H9"/>',
        start: '<path d="M5 7h14M5 12h14M5 17h14"/>',
        guide: '<path d="M4 11.5 12 5l8 6.5M6.5 10v9h11v-9"/>'
    };
    // The arms lit for each of the eight ways, clockwise from up.
    var DPAD_ARMS = ["n", "ne", "e", "se", "s", "sw", "w", "nw"];

    function lightDpad(el, way) {
        var lit = way < 0 ? "" : DPAD_ARMS[way];
        ["n", "e", "s", "w"].forEach(function (arm) {
            el.classList.toggle("lit-" + arm, lit.indexOf(arm) >= 0);
        });
    }

    // A control's element, with nothing bound to it.
    function draw(wd) {
        var el = document.createElement("div");
        el.className = "widget";
        if (wd.kind === "button") {
            el.className += " w-button";
            if (ICONS[wd.icon])
                el.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" ' +
                    'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + ICONS[wd.icon] + '</svg>';
            else el.textContent = wd.label || BTN_LABELS[wd.code] || ("B" + wd.code);
        } else if (wd.kind === "stick") {
            el.className += " w-stick";
            var knob = document.createElement("div");
            knob.className = "knob";
            el.appendChild(knob);
        } else if (wd.kind === "slider") {
            el.className += " w-slider";
            var fill = document.createElement("div"); fill.className = "fill"; el.appendChild(fill);
            var tag = document.createElement("div"); tag.className = "tag";
            tag.textContent = wd.code === 2 ? "LT" : wd.code === 5 ? "RT" : "AX" + wd.code;
            el.appendChild(tag);
        } else if (wd.kind === "dpad") {
            el.className += " w-dpad";
            el.innerHTML = DPAD_ART;
        } else if (wd.kind === "touch") {
            el.className += " w-touch";
            var ttag = document.createElement("div"); ttag.className = "tag";
            ttag.textContent = "Touch"; el.appendChild(ttag);
        }
        return el;
    }

    // A control's box, in the screen's pixels. Its words are sized with it,
    // and a trigger drawn as a button has a button's.
    function setBox(el, wd, r) {
        el.style.left = r.x + "px";
        el.style.top = r.y + "px";
        el.style.width = r.w + "px";
        el.style.height = r.h + "px";
        var small = Math.min(r.w, r.h);
        var words = wd.kind === "button" || wd.full ? Math.max(10, Math.min(44, small * 0.34))
                                         : Math.max(9, Math.min(15, small * 0.2));
        el.style.fontSize = words + "px";
    }

    // The hands on a pad: what makes its elements inputs, each message given
    // to send. letGo lets go of all that is held, for a page that is hidden.
    // reset does that and forgets the elements, before they are removed: a
    // finger down on a button that goes would leave it pressed on the PC.
    function hands(send) {
        var releaseFns = [];       // force-neutral everything currently held

        function letGo() {
            for (var i = 0; i < releaseFns.length; i++) {
                try { releaseFns[i](); } catch (e) { }
            }
        }

        function reset() {
            letGo();
            releaseFns = [];
        }

        function bind(el, wd) {
            if (wd.kind === "button") bindButton(el, wd);
            else if (wd.kind === "stick") bindStick(el, wd);
            else if (wd.kind === "slider") bindSlider(el, wd);
            else if (wd.kind === "dpad") bindDpad(el, wd);
            else if (wd.kind === "touch") bindTouch(el);
        }

        function haptic() { if (navigator.vibrate) navigator.vibrate(20); }

        // One finger, the RIGHT finger: e.touches lists every contact on the
        // screen, so with a face button already held that other finger became
        // touches[0] and the widget read its position. Touch events dispatch to
        // the element the touch STARTED on, so changedTouches only ever holds
        // this widget's own touches. Mouse events carry neither list.
        function widgetTouch(e) {
            return (e.changedTouches && e.changedTouches.length) ? e.changedTouches[0]
                 : (e.touches && e.touches.length) ? e.touches[0]
                 : e;
        }

        function bindButton(el, wd) {
            var engaged = false;
            function down(e) {
                e.preventDefault();
                engaged = true;
                el.classList.add("pressed");
                send({ type: "input", kind: "button", code: wd.code, value: 1 });
                haptic();
            }
            function up(e) {
                if (e && e.preventDefault) e.preventDefault();
                // mouseleave fires on every pass-over: only a held button releases.
                if (!engaged) return;
                engaged = false;
                el.classList.remove("pressed");
                send({ type: "input", kind: "button", code: wd.code, value: 0 });
            }
            releaseFns.push(function () { up(null); });
            el.addEventListener("touchstart", down, { passive: false });
            el.addEventListener("touchend", up, { passive: false });
            el.addEventListener("touchcancel", up, { passive: false });
            el.addEventListener("mousedown", down);
            el.addEventListener("mouseup", up);
            el.addEventListener("mouseleave", up);
        }

        function bindStick(el, wd) {
            // wd.code = base axis (0 = LX/LY, 3 = RX/RY).
            var knob = el.querySelector(".knob");
            var active = false;
            function update(e) {
                var r = el.getBoundingClientRect();
                var t = widgetTouch(e);
                var nx = ((t.clientX - r.left) / r.width - 0.5) * 2;
                var ny = ((t.clientY - r.top) / r.height - 0.5) * 2;
                var mag = Math.sqrt(nx * nx + ny * ny);
                if (mag > 1) { nx /= mag; ny /= mag; }
                knob.style.left = (28 + nx * 26) + "%";
                knob.style.top = (28 + ny * 26) + "%";
                send({ type: "input", kind: "axis", code: wd.code, value: Math.round((nx * 0.5 + 0.5) * 65535) });
                send({ type: "input", kind: "axis", code: wd.code + 1, value: Math.round((ny * 0.5 + 0.5) * 65535) });
            }
            function down(e) { e.preventDefault(); active = true; update(e); }
            function move(e) { if (active) { e.preventDefault(); update(e); } }
            function up(e) {
                if (!active) return;
                if (e && e.preventDefault) e.preventDefault();
                active = false;
                knob.style.left = "28%"; knob.style.top = "28%";
                send({ type: "input", kind: "axis", code: wd.code, value: 32767 });
                send({ type: "input", kind: "axis", code: wd.code + 1, value: 32767 });
            }
            releaseFns.push(function () { up(null); });
            el.addEventListener("touchstart", down, { passive: false });
            el.addEventListener("touchmove", move, { passive: false });
            el.addEventListener("touchend", up, { passive: false });
            el.addEventListener("touchcancel", up, { passive: false });
            el.addEventListener("mousedown", down);
            el.addEventListener("mousemove", move);
            el.addEventListener("mouseup", up);
            el.addEventListener("mouseleave", up);
        }

        function bindSlider(el, wd) {
            // The reWASD-style trigger slider: absolute vertical position IS the
            // value. Top = full pull. Release resets. With full, that much of
            // its height from the top is a full pull, so a tap pulls it all
            // the way and its lower edge still pulls it partway.
            var fill = el.querySelector(".fill");
            var active = false, lastTs = 0;
            function update(e) {
                var now = (window.performance && performance.now) ? performance.now() : Date.now();
                if (now - lastTs < 16) return;
                lastTs = now;
                var r = el.getBoundingClientRect();
                var v = 1 - Math.max(0, Math.min(1, (widgetTouch(e).clientY - r.top) / r.height));
                if (wd.full) v = Math.min(1, v / (1 - wd.full));
                fill.style.height = (v * 100) + "%";
                send({ type: "input", kind: "axis", code: wd.code, value: Math.round(v * 65535) });
            }
            function down(e) { e.preventDefault(); active = true; lastTs = 0; update(e); haptic(); }
            function move(e) { if (active) { e.preventDefault(); update(e); } }
            function up(e) {
                if (!active) return;
                if (e && e.preventDefault) e.preventDefault();
                active = false;
                fill.style.height = "0%";
                send({ type: "input", kind: "axis", code: wd.code, value: 0 });
            }
            releaseFns.push(function () { up(null); });
            el.addEventListener("touchstart", down, { passive: false });
            el.addEventListener("touchmove", move, { passive: false });
            el.addEventListener("touchend", up, { passive: false });
            el.addEventListener("touchcancel", up, { passive: false });
            el.addEventListener("mousedown", down);
            el.addEventListener("mousemove", move);
            el.addEventListener("mouseup", up);
            el.addEventListener("mouseleave", up);
        }

        function bindDpad(el, wd) {
            var active = false;
            function update(e) {
                var r = el.getBoundingClientRect();
                var t = widgetTouch(e);
                var nx = ((t.clientX - r.left) / r.width - 0.5) * 2;
                var ny = ((t.clientY - r.top) / r.height - 0.5) * 2;
                if (Math.sqrt(nx * nx + ny * ny) < 0.25) {
                    lightDpad(el, -1);
                    send({ type: "input", kind: "pov", code: 0, value: -1 });
                    return;
                }
                // 8-way: angle from up, clockwise, snapped to 45°.
                var deg = Math.atan2(nx, -ny) * 180 / Math.PI;
                if (deg < 0) deg += 360;
                var oct = Math.round(deg / 45) % 8;
                lightDpad(el, oct);
                send({ type: "input", kind: "pov", code: 0, value: oct * 4500 });
            }
            function down(e) { e.preventDefault(); active = true; update(e); haptic(); }
            function move(e) { if (active) { e.preventDefault(); update(e); } }
            function up(e) {
                if (!active) return;
                if (e && e.preventDefault) e.preventDefault();
                active = false;
                lightDpad(el, -1);
                send({ type: "input", kind: "pov", code: 0, value: -1 });
            }
            releaseFns.push(function () { up(null); });
            el.addEventListener("touchstart", down, { passive: false });
            el.addEventListener("touchmove", move, { passive: false });
            el.addEventListener("touchend", up, { passive: false });
            el.addEventListener("touchcancel", up, { passive: false });
            el.addEventListener("mousedown", down);
            el.addEventListener("mousemove", move);
            el.addEventListener("mouseup", up);
            el.addEventListener("mouseleave", up);
        }

        // The touch surface takes no widget code: a custom pad has exactly one
        // touchpad surface and it drives finger 0/1 of the device's only pad.
        function bindTouch(el) {
            // Fingers are tracked by IDENTIFIER, exactly as the stock client's
            // touchpad zone does. The old positional read walked e.touches, the
            // screen-global list: a finger held anywhere else took slot 0, so the
            // pad reported that finger's position, and lifting either finger
            // renumbered the rest and made the surviving contact jump.
            var finger0Id = null, finger1Id = null;

            function norm(t) {
                var r = el.getBoundingClientRect();
                return {
                    x: Math.max(0, Math.min(1, (t.clientX - r.left) / r.width)),
                    y: Math.max(0, Math.min(1, (t.clientY - r.top) / r.height))
                };
            }

            function onStart(e) {
                e.preventDefault();
                for (var i = 0; i < e.changedTouches.length; i++) {
                    var t = e.changedTouches[i], p = norm(t);
                    if (finger0Id === null) {
                        finger0Id = t.identifier;
                        send({ type: "touchpad", finger: 0, x: p.x, y: p.y, down: true });
                    } else if (finger1Id === null) {
                        finger1Id = t.identifier;
                        send({ type: "touchpad", finger: 1, x: p.x, y: p.y, down: true });
                    }
                }
            }

            function onMove(e) {
                e.preventDefault();
                for (var i = 0; i < e.changedTouches.length; i++) {
                    var t = e.changedTouches[i], p = norm(t);
                    if (t.identifier === finger0Id)
                        send({ type: "touchpad", finger: 0, x: p.x, y: p.y, down: true });
                    else if (t.identifier === finger1Id)
                        send({ type: "touchpad", finger: 1, x: p.x, y: p.y, down: true });
                }
            }

            function onEnd(e) {
                e.preventDefault();
                for (var i = 0; i < e.changedTouches.length; i++) {
                    var t = e.changedTouches[i];
                    if (t.identifier === finger0Id) {
                        send({ type: "touchpad", finger: 0, x: 0, y: 0, down: false });
                        finger0Id = null;
                    } else if (t.identifier === finger1Id) {
                        send({ type: "touchpad", finger: 1, x: 0, y: 0, down: false });
                        finger1Id = null;
                    }
                }
            }

            releaseFns.push(function () {
                if (finger0Id !== null) { send({ type: "touchpad", finger: 0, x: 0, y: 0, down: false }); finger0Id = null; }
                if (finger1Id !== null) { send({ type: "touchpad", finger: 1, x: 0, y: 0, down: false }); finger1Id = null; }
            });

            el.addEventListener("touchstart", onStart, { passive: false });
            el.addEventListener("touchmove", onMove, { passive: false });
            el.addEventListener("touchend", onEnd, { passive: false });
            // touchcancel: a system gesture or an incoming call ends the touch
            // without a touchend, and the finger stayed down forever.
            el.addEventListener("touchcancel", onEnd, { passive: false });
        }

        return { bind: bind, letGo: letGo, reset: reset };
    }

    return { draw: draw, setBox: setBox, hands: hands };
})();
