using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// Picking several devices on the Devices page and hiding them from its
    /// lists (#611, design 1 of the owner's pick on 2026-11-29). The checks
    /// follow the approved board's Play steps: three keyboards picked show
    /// one panel for all three, Ctrl adds and takes away, Shift picks a run,
    /// Hide from List moves rows to the Hidden fold and Show in List brings
    /// them back, the batch chips read all, some or none, and a drop carries
    /// every picked device.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class DevicesPickTests
    {
        private static DeviceRowViewModel Row(string name, string typeKey, bool online = true)
            => new DeviceRowViewModel
            {
                InstanceGuid = Guid.NewGuid(), DeviceName = name, ProductName = name,
                DeviceTypeKey = typeKey, DevicePath = "path:" + name + Guid.NewGuid(), IsOnline = online,
            };

        /// <summary>The reporter's list in the issue: a Flydigi Vader 5 Pro,
        /// keyboards and mice.</summary>
        private static (DevicesViewModel Vm, DeviceRowViewModel[] Rows) Setup()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            var vm = new DevicesViewModel();
            var rows = new[]
            {
                Row("Flydigi Vader 5 Pro", "Gamepad"),
                Row("ITE Device(8258)", "Keyboard"),
                Row("Node 75 HP ISO Dongle", "Keyboard"),
                Row("Razer Viper V3 Pro", "Keyboard"),
                Row("HIDI2C Device", "Mouse"),
                Row("Old Pad", "Gamepad", online: false),
            };
            foreach (var row in rows) vm.Devices.Add(row);
            vm.RefreshCounts();
            return (vm, rows);
        }

        [Fact]
        public void NothingIsPicked_UntilARowIs()
        {
            var (vm, _) = Setup();
            Assert.True(vm.HasNoPick);
            Assert.False(vm.IsBatch);
            Assert.Null(vm.SelectedDevice);
            Assert.Empty(vm.PickedDevices);
        }

        [Fact]
        public void OneDevicePicked_IsTheSelectedDevice_AndSeveralAreNone()
        {
            var (vm, r) = Setup();
            vm.SetPicked(new[] { r[1] });
            Assert.Same(r[1], vm.SelectedDevice);
            Assert.False(vm.IsBatch);
            Assert.False(vm.HasNoPick);

            vm.SetPicked(new[] { r[1], r[2], r[3] });
            Assert.Null(vm.SelectedDevice);
            Assert.True(vm.IsBatch);
            Assert.Equal(3, vm.PickedCount);
            Assert.Equal(string.Format(Strings.Instance.Devices_SelectedCount_Format, 3), vm.BatchTitle);
            Assert.Equal("Keyboard", vm.BatchKinds);
            Assert.False(vm.HasBatchMore);
            Assert.Equal(3, vm.BatchStack.Count);
            Assert.True(vm.BatchStack[0].IsFront);
            Assert.Same(r[1], vm.BatchStack[0].Row);
            // The stack is centered: the middle tile stands at the middle.
            Assert.Equal(0, vm.BatchStack[1].X);
            Assert.Equal(-vm.BatchStack[0].X, vm.BatchStack[2].X);
            Assert.True(vm.BatchStack[0].Z > vm.BatchStack[2].Z);
        }

        [Fact]
        public void APick_FollowsTheSelectedDevice_WhenSomethingElseSetsIt()
        {
            var (vm, r) = Setup();
            vm.SetPicked(new[] { r[1], r[2] });
            // A search's landing or a program names one device.
            vm.SelectedDevice = r[4];
            Assert.Equal(new[] { r[4] }, vm.PickedDevices);
            vm.SelectedDevice = null;
            Assert.True(vm.HasNoPick);
        }

        [Fact]
        public void APick_LeavesOutWhatThePageDoesNotHold_AndRepeats()
        {
            var (vm, r) = Setup();
            var stranger = Row("Not Here", "Mouse");
            vm.SetPicked(new[] { r[1], stranger, r[1], r[2] });
            Assert.Equal(new[] { r[1], r[2] }, vm.PickedDevices);
        }

        [Fact]
        public void ThePanelNamesFour_AndCountsTheRest()
        {
            var (vm, r) = Setup();
            vm.SetPicked(r);
            Assert.Equal(4, vm.BatchNames.Count);
            Assert.True(vm.HasBatchMore);
            Assert.Equal(string.Format(Strings.Instance.Devices_SelectedMore_Format, 2), vm.BatchMore);
            Assert.Equal("Gamepad, Keyboard, Mouse", vm.BatchKinds);
        }

        /// <summary>The device service lets go of every Devices page event
        /// it wired, the pick bar's two (#611) among them.</summary>
        [Fact]
        public void TheDeviceService_UnwiresEveryEventItWired()
        {
            var vm = new MainViewModel();
            var service = new PadForge.Services.DeviceService(vm, new PadForge.Services.SettingsService(vm));
            List<string> Held() => typeof(DevicesViewModel)
                .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Where(f => typeof(Delegate).IsAssignableFrom(f.FieldType))
                .Where(f => f.GetValue(vm.Devices) is Delegate d
                    && d.GetInvocationList().Any(h => ReferenceEquals(h.Target, service)))
                .Select(f => f.Name).ToList();

            service.WireEvents();
            Assert.Contains("ListHidingRequested", Held());
            Assert.Contains("BatchSlotRequested", Held());
            service.UnwireEvents();
            Assert.Empty(Held());
        }

        [Fact]
        public void HideFromList_MovesTheRowsToTheHiddenFold_AndShowInListBack()
        {
            var (vm, r) = Setup();
            var listed = new List<(IReadOnlyList<Guid> Devices, bool Hidden)>();
            vm.ListHidingRequested += (_, request) => listed.Add(request);

            vm.SetPicked(new[] { r[2], r[3] });
            Assert.True(vm.CanHidePicked);
            Assert.False(vm.CanShowPicked);
            vm.HideFromListCommand.Execute(null);

            Assert.True(r[2].IsHiddenFromList && r[3].IsHiddenFromList);
            Assert.True(vm.HasNoPick);
            Assert.False(vm.Shows(DevicePageList.Main, r[2]));
            Assert.True(vm.Shows(DevicePageList.Hidden, r[2]));
            Assert.True(vm.Shows(DevicePageList.Main, r[1]));
            Assert.False(vm.Shows(DevicePageList.Hidden, r[1]));
            Assert.Equal(2, vm.HiddenCount);
            Assert.True(vm.HasHidden);
            Assert.Equal("Node 75 HP ISO Dongle, Razer Viper V3 Pro", vm.HiddenHint);
            var hid = Assert.Single(listed);
            Assert.True(hid.Hidden);
            Assert.Equal(new[] { r[2].InstanceGuid, r[3].InstanceGuid }, hid.Devices);

            // Picked in the fold: Show in List.
            vm.SetPicked(new[] { r[2] });
            Assert.False(vm.CanHidePicked);
            Assert.True(vm.CanShowPicked);
            vm.ShowInListCommand.Execute(null);
            Assert.False(r[2].IsHiddenFromList);
            Assert.True(vm.Shows(DevicePageList.Main, r[2]));
            Assert.Equal(1, vm.HiddenCount);
            Assert.Equal("Razer Viper V3 Pro", vm.HiddenHint);
            Assert.False(listed.Last().Hidden);
        }

        [Fact]
        public void AHiddenRowThatIsNotConnected_StandsInTheHiddenFold_NotInNotConnected()
        {
            var (vm, r) = Setup();
            var old = r[5];
            Assert.True(vm.Shows(DevicePageList.NotConnected, old));
            vm.SetHiddenFromList(new[] { old }, true);
            Assert.False(vm.Shows(DevicePageList.NotConnected, old));
            Assert.True(vm.Shows(DevicePageList.Hidden, old));
            Assert.Equal(0, vm.NotConnectedCount);
            // The segments still apply: Connected leaves it out.
            vm.Connection = DeviceConnection.Connected;
            Assert.False(vm.Shows(DevicePageList.Hidden, old));
            vm.Connection = DeviceConnection.All;
        }

        [Fact]
        public void EveryRowHidden_IsNoNoMatch_WithNoFilter()
        {
            var (vm, r) = Setup();
            vm.SetHiddenFromList(r, true);
            Assert.False(vm.ShowNoMatch);
            Assert.Equal(r.Length, vm.HiddenCount);
            // A search that matches nothing still says so.
            vm.SearchText = "zzz";
            Assert.True(vm.ShowNoMatch);
        }

        [Fact]
        public void TheConnectedCount_StillCountsHiddenDevices()
        {
            var (vm, r) = Setup();
            int before = vm.ConnectedTotal;
            vm.SetHiddenFromList(new[] { r[1], r[2] }, true);
            Assert.Equal(before, vm.ConnectedTotal);
        }

        [Fact]
        public void TheBatchChips_ReadAllSomeOrNone_AndAClickAssignsAllOrTakesAllOff()
        {
            var (vm, r) = Setup();
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 0, SlotNumber = 1, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Xbox });
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 3, SlotNumber = 2, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Nintendo });
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[1].InstanceGuid, MapTo = 3 });

            vm.SetPicked(new[] { r[1], r[2] });
            Assert.Equal(2, vm.BatchSlotItems.Count);
            var xbox = vm.BatchSlotItems[0];
            var nintendo = vm.BatchSlotItems[1];
            Assert.False(xbox.IsAssigned || xbox.IsPartly);
            Assert.True(nintendo.IsPartly);
            Assert.False(nintendo.IsAssigned);

            var asks = new List<(int PadIndex, bool Assign, IReadOnlyList<Guid> Devices)>();
            vm.BatchSlotRequested += (_, request) => asks.Add(request);
            // Some on Nintendo: a click puts all on.
            vm.BatchToggleSlotCommand.Execute(3);
            Assert.True(asks.Last().Assign);
            Assert.Equal(new[] { r[1].InstanceGuid, r[2].InstanceGuid }, asks.Last().Devices);
            // All on: a click takes all off.
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[2].InstanceGuid, MapTo = 3 });
            vm.RefreshBatchSlots();
            Assert.True(vm.BatchSlotItems[1].IsAssigned);
            Assert.False(vm.BatchSlotItems[1].IsPartly);
            vm.BatchToggleSlotCommand.Execute(3);
            Assert.False(asks.Last().Assign);

            // One device picked: no batch chips.
            vm.SetPicked(new[] { r[1] });
            Assert.Empty(vm.BatchSlotItems);
        }

        /// <summary>A profile or the other PC can take the device off while the
        /// question stands. A yes then has nothing left to take off, and puts
        /// nothing on.</summary>
        [Fact]
        public void AYesForADeviceThatIsOffByNow_PutsItNotBackOn()
        {
            var (vm, r) = Setup();
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[1].InstanceGuid, MapTo = 3 });
            vm.SetPicked(new[] { r[1] });
            var toggled = new List<int>();
            vm.ToggleSlotRequested += (_, slot) => toggled.Add(slot);
            vm.ConfirmUnassign = (_, _) => true;
            vm.ToggleSlotCommand.Execute(3);
            Assert.Equal(new[] { 3 }, toggled);

            vm.ConfirmUnassign = (_, _) =>
            {
                lock (SettingsManager.UserSettings.SyncRoot) SettingsManager.UserSettings.Items.Clear();
                return true;
            };
            vm.ToggleSlotCommand.Execute(3);
            Assert.Equal(new[] { 3 }, toggled);

            // A click on a chip that is off asks nothing and puts the device on.
            vm.ToggleSlotCommand.Execute(3);
            Assert.Equal(new[] { 3, 3 }, toggled);
        }

        /// <summary>A click on a batch chip, or an assignment made anywhere
        /// else, changes the chips' states in place: the same items stay, so a
        /// chip pressed from the keyboard keeps the focus. A controller made
        /// or deleted builds them again.</summary>
        [Fact]
        public void TheBatchChips_KeepTheirItems_UntilTheControllersChange()
        {
            var (vm, r) = Setup();
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 0, SlotNumber = 1, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Xbox });
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 3, SlotNumber = 2, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Nintendo });
            vm.SetPicked(new[] { r[1], r[2] });
            var xbox = vm.BatchSlotItems[0];
            var nintendo = vm.BatchSlotItems[1];

            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[1].InstanceGuid, MapTo = 0 });
            vm.RefreshBatchSlots();
            Assert.Same(xbox, vm.BatchSlotItems[0]);
            Assert.Same(nintendo, vm.BatchSlotItems[1]);
            Assert.True(xbox.IsPartly);

            // A third controller: the chips are built again, all three.
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 5, SlotNumber = 3, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Extended });
            vm.RefreshBatchSlots();
            Assert.Equal(new[] { 0, 3, 5 }, vm.BatchSlotItems.Select(c => c.PadIndex));
            Assert.True(vm.BatchSlotItems[0].IsPartly);
        }

        /// <summary>With no controller made, the panel for several devices
        /// leaves Used By out: New Controller takes one device, so the line
        /// would hold its label alone. It comes back with the first
        /// controller.</summary>
        [Fact]
        public void WithNoController_UsedByIsLeftOut()
        {
            var (vm, r) = Setup();
            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.SetPicked(new[] { r[1], r[2] });
            Assert.True(vm.IsBatch);
            Assert.False(vm.HasBatchSlots);

            raised.Clear();
            vm.ActiveSlotItems.Add(new SlotButtonItem { PadIndex = 0, SlotNumber = 1, TypeNumber = 1, VcType = PadForge.Engine.VirtualControllerType.Xbox });
            vm.RefreshBatchSlots();
            Assert.True(vm.HasBatchSlots);
            Assert.Contains(nameof(DevicesViewModel.HasBatchSlots), raised);
        }

        /// <summary>Every path that makes or deletes a controller, or changes
        /// an assignment (the drop on the sidebar, a controller page's X, a
        /// one-device chip), ends in RefreshSlotButtons, so the chips for
        /// several picked devices follow it.</summary>
        [Fact]
        public void RefreshSlotButtons_PutsTheBatchChipsInStep()
        {
            var (vm, r) = Setup();
            bool[] created = (bool[])SettingsManager.SlotCreated.Clone();
            using var orders = new SavedSlotOrders();
            try
            {
                Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
                vm.SetPicked(new[] { r[1], r[2] });
                vm.RefreshSlotButtons();
                Assert.Empty(vm.BatchSlotItems);

                // A controller is made, and the two devices are dropped on it.
                SettingsManager.SlotCreated[0] = true;
                SettingsManager.XboxSlotOrder.Add(0);
                lock (SettingsManager.UserSettings.SyncRoot)
                {
                    SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[1].InstanceGuid, MapTo = 0 });
                    SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = r[2].InstanceGuid, MapTo = 0 });
                }
                vm.RefreshSlotButtons();
                var chip = Assert.Single(vm.BatchSlotItems);
                Assert.Equal(0, chip.PadIndex);
                Assert.True(chip.IsAssigned);
                Assert.False(chip.IsPartly);
            }
            finally
            {
                Array.Copy(created, SettingsManager.SlotCreated, created.Length);
            }
        }

        [Fact]
        public void RemovingAPickedDevice_TakesItOutOfThePick()
        {
            var (vm, r) = Setup();
            vm.SetPicked(new[] { r[1], r[2], r[3] });
            vm.RemoveDevice(r[2]);
            Assert.Equal(new[] { r[1], r[3] }, vm.PickedDevices);
            Assert.True(vm.IsBatch);
        }

        // ── The drop and the removal ──

        [Fact]
        public void ADrop_CarriesEveryPickedDevice_OrTheOne() => RunSta(() =>
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            var many = new DataObject();
            many.SetData(DevicesPage.DeviceGuidFormat, a);
            many.SetData(DevicesPage.DeviceGuidsFormat, new[] { a, b });
            Assert.Equal(new[] { a, b }, PadForge.MainWindow.DroppedDevices(many));

            var one = new DataObject(DevicesPage.DeviceGuidFormat, a);
            Assert.Equal(new[] { a }, PadForge.MainWindow.DroppedDevices(one));
            Assert.Empty(PadForge.MainWindow.DroppedDevices(new DataObject("Text", "x")));
            // The one device stays the format every drop has read.
            Assert.Equal("DeviceInstanceGuid", DevicesPage.DeviceGuidFormat);
        });

        private static void RunSta(Action body)
        {
            Exception failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try { body(); }
                catch (Exception e) { failure = e; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(30000), "the test timed out");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        [Fact]
        public void ARemovalOfSeveral_ClearsEachPairingFamilyOnce()
        {
            var ds3 = Row("DS3", "Gamepad");
            ds3.VendorId = PadForge.Services.Ds3PairingService.DS3_VID;
            ds3.ProductId = PadForge.Services.Ds3PairingService.DS3_PID;
            var move = Row("Move", "Gamepad");
            move.VendorId = PadForge.Services.Ds3PairingService.DS3_VID;
            move.ProductId = PadForge.Services.Ds3PairingService.MOVE_PID;
            Assert.Equal((true, false), DevicesPage.PairingFamilies(ds3));
            Assert.Equal((false, true), DevicesPage.PairingFamilies(move));
            Assert.Equal((false, false), DevicesPage.PairingFamilies(Row("Pad", "Gamepad")));

            // Both families' clears run, never one in place of the other.
            string code = File.ReadAllText(Path.Combine(OffLimitsSource.RepoRoot(), "PadForge.App", "Views", "DevicesPage.xaml.cs"));
            int ds3Clear = code.IndexOf("UnpairAllDs3()", StringComparison.Ordinal);
            int moveClear = code.IndexOf("UnpairAllMoveFamily()", StringComparison.Ordinal);
            Assert.True(ds3Clear > 0 && moveClear > ds3Clear);
            Assert.DoesNotContain("else if (isMoveFamily)", code.Substring(ds3Clear, moveClear - ds3Clear));
        }

        [Fact]
        public void CopyDetails_ForSeveral_JoinsEachDossier()
        {
            var a = Row("Pad A", "Gamepad");
            var b = Row("Pad B", "Gamepad");
            string one = DevicesPage.Dossier(a);
            Assert.StartsWith("PRODUCT   Pad A", one);
            Assert.Contains("APP GUID  " + a.InstanceGuid, one);
            Assert.Contains("PRODUCT   Pad B", DevicesPage.Dossier(b));
        }

        // ── The record ──

        [Fact]
        public void HiddenFromList_IsSaved_OnlyWhileSet()
        {
            var serializer = new XmlSerializer(typeof(UserDevice));
            string Write(UserDevice ud)
            {
                using var writer = new StringWriter();
                serializer.Serialize(writer, ud);
                return writer.ToString();
            }
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Pad" };
            Assert.DoesNotContain("HiddenFromList", Write(device));
            device.HiddenFromList = true;
            string text = Write(device);
            Assert.Contains("<HiddenFromList>true</HiddenFromList>", text);
            var back = (UserDevice)serializer.Deserialize(new StringReader(text));
            Assert.True(back.HiddenFromList);
        }

        /// <summary>5.x's Hide Device flag was IsHidden, removed in
        /// fb6718901. A file that still carries it opens with the device in
        /// its group: Hidden reads only the new name.</summary>
        [Fact]
        public void AnOldIsHiddenFlag_OpensWithTheDeviceListed()
        {
            var serializer = new XmlSerializer(typeof(UserDevice));
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Pad" };
            using var writer = new StringWriter();
            serializer.Serialize(writer, device);
            string text = writer.ToString().Replace("</UserDevice>", "<IsHidden>true</IsHidden></UserDevice>");
            var back = (UserDevice)serializer.Deserialize(new StringReader(text));
            Assert.False(back.HiddenFromList);
        }
    }
}
