using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Tap Max Travel is how far a finger may move and still tap. A
    /// shape closes where it began and a flick may come back, so the finger's
    /// farthest point counts and not the one it lifted at.</summary>
    public sealed class TapTravelTests
    {
        private static TouchpadGestureSettings Settings() => new()
        {
            Enabled = true, EnableTaps = true, EnableFourWaySwipes = true, EnableShapeGestures = true,
            EnableThreeFingerGestures = true, EnableFourFingerGestures = true, EnableFiveFingerGestures = true,
            TapTimeWindowMs = 350, TapMaxMotion = 0.04f, SwipeDistanceThreshold = 0.20f, SwipeTimeWindowMs = 500, CooldownMs = 0,
        };

        /// <summary>Puts <paramref name="fingers"/> down side by side, takes
        /// each along <paramref name="path"/> from its own place in 300 ms,
        /// and lifts them.</summary>
        private static string[] Draw(int fingers, Func<double, (double X, double Y)> path)
        {
            var ctx = new TouchpadGestureContext();
            var settings = Settings();
            var pad = new TouchpadInputState(5);
            var shapes = InBoxShapeTemplates.Build();
            long now = 1000;
            for (int step = 0; step <= 30; step++, now += 10)
            {
                var (x, y) = path(step / 30.0);
                for (int f = 0; f < fingers; f++)
                {
                    pad.FingerDown[f] = true;
                    pad.FingerContactId[f] = f + 1;
                    pad.FingerX[f] = (float)(0.25 + 0.1 * f + x);
                    pad.FingerY[f] = (float)(0.5 + y);
                }
                GestureRecognizer.Update(0, ctx, pad, settings, now, shapes);
            }
            var fired = new List<string>();
            for (int f = 0; f < fingers; f++) { pad.FingerDown[f] = false; pad.FingerContactId[f] = -1; }
            for (int i = 0; i < 3; i++, now += 10)
            {
                GestureRecognizer.Update(0, ctx, pad, settings, now, shapes);
                fired.AddRange(ctx.FiredGesturesThisFrame);
            }
            return fired.Distinct().ToArray();
        }

        private static (double, double) Circle(double t) => (0.15 * Math.Sin(t * 2 * Math.PI), 0.15 * (1 - Math.Cos(t * 2 * Math.PI)));

        /// <summary>Out by <paramref name="far"/> and back.</summary>
        private static Func<double, (double, double)> ThereAndBack(double far) => t => (far * (1 - Math.Abs(2 * t - 1)), 0);

        [Fact]
        public void AClosedShapeIsNoTap()
        {
            var fired = Draw(1, Circle);
            Assert.Contains(fired, g => g.StartsWith("Touchpad 0 Circle", StringComparison.Ordinal));
            Assert.DoesNotContain(fired, g => g.Contains("Tap", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(1, "Tap")]
        [InlineData(2, "TwoFingerTap")]
        [InlineData(3, "ThreeFingerTap")]
        [InlineData(4, "FourFingerTap")]
        [InlineData(5, "FiveFingerTap")]
        public void AFlickThereAndBackIsNoTap_AndAStillFingerIsOne(int fingers, string tap)
        {
            string name = "Touchpad 0 " + tap;
            Assert.DoesNotContain(name, Draw(fingers, ThereAndBack(0.12)));
            Assert.Contains(name, Draw(fingers, ThereAndBack(0.03)));
            Assert.Contains(name, Draw(fingers, _ => (0, 0)));
        }
    }
}
