using System;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// #622: a pad's click debounce and swipe travel belong to one connection.
/// A pad held when the controller dropped kept its confirmed click, so the
/// first readings after it came back played a release click the user never
/// made. Each way a device goes offline now drops both, and the next arrival
/// seeds them again.
/// </summary>
[Collection("SettingsManagerStatics")]
public class ClickHapticsReconnectTests
{
    public enum Drop { ReadFailed, HandleLost, ConfirmedDisconnect }

    [Theory]
    [InlineData(Drop.ReadFailed)]
    [InlineData(Drop.HandleLost)]
    [InlineData(Drop.ConfirmedDisconnect)]
    public void APadHeldAtTheDrop_PlaysNoClick_WhenItComesBackReleased(Drop drop)
    {
        var devices = SettingsManager.UserDevices;
        var settings = SettingsManager.UserSettings;
        var created = SettingsManager.SlotCreated;
        var manager = new InputManager();
        TouchpadPulseService.Clear();
        try
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            manager.TouchpadGestureSettingsProvider = (_, _, _) => new TouchpadGestureSettings
            {
                EnableClickHaptics = true,
                ClickHapticsIntensity = 1f,
                EnableSwipeHaptics = true,
                SwipeHapticsIntensity = 1f,
            };

            // A DualSense, whose clicks go through the rumble burst cell.
            var pad = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0CE6,
                IsOnline = true, InputState = new CustomInputState(), CapType = InputDeviceType.Gamepad,
                Device = drop == Drop.HandleLost
                    ? null
                    : DispatchProxy.Create<ISdlInputDevice, RecordingDepthTests.NothingBehind>(),
            };
            SettingsManager.UserDevices.Items.Add(pad);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });

            // Held: the first reading seeds the debounce.
            Feed(manager, pad, clicked: true);
            Assert.True(HasState(manager, "ClickPulseStates", pad.InstanceGuid));
            Assert.True(HasState(manager, "SwipePulseStates", pad.InstanceGuid));

            if (drop == Drop.ConfirmedDisconnect)
            {
                pad.IsOnline = false;
                typeof(InputManager).GetMethod("MarkDeviceOffline", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(manager, new object[] { pad });
            }
            else
            {
                // The read fails (null state) or the wrapper is gone, and
                // Step 2 takes the device offline.
                typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(manager, null);
            }
            Assert.False(pad.IsOnline);
            // The swipe travel goes with the click debounce.
            Assert.False(HasState(manager, "ClickPulseStates", pad.InstanceGuid));
            Assert.False(HasState(manager, "SwipePulseStates", pad.InstanceGuid));

            // Back with the pad released, for longer than a release's confirm.
            pad.IsOnline = true;
            Feed(manager, pad, clicked: false);
            System.Threading.Thread.Sleep((int)ClickHapticsEvaluator.ReleaseConfirmMs + 14);
            Feed(manager, pad, clicked: false);

            Assert.Equal(0f, TouchpadPulseService.CurrentLevel(0, pad.InstanceGuid));
        }
        finally
        {
            TouchpadPulseService.Clear();
            manager.Dispose();
            SettingsManager.UserDevices = devices;
            SettingsManager.UserSettings = settings;
            SettingsManager.SlotCreated = created;
        }
    }

    /// <summary>
    /// A joystick that arrives for a row still online under another wrapper
    /// takes the row over with no offline edge (a DualShock 4 whose serial
    /// arrives on its return). The click held under the old wrapper plays no
    /// release click once the new one reads the pad released.
    /// </summary>
    [Fact]
    public void ARowTakenOverWhileOnline_PlaysNoClick_WhenTheNewJoystickReadsItReleased()
    {
        var devices = SettingsManager.UserDevices;
        var settings = SettingsManager.UserSettings;
        var created = SettingsManager.SlotCreated;
        var manager = new InputManager();
        TouchpadPulseService.Clear();
        try
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            manager.TouchpadGestureSettingsProvider = (_, _, _) => new TouchpadGestureSettings
            {
                EnableClickHaptics = true,
                ClickHapticsIntensity = 1f,
                EnableSwipeHaptics = true,
                SwipeHapticsIntensity = 1f,
            };

            var pad = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0CE6,
                IsOnline = true, InputState = new CustomInputState(), CapType = InputDeviceType.Gamepad,
                Device = DispatchProxy.Create<ISdlInputDevice, RecordingDepthTests.NothingBehind>(),
            };
            SettingsManager.UserDevices.Items.Add(pad);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });

            Feed(manager, pad, clicked: true);
            Assert.True(HasState(manager, "ClickPulseStates", pad.InstanceGuid));

            // The arrival hands the online row to a new joystick.
            var arriving = DispatchProxy.Create<ISdlInputDevice, RecordingDepthTests.NothingBehind>();
            manager.ForgetHapticsOfARowTakenOver(pad, arriving);
            Assert.False(HasState(manager, "ClickPulseStates", pad.InstanceGuid));
            Assert.False(HasState(manager, "SwipePulseStates", pad.InstanceGuid));
            pad.Device = arriving;

            Feed(manager, pad, clicked: false);
            System.Threading.Thread.Sleep((int)ClickHapticsEvaluator.ReleaseConfirmMs + 14);
            Feed(manager, pad, clicked: false);

            Assert.Equal(0f, TouchpadPulseService.CurrentLevel(0, pad.InstanceGuid));
        }
        finally
        {
            TouchpadPulseService.Clear();
            manager.Dispose();
            SettingsManager.UserDevices = devices;
            SettingsManager.UserSettings = settings;
            SettingsManager.SlotCreated = created;
        }
    }

    private static bool HasState(InputManager manager, string table, Guid device)
    {
        var states = (System.Collections.IDictionary)typeof(InputManager)
            .GetField(table, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager);
        foreach (var key in states.Keys)
            if (((ValueTuple<int, Guid, int>)key).Item2 == device) return true;
        return false;
    }

    private static void Feed(InputManager manager, UserDevice pad, bool clicked)
    {
        var state = new CustomInputState
        {
            Touchpads = new[] { new TouchpadInputState { Clicked = clicked } },
        };
        typeof(InputManager).GetMethod("UpdateGestureContexts", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(manager, new object[] { pad, state });
    }
}
