using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using static PadForge.Tests.AnswerFromAnotherDeviceTests;

namespace PadForge.Tests
{
    /// <summary>
    /// A device can list more after it was put on a virtual controller: a
    /// phone starts to send its motion, its pad is given a second stick, the
    /// Touch Controller shows a pad with more controls. The walk of the
    /// device list maps what came, as an assignment made then would, and a
    /// row the user cleared stays cleared.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class AddedInputsTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly List<int> _xbox = SettingsManager.XboxSlotOrder, _playStation = SettingsManager.PlayStationSlotOrder;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private readonly string _path = Path.Combine(Path.GetTempPath(), "PadForgeAddedInputs_" + Guid.NewGuid().ToString("N") + ".xml");

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            (SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder) = (_xbox, _playStation);
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            try { File.Delete(_path); } catch { }
        }

        // ── Motion ──

        /// <summary>A phone lists its motion once it sends some, long after its
        /// pad was assigned. Both motion rows get it, in the slot's set and in
        /// the grid, whose next save writes the set.</summary>
        [Fact]
        public void APhoneThatStartsToSendMotion_GetsItsMotionRows() => Run(room =>
        {
            var phone = room.Phone();
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.PlayStation);
            Assert.Empty(room.MotionRows(us));

            phone.EnableMotionCaps();
            room.Pump();
            var both = new[] { MappingSetMigrator.MotionAccelTarget, MappingSetMigrator.MotionGyroTarget };
            Assert.Equal(both, room.MotionRows(us));
            room.Settings.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(both, room.MotionRows(us));
        });

        /// <summary>A motion row the user emptied is the user's switch for that
        /// channel, and stays empty when the phone's page is loaded again and
        /// its motion starts anew.</summary>
        [Fact]
        public void AMotionRowTheUserEmptied_StaysEmpty() => Run(room =>
        {
            var phone = room.Phone();
            phone.EnableMotionCaps();
            room.Pump();
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.PlayStation);
            Assert.Equal(2, room.MotionRows(us).Length);
            room.ClearRow(us, MappingSetMigrator.MotionGyroTarget);

            var again = room.Phone();
            Assert.Equal(phone.InstanceGuid, again.InstanceGuid);
            again.EnableMotionCaps();
            room.Pump();
            Assert.Equal(new[] { MappingSetMigrator.MotionAccelTarget }, room.MotionRows(us));
        });

        /// <summary>A profile saved before the phone sent motion has no motion
        /// rows for it, and gets them when it is switched to, as the start of
        /// the program gives them.</summary>
        [Fact]
        public void AProfileFromBeforeTheMotion_GetsItsMotionRowsAtTheSwitch() => Run(room =>
        {
            var phone = room.Phone();
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.PlayStation);
            var before = room.Service.SnapshotCurrentProfile();
            phone.EnableMotionCaps();
            room.Pump();
            room.Service.ApplyProfile(before);
            room.Pump();
            Assert.Equal(2, room.MotionRows(room.SettingOf(phone.InstanceGuid)).Length);
        });

        // ── Controls ──

        /// <summary>One row of the device list plays every pad of the Touch
        /// Controller. A pad with more controls than the one it was assigned
        /// with is mapped whole, and the row the user cleared stays
        /// clear.</summary>
        [Fact]
        public void ATouchControllerPadWithMoreControls_IsMapped() => Run(room =>
        {
            var touch = new TouchControllerDevice();
            touch.SetSurface(TouchControllerSurface.Of(new[] { 0, 1 }, null, new[] { 0, 1 }, hasPov: false, hasTouchArea: false));
            room.Engine.RegisterTouchControllerDevice(touch);
            room.Pump();
            var us = room.Assign(touch.InstanceGuid, VirtualControllerType.Xbox);
            Assert.Equal(("Axis 0", "Button 0", "Button 1", "", ""),
                (Row(us, "LeftThumbAxisX"), Row(us, "ButtonA"), Row(us, "ButtonB"), Row(us, "RightThumbAxisX"), Row(us, "ButtonX")));
            room.ClearRow(us, "ButtonB");

            touch.SetSurface(TouchControllerSurface.Of(new[] { 0, 1, 3, 4 }, new[] { 2, 5 }, Enumerable.Range(0, 11), hasPov: true, hasTouchArea: false));
            room.Pump();
            Assert.Equal(("Axis 3", "Axis 5", "Button 2", "Button 10", "POV 0 Up"),
                (Row(us, "RightThumbAxisX"), Row(us, "RightTrigger"), Row(us, "ButtonX"), Row(us, "ButtonGuide"), Row(us, "DPadUp")));
            Assert.Equal(("Axis 0", ""), (Row(us, "LeftThumbAxisX"), Row(us, "ButtonB")));
            Assert.True(room.Reads(us, "ButtonX"));
            Assert.False(room.Reads(us, "ButtonB"));

            // A smaller pad takes nothing away, and the larger one brings
            // nothing back that the user cleared since.
            room.ClearRow(us, "ButtonX");
            touch.SetSurface(TouchControllerSurface.Of(new[] { 0, 1 }, null, new[] { 0 }, hasPov: false, hasTouchArea: false));
            room.Pump();
            Assert.Equal("Button 10", Row(us, "ButtonGuide"));
            touch.SetSurface(TouchControllerSurface.Of(new[] { 0, 1, 3, 4 }, new[] { 2, 5 }, Enumerable.Range(0, 11), hasPov: true, hasTouchArea: false));
            room.Pump();
            Assert.Equal(("", "", "Button 10"), (Row(us, "ButtonB"), Row(us, "ButtonX"), Row(us, "ButtonGuide")));
        });

        /// <summary>A phone's built pad gains a stick while its page is open,
        /// and buttons and a D-pad when the changed pad is opened
        /// again.</summary>
        [Fact]
        public void APhonesPadThatGainsControls_IsMapped() => Run(room =>
        {
            var phone = room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0 }, false));
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.Xbox);
            Assert.Equal(("Axis 0", "", ""), (Row(us, "LeftThumbAxisX"), Row(us, "RightThumbAxisX"), Row(us, "ButtonB")));

            phone.UpdateAxis(3, 40000);
            phone.UpdateAxis(4, 40000);
            room.Pump();
            Assert.Equal(("Axis 3", "Axis 4"), (Row(us, "RightThumbAxisX"), Row(us, "RightThumbAxisY")));

            room.Phone(p => p.SetCustomSurface(new[] { 0, 1, 3, 4 }, new[] { 0, 1, 6 }, true));
            Assert.Equal(("Button 1", "Button 6", "POV 0 Down"), (Row(us, "ButtonB"), Row(us, "ButtonBack"), Row(us, "DPadDown")));
            Assert.True(room.Reads(us, "ButtonB"));
        });

        /// <summary>A phone lists its touch area at the first touch, and the
        /// touchpad's rows come with it.</summary>
        [Fact]
        public void ATouchAreaThatComesLater_IsMapped() => Run(room =>
        {
            var phone = room.Phone();
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.PlayStation);
            Assert.Equal("", Row(us, "TouchpadX1"));
            phone.HasTouchpad = true;
            room.Pump();
            Assert.Equal(("Touchpad 0 Finger 0 X", "Touchpad 0 Click"), (Row(us, "TouchpadX1"), Row(us, "TouchpadClick")));
        });

        /// <summary>A target the user gave another input keeps it.</summary>
        [Fact]
        public void ATargetTheUserBound_KeepsItsInput() => Run(room =>
        {
            var phone = room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0, 1 }, false));
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.Xbox);
            room.Bind(us, "ButtonX", "Button 1");
            room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0, 1, 2, 3 }, false));
            Assert.Equal(("Button 1", "Button 3"), (Row(us, "ButtonX"), Row(us, "ButtonY")));
        });

        /// <summary>Nothing is mapped on an assignment made before PadForge
        /// kept the text, on one whose rows the user cleared all at once, and
        /// on a device read in Force Raw Joystick Mode.</summary>
        [Theory]
        [InlineData("earlier version")]
        [InlineData("clear all")]
        [InlineData("force raw")]
        public void WhereTheRowsAreTheUsersWord_NothingIsMapped(string why) => Run(room =>
        {
            var phone = room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0 }, false));
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.Xbox);
            var ud = SettingsManager.FindDeviceByInstanceGuid(phone.InstanceGuid);
            if (why == "earlier version") us.AutoMappedInputs = null;
            else if (why == "clear all") DeviceService.CancelOwedMappingForSlot(us.MapTo);
            else ud.ForceRawJoystickMode = true;
            room.Phone(p => p.SetCustomSurface(new[] { 0, 1, 3, 4 }, new[] { 0, 1 }, true));
            Assert.Equal(("Axis 0", "", "", ""),
                (Row(us, "LeftThumbAxisX"), Row(us, "RightThumbAxisX"), Row(us, "ButtonB"), Row(us, "DPadUp")));
        });

        /// <summary>The text goes with the assignment into a profile, back out
        /// of it and through PadForge.xml, so what the device gains under
        /// another profile or after a restart is mapped too.</summary>
        [Fact]
        public void TheTextGoesWithTheAssignment() => Run(room =>
        {
            var phone = room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0, 1, 6 }, true));
            var us = room.Assign(phone.InstanceGuid, VirtualControllerType.Xbox);
            Assert.Equal("Axis 0-1;Button 0-1,6;POV 0", us.AutoMappedInputs);
            var small = room.Service.SnapshotCurrentProfile();
            Assert.Equal(us.AutoMappedInputs, Assert.Single(small.Entries).AutoMappedInputs);

            var live = new ProfileData { Id = "p1", Name = "Game" };
            SettingsManager.Profiles.Add(live);
            SettingsManager.ActiveProfileId = live.Id;
            room.Settings.UpdateActiveProfileSnapshot();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.Profiles.Clear();
            Assert.Equal(us.AutoMappedInputs, Assert.Single(live.Entries).AutoMappedInputs);

            // The pad grows under this profile, and the small one's setting is
            // completed when it is switched to.
            room.Phone(p => p.SetCustomSurface(new[] { 0, 1, 3, 4 }, new[] { 0, 1, 6 }, true));
            Assert.Equal("Axis 0-1,3-4;Button 0-1,6;POV 0", us.AutoMappedInputs);
            room.Service.ApplyProfile(small);
            room.Pump();
            us = room.SettingOf(phone.InstanceGuid);
            Assert.Equal(("Axis 3", "Axis 0-1,3-4;Button 0-1,6;POV 0"), (Row(us, "RightThumbAxisX"), us.AutoMappedInputs));

            Assert.True(room.Settings.SaveToFile(_path));
            Clear();
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            _ = new InputService(vm) { SettingsService = settings };
            settings.LoadFromFile(_path);
            Assert.Equal("Axis 0-1,3-4;Button 0-1,6;POV 0", room.SettingOf(phone.InstanceGuid).AutoMappedInputs);
        });

        // ── Names ──

        /// <summary>A macro can hold an input of a device PadForge has not seen,
        /// from another PC's profile. It has only its number then. When the
        /// device connects, the macro's rows and a variable of its expression
        /// get the name the device gives it. A walk that changes no name raises
        /// nothing, since each notice of a macro marks the settings changed and
        /// makes its rows anew.</summary>
        [Fact]
        public void AMacrosInputs_GetTheirNamesWhenTheirDeviceConnects() => Run(room =>
        {
            var s = Strings.Instance;
            Guid device = new WebControllerDevice("c1", "Pixel 9", layoutKey: "custom:1").InstanceGuid;
            var macro = new MacroItem { TriggerInputs = $"in:{device}:btn:4|in:{device}:pov:0:0" };
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = device, RawButton = 4 };
            macro.TriggerExpressionVariables.Add(variable);
            room.Page(3).Macros.Add(macro);

            // A page reads a text again when its row says that it changed.
            string rows = null, text = null;
            var raised = new List<string>();
            void Rows() => rows = string.Join(", ", macro.TriggerInputItems.Select(i => i.Label));
            macro.PropertyChanged += (_, e) =>
            {
                raised.Add(e.PropertyName);
                if (e.PropertyName == nameof(MacroItem.TriggerInputItems)) Rows();
            };
            variable.PropertyChanged += (_, e) =>
            {
                raised.Add(e.PropertyName);
                if (e.PropertyName == nameof(MacroExpressionVariable.DisplaySummary)) text = variable.DisplaySummary;
            };
            Rows();
            text = variable.DisplaySummary;
            string number = string.Format(s.DevObj_Button, 4);
            Assert.Equal((number + ", " + string.Format(s.Mapping_POV_Format, 0, s.POV_Up), number), (rows, text));

            void Connect() => room.Phone(p => p.SetCustomSurface(new[] { 0, 1 }, new[] { 0, 1, 4 }, true));
            Connect();
            var phone = SettingsManager.FindDeviceByInstanceGuid(device);
            string name = InputService.LocalizedDeviceName(phone);
            string Listed(string input) => MappingDisplayResolver.BuildInputChoices(phone).Single(c => c.Descriptor == input).DisplayName;
            Assert.NotEqual(number, Listed("Button 4"));
            Assert.Equal(($"{name}: {Listed("Button 4")}, {name}: {Listed("POV 0 Up")}", $"{name} · {Listed("Button 4")}"), (rows, text));

            raised.Clear();
            int walks = 0;
            room.Engine.DevicesUpdated += (_, _) => walks++;
            Connect();
            Assert.Equal(1, walks);
            Assert.Empty(raised);
        });

        // ── Helpers ──

        private static string Row(UserSetting us, string target)
            => typeof(PadSetting).GetProperty(target).GetValue(us.GetPadSetting()) as string ?? "";

        private static void Clear()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            (SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder) = (new List<int>(), new List<int>());
        }

        /// <summary>The services put together as the main window does it, over
        /// an engine that does nothing by itself.</summary>
        private static void Run(Action<Room> body) => RunSta(dispatcher =>
        {
            Clear();
            var vm = new MainViewModel();
            using var service = new InputService(vm);
            var room = new Room(dispatcher, vm, service);
            try { body(room); }
            finally { Set(service, "_inputManager", null); }
        });

        private sealed class Room
        {
            public readonly InputService Service;
            public readonly SettingsService Settings;
            public readonly InputManager Engine = new();
            private readonly Dispatcher _dispatcher;
            private readonly MainViewModel _vm;
            private readonly DeviceService _assign;

            public Room(Dispatcher dispatcher, MainViewModel vm, InputService service)
            {
                (_dispatcher, _vm, Service) = (dispatcher, vm, service);
                service.SettingsService = Settings = new SettingsService(vm);
                service.DeviceAssignments = _assign = new DeviceService(vm, Settings);
                _assign.DeviceAssignmentChanged += (_, _) => service.RefreshAfterDeviceAssignmentChange();
                Set(service, "_inputManager", Engine);
                Engine.DevicesUpdated += (_, _) => Call(service, "OnDevicesUpdated", Engine, EventArgs.Empty);
            }

            public void Pump() => AnswerFromAnotherDeviceTests.Pump(_dispatcher);

            /// <summary>The page of a virtual controller.</summary>
            public PadViewModel Page(int slot) => _vm.Pads[slot];

            /// <summary>The page of one phone is opened, once more when it was
            /// open already.</summary>
            public WebControllerDevice Phone(Action<WebControllerDevice> shape = null)
            {
                var phone = new WebControllerDevice("c1", "Pixel 9", layoutKey: "custom:1");
                shape?.Invoke(phone);
                Engine.RegisterExternalDevice(phone);
                Pump();
                return phone;
            }

            public UserSetting Assign(Guid device, VirtualControllerType type)
            {
                _assign.AssignDeviceToSlot(device, _assign.CreateSlot(type));
                Pump();
                return SettingOf(device);
            }

            public UserSetting SettingOf(Guid device)
                => SettingsManager.UserSettings.Items.Single(us => us.InstanceGuid == device && us.MapTo >= 0);

            /// <summary>The user records an input on a row in the
            /// grid.</summary>
            public void Bind(UserSetting us, string target, string source)
                => _vm.Pads[us.MapTo].Mappings.Single(m => m.TargetSettingName == target).LoadDescriptor(source);

            /// <summary>The user clears a row in the grid.</summary>
            public void ClearRow(UserSetting us, string target)
            {
                var mapping = _vm.Pads[us.MapTo].Mappings.Single(m => m.TargetSettingName == target);
                Assert.False(string.IsNullOrEmpty(mapping.SourceDescriptor));
                mapping.ClearCommand.Execute(null);
                mapping.ExtraSources.Clear();
                Settings.PushUiExtraSourcesIntoSlotMappingSets();
                Settings.FlushPendingDeviceEdits();
                Assert.False(Reads(us, target));
            }

            /// <summary>Whether the slot's row for the target reads the
            /// device.</summary>
            public bool Reads(UserSetting us, string target)
                => SettingsManager.SlotMappingSets[us.MapTo].Rows.Any(r => r.Target == target
                    && r.Sources.Any(s => string.Equals(s.DeviceGuid, us.InstanceGuid.ToString(), StringComparison.OrdinalIgnoreCase)));

            /// <summary>The motion rows that read the device.</summary>
            public string[] MotionRows(UserSetting us)
                => new[] { MappingSetMigrator.MotionAccelTarget, MappingSetMigrator.MotionGyroTarget }.Where(t => Reads(us, t)).ToArray();
        }
    }
}
