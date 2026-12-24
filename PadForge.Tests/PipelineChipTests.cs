using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PadForge.Controls;
using PadForge.Engine;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge.Tests;

/// <summary>The chips over the list of a controller's buttons (Curve, Gyro,
/// Invert, Deadzone) each lead to the rows that have it.</summary>
[Collection("WpfApplicationSingleton")]
public class PipelineChipTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var below in Descendants<T>(child)) yield return below;
        }
    }

    /// <summary>A chip opens its row's group each time. The group opened when
    /// the row became the selected one, so a chip did nothing once its row was
    /// selected and the user had folded the group.</summary>
    [Fact]
    public void AChipOpensItsRowsGroup_AlsoWhenTheRowIsSelectedAlready() => PageRenderDumpPages.WithApp((app, dispatcher) =>
    {
        var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox };
        var page = new PadPage { DataContext = vm };
        var window = new Window
        {
            Width = 1500, Height = 1000, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, Content = page,
        };
        try
        {
            window.Show();
            vm.SelectedConfigTab = PadViewModel.MappingsTabIndex;
            var row = vm.Mappings.Single(m => m.TargetSettingName == "LeftThumbAxisX");
            row.SourceDescriptor = "Axis 0";
            row.IsInverted = true;
            Assert.True(PadViewModel.IsInvertPipelineRow(row));
            var stick = row.Category;
            void Settle()
            {
                window.UpdateLayout();
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();
            }
            vm.RefreshPipelineChips(null);
            Settle();
            var grid = (DataGrid)page.FindName("MappingDataGrid");
            var chip = Descendants<ClickBorder>(page).Single(b => b.Tag as string == "Invert");
            Assert.True(chip.IsVisible);
            Expander Group() => Descendants<Expander>(grid).Single(e => e.DataContext is CollectionViewGroup { Name: MappingCategory c } && c == stick);
            void Press()
            {
                chip.PerformClick();
                Settle();
                Assert.Same(row, grid.SelectedItem);
                Assert.True(vm.IsListGroupOpen(stick), "the row's group stays folded");
                Assert.True(Group().IsExpanded);
            }

            Assert.False(vm.IsListGroupOpen(stick));
            Press();
            Group().IsExpanded = false;
            Settle();
            Assert.False(vm.IsListGroupOpen(stick));
            Assert.Same(row, grid.SelectedItem);
            Press();
        }
        finally
        {
            window.Close();
        }
    }, TimeSpan.FromMinutes(3), "The pipeline chip test timed out.");
}
