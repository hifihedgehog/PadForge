using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.ViewModels;
using PadForge.Views;
using PadForge.Views.Controls;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>WPF's errors of bindings while something runs, as the
    /// diagnostics log takes them (BINDERR).</summary>
    internal sealed class BindingErrors : TraceListener
    {
        private readonly List<string> _lines = new();

        public override void Write(string message) { }

        public override void WriteLine(string message)
        {
            lock (_lines) _lines.Add(message);
        }

        internal static string[] During(Action body)
        {
            var errors = new BindingErrors();
            PresentationTraceSources.Refresh();
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Listeners.Add(errors);
            source.Switch.Level = SourceLevels.Error;
            try
            {
                // The control: a binding that names nothing is heard.
                var control = new TextBlock { DataContext = new object() };
                control.SetBinding(TextBlock.TextProperty, "NoSuchProperty");
                lock (errors._lines)
                {
                    Assert.NotEmpty(errors._lines);
                    errors._lines.Clear();
                }
                body();
                lock (errors._lines) return errors._lines.ToArray();
            }
            finally
            {
                source.Listeners.Remove(errors);
                source.Switch.Level = level;
            }
        }
    }

    /// <summary>
    /// The rows of the lists whose template does not use the row's content
    /// alignment. WPF's own style takes the two alignments from the list, and
    /// a row that leaves its list before that is found logs an error for each.
    /// These styles set them, which changes nothing that is drawn.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ListRowBindingTests
    {
        private static Style StyleOf(string where) => where switch
        {
            "Driven By" => ((ListBox)new PadPage().FindName("DrivenByList")).ItemContainerStyle,
            "Search" => (Style)new SearchPanel().FindResource("SearchResultItem"),
            "Themes" => (Style)new ThemeGallery().FindResource("TileItem"),
            "Recording" => ((ListBox)new RecordingReviewView().FindName("ShownLines")).ItemContainerStyle,
            "Devices" => (Style)new DevicesPage().FindResource("DeviceRowContainer"),
            _ => throw new ArgumentOutOfRangeException(nameof(where)),
        };

        [Theory]
        [InlineData("Driven By")]
        [InlineData("Search")]
        [InlineData("Themes")]
        [InlineData("Recording")]
        [InlineData("Devices")]
        public void ARowWithoutItsList_LooksForNoAlignment(string where) => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            string[] Of(Style style) => BindingErrors.During(() =>
            {
                var row = new ListBoxItem { Style = style };
                var panel = new StackPanel { Children = { row } };
                panel.Measure(new Size(400, 400));
                PageRenderDump.Settle(dispatcher);
            }).Where(line => line.Contains("ContentAlignment")).ToArray();

            // The control: a row whose style sets neither logs both.
            Assert.Equal(2, Of(new Style(typeof(ListBoxItem))).Length);
            Assert.Empty(Of(StyleOf(where)));
        }, TimeSpan.FromMinutes(3), "the test of a row's bindings timed out");

        /// <summary>A row is drawn the same with these setters and with the
        /// list's own alignments, whatever those are.</summary>
        [Theory]
        [InlineData("Driven By")]
        [InlineData("Search")]
        [InlineData("Themes")]
        [InlineData("Recording")]
        [InlineData("Devices")]
        public void TheAlignmentsChangeNoPixel(string where) => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            var style = StyleOf(where);
            byte[] Drawn(Style rows, HorizontalAlignment across, VerticalAlignment down)
            {
                var list = new ListBox
                {
                    Width = 420, Height = 160, Background = Brushes.Black, ItemContainerStyle = rows,
                    HorizontalContentAlignment = across, VerticalContentAlignment = down,
                };
                if (where != "Themes" && where != "Devices")
                {
                    list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(Border)) };
                    list.ItemTemplate.VisualTree.SetValue(FrameworkElement.HeightProperty, 20.0);
                    list.ItemTemplate.VisualTree.SetValue(FrameworkElement.MinWidthProperty, 40.0);
                    list.ItemTemplate.VisualTree.SetValue(Border.BackgroundProperty, Brushes.Orange);
                }
                list.Items.Add(where == "Themes" ? new ThemeTile { Name = "One" } : where == "Devices" ? new DeviceRowViewModel() : "One");
                using var window = new HwndSource(new HwndSourceParameters("PadForge.Tests.Rows", 420, 160) { WindowStyle = 0 }) { RootVisual = list };
                PageRenderDump.Settle(dispatcher);
                list.UpdateLayout();
                Assert.True(((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight > 0);
                var picture = new RenderTargetBitmap(420, 160, 96, 96, PixelFormats.Pbgra32);
                picture.Render(list);
                var bytes = new byte[420 * 160 * 4];
                picture.CopyPixels(bytes, 420 * 4, 0);
                return bytes;
            }
            Style FromTheList()
            {
                var rows = new Style(typeof(ListBoxItem), style);
                Binding Of(string property) => new(property) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ItemsControl), 1) };
                if (where != "Devices") rows.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, Of(nameof(Control.HorizontalContentAlignment))));
                rows.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, Of(nameof(Control.VerticalContentAlignment))));
                return rows;
            }
            var ours = Drawn(style, HorizontalAlignment.Left, VerticalAlignment.Center);
            Assert.True(ours.Where((_, i) => i % 4 != 3).Any(b => b != 0), "the row draws nothing");
            Assert.Equal(ours, Drawn(FromTheList(), HorizontalAlignment.Left, VerticalAlignment.Center));
            Assert.Equal(ours, Drawn(FromTheList(), HorizontalAlignment.Right, VerticalAlignment.Bottom));
        }, TimeSpan.FromMinutes(3), "the test of a row's picture timed out");
    }
}
