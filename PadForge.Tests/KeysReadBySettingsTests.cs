using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>It sets what the app has one of, its settings and its window,
    /// so no other test runs beside it.</summary>
    [CollectionDefinition("RecorderHostStatics", DisableParallelization = true)]
    public sealed class RecorderHostStatics { }

    /// <summary>
    /// The keys that a problem recording writes as themselves while it hides
    /// typed letters and numbers: those that something reads.
    /// </summary>
    [Collection("RecorderHostStatics")]
    public class KeysReadBySettingsTests
    {
        /// <summary>What a setting beside the rows reads stays itself while
        /// typed keys are hidden: a formula's input, the gyro's buttons, both
        /// triggers' activators, a mouse gesture's own input, the audio's
        /// button, a profile shortcut and a plugin's input. A key that such a
        /// setting reads on another device does not.</summary>
        [Theory]
        [InlineData(InputDeviceType.Keyboard, "Button ")]
        [InlineData(InputDeviceType.AnalogKeyboard, "Analog Key ")]
        public void TheKeysThatOtherSettingsRead_CountAsRead(int type, string word)
        {
            var (devices, settings, sets, shortcuts) = (SettingsManager.UserDevices, SettingsManager.UserSettings, (MappingSet[])SettingsManager.SlotMappingSets.Clone(), SettingsManager.GlobalMacros);
            var (engine, main) = (RecorderHost.Engine, RecorderHost.Main);
            try
            {
                Array.Clear(SettingsManager.SlotMappingSets);
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                UserDevice Add(int kind)
                {
                    var device = new UserDevice { InstanceGuid = Guid.NewGuid(), CapType = kind, IsOnline = true };
                    SettingsManager.UserDevices.Items.Add(device);
                    return device;
                }
                var keyboard = Add(type);
                var second = Add(type);
                string on = keyboard.InstanceGuidString, other = second.InstanceGuidString;
                PadSetting On(UserDevice device, int slot = 0)
                {
                    var (setting, pad) = (new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = slot }, new PadSetting());
                    setting.SetPadSetting(pad);
                    SettingsManager.UserSettings.Items.Add(setting);
                    return pad;
                }
                var own = On(keyboard);
                var others = On(second);
                (others.GyroAimEngageButton, others.GyroAimEngageDeviceGuid) = (word + 0x41, on);
                (others.LeftTriggerRouteActivator, others.LeftTriggerRouteActivatorDeviceGuid) = (word + 0x42, on);
                (own.RightTriggerRouteActivator, own.RightTriggerRouteActivatorDeviceGuid) = (word + 0x43, on);
                // With no device named an input is read on every device of its
                // controller, and the keyboard is on the first one only.
                own.GyroAimEngageButton = word + 0x49;
                others.GyroActivation = "Base=Hold,Any," + word + 0x4A + "|" + word + 0x4B;
                others.RightTriggerRouteActivator = word + 0x51;
                var elsewhere = On(second, slot: 1);
                (elsewhere.GyroAimEngageButton, elsewhere.GyroActivation) = (word + 0x56, "Base=Hold,Any," + word + 0x57);
                elsewhere.RightTriggerRouteActivator = word + 0x5A;
                PadForge.Engine.Mouse.MouseGestureSettingsEntry Gesture(int key, string device) => new()
                    { Settings = new PadForge.Engine.Mouse.MouseGestureSettings { CustomEngageButton = word + key, CustomEngageDeviceGuid = device } };
                others.MouseGestureSettings = new[] { Gesture(0x44, on), Gesture(0x52, other), Gesture(0x58, "") };
                elsewhere.MouseGestureSettings = new[] { Gesture(0x4D, "") };

                RecorderHost.Main = new PadForge.ViewModels.MainViewModel();
                var audio = RecorderHost.Main.Pads[0].GetOrCreateDeviceConfig(second.InstanceGuid);
                (audio.AudioMirrorEngageButton, audio.AudioMirrorEngageDeviceGuid) = (word + 0x45, on);
                RecorderHost.Main.Pads[0].GetOrCreateDeviceConfig(keyboard.InstanceGuid).AudioMirrorEngageButton = word + 0x59;
                RecorderHost.Main.Pads[1].GetOrCreateDeviceConfig(second.InstanceGuid).AudioMirrorEngageButton = word + 0x4E;

                using var host = new PluginHost();
                var plugin = new PadForge.Services.Plugins.PluginSettingSet();
                host.Sets.Add(plugin);
                foreach (var (key, device, pressed) in new[] { ("a", keyboard, 0x46), ("b", second, 0x53) })
                {
                    PadForge.Services.Plugins.PluginLines.Answer(plugin, PadForge.Services.Automation.AutomationLine.Parse("setting key=" + key + " kind=input name=Key"));
                    Assert.Null(plugin.Set(null, key, PadForge.Services.Automation.AutomationDevices.IdOf(device.InstanceGuid) + " " + word + pressed));
                }

                var expected = new List<int> { 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x49, 0x4A, 0x4B, 0x51, 0x58, 0x59 };
                if (type == InputDeviceType.Keyboard)
                {
                    // A formula and a shortcut hold a button by its number.
                    var macro = new PadForge.ViewModels.MacroItem { Name = "m" };
                    PadForge.ViewModels.MacroExpressionVariable Variable(UserDevice device, int button)
                        => new() { Source = PadForge.ViewModels.MacroTriggerSource.InputDevice, DeviceGuid = device.InstanceGuid, RawButton = button };
                    macro.TriggerExpressionVariables.Add(Variable(keyboard, 0x47));
                    macro.TriggerExpressionVariables.Add(Variable(second, 0x54));
                    RecorderHost.Engine = new InputManager();
                    RecorderHost.Engine.MacroSnapshots[0] = new[] { macro };
                    // On Any Connected Device a keyboard's key is every
                    // keyboard's.
                    TriggerButtonEntry Entry(int button) => new() { ButtonIndex = button, DeviceInstanceGuid = second.InstanceGuid };
                    SettingsManager.GlobalMacros = new[]
                    {
                        new GlobalMacroData { TriggerEntries = new[] { Entry(0x48) } },
                        new GlobalMacroData { TriggerDeviceGuid = second.InstanceGuid, TriggerEntries = new[] { Entry(0x55) } },
                        new GlobalMacroData { TriggerEntries = new[] { new TriggerButtonEntry { IsAxis = true, ButtonIndex = 0x56, DeviceInstanceGuid = keyboard.InstanceGuid } } },
                    };
                    expected.InsertRange(6, new[] { 0x47, 0x48 });
                }
                var read = host.KeysRead(keyboard);
                Assert.Equal(expected, Enumerable.Range(0, read.Length * 64).Where(key => (read[key >> 6] & (1UL << (key & 63))) != 0));
            }
            finally
            {
                (SettingsManager.UserDevices, SettingsManager.UserSettings, SettingsManager.GlobalMacros) = (devices, settings, shortcuts);
                (RecorderHost.Engine, RecorderHost.Main) = (engine, main);
                Array.Copy(sets, SettingsManager.SlotMappingSets, sets.Length);
            }
        }

        /// <summary>The app's own host with plugins of the test's.</summary>
        private sealed class PluginHost : RecorderHost, IDisposable
        {
            internal readonly List<PadForge.Services.Plugins.PluginSettingSet> Sets = new();
            internal override IEnumerable<PadForge.Services.Plugins.PluginSettingSet> PluginSettings() => Sets;
            public void Dispose() { }
        }
    }
}
