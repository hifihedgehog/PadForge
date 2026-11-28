using System;
using System.Collections;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A slot whose type or lanes rule out the reuse builds no key on its
    /// passes, and a slot that turns Xbox again is decided on again and
    /// waits out the settle wait, as when it first turned Xbox.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietTypeGateTests
    {
        private static readonly Guid Pad = new("6a000000-0000-4000-8000-0000000000a6");

        private static MappingSet Set()
        {
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
            return set;
        }

        /// <summary>The key the slot keeps, by count of references.</summary>
        private static int KeptKeyRefs(InputManager im, int slot)
        {
            var states = (Array)typeof(InputManager).GetField("_slotQuiet", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(im);
            var q = states.GetValue(slot);
            if (q == null) return 0;
            return ((IList)q.GetType().GetField("KeyRefs").GetValue(q)).Count;
        }

        public static TheoryData<string> RuledOut() => new() { "PlayStation", "raw surface", "motion rows", "activator" };

        [Theory]
        [MemberData(nameof(RuledOut))]
        public void ASlotRuledOutByItsTypeOrLanes_KeepsNoKey(string why)
        {
            var set = Set();
            using var rig = new SlotQuietTests.Rig(new[] { Pad }, set, () => new PadSetting());
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            rig.Pass();
            Assert.True(KeptKeyRefs(rig.Im, 0) > 0);
            switch (why)
            {
                case "PlayStation": rig.Im.SlotControllerTypes[0] = VirtualControllerType.PlayStation; break;
                case "raw surface": rig.Im.SlotRawHidSurface[0] = true; break;
                case "motion rows":
                    ((bool[])typeof(InputManager).GetField("_motionRowsActive", BindingFlags.NonPublic | BindingFlags.Instance)
                        .GetValue(rig.Im))[0] = true;
                    break;
                case "activator": set.ShiftActivators.Add(new ShiftActivator { LayerMask = "Shift1" }); break;
            }
            for (int i = 0; i < 3; i++)
            {
                rig.Pass();
                Assert.False(rig.Im.SlotSkippedForTest(0), why);
                Assert.Equal(0, KeptKeyRefs(rig.Im, 0));
            }
        }

        [Fact]
        public void ASlotThatTurnsXboxAgain_WaitsOutTheSettleWaitAgain()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig => pass =>
            {
                if (pass == 5) rig.Im.SlotControllerTypes[0] = VirtualControllerType.PlayStation;
                if (pass == 8) rig.Im.SlotControllerTypes[0] = VirtualControllerType.Xbox;
                if (pass == 12) rig.Pads[0].Pad.UpdateButton(0, true);
            }, 16, engine: false);
            Assert.Contains(4, skipped);
            Assert.DoesNotContain(skipped, p => p >= 5 && p <= 9);
            Assert.Contains(10, skipped);
            Assert.DoesNotContain(12, skipped);
            Assert.Contains(14, skipped);
        }
    }
}
