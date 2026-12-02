using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PadForge.Engine;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The words drawn inside the Keys and Notes pictures stay inside what
    /// holds them. A key's legend fits inside its key with room at each
    /// side: NumLk was cut at its key's right edge, and Home, PgUp and PgDn
    /// ran from edge to edge of theirs. A long legend draws smaller, a short
    /// one keeps its size. The note under an approximate keyboard wraps to
    /// the keyboard's width, and the MIDI picture is as wide as its section
    /// titles, which a slot with one control cut off at the picture's edge.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class PictureLegendsFitTests
    {
        /// <summary>The room a legend keeps at each side of its key, in the
        /// keyboard's own units: a key is 22 wide.</summary>
        private const double LegendRoom = 2;

        private static void Lay(FrameworkElement view, double width, double height)
        {
            var size = new Size(width, height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }

        /// <summary>The size a text block's words take on one line, unclipped.</summary>
        private static Size Natural(TextBlock text)
        {
            var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
            var formatted = new FormattedText(text.Text ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, text.FontSize, Brushes.Black, 1.0);
            return new Size(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
        }

        /// <summary>The folder of the English strings and their translations.</summary>
        private static string StringsFolder()
        {
            var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return System.IO.Path.Combine(dir!.FullName, "PadForge.App", "Resources", "Strings");
        }

        private static TextBlock LegendOf(Border key)
            => key.Child as TextBlock ?? (key.Child as Viewbox)?.Child as TextBlock;

        /// <summary>Checks every key the keyboard canvas holds: where its
        /// legend's words are drawn, in the key's own units.</summary>
        private static int EveryLegendFits(string board, KBMPreviewView view, Canvas keys)
        {
            int checkedKeys = 0;
            foreach (var key in keys.Children.OfType<Border>())
            {
                var legend = LegendOf(key);
                if (legend == null || string.IsNullOrEmpty(legend.Text)) continue;
                Size words = Natural(legend);
                Rect drawn = legend.TransformToAncestor(key).TransformBounds(new Rect(new Point(0, 0), words));
                string where = $"{board}: \"{legend.Text}\" is drawn at {drawn.Left:0.##} to {drawn.Right:0.##} in a key {key.Width:0.##} wide";
                Assert.True(drawn.Left >= LegendRoom - 0.01, where);
                Assert.True(drawn.Right <= key.Width - LegendRoom + 0.01, where);
                Assert.True(drawn.Top >= -0.01 && drawn.Bottom <= key.Height + 0.01, where + $", {drawn.Top:0.##} to {drawn.Bottom:0.##} in a key {key.Height:0.##} tall");
                checkedKeys++;
            }
            return checkedKeys;
        }

        [Fact]
        public void EveryKeyLegendFitsInsideItsKeyWithRoomAtEachSide()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var view = new KBMPreviewView();
                var keys = (Canvas)view.FindName("KeyboardCanvas");
                var generic = typeof(KBMPreviewView).GetMethod("BuildGenericKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var device = typeof(KBMPreviewView).GetMethod("BuildDeviceKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!;

                keys.Children.Clear();
                generic.Invoke(view, new object[] { null });
                Lay(view, 1500, 700);
                Assert.True(EveryLegendFits("the generic keyboard", view, keys) > 100);

                foreach (string id in KeyboardFamilies.ProfileIds.OrderBy(i => i, StringComparer.Ordinal))
                {
                    keys.Children.Clear();
                    device.Invoke(view, new object[] { KeyboardFamilies.For(id), null });
                    Lay(view, 1500, 700);
                    Assert.True(EveryLegendFits(id, view, keys) > 0, id);
                }
            }, TimeSpan.FromMinutes(2), "the key legend test timed out");
        }

        /// <summary>The note under a keyboard drawn as the nearest standard
        /// set stays inside the narrowest such keyboard in every language
        /// PadForge ships.</summary>
        [Fact]
        public void TheApproximateNoteStaysInsideTheKeyboardsWidth()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var before = CultureInfo.CurrentUICulture;
                var cultures = System.IO.Directory.GetFiles(StringsFolder(), "Strings.*.resx")
                    .Select(file => System.IO.Path.GetFileNameWithoutExtension(file).Substring("Strings.".Length))
                    .Prepend("en").ToList();
                Assert.True(cultures.Count > 100);
                foreach (string culture in cultures)
                try
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                    var view = new KBMPreviewView();
                    var keys = (Canvas)view.FindName("KeyboardCanvas");
                    var device = typeof(KBMPreviewView).GetMethod("BuildDeviceKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var family = KeyboardFamilies.For("apple-magic-keyboard-a1644");
                    Assert.True(family.Approximate);
                    keys.Children.Clear();
                    device.Invoke(view, new object[] { family, null });
                    Lay(view, 1500, 700);
                    var note = keys.Children.OfType<TextBlock>().Single();
                    Assert.Equal(PadForge.Resources.Strings.Strings.Instance.Pad_Kbm_Preview_Approximate, note.Text);
                    double right = Canvas.GetLeft(note) + note.ActualWidth;
                    double bottom = Canvas.GetTop(note) + note.ActualHeight;
                    Assert.True(right <= keys.Width + 0.01,
                        $"{culture}: the note runs to {right:0.##} on a keyboard {keys.Width:0.##} wide ({Natural(note).Width:0.##} on one line)");
                    Assert.True(bottom <= keys.Height + 0.01, $"{culture}: the note ends at {bottom:0.##} under a canvas {keys.Height:0.##} tall");
                }
                finally { CultureInfo.CurrentUICulture = before; }
            }, TimeSpan.FromMinutes(2), "the approximate note test timed out");
        }

        /// <summary>The MIDI picture is as wide as its section titles: a
        /// slot with one control or one note shows "CC Outputs" and "Note
        /// Outputs" whole.</summary>
        [Fact]
        public void TheMidiPicturesTitlesStayInsideIt()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                foreach (var (cc, notes) in new[] { (1, 0), (0, 1), (1, 1), (6, 6) })
                {
                    var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Midi };
                    vm.MidiConfig.CcCount = cc;
                    vm.MidiConfig.NoteCount = notes;
                    var view = new MidiPreviewView();
                    view.Bind(vm);
                    var canvas = (Canvas)view.FindName("MidiCanvas");
                    Lay(view, 1200, 600);
                    foreach (var text in canvas.Children.OfType<TextBlock>())
                    {
                        double right = Canvas.GetLeft(text) + Natural(text).Width;
                        Assert.True(right <= canvas.Width + 0.01,
                            $"{cc} controls, {notes} notes: \"{text.Text}\" runs to {right:0.##} in a picture {canvas.Width:0.##} wide");
                    }
                    view.Unbind();
                }
            }, TimeSpan.FromMinutes(2), "the MIDI title test timed out");
        }

        /// <summary>The MIDI picture's section titles follow a change of
        /// language. They are copied into the canvas when it is built, and
        /// the page that holds the picture is kept, so it was built again
        /// only for a change of the controller or the theme.</summary>
        [Fact]
        public void TheMidiPicturesTitlesFollowALanguageChange()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var before = CultureInfo.CurrentUICulture;
                var view = new MidiPreviewView();
                try
                {
                    PadForge.Resources.Strings.Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                    var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Midi };
                    vm.MidiConfig.CcCount = 2;
                    vm.MidiConfig.NoteCount = 2;
                    view.Bind(vm);
                    var canvas = (Canvas)view.FindName("MidiCanvas");
                    var s = PadForge.Resources.Strings.Strings.Instance;
                    bool Shows(string text) => canvas.Children.OfType<TextBlock>().Any(t => t.Text == text);
                    Assert.True(Shows(s.Preview_CCOutputs) && Shows(s.Preview_NoteOutputs), "the English titles are not drawn: the checks below prove nothing");

                    PadForge.Resources.Strings.Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                    dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    Assert.Equal("CC-Ausgänge", s.Preview_CCOutputs);
                    Assert.True(Shows(s.Preview_CCOutputs), "the CC title stayed in the old language");
                    Assert.True(Shows(s.Preview_NoteOutputs), "the note title stayed in the old language");
                }
                finally
                {
                    PadForge.Resources.Strings.Strings.ChangeCulture(before);
                    view.Unbind();
                }
            }, TimeSpan.FromMinutes(2), "the MIDI language test timed out");
        }

        /// <summary>The four arrow keys draw one triangle turned four ways.
        /// Left and Right were the half-height pointers (U+25C4, U+25BA), 20
        /// by 10 pixels beside Up's 22 by 19 (seen in the 6.1.0 screenshots).
        /// Measured as drawn in the body face: a left or right triangle is an
        /// up triangle turned, within a fifth.</summary>
        [Fact]
        public void TheArrowKeysDrawOneTriangleTurnedFourWays()
        {
            string family = (string)System.Xml.Linq.XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "App.xaml")).Descendants()
                .Single(e => e.Name.LocalName == "FontFamily" && e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "BodyFontFamily"));
            var face = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Rect Ink(string glyph) => new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 100, Brushes.Black, 1.0)
                .BuildGeometry(new Point()).Bounds;

            Assert.Equal(("▲", "▼"), (KBMPreviewView.ShortLegend(0x26), KBMPreviewView.ShortLegend(0x28)));
            var up = Ink(KBMPreviewView.ShortLegend(0x26));
            foreach (int vk in new[] { 0x25, 0x27 })
            {
                var side = Ink(KBMPreviewView.ShortLegend(vk));
                Assert.True(Math.Abs(side.Width - up.Height) < up.Height / 5, $"key {vk:X2} is {side.Width} wide, Up {up.Height} tall");
                Assert.True(Math.Abs(side.Height - up.Width) < up.Width / 5, $"key {vk:X2} is {side.Height} tall, Up {up.Width} wide");
            }

            // The Devices page's keyboard writes the same four.
            var keys = KeyboardKeyItem.BuildLayout();
            foreach (int vk in new[] { 0x25, 0x26, 0x27, 0x28 })
                Assert.Equal(KBMPreviewView.ShortLegend(vk), keys.Single(k => k.VKeyIndex == vk).Label);
        }

        /// <summary>Every black key of the MIDI picture stands between its
        /// two white keys. The default run, C4 to A#4, ends on a black key,
        /// which was drawn half past A4's edge, and then kept on the keyboard
        /// by pushing it against G#4 (seen in the 6.1.0 screenshots). A run
        /// that ends or starts on a black key draws the white key beside it,
        /// faint, which is no note of the run.</summary>
        [Fact]
        public void EveryBlackKeyStandsBetweenItsTwoWhiteKeys()
        {
            Assert.Equal(new[] { (60, true), (62, true), (64, true), (65, true), (67, true), (69, true), (71, false) },
                MidiPreviewView.WhiteKeys(Enumerable.Range(60, 11).ToArray()));
            Assert.Equal(new[] { (60, false), (62, true), (64, true) }, MidiPreviewView.WhiteKeys(new[] { 61, 62, 63, 64 }));
            Assert.Equal(new[] { (60, true), (62, true) }, MidiPreviewView.WhiteKeys(new[] { 60, 61, 62 }));

            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                foreach (var (start, count) in new[] { (60, 11), (61, 4), (60, 12), (66, 1) })
                {
                    var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Midi };
                    vm.MidiConfig.CcCount = 0;
                    vm.MidiConfig.StartNote = start;
                    vm.MidiConfig.NoteCount = count;
                    var view = new MidiPreviewView();
                    view.Bind(vm);
                    var canvas = (Canvas)view.FindName("MidiCanvas");
                    Lay(view, 1200, 600);
                    var keys = canvas.Children.OfType<System.Windows.Shapes.Rectangle>().ToList();
                    var whites = keys.Where(k => k.Width == 28).Select(k => Canvas.GetLeft(k)).ToList();
                    var blacks = keys.Where(k => k.Width == 18).Select(k => Canvas.GetLeft(k) + 9).ToList();
                    Assert.NotEmpty(whites);
                    Assert.All(blacks, middle =>
                    {
                        Assert.Contains(whites, left => Math.Abs(left + 28 - middle) < 0.01);
                        Assert.Contains(whites, left => Math.Abs(left - middle) < 0.01);
                    });
                    // The picture is as wide as its white keys.
                    Assert.True(whites.Max() + 28 <= canvas.Width + 0.01, $"{start}+{count}: the keys run past the picture");
                    view.Unbind();
                }
            }, TimeSpan.FromMinutes(2), "the MIDI keys test timed out");
        }
    }
}
