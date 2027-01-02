using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Controls;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Models3D;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using PadForge.Views;
using PadForge.Views.Controls;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The colorway list beside a controller's picture with its menu, and
    /// the colorway builder. They share the one WPF application of a test
    /// run with the theme tests.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ColorwayInterfaceTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMinutes(4);

        private static Strings S => Strings.Instance;

        private static void Pump(Dispatcher dispatcher) => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        /// <summary>Runs the window's thread until something is so.</summary>
        private static void Until(Dispatcher dispatcher, Func<bool> so, string what, int seconds = 60)
        {
            var frame = new DispatcherFrame();
            var end = DateTime.UtcNow.AddSeconds(seconds);
            var look = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background,
                (_, _) => { if (so() || DateTime.UtcNow > end) frame.Continue = false; }, dispatcher);
            look.Start();
            if (!so()) Dispatcher.PushFrame(frame);
            look.Stop();
            Assert.True(so(), what);
        }

        private static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is not DependencyObject at) continue;
                if (at is T hit) yield return hit;
                foreach (var deeper in Below<T>(at)) yield return deeper;
            }
        }

        private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

        private static T Named<T>(DependencyObject root, string name) where T : FrameworkElement
            => Below<T>(root).Single(e => AutomationProperties.GetName(e) == name);

        private static void ResetOf(DependencyObject root, string id)
            => Click(Below<SettingResetButton>(root).Single(b => AutomationProperties.GetAutomationId(b) == id));

        private static void With(Action<string, Dispatcher> body, string timedOut) => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            string folder = ColorwayTests.TempFolder();
            var before = UserShells.SaveRegistry();
            UserShells.LoadRegistry(null);
            try { body(folder, dispatcher); }
            finally
            {
                UserShells.LoadRegistry(before);
                ColorwayTests.Drop(folder);
            }
        }, Limit, timedOut);

        // ─────────────────────────────────────────────
        //  The menu beside the picker
        // ─────────────────────────────────────────────

        /// <summary>A picker and its menu for one slot.</summary>
        private sealed class Bench
        {
            internal readonly PadViewModel Pad = new(0);
            internal readonly ColorwayMenu Menu = new();
            internal readonly ComboBox Picker = new();
            internal readonly TextBlock Note = new();
            internal readonly List<string> Said = new();
            private readonly string _family;

            internal Bench(string family)
            {
                _family = family;
                Menu.Attach(Picker, Note, new Border(), () => Pad);
                Menu.Tell = Said.Add;
                List();
            }

            internal void List() => Menu.Show(_family, ColorwayChoices.For(_family), Pad.GetModelAppearance(_family));
            internal ColorwayChoice Picked => (ColorwayChoice)Picker.SelectedItem;
            internal MenuItem Item(string name) => (MenuItem)Menu.FindName(name);
            internal void Add(params string[] files) => Menu.Add(files, Menu.Family, Pad);

            /// <summary>What the menu offers once it is open, however it was
            /// opened.</summary>
            internal (bool Edit, bool Rename, bool SaveCopy, bool Remove) Opened()
            {
                var menu = (ContextMenu)Menu.FindName("Menu");
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                return (Item("EditItem").IsEnabled, Item("RenameItem").IsEnabled, Item("SaveCopyItem").IsEnabled, Item("RemoveItem").IsEnabled);
            }
        }

        [Fact]
        public void TheMenuOffersWhatThePickedColorwayAllows()
        {
            With((folder, dispatcher) =>
            {
                string broken = Path.Combine(folder, "broken.pfshell");
                File.WriteAllText(broken, "not a colorway");
                UserShells.LoadRegistry(new[] { new UserShells.Entry("Broken", "XboxSeries", broken) });
                string mine = UserShells.Register(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")), out _).Id;
                var bench = new Bench("XboxSeries");
                Assert.Equal(Visibility.Visible, bench.Menu.Visibility);
                Assert.Equal((false, false, false, false), bench.Opened());

                bench.Pad.SetModelAppearance("XboxSeries", mine);
                bench.List();
                Assert.Equal("Mine", bench.Picked.Name);
                Assert.Equal((true, true, true, true), bench.Opened());
                Assert.Equal(Visibility.Collapsed, bench.Note.Visibility);
                // Its maker and what its maker wrote about it, and where a
                // file is that cannot be shown.
                Assert.Equal("Somebody" + Environment.NewLine + "Painted for the club's tenth year.", bench.Picked.Tip);
                Assert.Equal(broken, bench.Menu.Choices.Single(c => c.Name == "Broken").Tip);
                // One of PadForge's tells its story.
                Assert.Equal(Strings.Get("ColorwayStory_XboxSeries_StormBreaker"), bench.Menu.Choices.Single(c => c.Id == "StormBreaker").Tip);

                bench.Pad.SetModelAppearance("XboxSeries", ShellCatalog.FilePrefix + broken);
                bench.List();
                Assert.Equal("Broken", bench.Picked.Name);
                Assert.Equal((false, false, false, true), bench.Opened());
                Assert.Equal(Visibility.Visible, bench.Note.Visibility);
                Assert.Contains("Broken", bench.Note.Text);
                Assert.Contains(S.Colorway_NotAColorway, bench.Note.Text);
            }, "the colorway menu test timed out");
        }

        [Fact]
        public void PickingALineIsTheSlotsColorway()
        {
            With((_, _) =>
            {
                var bench = new Bench("XboxSeries");
                bench.Picker.SelectedItem = bench.Menu.Choices.Single(c => c.Id == "PulseRed");
                Assert.Equal("PulseRed", bench.Pad.GetModelAppearance("XboxSeries"));
                // Listing again picks the same line and writes nothing.
                bench.Pad.SetModelAppearance("XboxSeries", "ShockBlue");
                bench.List();
                Assert.Equal("ShockBlue", bench.Picked.Id);
                Assert.Equal("ShockBlue", bench.Pad.GetModelAppearance("XboxSeries"));
                // Typing on the closed picker goes to a word of the name.
                bench.Menu.Type("f");
                bench.Menu.Type("e");
                bench.Menu.Type("t");
                Assert.Equal("BobaFett", bench.Pad.GetModelAppearance("XboxSeries"));
            }, "the colorway picking test timed out");
        }

        [Fact]
        public void AnAddedFileIsPickedOnItsControllerAndListedOnAnother()
        {
            With((folder, dispatcher) =>
            {
                string mine = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                string sony = ColorwayTests.Write(folder, "sony.pfshell", ColorwayTests.Mine("For Sony", "DualSense"));
                string broken = Path.Combine(folder, "broken.pfshell");
                File.WriteAllText(broken, "not a colorway");
                var bench = new Bench("XboxSeries");

                bench.Add(mine);
                Assert.Empty(bench.Said);
                Assert.Equal(ShellCatalog.FilePrefix + mine, bench.Pad.GetModelAppearance("XboxSeries"));

                bench.Add(sony);
                Assert.Equal(string.Format(S.Colorway_OtherController_Format, "For Sony", "DualSense"), Assert.Single(bench.Said));
                Assert.Equal(ShellCatalog.FilePrefix + mine, bench.Pad.GetModelAppearance("XboxSeries"));
                Assert.Contains(ColorwayChoices.For("DualSense"), c => c.Name == "For Sony");

                bench.Said.Clear();
                bench.Add(broken, Path.Combine(folder, "gone.pfshell"));
                string said = Assert.Single(bench.Said);
                Assert.Contains("broken.pfshell. " + S.Colorway_AddFailed, said);
                Assert.Contains("gone.pfshell. " + S.Settings_ThemeAddMissing, said);
                Assert.Equal(2, UserShells.Files.Count);
            }, "the colorway adding test timed out");
        }

        /// <summary>A profile can change while a dialog is open, and the
        /// view then shows another controller. What the dialog brings is for
        /// the one it was opened for.</summary>
        [Fact]
        public void AnAddedFileGoesToTheControllerItWasAskedFor()
        {
            With((folder, _) =>
            {
                var bench = new Bench("XboxSeries");
                var (family, slot) = (bench.Menu.Family, bench.Pad);
                bench.Menu.Show("DualSense", ColorwayChoices.For("DualSense"), null);
                string mine = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                bench.Menu.Add(new[] { mine }, family, slot);
                Assert.Empty(bench.Said);
                Assert.Equal(UserShells.Files.Single().Id, bench.Pad.GetModelAppearance("XboxSeries"));
                Assert.Null(bench.Pad.GetModelAppearance("DualSense"));
            }, "the asked controller test timed out");
        }

        [Fact]
        public void RemoveTakesTheFileOffTheListAndTheSlotBackToItsOwnLook()
        {
            With((folder, dispatcher) =>
            {
                string mine = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                var bench = new Bench("XboxSeries");
                bench.Add(mine);
                bench.List();
                bench.Menu.Remove(bench.Picked);
                bench.List();
                Assert.Empty(UserShells.Files);
                Assert.True(File.Exists(mine));
                Assert.Null(bench.Pad.GetModelAppearance("XboxSeries"));
                Assert.Equal(ControllerModelBase.FirstAppearance("XboxSeries").Id, bench.Picked.Id);
                // PadForge's own colorways cannot be removed.
                bench.Menu.Remove(bench.Picked);
                Assert.Equal(ControllerModelBase.FirstAppearance("XboxSeries").Id, bench.Picked.Id);
            }, "the colorway removal test timed out");
        }

        /// <summary>Delete takes one of the user's files off the list, as
        /// it does in the theme gallery, and nothing of PadForge's.</summary>
        [Fact]
        public void DeleteTakesAFileOffTheList()
        {
            With((folder, _) =>
            {
                var bench = new Bench("XboxSeries");
                bench.Add(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")));
                bench.List();
                using var source = new HwndSource(new HwndSourceParameters { Width = 1, Height = 1, WindowStyle = 0 });
                bool Press(Key key)
                {
                    var pressed = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    bench.Picker.RaiseEvent(pressed);
                    return pressed.Handled;
                }
                Assert.False(Press(Key.Back));
                Assert.Single(UserShells.Files);
                Assert.True(Press(Key.Delete));
                Assert.Empty(UserShells.Files);
                bench.List();
                Assert.False(Press(Key.Delete));
                Assert.Equal(ControllerModelBase.FirstAppearance("XboxSeries").Id, bench.Picked.Id);
                // An open list closes first, or the keyboard's place would
                // go with the line.
                Assert.Contains("_picker.IsDropDownOpen = false;\n            Remove(line);",
                    ExtrasPageTests.RepoText("PadForge.App", "Views", "Controls", "ColorwayMenu.xaml.cs").Replace("\r\n", "\n"));
            }, "the Delete key test timed out");
        }

        /// <summary>The builder writes a file and lists it at once. The
        /// folder's watcher hears of the write too, and nobody is told a
        /// second time. A later change by another program tells
        /// again.</summary>
        [Fact]
        public void ASavedColorwayTellsTheListOnce()
        {
            With((folder, dispatcher) =>
            {
                int told = 0;
                void Told(object sender, EventArgs e) => Interlocked.Increment(ref told);
                string path = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                UserShells.Register(path, out _);
                ShellCatalog.Changed += Told;
                try
                {
                    ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine, second"));
                    UserShells.Register(path, out _);
                    Thread.Sleep(900);
                    Assert.Equal(1, told);
                    ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine, third"));
                    Until(dispatcher, () => UserShells.Files.Single().Name == "Mine, third", "the change did not show");
                    Assert.Equal(2, told);
                }
                finally { ShellCatalog.Changed -= Told; }
            }, "the single notice test timed out");
        }

        [Fact]
        public void ACopyIsTheUsersFileOrPadForgesShell()
        {
            With((folder, dispatcher) =>
            {
                string id = UserShells.Register(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")), out _).Id;
                var copy = ShellFile.Parse(ColorwayMenu.CopyOf("XboxSeries", id));
                Assert.Equal(("Mine", ShellFault.None), (copy.Name, copy.Fault));
                Assert.Equal(ColorwayTests.Red, copy.Colors["shell"]);
                Assert.Null(ColorwayMenu.CopyOf("XboxSeries", "Carbon"));
                foreach (string family in ShellRegions.Families)
                    foreach (var shell in ShellCatalog.List(family))
                        Assert.Equal((shell.Name, ShellFault.None), (ShellFile.Parse(ColorwayMenu.CopyOf(family, shell.Id)) is var read ? read.Name : null, read.Fault));
            }, "the colorway copy test timed out");
        }

        /// <summary>The pictures are made one after another off the window's
        /// thread, kept, and made again only for a file that changed.</summary>
        [Fact]
        public void TheListsPicturesAreMadeOnceAndAgainForAChangedFile()
        {
            With((folder, dispatcher) =>
            {
                var draw = ColorwayPictures.Draw;
                var made = new List<string>();
                int thread = Environment.CurrentManagedThreadId, atOnce = 0;
                try
                {
                    ColorwayPictures.Forget();
                    ColorwayPictures.Draw = (_, id) =>
                    {
                        Assert.Equal(1, Interlocked.Increment(ref atOnce));
                        Assert.NotEqual(thread, Environment.CurrentManagedThreadId);
                        lock (made) made.Add(id);
                        Interlocked.Decrement(ref atOnce);
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    string path = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                    string id = UserShells.Register(path, out _).Id;
                    var list = ColorwayChoices.For("DS4").Concat(ColorwayChoices.For("XboxSeries").Where(c => c.IsFile)).ToList();
                    var xbox = list.Where(c => c.IsFile).ToList();
                    var sony = list.Where(c => !c.IsFile).ToList();
                    ColorwayPictures.Fill("DS4", sony, () => 0, dispatcher, CancellationToken.None);
                    ColorwayPictures.Fill("XboxSeries", xbox, () => 0, dispatcher, CancellationToken.None);
                    Until(dispatcher, () => list.All(c => c.Picture != null), "the pictures did not come");
                    Assert.Equal(list.Count, made.Count);
                    Assert.All(list, c => Assert.True(((BitmapSource)c.Picture).IsFrozen));

                    var again = ColorwayChoices.For("DS4");
                    ColorwayPictures.Fill("DS4", again, () => 0, dispatcher, CancellationToken.None);
                    Assert.All(again, c => Assert.NotNull(c.Picture));
                    Assert.Equal(list.Count, made.Count);

                    UserShells.Register(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine, second")), out _);
                    var second = ColorwayChoices.For("XboxSeries").Where(c => c.IsFile).ToList();
                    ColorwayPictures.Fill("XboxSeries", second, () => 0, dispatcher, CancellationToken.None);
                    Until(dispatcher, () => second.All(c => c.Picture != null), "the changed file's picture did not come");
                    Assert.Equal(2, made.Count(m => m == id));
                }
                finally
                {
                    ColorwayPictures.Draw = draw;
                    ColorwayPictures.Forget();
                }
            }, "the colorway pictures test timed out");
        }

        /// <summary>The picture of a user's file is kept as long as the file
        /// does not change, and holds nothing of it. A file can bring 24 MB of
        /// pictures, which leave memory with it when it is removed. Its
        /// picture goes when the next list is filled.</summary>
        [Fact]
        public void AListsPictureDoesNotHoldTheFileItWasMadeOf()
        {
            With((folder, dispatcher) =>
            {
                var draw = ColorwayPictures.Draw;
                int drawn = 0;
                try
                {
                    ColorwayPictures.Forget();
                    ColorwayPictures.Draw = (_, _) =>
                    {
                        Interlocked.Increment(ref drawn);
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    var file = Removed(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")), dispatcher);
                    Assert.Equal(1, drawn);
                    Until(dispatcher, () =>
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        return !file.IsAlive;
                    }, "the removed file is still in memory", 15);

                    var made = (System.Collections.IDictionary)typeof(ColorwayPictures)
                        .GetField("s_made", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
                    Assert.Single(made.Keys);
                    ColorwayPictures.Fill("XboxSeries", Array.Empty<ColorwayChoice>(), () => 0, dispatcher, CancellationToken.None);
                    Assert.Empty(made.Keys);
                }
                finally
                {
                    ColorwayPictures.Draw = draw;
                    ColorwayPictures.Forget();
                }
            }, "the removed file's picture test timed out");

            // Lists a file, opens the list twice and takes the file off it.
            [MethodImpl(MethodImplOptions.NoInlining)]
            static WeakReference Removed(string path, Dispatcher dispatcher)
            {
                var shell = UserShells.Register(path, out _);
                for (int opened = 0; opened < 2; opened++)
                {
                    var lines = ColorwayChoices.For("XboxSeries").Where(c => c.IsFile).ToList();
                    ColorwayPictures.Fill("XboxSeries", lines, () => 0, dispatcher, CancellationToken.None);
                    Until(dispatcher, () => Assert.Single(lines).Picture != null, "the picture did not come");
                }
                UserShells.Unregister(shell.Id);
                return new WeakReference(shell);
            }
        }

        /// <summary>The pictures in a view's list show what that view draws:
        /// the 2D view's its art, and the 3D view's its model. A colorway has
        /// one of each, also where the model and the art have one
        /// name.</summary>
        [Theory]
        [InlineData("DualSense")]
        [InlineData("XBOXONE")]
        [InlineData("XBOXSERIES")]
        [InlineData("DUALSENSEEDGE")]
        public void TheListsPicturesShowWhatTheViewBesideItDraws(string folder)
        {
            With((_, dispatcher) =>
            {
                var (draw, drawFlat) = (ColorwayPictures.Draw, ColorwayPictures.DrawFlat);
                var drawn = new List<(string What, string Id)>();
                Func<string, string, BitmapSource> Drawing(string kind) => (what, id) =>
                {
                    lock (drawn) drawn.Add((kind + what, id));
                    return ShellPictures.Read(ColorwayTests.Picture());
                };
                try
                {
                    ColorwayPictures.Forget();
                    (ColorwayPictures.Draw, ColorwayPictures.DrawFlat) = (Drawing("the model of "), Drawing("the art of "));
                    string family = ColorwayChoices.FamilyOf(folder);
                    void Shows(List<ColorwayChoice> list, string art, string what)
                    {
                        for (int opened = 0; opened < 2; opened++)
                        {
                            ColorwayPictures.Fill(family, list, () => 0, dispatcher, CancellationToken.None, art);
                            Until(dispatcher, () => list.All(c => c.Picture != null), "the pictures did not come");
                        }
                        Assert.Equal(list.Select(c => (what, c.Id)).OrderBy(d => d.Id, StringComparer.Ordinal), drawn.OrderBy(d => d.Id, StringComparer.Ordinal));
                        drawn.Clear();
                    }
                    Shows(ColorwayChoices.For2D(family, folder), folder, "the art of " + folder);
                    Shows(ColorwayChoices.For(family), null, "the model of " + family);
                }
                finally
                {
                    (ColorwayPictures.Draw, ColorwayPictures.DrawFlat) = (draw, drawFlat);
                    ColorwayPictures.Forget();
                }
            }, "the lists' pictures test timed out");
        }

        /// <summary>A small picture of the art shows the whole controller in
        /// the room it has, and each colorway in its own colors. Its edges
        /// are soft: the art is made larger and then shrunk.</summary>
        [Fact]
        public void ASmallPictureOfTheArtShowsTheWholeControllerInItsColorway()
        {
            With((folder, _) =>
            {
                string red = FlatFile(folder, "Red", Colors.Red);
                byte[] Made(string art, string id, out int width, out int height)
                {
                    var picture = SmallArt.Of(art, id, 120, 80);
                    Assert.Equal((true, PixelFormats.Pbgra32), (picture.IsFrozen, picture.Format));
                    (width, height) = (picture.PixelWidth, picture.PixelHeight);
                    Assert.True(Math.Abs(width - 120) <= 1 && height <= 80 || Math.Abs(height - 80) <= 1 && width <= 120, $"{art} is {width} by {height}");
                    var pixels = new byte[width * 4 * height];
                    picture.CopyPixels(pixels, width * 4, 0);
                    // The controller goes from edge to edge.
                    var at = StagePictures.Drawn(pixels, width, height);
                    Assert.True(at.X <= 1 && at.Y <= 1 && at.X + at.Width >= width - 1 && at.Y + at.Height >= height - 1, $"{art} lies at {at} in {width} by {height}");
                    return pixels;
                }
                byte[] plain = Made(FlatFolder, null, out int across, out int down), dyed = Made(FlatFolder, red, out int acrossToo, out int downToo);
                Assert.Equal((across, down), (acrossToo, downToo));
                int Reds(byte[] pixels) => Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 2] > 160 && pixels[i * 4] < 90);
                Assert.True(Reds(plain) == 0 && Reds(dyed) > dyed.Length / 4 / 4, $"{Reds(dyed)} of {dyed.Length / 4} pixels are red, and {Reds(plain)} of the plain one");
                int Soft(byte[] pixels) => Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] is > 20 and < 235);
                Assert.True(Soft(dyed) > across, $"the outline has {Soft(dyed)} soft pixels");
                // Every controller's art has one.
                Assert.All(ColorwayTests.Folders, art => Made(art, null, out int _, out int _));
            }, "the small art test timed out");
        }

        /// <summary>A picker that can say it was opened or closed without
        /// showing its list on the screen.</summary>
        private sealed class QuietPicker : ComboBox
        {
            internal void Opened() => OnDropDownOpened(EventArgs.Empty);
            internal void Closed() => OnDropDownClosed(EventArgs.Empty);
        }

        /// <summary>A controller can have more than a hundred colorways,
        /// whose pictures take a while. Those the user looks at come first:
        /// around the picked line when the list opens, and where it is
        /// scrolled to after that. A closed list makes no more.</summary>
        [Fact]
        public void ALongListsPicturesComeFirstWhereTheUserLooks()
        {
            With((folder, dispatcher) =>
            {
                var draw = ColorwayPictures.Draw;
                var asked = new List<string>();
                using var go = new SemaphoreSlim(0);
                try
                {
                    ColorwayPictures.Forget();
                    ColorwayPictures.Draw = (_, id) =>
                    {
                        lock (asked) asked.Add(id);
                        go.Wait(TimeSpan.FromSeconds(60));
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    var mine = Enumerable.Range(0, 60).Select(i => UserShells.Register(
                        ColorwayTests.Write(folder, $"{i}.pfshell", ColorwayTests.Mine($"Number {i:00}")), out _).Id).ToList();
                    var pad = new PadViewModel(0);
                    pad.SetModelAppearance("XboxSeries", mine[30]);
                    var picker = new QuietPicker { Style = (Style)Application.Current.FindResource(typeof(ComboBox)) };
                    var menu = new ColorwayMenu();
                    menu.Attach(picker, new TextBlock(), new Border(), () => pad);
                    menu.Show("XboxSeries", ColorwayChoices.For("XboxSeries"), mine[30]);
                    picker.ApplyTemplate();
                    var list = (FrameworkElement)((Popup)picker.Template.FindName("Popup", picker)).Child;
                    list.Measure(new Size(400, 460));
                    list.Arrange(new Rect(0, 0, 400, 460));
                    list.UpdateLayout();
                    var scroller = Below<ScrollViewer>(list).Single();
                    Assert.True(scroller.ScrollableHeight > 1000, "the list is not long enough");

                    int count = menu.Choices.Count;
                    int Asked(int number)
                    {
                        Until(dispatcher, () => { lock (asked) return asked.Count >= number; }, "picture " + number + " was not asked for");
                        lock (asked) return menu.Choices.ToList().FindIndex(c => c.Id == asked[number - 1]);
                    }
                    picker.Opened();
                    int picked = menu.Choices.ToList().FindIndex(c => c.Id == mine[30]);
                    Assert.Equal(picked, Asked(1));
                    go.Release();
                    Assert.Equal(1, Math.Abs(Asked(2) - picked));

                    scroller.ScrollToEnd();
                    list.UpdateLayout();
                    go.Release();
                    Assert.InRange(Asked(3), count - 9, count - 1);
                    scroller.ScrollToHome();
                    list.UpdateLayout();
                    go.Release();
                    Assert.InRange(Asked(4), 0, 8);

                    picker.Closed();
                    go.Release(count);
                    Thread.Sleep(300);
                    Assert.Equal(4, asked.Count);
                }
                finally
                {
                    go.Release(200);
                    ColorwayPictures.Draw = draw;
                    ColorwayPictures.Forget();
                }
            }, "the long list's test timed out");
        }

        /// <summary>The pictures of a long list take some hundred megabytes
        /// to make. They go back to Windows once when the list has closed and
        /// its last picture is done, and never while a list is
        /// open.</summary>
        [Fact]
        public void AListGivesItsMemoryBackOnceWhenItCloses()
        {
            With((folder, dispatcher) =>
            {
                var (draw, collect) = (ColorwayPictures.Draw, ColorwayPictures.Collect);
                int drawn = 0, given = 0;
                using var go = new SemaphoreSlim(0);
                try
                {
                    ColorwayPictures.Forget();
                    ColorwayPictures.Collect = () => Interlocked.Increment(ref given);
                    ColorwayPictures.Draw = (_, _) =>
                    {
                        Interlocked.Increment(ref drawn);
                        go.Wait(TimeSpan.FromSeconds(60));
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    var picker = new QuietPicker { Style = (Style)Application.Current.FindResource(typeof(ComboBox)) };
                    var menu = new ColorwayMenu();
                    menu.Attach(picker, new TextBlock(), new Border(), () => new PadViewModel(0));
                    menu.Show("XboxSeries", ColorwayChoices.For("XboxSeries"), null);

                    picker.Opened();
                    Until(dispatcher, () => Volatile.Read(ref drawn) == 1, "the first picture was not asked for");
                    picker.Closed();
                    Thread.Sleep(200);
                    Assert.Equal(0, Volatile.Read(ref given));

                    // Open again before that picture is done.
                    picker.Opened();
                    go.Release();
                    Until(dispatcher, () => Volatile.Read(ref drawn) == 2, "the list that was opened again makes no pictures");
                    go.Release(200);
                    Until(dispatcher, () => menu.Choices.All(c => c.Picture != null), "not every picture was made");
                    Thread.Sleep(200);
                    Assert.Equal(0, Volatile.Read(ref given));
                    picker.Closed();
                    Until(dispatcher, () => Volatile.Read(ref given) == 1, "the memory was not given back");

                    // A list that has its pictures used none.
                    picker.Opened();
                    picker.Closed();
                    Thread.Sleep(200);
                    Assert.Equal(1, Volatile.Read(ref given));
                }
                finally
                {
                    go.Release(200);
                    (ColorwayPictures.Draw, ColorwayPictures.Collect) = (draw, collect);
                    ColorwayPictures.Forget();
                }
            }, "the test of the list's memory timed out");
        }

        /// <summary>A name with no character a file's name can have is
        /// offered under what the file is.</summary>
        [Fact]
        public void AFileIsNamedForWhatItIsWhenItsNameCannotBe()
        {
            Assert.Equal("Colorway.pfshell", ColorwayMenu.FileNameOf("???"));
            Assert.Equal("Colorway.pfshell", ColorwayMenu.FileNameOf("  "));
            Assert.Equal("Red  Blue.pfshell", ColorwayMenu.FileNameOf("Red: Blue"));
            Assert.Equal("Theme", ThemeGallery.SafeFileName("???"));
        }

        /// <summary>The picker lists the controller the slot is, also when
        /// the slot changed while a colorway was still being made.</summary>
        [Fact]
        public void TheViewsPickerListsTheControllerThatIsShown()
        {
            With((folder, dispatcher) =>
            {
                string mine = UserShells.Register(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")), out _).Id;
                var sony = new PadViewModel(0) { OutputType = VirtualControllerType.PlayStation, ProfileId = "dualsense-composite" };
                var xbox = new PadViewModel(1) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-series-xs" };
                xbox.SetModelAppearance("XboxSeries", mine);
                var view = new ControllerModelView();
                var menu = (ColorwayMenu)view.FindName("Colorways");
                var picker = (ComboBox)view.FindName("AppearancePicker");
                view.Bind(sony);
                Assert.Equal("DualSense", menu.Family);

                Assert.False(ShellLook.IsReady("XboxSeries", mine));
                view.Bind(xbox);
                Assert.Equal("XboxSeries", menu.Family);
                Assert.Equal("Mine", ((ColorwayChoice)picker.SelectedItem).Name);
                view.Bind(sony);
                Assert.Equal("DualSense", menu.Family);
                picker.SelectedItem = menu.Choices.Single(c => c.Id == "Midnight");
                Assert.Equal("Midnight", sony.GetModelAppearance("DualSense"));

                view.Bind(xbox);
                Until(dispatcher, () => ShellLook.IsReady("XboxSeries", mine), "the look was not made");
                Pump(dispatcher);
                Assert.Equal("XboxSeries", menu.Family);
            }, "the colorway view test timed out");
        }

        /// <summary>Of the colorways one goes through quickly the 3D view
        /// shows the last one. The model before it stands until then, and the
        /// colorways that were left again do not come afterward.</summary>
        [Fact]
        public void The3DViewEndsOnTheLastColorwayOneGoesThrough()
        {
            With((folder, dispatcher) =>
            {
                string Mine(string name) => UserShells.Register(ColorwayTests.Write(folder, name + ".pfshell", ColorwayTests.Mine(name)), out _).Id;
                string red = Mine("Red"), green = Mine("Green"), blue = Mine("Blue");
                var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-series-xs" };
                var view = new ControllerModelView();
                view.Bind(pad);
                var model = (ModelVisual3D)view.FindName("ModelVisual3D");
                var plain = model.Content;
                Assert.NotNull(plain);
                var before = plain;
                var appearance = typeof(ControllerModelView).GetField("_currentModelAppearance", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var shown = new List<object>();
                System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ModelVisual3D.ContentProperty, typeof(ModelVisual3D))
                    .AddValueChanged(model, (_, _) =>
                    {
                        // It is raised for a part that moves as well.
                        if (ReferenceEquals(model.Content, before)) return;
                        before = model.Content;
                        shown.Add(appearance.GetValue(view));
                    });

                foreach (string id in new[] { red, green, red, blue }) pad.SetModelAppearance("XboxSeries", id);
                Assert.Same(plain, model.Content);
                Until(dispatcher, () => shown.Count > 0, "no colorway came");
                // The others were begun before these, and are done with them.
                foreach (string id in new[] { red, green }) Assert.NotNull(ShellLook.Prepare("XboxSeries", id).Result);
                Pump(dispatcher);
                Assert.Equal(new object[] { blue }, shown);
            }, "the 3D view's colorway test timed out");
        }

        /// <summary>The two Switch Pro Controllers have a list each, in the
        /// 3D view and in the 2D view. It names the controller's own look and
        /// every design, tells the look's story and shows the controller as
        /// the view does. The first one's list told the Switch 2 Pro
        /// Controller's story beside that one's picture as long as it was
        /// drawn with that one's model.</summary>
        [Theory]
        [InlineData("switch-pro", "SwitchPro", typeof(ControllerModelSwitchPro), false)]
        [InlineData("switch-pro", "SwitchPro", typeof(ControllerModelSwitchPro), true)]
        [InlineData("switch-pro-usb", "SwitchPro", typeof(ControllerModelSwitchPro), true)]
        [InlineData("switch2-pro-controller", "Switch2Pro", typeof(ControllerModelSwitch2Pro), false)]
        [InlineData("switch2-pro-controller", "Switch2Pro", typeof(ControllerModelSwitch2Pro), true)]
        public void EachSwitchProControllerHasItsOwnList(string preset, string family, Type model, bool flat)
        {
            With((_, dispatcher) =>
            {
                var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Nintendo, ProfileId = preset };
                FrameworkElement view;
                if (flat)
                {
                    var drawn = new ControllerModel2DView();
                    drawn.Bind(pad);
                    view = drawn;
                }
                else
                {
                    var solid = new ControllerModelView();
                    solid.Bind(pad);
                    view = solid;
                }
                var menu = (ColorwayMenu)view.FindName("Colorways");
                string folder = flat ? family.ToUpperInvariant() : null;
                Assert.Equal((family, folder), (menu.Family, menu.Folder));
                var own = menu.Choices[0];
                Assert.Equal((true, S.Colorway_Standard), (own.IsOwn, own.Name));
                Assert.Equal(ShellCatalog.For(family).Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal),
                    menu.Choices.Skip(1).Select(c => c.Id).OrderBy(id => id, StringComparer.Ordinal));
                string story = Strings.Get("ColorwayStory_" + family + "_Standard");
                Assert.DoesNotContain("ColorwayStory_", story);
                Assert.Equal(story, own.Tip);

                var (draw, drawFlat) = (ColorwayPictures.Draw, ColorwayPictures.DrawFlat);
                object shown = null;
                try
                {
                    ColorwayPictures.Forget();
                    ColorwayPictures.Draw = (controller, id) =>
                    {
                        using (var worn = ControllerModelBase.Create(controller, id, extraControls: true)) shown = worn.GetType();
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    ColorwayPictures.DrawFlat = (art, id) =>
                    {
                        shown = art;
                        return ShellPictures.Read(ColorwayTests.Picture());
                    };
                    ColorwayPictures.Fill(menu.Family, menu.Choices, () => 0, dispatcher, CancellationToken.None, menu.Folder);
                    Until(dispatcher, () => own.Picture != null, "the picture did not come");
                    Assert.Equal(flat ? (object)folder : model, shown);
                }
                finally
                {
                    (ColorwayPictures.Draw, ColorwayPictures.DrawFlat) = (draw, drawFlat);
                    ColorwayPictures.Forget();
                }
            }, "the list of the two Switch Pro Controllers timed out");
        }

        /// <summary>The reset beside the picker goes back to the look the
        /// controller has without a choice, which is not the first line of
        /// a list that runs from A to Z.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheResetBesideThePickerGoesBackToTheControllersOwnLook(bool flat)
        {
            With((_, dispatcher) =>
            {
                var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-series-xs" };
                FrameworkElement view;
                if (flat)
                {
                    var drawn = new ControllerModel2DView();
                    drawn.Bind(pad);
                    view = drawn;
                }
                else
                {
                    var model = new ControllerModelView();
                    model.Bind(pad);
                    view = model;
                }
                var menu = (ColorwayMenu)view.FindName("Colorways");
                var picker = (ComboBox)view.FindName("AppearancePicker");
                string own = menu.Choices.Single(c => c.IsOwn).Id;
                Assert.NotEqual(own, menu.Choices[0].Id);

                picker.SelectedItem = menu.Choices[0];
                Assert.Equal(menu.Choices[0].Id, pad.GetModelAppearance("XboxSeries"));
                Click(Below<SettingResetButton>(view).Single());
                Assert.Equal(own, ((ColorwayChoice)picker.SelectedItem).Id);
                Assert.Equal(own, pad.GetModelAppearance("XboxSeries"));
            }, "the colorway reset test timed out");
        }

        /// <summary>The two Xbox controllers share the colorway of a slot, and
        /// the 2D view draws either in it: one of PadForge's or one of the
        /// user's files. Where the slot has the blue or the red of the Series
        /// controller, the Xbox One S controller is drawn in its own. Nothing
        /// under the picker says otherwise, the colorway can be copied as in
        /// the 3D view, and the slot keeps what it stores.</summary>
        [Theory]
        [InlineData("xbox-one-s", "Blue", "Blue")]
        [InlineData("xbox-one-s", "Red", "Red")]
        [InlineData("xbox-one-s", "ShockBlue", "Blue")]
        [InlineData("xbox-one-s", "PulseRed", "Red")]
        [InlineData("xbox-one-s", null, "Mine")]
        [InlineData("xbox-series-xs", "Blue", "Blue")]
        [InlineData("xbox-series-xs", null, "Mine")]
        public void The2DViewDrawsAnXboxControllerInTheSlotsColorway(string preset, string stored, string name)
        {
            With((folder, dispatcher) =>
            {
                stored ??= UserShells.Register(ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine")), out _).Id;
                var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox, ProfileId = preset };
                pad.SetModelAppearance("XboxSeries", stored);
                var view = new ControllerModel2DView();
                view.Bind(pad);
                var picked = (ColorwayChoice)((ComboBox)view.FindName("AppearancePicker")).SelectedItem;
                Assert.Equal((name, (string)null), (picked.Name, picked.Note));
                Assert.Equal(Visibility.Collapsed, ((TextBlock)view.FindName("ColorwayNote")).Visibility);
                Until(dispatcher, () => FlatIdle(view), "the colorway is still being made");
                string path = preset == "xbox-one-s" ? XboxOneSLayout.BasePath : XboxSeriesXLayout.BasePath;
                var art = FlatPicture.Of(StagePictures.FolderOf(path), System.IO.Path.GetFileName(path), "XboxSeries", picked.Id);
                Assert.NotNull(art);
                Assert.Contains(((Canvas)view.FindName("ModelCanvas")).Children.OfType<Image>(), i => ReferenceEquals(i.Source, art));
                var colorways = (ColorwayMenu)view.FindName("Colorways");
                var menu = (ContextMenu)colorways.FindName("Menu");
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                Assert.True(((MenuItem)colorways.FindName("SaveCopyItem")).IsEnabled);
                Assert.Equal(stored, pad.GetModelAppearance("XboxSeries"));
            }, "the 2D view's Xbox colorway test timed out");
        }

        private const string FlatFolder = "SWITCH2PRO", FlatFamily = "Switch2Pro";

        private static PadViewModel FlatPad() => new(0) { OutputType = VirtualControllerType.Nintendo, ProfileId = "switch2-pro" };

        /// <summary>One of the user's files for the controller whose 2D art is
        /// put together in every colorway.</summary>
        private static string FlatFile(string folder, string name, Color shell)
        {
            var mine = ColorwayTests.Mine(name, FlatFamily);
            mine.Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase) { ["shell"] = shell, ["buttons"] = Colors.Gold };
            return UserShells.Register(ColorwayTests.Write(folder, name + ".pfshell", mine), out _).Id;
        }

        /// <summary>The 2D view puts the controller together in the colorway
        /// beside the picture that stands, and then changes the pictures
        /// alone. Of the colorways one goes through quickly the last one
        /// comes, and nothing else shows on the way: neither the plain
        /// controller nor a colorway that was left again.</summary>
        [Fact]
        public void The2DViewPutsAColorwayTogether_AndThePictureStandsUntilThen()
        {
            With((folder, dispatcher) =>
            {
                string red = FlatFile(folder, "Red", Colors.Red), green = FlatFile(folder, "Green", Colors.Green), blue = FlatFile(folder, "Blue", Colors.Blue);
                string file = System.IO.Path.GetFileName(Switch2ProLayout.BasePath);
                var plain = EmbeddedBitmaps.Load(Switch2ProLayout.BasePath);
                var pad = FlatPad();
                var view = new ControllerModel2DView();
                view.Bind(pad);
                var canvas = (Canvas)view.FindName("ModelCanvas");
                var controller = canvas.Children.OfType<Image>().Single(i => ReferenceEquals(i.Source, plain));
                var parts = canvas.Children.Cast<UIElement>().ToList();
                var shown = new List<ImageSource>();
                System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image))
                    .AddValueChanged(controller, (_, _) => shown.Add(controller.Source));
                BitmapSource In(string id) => FlatPicture.Of(FlatFolder, file, FlatFamily, id);
                void Pick(string id) => pad.SetModelAppearance(FlatFamily, id);

                Pick(red);
                Assert.Same(plain, controller.Source);
                Until(dispatcher, () => !ReferenceEquals(controller.Source, plain), "the red one did not come");
                Assert.Same(In(red), controller.Source);
                // Every part that has a colorway's color is there in it, and
                // the canvas is the one it was.
                Assert.Equal(parts, canvas.Children.Cast<UIElement>());
                foreach (string part in new[] { "NSwitch2Pro_LeftThumbRing.png", "NSwitch2Pro_RightThumbRing.png", "NSwitch2Pro_LeftTriggerBase.png", "NSwitch2Pro_RightTriggerBase.png" })
                {
                    Assert.DoesNotContain(canvas.Children.OfType<Image>(), i => ReferenceEquals(i.Source, EmbeddedBitmaps.Load("2DModels/SWITCH2PRO/" + part)));
                    Assert.Contains(canvas.Children.OfType<Image>(), i => ReferenceEquals(i.Source, FlatPicture.Of(FlatFolder, part, FlatFamily, red)));
                }

                foreach (string id in new[] { green, red, green, blue }) Pick(id);
                Assert.Same(In(red), controller.Source);
                Until(dispatcher, () => ReferenceEquals(controller.Source, In(blue)), "the blue one did not come");
                Assert.Equal(new[] { In(red), In(blue) }, shown);

                // Left again before it came, and back to the plain controller.
                Pick(green);
                Pick(blue);
                Until(dispatcher, () => FlatIdle(view), "the green one is still being made");
                Assert.Same(In(blue), controller.Source);
                Pick(green);
                Pick(null);
                Assert.Same(plain, controller.Source);
                Until(dispatcher, () => FlatIdle(view), "the green one is still being made");
                Assert.Same(plain, controller.Source);

                // The user saves the file again.
                Pick(red);
                Until(dispatcher, () => ReferenceEquals(controller.Source, In(red)), "the red one did not come back");
                var old = controller.Source;
                FlatFile(folder, "Red", Colors.Maroon);
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, view));
                Until(dispatcher, () => !ReferenceEquals(controller.Source, old), "the file's new color did not come");
                Assert.Same(In(red), controller.Source);
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, view));
            }, "the 2D view's colorway test timed out");
        }

        private static bool FlatIdle(ControllerModel2DView view)
            => !(bool)typeof(ControllerModel2DView).GetField("_isMaking", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(view);

        /// <summary>A view that comes to a controller in a colorway somebody
        /// shows already has it at once, and one that was given to another
        /// controller meanwhile keeps that one.</summary>
        [Fact]
        public void The2DViewHasAColorwayThatStandsAtOnce_AndDropsOneItNoLongerWants()
        {
            With((folder, dispatcher) =>
            {
                string red = FlatFile(folder, "Red", Colors.Red), green = FlatFile(folder, "Green", Colors.Green);
                string file = System.IO.Path.GetFileName(Switch2ProLayout.BasePath);
                var held = FlatPicture.Prepare(FlatFolder, FlatFamily, red).Result;
                Assert.Equal(5, held.Count);
                var pad = FlatPad();
                pad.SetModelAppearance(FlatFamily, red);
                var view = new ControllerModel2DView();
                view.Bind(pad);
                var canvas = (Canvas)view.FindName("ModelCanvas");
                Assert.Contains(canvas.Children.OfType<Image>(), i => ReferenceEquals(i.Source, held[file]));

                pad.SetModelAppearance(FlatFamily, green);
                view.Bind(new PadViewModel(1) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-one-s" });
                var other = canvas.Children.OfType<Image>().Select(i => i.Source).ToList();
                Until(dispatcher, () => FlatIdle(view), "the green one is still being made");
                Assert.Equal(other, canvas.Children.OfType<Image>().Select(i => i.Source));
                GC.KeepAlive(held);
            }, "the 2D view's standing colorway test timed out");
        }

        /// <summary>The 2D view offers what the 3D view offers, the user's
        /// files among it.</summary>
        [Fact]
        public void The2DListIsThe3DViews()
        {
            With((folder, _) =>
            {
                string red = FlatFile(folder, "Red", Colors.Red);
                File.WriteAllText(System.IO.Path.Combine(folder, "broken.pfshell"), "no shell");
                var flat = ColorwayChoices.For2D(FlatFamily, FlatFolder);
                Assert.Equal(ColorwayChoices.For(FlatFamily).Select(c => (c.Id, c.Name, c.Group, c.Note, c.Tip, c.IsOwn)),
                    flat.Select(c => (c.Id, c.Name, c.Group, c.Note, c.Tip, c.IsOwn)));
                Assert.Equal(new[] { red }, flat.Where(c => ShellCatalog.IsUserId(c.Id)).Select(c => c.Id));
                Assert.DoesNotContain(flat, c => c.HasNote);

                var pad = FlatPad();
                pad.SetModelAppearance(FlatFamily, red);
                var view = new ControllerModel2DView();
                view.Bind(pad);
                Assert.Equal(red, ((ColorwayChoice)((ComboBox)view.FindName("AppearancePicker")).SelectedItem).Id);
                Assert.Equal(Visibility.Collapsed, ((TextBlock)view.FindName("ColorwayNote")).Visibility);
            }, "the 2D list test timed out");
        }

        /// <summary>A Home card's 2D art is put together in the colorway on a
        /// worker, its body and its sticks and triggers, and is made again
        /// once the user's file changed.</summary>
        [Fact]
        public void ACardsArtIsPutTogetherInTheColorway()
        {
            With((folder, dispatcher) =>
            {
                string red = FlatFile(folder, "Red", Colors.Red);
                string Path(Func<string, string> finishOf) => StagePictures.PathFor("switch2-pro", VirtualControllerType.Nintendo, finishOf);
                string asked = null, path = Path(family => { asked = family; return red; });
                Assert.Equal((FlatFamily, Switch2ProLayout.BasePath + "?" + red), (asked, path));
                foreach (string none in new[] { null, string.Empty, "Standard", "NoSuchLook", "file:away" }) Assert.Equal(Switch2ProLayout.BasePath, Path(_ => none));
                Assert.True(StagePictures.IsArtReady(Switch2ProLayout.BasePath));
                Assert.False(StagePictures.IsArtReady(path));

                int made = 0;
                void Make()
                {
                    int before = made;
                    StagePictures.MakeArtOnAWorker(path, dispatcher, () => made++);
                    Until(dispatcher, () => made > before, "the card's art did not come");
                }
                Make();
                Assert.True(StagePictures.IsArtReady(path));
                LiveArt plain = StagePictures.LiveArtFor(Switch2ProLayout.BasePath), art = StagePictures.LiveArtFor(path);
                Assert.Same(art.Still, StagePictures.Color(path));
                Assert.Equal((plain.Cut, plain.Width, plain.Height), (art.Cut, art.Width, art.Height));
                // The body, the two sticks and the two triggers at rest.
                Assert.Equal(5, plain.Layers.Zip(art.Layers).Count(pair => !Same(pair.First.Picture, pair.Second.Picture)));

                // What the window does when a file changed.
                StagePictures.ForgetUserShells();
                Assert.False(StagePictures.IsArtReady(path));
                Assert.True(StagePictures.IsArtReady(Switch2ProLayout.BasePath));
                FlatFile(folder, "Red", Colors.Maroon);
                Make();
                Assert.False(Same(art.Still, (BitmapSource)StagePictures.Color(path)));
                StagePictures.ForgetUserShells();
            }, "the card's colorway test timed out");

            static bool Same(BitmapSource one, BitmapSource other)
            {
                byte[] Pixels(BitmapSource picture)
                {
                    var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
                    picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
                    return pixels;
                }
                return Pixels(one).AsSpan().SequenceEqual(Pixels(other));
            }
        }

        /// <summary>The page that shows a controller in a broadcast draws each
        /// colorway as the 2D view does: every picture of it that changes with
        /// the colorway is put together in it.</summary>
        [Fact]
        public async System.Threading.Tasks.Task ThePicturePageDrawsEachColorwayAsThe2DViewDoes()
        {
            using var site = new WebColorwayTests.Site();
            var other = new List<string>();
            foreach (var (type, folder) in PhoneHomePageTests.Layouts())
            {
                Assert.Equal(type, PadForge.Services.InputService.WebLayoutFor(folder));
                string path = "2DModels/" + folder + "/";
                string family = ColorwayChoices.FamilyOf(folder);
                if (folder == "SWITCH2PRO") site.Add("Mine", Colors.Red);
                // The pictures of a layout without the mark their addresses carry.
                async System.Threading.Tasks.Task<string[]> Art(string finish)
                    => (await site.Art(type, finish)).Select(address => System.Text.RegularExpressions.Regex.Replace(address, "[?&]v=[0-9a-f]+$", string.Empty)).ToArray();
                string[] plain = await Art(null);
                foreach (var colorway in ColorwayChoices.For2D(family, folder))
                {
                    string finish = PadForge.Services.WebControllerServer.PageIdOf(colorway.Id);
                    string Drawn(string address) => !colorway.IsOwn && FlatPicture.Has(folder, address[path.Length..]) ? address + "?finish=" + finish : address;
                    if (!(await Art(finish)).SequenceEqual(plain.Select(Drawn))) other.Add(folder + " in " + finish);
                }
            }
            Assert.True(other.Count == 0, "the page draws other art than the 2D view: " + string.Join(", ", other));
        }

        /// <summary>The line of text under the picker takes room at one edge
        /// of the picture, at the left in a right-to-left language. The labels
        /// there move down for it, and up again when it goes. Those at the
        /// other edge stay.</summary>
        [Theory]
        [InlineData(FlowDirection.LeftToRight)]
        [InlineData(FlowDirection.RightToLeft)]
        public void The2DViewsLabelsKeepClearOfTheLineUnderThePicker(FlowDirection direction)
        {
            With((folder, dispatcher) =>
            {
                // The line says that the file of the slot's colorway is gone.
                string gone = System.IO.Path.Combine(folder, "gone.pfshell");
                UserShells.LoadRegistry(new[] { new UserShells.Entry("Gone", "XboxSeries", gone) });
                var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-series-xs" };
                foreach (var row in pad.Mappings) row.SourceDescriptor = "Button 1";
                var view = new ControllerModel2DView { FlowDirection = direction };
                view.Bind(pad);
                view.AnnotationsEnabled = true;
                var labels = (Canvas)view.FindName("AnnotationCanvas");
                var corner = (FrameworkElement)view.FindName("CornerTools");
                // The labels' layer is left to right in every language.
                Rect At(FrameworkElement part) => part.TransformToVisual(labels).TransformBounds(new Rect(part.RenderSize));
                List<Rect> Labels(bool atTheLine) => labels.Children.OfType<Border>().Where(l => l.Visibility == Visibility.Visible)
                    .Select(At).Where(r => r.Left + r.Width / 2 < 450 == (atTheLine == (direction == FlowDirection.RightToLeft))).OrderBy(r => r.Top).ToList();
                double Highest() => Labels(atTheLine: true)[0].Top;
                void Lay()
                {
                    view.Measure(new Size(900, 430));
                    view.Arrange(new Rect(0, 0, 900, 430));
                    view.UpdateLayout();
                }

                Lay();
                double before = Highest(), bottom = At(corner).Bottom;
                Assert.Equal(direction == FlowDirection.RightToLeft, At(corner).Left < 450);
                var others = Labels(atTheLine: false);
                Assert.True(others.Count > 3 && others[0].Top >= bottom, "the labels at the other edge stand wrong");
                Assert.True(before >= bottom, $"a label at {before} stands over the corner that ends at {bottom}");
                pad.SetModelAppearance("XboxSeries", ShellCatalog.FilePrefix + gone);
                Lay();
                Assert.Equal(Visibility.Visible, ((TextBlock)view.FindName("ColorwayNote")).Visibility);
                double lower = At(corner).Bottom;
                Assert.True(lower > before, $"the line ends at {lower}, over no label at {before}, and proves nothing");
                Assert.True(Highest() >= lower, $"a label at {Highest()} stands over the corner that ends at {lower}");
                Assert.Equal(others, Labels(atTheLine: false));
                pad.SetModelAppearance("XboxSeries", null);
                Lay();
                Assert.Equal(before, Highest(), 3);
            }, "the 2D label test timed out");
        }

        // ─────────────────────────────────────────────
        //  The builder
        // ─────────────────────────────────────────────

        private static ColorwayBuilderDialog Builder(string family, ShellDefinition file = null, ShellDefinition from = null)
            => new(family, file, from) { AskLeave = () => true };

        private static Wpf.Ui.Controls.TextBox Hex(ColorwayBuilderDialog dialog, string part)
            => Named<Wpf.Ui.Controls.TextBox>(dialog.ColorRows, ShellParts.Label(dialog.Draft.Family, part));

        private static ToggleButton Swatch(ColorwayBuilderDialog dialog, string label)
            => Named<ToggleButton>(dialog.ColorRows, label + ", " + S.ThemeBuilder_PickColor);

        [Theory]
        [InlineData("XboxSeries")]
        [InlineData("DualSenseEdge")]
        [InlineData("SteamController")]
        public void TheBuilderHasARowForEachPartAndEachLetter(string family)
        {
            With((_, _) =>
            {
                var dialog = Builder(family);
                var rows = dialog.ColorRows.Children.OfType<SettingRow>().ToList();
                Assert.Equal(ShellParts.Of(family).Count + 2, rows.Count);
                Assert.All(rows, row => Assert.Single(row.Children.OfType<SettingResetButton>()));
                Assert.All(ShellParts.Of(family).Append(ShellRegions.Letters), part => Assert.Equal(string.Empty, Hex(dialog, part).Text));
                Assert.All(ShellParts.Letters, letter =>
                    Assert.NotNull(Swatch(dialog, S.ColorwayBuilder_EachLetter + ", " + ShellParts.LetterLabel(family, letter))));
                // Every control of the dialog says what it is.
                foreach (var control in Below<Control>(dialog).Where(c => c is ButtonBase or TextBox or Slider or ComboBox && c is not SettingResetButton))
                    Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(control)) && string.IsNullOrEmpty((control as ContentControl)?.Content as string),
                        control.GetType().Name + " " + control.Name + " has no name");
                var ids = Below<SettingResetButton>(dialog).Select(AutomationProperties.GetAutomationId).ToList();
                Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id)));
                // The two sides have the same resets, each under its own heading.
                Assert.All(ids.GroupBy(i => i), g => Assert.True(g.Count() == 1 || (g.Count() == 2 && g.Key.Contains("_5920")), g.Key));
                dialog.Close();
            }, "the builder rows test timed out");
        }

        [Fact]
        public void AControllerWithoutALayoutShowsNoneInTheBuilder()
        {
            With((_, _) =>
            {
                var plain = Builder("Xbox360");
                Assert.Equal(Visibility.Collapsed, plain.LayoutPanel.Visibility);
                Assert.Equal(ShellParts.ForPictures("Xbox360").Count, plain.FrontPicture.CoverBoxes.Children.Count);
                plain.Close();
                var whole = Builder("DS4");
                Assert.Equal(Visibility.Visible, whole.LayoutPanel.Visibility);
                Assert.True(whole.FrontPicture.CoverBoxes.Children.Count > 8);
                whole.Close();
            }, "the builder layout test timed out");
        }

        [Fact]
        public void AColorIsTypedOrPickedAndAnEmptyBoxLeavesThePart()
        {
            With((_, _) =>
            {
                var dialog = Builder("XboxSeries");
                var box = Hex(dialog, "shell");
                box.Text = "#C01020";
                Assert.Equal(ColorwayTests.Red, dialog.Draft.ColorOf("shell"));
                box.Text = "#C0";
                Assert.Equal(ColorwayTests.Red, dialog.Draft.ColorOf("shell"));
                box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
                Assert.Equal("#C01020", box.Text);
                // Small letters stay as typed, and so does the caret, until
                // the box is left.
                box.Text = "#c0deF0";
                box.CaretIndex = 5;
                Assert.Equal(Color.FromRgb(0xC0, 0xDE, 0xF0), dialog.Draft.ColorOf("shell"));
                box.Text = "#c0dff0";
                Assert.Equal("#c0dff0", box.Text);
                box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
                Assert.Equal("#C0DFF0", box.Text);
                box.Text = string.Empty;
                Assert.Null(dialog.Draft.ColorOf("shell"));

                // The picker opens under the row and starts from its color.
                box.Text = "#1040C0";
                var swatch = Swatch(dialog, ShellParts.Label("XboxSeries", "shell"));
                swatch.IsChecked = true;
                Assert.Equal(Visibility.Visible, dialog.Picker.Visibility);
                Assert.Equal(((byte)0x10, (byte)0x40, (byte)0xC0), (dialog.Picker.Red, dialog.Picker.Green, dialog.Picker.Blue));
                Assert.Same(dialog.Picker, dialog.ColorRows.Children[1]);
                dialog.Picker.Red = 0xFF;
                Assert.Equal(Color.FromRgb(0xFF, 0x40, 0xC0), dialog.Draft.ColorOf("shell"));
                Assert.Equal("#FF40C0", box.Text);

                // Another swatch takes the picker along.
                var other = Swatch(dialog, ShellParts.Label("XboxSeries", "back"));
                other.IsChecked = true;
                Assert.False(swatch.IsChecked);
                Assert.Same(dialog.Picker, dialog.ColorRows.Children[2]);
                Assert.Null(dialog.Draft.ColorOf("back"));
                other.IsChecked = false;
                Assert.Equal(Visibility.Collapsed, dialog.Picker.Visibility);

                // A closed builder listens to nothing.
                other.IsChecked = true;
                dialog.Close();
                dialog.Picker.Red = 1;
                Assert.Null(dialog.Draft.ColorOf("back"));
            }, "the builder colors test timed out");
        }

        /// <summary>The front's and the back's picture have the same rows.
        /// A screen reader hears with each control which side it is for, and
        /// no two controls share a name or a reset's id.</summary>
        [Fact]
        public void EveryControlOfASideSaysWhichSideItIsFor()
        {
            With((_, _) =>
            {
                var dialog = Builder("DualSense");
                var said = new List<string>();
                foreach (var (side, title) in new[] { (dialog.FrontPicture, S.ColorwayBuilder_FrontPicture), (dialog.BackPicture, S.ColorwayBuilder_BackPicture) })
                {
                    Assert.True(side.Take(ColorwayTests.Picture()));
                    var controls = Below<Control>(side).Where(c => c is Slider or CheckBox or ButtonBase).ToList();
                    Assert.True(controls.Count > 4 + 5 + 2 + 8, controls.Count + " controls");
                    foreach (var control in controls)
                    {
                        string name = control is SettingResetButton reset ? reset.ToolTip as string : AutomationProperties.GetName(control);
                        Assert.Contains(title, name);
                        said.Add(name);
                    }
                    Assert.All(Below<TextBox>(side), b => Assert.StartsWith(title, AutomationProperties.GetName(b)));
                }
                Assert.Equal(said.Count, said.Distinct().Count());
                var ids = Below<SettingResetButton>(dialog).Select(AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(ids.Count, ids.Distinct().Count());
                dialog.Close();
            }, "the side names test timed out");
        }

        /// <summary>The picker opens under its row, and both are scrolled
        /// into view, also from a row further down and on a low
        /// screen.</summary>
        [Theory]
        [InlineData(760)]
        [InlineData(560)]
        public void ThePickerOpensInView(double height)
        {
            With((_, dispatcher) =>
            {
                var dialog = new ColorwayBuilderDialog("XboxSeries", null, null)
                {
                    AskLeave = () => true, MaxHeight = height,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
                };
                dialog.Show();
                try
                {
                    Pump(dispatcher);
                    var rows = dialog.ColorRows.Children.OfType<SettingRow>().ToList();
                    Assert.Equal(ShellParts.Of("XboxSeries").Count + 2, rows.Count);
                    foreach (var row in rows.Concat(Enumerable.Reverse(rows)))
                    {
                        Below<ToggleButton>(row).First().IsChecked = true;
                        Pump(dispatcher);
                        double top = row.TranslatePoint(new Point(), dialog.RowsScroll).Y;
                        double bottom = dialog.Picker.TranslatePoint(new Point(0, dialog.Picker.ActualHeight), dialog.RowsScroll).Y;
                        string where = AutomationProperties.GetName(Below<ToggleButton>(row).First()) + " from " + top + " to " + bottom + " of " + dialog.RowsScroll.ViewportHeight;
                        Assert.True(top > -1, where);
                        Assert.True(bottom < dialog.RowsScroll.ViewportHeight + 1 || Math.Abs(top) < 1, where);
                    }
                }
                finally { dialog.Close(); }
            }, "the picker's place test timed out");
        }

        [Fact]
        public void EveryResetPutsItsSettingBack()
        {
            With((_, _) =>
            {
                var dialog = Builder("XboxSeries");
                dialog.GlossSlider.Value = 40;
                Assert.Equal(0.4, dialog.Draft.Gloss, 3);
                ResetOf(dialog, "Reset_?dialog_GlossSlider_59206");
                Assert.Equal(0, dialog.Draft.Gloss);

                Hex(dialog, "triggers").Text = "#C01020";
                ResetOf(dialog, "Reset_?dialog_Colorway_triggers");
                Assert.Null(dialog.Draft.ColorOf("triggers"));
                Assert.Equal(string.Empty, Hex(dialog, "triggers").Text);

                Hex(dialog, ShellRegions.Letters).Text = "#1040C0";
                var a = Swatch(dialog, S.ColorwayBuilder_EachLetter + ", A");
                Assert.Equal(ColorwayTests.Blue, ((SolidColorBrush)((Border)a.Content).Background).Color);
                a.IsChecked = true;
                dialog.Picker.Red = 0xEE;
                Assert.Equal(Color.FromRgb(0xEE, 0x40, 0xC0), dialog.Draft.ColorOf(ShellRegions.LetterA));
                Assert.Equal(ColorwayTests.Blue, dialog.Draft.LetterShown(ShellRegions.LetterB));
                ResetOf(dialog, "Reset_?dialog_ColorwayEachLetter_59208");
                Assert.Null(dialog.Draft.ColorOf(ShellRegions.LetterA));
                Assert.Equal(ColorwayTests.Blue, dialog.Draft.LetterShown(ShellRegions.LetterA));

                var side = dialog.BackPicture;
                Assert.True(side.Take(ColorwayTests.Picture()));
                side.SizeSlider.Value = 140;
                side.AcrossSlider.Value = 12;
                side.DownSlider.Value = -8;
                side.TurnSlider.Value = 30;
                Assert.Equal(new ShellPlacement(140, 12, -8, 30), dialog.Draft.Back.Placement);
                foreach (string id in new[] { "Reset_?dialog_ColorwaySize_59201", "Reset_?dialog_ColorwayAcross_59202", "Reset_?dialog_ColorwayDown_59203", "Reset_?dialog_ColorwayTurn_59204" })
                    ResetOf(dialog, id + "_Back");
                Assert.Equal(ShellPlacement.Start, dialog.Draft.Back.Placement);

                var boxes = side.CoverBoxes.Children.OfType<CheckBox>().ToList();
                Assert.Equal("back", Assert.Single(boxes, b => b.IsChecked == true).Tag);
                boxes.Single(b => (string)b.Tag == "triggers").IsChecked = true;
                boxes.Single(b => (string)b.Tag == "back").IsChecked = false;
                Assert.Equal(new[] { "triggers" }, dialog.Draft.Back.On);
                ResetOf(dialog, "Reset_?dialog_ColorwayCovers_59205_Back");
                Assert.Equal(new[] { "back" }, dialog.Draft.Back.On);
                dialog.Close();
            }, "the builder resets test timed out");
        }

        [Theory]
        [InlineData("ColorwayBuilderDialog.xaml", "GlossSlider", "ColorwayBuilder_Gloss")]
        [InlineData("Controls/ColorwaySideEditor.xaml", "SizeSlider", "Extras_Crosshair_PictureSize")]
        [InlineData("Controls/ColorwaySideEditor.xaml", "AcrossSlider", "Extras_Crosshair_OffsetX")]
        [InlineData("Controls/ColorwaySideEditor.xaml", "DownSlider", "Extras_Crosshair_OffsetY")]
        [InlineData("Controls/ColorwaySideEditor.xaml", "TurnSlider", "Extras_Crosshair_Rotation")]
        public void EverySettingOfTheBuilderHasItsReset(string file, string control, string label)
            => new ThemeInterfaceTests().EveryThemeSettingInADialogHasItsReset(file, control, label);

        [Fact]
        public void ASavedColorwayIsListedWithItsPicturesAsPlaced()
        {
            With((folder, dispatcher) =>
            {
                var dialog = Builder("DualSense");
                Assert.True(dialog.SaveAsButton.IsEnabled);
                dialog.NameBox.Text = " ";
                Assert.False(dialog.SaveAsButton.IsEnabled || dialog.SaveAndUseButton.IsEnabled);
                dialog.NameBox.Text = "Two Halves";
                dialog.AuthorBox.Text = "Somebody";
                dialog.AboutBox.Text = "Drawn here.";
                Hex(dialog, "middle").Text = "#1040C0";
                Assert.False(dialog.FrontPicture.Take(new byte[] { 1, 2, 3 }));
                Assert.True(dialog.FrontPicture.Take(ColorwayTests.Picture(320, 200)));
                Assert.True(dialog.TakeLayout(ColorwayTests.Picture(256, 256, clearCorner: true)));
                Assert.Equal(Visibility.Visible, dialog.LayoutFrame.Visibility);

                string path = Path.Combine(folder, "halves.pfshell");
                Assert.True(dialog.TrySave(path));
                Assert.False(dialog.Draft.IsChanged);
                var listed = Assert.Single(UserShells.Files);
                Assert.Equal(("Two Halves", "Somebody", "Drawn here.", "DualSense"), (listed.Name, listed.Author, listed.About, listed.Family));
                Assert.Equal(ColorwayTests.Blue, listed.Colors["middle"]);
                Assert.Equal(new[] { "shell" }, listed.Front.On);
                Assert.Null(listed.Back);
                Assert.Equal(ColorwayTests.Picture(256, 256, clearCorner: true), listed.LayoutBytes);
                var front = ShellPictures.Read(listed.Front.Bytes);
                Assert.Equal(ShellDraft.PictureWidth, front.PixelWidth);
                var frame = ShellAtlasMap.FrameOf("DualSense");
                Assert.Equal(frame.SizeX / frame.SizeZ, front.PixelWidth / (double)front.PixelHeight, 2);
                dialog.Close();

                // Opened again, the builder shows what the file holds.
                var again = Builder("DualSense", listed);
                Assert.Equal(S.Colorway_Edit, again.Title);
                Assert.Equal(("Two Halves", "#1040C0"), (again.NameBox.Text, Hex(again, "middle").Text));
                Assert.NotNull(again.FrontPicture.Source);
                Assert.False(again.Draft.IsChanged);
                again.Close();
            }, "the builder saving test timed out");
        }

        /// <summary>A painted layout that is longer than PadForge paints with
        /// is made smaller, so that the controller wears it. Any other goes
        /// into the file as it came.</summary>
        [Fact]
        public void ALayoutThatIsTooLongIsMadeSmaller()
        {
            With((folder, _) =>
            {
                string said = null;
                var dialog = Builder("DualSense");
                dialog.Tell = why => said = why;
                byte[] fits = ColorwayTests.Picture(16384, 16);
                Assert.True(dialog.TakeLayout(fits));
                Assert.Same(fits, dialog.Draft.Layout);

                Assert.True(dialog.TakeLayout(ColorwayTests.Picture(20480, 80)));
                Assert.True(dialog.TrySave(Path.Combine(folder, "long.pfshell")), said);
                var listed = Assert.Single(UserShells.Files);
                Assert.True(ShellComposer.Compose(listed) != null, "the controller cannot wear the layout");
                var layout = ShellPictures.Read(listed.LayoutBytes);
                Assert.Equal((ShellDraft.PictureWidth, 8), (layout.PixelWidth, layout.PixelHeight));
                dialog.Close();
            }, "the long layout test timed out");
        }

        /// <summary>A file that could not be read again never takes the place
        /// of a good one, and the dialog says why nothing was saved.</summary>
        [Fact]
        public void AColorwayTooLargeForAFileLeavesTheGoodFile()
        {
            With((folder, dispatcher) =>
            {
                string path = ColorwayTests.Write(folder, "good.pfshell", ColorwayTests.Mine("Good"));
                byte[] good = File.ReadAllBytes(path);
                var dialog = Builder("XboxSeries", UserShells.Register(path, out _));
                string said = null;
                dialog.Tell = why => said = why;
                var noise = new byte[ShellFile.MaxPictureBytes + 4096];
                new Random(5).NextBytes(noise);
                (noise[0], noise[1]) = (0x89, 0x50);
                dialog.Draft.Layout = noise;
                Assert.False(dialog.TrySave(path));
                Assert.Equal(S.ColorwayBuilder_TooLarge, said);
                Assert.Equal(good, File.ReadAllBytes(path));
                Assert.True(dialog.Draft.IsChanged);

                // A folder that is not there.
                dialog.Draft.Layout = null;
                Assert.False(dialog.TrySave(Path.Combine(folder, "no", "such", "folder", "x.pfshell")));
                Assert.StartsWith(S.Colorway_SaveFailed_Format.Split("{0}")[0], said);
                dialog.Close();
            }, "the builder size test timed out");
        }

        /// <summary>Enter saves and Escape closes while a number box still
        /// has the focus, and such a box writes when it is left. Its number
        /// counts all the same.</summary>
        [Fact]
        public void ANumberStillInItsBoxIsSavedAndAskedAbout()
        {
            With((folder, dispatcher) =>
            {
                int asked = 0;
                var dialog = new ColorwayBuilderDialog("XboxSeries", null, null)
                {
                    AskLeave = () => ++asked > 1,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
                };
                dialog.Show();
                try
                {
                    Pump(dispatcher);
                    var box = Below<TextBox>(dialog).Single(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.ElementName == "GlossSlider");
                    box.Text = "35";
                    Assert.Equal(0, dialog.Draft.Gloss);
                    string path = Path.Combine(folder, "typed.pfshell");
                    Assert.True(dialog.TrySave(path));
                    Assert.Equal(0.35, ShellFile.Read(path).Gloss, 3);

                    box.Text = "60";
                    Assert.False(dialog.Draft.IsChanged);
                    dialog.Close();
                    Assert.Equal((1, 0.6), (asked, Math.Round(dialog.Draft.Gloss, 3)));
                }
                finally
                {
                    asked = 1;
                    dialog.Close();
                }
            }, "the typed number test timed out");
        }

        [Fact]
        public void LeavingAsksOnlyForUnsavedWork()
        {
            With((folder, dispatcher) =>
            {
                int asked = 0;
                bool leave = false, closed = false;
                var dialog = new ColorwayBuilderDialog("XboxSeries", null, null)
                {
                    AskLeave = () => { asked++; return leave; },
                };
                dialog.Closed += (_, _) => closed = true;
                Hex(dialog, "shell").Text = "#C01020";
                dialog.Close();
                Assert.Equal((1, false), (asked, closed));
                Assert.True(dialog.TrySave(Path.Combine(folder, "kept.pfshell")));
                dialog.Close();
                Assert.Equal((1, true), (asked, closed));
                Assert.Null(dialog.Used);

                var untouched = new ColorwayBuilderDialog("XboxSeries", null, null) { AskLeave = () => throw new InvalidOperationException("asked") };
                untouched.Close();

                leave = true;
                closed = false;
                var dropped = new ColorwayBuilderDialog("XboxSeries", null, null) { AskLeave = () => { asked++; return leave; } };
                dropped.Closed += (_, _) => closed = true;
                dropped.NameBox.Text = "Dropped";
                dropped.Close();
                Assert.Equal((2, true), (asked, closed));
            }, "the builder leaving test timed out");
        }

        /// <summary>A card's picture is drawn on a thread of its own, which
        /// can hold the catalog's answer of the open builder while the builder
        /// closes. It finds the user's file all the same.</summary>
        [Fact]
        public void WhoeverAskedTheOpenBuilderStillFindsTheUsersFile()
        {
            With((folder, _) =>
            {
                string path = ColorwayTests.Write(folder, "mine.pfshell", ColorwayTests.Mine("Mine"));
                Assert.NotNull(UserShells.Register(path, out var fault));
                var dialog = Builder("XboxSeries");
                var held = ShellCatalog.UserShell;
                Assert.Equal("Mine", held(path)?.Name);
                dialog.Close();
                Assert.NotSame(held, ShellCatalog.UserShell);
                Assert.Equal("Mine", held(path)?.Name);
            }, "the closing builder test timed out");
        }

        /// <summary>The builder's controller wears the draft on both sides,
        /// and the catalog answers for the user's files again once the
        /// builder is closed.</summary>
        [Fact]
        public void ThePreviewWearsTheDraft()
        {
            With((_, dispatcher) =>
            {
                var before = ShellCatalog.UserShell;
                var dialog = Builder("XboxSeries");
                Hex(dialog, "shell").Text = "#C01020";
                var shown = dialog.ShowPreviewAsync();
                Until(dispatcher, () => shown.IsCompleted, "the preview was not made");
                shown.GetAwaiter().GetResult();
                foreach (var side in new[] { dialog.FrontView, dialog.BackView })
                {
                    side.Measure(new Size(360, 240));
                    side.Arrange(new Rect(0, 0, 360, 240));
                    side.UpdateLayout();
                    var picture = SceneDevice.Draw(side, 360, 240);
                    var pixels = new byte[360 * 240 * 4];
                    picture.CopyPixels(pixels, 360 * 4, 0);
                    int red = 0, any = 0;
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        if (pixels[i + 3] < 128) continue;
                        any++;
                        if (pixels[i + 2] > 60 && pixels[i + 2] > 3 * pixels[i] && pixels[i + 2] > 3 * pixels[i + 1]) red++;
                    }
                    Assert.True(any > 8000, "the controller is not in the " + side.Name + ": " + any + " pixels");
                    if (side == dialog.FrontView) Assert.True(red > any / 5, "the front is not red: " + red + " of " + any + " pixels");
                    else Assert.True(red < any / 5, "the back took the front's color: " + red + " of " + any + " pixels");
                }
                dialog.Close();
                Assert.Same(before, ShellCatalog.UserShell);
            }, "the builder preview test timed out");
        }
    }
}
