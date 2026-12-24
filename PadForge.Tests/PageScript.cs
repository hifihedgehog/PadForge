using System;
using Jint;

namespace PadForge.Tests
{
    /// <summary>
    /// One script of the web pages by itself, in Jint, on elements that the
    /// test makes. The test turns the clock and fires the events. An event goes
    /// from the window down to its element and up again, as in a browser, and
    /// tells afterward whether a script stopped what the browser does of it.
    /// </summary>
    internal sealed class PageScript
    {
        private readonly Jint.Engine _engine = new(options => options.TimeoutInterval(TimeSpan.FromSeconds(20)));

        /// <param name="scripts">Files in WebAssets/js, in the page's
        /// order.</param>
        internal PageScript(params string[] scripts)
        {
            _engine.Execute(Browser);
            foreach (string script in scripts) _engine.Execute(ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", script));
        }

        internal PageScript Run(string js) { _engine.Execute(js); return this; }
        internal string Text(string js) => _engine.Evaluate(js).ToString();
        internal double Number(string js) => _engine.Evaluate(js).AsNumber();
        internal bool Is(string js) => _engine.Evaluate(js).AsBoolean();
        internal string Json(string js) => Text("JSON.stringify(" + js + ")");

        /// <summary>
        /// <c>new Node({left, top, width, height})</c> is an element, and
        /// <c>parent.appendChild(node)</c> puts it into another one.
        /// <c>fire(node, name, values)</c> gives the event back.
        /// <c>touch(node, "touchstart", [[1, 100, 50], [2, 200, 50]])</c> is
        /// what fingers do, each with its number and its place on the page.
        /// <c>advance(ms)</c> turns the clock and runs the timers.
        /// <c>said</c> is a list for what a script sends, and
        /// <c>news()</c> empties it. RemotePlayPageTests makes the browser of a
        /// whole page of it.
        /// </summary>
        internal const string Browser = """
            var clock = 1768410800000, timers = {}, timerId = 0, frames = [], said = [];
            Date.now = function () { return clock; };
            var performance = { now: function () { return clock - 1768410800000; } };

            // Jint cuts a string where .NET's text elements end, so an emoji of several characters is one. A browser cuts at each character.
            (function (from) {
                Array.from = function (list) { return typeof list === "string" ? list.match(/[\uD800-\uDBFF][\uDC00-\uDFFF]|[\s\S]/g) || [] : from.apply(Array, arguments); };
            })(Array.from);

            function Node(at) {
                this.at = at || { left: 0, top: 0, width: 0, height: 0 };
                this.parentNode = null; this.children = []; this.listeners = []; this.attributes = {}; this.style = {};
                this.className = ""; this.value = ""; this.words = ""; this.hidden = false; this.disabled = false;
                var node = this, classes = function () { return node.className.split(" ").filter(function (c) { return c; }); };
                this.classList = {
                    contains: function (c) { return classes().indexOf(c) >= 0; },
                    add: function (c) { if (!this.contains(c)) node.className = classes().concat(c).join(" "); },
                    remove: function (c) { node.className = classes().filter(function (k) { return k !== c; }).join(" "); },
                    toggle: function (c, on) { if (on === undefined ? !this.contains(c) : on) this.add(c); else this.remove(c); }
                };
            }
            Node.prototype = {
                get clientWidth() { return this.at.width; }, get clientHeight() { return this.at.height; },
                get offsetLeft() { return this.at.left; }, get offsetTop() { return this.at.top; },
                get offsetWidth() { return this.at.width; }, get offsetHeight() { return this.at.height; },
                get textContent() { return this.words; }, set textContent(text) { this.words = String(text); this.children = []; },
                getBoundingClientRect: function () {
                    var a = this.at;
                    return { left: a.left, top: a.top, width: a.width, height: a.height, x: a.left, y: a.top, right: a.left + a.width, bottom: a.top + a.height };
                },
                setAttribute: function (name, value) { this.attributes[name] = String(value); },
                getAttribute: function (name) { return this.attributes.hasOwnProperty(name) ? this.attributes[name] : null; },
                removeAttribute: function (name) { delete this.attributes[name]; },
                appendChild: function (child) { child.parentNode = this; this.children.push(child); return child; },
                contains: function (other) { for (var n = other; n; n = n.parentNode) if (n === this) return true; return false; },
                addEventListener: function (name, act, how) {
                    how = typeof how === "object" && how ? how : { capture: !!how };
                    this.listeners.push({ name: name, act: act, capture: !!how.capture, passive: !!how.passive, once: !!how.once });
                },
                removeEventListener: function (name, act) { this.listeners = this.listeners.filter(function (l) { return l.name !== name || l.act !== act; }); },
                focus: function () {
                    var before = document.activeElement;
                    if (before === this) return;
                    document.activeElement = this;
                    if (before && before !== document.body) fire(before, "blur", {}, true);
                    fire(this, "focus", {}, true);
                },
                blur: function () { if (document.activeElement === this) { document.activeElement = document.body; fire(this, "blur", {}, true); } }
            };

            var window = new Node({ left: 0, top: 0, width: 800, height: 450 }), document = new Node();
            window.performance = performance;
            document.parentNode = window;
            document.body = document.appendChild(new Node({ left: 0, top: 0, width: 800, height: 450 }));
            document.activeElement = document.body;
            document.hidden = false;
            document.createElement = function (kind) { var node = new Node(); node.tagName = kind.toUpperCase(); return node; };
            var navigator = {};

            // alone: the event does not bubble, as focus and blur do not.
            function fire(node, name, values, alone) {
                var path = [], stopped = false, event = { type: name, target: node, defaultPrevented: false, timeStamp: performance.now() };
                for (var k in values || {}) event[k] = values[k];
                for (var n = node; n; n = n.parentNode) path.push(n);
                var act = function (at, capture) {
                    if (stopped) return;
                    event.currentTarget = at;
                    at.listeners.slice().forEach(function (l) {
                        if (l.name !== name || (at !== node && l.capture !== capture)) return;
                        event.preventDefault = function () { if (l.passive) throw new Error("preventDefault in a passive listener"); event.defaultPrevented = true; };
                        event.stopPropagation = event.stopImmediatePropagation = function () { stopped = true; };
                        if (l.once) at.removeEventListener(name, l.act);
                        l.act.call(at, event);
                    });
                };
                path.slice(1).reverse().forEach(function (at) { act(at, true); });
                act(node, false);
                if (!alone) path.slice(1).forEach(function (at) { act(at, false); });
                return event;
            }

            // The fingers that are down, on whatever element each began.
            var fingers = [];
            function touch(node, name, list) {
                var changed = list.map(function (f) {
                    var known = fingers.filter(function (d) { return d.identifier === f[0]; })[0];
                    var one = { identifier: f[0], clientX: f[1], clientY: f[2], pageX: f[1], pageY: f[2], target: known ? known.target : node };
                    fingers = fingers.filter(function (d) { return d !== known; });
                    if (name === "touchstart" || name === "touchmove") fingers.push(one);
                    return one;
                });
                return fire(changed[0].target, name, { changedTouches: changed, touches: fingers.slice(),
                    targetTouches: fingers.filter(function (d) { return d.target === changed[0].target; }) });
            }

            function setTimeout(act, delay) { timers[++timerId] = { act: act, at: clock + (delay || 0), every: 0 }; return timerId; }
            function setInterval(act, delay) { timers[++timerId] = { act: act, at: clock + delay, every: delay }; return timerId; }
            function clearTimeout(id) { delete timers[id]; }
            var clearInterval = clearTimeout;
            function advance(delay) {
                var until = clock + delay, count = 0;
                while (true) {
                    var next = Object.keys(timers).sort(function (a, b) { return timers[a].at - timers[b].at || a - b; })[0];
                    if (!next || timers[next].at > until) break;
                    if (++count > 5000) throw new Error("the timers do not settle");
                    var t = timers[next];
                    clock = t.at;
                    if (t.every) t.at += t.every; else delete timers[next];
                    t.act();
                }
                clock = until;
            }
            function requestAnimationFrame(act) { frames.push(act); return frames.length; }
            function frame() { var now = frames; frames = []; now.forEach(function (act) { act(performance.now()); }); }
            function news() { var now = said; said = []; return now; }
            """;
    }
}
