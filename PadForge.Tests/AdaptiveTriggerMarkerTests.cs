using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The marker on the graphs of the Adaptive Triggers card is how far the
/// device's own trigger is pulled. It was read from the Left and Right Trigger
/// rows, which only an Xbox or PlayStation controller has, so it stood still
/// on every other type. Under Force Raw Joystick Mode the triggers are axes 4
/// and 5, and it stood still there too.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class AdaptiveTriggerMarkerTests : IDisposable
{
    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;

    public AdaptiveTriggerMarkerTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
    }

    public void Dispose()
    {
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        SettingsManager.SlotMappingSets = _sets;
    }

    [Theory]
    [InlineData(VirtualControllerType.Xbox)]
    [InlineData(VirtualControllerType.Nintendo)]
    [InlineData(VirtualControllerType.Extended)]
    [InlineData(VirtualControllerType.Extended, true)]
    [InlineData(VirtualControllerType.KeyboardMouse)]
    [InlineData(VirtualControllerType.Midi)]
    [InlineData(VirtualControllerType.Vr)]
    public void TheMarkerFollowsTheDevicesTrigger(VirtualControllerType type, bool raw = false)
    {
        int left = raw ? 4 : 2;
        var state = new CustomInputState();
        Array.Fill(state.Axis, 32768);
        Array.Fill(state.Povs, -1);
        (state.Axis[left], state.Axis[5]) = (65535, 13107);
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), IsOnline = true, InputState = state, CapType = InputDeviceType.Gamepad, ForceRawJoystickMode = raw,
        };
        SettingsManager.UserDevices.Items.Add(device);
        var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 };
        setting.SetPadSetting(new PadSetting());
        SettingsManager.UserSettings.Items.Add(setting);
        SettingsManager.SlotMappingSets[0] = new MappingSet
        {
            Rows = type != VirtualControllerType.Xbox ? new List<MappingRow>() : new List<MappingRow>
            {
                Row("LeftTrigger", "Axis 2"), Row("RightTrigger", "Axis 5"),
            },
        };
        MappingRow Row(string target, string descriptor) => new()
        {
            Target = target, LayerMask = "Base",
            Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = device.InstanceGuidString, Descriptor = descriptor } },
        };
        var vm = new MainViewModel();
        var service = new InputService(vm) { SettingsService = new SettingsService(vm), IsPadPageVisible = true };
        var pad = vm.Pads[0];
        pad.OutputType = type;
        pad.SelectedMappedDevice = new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid };
        using var manager = new InputManager();
        manager.SlotControllerTypes[0] = type;
        manager.SlotRawHidSurface[0] = StickEngine.IsRaw(type);
        typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, manager);
        var pass = typeof(InputService).GetMethod("UpdatePadMirrors", BindingFlags.Instance | BindingFlags.NonPublic)!;

        pass.Invoke(service, null);
        Assert.Equal(1.0, pad.DeviceLeftTrigger, 3);
        Assert.Equal(0.2, pad.DeviceRightTrigger, 3);

        (state.Axis[left], state.Axis[5]) = (0, 0);
        pass.Invoke(service, null);
        Assert.Equal((0.0, 0.0), (pad.DeviceLeftTrigger, pad.DeviceRightTrigger));

        // The device drops off in the middle of a pull.
        (state.Axis[left], state.Axis[5]) = (65535, 65535);
        pass.Invoke(service, null);
        Assert.Equal((1.0, 1.0), (pad.DeviceLeftTrigger, pad.DeviceRightTrigger));
        device.InputState = null;
        pass.Invoke(service, null);
        Assert.Equal((0.0, 0.0), (pad.DeviceLeftTrigger, pad.DeviceRightTrigger));
    }
}
