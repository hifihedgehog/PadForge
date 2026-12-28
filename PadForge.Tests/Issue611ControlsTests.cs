using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PadForge.Common.Input;
using PadForge.Controls;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// The controls #611 changed, on the owner's pick of 2026-11-29. The
    /// battery meter's bolt stands after the meter in cold blue and breathes
    /// while the battery charges. The controller page's device pills hold
    /// their whole names and wrap. The X on a pill asks before it takes the
    /// device off the controller.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public sealed class Issue611ControlsTests
    {
        private static Rect On(FrameworkElement ground, FrameworkElement part)
            => part.TransformToAncestor(ground).TransformBounds(new Rect(part.RenderSize));

        private static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T hit) yield return hit;
                foreach (var deeper in Under<T>(child)) yield return deeper;
            }
        }

        // ── The battery meter ──

        [Fact]
        public void TheMeter_GrowsByTheBoltsRoom_WhileItCharges()
        {
            Assert.Equal(26, BatteryMeter.UnitsWide(false));
            Assert.Equal(34.5, BatteryMeter.UnitsWide(true));
            // The bolt stands after the cap, which ends at 25.5, and inside
            // the room, the meter's height tall.
            Assert.True(BatteryMeter.BoltPoints.Min(p => p.X) >= 25.5 + 1.5);
            Assert.True(BatteryMeter.BoltPoints.Max(p => p.X) <= BatteryMeter.UnitsWide(true));
            Assert.Equal(0, BatteryMeter.BoltPoints.Min(p => p.Y));
            Assert.Equal(BatteryMeter.UnitHeight, BatteryMeter.BoltPoints.Max(p => p.Y));
            // It breathes while it charges under 100 and holds at 100.
            Assert.True(BatteryMeter.BreathesAt(true, 50));
            Assert.True(BatteryMeter.BreathesAt(true, 0));
            Assert.False(BatteryMeter.BreathesAt(true, 100));
            Assert.False(BatteryMeter.BreathesAt(false, 50));
            Assert.False(BatteryMeter.BreathesAt(true, -1));
            // A cycle of 2 seconds, as the approved board breathes.
            Assert.Equal(TimeSpan.FromSeconds(1), BatteryMeter.BreathTime);
            Assert.Equal(0.35, BatteryMeter.BreathLow);
        }

        [Fact]
        public void TheBolt_BreathesOnlyWhileItCharges_InFront_WithMotionOn() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var motion = BatteryMeter.MotionEnabled;
            var front = BatteryMeter.AppInFront;
            bool inFront = true;
            BatteryMeter.MotionEnabled = () => true;
            BatteryMeter.AppInFront = () => inFront;
            var meter = new BatteryMeter { Percent = 50, Charging = true, HorizontalAlignment = HorizontalAlignment.Left };
            var window = new Window
            {
                Width = 300, Height = 200, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000, Content = new Grid { Children = { meter } },
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                PageRenderDump.Settle(dispatcher);
                Assert.True(meter.IsBreathing, "a charging meter that is in front does not breathe");
                Assert.InRange(meter.ActualWidth, 34.4, 34.8); // 34.5, laid out on whole pixels

                // Behind another window: the bolt holds at full.
                inFront = false;
                meter.FollowApp();
                Assert.False(meter.IsBreathing);
                Assert.Equal(1.0, meter.BoltLevel);
                inFront = true;
                meter.FollowApp();
                Assert.True(meter.IsBreathing);

                // On a page that is collapsed, as the main window keeps the
                // pages it does not show: the bolt holds, and breathes again
                // when the page shows.
                var page = (Grid)meter.Parent;
                page.Visibility = Visibility.Collapsed;
                Assert.False(meter.IsVisible);
                Assert.False(meter.IsBreathing);
                Assert.Equal(1.0, meter.BoltLevel);
                page.Visibility = Visibility.Visible;
                Assert.True(meter.IsBreathing);

                // Full on its cable: steady.
                meter.Percent = 100;
                Assert.False(meter.IsBreathing);
                Assert.Equal(1.0, meter.BoltLevel);
                meter.Percent = 60;
                Assert.True(meter.IsBreathing);

                // Off its cable: no bolt and no room for one.
                meter.Charging = false;
                window.UpdateLayout();
                Assert.False(meter.IsBreathing);
                Assert.InRange(meter.ActualWidth, 25.9, 26.4);

                // Windows' animations off: no breath.
                BatteryMeter.MotionEnabled = () => false;
                meter.Charging = true;
                Assert.False(meter.IsBreathing);
            }
            finally
            {
                window.Close();
                BatteryMeter.MotionEnabled = motion;
                BatteryMeter.AppInFront = front;
            }
            // A meter put away keeps no clock.
            Assert.False(meter.IsBreathing);
        }, TimeSpan.FromMinutes(2), "The battery meter test timed out.");

        /// <summary>What a breathing bolt costs, measured in isolation as the
        /// halo's breath was (2026-07-16): one charging meter in a shown
        /// window, after ten seconds to settle, fifteen seconds breathing and
        /// fifteen held, five times, the process's CPU over each window. It runs only when
        /// PADFORGE_MEASURE_BOLT_DIR names a folder for bolt-cost.txt.</summary>
        [Fact]
        public void TheBolt_BreathingCost_IsMeasured()
        {
            string dir = Environment.GetEnvironmentVariable("PADFORGE_MEASURE_BOLT_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var motion = BatteryMeter.MotionEnabled;
                var front = BatteryMeter.AppInFront;
                bool inFront = false;
                BatteryMeter.MotionEnabled = () => true;
                BatteryMeter.AppInFront = () => inFront;
                var meter = new BatteryMeter { Percent = 64, Charging = true, HorizontalAlignment = HorizontalAlignment.Left };
                var window = new Window
                {
                    Width = 300, Height = 200, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = new Grid { Children = { meter } },
                };
                var lines = new List<string>();
                var process = System.Diagnostics.Process.GetCurrentProcess();
                void Run(bool breathe, double seconds, bool keep)
                {
                    inFront = breathe;
                    meter.FollowApp();
                    Assert.Equal(breathe, meter.IsBreathing);
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(seconds),
                        System.Windows.Threading.DispatcherPriority.Normal, (_, _) => frame.Continue = false, dispatcher);
                    process.Refresh();
                    var cpu = process.TotalProcessorTime;
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    timer.Stop();
                    process.Refresh();
                    double used = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    double wall = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (keep)
                        lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0}\t{1:F0} ms CPU in {2:F1} s\t{3:F2}% of a core", breathe ? "breathing" : "held", used, wall / 1000, 100 * used / wall));
                }
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Run(false, 10, keep: false);
                    for (int i = 0; i < 5; i++)
                    {
                        Run(true, 15, keep: true);
                        Run(false, 15, keep: true);
                    }
                    System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "bolt-cost.txt"), lines);
                }
                finally
                {
                    window.Close();
                    BatteryMeter.MotionEnabled = motion;
                    BatteryMeter.AppInFront = front;
                }
            }, TimeSpan.FromMinutes(4), "The bolt's cost measurement timed out.");
        }

        // ── The device pills ──

        [Fact]
        public void TheWrapPanel_TakesTheWholeWidth_OnlyOnceItWraps() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var panel = new LineFillWrapPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < 3; i++) panel.Children.Add(new Border { Width = 100, Height = 20 });
            panel.Measure(new Size(400, double.PositiveInfinity));
            Assert.Equal(300, panel.DesiredSize.Width, 3);
            Assert.False(panel.RunsToSecondLine(400));
            panel.Measure(new Size(250, double.PositiveInfinity));
            Assert.Equal(250, panel.DesiredSize.Width, 3);
            Assert.True(panel.RunsToSecondLine(250));
            Assert.Equal(40, panel.DesiredSize.Height, 3);
        }, TimeSpan.FromMinutes(1), "The wrap panel test timed out.");

        /// <summary>Long names stand whole in their pills, beside the label,
        /// at the widths of two windows. At the narrower the pills take two
        /// lines and Add Device starts under them.</summary>
        [Fact]
        public void ThePills_HoldWholeNames_BesideTheLabel() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var vm = new PadViewModel(0) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
            var page = new PadPage { DataContext = vm };
            var window = new Window
            {
                Width = 1720, Height = 900, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000, Content = page,
            };
            try
            {
                window.Show();
                var label = (TextBlock)page.FindName("DrivenByLabel");
                var list = (ListBox)page.FindName("DrivenByList");
                var add = (FrameworkElement)page.FindName("AddDeviceButton");
                foreach (string name in new[] { "DualSense Wireless Controller", "Logitech G29 Driving Force Racing Wheel",
                             "Xbox Series X GIP Controller" })
                    vm.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { Name = name, IsOnline = false });
                foreach (double width in new[] { 1720.0, 1100.0 })
                {
                    window.Width = width;
                    window.UpdateLayout();
                    PageRenderDump.Settle(dispatcher);
                    window.UpdateLayout();
                    var pills = Enumerable.Range(0, list.Items.Count)
                        .Select(i => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(i)).ToList();
                    Assert.All(pills, Assert.NotNull);
                    var l = On(page, label);
                    foreach (var pill in pills)
                    {
                        Assert.True(On(page, pill).Left >= l.Right, $"{width}: a pill stands under the label");
                        var name = Under<TextBlock>(pill).Single(t => t.Name == "PillName");
                        Assert.True(name.ActualHeight < name.FontSize * 2.2, $"{width}: \"{name.Text}\" wrapped in its pill");
                    }
                    var lines = pills.Select(p => Math.Round(On(page, p).Top, 1)).Distinct().ToList();
                    if (width == 1720.0)
                    {
                        Assert.Single(lines);
                        Assert.Equal(Math.Round(On(page, pills[0]).Top, 1), Math.Round(On(page, add).Top, 1));
                    }
                    else
                    {
                        Assert.True(lines.Count >= 2, $"control: the three pills take {lines.Count} line at {width}");
                        Assert.True(On(page, add).Top >= lines.Max() + 1, "Add Device stands beside the first line of pills");
                    }
                }
            }
            finally
            {
                window.Close();
            }
        }, TimeSpan.FromMinutes(3), "The pills test timed out.");

        // ── The X ──

        [Fact]
        public void TheUnassignQuestion_NamesTheDeviceAndTheController_AndTheSwitchesWhenTheyGoOff()
        {
            var q = PadPage.UnassignQuestionFor("Pad", "Xbox #1", lastController: true, hidingOn: true);
            Assert.Equal(Strings.Instance.Pad_UnassignConfirmTitle, q.Title);
            Assert.Equal(string.Format(Strings.Instance.Pad_UnassignConfirm_Format, "Pad", "Xbox #1"), q.Message);
            Assert.Equal(Strings.Instance.Common_Unassign, q.Action);
            Assert.Equal(Strings.Instance.Pad_UnassignConfirmLast, q.Detail);
            Assert.Null(PadPage.UnassignQuestionFor("Pad", "Xbox #1", lastController: false, hidingOn: true).Detail);
            Assert.Null(PadPage.UnassignQuestionFor("Pad", "Xbox #1", lastController: true, hidingOn: false).Detail);
        }

        [Fact]
        public void TheX_AsksFirst_AndTakesTheDeviceOffOnlyOnYes() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var confirm = PadPage.ConfirmUnassign;
            var vm = new PadViewModel(2) { OutputType = PadForge.Engine.VirtualControllerType.Xbox };
            var page = new PadPage { DataContext = vm };
            var device = new PadViewModel.MappedDeviceInfo { Name = "DualSense Wireless Controller", InstanceGuid = Guid.NewGuid() };
            var asked = new List<PadPage.UnassignQuestion>();
            var raised = new List<(int SlotIndex, Guid Device)>();
            page.UnassignDeviceRequested += (_, request) => raised.Add(request);
            try
            {
                PadPage.ConfirmUnassign = (_, q) => { asked.Add(q); return false; };
                Assert.False(page.AskToUnassign(vm, device, null));
                Assert.Single(asked);
                Assert.Empty(raised);
                Assert.Contains("DualSense Wireless Controller", asked[0].Message);
                Assert.Contains(vm.OutputTypeDisplayName + " #" + vm.TypeInstanceLabel, asked[0].Message);

                PadPage.ConfirmUnassign = (_, q) => { asked.Add(q); return true; };
                Assert.True(page.AskToUnassign(vm, device, null));
                Assert.Equal((2, device.InstanceGuid), Assert.Single(raised));
            }
            finally
            {
                PadPage.ConfirmUnassign = confirm;
            }
        }, TimeSpan.FromMinutes(2), "The X test timed out.");

        /// <summary>A click on a lit chip beside Used By takes the device off
        /// the controller and its inputs out of the mappings there, as the X
        /// does, so it asks the same. On no, the chip is lit as before. A
        /// click on a chip that is off asks nothing.</summary>
        [Fact]
        public void ALitChip_AsksAsTheXDoes_AndStaysLitOnNo() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var confirm = PadPage.ConfirmUnassign;
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            var asked = new List<PadPage.UnassignQuestion>();
            bool answer = false;
            Window window = null;
            try
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                var vm = new DevicesViewModel();
                DeviceRowViewModel Add(string name)
                {
                    var row = new DeviceRowViewModel
                    {
                        InstanceGuid = Guid.NewGuid(), DeviceName = name, ProductName = name,
                        DeviceTypeKey = "Gamepad", DevicePath = "path:" + name, IsOnline = true,
                    };
                    vm.Devices.Add(row);
                    return row;
                }
                var pad = Add("DualSense Wireless Controller");
                var other = Add("Xbox Wireless Controller");
                vm.RefreshCounts();
                var page = new DevicesPage { DataContext = vm };
                window = new Window
                {
                    Width = 1280, Height = 900, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                window.Show();
                vm.SetPicked(new[] { pad });
                foreach (int slot in new[] { 0, 3 })
                    vm.ActiveSlotItems.Add(new SlotButtonItem
                    {
                        PadIndex = slot, SlotNumber = slot + 1, TypeNumber = slot + 1,
                        VcType = PadForge.Engine.VirtualControllerType.Xbox, IsAssigned = slot == 0,
                    });
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();
                PadPage.ConfirmUnassign = (_, q) => { asked.Add(q); return answer; };

                // The answer is no.
                var raised = new List<int>();
                vm.ToggleSlotRequested += (_, slot) => raised.Add(slot);
                var lit = Chip(page, "UsedByChips", 0);
                Assert.True(lit.IsChecked);
                Click(lit);
                Assert.Empty(raised);
                Assert.Equal(PadPage.UnassignQuestionFor(pad.DeviceName, vm.ActiveSlotItems[0].Label, false, false), Assert.Single(asked));
                Assert.True(lit.IsChecked);

                // Two devices, both on the controller.
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = other.InstanceGuid, MapTo = 0 });
                vm.SetPicked(new[] { pad, other });
                foreach (int slot in new[] { 0, 3 })
                    vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = slot, SlotNumber = slot + 1, TypeNumber = slot + 1, VcType = PadForge.Engine.VirtualControllerType.Xbox });
                vm.RefreshBatchSlots();
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();
                var batch = new List<bool>();
                vm.BatchSlotRequested += (_, request) => batch.Add(request.Assign);
                lit = Chip(page, "BatchUsedByChips", 0);
                Assert.True(lit.IsChecked);
                Click(lit);
                Assert.Empty(batch);
                Assert.Equal(2, asked.Count);
                Assert.Contains(pad.DeviceName, asked[1].Message);
                Assert.Contains(other.DeviceName, asked[1].Message);
                Assert.True(lit.IsChecked);

                // Off to on asks nothing, and yes takes them off.
                Click(Chip(page, "BatchUsedByChips", 1));
                Assert.True(Assert.Single(batch));
                answer = true;
                Click(Chip(page, "BatchUsedByChips", 0));
                Assert.Equal(3, asked.Count);
                Assert.Equal(new[] { true, false }, batch);
            }
            finally
            {
                window?.Close();
                PadPage.ConfirmUnassign = confirm;
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
            }
        }, TimeSpan.FromMinutes(2), "The chip test timed out.");

        /// <summary>The Used By chips of several picked devices count for a
        /// screen reader as those of one device do: "1 of 2" for the first of
        /// two. The label that leads them is an item of the list and is not
        /// counted, and a controller more counts them again.</summary>
        [Fact]
        public void TheChipsOfSeveralDevices_CountWithoutTheirLabel() => PageRenderDumpPages.WithApp((app, dispatcher) =>
        {
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            Window window = null;
            try
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                var vm = new DevicesViewModel();
                DeviceRowViewModel Add(string name)
                {
                    var row = new DeviceRowViewModel
                    {
                        InstanceGuid = Guid.NewGuid(), DeviceName = name, ProductName = name,
                        DeviceTypeKey = "Gamepad", DevicePath = "path:" + name, IsOnline = true,
                    };
                    vm.Devices.Add(row);
                    return row;
                }
                var picked = new[] { Add("DualSense Wireless Controller"), Add("Xbox Wireless Controller") };
                vm.RefreshCounts();
                var page = new DevicesPage { DataContext = vm };
                window = new Window
                {
                    Width = 1280, Height = 900, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = page,
                };
                window.Show();
                vm.SetPicked(picked);
                void Controller(int slot) => vm.ActiveSlotItems.Add(new SlotButtonItem
                {
                    PadIndex = slot, SlotNumber = slot + 1, TypeNumber = slot + 1, VcType = PadForge.Engine.VirtualControllerType.Xbox,
                });
                Controller(0);
                Controller(3);
                vm.RefreshBatchSlots();
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();

                var chips = (ItemsControl)page.FindName("BatchUsedByChips");
                (int Place, int Of) Read(object item)
                {
                    var container = chips.ItemContainerGenerator.ContainerFromItem(item);
                    return (System.Windows.Automation.AutomationProperties.GetPositionInSet(container),
                        System.Windows.Automation.AutomationProperties.GetSizeOfSet(container));
                }
                Assert.Equal(new[] { (1, 2), (2, 2) }, vm.BatchSlotItems.Select(chip => Read(chip)));
                Assert.Equal((-1, -1), Read(page.FindName("BatchUsedByLabel")));

                Controller(5);
                vm.RefreshBatchSlots();
                PageRenderDump.Settle(dispatcher);
                window.UpdateLayout();
                Assert.Equal(new[] { (1, 3), (2, 3), (3, 3) }, vm.BatchSlotItems.Select(chip => Read(chip)));
            }
            finally
            {
                window?.Close();
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
            }
        }, TimeSpan.FromMinutes(2), "The chip count test timed out.");

        private static System.Windows.Controls.Primitives.ToggleButton Chip(DevicesPage page, string list, int index)
            => Under<System.Windows.Controls.Primitives.ToggleButton>((ItemsControl)page.FindName(list)).ElementAt(index);

        /// <summary>A click as the mouse makes one: the button changes, then
        /// its command runs.</summary>
        private static void Click(System.Windows.Controls.Primitives.ToggleButton button)
            => typeof(System.Windows.Controls.Primitives.ToggleButton)
                .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(button, null);
    }
}
