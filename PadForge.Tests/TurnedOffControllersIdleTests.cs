using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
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

    /// <summary>What a macro holds until something ends it goes when its
    /// controller is turned off, whose macros rest and never come to that
    /// end: a rumble held until its stop, the pointer fixed in place or kept
    /// inside a region, a trigger effect and key colors, also those that only a
    /// step ends, the gyro turned on, and a light bar color held until the
    /// clear. A macro that can turn a controller on again goes on and keeps
    /// what it holds.</summary>
    [Theory]
    [InlineData(false, false, MacroTriggerEffectHold.UntilRelease, MacroKeyColorHold.UntilRelease)]
    [InlineData(false, true, MacroTriggerEffectHold.UntilRelease, MacroKeyColorHold.UntilRelease)]
    [InlineData(true, false, MacroTriggerEffectHold.UntilRelease, MacroKeyColorHold.UntilRelease)]
    [InlineData(true, true, MacroTriggerEffectHold.UntilRelease, MacroKeyColorHold.UntilRelease)]
    [InlineData(false, false, MacroTriggerEffectHold.UntilStopped, MacroKeyColorHold.UntilCleared)]
    [InlineData(false, true, MacroTriggerEffectHold.UntilStopped, MacroKeyColorHold.UntilCleared)]
    [InlineData(true, false, MacroTriggerEffectHold.UntilStopped, MacroKeyColorHold.UntilCleared)]
    [InlineData(true, true, MacroTriggerEffectHold.UntilStopped, MacroKeyColorHold.UntilCleared)]
    public void WhatAMacroHolds_GoesWithItsControllerTurnedOff(bool idle, bool numbered, MacroTriggerEffectHold effect, MacroKeyColorHold colors)
    {
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        var cursor = SourceCoercion.MouseCursorProvider;
        var point = SourceCoercion.MouseCursorPointProvider;
        try
        {
            Assert.Equal("", Held(turnsOn: false));
            Assert.Equal(Everything, Held(turnsOn: true));
        }
        finally
        {
            SourceCoercion.MouseCursorProvider = cursor;
            SourceCoercion.MouseCursorPointProvider = point;
        }

        string Held(bool turnsOn)
        {
            var macro = new MacroItem
            {
                PadIndex = Slot, TriggerMode = MacroTriggerMode.OnPress, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
                ButtonStyle = numbered ? MacroButtonStyle.Numbered : MacroButtonStyle.Xbox360,
            };
            if (numbered) macro.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
            else macro.TriggerButtons = Gamepad.A;
            foreach (var step in new[]
            {
                new MacroAction { Type = MacroActionType.Rumble, RumbleHoldMode = MacroRumbleHoldMode.Sticky, RumbleStrengthLeft = 50, RumbleStrengthRight = 50 },
                new MacroAction { Type = MacroActionType.RumbleTrigger, RumbleHoldMode = MacroRumbleHoldMode.Sticky, RumbleStrengthLeft = 50, RumbleStrengthRight = 50 },
                new MacroAction { Type = MacroActionType.MouseFixPosition },
                new MacroAction { Type = MacroActionType.MouseLimitRegion, LatchDirection = MacroLatchDirection.On },
                new MacroAction { Type = MacroActionType.TriggerEffect, TriggerEffectMode = TriggerEffectCatalog.ResistanceMode, TriggerEffectHold = effect },
                new MacroAction { Type = MacroActionType.SetKeyColors, KeyColorTargets = "k1E", KeyColorStyle = MacroKeyColorStyle.Steady, KeyColorHold = colors },
                new MacroAction { Type = MacroActionType.SetGyroEngaged, SetGyroEngagedMode = MacroSetGyroEngagedMode.On },
                new MacroAction { Type = MacroActionType.LightbarColor, LightbarHoldMode = MacroLightbarHoldMode.Sticky, LightbarR = 200 },
                new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 },
            }) macro.Actions.Add(step);
            if (turnsOn) macro.Actions.Add(new MacroAction { Type = MacroActionType.ProfileShortcut, ProfileShortcutMode = SwitchProfileMode.ToggleVCsDisabled });

            var vm = new MainViewModel();
            vm.Pads[Slot].Macros.Add(macro);
            var im = new InputManager();
            im.CombinedOutputStates[Slot].Buttons = Gamepad.A;
            im.CombinedRawHidStates[Slot] = RawHidState.Create(8, 32, 1);
            im.CombinedRawHidStates[Slot].Buttons[0] = 1;
            im.SlotRawHidSurface[Slot] = numbered;
            var light = im._deviceSlotConfigs[Slot] = new DeviceSlotConfig();
            using var pointer = new CursorControlService();
            var service = new InputService(vm);
            var manager = typeof(InputService).GetField("_inputManager", inside);
            manager.SetValue(service, im);
            void Sync() => typeof(InputService).GetMethod("SyncMacroSnapshots", inside).Invoke(service, null);
            void Pass() => typeof(InputManager).GetMethod("EvaluateMacros", inside).Invoke(im, null);
            bool Pointer(string flag) => (bool)typeof(CursorControlService).GetField(flag, inside).GetValue(pointer);
            string Now() => string.Join(", ", new[]
            {
                im.MacroRumbleOverrides[Slot].IsActive ? "rumble" : null,
                im.MacroTriggerRumbleOverrides[Slot].IsActive ? "trigger rumble" : null,
                Pointer("_isPinned") ? "pin" : null,
                Pointer("_isClamped") ? "region" : null,
                im.MacroTriggerEffects[Slot].Any ? "effect" : null,
                im.MacroKeyColors[Slot].Any ? "colors" : null,
                im.GyroEngagedFromMacro[Slot] ? "gyro" : null,
                light.HasActiveMacroLightbarOverride ? "light" : null,
            }.Where(held => held != null));
            try
            {
                SettingsManager.SlotEnabled[Slot] = true;
                Sync();
                for (int pass = 0; pass < 12; pass++) Pass();
                Assert.Equal(Everything, Now());

                SettingsManager.SlotEnabled[Slot] = false;
                Sync();
                if (idle) im.EvaluateConnectionMacros();
                else Pass();
                return Now();
            }
            finally { manager.SetValue(service, null); }
        }
    }

    private const string Everything = "rumble, trigger rumble, pin, region, effect, colors, gyro, light";
}
