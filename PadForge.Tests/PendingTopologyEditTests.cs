using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests
{
    public partial class DeviceUnassignConfigLifecycleTests
    {
        [Theory]
        [InlineData("assign")]
        [InlineData("unassign-slot")]
        [InlineData("unassign-all")]
        [InlineData("remove")]
        [InlineData("create")]
        [InlineData("delete")]
        [InlineData("remote-unassign")]
        public async Task TopologyChangesPreserveAnotherSlotsPendingMappingAndTuning(string operation)
        {
            var oldHook = SettingsService.AfterMappingSetsRefreshed;
            bool oldStale = InputService.VmMappingsStale;
            bool oldReload = InputService.SuppressMappingEditPush;
            LinkAssignmentChannel client = null, server = null;
            try
            {
                InputService.VmMappingsStale = false;
                InputService.SuppressMappingEditPush = false;
                var (vm, input, settings, devices, remote, bSetting) = ArrangePendingTopologyEdit();
                var b = vm.Pads[1];
                var row = b.Mappings.Single(m => m.TargetSettingName == "ButtonA");
                row.MappingDeadZone = 70;
                b.ForceOverallGain = 75;
                settings.MarkDirty();
                Assert.Equal(50, SettingsManager.SlotMappingSets[1].Rows.Single(r => r.Target == "ButtonA").Sources[0].DeadZone);
                Assert.Equal("50", bSetting.ForceOverall);
                int refreshed = 0;
                devices.DeviceAssignmentChanged += (_, _) =>
                {
                    input.RefreshAfterDeviceAssignmentChange();
                    refreshed++;
                };
                vm.Devices.SelectedDevice = vm.Devices.FindByGuid(remote.InstanceGuid);

                switch (operation)
                {
                    case "assign": devices.AssignDeviceToSlot(remote.InstanceGuid, 2); break;
                    case "unassign-slot": Assert.True(devices.SetDeviceSlotAssignment(remote.InstanceGuid, 0, false)); break;
                    case "unassign-all": devices.UnassignDevice(remote.InstanceGuid); break;
                    case "remove": InvokeTopologyHandler(devices, "OnRemoveDevice", remote.InstanceGuid); break;
                    case "create": Assert.Equal(2, devices.CreateSlot()); break;
                    case "delete": devices.DeleteSlot(0); break;
                    case "remote-unassign":
                        var service = new RemoteAssignmentService(vm, settings, devices);
                        server = new LinkAssignmentChannel(remote.Info.PeerFingerprintHex, () => true, () => true,
                            id => id == remote.Info.PeerLocalDeviceId ? remote : null,
                            bytes => { client.Receive(bytes); return true; },
                            context => Task.FromResult(service.Handle(context)));
                        client = new LinkAssignmentChannel(remote.Info.PeerFingerprintHex, () => true, () => true,
                            _ => null, bytes => { server.Receive(bytes); return true; }, null);
                        // The query sees the revision after the local edit. It must not need to reject
                        // an otherwise current request to preserve the pending value on another slot.
                        var snapshot = await client.QueryAsync(remote.Info.PeerLocalDeviceId);
                        Assert.Equal(LinkAssignmentStatus.Ok, snapshot.Status);
                        var reply = await client.SetAsync(remote.Info.PeerLocalDeviceId, snapshot.Revision, 0, false);
                        Assert.Equal(LinkAssignmentStatus.Ok, reply.Status);
                        Assert.Empty(SettingsManager.GetAssignedSlots(remote.InstanceGuid));
                        break;
                }

                Assert.Equal(1, refreshed);
                Assert.Equal(70, b.Mappings.Single(m => m.TargetSettingName == "ButtonA").MappingDeadZone);
                Assert.Equal(70, SettingsManager.SlotMappingSets[1].Rows.Single(r => r.Target == "ButtonA").Sources[0].DeadZone);
                Assert.Equal("70", bSetting.GetMappingDeadZone("ButtonA"));
                Assert.Equal("75", bSetting.ForceOverall);
                Assert.Equal(75, b.ForceOverallGain);
                Assert.Equal(new[] { 1 }, SettingsManager.GetAssignedSlots(OtherGuid));
            }
            finally
            {
                client?.Close(); server?.Close();
                SettingsService.AfterMappingSetsRefreshed = oldHook;
                InputService.VmMappingsStale = oldStale;
                InputService.SuppressMappingEditPush = oldReload;
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void PendingFlushDoesNotWriteDuringAProfileSwapOrMappingReload(bool stale, bool reloading)
        {
            var oldHook = SettingsService.AfterMappingSetsRefreshed;
            bool oldStale = InputService.VmMappingsStale;
            bool oldReload = InputService.SuppressMappingEditPush;
            try
            {
                InputService.VmMappingsStale = false;
                InputService.SuppressMappingEditPush = false;
                var (vm, _, settings, _, _, ps) = ArrangePendingTopologyEdit();
                var row = vm.Pads[1].Mappings.Single(m => m.TargetSettingName == "ButtonA");
                row.MappingDeadZone = 70;
                vm.Pads[1].ForceOverallGain = 75;
                InputService.VmMappingsStale = stale;
                InputService.SuppressMappingEditPush = reloading;
                settings.FlushPendingDeviceEdits();
                Assert.Equal("50", ps.ForceOverall);
                Assert.Equal(50, SettingsManager.SlotMappingSets[1].Rows.Single(r => r.Target == "ButtonA").Sources[0].DeadZone);

                InputService.VmMappingsStale = false;
                InputService.SuppressMappingEditPush = false;
                settings.FlushPendingDeviceEdits();
                Assert.Equal("75", ps.ForceOverall);
                Assert.Equal(70, SettingsManager.SlotMappingSets[1].Rows.Single(r => r.Target == "ButtonA").Sources[0].DeadZone);
            }
            finally
            {
                SettingsService.AfterMappingSetsRefreshed = oldHook;
                InputService.VmMappingsStale = oldStale;
                InputService.SuppressMappingEditPush = oldReload;
            }
        }

        [Fact]
        public void PendingFlushSkipsAnUnhydratedSlotWhileFlushingAHydratedSlot()
        {
            var oldHook = SettingsService.AfterMappingSetsRefreshed;
            bool oldStale = InputService.VmMappingsStale;
            bool oldReload = InputService.SuppressMappingEditPush;
            try
            {
                InputService.VmMappingsStale = false;
                InputService.SuppressMappingEditPush = false;
                var (vm, _, settings, _, _, ps) = ArrangePendingTopologyEdit();
                var first = SettingsManager.FindSettingByInstanceGuidAndSlot(PadGuid, 0).GetPadSetting();
                vm.Pads[0].ForceOverallGain = 61;
                vm.Pads[1].ForceOverallGain = 75;
                vm.Pads[1].Mappings.Single(m => m.TargetSettingName == "ButtonA").MappingDeadZone = 70;
                vm.Pads[1].MappingsViewLoaded = false;
                settings.FlushPendingDeviceEdits();
                Assert.Equal("61", first.ForceOverall);
                Assert.Equal("50", ps.ForceOverall);
                Assert.Equal(50, SettingsManager.SlotMappingSets[1].Rows.Single(r => r.Target == "ButtonA").Sources[0].DeadZone);
            }
            finally
            {
                SettingsService.AfterMappingSetsRefreshed = oldHook;
                InputService.VmMappingsStale = oldStale;
                InputService.SuppressMappingEditPush = oldReload;
            }
        }

        /// <summary>The Motion Steering, Gyro Tilt and Flick Stick cards are
        /// one per device. A value the user changes there reaches the device's
        /// inputs on every layer, whichever layer the page has open. A value
        /// he leaves alone, another device's inputs and a row without such an
        /// input stay as they are: an import gives each layer its
        /// own.</summary>
        [Theory]
        [InlineData("Base", "Shift1")]
        [InlineData("Shift1", "Base")]
        [InlineData("Shift1", "Shift2")]
        public void MotionAndFlickCards_ReachTheirInputsOnEveryLayer(string open, string other)
        {
            var oldHook = SettingsService.AfterMappingSetsRefreshed;
            bool oldStale = InputService.VmMappingsStale, oldReload = InputService.SuppressMappingEditPush;
            try
            {
                InputService.VmMappingsStale = InputService.SuppressMappingEditPush = false;
                var (vm, _, settings, _, remote, bSetting) = ArrangePendingTopologyEdit();
                var b = vm.Pads[1];
                var stored = Assign(remote.InstanceGuid, 1).GetPadSetting();
                stored.SetRawMapping("FlickStickDots", "7000");
                stored.SetRawMapping("FlickStickTime", "0.5");
                var set = SettingsManager.SlotMappingSets[1];
                foreach (string layer in new[] { "Shift1", "Shift2" })
                    set.ShiftActivators.Add(new ShiftActivator { LayerMask = layer, LayerName = layer, Mode = "Hold", Descriptor = "Button 9" });
                b.RebuildLayerTabs(set.ShiftActivators);
                b.ActiveLayerMask = open;
                Assert.Equal(open, b.ActiveLayerMask);
                Assert.True(b.MappingsViewLoaded);

                // Each input holds an import's own numbers for its layer.
                MappingSource From(Guid device, string input) => new()
                {
                    DeviceGuid = device.ToString(), Descriptor = input,
                    ParamMotionInnerDz = 11, ParamMotionOuterDz = 88, ParamControllerOrientation = "Right",
                    ParamTiltRangeDeg = 33, ParamTiltInnerDz = 3, ParamFlickCountsPer360 = 5000, ParamFlickTime = 0.2, ParamFlickThreshold = 0.8,
                };
                MappingRow Row(string target, params MappingSource[] sources)
                {
                    var row = new MappingRow { Target = target, LayerMask = other, Sources = sources.ToList() };
                    set.Rows.RemoveAll(r => r.LayerMask == other && r.Target == target);
                    set.Rows.Add(row);
                    return row;
                }
                MappingRow Both(string target, string input) => Row(target, From(OtherGuid, input), From(remote.InstanceGuid, input));
                // On a trigger, since a save with a shift layer open writes the
                // Base rows of the sticks again for their steering.
                var lean = Both("LeftTrigger", SourceCoercion.MotionLeanDescriptor);
                var leanAux = Both("LeftThumbAxisY", SourceCoercion.MotionLeanAuxDescriptor);
                var tilt = Both("RightThumbAxisX", SourceCoercion.GyroTiltXDescriptor);
                var flick = Both("RightThumbAxisY", SourceCoercion.FlickStickRightDescriptor);
                var plain = Row("ButtonB", From(OtherGuid, "Button 3"));
                var plainSources = plain.Sources;
                var engineReads = lean.Sources;

                string[] Say() => new[] { lean, leanAux }.SelectMany(row => row.Sources.Select(s => $"{s.ParamMotionInnerDz} {s.ParamMotionOuterDz} {s.ParamControllerOrientation}"))
                    .Concat(tilt.Sources.Select(s => FormattableString.Invariant($"{s.ParamTiltRangeDeg} {s.ParamTiltInnerDz}")))
                    .Concat(flick.Sources.Select(s => FormattableString.Invariant($"{s.ParamFlickCountsPer360} {s.ParamFlickTime} {s.ParamFlickThreshold}"))).ToArray();

                // The page of the first device opens, and nothing is changed.
                SettingsService.LoadFlickStickCard(b, bSetting, OtherGuid);
                settings.PushUiExtraSourcesIntoSlotMappingSets();
                Assert.Equal(new[] { "11 88 Right", "11 88 Right", "11 88 Right", "11 88 Right", "33 3", "33 3", "5000 0.2 0.8", "5000 0.2 0.8" }, Say());
                Assert.Same(engineReads, lean.Sources);

                // The user changes some of the numbers.
                b.MotionSteerInnerDz = 22; b.MotionSteerOrientIndex = 1;
                b.GyroTiltRangeDeg = 41;
                b.FlickCountsPer360 = 9000; b.FlickTime = 0.35;
                Assert.Equal("Left", b.MotionSteerOrient);
                settings.PushUiExtraSourcesIntoSlotMappingSets();
                Assert.Equal(new[] { "22 88 Left", "11 88 Right", "22 88 Left", "11 88 Right", "41 3", "33 3", "9000 0.35 0.8", "5000 0.2 0.8" }, Say());

                // The engine reads a row's list as one piece, so the list it
                // may hold is never written.
                Assert.NotSame(engineReads, lean.Sources);
                Assert.Equal(11, engineReads[0].ParamMotionInnerDz);
                Assert.Same(plainSources, plain.Sources);

                // Nothing more is changed, so nothing is written.
                var said = lean.Sources;
                settings.PushUiExtraSourcesIntoSlotMappingSets();
                Assert.Same(said, lean.Sources);

                // The page goes to the other device, and the user sets a value
                // back to what the first device had.
                SettingsService.LoadFlickStickCard(b, stored, remote.InstanceGuid);
                Assert.Equal((7000.0, 0.5), (b.FlickCountsPer360, b.FlickTime));
                b.FlickTime = 0.35;
                settings.PushUiExtraSourcesIntoSlotMappingSets();
                Assert.Equal(new[] { "9000 0.35 0.8", "5000 0.35 0.8" }, Say()[6..]);
                Assert.Same(said, lean.Sources);
            }
            finally
            {
                SettingsService.AfterMappingSetsRefreshed = oldHook;
                InputService.VmMappingsStale = oldStale;
                InputService.SuppressMappingEditPush = oldReload;
            }
        }

        private static (MainViewModel Vm, InputService Input, SettingsService Settings,
            DeviceService Devices, RemotePeerDevice Remote, PadSetting BSetting) ArrangePendingTopologyEdit()
        {
            var (vm, input, _) = Arrange();
            var settings = new SettingsService(vm);
            input.SettingsService = settings;
            var devices = new DeviceService(vm, settings);
            var peer = settings.RemoteLink.Trust.Grant(new byte[32], "Source PC", "today", true, true, true);
            var remote = new RemotePeerDevice(new RemotePeerDeviceInfo
            {
                PeerFingerprintHex = peer.FingerprintHex,
                PeerLocalDeviceId = "source-a",
                Name = "Source A",
                NumAxes = 6, NumButtons = 11, NumHats = 1,
                InputDeviceType = InputDeviceType.Gamepad
            });
            var a = new UserDevice();
            a.LoadFromExternalDevice(remote); a.IsOnline = true;
            SettingsManager.UserDevices.Items.Add(a);
            Assign(a.InstanceGuid, 0);
            AddDevice(OtherGuid, "Source B");
            SettingsManager.SlotCreated[1] = true;
            SettingsManager.SlotEnabled[1] = true;
            SettingsManager.XboxSlotOrder.Add(1);
            var bSetting = Assign(OtherGuid, 1).GetPadSetting();
            bSetting.ForceOverall = "50";
            bSetting.ButtonA = "Axis 0";
            bSetting.SetMappingDeadZone("ButtonA", "50");
            SettingsManager.SlotMappingSets[0] = new MappingSet();
            SettingsManager.SlotMappingSets[1] = new MappingSet();
            SettingsManager.SlotMappingSets[1].Rows.Add(new MappingRow
            {
                Target = "ButtonA", LayerMask = "Base",
                Sources = new() { new MappingSource { DeviceGuid = OtherGuid.ToString(), Descriptor = "Axis 0", DeadZone = 50 } }
            });
            input.RefreshDeviceList();
            InputService.RefreshMappingsToViewModel(vm.Pads[0]);
            InputService.RefreshMappingsToViewModel(vm.Pads[1]);
            Assert.True(vm.Pads[0].MappingsViewLoaded);
            Assert.True(vm.Pads[1].MappingsViewLoaded);
            Assert.Equal(OtherGuid, vm.Pads[1].SelectedMappedDevice.InstanceGuid);
            return (vm, input, settings, devices, remote, bSetting);
        }

        private static void InvokeTopologyHandler(DeviceService service, string name, object argument)
        {
            var method = typeof(DeviceService).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            method.Invoke(service, new[] { (object)null, argument });
        }
    }
}
