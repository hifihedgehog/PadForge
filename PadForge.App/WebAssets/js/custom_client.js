// PadForge Custom Controller (#296 phase 4): build-your-own pad, reWASD style.
// Play mode drives the widgets as inputs over the same WS protocol as the
// stock layouts. Edit mode (pencil) adds drag / resize / palette / grid snap,
// and Save persists the layout server-side (PadForge.xml) via
// POST /api/custom-layouts. A saved pad connects under typeKey custom:<id>,
// so it appears in Devices as its own controller.
//
// Where each control goes on this screen is js/pad_fit.js's: a control keeps
// its shape and its size on a screen of any shape, and a pad may have an
// arrangement of its own for a screen held sideways and for one held upright.
// What each control is, its look and its input, is js/pad_widgets.js's.

(function () {
    "use strict";

    var params = new URLSearchParams(location.search);
    var layoutId = params.get("id") || "new";
    var isNew = layoutId === "new";

    var layout = PadFit.read({ name: "Custom Pad", widgets: [] });
    var editMode = isNew;
    var selected = null;   // widget model currently selected in edit mode
    var ws = null;

    var canvas, toolbar, editBtn, statusEl;

    // The screen, and the pad as it is drawn on it (PadFit.place).
    var screenW = 0, screenH = 0;
    var shown = { face: 0, own: true, scale: 0, natural: 0, rects: [] };

    // ── WebSocket (same protocol as controller_client) ──
    function send(obj) {
        if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(obj));
    }

    function newClientId() {
        return crypto.randomUUID ? crypto.randomUUID() : Math.random().toString(36).slice(2);
    }

    // A browser that keeps nothing for the page throws, and the id is a new
    // one on each visit then.
    function loadClientId(key) {
        var v = null;
        try { v = sessionStorage.getItem(key); } catch (e) { }
        if (!v) {
            v = newClientId();
            try { sessionStorage.setItem(key, v); } catch (e) { }
        }
        return v;
    }

    // Identity is per (tab, pad). An unsaved pad borrows the "new" key, and
    // once it gets a real id it takes an id-keyed identity: without the
    // re-key, building a SECOND pad in the same tab reused the first pad's
    // client id and the two sessions collided on the server.
    var clientId = loadClientId("padforge_custom_" + layoutId);

    function rekeyClientIdFor(realId) {
        clientId = loadClientId("padforge_custom_" + realId);
        try { sessionStorage.removeItem("padforge_custom_new"); } catch (e) { }
    }

    var hands = PadWidgets.hands(send);
    var reconnectPending = false;

    function connect() {
        if (!layout.id) return; // an unsaved pad has no device yet
        // One socket, one reconnect loop: a Save-triggered connect racing the
        // old socket's 3 s retry timer must not stack a second loop.
        if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) return;
        if (ws) { ws.onclose = null; ws.onerror = null; try { ws.close(); } catch (e) { } }
        var proto = location.protocol === "https:" ? "wss:" : "ws:";
        var url = proto + "//" + location.host + "/ws?id=" + encodeURIComponent(clientId)
            + "&layout=" + encodeURIComponent("custom:" + layout.id);
        // The viewer's name from the home page (#555), so the streamer can
        // tell phones apart.
        var viewerName = "";
        try { viewerName = localStorage.getItem("padforge_viewer_name") || ""; } catch (e) { }
        if (viewerName) url += "&name=" + encodeURIComponent(viewerName);
        ws = new WebSocket(url);
        ws.onopen = function () {
            document.getElementById("disconnect-message").style.display = "none";
            // Same capability report the stock client sends: no Vibration API
            // means this pad must not advertise rumble.
            send({ type: "caps", vibrate: !!navigator.vibrate });
            setStatus(layout.name + " connected");
        };
        ws.onmessage = function (ev) {
            var msg; try { msg = JSON.parse(ev.data); } catch (e) { return; }
            if (msg.type === "connected") setStatus(msg.name);
            else if (msg.type === "rumble" && navigator.vibrate && (msg.left > 0 || msg.right > 0))
                navigator.vibrate(Math.round(Math.max(msg.left, msg.right) / 65535 * 200));
        };
        ws.onclose = function () {
            document.getElementById("disconnect-message").style.display = "block";
            scheduleReconnect();
        };
        ws.onerror = function () { ws.close(); };
    }

    function scheduleReconnect() {
        // A backgrounded tab reconnects when it returns to the foreground
        // instead of burning a socket attempt every 3 s while invisible.
        if (document.hidden) { reconnectPending = true; return; }
        setTimeout(connect, 3000);
    }

    document.addEventListener("visibilitychange", function () {
        if (document.hidden) {
            // The browser stops delivering touches to a hidden page but the
            // server keeps the last state latched: let go of everything.
            hands.letGo();
        } else if (reconnectPending) {
            reconnectPending = false;
            connect();
        }
    });

    // The page's line says its piece and goes, so it stays over no control.
    var statusFade = null;
    function setStatus(t) {
        if (!statusEl) return;
        statusEl.textContent = t;
        statusEl.classList.remove("faded");
        clearTimeout(statusFade);
        statusFade = setTimeout(function () { statusEl.classList.add("faded"); }, 4000);
    }

    // ── Rendering ──
    function render() {
        // Lets go of anything held BEFORE the elements carrying it are
        // removed. Saving or leaving edit mode renders again.
        hands.reset();
        canvas.innerHTML = "";
        layout.widgets.forEach(function (wd) {
            var el = PadWidgets.draw(wd);
            var handle = document.createElement("div");
            handle.className = "handle";
            el.appendChild(handle);

            if (editMode) bindEdit(el, handle, wd);
            else hands.bind(el, wd);

            wd._el = el;
            if (wd === selected && editMode) el.classList.add("selected");
            canvas.appendChild(el);
        });
        fit();
    }

    // Draws the pad for the screen as it is now. Called again when the
    // screen changes: the phone is turned, the browser's bars come or go, a
    // window is resized.
    function fit() {
        screenW = canvas.clientWidth;
        screenH = canvas.clientHeight;
        shown = PadFit.place(layout, screenW, screenH);
        layout.widgets.forEach(function (wd, i) {
            if (wd._el && shown.rects[i]) PadWidgets.setBox(wd._el, wd, shown.rects[i]);
        });
        showEditAids();
    }

    function select(wd) {
        selected = wd;
        layout.widgets.forEach(function (o) {
            if (o._el) o._el.classList.toggle("selected", o === wd);
        });
    }

    // ── Edit interactions ──

    // The grid's step in pixels: the same along and down, so what snaps to
    // it keeps its shape.
    function gridStep() { return PadFit.GRID * Math.min(screenW, screenH) / PadFit.SHORT; }

    function snap(v) {
        if (!document.getElementById("snap").checked) return v;
        var step = gridStep();
        return step > 0 ? Math.round(v / step) * step : v;
    }

    // The first edit on a screen makes the pad as it is drawn here the pad's
    // own arrangement for a screen held this way. Until then a pad built on
    // another screen is only fitted to this one.
    function takeScreen() {
        if (shown.own && Math.abs(layout.faces[shown.face] - screenW / screenH) < 1e-6) return;
        PadFit.adopt(layout, shown.rects, screenW, screenH);
        shown = PadFit.place(layout, screenW, screenH);
    }

    // Keeps a moved or resized control's box as the pad's.
    function keepBox(wd, r) {
        var i = layout.widgets.indexOf(wd);
        shown.rects[i] = r;
        wd.at[shown.face] = { x: r.x / screenW, y: r.y / screenH, w: r.w / screenW, h: r.h / screenH };
        PadWidgets.setBox(wd._el, wd, r);
    }

    // The grid's dots, the way back to a fitted arrangement, and the line
    // that says the pad is only fitted to this screen.
    function showEditAids() {
        var grid = editMode && document.getElementById("snap").checked;
        canvas.classList.toggle("grid", grid);
        if (grid) canvas.style.backgroundSize = gridStep() + "px " + gridStep() + "px";
        var auto = document.getElementById("autoBtn");
        auto.hidden = !(editMode && shown.own && layout.faces[0] && layout.faces[1]);
        if (editMode && layout.widgets.length && !shown.own)
            setStatus("Fitted to this screen. Move a control to arrange it here.");
        keepBarOnScreen();
    }

    // The drag/resize state lives here, ONE set of window listeners serves
    // every widget. The old shape added four window listeners per widget per
    // render(), so a session of edits accumulated hundreds of stale closures
    // over deleted elements, each running on every pointer move.
    var editDrag = null;   // { wd, mode, sx, sy, r, moved }: r is the box the drag began with
    var barDrag = null;    // { sx, sy, x, y }: the tools being moved
    var missedFit = false; // the screen changed during a drag

    function editPt(e) {
        var t = (e.changedTouches && e.changedTouches.length) ? e.changedTouches[0]
              : (e.touches && e.touches.length) ? e.touches[0]
              : e;
        return { x: t.clientX, y: t.clientY };
    }

    function editMove(e) {
        if (barDrag) { e.preventDefault(); moveBar(editPt(e)); return; }
        if (!editDrag) return;
        e.preventDefault();
        var d = editDrag, p = editPt(e);
        var dx = p.x - d.sx, dy = p.y - d.sy;
        if (!d.moved) {
            // A tap picks a control and leaves it, and the pad, as they are.
            if (Math.abs(dx) + Math.abs(dy) < 4) return;
            d.moved = true;
            takeScreen();
            var from = shown.rects[layout.widgets.indexOf(d.wd)];
            d.r = { x: from.x, y: from.y, w: from.w, h: from.h };
            // The tools stand aside while a control is dragged, so one can
            // be put where they are.
            document.body.classList.add("dragging");
        }
        var r = { x: d.r.x, y: d.r.y, w: d.r.w, h: d.r.h };
        if (d.mode === "move") {
            r.x = Math.max(0, Math.min(screenW - r.w, snap(d.r.x + dx)));
            r.y = Math.max(0, Math.min(screenH - r.h, snap(d.r.y + dy)));
        } else {
            var least = PadFit.SMALLEST * Math.min(screenW, screenH) / PadFit.SHORT;
            var mostW = screenW - r.x, mostH = screenH - r.y;
            if (PadFit.isSquare(d.wd.kind)) {
                // A stick and a D-pad stay as wide as they are tall.
                var side = Math.max(least, Math.min(mostW, mostH, snap(Math.max(d.r.w + dx, d.r.h + dy))));
                r.w = r.h = side;
            } else {
                r.w = Math.max(least, Math.min(mostW, snap(d.r.w + dx)));
                r.h = Math.max(least, Math.min(mostH, snap(d.r.h + dy)));
                // A button drawn nearly round is round. Drawn wide or tall it is a pill.
                if (d.wd.kind === "button" && PadFit.nearSquare(r.w, r.h)) r.w = r.h = Math.min(r.w, r.h);
            }
        }
        keepBox(d.wd, r);
    }

    function editUp() {
        if (!editDrag && !barDrag) return;
        editDrag = null;
        barDrag = null;
        document.body.classList.remove("dragging");
        if (missedFit) { missedFit = false; fit(); }
    }

    function wireEditWindowListeners() {
        window.addEventListener("touchmove", editMove, { passive: false });
        window.addEventListener("mousemove", editMove);
        window.addEventListener("touchend", editUp);
        window.addEventListener("touchcancel", editUp);
        window.addEventListener("mouseup", editUp);
    }

    function bindEdit(el, handle, wd) {
        function down(e) {
            e.preventDefault(); e.stopPropagation();
            select(wd);
            var p = editPt(e);
            editDrag = { wd: wd, mode: (e.target === handle) ? "resize" : "move", sx: p.x, sy: p.y, r: null, moved: false };
        }
        el.addEventListener("touchstart", down, { passive: false });
        el.addEventListener("mousedown", down);
    }

    // ── The tools: a small panel that can be moved off a control ──
    function moveBar(p) {
        placeBar(barDrag.x + p.x - barDrag.sx, barDrag.y + p.y - barDrag.sy);
    }

    function placeBar(x, y) {
        var w = toolbar.offsetWidth, h = toolbar.offsetHeight;
        toolbar.classList.add("moved");
        toolbar.style.left = Math.max(0, Math.min(screenW - w, x)) + "px";
        toolbar.style.top = Math.max(0, Math.min(screenH - h, y)) + "px";
    }

    function keepBarOnScreen() {
        // Hidden, it has no box to keep: it is where it was left when it shows again.
        if (!toolbar.classList.contains("moved") || !toolbar.classList.contains("on")) return;
        var box = toolbar.getBoundingClientRect();
        placeBar(box.left, box.top);
    }

    function wireBarGrip() {
        var grip = document.getElementById("barGrip");
        function down(e) {
            e.preventDefault(); e.stopPropagation();
            var p = editPt(e), box = toolbar.getBoundingClientRect();
            barDrag = { sx: p.x, sy: p.y, x: box.left, y: box.top };
        }
        grip.addEventListener("touchstart", down, { passive: false });
        grip.addEventListener("mousedown", down);
    }

    // ── Toolbar ──
    function setEditMode(on) {
        editMode = on;
        toolbar.classList.toggle("on", on);
        editBtn.classList.toggle("on", on);
        selected = null;
        render();
    }

    function addWidget(kind, code) {
        takeScreen();
        var wd = PadFit.add(layout, kind, code || 0, "", screenW, screenH);
        render();
        select(wd);
    }

    function wireToolbar() {
        editBtn.addEventListener("click", function () { setEditMode(!editMode); });

        document.getElementById("palette").addEventListener("change", function () {
            var v = this.value; this.value = "";
            if (!v) return;
            if (v === "dpad") addWidget("dpad", 0);
            else if (v === "touch") addWidget("touch", 0);
            else if (v[0] === "b") addWidget("button", parseInt(v.slice(1), 10));
            else if (v[0] === "s") addWidget("stick", parseInt(v.slice(1), 10));
            else if (v[0] === "t") addWidget("slider", parseInt(v.slice(1), 10));
        });

        document.getElementById("delWidget").addEventListener("click", function () {
            if (!selected) return;
            layout.widgets = layout.widgets.filter(function (w) { return w !== selected; });
            selected = null;
            render();
        });

        document.getElementById("snap").addEventListener("change", showEditAids);

        // Gives up this screen's own arrangement: the pad is fitted here
        // again from the one made for the other way of holding the screen.
        document.getElementById("autoBtn").addEventListener("click", function () {
            if (PadFit.drop(layout, screenW, screenH)) { selected = null; render(); }
        });

        document.getElementById("saveBtn").addEventListener("click", function () {
            // A pad with no widgets connects as a device that can never send
            // anything: catch it here rather than shipping a dead controller.
            if (!layout.widgets.length) { setStatus("Add at least one control first"); return; }
            layout.name = document.getElementById("padName").value.trim() || "Custom Pad";
            var body = PadFit.write(layout);
            var xhr = new XMLHttpRequest();
            xhr.open("POST", "/api/custom-layouts", true);
            xhr.onload = function () {
                if (xhr.status === 409) { setStatus("No room for another pad. Delete one first"); return; }
                if (xhr.status !== 200) { setStatus("Save failed"); return; }
                var res; try { res = JSON.parse(xhr.responseText); }
                catch (e) { setStatus("Save failed"); return; }
                if (!res || !res.id) { setStatus("Save failed"); return; }
                var firstSave = !layout.id;
                layout.id = res.id;
                if (firstSave) rekeyClientIdFor(res.id);
                history.replaceState(null, "", "/custom.html?id=" + res.id);
                setStatus("Saved");
                setEditMode(false);
                if (firstSave || !ws || ws.readyState !== WebSocket.OPEN) connect();
            };
            xhr.send(JSON.stringify(body));
        });

        document.getElementById("deleteLayoutBtn").addEventListener("click", function () {
            if (!layout.id) { location.href = "/"; return; }
            var xhr = new XMLHttpRequest();
            xhr.open("DELETE", "/api/custom-layouts?id=" + encodeURIComponent(layout.id), true);
            xhr.onload = function () {
                // Navigating away on a failed delete told the user the pad was
                // gone when it was not.
                if (xhr.status !== 200) { setStatus("Delete failed"); return; }
                location.href = "/";
            };
            xhr.onerror = function () { setStatus("Delete failed"); };
            xhr.send();
        });
    }

    // ── Init ──
    document.addEventListener("DOMContentLoaded", function () {
        canvas = document.getElementById("canvas");
        toolbar = document.getElementById("toolbar");
        editBtn = document.getElementById("editBtn");
        statusEl = document.getElementById("statusBar");
        document.oncontextmenu = function (e) { e.preventDefault(); return false; };
        document.getElementById("disconnect-message").addEventListener("click", function () { location.reload(); });
        wireToolbar();
        wireEditWindowListeners();
        wireBarGrip();

        // The screen changed. A drag in hand is finished first: its numbers
        // are this screen's.
        function screenChanged() {
            if (editDrag || barDrag) { missedFit = true; return; }
            fit();
        }
        window.addEventListener("resize", screenChanged);
        window.addEventListener("orientationchange", screenChanged);

        if (isNew) {
            // Seed a starter shape so edit mode is not a blank page.
            layout = PadFit.starter(canvas.clientWidth || window.innerWidth, canvas.clientHeight || window.innerHeight);
            setEditMode(true);
            setStatus("New pad: arrange, then Save");
        } else {
            var xhr = new XMLHttpRequest();
            xhr.open("GET", "/api/custom-layouts", true);
            xhr.onerror = function () { setStatus("Load failed"); };
            xhr.onload = function () {
                if (xhr.status !== 200) { setStatus("Load failed"); return; }
                var list; try { list = JSON.parse(xhr.responseText); }
                catch (e) { setStatus("Load failed"); return; }
                if (!list || !list.length) { setStatus("Pad not found"); setEditMode(true); return; }
                var found = null;
                for (var i = 0; i < list.length; i++) if (list[i].id === layoutId) found = list[i];
                if (!found) { setStatus("Pad not found"); setEditMode(true); return; }
                layout = PadFit.read(found);
                document.getElementById("padName").value = layout.name || "";
                render();
                connect();
            };
            xhr.send();
        }
        render();
        document.getElementById("padName").value = layout.name || "";
    });
})();
