using System;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A stick of the phone page with the library that reads it
    /// (nipplejs.min.js). The library measured where the stick lies when the
    /// stick was made, and the page fits its picture into the window after
    /// that. So a finger on the middle of a stick pushed it to the side, until
    /// the phone was turned or the browser's bar went away.</summary>
    public class PhoneStickTests
    {
        /// <summary>The page with one stick in the middle of a picture of
        /// 1000 by 600. Elements lie where their style puts them: the stick's
        /// zone in the touch layer by its shares, and what the library makes
        /// in the middle of the zone.</summary>
        /// <param name="pointers">The browser has pointer events. An iPhone with
        /// iOS 12 has touch events alone.</param>
        private static PageScript Page(bool pointers = true)
        {
            string script = ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "controller_client.js").Replace("\r", "");
            int start = script.IndexOf("    function setupOneStick(", StringComparison.Ordinal), end = script.LastIndexOf("})();", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            var page = new PageScript().Run(pointers ? "window.PointerEvent = function () {};" : "window.ontouchstart = null;").Run("""
                window.pageXOffset = window.pageYOffset = 0;
                document.createElement = function () {
                    var node = new Node();
                    node.getBoundingClientRect = function () {
                        var zone = this.parentNode.getBoundingClientRect();
                        return { left: zone.left + zone.width / 2, top: zone.top + zone.height / 2, width: 0, height: 0 };
                    };
                    return node;
                };
                Node.prototype.removeChild = function (child) { this.children.splice(this.children.indexOf(child), 1); return child; };
                function Event(type) { this.type = type; }
                Node.prototype.dispatchEvent = function (event) { fire(this, event.type, event); };
                document.documentElement = document.body;
                var layer = { left: 0, top: 0, width: 844, height: 390 }, zone = document.body.appendChild(new Node());
                zone.getBoundingClientRect = function () {
                    var share = function (side) { return parseFloat(zone.style[side]) / 100; };
                    return { left: layer.left + share('left') * layer.width, top: layer.top + share('top') * layer.height,
                             width: share('width') * layer.width, height: share('height') * layer.height };
                };
                document.getElementById = function () { return zone; };
                var layout = { baseWidth: 1000, baseHeight: 600, stickMaxTravel: 30,
                               overlays: [{ target: 'LeftThumbRing', x: 200, y: 180, w: 120, h: 120, inputKind: 'axis' }] };
                var ring = new Node(), overlayImages = { LeftThumbRing: ring }, scaleFactor = 1, resyncFns = [], releaseFns = [];
                function send(what) { said.push(what); } function haptic() {} function setOverlayActive() {}
                // What a finger does that far from the stick's middle. Each finger that comes down has a number of its own.
                function finger(what, right, down, id) {
                    var at = zone.getBoundingClientRect(), x = at.left + at.width / 2 + right, y = at.top + at.height / 2 + down;
                    if (!window.PointerEvent) {
                        touch(zone, { pointerdown: 'touchstart', pointermove: 'touchmove', pointerup: 'touchend', pointercancel: 'touchcancel' }[what], [[id, x, y]]);
                        return;
                    }
                    fire(what === 'pointerdown' ? zone : document, what,
                        { pointerId: id || 1, pageX: x + window.pageXOffset, pageY: y + window.pageYOffset, clientX: x, clientY: y });
                }
                function leave() { releaseFns.forEach(function (letGo) { letGo(); }); }
                // Where the stick stands, from its last messages: each axis as a share of its way.
                var stands = [0, 0];
                function stick() {
                    news().forEach(function (m) { if (m.kind === 'axis') stands[m.code] = Math.round((m.value - 32767) / 327.67); });
                    return stands.join(', ');
                }
                function clicks() { return news().filter(function (m) { return m.kind === 'button'; }).map(function (m) { return m.code + ':' + m.value; }).join(' '); }
                """);
            page.Run(ExtrasPageTests.RepoText("PadForge.App", "WebAssets", "js", "nipplejs.min.js"));
            return page.Run("var nipplejs = window.nipplejs || this.nipplejs;").Run(script[start..end])
                .Run("setupOneStick('left-stick-zone', 'LeftThumbRing', 'LeftThumbButton', 0, 1, 8);");
        }

        [Theory]
        // The picture fitted into an iPhone's window, with Safari's bar above it.
        [InlineData("layer = { left: 91, top: 0, width: 552, height: 331 };")]
        // A picture wider than the window.
        [InlineData("layer = { left: 0, top: 60, width: 734, height: 210 };")]
        // A page that is scrolled.
        [InlineData("layer = { left: 91, top: 0, width: 552, height: 331 }; window.pageXOffset = 12; window.pageYOffset = 40;")]
        public void AStickIsReadFromWhereItLies_NotFromWhereItWasMade(string fitted)
        {
            var page = Page().Run(fitted);
            page.Run("finger('pointerdown', 0, 0);");
            Assert.Equal("0, 0", page.Text("stick()"));
            page.Run("finger('pointermove', 25, 0);");
            Assert.Equal("50, 0", page.Text("stick()"));
            Assert.Equal("translate(15px, 0px)", page.Text("ring.style.transform").Replace("-0px", "0px"));
            page.Run("finger('pointermove', 0, -50);");
            Assert.Equal("0, -100", page.Text("stick()"));
            page.Run("finger('pointerup', 0, -50);");
            Assert.Equal("0, 0", page.Text("stick()"));

            // The picture moves between two touches, and no resize tells of it.
            page.Run("layer.left += 37; layer.top += 11; finger('pointerdown', 0, 0);");
            Assert.Equal("0, 0", page.Text("stick()"));
        }

        /// <summary>A phone takes a touch away for a gesture of its own or for a
        /// call, and a page that is left hears no more of it. The stick goes back
        /// to its middle then, and the next finger moves it. However short such a
        /// touch was, it is no click of the stick, as a tap is.</summary>
        [Theory]
        [InlineData(true, "finger('pointercancel', 0, 0, id)")]
        [InlineData(true, "leave()")]
        [InlineData(false, "finger('pointercancel', 0, 0, id)")]
        [InlineData(false, "leave()")]
        public void AStickWhoseTouchIsTakenAway_LetsGo(bool pointers, string taken)
        {
            var page = Page(pointers).Run("function take(id) { " + taken + "; }").Run("finger('pointerdown', 0, 0, 4); finger('pointermove', 25, 0, 4);");
            Assert.Equal("50, 0", page.Text("stick()"));
            page.Run("take(4);");
            Assert.Equal("0, 0", page.Text("stick()"));
            page.Run("finger('pointerdown', 0, 0, 5); finger('pointermove', 0, 25, 5);");
            Assert.Equal("0, 50", page.Text("stick()"));
            page.Run("finger('pointerup', 0, 25, 5);");
            Assert.Equal("0, 0", page.Text("stick()"));

            page.Run("finger('pointerdown', 0, 0, 6); advance(50); take(6); advance(200);");
            Assert.Equal("", page.Text("clicks()"));
            page.Run("finger('pointerdown', 0, 0, 7); advance(50); finger('pointerup', 0, 0, 7); advance(200);");
            Assert.Equal("8:1 8:0", page.Text("clicks()"));
        }

        /// <summary>The stick is its first finger's. Another one on it, or on
        /// another control, can be taken away while it is held.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnotherFingerThatIsTakenAway_LeavesTheStick(bool pointers)
        {
            var page = Page(pointers).Run("finger('pointerdown', 0, 0, 4); finger('pointermove', 25, 0, 4);");
            page.Run("finger('pointerdown', 0, 20, 5); finger('pointercancel', 0, 20, 5); finger('pointercancel', 300, 0, 6);");
            Assert.Equal("50, 0", page.Text("stick()"));
            page.Run("finger('pointermove', 0, 25, 4);");
            Assert.Equal("0, 50", page.Text("stick()"));
            page.Run("finger('pointercancel', 0, 25, 4);");
            Assert.Equal("0, 0", page.Text("stick()"));
        }
    }
}
