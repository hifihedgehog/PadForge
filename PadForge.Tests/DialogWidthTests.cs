using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Xml.Linq;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A dialog is as wide as its window says, and its body does not scroll
    /// sideways: what its columns, widths and margins need beyond that is cut
    /// off at the right edge. The Controller Screen window of a Flydigi Apex
    /// had columns for 686 in the 560 of a standard dialog, so the ends of its
    /// lists and notes were missing (2026-12-25). This adds up what each
    /// dialog's XAML asks for and holds it against its window. Widths that come
    /// from a style or from a text are not in the sum, so what it finds is cut
    /// for certain.
    /// </summary>
    public class DialogWidthTests
    {
        private static string ViewsFolder => Path.GetDirectoryName(
            AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "Views", "FlydigiScreenDialog.xaml")));

        public static IEnumerable<object[]> Dialogs() =>
            from file in Directory.EnumerateFiles(ViewsFolder, "*.xaml")
            where XDocument.Load(file).Root.Name.LocalName == nameof(DialogWindow)
            orderby file
            select new object[] { Path.GetFileName(file) };

        [Theory]
        [MemberData(nameof(Dialogs))]
        public void TheBodyFitsItsWindow(string file)
        {
            var root = XDocument.Load(Path.Combine(ViewsFolder, file)).Root;
            double needed = Edges(root, "BodyPadding", IsWide(root) ? default : (Thickness)DialogWindow.BodyPaddingProperty.DefaultMetadata.DefaultValue)
                + root.Elements().Where(IsPart).Select(Least).DefaultIfEmpty().Max();
            Assert.True(needed <= WindowWidth(root), $"{file} needs {needed} and its window is {WindowWidth(root)} wide");
        }

        /// <summary>The sum on the numbers of the window that was cut.</summary>
        [Fact]
        public void TheSum_CountsColumnsMarginsAndPaddings()
        {
            var grid = XElement.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Margin="1,0,2,0">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="322"/><ColumnDefinition Width="20"/><ColumnDefinition Width="*"/>
                    </Grid.ColumnDefinitions>
                    <Border Width="322"/>
                    <StackPanel Grid.Column="2" MinWidth="300">
                        <Border Padding="8" BorderThickness="1"><StackPanel Orientation="Horizontal"><Button Width="150"/><Button Width="140" Margin="6,0"/></StackPanel></Border>
                    </StackPanel>
                </Grid>
                """);
            // The right column: 150 + 140 + 12, and 18 of its border.
            Assert.Equal(3 + 322 + 20 + 320, Least(grid));
        }

        private static bool IsWide(XElement root) => (string)root.Attribute("IsWide") == "True";

        private static double WindowWidth(XElement root)
        {
            if (Number(root, "Width") is double own) return own;
            string style = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "Resources", "Dialogs.xaml")));
            style = style[style.IndexOf("<Style TargetType=\"{x:Type views:DialogWindow}\"", StringComparison.Ordinal)..];
            var widths = Regex.Matches(style, "<Setter Property=\"Width\" Value=\"(\\d+)\"/>");
            Assert.Equal(2, widths.Count);
            return double.Parse(widths[IsWide(root) ? 1 : 0].Groups[1].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>The least width an element takes with its margin.</summary>
        private static double Least(XElement element)
        {
            double margin = Edges(element, "Margin");
            if (Number(element, "Width") is double fixedWidth) return margin + fixedWidth;
            var parts = element.Elements().Where(IsPart).ToList();
            double inside = element.Name.LocalName switch
            {
                // A picture's frame scales it, and a box that scrolls sideways
                // needs nothing.
                "Viewbox" => 0,
                "ScrollViewer" when element.Attribute("HorizontalScrollBarVisibility")?.Value is "Auto" or "Visible" => 0,
                "StackPanel" when (string)element.Attribute("Orientation") == "Horizontal" => parts.Sum(Least),
                "Grid" => Columns(element, parts),
                _ => parts.Select(Least).DefaultIfEmpty().Max(),
            };
            inside += Edges(element, "Padding") + Edges(element, "BorderThickness");
            return margin + Math.Max(inside, Number(element, "MinWidth") ?? 0);
        }

        private static double Columns(XElement grid, List<XElement> parts)
        {
            var columns = grid.Elements().Where(e => e.Name.LocalName == "Grid.ColumnDefinitions").Elements().ToList();
            if (columns.Count == 0) return parts.Select(Least).DefaultIfEmpty().Max();
            var least = columns.Select(c => Number(c, "Width") ?? Number(c, "MinWidth") ?? 0).ToArray();
            double whole = 0;
            foreach (var part in parts)
            {
                int column = (int)(Number(part, "Grid.Column") ?? 0);
                if ((Number(part, "Grid.ColumnSpan") ?? 1) > 1) whole = Math.Max(whole, Least(part));
                else if (Number(columns[column], "Width") == null) least[column] = Math.Max(least[column], Least(part));
            }
            return Math.Max(whole, least.Sum());
        }

        /// <summary>A property written as an element (Grid.ColumnDefinitions,
        /// a template, the dialog's foot) is no part of the body.</summary>
        private static bool IsPart(XElement element) =>
            !element.Name.LocalName.Contains('.') && element.Name.LocalName is not ("Popup" or "ContextMenu" or "ToolTip");

        private static double? Number(XElement element, string attribute) =>
            double.TryParse((string)element.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

        /// <summary>The left and the right of a thickness.</summary>
        private static double Edges(XElement element, string attribute, Thickness without = default)
        {
            string text = (string)element.Attribute(attribute);
            if (text == null || text.StartsWith('{')) return without.Left + without.Right;
            var sides = text.Split(',', ' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            return sides.Length == 4 ? sides[0] + sides[2] : 2 * sides[0];
        }
    }
}
