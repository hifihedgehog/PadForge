using System;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The device rows a quiet slot compares are found once and kept while
    /// the device list, its version and the configuration generation stand,
    /// and found again on every pass for a guid two rows share (the empty
    /// guid, whose records a settings file may hold more than one of), since
    /// which of them reads (the first online one) moves with no change to the
    /// list.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietDeviceRowTests
    {
        private static readonly Guid Pad = new("7a000000-0000-4000-8000-0000000000a7");
        private static readonly Guid Other = new("7b000000-0000-4000-8000-0000000000b7");

        private static MappingSet Set() => Set(Pad);

        private static MappingSet Set(Guid device)
        {
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
            set.Rows.Add(SlotQuietScript.Row("ButtonB", "Button 1", device.ToString()));
            return set;
        }

        /// <summary>A settings file that holds two records under the empty
        /// guid keeps both at the load, which collapses every other guid. The
        /// slot's setting is on that guid, and the second row, behind the
        /// first in the list, comes online as the first goes away.
        /// LookupUserDevice, which the rows read through, answers with the
        /// first online row, the second, and the slot's compare follows it: a
        /// press on the second row runs the rows on its pass.</summary>
        [Fact]
        public void TwoRowsUnderTheEmptyGuid_TheOneOnlineIsTheOneCompared()
        {
            using var rig = new SlotQuietTests.Rig(new[] { Guid.Empty }, Set(Guid.Empty), () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            var twinPad = new WebControllerDevice(Guid.Empty.ToString() + "-twin", "Quiet slot twin probe") { HasRumble = false };
            twinPad.SetConnected(true);
            var twin = new UserDevice
            {
                InstanceGuid = Guid.Empty, Device = twinPad, IsOnline = false, CapType = InputDeviceType.Gamepad,
                VendorId = 0x045E, ProdId = 0x0B13,
            };
            int dropped = 0;
            var loaded = PadForge.Services.SettingsService.DedupeDevicesByGuid(new[] { rig.Pads[0].Row, twin }, ref dropped);
            Assert.Equal(0, dropped);
            Assert.Equal(2, loaded.Count);
            SettingsManager.UserDevices.Items.Clear();
            foreach (var ud in loaded) SettingsManager.UserDevices.Items.Add(ud);
            for (int i = 0; i < 5; i++) rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
            rig.Pads[0].Row.IsOnline = false;
            twin.IsOnline = true;
            for (int i = 0; i < 4; i++) rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
            twinPad.UpdateButton(1, true);
            rig.Pass();
            Assert.False(rig.Im.SlotSkippedForTest(0), "the press on the row LookupUserDevice answers with did not run the rows");
            rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0));
        }

        [Fact]
        public void TheRowsAreFoundOnce_AndAgainOnlyWhenTheListOrTheGenerationMoves()
        {
            using var rig = new SlotQuietTests.Rig(new[] { Pad }, Set(), () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            var counter = typeof(InputManager).GetField("_slotRowLookups", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(counter);
            int Lookups() => (int)counter.GetValue(rig.Im);
            for (int i = 0; i < 4; i++) rig.Pass();
            int found = Lookups();
            Assert.True(found > 0);
            for (int i = 0; i < 10; i++) rig.Pass();
            Assert.Equal(found, Lookups());
            Assert.True(rig.Im.SlotSkippedForTest(0));
            // A device added to the list.
            SlotQuietScript.AddUnassignedPad(Other);
            rig.Pass();
            Assert.Equal(found + 1, Lookups());
            for (int i = 0; i < 5; i++) rig.Pass();
            Assert.Equal(found + 1, Lookups());
            // An in-place change reported.
            typeof(InputManager).GetMethod("NoteConfigurationEdited", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            rig.Pass();
            Assert.Equal(found + 2, Lookups());
        }
    }
}
