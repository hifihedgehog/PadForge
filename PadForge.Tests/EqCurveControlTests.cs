using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Themes;
using PadForge.Controls;
using PadForge.Engine.Sound;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The graphic EQ's curve (#347): its grid labels are laid out at the
    /// control's own scale and take the theme's text color as the theme
    /// changes.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class EqCurveControlTests
    {
        private static void Sta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(30000), "the test timed out");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private sealed class CountingCurve : EqCurveControl
        {
            public int Renders;

            protected override void OnRender(DrawingContext dc)
            {
                Renders++;
                base.OnRender(dc);
            }
        }

        /// <summary>A label's text is laid out for the pixels per DIP of the
        /// display the control is on, never a fixed 125 percent.</summary>
        [Fact]
        public void ALabel_IsLaidOutAtTheControlsOwnScale()
        {
            Sta(() =>
            {
                var curve = new EqCurveControl();
                var text = typeof(EqCurveControl).GetMethod("Text", BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(text);
                var label = (FormattedText)text.Invoke(text.IsStatic ? null : curve, new object[] { "20", Brushes.Gray, 12.0 });
                Assert.Equal(VisualTreeHelper.GetDpi(curve).PixelsPerDip, label.PixelsPerDip);
            });
        }

        /// <summary>A theme change swaps the text brush the labels take, and the
        /// curve draws again with the new one, with no band edited.</summary>
        [Fact]
        public void AThemeChange_DrawsTheLabelsAgain()
        {
            Sta(() =>
            {
                var curve = new CountingCurve();
                var host = new Grid { Width = 400, Height = 200 };
                host.Resources["TextFillColorTertiaryBrush"] = Brushes.Red;
                host.Children.Add(curve);
                host.Measure(new Size(400, 200));
                host.Arrange(new Rect(0, 0, 400, 200));
                host.UpdateLayout();
                int before = curve.Renders;
                Assert.True(before > 0);

                host.Resources["TextFillColorTertiaryBrush"] = Brushes.Blue;
                host.UpdateLayout();
                Assert.True(curve.Renders > before, "the curve did not draw again on the theme's new brush");
            });
        }

        /// <summary>A session's bands live longer than a flyout that draws them,
        /// and they do not hold its curve. One that nobody shows any more goes,
        /// with the whole flyout around it.</summary>
        [Fact]
        public void ACurveThatNobodyShows_IsLetGo()
        {
            Sta(() =>
            {
                var bands = new ObservableCollection<EqBandVm> { new(new EqBand { GainDb = 3 }) };
                var curve = Drawn(bands);
                for (int i = 0; i < 20 && curve.IsAlive; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
                Assert.False(curve.IsAlive, "the bands still hold the curve");
                Assert.Equal(2, bands.Count);
            });

            [MethodImpl(MethodImplOptions.NoInlining)]
            static WeakReference Drawn(ObservableCollection<EqBandVm> bands)
            {
                var curve = new EqCurveControl { Bands = bands };
                bands.Add(new EqBandVm(new EqBand()));
                return new WeakReference(curve);
            }
        }

        /// <summary>A curve is drawn again at each change of its bands, of one
        /// that came later too, and at none of a band that has left.</summary>
        [Fact]
        public void AChangeOfItsBands_DrawsTheCurveAgain()
        {
            Sta(() =>
            {
                EqBandVm first = new(new EqBand { GainDb = 3 }), second = new(new EqBand());
                var bands = new ObservableCollection<EqBandVm> { first };
                var curve = new CountingCurve { Bands = bands };
                var host = new Grid { Width = 400, Height = 200, Children = { curve } };
                host.Measure(new Size(400, 200));
                host.Arrange(new Rect(0, 0, 400, 200));
                host.UpdateLayout();
                bool Draws(Action change)
                {
                    // A curve that is shown hears of its bands however often memory is cleaned up.
                    GC.Collect();
                    int before = curve.Renders;
                    change();
                    host.UpdateLayout();
                    return curve.Renders > before;
                }
                Assert.True(Draws(() => first.GainDb = 6));
                Assert.True(Draws(() => bands.Add(second)));
                Assert.True(Draws(() => second.FrequencyHz = 500));
                Assert.True(Draws(() => bands.Remove(first)));
                Assert.False(Draws(() => first.GainDb = 1));
                Assert.True(Draws(() => curve.Bands = new ObservableCollection<EqBandVm> { first }));
                Assert.False(Draws(() => second.GainDb = 1));
                Assert.False(Draws(bands.Clear));
                Assert.True(Draws(() => first.Q = 2));
            });
        }

        /// <summary>The labels of the frequencies never touch. In the sound
        /// settings of a small window the last two stood in each other, and the
        /// last one is left out there.</summary>
        [Theory]
        [InlineData(600, "20 50 100 200 500 1k 2k 5k 10k 20k")]
        [InlineData(426, "20 50 100 200 500 1k 2k 5k 10k")]
        public void TheLabelsOfTheFrequenciesStandApart(double width, string expected)
        {
            Sta(() =>
            {
                var curve = new EqCurveControl();
                curve.Measure(new Size(width, 190));
                curve.Arrange(new Rect(0, 0, width, 190));
                static IEnumerable<GlyphRunDrawing> Glyphs(Drawing drawing) => drawing switch
                {
                    DrawingGroup group => group.Children.SelectMany(Glyphs),
                    GlyphRunDrawing glyphs => new[] { glyphs },
                    _ => Array.Empty<GlyphRunDrawing>(),
                };
                // The lowest row, without the one of -24 dB, which the curve's edge cuts off.
                var labels = Glyphs(VisualTreeHelper.GetDrawing(curve)).Where(g => g.Bounds.Top is > 160 and < 190).OrderBy(g => g.Bounds.Left).ToList();
                Assert.Equal(expected, string.Join(" ", labels.Select(g => string.Concat(g.GlyphRun.Characters))));
                Assert.All(labels.Zip(labels.Skip(1)), pair => Assert.True(pair.First.Bounds.Right + 2 < pair.Second.Bounds.Left));
            });
        }

        private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        /// <summary>The grid is seen on its field and the ring of a band that is
        /// off stands out from it in every theme, the theme is read again when
        /// it changes, and the dark one looks as it always has. The curve drew
        /// light lines and a white ring on any ground, so a light theme showed
        /// neither.</summary>
        [Fact]
        public void EveryTheme_ShowsTheGridAndABandThatIsOff()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var (on, contrast) = (ThemeManager.HighContrastOn, EmberTheme.Contrast);
                // The card the curve stands on, one band that is off at 1 kHz and +12 dB.
                var curve = new EqCurveControl
                {
                    Bands = new() { new EqBandVm(new EqBand { Enabled = false, FrequencyHz = 1000, GainDb = 12, Q = 1 }) },
                };
                var card = new Border { Width = 600, Height = 240, Child = curve };
                card.SetResourceReference(Border.BackgroundProperty, "SteelPaneBrush");
                // Loaded, so a change of theme reaches it as in the program.
                var host = new Window
                {
                    Style = null, Content = card, WindowStyle = WindowStyle.None, SizeToContent = SizeToContent.WidthAndHeight,
                    ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000,
                };
                host.Show();

                // The grid's line of 200 Hz and the ring's left edge, each against the field beside it.
                (double Grid, double Ring, Color Line) Seen()
                {
                    dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var picture = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32);
                    picture.Render(card);
                    Color At(double x, double y)
                    {
                        var pixel = new byte[4];
                        picture.CopyPixels(new Int32Rect((int)x, (int)y, 1, 1), pixel, 4, 0);
                        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
                    }
                    double line = 200, ring = Math.Log10(1000 / 20.0) / 3 * 600 - 6;
                    return (ThemeColor.Contrast(At(line, 40), At(line + 4, 40)), ThemeColor.Contrast(At(ring, 60), At(ring - 8, 50)), At(line, 40));
                }

                try
                {
                    ThemeManager.Apply(2, null);
                    var dark = Seen();
                    Assert.True(dark.Grid > 1.15 && dark.Ring > 3, $"dark: grid {dark.Grid:0.00}, ring {dark.Ring:0.00}");
                    var look = EqCurveControl.Look;
                    Assert.Equal("#30000000 #38C8C8C8 #70C8C8C8 #FFFFFFFF",
                        string.Join(" ", look.Field, look.Grid.Brush, look.Zero.Brush, look.Ring.Brush));

                    ThemeManager.Apply(1, null);
                    var light = Seen();
                    Assert.True(light.Grid > 1.5 && light.Ring > 3, $"light: grid {light.Grid:0.00}, ring {light.Ring:0.00}");

                    // Windows' Desert and Night Sky.
                    foreach (var (window, text, gray, highlight) in new[] { ("#FFFAEF", "#3D3D3D", "#676767", "#903909"), ("#000000", "#FFFFFF", "#A6A6A6", "#D6B4FD") })
                    {
                        ThemeManager.HighContrastOn = () => true;
                        EmberTheme.Contrast = () => new EmberTheme.ContrastColors(Hex(window), Hex(text), Hex(gray), Hex(highlight), Hex(window), Hex(text));
                        ThemeManager.Apply(0, null);
                        var seen = Seen();
                        Assert.Equal(Hex(gray), seen.Line);
                        Assert.True(seen.Ring > 3, $"{window}: ring {seen.Ring:0.00}");
                        Assert.Equal(Hex(highlight), ((SolidColorBrush)EqCurveControl.Look.Curve.Brush).Color);
                    }
                }
                finally
                {
                    (ThemeManager.HighContrastOn, EmberTheme.Contrast) = (on, contrast);
                    ThemeManager.Apply(2, null);
                    host.Close();
                }
            }, TimeSpan.FromMinutes(2), "The curve's themes timed out.");
        }
    }
}
