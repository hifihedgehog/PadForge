using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.Sound;
using PadForge.Resources.Strings;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.Views;

namespace PadForge.Tests
{
    /// <summary>
    /// What can be set in the window that shows another PC for its sound, and for
    /// HDR. The flyouts lie in a window off every display, which nothing
    /// activates.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WatchWindowSettingsTests
    {
        private const string Headphones = "{0.0.0.00000000}.{aa}", Speakers = "{0.0.0.00000000}.{bb}";

        private static Strings S => Strings.Instance;

        private sealed class Rig : IDisposable
        {
            public readonly WatchOutputs Outputs = new();
            public readonly WatchWindow Window;
            public readonly Dispatcher Dispatcher;
            private Window _ground;

            public Rig(Dispatcher dispatcher)
            {
                Dispatcher = dispatcher;
                Window = new WatchWindow("Living Room", new RemotePlayView(), 100, (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate), outputs: Outputs);
                Window.Open(null, null);
            }

            public WatchSession Session => Window.Session;

            /// <summary>How the headphones are heard.</summary>
            public SoundShape Shape => Outputs.ShapeOf(Headphones);
            public List<EqBand> Bands => EqBandCodec.Decode(Shape.EqBands);

            /// <summary>Lays a flyout out on so much room.</summary>
            public T Open<T>(T flyout, double width = 2000, double height = 2000) where T : UserControl
            {
                _ground?.Close();
                (flyout.DataContext, flyout.HorizontalAlignment, flyout.VerticalAlignment) = (Session, HorizontalAlignment.Left, VerticalAlignment.Top);
                _ground = new Window
                {
                    Content = new Border { Width = width, Height = height, Child = flyout }, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None,
                    Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
                };
                _ground.Show();
                Settle();
                return flyout;
            }

            public void Settle() => PageRenderDump.Settle(Dispatcher);

            public string Focused => FocusManager.GetFocusedElement(_ground) is DependencyObject at ? AutomationProperties.GetAutomationId(at) : null;

            public void Dispose()
            {
                _ground?.Close();
                Window.Close();
            }
        }

        private static void Run(Action<Rig> test) => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            using var rig = new Rig(dispatcher);
            test(rig);
        }, TimeSpan.FromMinutes(3), "the test of the watching window's settings timed out");

        /// <summary>All controls that the user has, from top to bottom.</summary>
        private static IEnumerable<FrameworkElement> Controls(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is UIElement { IsVisible: false }) continue;
                if (child is ButtonBase or RangeBase or Selector or TextBox && ((FrameworkElement)child).TemplatedParent is not (ScrollViewer or ScrollBar)) yield return (FrameworkElement)child;
                else foreach (var below in Controls(child)) yield return below;
            }
        }

        private static T Find<T>(DependencyObject root, string id, int at = 0) where T : FrameworkElement
            => (T)Controls(root).Where(c => AutomationProperties.GetAutomationId(c) == id).ElementAt(at);

        private static void Click(DependencyObject root, string id, int at = 0)
        {
            var button = Find<ButtonBase>(root, id, at);
            if (button is ToggleButton toggle) toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, toggle is RadioButton || toggle.IsChecked != true);
            else ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
        }

        /// <summary>Types a number and presses Enter.</summary>
        private static void Type(DependencyObject root, string id, string text)
        {
            var box = Find<TextBox>(root, id);
            box.Text = text;
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }

        // ─────────────────────────────────────────────
        //  The sound
        // ─────────────────────────────────────────────

        /// <summary>Each control of the flyout sets its value for the output that
        /// plays, and the speaker hears of it each time. Each reset takes back its
        /// own.</summary>
        [Fact]
        public void EachControl_ChangesTheSound() => Run(rig =>
        {
            int heard = 0;
            rig.Session.Output.Reshaped += () => heard++;
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            var flyout = rig.Open(new WatchSoundSettings());

            Find<Slider>(flyout, "Watch_Sound_Volume").Value = 40;
            Assert.Equal(40, rig.Session.Volume);
            Type(flyout, "Watch_Sound_VolumeNumber", "55");
            Assert.Equal((55, 55.0), (rig.Session.Volume, Find<Slider>(flyout, "Watch_Sound_Volume").Value));
            foreach (var (id, channels) in new[] { ("71", 8), ("Stereo", 2), ("51", 6), ("Automatic", 0) })
            {
                Click(flyout, "Watch_Channels_" + id);
                Assert.Equal((channels, channels), (rig.Session.Channels, rig.Session.View.Channels));
            }
            Assert.Equal((0, null), (heard, rig.Outputs.Save()));

            void Sets(string what, Action act, Func<bool> isSo)
            {
                heard = 0;
                act();
                rig.Settle();
                Assert.True(isSo(), what);
                Assert.True(heard > 0, what + " is not heard");
            }
            void Slides(string id, double to, Func<double> value, string typed, double comes, double otherwise)
            {
                Sets(id, () => Find<Slider>(flyout, id).Value = to, () => value() == to);
                Sets(id + "Number", () => Type(flyout, id + "Number", typed), () => value() == comes && Find<Slider>(flyout, id).Value == comes);
                Sets(id + "_Reset", () => Click(flyout, id + "_Reset"), () => value() == otherwise);
            }

            Sets("the equalizer", () => Click(flyout, "Watch_Eq"), () => rig.Shape.EqEnabled);
            Slides("Watch_Eq_Preamp", -6.5, () => rig.Shape.EqPreampDb, "-99", -30, 0);
            Sets("a band", () => Click(flyout, "Watch_Eq_Add"), () => rig.Bands.Count == 1);
            var usual = rig.Bands[0];
            EqBand Band() => rig.Bands.Single();
            foreach (var (field, act, isSo, isUsual) in new (string, Action, Func<bool>, Func<bool>)[]
            {
                ("On", () => Click(flyout, "Watch_Eq_Band_On"), () => !Band().Enabled, () => Band().Enabled),
                ("Type", () => Find<ComboBox>(flyout, "Watch_Eq_Band_Type").SelectedItem = EqBandType.LowShelf, () => Band().Type == EqBandType.LowShelf, () => Band().Type == usual.Type),
                ("Frequency", () => Type(flyout, "Watch_Eq_Band_Frequency", "250"), () => Band().FrequencyHz == 250, () => Band().FrequencyHz == usual.FrequencyHz),
                ("Gain", () => Type(flyout, "Watch_Eq_Band_Gain", "-4.5"), () => Band().GainDb == -4.5f, () => Band().GainDb == usual.GainDb),
                ("Q", () => Type(flyout, "Watch_Eq_Band_Q", "2"), () => Band().Q == 2, () => Band().Q == usual.Q),
            })
            {
                Sets("the band's " + field, act, isSo);
                Sets("the reset of " + field, () => Click(flyout, "Watch_Eq_Band_" + field + "_Reset"), isUsual);
            }
            Sets("another band", () => Click(flyout, "Watch_Eq_Add"), () => rig.Bands.Count == 2);
            Sets("one band less", () => Click(flyout, "Watch_Eq_Band_Remove"), () => rig.Bands.Count == 1);
            Sets("no band", () => Click(flyout, "Watch_Eq_Clear"), () => rig.Bands.Count == 0);
            Sets("a profile", () => rig.Session.Output.Shape.ImportText("Preamp: -5.5 dB\nFilter 1: ON PK Fc 120 Hz Gain 3.0 dB Q 0.7", "Notes"), () => rig.Bands.Count == 1 && rig.Shape.EqPreampDb == -5.5);
            Sets("no equalizer", () => Click(flyout, "Watch_Eq_Reset"), () => !rig.Shape.EqEnabled && rig.Bands.Count == 0 && rig.Shape.EqPreampDb == 0);

            var crossfeed = Find<ComboBox>(flyout, "Watch_Crossfeed");
            Assert.Equal(10, crossfeed.Items.Count);
            for (int level = 9; level > 0; level--)
            {
                int now = level;
                Sets("crossfeed " + level, () => crossfeed.SelectedIndex = now, () => rig.Shape.CrossfeedLevel == now);
                Assert.Equal(level == 9, Controls(flyout).Any(c => AutomationProperties.GetAutomationId(c) == "Watch_Crossfeed_Cut"));
            }
            Sets("crossfeed by hand", () => crossfeed.SelectedIndex = 9, () => rig.Shape.CrossfeedLevel == 9);
            Slides("Watch_Crossfeed_Cut", 950, () => rig.Shape.CrossfeedCutHz, "9000", 2000, 700);
            Slides("Watch_Crossfeed_Feed", 7.5, () => rig.Shape.CrossfeedFeedDb, "3.3", 3.3, 4.5);
            Sets("no crossfeed", () => Click(flyout, "Watch_Crossfeed_Reset"), () => rig.Shape.CrossfeedLevel == 0);

            Slides("Watch_Limiter_Ceiling", 60, () => rig.Shape.LimiterCeiling, "1", 5, 98);
            Sets("no limiter", () => Click(flyout, "Watch_Limiter"), () => !rig.Shape.LimiterEnabled);
            Assert.DoesNotContain(Controls(flyout), c => AutomationProperties.GetAutomationId(c) == "Watch_Limiter_Ceiling");
            Sets("the limiter", () => Click(flyout, "Watch_Limiter_Reset"), () => rig.Shape.LimiterEnabled);
            Assert.Equal([Headphones], rig.Outputs.Save().Select(o => o.Id));
        });

        /// <summary>Without an output there is nothing to keep, and a line says when
        /// there is. The flyout that is open follows the output that plays, with its
        /// name and its settings. Crossfeed is for two channels, so an output with
        /// more does without.</summary>
        [Fact]
        public void TheFlyout_FollowsTheOutput() => Run(rig =>
        {
            rig.Outputs.Keep(Speakers, "Speakers", new() { EqEnabled = true, EqBands = EqBandCodec.Encode([new EqBand()]), CrossfeedLevel = 9, LimiterCeiling = 70 });
            var flyout = rig.Open(new WatchSoundSettings());
            string[] Ids() => [.. Controls(flyout).Select(AutomationProperties.GetAutomationId)];
            string[] always = ["Watch_Sound_Volume", "Watch_Sound_VolumeNumber", "Watch_Channels_Automatic", "Watch_Channels_Stereo", "Watch_Channels_51", "Watch_Channels_71"];
            Assert.Equal(always, Ids());
            Assert.Equal(("More settings show here while sound plays.", AutomationHeadingLevel.None), (flyout.OutputName.Text, AutomationProperties.GetHeadingLevel(flyout.OutputName)));

            rig.Session.Output.Take(Headphones, "Headphones (WH-1000XM5)", 2);
            rig.Settle();
            Assert.Equal(("Settings for Headphones (WH-1000XM5)", AutomationHeadingLevel.Level2), (flyout.OutputName.Text, AutomationProperties.GetHeadingLevel(flyout.OutputName)));
            Assert.Equal([.. always, "Watch_Eq", "Watch_Eq_Reset", "Watch_Crossfeed", "Watch_Crossfeed_Reset", "Watch_Limiter", "Watch_Limiter_Reset",
                "Watch_Limiter_Ceiling", "Watch_Limiter_CeilingNumber", "Watch_Limiter_Ceiling_Reset"], Ids());
            Assert.Equal((0, true, 98.0), (Find<ComboBox>(flyout, "Watch_Crossfeed").SelectedIndex, Find<ComboBox>(flyout, "Watch_Crossfeed").IsEnabled, Find<Slider>(flyout, "Watch_Limiter_Ceiling").Value));

            rig.Session.Output.Take(Speakers, "Speakers", 8);
            rig.Settle();
            Assert.Equal("Settings for Speakers", flyout.OutputName.Text);
            Assert.Equal((true, 9, false, false, 70.0), (Find<CheckBox>(flyout, "Watch_Eq").IsChecked, Find<ComboBox>(flyout, "Watch_Crossfeed").SelectedIndex, Find<ComboBox>(flyout, "Watch_Crossfeed").IsEnabled,
                Find<Slider>(flyout, "Watch_Crossfeed_Cut").IsEnabled, Find<Slider>(flyout, "Watch_Limiter_Ceiling").Value));
            Assert.Contains("Watch_Eq_Band_Frequency", Ids());
        });

        /// <summary>A number that was typed counts with Enter and when the flyout
        /// goes, which it does without its box having lost the focus. A word is no
        /// number, and changes nothing.</summary>
        [Fact]
        public void ATypedNumber_Counts() => Run(rig =>
        {
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            var flyout = rig.Open(new WatchSoundSettings());
            var box = Find<TextBox>(flyout, "Watch_Limiter_CeilingNumber");
            Type(flyout, "Watch_Limiter_CeilingNumber", "loud");
            Assert.Null(rig.Outputs.Save());
            box.Text = "64";
            Assert.Null(rig.Outputs.Save());
            flyout.Visibility = Visibility.Collapsed;
            Assert.Equal(64, rig.Shape.LimiterCeiling);
        });

        /// <summary>A screen reader and an assistant find each control by its name,
        /// and an assistant by its ID. Each band says which one it is.</summary>
        [Fact]
        public void EveryControl_HasANameAndAnId() => Run(rig =>
        {
            rig.Outputs.Keep(Headphones, "Headphones", new() { EqEnabled = true, EqBands = EqBandCodec.Encode([new EqBand { FrequencyHz = 120, Type = EqBandType.LowShelf }]), CrossfeedLevel = 9 });
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            var flyout = rig.Open(new WatchSoundSettings());
            var controls = Controls(flyout).ToList();
            Assert.Equal(39, controls.Count);
            Assert.Empty(controls.Where(c => string.IsNullOrEmpty(UIElementAutomationPeer.CreatePeerForElement(c)?.GetName())).Select(AutomationProperties.GetAutomationId));
            var ids = controls.Select(AutomationProperties.GetAutomationId).ToList();
            Assert.All(ids, id => Assert.StartsWith("Watch_", id));
            Assert.Equal(ids.Distinct(), ids);
            Assert.Equal("Low Shelf 120 Hz", AutomationProperties.GetName(flyout.BandList.ItemContainerGenerator.ContainerFromIndex(0)));
            // The list of a closed box says what is picked, and not a type's name.
            Assert.Equal([S.Pad_Audio_Crossfeed_Off, S.Pad_Audio_Crossfeed_Low + " 360 Hz · 6.0 dB"], Find<ComboBox>(flyout, "Watch_Crossfeed").Items.Cast<object>().Take(2).Select(c => c.ToString()));
        });

        /// <summary>Tab goes through all controls from top to bottom, one line
        /// after the other, and each one comes into sight, in the smallest window
        /// too. The curve is for the mouse, so it is no stop.</summary>
        [Theory]
        [InlineData(2000, 2000)]
        [InlineData(460, 280)]
        public void TheKeyboard_GoesThroughAllOfIt(double width, double height) => Run(rig =>
        {
            rig.Outputs.Keep(Headphones, "Headphones", new() { EqEnabled = true, EqBands = EqBandCodec.Encode([new EqBand(), new EqBand()]), CrossfeedLevel = 9 });
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            var flyout = rig.Open(new WatchSoundSettings(), width, height);
            var band = new[] { "On", "On_Reset", "Type", "Type_Reset", "Frequency", "Frequency_Reset", "Gain", "Gain_Reset", "Q", "Q_Reset", "Remove" }.Select(field => "Watch_Eq_Band_" + field).ToList();
            string[] expected =
            [
                "Watch_Sound_Volume", "Watch_Sound_VolumeNumber", "Watch_Channels_Automatic", "Watch_Channels_Stereo", "Watch_Channels_51", "Watch_Channels_71",
                "Watch_Eq", "Watch_Eq_Reset", "Watch_Eq_Preamp", "Watch_Eq_PreampNumber", "Watch_Eq_Preamp_Reset", .. band, .. band,
                "Watch_Eq_Add", "Watch_Eq_ImportFile", "Watch_Eq_Import", "Watch_Eq_Clear",
                "Watch_Crossfeed", "Watch_Crossfeed_Reset", "Watch_Crossfeed_Cut", "Watch_Crossfeed_CutNumber", "Watch_Crossfeed_Cut_Reset",
                "Watch_Crossfeed_Feed", "Watch_Crossfeed_FeedNumber", "Watch_Crossfeed_Feed_Reset",
                "Watch_Limiter", "Watch_Limiter_Reset", "Watch_Limiter_Ceiling", "Watch_Limiter_CeilingNumber", "Watch_Limiter_Ceiling_Reset",
            ];
            Assert.Equal(expected, Controls(flyout).Select(AutomationProperties.GetAutomationId));

            var stops = new List<string>();
            flyout.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            for (int i = 0; i < expected.Length; i++)
            {
                rig.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var at = (FrameworkElement)FocusManager.GetFocusedElement(Window.GetWindow(flyout));
                stops.Add(rig.Focused);
                var place = at.TransformToVisual(flyout.Scroll).TransformBounds(new Rect(0, 0, at.ActualWidth, at.ActualHeight));
                Assert.True(place.Top > -1 && place.Bottom < flyout.Scroll.ViewportHeight + 1 && place.Left > -1 && place.Right < flyout.Scroll.ViewportWidth + 1, $"{rig.Focused} at {place}");
                at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            }
            Assert.Equal(expected, stops);
        });

        /// <summary>A band goes with the button that removes it. The keyboard goes
        /// on at the next band, and after the last one at the button that makes a
        /// new one.</summary>
        [Fact]
        public void ABandThatGoes_LeavesTheKeyboardAtTheNext() => Run(rig =>
        {
            rig.Outputs.Keep(Headphones, "Headphones", new() { EqEnabled = true, EqBands = EqBandCodec.Encode([.. new[] { 100f, 200, 300 }.Select(hz => new EqBand { FrequencyHz = hz })]) });
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            var flyout = rig.Open(new WatchSoundSettings());
            string Goes(int at)
            {
                Find<ButtonBase>(flyout, "Watch_Eq_Band_Remove", at).Focus();
                Click(flyout, "Watch_Eq_Band_Remove", at);
                rig.Settle();
                var focused = (FrameworkElement)FocusManager.GetFocusedElement(Window.GetWindow(flyout));
                return rig.Focused + " " + (focused.DataContext as ViewModels.EqBandVm)?.FrequencyHz;
            }
            Assert.Equal("Watch_Eq_Band_Remove 300", Goes(1));
            Assert.Equal("Watch_Eq_Band_Remove 100", Goes(1));
            Assert.Equal("Watch_Eq_Add ", Goes(0));
        });

        /// <summary>The flyout is as wide as the fields of a band want to be, and no
        /// wider than its room. In the smallest window the fields need two lines,
        /// with their names over them. It scrolls up and down and never
        /// sideways.</summary>
        [Fact]
        public void TheFlyout_FitsASmallWindow() => Run(rig =>
        {
            rig.Outputs.Keep(Headphones, "Headphones", new() { EqEnabled = true, EqBands = EqBandCodec.Encode([new EqBand(), new EqBand()]), CrossfeedLevel = 9 });
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            string[] Names(DependencyObject root) => [.. Descendants<TextBlock>(root).Where(t => t.IsVisible && t.Text == S.Pad_Audio_EqCol_Gain).Select(t => t.Text)];
            var wide = rig.Open(new WatchSoundSettings());
            Assert.InRange(wide.ActualWidth, 633, 636); // 600 for the bands, and the pixels decide on the edges
            Assert.Equal((false, 0.0, 1), (wide.IsNarrow, wide.Scroll.ScrollableHeight, Names(wide).Length));
            var small = rig.Open(new WatchSoundSettings(), 460, 280);
            Assert.Equal((460.0, 280.0, true, 2), (small.ActualWidth, small.ActualHeight, small.IsNarrow, Names(small).Length));
            Assert.True(small.Scroll.ScrollableHeight > 0);
            Assert.Equal((0.0, false), (small.Scroll.ScrollableWidth, small.Scroll.Focusable));
            Assert.All(Controls(small), control => Assert.InRange(control.TranslatePoint(new Point(control.ActualWidth, 0), small).X, 0, 460));
            // Nothing changes its place sideways when rows go.
            double At(DependencyObject root) => Find<CheckBox>(root, "Watch_Limiter").TranslatePoint(default, wide).X;
            wide = rig.Open(new WatchSoundSettings());
            double before = At(wide), width = wide.ActualWidth;
            (rig.Session.Output.Shape.EqEnabled, rig.Session.Output.Shape.CrossfeedLevel) = (false, 0);
            rig.Settle();
            Assert.Equal((width, before), (wide.ActualWidth, At(wide)));
        });

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T one) yield return one;
                foreach (var below in Descendants<T>(child)) yield return below;
            }
        }

        /// <summary>What an import did stands below its buttons, and a screen reader
        /// reads it. The flyout is a window of its own without a parent, so that
        /// its keys stay in it. The line finds the window that the user works with
        /// all the same.</summary>
        [Fact]
        public void TheImport_SaysWhatItDid() => Run(rig =>
        {
            rig.Session.Output.Take(Headphones, "Headphones", 2);
            rig.Session.Output.Shape.EqEnabled = true;
            foreach (var bar in new[] { rig.Window.Strip, rig.Window.Bar })
            {
                bar.DataContext = rig.Session; // the full screen's has it while it shows
                bar.SoundSettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var inPopup = ((Panel)bar.Flyout.Child).Children.OfType<WatchSoundSettings>().Single();
                Assert.Equal((null, rig.Window), (bar.Flyout.Parent, LiveText.WindowOf(inPopup.ImportStatus)));
                Assert.Same(rig.Session, inPopup.DataContext);
            }
            var flyout = rig.Open(new WatchSoundSettings());
            Assert.Equal((Visibility.Collapsed, AutomationLiveSetting.Polite), (flyout.ImportStatus.Visibility, AutomationProperties.GetLiveSetting(flyout.ImportStatus)));
            rig.Session.Output.Shape.ImportText("no profile", "Notes");
            rig.Settle();
            Assert.Equal((Visibility.Visible, S.Pad_Audio_EqImport_NoFilters), (flyout.ImportStatus.Visibility, flyout.ImportStatus.Text));
            // Another output has nothing to say of it.
            rig.Session.Output.Take(Speakers, "Speakers", 2);
            Assert.Equal(Visibility.Collapsed, flyout.ImportStatus.Visibility);
        });

        // ─────────────────────────────────────────────
        //  HDR
        // ─────────────────────────────────────────────

        /// <summary>HDR is on until the user turns it off. While a picture shows
        /// without it, one line says what it waits for: this PC's display first, and
        /// then the other PC. Without the wish for it, and without a picture, there
        /// is nothing to say.</summary>
        [Fact]
        public void Hdr_SaysWhatItWaitsFor() => Run(rig =>
        {
            const string NotHere = "This PC’s display does not show HDR now.", NotThere = "Living Room sends no HDR now. Its display has to show HDR, and the codec has to be HEVC.";
            (bool Here, bool Shows)? now = null;
            rig.Session.HdrNow = () => now;
            var flyout = rig.Open(new WatchPictureSettings());
            var hdr = Find<CheckBox>(flyout, "Watch_Hdr");
            void Is((bool, bool)? so, string note)
            {
                now = so;
                rig.Session.RefreshText();
                Assert.Equal((note, note == null ? Visibility.Collapsed : Visibility.Visible), (rig.Session.HdrNote, flyout.HdrNote.Visibility));
            }
            Assert.Equal((true, true, true), (hdr.IsChecked, rig.Session.Hdr, rig.Session.View.Hdr));
            Is(null, null);
            Is((false, false), NotHere);
            Is((true, true), null);
            Is((true, false), NotThere);
            int kept = 0;
            rig.Session.Picked += () => kept++;
            hdr.IsChecked = false;
            Assert.Equal((false, null, 1), (rig.Session.View.Hdr, rig.Session.HdrNote, kept));
            // Turned on, it is given until the next look to come.
            hdr.IsChecked = true;
            Assert.Equal((true, null, 2), (rig.Session.View.Hdr, rig.Session.HdrNote, kept));
            Is((true, false), NotThere);
        });

        /// <summary>The line follows the display and the other PC once a second
        /// while the flyout is open, whatever quality is picked.</summary>
        [Fact]
        public void Hdr_IsLookedAtWhileTheFlyoutIsOpen() => Run(rig =>
        {
            int looks = 0;
            rig.Session.HdrNow = () => { looks++; return (true, looks > 1); };
            rig.Session.SettingsShow = true;
            Assert.Equal(1, looks);
            Assert.NotNull(rig.Session.HdrNote);
            rig.Settle();
            Assert.True(looks > 1);
            Assert.Null(rig.Session.HdrNote);
            rig.Session.SettingsShow = false;
            int before = looks;
            rig.Settle();
            Assert.Equal(before, looks);
        });
    }
}
