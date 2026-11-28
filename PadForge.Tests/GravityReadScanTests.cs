using System;
using System.Collections.Generic;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The configuration scan that decides whether the gravity low-pass has
    /// a reader: with none, a hidden window's UI timer parks with a gyro pad
    /// online, and with one it keeps the 33 ms rate the low-pass steps at.
    /// </summary>
    public class GravityReadScanTests
    {
        private static UserSetting Assigned(PadSetting ps)
        {
            var us = new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = 0 };
            us.SetPadSetting(ps);
            return us;
        }

        private static MappingSet SetWith(string descriptor)
        {
            var set = new MappingSet();
            var row = new MappingRow();
            row.Sources.Add(new MappingSource { Descriptor = descriptor });
            set.Rows.Add(row);
            return set;
        }

        [Fact]
        public void A_controller_setting_reads_the_low_pass_in_Player_or_World_Space_or_with_the_compass()
        {
            Assert.False(InputService.PadSettingReadsGravity(new PadSetting()));
            Assert.True(InputService.PadSettingReadsGravity(new PadSetting { GyroSpace = "Player" }));
            Assert.True(InputService.PadSettingReadsGravity(new PadSetting { GyroSpace = "World" }));
            Assert.True(InputService.PadSettingReadsGravity(new PadSetting { GyroCompassYaw = "1" }));
            Assert.False(InputService.PadSettingReadsGravity(null));
        }

        [Theory]
        [InlineData("Motion Lean", true)]
        [InlineData("Motion Lean L", true)]
        [InlineData("Motion Shake", true)]
        [InlineData("Motion Shake L", true)]
        [InlineData("Gyro Lean X", true)]
        [InlineData("Gyro Tilt Y", true)]
        [InlineData("Gyro Yaw", false)]
        [InlineData("Button 0", false)]
        public void A_descriptor_that_reads_it_anywhere_in_a_mapping_set_counts(string descriptor, bool reads)
        {
            Assert.Equal(reads, InputService.ConfigReadsGravity(null, new[] { null, SetWith(descriptor) }, null, null));
            // Each descriptor the engine routes to the low-pass is one the words name.
            bool engine = PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionLeanDescriptor(descriptor)
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionLeanAuxDescriptor(descriptor)
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionShakeDescriptor(descriptor)
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionShakeAuxDescriptor(descriptor)
                || PadForge.Engine.Common.Mapping.SourceCoercion.IsGravityTiltFamilyDescriptor(descriptor);
            Assert.Equal(engine, reads);
        }

        [Fact]
        public void An_assigned_device_setting_or_a_macro_counts_and_nothing_else_does()
        {
            Assert.False(InputService.ConfigReadsGravity(new[] { Assigned(new PadSetting()) }, new[] { SetWith("Gyro Yaw") },
                new[] { new List<MacroItem> { new MacroItem() } }, null));
            Assert.True(InputService.ConfigReadsGravity(new[] { Assigned(new PadSetting { GyroSpace = "Player" }) }, null, null, null));
            var unassigned = Assigned(new PadSetting { GyroSpace = "Player" });
            unassigned.MapTo = -1;
            Assert.False(InputService.ConfigReadsGravity(new[] { unassigned }, null, null, null));
            var macro = new MacroItem { Name = "Steer by Motion Lean" };
            Assert.True(InputService.ConfigReadsGravity(null, null, new[] { new List<MacroItem> { macro } }, null));
        }
    }
}
