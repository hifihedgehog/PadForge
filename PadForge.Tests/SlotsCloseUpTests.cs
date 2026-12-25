using System;
using System.IO;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A controller is deleted, the ones behind it close up, and the
    /// next one is made at the index left over. The settings and the page of a
    /// controller go with it, and none of them stay behind for the next
    /// one.</summary>
    public partial class DeviceUnassignConfigLifecycleTests
    {
        /// <summary>The cards on Sticks &amp; Triggers hold their own copy of a
        /// device's settings. The reset at a delete left them alone.</summary>
        [Fact]
        public void ANewControllerDoesNotShowTheDeletedOnesStickAndTriggerSettings()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            int made = devices.CreateSlot();
            Assert.Equal(2, made);
            // A controller without a device, tuned on its page.
            vm.Pads[2].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[2].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[2].StickConfigs[0].SteeringModeIndex = 1;
            vm.Pads[2].TriggerConfigs[1].DeadZone = 40;

            var info = devices.DeleteSlot(2);
            input.OnSlotDeleted(2, info.Type, info.OldGroupPosition);
            Assert.Equal(2, devices.CreateSlot());

            AssertFreshCards(vm.Pads[2]);
        }

        /// <summary>The first of two controllers goes, and the second becomes
        /// the first. The index it stood at kept its settings.</summary>
        [Fact]
        public void ANewControllerDoesNotShowTheSettingsOfTheOneThatMovedUp()
        {
            var (vm, input, _, devices, _, b) = ArrangePendingTopologyEdit();
            vm.Pads[1].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[1].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[1].StickConfigs[0].SteeringModeIndex = 1;
            vm.Pads[1].TriggerConfigs[1].DeadZone = 40;
            vm.Pads[1].ForceOverallGain = 70;

            var info = devices.DeleteSlot(0);
            input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);

            // The controller that moved up has its own.
            Assert.Equal(1, vm.Pads[0].StickConfigs[0].MaxRangeX);
            Assert.Equal(33, vm.Pads[0].StickConfigs[1].DeadZoneY);
            Assert.Equal(1, vm.Pads[0].StickConfigs[0].SteeringModeIndex);
            Assert.Equal(40, vm.Pads[0].TriggerConfigs[1].DeadZone);
            Assert.Equal(70, vm.Pads[0].ForceOverallGain);

            Assert.Equal(1, devices.CreateSlot());
            AssertFreshCards(vm.Pads[1]);
            Assert.Equal(100, vm.Pads[1].ForceOverallGain);
        }

        /// <summary>The last device leaves a controller, and its settings
        /// leave the page with it.</summary>
        [Fact]
        public void AControllerWithoutADeviceDoesNotShowTheLastOnesSettings()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            vm.Pads[1].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[1].TriggerConfigs[1].DeadZone = 40;
            vm.Pads[1].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[1].StickConfigs[0].SteeringModeIndex = 1;

            Assert.True(devices.SetDeviceSlotAssignment(OtherGuid, 1, false));
            input.RefreshAfterDeviceAssignmentChange();

            Assert.Null(vm.Pads[1].SelectedMappedDevice);
            AssertFreshCards(vm.Pads[1]);
        }

        private static void AssertFreshCards(PadViewModel pad)
        {
            Assert.Equal(100, pad.StickConfigs[0].MaxRangeX);
            Assert.Equal(100, pad.LeftMaxRangeX);
            Assert.Equal(0, pad.StickConfigs[1].DeadZoneY);
            Assert.Equal(0, pad.RightDeadZoneY);
            Assert.Equal(0, pad.StickConfigs[0].SteeringModeIndex);
            Assert.Equal(0, pad.TriggerConfigs[1].DeadZone);
            Assert.Equal(0, pad.RightTriggerDeadZone);
        }

        /// <summary>Where a controller's page stands goes with the controller:
        /// its section, and the view its other sections were on. The index left
        /// over starts as a new controller's.</summary>
        [Fact]
        public void APagesPlaceMovesWithItsController()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            vm.Pads[1].SelectedConfigTab = PadViewModel.MappingsTabIndex;
            vm.Pads[1].SelectedConfigTab = 3;
            Assert.Equal(1, vm.Pads[1].ButtonsViewIndex);

            var info = devices.DeleteSlot(0);
            Assert.Equal(-1, InputService.SlotAfterClosingUp(0));
            Assert.Equal(0, InputService.SlotAfterClosingUp(1));
            Assert.Equal(-1, InputService.SlotAfterClosingUp(-1));
            input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);

            Assert.Equal(3, vm.Pads[0].SelectedConfigTab);
            Assert.Equal(1, vm.Pads[0].ButtonsViewIndex);
            Assert.Equal(0, vm.Pads[1].SelectedConfigTab);
            Assert.Equal(0, vm.Pads[1].ButtonsViewIndex);
        }

        /// <summary>The window follows the open page's controller to its new
        /// number, after the slots closed up, and leaves a page whose
        /// controller a profile took away.</summary>
        [Fact]
        public void TheOpenPageFollowsItsController()
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "MainWindow.xaml.cs"));
            int at = text.IndexOf("private void DeleteSlotNow(int slotIndex)", StringComparison.Ordinal);
            string body = text.Substring(at, text.IndexOf("//  Sidebar card drag reordering", at, StringComparison.Ordinal) - at);
            int asked = body.IndexOf("InputService.SlotAfterClosingUp(", StringComparison.Ordinal);
            int closed = body.IndexOf("_inputService.OnSlotDeleted(", StringComparison.Ordinal);
            int went = body.IndexOf("NavigateToSlot(", StringComparison.Ordinal);
            Assert.True(asked > body.IndexOf("_deviceService.DeleteSlot(", StringComparison.Ordinal));
            Assert.True(closed > asked);
            Assert.True(went > closed);

            at = text.IndexOf("_viewModel.NavControllerItemsRefreshed +=", StringComparison.Ordinal);
            body = text.Substring(at, 1200);
            Assert.Contains("LeavePageOfMissingController();", body);
        }

        private static string RepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "PadForge.sln")))
                dir = Path.GetDirectoryName(dir);
            return dir;
        }
    }
}
