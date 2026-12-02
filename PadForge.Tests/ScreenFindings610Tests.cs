using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine.Data;
using PadForge.Search;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Words in a picker read as the rest of the interface's labels do: a
    /// picker's items are Title Case, as every picker's are, and the line
    /// under a picker that names what it holds when nothing is picked opens
    /// like "(Any Device)". Twitch Chat's Who Approves !claim and the menu
    /// editor's "(host default)" were the only ones in sentence case (seen
    /// in the 6.1.0 screenshots).
    /// </summary>
    public class PickerWordsCasingTests
    {
        private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal)
        {
            "a", "an", "the", "of", "or", "and", "to", "in", "on", "for", "at", "by", "as", "per", "with", "from", "into", "than", "vs",
        };

        private static Dictionary<string, string> English()
        {
            var doc = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Resources", "Strings", "Strings.resx"));
            return doc.Root.Elements("data").ToDictionary(e => (string)e.Attribute("name"), e => (string)e.Element("value"));
        }

        /// <summary>The words after the first that start in lower case and
        /// are no small word a title keeps lower.</summary>
        private static IEnumerable<string> LowerWords(string value)
            => Regex.Matches(value, @"[A-Za-z][\w’'-]*").Select(m => m.Value).Skip(1)
                .Where(w => char.IsLower(w[0]) && !SmallWords.Contains(w));

        [Fact]
        public void EveryPickerItemOnThePagesIsTitleCase()
        {
            var english = English();
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            var views = Directory.GetFiles(Path.Combine(dir.FullName, "PadForge.App", "Views"), "*.xaml");
            var keys = views.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"<ComboBoxItem Content=""\{Binding (\w+)").Select(m => m.Groups[1].Value))
                .Distinct().ToList();
            Assert.True(keys.Count > 200, keys.Count + " picker items");
            var sentence = keys.Where(k => english.ContainsKey(k) && LowerWords(english[k]).Any())
                .Select(k => k + " = " + english[k]).ToList();
            Assert.Empty(sentence);
        }

        [Theory]
        [InlineData("Mapping_AnyDevice")]
        [InlineData("Menu_ClickDefault")]
        [InlineData("Menu_NotRecorded")]
        public void APickersEmptyLineOpensLikeATitle(string key)
        {
            string value = English()[key];
            Assert.Matches(@"^\(\p{Lu}.*\)$", value);
            Assert.Empty(LowerWords(value));
        }
    }

    /// <summary>
    /// A key's legend in the key lights picture is whole. Num Lock's "NumLk"
    /// is wider at the picture's legend size than its key, and was cut to
    /// "Num…" where every other key showed its legend (seen in the 6.1.0
    /// screenshots). A legend wider than its key is drawn smaller to fit,
    /// and a pick, which draws the key's edge, does not change its size.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class KeyLightsLegendTests
    {
        private static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Under<T>(child)) yield return below;
            }
        }

        [Fact]
        public void ALongLegendIsDrawnWholeInsideItsKey()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var map = new LightMap(new[]
                {
                    new LightInfo(0, LightKind.Key, 0x29, LightKeySource.Device),   // Esc
                    new LightInfo(1, LightKind.Key, 0x53, LightKeySource.Device),   // Num Lock
                    new LightInfo(2, LightKind.Key, 0x04, LightKeySource.Device),   // A
                    new LightInfo(3, LightKind.Key, 0x59, LightKeySource.Device),   // keypad 1
                });
                var card = new KeyColorsCardViewModel();
                card.Attach(new DeviceSlotConfig(), map, new[] { new ShiftLayerInfo { LayerMask = "Base", LayerName = "Base" } });
                var view = new KeyLightsView { Source = card };
                var window = new Window
                {
                    Content = view, Width = 900, Height = 400, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
                };
                try
                {
                    window.Show();
                    dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();

                    var legend = Under<TextBlock>(view).Single(t => t.Text == "NumLk");
                    var key = Under<PadForge.Controls.ClickBorder>(view).Single(b => Under<TextBlock>(b).Contains(legend));
                    double whole = new FormattedText(legend.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface(legend.FontFamily, legend.FontStyle, legend.FontWeight, legend.FontStretch),
                        legend.FontSize, Brushes.Black, 1.0).Width;
                    Assert.True(whole > key.ActualWidth - KeyLightsView.LegendInset,
                        $"control: NumLk ({whole:0.0}) fits its key ({key.ActualWidth:0.0}) at the legend's size, so this test shows nothing");
                    // Laid out at its whole width, then drawn inside the key.
                    // Layout rounding takes up to half a unit off a width.
                    Assert.True(legend.ActualWidth >= whole - 0.5, $"NumLk was given {legend.ActualWidth:0.0} of its {whole:0.0}");
                    var drawn = legend.TransformToAncestor(key).TransformBounds(new Rect(legend.RenderSize));
                    Assert.True(drawn.Left >= -0.01 && drawn.Right <= key.ActualWidth + 0.01, $"NumLk stands at {drawn} in a key {key.ActualWidth:0.0} wide");

                    // A pick draws the key's edge and keeps the legend's size.
                    double before = drawn.Width;
                    card.SetSelection(new[] { 1 });
                    dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    double picked = legend.TransformToAncestor(key).TransformBounds(new Rect(legend.RenderSize)).Width;
                    Assert.Equal(before, picked, 3);

                    // A legend that fits keeps the legend size.
                    var esc = Under<TextBlock>(view).Single(t => t.Text == "Esc");
                    var escKey = Under<PadForge.Controls.ClickBorder>(view).Single(b => Under<TextBlock>(b).Contains(esc));
                    Assert.Equal(esc.ActualWidth, esc.TransformToAncestor(escKey).TransformBounds(new Rect(esc.RenderSize)).Width, 3);
                }
                finally { window.Close(); }
            }, TimeSpan.FromMinutes(2), "The key lights legend test timed out.");
        }
    }

    /// <summary>
    /// A list's scroll bar stands beside its rows, never on them. WPF UI
    /// lays a list's scroll bar over its content's right edge, and the
    /// picked row of Search's results and of Get Profiles' starters ran
    /// under the bar's thumb (seen in the 6.1.0 screenshots). The Devices
    /// page puts its bars in a padding for the same reason.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ListScrollBarRoomTests
    {
        private static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Under<T>(child)) yield return below;
            }
        }

        private static void Settle(Window window)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>The picked row's right edge and the shown scroll bar's
        /// left edge, in the list's own units.</summary>
        private static (double RowRight, double BarLeft) Edges(ListBox list)
        {
            var bar = Under<ScrollBar>(list).Single(b => b.Orientation == Orientation.Vertical && b.IsVisible);
            Assert.True(bar.ActualWidth > 0, "control: the list shows no scroll bar");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem);
            Assert.NotNull(row);
            var edge = Under<Border>(row).First();
            double rowRight = edge.TransformToAncestor(list).TransformBounds(new Rect(edge.RenderSize)).Right;
            double barLeft = bar.TransformToAncestor(list).TransformBounds(new Rect(bar.RenderSize)).Left;
            return (rowRight, barLeft);
        }

        [Fact]
        public void SearchsScrollBarStandsBesideItsPickedResult()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var results = Enumerable.Range(1, 24).Select(i => new SearchResult
                {
                    Title = "Trigger " + i.ToString(CultureInfo.InvariantCulture),
                    Where = "Extended #1, Sticks & Triggers",
                    Group = SearchGroup.Settings,
                    GroupLabel = "Settings",
                }).ToList();
                var search = new SearchViewModel(_ => results) { Query = "trigger" };
                var panel = new SearchPanel { DataContext = search };
                var window = new Window
                {
                    Content = panel, Width = 660, Height = 700, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
                };
                try
                {
                    window.Show();
                    Settle(window);
                    panel.FitTo(560);
                    search.SelectedResult = results[0];
                    Settle(window);
                    var list = (ListBox)panel.FindName("SearchResultsList");
                    var (rowRight, barLeft) = Edges(list);
                    Assert.True(rowRight <= barLeft + 0.01, $"the picked result ends at {rowRight:0.0}, under the scroll bar from {barLeft:0.0}");
                }
                finally { window.Close(); }
            }, TimeSpan.FromMinutes(2), "The search scroll bar test timed out.");
        }

        [Fact]
        public void TheStartersScrollBarStandsBesideThePickedStarter()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var dialog = new GetProfilesDialog(new SettingsViewModel { EnableCommunityConfigLookup = false }, GetProfilesTab.Starters)
                {
                    SizeToContent = SizeToContent.Manual, Height = 460, Left = -10000, Top = -10000, ShowActivated = false,
                };
                try
                {
                    dialog.Show();
                    Settle(dialog);
                    var list = (ListBox)dialog.FindName("StarterList");
                    Assert.NotNull(list.SelectedItem);
                    var (rowRight, barLeft) = Edges(list);
                    Assert.True(rowRight <= barLeft + 0.01, $"the picked starter ends at {rowRight:0.0}, under the scroll bar from {barLeft:0.0}");
                }
                finally { dialog.Close(); }
            }, TimeSpan.FromMinutes(2), "The starters scroll bar test timed out.");
        }
    }
}
