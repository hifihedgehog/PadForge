using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PadForge.Common;
using PadForge.Common.Input.KeyboardScreens;
using PadForge.Engine.Common.BlissBox;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The device screens draw a profile's name as large as fits: the VMU,
    /// the keyboard screens and the Flydigi screen share one fit. A name too
    /// long for the screen at the smallest size was drawn at that size from
    /// the top anyway, and its lower lines ran past the screen's bottom edge,
    /// cut through their letters. It now keeps the lines that fit and ends
    /// in an ellipsis.
    /// </summary>
    public class ScreenTextFitTests
    {
        private static void RunSta(Action body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(30000), "STA test body timed out");
            if (failure != null) throw failure;
        }

        [Fact]
        public void ANameTooLongForTheScreen_StaysInsideIt() => RunSta(() =>
        {
            string words = string.Join(" ", Enumerable.Repeat("Profile", 38));
            Assert.True(words.Length >= 300);
            string word = new string('W', 300);

            // Positive control: a short name fits at a size above the floor.
            var shortName = DreamcastScreenService.FitText("Racing");
            Assert.True(shortName.Height <= BlissBoxScreen.Height);
            Assert.True(shortName.Extent > 0);

            var vmu = DreamcastScreenService.FitText(words);
            Assert.True(vmu.Height <= BlissBoxScreen.Height,
                $"the VMU's name is {vmu.Height:0.#} high on a screen {BlissBoxScreen.Height} high");
            var vmuWord = DreamcastScreenService.FitText(word);
            Assert.True(vmuWord.Height <= BlissBoxScreen.Height,
                $"the VMU's one-word name is {vmuWord.Height:0.#} high on a screen {BlissBoxScreen.Height} high");

            // The Flydigi screen's text box: 160 by 80 less a margin of 8.
            var flydigi = KeyboardScreenRenderer.FitText(words + " " + words, Brushes.White, 144, 64);
            Assert.True(flydigi.Height <= 64, $"the Flydigi screen's name is {flydigi.Height:0.#} high in a box 64 high");
        });

        /// <summary>The size is the largest that fits. It was found by
        /// laying the text out at every size from the box's height down, and
        /// that count is the measure here.</summary>
        [Fact]
        public void TheSize_IsTheLargestThatFits() => RunSta(() =>
        {
            int whole = 0, cut = 0;
            foreach (var (width, height) in new[] { (48.0, 32.0), (128.0, 40.0), (144.0, 64.0), (216.0, 114.0), (288.0, 216.0) })
                foreach (string text in new[]
                {
                    "Racing", "12:34", "Racing at Night", "A Rather Long Profile Name", "Supercalifragilisticexpialidocious",
                    "Rennspiel f\u00fcr das lange Wochenende mit Freunden", new string('W', 300), string.Join(" ", Enumerable.Repeat("Profile", 38)),
                })
                {
                    FormattedText counted = null;
                    for (double size = height; size >= 6 && counted == null; size -= 1)
                    {
                        var tried = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            new Typeface(TextFaces.Screen, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, Brushes.White, 1.0)
                        {
                            MaxTextWidth = width,
                            TextAlignment = TextAlignment.Center,
                        };
                        if (tried.MinWidth <= width && tried.Height <= height) counted = tried;
                    }
                    var found = KeyboardScreenRenderer.FitText(text, Brushes.White, width, height);
                    string where = $"'{text}' in {width} by {height}";
                    if (counted == null)
                    {
                        cut++;
                        Assert.True(found.Trimming == TextTrimming.CharacterEllipsis && found.Height <= height, where);
                        continue;
                    }
                    whole++;
                    Assert.True(found.Baseline == counted.Baseline && found.Height == counted.Height && found.Width == counted.Width,
                        $"{where}: baseline {found.Baseline} against {counted.Baseline}");
                }
            Assert.True(whole > 20 && cut > 3, $"{whole} whole, {cut} cut");
            Assert.Null(KeyboardScreenRenderer.FitText("Racing", Brushes.White, 48, 5));
        });

        /// <summary>A profile from somebody else can hold a name of any
        /// length, and WPF needs about a second to lay out a million
        /// characters. A device screen, the Screen Overlay and a menu's label
        /// lay out a thousand at most.</summary>
        [Fact]
        public void AVeryLongName_IsCutBeforeItIsLaidOut() => RunSta(() =>
        {
            string name = string.Concat(Enumerable.Repeat("Racing ", 30000));
            Assert.Equal(TextFaces.MostShown, KeyboardScreenRenderer.FitText(name, Brushes.White, 288, 216).Text.Length);
            Assert.Equal(TextFaces.MostShown, ScreenOverlayContentView.FitText(name, new Size(800, 480), 1.0).Text.Text.Length);

            var window = new MenuOverlayWindow();
            try
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(MenuOverlayWindow).GetMethod("RefreshThemeBrushes", flags).Invoke(window, null);
                var menu = new MenuDefinitionEntry { Kind = MenuKind.Grid, CellCount = 1, ShowLabels = true, ScalePercent = 100, OpacityPercent = 100 };
                menu.Items.Add(new MenuItemDefinition { Index = 0, Label = name });
                typeof(MenuOverlayWindow).GetMethod("BuildGrid", flags).Invoke(window, new object[] { menu });
                var label = Assert.Single(((Canvas)window.FindName("MenuCanvas")).Children.OfType<TextBlock>());
                Assert.Equal(TextFaces.MostShown, label.Text.Length);
            }
            finally { window.Close(); }

            // A name people give is whole. A longer text says that it goes
            // on, and a pair is never halved.
            Assert.Equal("Racing", TextFaces.Shown("Racing"));
            Assert.Null(TextFaces.Shown(null));
            string most = new string('W', TextFaces.MostShown);
            Assert.Same(most, TextFaces.Shown(most));
            Assert.Equal(new string('W', TextFaces.MostShown - 1) + "\u2026", TextFaces.Shown(most + "W"));
            Assert.Equal(new string('W', TextFaces.MostShown - 2) + "\u2026",
                TextFaces.Shown(new string('W', TextFaces.MostShown - 2) + "\U0001F6EC" + "W"));
        });
    }
}
