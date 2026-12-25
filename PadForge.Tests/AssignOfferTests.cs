using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Assignment Prompts (Settings card) and the pad-page offer
    /// banner, plus the discussion #348 row-template lock.</summary>
    [Collection("SettingsManagerStatics")]
    public class AssignOfferTests
    {
        // ── the pure offer rule ────────────────────────────────────────

        [Theory]
        // NewDevice prompt: a never-seen device that came online, slot state irrelevant.
        [InlineData(true, true, true, false, true, true, false, false, true)]
        [InlineData(true, true, true, false, false, true, false, false, true)]
        // A known device does not trip the NewDevice prompt.
        [InlineData(false, true, true, false, false, true, false, false, false)]
        // EmptySlot prompt: any device when the open slot has nothing.
        [InlineData(false, true, false, true, false, true, false, false, true)]
        [InlineData(true, true, false, true, false, true, false, false, true)]
        // EmptySlot prompt stays quiet once the slot has a device.
        [InlineData(false, true, false, true, true, true, false, false, false)]
        // Both off: never.
        [InlineData(true, true, false, false, false, true, false, false, false)]
        // Not a connection edge this walk: never, even if new.
        [InlineData(true, false, true, true, false, true, false, false, false)]
        // Ineligible device type: never.
        [InlineData(true, true, true, true, false, false, false, false, false)]
        // Already on the slot: never.
        [InlineData(true, true, true, true, false, true, true, false, false)]
        // Dismissed for this slot: never.
        [InlineData(true, true, true, true, false, true, false, true, false)]
        public void Decision(bool isNew, bool cameOnline, bool offerNew, bool offerEmpty,
            bool slotHasDevices, bool eligible, bool alreadyOnSlot, bool dismissed, bool expected)
        {
            Assert.Equal(expected, InputService.AssignOfferDecision(
                isNew, cameOnline, offerNew, offerEmpty, slotHasDevices, eligible, alreadyOnSlot, dismissed));
        }

        /// <summary>Positive control for the table: with every guard open,
        /// the two prompts are independent (either one alone carries).</summary>
        [Fact]
        public void Decision_EitherPromptAloneCarries()
        {
            Assert.True(InputService.AssignOfferDecision(true, true, true, false, true, true, false, false));
            Assert.True(InputService.AssignOfferDecision(false, true, false, true, false, true, false, false));
            Assert.False(InputService.AssignOfferDecision(false, true, true, false, false, true, false, false));
            Assert.False(InputService.AssignOfferDecision(true, true, false, true, true, true, false, false));
        }

        // ── "new" is baseline membership, not a per-tick edge ──────────

        /// <summary>The state-driven rule reads "new" from the baseline
        /// registry set: a device present at Start is known, one absent is
        /// new. This is what makes a removed-then-reconnected device offer
        /// again (the owner's Switch 2 Pro case): it was gone at baseline, so
        /// its guid is not in the set, so it reads as new when it returns,
        /// and the offer is a standing condition rather than a missed edge.</summary>
        [Fact]
        public void Baseline_KnownIsNotNew_AbsentIsNew()
        {
            var baseline = new System.Collections.Generic.HashSet<Guid>();
            var carriedOver = Guid.NewGuid();
            baseline.Add(carriedOver);              // in the saved registry at Start
            var removedThenBack = Guid.NewGuid();   // user removed it before restart

            // A carried-over device: known, so the NewDevice prompt does not carry it,
            // but the EmptySlot prompt still can.
            Assert.False(InputService.AssignOfferDecision(
                isNew: false, online: true, offerNew: true, offerEmpty: false,
                slotHasDevices: false, eligible: true, alreadyOnSlot: false, dismissed: false));
            Assert.True(InputService.AssignOfferDecision(
                isNew: false, online: true, offerNew: false, offerEmpty: true,
                slotHasDevices: false, eligible: true, alreadyOnSlot: false, dismissed: false));

            // The removed-then-reconnected device: absent from baseline, so new,
            // so the NewDevice prompt carries it even on a slot that has devices.
            bool isNew = !baseline.Contains(removedThenBack);
            Assert.True(isNew);
            Assert.True(InputService.AssignOfferDecision(
                isNew, online: true, offerNew: true, offerEmpty: false,
                slotHasDevices: true, eligible: true, alreadyOnSlot: false, dismissed: false));
        }

        /// <summary>Offline devices never offer, whatever their newness.</summary>
        [Fact]
        public void Offline_NeverOffers()
        {
            Assert.False(InputService.AssignOfferDecision(
                isNew: true, online: false, offerNew: true, offerEmpty: true,
                slotHasDevices: false, eligible: true, alreadyOnSlot: false, dismissed: false));
        }

        // ── eligibility ────────────────────────────────────────────────

        [Theory]
        [InlineData(InputDeviceType.Keyboard, false)]
        [InlineData(InputDeviceType.Mouse, false)]
        [InlineData(InputDeviceType.Touchpad, false)]
        [InlineData(InputDeviceType.ConsumerControl, false)]
        [InlineData(InputDeviceType.KeyboardScreenKeys, false)]
        [InlineData(InputDeviceType.Gamepad, true)]
        [InlineData(InputDeviceType.Joystick, true)]
        public void Eligibility_DesktopPeripheralsNeverOffered(int capType, bool expected)
        {
            var ud = new UserDevice { InstanceGuid = Guid.NewGuid(), CapType = capType, ProductName = "X", InstanceName = "X" };
            Assert.Equal(expected, InputService.IsAssignOfferEligible(ud));
        }

        [Fact]
        public void Eligibility_NullOrEmptyGuid_Never()
        {
            Assert.False(InputService.IsAssignOfferEligible(null));
            Assert.False(InputService.IsAssignOfferEligible(new UserDevice { CapType = InputDeviceType.Gamepad }));
        }

        // ── the pad-side offer state ───────────────────────────────────

        [Fact]
        public void PadOffer_SetClearAndCommands()
        {
            var vm = new PadForge.ViewModels.PadViewModel(0);
            Assert.False(vm.HasAssignOffer);

            var g = Guid.NewGuid();
            vm.SetAssignOffer(g, "DualSense");
            Assert.True(vm.HasAssignOffer);
            Assert.Equal(g, vm.AssignOfferGuid);
            Assert.Contains("DualSense", vm.AssignOfferText);

            Guid accepted = Guid.Empty, dismissed = Guid.Empty;
            vm.AssignOfferAccepted += (_, x) => accepted = x;
            vm.AssignOfferDismissed += (_, x) => dismissed = x;

            vm.AcceptAssignOfferCommand.Execute(null);
            Assert.Equal(g, accepted);
            Assert.False(vm.HasAssignOffer);      // cleared before the event fires
            Assert.Equal(Guid.Empty, dismissed);

            vm.SetAssignOffer(g, "DualSense");
            vm.DismissAssignOfferCommand.Execute(null);
            Assert.Equal(g, dismissed);
            Assert.False(vm.HasAssignOffer);

            // Empty guid is a clear, not an offer.
            vm.SetAssignOffer(Guid.Empty, "x");
            Assert.False(vm.HasAssignOffer);
        }

        // ── a controller that goes takes its offer with it (2026-12-25) ─

        /// <summary>The page is Controller 2's, which has no device and is
        /// offered the pad that Controller 3 uses. The X on Controller 1's
        /// pill deletes that one, and Controller 3 moves to the open page.
        /// The question whether to assign its own pad to it stood there until
        /// the next device came or went.</summary>
        [Fact]
        public void AfterADelete_TheNextControllerIsNotOfferedTheDeviceItHas()
        {
            using var room = new Room(controllers: 3);
            var pad = room.Connects("DualSense", on: 2);
            room.Opens(1);
            Assert.Equal(pad, room.Vm.Pads[1].AssignOfferGuid);

            room.Deletes(0);

            Assert.True(SettingsManager.GetAssignedSlots(pad).Contains(1));
            Assert.False(room.Vm.Pads[1].HasAssignOffer);
        }

        /// <summary>The controller with the offer is deleted from its own
        /// page, which goes to Home first. The next controller has a device of
        /// its own, and the one offered is none of its business: a visit to
        /// its page did not take the question back either.</summary>
        [Fact]
        public void AfterADelete_TheOfferOfTheDeletedControllerIsGone()
        {
            using var room = new Room(controllers: 2);
            // A pad seen before is offered to an empty controller alone.
            room.Vm.Settings.AssignOfferNewDevice = false;
            var offered = room.Connects("DualSense");
            room.Connects("Xbox Wireless Controller", on: 1);
            room.Opens(0);
            Assert.Equal(offered, room.Vm.Pads[0].AssignOfferGuid);

            room.Vm.SelectedNavTag = "Home";
            room.Deletes(0);
            Assert.False(room.Vm.Pads[0].HasAssignOffer);

            room.Opens(0);
            Assert.False(room.Vm.Pads[0].HasAssignOffer);
        }

        /// <summary>The open page's controller has moved to a lower number and
        /// the page's number has none any more. Assign there would make a new
        /// one, so nothing is offered, not by the next device either. The
        /// controller that moved is offered the pad on its own page.</summary>
        [Fact]
        public void APageWithoutAController_IsOfferedNothing()
        {
            using var room = new Room(controllers: 2);
            var pad = room.Connects("DualSense");
            room.Opens(1);
            Assert.Equal(pad, room.Vm.Pads[1].AssignOfferGuid);

            room.Deletes(0);
            Assert.False(SettingsManager.SlotCreated[1]);
            Assert.False(room.Vm.Pads[1].HasAssignOffer);
            room.Walks();
            Assert.False(room.Vm.Pads[1].HasAssignOffer);

            room.Opens(0);
            Assert.Equal(pad, room.Vm.Pads[0].AssignOfferGuid);
        }

        /// <summary>A profile brings other controllers to the same numbers.
        /// The one it brings to the open page has a device, so the offer for an
        /// empty controller ends there, and it comes back with the empty
        /// one.</summary>
        [Fact]
        public void AfterAProfileLoad_TheOfferIsAskedAnew()
        {
            using var room = new Room(controllers: 1);
            // A pad seen before is offered to an empty controller alone.
            room.Vm.Settings.AssignOfferNewDevice = false;
            var offered = room.Connects("DualSense");
            var used = room.Connects("Xbox Wireless Controller", on: 0);
            var other = room.Service.SnapshotCurrentProfile();
            room.Unassigns(used);
            var empty = room.Service.SnapshotCurrentProfile();
            room.Opens(0);
            Assert.Equal(offered, room.Vm.Pads[0].AssignOfferGuid);

            room.Loads(other);
            Assert.Contains(0, SettingsManager.GetAssignedSlots(used));
            Assert.False(room.Vm.Pads[0].HasAssignOffer);

            room.Loads(empty);
            Assert.Equal(offered, room.Vm.Pads[0].AssignOfferGuid);
        }

        /// <summary>Not Now is said to a controller, and goes with it when a
        /// delete gives it another number. The one that takes the number was
        /// asked nothing yet.</summary>
        [Fact]
        public void AfterADelete_NotNowStaysWithItsController()
        {
            using var room = new Room(controllers: 3);
            var pad = room.Connects("DualSense");
            room.Opens(1);
            room.SaysNotNow(1);
            Assert.False(room.Vm.Pads[1].HasAssignOffer);

            room.Deletes(0);
            Assert.Equal(pad, room.Vm.Pads[1].AssignOfferGuid);
            room.Opens(0);
            Assert.False(room.Vm.Pads[0].HasAssignOffer);

            // The controller that was told Not Now is deleted, and a new one
            // takes its number.
            room.SaysNotNow(1);
            room.Deletes(1);
            Assert.Equal(1, room.Devices.CreateSlot(VirtualControllerType.Xbox));
            room.Opens(1);
            Assert.Equal(pad, room.Vm.Pads[1].AssignOfferGuid);
        }

        /// <summary>The services as the main window wires them, without an
        /// engine, and a number of virtual controllers with no device. The
        /// first device walk is over, so a pad that connects is offered.</summary>
        private sealed class Room : IDisposable
        {
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
            private readonly string _active = SettingsManager.ActiveProfileId;
            private readonly ProfileData _pending = SettingsManager.PendingDefaultSnapshot;
            private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
            private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
            private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
            private readonly List<int>[] _orders =
            {
                SettingsManager.XboxSlotOrder, SettingsManager.PlayStationSlotOrder, SettingsManager.ExtendedSlotOrder,
                SettingsManager.KeyboardMouseSlotOrder, SettingsManager.MidiSlotOrder,
            };
            private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;

            public Room(int controllers)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.Profiles = new List<ProfileData>();
                SettingsManager.ActiveProfileId = null;
                SettingsManager.PendingDefaultSnapshot = null;
                Array.Clear(SettingsManager.SlotCreated);
                Array.Clear(SettingsManager.SlotEnabled);
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.XboxSlotOrder = new List<int>();
                SettingsManager.PlayStationSlotOrder = new List<int>();
                SettingsManager.ExtendedSlotOrder = new List<int>();
                SettingsManager.KeyboardMouseSlotOrder = new List<int>();
                SettingsManager.MidiSlotOrder = new List<int>();

                Vm = new MainViewModel();
                var settings = new SettingsService(Vm);
                Service = new InputService(Vm) { SettingsService = settings };
                Devices = new DeviceService(Vm, settings);
                Devices.DeviceAssignmentChanged += (_, _) => Service.RefreshAfterDeviceAssignmentChange();
                Vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.SelectedNavTag)) Service.ReEvaluateAssignOffersForNav();
                };
                for (int i = 0; i < controllers; i++) Assert.Equal(i, Devices.CreateSlot(VirtualControllerType.Xbox));
                Walks();
            }

            public MainViewModel Vm { get; }
            public InputService Service { get; }
            public DeviceService Devices { get; }

            public void Walks() => Call("EvaluateAssignOffers");

            public void Opens(int number) => Vm.SelectedNavTag = $"Pad{number + 1}";

            public Guid Connects(string name, int on = -1)
            {
                var device = new UserDevice
                {
                    InstanceGuid = Guid.NewGuid(), ProductGuid = Guid.NewGuid(), CapType = InputDeviceType.Gamepad,
                    InstanceName = name, ProductName = name, IsOnline = true,
                };
                SettingsManager.UserDevices.Items.Add(device);
                Service.RefreshDeviceList();
                if (on >= 0) Devices.AssignDeviceToSlot(device.InstanceGuid, on);
                Walks();
                return device.InstanceGuid;
            }

            /// <summary>What the load leaves to the interface's queue runs
            /// as well.</summary>
            public void Loads(ProfileData profile)
            {
                Service.ApplyProfile(profile);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }

            public void Unassigns(Guid device)
            {
                SettingsManager.UserSettings.Items.RemoveAll(s => s.InstanceGuid == device);
                Service.RefreshAfterDeviceAssignmentChange();
            }

            public void SaysNotNow(int number)
            {
                var pad = Vm.Pads[number];
                var device = pad.AssignOfferGuid;
                Assert.NotEqual(Guid.Empty, device);
                pad.DismissAssignOfferCommand.Execute(null);
                Call("OnAssignOfferDismissed", pad, device);
            }

            /// <summary>What the main window does when the X on a pill is
            /// clicked while another page is open.</summary>
            public void Deletes(int number)
            {
                Assert.NotEqual(number, Vm.SelectedPadIndex);
                var info = Devices.DeleteSlot(number);
                Service.OnSlotDeleted(number, info.Type, info.OldGroupPosition, deletedSlotHadActiveVc: false);
                Vm.Devices.RefreshSlotButtons();
                Service.RefreshDeviceList();
            }

            private void Call(string method, params object[] with) =>
                typeof(InputService).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Service, with);

            public void Dispose()
            {
                SettingsManager.UserSettings = _settings;
                SettingsManager.UserDevices = _devices;
                SettingsManager.Profiles = _profiles;
                SettingsManager.ActiveProfileId = _active;
                SettingsManager.PendingDefaultSnapshot = _pending;
                Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
                Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
                SettingsManager.SlotMappingSets = _sets;
                SettingsManager.XboxSlotOrder = _orders[0];
                SettingsManager.PlayStationSlotOrder = _orders[1];
                SettingsManager.ExtendedSlotOrder = _orders[2];
                SettingsManager.KeyboardMouseSlotOrder = _orders[3];
                SettingsManager.MidiSlotOrder = _orders[4];
                SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            }
        }

        // ── the settings round-trip ────────────────────────────────────

        [Fact]
        public void Settings_DefaultOnAndRoundTrip()
        {
            var d = new AppSettingsData();
            Assert.True(d.AssignOfferNewDevice);
            Assert.True(d.AssignOfferEmptySlot);
            // Home's prompt (#574), the third switch of the card.
            Assert.True(d.AssignOfferHome);

            d.AssignOfferNewDevice = false;
            d.AssignOfferHome = false;
            var ser = new System.Xml.Serialization.XmlSerializer(typeof(AppSettingsData));
            var sw = new StringWriter();
            ser.Serialize(sw, d);
            var back = (AppSettingsData)ser.Deserialize(new StringReader(sw.ToString()));
            Assert.False(back.AssignOfferNewDevice);
            Assert.True(back.AssignOfferEmptySlot);
            Assert.False(back.AssignOfferHome);

            // A file written before the switch existed reads as on.
            string older = System.Text.RegularExpressions.Regex.Replace(
                sw.ToString(), "<AssignOfferHome>false</AssignOfferHome>", string.Empty);
            Assert.DoesNotContain("AssignOfferHome", older);
            Assert.True(((AppSettingsData)ser.Deserialize(new StringReader(older))).AssignOfferHome);
        }

        // ── discussion #348: the open row keeps its editor ─────────────

        /// <summary>A selected Unassigned row became a plain mapping the
        /// moment its first source landed, and the trigger that swapped a
        /// plain row's cells for a one-line summary then collapsed the cells
        /// (Record, Clear, Invert, Half, Bidirectional) under the open
        /// details strip. A row has no cells now (#574): it is its line,
        /// and its options show under the line by selection alone, so no
        /// state of the row's sources can take them away. This holds the
        /// two facts that make it so. Source-text lock, since the row
        /// template has no in-process seam.</summary>
        [Fact]
        public void AnOpenRowsOptionsShowBySelectionAlone()
        {
            string xaml = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(
                Path.Combine("PadForge.App", "Views", "PadPage.xaml")));
            Assert.Contains("<DataGrid.RowDetailsVisibilityMode>VisibleWhenSelected</DataGrid.RowDetailsVisibilityMode>", xaml);

            int start = xaml.IndexOf("<ControlTemplate TargetType=\"DataGridRow\">", StringComparison.Ordinal);
            Assert.True(start > 0, "the mapping row's template was not found; re-anchor this lock");
            int end = xaml.IndexOf("</ControlTemplate>", start, StringComparison.Ordinal);
            string row = xaml.Substring(start, end - start);
            // The body is a plain presenter of the table's details
            // template, shown by the row's own details visibility, which
            // is the row's selection. WPF's row details part is not in
            // the row: it throws on a click in a table with no columns
            // (MappingTableInputTests).
            Assert.Matches(@"<ContentPresenter x:Name=""RowBody"" Grid\.Row=""1""\s+Content=""\{Binding\}""\s+ContentTemplate=""\{TemplateBinding DetailsTemplate\}""\s+Visibility=""\{TemplateBinding DetailsVisibility\}""/>", row);
            Assert.DoesNotContain("<DataGridDetailsPresenter", row);
            // Nothing in the row hides a part of it by what the row holds.
            Assert.DoesNotContain("DataGridCellsPresenter", row);
            Assert.DoesNotContain("IsTrivialDirect", row);
            Assert.DoesNotContain("HasAnySource", row);
        }
    }
}
