using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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

        /// <summary>A switch on a source's line is named in Title Case, as
        /// Sticky, Flip Output and Start Where Steering Began are. The
        /// relative axis switch read "This axis moves relatively" (seen in
        /// the 6.1.0 screenshots).</summary>
        [Fact]
        public void EverySwitchOnASourcesLineIsNamedInTitleCase()
        {
            var english = English();
            var page = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Views", "PadPage.xaml"));
            var labels = page.Descendants().Where(e => e.Name.LocalName == "StackPanel" && (string)e.Attribute("Style") == "{StaticResource LineGroup}"
                    && e.Elements().Any(c => c.Name.LocalName == "CheckBox" && (string)c.Attribute("Style") == "{StaticResource SwitchCheckBox}"))
                .Select(g => g.Elements().FirstOrDefault(c => c.Name.LocalName == "TextBlock" && (string)c.Attribute("Style") == "{StaticResource LineLabel}"))
                .Where(t => t != null)
                .Select(t => Regex.Match((string)t.Attribute("Text") ?? "", @"^\{Binding (\w+),").Groups[1].Value)
                .Where(k => k.Length > 0).Distinct().ToList();
            Assert.True(labels.Count >= 5, labels.Count + " switch labels");
            Assert.Empty(labels.Where(k => LowerWords(english[k]).Any()).Select(k => k + " = " + english[k]));
        }

        [Theory]
        [InlineData("Mapping_AnyDevice")]
        [InlineData("Menu_ClickDefault")]
        [InlineData("Menu_NotRecorded")]
        [InlineData("Macro_None")]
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

        [Fact]
        public void TheWorkshopConfigsScrollBarStandsBesideThePickedConfig()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var panel = new CommunityConfigsPanel();
                var window = new Window
                {
                    Content = panel, Width = 1100, Height = 520, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
                };
                try
                {
                    ((UIElement)panel.FindName("ConfigsColumn")).Visibility = Visibility.Visible;
                    ((UIElement)panel.FindName("ColdPanel")).Visibility = Visibility.Collapsed;
                    for (int i = 0; i < 20; i++)
                        panel.Configs.Add(new WorkshopConfigItem
                        {
                            FileId = (ulong)(i + 1), Title = "Config " + i.ToString(CultureInfo.InvariantCulture),
                            Tags = new List<WorkshopTagChipItem>(),
                        });
                    window.Show();
                    Settle(window);
                    var list = (ListBox)panel.FindName("ConfigList");
                    list.SelectedIndex = 0;
                    Settle(window);
                    var (rowRight, barLeft) = Edges(list);
                    Assert.True(rowRight <= barLeft + 0.01, $"the picked config ends at {rowRight:0.0}, under the scroll bar from {barLeft:0.0}");
                }
                finally { window.Close(); }
            }, TimeSpan.FromMinutes(2), "The Workshop configs scroll bar test timed out.");
        }
    }

    /// <summary>
    /// A Workshop game's head names the game and its count of configs. In
    /// one text the count was cut first, "42…" beside a long name (seen in
    /// the 6.1.0 screenshots). The name trims and the count stays whole, on
    /// the name's baseline.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WorkshopGameHeadTests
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

        private static double WholeWidth(TextBlock text)
        {
            var copy = new TextBlock { FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
            foreach (var inline in text.Inlines.ToList())
                if (inline is System.Windows.Documents.Run run)
                    copy.Inlines.Add(new System.Windows.Documents.Run(run.Text) { FontSize = run.FontSize, FontWeight = run.FontWeight });
            if (copy.Inlines.Count == 0) copy.Text = text.Text;
            copy.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return copy.DesiredSize.Width;
        }

        [Fact]
        public void ALongNameTrims_AndTheCountStaysWholeOnItsBaseline()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var panel = new CommunityConfigsPanel();
                var window = new Window
                {
                    Content = panel, Width = 1100, Height = 700, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
                };
                try
                {
                    ((UIElement)panel.FindName("ConfigsColumn")).Visibility = Visibility.Visible;
                    ((UIElement)panel.FindName("ColdPanel")).Visibility = Visibility.Collapsed;
                    object gameName = panel.FindName("GameNameText");
                    object gameCount = panel.FindName("GameCountText");
                    void Put(object part, string words)
                    {
                        if (part is TextBlock block) block.Text = words;
                        else ((System.Windows.Documents.Run)part).Text = words;
                    }
                    Put(gameName, "SONIC X SHADOW GENERATIONS DIGITAL DELUXE EDITION");
                    Put(gameCount, "42 configs");
                    window.Show();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();

                    // The text that shows the count, whatever holds it.
                    var countText = Under<TextBlock>(panel).Single(t => ReferenceEquals(t, gameCount)
                        || t.Inlines.Any(i => ReferenceEquals(i, gameCount)));
                    Assert.True(countText.IsVisible, "control: the game's head is not shown");
                    double whole = WholeWidth(countText);
                    // Layout rounding takes up to half a unit off a width.
                    Assert.True(countText.ActualWidth >= whole - 0.5,
                        $"the text with the count is {countText.ActualWidth:0.0} of its {whole:0.0}: the count is cut");

                    // The name gave way: it trims.
                    if (gameName is TextBlock nameText)
                    {
                        Assert.True(nameText.ActualWidth < WholeWidth(nameText), "control: the name is not long enough to trim");

                        // One baseline: the lowest ink of the name's capitals
                        // and of the count's digits stand on one row.
                        var head = (FrameworkElement)VisualTreeHelper.GetParent(nameText);
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(head.ActualWidth), (int)Math.Ceiling(head.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(head);
                        int stride = bitmap.PixelWidth * 4;
                        var pixels = new byte[stride * bitmap.PixelHeight];
                        bitmap.CopyPixels(pixels, stride, 0);
                        int LowestInk(Rect r)
                        {
                            int lowest = -1;
                            for (int y = 0; y < bitmap.PixelHeight; y++)
                                for (int x = (int)r.Left; x < Math.Min(bitmap.PixelWidth, (int)r.Right); x++)
                                    if (pixels[y * stride + x * 4 + 3] > 128) { lowest = y; break; }
                            return lowest;
                        }
                        var nameBox = nameText.TransformToAncestor(head).TransformBounds(new Rect(nameText.RenderSize));
                        var countBox = countText.TransformToAncestor(head).TransformBounds(new Rect(countText.RenderSize));
                        double digits = new FormattedText("42", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            new Typeface(countText.FontFamily, countText.FontStyle, countText.FontWeight, countText.FontStretch),
                            countText.FontSize, Brushes.Black, 1.0).Width;
                        int nameFoot = LowestInk(new Rect(nameBox.Left, 0, Math.Min(60, nameBox.Width), 1));
                        int countFoot = LowestInk(new Rect(countBox.Left + countText.Padding.Left, 0, digits, 1));
                        Assert.True(nameFoot > 0 && countFoot > 0, $"control: no ink ({nameFoot}, {countFoot})");
                        Assert.InRange(countFoot - nameFoot, -1, 1);
                    }
                }
                finally { window.Close(); }
            }, TimeSpan.FromMinutes(2), "The Workshop head test timed out.");
        }
    }

    /// <summary>
    /// Keyboard focus after a key opens a place (tutorial 26, NVDA on 6.1).
    /// Ctrl+Tab on a mapping row opened Sticks &amp; Triggers and left the
    /// focus on the window, so a screen reader said "PadForge, window" and a
    /// second Ctrl+Tab went nowhere. Enter on Home's first-run Xbox tile
    /// made the controller and opened its page with the focus on the window,
    /// and the next Tab started over at the sidebar.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class KeyboardFocusFindings610Tests
    {
        /// <summary>The page in a window that Windows never activates. With
        /// <paramref name="active"/> it counts as the active one.</summary>
        private static void WithPage(Action<PadViewModel, PadPage, Window, Dispatcher> body, bool active = true)
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                if (active) PadPage.WindowIsActiveForTest = () => true;
                var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
                var page = new PadPage { DataContext = vm };
                var window = new Window
                {
                    Width = 1500, Height = 1400, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                try
                {
                    window.Show();
                    vm.SelectedConfigTab = 0;
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();
                    body(vm, page, window, dispatcher);
                }
                finally
                {
                    PadPage.WindowIsActiveForTest = null;
                    window.Close();
                }
            }, TimeSpan.FromMinutes(3), "The keyboard focus test timed out.");
        }

        private static string Describe(object focused)
            => focused == null ? "nothing" : focused.GetType().Name + " " + ((focused as FrameworkElement)?.Name ?? "");

        /// <summary>Each Ctrl+Tab and Ctrl+Shift+Tab opens the next or the
        /// previous section with the focus inside it, so the key works
        /// again.</summary>
        [Fact]
        public void CtrlTab_PutsTheFocusInsideTheSectionItOpens()
        {
            WithPage((vm, page, window, dispatcher) =>
            {
                var tabs = (TabControl)page.FindName("SectionTabs");
                var picture = (RadioButton)page.FindName("TabController");
                picture.Focus();
                Assert.Same(picture, FocusManager.GetFocusedElement(window));

                foreach (bool backward in new[] { false, false, true })
                {
                    int before = vm.SelectedSection;
                    page.CycleSection(backward);
                    PageRenderDump.Settle(dispatcher);
                    Assert.NotEqual(before, vm.SelectedSection);
                    var content = Assert.IsAssignableFrom<Visual>(tabs.SelectedContent);
                    var at = FocusManager.GetFocusedElement(window);
                    Assert.True(at is Visual v && (ReferenceEquals(v, content) || v.IsDescendantOf(content)),
                        "section " + vm.SelectedSection + ": the focus is on " + Describe(at) + ", outside the section");
                }
            });
        }

        /// <summary>The page, shown with the focus on nothing, puts it on its
        /// first control.</summary>
        [Fact]
        public void TakeFocus_LandsOnThePagesFirstControl()
        {
            WithPage((vm, page, window, dispatcher) =>
            {
                FocusManager.SetFocusedElement(window, null);
                Keyboard.ClearFocus();
                page.TakeFocus();
                PageRenderDump.Settle(dispatcher);
                var at = FocusManager.GetFocusedElement(window);
                Assert.True(at is Control { IsTabStop: true } c && c.IsDescendantOf(page), "the focus is on " + Describe(at));
            });
        }

        /// <summary>A press an assistant makes on a Home card, or on the link
        /// to Macros &amp; Menus, while another program is in front opens the
        /// page and moves no focus. Windows activates the window that gets
        /// the focus, and an assistant must never do that. The two tests of
        /// an active window show that the same calls move it there.</summary>
        [Fact]
        public void InAWindowThatIsNotActive_NoFocusMoves()
        {
            WithPage((vm, page, window, dispatcher) =>
            {
                Assert.False(window.IsActive);
                foreach (Action opens in new Action[] { page.TakeFocus, page.TakeSectionFocus })
                {
                    FocusManager.SetFocusedElement(window, null);
                    Keyboard.ClearFocus();
                    opens();
                    PageRenderDump.Settle(dispatcher);
                    var at = FocusManager.GetFocusedElement(window);
                    Assert.True(at == null, "the focus is on " + Describe(at));
                }
            }, active: false);
        }

        /// <summary>A control inside a section that opens another section,
        /// as a sound row's Open Macro does, leaves the focus inside the
        /// section it opens when a key pressed it.</summary>
        [Fact]
        public void AKeyThatOpensAnotherSectionFromInsideOne_KeepsTheFocusInIt()
        {
            WithPage((vm, page, window, dispatcher) =>
            {
                var tabs = (TabControl)page.FindName("SectionTabs");
                var picture = (RadioButton)page.FindName("TabController");
                picture.Focus();
                Assert.Same(picture, FocusManager.GetFocusedElement(window));
                PadPage.KeyboardWasLastForTest = () => true;
                try
                {
                    vm.SelectedConfigTab = PadViewModel.MacrosTabIndex;
                    PageRenderDump.Settle(dispatcher);
                    Assert.Equal(PadViewModel.MacrosSection, vm.SelectedSection);
                    var at = FocusManager.GetFocusedElement(window);
                    Assert.True(at is Visual v && v.IsDescendantOf((Visual)tabs.SelectedContent),
                        "the focus is on " + Describe(at) + ", outside the section");
                }
                finally
                {
                    PadPage.KeyboardWasLastForTest = null;
                }
            });
        }

        private static IEnumerable<FrameworkElement> Under(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement e) yield return e;
                foreach (var below in Under(child)) yield return below;
            }
        }

        /// <summary>In the list, the stop between the list's More button and
        /// the first mapping row is the first group's band, which folds the
        /// group. It took the focus with nothing a screen reader could name,
        /// so NVDA said nothing (tutorial 26, take 1). WPF's group peer finds
        /// an Expander's toggle by its template part name, HeaderSite
        /// (Expander.ExpanderToggleButton, GroupItemAutomationPeer), and the
        /// band was named Band. The band speaks as its group, with the group's
        /// open or folded state, and Tab goes More, band, first row, and
        /// Shift+Tab back the same way.</summary>
        [Fact]
        public void InTheList_TheStopBeforeTheFirstRow_IsTheGroupsBand_AndSpeaksAsTheGroup()
        {
            WithPage((vm, page, window, dispatcher) =>
            {
                vm.SelectedConfigTab = PadViewModel.MappingsTabIndex;
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();
                PageRenderDump.Settle(dispatcher);
                Assert.True(vm.IsButtonsListView, "the list does not show");
                var more = Under(page).Single(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "Pad_ListMore");
                var grid = (DataGrid)page.FindName("MappingDataGrid");
                Assert.True(grid.IsVisible && grid.Items.Count > 0, "the list has no rows");

                more.Focus();
                Assert.Same(more, FocusManager.GetFocusedElement(window));
                more.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                var band = Assert.IsAssignableFrom<ToggleButton>(FocusManager.GetFocusedElement(window));
                var expander = Assert.IsType<Expander>(band.TemplatedParent);
                Assert.Same(band, expander.Template.FindName("HeaderSite", expander));

                var group = Assert.IsType<GroupItem>(expander.TemplatedParent);
                var groupPeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(group);
                groupPeer.GetChildren();
                var bandPeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(band);
                Assert.Same(groupPeer, bandPeer.EventsSource);
                Assert.Equal(System.Windows.Automation.ExpandCollapseState.Expanded,
                    ((System.Windows.Automation.Provider.IExpandCollapseProvider)groupPeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse)).ExpandCollapseState);

                band.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                var at = FocusManager.GetFocusedElement(window);
                var row = at as DataGridRow;
                Assert.True(row != null && ReferenceEquals(row.Item, grid.Items[0]), "Tab from the band stops on " + Describe(at));

                row.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                Assert.Same(band, FocusManager.GetFocusedElement(window));
                band.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                Assert.Same(more, FocusManager.GetFocusedElement(window));
            });
        }

        /// <summary>The Profiles page's controller picture and the Overlays
        /// page's link to Macros &amp; Menus open a controller page from
        /// another page, and from the keyboard they hand it the focus: the
        /// picture to the page, the link to the section it opens.</summary>
        [Fact]
        public void TheProfilesPictureAndTheOverlaysLink_GiveTheFocusToWhatTheyOpen()
        {
            string code = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            Assert.Matches(new Regex(@"ProfilesPageView\.ControllerOpenRequested \+= \(s, slotIndex\) =>\s*\{\s*NavigateToSlot\(slotIndex\);\s*if \(PadPage\.KeyboardWasLast\(\)\) PadPageView\.TakeFocus\(\);"), code);
            int menus = code.IndexOf("private void OpenFirstControllerMenus()", StringComparison.Ordinal);
            Assert.True(menus > 0);
            string method = code.Substring(menus, code.IndexOf("\n        }", menus, StringComparison.Ordinal) - menus);
            int open = method.IndexOf("NavigateToSlot(first.PadIndex);", StringComparison.Ordinal);
            int focus = method.IndexOf("if (PadPage.KeyboardWasLast()) PadPageView.TakeSectionFocus();", StringComparison.Ordinal);
            Assert.True(open > 0 && focus > open, "the Overlays link leaves the focus on the window");
        }

        /// <summary>A controller made from the keyboard, by a first-run
        /// tile or by Add a Controller, and a Home card opened from the
        /// keyboard, hand the focus to the controller's page once it
        /// shows.</summary>
        [Fact]
        public void AControllerPageOpenedFromTheKeyboard_TakesTheFocus()
        {
            string code = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            int maker = code.IndexOf("private void CreateController(VirtualControllerType type, Guid device)", StringComparison.Ordinal);
            Assert.True(maker > 0);
            string method = code.Substring(maker, code.IndexOf("\n        }", maker, StringComparison.Ordinal) - maker);
            int keyboard = method.IndexOf("bool fromKeyboard = PadPage.KeyboardWasLast();", StringComparison.Ordinal);
            int open = method.IndexOf("NavigateToSlot(", StringComparison.Ordinal);
            int focus = method.IndexOf("if (fromKeyboard) PadPageView.TakeFocus();", StringComparison.Ordinal);
            Assert.True(keyboard >= 0 && open > keyboard && focus > open, "a controller made from the keyboard leaves the focus on the window");
            Assert.Matches(new Regex(@"HomePageView\.SlotCardClicked \+= \(s, slotIndex\) =>\s*\{\s*NavigateToSlot\(slotIndex\);\s*if \(PadPage\.KeyboardWasLast\(\)\) PadPageView\.TakeFocus\(\);"), code);
        }
    }

    /// <summary>
    /// A file dragged from Explorer while PadForge runs with rights the
    /// shell lacks (tutorial 15 on 6.1). Windows keeps the shell's OLE drag
    /// out of such a window, and only the Plugins page took the shell's
    /// older WM_DROPFILES, so a file dropped on the Profiles page's tile or
    /// on Get Profiles' Import a File never arrived. Every file drop target
    /// takes the shell's drop through one ShellDrop and hands the files to
    /// the code its OLE drop runs. The drops here are WM_DROPFILES sent to
    /// the window with a handle shaped as the shell's.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ShellDropTargetsTests
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr hwnd, string name);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, ref ChangeFilter status);

        /// <summary>CHANGEFILTERSTRUCT (winuser.h).</summary>
        private struct ChangeFilter
        {
            public uint Size, Status;
        }

        private const int GWL_EXSTYLE = -20, WS_EX_ACCEPTFILES = 0x10;
        private const uint MSGFLT_ALLOW = 1, MSGFLT_DISALLOW = 2;
        private const uint ALREADYALLOWED_FORWND = 1, ALREADYDISALLOWED_FORWND = 2;

        private static bool AcceptsFiles(IntPtr hwnd) => (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_ACCEPTFILES) != 0;

        /// <summary>Asks Windows to allow or refuse a message and returns its
        /// answer, which says when the window did so already.</summary>
        private static uint Filter(IntPtr hwnd, int message, uint action)
        {
            var status = new ChangeFilter { Size = 8 };
            Assert.True(ChangeWindowMessageFilterEx(hwnd, (uint)message, action, ref status), "the message filter could not be read");
            return status.Status;
        }

        private static void Settle(Window window)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>Sends the window a shell drop of <paramref name="files"/>
        /// at a point of <paramref name="at"/>, in its own units.</summary>
        private static void DropOn(Window window, FrameworkElement at, Point point, params string[] files)
        {
            var source = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window);
            var inWindow = at.TranslatePoint(point, window);
            var device = source.CompositionTarget.TransformToDevice.Transform(inWindow);
            var header = new byte[ShellDrop.DropFilesSize];
            BitConverter.GetBytes(ShellDrop.DropFilesSize).CopyTo(header, 0);
            BitConverter.GetBytes((int)device.X).CopyTo(header, 4);
            BitConverter.GetBytes((int)device.Y).CopyTo(header, 8);
            BitConverter.GetBytes(1).CopyTo(header, 16);
            byte[] names = System.Text.Encoding.Unicode.GetBytes(string.Concat(files.Select(f => f + "\0")) + "\0");
            byte[] bytes = header.Concat(names).ToArray();
            IntPtr block = GlobalAlloc(0x0040, (UIntPtr)bytes.Length);
            Assert.NotEqual(IntPtr.Zero, block);
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, block, bytes.Length);
            // The window's hook frees the block (DragFinish).
            SendMessage(source.Handle, ShellDrop.WM_DROPFILES, block, IntPtr.Zero);
        }

        private static Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);

        /// <summary>Runs <paramref name="body"/> as a copy with rights, with a
        /// profile file on disk.</summary>
        private static void AsCopyWithRights(Action<Dispatcher, string> body)
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var saved = ShellDrop.RunsWithRights;
                ShellDrop.RunsWithRights = () => true;
                string file = Path.Combine(Path.GetTempPath(), "shell-drop-" + Guid.NewGuid().ToString("N") + PadForge.Common.ProfileTransfer.FileExtension);
                File.WriteAllText(file, "{}");
                try { body(dispatcher, file); }
                finally
                {
                    ShellDrop.RunsWithRights = saved;
                    File.Delete(file);
                }
            }, TimeSpan.FromMinutes(2), "The shell drop test timed out.");
        }

        /// <summary>A drop on a target reaches it, a drop beside it does not,
        /// and the window's OLE drop is off while a target takes the shell's
        /// drop and back once the last one goes. The shell sends its drop
        /// only to a window that accepts files, and Windows passes it to a
        /// window with more rights only when the filter allows the three
        /// messages (GLFW, win32_window.c). Both hold just as long.</summary>
        [Fact]
        public void ADrop_ReachesTheTargetUnderIt_AndTheWindowsOleDropComesBack()
        {
            AsCopyWithRights((dispatcher, file) =>
            {
                var left = new Border { Width = 200, Height = 200 };
                var right = new Border { Width = 200, Height = 200 };
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                panel.Children.Add(left);
                panel.Children.Add(right);
                var window = new Window
                {
                    Content = panel, Width = 600, Height = 400, Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                var got = new List<string>();
                var drop = new ShellDrop(left, files => got.AddRange(files));
                try
                {
                    window.Show();
                    Settle(window);
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                    Assert.True(drop.IsTaking);
                    Assert.Equal(IntPtr.Zero, GetProp(hwnd, "OleDropTargetInterface"));
                    Assert.True(AcceptsFiles(hwnd), "the window does not accept files");
                    foreach (int message in ShellDrop.ShellDropMessages)
                        Assert.Equal(ALREADYALLOWED_FORWND, Filter(hwnd, message, MSGFLT_ALLOW));

                    DropOn(window, right, Middle(right), file);
                    Assert.Empty(got);
                    DropOn(window, left, Middle(left), file);
                    Assert.Equal(new[] { file }, got);

                    left.Visibility = Visibility.Collapsed;
                    Settle(window);
                    Assert.False(drop.IsTaking);
                    Assert.NotEqual(IntPtr.Zero, GetProp(hwnd, "OleDropTargetInterface"));
                    // Two calls give these back, and each is reported by itself.
                    Assert.Multiple(
                        () => Assert.False(AcceptsFiles(hwnd), "the window still accepts files"),
                        () => Assert.All(ShellDrop.ShellDropMessages,
                            message => Assert.Equal(ALREADYDISALLOWED_FORWND, Filter(hwnd, message, MSGFLT_DISALLOW))));
                }
                finally { window.Close(); }
            });
        }

        /// <summary>A drag of PadForge's own needs WPF's drop on the window,
        /// so no target takes the shell's drop while it lasts. What shows once
        /// it is over takes the drop, a target that came into view meanwhile
        /// too, and one that went out of view does not.</summary>
        [Fact]
        public void ATargetThatShowsDuringADragOfPadForges_TakesTheShellsDropAfterIt()
        {
            AsCopyWithRights((dispatcher, file) =>
            {
                var (stays, goes, comes) = (new Border { Width = 150, Height = 200 }, new Border { Width = 150, Height = 200 },
                    new Border { Width = 150, Height = 200, Visibility = Visibility.Collapsed });
                var window = new Window
                {
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { stays, goes, comes } },
                    Width = 600, Height = 400, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false,
                };
                var got = new List<string>();
                var drops = new[] { new ShellDrop(stays, _ => { }), new ShellDrop(goes, _ => { }), new ShellDrop(comes, got.AddRange) };
                bool[] Taking() => drops.Select(d => d.IsTaking).ToArray();
                try
                {
                    window.Show();
                    Settle(window);
                    Assert.Equal(new[] { true, true, false }, Taking());
                    ShellDrop.PauseFor(() =>
                    {
                        goes.Visibility = Visibility.Collapsed;
                        comes.Visibility = Visibility.Visible;
                        Settle(window);
                        Assert.Equal(new[] { false, false, false }, Taking());
                    });
                    Assert.Equal(new[] { true, false, true }, Taking());
                    DropOn(window, comes, Middle(comes), file);
                    Assert.Equal(new[] { file }, got);
                }
                finally { window.Close(); }
            });
        }

        /// <summary>The Profiles page's tile and cards take the shell's drop
        /// and import the file as their OLE drop does.</summary>
        [Fact]
        public void TheProfilesPage_TakesTheShellsDrop()
        {
            AsCopyWithRights((dispatcher, file) =>
            {
                var page = new ProfilesPage { DataContext = new SettingsViewModel() };
                var got = new List<string>();
                page.ImportProfileFile = got.Add;
                var window = new Window
                {
                    Content = page, Width = 1456, Height = 985, Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    Settle(window);
                    var tile = (FrameworkElement)page.FindName("DropTile");
                    Assert.True(tile.IsVisible, "the drop tile does not show");
                    DropOn(window, tile, Middle(tile), file, Path.Combine(Path.GetTempPath(), "notes.txt"));
                    Assert.Equal(new[] { file }, got);
                }
                finally { window.Close(); }
            });
        }

        /// <summary>The Plugins page takes the shell's drop once it is opened
        /// from the catalog, which takes none.</summary>
        [Fact]
        public void ThePluginsPage_TakesTheShellsDrop_WhenOpenedFromTheCatalog()
        {
            AsCopyWithRights((dispatcher, file) =>
            {
                var actions = new AskedOnly();
                var page = new ExtrasPage { DataContext = new DashboardViewModel { PluginActions = actions } };
                var window = new Window
                {
                    Content = page, Width = 1456, Height = 985, Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    Settle(window);
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                    Assert.False(AcceptsFiles(hwnd), "the catalog takes files");
                    DropOn(window, page, Middle(page), file);
                    Assert.Empty(actions.Asked);

                    Assert.True(page.Show("Plugins"));
                    Settle(window);
                    Assert.True(AcceptsFiles(hwnd), "the Plugins page takes no files");
                    DropOn(window, page, Middle(page), file);
                    Assert.Equal(new[] { file }, actions.Asked);
                }
                finally { window.Close(); }
            });
        }

        /// <summary>Notes the files the page asks about. The read for the
        /// confirmation never ends, so no dialog opens.</summary>
        private sealed class AskedOnly : IPluginsPageActions
        {
            public readonly List<string> Asked = new();
            public bool Has(string path) { Asked.Add(path); return false; }
            public PluginApproval Describe(string path)
            {
                System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                return null;
            }
            public bool Add(PluginApproval approved) => false;
            public void Remove(PluginRowItem row) { }
            public void SetEnabled(PluginRowItem row, bool on) { }
            public void Approve(PluginRowItem row, PluginApproval approved) { }
            public void StartAgain(PluginRowItem row) { }
            public void SetTrust(PluginRowItem row, bool on) { }
            public RecordingRead ReadRecording(string path) => null;
            public string OpenRecording(RecordingRead read) => null;
            public void Play() { }
            public void Stop() { }
            public System.Threading.Tasks.Task<string> SaveKitAsync(string parent) => System.Threading.Tasks.Task.FromResult<string>(null);
        }

        /// <summary>Get Profiles' Import a File drop zone takes the shell's
        /// drop and reads the file as its OLE drop does.</summary>
        [Fact]
        public void GetProfilesImportAFile_TakesTheShellsDrop()
        {
            AsCopyWithRights((dispatcher, file) =>
            {
                var got = new List<string>();
                var dialog = new GetProfilesDialog(new SettingsViewModel { EnableCommunityConfigLookup = false }, GetProfilesTab.File)
                {
                    SizeToContent = SizeToContent.Manual, Height = 600, Left = -10000, Top = -10000, ShowActivated = false,
                    // A refused file keeps the window open.
                    FileImporter = (path, owner) => { got.Add(path); return new ProfileFileResult(null, "kept open"); },
                };
                try
                {
                    dialog.Show();
                    Settle(dialog);
                    var zone = (FrameworkElement)dialog.FindName("FileDropZone");
                    Assert.True(zone.IsVisible, "the drop zone does not show");
                    DropOn(dialog, zone, Middle(zone), file);
                    Assert.Equal(new[] { file }, got);
                }
                finally { dialog.Close(); }
            });
        }
    }

    /// <summary>
    /// A button's ring for the keyboard showed after a plain click (tutorial
    /// 08b on 6.1): a click gives a WPF button the keyboard focus, and the
    /// quiet reset style drew its cold ring on IsKeyboardFocused, so a
    /// mapping row's Options chevron kept a blue ring until the focus moved.
    /// A ring, an edge or a reveal a button shows for the keyboard now
    /// follows KeyboardFocusCue.Shown, which is set only when the keyboard
    /// put the focus there.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class KeyboardRingFindings610Tests
    {
        private static void Settle(Window window)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        private static Color? ColorOf(Brush brush) => (brush as SolidColorBrush)?.Color;

        /// <summary>A click leaves a quiet reset with no ring, and Tab gives
        /// it its cold ring as before.</summary>
        [Fact]
        public void AQuietReset_RingsForTheKeyboard_AndNotForAClick()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var before = new Wpf.Ui.Controls.Button { Content = "Before" };
                var reset = new Wpf.Ui.Controls.Button { Style = (Style)app.FindResource("SettingResetButton"), ToolTip = "Reset" };
                var panel = new StackPanel();
                panel.Children.Add(before);
                panel.Children.Add(reset);
                var window = new Window
                {
                    Content = panel, Width = 300, Height = 200, Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                var cold = ColorOf((Brush)app.FindResource("ColdBrush"));
                try
                {
                    window.Show();
                    Settle(window);

                    PadForge.Common.KeyboardPopup.FromKeyboardForTest = () => false;
                    reset.Focus();
                    Settle(window);
                    Assert.True(reset.IsKeyboardFocused, "the reset took no keyboard focus");
                    Assert.NotEqual(cold, ColorOf(reset.BorderBrush));

                    before.Focus();
                    PadForge.Common.KeyboardPopup.FromKeyboardForTest = () => true;
                    reset.Focus();
                    Settle(window);
                    Assert.True(reset.IsKeyboardFocused, "the reset took no keyboard focus");
                    Assert.Equal(cold, ColorOf(reset.BorderBrush));
                }
                finally
                {
                    PadForge.Common.KeyboardPopup.FromKeyboardForTest = null;
                    window.Close();
                }
            }, TimeSpan.FromMinutes(2), "The quiet reset ring test timed out.");
        }

        /// <summary>No button style or template draws anything on
        /// IsKeyboardFocused, which a click sets too: each one draws on
        /// KeyboardFocusCue.Shown. Text fields keep IsKeyboardFocused, since a
        /// click there is the start of typing.</summary>
        [Fact]
        public void NoButtonDrawsOnIsKeyboardFocused()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            string app = Path.Combine(dir.FullName, "PadForge.App");
            var found = new List<string>();
            foreach (string file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                    || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                var doc = XDocument.Parse(File.ReadAllText(file), LoadOptions.SetLineInfo);
                foreach (var e in doc.Descendants().Where(e => (string)e.Attribute("Property") == "IsKeyboardFocused"
                             && e.Name.LocalName is "Trigger" or "Condition"))
                {
                    var owner = e.Ancestors().FirstOrDefault(a => a.Name.LocalName is "Style" or "ControlTemplate");
                    string target = (string)owner?.Attribute("TargetType") ?? "";
                    if (target.EndsWith("Button", StringComparison.Ordinal) || target.EndsWith("Button}", StringComparison.Ordinal))
                        found.Add(Path.GetFileName(file) + ":" + ((System.Xml.IXmlLineInfo)e).LineNumber + " " + target);
                }
            }
            Assert.True(found.Count == 0, "Buttons that draw on IsKeyboardFocused: " + string.Join(", ", found));
        }
    }
}
