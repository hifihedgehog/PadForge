using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace PadForge.Common.Shells
{
    /// <summary>Why a listed shell file cannot be shown: it is not there,
    /// PadForge cannot read it, what it holds is no shell, or it is a shell
    /// this PadForge does not know: one of a later format or for a
    /// controller PadForge has no model of.</summary>
    internal enum ShellFault { None, Missing, Unreadable, NotAShell, OtherVersion }

    /// <summary>A picture a shell lays on the controller, as seen when one
    /// looks straight at its front or its back.</summary>
    internal sealed class ShellPicture
    {
        /// <summary>The picture as the file holds it, PNG or JPEG.</summary>
        internal byte[] Bytes;
        /// <summary>The picture's entry name inside a package.</summary>
        internal string Name;
        /// <summary>The regions it covers, by name (<see cref="ShellRegions"/>).
        /// A name that is none covers nothing and is kept.</summary>
        internal IReadOnlyList<string> On = Array.Empty<string>();
    }

    /// <summary>
    /// One controller shell: a recipe that <see cref="ShellComposer"/> puts
    /// together over the family's own atlas. It names a color for each
    /// region it changes, and it may bring three pictures: one laid on from
    /// the front, one from the back, and one in the atlas' own layout.
    /// </summary>
    internal sealed class ShellDefinition
    {
        /// <summary>The manifest version this PadForge writes and the
        /// highest it reads.</summary>
        internal const int Version = 1;

        /// <summary>The name in the catalog, or "file:" and the listed
        /// file's id. It is what a slot's saved appearance holds.</summary>
        internal string Id;
        /// <summary>The family key of the model (XboxSeries, DualSense, …).</summary>
        internal string Family;
        internal string Name;
        internal string Author;
        /// <summary>A line about the colorway, in its maker's words. The list
        /// shows it as the tip of one of the user's files. What PadForge
        /// tells about its own is in the language files
        /// (<see cref="ColorwayChoices.StoryOf"/>).</summary>
        internal string About;
        /// <summary>How much the shell shines, 0 to 1. 0 is the plain matte
        /// look of the family.</summary>
        internal double Gloss;

        private IReadOnlyDictionary<string, Color> _colors = NoColors;
        private static readonly IReadOnlyDictionary<string, Color> NoColors
            = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A color per name of <see cref="ShellRegions.ColorNames"/>.
        /// A region that is missing keeps the family's own look. A name this
        /// PadForge does not know stays in the list and paints nothing, so a
        /// file made for a later one loses nothing when it is saved
        /// again.</summary>
        internal IReadOnlyDictionary<string, Color> Colors
        {
            get => _colors;
            set => _colors = value ?? NoColors;
        }

        /// <summary>The names of the signs the shell leaves out, which a file
        /// says with "none" in the place of a color. A special edition has
        /// its own print where the plain controller has the maker's
        /// logo.</summary>
        internal IReadOnlyList<string> LeftOut = Array.Empty<string>();

        internal ShellPicture Front, Back;

        /// <summary>A picture in the atlas' own layout, laid on last, PNG
        /// or JPEG.</summary>
        internal byte[] LayoutBytes;
        /// <summary>The layout picture's entry name inside a package.</summary>
        internal string LayoutName;

        /// <summary>A picture of the signs in the layout of the family's own
        /// (Decal.png), with an alpha channel, PNG. It takes that picture's
        /// place, and the colors are laid on it as on the family's.</summary>
        internal byte[] SignsBytes;
        /// <summary>The signs picture's entry name inside a package.</summary>
        internal string SignsName;

        /// <summary>A listed file's full path.</summary>
        internal string Path;
        internal ShellFault Fault;

        /// <summary>Whether the shell has a picture, which makes its file a
        /// package.</summary>
        internal bool HasPictures => Front?.Bytes != null || Back?.Bytes != null || LayoutBytes != null || SignsBytes != null;

        /// <summary>A second shell with everything this one holds.</summary>
        internal ShellDefinition Copy() => (ShellDefinition)MemberwiseClone();
    }

    /// <summary>The regions of a controller's atlas, in the order of the
    /// numbers in a family's Regions.png and DecalRegions.png, the names a
    /// shell gives colors under, and the families that have a recipe.</summary>
    internal static class ShellRegions
    {
        internal const string Shell = "shell", Back = "back", Middle = "middle", Buttons = "buttons", DPad = "dpad",
            Sticks = "sticks", Bumpers = "bumpers", Triggers = "triggers", Touchpad = "touchpad", Small = "small",
            Guide = "guide", Grips = "grips", Rings = "rings", Signs = "signs",
            LetterA = "letterA", LetterB = "letterB", LetterX = "letterX", LetterY = "letterY",
            Mark = "mark", BackSigns = "backsigns", Arrows = "arrows",
            Mute = "mute", LightStrip = "lightstrip";

        /// <summary>One color for the marks of all four face buttons. A
        /// single letter's own color comes before it.</summary>
        internal const string Letters = "letters";

        /// <summary>The region names by number. 0 is no region. The letters
        /// are the marks of the face buttons by place: A is cross, B is
        /// circle, X is square and Y is triangle on a PlayStation
        /// controller. The mark is the maker's sign on the guide button or
        /// the middle, the back signs are what is printed on the rear, and
        /// the arrows are the ones on or around the directional pad. The
        /// mute button is the DualSense's, and the light strip is the one in
        /// the DualShock 4's touchpad.</summary>
        internal static readonly string[] Names =
        {
            null, Shell, Back, Middle, Buttons, DPad, Sticks, Bumpers, Triggers, Touchpad, Small, Guide, Grips, Rings,
            Signs, LetterA, LetterB, LetterX, LetterY, Mark, BackSigns, Arrows, Mute, LightStrip,
        };

        /// <summary>The names a shell may give a color under, in the order
        /// a file lists them.</summary>
        internal static readonly string[] ColorNames =
        {
            Shell, Back, Middle, Buttons, DPad, Sticks, Bumpers, Triggers, Touchpad, Small, Guide, Grips, Rings,
            Signs, Letters, LetterA, LetterB, LetterX, LetterY, Mark, BackSigns, Arrows, Mute, LightStrip,
        };

        /// <summary>The families a shell can be made for, by the key a
        /// slot's appearance is saved under.</summary>
        internal static readonly string[] Families =
        {
            "XboxSeries", "Xbox360", "DS3", "DS4", "DualSense", "DualSenseEdge", "SwitchPro", "Switch2Pro",
            "SteamController", "SteamController2", "SteamDeck",
        };

        /// <summary>A region's number, or 0 for a name that is none.</summary>
        internal static int IndexOf(string name)
        {
            for (int i = 1; i < Names.Length; i++)
                if (string.Equals(Names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        /// <summary>Whether a name is one of the printed signs: the letters,
        /// the logos and the arrows. A shell can leave them out. Every other
        /// region is a part of the controller itself.</summary>
        internal static bool IsSign(string name)
            => string.Equals(name, Letters, StringComparison.OrdinalIgnoreCase) || IndexOf(name) is >= IndexOfSigns and <= IndexOfArrows;

        /// <summary>Whether a shell leaves the signs of a region out. A
        /// color of the region's own comes before what the name it shares
        /// says, as in <see cref="ColorOf"/>. A sign that is a part of its
        /// own goes from the model, a letter of the Xbox Series from its
        /// cap's mesh (<see cref="ShellCaps"/>), and one in the picture of
        /// the signs is clear there.</summary>
        internal static bool LeavesOut(ShellDefinition shell, int region)
        {
            if (shell.LeftOut.Count == 0 || region < IndexOfSigns || region > IndexOfArrows) return false;
            bool Says(string name) => shell.LeftOut.Contains(name, StringComparer.OrdinalIgnoreCase) && !shell.Colors.ContainsKey(name);
            if (Says(Names[region])) return true;
            if (shell.Colors.ContainsKey(Names[region])) return false;
            return region switch
            {
                >= IndexOfLetterA and < IndexOfLetterA + 4 => Says(Letters),
                IndexOfBackSigns or IndexOfArrows => Says(Signs),
                _ => false,
            };
        }

        /// <summary>A color name in its own spelling, or null for a name no
        /// color goes under.</summary>
        internal static string ColorName(string name)
        {
            foreach (var known in ColorNames)
                if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase)) return known;
            return null;
        }

        /// <summary>The color a shell gives a region, or null when the
        /// region keeps the family's look. A region without a color of its
        /// own takes another's in six places: a letter the one for all
        /// letters, the signs of the back and the arrows the one for the
        /// signs, the mute button the one for the small buttons, the X on
        /// the Xbox Series guide button, which is cut out of the shell on
        /// the real one, the shell's, and so do the two round plates of the
        /// DualShock 4 and the grips in a color of the DualSense. That
        /// controller has none, but the DualSense Edge shows its colors in
        /// the 2D view.</summary>
        internal static Color? ColorOf(ShellDefinition shell, int region)
        {
            if (region <= 0 || region >= Names.Length) return null;
            if (shell.Colors.TryGetValue(Names[region], out Color own)) return own;
            string other = region switch
            {
                >= IndexOfLetterA and < IndexOfLetterA + 4 => Letters,
                IndexOfBackSigns or IndexOfArrows => Signs,
                IndexOfMute => Small,
                IndexOfGuide when shell.Family == "XboxSeries" => Shell,
                IndexOfMiddle when shell.Family == "DS4" => Shell,
                IndexOfGrips when shell.Family == "DualSense" => Shell,
                _ => null,
            };
            return other != null && shell.Colors.TryGetValue(other, out Color shared) ? shared : null;
        }

        internal const int IndexOfShell = 1, IndexOfBack = 2, IndexOfMiddle = 3, IndexOfButtons = 4, IndexOfTouchpad = 9, IndexOfGuide = 11, IndexOfGrips = 12,
            IndexOfSigns = 14, IndexOfLetterA = 15, IndexOfBackSigns = 20, IndexOfArrows = 21, IndexOfMute = 22;

        /// <summary>The family key in its own spelling, or null for a family
        /// PadForge has no model of.</summary>
        internal static string FamilyKey(string family)
        {
            foreach (var known in Families)
                if (string.Equals(known, family, StringComparison.OrdinalIgnoreCase)) return known;
            return null;
        }
    }
}
