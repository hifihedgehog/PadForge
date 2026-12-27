using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A Wii Balance Board put on a virtual controller leaves its
    /// sticks alone. The board has none: SDL hands its four corner load cells
    /// over on the stick axes (SDL_gamepad.c, the mapping of the board), and a
    /// cell counts up from a zero of its own. As sticks they held both down
    /// and to the right, with nobody on the board as well.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class BalanceBoardDefaultTests
    {
        private static UserDevice Pad(string name, params int[] axes) => new()
        {
            InstanceGuid = Guid.NewGuid(),
            VendorId = 0x057E,
            ProdId = 0x0306,
            ProductName = name,
            DevicePath = "test://wii",
            CapType = InputDeviceType.Gamepad,
            CapAxeCount = axes.Length,
            RawAxisCount = 6,
            DeviceObjects = axes.Select(i => new DeviceObjectItem { InputIndex = i, ObjectType = DeviceObjectTypeFlags.AbsoluteAxis }).ToArray(),
        };

        private static UserDevice Board() => Pad("Nintendo Wii Balance Board", 0, 1, 3, 4);

        private static List<string> Inputs(UserDevice ud, VirtualControllerType type, string profile)
            => SettingsManager.CreateDefaultPadSetting(ud, type, profile,
                type == VirtualControllerType.Extended && profile == null ? new ExtendedSlotConfig() : null)
                .GetAllMappingDescriptors();

        public static TheoryData<VirtualControllerType, string> WithSticks() => new()
        {
            { VirtualControllerType.Xbox, "xbox-360-wired" },
            { VirtualControllerType.PlayStation, "dualsense" },
            { VirtualControllerType.Nintendo, "switch-pro" },
            { VirtualControllerType.Extended, null },
            { VirtualControllerType.Extended, "steam-deck" },
            { VirtualControllerType.KeyboardMouse, null },
            { VirtualControllerType.Vr, null },
        };

        [Theory]
        [MemberData(nameof(WithSticks))]
        public void TheBoard_IsPutOnNoStick(VirtualControllerType type, string profile)
        {
            Assert.Empty(Inputs(Board(), type, profile));
            // Nor is it owed rows later, as a remote with nothing plugged in is.
            Assert.False(BlissBoxRuntime.ExtensionOwed(Board()));

            // A Classic Controller's sticks are sticks, on the same axes.
            Assert.Equal(new[] { "Axis 0", "Axis 1", "Axis 3", "Axis 4" },
                Inputs(Pad("Nintendo Wii Remote with Classic Controller", 0, 1, 3, 4), type, profile).Distinct().OrderBy(d => d));
        }

        /// <summary>Nor does the board offer what a whole stick gives, its
        /// outer ring and the flick stick. Its cells do not rest in the
        /// middle, so a ring stood a third out with nobody on the board. The
        /// four corners and the board's own inputs stay.</summary>
        [Fact]
        public void TheBoard_OffersNoWholeStick()
        {
            string[] whole =
            {
                SourceCoercion.FlickStickLeftDescriptor, SourceCoercion.FlickStickRightDescriptor,
                SourceCoercion.LeftStickRingDescriptor, SourceCoercion.RightStickRingDescriptor,
            };
            string[] Offered(UserDevice ud) => PadForge.Common.MappingDisplayResolver.BuildInputChoices(ud).Select(c => c.Descriptor).ToArray();

            var board = Offered(Board());
            Assert.Empty(board.Intersect(whole));
            foreach (string own in new[] { "Axis 0", "Axis 4", "Balance Lean X", "Balance Lean Y" })
                Assert.Contains(own, board);
            Assert.Equal(whole.OrderBy(d => d), Offered(Pad("Nintendo Wii Remote with Classic Controller", 0, 1, 3, 4)).Intersect(whole).OrderBy(d => d));
        }

        /// <summary>A board known from an earlier session, whose inputs are
        /// not listed yet, gets no pad's full layout either.</summary>
        [Fact]
        public void ABoardThatIsAway_IsPutOnNothing()
        {
            var board = Board();
            board.DeviceObjects = null;
            Assert.Empty(Inputs(board, VirtualControllerType.Xbox, "xbox-360-wired"));
        }

        /// <summary>A MIDI device has no stick to hold: each corner keeps a
        /// control change of its own.</summary>
        [Fact]
        public void OnMidi_EachCornerKeepsItsControlChange()
        {
            var ps = SettingsManager.CreateDefaultPadSetting(Board(), VirtualControllerType.Midi);
            Assert.Equal(new[] { "MidiCC0=Axis 0", "MidiCC1=Axis 1", "MidiCC3=Axis 3", "MidiCC4=Axis 4" },
                ps.MidiMappingEntries.Select(e => e.Key + "=" + e.Value).OrderBy(e => e, StringComparer.Ordinal));
        }
    }
}
