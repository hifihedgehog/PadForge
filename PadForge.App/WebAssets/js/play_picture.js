// The picture and the sound on Remote Play's page: one WebRTC connection that
// only receives. js/play_client.js carries the offer to the PC and the answer
// back, on the socket it already has.
//
//   var picture = PlayPicture(video, {
//       offer:   function (sdp, turn) {},   // for the PC, whose answer carries the same turn
//       playing: function () {},            // a picture is on the screen
//       tap:     function () {},            // this browser plays nothing before a tap
//       slow:    function (less) {},        // this device cannot keep up: the width and height or the fps it needs instead
//       over:    function () {}             // the connection ended, and not by stop() or hold()
//   });
//
// The video element stays the same for the page's life. A phone that has let
// it play with sound once lets it do so again.
var PlayPicture = function (video, on) {
    "use strict";
    var pc = null, last = null, turn = 0, wanted = false, tapped = false, drawn = false;
    var STEPS = [1440, 1080, 720, 540];              // the lines of a picture that a slow device gets instead
    var looking = 0, before = null, slow = 0;        // seconds in a row in which this device was too slow

    function start() {
        hold();
        var mine, my = ++turn;
        try { mine = new RTCPeerConnection({ bundlePolicy: "max-bundle", rtcpMuxPolicy: "require" }); } catch (e) { on.over(); return; }
        pc = mine;
        mine.addTransceiver("video", { direction: "recvonly" });
        mine.addTransceiver("audio", { direction: "recvonly" });
        mine.ontrack = function (e) {
            // The PC puts both tracks in one stream, so the browser keeps the sound with the picture.
            if (pc !== mine || video.srcObject === e.streams[0]) return;
            video.srcObject = e.streams[0];
            if (last) last.close();
            last = null;
            drawn = false;
            video.requestVideoFrameCallback(function () { if (pc === mine) { drawn = true; ready(); } });
            play();
            before = null;
            slow = -3;
            looking = setInterval(look, 1000);
        };
        mine.onconnectionstatechange = function () { if (mine.connectionState === "failed") over(mine); };
        mine.createOffer().then(function (offer) {
            // A browser plays one channel of the sound unless its own offer asks for two.
            offer.sdp = offer.sdp.replace(/(a=fmtp:\d+ [^\r\n]*useinbandfec=1)/, "$1;stereo=1");
            return mine.setLocalDescription(offer);
        }).then(function () { if (pc === mine) on.offer(mine.localDescription.sdp, my); }).catch(function () { over(mine); });
    }

    function answer(sdp, to) {
        var mine = pc;
        if (!mine || to !== turn) return;
        mine.setRemoteDescription({ type: "answer", sdp: sdp }).then(function () {
            // The PC's goodbye arrives here at once. connectionState says it some seconds later.
            var line = mine.getReceivers()[0].transport;
            if (line) line.onstatechange = function () { if (line.state === "closed" || line.state === "failed") over(mine); };
        }).catch(function () { over(mine); });
    }

    function over(which) {
        if (pc !== which) return;
        hold();
        on.over();
    }

    // A decoder that is too slow takes fewer pictures than arrive. The others wait, so the picture comes late, until the
    // browser drops them. Three seconds of that in a row, and the device gets 60 pictures a second at most, or smaller
    // ones. A new size has three seconds to start. A still screen sends few pictures, so it says nothing, and what the
    // network loses is not this device's fault. The PC sees that and sends less by itself.
    function look() {
        var mine = pc;
        mine.getReceivers()[0].getStats().then(function (report) {
            var was = before, now = null;
            report.forEach(function (entry) { if (entry.type === "inbound-rtp") now = entry; });
            if (pc !== mine) return;
            before = now;
            if (!was || !now) return;
            var came = now.framesReceived - was.framesReceived, shown = now.framesDecoded - was.framesDecoded;
            var lost = now.nackCount !== was.nackCount || now.packetsLost !== was.packetsLost;
            slow = came > 20 && shown < 0.95 * came && !lost ? slow + 1 : 0;
            if (slow < 3) return;
            slow = -3;
            if (came * 1000 / (now.timestamp - was.timestamp) > 75) { on.slow({ fps: 60 }); return; }
            var w = video.videoWidth, h = video.videoHeight, low = Math.min(w, h);
            var lines = STEPS.filter(function (s) { return s < low; })[0];
            if (lines) on.slow({ width: Math.round(w * lines / low), height: Math.round(h * lines / low) });
        }).catch(function () { });
    }

    // Leaves the connection, and its last picture on the screen until the next one's first. A closed one shows black.
    function hold() {
        clearInterval(looking);
        if (last && pc) pc.close(); else last = pc || last;
        pc = null;
    }

    function stop() {
        hold();
        if (last) last.close();
        last = null;
    }

    // Without a tap a browser plays a picture without sound only, and a phone that saves power plays nothing.
    function play() {
        video.muted = !(wanted && tapped);
        video.play().then(ready, function (e) {
            if (e.name !== "NotAllowedError" || !pc) return;
            if (video.muted) { on.tap(); return; }
            tapped = false;
            play();
        });
    }

    // A browser may draw the first picture of a video it does not let play.
    function ready() { if (pc && drawn && !video.paused) on.playing(); }

    return {
        start: start,
        answer: answer,
        hold: hold,
        stop: stop,
        /// Whether the sound is wanted, as the menu has it.
        sound: function (yes) {
            wanted = yes;
            if (tapped) video.muted = !wanted;
        },
        /// Call it from the handler of every touchend, click and keydown, which a browser takes for the user's word, and
        /// with true after an attached controller's button. Chromium takes that too, Safari does not.
        tapped: function (button) {
            if (tapped && !video.paused) return;
            if (button && !(navigator.userActivation && navigator.userActivation.isActive)) return;
            tapped = true;
            if (pc && video.srcObject) play();
        },
        /// Whether the sound waits for a touch.
        quiet: function () { return !!pc && wanted && !tapped; },
        /// The page is seen again. A phone pauses what was playing when it is left.
        seen: function () { if (pc && video.srcObject && video.paused) play(); }
    };
};

/// Whether this browser has what the picture needs. An iPhone in Lockdown Mode has not.
PlayPicture.possible = typeof RTCPeerConnection === "function" && "requestVideoFrameCallback" in HTMLVideoElement.prototype;

/// A browser that has just started may take a second to make its first connection, and does nothing else meanwhile:
/// 0.96 s in Edge 159, and 2 ms from then on. Called once the PC is asked, this has it pass before the PC answers.
PlayPicture.warm = function () {
    if (PlayPicture.possible) setTimeout(function () { try { new RTCPeerConnection().close(); } catch (e) { } }, 0);
};

/// What this screen shows at most: its own pixels, held sideways, and 60 or 120 pictures a second. A promise.
PlayPicture.most = function () {
    var ratio = window.devicePixelRatio || 1, a = Math.round(screen.width * ratio), b = Math.round(screen.height * ratio);
    var most = { width: Math.max(a, b), height: Math.min(a, b), fps: 60 };
    // The middle one of ten steps, so a hitch while the page loads does not count.
    var refresh = new Promise(function (done) {
        var before = 0, steps = [];
        (function step(now) {
            if (now && before) steps.push(now - before);
            before = now;
            if (steps.length < 10) requestAnimationFrame(step); else done(1000 / steps.sort(function (x, y) { return x - y; })[5]);
        })();
    });
    // A page nobody sees draws nothing, so the steps may never come.
    var late = new Promise(function (done) { setTimeout(function () { done(60); }, 400); });
    return Promise.race([refresh, late]).then(function (hz) {
        if (hz < 100 || !navigator.mediaCapabilities) return most;
        var type = "video/H264;level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f";
        return navigator.mediaCapabilities.decodingInfo({ type: "webrtc", video: {
            contentType: type, width: Math.min(most.width, 1920), height: Math.min(most.height, 1080), framerate: 120, bitrate: 2e7 } })
            .then(function (can) { if (can.smooth && can.powerEfficient) most.fps = 120; return most; }, function () { return most; });
    });
};
