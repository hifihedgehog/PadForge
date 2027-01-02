using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Resources.Strings;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// What a person can set on each controller: the parts it has, the
    /// words for them, and the controller's own name. No controls here, so
    /// that every program that builds shells asks the same questions.
    /// </summary>
    internal static class ShellParts
    {
        /// <summary>The marks of the four face buttons, by the names a shell
        /// gives them.</summary>
        internal static readonly string[] Letters = { ShellRegions.LetterA, ShellRegions.LetterB, ShellRegions.LetterX, ShellRegions.LetterY };

        /// <summary>The parts of a family that take a color, in the order
        /// they are shown: the case, what lies in it, then the marks. The
        /// letters are not among them (<see cref="LettersOf"/>).</summary>
        internal static IReadOnlyList<string> Of(string family) => ShellRegions.FamilyKey(family) switch
        {
            "XboxSeries" or "Switch2Pro" => Case(ShellRegions.Grips, ShellRegions.Middle),
            "SwitchPro" => Case(ShellRegions.Grips, ShellRegions.Middle, ShellRegions.Rings),
            "Xbox360" => Case(ShellRegions.Middle),
            "DS3" => Case(),
            // The DualShock 4's middle is the two round plates under the
            // directional pad and the face buttons.
            "DS4" => Case(ShellRegions.Middle, ShellRegions.Touchpad),
            "DualSense" => Case(ShellRegions.Middle, ShellRegions.Touchpad, ShellRegions.Rings),
            "DualSenseEdge" => Case(ShellRegions.Grips, ShellRegions.Middle, ShellRegions.Touchpad),
            "SteamController2" or "SteamDeck" => Case(ShellRegions.Touchpad),
            // The first Steam Controller has no directional pad: its left
            // pad carries the directions.
            "SteamController" => Case(ShellRegions.Touchpad).Where(p => p != ShellRegions.DPad).ToArray(),
            _ => Array.Empty<string>(),
        };

        /// <summary>Whether a painted layout can be laid over the whole
        /// controller. The families whose parts take a color each have no
        /// layout.</summary>
        internal static bool HasLayout(string family) => ShellAtlasMap.Of(ShellRegions.FamilyKey(family))?.Body != null;

        private static string[] Case(params string[] own)
        {
            var parts = new List<string> { ShellRegions.Shell, ShellRegions.Back };
            parts.AddRange(own);
            parts.AddRange(new[]
            {
                ShellRegions.Bumpers, ShellRegions.Triggers, ShellRegions.Buttons, ShellRegions.DPad, ShellRegions.Sticks,
                ShellRegions.Small, ShellRegions.Guide, ShellRegions.Signs,
            });
            return parts.ToArray();
        }

        /// <summary>The parts a picture can lie on: all but the marks, which
        /// it would make hard to read. The guide button's X on the Xbox
        /// Series controller and the sticks of the DualSense Edge have a
        /// layout of their own, where a side's picture does not
        /// reach.</summary>
        internal static IReadOnlyList<string> ForPictures(string family)
        {
            string own = ShellRegions.FamilyKey(family) switch
            {
                "XboxSeries" => ShellRegions.Guide,
                "DualSenseEdge" => ShellRegions.Sticks,
                _ => null,
            };
            return Of(family).Where(p => p != ShellRegions.Signs && p != own).ToArray();
        }

        /// <summary>The marks of the four face buttons, by the names a shell
        /// gives them.</summary>
        internal static IReadOnlyList<string> LettersOf(string family) => Letters;

        /// <summary>What stands on a face button of this family. The names
        /// go by place: letterA is the lowest button, letterB the right
        /// one, letterX the left one and letterY the highest.</summary>
        internal static string LetterLabel(string family, string letter)
        {
            var s = Strings.Instance;
            int at = Array.IndexOf(Letters, letter);
            if (at < 0) return letter;
            return ShellRegions.FamilyKey(family) switch
            {
                "DS3" or "DS4" or "DualSense" or "DualSenseEdge" => at switch
                {
                    0 => s.Btn_Cross, 1 => s.Btn_Circle, 2 => s.Btn_Square, _ => s.Btn_Triangle,
                },
                "SwitchPro" or "Switch2Pro" => at switch { 0 => "B", 1 => "A", 2 => "Y", _ => "X" },
                _ => at switch { 0 => "A", 1 => "B", 2 => "X", _ => "Y" },
            };
        }

        /// <summary>The words for a part.</summary>
        internal static string Label(string family, string part)
        {
            var s = Strings.Instance;
            return part switch
            {
                ShellRegions.Shell => s.ColorwayBuilder_Front,
                ShellRegions.Back => s.ColorwayBuilder_Back,
                ShellRegions.Middle => s.ColorwayBuilder_Middle,
                ShellRegions.Buttons => s.Menu_Host_FaceButtons,
                ShellRegions.DPad => s.Extended_DPad,
                ShellRegions.Sticks => s.Pad_Sticks,
                ShellRegions.Bumpers => s.ColorwayBuilder_Bumpers,
                ShellRegions.Triggers => s.Pad_Triggers,
                ShellRegions.Touchpad => s.Pad_Touchpad,
                ShellRegions.Small => s.ColorwayBuilder_SmallButtons,
                ShellRegions.Guide => ShellRegions.FamilyKey(family) switch
                {
                    "DS3" or "DS4" or "DualSense" or "DualSenseEdge" => s.Btn_PS,
                    "SwitchPro" or "Switch2Pro" => s.Btn_Home,
                    "SteamController" or "SteamController2" or "SteamDeck" => s.Btn_Steam,
                    _ => s.Btn_Guide,
                },
                ShellRegions.Grips => s.ColorwayBuilder_Grips,
                ShellRegions.Rings => s.ColorwayBuilder_Rings,
                ShellRegions.Signs => s.ColorwayBuilder_Signs,
                ShellRegions.Letters => s.ColorwayBuilder_Letters,
                _ => LetterLabel(family, part),
            };
        }

        /// <summary>The tip over a part's words, or null when they say it
        /// all.</summary>
        internal static string Tip(string part) => part == ShellRegions.Signs ? Strings.Instance.ColorwayBuilder_SignsTip : null;

        /// <summary>The controller's name as its maker writes it, the same
        /// in every language.</summary>
        internal static string ControllerName(string family) => ShellRegions.FamilyKey(family) switch
        {
            "XboxSeries" => "Xbox Series X|S Controller",
            "Xbox360" => "Xbox 360 Controller",
            "DS3" => "DualShock 3",
            "DS4" => "DualShock 4",
            "DualSense" => "DualSense",
            "DualSenseEdge" => "DualSense Edge",
            "SwitchPro" => "Switch Pro Controller",
            "Switch2Pro" => "Switch 2 Pro Controller",
            "SteamController" => "Steam Controller",
            "SteamController2" => "Steam Controller (2026)",
            "SteamDeck" => "Steam Deck",
            _ => family,
        };
    }
}
