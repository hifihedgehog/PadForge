using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;
using PadForge.ViewModels;
using static PadForge.Tests.AnswerFromAnotherDeviceTests;

namespace PadForge.Tests
{
    /// <summary>
    /// Automatic Virtual Controller: each controller of a device that starts to
    /// watch gets an Xbox Series X|S controller of its own, unless a virtual
    /// controller uses it already. That happens once in a visit, so what the
    /// user changes after it stays.
    /// </summary>
    public partial class RemotePlayWiringTests
    {
        /// <summary>A phone's pad has a virtual controller with its mappings as
        /// soon as it connects, and neither Home nor the open page asks about
        /// it.</summary>
        [Fact]
        public void ANewPhone_PlaysAtOnce() => Play(room =>
        {
            room.OpenAnothersPage();
            room.Asks();
            room.Allows();
            Assert.Equal(1, Room.Made);
            var phone = room.Connects(room.Pad);
            Assert.Equal(new[] { 1 }, SettingsManager.GetAssignedSlots(phone));
            Assert.Equal((2, VirtualControllerType.Xbox), (Room.Made, room.Vm.Pads[1].OutputType));
            Assert.Contains(SettingsManager.SlotMappingSets[1].Rows,
                row => row.Target == "ButtonA" && row.Sources.Any(s => s.DeviceGuid == phone.ToString()));
            Assert.False(room.IsOffered(phone));
            room.Walks();
            Assert.Equal((2, false), (Room.Made, room.IsOffered(phone)));
        });

        /// <summary>A phone the user allowed before has its pad while its card
        /// waits, and may be offered as any controller is. Its virtual
        /// controller comes with the answer, and the offers go.</summary>
        [Fact]
        public void AKeptPhone_WaitsForTheAnswer() => Play(room =>
        {
            room.OpenAnothersPage();
            string key = WebSecrets.New();
            var line = room.Asks(key);
            room.Allows();
            string pad = room.Pad;
            room.Sessions.Leave(line);
            var phone = room.Connects(pad);
            room.Asks(key);
            Assert.Equal(RemotePlayState.Waiting, room.Sessions.Entries.Single().State);
            Assert.Equal((1, phone, phone), (Room.Made, room.Vm.Dashboard.HomeOfferGuid, room.Vm.Pads[0].AssignOfferGuid));
            room.Allows();
            Assert.Equal(new[] { 1 }, SettingsManager.GetAssignedSlots(phone));
            Assert.False(room.IsOffered(phone));
        });

        /// <summary>A phone that a virtual controller uses keeps that one. When
        /// the user deletes it, none comes back while the visit lasts, after a
        /// dropped line either. The next visit brings one.</summary>
        [Fact]
        public void WhatTheUserPicked_Stays() => Play(room =>
        {
            string key = WebSecrets.New();
            var line = room.Asks(key);
            room.Allows();
            string pad = room.Pad;
            room.Sessions.Leave(line);
            var phone = room.Connects(pad);
            room.Devices.AssignDeviceToSlot(phone, room.Devices.CreateSlot(VirtualControllerType.PlayStation));

            line = room.Asks(key);
            room.Allows();
            room.Walks();
            Assert.Equal((1, VirtualControllerType.PlayStation), (Room.Made, room.Vm.Pads[0].OutputType));
            room.Devices.DeleteSlot(0);
            room.Walks();
            string token = RemotePlaySessionsTests.News(line).Resume;
            room.Sessions.Lost(line);
            room.Walks();
            line = room.Asks(key, token);
            Assert.Equal(RemotePlayState.Allowed, room.Sessions.Entries.Single().State);
            room.Walks();
            Assert.Equal(0, Room.Made);

            room.Sessions.Leave(line);
            room.Asks(key);
            room.Allows();
            Assert.Equal((1, VirtualControllerType.Xbox), (Room.Made, room.Vm.Pads[0].OutputType));
            Assert.Equal(new[] { 0 }, SettingsManager.GetAssignedSlots(phone));
        });

        /// <summary>Whoever watches plays on after a profile switch. A profile
        /// without the phone gets one virtual controller for it, also one whose
        /// numbers are put in order on the way, and a profile that has the
        /// phone stays as it is.</summary>
        [Fact]
        public void AProfileSwitch_LetsThemPlayOn() => Play(room =>
        {
            room.Asks();
            room.Allows();
            var phone = room.Connects(room.Pad);
            var with = room.Rig.Service.SnapshotCurrentProfile();
            var created = new bool[InputManager.MaxPads];
            created[0] = created[2] = true;
            room.Rig.Service.ApplyProfile(new ProfileData
            {
                Id = "game", Name = "Game", SlotCreated = created, SlotEnabled = (bool[])created.Clone(),
                SlotControllerTypes = Enumerable.Repeat((int)VirtualControllerType.PlayStation, InputManager.MaxPads).ToArray(),
            });
            room.Walks();
            Assert.Equal(new[] { 2 }, SettingsManager.GetAssignedSlots(phone));
            Assert.Equal((3, VirtualControllerType.PlayStation, VirtualControllerType.Xbox), (Room.Made, room.Vm.Pads[1].OutputType, room.Vm.Pads[2].OutputType));

            room.Rig.Service.ApplyProfile(with);
            room.Walks();
            Assert.Equal(1, Room.Made);
            Assert.Equal(new[] { 0 }, SettingsManager.GetAssignedSlots(phone));
        });

        /// <summary>With as many virtual controllers as PadForge has, a phone
        /// waits until one is deleted.</summary>
        [Fact]
        public void WithNoneLeft_ItWaitsForOne() => Play(room =>
        {
            while (room.Devices.CreateSlot(VirtualControllerType.Xbox) >= 0) { }
            room.Asks();
            room.Allows();
            var phone = room.Connects(room.Pad);
            room.Walks();
            Assert.Equal((InputManager.MaxPads, 0), (Room.Made, SettingsManager.GetAssignedSlots(phone).Count));
            room.Devices.DeleteSlot(3);
            room.Walks();
            Assert.Equal(new[] { 3 }, SettingsManager.GetAssignedSlots(phone));
        });

        /// <summary>Every controller of a linked PC that watches gets its own,
        /// one that connects later too. Its keyboard gets none, and neither
        /// does the controller of a PC that does not watch.</summary>
        [Fact]
        public void ALinkedPcsControllers_AllPlay() => Play(room =>
        {
            Guid first = room.Connects("AB12", "p1"), second = room.Connects("AB12", "p2");
            Guid keyboard = room.Connects("AB12", "k1", InputDeviceType.Keyboard), other = room.Connects("CD34", "p1");
            room.Asks(peer: "ab12");
            Assert.Equal(0, Room.Made);
            room.Allows();
            Assert.Equal(new[] { 1, 1, 0, 0 }, new[] { first, second, keyboard, other }.Select(d => SettingsManager.GetAssignedSlots(d).Count));
            var third = room.Connects("AB12", "p3");
            Assert.Single(SettingsManager.GetAssignedSlots(third));
            Assert.Equal(3, Room.Made);
        });

        /// <summary>SDL connects to every Switch 2 controller in Bluetooth
        /// range, and to a few other kinds, so a linked PC can share a
        /// neighbor's. Such a one gets no virtual controller by itself, plays
        /// on the one the user assigns it to, and keeps that. A Switch 2
        /// controller on its cable plays at once.</summary>
        [Fact]
        public void AControllerThatConnectedByItself_WaitsForTheUser() => Play(room =>
        {
            room.Asks(peer: "AB12");
            room.Allows();
            Guid air = room.Connects("AB12", "p1", 0x057E, 0x2069, "050000007e0500006920000000006800");
            Guid ball = room.Connects("AB12", "p2", 0, 0, "05000000506f6b652042616c6c006c00");
            Assert.Equal(0, Room.Made);
            Guid cable = room.Connects("AB12", "p3", 0x057E, 0x2069, "030000007e0500006920000000006800");
            Assert.Equal(new[] { 0, 0, 1 }, new[] { air, ball, cable }.Select(d => SettingsManager.GetAssignedSlots(d).Count));

            int slot = room.Devices.CreateSlot(VirtualControllerType.PlayStation);
            room.Devices.AssignDeviceToSlot(air, slot);
            room.Walks();
            Assert.Equal((2, slot), (Room.Made, Assert.Single(SettingsManager.GetAssignedSlots(air))));
        });

        /// <summary>One that the user assigned once is no neighbor's. It plays on
        /// after a switch to a profile without it, as every other controller
        /// does. One of the same model that nobody assigned still gets
        /// none.</summary>
        [Fact]
        public void OneTheUserAssigned_PlaysOnAfterAProfileSwitch() => Play(room =>
        {
            const string air = "050000007e0500006920000000006800";
            room.Asks(peer: "AB12");
            room.Allows();
            Guid own = room.Connects("AB12", "p1", 0x057E, 0x2069, air), other = room.Connects("AB12", "p2", 0x057E, 0x2069, air);
            room.Devices.AssignDeviceToSlot(own, room.Devices.CreateSlot(VirtualControllerType.PlayStation));
            room.Walks();
            Assert.Equal((1, 0), (Room.Made, SettingsManager.GetAssignedSlots(other).Count));

            var created = new bool[InputManager.MaxPads];
            created[0] = true;
            room.Rig.Service.SaveActiveProfileState();
            room.Rig.Service.ApplyProfile(new ProfileData
            {
                Id = "game", Name = "Game", SlotCreated = created, SlotEnabled = (bool[])created.Clone(),
                SlotControllerTypes = Enumerable.Repeat((int)VirtualControllerType.PlayStation, InputManager.MaxPads).ToArray(),
            });
            room.Walks();
            Assert.Equal(new[] { 1 }, SettingsManager.GetAssignedSlots(own));
            Assert.Equal((2, VirtualControllerType.Xbox), (Room.Made, room.Vm.Pads[1].OutputType));
            Assert.Empty(SettingsManager.GetAssignedSlots(other));
        });

        /// <summary>A linked PC can say that its controllers do not play here.
        /// Another of its places that does not say so brings them.</summary>
        [Fact]
        public void ALinkedPc_CanKeepItsControllers() => Play(room =>
        {
            var pad = room.Connects("AB12", "p1");
            room.Asks(peer: "AB12", viewer: "tv1", controllers: false);
            room.Allows();
            room.Walks();
            Assert.Equal(0, Room.Made);
            room.Asks(peer: "AB12", viewer: "phone1");
            room.Allows();
            Assert.Equal(new[] { 0 }, SettingsManager.GetAssignedSlots(pad));
        });

        /// <summary>With the setting off nobody gets one. Turned on, it counts
        /// at once for everyone who watches, also for a phone whose virtual
        /// controller the user deleted. Turned off, it takes nothing
        /// away.</summary>
        [Fact]
        public void ItsSetting_CountsAtOnce() => Play(room =>
        {
            Assert.True(room.Vm.Dashboard.RemotePlayNewController);
            room.Rig.Change(d => d.RemotePlayNewController = false, nameof(DashboardViewModel.RemotePlayNewController));
            room.Asks();
            room.Allows();
            var phone = room.Connects(room.Pad);
            Assert.Equal((0, true), (Room.Made, room.IsOffered(phone)));
            room.Rig.Change(d => d.RemotePlayNewController = true, nameof(DashboardViewModel.RemotePlayNewController));
            Assert.Equal(new[] { 0 }, SettingsManager.GetAssignedSlots(phone));
            room.Rig.Change(d => d.RemotePlayNewController = false, nameof(DashboardViewModel.RemotePlayNewController));
            Assert.Equal((1, false), (Room.Made, room.IsOffered(phone)));
            room.Devices.DeleteSlot(0);
            room.Rig.Change(d => d.RemotePlayNewController = true, nameof(DashboardViewModel.RemotePlayNewController));
            Assert.Equal(new[] { 0 }, SettingsManager.GetAssignedSlots(phone));
        });

        /// <summary>The walk of the device list keeps the rows of the pads that
        /// only the window's view models name: in a macro, as the engage device
        /// of a haptic mirror and as one hidden from a controller's input list.
        /// The oldest row that nothing uses goes.</summary>
        [Fact]
        public void PadsThatOnlyTheViewModelsName_KeepTheirRows() => Play(room =>
        {
            static UserDevice Row(int day)
            {
                var row = new UserDevice { InstanceGuid = Guid.NewGuid(), DevicePath = "web://made-up:" + day, DateUpdated = new DateTime(2026, 1, 1).AddDays(day) };
                SettingsManager.UserDevices.Items.Add(row);
                return row;
            }
            UserDevice macro = Row(0), mirror = Row(0), hidden = Row(0);
            var pad = room.Vm.Pads[3];
            pad.Macros.Add(new MacroItem { TriggerDeviceGuid = macro.InstanceGuid });
            pad.GetOrCreateDeviceConfig(Guid.NewGuid()).AudioMirrorEngageDeviceGuid = mirror.InstanceGuidString;
            pad.HiddenPickerDeviceKeys.Add(hidden.InstanceGuidString);
            var others = Enumerable.Range(1, SettingsManager.MostUnusedRows + 1).Select(Row).ToArray();
            room.Walks();
            Assert.Equal(new[] { macro, mirror, hidden }.Concat(others.Skip(1)), SettingsManager.UserDevices.Items);
        });

        // ── Helpers ──

        /// <summary>Remote Play turned on in a service that has its settings and
        /// its devices, put together as the main window does it.</summary>
        private static void Play(Action<Room> body)
        {
            Clear();
            Run(rig => body(new Room(rig)));
        }

        private sealed class Room
        {
            public readonly Rig Rig;
            public readonly DeviceService Devices;
            private readonly InputManager _engine;

            public Room(Rig rig)
            {
                Rig = rig;
                var settings = new SettingsService(rig.Vm);
                rig.Service.SettingsService = settings;
                rig.Service.DeviceAssignments = Devices = new DeviceService(rig.Vm, settings);
                Devices.DeviceAssignmentChanged += (_, _) => rig.Service.RefreshAfterDeviceAssignmentChange();
                _engine = Get<InputManager>(rig.Service, "_inputManager");
                _engine.DevicesUpdated += (_, _) => Call(rig.Service, "OnDevicesUpdated", _engine, EventArgs.Empty);
                rig.Turn(play: true);
                // The first walk of a run offers nothing.
                Walks();
            }

            public MainViewModel Vm => Rig.Vm;
            public RemotePlaySessions Sessions => Rig.Sessions;

            /// <summary>How many virtual controllers there are.</summary>
            public static int Made => SettingsManager.SlotCreated.Count(c => c);

            /// <summary>What names the pad of the newest visit.</summary>
            public string Pad => Sessions.Entries.Last().Pad;

            public void Walks()
            {
                Call(Rig.Service, "OnDevicesUpdated", _engine, EventArgs.Empty);
                Rig.Pump();
            }

            public RemotePlayLine Asks(string key = null, string resume = null, string peer = null, string viewer = null, bool controllers = true)
            {
                var line = Sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30", peer == null ? key ?? WebSecrets.New() : null, peer, resume,
                    Viewer: viewer, Controllers: controllers));
                Rig.Pump();
                return line;
            }

            public void Allows()
            {
                Assert.True(Sessions.Answer(Sessions.Entries.Last().Id, allow: true, remember: false));
                Rig.Pump();
            }

            /// <summary>The pad of a phone's page connects.</summary>
            public Guid Connects(string pad)
            {
                var device = new WebControllerDevice("play:" + pad, "Remote Play: Pixel 9", layoutKey: "play:" + pad);
                _engine.RegisterExternalDevice(device);
                Rig.Pump();
                return device.InstanceGuid;
            }

            /// <summary>A linked PC shares one of its devices.</summary>
            public Guid Connects(string peer, string id, int type = InputDeviceType.Gamepad) => Connects(peer, id, 0x045E, 0x028E, null, type);

            public Guid Connects(string peer, string id, ushort vendor, ushort product, string sdlGuid, int type = InputDeviceType.Gamepad)
            {
                var device = new RemotePeerDevice(new RemotePeerDeviceInfo
                {
                    PeerFingerprintHex = peer, PeerLocalDeviceId = id, Name = id, VendorId = vendor, ProductId = product, SdlGuid = sdlGuid,
                    NumAxes = 6, NumButtons = 11, NumHats = 1, InputDeviceType = type,
                });
                _engine.RegisterPeerDevice(device);
                Rig.Pump();
                return device.InstanceGuid;
            }

            /// <summary>The page of a virtual controller with a controller of
            /// its own is open, and offers each new one.</summary>
            public void OpenAnothersPage()
            {
                var device = new WebControllerDevice("c1", "Pixel 9", layoutKey: "xbox360");
                _engine.RegisterExternalDevice(device);
                Rig.Pump();
                Devices.AssignDeviceToSlot(device.InstanceGuid, Devices.CreateSlot(VirtualControllerType.PlayStation));
                Vm.SelectedNavTag = "Pad1";
                (Vm.Settings.AssignOfferNewDevice, Vm.Settings.AssignOfferHome) = (true, true);
                Walks();
            }

            public bool IsOffered(Guid device) => Vm.Dashboard.HomeOfferGuid == device || Vm.Pads.Any(p => p.AssignOfferGuid == device);
        }
    }
}
