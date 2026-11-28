using System;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A pad that comes back under a new instance guid takes its offline row
    /// and settings in place (Step 1's adoption). A quiet slot decided on
    /// before it reads the pad under the new guid from the next pass, as the
    /// rows do with no reuse.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietReKeyTests
    {
        private static readonly Guid Old = new("1a000000-0000-4000-8000-0000000000a1");
        private static readonly Guid New = new("1b000000-0000-4000-8000-0000000000b1");
        private static readonly Guid Product = new("1c000000-0000-4000-8000-0000000000c1");

        private static MappingSet Set()
        {
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
            set.Rows.Add(SlotQuietScript.Row("LeftThumbAxisX", "Axis 0"));
            return set;
        }

        [Fact]
        public void APadAdoptedUnderANewGuid_DrivesTheSlotOnTheReusedSlot()
        {
            var skipped = SlotQuietScript.Compare(new[] { Old }, Set, rig =>
            {
                var (row, pad, setting) = rig.Pads[0];
                row.ProductGuid = Product;
                return pass =>
                {
                    if (pass == 6) row.IsOnline = false;
                    if (pass == 8)
                    {
                        // The pad connects again on another path.
                        Assert.Same(row, rig.Im.FindOrCreateUserDevice(New, Product));
                        Assert.Equal(New, row.InstanceGuid);
                        Assert.Equal(New, setting.InstanceGuid);
                        row.IsOnline = true;
                    }
                    if (pass == 12) pad.UpdateButton(0, true);
                    if (pass == 15) pad.UpdateButton(0, false);
                    if (pass == 18) pad.UpdateAxis(0, 60000);
                };
            }, 24, engine: false);
            // Reused before the pad left and again after it came back.
            Assert.Contains(4, skipped);
            Assert.Contains(11, skipped);
            Assert.Contains(21, skipped);
        }
    }
}
