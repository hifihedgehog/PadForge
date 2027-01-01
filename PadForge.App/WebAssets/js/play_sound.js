// The way of the PC's sound on Remote Play's page, and what is picked for it on this device. js/sound_shape.js changes the
// samples. While nothing is switched on that somebody would hear, the page's video element plays the sound by itself, and
// there is no AudioContext. With something on, the sound goes through Web Audio, and the element is muted as soon as that is
// heard. It goes on playing, because Chromium hands out a connection's sound only while an element plays it.
//
//   var sound = PlaySound(video, {
//       changed: function () {},      // ask shapes() again whether the element is to be muted
//       room:    function () {}       // channels() says another number, which the PC has to know
//   });
//
// Web Audio costs 20 ms. In Edge 159 it takes 62 ms from the decoder to the speaker where the element takes 42, whatever the
// context is asked for: the track comes in pieces of 10 ms (Chromium's webaudio_media_stream_audio_sink.cc), and a sound
// thread of the page's has one more buffer of the sound card (audio_destination.cc).
var PlaySound = function (video, on) {
    "use strict";
    // One set for this device. Which output plays it is something that a browser says only to a page that may use the microphone.
    var KEPT = "padforge_sound";
    var FADE_MS = 40, SIZE = 1024;                       // samples that the page's own thread gets at once
    var WATCH_MS = 200, PATIENCE = 15;                   // looks at the way, and how many of them it has for a beginning
    // Chromium alone hands out every channel of a track, and its elements play them on the speakers they are for. Safari
    // decodes 5.1 and plays two of its channels (WebKit's LibWebRTCAudioModule.cpp), and Firefox has no decoder for it.
    var EVERY = typeof MediaStreamTrackProcessor === "function";
    var shape = load(), ctx = null, way = null, most = 2, has = 0, refused = false;
    var loud = 1, fading = null;                         // where the element's loudness goes
    var watching = null, patience = PATIENCE;
    var leaving = 0;                                     // ways that still fade out

    function load() {
        var found = null, own = { eq: false, bands: "", preamp: 0, crossfeed: 0, cut: 700, feed: 4.5, limiter: true, ceiling: 98 };
        try { found = JSON.parse(localStorage.getItem(KEPT)); } catch (e) { }
        for (var name in own) if (found && typeof found[name] === typeof own[name]) own[name] = found[name];
        return own;
    }

    // Opus gives nothing above full scale, and the 98 percent where the limiter starts from are 0.2 dB below it.
    function acts() {
        var what = SoundShape.heard(shape, 2, SoundShape.RATE);
        return !!(what.preamp || what.bands.length || what.cross || (what.ceiling && what.ceiling < 0.98));
    }

    // ── The context ──────────────────────────────────────

    // It stays from one picture to the next, because an iPhone starts a new one only for a while after a tap. Chromium takes
    // the decoder's own rate whatever the sound card has, and an older Firefox takes no rate but the card's.
    function open() {
        if (!ctx) try {
            var before = channels();
            ctx = new AudioContext(EVERY ? { sampleRate: SoundShape.RATE } : {});
            ctx.onstatechange = on.changed;
            // The output may be another one than when the picture began, with other channels.
            if (most > 2) most = has = outputs();
            if (channels() !== before) on.room();
        } catch (e) { }
        return !!ctx;
    }

    function wake() { if (ctx.state !== "running") ctx.resume().catch(nothing); }
    function nothing() { }

    // Nothing goes through the context. It waits for the next picture, or ends with the last thing that was switched off.
    function rest() {
        if (way || !ctx) return;
        session("auto");
        if (acts()) { ctx.suspend().catch(nothing); return; }
        ctx.onstatechange = null;
        ctx.close().catch(nothing);
        ctx = null;
    }

    // An iPhone whose ring switch is off plays a video and no Web Audio, unless the page says that it plays something.
    function session(type) { if (navigator.audioSession) navigator.audioSession.type = type; }

    // ── Through the shaper and out ───────────────────────

    function enter(stream, channels) {
        var mine = way = { stream: stream, channels: channels, runs: false, still: 0 };
        session("playback");
        wake();
        if (!watching) watching = setInterval(watch, WATCH_MS);
        // The shaper says ten times a second whether sound comes. Stereo comes by a node that gives silence by itself, and the
        // pieces of 5.1 and 7.1 never stop while the element plays.
        shaper(channels, function (comes) {
            if (way !== mine) return;
            if (comes || channels === 2) mine.still = 0;
            if (comes) patience = PATIENCE;
            if (comes && !mine.runs) turn(true);
        }).then(function (made) {
            if (way !== mine) { made.end(); return; }
            mine.made = made;
            mine.gain = ctx.createGain();
            mine.gain.gain.value = 0;
            // A context begins with two, and an output with a single channel (a headset in a call) does not take even that number.
            if (ctx.destination.channelCount !== channels) ctx.destination.channelCount = channels;
            made.node.connect(mine.gain);
            mine.gain.connect(ctx.destination);
            if (channels > 2) { follow(mine); return; }
            mine.source = ctx.createMediaStreamSource(stream);
            mine.source.connect(made.node);
        }).catch(nothing);
    }

    function turn(heard) {
        way.runs = heard;
        level(way, heard ? 1 : 0);
        on.changed();
    }

    // While the shaper says nothing the element plays. The context's state does not tell: Chromium's is "running" before its
    // output has begun (audio_context.cc, PerformInitialTransitionToRunning), and on a busy PC that output may stay away. After a
    // while everything begins anew, with another context, because one that failed to load the module does not load it again. In
    // Safari and Firefox a context that stands still waits for a tap, and "interrupted" is an iPhone's word for a call.
    function watch() {
        if (!way) { clearInterval(watching); watching = null; return; }
        if (video.paused || ctx.state === "interrupted" || (!EVERY && ctx.state !== "running")) { way.still = 0; return; }
        if (++way.still > 1 && way.runs) { turn(false); return; }
        if (way.still < patience) return;
        patience = Math.min(2 * patience, 10 * PATIENCE);
        var old = ctx;
        leave();
        ctx = null;
        old.onstatechange = null;
        old.close().catch(nothing);
        on.changed();
    }

    function leave() {
        var old = way;
        way = null;
        if (!old) return;
        level(old, 0);
        leaving++;
        setTimeout(function () {
            leaving--;
            if (old.reader) old.reader.cancel().catch(nothing);
            if (old.source) old.source.disconnect();
            if (old.made) {
                old.made.end();
                old.made.node.disconnect();
                old.gain.disconnect();
            }
            rest();
        }, FADE_MS + 20);
    }

    // It takes as long as the element's own way out and in, so that the two together are as loud as one.
    function level(of, to) {
        if (!of.gain) return;
        of.gain.gain.setValueAtTime(of.gain.gain.value, ctx.currentTime);
        of.gain.gain.linearRampToValueAtTime(to, ctx.currentTime + FADE_MS / 1000);
    }

    // The node in which js/sound_shape.js runs, on the browser's sound thread. An address without a certificate gets no such
    // thread in any browser, and there the page's own does it. With more than two channels the sound comes by put().
    function shaper(channels, said) {
        var fed = channels > 2, at = ctx;
        if (at.audioWorklet) return at.audioWorklet.addModule("/js/sound_shape.js").then(function () {
            var node = new AudioWorkletNode(at, "sound-shape", {
                numberOfInputs: fed ? 0 : 1, outputChannelCount: [channels], channelCount: channels, channelCountMode: "explicit",
                processorOptions: { channels: channels, shape: shape, fed: fed }
            });
            node.port.onmessage = function (e) { said(e.data.runs); };
            return {
                node: node,
                set: function () { node.port.postMessage({ shape: shape }); },
                put: function (sound) { node.port.postMessage({ sound: sound }, sound.map(function (s) { return s.buffer; })); },
                end: function () { node.port.postMessage({ over: true }); }
            };
        });
        var node = at.createScriptProcessor(SIZE, channels, channels);
        var shapes = SoundShape.shaper(at.sampleRate, channels), queue = fed ? SoundShape.queue(channels, at.sampleRate) : null;
        shapes.set(shape);
        node.onaudioprocess = function (e) {
            var sound = [], came = true;
            for (var c = 0; c < channels; c++) {
                sound.push(e.outputBuffer.getChannelData(c));
                if (!fed) sound[c].set(e.inputBuffer.getChannelData(c));
            }
            if (fed) came = queue.take(sound, SIZE);
            shapes.run(sound, SIZE);
            said(came);
        };
        return Promise.resolve({
            node: node, set: function () { shapes.set(shape); }, put: function (sound) { queue.put(sound); }, end: function () { node.onaudioprocess = null; }
        });
    }

    // Web Audio mixes a track down to stereo (media_stream_audio_source_node.cc). So the page takes 5.1 and 7.1 as the decoder
    // gives them, 10 ms at a time. The PC may send two channels at any moment, and the others are silent then.
    function follow(mine) {
        var reader = mine.reader = new MediaStreamTrackProcessor({ track: mine.stream.getAudioTracks()[0] }).readable.getReader();
        (function next() {
            reader.read().then(function (got) {
                if (got.done) return;
                var data = got.value, sound = [];
                if (way === mine && data.sampleRate === ctx.sampleRate) {
                    for (var c = 0; c < data.numberOfChannels; c++) {
                        sound.push(new Float32Array(data.numberOfFrames));
                        data.copyTo(sound[c], { planeIndex: c, format: "f32-planar" });
                    }
                    mine.made.put(sound);
                }
                data.close();
                next();
            }).catch(nothing);
        })();
    }

    // ── The element ──────────────────────────────────────

    /// Whether the element is to be muted, because the sound of this stream is heard shaped. stream is null when nothing is to
    /// be heard. Ask again after every change.
    function shapes(stream) {
        if (!stream || !acts() || !stream.getAudioTracks().length || !open()) { if (way) leave(); else if (!leaving) rest(); }
        else if (!way || way.stream !== stream || way.channels !== channels()) { leave(); enter(stream, channels()); }
        else wake();
        var heard = !!way && way.runs && ctx.state === "running";
        fade(heard ? 0 : 1);
        return heard && !fading;
    }

    // The element goes out and comes in over 40 ms, so that nothing clicks when one way takes over from the other. An iPhone
    // leaves its loudness as it is.
    function fade(to) {
        if (to === loud) return;
        loud = to;
        if (!fading) fading = setInterval(function () {
            var before = video.volume;
            video.volume = before + Math.sign(loud - before) / 8;
            if (video.volume !== before && video.volume !== loud) return;
            clearInterval(fading);
            fading = null;
            on.changed();
        }, FADE_MS / 8);
    }

    // ── 5.1 and 7.1 ──────────────────────────────────────

    // How many channels the output here has. It takes a context to ask, which ends at once.
    function outputs() {
        var asked = ctx, count = 2;
        try {
            asked = asked || new AudioContext();
            count = asked.destination.maxChannelCount;
            if (asked !== ctx) asked.close().catch(nothing);
        } catch (e) { }
        return count >= 8 ? 8 : count >= 6 ? 6 : 2;
    }

    /// How many channels the PC is to send. Crossfeed is for a headphone.
    function channels() { return refused || shape.crossfeed ? 2 : most; }

    // libwebrtc decodes this and never offers it by itself (audio_decoder_multi_channel_opus_impl.cc). The PC takes it with
    // these numbers alone, which are SoundLayout.cs's.
    var LAYOUTS = { 6: "channel_mapping=0,1,4,5,2,3;num_streams=4;coupled_streams=2", 8: "channel_mapping=0,1,6,7,2,3,4,5;num_streams=5;coupled_streams=3" };

    return {
        shape: shape,
        shapes: shapes,
        channels: channels,
        /// Asks for the output's channels. Edge 159 holds the page for 20 to 110 ms to make a context, so call it while the page
        /// waits for the PC anyway.
        look: function () {
            has = 0;
            if (EVERY) setTimeout(function () { has = has || outputs(); }, 0);
        },
        /// Changes some of the values, for now and for the next time.
        set: function (change) {
            var before = channels();
            Object.assign(shape, change);
            try { localStorage.setItem(KEPT, JSON.stringify(shape)); } catch (e) { }
            if (way && way.made) way.made.set();
            if (channels() !== before) on.room();
            on.changed();
        },
        /// The page was touched, clicked or got a key, after which an iPhone lets a context begin.
        tapped: function () {
            if (!acts() || (ctx && !way) || !open()) return;
            wake();
            rest();
        },
        /// The page's own offer with 5.1 and 7.1 in it, or null where stereo is all. With null the browser refused such an
        /// offer, and the page makes no other.
        surround: function (offer) {
            refused = refused || !offer;
            most = refused || !EVERY ? 2 : has || (has = outputs());
            if (most === 2) return null;
            var free = [], lines = "";
            for (var n = 127; n > 34; n--) if ((n > 95 || n < 64) && !new RegExp("a=rtpmap:" + n + " ").test(offer)) free.push(n);
            [6, 8].forEach(function (count, i) {
                lines += "a=rtpmap:" + free[i] + " multiopus/48000/" + count + "\r\na=fmtp:" + free[i] + " " + LAYOUTS[count] + ";minptime=10;useinbandfec=1\r\n";
            });
            return offer.replace(/(m=audio \d+ [A-Z\/]+(?: \d+)+)/, "$1 " + free[0] + " " + free[1]).replace(/(a=fmtp:\d+ [^\r\n]*useinbandfec=1[^\r\n]*\r\n)/, "$1" + lines);
        }
    };
};
