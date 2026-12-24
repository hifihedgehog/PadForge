using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Data;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>One entry in the macro action-type picker: the enum
    /// value, its localized label, the localized category header the
    /// grouped dropdown renders, and the optional tooltip.</summary>
    public sealed class MacroTypeChoice
    {
        public MacroActionType Type { get; init; }
        public string Label { get; init; }
        public string Category { get; init; }
        public string Tooltip { get; init; }
        // Equal by Type: a box finds its pick in a list made again (for a new language, or on a read)
        // by Equals, and an item equal only to itself made the box write null and drop the pick.
        public override bool Equals(object obj) => obj is MacroTypeChoice o && o.Type.Equals(Type);
        public override int GetHashCode() => Type.GetHashCode();
    }

    /// <summary>
    /// The macro action-type catalog: every <see cref="MacroActionType"/>
    /// exactly once, grouped into the categories the editor's type picker
    /// renders with headers (the mapping table's cross-device input
    /// picker arrangement, applied to action types). The picker used to
    /// be fifty-six flat entries in enum-history order; the catalog
    /// orders them by what they act on. A census test pins that every
    /// enum member appears exactly once, so a future action type cannot
    /// ship without choosing its shelf.
    /// </summary>
    public static class MacroTypeCatalog
    {
        // ONE list instance for the catalog's lifetime: the labels and
        // category headers are localized strings captured at build, so a
        // live language switch refills this same instance in place (the
        // MacroAction.VirtualKeyValues / Strings.CultureChanged pattern)
        // and the grouped view over it refreshes. A fresh list per
        // culture would strand the x:Static-bound view on the old one,
        // the exact bug the Menus tab shipped (owner report 2026-07-16).
        private static readonly List<MacroTypeChoice> _choices = new(56);
        private static bool _built;
        private static ICollectionView _view;

        static MacroTypeCatalog()
        {
            // Static handler: held strongly by the weak event, which is
            // right for a process-lifetime catalog.
            Strings.CultureChanged += OnCultureChanged;
        }

        /// <summary>The flat catalog in display order (categories in
        /// presentation order, items in their in-category order).</summary>
        public static IReadOnlyList<MacroTypeChoice> Choices
        {
            get
            {
                if (!_built) Fill();
                return _choices;
            }
        }

        /// <summary>The grouped view the XAML picker binds to. Grouped on
        /// <see cref="MacroTypeChoice.Category"/>, the AvailableInputsView
        /// arrangement. Created on first XAML access (the UI thread).</summary>
        public static ICollectionView View
        {
            get
            {
                if (_view == null)
                {
                    var v = new ListCollectionView((System.Collections.IList)Choices);
                    v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MacroTypeChoice.Category)));
                    _view = v;
                }
                return _view;
            }
        }

        /// <summary>Rebuilds the catalog in the new culture. A never-
        /// built catalog stays unbuilt (the first read builds it in the
        /// culture current then). The view's Refresh re-reads the
        /// grouping so the headers re-letter too.</summary>
        private static void OnCultureChanged()
        {
            if (!_built) return;
            Fill();
            _view?.Refresh();
        }

        private static void Fill()
        {
            _choices.Clear();
            Build(_choices);
            _built = true;
        }

        private static void Build(List<MacroTypeChoice> list)
        {
            var S = Strings.Instance;
            void Add(MacroActionType type, string label, string category, string tooltip)
                => list.Add(new MacroTypeChoice { Type = type, Label = label, Category = category, Tooltip = tooltip });

            {
                Add(MacroActionType.ButtonPress, S.Macro_ButtonPress, S.Macro_Cat_VcButtons, null);
                Add(MacroActionType.ButtonRelease, S.Macro_ButtonRelease, S.Macro_Cat_VcButtons, null);
                Add(MacroActionType.ToggleVcButton, S.MacroAction_Type_ToggleVcButton, S.Macro_Cat_VcButtons, S.MacroAction_ToggleVcButton_Tooltip);
                Add(MacroActionType.RepeatVcButtonWhileHeld, S.MacroAction_Type_RepeatVcButtonWhileHeld, S.Macro_Cat_VcButtons, S.MacroAction_RepeatVcButtonWhileHeld_Tooltip);
                Add(MacroActionType.AxisSet, S.Macro_SetAxis, S.Macro_Cat_VcAxes, null);
                Add(MacroActionType.AxisHold, S.MacroAction_Type_AxisHold, S.Macro_Cat_VcAxes, S.MacroAction_AxisHold_Tooltip);
                Add(MacroActionType.AxisAdd, S.MacroAction_Type_AxisAdd, S.Macro_Cat_VcAxes, S.MacroAction_AxisAdd_Tooltip);
                Add(MacroActionType.AxisScale, S.MacroAction_Type_AxisScale, S.Macro_Cat_VcAxes, S.MacroAction_AxisScale_Tooltip);
                Add(MacroActionType.AxisSetLatched, S.MacroAction_Type_AxisSetLatched, S.Macro_Cat_VcAxes, S.MacroAction_AxisSetLatched_Tooltip);
                Add(MacroActionType.AxisLatchRelease, S.MacroAction_Type_AxisLatchRelease, S.Macro_Cat_VcAxes, S.MacroAction_AxisLatchRelease_Tooltip);
                Add(MacroActionType.ToggleVcAxis, S.MacroAction_Type_ToggleVcAxis, S.Macro_Cat_VcAxes, S.MacroAction_ToggleVcAxis_Tooltip);
                Add(MacroActionType.RepeatVcAxisWhileHeld, S.MacroAction_Type_RepeatVcAxisWhileHeld, S.Macro_Cat_VcAxes, S.MacroAction_RepeatVcAxisWhileHeld_Tooltip);
                Add(MacroActionType.ToggleWheel, S.MacroAction_Type_ToggleWheel, S.Macro_Cat_VcAxes, S.MacroAction_ToggleWheel_Tooltip);
                Add(MacroActionType.KeyPress, S.Macro_KeyPress, S.Macro_Cat_Keyboard, null);
                Add(MacroActionType.KeyRelease, S.Macro_KeyRelease, S.Macro_Cat_Keyboard, null);
                Add(MacroActionType.ToggleKey, S.MacroAction_Type_ToggleKey, S.Macro_Cat_Keyboard, S.MacroAction_ToggleKey_Tooltip);
                Add(MacroActionType.RepeatKeyWhileHeld, S.MacroAction_Type_RepeatKeyWhileHeld, S.Macro_Cat_Keyboard, S.MacroAction_RepeatKeyWhileHeld_Tooltip);
                Add(MacroActionType.TextBlock, S.MacroAction_Type_TextBlock, S.Macro_Cat_Keyboard, S.MacroAction_TextBlock_Tooltip);
                Add(MacroActionType.MouseMove, S.Macro_MouseMove, S.Macro_Cat_Mouse, null);
                Add(MacroActionType.MouseButtonPress, S.Macro_MouseButtonPress, S.Macro_Cat_Mouse, null);
                Add(MacroActionType.MouseButtonRelease, S.Macro_MouseButtonRelease, S.Macro_Cat_Mouse, null);
                Add(MacroActionType.ToggleMouseButton, S.MacroAction_Type_ToggleMouseButton, S.Macro_Cat_Mouse, S.MacroAction_ToggleMouseButton_Tooltip);
                Add(MacroActionType.MouseScroll, S.Macro_MouseScroll, S.Macro_Cat_Mouse, null);
                Add(MacroActionType.MouseWheelTap, S.MacroAction_Type_MouseWheelTap, S.Macro_Cat_Mouse, S.MacroAction_MouseWheelTap_Tooltip);
                Add(MacroActionType.MouseNudge, S.MacroAction_Type_MouseNudge, S.Macro_Cat_Mouse, S.MacroAction_MouseNudge_Tooltip);
                Add(MacroActionType.MouseRecenter, S.MacroAction_Type_MouseRecenter, S.Macro_Cat_Mouse, S.MacroAction_MouseRecenter_Tooltip);
                Add(MacroActionType.MouseFixPosition, S.MacroAction_Type_MouseFixPosition, S.Macro_Cat_Mouse, S.MacroAction_MouseFixPosition_Tooltip);
                Add(MacroActionType.MouseLimitRegion, S.MacroAction_Type_MouseLimitRegion, S.Macro_Cat_Mouse, S.MacroAction_MouseLimitRegion_Tooltip);
                Add(MacroActionType.MoveMouseToScreenPosition, S.MacroAction_Type_MoveMouseToScreenPosition, S.Macro_Cat_Mouse, S.MacroAction_MoveMouseToScreenPosition_Tooltip);
                Add(MacroActionType.CenterMouseSteering, S.MacroAction_Type_CenterMouseSteering, S.Macro_Cat_Mouse, S.MacroAction_CenterMouseSteering_Tooltip);
                Add(MacroActionType.Delay, S.Macro_Delay, S.Macro_Cat_Flow, null);
                Add(MacroActionType.ComboBreak, S.MacroAction_Type_ComboBreak, S.Macro_Cat_Flow, S.MacroAction_ComboBreak_Tooltip);
                Add(MacroActionType.CycleTapList, S.MacroAction_Type_CycleTapList, S.Macro_Cat_Flow, S.MacroAction_CycleTapList_Tooltip);
                Add(MacroActionType.Rumble, S.MacroAction_Type_Rumble, S.Macro_Cat_Rumble, S.MacroAction_Rumble_Tooltip);
                Add(MacroActionType.RumbleStop, S.MacroAction_Type_RumbleStop, S.Macro_Cat_Rumble, S.MacroAction_RumbleStop_Tooltip);
                Add(MacroActionType.RumbleTrigger, S.MacroAction_Type_RumbleTrigger, S.Macro_Cat_Rumble, S.MacroAction_RumbleTrigger_Tooltip);
                Add(MacroActionType.RumbleTriggerStop, S.MacroAction_Type_RumbleTriggerStop, S.Macro_Cat_Rumble, S.MacroAction_RumbleTriggerStop_Tooltip);
                Add(MacroActionType.TriggerEffect, S.MacroAction_Type_TriggerEffect, S.Macro_Cat_Rumble, S.MacroAction_TriggerEffect_Tooltip);
                Add(MacroActionType.TriggerEffectStop, S.MacroAction_Type_TriggerEffectStop, S.Macro_Cat_Rumble, S.MacroAction_TriggerEffectStop_Tooltip);
                Add(MacroActionType.LightbarColor, S.MacroAction_Type_LightbarColor, S.Macro_Cat_Leds, S.MacroAction_LightbarColor_Tooltip);
                Add(MacroActionType.LightbarColorClear, S.MacroAction_Type_LightbarColorClear, S.Macro_Cat_Leds, S.MacroAction_LightbarColorClear_Tooltip);
                Add(MacroActionType.LightbarModeSet, S.MacroAction_Type_LightbarModeSet, S.Macro_Cat_Leds, S.MacroAction_LightbarModeSet_Tooltip);
                Add(MacroActionType.LightbarModeCycle, S.MacroAction_Type_LightbarModeCycle, S.Macro_Cat_Leds, S.MacroAction_LightbarModeCycle_Tooltip);
                Add(MacroActionType.GuideLedBrightness, S.MacroAction_Type_GuideLedBrightness, S.Macro_Cat_Leds, S.MacroAction_GuideLedBrightness_Tooltip);
                Add(MacroActionType.SetChromaColor, S.MacroAction_Type_SetChromaColor, S.Macro_Cat_Leds, S.MacroAction_SetChromaColor_Tooltip);
                Add(MacroActionType.SetKeyColors, S.MacroAction_Type_SetKeyColors, S.Macro_Cat_Leds, S.MacroAction_SetKeyColors_Tooltip);
                Add(MacroActionType.ClearKeyColors, S.MacroAction_Type_ClearKeyColors, S.Macro_Cat_Leds, S.MacroAction_ClearKeyColors_Tooltip);
                Add(MacroActionType.ShowDreamcastScreen, S.MacroAction_Type_ShowDreamcastScreen, S.Macro_Cat_Leds, S.MacroAction_ShowDreamcastScreen_Tooltip);
                Add(MacroActionType.ShowKeyboardScreen, S.MacroAction_Type_ShowKeyboardScreen, S.Macro_Cat_Leds, S.MacroAction_ShowKeyboardScreen_Tooltip);
                Add(MacroActionType.KeyboardScreenMode, S.MacroAction_Type_KeyboardScreenMode, S.Macro_Cat_Leds, S.MacroAction_KeyboardScreenMode_Tooltip);
                Add(MacroActionType.Stopwatch, S.MacroAction_Type_Stopwatch, S.Macro_Cat_Leds, S.MacroAction_Stopwatch_Tooltip);
                Add(MacroActionType.PanKeyboardScreen, S.MacroAction_Type_PanKeyboardScreen, S.Macro_Cat_Leds, S.MacroAction_PanKeyboardScreen_Tooltip);
                Add(MacroActionType.PlaySound, S.MacroAction_Type_PlaySound, S.Macro_Cat_Sound, S.MacroAction_PlaySound_Tooltip);
                Add(MacroActionType.SoundStop, S.MacroAction_Type_SoundStop, S.Macro_Cat_Sound, S.MacroAction_SoundStop_Tooltip);
                Add(MacroActionType.SystemVolume, S.Macro_SystemVolume, S.Macro_Cat_Sound, null);
                Add(MacroActionType.AppVolume, S.Macro_AppVolume, S.Macro_Cat_Sound, null);
                Add(MacroActionType.HeadphoneVolumeUp, S.MacroAction_Type_HeadphoneVolumeUp, S.Macro_Cat_Sound, S.MacroAction_HeadphoneVolumeUp_Tooltip);
                Add(MacroActionType.HeadphoneVolumeDown, S.MacroAction_Type_HeadphoneVolumeDown, S.Macro_Cat_Sound, S.MacroAction_HeadphoneVolumeDown_Tooltip);
                Add(MacroActionType.SetGyroEngaged, S.Macro_SetGyroEngaged, S.Macro_Cat_Motion, S.Macro_SetGyroEngaged_Tooltip);
                Add(MacroActionType.GyroRecenter, S.MacroAction_Type_GyroRecenter, S.Macro_Cat_Motion, S.MacroAction_GyroRecenter_Tooltip);
                Add(MacroActionType.PointerModeSet, S.MacroAction_Type_PointerModeSet, S.Macro_Cat_Motion, S.MacroAction_PointerModeSet_Tooltip);
                Add(MacroActionType.PointerModeCycle, S.MacroAction_Type_PointerModeCycle, S.Macro_Cat_Motion, S.MacroAction_PointerModeCycle_Tooltip);
                Add(MacroActionType.SwitchLayer, S.MacroAction_Type_SwitchLayer, S.Macro_Cat_Layers, S.Macro_SwitchLayer_Hint);
                Add(MacroActionType.OpenMenu, S.MacroAction_Type_OpenMenu, S.Macro_Cat_Layers, S.Macro_OpenMenu_Hint);
                Add(MacroActionType.ToggleTouchpadOverlay, S.MacroAction_ToggleTouchpadOverlay, S.Macro_Cat_Layers, null);
                Add(MacroActionType.ToggleScreenOverlay, S.MacroAction_ToggleScreenOverlay, S.Macro_Cat_Layers, null);
                Add(MacroActionType.ToggleCrosshair, S.MacroAction_ToggleCrosshair, S.Macro_Cat_Layers, null);
                Add(MacroActionType.ToggleMagnifier, S.MacroAction_ToggleMagnifier, S.Macro_Cat_Layers, null);
                Add(MacroActionType.MagnifierWhileHeld, S.MacroAction_Type_MagnifierWhileHeld, S.Macro_Cat_Layers, S.MacroAction_MagnifierWhileHeld_Tooltip);
                Add(MacroActionType.ToggleTouchController, S.MacroAction_ToggleTouchController, S.Macro_Cat_Layers, S.MacroAction_ToggleTouchController_Tooltip);
                Add(MacroActionType.ShowTouchControllerPad, S.MacroAction_Type_ShowTouchControllerPad, S.Macro_Cat_Layers, S.MacroAction_ShowTouchControllerPad_Tooltip);
                Add(MacroActionType.TouchControllerWhileHeld, S.MacroAction_Type_TouchControllerWhileHeld, S.Macro_Cat_Layers, S.MacroAction_TouchControllerWhileHeld_Tooltip);
                Add(MacroActionType.ProfileShortcut, S.MacroAction_Type_ProfileShortcut, S.Macro_Cat_System, S.MacroAction_ProfileShortcut_Tooltip);
                Add(MacroActionType.ProblemRecording, S.MacroAction_Type_ProblemRecording, S.Macro_Cat_System, S.MacroAction_ProblemRecording_Tooltip);
                Add(MacroActionType.RunProgram, S.MacroAction_Type_RunProgram, S.Macro_Cat_System, S.MacroAction_RunProgram_Tooltip);
                Add(MacroActionType.VoiceListenWhileHeld, S.MacroAction_Type_VoiceListenWhileHeld, S.Macro_Cat_System, S.MacroAction_VoiceListenWhileHeld_Tooltip);
                Add(MacroActionType.DisconnectController, S.MacroAction_Type_DisconnectController, S.Macro_Cat_System, S.MacroAction_DisconnectController_Tooltip);
            }
        }
    }
}
