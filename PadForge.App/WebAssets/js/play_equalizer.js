// The page behind Sound in Remote Play's menu: an equalizer with its curve, crossfeed for a headphone and the limiter, for
// this device alone. What it offers and the words for it are PadForge's own, as a controller's Audio tab has them.
// js/play_sound.js keeps what is picked and brings it into the sound, and every change is heard at once.
//
//   var equalizer = PlayEqualizer(sound);
//   equalizer.close();      // the menu is closed
var PlayEqualizer = function (sound) {
    "use strict";
    var $ = function (id) { return document.getElementById(id); };
    var SVG = "http://www.w3.org/2000/svg";
    // The curve's ends, as EqCurveControl.cs has them. Around it there is room for a finger on a band at the edge.
    var LOW = 20, HIGH = 20000, MOST = 24, SIDE = 22, TOP = 16, BOTTOM = 24;
    var TYPES = [["PK", "Peak"], ["LSC", "Low Shelf"], ["HSC", "High Shelf"], ["HP", "High Pass"], ["LP", "Low Pass"], ["NO", "Notch"]];
    var CROSS = ["Off", "Low", "Medium", "High", "Low (Easy)", "Medium (Easy)", "High (Easy)", "Jan Meier", "bs2b Default", "Custom"];
    var FRESH = { eq: false, bands: "", preamp: 0, crossfeed: 0, cut: 700, feed: 4.5, limiter: true, ceiling: 98 };
    var bands = [], dots = [], cards = [], before = null, held = null, line = null, from = 0, left = 0;

    function clamp(value, ends) { return Math.min(Math.max(value, ends[0]), ends[1]); }
    function round(value, places) { var by = Math.pow(10, places); return Math.round(value * by) / by; }
    function signed(value) { return (value < 0 ? "−" : "") + Math.abs(value).toFixed(1); }

    // ── What is picked ───────────────────────────────────

    // undo: this change can be taken back in one step, since it may replace what took minutes to make.
    function change(what, undo) {
        before = undo ? Object.assign({}, sound.shape) : null;
        sound.set(what);
        show();
    }

    function keepBands() { change({ bands: SoundShape.encode(bands) }); }

    // What a filter takes.
    function within(band) {
        band.hz = clamp(band.hz, SoundShape.HZ);
        band.gain = clamp(band.gain, SoundShape.GAIN);
        band.q = clamp(band.q, SoundShape.Q);
        return band;
    }

    // A band is as its fields and its point on the curve say.
    function setBand(band, what) {
        Object.assign(band, what);
        band.hz = round(band.hz, band.hz < 100 ? 1 : 0);
        band.gain = round(band.gain, 1);
        band.q = round(band.q, band.q < 1 ? 3 : 2);
        within(band);
        keepBands();
    }

    function removeBand(at) {
        bands.splice(at, 1);
        make();
        keepBands();
        var next = cards[Math.min(at, cards.length - 1)];
        (next ? next.drop : $("bandAdd")).focus();
    }

    // Reads a profile of AutoEq's. Without one line of a filter in it, everything stays as it is.
    function take(text, name) {
        var got = SoundShape.read(text), preamp = round(clamp(got.preamp, SoundShape.PREAMP), 1);
        if (got.bands.length) {
            change({ eq: true, bands: SoundShape.encode(got.bands.map(within)), preamp: preamp }, true);
            $("importText").value = "";
        }
        $("importNote").textContent = got.bands.length ? "Imported " + got.bands.length + (got.bands.length === 1 ? " band" : " bands") + " with a " + signed(preamp) + " dB preamp" + (name ? " from " + name : "") + "."
            : /\S/.test(text) ? "No filter lines in that profile. The current EQ is unchanged."
            : "Nothing to import. The current EQ is unchanged.";
    }

    // ── The curve ────────────────────────────────────────

    function area() { return { w: Math.max($("curve").clientWidth - 2 * SIDE, 1), h: Math.max($("curve").clientHeight - TOP - BOTTOM, 1) }; }
    function xOf(hz, a) { return SIDE + a.w * Math.log(clamp(hz, [LOW, HIGH]) / LOW) / Math.log(HIGH / LOW); }
    function yOf(db, a) { return TOP + a.h * (0.5 - clamp(db, [-MOST, MOST]) / (2 * MOST)); }

    function svg(kind, into, attributes) {
        var made = document.createElementNS(SVG, kind);
        for (var name in attributes) made.setAttribute(name, attributes[name]);
        return into.appendChild(made);
    }

    function drawGrid() {
        var a = area(), into = $("grid");
        into.textContent = "";
        [20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000].forEach(function (hz) {
            var x = Math.round(xOf(hz, a)) + 0.5;
            svg("path", into, { d: "M" + x + " " + TOP + "v" + a.h });
            svg("text", into, { x: x, y: TOP + a.h + 14, "text-anchor": "middle" }).textContent = hz < 1000 ? hz : hz / 1000 + "k";
        });
        [-24, -12, 0, 12, 24].forEach(function (db) {
            var y = Math.round(yOf(db, a)) + 0.5;
            svg("path", into, { d: "M" + SIDE + " " + y + "h" + a.w, "class": db ? "" : "zero" });
            if (db) svg("text", into, { x: SIDE - 4, y: y + 3, "text-anchor": "end" }).textContent = Math.abs(db) === 24 ? "" : (db > 0 ? "+" : "−") + Math.abs(db);
        });
    }

    function drawCurve() {
        var a = area(), at = [], i;
        for (i = 0; i <= a.w; i += 2) at.push(LOW * Math.pow(HIGH / LOW, i / a.w));
        var all = SoundShape.curve(bands, at.concat(bands.map(function (b) { return b.hz; })));
        line.setAttribute("d", at.map(function (hz, i) { return (i ? "L" : "M") + (SIDE + 2 * i) + " " + yOf(all[i], a).toFixed(1); }).join(""));
        dots.forEach(function (dot, i) {
            var b = bands[i], own = SoundShape.gains(b.type);
            dot.style.left = xOf(b.hz, a) + "px";
            dot.style.top = yOf(own ? b.gain : all[at.length + i], a) + "px";
            dot.classList.toggle("unused", !b.on);
            dot.setAttribute("aria-valuenow", String(Math.round(b.hz)));
            dot.setAttribute("aria-valuetext", b.hz + " Hz, " + (own ? signed(b.gain) + " dB, " : "") + "Q " + b.q + (b.on ? "" : ", off"));
            dot.setAttribute("aria-label", "Band " + (i + 1) + ", " + nameOf(b.type));
        });
    }

    function nameOf(type) { return TYPES.filter(function (t) { return t[0] === type; })[0][1]; }

    function makeDot(at) {
        var dot = document.createElement("div"), face = dot.appendChild(document.createElement("span"));
        dot.className = "dot";
        dot.tabIndex = 0;
        face.textContent = String(at + 1);
        dot.setAttribute("role", "slider");
        dot.setAttribute("aria-valuemin", String(LOW));
        dot.setAttribute("aria-valuemax", String(HIGH));
        dot.addEventListener("pointerdown", grab);
        // Left and right go by a twelfth of an octave, up and down by half a dB, and with Shift by a fifth of that.
        dot.addEventListener("keydown", function (e) {
            var b = bands[at], fine = e.shiftKey ? 0.2 : 1;
            var x = { ArrowRight: 1, ArrowLeft: -1 }[e.key], y = { ArrowUp: 1, ArrowDown: -1 }[e.key], q = { PageUp: 1, PageDown: -1 }[e.key];
            if (e.altKey || e.ctrlKey || e.metaKey) return;
            if (x) setBand(b, { hz: stepped(b.hz, Math.pow(2, x * fine / 12)) });
            else if (y && SoundShape.gains(b.type)) setBand(b, { gain: b.gain + y * fine / 2 });
            else if (q) setBand(b, { q: b.q * Math.pow(1.15, q) });
            else if (e.key === "Delete") removeBand(at);
            else if (!y) return;
            e.preventDefault();
        });
        dot.addEventListener("wheel", function (e) {
            e.preventDefault();
            setBand(bands[at], { q: bands[at].q * (e.deltaY < 0 ? 1.15 : 1 / 1.15) });
        }, { passive: false });
        return $("curve").appendChild(dot);
    }

    // A step that is smaller than the frequency's last digit still moves it.
    function stepped(hz, by) {
        var least = hz < 100 ? 0.1 : 1, to = hz * by;
        return Math.abs(to - hz) < least ? hz + (by > 1 ? least : -least) : to;
    }

    // Points may lie on each other, so the nearest one goes with the finger.
    function grab(e) {
        if (held || e.button) return;
        var box = $("curve").getBoundingClientRect(), x = e.clientX - box.left, y = e.clientY - box.top, near = Infinity;
        dots.forEach(function (dot, i) {
            var dx = parseFloat(dot.style.left) - x, dy = parseFloat(dot.style.top) - y, far = dx * dx + dy * dy;
            if (far < near) { near = far; held = { band: bands[i], dot: dot, dx: dx, dy: dy, pointer: e.pointerId }; }
        });
        held.dot.setPointerCapture(e.pointerId);
        held.dot.focus({ preventScroll: true });
        e.preventDefault();
    }

    function drag(e) {
        if (!held || e.pointerId !== held.pointer) return;
        var a = area(), box = $("curve").getBoundingClientRect(), b = held.band;
        var x = clamp((e.clientX - box.left + held.dx - SIDE) / a.w, [0, 1]), y = clamp((e.clientY - box.top + held.dy - TOP) / a.h, [0, 1]);
        var what = { hz: LOW * Math.pow(HIGH / LOW, x) };
        if (SoundShape.gains(b.type)) what.gain = (0.5 - y) * 2 * MOST;
        setBand(b, what);
    }

    // ── The bands as a list ──────────────────────────────

    function node(kind, into, className, text) {
        var made = document.createElement(kind);
        if (className) made.className = className;
        if (text) made.textContent = text;
        return into ? into.appendChild(made) : made;
    }

    function fill(list, pairs) {
        pairs.forEach(function (p) { node("option", list, "", p[1]).value = String(p[0]); });
    }

    function makeCard(at) {
        var card = node("div", $("bands"), "band"), top = node("div", card, "bandTop"), low = node("div", card, "bandLow");
        card.setAttribute("role", "group");
        card.setAttribute("aria-label", "Band " + (at + 1));
        node("span", top, "num", String(at + 1));
        var type = node("select", top), toggle = node("button", top, "switch"), drop = node("button", top, "drop");
        type.setAttribute("aria-label", "Type");
        fill(type, TYPES);
        type.addEventListener("change", function () { setBand(bands[at], { type: type.value }); });
        toggle.type = drop.type = "button";
        toggle.setAttribute("role", "switch");
        toggle.setAttribute("aria-label", "On");
        toggle.addEventListener("click", function () { setBand(bands[at], { on: !bands[at].on }); });
        drop.setAttribute("aria-label", "Remove Band " + (at + 1));
        drop.textContent = "✕";
        drop.addEventListener("click", function () { removeBand(at); });
        function field(name, word, ends) {
            var label = node("label", low, "", word), input = node("input", label);
            input.type = "number";
            input.step = "any";
            input.min = ends[0];
            input.max = ends[1];
            input.addEventListener("change", function () {
                var value = parseFloat(input.value), what = {};
                what[name] = isFinite(value) ? value : bands[at][name];
                setBand(bands[at], what);
            });
            return input;
        }
        return { type: type, toggle: toggle, drop: drop, hz: field("hz", "Frequency (Hz)", SoundShape.HZ), gain: field("gain", "Gain (dB)", SoundShape.GAIN), q: field("q", "Q", SoundShape.Q) };
    }

    // The points and the cards anew, for other bands than before. A finger that held one of them holds nothing now.
    function make() {
        held = null;
        dots.forEach(function (dot) { dot.remove(); });
        $("bands").textContent = "";
        dots = bands.map(function (b, i) { return makeDot(i); });
        cards = bands.map(function (b, i) { return makeCard(i); });
    }

    // ── All of it ────────────────────────────────────────

    function toggled(id, on) { $(id).setAttribute("aria-checked", String(on)); }

    // In the menu's row: what is on. With nothing on, the name of an effect would read as the one that is.
    function showRow() {
        var s = sound.shape, on = [s.eq && "EQ", s.crossfeed && "Crossfeed", s.limiter && s.ceiling < 98 && "Limiter"].filter(Boolean).join(" + ");
        $("shapeOpen").textContent = on || "Settings";
        $("shapeOpen").setAttribute("aria-label", "Sound settings" + (on && ", on: " + on));
    }

    function show() {
        var s = sound.shape, n = function (id, value, text) {
            $(id).value = value;
            $(id).setAttribute("aria-valuetext", text);
            $(id + "Value").textContent = text;
        };
        showRow();
        if ($("shape").hidden) return;
        if (SoundShape.encode(bands) !== s.bands) { bands = SoundShape.decode(s.bands); make(); }
        $("shapeUndo").hidden = !before;
        toggled("eq", s.eq);
        $("eqParts").classList.toggle("idle", !s.eq);
        drawCurve();
        cards.forEach(function (card, i) {
            var b = bands[i], own = SoundShape.gains(b.type);
            card.type.value = b.type;
            card.toggle.setAttribute("aria-checked", String(b.on));
            card.hz.value = b.hz;
            card.gain.value = own ? b.gain : "";
            card.gain.disabled = !own;
            card.q.value = b.q;
        });
        $("bandClear").disabled = !bands.length;
        n("preamp", s.preamp, signed(s.preamp) + " dB");
        $("cross").value = String(s.crossfeed);
        $("crossOwn").hidden = s.crossfeed !== SoundShape.OWN;
        n("cut", s.cut, s.cut + " Hz");
        n("feed", s.feed, s.feed.toFixed(1) + " dB");
        toggled("limiter", s.limiter);
        $("ceilingPart").hidden = !s.limiter;
        n("ceiling", s.ceiling, s.ceiling + "%");
    }

    function open() {
        left = $("menu").scrollTop;
        $("shape").hidden = false;
        $("menu").classList.add("deep");
        $("menu").scrollTop = 0;
        if (!line) line = svg("path", $("curveLine"), { "class": "line" });
        bands = SoundShape.decode(sound.shape.bands);
        make();
        drawGrid();
        show();
        $("shapeBack").focus();
    }

    // stay: the menu stays open and is back where it was.
    function close(stay) {
        if ($("shape").hidden) return;
        $("shape").hidden = true;
        $("menu").classList.remove("deep");
        before = held = null;
        $("importNote").textContent = "";
        if (!stay) return;
        $("menu").scrollTop = left;
        $("shapeOpen").focus();
    }

    function slider(id, name) { $(id).addEventListener("input", function () { var what = {}; what[name] = Number(this.value); change(what); }); }

    fill($("cross"), CROSS.map(function (name, i) {
        var level = SoundShape.LEVELS[i];
        return [i, name + (level ? ", " + level[0] + " Hz · " + level[1].toFixed(1) + " dB" : "")];
    }));
    $("shapeOpen").addEventListener("click", open);
    $("shapeBack").addEventListener("click", function () { close(true); });
    $("shapeUndo").addEventListener("click", function () { change(before); $("shapeReset").focus(); });
    $("shapeReset").addEventListener("click", function () { change(FRESH, true); });
    $("eq").addEventListener("click", function () { change({ eq: !sound.shape.eq }); });
    $("limiter").addEventListener("click", function () { change({ limiter: !sound.shape.limiter }); });
    $("bandAdd").addEventListener("click", function () {
        bands.push({ type: "PK", hz: 1000, gain: 0, q: 0.707, on: true });
        make();
        keepBands();
        cards[cards.length - 1].type.focus();
    });
    $("bandClear").addEventListener("click", function () { change({ bands: "" }, true); $("bandAdd").focus(); });
    slider("preamp", "preamp");
    slider("cut", "cut");
    slider("feed", "feed");
    slider("ceiling", "ceiling");
    $("cross").addEventListener("change", function () { change({ crossfeed: Number(this.value) }); });
    $("importGo").addEventListener("click", function () { take($("importText").value); });
    $("importFile").addEventListener("change", function () {
        var file = this.files[0], list = this;
        if (!file) return;
        // A profile has a few thousand letters, and anything may be picked by mistake.
        file.slice(0, 1e6).text().then(function (text) { take(text, file.name); }, function (e) { $("importNote").textContent = "Could not read that file: " + e.message; })
            .then(function () { list.value = ""; });      // the same file again is a change then
    });
    ["pointermove", "pointerup", "pointercancel"].forEach(function (kind) {
        $("curve").addEventListener(kind, function (e) { if (kind === "pointermove") drag(e); else if (held && e.pointerId === held.pointer) held = null; });
    });
    // Escape goes back one step, and the menu hears nothing of it. The page has no menu of the browser's elsewhere, and a text is pasted from it.
    $("shape").addEventListener("keydown", function (e) { if (e.key === "Escape") { e.stopPropagation(); close(true); } });
    $("shape").addEventListener("contextmenu", function (e) { e.stopPropagation(); });
    // The curve is as wide as the menu leaves it: less with the menu's scroll bar, which comes and goes with what stands under the curve.
    if (window.ResizeObserver) new ResizeObserver(function () { if (!$("shape").hidden) { drawGrid(); drawCurve(); } }).observe($("curve"));
    showRow();

    return { close: close };
};
