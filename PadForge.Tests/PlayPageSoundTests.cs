using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Rtc;
using PadForge.Engine.Sound;

namespace PadForge.Tests
{
    /// <summary>
    /// js/sound_shape.js against the classes that shape a controller's sound:
    /// the same bands give the same curve, and the same samples come out of
    /// crossfeed and of the limiter.
    /// </summary>
    public class PlayPageSoundTests
    {
        private const int Rate = 48000;

        private static PageScript Script() => new("sound_shape.js");

        private static double[] Doubles(PageScript page, string js) => JsonSerializer.Deserialize<double[]>(page.Json("Array.from(" + js + ")"));

        /// <summary>Every kind of band, narrow and wide, up and down, near both
        /// ends, and one that is off.</summary>
        private const string Bands = "LSC:105:5.5:0.7:1|PK:1050:-3.5:1.2:1|HSC:9000:-6:0.4:1|PK:60:12:8:1|NO:3000:0:4:1|HP:25:0:0.9:1|LP:18000:0:0.6:1|LSC:200:-9:2:1|PK:400:20:1:0|HSC:21600:3:1.5:1";

        /// <summary>The curve of each band, and of all of them, from 20 Hz to
        /// 20 kHz. A shelf's Q counts.</summary>
        [Fact]
        public void TheCurve_IsPadForges()
        {
            var page = Script();
            var hz = Enumerable.Range(0, 181).Select(i => 20 * Math.Pow(1000, i / 180.0)).ToArray();
            foreach (string bands in Bands.Split('|').Append(Bands))
            {
                var mine = Doubles(page, $"SoundShape.curve(SoundShape.decode('{bands}'), {JsonSerializer.Serialize(hz)})");
                var theirs = EqBandCodec.Decode(bands);
                for (int i = 0; i < hz.Length; i++)
                    Assert.True(Math.Abs(mine[i] - EqResponse.MagnitudeDb(theirs, hz[i], Rate)) < 0.001, $"{bands} at {hz[i]:0} Hz: {mine[i]:0.0000} and {EqResponse.MagnitudeDb(theirs, hz[i], Rate):0.0000} dB");
            }
        }

        /// <summary>A click through the filters has the curve that is drawn,
        /// with the preamp in front, on every channel of 5.1 and 7.1
        /// too.</summary>
        [Theory]
        [InlineData(2)]
        [InlineData(6)]
        [InlineData(8)]
        public void TheSound_HasTheCurve(int channels)
        {
            const string bands = "LSC:150:5.5:0.5:1|PK:1050:-3.5:1.2:1|HSC:7000:-6:0.4:1|PK:400:20:1:0|NO:3000:0:2:1";
            var page = Script().Run($$"""
                var sound = [], shaper = SoundShape.shaper({{Rate}}, {{channels}});
                for (var c = 0; c < {{channels}}; c++) { sound.push(new Float32Array(2400)); sound[c][0] = (c + 1) / 10; }
                shaper.set({ eq: true, bands: "{{bands}}", preamp: -6, crossfeed: 0, limiter: false, ceiling: 98 });
                shaper.run(sound, 2400);
                """);
            var filters = EqBandCodec.Decode(bands);
            foreach (int channel in new[] { 0, channels - 1 })
            {
                var came = Doubles(page, $"sound[{channel}]");
                foreach (double hz in new[] { 40, 100, 150, 400, 1050, 2500, 3500, 7000, 15000, 19990 })
                {
                    double re = 0, im = 0;
                    for (int i = 0; i < came.Length; i++) { re += came[i] * Math.Cos(2 * Math.PI * hz * i / Rate); im -= came[i] * Math.Sin(2 * Math.PI * hz * i / Rate); }
                    double db = 20 * Math.Log10(Math.Sqrt(re * re + im * im) * 10 / (channel + 1));
                    Assert.InRange(db - (EqResponse.MagnitudeDb(filters, hz, Rate) - 6), -0.01, 0.01);
                }
            }
        }

        /// <summary>Noise that both sides make from the same whole
        /// numbers.</summary>
        private static float Noise(int i, double level) => (float)((i * 7919L % 2003 / 1001.5 - 1) * level);

        private static string Made(string shape, double level, int frames) => string.Format(CultureInfo.InvariantCulture, """
            var sound = [new Float32Array({2}), new Float32Array({2})], shaper = SoundShape.shaper({3}, 2);
            for (var i = 0; i < {2}; i++) for (var c = 0; c < 2; c++) sound[c][i] = (((2 * i + c) * 7919) % 2003 / 1001.5 - 1) * {1};
            shaper.set({0});
            shaper.run(sound, {2});
            """, shape, level, frames, Rate);

        private static void AssertSame(PageScript page, float[] theirs, double most)
        {
            double[] left = Doubles(page, "sound[0]"), right = Doubles(page, "sound[1]");
            for (int i = 0; i < left.Length; i++)
                Assert.True(Math.Abs(left[i] - theirs[2 * i]) < most && Math.Abs(right[i] - theirs[2 * i + 1]) < most, $"sample {i}: {left[i]}, {right[i]} and {theirs[2 * i]}, {theirs[2 * i + 1]}");
        }

        /// <summary>Each level of crossfeed, and one of the user's own.</summary>
        [Fact]
        public void Crossfeed_IsPadForges()
        {
            for (int level = CrossfeedStage.LowCrossfeed; level <= CrossfeedStage.MaxLevel; level++)
            {
                var theirs = Enumerable.Range(0, 2000).Select(i => Noise(i, 0.5)).ToArray();
                var stage = new CrossfeedStage();
                stage.SetParams(level, Rate, 820, 7.5f);
                stage.Process(theirs, 1000);
                AssertSame(Script().Run(Made($"{{ eq: false, crossfeed: {level}, cut: 820, feed: 7.5, limiter: false }}", 0.5, 1000)), theirs, 1e-5);
            }
        }

        /// <summary>The ceiling holds, the loudest channel sets one gain for
        /// both, and it lets go as slowly as PadForge's.</summary>
        [Fact]
        public void TheLimiter_IsPadForges()
        {
            var theirs = Enumerable.Range(0, 6000).Select(i => Noise(i, 1.4)).ToArray();
            var stage = new LimiterStage();
            stage.SetParams(true, 0.6f, Rate);
            stage.Process(theirs, 3000);
            AssertSame(Script().Run(Made("{ eq: false, crossfeed: 0, limiter: true, ceiling: 60 }", 1.4, 3000)), theirs, 1e-5);
            Assert.InRange(theirs.Max(Math.Abs), 0.59, 0.6001);
        }

        /// <summary>Everything at once, with other settings while it plays,
        /// gives the samples that a linked PC's sound has.</summary>
        [Theory]
        [InlineData(2, 48000)]
        [InlineData(2, 44100)]
        [InlineData(6, 48000)]
        [InlineData(8, 48000)]
        public void TheWholeShape_IsPadForges(int channels, int rate)
        {
            SoundShape[] shapes =
            [
                new() { EqEnabled = true, EqBands = Bands, EqPreampDb = -6, CrossfeedLevel = 3, LimiterCeiling = 70 },
                new() { EqEnabled = true, EqBands = "PK:1050:9:1.2:1|HSC:23000:6:0.7:1|PK:30000:6:0.7:1|LSC:30000:2:0.7:1", EqPreampDb = 4, CrossfeedLevel = CrossfeedStage.Custom, CrossfeedCutHz = 900, CrossfeedFeedDb = 7.5, LimiterCeiling = 50 },
                new() { EqEnabled = false, EqBands = Bands, LimiterEnabled = false },
                new() { CrossfeedLevel = 5, LimiterCeiling = 40 },
            ];
            const int part = 2000;
            var shaper = new SoundShaper(rate, channels);
            var theirs = Enumerable.Range(0, (shapes.Length + 1) * part * channels).Select(i => Noise(i, 0.9)).ToArray();
            shaper.Process(theirs.AsSpan(0, part * channels));
            var page = Script().Run($$"""
                var sound = [], all = [], shaper = SoundShape.shaper({{rate}}, {{channels}}), at = 0;
                for (var c = 0; c < {{channels}}; c++) { all.push(new Float32Array({{(shapes.Length + 1) * part}})); for (var i = 0; i < all[c].length; i++) all[c][i] = ((({{channels}} * i + c) * 7919) % 2003 / 1001.5 - 1) * 0.9; }
                function go(shape) { if (shape) shaper.set(shape); shaper.run(all.map(function (s) { return s.subarray(at, at + {{part}}); }), {{part}}); at += {{part}}; }
                go();
                """);
            for (int k = 0; k < shapes.Length; k++)
            {
                var s = shapes[k];
                shaper.Set(s);
                shaper.Process(theirs.AsSpan((k + 1) * part * channels, part * channels));
                page.Run(string.Create(CultureInfo.InvariantCulture, $"go({{ eq: {(s.EqEnabled ? "true" : "false")}, bands: '{s.EqBands}', preamp: {s.EqPreampDb}, crossfeed: {s.CrossfeedLevel}, cut: {s.CrossfeedCutHz}, feed: {s.CrossfeedFeedDb}, limiter: {(s.LimiterEnabled ? "true" : "false")}, ceiling: {s.LimiterCeiling} }})"));
            }
            for (int c = 0; c < channels; c++)
            {
                var mine = Doubles(page, $"all[{c}]");
                for (int i = 0; i < mine.Length; i++)
                    Assert.True(Math.Abs(mine[i] - theirs[i * channels + c]) < 2e-5, $"channel {c}, sample {i}: {mine[i]} and {theirs[i * channels + c]}");
            }
        }

        /// <summary>Crossfeed has nothing to do with the speakers of 5.1, and
        /// one gain of the limiter is for all of them.</summary>
        [Fact]
        public void MoreThanTwoChannels_StayWhereTheyAre()
        {
            var page = Script().Run($$"""
                var sound = [], shaper = SoundShape.shaper({{Rate}}, 6);
                for (var c = 0; c < 6; c++) { sound.push(new Float32Array(4800)); for (var i = 0; i < 4800; i++) sound[c][i] = (c === 4 ? 1 : 0.1 * c) * Math.sin(i / 8); }
                shaper.set({ eq: false, crossfeed: 3, limiter: true, ceiling: 50 });
                shaper.run(sound, 4800);
                function most(c) { return Math.max.apply(null, Array.from(sound[c]).slice(2400)); }
                """);
            Assert.Equal(0, page.Number("most(0)"));
            Assert.InRange(page.Number("most(4)"), 0.49, 0.5);
            Assert.InRange(page.Number("most(5) / most(2)"), 2.49, 2.51);
            Assert.InRange(page.Number("most(5) / most(4)"), 0.49, 0.53);
        }

        /// <summary>New filters come in over 20 ms. The largest bend in a slow
        /// tone stays near what the louder tone itself has, where a jump would be
        /// a hundred times that.</summary>
        [Fact]
        public void ANewShape_MakesNoClick()
        {
            var page = Script().Run($$"""
                var sound = [new Float32Array(14400), new Float32Array(14400)], shaper = SoundShape.shaper({{Rate}}, 2), at = 0;
                for (var i = 0; i < 14400; i++) sound[0][i] = sound[1][i] = 0.2 * Math.sin(2 * Math.PI * 100 * i / {{Rate}});
                function go(frames) { shaper.run([sound[0].subarray(at, at + frames), sound[1].subarray(at, at + frames)], frames); at += frames; }
                go(1300);
                [{ eq: true, bands: "LSC:200:9:0.7:1", preamp: 0 }, { eq: true, bands: "LSC:200:9:0.7:1|PK:90:-12:3:1|HP:60:0:2:1", preamp: 3, crossfeed: 3, limiter: false }, { eq: false, limiter: false }].forEach(function (shape) {
                    shaper.set(shape);
                    go(128); go(4000);
                });
                go(14400 - at);
                var bend = 0;
                for (i = 2; i < 14400; i++) bend = Math.max(bend, Math.abs(sound[0][i] - 2 * sound[0][i - 1] + sound[0][i - 2]));
                """);
            double own = 0.2 * Math.Pow(2 * Math.PI * 100 / Rate, 2), louder = own * Math.Pow(10, 9 / 20.0);
            Assert.InRange(page.Number("bend"), own, 2.5 * louder);
        }

        /// <summary>A profile as AutoEq writes it, with the odd lines that
        /// people paste, is read as PadForge reads it. What the page keeps is in
        /// PadForge's own words.</summary>
        [Theory]
        [InlineData("Preamp: -6.2 dB\r\nFilter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70\r\nFilter 2: ON PK Fc 2500 Hz Gain -3.5 dB Q 1.41\r\nFilter 3: OFF HSC Fc 10000 Hz Gain -2 dB Q 0.70\r\n")]
        [InlineData("  preamp: 1.5 db\nfilter 10: on peq fc 60 hz\nFilter 2: ON XX Fc 90 Hz Gain 1 dB Q 1\nFilter 3: ON NO Fc 1.2.3 Hz\nFilter 4: ON HPQ Fc 20 Hz Q 0\nFilter 5: ON LP Fc 15000.126 Hz Gain 1.2.3 dB Q 1.23456")]
        [InlineData("Preamp: -1,5 dB\nPreamp: -2 dB\nFilter: ON PK Fc 1,000 Hz Gain -3,5 dB BW Oct 1.5\nFilter 2: ON LS 6dB Fc 90 Hz Gain 4 dB\nFilter 3: ON HS Fc 9000 Hz Gain -4 dB Q 0.6\nFilter 4: ON LSC Fc 100 Hz Gain 3 dB\nFilter 5: ON NO Fc 50 Hz\nFilter 6: ON PK Fc 1e3 Hz Gain +2 dB")]
        [InlineData("Channel: R\nPreamp: -9 dB\nFilter 1: ON PK Fc 300 Hz Gain 1 dB Q 1\nChannel: L\nFilter 2: ON PK Fc 400 Hz Gain 1 dB Q 1\nChannel: all\nPreamp: 1 dB")]
        [InlineData("Filter 1: ON PK Fc 24000 Hz Gain 6 dB Q 1\nFilter 2: ON LSC Fc 24000 Hz Gain 2 dB Q 0.7\nFilter 3: ON HSC Fc 30000 Hz Gain 2 dB Q 0.7\nFilter 4: ON HP Fc 30000 Hz Q 0.7\nFilter 5: ON LP Fc 30000 Hz\nFilter 6: ON NO Fc 24000 Hz\nFilter 7: ON PK Fc 23999 Hz Gain 40 dB Q 30")]
        [InlineData("GraphicEQ: ; nothing 12")]
        [InlineData("")]
        public void AnAutoEqProfile_IsReadAsPadForgeReadsIt(string text)
        {
            var (bands, preamp) = AutoEqProfile.Parse(text);
            var page = Script().Run("var got = SoundShape.read(" + JsonSerializer.Serialize(text) + ")");
            Assert.Equal(EqBandCodec.Encode(bands), page.Text("SoundShape.encode(got.bands)"));
            Assert.Equal(preamp, page.Number("got.preamp"), 4);
        }

        /// <summary>The curve in AutoEq's file for a graphic equalizer becomes
        /// bands that sound like the program's own for the same file. Here a
        /// round takes a good part of a second on a busy PC, so the page's
        /// bands get three of them and are not as close as in a
        /// browser.</summary>
        [Fact]
        public void AGraphicFile_BecomesBands()
        {
            var hz = Enumerable.Range(0, 127).Select(i => 20 * Math.Pow(1000, i / 126.0)).ToArray();
            static double Level(double f) => -4 + 3.5 * Math.Sin(Math.Log(f) * 2) + 2 * Math.Cos(Math.Log(f) * 3.7);
            string text = "GraphicEQ: " + string.Join("; ", hz.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f:0.0} {Level(f):0.0}")));
            var (bands, preamp) = AutoEqProfile.Parse(text);
            var page = Script().Run("var got = SoundShape.read(" + JsonSerializer.Serialize(text) + ", 3)");
            var mine = Doubles(page, $"SoundShape.curve(got.bands, {JsonSerializer.Serialize(hz)})");
            double before = page.Number("got.preamp");
            for (int i = 0; i < hz.Length; i++)
            {
                double theirs = EqResponse.MagnitudeDb(bands, hz[i], Rate) + preamp;
                Assert.InRange(theirs - Level(hz[i]), -0.2, 0.2);
                Assert.InRange(mine[i] + before - theirs, -0.5, 0.5);
            }
        }

        /// <summary>What the page kept comes back the same, and text that is
        /// none leaves no band.</summary>
        [Fact]
        public void TheBands_ComeBackAsTheyWereKept()
        {
            var page = Script();
            Assert.Equal(Bands, page.Text($"SoundShape.encode(SoundShape.decode('{Bands}'))"));
            Assert.Equal(EqBandCodec.Encode(EqBandCodec.Decode(Bands)), page.Text($"SoundShape.encode(SoundShape.decode('{Bands}'))"));
            foreach (string text in new[] { "", "nothing", "XX:1:2:3:1", "PK:a:2:3:1", "PK:100:2", "constructor:1:2:3:1", "|||" })
                Assert.Equal("", page.Text("SoundShape.encode(SoundShape.decode(" + JsonSerializer.Serialize(text) + "))"));
        }

        /// <summary>With nothing switched on, the sound comes out as it came
        /// in.</summary>
        [Fact]
        public void AShapeWithoutAnything_ChangesNothing()
        {
            var theirs = Enumerable.Range(0, 1000).Select(i => Noise(i, 1)).ToArray();
            AssertSame(Script().Run(Made("{ eq: false, bands: 'PK:1000:12:1:1', preamp: 6, crossfeed: 0, limiter: false }", 1, 500)), theirs, 1e-12);
        }

        /// <summary>What comes by message leaves in the same order and without
        /// a hole once 20 ms are there. After a gap it waits for 30. A channel
        /// that does not come is silent.</summary>
        [Fact]
        public void TheQueue_KeepsTheOrder()
        {
            var page = Script().Run($$"""
                var queue = SoundShape.queue(6, {{Rate}}), count = 0, out = [], got = [], k;
                for (k = 0; k < 6; k++) out.push(new Float32Array(128));
                function put(channels) { var parts = []; for (var c = 0; c < channels; c++) { parts.push(new Float32Array(480)); for (var i = 0; i < 480; i++) parts[c][i] = count + i + 1 + 0.25 * (c === 3); } count += 480; queue.put(parts); }
                function take() { var came = queue.take(out, 128); if (came) got = got.concat(Array.from(out[0])); return came; }
                put(6); var early = take(); put(6);
                while (take()) { }
                var first = got.slice(), third = out[3].slice();
                got = []; put(2); put(2); var again = take(); put(2); take();
                """);
            Assert.False(page.Is("early"));
            Assert.Equal(Enumerable.Range(1, 896).Select(i => (double)i), Doubles(page, "first"));
            Assert.False(page.Is("again"));
            Assert.Equal(Enumerable.Range(897, 128).Select(i => (double)i), Doubles(page, "got"));
            Assert.Equal((897.25, 0), (page.Number("out[3][0]"), page.Number("out[3][127]")));
        }

        /// <summary>A reserve that five seconds did not need is passed over but
        /// for 10 ms, and after a gap but for 20, until a minute was without
        /// one. How much is in hand is counted from what goes in and
        /// out. A thousand samples a second are enough to count
        /// with.</summary>
        [Fact]
        public void TheQueue_KeepsWhatAGapTookLast()
        {
            var page = Script().Run("""
                var queue = SoundShape.queue(1, 1000), out = [new Float32Array(10)], last = 0, put = 0;
                function piece() { var part = new Float32Array(10); for (var i = 0; i < 10; i++) part[i] = ++put; queue.put([part]); }
                function seconds(n) { for (var i = 0; i < 100 * n; i++) { piece(); if (queue.take(out, 10)) last = out[0][9]; } return put - last; }
                piece(); piece(); piece(); piece(); seconds(1);
                """);
            Assert.Equal(4 * 10, page.Number("seconds(3)"));
            Assert.Equal(10, page.Number("seconds(3)"));
            page.Run("while (queue.take(out, 10)) { } for (var i = 0; i < 6; i++) piece();");
            Assert.Equal(2 * 10, page.Number("seconds(11)"));
            Assert.Equal(10, page.Number("seconds(60)"));
        }

        // ─────────────────────────────────────────────
        //  The way of the sound
        // ─────────────────────────────────────────────

        /// <summary>What js/play_sound.js needs of a browser. <c>heard</c> is
        /// what the page does with its element, as js/play_picture.js has
        /// it.</summary>
        private const string Audio = """
            var contexts = [], workers = [], modules = [], kept = {}, outputs = 2, begins = "running", stuck = false, plain = false, rooms = 0;
            var localStorage = { getItem: function (k) { return kept.hasOwnProperty(k) ? kept[k] : null; }, setItem: function (k, v) { kept[k] = String(v); } };
            function Knot(of) { Object.assign(this, of); this.to = null; this.gone = false; }
            Knot.prototype = { connect: function (to) { this.to = to; to.from = this; return to; }, disconnect: function () { this.to = null; this.gone = true; } };
            function AudioContext(how) {
                this.state = begins;
                this.sampleRate = how && how.sampleRate || 44100;
                this.currentTime = 0;
                this.destination = { maxChannelCount: outputs, channelCount: 2 };
                if (!plain) this.audioWorklet = { addModule: function (url) { modules.push(url); return Promise.resolve(); } };
                contexts.push(this);
            }
            AudioContext.prototype = {
                turn: function (state) {
                    if (this.state !== state && this.state !== "closed") { this.state = state; if (this.onstatechange) this.onstatechange({}); }
                    return Promise.resolve();
                },
                resume: function () { return stuck ? Promise.reject(new Error("not now")) : this.turn("running"); },
                suspend: function () { return this.turn("suspended"); },
                close: function () { return this.turn("closed"); },
                createGain: function () { return new Knot({ gain: { value: 1, setValueAtTime: function (v) { this.value = v; }, linearRampToValueAtTime: function (v) { this.value = v; } } }); },
                createMediaStreamSource: function (stream) { return new Knot({ stream: stream }); },
                createScriptProcessor: function (size, from, to) { var made = new Knot({ size: size, channels: to }); workers.push(made); return made; }
            };
            function AudioWorkletNode(context, name, how) {
                var made = new Knot({ name: name, how: how, said: [], port: { postMessage: function (what) { made.said.push(JSON.parse(JSON.stringify(what))); } } });
                workers.push(made);
                return made;
            }
            function Stream() { this.tracks = [{}]; }
            Stream.prototype.getAudioTracks = function () { return this.tracks; };

            var video = { volume: 1, muted: true }, stream = new Stream(), sound;
            function heard() { video.muted = sound.shapes(stream); }
            function open() { sound = PlaySound(video, { changed: heard, room: function () { rooms++; } }); heard(); }
            function runs(worker) { worker.port.onmessage({ data: { runs: true } }); }
            """;

        private static PageScript Way(string before = "") => new PageScript("sound_shape.js", "play_sound.js").Run(Audio).Run(before).Run("open()");

        private const string On = "sound.set({ eq: true, bands: 'PK:1000:6:1:1' })";

        /// <summary>The element plays by itself and there is no AudioContext as
        /// long as nobody would hear a difference. The limiter is on from the
        /// start, as a controller's is, and its 98 percent change nothing that
        /// can be heard.</summary>
        [Theory]
        [InlineData("{}")]
        [InlineData("{ eq: true }")]
        [InlineData("{ eq: true, bands: 'PK:1000:0:1:1|PK:500:6:1:0' }")]
        [InlineData("{ eq: false, bands: 'PK:1000:6:1:1', preamp: -6 }")]
        [InlineData("{ limiter: false, ceiling: 20 }")]
        public void WithNothingSwitchedOn_ThereIsNoAudioContext(string shape)
        {
            var page = Way().Run($"sound.set({shape}); sound.tapped(); advance(1000)");
            Assert.Equal((0, false, 1), (page.Number("contexts.length"), page.Is("video.muted"), page.Number("video.volume")));
        }

        /// <summary>The element is heard until the shaped sound runs, goes out
        /// over 40 ms and is muted then. It is back when the browser holds the
        /// context, as a phone does during a call, and when the last thing is
        /// switched off, and that closes the context.</summary>
        [Fact]
        public void TheElement_IsMutedWhileTheShapedSoundRuns()
        {
            var page = Way().Run(On);
            Assert.Equal("""["/js/sound_shape.js"]""", page.Json("modules"));
            Assert.Equal("""{"channels":2,"shape":{"eq":true,"bands":"PK:1000:6:1:1","preamp":0,"crossfeed":0,"cut":700,"feed":4.5,"limiter":true,"ceiling":98},"fed":false}""", page.Json("workers[0].how.processorOptions"));
            Assert.True(page.Is("workers[0].from.stream === stream && workers[0].to.to === contexts[0].destination && workers[0].to.gain.value === 0"));
            Assert.Equal((false, 1), (page.Is("video.muted"), page.Number("video.volume")));

            page.Run("runs(workers[0]); advance(20)");
            Assert.Equal((1, false, 0.5), (page.Number("workers[0].to.gain.value"), page.Is("video.muted"), page.Number("video.volume")));
            page.Run("advance(20)");
            Assert.Equal((true, 0), (page.Is("video.muted"), page.Number("video.volume")));
            page.Run("sound.set({ preamp: -3 })");
            Assert.Equal(-3, page.Number("workers[0].said.pop().shape.preamp"));

            page.Run("stuck = true; contexts[0].turn('interrupted')");
            Assert.False(page.Is("video.muted"));
            page.Run("advance(40)");
            Assert.Equal(1, page.Number("video.volume"));
            page.Run("stuck = false; sound.tapped(); advance(40)");
            Assert.Equal(("running", true), (page.Text("contexts[0].state"), page.Is("video.muted")));

            // A picture that stands still gives no sound on either way, and nothing begins anew for it.
            page.Run("video.paused = true; advance(60000)");
            Assert.Equal((1, true), (page.Number("contexts.length"), page.Is("video.muted")));
            page.Run("video.paused = false; sound.set({ eq: false }); advance(60)");
            Assert.Equal((false, 1, "closed", 1), (page.Is("video.muted"), page.Number("video.volume"), page.Text("contexts[0].state"), page.Number("contexts.length")));
            Assert.Equal((0, """{"over":true}"""), (page.Number("workers[0].to ? 1 : 0"), page.Json("workers[0].said.pop()")));
        }

        /// <summary>A picture that is made again goes through the same context,
        /// since an iPhone starts a new one only after a tap. For the same
        /// reason the tap on Play makes it, before there is a picture. While
        /// nothing plays the context rests.</summary>
        [Fact]
        public void TheContext_StaysFromOnePictureToTheNext()
        {
            var page = Way("var navigator = { audioSession: { type: 'auto' } }; kept.padforge_sound = '{\"eq\":true,\"bands\":\"PK:1000:6:1:1\"}'; begins = 'suspended'; stuck = true; stream = null");
            Assert.Equal(0, page.Number("contexts.length"));
            page.Run("stuck = false; sound.tapped(); sound.tapped()");
            Assert.Equal((1, "suspended", "auto"), (page.Number("contexts.length"), page.Text("contexts[0].state"), page.Text("navigator.audioSession.type")));
            page.Run("stream = new Stream(); heard()");
            page.Run("runs(workers[0]); advance(40)");
            Assert.Equal(("running", "playback", true), (page.Text("contexts[0].state"), page.Text("navigator.audioSession.type"), page.Is("video.muted")));

            page.Run("stream = new Stream(); heard()");
            Assert.Equal((2, false), (page.Number("workers.length"), page.Is("video.muted")));
            page.Run("runs(workers[1]); advance(80)");
            Assert.True(page.Is("video.muted && workers[0].gone && workers[1].from.stream === stream && contexts.length === 1"));
            page.Run("stream = null; heard(); advance(60)");
            Assert.Equal(("suspended", "auto", false), (page.Text("contexts[0].state"), page.Text("navigator.audioSession.type"), page.Is("video.muted")));
            // Switched off while it rests, nothing of it stays.
            page.Run("sound.set({ eq: false })");
            Assert.Equal(("closed", 1), (page.Text("contexts[0].state"), page.Number("contexts.length")));
        }

        /// <summary>A sound thread that says nothing any more, or a module that
        /// does not load, leaves the sound to the element.</summary>
        [Theory]
        [InlineData("AudioWorkletNode = function () { throw new Error('no'); }", "")]
        [InlineData("", "runs(workers[0]); advance(600)")]
        public void WhatFails_LeavesTheSoundToTheElement(string before, string after)
        {
            var page = Way(before).Run(On).Run(after + "; advance(40); sound.set({ preamp: -3 }); advance(40)");
            Assert.Equal((false, 1), (page.Is("video.muted"), page.Number("video.volume")));
        }

        // The page behind Sound, with a curve of 600 by 240 pixels between its edges.
        private static PageScript Surface(string shape) => new PageScript("sound_shape.js", "play_equalizer.js").Run($$"""
            var nodes = {}, shape = Object.assign({ eq: true, bands: "", preamp: 0, crossfeed: 0, cut: 700, feed: 4.5, limiter: true, ceiling: 98 }, {{shape}});
            document.getElementById = function (id) { return nodes[id] || (nodes[id] = new Node({ left: 0, top: 0, width: 644, height: 280 })); };
            document.createElementNS = function (_, kind) { return document.createElement(kind); };
            Node.prototype.setPointerCapture = function () { };
            Node.prototype.remove = function () { var me = this; this.parentNode.children = this.parentNode.children.filter(function (c) { return c !== me; }); };
            var equalizer, shapePage = document.getElementById("shape"), $ = document.getElementById;
            // What a browser tells of the size of an element, after the script that changed it.
            var sized = [];
            function ResizeObserver(act) { this.observe = function (node) { sized.push({ node: node, width: node.clientWidth, act: act }); }; }
            window.ResizeObserver = ResizeObserver;
            function paint() { sized.forEach(function (s) { if (s.width !== s.node.clientWidth) { s.width = s.node.clientWidth; s.act([]); } }); }
            shapePage.hidden = true;
            equalizer = PlayEqualizer({ shape: shape, set: function (change) { Object.assign(shape, change); } });
            function dots() { return $("curve").children.filter(function (c) { return c.className.indexOf("dot") === 0; }); }
            function pointer(kind, node, x, y) { fire(node, kind, { clientX: x, clientY: y, pointerId: 7, button: 0 }); }
            function key(name, shift) { return fire(document.activeElement, "keydown", { key: name, shiftKey: !!shift }).defaultPrevented; }
            fire($("shapeOpen"), "click");
            """);

        /// <summary>The button beside Sound names what is on. With nothing on it
        /// says Settings, since the name of an effect would read as the one that is
        /// on. What a screen reader says has the same words in it.</summary>
        [Theory]
        [InlineData("{ eq: false }", "Settings", "Sound settings")]
        [InlineData("{ eq: false, limiter: false }", "Settings", "Sound settings")]
        [InlineData("{ }", "EQ", "Sound settings, on: EQ")]
        [InlineData("{ eq: false, crossfeed: 1 }", "Crossfeed", "Sound settings, on: Crossfeed")]
        [InlineData("{ crossfeed: 1, ceiling: 90 }", "EQ + Crossfeed + Limiter", "Sound settings, on: EQ + Crossfeed + Limiter")]
        public void TheButtonBesideSound_NamesWhatIsOn(string shape, string says, string spoken)
        {
            var page = Surface(shape);
            Assert.Equal((says, spoken), (page.Text("$('shapeOpen').textContent"), page.Text("$('shapeOpen').getAttribute('aria-label')")));
        }

        /// <summary>A point of the curve goes with a finger or the mouse, and by
        /// keys. A tenth of the curve's width is an octave, and a sixth of its
        /// height is 8 dB.</summary>
        [Fact]
        public void APointOfTheCurve_MovesItsBand()
        {
            var page = Surface("{ bands: 'PK:1000:0:1:1|LSC:100:6:0.7:1|HP:25:0:0.707:1' }");
            Assert.Equal((3, false, "EQ"), (page.Number("dots().length"), page.Is("shapePage.hidden"), page.Text("$('shapeOpen').textContent")));
            page.Run("var x = parseFloat(dots()[0].style.left), y = parseFloat(dots()[0].style.top)");
            Assert.Equal(22 + 600 * Math.Log10(50) / 3, page.Number("x"), 6);
            Assert.Equal(16 + 120, page.Number("y"));
            // Pressed beside its middle, the point keeps that distance.
            page.Run("pointer('pointerdown', dots()[0], x + 5, y - 3); pointer('pointermove', dots()[0], x + 65, y - 43)");
            Assert.Equal("PK:1995:8:1:1", page.Text("shape.bands.split('|')[0]"));
            page.Run("pointer('pointermove', dots()[0], x + 5000, y - 5000)");
            Assert.Equal("PK:20000:24:1:1", page.Text("shape.bands.split('|')[0]"));
            page.Run("pointer('pointermove', dots()[0], x + 65, y - 43); pointer('pointerup', dots()[0], x + 65, y - 43); pointer('pointermove', dots()[0], 30, 30)");
            Assert.Equal("PK:1995:8:1:1", page.Text("shape.bands.split('|')[0]"));

            page.Run("dots()[1].focus()");
            Assert.True(page.Is("key('ArrowRight') && key('ArrowUp') && key('ArrowUp', true) && key('PageUp')"));
            Assert.Equal(("LSC:106:6.6:0.805:1", "106 Hz, 6.6 dB, Q 0.805", "Band 2, Low Shelf"), (page.Text("shape.bands.split('|')[1]"),
                page.Text("dots()[1].getAttribute('aria-valuetext')"), page.Text("dots()[1].getAttribute('aria-label')")));
            // A band without a gain has none to move, and the key does not scroll the page either.
            Assert.True(page.Is("dots()[2].focus(), key('ArrowUp')"));
            Assert.Equal(("HP:25:0:0.707:1", "25 Hz, Q 0.707"), (page.Text("shape.bands.split('|')[2]"), page.Text("dots()[2].getAttribute('aria-valuetext')")));
            page.Run("key('Delete')");
            Assert.Equal((2, 2), (page.Number("dots().length"), page.Number("$('bands').children.length")));
            // A band that goes while the mouse holds it lets the next one be taken.
            page.Run("pointer('pointerdown', dots()[1], parseFloat(dots()[1].style.left), parseFloat(dots()[1].style.top)); key('Delete')");
            page.Run("x = parseFloat(dots()[0].style.left); y = parseFloat(dots()[0].style.top); pointer('pointerdown', dots()[0], x, y); pointer('pointermove', dots()[0], x - 60, y)");
            Assert.Equal("PK:1000:8:1:1", page.Text("shape.bands"));
        }

        /// <summary>A computer's browser takes the menu's scroll bar from the
        /// curve's width. It comes with one more band, or with a part of the page
        /// that opens without a script. The band at 1000 Hz stays on the line of 1k
        /// at each width.</summary>
        [Fact]
        public void TheGridAndTheCurve_HaveOneWidth()
        {
            var page = Surface("{ bands: 'PK:1000:0:1:1' }").Run("""
                function line(name) { return $("grid").children.filter(function (c) { return c.textContent === name; })[0].getAttribute("x"); }
                function off() { return Math.abs(parseFloat(line("1k")) - parseFloat(dots()[0].style.left)); }
                """);
            Assert.InRange(page.Number("off()"), 0, 1);
            page.Run("$('curve').at.width -= 15; fire($('bandAdd'), 'click'); paint()");
            Assert.Equal(22 + 585 * Math.Log10(50) / 3, page.Number("parseFloat(dots()[0].style.left)"), 6);
            Assert.InRange(page.Number("off()"), 0, 1);
            page.Run("$('curve').at.width -= 200; paint()");
            Assert.Equal(22 + 385 * Math.Log10(50) / 3, page.Number("parseFloat(dots()[0].style.left)"), 6);
            Assert.InRange(page.Number("off()"), 0, 1);
        }

        /// <summary>Reset, Clear and an import replace what took minutes to make,
        /// so each can be taken back. Text without a filter changes nothing and
        /// says so.</summary>
        [Fact]
        public void WhatReplacesTheBands_CanBeTakenBack()
        {
            var page = Surface("{ bands: 'PK:1000:3:1:1', preamp: -4, crossfeed: 9, ceiling: 80 }");
            const string Before = "PK:1000:3:1:1 -4 9 80", Now = "[shape.bands, shape.preamp, shape.crossfeed, shape.ceiling].join(' ')";
            Assert.Equal((true, "EQ + Crossfeed + Limiter", false), (page.Is("$('shapeUndo').hidden"), page.Text("$('shapeOpen').textContent"), page.Is("$('crossOwn').hidden")));
            foreach (var (act, now) in new[]
                     {
                         ("fire($('shapeReset'), 'click')", " 0 0 98"), ("fire($('bandClear'), 'click')", " -4 9 80"),
                         ("$('importText').value = 'Preamp: -6.1 dB\\nFilter 1: ON PK Fc 105 Hz Gain 5.5 dB Q 0.70'; fire($('importGo'), 'click')", "PK:105:5.5:0.7:1 -6.1 9 80"),
                     })
            {
                page.Run(act);
                Assert.Equal((now, false), (page.Text(Now), page.Is("$('shapeUndo').hidden")));
                page.Run("fire($('shapeUndo'), 'click')");
                Assert.Equal((Before, true), (page.Text(Now), page.Is("$('shapeUndo').hidden")));
            }
            Assert.Equal("Imported 1 band with a −6.1 dB preamp.", page.Text("$('importNote').textContent"));
            page.Run("$('importText').value = 'Filter 1: ON'; fire($('importGo'), 'click')");
            Assert.Equal((Before, "No filter lines in that profile. The current EQ is unchanged."), (page.Text(Now), page.Text("$('importNote').textContent")));
            page.Run("$('importText').value = ' '; fire($('importGo'), 'click')");
            Assert.Equal((Before, "Nothing to import. The current EQ is unchanged."), (page.Text(Now), page.Text("$('importNote').textContent")));
            page.Run("$('shapeBack').focus()");
            page.Run("$('shapeBack').parentNode = shapePage; key('Escape')");
            Assert.Equal((true, true), (page.Is("shapePage.hidden"), page.Is("document.activeElement === $('shapeOpen')")));
        }

        /// <summary>A file may ask for more than a filter and the preamp take,
        /// and so may a number in a band's row. What the page keeps and says is
        /// what is heard.</summary>
        [Fact]
        public void AnImportBeyondTheLimits_IsShownAsItSounds()
        {
            var page = Surface("{}").Run("$('importText').value = 'Preamp: -35 dB\\nFilter 1: ON PK Fc 47 Hz Gain -40 dB Q 30\\nFilter 2: ON PK Fc 23000 Hz Gain 3 dB Q 0.01\\nFilter 3: ON PK Fc 30000 Hz Gain 3 dB Q 1'; fire($('importGo'), 'click')");
            Assert.Equal(("PK:47:-30:20:1|PK:21600:3:0.05:1", -30), (page.Text("shape.bands"), page.Number("shape.preamp")));
            Assert.Equal("Imported 2 bands with a −30.0 dB preamp.", page.Text("$('importNote').textContent"));
            page.Run("var fields = $('bands').children[1].children[1].children.map(function (label) { return label.children[0]; }); ['5', '99', '99'].forEach(function (typed, i) { fields[i].value = typed; fire(fields[i], 'change'); })");
            Assert.Equal("PK:47:-30:20:1|PK:10:30:20:1", page.Text("shape.bands"));
        }

        /// <summary>At an address without a certificate no browser has sound
        /// threads for a page, so the page changes the samples
        /// itself.</summary>
        [Fact]
        public void WithoutACertificate_ThePageShapesTheSound()
        {
            var page = Way("plain = true").Run("sound.set({ eq: true, preamp: -6 })").Run("""
                var size = workers[0].size, from = [new Float32Array(size).fill(0.5), new Float32Array(size).fill(-0.5)], to = [new Float32Array(size), new Float32Array(size)];
                function buffer(all) { return { getChannelData: function (c) { return all[c]; } }; }
                for (var i = 0; i < 4; i++) workers[0].onaudioprocess({ inputBuffer: buffer(from), outputBuffer: buffer(to) });
                advance(40);
                """);
            Assert.Equal(0.5 * Math.Pow(10, -6 / 20.0), page.Number("to[0][10]"), 6);
            Assert.True(page.Is("video.muted"));
            Assert.Equal(-page.Number("to[0][10]"), page.Number("to[1][10]"));
        }

        /// <summary>An output for 5.1 or 7.1 gets it in Chromium, which hands
        /// out every channel of a connection. A phone's or a headphone's two
        /// stay two, and so does crossfeed, which is for a headphone.</summary>
        [Theory]
        [InlineData(8, true, 8)]
        [InlineData(6, true, 6)]
        [InlineData(7, true, 6)]
        [InlineData(2, true, 2)]
        [InlineData(8, false, 2)]
        public void TheChannels_AreTheOutputs(int outputs, bool chromium, int channels)
        {
            string offer = RemotePlayRtcTests.EdgeOffer("D/dl", "11:22");
            var page = Way((chromium ? "function MediaStreamTrackProcessor() { } " : "") + $"outputs = {outputs}; stream = null; var offer = {JsonSerializer.Serialize(offer)}");
            Assert.Equal(2, page.Number("sound.channels()"));
            page.Run("var more = sound.surround(offer)");
            Assert.Equal((channels, 0), (page.Number("sound.channels()"), page.Number("contexts.filter(function (c) { return c.state !== 'closed'; }).length")));
            Assert.Equal(channels == 2, page.Is("more === null"));
            if (channels == 2) return;

            var plan = SdpAnswer.Make(SdpOffer.Parse(page.Text("more")), IPEndPoint.Parse("192.168.1.24:8080"), new IceLiteAgent("D/dl"), "AA:BB").Plan;
            Assert.Equal((111, 127, 126), (plan.Audio, plan.Audio51, plan.Audio71));
            page.Run("sound.set({ crossfeed: 3 })");
            Assert.Equal((2, 1), (page.Number("sound.channels()"), page.Number("rooms")));
            page.Run("sound.set({ crossfeed: 0 }); sound.surround(null)");
            Assert.Equal((2, true), (page.Number("sound.channels()"), page.Is("sound.surround(offer) === null")));
        }

        /// <summary>More than two channels do not fit through Web Audio's
        /// source, so the page takes them from the track, and the sound's thread
        /// gets each piece by message. The shape is for all of them.</summary>
        [Fact]
        public void SurroundSound_ComesByMessage()
        {
            var page = Way("""
                var pieces = [], over = 0;
                function MediaStreamTrackProcessor(how) {
                    this.readable = { getReader: function () { return {
                        read: function () { return new Promise(function (done) { pieces.push(done); }); },
                        cancel: function () { over++; return Promise.resolve(); }
                    }; } };
                }
                function piece(channels, rate) {
                    pieces.shift()({ done: false, value: { numberOfChannels: channels, numberOfFrames: 480, sampleRate: rate, close: function () { },
                        copyTo: function (into, how) { if (how.format !== "f32-planar") throw new Error(how.format); into.fill(how.planeIndex + 1); } } });
                }
                outputs = 8;
                """).Run("sound.surround('m=audio 9 UDP/TLS/RTP/SAVPF 111'); " + On).Run("piece(8, 48000)").Run("piece(2, 48000)").Run("piece(8, 44100)");
            Assert.Equal((48000, 8, 0, true), (page.Number("contexts[1].sampleRate"), page.Number("contexts[1].destination.channelCount"), page.Number("workers[0].how.numberOfInputs"), page.Is("workers[0].how.processorOptions.fed")));
            Assert.Equal("[8,2]", page.Json("workers[0].said.map(function (m) { return m.sound.length; })"));
            Assert.Equal("[1,8]", page.Json("[workers[0].said[0].sound[0][0], workers[0].said[0].sound[7][479]]"));

            // Crossfeed is for two channels, which come through the source again.
            page.Run("sound.set({ crossfeed: 3 })").Run("advance(60)");
            Assert.Equal((2, 1, 2), (page.Number("workers.length"), page.Number("over"), page.Number("contexts[1].destination.channelCount")));
            Assert.True(page.Is("workers[1].from.stream === stream"));

            // A headphone took the place of the speakers after the picture began. The PC hears of it with the first thing that is
            // switched on, and the sound has two channels from there.
            page.Run("sound.set({ eq: false, crossfeed: 0 })").Run("advance(60)");
            Assert.Equal((8, 2, "closed"), (page.Number("sound.channels()"), page.Number("rooms"), page.Text("contexts[1].state")));
            page.Run("outputs = 2; sound.set({ eq: true })");
            Assert.Equal((2, 3, 3), (page.Number("sound.channels()"), page.Number("rooms"), page.Number("workers.length")));
            Assert.True(page.Is("workers[2].from.stream === stream && workers[2].how.processorOptions.channels === 2"));
        }
    }
}
