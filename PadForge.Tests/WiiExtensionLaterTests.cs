using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A Nunchuk or a Classic Controller plugged into a Wii Remote
    /// that is on a virtual controller already gets the rows an assignment
    /// gives it. The remote alone lists its seven buttons and the D-pad
    /// (SDL_gamepad.c, the mapping of a remote with no extension), so its
    /// default has no stick, shoulder or trigger, and nothing gave them to it
    /// afterward.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WiiExtensionLaterTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;

        public WiiExtensionLaterTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
        }

        // What SDL maps in each configuration, in PadForge's positions: the
        // axes LX LY LT RX RY RT, the buttons A B X Y LB RB Back Start LS RS
        // Guide.
        private static readonly int[] RemoteButtons = { 0, 1, 2, 3, 6, 7, 10 };
        private static readonly (int[] Axes, int[] Buttons) Alone = (Array.Empty<int>(), RemoteButtons);
        private static readonly (int[] Axes, int[] Buttons) Nunchuk = (new[] { 0, 1, 2 }, RemoteButtons.Append(4).ToArray());
        private static readonly (int[] Axes, int[] Buttons) Classic = (Enumerable.Range(0, 6).ToArray(), Enumerable.Range(0, 11).ToArray());

        /// <summary>An open device, for the record of a remote that is
        /// connected.</summary>
        public class OpenDevice : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
                => method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }

        private static UserDevice Remote((int[] Axes, int[] Buttons) shape)
        {
            var ud = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(),
                VendorId = 0x057E,
                ProdId = 0x0306,
                ProductName = "Nintendo Wii Remote",
                DevicePath = "test://wii",
                CapType = InputDeviceType.Gamepad,
                RawButtonCount = 22,
                HasAccel = true,
                Device = DispatchProxy.Create<ISdlInputDevice, OpenDevice>(),
                IsOnline = true,
            };
            Plug(ud, shape);
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
            return ud;
        }

        /// <summary>The record after SDL listed the remote again with another
        /// extension: its objects are read anew, the rest stays.</summary>
        private static void Plug(UserDevice ud, (int[] Axes, int[] Buttons) shape)
        {
            ud.DeviceObjects = shape.Axes.Select(i => new DeviceObjectItem { InputIndex = i, ObjectType = DeviceObjectTypeFlags.AbsoluteAxis })
                .Concat(shape.Buttons.Select(i => new DeviceObjectItem { InputIndex = i, ObjectType = DeviceObjectTypeFlags.PushButton }))
                .Append(new DeviceObjectItem { InputIndex = 0, ObjectType = DeviceObjectTypeFlags.PointOfViewController })
                .ToArray();
            ud.CapAxeCount = shape.Axes.Length;
            ud.CapButtonCount = shape.Buttons.Length;
        }

        private static (VirtualControllerType Type, string Profile, ExtendedSlotConfig Extended) Shape(VirtualControllerType type) => type switch
        {
            VirtualControllerType.PlayStation => (type, "dualsense", null),
            VirtualControllerType.Nintendo => (type, "switch-pro", null),
            VirtualControllerType.Extended => (type, null, new ExtendedSlotConfig()),
            VirtualControllerType.Xbox => (type, "xbox-360-wired", null),
            _ => (type, null, null),
        };

        /// <summary>An assignment as the program makes one: the default the
        /// record builds now, and what that default leaves for later.</summary>
        private static UserSetting Assign(UserDevice ud, VirtualControllerType type = VirtualControllerType.Xbox, int slot = 0)
        {
            var (_, profile, extended) = Shape(type);
            var ps = SettingsManager.CreateDefaultPadSetting(ud, type, profile, extended);
            var us = new UserSetting { InstanceGuid = ud.InstanceGuid, MapTo = slot };
            us.SetPadSetting(ps);
            us.PadSettingChecksum = ps.PadSettingChecksum;
            lock (SettingsManager.UserSettings.SyncRoot) SettingsManager.UserSettings.Items.Add(us);
            BlissBoxRuntime.NoteOwedDefault(us, ud, fresh: true);
            return us;
        }

        /// <summary>What the device walk does for a device that came back
        /// (InputService.CompleteOwedBlissBoxMappings, then
        /// InputService.MapWhatDevicesGained). True when a row
        /// changed.</summary>
        private static bool Walk(UserDevice ud, VirtualControllerType type = VirtualControllerType.Xbox)
        {
            bool mapped = false;
            if (BlissBoxRuntime.OwedDefaultReady(ud, out var map) && DeviceService.PortHasOwedMapping(ud))
            {
                Assert.Null(map);
                DeviceService.AutoMapIdentifiedPort(ud, map, _ => Shape(type), out mapped);
            }
            return DeviceService.MapAddedInputs(_ => Shape(type)) | mapped;
        }

        /// <summary>Every row a setting holds, by its target.</summary>
        private static string Rows(PadSetting ps)
        {
            var rows = (ps.RawMappingEntries ?? Array.Empty<RawMappingEntry>()).Select(e => e.Key + "=" + e.Value)
                .Concat((ps.MidiMappingEntries ?? Array.Empty<RawMappingEntry>()).Select(e => e.Key + "=" + e.Value))
                .Concat((ps.KbmMappingEntries ?? Array.Empty<RawMappingEntry>()).Select(e => e.Key + "=" + e.Value))
                .Concat((ps.VrMappingEntries ?? Array.Empty<RawMappingEntry>()).Select(e => e.Key + "=" + e.Value))
                .Concat(typeof(PadSetting).GetProperties()
                    .Where(p => p.PropertyType == typeof(string) && p.CanWrite && p.Name != nameof(PadSetting.PadSettingChecksum))
                    .Select(p => (p.Name, Value: p.GetValue(ps) as string))
                    .Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => p.Name + "=" + p.Value));
            return string.Join("\n", rows.OrderBy(r => r, StringComparer.Ordinal));
        }

        public static IEnumerable<object[]> Every()
            => from type in Enum.GetValues<VirtualControllerType>()
               from classic in new[] { false, true }
               select new object[] { type, classic };

        /// <summary>On every type of controller the remote ends as an
        /// assignment made with the extension plugged in leaves it.</summary>
        [Theory]
        [MemberData(nameof(Every))]
        public void AnExtensionPluggedInLaterIsMappedAsOneThatWasThere(VirtualControllerType type, bool classic)
        {
            var ud = Remote(Alone);
            var us = Assign(ud, type);
            string alone = Rows(us.GetPadSetting());
            Assert.False(Walk(ud, type));

            Plug(ud, classic ? Classic : Nunchuk);
            Assert.True(Walk(ud, type));

            var (_, profile, extended) = Shape(type);
            string whole = Rows(SettingsManager.CreateDefaultPadSetting(ud, type, profile, extended));
            Assert.NotEqual(alone, whole);
            Assert.Equal(whole, Rows(us.GetPadSetting()));
            Assert.Equal(us.GetPadSetting().PadSettingChecksum, us.PadSettingChecksum);
        }

        [Fact]
        public void ANunchukGivesTheLeftStickTheLeftShoulderAndTheLeftTrigger()
        {
            var ud = Remote(Alone);
            var ps = Assign(ud).GetPadSetting();
            Assert.True(string.IsNullOrEmpty(ps.LeftThumbAxisX));
            Plug(ud, Nunchuk);
            Assert.True(Walk(ud));
            Assert.Equal(("Axis 0", "Axis 1", "Axis 2", "Button 4"), (ps.LeftThumbAxisX, ps.LeftThumbAxisY, ps.LeftTrigger, ps.LeftShoulder));
            Assert.True(string.IsNullOrEmpty(ps.RightThumbAxisX));
        }

        /// <summary>The rows the user bound or cleared before the Nunchuk came
        /// stay as they are.</summary>
        [Fact]
        public void TheUsersOwnRowsStay()
        {
            var ud = Remote(Alone);
            var us = Assign(ud);
            var ps = us.GetPadSetting();
            ps.ButtonGuide = string.Empty;
            DeviceService.KeepAuthoredRow(0, "Base", nameof(PadSetting.ButtonGuide), null);
            ps.LeftTrigger = "Button 1";
            DeviceService.KeepAuthoredRow(0, "Base", nameof(PadSetting.LeftTrigger), null);

            Plug(ud, Nunchuk);
            Assert.True(Walk(ud));
            Assert.Equal((string.Empty, "Button 1", "Axis 0"), (ps.ButtonGuide, ps.LeftTrigger, ps.LeftThumbAxisX));
        }

        /// <summary>It happens once. A row of the Nunchuk's that the user
        /// clears stays clear however often it is plugged in again.</summary>
        [Fact]
        public void ARowClearedAfterwardStaysClear()
        {
            var ud = Remote(Alone);
            var ps = Assign(ud).GetPadSetting();
            Plug(ud, Nunchuk);
            Assert.True(Walk(ud));

            ps.LeftShoulder = string.Empty;
            Plug(ud, Alone);
            Assert.False(Walk(ud));
            Plug(ud, Nunchuk);
            Assert.False(Walk(ud));
            Assert.Equal(string.Empty, ps.LeftShoulder);
        }

        public static IEnumerable<object[]> EveryType()
            => Enum.GetValues<VirtualControllerType>().Select(type => new object[] { type });

        /// <summary>A Classic Controller plugged in where a Nunchuk was has a
        /// right stick, a right shoulder and a right trigger of its own. The
        /// remote ends as an assignment made with it plugged in leaves
        /// it.</summary>
        [Theory]
        [MemberData(nameof(EveryType))]
        public void ASecondExtensionIsMappedAsTheFirst(VirtualControllerType type)
        {
            var ud = Remote(Alone);
            var us = Assign(ud, type);
            Plug(ud, Nunchuk);
            Assert.True(Walk(ud, type));
            Plug(ud, Classic);
            Assert.True(Walk(ud, type));
            var (_, profile, extended) = Shape(type);
            Assert.Equal(Rows(SettingsManager.CreateDefaultPadSetting(ud, type, profile, extended)), Rows(us.GetPadSetting()));
            Assert.Equal(us.GetPadSetting().PadSettingChecksum, us.PadSettingChecksum);
            Assert.False(Walk(ud, type));
        }

        /// <summary>So is one that follows the Nunchuk the remote was assigned
        /// with.</summary>
        [Theory]
        [MemberData(nameof(EveryType))]
        public void AnExtensionAfterTheOneItWasAssignedWithIsMapped(VirtualControllerType type)
        {
            var ud = Remote(Nunchuk);
            var us = Assign(ud, type);
            Assert.False(Walk(ud, type));
            Plug(ud, Classic);
            Assert.True(Walk(ud, type));
            var (_, profile, extended) = Shape(type);
            Assert.Equal(Rows(SettingsManager.CreateDefaultPadSetting(ud, type, profile, extended)), Rows(us.GetPadSetting()));
        }

        /// <summary>A row of the Nunchuk's that the user cleared stays clear
        /// when the Classic Controller comes, whose input it would
        /// read.</summary>
        [Fact]
        public void ARowClearedBetweenTwoExtensionsStaysClear()
        {
            var ud = Remote(Alone);
            var ps = Assign(ud).GetPadSetting();
            Plug(ud, Nunchuk);
            Assert.True(Walk(ud));
            ps.LeftShoulder = string.Empty;
            Plug(ud, Classic);
            Assert.True(Walk(ud));
            Assert.Equal((string.Empty, "Button 5", "Axis 3"), (ps.LeftShoulder, ps.RightShoulder, ps.RightThumbAxisX));
        }

        /// <summary>A Balance Board shares the remote's product. It has no
        /// default, before and after.</summary>
        [Fact]
        public void ABalanceBoardGetsNoRows()
        {
            var ud = Remote(Nunchuk);
            ud.ProductName = "Nintendo Wii Balance Board";
            var us = Assign(ud);
            string rows = Rows(us.GetPadSetting());
            Plug(ud, Classic);
            Assert.False(Walk(ud));
            Assert.Equal(rows, Rows(us.GetPadSetting()));
        }

        /// <summary>A remote put on a controller by an earlier version, one
        /// assigned with its Nunchuk in, and one read raw keep what they
        /// have.</summary>
        [Fact]
        public void NothingElseIsMapped()
        {
            var before = Remote(Alone);
            var us = Assign(before);
            us.BlissBoxOwed = BlissBoxOwedMapping.None;
            us.AutoMappedInputs = null;
            string rows = Rows(us.GetPadSetting());
            Plug(before, Nunchuk);
            Assert.False(Walk(before));
            Assert.Equal(rows, Rows(us.GetPadSetting()));

            var with = Remote(Nunchuk);
            Assert.Equal(BlissBoxOwedMapping.None, Assign(with, slot: 1).BlissBoxOwed);

            var raw = Remote(Alone);
            raw.ForceRawJoystickMode = true;
            Assert.Equal(BlissBoxOwedMapping.None, Assign(raw, slot: 2).BlissBoxOwed);
            raw.ForceRawJoystickMode = false;
            var later = Assign(raw, slot: 3);
            raw.ForceRawJoystickMode = true;
            Plug(raw, Nunchuk);
            Assert.False(Walk(raw));
            Assert.True(string.IsNullOrEmpty(later.GetPadSetting().LeftThumbAxisX));

            var pad = Remote(Alone);
            pad.ProdId = 0x2009;
            Assert.Equal(BlissBoxOwedMapping.None, Assign(pad, slot: 4).BlissBoxOwed);
        }

        /// <summary>A layer pasted onto Base replaces every row there, the
        /// user's word on them as Clear All is, so nothing is filled in
        /// afterward.</summary>
        [Fact]
        public void APasteOntoBaseIsTheUsersWord()
        {
            var sets = SettingsManager.SlotMappingSets;
            try
            {
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                var ud = Remote(Alone);
                var us = Assign(ud);
                PadForge.Views.PadPage.PasteLayer(new PadViewModel(0), "Layer1", new List<MappingRow>());
                Assert.True(DeviceService.PortHasOwedMapping(ud));
                PadForge.Views.PadPage.PasteLayer(new PadViewModel(0), "Base", new List<MappingRow>());
                Plug(ud, Nunchuk);
                Assert.False(Walk(ud));
                Assert.True(string.IsNullOrEmpty(us.GetPadSetting().LeftThumbAxisX));
            }
            finally { SettingsManager.SlotMappingSets = sets; }
        }
    }
}
