using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Controls;
using PadForge.Engine;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// PadForge lays out the report of a few presets itself, and there the
    /// counts, the force feedback switch and Clone Device 1:1 of the Extended
    /// card change nothing a game sees. The card shows them off on such a
    /// preset. The name, the IDs, another preset and Reset All work on every
    /// preset.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ExtendedCardOnFixedReportTests
    {
        private static readonly string[] Counts = { "ThumbstickCount", "TriggerCount", "PovCount", "ButtonCount", "ForceFeedbackEnabled" };

        private static IEnumerable<DependencyObject> Logical(DependencyObject root)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is not DependencyObject element) continue;
                yield return element;
                foreach (var below in Logical(element)) yield return below;
            }
        }

        [Fact]
        public void TheCountsAreOffWhereTheReportIsFixed()
        {
            string wire = SettingsManager.GetWireStamp(0);
            try
            {
                PageRenderDumpPages.WithApp((app, dispatcher) =>
                {
                    var vm = new PadViewModel(0) { OutputType = VirtualControllerType.Extended };
                    vm.ExtendedConfig.Customize = true;
                    var page = new PadPage { DataContext = vm };
                    var resets = Logical((DependencyObject)page.FindName("ExtendedConfigBar")).OfType<SettingResetButton>().ToList();
                    Control Named(string name) => Assert.IsAssignableFrom<Control>(page.FindName(name));
                    var counted = new[] { "RawStickCountBox", "ExtendedTriggerCountBox", "RawPovCountBox", "RawButtonCountBox", "ExtendedForceFeedbackChk", "ExtendedCloneBtn" }
                        .Select(Named).Concat(Counts.Select(tag => resets.Single(reset => (string)reset.Tag == tag))).ToList();
                    var others = new[] { "ExtendedImportBtn", "ExtendedCustomizeChk", "ExtendedProductStringBox", "ExtendedOemOverrideChk", "ExtendedVidBox", "ExtendedPidBox", "ExtendedResetDefaultsBtn" }
                        .Select(Named).Concat(resets.Where(reset => !Counts.Contains((string)reset.Tag))).ToList();
                    Assert.Equal((11, 12), (counted.Count, others.Count));

                    foreach (var (preset, open) in new[]
                    {
                        ("steam-deck", true), ("steam-controller-2", false), ("logitech-g29", true), ("sinput", false), ("steam-deck", true),
                    })
                    {
                        // The rows of this page are nobody's, so none of them moves to the preset.
                        SettingsManager.StampNintendoWire(0, preset);
                        vm.ProfileId = preset;
                        // Whatever the bindings have put off is done first.
                        dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                        Assert.Equal((preset, open), (preset, vm.CanChangeReport));
                        Assert.All(counted, control => Assert.True(control.IsEnabled == open, $"{control.Name}{control.Tag} on {preset}: {control.IsEnabled}"));
                        Assert.All(others, control => Assert.True(control.IsEnabled, $"{control.Name}{control.Tag} on {preset} is off"));
                    }

                    // What the button does stays readable where it is off.
                    Assert.True(ToolTipService.GetShowOnDisabled(Named("ExtendedCloneBtn")));
                }, TimeSpan.FromMinutes(3), "The Extended card's test timed out.");
            }
            finally { SettingsManager.StampNintendoWire(0, wire); }
        }
    }
}
