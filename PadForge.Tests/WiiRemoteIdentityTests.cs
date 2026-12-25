using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Which Wii Remote configurations carry the IR camera's axes. The fork's
    /// WiiRemoteHasIRCamera (SDL_hidapi_wii.c) gives them to the bare remote
    /// and the Nunchuk and Classic Controller configurations only, under the
    /// names SDL_WiiExt_TypeName gives each (SDL_hidapi_wii_ext_proto.c).
    /// </summary>
    public class WiiRemoteIdentityTests
    {
        [Theory]
        [InlineData("Nintendo Wii Remote")]
        [InlineData("Nintendo Wii Remote with Nunchuk")]
        [InlineData("Nintendo Wii Remote with Classic Controller")]
        public void TheRemoteAndItsNunchukAndClassicConfigurations_CarryTheCamera(string name)
        {
            Assert.True(WiiRemoteIdentity.CarriesIrCamera(0x057E, name));
            var ud = new UserDevice { VendorId = 0x057E, ProdId = 0x0306, ProductName = name };
            Assert.True(ud.HasIrCamera);
            Assert.Contains(PadForge.Common.MappingDisplayResolver.BuildInputChoices(ud), c => c.Descriptor == "IR Pointer X");
        }

        /// <summary>A decoded extension spends axes 6 and up on its own
        /// controls (the drum kit's 13 axes hold hit velocities on 6-11), and an
        /// unknown extension, the Wii U Pro and the Balance Board get no IR
        /// axes, so none is offered the pointer.</summary>
        [Theory]
        [InlineData("Nintendo Wii Remote with Guitar")]
        [InlineData("Nintendo Wii Remote with Drum Kit")]
        [InlineData("Nintendo Wii Remote with DJ Turntable")]
        [InlineData("Nintendo Wii Remote with Taiko Drum")]
        [InlineData("Nintendo Wii Remote with uDraw Tablet")]
        [InlineData("Nintendo Wii Remote with Drawsome Tablet")]
        [InlineData("Nintendo Wii Remote with Shinkansen Controller")]
        [InlineData("Nintendo Wii Remote with Unknown Extension")]
        [InlineData("Nintendo Wii U Pro Controller")]
        [InlineData("Nintendo Wii Balance Board")]
        public void EveryOtherConfiguration_HasNoCamera(string name)
        {
            Assert.False(WiiRemoteIdentity.CarriesIrCamera(0x057E, name));
            var ud = new UserDevice { VendorId = 0x057E, ProdId = 0x0306, ProductName = name };
            Assert.False(ud.HasIrCamera);
            Assert.DoesNotContain(PadForge.Common.MappingDisplayResolver.BuildInputChoices(ud), c => c.Descriptor == "IR Pointer X");
        }

        /// <summary>The remote's own buttons stand beside an extension's from
        /// 26 raw buttons on: the Classic Controller, every decoded extension
        /// and one the driver does not know (SDL_hidapi_wii.c, the capabilities
        /// in OpenJoystick). A bare remote, one with a Nunchuk and a Wii U Pro
        /// Controller declare 15, and a Balance Board none.</summary>
        [Theory]
        [InlineData(0x057E, 0x0306, 26, true)]
        [InlineData(0x057E, 0x0330, 26, true)]
        [InlineData(0x057E, 0x0306, 32, true)]
        [InlineData(0x057E, 0x0306, 15, false)]
        [InlineData(0x057E, 0x0330, 15, false)]
        [InlineData(0x057E, 0x0306, 0, false)]
        [InlineData(0x057E, 0x2009, 26, false)]
        [InlineData(0x054C, 0x0306, 26, false)]
        public void OnlyARemoteWithAnExtension_HasItsOwnButtonsBesideIt(int vid, int pid, int rawButtons, bool beside)
            => Assert.Equal(beside, WiiRemoteIdentity.HasOwnButtonsBesideExtension((ushort)vid, (ushort)pid, rawButtons));

        /// <summary>They have rows of their own past every raw button of an
        /// extension, and the picker offers them, live and from the record of a
        /// remote that is away.</summary>
        [Fact]
        public void TheRowsOfItsOwnButtons_StandPastTheExtensions()
        {
            Assert.True(WiiRemoteIdentity.OwnButtonsPosition >= 32);
            Assert.True(WiiRemoteIdentity.OwnButtonsPosition + WiiRemoteIdentity.OwnButtonCount <= CustomInputState.MaxButtons);
            var ud = new UserDevice
            {
                VendorId = 0x057E, ProdId = 0x0306, ProductName = "Nintendo Wii Remote with Taiko Drum",
                CapType = InputDeviceType.Gamepad, CapButtonIndices = new[] { 8, 9, 22, 23, 24, 25, 32, 33, 34, 35, 36, 37, 38 },
            };
            var choices = PadForge.Common.MappingDisplayResolver.BuildInputChoices(ud);
            for (int i = 0; i < WiiRemoteIdentity.OwnButtonCount; i++)
                Assert.Contains(choices, c => c.Descriptor == $"Button {WiiRemoteIdentity.OwnButtonsPosition + i}");
        }

        [Fact]
        public void AnotherVendorOrNoName_HasNoCamera()
        {
            Assert.False(WiiRemoteIdentity.CarriesIrCamera(0x054C, "Nintendo Wii Remote"));
            Assert.False(WiiRemoteIdentity.CarriesIrCamera(0x057E, null));
            Assert.False(WiiRemoteIdentity.CarriesIrCamera(0x057E, string.Empty));
            Assert.True(WiiRemoteIdentity.CarriesIrCamera(0x057E, " nintendo wii remote "));
        }
    }
}
