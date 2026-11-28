using System;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The poll loop's assignments signal: raised once on a pass where a
    /// slot's devices, a device's online state, a slot's creation or its
    /// live virtual controller changed, and on no other pass.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class AssignmentsChangedTests
    {
        [Fact]
        public void RaisedOnceAChange_AndNeverWithoutOne()
        {
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            var created = SettingsManager.SlotCreated;
            try
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                var im = new InputManager();
                int raised = 0;
                im.AssignmentsChanged += () => raised++;

                var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true, CapType = InputDeviceType.Gamepad };
                SettingsManager.UserDevices.Items.Add(pad);
                var us = new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 };
                SettingsManager.UserSettings.Items.Add(us);

                // The first pass of a run raises it.
                im.NoteAssignments();
                Assert.Equal(1, raised);
                for (int i = 0; i < 5; i++) im.NoteAssignments();
                Assert.Equal(1, raised);

                us.MapTo = 1;
                im.NoteAssignments();
                im.NoteAssignments();
                Assert.Equal(2, raised);

                pad.IsOnline = false;
                im.NoteAssignments();
                Assert.Equal(3, raised);

                SettingsManager.SlotCreated[1] = true;
                im.NoteAssignments();
                Assert.Equal(4, raised);

                us.InstanceGuid = Guid.NewGuid();
                im.NoteAssignments();
                Assert.Equal(5, raised);

                SettingsManager.UserSettings.Items.Remove(us);
                im.NoteAssignments();
                im.NoteAssignments();
                Assert.Equal(6, raised);
                Assert.Equal(6, im.AssignmentsVersion);
            }
            finally
            {
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
                SettingsManager.SlotCreated = created;
            }
        }
    }
}
