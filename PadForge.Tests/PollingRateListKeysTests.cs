using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Controls;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The arrow keys on a closed Polling Rate list that was never
    /// opened. WPF steps to the next entry whose item and container both
    /// read enabled (wpf ComboBox.cs SelectItemHelper), and the containers
    /// are made at the first opening, so the line between two groups was
    /// taken as an entry: Down stopped on it, and Custom Rate could not be
    /// reached by the keys.</summary>
    [Collection("WpfApplicationSingleton")]
    public class PollingRateListKeysTests
    {
        /// <summary>A key pressed on the box as the input system routes it:
        /// the tunneling event, then the bubbling one, which a tunneling
        /// handler that handled it leaves handled. The source is a window
        /// that is never shown.</summary>
        private static void Press(ComboBox box, Key key)
        {
            var source = new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = unchecked((int)0x80000000) });
            try
            {
                using var none = HeldModifiers.Say(ModifierKeys.None);
                var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                box.RaiseEvent(preview);
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent, Handled = preview.Handled });
            }
            finally { source.Dispose(); }
            Settle();
        }

        private static void Settle()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static PollingRateChoice Shown(ComboBox box)
        {
            var shown = Assert.IsType<PollingRateChoice>(box.SelectedItem);
            Assert.Same(shown, box.SelectionBoxItem);
            Assert.False(shown.IsSeparator);
            return shown;
        }

        [Fact]
        public void TheSettingsPagesClosedList_StepsOverTheLine()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                var box = Assert.IsType<ComboBox>(p.Settings.FindName("PollingRateList"));
                var vm = p.Vm.Settings;
                vm.PollingRateHz = 10000;
                Settle();
                Assert.False(box.IsDropDownOpen);
                Assert.Equal(10000, Shown(box).Hz);
                // A rate set by the source, as a load or a pick sets it, is no
                // choice of the user's: neither box on the row wrote it back.
                vm.PollingRateHz = 1500;
                Settle();
                vm.PollingRateHz = 10000;
                Settle();
                Assert.Equal(0, vm.PollingRateChoicesMade);

                Press(box, Key.Down);
                Assert.True(Shown(box).IsCustom);
                Assert.True(vm.SelectedPollingRateChoice.IsCustom);
                Assert.Equal(10000, vm.PollingRateHz);

                Press(box, Key.Up);
                Assert.Equal(10000, Shown(box).Hz);
                Assert.False(vm.PollingRateIsCustom);

                Press(box, Key.Up);
                Assert.Equal(8000, Shown(box).Hz);
                Assert.Equal(8000, vm.PollingRateHz);
            });
        }

        [Fact]
        public void TheProfileDialogsClosedList_StepsOverEachLine()
        {
            DialogTestHost.Run(() =>
            {
                var dialog = new ProfileDialog();
                try
                {
                    var box = Assert.IsType<ComboBox>(dialog.FindName("PollingRateBox"));
                    Assert.True(Shown(box).IsGlobal);

                    Press(box, Key.Down);
                    Assert.Equal(PollingRateLevels.Rates[0], Shown(box).Hz);
                    Assert.Equal(PollingRateLevels.Rates[0], dialog.PollingOverrideHz);

                    Press(box, Key.Up);
                    Assert.True(Shown(box).IsGlobal);
                    Assert.Equal(0, dialog.PollingOverrideHz);

                    box.SelectedItem = box.Items.Cast<PollingRateChoice>().Single(c => c.Hz == PollingRateLevels.Rates[^1] && !c.IsCustom);
                    Press(box, Key.Down);
                    Assert.True(Shown(box).IsCustom);
                    Press(box, Key.Up);
                    Assert.Equal(PollingRateLevels.Rates[^1], Shown(box).Hz);
                }
                finally { dialog.Close(); }
            });
        }

        /// <summary>The step itself: the next entry in the direction that is
        /// not a line, or none at either end.</summary>
        [Fact]
        public void AStepSkipsTheLinesAndStopsAtTheEnds()
        {
            var list = PollingRateLevels.Choices(0, withGlobal: true);
            Assert.True(list[1].IsSeparator);
            Assert.Equal(2, PollingRateLevels.Step(list, 0, +1));
            Assert.Equal(0, PollingRateLevels.Step(list, 2, -1));
            Assert.Equal(-1, PollingRateLevels.Step(list, 0, -1));
            Assert.Equal(list.Length - 1, PollingRateLevels.Step(list, list.Length - 3, +1));
            Assert.Equal(-1, PollingRateLevels.Step(list, list.Length - 1, +1));
            // From no selection a step lands on the first entry or the last.
            Assert.Equal(0, PollingRateLevels.Step(list, -1, +1));
        }
    }
}
