// What the PC's sound goes through on Remote Play's page: the preamp, crossfeed for a headphone, the equalizer and the
// limiter. They are PadForge's own, out of PadForge.Engine/Sound, in the same order and with the same numbers. A band does
// here what it does for a controller's headphone. It adds no delay: what goes in comes out in the same call.
//
// Three things run this file. The page draws the equalizer's curve with it. A browser's sound thread loads it as a module
// and has the processor at its end. And at an address without a certificate, where no browser has such modules, the page
// sends the sound through SoundShape.shaper itself.
//
// A shape is what js/play_sound.js keeps for this device:
//   { eq: true, bands: "PK:1050:-3.5:1.2:1|LSC:105:5.5:0.7:1", preamp: -6,        // the bands as EqBandCodec.cs writes them
//     crossfeed: 0, cut: 700, feed: 4.5,                                          // bs2b's level, 9 for the two beside it
//     limiter: true, ceiling: 98 }                                                // percent of full scale
var SoundShape = (function () {
    "use strict";
    // What a filter honors, and the ends of the other values (EqBand.cs, SoundShape.cs, CrossfeedStage.cs).
    var HZ = 10, TOP = 0.45, Q = [0.05, 20], GAIN = 30, PREAMP = [-30, 12], CUT = [300, 2000], FEED = [1, 15], CEILING = [5, 100];
    // The rate the bands are edited and drawn at. The sound has it almost always.
    var RATE = 48000;
    // The types' words in AutoEq's files and in Equalizer APO's. What they stand for is the word that is kept.
    var TYPES = { PK: "PK", PEQ: "PK", MODAL: "PK", LSC: "LSC", LS: "LSC", LSQ: "LSC", HSC: "HSC", HS: "HSC", HSQ: "HSC", HP: "HP", HPQ: "HP", LP: "LP", LPQ: "LP", NO: "NO", NOTCH: "NO" };
    // Cutoff in Hz and feed in dB of bs2b's levels: low, middle and high, the same three easier, Jan Meier, and bs2b's default.
    var LEVELS = [null, [360, 6], [500, 4.5], [700, 3], [360, 8.4], [500, 7.2], [700, 6], [650, 9.5], [700, 4.5]], OWN = 9;
    var PART = 128;                                      // so many samples of a channel at once

    function clamp(value, least, most) { return Math.min(Math.max(value, least), most); }
    function number(value, otherwise) { return typeof value === "number" && isFinite(value) ? value : otherwise; }
    function gains(type) { return type === "PK" || type === "LSC" || type === "HSC"; }
    // A band at half the rate and above lies over everything there is to hear. Only a low shelf and a high pass change what is below them.
    function above(band, rate) { return band.hz >= rate / 2 && band.type !== "LSC" && band.type !== "HP"; }

    // ── The bands as text ────────────────────────────────

    function short(value, places) { var by = Math.pow(10, places); return String(Math.round(value * by) / by); }

    function encode(bands) {
        return bands.map(function (b) { return [b.type, short(b.hz, 2), short(b.gain, 2), short(b.q, 3), b.on ? 1 : 0].join(":"); }).join("|");
    }

    function decode(text) {
        var bands = [];
        String(text || "").split("|").forEach(function (part) {
            var f = part.split(":"), type = TYPES[f[0].toUpperCase()], hz = parseFloat(f[1]);
            if (f.length < 4 || type !== f[0].toUpperCase() || !isFinite(hz)) return;
            var gain = parseFloat(f[2]), q = parseFloat(f[3]);
            bands.push({ type: type, hz: hz, gain: isFinite(gain) ? gain : 0, q: isFinite(q) && q > 0 ? q : 0.707, on: f[4] !== "0" });
        });
        return bands;
    }

    // ── AutoEq's files ───────────────────────────────────

    // ParametricEQ.txt and FixedBandEQ.txt have lines like "Filter 1: ON PK Fc 105 Hz Gain -3.5 dB Q 0.70" behind a
    // "Preamp: -6.0 dB". GraphicEQ.txt has one line with the levels of a curve, "GraphicEQ: 20 -0.2; 21 -0.3". Both are
    // Equalizer APO's, and a line means what AutoEqProfile.cs makes of it.
    var NUMBER = "([-+]?[\\d.,\\s]*\\d(?:e[-+]?\\d+)?)";
    function line(pattern) { return new RegExp(pattern, "i"); }
    var FILTER = line("^\\s*Filter[^:]*:\\s*(ON|OFF)\\s+(\\w+)(.*)"), BEFORE = line("^\\s*Preamp\\s*:\\s*" + NUMBER), CHANNEL = line("^\\s*Channel\\s*:(.*)"), GRAPHIC = line("^\\s*GraphicEQ\\s*:(.*)");
    var FC = line("\\sFc\\s*" + NUMBER + "\\s*H\\s*z"), BY = line("\\sGain\\s*" + NUMBER + "\\s*dB"), WIDTH = line("\\sQ\\s*" + NUMBER), OCTAVES = line("\\sBW\\s+Oct\\s*" + NUMBER), SLOPE = line("^\\s*" + NUMBER + "\\s*dB");

    // The number that was found, or nothing. The last mark in it is the decimal mark.
    function value(match) {
        if (!match) return null;
        var text = match[1].replace(/\s/g, "").replace(/,/g, "."), mark = text.lastIndexOf(".");
        if (mark > 0) text = text.slice(0, mark).replace(/\./g, "") + text.slice(mark);
        return Math.abs(text) < 3.4e38 ? Number(text) : null;
    }

    function readBand(type, rest) {
        var kind = TYPES[type], found = FC.exec(rest), hz = value(found) || 0, gain = value(BY.exec(rest)) || 0, q = value(WIDTH.exec(rest)) || 0;
        // Room EQ Wizard writes 1,000 Hz for a thousand.
        if (hz < 24 && found && /^\d+[.,]\d{3}$/.test(found[1])) hz *= 1000;
        if (!kind || !(hz > 0)) return null;
        if (kind === "LSC" || kind === "HSC") {
            // The cookbook's slope S is 1 at 12 dB an octave, and a shelf that names neither a slope nor a Q has 0.9. LS and HS with
            // one of them name the corner, where the shelf has nearly all of its gain. The others name the middle.
            var a = Math.pow(10, gain / 40), both = a + 1 / a, s = (value(SLOPE.exec(rest)) || 0) / 12;
            var corner = (type === "LS" || type === "HS") && (s > 0 || q > 0);
            if (s <= 0 && q <= 0) s = 0.9;
            if (s > 0) q = 1 / Math.sqrt(Math.max(both * (1 / s - 1) + 2, 1 / (Q[1] * Q[1])));
            else s = 1 / ((1 / (q * q) - 2) / both + 1);
            if (corner) hz *= Math.pow(10, (kind === "LSC" ? 1 : -1) * Math.abs(gain) / 80 / s);
        } else {
            var octaves = value(OCTAVES.exec(rest)), w = 2 * Math.PI * Math.min(hz, TOP * RATE) / RATE;
            if (octaves > 0) q = 1 / (2 * Math.sinh(Math.LN2 / 2 * octaves * w / Math.sin(w)));
            else if (kind === "NO" && q <= 0) q = Q[1];
        }
        return { type: kind, hz: hz, gain: gain, q: q > 0 ? q : 0.707, on: true };
    }

    // The points of a graphic equalizer, in the order of their frequencies. A comma is the decimal mark only where there is no
    // period.
    function readCurve(text) {
        if (text.indexOf(".") < 0) text = text.replace(/,/g, ".");
        var points = [], one = /([\d.]+(?:e[-+]?\d+)?)[\s,]+([-+]?[\d.]+(?:e[-+]?\d+)?)/gi, m;
        while ((m = one.exec(text))) if (Number(m[1]) > 0 && isFinite(m[1]) && isFinite(m[2])) points.push([Number(m[1]), Number(m[2])]);
        return points.sort(function (x, y) { return x[0] - y[0]; });
    }

    /// The bands and the preamp of such a file. Lines of another kind are passed over, and so is a band over everything there is
    /// to hear. Several preamps add up, and where the two ears have other filters the left one's count. rounds: how long the
    /// bands of a graphic equalizer are moved at most.
    function read(text, rounds) {
        var found = { bands: [], preamp: 0 }, left = true;
        String(text || "").split("\n").forEach(function (words) {
            var m = CHANNEL.exec(words);
            if (m) left = /\b(all|L|1)\b/i.test(m[1]);
            if (!left) return;
            if ((m = BEFORE.exec(words))) found.preamp += value(m) || 0;
            else if ((m = FILTER.exec(words))) {
                var band = readBand(m[2].toUpperCase(), m[3]);
                if (!band) return;
                band.on = m[1].toUpperCase() === "ON";
                found.bands.push(band);
            } else if ((m = GRAPHIC.exec(words))) {
                var curve = readCurve(m[1]);
                if (!curve.length) return;
                var fitted = fit(curve, rounds || 25);
                found.bands = found.bands.concat(fitted.bands);
                found.preamp += fitted.preamp;
            }
        });
        found.bands = found.bands.filter(function (b) { return !above(b, RATE); });
        return found;
    }

    // Finds the bands that sound like a curve, as EqFit.cs does it: 31 of them begin evenly over everything there is to hear, and
    // the method of Levenberg and Marquardt moves the frequency, the gain and the Q of all of them at once until they lie on
    // the curve. Over AutoEq's published files that leaves a twentieth of a dB on average. It ends with the round that wins less
    // than a hundredth, because somebody waits for it with a phone in the hand.
    function fit(curve, rounds) {
        var BANDS = 31, LOW = 20, HIGH = 20000, POINTS = 256, LAST = 3 * BANDS, COSTS = 0.01;      // COSTS keeps two neighbors from working against each other
        var ENDS = [[Math.log2(LOW), Math.log2(HIGH)], [-20, 20], [Math.log2(0.2), Math.log2(10)]], DB = 10 / Math.LN10;
        function room() { return new Float64Array(POINTS); }
        function triangle() { for (var all = [], i = 0; i <= LAST; i++) all.push(new Float64Array(i + 1)); return all; }
        var places = room(), wanted = room(), x = new Float64Array(LAST + 1), apart = Math.log2(HIGH / LOW) / (BANDS - 1), i, j, k, at = 0;
        for (i = 0; i < POINTS; i++) {
            var hz = LOW * Math.pow(HIGH / LOW, i / (POINTS - 1));
            places[i] = Math.pow(Math.tan(Math.PI * hz / RATE), 2);
            while (at < curve.length && curve[at][0] < hz) at++;
            if (at === 0 || at === curve.length) wanted[i] = curve[Math.max(0, at - 1)][1];
            else {
                var l = curve[at - 1], r = curve[at];
                wanted[i] = l[1] + (r[1] - l[1]) * Math.log(hz / l[0]) / Math.log(r[0] / l[0]);
            }
            x[LAST] += wanted[i] / POINTS;
        }
        // Each band reaches over its neighbors.
        for (i = 0; i < BANDS; i++) {
            x[3 * i] = ENDS[0][0] + i * apart;
            x[3 * i + 2] = -Math.log2(2 * Math.sinh(Math.LN2 / 2 * 1.7 * apart));
        }
        // The cookbook's peaking filter as a fraction. With t for tan²(w/2) at a place, c for the same at the filter's own
        // frequency and A² for its gain, its power there is ((c-t)² + up t) / ((c-t)² + down t), up being c A²/Q² and down c/(A² Q²).
        function peak(x, i) {
            var w = 2 * Math.PI * Math.pow(2, x[3 * i]) / RATE, tan = Math.tan(w / 2), c = tan * tan, a = Math.pow(10, x[3 * i + 1] / 20), q = Math.pow(4, x[3 * i + 2]);
            return { c: c, up: c * a / q, down: c / a / q, octave: w * Math.LN2 * tan * (1 + c) };      // octave: how much c grows with one
        }
        var power = room();
        function cost(x, errors) {
            var sum = 0, i, k;
            power.fill(1);
            for (i = 0; i < BANDS; i++) {
                var p = peak(x, i), c = p.c, up = p.up, down = p.down;
                for (k = 0; k < POINTS; k++) {
                    var t = places[k], off = (c - t) * (c - t);
                    power[k] *= (off + up * t) / (off + down * t);
                }
                sum += COSTS * x[3 * i + 1] * x[3 * i + 1];
            }
            for (k = 0; k < POINTS; k++) {
                errors[k] = x[LAST] - wanted[k] + DB * Math.log(power[k]);
                sum += errors[k] * errors[k];
            }
            return sum;
        }
        // How much each unknown moves the level at each place.
        var slope = [];
        while (slope.length < LAST) slope.push(room());
        slope.push(room().fill(1));
        function slopes(x) {
            for (var i = 0; i < BANDS; i++) {
                var p = peak(x, i), c = p.c, byHz = slope[3 * i], byGain = slope[3 * i + 1], byQ = slope[3 * i + 2];
                for (var k = 0; k < POINTS; k++) {
                    var t = places[k], off = c - t, up = p.up * t, down = p.down * t, top = 1 / (off * off + up), low = 1 / (off * off + down);
                    byHz[k] = DB * p.octave * ((2 * off + up / c) * top - (2 * off + down / c) * low);
                    byGain[k] = (up * top + down * low) / 2;
                    byQ[k] = -2 * Math.LN2 * DB * (up * top - down * low);
                }
            }
        }
        function product(a, b) {
            for (var sum = 0, k = 0; k < POINTS; k += 4) sum += a[k] * b[k] + a[k + 1] * b[k + 1] + a[k + 2] * b[k + 2] + a[k + 3] * b[k + 3];
            return sum;
        }
        // Cholesky's method. The matrix is the same on both sides of its diagonal, and only the lower half is there.
        function solve(matrix, side) {
            var i, j, k, n = side.length;
            for (i = 0; i < n; i++) for (j = 0; j <= i; j++) {
                var mine = matrix[i], other = matrix[j], sum = mine[j];
                for (k = 0; k < j; k++) sum -= mine[k] * other[k];
                mine[j] = i === j ? Math.sqrt(Math.max(sum, 1e-12)) : sum / other[j];
            }
            for (i = 0; i < n; i++) {
                for (k = 0; k < i; k++) side[i] -= matrix[i][k] * side[k];
                side[i] /= matrix[i][i];
            }
            for (i = n - 1; i >= 0; i--) {
                for (k = i + 1; k < n; k++) side[i] -= matrix[k][i] * side[k];
                side[i] /= matrix[i][i];
            }
        }
        var errors = room(), rest = room(), costs = cost(x, errors), damping = 0.01, better = true, won = 1;
        var square = triangle(), damped = triangle(), ahead = new Float64Array(LAST + 1), side = new Float64Array(LAST + 1), next = new Float64Array(LAST + 1);
        for (var round = 0; round < rounds && better && won > 0.01; round++) {
            slopes(x);
            for (i = 0; i <= LAST; i++) {
                for (j = 0; j <= i; j++) square[i][j] = product(slope[i], slope[j]);
                ahead[i] = product(slope[i], errors);
                if (i < LAST && i % 3 === 1) { square[i][i] += COSTS; ahead[i] += COSTS * x[i]; }
            }
            for (better = false; !better && damping < 1e8;) {
                for (i = 0; i <= LAST; i++) {
                    damped[i].set(square[i]);
                    damped[i][i] += damping * (square[i][i] + 1e-3);
                }
                side.set(ahead);
                solve(damped, side);
                for (i = 0; i <= LAST; i++) next[i] = i === LAST ? x[i] - side[i] : clamp(x[i] - side[i], ENDS[i % 3][0], ENDS[i % 3][1]);
                var now = cost(next, rest), was;
                better = now < costs;
                damping = better ? Math.max(damping / 4, 1e-9) : damping * 4;
                if (!better) continue;
                won = 1 - now / costs;
                costs = now;
                was = x; x = next; next = was;
                was = errors; errors = rest; rest = was;
            }
        }
        var bands = [];
        for (i = 0; i < BANDS; i++) {
            var band = { type: "PK", hz: Number(short(Math.pow(2, x[3 * i]), 1)), gain: Number(short(x[3 * i + 1], 2)), q: Number(short(Math.pow(2, x[3 * i + 2]), 2)), on: true };
            if (Math.abs(band.gain) >= 0.05) bands.push(band);
        }
        return { bands: bands.sort(function (x, y) { return x.hz - y.hz; }), preamp: Number(short(x[LAST], 2)) };
    }

    // ── One filter ───────────────────────────────────────

    // Robert Bristow-Johnson's Audio EQ Cookbook, as Biquad.cs has it: b0, b1, b2, a1 and a2, each divided by a0. The Q of a
    // shelf is a Q too, as AutoEq takes it. A BiquadFilterNode has the other types just so, its shelves without any Q.
    function filter(band, rate) {
        var w = 2 * Math.PI * clamp(band.hz, HZ, TOP * rate) / rate, cos = Math.cos(w), alpha = Math.sin(w) / (2 * clamp(band.q, Q[0], Q[1]));
        var a = Math.pow(10, clamp(band.gain, -GAIN, GAIN) / 40), s = 2 * Math.sqrt(a) * alpha;
        function made(b0, b1, b2, a0, a1, a2) { return [b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0]; }
        switch (band.type) {
            case "LSC": return made(a * (a + 1 - (a - 1) * cos + s), 2 * a * (a - 1 - (a + 1) * cos), a * (a + 1 - (a - 1) * cos - s),
                a + 1 + (a - 1) * cos + s, -2 * (a - 1 + (a + 1) * cos), a + 1 + (a - 1) * cos - s);
            case "HSC": return made(a * (a + 1 + (a - 1) * cos + s), -2 * a * (a - 1 + (a + 1) * cos), a * (a + 1 + (a - 1) * cos - s),
                a + 1 - (a - 1) * cos + s, 2 * (a - 1 - (a + 1) * cos), a + 1 - (a - 1) * cos - s);
            case "HP": return made((1 + cos) / 2, -1 - cos, (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            case "LP": return made((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            case "NO": return made(1, -2 * cos, 1, 1 + alpha, -2 * cos, 1 - alpha);
            default: return made(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
        }
    }

    /// How many times louder a tone of that frequency gets.
    function magnitude(f, hz, rate) {
        var w = 2 * Math.PI * hz / rate, c1 = Math.cos(w), s1 = Math.sin(w), c2 = Math.cos(2 * w), s2 = Math.sin(2 * w);
        var bottom = Math.hypot(1 + f[3] * c1 + f[4] * c2, f[3] * s1 + f[4] * s2);
        return bottom < 1e-12 ? 1 : Math.hypot(f[0] + f[1] * c1 + f[2] * c2, f[1] * s1 + f[2] * s2) / bottom;
    }

    /// What the bands that are on do to such tones, in dB: one number for each frequency.
    function curve(bands, frequencies) {
        var filters = bands.filter(function (b) { return b.on; }).map(function (b) { return filter(b, RATE); });
        return frequencies.map(function (hz) {
            return 20 * Math.log10(Math.max(1e-6, filters.reduce(function (sum, f) { return sum * magnitude(f, hz, RATE); }, 1)));
        });
    }

    // ── What can be heard of a shape ─────────────────────

    // A band of 0 dB changes nothing, and at the rate of a telephone most of a headphone's bands lie above everything that is
    // there. Crossfeed is for the two sides of a headphone.
    function heard(shape, channels, rate) {
        var eq = !!shape && !!shape.eq, level = shape && channels === 2 ? shape.crossfeed : 0;
        return {
            preamp: eq ? clamp(number(shape.preamp, 0), PREAMP[0], PREAMP[1]) : 0,
            bands: !eq ? [] : decode(shape.bands).filter(function (b) {
                return b.on && !(gains(b.type) && Math.abs(b.gain) < 0.01) && !above(b, rate);
            }),
            cross: level === OWN ? [clamp(number(shape.cut, 700), CUT[0], CUT[1]), clamp(number(shape.feed, 4.5), FEED[0], FEED[1])] : LEVELS[level] || null,
            ceiling: shape && shape.limiter ? clamp(number(shape.ceiling, 98), CEILING[0], CEILING[1]) / 100 : 0
        };
    }

    // The two filters of bs2b (bs2b.c, init), scaled as openal-soft does it (core/bs2b.cpp, MIT), so that they come to
    // exactly one at 0 Hz. See CrossfeedStage.cs.
    function crossfeed(cut, feed, rate) {
        var low = -5 / 6 * feed - 3, high = feed / 6 - 3, gLow = Math.pow(10, low / 20), gHigh = 1 - Math.pow(10, high / 20), g = 1 / (1 - gHigh + gLow);
        var x = Math.exp(-2 * Math.PI * cut / rate), y = Math.exp(-2 * Math.PI * cut * Math.pow(2, (low - 20 * Math.log10(gHigh)) / 12) / rate);
        return { a0Low: gLow * (1 - x) * g, b1Low: x, a0High: (1 - gHigh * (1 - y)) * g, a1High: -y * g, b1High: y };
    }

    // ── The way through it ───────────────────────────────

    function rooms(channels, length) { var all = []; while (all.length < channels) all.push(new Float64Array(length)); return all; }

    // A filter's tail goes on into numbers so small that a processor takes a hundred times as long for each, and a sample
    // that is no number would never leave.
    function flush(places) { for (var i = 0; i < places.length; i++) if (!(Math.abs(places[i]) >= 1e-20 && isFinite(places[i]))) places[i] = 0; }

    // The values as filters, with what they have heard.
    function chain(want, rate, channels) {
        var filters = want.bands.map(function (b) { return filter(b, rate); }), gain = Math.pow(10, want.preamp / 20), cross = want.cross && crossfeed(want.cross[0], want.cross[1], rate);
        // What one filter gives is what the next one hears, so the last two samples are kept once for each place between them.
        var places = rooms(channels, 2 * filters.length + 2), ears = new Float64Array(4), env = new Float64Array(1);
        var attack = 1 - Math.exp(-1 / (0.001 * rate)), release = 1 - Math.exp(-1 / (0.08 * rate)), ceiling = want.ceiling;
        return {
            places: places, ears: ears, env: env, cross: !!cross, limits: ceiling > 0,
            // Begins where the one before it stands. A filter that is new begins as though it had let everything through.
            goOn: function (before) {
                var old = before.places[0].length;
                for (var c = 0; c < channels; c++) for (var i = 0; i < places[c].length; i += 2) {
                    var from = Math.min(i, old - 2);
                    places[c][i] = before.places[c][from];
                    places[c][i + 1] = before.places[c][from + 1];
                }
                if (before.cross) ears.set(before.ears);
                if (before.limits) env.set(before.env);
            },
            // sound has an array for each channel, whose first n samples are changed.
            run: function (sound, n) {
                var c, i, k;
                if (gain !== 1) for (c = 0; c < channels; c++) for (i = 0; i < n; i++) sound[c][i] *= gain;
                if (cross) {
                    var left = sound[0], right = sound[1], lowL = ears[0], highL = ears[1], lowR = ears[2], highR = ears[3];
                    for (i = 0; i < n; i++) {
                        var l = left[i], r = right[i];
                        var ll = cross.a0High * l + highL, lr = cross.a0Low * l + lowL, rl = cross.a0Low * r + lowR, rr = cross.a0High * r + highR;
                        highL = cross.a1High * l + cross.b1High * ll;
                        lowL = cross.b1Low * lr;
                        lowR = cross.b1Low * rl;
                        highR = cross.a1High * r + cross.b1High * rr;
                        left[i] = ll + rl;
                        right[i] = lr + rr;
                    }
                    ears[0] = lowL; ears[1] = highL; ears[2] = lowR; ears[3] = highR;
                    flush(ears);
                }
                for (c = 0; c < channels; c++) {
                    var s = sound[c], at = places[c];
                    for (k = 0; k < filters.length; k++) {
                        var f = filters[k], b0 = f[0], b1 = f[1], b2 = f[2], a1 = f[3], a2 = f[4];
                        var x1 = at[2 * k], x2 = at[2 * k + 1], y1 = at[2 * k + 2], y2 = at[2 * k + 3];
                        for (i = 0; i < n; i++) {
                            var x = s[i], y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                            x2 = x1; x1 = x; y2 = y1; y1 = y;
                            s[i] = y;
                        }
                        at[2 * k] = x1; at[2 * k + 1] = x2;
                    }
                    // The last place: what the last filter gave, or what the first one that comes will have heard.
                    k = 2 * filters.length;
                    at[k + 1] = n > 1 ? s[n - 2] : at[k];
                    at[k] = s[n - 1];
                    flush(at);
                }
                if (!ceiling) return;
                // One gain for all channels, from the loudest of them, so that nothing moves to another place. It comes too late
                // for the first samples of a bang, and the ceiling holds for those too.
                var e = env[0];
                for (i = 0; i < n; i++) {
                    var peak = 0;
                    for (c = 0; c < channels; c++) peak = Math.max(peak, Math.abs(sound[c][i]));
                    e += (peak > e ? attack : release) * (peak - e);
                    var by = e > ceiling ? ceiling / e : 1;
                    for (c = 0; c < channels; c++) sound[c][i] = clamp(sound[c][i] * by, -ceiling, ceiling);
                }
                env[0] = e;
                flush(env);
            }
        };
    }

    /// Changes a sound as a shape says. New values come in over 20 ms: the sound goes through the old filters and the new
    /// ones meanwhile, and from one to the other.
    function shaper(rate, channels) {
        var TURN = Math.round(0.02 * rate), a = rooms(channels, PART), b = rooms(channels, PART);
        var last = JSON.stringify(heard(null, channels, rate)), now = chain(JSON.parse(last), rate, channels), before = null, next = null, runs = false, turned = 0;
        return {
            set: function (shape) {
                var want = heard(shape, channels, rate), text = JSON.stringify(want);
                if (text === last) return;
                last = text;
                next = want;
            },
            /// sound has an array for each channel, and its first frames samples are changed.
            run: function (sound, frames) {
                for (var at = 0, n; at < frames; at += n) {
                    if (next && !before) {
                        var made = chain(next, rate, channels);
                        next = null;
                        if (runs) { made.goOn(now); before = now; turned = 0; }
                        now = made;
                    }
                    n = Math.min(PART, frames - at, before ? TURN - turned : PART);
                    var c, i;
                    for (c = 0; c < channels; c++) for (i = 0; i < n; i++) a[c][i] = sound[c][at + i];
                    if (before) {
                        for (c = 0; c < channels; c++) b[c].set(a[c]);
                        before.run(b, n);
                    }
                    now.run(a, n);
                    for (c = 0; c < channels; c++) for (i = 0; i < n; i++) {
                        var way = before ? (turned + i + 1) / TURN : 1;
                        sound[c][at + i] = before ? b[c][i] + (a[c][i] - b[c][i]) * way * way * (3 - 2 * way) : a[c][i];
                    }
                    if (before && (turned += n) === TURN) before = null;
                }
                runs = true;
            }
        };
    }

    /// Sound that comes by message, 10 ms at a time, for a thread that takes 128 samples at once. It begins with 20 ms in
    /// hand. 10 of them stay, and after each gap 10 more, up to 50, until a minute has passed without one. What is left over
    /// beyond that at every moment of five seconds is only delay and is passed over.
    function queue(channels, rate) {
        var STEP = Math.round(rate / 100), LENGTH = 50 * STEP, ring = rooms(channels, LENGTH), first = 0, held = 0;
        var spare = STEP, runs = false, least = LENGTH, seen = 0, quiet = 0;
        return {
            /// parts has an array for each channel, and may have fewer than this has.
            put: function (parts) {
                var n = Math.min(parts[0].length, LENGTH), over = Math.max(0, held + n - LENGTH), c, i;
                first = (first + over) % LENGTH;
                held -= over;
                for (c = 0; c < channels; c++) for (i = 0; i < n; i++) ring[c][(first + held + i) % LENGTH] = c < parts.length ? parts[c][i] : 0;
                held += n;
            },
            /// Fills the first n samples of each channel. False when there is nothing to fill them with.
            take: function (out, n) {
                var c, i;
                if (!runs && held >= spare + Math.max(STEP, n)) { runs = true; least = LENGTH; seen = quiet = 0; }
                if (!runs || held < n) {
                    if (runs) spare = Math.min(spare + STEP, 5 * STEP);
                    runs = false;
                    for (c = 0; c < channels; c++) for (i = 0; i < n; i++) out[c][i] = 0;
                    return false;
                }
                least = Math.min(least, held - n);
                seen += n;
                var jump = 0;
                if (seen >= 5 * rate) {
                    if (++quiet >= 12) { spare = Math.max(spare - STEP, STEP); quiet = 0; }
                    if (least > spare + STEP / 2) jump = least - spare;
                    least = LENGTH;
                    seen = 0;
                }
                for (c = 0; c < channels; c++) for (i = 0; i < n; i++) {
                    var x = ring[c][(first + i) % LENGTH];
                    out[c][i] = jump ? x + (ring[c][(first + jump + i) % LENGTH] - x) * (i + 1) / n : x;
                }
                first = (first + jump + n) % LENGTH;
                held -= jump + n;
                return true;
            }
        };
    }

    return {
        RATE: RATE, HZ: [HZ, TOP * RATE], Q: Q, GAIN: [-GAIN, GAIN], PREAMP: PREAMP, CUT: CUT, FEED: FEED, CEILING: CEILING, LEVELS: LEVELS, OWN: OWN,
        gains: gains, encode: encode, decode: decode, read: read, curve: curve, heard: heard, shaper: shaper, queue: queue
    };
})();

// On the browser's sound thread. processorOptions: channels, shape, and fed when the sound comes by message and not through
// an input. Messages: { sound: [an array for each channel] }, { shape: … }, and { over: true } at the end. Ten times a second it
// says whether sound comes.
if (typeof registerProcessor === "function") registerProcessor("sound-shape", class extends AudioWorkletProcessor {
    constructor(options) {
        super();
        var own = options.processorOptions;
        this.shaper = SoundShape.shaper(sampleRate, own.channels);
        this.shaper.set(own.shape);
        this.queue = own.fed ? SoundShape.queue(own.channels, sampleRate) : null;
        this.began = this.over = false;
        this.next = 0;
        this.port.onmessage = (e) => {
            if (e.data.sound) this.queue.put(e.data.sound);
            else if (e.data.shape) this.shaper.set(e.data.shape);
            else this.over = true;
        };
    }

    process(inputs, outputs) {
        var into = outputs[0], from = inputs[0], n = into[0].length;
        // A browser may give an input without channels while the PC is silent, so there only the first sound counts.
        if (this.queue) this.began = this.queue.take(into, n);
        else if (from.length) this.began = true;
        if (!this.queue) for (var c = 0; c < from.length && c < into.length; c++) into[c].set(from[c]);
        this.shaper.run(into, n);
        if ((this.next -= n) <= 0) { this.next = sampleRate / 10; this.port.postMessage({ runs: this.began }); }
        return !this.over;
    }
});
