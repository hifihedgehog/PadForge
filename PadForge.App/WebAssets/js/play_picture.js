// The picture and the sound on Remote Play's page: one WebRTC connection that
// only receives. js/play_client.js carries the offer to the PC and the answer
// back, on the socket it already has.
//
//   var picture = PlayPicture(video, {
//       offer:   function (sdp, turn) {},   // for the PC, whose answer carries the same turn
//       playing: function () {},            // a picture is on the screen
//       tap:     function () {},            // this browser plays nothing before a tap
//       slow:    function (less) {},        // this device cannot keep up: the width and height or the rate it needs instead
//       recode:  function (none) {},        // it cannot keep up, or with true shows nothing: true when the PC sends H.264 in place of HEVC now
//       asks:    function () {},            // whether somebody reads what arrives
//       now:     function (what) {},        // that, over the last second: width, height, fps, mbit, and the codec as the browser names it. Null when nothing arrived
//       way:     function (ms) {},          // the round trip to the PC, each second, in browsers that measure it
//       shapes:  function (stream) {},      // the sound of this stream is to be heard, or with null none: true when that happens without the video element
//       surround: function (sdp) {},        // this offer with 5.1 and 7.1 in it, or null where there is none. With null: the browser refused it
//       over:    function () {}             // the connection ended, and not by stop() or hold()
//   });
//
// The video element stays the same for the page's life. A phone that has let
// it play with sound once lets it do so again.
var PlayPicture = function (video, on) {
    "use strict";
    var pc = null, last = null, turn = 0, wanted = false, tapped = false, drawn = false;
    var STEPS = [2880, 2160, 1440, 1080, 720, 540];  // the lines of a picture that a slow device gets instead
    var looking = 0, before = null;
    var slow = 0, blind = 0;                         // seconds in which this device was too slow, or showed nothing of what came

    function start() {
        hold();
        var mine, my = ++turn;
        try { mine = new RTCPeerConnection({ bundlePolicy: "max-bundle", rtcpMuxPolicy: "require" }); } catch (e) { on.over(); return; }
        pc = mine;
        var seen = mine.addTransceiver("video", { direction: "recvonly" }), deep = PlayPicture.deep();
        // The PC answers with the first kind of HEVC in the offer. A decoder for 10 bits takes 8 as well, so on this
        // connection the picture goes into HDR and out of it at any key frame.
        if (deep) try { seen.setCodecPreferences(deep); } catch (e) { }
        mine.addTransceiver("audio", { direction: "recvonly" });
        mine.ontrack = function (e) {
            // The PC puts both tracks in one stream, so the browser keeps the sound with the picture.
            if (pc !== mine) return;
            if (video.srcObject === e.streams[0]) { hear(); return; }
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
            var more = on.surround(offer.sdp);
            if (!more) return mine.setLocalDescription(offer);
            // A connection whose description was refused takes no other (libwebrtc's sdp_offer_answer.cc), so a new one follows.
            return mine.setLocalDescription({ type: "offer", sdp: more }).catch(function () { on.surround(null); if (pc === mine) start(); });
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
    // browser drops them. Three seconds of that in a row, and the device gets 120 pictures a second at most where more
    // came. After that it gets H.264 in place of HEVC, which a phone may decode on its processor, then 60 pictures a
    // second, and then smaller ones. Each has three seconds to start. A still screen sends few pictures, so it says
    // nothing, and what the network loses is not this device's fault. The PC sees that and sends less by itself.
    //
    // A browser may also say that it decodes HEVC and show nothing of it. It asks for one key frame after another. A
    // picture counts as received once it is whole and has those it builds on, so losses have no part in that, and the
    // three seconds may have still ones in between.
    //
    // The first look has nothing to measure from, so what arrives is told from the second one on.
    function look() {
        var mine = pc;
        mine.getReceivers()[0].getStats().then(function (report) {
            var was = before, now = null, way = null;
            report.forEach(function (entry) {
                if (entry.type === "inbound-rtp") now = entry;
                // Firefox tells of every way that it tried. The transport names the one in use, and a Firefox that does
                // not tell of its transport marks that one.
                if (entry.type === "transport") way = report.get(entry.selectedCandidatePairId) || way;
                else if (entry.selected) way = way || entry;
            });
            if (pc !== mine || !now) return;
            if (way && way.currentRoundTripTime) on.way(1000 * way.currentRoundTripTime);
            before = now;
            var came = now.framesReceived - was.framesReceived, shown = now.framesDecoded - was.framesDecoded;
            var lost = now.nackCount !== was.nackCount || now.packetsLost !== was.packetsLost;
            var time = now.timestamp - was.timestamp, often = came * 1000 / time, codec = (report.get(now.codecId) || {}).mimeType;
            if (time > 0 && on.asks()) on.now(came ? { width: now.frameWidth || video.videoWidth, height: now.frameHeight || video.videoHeight,
                fps: Math.round(often), codec: codec, mbit: (bytes(now) - bytes(was)) / time / 125 } : null);
            blind = shown ? 0 : came ? blind + 1 : blind;
            if (blind === 3 && on.recode(true)) { slow = -3; return; }
            slow = came > 20 && shown < 0.95 * came && !lost ? slow + 1 : 0;
            if (slow < 3) return;
            slow = -3;
            if (often > 130) { on.slow({ rate: 120 }); return; }
            if (codec !== "video/H264" && on.recode()) return;
            if (often > 75) { on.slow({ rate: 60 }); return; }
            var w = video.videoWidth, h = video.videoHeight, low = Math.min(w, h);
            var lines = STEPS.filter(function (s) { return s < low; })[0];
            if (lines) on.slow({ width: Math.round(w * lines / low), height: Math.round(h * lines / low) });
        }).catch(function () { });
    }

    function bytes(entry) { return entry.bytesReceived + (entry.headerBytesReceived || 0); }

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
        on.shapes(null);
    }

    // The sound comes from the element, unless it is heard another way.
    function hear() {
        var loud = wanted && tapped, shaped = on.shapes(loud && (pc || last) ? video.srcObject : null);
        video.muted = !loud || shaped;
    }

    // Without a tap a browser plays a picture without sound only, and a phone that saves power plays nothing.
    function play() {
        hear();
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
            hear();
        },
        /// Call it when shapes() has another answer.
        hear: hear,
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
        seen: function () { if (pc && video.srcObject && video.paused) play(); else hear(); }
    };
};

/// Whether this browser has what the picture needs. An iPhone in Lockdown Mode has not.
PlayPicture.possible = typeof RTCPeerConnection === "function" && "requestVideoFrameCallback" in HTMLVideoElement.prototype;

/// How many pictures a second this screen draws. A browser rounds the time of each, so it is the mean of ten steps,
/// without those far from the middle one: a hitch while the page loads does not count. The mean still misses by one or
/// two, so next to a rate that screens are sold with it is that rate. The steps may never come, so it is 60 when they
/// have not within 400 ms. A page nobody sees draws nothing, and its time begins once it is seen. A promise, and measure()
/// makes a new one, for another screen.
PlayPicture.measure = function () {
    PlayPicture.refresh = new Promise(function (done) {
        var SOLD = [60, 75, 90, 120, 144, 165, 180, 240, 300, 360, 480];
        var before = 0, steps = [];
        (function step(now) {
            if (now && before) steps.push(now - before);
            before = now;
            if (steps.length < 10) { requestAnimationFrame(step); return; }
            var middle = steps.sort(function (x, y) { return x - y; })[5];
            var near = steps.filter(function (s) { return Math.abs(s - middle) <= middle / 2; });
            var mean = 1000 * near.length / near.reduce(function (sum, s) { return sum + s; });
            done(SOLD.filter(function (rate) { return Math.abs(rate - mean) < 0.02 * rate; })[0] || Math.round(mean));
        })();
        function wait() { setTimeout(function () { done(60); }, 400); }
        if (document.hidden) document.addEventListener("visibilitychange", wait, { once: true }); else wait();
    });
};
PlayPicture.measure();

/// How many of the screen's own pixels one of screen.width is. Chromium has the browser's zoom in devicePixelRatio and
/// not in the screen's size, so on a page that is zoomed out the two would make a screen that is too small. Its window
/// says how far that is: it takes more of the page than it is wide. The window's frame is not in it, and next to a
/// quarter step it is that step, which is how Windows enlarges a display. A phone that shows a page as a desktop would
/// makes all of it smaller, and that is the scale of its viewport. Firefox has the zoom in both and Safari in neither.
PlayPicture.pixels = function () {
    var ratio = window.devicePixelRatio || 1, view = window.visualViewport;
    var out = navigator.vendor === "Google Inc." && view && window.outerWidth > 0 ? view.width * view.scale / window.outerWidth : 1;
    if (!(out > 1)) return ratio;
    var near = Math.round(4 * ratio * out) / 4;
    return Math.abs(near - ratio * out) < 0.03 * near ? near : ratio * out;
};

/// This screen's own pixels, held sideways.
PlayPicture.screen = function () {
    var each = PlayPicture.pixels(), a = Math.round(screen.width * each), b = Math.round(screen.height * each);
    return { width: Math.max(a, b), height: Math.min(a, b) };
};

/// What this browser decodes, with HEVC's 10 bits in front, or null where it makes no HDR of them. Chromium on Windows
/// does. Its decoder goes by the colors that the stream names, and its window draws them like those of a film. Safari up to
/// 27 takes HEVC as well, without naming 10 bits, and makes 8 bits with the colors of a plain picture out of them (WebKit
/// RTCVideoDecoderH265.mm, overrideColorSpaceAttachments). Edge and Firefox take no HEVC here. Chrome on Android and on a
/// Mac names 10 bits too. What those two show of them is not known yet, so they get 8.
PlayPicture.deep = function () {
    var takes = window.RTCRtpReceiver;
    if (!/Windows/.test(navigator.userAgent) || !window.matchMedia || !takes || !takes.getCapabilities) return null;
    var all = (takes.getCapabilities("video") || { codecs: [] }).codecs;
    function ten(codec) { return /^video\/H265$/i.test(codec.mimeType) && /(^|;)profile-id=2(;|$)/.test(codec.sdpFmtpLine); }
    var first = all.filter(ten);
    return first.length ? first.concat(all.filter(function (codec) { return !ten(codec); })) : null;
};

/// The question whether the display shows HDR now.
PlayPicture.BRIGHT = "(dynamic-range: high)";

/// The most the PC may send: this screen's own pixels, held sideways, and 60 or 120 pictures a second or as many as a
/// quicker screen draws, up to 240. h264 and hevc are the codecs, each with its largest picture, which may be larger than
/// the screen, for a picture that is made by hand. hevc is null where the browser does not decode it well. anyHevc is the
/// largest that it takes in HEVC at all, for a user who wants that. hdr: true beside either of them says that it takes 10
/// bits too and that the display shows HDR now. A promise.
///
/// Call it once the PC is asked. A browser that has just started does nothing else while it makes its first connection,
/// 0.96 s in Edge 159 and 2 ms from then on, and Chromium waits up to three seconds for its graphics process to say what
/// it decodes. All of that then passes before the PC answers.
PlayPicture.most = function () {
    var most = Object.assign({ rate: 60, hevc: null, anyHevc: null }, PlayPicture.screen());
    function size(width, height) { return { width: width, height: height }; }
    function codec(name, of) { return { codec: name, width: of.width, height: of.height }; }
    function pixels(of) { return of.width * of.height; }
    most.h264 = codec("h264", most);
    var soon = new Promise(function (go) {
        setTimeout(function () {
            try { new RTCPeerConnection().close(); } catch (e) { }
            go(most);
        }, 0);
    });
    if (!navigator.mediaCapabilities) return soon;
    // What the browser says of such pictures, and nothing where it cannot answer.
    function ask(type, width, height, rate) {
        return soon.then(function () {
            return navigator.mediaCapabilities.decodingInfo({ type: "webrtc", video: {
                contentType: type, width: width, height: height, framerate: rate, bitrate: 2e7 } });
        }).then(null, function () { return {}; });
    }
    // Whether the graphics card decodes them. The answer can be wrong: Chromium on Android says yes to HEVC for the
    // phone's processor too, and Safari says yes to H.264 of every size. look() sees how it goes.
    function easy(can) { return can.smooth && can.powerEfficient; }
    // Chromium goes by the size alone. Safari judges HEVC by the level that the question names, and by 3.1 where it names
    // none. So the question names the one that has such pictures 60 times a second. The levels 4.1, 5.1 and 6.1 end at
    // these pixels. Firefox would judge H.264 by its level, and goes by the size where none is named.
    function h264() { return "video/H264;packetization-mode=1"; }
    function h265(of) { return "video/H265;level-id=" + (pixels(of) <= 2228224 ? 123 : pixels(of) <= 8912896 ? 153 : 183); }
    // The PC sends an upright display upright, and a decoder may take a size sideways and not upright. Chromium asks the
    // driver about both, and so does this, for every size at the same time.
    function askAll(sizes, type) {
        return Promise.all(sizes.map(function (of) {
            return Promise.all([ask(type(of), of.width, of.height, 60), ask(type(of), of.height, of.width, 60)]);
        }));
    }
    // The first of those sizes that is good sideways. asIs tells the PC that it is not good upright, and the PC then sends
    // no picture that is higher than that size.
    function first(name, sizes, can, good) {
        var found = sizes.map(function (of, i) {
            var one = good(can[i][0]) ? codec(name, of) : null;
            if (one && !good(can[i][1])) one.asIs = true;
            return one;
        });
        return found.filter(Boolean)[0] || null;
    }
    // Where graphics cards and phones end, and the screen, the largest first. H.264 is sent up to 4096 by 2304 and always
    // goes as far as the screen.
    var wide = [size(4096, 2304), size(4096, 2160), size(3840, 2160), size(1920, 1080)];
    var inHevc = wide.concat(size(8192, 4320), size(7680, 4320), size(most.width, most.height)).sort(function (x, y) { return pixels(y) - pixels(x); });
    var inH264 = wide.filter(function (of) { return of.width >= most.width && of.height >= most.height && pixels(of) > pixels(most); });
    var fast = PlayPicture.refresh.then(function (hz) {
        var rates = hz < 100 ? [] : hz < 130 ? [120] : [120, Math.min(hz, 240)];
        return Promise.all(rates.map(function (rate) { return ask(h264(), Math.min(most.width, 1920), Math.min(most.height, 1080), rate); }))
            .then(function (can) { return rates.filter(function (rate, i) { return easy(can[i]); }).pop() || 60; });
    });
    // HDR has 10 bits a color, so the graphics card has to take those at the codec's size too. A display goes into HDR and
    // out of it while the page is open. So the entry says what it is at the moment when the list goes to the PC.
    function light(codec) {
        if (!codec || !PlayPicture.deep()) return null;
        var type = h265(codec) + ";profile-id=2";
        return Promise.all([ask(type, codec.width, codec.height, 60), ask(type, codec.height, codec.width, 60)]).then(function (can) {
            if (easy(can[0]) && (codec.asIs || easy(can[1]))) Object.defineProperty(codec, "hdr", { enumerable: true, get: function () { return window.matchMedia(PlayPicture.BRIGHT).matches || undefined; } });
        });
    }
    return Promise.all([fast, askAll(inHevc, h265), askAll(inH264, h264)]).then(function (can) {
        most.rate = can[0];
        most.hevc = first("hevc", inHevc, can[1], easy);
        most.anyHevc = first("hevc", inHevc, can[1], function (c) { return c.supported; });
        most.h264 = first("h264", inH264, can[2], easy) || most.h264;
        return Promise.all([light(most.hevc), light(most.anyHevc)]);
    }).then(function () { return most; });
};
