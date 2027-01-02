// PadForge Remote Play: this PC's screen and sound on a phone, with a pad
// over the picture. Where the user at the PC allowed it, touch, mouse and
// keyboard work there too.
//
// Two sockets, on purpose. On /play/socket the page asks the PC to show its
// screen here, and it carries what is picked in the menu and what fingers,
// mouse and keys do on the picture. On /play/pad is the pad, which works
// before the picture starts and after it stops. Neither waits for the other.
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
    var OWED_MS = 8000;                    // the PC says at once what it owes this page
    var CONGESTED_BYTES = 64 * 1024;
    var RUMBLE_MS = 150;
    var MOST_UNIT = 4.6;                   // the standard pad's largest hundredth, in pixels: a thumb's size
    var BAR_BUTTON = [64, 44];             // a button's width and height in play.html, in pixels
    var CORNER = 20;                       // the bar keeps this far off a screen's round corner
    var NEAR_PAD = 48;                     // a finger this near a control of the pad was meant for it
    var AFTER_PAD_MS = 700;                // as was one this soon after a thumb left the pad
    var NOTE_MS = 8000;

    var $ = function (id) { return document.getElementById(id); };

    // ── What this browser keeps ──
    // The PC keeps what each phone picked, and its copy wins. This one is for
    // the pad and the page before the PC has said anything.
    var kept = load();
    var view = { quality: "balanced", custom: false, lines: 0, frames: 0, kbit: 0, codec: "", sound: true, display: "",
                 pointer: 1, fit: "whole", touch: "screen", pad: "standard", padOpacity: 0.6, playOnOpen: true };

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

    // What a person does with this device where the page wants a press.
    var TOUCH = navigator.maxTouchPoints > 0;
    var PRESS = TOUCH ? "Tap" : "Click";
    var CHORD = /^Mac/.test(navigator.platform) ? "Ctrl+Option+Shift+Z" : "Ctrl+Alt+Shift+Z";      // as js/play_keys.js reads it

    // ── What the page says ──
    // asking, waiting, starting, playing, held, lost, idle (stopped here) and ended.
    var state = "asking", why = "", until = 0, ticker = null;
    var covered = false;     // Windows keeps the PC's desktop to itself, and the picture stands still

    var ENDS = {
        refused:  ["Not Allowed", "The answer on {pc} was Don’t Allow.", "Ask Again"],
        noAnswer: ["No Answer", "Nobody answered the card on {pc}.", "Ask Again"],
        blocked:  ["Not Allowed", "{pc} does not show its screen to this device. Its Remote Play page can change that.", "Try Again"],
        tooSoon:  ["Not Yet", "{pc} takes no new request from this address yet.", "Ask Again"],
        unreachable: ["No Picture", "The picture does not get here from {pc}. Its firewall may hold it back, or this device is on another network.", "Try Again"],
        noBrowser: ["This Browser Cannot Show It", "The picture needs a newer browser, with WebRTC and H.264 video. On an iPhone, Lockdown Mode turns it off.", "Try Again"],
        noScreen: ["No Display", "{pc} has no display attached.", "Try Again"],
        paused:   ["Remote Play Is Paused", "It is back {when}.", "Try Again"],
        full:     ["Four Devices Are Watching", "{pc} shows its screen to four devices at most.", "Try Again"],
        busy:     ["Other Devices Are Asking", "Answer the cards on {pc} first.", "Ask Again"],
        stopped:  ["Stopped on the PC", "PadForge on {pc} ended the picture here.", "Play Again"],
        lost:     ["Connection Lost", "{pc} did not come back.", "Try Again"],
        replaced: ["Playing on Another Page", "This device shows {pc} on another page.", "Play Here"],
        off:      ["Remote Play Is Not Running", "Open PadForge on {pc}, and check that its engine is started and Remote Play is on.", "Try Again"],
        failed:   ["No Picture", "{pc} could not send the picture. If it has an N edition of Windows, install the Media Feature Pack there.", "Try Again"]
    };
    // The ends that are the user's word on this phone, and so on its pad. A
    // page another one took over from gives it its pad.
    var ENDS_PAD = { refused: true, blocked: true, stopped: true, paused: true, off: true, replaced: true };

    function show(next, seconds, reason) {
        state = next;
        if (next !== "playing") { letGo(); showNow(); roundTrip = 0; }
        why = reason || "";
        until = seconds > 0 ? Date.now() + seconds * 1000 : 0;
        document.body.setAttribute("data-state", state);
        clearInterval(ticker);
        ticker = until && why !== "paused" ? setInterval(say, 500) : null;
        say();
        hint();
        showBar();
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
                return { title: PRESS + " to Play", line: "This browser plays nothing before a " + PRESS.toLowerCase() + ".", act: "Play", go: true };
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
    var IN_SHORT = { asking: "Connecting", waiting: "Waiting for an answer", starting: "Starting", tap: "Waiting for a " + PRESS.toLowerCase(),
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
                learn();
                sound.look();
            });
        };
        ws.onmessage = function (event) {
            if (talk !== ws) return;
            owe(owed);
            var news = null;
            try { news = JSON.parse(event.data); } catch (e) { }
            if (news) hear(news);
        };
        ws.onclose = function () {
            if (talk !== ws) return;
            talk = null;
            heard = false;
            owe(false);
            dropped();
        };
    }

    // Leaves a line without hearing its close.
    function hangUp() {
        var ws = talk;
        talk = null;
        heard = false;
        owe(false);
        if (ws) try { ws.close(); } catch (e) { }
    }

    // The PC answers an offer at once, and ends a card whose time is over. A
    // line that is silent then is dead, whatever the browser holds of it, and
    // where nothing plays there is no pad's line that tells (watchPad). The
    // time begins again with each word of the PC's and when the page is seen
    // again. It never runs while a card has time left or nobody sees the page.
    var owed = false, patience = null;
    function owe(yes) {
        owed = yes;
        clearTimeout(patience);
        if (yes && !document.hidden) patience = setTimeout(function () { hangUp(); dropped(); }, left() * 1000 + OWED_MS);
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
                older = !!news.view && typeof news.view.custom !== "boolean";
                if (older) {
                    CUSTOM.forEach(function (word) { delete told[word]; });
                    view.custom = false;
                }
                for (name in told) if (news.view && news.view[name] === told[name]) delete told[name];
                if (Object.keys(told).length) {
                    take(told);
                    tell({ type: "view", view: told });
                }
                if (news.pad) kept.pad = news.pad;
                if (news.displays) displays = news.displays;
                covered = saidWhy = saidLocked = false;
                owe(false);
                given = !!news.input;
                if (news.type === "allowed") listed = !!news.kept;
                keys.lock();
                keep();
                showView();
                if (news.pad) openPad(news.pad);
                if (news.type === "waiting") { show("waiting", news.seconds); owe(true); } else startPicture();
                break;
            case "answer":
                owe(false);
                picture.answer(news.sdp, news.turn);
                break;
            case "held":
                covered = !!news.on;
                if (state === "playing" || state === "held") show(covered ? "held" : "playing"); else say();
                break;
            case "input":
                given = !!news.on;
                if (!given) {
                    letGo();
                    saidWhy = false;
                }
                keys.lock();
                showView();
                hint();
                break;
            case "released":
                // The PC heard nothing for a second, so everything went up there.
                letGo();
                break;
            case "pointer":
                input.pointer(news);
                mouse.pointer(news);
                break;
            case "choices":
                offered = Array.isArray(news.pads) ? news.pads : [];
                showView();
                break;
            case "displays":
                // One of them changed. The rest of the menu stays as it is, a slider under a finger too.
                displays = Array.isArray(news.displays) ? news.displays : [];
                showDisplays();
                break;
            case "ended":
                finish(news.why, news.seconds);
                break;
        }
    }

    // ── Moves on a far way ──
    // Where a finger, the mouse or a stick is matters until the next word of
    // it. Each word takes 100 bytes on its way, and a phone far out may send
    // only some dozens of them a second, where the others would wait behind
    // each other. So on a far way a move waits for a sixth of the round trip
    // after the last one, 33 ms at most, and goes with the newest place. What
    // is no place goes at once, behind what waits.
    var FAR_MS = 60, SLOWEST_MS = 33;
    var ADDS = { by: ["dx", "dy"], wheel: ["x", "y"] };      // those that say how far, and not where
    var roundTrip = 0;       // in milliseconds, 0 until the browser has measured it

    function paced(send) {
        var waiting = {}, last = 0, timer = null;
        function go() {
            clearTimeout(timer);
            timer = null;
            last = performance.now();
            for (var place in waiting) send(waiting[place]);
            waiting = {};
        }
        return function (message, place) {
            if (!place || roundTrip < FAR_MS) { go(); send(message); return; }
            var before = waiting[place];
            if (before && ADDS[place]) ADDS[place].forEach(function (way) { message[way] += before[way]; });
            waiting[place] = message;
            // Not at once even when it is time: a stick says its two axes one after the other.
            if (!timer) timer = setTimeout(go, Math.max(0, last + Math.min(roundTrip / 6, SLOWEST_MS) - performance.now()));
        };
    }

    // Nothing goes before the ask.
    var overTalk = paced(function (message) {
        if (talk && talk.asked && talk.readyState === WebSocket.OPEN) talk.send(JSON.stringify(message));
    });

    function tell(message) { overTalk(message, place(message)); }

    // What of the user's a message moves, or nothing.
    function place(message) {
        switch (message.type) {
            case "mouse": return "dx" in message ? "by" : "at";
            case "wheel": return "wheel";
            case "touch": return message.at[0][1] === 1 ? "finger" : "";       // not one that comes down or goes up
        }
        return "";
    }

    // ── The picture ──
    // js/play_picture.js makes it. A connection that ends while the PC still
    // talks is made again, three times without a picture at most.
    var starts = 0, again = null;
    var most = null;         // what this screen and this browser take at most
    var less = null;         // what this device gets instead, once it could not keep up
    var failed = false;      // it could not keep up with HEVC, so the page stays with H.264
    var noHevc = false;      // this browser does not decode it at all
    var older = false;       // the PC has a PadForge up to 7.1.1, which does not know Custom
    var sent = null;         // what the PC may send here, as it heard it last
    // js/play_sound.js has what this device does to the sound.
    var sound = PlaySound($("picture"), {
        changed: function () { picture.hear(); },
        room: function () { tellRoom({ type: "view" }); }
    });
    // js/play_equalizer.js is the page behind Sound, where that is picked.
    var equalizer = PlayEqualizer(sound);
    var picture = PlayPicture($("picture"), {
        offer: function (sdp, turn) {
            if (!/ H264\/90000/i.test(sdp)) { giveUp("noBrowser"); return; }
            if (heard) owe(true);
            tellRoom({ type: "offer", turn: turn, sdp: sdp });
        },
        slow: function (need) { refit(Object.assign({}, less, need)); },
        // HEVC that the user picked stays for as long as it shows anything.
        recode: function (none) {
            if (!sent || sent.codecs.length < 2 || (!none && byHand("codec") === "hevc")) return false;
            failed = true;
            refit(less);
            return true;
        },
        asks: function () { return view.custom && state === "playing" && !$("menu").hidden; },
        now: showNow,
        way: function (ms) { roundTrip = ms; },
        shapes: sound.shapes,
        surround: sound.surround,
        playing: function () { starts = 0; show(covered ? "held" : "playing"); },
        tap: function () { show("tap"); },
        over: function () {
            if (!heard) return;
            if (starts >= 3) { giveUp("failed"); return; }
            // The PC may be about to say why.
            again = setTimeout(function () { show("lost"); startPicture(); }, 500);
        }
    });
    // A display that goes into HDR or out of it: the PC hears it at once.
    if (PlayPicture.possible && window.matchMedia) window.matchMedia(PlayPicture.BRIGHT).addEventListener("change", function () { tellRoom({ type: "view" }); });

    // Asks the browser what it can show, which may hold the page for a while.
    function learn() {
        if (most || !PlayPicture.possible) return;
        most = PlayPicture.most();
        most.then(function (m) { noHevc = !m.anyHevc; showCustom(); });
    }

    function learnRate() { PlayPicture.refresh.then(function (hz) { draws = hz; showCustom(); }); }

    // A window that went to another display has another screen, and so has a
    // phone that was unfolded. One that is turned says its new sizes one after
    // the other, so they are read once that is over, and the browser's zoom
    // rounds them by a pixel or two.
    var settled = null;
    function seeScreen() {
        clearTimeout(settled);
        settled = setTimeout(function () {
            if (most) most.then(function (m) {
                var here = PlayPicture.screen();
                if (Math.abs(here.width - m.width) + Math.abs(here.height - m.height) < 10) return;
                most = null;
                PlayPicture.measure();
                learnRate();
                learn();
                tellRoom({ type: "view" });
            });
        }, 500);
    }

    // What the PC may send here, in the words of its "stream".
    function room() {
        return most.then(function (m) {
            var here = Object.assign({ width: m.width, height: m.height, rate: m.rate }, less);
            var codec = byHand("codec"), hevc = failed || codec === "h264" ? null : codec === "hevc" ? m.anyHevc : m.hevc;
            var h264 = view.custom ? m.h264 : { codec: "h264", width: m.width, height: m.height };
            here.codecs = (hevc ? [hevc, h264] : [h264]).map(within);
            if (sound.channels() > 2) here.channels = sound.channels();
            return here;
        });
    }

    // A codec with its largest picture. What is picked by hand may go beyond
    // the room and never beyond this, so the less that a slow device gets
    // stands here too. The PC turns the size for a display that is turned. It
    // does not turn one that is to be taken as it is, so that one gets the
    // longer side both ways.
    function within(codec) {
        var to = Object.assign({}, codec);
        if (less && less.width) {
            var longer = Math.max(less.width, less.height), shorter = Math.min(less.width, less.height);
            to.width = Math.min(codec.width, longer);
            to.height = Math.min(codec.height, codec.asIs ? longer : shorter);
        }
        if (less && less.rate) to.rate = less.rate;
        return to;
    }

    // Tells the PC what it may send here, with each offer, and between two of
    // them when it is no longer the same.
    function tellRoom(message) {
        if (most) room().then(function (stream) {
            if (message.type === "view" && (!sent || JSON.stringify(stream) === JSON.stringify(sent))) return;
            message.stream = sent = stream;
            tell(message);
        });
    }

    // The PC sends its picture for that room from now on.
    function refit(to) {
        less = to;
        showNote();
        tellRoom({ type: "view" });
    }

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

    // A PC whose access code was replaced takes nothing more from this page,
    // which looks like a PC that is away: no socket says why it was refused. A
    // request for the page does, and the PC's answer to it names the way in.
    function seeCode() {
        fetch(location.href, { method: "HEAD", cache: "no-store" }).then(function (reply) { if (reply.status === 403) location.reload(); }, function () { });
    }

    // Play and Stop, on the card and in the menu.
    function playOrStop() {
        if (state === "idle" || state === "ended") { ask(); seeCode(); return; }
        if (state === "tap") { show("starting"); picture.tapped(); return; }
        giveUp("left");
    }

    // ── Touch, mouse and keys ──
    // They are the PC's where the user there let this device control it.
    var given = false;
    var listed = location.protocol === "https:";    // the PC has this device in its list, where the user can change that

    function plays() { return state === "playing" && $("menu").hidden; }

    // js/play_input.js reads the fingers on the picture. They touch the PC's
    // screen, or move its pointer as on a laptop's touchpad, and the pad and
    // the picture share the screen.
    var saidWhy = false, notedUntil = 0;
    var input = PlayInput($("stage"), $("picture"), {
        plays: plays,
        fills: function () { return view.fit === "fill"; },
        counts: touches,
        touchpad: function () { return view.touch === "touchpad"; },
        missed: missed,
        vain: vain,
        say: tell
    });

    // js/play_mouse.js reads the mouse. In a game that hides the PC's pointer
    // the browser locks it, and the page says once how to get it back.
    var saidLocked = false, lockedUntil = 0;
    var mouse = PlayMouse($("stage"), {
        plays: plays,
        counts: function () { return given; },
        keeps: forSound,
        place: input.place,
        say: tell,
        locked: function (on) {
            lockedUntil = on && !saidLocked ? Date.now() + NOTE_MS : 0;
            if (lockedUntil) setTimeout(hint, NOTE_MS);
            saidLocked = saidLocked || on;
            hint();
        }
    });

    // js/play_keys.js reads the keys. While the phone's keyboard is open, a
    // row of keys stands on it, the pad is away, and the picture has the rest.
    var rowTop = 0;          // where the row begins on the screen, 0 without one
    var keys = PlayKeys($("typing"), $("keys"), {
        plays: plays,
        counts: function () { return given; },
        say: tell,
        chord: function () { openMenu(true); },
        changed: function (open, top) {
            if (open && !rowTop) hands.letGo();
            rowTop = open ? top : 0;
            document.body.classList.toggle("typing", open);
            // The field holds lines of filler, and a screen reader would read
            // all of them on its way through the page.
            $("typing").setAttribute("aria-hidden", String(!open));
            fit();
            hint();
        }
    });

    // Nothing stays down on the PC, and the mouse is free.
    function letGo() {
        keys.letGo();
        input.letGo();
        mouse.letGo();
    }

    function touches() { return given && view.touch !== "off"; }

    // A thumb that misses a control in a game does not click on the PC.
    function missed(touch, all) {
        if (!padShown()) return forSound();
        var box = $("pad"), x = touch.clientX - box.offsetLeft, y = touch.clientY - box.offsetTop;
        return Date.now() - padLeftAt < AFTER_PAD_MS
            || [].some.call(all, function (t) { return box.contains(t.target); })
            || (box.clientWidth > box.clientHeight && laid.some(function (r) {
                return x > r.x - NEAR_PAD && x < r.x + r.w + NEAR_PAD && y > r.y - NEAR_PAD && y < r.y + r.h + NEAR_PAD;
            }));
    }

    // What a finger does on the picture, or a computer's mouse and keys, or how
    // to let them.
    function aboutTouch() {
        var pc = kept.pc || "the PC";
        if (given) return !TOUCH ? "They work on " + pc + " while the picture plays. " + CHORD + " opens this menu."
            : view.touch === "screen" ? "A tap clicks, a swipe scrolls and a long press is a right click. Two fingers zoom the picture."
            : view.touch === "touchpad" ? "A slide moves the pointer, a tap clicks, and a slide right after a tap drags. Two fingers scroll, or zoom the picture, and a tap with both is a right click."
            : "A finger on the picture does nothing on the PC. Two fingers zoom it.";
        return (TOUCH ? "To use touch here, " : "To use the mouse and the keyboard here, ")
            + (listed ? "turn on Control This PC on PadForge’s Remote Play page on " + pc + "."
                : "open this page again and turn on Let It Control This PC Too on the card that " + pc + " shows.");
    }

    // A tap or a click did nothing. The page says why, once for each time the
    // PC lets it watch or takes the right back.
    function vain() {
        if (given || saidWhy) return;
        saidWhy = true;
        notedUntil = Date.now() + NOTE_MS;
        setTimeout(hint, NOTE_MS);
        hint();
    }

    var FOR_SOUND = PRESS + " the picture for sound";
    var soundPress = null;   // the event of the press that this line got

    // One line over the picture. The sound waits for a press, and with no pad
    // on the screen nothing else asks for one. An attached controller's button
    // does not count on an iPhone.
    function hint() {
        var text = state !== "playing" ? "" : !given && Date.now() < notedUntil ? aboutTouch()
            : Date.now() < lockedUntil ? "The mouse is in the game. " + (document.fullscreenElement ? "Hold Esc to free it."
                : "Esc frees it, and the game gets that Esc too.")
            : !padShown() && picture.quiet() ? FOR_SOUND : "";
        $("note").textContent = text;
        $("note").hidden = !text;
    }

    // The press that the line asks for starts the sound and does nothing on
    // the PC. The next one plays as always, also when the first brought no
    // sound. An iPhone gives none after a slide.
    function forSound() { return !soundPress && $("note").textContent === FOR_SOUND; }

    // ── What is picked ──
    // Custom is the best quality with four values of the user's own. They stay
    // for the next time when another quality is picked.
    var CUSTOM = ["custom", "lines", "frames", "kbit", "codec"];

    // One of the four, and nothing while it is automatic or Custom is not
    // picked.
    function byHand(name) { return view.custom && view[name]; }

    function pick(name, value) {
        var change = {};
        change[name] = value;
        if (name === "quality") change = { quality: value === "custom" ? "best" : value, custom: value === "custom" };
        var same = Object.keys(change).every(function (word) { return view[word] === change[word]; });
        if (!same) {
            Object.assign(view, change);
            Object.assign(heard ? told : pending, change);
            if (heard) tell({ type: "view", view: change });
            keep();
        }
        // A quality that is picked, or picked again, is for the whole screen,
        // and so is a value of Custom's. HEVC that is picked gets another try.
        if (name === "quality" || CUSTOM.indexOf(name) >= 0) {
            if ((name === "quality" || name === "codec") && byHand("codec") === "hevc") failed = false;
            refit(null);
        }
        if (same) return;
        if (name === "sound") picture.sound(value);
        if (name === "touch") input.letGo();
        if (name === "fit" || name === "display") input.whole();
        showView();
    }

    function showView() {
        [].forEach.call(document.querySelectorAll(".seg"), function (seg) {
            var picked = seg.id === "quality" && view.custom ? "custom" : view[seg.id];
            [].forEach.call(seg.querySelectorAll("button"), function (b) {
                b.setAttribute("aria-checked", String(picked === b.getAttribute("data-value")));
            });
        });
        $("quality").classList.toggle("three", older);
        showDisplays();
        ["sound", "playOnOpen"].forEach(function (id) { $(id).setAttribute("aria-checked", String(view[id])); });
        $("pointer").value = view.pointer;
        $("pointerValue").textContent = view.pointer.toFixed(1) + "×";
        $("opacity").value = Math.round(view.padOpacity * 100);
        $("opacityValue").textContent = Math.round(view.padOpacity * 100) + "%";
        $("opacityRow").hidden = view.pad === "none";
        $("pad").style.opacity = view.padOpacity;
        $("touchNote").textContent = aboutTouch();

        var shown = wantedPad();
        choices("padPick", [["standard", "Standard"]].concat((offered || (kept.built ? [kept.built] : [])).map(function (p) {
            return ["custom:" + p.id, p.name];
        }), [["none", "None"]]), view.pad === "none" ? "none" : shown && shown.id ? "custom:" + shown.id : "standard");
        drawPad(shown);
        fit();
        followPad();
        hint();
    }

    // The Display row, and the lists of Custom, which end at the display that
    // plays here.
    function showDisplays() {
        $("displayRow").hidden = displays.length < 2;
        choices("display", [["", "Primary Display"]].concat(displays.map(function (d) {
            return [d.id, "Display " + d.id.replace(/^\D+/, "") + " (" + d.width + " x " + d.height + ")"];
        })), view.display);
        showCustom();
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

    // ── Custom ──
    // Its lists go from the least up, behind "Automatic". The window that
    // shows another PC has the same ones, from PictureChoices.cs. Thousands of
    // bits a second are kept, and the menu says millions.
    var LINES = [240, 360, 480, 540, 720, 800, 900, 1080, 1200, 1440, 1600, 2160, 2880, 4320];
    var FRAMES = [10, 15, 24, 30, 45, 60, 75, 90, 120, 144, 165, 180, 240, 300, 360, 480];
    var KBIT = [200, 300, 500, 750, 1000, 1500, 2000, 3000, 5000, 8000, 10000, 15000, 20000, 30000, 40000, 50000, 60000, 80000,
                100000, 120000, 150000, 200000, 250000, 300000, 400000, 500000, 600000, 800000];
    var NAMED = { 2160: " (4K)", 2880: " (5K)", 4320: " (8K)" };
    var CODEC_NAMES = { "video/H265": "HEVC", "video/H264": "H.264" };      // as the browser names them
    // The list of pictures a second goes this far on a slower screen too. Each
    // new one is on it sooner, and Safari draws 60 on a screen of 120.
    var EVERY_SCREEN = 120;
    var draws = 0;           // how many this screen draws, 0 until that is known

    // The PC's display that plays here: the picked one while it is there, and
    // else the main one.
    function shownDisplay() {
        return displays.filter(function (d) { return d.id === view.display; })[0] || displays.filter(function (d) { return d.main; })[0] || {};
    }

    // Fills one of the lists up to the most, with the most itself and with
    // what is picked. Without a most it is all of them.
    function fill(id, all, most, name) {
        var some = most ? all.filter(function (n) { return n < most; }).concat(most) : all.slice();
        if (view[id] && some.indexOf(view[id]) < 0) some.push(view[id]);
        some.sort(function (x, y) { return x - y; });
        choices(id, [["0", "Automatic"]].concat(some.map(function (n) { return [String(n), name(n)]; })), String(view[id]));
    }

    function showCustom() {
        $("custom").hidden = !view.custom;
        showNote();
        if (!view.custom) { showNow(); return; }
        var shown = shownDisplay(), most = Math.max(draws, EVERY_SCREEN);
        fill("lines", LINES, Math.min(shown.width, shown.height), function (n) { return n + "p" + (NAMED[n] || ""); });
        fill("frames", FRAMES, Math.min(shown.rate || most, most), String);
        fill("kbit", KBIT, 0, function (n) { return String(n / 1000); });
        // One that this browser cannot show is in the list only when it was picked before.
        choices("codec", [["", "Automatic"]].concat(noHevc && view.codec !== "hevc" ? [] : [["hevc", "HEVC"]], [["h264", "H.264"]]), view.codec);
    }

    // Under the qualities: that the PC sends less than was picked, or what
    // Custom's lists do.
    function showNote() {
        $("qualityNote").hidden = !less && !view.custom;
        $("qualityNote").textContent = less ? "This device could not keep up, so the PC sends it less. Pick a quality to try the full picture again."
            : "Automatic leaves the choice to PadForge. More than the network or this device can handle makes the picture stutter.";
    }

    // Under the lists: what arrives, as js/play_picture.js measures it, or
    // nothing.
    function showNow(what) {
        var codec = what && CODEC_NAMES[what.codec];
        $("now").textContent = !what ? "" : "Now: " + [what.width + " x " + what.height, what.fps + " fps", codec === "HEVC" && inHdr() ? "HEVC HDR" : codec,
            (what.mbit < 9.95 ? what.mbit.toFixed(1) : Math.round(what.mbit)) + " Mbit/s"].filter(Boolean).join(", ");
    }

    // Whether the picture on the screen is in HDR. The browser's report does
    // not tell: 8 bits come over the kind of HEVC for 10 bits as well, which it
    // names profile-id=2 (PlayPicture.deep), and the PC may go from one to the
    // other at any key frame. The picture itself knows its colors.
    function inHdr() {
        var shown = null;
        try { shown = new VideoFrame($("picture")); return shown.colorSpace.transfer === "pq"; }
        catch (e) { return false; }      // an older browser, or there is no picture yet
        finally { if (shown) shown.close(); }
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
    var model = null, drawn = [], drawnAs = "", laid = [];
    var away = false;        // the user put the pad away
    var aside = false;       // an attached controller plays in its place
    var padLeftAt = 0;

    function padShown() { return !!model && !away && !aside && !rowTop; }

    // The drawn pad leaves the screen or comes back.
    function movePad(isAway, isAside) {
        if (isAway === away && isAside === aside) return;
        if (isAway) hands.letGo();
        away = isAway;
        aside = isAside;
        $("pad").classList.toggle("away", away);
        $("pad").classList.toggle("aside", aside);
        fit();
        followPad();
        hint();
    }

    function togglePad() { movePad(padShown(), false); }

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
    }

    // Puts the pad, the picture and the bar where they go on the screen as it
    // is.
    function fit() {
        var box = $("pad"), stage = $("stage").style;
        var w = box.clientWidth, h = rowTop ? rowTop - box.offsetTop : box.clientHeight;
        var at = padShown() ? PadFit.place(model, w, h, model.id ? 0 : MOST_UNIT) : null;
        var top = h;
        laid = at ? at.rects : [];
        if (at) drawn.forEach(function (el, i) {
            var r = at.rects[i];
            if (!r) return;
            PadWidgets.setBox(el, model.widgets[i], r);
            top = Math.min(top, r.y);
        });
        // Held upright, the picture takes what is above the pad. A picture
        // of a wide screen always has room for all of it. The note stands on
        // the picture then, clear of the sticks, as it does above the keys.
        var above = !!at && h > w, high = Math.max(w * 9 / 16, top - 8);
        stage.top = above ? box.offsetTop + "px" : "0";
        stage.height = above ? high + "px" : rowTop ? rowTop + "px" : "100%";
        $("note").classList.toggle("above", above || !!rowTop);
        $("note").style.top = above ? box.offsetTop + high - 8 + "px" : rowTop ? rowTop - 8 + "px" : "";
        input.fit();
        placeBar(w, h);
    }

    var barOver = false;     // the bar lies over the picture's edge

    // The bar has the pad's button, the keyboard's and the way into the menu.
    // With the pad on the screen it is at the bottom's middle, where no thumb
    // rests. Held upright there is room for one button between the sticks, and
    // the menu has the others. Without the pad it keeps off the middle of the
    // picture's lower edge, where the PC has its Start button: under the
    // picture, beside it, or at the right edge.
    function placeBar(across, down) {
        var box = $("pad"), stage = $("stage"), bar = $("bar"), shown = padShown();
        $("padRow").hidden = !model;
        $("padAway").textContent = shown ? "Hide Pad" : "Show Pad";
        $("padButton").hidden = !model || !!rowTop || (shown && down > across);
        $("padButton").setAttribute("aria-pressed", String(shown));
        $("keyButton").hidden = !given || (shown && down > across);
        $("keyButton").setAttribute("aria-pressed", String(!!rowTop));
        $("keysOpen").hidden = !given;
        var count = ["padButton", "keyButton", "menuButton"].filter(function (id) { return !$(id).hidden; }).length, at, column = false;
        barOver = false;
        if (shown) at = freePlace(across, down, count * BAR_BUTTON[0], BAR_BUTTON[1]);
        else {
            var room = input.room(), tall = count * BAR_BUTTON[1];
            // The pad's box has nothing of what a notch and a phone's bottom line take.
            var beside = room.beside - (stage.clientWidth - box.offsetLeft - across), under = room.under - (stage.clientHeight - box.offsetTop - down);
            column = under < BAR_BUTTON[1];
            barOver = column && beside < BAR_BUTTON[0];
            at = !column ? [(across - count * BAR_BUTTON[0]) / 2, down - BAR_BUTTON[1]]
                : barOver ? [across - BAR_BUTTON[0], (down - tall) / 2]
                : [across - (beside + BAR_BUTTON[0]) / 2, stage.clientHeight - box.offsetTop - CORNER - tall];
        }
        bar.classList.toggle("column", column);
        bar.style.left = box.offsetLeft + at[0] + "px";
        bar.style.top = box.offsetTop + at[1] + "px";
        showBar();
    }

    // Over a picture in full screen the bar would lie on the scroll bar of a
    // window there. A finger zooms such a place free and a mouse cannot, so it
    // has the whole picture. Esc brings the bar back, and the chord the menu.
    function showBar() {
        $("bar").hidden = !$("menu").hidden || (barOver && !TOUCH && !rowTop && given && state === "playing" && !!document.fullscreenElement);
    }

    // The place at the bottom's middle for something of that size, or the
    // nearest one along the bottom's edge or the top's that no control has.
    function freePlace(across, down, w, h) {
        var low = down - h, middle = (across - w) / 2;
        // A stick and a button are round at their ends, so their corners are
        // free.
        var free = function (x, y) {
            return laid.every(function (r, i) {
                var kind = model.widgets[i].kind, round = kind === "stick" || kind === "button" ? Math.min(r.w, r.h) / 2 : 0;
                var across = Math.max(r.x + round - x - w, x - r.x - r.w + round);
                var down = Math.max(r.y + round - y - h, y - r.y - r.h + round);
                return Math.max(across, down) >= round || (across > 0 && down > 0 && across * across + down * down >= round * round);
            });
        };
        for (var off = 0; off <= middle; off += 8) {
            var to = [[middle + off, low], [middle - off, low], [middle + off, 0], [middle - off, 0]].filter(function (p) { return free(p[0], p[1]); })[0];
            if (to) return to;
        }
        return [middle, low];
    }

    // ── The pad's line to the PC ──
    // held is the last message for each control, so a line that comes back
    // can say all of it again. The PC lets go of everything when a pad falls
    // silent, and asks for it with "resync". A page that shows no pad and has
    // no controller has nothing to play with, so it has no line and is no
    // controller on the PC. A phone keeps the line of a pad it put away for a
    // while. A computer starts without its pad and has the line once it is
    // shown.
    var pad = { id: "", wanted: false, ws: null, tries: 0, retry: null, watch: null, heardAt: 0 };
    var held = {};

    function padLive() { return !!pad.ws && pad.ws.readyState === WebSocket.OPEN; }

    var overPad = paced(function (message) { if (padLive()) pad.ws.send(JSON.stringify(message)); });

    // Out of its rest: a stick, a trigger, or a finger on the pad's touchpad.
    function out(message) { return message.type === "touchpad" ? message.down : message.kind === "axis" && message.value !== 0 && message.value !== 32767; }

    // One that leaves its rest or gets back to it goes at once, or a short tap
    // on a trigger could get lost. A thumb on the D-pad gives the same direction
    // with each of its small moves. What a button or the D-pad holds already is
    // not said again, so nothing else has to wait behind it.
    function put(message) {
        var control = message.type === "touchpad" ? "finger" + message.finger : message.kind + message.code, before = held[control];
        if (before && (message.kind === "button" || message.kind === "pov") && message.value === before.value) return;
        held[control] = message;
        overPad(message, before && out(before) && out(message) ? control : "");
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
        var wanted = !!(attached() || (model && (TOUCH || !away)));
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
    var ctl = { index: -1, id: "", mode: "", pulls: {}, low: 0, look: null, last: null, rest: null, loop: 0 };
    var TRIGGERS = [2, 5];                 // the pad's axes that rest at the low end
    var LOOK_MS = 4;

    function controllers() {
        try { return navigator.getGamepads ? [].slice.call(navigator.getGamepads()) : []; } catch (e) { return []; }
    }

    function attached() {
        var gp = ctl.index < 0 ? null : controllers()[ctl.index];
        return gp && gp.connected && gp.id === ctl.id ? gp : null;
    }

    // What the controller holds. No browser says what a raw controller's axes
    // are, and a stick with a trigger's number would hold the pad's trigger
    // half pulled. So the first value of such an axis decides, once, and only
    // one at the low end is a trigger and is sent. In Firefox an axis is
    // exactly 0 until it moves, a trigger too, so that decides nothing.
    function read(gp) {
        var now = GamepadMap.translate(gp, ctl.mode);
        if (ctl.mode === "raw") {
            judge(gp);
            TRIGGERS.forEach(function (axis) { if (!ctl.pulls[axis]) delete now.axes[axis]; });
        }
        return now;
    }

    function judge(gp) {
        TRIGGERS.forEach(function (axis) {
            var at = gp.axes[axis];
            if (at && !(axis in ctl.pulls)) ctl.pulls[axis] = at < ctl.low;
        });
    }

    // By the next picture a quick first move is too far on its way to tell a
    // trigger from a stick, so an axis that has not moved is looked at more
    // often.
    function look() {
        clearTimeout(ctl.look);
        var gp = document.hidden || ctl.mode !== "raw" ? null : attached();
        if (!gp) return;
        judge(gp);
        if (TRIGGERS.some(function (axis) { return gp.axes[axis] === 0 && !(axis in ctl.pulls); })) ctl.look = setTimeout(look, LOOK_MS);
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
            ctl.pulls = {};
            // Where an axis has not moved yet, the first value of a trigger is
            // one on its way up.
            ctl.low = TRIGGERS.some(function (axis) { return gp.axes[axis] === 0; }) ? -0.5 : -0.875;
            ctl.last = read(gp);
            ctl.rest = GamepadMap.neutralFor(ctl.mode, gp.buttons.length, gp.axes.length);
            // The rest of a raw controller's axes is where they are now, and
            // a trigger's is the low end.
            if (ctl.mode === "raw") {
                ctl.rest.axes = Object.assign({}, ctl.last.axes);
                TRIGGERS.forEach(function (axis) { ctl.rest.axes[axis] = 0; });
            }
            if (!ctl.loop) ctl.loop = requestAnimationFrame(readController);
        } else movePad(away, false);
        look();
        sayCaps();
        followPad();
    }

    function readController() {
        ctl.loop = 0;
        var gp = attached();
        if (!gp) { findController(); return; }
        ctl.loop = requestAnimationFrame(readController);
        if (follow(read(gp))) {
            movePad(away, true);
            picture.tapped(true);
            hint();
        }
    }

    // Sends what changed since the last read. True when a button did. An axis
    // that was not sent yet is a trigger's, which the PC has at 0.
    function follow(now) {
        var before = ctl.last, pressed = false, k;
        for (k in now.buttons) if (now.buttons[k] !== before.buttons[k]) {
            put({ type: "input", kind: "button", code: +k, value: now.buttons[k] });
            pressed = true;
        }
        for (k in now.axes) if (now.axes[k] !== (before.axes[k] || 0))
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
    // home page, and the phone's model where the browser gives it. An iPad
    // says that it is a Mac, and so does an iPhone that asks for desktop
    // websites. The iPhone has the longer screen (answer.html reads it alike).
    function deviceName() {
        var ua = navigator.userAgent || "", person = "";
        try { person = localStorage.getItem(VIEWER) || ""; } catch (e) { }
        var mac = /Macintosh/.test(ua), apple = mac && navigator.maxTouchPoints > 1;
        var tall = apple && Math.max(screen.width, screen.height) > 1.6 * Math.min(screen.width, screen.height);
        var guess = /iPhone/.test(ua) || tall ? "iPhone" : /iPad/.test(ua) || apple ? "iPad"
            : /Android/.test(ua) ? (/Mobile/.test(ua) ? "Android phone" : "Android tablet") : /Windows/.test(ua) ? "Windows PC" : mac ? "Mac" : "";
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
        if (open) letGo(); else { showNow(); equalizer.close(); }
        showBar();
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
        $("padButton").addEventListener("click", togglePad);
        $("keyButton").addEventListener("click", keys.toggle);
        $("keysOpen").addEventListener("click", function () { openMenu(false); keys.toggle(); });
        // The browser makes no click of a touch that js/play_input.js took.
        $("stage").addEventListener("click", function (e) { if (state === "playing" && e !== soundPress) vain(); });
        $("padAway").addEventListener("click", function () { openMenu(false); togglePad(); });
        $("scrim").addEventListener("click", function () { openMenu(false); });
        document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !$("menu").hidden) openMenu(false); });
        [].forEach.call(document.querySelectorAll(".seg"), function (seg) {
            seg.addEventListener("click", function (e) {
                var value = e.target.getAttribute("data-value");
                if (value) pick(seg.id, value);
            });
            // A screen reader calls them radio buttons, and the arrow keys go
            // through those.
            seg.addEventListener("keydown", function (e) {
                var way = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
                if (!way || e.altKey || e.ctrlKey || e.metaKey) return;
                var all = [].filter.call(seg.querySelectorAll("button"), function (b) { return !older || b.getAttribute("data-value") !== "custom"; });
                var to = all[(all.indexOf(e.target) + way + all.length) % all.length];
                e.preventDefault();
                to.focus();
                pick(seg.id, to.getAttribute("data-value"));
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
        // With None picked there is no pad left that would open its line.
        $("padPick").addEventListener("change", function () { pick("pad", this.value); movePad(false, false); });
        $("display").addEventListener("change", function () { pick("display", this.value); });
        ["lines", "frames", "kbit"].forEach(function (id) { $(id).addEventListener("change", function () { pick(id, Number(this.value)); }); });
        $("codec").addEventListener("change", function () { pick("codec", this.value); });
        learnRate();

        ["touchend", "click", "keydown"].forEach(function (kind) {
            document.addEventListener(kind, function (e) {
                if (kind !== "keydown" && forSound()) soundPress = e;
                if (state !== "tap") picture.tapped();
                sound.tapped();
                hint();
            }, true);
        });
        window.addEventListener("resize", fit);
        window.addEventListener("resize", seeScreen);
        window.addEventListener("orientationchange", fit);
        document.addEventListener("fullscreenchange", function () {
            keys.lock();
            showBar();
        });
        $("picture").addEventListener("resize", fit);
        // A touch brings the pad back, unless it is one for the PC. The bar's
        // button brings it back then.
        document.addEventListener("touchstart", function () { if (state !== "playing" || !touches()) movePad(away, false); }, { passive: true });
        ["touchend", "touchcancel"].forEach(function (kind) { $("pad").addEventListener(kind, function () { padLeftAt = Date.now(); }); });
        window.addEventListener("blur", letGo);
        window.addEventListener("gamepadconnected", findController);
        window.addEventListener("gamepaddisconnected", findController);
        document.addEventListener("visibilitychange", function () {
            if (document.hidden) letGo();
            tell({ type: "rest", on: document.hidden });
            owe(owed);
            look();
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
            // Its two minutes start now, and so do the PC's seconds to answer:
            // nothing was tried while it was hidden.
            if (!talk && state === "asking") ask();
            else if (!talk && state === "lost") { droppedAt = 0; dial(); }
            stayAwake();
        });

        // A computer has a mouse and keys, and they need the picture free.
        if (!TOUCH) {
            $("touchName").textContent = "Mouse and Keyboard";
            $("touch").hidden = true;
            movePad(true, false);
        }
        showView();
        // A phone the user allowed before has its pad before it asks.
        if (kept.pad) openPad(kept.pad);
        findController();
        if (view.playOnOpen) ask(); else show("idle");
    }

    document.addEventListener("DOMContentLoaded", start);
})();
