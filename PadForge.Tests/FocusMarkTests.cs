using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Xml.Linq;
using Xunit;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace PadForge.Tests
{
    /// <summary>
    /// The mark a control draws while it has the keyboard's focus. The app's
    /// is an ember ring round the control, or the same ring inside it where
    /// what holds the control would cut the ring off. Windows' own look for a
    /// button, a check box, a radio button, a list item, a tab and a combo box
    /// sets a thin dashed line in the text color of Windows' own windows,
    /// which is hardly seen on the app's dark ground, and that line wins over
    /// the system key App.xaml overrides. So a style of the app's own for one
    /// of these controls names its mark itself.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class FocusMarkTests
    {
        private const string Inside = "InsideFocusVisual";
        private const string Fills = "the rows fill their list, whose scroll view cuts off what stands outside it";

        /// <summary>The styles that draw no mark on purpose.</summary>
        private static readonly (string File, string Style, string Why)[] NoMark =
        {
            ("Views/Controls/ThemeGallery.xaml", "TileItem", "its own ring shows the picked theme in ember and the focus on another tile in the cold color"),
        };

        /// <summary>The styles whose ring is drawn inside the control, and what
        /// would cut one round it.</summary>
        private static readonly (string File, string Style, string Why)[] RingInside =
        {
            ("Resources/ControllerIcons.xaml", "FoldHeaderToggle", "a fold's line is as wide as its list, which clips its parts to the card"),
            ("Resources/ControllerIcons.xaml", "MoreHeaderToggle", "the More line is as wide as its card"),
            ("Resources/ControllerIcons.xaml", "CardFootLink", "the link is as wide as its card"),
            ("Resources/Dialogs.xaml", "DialogListItem", Fills),
            ("Resources/Dialogs.xaml", "DialogPickListItem", Fills),
            ("Resources/Dialogs.xaml", "DialogRadioListItem", Fills),
            ("Resources/Dialogs.xaml", "DialogOptionItem", Fills),
            ("Resources/Dialogs.xaml", "DialogMoreToggle", "the More line is as wide as the scroll view it stands in"),
            ("Views/CommunityConfigsPanel.xaml", "PickRow", Fills),
            ("Views/CustomTelemetryFormatsDialog.xaml", "ListBoxItem of FormatList", Fills),
            ("Views/DevicesPage.xaml", "DeviceRowContainer", Fills),
            ("Views/HomePage.xaml", "SlotStageEdge", "the picture's stage clips itself"),
            ("Views/IconPicker.xaml", "IconTile", "the first row and column stand at the edge of the scroll view"),
            ("Views/RecordingReviewView.xaml", "ListBoxItem of ShownLines", Fills),
        };

        /// <summary>The library's looks that styles of the app's own stand on.
        /// <see cref="TheAppsOwnLooks_DrawTheRing"/> reads what each
        /// draws.</summary>
        private static readonly HashSet<string> LibraryLooks = new(StringComparer.Ordinal) { "DefaultUiButtonStyle", "DefaultListBoxItemStyle" };

        // The controls whose look in Windows' own themes sets a mark, a check
        // box, a radio button and a combo box's item among them by descent.
        private static readonly Type[] Kinds = { typeof(ButtonBase), typeof(ListBoxItem), typeof(TabItem), typeof(TreeViewItem), typeof(ComboBox) };

        /// <summary>The names of those controls, the library's and the app's
        /// own among them.</summary>
        private static readonly HashSet<string> Marked = typeof(Button).Assembly.GetExportedTypes()
            .Concat(typeof(Wpf.Ui.Controls.Button).Assembly.GetExportedTypes())
            .Concat(typeof(App).Assembly.GetTypes())
            .Where(t => Kinds.Any(k => k.IsAssignableFrom(t)))
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        /// <summary>A style in the markup, and which of the setters that count
        /// here it has. Its mark is the key it names, empty for one that takes
        /// the mark away and null for one that says nothing of it.</summary>
        private sealed record StyleAt(string File, string Name, string Key, string Target, string Base, bool Template, string Mark, bool NoFocus);

        [Fact]
        public void AStyleWithATemplateOfItsOwn_NamesItsMark()
        {
            var all = Styles();
            Assert.True(all.Count > 500, "the walk read " + all.Count + " styles");
            bool Unmarked(StyleAt style)
            {
                var chain = Chain(style, all);
                string mark = MarkOf(chain);
                return !chain.Any(c => c.NoFocus) && (mark == null ? !LibraryLooks.Contains(chain[^1].Base) : mark.Length == 0);
            }
            var without = all.Where(s => s.Template && Marked.Contains(s.Target) && Unmarked(s)).Select(s => s.File + " " + s.Name).ToList();
            var listed = NoMark.Select(k => k.File + " " + k.Style).ToList();
            Assert.True(!without.Except(listed).Any(), "A template of the app's own and no focus mark, so the keyboard draws Windows' dashed line. "
                + "Set FocusVisualStyle to DefaultControlFocusVisualStyle, or to " + Inside + " where a ring round the control would be cut: "
                + string.Join(", ", without.Except(listed)));
            Assert.True(!listed.Except(without).Any(), "Listed in NoMark without need: " + string.Join(", ", listed.Except(without)));

            // WPF passes over a setter whose key no dictionary has. That is no
            // error, and the control is back at Windows' line.
            var keys = all.Where(s => s.Key != null).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
            var unknown = all.Where(s => !string.IsNullOrEmpty(s.Mark) && !keys.Contains(s.Mark)).Select(s => s.File + " " + s.Name + ": " + s.Mark).ToList();
            Assert.True(unknown.Count == 0, "A focus mark that no dictionary has: " + string.Join(", ", unknown));
        }

        [Fact]
        public void ARingThatWouldBeCut_IsDrawnInside()
        {
            var all = Styles();
            foreach (var (file, style, why) in RingInside)
            {
                string mark = MarkOf(Chain(Assert.Single(all, s => s.File == file && s.Name == style), all));
                Assert.True(mark == Inside, file + " " + style + " takes " + (mark ?? "no mark") + ", and " + why);
            }

            // The pressable border clips itself where it is told to, as a
            // controller's picture on Home is, and its ring goes with it.
            var clipped = ReachMarkup.Files().SelectMany(path => XDocument.Load(path).Descendants()
                .Where(e => e.Name.LocalName == "ClickBorder" && ReachMarkup.Attr(e, "ClipToBounds") == "True")
                .Select(e => (File: FileOf(path), Style: KeyIn(ReachMarkup.Attr(e, "Style"))))).ToList();
            Assert.Equal(2, clipped.Count(c => c.File == "Views/HomePage.xaml"));
            Assert.All(clipped, c => Assert.Equal(Inside, MarkOf(Chain(all.First(s => s.Key == c.Style && s.File == c.File), all))));
        }

        /// <summary>What the keyboard's focus draws on a control in each of the
        /// app's looks: the ring round it, the same ring inside a row that
        /// fills its card, and on a tile the ring with a tile's corners. A
        /// check box whose style names no mark draws Windows' dashed line,
        /// whatever the system key holds.</summary>
        [Fact]
        public void TheAppsOwnLooks_DrawTheRing()
        {
            PageRenderDumpPages.WithApp((app, _) =>
            {
                foreach (string key in new[] { "SwitchCheckBox", "SegmentRadio", "StatePill", "LinkButton", "PartListItem", "QuietToggle" }.Concat(LibraryLooks))
                {
                    var ring = DrawnOn(app, (Style)app.FindResource(key));
                    Assert.True(ring.RadiusX == 6 && ring.Margin == new Thickness(-2) && ring.StrokeDashArray.Count == 0, key + " draws another mark");
                }
                foreach (string key in new[] { "FoldHeaderToggle", "MoreHeaderToggle", "CardFootLink" })
                {
                    var ring = DrawnOn(app, (Style)app.FindResource(key));
                    Assert.True(ring.RadiusX == 6 && ring.Margin == new Thickness(2) && ring.StrokeDashArray.Count == 0, key + " draws another mark");
                }
                var tile = DrawnOn(app, (Style)app.FindResource("ExtraTileOpenButton"));
                Assert.True(tile.RadiusX == 12 && tile.StrokeDashArray.Count == 0, "ExtraTileOpenButton draws another mark");
                Assert.NotEmpty(DrawnOn(app, new Style(typeof(CheckBox))).StrokeDashArray);
            }, TimeSpan.FromMinutes(2), "The focus mark test timed out.");
        }

        // ── Helpers ──

        /// <summary>The mark a control with the style draws. WPF asks the
        /// system key only for a control that nothing gave a mark
        /// (KeyboardNavigation.ShowFocusVisual).</summary>
        private static Rectangle DrawnOn(App app, Style style)
        {
            var control = (FrameworkElement)Activator.CreateInstance(style.TargetType);
            control.Style = style;
            // A control made in code takes Windows' look once it is initialized.
            control.BeginInit();
            control.EndInit();
            var mark = control.FocusVisualStyle;
            if (ReferenceEquals(mark, FrameworkElement.FocusVisualStyleProperty.GetMetadata(control).DefaultValue))
                mark = (Style)app.FindResource(SystemParameters.FocusVisualStyleKey);
            for (; mark != null; mark = mark.BasedOn)
                if (mark.Setters.OfType<Setter>().FirstOrDefault(s => s.Property == Control.TemplateProperty)?.Value is ControlTemplate template)
                    return (Rectangle)template.LoadContent();
            throw new InvalidOperationException("The mark has no template.");
        }

        private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static List<StyleAt> Styles() => ReachMarkup.Files().SelectMany(Read).ToList();

        private static string FileOf(string path) => Path.GetRelativePath(ReachMarkup.AppRoot, path).Replace('\\', '/');

        /// <summary>The key a StaticResource or a DynamicResource names, empty
        /// for {x:Null}.</summary>
        private static string KeyIn(string value) => value == null ? null
            : value == "{x:Null}" ? string.Empty : value.Trim().TrimEnd('}').Split(' ', '=')[^1];

        /// <summary>The mark a style ends up with: the nearest one said.</summary>
        private static string MarkOf(List<StyleAt> chain) => chain.Select(c => c.Mark).FirstOrDefault(m => m != null);

        /// <summary>The styles of a markup file. One with no key goes by its
        /// control and the nearest name above it.</summary>
        private static IEnumerable<StyleAt> Read(string path)
        {
            string file = FileOf(path);
            foreach (var style in XDocument.Load(path).Descendants().Where(d => d.Name.LocalName == "Style"))
            {
                XElement SetterOf(string property) => style.Elements().LastOrDefault(s => s.Name.LocalName == "Setter"
                    && ("." + ReachMarkup.Attr(s, "Property")).EndsWith("." + property, StringComparison.Ordinal));
                string ValueOf(string property) => SetterOf(property) is { } setter ? ReachMarkup.Attr(setter, "Value") : null;
                string key = (string)style.Attribute(X + "Key");
                string target = ReachMarkup.Attr(style, "TargetType")?.TrimEnd('}').Split(':', ' ')[^1];
                string basedOn = ReachMarkup.Attr(style, "BasedOn")?.Trim();
                yield return new StyleAt(file,
                    key ?? target + " of " + style.Ancestors().Select(a => (string)a.Attribute(X + "Name")).FirstOrDefault(n => n != null),
                    key, target, basedOn == null ? null : basedOn["{StaticResource ".Length..^1].Replace("ResourceKey=", "").Trim(),
                    SetterOf("Template") != null, KeyIn(ValueOf("FocusVisualStyle")), ValueOf("Focusable") == "False");
            }
        }

        /// <summary>A style and the app's own styles under it, a file's own
        /// style of a key before the dictionaries' of that key.</summary>
        private static List<StyleAt> Chain(StyleAt style, List<StyleAt> all)
        {
            var chain = new List<StyleAt> { style };
            while (true)
            {
                var at = chain[^1];
                var below = at.Base == null ? null : all.Where(s => s.Key == at.Base && !chain.Contains(s))
                    .OrderBy(s => s.File == at.File ? 0 : s.File.StartsWith("Views/", StringComparison.Ordinal) ? 2 : 1).FirstOrDefault();
                if (below == null) return chain;
                chain.Add(below);
            }
        }
    }
}
