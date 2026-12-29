using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Controls;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A row that has no room for all its parts on one line (7.1.1). In the
    /// window PadForge opens with, the words beside the Diagnostics card's
    /// buttons stood one letter under the other, a switch and a reset ran out
    /// of the card, and in a profile the reset covered the box of a custom
    /// polling rate. The marked parts of such a row go to a line of their own
    /// (SettingRow.Folds).
    /// </summary>
    public class SettingRowFoldTests
    {
        private static void RunSta(Action body)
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
            Assert.True(thread.Join(30000), "the row test timed out");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>A text that wraps, as long as <see cref="Length"/> on one
        /// line, so no font has a say in the numbers.</summary>
        private sealed class Words : FrameworkElement
        {
            internal double Length, LineHeight;

            protected override Size MeasureOverride(Size available)
            {
                double width = Math.Min(Length, available.Width);
                return new Size(width, Math.Ceiling(Length / Math.Max(1, width) - 0.0001) * LineHeight);
            }
        }

        /// <summary>A picker as the polling rate's is: as wide as its entry
        /// with its tag, and without the tag when it has less.</summary>
        private sealed class Picker : FrameworkElement
        {
            protected override Size MeasureOverride(Size available) => new(available.Width >= 360 ? 360 : 270, 34);
        }

        private static void Lay(SettingRow row, double width)
        {
            row.Measure(new Size(width, double.PositiveInfinity));
            row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
        }

        private static Rect At(FrameworkElement part, SettingRow row)
            => new(part.TranslatePoint(new Point(0, 0), row), part.RenderSize);

        private static Border Reset()
        {
            var reset = new Border { Width = 32, Height = 32 };
            DockPanel.SetDock(reset, Dock.Right);
            return reset;
        }

        /// <summary>A row of the Diagnostics card: a label in its column, a
        /// line of words, a button, a switch and its reset.</summary>
        private static (SettingRow Row, Words Label, Words Hint, Border Button, Border Toggle, Border Reset) HintRow(
            double label, double hint, double button)
        {
            var row = new SettingRow { MinHeight = 44 };
            SettingRow.SetReach(row, double.PositiveInfinity);
            var name = new Words { Length = label, LineHeight = 19, Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
            SettingRow.SetColumn(name, 310);
            var line = new Words { Length = hint, LineHeight = 17, Margin = new Thickness(0, 10, 12, 10), VerticalAlignment = VerticalAlignment.Center };
            SettingRow.SetFills(line, true);
            SettingRow.SetAside(line, true);
            SettingRow.SetFolds(line, true);
            var press = new Border { Width = button, Height = 36, Margin = new Thickness(0, 0, 12, 0) };
            var toggle = new Border { Width = 40, Height = 28 };
            var reset = Reset();
            foreach (UIElement part in new UIElement[] { name, line, press, toggle, reset }) row.Children.Add(part);
            return (row, name, line, press, toggle, reset);
        }

        [Fact]
        public void ARowWithRoom_IsOneLine_WithItsWordsInTheirColumn() => RunSta(() =>
        {
            var (row, label, hint, button, toggle, reset) = HintRow(144, 400, 134);
            Lay(row, 789);
            Assert.Equal(0, At(label, row).X);
            Assert.Equal(new Rect(310, 10, 789 - 310 - 146 - 40 - 32 - 12, 34), At(hint, row));
            Assert.Equal(789 - 32 - 40 - 146, At(button, row).X);
            Assert.Equal(789 - 32 - 40, At(toggle, row).X);
            Assert.Equal(789 - 32, At(reset, row).X);
            Assert.Equal(54, row.DesiredSize.Height);
        });

        /// <summary>The words keep 160, or all of them when they are shorter.
        /// With less they go under the row and run its whole width, the
        /// controls stand at its end, and the label has what those leave.</summary>
        [Theory]
        [InlineData(400, 700, true)]
        [InlineData(400, 699, false)]
        [InlineData(100, 640, true)]
        [InlineData(100, 639, false)]
        public void WordsWithLessThanTheirRoom_GoUnderTheRow(double words, double width, bool oneLine) => RunSta(() =>
        {
            var (row, label, hint, button, toggle, reset) = HintRow(144, words, 134);
            Lay(row, width);
            if (oneLine)
            {
                Assert.Equal(310, At(hint, row).X);
                Assert.Equal(Math.Min(words, SettingRow.FoldRoom), At(hint, row).Width);
                return;
            }
            Assert.Equal(new Rect(0, 44, width - 12, 17), At(hint, row));
            Assert.Equal(44 + 17 + 10, row.DesiredSize.Height);
            Assert.Equal(width - 32, At(reset, row).X);
            Assert.Equal(width - 32 - SettingRow.EndGap - 40, At(toggle, row).X);
            double controls = width - 32 - SettingRow.EndGap - 40 - 146;
            Assert.Equal(controls, At(button, row).X);
            Assert.Equal(4, At(button, row).Y);
            Assert.Equal(new Rect(0, 0, controls, 44), LayoutInformation.GetLayoutSlot(label));
        });

        /// <summary>A label with less than 160 beside its controls, or less
        /// than it needs on one line, has a line to itself. Its words stand
        /// under it, and the controls under those at the row's end.</summary>
        [Theory]
        [InlineData(300, 237, false)]
        [InlineData(300, 238, true)]
        [InlineData(120, 277, false)]
        [InlineData(120, 278, true)]
        public void ALabelWithTooLittleRoom_StandsOverItsControls(double label, double button, bool over) => RunSta(() =>
        {
            var (row, name, hint, press, toggle, reset) = HintRow(label, 400, button);
            Lay(row, 513);
            double controls = 513 - 32 - SettingRow.EndGap - 40 - button - 12;
            Assert.Equal(controls, At(press, row).X);
            Assert.Equal(513 - 32, At(reset, row).X);
            if (!over)
            {
                Assert.Equal(controls, LayoutInformation.GetLayoutSlot(name).Width);
                Assert.Equal(4, At(press, row).Y);
                Assert.True(At(hint, row).Y >= 44);
                return;
            }
            Assert.Equal(new Rect(0, 0, 513, 44), LayoutInformation.GetLayoutSlot(name));
            Assert.Equal(19, At(name, row).Height);
            Assert.Equal(new Rect(0, 44, 501, 17), At(hint, row));
            Assert.Equal(44 + 17 + 10 + 4, At(press, row).Y);
            Assert.Equal(44 + 17 + 10 + 8, At(toggle, row).Y);
            Assert.Equal(44 + 17 + 10 + 44, row.DesiredSize.Height);
        });

        /// <summary>A label of three lines touched the words under it.</summary>
        [Theory]
        [InlineData(150)]
        [InlineData(300)]
        [InlineData(480)]
        public void TheWordsUnderALabel_KeepTheirGapToIt(double label) => RunSta(() =>
        {
            var (row, name, hint, _, _, _) = HintRow(label, 400, 237);
            Lay(row, 513);
            Assert.Equal(Math.Ceiling(label / 160) * 19, At(name, row).Height);
            Assert.InRange(At(hint, row).Y - At(name, row).Bottom, 10, 12.5);
        });

        /// <summary>The polling rate's row: a label, a picker, the box of a
        /// custom rate, and the reset.</summary>
        private static (SettingRow Row, Words Label, Picker Picker, Border Box, Border Reset) PickerRow(bool ends)
        {
            var row = new SettingRow { MinHeight = 44 };
            SettingRow.SetEnds(row, ends);
            SettingRow.SetReach(row, double.PositiveInfinity);
            var label = new Words { Length = 294, LineHeight = 19, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            if (!ends) (label.Length, label.Width) = (100, 118);
            var picker = new Picker { VerticalAlignment = VerticalAlignment.Center };
            SettingRow.SetFills(picker, true);
            var box = new Border { Width = 136, Height = 34, Margin = new Thickness(10, 0, 0, 0) };
            SettingRow.SetFolds(box, true);
            var reset = Reset();
            foreach (UIElement part in new UIElement[] { label, picker, box, reset }) row.Children.Add(part);
            return (row, label, picker, box, reset);
        }

        /// <summary>A picker is whole while the label keeps its room, and
        /// then without its tag, never as wide as something between the two.
        /// At the default window the list was whole and the label stood on
        /// four lines, in German one letter wide.</summary>
        [Fact]
        public void APickerIsWholeOrWithoutItsTag() => RunSta(() =>
        {
            var (row, label, picker, box, _) = PickerRow(ends: true);
            box.Visibility = Visibility.Collapsed;
            for (int width = 492; width <= 800; width++)
            {
                Lay(row, width);
                double lead = LayoutInformation.GetLayoutSlot(label).Width;
                Assert.Equal(width >= 576 ? 360 : 270, picker.RenderSize.Width);
                Assert.Equal(width - 32 - SettingRow.EndGap - picker.RenderSize.Width, lead);
                Assert.Equal(lead, At(picker, row).X);
                Assert.Equal(44, row.DesiredSize.Height);
            }
            // Under that the label goes over the picker, which has the room
            // for its tag again.
            Lay(row, 485);
            Assert.Equal(new Rect(0, 0, 485, 44), LayoutInformation.GetLayoutSlot(label));
            Assert.Equal(new Rect(485 - 44 - 360, 49, 360, 34), At(picker, row));
        });

        [Fact]
        public void TheBoxOfACustomRate_GoesUnderItsPicker() => RunSta(() =>
        {
            var (row, _, picker, box, reset) = PickerRow(ends: true);
            Lay(row, 632);
            Assert.Equal(At(picker, row).Right + 10, At(box, row).X);
            Assert.Equal(At(picker, row).Y, At(box, row).Y);

            Lay(row, 631);
            Assert.Equal(360, picker.RenderSize.Width);
            Assert.Equal(At(picker, row).X, At(box, row).X);
            Assert.Equal(49, At(box, row).Y);
            Assert.Equal(88, row.DesiredSize.Height);
            Assert.Equal(631 - 32, At(reset, row).X);

            // A profile's note stands before the box, which ends where the
            // picker does.
            var note = new Words { Length = 260, LineHeight = 17, VerticalAlignment = VerticalAlignment.Center };
            SettingRow.SetFills(note, true);
            SettingRow.SetAside(note, true);
            SettingRow.SetFolds(note, true);
            row.Children.Insert(3, note);
            Lay(row, 513);
            Assert.Equal(At(picker, row).Right, At(box, row).Right);
            Assert.Equal(0, At(note, row).X);
            Assert.Equal(At(box, row).X - 10, At(note, row).Right);
            Assert.True(At(note, row).Y >= 44);

            // Also where the label stands over the picker.
            Lay(row, 485);
            Assert.True(At(box, row).Y >= At(picker, row).Bottom);
            Assert.True(At(note, row).Y >= At(picker, row).Bottom);
        });

        /// <summary>Words that went to a line of their own end where the
        /// control over them ends. What they kept from it on one line is no
        /// gap there.</summary>
        [Fact]
        public void WordsUnderTheControls_EndWhereTheControlsDo() => RunSta(() =>
        {
            var row = new SettingRow { MinHeight = 44 };
            SettingRow.SetEnds(row, true);
            var name = new Words { Length = 190, LineHeight = 19, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var press = new Border { Width = 185, Height = 36 };
            var status = new Words { Length = 372, LineHeight = 17, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            SettingRow.SetFills(status, true);
            SettingRow.SetAside(status, true);
            SettingRow.SetFolds(status, true);
            var reset = Reset();
            foreach (UIElement part in new UIElement[] { name, press, status, reset }) row.Children.Add(part);
            Lay(row, 700);
            Assert.Equal(At(press, row).X - 12, At(status, row).Right);
            Lay(row, 513);
            Assert.True(At(status, row).Y >= At(press, row).Bottom);
            Assert.Equal(0, At(status, row).X);
            Assert.Equal(At(press, row).Right, At(status, row).Right);
            Assert.Equal(513 - 32 - 12, At(press, row).Right);
        });

        /// <summary>In a dialog the controls follow the label, and the reset
        /// covered the box of a custom rate in every language.</summary>
        [Fact]
        public void WhereTheControlsFollowTheLabel_TheyStayThere_AndTheBoxGoesUnderThePicker() => RunSta(() =>
        {
            var (row, label, picker, box, reset) = PickerRow(ends: false);
            Lay(row, 516);
            Assert.Equal(130, At(picker, row).X);
            Assert.Equal(130, At(box, row).X);
            Assert.Equal(49, At(box, row).Y);
            Assert.Equal(516 - 32, At(reset, row).X);
            Assert.True(At(picker, row).Right <= At(reset, row).X);
        });
    }

    /// <summary>
    /// The rows of the Settings page and of a profile's dialog in languages
    /// with long words, at the window PadForge opens with, at its narrowest
    /// row and at the smallest window: every part stands inside its row, none
    /// over another, and no words in a column of a few letters.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class SettingsRowsFitTests
    {
        private static readonly string[] Languages = { "en-US", "de", "el", "hy", "ml", "ta" };

        private static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Below<T>(child)) yield return below;
            }
        }

        /// <summary>Whether a part shows. The dialog's window never opens
        /// here, so what holds a part counts up to the window.</summary>
        private static bool Shows(DependencyObject part)
        {
            for (var at = part; at is not null and not Window; at = VisualTreeHelper.GetParent(at))
                if (at is UIElement { Visibility: not Visibility.Visible }) return false;
            return true;
        }

        private static double OnOneLine(TextBlock text)
        {
            var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        }

        /// <summary>What is wrong with the rows under <paramref name="root"/>.</summary>
        private static IEnumerable<string> Faults(DependencyObject root, string where)
        {
            foreach (var row in Below<SettingRow>(root).Where(Shows))
            {
                var parts = row.Children.Cast<FrameworkElement>().Where(Shows).ToList();
                var at = parts.Select(p => p.TransformToAncestor(row).TransformBounds(new Rect(p.RenderSize))).ToList();
                string name = $"{where}, {(parts[0] as TextBlock)?.Text ?? parts[0].GetType().Name}: ";
                for (int i = 0; i < parts.Count; i++)
                {
                    if (at[i].Left < -0.6 || at[i].Top < -0.6 || at[i].Right > row.ActualWidth + 0.6 || at[i].Bottom > row.ActualHeight + 0.6)
                        yield return $"{name}part {i} at {at[i]} leaves its row of {row.ActualWidth} by {row.ActualHeight}";
                    for (int k = i + 1; k < parts.Count; k++)
                    {
                        var both = Rect.Intersect(at[i], at[k]);
                        if (!both.IsEmpty && both.Width > 0.6 && both.Height > 0.6) yield return $"{name}parts {i} and {k} overlap by {both.Size}";
                    }
                }
                // The words that give way keep their room, or are whole, and
                // so does the label of a row that can fold. A dialog's labels
                // have a column of their own.
                bool folds = row.Children.Cast<UIElement>().Any(SettingRow.GetFolds);
                foreach (var part in parts.Where(p => folds && p == parts[0] && double.IsNaN(p.Width)
                    || SettingRow.GetFills(p) && (p is TextBlock || SettingRow.GetFolds(p))))
                {
                    double least = Math.Max(SettingRow.FoldRoom, part.MinWidth);
                    if (part.ActualWidth < least - 0.6 && !(part is TextBlock text && text.ActualWidth >= OnOneLine(text) - 1))
                        yield return $"{name}part {parts.IndexOf(part)} has a width of {part.ActualWidth}";
                }
            }
        }

        [Fact]
        public void EveryPartOfASettingStandsInItsRow()
        {
            var faults = new List<string>();
            int rows = 0;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var before = CultureInfo.CurrentUICulture;
                try
                {
                    foreach (string language in Languages)
                    {
                        Strings.ChangeCulture(CultureInfo.GetCultureInfo(language));
                        foreach (bool everything in new[] { true, false })
                        {
                            var vm = new SettingsViewModel { ProblemRecordingKeepLastMinute = everything };
                            // Every row that reports something does, the
                            // controller database with what an update added.
                            var words = Strings.Instance;
                            string report = everything
                                ? string.Format(words.ControllerDatabase_BuiltIn_Format, 1234, "2026-12-14")
                                : string.Format(words.ControllerDatabase_BuiltInUpdated_Format, 1234, "2026-12-14", "2026-12-28", 123, 45);
                            vm.SetControllerDatabaseStatus(() => report);
                            vm.GKeysStatus = words.Settings_GKeysStatus_NoKeysYet;
                            vm.AnalogKeyboardsStatus = words.Settings_AnalogKeyboardsStatus_None;
                            vm.BlissBoxStatus = words.Settings_BlissBoxStatus_None;
                            vm.KeyboardScreensStatus = words.Settings_GKeysStatus_LoadFailed;
                            vm.FalconStatus = words.Falcon_Status_NoSdk;
                            if (everything)
                            {
                                // A recording runs, and a profile overrides a custom rate.
                                vm.IsProblemRecording = true;
                                vm.ProblemRecordingElapsed = "29:59, 19.9 MB";
                                vm.SelectedPollingRateChoice = vm.PollingRateChoices.Single(c => c.IsCustom);
                                vm.PollingOverrideNote = string.Format(Strings.Instance.Settings_PollingOverriddenBy_Format, "Desktop", 250);
                            }
                            else
                                vm.TakePollingRatePick(new PollingRatePick(500, 31, 4, new DateTime(2026, 11, 27), Automatic: true), keepRate: false);
                            var page = new SettingsPage { DataContext = vm, UseLayoutRounding = true };
                            var more = (Expander)page.FindName("DiagnosticsMore");
                            foreach (var (group, host) in new[]
                            {
                                (SettingsGroup.Data, "DataGroup"), (SettingsGroup.Input, "InputGroup"),
                                (SettingsGroup.General, "GeneralGroup"), (SettingsGroup.Hardware, "HardwareGroup"),
                            })
                            {
                                vm.SelectedSettingsGroup = group;
                                more.IsExpanded = group == SettingsGroup.Data;
                                foreach (double width in new[] { 836.0, 776.0, 636.0 })
                                {
                                    page.Measure(new Size(width, 4000));
                                    page.Arrange(new Rect(0, 0, width, 4000));
                                    page.UpdateLayout();
                                    var part = (DependencyObject)page.FindName(host);
                                    rows += Below<SettingRow>(part).Count(Shows);
                                    faults.AddRange(Faults(part, $"{language} at {width}"));
                                }
                            }
                            more.IsExpanded = false;
                        }
                    }
                }
                finally { Strings.ChangeCulture(before); }
            }, TimeSpan.FromMinutes(2), "the Settings page was not laid out in two minutes");
            Assert.True(rows > 600, $"only {rows} rows were looked at");
            Assert.True(faults.Count == 0, $"{faults.Count} faults:\n  " + string.Join("\n  ", faults.Take(20)));
        }

        [Fact]
        public void EveryPartOfAProfilesRowsStandsInItsRow()
        {
            var faults = new List<string>();
            int rows = 0;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var before = CultureInfo.CurrentUICulture;
                try
                {
                    foreach (string language in Languages)
                    {
                        Strings.ChangeCulture(CultureInfo.GetCultureInfo(language));
                        foreach (int rate in new[] { 0, 1000, 1500 })
                        {
                            var dialog = new ProfileDialog();
                            try
                            {
                                dialog.LoadForEdit("Desktop", Array.Empty<string>(), pollingOverrideHz: rate);
                                new WindowInteropHelper(dialog).EnsureHandle();
                                dialog.ApplyTemplate();
                                ((Expander)dialog.FindName("ProfileMore")).IsExpanded = true;
                                var root = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
                                root.Measure(new Size(560, 700));
                                root.Arrange(new Rect(0, 0, 560, 700));
                                root.UpdateLayout();
                                rows += Below<SettingRow>(root).Count(Shows);
                                faults.AddRange(Faults(root, $"{language}, a rate of {rate}"));
                            }
                            finally { dialog.Close(); }
                        }
                    }
                }
                finally { Strings.ChangeCulture(before); }
            }, TimeSpan.FromMinutes(2), "the profile's dialog was not laid out in two minutes");
            Assert.True(rows >= 36, $"only {rows} rows were looked at");
            Assert.True(faults.Count == 0, $"{faults.Count} faults:\n  " + string.Join("\n  ", faults.Take(20)));
        }
    }
}
