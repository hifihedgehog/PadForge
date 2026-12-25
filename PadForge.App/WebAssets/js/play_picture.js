// The picture and the sound on Remote Play's page: one WebRTC connection that
// only receives. js/play_client.js carries the offer to the PC and the answer
// back, on the socket it already has.
//
//   var picture = PlayPicture(video, {
//       offer:   function (sdp, turn) {},   // for the PC, whose answer carries the same turn
//       playing: function () {},            // a picture is on the screen
//       tap:     function () {},            // this browser plays nothing before a tap
//       slow:    function (less) {},        // this device cannot keep up: the width and height or the rate it needs instead
//       recode:  function () {},            // it cannot keep up, or shows nothing: true when the PC sends H.264 in place of HEVC now
//       over:    function () {}             // the connection ended, and not by stop() or hold()
//   });
//
// The video element stays the same for the page's life. A phone that has let
// it play with sound once lets it do so again.
var PlayPicture = function (video, on) {
    "use strict";
    var pc = null, last = null, turn = 0, wanted = false, tapped = false, drawn = false;
    var STEPS = [1440, 1080, 720, 540];              // the lines of a picture that a slow device gets instead
    var looking = 0, before = null;
    var slow = 0, blind = 0;                         // seconds in which this device was too slow, or showed nothing of what came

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
            before = { framesReceived: 0, framesDecoded: 0, nackCount: 0, packetsLost: 0 };
            slow = -4;
            blind = 0;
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
    // browser drops them. Three seconds of that in a row, and the device gets H.264 in place of HEVC, which a phone may
    // decode on its processor. After that it gets 60 pictures a second at most, and then smaller ones. Each has three
    // seconds to start. A still screen sends few pictures, so it says nothing, and what the network loses is not this
    // device's fault. The PC sees that and sends less by itself.
    //
    // A browser may also say that it decodes HEVC and show nothing of it. It asks for one key frame after another. A
    // picture counts as received once it is whole and has those it builds on, so losses have no part in that, and the
    // three seconds may have still ones in between.
    function look() {
        var mine = pc;
        mine.getReceivers()[0].getStats().then(function (report) {
            var was = before, now = null;
            report.forEach(function (entry) { if (entry.type === "inbound-rtp") now = entry; });
            if (pc !== mine || !now) return;
            before = now;
            var came = now.framesReceived - was.framesReceived, shown = now.framesDecoded - was.framesDecoded;
            var lost = now.nackCount !== was.nackCount || now.packetsLost !== was.packetsLost;
            blind = shown ? 0 : came ? blind + 1 : blind;
            if (blind === 3 && on.recode()) { slow = -3; return; }
            slow = came > 20 && shown < 0.95 * came && !lost ? slow + 1 : 0;
            if (slow < 3) return;
            slow = -3;
            var codec = report.get(now.codecId);
            if (!(codec && codec.mimeType === "video/H264") && on.recode()) return;
            if (came * 1000 / (now.timestamp - was.timestamp) > 75) { on.slow({ rate: 60 }); return; }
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

/// How many pictures a second this screen draws: the middle one of ten steps, so a hitch while the page loads does not
/// count. A page nobody sees draws nothing, so the steps may never come. A promise.
PlayPicture.refresh = new Promise(function (done) {
    var before = 0, steps = [];
    (function step(now) {
        if (now && before) steps.push(now - before);
        before = now;
        if (steps.length < 10) requestAnimationFrame(step); else done(1000 / steps.sort(function (x, y) { return x - y; })[5]);
    })();
    setTimeout(function () { done(60); }, 400);
});

/// The most the PC may send: this screen's own pixels, held sideways, 60 or 120 pictures a second, and the codecs, the
/// better one first, each with its largest picture. A promise.
///
/// Call it once the PC is asked. A browser that has just started does nothing else while it makes its first connection,
/// 0.96 s in Edge 159 and 2 ms from then on, and Chromium waits up to three seconds for its graphics process to say what
/// it decodes. All of that then passes before the PC answers.
PlayPicture.most = function () {
    var ratio = window.devicePixelRatio || 1, a = Math.round(screen.width * ratio), b = Math.round(screen.height * ratio);
    var most = { width: Math.max(a, b), height: Math.min(a, b), rate: 60 };
    function codec(name, size) { return { codec: name, width: size.width, height: size.height }; }
    most.codecs = [codec("h264", most)];
    var soon = new Promise(function (go) {
        setTimeout(function () {
            try { new RTCPeerConnection().close(); } catch (e) { }
            go(most);
        }, 0);
    });
    if (!navigator.mediaCapabilities) return soon;
    // Whether the graphics card decodes such pictures. The answer can be wrong: Chromium on Android says yes to HEVC for
    // the phone's processor too, and Safari says yes to every size. look() sees how it goes.
    function easy(type, size, rate) {
        return soon.then(function () {
            return navigator.mediaCapabilities.decodingInfo({ type: "webrtc", video: {
                contentType: type, width: size.width, height: size.height, framerate: rate, bitrate: 2e7 } });
        }).then(function (can) { return can.smooth && can.powerEfficient; }, function () { return false; });
    }
    // HEVC where that size is easy sideways. The PC sends an upright display upright, and a decoder may take a size
    // sideways and not upright. Chromium asks the driver about both. asIs tells the PC, which then sends no picture that
    // is higher than that size.
    function hevcAt(size) {
        return Promise.all([easy("video/H265", size, 60), easy("video/H265", { width: size.height, height: size.width }, 60)]).then(function (can) {
            var hevc = can[0] ? codec("hevc", size) : null;
            if (hevc && !can[1]) hevc.asIs = true;
            return hevc;
        });
    }
    function upTo(width, height) { return { width: Math.min(most.width, width), height: Math.min(most.height, height) }; }
    // Many cards end at 4096 by 2160 in HEVC, and some phones at 1920 by 1088, which is less than their screen has.
    var sizes = [most, upTo(4096, 2160), upTo(1920, 1080)];
    var fast = PlayPicture.refresh.then(function (hz) {
        return hz >= 100 && easy("video/H264;level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", upTo(1920, 1080), 120);
    });
    return Promise.all([fast].concat(sizes.map(hevcAt))).then(function (can) {
        var hevc = can.slice(1).filter(Boolean)[0];
        if (hevc) most.codecs.unshift(hevc);
        if (can[0]) most.rate = 120;
        return most;
    });
};
