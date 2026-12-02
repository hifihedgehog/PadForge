using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Mode picker of a source's line, drawn by the page's own row
    /// template, shows the mode the source has, along the path the capture
    /// takes to mapping-rapid-trigger: the Right Trigger row staged as the
    /// capture stages it, Left Stick X picked before it, both picked in the
    /// list and shown in the picture. The 6.1.0 frame showed that row's first
    /// line in Rapid Trigger, its Distance showing, with the picker blank.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ModePickerLineRenderTests
    {
        private const string DualSense = "e7799b35-32b9-ebca-f114-3c65c0d74c78";
        private const string Gip = "acac1111-2222-3333-4444-555566667777";

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Descendants<T>(child)) yield return below;
            }
        }

        /// <summary>Loads the row as InputService.RefreshMappingsToViewModel
        /// does, with the sources the capture stages on slot 0's Right
        /// Trigger: the DualSense's trigger in Rapid Trigger, then the Xbox
        /// pad's trigger Direct, combined by the stronger.</summary>
        private static void Load(MappingItem row)
        {
            row.BeginLoadRow();
            try
            {
                row.LoadFirstSource(new MappingSource { Kind = "RapidTrigger", Descriptor = "Axis 5", DeviceGuid = DualSense, DeadZone = 50 }, _ => "DualSense");
                row.ExtraSources.Clear();
                row.CombineMode = "MaxAbs";
                row.ExtraSources.Add(MappingSourceItem.FromDomain(new MappingSource { Kind = "Direct", Descriptor = "Axis 5", DeviceGuid = Gip, DeadZone = 50 }));
            }
            finally { row.EndLoadRow(); }
        }

        [Fact]
        public void TheFirstLinesModePickerShowsRapidTrigger()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
                var row = vm.Mappings.First(m => m.TargetSettingName == "RightTrigger");
                Load(row);
                // The capture picks Left Stick X just before, and the picture's
                // bar keeps its template and takes the next row as its data.
                var stick = vm.Mappings.First(m => m.TargetSettingName == "LeftThumbAxisX");
                stick.BeginLoadRow();
                try
                {
                    stick.LoadFirstSource(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = DualSense, DeadZone = 50 }, _ => "DualSense");
                    stick.ExtraSources.Clear();
                    stick.CombineMode = "MaxAbs";
                    stick.ExtraSources.Add(MappingSourceItem.FromDomain(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = Gip, DeadZone = 50 }));
                }
                finally { stick.EndLoadRow(); }
                Assert.DoesNotContain(stick.ModeHolder.ModeChoices, k => k.Value == "RapidTrigger");
                var page = new PadPage { DataContext = vm };
                var panel = new ContentControl { ContentTemplate = (DataTemplate)page.FindResource("MappingRowPanel"), Content = stick };
                var host = new UserControl { Content = panel, DataContext = vm, Resources = page.Resources };
                var window = new Window
                {
                    Width = 1600, Height = 600, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = host,
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    panel.Content = row;
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();

                    Assert.Equal("RapidTrigger", row.ModeHolder.Kind);
                    var pickers = Descendants<ComboBox>(panel)
                        .Where(c => BindingOperations.GetBinding(c, ItemsControl.ItemsSourceProperty)?.Path?.Path == nameof(MappingSourceItem.ModeChoices))
                        .ToList();
                    Assert.Equal(2, pickers.Count);
                    string Shown(ComboBox c) => (c.SelectedItem as MappingSourceItem.KindChoice)?.Value;
                    Assert.Equal("RapidTrigger", Shown(pickers[0]));
                    Assert.Equal("Direct", Shown(pickers[1]));
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(3), "The Mode picker line test timed out.");
        }

        /// <summary>The capture's own path on the page: the list, Left Stick
        /// X picked there, then Right Trigger, then the picture, whose bar
        /// shows the picked row's lines.</summary>
        [Fact]
        public void ThePicturesBarShowsRapidTriggerAfterTheListPicks()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
                // The inputs the slot's two pads offer, as the capture's
                // staging has them.
                foreach (string guid in new[] { DualSense, Gip })
                    foreach (var (descriptor, name) in new[]
                             {
                                 ("Button 0", "A"), ("Button 1", "B"), ("Axis 0", "Left Stick X"), ("Axis 1", "Left Stick Y"),
                                 ("Axis 2", "Left Trigger"), ("Axis 5", "Right Trigger"),
                             })
                        vm.SlotAvailableInputs.Add(new InputChoice { Descriptor = descriptor, DisplayName = name, DeviceGuid = guid, DeviceLabel = guid == DualSense ? "DualSense" : "Xbox" });
                var row = vm.Mappings.First(m => m.TargetSettingName == "RightTrigger");
                Load(row);
                var stick = vm.Mappings.First(m => m.TargetSettingName == "LeftThumbAxisX");
                stick.BeginLoadRow();
                try
                {
                    stick.LoadFirstSource(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = DualSense, DeadZone = 50 }, _ => "DualSense");
                    stick.ExtraSources.Clear();
                    stick.CombineMode = "MaxAbs";
                    stick.ExtraSources.Add(MappingSourceItem.FromDomain(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = Gip, DeadZone = 50 }));
                }
                finally { stick.EndLoadRow(); }
                foreach (var m in vm.Mappings) { m.RefreshAllExtraSourceInputs(); m.SyncSelectedInputFromDescriptor(); }
                var page = new PadPage { DataContext = vm };
                var window = new Window
                {
                    Width = 1720, Height = 1040, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                void Settle()
                {
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();
                }
                try
                {
                    window.Show();
                    Settle();
                    // Left Stick X picked in the list, then shown in the picture.
                    vm.SelectedConfigTab = 2;
                    Settle();
                    // The capture opens Right Stick X in the list first
                    // (mapping-source-shaping), never under the picture.
                    vm.PickedTarget = "RightThumbAxisX";
                    Settle();
                    vm.PickedTarget = "LeftThumbAxisX";
                    Settle();
                    vm.SelectedConfigTab = 0;
                    Settle();
                    // Then Right Trigger picked in the list, and the picture.
                    vm.SelectedConfigTab = 2;
                    Settle();
                    vm.PickedTarget = "RightTrigger";
                    Settle();
                    vm.SelectedConfigTab = 0;
                    Settle();

                    Assert.Equal("RapidTrigger", row.ModeHolder.Kind);
                    var lines = (FrameworkElement)page.FindName("PickedLines");
                    var picker = Descendants<ComboBox>(lines)
                        .First(c => BindingOperations.GetBinding(c, ItemsControl.ItemsSourceProperty)?.Path?.Path == nameof(MappingSourceItem.ModeChoices));
                    Assert.Same(row.ModeHolder, picker.DataContext);
                    Assert.Equal("RapidTrigger", (picker.SelectedItem as MappingSourceItem.KindChoice)?.Value);
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(3), "The picture bar Mode picker test timed out.");
        }

        /// <summary>The page's Mode picker on the Right Trigger row in Rapid
        /// Trigger keeps showing it when the row's mode list is raised while
        /// the gate reads false, the moment before EnforcePrimaryKindGate
        /// moves a mode that cannot act. The list left Rapid Trigger out
        /// then, and the picker, losing its value from the list, wrote Direct
        /// into the row. The moment is made here by giving the row an input
        /// with no press depth without raising it, then raising the list.</summary>
        [Fact]
        public void AListRaisedWhileTheGateReadsFalseKeepsTheHeldMode()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
                var row = vm.Mappings.First(m => m.TargetSettingName == "RightTrigger");
                Load(row);
                var page = new PadPage { DataContext = vm };
                var window = new Window
                {
                    Width = 1720, Height = 1040, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                void Settle()
                {
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();
                }
                try
                {
                    window.Show();
                    Settle();
                    vm.PickedTarget = "RightTrigger";
                    Settle();
                    var picker = Descendants<ComboBox>((FrameworkElement)page.FindName("PickedLines"))
                        .First(c => BindingOperations.GetBinding(c, ItemsControl.ItemsSourceProperty)?.Path?.Path == nameof(MappingSourceItem.ModeChoices));
                    string Shown() => (picker.SelectedItem as MappingSourceItem.KindChoice)?.Value;
                    Assert.Equal("RapidTrigger", Shown());

                    var input = typeof(MappingItem).GetField("_sourceDescriptor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    input.SetValue(row, "Button 7");
                    Assert.False(row.IsRapidTriggerOffered);
                    row.ModeHolder.RaiseModeChoices();
                    Settle();
                    Assert.Equal("RapidTrigger", row.ModeHolder.Kind);
                    Assert.Equal("RapidTrigger", Shown());

                    // The input back, the list raised again: the picker still
                    // shows the row's mode.
                    input.SetValue(row, "Axis 5");
                    row.ModeHolder.RaiseModeChoices();
                    Settle();
                    Assert.Equal(("RapidTrigger", "RapidTrigger"), (row.ModeHolder.Kind, Shown()));
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(3), "The held mode test timed out.");
        }



        /// <summary>The bar's Mode picker moved from Left Stick X's row to
        /// Right Trigger's takes Right Trigger's mode, Rapid Trigger, while it
        /// still holds Left Stick X's list, which has no Rapid Trigger, and
        /// then takes Right Trigger's list. It shows Rapid Trigger. A selector
        /// given a value its list lacks shows nothing and does not look again
        /// when the list holds it, which left the picker blank with the row's
        /// Distance line under it after the capture opened Left Stick X and
        /// then Right Trigger (6.1.0 runs of 04:10, 06:59 and 07:31). The
        /// mode arriving before the list is set here on the page's own picker
        /// by binding it to Right Trigger's mode holder, the value first.</summary>
        [Fact]
        public void APickerGivenItsModeBeforeItsListShowsTheMode()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
                var row = vm.Mappings.First(m => m.TargetSettingName == "RightTrigger");
                Load(row);
                var stick = vm.Mappings.First(m => m.TargetSettingName == "LeftThumbAxisX");
                stick.BeginLoadRow();
                try
                {
                    stick.LoadFirstSource(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = DualSense, DeadZone = 50 }, _ => "DualSense");
                    stick.ExtraSources.Clear();
                    stick.CombineMode = "MaxAbs";
                    stick.ExtraSources.Add(MappingSourceItem.FromDomain(new MappingSource { Kind = "Direct", Descriptor = "Axis 0", DeviceGuid = Gip, DeadZone = 50 }));
                }
                finally { stick.EndLoadRow(); }
                var page = new PadPage { DataContext = vm };
                var window = new Window
                {
                    Width = 1720, Height = 1040, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                void Settle()
                {
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();
                }
                try
                {
                    window.Show();
                    Settle();
                    vm.PickedTarget = "LeftThumbAxisX";
                    Settle();
                    var picker = Descendants<ComboBox>((FrameworkElement)page.FindName("PickedLines"))
                        .First(c => BindingOperations.GetBinding(c, ItemsControl.ItemsSourceProperty)?.Path?.Path == nameof(MappingSourceItem.ModeChoices));
                    string Shown() => (picker.SelectedItem as MappingSourceItem.KindChoice)?.Value;
                    Assert.Equal("Direct", Shown());
                    Assert.DoesNotContain(stick.ModeHolder.ModeChoices, k => k.Value == "RapidTrigger");

                    var holder = row.ModeHolder;
                    BindingOperations.SetBinding(picker, System.Windows.Controls.Primitives.Selector.SelectedValueProperty,
                        new Binding(nameof(MappingSourceItem.Kind)) { Source = holder, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                    Settle();
                    // Left Stick X's list has no Rapid Trigger: nothing shows,
                    // and the row keeps its mode.
                    Assert.Null(Shown());
                    Assert.Equal("RapidTrigger", holder.Kind);

                    BindingOperations.SetBinding(picker, ItemsControl.ItemsSourceProperty,
                        new Binding(nameof(MappingSourceItem.ModeChoices)) { Source = holder });
                    Settle();
                    Assert.Equal(("RapidTrigger", "RapidTrigger"), (holder.Kind, Shown()));
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(3), "The mode-before-list test timed out.");
        }
    }
}
