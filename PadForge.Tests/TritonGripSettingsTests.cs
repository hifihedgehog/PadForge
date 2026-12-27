using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// What a user sets for the grips of a 2026 Steam Controller: from the page to
/// the file and back, what a file from before 7.1.0 means, and the switch that
/// starts on for this pad and off for every other.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class TritonGripSettingsTests : IDisposable
{
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;

    public TritonGripSettingsTests() => SettingsManager.UserDevices = new DeviceCollection();

    public void Dispose() => SettingsManager.UserDevices = _devices;

    private static DeviceSlotConfig FromFile(string attributes)
    {
        using var file = new StringReader($"<DeviceSlotConfigData {attributes} />");
        var data = (DeviceSlotConfigData)new XmlSerializer(typeof(DeviceSlotConfigData)).Deserialize(file)!;
        var config = new DeviceSlotConfig();
        SettingsService.ApplyDeviceSlotConfigData(config, data);
        return config;
    }

    private static string ToFile(DeviceSlotConfig config)
    {
        using var file = new StringWriter();
        new XmlSerializer(typeof(DeviceSlotConfigData)).Serialize(file, SettingsService.BuildDeviceSlotConfigData(config, 0, Guid.NewGuid()));
        return file.ToString();
    }

    private static (bool Off, int Top, bool Steady, int Triggers) GripsOf(DeviceSlotConfig c)
        => (c.AudioPersonaHapticsOff, c.AudioHapticsTopHz, c.SteadyGripRumble, c.GripTriggerStrength);

    [Fact]
    public void WhatAUserSets_ComesBackFromTheFile()
    {
        var set = new DeviceSlotConfig
        {
            AudioPersonaHapticsOff = true, AudioHapticsTopHz = 480, SteadyGripRumble = false, GripTriggerStrength = 85,
        };
        using var file = new StringReader(ToFile(set));
        var back = new DeviceSlotConfig();
        SettingsService.ApplyDeviceSlotConfigData(back,
            (DeviceSlotConfigData)new XmlSerializer(typeof(DeviceSlotConfigData)).Deserialize(file)!);
        Assert.Equal((true, 480, false, 85), GripsOf(back));
    }

    /// <summary>Each of the four counts as something set, so a device with
    /// nothing else is saved, copied and pasted. A pad nobody touched does
    /// not.</summary>
    [Fact]
    public void EachSetting_CountsAsOne()
    {
        var untouched = new DeviceSlotConfig();
        Assert.False(SettingsService.IsDeviceConfigConfigured(untouched));
        Assert.False(SettingsService.IsDeviceSlotConfigDataConfigured(SettingsService.BuildDeviceSlotConfigData(untouched, 0, Guid.Empty)));
        // An entry from before 7.1.0 has none of them.
        Assert.False(SettingsService.IsDeviceSlotConfigDataConfigured(new DeviceSlotConfigData()));

        foreach (var set in new Action<DeviceSlotConfig>[]
        {
            c => c.AudioPersonaHapticsOff = true, c => c.AudioHapticsTopHz = 480,
            c => c.SteadyGripRumble = false, c => c.GripTriggerStrength = 0,
        })
        {
            var config = new DeviceSlotConfig();
            set(config);
            Assert.True(SettingsService.IsDeviceConfigConfigured(config), GripsOf(config).ToString());
            Assert.True(SettingsService.IsDeviceSlotConfigDataConfigured(
                SettingsService.BuildDeviceSlotConfigData(config, 0, Guid.Empty)), GripsOf(config).ToString());
        }
    }

    /// <summary>7.0.0 had one cutoff for the haptics and the sounds, 250 Hz
    /// unless the user moved it. One the user chose while the haptics were on
    /// holds for both. In every other case the haptics play whole, and the
    /// sounds keep theirs.</summary>
    [Theory]
    [InlineData(true, 120, 120)]
    [InlineData(true, 999, 999)]
    [InlineData(true, 250, TritonGripSettings.WholeHz)]
    [InlineData(true, 1000, TritonGripSettings.WholeHz)]
    [InlineData(false, 120, TritonGripSettings.WholeHz)]
    public void AFileFromBefore_KeepsTheCutoffTheUserChoseForTheHaptics(bool on, int cutoff, int top)
    {
        var config = FromFile($"AudioPersonaHapticsEnabled=\"{(on ? "true" : "false")}\" AudioTritonLowPassHz=\"{cutoff}\"");
        Assert.Equal((false, top, true, 50), GripsOf(config));
        Assert.Equal(cutoff, config.AudioTritonLowPassHz);
        // The next save says it outright, and a change to the sounds' cutoff
        // moves the haptics' no more.
        Assert.Contains($"AudioHapticsTopHz=\"{top}\"", ToFile(config));
        config.AudioTritonLowPassHz = 60;
        Assert.Equal(top, config.AudioHapticsTopHz);
    }

    /// <summary>The switch on the page: on for a 2026 Steam Controller until
    /// it is turned off there, off for any other pad until it is turned on.
    /// Each choice stands by itself, so settings copied from one kind of pad
    /// to the other leave its switch alone.</summary>
    [Theory]
    [InlineData(0x1302)]
    [InlineData(0x1303)]
    [InlineData(0x1304)]
    [InlineData(0x1305)]
    [InlineData(0x1106)]                                        // the first Steam Controller over Bluetooth
    public void TheSwitch_StartsOnForThisPadAlone(int product)
    {
        bool starts = product != 0x1106;
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), VendorId = 0x28DE, ProdId = (ushort)product, CapType = InputDeviceType.Gamepad,
            DevicePath = $@"\\?\hid#vid_28de&pid_{product:x4}#test",
        };
        SettingsManager.UserDevices.Items.Add(device);
        var page = new PadViewModel(0) { SelectedMappedDevice = new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid } };
        page.DeviceConfig = new DeviceSlotConfig();
        Assert.Equal(starts, page.SelectedDevicePlaysHaptics);
        Assert.Equal(starts, page.SelectedDeviceHasSampledGrips);

        var told = new List<string>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        page.SelectedDevicePlaysHaptics = !starts;
        Assert.Equal(!starts, page.SelectedDevicePlaysHaptics);
        // The rows under the switch follow it.
        Assert.Contains(nameof(PadViewModel.SelectedDevicePlaysHaptics), told);
        // The other kind of pad starts its own way with these settings too.
        Assert.Equal(!starts, page.DeviceConfig.PlaysPersonaHaptics(byDefault: !starts));

        page.ResetPersonaHapticsCommand.Execute(null);
        Assert.Equal(starts, page.SelectedDevicePlaysHaptics);
        Assert.False(SettingsService.IsDeviceConfigConfigured(page.DeviceConfig));
    }

    /// <summary>A linked PC's pad gets tones from here, so nothing that is set
    /// for sampled grips shows for it, and the high-tone filter does.</summary>
    [Fact]
    public void ALinkedPcsPad_HasNoSampledGripsHere()
    {
        var device = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), VendorId = 0x28DE, ProdId = 0x1302, CapType = InputDeviceType.Gamepad,
            DevicePath = "peer://grips-" + Guid.NewGuid(),
        };
        SettingsManager.UserDevices.Items.Add(device);
        var page = new PadViewModel(0) { SelectedMappedDevice = new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid } };
        Assert.False(page.SelectedDeviceHasSampledGrips);
        Assert.True(page.SelectedDevicePlaysHaptics);
        Assert.True(page.SelectedDeviceHasToneFilter);
        device.DevicePath = @"\\?\hid#vid_28de&pid_1302#test";
        Assert.True(page.SelectedDeviceHasSampledGrips);
        Assert.False(page.SelectedDeviceHasToneFilter);
    }

    /// <summary>Each card's Reset All takes its rows for this pad
    /// along.</summary>
    [Fact]
    public void EachCardsReset_TakesItsRowsAlong()
    {
        var page = new PadViewModel(0);
        page.DeviceConfig = new DeviceSlotConfig { SteadyGripRumble = false, GripTriggerStrength = 85 };
        page.ResetForceAllCommand.Execute(null);
        Assert.Equal((false, TritonGripSettings.WholeHz, true, 85), GripsOf(page.DeviceConfig));
        page.DeviceConfig.ResetAdaptiveTriggersCommand.Execute(null);
        Assert.Equal((false, TritonGripSettings.WholeHz, true, 50), GripsOf(page.DeviceConfig));
    }

    /// <summary>SDL's gamepad layout has the triggers at axes 2 and 5. Read
    /// raw, the pad keeps the order its SDL driver sends, 4 and 5.</summary>
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void TheTriggers_AreFoundMappedAndRaw(bool raw, int left)
        => Assert.Equal((left, 5), InputManager.TriggerAxes(new UserDevice { CapType = InputDeviceType.Gamepad, ForceRawJoystickMode = raw }));
}
