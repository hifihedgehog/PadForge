using System;
using System.Globalization;
using System.IO;
using Jint;

namespace PadForge.Tests
{
    /// <summary>What the page sends while Motion is on, by the page's own
    /// script. It is in the controller's frame, X to the right of the picture, Y
    /// to its top and Z to the player, with 9.8 up at rest, whichever way the
    /// phone is held.</summary>
    public sealed class PhoneMotionTests
    {
        private const string Browser = """
            var D2R = Math.PI / 180, clock = 0, sent = null, onIPhone = false;
            function send(message) { sent = message; }
            var performance = { now: function () { return clock += 100; } };
            var window = { performance: performance, CSS: { supports: function (name, value) {
                return onIPhone && name === "-webkit-touch-callout" && value === "none"; } } };
            var screen = { orientation: { angle: 0 } };
            """;

        /// <summary>The browser counts around and along the phone's own sides, so
        /// a phone on its side has other sides where the picture has its right
        /// and its top. An iPhone gives the pull with its sign turned.</summary>
        [Theory]
        [InlineData(0, false)]
        [InlineData(90, false)]
        [InlineData(180, false)]
        [InlineData(270, false)]
        [InlineData(0, true)]
        [InlineData(90, true)]
        [InlineData(180, true)]
        [InlineData(270, true)]
        public void TheControllerMovesAsThePhoneDoes(int angle, bool iPhone)
        {
            using var page = new Jint.Engine(options => options.TimeoutInterval(TimeSpan.FromSeconds(5)));
            string script = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "WebAssets", "js", "controller_client.js")));
            int start = script.IndexOf("    var lastMotionTs = 0;", StringComparison.Ordinal);
            int end = script.IndexOf("    // Lighting lives ON THE CONTROLLER", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            page.Execute(Browser);
            page.Execute(iPhone ? "onIPhone = true;" : "");
            page.Execute("screen.orientation.angle = " + angle + ";");
            page.Execute(script.Substring(start, end - start));

            // The picture's right, its top, and toward the player.
            foreach (var (right, top, near) in new[] { (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0) })
            {
                // The same direction by the phone's own sides, its right and its top.
                var (x, y) = angle switch { 90 => (top, -right), 180 => (-right, -top), 270 => (-top, right), _ => (right, top) };
                double pull = iPhone ? -9.8 : 9.8;
                page.Execute(string.Format(CultureInfo.InvariantCulture,
                    "onMotion({{ rotationRate: {{ alpha: {0}, beta: {1}, gamma: {2} }}, accelerationIncludingGravity: {{ x: {3}, y: {4}, z: {5} }} }});",
                    90 * x, 90 * y, 90 * near, pull * x, pull * y, pull * near));
                double Sent(string part) => page.Evaluate("sent." + part).AsNumber();
                Assert.Equal((Math.PI / 2 * right, Math.PI / 2 * top, Math.PI / 2 * near), (Near(Sent("gx")), Near(Sent("gy")), Near(Sent("gz"))), Close);
                Assert.Equal((9.8 * right, 9.8 * top, 9.8 * near), (Near(Sent("ax")), Near(Sent("ay")), Near(Sent("az"))), Close);
            }
        }

        // A minus zero is a zero.
        private static double Near(double value) => value == 0 ? 0 : value;
        private static bool Close((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Z - b.Z) < 1e-9;
    }
}
