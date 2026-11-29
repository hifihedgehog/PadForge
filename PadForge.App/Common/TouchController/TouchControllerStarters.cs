using System;
using System.Collections.Generic;
using PadForge.Resources.Strings;

namespace PadForge.Common.TouchController
{
    /// <summary>The Touch Controller's starter pads (#599), each a first pad
    /// to change. Saved by number nowhere: New Pad copies one into the store
    /// as a pad of the user's own.</summary>
    public enum TouchControllerStarter
    {
        /// <summary>Two sticks, the D-pad, four face buttons, both shoulders
        /// and both triggers, Back, Start, Guide and both stick clicks.</summary>
        FullGamepad,

        /// <summary>A stick to steer, slide triggers to brake and to
        /// accelerate, both shoulders, A, B, Back and Start.</summary>
        Racing,

        /// <summary>What a handheld PC's own controls lack, for its touch
        /// screen: the four paddles, Guide, Misc 1 and a touch area.</summary>
        Handheld,

        /// <summary>One large touch area, read as a touchpad.</summary>
        TouchArea,
    }

    /// <summary>
    /// The four starter pads (#599), each with an arrangement for a screen
    /// held sideways (16:9) and one for a screen held upright (9:16).
    /// Controls carry the standard slots of the gamepad layout (A is button
    /// 0, the left stick axes 0 and 1, the right stick 3 and 4, the triggers
    /// 2 and 5), so one assignment and one automatic 1:1 mapping serve every
    /// pad.
    ///
    /// <para>Windows takes a swipe that starts at a touch screen's left or
    /// right edge, for any window that is never active, so every starter
    /// keeps its controls at least <see cref="EdgeUnits"/> units from the
    /// left and right edges of each arrangement. Placement keeps a cluster's
    /// distance from its own edge on every screen and shrinks a pad as a
    /// whole, so that margin stays on every screen, in proportion. A pad the
    /// user moves to an edge stays there.</para>
    /// </summary>
    public static class TouchControllerStarters
    {
        /// <summary>The least distance, in units, between a starter's
        /// controls and the left and right edges of each arrangement.</summary>
        public const double EdgeUnits = 8;

        /// <summary>The starters in the order New Pad offers them.</summary>
        public static IReadOnlyList<TouchControllerStarter> All { get; } = new[]
        {
            TouchControllerStarter.FullGamepad, TouchControllerStarter.Racing, TouchControllerStarter.Handheld, TouchControllerStarter.TouchArea,
        };

        /// <summary>A starter's name in the language in use, which a new pad
        /// made from it takes.</summary>
        public static string NameOf(TouchControllerStarter starter)
        {
            var s = Strings.Instance;
            return starter switch
            {
                TouchControllerStarter.Racing => s.TouchController_Starter_Racing,
                TouchControllerStarter.Handheld => s.TouchController_Starter_Handheld,
                TouchControllerStarter.TouchArea => s.TouchController_TouchArea,
                _ => s.TouchController_Starter_FullGamepad,
            };
        }

        // The two arrangements' screens, as width over height, and their
        // boards in units (PadPlacement.Board).
        private const double SidewaysAspect = 16.0 / 9;
        private const double UprightAspect = 9.0 / 16;
        private static readonly double SW = PadPlacement.Board(SidewaysAspect).W;
        private static readonly double SH = PadPlacement.Board(SidewaysAspect).H;
        private static readonly double UW = PadPlacement.Board(UprightAspect).W;
        private static readonly double UH = PadPlacement.Board(UprightAspect).H;

        /// <summary>
        /// A new pad made from a starter: no id yet, named
        /// <paramref name="name"/> or the starter's own name. A stick takes
        /// <paramref name="stickMode"/> ("floating" or "fixed", the New Sticks
        /// setting) and a D-pad <paramref name="dpadWays"/> (8 or 4, New
        /// D-Pads), when given. Null and 0 leave the choice out, which plays
        /// as a fixed stick and an eight-way D-pad.
        /// </summary>
        public static TouchControllerPad Make(TouchControllerStarter starter, string name = null, string stickMode = null, int dpadWays = 0)
        {
            var pad = new TouchControllerPad
            {
                Name = string.IsNullOrWhiteSpace(name) ? NameOf(starter) : name.Trim(),
                Aspect = SidewaysAspect,
                Aspect2 = UprightAspect,
            };
            foreach (var (kind, code, side, up) in Controls(starter))
            {
                var w = new TouchControllerControl
                {
                    Kind = kind,
                    Code = code,
                    Label = "",
                    X = side.X / SW, Y = side.Y / SH, W = side.W / SW, H = side.H / SH,
                    HasSecond = true,
                    X2 = up.X / UW, Y2 = up.Y / UH, W2 = up.W / UW, H2 = up.H / UH,
                };
                if (kind == TouchControllerControlKinds.Stick && stickMode is TouchControllerControl.StickFloating or TouchControllerControl.StickFixed)
                    w.StickMode = stickMode;
                if (kind == TouchControllerControlKinds.Dpad && dpadWays is 4 or 8) w.DpadWays = dpadWays;
                if (kind == TouchControllerControlKinds.Slider) w.TriggerStyle = TouchControllerControl.TriggerSlide;
                if (kind == TouchControllerControlKinds.Button)
                    w.Shape = PadPlacement.NearSquare(side.W, side.H) ? TouchControllerControl.ShapeRound : TouchControllerControl.ShapePill;
                pad.Controls.Add(w);
            }
            return pad;
        }

        private static PadRect R(double x, double y, double w, double h) => new(x, y, w, h);

        /// <summary>Each starter's controls: kind, slot code, and the box in
        /// units on the sideways board (177.8 by 100) and on the upright one
        /// (100 by 177.8). Clusters are controls no more than 5 units apart,
        /// and the clusters of each arrangement stand on the left, at the
        /// middle or on the right, as the comments group them.</summary>
        private static IEnumerable<(string Kind, int Code, PadRect Sideways, PadRect Upright)> Controls(TouchControllerStarter starter)
        {
            const string B = TouchControllerControlKinds.Button, S = TouchControllerControlKinds.Stick, T = TouchControllerControlKinds.Slider,
                D = TouchControllerControlKinds.Dpad, A = TouchControllerControlKinds.Touch;
            switch (starter)
            {
                case TouchControllerStarter.Racing:
                    // Left: the stick, and Left Shoulder. Middle: Back and
                    // Start. Right: Right Shoulder, A and B, and the two
                    // slide triggers, brake inside and gas outside.
                    yield return (S, 0, R(10, 48, 40, 40), R(8, 126, 36, 36));
                    yield return (B, 4, R(10, 10, 26, 11), R(8, 62, 22, 10));
                    yield return (B, 5, R(SW - 36, 10, 26, 11), R(70, 62, 22, 10));
                    yield return (T, 2, R(SW - 46, 40, 16, 48), R(58, 114, 14, 48));
                    yield return (T, 5, R(SW - 26, 40, 16, 48), R(76, 114, 14, 48));
                    yield return (B, 0, R(SW - 64.78, 72, 13, 13), R(58, 98, 12, 12));
                    yield return (B, 1, R(SW - 64.78, 55, 13, 13), R(74, 98, 12, 12));
                    yield return (B, 6, R(SW / 2 - 14, 10, 12, 9), R(37, 80, 12, 8));
                    yield return (B, 7, R(SW / 2 + 2, 10, 12, 9), R(51, 80, 12, 8));
                    break;

                case TouchControllerStarter.Handheld:
                    // Left: Left Paddle 1 over Left Paddle 2. Right: Right
                    // Paddle 1 over Right Paddle 2. Middle: Guide and Misc 1,
                    // and the touch area below them.
                    yield return (B, 13, R(10, 38, 14, 14), R(8, 90, 14, 14));
                    yield return (B, 15, R(10, 56, 14, 14), R(8, 108, 14, 14));
                    yield return (B, 12, R(SW - 24, 38, 14, 14), R(78, 90, 14, 14));
                    yield return (B, 14, R(SW - 24, 56, 14, 14), R(78, 108, 14, 14));
                    yield return (B, 10, R(SW / 2 - 14, 10, 12, 12), R(37, 62, 12, 12));
                    yield return (B, 11, R(SW / 2 + 2, 10, 12, 12), R(51, 62, 12, 12));
                    yield return (A, 0, R(SW / 2 - 32, 46, 64, 36), R(28, 128, 44, 30));
                    break;

                case TouchControllerStarter.TouchArea:
                    // One touch area at the middle.
                    yield return (A, 0, R(SW / 2 - 48, 22, 96, 62), R(8, 84, 84, 74));
                    break;

                default:
                    // Left: Left Trigger beside Left Shoulder, the left stick
                    // with its click, and the D-pad. Middle: Back, Start and
                    // Guide. Right: Right Shoulder beside Right Trigger, and
                    // the face buttons with the right stick and its click.
                    yield return (T, 2, R(10, 6, 12, 30), R(8, 62, 10, 26));
                    yield return (B, 4, R(26, 12, 24, 10), R(20, 62, 20, 9));
                    yield return (T, 5, R(SW - 22, 6, 12, 30), R(82, 62, 10, 26));
                    yield return (B, 5, R(SW - 50, 12, 24, 10), R(60, 62, 20, 9));
                    yield return (B, 6, R(SW / 2 - 14, 10, 12, 9), R(37, 80, 12, 8));
                    yield return (B, 7, R(SW / 2 + 2, 10, 12, 9), R(51, 80, 12, 8));
                    yield return (B, 10, R(SW / 2 - 5, 23, 10, 10), R(45, 90, 10, 10));
                    yield return (S, 0, R(10, 56, 32, 32), R(8, 134, 30, 30));
                    yield return (B, 8, R(28, 42, 10, 10), R(40, 126, 9, 9));
                    yield return (D, 0, R(48, 64, 26, 26), R(8, 104, 26, 26));
                    yield return (B, 3, R(139.5, 50, 13, 13), R(69.5, 124, 11, 11));
                    yield return (B, 2, R(126.5, 63, 13, 13), R(58.5, 135, 11, 11));
                    yield return (B, 1, R(152.5, 63, 13, 13), R(80.5, 135, 11, 11));
                    yield return (B, 0, R(139.5, 76, 13, 13), R(69.5, 146, 11, 11));
                    yield return (S, 3, R(98, 68, 26, 26), R(62, 96, 24, 24));
                    yield return (B, 9, R(104, 54, 10, 10), R(50, 112, 8, 8));
                    break;
            }
        }
    }
}
