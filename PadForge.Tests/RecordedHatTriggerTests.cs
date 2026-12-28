using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A Switch Pro Controller, a Steam Deck, a Steam Controller of 2015 and a
    /// Custom Extended controller send their D-pad as a hat beside the
    /// buttons. Record with the source Virtual Controller has to take it, and
    /// the macro has to run from it, as from the D-pad of an Xbox controller.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordedHatTriggerTests
    {
        private const int Slot = 5, Up = 0, UpRight = 4500, Right = 9000, Down = 18000, Rest = -1;

        private static RawHidState State(int hat, uint buttons = 0)
        {
            var raw = RawHidState.Create(6, 32, 1);
            raw.Buttons[0] = buttons;
            raw.Povs[0] = hat;
            return raw;
        }

        /// <summary>What the recorder makes of one held state.</summary>
        private static MacroItem Record(RawHidState held)
        {
            var vm = new MainViewModel();
            var svc = new InputService(vm) { SettingsService = new SettingsService(vm) };
            var im = new InputManager();
            typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(svc, im);
            var macro = new MacroItem
            {
                IsEnabled = true, PadIndex = Slot, ButtonStyle = MacroButtonStyle.Numbered,
                TriggerSource = MacroTriggerSource.OutputController, TriggerMode = MacroTriggerMode.WhileHeld,
            };
            macro.Actions.Add(new MacroAction { Type = MacroActionType.ButtonPress, ButtonStyle = MacroButtonStyle.Numbered, CustomButtons = "00000100", DurationMs = 0 });
            var pass = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", BindingFlags.Instance | BindingFlags.NonPublic);
            im.CombinedRawHidStates[Slot] = State(Rest);
            svc.StartMacroTriggerRecording(macro, Slot);
            pass.Invoke(svc, null);
            im.CombinedRawHidStates[Slot] = held;
            pass.Invoke(svc, null);
            // The last combination stays after the user has let go.
            im.CombinedRawHidStates[Slot] = State(Rest);
            pass.Invoke(svc, null);
            svc.StopMacroTriggerRecording();
            // The engine finds it let go, and the next press counts.
            var rest = State(Rest);
            im.EvaluateSlotMacrosExtended(ref rest, new[] { macro });
            return macro;
        }

        /// <summary>One pass over the macro: whether it presses its button, and
        /// the hat that the game gets.</summary>
        private static (bool Pressed, int Hat) Pass(MacroItem macro, int hat, uint buttons = 0)
        {
            var im = new InputManager();
            var raw = State(hat, buttons);
            macro.IsExecuting = false;
            macro.CurrentActionIndex = 0;
            macro.WasTriggerActive = false;
            im.EvaluateSlotMacrosExtended(ref raw, new[] { macro });
            return ((raw.Buttons[0] & 0x100) != 0, raw.Povs[0]);
        }

        [Fact]
        public void AHatDirection_IsRecordedAndRunsTheMacro()
        {
            var macro = Record(State(Up));
            Assert.Equal(new[] { Strings.Instance.Btn_DPadUp }, macro.TriggerInputItems.Select(i => i.Label));
            Assert.True(macro.HasTriggerInputItems);
            Assert.Equal(Strings.Instance.Btn_DPadUp, macro.TriggerDisplayText);

            // As it runs after the program has started again.
            macro = SettingsService.LoadMacroFromData(SettingsService.BuildMacroDataForMacro(macro, Slot), VirtualControllerType.Extended, null);
            macro.PadIndex = Slot;
            macro.ConsumeTriggerButtons = false;
            Assert.Equal((false, Rest), Pass(macro, Rest));
            Assert.Equal((true, Up), Pass(macro, Up));
            Assert.Equal((true, UpRight), Pass(macro, UpRight));
            Assert.Equal((false, Right), Pass(macro, Right));
            Assert.Equal((false, Down), Pass(macro, Down));

            // Hidden from the game, the direction alone goes.
            macro.ConsumeTriggerButtons = true;
            Assert.Equal((true, Rest), Pass(macro, Up));
            Assert.Equal((true, Right), Pass(macro, UpRight));
            Assert.Equal((false, Right), Pass(macro, Right));
        }

        [Fact]
        public void ADiagonalAndAButton_AreRecordedTogether()
        {
            var macro = Record(State(UpRight, buttons: 0x2));
            Assert.Equal(2, macro.GetTriggerInputEntries().Count);
            Assert.Equal(0x2u, macro.TriggerCustomButtonWords[0]);
            macro.ConsumeTriggerButtons = false;
            Assert.True(Pass(macro, UpRight, 0x2).Pressed);
            Assert.False(Pass(macro, UpRight).Pressed);
            Assert.False(Pass(macro, Up, 0x2).Pressed);
            Assert.False(Pass(macro, Right, 0x2).Pressed);
        }

        [Fact]
        public void RecordingAgain_TakesTheNewInputAlone()
        {
            var macro = Record(State(Up));
            macro.TriggerInputItems.Single().RemoveCommand.Execute(null);
            Assert.False(macro.HasTriggerInputItems);
            Assert.Empty(Record(State(Rest, buttons: 0x4)).GetTriggerInputEntries());
        }
    }
}
