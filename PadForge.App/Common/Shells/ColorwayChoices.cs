using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using PadForge.Models3D;
using PadForge.Resources.Strings;

namespace PadForge.Common.Shells
{
    /// <summary>The heading a colorway stands under in the list.</summary>
    internal enum ColorwayGroup { Colors, Editions, Yours }

    /// <summary>One line of the colorway list.</summary>
    public sealed class ColorwayChoice : INotifyPropertyChanged
    {
        private ImageSource _picture;

        internal ColorwayChoice(string id, string name, ColorwayGroup kind, string note = null, ShellFault fault = ShellFault.None,
            string tip = null, bool isOwn = false)
        {
            Id = id;
            Name = name;
            Kind = kind;
            Note = note;
            Fault = fault;
            Tip = tip;
            IsOwn = isOwn;
        }

        /// <summary>What a slot stores for it.</summary>
        public string Id { get; }
        public string Name { get; }
        internal ColorwayGroup Kind { get; }
        internal ShellFault Fault { get; }
        internal bool IsFile => Kind == ColorwayGroup.Yours;

        /// <summary>The look the controller has without a choice.</summary>
        internal bool IsOwn { get; }

        /// <summary>The words of the heading it stands under.</summary>
        public string Group => Kind switch
        {
            ColorwayGroup.Editions => Strings.Instance.Colorway_GroupEditions,
            ColorwayGroup.Yours => Strings.Instance.Colorway_GroupYours,
            _ => Strings.Instance.ThemeBuilder_Colors,
        };

        /// <summary>The line under the name: why it cannot be shown. Null
        /// for none.</summary>
        public string Note { get; }
        public bool HasNote => !string.IsNullOrEmpty(Note);

        /// <summary>The story of the colorway: when it came out, what it was
        /// made for and what is on it. For one of the user's files, what its
        /// maker wrote about it, or where the file is looked for.</summary>
        public string Tip { get; }

        /// <summary>The controller in it, small. Null until it was
        /// made.</summary>
        public ImageSource Picture
        {
            get => _picture;
            internal set
            {
                if (ReferenceEquals(_picture, value)) return;
                _picture = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        // A list item is read by its ToString when it has no name of its own.
        public override string ToString() => HasNote ? Name + ", " + Note : Name;
    }

    /// <summary>The colorways a controller's picture offers, in the order
    /// they are listed: its colors, its special editions, then the files the
    /// user added for it, each from A to Z. A special edition is one made for
    /// a game, a film, a brand, a team or an event. Everything else is a
    /// color, patterns included.</summary>
    internal static class ColorwayChoices
    {
        // The special editions among the looks the models bring themselves.
        // A shell of the catalog says so itself.
        private static readonly HashSet<string> Editions = new(StringComparer.Ordinal)
        {
            "HaloInfinite", "Starfield", "Porsche75th", "Sonic", "Razer",
            "CaptainAmerica", "BobaFett", "Mandalorian", "Stormtrooper", "DarthVader", "Squadrons",
            "FFXVI", "SpiderMan2",
        };

        /// <summary>The name a slot stores a controller's colorway under. The
        /// 2D and the 3D art spell some controllers differently, and both
        /// views share one choice.</summary>
        internal static string KeyOf(string family) => ShellRegions.FamilyKey(family) ?? family;

        /// <summary>The same name for a folder of the 2D art. The one of the
        /// Xbox One controller shares its choice with the controller of the
        /// Series consoles.</summary>
        internal static string FamilyOf(string folder) => folder == "XBOXONE" ? "XboxSeries" : KeyOf(folder);

        /// <summary>Whether PadForge can paint this controller in other
        /// colors: its parts take a color each, or the maps of its layout
        /// are inside PadForge.</summary>
        internal static bool CanPaint(string family)
            => ShellAtlasMap.Of(KeyOf(family)) is { } art
               && (art.Body == null || typeof(ColorwayChoices).Assembly.GetManifestResourceInfo($"PadForge._3DModels.{KeyOf(family)}.Shell.Regions.pngbr") != null);

        /// <summary>What the 3D view offers.</summary>
        internal static List<ColorwayChoice> For(string family)
        {
            string key = KeyOf(family);
            var choices = new List<ColorwayChoice>();
            var (ids, names) = ControllerModelBase.Appearances(family);
            var listed = ShellCatalog.List(key);
            if (ids == null || ids.Length == 0)
                choices.Add(Standard(family));
            else
                for (int i = 0; i < ids.Length; i++)
                    choices.Add(i == 0 && !ControllerModelBase.HasOwnAppearance(family, ids[0])
                        ? Standard(family) : new ColorwayChoice(ids[i], names[i], KindOf(ids[i], listed), tip: StoryOf(key, ids[i]), isOwn: i == 0));
            AddFiles(choices, key);
            return InOrder(choices);
        }

        /// <summary>The look of a controller PadForge brings in one
        /// alone, which a choice of another colorway leads back to.</summary>
        private static ColorwayChoice Standard(string family)
            => new(ControllerModelBase.FirstAppearance(family).Id, Strings.Instance.Colorway_Standard, ColorwayGroup.Colors,
                tip: StoryOf(KeyOf(family), ControllerModelBase.FirstAppearance(family).Id), isOwn: true);

        // The colors the Xbox One S controller came in, by their ids, with its
        // own names for them. PadForge 7.1 stored its blue of 2016 and its red
        // of 2017 under the ids of two colors of the Series controller, and
        // the four stories stand under the ids of then.
        private static readonly (string Id, string Name, string Before)[] OfXboxOne =
        {
            ("Robot", "White", "Robot"), ("Carbon", "Black", "Carbon"), ("Blue", "Blue", "ShockBlue"), ("Red", "Red", "PulseRed"),
        };

        /// <summary>The colorway that a folder of the 2D art shows for the one
        /// a slot stores. For Shock Blue and Pulse Red of the Series
        /// controller the Xbox One S controller has a blue and a red of its
        /// own.</summary>
        internal static string DrawnId(string folder, string id)
            => folder == "XBOXONE" && Array.Find(OfXboxOne, own => own.Before == id).Id is { } drawn ? drawn : id;

        // The colors of the DualSense that the 2D view has for the Edge too.
        private const string Edge = "DualSenseEdge";
        private static readonly string[] Lent = { "CosmicRed", "GalacticPurple", "NovaPink", "StarlightBlue" };

        /// <summary>The controller whose recipe the 2D view takes for a
        /// colorway: the DualSense for the four of its colors that it lends
        /// the Edge, and else the controller itself.</summary>
        internal static string LentBy(string family, string id) => family == Edge && Array.IndexOf(Lent, id) >= 0 ? "DualSense" : family;

        /// <summary>What the 2D view offers for a controller: what the 3D
        /// view offers (<see cref="FlatPicture"/>), and for the Edge four
        /// colors of the DualSense beside that. <paramref name="folder"/> is
        /// the folder of the art.</summary>
        internal static List<ColorwayChoice> For2D(string family, string folder)
            => folder is "XBOXSERIES" or "XBOXONE" ? ForXbox(folder)
                : InOrder(For(family).Concat(KeyOf(family) == Edge ? For("DualSense").Where(c => Lent.Contains(c.Id)) : Array.Empty<ColorwayChoice>()));

        /// <summary>What the 2D view offers for the two Xbox controllers that
        /// share their colorways. Their pictures are white, and so is the look
        /// they have here without a choice. The Xbox One S controller has its
        /// own four colors under their names and with their stories.</summary>
        private static List<ColorwayChoice> ForXbox(string folder)
            => InOrder(For(FamilyOf(folder)).Where(c => DrawnId(folder, c.Id) == c.Id).Select(c =>
            {
                var own = folder == "XBOXONE" ? Array.Find(OfXboxOne, color => color.Id == c.Id) : default;
                return new ColorwayChoice(c.Id, own.Name ?? c.Name, c.Kind, c.Note, c.Fault,
                    own.Id == null ? c.Tip : Told("XboxOne", own.Before), isOwn: c.Id == "Robot");
            }));

        /// <summary>What the pages of the web controller offer for a
        /// controller's flat picture: what the 2D view offers, with
        /// <paramref name="more"/> among it, named and ordered as an English
        /// PadForge has them. The pages are English, whatever language
        /// PadForge shows.</summary>
        internal static List<ColorwayChoice> ForPages(string family, string folder, params ColorwayChoice[] more)
        {
            string shown = Strings.Instance.Colorway_Standard, standard = InEnglish("Colorway_Standard");
            return InOrder(For2D(family, folder).Concat(more).Select(c => c.IsOwn && c.Name == shown ? new ColorwayChoice(c.Id, standard, c.Kind, isOwn: true) : c),
                standard, CultureInfo.GetCultureInfo("en-US"));
        }

        /// <summary>The words of a heading as an English PadForge has
        /// them.</summary>
        internal static string HeadingInEnglish(ColorwayGroup kind) => InEnglish(kind switch
        {
            ColorwayGroup.Editions => "Colorway_GroupEditions",
            ColorwayGroup.Yours => "Colorway_GroupYours",
            _ => "ThemeBuilder_Colors",
        });

        private static string InEnglish(string key) => Strings.ResourceManager.GetString(key, CultureInfo.InvariantCulture);

        /// <summary>The headings in their order, and under each the names
        /// from A to Z. A controller's own look without a name of its own
        /// stands first. Signs do not count, so that "Halo: Reach" comes after
        /// "Halo 5", and a number counts as a number.</summary>
        private static List<ColorwayChoice> InOrder(IEnumerable<ColorwayChoice> choices, string standard = null, CultureInfo culture = null)
        {
            standard ??= Strings.Instance.Colorway_Standard;
            return choices.OrderBy(c => c.Kind)
                .ThenBy(c => c.IsOwn && c.Name == standard ? 0 : 1)
                .ThenBy(c => string.Concat(c.Name.Where(sign => !char.IsPunctuation(sign))),
                    StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering))
                .ToList();
        }

        /// <summary>What PadForge tells about a colorway of its own, in the
        /// user's language. The 2D view draws the Edge in colors of the
        /// DualSense, which have their story there. Null when nothing is
        /// written about it.</summary>
        internal static string StoryOf(string family, string id)
            => Told(family, id) ?? (family == "DualSenseEdge" ? Told("DualSense", id) : null);

        private static string Told(string family, string id)
        {
            string name = "ColorwayStory_" + family + "_" + id, words = Strings.Get(name);
            return words == name ? null : words;
        }

        private static ColorwayGroup KindOf(string id, IReadOnlyList<ShellCatalog.Listing> listed)
        {
            foreach (var shell in listed)
                if (shell.Id == id) return shell.IsEdition ? ColorwayGroup.Editions : ColorwayGroup.Colors;
            return Editions.Contains(id) ? ColorwayGroup.Editions : ColorwayGroup.Colors;
        }

        private static void AddFiles(List<ColorwayChoice> choices, string key)
        {
            foreach (var shell in UserShells.For(key))
                choices.Add(new ColorwayChoice(shell.Id, shell.Name, ColorwayGroup.Yours, FaultText(shell.Fault), shell.Fault, TipOf(shell)));
        }

        /// <summary>A file's author and what the author wrote about it, and
        /// for one without them, or one that cannot be shown, where it
        /// is.</summary>
        internal static string TipOf(ShellDefinition shell)
        {
            string words = string.Join(Environment.NewLine, new[] { shell.Author, shell.About }.Where(w => !string.IsNullOrWhiteSpace(w)));
            return shell.Fault == ShellFault.None && words.Length > 0 ? words : shell.Path;
        }

        /// <summary>The line of the list that is the slot's choice, or the
        /// controller's own look when the slot has none or one that is on no
        /// list.</summary>
        internal static ColorwayChoice Picked(IReadOnlyList<ColorwayChoice> choices, string chosen)
            => (string.IsNullOrEmpty(chosen) ? null : choices.FirstOrDefault(c => string.Equals(c.Id, chosen,
                   ShellCatalog.IsUserId(chosen) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
               ?? choices.FirstOrDefault(c => c.IsOwn) ?? choices.FirstOrDefault();

        /// <summary>Why a listed file cannot be shown, or null when it
        /// can.</summary>
        internal static string FaultText(ShellFault fault)
        {
            var s = Strings.Instance;
            return fault switch
            {
                ShellFault.Missing => s.Settings_ThemeMissing,
                ShellFault.Unreadable => s.Settings_ThemeUnreadable,
                ShellFault.NotAShell => s.Colorway_NotAColorway,
                ShellFault.OtherVersion => s.Colorway_NeedsNewer,
                _ => null,
            };
        }

        /// <summary>Why a file could not be listed.</summary>
        internal static string AddFailedText(ShellFault fault)
        {
            var s = Strings.Instance;
            return fault switch
            {
                ShellFault.Missing => s.Settings_ThemeAddMissing,
                ShellFault.Unreadable => s.Settings_ThemeAddUnreadable,
                ShellFault.OtherVersion => s.Colorway_NeedsNewer,
                _ => s.Colorway_AddFailed,
            };
        }

        /// <summary>The line a person looks for by typing: the next one from
        /// <paramref name="after"/> on whose name starts with the letters,
        /// and else the next one with a word that does.</summary>
        internal static int Find(IReadOnlyList<ColorwayChoice> choices, string typed, int after)
        {
            if (string.IsNullOrWhiteSpace(typed) || choices.Count == 0) return -1;
            foreach (bool anyWord in new[] { false, true })
                for (int step = 0; step < choices.Count; step++)
                {
                    int i = (Math.Max(after, 0) + step) % choices.Count;
                    if (Starts(choices[i].Name, typed.Trim(), anyWord)) return i;
                }
            return -1;
        }

        private static bool Starts(string name, string typed, bool anyWord)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            if (!anyWord) return compare.IsPrefix(name, typed, loose);
            for (int i = 1; i < name.Length; i++)
                if (!char.IsLetterOrDigit(name[i - 1]) && char.IsLetterOrDigit(name[i]) && compare.IsPrefix(name.Substring(i), typed, loose)) return true;
            return false;
        }
    }
}
