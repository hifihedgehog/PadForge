using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using PadForge.Common;
using PadForge.Common.Input.KeyboardScreens;
using PadForge.Services;
using PadForge.Views;
using Xunit;
using Ui = Wpf.Ui.Controls;

namespace PadForge.Tests
{
    /// <summary>
    /// A number in a box that is typed into reads left to right in a
    /// right-to-left window: "-6.5" and "#FF6B2C" keep their sign in front. The
    /// box, all else in it and the edge that its text stands at keep their
    /// places. Each test checks where WPF draws the characters, in window
    /// coordinates, beside the same box unwatched.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class NumberBoxDirectionTests
    {
        private static void WithApp(Action<App> body) => PageRenderDumpPages.WithApp((app, _) => body(app), TimeSpan.FromMinutes(3), "the number boxes timed out");

        /// <summary>The styles of the boxes that hold a number, each from the
        /// page or the dialog that has it, and those of the two that hold a
        /// name and have a number's look.</summary>
        private static List<(string Name, Style Style, bool Number)> Styles(App app)
        {
            var list = new List<(string, Style, bool)>();
            void Add(FrameworkElement place, bool number, params object[] keys)
                => list.AddRange(keys.Select(key => ($"{place?.GetType().Name ?? "App"} {(key as Type)?.Name ?? key}", (Style)(place?.FindResource(key) ?? app.FindResource(key)), number)));
            Add(null, true, "DzValueEdit");
            var controller = new PadPage();
            Add(controller, true, "DzDigitEdit", "CardNumberBox", "DzValueEditTight", "FieldValueEdit");
            Add(controller, false, "HeadNameEdit");
            var extras = new ExtrasPage();
            Add(extras, true, typeof(Ui.NumberBox), "ExtraNumberBox", "ExtraPortBox");
            Add(extras, false, "PeerNameEdit");
            Add(new DevicesPage(), true, "DeviceNumberBox");
            Add(new SettingsPage(), true, typeof(Ui.NumberBox));
            Add(new WatchSoundSettings(), true, "Number");
            var formats = new CustomTelemetryFormatsDialog(null);
            Add(formats, true, "FormatNumberBox", "DialogValueEdit");
            formats.Close();
            var screen = ScreenDialogTests.Screen(KeyboardScreenInfo.Overlay(1), new KeyboardScreenData());
            Add(screen, true, "ScreenNumber");
            screen.Close();
            return list;
        }

        private static TextBox Box(Style style, string text)
        {
            var box = (TextBox)Activator.CreateInstance(style.TargetType);
            box.Style = style;
            if (box is Ui.NumberBox number && double.TryParse(text, out double value)) (number.Minimum, number.Value) = (-100, value);
            else box.Text = text;
            return box;
        }

        /// <summary>Where a character starts or ends, in window
        /// coordinates.</summary>
        private static double X(TextBox box, Visual root, int index, bool end = false)
            => box.TransformToAncestor(root).Transform(box.GetRectFromCharacterIndex(index, end).TopLeft).X;

        private static (double Left, double Right) Extent(TextBox box, Visual root)
        {
            var edges = Enumerable.Range(0, box.Text.Length).SelectMany(i => new[] { X(box, root, i), X(box, root, i, true) }).ToArray();
            return (edges.Min(), edges.Max());
        }

        /// <summary>Where a part lies, to a hundredth of a unit.</summary>
        private static (double, double, double, double) Place(FrameworkElement part, Visual root)
        {
            var at = part.TransformToAncestor(root).TransformBounds(new Rect(part.RenderSize));
            return (Math.Round(at.X, 2), Math.Round(at.Y, 2), Math.Round(at.Width, 2), Math.Round(at.Height, 2));
        }

        private static IEnumerable<FrameworkElement> Parts(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (VisualTreeHelper.GetChild(root, i) is not FrameworkElement part) continue;
                yield return part;
                // What is in the host is the text, which turns with the box.
                if (part.Name != "PART_ContentHost") foreach (var deeper in Parts(part)) yield return deeper;
            }
        }

        private static readonly DependencyProperty[] Turned = { FrameworkElement.FlowDirectionProperty, TextBox.TextAlignmentProperty, Control.PaddingProperty };

        private static void AssertAsBefore(TextBox box, string name)
        {
            foreach (var property in Turned)
                Assert.True(box.ReadLocalValue(property) == DependencyProperty.UnsetValue, name + " keeps " + property.Name);
            foreach (var part in Parts(box))
                Assert.True(part.ReadLocalValue(FrameworkElement.FlowDirectionProperty) == DependencyProperty.UnsetValue, name + " keeps the direction of " + part.Name);
        }

        /// <summary>Every style of a number box. The minus stands before the
        /// number, where the unwatched box has it after. All of the box stays
        /// where it was, with its text at the same edge, and it is as before once
        /// the window is no longer right to left.</summary>
        [Fact]
        public void EveryNumberBox_HasTheMinusInFront_AndKeepsItsPlace() => WithApp(app =>
        {
            var styles = Styles(app);
            StackPanel Column()
            {
                var column = new StackPanel { Width = 300 };
                foreach (var (_, style, _) in styles) column.Children.Add(Box(style, "-6.5"));
                return column;
            }
            StackPanel watched = Column(), plain = Column();
            Window window = TextDirectionTests.Show(watched, watch: true), control = TextDirectionTests.Show(plain, watch: false);
            try
            {
                window.Height = control.Height = 1200;
                TextDirectionTests.Drain(window);
                TextDirectionTests.Drain(control);
                for (int i = 0; i < styles.Count; i++)
                {
                    var (name, _, number) = styles[i];
                    TextBox box = (TextBox)watched.Children[i], same = (TextBox)plain.Children[i];
                    Assert.Equal(("-6.5", "-6.5"), (box.Text, same.Text));
                    Assert.True(X(same, control, 0) > X(same, control, 1), name + ": unwatched, WPF draws the minus before the number now: the positive control is gone");
                    Assert.True(X(box, window, 0) < X(box, window, 1) == number, $"{name}: the minus at {X(box, window, 0)}, the number at {X(box, window, 1)}");
                    Assert.Equal(Place(same, control), Place(box, window));
                    var (before, now) = (Extent(same, control), Extent(box, window));
                    Assert.True(Math.Abs(before.Left - now.Left) < 2 && Math.Abs(before.Right - now.Right) < 2, $"{name}: the text was at {before} and is at {now}");
                    Assert.Equal(Parts(same).Select(p => (p.Name, Place(p, control))), Parts(box).Select(p => (p.Name, Place(p, window))));
                }
                TextDirection.SetWatch(window, false);
                TextDirectionTests.Drain(window);
                for (int i = 0; i < styles.Count; i++) AssertAsBefore((TextBox)watched.Children[i], styles[i].Name);
            }
            finally { window.Close(); control.Close(); }
        });

        /// <summary>A color reads as it is typed, and a box with buttons and an
        /// icon keeps them where they were: one whose template comes once its
        /// part of the window opens, and one that begins to hold a number while
        /// it shows.</summary>
        [Fact]
        public void AColor_AndABoxWithButtons() => WithApp(_ =>
        {
            StackPanel Column(bool now)
            {
                var column = new StackPanel { Width = 300, Visibility = Visibility.Collapsed };
                var color = new TextBox { Text = "#FF6B2C" };
                var number = new Ui.NumberBox { Minimum = -100, Value = -6.5, SpinButtonPlacementMode = Ui.NumberBoxSpinButtonPlacementMode.Inline, Icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Timer24 } };
                foreach (var box in new[] { color, number })
                {
                    if (now) TextDirection.SetHoldsNumber(box, true);
                    column.Children.Add(box);
                }
                return column;
            }
            foreach (bool now in new[] { true, false })
            {
                StackPanel watched = Column(now), plain = Column(false);
                Window window = TextDirectionTests.Show(watched, watch: true), control = TextDirectionTests.Show(plain, watch: false);
                try
                {
                    Assert.Equal(0, VisualTreeHelper.GetChildrenCount(watched.Children[1]));
                    watched.Visibility = plain.Visibility = Visibility.Visible;
                    TextDirectionTests.Drain(window);
                    TextDirectionTests.Drain(control);
                    for (int i = 0; i < 2; i++)
                    {
                        TextBox box = (TextBox)watched.Children[i], same = (TextBox)plain.Children[i];
                        if (!now) TextDirection.SetHoldsNumber(box, true);
                        TextDirectionTests.Drain(window);
                        Assert.True(X(same, control, 0) > X(same, control, 1), "unwatched, WPF draws the sign first now: the positive control is gone");
                        Assert.True(X(box, window, 0) < X(box, window, 1), $"{box.Text}: the sign at {X(box, window, 0)}, the next at {X(box, window, 1)}");
                        Assert.Equal(Parts(same).Select(p => (p.Name, Place(p, control))), Parts(box).Select(p => (p.Name, Place(p, window))));
                    }
                }
                finally { window.Close(); control.Close(); }
            }
        });

        /// <summary>What a turned box opens reads in the window's direction: its
        /// tooltip, and the menu that all boxes share, which has no direction of
        /// its own over another box.</summary>
        [Fact]
        public void WhatANumberBoxOpens_ReadsRightToLeft() => WithApp(_ =>
        {
            TextBox number = new() { Text = "-6.5" }, words = new() { Text = "PadForge" };
            TextDirection.SetHoldsNumber(number, true);
            var window = TextDirectionTests.Show(new StackPanel { Children = { number, words } }, watch: true);
            try
            {
                Assert.Equal(FlowDirection.LeftToRight, number.FlowDirection);
                var tip = new ToolTip { Content = "x", PlacementTarget = number };
                number.ToolTip = tip;
                tip.IsOpen = true;
                TextDirectionTests.Drain(window);
                Assert.Equal(FlowDirection.RightToLeft, tip.FlowDirection);
                Assert.True(TextDirection.GetWatch(tip));
                tip.IsOpen = false;

                var menu = new ContextMenu();
                foreach (var (box, own) in new[] { (number, (object)FlowDirection.RightToLeft), (words, DependencyProperty.UnsetValue), (number, FlowDirection.RightToLeft) })
                {
                    menu.PlacementTarget = box;
                    menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                    Assert.Equal(own, menu.ReadLocalValue(FrameworkElement.FlowDirectionProperty));
                }
            }
            finally { window.Close(); }
        });

        /// <summary>Every box for a color holds a number: those in the markup by
        /// the tooltip that they share, some of them by their style, and the two
        /// that are made in code.</summary>
        [Fact]
        public void EveryColorBox_HoldsANumber()
        {
            string views = Path.Combine(ReachMarkup.AppRoot, "Views");
            var boxes = Directory.GetFiles(views, "*.xaml").SelectMany(file => XDocument.Load(file).Descendants()
                .Where(e => e.Name.LocalName == "TextBox" && ((string)e.Attribute("ToolTip"))?.Contains("Pad_Lighting_HexTooltip") == true)).ToList();
            Assert.NotEmpty(boxes);
            Assert.All(boxes, box => Assert.True((string)box.Attributes().SingleOrDefault(a => a.Name.LocalName == "TextDirection.HoldsNumber") == "True"
                || (string)box.Attribute("Style") == "{StaticResource DzValueEdit}", box.ToString()));
            foreach (string dialog in new[] { "ThemeBuilderDialog", "ColorwayBuilderDialog" })
                Assert.Contains("TextDirection.SetHoldsNumber(shade.Hex, true);", File.ReadAllText(Path.Combine(views, dialog + ".xaml.cs")));
        }
    }
}
