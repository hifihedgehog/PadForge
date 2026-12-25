using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// With every controller turned off the engine idles and evaluates no macro,
/// so Turn Virtual Controllers On or Off could turn them off and never on
/// again. The engine goes on while an enabled macro can turn one on, and
/// idles as before without one.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class TurnedOffControllersIdleTests : IDisposable
{
    private const int Slot = 3;
    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();

    public void Dispose()
    {
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        for (int i = 0; i < _created.Length; i++)
        {
            SettingsManager.SlotCreated[i] = _created[i];
            SettingsManager.SlotEnabled[i] = _enabled[i];
        }
    }

    [Theory]
    [InlineData(SwitchProfileMode.ToggleVCsDisabled, true, true, false)]
    [InlineData(SwitchProfileMode.Next, true, true, false)]
    // Controls: nothing that can turn a controller on, or no pad to press.
    [InlineData(SwitchProfileMode.ToggleVCsDisabled, false, true, true)]
    [InlineData(SwitchProfileMode.ToggleWindow, true, true, true)]
    [InlineData(SwitchProfileMode.ToggleVCsDisabled, true, false, true)]
    public void TheEngineIdles_UnlessAMacroCanTurnAControllerOn(SwitchProfileMode step, bool macroOn, bool padOnline, bool idles)
    {
        var pad = Guid.NewGuid();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = pad, IsOnline = padOnline });
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad, MapTo = Slot });
        for (int i = 0; i < _created.Length; i++) SettingsManager.SlotCreated[i] = i == Slot;
        SettingsManager.SlotEnabled[Slot] = false;

        var im = new InputManager();
        var macro = new MacroItem { IsEnabled = macroOn, PadIndex = Slot };
        macro.Actions.Add(new MacroAction { Type = MacroActionType.ProfileShortcut, ProfileShortcutMode = step });
        im.MacroSnapshots[Slot] = [macro];

        // The idle rule reads the manager and the shared settings alone. The
        // NFC latch is kept at its value, so no reader is opened.
        var service = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
        void Set(string field, object value) => typeof(InputService)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, value);
        Set("_inputManager", im);
        Set("_switchNfcArmed", NfcTagRegistry.RegistrationCaptureActive);
        var tick = typeof(InputService).GetMethod("UpdateIdleState", BindingFlags.Instance | BindingFlags.NonPublic);
        tick.Invoke(service, null);
        Assert.Equal(idles, im.IsIdle);

        // The controller on again: as always, a pad that is there keeps the
        // engine going.
        SettingsManager.SlotEnabled[Slot] = true;
        tick.Invoke(service, null);
        Assert.Equal(!padOnline, im.IsIdle);
    }

    /// <summary>Of a controller that is turned off only the macros run that
    /// can turn one on again, whatever else keeps the engine going. One cut
    /// off in the middle of its run starts anew when its controller is on
    /// again, and one that was read all along goes on.</summary>
    [Fact]
    public void ATurnedOffControllersMacros_RestUntilItIsOnAgain()
    {
        var vm = new MainViewModel();
        MacroItem Add(MacroAction step)
        {
            var macro = new MacroItem { PadIndex = Slot };
            macro.Actions.Add(step);
            vm.Pads[Slot].Macros.Add(macro);
            return macro;
        }
        var types = Add(new MacroAction { Type = MacroActionType.ToggleKey });
        var turnsOn = Add(new MacroAction { Type = MacroActionType.ProfileShortcut, ProfileShortcutMode = SwitchProfileMode.ToggleVCsDisabled });

        var im = new InputManager();
        var service = new InputService(vm);
        typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, im);
        var sync = typeof(InputService).GetMethod("SyncMacroSnapshots", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            SettingsManager.SlotEnabled[Slot] = true;
            sync.Invoke(service, null);
            Assert.Equal(new[] { types, turnsOn }, im.MacroSnapshots[Slot]);

            foreach (var macro in new[] { types, turnsOn })
            {
                macro.IsExecuting = true;
                macro.CurrentActionIndex = 1;
                macro.WasTriggerActive = true;
            }
            types.Actions[0].KeyToggleLatched = true;
            SettingsManager.SlotEnabled[Slot] = false;
            sync.Invoke(service, null);
            Assert.Equal(new[] { turnsOn }, im.MacroSnapshots[Slot]);
            var kept = im.MacroSnapshots[Slot];
            sync.Invoke(service, null);
            Assert.Same(kept, im.MacroSnapshots[Slot]);

            SettingsManager.SlotEnabled[Slot] = true;
            sync.Invoke(service, null);
            Assert.Equal(new[] { types, turnsOn }, im.MacroSnapshots[Slot]);
            Assert.False(types.IsExecuting);
            Assert.Equal(0, types.CurrentActionIndex);
            Assert.False(types.WasTriggerActive);
            Assert.False(types.Actions[0].KeyToggleLatched);
            Assert.True(turnsOn.IsExecuting);
        }
        finally
        {
            typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, null);
        }
    }
}
