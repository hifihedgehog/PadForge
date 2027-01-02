using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Where a picture stands on its side of the controller. At 100 percent
    /// it just covers the side. The offsets are parts of the side's width
    /// and height in percent, to the right and down. The turn is in degrees,
    /// clockwise.
    /// </summary>
    internal readonly record struct ShellPlacement(double Size, double OffsetX, double OffsetY, double Turn)
    {
        internal const double SmallestSize = 10, LargestSize = 400, FarthestOffset = 100, LargestTurn = 180;

        internal static readonly ShellPlacement Start = new(100, 0, 0, 0);

        /// <summary>The placement inside its limits.</summary>
        internal ShellPlacement Held() => new(
            Hold(Size, SmallestSize, LargestSize, Start.Size), Hold(OffsetX, -FarthestOffset, FarthestOffset, 0),
            Hold(OffsetY, -FarthestOffset, FarthestOffset, 0), Hold(Turn, -LargestTurn, LargestTurn, 0));

        private static double Hold(double value, double least, double most, double standard)
            => double.IsNaN(value) ? standard : Math.Clamp(value, least, most);

        /// <summary>What takes a point of the picture to its point on the
        /// side: across = M11 x + M21 y + X, down = M12 x + M22 y + Y.
        /// Both in the units the sizes are given in.</summary>
        internal ShellPictureMap Map(double width, double height, double sideWidth, double sideHeight)
        {
            double scale = Math.Max(sideWidth / width, sideHeight / height) * Size / 100;
            double turn = Turn * Math.PI / 180, cos = Math.Cos(turn) * scale, sin = Math.Sin(turn) * scale;
            double x = sideWidth * (0.5 + OffsetX / 100), y = sideHeight * (0.5 + OffsetY / 100);
            return new ShellPictureMap(cos, sin, -sin, cos,
                x - cos * width / 2 + sin * height / 2, y - sin * width / 2 - cos * height / 2);
        }
    }

    /// <summary>The numbers of <see cref="ShellPlacement.Map"/>.</summary>
    internal readonly record struct ShellPictureMap(double M11, double M12, double M21, double M22, double X, double Y);

    /// <summary>A picture for one side of the controller, as it was chosen,
    /// and where it goes.</summary>
    internal sealed class ShellDraftPicture
    {
        internal ShellDraftPicture(string standard) => On.Add(standard);

        /// <summary>The picture's file, PNG or JPEG or another kind Windows
        /// reads. Null for none.</summary>
        internal byte[] Bytes { get; private set; }

        /// <summary>The picture is one a shell file held. It is cut to its
        /// side already and is saved as it is until it is moved.</summary>
        internal bool IsCut { get; private set; }

        internal ShellPlacement Placement { get; set; } = ShellPlacement.Start;

        /// <summary>The parts it covers, by their names.</summary>
        internal HashSet<string> On { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether the file can take the picture as it is.</summary>
        internal bool SavesAsItIs => Bytes != null && IsCut && Placement == ShellPlacement.Start;

        /// <summary>Takes another picture. It starts over the whole side.
        /// The parts it covers stay the ones that were chosen.</summary>
        internal void Take(byte[] bytes, bool isCut = false)
        {
            Bytes = bytes;
            IsCut = bytes != null && isCut;
            Placement = ShellPlacement.Start;
        }

        internal void Cover(string part, bool covered)
        {
            if (covered) On.Add(part);
            else On.Remove(part);
        }

        internal string OnText() => string.Join(",", On.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A shell while it is being made: what New Colorway and Edit Colorway
    /// hold, and every rule of theirs that is no control. The parts a file
    /// brings that have no row of their own (the maker's mark, the marks on
    /// the back) stay as the file has them.
    /// </summary>
    internal sealed class ShellDraft
    {
        internal const int MaxName = 80, MaxAuthor = 80, MaxAbout = 400;

        /// <summary>How wide a side's picture is saved, in pixels.</summary>
        internal const int PictureWidth = 2048;

        private readonly Dictionary<string, Color> _colors = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _leftOut = new(StringComparer.OrdinalIgnoreCase);
        private readonly ShellDefinition _from;
        private State _saved;

        internal string Family { get; }
        internal string Name { get; set; }
        internal string Author { get; set; }
        internal string About { get; set; }

        /// <summary>How much the shell shines, 0 to 1.</summary>
        internal double Gloss { get; set; }

        internal ShellDraftPicture Front { get; } = new(ShellRegions.Shell);
        internal ShellDraftPicture Back { get; } = new(ShellRegions.Back);

        /// <summary>A picture in the layout of the family's template.</summary>
        internal byte[] Layout { get; set; }

        /// <summary>The file the draft was opened from or last saved to.
        /// Null for one that has none yet.</summary>
        internal string Path { get; private set; }

        private ShellDraft(string family, ShellDefinition from)
        {
            Family = ShellRegions.FamilyKey(family) ?? family;
            _from = from ?? new ShellDefinition { Family = Family };
            foreach (var color in _from.Colors) _colors[color.Key] = color.Value;
            _leftOut.UnionWith(_from.LeftOut);
            Gloss = _from.Gloss;
            Fill(Front, _from.Front);
            Fill(Back, _from.Back);
            Layout = _from.LayoutBytes;
        }

        private static void Fill(ShellDraftPicture draft, ShellPicture picture)
        {
            if (picture?.Bytes == null) return;
            draft.Take(picture.Bytes, isCut: true);
            draft.On.Clear();
            foreach (var part in picture.On) draft.On.Add(part);
        }

        /// <summary>A new shell for a family. It starts from the colors and
        /// pictures of another shell of that family, or from the plain
        /// controller. What that one's maker wrote about it stays
        /// there.</summary>
        internal static ShellDraft New(string family, string name, ShellDefinition from = null)
        {
            bool fits = from != null && from.Fault == ShellFault.None
                        && string.Equals(from.Family, ShellRegions.FamilyKey(family), StringComparison.OrdinalIgnoreCase);
            var draft = new ShellDraft(family, fits ? from : null) { Name = name };
            draft._saved = draft.Now();
            return draft;
        }

        /// <summary>One of the user's files, to change it.</summary>
        internal static ShellDraft Open(ShellDefinition file)
        {
            var draft = new ShellDraft(file.Family, file) { Name = file.Name, Author = file.Author, About = file.About, Path = file.Path };
            draft._saved = draft.Now();
            return draft;
        }

        // ─────────────────────────────────────────────
        //  Colors
        // ─────────────────────────────────────────────

        /// <summary>The color a name has, or null when the part stays as it
        /// is.</summary>
        internal Color? ColorOf(string name) => _colors.TryGetValue(name, out Color color) ? color : null;

        /// <summary>The color a letter shows: its own, or the one for all
        /// four.</summary>
        internal Color? LetterShown(string letter) => ColorOf(letter) ?? ColorOf(ShellRegions.Letters);

        /// <summary>Sets a part's color, or with null leaves the part as it
        /// is. The color for all letters replaces the ones they have by
        /// themselves, since a letter's own would keep hiding it. A sign the
        /// file leaves out comes back either way.</summary>
        internal void SetColor(string name, Color? color)
        {
            if (color is { } set) _colors[name] = Color.FromRgb(set.R, set.G, set.B);
            else _colors.Remove(name);
            _leftOut.Remove(name);
            if (string.Equals(name, ShellRegions.Letters, StringComparison.OrdinalIgnoreCase))
                foreach (var letter in ShellParts.Letters)
                {
                    _colors.Remove(letter);
                    _leftOut.Remove(letter);
                }
        }

        // ─────────────────────────────────────────────
        //  The file
        // ─────────────────────────────────────────────

        /// <summary>A shell without a name cannot be saved.</summary>
        internal bool CanSave => !string.IsNullOrWhiteSpace(Name);

        /// <summary>Whether something changed since the shell was opened or
        /// saved.</summary>
        internal bool IsChanged => Now() != _saved;

        /// <summary>The shell was written to a file.</summary>
        internal void WasSaved(string path)
        {
            Path = path;
            _saved = Now();
        }

        /// <summary>Whether a file can be read again. One that is too large,
        /// or holds a picture that is, cannot.</summary>
        internal static bool CanBeRead(byte[] file) => ShellFile.Parse(file).Fault == ShellFault.None;

        /// <summary>The shell as the draft holds it. <paramref name="cut"/>
        /// makes the picture of a side as its placement has it. A picture
        /// that came cut and was not moved goes in as it is.</summary>
        internal ShellDefinition Build(Func<ShellDraftPicture, byte[]> cut)
        {
            var shell = _from.Copy();
            shell.Id = null;
            shell.Fault = ShellFault.None;
            shell.Family = Family;
            shell.Path = Path;
            shell.Name = ShellFile.Clean(Name, MaxName);
            shell.Author = ShellFile.Clean(Author, MaxAuthor);
            shell.About = ShellFile.Clean(About, MaxAbout);
            shell.Gloss = Math.Clamp(Gloss, 0, 1);
            shell.Colors = new Dictionary<string, Color>(_colors, StringComparer.OrdinalIgnoreCase);
            shell.LeftOut = _leftOut.ToArray();
            shell.Front = Side(Front, "front", cut);
            shell.Back = Side(Back, "back", cut);
            shell.LayoutBytes = Layout;
            shell.LayoutName = Layout == null ? null : "layout" + Ending(Layout);
            return shell;
        }

        private static ShellPicture Side(ShellDraftPicture picture, string name, Func<ShellDraftPicture, byte[]> cut)
        {
            byte[] bytes = picture.SavesAsItIs ? picture.Bytes : picture.Bytes == null ? null : cut(picture);
            return bytes == null ? null : new ShellPicture { Bytes = bytes, Name = name + Ending(bytes), On = picture.On.ToArray() };
        }

        private static string Ending(byte[] picture)
            => picture.Length > 1 && picture[0] == 0x89 && picture[1] == 0x50 ? ".png" : ".jpg";

        // What a change is measured against. A picture is another one when
        // it is another array: the bytes themselves are never written to.
        private readonly record struct State(string Name, string Author, string About, double Gloss, string Colors,
            byte[] Front, ShellPlacement FrontPlace, string FrontOn, byte[] Back, ShellPlacement BackPlace, string BackOn, byte[] Layout);

        private State Now() => new(Name ?? string.Empty, Author ?? string.Empty, About ?? string.Empty, Math.Round(Gloss, 3),
            string.Join(",", _colors.Select(c => (Name: c.Key, Value: c.Value.ToString())).Concat(_leftOut.Select(n => (Name: n, Value: "none")))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(c => c.Name.ToLowerInvariant() + "=" + c.Value)),
            Front.Bytes, Front.Placement, Front.Bytes == null ? string.Empty : Front.OnText(),
            Back.Bytes, Back.Placement, Back.Bytes == null ? string.Empty : Back.OnText(), Layout);
    }
}
