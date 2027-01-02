using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Themes;
using PadForge.Engine;
using PadForge.Engine.Sound;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What stands on the screen is whole and can be read: in the least
    /// window, in the longest languages, in a right-to-left one and under a
    /// contrast theme. Everything is laid out off the screen.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class NarrowPlacesTests
    {
        private static IEnumerable<T> Within<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T hit) yield return hit;
                foreach (var deeper in Within<T>(child)) yield return deeper;
            }
        }

        private static Rect At(FrameworkElement part, Visual of) => part.TransformToAncestor(of).TransformBounds(new Rect(part.RenderSize));

        private static void Run(string language, Action<Application, Dispatcher> body)
        {
            var before = CultureInfo.CurrentUICulture;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                try
                {
                    Strings.ChangeCulture(CultureInfo.GetCultureInfo(language));
                    body(app, dispatcher);
                }
                finally
                {
                    Strings.ChangeCulture(before);
                }
            }, TimeSpan.FromMinutes(3), "a test of the narrow places timed out");
        }

        /// <summary>Windows' Desert, put on for the time of a check.</summary>
        private static void UnderContrast(Action<EmberTheme.ContrastColors> check)
        {
            static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
            var (on, contrast) = (ThemeManager.HighContrastOn, EmberTheme.Contrast);
            var desert = new EmberTheme.ContrastColors(Hex("#FFFAEF"), Hex("#3D3D3D"), Hex("#676767"), Hex("#903909"), Hex("#FFF5E3"), Hex("#202020"));
            try
            {
                ThemeManager.HighContrastOn = () => true;
                EmberTheme.Contrast = () => desert;
                ThemeManager.Apply(0, null);
                check(desert);
            }
            finally
            {
                (ThemeManager.HighContrastOn, EmberTheme.Contrast) = (on, contrast);
                ThemeManager.Apply(2, null);
            }
        }

        private static Color Shown(Brush brush) => ((SolidColorBrush)brush).Color;

        /// <summary>A controller's equalizer in the least window: each band
        /// has all its fields, their resets and the button that removes it,
        /// and the buttons under the bands are all there. At the usual width a
        /// band stands in one line under the columns' names.</summary>
        [Theory]
        [InlineData("en", 636)]
        [InlineData("de", 636)]
        [InlineData("ml", 636)]
        [InlineData("ml", 1176)]
        [InlineData("ar", 636)]
        public void TheEqualizersBands_AreWhole(string language, double width) => Run(language, (app, dispatcher) =>
        {
            var vm = new PadViewModel(0);
            vm.DeviceConfig.AudioEqEnabled = true;
            vm.DeviceConfig.AudioEqBands = EqBandCodec.Encode([new EqBand { FrequencyHz = 105 }, new EqBand { FrequencyHz = 2200 }]);
            vm.RefreshEqBands();
            var page = new PadPage { DataContext = vm };
            var ground = new Border { Child = page, FlowDirection = UiLanguage.Direction(CultureInfo.GetCultureInfo(language)) };
            void Lay()
            {
                ground.Measure(new Size(width, 1200));
                ground.Arrange(new Rect(0, 0, width, 1200));
                PageRenderDump.Settle(dispatcher);
                ground.UpdateLayout();
            }
            Lay();
            vm.SelectedConfigTab = 7;
            Lay();
            var card = (Expander)page.FindName("ParametricEqFoldCard");
            card.Visibility = ((UIElement)page.FindName("TabAudio")).Visibility = Visibility.Visible;
            card.IsExpanded = true;
            Lay();

            var bands = Within<ItemsControl>(card).Single(c => ReferenceEquals(c.ItemsSource, vm.EqBands));
            var inside = new Rect(card.RenderSize);
            double top = double.NegativeInfinity;
            for (int i = 0; i < 2; i++)
            {
                var row = (FrameworkElement)bands.ItemContainerGenerator.ContainerFromIndex(i);
                var parts = Within<Control>(row).Where(c => Shows(c) && c is CheckBox or ComboBox or TextBox or Button && c.TemplatedParent is null or ContentPresenter).ToList();
                Assert.Equal((3, 1, 1), (parts.Count(p => p is TextBox), parts.Count(p => p is ComboBox), parts.Count(p => p is CheckBox)));
                // Five resets and the button that removes the band.
                Assert.Equal(6, parts.Count(p => p is Button));
                Assert.All(parts, p =>
                {
                    var at = At(p, card);
                    Assert.True(at.Width > 10 && inside.Left < at.Left && at.Right < inside.Right - 8, $"{language} at {width}: {p} stands at {at} in {inside}");
                });
                foreach (var (a, b) in parts.SelectMany((a, at) => parts.Skip(at + 1).Select(b => (a, b))))
                {
                    var both = Rect.Intersect(At(a, card), At(b, card));
                    Assert.True(both.IsEmpty || both.Width < 1 || both.Height < 1, $"{language} at {width}: {a} and {b} overlap");
                }
                Assert.True(parts.Min(p => At(p, card).Top) >= top, $"{language} at {width}: the bands overlap");
                top = parts.Max(p => At(p, card).Bottom);
                if (width < 1000 && i == 0)
                {
                    // The second line stands nearer to its own band than to the next one.
                    double q = At(Within<TextBlock>(row).Single(t => Shows(t) && t.Text == Strings.Instance.Pad_Audio_EqCol_Q), card).Top;
                    double next = At(Within<TextBlock>((FrameworkElement)bands.ItemContainerGenerator.ContainerFromIndex(1)).First(t => Shows(t) && t.Text == Strings.Instance.Pad_Audio_EqCol_On), card).Top;
                    Assert.True(next - top > q - parts.Where(p => p is TextBox).Min(p => At(p, card).Bottom), $"{language}: the next band begins {next - top} under the fields");
                }
                if (width > 1000) Assert.Single(parts.Select(p => Math.Round((At(p, card).Top + At(p, card).Bottom) / 2 / 4)).Distinct());
            }

            var s = Strings.Instance;
            foreach (string words in new[] { s.Pad_Audio_EqAdd, s.Pad_Audio_EqImportFile, s.Pad_Audio_EqImport, s.Pad_Audio_EqClear })
            {
                var button = Within<Button>(card).Single(b => b.Content as string == words && Shows(b));
                Assert.True(At(button, card).Right < inside.Right - 8 && At(button, card).Left > inside.Left, $"{language} at {width}: {words} stands at {At(button, card)} in {inside}");
            }

            // Each field's name is there, over its column or over the field, and no two meet.
            foreach (string words in new[] { s.Pad_Audio_EqCol_Freq, s.Pad_Audio_EqCol_Gain, s.Pad_Audio_EqCol_Q })
                Assert.Equal(width > 1000 ? 1 : 2, Within<TextBlock>(card).Count(t => Shows(t) && t.Text == words));
            double Ink(string words)
            {
                var name = Within<TextBlock>(card).First(t => Shows(t) && t.Text == words);
                var text = new TextBlock { Text = words, FontSize = name.FontSize, FontFamily = name.FontFamily, TextWrapping = name.TextWrapping, Padding = name.Padding };
                text.Measure(new Size(name.ActualWidth, 200));
                return name.ActualWidth - (text.DesiredSize.Width - name.Padding.Right);
            }
            Assert.True(Ink(s.Pad_Audio_EqCol_Freq) >= 5, $"{language} at {width}: the names of frequency and gain touch");
            ground.Child = null;
        });

        /// <summary>Whether an element is laid out with nothing around it
        /// collapsed. A tree without a window counts as not visible to
        /// WPF.</summary>
        private static bool Shows(FrameworkElement element)
        {
            for (DependencyObject at = element; at != null; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
                if (at is UIElement { Visibility: not Visibility.Visible }) return false;
            return element.ActualWidth > 0;
        }

        /// <summary>In the program's own first window the labels of a
        /// controller's picture are all there, whole, and clear of the
        /// buttons and of each other. With the labels off the picture is as
        /// high as it was.</summary>
        [Theory]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, true, 562, "en")]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, false, 562, "ml")]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, false, 1102, "en")]
        [InlineData("steam-deck", VirtualControllerType.Extended, true, 562, "ar")]
        [InlineData("steam-deck", VirtualControllerType.Extended, true, 1102, "en")]
        [InlineData("steam-deck", VirtualControllerType.Extended, false, 562, "de")]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, true, 562, "en")]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, false, 562, "ja")]
        [InlineData("switch2-pro-controller", VirtualControllerType.Nintendo, true, 562, "en")]
        [InlineData("switch2-pro-controller", VirtualControllerType.Nintendo, false, 562, "en")]
        public void ThePicturesLabels_AreWholeInALowWindow(string profile, VirtualControllerType type, bool flat, double width, string language)
        {
            FlatPictureRoomTests.WithPicture(profile, flat, width, language, (page, picture, view) =>
            {
                var canvas = (Canvas)view.FindName("AnnotationCanvas");
                var all = canvas.Children.OfType<Border>().Where(b => b.Tag is string).ToList();
                Assert.True(all.Count > 12, $"{all.Count} labels, and the test proves nothing");
                var inside = new Rect(picture.RenderSize);
                var taken = new[] { (FrameworkElement)view.FindName("CornerTools"), (FrameworkElement)page.FindName("ViewModeToggle"), (FrameworkElement)page.FindName("TouchSensors") }
                    .Where(p => p.IsVisible).Select(p => (p.Name, At: At(p, picture))).ToList();
                Assert.True(taken.Count >= 2);
                foreach (var label in all)
                {
                    Assert.True(label.IsVisible, $"{label.Tag} does not show");
                    var at = At(label, picture);
                    Assert.True(inside.Contains(at), $"{label.Tag} at {at} in {inside}");
                    Assert.All(taken, t => Assert.False(t.At.IntersectsWith(at), $"{label.Tag} at {at} meets {t.Name} at {t.At}"));
                    foreach (var other in all.Where(o => !ReferenceEquals(o, label)))
                        Assert.False(at.IntersectsWith(At(other, picture)), $"{label.Tag} at {at} meets {other.Tag} at {At(other, picture)}");
                }

                double with = picture.ActualHeight;
                ((PadViewModel)page.DataContext).AnnotationOverlayEnabled = false;
                view.GetType().GetProperty("AnnotationsEnabled")!.SetValue(view, false);
                page.UpdateLayout();
                // 200 with the line under the picture.
                Assert.InRange(picture.ActualHeight, 198, 200);
                Assert.True(with > 200);
            }, height: 640, labels: true, type: type);
        }

        /// <summary>The height the labels ask for settles at every width.
        /// A control in the exact middle of the picture changed its side
        /// with the rounding of the picture's place. That changed the
        /// length of a column, the picture's height with it, and the
        /// rounding back, and the page never came to rest.</summary>
        [Theory]
        [InlineData("dualsense", VirtualControllerType.PlayStation, true)]
        [InlineData("dualshock-4-v2", VirtualControllerType.PlayStation, true)]
        [InlineData("xbox-series-xs-bt", VirtualControllerType.Xbox, true)]
        [InlineData("dualsense", VirtualControllerType.PlayStation, false)]
        public void ThePicturesHeight_SettlesAtEveryWidth(string profile, VirtualControllerType type, bool flat)
        {
            FlatPictureRoomTests.WithPicture(profile, flat, 740, "en", (page, picture, view) =>
            {
                int changes = 0;
                EventHandler count = (_, _) => changes++;
                view.GetType().GetEvent("LegendHeightChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetAddMethod(true)!.Invoke(view, new object[] { count });
                double beside = page.ActualWidth - picture.ActualWidth;
                var restless = new List<string>();
                for (int width = 740; width <= 780; width++)
                {
                    changes = 0;
                    page.Width = width + beside;
                    page.UpdateLayout();
                    if (changes > 4) restless.Add($"{width}: {changes}");
                }
                Assert.True(restless.Count == 0, $"{restless.Count} of 41 widths: {string.Join(", ", restless)}");
            }, height: 640, labels: true, type: type);
        }

        /// <summary>A picked control's bar counts for more than the labels:
        /// it is in view whole where the picture at its least height leaves
        /// it the room, and where it does not, as in the program's own first
        /// window (a page 668 high), the picture has its least height and
        /// the place where the source is picked is in view. The labels make
        /// do with the height that is left: each one that shows is whole,
        /// clear of the buttons and of the others, and the picked control's
        /// own is among them.</summary>
        [Theory]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, true, 762, 706, "en")]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, false, 562, 706, "en")]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, true, 562, 706, "ml")]
        [InlineData("dualsense-edge", VirtualControllerType.PlayStation, true, 762, 970, "en")]
        [InlineData("steam-deck", VirtualControllerType.Extended, false, 762, 706, "en")]
        [InlineData("steam-deck", VirtualControllerType.Extended, true, 562, 706, "en")]
        [InlineData("steam-deck", VirtualControllerType.Extended, false, 762, 970, "ar")]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, true, 762, 706, "en")]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, false, 562, 706, "en")]
        [InlineData("steam-controller-2", VirtualControllerType.Extended, true, 762, 970, "en")]
        public void APickedControlsBar_IsInViewWithThePictureAndItsLabels(string profile, VirtualControllerType type, bool flat, double width, double height, string language)
        {
            FlatPictureRoomTests.WithPicture(profile, flat, width, language, (page, picture, view) =>
            {
                var slot = (PadViewModel)page.DataContext;
                var canvas = (Canvas)view.FindName("AnnotationCanvas");
                var all = canvas.Children.OfType<Border>().Where(b => b.Tag is string).ToList();
                Assert.True(all.Count > 12, $"{all.Count} labels, and the test proves nothing");
                double unpicked = picture.ActualHeight;
                // The lowest label of a plain button: the last one a column
                // filled from the top would have room for.
                var own = all.Where(l => PadPage.IsPlainOneSource(slot.Mappings.First(m => m.TargetSettingName == (string)l.Tag)))
                    .OrderByDescending(l => At(l, picture).Top).First();

                foreach (var (pick, bar) in new[] { (own, true), (null, false), (own, true) })
                {
                    slot.PickedTarget = (string)pick?.Tag;
                    page.UpdateLayout();
                    PageRenderDump.Settle(page.Dispatcher);
                    page.UpdateLayout();
                    var scroll = (ScrollViewer)page.FindName("ButtonsScroll");
                    var under = (FrameworkElement)page.FindName("PictureBar");
                    Assert.Equal(bar, under.IsVisible);
                    if (!bar)
                    {
                        Assert.Equal(unpicked, picture.ActualHeight);
                        Assert.All(all, l => Assert.True(l.IsVisible, $"{l.Tag} does not come back"));
                        continue;
                    }
                    Assert.Equal(0, scroll.VerticalOffset);
                    var inView = new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight);
                    Assert.True(picture.ActualHeight >= 198, $"the picture is {picture.ActualHeight} high");
                    string where = $"the bar at {At(under, scroll)} in {inView}, the picture {picture.ActualHeight} high";
                    if (height > 706)
                    {
                        Assert.True(inView.Contains(At(under, scroll)), where);
                        Assert.InRange(picture.ActualHeight, 201, unpicked - 1);
                    }
                    else
                    {
                        Assert.InRange(picture.ActualHeight, 198, 200);
                        // In the narrowest window the page's head stands in
                        // more lines, and the bar's own head is what fits. In
                        // the first window the view ends 4 over the foot of the
                        // buttons, which are 36 high.
                        string part = width > 562 ? "OwnInput" : "PickedHead";
                        var place = At(Within<FrameworkElement>(under).First(p => p.Name == part), scroll);
                        Assert.True(place.Top + 30 <= inView.Height, $"{part} at {place}, {where}");
                    }

                    var shown = all.Where(l => l.IsVisible).ToList();
                    Assert.Contains(own, shown);
                    Assert.True(shown.Count >= 8, $"{shown.Count} labels show");
                    var inside = new Rect(picture.RenderSize);
                    var taken = new[] { (FrameworkElement)view.FindName("CornerTools"), (FrameworkElement)page.FindName("ViewModeToggle"), (FrameworkElement)page.FindName("TouchSensors") }
                        .Where(p => p.IsVisible).Select(p => (p.Name, At: At(p, picture))).ToList();
                    foreach (var label in shown)
                    {
                        var at = At(label, picture);
                        Assert.True(inside.Contains(at), $"{label.Tag} at {at} in {inside}");
                        Assert.All(taken, t => Assert.False(t.At.IntersectsWith(at), $"{label.Tag} at {at} meets {t.Name} at {t.At}"));
                        Assert.All(shown.Where(o => !ReferenceEquals(o, label)), o => Assert.False(at.IntersectsWith(At(o, picture)), $"{label.Tag} at {at} meets {o.Tag} at {At(o, picture)}"));
                        var text = (TextBlock)label.Child;
                        Assert.True(text.ActualHeight >= text.DesiredSize.Height - 0.01 && label.ActualHeight - 2 >= text.ActualHeight, $"{label.Tag}: {text.ActualHeight} of text in {label.ActualHeight}");
                    }
                }
            }, height: height, labels: true, type: type);
        }

        /// <summary>Under a contrast theme a menu's item that is off has
        /// Windows' gray text and its line the window's text, the item under
        /// the pointer keeps its words readable, and none of it stays when
        /// the contrast theme goes.</summary>
        [Fact]
        public void AMenuUnderAContrastTheme_HasWindowsColors() => Run("en", (app, dispatcher) =>
        {
            (Color Off, Color Line) Menu()
            {
                var off = new MenuItem { Header = "Rename", IsEnabled = false };
                var line = new Separator();
                var menu = new ContextMenu();
                foreach (var item in new object[] { new MenuItem { Header = "New" }, line, off }) menu.Items.Add(item);
                menu.BeginInit();
                menu.EndInit();
                menu.ApplyTemplate();
                menu.Measure(new Size(400, 400));
                menu.Arrange(new Rect(menu.DesiredSize));
                PageRenderDump.Settle(dispatcher);
                // An item that is off colors its parts, not itself.
                var words = Within<ContentPresenter>(off).First(p => p.Name == "Header");
                return (Shown(System.Windows.Documents.TextElement.GetForeground(words)), Shown(line.BorderBrush));
            }
            var before = Menu();
            UnderContrast(c =>
            {
                var (off, line) = Menu();
                Assert.Equal((c.GrayText, c.WindowText), (off, line));
                foreach (string key in new[] { "MenuBarItemBackgroundSelected", "MenuBarItemBackgroundPressed" })
                {
                    var wash = Shown((Brush)app.FindResource(key));
                    byte Mix(byte a, byte b) => (byte)((a * wash.A + b * (255 - wash.A)) / 255);
                    var ground = Color.FromRgb(Mix(wash.R, c.Window.R), Mix(wash.G, c.Window.G), Mix(wash.B, c.Window.B));
                    Assert.NotEqual(c.Window, ground);
                    Assert.True(ThemeColor.Contrast(c.WindowText, ground) >= 4.5, key + " is " + wash);
                }
                Assert.Equal(c.WindowText, Shown((Brush)app.FindResource("MenuBarItemTextForegroundPressed")));
            });
            Assert.Equal(before, Menu());
        });

        private static void WithStrip(Dispatcher dispatcher, FlowDirection direction, Action<PadViewModel, TouchSensorStrip, Func<string, Border>> check)
        {
            var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Extended };
            typeof(PadViewModel).GetField("_profileId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, "steam-controller-2");
            var strip = new TouchSensorStrip { DataContext = vm };
            var window = new Window
            {
                Content = strip, Width = 900, Height = 200, ShowActivated = false, ShowInTaskbar = false, FlowDirection = direction,
                Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
            };
            window.Show();
            try
            {
                PageRenderDump.Settle(dispatcher);
                check(vm, strip, role => Within<Border>(strip).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "TouchSensor_" + role));
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>The sensors stand as they do on the controller, the left
        /// ones at the left, in a right-to-left language too. Their words
        /// keep the language's direction.</summary>
        [Theory]
        [InlineData("en", FlowDirection.LeftToRight)]
        [InlineData("ar", FlowDirection.RightToLeft)]
        public void TheTouchSensors_StandAsOnTheController(string language, FlowDirection direction) => Run(language, (_, dispatcher) =>
            WithStrip(dispatcher, direction, (vm, strip, capsule) =>
            {
                double[] x = [.. TouchSensorStrip.Roles.Select(role =>
                {
                    var at = capsule(role);
                    return at.PointToScreen(new Point(at.ActualWidth / 2, 0)).X;
                })];
                Assert.Equal(x.Order(), x);
                Assert.Equal(direction, ((TextBlock)capsule("LeftStickTouch").Child).FlowDirection);
            }));

        /// <summary>A lit sensor's words read on its fill in every look.
        /// Under a contrast theme the fill is the highlight and the words
        /// are the highlight's.</summary>
        [Fact]
        public void ALitTouchSensor_CanBeRead() => Run("en", (_, dispatcher) =>
            WithStrip(dispatcher, FlowDirection.LeftToRight, (vm, strip, capsule) =>
            {
                (Color Fill, Color Ink) Look(string role)
                {
                    PageRenderDump.Settle(dispatcher);
                    return (Shown(capsule(role).Background), Shown(((TextBlock)capsule(role).Child).Foreground));
                }
                vm.LeftStickTouch = true;
                try
                {
                    foreach (var (index, id) in new[] { (2, (string)null), (1, null), (2, "Starter:sonic-blue-blur"), (2, "Starter:rings-map-of-middle-earth") })
                    {
                        ThemeManager.Apply(index, id);
                        var (fill, ink) = Look("LeftStickTouch");
                        Assert.Equal(ThemeLook.Accent, fill);
                        Assert.True(ThemeColor.Contrast(ink, fill) >= 4.5, $"{index} {id}: {ink} on {fill}");
                        var rest = Look("RightStickTouch");
                        Assert.NotEqual(rest.Ink, ink);
                    }
                    UnderContrast(c =>
                    {
                        Assert.Equal((c.Highlight, c.HighlightText), Look("LeftStickTouch"));
                        Assert.Equal(c.WindowText, Look("RightStickTouch").Ink);
                    });
                    vm.LeftStickTouch = false;
                    Assert.Equal(Look("RightStickTouch"), Look("LeftStickTouch"));
                }
                finally
                {
                    ThemeManager.Apply(2, null);
                }
            }));

        /// <summary>The words that stand in a color's empty box fit it in
        /// every language, in the face the language has.</summary>
        [Fact]
        public void AColorsEmptyBox_ShowsAllItsWords() => Run("en", (app, dispatcher) =>
        {
            var dialog = new ColorwayBuilderDialog("SteamDeck", null, null) { AskLeave = () => true };
            double width = dialog.ColorRows.Children.OfType<FrameworkElement>().SelectMany(Boxes).First().Width;
            static IEnumerable<Wpf.Ui.Controls.TextBox> Boxes(DependencyObject root) =>
                LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(c => c is Wpf.Ui.Controls.TextBox box ? [box] : Boxes(c));
            var wanted = new List<(double Width, string Tag)>();
            foreach (var language in LanguageCatalog.All)
            {
                var culture = CultureInfo.GetCultureInfo(language.Tag);
                Strings.ChangeCulture(culture);
                UiLanguage.ApplyFaces(app.Resources, culture);
                var box = new Wpf.Ui.Controls.TextBox { Style = (Style)dialog.FindResource("DialogTextBox"), PlaceholderText = Strings.Instance.ColorwayBuilder_AsIs };
                var ground = new Border { Child = box, Language = UiLanguage.Declared(culture) };
                ground.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "BodyFontFamily");
                ground.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                wanted.Add((box.DesiredSize.Width, language.Tag));
            }
            UiLanguage.ApplyFaces(app.Resources, CultureInfo.GetCultureInfo("en"));
            var most = wanted.Max();
            Assert.True(wanted.Count > 100 && wanted.Min().Width > 40 && most.Width - wanted.Min().Width > 20, "the boxes were not measured");
            Assert.True(most.Width <= width, $"the widest words take {most.Width} in {most.Tag} and the box has {width}. "
                + string.Join(", ", wanted.OrderDescending().Take(8)));
        });

        /// <summary>On Home a long state word leaves a card its title: the
        /// number is always whole, the state's pill gives way first and has
        /// its word as its hover text then, and the name gives way after
        /// it.</summary>
        [Theory]
        [InlineData("SlotCardDetailed", 540, false, "ml", true)]
        [InlineData("SlotCardDetailed", 430, false, "ml", true)]
        [InlineData("SlotCardDetailed", 220, true, "ml", true)]
        [InlineData("SlotCardDetailed", 540, false, "en", false)]
        [InlineData("SlotCardDetailed", 430, false, "en", false)]
        [InlineData("SlotCardDetailed", 540, false, "de", false)]
        [InlineData("SlotCardCompact", 150, true, "ml", false)]
        public void AHomeCard_KeepsItsNumber(string template, double width, bool nameGives, string language, bool pillGives) => Run(language, (app, dispatcher) =>
        {
            var dash = new DashboardViewModel { RemoteLink = new SettingsViewModel() };
            var slot = new SlotSummary(0) { OutputType = VirtualControllerType.PlayStation, PresetName = "DualSense (PS5): Full", TypeInstanceLabel = "1", SlotNumber = 1, EngineStopped = false };
            slot.MappedDeviceCount = 1;
            Assert.Equal(Strings.Instance.Main_AwaitingDevices, slot.StateWord);
            var page = new HomePage { DataContext = dash };
            var list = (ItemsControl)page.FindName("SlotsItemsControl");
            var card = new ContentPresenter { Content = slot, ContentTemplate = (DataTemplate)list.Resources[template], DataContext = slot };
            // The card takes its brushes and styles where it stands on the page.
            page.Content = card;
            var ground = new Border { Child = page };
            for (int i = 0; i < 2; i++)
            {
                ground.Measure(new Size(width, 400));
                ground.Arrange(new Rect(0, 0, width, 400));
                PageRenderDump.Settle(dispatcher);
            }
            FrameworkElement Id(string id) => Within<FrameworkElement>(card).Single(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);
            var name = (TextBlock)Id("Dash_SlotTitle");
            var number = Within<TextBlock>(card).Single(t => t.Text == "#1");
            var pill = Id("Dash_SlotPower");
            var (n, p) = (At(number, card), At(pill, card));
            Assert.True(n.Width > 5 && n.Right <= p.Left, $"{width}: the number stands at {n} and the pill at {p}");
            Assert.True(At(name, card).Right <= n.Left + 1, $"{width}: the name at {At(name, card)} meets the number at {n}");
            Assert.True(p.Right <= width, $"{width}: the pill ends at {p.Right}");
            var whole = new TextBlock { Text = name.Text, FontFamily = name.FontFamily, FontSize = name.FontSize, FontWeight = name.FontWeight };
            whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(nameGives, name.ActualWidth < whole.DesiredSize.Width - 1);
            if (template != "SlotCardDetailed") return;
            var word = Within<TextBlock>(pill).Single();
            Assert.Equal((slot.StateWord, slot.StateWord), (word.Text, word.ToolTip));
            // A word with its room has no ellipsis, whatever the rounding of the layout leaves it.
            Assert.Equal(pillGives ? TextTrimming.CharacterEllipsis : TextTrimming.None, word.TextTrimming);
            var full = new TextBlock { Text = word.Text, FontFamily = word.FontFamily, FontSize = word.FontSize, FontWeight = word.FontWeight };
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            bool squeezed = word.ActualWidth < full.DesiredSize.Width - 1;
            // The word is the hover text while it is cut. Else the pill says what a click does.
            Assert.True(squeezed == ToolTipService.GetIsEnabled(word), $"{width}: the word has {word.ActualWidth} of {full.DesiredSize.Width} in a pill of {p}, and its hover text is {(squeezed ? "off" : "on")}");
            Assert.Equal(pillGives, squeezed);
            ground.Child = null;
        });
    }
}
