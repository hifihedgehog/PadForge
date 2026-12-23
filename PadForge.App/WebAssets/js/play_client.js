// PadForge Remote Play: this PC's screen and sound on a phone, with a pad
// over the picture.
//
// Two sockets, on purpose. On /play/socket the page asks the PC to show its
// screen here, and it carries what is picked in the menu. On /play/pad is
// the pad, which works before the picture starts and after it stops. Neither
// waits for the other.
//
// One phone is one controller on the PC, whatever page or tab it opens: the
// PC names the pad, and knows the phone by its cookie. Over plain HTTP there
// is no cookie, so this page keeps a name of its own.
(function () {
    "use strict";

    // One address can show several PCs, each named after the "?". What the
    // page keeps is kept for each of them. The access code is no part of it.
    var which = location.search.slice(1).split("&").filter(function (part) { return part && part.slice(0, 5) !== "code="; }).join("&");
    if (which) which = "?" + which;
    var KEPT = "padforge_play" + which;            // what this browser keeps between visits
    var RESUME = "padforge_play_resume" + which;   // what brings a dropped picture back, while the page is open
    var VIEWER = "padforge_viewer_name";           // the name typed on the phone's home page
    var RETRY_MS = [500, 1000, 2000, 3000, 5000];
    var SLOW_MS = 5000;                    // the page says so when the PC takes longer to answer
    var GIVE_UP_MS = 2 * 60 * 1000;        // the PC keeps a dropped session this long
    var PAD_TRIES = 6;                     // a pad nobody asked for is tried this often
    var SILENT_MS = 4000;                  // the PC pings a pad once a second
    var CONGESTED_BYTES = 64 * 1024;
    var RUMBLE_MS = 150;
    var MOST_UNIT = 4.6;                   // the standard pad's largest hundredth, in pixels: a thumb's size
    var MENU_BUTTON = [64, 44];            // its width and height in play.html, in pixels

    var $ = function (id) { return document.getElementById(id); };

    // ── What this browser keeps ──
    // The PC keeps what each phone picked, and its copy wins. This one is for
    // the pad and the page before the PC has said anything.
    var kept = load();
    var view = { quality: "balanced", sound: true, display: "", pointer: 1, fit: "whole",
                 pad: "standard", padOpacity: 0.6, playOnOpen: true };

    function load() {
        var found = null;
        try { found = JSON.parse(localStorage.getItem(KEPT)); } catch (e) { }
        return found && typeof found === "object" ? found : {};
    }

    function keep() {
        kept.view = view;
        try { localStorage.setItem(KEPT, JSON.stringify(kept)); } catch (e) { }
    }

    function newName() {
        var bytes = crypto.getRandomValues(new Uint8Array(12)), name = "p";
        for (var i = 0; i < bytes.length; i++) name += ("0" + bytes[i].toString(16)).slice(-2);
        return name;
    }

    // The values of a view that are of the kind they should be.
    function take(from) {
        if (!from || typeof from !== "object") return;
        for (var name in view)
            if (typeof from[name] === typeof view[name]) view[name] = from[name];
    }

    function address(path) {
        return (location.protocol === "https:" ? "wss://" : "ws://") + location.host + path;
    }

    // ── What the page says ──
    // asking, waiting, starting, playing, held, lost, idle (stopped here) and ended.
    var state = "asking", why = "", until = 0, ticker = null;
    var covered = false;     // Windows keeps the PC's desktop to itself, and the picture stands still

    var ENDS = {
        refused:  ["Not Allowed", "The answer on {pc} was Don’t Allow.", "Ask Again"],
        noAnswer: ["No Answer", "Nobody answered the card on {pc}.", "Ask Again"],
        blocked:  ["Not Allowed", "{pc} does not show its screen to this device. Its Remote Play page can change that.", "Try Again"],
        tooSoon:  ["Not Yet", "{pc} said no a moment ago.", "Ask Again"],
        unreachable: ["No Picture", "The picture does not get here from {pc}. Its firewall may hold it back, or this device is on another network.", "Try Again"],
        noBrowser: ["This Browser Cannot Show It", "The picture needs WebRTC with H.264 video, which this browser does not have. On an iPhone, Lockdown Mode turns it off.", "Try Again"],
        noScreen: ["No Display", "{pc} has no display attached.", "Try Again"],
        paused:   ["Remote Play Is Paused", "It is back {when}.", "Try Again"],
        full:     ["Four Devices Are Watching", "{pc} shows its screen to four devices at most.", "Try Again"],
        busy:     ["Other Devices Are Asking", "Answer the cards on {pc} first.", "Ask Again"],
        stopped:  ["Stopped on the PC", "", "Play Again"],
        lost:     ["Connection Lost", "{pc} did not come back.", "Try Again"],
        replaced: ["Playing on Another Page", "This device shows {pc} on another page.", "Play Here"],
        off:      ["Remote Play Is Off", "Turn it on in PadForge on {pc}.", "Try Again"],
        failed:   ["No Picture", "{pc} could not make the picture.", "Try Again"]
    };
    // The ends that are the user's word on this phone, and so on its pad. A
    // page another one took over from gives it its pad.
    var ENDS_PAD = { refused: true, blocked: true, stopped: true, paused: true, off: true, replaced: true };

    function show(next, seconds, reason) {
        state = next;
        why = reason || "";
        until = seconds > 0 ? Date.now() + seconds * 1000 : 0;
        document.body.setAttribute("data-state", state);
        clearInterval(ticker);
        ticker = until && why !== "paused" ? setInterval(say, 500) : null;
        say();
        hint();
        stayAwake();
    }

    function left() { return until ? Math.max(0, Math.ceil((until - Date.now()) / 1000)) : 0; }

    function clock(seconds) {
        var s = seconds % 60;
        return Math.floor(seconds / 60) + ":" + (s < 10 ? "0" : "") + s;
    }

    // "at 9:40 PM", or "Wednesday 9:40 AM" for another day.
    function when(time) {
        var then = new Date(time), hour = { hour: "numeric", minute: "2-digit" };
        if (then.toDateString() === new Date().toDateString()) return "at " + then.toLocaleTimeString([], hour);
        hour.weekday = "long";
        return then.toLocaleString([], hour);
    }

    function words() {
        var pc = kept.pc || "the PC";
        var named = function (text) {
            text = text.replace("{pc}", pc).replace("{when}", until ? when(until) : "later");
            return text.charAt(0).toUpperCase() + text.slice(1);
        };
        switch (state) {
            case "asking":
                return Date.now() - askedAt < SLOW_MS ? { busy: true, title: "Connecting" }
                    : { busy: true, title: "No Answer Yet", line: named("{pc} does not answer. This page keeps trying.") };
            case "waiting":
                return { busy: true, title: "Allow It on " + (kept.pc || "Your PC"), act: "Cancel",
                         line: "A card on the PC asks whether to show its screen here. It waits " + clock(left()) + "." };
            case "starting":
                if (!covered) return { busy: true, title: "Starting the Picture", act: "Cancel" };
                // falls through
            case "held":
                return { busy: true, title: "Waiting for Windows", act: "Cancel",
                         line: named("{pc} shows a security prompt or its lock screen, and Windows keeps those private. The picture comes back afterward.") };
            case "tap":
                return { title: "Tap to Play", line: "This phone plays nothing before a tap.", act: "Play", go: true };
            case "lost":
                return { busy: true, title: "Reconnecting", line: named("The connection to {pc} dropped."), act: "Cancel" };
            case "idle":
                return { title: "Remote Play", line: padLive() ? "The controller works without the picture." : "", act: "Play", go: true };
            case "ended":
                var end = ENDS[why] || ENDS.failed;
                var wait = why === "paused" ? 0 : left();
                return { title: end[0], line: named(end[1]), act: wait ? end[2] + " in " + clock(wait) : end[2], go: true, off: wait > 0 };
        }
        return { title: "" };
    }

    // The same in the menu, in a word or two.
    var IN_SHORT = { asking: "Connecting", waiting: "Waiting for an answer", starting: "Starting", tap: "Waiting for a tap",
                     playing: "Playing", held: "Waiting for Windows", lost: "Reconnecting" };

    function say() {
        if (until && !left() && ticker) { clearInterval(ticker); ticker = null; }
        var w = words(), act = $("act"), play = $("playButton");
        $("cover").classList.toggle("busy", !!w.busy);
        $("title").textContent = w.title;
        $("line").textContent = w.line || "";
        act.hidden = !w.act;
        act.textContent = w.act || "";
        act.className = w.go ? "go" : "no";
        act.disabled = !!w.off;
        var on = state !== "idle" && state !== "ended" && state !== "tap";
        play.textContent = on ? "Stop" : "Play";
        play.className = on ? "no" : "go";
        play.disabled = !!w.off;
        $("pcName").textContent = kept.pc || "Your PC";
        $("linkLine").textContent = (IN_SHORT[state] || "Not playing") + (padLive() ? ", controller connected" : "");
    }

    // ── Asking ──
    var talk = null, heard = false, tries = 0, retry = null, askedAt = 0, droppedAt = 0;
    var pending = {};        // picked while no line could carry it
    var told = {};           // picked and told since the PC last said what it has: the line may have been dead already
    var offered = null;      // what the menu offers: the PC's built pads
    var displays = [];       // and its displays

    function ask() {
        tries = 0;
        askedAt = Date.now();
        droppedAt = 0;
        show("asking");
        setTimeout(say, SLOW_MS);
        dial();
    }

    function dial() {
        clearTimeout(retry);
        hangUp();
        if (document.hidden) return;       // dials when the page is seen again
        var ws;
        // A page can have a query that says which PC it shows. The talk's address has it too.
        try { ws = new WebSocket(address("/play/socket" + location.search)); } catch (e) { dropped(); return; }
        talk = ws;
        ws.onopen = function () {
            deviceName().then(function (name) {
                if (talk !== ws || ws.readyState !== WebSocket.OPEN) return;
                var resume = null;
                try { resume = sessionStorage.getItem(RESUME); } catch (e) { }
                ws.send(JSON.stringify({ type: "ask", name: name, resume: resume, pad: kept.own, view: view }));
                ws.asked = true;
                if (document.hidden) tell({ type: "rest", on: true });      // it was left while its line opened
                PlayPicture.warm();
            });
        };
        ws.onmessage = function (event) {
            if (talk !== ws) return;
            var news = null;
            try { news = JSON.parse(event.data); } catch (e) { }
            if (news) hear(news);
        };
        ws.onclose = function () {
            if (talk !== ws) return;
            talk = null;
            heard = false;
            dropped();
        };
    }

    // Leaves a line without hearing its close.
    function hangUp() {
        var ws = talk;
        talk = null;
        heard = false;
        if (ws) try { ws.close(); } catch (e) { }
    }

    // The line dropped, or was never up.
    function dropped() {
        if (!droppedAt) droppedAt = Date.now();
        clearTimeout(again);
        picture.hold();
        if (Date.now() - droppedAt > GIVE_UP_MS) { finish("lost"); return; }
        if (state === "asking") say(); else show("lost");
        if (!document.hidden) retry = setTimeout(dial, RETRY_MS[Math.min(tries++, RETRY_MS.length - 1)]);
    }

    function hear(news) {
        switch (news.type) {
            case "waiting":
            case "allowed":
                heard = true;
                tries = 0;
                droppedAt = 0;
                if (news.pc) kept.pc = news.pc;
                try { sessionStorage.setItem(RESUME, news.resume); } catch (e) { }
                take(news.view);
                for (var name in pending) told[name] = pending[name];
                pending = {};
                for (name in told) if (news.view && news.view[name] === told[name]) delete told[name];
                if (Object.keys(told).length) {
                    take(told);
                    tell({ type: "view", view: told });
                }
                if (news.pad) kept.pad = news.pad;
                if (news.displays) displays = news.displays;
                covered = false;
                keep();
                showView();
                if (news.pad) openPad(news.pad);
                if (news.type === "waiting") show("waiting", news.seconds); else startPicture();
                break;
            case "answer":
                picture.answer(news.sdp, news.turn);
                break;
            case "held":
                covered = !!news.on;
                if (state === "playing" || state === "held") show(covered ? "held" : "playing"); else say();
                break;
            case "choices":
                offered = Array.isArray(news.pads) ? news.pads : [];
                showView();
                break;
            case "ended":
                finish(news.why, news.seconds);
                break;
        }
    }

    // Nothing goes before the ask.
    function tell(message) {
        if (talk && talk.asked && talk.readyState === WebSocket.OPEN) talk.send(JSON.stringify(message));
    }

    // ── The picture ──
    // js/play_picture.js makes it. A connection that ends while the PC still
    // talks is made again, three times without a picture at most.
    var starts = 0, again = null, most = PlayPicture.possible ? PlayPicture.most() : null;
    var picture = PlayPicture($("picture"), {
        offer: function (sdp, turn) {
            if (!/ H264\/90000/i.test(sdp)) { giveUp("noBrowser"); return; }
            most.then(function (m) { tell({ type: "offer", turn: turn, sdp: sdp, width: m.width, height: m.height, fps: m.fps }); });
        },
        playing: function () { starts = 0; show(covered ? "held" : "playing"); },
        tap: function () { show("tap"); },
        over: function () {
            if (!heard) return;
            if (starts >= 3) { giveUp("failed"); return; }
            // The PC may be about to say why.
            again = setTimeout(function () { show("lost"); startPicture(); }, 500);
        }
    });

    function giveUp(reason) {
        tell({ type: "leave" });
        finish(reason);
    }

    function startPicture() {
        clearTimeout(again);
        if (!PlayPicture.possible) { giveUp("noBrowser"); return; }
        starts++;
        if (state !== "lost") show("starting");
        picture.sound(view.sound);
        picture.start();
    }

    // On an iPhone an attached controller does not turn the sound on, a touch does.
    function hint() {
        $("quiet").hidden = !(state === "playing" && picture.quiet() && $("pad").classList.contains("aside"));
    }

    // The picture is over, and why.
    function finish(reason, seconds) {
        clearTimeout(retry);
        clearTimeout(again);
        picture.stop();
        starts = 0;
        hangUp();
        if (reason !== "lost") told = {};      // the line was up, so the PC has it, or another page's pick is newer
        try { sessionStorage.removeItem(RESUME); } catch (e) { }
        if (ENDS_PAD[reason]) closePad();
        show(reason === "left" ? "idle" : "ended", seconds, reason);
    }

    // Play and Stop, on the card and in the menu.
    function playOrStop() {
        if (state === "idle" || state === "ended") { ask(); return; }
        if (state === "tap") { show("starting"); picture.tapped(); return; }
        giveUp("left");
    }

    // ── What is picked ──
    function pick(name, value) {
        if (view[name] === value) return;
        view[name] = value;
        if (heard) {
            var change = {};
            change[name] = told[name] = value;
            tell({ type: "view", view: change });
        } else pending[name] = value;
        keep();
        if (name === "sound") picture.sound(value);
        showView();
    }

    function showView() {
        [].forEach.call(document.querySelectorAll(".seg"), function (seg) {
            [].forEach.call(seg.querySelectorAll("button"), function (b) {
                b.setAttribute("aria-checked", String(view[seg.id] === b.getAttribute("data-value")));
            });
        });
        ["sound", "playOnOpen"].forEach(function (id) { $(id).setAttribute("aria-checked", String(view[id])); });
        $("pointer").value = view.pointer;
        $("pointerValue").textContent = view.pointer.toFixed(1) + "×";
        $("opacity").value = Math.round(view.padOpacity * 100);
        $("opacityValue").textContent = Math.round(view.padOpacity * 100) + "%";
        $("opacityRow").hidden = view.pad === "none";
        $("picture").classList.toggle("fill", view.fit === "fill");
        $("pad").style.opacity = view.padOpacity;

        $("displayRow").hidden = displays.length < 2;
        choices("display", [["", "Primary Display"]].concat(displays.map(function (d) {
            return [d.id, "Display " + d.id.replace(/^\D+/, "") + " (" + d.width + " x " + d.height + ")"];
        })), view.display);
        var shown = wantedPad();
        choices("padPick", [["standard", "Standard"]].concat((offered || (kept.built ? [kept.built] : [])).map(function (p) {
            return ["custom:" + p.id, p.name];
        }), [["none", "None"]]), view.pad === "none" ? "none" : shown && shown.id ? "custom:" + shown.id : "standard");
        drawPad(shown);
        followPad();
    }

    // Fills a list of the menu with pairs of a value and its name. A picked
    // one that is not among them shows as the first.
    function choices(id, pairs, picked) {
        var list = $(id);
        list.textContent = "";
        pairs.forEach(function (p) {
            var option = document.createElement("option");
            option.value = p[0];
            option.textContent = p[1];
            list.appendChild(option);
        });
        list.value = pairs.some(function (p) { return p[0] === picked; }) ? picked : pairs[0][0];
    }

    // ── The pad on the screen ──
    // The standard pad: each control's kind, code and hand, then its left,
    // top, width and height in hundredths of the screen's shorter side, on a
    // screen held sideways and on one held upright. A left below zero is
    // counted from the right edge. On an upright screen the second number is
    // counted from the bottom. PadFit puts each hand's controls at its own
    // edge, so the middle of the picture stays free on every phone. Guide
    // stays at the top of a screen held sideways, however tall.
    var WIDE = 178, TALL = 217;
    var STANDARD = [
        ["slider", 2, -1, [3, 2, 24, 14],         [3, 103, 21, 14]],
        ["button", 4, -1, [29, 2, 20, 12],        [26, 102, 20, 12]],
        ["dpad",   0, -1, [5, 20, 34, 34],        [4, 85, 34, 34]],
        ["stick",  0, -1, [3, 59, 38, 38],        [3, 45, 38, 38]],
        ["button", 8, -1, [41.5, 85.5, 11, 11],   [38.5, 49, 10, 10]],
        ["button", 6, 0,  [51, 3, 10, 10],        [44.5, 85, 11, 11],  "back"],
        ["button", 10, 0, [84, 3, 10, 10],        [44.5, 33, 11, 11],  "guide", PadFit.SIDEWAYS],
        ["button", 7, 0,  [-61, 3, 10, 10],       [44.5, 72, 11, 11],  "start"],
        ["button", 5, 1,  [-49, 2, 20, 12],       [54, 102, 20, 12]],
        ["slider", 5, 1,  [-27, 2, 24, 14],       [76, 103, 21, 14]],
        ["button", 3, 1,  [-28.75, 18, 13.5, 13.5],   [72.5, 85, 13, 13]],
        ["button", 2, 1,  [-40.25, 29.5, 13.5, 13.5], [61.5, 74, 13, 13]],
        ["button", 1, 1,  [-17.25, 29.5, 13.5, 13.5], [83.5, 74, 13, 13]],
        ["button", 0, 1,  [-28.75, 41, 13.5, 13.5],   [72.5, 63, 13, 13]],
        ["stick",  3, 1,  [-41, 59, 38, 38],      [59, 45, 38, 38]],
        ["button", 9, 1,  [-52.5, 85.5, 11, 11],  [51.5, 49, 10, 10]]
    ];

    function standardPad() {
        return {
            id: null, name: "Standard", faces: [WIDE / 100, 100 / TALL],
            widgets: STANDARD.map(function (c) {
                var s = c[3], u = c[4];
                return {
                    kind: c[0], code: c[1], hand: c[2], label: "", icon: c[5], top: c[6],
                    full: c[0] === "slider" ? 0.6 : 0,
                    at: [
                        { x: (s[0] < 0 ? WIDE + s[0] : s[0]) / WIDE, y: s[1] / 100, w: s[2] / WIDE, h: s[3] / 100 },
                        { x: u[0] / 100, y: (TALL - u[1]) / TALL, w: u[2] / 100, h: u[3] / TALL }
                    ]
                };
            })
        };
    }

    // The pad picked: null for none, one the user built as the PC keeps it,
    // or the standard one, also for a built pad that is gone.
    function wantedPad() {
        if (view.pad === "none") return null;
        if (view.pad.indexOf("custom:") === 0) {
            var id = view.pad.slice(7);
            var found = (offered || [kept.built]).filter(function (p) { return p && p.id === id; })[0];
            if (found) {
                if (found !== kept.built) { kept.built = found; keep(); }
                return found;
            }
        }
        return { id: null };
    }

    var hands = PadWidgets.hands(put);
    var model = null, drawn = [], drawnAs = "";

    function drawPad(wanted) {
        var as = JSON.stringify(wanted);
        if (as === drawnAs) return;
        drawnAs = as;
        hands.reset();
        var box = $("pad");
        box.textContent = "";
        model = !wanted ? null : wanted.id ? PadFit.read(wanted) : standardPad();
        drawn = !model ? [] : model.widgets.map(function (wd) {
            var el = PadWidgets.draw(wd);
            hands.bind(el, wd);
            box.appendChild(el);
            return el;
        });
        fit();
    }

    // Puts the pad and the picture where they go on the screen as it is.
    function fit() {
        var box = $("pad"), stage = $("stage").style;
        var w = box.clientWidth, h = box.clientHeight;
        var at = model ? PadFit.place(model, w, h, model.id ? 0 : MOST_UNIT) : null;
        var top = h;
        placeMenuButton(box, at ? at.rects : []);
        if (at) drawn.forEach(function (el, i) {
            var r = at.rects[i];
            if (!r) return;
            PadWidgets.setBox(el, model.widgets[i], r);
            top = Math.min(top, r.y);
        });
        // Held upright, the picture takes what is above the pad. A picture
        // of a wide screen always has room for all of it.
        if (at && h > w) {
            stage.top = box.offsetTop + "px";
            stage.height = Math.max(w * 9 / 16, top - 8) + "px";
        } else {
            stage.top = "0";
            stage.height = "100%";
        }
    }

    // The way into the menu is at the bottom's middle, as play.html has it.
    // Where a built pad has a control there, it goes to the nearest free
    // place along the bottom's edge or the top's.
    function placeMenuButton(box, rects) {
        var button = $("menuButton").style;
        var w = MENU_BUTTON[0], h = MENU_BUTTON[1], low = box.clientHeight - h;
        var middle = (box.clientWidth - w) / 2;
        // A stick and a button are round at their ends, so their corners are
        // free.
        var free = function (x, y) {
            return rects.every(function (r, i) {
                var kind = model.widgets[i].kind, round = kind === "stick" || kind === "button" ? Math.min(r.w, r.h) / 2 : 0;
                var across = Math.max(r.x + round - x - w, x - r.x - r.w + round);
                var down = Math.max(r.y + round - y - h, y - r.y - r.h + round);
                return Math.max(across, down) >= round || (across > 0 && down > 0 && across * across + down * down >= round * round);
            });
        };
        var to = null;
        for (var off = 0; off <= middle && !to; off += 8)
            [[middle + off, low], [middle - off, low], [middle + off, 0], [middle - off, 0]].forEach(function (p) {
                if (!to && free(p[0], p[1])) to = p;
            });
        var moved = to && (to[0] !== middle || to[1] !== low);
        button.left = moved ? box.offsetLeft + to[0] + "px" : "";
        button.top = moved ? box.offsetTop + to[1] + "px" : "";
        button.bottom = moved ? "auto" : "";
    }

    // ── The pad's line to the PC ──
    // held is the last message for each control, so a line that comes back
    // can say all of it again. The PC lets go of everything when a pad falls
    // silent, and asks for it with "resync". A page that shows no pad and has
    // no controller has nothing to play with, so it has no line and is no
    // controller on the PC.
    var pad = { id: "", wanted: false, ws: null, tries: 0, retry: null, watch: null, heardAt: 0 };
    var held = {};

    function padLive() { return !!pad.ws && pad.ws.readyState === WebSocket.OPEN; }

    function put(message) {
        held[message.type === "touchpad" ? "finger" + message.finger : message.kind + message.code] = message;
        if (padLive()) pad.ws.send(JSON.stringify(message));
    }

    function putAll() {
        for (var control in held) pad.ws.send(JSON.stringify(held[control]));
    }

    function openPad(id) {
        if (pad.id !== id) { closePad(); pad.id = id; }
        pad.tries = 0;
        if (!pad.ws) dialPad();
    }

    function closePad() {
        pad.id = "";
        dropPad();
    }

    // The first thing to play with opens the line, and the last one that goes
    // ends it.
    function followPad() {
        var wanted = !!(model || attached());
        if (wanted === pad.wanted) return;
        pad.wanted = wanted;
        if (wanted) dialPad(); else dropPad();
    }

    function dropPad() {
        var ws = pad.ws;
        clearTimeout(pad.retry);
        pad.ws = null;
        clearTimeout(pad.watch);
        if (ws) try { ws.close(); } catch (e) { }
        setRumble(0, 0);
        showPadLine();
    }

    function showPadLine() {
        $("pad").classList.toggle("off", !padLive());
        say();
        stayAwake();
    }

    function dialPad() {
        clearTimeout(pad.retry);
        if (!pad.id || !pad.wanted || document.hidden) return;
        dropPad();
        var ws;
        try { ws = new WebSocket(address("/play/pad?id=" + encodeURIComponent(pad.id))); } catch (e) { return; }
        pad.ws = ws;
        ws.onopen = function () {
            if (pad.ws !== ws) return;
            pad.tries = 0;
            sayCaps();
            putAll();
            showPadLine();
        };
        ws.onmessage = function (event) {
            if (pad.ws !== ws) return;
            var m = null;
            try { m = JSON.parse(event.data); } catch (e) { }
            if (!m) return;
            pad.heardAt = Date.now();
            watchPad();
            if (m.type === "ping") {
                setRumble(m.l | 0, m.r | 0);
                // The echo says this page is here. A line that cannot keep up
                // carries the past, so a new one takes its place.
                if (ws.bufferedAmount > CONGESTED_BYTES) dialPad();
                else if (!document.hidden) ws.send(JSON.stringify({ type: "hb", n: m.n }));
            }
            else if (m.type === "resync") putAll();
            else if (m.type === "rumble") setRumble(m.left | 0, m.right | 0);
        };
        ws.onclose = function (event) {
            if (pad.ws !== ws) return;
            dropPad();
            // The PC ended it: another page of this phone has the pad, or the
            // user stopped it there. This page opens it again when it is seen
            // again, or when it plays.
            if (event.reason) return;
            // Nobody asks or watches, and the PC does not take the pad.
            var alone = state === "idle" || state === "ended";
            if (alone && pad.tries >= PAD_TRIES) return;
            pad.retry = setTimeout(dialPad, RETRY_MS[Math.min(pad.tries++, RETRY_MS.length - 1)]);
        };
    }

    // A line that has said nothing for a while is dead, whatever the browser
    // holds of it: a phone that changed networks learns it only minutes
    // later. The other line went the same way.
    function watchPad() {
        clearTimeout(pad.watch);
        pad.watch = setTimeout(function () {
            if (document.hidden || !pad.ws) return;
            dialPad();
            if (talk) { hangUp(); dropped(); }
        }, SILENT_MS);
    }

    function sayCaps() {
        if (!padLive()) return;
        var gp = attached();
        pad.ws.send(JSON.stringify({ type: "caps", vibrate: GamepadMap.canRumble(gp && gp.vibrationActuator) || !!navigator.vibrate }));
    }

    // ── A controller attached to the phone ──
    // It moves the same pad as the screen does, and the drawn pad steps
    // aside while it is used. The browser shows a controller to a page after
    // its first press, and that press is not sent: it only says it is there.
    var ctl = { index: -1, id: "", mode: "", last: null, rest: null, loop: 0 };

    function controllers() {
        try { return navigator.getGamepads ? [].slice.call(navigator.getGamepads()) : []; } catch (e) { return []; }
    }

    function attached() {
        var gp = ctl.index < 0 ? null : controllers()[ctl.index];
        return gp && gp.connected && gp.id === ctl.id ? gp : null;
    }

    function findController() {
        if (attached()) return;
        // What the last one held is let go.
        if (ctl.last) follow(ctl.rest);
        ctl.index = -1;
        ctl.last = null;
        var gp = controllers().filter(function (g) { return g && g.connected; })[0];
        if (gp) {
            ctl.index = gp.index;
            ctl.id = gp.id;
            ctl.mode = gp.mapping === "standard" ? "standard" : "raw";
            ctl.last = GamepadMap.translate(gp, ctl.mode);
            // What a raw controller's axes mean is not known, so where they
            // are now is their rest.
            ctl.rest = GamepadMap.neutralFor(ctl.mode, gp.buttons.length, gp.axes.length);
            if (ctl.mode === "raw") ctl.rest.axes = ctl.last.axes;
            if (!ctl.loop) ctl.loop = requestAnimationFrame(readController);
        } else $("pad").classList.remove("aside");
        sayCaps();
        followPad();
    }

    function readController() {
        ctl.loop = 0;
        var gp = attached();
        if (!gp) { findController(); return; }
        ctl.loop = requestAnimationFrame(readController);
        if (follow(GamepadMap.translate(gp, ctl.mode))) {
            $("pad").classList.add("aside");
            picture.tapped(true);
            hint();
        }
    }

    // Sends what changed since the last read. True when a button did.
    function follow(now) {
        var before = ctl.last, pressed = false, k;
        for (k in now.buttons) if (now.buttons[k] !== before.buttons[k]) {
            put({ type: "input", kind: "button", code: +k, value: now.buttons[k] });
            pressed = true;
        }
        for (k in now.axes) if (now.axes[k] !== before.axes[k])
            put({ type: "input", kind: "axis", code: +k, value: now.axes[k] });
        if (now.pov !== null && now.pov !== before.pov) {
            put({ type: "input", kind: "pov", code: 0, value: now.pov });
            pressed = true;
        }
        ctl.last = now;
        return pressed;
    }

    // ── Rumble ──
    // A level that holds while the PC's pings carry it, played by the
    // attached controller's motors or by the phone.
    var rumble = { left: 0, right: 0, timer: null };

    function setRumble(left, right) {
        if (document.hidden) left = right = 0;
        if (left === rumble.left && right === rumble.right) return;
        rumble.left = left;
        rumble.right = right;
        clearInterval(rumble.timer);
        rumble.timer = left || right ? setInterval(shake, RUMBLE_MS) : null;
        shake();
    }

    function shake() {
        var gp = attached(), motors = gp && gp.vibrationActuator;
        var strong = rumble.left / 65535, weak = rumble.right / 65535;
        if (GamepadMap.canRumble(motors)) {
            var done = null;
            try {
                done = strong || weak
                    ? motors.playEffect("dual-rumble", { startDelay: 0, duration: RUMBLE_MS + 100, strongMagnitude: strong, weakMagnitude: weak })
                    : motors.reset && motors.reset();
            } catch (e) { }
            if (done && done.catch) done.catch(function () { });
        } else if (navigator.vibrate) navigator.vibrate(Math.round(Math.max(strong, weak) * 200));
    }

    // ── The page and the phone ──

    // What the PC's card calls this phone: the name its owner typed on the
    // home page, and the phone's model where the browser gives it.
    function deviceName() {
        var ua = navigator.userAgent || "", person = "";
        try { person = localStorage.getItem(VIEWER) || ""; } catch (e) { }
        var guess = /iPhone/.test(ua) ? "iPhone"
            : /iPad/.test(ua) || (/Macintosh/.test(ua) && navigator.maxTouchPoints > 1) ? "iPad"
            : /Android/.test(ua) ? "Android phone" : /Windows/.test(ua) ? "Windows PC" : /Macintosh/.test(ua) ? "Mac" : "";
        var whole = function (model) { return person && model ? person + " (" + model + ")" : person || model; };
        var data = navigator.userAgentData;
        if (!data || !data.getHighEntropyValues) return Promise.resolve(whole(guess));
        return data.getHighEntropyValues(["model"]).then(function (v) { return whole((v && v.model) || guess); },
            function () { return whole(guess); });
    }

    // The screen stays on while the page waits, plays or is a live pad. The
    // browser lets go by itself when the page is hidden.
    var awake = null;
    function stayAwake() {
        if (!navigator.wakeLock) return;
        var want = !document.hidden && ((state !== "idle" && state !== "ended") || padLive());
        if (want && !awake) {
            var asked = awake = navigator.wakeLock.request("screen").then(null, function () { if (awake === asked) awake = null; });
        } else if (!want && awake) {
            awake.then(function (hold) { if (hold) hold.release(); });
            awake = null;
        }
    }

    function openMenu(open) {
        $("menu").hidden = $("scrim").hidden = !open;
        $("menuButton").hidden = open;
        $("menuButton").setAttribute("aria-expanded", String(open));
        if (open) $("playButton").focus(); else $("menuButton").focus();
    }

    var leftAt = 0;

    function start() {
        if (!kept.own) kept.own = newName();
        take(kept.view);
        keep();

        document.oncontextmenu = function () { return false; };
        $("act").addEventListener("click", playOrStop);
        $("playButton").addEventListener("click", function () { openMenu(false); playOrStop(); });
        $("menuButton").addEventListener("click", function () { openMenu(true); });
        $("scrim").addEventListener("click", function () { openMenu(false); });
        document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !$("menu").hidden) openMenu(false); });
        [].forEach.call(document.querySelectorAll(".seg"), function (seg) {
            seg.addEventListener("click", function (e) {
                var value = e.target.getAttribute("data-value");
                if (value) pick(seg.id, value);
            });
        });
        ["sound", "playOnOpen"].forEach(function (id) { $(id).addEventListener("click", function () { pick(id, !view[id]); }); });
        // A slider shows what it does as it moves, and the PC hears where it
        // was left.
        $("pointer").addEventListener("input", function () { $("pointerValue").textContent = Number(this.value).toFixed(1) + "×"; });
        $("pointer").addEventListener("change", function () { pick("pointer", Number(this.value)); });
        $("opacity").addEventListener("input", function () {
            $("opacityValue").textContent = this.value + "%";
            $("pad").style.opacity = this.value / 100;
        });
        $("opacity").addEventListener("change", function () { pick("padOpacity", this.value / 100); });
        $("padPick").addEventListener("change", function () { pick("pad", this.value); });
        $("display").addEventListener("change", function () { pick("display", this.value); });

        ["touchend", "click", "keydown"].forEach(function (kind) {
            document.addEventListener(kind, function () {
                if (state !== "tap") picture.tapped();
                hint();
            }, true);
        });
        window.addEventListener("resize", fit);
        window.addEventListener("orientationchange", fit);
        document.addEventListener("touchstart", function () { $("pad").classList.remove("aside"); }, { passive: true });
        window.addEventListener("gamepadconnected", findController);
        window.addEventListener("gamepaddisconnected", findController);
        document.addEventListener("visibilitychange", function () {
            tell({ type: "rest", on: document.hidden });
            if (document.hidden) {
                leftAt = Date.now();
                // No touch reaches a hidden page, and the PC would hold what
                // was pressed.
                hands.letGo();
                if (ctl.last) follow(ctl.rest);
                setRumble(0, 0);
                awake = null;
                return;
            }
            if (pad.ws) watchPad(); else dialPad();
            // A phone ends the connection of a page it has put to sleep.
            if (heard && state !== "waiting") { if (Date.now() - leftAt > 5000) { starts = 0; startPicture(); } else picture.seen(); }
            // Its two minutes start now: nothing was tried while it was hidden.
            if (!talk && (state === "asking" || state === "lost")) { droppedAt = 0; dial(); }
            stayAwake();
        });

        showView();
        // A phone the user allowed before has its pad before it asks.
        if (kept.pad) openPad(kept.pad);
        findController();
        if (view.playOnOpen) ask(); else show("idle");
    }

    document.addEventListener("DOMContentLoaded", start);
})();
